using System.Text.RegularExpressions;

namespace DnsFix.Core;

/// <summary>
/// Ownership scan — adapted from the C++ 0.1.0-alpha backend.ps1 Scan(),
/// which was already right on rigor, and improved where it was brittle:
///   ADOPTED: exactly 1 v2rayN.exe at the bound root; core parent must be the
///     GUI and created at/after it; config only binConfigs/config.json or
///     configPre.json, ≤4 MB, no reparse points, LastWrite ≤ core creation;
///     TUN alias regex ^[A-Za-z0-9_-]{1,64}$; adapter Up and its IP must match
///     a gateway address; DNS candidate must route to that interface;
///     other-VPN heuristic → AMBIGUOUS, never modify.
///   IMPROVED: multiple cores are allowed (v2rayN runs main + sub cores) —
///     the alpha required exactly one core and would fail there; we scan every
///     core and pick the TUN one. A rejected candidate is never silent: the
///     exact skip reason is recorded (see ScanResult.Rejections) so li can see
///     why detection said WAIT. IPv6 TUN DNS is detected and reported, not
///     rejected (the alpha was IPv4-only).
/// </summary>
public sealed record CoreProcessInfo(
    int Pid, string Name, string? ExecutablePath, int ParentPid,
    DateTimeOffset CreationUtc, string? CommandLine);

public sealed record ScanCandidate(
    string CoreName, int CorePid, string TunAlias, int InterfaceIndex,
    Guid InterfaceGuid, IReadOnlyList<string> DnsServers, string Raw);

public sealed record ScanResult(
    string Verdict, // "READY" | "WAIT" | "AMBIGUOUS"
    ScanCandidate? Candidate,
    IReadOnlyList<string> Rejections,
    string? V2rayNExePath);

public static class TunScanner
{
    private static readonly Regex AliasRegex = new("^[A-Za-z0-9_-]{1,64}$", RegexOptions.Compiled);
    private static readonly Regex ConfigArgRegex = new(
        @"(?i)(?:^|\s)(?:-c|-config|--config)(?:\s+|=)(?:""([^""\r\n]+)""|([^\s""]+))",
        RegexOptions.Compiled);

    private static readonly string[] CoreNames =
        ["xray.exe", "sing-box.exe", "sing_box.exe", "sing-box-client.exe", "mihomo.exe"];

    public static bool IsCoreName(string name) =>
        CoreNames.Contains(name, StringComparer.OrdinalIgnoreCase);

    public static bool IsValidAlias(string alias) => AliasRegex.IsMatch(alias);

    /// <summary>Extract the -c/--config argument from a core command line (alpha's regex, kept).</summary>
    public static string? ExtractConfigArg(string? commandLine)
    {
        if (string.IsNullOrWhiteSpace(commandLine)) return null;
        var m = ConfigArgRegex.Matches(commandLine);
        if (m.Count != 1) return null;
        var g = m[0].Groups[1].Value;
        return string.IsNullOrEmpty(g) ? m[0].Groups[2].Value : g;
    }

    /// <summary>
    /// Pure decision over already-gathered evidence: given the list of READY
    /// candidates, decide the verdict. 0 → WAIT, 1 → READY, &gt;1 → AMBIGUOUS.
    /// </summary>
    public static ScanResult Decide(IReadOnlyList<ScanCandidate> found, IReadOnlyList<string> rejections, string? v2rayNExePath)
    {
        if (found.Count == 1) return new ScanResult("READY", found[0], rejections, v2rayNExePath);
        if (found.Count > 1)
            return new ScanResult("AMBIGUOUS", null,
                rejections.Concat(["More than one TUN candidate is READY; refusing to guess which one owns the DNS."]).ToList(),
                v2rayNExePath);
        return new ScanResult("WAIT", null, rejections, v2rayNExePath);
    }
}
