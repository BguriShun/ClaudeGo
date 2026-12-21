using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text.Json;

namespace RegionSwitcher;

/// <summary>One line of the network check.</summary>
internal sealed record NetResult(string Key, StatusTag.Level Level, string Tag, string Value, string Detail);

/// <summary>
/// The checks a desktop program can make of the network Claude sees, modelled on the
/// "Claude AI IP 检测" web pages: exit IP and its type, supported region, reachability,
/// service status, whether Windows' time zone and language match the IP, and DNS, WebRTC and
/// IPv6 leaks. Browser fingerprints only make sense in the user's own browser and are left to
/// the web page. All requests use the Windows proxy settings, like Claude.
/// </summary>
internal static class NetCheck
{
    internal static readonly (string Key, string Title)[] Rows =
    [
        ("v2rayn", "代理客户端"),
        ("ip", "出口 IP"),
        ("type", "IP 类型"),
        ("flag", "风险标记"),
        ("region", "地区支持"),
        ("reach", "服务连通"),
        ("status", "官方状态"),
        ("zone", "时区"),
        ("lang", "语言"),
        ("dns", "DNS"),
        ("webrtc", "WebRTC"),
        ("ipv6", "IPv6"),
    ];

    /// <summary>Countries and regions where Claude is not offered (Anthropic's supported-regions list).</summary>
    private static readonly HashSet<string> Unsupported = new(StringComparer.OrdinalIgnoreCase)
    { "CN", "HK", "MO", "RU", "BY", "IR", "KP", "SY", "CU", "AF", "VE", "MM", "SD", "ER", "LY", "SO", "YE", "SS", "CF", "CD", "NI", "ZW" };

    /// <summary>The region preset matching an IP's country, if this app has one.</summary>
    internal static Preset? PresetFor(string country) => country.ToUpperInvariant() switch
    {
        "US" => Preset.UnitedStates,
        "JP" => Preset.Japan,
        "KR" => Preset.Korea,
        "HK" => Preset.HongKong,
        "TW" => Preset.Taiwan,
        "ES" => Preset.Spain,
        "CN" => Preset.China,
        _ => null
    };

    internal sealed class Summary
    {
        public string Ip = "", Country = "", CountryName = "", City = "", IanaZone = "";
        public Preset? Suggested;
        public bool ZoneMismatch, LanguageMismatch;
    }

    private static HttpClient NewClient(TimeSpan timeout)
    {
        var client = new HttpClient(new SocketsHttpHandler
        {
            UseProxy = true, // the Windows proxy, which v2rayN sets
            AllowAutoRedirect = false,
            AutomaticDecompression = DecompressionMethods.All,
            ConnectTimeout = TimeSpan.FromSeconds(8),
        }) { Timeout = timeout };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0 Safari/537.36");
        client.DefaultRequestHeaders.AcceptLanguage.ParseAdd("en-US,en;q=0.9");
        return client;
    }

