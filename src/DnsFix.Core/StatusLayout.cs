namespace DnsFix.Core;

/// <summary>
/// Pixel geometry of the status box's three-row table — the single
/// source of truth for the 100% alignment li demanded (2026-12-10).
///
/// 0.4.3 ROOT CAUSE (why the colons never lined up, written down
/// honestly in BUILD.md §0.4.3): in 0.4.0–0.4.2 the "：" lived INSIDE
/// the name label ("v2rayN TUN 目前状态：" / "v2rayN 补丁服务状态：" /
/// "v2rayN TUN 检测结果："). In a proportional font (Microsoft YaHei /
/// Segoe UI — narrow Latin "v2rayN" letters, wide Chinese characters,
/// every character a different width) the colon's X = label start +
/// text width, and the three texts have different widths, so the
/// colons landed at different X no matter how the labels were
/// aligned. Right-aligning the whole label SHOULD have fixed it, but
/// 0.4.1/0.4.2 proved it does not hold reliably in WinForms when
/// AutoSize/Dock/Anchor interact — li's 0.4.2 screenshot still showed
/// the colons apart. Telling the builder to "right-align" again is
/// not a fix.
///
/// 0.4.3 FUNDAMENTAL FIX: the colon is NOT inside the name label any
/// more. The table has THREE columns:
///   Column 1: name only, WITHOUT colon, right-aligned.
///   Column 2: the colon alone ("："), its own fixed-width column.
///   Column 3: value only, left-aligned.
/// All three colons sit in the SAME column, so they are on the same
/// vertical line BY CONSTRUCTION, whatever the name lengths or the
/// font. All three values start at the same X BY CONSTRUCTION (the
/// left edge of column 3). Alignment no longer depends on text width,
/// font, or label AutoSize at all. MainForm builds its table from
/// this class, and the tests execute this class and demand EXACT
/// equality: ColonLeft equal for all three rows, ValueLeft equal for
/// all three rows, NameRight == ColonLeft, ColonRight == ValueLeft.
/// </summary>
public static class StatusLayout
{
    /// <summary>Row height, px. Same for all three rows, same font.</summary>
    public const int RowHeight = 36;

    /// <summary>Extra px added to the widest name so the text never
    /// touches the column edge.</summary>
    public const int ColumnPadding = 10;

    /// <summary>One fixed name-column width for all three rows:
    /// the widest measured name (WITHOUT colon), plus padding.</summary>
    public static int NameColumnWidth(IEnumerable<int> measuredNameWidths)
        => measuredNameWidths.Max() + ColumnPadding;

    /// <summary>One fixed colon-column width: the measured width of
    /// a single "：" in the same font, plus a couple of px so the
    /// colon never touches either edge.</summary>
    public static int ColonColumnWidth(int measuredColonWidth)
        => measuredColonWidth + 4;

    /// <summary>Pixel geometry of one row, in the table's own
    /// coordinate system (columnLeft = the table's left edge).</summary>
    public sealed record RowGeometry(
        int Top, int Height,
        int NameRight, int ColonLeft, int ColonRight, int ValueLeft);

    /// <summary>Compute all three rows. NameRight, ColonLeft,
    /// ColonRight and ValueLeft are the SAME numbers for every row:
    /// the edges of the name / colon / value columns.</summary>
    public static IReadOnlyList<RowGeometry> LayoutRows(
        int columnLeft, int nameColumnWidth, int colonColumnWidth)
    {
        var nameRight = columnLeft + nameColumnWidth;
        var colonRight = nameRight + colonColumnWidth;
        return Enumerable.Range(0, 3)
            .Select(i => new RowGeometry(
                Top: i * RowHeight,
                Height: RowHeight,
                NameRight: nameRight,
                ColonLeft: nameRight,
                ColonRight: colonRight,
                ValueLeft: colonRight))
            .ToList();
    }

