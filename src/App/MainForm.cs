using System.Diagnostics;
using System.Globalization;
using System.Text;

namespace RegionSwitcher;

internal static class AppIcon
{
    private static Icon? icon;
    /// <summary>The icon built into the exe (app.ico).</summary>
    internal static Icon Get()
    {
        if (icon != null) return icon;
        try { icon = Icon.ExtractAssociatedIcon(Environment.ProcessPath ?? Application.ExecutablePath); } catch { }
        return icon ??= SystemIcons.Application;
    }
}

internal sealed class MainForm : Form
{
    internal const string AppName = "ClaudeGo";

    // Kept for the dialogs that came with the region switcher.
    internal static readonly Color Ink = Theme.Ink;
    internal static readonly Color Muted = Theme.Muted;
    internal static readonly Color Green = Theme.Good;
    internal static readonly Color ErrorRed = Theme.Bad;

    internal enum Page { Claude, Region }

    private readonly LocaleService service = new();
    private readonly NotifyIcon tray;
    private readonly Dictionary<Page, NavItem> nav = [];
    private readonly Dictionary<Page, Control> pages = [];
    private readonly Panel content = new() { Dock = DockStyle.Fill, BackColor = Theme.Background, Padding = new Padding(28, 18, 28, 16) };
    private readonly ToolTip tips = new() { InitialDelay = 300, AutoPopDelay = 20000 };

    // Sidebar footer
    private readonly Label sideRegion = Theme.Text("当前地区：读取中…", 9.5f, color: Theme.Muted);
    private readonly Label sideClock = Theme.Text("", 9.5f, color: Theme.Faint);

    // Claude page: launch
    private readonly Label launchGlyph = new() { AutoSize = false, Size = new Size(56, 56), TextAlign = ContentAlignment.MiddleCenter, Font = Theme.IconFont(22), Text = "\uE768", ForeColor = Theme.Accent, BackColor = Theme.AccentSoft, Margin = new Padding(0, 0, 18, 0) };
    private readonly Label launchTitle = Theme.Text("就绪", 15, FontStyle.Bold);
    private readonly Label launchDetail = Theme.Text("", 10, color: Theme.Muted);
    private readonly PillButton launch = new("启动 Claude", PillButton.Kind.Primary) { Glyph = "\uE768", Size = new Size(190, 50) };
    private readonly PillButton checkProxy = new("只检查代理") { Size = new Size(190, 38) };
    private readonly Label workDir = Theme.Text("—", 10);
    private bool launchIdle = true;

    // Claude page: network
    private readonly PillButton runNet = new("开始检测", PillButton.Kind.Primary, Theme.Ink) { Glyph = "\uE72C", Size = new Size(132, 38) };
    private readonly StatusTag netOverall = new() { Size = new Size(124, 26), AlignLeft = true };
    private readonly Label netWhere = Theme.Text("", 10, color: Theme.Muted);
    private readonly Card suggestion = new() { Visible = false, Fill = Theme.Fill, BorderColor = Theme.Fill, Padding = new Padding(16, 6, 8, 6), Radius = 10 };
    private readonly Label suggestionText = Theme.Text("", 10, color: Theme.Warn);
    private readonly PillButton suggestionApply = new("", PillButton.Kind.Primary, Theme.Warn) { Size = new Size(190, 34) };
    private readonly Dictionary<string, (Control Row, StatusTag Tag, Label Value)> netRows = [];
    private CancellationTokenSource? netCancel;
    private NetCheck.Summary? lastNet;

    // Region page
    private readonly Card currentCard = new() { Dock = DockStyle.Fill, Padding = new Padding(24, 12, 24, 10), Margin = new Padding(0, 0, 0, 10), Radius = 14 };
    private readonly Label currentName = Theme.Text("读取中…", 22, FontStyle.Bold);
    private readonly Label currentSub = Theme.Text("", 10, color: Theme.Muted);
    private readonly Label currentClock = Theme.Text("", 30);
    private readonly Label currentZone = Theme.Text("", 9.5f, color: Theme.Muted);
    private readonly Dictionary<string, Label> currentValues = [];
    private readonly Label currentPending = Theme.Text("", 9.5f, FontStyle.Bold, Theme.Warn);
    private Preset? currentPreset;
    private readonly Label outcome = Theme.Text("", 10, color: Theme.Muted);
    private readonly ToggleSwitch full = new();
    private readonly ToggleSwitch chrome = new();
    private readonly Label fullDetail = Theme.Text("", 9, color: Theme.Muted);
    private readonly PillButton refresh = new("刷新") { Glyph = "\uE72C", Size = new Size(96, 36) };
    private readonly PillButton details = new("详细信息") { Glyph = "\uE946", Size = new Size(120, 36) };
    private readonly Dictionary<Preset, Card> presetTiles = [];
    private readonly Dictionary<Preset, Label> presetMarks = [];
    private readonly Dictionary<Preset, Label> clocks = [];
    private readonly PillButton languagePack = new("语言包") { Glyph = "\uF2B7", Size = new Size(108, 36) };
    private readonly Dictionary<Preset, ToolStripMenuItem> presetMenus = [];
    private readonly ToolStripMenuItem environmentMenu, launchMenu;
    private readonly System.Windows.Forms.Timer clockTimer = new() { Interval = 1000 };
    private readonly System.Windows.Forms.Timer statusTimer = new() { Interval = 30000 };
    private SystemSnapshot? snapshot;
    private bool busy, reading, launching, exitRequested, roomAdded;

    private const string FullOff = "同时更改非 Unicode 程序语言，需重启生效。";
    private const string FullOn = "将更改非 Unicode 程序语言，旧程序可能乱码。";


