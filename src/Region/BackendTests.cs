using System.Text;

namespace RegionSwitcher;

public static class BackendTests
{
    /// <summary>Checks that need no Windows: matching, aliases, presets and environment rows.</summary>
    public static List<string> RunLogic()
    {
        var passed = new List<string>();
        void Check(string description, bool condition)
        {
            if (!condition) throw new InvalidOperationException("Backend test failed: " + description);
            passed.Add(description);
        }

        var china = SnapshotFor(Preset.China);
        china.FirstLanguage = "zh-Hans-CN";
        china.SystemPreferredUiLanguage = "zh-Hans-CN";
        Check("Chinese language aliases match without replacing existing user languages", china.Matches(Preset.China, true));
        var mixed = SnapshotFor(Preset.China);
        mixed.TimeZoneId = "Pacific Standard Time";
        Check("Mixed timezone never reports a complete China preset", !mixed.Matches(Preset.China, false));
        mixed = SnapshotFor(Preset.China);
        mixed.ShortTime = "H:mm";
        Check("Date and time formats participate in verification", !mixed.Matches(Preset.China, false));
        mixed = SnapshotFor(Preset.China);
        mixed.InputMethod = "0409:00000409";
        Check("Unexpected default keyboard fails verification", !mixed.Matches(Preset.China, false));
        mixed = SnapshotFor(Preset.China);
        mixed.LongDate = "dddd, MMMM d, yyyy";
        Check("A stale long-date format cannot skip correction", !mixed.Matches(Preset.China, false));
        mixed = SnapshotFor(Preset.China);
        mixed.Defaults.Clear();
        Check("Missing Windows defaults never report a match", !mixed.Matches(Preset.China, false));
        var unitedStates = SnapshotFor(Preset.UnitedStates);
        unitedStates.SystemLocale = "zh-CN";
        unitedStates.SystemPreferredUiLanguage = "zh-Hans-CN";
        unitedStates.ConfiguredCodePage = 936;
        unitedStates.ActiveCodePage = 936;
        Check("Standard US preset preserves Chinese system locale; full preset requires it to change",
            unitedStates.Matches(Preset.UnitedStates, false) && !unitedStates.Matches(Preset.UnitedStates, true));
        var pending = SnapshotFor(Preset.UnitedStates);
        pending.ActiveCodePage = 936;
        pending.ActiveUiLanguage = "zh-CN";
        Check("Configured state and active code page remain distinct while restart/sign-out is pending",
            pending.Matches(Preset.UnitedStates, true) && pending.RequiresRestart && pending.RequiresSignOut);
        var systemUiPending = SnapshotFor(Preset.China);
        systemUiPending.PendingSystemChange = true;
        Check("System UI changes still need restart when the code page is unchanged", systemUiPending.RequiresRestart);

        // New regions.
        foreach (var preset in Presets.All)
        {
            var s = SnapshotFor(preset);
            Check(preset + " matches its own saved state", s.Matches(preset, true) && s.CurrentPresetLabel == Presets.Get(preset).Label);
            foreach (var other in Presets.All.Where(o => o != preset))
                Check(preset + " is not mistaken for " + other, !s.Matches(other, false, includeUi: false));
        }
        Check("Seven regions with distinct region numbers", Presets.All.Length == 7 &&
            Presets.Profiles.Select(p => p.GeoId).Distinct().Count() == 7);
        Check("Hong Kong and Taiwan share the Traditional Chinese display language once",
            Presets.UiLanguages.Count() == 6 && Presets.Get(Preset.HongKong).UiLanguage == "zh-TW");
        var japan = SnapshotFor(Preset.Japan);
        japan.FirstLanguage = "ja"; japan.UiLanguage = "ja-JP";
        Check("Windows short tags (ja, ko, zh-Hant-TW, zh-Hant-HK) match the regions",
            japan.Matches(Preset.Japan, false) && Presets.LanguageEquals("ko", "ko-KR") &&
            Presets.LanguageEquals("zh-Hant-TW", "zh-TW") && Presets.LanguageEquals("zh-Hant-HK", "zh-HK"));
        var hongKong = SnapshotFor(Preset.HongKong);
        hongKong.FirstLanguage = "zh-Hant-HK";
        Check("Hong Kong keeps its own keyboard language but uses the Traditional Chinese display language",
            hongKong.Matches(Preset.HongKong, true) && !hongKong.Matches(Preset.Taiwan, false, includeUi: false));
        var spain = SnapshotFor(Preset.Spain);
        spain.ShortTime = "h:mm tt";
        Check("New regions are verified against the locale's own Windows formats", !spain.Matches(Preset.Spain, false));
        var korea = SnapshotFor(Preset.Korea);
        korea.DefaultInputTips.Clear();
        Check("A region without a known default keyboard is never reported as switched", !korea.Matches(Preset.Korea, false));

        // Display language missing: still switch everything else.
        var partial = SnapshotFor(Preset.Japan);
        partial.UiLanguage = "zh-CN"; partial.SystemPreferredUiLanguage = "zh-CN";
        partial.InstalledLanguages = ["zh-CN", "en-US"];
        Check("Without the language pack, time zone, region, formats and keyboard still verify",
            !partial.Matches(Preset.Japan, false) && partial.Matches(Preset.Japan, true, includeUi: false) &&
            partial.CurrentPresetLabel == "日本（界面语言未改）" && !partial.IsUiInstalled("ja-JP"));

        // Environment rows.
        var env = SnapshotFor(Preset.China);
        env.InstalledLanguages = ["zh-CN", "en-US", "ja-JP"];
        env.LanguageFeatures = new(StringComparer.OrdinalIgnoreCase)
        { ["zh-CN"] = "BasicTyping, Handwriting", ["en-US"] = "BasicTyping", ["ja-JP"] = "Speech" };
        env.InstallLanguageAvailable = true;
        var rows = EnvironmentReport.BuildRows(env);
        Check("Environment check lists all seven regions", rows.Count == 7);
        Check("Installed language with typing is ready", !rows.First(r => r.Profile.Preset == Preset.China).NeedsDownload);
        Check("Installed language missing typing features is offered for download",
            rows.First(r => r.Profile.Preset == Preset.Japan) is { NeedsDownload: true, CanDownload: true });
        Check("Missing language is offered for download",
            rows.First(r => r.Profile.Preset == Preset.Spain) is { NeedsDownload: true, CanDownload: true, State: "需要下载" });
        env.EditionId = "CoreSingleLanguage";
        rows = EnvironmentReport.BuildRows(env);
        Check("Home Single Language never offers a display language download",
            rows.Where(r => r.NeedsDownload).All(r => !r.CanDownload && r.State == "此版本不能加显示语言") &&
            EnvironmentReport.BuildSummary(env).Contains("家庭单语言版"));
        env.EditionId = "Professional"; env.InstallLanguageAvailable = false;
        rows = EnvironmentReport.BuildRows(env);
        Check("Without Install-Language the user is sent to Windows Settings",
            rows.Where(r => r.NeedsDownload).All(r => !r.CanDownload && r.State == "请在 Windows 设置中添加"));
        env.LanguageFeatures.Clear();
        rows = EnvironmentReport.BuildRows(env);
        Check("Unknown feature data does not invent a missing keyboard",
            rows.First(r => r.Profile.Preset == Preset.China) is { NeedsDownload: false, Keyboard: "切换时自动添加" });

        // Google Chrome, on a temporary copy of its settings files.
        Check("Chrome web languages put the region first and keep the user's others",
            ChromeLanguages.Reorder("zh-CN,zh,en,ja", ChromeLanguages.WebLanguages(Preset.Spain)) == "es-ES,es,zh-CN,zh,en,ja" &&
            ChromeLanguages.Reorder("en-US,EN", ChromeLanguages.WebLanguages(Preset.UnitedStates)) == "en-US,en" &&
            ChromeLanguages.Reorder(null, ChromeLanguages.WebLanguages(Preset.Japan)) == "ja");
        // A user folder with spaces and Chinese characters, like D:\Users\张三 的电脑.
        string temp = Path.Combine(Path.GetTempPath(), "regionswitcher 测试 张三 " + Guid.NewGuid().ToString("N"));
        try
        {
            string data = Path.Combine(temp, "User Data");
            Directory.CreateDirectory(Path.Combine(data, "Default"));
            Directory.CreateDirectory(Path.Combine(data, "Profile 1"));
            File.WriteAllText(Path.Combine(data, "Local State"),
                "{\"browser\":{\"enabled_labs_experiments\":[]},\"profile\":{\"info_cache\":{\"Default\":{\"name\":\"工作\"},\"Profile 1\":{\"name\":\"Home\"},\"..\\\\x\":{\"name\":\"bad\"}}}}");
            File.WriteAllText(Path.Combine(data, "Default", "Preferences"),
                "{\"intl\":{\"accept_languages\":\"zh-CN,zh,en\",\"selected_languages\":\"zh-CN,zh,en\"},\"homepage\":\"https://example.com/\",\"n\":1.50}");
            File.WriteAllText(Path.Combine(data, "Profile 1", "Preferences"), "{\"session\":{\"restore_on_startup\":1}}");
            var before = ChromeLanguages.Read(data);
            Check("Chrome status lists profiles by name and reads web languages",
                before.Installed && before.AppLocale == "" && before.Profiles.Count == 3 &&
                before.Profiles[0].Name == "工作" && before.Profiles[0].AcceptLanguages == "zh-CN,zh,en" &&
                before.Profiles.Any(x => x.Name == "bad" && x.Error.Length > 0) &&
                ChromeLanguages.Describe(before).Contains("跟随 Windows"));
            var applied = ChromeLanguages.Apply(Preset.Japan, temp, data);
            var after = ChromeLanguages.Read(data);
            string prefs = File.ReadAllText(Path.Combine(data, "Default", "Preferences"));
            string local = File.ReadAllText(Path.Combine(data, "Local State"));
            Check("Chrome change sets display and web languages and keeps every other setting",
                after.AppLocale == "ja" && after.Profiles[0].AcceptLanguages == "ja,zh-CN,zh,en" &&
                after.Profiles.First(x => x.Name == "Home").AcceptLanguages == "ja" &&
                prefs.Contains("\"selected_languages\":\"ja,zh-CN,zh,en\"") && prefs.Contains("https://example.com/") &&
                prefs.Contains("1.50") && local.Contains("\"name\":\"工作\"") && local.Contains("enabled_labs_experiments"));
            Check("Chrome settings are backed up before the change; an unreadable profile is reported",
                Directory.Exists(applied.BackupDirectory) && !applied.Success && applied.Message.Contains("bad") &&
                File.ReadAllText(Path.Combine(applied.BackupDirectory, "Default", "Preferences")).Contains("\"accept_languages\":\"zh-CN,zh,en\"") &&
                !File.Exists(Path.Combine(temp, "x")));
            Check("Missing Chrome is reported, not changed", !ChromeLanguages.Read(Path.Combine(temp, "none")).Installed &&
                !ChromeLanguages.Apply(Preset.China, temp, Path.Combine(temp, "none")).Success);
        }
        finally { try { Directory.Delete(temp, true); } catch { } }

        // Any folder: no script compiles code into the temp folder (Add-Type), and folders that
        // cannot be written to are skipped in favour of the next one.
        Check("No PowerShell script compiles code into the temp folder",
            AllScripts().All(script => !script.Contains("Add-Type", StringComparison.OrdinalIgnoreCase)));
        string paths = Path.Combine(Path.GetTempPath(), "regionswitcher paths " + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(paths);
            string blocker = Path.Combine(paths, "not-a-folder");
            File.WriteAllText(blocker, "x");
            string chinese = Path.Combine(paths, "数据 文件夹");
            string ascii = Path.Combine(paths, "plain");
            Check("An unwritable data folder falls back to the next writable one",
                AppPaths.FirstWritable([Path.Combine(blocker, "sub"), "", chinese], preferAscii: false) == chinese);
            Check("Temp prefers a writable ASCII folder and otherwise accepts any writable folder",
                AppPaths.FirstWritable([chinese, ascii], preferAscii: true) == ascii &&
                AppPaths.FirstWritable([Path.Combine(blocker, "sub"), chinese], preferAscii: true) == chinese &&
                AppPaths.FirstWritable([Path.Combine(blocker, "sub")], preferAscii: true) is null);
            Check("The chosen data and temp folders are writable",
                AppPaths.IsWritable(AppPaths.DataDirectory) && AppPaths.IsWritable(AppPaths.TempDirectory));
        }
        finally { try { Directory.Delete(paths, true); } catch { } }
        string chineseScript = "Write-Output '" + @"D:\Users\张三 的文件夹\AppData\Local\RegionSwitcher" + "'";
        Check("Scripts reach PowerShell as ASCII, so Chinese folder names arrive intact",
            PowerShellRunner.EncodeForStdin(chineseScript).All(c => c < 128) &&
            Encoding.UTF8.GetString(Convert.FromBase64String(PowerShellRunner.EncodeForStdin(chineseScript))) == chineseScript);
        Check("Temp folder lines quote Chinese folders and apostrophes",
            PowerShellRunner.TempLines(@"D:\Users\张三's 文件夹\temp").Contains(@"'D:\Users\张三''s 文件夹\temp'"));

        var installed = LocaleService.ParseInstallResults("\uFEFF{\"Language\":\"ja-JP\",\"Success\":true,\"Message\":\"Installed\"}");
        var many = LocaleService.ParseInstallResults("[{\"Language\":\"ja-JP\",\"Success\":true},{\"Language\":\"es-ES\",\"Success\":false,\"Message\":\"offline\"}]");
        Check("Install results parse for one or many languages", installed.Count == 1 && installed[0].Success &&
            many.Count == 2 && !many[1].Success && LocaleService.ParseInstallResults("not json").Count == 0);

        var parsed = PowerShellRunner.DeserializeJson<SystemSnapshot>(
            "Noise\r\n#< CLIXML\r\n<Objs><Obj S=\"progress\" /></Objs>\r\nREGIONSWITCHER_JSON:{\"Culture\":\"zh-CN\",\"GeoId\":45,\"Defaults\":{\"zh-CN\":{\"Am\":\"上午\"}},\"DefaultInputTips\":{\"ja-JP\":\"0411:x\"}}\r\n");
        Check("JSON framing tolerates PowerShell progress output", parsed.Culture == "zh-CN" && parsed.GeoId == 45 &&
            parsed.Defaults["zh-CN"].Am == "上午" && parsed.DefaultInputTips["ja-JP"] == "0411:x");
        string progress = "#< CLIXML\r\n<Objs xmlns=\"http://schemas.microsoft.com/powershell/2004/04\"><Obj S=\"progress\"><S>Preparing modules</S></Obj></Objs>";
        Check("PowerShell CLIXML progress is not shown as an error", PowerShellRunner.CleanError(progress) == "");
        string error = "#< CLIXML\r\n<Objs xmlns=\"http://schemas.microsoft.com/powershell/2004/04\"><S S=\"Error\">Access denied_x000D__x000A_</S></Objs>";
        Check("CLIXML errors retain readable error text", PowerShellRunner.CleanError(error) == "Access denied");
        return passed;
    }

