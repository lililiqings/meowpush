namespace MeowPushServer.Models;

/// <summary>一个推送密钥（MeowPush 的 Device / Group / Application Push Key）</summary>
public sealed class KeyEntry
{
    /// <summary>别名，来自 keys.txt 的「别名=key」左半部分</summary>
    public string Alias { get; init; } = string.Empty;

    /// <summary>Push Key 原文，只在服务端内部使用，任何接口都不返回全量</summary>
    public string Key { get; init; } = string.Empty;

    /// <summary>按前缀猜的类型：device / group / application / unknown</summary>
    public string Kind =>
        Key.StartsWith("mpap", StringComparison.Ordinal) ? "application"
        : Key.StartsWith("mpdv", StringComparison.Ordinal) ? "device"
        : Key.StartsWith("mpgrp", StringComparison.Ordinal) || Key.StartsWith("mpg", StringComparison.Ordinal) ? "group"
        : "unknown";
}

/// <summary>业务侧推送请求（对外 JSON 接口的请求体）</summary>
public sealed class PushRequest
{
    /// <summary>标题，1~256 字符</summary>
    public string Title { get; set; } = string.Empty;

    /// <summary>副标题，1~256 字符（各平台呈现方式不同）</summary>
    public string Subtitle { get; set; } = string.Empty;

    /// <summary>正文，1~4000 字符；只有它也不是必填，但标题和正文至少要有一个</summary>
    public string Body { get; set; } = string.Empty;

    /// <summary>级别：passive / active / time-sensitive，留空用配置里的默认值</summary>
    public string Level { get; set; } = string.Empty;

    /// <summary>点击通知打开链接</summary>
    public string Url { get; set; } = string.Empty;

    /// <summary>通知图片（HTTPS）</summary>
    public string Image { get; set; } = string.Empty;

    /// <summary>角标数字，0~99，0 表示清空</summary>
    public int? Badge { get; set; }

    /// <summary>分组名，同组折叠</summary>
    public string Group { get; set; } = string.Empty;

    /// <summary>替换标识，相同值的新通知会覆盖旧的（来电提醒就靠它防刷屏）</summary>
    public string CollapseId { get; set; } = string.Empty;

    /// <summary>存活秒数，0~2419200</summary>
    public int? Ttl { get; set; }

    /// <summary>透传给 App 的自定义数据</summary>
    public Dictionary<string, object?>? Data { get; set; }

    /// <summary>只推给指定别名（keys.txt 里的别名），留空推全部</summary>
    public List<string>? Aliases { get; set; }

    /// <summary>临时指定密钥（前端页面/脚本一次性用），与 Aliases 二选一</summary>
    public List<string>? Keys { get; set; }

    // 下面两个只在本地写推送日志时用，不会发给 MeowPush（谁触发的这次推送）
    public string Source { get; set; } = string.Empty;
    public string SourceName { get; set; } = string.Empty;
}

/// <summary>单台设备的投递结果（对应 MeowPush 响应里的 results[]）</summary>
public sealed class PushTargetResult
{
    public string Key { get; init; } = string.Empty;
    public string Status { get; init; } = string.Empty;
    public string? Transport { get; init; }
    public string? MessageId { get; init; }
    public string? Reason { get; init; }
}

/// <summary>一次推送的汇总结果</summary>
public sealed class PushResult
{
    /// <summary>全部成功才算 true；部分成功请同时看 status</summary>
    public bool Ok { get; init; }

    /// <summary>ok / partial / failed</summary>
    public string Status { get; init; } = "ok";

    public string? NotificationId { get; init; }
    public int Accepted { get; init; }
    public int Failed { get; init; }
    public string? ErrorCode { get; init; }
    public string? ErrorMessage { get; init; }
    public List<PushTargetResult> Results { get; init; } = new();

    public static PushResult Success(string? notificationId, int accepted, IReadOnlyList<PushTargetResult> results) => new()
    {
        Ok = true,
        Status = "ok",
        NotificationId = notificationId,
        Accepted = accepted,
        Failed = 0,
        Results = results.ToList()
    };

    public static PushResult Partial(string? notificationId, int accepted, int failed, IReadOnlyList<PushTargetResult> results) => new()
    {
        Ok = true,
        Status = "partial",
        NotificationId = notificationId,
        Accepted = accepted,
        Failed = failed,
        Results = results.ToList()
    };

    public static PushResult Failure(string code, string message, IReadOnlyList<PushTargetResult>? results = null) => new()
    {
        Ok = false,
        Status = "failed",
        ErrorCode = code,
        ErrorMessage = message,
        Results = results?.ToList() ?? new List<PushTargetResult>()
    };
}
