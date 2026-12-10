namespace DnsFix.Core;

/// <summary>
/// The service operations the 0.3.0 GUI buttons call. They wrap the
/// SAME code the CLI commands use — ServiceInstaller.Install and
/// Engine.ApplyDirectAsync/UnfixAsync — not GUI duplicates: 0.4.7
/// restores the verified 0.2.3 path (see BUILD.md §0.4.7). The CLI
/// commands in DnsFix/Program.cs keep their own prints; the GUI
/// paths are verified by the tests here plus li's Windows run of
/// the GUI.
/// 0.4.7 (li's uninstall screenshot): a method's final summary is
/// RETURNED, never logged through <paramref name="log"/> — the
/// caller (MainForm) appends it once. Logging it here too printed
/// it twice ("已卸载：…" twice in li's log). Step lines ARE logged
/// here, live, as they happen.
/// </summary>
public static class GuiServiceControl
{
    /// <summary>0.4.1: there is only ONE exe now — this one. Install
    /// copies THAT one file to Program Files — never the whole folder
    /// it runs from (that folder IS the v2rayN folder; copying it whole
    /// would copy v2rayN itself). Returns a plain-Chinese result.
    /// <paramref name="guiBaseDir"/> is AppContext.BaseDirectory by
    /// default; tests pass a temp dir holding a fake DnsFix.exe.
    /// 0.4.6 LIVE LOG (li: install/uninstall showed only 2 summary
    /// lines while detection scrolled detailed code): every step is
    /// logged through <paramref name="log"/> the moment it happens —
    /// finding the exe, finding v2rayN, copying, registering and
    /// starting the service — with real paths and values. The GUI
    /// passes Engine.EmitLog, so the lines go through the SAME
    /// LiveLog event as detection (live-streamed to the window,
    /// plus diagnostic.log). A step that fails logs its real error
    /// and stops — the returned summary is the LAST line, never the
    /// only one.</summary>
    public static (bool Ok, string Message) Install(IWindowsSystem sys, StateStore store, string? guiBaseDir = null, Action<string>? log = null)
    {
        try
        {
            var baseDir = guiBaseDir ?? AppContext.BaseDirectory;
            // The single exe IS DnsFix.exe: when running for real it is
            // Environment.ProcessPath; in tests the caller passes a temp
            // dir holding a fake DnsFix.exe, so resolve from the dir.
            var ownExe = guiBaseDir is null
                ? (Environment.ProcessPath ?? Path.Combine(baseDir, "DnsFix.exe"))
                : Path.Combine(baseDir, "DnsFix.exe");
            log?.Invoke($"正在找 DnsFix.exe：{ownExe}");
            if (!File.Exists(ownExe))
            {
                log?.Invoke("安装失败：没找到 DnsFix.exe。");
                return (false, "安装失败：没找到 DnsFix.exe。请把 DnsFix.exe 放在 v2rayN 文件夹里（跟 v2rayN.exe 在一起），再点安装。");
            }
            var exeBytes = new FileInfo(ownExe).Length;
            log?.Invoke($"找到 DnsFix.exe：{ownExe}（{exeBytes} 字节，单文件）");
            var root = ServiceInstaller.ResolveV2rayNRoot(null, sys, store);
            if (root is null)
            {
                log?.Invoke("安装失败：找不到 v2rayN——没有在运行的 v2rayN.exe，也没有存过的 v2rayN 文件夹。");
                return (false, "安装失败：找不到 v2rayN。请先打开 v2rayN，或者把 DnsFix.exe 放在 v2rayN 文件夹里（跟 v2rayN.exe 在一起），再点安装。");
            }
            // Root found — ServiceInstaller.Install logs "找到 v2rayN"
            // itself (once) before it copies; logging it here too
            // would print the same line twice.
            var (installed, _) = ServiceInstaller.Install(
                sys, store, baseDir, sys.ProgramFilesDir, root, null, singleFileExe: ownExe, log: log);
            // 0.4.7: the summary is RETURNED, not logged — MainForm
            // appends it once. Logging it here too printed
            // "服务已装好并启动：…" twice in li's 0.4.6 log (once
            // with InstallId, once without).
            return (true, $"服务已装好并启动：{installed}");
        }
        catch (Exception ex)
        {
            log?.Invoke("安装失败：" + ex.Message);
            return (false, "安装失败：" + ex.Message);
        }
    }

