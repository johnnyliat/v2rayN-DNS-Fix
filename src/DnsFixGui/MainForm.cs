using System.Diagnostics;
using System.Drawing;
using DnsFix.Core;

namespace DnsFixGui;

/// <summary>
/// The 0.4.6 window. Layout, top to bottom:
///   1. Status box — one bordered panel holding ONE THREE-column table
///      with THREE rows (li's final wording):
///        v2rayN TUN 开关状态  ：  开启 / 关闭
///        v2rayN TUN 补丁状态  ：  开启 / 关闭
///        v2rayN TUN 检测结果  ：  还没测过 / 异常 / 正常
///      (0.4.5: the third line shows ONLY the state — no number.
///      The numbers scroll in the log below — li 2026-12-10.)
///      0.4.3 ROOT CAUSE (BUILD.md §0.4.3 — why the colons never
///      lined up): in 0.4.0–0.4.2 the "：" lived INSIDE the name
///      label, so its X = label start + text width, and the three
///      texts have different widths in a proportional font — the
///      colons could never land on the same X. The fix is
///      structural, not another alignment tweak: column 1 is the
///      name WITHOUT colon (right-aligned), column 2 is the colon
///      ALONE in its own fixed-width column, column 3 is the value
///      (left-aligned). All three colons sit in the same column, so
///      they are on the same vertical line BY CONSTRUCTION, whatever
///      the name lengths or the font. No ✓/✗ (li: the text alone is
///      clear enough). No wrapping of any value.
///   2. Live terminal transcript — read-only multiline box,
///      append-only, auto-scroll. Shows the Engine's REAL output as
///      it happens (detect / probe / diagnosis / install / uninstall
///      / rule written / rule removed / service started / deleted /
///      errors), the same lines the CLI prints — not a paraphrase.
///      Display-only: the window writes no log file and never opens
///      one. On open it shows ONE grey placeholder line ("点击下方按钮
///      开始，运行结果会在这里滚动显示。"), cleared by the first real
///      output — so the box never looks empty/broken. The box never
///      takes focus (TabStop=false, focus goes to a button on load),
///      so there is no blinking caret and no blue focus border.
///      (The Windows service keeps its own minimal diagnostic.log
///      for debugging; the window never reads it.)
///   3. NO secondary link any more: li 2026-12-10 removed the
///      "暂停 + 紧急恢复" link entirely. The space it occupied is a
///      clean 12 px gap between the log box and the buttons.
///      Emergency recovery stays available via the CLI only
///      (DnsFix.exe emergency-recover). No "view log" link: there is
///      no GUI log file to view.
///   4. Four main buttons, 2x2: 安装 TUN 补丁 / 卸载 TUN 补丁 /
///      检测 TUN 是否有问题 (before install) / 检测 TUN 是否修复好 (after
///      install). Buttons 3 and 4 share the measurement code but NOT the
///      conclusion text (GuiPresenter.DiagnoseMode).
///   5. Bottom note (li's wording, adapted for single-file: there is no
///      folder to delete any more — the exe sits in the v2rayN folder,
///      so it says "删除这个 exe 文件", not "删除本文件夹", which would
///      have meant deleting the v2rayN folder itself).
///   6. Centred GitHub link at the very bottom, PURE TEXT ONLY
///      (RepoUrl constant below): "GitHub 项目仓库", no icon — li
///      2026-12-10: the hand-drawn icon kept reading as a black blob,
///      drop it entirely. Clicking the text opens the link.
///
///   0.4.3 BOTTOM OVERLAP — ROOT CAUSE (BUILD.md §0.4.3): the window
///   used FIXED pixel heights; the bottom note wraps to TWO lines but
///   its row was sized for ONE, so the second line spilled into the
///   GitHub row and the GitHub row was clipped by the window edge.
///   The fix is structural: the root table's bottom rows are AutoSize
///   (note = its 2 lines, GitHub = its 1 line), each row's height
///   comes from its own content, so no row can spill into the next;
///   the log box is the ONLY flexible row. The window is also taller
///   on purpose (780x740 since 0.4.4). See WindowLayout in Core —
///   the layout budget is computed from the same constants the form
///   uses, and the tests execute it: rows sequential, no
///   intersections, GitHub row fully inside the client area with
///   padding below it.
///
///   0.4.6 MISSING THIRD LINE — ROOT CAUSE (BUILD.md §0.4.6): li is
///   right — "你是不是把文字拉高了框框 没把框框显示拉高啊".
///   In 0.4.4/0.4.5 the rows were raised to 36 px and the model
///   said the box was 140 px, but the form put the box in an
///   AutoSize root row, and a Panel's PreferredSize does NOT
///   reflect a Dock=Fill child (docked controls are excluded from
///   the preferred-size calculation), so the row gave the panel a
///   height too small for three rows and the inner table clipped
///   the third line ("v2rayN TUN 检测结果：还没测过") below the
///   panel's bottom edge. The text was made taller; the box was
///   never actually made taller. Fix: the status row is now
///   Absolute StatusBoxHeight, the panel's Height is set
///   explicitly to StatusBoxInnerHeight with the same number as
///   its MinimumSize, the inner table's Height is explicit
///   (3 x 36), and EnsureStatusBoxFits() re-checks the real
///   heights at Load/Shown and grows them if they ever fall short.
///
///   HONEST LIMIT (BUILD.md §0.4.3): this Linux VM cannot render a
///   Windows WinForms window at all (no Wine/Mono, no
///   WindowsDesktop runtime here). Every "check" before 0.4.3 was
///   code math, never a rendered window — that is the essential
///   reason the same defects kept coming back on li's real machine.
///   0.4.3 is verified by bounds math executed from the same layout
///   constants the form builds from, NOT by a screenshot. The
///   rendered window still needs li's screenshot to confirm.
///
/// The form is deliberately thin: every button calls the same Engine /
/// GuiServiceControl methods the CLI uses — no NRPT logic lives here, so
/// a button cannot write a rule the CLI would not write.
///
/// ANTI-FLICKER (0.3.0 root causes, confirmed by reading MainForm.cs —
/// see BUILD.md §0.4.0 for the full list):
/// - Refresh NEVER touches the buttons (0.3.0 disabled + re-enabled all
///   six on every 5 s tick). Buttons are disabled only while a real
///   operation runs.
/// - A control's Text is only assigned when the new text differs
///   (SetTextIfChanged), and the light refresh skips ALL UI updates
///   when nothing changed.
/// - The log is append-only (LogBuffer, capped at 500 lines, bulk trim
///   from the top). The box is never cleared and refilled per update.
/// - Double-buffering is on (form + the log box + the layout panels).
/// - No control is ever re-created on refresh.
/// - No "已刷新。" line: li 2026-12-10 — a refresh that changes nothing
///   says nothing. There is no such string in this file, and a test
///   (NoRefreshedLine_Anywhere) fails if it ever comes back.
/// </summary>
public sealed class MainForm : Form
{
    /// <summary>GitHub link at the bottom of the window. ONE constant:
    /// li's profile today (it exists, so the link works now). When he
    /// publishes the repo, replace this ONE line with the repo URL
    /// (e.g. https://github.com/johnnyliat/v2rayN-DNS-Fix) — no other
    /// code change is needed. The repo does not exist yet; the profile
    /// link is the placeholder that already works.</summary>
    internal const string RepoUrl = "https://github.com/johnnyliat";

