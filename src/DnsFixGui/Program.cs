using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using DnsFix.Core;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace DnsFixGui;

/// <summary>
/// 0.4.1: ONE exe, two modes — this is the only app exe in the zip.
/// There is no separate DnsFix.exe any more (li 2026-12-10: "why are
/// there two exes, can it not be one?").
///
///   Double-click (no arguments) = open the GUI window (WinForms).
///   Run from PowerShell with arguments = CLI, exactly like the old
///   DnsFix.exe: detect / fix / unfix / install / uninstall / status /
///   emergency-recover / --service. The service also runs from this
///   same exe (binPath = "&lt;exe&gt;" --service).
///
/// Why WinExe + AttachConsole, not a console-subsystem exe: a console
/// exe would flash a black console window on every double-click, and
/// li would notice. A WinExe has no console of its own, so the GUI
/// path opens cleanly; the CLI path attaches to the PARENT console
/// (the PowerShell window it was started from) with AttachConsole(-1)
/// before any Console use, and falls back to AllocConsole only when
/// there is no parent console at all. AttachConsole must run first —
/// any Console.WriteLine before it would go nowhere.
/// Exit codes (CLI mode): 0 ok / nothing to do, 1 fix not applied or
/// refused (message explains why), 2 usage error / not Windows / not
/// admin where admin is required. GUI mode always returns 0 unless
/// the window itself fails to start (then a message box shows why).
/// </summary>
internal static class Program
{
    private const int AttachParentProcess = -1;

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool AttachConsole(int dwProcessId);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool AllocConsole();

    [STAThread]
    private static async Task<int> Main(string[] args)
    {
        // The mode decision lives in Core (CliDispatch.ModeFor) so it
        // is unit-tested, not just read. No arguments = GUI: never
        // attach a console here, double-click must open the window
        // and nothing else. --service runs under SCM: no console,
        // no GUI, no attach. Every other invocation is the CLI:
        // attach to the caller's console first, then run it.
        return CliDispatch.ModeFor(args) switch
        {
            CliDispatch.Mode.Gui => RunGui(),
            CliDispatch.Mode.Service => await RunServiceAsync(args),
            _ => await RunCliWithConsoleAsync(args),
        };
    }

    private static async Task<int> RunCliWithConsoleAsync(string[] args)
    {
        AttachCliConsole();
        return await RunCliAsync(args);
    }

    private static void AttachCliConsole()
    {
        try
        {
            if (!AttachConsole(AttachParentProcess))
                AllocConsole();
            try { Console.OutputEncoding = Encoding.UTF8; } catch { /* best effort */ }
        }
        catch { /* A console that cannot attach still prints via the fallback below. */ }
    }

    private static int RunGui()
    {
        ApplicationConfiguration.Initialize();
        try
        {
            var sys = new WindowsSystem();
            var store = new StateStore();
            var engine = new Engine(sys, store, new Settings());
            Application.Run(new MainForm(engine, sys, store));
            return 0;
        }
        catch (Exception ex)
        {
            // Last resort: the window itself failed to start. Show the
            // reason instead of dying silently — li is not expected to
            // read a console that does not exist for a WinExe.
            MessageBox.Show("启动失败：" + ex.Message, "v2rayN TUN DNS 修复",
                MessageBoxButtons.OK, MessageBoxIcon.Error);
            return 1;
        }
    }

    private static async Task<int> RunServiceAsync(string[] args)
    {
        var sys = new WindowsSystem();
        var store = new StateStore();
        var engine = new Engine(sys, store, new Settings());
        if (!sys.IsWindows)
        {
            Console.Error.WriteLine("The service runs on Windows 10/11 only.");
            return 2;
        }
        var host = Host.CreateDefaultBuilder(args)
            .UseWindowsService(o => o.ServiceName = sys.ServiceName)
            .ConfigureServices(s =>
            {
                s.AddSingleton<IWindowsSystem>(sys);
                s.AddSingleton(store);
                s.AddSingleton(engine);
                s.AddHostedService<Worker>();
            })
            .Build();
        await host.RunAsync();
        return 0;
    }