    /// <summary>Uninstall, 0.4.7: stop the service, remove ONLY our
    /// rule(s), delete the service, delete the install folder,
    /// delete the state/log folder — the same steps as the manual
    /// clean, with a verification after EACH step. Mirrors the CLI
    /// uninstall abort rule: if our rule cannot be removed (or
    /// cannot be confirmed gone), the service is NOT deleted
    /// (otherwise the rule would be orphaned with nothing left to
    /// clean it). Returns (ok, message); the message is the summary,
    /// printed ONCE by the caller — never logged here (0.4.6
    /// printed it twice). Ok=false means the uninstall stopped
    /// partway; the message says what was done, what is still
    /// there, and the manual step. Ok=true means it ran to
    /// completion; the summary lists only verified facts.</summary>
    public static async Task<(bool Ok, string Message)> UninstallAsync(
        IWindowsSystem sys, Engine engine, StateStore store, Action<string>? log = null)
    {
        if (!sys.IsWindows) return (false, "卸载需要 Windows 10/11。");
        if (!sys.IsAdmin) return (false, "卸载需要管理员权限。");
        var installId = store.ReadInstallId();
        var installDir = Path.Combine(sys.ProgramFilesDir, ServiceInstaller.InstallDirName);

        // 1. Stop the service, verify it is stopped. A running
        // service would re-apply the rule within seconds (worker
        // reconcile), so a service that will not stop aborts the
        // whole uninstall here — nothing has been touched yet.
        var serviceExisted = sys.ServiceExists();
        if (serviceExisted)
        {
            log?.Invoke("正在停止服务 V2rayNDnsFix…");
            try { sys.StopService(); }
            catch (Exception ex) { log?.Invoke($"停服务失败（{ex.Message}），看看是不是已经停了…"); }
            var afterStop = sys.ServiceStatus();
            if (afterStop == "Running")
            {
                log?.Invoke("卸载停在这里：服务停不下来，规则和服务都没动。");
                return (false, "服务停不下来，卸载停在这里，规则和服务都没动。请先在「服务」里手动停掉 V2rayNDnsFix，再点一次卸载。");
            }
            log?.Invoke(afterStop == "Stopped" ? "服务已停（已确认）。"
                : afterStop == "NotInstalled" ? "服务已经不在了。"
                : $"服务状态查不到（{afterStop}），继续卸载，删规则时会再确认。");
        }
        else
        {
            log?.Invoke("服务已经不在了，不用停。");
        }

        // 2. Delete OUR rules by live scan, verify none remain.
        // UnfixAsync scans by Comment marker even with an empty
        // state (0.4.7) and returns how many it deleted. A rule
        // still there afterwards aborts the uninstall BEFORE the
        // service is deleted.
        var removed = 0;
        var ruleConfirmed = installId is not null;
        if (installId is null)
        {
            log?.Invoke("没有安装记录（owner.txt 不在），没法按备注找规则；如果 PowerShell 里还能看到本程序的规则，请手动删。");
        }
        else
        {
            log?.Invoke("正在按备注找自己的 NRPT 规则（Owner=v2rayN-DNS-Fix）…");
            var (ok, n, msg) = await engine.UnfixAsync();
            removed = n;
            log?.Invoke(msg);
            if (!ok)
            {
                log?.Invoke("卸载停在这里：规则删不掉，服务没有删。");
                // 0.4.2 guard (kept): the failure message must point
                // at the CLI emergency-recover, not at the removed
                // GUI "暂停 + 紧急恢复" link. When the GUID is known,
                // the direct PowerShell delete is listed first (it
                // uses the cmdlet, which works even when our own
                // listing is blind).
                var kept = store.ReadState()?.OwnRuleGuid;
                var manual = kept is not null
                    ? $"请在 PowerShell 里跑 Remove-DnsClientNrptRule -Name \"{kept}\" -Force 删掉它，或跑 DnsFix.exe emergency-recover --apply，再试一次。"
                    : "请在 PowerShell 里跑 DnsFix.exe emergency-recover --apply，再试一次。";
                return (false, "自己的规则删不掉，服务没有删（免得规则没人清理）。" + msg + manual);
            }
            // Verify: re-scan the LIVE list. The delete may have
            // reported success while a rule is still there — the
            // re-scan is the truth, not the delete's return.
            IReadOnlyList<NrptRule> remaining;
            try { remaining = NrptOwnership.FindOwnedRules(sys.ListNrptRules(), installId); }
            catch (Exception ex)
            {
                log?.Invoke("卸载停在这里：规则删完后复查失败，列表读不出来（" + ex.Message + "），没法确认。");
                return (false, "规则删完后复查失败：NRPT 列表读不出来，没法确认规则删干净。服务已停，其他都没动。请在 PowerShell 里跑 Get-DnsClientNrptRule 确认，再点一次卸载。");
            }
            if (remaining.Count > 0)
            {
                var guids = string.Join("，", remaining.Select(r => r.Name));
                log?.Invoke($"规则还在，没删掉：{guids}");
                return (false,
                    $"规则还在，没删掉：{guids}。服务已停，服务和文件夹都没删。"
                    + $"请在 PowerShell 里跑 Remove-DnsClientNrptRule -Name \"{remaining[0].Name}\" -Force 删掉它，再点一次卸载。");
            }
            // The record is kept only when the listing could not
            // confirm absence (blind listing) — then the rule MIGHT
            // still be there even though the scan found nothing.
            // Abort before deleting the service: it is the only
            // remaining cleaner for that rule.
            var keptGuid = store.ReadState()?.OwnRuleGuid;
            if (keptGuid is not null)
            {
                log?.Invoke($"卸载停在这里：规则在列表里没找到，但状态文件还记得规则 {keptGuid}（列表可能没读全），不敢说干净。");
                return (false,
                    $"规则在 NRPT 列表里没找到，但状态文件还记得规则 {keptGuid}，列表可能没读全，不敢说干净。"
                    + "服务已停，其他都没动。请在 PowerShell 里跑 Get-DnsClientNrptRule 看一眼："
                    + $"如果还在，跑 Remove-DnsClientNrptRule -Name \"{keptGuid}\" -Force 删掉，再点一次卸载。");
            }
        }

        // 3. Delete the service, verify it is gone.
        if (serviceExisted)
        {
            log?.Invoke("正在删除服务 V2rayNDnsFix…");
            try
            {
                sys.UninstallService();
            }
            catch (Exception ex)
            {
                log?.Invoke("删服务失败：" + ex.Message);
                return (false, "删服务失败：" + ex.Message + "规则已删，服务还在。请手动删服务（sc.exe delete V2rayNDnsFix）。");
            }
            if (sys.ServiceExists())
            {
                log?.Invoke("卸载停在这里：服务删完还在。");
                return (false, "服务删完还在，卸载停在这里。规则已删。请手动删服务（sc.exe delete V2rayNDnsFix），再点一次卸载。");
            }
            log?.Invoke("服务已删（已确认）。");
        }
        else
        {
            log?.Invoke("服务已经不在了，不用删。");
        }

        // 4. Delete the install folder, verify it is gone.
        var folderExisted = Directory.Exists(installDir);
        if (!folderExisted)
        {
            log?.Invoke("安装文件夹已经不在了，不用删。");
        }
        else
        {
            log?.Invoke($"正在删除安装文件夹：{installDir}");
            var (deleted, reason) = ServiceInstaller.RemoveInstallDirectory(sys.ProgramFilesDir);
            if (!Directory.Exists(installDir))
            {
                log?.Invoke("安装文件夹已删（已确认）。");
            }
            else
            {
                log?.Invoke("安装文件夹删不掉：" + (reason ?? "还在。") + $"（RemoveInstallDirectory 返回 deleted={deleted}）");
                return (false, "安装文件夹删不掉：" + (reason ?? "还在。") + "服务和规则已删。" + $"请手动删除 {installDir}。");
            }
        }

        // 5. Delete the state/log folder, verify it is gone. This is
        // what the manual clean does: a fresh test starts with no
        // leftover state (a new InstallId is created on the next
        // install). Deleted LAST and nothing is logged after it —
        // the summary below is RETURNED, not logged, so no log line
        // recreates the folder. (StateStore recreates the dir on
        // write, but only an explicit later action writes.)
        var stateExisted = Directory.Exists(store.BaseDir);
        if (!stateExisted)
        {
            log?.Invoke("状态文件夹已经不在了，不用删。");
        }
        else
        {
            log?.Invoke($"正在删除状态文件夹：{store.BaseDir}");
            var (deleted, reason) = store.DeleteDataDirectory();
            if (!Directory.Exists(store.BaseDir))
            {
                log?.Invoke("状态文件夹已删（已确认）。");
            }
            else
            {
                log?.Invoke("状态文件夹删不掉：" + (reason ?? "还在。") + $"（DeleteDataDirectory 返回 deleted={deleted}）");
                return (false, "状态文件夹删不掉：" + (reason ?? "还在。") + "其他都已删。" + $"请手动删除 {store.BaseDir}。");
            }
        }

        // 6. Summary ONCE, returned only (MainForm appends it),
        // built from verified facts only. The canonical case reads
        // exactly: "已卸载干净：服务已删，规则已删，安装文件夹已删，
        // 状态已清。" When there was no install record the rule
        // could not be verified by marker scan, so the prefix says
        // so instead of claiming "干净".
        var parts = new List<string>
        {
            serviceExisted ? "服务已删" : "服务本来就没装",
            installId is null ? "规则没法确认（没有安装记录）"
                : removed > 0 ? "规则已删" : "规则本来就没有",
            folderExisted ? "安装文件夹已删" : "安装文件夹本来就没有",
            stateExisted ? "状态已清" : "状态本来就干净",
        };
        var summary = (ruleConfirmed
            ? "已卸载干净："
            : "已卸载，但规则没法确认：") + string.Join("，", parts) + "。";
        return (true, summary);
    }

