using System.Text.Json.Serialization;

namespace DnsFix.Core;

/// <summary>Which v2rayN core owns the TUN interface, if any could be identified.</summary>
public enum TunCore
{
    Unknown,
    Xray,
    SingBox,
    Mihomo,
    Other,
}

/// <summary>Where a DNS candidate address came from. Priority order is the enum order.</summary>
public enum DnsSource
{
    /// <summary>Actually configured on the live TUN adapter right now. Highest priority.</summary>
    LiveAdapter = 0,
    /// <summary>Declared in the running core's TUN config (Xray settings.dns, or sing-box derived dns_address).</summary>
    RunningCoreConfig = 1,
    /// <summary>Official template default (Xray 1.1.1.1/8.8.8.8; sing-box derived 172.18.0.2). Last resort.</summary>
    TemplateDefault = 2,
}

public sealed record DnsCandidate(string Address, DnsSource Source, bool Verified);

public sealed record TunAdapterInfo(
    string Name,
    string Description,
    bool IsUp,
    IReadOnlyList<string> IPv4Addresses,
    IReadOnlyList<string> IPv6Addresses,
    IReadOnlyList<string> DnsServers,
    TunCore Core);

/// <summary>One timing sample of a system-resolver lookup (the path the user actually feels).</summary>
public sealed record DnsTiming(
    string Domain,
    string QueryKind, // "A", "AAAA", "A_AAAA"
    long Milliseconds,
    bool Success,
    string? Error);

/// <summary>Result of the Smart-mode diagnosis. NOTE: diagnosis measures the
/// system resolver, it does NOT assume a mechanism. li's machine still times out
/// with StrictRoute off, with sing-box TUN, and with BlockAAAAQuery on, so the
/// diagnosis must not gate on strict-routing / Xray-only / AAAA-blocking.
/// A slow A_AAAA is enough evidence to enable NRPT, whatever the underlying cause.</summary>
public sealed record DiagnosisResult(
    bool TunRunning,
    TunCore Core,
    bool Reproduced,          // true when JudgeAaaaa says 异常 (0.4.5): A_AAAA P95 >= 3,000 ms, or an A_AAAA sample timed out
    bool Inconclusive,        // true when every sample was cache-fast or failed to run
    IReadOnlyList<DnsTiming> Samples,
    string Summary);

/// <summary>One NRPT rule as read back from the system. Only the rule whose
/// Name == our recorded GUID and whose Comment carries our Owner/InstallId is ours.</summary>
public sealed record NrptRule(
    string Name,              // GUID string, the rule's identity (NOT DisplayName)
    string DisplayName,
    string Namespace,
    IReadOnlyList<string> NameServers,
    string Comment,
    bool FromGroupPolicy);

public sealed record NrptConflict(
    string Kind,              // "OtherGlobalRule" | "GroupPolicy" | "OtherVpnRule"
    string Detail);

public sealed record NrptCheckResult(
    IReadOnlyList<NrptRule> AllRules,
    NrptRule? OwnRule,
    IReadOnlyList<NrptConflict> Conflicts)
{
    public bool HasBlockingConflict => Conflicts.Count > 0;
}

/// <summary>Durable per-install state. NEVER contains node passwords, UUIDs,
/// subscription URLs or full core configs — only the NRPT ownership record.</summary>
public sealed record InstallState(
    string InstallId,                 // Guid, generated once at install
    string? OwnRuleGuid,              // Guid string of the NRPT rule we created, if any
    IReadOnlyList<string> OwnRuleServers,
    string Mode,                      // "Smart" | "AlwaysSync" | "DetectOnly"
    string? LastDiagnosisSummary,
    DateTimeOffset? LastDiagnosisUtc,
    DateTimeOffset CreatedUtc,
    DateTimeOffset UpdatedUtc);

public sealed record Settings(
    string Mode = "Smart",
    int SlowThresholdMs = 3000,       // A_AAAA / AAAA at or above this counts as "slow"
    int ProbeTimeoutMs = 2000,        // per-server raw DNS probe timeout
    int DiagnoseSamplesPerDomain = 2, // samples per domain per query kind
    IReadOnlyList<string>? DiagnoseDomains = null)
{
    public IReadOnlyList<string> EffectiveDiagnoseDomains =>
        // 0.2.2: antigravity.google. FIRST, with the trailing dot exactly as
        // in li's test script. It is the ONLY domain that reproduces the
        // 11 s stall on his machine (A_AAAA 11,095 ms, AAAA 11,045 ms on
        // 2026-12-10); accounts.google.com / chatgpt.com are cache-fast
        // there (0-16 ms), so Smart said NOT REPRODUCED and refused to
        // write without --force even while antigravity was 11 s slow. li
        // decreed antigravity.google. the standard test domain from now
        // on. Exactly one secondary domain is kept — accounts.google.com
        // (it also showed the stall in Issue #10439: A_AAAA 10,828 ms) —
        // and chatgpt.com is dropped: it measured 0 ms every time, pure
        // cache noise with no diagnostic value. Both detect timings
        // (Engine) and the Smart diagnosis (SystemDiagnosis) read this
        // one list — no second copy.
        DiagnoseDomains is { Count: > 0 } ? DiagnoseDomains : ["antigravity.google.", "accounts.google.com"];
}

/// <summary>Full read-only snapshot produced by `detect`.</summary>
public sealed record DetectSnapshot(
    DateTimeOffset AtUtc,
    string OsDescription,
    bool IsWindows,
    bool IsAdmin,
    IReadOnlyList<TunAdapterInfo> TunAdapters,
    IReadOnlyList<TunAdapterInfo> AllAdapters,
    string? V2rayNExePath,
    string? CoreProcess,
    string? CoreConfigPath,
    IReadOnlyList<string> CoreConfigTunDns,
    TunCore Core,
    IReadOnlyList<NrptRule> NrptRules,
    NrptRule? OwnRule,
    IReadOnlyList<NrptConflict> Conflicts,
    IReadOnlyList<DnsTiming> Timings,
    IReadOnlyList<DnsCandidate> Candidates,
    string Notes);