    /// <summary>Every PowerShell script this program can run, for a parse-only syntax check.</summary>
    public static List<string> AllScripts()
    {
        const string folder = "D:\\Users\\张三's 文件夹\\AppData\\Local\\RegionSwitcher";
        var scripts = new List<string> { LocaleService.ReadScript, LocaleService.BackupScript(folder + "\\backup"),
            LocaleService.InstallScript(Presets.UiLanguages, folder + "\\install.json") };
        foreach (var p in Presets.Profiles)
            foreach (bool ui in new[] { true, false })
            {
                scripts.Add(LocaleService.UserScript(p, ui, ui ? "" : "zh-CN"));
                scripts.Add(LocaleService.SystemScript(p, folder + "\\result.json", ui));
            }
        return scripts.Select(s => PowerShellRunner.Preamble + "\r\n" + s).ToList();
    }

    /// <summary>Full self-test on Windows: logic checks, the real read script, and script syntax.</summary>
    public static List<string> Run()
    {
        var passed = RunLogic();
        void Check(string description, bool condition)
        {
            if (!condition) throw new InvalidOperationException("Backend test failed: " + description);
            passed.Add(description);
        }

        foreach (var p in Presets.Profiles)
        {
            var region = new System.Globalization.RegionInfo(p.Culture);
            Check(p.Label + " region number matches Windows (" + p.GeoId + ")", region.GeoId == p.GeoId);
        }

        // Run the real read script against a mocked Desktop key. Windows removes the
        // pending value after sign-in; @($null).Count is 1 in Windows PowerShell.
        foreach (var values in new[] { "@{}", "@{PreferredUILanguages=$null;PreferredUILanguagesPending=$null}",
            "@{PreferredUILanguages=@();PreferredUILanguagesPending=@()}",
            "@{PreferredUILanguages='zh-CN';PreferredUILanguagesPending='en-US'}" })
        {
            string mockDesktop = $$"""
                function Get-ItemProperty {
                    param([string]$LiteralPath)
                    if ($LiteralPath -eq 'HKCU:\Control Panel\Desktop') { [pscustomobject]{{values}} }
                    else { Microsoft.PowerShell.Management\Get-ItemProperty -LiteralPath $LiteralPath }
                }
                """;
            var read = LocaleService.Complete(new PowerShellRunner().RunJsonAsync<SystemSnapshot>(mockDesktop + "\r\n" + LocaleService.ReadScript).GetAwaiter().GetResult());
            bool hasPending = values.Contains("'en-US'");
            Check("Desktop language values tolerate " + values,
                !string.IsNullOrWhiteSpace(read.ActiveUiLanguage) && read.PendingSignOut == hasPending &&
                Presets.Profiles.All(p => read.Defaults.ContainsKey(p.Culture)));
        }

        // Windows' own format calls, read without PowerShell.
        Check("Windows default formats are read directly for every region",
            Presets.Profiles.All(p => !string.IsNullOrEmpty(NativeLocale.Defaults(p.Culture).ShortDate)) && NativeLocale.ActiveCodePage() > 0);
        // A script with a Chinese folder name survives the trip into Windows PowerShell.
        const string chineseFolder = "D:\\Users\\张三 的文件夹";
        var echoed = new PowerShellRunner().RunJsonAsync<LocaleService.OperationReply>(
            "Write-Output ('REGIONSWITCHER_JSON:' + (@{Success=$true; Message='" + chineseFolder + "'} | ConvertTo-Json -Compress))").GetAwaiter().GetResult();
        Check("Chinese folder names reach Windows PowerShell and come back unchanged", echoed.Message == chineseFolder);

        var scripts = AllScripts();
        string encodedScripts = string.Join(",", scripts.Select(script => PowerShellRunner.Quote(Convert.ToBase64String(Encoding.Unicode.GetBytes(script)))));
        string syntaxCheck = $$"""
            $encodedScripts = @({{encodedScripts}})
            $allErrors = New-Object 'System.Collections.Generic.List[string]'
            foreach ($encoded in $encodedScripts) {
                $source = [Text.Encoding]::Unicode.GetString([Convert]::FromBase64String($encoded))
                $tokens = $null
                $parseErrors = $null
                [void][System.Management.Automation.Language.Parser]::ParseInput($source, [ref]$tokens, [ref]$parseErrors)
                foreach ($parseError in $parseErrors) { $allErrors.Add($parseError.Message) }
            }
            Write-Output ('REGIONSWITCHER_JSON:' + (@{Count=$encodedScripts.Count; Errors=@($allErrors.ToArray())} | ConvertTo-Json -Compress))
            """;
        var syntax = new PowerShellRunner().RunJsonAsync<SyntaxResult>(syntaxCheck).GetAwaiter().GetResult();
        if (syntax.Errors.Length != 0) throw new InvalidOperationException("PowerShell parse: " + string.Join("; ", syntax.Errors));
        Check("All regions, elevation and install helpers, backup and read scripts parse without executing changes", syntax.Count == scripts.Count);
        return passed;
    }

