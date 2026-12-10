using DnsFix.Core;
using Xunit;

namespace DnsFix.Tests;

/// <summary>0.4.1 tests: ONE exe (no separate DnsFix.exe + DnsFixGui.exe,
/// no scripts folder in the zip), plus the four GUI defects li found in
/// the 0.4.0 screenshot — status alignment, truncated bottom note, black
/// blob GitHub icon, English-only log.</summary>
public sealed class SingleExeTests
{
    private static string SrcDir()
    {
        var attr = typeof(SingleExeTests).Assembly
            .GetCustomAttributes(typeof(System.Reflection.AssemblyMetadataAttribute), inherit: false)
            .OfType<System.Reflection.AssemblyMetadataAttribute>()
            .FirstOrDefault(a => a.Key == "DnsFixSrcDir");
        return attr?.Value is { } v ? Path.GetFullPath(v) : "";
    }

    private static string GuiProgram() => File.ReadAllText(Path.Combine(SrcDir(), "DnsFixGui", "Program.cs"));
    private static string GuiCsproj() => File.ReadAllText(Path.Combine(SrcDir(), "DnsFixGui", "DnsFixGui.csproj"));
    private static string MainForm() => File.ReadAllText(Path.Combine(SrcDir(), "DnsFixGui", "MainForm.cs"));

    [Fact]
    public void OneExe_NoSeparateCliProject()
    {
        // The old DnsFix project is gone from the solution: one app
        // project (DnsFixGui) produces the one exe.
        var sln = File.ReadAllText(Path.Combine(SrcDir(), "DnsFix.sln"));
        Assert.DoesNotContain("DnsFix\\DnsFix.csproj", sln);
        Assert.DoesNotContain("\"DnsFix\", \"DnsFix", sln);
        Assert.False(Directory.Exists(Path.Combine(SrcDir(), "DnsFix")),
            "src/DnsFix (the old CLI project) must be gone, not just unlisted.");
    }

    [Fact]
    public void OneExe_GuiProject_IsWinExe_NamedDnsFix_SingleFile()
    {
        var csproj = GuiCsproj();
        Assert.Contains("<OutputType>WinExe</OutputType>", csproj);
        Assert.Contains("<AssemblyName>DnsFix</AssemblyName>", csproj);
        Assert.Contains("<PublishSingleFile>true</PublishSingleFile>", csproj);
        Assert.Contains("<Version>0.4.7</Version>", csproj);
    }

    [Fact]
    public void OneExe_Dispatch_WinExePlusAttachConsole()
    {
        // WinExe so double-click opens the window with no console flash;
        // AttachConsole(-1) so PowerShell arguments still print to the
        // caller's console. A console-subsystem exe would flash a black
        // window on every double-click — li would notice.
        var prog = GuiProgram();
        Assert.Contains("AttachConsole", prog);
        Assert.Contains("AttachParentProcess", prog);
        Assert.Contains("AllocConsole", prog);
        Assert.Contains("Application.Run(new MainForm", prog);
        Assert.Contains("CliDispatch.ModeFor", prog);
        Assert.Contains("CliDispatch.Mode.Gui", prog);
        Assert.Contains("CliDispatch.Mode.Service", prog);
        // The CLI commands must all still be there, in this one file.
        foreach (var cmd in new[] { "\"detect\"", "\"fix\"", "\"unfix\"", "\"status\"", "\"install\"", "\"uninstall\"", "\"emergency-recover\"" })
            Assert.Contains(cmd, prog);
        // And the service host runs from this same exe.
        Assert.Contains("AddHostedService<Worker>()", prog);
    }

