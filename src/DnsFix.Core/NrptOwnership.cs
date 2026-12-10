namespace DnsFix.Core;

/// <summary>
/// NRPT ownership rules. This is the safety-critical path: a rule is ours
/// ONLY if (a) its Name parses as the exact GUID we recorded, AND
/// (b) its Comment carries "Owner=v2rayN-DNS-Fix" AND our InstallId.
/// DisplayName is a friendly label and is NEVER used as identity —
/// the original ChatGPT draft confused DisplayName with Name, which is how
/// unrelated rules get deleted. Nothing in this file touches the system.
/// </summary>
public static class NrptOwnership
{
    public const string OwnerTag = "v2rayN-DNS-Fix";
    public const string DisplayName = "v2rayN TUN DNS Fix";
    public const string GlobalNamespace = ".";

    /// <summary>Comment written on every rule we create. Format is part of the contract.</summary>
    public static string BuildComment(string installId) =>
        $"Owner={OwnerTag}; InstallId={installId}";

    /// <summary>Parse "Owner=...; InstallId=..." comments. Returns nulls for missing keys.</summary>
    public static (string? Owner, string? InstallId) ParseComment(string? comment)
    {
        if (string.IsNullOrWhiteSpace(comment)) return (null, null);
        string? owner = null, installId = null;
        foreach (var part in comment.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var kv = part.Split('=', 2);
            if (kv.Length != 2) continue;
            if (kv[0].Equals("Owner", StringComparison.OrdinalIgnoreCase)) owner = kv[1];
            else if (kv[0].Equals("InstallId", StringComparison.OrdinalIgnoreCase)) installId = kv[1];
        }
        return (owner, installId);
    }

    /// <summary>Strict ownership test. Both the GUID and the comment must match.</summary>
    public static bool IsOwnRule(NrptRule rule, string ownRuleGuid, string installId)
    {
        if (!Guid.TryParse(rule.Name, out var ruleGuid)) return false;
        if (!Guid.TryParse(ownRuleGuid, out var ownGuid)) return false;
        if (ruleGuid != ownGuid) return false;
        var (owner, parsedInstallId) = ParseComment(rule.Comment);
        return string.Equals(owner, OwnerTag, StringComparison.Ordinal)
            && string.Equals(parsedInstallId, installId, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Find our rule among the rules currently on the system. Returns null when
    /// absent, and returns null (with <paramref name="ambiguous"/>=true) when the
    /// system state is inconsistent — e.g. the GUID exists but the comment was
    /// tampered with, or two rules claim the same GUID. In the ambiguous case the
    /// caller must NOT delete anything and must ask the user.
    /// </summary>
    public static NrptRule? FindOwnRule(IReadOnlyList<NrptRule> rules, string ownRuleGuid, string installId, out bool ambiguous)
    {
        ambiguous = false;
        NrptRule? found = null;
        foreach (var rule in rules)
        {
            if (!Guid.TryParse(rule.Name, out var ruleGuid)) continue;
            if (!Guid.TryParse(ownRuleGuid, out var ownGuid)) continue;
            if (ruleGuid != ownGuid) continue;
            // A rule claims our GUID. It is ours only if the comment also matches.
            var (owner, parsedInstallId) = ParseComment(rule.Comment);
            if (!string.Equals(owner, OwnerTag, StringComparison.Ordinal)
                || !string.Equals(parsedInstallId, installId, StringComparison.OrdinalIgnoreCase))
            {
                ambiguous = true;
                return null;
            }
            if (found is not null) { ambiguous = true; return null; } // duplicate GUID: impossible, treat as unsafe
            found = rule;
        }
        return found;
    }

    /// <summary>
    /// 0.4.7: find ALL our rules in a live listing by the Comment
    /// marker alone (Owner=v2rayN-DNS-Fix + this InstallId). Used
    /// when the state file lost the GUID: the live list is the truth,
    /// the state file is only a hint. 0.4.6's uninstall said
    /// "没有记录到自己的规则，不用删" while {3B88A720-...} was still
    /// live in PowerShell — because deletion looked ONLY at the
    /// recorded GUID. DisplayName is NEVER used here (a foreign rule
    /// could share the friendly label); Owner + InstallId in the
    /// Comment is the identity, same as IsOwnRule, minus the GUID.
    /// </summary>
    public static IReadOnlyList<NrptRule> FindOwnedRules(IReadOnlyList<NrptRule> rules, string installId)
    {
        var found = new List<NrptRule>();
        foreach (var rule in rules)
        {
            if (!Guid.TryParse(rule.Name, out _)) continue;
            var (owner, parsedInstallId) = ParseComment(rule.Comment);
            if (string.Equals(owner, OwnerTag, StringComparison.Ordinal)
                && string.Equals(parsedInstallId, installId, StringComparison.OrdinalIgnoreCase))
                found.Add(rule);
        }
        return found;
    }

    /// <summary>
    /// Conflict detection. A blocking conflict is any rule that would fight ours:
    /// another global "." rule, any group-policy NRPT rule covering ".", or a
    /// rule that looks like another VPN's. Our own rule is never a conflict.
    /// </summary>
    public static IReadOnlyList<NrptConflict> FindConflicts(IReadOnlyList<NrptRule> rules, string? ownRuleGuid, string installId)
    {
        var conflicts = new List<NrptConflict>();
        foreach (var rule in rules)
        {
            if (ownRuleGuid is not null && IsOwnRule(rule, ownRuleGuid, installId)) continue;
            var ns = rule.Namespace.Trim();
            if (ns is "." or "")
            {
                conflicts.Add(new NrptConflict(
                    rule.FromGroupPolicy ? "GroupPolicy" : "OtherGlobalRule",
                    $"Namespace '{ns}' is already claimed by rule '{rule.DisplayName}' (Name={rule.Name}, servers={string.Join(",", rule.NameServers)})."));
            }
            else if (rule.FromGroupPolicy)
            {
                // A GPO rule for a narrower namespace does not block a global rule,
                // but record it so the operator can see the machine is GPO-managed.
                conflicts.Add(new NrptConflict(
                    "GroupPolicy",
                    $"Group-policy NRPT rule exists for namespace '{ns}' (Name={rule.Name}). Global rule was not blocked, but the machine is GPO-managed — verify manually."));
            }
        }
        return conflicts;
    }

    /// <summary>Normalise a GUID string for comparison/storage: braces stripped, lower-case.</summary>
    public static string NormaliseGuid(string guid) =>
        Guid.TryParse(guid, out var g) ? g.ToString("D") : guid.Trim().Trim('{', '}').ToLowerInvariant();
}
