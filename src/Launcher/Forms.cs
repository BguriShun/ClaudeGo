// Claude 启动 - 设置窗口和选择对话框（和主窗口同一套外观）
#nullable disable
using System;
using System.Drawing;
using System.IO;
using System.Windows.Forms;
using RegionSwitcher;

internal enum SettingsChoice
{
    Cancel,
    SaveOnly,
    SaveAndLaunch
}

internal static class Ui
{
    public static void Prepare(Form f, string title)
    {
        f.Text = title;
        f.Font = Theme.UiFont(10);
        f.BackColor = Theme.Background;
        f.ForeColor = Theme.Ink;
        f.FormBorderStyle = FormBorderStyle.FixedDialog;
        f.MaximizeBox = false;
        f.MinimizeBox = false;
        f.StartPosition = FormStartPosition.CenterParent;
        f.AutoSize = true;
        f.AutoSizeMode = AutoSizeMode.GrowAndShrink;
        f.Padding = Padding.Empty;
        f.ShowInTaskbar = false;
        f.Icon = AppIcon.Get();
        f.HandleCreated += delegate { Theme.StyleTitleBar(f, Theme.Background); Theme.HideCaptionText(f); };
        // 从资源管理器或托盘启动时，确保窗口出现在最前面
        f.Shown += delegate { f.TopMost = true; f.Activate(); f.TopMost = false; };
    }

    public static PillButton MakeButton(string text, bool primary = false)
    {
        PillButton b = new PillButton(text, primary ? PillButton.Kind.Primary : PillButton.Kind.Secondary);
        b.AutoSize = false;
        b.Size = new Size(Math.Max(96, TextRenderer.MeasureText(text, b.Font).Width + 36), 36);
        b.Margin = new Padding(8, 0, 0, 0);
        return b;
    }

    public static Label MakeLabel(string text)
    {
        Label l = Theme.Text(text, 10);
        l.Anchor = AnchorStyles.Left;
        l.Margin = new Padding(0, 4, 16, 4);
        return l;
    }
}

// 一个带自定义按钮文字的提示框，返回点了第几个按钮（关掉窗口返回 -1）
internal sealed class ChoiceDialog : Form
{
    int chosen = -1;

    internal ChoiceDialog(string title, string message, string[] buttons)
    {
        SuspendLayout();
        Ui.Prepare(this, title);

        TableLayoutPanel t = new TableLayoutPanel();
        t.AutoSize = true;
        t.AutoSizeMode = AutoSizeMode.GrowAndShrink;
        t.ColumnCount = 2;
        t.RowCount = 3;
        t.Padding = new Padding(28, 10, 28, 22);

        Label icon = new Label();
        icon.Text = "\uE7BA"; // warning
        icon.Font = Theme.IconFont(22);
        icon.ForeColor = Theme.Warn;
        icon.AutoSize = true;
        icon.Margin = new Padding(0, 2, 14, 0);
        t.Controls.Add(icon, 0, 0);
        t.SetRowSpan(icon, 2);

        Label head = Theme.Text(title, 13, FontStyle.Bold);
        head.Margin = new Padding(0, 0, 0, 6);
        t.Controls.Add(head, 1, 0);

        Label l = Theme.Text(message, 10, color: Theme.Muted);
        l.MaximumSize = new Size(540, 0);
        l.Margin = new Padding(0, 0, 0, 20);
        t.Controls.Add(l, 1, 1);

        FlowLayoutPanel flow = new FlowLayoutPanel();
        flow.AutoSize = true;
        flow.AutoSizeMode = AutoSizeMode.GrowAndShrink;
        flow.FlowDirection = FlowDirection.RightToLeft;
        flow.WrapContents = false;
        flow.Anchor = AnchorStyles.Right;
        flow.Margin = Padding.Empty;
        // 右边第一个是默认选项
        for (int i = buttons.Length - 1; i >= 0; i--)
        {
            PillButton b = Ui.MakeButton(buttons[i], i == 0);
            int index = i;
            b.Click += delegate { chosen = index; Close(); };
            flow.Controls.Add(b);
            if (i == 0) AcceptButton = b;
        }
        t.Controls.Add(flow, 0, 2);
        t.SetColumnSpan(flow, 2);
        Controls.Add(t);

        AutoScaleDimensions = new SizeF(96F, 96F);
        AutoScaleMode = AutoScaleMode.Dpi;
        ResumeLayout(true);
    }

    public static int Ask(IWin32Window owner, string title, string message, string[] buttons)
    {
        using (ChoiceDialog d = new ChoiceDialog(title, message, buttons))
        {
            if (owner == null) { d.StartPosition = FormStartPosition.CenterScreen; d.ShowInTaskbar = true; }
            d.ShowDialog(owner);
            return d.chosen;
        }
    }
}

