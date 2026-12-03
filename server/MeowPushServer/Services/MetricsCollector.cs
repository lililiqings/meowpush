using System.Net.Sockets;
using System.Text.Json;
using MeowPushServer.Options;

namespace MeowPushServer.Services;

/// <summary>一台局域网设备（来自宿主 ARP 表，主机名来自 dnsmasq 租约）</summary>
public sealed class NetHost
{
    public string Ip { get; init; } = string.Empty;
    public string Mac { get; init; } = string.Empty;
    public string Name { get; init; } = string.Empty;
    public string Iface { get; init; } = string.Empty;

    /// <summary>展示用：有主机名就用主机名，没有就用 IP</summary>
    public string Label => string.IsNullOrEmpty(Name) ? Ip : Name;
}

/// <summary>一个 Docker 容器的状态</summary>
public sealed class ContainerInfo
{
    public string Name { get; init; } = string.Empty;
    public string State { get; init; } = string.Empty;
    public bool Running => string.Equals(State, "running", StringComparison.OrdinalIgnoreCase);
}

/// <summary>一次采集的完整快照，规则表达式就是在这堆变量上求值</summary>
public sealed class MetricSnapshot
{
    public DateTime At { get; init; } = DateTime.Now;

    /// <summary>数值型变量：cpu_temp / cpu_load / mem_free / net_count ...</summary>
    public Dictionary<string, double> Numbers { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>文本型变量：date / time / weekday / datetime，给消息正文插值用</summary>
    public Dictionary<string, string> Strings { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>设备清单（在线的那部分）</summary>
    public List<NetHost> Hosts { get; init; } = new();

    /// <summary>容器清单</summary>
    public List<ContainerInfo> Containers { get; init; } = new();

    /// <summary>采集过程中的问题，网页上直接显示，避免"规则不触发却不知道为什么"</summary>
    public List<string> Warnings { get; } = new();
}

/// <summary>
/// 采集宿主机指标。容器需以 --network host 运行（ARP 表按网络命名空间隔离，
/// 绑定挂载 /proc 读到的仍是容器自己的空表），并只读挂载宿主根目录到 HostRoot。
/// 采集失败不抛异常：记进 Warnings，对应变量缺失，规则自然不触发。
/// </summary>
public sealed class MetricsCollector
{
    private readonly MeowPushOptions _opt;

    public MetricsCollector(MeowPushOptions opt) => _opt = opt;

    public MetricSnapshot Collect()
    {
        var snap = new MetricSnapshot { At = DateTime.Now };

        CollectCpuTemp(snap);
        CollectLoad(snap);
        CollectMemory(snap);
        CollectDisk(snap);
        CollectUptime(snap);
        CollectClock(snap);
        CollectNetwork(snap);
        CollectDocker(snap);

        return snap;
    }

    // ---------- 温度：thermal_zone 里挑 CPU / SoC 那一路 ----------
    private void CollectCpuTemp(MetricSnapshot snap)
    {
        var zones = ResolveHostPath("/sys/class/thermal/");
        var dir = new DirectoryInfo(zones);
        if (!dir.Exists)
        {
            snap.Warnings.Add("读不到 " + zones + "，cpu_temp 不可用");
            return;
        }

        double best = double.NaN;
        double fallback = double.NaN;

        foreach (var zone in dir.GetDirectories())
        {
            var typeFile = Path.Combine(zone.FullName, "type");
            var tempFile = Path.Combine(zone.FullName, "temp");
            if (!File.Exists(tempFile)) continue;

            var type = ReadText(typeFile).Trim().ToLowerInvariant();
            var raw = ReadText(tempFile).Trim();
            if (raw.Length == 0) continue;

            double celsius;
            try { celsius = double.Parse(raw) / 1000.0; }
            catch { continue; }
            if (celsius <= 0 || celsius > 150) continue;

            if (type.Contains("cpu") || type.Contains("soc") || type.Contains("x86") || type.Contains("pkg"))
            {
                if (double.IsNaN(best) || celsius > best) best = celsius;
            }
            if (double.IsNaN(fallback) || celsius > fallback) fallback = celsius;

            if (type.Contains("gpu")) snap.Numbers["gpu_temp"] = Math.Round(celsius, 1);
        }

        var value = double.IsNaN(best) ? fallback : best;
        if (!double.IsNaN(value))
        {
            snap.Numbers["cpu_temp"] = Math.Round(value, 1);
        }
        else
        {
            snap.Warnings.Add("thermal_zone 里没有可用的温度值");
        }
    }

    // ---------- 负载：/proc/loadavg 不被命名空间隔离，拿到的是宿主的 ----------
    private void CollectLoad(MetricSnapshot snap)
    {
        var raw = ReadText(ResolveHostPath("/proc/loadavg"));
        var parts = raw.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length >= 1)
        {
            try
            {
                snap.Numbers["cpu_load"] = Math.Round(double.Parse(parts[0]), 2);
                snap.Numbers["cpu_threads"] = parts.Length >= 4 && parts[3].Contains('/')
                    ? double.Parse(parts[3].Split('/')[1])
                    : 0;
            }
            catch { /* 格式异常就当没有 */ }
        }
        else
        {
            snap.Warnings.Add("读不到 /proc/loadavg，cpu_load 不可用");
        }
    }

    // ---------- 内存 ----------
    private void CollectMemory(MetricSnapshot snap)
    {
        var raw = ReadText(ResolveHostPath("/proc/meminfo"));
        double totalKb = 0, availKb = 0;

        foreach (var line in raw.Split('\n'))
        {
            if (line.StartsWith("MemTotal:")) totalKb = FirstNumber(line);
            else if (line.StartsWith("MemAvailable:")) availKb = FirstNumber(line);
        }

        if (totalKb <= 0)
        {
            snap.Warnings.Add("读不到 /proc/meminfo，内存变量不可用");
            return;
        }

        snap.Numbers["mem_total"] = Math.Round(totalKb / 1024, 0);
        snap.Numbers["mem_free"] = Math.Round(availKb / 1024, 0);
        snap.Numbers["mem_used_pct"] = Math.Round((totalKb - availKb) / totalKb * 100, 1);
    }

    // ---------- 磁盘：宿主根分区（iStoreOS 是 overlayfs:/overlay）----------
    private void CollectDisk(MetricSnapshot snap)
    {
        foreach (var path in new[] { _opt.HostRoot, "/" })
        {
            try
            {
                var drive = new DriveInfo(Directory.Exists(path) ? path : "/");
                if (drive.TotalSize <= 0) continue;
                var used = drive.TotalSize - drive.AvailableFreeSpace;
                snap.Numbers["disk_total"] = Math.Round((double)drive.TotalSize / 1024 / 1024, 0);
                snap.Numbers["disk_free"] = Math.Round((double)drive.AvailableFreeSpace / 1024 / 1024, 0);
                snap.Numbers["disk_used_pct"] = Math.Round((double)used / drive.TotalSize * 100, 1);
                return;
            }
            catch (Exception ex)
            {
                if (path == _opt.HostRoot) snap.Warnings.Add("读不到宿主根分区：" + ex.Message);
            }
        }
        snap.Warnings.Add("磁盘使用率不可用");
    }

    // ---------- 运行时长 ----------
    private void CollectUptime(MetricSnapshot snap)
    {
        var raw = ReadText(ResolveHostPath("/proc/uptime")).Trim();
        var first = raw.Split(' ')[0];
        try
        {
            snap.Numbers["uptime_min"] = Math.Round(double.Parse(first) / 60, 0);
        }
        catch
        {
            snap.Warnings.Add("读不到 /proc/uptime");
        }
    }

    // ---------- 时间：用来做"只在夜里报""每天几点报"这类判定 ----------
    private void CollectClock(MetricSnapshot snap)
    {
        var now = DateTime.Now;
        var dow = now.DayOfWeek == DayOfWeek.Sunday ? 0 : (int)now.DayOfWeek;

        snap.Numbers["hour"] = now.Hour;
        snap.Numbers["minute"] = now.Minute;
        snap.Numbers["sec"] = now.Second;
        // 0=周日，和 crontab 的习惯一致
        snap.Numbers["dow"] = dow;
        // 一天里的第几分钟（0–1439），做时间窗判断比 hour+minute 好写
        snap.Numbers["min_of_day"] = now.Hour * 60 + now.Minute;
        snap.Numbers["day"] = now.Day;
        snap.Numbers["month"] = now.Month;

        // 文本型：直接塞进消息里，{date} {time} {weekday} {datetime}
        snap.Strings["date"] = now.ToString("yyyy-MM-dd");
        snap.Strings["time"] = now.ToString("HH:mm");
        snap.Strings["weekday"] = RuleParser.DayName(dow);
        snap.Strings["datetime"] = now.ToString("MM-dd HH:mm");
    }

    // ---------- 局域网设备：ARP 表（在线判定）+ 租约表（主机名）----------
    private void CollectNetwork(MetricSnapshot snap)
    {
        var hosts = new List<NetHost>();

        // 先拿 MAC → 主机名
        var names = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var line in ReadText(_opt.DhcpLeases).Split('\n'))
        {
            var f = line.Trim().Split(' ');
            if (f.Length < 4) continue;
            var mac = f[1].ToLowerInvariant();
            var name = f[3];
            if (mac.Length == 17 && name != "*") names[mac] = name;
        }

        // ARP 表：Flags 0x2 表示这条记录有效（0x0 是还没解析出来的占位）
        foreach (var line in ReadText(ResolveHostPath("/proc/net/arp")).Split('\n'))
        {
            var f = line.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            if (f.Length < 6) continue;

            // 跳过表头和 docker / veth / 容器网段
            var ip = f[0];
            if (!ip.Contains('.')) continue;
            if (f[2] != "0x2") continue;

            var mac = f[3].ToLowerInvariant();
            var iface = f[5];
            if (mac == "00:00:00:00:00:00") continue;

            // 只排 docker 相关网卡：br-lan 是真正的局域网桥，不能误伤
            if (iface.StartsWith("docker", StringComparison.Ordinal)) continue;
            if (iface.StartsWith("veth", StringComparison.Ordinal)) continue;
            if (iface.StartsWith("br-", StringComparison.Ordinal) && iface.Length == 15
                && iface[3..].All(Uri.IsHexDigit)) continue;   // br-xxxxxxxxxxxx 是 docker 自建桥

            if (ip.StartsWith("172.17.") || ip.StartsWith("127.")) continue;

            hosts.Add(new NetHost
            {
                Ip = ip,
                Mac = mac,
                Name = names.TryGetValue(mac, out var n) ? n : string.Empty,
                Iface = iface
            });
        }

        if (hosts.Count == 0)
        {
            snap.Warnings.Add("ARP 表里没有在线设备，检查容器是否以 --network host 运行");
        }

        snap.Hosts.AddRange(hosts);
        snap.Numbers["net_count"] = hosts.Count;
    }

