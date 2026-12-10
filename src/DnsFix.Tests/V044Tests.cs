using DnsFix.Core;
using Xunit;

namespace DnsFix.Tests;

/// <summary>0.4.4 tests: li's FINAL wording for the three status lines
/// after his 0.4.3 screenshot (red arrows), plus the taller status box
/// and the bottom that was still clipped.
///
/// - Line 1 is now "v2rayN TUN 开关状态" (TUN on/off in v2rayN itself),
///   line 2 "v2rayN TUN 补丁状态" (patch running or not). Both values
///   ONLY "开启" / "关闭". Line 3 stays "v2rayN TUN 检测结果"
///   ("还没测过" / "异常" / "正常" — 0.4.5: state only, no number
///   in the status line; the numbers scroll in the log, li
///   2026-12-10).
/// - Status box taller: row height 28 -&gt; 36 px, box padding 8 -&gt; 12 px
///   top/bottom, so the three lines are spaced out, not cramped.
/// - Bottom still occluded in 0.4.3 (GitHub text sat right on the
///   window's bottom edge): window 700 -&gt; 740 px, and the padding
///   below the GitHub row is now its own constant, 16 px.
/// - Alignment mechanism is UNCHANGED from 0.4.3 (three columns:
///   name / colon alone / value, by construction) — the tests below
///   re-execute it with the new labels, they do not just re-assert
///   the old numbers.
///
/// Honest limit, as in 0.4.3: this Linux VM cannot render a WinForms
/// window, so no test here has seen the rendered window. What the
/// tests execute is the layout code MainForm actually builds from
/// (StatusLayout + WindowLayout in Core). The pixels on li's screen
/// still need his screenshot to confirm.</summary>
public sealed class V044Tests
{
    private static string SrcDir()
    {
        var attr = typeof(V044Tests).Assembly
            .GetCustomAttributes(typeof(System.Reflection.AssemblyMetadataAttribute), inherit: false)
            .OfType<System.Reflection.AssemblyMetadataAttribute>()
            .FirstOrDefault(a => a.Key == "DnsFixSrcDir");
        return attr?.Value is { } v ? Path.GetFullPath(v) : "";
    }

    private static string MainForm() => File.ReadAllText(Path.Combine(SrcDir(), "DnsFixGui", "MainForm.cs"));
    private static string Presenter() => File.ReadAllText(Path.Combine(SrcDir(), "DnsFix.Core", "GuiPresenter.cs"));

    [Fact]
    public void Version_Is044()
    {
        Assert.Contains("<Version>0.4.7</Version>",
            File.ReadAllText(Path.Combine(SrcDir(), "DnsFixGui", "DnsFixGui.csproj")));
        Assert.Contains("<Version>0.4.7</Version>",
            File.ReadAllText(Path.Combine(SrcDir(), "DnsFix.Core", "DnsFix.Core.csproj")));
        Assert.Contains("v2rayN TUN DNS 修复 0.4.7", MainForm());
        Assert.Contains("v2rayN TUN DNS Fix 0.4.7",
            File.ReadAllText(Path.Combine(SrcDir(), "DnsFixGui", "Program.cs")));
        Assert.DoesNotContain("v2rayN TUN DNS Fix 0.4.3",
            File.ReadAllText(Path.Combine(SrcDir(), "DnsFixGui", "Program.cs")));
    }

