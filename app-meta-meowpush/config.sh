#!/bin/sh
# iStore 安装/开关时由 istorea 调用
#   ISTORE_CONF_DIR : 应用配置目录（本插件数据量小，仍放在 /etc/meowpush/configs）
#   ISTORE_DONT_START : 非空表示只装不启动
[ -z "$ISTORE_CONF_DIR" ] && exit 1

ENABLED=1
if [ -n "$ISTORE_DONT_START" ]; then
	ENABLED=0
fi

mkdir -p /etc/meowpush/configs || exit 1
chmod 700 /etc/meowpush /etc/meowpush/configs 2>/dev/null
chmod 600 /etc/config/meowpush 2>/dev/null
[ -f /etc/meowpush/configs/keys.txt ] && chmod 600 /etc/meowpush/configs/keys.txt

uci -q batch <<-EOF >/dev/null || exit 1
	set meowpush.main.enabled=$ENABLED
	set meowpush.main.datadir='/etc/meowpush/configs'
	commit meowpush
EOF

/etc/init.d/meowpush restart || true