    /// <summary>Panel padding inside the status box, px, top and
    /// bottom (0.4.4: 12; 0.4.6: 16 — li: the box must be a bit
    /// bigger than the text, with clear space above the first line
    /// and below the third line, so no text ever touches the box
    /// border. The box height follows the content — three lines how
    /// high, the box how high — plus this extra margin on top of
    /// the exact fit: +8 px total over the 0.4.4/0.4.5 box.)</summary>
    public const int StatusBoxPadding = 16;

    /// <summary>Border thickness of the status box (FixedSingle),
    /// total, px.</summary>
    public const int StatusBoxBorder = 2;

    /// <summary>Margin below the status box, px.</summary>
    public const int StatusBoxMarginBottom = 6;

    /// <summary>Height of the status box PANEL itself, px — the
    /// height its content needs, computed from the same constants
    /// the form builds from: 3 rows x 36 + padding 12+12 + border 2
    /// = 134. This is the number the form must actually give the
    /// panel; the root row gets this + the 6 px margin (148).</summary>
    public static int StatusBoxInnerHeight =>
        3 * RowHeight + 2 * StatusBoxPadding + StatusBoxBorder;

    /// <summary>0.4.6 ROOT CAUSE (li's 0.4.5 screenshot: the third
    /// line is missing entirely — "你是不是把文字拉高了框框 没把
    /// 框框显示拉高啊"). He is right. In 0.4.4/0.4.5 the row height
    /// was raised to 36 px and the MODEL said the box was 140 px,
    /// but the ACTUAL form put the status box in an AutoSize root
    /// row, and the box is a plain Panel. A Panel's PreferredSize
    /// does NOT reflect a Dock=Fill child — a docked control is
    /// excluded from the preferred-size calculation — so the
    /// AutoSize row gave the panel a height too small for three
    /// 36 px rows, and the TableLayoutPanel inside it clipped the
    /// third row below the panel's bottom edge. The text was made
    /// taller; the box that shows it was never actually made
    /// taller. That is the same blind-build problem as before:
    /// the model number (140) and the form number diverged, and
    /// nothing on this Linux VM could see it.
    ///
    /// 0.4.6 FUNDAMENTAL FIX: the status box height no longer
    /// comes from an AutoSize row at all. The root row is Absolute
    /// StatusBoxHeight (140), the panel's Height is set explicitly
    /// to StatusBoxInnerHeight (134) with the same number as its
    /// MinimumSize, the inner table's Height is set explicitly to
    /// 3 x RowHeight (108), and MainForm.EnsureStatusBoxFits()
    /// re-checks the real heights at Load time and grows the row
    /// if they ever fall short. Height comes from content, in one
    /// place, in numbers the form and the model share — not from
    /// a Panel's preferred size, which was never content-driven.</summary>
    /// <param name="panelHeight">The panel's actual Height, px.</param>
    /// <returns>True when all three 36 px rows fit inside the panel
    /// with its padding and border.</returns>
    public static bool StatusRowsFit(int panelHeight)
        => panelHeight >= StatusBoxInnerHeight;
}

/// <summary>
/// Whole-window vertical layout — the single source of truth for
/// the bottom of the window (0.4.3).
///
/// ROOT CAUSE of the bottom overlap (BUILD.md §0.4.3): the window
/// used FIXED pixel heights. The bottom note wraps to TWO lines, but
/// the space reserved for it was sized for ONE line, so the second
/// line spilled down into the GitHub row below it, and the GitHub
/// row was then clipped by the window's bottom edge — the total
/// content height was larger than the fixed window height. Adding a
/// few pixels to the window each time cannot fix that: the overlap
/// comes from the layout math, not from the window being a few
/// pixels short.
///
/// FUNDAMENTAL FIX: the root table's bottom rows are AutoSize — each
/// row's height comes from its own content (note = its 2 wrapped
/// lines, GitHub = its 1 text line), so no row can spill into the
/// next. The log box is the ONLY flexible row: it takes whatever
/// height is left, and it is the only row that shrinks if space is
/// needed. The rows are sequential by construction (each row's Top =
/// the previous row's Bottom), so two rows' rectangles can never
/// intersect. MainForm builds its root table from these constants,
/// and the tests EXECUTE <see cref="Layout"/> and assert: rows are
/// sequential with no intersections, note.Bottom &lt; GitHub.Top,
/// GitHub.Bottom + RootPadding &lt;= client height, log height &gt;=
/// LogMinHeight.
/// </summary>
public static class WindowLayout
{
    /// <summary>Window size, px. Deliberately generous: if the
    /// content needs the height, the window ships it — the log box
    /// gives up room, never the bottom rows.</summary>
    public const int FormWidth = 780;
    public const int FormHeight = 740;

