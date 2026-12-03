using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using MeowPushServer.Models;
using MeowPushServer.Options;

namespace MeowPushServer.Services;

/// <summary>规则语法错误，带行号，网页上直接标出来</summary>
internal sealed class RuleParseException : Exception
{
    public int Line { get; }

    public RuleParseException(int line, string message) : base(message) => Line = line;
}

// ============================================================
//  一、词法
// ============================================================

internal enum TokKind { Ident, Number, Str, Punct, Eof }

internal sealed class Tok
{
    public TokKind Kind { get; init; }
    public string Text { get; init; } = string.Empty;
    public double Num { get; init; }
    public int Line { get; init; }
}

/// <summary>
/// 分词器。C 风格：标识符、数字、双引号字符串、运算符、花括号分号逗号。
/// 字符串里支持 \n \t \" \\ 和 {{ }} （后者是模板占位符的转义）。
/// </summary>
internal sealed class Lexer
{
    private readonly string _src;
    private int _pos;
    private int _line = 1;

    public Lexer(string src) => _src = src ?? string.Empty;

    public List<Tok> Tokenize()
    {
        var list = new List<Tok>();

        while (true)
        {
            var tok = NextToken();
            list.Add(tok);
            if (tok.Kind == TokKind.Eof) break;
        }

        return list;
    }

    private Tok NextToken()
    {
        SkipTrivia();

        if (_pos >= _src.Length) return new Tok { Kind = TokKind.Eof, Line = _line };

        var line = _line;
        var c = _src[_pos];

        // 字符串
        if (c == '"')
        {
            _pos++;
            var sb = new StringBuilder();

            while (_pos < _src.Length)
            {
                var ch = _src[_pos];

                if (ch == '"')
                {
                    _pos++;
                    return new Tok { Kind = TokKind.Str, Text = sb.ToString(), Line = line };
                }

                if (ch == '\\' && _pos + 1 < _src.Length)
                {
                    var esc = _src[_pos + 1];
                    _pos += 2;
                    sb.Append(esc switch
                    {
                        'n' => "\n",
                        't' => "\t",
                        '"' => "\"",
                        '\\' => "\\",
                        _ => esc.ToString()
                    });
                    continue;
                }

                if (ch == '\n') _line++;
                sb.Append(ch);
                _pos++;
            }

            throw new RuleParseException(line, "字符串没有闭合的引号");
        }

        // 数字（允许小数）
        if (char.IsDigit(c))
        {
            var start = _pos;
            while (_pos < _src.Length && (char.IsDigit(_src[_pos]) || _src[_pos] == '.')) _pos++;
            var text = _src[start.._pos];
            return new Tok
            {
                Kind = TokKind.Number,
                Text = text,
                Num = double.TryParse(text, out var v) ? v : 0,
                Line = line
            };
        }

        // 标识符（变量名、关键字、事件名）
        if (char.IsLetter(c) || c == '_')
        {
            var start = _pos;
            while (_pos < _src.Length && (char.IsLetterOrDigit(_src[_pos]) || _src[_pos] == '_')) _pos++;
            return new Tok { Kind = TokKind.Ident, Text = _src[start.._pos], Line = line };
        }

        // 双字符运算符
        if (_pos + 1 < _src.Length)
        {
            var two = _src.Substring(_pos, 2);
            if (two is "&&" or "||" or ">=" or "<=" or "==" or "!=")
            {
                _pos += 2;
                return new Tok { Kind = TokKind.Punct, Text = two, Line = line };
            }
        }

        // 单字符（'.' 用于 net.join 这类事件名，':' 用于 at 08:00 的钟点）
        if ("(){};,=<>!+-*/%.:".IndexOf(c) >= 0)
        {
            _pos++;
            return new Tok { Kind = TokKind.Punct, Text = c.ToString(), Line = line };
        }

        throw new RuleParseException(line, $"看不懂这个字符：'{c}'");
    }

    /// <summary>跳过空白和 # 注释（注释到行尾）</summary>
    private void SkipTrivia()
    {
        while (_pos < _src.Length)
        {
            var c = _src[_pos];

            if (c == '\n') { _line++; _pos++; continue; }
            if (char.IsWhiteSpace(c)) { _pos++; continue; }

            if (c == '#')
            {
                while (_pos < _src.Length && _src[_pos] != '\n') _pos++;
                continue;
            }

            break;
        }
    }
}