    private const string BottomNote =
        "如 v2rayN 官方已修复此问题，请先点「卸载 TUN 补丁」，\n再删除这个 exe 文件，即可清理干净。";

    /// <summary>Placeholder shown in the log box before any button is
    /// clicked. Display-only: it is NOT in the LogBuffer and is cleared
    /// by the first real output line.</summary>
    // 0.4.3: the buttons are BELOW the log box, not above it — the
    // old placeholder said "上方" (wrong direction, spotted by li).
    // Every direction word in the UI was checked against the real
    // layout (status box is above the log, buttons are below it).
    internal const string LogPlaceholder = "点击下方按钮开始，运行结果会在这里滚动显示。";

    private readonly Engine _engine;
    private readonly IWindowsSystem _sys;
    private readonly StateStore _store;
    // 0.4.6: the root table and the status box/table are FIELDS, not
    // constructor locals, so EnsureStatusBoxFits() can re-check and
    // repair their real heights at Load time (see below).
    private BufferedTable _root = null!;
    private Panel _statusBox = null!;
    private BufferedTable _statusTable = null!;
    private readonly LogBuffer _logBuffer = new();
    private readonly System.Windows.Forms.Timer _timer = new() { Interval = 5000 };
    private IDisposable? _ifaceSubscription;
    private bool _busy;
    private bool _logPlaceholderShown;
    private bool _refreshing;
    private bool _serviceInstalled;
    private bool _ownRulePresent;
    private bool _statusInitialised;
    // 0.4.7: set by OnInstallAsync/OnUninstallAsync after the
    // operation logged its own outcome, so the RefreshAsync in
    // their finally does not log the SAME flip again ("TUN 补丁：
    // …" right after "已卸载：…" was the 0.4.6 noise). The timer /
    // interface refreshes never set it, so a background change
    // (service auto-apply/remove on TUN toggle) still logs its
    // flip line. Consumed by the next RefreshAsync, whether or
    // not a flip happened.
    private bool _suppressPatchFlipLog;
    private string _shownTunValue = "";
    private string _shownServiceValue = "";
    // Log-file tail tracking: the file is the Engine/service record; the
    // GUI appends only lines it has not shown yet. GUI's own lines go to
    // the box only (not the file), so the delta can never double-show.