    /// <summary>Root table padding on the top/left/right, px.</summary>
    public const int RootPadding = 12;

    /// <summary>Padding BELOW the GitHub row, px (0.4.4): li's 0.4.3
    /// screenshot still showed the GitHub text sitting right on the
    /// window's bottom edge, almost clipped. The bottom padding is
    /// now its own constant, 16 px, and the layout test demands
    /// GitHub.Bottom + BottomPadding &lt;= client height.</summary>
    public const int BottomPadding = 16;

    /// <summary>Clean gap row between the log box and the buttons.</summary>
    public const int GapHeight = 12;

    /// <summary>Buttons grid height: 2 rows x 48 px + margins.</summary>
    public const int ButtonsHeight = 104;

    /// <summary>Bottom note height, px: two 9 pt lines. The row
    /// itself is AutoSize in the form, so WinForms measures the real
    /// height; this is the model's upper bound for the budget.</summary>
    public const int NoteHeight = 36;

    /// <summary>GitHub text row height, px: one 9 pt line. The row
    /// itself is AutoSize in the form.</summary>
    public const int GithubHeight = 24;

    /// <summary>Minimum height the log box must still get, px.</summary>
    public const int LogMinHeight = 120;

    /// <summary>Title bar + window borders, px (conservative).</summary>
    public const int TitleBarAndBorders = 40;

    /// <summary>Status box height, px (0.4.4, li: "框框上下再拉高
    /// 一些"; 0.4.6, li: the box must be a bit bigger than the text):
    /// 3 rows x 36 + panel padding 16+16 + border ~2 +
    /// margin bottom 6 = 148. This is the ROOT ROW height: the panel
    /// itself is StatusLayout.StatusBoxInnerHeight (134), the other
    /// 6 px are its bottom margin, which the TableLayoutPanel
    /// reserves outside the panel. Single source of truth lives in
    /// StatusLayout — this only adds the margin.</summary>
    public static int StatusBoxHeight =>
        StatusLayout.StatusBoxInnerHeight + StatusLayout.StatusBoxMarginBottom;

    /// <summary>Pixel geometry of one root row, in the client area's
    /// coordinate system (Top = distance from the client top).</summary>
    public sealed record RowBounds(string Name, int Top, int Bottom)
    {
        public int Height => Bottom - Top;
    }

    /// <summary>Compute all six root rows for a given client height.
    /// Rows are sequential: each row's Top is the previous row's
    /// Bottom, so no two rows can ever intersect, by construction.
    /// The log row takes the remaining height.</summary>
    public static IReadOnlyList<RowBounds> Layout(int clientHeight)
    {
        var top = RootPadding;
        var rows = new List<RowBounds>();
        RowBounds Add(string name, int height)
        {
            var r = new RowBounds(name, top, top + height);
            rows.Add(r);
            top = r.Bottom;
            return r;
        }
        Add("status", StatusBoxHeight);
        var logHeight = clientHeight - RootPadding
            - (StatusBoxHeight + GapHeight + ButtonsHeight + NoteHeight + GithubHeight + BottomPadding);
        Add("log", logHeight);
        Add("gap", GapHeight);
        Add("buttons", ButtonsHeight);
        Add("note", NoteHeight);
        Add("github", GithubHeight);
        return rows;
    }
}
