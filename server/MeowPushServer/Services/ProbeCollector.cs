using System.Net.Http;
using System.Net.Sockets;
using System.Text.Json;
using MeowPushServer.Models;
using MeowPushServer.Options;

namespace MeowPushServer.Services;

/// <summary>探活产生的事件（host.up / host.down / http.up / http.down / wan.change）</summary>
public sealed class ProbeEvent
{
    public string Name { get; init; } = string.Empty;
    public string Subject { get; init; } = string.Empty;
    public Dictionary<string, string> Fields { get; init; } = new(StringComparer.OrdinalIgnoreCase);
}

/// <summary>
/// 外部信号探活：TCP 端口连通性、HTTP 状态码、外网 IP。
/// 全部由 UCI 配置驱动，没配就不干活：
///   probe_hosts  = "nas=192.168.2.10:5000,pc=192.168.2.24:3389"   → ping_nas=1/0，事件 host.up / host.down
///   probe_urls   = "immich=http://192.168.2.10:2283,ha=http://192.168.2.10:8123" → http_immich=状态码，事件 http.up / http.down
///   wan_ip_url   = "https://api.ipify.org"（留空 = 不查） → {wan_ip}，事件 wan.change
/// </summary>
public sealed class ProbeCollector
{
    private readonly MeowPushOptions _opt;
    private readonly ILogger<ProbeCollector> _log;
    private readonly HttpClient _http;

    private Dictionary<string, bool> _lastHost = new(StringComparer.OrdinalIgnoreCase);
    private Dictionary<string, int> _lastHttp = new(StringComparer.OrdinalIgnoreCase);
    private string _lastWanIp = string.Empty;
    private DateTime _wanCheckedAt = DateTime.MinValue;

    /// <summary>最近一次探活结果。网页 /api/metrics 是现场重新采集的，
    /// 不会走规则引擎那份快照，所以这里缓存一份给接口叠加，右侧「实时采集值」才看得到 ping_/http_</summary>
    private volatile Dictionary<string, double> _nums = new();

    /// <summary>把最近一次探活结果叠到快照上（网页展示用）</summary>
    public void Overlay(MetricSnapshot snap)
    {
        foreach (var kv in _nums) snap.Numbers[kv.Key] = kv.Value;
        if (_lastWanIp.Length > 0) snap.Strings["wan_ip"] = _lastWanIp;
    }

    public ProbeCollector(MeowPushOptions opt, ILogger<ProbeCollector> log)
    {
        _opt = opt;
        _log = log;
        _http = new HttpClient(new HttpClientHandler { AllowAutoRedirect = true })
        {
            // 探外网 IP 要过公网，局域网那点 1.5s 不够用，单独放宽到至少 5s
            Timeout = TimeSpan.FromSeconds(Math.Clamp(opt.ProbeTimeoutMs / 1000.0, 5, 20))
        };
    }

    private sealed class Spec
    {
        public string Name = string.Empty;
        public string Target = string.Empty;
        public int Port;
    }

    public async Task<List<ProbeEvent>> CollectAsync(MetricSnapshot snap, CancellationToken ct)
    {
        var events = new List<ProbeEvent>();
        var nums = new Dictionary<string, double>(_nums, StringComparer.OrdinalIgnoreCase);

        var hosts = ParseHosts();
        if (hosts.Count > 0)
        {
            var now = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
            foreach (var h in hosts)
            {
                ct.ThrowIfCancellationRequested();

                var ok = await TcpAsync(h.Target, h.Port, ct).ConfigureAwait(false);
                now[h.Name] = ok;
                snap.Numbers["ping_" + h.Name] = ok ? 1 : 0;
                nums["ping_" + h.Name] = ok ? 1 : 0;

                if (_lastHost.TryGetValue(h.Name, out var was))
                {
                    if (was && !ok)
                    {
                        events.Add(new ProbeEvent
                        {
                            Name = "host.down",
                            Subject = h.Name,
                            Fields = F("host", h.Name, "target", h.Target)
                        });
                    }
                    else if (!was && ok)
                    {
                        events.Add(new ProbeEvent
                        {
                            Name = "host.up",
                            Subject = h.Name,
                            Fields = F("host", h.Name, "target", h.Target)
                        });
                    }
                }
            }
            _lastHost = now;
        }

        var urls = ParseUrls();
        if (urls.Count > 0)
        {
            var now = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            foreach (var u in urls)
            {
                ct.ThrowIfCancellationRequested();

                var sw = System.Diagnostics.Stopwatch.StartNew();
                var code = await HttpCodeAsync(u.Target, ct).ConfigureAwait(false);
                sw.Stop();

                now[u.Name] = code;
                snap.Numbers["http_" + u.Name] = code;
                snap.Numbers["http_" + u.Name + "_ms"] = sw.ElapsedMilliseconds;
                nums["http_" + u.Name] = code;
                nums["http_" + u.Name + "_ms"] = sw.ElapsedMilliseconds;

                if (_lastHttp.TryGetValue(u.Name, out var was))
                {
                    var wasOk = was >= 200 && was < 400;
                    var isOk = code >= 200 && code < 400;

                    if (wasOk && !isOk)
                    {
                        events.Add(new ProbeEvent
                        {
                            Name = "http.down",
                            Subject = u.Name,
                            Fields = F("host", u.Name, "url", u.Target, "code", code.ToString())
                        });
                    }
                    else if (!wasOk && isOk)
                    {
                        events.Add(new ProbeEvent
                        {
                            Name = "http.up",
                            Subject = u.Name,
                            Fields = F("host", u.Name, "url", u.Target, "code", code.ToString())
                        });
                    }
                }
            }
            _lastHttp = now;
        }

        var wanUrl = (_opt.WanIpUrl ?? string.Empty).Trim();
        if (wanUrl.Length > 0)
        {
            var due = _wanCheckedAt == DateTime.MinValue
                      || DateTime.Now - _wanCheckedAt >= TimeSpan.FromMinutes(Math.Clamp(_opt.WanIpMinutes, 1, 1440));

            if (due)
            {
                _wanCheckedAt = DateTime.Now;
                var ip = await WanIpAsync(wanUrl, ct).ConfigureAwait(false);
                if (ip.Length > 0)
                {
                    if (_lastWanIp.Length > 0 && !string.Equals(_lastWanIp, ip, StringComparison.Ordinal))
                    {
                        events.Add(new ProbeEvent
                        {
                            Name = "wan.change",
                            Subject = "wan",
                            Fields = F("ip", ip, "old", _lastWanIp)
                        });
                    }
                    _lastWanIp = ip;
                }
            }

            if (_lastWanIp.Length > 0)
            {
                snap.Strings["wan_ip"] = _lastWanIp;
            }
        }

        _nums = nums;
        return events;
    }

