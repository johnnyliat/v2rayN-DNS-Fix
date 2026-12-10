using DnsFix.Core;
using Xunit;

namespace DnsFix.Tests;

/// <summary>0.4.6 tests: li's 0.4.5 screenshot — the third status line
/// is MISSING entirely. The box shows only two lines:
///   v2rayN TUN 开关状态 ： 关闭
///   v2rayN TUN 补丁状态 ： 关闭
/// No "v2rayN TUN 检测结果 ： 还没测过" anywhere; his red arrow
/// points at the bottom edge of the status box, where the third line
/// should be. He asks: "第三个呢？你是不是把文字拉高了框框 没把
/// 框框显示拉高啊" — did you make the TEXT taller but not the BOX?
///
/// He is right. ROOT CAUSE (BUILD.md §0.4.6): in 0.4.4/0.4.5 the
/// rows were raised to 36 px and the MODEL said the box was 140 px (0.4.6: 148),
/// but the ACTUAL form put the status box in an AutoSize root row,
/// and the box is a plain Panel. A Panel's PreferredSize does NOT
/// reflect a Dock=Fill child — docked controls are excluded from
/// the preferred-size calculation — so the AutoSize row gave the
/// panel a height too small for three 36 px rows, and the inner
/// table clipped the third row below the panel's bottom edge. The
/// text was made taller; the box that shows it was never actually
/// made taller. Model number (140) and form number diverged, and
/// nothing on this Linux VM could see it — the same blind-build
/// problem as before.
///
/// FUNDAMENTAL FIX: the status box height no longer comes from an
/// AutoSize row at all. The root row is Absolute StatusBoxHeight
/// (148), the panel's Height is set explicitly to
/// StatusBoxInnerHeight (142) with the same number as its
/// MinimumSize, the inner table's Height is explicit (3 x 36),
/// and MainForm.EnsureStatusBoxFits() re-checks the real heights
/// at Load/Shown and grows the row + panel if they ever fall
/// short. Height comes from content, in one place, in numbers
/// the form and the model share — not from a Panel's preferred
/// size, which was never content-driven.
///
/// Everything else is unchanged from 0.4.5: lines 1–2 renamed,
/// third line only 还没测过 / 异常 / 正常 (A_AAAA P95 &gt;= 3,000 ms
/// or timeout = 异常, &lt; 3,000 ms = 正常; numbers scroll in the
/// log), single exe, window 780x740, pure-text GitHub, no icon.
///
/// Honest limit, as in 0.4.3–0.4.5: this Linux VM cannot render a
/// WinForms window, so no test here has seen the rendered window.
/// What the tests execute is the layout code MainForm actually
/// builds from, plus the source of MainForm itself (row style,
/// explicit heights, runtime guard). The pixels on li's screen
/// still need his screenshot to confirm — in particular, that
/// the third line is visible on open.</summary>
public sealed class V046Tests
{
    private static string SrcDir()
    {
        var attr = typeof(V046Tests).Assembly
            .GetCustomAttributes(typeof(System.Reflection.AssemblyMetadataAttribute), inherit: false)
            .OfType<System.Reflection.AssemblyMetadataAttribute>()
            .FirstOrDefault(a => a.Key == "DnsFixSrcDir");
        return attr?.Value is { } v ? Path.GetFullPath(v) : "";
    }

    private static string MainForm() => File.ReadAllText(Path.Combine(SrcDir(), "DnsFixGui", "MainForm.cs"));

    [Fact]
    public void Version_Is046()
    {
        Assert.Contains("<Version>0.4.7</Version>",
            File.ReadAllText(Path.Combine(SrcDir(), "DnsFixGui", "DnsFixGui.csproj")));
        Assert.Contains("<Version>0.4.7</Version>",
            File.ReadAllText(Path.Combine(SrcDir(), "DnsFix.Core", "DnsFix.Core.csproj")));
        Assert.Contains("v2rayN TUN DNS 修复 0.4.7", MainForm());
        Assert.Contains("v2rayN TUN DNS Fix 0.4.7",
            File.ReadAllText(Path.Combine(SrcDir(), "DnsFixGui", "Program.cs")));
    }