    /// <summary>Start the service if it is installed but stopped.
    /// 0.4.6: logs each step through <paramref name="log"/> (the GUI
    /// passes Engine.EmitLog — the same LiveLog event as detection).</summary>
    public static (bool Ok, string Message) StartService(IWindowsSystem sys, Action<string>? log = null)
    {
        if (!sys.IsWindows) return (false, "需要 Windows 10/11。");
        if (!sys.IsAdmin) return (false, "需要管理员权限。");
        if (!sys.ServiceExists()) return (false, "服务还没装，先点「安装 TUN 补丁」。");
        if (sys.ServiceStatus() == "Running") return (true, "服务已经在跑了，不用再启动。");
        log?.Invoke("正在启动服务 V2rayNDnsFix…");
        try
        {
            sys.StartService();
            // 0.4.7: the result is RETURNED, not logged — MainForm
            // appends it once. (Same duplication as Install's
            // summary in 0.4.6.)
            return (true, "服务已启动。");
        }
        catch (Exception ex)
        {
            log?.Invoke("启动服务失败：" + ex.Message);
            return (false, "启动服务失败：" + ex.Message);
        }
    }

    /// <summary>Rules this install owns, by InstallId in the comment —
    /// the preview emergency-recover shows BEFORE deleting anything
    /// (the GUI no longer offers this — CLI only since 0.4.2).
    /// Empty list when there is no InstallId (nothing installed
    /// yet) — deleting is then refused, never guessed.</summary>
    public static IReadOnlyList<NrptRule> PausePreview(IWindowsSystem sys, StateStore store)
    {
        var installId = store.ReadInstallId();
        if (installId is null) return [];
        return sys.ListNrptRules()
            .Where(r => string.Equals(
                NrptOwnership.ParseComment(r.Comment).InstallId, installId,
                StringComparison.OrdinalIgnoreCase))
            .ToList();
    }

