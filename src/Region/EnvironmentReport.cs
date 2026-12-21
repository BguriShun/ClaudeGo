namespace RegionSwitcher;

/// <summary>Environment check status, kept free of UI so it can be tested anywhere.</summary>
internal static class EnvironmentReport
{
    internal sealed record Row(Profile Profile, string Language, string Keyboard, string State, bool NeedsDownload, bool CanDownload);

    /// <summary>Pure status logic, shared with the self-test.</summary>
    internal static List<Row> BuildRows(SystemSnapshot s)
    {
        var rows = new List<Row>();
        foreach (var p in Presets.Profiles)
        {
            bool ui = s.IsUiInstalled(p.UiLanguage);
            bool? typing = s.HasBasicTyping(p.UiLanguage);
            string language = LocaleService.LanguageName(p.UiLanguage) + (ui ? "：已安装" : "：未安装");
            string keyboard = typing switch
            {
                true => "已就绪",
                false => ui ? "缺少输入功能" : "随语言一起下载",
                null => "切换时自动添加"
            };
            bool needs = !ui || typing == false;
            bool canDownload = needs && s.InstallLanguageAvailable && !s.SingleLanguageEdition;
            string state = !needs ? "就绪" :
                s.SingleLanguageEdition ? "此版本不能加显示语言" :
                !s.InstallLanguageAvailable ? "请在 Windows 设置中添加" : "需要下载";
            rows.Add(new(p, language, keyboard, state, needs, canDownload));
        }
        return rows;
    }

    internal static string BuildSummary(SystemSnapshot s)
    {
        var lines = new List<string>
        {
            "运行环境：程序已自带 .NET " + Environment.Version.ToString(3) + "，不需要另外安装。",
            "Windows：" + (s.WindowsName + " " + s.WindowsBuild).Trim() + (string.IsNullOrEmpty(s.EditionId) ? "" : "（" + s.EditionId + "）")
        };
        if (s.SingleLanguageEdition)
            lines.Add("这台电脑是家庭单语言版，Windows 不允许添加显示语言。切换地区时仍会改时区、地区格式和键盘，只有界面语言保持不变。");
        else if (!s.InstallLanguageAvailable)
            lines.Add("这台电脑的 Windows 不支持自动下载语言。请点“语言和键盘设置”，在“首选语言”里添加语言。");
        else
            lines.Add("下载由 Windows 自己完成，来源是微软，需要联网并确认管理员权限；每种语言可能要几分钟到半小时。香港使用繁体中文显示语言。");
        return string.Join(Environment.NewLine, lines);
    }
}
