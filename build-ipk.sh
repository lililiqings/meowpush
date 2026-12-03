#!/bin/sh
# 不依赖 OpenWrt buildroot 的本地打包脚本（Linux / WSL / 软路由上直接跑）
# 用法：
#   sh build-ipk.sh                 # 编译 + 打包
#   sh build-ipk.sh --skip-publish  # 复用已编译 dll，只重打包
#   sh build-ipk.sh --version 1.0.1 --release 2
set -e

cd "$(dirname "$0")"

PKG=luci-app-meowpush
VERSION=1.0.0
RELEASE=1
SKIP_PUBLISH=0
OUTDIR=dist

while [ $# -gt 0 ]; do
	case "$1" in
		--skip-publish) SKIP_PUBLISH=1; shift ;;
		--version) VERSION="$2"; shift 2 ;;
		--release) RELEASE="$2"; shift 2 ;;
		--outdir) OUTDIR="$2"; shift 2 ;;
		*) echo "未知参数: $1" >&2; exit 1 ;;
	esac
done

ROOT="$PKG/root"
PUBLISH="$ROOT/usr/share/meowpush/build/publish"

# 1. 编译服务端（框架依赖，不要 apphost / pdb）
if [ "$SKIP_PUBLISH" = "0" ]; then
	command -v dotnet >/dev/null 2>&1 || { echo "找不到 dotnet，可加 --skip-publish 复用已编译产物" >&2; exit 1; }
	dotnet publish server/MeowPushServer -c Release -o "$PUBLISH" --nologo
fi
[ -f "$PUBLISH/MeowPushServer.dll" ] || { echo "缺少 $PUBLISH/MeowPushServer.dll" >&2; exit 1; }
rm -f "$PUBLISH/web.config"

# 2. 控制文件
WORK=$(mktemp -d)
trap 'rm -rf "$WORK"' EXIT
mkdir -p "$WORK/ctl"

SIZE=$(du -sk "$ROOT" | cut -f1)
cat > "$WORK/ctl/control" <<EOF
Package: $PKG
Version: $VERSION-$RELEASE
Depends: libc, luci-base, docker
Source: package/$PKG
SourceName: $PKG
Section: luci
SourceDateEpoch: $(date +%s)
Architecture: all
Installed-Size: $SIZE
Description:  MeoW 推送服务 - 经 MeowPush 把路由事件推到手机通知栏
 在 iStoreOS/OpenWrt 上用 docker 跑一个轻量 ASP.NET Core 服务，接收本机脚本
 或来电事件，调用 MeowPush 公开接口投递到 iOS/安卓/鸿蒙手机。
EOF

cat > "$WORK/ctl/conffiles" <<EOF
/etc/config/meowpush
EOF

cat > "$WORK/ctl/postinst" <<'EOF'
#!/bin/sh
[ -n "${IPKG_INSTROOT}" ] && exit 0
mkdir -p /etc/meowpush/configs
chmod 700 /etc/meowpush /etc/meowpush/configs 2>/dev/null
chmod 600 /etc/config/meowpush 2>/dev/null
[ -f /etc/meowpush/configs/keys.txt ] && chmod 600 /etc/meowpush/configs/keys.txt
/etc/init.d/meowpush enable
/etc/init.d/meowpush restart >/dev/null 2>&1
exit 0
EOF

cat > "$WORK/ctl/prerm" <<'EOF'
#!/bin/sh
[ -n "${IPKG_INSTROOT}" ] && exit 0
/etc/init.d/meowpush stop >/dev/null 2>&1
/etc/init.d/meowpush disable >/dev/null 2>&1
exit 0
EOF

cat > "$WORK/ctl/postrm" <<'EOF'
#!/bin/sh
[ -n "${IPKG_INSTROOT}" ] && exit 0
rm -rf /etc/meowpush
exit 0
EOF

chmod 755 "$WORK/ctl/postinst" "$WORK/ctl/prerm" "$WORK/ctl/postrm"

# 3. 三层 tar
echo "2.0" > "$WORK/debian-binary"
TAR="tar --owner=0 --group=0 --numeric-owner --sort=name"
(cd "$WORK/ctl" && $TAR -czf "$WORK/control.tar.gz" ./control ./conffiles ./postinst ./prerm ./postrm)
(cd "$ROOT" && $TAR -czf "$WORK/data.tar.gz" .)

mkdir -p "$OUTDIR"
IPK="$OUTDIR/${PKG}_${VERSION}-${RELEASE}_all.ipk"
(cd "$WORK" && $TAR -czf "$OLDPWD/$IPK" ./debian-binary ./control.tar.gz ./data.tar.gz)

echo "已生成: $IPK ($(du -h "$IPK" | cut -f1))"