    /// <summary>
    /// Runs every check, reporting each line as soon as it is known. With full = false only the
    /// exit IP, its time zone and the language are checked (used before launching Claude).
    /// </summary>
    internal static async Task<Summary> RunAsync(SystemSnapshot? snapshot, Action<NetResult> report, CancellationToken cancel, bool full = true)
    {
        var summary = new Summary();
        using var http = NewClient(TimeSpan.FromSeconds(15));

        var noop = Task.CompletedTask;
        var v2 = full ? Task.Run(() => CheckV2rayN(report), cancel) : noop;
        var reach = full ? CheckReachAsync(http, report, cancel) : noop;
        var status = full ? CheckStatusAsync(http, report, cancel) : noop;
        var ipv6 = full ? CheckIpv6Async(report, cancel) : noop;
        var dns = full ? CheckDnsAsync(http, report, cancel) : noop;
        var started = new List<Task> { v2, reach, status, ipv6, dns };
        try
        {
        // Exit IP as Claude's own Cloudflare front sees it.
        report(new("ip", StatusTag.Level.Busy, "检测中", "", ""));
        report(new("region", StatusTag.Level.Busy, "检测中", "", ""));
        try
        {
            var trace = await http.GetStringAsync("https://claude.ai/cdn-cgi/trace", cancel);
            var map = trace.Split('\n').Select(l => l.Split('=', 2)).Where(p => p.Length == 2).ToDictionary(p => p[0].Trim(), p => p[1].Trim());
            summary.Ip = map.GetValueOrDefault("ip", "");
            summary.Country = map.GetValueOrDefault("loc", "");
            summary.CountryName = CountryName(summary.Country);
            string colo = map.GetValueOrDefault("colo", "");
            report(new("ip", StatusTag.Level.Good, "正常", summary.Ip + "（" + summary.CountryName + "）", "Claude 识别到的出口地址。" + (colo.Length > 0 ? "Cloudflare 节点：" + colo + "。" : "")));
            bool blocked = Unsupported.Contains(summary.Country);
            report(new("region", blocked ? StatusTag.Level.Bad : StatusTag.Level.Good, blocked ? "异常" : "正常",
                summary.CountryName + (blocked ? " · 不在服务范围" : " · 在服务范围内"), blocked ? "Claude 未在该地区提供服务，使用此出口可能导致访问受限或账号风险。" : "该地区在 Claude 的服务范围内。"));
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancel.IsCancellationRequested)
        {
            report(new("ip", StatusTag.Level.Bad, "异常", "无法连接 claude.ai", Short(ex)));
            report(new("region", StatusTag.Level.None, "未知", "未获取到出口 IP", "未获取到出口 IP，无法判断。"));
        }

        var webrtc = full ? CheckWebRtcAsync(http, summary.Ip, report, cancel) : noop;
        started.Add(webrtc);
        await CheckIpInfoAsync(http, summary, report, cancel);
        CheckZone(summary, report);
        CheckLanguage(summary, snapshot, report);
        summary.Suggested = summary.Country.Length > 0 ? PresetFor(summary.Country) : null;

        await Task.WhenAll(started);
        return summary;
        }
        finally
        {
            // On cancellation, let the other checks finish before the shared HttpClient is disposed.
            try { await Task.WhenAll(started); } catch { }
        }
    }

    /// <summary>
    /// DNS leak test with bash.ws: look up random names under a fresh id with the Windows resolver,
    /// then ask which DNS servers asked bash.ws for them. Servers in mainland China mean lookups
    /// leave beside the proxy. With v2rayN's own DNS nothing may reach bash.ws at all, which is fine.
    /// </summary>
    private static async Task CheckDnsAsync(HttpClient http, Action<NetResult> report, CancellationToken cancel)
    {
        report(new("dns", StatusTag.Level.Busy, "检测中", "", ""));
        string chrome = ChromeSecureDns();
        try
        {
            string id = (await http.GetStringAsync("https://bash.ws/id", cancel)).Trim();
            if (id.Length == 0 || !id.All(char.IsAsciiLetterOrDigit)) throw new InvalidOperationException("检测服务返回异常");
            await Task.WhenAll(Enumerable.Range(1, 8).Select(async i =>
            {
                try { await Dns.GetHostAddressesAsync(i + "." + id + ".bash.ws", cancel); } catch (SocketException) { }
            }));
            using var doc = JsonDocument.Parse(await http.GetStringAsync("https://bash.ws/dnsleak/test/" + id + "?json", cancel));
            var servers = doc.RootElement.EnumerateArray()
                .Where(e => e.TryGetProperty("type", out var t) && t.GetString() == "dns")
                .Select(e => (ip: Str(e, "ip"), country: Str(e, "country").ToUpperInvariant(), org: Str(e, "org"), name: Str(e, "country_name")))
                .ToList();
            if (servers.Count == 0)
            {
                report(new("dns", StatusTag.Level.Good, "正常", "未泄露 · 由代理接管", "未检测到本地 DNS 查询发出。" + chrome));
                return;
            }
            var where = string.Join(" · ", servers.Select(x => (CountryName(x.country) is { Length: > 0 } c ? c : x.name) + " " + x.org).Distinct().Take(3));
            bool leak = servers.Any(x => x.country == "CN");
            report(leak
                ? new("dns", StatusTag.Level.Bad, "异常", "泄露：使用国内 DNS", "域名解析经由国内服务器（" + where + "），网站可据此推断真实位置。建议在 v2rayN 中启用 DNS 接管或 FakeDNS。" + chrome)
                : new("dns", StatusTag.Level.Good, "正常", "未泄露 · " + servers.Count + " 个境外 DNS", "解析服务器：" + where + "。" + chrome));
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancel.IsCancellationRequested)
        {
            report(new("dns", StatusTag.Level.None, "未知", "检测服务不可用", "DNS 泄露检测服务（bash.ws）无法访问：" + Short(ex)));
        }
    }

