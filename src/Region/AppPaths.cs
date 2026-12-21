using System.Security.Principal;

namespace RegionSwitcher;

/// <summary>
/// Where the program keeps logs, backups and temporary files. Every candidate folder is
/// tried for real (a test file is written and deleted), so a profile moved to another drive,
/// a TEMP variable that points to a missing folder, or a path with spaces or Chinese
/// characters never stops the program.
/// </summary>
internal static class AppPaths
{
    private static readonly Lazy<string> data = new(FindDataDirectory);
    private static readonly Lazy<string> temp = new(FindTempDirectory);

    /// <summary>Logs, backups and result files. Any writable folder works here.</summary>
    public static string DataDirectory => data.Value;

    /// <summary>
    /// Temporary folder handed to Windows PowerShell as TEMP/TMP. A path with only ASCII
    /// characters is preferred, because some older Windows tools still fail on other characters
    /// when the system code page cannot represent them.
    /// </summary>
    public static string TempDirectory => temp.Value;

    private static string LocalAppData => SafeFolder(Environment.SpecialFolder.LocalApplicationData);
    private static string ProgramData => SafeFolder(Environment.SpecialFolder.CommonApplicationData);
    private static string ExeDirectory
    {
        get
        {
            try { return Path.GetDirectoryName(Environment.ProcessPath) ?? AppContext.BaseDirectory; }
            catch { return AppContext.BaseDirectory; }
        }
    }

    private static string FindDataDirectory() => FirstWritable([
            Combine(LocalAppData, "RegionSwitcher"),
            Combine(ExeDirectory, "RegionSwitcher-data"),
            Combine(SafeTempPath(), "RegionSwitcher")
        ], preferAscii: false)
        ?? Combine(LocalAppData, "RegionSwitcher");

    private static string FindTempDirectory()
    {
        string user = "user";
        try { user = WindowsIdentity.GetCurrent().User?.Value ?? user; } catch { }
        return FirstWritable([
                Combine(DataDirectory, "temp"),
                Combine(ProgramData, "RegionSwitcher", "temp", user),
                Combine(ExeDirectory, "RegionSwitcher-data", "temp"),
                SafeTempPath()
            ], preferAscii: true)
            ?? SafeTempPath();
    }

    /// <summary>First folder that can really be written to; with preferAscii, ASCII-only paths win.</summary>
    internal static string? FirstWritable(IEnumerable<string?> candidates, bool preferAscii)
    {
        var list = candidates.Where(c => !string.IsNullOrWhiteSpace(c)).Select(c => c!).ToList();
        if (preferAscii)
            foreach (var candidate in list)
                if (IsAscii(candidate) && IsWritable(candidate)) return candidate;
        foreach (var candidate in list)
            if (IsWritable(candidate)) return candidate;
        return null;
    }

    internal static bool IsAscii(string value) => value.All(c => c < 128);

    internal static bool IsWritable(string directory)
    {
        try
        {
            Directory.CreateDirectory(directory);
            string probe = Path.Combine(directory, ".write-test-" + Guid.NewGuid().ToString("N"));
            File.WriteAllText(probe, "ok");
            File.Delete(probe);
            return true;
        }
        catch { return false; }
    }

    private static string Combine(string root, params string[] parts) =>
        string.IsNullOrWhiteSpace(root) ? "" : Path.Combine([root, .. parts]);

    private static string SafeFolder(Environment.SpecialFolder folder)
    {
        try { return Environment.GetFolderPath(folder); } catch { return ""; }
    }

    private static string SafeTempPath()
    {
        try { return Path.GetTempPath(); } catch { return ""; }
    }
}