    [Fact]
    public void OneExe_GuiInstall_OnlyNeedsOwnExe_NoSecondExe()
    {
        // 0.4.0's GUI install demanded a separate DnsFix.exe beside
        // DnsFixGui.exe — the exact thing li asked to remove. Now the
        // install uses the one exe itself: a folder holding ONLY
        // DnsFix.exe must get past the exe check (on this Linux VM it
        // then fails at the Windows-only step, which is the point —
        // the failure must be the Windows step, not "exe not found").
        var dir = Path.Combine(Path.GetTempPath(), "v041-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var fake = new FakeWindowsSystem();
            var store = new StateStore(Path.Combine(dir, "state"));
            var guiDir = Path.Combine(dir, "gui");
            Directory.CreateDirectory(guiDir);
            File.WriteAllText(Path.Combine(guiDir, "DnsFix.exe"), "fake-single-exe");
            Assert.False(File.Exists(Path.Combine(guiDir, "DnsFixGui.exe")), "test setup: no second exe");
            var root = Path.Combine(dir, "v2rayn");
            Directory.CreateDirectory(root);
            File.WriteAllText(Path.Combine(root, "v2rayN.exe"), "fake");
            fake.Processes.Add(new CoreProcessInfo(100, "v2rayN.exe",
                Path.Combine(root, "v2rayN.exe"), 0, DateTimeOffset.UtcNow, "v2rayN.exe"));
            var (ok, msg) = GuiServiceControl.Install(fake, store, guiDir);
            Assert.False(ok);
            Assert.Contains("Windows 10/11", msg);
            Assert.DoesNotContain("没找到 DnsFix.exe", msg);
            Assert.False(fake.ServiceInstalled);
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void OneExe_GuiInstall_NoExeAtAll_SaysSo_Plainly()
    {
        var dir = Path.Combine(Path.GetTempPath(), "v041-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var fake = new FakeWindowsSystem();
            var store = new StateStore(Path.Combine(dir, "state"));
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

public sealed class GuiDefectTests
{
    private static string MainForm() =>
        File.ReadAllText(Path.Combine(
            typeof(SingleExeTests).Assembly
                .GetCustomAttributes(typeof(System.Reflection.AssemblyMetadataAttribute), inherit: false)
                .OfType<System.Reflection.AssemblyMetadataAttribute>()
                .FirstOrDefault(a => a.Key == "DnsFixSrcDir")?.Value is { } v
                    ? Path.GetFullPath(v) : "",
            "DnsFixGui", "MainForm.cs"));

    [Fact]
    public void StatusLabels_ThreeColumns_ColonIsItsOwnColumn()
    {
        // 0.4.3 ROOT CAUSE (BUILD.md §0.4.3): the colon lived INSIDE
        // the name label, so its X = label start + text width, and
        // the three texts have different widths — the colons could
        // never land on the same X. Now the table has THREE columns:
        // name (NO colon) / colon alone / value. The colon labels
        // are their own column, so all three colons share one X by
        // construction. WinForms cannot run on this Linux VM, so the
        // source is the checkable artifact.
        var src = MainForm();
        Assert.Contains("ColumnCount = 3,", src);
        // Three name labels (no colon in the text), right-aligned;
        // three colon labels, centred in their own column; three
        // value labels, left-aligned.
        Assert.Contains("Text = \"v2rayN TUN 开关状态\"", src);
        Assert.Contains("Text = \"v2rayN TUN 补丁状态\"", src);
        Assert.Contains("Text = \"v2rayN TUN 检测结果\"", src);
        Assert.Equal(3, Count(src, "Text = \"：\""));
        Assert.Contains("_lblTunColon", src);
        Assert.Contains("_lblServiceColon", src);
        Assert.Contains("_lblCheckColon", src);
        Assert.Equal(3, Count(src, "TextAlign = ContentAlignment.MiddleRight"));
        Assert.Equal(3, Count(src, "TextAlign = ContentAlignment.MiddleLeft"));
        // MiddleCenter x5: 3 colon labels + bottom note + GitHub link.
        Assert.Equal(5, Count(src, "TextAlign = ContentAlignment.MiddleCenter"));
        Assert.Equal(3, Count(src, "Anchor = AnchorStyles.Right"));
        Assert.Equal(3, Count(src, "Anchor = AnchorStyles.Left, TextAlign"));
        // No colon inside any name label, and no old long labels.
        Assert.DoesNotContain("Text = \"v2rayN TUN 开关状态：\"", src);
        Assert.DoesNotContain("Text = \"v2rayN TUN 补丁状态：\"", src);
        Assert.DoesNotContain("Text = \"v2rayN TUN 检测结果：\"", src);
        Assert.DoesNotContain("v2rayN TUN IPV6 DNS问题检测结果", src);
        Assert.DoesNotContain("v2rayN TUN 问题检测结果", src);
        // No bold / oversized value text: same 11 pt for label and
        // value on all three lines, or the lines look uneven.
        Assert.DoesNotContain("FontStyle.Bold", src);
        // The three lines sit in ONE bordered box (16 px padding
        // since 0.4.6 — box a bit bigger than the text, li — subtle
        // system-colour background), not plain text on the window
        // background. Padding comes from the StatusBoxPadding
        // constant, not a literal, so the model and the form share
        // one number.
        Assert.Contains("BorderStyle.FixedSingle", src);
        Assert.Contains("BackColor = SystemColors.ControlLight", src);
        Assert.Contains("Padding(StatusLayout.StatusBoxPadding, StatusLayout.StatusBoxPadding, StatusLayout.StatusBoxPadding, StatusLayout.StatusBoxPadding)", src);
        // Bottom rows are AutoSize in 0.4.3 (see V043Tests): the
        // note row must NOT be a fixed 40 px row any more.
        Assert.DoesNotContain("new RowStyle(SizeType.Absolute, 40)", src);
        Assert.DoesNotContain("new RowStyle(SizeType.Absolute, 28)", src);
    }

    [Fact]
    public void Button4_Renamed_ToMatchButton3()
    {
        // li: button 3 "检测 TUN 是否有问题", button 4 must be the
        // symmetric "检测 TUN 是否修复好" — same structure, same
        // length, side by side. The old "复检是否修好" wording is gone.
        var src = MainForm();
        Assert.Contains("Text = \"检测 TUN 是否有问题\"", src);
        Assert.Contains("Text = \"检测 TUN 是否修复好\"", src);
        Assert.DoesNotContain("复检是否修好", src);
        Assert.DoesNotContain("复检", src);
    }

    [Fact]
    public void BottomNote_WrapsToTwoLines_AutoSizeRow()
    {
        // 0.4.0 screenshot: the note was cut off mid-sentence — the
        // label never wrapped. 0.4.3: the text carries an explicit
        // line break AND its row is AutoSize (height from its own 2
        // lines), so it can never spill into the GitHub row below.
        // A fixed 40 px row was the overlap: a 2-line note in a
        // 1-line-high row.
        var src = MainForm();
        Assert.Contains("\\n再删除这个 exe 文件", src);
        Assert.Contains("再删除这个 exe 文件，即可清理干净。", src);
        Assert.Contains("new RowStyle(SizeType.AutoSize)", src);
        Assert.DoesNotContain("new RowStyle(SizeType.Absolute, 40)", src);
    }

    [Fact]
    public void GithubRow_PureTextOnly_NoIcon()
    {
        // 0.4.3 (li): drop the icon entirely — the hand-drawn mark
        // kept reading as a black blob on his screen. Bottom row is
        // pure text only: "GitHub 项目仓库", centred, clicking it
        // opens li's profile. No icon control, no drawing method, no
        // empty icon control that could overlap the note.
        var src = MainForm();
        Assert.DoesNotContain("GitHubMarkImage", src);
        Assert.DoesNotContain("_githubMark", src);
        Assert.DoesNotContain("githubCell", src);
        Assert.DoesNotContain("PictureBox", src);
        Assert.Contains("RepoUrl = \"https://github.com/johnnyliat\"", src);
        Assert.Contains("Text = \"GitHub 项目仓库\"", src);
        Assert.Contains("root.Controls.Add(_lnkGithub, 0, 5)", src);
    }

    [Fact]
    public void DiagnoseLog_HasPlainChineseSummary_MeasuredTimeOnly()
    {
        // 0.4.0 screenshot: the log was all English technical text
        // ("Probe 1.1.1.1: OK 0 ms", "Diagnosis A: n=4 ...") — a 小白
        // cannot read it. The raw lines stay for debugging, but after
        // each diagnosis the log must carry ONE plain-Chinese summary
        // line built from the real measured time: "检测结果：A_AAAA
        // 耗时 11,095 ms". 0.4.5 (li): the third status line shows
        // ONLY the state ("异常" / "正常"), the number lives in the
        // log — in the per-sample lines, the P50/P95 line, and this
        // summary line.
        var src = MainForm();
        Assert.Contains("检测结果：{summary}", src);
        Assert.DoesNotContain("检测结果：{verdict.StatusValue}", src);
        // And the status value itself is just the state.
        var slow = new DiagnosisResult(true, TunCore.Xray, Reproduced: true, Inconclusive: false,
            [new("antigravity.google.", "A_AAAA", 11095, true, null)], "REPRODUCED");
        Assert.Equal("异常", GuiPresenter.Verdict(slow, GuiPresenter.DiagnoseMode.BeforeInstall).StatusValue);
        Assert.Equal("A_AAAA 耗时 11,095 ms", GuiPresenter.Verdict(slow, GuiPresenter.DiagnoseMode.BeforeInstall).LogSummary);
        var fast = new DiagnosisResult(true, TunCore.Xray, Reproduced: false, Inconclusive: false,
            [new("antigravity.google.", "A_AAAA", 2, true, null)], "NOT REPRODUCED");
        Assert.Equal("正常", GuiPresenter.Verdict(fast, GuiPresenter.DiagnoseMode.AfterInstall).StatusValue);
        Assert.Equal("A_AAAA 耗时 2 ms", GuiPresenter.Verdict(fast, GuiPresenter.DiagnoseMode.AfterInstall).LogSummary);
        // And the same measurement gives the same short value from
        // either button — the buttons are one test, not two.
        Assert.Equal(
            GuiPresenter.Verdict(slow, GuiPresenter.DiagnoseMode.BeforeInstall).StatusValue,
            GuiPresenter.Verdict(slow, GuiPresenter.DiagnoseMode.AfterInstall).StatusValue);
    }

    private static int Count(string text, string needle)
    {
        var n = 0; var i = 0;
        while ((i = text.IndexOf(needle, i, StringComparison.Ordinal)) >= 0) { n++; i += needle.Length; }
        return n;
    }
}

/// <summary>Real dispatch tests: CliDispatch lives in Core, so these
/// EXECUTE the decision instead of only scanning its source (the GUI
/// project cannot load on this Linux VM at all).</summary>
public sealed class CliDispatchTests
{
    [Fact]
    public void NoArgs_IsGui()
    {
        Assert.Equal(CliDispatch.Mode.Gui, CliDispatch.ModeFor([]));
    }

    [Fact]
    public void ServiceFlag_IsService_EvenWithOtherArgs()
    {
        Assert.Equal(CliDispatch.Mode.Service, CliDispatch.ModeFor(["--service"]));
        Assert.Equal(CliDispatch.Mode.Service, CliDispatch.ModeFor(["--service", "--extra"]));
        Assert.Equal(CliDispatch.Mode.Service, CliDispatch.ModeFor(["detect", "--service"]));
    }

    // One [Fact] looping over the commands: the reflection runner
    // in this VM cannot invoke [Theory]/[InlineData] methods.
    [Fact]
    public void AnyOtherArg_IsCli()
    {
        foreach (var arg in new[] { "detect", "fix", "unfix", "status", "install", "uninstall", "emergency-recover", "--help" })
            Assert.Equal(CliDispatch.Mode.Cli, CliDispatch.ModeFor([arg]));
    }
}

/// <summary>0.4.1 live-transcript tests: the middle window shows the
/// Engine's REAL output as it happens (LiveLog event), display-only —
/// the GUI writes no log file and never opens one, and there is no
/// "view log" link.</summary>
public sealed class LiveTranscriptTests
{
    [Fact]
    public async Task EngineLiveLog_FiresOnLogLine_AndFileStillGetsIt()
    {
        // Ambiguous own rule: UnfixAsync -> CleanupOwnRule logs
        // "清理拒绝：自己的规则归属变了…" — that line must fire
        // LiveLog synchronously AND land in diagnostic.log.
        // 0.4.7: the refusal line is Chinese now (li reads the GUI
        // log); the behaviour is unchanged: refuse, keep the record,
        // delete nothing.
        var dir = Path.Combine(Path.GetTempPath(), "v041-live-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var store = new StateStore(dir);
            var fake = new FakeWindowsSystem();
            var installId = store.GetOrCreateInstallId();
            var guid = "{" + Guid.NewGuid().ToString("D") + "}";
            store.WriteState(new InstallState(installId, guid, ["1.1.1.1"], "Smart", null, null,
                DateTimeOffset.UtcNow, DateTimeOffset.UtcNow));
            fake.Rules.Add(new NrptRule(guid, "x", ".", ["1.1.1.1"], "not our comment", false));
            var engine = new Engine(fake, store, new Settings());
            var seen = new List<string>();
            engine.LiveLog += seen.Add;
            var (ok, removed, _) = await engine.UnfixAsync();
            Assert.False(ok);
            Assert.Equal(0, removed);
            Assert.Contains(seen, l => l.Contains("清理拒绝：自己的规则归属变了"));
            Assert.Contains("清理拒绝：自己的规则归属变了", File.ReadAllText(store.LogPath));
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public async Task EngineLiveLog_NoSubscriber_IsNoop()
    {
        var dir = Path.Combine(Path.GetTempPath(), "v041-live-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var store = new StateStore(dir);
            var fake = new FakeWindowsSystem();
            var engine = new Engine(fake, store, new Settings());
            // Unfix with nothing recorded: no Log() call, no crash,
            // and subscribing later still works (event is just null).
            // 0.4.7: "nothing recorded" is Ok=true, 0 removed.
            var (ok, removed, _) = await engine.UnfixAsync();
            Assert.True(ok);
            Assert.Equal(0, removed);
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void GuiTranscript_IsLiveDisplayOnly_NoLogFileLink()
    {
        // Source is the checkable artifact (WinForms cannot run here):
        // the window subscribes to the live event (marshalled to the
        // UI thread), and contains NO log-file reading, NO log-file
        // seeding, NO "view log" link or dialog.
        var srcDir = typeof(SingleExeTests).Assembly
            .GetCustomAttributes(typeof(System.Reflection.AssemblyMetadataAttribute), inherit: false)
            .OfType<System.Reflection.AssemblyMetadataAttribute>()
            .FirstOrDefault(a => a.Key == "DnsFixSrcDir")?.Value;
        var src = File.ReadAllText(Path.Combine(Path.GetFullPath(srcDir ?? ""), "DnsFixGui", "MainForm.cs"));
        Assert.Contains("_engine.LiveLog +=", src);
        Assert.Contains("BeginInvoke", src);
        Assert.DoesNotContain("查看日志文件", src);
        Assert.DoesNotContain("_lnkLog", src);
        Assert.DoesNotContain("OnViewLog", src);
        Assert.DoesNotContain("ReadLogTail", src);
        Assert.DoesNotContain("AppendLogFileDelta", src);
        Assert.DoesNotContain("暂无日志", src);
        // Raw sample timings are shown before the verdict, like CLI
        // `detect` prints them.
        Assert.Contains("{s.Domain} {s.QueryKind}: {s.Milliseconds} ms", src);
    }
}
