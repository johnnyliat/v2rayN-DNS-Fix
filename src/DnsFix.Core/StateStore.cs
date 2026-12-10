using System.Text.Json;

namespace DnsFix.Core;

/// <summary>
/// Durable state under %ProgramData%\v2rayN-DNS-Fix (or $DNSFIX_DATA_DIR for
/// tests / non-admin runs). Split the way the C++ alpha did, because the split
/// is the recovery mechanism:
///   owner.txt  — InstallId GUID alone. Cleanup/emergency recovery needs ONLY
///                this file; if root.txt is corrupt, recovery still works.
///   root.txt   — bound v2rayN directory (plain path, one line).
///   state.json — own NRPT rule GUID + servers + mode + last diagnosis + dirty flag.
///   diagnostic.log — append-only, rotated at 512 KiB (alpha's limit, kept).
/// Nothing here ever contains node credentials, UUIDs, or subscription URLs.
/// Writes are atomic (write temp file, flush, rename) so a crash cannot leave
/// a half-written state that claims a rule exists that does not.
/// </summary>
public sealed class StateStore
{
    public string BaseDir { get; }
    public string OwnerPath => Path.Combine(BaseDir, "owner.txt");
    public string RootPath => Path.Combine(BaseDir, "root.txt");
    public string StatePath => Path.Combine(BaseDir, "state.json");
    public string LogPath => Path.Combine(BaseDir, "diagnostic.log");

    public StateStore(string? baseDirOverride = null)
    {
        BaseDir = baseDirOverride
            ?? Environment.GetEnvironmentVariable("DNSFIX_DATA_DIR")
            ?? (OperatingSystem.IsWindows()
                ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "v2rayN-DNS-Fix")
                : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".config", "v2rayN-DNS-Fix"));
        Directory.CreateDirectory(BaseDir);
    }

    private static void WriteAtomic(string path, string content)
    {
        // 0.4.7: the dir may have been deleted by a clean uninstall
        // while this process kept running (the GUI uninstalls, then
        // li clicks Install again in the same window). Recreate it
        // instead of failing with DirectoryNotFoundException.
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var tmp = path + ".tmp-" + Guid.NewGuid().ToString("N");
        File.WriteAllText(tmp, content);
        File.Move(tmp, path, overwrite: true);
    }

    public string GetOrCreateInstallId()
    {
        if (File.Exists(OwnerPath))
        {
            var existing = File.ReadAllText(OwnerPath).Trim();
            if (Guid.TryParse(existing, out _)) return NrptOwnership.NormaliseGuid(existing);
        }
        var id = Guid.NewGuid().ToString("D");
        WriteAtomic(OwnerPath, id);
        return id;
    }

    public string? ReadInstallId()
    {
        if (!File.Exists(OwnerPath)) return null;
        var text = File.ReadAllText(OwnerPath).Trim();
        return Guid.TryParse(text, out _) ? NrptOwnership.NormaliseGuid(text) : null;
    }

    public void WriteRoot(string root) => WriteAtomic(RootPath, root);
    public string? ReadRoot() => File.Exists(RootPath) ? File.ReadAllText(RootPath).Trim() : null;

    public InstallState? ReadState()
    {
        if (!File.Exists(StatePath)) return null;
        try { return JsonSerializer.Deserialize<InstallState>(File.ReadAllText(StatePath)); }
        catch { return null; }
    }

    public void WriteState(InstallState state)
    {
        var json = JsonSerializer.Serialize(state, new JsonSerializerOptions { WriteIndented = true });
        WriteAtomic(StatePath, json);
    }

    public void AppendLog(string line)
    {
        try
        {
            // 0.4.7: same as WriteAtomic — the dir may have been
            // deleted by a clean uninstall; recreate it instead of
            // silently losing the line (the catch below used to
            // swallow DirectoryNotFoundException).
            Directory.CreateDirectory(BaseDir);
            var file = new FileInfo(LogPath);
            if (file.Exists && file.Length > 512 * 1024)
            {
                var old = Path.Combine(BaseDir, "diagnostic.old.log");
                File.Move(LogPath, old, overwrite: true);
            }
            File.AppendAllText(LogPath,
                $"{DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss} {line}{Environment.NewLine}");
        }
        catch { /* Logging must never break the repair path. */ }
    }

    /// <summary>0.4.7: delete the whole data dir (owner.txt,
    /// root.txt, state.json, diagnostic.log) for a clean GUI
    /// uninstall — the manual clean deletes it too, so a fresh
    /// test starts with no leftover state (a new InstallId is
    /// created on the next install). Returns (false, null) when
    /// the dir is already gone, (false, reason) when it cannot be
    /// deleted; never throws. Callers verify with
    /// Directory.Exists afterwards — the return alone is not the
    /// verification.</summary>
    public (bool Deleted, string? Reason) DeleteDataDirectory()
    {
        if (!Directory.Exists(BaseDir)) return (false, null);
        try
        {
            Directory.Delete(BaseDir, recursive: true);
            return (true, null);
        }
        catch (Exception ex)
        {
            return (false, $"删不掉状态文件夹 '{BaseDir}'：{ex.GetType().Name}：{ex.Message}");
        }
    }
}
