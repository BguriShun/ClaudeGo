using System.Diagnostics;

namespace RegionSwitcher;

/// <summary>The settings Windows has actually saved, as two cards of name / value rows.</summary>
internal sealed class DetailsForm : Form
{
    internal DetailsForm(SystemSnapshot s, Icon icon)
    {
        SuspendLayout();
        Text = "详细信息";
        Icon = icon;
        Font = Theme.UiFont(10);
        BackColor = Theme.Background;
        ForeColor = Theme.Ink;
        AutoScaleDimensions = new SizeF(96F, 96F);
        AutoScaleMode = AutoScaleMode.Dpi;
        ClientSize = new Size(900, 500);
        MinimumSize = new Size(860, 540);
        StartPosition = FormStartPosition.CenterParent;
        MinimizeBox = false; MaximizeBox = false;
        ShowInTaskbar = false;
        HandleCreated += (_, _) => { Theme.StyleTitleBar(this, Theme.Background); Theme.HideCaptionText(this); };

        var root = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(28, 22, 28, 20), ColumnCount = 2, RowCount = 3, BackColor = Theme.Background };
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 70));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 48));
        Controls.Add(root);

        var header = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2, Margin = Padding.Empty };
        header.Controls.Add(Theme.Text("详细信息", 20, FontStyle.Bold), 0, 0);
        var state = Theme.Text(s.RequiresRestart ? "非 Unicode 程序语言需重启后生效" : s.RequiresSignOut ? "显示语言需注销后生效" : "所有设置均已生效", 10, color: Theme.Muted);
        state.Margin = new Padding(1, 4, 0, 0);
        header.Controls.Add(state, 0, 1);
        root.Controls.Add(header, 0, 0); root.SetColumnSpan(header, 2);

        string windows = s.WindowsName;
        if (Environment.OSVersion.Version.Build >= 22000) windows = windows.Replace("Windows 10", "Windows 11");
        var languages = s.InstalledLanguages
            .SelectMany(x => x.Split([' ', ',', '、', ';'], StringSplitOptions.RemoveEmptyEntries))
            .Where(x => x.Contains('-') && !x.StartsWith("und", StringComparison.OrdinalIgnoreCase))
            .Select(LanguageLabel).Distinct().ToList();

        root.Controls.Add(Section("当前用户", new (string, string)[]
        {
            ("显示语言", LocaleService.LanguageName(s.UiLanguage)),
            ("本次登录使用", LocaleService.LanguageName(s.ActiveUiLanguage)),
            ("区域格式", s.Culture),
            ("国家/地区", Presets.FindByGeo(s.GeoId)?.Label ?? s.GeoId.ToString()),
            ("时区", MainForm.ZoneName(s.TimeZoneId)),
            ("日期格式", s.ShortDate),
            ("时间格式", s.LongTime),
            ("默认键盘", s.InputMethod),
        }, new Padding(0, 0, 8, 0)), 0, 1);

        var system = new (string, string)[]
        {
            ("非 Unicode 程序语言", LocaleService.LanguageName(s.SystemLocale)),
            ("代码页", s.ActiveCodePage == s.ConfiguredCodePage ? s.ActiveCodePage.ToString() : s.ActiveCodePage + "（重启后为 " + s.ConfiguredCodePage + "）"),
            ("已安装显示语言", string.Join("、", languages)),
            ("Windows", windows + "  ·  " + s.WindowsBuild),
        };
        root.Controls.Add(Section("系统", system, new Padding(8, 0, 0, 0), s.Warnings), 1, 1);

        var foot = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, Margin = Padding.Empty };
        foot.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        foot.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        foot.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        var folder = new LinkLabel { Text = "打开日志与备份目录", AutoSize = true, Font = Theme.UiFont(9.5f), LinkColor = Theme.Muted, ActiveLinkColor = Theme.Ink, LinkBehavior = LinkBehavior.AlwaysUnderline, Anchor = AnchorStyles.Left, Margin = new Padding(2, 0, 0, 0) };
        folder.LinkClicked += (_, _) => { try { Process.Start(new ProcessStartInfo(Program.DataDirectory) { UseShellExecute = true }); } catch { } };
        foot.Controls.Add(folder, 0, 0);
        var close = new PillButton("关闭") { Size = new Size(88, 38), MinimumSize = new Size(88, 38), Anchor = AnchorStyles.Right };
        close.Click += (_, _) => Close();
        foot.Controls.Add(close, 1, 0);
        CancelButton = close;
        root.Controls.Add(foot, 0, 2); root.SetColumnSpan(foot, 2);
        ResumeLayout(false);
        PerformLayout();
    }

    private static Control Section(string title, (string Name, string Value)[] rows, Padding margin, List<string>? notes = null)
    {
        var card = new Card { Dock = DockStyle.Fill, Padding = new Padding(22, 16, 22, 14), Margin = margin };
        var t = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = rows.Length + 2, Margin = Padding.Empty };
        t.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 150));
        t.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        t.RowStyles.Add(new RowStyle(SizeType.Absolute, 36));
        var head = Theme.Text(title, 12, FontStyle.Bold); head.Anchor = AnchorStyles.Left;
        t.Controls.Add(head, 0, 0); t.SetColumnSpan(head, 2);
        int r = 1;
        foreach (var (name, value) in rows)
        {
            bool tall = value.Length > 16;
            t.RowStyles.Add(new RowStyle(SizeType.Absolute, tall ? 52 : 34));
            var n = Theme.Text(name, 10, color: Theme.Muted); n.Anchor = AnchorStyles.Left | AnchorStyles.Top; n.Margin = new Padding(0, 7, 0, 0);
            var v = Theme.Wrap(value.Length == 0 ? "—" : value, 10, Theme.Ink); v.Margin = new Padding(0, 7, 0, 0);
            t.Controls.Add(n, 0, r); t.Controls.Add(v, 1, r);
            r++;
        }
        t.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        if (notes is { Count: > 0 })
        {
            var w = Theme.Wrap(string.Join(Environment.NewLine, notes), 9, Theme.Muted); w.Margin = new Padding(0, 10, 0, 0);
            t.Controls.Add(w, 0, r); t.SetColumnSpan(w, 2);
        }
        card.Controls.Add(t);
        return card;
    }

    /// <summary>Chinese name for a language tag; tags the app has no name for use Windows' own name.</summary>
    private static string LanguageLabel(string tag)
    {
        string name = LocaleService.LanguageName(tag);
        if (name != tag) return name;
        return tag.ToLowerInvariant() switch
        {
            "en-gb" => "英语(英国)",
            "en-au" => "英语(澳大利亚)",
            "en-ca" => "英语(加拿大)",
            "fr-fr" => "法语",
            "de-de" => "德语",
            _ => tag
        };
    }
}