    /// <summary>Pause + emergency recover, after the user confirmed the
    /// preview: stop the service (best effort — a stopped service must
    /// not block the cleanup), then delete ONLY the previewed own rules,
    /// each re-read by GUID immediately before deletion. Returns
    /// (removed count, plain-Chinese message). Other rules are never
    /// touched.</summary>
    public static (int Removed, string Message) PauseAndRecover(IWindowsSystem sys, StateStore store)
    {
        var installId = store.ReadInstallId();
        if (installId is null) return (0, "没有安装记录，删不了（也就不敢乱删别人的规则）。");
        try { sys.StopService(); } catch { /* best effort */ }
        var own = PausePreview(sys, store);
        if (own.Count == 0) return (0, "服务已停；没有找到属于本程序的规则，不用删。");
        var removed = 0;
        foreach (var rule in own)
        {
            var fresh = sys.GetNrptRuleByGuid(rule.Name);
            if (fresh is null
                || !string.Equals(NrptOwnership.ParseComment(fresh.Comment).InstallId, installId,
                    StringComparison.OrdinalIgnoreCase))
                return (removed, $"删到一半停下了：有一条规则的归属变了（{rule.Name}），剩下的没敢动，请看日志。");
            sys.DeleteOwnRuleByGuid(fresh.Name, installId);
            removed++;
        }
        return (removed, $"服务已停，已删掉 {removed} 条属于本程序的规则，其他规则没动。");
    }

    /// <summary>Last N lines of the service diagnostic log, for
    /// service debugging only. The GUI window (0.4.1) deliberately
    /// does NOT use it: its transcript is live and display-only.
    /// button. Never throws: a missing log is "暂无日志", not an error.</summary>
    public static IReadOnlyList<string> ReadLogTail(StateStore store, int lines = 50)
    {
        try
        {
            if (!File.Exists(store.LogPath)) return ["暂无日志（服务还没写过日志）。"];
            var all = File.ReadAllLines(store.LogPath);
            return all.Length <= lines ? all : all[^lines..];
        }
        catch (Exception ex)
        {
            return [$"读日志失败：{ex.Message}"];
        }
    }
}
