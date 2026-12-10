using DnsFix.Core;
using Xunit;

namespace DnsFix.Tests;

/// <summary>0.4.0 tests: button 3 vs button 4 verdicts (same measurement,
/// different conclusions), the append-only log buffer, the single-file
/// install, and the "已刷新。" removal guard.</summary>
public sealed class DiagnoseVerdictTests
{
    // li's real numbers, 2026-12-10: antigravity.google. A_AAAA 11,095 ms
    // before the fix, 2 ms after it. The verdict must say so in plain
    // Chinese, differently before install (is there a problem?) and after
    // install (is it fixed?).
    private static DiagnosisResult Slow() => new(true, TunCore.Xray, Reproduced: true, Inconclusive: false,
        [
            new("antigravity.google.", "A_AAAA", 11095, true, null),
            new("antigravity.google.", "A_AAAA", 2, true, null),
            new("antigravity.google.", "AAAA", 11045, true, null),
            new("antigravity.google.", "A", 1, true, null),
        ], "REPRODUCED");

    private static DiagnosisResult Fast() => new(true, TunCore.Xray, Reproduced: false, Inconclusive: false,
        [
            new("antigravity.google.", "A_AAAA", 2, true, null),
            new("antigravity.google.", "A_AAAA", 1, true, null),
            new("antigravity.google.", "AAAA", 1, true, null),
            new("antigravity.google.", "A", 1, true, null),
        ], "NOT REPRODUCED");

    [Fact]
    public void BeforeInstall_Slow_SaysProblem_AndSuggestsInstall()
    {
        var v = GuiPresenter.Verdict(Slow(), GuiPresenter.DiagnoseMode.BeforeInstall);
        Assert.Contains("有问题", v.LogLine);
        Assert.Contains("11,095", v.LogLine);
        Assert.Contains("建议安装", v.LogLine);
        // 0.4.5 (li): StatusValue is ONLY the state — "异常" or
        // "正常" — never a number. The number lives in the log
        // (LogSummary). Same wording for both buttons (same
        // measurement), only the LogLine differs.
        Assert.Equal("异常", v.StatusValue);
        Assert.Equal("A_AAAA 耗时 11,095 ms", v.LogSummary);
    }

    [Fact]
    public void BeforeInstall_Fast_SaysNoProblem_NoInstallNeeded()
    {
        var v = GuiPresenter.Verdict(Fast(), GuiPresenter.DiagnoseMode.BeforeInstall);
        Assert.Contains("没问题", v.LogLine);
        Assert.Contains("不用安装", v.LogLine);
        Assert.Equal("正常", v.StatusValue);
        Assert.Equal("A_AAAA 耗时 2 ms", v.LogSummary);
    }

    [Fact]
    public void AfterInstall_Slow_SaysNotFixedYet()
    {
        var v = GuiPresenter.Verdict(Slow(), GuiPresenter.DiagnoseMode.AfterInstall);
        Assert.Contains("还没修好", v.LogLine);
        Assert.Contains("11,095", v.LogLine);
        Assert.Equal("异常", v.StatusValue);
        Assert.Equal("A_AAAA 耗时 11,095 ms", v.LogSummary);
        // And it must NOT say "有问题，建议安装": that is the
        // before-install conclusion, not the after-install one.
        Assert.DoesNotContain("建议安装", v.LogLine);
    }

    [Fact]
    public void AfterInstall_Fast_SaysFixed()
    {
        var v = GuiPresenter.Verdict(Fast(), GuiPresenter.DiagnoseMode.AfterInstall);
        Assert.Contains("已修好", v.LogLine);
        Assert.Contains("2", v.LogLine);
        Assert.Equal("正常", v.StatusValue);
        Assert.Equal("A_AAAA 耗时 2 ms", v.LogSummary);
        Assert.DoesNotContain("不用安装", v.LogLine);
    }