// ============================================================
//  二、求值
// ============================================================

/// <summary>表达式里的一个值：要么是数字，要么是字符串</summary>
internal readonly struct Val
{
    public readonly double Num;
    public readonly string Str;
    public readonly bool IsStr;

    private Val(double num, string str, bool isStr) { Num = num; Str = str; IsStr = isStr; }

    public static Val Of(double v) => new(v, string.Empty, false);
    public static Val Of(string s) => new(0, s ?? string.Empty, true);

    /// <summary>模板里显示成文本：整数不带小数点，小数最多两位</summary>
    public string Display()
    {
        if (IsStr) return Str;
        if (Math.Abs(Num - Math.Round(Num)) < 0.0001) return Math.Round(Num).ToString("0", CultureInfo.InvariantCulture);
        return Num.ToString("0.##", CultureInfo.InvariantCulture);
    }
}

/// <summary>求值上下文：当前快照 + 事件字段（{mac} {ip} {host} …）</summary>
internal sealed class EvalContext
{
    public MetricSnapshot Snapshot { get; init; } = new();
    public Dictionary<string, string> EventFields { get; init; } = new(StringComparer.OrdinalIgnoreCase);

    public Val Lookup(string name)
    {
        if (EventFields.TryGetValue(name, out var s)) return Val.Of(s);
        if (Snapshot.Strings.TryGetValue(name, out var t)) return Val.Of(t);
        if (Snapshot.Numbers.TryGetValue(name, out var n)) return Val.Of(n);
        throw new RuleParseException(0, $"未知变量：{name}");
    }
}

internal abstract class Expr
{
    public abstract Val Eval(EvalContext ctx);
}

internal sealed class NumLit : Expr
{
    private readonly double _v;
    public NumLit(double v) => _v = v;
    public override Val Eval(EvalContext ctx) => Val.Of(_v);
}

internal sealed class StrLit : Expr
{
    private readonly string _v;
    public StrLit(string v) => _v = v;
    public override Val Eval(EvalContext ctx) => Val.Of(_v);
}

internal sealed class VarRef : Expr
{
    private readonly string _name;
    public VarRef(string name) => _name = name;
    public override Val Eval(EvalContext ctx) => ctx.Lookup(_name);
}

internal sealed class UnaryExpr : Expr
{
    private readonly string _op;
    private readonly Expr _inner;
    public UnaryExpr(string op, Expr inner) { _op = op; _inner = inner; }

    public override Val Eval(EvalContext ctx)
    {
        var v = _inner.Eval(ctx);
        return _op == "!" ? Val.Of(v.Num == 0 ? 1 : 0) : Val.Of(-v.Num);
    }
}

internal sealed class BinaryExpr : Expr
{
    private readonly string _op;
    private readonly Expr _l, _r;
    public BinaryExpr(string op, Expr l, Expr r) { _op = op; _l = l; _r = r; }

    public override Val Eval(EvalContext ctx)
    {
        var a = _l.Eval(ctx);
        var b = _r.Eval(ctx);

        // 两侧都是字符串时按序比较，一方是数字就按数值比
        if (a.IsStr && b.IsStr)
        {
            var c = string.CompareOrdinal(a.Str, b.Str);
            return Val.Of(_op switch
            {
                "==" => c == 0 ? 1 : 0,
                "!=" => c != 0 ? 1 : 0,
                ">" => c > 0 ? 1 : 0,
                "<" => c < 0 ? 1 : 0,
                ">=" => c >= 0 ? 1 : 0,
                "<=" => c <= 0 ? 1 : 0,
                _ => throw new RuleParseException(0, $"字符串不能做 {_op} 运算")
            });
        }

        var x = a.IsStr ? (double.TryParse(a.Str, out var p) ? p : 0) : a.Num;
        var y = b.IsStr ? (double.TryParse(b.Str, out var q) ? q : 0) : b.Num;

        return Val.Of(_op switch
        {
            "&&" => (x != 0 && y != 0) ? 1 : 0,
            "||" => (x != 0 || y != 0) ? 1 : 0,
            "==" => x == y ? 1 : 0,
            "!=" => x != y ? 1 : 0,
            ">" => x > y ? 1 : 0,
            "<" => x < y ? 1 : 0,
            ">=" => x >= y ? 1 : 0,
            "<=" => x <= y ? 1 : 0,
            "+" => x + y,
            "-" => x - y,
            "*" => x * y,
            "/" => y == 0 ? 0 : x / y,
            "%" => y == 0 ? 0 : x % y,
            _ => throw new RuleParseException(0, $"不认识的运算符 {_op}")
        });
    }
}

