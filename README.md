# MeoW 推送服务（luci-app-meowpush）

在 iStoreOS / OpenWrt 软路由上跑一个推送转发服务，把「手机来电、NAS 告警、备份完成」这类事件推到手机通知栏。

推送走 **MeowPush** 的公开 HTTP 接口：手机端装官方 MeowPush App，注册一次设备，复制一把 Push Key 粘到路由上就行。**不用自己申请开发者账号、不用管包名和签名证书、不用打包鸿蒙客户端。**

- 插件形态：LuCI 应用（服务 → MeoW 推送服务），`Architecture: all`
- 服务端：ASP.NET Core（.NET 10）容器，跑在路由的 docker 里，默认端口 **8091**
- 手机端：官方 MeowPush App（App Store / Play / 鸿蒙应用市场都有）

## 和旧版「鸿蒙推送服务」的区别

| 项目 | 鸿蒙推送（旧，luci-app-harmonypush） | MeoW 推送（本插件） |
| --- | --- | --- |
| 推送通道 | 华为 Push Kit V3 直推 | MeowPush 中转 |
| 手机端 | 要自己打包签名的鸿蒙 App | 装官方 MeowPush App |
| 凭证 | AGC 项目 ID + 密钥 ID + 服务账号私钥 | 一把 Push Key（`mpdv…` / `mpap…`） |
| 配额 | 自己账号的配额 | MeowPush 账号的配额 |
| 换手机 / 换设备 | 重新装 App 拿 Token | 在 MeowPush App 里勾选接收设备，路由不用动 |
| 跨平台 | 只支持鸿蒙 | iOS / Android / 鸿蒙 / Mac 都行 |

两个插件可以同时装，互不影响（旧插件占 8090，本插件占 8091）。

## 工作原理

```mermaid
flowchart LR
  A[手机来电 / 脚本事件] -->|Asterisk 或 curl| B[iStoreOS<br/>meowpush 容器<br/>:8091]
  B -->|POST send.meowpush.com| C[MeowPush]
  C -->|APNs / FCM / HMS| D[手机通知栏]
```

服务端只做三件事：读密钥表、拼 JSON、调 MeowPush 并回报 `accepted / failed`。密钥只落在路由本地 `/etc/meowpush/configs/keys.txt`（权限 600），不进容器命令行，`docker inspect` 里看不到。

## 仓库结构

```
luci-app-meowpush/     OpenWrt 插件源码（Makefile + root/ 文件树 + 已编译 dll）
app-meta-meowpush/     iStore 元数据（Makefile / logo.png / config.sh），提 PR 用
server/MeowPushServer/ C# 服务端源码
dist/                  构建好的 ipk（不入库）
build-ipk.ps1          不依赖 buildroot 的本地打包脚本（Windows）
build-ipk.sh           同上，Linux 版
```

## 安装

### 方式一：iStore 市场

应用被 iStore 收录后，在「iStore → 全部软件」里搜「MeoW 推送」安装。

### 方式二：手动装 ipk

```sh
opkg install luci-app-meowpush_1.0.0-1_all.ipk
```

装完打开 `服务 → MeoW 推送服务`，地址形如：

```
http://192.168.1.1/cgi-bin/luci/admin/services/meowpush/config
```

依赖：`docker`（iStoreOS 自带；原生 OpenWrt 需先装 docker 与 luci-app-dockerman）。

## 首次配置

### 1. 拿一把 Push Key

1. 手机装 **MeowPush**，注册账号，按提示开通知权限；
2. 在 App 里可以创建「设备密钥」或「应用密钥」（给不同用途分开，方便看用量）；
3. 复制那把 `mpdv…` / `mpap…` 开头的 Push Key。

> 一把密钥可以推送到多台设备（在 App 里勾选）；想区分「NAS 一套、来电一套」，就建两把，粘成两行并分别起别名。

### 2. 填 LuCI

`服务 → MeoW 推送服务`：

- **推送密钥**：每行一把，想区分用途写 `别名=key`，例如

  ```
  nas=mpdv0000xxxxxxxxxxxxxxxxxxxx
  手机=mpdv0000yyyyyyyyyyyyyyyyyyyy
  ```

- **默认通知级别**：`active` 常规；`time-sensitive` 时效（可突破专注模式，告警用）；`passive` 静默
- **通知有效期**：默认 86400 秒
- **通知分组**：默认 `istoreos`，同组通知在通知中心折叠

