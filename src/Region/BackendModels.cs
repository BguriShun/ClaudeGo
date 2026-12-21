using System.Text.Json.Serialization;

namespace RegionSwitcher;

public enum Preset { China, UnitedStates, Japan, Korea, HongKong, Taiwan, Spain }

/// <summary>
/// One switchable region. Culture drives regional formats; Language is placed first in the
/// user's language list (and so decides the default keyboard); UiLanguage is the Windows
/// display language pack. Null formats or input method mean "use Windows' own default for
/// this locale", so no formats are invented for the new regions.
/// </summary>
public sealed record Profile(Preset Preset, string Label, string Subtitle, string ZoneLabel, string FormatNote,
    string Culture, string Language, string UiLanguage, string TimeZoneId, int GeoId,
    string? InputMethod, string? ShortDate, string? ShortTime, string? LongTime, int CodePage);

public sealed class LocaleDefaults
{
    public string ShortDate { get; set; } = "";
    public string ShortTime { get; set; } = "";
    public string LongTime { get; set; } = "";
    public string LongDate { get; set; } = "";
    public string Am { get; set; } = "";
    public string Pm { get; set; } = "";
    public string Currency { get; set; } = "";
}

public static class Presets
{
    public static readonly Preset[] All = Enum.GetValues<Preset>();

    public static Profile Get(Preset preset) => preset switch
    {
        Preset.China => new(preset, "中国大陆", "中国 · 简体中文", "北京时间  UTC+8", "年/月/日 · 24 小时制",
            "zh-CN", "zh-CN", "zh-CN", "China Standard Time", 45,
            "0804:{81D4E9C9-1D3B-41BC-9E6C-4B40BF79E35E}{FA550B04-5AD7-411F-A5AC-CA038EC515D7}",
            "yyyy/M/d", "HH:mm", "HH:mm:ss", 936),
        Preset.UnitedStates => new(preset, "美国", "United States · English", "洛杉矶时间 · 自动夏令时", "月/日/年 · 12 小时制",
            "en-US", "en-US", "en-US", "Pacific Standard Time", 244,
            "0409:00000409", "M/d/yyyy", "h:mm tt", "h:mm:ss tt", 1252),
        Preset.Japan => new(preset, "日本", "日本 · 日本語", "东京时间  UTC+9", "日本默认格式",
            "ja-JP", "ja-JP", "ja-JP", "Tokyo Standard Time", 122, null, null, null, null, 932),
        Preset.Korea => new(preset, "韩国", "대한민국 · 한국어", "首尔时间  UTC+9", "韩国默认格式",
            "ko-KR", "ko-KR", "ko-KR", "Korea Standard Time", 134, null, null, null, null, 949),
        // Windows has no separate Hong Kong display language; Microsoft lists zh-TW as its replacement.
        Preset.HongKong => new(preset, "香港", "香港 · 繁體中文", "香港时间  UTC+8", "香港默认格式",
            "zh-HK", "zh-HK", "zh-TW", "China Standard Time", 104, null, null, null, null, 950),
        Preset.Taiwan => new(preset, "台湾", "台灣 · 繁體中文", "台北时间  UTC+8", "台湾默认格式",
            "zh-TW", "zh-TW", "zh-TW", "Taipei Standard Time", 237, null, null, null, null, 950),
        Preset.Spain => new(preset, "西班牙", "España · Español", "马德里时间 · 自动夏令时", "西班牙默认格式",
            "es-ES", "es-ES", "es-ES", "Romance Standard Time", 217, null, null, null, null, 1252),
        _ => throw new ArgumentOutOfRangeException(nameof(preset))
    };

    public static IEnumerable<Profile> Profiles => All.Select(Get);

    /// <summary>Language tags as Windows reports them in the user language list ("ja", "zh-Hant-TW", …).</summary>
    public static string Normalize(string? value) => (value ?? "").Trim().ToLowerInvariant() switch
    {
        "zh-hans-cn" or "zh-hans" => "zh-cn",
        "zh-hant-tw" or "zh-hant" => "zh-tw",
        "zh-hant-hk" => "zh-hk",
        "ja" => "ja-jp",
        "ko" => "ko-kr",
        var other => other
    };

    public static bool LanguageEquals(string? actual, string? expected) => Normalize(actual) == Normalize(expected);

    /// <summary>Distinct language pack tags the presets need, e.g. zh-TW once for Hong Kong and Taiwan.</summary>
    public static IEnumerable<string> UiLanguages => Profiles.Select(p => p.UiLanguage).Distinct(StringComparer.OrdinalIgnoreCase);

    public static Profile? FindByGeo(int geoId) => Profiles.FirstOrDefault(p => p.GeoId == geoId);
    public static Profile? FindByZone(string zone) =>
        Profiles.FirstOrDefault(p => string.Equals(p.TimeZoneId, zone, StringComparison.OrdinalIgnoreCase));
    public static Profile? FindByLanguage(string language) =>
        Profiles.FirstOrDefault(p => LanguageEquals(p.UiLanguage, language) || LanguageEquals(p.Language, language));
}