// ============================================================
//  三、语法树
// ============================================================

/// <summary>块里的一条 notify 语句</summary>
internal sealed class NotifyStatement
{
    public string Title { get; set; } = string.Empty;
    public string Body { get; set; } = string.Empty;
    public string Level { get; set; } = string.Empty;
    public string Group { get; set; } = string.Empty;
    public string Url { get; set; } = string.Empty;
    public string CollapseId { get; set; } = string.Empty;
}

internal enum RuleKind { If, Every, On, At }

/// <summary>一条规则</summary>
internal sealed class Rule
{
    public int Line { get; set; }
    public RuleKind Kind { get; set; }
    public Expr? Cond { get; set; }

    /// <summary>连续多少个采集周期都成立才算触发（if 专用）</summary>
    public int Hold { get; set; } = 1;

    /// <summary>触发后的冷却时间，防止刷屏</summary>
    public TimeSpan Cooldown { get; set; } = TimeSpan.Zero;

    /// <summary>周期长度（every 专用）</summary>
    public TimeSpan Every { get; set; } = TimeSpan.Zero;

    /// <summary>事件名：net.join / net.leave / docker.stop / docker.start</summary>
    public string Event { get; set; } = string.Empty;

    /// <summary>钟点（at 专用）：一天里的第几个小时几分钟</summary>
    public TimeSpan AtTime { get; set; } = TimeSpan.Zero;

    /// <summary>哪几天触发（at 专用，0=周日…6=周六）；空列表表示每天</summary>
    public List<int> AtDays { get; set; } = new();

    /// <summary>星期限定的中文显示，比如「每天」「周一、周四」</summary>
    public string AtDaysText { get; set; } = "每天";

    public List<NotifyStatement> Statements { get; set; } = new();

    /// <summary>静默时段：这段时间里命中只发 passive，不响不亮屏（可跨午夜，如 23:00-07:00）</summary>
    public bool HasQuiet { get; set; }
    public TimeSpan QuietFrom { get; set; }
    public TimeSpan QuietTo { get; set; }
    public string QuietText { get; set; } = string.Empty;

    /// <summary>某个时刻是否落在静默时段</summary>
    public bool InQuiet(TimeSpan t)
    {
        if (!HasQuiet) return false;
        if (QuietFrom <= QuietTo) return t >= QuietFrom && t < QuietTo;
        return t >= QuietFrom || t < QuietTo;   // 跨午夜
    }

    /// <summary>规则原文，给网页回显用</summary>
    public string Source { get; set; } = string.Empty;

    /// <summary>内容指纹，改别的规则不会让本条状态错位</summary>
    public string Key { get; set; } = string.Empty;

    /// <summary>是否被停用：规则上方一行写 <c># 停用</c> 即为关掉，网页上的开关就改这一行</summary>
    public bool Disabled { get; set; }
}

/// <summary>
/// 规则文件里的一个块（按顶层空行切）。一块正常是一条规则；
/// 语法有错时 Rule 为空、Error 有值，这条就只报警不参与执行，别的规则照常跑。
/// </summary>
internal sealed class RuleBlock
{
    /// <summary>块首行在整份文件里的行号（1 起，含上方的注释行）</summary>
    public int Line { get; init; } = 1;

    public string Text { get; init; } = string.Empty;

    public List<Rule> Rules { get; } = new();

    /// <summary>语法错误说明，空串表示这块是好的</summary>
    public string Error { get; set; } = string.Empty;

    /// <summary>错误所在行（1 起）；没有错误时为 0</summary>
    public int ErrorLine { get; set; }

    public bool Broken => Error.Length > 0;
}

// ============================================================
//  四、解析器
// ============================================================

internal sealed class RuleParser
{
    private readonly List<Tok> _toks;
    private int _i;

    private RuleParser(List<Tok> toks) => _toks = toks;

