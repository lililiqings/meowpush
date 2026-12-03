using MeowPushServer.Models;
using MeowPushServer.Options;

namespace MeowPushServer.Services;

/// <summary>
/// 推送密钥表。文件格式：每行一个「别名=PushKey」，也兼容只写 PushKey（自动命名 key1/key2）。
/// 井号开头为注释，空行忽略。每次调用都重新读文件，改完密钥不用重启容器。
/// </summary>
public sealed class KeyRegistry
{
    private readonly MeowPushOptions _options;
    private readonly ILogger<KeyRegistry> _logger;

    public KeyRegistry(MeowPushOptions options, ILogger<KeyRegistry> logger)
    {
        _options = options;
        _logger = logger;
    }

    /// <summary>读出全部密钥（按文件顺序）</summary>
    public IReadOnlyList<KeyEntry> List()
    {
        var list = new List<KeyEntry>();
        var index = 0;

        foreach (var rawLine in LoadRaw().Split('\n'))
        {
            var line = rawLine.Trim().TrimEnd('\r');
            if (line.Length == 0 || line.StartsWith('#'))
            {
                continue;
            }

            index++;
            string alias, key;
            var sep = line.IndexOf('=');
            if (sep > 0)
            {
                alias = line[..sep].Trim();
                key = line[(sep + 1)..].Trim();
            }
            else
            {
                alias = $"key{index}";
                key = line;
            }

            if (key.Length == 0)
            {
                continue;
            }
            if (alias.Length == 0)
            {
                alias = $"key{index}";
            }

            list.Add(new KeyEntry { Alias = alias, Key = key });
        }

        return list;
    }

    /// <summary>
    /// 解析本次推送的目标：优先用请求里临时给的密钥，其次按别名筛，最后才是全部。
    /// 别名对不上会记日志但仍然按「没匹配到」处理，让上层给出明确报错。
    /// </summary>
    public IReadOnlyList<KeyEntry> Resolve(IEnumerable<string>? aliases, IEnumerable<string>? rawKeys)
    {
        var inline = rawKeys?.Where(k => !string.IsNullOrWhiteSpace(k)).Select(k => k.Trim()).ToList() ?? new List<string>();
        if (inline.Count > 0)
        {
            return inline.Select((k, i) => new KeyEntry { Alias = $"inline{i + 1}", Key = k }).ToList();
        }

        var all = List();
        var wanted = aliases?.Where(a => !string.IsNullOrWhiteSpace(a)).Select(a => a.Trim()).ToList() ?? new List<string>();
        if (wanted.Count == 0)
        {
            return all;
        }

        var picked = new List<KeyEntry>();
        foreach (var alias in wanted)
        {
            var hit = all.FirstOrDefault(e => string.Equals(e.Alias, alias, StringComparison.OrdinalIgnoreCase));
            if (hit is null)
            {
                _logger.LogWarning("别名 {Alias} 不存在于密钥表", alias);
                continue;
            }
            picked.Add(hit);
        }
        return picked;
    }

    /// <summary>密钥打码：只露前 4 位和后 4 位，接口/日志里都走这个</summary>
    public static string Mask(string key) =>
        key.Length <= 8 ? new string('*', key.Length) : $"{key[..4]}…{key[^4..]}";

    private string LoadRaw()
    {
        try
        {
            var path = _options.KeysFile;
            if (!string.IsNullOrWhiteSpace(path) && File.Exists(path))
            {
                return File.ReadAllText(path);
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "读取密钥文件失败，改用环境变量里的 PushKeys");
        }
        return _options.PushKeys ?? string.Empty;
    }
}