    [Fact]
    public void Modes_Differ_ForTheSameSamples()
    {
        // The measurement is shared; the conclusion must not be. Same
        // slow samples, two different verdicts.
        var before = GuiPresenter.Verdict(Slow(), GuiPresenter.DiagnoseMode.BeforeInstall);
        var after = GuiPresenter.Verdict(Slow(), GuiPresenter.DiagnoseMode.AfterInstall);
        Assert.NotEqual(before.LogLine, after.LogLine);
        var beforeFast = GuiPresenter.Verdict(Fast(), GuiPresenter.DiagnoseMode.BeforeInstall);
        var afterFast = GuiPresenter.Verdict(Fast(), GuiPresenter.DiagnoseMode.AfterInstall);
        Assert.NotEqual(beforeFast.LogLine, afterFast.LogLine);
        // li asked: are the two buttons the same test? YES — same
        // measurement (antigravity.google., A_AAAA, 3,000 ms), so the
        // short result is identical; only the conclusion text differs.
        Assert.Equal(before.StatusValue, after.StatusValue);
        Assert.Equal(beforeFast.StatusValue, afterFast.StatusValue);
    }

    [Fact]
    public void TunOff_CannotDiagnose_EitherMode()
    {
        var off = new DiagnosisResult(false, TunCore.Unknown, false, true, [], "TUN is not running");
        var before = GuiPresenter.Verdict(off, GuiPresenter.DiagnoseMode.BeforeInstall);
        var after = GuiPresenter.Verdict(off, GuiPresenter.DiagnoseMode.AfterInstall);
        Assert.Contains("TUN 没开", before.LogLine);
        Assert.Contains("TUN 没开", after.LogLine);
        Assert.DoesNotContain("已修好", before.LogLine + after.LogLine);
    }

    [Fact]
    public void Inconclusive_SaysSo_DoesNotClaimFixed()
    {
        var inconclusive = new DiagnosisResult(true, TunCore.Xray, false, true, [], "no samples ran");
        var v = GuiPresenter.Verdict(inconclusive, GuiPresenter.DiagnoseMode.AfterInstall);
        Assert.Contains("没测出来", v.LogLine);
        Assert.DoesNotContain("已修好", v.LogLine);
    }
}

public sealed class LogBufferTests
{
    [Fact]
    public void Append_KeepsOrder_NeverClears()
    {
        var buf = new LogBuffer();
        for (var i = 1; i <= 10; i++) Assert.Empty(buf.Append($"line {i}"));
        Assert.Equal(10, buf.Count);
        Assert.Equal("line 1", buf.Lines[0]);
        Assert.Equal("line 10", buf.Lines[^1]);
    }

    [Fact]
    public void OverCap_TrimsFromTop_InBulk_DownToTrimTo()
    {
        var buf = new LogBuffer();
        IReadOnlyList<string> dropped = [];
        for (var i = 1; i <= 600; i++)
        {
            var d = buf.Append($"line {i}");
            if (d.Count > 0) dropped = d;
        }
        // Appends 1..500 fill to 500 (no drop); append 501 -> 501 > 500,
        // drop 101 in one step -> holds 102..501 (400 lines); appends
        // 502..600 refill to 499. Final: 499 lines, first is "line 102".
        Assert.Equal(499, buf.Count);
        Assert.Equal("line 102", buf.Lines[0]);
        Assert.Equal("line 600", buf.Lines[^1]);
        Assert.Equal(101, dropped.Count);
        Assert.Equal("line 1", dropped[0]);
    }

    [Fact]
    public void AppendRange_AppendsAll()
    {
        var buf = new LogBuffer();
        buf.AppendRange(["a", "b", "c"]);
        Assert.Equal(3, buf.Count);
        Assert.Equal("a", buf.Lines[0]);
    }
}

