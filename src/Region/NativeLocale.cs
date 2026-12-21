using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using Microsoft.Win32;

namespace RegionSwitcher;

/// <summary>
/// Windows locale calls made straight from this program. Earlier versions compiled these
/// in Windows PowerShell with Add-Type, which writes a DLL into the temp folder and fails
/// when that folder is missing or its path cannot be handled (for example a path with
/// Chinese characters after the system locale was changed). Nothing here writes temp files.
/// </summary>
internal static class NativeLocale
{
    private const uint NoUserOverride = 0x80000000;
    private const uint UserDefault = 0x0400;

    [DllImport("kernel32.dll")] private static extern uint GetACP();
    [DllImport("kernel32.dll")] private static extern ushort GetUserDefaultUILanguage();
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern int GetLocaleInfoEx(string locale, uint type, StringBuilder value, int size);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, EntryPoint = "SetLocaleInfoW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetLocaleInfo(uint locale, uint type, string value);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true, EntryPoint = "SendMessageTimeoutW")]
    private static extern IntPtr SendMessageTimeout(IntPtr window, uint message, IntPtr wParam, string lParam,
        uint flags, uint timeout, out UIntPtr result);

    public static int ActiveCodePage() => (int)GetACP();

    public static string UserUiLanguage()
    {
        try { return CultureInfo.GetCultureInfo(GetUserDefaultUILanguage()).Name; }
        catch (CultureNotFoundException) { return ""; }
    }

    /// <summary>Windows' own value for a locale, ignoring the user's customisations.</summary>
    public static string DefaultValue(string culture, uint type)
    {
        var buffer = new StringBuilder(512);
        if (GetLocaleInfoEx(culture, type | NoUserOverride, buffer, buffer.Capacity) == 0)
            throw new Win32Exception(Marshal.GetLastWin32Error());
        return buffer.ToString();
    }

    public static LocaleDefaults Defaults(string culture) => new()
    {
        ShortDate = DefaultValue(culture, 0x1F),
        ShortTime = DefaultValue(culture, 0x79),
        LongTime = DefaultValue(culture, 0x1003),
        LongDate = DefaultValue(culture, 0x20),
        Am = DefaultValue(culture, 0x28),
        Pm = DefaultValue(culture, 0x29),
        Currency = DefaultValue(culture, 0x14)
    };

    /// <summary>Formats to write after the language list, region and time zone have changed.</summary>
    internal sealed record FormatPlan(string Culture, string? ShortDate, string? ShortTime, string? LongTime);

    // Set-Culture can keep old custom formats; these are reset to the target locale's defaults.
    private static readonly uint[] DefaultTypes =
        [0x0C, 0x0D, 0x0E, 0x0F, 0x10, 0x11, 0x12, 0x14, 0x16, 0x17, 0x18, 0x19, 0x1B, 0x1C, 0x20, 0x28, 0x29, 0x50, 0x51, 0x100C];

    public static void ApplyFormats(FormatPlan plan)
    {
        foreach (uint type in DefaultTypes) SetUser(type, DefaultValue(plan.Culture, type));
        using (var key = Registry.CurrentUser.CreateSubKey(@"Control Panel\International", true))
        {
            key.SetValue("sCountry", DefaultValue(plan.Culture, 0x6), RegistryValueKind.String);
            key.SetValue("iCountry", DefaultValue(plan.Culture, 0x5), RegistryValueKind.String);
            key.SetValue("sLanguage", DefaultValue(plan.Culture, 0x3), RegistryValueKind.String);
        }
        // Empty values mean: use this locale's own Windows default.
        SetUser(0x1F, string.IsNullOrEmpty(plan.ShortDate) ? DefaultValue(plan.Culture, 0x1F) : plan.ShortDate);
        SetUser(0x79, string.IsNullOrEmpty(plan.ShortTime) ? DefaultValue(plan.Culture, 0x79) : plan.ShortTime);
        SetUser(0x1003, string.IsNullOrEmpty(plan.LongTime) ? DefaultValue(plan.Culture, 0x1003) : plan.LongTime);
        // Tell open programs (taskbar clock, Explorer) that regional settings changed.
        SendMessageTimeout(new IntPtr(0xffff), 0x1A, IntPtr.Zero, "intl", 2, 2000, out _);
    }

    private static void SetUser(uint type, string value)
    {
        if (!SetLocaleInfo(UserDefault, type, value))
            throw new InvalidOperationException(string.Format(CultureInfo.InvariantCulture, "区域格式写入失败，项目 0x{0:X}：{1}",
                type, new Win32Exception(Marshal.GetLastWin32Error()).Message));
    }

    internal const string HelperArgument = "--set-formats";

    /// <summary>
    /// Writes the formats in a fresh copy of this program. A new process reads the user locale
    /// that PowerShell has just saved, as the earlier PowerShell version did; the main window's
    /// process may still hold the previous locale in memory. Falls back to this process if the
    /// helper cannot start.
    /// </summary>
    public static async Task<(bool Success, string Message)> ApplyFormatsAsync(FormatPlan plan, string resultPath)
    {
        string? exe = Environment.ProcessPath;
        string encoded = Convert.ToBase64String(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(plan)));
        if (!string.IsNullOrEmpty(exe) && File.Exists(exe) &&
            string.Equals(Path.GetFileNameWithoutExtension(exe), "RegionSwitcher", StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                var info = new ProcessStartInfo(exe) { UseShellExecute = false, CreateNoWindow = true };
                // ArgumentList passes each argument as Unicode, so any folder name works.
                info.ArgumentList.Add(HelperArgument);
                info.ArgumentList.Add(encoded);
                info.ArgumentList.Add(resultPath);
                info.Environment["TEMP"] = AppPaths.TempDirectory;
                info.Environment["TMP"] = AppPaths.TempDirectory;
                using var process = Process.Start(info) ?? throw new InvalidOperationException("无法启动格式助手。");
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
                try { await process.WaitForExitAsync(timeout.Token).ConfigureAwait(false); }
                catch (OperationCanceledException)
                {
                    try { process.Kill(); } catch { }
                    return (false, "写入区域格式超时。");
                }
                if (File.Exists(resultPath))
                {
                    var reply = JsonSerializer.Deserialize<LocaleService.OperationReply>(
                        await File.ReadAllTextAsync(resultPath).ConfigureAwait(false),
                        new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
                    if (reply is not null) return (reply.Success, reply.Message);
                }
                // No result: the helper could not run here, so write the formats in this process.
            }
            catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or IOException) { }
        }
        try
        {
            ApplyFormats(plan);
            return (true, "Formats saved");
        }
        catch (Exception ex) { return (false, ex.Message); }
    }

    /// <summary>Entry point for "RegionSwitcher.exe --set-formats &lt;plan&gt; &lt;result file&gt;".</summary>
    public static int RunHelper(string encodedPlan, string resultPath)
    {
        LocaleService.OperationReply reply;
        try
        {
            var plan = JsonSerializer.Deserialize<FormatPlan>(Encoding.UTF8.GetString(Convert.FromBase64String(encodedPlan)))
                ?? throw new InvalidOperationException("格式参数无效。");
            CultureInfo.GetCultureInfo(plan.Culture);
            ApplyFormats(plan);
            reply = new() { Success = true, Message = "Formats saved" };
        }
        catch (Exception ex) { reply = new() { Success = false, Message = ex.Message }; }
        try { File.WriteAllText(resultPath, JsonSerializer.Serialize(reply), new UTF8Encoding(false)); } catch { return 2; }
        return reply.Success ? 0 : 1;
    }
}