    [Fact]
    public void StatusLabels_Renamed_FinalWording_OldLabelsGoneFromUI()
    {
        // li's final wording (2026-12-10, 0.4.3 screenshot + message):
        //   v2rayN TUN 开关状态：开启 / 关闭   (v2rayN's own TUN on/off)
        //   v2rayN TUN 补丁状态：开启 / 关闭   (patch running or not)
        //   v2rayN TUN 检测结果：还没测过 / 异常 / 正常 (0.4.5:
        //   state only, no number in the status line — li.)
        // The old labels must not appear ANYWHERE in the UI code
        // (MainForm.cs + GuiPresenter.cs). The one remaining mention
        // of the old names in the whole src tree is the historical
        // root-cause comment in StatusLayout.cs ("in 0.4.0–0.4.2 the
        // colon lived inside ...") — documentation of what was wrong,
        // not a UI string, so the assertion is scoped to the UI files.
        var form = MainForm();
        var presenter = Presenter();
        Assert.Contains("Text = \"v2rayN TUN 开关状态\"", form);
        Assert.Contains("Text = \"v2rayN TUN 补丁状态\"", form);
        Assert.Contains("Text = \"v2rayN TUN 检测结果\"", form);
        Assert.Contains("\"v2rayN TUN 开关状态\"", presenter);
        Assert.Contains("\"v2rayN TUN 补丁状态\"", presenter);
        Assert.Contains("上面「v2rayN TUN 补丁状态」", presenter);
        foreach (var src in new[] { form, presenter })
        {
            Assert.DoesNotContain("v2rayN TUN 目前状态", src);
            Assert.DoesNotContain("v2rayN 补丁服务状态", src);
        }
        // And the colon is still NOT inside any name label (0.4.3
        // fundamental fix, unchanged).
        Assert.DoesNotContain("Text = \"v2rayN TUN 开关状态：\"", form);
        Assert.DoesNotContain("Text = \"v2rayN TUN 补丁状态：\"", form);
        Assert.DoesNotContain("Text = \"v2rayN TUN 检测结果：\"", form);
    }

    [Fact]
    public void StatusValues_AreOnlyOnOrOff_ForBothStateLines()
    {
        // li: line 1 and line 2 show ONLY 开启 or 关闭 — nothing else.
        // GuiPresenter.Lines is the single source for both values.
        // 0.4.7: Lines takes no service status any more (patch status
        // is rule presence), so the matrix is rule x TUN, not service.
        var tunUp = new TunAdapterInfo("xray_tun", "xray_tun", true, ["172.18.0.1"], [], ["1.1.1.1"], TunCore.Xray);
        var tunDown = new TunAdapterInfo("xray_tun", "xray_tun", false, ["172.18.0.1"], [], ["1.1.1.1"], TunCore.Xray);
        var own = new NrptRule("{3B88A720-061A-455A-A98F-B69F55180C2E}", NrptOwnership.DisplayName, ".",
            ["1.1.1.1"], NrptOwnership.BuildComment("f26ffcc5-a07d-44a0-b5b8-c90acf88027b"), false);
        foreach (var (tun, rule) in new[] { (tunUp, (NrptRule?)null), (tunUp, own), (tunDown, (NrptRule?)null), (tunDown, own) })
        {
            var snap = new DetectSnapshot(
                DateTimeOffset.UtcNow, "Microsoft Windows 10.0.26300", true, true,
                [tun], [], "D:\\v2rayN\\v2rayN.exe", "xray.exe", null, [],
                TunCore.Xray, rule is null ? [] : [rule], rule, [], [], [], "");
            var lines = GuiPresenter.Lines(snap);
            Assert.Equal("v2rayN TUN 开关状态", lines.TunName);
            Assert.Equal("v2rayN TUN 补丁状态", lines.ServiceName);
            Assert.True(lines.TunValue is "开启" or "关闭");
            Assert.True(lines.ServiceValue is "开启" or "关闭");
        }
    }

