namespace DnsFix.Core;

/// <summary>
/// All text the 0.4.0 GUI shows, in plain Chinese, computed from a
/// DetectSnapshot + service state + diagnosis result. No WinForms
/// dependency, so it is unit tested here in Core: the form itself is a
/// thin shell that calls the Engine and displays what this class returns.
///
/// 0.4.0 rules (li's exact wording, 2026-12-10):
/// - Status lines are EXACTLY "v2rayN TUN 开关状态：开启/关闭" and
///   "v2rayN TUN 补丁状态：开启/关闭" (li 2026-12-10, 0.4.4 final wording). No ✓/✗ anywhere (li: the text
///   alone is clear enough). The form splits each line into a name part
///   and a value part so it can align them in a TableLayoutPanel — see
///   StatusLines returning (Name, Value) pairs, never a pre-joined
///   string with spaces for alignment (spaces break in other fonts).
/// - No "已刷新。" line anywhere: a refresh that changes nothing says
///   nothing. There is no "refreshed" text in this file at all, and a
///   test (NoRefreshedLine_Anywhere) fails the build if the string ever
///   comes back in the GUI/Core sources.
/// - Button 3 (detect, BEFORE install) and button 4 (re-check, AFTER
///   install) share the measurement but NOT the conclusion: the same
///   DiagnosisResult is rendered through DiagnoseMode, and the two modes
///   return different plain-Chinese conclusions. See DiagnoseVerdict.
/// </summary>
public static class GuiPresenter
{
    /// <summary>Which question the diagnosis is answering. The
    /// measurement is identical; only the conclusion text differs.</summary>
    public enum DiagnoseMode
    {
        /// <summary>Button 3, before installing: is there a problem?</summary>
        BeforeInstall,
        /// <summary>Button 4, after installing: is it fixed now?</summary>
        AfterInstall,
    }

    /// <summary>The two status lines + the last-check line, each split
    /// into the name part (left column) and the value part (right
    /// column) so the form can align the values vertically. Values are
    /// only "开启" / "关闭" for the two state lines.
    /// 0.4.7: "v2rayN TUN 补丁状态" means the NRPT RULE is present
    /// right now (snap.OwnRule != null) — NOT whether the service is
    /// installed/running. The service stays installed and running
    /// while TUN is off (it waits to re-apply the rule), so the old
    /// service-based value said 开启 while the rule was already
    /// gone — li turned TUN off, saw 开启, and rightly asked why.
    /// The service state is still shown in the log detail when the
    /// line flips (see ServiceChangeDetail), but the VALUE is the
    /// rule, because the rule is what actually affects DNS.</summary>
    public sealed record StatusLines(
        string TunName, string TunValue,
        string ServiceName, string ServiceValue);

    public static StatusLines Lines(DetectSnapshot snap)
    {
        var tunUp = snap.TunAdapters.Any(a => a.IsUp);
        var rulePresent = snap.OwnRule is not null;
        return new StatusLines(
            "v2rayN TUN 开关状态", tunUp ? "开启" : "关闭",
            "v2rayN TUN 补丁状态", rulePresent ? "开启" : "关闭");
    }

    /// <summary>0.4.7: the log line for a 补丁状态 flip, or null
    /// when nothing flipped. TUN-off / TUN-on flips get the exact
    /// lines li asked for ("TUN 已关闭，规则已自动删除。" /
    /// "TUN 已开启，规则已自动写好。") so he can SEE the rule was
    /// cleared / re-applied without opening PowerShell. Any other
    /// flip gets a plain-Chinese line with proper punctuation —
    /// 0.4.6 printed "TUN 补丁：开启 → 关闭服务已停（装了，但现在
    /// 没在跑）。" (missing "，" and "。" between 关闭 and 服务已停);
    /// the value, the comma, the detail and the final "。" are all
    /// separate here, so that garble cannot come back.</summary>
    public static string? PatchFlipLogLine(string oldValue, string newValue, string tunValue, string serviceStatus)
    {
        if (oldValue == newValue) return null;
        if (newValue == "关闭" && tunValue == "关闭") return "TUN 已关闭，规则已自动删除。";
        if (newValue == "开启" && tunValue == "开启") return "TUN 已开启，规则已自动写好。";
        if (newValue == "关闭") return $"TUN 补丁：{oldValue} → {newValue}，规则已不在。{ServiceChangeDetail(serviceStatus)}。";
        return $"TUN 补丁：{oldValue} → {newValue}，规则已生效。";
    }

    /// <summary>Detail for a status line when it changes, for the log
    /// only (the status line itself stays binary). Stopped vs
    /// not-installed is the difference li needs when the service line
    /// flips to 关闭: "服务已停" vs "服务还没装".</summary>
    public static string ServiceChangeDetail(string serviceStatus) => serviceStatus switch
    {
        "Running" => "服务在跑",
        "Stopped" => "服务已停（装了，但现在没在跑）",
        "NotInstalled" => "服务还没装",
        _ => "服务状态不明（查不到服务）",
    };

