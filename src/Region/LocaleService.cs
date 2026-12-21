using System.Text;
using System.Text.Json;

namespace RegionSwitcher;

public sealed class LocaleService
{
    private readonly PowerShellRunner runner = new();
    private readonly SemaphoreSlim applyGate = new(1, 1);
    public string DataDirectory => AppPaths.DataDirectory;

    public async Task<SystemSnapshot> ReadAsync()
    {
        var snapshot = Complete(await runner.RunJsonAsync<SystemSnapshot>(ReadScript).ConfigureAwait(false));
        string markerPath = Path.Combine(DataDirectory, "pending-system-change.json");
        if (File.Exists(markerPath))
        {
            try
            {
                var marker = JsonSerializer.Deserialize<PendingSystemMarker>(await File.ReadAllTextAsync(markerPath).ConfigureAwait(false));
                snapshot.PendingSystemChange = marker is not null && marker.BootTime == snapshot.BootTime &&
                    snapshot.SystemMatches(marker.Preset, marker.IncludeUi);
            }
            catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
            { snapshot.Warnings.Add("无法读取待重启标记。系统级语言修改后请重启。"); }
        }
        return snapshot;
    }

    /// <summary>
    /// Fills in what the read script leaves to this program: the active display language when
    /// Windows has no preference list, whether a sign-out is pending, the active code page and
    /// Windows' default formats for every region. These used to need Add-Type in PowerShell.
    /// </summary>
    internal static SystemSnapshot Complete(SystemSnapshot snapshot)
    {
        if (string.IsNullOrWhiteSpace(snapshot.ActiveUiLanguage)) snapshot.ActiveUiLanguage = NativeLocale.UserUiLanguage();
        snapshot.PendingSignOut = !string.IsNullOrWhiteSpace(snapshot.PendingUiLanguage) &&
            !Presets.LanguageEquals(snapshot.PendingUiLanguage, snapshot.ActiveUiLanguage);
        try { snapshot.ActiveCodePage = NativeLocale.ActiveCodePage(); }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException) { }
        foreach (var culture in Presets.Profiles.Select(p => p.Culture).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            try { snapshot.Defaults[culture] = NativeLocale.Defaults(culture); }
            catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or DllNotFoundException or EntryPointNotFoundException)
            { snapshot.Warnings.Add("无法读取 Windows 默认格式：" + culture); }
        }
        return snapshot;
    }

    public async Task<ApplyResult> ApplyAsync(Preset preset, bool full)
    {
        await applyGate.WaitAsync().ConfigureAwait(false);
        string logPath = "";
        SystemSnapshot? before = null;
        bool systemChanged = false;
        try
        {
            var profile = Presets.Get(preset);
            Directory.CreateDirectory(DataDirectory);
            var stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss-fff");
            logPath = Path.Combine(DataDirectory, "switch-" + stamp + ".log");
            before = await ReadAsync().ConfigureAwait(false);
            await LogAsync(logPath, "Before " + JsonSerializer.Serialize(before)).ConfigureAwait(false);

            // Without the display language pack, still switch time zone, region, formats and keyboard;
            // only the Windows display language is left as it is.
            bool applyUi = before.IsUiInstalled(profile.UiLanguage);
            string uiNote = applyUi ? "" : MissingUiMessage(profile, before);
            if (!before.Defaults.ContainsKey(profile.Culture))
                return new(false, false, "无法读取" + profile.Label + "的 Windows 默认格式，设置未修改。", before, logPath);
            if (before.Matches(preset, full, applyUi))
                return new(true, false, "所选设置已经保存。" + uiNote + PendingMessage(before), before, logPath);

            string backupPath = Path.Combine(DataDirectory, "backup-" + stamp + ".json");
            await File.WriteAllTextAsync(backupPath, JsonSerializer.Serialize(before, new JsonSerializerOptions { WriteIndented = true }), Encoding.UTF8).ConfigureAwait(false);
            await runner.RunJsonAsync<OperationReply>(BackupScript(Path.Combine(DataDirectory, "backup-" + stamp))).ConfigureAwait(false);

            // Elevate only machine-wide settings and do so before touching the original user's HKCU.
            // On UAC cancellation no user setting has been changed.
            if (full && !before.SystemMatches(preset, applyUi))
            {
                string resultPath = Path.Combine(DataDirectory, "system-result-" + stamp + ".json");
                bool approved = await runner.RunElevatedAsync(SystemScript(profile, resultPath, applyUi)).ConfigureAwait(false);
                if (!approved)
                {
                    await LogAsync(logPath, "Elevation cancelled; settings unchanged.").ConfigureAwait(false);
                    return new(false, true, "已取消管理员授权，设置未修改。", before, logPath);
                }
                if (!File.Exists(resultPath))
                    throw new InvalidOperationException("系统设置助手未返回结果。用户区域设置尚未修改，请查看日志。");
                var systemReply = JsonSerializer.Deserialize<OperationReply>(await File.ReadAllTextAsync(resultPath).ConfigureAwait(false), JsonOptions)
                    ?? throw new InvalidOperationException("无法读取系统设置助手结果。");
                await LogAsync(logPath, "System " + JsonSerializer.Serialize(systemReply)).ConfigureAwait(false);
                if (!systemReply.Success) throw new InvalidOperationException("系统设置未完成：" + systemReply.Message);
                systemChanged = true;
                await File.WriteAllTextAsync(Path.Combine(DataDirectory, "pending-system-change.json"),
                    JsonSerializer.Serialize(new PendingSystemMarker(before.BootTime, preset, applyUi)), Encoding.UTF8).ConfigureAwait(false);
            }

            var reply = await runner.RunJsonAsync<OperationReply>(UserScript(profile, applyUi, NativeLocale.UserUiLanguage())).ConfigureAwait(false);
            await LogAsync(logPath, "User " + JsonSerializer.Serialize(reply)).ConfigureAwait(false);
            if (reply.Success)
            {
                var formats = await NativeLocale.ApplyFormatsAsync(
                    new NativeLocale.FormatPlan(profile.Culture, profile.ShortDate, profile.ShortTime, profile.LongTime),
                    Path.Combine(DataDirectory, "format-result-" + stamp + ".json")).ConfigureAwait(false);
                await LogAsync(logPath, "Formats " + formats.Success + " " + formats.Message).ConfigureAwait(false);
                if (!formats.Success) throw new InvalidOperationException(formats.Message);
            }
            var after = await ReadAsync().ConfigureAwait(false);
            await LogAsync(logPath, "After " + JsonSerializer.Serialize(after)).ConfigureAwait(false);
            if (!reply.Success || !after.Matches(preset, full, applyUi))
                return new(false, false, "部分设置未通过复查。请刷新状态并查看日志；修改前的设置已备份。" + uiNote + PendingMessage(after), after, logPath);

            string message = applyUi ? "已保存" + profile.Label + "设置。" : "已切换" + profile.Label + "的时区、地区、格式和键盘。" + uiNote;
            message += PendingMessage(after);
            if (systemChanged && !after.RequiresRestart) message += "系统级语言设置可能需要重启后生效。";
            return new(true, false, message, after, logPath);
        }
        catch (Exception ex)
        {
            if (!string.IsNullOrWhiteSpace(logPath))
                try { await LogAsync(logPath, "Error " + ex).ConfigureAwait(false); } catch { }
            SystemSnapshot? current = before;
            try { current = await ReadAsync().ConfigureAwait(false); } catch { }
            return new(false, false, "切换未完成：" + FriendlyError(ex.Message) + " 修改前的设置已尽可能保存在备份中。", current, logPath);
        }
        finally { applyGate.Release(); }
    }

    /// <summary>
    /// Downloads and installs Windows display languages (with their keyboard and basic typing
    /// features) through Windows' own Install-Language, which fetches them from Microsoft.
    /// Needs administrator approval and an internet connection. Does not change any setting.
    /// </summary>
    public async Task<InstallResult> InstallLanguagesAsync(IReadOnlyList<string> languages)
    {
        await applyGate.WaitAsync().ConfigureAwait(false);
        try
        {
            var allowed = languages.Where(l => Presets.UiLanguages.Any(x => Presets.LanguageEquals(x, l)))
                .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            if (allowed.Count == 0) return new(false, "没有需要安装的语言。", [], null);
            Directory.CreateDirectory(DataDirectory);
            var stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss-fff");
            string logPath = Path.Combine(DataDirectory, "install-" + stamp + ".log");
            string resultPath = Path.Combine(DataDirectory, "install-result-" + stamp + ".json");
            await LogAsync(logPath, "Install " + string.Join(",", allowed)).ConfigureAwait(false);
            // The elevated helper is not killed midway: an interrupted language install can leave
            // Windows half-installed. Downloads can take many minutes.
            bool approved = await runner.RunElevatedAsync(InstallScript(allowed, resultPath)).ConfigureAwait(false);
            if (!approved)
            {
                await LogAsync(logPath, "Elevation cancelled.").ConfigureAwait(false);
                return new(true, "已取消管理员授权，没有下载任何语言。", [], null);
            }
            List<InstallItemResult> items = [];
            if (File.Exists(resultPath))
            {
                var text = await File.ReadAllTextAsync(resultPath).ConfigureAwait(false);
                await LogAsync(logPath, "Result " + text).ConfigureAwait(false);
                items = ParseInstallResults(text);
            }
            SystemSnapshot? after = null;
            try { after = await ReadAsync().ConfigureAwait(false); } catch { }
            if (items.Count == 0)
                return new(false, "语言安装助手没有返回结果。请检查网络后重试，或打开 Windows 语言设置手动添加。", items, after);
            int ok = items.Count(x => x.Success);
            string message = ok == items.Count ? "已下载并安装 " + ok + " 种语言。" :
                ok == 0 ? "语言安装未完成。请检查网络后重试，或打开 Windows 语言设置手动添加。" :
                "已安装 " + ok + " 种语言，" + (items.Count - ok) + " 种未完成。";
            if (ok > 0) message += "安装不会更改当前设置；切换到对应地区后，界面语言需注销后生效。";
            return new(false, message, items, after);
        }
        finally { applyGate.Release(); }
    }

    internal static List<InstallItemResult> ParseInstallResults(string text)
    {
        text = text.Trim().TrimStart('﻿');
        if (text.StartsWith('{')) text = "[" + text + "]";
        try { return JsonSerializer.Deserialize<List<InstallItemResult>>(text, JsonOptions) ?? []; }
        catch (JsonException) { return []; }
    }

    private static string MissingUiMessage(Profile profile, SystemSnapshot snapshot) =>
        snapshot.SingleLanguageEdition
            ? "此 Windows 版本（家庭单语言版）不能添加显示语言，界面语言保持不变。"
            : "尚未安装" + LanguageName(profile.UiLanguage) + "显示语言，界面语言保持不变；可在“环境检测”中一键下载。";

    internal static string LanguageName(string tag) => Presets.Normalize(tag) switch
    {
        "zh-cn" => "简体中文",
        "en-us" => "英语(美国)",
        "ja-jp" => "日语",
        "ko-kr" => "韩语",
        "zh-tw" => "繁体中文",
        "zh-hk" => "繁体中文(香港)",
        "es-es" => "西班牙语",
        _ => tag
    };

    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNameCaseInsensitive = true };
    private static string FriendlyError(string text)
    {
        var first = text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? "未知错误。";
        return first.Length > 240 ? first[..240] + "…" : first;
    }
    private static string PendingMessage(SystemSnapshot snapshot) =>
        (snapshot.RequiresSignOut ? "Windows 界面语言需保存工作并注销后生效。" : "") +
        (snapshot.RequiresRestart ? "非 Unicode 程序语言需重启后生效。" : "");
    private static Task LogAsync(string path, string text) => File.AppendAllTextAsync(path,
        DateTime.Now.ToString("O") + " " + text + Environment.NewLine, Encoding.UTF8);

    internal sealed class OperationReply
    {
        public bool Success { get; set; }
        public string Message { get; set; } = "";
    }
    private sealed record PendingSystemMarker(string BootTime, Preset Preset, bool IncludeUi = true);

    private static string PsArray(IEnumerable<string> values) => "@(" + string.Join(", ", values.Select(PowerShellRunner.Quote)) + ")";

    /// <summary>Tag normalisation shared by the PowerShell scripts; mirrors Presets.Normalize.</summary>
    internal const string NormalizeFunction = """
        function ConvertTo-RegionTag([string]$tag) {
            switch (([string]$tag).Trim().ToLowerInvariant()) {
                'zh-hans-cn' { 'zh-cn' } 'zh-hans' { 'zh-cn' }
                'zh-hant-tw' { 'zh-tw' } 'zh-hant' { 'zh-tw' }
                'zh-hant-hk' { 'zh-hk' }
                'ja' { 'ja-jp' } 'ko' { 'ko-kr' }
                default { ([string]$tag).Trim().ToLowerInvariant() }
            }
        }
        """;

    internal static string ReadScript => NormalizeFunction + "\r\n" +
        "$presetLanguages = " + PsArray(Presets.Profiles.Select(p => p.Language).Distinct()) + "\r\n" + """
        $intl = Get-ItemProperty -LiteralPath 'HKCU:\Control Panel\International'
        $desktop = Get-ItemProperty -LiteralPath 'HKCU:\Control Panel\Desktop'
        $languageList = Get-WinUserLanguageList
        $languageTags = @(foreach ($language in $languageList) { [string]$language.LanguageTag })
        $uiOverride = Get-WinUILanguageOverride
        $ui = if ($null -ne $uiOverride) { $uiOverride.Name } else { [string]$languageTags[0] }
        $activeUiValues = @($desktop.PreferredUILanguages | Where-Object { -not [string]::IsNullOrWhiteSpace([string]$_) })
        $pendingUiValues = @($desktop.PreferredUILanguagesPending | Where-Object { -not [string]::IsNullOrWhiteSpace([string]$_) })
        # Empty when Windows keeps no preference list; the program then asks Windows directly.
        $activeUi = if ($activeUiValues.Count -gt 0) { [string]$activeUiValues[0] } else { '' }
        $pendingUi = if ($pendingUiValues.Count -gt 0) { [string]$pendingUiValues[0] } else { '' }
        $inputOverride = Get-WinDefaultInputMethodOverride
        $inputTip = if ($null -ne $inputOverride) { [string]$inputOverride.InputMethodTip } else { [string]$languageList[0].InputMethodTips[0] }
        $nls = Get-ItemProperty -LiteralPath 'HKLM:\SYSTEM\CurrentControlSet\Control\Nls\Language'
        $codePages = Get-ItemProperty -LiteralPath 'HKLM:\SYSTEM\CurrentControlSet\Control\Nls\CodePage'
        $configuredLocale = [Globalization.CultureInfo]::GetCultureInfo([Convert]::ToInt32([string]$nls.Default, 16)).Name
        $warnings = New-Object 'System.Collections.Generic.List[string]'

        # Display languages: language packs reported by Windows, plus the MUI registry list.
        $installed = New-Object 'System.Collections.Generic.List[string]'
        $features = [ordered]@{}
        $installAvailable = [bool](Get-Command Install-Language -ErrorAction SilentlyContinue)
        if (Get-Command Get-InstalledLanguage -ErrorAction SilentlyContinue) {
            try {
                foreach ($installedLanguage in @(Get-InstalledLanguage)) {
                    $id = [string]$installedLanguage.LanguageId
                    if (-not $id) { continue }
                    $packs = if ($installedLanguage.PSObject.Properties['LanguagePacks']) { [string]$installedLanguage.LanguagePacks } else { 'unknown' }
                    if ($installedLanguage.PSObject.Properties['LanguageFeatures']) { $features[$id] = [string]$installedLanguage.LanguageFeatures }
                    if ($packs -and $packs -ne 'None' -and $packs -ne '0') { $installed.Add($id) }
                }
            } catch { $warnings.Add('无法读取 Windows 已安装语言列表。') }
        }
        $muiPath = 'HKLM:\SYSTEM\CurrentControlSet\Control\MUI\UILanguages'
        if (Test-Path -LiteralPath $muiPath) {
            foreach ($key in @(Get-ChildItem -LiteralPath $muiPath)) { if (-not $installed.Contains($key.PSChildName)) { $installed.Add($key.PSChildName) } }
        }
        $systemUi = if (Get-Command Get-SystemPreferredUILanguage -ErrorAction SilentlyContinue) { [string](Get-SystemPreferredUILanguage) } else { '' }
        if (-not $systemUi) { $warnings.Add('无法读取系统首选界面语言。') }

        # Windows' default keyboard / IME for each preset language. Creating the list object changes nothing.
        $defaultTips = [ordered]@{}
        foreach ($presetLanguage in $presetLanguages) {
            try {
                $candidate = New-WinUserLanguageList -Language $presetLanguage
                if ($candidate.Count -gt 0 -and $candidate[0].InputMethodTips.Count -gt 0) { $defaultTips[$presetLanguage] = [string]$candidate[0].InputMethodTips[0] }
            } catch { }
        }
        $currentVersion = Get-ItemProperty -LiteralPath 'HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion'
        $snapshot = [ordered]@{
            Culture = [string]$intl.LocaleName
            UiLanguage = [string]$ui
            ActiveUiLanguage = $activeUi
            PendingUiLanguage = $pendingUi
            TimeZoneId = [string](Get-TimeZone).Id
            SystemLocale = [string]$configuredLocale
            SystemPreferredUiLanguage = $systemUi
            FirstLanguage = [string]$languageTags[0]
            InputMethod = $inputTip
            ShortDate = [string]$intl.sShortDate
            ShortTime = [string]$intl.sShortTime
            LongTime = [string]$intl.sTimeFormat
            LongDate = [string]$intl.sLongDate
            AmDesignator = [string]$intl.s1159
            PmDesignator = [string]$intl.s2359
            CurrencySymbol = [string]$intl.sCurrency
            BootTime = (Get-CimInstance Win32_OperatingSystem).LastBootUpTime.ToUniversalTime().ToString('o')
            GeoId = [int](Get-WinHomeLocation).GeoId
            ConfiguredCodePage = [int]$codePages.ACP
            Languages = @($languageTags)
            InstalledLanguages = @($installed.ToArray())
            LanguageFeatures = $features
            DefaultInputTips = $defaultTips
            EditionId = [string]$currentVersion.EditionID
            WindowsName = [string]$currentVersion.ProductName
            WindowsBuild = ([string]$currentVersion.DisplayVersion + ' ' + [string]$currentVersion.CurrentBuild).Trim()
            InstallLanguageAvailable = $installAvailable
            Warnings = @($warnings.ToArray())
        }
        Write-Output ('REGIONSWITCHER_JSON:' + ($snapshot | ConvertTo-Json -Depth 8 -Compress))
        """;

    internal static string BackupScript(string path) => $$"""
        $list = Get-WinUserLanguageList
        $list | Export-Clixml -LiteralPath {{PowerShellRunner.Quote(path + ".languages.clixml")}} -Depth 12
        $regionalKey = Get-Item -LiteralPath 'HKCU:\Control Panel\International'
        $regionalValues = [ordered]@{}
        foreach ($valueName in $regionalKey.GetValueNames()) { $regionalValues[$valueName] = $regionalKey.GetValue($valueName) }
        $regionalValues | Export-Clixml -LiteralPath {{PowerShellRunner.Quote(path + ".regional.clixml")}} -Depth 3
        Write-Output 'REGIONSWITCHER_JSON:{"Success":true,"Message":"Backup saved"}'
        """;

    internal static string UserScript(Profile profile, bool applyUi = true, string currentUi = "") => NormalizeFunction + "\r\n" + $$"""
        $culture = {{PowerShellRunner.Quote(profile.Culture)}}
        $language = {{PowerShellRunner.Quote(profile.Language)}}
        $uiLanguage = {{PowerShellRunner.Quote(profile.UiLanguage)}}
        $applyUi = {{(applyUi ? "$true" : "$false")}}
        $inputTip = {{PowerShellRunner.Quote(profile.InputMethod ?? "")}}
        $currentUi = {{PowerShellRunner.Quote(currentUi)}}
        # Modify the existing language list, preserving each object's tips and feature flags.
        $languages = Get-WinUserLanguageList
        $targetLanguage = $null
        foreach ($item in $languages) {
            if ((ConvertTo-RegionTag ([string]$item.LanguageTag)) -eq (ConvertTo-RegionTag $language)) {
                $targetLanguage = $item
                break
            }
        }
        $newList = New-WinUserLanguageList -Language $language
        if (-not $inputTip) {
            # No keyboard named for this region: use the one Windows itself assigns to the language.
            $inputTip = [string]$newList[0].InputMethodTips[0]
            if (-not $inputTip) { throw ('Windows 没有为 ' + $language + ' 提供默认键盘。') }
        }
        if ($null -eq $targetLanguage) {
            $targetLanguage = $newList[0]
        } else { [void]$languages.Remove($targetLanguage) }
        if (-not $targetLanguage.InputMethodTips.Contains($inputTip)) { $targetLanguage.InputMethodTips.Add($inputTip) }
        if (-not $applyUi -and $currentUi -and $null -eq (Get-WinUILanguageOverride)) {
            # The display language pack is missing: pin the current display language (read by
            # the program) so that moving another language to the top of the list does not change it.
            Set-WinUILanguageOverride -Language $currentUi
        }
        $languages.Insert(0, $targetLanguage)
        Set-WinUserLanguageList -LanguageList $languages -Force
        Set-Culture -CultureInfo $culture
        # The parent process can retain a cached culture after the previous switch.
        # Persist both region identifiers explicitly; a fresh process verifies them later.
        Set-ItemProperty -LiteralPath 'HKCU:\Control Panel\International' -Name LocaleName -Value $culture
        $targetCulture = New-Object Globalization.CultureInfo($culture, $false)
        Set-ItemProperty -LiteralPath 'HKCU:\Control Panel\International' -Name Locale -Value $targetCulture.LCID.ToString('x8')
        if ($applyUi) { Set-WinUILanguageOverride -Language $uiLanguage }
        Set-WinHomeLocation -GeoId {{profile.GeoId}}
        Set-WinDefaultInputMethodOverride -InputTip $inputTip
        Set-TimeZone -Id {{PowerShellRunner.Quote(profile.TimeZoneId)}}
        # Formats are written afterwards by the program itself (no compiling, no temp files).
        Write-Output 'REGIONSWITCHER_JSON:{"Success":true,"Message":"User settings saved"}'
        """;

    internal static string SystemScript(Profile profile, string resultPath, bool applyUi = true) => $$"""
        # Only machine-wide locale and preferred UI are changed in this elevated process.
        # No HKCU access here: RunAs can run under a different administrator identity.
        $resultPath = {{PowerShellRunner.Quote(resultPath)}}
        $applyUi = {{(applyUi ? "$true" : "$false")}}
        try {
            if ($applyUi -and -not (Get-Command Set-SystemPreferredUILanguage -ErrorAction SilentlyContinue)) {
                throw 'This Windows version does not support system preferred UI language.'
            }
            Set-WinSystemLocale -SystemLocale {{PowerShellRunner.Quote(profile.Culture)}}
            if ($applyUi) { Set-SystemPreferredUILanguage -Language {{PowerShellRunner.Quote(profile.UiLanguage)}} }
            @{Success=$true; Message='System settings saved'} | ConvertTo-Json -Compress | Set-Content -LiteralPath $resultPath -Encoding UTF8
            exit 0
        } catch {
            @{Success=$false; Message=$_.Exception.Message} | ConvertTo-Json -Compress | Set-Content -LiteralPath $resultPath -Encoding UTF8
            exit 1
        }
        """;

    /// <summary>
    /// Elevated: installs each language with Windows' own Install-Language (language pack plus
    /// keyboard / basic typing features, downloaded from Microsoft). It changes no setting:
    /// -CopyToSettings is deliberately not used.
    /// </summary>
    internal static string InstallScript(IEnumerable<string> languages, string resultPath) => $$"""
        $resultPath = {{PowerShellRunner.Quote(resultPath)}}
        $languages = {{PsArray(languages)}}
        $results = New-Object 'System.Collections.Generic.List[object]'
        foreach ($language in $languages) {
            try {
                if (-not (Get-Command Install-Language -ErrorAction SilentlyContinue)) {
                    throw '此 Windows 版本没有 Install-Language 命令，请在 Windows 设置中添加语言。'
                }
                Install-Language -Language $language -ErrorAction Stop | Out-Null
                $results.Add([ordered]@{Language=$language; Success=$true; Message='Installed'})
            } catch {
                $results.Add([ordered]@{Language=$language; Success=$false; Message=[string]$_.Exception.Message})
            }
            # Save after each language so finished downloads are reported even if a later one stops.
            ConvertTo-Json -InputObject @($results.ToArray()) -Depth 4 -Compress | Set-Content -LiteralPath $resultPath -Encoding UTF8
        }
        exit 0
        """;
}