    /// <summary>整份规则文本 → 规则列表；语法错误抛 RuleParseException</summary>
    public static List<Rule> Parse(string text)
    {
        var parser = new RuleParser(new Lexer(text).Tokenize());
        var rules = parser.ParseRules();
        ApplyDisabledMarkers(rules, text);
        return rules;
    }

    /// <summary>
    /// 容错解析：先按顶层空行切块，再逐块解析。
    /// 坏块只记错误、不抛异常，也不影响别的块——这样一条写错了不会让整份规则失效。
    /// </summary>
    public static List<RuleBlock> ParseBlocks(string text)
    {
        var norm = (text ?? string.Empty).Replace("\r\n", "\n");
        var lines = norm.Split('\n');
        var blocks = new List<RuleBlock>();

        var cur = new List<string>();
        var depth = 0;
        var start = 1;

        void Flush()
        {
            if (cur.Count == 0) return;

            var blockText = string.Join("\n", cur);
            var block = new RuleBlock { Line = start, Text = blockText };

            try
            {
                var parser = new RuleParser(new Lexer(blockText).Tokenize());
                foreach (var r in parser.ParseRules())
                {
                    r.Line += start - 1;          // 子文本的行号换算回全文行号
                    block.Rules.Add(r);
                }
            }
            catch (RuleParseException ex)
            {
                block.Error = ex.Message;
                block.ErrorLine = start + Math.Max(0, ex.Line - 1);
            }

            blocks.Add(block);
            cur.Clear();
        }

        for (var i = 0; i < lines.Length; i++)
        {
            var line = lines[i];
            if (line.Trim().Length == 0 && depth == 0) { Flush(); continue; }
            if (cur.Count == 0) start = i + 1;
            cur.Add(line);
            depth = Math.Max(0, depth + BraceDelta(line));
        }
        Flush();

        ApplyDisabledMarkers(blocks.SelectMany(b => b.Rules).ToList(), norm);
        return blocks;
    }

    /// <summary>这一行净增几个花括号：字符串里的、# 后面的都不算</summary>
    private static int BraceDelta(string line)
    {
        var d = 0;
        var inStr = false;

        for (var k = 0; k < line.Length; k++)
        {
            var ch = line[k];

            if (inStr)
            {
                if (ch == '\\') { k++; continue; }
                if (ch == '"') inStr = false;
                continue;
            }

            if (ch == '"') { inStr = true; continue; }
            if (ch == '#') break;

            if (ch == '{') d++;
            else if (ch == '}') d--;
        }

        return d;
    }

    /// <summary>
    /// 开关写进文件本身：规则上方那段连续注释里出现 <c># 停用</c>（或 # off / # disabled）就跳过这条。
    /// 好处是网页上的开关、手工编辑文件、脚本生成规则三种途径用的是同一份真相，不依赖额外状态文件。
    /// 只在紧挨着规则的注释块里找，别处提到这些词不影响。
    /// </summary>
    private static void ApplyDisabledMarkers(List<Rule> rules, string text)
    {
        var lines = text.Replace("\r\n", "\n").Split('\n');

        foreach (var rule in rules)
        {
            // rule.Line 是 1 起的行号，它那一行是规则首行，所以要往上找
            var idx = rule.Line - 2;

            while (idx >= 0)
            {
                var line = lines[idx].Trim();
                if (line.Length == 0) { idx--; continue; }      // 空行跳过，接着往上
                if (line[0] != '#') break;                       // 碰到非注释就停

                var note = line.TrimStart('#').Trim();
                var first = note.Split(' ', '\t')[0];

                // 只认独立成词的 off / disabled，以及开头的「停用」；
                // 「# offline devices」这种普通注释不会被误判
                var hit = first.Equals("off", StringComparison.OrdinalIgnoreCase)
                       || first.Equals("disabled", StringComparison.OrdinalIgnoreCase)
                       || note.StartsWith("停用", StringComparison.Ordinal);

                if (hit)
                {
                    rule.Disabled = true;
                    break;
                }

                idx--;
            }
        }
    }

    private Tok Peek => _toks[_i];
    private Tok Take() => _toks[_i++];