    internal MainForm(bool startHidden, Page startPage = Page.Claude, bool runNetwork = false)
    {
        SuspendLayout();
        Text = AppName;
        Font = Theme.UiFont(10);
        BackColor = Theme.Background;
        ForeColor = Theme.Ink;
        ClientSize = new Size(1040, 616);
        MinimumSize = new Size(1000, 656);
        StartPosition = FormStartPosition.CenterScreen;
        Icon = AppIcon.Get();

        Controls.Add(content);
        Controls.Add(BuildSidebar());
        AddPage(Page.Claude, BuildClaudePage());
        AddPage(Page.Region, BuildRegionPage());

        var menu = new ContextMenuStrip();
        MenuRenderer.Apply(menu);
        menu.Items.Add("打开 " + AppName, null, (_, _) => ShowWindow());
        launchMenu = new ToolStripMenuItem("启动 Claude", null, async (_, _) => await LaunchAsync()) { Font = Theme.UiFont(10, FontStyle.Bold) };
        menu.Items.Add(launchMenu);
        menu.Items.Add("网络检测", null, (_, _) => { ShowWindow(); Show(Page.Claude); _ = RunNetworkAsync(); });
        menu.Items.Add(new ToolStripSeparator());
        foreach (var profile in Presets.Profiles)
        {
            var preset = profile.Preset;
            var item = new ToolStripMenuItem("切换到" + profile.Label, null, async (_, _) => await ApplyPresetAsync(preset));
            presetMenus[preset] = item; menu.Items.Add(item);
        }
        menu.Items.Add(new ToolStripSeparator());
        environmentMenu = new ToolStripMenuItem("语言包…", null, (_, _) => { ShowWindow(); OpenEnvironment(); });
        menu.Items.Add(environmentMenu);
        menu.Items.Add("退出", null, (_, _) => { if (!busy && !launching) { exitRequested = true; Close(); } });
        tray = new NotifyIcon { Icon = Icon, Text = AppName, Visible = true, ContextMenuStrip = menu };
        tray.MouseClick += (_, e) => { if (e.Button == MouseButtons.Left) ShowWindow(); };
        tray.BalloonTipClicked += (_, _) => ShowWindow();

        clockTimer.Tick += (_, _) => UpdateClocks();
        statusTimer.Tick += async (_, _) => { if (Visible && !busy) await RefreshStateAsync(false); };
        HandleCreated += (_, _) => { Theme.StyleTitleBar(this, Theme.Background); Theme.HideCaptionText(this); };
        Shown += async (_, _) =>
        {
            if (startHidden) Hide();
            UpdateClocks(); clockTimer.Start(); statusTimer.Start();
            RenderSettings();
            if (runNetwork) _ = RunNetworkAsync();
            await RefreshStateAsync();
        };
        // Hidden pages lay out at size 0, and table cells would shrink fixed-size controls for good.
        foreach (var b in new Control[] { launch, checkProxy, runNet, refresh, details, suggestionApply }) b.MinimumSize = b.Size;
        Show(startPage);
        // Scale the completed control tree once, after all logical sizes are set.
        AutoScaleDimensions = new SizeF(96F, 96F);
        AutoScaleMode = AutoScaleMode.Dpi;
        ResumeLayout(false);
        PerformLayout();
    }

    // ------------------------------------------------------------------ layout