public sealed class SingleFileInstallTests
{
    private static (FakeWindowsSystem Fake, StateStore Store, string Dir) Make()
    {
        var dir = Path.Combine(Path.GetTempPath(), "dnsfix-single-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return (new FakeWindowsSystem(), new StateStore(dir), dir);
    }

    private static string FakeCreateProtectedDir(string programFilesDir)
    {
        var dir = Path.Combine(programFilesDir, ServiceInstaller.InstallDirName);
        if (Directory.Exists(dir))
            throw new InvalidOperationException("Protected directory already exists; inspect it manually, refusing to overwrite.");
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static string MakeV2rayNDir(string dir)
    {
        var root = Path.Combine(dir, "v2rayn");
        Directory.CreateDirectory(root);
        File.WriteAllText(Path.Combine(root, "v2rayN.exe"), "fake");
        return root;
    }

    [Fact]
    public void Install_SingleFile_CopiesOnlyThatExe()
    {
        var (fake, store, dir) = Make();
        try
        {
            // The v2rayN folder holds the single-file GUI + CLI exes AND
            // v2rayN itself: the install must copy ONLY DnsFix.exe, never
            // the whole folder (the 0.2.3 whole-folder copy would copy
            // v2rayN.exe and the cores into Program Files).
            var root = MakeV2rayNDir(dir);
            var cliExe = Path.Combine(root, "DnsFix.exe");
            File.WriteAllText(cliExe, "fake-single-file-exe");
            File.WriteAllText(Path.Combine(root, "DnsFixGui.exe"), "fake-gui");
            var pf = Path.Combine(dir, "Program Files");
            var (installed, _) = ServiceInstaller.Install(
                fake, store, root, pf, root, FakeCreateProtectedDir, singleFileExe: cliExe);
            Assert.True(fake.ServiceInstalled);
            Assert.Equal(Path.Combine(pf, ServiceInstaller.InstallDirName, "DnsFix.exe"), installed);
            var dest = Path.Combine(pf, ServiceInstaller.InstallDirName);
            Assert.True(File.Exists(Path.Combine(dest, "DnsFix.exe")));
            // Nothing else was copied — no v2rayN.exe, no GUI exe.
            Assert.False(File.Exists(Path.Combine(dest, "v2rayN.exe")));
            Assert.False(File.Exists(Path.Combine(dest, "DnsFixGui.exe")));
            Assert.Equal($"\"{installed}\" --service", fake.ServicePath);
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void Install_SingleFile_MissingExe_RefusesAndRegistersNoService()
    {
        var (fake, store, dir) = Make();
        try
        {
            var root = MakeV2rayNDir(dir);
            var pf = Path.Combine(dir, "Program Files");
            var missing = Path.Combine(root, "DnsFix.exe"); // never created
            var ex = Assert.Throws<InvalidOperationException>(() =>
                ServiceInstaller.Install(fake, store, root, pf, root, FakeCreateProtectedDir, singleFileExe: missing));
            Assert.Contains("DnsFix.exe", ex.Message);
            Assert.False(fake.ServiceInstalled);
            Assert.False(Directory.Exists(Path.Combine(pf, ServiceInstaller.InstallDirName)));
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void IsOursInstallDirectory_AcceptsGuiExe_Too()
    {
        var (_, _, dir) = Make();
        try
        {
            var installDir = Path.Combine(dir, "v2rayN-DNS-Fix");
            Directory.CreateDirectory(installDir);
            File.WriteAllText(Path.Combine(installDir, "DnsFixGui.exe"), "fake");
            Assert.True(ServiceInstaller.IsOursInstallDirectory(installDir));
            File.WriteAllText(Path.Combine(installDir, "something-else.exe"), "foreign");
            Assert.False(ServiceInstaller.IsOursInstallDirectory(installDir));
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void GuiInstall_CliExePresent_GetsPastExeCheck()
    {
        var (fake, store, dir) = Make();
        try
        {
            // Fake GUI folder with DnsFix.exe beside the GUI: the install
            // must find it and proceed to the Windows-only step. On this
            // Linux VM that step throws PlatformNotSupported (no Windows
            // protected directory), which GuiServiceControl reports — the
            // point of this test is that the failure is the Windows step,
            // NOT "DnsFix.exe not found": the exe was resolved.
            var guiDir = Path.Combine(dir, "gui");
            Directory.CreateDirectory(guiDir);
            File.WriteAllText(Path.Combine(guiDir, "DnsFix.exe"), "fake-single-file-exe");
            // Root resolution runs before the Windows-only step: give the
            // fake a running v2rayN so resolution succeeds.
            var root = MakeV2rayNDir(dir);
            fake.Processes.Add(new CoreProcessInfo(100, "v2rayN.exe",
                Path.Combine(root, "v2rayN.exe"), 0, DateTimeOffset.UtcNow, "v2rayN.exe"));
            var (ok, msg) = GuiServiceControl.Install(fake, store, guiDir);
            Assert.False(ok);
            Assert.Contains("Windows 10/11", msg);
            Assert.DoesNotContain("没找到 DnsFix.exe", msg);
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void ResolveSingleFileExe_DetectsSingleFileVsFolderPublish()
    {
        var (_, _, dir) = Make();
        try
        {
            // Single-file: only the exe, no DnsFix.dll beside it.
            var single = Path.Combine(dir, "single");
            Directory.CreateDirectory(single);
            File.WriteAllText(Path.Combine(single, "DnsFix.exe"), "fake");
            Assert.Equal(Path.Combine(single, "DnsFix.exe"),
                ServiceInstaller.ResolveSingleFileExe(single));
            // Folder publish: DnsFix.dll beside the exe -> not single-file.
            var folder = Path.Combine(dir, "folder");
            Directory.CreateDirectory(folder);
            File.WriteAllText(Path.Combine(folder, "DnsFix.exe"), "fake");
            File.WriteAllText(Path.Combine(folder, "DnsFix.dll"), "fake");
            Assert.Null(ServiceInstaller.ResolveSingleFileExe(folder));
            // No exe at all -> null, not a crash.
            Assert.Null(ServiceInstaller.ResolveSingleFileExe(Path.Combine(dir, "empty")));
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void GuiInstall_MissingCliExe_SaysSo_Plainly()
    {
        var (fake, store, dir) = Make();
        try
        {
            // No DnsFix.exe beside the GUI: the GUI install must refuse
            // with a plain-Chinese reason, not a bare exception.
            var guiDir = Path.Combine(dir, "gui");
            Directory.CreateDirectory(guiDir);
            var (ok, msg) = GuiServiceControl.Install(fake, store, guiDir);
            Assert.False(ok);
            Assert.Contains("DnsFix.exe", msg);
            Assert.False(fake.ServiceInstalled);
        }
        finally { Directory.Delete(dir, true); }
    }
}

/// <summary>li 2026-12-10: the "已刷新。" line is removed — a refresh that
/// changes nothing says nothing. This test scans the GUI + Core sources
/// for the string used as a SHOWN string literal and fails if it ever
/// comes back, so the removal cannot silently regress in a later edit.
/// Comments are skipped: the word appears in comments documenting the
/// removal (this file included), and only code can show it. The sources
/// are found via the DnsFixSrcDir assembly metadata (see
/// DnsFix.Tests.csproj) — walking up from the test dll does not work
/// when a runner copies it elsewhere, and a silently-skipped guard is
/// worse than no guard: a missing metadata value FAILS this test.</summary>
public sealed class NoRefreshedLineTests
{
    [Fact]
    public void NoRefreshedLine_Anywhere_InGuiOrCoreSources()
    {
        var src = SrcDir();
        Assert.False(string.IsNullOrEmpty(src),
            "Test setup: DnsFixSrcDir assembly metadata is missing — the guard cannot find the sources.");
        var offenders = new List<string>();
        foreach (var file in Directory.GetFiles(Path.Combine(src!, "DnsFixGui"), "*.cs")
            .Concat(Directory.GetFiles(Path.Combine(src!, "DnsFix.Core"), "*.cs")))
        {
            foreach (var raw in File.ReadLines(file))
            {
                var line = raw.TrimStart();
                if (line.StartsWith("///", StringComparison.Ordinal)
                    || line.StartsWith("//", StringComparison.Ordinal)) continue;
                var code = line.Split(["//"], StringSplitOptions.None)[0];
                if (code.Contains("\"已刷新", StringComparison.Ordinal))
                    offenders.Add($"{Path.GetFileName(file)}: {raw.Trim()}");
            }
        }
        Assert.Empty(offenders);
    }

    private static string? SrcDir()
    {
        var attr = typeof(NoRefreshedLineTests).Assembly
            .GetCustomAttributes(typeof(System.Reflection.AssemblyMetadataAttribute), inherit: false)
            .OfType<System.Reflection.AssemblyMetadataAttribute>()
            .FirstOrDefault(a => a.Key == "DnsFixSrcDir");
        return attr?.Value is { } v ? Path.GetFullPath(v) : null;
    }
}