    private List<Rule> ParseRules()
    {
        var rules = new List<Rule>();

        while (Peek.Kind != TokKind.Eof)
        {
            // 分号是空语句，允许写
            if (Peek.Kind == TokKind.Punct && Peek.Text == ";") { _i++; continue; }

            var tok = Peek;
            if (tok.Kind != TokKind.Ident)
            {
                throw new RuleParseException(tok.Line, $"这里该写 if / every / at / on，却遇到 '{tok.Text}'");
            }

            var rule = tok.Text switch
            {
                "if" => ParseIf(),
                "every" => ParseEvery(),
                "at" => ParseAt(),
                "on" => ParseOn(),
                _ => throw new RuleParseException(tok.Line, $"不认识的规则类型 '{tok.Text}'（只支持 if / every / at / on）")
            };

            rule.Key = Fingerprint(rule.Source);
            rules.Add(rule);
        }

        return rules;
    }

    private Rule ParseIf()
    {
        var start = Peek;
        Take();                          // if
        Expect("(");
        var cond = ParseExpr();
        Expect(")");

        var rule = new Rule { Kind = RuleKind.If, Cond = cond, Line = start.Line };

        // 头部修饰：hold N / cooldown 10m / quiet 23:00-07:00
        while (Peek.Kind == TokKind.Ident
               && (Peek.Text == "hold" || Peek.Text == "cooldown" || Peek.Text == "quiet"))
        {
            if (Peek.Text == "hold")
            {
                Take();
                var n = ExpectNumber();
                rule.Hold = Math.Max(1, (int)n.Num);
            }
            else if (Peek.Text == "quiet")
            {
                Take();
                rule.QuietFrom = ExpectClock("静默开始");
                Expect("-");
                rule.QuietTo = ExpectClock("静默结束");
                rule.HasQuiet = true;
                rule.QuietText = FmtClock(rule.QuietFrom) + "-" + FmtClock(rule.QuietTo);
            }
            else
            {
                Take();
                rule.Cooldown = ParseDuration();
            }
        }

        rule.Statements = ParseBlock();
        rule.Source = $"if (...) {(rule.Hold > 1 ? "hold " + rule.Hold + " " : "")}"
                    + $"{(rule.Cooldown > TimeSpan.Zero ? "cooldown " + Fmt(rule.Cooldown) + " " : "")}"
                    + $"{(rule.HasQuiet ? "quiet " + rule.QuietText + " " : "")}"
                    + $"{{ {rule.Statements.Count} 条语句 }}";
        return rule;
    }

    private Rule ParseEvery()
    {
        var start = Peek;
        Take();                          // every
        var every = ParseDuration();

        var rule = new Rule { Kind = RuleKind.Every, Every = every, Line = start.Line };

        while (Peek.Kind == TokKind.Ident && (Peek.Text == "cooldown" || Peek.Text == "quiet"))
        {
            if (Peek.Text == "quiet")
            {
                Take();
                rule.QuietFrom = ExpectClock("静默开始");
                Expect("-");
                rule.QuietTo = ExpectClock("静默结束");
                rule.HasQuiet = true;
                rule.QuietText = FmtClock(rule.QuietFrom) + "-" + FmtClock(rule.QuietTo);
            }
            else
            {
                Take();
                rule.Cooldown = ParseDuration();
            }
        }

        rule.Statements = ParseBlock();
        rule.Source = $"every {Fmt(every)} "
                    + $"{(rule.HasQuiet ? "quiet " + rule.QuietText + " " : "")}"
                    + $"{{ {rule.Statements.Count} 条语句 }}";
        return rule;
    }

    private Rule ParseOn()
    {
        var start = Peek;
        Take();                          // on

        var sb = new StringBuilder();
        sb.Append(ExpectIdent());
        while (Peek.Kind == TokKind.Punct && Peek.Text == ".")
        {
            Take();
            sb.Append('.').Append(ExpectIdent());
        }

        var evt = sb.ToString();
        if (evt is not ("net.join" or "net.leave" or "docker.stop" or "docker.start"
                        or "host.up" or "host.down" or "http.up" or "http.down" or "wan.change"))
        {
            throw new RuleParseException(start.Line,
                $"不认识的事件 '{evt}'（支持 net.join / net.leave / docker.stop / docker.start / " +
                "host.up / host.down / http.up / http.down / wan.change）");
        }

        var rule = new Rule { Kind = RuleKind.On, Event = evt, Line = start.Line };

        while (Peek.Kind == TokKind.Ident && (Peek.Text == "cooldown" || Peek.Text == "quiet"))
        {
            if (Peek.Text == "quiet")
            {
                Take();
                rule.QuietFrom = ExpectClock("静默开始");
                Expect("-");
                rule.QuietTo = ExpectClock("静默结束");
                rule.HasQuiet = true;
                rule.QuietText = FmtClock(rule.QuietFrom) + "-" + FmtClock(rule.QuietTo);
            }
            else
            {
                Take();
                rule.Cooldown = ParseDuration();
            }
        }

        rule.Statements = ParseBlock();
        rule.Source = $"on {evt} "
                    + $"{(rule.HasQuiet ? "quiet " + rule.QuietText + " " : "")}"
                    + $"{{ {rule.Statements.Count} 条语句 }}";
        return rule;
    }

