using System.Diagnostics;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace RegionSwitcher;

public sealed class ChromeProfileInfo
{
    public string Directory { get; set; } = "";
    public string Name { get; set; } = "";
    /// <summary>Preferred languages for web pages (intl.accept_languages).</summary>
    public string AcceptLanguages { get; set; } = "";
    public string Error { get; set; } = "";
}

public sealed class ChromeStatus
{
    public bool Installed { get; set; }
    public string UserDataDirectory { get; set; } = "";
    /// <summary>Chrome's own display language (Local State intl.app_locale); empty means it follows Windows.</summary>
    public string AppLocale { get; set; } = "";
    public List<ChromeProfileInfo> Profiles { get; set; } = [];
    public string Error { get; set; } = "";
}

public sealed record ChromeApplyResult(bool Success, string Message, string BackupDirectory);

/// <summary>
/// Reads and changes Google Chrome's language settings in the user's own Chrome data:
/// Local State (Chrome display language) and each profile's Preferences (web page languages).
/// Chrome rewrites these files while it runs, so changes are made only while Chrome is closed,
/// after a backup. No policy keys are used, so Chrome never shows "managed by your organization".
/// </summary>
public static class ChromeLanguages
{
    public static string DefaultUserDataDirectory => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Google", "Chrome", "User Data");

    /// <summary>Chrome's own display language code for a region (Chrome has no separate Hong Kong UI).</summary>
    public static string ChromeLocale(Preset preset) => preset switch
    {
        Preset.China => "zh-CN",
        Preset.UnitedStates => "en-US",
        Preset.Japan => "ja",
        Preset.Korea => "ko",
        Preset.HongKong => "zh-TW",
        Preset.Taiwan => "zh-TW",
        Preset.Spain => "es",
        _ => throw new ArgumentOutOfRangeException(nameof(preset))
    };

    /// <summary>Web page languages placed first for a region.</summary>
    public static string[] WebLanguages(Preset preset) => preset switch
    {
        Preset.China => ["zh-CN", "zh"],
        Preset.UnitedStates => ["en-US", "en"],
        Preset.Japan => ["ja"],
        Preset.Korea => ["ko"],
        Preset.HongKong => ["zh-HK", "zh-TW", "zh"],
        Preset.Taiwan => ["zh-TW", "zh"],
        Preset.Spain => ["es-ES", "es"],
        _ => throw new ArgumentOutOfRangeException(nameof(preset))
    };

    /// <summary>Puts the region's languages first and keeps the user's other languages after them.</summary>
    public static string Reorder(string? current, IEnumerable<string> first)
    {
        var result = new List<string>();
        foreach (var tag in first.Concat((current ?? "").Split(',')))
        {
            var t = tag.Trim();
            if (t.Length > 0 && !result.Contains(t, StringComparer.OrdinalIgnoreCase)) result.Add(t);
        }
        return string.Join(",", result);
    }

    public static string LocaleName(string locale) => locale.ToLowerInvariant() switch
    {
        "" => "跟随 Windows",
        "zh-cn" => "简体中文",
        "zh-tw" => "繁体中文",
        "zh-hk" => "繁体中文(香港)",
        "en-us" => "英语(美国)",
        "en" => "英语",
        "ja" => "日语",
        "ko" => "韩语",
        "es" or "es-es" => "西班牙语",
        _ => locale
    };

    public static string Describe(ChromeStatus status)
    {
        if (!status.Installed) return "Google Chrome：没有找到。";
        if (status.Error.Length > 0) return "Google Chrome：" + status.Error;
        var lines = new List<string> { "Google Chrome 界面语言：" + LocaleName(status.AppLocale) };
        foreach (var p in status.Profiles.Take(3))
            lines.Add("个人资料“" + p.Name + "”网页语言：" + (p.Error.Length > 0 ? p.Error : p.AcceptLanguages.Length > 0 ? p.AcceptLanguages : "默认"));
        if (status.Profiles.Count > 3) lines.Add("另有 " + (status.Profiles.Count - 3) + " 个个人资料。");
        if (status.Profiles.Count == 0) lines.Add("还没有个人资料（Chrome 尚未使用过）。");
        return string.Join(Environment.NewLine, lines);
    }