    /// <summary>A note on Chrome's own "secure DNS", which bypasses the Windows resolver.</summary>
    private static string ChromeSecureDns()
    {
        try
        {
            string path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Google\Chrome\User Data\Local State");
            if (!File.Exists(path)) return "";
            using var doc = JsonDocument.Parse(File.ReadAllText(path));
            if (doc.RootElement.TryGetProperty("dns_over_https", out var d) && d.TryGetProperty("mode", out var m) && m.GetString() == "secure")
                return "\nChrome 开了“安全 DNS”，走它自己的加密 DNS。";
        }
        catch { }
        return "";
    }

    /// <summary>WebRTC leak test with a headless Edge: the public address WebRTC reveals must be the exit IP.</summary>
    private static async Task CheckWebRtcAsync(HttpClient http, string exitIp, Action<NetResult> report, CancellationToken cancel)
    {
        report(new("webrtc", StatusTag.Level.Busy, "检测中", "", ""));
        try
        {
            var found = await WebRtcProbe.PublicAddressesAsync(cancel);
            if (found.Count == 0)
            {
                report(new("webrtc", StatusTag.Level.Good, "正常", "未泄露 · 无公网地址", "网页无法通过 WebRTC 获取公网地址。"));
                return;
            }
            var other = found.Where(ip => ip != exitIp).ToList();
            if (other.Count == 0)
            {
                report(new("webrtc", StatusTag.Level.Good, "正常", "未泄露 · 与出口 IP 一致", "WebRTC 暴露的地址为 " + exitIp + "，与代理出口一致。"));
                return;
            }
            string ip = other[0], country = "", carrier = "";
            try
            {
                using var doc = JsonDocument.Parse(await http.GetStringAsync("http://ip-api.com/json/" + Uri.EscapeDataString(ip) + "?fields=status,countryCode,isp", cancel));
                country = Str(doc.RootElement, "countryCode").ToUpperInvariant();
                carrier = Str(doc.RootElement, "isp");
            }
            catch { }
            string where = string.Join(" · ", new[] { CountryName(country), carrier }.Where(x => x.Length > 0));
            report(country == "CN"
                ? new("webrtc", StatusTag.Level.Bad, "异常", "泄露：" + ip, "网页可通过 WebRTC 获取真实地址（" + where + "）。请确认 v2rayN 的 TUN 已接管 UDP，或为浏览器安装 WebRTC 防护扩展。")
                : new("webrtc", StatusTag.Level.Warn, "注意", "与出口 IP 不一致：" + ip, "WebRTC 暴露的地址与代理出口不同" + (where.Length > 0 ? "（" + where + "）" : "") + "，UDP 流量可能经由其他线路。"));
        }
        catch (FileNotFoundException)
        {
            report(new("webrtc", StatusTag.Level.None, "未知", "未找到 Edge 或 Chrome", "WebRTC 检测需要本机安装 Edge 或 Chrome。"));
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancel.IsCancellationRequested)
        {
            report(new("webrtc", StatusTag.Level.None, "未知", "检测未完成", Short(ex)));
        }
    }