    private sealed class SyntaxResult
    {
        public int Count { get; set; }
        public string[] Errors { get; set; } = [];
    }

    private static LocaleDefaults FakeDefaults(string culture) => culture switch
    {
        "zh-CN" => new() { ShortDate = "yyyy/M/d", ShortTime = "H:mm", LongTime = "H:mm:ss", LongDate = "yyyy'年'M'月'd'日'", Am = "上午", Pm = "下午", Currency = "¥" },
        "en-US" => new() { ShortDate = "M/d/yyyy", ShortTime = "h:mm tt", LongTime = "h:mm:ss tt", LongDate = "dddd, MMMM d, yyyy", Am = "AM", Pm = "PM", Currency = "$" },
        "ja-JP" => new() { ShortDate = "yyyy/MM/dd", ShortTime = "H:mm", LongTime = "H:mm:ss", LongDate = "yyyy'年'M'月'd'日'", Am = "午前", Pm = "午後", Currency = "¥" },
        "ko-KR" => new() { ShortDate = "yyyy-MM-dd", ShortTime = "tt h:mm", LongTime = "tt h:mm:ss", LongDate = "yyyy'년' M'월' d'일' dddd", Am = "오전", Pm = "오후", Currency = "₩" },
        "zh-HK" => new() { ShortDate = "d/M/yyyy", ShortTime = "H:mm", LongTime = "H:mm:ss", LongDate = "yyyy'年'M'月'd'日'", Am = "上午", Pm = "下午", Currency = "HK$" },
        "zh-TW" => new() { ShortDate = "yyyy/M/d", ShortTime = "tt hh:mm", LongTime = "tt hh:mm:ss", LongDate = "yyyy'年'M'月'd'日'", Am = "上午", Pm = "下午", Currency = "$" },
        "es-ES" => new() { ShortDate = "dd/MM/yyyy", ShortTime = "H:mm", LongTime = "H:mm:ss", LongDate = "dddd, d' de 'MMMM' de 'yyyy", Am = "a. m.", Pm = "p. m.", Currency = "€" },
        _ => throw new ArgumentOutOfRangeException(nameof(culture))
    };

