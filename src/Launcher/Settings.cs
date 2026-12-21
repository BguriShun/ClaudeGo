#nullable disable
// ClaudeGo - 设置的读取和保存
// 只用 C# 5 语法，这样 Windows 自带的 csc.exe 就能编译。
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

internal sealed class LauncherSettings
{
    public const string FileName = "ClaudeLauncher.ini";

    public string WorkDir = "";
    public string ClaudePath = "";       // 留空 = 自动查找
    public string Terminal = "auto";     // auto | wt | powershell
    public string WtPath = "";           // 留空 = 自动查找
    public string WtProfile = "";        // 留空 = 用 Windows Terminal 的默认配置
    public string V2rayNDir = "";        // 留空 = 自动查找

    // 读取时的状态（不保存）
    public bool Exists;
    public string LoadedFrom = "";

    // 测试时可以改这两个目录
#pragma warning disable 0649
    public static string ExeDirOverride;
    public static string LocalDirOverride;
#pragma warning restore 0649

    public static string ExeDir
    {
        get
        {
            if (!string.IsNullOrEmpty(ExeDirOverride)) return ExeDirOverride;
            return AppDomain.CurrentDomain.BaseDirectory;
        }
    }

    public static string LocalDir
    {
        get
        {
            if (!string.IsNullOrEmpty(LocalDirOverride)) return LocalDirOverride;
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ClaudeLauncher");
        }
    }

    public static string[] CandidateFiles()
    {
        return new string[] { Path.Combine(ExeDir, FileName), Path.Combine(LocalDir, FileName) };
    }

    public static LauncherSettings Load()
    {
        LauncherSettings s = new LauncherSettings();
        // 两个位置都有时，用最近改过的那个（程序旁边不能写时，新设置会存在 %LOCALAPPDATA%）
        List<string> files = new List<string>();
        foreach (string p in CandidateFiles()) if (File.Exists(p)) files.Add(p);
        files.Sort(delegate (string a, string b) { return File.GetLastWriteTimeUtc(b).CompareTo(File.GetLastWriteTimeUtc(a)); });
        foreach (string path in files)
        {
            try
            {
                string text = File.ReadAllText(path, Encoding.UTF8);
                s.Parse(text);
                s.Exists = true;
                s.LoadedFrom = path;
                break;
            }
            catch
            {
                // 读不了就当没有，换下一个位置
            }
        }
        return s;
    }

    public void Parse(string text)
    {
        Dictionary<string, string> map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (string raw in text.Replace("\r\n", "\n").Split('\n'))
        {
            string line = raw.Trim();
            if (line.Length == 0 || line[0] == '#' || line[0] == ';' || line[0] == '[') continue;
            int eq = line.IndexOf('=');
            if (eq <= 0) continue;
            map[line.Substring(0, eq).Trim()] = line.Substring(eq + 1).Trim();
        }
        WorkDir = Get(map, "WorkDir", WorkDir);
        ClaudePath = Get(map, "ClaudePath", ClaudePath);
        Terminal = Normalize(Get(map, "Terminal", Terminal), new string[] { "auto", "wt", "powershell" }, "auto");
        WtPath = Get(map, "WtPath", WtPath);
        WtProfile = Get(map, "WtProfile", WtProfile);
        V2rayNDir = Get(map, "V2rayNDir", V2rayNDir);
    }

    private static string Get(Dictionary<string, string> map, string key, string fallback)
    {
        string v;
        return map.TryGetValue(key, out v) ? v : fallback;
    }

    private static string Normalize(string value, string[] allowed, string fallback)
    {
        string v = (value ?? "").Trim().ToLowerInvariant();
        foreach (string a in allowed) if (a == v) return a;
        return fallback;
    }

    public string Serialize()
    {
        StringBuilder b = new StringBuilder();
        b.AppendLine("# ClaudeGo 的启动设置。可以直接用记事本改，也可以在 ClaudeGo 首页点「高级设置」。");
        b.AppendLine("# 留空的项目会自动查找。");
        b.AppendLine("[Launcher]");
        b.AppendLine("# 工作文件夹：Claude 在哪个文件夹里打开");
        b.AppendLine("WorkDir=" + Clean(WorkDir));
        b.AppendLine("# Claude 程序位置（claude.exe 或 claude.cmd），留空自动查找");
        b.AppendLine("ClaudePath=" + Clean(ClaudePath));
        b.AppendLine("# 终端：auto（有 Windows Terminal 就用，没有就用 PowerShell 窗口）、wt、powershell");
        b.AppendLine("Terminal=" + Clean(Terminal));
        b.AppendLine("# Windows Terminal 位置（wt.exe），留空自动查找");
        b.AppendLine("WtPath=" + Clean(WtPath));
        b.AppendLine("# Windows Terminal 配置的名字或编号，留空用默认配置");
        b.AppendLine("WtProfile=" + Clean(WtProfile));
        b.AppendLine("# v2rayN 文件夹（里面有 v2rayN.exe），留空自动查找。启动前会检查 v2rayN 是否开着 TUN 和全局路由，没开就不启动。");
        b.AppendLine("V2rayNDir=" + Clean(V2rayNDir));
        return b.ToString();
    }

    private static string Clean(string v)
    {
        return (v ?? "").Replace("\r", "").Replace("\n", "").Trim();
    }

    // 先存在程序旁边；那里不能写（比如放在 Program Files 里）就存到 %LOCALAPPDATA%\ClaudeLauncher。
    public string Save()
    {
        string text = Serialize();
        Exception last = null;
        foreach (string path in CandidateFiles())
        {
            try
            {
                string dir = Path.GetDirectoryName(path);
                Directory.CreateDirectory(dir);
                string tmp = path + ".tmp";
                File.WriteAllText(tmp, text, new UTF8Encoding(true));
                File.Move(tmp, path, true); // replace in one step: never left without a settings file
                LoadedFrom = path;
                Exists = true;
                return path;
            }
            catch (Exception ex)
            {
                last = ex;
            }
        }
        throw new IOException("设置保存失败：" + (last == null ? "" : last.Message));
    }

    public LauncherSettings Clone()
    {
        LauncherSettings c = (LauncherSettings)MemberwiseClone();
        return c;
    }
}