    [Fact]
    public void StatusBoxHeight_IsContentDerived_ThreeRowsFit()
    {
        // The box height is derived from its content, in one place:
        // 3 rows x 36 + padding 16+16 + border 2 = 142 for the panel,
        // + 6 bottom margin = 148 for the root row. If any of those
        // numbers changes, this arithmetic — and the form — must
        // change with it, because they share the same constants.
        Assert.Equal(36, StatusLayout.RowHeight);
        Assert.Equal(16, StatusLayout.StatusBoxPadding);
        Assert.Equal(2, StatusLayout.StatusBoxBorder);
        Assert.Equal(6, StatusLayout.StatusBoxMarginBottom);
        Assert.Equal(3 * 36 + 2 * 16 + 2, StatusLayout.StatusBoxInnerHeight);
        Assert.Equal(142, StatusLayout.StatusBoxInnerHeight);
        Assert.Equal(StatusLayout.StatusBoxInnerHeight + 6, WindowLayout.StatusBoxHeight);
        Assert.Equal(148, WindowLayout.StatusBoxHeight);
        // All three rows fit inside the panel, with padding to spare.
        Assert.True(StatusLayout.StatusRowsFit(StatusLayout.StatusBoxInnerHeight));
        // One pixel short and the third row no longer fits — the
        // boundary is exact, not approximate.
        Assert.False(StatusLayout.StatusRowsFit(StatusLayout.StatusBoxInnerHeight - 1));
        // A two-row-high box (the 0.4.5 screenshot: only two lines
        // visible) does NOT fit three rows — that is the bug, stated
        // as a failing condition.
        Assert.False(StatusLayout.StatusRowsFit(2 * StatusLayout.RowHeight + 2 * StatusLayout.StatusBoxPadding + StatusLayout.StatusBoxBorder));
    }

    [Fact]
    public void StatusRow_IsAbsolute_NotAutoSize_InMainForm()
    {
        // THE 0.4.6 fix, in the form's own source: the status row
        // must be Absolute StatusBoxHeight. An AutoSize row here is
        // the bug — a Panel's PreferredSize ignores its Dock=Fill
        // child, so AutoSize gave the box a height too small for
        // three rows and the third line was clipped.
        var form = MainForm();
        Assert.Contains("new RowStyle(SizeType.Absolute, WindowLayout.StatusBoxHeight)", form);
        // The first RowStyle added to the root table must be that
        // Absolute status row — not an AutoSize row in its place.
        var firstRowStyle = form.IndexOf("root.RowStyles.Add(", StringComparison.Ordinal);
        Assert.True(firstRowStyle >= 0, "root table has no RowStyles.Add");
        var firstRowLine = form[firstRowStyle..form.IndexOf('\n', firstRowStyle)];
        Assert.Contains("SizeType.Absolute, WindowLayout.StatusBoxHeight", firstRowLine);
    }

    [Fact]
    public void StatusBoxAndTable_HaveExplicitHeights_InMainForm()
    {
        // Both heights are set explicitly in the form, from the same
        // constants the model uses — not left to Dock=Fill inside a
        // panel whose height was itself unreliable.
        var form = MainForm();
        Assert.Contains("Height = StatusLayout.StatusBoxInnerHeight", form);
        Assert.Contains("MinimumSize = new Size(0, StatusLayout.StatusBoxInnerHeight)", form);
        Assert.Contains("Height = 3 * StatusLayout.RowHeight", form);
        Assert.Contains("MinimumSize = new Size(0, 3 * StatusLayout.RowHeight)", form);
        // And the panel is explicitly NOT AutoSize: AutoSize on a
        // Panel does not size it to a Dock=Fill child.
        Assert.Contains("AutoSize = false", form);
    }

    [Fact]
    public void EnsureStatusBoxFits_GuardExists_AndIsCalledOnLoadAndShown()
    {
        // The runtime guard: re-checks the REAL laid-out heights at
        // Load time and again when first shown (after DPI scaling),
        // and grows the row + panel if they ever fall short, so the
        // third row can never be clipped again. A model-only fix
        // was already tried in 0.4.4/0.4.5 and failed on li's
        // machine — the guard is what makes 0.4.6 different.
        var form = MainForm();
        Assert.Contains("internal void EnsureStatusBoxFits()", form);
        Assert.Contains("EnsureStatusBoxFits();", form);
        Assert.Contains("Shown += (_, _) => EnsureStatusBoxFits();", form);
        // The guard's logic: it compares the panel's real client
        // area (minus padding) against 3 rows, and grows the panel
        // and the root row by the shortfall.
        Assert.Contains("3 * StatusLayout.RowHeight", form);
        Assert.Contains("_statusBox.Height +=", form);
        Assert.Contains("_root.RowStyles[0] = new RowStyle(", form);
    }