这三项只在 Web 页（`http://路由IP:8091/`）的单次推送表单里填，LuCI 里不放。LuCI 设的默认值通过 `/health` 暴露，也作为网页字段初值。

- **端口**：默认 8091
- **采集周期**：`uci set meowpush.main.tick=10`（秒，默认 10，允许 1–300），改完 `/etc/init.d/meowpush restart`。周期只影响「多久采一次指标、多久判一次规则」，`at` 是分钟粒度，10 秒已经足够
- **调用口令（X-Api-Key）**：安装时自动生成 16 位随机串，脚本和 CLI 用它；表单里就有一行可以看和改，**留空 = 不校验**（内网裸奔）。网页测试页不用它，走 30 分钟一次性令牌。
- **求值的两种点法**：每张规则卡片右上角有自己的「求值」，只评估这一条（只把这一块文本发给 `POST /api/rules/eval`，服务端 `DryRunText` 单独解析），不用滚到页底；页底「全部求值」按整份规则一起评估。求值结果右侧会打上「HH:MM:SS 求值」的时间，方便看出按钮确实生效。
- **防止旧页面覆盖**：`GET /api/rules` 回带 `X-Rules-Hash` 指纹，网页保存时用 `X-Base-Hash` 带回；若这期间文件被别处改过，服务端回 `409 conflict`，网页弹一句确认，点取消就先去「重新载入」，点确定才带 `X-Force: 1` 覆盖。

保存并应用，容器会自动重建（约 10 秒，只需本地已有镜像）。

### 3. 验证

点页面顶部的 **发送测试推送**，或者：

```sh
meowpush-push --test
```

返回 `"ok":true` 且 `"accepted":1` 即可。手机没弹出来先看 App 内的「通知历史」——`accepted` 只代表上游服务收下了，安卓上还受省电策略、通知权限影响。

发完可以在 Web 页左侧「推送日志」里核对：那条记录的时间、来源（规则 / 网页 / 脚本 / 事件）、规则名、标题正文和结果都在。这份历史写在 `push.log`（与 `rules.conf` 同目录，路由上是 `/etc/meowpush/configs/push.log`），**规则删了、改了名，日志照样留着**；文件满 512KB 自动只保留最近 900 条，不占闪存。也可以用接口读：

```sh
curl -s -H "X-Api-Key: 你的调用口令" "http://127.0.0.1:8091/api/log?limit=50"
curl -s -X DELETE -H "X-Api-Key: 你的调用口令" http://127.0.0.1:8091/api/log   # 清空
```

## 命令行推送

```sh
meowpush-push "硬盘告警" "usb6-1 温度 52℃"
meowpush-push "备份完成" "immich 已同步 128 张" time-sensitive
meowpush-push --call 13800138000 "张三"
meowpush-push --test
```

每次运行都现读 `/etc/config/meowpush`，改了口令不用改脚本。

HTTP 接口（字段名与 MeowPush 一致，`title` + `body`）：

```sh
curl -s -X POST http://127.0.0.1:8091/api/push \
  -H "X-Api-Key: 你的api_key" -H "Content-Type: application/json" \
  -d '{"title":"标题","body":"内容","level":"time-sensitive","url":"https://example.com"}'
```

| 接口 | 说明 |
| --- | --- |
| `GET /health` | 健康检查，返回密钥数量、打码后的密钥、默认级别 |
| `GET /` | Web 界面：左侧目录栏（消息发送测试 / 规则引擎 / 设备与容器 / 语法速查） |
| `GET /rules` | 302 跳到 `/#rules`，兼容老链接 |
| `GET /api/keys` | 密钥清单（打码） |
| `POST /api/push` | 发通知，可选 `aliases` 只推指定别名 |
| `POST /api/event/call` | 来电事件，`{"number":"...","name":"..."}` |
| `GET /api/metrics` | 当前采集值（温度、负载、内存、磁盘、在线设备、容器） |
| `GET` / `PUT /api/rules` | 读 / 写规则文件，PUT 先校验语法，错到哪行会回 400 |
| `POST /api/rules/eval` | dry-run：每条规则现在为什么推 / 为什么不推 |
| `GET /#devices` | Web 界面的「设备与容器」栏目（同一页，靠 hash 切换） |