    // ---------- Docker：走 unix socket，不引第三方库 ----------
    private void CollectDocker(MetricSnapshot snap)
    {
        var json = DockerGet("/containers/json?all=1");
        if (json == null)
        {
            snap.Numbers["docker_ok"] = 0;
            snap.Numbers["docker_total"] = 0;
            snap.Numbers["docker_down"] = 0;
            snap.Warnings.Add("连不上 docker.sock，容器状态不可用");
            return;
        }

        try
        {
            using var doc = JsonDocument.Parse(json);
            var total = 0;
            var down = 0;

            foreach (var c in doc.RootElement.EnumerateArray())
            {
                var names = c.GetProperty("Names");
                var name = names.GetArrayLength() > 0
                    ? names[0].GetString()!.TrimStart('/')
                    : "?";
                var state = c.TryGetProperty("State", out var s) ? s.GetString() ?? "" : "";

                snap.Containers.Add(new ContainerInfo { Name = name, State = state });
                total++;
                if (!string.Equals(state, "running", StringComparison.OrdinalIgnoreCase)) down++;
            }

            snap.Numbers["docker_ok"] = 1;
            snap.Numbers["docker_total"] = total;
            snap.Numbers["docker_down"] = down;
            snap.Numbers["docker_running"] = total - down;
        }
        catch (Exception ex)
        {
            snap.Numbers["docker_ok"] = 0;
            snap.Warnings.Add("解析 docker 返回失败：" + ex.Message);
        }
    }

