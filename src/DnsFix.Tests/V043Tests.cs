using DnsFix.Core;
using Xunit;

namespace DnsFix.Tests;

/// <summary>0.4.3 tests: the two FUNDAMENTAL fixes li demanded after
/// the 0.4.2 screenshot — (1) the colon is its own column, (2) the
/// bottom rows are AutoSize so overlap is impossible by construction
/// — plus the honest admission that this Linux VM cannot render a
/// WinForms window, and the placeholder direction fix ("下方", the
/// buttons are BELOW the log box).
///
/// What these tests can and cannot prove, stated plainly: WinForms
/// cannot run on this Linux VM (no Wine/Mono, no WindowsDesktop
/// runtime — `dotnet --list-runtimes` here shows only
/// Microsoft.NETCore.App / AspNetCore.App), so NO test here has ever
/// seen the rendered window. What the tests DO execute is the layout
/// code MainForm actually builds from (StatusLayout + WindowLayout
/// in Core): the geometry is proven, the pixels on li's screen are
/// still his to confirm. Any claim of "checked, no problem" for the
/// rendered window would be false, and is not made anywhere.</summary>
public sealed class V043Tests
{
    private static string SrcDir()
    {
        var attr = typeof(V043Tests).Assembly
            .GetCustomAttributes(typeof(System.Reflection.AssemblyMetadataAttribute), inherit: false)
            .OfType<System.Reflection.AssemblyMetadataAttribute>()
            .FirstOrDefault(a => a.Key == "DnsFixSrcDir");
        return attr?.Value is { } v ? Path.GetFullPath(v) : "";
    }

    private static string MainForm() => File.ReadAllText(Path.Combine(SrcDir(), "DnsFixGui", "MainForm.cs"));
    private static string BuildMd() => File.ReadAllText(Path.Combine(SrcDir(), "..", "BUILD.md"));

    [Fact]
    public void Version_Is043()
    {
        Assert.Contains("<Version>0.4.8</Version>",
            File.ReadAllText(Path.Combine(SrcDir(), "DnsFixGui", "DnsFixGui.csproj")));
        Assert.Contains("<Version>0.4.8</Version>",
            File.ReadAllText(Path.Combine(SrcDir(), "DnsFix.Core", "DnsFix.Core.csproj")));
        Assert.Contains("v2rayN TUN DNS 修复 0.4.8", MainForm());
        Assert.Contains("v2rayN TUN DNS Fix 0.4.8",
            File.ReadAllText(Path.Combine(SrcDir(), "DnsFixGui", "Program.cs")));
    }

    [Fact]
    public void StatusLayout_ThreeColumns_ColonOwnColumn_Exact()
    {
        // Execute the production math with the REAL label widths
        // (measured on Windows they are ~150–200 px; the test tries
        // several triples, including a pathological one).
        foreach (var (names, colon) in new[]
        {
            (new[] { 168, 196, 182 }, 11),
            (new[] { 100, 100, 100 }, 11),
            (new[] { 250, 180, 230 }, 20),
            (new[] { 1, 500, 37 }, 5),
        })
        {
            var nameW = StatusLayout.NameColumnWidth(names);
            var colonW = StatusLayout.ColonColumnWidth(colon);
            var rows = StatusLayout.LayoutRows(columnLeft: 12, nameW, colonW);
            Assert.Equal(3, rows.Count);
            // All three colons in the SAME column: ColonLeft equal.
            Assert.True(rows.All(r => r.ColonLeft == rows[0].ColonLeft));
            Assert.True(rows.All(r => r.ColonRight == rows[0].ColonRight));
            // All three values start at the same X: ValueLeft equal.
            Assert.True(rows.All(r => r.ValueLeft == rows[0].ValueLeft));
            // Edges meet exactly; changing a name width moves only
            // the name column, never a colon or a value.
            Assert.Equal(rows[0].NameRight, rows[0].ColonLeft);
            Assert.Equal(rows[0].ColonRight, rows[0].ValueLeft);
            Assert.Equal(12 + nameW, rows[0].NameRight);
            Assert.Equal(12 + nameW + colonW, rows[0].ValueLeft);
        }
    }