    /// <summary>
    /// at 08:00 { ... }           每天这个点推一次
    /// at 07:30 weekday { ... }   周一到周五
    /// at 09:00 weekend { ... }   周六日
    /// at 20:00 mon,thu { ... }   只在这两天
    /// 星期写法也认中文：at 08:00 周一,周四
    /// </summary>
    private Rule ParseAt()
    {
        var start = Peek;
        Take();                          // at

        var hTok = ExpectNumber();
        Expect(":");
        var mTok = ExpectNumber();

        var hh = (int)hTok.Num;
        var mm = (int)mTok.Num;

        if (hh is < 0 or > 23)
            throw new RuleParseException(start.Line, $"小时只能写 0–23，这里是 {hh}");
        if (mm is < 0 or > 59)
            throw new RuleParseException(start.Line, $"分钟只能写 0–59，这里是 {mm}");

        var rule = new Rule
        {
            Kind = RuleKind.At,
            AtTime = new TimeSpan(hh, mm, 0),
            Line = start.Line
        };

        // 可选：星期限定，不写就是每天
        var days = new List<int>();
        var allDays = false;

        while (Peek.Kind == TokKind.Ident && Peek.Text != "cooldown")
        {
            if (!AddDayWord(Take().Text, days, ref allDays, start.Line))
            {
                throw new RuleParseException(start.Line,
                    $"看不懂这个星期写法（可以写 每天 / weekday / weekend / mon,thu / 周一,周四）");
            }

            while (Peek.Kind == TokKind.Punct && Peek.Text == ",")
            {
                Take();
                if (!AddDayWord(ExpectIdent(), days, ref allDays, start.Line))
                {
                    throw new RuleParseException(start.Line, "逗号后面该是星期名，比如 mon、周四");
                }
            }
        }

        if (allDays) days.Clear();        // 写了「每天」就不用再挑日子

        rule.AtDays = days;

        if (days.Count > 0)
        {
            var sorted = days.Distinct().OrderBy(d => d == 0 ? 7 : d).ToList();
            rule.AtDaysText = string.Join("、", sorted.Select(DayName));
        }

        if (Peek.Kind == TokKind.Ident && Peek.Text == "cooldown")
        {
            Take();
            rule.Cooldown = ParseDuration();
        }

        rule.Statements = ParseBlock();

        var hhmm = $"{hh:00}:{mm:00}";
        rule.Source = $"at {hhmm} {rule.AtDaysText}"
                    + $"{(rule.Cooldown > TimeSpan.Zero ? " cooldown " + Fmt(rule.Cooldown) : "")}"
                    + $" {{ {rule.Statements.Count} 条语句 }}";
        return rule;
    }

    /// <summary>把一个星期词塞进 days 集合；认不出来返回 false</summary>
    private static bool AddDayWord(string word, List<int> days, ref bool allDays, int line)
    {
        var w = word.Trim().ToLowerInvariant();

        if (w is "daily" or "every" or "all" or "每天" or "天天")
        {
            allDays = true;
            return true;
        }
        if (w is "weekday" or "weekdays" or "工作日" or "周一至周五")
        {
            days.AddRange(new[] { 1, 2, 3, 4, 5 });
            return true;
        }
        if (w is "weekend" or "weekends" or "周末")
        {
            days.AddRange(new[] { 0, 6 });
            return true;
        }

        var map = new (string Word, int Dow)[]
        {
            ("sun", 0), ("sunday", 0), ("周日", 0), ("周天", 0), ("星期日", 0),
            ("mon", 1), ("monday", 1), ("周一", 1), ("星期一", 1),
            ("tue", 2), ("tuesday", 2), ("周二", 2), ("星期二", 2),
            ("wed", 3), ("wednesday", 3), ("周三", 3), ("星期三", 3),
            ("thu", 4), ("thursday", 4), ("周四", 4), ("星期四", 4),
            ("fri", 5), ("friday", 5), ("周五", 5), ("星期五", 5),
            ("sat", 6), ("saturday", 6), ("周六", 6), ("星期六", 6)
        };

        foreach (var (wd, dow) in map)
        {
            if (w == wd) { days.Add(dow); return true; }
        }

        return false;
    }