    // ---------- CLI (moved from the old DnsFix.exe, behaviour unchanged) ----------

    private static async Task<int> RunCliAsync(string[] args)
    {
        var sys = new WindowsSystem();
        var store = new StateStore();
        // Parse --mode BEFORE constructing the Engine: the Engine captures its
        // Settings at construction, so a later reassignment would silently
        // have no effect (this was a real bug in the first draft).
        var modeArg = Flag(args, "--mode");
        var settings = modeArg is null
            ? new Settings()
            : new Settings(Mode: NormaliseMode(modeArg));
        var engine = new Engine(sys, store, settings);

        if (args.Contains("--help") || args.Contains("-h"))
        {
            PrintHelp();
            return 0;
        }

        var cmd = args[0].ToLowerInvariant();
        var v2raynDir = Flag(args, "--v2rayn-dir");
        var dryRun = args.Contains("--dry-run");
        var force = args.Contains("--force");
        var json = args.Contains("--json");
        var apply = args.Contains("--apply");

        try
        {
            switch (cmd)
            {
                case "detect":
                {
                    var snap = await engine.DetectAsync(v2raynDir);
                    if (json)
                    {
                        Console.WriteLine(JsonSerializer.Serialize(snap, new JsonSerializerOptions { WriteIndented = true }));
                        return 0;
                    }
                    PrintSnapshot(snap);
                    return 0;
                }
                case "fix":
                {
                    var (applied, msg) = await engine.FixAsync(v2raynDir, dryRun, force, modeOverride: modeArg is null ? null : NormaliseMode(modeArg));
                    Console.WriteLine(msg);
                    return applied || dryRun ? 0 : 1;
                }
                case "unfix":
                {
                    var (ok, _, msg) = await engine.UnfixAsync();
                    Console.WriteLine(msg);
                    return ok ? 0 : 1;
                }
                case "status":
                    Console.Write(engine.Status());
                    return 0;
                case "install":
                    return Install(sys, store, v2raynDir);
                case "uninstall":
                    return Uninstall(sys, engine, store);
                case "emergency-recover":
                    return EmergencyRecover(sys, store, apply);
                default:
                    Console.Error.WriteLine($"Unknown command: {cmd}");
                    PrintHelp();
                    return 2;
            }
        }
        catch (PlatformNotSupportedException ex)
        {
            Console.Error.WriteLine(ex.Message);
            return 2;
        }
        catch (Exception ex)
        {
            // 0.2.1: never print a bare message again — "ERROR: 无效查询" cost
            // li a whole test round because it named no call and no cause.
            var msg = "ERROR: " + ex.Message;
            if (ex.InnerException is { } inner && inner.Message != ex.Message)
                msg += $" (inner: {inner.GetType().Name}: {inner.Message})";
            Console.Error.WriteLine(msg);
            return 1;
        }
    }

    private static string NormaliseMode(string mode) => mode.ToLowerInvariant() switch
    {
        "smart" => "Smart",
        "alwayssync" or "always" => "AlwaysSync",
        "detectonly" or "detect-only" => "DetectOnly",
        _ => throw new ArgumentException($"Unknown mode '{mode}'. Use Smart, AlwaysSync or DetectOnly."),
    };

    private static string? Flag(string[] args, string name)
    {
        for (var i = 0; i + 1 < args.Length; i++)
            if (args[i] == name) return args[i + 1];
        return null;
    }

    private static void PrintHelp()
    {
        Console.WriteLine("""
            v2rayN TUN DNS Fix 0.4.8 — Windows 10/11 only, x64.
              (no arguments)                       Open the GUI window.
              detect [--json] [--v2rayn-dir DIR]   Read-only: TUN state, NRPT, A/AAAA timings.
              fix [--dry-run] [--force] [--mode M] Diagnose, then create/update ONLY our own NRPT rule.
              unfix                                Remove ONLY our own NRPT rule.
              status                               Show state, mode, own rule, last diagnosis.
              install [--v2rayn-dir DIR]           Copy this single exe to Program Files, register + start the service.
              uninstall                            Stop service, remove our rule, delete the service and its Program Files folder.
              emergency-recover [--apply]          Preview our rules; --apply removes them (after review).
              --service                            Run as Windows Service.
            """);
    }

