using System.Text.RegularExpressions;
using DnsFix.Core;
using Xunit;

namespace DnsFix.Tests;

/// <summary>0.4.2 tests, kept and updated for 0.4.3 where the
/// mechanism changed (three-column status, AutoSize bottom rows,
/// pure-text GitHub row). WinForms cannot run on this Linux VM, so
/// the form source is the checkable artifact — but the checks below
/// are MEASUREMENTS where a measurement is possible: the alignment
/// test executes StatusLayout, and the layout test executes
/// WindowLayout (the same constants MainForm builds from).</summary>
public sealed class V042Tests
{
    private static string SrcDir()
    {
        var attr = typeof(V042Tests).Assembly
            .GetCustomAttributes(typeof(System.Reflection.AssemblyMetadataAttribute), inherit: false)
            .OfType<System.Reflection.AssemblyMetadataAttribute>()
            .FirstOrDefault(a => a.Key == "DnsFixSrcDir");
        return attr?.Value is { } v ? Path.GetFullPath(v) : "";
    }

    private static string MainForm() => File.ReadAllText(Path.Combine(SrcDir(), "DnsFixGui", "MainForm.cs"));
    private static string GuiProgram() => File.ReadAllText(Path.Combine(SrcDir(), "DnsFixGui", "Program.cs"));

    [Fact]
    public void Version_Is043()
    {
        Assert.Contains("<Version>0.4.7</Version>",
            File.ReadAllText(Path.Combine(SrcDir(), "DnsFixGui", "DnsFixGui.csproj")));
        Assert.Contains("v2rayN TUN DNS 修复 0.4.7", MainForm());
        Assert.DoesNotContain("修复 0.4.3", MainForm());
    }

    [Fact]
    public void Status_AllThreeRows_ThreeColumns_ColonOwnColumn()
    {
        // 0.4.3 ROOT CAUSE: the colon lived INSIDE the name label,
        // so its X = label start + text width, and the three texts
        // have different widths — the colons could never land on the
        // same X. Now the table has THREE columns: name (no colon) /
        // colon alone / value. The colon column is one fixed width
        // for all three rows, so all three colons share one X by
        // construction. The test asserts the mechanism, not just the
        // alignment words.
        var src = MainForm();
        Assert.Contains("ColumnCount = 3,", src);
        Assert.Contains("RowCount = 3,", src);
        Assert.Contains("new[] { _lblTunName, _lblServiceName, _lblCheckName }", src);
        Assert.Contains("ColumnStyle(SizeType.Absolute, nameWidth)", src);
        Assert.Contains("ColumnStyle(SizeType.Absolute, colonWidth)", src);
        Assert.Contains("StatusLayout.ColonColumnWidth(", src);
        // All three name labels: anchored right, NO colon in text.
        // All three colon labels: one "：" each, centred.
        // All three value labels: anchored left.
        Assert.Equal(3, Count(src, "Anchor = AnchorStyles.Right"));
        Assert.Equal(3, Count(src, "Anchor = AnchorStyles.Left, TextAlign"));
        Assert.Equal(3, Count(src, "Text = \"：\""));
        Assert.Contains("_lblTunColon", src);
        Assert.Contains("_lblServiceColon", src);
        Assert.Contains("_lblCheckColon", src);
        Assert.Contains("Text = \"v2rayN TUN 开关状态\"", src);
        Assert.Contains("Text = \"v2rayN TUN 补丁状态\"", src);
        Assert.Contains("Text = \"v2rayN TUN 检测结果\"", src);
        Assert.DoesNotContain("Text = \"v2rayN TUN 开关状态：\"", src);
        Assert.DoesNotContain("Text = \"v2rayN TUN 补丁状态：\"", src);
        Assert.DoesNotContain("Text = \"v2rayN TUN 检测结果：\"", src);
        Assert.DoesNotContain("_lblLastCheckLine", src);
        // Same font size on all labels (3 names + 3 colons + 3
        // values + 4 buttons = 13 x 11 pt in total).
        Assert.Equal(13, Count(src, "Font = new Font(\"Microsoft YaHei\", 11)"));
        // Values are only ever set through the value labels.
        Assert.Contains("SetTextIfChanged(_lblCheckValue, verdict.StatusValue)", src);
    }

