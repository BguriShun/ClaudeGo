using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using Microsoft.Win32;

namespace RegionSwitcher;

/// <summary>
/// Asks a headless Edge (part of every Windows 10/11; Chrome if Edge is missing) which public
/// addresses WebRTC would reveal to a web page. The browser runs with a fresh, throw-away profile,
/// so the answer is about this computer's network (does UDP leave beside the proxy?), not about
/// the extensions or settings of the user's own browser.
/// </summary>
internal static class WebRtcProbe
{
    internal static string? FindBrowser()
    {
        foreach (var exe in new[] { "msedge.exe", "chrome.exe" })
        {
            foreach (var root in new[] { Registry.LocalMachine, Registry.CurrentUser })
            {
                try
                {
                    using var key = root.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths\" + exe);
                    if (key?.GetValue("") is string path && File.Exists(path.Trim('"'))) return path.Trim('"');
                }
                catch { }
            }
        }
        foreach (var path in new[]
        {
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), @"Microsoft\Edge\Application\msedge.exe"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), @"Microsoft\Edge\Application\msedge.exe"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), @"Google\Chrome\Application\chrome.exe"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Google\Chrome\Application\chrome.exe"),
        })
            if (File.Exists(path)) return path;
        return null;
    }

    private const string Page = """
        <!doctype html><meta charset="utf-8"><title>webrtc</title><script>
        const ips = new Set(); let sent = false;
        function done() { if (sent) return; sent = true; fetch('/TOKEN/r?d=' + encodeURIComponent([...ips].join(','))); }
        try {
          const pc = new RTCPeerConnection({ iceServers: [{ urls: STUN }] });
          pc.createDataChannel('probe');
          pc.onicecandidate = e => {
            if (!e.candidate) { done(); return; }
            const m = / ([0-9a-fA-F.:]+) \d+ typ srflx/.exec(e.candidate.candidate);
            if (m) ips.add(m[1]);
          };
          pc.createOffer().then(o => pc.setLocalDescription(o)).catch(done);
        } catch (e) { done(); }
        setTimeout(done, 8000);
        </script>
        """;

    /// <summary>The public (server-reflexive) addresses WebRTC found; empty when it found none.</summary>
    internal static async Task<List<string>> PublicAddressesAsync(CancellationToken cancel)
    {
        string browser = FindBrowser() ?? throw new FileNotFoundException("没找到 Edge 或 Chrome");
        // Resolve the STUN servers here: headless Edge's own DNS lookups often fail behind a TUN proxy.
        var stun = new List<string>();
        foreach (var (host, stunPort) in new[] { ("stun.l.google.com", 19302), ("stun.cloudflare.com", 3478), ("stun.nextcloud.com", 3478) })
        {
            try
            {
                var address = (await Dns.GetHostAddressesAsync(host, AddressFamily.InterNetwork, cancel)).FirstOrDefault();
                stun.Add("stun:" + (address?.ToString() ?? host) + ":" + stunPort);
            }
            catch (SocketException) { stun.Add("stun:" + host + ":" + stunPort); }
        }
        string stunJs = "[" + string.Join(",", stun.Select(u => "'" + u + "'")) + "]";
        string token = Guid.NewGuid().ToString("N");
        string profile = Path.Combine(Path.GetTempPath(), "ClaudeGo-webrtc-" + token);
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        timeout.CancelAfter(TimeSpan.FromSeconds(25));
        Process? process = null;
        try
        {
            var start = new ProcessStartInfo(browser) { UseShellExecute = false, CreateNoWindow = true };
            foreach (var a in new[] { "--headless=new", "--no-first-run", "--no-default-browser-check", "--disable-extensions", "--disable-sync",
                                      "--disable-background-networking", "--user-data-dir=" + profile, $"http://127.0.0.1:{port}/{token}" })
                start.ArgumentList.Add(a);
            process = Process.Start(start) ?? throw new InvalidOperationException("浏览器没能启动");

            // One task per connection: the browser may open idle pre-connections that never send a request.
            var result = new TaskCompletionSource<List<string>>(TaskCreationOptions.RunContinuationsAsynchronously);
            async Task ServeAsync(TcpClient client)
            {
                using (client)
                {
                    try
                    {
                        var stream = client.GetStream();
                        string path = await ReadPathAsync(stream, timeout.Token);
                        if (path == "/" + token)
                            await RespondAsync(stream, "200 OK", "text/html; charset=utf-8", Page.Replace("TOKEN", token).Replace("STUN", stunJs), timeout.Token);
                        else if (path.StartsWith("/" + token + "/r?d=", StringComparison.Ordinal))
                        {
                            await RespondAsync(stream, "204 No Content", "text/plain", "", timeout.Token);
                            string data = Uri.UnescapeDataString(path[("/" + token + "/r?d=").Length..]);
                            result.TrySetResult(data.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                                .Where(ip => IPAddress.TryParse(ip, out _)).Distinct().ToList());
                        }
                        else await RespondAsync(stream, "404 Not Found", "text/plain", "", timeout.Token);
                    }
                    catch { }
                }
            }
            _ = Task.Run(async () =>
            {
                while (!timeout.IsCancellationRequested)
                {
                    TcpClient client;
                    try { client = await listener.AcceptTcpClientAsync(timeout.Token); }
                    catch { return; }
                    _ = ServeAsync(client);
                }
            });
            using (timeout.Token.Register(() => result.TrySetCanceled()))
                return await result.Task;
        }
        catch (OperationCanceledException) when (!cancel.IsCancellationRequested)
        {
            throw new TimeoutException("浏览器检测超时");
        }
        finally
        {
            listener.Stop();
            try { if (process is { HasExited: false }) { process.Kill(entireProcessTree: true); process.WaitForExit(3000); } } catch { }
            process?.Dispose();
            // Delete now, so a quick exit never leaves the profile behind.
            for (int i = 0; i < 5; i++)
            {
                try { if (Directory.Exists(profile)) Directory.Delete(profile, true); break; }
                catch { await Task.Delay(500); }
            }
        }
    }

    private static async Task<string> ReadPathAsync(NetworkStream stream, CancellationToken cancel)
    {
        var buffer = new byte[16384];
        int total = 0;
        while (total < buffer.Length)
        {
            int n = await stream.ReadAsync(buffer.AsMemory(total), cancel);
            if (n == 0) break;
            total += n;
            if (Encoding.ASCII.GetString(buffer, 0, total).Contains("\r\n\r\n")) break;
        }
        string head = Encoding.ASCII.GetString(buffer, 0, total);
        var parts = head.Split("\r\n")[0].Split(' ');
        return parts.Length >= 2 ? parts[1] : "";
    }

    private static async Task RespondAsync(NetworkStream stream, string status, string type, string body, CancellationToken cancel)
    {
        var bytes = Encoding.UTF8.GetBytes(body);
        var head = Encoding.ASCII.GetBytes($"HTTP/1.1 {status}\r\nContent-Type: {type}\r\nContent-Length: {bytes.Length}\r\nCache-Control: no-store\r\nConnection: close\r\n\r\n");
        await stream.WriteAsync(head, cancel);
        if (bytes.Length > 0) await stream.WriteAsync(bytes, cancel);
        await stream.FlushAsync(cancel);
    }
}
