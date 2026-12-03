using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using MeowPushServer.Models;
using MeowPushServer.Options;
using MeowPushServer.Services;

// ============================================================
//  家里软路由 → MeowPush 转发服务
//  职责：接收内网事件（来电 / 告警 / 备份完成）→ 调 MeowPush 一次 HTTP → 手机系统通知
//  说明：业务逻辑全在 Services 里，这里只做 HTTP 编排，换 UI / 换宿主都不用动业务代码
// ============================================================

var builder = WebApplication.CreateBuilder(args);

// ---------- 1. 读配置 ----------
var pushOptions = builder.Configuration.GetSection("MeowPush").Get<MeowPushOptions>() ?? new MeowPushOptions();
builder.Services.AddSingleton(pushOptions);

// ---------- 2. 注册业务服务（单例，不依赖任何 UI）----------
builder.Services.AddSingleton(sp =>
    new KeyRegistry(pushOptions, sp.GetRequiredService<ILogger<KeyRegistry>>()));
builder.Services.AddSingleton(sp =>
    new PushLog(pushOptions, sp.GetRequiredService<ILogger<PushLog>>()));
builder.Services.AddSingleton(sp =>
    new MuteState(pushOptions, sp.GetRequiredService<ILogger<MuteState>>()));
builder.Services.AddSingleton(sp =>
    new RetryQueue(pushOptions, sp.GetRequiredService<ILogger<RetryQueue>>()));
builder.Services.AddSingleton(sp =>
    new MeowPushService(pushOptions,
        sp.GetRequiredService<ILogger<MeowPushService>>(),
        sp.GetRequiredService<PushLog>(),
        sp.GetRequiredService<RetryQueue>()));

// 规则引擎：采集 → 判断 → 推送，跑在后台，和 HTTP 无关
builder.Services.AddSingleton(sp => new MetricsCollector(pushOptions));
builder.Services.AddSingleton(sp =>
    new ProbeCollector(pushOptions, sp.GetRequiredService<ILogger<ProbeCollector>>()));
builder.Services.AddSingleton(sp => new RuleEngine(
    pushOptions,
    sp.GetRequiredService<MetricsCollector>(),
    sp.GetRequiredService<ProbeCollector>(),
    sp.GetRequiredService<KeyRegistry>(),
    sp.GetRequiredService<MeowPushService>(),
    sp.GetRequiredService<MuteState>(),
    sp.GetRequiredService<ILogger<RuleEngine>>()));
builder.Services.AddHostedService<RuleEngineHostedService>();
builder.Services.AddHostedService<RetryWorker>();

var app = builder.Build();

// ---------- 3. 调用口令校验 ----------
// 配了 ApiKey 就要求 X-Api-Key 一致；没配则局域网内裸奔（建议一定要配）
// 例外：本机测试页拿到的「一次性页面令牌」（X-Page-Token，30 分钟有效）也放行，
//       这样网页上不用再手填长期口令，口令只保留在 LuCI 一处
var pageTokens = new System.Collections.Concurrent.ConcurrentDictionary<string, DateTime>();

bool PageTokenValid(HttpContext ctx)
{
    var token = ctx.Request.Headers["X-Page-Token"].ToString();
    if (string.IsNullOrEmpty(token) || !pageTokens.TryGetValue(token, out var expireAt))
    {
        return false;
    }
    if (expireAt <= DateTime.UtcNow)
    {
        pageTokens.TryRemove(token, out _);
        return false;
    }
    return true;
}

string IssuePageToken()
{
    // 顺手清掉过期令牌，避免字典无限增长
    foreach (var kv in pageTokens)
    {
        if (kv.Value <= DateTime.UtcNow)
        {
            pageTokens.TryRemove(kv.Key, out _);
        }
    }

    var token = Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant();
    pageTokens[token] = DateTime.UtcNow.AddMinutes(30);
    return token;
}

// 401 也要回 JSON：网页端的 fetch 一解析空 body 就抛 SyntaxError，看着像服务挂了
IResult UnauthorizedJson() => Results.Json(new
{
    ok = false,
    errorCode = "UNAUTHORIZED",
    errorMessage = "调用口令不对，或网页令牌已过期：脚本请带 X-Api-Key，网页刷新后再试"
}, statusCode: 401);

bool Authorized(HttpContext ctx)
{
    if (string.IsNullOrWhiteSpace(pushOptions.ApiKey))
    {
        return true;
    }
    if (ctx.Request.Headers.TryGetValue("X-Api-Key", out var key) && key == pushOptions.ApiKey)
    {
        return true;
    }
    return PageTokenValid(ctx);
}

