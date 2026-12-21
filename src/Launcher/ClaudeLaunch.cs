// Claude 启动：检查设置、找到 Claude 和代理，然后在 Windows Terminal（没有就用 PowerShell 窗口）里打开 Claude Code。
// 主窗口里的「启动 Claude」按钮、托盘菜单和命令行 --claude 都走这里。
// --claude-diagnose 报告.json：不开窗口，检查一遍并把结果写进报告。
// --claude-diagnose-terminal 报告.json：开一个终端跑检查，并把结果写进报告。
#nullable disable
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows.Forms;

internal static class ClaudeLaunch
{
    internal sealed class Result
    {
        public int Code;
        public string Output;
    }

    /// <summary>
    /// Runs the whole launch: settings (on first use or when asked), the v2rayN check, an
    /// optional step before launching (switching region), then the terminal. Returns true
    /// when Claude was started. Dialogs are owned by <paramref name="owner"/> when given.
    /// </summary>
    internal static async Task<bool> RunAsync(IWin32Window owner, bool wantSettings, Func<LauncherSettings, Task<string>> beforeLaunch,
        Action<string> progress)
    {
        LastCheck = null; // never show the result of an earlier launch
        LauncherSettings s = LauncherSettings.Load();
        string message = null;
        if (!s.Exists)
        {
            ApplyFirstRunDefaults(s);
            message = "第一次在这台电脑上使用，请确认下面的设置，然后点“保存并启动”。";
            wantSettings = true;
        }

        for (int round = 0; round < 50; round++)
        {
            if (wantSettings)
            {
                SettingsChoice choice = SettingsForm.ShowDialogFor(owner, s, message);
                if (choice != SettingsChoice.SaveAndLaunch) return false;
                wantSettings = false;
                message = null;
            }

            string before = s.Serialize();
            string problem;
            LaunchPlan plan = Resolve(s, out problem);
            if (plan == null)
            {
                message = problem;
                wantSettings = true;
                continue;
            }

            // ---------- v2rayN 检查（硬性要求，没通过就不启动） ----------
            progress?.Invoke("正在检查 v2rayN…");
            string v2Dir = await Task.Run(() => V2rayN.Find(s.V2rayNDir));
            if (v2Dir == null)
            {
                message = (string.IsNullOrEmpty(s.V2rayNDir) ? "没找到 v2rayN。" : "设置里的 v2rayN 文件夹不对：" + s.V2rayNDir + "\r\n")
                    + "请先以管理员身份打开 v2rayN，再点“自动查找”；或者点“浏览”选中 v2rayN 所在的文件夹（里面有 v2rayN.exe）。";
                wantSettings = true;
                continue;
            }
            s.V2rayNDir = v2Dir;
            V2rayNCheck check = await Task.Run(() => V2rayN.Run(v2Dir, plan.PowerShellPath));
            LastCheck = check;
            if (!check.Passed)
            {
                progress?.Invoke("v2rayN 检查没通过");
                int c = ChoiceDialog.Ask(owner, "Claude 启动检查未通过",
                    "未启动 Claude。\r\n\r\n" + check.Message + "\r\n\r\nv2rayN 文件夹：" + v2Dir,
                    new string[] { "重新检查", "修改设置", "取消" });
                if (c == 0) continue;
                if (c == 1) { wantSettings = true; continue; }
                return false;
            }
            plan.ProxyUrl = check.ProxyUrl;
            string proxyNote = check.ProxyUrl + "（v2rayN：" + v2Dir + "）";

            // ---------- 启动前的步骤（切换地区） ----------
            if (beforeLaunch != null)
            {
                string stop = await beforeLaunch(s);
                if (stop != null)
                {
                    if (stop.Length == 0) return false; // the user cancelled
                    int c = ChoiceDialog.Ask(owner, "切换地区没完成", stop + "\r\n\r\n仍然启动 Claude 吗？", new string[] { "仍然启动", "取消" });
                    if (c != 0) return false;
                }
            }

            // ---------- 启动 ----------
            progress?.Invoke("正在打开终端…");
            try
            {
                Process.Start(Commands.TerminalCommand(plan, false, null));
            }
            catch (Exception ex)
            {
                int c = ChoiceDialog.Ask(owner, "启动失败",
                    "没能打开" + (plan.UseWindowsTerminal ? " Windows Terminal" : " PowerShell 窗口") + "：\r\n" + ex.Message,
                    new string[] { "修改设置", "取消" });
                if (c == 0)
                {
                    message = "上次启动失败：" + ex.Message;
                    wantSettings = true;
                    continue;
                }
                return false;
            }

            if (s.Serialize() != before)
            {
                try { s.Save(); } catch { }
            }
            WriteLog(s, plan, proxyNote);
            return true;
        }
        return false;
    }