internal sealed class SettingsForm : Form
{
    readonly LauncherSettings settings;
    SettingsChoice result = SettingsChoice.Cancel;

    TextBox workDir, claudePath, wtPath, wtProfile, v2Dir;
    ComboBox terminal;
    Label status;

    static readonly string[] TerminalValues = new string[] { "auto", "wt", "powershell" };
    static readonly string[] TerminalNames = new string[] { "自动", "Windows Terminal", "PowerShell" };

    internal SettingsForm(LauncherSettings s, string message)
    {
        settings = s;
        SuspendLayout();
        Ui.Prepare(this, "高级设置");

        TableLayoutPanel t = new TableLayoutPanel();
        t.AutoSize = true;
        t.AutoSizeMode = AutoSizeMode.GrowAndShrink;
        t.ColumnCount = 3;
        t.Padding = new Padding(30, 8, 30, 22);
        int row = 0;

        Label title = Theme.Text("高级设置", 16, FontStyle.Bold);
        title.Margin = new Padding(0, 0, 0, 4);
        t.Controls.Add(title, 0, row);
        t.SetColumnSpan(title, 3);
        row++;
        Label sub = Theme.Text("以下项目留空时将自动检测，便于在其他电脑上直接使用。", 10, color: Theme.Muted);
        sub.Margin = new Padding(0, 0, 0, 14);
        t.Controls.Add(sub, 0, row);
        t.SetColumnSpan(sub, 3);
        row++;

        if (!string.IsNullOrEmpty(message))
        {
            Label m = Theme.Text(message, 10, color: Theme.Warn);
            m.MaximumSize = new Size(700, 0);
            m.Margin = new Padding(0, 0, 0, 14);
            t.Controls.Add(m, 0, row);
            t.SetColumnSpan(m, 3);
            row++;
        }

        // 各项设置放在一张玻璃卡片里
        Card card = new Card();
        card.AutoSize = true;
        card.AutoSizeMode = AutoSizeMode.GrowAndShrink;
        card.Padding = new Padding(22, 14, 18, 10);
        card.Margin = new Padding(0, 0, 0, 4);
        TableLayoutPanel g = new TableLayoutPanel();
        g.AutoSize = true;
        g.AutoSizeMode = AutoSizeMode.GrowAndShrink;
        g.ColumnCount = 3;
        g.Dock = DockStyle.Fill;
        int gr = 0;

        // 工作文件夹
        g.Controls.Add(Ui.MakeLabel("工作目录"), 0, gr);
        workDir = MakeBox(s.WorkDir);
        g.Controls.Add(new FieldBox(workDir), 1, gr);
        PillButton pickDir = SmallButton("浏览…");
        pickDir.Click += delegate { PickFolder(); };
        g.Controls.Add(pickDir, 2, gr);
        gr++;

        // Claude
        g.Controls.Add(Ui.MakeLabel("Claude 程序"), 0, gr);
        claudePath = MakeBox(s.ClaudePath);
        g.Controls.Add(new FieldBox(claudePath), 1, gr);
        FlowLayoutPanel claudeButtons = MakeFlow();
        PillButton pickClaude = SmallButton("浏览…");
        pickClaude.Click += delegate { PickFile(claudePath, "选择 Claude 程序", "Claude 程序 (claude.exe;claude.cmd)|claude.exe;claude.cmd|程序 (*.exe;*.cmd;*.bat)|*.exe;*.cmd;*.bat"); };
        PillButton findClaude = SmallButton("自动检测");
        findClaude.Click += delegate
        {
            string f = Detect.FindClaude();
            if (f != null) { claudePath.Text = f; SetStatus("已检测到 Claude：" + f, false); }
            else SetStatus("未检测到 Claude Code。如已安装，请点击「浏览」选择 claude.exe。", true);
        };
        claudeButtons.Controls.Add(pickClaude);
        claudeButtons.Controls.Add(findClaude);
        g.Controls.Add(claudeButtons, 2, gr);
        gr++;

        // 终端
        g.Controls.Add(Ui.MakeLabel("终端"), 0, gr);
        terminal = MakeCombo(TerminalNames);
        terminal.SelectedIndex = Math.Max(0, Array.IndexOf(TerminalValues, s.Terminal));
        // 终端：三选一的分段按钮（选中的为黑色）
        FlowLayoutPanel seg = MakeFlow();
        seg.Margin = new Padding(0, 4, 0, 4);
        PillButton[] segButtons = new PillButton[TerminalNames.Length];
        for (int i = 0; i < TerminalNames.Length; i++)
        {
            int index = i;
            PillButton b = new PillButton(TerminalNames[i]);
            b.Font = Theme.UiFont(9.5f);
            b.Size = new Size(TextRenderer.MeasureText(TerminalNames[i], b.Font).Width + 34, 32);
            b.Margin = new Padding(0, 0, 6, 0);
            b.Click += delegate { terminal.SelectedIndex = index; };
            segButtons[i] = b;
            seg.Controls.Add(b);
        }
        EventHandler paintSeg = delegate
        {
            for (int i = 0; i < segButtons.Length; i++)
                segButtons[i].Style = i == terminal.SelectedIndex ? PillButton.Kind.Primary : PillButton.Kind.Secondary;
        };
        terminal.SelectedIndexChanged += paintSeg;
        paintSeg(null, EventArgs.Empty);
        g.Controls.Add(seg, 1, gr);
        gr++;

        g.Controls.Add(Ui.MakeLabel("Windows Terminal"), 0, gr);
        wtPath = MakeBox(s.WtPath);
        g.Controls.Add(new FieldBox(wtPath), 1, gr);
        PillButton pickWt = SmallButton("浏览…");
        pickWt.Click += delegate { PickFile(wtPath, "选择 Windows Terminal（wt.exe）", "wt.exe|wt.exe|程序 (*.exe)|*.exe"); };
        g.Controls.Add(pickWt, 2, gr);
        gr++;
        g.Controls.Add(Hint("留空时自动检测 wt.exe。"), 1, gr);
        gr++;

        g.Controls.Add(Ui.MakeLabel("终端配置文件"), 0, gr);
        wtProfile = MakeBox(s.WtProfile);
        g.Controls.Add(new FieldBox(wtProfile), 1, gr);
        gr++;
        g.Controls.Add(Hint("Windows Terminal 配置文件名称，如 Windows PowerShell；留空使用默认配置。"), 1, gr);
        gr++;

        // v2rayN（硬性要求：必须开着 TUN 和全局路由）
        g.Controls.Add(Ui.MakeLabel("v2rayN 目录"), 0, gr);
        v2Dir = MakeBox(s.V2rayNDir);
        g.Controls.Add(new FieldBox(v2Dir), 1, gr);
        FlowLayoutPanel v2Buttons = MakeFlow();
        PillButton pickV2 = SmallButton("浏览…");
        pickV2.Click += delegate { PickFolderInto(v2Dir, "选择 v2rayN 所在目录（包含 v2rayN.exe）"); };
        PillButton findV2 = SmallButton("自动检测");
        findV2.Click += async delegate
        {
            UseWaitCursor = true;
            findV2.Enabled = false;
            string f = await System.Threading.Tasks.Task.Run(() => V2rayN.Find(""));
            findV2.Enabled = true;
            UseWaitCursor = false;
            if (f != null) { v2Dir.Text = f; SetStatus("已检测到 v2rayN：" + f, false); }
            else SetStatus("未检测到 v2rayN。请以管理员身份运行 v2rayN 后重试，或点击「浏览」选择其目录。", true);
        };
        PillButton checkV2 = SmallButton("检测");
        checkV2.Click += delegate { CheckV2rayN(); };
        v2Buttons.Controls.Add(pickV2);
        v2Buttons.Controls.Add(findV2);
        v2Buttons.Controls.Add(checkV2);
        g.Controls.Add(v2Buttons, 2, gr);
        gr++;
        g.Controls.Add(Hint("启动前检查 v2rayN 的 TUN、全局路由与系统代理，未通过则不启动。"), 1, gr);
        gr++;

        card.Controls.Add(g);
        t.Controls.Add(card, 0, row);
        t.SetColumnSpan(card, 3);
        row++;

        status = Theme.Text("", 10);
        status.MaximumSize = new Size(700, 0);
        status.Margin = new Padding(0, 6, 0, 6);
        t.Controls.Add(status, 0, row);
        t.SetColumnSpan(status, 3);
        row++;

        FlowLayoutPanel bottom = MakeFlow();
        bottom.FlowDirection = FlowDirection.RightToLeft;
        bottom.Anchor = AnchorStyles.Right;
        PillButton saveLaunch = Ui.MakeButton("保存并启动", true);
        saveLaunch.Click += delegate { if (Apply(true)) { result = SettingsChoice.SaveAndLaunch; Close(); } };
        PillButton saveOnly = Ui.MakeButton("保存");
        saveOnly.Click += delegate { if (Apply(false)) { result = SettingsChoice.SaveOnly; Close(); } };
        PillButton cancel = Ui.MakeButton("取消");
        cancel.Click += delegate { result = SettingsChoice.Cancel; Close(); };
        bottom.Controls.Add(saveLaunch);
        bottom.Controls.Add(saveOnly);
        bottom.Controls.Add(cancel);
        t.Controls.Add(bottom, 0, row);
        t.SetColumnSpan(bottom, 3);
        AcceptButton = saveLaunch;
        CancelButton = cancel;

        Controls.Add(t);
        AutoScaleDimensions = new SizeF(96F, 96F);
        AutoScaleMode = AutoScaleMode.Dpi;
        ResumeLayout(true);
    }