    /// <summary>0=周日 … 6=周六</summary>
    internal static string DayName(int dow) =>
        dow switch
        {
            0 => "周日",
            1 => "周一",
            2 => "周二",
            3 => "周三",
            4 => "周四",
            5 => "周五",
            6 => "周六",
            _ => dow.ToString()
        };

    private List<NotifyStatement> ParseBlock()
    {
        Expect("{");
        var list = new List<NotifyStatement>();

        while (!(Peek.Kind == TokKind.Punct && Peek.Text == "}"))
        {
            if (Peek.Kind == TokKind.Eof)
            {
                throw new RuleParseException(Peek.Line, "花括号没有闭合，缺少 }");
            }
            if (Peek.Kind == TokKind.Punct && Peek.Text == ";") { _i++; continue; }

            list.Add(ParseStatement());
        }

        Expect("}");
        return list;
    }

    /// <summary>
    /// notify("标题","正文") level="active" group="ups" url="http://..." ;
    /// 只写一个参数时当作正文，标题留空。
    /// </summary>
    private NotifyStatement ParseStatement()
    {
        var tok = Peek;
        if (tok.Kind != TokKind.Ident || tok.Text != "notify")
        {
            throw new RuleParseException(tok.Line, $"块里只能写 notify(...); 却遇到 '{tok.Text}'");
        }

        Take();
        Expect("(");

        var first = ExpectString();
        var stmt = new NotifyStatement();

        if (Peek.Kind == TokKind.Punct && Peek.Text == ",")
        {
            Take();
            stmt.Title = first;
            stmt.Body = ExpectString();
        }
        else
        {
            stmt.Body = first;
        }

        Expect(")");

        while (Peek.Kind == TokKind.Ident && Peek.Text is "level" or "group" or "url" or "collapse")
        {
            var opt = Take().Text;
            Expect("=");
            var value = ExpectString();
            switch (opt)
            {
                case "level": stmt.Level = value; break;
                case "group": stmt.Group = value; break;
                case "url": stmt.Url = value; break;
                case "collapse": stmt.CollapseId = value; break;
            }
        }

        Expect(";");
        return stmt;
    }

    // ---------- 表达式：优先级从低到高 || && 比较 加减 乘除 一元 ----------

    private Expr ParseExpr() => ParseOr();

    private Expr ParseOr()
    {
        var left = ParseAnd();
        while (Peek.Kind == TokKind.Punct && Peek.Text == "||")
        {
            Take();
            left = new BinaryExpr("||", left, ParseAnd());
        }
        return left;
    }

    private Expr ParseAnd()
    {
        var left = ParseCompare();
        while (Peek.Kind == TokKind.Punct && Peek.Text == "&&")
        {
            Take();
            left = new BinaryExpr("&&", left, ParseCompare());
        }
        return left;
    }

    private Expr ParseCompare()
    {
        var left = ParseAdd();
        while (Peek.Kind == TokKind.Punct && Peek.Text is ">" or "<" or ">=" or "<=" or "==" or "!=")
        {
            var op = Take().Text;
            left = new BinaryExpr(op, left, ParseAdd());
        }
        return left;
    }

    private Expr ParseAdd()
    {
        var left = ParseMul();
        while (Peek.Kind == TokKind.Punct && Peek.Text is "+" or "-")
        {
            var op = Take().Text;
            left = new BinaryExpr(op, left, ParseMul());
        }
        return left;
    }

    private Expr ParseMul()
    {
        var left = ParseUnary();
        while (Peek.Kind == TokKind.Punct && Peek.Text is "*" or "/" or "%")
        {
            var op = Take().Text;
            left = new BinaryExpr(op, left, ParseUnary());
        }
        return left;
    }