public sealed class SystemSnapshot
{
    public string Culture { get; set; } = "";
    public string UiLanguage { get; set; } = "";
    public string ActiveUiLanguage { get; set; } = "";
    /// <summary>Display language waiting for a sign-out (PreferredUILanguagesPending), if any.</summary>
    public string PendingUiLanguage { get; set; } = "";
    public string TimeZoneId { get; set; } = "";
    public string SystemLocale { get; set; } = "";
    public string SystemPreferredUiLanguage { get; set; } = "";
    public string FirstLanguage { get; set; } = "";
    public string InputMethod { get; set; } = "";
    public string ShortDate { get; set; } = "";
    public string ShortTime { get; set; } = "";
    public string LongTime { get; set; } = "";
    public string LongDate { get; set; } = "";
    public string AmDesignator { get; set; } = "";
    public string PmDesignator { get; set; } = "";
    public string CurrencySymbol { get; set; } = "";
    public string BootTime { get; set; } = "";
    public int GeoId { get; set; }
    public int ActiveCodePage { get; set; }
    public int ConfiguredCodePage { get; set; }
    public List<string> Languages { get; set; } = [];
    /// <summary>Display languages (language packs) that are installed.</summary>
    public List<string> InstalledLanguages { get; set; } = [];
    /// <summary>Optional language features per installed language, e.g. "BasicTyping, Handwriting".</summary>
    public Dictionary<string, string> LanguageFeatures { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>Windows' default formats for each preset culture (ignoring user overrides).</summary>
    public Dictionary<string, LocaleDefaults> Defaults { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>Windows' default keyboard / IME for each preset language.</summary>
    public Dictionary<string, string> DefaultInputTips { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public string EditionId { get; set; } = "";
    public string WindowsName { get; set; } = "";
    public string WindowsBuild { get; set; } = "";
    public bool InstallLanguageAvailable { get; set; }
    public List<string> Warnings { get; set; } = [];
    public bool PendingSignOut { get; set; }
    public bool PendingSystemChange { get; set; }
    [JsonIgnore] public bool RequiresRestart => PendingSystemChange || (ActiveCodePage > 0 && ConfiguredCodePage > 0 && ActiveCodePage != ConfiguredCodePage);
    [JsonIgnore] public bool RequiresSignOut => PendingSignOut || (!string.IsNullOrWhiteSpace(UiLanguage) &&
        !string.IsNullOrWhiteSpace(ActiveUiLanguage) && !Presets.LanguageEquals(UiLanguage, ActiveUiLanguage));

    /// <summary>Windows Home Single Language and the China-only Home edition cannot add display languages.</summary>
    [JsonIgnore] public bool SingleLanguageEdition =>
        EditionId.Equals("CoreSingleLanguage", StringComparison.OrdinalIgnoreCase) ||
        EditionId.Equals("CoreCountrySpecific", StringComparison.OrdinalIgnoreCase);

    public bool IsUiInstalled(string language) => InstalledLanguages.Any(x => Presets.LanguageEquals(x, language));

    /// <summary>True, false, or null when Windows did not report language features.</summary>
    public bool? HasBasicTyping(string language)
    {
        if (LanguageFeatures.Count == 0) return null;
        var match = LanguageFeatures.FirstOrDefault(x => Presets.LanguageEquals(x.Key, language));
        return match.Key is not null && match.Value.Contains("BasicTyping", StringComparison.OrdinalIgnoreCase);
    }

    [JsonIgnore] public string CurrentPresetLabel
    {
        get
        {
            foreach (var p in Presets.Profiles) if (Matches(p.Preset, false)) return p.Label;
            foreach (var p in Presets.Profiles) if (Matches(p.Preset, false, includeUi: false)) return p.Label + "（界面语言未改）";
            return "自定义 / 混合设置";
        }
    }

    public string ExpectedInputMethod(Profile p) =>
        p.InputMethod ?? DefaultInputTips.FirstOrDefault(x => Presets.LanguageEquals(x.Key, p.Language)).Value ?? "";

    public bool Matches(Preset preset, bool full, bool includeUi = true)
    {
        var p = Presets.Get(preset);
        if (!Defaults.TryGetValue(p.Culture, out var d) || d is null) return false;
        string tip = ExpectedInputMethod(p);
        return Presets.LanguageEquals(Culture, p.Culture) &&
            (!includeUi || Presets.LanguageEquals(UiLanguage, p.UiLanguage)) &&
            Presets.LanguageEquals(FirstLanguage, p.Language) &&
            string.Equals(TimeZoneId, p.TimeZoneId, StringComparison.OrdinalIgnoreCase) && GeoId == p.GeoId &&
            tip.Length > 0 && string.Equals(InputMethod, tip, StringComparison.OrdinalIgnoreCase) &&
            ShortDate == (p.ShortDate ?? d.ShortDate) && ShortTime == (p.ShortTime ?? d.ShortTime) &&
            LongTime == (p.LongTime ?? d.LongTime) &&
            !string.IsNullOrEmpty(LongDate) && LongDate == d.LongDate &&
            AmDesignator == d.Am && PmDesignator == d.Pm && CurrencySymbol == d.Currency &&
            (!full || SystemMatches(preset, includeUi));
    }

    public bool SystemMatches(Preset preset, bool includeUi = true)
    {
        var p = Presets.Get(preset);
        return Presets.LanguageEquals(SystemLocale, p.Culture) && ConfiguredCodePage == p.CodePage &&
            (!includeUi || Presets.LanguageEquals(SystemPreferredUiLanguage, p.UiLanguage));
    }
}

public sealed record ApplyResult(bool Success, bool Cancelled, string Message,
    SystemSnapshot? Snapshot, string LogPath);

public sealed class InstallItemResult
{
    public string Language { get; set; } = "";
    public bool Success { get; set; }
    public string Message { get; set; } = "";
}

public sealed record InstallResult(bool Cancelled, string Message, List<InstallItemResult> Items, SystemSnapshot? Snapshot);