    // Status panel — ALL THREE rows in ONE THREE-column table
    // (0.4.3, li's final wording; the colon is a column of its own):
    //   v2rayN TUN 开关状态 | ： | 关闭 / 开启
    //   v2rayN TUN 补丁状态 | ： | 关闭 / 开启
    //   v2rayN TUN 检测结果 | ： | 还没测过 / 异常 / 正常
    //      (0.4.5: state only, no number in the status line — li.
    //      The numbers scroll in the log below.)
    // Column 1 (name, NO colon): AutoSize=true + Anchor=Right, so
    // the name's right edge lands on the column's right edge.
    // Column 2 (colon alone): Dock=Fill + TextAlign=MiddleCenter, so
    // the "：" sits centred in its own fixed-width column — the same
    // column for all three rows, so all three colons are on the same
    // vertical line BY CONSTRUCTION, whatever the name lengths.
    // Column 3 (value): AutoSize=true + Anchor=Left, so all values
    // start at the same X. Same 11 pt font everywhere.
    private readonly Label _lblTunName = new()
    {
        AutoSize = true,
        Anchor = AnchorStyles.Right, TextAlign = ContentAlignment.MiddleRight,
        Font = new Font("Microsoft YaHei", 11), Text = "v2rayN TUN 开关状态",
    };
    // One colon label per row — all three share the same column.
    private readonly Label _lblTunColon = new()
    {
        Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleCenter,
        Font = new Font("Microsoft YaHei", 11), Text = "：",
    };
    private readonly Label _lblTunValue = new()
    {
        AutoSize = true,
        Anchor = AnchorStyles.Left, TextAlign = ContentAlignment.MiddleLeft,
        Font = new Font("Microsoft YaHei", 11), Text = "检查中…",
    };
    private readonly Label _lblServiceName = new()
    {
        AutoSize = true,
        Anchor = AnchorStyles.Right, TextAlign = ContentAlignment.MiddleRight,
        Font = new Font("Microsoft YaHei", 11), Text = "v2rayN TUN 补丁状态",
    };
    private readonly Label _lblServiceColon = new()
    {
        Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleCenter,
        Font = new Font("Microsoft YaHei", 11), Text = "：",
    };
    private readonly Label _lblServiceValue = new()
    {
        AutoSize = true,
        Anchor = AnchorStyles.Left, TextAlign = ContentAlignment.MiddleLeft,
        Font = new Font("Microsoft YaHei", 11), Text = "检查中…",
    };
    private readonly Label _lblCheckName = new()
    {
        AutoSize = true,
        Anchor = AnchorStyles.Right, TextAlign = ContentAlignment.MiddleRight,
        Font = new Font("Microsoft YaHei", 11), Text = "v2rayN TUN 检测结果",
    };
    private readonly Label _lblCheckColon = new()
    {
        Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleCenter,
        Font = new Font("Microsoft YaHei", 11), Text = "：",
    };
    private readonly Label _lblCheckValue = new()
    {
        AutoSize = true,
        Anchor = AnchorStyles.Left, TextAlign = ContentAlignment.MiddleLeft,
        Font = new Font("Microsoft YaHei", 11), Text = "还没测过",
    };
    private readonly LogTextBox _logBox = new()
    {
        Dock = DockStyle.Fill,
        Multiline = true,
        ReadOnly = true,
        TabStop = false,
        HideSelection = true,
        ScrollBars = ScrollBars.Vertical,
        Font = new Font("Microsoft YaHei", 10),
        BorderStyle = BorderStyle.FixedSingle,
        MinimumSize = new Size(0, 120),
        Margin = new Padding(0, 0, 0, 6),
    };
    // No secondary link: li removed "暂停 + 紧急恢复" entirely in
    // 0.4.2. Emergency recovery is CLI-only (DnsFix.exe
    // emergency-recover). The gap row below is a clean 12 px space.
    private readonly Button _btnInstall = new() { Dock = DockStyle.Fill, Font = new Font("Microsoft YaHei", 11), Text = "安装 TUN 补丁" };
    private readonly Button _btnUninstall = new() { Dock = DockStyle.Fill, Font = new Font("Microsoft YaHei", 11), Text = "卸载 TUN 补丁" };
    private readonly Button _btnDetect = new() { Dock = DockStyle.Fill, Font = new Font("Microsoft YaHei", 11), Text = "检测 TUN 是否有问题" };
    private readonly Button _btnRecheck = new() { Dock = DockStyle.Fill, Font = new Font("Microsoft YaHei", 11), Text = "检测 TUN 是否修复好" };
    // 0.4.3: the note row is AutoSize — its height comes from its
    // own 2 wrapped lines, so it can never spill into the row below.
    // AutoSize=true + Anchor Left|Right (stretched horizontally,
    // height from content); no fixed 40 px row any more.
    private readonly Label _note = new()
    {
        AutoSize = true,
        Anchor = AnchorStyles.Left | AnchorStyles.Right,
        TextAlign = ContentAlignment.MiddleCenter,
        Font = new Font("Microsoft YaHei", 9),
        ForeColor = SystemColors.GrayText,
        Text = BottomNote,
    };
    // 0.4.3: GitHub row is PURE TEXT ONLY. No icon at all — the
    // hand-drawn mark kept reading as a black blob on li's screen,
    // so it is deleted entirely (no icon control, no drawing method,
    // no empty icon control that could overlap the note). One centred
    // LinkLabel; its row is AutoSize, height from its 1 line.
    private readonly LinkLabel _lnkGithub = new()
    {
        AutoSize = true, Font = new Font("Microsoft YaHei", 9),
        Text = "GitHub 项目仓库",
        Anchor = AnchorStyles.None,
        TextAlign = ContentAlignment.MiddleCenter,
    };