    private Expr ParseUnary()
    {
        if (Peek.Kind == TokKind.Punct && Peek.Text is "!" or "-")
        {
            var op = Take().Text;
            return new UnaryExpr(op, ParseUnary());
        }
        return ParsePrimary();
    }

    private Expr ParsePrimary()
    {
        var tok = Peek;

        if (tok.Kind == TokKind.Number) { Take(); return new NumLit(tok.Num); }
        if (tok.Kind == TokKind.Str) { Take(); return new StrLit(tok.Text); }

        if (tok.Kind == TokKind.Punct && tok.Text == "(")
        {
            Take();
            var inner = ParseExpr();
            Expect(")");
            return inner;
        }

        if (tok.Kind == TokKind.Ident) { Take(); return new VarRef(tok.Text); }

        throw new RuleParseException(tok.Line, $"这里该写变量或数字，却遇到 '{tok.Text}'");
    }

    // ---------- 小工具 ----------

    private void Expect(string punct)
    {
        var tok = Peek;
        if (tok.Kind != TokKind.Punct || tok.Text != punct)
        {
            throw new RuleParseException(tok.Line, $"这里该是 '{punct}'，却遇到 '{tok.Text}'");
        }
        _i++;
    }

    /// <summary>读 HH:MM 形式的钟点（23:00），返回一天里的偏移</summary>
    private TimeSpan ExpectClock(string what)
    {
        var hTok = ExpectNumber();
        Expect(":");
        var mTok = ExpectNumber();

        var hh = (int)hTok.Num;
        var mm = (int)mTok.Num;

        if (hh is < 0 or > 23) throw new RuleParseException(hTok.Line, $"{what}的小时只能写 0–23，这里是 {hh}");
        if (mm is < 0 or > 59) throw new RuleParseException(mTok.Line, $"{what}的分钟只能写 0–59，这里是 {mm}");

        return new TimeSpan(hh, mm, 0);
    }

    private static string FmtClock(TimeSpan t) => $"{t.Hours:00}:{t.Minutes:00}";

    private Tok ExpectNumber()
    {
        var tok = Peek;
        if (tok.Kind != TokKind.Number)
        {
            throw new RuleParseException(tok.Line, $"这里该是数字，却遇到 '{tok.Text}'");
        }
        _i++;
        return tok;
    }

    private string ExpectString()
    {
        var tok = Peek;
        if (tok.Kind != TokKind.Str)
        {
            throw new RuleParseException(tok.Line, $"这里该是双引号字符串，却遇到 '{tok.Text}'");
        }
        _i++;
        return tok.Text;
    }

    private string ExpectIdent()
    {
        var tok = Peek;
        if (tok.Kind != TokKind.Ident)
        {
            throw new RuleParseException(tok.Line, $"这里该是名字，却遇到 '{tok.Text}'");
        }
        _i++;
        return tok.Text;
    }

    /// <summary>30m / 10s / 2h / 1d / 3600（裸数字按秒）</summary>
    private TimeSpan ParseDuration()
    {
        var n = ExpectNumber().Num;
        var unit = "s";

        if (Peek.Kind == TokKind.Ident && Peek.Text is "s" or "sec" or "second" or "m" or "min" or "minute" or "h" or "hour" or "d" or "day")
        {
            unit = Take().Text;
        }

        var seconds = unit switch
        {
            "m" or "min" or "minute" => n * 60,
            "h" or "hour" => n * 3600,
            "d" or "day" => n * 86400,
            _ => n
        };

        if (seconds <= 0) throw new RuleParseException(Peek.Line, "时间必须大于 0");
        return TimeSpan.FromSeconds(seconds);
    }

    private static string Fmt(TimeSpan t)
    {
        if (t.TotalDays >= 1 && t.TotalDays == Math.Floor(t.TotalDays)) return $"{(int)t.TotalDays}d";
        if (t.TotalHours >= 1 && t.TotalHours == Math.Floor(t.TotalHours)) return $"{(int)t.TotalHours}h";
        if (t.TotalMinutes >= 1 && t.TotalMinutes == Math.Floor(t.TotalMinutes)) return $"{(int)t.TotalMinutes}m";
        return $"{(int)t.TotalSeconds}s";
    }

    private static string Fingerprint(string source)
    {
        var bytes = SHA1.HashData(Encoding.UTF8.GetBytes(source));
        return Convert.ToHexString(bytes)[..8];
    }
}