    private static void PrintSnapshot(DetectSnapshot snap)
    {
        Console.WriteLine($"OS: {snap.OsDescription} (Windows: {snap.IsWindows}, Admin: {snap.IsAdmin})");
        Console.WriteLine($"v2rayN: {snap.V2rayNExePath ?? "(not found)"}  Core: {snap.Core}");
        Console.WriteLine("TUN adapters:");
        foreach (var a in snap.TunAdapters)
            Console.WriteLine($"  {a.Name} Up={a.IsUp} IPv4=[{string.Join(",", a.IPv4Addresses)}] IPv6=[{string.Join(",", a.IPv6Addresses)}] DNS=[{string.Join(",", a.DnsServers)}]");
        if (snap.TunAdapters.Count == 0) Console.WriteLine("  (none)");
        Console.WriteLine($"NRPT rules: {snap.NrptRules.Count}, own rule: {(snap.OwnRule is null ? "(none)" : snap.OwnRule.Name + " -> " + string.Join(",", snap.OwnRule.NameServers))}");
        foreach (var c in snap.Conflicts) Console.WriteLine($"CONFLICT: {c.Kind}: {c.Detail}");
        Console.WriteLine("DNS timings (system resolver):");
        foreach (var t in snap.Timings)
            Console.WriteLine($"  {t.Domain} {t.QueryKind}: {t.Milliseconds} ms {(t.Success ? "" : "FAILED " + t.Error)}");
        Console.WriteLine("Note: " + snap.Notes);
    }

    // ---------- install / uninstall / emergency recovery (from old CLI) ----------

    private static int Install(IWindowsSystem sys, StateStore store, string? v2raynDir)
    {
        // 0.4.1: there is only ONE exe now (this one, single-file). The
        // source is the directory this exe runs from
        // (AppContext.BaseDirectory), NOT the current working directory.
        // ResolveSingleFileExe finds it (DnsFix.exe present, no
        // DnsFix.dll beside it) and Install copies ONLY that one file —
        // never the whole folder, which IS the v2rayN folder and would
        // copy v2rayN.exe and the cores into Program Files.
        var sourceDir = AppContext.BaseDirectory;
        var singleFileExe = ServiceInstaller.ResolveSingleFileExe(sourceDir);
        try
        {
            var (installed, installId) = ServiceInstaller.Install(
                sys, store, sourceDir, sys.ProgramFilesDir, v2raynDir, null, singleFileExe: singleFileExe);
            Console.WriteLine($"Installed to {installed} (InstallId {installId}).");
            Console.WriteLine("Service installed and started. It reconciles on network events only.");
            return 0;
        }
        catch (InvalidOperationException ex)
        {
            Console.Error.WriteLine("Install refused: " + ex.Message);
            return 1;
        }
    }

