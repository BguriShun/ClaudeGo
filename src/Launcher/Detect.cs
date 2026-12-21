#nullable disable
// ClaudeGo - 自动查找 Claude 和 Windows Terminal
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

internal static class Detect
{
    static string Env(string name)
    {
        return Environment.GetEnvironmentVariable(name) ?? "";
    }

    static string UserProfile
    {
        get { return Environment.GetFolderPath(Environment.SpecialFolder.UserProfile); }
    }

    static string LocalAppData
    {
        get { return Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData); }
    }

    static string AppData
    {
        get { return Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData); }
    }

    public static bool FileExists(string path)
    {
        if (string.IsNullOrEmpty(path)) return false;
        try { return File.Exists(path); } catch { return false; }
    }

    public static bool DirExists(string path)
    {
        if (string.IsNullOrEmpty(path)) return false;
        try { return Directory.Exists(path); } catch { return false; }
    }

    // 在 PATH 里找一个程序，按 exts 的顺序试
    public static List<string> SearchPath(string name, string[] exts)
    {
        List<string> found = new List<string>();
        foreach (string rawDir in Env("PATH").Split(';'))
        {
            string dir = rawDir.Trim().Trim('"');
            if (dir.Length == 0) continue;
            try { dir = Environment.ExpandEnvironmentVariables(dir); } catch { }
            foreach (string ext in exts)
            {
                string p;
                try { p = Path.Combine(dir, name + ext); } catch { continue; }
                if (FileExists(p) && !found.Contains(p)) found.Add(p);
            }
        }
        return found;
    }

    // 找 Claude Code。先找原生安装的 claude.exe，再找 PATH 里的，再找 npm 装的。
    public static string FindClaude()
    {
        List<string> candidates = new List<string>();
        candidates.Add(Path.Combine(UserProfile, ".local\\bin\\claude.exe"));
        candidates.AddRange(SearchPath("claude", new string[] { ".exe" }));
        candidates.Add(Path.Combine(LocalAppData, "Microsoft\\WinGet\\Links\\claude.exe"));
        candidates.AddRange(SearchPath("claude", new string[] { ".cmd", ".bat" }));
        candidates.Add(Path.Combine(AppData, "npm\\claude.cmd"));
        string npmPrefix = Env("NPM_CONFIG_PREFIX");
        if (npmPrefix.Length > 0) candidates.Add(Path.Combine(npmPrefix, "claude.cmd"));
        foreach (string c in candidates) if (FileExists(c)) return c;
        return null;
    }

    // 找 Windows Terminal（wt.exe）
    public static string FindWindowsTerminal()
    {
        List<string> candidates = new List<string>();
        candidates.Add(Path.Combine(LocalAppData, "Microsoft\\WindowsApps\\wt.exe"));
        candidates.AddRange(SearchPath("wt", new string[] { ".exe" }));
        foreach (string c in candidates) if (FileExists(c)) return c;
        return null;
    }

    /// <summary>Windows PowerShell, or the first powershell / pwsh on PATH when the usual one is missing.</summary>
    public static string PowerShellPath()
    {
        if (FileExists(WindowsPowerShell)) return WindowsPowerShell;
        List<string> ps = SearchPath("powershell", new string[] { ".exe" });
        if (ps.Count == 0) ps = SearchPath("pwsh", new string[] { ".exe" });
        return ps.Count > 0 ? ps[0] : WindowsPowerShell;
    }

    public static string WindowsPowerShell
    {
        get
        {
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "WindowsPowerShell\\v1.0\\powershell.exe");
        }
    }
}
