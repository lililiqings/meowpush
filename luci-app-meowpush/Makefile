#
# luci-app-meowpush - MeoW Push Service for iStoreOS / OpenWrt
#
# 本文件用于 OpenWrt buildroot（iStore 官方构建也会读它）。
# 本地不打 buildroot 时可用仓库根的 build-ipk.ps1 / build-ipk.sh 直接出包。
#
include $(TOPDIR)/rules.mk

PKG_NAME:=luci-app-meowpush
PKG_VERSION:=1.0.0
PKG_RELEASE:=1

PKG_LICENSE:=MIT
PKG_MAINTAINER:=lililiqings

LUCI_TITLE:=MeoW Push Service
LUCI_TITLE.zh-cn:=MeoW 推送服务
LUCI_DESCRIPTION:=\
 Forward LAN events (incoming calls, NAS alerts) to phones through MeowPush HTTP API.
LUCI_DESCRIPTION.zh-cn:=\
 在 iStoreOS 上把来电/告警/备份完成等事件经 MeowPush 推到手机通知栏，手机端装官方 App 即可，无需自建证书。
LUCI_DEPENDS:=+docker
LUCI_PKGARCH:=all

define Package/$(PKG_NAME)/conffiles
/etc/config/meowpush
endef

define Package/$(PKG_NAME)/postinst
#!/bin/sh
[ -n "$${IPKG_INSTROOT}" ] && exit 0
mkdir -p /etc/meowpush/configs
chmod 700 /etc/meowpush /etc/meowpush/configs 2>/dev/null
chmod 600 /etc/config/meowpush 2>/dev/null
chmod 755 /etc/init.d/meowpush /usr/libexec/meowpush-run /usr/bin/meowpush-push 2>/dev/null
/etc/init.d/meowpush enable >/dev/null 2>&1
/etc/init.d/meowpush restart >/dev/null 2>&1
exit 0
endef

define Package/$(PKG_NAME)/prerm
#!/bin/sh
[ -n "$${IPKG_INSTROOT}" ] && exit 0
/etc/init.d/meowpush stop >/dev/null 2>&1
/etc/init.d/meowpush disable >/dev/null 2>&1
exit 0
endef

include $(TOPDIR)/feeds/luci/luci.mk

# call BuildPackage - OpenWrt buildroot signature
