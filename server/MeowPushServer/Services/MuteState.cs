using System.Text.Json;
using MeowPushServer.Options;

namespace MeowPushServer.Services;

/// <summary>
/// 全局静音（维护模式）：这个时间窗口里所有命中都只发 passive，
/// 通知中心里能看到、但不会响也不会亮屏。落盘到与 rules.conf 同目录的 mute.json，重启依然有效。
/// </summary>
public sealed class MuteState
{
    private readonly string _path;
    private readonly ILogger<MuteState> _logger;
    private readonly object _gate = new();

    private DateTime _until = DateTime.MinValue;
    private string _note = string.Empty;

    public MuteState(MeowPushOptions options, ILogger<MuteState> logger)
    {
        _logger = logger;
        var dir = System.IO.Path.GetDirectoryName(options.RulesFile);
        if (string.IsNullOrEmpty(dir)) dir = "/data";
        _path = System.IO.Path.Combine(dir, "mute.json");
        Load();
    }

    public bool IsMuted
    {
        get
        {
            lock (_gate) return _until > DateTime.Now;
        }
    }

    public DateTime? Until
    {
        get
        {
            lock (_gate) return _until > DateTime.Now ? _until : null;
        }
    }

    public int MinutesLeft
    {
        get
        {
            lock (_gate)
            {
                if (_until <= DateTime.Now) return 0;
                return (int)Math.Ceiling((_until - DateTime.Now).TotalMinutes);
            }
        }
    }

    public string Note
    {
        get
        {
            lock (_gate) return _note;
        }
    }

    /// <summary>静音若干分钟（0 或负数按 1 分钟算，最多 24 小时）</summary>
    public void Mute(int minutes, string note = "")
    {
        lock (_gate)
        {
            _until = DateTime.Now.AddMinutes(Math.Clamp(minutes, 1, 24 * 60));
            _note = note ?? string.Empty;
            Save();
        }
        _logger.LogInformation("进入静音，直到 {Until}（{Why}）", _until.ToString("HH:mm"), _note);
    }

    public void Clear()
    {
        lock (_gate)
        {
            _until = DateTime.MinValue;
            _note = string.Empty;
            Save();
        }
        _logger.LogInformation("解除静音");
    }

    private void Load()
    {
        try
        {
            if (!File.Exists(_path)) return;
            using var doc = JsonDocument.Parse(File.ReadAllText(_path));
            var root = doc.RootElement;
            if (root.TryGetProperty("until", out var u) && DateTime.TryParse(u.GetString(), out var until))
            {
                _until = until;
            }
            if (root.TryGetProperty("note", out var n))
            {
                _note = n.GetString() ?? string.Empty;
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "读静音状态失败：{Path}", _path);
        }
    }

    private void Save()
    {
        try
        {
            var json = JsonSerializer.Serialize(new
            {
                until = _until > DateTime.MinValue ? _until.ToString("yyyy-MM-ddTHH:mm:ss") : string.Empty,
                note = _note
            });
            File.WriteAllText(_path, json);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "写静音状态失败：{Path}", _path);
        }
    }
}