    // ---------- 工具 ----------

    /// <summary>把容器内路径映射到宿主根：/proc/x → /hostfs/proc/x</summary>
    private string ResolveHostPath(string path) => _opt.HostRoot.TrimEnd('/') + path;

    private static string ReadText(string path)
    {
        try { return File.ReadAllText(path); }
        catch { return string.Empty; }
    }

    private static double FirstNumber(string line)
    {
        foreach (var token in line.Split(new[] { ':', ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries))
        {
            if (double.TryParse(token, out var v)) return v;
        }
        return 0;
    }

    /// <summary>直接对 unix socket 发一个 HTTP GET，避免为了几行状态引入 Docker SDK</summary>
    private string? DockerGet(string path)
    {
        if (!File.Exists(_opt.DockerSocket)) return null;

        try
        {
            using var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
            socket.Connect(new UnixDomainSocketEndPoint(_opt.DockerSocket));

            var req = $"GET {path} HTTP/1.0\r\nHost: localhost\r\nAccept: application/json\r\nConnection: close\r\n\r\n";
            socket.Send(System.Text.Encoding.ASCII.GetBytes(req));

            using var ms = new MemoryStream();
            var buf = new byte[8192];
            while (true)
            {
                var n = socket.Receive(buf);
                if (n <= 0) break;
                ms.Write(buf, 0, n);
                if (ms.Length > 4 * 1024 * 1024) break;
            }

            var text = System.Text.Encoding.UTF8.GetString(ms.ToArray());
            var idx = text.IndexOf("\r\n\r\n", StringComparison.Ordinal);
            if (idx < 0) return null;

            var head = text[..idx];
            if (!head.Contains(" 200 ", StringComparison.Ordinal)) return null;

            var body = text[(idx + 4)..];
            // docker 有时回 Transfer-Encoding: chunked，这里手工拆块
            return head.Contains("chunked", StringComparison.OrdinalIgnoreCase) ? Dechunk(body) : body;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>拆 HTTP chunked 正文（只处理 docker 这种规整输出）</summary>
    private static string Dechunk(string body)
    {
        var sb = new System.Text.StringBuilder();
        var pos = 0;

        while (pos < body.Length)
        {
            var eol = body.IndexOf("\r\n", pos, StringComparison.Ordinal);
            if (eol < 0) break;

            var sizeHex = body[pos..eol].Split(';')[0].Trim();
            if (!int.TryParse(sizeHex, System.Globalization.NumberStyles.HexNumber, null, out var size) || size <= 0)
            {
                break;
            }

            pos = eol + 2;
            if (pos + size > body.Length) size = body.Length - pos;
            sb.Append(body, pos, size);
            pos += size + 2;
        }

        return sb.ToString();
    }
}
