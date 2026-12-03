using System.Net;
using System.Text;
using System.Text.Json;
using MeowPushServer.Models;
using MeowPushServer.Options;

namespace MeowPushServer.Services;

/// <summary>
/// 调 MeowPush 的发送接口。
///   POST https://send.meowpush.com/  Content-Type: application/json
///   单条：{"key":"mp_xxx","title":"...","body":"..."}
///   批量：{"keys":["mp_xxx","mp_yyy"], ...}   ← 最多 50 个，且不能和 key 混用
/// 响应：{"notification_id":"...","accepted":1,"failed":0,"results":[{...}]}
/// 注意：accepted 只代表上游（APNs / FCM / HMS）收下了，不等于手机一定弹出来了。
/// </summary>
public sealed class MeowPushService
{
    private const int MaxBatch = 50;
    private static readonly HashSet<string> ValidLevels = new(StringComparer.OrdinalIgnoreCase)
    {
        "passive", "active", "time-sensitive"
    };

    private readonly MeowPushOptions _options;
    private readonly ILogger<MeowPushService> _logger;
    private readonly PushLog _history;
    private readonly RetryQueue? _retry;
    private readonly HttpClient _http;

    public MeowPushService(MeowPushOptions options, ILogger<MeowPushService> logger, PushLog history,
                           RetryQueue? retry = null)
    {
        _options = options;
        _logger = logger;
        _history = history;
        _retry = retry;
        // 不跟随重定向：接口地址若被劫持到别处，宁可报错也不要把密钥发过去
        _http = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false })
        {
            Timeout = TimeSpan.FromSeconds(Math.Clamp(options.TimeoutSeconds, 5, 120))
        };
    }

    /// <summary>按目标密钥发一条通知；超过 50 个自动分批。进出都在这里记一笔历史</summary>
    public async Task<PushResult> SendAsync(PushRequest request, IReadOnlyList<KeyEntry> targets, CancellationToken ct = default)
    {
        PushResult result;
        try
        {
            result = await SendCoreAsync(request, targets, ct).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "发送过程异常");
            result = PushResult.Failure("INTERNAL", ex.Message);
        }

        // 无论成没成、哪怕是因为没填密钥被本地拦下，都留一条记录
        _history.Record(request.Source, request.SourceName, request, result);

        // 网络类失败排进重试队列；重试自己不要再排队，试发是手动行为也不排
        if (_retry != null && request.Source is not ("重试" or "试发") && RetryQueue.IsTransient(result))
        {
            _retry.Enqueue(request, result);
        }

        return result;
    }

    private async Task<PushResult> SendCoreAsync(PushRequest request, IReadOnlyList<KeyEntry> targets, CancellationToken ct)
    {
        if (targets.Count == 0)
        {
            return PushResult.Failure("NO_TARGET", "没有可用的推送密钥：先在 LuCI 里填一个「别名=mpdv...」");
        }

        // 本地先做一次形状检查：MeowPush 的 Push Key 一定以 mp 开头
        //（mpdv 设备 / mpap 应用 / mpgrp 设备组）。别的平台的 key、账号 API Key 拿来推只会换回
        // 一个 upstream 的 unknown_key，不如在这里就说清楚该去哪复制。
        if (!targets.Any(t => t.Key.StartsWith("mp", StringComparison.OrdinalIgnoreCase)))
        {
            return PushResult.Failure("INVALID_KEY_FORMAT",
                "这不像 MeowPush 的 Push Key：正确的一串以 mpdv（设备）/ mpap（应用）/ mpgrp（设备组）开头，" +
                "去 MeowPush App → Push Keys 里点复制按钮拿完整的一串");
        }

        if (string.IsNullOrWhiteSpace(request.Title) && string.IsNullOrWhiteSpace(request.Body))
        {
            return PushResult.Failure("EMPTY_MESSAGE", "标题和正文不能同时为空");
        }

        var results = new List<PushTargetResult>();
        string? notificationId = null;
        string? lastError = null;
        var accepted = 0;
        var failed = 0;

        foreach (var chunk in targets.Chunk(MaxBatch))
        {
            var one = await SendChunkAsync(request, chunk, ct).ConfigureAwait(false);
            notificationId ??= one.NotificationId;
            accepted += one.Accepted;
            failed += one.Failed;
            results.AddRange(one.Results);

            if (!one.Ok)
            {
                lastError = $"{one.ErrorCode}:{one.ErrorMessage}";
            }
        }

        if (accepted == 0)
        {
            var reason = results.FirstOrDefault(r => !string.IsNullOrWhiteSpace(r.Reason))?.Reason;
            var message = Explain(reason) ?? lastError ?? "全部目标都投递失败";
            return PushResult.Failure(reason ?? "ALL_FAILED", message, results);
        }

        return failed == 0
            ? PushResult.Success(notificationId, accepted, results)
            : PushResult.Partial(notificationId, accepted, failed, results);
    }

    private async Task<PushResult> SendChunkAsync(PushRequest request, KeyEntry[] chunk, CancellationToken ct)
    {
        var payload = BuildPayload(request, chunk);

        using var httpRequest = new HttpRequestMessage(HttpMethod.Post, _options.Endpoint)
        {
            Content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json")
        };

        HttpResponseMessage resp;
        try
        {
            resp = await _http.SendAsync(httpRequest, ct).ConfigureAwait(false);
        }
        catch (TaskCanceledException) when (!ct.IsCancellationRequested)
        {
            return PushResult.Failure("TIMEOUT", "请求 MeowPush 超时");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "请求 MeowPush 失败");

            // 最常见的原因是「推送接口地址」被改坏了：域名根本不存在，报错却只有一句
            // Name or service not known，看不出是配置问题。这里直接说人话。
            var message = ex.Message.Contains("Name or service not known", StringComparison.OrdinalIgnoreCase)
                          || ex.Message.Contains("No such host", StringComparison.OrdinalIgnoreCase)
                          || ex.Message.Contains("nodename nor servname", StringComparison.OrdinalIgnoreCase)
                ? $"域名解析失败：当前接口地址是 {_options.Endpoint}，正确值是 https://send.meowpush.com/"
                : ex.Message;

            return PushResult.Failure("NETWORK", message);
        }

        using (resp)
        {
            var body = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);

            if (!resp.IsSuccessStatusCode)
            {
                // MeowPush 在「密钥无效」这类情况下也会用 4xx 带标准结果体返回，
                // 能按结果解析就解析，至少能把每个目标的 reason（如 unknown_key）透出来
                if (body.Contains("\"results\"", StringComparison.Ordinal) || body.Contains("\"accepted\"", StringComparison.Ordinal))
                {
                    try
                    {
                        var parsed = ParseSuccess(body, chunk);
                        _logger.LogWarning("MeowPush 返回 {Status}，按结果体处理：{Status2}", (int)resp.StatusCode, parsed.Status);
                        return parsed;
                    }
                    catch (JsonException)
                    {
                        // 落到下面的错误分支
                    }
                }

                var (code, message) = ReadError(body);
                // 429 有 Retry-After，原样透出，方便脚本自己退避
                if (resp.StatusCode == HttpStatusCode.TooManyRequests)
                {
                    var retryAfter = resp.Headers.RetryAfter?.Delta?.TotalSeconds
                                     ?? (resp.Headers.RetryAfter?.Date - DateTimeOffset.UtcNow)?.TotalSeconds;
                    message = $"{message}（{retryAfter ?? 0:0} 秒后再试）";
                }
                _logger.LogWarning("MeowPush 返回 {Status}: {Code} {Message}", (int)resp.StatusCode, code, message);
                return PushResult.Failure(code, message);
            }

            try
            {
                return ParseSuccess(body, chunk);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "解析 MeowPush 响应失败: {Body}", body);
                return PushResult.Failure("PARSE_FAILED", "响应不是合法 JSON");
            }
        }
    }

    /// <summary>拼请求体；字段名严格按 MeowPush 文档（下划线风格）</summary>
    private Dictionary<string, object?> BuildPayload(PushRequest request, KeyEntry[] chunk)
    {
        var payload = new Dictionary<string, object?>();

        if (chunk.Length == 1)
        {
            payload["key"] = chunk[0].Key;
        }
        else
        {
            payload["keys"] = chunk.Select(k => k.Key).ToArray();
        }

        if (!string.IsNullOrWhiteSpace(request.Title))
        {
            payload["title"] = Clip(request.Title, 256);
        }
        if (!string.IsNullOrWhiteSpace(request.Subtitle))
        {
            payload["subtitle"] = Clip(request.Subtitle, 256);
        }
        if (!string.IsNullOrWhiteSpace(request.Body))
        {
            payload["body"] = Clip(request.Body, 4000);
        }

        var level = string.IsNullOrWhiteSpace(request.Level) ? _options.DefaultLevel : request.Level;
        payload["level"] = ValidLevels.Contains(level) ? level.ToLowerInvariant() : "active";

        if (request.Badge is >= 0 and <= 99)
        {
            payload["badge"] = request.Badge.Value;
        }

        var icon = string.IsNullOrWhiteSpace(request.Image) ? _options.DefaultIcon : request.Image;
        if (!string.IsNullOrWhiteSpace(icon))
        {
            payload["image"] = icon;
        }
        if (!string.IsNullOrWhiteSpace(request.Url))
        {
            payload["url"] = request.Url;
        }

        var group = string.IsNullOrWhiteSpace(request.Group) ? _options.DefaultGroup : request.Group;
        if (!string.IsNullOrWhiteSpace(group))
        {
            payload["group"] = Clip(group, 64);
        }
        if (!string.IsNullOrWhiteSpace(request.CollapseId))
        {
            payload["collapse_id"] = Clip(request.CollapseId, 32);
        }

        var ttl = request.Ttl ?? _options.DefaultTtl;
        payload["ttl"] = Math.Clamp(ttl, 0, 2419200);

        if (request.Data is { Count: > 0 })
        {
            payload["data"] = request.Data;
        }

        return payload;
    }

    private static PushResult ParseSuccess(string body, KeyEntry[] chunk)
    {
        using var doc = JsonDocument.Parse(body);
        var root = doc.RootElement;

        var notificationId = root.TryGetProperty("notification_id", out var nid) ? nid.GetString() : null;
        var accepted = root.TryGetProperty("accepted", out var a) && a.TryGetInt32(out var ai) ? ai : 0;
        var failed = root.TryGetProperty("failed", out var f) && f.TryGetInt32(out var fi) ? fi : 0;

        var results = new List<PushTargetResult>();
        if (root.TryGetProperty("results", out var arr) && arr.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in arr.EnumerateArray())
            {
                results.Add(new PushTargetResult
                {
                    Key = KeyRegistry.Mask(item.TryGetProperty("key", out var k) ? k.GetString() ?? "" : ""),
                    Status = item.TryGetProperty("status", out var s) ? s.GetString() ?? "" : "",
                    Transport = item.TryGetProperty("transport", out var t) ? t.GetString() : null,
                    MessageId = item.TryGetProperty("message_id", out var m) ? m.GetString() : null,
                    Reason = item.TryGetProperty("reason", out var r) ? r.GetString() : null
                });
            }
        }

        return accepted > 0 && failed == 0
            ? PushResult.Success(notificationId, accepted, results)
            : accepted > 0
                ? PushResult.Partial(notificationId, accepted, failed, results)
                : PushResult.Failure("DELIVERY_FAILED", $"全部 {chunk.Length} 个目标都失败", results);
    }

    private static (string Code, string Message) ReadError(string body)
    {
        try
        {
            using var doc = JsonDocument.Parse(body);
            if (doc.RootElement.TryGetProperty("error", out var err))
            {
                var code = err.TryGetProperty("code", out var c) ? c.GetString() ?? "ERROR" : "ERROR";
                var message = err.TryGetProperty("message", out var m) ? m.GetString() ?? "" : "";
                return (code, message);
            }
        }
        catch (JsonException)
        {
            // 非 JSON 错误页，直接截断返回
        }
        return ("HTTP_ERROR", body.Length > 300 ? body[..300] : body);
    }

    private static string Clip(string value, int max) => value.Length <= max ? value : value[..max];

    /// <summary>把 MeowPush 的失败原因翻译成能直接照做的中文提示</summary>
    private static string? Explain(string? reason) => reason switch
    {
        "unknown_key" => "推送密钥不存在或已被删除，去 MeowPush App 里重新复制一把",
        "invalid_key" or "unauthorized" => "推送密钥无效，检查有没有多复制空格或少了字符",
        "quota_exceeded" => "这把密钥今天的推送配额已经用完，明天再试或换一把",
        "rate_limited" => "触发限流，稍等几秒再发",
        "no_device" or "device_not_found" => "这把密钥下没有可投递的设备，检查 App 里的接收设备设置",
        "payload_too_large" => "内容太长，标题最多 256 字、正文最多 4000 字",
        _ => null
    };
}