    private Control BuildSidebar()
    {
        var side = new Panel { Dock = DockStyle.Left, Width = 206, BackColor = Theme.Sidebar, Padding = new Padding(16, 2, 16, 18) };
        side.Paint += (_, e) => { using var pen = new Pen(Theme.Border); e.Graphics.DrawLine(pen, side.Width - 1, 0, side.Width - 1, side.Height); };
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 6, Margin = Padding.Empty, BackColor = Theme.Sidebar };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 48));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 18));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 62));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        // Logo and name on one line, both centred on the same middle.
        var brand = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, Margin = Padding.Empty, BackColor = Theme.Sidebar };
        brand.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 46));
        brand.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        brand.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        var logo = new PictureBox { Image = AppIcon.Get().ToBitmap(), SizeMode = PictureBoxSizeMode.Zoom, Size = new Size(34, 34), MinimumSize = new Size(34, 34), Margin = Padding.Empty, Anchor = AnchorStyles.Left };
        brand.Controls.Add(logo, 0, 0);
        var name = Theme.Text(AppName, 15, FontStyle.Bold); name.Anchor = AnchorStyles.Left; name.Margin = Padding.Empty;
        brand.Controls.Add(name, 1, 0);
        layout.Controls.Add(brand, 0, 0);


        var items = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true, Dock = DockStyle.Fill, Margin = Padding.Empty, BackColor = Theme.Sidebar };
        foreach (var (page, glyph, text) in new[] { (Page.Claude, "\uE756", "启动 Claude"), (Page.Region, "\uE909", "切换地区") })
        {
            var item = new NavItem(glyph, text) { Width = 174 };
            item.Click += (_, _) => Show(page);
            nav[page] = item; items.Controls.Add(item);
        }
        layout.Controls.Add(items, 0, 2);

        var regionCard = new Card { Dock = DockStyle.Fill, Padding = new Padding(14, 9, 12, 8), Margin = new Padding(0, 0, 0, 6), BackColor = Theme.Sidebar };
        var regionLayout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2, Margin = Padding.Empty };
        regionLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        regionLayout.Controls.Add(sideRegion, 0, 0); regionLayout.Controls.Add(sideClock, 0, 1);
        sideRegion.Margin = new Padding(0, 0, 0, 2);
        regionCard.Controls.Add(regionLayout);
        layout.Controls.Add(regionCard, 0, 4);

        side.Controls.Add(layout);
        side.Paint += (_, e) => { using var pen = new Pen(Theme.Border); e.Graphics.DrawLine(pen, side.Width - 1, 0, side.Width - 1, side.Height); };
        return side;
    }

    private void AddPage(Page page, Control control)
    {
        control.Dock = DockStyle.Fill; control.Visible = false;
        pages[page] = control; content.Controls.Add(control);
    }

    internal void Show(Page page)
    {
        foreach (var (p, control) in pages) control.Visible = p == page;
        foreach (var (p, item) in nav) item.Selected = p == page;
        if (page == Page.Claude) RenderSettings();
    }

    private static TableLayoutPanel Column(params (SizeType Type, float Size)[] rows)
    {
        var t = new TableLayoutPanel { ColumnCount = 1, RowCount = rows.Length, Margin = Padding.Empty, Dock = DockStyle.Fill };
        t.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        foreach (var (type, size) in rows) t.RowStyles.Add(new RowStyle(type, size));
        return t;
    }

    private static Control Header(string title, string subtitle, Control? right = null)
    {
        var t = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 2, Margin = Padding.Empty };
        t.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        t.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        t.Controls.Add(Theme.Text(title, 20, FontStyle.Bold), 0, 0);
        if (subtitle.Length > 0)
        {
            var sub = Theme.Text(subtitle, 10, color: Theme.Muted);
            sub.Margin = new Padding(1, 4, 0, 0);
            t.Controls.Add(sub, 0, 1);
        }
        if (right != null) { right.Anchor = AnchorStyles.Right; t.Controls.Add(right, 1, 0); t.SetRowSpan(right, 2); }
        return t;
    }

    private static LinkLabel Link(string text)
    {
        var link = new LinkLabel { Text = text, AutoSize = true, Font = Theme.UiFont(10), LinkColor = Theme.Muted, ActiveLinkColor = Theme.Ink, LinkBehavior = LinkBehavior.AlwaysUnderline, Anchor = AnchorStyles.Left, Margin = new Padding(14, 0, 0, 0) };
        return link;
    }

    private Control BuildClaudePage()
    {
        var page = Column((SizeType.Absolute, 0), (SizeType.Absolute, 122), (SizeType.Absolute, 52), (SizeType.Percent, 100), (SizeType.Absolute, 30));

        // Launch: state on the left, the main action on the right.
        var hero = new Card { Dock = DockStyle.Fill, Margin = new Padding(0, 0, 0, 10), Padding = new Padding(22, 14, 22, 14) };
        var heroLayout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 3, RowCount = 2, Margin = Padding.Empty };
        heroLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 74));
        heroLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        heroLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 214));
        heroLayout.RowStyles.Add(new RowStyle(SizeType.Percent, 50));
        heroLayout.RowStyles.Add(new RowStyle(SizeType.Percent, 50));
        MakeRound(launchGlyph);
        launchGlyph.Anchor = AnchorStyles.Left;
        heroLayout.Controls.Add(launchGlyph, 0, 0); heroLayout.SetRowSpan(launchGlyph, 2);
        launchTitle.Anchor = AnchorStyles.Left | AnchorStyles.Bottom; launchTitle.Margin = new Padding(0, 0, 0, 4);
        heroLayout.Controls.Add(launchTitle, 1, 0);
        launchDetail.AutoSize = false; launchDetail.Dock = DockStyle.Fill; launchDetail.TextAlign = ContentAlignment.TopLeft; launchDetail.Margin = new Padding(0, 2, 16, 0);
        heroLayout.Controls.Add(launchDetail, 1, 1);
        launch.Anchor = AnchorStyles.Right | AnchorStyles.Bottom; launch.Margin = new Padding(0, 0, 0, 6);
        checkProxy.Anchor = AnchorStyles.Right | AnchorStyles.Top; checkProxy.Margin = new Padding(0, 4, 0, 0);
        heroLayout.Controls.Add(launch, 2, 0); heroLayout.Controls.Add(checkProxy, 2, 1);
        hero.Controls.Add(heroLayout);
        page.Controls.Add(hero, 0, 1);

        // Work folder: the one launch setting worth showing. Everything else is found automatically.
        var folder = new Card { Dock = DockStyle.Fill, Margin = new Padding(0, 0, 0, 12), Padding = new Padding(22, 0, 22, 0), Radius = 12 };
        var fl = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 5, RowCount = 1, Margin = Padding.Empty };
        fl.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        fl.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        fl.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        fl.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        fl.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        fl.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        var folderIcon = new Label { Text = "\uE8B7", Font = Theme.IconFont(13), ForeColor = Theme.Muted, AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(0, 0, 10, 0) };
        var folderName = Theme.Text("工作目录", 10, color: Theme.Muted); folderName.Anchor = AnchorStyles.Left; folderName.Margin = new Padding(0, 0, 16, 0);
        workDir.AutoSize = false; workDir.Dock = DockStyle.Fill; workDir.AutoEllipsis = true; workDir.TextAlign = ContentAlignment.MiddleLeft;
        var change = Link("更改");
        var advanced = Link("高级设置");
        fl.Controls.Add(folderIcon, 0, 0); fl.Controls.Add(folderName, 1, 0); fl.Controls.Add(workDir, 2, 0);
        fl.Controls.Add(change, 3, 0); fl.Controls.Add(advanced, 4, 0);
        folder.Controls.Add(fl);
        tips.SetToolTip(advanced, "Claude 程序、终端与 v2rayN 的位置。留空时自动查找。");
        page.Controls.Add(folder, 0, 2);

        page.Controls.Add(BuildNetworkCard(), 0, 3);

        var foot = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, Margin = new Padding(0, 4, 0, 0) };
        foot.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100)); foot.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        var fingerprint = Link("浏览器指纹在线检测");
        fingerprint.Margin = new Padding(2, 0, 0, 0);
        fingerprint.LinkClicked += (_, _) => OpenUrl("https://ip.net.coffee/claude/");
        foot.Controls.Add(fingerprint, 0, 0);
        var shortcut = Link("创建桌面快捷方式");
        shortcut.Anchor = AnchorStyles.Right;
        foot.Controls.Add(shortcut, 1, 0);
        page.Controls.Add(foot, 0, 4);

        launch.Click += async (_, _) => await LaunchAsync();
        checkProxy.Click += async (_, _) => await CheckProxyAsync();
        change.LinkClicked += (_, _) => ChangeWorkDir();
        advanced.LinkClicked += async (_, _) => await OpenAdvancedAsync();
        shortcut.LinkClicked += (_, _) => CreateShortcut();
        return page;
    }

    private static readonly (string Title, string[] Keys)[] NetSections =
    [
        ("代理与出口", ["v2rayn", "ip", "type", "flag"]),
        ("Claude 服务", ["region", "reach", "status"]),
        ("环境一致性", ["zone", "lang"]),
        ("泄露检测", ["dns", "webrtc", "ipv6"]),
    ];

    private Control BuildNetworkCard()
    {
        var card = new Card { Dock = DockStyle.Fill, Margin = Padding.Empty, Padding = new Padding(22, 10, 22, 8) };
        var layout = Column((SizeType.Absolute, 46), (SizeType.AutoSize, 0), (SizeType.Percent, 100));

        var head = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 4, RowCount = 1, Margin = Padding.Empty };
        head.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        head.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        head.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        head.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        head.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        var title = Theme.Text("网络环境", 13, FontStyle.Bold); title.Anchor = AnchorStyles.Left;
        netOverall.Anchor = AnchorStyles.Left; netOverall.Margin = new Padding(12, 0, 14, 0); netOverall.MinimumSize = netOverall.Size;
        netWhere.AutoSize = false; netWhere.Dock = DockStyle.Fill; netWhere.AutoEllipsis = true; netWhere.TextAlign = ContentAlignment.MiddleLeft;
        runNet.Anchor = AnchorStyles.Right;
        head.Controls.Add(title, 0, 0); head.Controls.Add(netOverall, 1, 0); head.Controls.Add(netWhere, 2, 0); head.Controls.Add(runNet, 3, 0);
        layout.Controls.Add(head, 0, 0);

        var sl = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, Margin = Padding.Empty };
        sl.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100)); sl.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        sl.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        suggestionText.AutoSize = false; suggestionText.Dock = DockStyle.Fill; suggestionText.AutoEllipsis = true;
        sl.Controls.Add(suggestionText, 0, 0);
        suggestionApply.Anchor = AnchorStyles.Right;
        sl.Controls.Add(suggestionApply, 1, 0);
        suggestion.Controls.Add(sl);
        suggestion.Dock = DockStyle.Top; suggestion.Height = 48; suggestion.Margin = new Padding(0, 2, 0, 8);
        layout.Controls.Add(suggestion, 0, 1);

        // Four sections in two columns; each check is one line: name, result, status. Details are in tooltips.
        var titles = NetCheck.Rows.ToDictionary(r => r.Key, r => r.Title);
        const int rowHeight = 30, headHeight = 32;
        int top = Math.Max(NetSections[0].Keys.Length, NetSections[1].Keys.Length), bottom = Math.Max(NetSections[2].Keys.Length, NetSections[3].Keys.Length);
        var grid = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 3, Margin = new Padding(0, 2, 0, 0) };
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50)); grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        grid.RowStyles.Add(new RowStyle(SizeType.Absolute, headHeight + top * rowHeight + 14));
        grid.RowStyles.Add(new RowStyle(SizeType.Absolute, headHeight + bottom * rowHeight));
        grid.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        for (int n = 0; n < NetSections.Length; n++)
        {
            var (sectionTitle, keys) = NetSections[n];
            var section = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = keys.Length + 2, Margin = new Padding(n % 2 == 0 ? 0 : 20, 0, n % 2 == 0 ? 20 : 0, 0) };
            section.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            section.RowStyles.Add(new RowStyle(SizeType.Absolute, headHeight));
            var header = Theme.Text(sectionTitle, 10, FontStyle.Bold, Theme.Ink);
            header.Anchor = AnchorStyles.Left | AnchorStyles.Bottom; header.Margin = new Padding(0, 0, 0, 6);
            section.Controls.Add(header, 0, 0);
            for (int k = 0; k < keys.Length; k++)
            {
                section.RowStyles.Add(new RowStyle(SizeType.Absolute, rowHeight));
                section.Controls.Add(NetRow(keys[k], titles[keys[k]], k == 0), 0, k + 1);
            }
            section.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            grid.Controls.Add(section, n % 2, n / 2);
        }
        layout.Controls.Add(grid, 0, 2);

        card.Controls.Add(layout);

        runNet.Click += async (_, _) => await RunNetworkAsync();
        suggestionApply.Click += async (_, _) =>
        {
            if (lastNet?.Suggested is { } preset) { await ApplyPresetAsync(preset); await RunNetworkAsync(); }
        };
        return card;
    }

    /// <summary>One check: name, result and status on a single line with a hairline above it.</summary>
    private Control NetRow(string key, string name, bool first)
    {
        var row = new Panel { Dock = DockStyle.Fill, Margin = Padding.Empty, Padding = new Padding(0, 1, 0, 0) };
        var t = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 3, RowCount = 1, Margin = Padding.Empty };
        t.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 84));
        t.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        t.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 80));
        t.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        var label = Theme.Text(name, 9.5f, color: Theme.Muted); label.Anchor = AnchorStyles.Left;
        var value = new OneLineLabel { Text = "—", Font = Theme.UiFont(9.5f), ForeColor = Theme.Faint, BackColor = Color.Transparent }; value.AutoSize = false; value.Dock = DockStyle.Fill; value.AutoEllipsis = true; value.Margin = new Padding(0, 0, 8, 0);
        var tag = new StatusTag { Anchor = AnchorStyles.Right, Size = new Size(76, 24), MinimumSize = new Size(76, 24), Font = Theme.UiFont(8.5f, FontStyle.Bold) };
        tag.MinimumSize = tag.Size;
        t.Controls.Add(label, 0, 0); t.Controls.Add(value, 1, 0); t.Controls.Add(tag, 2, 0);
        row.Controls.Add(t);
        row.Paint += (_, e) =>
        {
            using var pen = new Pen(Theme.Line);
            e.Graphics.DrawLine(pen, 0, 0, row.Width, 0);
        };
        netRows[key] = (row, tag, value);
        return row;
    }

    private Control BuildRegionPage()
    {
        var page = Column((SizeType.Absolute, 54), (SizeType.Absolute, 168), (SizeType.Absolute, 28), (SizeType.Absolute, 214), (SizeType.Absolute, 92), (SizeType.Absolute, 26), (SizeType.Percent, 100));
        var headerButtons = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = Padding.Empty };
        details.Margin = Padding.Empty;
        headerButtons.Controls.Add(details);
        tips.SetToolTip(languagePack, "检查各地区所需的显示语言与键盘布局，并安装缺少的组件。");
        page.Controls.Add(Header("切换地区", "", headerButtons), 0, 0);

        // The region in effect now.
        var cl = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 3, RowCount = 1, Margin = Padding.Empty };
        cl.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 34));
        cl.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 30));
        cl.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 36));
        cl.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        var left = Column((SizeType.Absolute, 22), (SizeType.Absolute, 48), (SizeType.Percent, 100));
        left.Controls.Add(Theme.Text("当前地区", 9.5f, color: Theme.Muted), 0, 0);
        left.Controls.Add(currentName, 0, 1);
        currentSub.Anchor = AnchorStyles.Left | AnchorStyles.Top;
        left.Controls.Add(currentSub, 0, 2);
        var middle = Column((SizeType.Absolute, 22), (SizeType.Absolute, 56), (SizeType.Percent, 100));
        middle.Controls.Add(Theme.Text("当地时间", 9.5f, color: Theme.Muted), 0, 0);
        currentClock.Font = Theme.NumberFont(28);
        middle.Controls.Add(currentClock, 0, 1);
        middle.Controls.Add(currentZone, 0, 2);
        var right = Column((SizeType.Absolute, 22), (SizeType.Percent, 100), (SizeType.Absolute, 22));
        right.Controls.Add(Theme.Text("系统配置", 9.5f, color: Theme.Muted), 0, 0);
        var kv = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, Margin = new Padding(0, 6, 0, 0) };
        kv.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 72)); kv.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        int kr = 0;
        foreach (var (key, name) in new[] { ("lang", "显示语言"), ("zone", "时区"), ("geo", "国家/地区"), ("format", "区域格式") })
        {
            kv.RowStyles.Add(new RowStyle(SizeType.Absolute, 21));
            var k = Theme.Text(name, 9.5f, color: Theme.Muted); k.Anchor = AnchorStyles.Left;
            var v = Theme.Text("—", 9.5f); v.AutoSize = false; v.Dock = DockStyle.Fill; v.AutoEllipsis = true; v.TextAlign = ContentAlignment.MiddleLeft;
            currentValues[key] = v;
            kv.Controls.Add(k, 0, kr); kv.Controls.Add(v, 1, kr); kr++;
        }
        right.Controls.Add(kv, 0, 1);
        right.Controls.Add(currentPending, 0, 2);
        cl.Controls.Add(left, 0, 0); cl.Controls.Add(middle, 1, 0); cl.Controls.Add(right, 2, 0);
        currentCard.Controls.Add(cl);
        page.Controls.Add(currentCard, 0, 1);

        var label = Theme.Text("可选地区", 10, FontStyle.Bold, Theme.Muted);
        label.Anchor = AnchorStyles.Left | AnchorStyles.Bottom; label.Margin = new Padding(2, 0, 0, 6);
        page.Controls.Add(label, 0, 2);

        // Seven regions, four to a row.
        var grid = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 4, RowCount = 2, Margin = Padding.Empty };
        for (int i = 0; i < 4; i++) grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 25));
        grid.RowStyles.Add(new RowStyle(SizeType.Percent, 50));
        grid.RowStyles.Add(new RowStyle(SizeType.Percent, 50));
        int index = 0;
        foreach (var profile in Presets.Profiles)
        {
            var preset = profile.Preset;
            var clock = Theme.Text("—", 14);
            clock.Font = Theme.NumberFont(14);
            clocks[preset] = clock;
            var mark = Theme.Text("", 9, FontStyle.Bold, Theme.Accent);
            presetMarks[preset] = mark;
            var tile = Tile(profile.Label, clock, mark, profile.Subtitle, Theme.Accent, CardMargin(index));
            presetTiles[preset] = tile;
            ClickAll(tile, async (_, _) => { if (currentPreset != preset) await ApplyPresetAsync(preset); });
            grid.Controls.Add(tile, index % 4, index / 4);
            index++;
        }
        // The free eighth cell: language packs and refresh, one above the other, at its bottom-right.
        var actions = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true, Margin = CardMargin(index), Anchor = AnchorStyles.Right | AnchorStyles.Bottom };
        foreach (var b in new[] { languagePack, refresh })
        {
            b.Size = b.MinimumSize = new Size(112, 36);
            b.Margin = new Padding(0, b == refresh ? 8 : 0, 0, 0);
            actions.Controls.Add(b);
        }
        grid.Controls.Add(actions, index % 4, index / 4);
        page.Controls.Add(grid, 0, 3);

        // Options as switches, each with a line of explanation.
        var options = new Card { Dock = DockStyle.Fill, Margin = new Padding(0, 4, 0, 0), Padding = new Padding(20, 10, 20, 8) };
        var ol = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, Margin = Padding.Empty };
        ol.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50)); ol.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        ol.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        fullDetail.Text = FullOff;
        ol.Controls.Add(Option(full, "完整切换", fullDetail), 0, 0);
        ol.Controls.Add(Option(chrome, "同步 Chrome 语言", Theme.Text("将 Chrome 网页语言改为所选地区语言。", 9, color: Theme.Muted)), 1, 0);
        options.Controls.Add(ol);
        page.Controls.Add(options, 0, 4);

        outcome.Dock = DockStyle.Fill; outcome.AutoSize = false; outcome.TextAlign = ContentAlignment.MiddleLeft;
        page.Controls.Add(outcome, 0, 5);

        refresh.Click += async (_, _) => await RefreshStateAsync();
        details.Click += (_, _) => ShowDetails();
        languagePack.Click += (_, _) => OpenEnvironment();
        full.CheckedChanged += (_, _) => fullDetail.Text = full.Checked ? FullOn : FullOff;
        return page;
    }

    private static Control Option(ToggleSwitch toggle, string title, Label detail)
    {
        var t = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 2, Margin = Padding.Empty };
        t.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 58)); t.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        t.RowStyles.Add(new RowStyle(SizeType.Absolute, 28)); t.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        toggle.Anchor = AnchorStyles.Left;
        var name = Theme.Text(title, 10.5f, FontStyle.Bold); name.Anchor = AnchorStyles.Left; name.Cursor = Cursors.Hand;
        name.Click += (_, _) => { if (toggle.Enabled) toggle.Checked = !toggle.Checked; };
        detail.AutoSize = false; detail.Dock = DockStyle.Fill; detail.TextAlign = ContentAlignment.TopLeft; detail.Margin = new Padding(0, 2, 12, 0);
        t.Controls.Add(toggle, 0, 0); t.Controls.Add(name, 1, 0); t.Controls.Add(detail, 1, 1);
        return t;
    }

    private static Padding CardMargin(int index) => new(index % 4 == 0 ? 0 : 5, 0, index % 4 == 3 ? 0 : 5, 10);

    private Card Tile(string name, Label line, Label mark, string sub, Color accent, Padding margin)
    {
        var tile = new Card { Dock = DockStyle.Fill, Padding = new Padding(16, 9, 14, 6), Margin = margin, Radius = 12, Cursor = Cursors.Hand };
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 3, Margin = Padding.Empty };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100)); layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 60));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 30)); layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 28)); layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        var title = Theme.Text(name, 12.5f, FontStyle.Bold); title.Anchor = AnchorStyles.Left;
        mark.Anchor = AnchorStyles.Right;
        line.Anchor = AnchorStyles.Left;
        var subLabel = Theme.Text(sub, 9, color: Theme.Muted); subLabel.Anchor = AnchorStyles.Left | AnchorStyles.Top;
        layout.Controls.Add(title, 0, 0); layout.Controls.Add(mark, 1, 0);
        layout.Controls.Add(line, 0, 1); layout.SetColumnSpan(line, 2);
        layout.Controls.Add(subLabel, 0, 2); layout.SetColumnSpan(subLabel, 2);
        tile.Controls.Add(layout);
        void Hover(bool on)
        {
            if (!tile.Enabled) on = false;
            var preset = presetTiles.FirstOrDefault(p => p.Value == tile).Key;
            bool current = presetTiles.ContainsValue(tile) && currentPreset == preset;
            tile.BorderColor = on || current ? accent : Theme.Border;
            tile.Invalidate();
        }
        void Wire(Control c)
        {
            c.Cursor = Cursors.Hand;
            c.MouseEnter += (_, _) => Hover(true);
            c.MouseLeave += (_, _) => Hover(tile.ClientRectangle.Contains(tile.PointToClient(Cursor.Position)));
            foreach (Control child in c.Controls) Wire(child);
        }
        Wire(tile);
        return tile;
    }

    private static void ClickAll(Control c, EventHandler handler)
    {
        c.Click += handler;
        foreach (Control child in c.Controls) ClickAll(child, handler);
    }

    private static void MakeRound(Control c, int radius = 0)
    {
        void Apply()
        {
            if (c.Width <= 0 || c.Height <= 0) return;
            using var path = Theme.Rounded(new RectangleF(0, 0, c.Width, c.Height), radius > 0 ? radius * c.DeviceDpi / 96f : Math.Min(c.Width, c.Height) / 2f);
            c.Region = new Region(path);
        }
        c.SizeChanged += (_, _) => Apply();
        Apply();
    }

    // ------------------------------------------------------------------ Claude

    private const string IdleDetail = "启动前检查 v2rayN 代理，以及时区、语言与出口 IP 是否一致。";

    private void RenderSettings()
    {
        try
        {
            var s = LauncherSettings.Load();
            if (!s.Exists) ClaudeLaunch.ApplyFirstRunDefaults(s);
            workDir.Text = s.WorkDir.Length > 0 ? s.WorkDir : "未设置";
            if (!launchIdle) return;
            string claude = s.ClaudePath.Length > 0 ? s.ClaudePath : Detect.FindClaude() ?? "";
            if (claude.Length == 0)
                SetLaunchState("\uE7BA", Theme.Warn, Theme.WarnSoft, "未找到 Claude Code", "如已安装，请在「高级设置」中指定 claude.exe 的位置；如未安装，请先安装 Claude Code。");
            else
                SetLaunchState("\uE768", Theme.Accent, Theme.AccentSoft, "就绪", IdleDetail);
            launchIdle = true;
        }
        catch (Exception ex) { workDir.Text = "读取设置失败：" + ex.Message; }
    }

    private void SetLaunchState(string glyph, Color color, Color soft, string title, string detail)
    {
        launchIdle = false;
        launchGlyph.Text = glyph; launchGlyph.ForeColor = color; launchGlyph.BackColor = soft;
        launchTitle.Text = title; launchDetail.Text = detail;
    }

    private void SetLaunching(bool value)
    {
        launching = value;
        launch.Enabled = checkProxy.Enabled = launchMenu.Enabled = !value;
        UseWaitCursor = value;
    }

    private void ChangeWorkDir()
    {
        try
        {
            var s = LauncherSettings.Load();
            if (!s.Exists) ClaudeLaunch.ApplyFirstRunDefaults(s);
            using var dialog = new FolderBrowserDialog { Description = "选择 Claude 的工作目录", UseDescriptionForTitle = true, ShowNewFolderButton = true };
            if (Directory.Exists(s.WorkDir)) dialog.SelectedPath = s.WorkDir;
            if (dialog.ShowDialog(this) != DialogResult.OK) return;
            s.WorkDir = dialog.SelectedPath;
            s.Save();
            RenderSettings();
        }
        catch (Exception ex) { SetLaunchState("\uE7BA", Theme.Bad, Theme.BadSoft, "无法保存工作目录", ex.Message); }
    }

    private async Task OpenAdvancedAsync()
    {
        if (launching) return;
        var s = LauncherSettings.Load();
        if (!s.Exists) ClaudeLaunch.ApplyFirstRunDefaults(s);
        var choice = SettingsForm.ShowDialogFor(this, s, null);
        launchIdle = true;
        RenderSettings();
        if (choice == SettingsChoice.SaveAndLaunch) await LaunchAsync();
    }

    internal async Task LaunchAsync()
    {
        if (launching) return;
        ShowWindow(); Show(Page.Claude);
        SetLaunching(true);
        SetLaunchState("\uE895", Theme.Accent, Theme.AccentSoft, "正在准备", "正在检查设置与 v2rayN。");
        try
        {
            bool started = await ClaudeLaunch.RunAsync(this, false, BeforeLaunchAsync,
                text => SetLaunchState("\uE895", Theme.Accent, Theme.AccentSoft, text, "检查 v2rayN 的 TUN、全局路由、系统代理与本地端口。"));
            var check = ClaudeLaunch.LastCheck;
            if (started)
                SetLaunchState("\uE73E", Theme.Good, Theme.GoodSoft, "Claude 已在终端中启动", "代理：" + (check?.ProxyUrl ?? "") + "。关闭终端窗口即退出 Claude。");
            else if (check is { Passed: false })
                SetLaunchState("\uE7BA", Theme.Bad, Theme.BadSoft, "未启动：代理未就绪", check.Message);
            else { launchIdle = true; RenderSettings(); }
        }
        catch (Exception ex) { SetLaunchState("\uE7BA", Theme.Bad, Theme.BadSoft, "启动失败", ex.Message); }
        finally { SetLaunching(false); workDir.Text = LauncherSettings.Load().WorkDir; }
    }

    /// <summary>Before launching: offer to switch region when the time zone or language does not match the IP.</summary>
    private async Task<string?> BeforeLaunchAsync(LauncherSettings s)
    {
        if (busy) return null;
        SetLaunchState("\uE774", Theme.Accent, Theme.AccentSoft, "正在核对时区与语言", "比对系统时区、语言与出口 IP 所在地。");
        busy = true; SetBusy(true);
        try { return await RegionStep.MatchIpAsync(this, service, snapshot, fresh => { snapshot = fresh; RenderSnapshot(); }); }
        finally { busy = false; SetBusy(false); }
    }

    private async Task CheckProxyAsync()
    {
        if (launching) return;
        SetLaunching(true);
        SetLaunchState("\uE895", Theme.Accent, Theme.AccentSoft, "正在检查代理", "检查 v2rayN 的 TUN、全局路由、系统代理与本地端口。");
        try
        {
            var s = LauncherSettings.Load();
            string? dir = await Task.Run(() => V2rayN.Find(s.V2rayNDir));
            if (dir == null) { SetLaunchState("\uE7BA", Theme.Bad, Theme.BadSoft, "未找到 v2rayN", "请以管理员身份运行 v2rayN，或在「高级设置」中指定其目录。"); return; }
            var check = await Task.Run(() => V2rayN.Run(dir, Detect.PowerShellPath()));
            ClaudeLaunch.LastCheck = check;
            if (check.Passed) SetLaunchState("\uE73E", Theme.Good, Theme.GoodSoft, "代理正常", "TUN、全局路由与系统代理均已开启，本地代理：" + check.ProxyUrl + "。");
            else SetLaunchState("\uE7BA", Theme.Bad, Theme.BadSoft, "代理未就绪", check.Message);
        }
        catch (Exception ex) { SetLaunchState("\uE7BA", Theme.Bad, Theme.BadSoft, "检查失败", ex.Message); }
        finally { SetLaunching(false); }
    }

    private void CreateShortcut()
    {
        try
        {
            string desktop = System.Environment.GetFolderPath(System.Environment.SpecialFolder.DesktopDirectory);
            string path = Path.Combine(desktop, AppName + ".lnk");
            string exe = System.Environment.ProcessPath ?? Application.ExecutablePath;
            Shortcut.Create(path, exe, "", Path.GetDirectoryName(exe) ?? "", "打开 ClaudeGo");
            SetLaunchState("\uE73E", Theme.Good, Theme.GoodSoft, "已创建桌面快捷方式", "双击桌面上的 ClaudeGo 图标即可打开本窗口。");
        }
        catch (Exception ex) { SetLaunchState("\uE7BA", Theme.Bad, Theme.BadSoft, "无法创建快捷方式", ex.Message); }
    }

    // ------------------------------------------------------------------ network

    internal async Task RunNetworkAsync()
    {
        if (netCancel != null) return;
        netCancel = new CancellationTokenSource(TimeSpan.FromSeconds(90));
        runNet.Enabled = false; runNet.Text = "检测中…";
        HideSuggestion();
        foreach (var (_, tag, value) in netRows.Values) { tag.Set(StatusTag.Level.Busy, "等待"); value.Text = "—"; value.ForeColor = Theme.Faint; }
        netOverall.Set(StatusTag.Level.Busy, "检测中");
        netWhere.Text = "正在检测，约需 30 秒。";
        void Report(NetResult r)
        {
            if (IsDisposed) return;
            if (InvokeRequired) { BeginInvoke(() => Report(r)); return; }
            if (!netRows.TryGetValue(r.Key, out var row)) return;
            row.Tag.Set(r.Level, r.Tag);
            if (r.Level == StatusTag.Level.Busy) return;
            row.Value.Text = r.Value.Length > 0 ? r.Value : "—";
            row.Value.ForeColor = Theme.Ink;
            string tip = r.Value + (r.Detail.Length > 0 ? "\n" + r.Detail : "");
            void Tip(Control c) { tips.SetToolTip(c, tip); foreach (Control child in c.Controls) Tip(child); }
            Tip(row.Row);
        }
        try
        {
            lastNet = await NetCheck.RunAsync(snapshot, Report, netCancel.Token);
            RenderNetSummary();
        }
        catch (Exception ex) { netOverall.Set(StatusTag.Level.Bad, "失败"); netWhere.Text = ex.Message; }
        finally { netCancel.Dispose(); netCancel = null; runNet.Enabled = true; runNet.Text = "重新检测"; }
    }

    private void RenderNetSummary()
    {
        var n = lastNet;
        if (n == null || netCancel != null) return;
        netWhere.Text = n.Ip.Length > 0 ? "出口 " + n.Ip + "  ·  " + string.Join(" ", new[] { n.CountryName, n.City }.Where(x => x.Length > 0).Distinct()) : "未获取到出口 IP";
        // Claude's own service status says nothing about this network, so it does not count here.
        var levels = netRows.Where(r => r.Key != "status").Select(r => r.Value.Tag.Current).ToList();
        int bad = levels.Count(l => l == StatusTag.Level.Bad), warn = levels.Count(l => l == StatusTag.Level.Warn);
        if (bad > 0) netOverall.Set(StatusTag.Level.Bad, bad + " 项异常");
        else if (warn > 0) netOverall.Set(StatusTag.Level.Warn, warn + " 项需注意");
        else netOverall.Set(StatusTag.Level.Good, "全部正常");

        if ((n.ZoneMismatch || n.LanguageMismatch) && n.Suggested is { } preset && currentPreset != preset)
        {
            string what = n.ZoneMismatch && n.LanguageMismatch ? "时区和语言" : n.ZoneMismatch ? "时区" : "语言";
            suggestionText.Text = "本机" + what + "与出口 IP 所在地（" + n.CountryName + "）不一致，建议切换至" + Presets.Get(preset).Label + "地区配置。";
            suggestionApply.Text = "切换至" + Presets.Get(preset).Label;
            suggestion.Visible = true;
            BeginInvoke(EnsureNetworkRoom);
        }
        else HideSuggestion();
    }

    private void HideSuggestion()
    {
        suggestion.Visible = false;
        if (roomAdded && WindowState == FormWindowState.Normal) { Height -= (int)(44 * DeviceDpi / 96f); roomAdded = false; }
    }

    // ------------------------------------------------------------------ region

    internal void ShowWindow()
    {
        Show(); WindowState = FormWindowState.Normal; Activate();
        if (!busy) _ = RefreshStateAsync(false);
    }

    private void OpenEnvironment()
    {
        if (busy) return;
        busy = true; SetBusy(true);
        try
        {
            using var dialog = new EnvironmentForm(service, snapshot, Icon!);
            dialog.ShowDialog(this);
            if (dialog.LatestSnapshot is not null) { snapshot = dialog.LatestSnapshot; RenderSnapshot(); }
            if (!string.IsNullOrEmpty(dialog.LastMessage)) SetOutcome(dialog.LastMessage, dialog.LastMessageIsError);
        }
        finally { busy = false; SetBusy(false); }
    }

    private async Task RefreshStateAsync(bool reportFailure = true)
    {
        if (reading || busy) return;
        reading = true; SetBusy(busy);
        try { snapshot = await service.ReadAsync(); RenderSnapshot(); }
        catch (Exception ex) { if (reportFailure) SetOutcome("读取设置失败：" + ex.Message, true); }
        finally { reading = false; SetBusy(busy); }
    }

    private async Task ApplyPresetAsync(Preset preset)
    {
        if (busy || reading || launching) return;
        busy = true;
        SetBusy(true);
        string label = Presets.Get(preset).Label;
        try
        {
            // Ask about closing Chrome before anything changes, so the user is not interrupted later.
            bool doChrome = chrome.Checked;
            string chromeNote = "";
            bool chromeFailed = false;
            if (doChrome)
            {
                var ready = await ChromeUi.PrepareAsync(this);
                if (!ready.Ok) { doChrome = false; chromeNote = ready.Message; }
            }
            SetOutcome(full.Checked ? "正在切换到" + label + "；如出现 Windows 权限提示，请按需确认…" : "正在切换到" + label + "，请稍候…", false);
            var result = await service.ApplyAsync(preset, full.Checked);
            if (doChrome && !result.Cancelled)
            {
                var chromeResult = await Task.Run(() => ChromeLanguages.Apply(preset, Program.DataDirectory));
                chromeNote = chromeResult.Message;
                chromeFailed = !chromeResult.Success;
            }
            if (result.Snapshot != null) snapshot = result.Snapshot;
            RenderSnapshot();
            string message = result.Message + (chromeNote.Length > 0 ? " " + chromeNote : "");
            SetOutcome(message, (!result.Success && !result.Cancelled) || chromeFailed);
            tray.ShowBalloonTip(4500, result.Success ? "地区设置已保存" : result.Cancelled ? "已取消切换" : "切换未完成", message,
                result.Success && !chromeFailed ? ToolTipIcon.Info : ToolTipIcon.Warning);
        }
        catch (Exception ex) { SetOutcome("切换未完成：" + ex.Message, true); }
        finally { busy = false; SetBusy(false); }
    }

    private void RenderSnapshot()
    {
        if (snapshot == null) return;
        string pending = snapshot.RequiresRestart ? "部分设置需重启后生效" : snapshot.RequiresSignOut ? "显示语言需注销后生效" : "";
        currentPreset = null;
        foreach (var profile in Presets.Profiles)
            if (snapshot.Matches(profile.Preset, false) || snapshot.Matches(profile.Preset, false, includeUi: false)) { currentPreset = profile.Preset; break; }

        if (currentPreset is { } cur)
        {
            var profile = Presets.Get(cur);
            currentName.Text = profile.Label;
            currentSub.Text = profile.Subtitle;
        }
        else
        {
            currentName.Text = snapshot.CurrentPresetLabel;
            currentSub.Text = "当前配置未完全匹配任一地区";
        }
        currentCard.Invalidate();
        currentValues["lang"].Text = LocaleService.LanguageName(snapshot.UiLanguage);
        currentValues["zone"].Text = ZoneName(snapshot.TimeZoneId);
        currentValues["geo"].Text = Presets.FindByGeo(snapshot.GeoId)?.Label ?? snapshot.GeoId.ToString();
        currentValues["format"].Text = snapshot.Culture;
        currentPending.Text = pending;

        sideRegion.Text = "当前地区：" + currentName.Text;
        string trayText = AppName + " · " + currentName.Text;
        tray.Text = trayText.Length > 63 ? trayText[..63] : trayText;
        foreach (var (preset, item) in presetMenus)
        {
            bool on = currentPreset == preset;
            item.Checked = on;
            presetMarks[preset].Text = on ? "当前" : "";
            presetTiles[preset].BorderColor = on ? Theme.Accent : Theme.Border;
            presetTiles[preset].Invalidate();
        }
        UpdateClocks();
        if (lastNet != null) RenderNetSummary();
    }

    private void SetBusy(bool value)
    {
        bool enabled = !value && !reading;
        foreach (var tile in presetTiles.Values) tile.Enabled = enabled;
        languagePack.Enabled = enabled;
        foreach (var item in presetMenus.Values) item.Enabled = enabled;
        full.Enabled = chrome.Enabled = refresh.Enabled = environmentMenu.Enabled = enabled;
        suggestionApply.Enabled = enabled;
        UseWaitCursor = value || launching;
    }

    private void SetOutcome(string message, bool error)
    {
        outcome.Text = message;
        outcome.ForeColor = error ? Theme.Bad : Theme.Good;
    }

    private void UpdateClocks()
    {
        var utc = DateTimeOffset.UtcNow;
        sideClock.Text = "本机时间 " + DateTime.Now.ToString("HH:mm");
        foreach (var (preset, clock) in clocks)
        {
            var profile = Presets.Get(preset);
            clock.Text = PresetTime(profile, utc);
        }
        if (currentPreset is { } cur)
        {
            var profile = Presets.Get(cur);
            currentClock.Text = PresetTime(profile, utc);
            currentZone.Text = profile.ZoneLabel;
        }
        else
        {
            currentClock.Text = DateTime.Now.ToString("HH:mm");
            currentZone.Text = ZoneName(TimeZoneInfo.Local.Id);
        }
    }

    private static string PresetTime(Profile profile, DateTimeOffset utc)
    {
        try
        {
            var time = TimeZoneInfo.ConvertTime(utc, TimeZoneInfo.FindSystemTimeZoneById(profile.TimeZoneId));
            var culture = CultureInfo.GetCultureInfo(profile.Culture);
            return profile.Preset switch
            {
                Preset.China => time.ToString("HH:mm"),
                Preset.UnitedStates => time.ToString("h:mm tt", culture),
                _ => time.ToString(culture.DateTimeFormat.ShortTimePattern, culture)
            };
        }
        catch (Exception ex) when (ex is TimeZoneNotFoundException or InvalidTimeZoneException or CultureNotFoundException) { return "—"; }
    }

    internal static string ZoneName(string zone) => zone switch
    {
        "China Standard Time" => "北京 / 香港时间",
        "Pacific Standard Time" => "洛杉矶时间",
        "Eastern Standard Time" => "纽约时间",
        "Central Standard Time" => "芝加哥时间",
        "Mountain Standard Time" => "丹佛时间",
        "Tokyo Standard Time" => "东京时间",
        "Korea Standard Time" => "首尔时间",
        "Taipei Standard Time" => "台北时间",
        "Romance Standard Time" => "马德里时间",
        "Singapore Standard Time" => "新加坡时间",
        "GMT Standard Time" => "伦敦时间",
        _ => zone
    };

    /// <summary>The suggestion bar adds a line to the network card: make the window taller if the rows would be cut.</summary>
    private void EnsureNetworkRoom()
    {
        if (roomAdded || WindowState != FormWindowState.Normal) return;
        int extra = (int)(44 * DeviceDpi / 96f);
        var area = Screen.FromControl(this).WorkingArea;
        if (Height + extra > area.Height) return;
        if (Bottom + extra > area.Bottom) Top = Math.Max(area.Top, area.Bottom - Height - extra);
        Height += extra;
        roomAdded = true;
    }

    internal void ShowDetails()
    {
        if (snapshot == null) return;
        using var dialog = new DetailsForm(snapshot, Icon!);
        dialog.ShowDialog(this);
    }

    private static void OpenUrl(string url)
    {
        try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); } catch { }
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (!exitRequested && e.CloseReason == CloseReason.UserClosing) { e.Cancel = true; Hide(); return; }
        if ((busy || launching) && e.CloseReason == CloseReason.UserClosing) { e.Cancel = true; return; }
        tray.Visible = false; clockTimer.Stop(); statusTimer.Stop(); netCancel?.Cancel();
        base.OnFormClosing(e);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) { tray?.Dispose(); clockTimer?.Dispose(); statusTimer?.Dispose(); tips?.Dispose(); }
        base.Dispose(disposing);
    }

    // Kept for the dialogs that came with the region switcher.
    internal static Label TextLabel(string text, float size, FontStyle style = FontStyle.Regular, Color? color = null) => Theme.Text(text, size, style, color);
    internal static Button FlatButton(string text, Color background, Color foreground) =>
        background == Color.White
            ? new PillButton(text) { Height = 36 }
            : new PillButton(text, PillButton.Kind.Primary, background) { Height = 36 };

    internal sealed class RoundedPanel : Card { }
}