// ---------- 4. 健康检查 ----------
app.MapGet("/health", (KeyRegistry registry) =>
{
    var keys = registry.List();
    return Results.Json(new
    {
        status = "ok",
        configured = keys.Count > 0,
        keyCount = keys.Count,
        endpoint = pushOptions.Endpoint,
        level = pushOptions.DefaultLevel,
        ttl = pushOptions.DefaultTtl,
        // 密钥只回显打码后的样子，方便确认「是不是这把我以为的那把」
        keys = keys.Select(k => new { k.Alias, key = KeyRegistry.Mask(k.Key), k.Kind })
    });
});

// ---------- 5. 密钥清单（只读，改密钥请走 LuCI 或 /data/keys.txt）----------
app.MapGet("/api/keys", (HttpContext ctx, KeyRegistry registry) =>
{
    if (!Authorized(ctx)) return UnauthorizedJson();
    return Results.Json(registry.List().Select(k => new { k.Alias, key = KeyRegistry.Mask(k.Key), k.Kind }));
});

// ---------- 6. 通用推送 ----------
app.MapPost("/api/push", async (HttpContext ctx, PushRequest req, KeyRegistry registry, MeowPushService sender) =>
{
    if (!Authorized(ctx)) return UnauthorizedJson();

    // 目标优先级：请求里临时给的密钥 → 别名筛选 → 全部密钥
    var targets = registry.Resolve(req.Aliases, req.Keys);
    if (string.IsNullOrEmpty(req.Source)) req.Source = "脚本";
    if (string.IsNullOrEmpty(req.SourceName)) req.SourceName = "API 调用";
    var result = await sender.SendAsync(req, targets, ctx.RequestAborted);
    return Results.Json(result, statusCode: result.Ok ? 200 : 502);
});

// ---------- 7. 来电提醒专用接口（给 Asterisk 拨号计划直接 curl 调用）----------
app.MapPost("/api/event/call", async (HttpContext ctx, CallEventRequest req, KeyRegistry registry, MeowPushService sender) =>
{
    if (!Authorized(ctx)) return UnauthorizedJson();

    var pushRequest = new PushRequest
    {
        Title = string.IsNullOrWhiteSpace(req.Name) ? "家里来电" : $"来电：{req.Name}",
        Body = $"号码 {req.Number} 已接入 AI 应答",
        Source = "事件",
        SourceName = "来电提醒",
        // time-sensitive：来电属于「现在就得看」，会突破部分免打扰策略
        Level = "time-sensitive",
        // 同一路来电复用 collapse_id，新来电覆盖旧通知，不刷屏
        CollapseId = "incoming-call",
        Group = "call",
        Data = new Dictionary<string, object?>
        {
            ["type"] = "incoming_call",
            ["number"] = req.Number
        }
    };

    var result = await sender.SendAsync(pushRequest, registry.List(), ctx.RequestAborted);
    return Results.Json(result, statusCode: result.Ok ? 200 : 502);
});

// ---------- 7.5 规则引擎：采集值 / 规则读写 / 立即求值 ----------
// 变量面板和 dry-run 是为了解决"规则写完不触发，却不知道为什么"
app.MapGet("/api/metrics", (HttpContext ctx, MetricsCollector collector, ProbeCollector probes) =>
{
    if (!Authorized(ctx)) return UnauthorizedJson();

    var snap = collector.Collect();
    // 探活值不随这次现场采集走，用最近一次缓存叠上去
    probes.Overlay(snap);
    return Results.Json(new
    {
        at = snap.At.ToString("HH:mm:ss"),
        numbers = snap.Numbers,
        // 变量清单带着中文说明一起下发，网页右侧按它逐条对应显示，顺序也由它决定
        vars = VariableCatalog.Items.Select(i => new
        {
            i.Name,
            i.Label,
            i.Unit,
            i.Group,
            i.Str,
            value = snap.Numbers.TryGetValue(i.Name, out var v) ? v : (double?)null,
            text = snap.Strings.TryGetValue(i.Name, out var t) ? t : (string?)null
        }),
        eventFields = VariableCatalog.EventFields.Select(i => new { i.Name, i.Label, i.Group }),
        hosts = snap.Hosts.Select(h => new { h.Ip, h.Mac, h.Name, h.Iface }),
        containers = snap.Containers.Select(c => new { c.Name, c.State }),
        warnings = snap.Warnings
    });
});