`/api/push` 支持的字段：`title`、`subtitle`、`body`、`level`、`url`、`image`、`badge`、`group`、`collapseId`、`ttl`、`data`、`aliases`、`keys`。

## 规则引擎（自动推送）

打开 `http://192.168.2.1:8091/`，左侧目录栏选「规则引擎」（老链接 `/rules` 会自动跳过去）。规则存 `/data/rules.conf`，保存后 10 秒内生效，不用重启容器。

写法是 C 语言风格的花括号块，一条规则一个块：

```
if (cpu_temp > 75) hold 3 cooldown 10m {
    notify("CPU 过热", "当前 {cpu_temp}℃ / 负载 {cpu_load}") level="time-sensitive" group="ups";
}

every 30m {
    notify("路由状态", "在线 {net_count} 台") level="passive" group="status";
}

at 08:00 {
    notify("早报", "今天 {date} {weekday} {time}，在线 {net_count} 台") group="status";
}

at 20:00 weekday {
    notify("下班提醒", "备份没跑就别关 NAS") group="status";
}

on net.join cooldown 5m {
    notify("新设备接入", "{host} 上线：{ip}（{mac}）") group="net";
}
```

- 四种触发：`if` 条件成立（可用 `hold N` 要求连续 N 个周期都成立）、`every` 固定周期、`at` 每天/每周固定钟点、`on` 事件（`net.join` / `net.leave` / `docker.stop` / `docker.start` / `host.up` / `host.down` / `http.up` / `http.down` / `wan.change`）
- `at` 的星期限定：`at 08:00`（每天）、`at 07:30 weekday`（周一到周五）、`at 09:00 weekend`（周六日）、`at 20:00 mon,thu` 或 `at 20:00 周一,周四`（指定几天）。同一天同一个钟点只推一次，容器重启不补推、不重推
- 表达式支持 `>` `<` `>=` `<=` `==` `!=` `&&` `||` `!` 和四则运算 `+ - * / %`，可用括号分组：`if (cpu_temp > 75 && cpu_load > 4)`、`if (mem_free < mem_total * 0.15)`、`if (!docker_ok)`
- 静默时段：条件类规则后面加 `quiet 23:00-07:00`（可跨午夜，`every` / `on` 也能加），这段钟点里命中也只按 `passive` 发——通知中心里有，但不响不亮屏
- 全局静音（维护模式）：网页左下角「静音 1 小时」，期间所有规则降成 `passive`，改网络/重启 NAS 时用；接口 `POST /api/mute {"minutes":60}`、`DELETE /api/mute`，落盘 `mute.json`，重启仍有效
- 网页每张卡片有「求值」和「试发」：求值只算不推；**试发不看条件、不吃冷却**，直接把这条的 `notify` 渲染后真发一次，用来确认手机端确实收得到（日志里来源记作 `试发`）
- 卡片上方支持搜索 + 筛选：按名字或正文找、只看启用/只看停用/只看语法错/今天推过（后者按日志里的规则名匹配当天记录）
- `notify` 后面的 `level=` `group=` `url=` `collapse=` 都是可选项
- 正文里 `{变量}` 会替换成当前值，`{{` `}}` 是字面量花括号，`\n` 是换行
- 文件清空保存 = 恢复默认模板

网页上是一张卡片对应一条规则：右上角开关控制生不生效，删除按钮删掉这一条，名字直接点标题就能改（默认取这条规则第一个 `notify` 的标题），改完点「保存并生效」。开关和名字的落点都是规则上方那段注释，文件依旧是纯文本，用脚本或 scp 改也能表达同一个意思：

```
# 名称: 温度看门狗
# 停用
if (cpu_temp > 90) { notify("夜里静音", "CPU 温度 {cpu_temp}℃"); }
```

`# 名称:` 只是给人看的，引擎不读；`# 停用`（或 `# off` / `# disabled`）引擎读到就跳过这条。

规则文件是**分块解析**的：写错的那一块只让那一块失效，卡片标红并给出「第 N 行：原因」，其它规则照常跑，不会被一起拖下水。点「保存并生效」时仍然整体校验——有语法错就不写盘，直接告诉你第几行错在哪，改完再存，所以错误也不会被悄悄存进文件。

变量说明不在文件里维护了，网页右侧「实时采集值」按 `Services/VariableCatalog.cs` 的清单逐条显示：中文名、当前值、单位、变量名一一对应，写条件直接对着抄。改这份清单就等于改界面上的说明。

