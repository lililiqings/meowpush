'use strict';
'require view';
'require form';
'require fs';
'require uci';
'require ui';
'require poll';

// ============================================================
//  MeoW 推送服务（meowpush）LuCI 配置页
//  形态对齐 DDNS-GO：顶部运行状态 + 「打开WEB界面」+「发送测试」，
//  下面表单 + 保存并应用
//  服务本体是 Docker 容器，这里只改 UCI，然后由 /etc/init.d/meowpush 重建容器
// ============================================================

var DOCKER = '/usr/bin/docker';
var NAME   = 'meowpush';   // 容器名，同时也是 UCI 配置名

// 查询容器是否在跑
function checkRunning() {
	return fs.exec(DOCKER, [ 'inspect', '-f', '{{.State.Running}}', NAME ]).then(function(res) {
		return res.code === 0 && String(res.stdout || '').trim() === 'true';
	}).catch(function() {
		return false;
	});
}

// 顶部状态行
function statusHtml(running, port) {
	var html = running
		? '<em><span style="color:green">✓ <strong>MeoW 推送服务 运行中</strong></span></em>'
		: '<em><span style="color:red">✗ <strong>MeoW 推送服务 未运行</strong></span></em>';

	if (running && port) {
		var url = window.location.protocol + '//' + window.location.hostname + ':' + port + '/';
		html += '&#160;<a class="btn cbi-button cbi-button-apply" href="' + url +
			'" target="_blank" rel="noopener">打开WEB界面</a>';
	}

	return html;
}

