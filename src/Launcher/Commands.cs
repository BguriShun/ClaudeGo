#nullable disable
// ClaudeGo - 生成 PowerShell 脚本和终端命令行
using System;
using System.Diagnostics;
using System.Text;

internal sealed class LaunchPlan
{
    public string WorkDir;
    public string ClaudePath;
    public string ProxyUrl;        // null 或空 = 不设置代理
    public bool UseWindowsTerminal;
    public string WtPath;
    public string WtProfile;
    public string PowerShellPath;
}

internal static class Commands
{
    // PowerShell 单引号字符串。注意 PowerShell 把中文排版里的 ‘ ’ ‚ ‛ 也当成单引号，要一起加倍。
    public static string PsQuote(string s)
    {
        StringBuilder b = new StringBuilder("'");
        foreach (char c in s ?? "")
        {
            b.Append(c);
            if (c == '\'' || c == '‘' || c == '’' || c == '‚' || c == '‛') b.Append(c);
        }
        b.Append('\'');
        return b.ToString();
    }

    // 按 Windows 命令行规则给一个参数加引号（处理空格、引号和结尾的反斜杠）
    public static string QuoteArg(string arg)
    {
        if (arg == null) arg = "";
        if (arg.Length > 0 && arg.IndexOfAny(new char[] { ' ', '\t', '"', '\n', '\v' }) < 0) return arg;
        StringBuilder b = new StringBuilder("\"");
        int backslashes = 0;
        foreach (char c in arg)
        {
            if (c == '\\')
            {
                backslashes++;
                continue;
            }
            if (c == '"')
            {
                b.Append('\\', backslashes * 2 + 1);
                b.Append('"');
            }
            else
            {
                b.Append('\\', backslashes);
                b.Append(c);
            }
            backslashes = 0;
        }
        b.Append('\\', backslashes * 2);
        b.Append('"');
        return b.ToString();
    }

    // Windows Terminal 把 ; 当成“分隔多条命令”，路径里的 ; 要写成 \;
    public static string WtArg(string arg)
    {
        return QuoteArg((arg ?? "").Replace(";", "\\;"));
    }

    public static string Encode(string script)
    {
        return Convert.ToBase64String(Encoding.Unicode.GetBytes(script));
    }

    public static string SessionScript(LaunchPlan p, bool diagnostic, string reportPath)
    {
        StringBuilder s = new StringBuilder();
        s.Append("$ErrorActionPreference='Stop';\r\n");
        s.Append("$utf8=New-Object System.Text.UTF8Encoding($false);\r\n");
        s.Append("try{[Console]::InputEncoding=$utf8}catch{};\r\n");
        s.Append("try{[Console]::OutputEncoding=$utf8}catch{};\r\n");
        s.Append("$OutputEncoding=$utf8;\r\n");
        s.Append("try{$Host.UI.RawUI.WindowTitle='Claude Code'}catch{};\r\n");
        s.Append("$env:LANG='C.UTF-8';\r\n");
        s.Append("$env:LC_ALL='C.UTF-8';\r\n");
        s.Append("$env:TERM='xterm-256color';\r\n");
        s.Append("$env:COLORTERM='truecolor';\r\n");
        s.Append("Remove-Item Env:NO_COLOR -ErrorAction SilentlyContinue;\r\n");
        if (!string.IsNullOrEmpty(p.ProxyUrl))
        {
            string q = PsQuote(p.ProxyUrl);
            s.Append("$env:HTTP_PROXY=" + q + ";\r\n");
            s.Append("$env:HTTPS_PROXY=" + q + ";\r\n");
            s.Append("$env:ALL_PROXY=" + q + ";\r\n");
            s.Append("$env:NO_PROXY='localhost,127.0.0.1,::1';\r\n");
        }
        s.Append("Set-Location -LiteralPath " + PsQuote(p.WorkDir) + ";\r\n");

        string claude = PsQuote(p.ClaudePath);
        if (!diagnostic)
        {
            s.Append("& " + claude + ";\r\n");
            return s.ToString();
        }
        s.Append("$sample='中文测试 ▐▛███▜▌ ┌─┐ ⠋⠙⠹';\r\n");
        s.Append("$version=(& " + claude + " --version | Out-String).Trim();\r\n");
        s.Append("$probeExit=$LASTEXITCODE;\r\n");
        s.Append("$r=[ordered]@{version=$version;exitCode=$probeExit;inputCodePage=[Console]::InputEncoding.CodePage;outputCodePage=[Console]::OutputEncoding.CodePage;LANG=$env:LANG;LC_ALL=$env:LC_ALL;TERM=$env:TERM;COLORTERM=$env:COLORTERM;HTTPS_PROXY=$env:HTTPS_PROXY;workingDirectory=(Get-Location).Path;unicodeSample=$sample;windowsTerminalSession=$env:WT_SESSION};\r\n");
        if (reportPath != null)
        {
            s.Append("[IO.File]::WriteAllText(" + PsQuote(reportPath) + ",($r | ConvertTo-Json -Depth 3),$utf8);\r\n");
        }
        s.Append("$r | ConvertTo-Json -Depth 3; exit $probeExit;\r\n");
        return s.ToString();
    }

    static string PowerShellArgs(string encoded, bool keepOpen, bool hidden)
    {
        return "-NoLogo -NoProfile " + (hidden ? "-NonInteractive " : "") + "-ExecutionPolicy Bypass " + (keepOpen ? "-NoExit " : "") + "-EncodedCommand " + encoded;
    }

    public static string WindowsTerminalArgs(LaunchPlan p, bool diagnostic, string reportPath)
    {
        string encoded = Encode(SessionScript(p, diagnostic, reportPath));
        StringBuilder a = new StringBuilder("-w new new-tab");
        if (!string.IsNullOrEmpty(p.WtProfile)) a.Append(" --profile " + WtArg(p.WtProfile));
        a.Append(" --title \"Claude Code\"");
        a.Append(" --startingDirectory " + WtArg(p.WorkDir));
        a.Append(" " + WtArg(p.PowerShellPath));
        a.Append(" " + PowerShellArgs(encoded, !diagnostic, false));
        return a.ToString();
    }

    // 打开终端窗口（Windows Terminal 或普通 PowerShell 窗口）
    public static ProcessStartInfo TerminalCommand(LaunchPlan p, bool diagnostic, string reportPath)
    {
        ProcessStartInfo info;
        if (p.UseWindowsTerminal)
        {
            info = new ProcessStartInfo(p.WtPath, WindowsTerminalArgs(p, diagnostic, reportPath));
        }
        else
        {
            string encoded = Encode(SessionScript(p, diagnostic, reportPath));
            info = new ProcessStartInfo(p.PowerShellPath, PowerShellArgs(encoded, !diagnostic, false));
        }
        info.WorkingDirectory = p.WorkDir;
        info.UseShellExecute = true;
        return info;
    }

    // 不弹窗口地跑一次（诊断用）
    public static ProcessStartInfo HiddenCommand(LaunchPlan p)
    {
        string encoded = Encode(SessionScript(p, true, null));
        ProcessStartInfo info = new ProcessStartInfo(p.PowerShellPath, PowerShellArgs(encoded, false, true));
        info.WorkingDirectory = p.WorkDir;
        info.UseShellExecute = false;
        info.CreateNoWindow = true;
        return info;
    }
}
