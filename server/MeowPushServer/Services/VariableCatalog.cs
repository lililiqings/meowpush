namespace MeowPushServer.Services;

/// <summary>
/// 采集量清单：变量名 → 中文说明 + 单位 + 分组。
/// 网页右侧「实时采集值」按这份清单逐条显示，改这里就等于改界面上的说明，
/// 不用再去规则文件里维护一坨注释。
/// </summary>
public static class VariableCatalog
{
    /// <summary>一个可显示变量</summary>
    public sealed class Item
    {
        public string Name { get; init; } = string.Empty;
        public string Label { get; init; } = string.Empty;
        public string Unit { get; init; } = string.Empty;
        public string Group { get; init; } = string.Empty;

        /// <summary>文本型变量（日期时间这类），网页显示原样文字而不是数字+单位</summary>
        public bool Str { get; init; }
    }

    /// <summary>顺序即界面上卡片的顺序，按「温度 → 负载 → 内存 → 磁盘 → 运行 → 网络 → 容器 → 时间」排</summary>
    public static readonly IReadOnlyList<Item> Items = new List<Item>
    {
        new() { Name = "cpu_temp",      Label = "CPU 温度",     Unit = "℃",   Group = "温度" },
        new() { Name = "gpu_temp",      Label = "GPU 温度",     Unit = "℃",   Group = "温度" },
        new() { Name = "cpu_load",      Label = "1 分钟负载",   Unit = "",    Group = "负载" },
        new() { Name = "cpu_threads",   Label = "进程/线程数",   Unit = "",    Group = "负载" },
        new() { Name = "mem_total",     Label = "内存总量",      Unit = "MB",  Group = "内存" },
        new() { Name = "mem_free",      Label = "可用内存",      Unit = "MB",  Group = "内存" },
        new() { Name = "mem_used_pct",  Label = "内存占用",      Unit = "%",   Group = "内存" },
        new() { Name = "disk_total",    Label = "磁盘总容量",    Unit = "MB",  Group = "磁盘" },
        new() { Name = "disk_free",     Label = "剩余空间",      Unit = "MB",  Group = "磁盘" },
        new() { Name = "disk_used_pct", Label = "磁盘占用",      Unit = "%",   Group = "磁盘" },
        new() { Name = "uptime_min",    Label = "运行时长",      Unit = "分钟", Group = "运行" },
        new() { Name = "net_count",     Label = "在线设备",      Unit = "台",  Group = "网络" },
        new() { Name = "docker_ok",     Label = "Docker 可连",   Unit = "1/0", Group = "容器" },
        new() { Name = "docker_total",  Label = "容器总数",      Unit = "个",  Group = "容器" },
        new() { Name = "docker_running",Label = "在跑的容器",    Unit = "个",  Group = "容器" },
        new() { Name = "docker_down",   Label = "没在跑的容器",  Unit = "个",  Group = "容器" },
        new() { Name = "hour",          Label = "小时",          Unit = "0-23",Group = "时间" },
        new() { Name = "minute",        Label = "分钟",          Unit = "",    Group = "时间" },
        new() { Name = "dow",           Label = "星期",          Unit = "0=周日", Group = "时间" },
        new() { Name = "min_of_day",    Label = "一天第几分",     Unit = "0-1439", Group = "时间" },
        new() { Name = "day",           Label = "几号",          Unit = "1-31",Group = "时间" },
        new() { Name = "month",         Label = "月份",          Unit = "1-12",Group = "时间" },
        new() { Name = "date",          Label = "今天日期",       Unit = "",    Group = "时间", Str = true },
        new() { Name = "time",          Label = "现在时间",       Unit = "",    Group = "时间", Str = true },
        new() { Name = "weekday",       Label = "今天星期几",     Unit = "",    Group = "时间", Str = true },
        new() { Name = "datetime",      Label = "日期+时间",      Unit = "",    Group = "时间", Str = true },
        new() { Name = "wan_ip",        Label = "外网 IP",         Unit = "",    Group = "外网", Str = true },
    };

    /// <summary>事件字段（只能写在 on 规则里的占位符），给网页做提示用</summary>
    public static readonly IReadOnlyList<Item> EventFields = new List<Item>
    {
        new() { Name = "mac",    Label = "设备 MAC",  Group = "网络事件" },
        new() { Name = "ip",     Label = "设备 IP",   Group = "网络事件" },
        new() { Name = "host",   Label = "主机名",    Group = "网络事件" },
        new() { Name = "iface",  Label = "网卡",      Group = "网络事件" },
        new() { Name = "cname",  Label = "容器名",    Group = "容器事件" },
        new() { Name = "cstate", Label = "容器状态",  Group = "容器事件" },
        new() { Name = "target", Label = "探活目标",  Group = "探活事件" },
        new() { Name = "url",    Label = "探活地址",  Group = "探活事件" },
        new() { Name = "code",   Label = "HTTP 状态", Group = "探活事件" },
        new() { Name = "old",    Label = "旧外网 IP", Group = "探活事件" },
    };
}