    private static SystemSnapshot SnapshotFor(Preset preset)
    {
        var p = Presets.Get(preset);
        var d = FakeDefaults(p.Culture);
        var tips = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["zh-CN"] = "0804:{81D4E9C9-1D3B-41BC-9E6C-4B40BF79E35E}{FA550B04-5AD7-411F-A5AC-CA038EC515D7}",
            ["en-US"] = "0409:00000409", ["ja-JP"] = "0411:{fake-ja}", ["ko-KR"] = "0412:{fake-ko}",
            ["zh-HK"] = "0C04:{fake-hk}", ["zh-TW"] = "0404:{fake-tw}", ["es-ES"] = "0C0A:0000040A"
        };
        var s = new SystemSnapshot
        {
            Culture = p.Culture, UiLanguage = p.UiLanguage, ActiveUiLanguage = p.UiLanguage,
            TimeZoneId = p.TimeZoneId, GeoId = p.GeoId, FirstLanguage = p.Language,
            SystemLocale = p.Culture, SystemPreferredUiLanguage = p.UiLanguage,
            ShortDate = p.ShortDate ?? d.ShortDate, ShortTime = p.ShortTime ?? d.ShortTime, LongTime = p.LongTime ?? d.LongTime,
            LongDate = d.LongDate, AmDesignator = d.Am, PmDesignator = d.Pm, CurrencySymbol = d.Currency,
            ActiveCodePage = p.CodePage, ConfiguredCodePage = p.CodePage,
            Languages = [p.Language, "ja"], InstalledLanguages = ["zh-CN", "en-US", p.UiLanguage],
            DefaultInputTips = tips
        };
        s.InputMethod = s.ExpectedInputMethod(p);
        foreach (var culture in Presets.Profiles.Select(x => x.Culture).Distinct()) s.Defaults[culture] = FakeDefaults(culture);
        return s;
    }
}