    [Fact]
    public void StatusLayout_PixelEquality_ColonAndValue_Exact()
    {
        // 100% ALIGNMENT, MEASURED IN PIXELS — this test EXECUTES
        // the production layout math (StatusLayout, the class
        // MainForm builds its table from), it does not just scan
        // source. The geometry does not depend on the values at all,
        // only on the name/colon widths — so the test runs several
        // different width triples and demands EXACT equality: a 1 px
        // difference fails.
        foreach (var widths in new[]
        {
            new[] { 168, 196, 182 },
            new[] { 100, 100, 100 },
            new[] { 250, 180, 230 },
            new[] { 1, 500, 37 },
        })
        {
            var colW = StatusLayout.NameColumnWidth(widths);
            Assert.Equal(widths.Max() + StatusLayout.ColumnPadding, colW);
            var colonW = StatusLayout.ColonColumnWidth(11);
            Assert.Equal(15, colonW);
            var rows = StatusLayout.LayoutRows(columnLeft: 0, colW, colonW);
            Assert.Equal(3, rows.Count);
            // NameRight EXACTLY equal for all three rows.
            Assert.True(rows.All(r => r.NameRight == rows[0].NameRight),
                $"NameRight differs: {string.Join(", ", rows.Select(r => r.NameRight))}");
            // ColonLeft EXACTLY equal for all three rows.
            Assert.True(rows.All(r => r.ColonLeft == rows[0].ColonLeft),
                $"ColonLeft differs: {string.Join(", ", rows.Select(r => r.ColonLeft))}");
            // ColonRight / ValueLeft EXACTLY equal for all three rows.
            Assert.True(rows.All(r => r.ColonRight == rows[0].ColonRight),
                $"ColonRight differs: {string.Join(", ", rows.Select(r => r.ColonRight))}");
            Assert.True(rows.All(r => r.ValueLeft == rows[0].ValueLeft),
                $"ValueLeft differs: {string.Join(", ", rows.Select(r => r.ValueLeft))}");
            // The edges meet: NameRight == ColonLeft, ColonRight == ValueLeft.
            Assert.Equal(rows[0].NameRight, rows[0].ColonLeft);
            Assert.Equal(rows[0].ColonRight, rows[0].ValueLeft);
            // Same row height, all rows.
            Assert.True(rows.All(r => r.Height == StatusLayout.RowHeight));
            Assert.Equal(0, rows[0].Top);
            Assert.Equal(StatusLayout.RowHeight, rows[1].Top);
            Assert.Equal(2 * StatusLayout.RowHeight, rows[2].Top);
        }
        // The form must actually USE this class — otherwise the
        // test would be proving a dead model, not the window.
        var src = MainForm();
        Assert.Contains("StatusLayout.NameColumnWidth(", src);
        Assert.Contains("StatusLayout.ColonColumnWidth(", src);
        Assert.Contains("StatusLayout.RowHeight", src);
    }

    [Fact]
    public void LayoutBudget_GithubRow_FullyVisible_WithPaddingBelow()
    {
        // 0.4.3: EXECUTES WindowLayout (the same constants MainForm
        // builds its root table from), it does not just scan source.
        // Bottom rows are AutoSize, so the note gets its 2 lines and
        // GitHub gets its 1 line; the log is the only flexible row.
        var clientH = WindowLayout.FormHeight - WindowLayout.TitleBarAndBorders;
        var rows = WindowLayout.Layout(clientH);
        Assert.Equal(6, rows.Count);
        // Rows are sequential, no intersections, by construction.
        for (var i = 1; i < rows.Count; i++)
            Assert.Equal(rows[i - 1].Bottom, rows[i].Top);
        var log = rows.Single(r => r.Name == "log");
        var note = rows.Single(r => r.Name == "note");
        var github = rows.Single(r => r.Name == "github");
        Assert.True(note.Bottom <= github.Top, "note must end before the GitHub row starts");
        Assert.True(github.Bottom + WindowLayout.BottomPadding <= clientH,
            "GitHub row must end at least 16 px above the client bottom");
        Assert.True(log.Height >= WindowLayout.LogMinHeight,
            $"log gets only {log.Height} px — window too short for its content");
        // And the form must actually USE these constants.
        var src = MainForm();
        Assert.Contains("WindowLayout.FormWidth", src);
        Assert.Contains("WindowLayout.FormHeight", src);
        Assert.Contains("WindowLayout.GapHeight", src);
        Assert.Contains("WindowLayout.ButtonsHeight", src);
        Assert.Contains("new RowStyle(SizeType.AutoSize)", src);
        Assert.DoesNotContain("new RowStyle(SizeType.Absolute, 40)", src);
        Assert.DoesNotContain("new RowStyle(SizeType.Absolute, 28)", src);
        Assert.Contains("MinimumSize = new Size(0, 120)", src);
    }

    [Fact]
    public void OneAlignedColumn_SameLeftRightEdges()
    {
        // li: the whole window must read as ONE aligned column —
        // status box, log box, buttons, note and GitHub row share
        // the same left/right edges. That is exactly what a single
        // Dock=Fill column with one Padding gives: every row is a
        // Dock=Fill child of the same root table, and no row sets
        // its own left/right Margin.
        var src = MainForm();
        Assert.Contains("ColumnCount = 1,", src);
        Assert.Contains("Padding = new Padding(WindowLayout.RootPadding, WindowLayout.RootPadding, WindowLayout.RootPadding, WindowLayout.BottomPadding)", src);
        // Root rows are all children of that one column.
        Assert.Contains("root.Controls.Add(statusBox, 0, 0)", src);
        Assert.Contains("root.Controls.Add(_logBox, 0, 1)", src);
        Assert.Contains("root.Controls.Add(grid, 0, 3)", src);
        Assert.Contains("root.Controls.Add(_note, 0, 4)", src);
        Assert.Contains("root.Controls.Add(_lnkGithub, 0, 5)", src);
        // No row adds its own horizontal margin that would make its
        // edges ragged: the grid's margin is bottom-only.
        Assert.Contains("Margin = new Padding(0, 0, 0, 8)", src);
        Assert.DoesNotContain("Margin = new Padding(12", src);
    }

