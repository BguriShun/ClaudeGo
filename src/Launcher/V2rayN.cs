#nullable disable
// ClaudeGo - v2rayN 检查（硬性要求：v2rayN 必须开着 TUN 和全局路由，否则不启动）
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

internal sealed class V2rayNCheck
{
    public bool Passed;
    public string Message = "";
    public string ProxyUrl;   // 通过时：v2rayN 的本地代理，例如 http://127.0.0.1:10808
    public string Output = "";
}

internal static class V2rayN
{
    // 是不是 v2rayN 的文件夹
    public static bool IsInstallDir(string dir)
    {
        if (!Detect.DirExists(dir)) return false;
        return Detect.FileExists(Path.Combine(dir, "v2rayN.exe"))
            || Detect.FileExists(Path.Combine(dir, "guiConfigs\\guiNConfig.json"));
    }

    // 找 v2rayN 装在哪：设置里选的 > 正在运行的 v2rayN / sing-box > 常见位置
    public static string Find(string saved)
    {
        string s = (saved ?? "").Trim().Trim('"');
        if (IsInstallDir(s)) return s;

        foreach (string exe in RunningExePaths("v2rayN"))
        {
            string dir = Path.GetDirectoryName(exe);
            if (IsInstallDir(dir)) return dir;
        }
        // sing-box 一般在 v2rayN\bin\sing_box\sing-box.exe，往上找几层
        foreach (string exe in RunningExePaths("sing-box"))
        {
            string dir = Path.GetDirectoryName(exe);
            for (int i = 0; i < 4 && !string.IsNullOrEmpty(dir); i++)
            {
                if (IsInstallDir(dir)) return dir;
                dir = Path.GetDirectoryName(dir);
            }
        }

        foreach (string dir in CommonDirs())
        {
            if (IsInstallDir(dir)) return dir;
        }
        return null;
    }

    static IEnumerable<string> CommonDirs()
    {
        List<string> roots = new List<string>();
        try
        {
            foreach (DriveInfo d in DriveInfo.GetDrives())
            {
                try
                {
                    if (d.DriveType != DriveType.Fixed || !d.IsReady) continue;
                    string r = d.RootDirectory.FullName;
                    roots.Add(r);
                    roots.Add(Path.Combine(r, "Program Files"));
                    roots.Add(Path.Combine(r, "Program Files (x86)"));
                    roots.Add(Path.Combine(r, "Tools"));
                    roots.Add(Path.Combine(r, "Software"));
                    roots.Add(Path.Combine(r, "软件"));
                }
                catch { }
            }
        }
        catch { }
        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        roots.Add(Path.Combine(home, "Desktop"));
        roots.Add(Path.Combine(home, "Downloads"));
        roots.Add(Path.Combine(home, "Documents"));
        roots.Add(home);
        roots.Add(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData));
        roots.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs"));
        roots.Add(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData));

        List<string> result = new List<string>();
        foreach (string root in roots)
        {
            if (!Detect.DirExists(root)) continue;
            string direct = Path.Combine(root, "v2rayN");
            if (!result.Contains(direct)) result.Add(direct);
            try
            {
                // 例如 v2rayN-windows-64、v2rayN-With-Core，以及里面再套一层的 v2rayN
                foreach (string sub in Directory.GetDirectories(root, "v2rayN*"))
                {
                    if (!result.Contains(sub)) result.Add(sub);
                    string inner = Path.Combine(sub, "v2rayN");
                    if (!result.Contains(inner)) result.Add(inner);
                }
            }
            catch { }
        }
        return result;
    }

    // 正在运行的程序的完整路径。v2rayN 通常以管理员身份运行，普通方式读不到路径，所以用 QueryFullProcessImageName。
    static List<string> RunningExePaths(string processName)
    {
        List<string> paths = new List<string>();
        Process[] procs;
        try { procs = Process.GetProcessesByName(processName); }
        catch { return paths; }
        foreach (Process p in procs)
        {
            try
            {
                string path = ImagePath(p.Id);
                if (!string.IsNullOrEmpty(path) && !paths.Contains(path)) paths.Add(path);
            }
            catch { }
            finally { p.Dispose(); }
        }
        return paths;
    }

    const int PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern IntPtr OpenProcess(int access, bool inherit, int pid);

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool CloseHandle(IntPtr handle);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    static extern bool QueryFullProcessImageNameW(IntPtr process, int flags, StringBuilder name, ref int size);

    static string ImagePath(int pid)
    {
        if (Environment.OSVersion.Platform != PlatformID.Win32NT) return null;
        IntPtr h = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
        if (h == IntPtr.Zero) return null;
        try
        {
            StringBuilder sb = new StringBuilder(1024);
            int size = sb.Capacity;
            return QueryFullProcessImageNameW(h, 0, sb, ref size) ? sb.ToString(0, size) : null;
        }
        finally
        {
            CloseHandle(h);
        }
    }

    // ---------- 检查脚本（和原版同样的检查，只是 v2rayN 位置和端口不再写死） ----------

    public const string CheckBody = @"[Console]::OutputEncoding = New-Object System.Text.UTF8Encoding($false)
