using System.Diagnostics;
using System.Drawing.Drawing2D;

namespace RegionSwitcher;

/// <summary>
/// Language packs: for every region, whether its display language and keyboard are installed,
/// with Windows' own installer for the missing ones. (Chrome's language follows the region switch.)
/// </summary>
internal sealed class EnvironmentForm : Form
{
    private readonly LocaleService service;
    private readonly Label system = Theme.Text("正在读取系统信息…", 10, color: Theme.Muted);
    private readonly Label note = Theme.Wrap("", 9, Theme.Faint);
    private readonly Dictionary<Preset, (StatusTag Tag, Label Language, Label Keyboard, ToggleSwitch Pick)> rows = new();
    private readonly Label progressText = Theme.Text("", 9.5f, color: Theme.Muted);
    private readonly ProgressBar progress = new() { Style = ProgressBarStyle.Marquee, MarqueeAnimationSpeed = 30, Visible = false, Height = 4, Width = 160 };
    private readonly PillButton install = new("下载所选语言", PillButton.Kind.Primary);
    private readonly PillButton recheck = new("重新检测", PillButton.Kind.Ghost) { Glyph = "\uE72C" };
    private readonly PillButton close = new("关闭");
    private bool working;

    internal SystemSnapshot? LatestSnapshot { get; private set; }
    internal string LastMessage { get; private set; } = "";
    internal bool LastMessageIsError { get; private set; }