    [Fact]
    public void PauseLink_RemovedEntirely_CliOnly()
    {
        // li: the "暂停 + 紧急恢复" link is not needed — delete it.
        // No link, no replacement link, no handler. The space it
        // occupied is a clean 12 px gap row (checked above).
        var src = MainForm();
        Assert.DoesNotContain("_lnkPause", src);
        Assert.DoesNotContain("OnPauseAsync", src);
        Assert.DoesNotContain("Text = \"暂停 + 紧急恢复\"", src);
        // Emergency recovery itself is NOT deleted: it stays in the
        // CLI (DnsFix.exe emergency-recover), backed by the same
        // Core methods the GUI used to call.
        Assert.Contains("emergency-recover", GuiProgram());
        var core = File.ReadAllText(Path.Combine(SrcDir(), "DnsFix.Core", "GuiServiceControl.cs"));
        Assert.Contains("PauseAndRecover", core);
        // And NO user-facing text anywhere may still point at the
        // removed link: the uninstall-failure message used to say
        // "先点暂停 + 紧急恢复" — that button is gone, so the
        // message must now point at the CLI command instead. (This
        // guard caught a real leftover during the 0.4.2 build.)
        Assert.DoesNotContain("先点“暂停 + 紧急恢复”", core);
        Assert.Contains("emergency-recover --apply", core);
        // The CLI help banner must say 0.4.5, not the old version.
        Assert.Contains("v2rayN TUN DNS Fix 0.4.7", GuiProgram());
        Assert.DoesNotContain("v2rayN TUN DNS Fix 0.4.3", GuiProgram());
    }

    [Fact]
    public void LogBox_ReadOnly_NoCaret_NoBlueFocusBorder_Placeholder()
    {
        // 0.4.1 screenshot: the log box was empty with a blinking
        // caret, and a blue line ran across the window at its bottom
        // edge — that was the FOCUSED Fixed3D TextBox border. Fix:
        // FixedSingle border, TabStop=false, HideSelection, focus
        // goes to a button on load, and one placeholder line until
        // the first real output clears it.
        var src = MainForm();
        Assert.Contains("TabStop = false,", src);
        Assert.Contains("HideSelection = true,", src);
        Assert.Contains("BorderStyle = BorderStyle.FixedSingle,", src);
        Assert.DoesNotContain("BorderStyle.Fixed3D", src);
        Assert.Contains("_btnDetect.Focus()", src);
        // 0.4.3: the buttons are BELOW the log box — the old
        // placeholder said "上方" (wrong direction, spotted by li).
        Assert.Contains("LogPlaceholder = \"点击下方按钮开始，运行结果会在这里滚动显示。\"", src);
        Assert.DoesNotContain("点击上方按钮开始", src);
        Assert.Contains("_logBox.Text = LogPlaceholder;", src);
        Assert.Contains("_logPlaceholderShown = true;", src);
        Assert.Contains("if (_logPlaceholderShown)", src);
        Assert.Contains("_logBox.Text = \"\";", src);
        // The placeholder is display-only: it is never written to
        // the LogBuffer (which would make it reappear / be counted).
        Assert.DoesNotContain("_logBuffer.Append(LogPlaceholder", src);
        // Still read-only, still no log file, still no "view log".
        Assert.Contains("ReadOnly = true,", src);
        Assert.DoesNotContain("查看日志文件", src);
    }

    [Fact]
    public void GithubRow_PureTextOnly_NoIcon()
    {
        // 0.4.3 (li): pure text only — the hand-drawn icon kept
        // reading as a black blob, so it is deleted entirely. The
        // GitHub row is the last root row (AutoSize, see the budget
        // test); the LinkLabel itself is the row's content.
        var src = MainForm();
        Assert.Contains("root.Controls.Add(_lnkGithub, 0, 5)", src);
        Assert.DoesNotContain("GitHubMarkImage", src);
        Assert.DoesNotContain("_githubMark", src);
        Assert.DoesNotContain("githubCell", src);
        Assert.DoesNotContain("PictureBox", src);
        Assert.Contains("RepoUrl = \"https://github.com/johnnyliat\"", src);
        Assert.Contains("Text = \"GitHub 项目仓库\"", src);
    }

    private static int Count(string text, string needle)
    {
        var n = 0; var i = 0;
        while ((i = text.IndexOf(needle, i, StringComparison.Ordinal)) >= 0) { n++; i += needle.Length; }
        return n;
    }
}