    static TextBox MakeBox(string text)
    {
        TextBox b = new TextBox();
        b.Text = text ?? "";
        b.Width = 410;
        b.Font = Theme.UiFont(10);
        b.BorderStyle = BorderStyle.None;
        b.BackColor = Color.White;
        return b;
    }

    static ComboBox MakeCombo(string[] items)
    {
        ComboBox c = new ComboBox();
        c.DropDownStyle = ComboBoxStyle.DropDownList;
        c.FlatStyle = FlatStyle.Flat;
        c.BackColor = Color.White;
        c.Items.AddRange(items);
        c.Width = 432;
        c.Font = Theme.UiFont(10);
        c.Margin = new Padding(0, 6, 8, 3);
        return c;
    }

    static PillButton SmallButton(string text)
    {
        PillButton b = new PillButton(text);
        b.Font = Theme.UiFont(9.5f);
        b.Size = new Size(TextRenderer.MeasureText(text, b.Font).Width + 28, 32);
        b.Margin = new Padding(0, 3, 6, 3);
        return b;
    }

    static FlowLayoutPanel MakeFlow()
    {
        FlowLayoutPanel f = new FlowLayoutPanel();
        f.AutoSize = true;
        f.AutoSizeMode = AutoSizeMode.GrowAndShrink;
        f.WrapContents = false;
        f.Margin = new Padding(0);
        return f;
    }