    [Fact]
    public void StatusBox_Taller_RowHeight36_Padding16()
    {
        // li: "这个框框上下再拉高一些" — row height 28 -> 36 px and
        // the box's top/bottom padding 8 -> 12 px (0.4.4), then
        // 12 -> 16 px (0.4.6: box a bit bigger than the text, clear
        // space above the first line and below the third), so the
        // three lines are spaced out, not cramped. StatusBoxHeight =
        // 3*36 + 32 + 2 + 6 = 148. Padding comes from the
        // StatusBoxPadding constant, not a literal, so the model and
        // the form share one number.
        Assert.Equal(36, StatusLayout.RowHeight);
        Assert.Equal(16, StatusLayout.StatusBoxPadding);
        Assert.Equal(148, WindowLayout.StatusBoxHeight);
        var src = MainForm();
        Assert.Contains("Padding(StatusLayout.StatusBoxPadding, StatusLayout.StatusBoxPadding, StatusLayout.StatusBoxPadding, StatusLayout.StatusBoxPadding)", src);
        Assert.Contains("StatusLayout.RowHeight", src);
        // The rows still use the same height, all three equal.
        var rows = StatusLayout.LayoutRows(columnLeft: 0,
            StatusLayout.NameColumnWidth(new[] { 168, 196, 182 }),
            StatusLayout.ColonColumnWidth(11));
        Assert.True(rows.All(r => r.Height == 36));
        Assert.Equal(0, rows[0].Top);
        Assert.Equal(36, rows[1].Top);
        Assert.Equal(72, rows[2].Top);
    }

    [Fact]
    public void Alignment_StillExact_WithNewLabels()
    {
        // The three-column mechanism is unchanged from 0.4.3, but
        // re-execute it: the new names have different lengths
        // ("v2rayN TUN 开关状态" is shorter than the old
        // "v2rayN TUN 目前状态"), so the name column width changes —
        // the colons and values must STILL be exactly equal.
        foreach (var widths in new[]
        {
            new[] { 150, 170, 165 },
            new[] { 100, 100, 100 },
            new[] { 250, 180, 230 },
            new[] { 1, 500, 37 },
        })
        {
            var rows = StatusLayout.LayoutRows(columnLeft: 12,
                StatusLayout.NameColumnWidth(widths),
                StatusLayout.ColonColumnWidth(11));
            Assert.Equal(3, rows.Count);
            Assert.True(rows.All(r => r.ColonLeft == rows[0].ColonLeft),
                $"ColonLeft differs: {string.Join(", ", rows.Select(r => r.ColonLeft))}");
            Assert.True(rows.All(r => r.ColonRight == rows[0].ColonRight));
            Assert.True(rows.All(r => r.ValueLeft == rows[0].ValueLeft),
                $"ValueLeft differs: {string.Join(", ", rows.Select(r => r.ValueLeft))}");
            Assert.Equal(rows[0].NameRight, rows[0].ColonLeft);
            Assert.Equal(rows[0].ColonRight, rows[0].ValueLeft);
        }
    }

    [Fact]
    public void BottomPadding16_GithubFullyVisible_Window740()
    {
        // li: "目前最下方还是有文字遮挡" — in 0.4.3 the GitHub text
        // sat right on the window's bottom edge. 0.4.4: window
        // 700 -> 740 px, and the padding below the GitHub row is its
        // own constant, 16 px. Execute the production layout and
        // demand: rows sequential with no intersections, note ends
        // before GitHub starts, GitHub ends at least 16 px above the
        // client bottom, log still gets >= 120 px.
        Assert.Equal(740, WindowLayout.FormHeight);
        Assert.Equal(16, WindowLayout.BottomPadding);
        Assert.Equal(780, WindowLayout.FormWidth);
        var clientH = WindowLayout.FormHeight - WindowLayout.TitleBarAndBorders;
        var rows = WindowLayout.Layout(clientH);
        Assert.Equal(6, rows.Count);
        for (var i = 1; i < rows.Count; i++)
            Assert.Equal(rows[i - 1].Bottom, rows[i].Top);
        var log = rows.Single(r => r.Name == "log");
        var note = rows.Single(r => r.Name == "note");
        var github = rows.Single(r => r.Name == "github");
        Assert.True(note.Bottom <= github.Top, "note must end before the GitHub row starts");
        Assert.True(github.Bottom + WindowLayout.BottomPadding <= clientH,
            $"GitHub row ends {github.Bottom}, client is {clientH} — still clipped");
        Assert.True(log.Height >= WindowLayout.LogMinHeight,
            $"log gets only {log.Height} px");
        // The form must actually build from these constants.
        var src = MainForm();
        Assert.Contains("WindowLayout.FormHeight", src);
        Assert.Contains("WindowLayout.BottomPadding", src);
    }
}