/// <summary>Region switching used before launching Claude, with or without the main window.</summary>
internal static class RegionStep
{
    /// <summary>
    /// Checks the exit IP against Windows' time zone and language. When they disagree and this app
    /// has a matching region, asks whether to switch first. Returns null to go on launching, "" when
    /// the user cancelled, or a message when switching failed.
    /// </summary>
    internal static async Task<string?> MatchIpAsync(IWin32Window? owner, LocaleService service, SystemSnapshot? snapshot, Action<SystemSnapshot>? onSnapshot)
    {
        NetCheck.Summary summary;
        try
        {
            snapshot ??= await service.ReadAsync();
            using var cancel = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            summary = await NetCheck.RunAsync(snapshot, _ => { }, cancel.Token, full: false);
        }
        catch { return null; } // No answer: don't hold up the launch; the proxy check already passed.
        if (!(summary.ZoneMismatch || summary.LanguageMismatch) || summary.Suggested is not { } preset) return null;
        if (snapshot != null && snapshot.Matches(preset, false, includeUi: false) && !summary.ZoneMismatch) return null;

        string label = Presets.Get(preset).Label;
        string what = summary.ZoneMismatch && summary.LanguageMismatch ? "时区和语言" : summary.ZoneMismatch ? "时区" : "语言";
        int choice = ChoiceDialog.Ask(owner, "地区配置与出口 IP 不一致",
            "出口 IP 位于" + summary.CountryName + "，但本机" + what + "与该地区不符，网站可检测到此差异。\r\n\r\n是否先切换至" + label + "地区配置，再启动 Claude？",
            ["切换并启动", "直接启动", "取消"]);
        if (choice == 1) return null;
        if (choice != 0) return "";
        var result = await service.ApplyAsync(preset, false);
        if (result.Snapshot != null) onSnapshot?.Invoke(result.Snapshot);
        return result.Success ? null : result.Message;
    }
}
