using System.Text;
using System.Text.Json;
using MeowPushServer.Models;
using MeowPushServer.Options;

namespace MeowPushServer.Services;

/// <summary>单条规则的运行状态，落盘后重启不误报</summary>
internal sealed class RuleState
{
    /// <summary>连续成立的采集次数（if + hold 用）</summary>
    public int HoldCount { get; set; }

    /// <summary>已经推过、还没恢复（防止温度一直高的时候每轮都推）</summary>
    public bool Fired { get; set; }

    /// <summary>上次推送时间（规则级冷却）</summary>
    public DateTime? LastPush { get; set; }

    /// <summary>上次周期推送时间（every 用）</summary>
    public DateTime? LastEvery { get; set; }

    /// <summary>at 规则最后一次触发的日期（yyyy-MM-dd），用来保证一天只推一次</summary>
    public string LastAtDay { get; set; } = string.Empty;

    /// <summary>按「事件主体」记的冷却，新设备各自算：mac / 容器名</summary>
    public Dictionary<string, DateTime> SubjectPush { get; set; } = new(StringComparer.OrdinalIgnoreCase);
}

/// <summary>规则求值结果（给网页的 dry-run 用）</summary>
internal sealed class RuleVerdict
{
    public int Line { get; init; }

    /// <summary>这条规则所在块的起始行：网页上按它把结果对回卡片</summary>
    public int BlockLine { get; init; }

    public string Kind { get; init; } = string.Empty;
    public string Source { get; init; } = string.Empty;

    /// <summary>规则里第一条 notify 的标题，网页拿它当卡片抬头</summary>
    public string Title { get; init; } = string.Empty;

    /// <summary>这条规则是不是被 # 停用 关掉了</summary>
    public bool Disabled { get; init; }

    /// <summary>这一块是语法错，压根没解析成规则</summary>
    public bool Error { get; init; }

    public bool WouldPush { get; init; }
    public string Reason { get; init; } = string.Empty;
    public string Preview { get; init; } = string.Empty;
}

/// <summary>
/// 规则引擎：每 tick 采一次指标 → 按规则判断 → 需要时调 MeowPush。
/// 与 HTTP 层无关，可以单独跑、单独测。规则文件改了自动重载，不用重启容器。
/// </summary>
internal sealed class RuleEngine
{
    private readonly MeowPushOptions _opt;
    private readonly MetricsCollector _collector;
    private readonly ProbeCollector _probes;
    private readonly KeyRegistry _registry;
    private readonly MeowPushService _sender;
    private readonly MuteState _mute;
    private readonly ILogger<RuleEngine> _log;

    private readonly object _gate = new();
    private List<Rule> _rules = new();

    /// <summary>按块切开的原文：坏块留着报警，好块照常执行</summary>
    private List<RuleBlock> _blocks = new();
    private string _rulesText = string.Empty;
    private DateTime _rulesStamp = DateTime.MinValue;
    private Dictionary<string, RuleState> _states = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>上次落盘的状态 JSON，用来判断要不要再写一次</summary>
    private string _lastStateJson = string.Empty;

    /// <summary>当前规则文件里的语法错误，一条一句，带行号</summary>
    public List<string> ParseErrors { get; private set; } = new();

    /// <summary>上一轮的设备清单：用来 diff 出 net.join / net.leave</summary>
    private Dictionary<string, NetHost>? _knownHosts;

    /// <summary>上一轮的容器状态：用来 diff 出 docker.stop / docker.start</summary>
    private Dictionary<string, string>? _knownContainers;

    public RuleEngine(MeowPushOptions opt, MetricsCollector collector, ProbeCollector probes,
                      KeyRegistry registry, MeowPushService sender, MuteState mute, ILogger<RuleEngine> log)
    {
        _opt = opt; _collector = collector; _probes = probes;
        _registry = registry; _sender = sender; _mute = mute; _log = log;
    }

    /// <summary>最近一次采集的快照，网页用它显示实时变量</summary>
    public MetricSnapshot LastSnapshot { get; private set; } = new();

    public DateTime? LastTickAt { get; private set; }
    public string? LastError { get; private set; }
    public int RuleCount { get { lock (_gate) return _rules.Count; } }