    /// <summary>Result of the most recent v2rayN check, for the main window.</summary>
    internal static V2rayNCheck LastCheck;

    // 第一次运行时预先填好的值
    internal static void ApplyFirstRunDefaults(LauncherSettings s)
    {
        if (string.IsNullOrEmpty(s.WorkDir))
        {
            s.WorkDir = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        }
        if (string.IsNullOrEmpty(s.ClaudePath)) s.ClaudePath = Detect.FindClaude() ?? "";
    }

    // 检查工作文件夹、Claude、终端。出问题返回 null 并给出说明。
    internal static LaunchPlan Resolve(LauncherSettings s, out string problem)
    {
        problem = null;
        LaunchPlan p = new LaunchPlan();

        string dir = (s.WorkDir ?? "").Trim();
        if (dir.Length == 0) { problem = "还没选工作文件夹，请选一个。"; return null; }
        if (!Detect.DirExists(dir)) { problem = "工作文件夹不存在：" + dir + "\r\n请重新选一个。"; return null; }
        p.WorkDir = Path.GetFullPath(dir);

        string claude = (s.ClaudePath ?? "").Trim().Trim('"');
        if (!Detect.FileExists(claude))
        {
            string found = Detect.FindClaude();
            if (found == null)
            {
                problem = (claude.Length > 0 ? "设置里的 Claude 程序找不到了：" + claude + "\r\n" : "这台电脑上没找到 Claude Code。\r\n")
                    + "如果已经装了，请点“浏览”选中 claude.exe（一般在 C:\\Users\\你的用户名\\.local\\bin 里）。如果还没装，需要先装好 Claude Code。";
                return null;
            }
            claude = found;
            s.ClaudePath = found;
        }
        p.ClaudePath = claude;

        p.PowerShellPath = Detect.WindowsPowerShell; // the PATH fallback follows
        if (!Detect.FileExists(p.PowerShellPath))
        {
            List<string> ps = Detect.SearchPath("powershell", new string[] { ".exe" });
            if (ps.Count == 0) ps = Detect.SearchPath("pwsh", new string[] { ".exe" });
            if (ps.Count == 0) { problem = "这台电脑上没找到 PowerShell。"; return null; }
            p.PowerShellPath = ps[0];
        }

        string wt = null;
        if (s.Terminal != "powershell")
        {
            string saved = (s.WtPath ?? "").Trim().Trim('"');
            wt = Detect.FileExists(saved) ? saved : Detect.FindWindowsTerminal();
            if (wt == null && s.Terminal == "wt")
            {
                problem = "设置里选了 Windows Terminal，但这台电脑上没找到它。\r\n可以把终端改成“PowerShell 窗口”，或者点“浏览”选中 wt.exe。";
                return null;
            }
        }
        p.UseWindowsTerminal = wt != null;
        p.WtPath = wt;
        p.WtProfile = (s.WtProfile ?? "").Trim();
        return p;
    }