    private static IEnumerable<string> ExecutableCandidates()
    {
        foreach (var folder in new[] { Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolder.ProgramFilesX86, Environment.SpecialFolder.LocalApplicationData })
        {
            var root = Environment.GetFolderPath(folder);
            if (!string.IsNullOrEmpty(root)) yield return Path.Combine(root, "Google", "Chrome", "Application", "chrome.exe");
        }
    }

    public static ChromeStatus Read(string? userDataDirectory = null)
    {
        string dir = userDataDirectory ?? DefaultUserDataDirectory;
        string localStatePath = Path.Combine(dir, "Local State");
        var status = new ChromeStatus { UserDataDirectory = dir };
        status.Installed = File.Exists(localStatePath) || (userDataDirectory is null && ExecutableCandidates().Any(File.Exists));
        if (!File.Exists(localStatePath)) return status;
        try
        {
            var localState = JsonNode.Parse(File.ReadAllText(localStatePath));
            status.AppLocale = localState?["intl"]?["app_locale"]?.GetValue<string>() ?? "";
            var profiles = new List<(string Dir, string Name)>();
            if (localState?["profile"]?["info_cache"] is JsonObject cache)
                foreach (var (key, value) in cache) profiles.Add((key, value?["name"]?.GetValue<string>() ?? key));
            if (profiles.Count == 0)
                foreach (var sub in System.IO.Directory.EnumerateDirectories(dir))
                {
                    var name = Path.GetFileName(sub);
                    if ((name == "Default" || name.StartsWith("Profile ", StringComparison.Ordinal)) && File.Exists(Path.Combine(sub, "Preferences")))
                        profiles.Add((name, name));
                }
            foreach (var (profileDir, name) in profiles.OrderBy(p => p.Dir == "Default" ? 0 : 1).ThenBy(p => p.Dir, StringComparer.OrdinalIgnoreCase))
            {
                var info = new ChromeProfileInfo { Directory = profileDir, Name = name };
                string prefs = Path.Combine(dir, profileDir, "Preferences");
                try
                {
                    if (!IsSafeProfileDirectory(profileDir)) info.Error = "个人资料路径无效";
                    else if (!File.Exists(prefs)) info.Error = "没有找到设置文件";
                    else info.AcceptLanguages = JsonNode.Parse(File.ReadAllText(prefs))?["intl"]?["accept_languages"]?.GetValue<string>() ?? "";
                }
                catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException or InvalidOperationException)
                { info.Error = "无法读取设置"; }
                status.Profiles.Add(info);
            }
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException or InvalidOperationException)
        { status.Error = "无法读取 Chrome 设置：" + ex.Message; }
        return status;
    }

    private static bool IsSafeProfileDirectory(string name) =>
        name.Length > 0 && name.IndexOfAny(Path.GetInvalidFileNameChars()) < 0 && name.IndexOfAny(['/', '\\', ':']) < 0 &&
        !name.Contains("..", StringComparison.Ordinal) && name != ".";

    private static readonly JsonSerializerOptions WriteOptions = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    private static void WriteJson(string path, JsonNode node)
    {
        string temp = path + ".regionswitcher-tmp";
        File.WriteAllText(temp, node.ToJsonString(WriteOptions));
        File.Move(temp, path, overwrite: true);
    }

    /// <summary>Changes Chrome's display language and every profile's web page languages. Chrome must be closed.</summary>
    public static ChromeApplyResult Apply(Preset preset, string backupRoot, string? userDataDirectory = null)
    {
        string dir = userDataDirectory ?? DefaultUserDataDirectory;
        string localStatePath = Path.Combine(dir, "Local State");
        if (!File.Exists(localStatePath)) return new(false, "没有找到 Chrome 的设置，Chrome 语言未修改。", "");
        if (userDataDirectory is null && IsRunning()) return new(false, "Chrome 正在运行，Chrome 语言未修改。请关闭 Chrome 后再试。", "");
        string backup = Path.Combine(backupRoot, "chrome-backup-" + DateTime.Now.ToString("yyyyMMdd-HHmmss-fff"));
        var label = Presets.Get(preset).Label;
        int changed = 0; var failed = new List<string>();
        try
        {
            System.IO.Directory.CreateDirectory(backup);
            File.Copy(localStatePath, Path.Combine(backup, "Local State"));
            var status = Read(dir);
            // Back up every profile before changing any file.
            foreach (var profile in status.Profiles.Where(p => p.Error.Length == 0))
            {
                System.IO.Directory.CreateDirectory(Path.Combine(backup, profile.Directory));
                File.Copy(Path.Combine(dir, profile.Directory, "Preferences"), Path.Combine(backup, profile.Directory, "Preferences"));
            }

            var localState = JsonNode.Parse(File.ReadAllText(localStatePath)) as JsonObject
                ?? throw new InvalidOperationException("Chrome 设置格式无法识别。");
            if (localState["intl"] is not JsonObject intl) { intl = new JsonObject(); localState["intl"] = intl; }
            intl["app_locale"] = ChromeLocale(preset);
            WriteJson(localStatePath, localState);

            foreach (var profile in status.Profiles)
            {
                if (profile.Error.Length > 0) { failed.Add(profile.Name); continue; }
                try
                {
                    string prefsPath = Path.Combine(dir, profile.Directory, "Preferences");
                    var prefs = JsonNode.Parse(File.ReadAllText(prefsPath)) as JsonObject
                        ?? throw new InvalidOperationException("格式无法识别");
                    if (prefs["intl"] is not JsonObject pIntl) { pIntl = new JsonObject(); prefs["intl"] = pIntl; }
                    string value = Reorder(pIntl["accept_languages"]?.GetValue<string>(), WebLanguages(preset));
                    pIntl["accept_languages"] = value;
                    if (pIntl.ContainsKey("selected_languages")) pIntl["selected_languages"] = value;
                    WriteJson(prefsPath, prefs);
                    changed++;
                }
                catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException or InvalidOperationException)
                { failed.Add(profile.Name); }
            }
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException or InvalidOperationException)
        {
            return new(false, "Chrome 语言未能修改：" + ex.Message + " 原设置已备份。", backup);
        }
        string message = "Chrome 已改为" + label + "语言（" + changed + " 个个人资料），下次打开 Chrome 生效。";
        if (failed.Count > 0) message += "未能修改：" + string.Join("、", failed) + "。";
        return new(failed.Count == 0, message, backup);
    }

    private static Process[] ChromeProcesses()
    {
        int session = Process.GetCurrentProcess().SessionId;
        return Process.GetProcessesByName("chrome").Where(p => { try { return p.SessionId == session; } catch { return false; } }).ToArray();
    }

    public static bool IsRunning()
    {
        var processes = ChromeProcesses();
        foreach (var p in processes) p.Dispose();
        return processes.Length > 0;
    }

    /// <summary>Asks Chrome's windows to close normally, as if the user clicked X. Never force-kills.</summary>
    public static async Task<bool> CloseAsync(TimeSpan wait)
    {
        var until = DateTime.UtcNow + wait;
        while (DateTime.UtcNow < until)
        {
            var processes = ChromeProcesses();
            if (processes.Length == 0) return true;
            // One window closes per request; repeat until every window is gone.
            foreach (var p in processes)
            {
                try { if (p.MainWindowHandle != IntPtr.Zero) p.CloseMainWindow(); } catch { }
                p.Dispose();
            }
            await Task.Delay(700).ConfigureAwait(false);
        }
        return !IsRunning();
    }
}
