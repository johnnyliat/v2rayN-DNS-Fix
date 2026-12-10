using System.Net;
using System.Net.Sockets;

namespace DnsFix.Core;

/// <summary>
/// Measures what the user actually feels: the Windows DNS Client service
/// (System.Net.Dns → getaddrinfo). A = IPv4 only, AAAA = IPv6 only,
/// A_AAAA = the combined call whose AAAA branch is the one that stalls.
/// Timings are sampled twice per domain: the first sample may be cold, the
/// second warm — both are reported, the diagnosis uses the worst sample,
/// because a single 11 s stall is the bug even if the next lookup is cached.
/// </summary>
public static class SystemDiagnosis
{
    public static async Task<DnsTiming> TimeOneAsync(string domain, string kind, CancellationToken ct = default)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        try
        {
            if (kind == "A")
            {
                var addrs = await Dns.GetHostAddressesAsync(domain, AddressFamily.InterNetwork, ct);
                sw.Stop();
                return new DnsTiming(domain, kind, sw.ElapsedMilliseconds, addrs.Length > 0, addrs.Length == 0 ? "no A records" : null);
            }
            if (kind == "AAAA")
            {
                var addrs = await Dns.GetHostAddressesAsync(domain, AddressFamily.InterNetworkV6, ct);
                sw.Stop();
                return new DnsTiming(domain, kind, sw.ElapsedMilliseconds, true, addrs.Length == 0 ? "no AAAA records (not an error)" : null);
            }
            // A_AAAA: the combined path. GetHostEntryAsync issues both.
            var entry = await Dns.GetHostEntryAsync(domain, ct);
            sw.Stop();
            return new DnsTiming(domain, kind, sw.ElapsedMilliseconds, entry.AddressList.Length > 0, null);
        }
        catch (Exception ex)
        {
            sw.Stop();
            return new DnsTiming(domain, kind, sw.ElapsedMilliseconds, false, ex.GetType().Name + ": " + ex.Message);
        }
    }

    /// <summary>
    /// The Smart gate, extracted so tests can prove it against li's real
    /// numbers without a network round-trip. Slow = any successful A_AAAA
    /// or AAAA sample at or above the threshold. "A" alone never counts
    /// (A is never slow — 1-2 ms even while AAAA stalls for 11 s), and a
    /// normal cold-cache first lookup of 150-200 ms is far below the
    /// 3,000 ms threshold, so ordinary cold lookups can never trigger it.
    /// NOTE: this helper lists slow samples; it is NOT the 异常/正常
    /// judgement — that is JudgeAaaaa (A_AAAA P95 only, plus timeouts),
    /// see below. The two differ on purpose: a slow standalone AAAA
    /// sample is evidence, but the stall the user feels is the combined
    /// A_AAAA call, so only A_AAAA decides 异常/正常.
    /// </summary>
    public static IReadOnlyList<DnsTiming> SlowSamples(IReadOnlyList<DnsTiming> samples, long slowThresholdMs) =>
        samples.Where(s => s.Success && (s.QueryKind is "A_AAAA" or "AAAA") && s.Milliseconds >= slowThresholdMs).ToList();

    public static bool IsReproduced(IReadOnlyList<DnsTiming> samples, long slowThresholdMs) =>
        SlowSamples(samples, slowThresholdMs).Count > 0;

    /// <summary>li's 异常/正常 rule (0.4.5 — his exact words, and his
    /// real measurements; do not invent another rule).
    /// Test: antigravity.google. (+ accounts.google.com), A_AAAA,
    /// 2 samples per domain per kind, threshold 3,000 ms.
    /// 正常: A_AAAA P95 &lt; 3,000 ms — on li's machine after the fix
    ///   this is 1–2 ms.
    /// 异常: A_AAAA P95 &gt;= 3,000 ms — before the fix about 11,000 ms
    ///   (11,036 / 11,095 / 11,271 ms in his measurements) — OR any
    ///   A_AAAA sample timed out / gave no answer (Success=false).
    /// P95 is DnsStats.Compute's percentile over the successful
    /// A_AAAA samples (with 4 samples P95 == max, so the boundary is
    /// exactly the worst sample). AAAA alone never decides, and "A"
    /// never decides — only the combined A_AAAA call the user feels.
    /// NotMeasured: no A_AAAA sample ran at all.</summary>
    public enum AaaaaJudgement { NotMeasured, Normal, Abnormal }

    public static AaaaaJudgement JudgeAaaaa(IReadOnlyList<DnsTiming> samples, long slowThresholdMs)
    {
        var aaaaa = samples.Where(s => s.QueryKind == "A_AAAA").ToList();
        if (aaaaa.Count == 0) return AaaaaJudgement.NotMeasured;
        if (aaaaa.Any(s => !s.Success)) return AaaaaJudgement.Abnormal;
        var p95 = DnsStats.Compute(samples, "A_AAAA", slowThresholdMs).P95Ms;
        return p95 >= slowThresholdMs ? AaaaaJudgement.Abnormal : AaaaaJudgement.Normal;
    }

    /// <summary>
    /// Run the diagnosis. Reproduced = JudgeAaaaa says 异常: A_AAAA P95
    /// at or above <paramref name="slowThresholdMs"/>, or any A_AAAA
    /// sample timed out / gave no answer (0.4.5, li's rule — see
    /// JudgeAaaaa). Inconclusive = no sample ran (all errored before
    /// timing, e.g. no network at all) or every sample was
    /// cache-fast on the first try AND the second sample — in that case Smart
    /// mode must NOT enable NRPT on this evidence alone.
    ///
    /// Cache honesty (0.2.2): this method does NOT clear the Windows DNS
    /// cache — there is no cache-clear here, and none was added: the
    /// diagnosis relies on the caller's cache state, exactly like li's
    /// test script relies on its own Clear-DnsClientCache per loop. Each
    /// domain/kind is sampled twice and the verdict uses the worst sample,
    /// so one cold 11 s stall is caught even if the second sample is
    /// warm — but if the name was JUST resolved (browser just opened it,
    /// or a previous fix run), BOTH samples can be cache-fast and Smart
    /// will say NOT REPRODUCED. That is a known false negative, not a
    /// bug in the gate: run Clear-DnsClientCache in PowerShell just
    /// before `fix`, or use --force, which is justified when li's own
    /// antigravity script already reproduced the 11 s stall.
    /// </summary>
    public static async Task<DiagnosisResult> DiagnoseAsync(
        Settings settings, TunCore core, bool tunRunning, CancellationToken ct = default,
        Action<DnsTiming>? onSample = null)
    {
        var samples = new List<DnsTiming>();
        if (!tunRunning)
        {
            return new DiagnosisResult(false, core, Reproduced: false, Inconclusive: true, samples,
                "TUN is not running — nothing to diagnose. NRPT must not be enabled.");
        }

        // 0.4.6: LIVE streaming (li: "不能实时同步是吗 只能终端跑完
        // 再显示过来是吗"). Before this, every sample was collected
        // here and the caller printed them only AFTER this method
        // returned — so the GUI showed nothing for the whole ~1 min
        // diagnosis and then all the lines at once. Now each sample
        // is reported the moment it finishes (an A_AAAA sample can
        // take ~11 s, so the lines appear one by one over that
        // minute). onSample is invoked synchronously, on the same
        // thread, right after the sample completes — never buffered
        // until the end. Callers that pass null get the old
        // collect-only behaviour (the returned DiagnosisResult still
        // carries every sample).
        foreach (var domain in settings.EffectiveDiagnoseDomains)
        {
            for (var i = 0; i < settings.DiagnoseSamplesPerDomain; i++)
            {
                var aaaaa = await TimeOneAsync(domain, "A_AAAA", ct);
                samples.Add(aaaaa);
                onSample?.Invoke(aaaaa);
                var aaaa = await TimeOneAsync(domain, "AAAA", ct);
                samples.Add(aaaa);
                onSample?.Invoke(aaaa);
                var a = await TimeOneAsync(domain, "A", ct);
                samples.Add(a);
                onSample?.Invoke(a);
            }
        }

        // 0.4.5: Reproduced IS li's 异常 rule — one rule everywhere.
        // JudgeAaaaa decides from the A_AAAA samples only (P95 >=
        // threshold, or any A_AAAA sample timed out). The Smart gate
        // (Engine.FixAsync) and the GUI verdict (GuiPresenter.Verdict)
        // both read this same judgement, so `fix`, `detect` and the
        // window can never disagree about the same samples. A slow
        // standalone AAAA sample alone no longer reproduces: the stall
        // the user feels is the combined A_AAAA call.
        var judgement = JudgeAaaaa(samples, settings.SlowThresholdMs);
        var ran = samples.Any(s => s.Success);
        var reproduced = judgement == AaaaaJudgement.Abnormal;
        var inconclusive = !ran;
        var okAaaaa = samples.Where(s => s.QueryKind == "A_AAAA" && s.Success).ToList();
        var failedAaaaa = samples.Count(s => s.QueryKind == "A_AAAA" && !s.Success);
        var p95 = DnsStats.Compute(samples, "A_AAAA", settings.SlowThresholdMs).P95Ms;
        var worst = okAaaaa.OrderByDescending(s => s.Milliseconds).FirstOrDefault();
        var summary = reproduced
            ? failedAaaaa > 0
                ? $"REPRODUCED: A_AAAA P95 {p95} ms, {failedAaaaa} A_AAAA sample(s) timed out / no answer. Cause not assumed — NRPT mitigation is warranted on this evidence."
                : $"REPRODUCED: A_AAAA P95 {p95} ms >= {settings.SlowThresholdMs} ms (slowest A_AAAA {worst?.Milliseconds} ms, {worst?.Domain}). Cause not assumed — NRPT mitigation is warranted on this evidence."
            : inconclusive
                ? "INCONCLUSIVE: no successful lookup sample ran. Smart mode will not enable NRPT."
                : $"NOT REPRODUCED: A_AAAA P95 {p95} ms < {settings.SlowThresholdMs} ms. Smart mode will not enable NRPT.";
        return new DiagnosisResult(true, core, reproduced, inconclusive, samples, summary);
    }
}