时间相关的变量：数值型 `hour` / `minute` / `dow`（0=周日）/ `min_of_day`（一天第几分钟，0–1439）/ `day` / `month`，用来写时间窗条件；文本型 `{date}` `{time}` `{weekday}` `{datetime}` 直接插进消息正文。`min_of_day >= 480 && min_of_day < 1320` 就是 8:00–22:00。

### 外部信号探活（LuCI「TCP 探活清单」等三项）

不想只盯着路由自己的指标，可以让插件去探内网设备和 HTTP 服务，探活结果既是变量也是事件源：

| LuCI 字段（UCI） | 写法 | 产出 |
| --- | --- | --- |
| `probe_hosts` | `nas=192.168.2.10:5000,pc=192.168.2.24:3389` | `ping_nas`=1/0（不写端口按 80），事件 `host.up` / `host.down` |
| `probe_urls` | `immich=http://192.168.2.10:2283` | `http_immich`=状态码（0=连不上）、`http_immich_ms`=耗时，2xx/3xx 算正常，掉出去发 `http.down`，恢复发 `http.up` |
| `wan_ip_url` | `http://ip.3322.net` | `{wan_ip}`，IP 变了发 `wan.change`（字段 `{ip}` / `{old}`） |

```c
on host.down cooldown 10m {
    notify("NAS 掉了", "探不到 {target}，可能是断电或网线松了") group="nas";
}

if (http_immich >= 500 || http_immich == 0) cooldown 15m {
    notify("Immich 挂了", "状态码 {http_immich}，耗时 {http_immich_ms}ms") group="nas";
}

on wan.change {
    notify("公网 IP 变了", "{old} → {ip}，记得核对 DDNS") group="net";
}
```

探活变量会直接出现在网页「设备与容器」的采集值里（`ping_*` / `http_*` / `wan_ip`），配了才有。`wan_ip_url` 推荐国内可直连的 `http://ip.3322.net`（纯文本），`api.ipify.org` 这类境外站点在家宽上经常连不通。

### 失败重试队列

推送失败会自动分辨原因：**网络类**（连接被拒、超时、DNS 解析失败、限流、5xx）会进 `retry.json` 稍后补发，**密钥错、格式错**这类重试也没用的直接失败、不排队。

- 默认 5 分钟后补发，最多 3 次（LuCI 里「失败重试间隔 / 最多重试次数」可调）
- 队列落盘，容器重启、路由重启都不丢
- 补发成功在「推送日志」里记为来源 `重试`，最终放弃会写一条错误日志
- 重试由后台服务每 30 秒扫一次，不影响采集周期

**为什么要 `--network host`**：ARP 表是按网络命名空间隔离的，容器在 bridge 模式下只能看到 `docker0` 的几条记录，`net.join` / `net.leave` 永远不会触发。容器同时只读挂载了宿主 `/`、`/sys`、`/tmp` 和 `docker.sock`，用来读磁盘、温度、租约里的主机名和容器状态。`docker.sock` 权限等同 root，所以**别把这个容器的端口映射到公网**。

返回值里 `results[]` 逐条给出 `status` / `transport`（apns / fcm / hms / wns）/ `reason`，失败原因会翻译成人话，例如：

- `unknown_key` → 密钥不存在或已删除
- `quota_exceeded` → 当天配额用完
- `no_device` → 这把密钥下没有可投递的设备

## 来电联动（可选）

`call-notify.conf` 是 Asterisk 片段，挂到来电上下文里即可：

```
exten => s,n,System(/usr/bin/meowpush-push --call "${CALLERID(num)}" "")
```

来电走 `time-sensitive` 级别 + 固定 `collapse_id`，新来电覆盖旧通知，不会刷屏。

## 镜像

插件默认用本地镜像 `meowpush:1.0.0`。启动时按「本地已有 → `docker pull` → 用 ipk 自带上下文构建」的顺序找镜像。

镜像本身极薄：`FROM mcr.microsoft.com/dotnet/aspnet:10.0` + 一个 40KB 的 dll，**不需要 SDK**，路由上首次构建只花十几秒。

```sh
# 在路由上手动重建
cd /usr/share/meowpush/build && docker build -t meowpush:1.0.0 .
```

## 打包 ipk

```sh
# Linux / WSL / 软路由上
sh build-ipk.sh
```