    /// <summary>One diagnosis verdict: the line for the scrolling log
    /// and the short value for the third status line
    /// ("v2rayN TUN 检测结果："). The judgement is computed from the
    /// samples by SystemDiagnosis.JudgeAaaaa — A_AAAA P95 &gt;= 3,000 ms
    /// or any A_AAAA sample timed out = 异常, otherwise 正常 (0.4.5,
    /// li's rule) — NOT from result.Reproduced: a hand-built or stale
    /// flag must never override the measured evidence, and the GUI,
    /// `detect` and the Smart gate must all judge the same samples
    /// the same way. StatusValue is the SAME for both buttons (see
    /// DiagnoseMode): the two buttons run the SAME measurement, only
    /// the LogLine conclusion differs by mode.
    /// 0.4.5 (li, 2026-12-10): the third status line shows ONLY the
    /// state — "异常" or "正常" — never a number. The number lives in
    /// the scrolling log: LogSummary is the one-line log summary
    /// built from the same measured time ("A_AAAA 耗时 11,095 ms");
    /// it is null when nothing was measured (TUN off / inconclusive
    /// / no successful A_AAAA sample), so the form must not print a
    /// fake summary line for those cases.</summary>
    public sealed record DiagnoseVerdict(string LogLine, string StatusValue, string? LogSummary);

    public static DiagnoseVerdict Verdict(DiagnosisResult result, DiagnoseMode mode, long slowThresholdMs = 3000)
    {
        if (!result.TunRunning)
        {
            var line = mode == DiagnoseMode.BeforeInstall
                ? "TUN 没开，测不了：先在 v2rayN 里打开 TUN，再点「检测 TUN 是否有问题」。"
                : "TUN 没开，检测不了：先在 v2rayN 里打开 TUN，再点「检测 TUN 是否修复好」。";
            return new DiagnoseVerdict(line, "TUN 没开，测不了", null);
        }
        if (result.Inconclusive || !result.Samples.Any(s => s.Success))
        {
            return new DiagnoseVerdict(
                "这次没测出来：没有一次查询成功，可能是没联网。等网络好了再测一次。",
                "没测出来", null);
        }
        var judgement = SystemDiagnosis.JudgeAaaaa(result.Samples, slowThresholdMs);
        if (judgement == SystemDiagnosis.AaaaaJudgement.NotMeasured)
        {
            return new DiagnoseVerdict(
                "这次没测出来：没有跑到 A_AAAA 查询，再测一次。",
                "没测出来", null);
        }
        var okAaaaa = result.Samples
            .Where(s => s.QueryKind == "A_AAAA" && s.Success)
            .Select(s => s.Milliseconds)
            .ToList();
        var failedAaaaa = result.Samples.Count(s => s.QueryKind == "A_AAAA" && !s.Success);
        var worstAaaaa = okAaaaa.Count > 0 ? okAaaaa.Max() : 0;
        var summary = okAaaaa.Count > 0 ? $"A_AAAA 耗时 {worstAaaaa:N0} ms" : null;
        if (judgement == SystemDiagnosis.AaaaaJudgement.Abnormal)
        {
            // Slow P95, or an A_AAAA sample timed out / gave no
            // answer. The LogLine keeps the button-context conclusion
            // ("有问题，建议安装" / "还没修好") and says WHY it was
            // judged 异常 — the status line itself is just "异常".
            if (failedAaaaa > 0)
            {
                return mode == DiagnoseMode.BeforeInstall
                    ? new DiagnoseVerdict(
                        okAaaaa.Count > 0
                            ? $"有问题：A_AAAA 有 {failedAaaaa} 次没返回（超时），最慢成功 {worstAaaaa:N0} 毫秒，建议安装。"
                            : $"有问题：A_AAAA {failedAaaaa} 次都没返回（超时），建议安装。",
                        "异常", summary)
                    : new DiagnoseVerdict(
                        okAaaaa.Count > 0
                            ? $"还没修好：A_AAAA 有 {failedAaaaa} 次没返回（超时），最慢成功 {worstAaaaa:N0} 毫秒。请先确认上面「v2rayN TUN 补丁状态」是开启，再点一次「安装 TUN 补丁」；还不行就把日志发我。"
                            : $"还没修好：A_AAAA {failedAaaaa} 次都没返回（超时）。请先确认上面「v2rayN TUN 补丁状态」是开启，再点一次「安装 TUN 补丁」；还不行就把日志发我。",
                        "异常", summary);
            }
            return mode == DiagnoseMode.BeforeInstall
                ? new DiagnoseVerdict(
                    $"有问题，A_AAAA 约 {worstAaaaa:N0} 毫秒（超过 {slowThresholdMs:N0} 毫秒，就是那个 11 秒卡顿），建议安装。",
                    "异常", summary)
                : new DiagnoseVerdict(
                    $"还没修好，A_AAAA 仍约 {worstAaaaa:N0} 毫秒。请先确认上面「v2rayN TUN 补丁状态」是开启，再点一次「安装 TUN 补丁」；还不行就把日志发我。",
                    "异常", summary);
        }
        return mode == DiagnoseMode.BeforeInstall
            ? new DiagnoseVerdict(
                $"没问题，不用安装：A_AAAA 最慢 {worstAaaaa:N0} 毫秒，没超过 {slowThresholdMs:N0} 毫秒。",
                "正常", summary)
            : new DiagnoseVerdict(
                $"已修好，A_AAAA 约 {worstAaaaa:N0} 毫秒。",
                "正常", summary);
    }
}
