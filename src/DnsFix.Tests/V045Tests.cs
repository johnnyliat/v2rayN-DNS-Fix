using DnsFix.Core;
using Xunit;

namespace DnsFix.Tests;

/// <summary>0.4.5 tests: li's correction to the third status line, and
/// the exact 异常/正常 rule he asked to have documented and tested.
///
/// - Third line is EXACTLY "还没测过" / "异常" / "正常" — three
///   states, nothing else, no number in the status line (li:
///   "v2rayN TUN 检测结果：还没测过 / 异常 / 正常，就这么写把").
///   The numbers scroll in the log below ("代码里滚动能看到数字").
/// - The rule (li's words + his real measurements, 2026-12-10):
///   test = antigravity.google., A_AAAA, 2 samples per domain,
///   threshold 3,000 ms. 正常 = A_AAAA P95 &lt; 3,000 ms (after the
///   fix: 1–2 ms). 异常 = A_AAAA P95 &gt;= 3,000 ms (before the fix:
///   ~11,000 ms: 11,036 / 11,095 / 11,271 ms) OR any A_AAAA sample
///   timed out / gave no answer. AAAA alone never decides.
/// - The rule lives in SystemDiagnosis.JudgeAaaaa and is the ONE
///   rule everywhere: DiagnoseAsync's Reproduced and
///   GuiPresenter.Verdict both use it, so `fix`, `detect` and the
///   window can never disagree about the same samples. Verdict
///   computes it from the samples, NOT from result.Reproduced — a
///   stale flag must never override measured evidence.
///
/// Honest limit, as in 0.4.3/0.4.4: this Linux VM cannot render a
/// WinForms window, so no test here has seen the rendered window.
/// What the tests execute is the layout + judgement code MainForm
/// actually builds from. The pixels on li's screen still need his
/// screenshot to confirm.</summary>
public sealed class V045Tests
{
    private static string SrcDir()
    {
        var attr = typeof(V045Tests).Assembly
            .GetCustomAttributes(typeof(System.Reflection.AssemblyMetadataAttribute), inherit: false)
            .OfType<System.Reflection.AssemblyMetadataAttribute>()
            .FirstOrDefault(a => a.Key == "DnsFixSrcDir");
        return attr?.Value is { } v ? Path.GetFullPath(v) : "";
    }

    private static string MainForm() => File.ReadAllText(Path.Combine(SrcDir(), "DnsFixGui", "MainForm.cs"));
    private static string Presenter() => File.ReadAllText(Path.Combine(SrcDir(), "DnsFix.Core", "GuiPresenter.cs"));

    private static DiagnosisResult Result(params DnsTiming[] samples) =>
        new(true, TunCore.Xray, Reproduced: false, Inconclusive: false, samples, "hand-built");

    private static DnsTiming Aaaaa(long ms, bool ok = true, string? error = null) =>
        new("antigravity.google.", "A_AAAA", ms, ok, error);

    [Fact]
    public void Version_Is045()
    {
        Assert.Contains("<Version>0.4.7</Version>",
            File.ReadAllText(Path.Combine(SrcDir(), "DnsFixGui", "DnsFixGui.csproj")));
        Assert.Contains("<Version>0.4.7</Version>",
            File.ReadAllText(Path.Combine(SrcDir(), "DnsFix.Core", "DnsFix.Core.csproj")));
        Assert.Contains("v2rayN TUN DNS 修复 0.4.7", MainForm());
        Assert.Contains("v2rayN TUN DNS Fix 0.4.7",
            File.ReadAllText(Path.Combine(SrcDir(), "DnsFixGui", "Program.cs")));
        Assert.DoesNotContain("v2rayN TUN DNS Fix 0.4.4",
            File.ReadAllText(Path.Combine(SrcDir(), "DnsFixGui", "Program.cs")));
    }