return view.extend({
	load: function() {
		return uci.load('meowpush');
	},

	render: function() {
		var port = String(uci.get('meowpush', 'main', 'port') || '8091').replace(/[^0-9]/g, '') || '8091';

		// ---------- 状态栏 ----------
		var statusEl = E('p', { 'id': 'meowpush_status' }, '<span class="spinning"></span> 正在检查运行状态…');

		poll.add(function() {
			return checkRunning().then(function(running) {
				statusEl.innerHTML = statusHtml(running, port);
			});
		}, 5);

		// ---------- 表单 ----------
		var m = new form.Map('meowpush', 'MeoW 推送服务',
			'把手机来电、NAS 告警、备份完成等事件推送到手机通知栏。' +
			'推送经 MeowPush 发出，手机端装官方 MeowPush App 即可，不用自己打包签名。' +
			'这里只管服务和密钥；发通知、选级别、填链接去顶部「打开WEB界面」。' +
			'服务以 Docker 容器（' + NAME + '）运行，改端口 / 密钥后点“保存并应用”会自动重建容器生效。');

		var s = m.section(form.NamedSection, 'main', 'meowpush');

		var o = s.option(form.Flag, 'enabled', '启用',
			'取消勾选后服务停止，开机也不会自启');
		o.default = '1';
		o.rmempty = false;

		o = s.option(form.TextValue, 'push_keys', '推送密钥',
			'从 MeowPush App 的 Push Keys 页面点复制按钮拿到的整串，每行一个。' +
			'格式一定是 <code>mpdv</code>（设备）/ <code>mpap</code>（应用）/ <code>mpgrp</code>（设备组）开头；' +
			'以 <code>mw_</code> 或别的字符开头的是账号 API Key，推不了。' +
			'想区分用途就写「别名=key」，例如：<code>nas=mpdv0000xxxx</code>；' +
			'别名不写就自动叫 key1、key2，接口里用 <code>aliases</code> 可只推其中一个。' +
			'文件落在 /etc/meowpush/configs/keys.txt（权限 600），不进容器命令行。');
		o.rows = 2;
		o.placeholder = 'nas=mpdv...';
		o.rmempty = true;

		o = s.option(form.Value, 'api_key', '调用口令（X-Api-Key）',
			'给脚本用的门禁：curl / Asterisk / HomeAssistant 调 <code>/api/push</code> 时要在请求头里带同一个值。' +
			'网页测试页和命令行工具都不用它，所以平时不用管；留空 = 不校验，内网任何设备都能调接口。');
		o.placeholder = '留空 = 不校验';
		o.rmempty = true;
		o.validate = function(section_id, value) {
			value = String(value || '').trim();
			if (!value || /^[A-Za-z0-9_.-]{8,64}$/.test(value)) {
				return true;
			}
			return '口令只用字母数字和 _ . - ，长度 8~64 位（太短容易被猜到）';
		};

		// 通知级别 / 有效期 / 分组属于「这次推送」的参数，已经挪到 WEB 界面里按条填
		o = s.option(form.Value, 'port', '监听端口',
			'网页与 API 的访问端口，改完自动重建容器。默认 8091，避开鸿蒙推送服务占用的 8090');
		o.default = '8091';
		o.datatype = 'port';
		o.placeholder = '8091';
		o.rmempty = false;

		o = s.option(form.Value, 'web_user', '网页登录账号',
			'打开 WEB 界面时用的账号。账号和密码都填了才开启登录校验，留空则局域网内直接打开');
		o.placeholder = '留空 = 不需要登录';
		o.rmempty = true;

		o = s.option(form.Value, 'web_password', '网页登录密码',
			'只对 WEB 界面（浏览器）生效，和脚本用的调用口令是两回事');
		o.password = true;
		o.placeholder = '留空 = 不需要密码';
		o.rmempty = true;

		// 调用口令只在脚本调 /api/push 时需要；网页走 30 分钟一次性页面令牌，不用填

		// ---------- 以下为高级参数 ----------
		o = s.option(form.Value, 'endpoint', '推送接口地址',
			'高级：一般不用改。只该填 <code>https://send.meowpush.com/</code>，' +
			'自建代理时才换成自己的地址。填成别的网址，整条请求会发到不相干的地方，报错会变成「全部失败」');
		o.default = 'https://send.meowpush.com/';
		o.rmempty = false;
		// 挡住手滑：这一栏填错不会有明显报错，只会在推送时表现为「Name or service not known」
		o.validate = function(section_id, value) {
			value = String(value || '').trim();
			if (!value) {
				return true;
			}
			if (value.replace(/\/+$/, '').toLowerCase() === 'https://send.meowpush.com') {
				return true;
			}
			return '这里只该填 https://send.meowpush.com/ （没有 api. 前缀，也不要换成别的网址），' +
				'你要打开的网页请填在推送内容的「点击链接」里';
		};

		o = s.option(form.Value, 'image', '容器镜像',
			'高级：镜像不存在时会用 ipk 自带的 Dockerfile 就地构建（只需拉 aspnet 运行时）');
		o.default = 'meowpush:1.0.0';
		o.rmempty = false;

		o = s.option(form.Value, 'datadir', '数据目录（挂载到容器 /data）',
			'高级：存放 keys.txt，重建容器不丢数据');
		o.default = '/etc/meowpush/configs';
		o.rmempty = false;

		o = s.option(form.Value, 'tick', '采集周期（秒）',
			'多久采一次指标、判一次规则。默认 10 秒：单核约 2% CPU；' +
			'改成 1 秒实时性更好，但单核约 9~10% CPU，一般没必要（at 规则是分钟粒度）');
		o.default = '10';
		o.datatype = 'range(1,300)';
		o.rmempty = false;

		// ---------- 外部信号探活（可选，不填就不采集） ----------
		o = s.option(form.TextValue, 'probe_hosts', 'TCP 探活清单',
			'每项 <code>名字=IP:端口</code>，逗号分隔，例如 <code>nas=192.168.2.10:5000,pc=192.168.2.24:3389</code>。' +
			'名字只留字母数字下划线，探活结果就是变量 <code>ping_名字</code>（1 通 / 0 断）；' +
			'连通断开时触发事件 <code>host.down</code> / <code>host.up</code>。不写端口按 80。');
		o.rows = 2;
		o.placeholder = 'nas=192.168.2.10:5000,pc=192.168.2.24:3389';
		o.rmempty = true;

		o = s.option(form.TextValue, 'probe_urls', 'HTTP 探活清单',
			'每项 <code>名字=地址</code>，逗号分隔，例如 <code>immich=http://192.168.2.10:2283</code>。' +
			'结果是变量 <code>http_名字</code>（HTTP 状态码，0 = 连不上）和 <code>http_名字_ms</code>（耗时毫秒）；' +
			'2xx/3xx 视为正常，掉出这个区间触发 <code>http.down</code>，恢复触发 <code>http.up</code>。');
		o.rows = 2;
		o.placeholder = 'immich=http://192.168.2.10:2283';
		o.rmempty = true;

		o = s.option(form.Value, 'wan_ip_url', '外网 IP 查询地址',
			'填了才会查外网 IP：变量 <code>{wan_ip}</code>，IP 变化时触发事件 <code>wan.change</code>' +
			'（字段 <code>{ip}</code> / <code>{old}</code>），DDNS 没更新、宽带换了 IP 都靠它。' +
			'推荐 <code>http://ip.3322.net</code>（国内直连、纯文本）；' +
			'<code>https://api.ipify.org</code> 这类境外站点在家宽上常常连不通。留空 = 不查。');
		o.placeholder = 'http://ip.3322.net';
		o.rmempty = true;

		o = s.option(form.Value, 'wan_ip_min', '外网 IP 查询间隔（分钟）',
			'高级：默认 10 分钟查一次，太勤没意义还会被接口限流');
		o.default = '10';
		o.datatype = 'range(1,1440)';
		o.rmempty = true;

		o = s.option(form.Value, 'probe_timeout', '探活超时（毫秒）',
			'高级：TCP/HTTP 单次超时，默认 1500。局域网设备响应慢就调大');
		o.default = '1500';
		o.datatype = 'range(200,5000)';
		o.rmempty = true;

		o = s.option(form.Value, 'retry_minutes', '失败重试间隔（分钟）',
			'只重试网络类失败（超时、DNS 挂、限流、5xx），密钥错误这类不重试。默认 5 分钟后再补发一次');
		o.default = '5';
		o.datatype = 'range(1,120)';
		o.rmempty = true;

		o = s.option(form.Value, 'retry_max', '最多重试次数',
			'高级：默认 3 次，超过就放弃并记进推送日志');
		o.default = '3';
		o.datatype = 'range(1,10)';
		o.rmempty = true;

		// ---------- 渲染并把状态栏插到最上面 ----------
		return m.render().then(function(node) {
			// 推送密钥那个多行框：LuCI 只按 rows 算高度，主题还把 textarea 拉满宽度，
			// 这里直接压成两行高度，避免一屏全被它占掉
			var ta = node.querySelector('textarea');
			if (ta) {
				ta.rows = 2;
				ta.style.width = '100%';
				ta.style.height = '46px';
				ta.style.minHeight = '46px';
				ta.style.maxHeight = '120px';
				ta.style.resize = 'vertical';
				ta.style.padding = '4px 6px';
			}

			// 发消息、写规则、看采集值全在网页端（左侧目录栏），这里只留一个入口
			var bar = E('div', { 'class': 'cbi-section', 'id': 'meowpush_bar' }, [
				statusEl,
				E('div', { 'style': 'text-align:right;font-style:italic;margin-top:6px' }, [
					E('span', {}, '© MeoWPush 本地插件')
				])
			]);

			node.insertBefore(bar, node.firstChild);
			return node;
		});
	}
});
