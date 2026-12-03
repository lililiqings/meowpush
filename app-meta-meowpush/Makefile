# This is free software, licensed under the MIT License.
include $(TOPDIR)/rules.mk
PKG_VERSION:=1.0.0
PKG_RELEASE:=1
META_TITLE:=MeoW 推送服务
META_TITLE.en:=MeoW Push Service
META_DEPENDS:=+luci-app-meowpush +docker-deps
META_DESCRIPTION:=在 iStoreOS 上把来电/告警/备份完成等事件经 MeowPush 推到手机通知栏。手机端装官方 App 即可，不用自己申请开发者账号、不用管包名和签名证书，iOS/安卓/鸿蒙都能收。
META_DESCRIPTION.en:=Forward call/alert events from iStoreOS to your phone through MeowPush. Just install the official app - no developer account, bundle name or signing certificate needed.
META_AUTHOR:=lililiqings
META_ARCH:=x86_64 aarch64
META_TAGS:=nas service
META_LUCI_ENTRY:=/cgi-bin/luci/admin/services/meowpush
META_WEBSITE:=https://github.com/lililiqings/meowpush
META_AUTOCONF:=enable
META_UCI:=meowpush
include ../../meta.mk
# call BuildPackage - OpenWrt buildroot signature