    static Label Hint(string text)
    {
        Label l = Theme.Text(text, 9, color: Theme.Muted);
        l.MaximumSize = new Size(470, 0);
        l.Margin = new Padding(0, 0, 3, 8);
        return l;
    }

    void SetStatus(string text, bool warn)
    {
        status.Text = text;
        status.ForeColor = warn ? Theme.Warn : Theme.Good;
    }

    void PickFolderInto(TextBox box, string description)
    {
        using (FolderBrowserDialog d = new FolderBrowserDialog())
        {
            d.Description = description;
            d.UseDescriptionForTitle = true;
            d.ShowNewFolderButton = false;
            string cur = box.Text.Trim().Trim('"');
            if (Detect.DirExists(cur)) d.SelectedPath = cur;
            if (d.ShowDialog(this) == DialogResult.OK) box.Text = d.SelectedPath;
        }
    }

    void PickFolder()
    {
        using (FolderBrowserDialog d = new FolderBrowserDialog())
        {
            d.Description = "选择 Claude 的工作目录";
            d.UseDescriptionForTitle = true;
            d.ShowNewFolderButton = true;
            string cur = workDir.Text.Trim();
            if (Detect.DirExists(cur)) d.SelectedPath = cur;
            if (d.ShowDialog(this) == DialogResult.OK) workDir.Text = d.SelectedPath;
        }
    }

    void PickFile(TextBox box, string title, string filter)
    {
        using (OpenFileDialog d = new OpenFileDialog())
        {
            d.Title = title;
            d.Filter = filter;
            d.CheckFileExists = true;
            string cur = box.Text.Trim().Trim('"');
            try
            {
                if (Detect.FileExists(cur)) d.InitialDirectory = Path.GetDirectoryName(cur);
            }
            catch { }
            if (d.ShowDialog(this) == DialogResult.OK) box.Text = d.FileName;
        }
    }

    async void CheckV2rayN()
    {
        UseWaitCursor = true;
        try
        {
            string typed = v2Dir.Text;
            string dir = await System.Threading.Tasks.Task.Run(() => V2rayN.Find(typed));
            if (dir == null) { SetStatus("未检测到 v2rayN。请以管理员身份运行 v2rayN，或点击「浏览」选择其目录。", true); return; }
            v2Dir.Text = dir;
            SetStatus("正在检测 v2rayN…", false);
            V2rayNCheck c = await System.Threading.Tasks.Task.Run(() => V2rayN.Run(dir, Detect.PowerShellPath()));
            if (c.Passed) SetStatus("v2rayN 检测通过，代理地址 " + c.ProxyUrl + "。", false);
            else SetStatus("v2rayN 检测未通过：" + c.Message, true);
        }
        catch (Exception ex)
        {
            SetStatus("检测失败：" + ex.Message, true);
        }
        finally
        {
            UseWaitCursor = false;
        }
    }