$ProgressPreference = 'SilentlyContinue'
$ErrorActionPreference = 'Stop'
try {
    $guiPath = Join-Path $install 'guiConfigs\guiNConfig.json'
    $prePath = Join-Path $install 'binConfigs\configPre.json'
    if (-not (Test-Path -LiteralPath $guiPath)) {
        throw ('在这个文件夹里没找到 v2rayN 的设置文件（guiConfigs\guiNConfig.json）：' + $install + '。请在启动器设置里重新选 v2rayN 的文件夹。')
    }
    if (-not (Test-Path -LiteralPath $prePath)) {
        throw 'v2rayN 还没有生成 TUN 运行配置。请以管理员身份启动 v2rayN，开启 TUN 和全局路由。'
    }
    $saved = Get-Content -Raw -Encoding UTF8 -LiteralPath $guiPath | ConvertFrom-Json
    $runtime = Get-Content -Raw -Encoding UTF8 -LiteralPath $prePath | ConvertFrom-Json
    if (-not $saved.TunModeItem.EnableTun -or $saved.UiItem.KeepStopped) {
        throw 'v2rayN 的 TUN 未开启或服务已停止。请以管理员身份启动 v2rayN，开启 TUN 和全局路由。'
    }
    $tun = @($runtime.inbounds | Where-Object { $_.type -eq 'tun' -and $_.auto_route })
    if ($tun.Count -ne 1 -or $runtime.route.final -ne 'proxy') {
        throw '运行配置缺少 TUN 或默认代理路由。请在 v2rayN 开启 TUN 和全局路由。'
    }
    $lastRule = @($runtime.route.rules)[-1]
    if ($lastRule.outbound -ne 'proxy' -or @($lastRule.port_range) -notcontains '0:65535') {
        throw '尚未启用全局代理路由。请在 v2rayN 选择“全局（Global）”。'
    }
    $adapter = Get-NetAdapter -Name $tun[0].interface_name -ErrorAction Stop
    if ($adapter.Status -ne 'Up') { throw 'TUN 网卡未运行。请在 v2rayN 开启 TUN。' }
    $routes = @(Get-NetRoute -AddressFamily IPv4 -InterfaceIndex $adapter.ifIndex -DestinationPrefix '0.0.0.0/0' -ErrorAction SilentlyContinue)
    if ($routes.Count -eq 0) { throw 'TUN 默认路由尚未建立。请检查 v2rayN 的管理员权限和 TUN 状态。' }
    if (-not (Get-Process -Name 'sing-box' -ErrorAction SilentlyContinue)) {
        throw 'TUN 核心 sing-box 未运行。请启动 v2rayN 服务。'
    }

    # v2rayN 自己的本地代理端口（原版写死 10808，这里从 v2rayN 的配置里读）
    $ports = @($runtime.inbounds | Where-Object { @('mixed', 'http', 'socks') -contains $_.type -and $_.listen_port } | ForEach-Object { [int]$_.listen_port })
    if ($ports.Count -eq 0) {
        $lp = 10808
        try { if ($saved.Inbound -and @($saved.Inbound)[0].LocalPort) { $lp = [int]@($saved.Inbound)[0].LocalPort } } catch {}
        $ports = @($lp, ($lp + 1))
    }
    $portText = ($ports | ForEach-Object { [string]$_ }) -join '、'

    $systemProxy = Get-ItemProperty -LiteralPath 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Internet Settings'
    if ($systemProxy.ProxyEnable -ne 1) { throw 'Windows 系统代理未开启。请在 v2rayN 开启系统代理（自动配置系统代理）。' }
    $server = [string]$systemProxy.ProxyServer
    $port = $null
    foreach ($m in [regex]::Matches($server, '(?:^|[=;])\s*(?:http://)?(?:127\.0\.0\.1|localhost):(\d+)')) {
        $p = [int]$m.Groups[1].Value
        if ($ports -contains $p) { $port = $p; break }
    }
    if (-not $port) {
        throw ('Windows 系统代理（' + $server + '）没有指向 v2rayN 的本地端口 127.0.0.1:' + $portText + '。请在 v2rayN 重新设置系统代理（自动配置系统代理）。')
    }
    $client = New-Object System.Net.Sockets.TcpClient
    try {
        $iar = $client.BeginConnect('127.0.0.1', $port, $null, $null)
        if (-not $iar.AsyncWaitHandle.WaitOne(3000) -or -not $client.Connected) { throw ('本地代理端口 ' + $port + ' 无法连接。请确认 v2rayN 正在运行。') }
    } finally { $client.Close() }
    Write-Output ('PROXY=http://127.0.0.1:' + $port)
    Write-Output '全局路由、系统代理、TUN 网卡与默认路由、代理端口检查通过。'
    exit 0
} catch {
    Write-Output $_.Exception.Message
    exit 1
}
";

    public static string CheckScript(string installDir)
    {
        return "$install = " + Commands.PsQuote(installDir) + ";\r\n" + CheckBody;
    }

    // 把脚本输出整理成结果
    public static V2rayNCheck Interpret(int exitCode, string output)
    {
        V2rayNCheck r = new V2rayNCheck();
        r.Output = output ?? "";
        StringBuilder msg = new StringBuilder();
        foreach (string raw in r.Output.Replace("\r\n", "\n").Split('\n'))
        {
            string line = raw.Trim();
            if (line.Length == 0) continue;
            if (line.StartsWith("PROXY=", StringComparison.Ordinal)) { r.ProxyUrl = line.Substring(6); continue; }
            // PowerShell's progress records (CLIXML) are not messages for the user.
            if (line.StartsWith("#< CLIXML", StringComparison.Ordinal) || line.StartsWith("<Objs", StringComparison.Ordinal)) continue;
            if (msg.Length > 0) msg.Append("\r\n");
            msg.Append(line);
        }
        r.Message = msg.ToString();
        r.Passed = exitCode == 0 && !string.IsNullOrEmpty(r.ProxyUrl);
        if (!r.Passed && r.Message.Length == 0) r.Message = "v2rayN 检查没有通过（没有返回说明）。";
        return r;
    }

    public static V2rayNCheck Run(string installDir, string powerShellPath)
    {
        string encoded = Commands.Encode(CheckScript(installDir));
        ProcessStartInfo info = new ProcessStartInfo(powerShellPath, "-NoLogo -NoProfile -NonInteractive -ExecutionPolicy Bypass -EncodedCommand " + encoded);
        ClaudeLaunch.Result res = ClaudeLaunch.RunHidden(info);
        return Interpret(res.Code, res.Output);
    }
}
