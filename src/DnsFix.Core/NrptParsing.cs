using System.Management;

namespace DnsFix.Core;

/// <summary>
/// Pure parsing for NRPT rules, kept separate from the Windows-only CIM calls
/// so it can be unit-tested on Linux.
///
/// Background (0.2.1 root cause): PS_DnsClientNrptRule is a CDXML provider
/// class (dynamic, provider DnsClientPSProvider). It has NO enumerable
/// instances — WQL "SELECT ... FROM PS_DnsClientNrptRule" is an invalid
/// query and throws ManagementException "无效查询" on a real Windows 11
/// machine. The only supported read path is the static Get method
/// (Microsoft Learn, "Get method of the PS_DnsClientNrptRule class"):
///   uint32 Get([in] string GpoName, [in] string Name[],
///              [in] string Server, [out] DnsClientNrptRule cmdletOutput[]);
/// Name is a string array per the MOF; omitting it lists all rules.
/// Writes stay CIM Add/Remove only; the registry is a READ-ONLY fallback
/// for listing (see WindowsSystem.ListNrptRulesFromRegistry).
/// </summary>
public static class NrptParsing
{
    /// <summary>Normalise a CIM string-array property: string[] / single string / null.</summary>
    public static string[] ParseStringArray(object? value) => value switch
    {
        null => [],
        string[] arr => arr.Where(s => !string.IsNullOrWhiteSpace(s)).Select(s => s.Trim()).ToArray(),
        string s => string.IsNullOrWhiteSpace(s) ? [] : [s.Trim()],
        System.Collections.IEnumerable e => e.Cast<object>()
            .Select(o => o?.ToString()).Where(s => !string.IsNullOrWhiteSpace(s))
            .Select(s => s!.Trim()).ToArray(),
        _ => [],
    };

    /// <summary>GenericDNSServers is REG_SZ, semicolon-delimited (MS-GPNRPT §2.2.2.13).</summary>
    public static string[] ParseGenericDnsServers(object? value) => value switch
    {
        null => [],
        string s => s.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries),
        string[] arr => arr.SelectMany(s => s.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)).ToArray(),
        _ => ParseStringArray(value),
    };

    /// <summary>Build one NrptRule from already-extracted fields. Null when the
    /// rule has no usable Name (a rule without identity must never be treated
    /// as a candidate for delete/update).</summary>
    public static NrptRule? ParseRuleFields(
        string? name, object? namespaceValue, object? nameServersValue,
        string? displayName, string? comment, bool fromGroupPolicy)
    {
        if (string.IsNullOrWhiteSpace(name)) return null;
        var namespaces = ParseStringArray(namespaceValue);
        // Conflict detection keys on "." — if a multi-namespace rule contains
        // ".", report "." (the conservative choice); otherwise join as before.
        var ns = namespaces.Contains(".") ? "." : string.Join(",", namespaces);
        return new NrptRule(name.Trim(), displayName ?? "",
            ns, ParseStringArray(nameServersValue), comment ?? "", fromGroupPolicy);
    }

    // CA1416: ManagementBaseObject indexing is Windows-only. These two
    // methods are only ever called from WindowsSystem.InvokeNrptGet, which
    // runs after RequireWindows() — the net8.0 (Linux-testable) build never
    // reaches them. Suppressed here, not globally.
#pragma warning disable CA1416
    /// <summary>Parse the cmdletOutput of PS_DnsClientNrptRule.Get.
    /// Handles null (no rules), a single ManagementBaseObject, and an
    /// object[]/array of them. Anything else is ignored, never thrown on.</summary>
    public static IReadOnlyList<NrptRule> ParseCmdletOutput(object? output)
    {
        var rules = new List<NrptRule>();
        switch (output)
        {
            case null:
                break;
            case ManagementBaseObject single:
                if (ParseRuleFromCimObject(single) is { } r) rules.Add(r);
                break;
            case Array arr:
                foreach (var item in arr)
                    if (item is ManagementBaseObject mo && ParseRuleFromCimObject(mo) is { } r2)
                        rules.Add(r2);
                break;
        }
        return rules;
    }

    public static NrptRule? ParseRuleFromCimObject(ManagementBaseObject mo)
    {
        try
        {
            return ParseRuleFields(
                mo["Name"] as string,
                mo["Namespace"],
                mo["NameServers"],
                mo["DisplayName"] as string,
                mo["Comment"] as string,
                fromGroupPolicy: false);
        }
        catch { return null; }
    }
#pragma warning restore CA1416

    /// <summary>Parse one registry-stored NRPT rule (READ-ONLY fallback).
    /// Registry layout (MS-GPNRPT §2.2.2): subkey name is the rule GUID;
    /// "Name" is REG_MULTI_SZ (namespace list), "GenericDNSServers" is
    /// REG_SZ semicolon-delimited. "DisplayName"/"Comment" are read if
    /// present; absence is not an error — the fallback only needs Name,
    /// namespace and servers to list/conflict-check.</summary>
    public static NrptRule? ParseRegistryRule(
        string subkeyName, object? nameValue, object? genericDnsServers,
        string? displayName, string? comment, bool fromGroupPolicy)
    {
        if (string.IsNullOrWhiteSpace(subkeyName)) return null;
        var namespaces = ParseStringArray(nameValue);
        if (namespaces.Length == 0) return null;
        var ns = namespaces.Contains(".") ? "." : string.Join(",", namespaces);
        var servers = ParseGenericDnsServers(genericDnsServers);
        return new NrptRule(subkeyName.Trim(), displayName ?? "",
            ns, servers, comment ?? "", fromGroupPolicy);
    }
}