    [Fact]
    public void ThirdLine_ThreeStatesOnly_NoNumberInStatusLine()
    {
        // li: the third line is EXACTLY 还没测过 / 异常 / 正常.
        // Before any test the label starts as "还没测过".
        Assert.Contains("Text = \"还没测过\"", MainForm());
        // After a slow test: exactly "异常" — no ms, no "耗时".
        var slow = GuiPresenter.Verdict(Result(Aaaaa(11095), Aaaaa(2),
            new("antigravity.google.", "A", 1, true, null)),
            GuiPresenter.DiagnoseMode.BeforeInstall);
        Assert.Equal("异常", slow.StatusValue);
        Assert.DoesNotContain("耗时", slow.StatusValue);
        Assert.DoesNotContain("ms", slow.StatusValue);
        // After a fast test: exactly "正常" — no ms, no "耗时".
        var fast = GuiPresenter.Verdict(Result(Aaaaa(2), Aaaaa(1),
            new("antigravity.google.", "A", 1, true, null)),
            GuiPresenter.DiagnoseMode.AfterInstall);
        Assert.Equal("正常", fast.StatusValue);
        Assert.DoesNotContain("耗时", fast.StatusValue);
        Assert.DoesNotContain("ms", fast.StatusValue);
        // Same in both modes: the state is the same measurement.
        Assert.Equal("异常", GuiPresenter.Verdict(Result(Aaaaa(11095), Aaaaa(2)),
            GuiPresenter.DiagnoseMode.AfterInstall).StatusValue);
        Assert.Equal("正常", GuiPresenter.Verdict(Result(Aaaaa(2), Aaaaa(1)),
            GuiPresenter.DiagnoseMode.BeforeInstall).StatusValue);
        // The GUARD: the status value is built ONLY from the two bare
        // words — at every measured-result return site the second
        // record field is exactly "异常" or "正常" (the measured time
        // lives in LogSummary, the third field, which legitimately
        // contains "A_AAAA 耗时 {worstAaaaa..."). TUN-off /
        // inconclusive keep their own plain words, which are not
        // measured results and contain no number either.
        var code = Presenter();
        Assert.Contains("\"异常\", summary", code);
        Assert.Contains("\"正常\", summary", code);
        Assert.DoesNotContain("\"异常，耗时", code);
        Assert.DoesNotContain("\"正常，耗时", code);
    }

    [Fact]
    public void Judgement_Boundary_2999Normal_3000Abnormal()
    {
        // 2,999 ms = 正常: A_AAAA P95 (2 samples: max) < 3,000.
        var justUnder = Result(Aaaaa(2999), Aaaaa(2999),
            new("antigravity.google.", "A", 1, true, null));
        Assert.Equal(SystemDiagnosis.AaaaaJudgement.Normal,
            SystemDiagnosis.JudgeAaaaa(justUnder.Samples, 3000));
        Assert.Equal("正常", GuiPresenter.Verdict(justUnder,
            GuiPresenter.DiagnoseMode.BeforeInstall).StatusValue);
        // 3,000 ms = 异常: P95 >= 3,000, the boundary itself counts.
        var atThreshold = Result(Aaaaa(3000), Aaaaa(2999),
            new("antigravity.google.", "A", 1, true, null));
        Assert.Equal(SystemDiagnosis.AaaaaJudgement.Abnormal,
            SystemDiagnosis.JudgeAaaaa(atThreshold.Samples, 3000));
        Assert.Equal("异常", GuiPresenter.Verdict(atThreshold,
            GuiPresenter.DiagnoseMode.BeforeInstall).StatusValue);
        // A single 3,000 ms sample is enough.
        Assert.Equal("异常", GuiPresenter.Verdict(Result(Aaaaa(3000)),
            GuiPresenter.DiagnoseMode.AfterInstall).StatusValue);
        // P95 is really what is compared (DnsStats over the
        // successful A_AAAA samples): [2999, 3000] -> P95 3000.
        Assert.Equal(3000, DnsStats.Compute(atThreshold.Samples, "A_AAAA", 3000).P95Ms);
        Assert.Equal(2999, DnsStats.Compute(justUnder.Samples, "A_AAAA", 3000).P95Ms);
    }

    [Fact]
    public void Judgement_Timeout_IsAbnormal()
    {
        // An A_AAAA sample that timed out / gave no answer (Success =
        // false) is 异常 even when the other samples are fast — and
        // even when the stale Reproduced flag says false, because the
        // verdict is computed from the samples, not the flag.
        var timedOut = Result(
            Aaaaa(11000, ok: false, error: "Timeout"),
            Aaaaa(2),
            new("antigravity.google.", "A", 1, true, null));
        Assert.Equal(SystemDiagnosis.AaaaaJudgement.Abnormal,
            SystemDiagnosis.JudgeAaaaa(timedOut.Samples, 3000));
        var v = GuiPresenter.Verdict(timedOut, GuiPresenter.DiagnoseMode.BeforeInstall);
        Assert.Equal("异常", v.StatusValue);
        Assert.Contains("超时", v.LogLine);
        // All A_AAAA samples failed: still 异常, and the log line
        // must say so without inventing a "0 ms" measurement.
        var allFailed = Result(
            Aaaaa(11000, ok: false, error: "Timeout"),
            Aaaaa(11000, ok: false, error: "Timeout"),
            new("antigravity.google.", "A", 1, true, null));
        var v2 = GuiPresenter.Verdict(allFailed, GuiPresenter.DiagnoseMode.AfterInstall);
        Assert.Equal("异常", v2.StatusValue);
        Assert.Null(v2.LogSummary);
        Assert.DoesNotContain("0 毫秒", v2.LogLine);
    }