    /// <summary>规则文件里的块数（含语法错的块），网页上「N 条规则」按它算</summary>
    public int RuleBlockCount { get { lock (_gate) return _blocks.Count; } }

    // ============================================================
    //  规则文件读写
    // ============================================================

    public string ReadRulesText()
    {
        lock (_gate) return _rulesText;
    }

    /// <summary>保存规则：先解析校验，通过了才落盘，避免把坏规则写进去</summary>
    public int SaveRulesText(string text)
    {
        var parsed = RuleParser.Parse(text);   // 语法错直接抛，由 HTTP 层转成 400
        var blocks = RuleParser.ParseBlocks(text);

        var dir = Path.GetDirectoryName(_opt.RulesFile);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

        var tmp = _opt.RulesFile + ".tmp";
        File.WriteAllText(tmp, text, new UTF8Encoding(false));
        File.Move(tmp, _opt.RulesFile, overwrite: true);

        lock (_gate)
        {
            _blocks = blocks;
            _rules = parsed;
            _rulesText = text;
            _rulesStamp = File.Exists(_opt.RulesFile) ? File.GetLastWriteTimeUtc(_opt.RulesFile) : DateTime.MinValue;
        }

        PruneStates(parsed);
        RefreshParseErrors();
        _log.LogInformation("规则已更新：{Count} 条", parsed.Count);
        return parsed.Count;
    }

    /// <summary>规则文件被外部改动（比如手工 scp）时自动重载</summary>
    private void ReloadIfChanged()
    {
        try
        {
            if (!File.Exists(_opt.RulesFile))
            {
                SeedDefaultRules();
                return;
            }

            var stamp = File.GetLastWriteTimeUtc(_opt.RulesFile);
            lock (_gate)
            {
                if (stamp == _rulesStamp && _rules.Count > 0) return;
            }

            var text = File.ReadAllText(_opt.RulesFile);

            // 空文件（init 脚本的 touch、用户清空）一律补回默认模板
            if (string.IsNullOrWhiteSpace(text))
            {
                SeedDefaultRules();
                return;
            }

            // 容错解析：某一块写错只让那一块失效，其余规则照常跑
            var blocks = RuleParser.ParseBlocks(text);
            var parsed = blocks.SelectMany(b => b.Rules).ToList();

            lock (_gate)
            {
                _blocks = blocks;
                _rules = parsed;
                _rulesText = text;
                _rulesStamp = stamp;
            }

            PruneStates(parsed);
            RefreshParseErrors();
            _log.LogInformation("规则文件变化，已重载 {Count} 条（{Bad} 块语法错）",
                parsed.Count, blocks.Count(b => b.Broken));
        }
        catch (Exception ex)
        {
            LastError = "规则文件有问题：" + ex.Message;
            _log.LogWarning(ex, "规则重载失败，继续用上一版");
        }
    }

    private void SeedDefaultRules()
    {
        try
        {
            var text = DefaultRules;
            var dir = Path.GetDirectoryName(_opt.RulesFile);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            File.WriteAllText(_opt.RulesFile, text, new UTF8Encoding(false));

            var parsed = RuleParser.Parse(text);
            lock (_gate)
            {
                _blocks = RuleParser.ParseBlocks(text);
                _rules = parsed;
                _rulesText = text;
                _rulesStamp = File.GetLastWriteTimeUtc(_opt.RulesFile);
            }
            RefreshParseErrors();
            _log.LogInformation("已写入默认规则模板：{Count} 条", parsed.Count);
        }
        catch (Exception ex)
        {
            LastError = "写默认规则失败：" + ex.Message;
        }
    }

    /// <summary>刷新「哪些块写错了」的清单，网页顶部和小喇叭都靠它</summary>
    private void RefreshParseErrors()
    {
        List<string> errs;
        lock (_gate)
        {
            errs = _blocks.Where(b => b.Broken)
                          .Select(b => $"第 {b.ErrorLine} 行：{b.Error}")
                          .ToList();
        }
        ParseErrors = errs;
    }