    public MainForm(Engine engine, IWindowsSystem sys, StateStore store)
    {
        _engine = engine;
        _sys = sys;
        _store = store;
        Text = "v2rayN TUN DNS 修复 0.4.7";
        StartPosition = FormStartPosition.CenterScreen;
        // 0.4.3: TALLER ON PURPOSE — 780x740 since 0.4.4
        // (WindowLayout.FormWidth x FormHeight). The 0.4.2 window clipped the GitHub row
        // because the note's 2nd line spilled into it; the fix is
        // AutoSize bottom rows (see below), and the extra height is
        // margin, not the fix itself. Layout budget is computed in
        // WindowLayout from the same constants this form uses — see
        // V043Tests.WindowLayout_NoOverlap_GithubFullyVisible.
        Size = new Size(WindowLayout.FormWidth, WindowLayout.FormHeight);
        FormBorderStyle = FormBorderStyle.FixedSingle;
        MaximizeBox = false;
        Font = new Font("Microsoft YaHei", 10);
        DoubleBuffered = true;

        // ONE aligned column: every row of this table is Dock=Fill in
        // the same single column, same 12 px root Padding on all
        // sides, so the status box, log box, buttons, note and GitHub
        // row all share the same left and right edges — no control
        // wider or narrower than the others, no ragged edges.
        _root = new BufferedTable
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 6,
            Padding = new Padding(WindowLayout.RootPadding, WindowLayout.RootPadding, WindowLayout.RootPadding, WindowLayout.BottomPadding),
        };
        var root = _root;
        // 0.4.3: the bottom rows are AutoSize — note gets the height
        // of its own 2 wrapped lines, GitHub gets the height of its
        // own 1 line. NO fixed pixel height for either row any more
        // (that was the overlap: a 2-line note in a 1-line-high row).
        // The log row is the ONLY flexible row (Percent 100): it
        // takes whatever height is left, and it is the only row that
        // shrinks if space is ever needed. Rows are sequential in a
        // TableLayoutPanel, so no row can spill into the next — no
        // overlap BY CONSTRUCTION, not by adding a few pixels.
        // 0.4.6: the STATUS row is NOT AutoSize any more — that was
        // the bug that hid the third line in 0.4.5. The status box
        // is a plain Panel, and a Panel's PreferredSize does NOT
        // reflect a Dock=Fill child (docked controls are excluded
        // from the preferred-size calculation), so the AutoSize row
        // gave the panel a height too small for three 36 px rows
        // and the inner table clipped the third row below the
        // panel's bottom edge. The row is now Absolute
        // WindowLayout.StatusBoxHeight (148), the panel's Height is
        // set explicitly to StatusLayout.StatusBoxInnerHeight (142)
        // below, and EnsureStatusBoxFits() re-checks the real
        // heights at Load time. Height comes from content, in one
        // place, in numbers the form and the model share.
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, WindowLayout.StatusBoxHeight)); // status box (EXPLICIT height — see 0.4.6 note above)
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));    // log (the only flexible row)
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, WindowLayout.GapHeight));     // clean gap (was the pause link row — removed)
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, WindowLayout.ButtonsHeight));    // buttons (2x48 + margin)
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));        // note (2 lines, height from content)
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));        // github (pure text, 1 line, height from content)

        // Status panel: column widths from StatusLayout (the single
        // source of truth for the 100% alignment): name column = one
        // fixed width (widest of ALL THREE real names, no colon, +
        // 10 px), colon column = one fixed width (measured "：" +
        // 4 px), value column takes the rest. The rows are laid out
        // by StatusLayout.LayoutRows: every NameRight == every
        // ColonLeft, every ColonRight == every ValueLeft — the same
        // pixel for all three rows, by construction.
        var nameWidth = StatusLayout.NameColumnWidth(
            new[] { _lblTunName, _lblServiceName, _lblCheckName }
                .Select(l => TextRenderer.MeasureText(l.Text, l.Font).Width));
        var colonWidth = StatusLayout.ColonColumnWidth(
            TextRenderer.MeasureText("：", _lblTunColon.Font).Width);
        // 0.4.6: the inner table's height is EXPLICIT (3 x 36 px),
        // not left to Dock=Fill inside a panel whose height was
        // itself unreliable — see the root-row note above.
        _statusTable = new BufferedTable
        {
            Dock = DockStyle.Fill,
            ColumnCount = 3,
            RowCount = 3,
            Margin = Padding.Empty,
            Height = 3 * StatusLayout.RowHeight,
            MinimumSize = new Size(0, 3 * StatusLayout.RowHeight),
        };
        var status = _statusTable;
        status.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, nameWidth));
        status.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, colonWidth));
        status.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        for (var i = 0; i < 3; i++) status.RowStyles.Add(new RowStyle(SizeType.Absolute, StatusLayout.RowHeight));
        status.BackColor = SystemColors.ControlLight;
        status.Controls.Add(_lblTunName, 0, 0);
        status.Controls.Add(_lblTunColon, 1, 0);
        status.Controls.Add(_lblTunValue, 2, 0);
        status.Controls.Add(_lblServiceName, 0, 1);
        status.Controls.Add(_lblServiceColon, 1, 1);
        status.Controls.Add(_lblServiceValue, 2, 1);
        status.Controls.Add(_lblCheckName, 0, 2);
        status.Controls.Add(_lblCheckColon, 1, 2);
        status.Controls.Add(_lblCheckValue, 2, 2);
        // Status box: one bordered panel holding the three-line
        // table, 16 px padding inside (0.4.6: box a bit bigger than
        // the text), subtle system-colour
        // background so it reads as a panel like the log box below
        // it — not three plain lines floating on the window. No
        // gradients, no custom colours.
        // 0.4.6: the panel's Height is EXPLICIT — StatusLayout.
        // StatusBoxInnerHeight (142 = 3x36 rows + 16+16 padding +
        // 2 border), with the same number as its MinimumSize, so
        // no layout pass can shrink it below what its content
        // needs. AutoSize is deliberately OFF: a Panel's
        // PreferredSize is not content-driven for a Dock=Fill
        // child, and that is exactly what hid the third line in
        // 0.4.5. The root row above is Absolute 148 (= 142 panel
        // + 6 bottom margin), so the numbers agree in one place.
        _statusBox = new Panel
        {
            Dock = DockStyle.Fill,
            AutoSize = false,
            BorderStyle = BorderStyle.FixedSingle,
            Padding = new Padding(StatusLayout.StatusBoxPadding, StatusLayout.StatusBoxPadding, StatusLayout.StatusBoxPadding, StatusLayout.StatusBoxPadding),
            BackColor = SystemColors.ControlLight,
            Margin = new Padding(0, 0, 0, StatusLayout.StatusBoxMarginBottom),
            Height = StatusLayout.StatusBoxInnerHeight,
            MinimumSize = new Size(0, StatusLayout.StatusBoxInnerHeight),
        };
        var statusBox = _statusBox;
        statusBox.Controls.Add(status);
        root.Controls.Add(statusBox, 0, 0);

        root.Controls.Add(_logBox, 0, 1);

        // Row 2 is a clean 12 px gap — nothing is added to it.

        var grid = new BufferedTable
        {
            Dock = DockStyle.Fill,
            ColumnCount = 2,
            RowCount = 2,
            Margin = new Padding(0, 0, 0, 8),
        };
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        for (var i = 0; i < 2; i++) grid.RowStyles.Add(new RowStyle(SizeType.Absolute, 48));
        _btnInstall.Margin = new Padding(0, 0, 3, 3);
        _btnUninstall.Margin = new Padding(3, 0, 0, 3);
        _btnDetect.Margin = new Padding(0, 3, 3, 0);
        _btnRecheck.Margin = new Padding(3, 3, 0, 0);
        grid.Controls.Add(_btnInstall, 0, 0);
        grid.Controls.Add(_btnUninstall, 1, 0);
        grid.Controls.Add(_btnDetect, 0, 1);
        grid.Controls.Add(_btnRecheck, 1, 1);
        root.Controls.Add(grid, 0, 3);

        root.Controls.Add(_note, 0, 4);

        // GitHub row, 0.4.3: PURE TEXT ONLY. The LinkLabel itself
        // is the row's content, centred in its cell (Anchor=None +
        // AutoSize in an AutoSize row). No icon, no FlowLayoutPanel,
        // no 3-column centring table — nothing left that could
        // overlap the note above it.
        root.Controls.Add(_lnkGithub, 0, 5);

        Controls.Add(root);

        // Live terminal transcript: the Engine fires every real
        // output line as it happens; show it in the middle window,
        // marshalled to the UI thread (Engine runs on background
        // threads). No log file is read or written by this window.
        // 0.4.6: this IS the live stream (li: "不能实时同步是吗 只能
        // 终端跑完再显示过来是吗"). LiveLog fires synchronously the
        // moment a line is produced, and this handler appends it
        // immediately — nothing is collected and shown at the end.
        // Detection used to look batched anyway, because
        // OnDiagnoseAsync printed all samples only AFTER the ~1 min
        // diagnosis returned; it now streams each sample through
        // onSample below. Install/uninstall are fast (seconds), so
        // their lines appear almost all at once — that is speed,
        // not batching, and no artificial delay is added to fake
        // streaming.
        _engine.LiveLog += LogLineFromAnyThread;

        _btnInstall.Click += async (_, _) => await OnInstallAsync();
        _btnUninstall.Click += async (_, _) => await OnUninstallAsync();
        _btnDetect.Click += async (_, _) => await OnDiagnoseAsync(GuiPresenter.DiagnoseMode.BeforeInstall);
        _btnRecheck.Click += async (_, _) => await OnDiagnoseAsync(GuiPresenter.DiagnoseMode.AfterInstall);
        _lnkGithub.LinkClicked += (_, _) => OpenRepoLink();
        _timer.Tick += async (_, _) =>
        {
            // Slow timer, window open only, never while an operation runs,
            // never overlapping a previous refresh. LIGHT refresh only
            // (scan + NRPT list, no DNS timings) — a timing sample can
            // take ~11 s when the stall reproduces, so full timings on a
            // 5 s tick would keep the window permanently busy. A refresh
            // that changes nothing updates NOTHING and logs NOTHING.
            if (Visible && !_busy && !_refreshing) await RefreshAsync();
        };
        // 0.4.6: re-check the real status-box height once the form
        // is laid out (and again when first shown, after DPI scaling)
        // — the guard grows the box/row if they ever fall short, so
        // the third line ("v2rayN TUN 检测结果：还没测过") is visible
        // on open, before any test.
        Shown += (_, _) => EnsureStatusBoxFits();
        Load += async (_, _) =>
        {
            EnsureStatusBoxFits();
            if (!_sys.IsWindows)
            {
                AppendLogLine("这个程序只能在 Windows 10/11 上用。");
                SetButtonsEnabled(false);
                return;
            }
            if (!_sys.IsAdmin)
            {
                AppendLogLine("需要管理员权限：请右键点程序，选“以管理员身份运行”。");
                SetButtonsEnabled(false);
                return;
            }
            // The transcript shows ONE placeholder line until the
            // first real output (li 2026-12-10: an empty box with a
            // blinking cursor looks broken). It is display-only, not
            // in the LogBuffer, and the first AppendLogLine clears
            // it. No seeding from the service log file, no history.
            // The log box never takes focus: focus goes to a button,
            // so there is no caret and no blue focus border (the
            // blue line in li's 0.4.1 screenshot was the focused
            // Fixed3D log box; it is now FixedSingle + TabStop=false).
            _logBox.Text = LogPlaceholder;
            _logPlaceholderShown = true;
            _btnDetect.Focus();
            _ifaceSubscription = _sys.SubscribeInterfaceChange(() =>
            {
                // Network changed (TUN up/down, Wi-Fi switch): light
                // refresh on the UI thread, never while an operation runs.
                if (IsHandleCreated && !_busy && !_refreshing)
                    BeginInvoke((Action)(async () => await RefreshAsync()));
            });
            _timer.Start();
            await RefreshAsync();
        };
        FormClosing += (_, _) =>
        {
            _timer.Stop();
            _ifaceSubscription?.Dispose();
        };
    }

    // 0.4.3: NO GitHub icon any more — the icon-drawing method is
    // deleted entirely. li: the hand-drawn mark kept reading as a
    // black blob; the bottom row is pure text ("GitHub 项目仓库") only.
    private void OpenRepoLink()
    {
        // Default browser, fire-and-forget: a failing browser must never
        // freeze the window. On failure the URL goes to the log instead.
        try
        {
            Process.Start(new ProcessStartInfo(RepoUrl) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            AppendLogLine($"打不开浏览器（{ex.Message}），仓库地址是：{RepoUrl}");
        }
    }

    /// <summary>0.4.6 runtime guard — li is right, and this is the
    /// part the 0.4.5 build was missing: the box height must be
    /// re-checked against the REAL laid-out heights, not just
    /// asserted in the model. Called at Load time and again when the
    /// window is first shown (after DPI scaling and the final
    /// layout pass). If the panel ever ends up shorter than its
    /// content needs — three 36 px rows + 16 px padding top and
    /// bottom + its border — it grows the panel AND the root row
    /// by the shortfall, so the third row can never be clipped
    /// below the panel's bottom edge again. If the heights are
    /// already right (the normal case after the constructor fix),
    /// this does nothing at all.</summary>
    internal void EnsureStatusBoxFits()
    {
        var needed = 3 * StatusLayout.RowHeight;
        var available = _statusBox.ClientSize.Height
            - _statusBox.Padding.Top - _statusBox.Padding.Bottom;
        if (available < needed)
        {
            var shortfall = needed - available;
            _statusBox.Height += shortfall;
            _statusBox.MinimumSize = new Size(0, _statusBox.Height);
            _root.RowStyles[0] = new RowStyle(
                SizeType.Absolute, _root.RowStyles[0].Height + shortfall);
            _root.PerformLayout();
        }
        // The inner table itself must also be its full 3-row height:
        // a Dock=Fill table inside a too-short panel gets squeezed
        // and clips its last row, which is what 0.4.5 showed.
        if (_statusTable.Height < needed)
        {
            _statusTable.Height = needed;
            _statusTable.MinimumSize = new Size(0, needed);
        }
    }

    /// <summary>0.4.6: append a line from ANY thread — the LiveLog
    /// handler and the diagnosis onSample callback both run on
    /// background threads, and AppendLogLine must only ever run on
    /// the UI thread. Marshals with BeginInvoke when needed; appends
    /// immediately, never buffered until an operation completes.</summary>
    private void LogLineFromAnyThread(string line)
    {
        if (InvokeRequired) BeginInvoke(() => AppendLogLine(line));
        else AppendLogLine(line);
    }

    private void SetButtonsEnabled(bool enabled)
    {
        foreach (var b in new Control[] { _btnInstall, _btnUninstall, _btnDetect, _btnRecheck })
            b.Enabled = enabled;
    }

    private void SetBusy(bool busy)
    {
        // Buttons are disabled ONLY while a real operation runs — never
        // during a light refresh (0.3.0 did that on every 5 s tick).
        _busy = busy;
        SetButtonsEnabled(!busy);
    }

    private static void SetTextIfChanged(Label label, string text)
    {
        if (label.Text != text) label.Text = text;
    }

    /// <summary>Append ONE line to the scrolling log. Normal case: the
    /// line is appended at the end and the box scrolls to it — existing
    /// text is never touched. Only when the 500-line cap is crossed does
    /// the box rebuild once from the buffer (bulk trim from the top).</summary>
    private void AppendLogLine(string line)
    {
        if (_logPlaceholderShown)
        {
            _logBox.Text = "";
            _logPlaceholderShown = false;
        }
        var dropped = _logBuffer.Append(line);
        if (dropped.Count > 0)
        {
            _logBox.Text = string.Join(Environment.NewLine, _logBuffer.Lines);
        }
        else
        {
            _logBox.AppendText(line + Environment.NewLine);
        }
        _logBox.SelectionStart = _logBox.TextLength;
        _logBox.ScrollToCaret();
    }

    private async Task RefreshAsync()
    {
        if (_refreshing) return;
        _refreshing = true;
        try
        {
            var (snap, serviceStatus) = await Task.Run(async () =>
                (await _engine.DetectAsync(null, default, includeTimings: false), _sys.ServiceStatus()));
            _serviceInstalled = serviceStatus is "Running" or "Stopped";
            // 0.4.7: 补丁状态 = 规则在不在 (snap.OwnRule), NOT the
            // service state. The service stays installed/running
            // while TUN is off, so a service-based value lied.
            var lines = GuiPresenter.Lines(snap);
            if (!_statusInitialised)
            {
                // First refresh: show the true state silently — logging
                // "检查中… → 开启" would be noise about the window
                // itself, not about TUN or the service.
                SetTextIfChanged(_lblTunValue, lines.TunValue);
                SetTextIfChanged(_lblServiceValue, lines.ServiceValue);
                _shownTunValue = lines.TunValue;
                _shownServiceValue = lines.ServiceValue;
                _statusInitialised = true;
            }
            else
            {
                if (lines.TunValue != _shownTunValue)
                {
                    AppendLogLine($"TUN：{_shownTunValue} → {lines.TunValue}。");
                    SetTextIfChanged(_lblTunValue, lines.TunValue);
                    _shownTunValue = lines.TunValue;
                }
                // The flip line comes from GuiPresenter (exact
                // TUN-off/on lines, proper punctuation — 0.4.6's
                // "关闭服务已停" garble is fixed there). It is
                // suppressed once after an explicit Install/Uninstall
                // (that operation already logged its own outcome);
                // background flips (service auto-apply/remove on TUN
                // toggle) still log. The label is ALWAYS set from
                // this live re-read, never from what the button
                // hoped would happen.
                var suppress = _suppressPatchFlipLog;
                _suppressPatchFlipLog = false;
                if (lines.ServiceValue != _shownServiceValue)
                {
                    var flip = GuiPresenter.PatchFlipLogLine(_shownServiceValue, lines.ServiceValue, lines.TunValue, serviceStatus);
                    if (flip is not null && !suppress)
                        AppendLogLine(flip);
                    SetTextIfChanged(_lblServiceValue, lines.ServiceValue);
                    _shownServiceValue = lines.ServiceValue;
                }
            }
            // 0.4.7: no separate "规则已生效。/规则已不在。" line
            // any more — ServiceValue IS rule presence now, so that
            // block duplicated the flip line above. The flag stays:
            // OnInstallAsync's early exit reads it.
            _ownRulePresent = snap.OwnRule is not null;
        }
        catch (Exception ex)
        {
            AppendLogLine("检查失败：" + ex.Message);
        }
        finally
        {
            _refreshing = false;
        }
    }

    /// <summary>Buttons 3 and 4 share this measurement: a light detect
    /// for TUN state + core, then the full Smart diagnosis
    /// (antigravity.google. first, threshold 3,000 ms). The verdict text
    /// differs by mode — see GuiPresenter.Verdict. Detection only: this
    /// never writes a rule. Install is the only button that writes one
    /// (plus the service reconcile, as before).</summary>
    private async Task OnDiagnoseAsync(GuiPresenter.DiagnoseMode mode)
    {
        SetBusy(true);
        try
        {
            AppendLogLine(mode == GuiPresenter.DiagnoseMode.BeforeInstall
                ? "正在检测 TUN 有没有问题，可能要一分钟，请稍等…"
                : "正在检测 TUN 是否修复好，可能要一分钟，请稍等…");
            var settings = new Settings();
            // 0.4.6 LIVE: each sample is appended the moment it
            // finishes, through onSample — an A_AAAA sample can take
            // ~11 s, so the lines appear one by one over the ~1 min
            // diagnosis instead of all at once at the end (that was
            // the old code: a foreach over result.Samples AFTER the
            // await returned). The P50/P95 + verdict + summary lines
            // below still come at the end — they need all samples.
            var result = await Task.Run(async () =>
            {
                var snap = await _engine.DetectAsync(null, default, includeTimings: false);
                return await SystemDiagnosis.DiagnoseAsync(settings, snap.Core,
                    snap.TunAdapters.Any(a => a.IsUp),
                    onSample: s => LogLineFromAnyThread(s.Success
                        ? $"{s.Domain} {s.QueryKind}: {s.Milliseconds} ms"
                        : $"{s.Domain} {s.QueryKind}: 失败（{s.Milliseconds} ms）"));
            });
            // The numbers the 异常/正常 judgement is based on, so li
            // can see WHY it was judged that way: A_AAAA P50/P95 and
            // how many A_AAAA samples failed. Same threshold as the
            // verdict (3,000 ms).
            var aaaaa = result.Samples.Where(s => s.QueryKind == "A_AAAA").ToList();
            if (aaaaa.Count > 0)
            {
                var stats = DnsStats.Compute(result.Samples, "A_AAAA", settings.SlowThresholdMs);
                var failed = aaaaa.Count(s => !s.Success);
                AppendLogLine($"A_AAAA：{aaaaa.Count} 次，P50 {stats.P50Ms} ms，P95 {stats.P95Ms} ms，失败 {failed} 次");
            }
            var verdict = GuiPresenter.Verdict(result, mode);
            AppendLogLine(verdict.LogLine);
            // One plain-Chinese summary, built from the real measured
            // time only: "检测结果：A_AAAA 耗时 11,095 ms". 0.4.5
            // (li): the third status line shows ONLY the state
            // ("异常" / "正常"), the number lives here in the log.
            // When nothing was measured (TUN off / inconclusive) there
            // is no time to show, so no summary line — the LogLine
            // above already says so.
            if (verdict.LogSummary is { } summary)
                AppendLogLine($"检测结果：{summary}");
            // Third status line shows ONLY the state in the value
            // column of the same table — exactly what li asked for:
            // "v2rayN TUN 检测结果：异常" / "正常" / "还没测过".
            SetTextIfChanged(_lblCheckValue, verdict.StatusValue);
        }
        catch (Exception ex)
        {
            AppendLogLine("检测失败：" + ex.Message);
        }
        finally
        {
            SetBusy(false);
        }
    }

    private async Task OnInstallAsync()
    {
        // Service installed and our rule already there: nothing to write.
        // Running FixAsync here would only race the service's own
        // reconcile (both could Add). Skip it and say so.
        if (_serviceInstalled && _ownRulePresent)
        {
            AppendLogLine("已经装好了，规则也在，不用再装。");
            return;
        }
        SetBusy(true);
        try
        {
            AppendLogLine("正在安装补丁…");
            if (!_serviceInstalled)
            {
                // 0.4.6: pass Engine.EmitLog so every install step
                // streams live through the SAME LiveLog event as
                // detection (find exe → find v2rayN → copy → register
                // + start service). The returned summary is appended
                // last, as before — it is the final line, not the
                // only one.
                var (ok, msg) = await Task.Run(() => GuiServiceControl.Install(_sys, _store, log: _engine.EmitLog));
                AppendLogLine(msg);
                if (!ok) return;
                // 0.4.7: NO optimistic flag. _serviceInstalled is
                // set only by RefreshAsync from the live service
                // status (finally below) — never because Install
                // returned ok.
            }
            else if (_sys.ServiceStatus() == "Stopped")
            {
                // Installed but stopped: start it (0.3.0's 恢复服务
                // button, folded into Install — there is no fifth button).
                var (_, msg) = await Task.Run(() => GuiServiceControl.StartService(_sys, log: _engine.EmitLog));
                AppendLogLine(msg);
            }
            // 0.4.7: ApplyDirectAsync — NO diagnosis, NO probe. li's
            // 0.4.6 log: Install called FixAsync (force:false), which
            // re-ran the full Smart diagnosis AFTER the service was
            // already registered and started — antigravity A_AAAA
            // 11,036 / 11,037 ms, Diagnosis lines, ~1 minute — and
            // only then "Applied NRPT rule". Install is an explicit
            // "just install it" action (li already ran button 3, or
            // chose Install outright); the diagnosis is redundant
            // here and makes installation feel broken-slow. The rule
            // is written directly (scan + conflict checks + create +
            // verify still run), and button 4 afterwards is the real
            // functional check (A_AAAA 2 ms when fixed). CLI `fix`
            // still Smart-diagnoses first, unchanged.
            var (applied, fixMsg) = await Task.Run(() => _engine.ApplyDirectAsync(null));
            if (!applied)
            {
                AppendLogLine("这次没写规则：" + fixMsg);
            }
            else
            {
                // 0.4.7 (li: "安装卸载实际状态都要有检测，不要瞎显
                // 示"): do NOT claim success because ApplyDirect
                // returned. Re-read the REAL state — service actually
                // Running AND our rule actually present in a fresh
                // listing — and only then print "已修复". If either
                // is false, log the real failure instead of a false
                // success; the status line itself is set by the
                // finally RefreshAsync from the same live re-read.
                var (snap2, svc2) = await Task.Run(async () =>
                    (await _engine.DetectAsync(null, default, includeTimings: false), _sys.ServiceStatus()));
                if (snap2.OwnRule is null)
                    AppendLogLine("注意：安装说写上了，但复查没找到规则——请再点一次「安装 TUN 补丁」，还不行就把日志发我。");
                else if (svc2 != "Running")
                    AppendLogLine("注意：规则已写上并已验证，但服务没在跑——TUN 开关时规则不会自动同步。请再点一次「安装 TUN 补丁」启动服务。");
                else
                    AppendLogLine("已修复：" + fixMsg);
            }
            // The flip the install just caused is already reported
            // above; the finally RefreshAsync must not log it again.
            _suppressPatchFlipLog = true;
        }
        catch (Exception ex)
        {
            AppendLogLine("操作失败：" + ex.Message);
        }
        finally
        {
            SetBusy(false);
            await RefreshAsync();
        }
    }

    private async Task OnUninstallAsync()
    {
        var confirm = MessageBox.Show(
            "会停掉服务、删掉本程序的规则、删掉服务和安装文件夹。\n\n确定要卸载吗？",
            "卸载 TUN 补丁", MessageBoxButtons.YesNo,
            MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2);
        if (confirm != DialogResult.Yes)
        {
            AppendLogLine("已取消，什么都没改。");
            return;
        }
        SetBusy(true);
        try
        {
            AppendLogLine("正在卸载…");
            // 0.4.6: pass Engine.EmitLog so every uninstall step
            // streams live through the SAME LiveLog event as
            // detection (stop service → delete own NRPT rule by GUID
            // → delete service → delete install folder). The returned
            // summary is appended last, as before.
            var (_, msg) = await Task.Run(() => GuiServiceControl.UninstallAsync(_sys, _engine, _store, log: _engine.EmitLog));
            AppendLogLine(msg);
            // 0.4.7: the uninstall's own summary already reported
            // the outcome; the finally RefreshAsync must not log
            // the same flip again.
            _suppressPatchFlipLog = true;
        }
        catch (Exception ex)
        {
            AppendLogLine("卸载失败：" + ex.Message);
        }
        finally
        {
            SetBusy(false);
            await RefreshAsync();
        }
    }

    /// <summary>Double-buffered layout panel: plain TableLayoutPanel
    /// with painting flicker removed. No custom drawing, no styling.</summary>
    private sealed class BufferedTable : TableLayoutPanel
    {
        public BufferedTable() { DoubleBuffered = true; }
    }

    /// <summary>Double-buffered log box. TextBox.DoubleBuffered is
    /// protected, so it takes a subclass to turn it on.</summary>
    private sealed class LogTextBox : TextBox
    {
        public LogTextBox() { DoubleBuffered = true; }
    }
}
