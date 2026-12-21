using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Xml.Linq;

namespace RegionSwitcher;

internal sealed record ScriptResult(int ExitCode, string Output, string Error);

internal sealed class PowerShellRunner
{
    internal const string JsonMarker = "REGIONSWITCHER_JSON:";
    internal static string Executable => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System),
        "WindowsPowerShell", "v1.0", "powershell.exe");

    internal static string Preamble => """
        $ErrorActionPreference = 'Stop'
        $ProgressPreference = 'SilentlyContinue'
        $WarningPreference = 'SilentlyContinue'
        $InformationPreference = 'SilentlyContinue'
        [Console]::OutputEncoding = New-Object System.Text.UTF8Encoding($false)
        [Console]::InputEncoding = New-Object System.Text.UTF8Encoding($false)
        $OutputEncoding = [Console]::OutputEncoding
        """ + "\r\n" + TempLines(AppPaths.TempDirectory);

    /// <summary>
    /// Points TEMP/TMP at a folder that is known to be writable (an ASCII-only path where one
    /// exists), in case anything in Windows PowerShell needs a temp file. The scripts themselves
    /// no longer compile code, so they work with any user or temp folder name.
    /// </summary>
    internal static string TempLines(string folder) => $$"""
        try {
            $regionSwitcherTemp = {{Quote(folder)}}
            [void][IO.Directory]::CreateDirectory($regionSwitcherTemp)
            $env:TEMP = $regionSwitcherTemp
            $env:TMP = $regionSwitcherTemp
        } catch { }
        """;

    /// <summary>
    /// Reads the script from standard input as Base64 of UTF-8 text. Base64 is plain ASCII, so
    /// folder names with Chinese characters or other non-ASCII text in a script arrive intact
    /// whatever code page the console uses.
    /// </summary>
    internal const string StdinBootstrap =
        "& ([ScriptBlock]::Create([Text.Encoding]::UTF8.GetString([Convert]::FromBase64String([Console]::In.ReadToEnd().Trim()))))";

    internal static string EncodeForStdin(string script) => Convert.ToBase64String(new UTF8Encoding(false).GetBytes(script));

    internal static string Encode(string script) => Convert.ToBase64String(Encoding.Unicode.GetBytes(script));
    /// <summary>Single-quoted PowerShell literal. PowerShell also ends strings at ‘ ’ ‚ ‛, so those are doubled too.</summary>
    internal static string Quote(string value)
    {
        var b = new System.Text.StringBuilder("'");
        foreach (char c in value)
        {
            b.Append(c);
            if (c is '\'' or '‘' or '’' or '‚' or '‛') b.Append(c);
        }
        return b.Append('\'').ToString();
    }

    internal async Task<ScriptResult> RunAsync(string script, int timeoutSeconds = 90)
    {
        using var process = new Process
        {
            StartInfo = new ProcessStartInfo
            {
                FileName = Executable,
                Arguments = "-NoLogo -NoProfile -NonInteractive -ExecutionPolicy Bypass -EncodedCommand " +
                    Encode(Preamble + "\r\n" + StdinBootstrap),
                UseShellExecute = false,
                CreateNoWindow = true,
                WindowStyle = ProcessWindowStyle.Hidden,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                RedirectStandardInput = true,
                StandardInputEncoding = new ASCIIEncoding(),
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8
            }
        };
        process.StartInfo.Environment["TEMP"] = AppPaths.TempDirectory;
        process.StartInfo.Environment["TMP"] = AppPaths.TempDirectory;
        process.Start();
        Task<string> stdout = process.StandardOutput.ReadToEndAsync();
        Task<string> stderr = process.StandardError.ReadToEndAsync();
        await process.StandardInput.WriteAsync(EncodeForStdin(script)).ConfigureAwait(false);
        process.StandardInput.Close();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(timeoutSeconds));
        try { await process.WaitForExitAsync(timeout.Token).ConfigureAwait(false); }
        catch (OperationCanceledException)
        {
            try { process.Kill(entireProcessTree: true); } catch { }
            throw new TimeoutException("读取或修改系统设置超时。请查看日志后重试。");
        }
        return new(process.ExitCode, await stdout.ConfigureAwait(false), CleanError(await stderr.ConfigureAwait(false)));
    }

    internal async Task<T> RunJsonAsync<T>(string script)
    {
        var result = await RunAsync(script).ConfigureAwait(false);
        if (result.ExitCode != 0)
            throw new InvalidOperationException(string.IsNullOrWhiteSpace(result.Error) ? "PowerShell 执行失败，退出码 " + result.ExitCode : result.Error);
        return DeserializeJson<T>(result.Output);
    }

    internal static T DeserializeJson<T>(string output)
    {
        string[] lines = output.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries);
        for (var i = lines.Length - 1; i >= 0; --i)
        {
            string candidate = lines[i].Trim().TrimStart('\uFEFF');
            int marker = candidate.IndexOf(JsonMarker, StringComparison.Ordinal);
            if (marker >= 0) candidate = candidate[(marker + JsonMarker.Length)..].Trim();
            if (!candidate.StartsWith('{') && !candidate.StartsWith('[')) continue;
            try
            {
                var data = JsonSerializer.Deserialize<T>(candidate, new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
                if (data is not null) return data;
            }
            catch (JsonException) { }
        }
        throw new InvalidOperationException("系统检测未返回有效数据。请查看日志后重试。");
    }

    internal static string CleanError(string value)
    {
        int index = value.IndexOf("<Objs", StringComparison.Ordinal);
        if (index >= 0)
        {
            try
            {
                var doc = XDocument.Parse(value[index..]);
                return string.Join(Environment.NewLine, doc.Descendants().Where(x => x.Name.LocalName == "S" &&
                    string.Equals((string?)x.Attribute("S"), "Error", StringComparison.OrdinalIgnoreCase))
                    .Select(x => x.Value.Replace("_x000D_", "").Replace("_x000A_", Environment.NewLine))).Trim();
            }
            catch { return "PowerShell 返回无法解析的诊断信息。"; }
        }
        return value.Replace("#< CLIXML", "").Trim();
    }

    internal async Task<bool> RunElevatedAsync(string script)
    {
        try
        {
            using var process = Process.Start(new ProcessStartInfo
            {
                FileName = Executable,
                Arguments = "-NoLogo -NoProfile -NonInteractive -ExecutionPolicy Bypass -EncodedCommand " + Encode(Preamble + "\r\n" + script),
                Verb = "runas", UseShellExecute = true, WindowStyle = ProcessWindowStyle.Hidden
            });
            if (process is null) throw new InvalidOperationException("无法启动系统设置助手。");
            // Do not kill an elevated settings operation midway or report success before it exits.
            await process.WaitForExitAsync().ConfigureAwait(false);
            return true;
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 1223) { return false; }
    }
}