    [Fact]
    public void Judgement_AaaaAloneNeverDecides()
    {
        // Standalone AAAA slow (11,045 ms) but A_AAAA fast (1–2 ms):
        // the user feels no stall — the combined call is what
        // decides. AAAA alone must NOT make it 异常.
        var aaaaOnlySlow = Result(Aaaaa(2), Aaaaa(1),
            new("antigravity.google.", "AAAA", 11045, true, null),
            new("antigravity.google.", "A", 1, true, null));
        Assert.Equal(SystemDiagnosis.AaaaaJudgement.Normal,
            SystemDiagnosis.JudgeAaaaa(aaaaOnlySlow.Samples, 3000));
        Assert.Equal("正常", GuiPresenter.Verdict(aaaaOnlySlow,
            GuiPresenter.DiagnoseMode.BeforeInstall).StatusValue);
        // No A_AAAA sample at all: no judgement can be made.
        var none = Result(
            new("antigravity.google.", "AAAA", 1, true, null),
            new("antigravity.google.", "A", 1, true, null));
        Assert.Equal(SystemDiagnosis.AaaaaJudgement.NotMeasured,
            SystemDiagnosis.JudgeAaaaa(none.Samples, 3000));
        Assert.Equal("没测出来", GuiPresenter.Verdict(none,
            GuiPresenter.DiagnoseMode.BeforeInstall).StatusValue);
    }

    [Fact]
    public void Verdict_IgnoresStaleReproducedFlag()
    {
        // The judgement must come from the samples. A DiagnosisResult
        // whose Reproduced flag disagrees with its samples (stale,
        // hand-built, or from an older build) must not change it.
        var slowButFlagFalse = new DiagnosisResult(true, TunCore.Xray,
            Reproduced: false, Inconclusive: false,
            [Aaaaa(11095), Aaaaa(2)], "stale flag");
        Assert.Equal("异常", GuiPresenter.Verdict(slowButFlagFalse,
            GuiPresenter.DiagnoseMode.BeforeInstall).StatusValue);
        var fastButFlagTrue = new DiagnosisResult(true, TunCore.Xray,
            Reproduced: true, Inconclusive: false,
            [Aaaaa(2), Aaaaa(1)], "stale flag");
        Assert.Equal("正常", GuiPresenter.Verdict(fastButFlagTrue,
            GuiPresenter.DiagnoseMode.AfterInstall).StatusValue);
    }

    [Fact]
    public void LogShowsNumbers_PerSample_P95AndSummary()
    {
        // li: "代码里滚动能看到数字" — the numbers live in the log:
        // every sample (success AND failure), the A_AAAA P50/P95
        // line the judgement is based on, and the one-line summary.
        var src = MainForm();
        // Failed samples are printed, not silently dropped.
        Assert.Contains("失败（{s.Milliseconds} ms）", src);
        // The P50/P95 line for A_AAAA, same threshold as the verdict.
        Assert.Contains("P50 {stats.P50Ms} ms，P95 {stats.P95Ms} ms，失败 {failed} 次", src);
        // The summary line carries the measured time.
        var slow = GuiPresenter.Verdict(Result(Aaaaa(11095), Aaaaa(2)),
            GuiPresenter.DiagnoseMode.BeforeInstall);
        Assert.Equal("A_AAAA 耗时 11,095 ms", slow.LogSummary);
        var fast = GuiPresenter.Verdict(Result(Aaaaa(2), Aaaaa(1)),
            GuiPresenter.DiagnoseMode.AfterInstall);
        Assert.Equal("A_AAAA 耗时 2 ms", fast.LogSummary);
        // And the button-context conclusions are still there in the
        // log lines (they are not status-line verdicts).
        Assert.Contains("建议安装", slow.LogLine);
        Assert.Contains("已修好", fast.LogLine);
    }
}