app.MapGet("/api/rules", (HttpContext ctx, RuleEngine engine) =>
{
    if (!Authorized(ctx)) return UnauthorizedJson();
    var text = engine.ReadRulesText();
    ctx.Response.Headers["X-Rules-Hash"] = RulesHash(text);
    return Results.Text(text, "text/plain; charset=utf-8");
});

// 保存规则：先解析校验，语法不过关直接回 400 + 行号，不写文件
app.MapPut("/api/rules", async (HttpContext ctx, RuleEngine engine) =>
{
    if (!Authorized(ctx)) return UnauthorizedJson();

    using var reader = new StreamReader(ctx.Request.Body, Encoding.UTF8);
    var text = await reader.ReadToEndAsync(ctx.RequestAborted);

    // 挡住「旧页面把别处刚改的内容覆盖掉」：网页保存时带上打开那一刻的指纹
    var force = ctx.Request.Headers["X-Force"].ToString() == "1";
    var baseHash = ctx.Request.Headers["X-Base-Hash"].ToString();
    var nowHash = RulesHash(engine.ReadRulesText());

    if (!force && baseHash.Length > 0 && nowHash.Length > 0 && baseHash != nowHash)
    {
        return Results.Json(new
        {
            ok = false,
            conflict = true,
            errorMessage = "规则文件在这之后被别处（另一个页面或脚本）改过，直接保存会把它覆盖掉。先点「重新载入」看一眼，确认要覆盖再点一次保存。"
        }, statusCode: 409);
    }

    try
    {
        var count = engine.SaveRulesText(text);
        return Results.Json(new { ok = true, count });
    }
    catch (RuleParseException ex)
    {
        return Results.Json(new { ok = false, line = ex.Line, errorMessage = ex.Message }, statusCode: 400);
    }
});

app.MapPost("/api/rules/eval", async (HttpContext ctx, RuleEngine engine) =>
{
    if (!Authorized(ctx)) return UnauthorizedJson();

    // 带 body 就只求值这一段（网页上每张卡片自己的「求值」按钮）；
    // 不带 body 就是整份求值
    using var reader = new StreamReader(ctx.Request.Body, Encoding.UTF8);
    var text = (await reader.ReadToEndAsync(ctx.RequestAborted)).Trim();

    var rules = text.Length > 0 ? engine.DryRunText(text) : engine.DryRun();
    return Results.Json(new { ok = true, rules });
});

// ---------- 7.55 单条试发：不看条件不看冷却，直接把这一块的 notify 发出去 ----------
// 求值只算不推；「试发」是真推一次，用来确认手机端能收到
app.MapPost("/api/rules/test", async (HttpContext ctx, RuleEngine engine) =>
{
    if (!Authorized(ctx)) return UnauthorizedJson();

    using var reader = new StreamReader(ctx.Request.Body, Encoding.UTF8);
    var text = (await reader.ReadToEndAsync(ctx.RequestAborted)).Trim();
    if (text.Length == 0)
    {
        return Results.Json(new { ok = false, errorMessage = "请求体为空：把要试发的那条规则文本发过来" }, statusCode: 400);
    }

    var (ok, error, sent) = await engine.TestSendTextAsync(text, ctx.RequestAborted);
    return Results.Json(new { ok, errorMessage = error, sent }, statusCode: ok ? 200 : 400);
});

// ---------- 7.56 全局静音（维护模式） ----------
app.MapGet("/api/mute", (HttpContext ctx, MuteState mute) =>
{
    if (!Authorized(ctx)) return UnauthorizedJson();
    return Results.Json(new
    {
        ok = true,
        muted = mute.IsMuted,
        until = mute.Until?.ToString("HH:mm"),
        minutesLeft = mute.MinutesLeft,
        note = mute.Note
    });
});

app.MapPost("/api/mute", async (HttpContext ctx, MuteState mute) =>
{
    if (!Authorized(ctx)) return UnauthorizedJson();

    var minutes = 60;
    var note = string.Empty;
    if (ctx.Request.ContentLength is > 0)
    {
        try
        {
            using var doc = JsonDocument.Parse(await new StreamReader(ctx.Request.Body, Encoding.UTF8)
                .ReadToEndAsync(ctx.RequestAborted));
            if (doc.RootElement.TryGetProperty("minutes", out var m) && m.TryGetInt32(out var mv)) minutes = mv;
            if (doc.RootElement.TryGetProperty("note", out var n)) note = n.GetString() ?? string.Empty;
        }
        catch (JsonException)
        {
            // body 写坏了就用默认 60 分钟
        }
    }

    mute.Mute(minutes, note);
    return Results.Json(new { ok = true, muted = true, minutesLeft = mute.MinutesLeft });
});