    /// <summary>规则删掉后，遗留状态一并清掉，避免状态文件越滚越大</summary>
    private void PruneStates(List<Rule> rules)
    {
        var keys = rules.Select(r => r.Key).ToHashSet();
        lock (_gate)
        {
            foreach (var k in _states.Keys.Where(k => !keys.Contains(k)).ToList())
            {
                _states.Remove(k);
            }
            LoadStates(rules);
            SaveStates();
        }
    }

    private void LoadStates(List<Rule> rules)
    {
        if (!File.Exists(_opt.RuleStateFile)) return;

        try
        {
            var json = File.ReadAllText(_opt.RuleStateFile);
            var loaded = JsonSerializer.Deserialize<Dictionary<string, RuleState>>(json);
            if (loaded == null) return;

            foreach (var r in rules)
            {
                if (loaded.TryGetValue(r.Key, out var st)) _states[r.Key] = st;
            }
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "状态文件读不了，从干净状态开始");
        }
    }

    private void SaveStates()
    {
        string json;
        lock (_gate) json = JsonSerializer.Serialize(_states);

        // 内容没变就别写盘：采集周期调到 1 秒时，这里是唯一会磨损闪存的地方
        if (json == _lastStateJson) return;

        try
        {
            var dir = Path.GetDirectoryName(_opt.RuleStateFile);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            File.WriteAllText(_opt.RuleStateFile, json, new UTF8Encoding(false));
            _lastStateJson = json;
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "状态落盘失败");
        }
    }

    // ============================================================
    //  主循环
    // ============================================================

    public async Task TickAsync(CancellationToken ct = default)
    {
        ReloadIfChanged();

        MetricSnapshot snap;
        try
        {
            snap = _collector.Collect();
        }
        catch (Exception ex)
        {
            LastError = "采集失败：" + ex.Message;
            _log.LogWarning(ex, "采集失败");
            return;
        }

        LastSnapshot = snap;
        LastTickAt = DateTime.Now;

        var notes = new List<string>(snap.Warnings);
        if (ParseErrors.Count > 0)
        {
            notes.Add("规则语法错误：" + string.Join("；", ParseErrors));
        }
        LastError = notes.Count > 0 ? string.Join("；", notes) : null;

        var events = BuildEvents(snap);

        // 探活（TCP / HTTP / 外网 IP）配了才跑；失败只记警告，不影响主循环
        try
        {
            var probeEvents = await _probes.CollectAsync(snap, ct).ConfigureAwait(false);
            foreach (var pe in probeEvents)
            {
                events.Add(new RuleEvent { Name = pe.Name, Subject = pe.Subject, Fields = pe.Fields });
            }
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "探活失败");
            notes.Add("探活：" + ex.Message);
            LastError = string.Join("；", notes);
        }

        List<Rule> rules;
        lock (_gate) rules = _rules.ToList();

        foreach (var rule in rules)
        {
            if (rule.Disabled) continue;

            try
            {
                var ctx = new EvalContext { Snapshot = snap };
                switch (rule.Kind)
                {
                    case RuleKind.If:
                        await EvalIfAsync(rule, ctx, ct);
                        break;
                    case RuleKind.Every:
                        await EvalEveryAsync(rule, ctx, ct);
                        break;
                    case RuleKind.At:
                        await EvalAtAsync(rule, ctx, ct);
                        break;
                    case RuleKind.On:
                        foreach (var evt in events.Where(e => e.Name == rule.Event))
                        {
                            var ectx = new EvalContext { Snapshot = snap, EventFields = evt.Fields };
                            await EvalOnAsync(rule, ectx, evt.Subject, ct);
                        }
                        break;
                }
            }
            catch (Exception ex)
            {
                _log.LogWarning(ex, "规则第 {Line} 行执行失败", rule.Line);
            }
        }

        SaveStates();
    }

    private async Task EvalIfAsync(Rule rule, EvalContext ctx, CancellationToken ct)
    {
        var st = StateFor(rule.Key);
        var ok = rule.Cond!.Eval(ctx).Num != 0;

        st.HoldCount = ok ? st.HoldCount + 1 : 0;
        if (!ok) st.Fired = false;

        var satisfied = ok && st.HoldCount >= rule.Hold;
        if (!satisfied || st.Fired) return;

        if (rule.Cooldown > TimeSpan.Zero && st.LastPush is { } last
            && DateTime.Now - last < rule.Cooldown)
        {
            // 冷却期内不重复打扰，但保留 Fired=false，冷却过后若仍成立会再提醒一次
            return;
        }

        st.Fired = true;
        st.LastPush = DateTime.Now;
        await PushStatementsAsync(rule, ctx, string.Empty, ct);
    }

    private async Task EvalEveryAsync(Rule rule, EvalContext ctx, CancellationToken ct)
    {
        var st = StateFor(rule.Key);
        var now = DateTime.Now;

        if (st.LastEvery is not { } last)
        {
            // 首轮只记时间，不立刻推，避免容器一重启就收到一堆
            st.LastEvery = now;
            return;
        }

        if (now - last < rule.Every) return;

        st.LastEvery = now;
        st.LastPush = now;
        await PushStatementsAsync(rule, ctx, string.Empty, ct);
    }

    /// <summary>
    /// 定点触发：采集周期正好落进指定的那一分钟、当天也符合星期限定、而且今天还没推过，就推一次。
    /// 去重按「日期」而不是按时间差，所以容器重启、改规则都不会重推或漏推。
    /// </summary>
    private async Task EvalAtAsync(Rule rule, EvalContext ctx, CancellationToken ct)
    {
        var st = StateFor(rule.Key);
        var now = DateTime.Now;

        if (now.Hour != rule.AtTime.Hours || now.Minute != rule.AtTime.Minutes) return;
        if (rule.AtDays.Count > 0 && !rule.AtDays.Contains(DowOf(now))) return;

        var today = now.ToString("yyyy-MM-dd");
        if (st.LastAtDay == today) return;      // 同一分钟会 tick 好几次，只认第一次

        st.LastAtDay = today;
        st.LastPush = now;
        await PushStatementsAsync(rule, ctx, string.Empty, ct);
    }

    /// <summary>0=周日 … 6=周六，和 crontab 一致</summary>
    private static int DowOf(DateTime t) => t.DayOfWeek == DayOfWeek.Sunday ? 0 : (int)t.DayOfWeek;

    /// <summary>下一次该响的时间；今天这个点已经推过就跳过，找下一个匹配日</summary>
    private static DateTime? NextAtTime(Rule rule, DateTime now, string lastAtDay)
    {
        var today = now.ToString("yyyy-MM-dd");

        for (var d = 0; d <= 8; d++)
        {
            var day = now.Date.AddDays(d);
            if (rule.AtDays.Count > 0 && !rule.AtDays.Contains(DowOf(day))) continue;

            var when = day + rule.AtTime;
            if (when.AddMinutes(1) <= now) continue;              // 这一分钟已经过去
            if (day == now.Date && lastAtDay == today) continue;   // 今天推过了

            return when;
        }

        return null;
    }

    private async Task EvalOnAsync(Rule rule, EvalContext ctx, string subject, CancellationToken ct)    {
        var st = StateFor(rule.Key);

        if (rule.Cooldown > TimeSpan.Zero && subject.Length > 0)
        {
            if (st.SubjectPush.TryGetValue(subject, out var last) && DateTime.Now - last < rule.Cooldown)
            {
                return;   // 同一台设备在冷却期内不重复
            }
            st.SubjectPush[subject] = DateTime.Now;
        }
        else if (rule.Cooldown > TimeSpan.Zero && st.LastPush is { } lp && DateTime.Now - lp < rule.Cooldown)
        {
            return;
        }

        st.LastPush = DateTime.Now;
        await PushStatementsAsync(rule, ctx, subject, ct);
    }

    private async Task PushStatementsAsync(Rule rule, EvalContext ctx, string subject, CancellationToken ct)
    {
        var targets = _registry.List();
        if (targets.Count == 0)
        {
            _log.LogWarning("没有可用密钥，规则第 {Line} 行没推出去", rule.Line);
            return;
        }

        // 静默时段（规则自带 quiet）或全局静音（维护模式）时，一律降成 passive：
        // 通知中心里照样留痕，但不会响、不亮屏
        var quietByRule = rule.InQuiet(DateTime.Now.TimeOfDay);
        var muted = _mute.IsMuted;

        foreach (var stmt in rule.Statements)
        {
            var level = string.IsNullOrWhiteSpace(stmt.Level) ? _opt.DefaultLevel : stmt.Level;
            if ((quietByRule || muted) && !level.Equals("passive", StringComparison.OrdinalIgnoreCase))
            {
                level = "passive";
            }

            var req = new PushRequest
            {
                Title = Render(stmt.Title, ctx),
                Body = Render(stmt.Body, ctx),
                Level = level,
                Group = string.IsNullOrWhiteSpace(stmt.Group) ? _opt.DefaultGroup : stmt.Group,
                Url = string.IsNullOrWhiteSpace(stmt.Url) ? string.Empty : Render(stmt.Url, ctx),
                CollapseId = Render(stmt.CollapseId, ctx),
                Source = "规则",
                SourceName = rule.Statements.Count > 0 ? rule.Statements[0].Title : $"第 {rule.Line} 行"
            };

            if (string.IsNullOrWhiteSpace(req.Title) && string.IsNullOrWhiteSpace(req.Body))
            {
                req.Title = "路由通知";
            }

            var result = await _sender.SendAsync(req, targets, ct);
            _log.LogInformation("规则第 {Line} 行推送：{Status} accepted={Accepted} {Err}",
                rule.Line, result.Status, result.Accepted, result.ErrorMessage ?? "");
        }
    }

    /// <summary>
    /// 网页上的「试发」：不管条件、hold、冷却、静默，直接把这一块的 notify 按当前采集值渲染后真发一次。
    /// 用来验证「手机确实会响」这件事，而不是只算一遍给结论。
    /// </summary>
    public async Task<(bool Ok, string Error, List<string> Sent)> TestSendTextAsync(string text, CancellationToken ct)
    {
        var blocks = RuleParser.ParseBlocks(text);
        var block = blocks.FirstOrDefault();
        var sent = new List<string>();

        if (block == null) return (false, "这块里没有规则", sent);
        if (block.Broken) return (false, $"第 {block.ErrorLine} 行语法错误：{block.Error}", sent);

        var rule = block.Rules.FirstOrDefault();
        if (rule == null) return (false, "这块里没有可执行的规则", sent);

        MetricSnapshot snap;
        try
        {
            snap = _collector.Collect();
        }
        catch (Exception ex)
        {
            return (false, "采集失败：" + ex.Message, sent);
        }
        LastSnapshot = snap;

        var targets = _registry.List();
        if (targets.Count == 0) return (false, "没有可用的推送密钥：先在 LuCI 里填一个", sent);

        var ctx = new EvalContext { Snapshot = snap };

        foreach (var stmt in rule.Statements)
        {
            var req = new PushRequest
            {
                Title = Render(stmt.Title, ctx),
                Body = Render(stmt.Body, ctx),
                Level = string.IsNullOrWhiteSpace(stmt.Level) ? _opt.DefaultLevel : stmt.Level,
                Group = string.IsNullOrWhiteSpace(stmt.Group) ? _opt.DefaultGroup : stmt.Group,
                Url = string.IsNullOrWhiteSpace(stmt.Url) ? string.Empty : Render(stmt.Url, ctx),
                CollapseId = Render(stmt.CollapseId, ctx),
                Source = "试发",
                SourceName = string.IsNullOrWhiteSpace(stmt.Title) ? $"第 {rule.Line} 行" : stmt.Title
            };

            if (string.IsNullOrWhiteSpace(req.Title) && string.IsNullOrWhiteSpace(req.Body))
            {
                req.Title = "路由通知";
            }

            var result = await _sender.SendAsync(req, targets, ct);
            if (!result.Ok)
            {
                return (false, "发送失败：" + (result.ErrorMessage ?? result.Status), sent);
            }
            sent.Add($"{req.Title} / {req.Body}");
        }

        return (true, string.Empty, sent);
    }

    // ============================================================
    //  事件 diff
    // ============================================================

    private sealed class RuleEvent
    {
        public string Name { get; init; } = string.Empty;
        public string Subject { get; init; } = string.Empty;
        public Dictionary<string, string> Fields { get; init; } = new(StringComparer.OrdinalIgnoreCase);
    }

    private List<RuleEvent> BuildEvents(MetricSnapshot snap)
    {
        var list = new List<RuleEvent>();

        var currentHosts = snap.Hosts
            .GroupBy(h => h.Mac, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

        if (_knownHosts != null)
        {
            foreach (var kv in currentHosts.Where(kv => !_knownHosts.ContainsKey(kv.Key)))
            {
                list.Add(new RuleEvent
                {
                    Name = "net.join",
                    Subject = kv.Key,
                    Fields = EventFields(kv.Value)
                });
            }

            foreach (var kv in _knownHosts.Where(kv => !currentHosts.ContainsKey(kv.Key)))
            {
                list.Add(new RuleEvent
                {
                    Name = "net.leave",
                    Subject = kv.Key,
                    Fields = EventFields(kv.Value)
                });
            }
        }

        _knownHosts = currentHosts;

        var currentContainers = snap.Containers
            .ToDictionary(c => c.Name, c => c.State, StringComparer.OrdinalIgnoreCase);

        if (_knownContainers != null)
        {
            foreach (var kv in currentContainers)
            {
                if (!_knownContainers.TryGetValue(kv.Key, out var old)) continue;

                var wasRunning = string.Equals(old, "running", StringComparison.OrdinalIgnoreCase);
                var isRunning = string.Equals(kv.Value, "running", StringComparison.OrdinalIgnoreCase);

                if (wasRunning && !isRunning)
                {
                    list.Add(new RuleEvent
                    {
                        Name = "docker.stop",
                        Subject = kv.Key,
                        Fields = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                        {
                            ["cname"] = kv.Key,
                            ["cstate"] = kv.Value
                        }
                    });
                }
                else if (!wasRunning && isRunning)
                {
                    list.Add(new RuleEvent
                    {
                        Name = "docker.start",
                        Subject = kv.Key,
                        Fields = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                        {
                            ["cname"] = kv.Key,
                            ["cstate"] = kv.Value
                        }
                    });
                }
            }
        }

        _knownContainers = currentContainers;
        return list;
    }

    private static Dictionary<string, string> EventFields(NetHost h) => new(StringComparer.OrdinalIgnoreCase)
    {
        ["mac"] = h.Mac,
        ["ip"] = h.Ip,
        ["host"] = h.Label,
        ["iface"] = h.Iface
    };

    // ============================================================
    //  dry-run（网页的「立即求值」）
    // ============================================================

    public List<RuleVerdict> DryRun()
    {
        List<RuleBlock> blocks;
        lock (_gate) blocks = _blocks.ToList();
        return BuildVerdicts(blocks);
    }

    /// <summary>只求值一段文本：网页上每张卡片自己的「求值」按钮走这里，不重算整份</summary>
    public List<RuleVerdict> DryRunText(string text) => BuildVerdicts(RuleParser.ParseBlocks(text));

    private List<RuleVerdict> BuildVerdicts(List<RuleBlock> blocks)
    {
        var snap = _collector.Collect();
        LastSnapshot = snap;

        var verdicts = new List<RuleVerdict>();

        foreach (var block in blocks)
        {
            if (block.Broken)
            {
                verdicts.Add(new RuleVerdict
                {
                    Line = block.Line,
                    BlockLine = block.Line,
                    Kind = "err",
                    Error = true,
                    Reason = $"第 {block.ErrorLine} 行语法错误：{block.Error}（这条不会执行，其他规则照常）"
                });
                continue;
            }

            foreach (var rule in block.Rules)
            {
            RuleState st;
            lock (_gate) st = _states.TryGetValue(rule.Key, out var s) ? s : new RuleState();
            var ctx = new EvalContext { Snapshot = snap };
            var preview = rule.Statements.Count > 0
                ? Render(rule.Statements[0].Title + " / " + rule.Statements[0].Body, ctx)
                : string.Empty;

            var wouldPush = false;
            var reason = string.Empty;

            try
            {
                if (rule.Disabled)
                {
                    reason = "已停用（规则上方有 # 停用 注释），不参与判断";
                }
                else switch (rule.Kind)
                {
                    case RuleKind.If:
                    {
                        var ok = rule.Cond!.Eval(ctx).Num != 0;
                        if (!ok)
                        {
                            reason = $"条件不成立（当前计数 {st.HoldCount}）";
                        }
                        else if (st.Fired)
                        {
                            reason = "已推送过，等条件恢复后才再推";
                        }
                        else if (st.HoldCount + 1 < rule.Hold)
                        {
                            reason = $"条件成立，但还差 {rule.Hold - st.HoldCount - 1} 个周期才到 hold {rule.Hold}";
                        }
                        else
                        {
                            wouldPush = true;
                            reason = "条件成立，" + (rule.Hold > 1 ? $"连续 {rule.Hold} 个周期已满足，" : "") + "下一个周期就会推";
                        }
                        break;
                    }
                    case RuleKind.Every:
                    {
                        var elapsed = st.LastEvery is { } last ? DateTime.Now - last : TimeSpan.Zero;
                        if (st.LastEvery == null)
                        {
                            reason = "刚加载，从下一轮开始计时";
                        }
                        else if (elapsed < rule.Every)
                        {
                            reason = $"还差 {FmtSpan(rule.Every - elapsed)}";
                        }
                        else
                        {
                            wouldPush = true;
                            reason = "到点了，下一轮会推";
                        }
                        break;
                    }
                    case RuleKind.At:
                    {
                        var now = DateTime.Now;
                        var next = NextAtTime(rule, now, st.LastAtDay);

                        if (next is null)
                        {
                            reason = "星期限定没匹配上，永不触发";
                        }
                        else if (next.Value - now < TimeSpan.FromMinutes(1))
                        {
                            wouldPush = true;
                            reason = $"{RuleParser.DayName(DowOf(now))} {rule.AtTime.Hours:00}:{rule.AtTime.Minutes:00} 就是这个点，下一轮会推";
                        }
                        else
                        {
                            reason = $"下次 {next.Value:MM-dd} {RuleParser.DayName(DowOf(next.Value))} "
                                   + $"{rule.AtTime.Hours:00}:{rule.AtTime.Minutes:00}，"
                                   + $"还差 {FmtSpan(next.Value - now)}";
                        }
                        break;
                    }
                    case RuleKind.On:
                        reason = $"事件 {rule.Event} 发生时触发（当前不判定）";
                        break;
                }
            }
            catch (Exception ex)
            {
                reason = "求值出错：" + ex.Message;
            }

            // 会推，但正赶上静默时段/维护模式：说清楚「推是推，只是不响」
            if (wouldPush)
            {
                if (rule.InQuiet(DateTime.Now.TimeOfDay))
                {
                    reason += $"（静默时段 {rule.QuietText}，这一条会按 passive 发，不响）";
                }
                else if (_mute.IsMuted)
                {
                    reason += $"（维护模式静音中，剩 {_mute.MinutesLeft} 分钟，这一条会按 passive 发）";
                }
            }

            verdicts.Add(new RuleVerdict
            {
                Line = rule.Line,
                BlockLine = block.Line,
                Kind = rule.Kind switch
                {
                    RuleKind.If => "if",
                    RuleKind.Every => "every",
                    RuleKind.At => "at",
                    _ => "on"
                },
                Source = rule.Source,
                Title = rule.Statements.Count > 0 ? rule.Statements[0].Title : string.Empty,
                Disabled = rule.Disabled,
                WouldPush = wouldPush,
                Reason = reason,
                Preview = preview
            });
            }
        }

        verdicts.Sort((a, c) => a.Line.CompareTo(c.Line));
        return verdicts;
    }

    // ============================================================
    //  模板渲染：{cpu_temp} 这类占位符替换成当前值
    // ============================================================

    private static string Render(string template, EvalContext ctx)
    {
        if (string.IsNullOrEmpty(template)) return string.Empty;

        var sb = new StringBuilder(template.Length);

        for (var i = 0; i < template.Length; i++)
        {
            var c = template[i];

            // {{ 和 }} 是字面量花括号
            if (c == '{' && i + 1 < template.Length && template[i + 1] == '{')
            {
                sb.Append('{');
                i++;
                continue;
            }
            if (c == '}' && i + 1 < template.Length && template[i + 1] == '}')
            {
                sb.Append('}');
                i++;
                continue;
            }

            if (c == '{')
            {
                var end = template.IndexOf('}', i + 1);
                if (end > i)
                {
                    var name = template[(i + 1)..end].Trim();
                    try
                    {
                        sb.Append(ctx.Lookup(name).Display());
                    }
                    catch
                    {
                        sb.Append('{').Append(name).Append('}');   // 变量不存在就原样留着，方便发现
                    }
                    i = end;
                    continue;
                }
            }

            sb.Append(c);
        }

        return sb.ToString();
    }

    private RuleState StateFor(string key)
    {
        lock (_gate)
        {
            if (!_states.TryGetValue(key, out var st))
            {
                st = new RuleState();
                _states[key] = st;
            }
            return st;
        }
    }

    private static string FmtSpan(TimeSpan t)
    {
        if (t.TotalHours >= 1) return $"{(int)t.TotalHours} 小时 {t.Minutes} 分";
        if (t.TotalMinutes >= 1) return $"{(int)t.TotalMinutes} 分 {t.Seconds} 秒";
        return $"{(int)t.TotalSeconds} 秒";
    }

    // ============================================================
    //  默认规则模板（首次启动、或文件被清空时写进 /data/rules.conf）
    //  变量说明不写在文件里了，网页右侧「实时采集值」逐条对应显示
    //  想临时关掉某条，在它的上一行写「# 停用」即可（网页上的开关就改这一行）
    // ============================================================

    private const string DefaultRules = """
# CPU 温度连续 3 个周期（约 30 秒）都超 75℃ 才报，推完 10 分钟内不重复
if (cpu_temp > 75) hold 3 cooldown 10m {
    notify("CPU 过热", "当前 {cpu_temp}℃ / 负载 {cpu_load} / 可用内存 {mem_free}MB") level="time-sensitive" group="ups";
}

# 有容器掉线就报，5 分钟内不重复
if (docker_down > 0) cooldown 5m {
    notify("容器掉线", "{docker_down} 个容器没在跑（共 {docker_total} 个）") group="docker";
}

# 磁盘用到 85% 报一次，一周内不重复（冷却给长一点）
if (disk_used_pct > 85) cooldown 7d {
    notify("磁盘快满了", "已用 {disk_used_pct}%，还剩 {disk_free}MB") group="disk";
}

# 新设备接入，同一台 5 分钟内不重复
on net.join cooldown 5m {
    notify("新设备接入", "{host} 上线：{ip}（{mac}）") group="net";
}

# 设备断开
on net.leave {
    notify("设备离线", "{ip} 断开了（{mac}）") group="net";
}

# 每 30 分钟一条状态，静默不打扰
every 30m {
    notify("路由状态", "在线 {net_count} 台 · {cpu_temp}℃ · 负载 {cpu_load}") level="passive" group="status";
}
""";
}

/// <summary>把规则引擎挂到 ASP.NET 的后台任务上</summary>
internal sealed class RuleEngineHostedService : BackgroundService
{
    private readonly RuleEngine _engine;
    private readonly MeowPushOptions _opt;
    private readonly ILogger<RuleEngineHostedService> _log;

    public RuleEngineHostedService(RuleEngine engine, MeowPushOptions opt, ILogger<RuleEngineHostedService> log)
    {
        _engine = engine; _opt = opt; _log = log;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // 3 秒是旧下限，现在放宽到 1 秒：真要 1 秒得自己评估，默认还是 10 秒
        var interval = TimeSpan.FromSeconds(Math.Max(1, _opt.TickSeconds));
        _log.LogInformation("规则引擎启动，采集周期 {Sec} 秒", interval.TotalSeconds);

        // 等容器网络就绪再开始，免得第一轮全是采集失败
        await Task.Delay(TimeSpan.FromSeconds(3), stoppingToken);

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await _engine.TickAsync(stoppingToken);
            }
            catch (Exception ex)
            {
                _log.LogWarning(ex, "规则引擎本轮异常，下一轮继续");
            }

            try { await Task.Delay(interval, stoppingToken); }
            catch (TaskCanceledException) { break; }
        }
    }
}