    private static string Str(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";

    private static void CheckV2rayN(Action<NetResult> report)
    {
        report(new("v2rayn", StatusTag.Level.Busy, "检测中", "", ""));
        try
        {
            var settings = LauncherSettings.Load();
            string? dir = V2rayN.Find(settings.V2rayNDir);
            if (dir == null) { report(new("v2rayn", StatusTag.Level.Bad, "异常", "未找到 v2rayN", "请以管理员身份运行 v2rayN，或在「高级设置」中指定其目录。")); return; }
            var check = V2rayN.Run(dir, Detect.PowerShellPath());
            report(check.Passed
                ? new("v2rayn", StatusTag.Level.Good, "正常", "v2rayN · TUN 全局模式", "TUN、全局路由与系统代理均已开启。本地代理：" + check.ProxyUrl + "。")
                : new("v2rayn", StatusTag.Level.Bad, "异常", "v2rayN 未处于 TUN 全局模式", check.Message));
        }
        catch (Exception ex) { report(new("v2rayn", StatusTag.Level.Bad, "异常", "检查失败", ex.Message)); }
    }

    private static async Task CheckIpInfoAsync(HttpClient http, Summary summary, Action<NetResult> report, CancellationToken cancel)
    {
        report(new("type", StatusTag.Level.Busy, "检测中", "", ""));
        report(new("flag", StatusTag.Level.Busy, "检测中", "", ""));
        try
        {
            // ip-api.com: free, no key; its free tier only answers over http.
            string url = "http://ip-api.com/json/" + Uri.EscapeDataString(summary.Ip) +
                         "?fields=status,message,country,countryCode,regionName,city,timezone,isp,org,as,mobile,proxy,hosting&lang=zh-CN";
            using var doc = JsonDocument.Parse(await http.GetStringAsync(url, cancel));
            var r = doc.RootElement;
            if (r.GetProperty("status").GetString() != "success") throw new InvalidOperationException(r.TryGetProperty("message", out var m) ? m.GetString() : "查询失败");
            string S(string name) => r.TryGetProperty(name, out var v) ? v.ToString() : "";
            bool B(string name) => r.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.True;
            summary.City = S("city");
            summary.IanaZone = S("timezone");
            if (summary.Country.Length == 0) { summary.Country = S("countryCode"); summary.CountryName = CountryName(summary.Country); }
            string where = string.Join(" · ", new[] { S("country"), S("regionName"), S("city") }.Where(x => x.Length > 0).Distinct());
            string carrier = string.Join(" · ", new[] { S("isp"), S("as") }.Where(x => x.Length > 0));
            bool hosting = B("hosting"), proxy = B("proxy"), mobile = B("mobile");
            string kind = hosting ? "数据中心" : mobile ? "移动网络" : "住宅宽带";
            report(new("type", hosting ? StatusTag.Level.Warn : StatusTag.Level.Good, hosting ? "注意" : "正常", kind + (S("isp").Length > 0 ? " · " + ShortIsp(S("isp")) : ""), "位置：" + where + (carrier.Length > 0 ? "\n运营商：" + carrier : "")));
            report(proxy || hosting
                ? new("flag", StatusTag.Level.Warn, "注意", proxy ? "已标记为代理 / VPN" : "已标记为数据中心", "风控可能更严格，例如频繁验证或限制账号。建议使用无标记的住宅 IP。")
                : new("flag", StatusTag.Level.Good, "正常", "无代理或数据中心标记", "IP 数据库未将该地址标记为代理、VPN 或数据中心。"));
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancel.IsCancellationRequested)
        {
            report(new("type", StatusTag.Level.None, "未知", "IP 信息查询失败", Short(ex)));
            report(new("flag", StatusTag.Level.None, "未知", "IP 信息查询失败", "IP 信息查询失败。"));
        }
    }

    private static async Task CheckReachAsync(HttpClient http, Action<NetResult> report, CancellationToken cancel)
    {
        report(new("reach", StatusTag.Level.Busy, "检测中", "", ""));
        var sites = new[] { "claude.ai", "api.anthropic.com", "anthropic.com" };
        var results = await Task.WhenAll(sites.Select(async host =>
        {
            var watch = Stopwatch.StartNew();
            try
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, "https://" + host + "/");
                using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancel);
                return (host, ok: true, ms: watch.ElapsedMilliseconds, note: "");
            }
            catch (Exception ex) { return (host, ok: false, ms: watch.ElapsedMilliseconds, note: Short(ex)); }
        }));
        bool all = results.All(r => r.ok), none = results.All(r => !r.ok);
        string value = (all ? "全部可达" : none ? "全部不可达" : results.Count(r => r.ok) + " / " + results.Length + " 可达") + (results.Any(r => r.ok) ? " · 最高 " + results.Where(r => r.ok).Max(r => r.ms) + " ms" : "");
        string detail = all ? string.Join("\n", results.Select(r => r.host + "：" + r.ms + " ms")) + "\n（含代理握手耗时）" : string.Join("\n", results.Where(r => !r.ok).Select(r => r.host + "：" + r.note));
        report(new("reach", all ? StatusTag.Level.Good : none ? StatusTag.Level.Bad : StatusTag.Level.Warn, all ? "正常" : none ? "异常" : "注意", value, detail));
    }

    private static async Task CheckStatusAsync(HttpClient http, Action<NetResult> report, CancellationToken cancel)
    {
        report(new("status", StatusTag.Level.Busy, "检测中", "", ""));
        foreach (var url in new[] { "https://status.claude.com/api/v2/status.json", "https://status.anthropic.com/api/v2/status.json" })
        {
            try
            {
                using var response = await http.GetAsync(url, cancel);
                if (!response.IsSuccessStatusCode) continue;
                using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancel));
                var s = doc.RootElement.GetProperty("status");
                string indicator = s.GetProperty("indicator").GetString() ?? "";
                string description = s.GetProperty("description").GetString() ?? "";
                var (level, tag, text) = indicator switch
                {
                    "none" => (StatusTag.Level.Good, "正常", "全部服务运行正常"),
                    "minor" => (StatusTag.Level.Warn, "注意", "部分服务性能下降"),
                    "major" => (StatusTag.Level.Bad, "异常", "部分服务中断"),
                    "critical" => (StatusTag.Level.Bad, "异常", "服务大范围中断"),
                    _ => (StatusTag.Level.Warn, "注意", "服务维护中"),
                };
                report(new("status", level, tag, text, "来源：status.claude.com（" + description + "）。此项反映 Claude 服务本身，与本机网络无关。"));
                return;
            }
            catch (Exception) when (!cancel.IsCancellationRequested) { }
        }
        report(new("status", StatusTag.Level.None, "未知", "状态页无法访问", "无法访问 status.claude.com。"));
    }

    /// <summary>
    /// Whether this computer can reach the internet over IPv6 without the proxy. Such traffic
    /// can leave beside the proxy with the home address, which Claude's risk checks dislike.
    /// </summary>
    private static async Task CheckIpv6Async(Action<NetResult> report, CancellationToken cancel)
    {
        report(new("ipv6", StatusTag.Level.Busy, "检测中", "", ""));
        try
        {
            var handler = new SocketsHttpHandler
            {
                UseProxy = false,
                ConnectTimeout = TimeSpan.FromSeconds(5),
                ConnectCallback = async (context, token) =>
                {
                    var addresses = await Dns.GetHostAddressesAsync(context.DnsEndPoint.Host, AddressFamily.InterNetworkV6, token);
                    var socket = new Socket(AddressFamily.InterNetworkV6, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
                    try { await socket.ConnectAsync(addresses, context.DnsEndPoint.Port, token); return new NetworkStream(socket, true); }
                    catch { socket.Dispose(); throw; }
                }
            };
            using var http = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(8) };
            string ip = (await http.GetStringAsync("https://api6.ipify.org", cancel)).Trim();
            report(new("ipv6", StatusTag.Level.Warn, "注意", "存在直连 IPv6 出口", "本机可绕过代理直接通过 IPv6 访问网络（" + ip + "），可能暴露真实地址。建议在网卡中停用 IPv6，或由 v2rayN 接管 IPv6。"));
        }
        catch (Exception ex) when (!cancel.IsCancellationRequested)
        {
            // Only "no IPv6 route / no IPv6 address" proves there is no leak; anything else is unknown.
            var socket = ex as SocketException ?? ex.InnerException as SocketException ?? ex.InnerException?.InnerException as SocketException;
            bool noIpv6 = socket?.SocketErrorCode is SocketError.NetworkUnreachable or SocketError.HostUnreachable
                or SocketError.AddressFamilyNotSupported or SocketError.AddressNotAvailable or SocketError.HostNotFound or SocketError.NoData;
            if (noIpv6) report(new("ipv6", StatusTag.Level.Good, "正常", "未泄露 · 无直连 IPv6", "流量仅经由 IPv4 代理，不存在 IPv6 绕行。"));
            else report(new("ipv6", StatusTag.Level.None, "未知", "无法确认", "IPv6 检测未完成：" + Short(ex)));
        }
    }

    private static void CheckZone(Summary summary, Action<NetResult> report)
    {
        var local = TimeZoneInfo.Local;
        string localText = MainForm.ZoneName(local.Id) + " UTC" + Offset(local.GetUtcOffset(DateTime.UtcNow));
        if (summary.IanaZone.Length == 0)
        {
            report(new("zone", StatusTag.Level.None, "未知", "本机 " + localText, "未获取到 IP 所在时区。"));
            return;
        }
        TimeZoneInfo? ipZone = null;
        try { ipZone = TimeZoneInfo.FindSystemTimeZoneById(summary.IanaZone); } catch { }
        // Windows builds without ICU cannot read IANA names: fall back to a small table.
        if (ipZone == null && IanaToWindows.TryGetValue(summary.IanaZone, out var windowsId))
            try { ipZone = TimeZoneInfo.FindSystemTimeZoneById(windowsId); } catch { }
        if (ipZone == null)
        {
            report(new("zone", StatusTag.Level.None, "未知", "本机 " + localText, "IP 所在时区：" + summary.IanaZone));
            return;
        }
        var now = DateTime.UtcNow;
        bool same = ipZone.GetUtcOffset(now) == local.GetUtcOffset(now);
        summary.ZoneMismatch = !same;
        report(new("zone", same ? StatusTag.Level.Good : StatusTag.Level.Warn, same ? "正常" : "注意",
            (same ? "与 IP 一致 · " : "与 IP 不一致 · ") + MainForm.ZoneName(local.Id),
            "本机：" + localText + "\nIP 所在地：" + summary.IanaZone + "（UTC" + Offset(ipZone.GetUtcOffset(now)) + "）" +
            (same ? "" : "\n时区与 IP 所在地不一致，网站可检测到此差异。")));
    }

    private static void CheckLanguage(Summary summary, SystemSnapshot? snapshot, Action<NetResult> report)
    {
        string ui = snapshot?.UiLanguage is { Length: > 0 } saved ? saved : CultureInfo.CurrentUICulture.Name;
        string chrome = "";
        try
        {
            var status = ChromeLanguages.Read();
            if (status.Installed)
            {
                string web = status.Profiles.Select(p => p.AcceptLanguages).FirstOrDefault(a => a.Length > 0) ?? "";
                chrome = web.Split(',').FirstOrDefault()?.Trim() ?? "";
                if (chrome.Length == 0) chrome = status.AppLocale;
            }
        }
        catch { }
        string uiName = LocaleService.LanguageName(ui), chromeName = chrome.Length > 0 ? ChromeLanguages.LocaleName(chrome) : "";
        string value = chromeName.Length == 0 || chromeName == uiName ? uiName : "系统 " + uiName + " · Chrome " + chromeName;
        string expected = ExpectedLanguage(summary.Country);
        if (expected.Length == 0)
        {
            report(new("lang", StatusTag.Level.None, "未知", value, summary.Country.Length > 0 ? "无该地区的参考语言。" : "未获取到 IP 所在地。"));
            return;
        }
        bool uiOk = ui.StartsWith(expected, StringComparison.OrdinalIgnoreCase);
        bool chromeOk = chrome.Length == 0 || chrome.StartsWith(expected, StringComparison.OrdinalIgnoreCase);
        summary.LanguageMismatch = !(uiOk && chromeOk);
        report(new("lang", uiOk && chromeOk ? StatusTag.Level.Good : StatusTag.Level.Warn, uiOk && chromeOk ? "正常" : "注意", (uiOk && chromeOk ? "与 IP 一致 · " : "与 IP 不一致 · ") + value,
            "系统显示语言：" + uiName + (chromeName.Length > 0 ? "\nChrome 网页语言：" + chromeName : "") +
            (uiOk && chromeOk ? "\n与 IP 所在地（" + summary.CountryName + "）的常用语言一致。"
                : "\nIP 位于" + summary.CountryName + "，当地常用语言为 " + expected + "，网站可检测到此差异。")));
    }

    private static string ExpectedLanguage(string country) => country.ToUpperInvariant() switch
    {
        "US" or "GB" or "CA" or "AU" or "NZ" or "IE" or "SG" => "en",
        "JP" => "ja",
        "KR" => "ko",
        "TW" or "HK" or "MO" => "zh",
        "CN" => "zh",
        "ES" or "MX" or "AR" or "CO" or "CL" => "es",
        "DE" or "AT" => "de",
        "FR" => "fr",
        _ => ""
    };

    internal static string CountryName(string code)
    {
        if (code.Length != 2) return code;
        try { return new RegionInfo(code).NativeName is var n && n.Length > 0 ? ChineseName(code) ?? n : code; }
        catch { return code; }
    }

    private static string? ChineseName(string code) => code.ToUpperInvariant() switch
    {
        "US" => "美国", "JP" => "日本", "KR" => "韩国", "HK" => "香港", "TW" => "台湾", "CN" => "中国大陆",
        "SG" => "新加坡", "GB" => "英国", "DE" => "德国", "FR" => "法国", "ES" => "西班牙", "CA" => "加拿大",
        "AU" => "澳大利亚", "NL" => "荷兰", "MO" => "澳门", "RU" => "俄罗斯", "IN" => "印度", "MY" => "马来西亚",
        "TH" => "泰国", "VN" => "越南", "PH" => "菲律宾", "ID" => "印度尼西亚", "IT" => "意大利", "BR" => "巴西",
        _ => null
    };

    private static string Offset(TimeSpan t) => (t < TimeSpan.Zero ? "-" : "+") + t.Duration().ToString(t.Minutes == 0 ? "%h" : @"h\:mm");

    private static string Short(Exception ex)
    {
        var inner = ex;
        while (inner.InnerException != null) inner = inner.InnerException;
        return inner switch
        {
            TaskCanceledException or TimeoutException => "超时",
            SocketException s => "连接失败（" + s.SocketErrorCode + "）",
            _ => inner.Message
        };
    }

    private static readonly Dictionary<string, string> IanaToWindows = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Asia/Shanghai"] = "China Standard Time", ["Asia/Chongqing"] = "China Standard Time", ["Asia/Urumqi"] = "Central Asia Standard Time",
        ["Asia/Hong_Kong"] = "China Standard Time", ["Asia/Macau"] = "China Standard Time", ["Asia/Taipei"] = "Taipei Standard Time",
        ["Asia/Tokyo"] = "Tokyo Standard Time", ["Asia/Seoul"] = "Korea Standard Time", ["Asia/Singapore"] = "Singapore Standard Time",
        ["Europe/Madrid"] = "Romance Standard Time", ["Europe/Paris"] = "Romance Standard Time", ["Europe/London"] = "GMT Standard Time",
        ["Europe/Berlin"] = "W. Europe Standard Time", ["Europe/Amsterdam"] = "W. Europe Standard Time", ["Europe/Frankfurt"] = "W. Europe Standard Time",
        ["America/Los_Angeles"] = "Pacific Standard Time", ["America/Denver"] = "Mountain Standard Time", ["America/Phoenix"] = "US Mountain Standard Time",
        ["America/Chicago"] = "Central Standard Time", ["America/New_York"] = "Eastern Standard Time", ["America/Toronto"] = "Eastern Standard Time",
        ["America/Vancouver"] = "Pacific Standard Time", ["Australia/Sydney"] = "AUS Eastern Standard Time", ["Pacific/Honolulu"] = "Hawaiian Standard Time",
    };

    /// <summary>"Cogent Communications, LLC" becomes "Cogent": the full name is in the tooltip.</summary>
    internal static string ShortIsp(string isp)
    {
        string[] noise = ["Communications", "Communication", "Corporation", "Telecom", "Networks", "Network", "Limited", "Company", "Group", "Inc.", "Inc", "LLC", "Ltd.", "Ltd", "Co.", "Corp.", "Corp", "S.A.", "AG", "GmbH"];
        var words = isp.Replace(",", " ").Split(' ', StringSplitOptions.RemoveEmptyEntries).ToList();
        while (words.Count > 1 && noise.Contains(words[^1], StringComparer.OrdinalIgnoreCase)) words.RemoveAt(words.Count - 1);
        return string.Join(" ", words);
    }
}