    internal EnvironmentForm(LocaleService service, SystemSnapshot? snapshot, Icon icon)
    {
        this.service = service;
        LatestSnapshot = snapshot;
        SuspendLayout();
        Text = "语言包";
        Icon = icon;
        Font = Theme.UiFont(10);
        BackColor = Theme.Background;
        ForeColor = Theme.Ink;
        AutoScaleDimensions = new SizeF(96F, 96F);
        AutoScaleMode = AutoScaleMode.Dpi;
        ClientSize = new Size(820, 640);
        MinimumSize = new Size(760, 620);
        StartPosition = FormStartPosition.CenterParent;
        MinimizeBox = false; MaximizeBox = false;
        ShowInTaskbar = false;
        HandleCreated += (_, _) => { Theme.StyleTitleBar(this, Theme.Background); Theme.HideCaptionText(this); };

        var root = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(28, 22, 28, 20), ColumnCount = 1, RowCount = 5, BackColor = Theme.Background };
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 70));   // header
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 16 + 36 + 30 + 46 * Presets.Profiles.Count() + 10));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 40));   // note
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 48));   // footer
        Controls.Add(root);

        // Header: title and Windows edition; re-check on the right.
        var header = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 2, Margin = Padding.Empty };
        header.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        header.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        header.Controls.Add(Theme.Text("语言包", 20, FontStyle.Bold), 0, 0);
        system.Margin = new Padding(1, 4, 0, 0);
        header.Controls.Add(system, 0, 1);
        recheck.Size = recheck.MinimumSize = new Size(118, 36);
        recheck.Anchor = AnchorStyles.Right;
        header.Controls.Add(recheck, 1, 0); header.SetRowSpan(recheck, 2);
        root.Controls.Add(header, 0, 0);

        root.Controls.Add(BuildLanguageCard(), 0, 1);
        note.Margin = new Padding(2, 8, 0, 0);
        root.Controls.Add(note, 0, 2);

        // Footer: progress on the left, actions on the right.
        var foot = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 3, RowCount = 1, Margin = Padding.Empty };
        foot.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        foot.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 150));
        foot.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 96));
        foot.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        var status = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = false, FlowDirection = FlowDirection.TopDown, WrapContents = false, Margin = Padding.Empty };
        progressText.Margin = new Padding(0, 6, 0, 6);
        progressText.MaximumSize = new Size(480, 0);
        progress.Margin = Padding.Empty;
        status.Controls.Add(progressText); status.Controls.Add(progress);
        foot.Controls.Add(status, 0, 0);
        foreach (var (b, col) in new[] { (install, 1), (close, 2) })
        {
            b.Size = b.MinimumSize = new Size(col == 1 ? 142 : 88, 38);
            b.Anchor = AnchorStyles.Right; b.Margin = new Padding(8, 0, 0, 0);
            foot.Controls.Add(b, col, 0);
        }
        root.Controls.Add(foot, 0, 4);

        install.Click += async (_, _) => await InstallAsync();
        recheck.Click += async (_, _) => await CheckAsync();
        close.Click += (_, _) => Close();
        Shown += async (_, _) => await CheckAsync();
        ResumeLayout(false);
        PerformLayout();
    }

    private Control BuildLanguageCard()
    {
        int count = Presets.Profiles.Count();
        int height = 16 + 36 + 30 + 46 * count + 10;
        var card = new Card { Dock = DockStyle.Top, Height = height, MinimumSize = new Size(0, height), Padding = new Padding(22, 16, 22, 10), Margin = Padding.Empty };
        var t = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = count + 2, Margin = Padding.Empty };
        t.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        t.RowStyles.Add(new RowStyle(SizeType.Absolute, 36));
        t.RowStyles.Add(new RowStyle(SizeType.Absolute, 30));
        for (int i = 0; i < count; i++) t.RowStyles.Add(new RowStyle(SizeType.Absolute, 46));

        var title = Theme.Text("显示语言与键盘", 12, FontStyle.Bold);
        title.Anchor = AnchorStyles.Left;
        t.Controls.Add(title);
        t.Controls.Add(Row(Theme.Text("地区", 9, color: Theme.Faint), Theme.Text("显示语言", 9, color: Theme.Faint),
            Theme.Text("键盘", 9, color: Theme.Faint), Theme.Text("状态", 9, color: Theme.Faint), Theme.Text("下载", 9, color: Theme.Faint), 30, false));

        foreach (var p in Presets.Profiles)
        {
            var tag = new StatusTag { Size = new Size(110, 24), MinimumSize = new Size(110, 24) };
            tag.Set(StatusTag.Level.Busy, "检测中");
            var language = Theme.Text(LocaleService.LanguageName(p.UiLanguage), 10);
            var keyboard = Theme.Text("", 10, color: Theme.Muted);
            var pick = new ToggleSwitch { Visible = false };
            pick.CheckedChanged += (_, _) => UpdateButtons();
            rows[p.Preset] = (tag, language, keyboard, pick);
            t.Controls.Add(Row(Theme.Text(p.Label, 10.5f, FontStyle.Bold), language, keyboard, tag, pick, 46, true));
        }
        card.Controls.Add(t);
        return card;
    }

    /// <summary>One table line: region, language, keyboard, status, download switch; a hairline on top.</summary>
    private static Control Row(Control name, Control language, Control keyboard, Control state, Control pick, int height, bool line)
    {
        var holder = new LinePanel { Dock = DockStyle.Fill, Height = height, Margin = Padding.Empty, Padding = new Padding(0, line ? 1 : 0, 0, 0), DrawLine = line };
        var t = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 5, RowCount = 1, Margin = Padding.Empty };
        t.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 110));
        t.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        t.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        t.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 130));
        t.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 52));
        int col = 0;
        foreach (var c in new[] { name, language, keyboard, state, pick })
        {
            c.Anchor = col >= 3 ? AnchorStyles.Right : AnchorStyles.Left;
            if (col == 3 && c is Label) c.Anchor = AnchorStyles.Left;
            t.Controls.Add(c, col++, 0);
        }
        holder.Controls.Add(t);
        return holder;
    }

    private async Task CheckAsync()
    {
        if (working) return;
        SetWorking(true, "正在检测…");
        try
        {
            LatestSnapshot = await service.ReadAsync();
            Render();
            progressText.Text = "检测完成。";
        }
        catch (Exception ex)
        {
            progressText.Text = "检测失败：" + ex.Message;
            progressText.ForeColor = Theme.Bad;
        }
        finally { SetWorking(false, null); }
    }

    private void Render()
    {
        var s = LatestSnapshot;
        if (s is null) return;
        // The registry still names Windows 11 "Windows 10"; the build number tells them apart.
        string name = s.WindowsName;
        if (Environment.OSVersion.Version.Build >= 22000) name = name.Replace("Windows 10", "Windows 11");
        system.Text = (name + "  ·  版本 " + s.WindowsBuild).Trim();
        note.Text = s.SingleLanguageEdition
            ? "此 Windows 为家庭单语言版，不支持添加显示语言。切换地区时仍会更改时区、区域格式与键盘布局。"
            : !s.InstallLanguageAvailable
                ? "此 Windows 不支持自动下载语言，请在 Windows 设置的「语言和区域」中手动添加。"
                : "语言由 Windows 从微软服务器下载安装，需联网并确认管理员权限；单个语言约需数分钟至半小时。";
        foreach (var row in EnvironmentReport.BuildRows(s))
        {
            var (tag, language, keyboard, pick) = rows[row.Profile.Preset];
            bool ui = s.IsUiInstalled(row.Profile.UiLanguage);
            bool? typing = s.HasBasicTyping(row.Profile.UiLanguage);
            language.Text = LocaleService.LanguageName(row.Profile.UiLanguage);
            language.ForeColor = ui ? Theme.Ink : Theme.Muted;
            keyboard.Text = !ui ? "随语言一同下载" : typing switch { true => "已安装", false => "缺少输入功能", null => "切换时自动添加" };
            if (!row.NeedsDownload) tag.Set(StatusTag.Level.Good, "已安装");
            else if (row.CanDownload) tag.Set(StatusTag.Level.Bad, ui ? "缺少键盘" : "未安装");
            else tag.Set(StatusTag.Level.None, s.SingleLanguageEdition ? "不支持" : "需手动添加");
            pick.Visible = row.CanDownload;
            pick.Checked = row.CanDownload;
            pick.Tag = row;
        }
        UpdateButtons();
    }

    private List<EnvironmentReport.Row> Picked() =>
        rows.Values.Where(r => r.Pick.Visible && r.Pick.Checked).Select(r => r.Pick.Tag).OfType<EnvironmentReport.Row>().Where(r => r.CanDownload).ToList();

    private void UpdateButtons()
    {
        install.Enabled = !working && Picked().Count > 0;
        recheck.Enabled = close.Enabled = !working;
        foreach (var r in rows.Values) r.Pick.Enabled = !working;
    }

    private async Task InstallAsync()
    {
        if (working) return;
        var languages = Picked().Select(r => r.Profile.UiLanguage).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (languages.Count == 0) return;
        string names = string.Join("、", languages.Select(LocaleService.LanguageName));
        var confirm = MessageBox.Show(this,
            "将由 Windows 从微软服务器下载并安装：" + names + "。" + Environment.NewLine + Environment.NewLine +
            "需要联网，并需确认管理员权限。仅添加语言与键盘功能，不更改当前设置。下载期间请勿关机。",
            "下载语言", MessageBoxButtons.OKCancel, MessageBoxIcon.Information);
        if (confirm != DialogResult.OK) return;
        SetWorking(true, "正在下载并安装 " + names + "，请在 Windows 权限提示中确认…");
        try
        {
            var result = await service.InstallLanguagesAsync(languages);
            if (result.Snapshot is not null) { LatestSnapshot = result.Snapshot; Render(); }
            var failed = result.Items.Where(x => !x.Success).ToList();
            string text = result.Message + (failed.Count == 0 ? "" : Environment.NewLine +
                string.Join(Environment.NewLine, failed.Select(f => LocaleService.LanguageName(f.Language) + "：" + FirstLine(f.Message))));
            LastMessage = result.Message;
            LastMessageIsError = !result.Cancelled && (result.Items.Count == 0 || failed.Count > 0);
            progressText.Text = text.Replace(Environment.NewLine, "  ");
            progressText.ForeColor = LastMessageIsError ? Theme.Bad : Theme.Good;
            if (failed.Count > 0 || result.Items.Count == 0 && !result.Cancelled)
            {
                var open = MessageBox.Show(this, text + Environment.NewLine + Environment.NewLine + "是否打开 Windows 的「语言和区域」设置手动添加？",
                    "下载语言", MessageBoxButtons.YesNo, MessageBoxIcon.Warning);
                if (open == DialogResult.Yes) OpenSettings("ms-settings:regionlanguage");
            }
        }
        catch (Exception ex)
        {
            LastMessage = "下载语言未完成：" + ex.Message; LastMessageIsError = true;
            progressText.Text = LastMessage; progressText.ForeColor = Theme.Bad;
        }
        finally { SetWorking(false, null); }
    }

    private static string FirstLine(string text)
    {
        var first = text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? "";
        return first.Length > 160 ? first[..160] + "…" : first;
    }

    private void OpenSettings(string uri)
    {
        try { Process.Start(new ProcessStartInfo(uri) { UseShellExecute = true }); }
        catch (Exception ex) { MessageBox.Show(this, "无法打开 Windows 设置：" + ex.Message, "语言包", MessageBoxButtons.OK, MessageBoxIcon.Warning); }
    }

    private void SetWorking(bool value, string? message)
    {
        working = value;
        progress.Visible = value;
        if (message is not null) { progressText.Text = message; progressText.ForeColor = Theme.Muted; }
        UseWaitCursor = value;
        UpdateButtons();
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (working && e.CloseReason == CloseReason.UserClosing)
        {
            e.Cancel = true;
            MessageBox.Show(this, "语言正在下载安装，完成后才能关闭此窗口。", "语言包", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        base.OnFormClosing(e);
    }

    /// <summary>Panel with an optional hairline along its top edge.</summary>
    private sealed class LinePanel : Panel
    {
        internal bool DrawLine { get; set; }
        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            if (!DrawLine) return;
            using var pen = new Pen(Theme.Line);
            e.Graphics.DrawLine(pen, 0, 0, Width, 0);
        }
    }
}