    // 检查并保存。返回 false 表示还有问题，窗口不关。
    bool Apply(bool launching)
    {
        string dir = workDir.Text.Trim().Trim('"');
        if (dir.Length == 0) { SetStatus("请选择工作目录。", true); return false; }
        if (!Detect.DirExists(dir))
        {
            DialogResult r = MessageBox.Show(this, "该目录不存在：\r\n" + dir + "\r\n\r\n是否新建？", "ClaudeGo", MessageBoxButtons.YesNo, MessageBoxIcon.Question);
            if (r != DialogResult.Yes) return false;
            try { Directory.CreateDirectory(dir); }
            catch (Exception ex) { SetStatus("新建目录失败：" + ex.Message, true); return false; }
        }

        string claude = claudePath.Text.Trim().Trim('"');
        if (claude.Length > 0 && !Detect.FileExists(claude))
        {
            SetStatus("指定位置不存在 Claude 程序：" + claude + "。可清空以自动检测，或点击「浏览」重新选择。", true);
            return false;
        }
        if (claude.Length == 0 && launching && Detect.FindClaude() == null)
        {
            SetStatus("未检测到 Claude Code。如已安装，请点击「浏览」选择 claude.exe。", true);
            return false;
        }

        string wt = wtPath.Text.Trim().Trim('"');
        if (wt.Length > 0 && !Detect.FileExists(wt))
        {
            SetStatus("指定位置不存在 Windows Terminal：" + wt + "。可清空以自动检测。", true);
            return false;
        }

        string v2 = v2Dir.Text.Trim().Trim('"');
        if (v2.Length > 0 && !V2rayN.IsInstallDir(v2))
        {
            SetStatus("该目录中没有 v2rayN：" + v2 + "。请选择包含 v2rayN.exe 的目录，或清空以自动检测。", true);
            return false;
        }

        LauncherSettings backup = settings.Clone();
        settings.WorkDir = dir;
        settings.ClaudePath = claude;
        settings.Terminal = TerminalValues[Math.Max(0, terminal.SelectedIndex)];
        settings.WtPath = wt;
        settings.WtProfile = wtProfile.Text.Trim();
        settings.V2rayNDir = v2;
        try
        {
            settings.Save();
            return true;
        }
        catch (Exception ex)
        {
            settings.WorkDir = backup.WorkDir;
            settings.ClaudePath = backup.ClaudePath;
            settings.Terminal = backup.Terminal;
            settings.WtPath = backup.WtPath;
            settings.WtProfile = backup.WtProfile;
            settings.V2rayNDir = backup.V2rayNDir;
            SetStatus(ex.Message, true);
            return false;
        }
    }

    public static SettingsChoice ShowDialogFor(IWin32Window owner, LauncherSettings s, string message)
    {
        using (SettingsForm f = new SettingsForm(s, message))
        {
            if (owner == null) { f.StartPosition = FormStartPosition.CenterScreen; f.ShowInTaskbar = true; }
            f.ShowDialog(owner);
            return f.result;
        }
    }
}

// 圆角输入框：白底、细边框，里面放一个无边框的 TextBox
internal sealed class FieldBox : Panel
{
    readonly TextBox box;

    public FieldBox(TextBox inner)
    {
        box = inner;
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.UserPaint, true);
        Size = MinimumSize = new Size(inner.Width + 22, 34);
        Margin = new Padding(0, 4, 10, 4);
        Padding = new Padding(10, 8, 10, 4);
        inner.Dock = DockStyle.Fill;
        Controls.Add(inner);
        inner.GotFocus += delegate { Invalidate(); };
        inner.LostFocus += delegate { Invalidate(); };
        Cursor = Cursors.IBeam;
        Click += delegate { inner.Focus(); };
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics g = e.Graphics;
        g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
        g.Clear(Parent != null ? Parent.BackColor : Theme.Surface);
        RectangleF r = new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
        using (var path = Theme.Rounded(r, 8 * DeviceDpi / 96f))
        using (var fill = new SolidBrush(Color.White))
        using (var pen = new Pen(box.Focused ? Theme.Ink : Theme.Border, box.Focused ? 1.4f : 1f))
        {
            g.FillPath(fill, path);
            g.DrawPath(pen, path);
        }
    }
}
