using System.Text.Json;
using MeowPushServer.Models;
using MeowPushServer.Options;

namespace MeowPushServer.Services;

/// <summary>排队等待重发的一條消息</summary>
public sealed class RetryItem
{
    public string Id { get; set; } = string.Empty;
    public string CreatedAt { get; set; } = string.Empty;
    public int Attempts { get; set; }
    public string Source { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string Title { get; set; } = string.Empty;
    public string Body { get; set; } = string.Empty;
    public string Level { get; set; } = string.Empty;
    public string Group { get; set; } = string.Empty;
    public string Url { get; set; } = string.Empty;
    public string CollapseId { get; set; } = string.Empty;
    public string LastError { get; set; } = string.Empty;
}

/// <summary>
/// 失败重试队列：只收「网络类」失败（超时、DNS 挂了、限流），密钥错了这种重试也没用就不排队。
/// 落盘 retry.json，容器重启后照样会补发。
/// </summary>
public sealed class RetryQueue
{
    private readonly string _path;
    private readonly ILogger<RetryQueue> _logger;
    private readonly MeowPushOptions _opt;
    private readonly object _gate = new();
    private readonly List<RetryItem> _items = new();

    private static readonly JsonSerializerOptions Json = new()
    {
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        WriteIndented = false
    };

    public RetryQueue(MeowPushOptions opt, ILogger<RetryQueue> logger)
    {
        _opt = opt;
        _logger = logger;
        var dir = System.IO.Path.GetDirectoryName(opt.RulesFile);
        if (string.IsNullOrEmpty(dir)) dir = "/data";
        _path = System.IO.Path.Combine(dir, "retry.json");
        Load();
    }

    public int Count
    {
        get { lock (_gate) return _items.Count; }
    }

    /// <summary>这条失败值不值得重发</summary>
    public static bool IsTransient(PushResult result)
    {
        if (result.Ok) return false;

        var code = result.ErrorCode ?? string.Empty;
        var msg = result.ErrorMessage ?? string.Empty;

        // 全部密钥都发失败时外层统一包成 ALL_FAILED，真正的原因在 message 里
        if (code is "NETWORK" or "TIMEOUT" or "rate_limited" or "RATE_LIMITED"
                 or "HTTP_ERROR" or "INTERNAL" or "ALL_FAILED")
        {
            if (code != "ALL_FAILED") return true;
        }

        return msg.Contains("NETWORK", StringComparison.OrdinalIgnoreCase)
            || msg.Contains("TIMEOUT", StringComparison.OrdinalIgnoreCase)
            || msg.Contains("超时", StringComparison.Ordinal)
            || msg.Contains("域名解析失败", StringComparison.Ordinal)
            || msg.Contains("Connection refused", StringComparison.OrdinalIgnoreCase)
            || msg.Contains("Name or service not known", StringComparison.OrdinalIgnoreCase)
            || msg.Contains("timed out", StringComparison.OrdinalIgnoreCase);
    }

    public void Enqueue(PushRequest req, PushResult result)
    {
        var item = new RetryItem
        {
            Id = Convert.ToHexString(Guid.NewGuid().ToByteArray())[..12].ToLowerInvariant(),
            CreatedAt = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"),
            Attempts = 0,
            Source = req.Source,
            Name = req.SourceName,
            Title = req.Title,
            Body = req.Body,
            Level = req.Level,
            Group = req.Group,
            Url = req.Url,
            CollapseId = req.CollapseId,
            LastError = result.ErrorMessage ?? result.Status
        };

        lock (_gate)
        {
            if (_items.Count >= 100) _items.RemoveAt(0);   // 兜底，别让队列无限涨
            _items.Add(item);
            Save();
        }

        _logger.LogWarning("推送失败已排队，{Minutes} 分钟后重试：{Title}（{Err}）",
            _opt.RetryMinutes, item.Title, item.LastError);
    }

    /// <summary>到点的条目（按创建时间正序）</summary>
    public List<RetryItem> Due()
    {
        var minutes = Math.Clamp(_opt.RetryMinutes, 1, 120);
        var cutoff = DateTime.Now.AddMinutes(-minutes);

        lock (_gate)
        {
            return _items
                .Where(i => DateTime.TryParse(i.CreatedAt, out var t) && t <= cutoff)
                .OrderBy(i => i.CreatedAt)
                .ToList();
        }
    }

    public void Remove(string id)
    {
        lock (_gate)
        {
            _items.RemoveAll(i => i.Id == id);
            Save();
        }
    }

    /// <summary>这次又失败了：次数 +1，超过上限就丢掉</summary>
    public void Fail(RetryItem item, string error)
    {
        var max = Math.Clamp(_opt.RetryMax, 1, 10);
        var drop = false;

        lock (_gate)
        {
            var cur = _items.FirstOrDefault(i => i.Id == item.Id);
            if (cur == null) return;

            cur.Attempts++;
            cur.LastError = error;

            if (cur.Attempts >= max)
            {
                _items.Remove(cur);
                drop = true;
            }
            Save();
        }

        if (drop)
        {
            _logger.LogError("重试 {Max} 次仍失败，放弃：{Title}（{Err}）", max, item.Title, error);
        }
    }

    private void Load()
    {
        try
        {
            if (!File.Exists(_path)) return;
            var list = JsonSerializer.Deserialize<List<RetryItem>>(File.ReadAllText(_path), Json);
            if (list != null) _items.AddRange(list);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "读重试队列失败：{Path}", _path);
        }
    }

    private void Save()
    {
        try
        {
            File.WriteAllText(_path, JsonSerializer.Serialize(_items, Json));
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "写重试队列失败：{Path}", _path);
        }
    }
}

/// <summary>每 30 秒扫一次队列，把到点的补发出去</summary>
public sealed class RetryWorker : BackgroundService
{
    private readonly RetryQueue _queue;
    private readonly MeowPushService _sender;
    private readonly KeyRegistry _registry;
    private readonly ILogger<RetryWorker> _log;

    public RetryWorker(RetryQueue queue, MeowPushService sender, KeyRegistry registry,
                       ILogger<RetryWorker> log)
    {
        _queue = queue;
        _sender = sender;
        _registry = registry;
        _log = log;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // 启动后先等一会儿，别和规则引擎首轮抢网络
        await Task.Delay(TimeSpan.FromSeconds(20), stoppingToken).ConfigureAwait(false);

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                foreach (var item in _queue.Due())
                {
                    var req = new PushRequest
                    {
                        Title = item.Title,
                        Body = item.Body,
                        Level = item.Level,
                        Group = item.Group,
                        Url = item.Url,
                        CollapseId = item.CollapseId,
                        Source = "重试",
                        SourceName = item.Name
                    };

                    var result = await _sender.SendAsync(req, _registry.List(), stoppingToken)
                        .ConfigureAwait(false);

                    if (result.Ok)
                    {
                        _queue.Remove(item.Id);
                        _log.LogInformation("补发成功：{Title}（第 {N} 次）", item.Title, item.Attempts + 1);
                    }
                    else
                    {
                        _queue.Fail(item, result.ErrorMessage ?? result.Status);
                    }
                }
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (Exception ex)
            {
                _log.LogWarning(ex, "重试扫描出错");
            }

            try
            {
                await Task.Delay(TimeSpan.FromSeconds(30), stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }
}