    [Fact]
    public void ThirdRow_FullyInsideStatusBox_ByLayoutGeometry()
    {
        // Geometry, executed from the layout constants: the third
        // row (index 2) ends at 3 x 36 = 108 px inside the inner
        // table, the table is 108 px tall, and the panel's client
        // area (142 - 2 border - 32 padding) is exactly 108 px —
        // so the third row's bottom is exactly the client area's
        // bottom, inside the panel, not below it.
        var rows = StatusLayout.LayoutRows(0,
            StatusLayout.NameColumnWidth([100, 120, 110]),
            StatusLayout.ColonColumnWidth(20));
        Assert.Equal(3, rows.Count);
        Assert.Equal(2 * StatusLayout.RowHeight, rows[2].Top);
        Assert.Equal(3 * StatusLayout.RowHeight, rows[2].Top + rows[2].Height);
        var clientHeight = StatusLayout.StatusBoxInnerHeight
            - StatusLayout.StatusBoxBorder - 2 * StatusLayout.StatusBoxPadding;
        Assert.Equal(3 * StatusLayout.RowHeight, clientHeight);
        Assert.True(rows[2].Top + rows[2].Height <= clientHeight);
        // 0.4.6, li: the box must be a bit BIGGER than the text, not
        // an exact fit — clear space above the first line and below
        // the third line, so no text ever touches the box border.
        // Space above row 1 = top padding (16 px), space below row 3
        // = bottom padding (16 px): 32 px of breathing room in total,
        // 8 px more than the 0.4.4/0.4.5 box.
        var spaceAboveFirstRow = StatusLayout.StatusBoxPadding;
        var spaceBelowThirdRow = StatusLayout.StatusBoxInnerHeight
            - StatusLayout.StatusBoxBorder - StatusLayout.StatusBoxPadding
            - 3 * StatusLayout.RowHeight;
        Assert.Equal(16, spaceAboveFirstRow);
        Assert.Equal(16, spaceBelowThirdRow);
        Assert.Equal(32, spaceAboveFirstRow + spaceBelowThirdRow);
        // And the whole status box still fits in the window budget:
        // the root layout is sequential with no intersections, and
        // the log row still gets room.
        var clientHeightWindow = WindowLayout.FormHeight - WindowLayout.TitleBarAndBorders;
        var rootRows = WindowLayout.Layout(clientHeightWindow);
        Assert.Equal("status", rootRows[0].Name);
        Assert.Equal(WindowLayout.StatusBoxHeight, rootRows[0].Height);
        Assert.True(rootRows[1].Height >= WindowLayout.LogMinHeight);
        for (var i = 1; i < rootRows.Count; i++)
            Assert.Equal(rootRows[i - 1].Bottom, rootRows[i].Top);
    }

    private static (FakeWindowsSystem Fake, StateStore Store, string Dir) Make()
    {
        var dir = Path.Combine(Path.GetTempPath(), "dnsfix-046-" + Guid.NewGuid().ToString("N"));
        return (new FakeWindowsSystem(), new StateStore(dir), dir);
    }

    private static string MakeV2rayNDir(string dir)
    {
        var root = Path.Combine(dir, "v2rayn");
        Directory.CreateDirectory(root);
        File.WriteAllText(Path.Combine(root, "v2rayN.exe"), "fake");
        return root;
    }