    [Fact]
    public void WindowLayout_NoTwoRowsIntersect_GithubFullyInside()
    {
        // Execute the production layout: rows are sequential, so no
        // two rectangles can intersect — and the GitHub row must end
        // inside the client area with padding below it.
        var clientH = WindowLayout.FormHeight - WindowLayout.TitleBarAndBorders;
        var rows = WindowLayout.Layout(clientH);
        Assert.Equal(6, rows.Count);
        for (var i = 0; i < rows.Count; i++)
        for (var j = i + 1; j < rows.Count; j++)
        {
            var a = rows[i]; var b = rows[j];
            var intersects = a.Top < b.Bottom && b.Top < a.Bottom;
            Assert.False(intersects, $"rows {a.Name} and {b.Name} intersect: [{a.Top},{a.Bottom}) vs [{b.Top},{b.Bottom})");
        }
        var note = rows.Single(r => r.Name == "note");
        var github = rows.Single(r => r.Name == "github");
        var log = rows.Single(r => r.Name == "log");
        Assert.True(note.Bottom <= github.Top, "note must end before GitHub starts — no spill");
        Assert.True(github.Bottom + WindowLayout.BottomPadding <= clientH,
            $"GitHub row ends {github.Bottom}, client is {clientH} — clipped");
        Assert.True(log.Height >= WindowLayout.LogMinHeight, $"log only {log.Height} px");
        Assert.Equal(WindowLayout.FormWidth, 780);
        Assert.Equal(WindowLayout.FormHeight, 740);
        // The form must build from these constants, not its own copy.
        var src = MainForm();
        Assert.Contains("WindowLayout.FormWidth", src);
        Assert.Contains("WindowLayout.FormHeight", src);
        Assert.Contains("WindowLayout.RootPadding", src);
        Assert.Contains("WindowLayout.GapHeight", src);
        Assert.Contains("WindowLayout.ButtonsHeight", src);
    }

    [Fact]
    public void BottomRows_AreAutoSize_NotFixedHeights()
    {
        // The overlap came from fixed heights: a 2-line note in a
        // 1-line-high row. In 0.4.3 the note row and the GitHub row
        // are AutoSize — height from their own content — and the log
        // is the ONLY Percent (flexible) row.
        var src = MainForm();
        Assert.Contains("root.RowStyles.Add(new RowStyle(SizeType.AutoSize));        // note", src);
        Assert.Contains("root.RowStyles.Add(new RowStyle(SizeType.AutoSize));        // github", src);
        Assert.DoesNotContain("new RowStyle(SizeType.Absolute, 40)", src);
        Assert.DoesNotContain("new RowStyle(SizeType.Absolute, 28)", src);
        Assert.Equal(1, Count(src, "RowStyle(SizeType.Percent, 100)"));
    }

    [Fact]
    public void Placeholder_SaysBelow_ButtonsAreBelowLog()
    {
        // li spotted it: the old placeholder said "点击上方按钮" —
        // wrong, the buttons are BELOW the log box. The fix, and the
        // audit of every other direction word in the UI:
        // - GuiPresenter "上面「v2rayN TUN 补丁状态」" is CORRECT: the
        //   status box is above the log box where that line appears.
        // - No other 上方/下方/上面/下面/左边/右边 string exists in
        //   the GUI's user-facing text (comments excepted).
        var src = MainForm();
        Assert.Contains("点击下方按钮开始，运行结果会在这里滚动显示。", src);
        Assert.DoesNotContain("点击上方按钮开始", src);
        var presenter = File.ReadAllText(Path.Combine(SrcDir(), "DnsFix.Core", "GuiPresenter.cs"));
        Assert.Contains("上面「v2rayN TUN 补丁状态」", presenter);
    }

    [Fact]
    public void GithubRow_PureTextOnly_NoIconAnywhere()
    {
        var src = MainForm();
        Assert.DoesNotContain("GitHubMarkImage", src);
        Assert.DoesNotContain("_githubMark", src);
        Assert.DoesNotContain("githubCell", src);
        Assert.DoesNotContain("PictureBox", src);
        Assert.DoesNotContain("FillEllipse", src);
        Assert.Contains("Text = \"GitHub 项目仓库\"", src);
        Assert.Contains("root.Controls.Add(_lnkGithub, 0, 5)", src);
    }

    [Fact]
    public void RootCause_IsWrittenDown_Honestly()
    {
        // The essential problem must be owned in writing, not
        // hidden: every version before 0.4.3 was "checked" on a
        // Linux VM that cannot render WinForms, so the checks were
        // code math, never a rendered window — that is why the same
        // defects kept coming back on li's machine.
        var md = BuildMd();
        Assert.Contains("## 0.4.3", md);
        Assert.Contains("ROOT CAUSE", md);
        Assert.Contains("cannot render", md);
        Assert.Contains("Wine", md);
        Assert.Contains("AutoSize", md);
        Assert.Contains("colon", md.ToLowerInvariant());
    }

    private static int Count(string text, string needle)
    {
        var n = 0; var i = 0;
        while ((i = text.IndexOf(needle, i, StringComparison.Ordinal)) >= 0) { n++; i += needle.Length; }
        return n;
    }
}