    static void WriteLog(LauncherSettings s, LaunchPlan p, string proxyNote)
    {
        try
        {
            string dir = Path.GetDirectoryName(string.IsNullOrEmpty(s.LoadedFrom) ? LauncherSettings.CandidateFiles()[0] : s.LoadedFrom);
            StringBuilder b = new StringBuilder();
            b.AppendLine("上次启动：" + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));
            b.AppendLine("工作文件夹：" + p.WorkDir);
            b.AppendLine("Claude：" + p.ClaudePath);
            b.AppendLine("终端：" + (p.UseWindowsTerminal ? "Windows Terminal " + p.WtPath + (string.IsNullOrEmpty(p.WtProfile) ? "" : "，配置 " + p.WtProfile) : "PowerShell 窗口"));
            b.AppendLine("代理：" + proxyNote);
            b.AppendLine("设置文件：" + s.LoadedFrom);
            File.WriteAllText(Path.Combine(dir, "ClaudeLauncher.log"), b.ToString(), new UTF8Encoding(true));
        }
        catch
        {
        }
    }

    // ---------- 诊断模式（不弹任何对话框） ----------

    internal static int Diagnose(string reportPath, bool inTerminal)
    {
        Dictionary<string, object> report = new Dictionary<string, object>();
        string full = reportPath;
        try { full = Path.GetFullPath(reportPath); } catch { }
        try
        {
            LauncherSettings s = LauncherSettings.Load();
            if (!s.Exists) ApplyFirstRunDefaults(s);
            report["settingsFile"] = s.LoadedFrom;
            string problem;
            LaunchPlan plan = Resolve(s, out problem);
            if (plan == null) throw new Exception(problem);
            report["workingDirectory"] = plan.WorkDir;
            report["claudePath"] = plan.ClaudePath;
            report["terminal"] = plan.UseWindowsTerminal ? plan.WtPath : plan.PowerShellPath;

            string v2Dir = V2rayN.Find(s.V2rayNDir);
            if (v2Dir == null) throw new Exception("没找到 v2rayN。请在设置里选 v2rayN 的文件夹。");
            report["v2rayNDir"] = v2Dir;
            V2rayNCheck check = V2rayN.Run(v2Dir, plan.PowerShellPath);
            report["networkChecksPassed"] = check.Passed;
            report["checkOutput"] = check.Output;
            if (!check.Passed) throw new Exception(check.Message);
            plan.ProxyUrl = check.ProxyUrl;
            report["proxy"] = plan.ProxyUrl ?? "";

            if (inTerminal)
            {
                Process.Start(Commands.TerminalCommand(plan, true, full));
                return 0;
            }
            Result r = RunHidden(Commands.HiddenCommand(plan));
            report["probeOutput"] = r.Output;
            report["probeExitCode"] = r.Code;
            SaveReport(full, report);
            return r.Code;
        }
        catch (Exception ex)
        {
            report["error"] = ex.Message;
            try { SaveReport(full, report); } catch { }
            return 1;
        }
    }

    internal static Result RunHidden(ProcessStartInfo info)
    {
        info.UseShellExecute = false;
        info.CreateNoWindow = true;
        info.RedirectStandardOutput = true;
        info.RedirectStandardError = true;
        info.StandardOutputEncoding = Encoding.UTF8;
        info.StandardErrorEncoding = Encoding.UTF8;
        StringBuilder output = new StringBuilder();
        StringBuilder errors = new StringBuilder();
        using (Process process = new Process())
        {
            process.StartInfo = info;
            process.OutputDataReceived += delegate (object sender, DataReceivedEventArgs e) { if (e.Data != null) lock (output) output.AppendLine(e.Data); };
            process.ErrorDataReceived += delegate (object sender, DataReceivedEventArgs e) { if (e.Data != null) lock (errors) errors.AppendLine(e.Data); };
            process.Start();
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();
            Result result = new Result();
            if (!process.WaitForExit(45000))
            {
                try { process.Kill(); } catch { }
                process.WaitForExit();
                result.Code = 1;
                result.Output = "检查超时，请确认 v2rayN 服务正常后重试。";
                return result;
            }
            process.WaitForExit();
            result.Code = process.ExitCode;
            result.Output = output.ToString() + errors.ToString();
            return result;
        }
    }

    static void SaveReport(string path, Dictionary<string, object> report)
    {
        File.WriteAllText(path, JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }), new UTF8Encoding(false));
    }
}
