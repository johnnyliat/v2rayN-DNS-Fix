namespace DnsFix.Core;

/// <summary>
/// Service install/uninstall file work, extracted from Program.cs so it is
/// unit-testable (0.2.3).
///
/// 0.2.2 bug (seen on li's real machine 2026-12-10 11:25): Install() did
/// `File.Copy(exe, installed)` — ONE file. The publish is NOT single-file:
/// DnsFix.exe is a 151 KB apphost that needs DnsFix.dll, DnsFix.Core.dll,
/// DnsFix.runtimeconfig.json, DnsFix.deps.json and ~200 dependency DLLs
/// beside it. The service exe in C:\Program Files\v2rayN-DNS-Fix\ therefore
/// could not load its assemblies/runtimeconfig, the host never started, and
/// SCM reported 1053 ("service did not respond to start or control request
/// in timely fashion"). Install now copies the WHOLE publish directory and
/// verifies the required files exist in the destination BEFORE registering
/// the service; a missing runtimeconfig aborts the install with the missing
/// files named, and no broken service is ever registered.
/// </summary>
public static class ServiceInstaller
{
    public const string InstallDirName = "v2rayN-DNS-Fix";

    /// <summary>Files without which the installed apphost cannot start at
    /// all. Verified in the source publish folder AND in the destination
    /// before the service is registered.</summary>
    public static readonly string[] RequiredFiles =
    [
        "DnsFix.exe",
        "DnsFix.dll",
        "DnsFix.Core.dll",
        "DnsFix.runtimeconfig.json",
        "DnsFix.deps.json",
    ];

    /// <summary>Resolve the v2rayN install directory the way detect/fix do:
    /// explicit flag first, then the stored root, then the directory of a
    /// RUNNING v2rayN.exe, then the exe's own directory. Each candidate is
    /// accepted only if v2rayN.exe actually exists there. Returns null when
    /// nothing is found. 0.2.2 only tried flag-or-own-directory, so `install`
    /// from a publish subfolder failed with "v2rayN.exe not found" even
    /// while v2rayN was running.</summary>
    public static string? ResolveV2rayNRoot(string? flag, IWindowsSystem sys, StateStore store)
    {
        if (flag is not null && File.Exists(Path.Combine(flag, "v2rayN.exe")))
            return flag;
        var stored = store.ReadRoot();
        if (stored is not null && File.Exists(Path.Combine(stored, "v2rayN.exe")))
            return stored;
        var fromProcesses = sys.GetProcesses(["v2rayN.exe"])
            .FirstOrDefault(p => p.ExecutablePath is not null)?.ExecutablePath;
        if (fromProcesses is not null)
        {
            var dir = Path.GetDirectoryName(fromProcesses);
            if (dir is not null && File.Exists(Path.Combine(dir, "v2rayN.exe")))
                return dir;
        }
        var own = AppContext.BaseDirectory;
        return File.Exists(Path.Combine(own, "v2rayN.exe")) ? own : null;
    }

    /// <summary>Required publish files missing from <paramref name="dir"/>.</summary>
    public static IReadOnlyList<string> MissingRequiredFiles(string dir) =>
        RequiredFiles.Where(f => !File.Exists(Path.Combine(dir, f))).ToList();

    /// <summary>0.4.0: is this folder a SINGLE-FILE publish of the CLI?
    /// A folder publish has DnsFix.dll beside DnsFix.exe; a single-file
    /// publish has only the exe. Returns the exe path when single-file,
    /// null when it is a folder publish (whole-folder copy) or when
    /// DnsFix.exe is absent at all. The CLI's own install uses this to
    /// pick the copy mode: a single-file CLI must copy ONLY its own exe
    /// (the folder it runs from is the v2rayN folder — a whole-folder
    /// copy there would copy v2rayN itself into Program Files).</summary>
    public static string? ResolveSingleFileExe(string sourceDir)
    {
        var exe = Path.Combine(sourceDir, "DnsFix.exe");
        if (!File.Exists(exe)) return null;
        return File.Exists(Path.Combine(sourceDir, "DnsFix.dll")) ? null : exe;
    }

    /// <summary>Copy every file in the publish directory (recursively) to
    /// the destination. The publish is flat today (222 files, no subdirs),
    /// but a future publish could add a subfolder, so subdirectories are
    /// copied too rather than silently dropped.</summary>
    public static void CopyPublishFiles(string sourceDir, string destDir)
    {
        Directory.CreateDirectory(destDir);
        foreach (var file in Directory.GetFiles(sourceDir, "*", SearchOption.AllDirectories))
        {
            var rel = Path.GetRelativePath(sourceDir, file);
            var target = Path.Combine(destDir, rel);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(file, target, overwrite: true);
        }
    }

