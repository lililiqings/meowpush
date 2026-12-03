using System.Text;
using System.Text.Json;
using MeowPushServer.Models;
using MeowPushServer.Options;

namespace MeowPushServer.Services;

/// <summary>一条推送记录。写进文件就是一行 JSON，规则删了也不影响已经写下的历史</summary>
public sealed class PushLogEntry
{
    public string At { get; set; } = string.Empty;      // 2026-12-04 00:42:03
    public string Source { get; set; } = string.Empty;  // 规则 / 网页 / 脚本 / 事件
    public string Name { get; set; } = string.Empty;    // 推送那一刻这条规则叫什么
    public string Title { get; set; } = string.Empty;
    public string Body { get; set; } = string.Empty;
    public string Level { get; set; } = string.Empty;
    public string Group { get; set; } = string.Empty;
    public string Status { get; set; } = string.Empty;  // ok / partial / failed
    public int Accepted { get; set; }
    public int Failed { get; set; }
    public string Error { get; set; } = string.Empty;
}

/// <summary>
/// 推送历史：追加写到与 rules.conf 同目录的 push.log（一行一条 JSON）。
/// 超过 512KB 就把老的砍掉，只留最近 900 行，路由的闪存不至于被日志吃满。
/// </summary>
public sealed class PushLog
{
    private const long MaxBytes = 512 * 1024;
    private const int KeepLines = 900;

    private readonly string _path;
    private readonly ILogger<PushLog> _logger;
    private readonly object _gate = new();

    private static readonly JsonSerializerOptions Json = new()
    {
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    public PushLog(MeowPushOptions options, ILogger<PushLog> logger)
    {
        _logger = logger;
        var dir = System.IO.Path.GetDirectoryName(options.RulesFile);
        if (string.IsNullOrEmpty(dir)) dir = "/data";
        _path = System.IO.Path.Combine(dir, "push.log");
    }

    /// <summary>日志文件在哪（路由上是 /etc/meowpush/configs/push.log）</summary>
    public string FilePath => _path;

    /// <summary>记一条。写盘失败只写日志，绝不影响推送本身</summary>
    public void Record(string source, string name, PushRequest req, PushResult result)
    {
        var entry = new PushLogEntry
        {
            At = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"),
            Source = source ?? string.Empty,
            Name = name ?? string.Empty,
            Title = Clip(req.Title, 200),
            Body = Clip(req.Body, 800),
            Level = Clip(req.Level, 32),
            Group = Clip(req.Group, 64),
            Status = result.Status,
            Accepted = result.Accepted,
            Failed = result.Failed,
            Error = Clip(result.ErrorMessage ?? string.Empty, 300)
        };

        lock (_gate)
        {
            try
            {
                var line = JsonSerializer.Serialize(entry, Json) + "\n";
                Trim();
                File.AppendAllText(_path, line, Encoding.UTF8);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "写推送日志失败：{Path}", _path);
            }
        }
    }

    /// <summary>读最近 limit 条，按时间正序（老的在上）</summary>
    public List<PushLogEntry> Read(int limit)
    {
        if (limit <= 0) limit = 200;
        limit = Math.Clamp(limit, 1, 2000);

        List<string> lines;
        lock (_gate)
        {
            try
            {
                if (!File.Exists(_path)) return new List<PushLogEntry>();
                var all = File.ReadAllLines(_path, Encoding.UTF8);
                lines = all.Skip(Math.Max(0, all.Length - limit)).ToList();
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "读推送日志失败：{Path}", _path);
                return new List<PushLogEntry>();
            }
        }

        var result = new List<PushLogEntry>();
        foreach (var line in lines)
        {
            if (line.Length == 0) continue;
            try
            {
                var e = JsonSerializer.Deserialize<PushLogEntry>(line, Json);
                if (e != null) result.Add(e);
            }
            catch (JsonException)
            {
                // 半行（掉电写断）就跳过，不要因为一行烂数据让整页报错
            }
        }
        return result;
    }

    public void Clear()
    {
        lock (_gate)
        {
            try
            {
                if (File.Exists(_path)) File.Delete(_path);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "清空推送日志失败：{Path}", _path);
            }
        }
    }

    /// <summary>文件太大就把前半截丢掉，只留最近 KeepLines 行</summary>
    private void Trim()
    {
        try
        {
            if (!File.Exists(_path)) return;
            var info = new FileInfo(_path);
            if (info.Length <= MaxBytes) return;

            var lines = File.ReadAllLines(_path, Encoding.UTF8);
            var keep = lines.Skip(Math.Max(0, lines.Length - KeepLines)).ToList();
            File.WriteAllLines(_path, keep, Encoding.UTF8);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "裁剪推送日志失败：{Path}", _path);
        }
    }

    private static string Clip(string? value, int max)
    {
        if (string.IsNullOrEmpty(value)) return string.Empty;
        return value.Length <= max ? value : value[..max];
    }
}