    [Fact]
    public void Install_LogsAtLeastThreeDistinctLines_Live()
    {
        // 0.4.6 (li): install showed only 2 summary lines while
        // detection scrolled detailed code. Every install step is
        // now logged the moment it happens, with real paths/values.
        // On this Linux VM the Windows-only step fails (no protected
        // directory), so this run ends in failure — but the steps
        // BEFORE the failure must already have streamed: finding the
        // exe, finding v2rayN, and the failure line itself.
        var (fake, store, dir) = Make();
        try
        {
            var root = MakeV2rayNDir(dir);
            var guiDir = Path.Combine(dir, "gui");
            Directory.CreateDirectory(guiDir);
            File.WriteAllText(Path.Combine(guiDir, "DnsFix.exe"), "fake-single-file-exe");
            fake.Processes.Add(new CoreProcessInfo(100, "v2rayN.exe",
                Path.Combine(root, "v2rayN.exe"), 0, DateTimeOffset.UtcNow, "v2rayN.exe"));
            var lines = new List<string>();
            var (ok, _) = GuiServiceControl.Install(fake, store, guiDir, log: lines.Add);
            Assert.False(ok); // Windows-only step fails on Linux — expected here
            Assert.True(lines.Distinct().Count() >= 3, "install streamed fewer than 3 distinct lines: " + string.Join(" | ", lines));
            Assert.Contains(lines, l => l.Contains("DnsFix.exe"));
            Assert.Contains(lines, l => l.Contains(root));
            Assert.Contains(lines, l => l.Contains("安装失败"));
            Assert.False(fake.ServiceInstalled);
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public async Task Uninstall_LogsAtLeastThreeDistinctLines_Live()
    {
        // Same for uninstall: stop service, delete ONLY our NRPT rule
        // by GUID, delete the service, delete the install folder —
        // each step its own line, as it happens, with real values.
        var (fake, store, dir) = Make();
        try
        {
            var installId = store.GetOrCreateInstallId();
            var guid = "{" + Guid.NewGuid().ToString("D") + "}";
            store.WriteState(new InstallState(installId, guid, ["1.1.1.1", "8.8.8.8"], "Smart",
                null, null, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow));
            fake.Rules.Add(new NrptRule(guid, NrptOwnership.DisplayName, ".",
                ["1.1.1.1", "8.8.8.8"], NrptOwnership.BuildComment(installId), false));
            fake.ServiceInstalled = true;
            fake.ServiceRunning = true;
            var engine = new Engine(fake, store, new Settings());
            var lines = new List<string>();
            engine.LiveLog += lines.Add;
            var (ok, _) = await GuiServiceControl.UninstallAsync(fake, engine, store, log: engine.EmitLog);
            Assert.True(ok);
            Assert.True(lines.Distinct().Count() >= 3, "uninstall streamed fewer than 3 distinct lines: " + string.Join(" | ", lines));
            Assert.Contains(lines, l => l.Contains("正在停止服务"));
            Assert.Contains(lines, l => l.Contains(guid));
            Assert.Contains(lines, l => l.Contains("正在删除服务"));
            Assert.Contains(lines, l => l.Contains("安装文件夹"));
            Assert.Empty(fake.Rules);
            Assert.False(fake.ServiceInstalled);
        }
        // 0.4.7: UninstallAsync deletes the ProgramData dir itself
        // (the temp dir here), so the cleanup must not assume it
        // still exists.
        finally { if (Directory.Exists(dir)) Directory.Delete(dir, true); }
    }

    [Fact]
    public async Task LiveLog_DeliveredDuringUninstall_NotOnlyAfter()
    {
        // THE live-streaming proof (li: "不能实时同步是吗 只能终端
        // 跑完再显示过来是吗"): the LiveLog subscriber receives a
        // line WHILE UninstallAsync is still running — not only after
        // it returns. The subscriber blocks on the "正在删除服务"
        // line; at that moment the service must still be installed
        // (it is deleted only AFTER that line), and the uninstall
        // task must still be running. If lines were collected and
        // shown at the end, the task would already be complete and
        // the service already gone when the line arrived.
        var (fake, store, dir) = Make();
        try
        {
            var installId = store.GetOrCreateInstallId();
            var guid = "{" + Guid.NewGuid().ToString("D") + "}";
            store.WriteState(new InstallState(installId, guid, ["1.1.1.1"], "Smart",
                null, null, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow));
            fake.Rules.Add(new NrptRule(guid, NrptOwnership.DisplayName, ".",
                ["1.1.1.1"], NrptOwnership.BuildComment(installId), false));
            fake.ServiceInstalled = true;
            fake.ServiceRunning = true;
            var engine = new Engine(fake, store, new Settings());
            var delivered = new ManualResetEventSlim(false);
            var proceed = new ManualResetEventSlim(false);
            var serviceStillInstalledAtDelivery = false;
            engine.LiveLog += line =>
            {
                if (!line.Contains("正在删除服务")) return;
                serviceStillInstalledAtDelivery = fake.ServiceInstalled;
                delivered.Set();
                proceed.Wait(TimeSpan.FromSeconds(10));
            };
            var task = Task.Run(() => GuiServiceControl.UninstallAsync(fake, engine, store, log: engine.EmitLog));
            Assert.True(delivered.Wait(TimeSpan.FromSeconds(30)), "no live line was delivered during uninstall");
            Assert.False(task.IsCompleted, "uninstall finished before its live line was delivered — lines are batched, not streamed");
            Assert.True(serviceStillInstalledAtDelivery, "service was already deleted when the '正在删除服务' line arrived");
            proceed.Set();
            var (ok, _) = await task;
            Assert.True(ok);
        }
        // 0.4.7: UninstallAsync deletes the ProgramData dir itself
        // (the temp dir here), so the cleanup must not assume it
        // still exists.
        finally { if (Directory.Exists(dir)) Directory.Delete(dir, true); }
    }

    [Fact]
    public async Task DiagnoseAsync_StreamsEachSampleLive_BeforeItReturns()
    {
        // Same proof for detection: the first sample's onSample
        // callback fires WHILE DiagnoseAsync is still running (the
        // callback blocks, so the task cannot have finished), and
        // every sample is delivered in order. Before 0.4.6 the GUI
        // printed all samples only AFTER this method returned, so
        // the window showed nothing for the whole ~1 min diagnosis
        // and then all the lines at once.
        var delivered = new ManualResetEventSlim(false);
        var proceed = new ManualResetEventSlim(false);
        var seen = new List<DnsTiming>();
        var task = SystemDiagnosis.DiagnoseAsync(new Settings(), TunCore.Xray, tunRunning: true,
            onSample: s =>
            {
                seen.Add(s);
                if (seen.Count == 1)
                {
                    delivered.Set();
                    proceed.Wait(TimeSpan.FromSeconds(30));
                }
            });
        Assert.True(delivered.Wait(TimeSpan.FromSeconds(120)), "first sample never streamed");
        Assert.False(task.IsCompleted, "diagnosis finished before its first sample was delivered — samples are batched, not streamed");
        proceed.Set();
        var finished = await Task.WhenAny(task, Task.Delay(TimeSpan.FromSeconds(120)));
        Assert.Same(task, finished);
        var result = await task;
        Assert.Equal(result.Samples.Count, seen.Count);
        Assert.True(seen.Select(s => s.Domain + "|" + s.QueryKind)
            .SequenceEqual(result.Samples.Select(s => s.Domain + "|" + s.QueryKind)));
    }

    [Fact]
    public void MainForm_StreamsLive_NotBatched()
    {
        // The form's own wiring: detection streams each sample via
        // onSample (not a post-loop foreach after the await), and
        // install/uninstall pass Engine.EmitLog — the SAME LiveLog
        // event as detection — so their steps stream too.
        var form = MainForm();
        Assert.Contains("onSample: s => LogLineFromAnyThread(", form);
        Assert.Contains("private void LogLineFromAnyThread(string line)", form);
        Assert.Contains("GuiServiceControl.Install(_sys, _store, log: _engine.EmitLog)", form);
        Assert.Contains("GuiServiceControl.StartService(_sys, log: _engine.EmitLog)", form);
        Assert.Contains("GuiServiceControl.UninstallAsync(_sys, _engine, _store, log: _engine.EmitLog)", form);
        Assert.DoesNotContain("foreach (var s in result.Samples)", form);
    }

    [Fact]
    public void ThirdLine_StillPresent_OnOpen_AndOnlyThreeStates()
    {
        // The third line must exist in the form at all — its label
        // is "v2rayN TUN 检测结果" and its initial value is
        // "还没测过", visible on open before any test. (In 0.4.5
        // the label existed in code but its row was clipped out of
        // the visible box, so this test also pins the guard + the
        // explicit heights above, not just the label.)
        var form = MainForm();
        Assert.Contains("Text = \"v2rayN TUN 检测结果\"", form);
        Assert.Contains("Text = \"还没测过\"", form);
        Assert.Contains("_lblCheckName, 0, 2", form);
        Assert.Contains("_lblCheckColon, 1, 2", form);
        Assert.Contains("_lblCheckValue, 2, 2", form);
    }
}
