# 上架 iStore 操作清单（照着点，10 分钟）

仓库已经是 PR-ready 状态，只差在网页上点几下。两份 PR 都基于各自仓库的现行分支：

- 元数据 → [linkease/openwrt-app-meta](https://github.com/linkease/openwrt-app-meta)，目标分支 **main**
- 安装包 → [linkease/istore-repo](https://github.com/linkease/istore-repo)，目标分支 **pending**

## 一、元数据 PR

1. 打开 https://github.com/linkease/openwrt-app-meta ，点右上 **Fork**（如果以前 Fork 过，先删掉旧 fork 再 Fork）。
2. 在你的 fork 里，从 `main` 新建分支 `add_app_meowpush`。
3. 上传整个 `app-meta-meowpush/` 目录到 `applications/` 下，最终路径是：

```
applications/app-meta-meowpush/Makefile
applications/app-meta-meowpush/logo.png
applications/app-meta-meowpush/config.sh
```

4. 提 PR，标题用 `add app-meta-meowpush`，描述：

```
新增插件：MeoW 推送服务（luci-app-meowpush）

- 形态：LuCI 应用，菜单在 服务 → MeoW 推送服务，Architecture: all
- 依赖：+docker-deps（服务端是 .NET 10 容器，跑在路由 docker 里，默认端口 8091）
- 推送通道：MeowPush 官方 HTTP 接口，手机端装官方 App 即可
- 代码仓库：https://github.com/lililiqings/meowpush
- 已按规范：logo 256×256 / 7.7KB、META_AUTOCONF=enable、META_UCI=meowpush、config.sh 写默认值并启动
- 开源：是（MIT）
```

## 二、安装包 PR

1. 打开 https://github.com/linkease/istore-repo ，Fork（同样先删旧 fork）。
2. 从 `pending` 新建分支 `add_luci-app-meowpush`。
3. 上传 ipk 到：

```
bin/packages/all/nas_luci/luci-app-meowpush_1.0.0-1_all.ipk
```

包可以直接从 Release 下载：
https://github.com/lililiqings/meowpush/releases/download/v1.0.0/luci-app-meowpush_1.0.0-1_all.ipk

4. 提 PR，标题 `add luci-app-meowpush 1.0.0`，描述里带上元数据 PR 链接。

## 三、自检（iStore 会看的几条）

| 项 | 要求 | 本仓库 |
| --- | --- | --- |
| 图标 | ≤256×256、≤50KB | 256×256、7.7KB |
| Docker 依赖 | 用 `+docker-deps` | `META_DEPENDS:=+luci-app-meowpush +docker-deps` |
| 自动配置 | `META_AUTOCONF:=enable` + `META_UCI:=meowpush`，`config.sh` 对应 | 一致 |
| LuCI 入口 | `META_LUCI_ENTRY` 指向真实页面 | `/cgi-bin/luci/admin/services/meowpush` |
| 包架构 | `all` 放 `bin/packages/all/<feed>/` | `nas_luci/` |
| 卸载干净 | ipk 的 conffiles 只保 `/etc/config/meowpush` | 是 |

## 四、合并后

iStore 收录后，在「iStore → 全部软件」搜「MeoW 推送」即可安装。更新版本时：

1. 改 `PKG_VERSION` / `PKG_RELEASE`，重新打 ipk；
2. 新 ipk 传到 `istore-repo` 的 `pending`；
3. 元数据 `PKG_VERSION` 同步，`PKG_RELEASE` 不变时不用再提元数据 PR。