```powershell
# Windows 原生（PowerShell 7）
pwsh -File .\build-ipk.ps1
pwsh -File .\build-ipk.ps1 -SkipPublish   # 复用已编译的 dll，只重打包
```

产物：`dist/luci-app-meowpush_1.0.0-1_all.ipk`（`dist/` 不入库，发布到 Releases）。

用 buildroot 构建也可以，插件目录就是标准 `luci.mk` 包：

```sh
cp -r luci-app-meowpush package/
make package/luci-app-meowpush/compile V=s
```

## 上架 iStore 的材料

iStore 是人工收录制，需要两份 PR：

1. **元数据** → [`linkease/openwrt-app-meta`](https://github.com/linkease/openwrt-app-meta) 的 `pending` 分支，把 `app-meta-meowpush/` 整个目录放到 `applications/` 下；
2. **ipk** → [`linkease/istore-repo`](https://github.com/linkease/istore-repo) 的 `pending` 分支，按架构放包（本插件 `all` 架构，一个包即可）。

`app-meta-meowpush/Makefile` 里已经把 `META_DEPENDS`、`META_LUCI_ENTRY`、`META_AUTOCONF` 按 iStore 规范写好，`logo.png` 为 256×256 图标，`config.sh` 负责安装时写默认值并启动服务。


### 提交前自检（照 iStore 仓库的现行规范逐条对过）

| 检查项 | 本仓库现状 |
| --- | --- |
| 目录名 `app-meta-<pkg>` 放在 `applications/` 下 | `app-meta-meowpush/` ✓ |
| `logo.png` ≤256×256 且 ≤50KB | 256×256、7.7KB（8 位调色板压缩）✓ |
| 依赖 Docker 时用 `+docker-deps` 而不是 `+docker` | `META_DEPENDS:=+luci-app-meowpush +docker-deps` ✓ |
| 架构无关的包不写 `META_ARCH`（写了会限制可装设备） | ipk 为 `Architecture: all`，但依赖 docker，保留 `META_ARCH:=x86_64 aarch64` |
| `META_AUTOCONF` + `META_UCI` 与 `config.sh` 一致 | `enable` + `meowpush` ✓ |
| ipk 放 `istore-repo` 的 `bin/packages/all/nas_luci/`（或 `store/`） | `luci-app-meowpush_1.0.0-1_all.ipk` |

PR 描述里要勾选：文件已上传、元数据分支基于 `main`、包分支基于 `pending`、是否开源（是）、代码仓库地址（本仓库 https://github.com/lililiqings/MeoWPush ）。

## 常见问题

**Q：为什么默认端口是 8091？**
旧版「鸿蒙推送服务」占着 8090。两个都装着就自动错开；如果你停掉了旧插件，把端口改成 8090 也行。

**Q：推送返回 `ok:false` + `unknown_key`？**
密钥复制错了或已在 App 里删掉。重新复制一遍，注意别带上空格。

**Q：返回 `INVALID_KEY_FORMAT`？**
填的东西不是 Push Key。MeowPush 的推送密钥一定以 `mpdv`（设备）/ `mpap`（应用）/ `mpgrp`（设备组）开头；`mw_` 开头的是账号 API Key，只能用在管理类接口，推不了通知。去 App 的 Push Keys 页面点复制按钮拿完整的一串。

**Q：接口地址被改成了别的域名？**
「推送接口地址」这个高级项只该填 `https://send.meowpush.com/`。填错会把整个请求发到不相干的地方，报错会变成「响应不是合法 JSON」。改回默认值保存即可。

**Q：`accepted` 是 1 但手机没响？**
`accepted` 只代表 APNs/FCM/HMS 收下了。检查手机通知权限、省电白名单，以及 MeowPush App 里「通知历史」是否收到。

**Q：升级插件后密钥丢了？**
`/etc/config/meowpush` 已列入 `conffiles`，`opkg` 升级会保留；`keys.txt` 在 `/etc/meowpush/configs`，卸载也不删。

**Q：容器起不来？**
`docker logs meowpush` 看日志；多半是镜像没构建成功（`cd /usr/share/meowpush/build && docker build -t meowpush:1.0.0 .`），或者 `aspnet:10.0` 基础镜像拉不下来。

**Q：能给别人用吗？**
可以，但它和旧插件一样是「私用服务」：调用口令就是唯一的门禁，别把 8091 端口映射到公网。

## 许可

MIT