    /// <summary>True when an existing install directory contains only files
    /// this installer could have put there: no v2rayN.exe, no other .exe
    /// than DnsFix.exe / DnsFixGui.exe, no subdirectories. Used both to
    /// decide whether an existing directory may be reused by Install and
    /// whether Uninstall may delete it. A directory with foreign content
    /// is never reused or deleted — the user inspects it manually.</summary>
    public static bool IsOursInstallDirectory(string dir)
    {
        if (!Directory.Exists(dir)) return false;
        if (Directory.GetDirectories(dir).Length > 0) return false;
        foreach (var file in Directory.GetFiles(dir))
        {
            var name = Path.GetFileName(file);
            if (name.Equals("v2rayN.exe", StringComparison.OrdinalIgnoreCase)) return false;
            if (name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
                && !name.Equals("DnsFix.exe", StringComparison.OrdinalIgnoreCase)
                && !name.Equals("DnsFixGui.exe", StringComparison.OrdinalIgnoreCase)) return false;
        }
        return true;
    }

    /// <summary>Full install: resolve v2rayN, refuse if a service already
    /// exists, verify the publish folder, create (or reuse, see below) the
    /// protected directory, copy the whole publish folder, verify the
    /// destination, record root + InstallId, register + start the service.
    /// <paramref name="createProtectedDir"/> defaults to
    /// WindowsSystem.CreateProtectedDirectory; tests inject a plain
    /// Directory.CreateDirectory. Throws InvalidOperationException with the
    /// exact reason on any refusal — never registers a service that cannot
    /// start. If the protected directory already exists (li's 0.2.2 state:
    /// the broken install left C:\Program Files\v2rayN-DNS-Fix\ with a lone
    /// DnsFix.exe after he uninstalled the service), it is reused ONLY when
    /// IsOursInstallDirectory says it holds nothing foreign; otherwise the
    /// install refuses and the user inspects it.
    ///
    /// 0.4.0 single-file install: when <paramref name="singleFileExe"/> is
    /// given (the GUI's case — DnsFix.exe published as ONE file, sitting
    /// next to the single-file DnsFixGui.exe in the v2rayN folder), ONLY
    /// that one file is copied and verified. The whole-folder copy must
    /// NOT run there: the source directory is the v2rayN folder itself,
    /// and copying it whole would copy v2rayN.exe, the cores and every
    /// config into Program Files. A single-file exe needs no DLLs beside
    /// it, so the RequiredFiles check is replaced by "that one file
    /// exists". The whole-folder path (singleFileExe null) is unchanged
    /// and is what the CLI's own install still uses.</summary>
    public static (string InstalledExe, string InstallId) Install(
        IWindowsSystem sys, StateStore store, string sourceDir, string programFilesDir,
        string? v2raynDir, Func<string, string>? createProtectedDir = null,
        string? singleFileExe = null, Action<string>? log = null)
    {
        if (!sys.IsWindows) throw new PlatformNotSupportedException("Install requires Windows 10/11.");
        if (!sys.IsAdmin) throw new InvalidOperationException("Administrator is required. Re-run elevated.");
        var root = ResolveV2rayNRoot(v2raynDir, sys, store)
            ?? throw new InvalidOperationException(
                "v2rayN.exe not found: no --v2rayn-dir given, no stored root, and no running v2rayN.exe was found. "
                + "Start v2rayN, or pass --v2rayn-dir \"<folder containing v2rayN.exe>\".");
        // 0.4.6 LIVE LOG (li): each install step is logged the moment
        // it happens, with real paths — the GUI passes
        // Engine.EmitLog, so these go through the SAME LiveLog event
        // as detection and stream into the window live. The CLI
        // passes null and is unchanged (it prints its own lines).
        log?.Invoke($"找到 v2rayN：{root}");
        if (sys.ServiceExists())
            throw new InvalidOperationException("Service already exists; uninstall first.");
        string singleFileName;
        if (singleFileExe is not null)
        {
            singleFileName = Path.GetFileName(singleFileExe);
            if (!File.Exists(singleFileExe))
                throw new InvalidOperationException(
                    $"Single-file install: '{singleFileExe}' does not exist. "
                    + "Put DnsFix.exe next to DnsFixGui.exe in the v2rayN folder and try again.");
        }
        else
        {
            singleFileName = "";
            var missing = MissingRequiredFiles(sourceDir);
            if (missing.Count > 0)
                throw new InvalidOperationException(
                    $"Publish folder '{sourceDir}' is incomplete — missing: {string.Join(", ", missing)}. "
                    + "Refusing to register a service that cannot start. Copy the whole publish folder, not just DnsFix.exe.");
        }
        var dir = Path.Combine(programFilesDir, InstallDirName);
        string destDir;
        try
        {
            // CA1416: CreateProtectedDirectory is Windows-only. The
            // OperatingSystem.IsWindows() guard below is the documented
            // pattern the analyzer recognises — do not collapse this into
            // a null-coalescing delegate, it reintroduces the warning.
            if (createProtectedDir is not null) destDir = createProtectedDir(programFilesDir);
            else if (OperatingSystem.IsWindows()) destDir = WindowsSystem.CreateProtectedDirectory(programFilesDir);
            else throw new PlatformNotSupportedException("Install requires Windows 10/11.");
        }
        catch (InvalidOperationException ex) when (ex.Message.Contains("already exists", StringComparison.OrdinalIgnoreCase))
        {
            // 0.2.2 left the directory behind (its uninstall did not delete
            // it). Reuse it only if it holds nothing foreign.
            if (!IsOursInstallDirectory(dir))
                throw new InvalidOperationException(
                    $"Install directory '{dir}' already exists and contains files this installer did not put there. "
                    + "Inspect it manually; refusing to overwrite.", ex);
            destDir = dir;
        }
        string installedExe;
        if (singleFileExe is not null)
        {
            // Single file only — never the whole source directory (see the
            // doc comment above: the source dir is the v2rayN folder).
            var destExe = Path.Combine(destDir, singleFileName);
            var exeBytes = new FileInfo(singleFileExe).Length;
            log?.Invoke($"正在复制 {singleFileName}（{exeBytes} 字节）：{singleFileExe} → {destExe}");
            File.Copy(singleFileExe, destExe, overwrite: true);
            if (!File.Exists(destExe))
                throw new InvalidOperationException(
                    $"Copy to '{destDir}' is incomplete — {singleFileName} is missing after copy. Service NOT registered.");
            log?.Invoke($"已复制：{destExe}（{new FileInfo(destExe).Length} 字节）");
            installedExe = destExe;
        }
        else
        {
            log?.Invoke($"正在复制发布文件夹：{sourceDir} → {destDir}");
            CopyPublishFiles(sourceDir, destDir);
            var destMissing = MissingRequiredFiles(destDir);
            if (destMissing.Count > 0)
                throw new InvalidOperationException(
                    $"Copy to '{destDir}' is incomplete — missing after copy: {string.Join(", ", destMissing)}. "
                    + "Service NOT registered.");
            log?.Invoke($"已复制发布文件夹，目标文件齐全：{destDir}");
            installedExe = Path.Combine(destDir, "DnsFix.exe");
        }
        var installId = store.GetOrCreateInstallId();
        store.WriteRoot(root);
        // InstallService registers AND starts the service (sc.exe create +
        // start). If start fails it throws and the service stays created
        // but stopped — uninstall removes it. Do not delete the folder
        // here: the service record points at it, and uninstall is the
        // cleanup path.
        log?.Invoke($"正在注册并启动服务 V2rayNDnsFix：\"{installedExe}\" --service");
        sys.InstallService(installedExe);
        log?.Invoke($"服务 V2rayNDnsFix 已注册并启动（InstallId {installId}）。");
        return (installedExe, installId);
    }

    /// <summary>Delete the install directory, but only when it is ours
    /// (see IsOursInstallDirectory). Returns (deleted, reason): reason is
    /// null on success, a human-readable explanation when the directory was
    /// absent or refused. Never throws for a refused/absent directory — the
    /// caller reports it as a warning, it must not fail an otherwise clean
    /// uninstall.</summary>
    public static (bool Deleted, string? Reason) RemoveInstallDirectory(string programFilesDir)
    {
        var dir = Path.Combine(programFilesDir, InstallDirName);
        if (!Directory.Exists(dir)) return (false, null);
        if (!IsOursInstallDirectory(dir))
            return (false, $"Install directory '{dir}' contains files this installer did not put there; left in place for manual inspection.");
        try
        {
            Directory.Delete(dir, recursive: true);
            return (true, null);
        }
        catch (Exception ex)
        {
            return (false, $"Could not delete install directory '{dir}': {ex.GetType().Name}: {ex.Message}");
        }
    }
}
