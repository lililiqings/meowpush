namespace MeowPushServer.Options;

/// <summary>
/// MeoWPush 运行参数（appsettings.json + 环境变量，不依赖任何 UI）。
/// 环境变量前缀 MeowPush__，例如 MeowPush__ApiKey、MeowPush__KeysFile。
/// </summary>
public sealed class MeowPushOptions
{
    /// <summary>MeowPush 发送接口地址，官方固定为 https://send.meowpush.com/</summary>
    public string Endpoint { get; set; } = "https://send.meowpush.com/";

    /// <summary>本服务自己的调用口令（请求头 X-Api-Key），留空则不校验（仅限内网自用）</summary>
    public string ApiKey { get; set; } = string.Empty;

    /// <summary>网页登录账号，与 WebPassword 同时非空才开启 Basic 认证</summary>
    public string WebUser { get; set; } = string.Empty;

    /// <summary>网页登录密码</summary>
    public string WebPassword { get; set; } = string.Empty;

    /// <summary>
    /// 推送密钥表文件。每行一个 key，支持「别名=key」；挂在 /data 里、权限 600，
    /// 每次请求现读，改完密钥不用重启容器。
    /// </summary>
    public string KeysFile { get; set; } = "/data/keys.txt";

    /// <summary>密钥表兜底来源：KeysFile 读不到时用这个（换行分隔）</summary>
    public string PushKeys { get; set; } = string.Empty;

    /// <summary>默认通知级别：passive / active / time-sensitive</summary>
    public string DefaultLevel { get; set; } = "active";

    /// <summary>默认存活时间（秒），MeowPush 上限 2419200（28 天）</summary>
    public int DefaultTtl { get; set; } = 86400;

    /// <summary>默认通知分组，同组通知会在通知中心折叠</summary>
    public string DefaultGroup { get; set; } = string.Empty;

    /// <summary>默认图标（HTTPS 地址，可空）</summary>
    public string DefaultIcon { get; set; } = string.Empty;

    /// <summary>调用 MeowPush 的超时（秒）</summary>
    public int TimeoutSeconds { get; set; } = 20;

    // ===== 规则引擎（采指标 → 判断 → 推送）=====
    // 容器必须用 --network host + 只读挂载宿主根目录，否则读不到宿主 ARP 表和磁盘

    /// <summary>宿主根目录在容器里的只读挂载点</summary>
    public string HostRoot { get; set; } = "/hostfs";

    /// <summary>宿主 dnsmasq 租约文件（提供 MAC → 主机名）</summary>
    public string DhcpLeases { get; set; } = "/hosttmp/dhcp.leases";

    /// <summary>docker.sock，用来判断容器是否在跑</summary>
    public string DockerSocket { get; set; } = "/var/run/docker.sock";

    /// <summary>规则文件，网页可编辑</summary>
    public string RulesFile { get; set; } = "/data/rules.conf";

    /// <summary>规则状态（连续次数 / 上次推送时间 / 见过的设备），重启不误报</summary>
    public string RuleStateFile { get; set; } = "/data/rules.state.json";

    /// <summary>采集周期（秒），温度类规则的最小判定粒度</summary>
    public int TickSeconds { get; set; } = 10;

    // ---------- 外部信号探活（不配就不采集） ----------

    /// <summary>TCP 探活清单：nas=192.168.2.10:5000,pc=192.168.2.24（不写端口按 80）</summary>
    public string ProbeHosts { get; set; } = string.Empty;

    /// <summary>HTTP 探活清单：immich=http://192.168.2.10:2283</summary>
    public string ProbeUrls { get; set; } = string.Empty;

    /// <summary>查外网 IP 的地址，留空则不查（示例 https://api.ipify.org）</summary>
    public string WanIpUrl { get; set; } = string.Empty;

    /// <summary>外网 IP 多久查一次（分钟）</summary>
    public int WanIpMinutes { get; set; } = 10;

    /// <summary>单次探活超时（毫秒）</summary>
    public int ProbeTimeoutMs { get; set; } = 1500;

    // ---------- 失败重试 ----------

    /// <summary>网络类失败后多久重试（分钟）</summary>
    public int RetryMinutes { get; set; } = 5;

    /// <summary>一条消息最多重试几次</summary>
    public int RetryMax { get; set; } = 3;
}