    private static Dictionary<string, string> F(params string[] pairs)
    {
        var d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i + 1 < pairs.Length; i += 2) d[pairs[i]] = pairs[i + 1];
        return d;
    }

    /// <summary>"nas=192.168.2.10:5000,pc=192.168.2.24" → 名字只留字母数字下划线</summary>
    private List<Spec> ParseHosts()
    {
        var list = new List<Spec>();
        foreach (var part in Split(_opt.ProbeHosts))
        {
            var eq = part.IndexOf('=');
            if (eq <= 0) continue;

            var name = Clean(part[..eq]);
            var target = part[(eq + 1)..].Trim();
            var port = 80;

            var colon = target.LastIndexOf(':');
            if (colon > 0 && int.TryParse(target[(colon + 1)..], out var p) && p is > 0 and < 65536)
            {
                port = p;
                target = target[..colon];
            }

            if (name.Length == 0 || target.Length == 0) continue;
            list.Add(new Spec { Name = name, Target = target, Port = port });
        }
        return list;
    }

    private List<Spec> ParseUrls()
    {
        var list = new List<Spec>();
        foreach (var part in Split(_opt.ProbeUrls))
        {
            var eq = part.IndexOf('=');
            if (eq <= 0) continue;

            var name = Clean(part[..eq]);
            var url = part[(eq + 1)..].Trim();
            if (name.Length == 0 || url.Length == 0) continue;
            list.Add(new Spec { Name = name, Target = url });
        }
        return list;
    }

    private static IEnumerable<string> Split(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return Array.Empty<string>();
        return raw.Split(new[] { ',', '，', ';' }, StringSplitOptions.RemoveEmptyEntries)
                   .Select(s => s.Trim())
                   .Where(s => s.Length > 0);
    }

    private static string Clean(string s)
    {
        var sb = new System.Text.StringBuilder();
        foreach (var c in s.Trim())
        {
            if (char.IsLetterOrDigit(c) || c == '_') sb.Append(char.ToLowerInvariant(c));
        }
        return sb.ToString();
    }

    /// <summary>TCP 连一下就算活：比 ICMP 稳（容器里 ICMP 常常没权限，设备也可能禁 ping）</summary>
    private async Task<bool> TcpAsync(string host, int port, CancellationToken ct)
    {
        var timeout = Math.Clamp(_opt.ProbeTimeoutMs, 200, 5000);
        try
        {
            using var client = new TcpClient();
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(timeout);

            await client.ConnectAsync(host, port, cts.Token).ConfigureAwait(false);
            return true;
        }
        catch (Exception ex)
        {
            _log.LogDebug(ex, "TCP 探活失败 {Host}:{Port}", host, port);
            return false;
        }
    }

    private async Task<int> HttpCodeAsync(string url, CancellationToken ct)
    {
        try
        {
            using var resp = await _http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            return (int)resp.StatusCode;
        }
        catch (Exception ex)
        {
            _log.LogDebug(ex, "HTTP 探活失败 {Url}", url);
            return 0;
        }
    }

    private async Task<string> WanIpAsync(string url, CancellationToken ct)
    {
        try
        {
            var body = await _http.GetStringAsync(url, ct).ConfigureAwait(false);
            body = body.Trim();

            // 有的接口回 JSON，有的回纯文本
            if (body.StartsWith("{"))
            {
                using var doc = JsonDocument.Parse(body);
                if (doc.RootElement.TryGetProperty("ip", out var ip)) return ip.GetString() ?? string.Empty;
            }

            return body.Length <= 64 && !body.Contains('\n') ? body : string.Empty;
        }
        catch (Exception ex)
        {
            _log.LogWarning("查外网 IP 失败 {Url}：{Msg}", url, ex.Message);
            return string.Empty;
        }
    }
}
