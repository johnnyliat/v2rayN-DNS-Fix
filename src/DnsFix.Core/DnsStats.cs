namespace DnsFix.Core;

/// <summary>Summary statistics over diagnosis samples. The C++ alpha probed only
/// two fixed domains with A_AAAA and required BOTH ≥ 5 s, with no cache
/// handling — cache could confuse it either way. Here A and AAAA are probed
/// separately, over multiple domains, and cold (first) vs warm (second) samples
/// are kept apart; the verdict uses the worst sample, and P50/P95/timeout-rate
/// are reported so li can see the shape, not just one number.</summary>
public sealed record DnsTimingStats(
    string QueryKind,
    int Samples, int Timeouts, double TimeoutRate,
    long P50Ms, long P95Ms, long MaxMs, long MinMs);

public static class DnsStats
{
    public static DnsTimingStats Compute(IReadOnlyList<DnsTiming> samples, string kind, long slowThresholdMs)
    {
        var list = samples.Where(s => s.QueryKind == kind && s.Success)
            .Select(s => s.Milliseconds).OrderBy(x => x).ToList();
        if (list.Count == 0)
            return new DnsTimingStats(kind, 0, samples.Count(s => s.QueryKind == kind && !s.Success), 0, 0, 0, 0, 0);
        long Pct(double p) => list[Math.Min(list.Count - 1, (int)Math.Ceiling(p / 100.0 * list.Count) - 1)];
        var timeouts = samples.Count(s => s.QueryKind == kind && s.Success && s.Milliseconds >= slowThresholdMs);
        var total = samples.Count(s => s.QueryKind == kind);
        return new DnsTimingStats(kind, list.Count, timeouts, total == 0 ? 0 : (double)timeouts / total,
            Pct(50), Pct(95), list[^1], list[0]);
    }

    public static IReadOnlyList<DnsTimingStats> All(IReadOnlyList<DnsTiming> samples, long slowThresholdMs) =>
        new[] { "A", "AAAA", "A_AAAA" }.Select(k => Compute(samples, k, slowThresholdMs)).ToList();
}