app.MapDelete("/api/mute", (HttpContext ctx, MuteState mute) =>
{
    if (!Authorized(ctx)) return UnauthorizedJson();
    mute.Clear();
    return Results.Json(new { ok = true, muted = false });
});


// ---------- 7.6 推送历史：谁在什么时间推了什么，成没成 ----------
// 只记本地历史，规则删了、改了名都不影响已经写下的记录
app.MapGet("/api/log", (HttpContext ctx, PushLog log) =>
{
    if (!Authorized(ctx)) return UnauthorizedJson();

    var limit = 200;
    if (int.TryParse(ctx.Request.Query["limit"].ToString(), out var n)) limit = n;

    var entries = log.Read(limit);
    return Results.Json(new { ok = true, count = entries.Count, entries });
});

app.MapDelete("/api/log", (HttpContext ctx, PushLog log) =>
{
    if (!Authorized(ctx)) return UnauthorizedJson();
    log.Clear();
    return Results.Json(new { ok = true });
});

// ---------- 8. Web 界面（http://路由IP:8091/）----------
// 单页 + 左侧目录栏：消息发送测试 / 规则引擎 / 设备与容器 / 日志 / 语法速查
// 配了 WebUser + WebPassword 就走 HTTP Basic 认证，两个都留空则不校验（局域网直连）
app.MapGet("/", (HttpContext ctx) =>
{
    if (!WebAuthorized(ctx))
    {
        return Challenge(ctx);
    }

    var html = ShellPage
        .Replace("__PAGE_TOKEN__", IssuePageToken())
        .Replace("__DEFAULT_LEVEL__", string.IsNullOrWhiteSpace(pushOptions.DefaultLevel) ? "active" : pushOptions.DefaultLevel)
        .Replace("__DEFAULT_TTL__", pushOptions.DefaultTtl.ToString())
        .Replace("__DEFAULT_GROUP__", pushOptions.DefaultGroup ?? string.Empty);

    return Results.Content(html, "text/html; charset=utf-8");
});

// 老链接 /rules 还有人收藏着，直接跳到新界面的规则页
app.MapGet("/rules", (HttpContext ctx) =>
{
    if (!WebAuthorized(ctx))
    {
        return Challenge(ctx);
    }
    return Results.Redirect("/#rules");
});

app.Run();

// ---------- 9. 网页账号密码校验 ----------
// 规则文本的短指纹，用来判断「我打开页面之后，文件有没有被别处改过」
string RulesHash(string text)
{
    if (string.IsNullOrEmpty(text)) return string.Empty;
    var bytes = SHA1.HashData(Encoding.UTF8.GetBytes(text));
    return Convert.ToHexString(bytes)[..16].ToLowerInvariant();
}

bool WebAuthorized(HttpContext ctx)
{
    if (string.IsNullOrWhiteSpace(pushOptions.WebUser) || string.IsNullOrEmpty(pushOptions.WebPassword))
    {
        return true;
    }

    var header = ctx.Request.Headers.Authorization.ToString();
    if (!header.StartsWith("Basic ", StringComparison.OrdinalIgnoreCase))
    {
        return false;
    }

string decoded;
    try
    {
        decoded = Encoding.UTF8.GetString(Convert.FromBase64String(header[6..].Trim()));
    }
    catch
    {
        return false;
    }

    var idx = decoded.IndexOf(':');
    if (idx < 0)
    {
        return false;
    }

    // 定长比较，避免时序侧信道
    return CryptographicOperations.FixedTimeEquals(
               Encoding.UTF8.GetBytes(decoded[..idx]),
               Encoding.UTF8.GetBytes(pushOptions.WebUser))
           & CryptographicOperations.FixedTimeEquals(
               Encoding.UTF8.GetBytes(decoded[(idx + 1)..]),
               Encoding.UTF8.GetBytes(pushOptions.WebPassword));
}

// 401 + 浏览器弹登录框（realm 用 ASCII，中文会乱码）
IResult Challenge(HttpContext ctx)
{
    ctx.Response.Headers.WWWAuthenticate = "Basic realm=\"meowpush\"";
    return Results.Text("需要登录", "text/plain; charset=utf-8", statusCode: 401);
}

/// <summary>来电事件请求体</summary>
public sealed class CallEventRequest
{
    /// <summary>来电号码</summary>
    public string Number { get; set; } = string.Empty;

    /// <summary>通讯录备注名，可空</summary>
    public string Name { get; set; } = string.Empty;
}