    private static int Uninstall(IWindowsSystem sys, Engine engine, StateStore store)
    {
        if (!sys.IsWindows) { Console.Error.WriteLine("Uninstall requires Windows 10/11."); return 2; }
        if (!sys.IsAdmin) { Console.Error.WriteLine("Administrator is required. Re-run elevated."); return 2; }
        try { sys.StopService(); } catch { /* already stopped */ }
        var (ok, _, msg) = engine.UnfixAsync().GetAwaiter().GetResult();
        Console.WriteLine(msg);
        // 0.2.1 FIX (audit): the old code deleted the service even when
        // the own rule could NOT be removed, orphaning the rule with no
        // service left to clean it. Abort here; the user runs
        // emergency-recover to remove the rule by InstallId instead.
        // 0.4.7: also abort when the state file still records a rule
        // GUID after cleanup — the listing could not confirm the rule
        // is gone (blind listing), so the record was kept on purpose.
        if (!ok || store.ReadState()?.OwnRuleGuid is not null)
        {
            Console.Error.WriteLine("Own NRPT rule could not be confirmed removed; service NOT deleted. Run: DnsFix emergency-recover --apply");
            return 1;
        }
        if (sys.ServiceExists())
        {
            try { sys.UninstallService(); Console.WriteLine("Service deleted."); }
            catch (Exception ex) { Console.Error.WriteLine("Service delete failed: " + ex.Message); return 1; }
        }
        else
        {
            Console.WriteLine("Service not present (already deleted).");
        }
        var (folderDeleted, folderReason) = ServiceInstaller.RemoveInstallDirectory(sys.ProgramFilesDir);
        if (folderDeleted) Console.WriteLine("Install folder removed.");
        else if (folderReason is not null) Console.Error.WriteLine("WARNING: " + folderReason);
        Console.WriteLine("Uninstalled. ProgramData state and logs are kept for inspection (see ProgramData\\v2rayN-DNS-Fix).");
        return 0;
    }

    private static int EmergencyRecover(IWindowsSystem sys, StateStore store, bool apply)
    {
        if (!sys.IsWindows) { Console.Error.WriteLine("Emergency recovery requires Windows 10/11."); return 2; }
        var installId = store.ReadInstallId();
        if (installId is null)
        {
            Console.Error.WriteLine("Owner record missing (owner.txt); do not delete any DNS rules automatically.");
            return 2;
        }
        var rules = sys.ListNrptRules();
        var own = rules.Where(r =>
        {
            var (_, parsed) = NrptOwnership.ParseComment(r.Comment);
            return string.Equals(parsed, installId, StringComparison.OrdinalIgnoreCase);
        }).ToList();
        Console.WriteLine($"Owned NRPT rules found: {own.Count}");
        foreach (var r in own)
            Console.WriteLine($"  {r.Name} namespace={r.Namespace} servers=[{string.Join(",", r.NameServers)}] display={r.DisplayName}");
        if (!apply)
        {
            Console.WriteLine("Preview only. No changes. Add --apply to disable the service and remove ONLY the rules above.");
            return 0;
        }
        if (!sys.IsAdmin) { Console.Error.WriteLine("Administrator is required for --apply."); return 2; }
        // Verify the service binary path before touching anything (adopted from the alpha).
        // 0.4.1: the service binary is this same single exe, DnsFix.exe.
        var expected = $"\"{Path.Combine(sys.ProgramFilesDir, "v2rayN-DNS-Fix", "DnsFix.exe")}\" --service";
        var actual = sys.ServiceBinaryPath();
        if (actual is not null && !string.Equals(actual, expected, StringComparison.OrdinalIgnoreCase))
        {
            Console.Error.WriteLine($"Service binary path mismatch (actual: {actual}). No changes.");
            return 2;
        }
        if (sys.ServiceExists())
        {
            try { sys.StopService(); } catch { /* best effort */ }
        }
        foreach (var r in own)
        {
            var fresh = sys.GetNrptRuleByGuid(r.Name);
            if (fresh is null || !string.Equals(NrptOwnership.ParseComment(fresh.Comment).InstallId, installId, StringComparison.OrdinalIgnoreCase))
            {
                Console.Error.WriteLine($"Ownership changed for {r.Name}; stopping. No broad deletion.");
                return 1;
            }
            sys.DeleteOwnRuleByGuid(fresh.Name, installId);
            Console.WriteLine($"Removed {fresh.Name}.");
        }
        var remaining = sys.ListNrptRules().Count(r =>
            string.Equals(NrptOwnership.ParseComment(r.Comment).InstallId, installId, StringComparison.OrdinalIgnoreCase));
        if (remaining > 0) { Console.Error.WriteLine("Ambiguous owned rule remains; inspect manually."); return 1; }
        Console.WriteLine("Owned rules removed. Other NRPT rules were not targeted.");
        return 0;
    }
}
