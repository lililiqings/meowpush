/// <summary>
/// Web 界面：单页 + 左侧目录栏（消息发送测试 / 规则引擎 / 设备与容器 / 语法速查）
/// 这一层只负责展示与调接口，采集、规则判断、推送全在 Services 里，换 UI 不影响业务
/// </summary>
partial class Program
{
    internal static readonly string ShellPage = """
<!DOCTYPE html>
<html lang="zh-CN">
<head>
<meta charset="utf-8">
<meta name="viewport" content="width=device-width,initial-scale=1">
<title>MeoW 推送服务</title>
<style>
  :root{--brand:#0a59f7;--line:#e4e6ec;--bg:#f5f6f8;--ink:#1a1a1a;--muted:#8a8f98}
  *{box-sizing:border-box}
  /* 整页不滚，只让右栏内容区滚：目录栏就永远钉在原地 */
  html,body{height:100%;margin:0;overflow:hidden}
  body{font-family:system-ui,-apple-system,"HarmonyOS Sans","PingFang SC",sans-serif;background:var(--bg);color:var(--ink);display:flex}
  /* ---------- 左侧目录栏 ---------- */
  aside{width:216px;flex:0 0 216px;background:#fff;border-right:1px solid var(--line);display:flex;flex-direction:column;height:100%}
  .brand{padding:20px 20px 16px;border-bottom:1px solid #f0f1f4}
  .brand b{font-size:19px;letter-spacing:.5px}
  .brand i{display:block;font-style:normal;font-size:12px;color:var(--muted);margin-top:3px}
  nav{padding:10px 8px;flex:1;overflow:auto}
  .item{display:block;padding:10px 12px;margin-bottom:2px;border-radius:9px;font-size:14px;color:#3a3f47;text-decoration:none;cursor:pointer;border-left:3px solid transparent}
  .item:hover{background:#f6f8fb}
  .item.active{background:#eef4ff;color:var(--brand);font-weight:600;border-left-color:var(--brand)}
  .foot{padding:12px 16px;border-top:1px solid #f0f1f4;font-size:12px;color:var(--muted)}
  .footrow{display:flex;justify-content:space-between;align-items:center}
  .foot em{font-style:normal}
  /* ---------- 右侧内容 ---------- */
  main{flex:1;min-width:0;height:100%;max-width:1180px;overflow-y:auto;overscroll-behavior:contain;padding:22px 26px 40px}
  h1{font-size:20px;margin:0 0 4px}
  h2{font-size:14px;margin:0 0 10px;color:#333}
  p.sub{color:var(--muted);font-size:13px;margin:0 0 18px;line-height:1.65}
  .panel{display:none}
  .panel.active{display:block}
  .card{background:#fff;border-radius:14px;padding:16px;box-shadow:0 2px 10px rgba(0,0,0,.05);margin-bottom:14px}
  label{display:block;font-size:13px;color:#555;margin:12px 0 6px}
  .hint{display:block;font-size:12px;color:#9aa0a6;line-height:1.5;margin:5px 2px 0}
  input,select,textarea{width:100%;box-sizing:border-box;padding:10px 12px;border:1px solid var(--line);border-radius:10px;font-size:14px;outline:none;background:#fff;font-family:inherit}
  input:focus,select:focus,textarea:focus{border-color:var(--brand)}
  .row{display:flex;gap:12px}
  .row>div{flex:1;min-width:0}
  button{padding:10px 18px;border:0;border-radius:9px;font-size:14px;font-weight:600;cursor:pointer;font-family:inherit}
  .primary{background:var(--brand);color:#fff}
  .ghost{background:#eef1f6;color:#333}
  button:disabled{opacity:.55;cursor:default}
  pre{margin:14px 0 0;background:#0f1115;color:#9be89b;padding:12px;border-radius:10px;font-size:12px;overflow:auto;white-space:pre-wrap;min-height:44px}
  .msg{font-size:13px;color:var(--muted)}
  .ok{color:#128a12}.bad{color:#c22}
  .kv{display:grid;grid-template-columns:repeat(auto-fill,minmax(126px,1fr));gap:8px}
  .kv div{background:#f7f8fa;border-radius:8px;padding:8px 10px}
  .kv b{display:block;font-size:12px;color:#666;font-weight:500;margin-bottom:2px}
  .kv span{font-size:15px;font-weight:600;color:#111;word-break:break-all}
  table{width:100%;border-collapse:collapse;font-size:13px}
  th,td{text-align:left;padding:8px;border-bottom:1px solid #f1f2f5;vertical-align:top}
  th{color:#666;font-weight:500;font-size:12px}
  .tag{padding:1px 8px;border-radius:999px;font-size:12px;white-space:nowrap}
  .tag.yes{background:#e7f7e7;color:#128a12}
  .tag.no{background:#f2f3f6;color:#777}
  .tag.down{background:#fdecec;color:#c22}
  code{background:#f4f5f8;border-radius:4px;padding:1px 5px;font-size:12px;font-family:ui-monospace,Consolas,monospace}
  .warn{color:#c60;font-size:13px;line-height:1.7}
  /* 规则搜索与筛选 */
  .rfind{display:flex;gap:10px;align-items:center;margin:12px 0 4px;flex-wrap:wrap}
  .rfind input{flex:1;min-width:180px;padding:7px 11px;font-size:13px;border-radius:9px}
  .chips{display:flex;gap:6px;flex-wrap:wrap}
  .chip{padding:4px 11px;border-radius:999px;background:#f2f4f8;color:#5b6474;font-size:12px;font-weight:500}
  .chip.on{background:var(--brand);color:#fff}
  .chip:hover{filter:brightness(.97)}
  /* 底部静音开关 */
  .mutebtn{margin:0;padding:3px 9px;border-radius:999px;background:#f2f4f8;color:#5b6474;font-size:11px;font-weight:500}
  .mutebtn.on{background:#ffe9e9;color:#c22}
  .grid2{display:flex;gap:16px;align-items:flex-start}
  .grid2>.col{flex:1;min-width:0}
  .grid2>.col.a{flex:1 1 58%}
  .grid2>.col.b{flex:1 1 42%}
  textarea{height:56vh;min-height:300px;font-family:ui-monospace,Consolas,Menlo,monospace;font-size:13px;line-height:1.6;resize:vertical}
  .bar{display:flex;align-items:center;gap:8px;margin-top:12px;flex-wrap:wrap}
  .scroll{max-height:260px;overflow:auto}
  /* ---------- 规则卡片 ---------- */
  .rules{display:flex;flex-direction:column;gap:10px}
  .ruleTop{display:flex;align-items:center;justify-content:space-between;gap:10px;margin-bottom:10px}
  .ruleTop button{padding:7px 14px}
  .rule{border:1px solid var(--line);border-radius:12px;padding:10px 12px;background:#fcfdff}
  .rule.off{background:#f6f7f9}
  .rule.broken{border-color:#e5484d;background:#fff7f7}
  .rule.broken .rkind{background:#fdecec;color:#c22}
  .rule .rhead{display:flex;align-items:center;gap:8px;flex-wrap:wrap;margin:0}
  .ridx{font-size:12px;color:#98a0ad;font-family:ui-monospace,Consolas,monospace}
  .rkind{padding:1px 8px;border-radius:999px;font-size:12px;background:#eef4ff;color:var(--brand);font-family:ui-monospace,Consolas,monospace}
  /* 规则名：平时像文字，点进去就能改 */
  .rname{flex:1;min-width:80px;width:auto;border:1px solid transparent;background:transparent;
         font-size:13px;font-weight:600;padding:4px 8px;border-radius:8px;color:#111;font-family:inherit}
  .rname:hover{background:#f1f4f9}
  .rname:focus{background:#fff;border-color:var(--brand);outline:none}
  .rname::placeholder{font-weight:400;color:#aab1bb}
  .rule.off .rname{color:#6b7280}
  .sw{display:flex;align-items:center;gap:5px;font-size:12px;color:#555;margin:0;white-space:nowrap;cursor:pointer}
  .sw input{width:auto;margin:0;padding:0;accent-color:var(--brand);cursor:pointer}
  .sw.on{color:#128a12;font-weight:600}
  .reval{background:#eef4ff;border:1px solid #dbe6ff;color:var(--brand);font-size:12px;padding:2px 8px;
         border-radius:8px;cursor:pointer;font-family:inherit}
  .reval:hover{background:#e2ecff}
  .reval:disabled{opacity:.5;cursor:default}
  .rtest{background:#eaf7ee;border:1px solid #d7ecdd;color:#128a2c;font-size:12px;padding:2px 8px;
         border-radius:8px;cursor:pointer;font-family:inherit}
  .rtest:hover{background:#ddf2e3}
  .rtest:disabled{opacity:.5;cursor:default}
  .rdel{background:none;border:0;color:#c66;font-size:12px;padding:2px 4px;cursor:pointer;font-family:inherit}
  .rdel:hover{color:#c22;text-decoration:underline}
  .rtext{display:block;width:100%;margin-top:8px;padding:8px 10px;border:1px solid var(--line);border-radius:9px;
         font-family:ui-monospace,Consolas,monospace;font-size:13px;line-height:1.55;height:auto;min-height:52px;
         resize:vertical;outline:none;background:#fff;color:#111}
  .rtext:focus{border-color:var(--brand)}
  .rverdict{margin-top:6px;font-size:12px;color:#777;line-height:1.5}
  /* 推送日志 */
  .lgpill{display:inline-block;padding:1px 8px;border-radius:999px;font-size:12px;background:#eef4ff;color:var(--brand)}
  .lgpill.ok{background:#e8f7ec;color:#128a2c}
  .lgpill.warn{background:#fff4e2;color:#a86a00}
  .lgpill.bad{background:#fdecec;color:#c22}
  .lgpill.src{background:#f2f4f8;color:#5b6474}
  .lgtitle{font-weight:600;color:#111}
  .lgbody{color:#555;margin-top:2px;white-space:pre-wrap;line-height:1.5}
  .lgerr{color:#c22;margin-top:2px;font-size:12px}
  .muted{color:#98a0ad}
  #logTbl td.muted{white-space:nowrap}
  #logTbl td{vertical-align:top;padding:10px 12px}
  #logTbl th{text-align:left}
  .rverdict .tag{margin-right:6px}
  /* ---------- 采集值卡片（带中文说明） ---------- */
  .vars{display:grid;grid-template-columns:repeat(auto-fill,minmax(118px,1fr));gap:8px}
  .vars div{background:#f7f8fa;border-radius:8px;padding:7px 9px}
  .vars b{display:block;font-size:12px;color:#555;font-weight:500;white-space:nowrap;overflow:hidden;text-overflow:ellipsis}
  #evt b{white-space:normal}
  .vars span{font-size:15px;font-weight:600;color:#111}
  .vars i{font-style:normal;font-size:11px;color:#888;margin-left:2px}
  .vars em{display:block;font-size:11px;color:#9aa0a6;font-family:ui-monospace,Consolas,monospace;font-style:normal;margin-top:1px}
  .syntax h3{font-size:14px;margin:18px 0 8px;color:#222}
  .syntax table{font-size:13px}
  .syntax td:first-child{white-space:nowrap;color:#0a59f7;font-family:ui-monospace,Consolas,monospace}
  @media (max-width:900px){
    html,body{height:auto;overflow:auto}
    body{display:block}
    aside{width:auto;height:auto;border-right:0;border-bottom:1px solid var(--line)}
    .brand{border:0;padding:12px 14px}
    .brand i{display:none}
    nav{display:flex;overflow-x:auto;padding:6px}
    .item{white-space:nowrap;border-left:0;border-bottom:3px solid transparent;margin:0}
    .item.active{border-left:0;border-bottom-color:var(--brand)}
    .foot{display:none}
    main{height:auto;max-width:none;overflow:visible;padding:16px}
    .grid2{flex-direction:column}
  }
</style>
</head>
<body>

<aside>
  <div class="brand"><b>MeoW</b><i>推送服务 · iStoreOS</i></div>
  <nav>
    <a class="item active" data-tab="send">消息发送测试</a>
    <a class="item" data-tab="rules">规则引擎</a>
    <a class="item" data-tab="devices">设备与容器</a>
    <a class="item" data-tab="log">推送日志</a>
    <a class="item" data-tab="syntax">语法速查</a>
  </nav>
  <div class="foot">
    <div class="footrow"><span id="health">● 检查中…</span><em>v1.0.0</em></div>
    <button class="mutebtn" id="muteBtn" style="width:100%;margin-top:8px"
            title="维护模式：静音期间规则照常判断，但只发 passive，不响不亮屏">静音 1 小时</button>
  </div>
</aside>

<main>
<!-- ================= 消息发送测试 ================= -->
<section class="panel active" id="p-send">
  <h1>消息发送测试</h1>
  <p class="sub">直接调本机 <code>/api/push</code>，经 MeowPush 发到手机通知栏。页面口令已随页面下发，不用再填 API Key。</p>
  <div class="card">
    <label>标题</label><input id="title" value="软路由测试">
    <label>内容</label><input id="body" value="这条消息来自 iStoreOS">
    <div class="row">
      <div>
        <label>级别</label>
        <select id="level">
          <option value="active">active（正常提醒）</option>
          <option value="time-sensitive">time-sensitive（时效，告警用）</option>
          <option value="passive">passive（静默进通知中心）</option>
        </select>
        <span class="hint">管到达时响不响。<b>active</b> 跟随系统，静音就是静音；<b>time-sensitive</b> 能穿透勿扰照样响，门磁/漏水/断电用这个；<b>passive</b> 不响不亮屏，只躺在通知中心，适合刷日志。</span>
      </div>
      <div>
        <label>点击链接（可选）</label>
        <input id="url" placeholder="https://...">
        <span class="hint">手指点这条通知时打开的地址，留空就只是收掉通知。要带 <b>http://</b> 或 <b>https://</b>；填内网 IP（如 <b>http://192.168.2.1</b>）只在连着家里 Wi-Fi 时打得开。</span>
      </div>
    </div>
    <div class="row">
      <div>
        <label>有效期（秒）</label>
        <input id="ttl" value="__DEFAULT_TTL__" placeholder="86400">
        <span class="hint">消息在推送通道最多替你存多久。<b>手机在线时毫无作用</b>，秒到；只在关机/断网时决定开机后还能不能补收。86400 = 一天，60 = 一分钟后作废。</span>
      </div>
      <div>
        <label>通知分组</label>
        <input id="group" value="__DEFAULT_GROUP__" placeholder="istoreos">
        <span class="hint">同一组的通知在通知栏<b>折叠成一条</b>（标着“N 条”），不同组各占一行。只发一条时看不出区别。按来源分组好分辨：<b>nas</b> / <b>ups</b> / <b>asterisk</b>。</span>
      </div>
    </div>
    <div class="bar"><button class="primary" id="send">发送</button><span class="msg" id="sendMsg"></span></div>
    <pre id="out">等待发送…</pre>
  </div>
</section>

<!-- ================= 规则引擎 ================= -->
<section class="panel" id="p-rules">
  <h1>规则引擎</h1>
  <p class="sub">一条规则一张卡片，右上角开关决定它生不生效，改完点「保存并生效」，10 秒内起效。右栏每个变量都带中文说明和当前值，写条件时直接对着看。</p>
  <div class="grid2">
    <div class="col a">
      <div class="card">
        <div class="ruleTop">
          <h2 style="margin:0">规则 <span class="msg" id="ruleCount" style="font-weight:400"></span></h2>
          <button class="ghost" id="addRule">+ 新增规则</button>
        </div>
        <div class="rfind">
          <input id="ruleSearch" placeholder="按名字或内容找规则…" autocomplete="off">
          <div class="chips">
            <button class="chip on" data-mode="all">全部</button>
            <button class="chip" data-mode="on">只看启用</button>
            <button class="chip" data-mode="off">只看停用</button>
            <button class="chip" data-mode="err">只看语法错</button>
            <button class="chip" data-mode="today">今天推过</button>
          </div>
        </div>
        <div id="ruleList" class="rules"><span class="msg">加载中…</span></div>
        <div class="msg" id="ruleEmpty" style="display:none;padding:12px 0">没有匹配的规则，换个关键词或点「全部」</div>
        <div class="bar">
          <button class="primary" id="save">保存并生效</button>
          <button class="ghost" id="eval">全部求值</button>
          <button class="ghost" id="reload">重新载入</button>
          <span class="msg" id="ruleMsg"></span>
        </div>
      </div>
    </div>
    <div class="col b">
      <div class="card">
        <h2>实时采集值 <span class="msg" id="at" style="font-weight:400"></span></h2>
        <div class="vars" id="vars"><span class="msg">加载中…</span></div>
        <div class="warn" id="warns"></div>
        <p class="hint" style="margin-top:10px">上面这些就是规则里能直接写的变量名，灰色小字是变量名，卡片里是此刻的真值。</p>
      </div>
      <div class="card">
        <h2>事件字段</h2>
        <div class="vars" id="evt"><span class="msg">加载中…</span></div>
        <p class="hint">只能在 <b>on</b> 规则里用，网络事件和容器事件的字段不一样。</p>
      </div>
    </div>
  </div>
</section>

<!-- ================= 设备与容器 ================= -->
<section class="panel" id="p-devices">
  <h1>设备与容器</h1>
  <p class="sub">ARP 表 + dnsmasq 租约合成在线设备清单，容器状态读 docker.sock。规则里的 <code>net_count</code>、<code>docker_down</code> 就是这两块的统计。</p>
  <div class="card">
    <h2>采集值 <span class="msg" id="at2" style="font-weight:400"></span></h2>
    <div class="kv" id="nums2"><span class="msg">加载中…</span></div>
    <div class="warn" id="warns2"></div>
  </div>
  <div class="card">
    <h2>在线设备 <span class="msg" id="netn" style="font-weight:400"></span></h2>
    <table>
      <tr><th>主机名</th><th>IP</th><th>MAC</th><th>网卡</th></tr>
      <tbody id="hosts"><tr><td colspan="4" class="msg">加载中…</td></tr></tbody>
    </table>
  </div>
  <div class="card">
    <h2>容器 <span class="msg" id="cntn" style="font-weight:400"></span></h2>
    <table>
      <tr><th>名称</th><th>状态</th></tr>
      <tbody id="conts"><tr><td colspan="2" class="msg">加载中…</td></tr></tbody>
    </table>
  </div>
</section>

<!-- ================= 推送日志 ================= -->
<section class="panel" id="p-log">
  <h1>推送日志</h1>
  <p class="sub">本地记下每一次推送：什么时间、谁触发的、标题正文、最终成没成。规则删了改了名，这里的历史照样留着——按规则名找"这条到底推过没有"就靠它。</p>
  <div class="card">
    <div class="row" style="align-items:flex-end">
      <div>
        <label>显示条数</label>
        <select id="logLimit">
          <option value="100">最近 100 条</option>
          <option value="300" selected>最近 300 条</option>
          <option value="1000">最近 1000 条</option>
        </select>
      </div>
      <div style="display:flex;gap:8px">
        <button class="ghost" id="logRefresh">刷新</button>
        <button class="ghost" id="logClear">清空日志</button>
      </div>
      <span class="msg" id="logMsg"></span>
    </div>
    <p class="hint" style="margin:8px 0 0">日志落在 <code>push.log</code>，和规则文件同目录（路由上是 <code>/etc/meowpush/configs/</code>）。最大 512KB，写满自动只留最近 900 条，不会吃满闪存。切到本页会每 3 秒自动刷新。</p>
  </div>
  <div class="card" style="padding:0">
    <table id="logTbl">
      <thead><tr><th style="width:170px">时间</th><th style="width:110px">来源</th><th>消息</th><th style="width:90px">结果</th></tr></thead>
      <tbody id="logRows"><tr><td colspan="4" class="msg">加载中…</td></tr></tbody>
    </table>
  </div>
</section>

<!-- ================= 语法速查 ================= -->
<section class="panel" id="p-syntax">
  <h1>语法速查</h1>
  <p class="sub">规则是 C 风格的块，一条规则一个块，块里可以写多条 <code>notify</code>。</p>

  <div class="card syntax">
    <h2>四种触发</h2>
    <table>
      <tr><th>写法</th><th>含义</th></tr>
      <tr><td>if (条件)</td><td>条件成立就触发。加 <code>hold 3</code> 表示连续 3 个采集周期都成立才推，避免温度在阈值上抖一下就报警。</td></tr>
      <tr><td>every 30m</td><td>固定周期触发，与条件无关。周期后缀 <code>s/m/h/d</code>，裸数字按秒。计时从「上一次推送」算，不按整点。</td></tr>
      <tr><td>at 08:00</td><td>每天早上 8 点整触发一次。想限定星期就加在后面：<code>at 08:00 weekday</code>（周一到周五）、<code>at 09:00 weekend</code>（周六日）、<code>at 20:00 mon,thu</code>（周一和周四），也认中文 <code>at 08:00 周一,周四</code>。同一天同一个钟点只推一次，容器重启也不会重推。</td></tr>
      <tr><td>on net.join</td><td>事件触发，出现即推。<code>net.join</code> 新设备接入、<code>net.leave</code> 设备离线、<code>docker.stop</code> 容器停、<code>docker.start</code> 容器起。</td></tr>
      <tr><td>on host.down / host.up</td><td>探活设备的连通状态变了（LuCI 里配「TCP 探活清单」）。字段 <code>{host}</code> 是名字、<code>{target}</code> 是 IP:端口。</td></tr>
      <tr><td>on http.down / http.up</td><td>HTTP 探活从「2xx/3xx」掉出去或恢复（配「HTTP 探活清单」）。字段 <code>{host}</code> 名字、<code>{url}</code> 地址、<code>{code}</code> 状态码。</td></tr>
      <tr><td>on wan.change</td><td>外网 IP 变了（配了「外网 IP 查询地址」）。字段 <code>{ip}</code> 新 IP、<code>{old}</code> 旧 IP。</td></tr>
    </table>
    <p class="sub" style="margin:10px 0 0">条件类规则后面可以加 <code>cooldown 10m</code>，触发后这段时间内不再重复推；不加就是条件一真就推一次，直到条件恢复才允许再推。想临时关掉某条，在它上一行写 <code># 停用</code>（或 <code># off</code>）——网页上那个开关改的就是这一行，两边是同一份真相。</p>
  </div>

  <div class="card syntax">
    <h2>条件可以组合、可以算数</h2>
    <table>
      <tr><th>写法</th><th>含义</th></tr>
      <tr><td><code>&amp;&amp;</code> 和 <code>||</code></td><td>与 / 或，可以用括号分组。<code>if (cpu_temp &gt; 75 &amp;&amp; cpu_load &gt; 4)</code> 只有两者同时成立才推，减少误报。</td></tr>
      <tr><td><code>+ - * / %</code></td><td>四则运算，右侧可以写表达式。<code>if (mem_free &lt; mem_total * 0.15)</code>、<code>if (disk_free / 1024 &lt; 5)</code>（剩下不到 5GB）。</td></tr>
      <tr><td><code>!</code> <code>-</code></td><td>取反、取负。<code>if (!docker_ok)</code> 表示 docker 不可用。</td></tr>
    </table>
  </div>

  <div class="card syntax">
    <h2>静默时段 quiet</h2>
    <table>
      <tr><th>写法</th><th>含义</th></tr>
      <tr><td><code>if (...) quiet 23:00-07:00 { }</code></td><td>这段钟点里命中也只发 <b>passive</b>：通知中心里有，但不响不亮屏。可以跨午夜。<code>every</code> / <code>on</code> 规则同样能加。</td></tr>
      <tr><td>底部「静音 1 小时」</td><td>全局维护模式：所有规则在这段时间里降成 passive，改网络、重启 NAS 时用，不用一条条关开关。</td></tr>
      <tr><td>卡片上的「试发」</td><td>不条件、不吃冷却，直接把这一条的 notify 真发一次，用来确认手机确实能收到。</td></tr>
    </table>
  </div>

  <div class="card syntax">
    <h2>可用变量</h2>
    <table>
      <tr><th>变量</th><th>含义</th></tr>
      <tr><td>cpu_temp / gpu_temp</td><td>CPU / GPU 温度，单位 ℃</td></tr>
      <tr><td>cpu_load</td><td>1 分钟平均负载</td></tr>
      <tr><td>cpu_threads</td><td>当前进程/线程数</td></tr>
      <tr><td>mem_total / mem_free / mem_used_pct</td><td>内存总量（MB）、可用（MB）、已用百分比</td></tr>
      <tr><td>disk_total / disk_free / disk_used_pct</td><td>根分区容量（MB）、可用（MB）、已用百分比</td></tr>
      <tr><td>uptime_min</td><td>已运行分钟数</td></tr>
      <tr><td>net_count</td><td>在线设备数</td></tr>
      <tr><td>docker_total / docker_running / docker_down / docker_ok</td><td>容器总数 / 在跑 / 没在跑 / docker 是否可用（1 或 0）</td></tr>
      <tr><td>hour / minute / dow</td><td>时、分、星期（0 = 周日），用 <code>if</code> 写时间窗时用</td></tr>
      <tr><td>min_of_day</td><td>一天里的第几分钟（0–1439），<code>if (min_of_day &gt;= 480 &amp;&amp; min_of_day &lt; 1320)</code> 就是 8:00–22:00</td></tr>
      <tr><td>day / month</td><td>今天是几号、几月</td></tr>
      <tr><td>{date} {time} {weekday}</td><td>今天日期（2026-12-03）、现在时间（08:00）、星期几（周四），可写进消息正文</td></tr>
      <tr><td>{mac} {ip} {host} {iface}</td><td>仅事件规则可用：新设备/掉线设备的 MAC、IP、主机名、网卡</td></tr>
      <tr><td>{cname} {cstate}</td><td>仅事件规则可用：容器名、容器状态</td></tr>
    </table>
  </div>

  <div class="card syntax">
    <h2>notify 与可选参数</h2>
    <p class="sub" style="margin:0 0 10px"><code>notify("标题", "正文")</code>；正文里 <code>{变量}</code> 换成当前值，<code>{{</code> <code>}}</code> 是字面量花括号，<code>\n</code> 换行。</p>
    <table>
      <tr><th>后缀</th><th>含义</th></tr>
      <tr><td>level="time-sensitive"</td><td>穿透勿扰，告警用；<code>passive</code> 静默，<code>active</code> 跟随系统</td></tr>
      <tr><td>group="ups"</td><td>通知分组，同组在通知栏折叠</td></tr>
      <tr><td>url="http://192.168.2.1"</td><td>点通知时打开的地址</td></tr>
      <tr><td>collapse="1"</td><td>同 collapse 值的通知互相覆盖，只留最新一条</td></tr>
    </table>
  </div>

  <div class="card syntax">
    <h2>常用示例</h2>
<pre style="margin:0">if (cpu_temp &gt; 75) hold 3 cooldown 10m {
    notify("CPU 过热", "当前 {cpu_temp}℃ / 负载 {cpu_load}") level="time-sensitive" group="ups";
}

if (docker_down &gt; 0) cooldown 5m {
    notify("容器掉线", "{docker_down} 个容器没在跑") group="docker";
}

if (disk_used_pct &gt; 85) cooldown 1d {
    notify("磁盘快满", "已用 {disk_used_pct}%，剩 {disk_free}MB") group="nas";
}

on net.join cooldown 5m {
    notify("新设备接入", "{host} 上线：{ip}") group="net";
}

every 30m {
    notify("路由状态", "在线 {net_count} 台 · {cpu_temp}℃") level="passive" group="status";
}

at 08:00 {
    notify("早报", "今天是 {date} {weekday}，在线 {net_count} 台") group="status";
}

at 20:00 weekday {
    notify("下班提醒", "备份没跑就别关 NAS") group="status";
}</pre>
  </div>

  <div class="card syntax">
    <h2>脚本调用</h2>
<pre style="margin:0">curl -s -X POST http://127.0.0.1:8091/api/push \
  -H "X-Api-Key: 你的调用口令" -H "Content-Type: application/json" \
  -d '{"title":"备份完成","body":"immich 同步 128 张","level":"time-sensitive"}'

meowpush-push "硬盘告警" "usb6-1 温度 52℃"
meowpush-push --test</pre>
  </div>
</section>
</main>

<script>
var TOKEN='__PAGE_TOKEN__';
var DEFAULTS={level:'__DEFAULT_LEVEL__'};

/* ---------- 令牌过期自动换新：重新抓一次本页里的 TOKEN ---------- */
async function refreshToken(){
  try{
    var html=await (await fetch('/',{cache:'no-store'})).text();
    var m=html.match(/var TOKEN='([^']+)'/);
    if(m){ TOKEN=m[1]; return true; }
  }catch(e){}
  return false;
}

async function req(url,opt){
  opt=opt||{};
  opt.headers=Object.assign({'X-Page-Token':TOKEN},opt.headers||{});
  var r=await fetch(url,opt);
  if(r.status===401 && await refreshToken()){
    opt.headers['X-Page-Token']=TOKEN;
    r=await fetch(url,opt);
  }
  var text=await r.text(), data;
  try{ data=text?JSON.parse(text):{ok:false,errorMessage:'服务返回空内容（HTTP '+r.status+'）'}; }
  catch(e){ data={ok:false,errorMessage:'返回的不是 JSON（HTTP '+r.status+'）：'+text.slice(0,200)}; }
  return {status:r.status,data:data,text:text,headers:r.headers};
}

function esc(s){ return String(s==null?'':s).replace(/[&<>"]/g,function(c){return {'&':'&amp;','<':'&lt;','>':'&gt;','"':'&quot;'}[c];}); }
function $(id){ return document.getElementById(id); }

/* ---------- 目录栏切换 ---------- */
var tabs=document.querySelectorAll('.item');
var current='send';

function activate(tab){
  tabs.forEach(function(x){ x.classList.toggle('active', x.getAttribute('data-tab')===tab); });
  document.querySelectorAll('.panel').forEach(function(p){ p.classList.remove('active'); });
  var panel=$('p-'+tab);
  if(!panel) return;
  panel.classList.add('active');
  current=tab;
  if(tab==='rules') loadRulesOnce();
  if(tab==='log') loadLog();
  if(tab==='devices') loadMetrics();
  if(location.hash!=='#'+tab) history.replaceState(null,'','#'+tab);
}

tabs.forEach(function(el){
  el.addEventListener('click',function(){ activate(el.getAttribute('data-tab')); });
});

/* ---------- 健康检查 ---------- */
async function loadHealth(){
  try{
    var r=await fetch('/health',{cache:'no-store'});
    var d=await r.json();
    var n=typeof d.keyCount==='number'?d.keyCount:(Array.isArray(d.keys)?d.keys.length:0);
    var el=$('health');
    if(n>0){ el.textContent='● 服务在线 · '+n+' 个密钥'; el.style.color='#128a12'; }
    else { el.textContent='● 服务在线 · 未配密钥'; el.style.color='#c60'; }
  }catch(e){ $('health').textContent='● 服务离线'; $('health').style.color='#c22'; }
}
loadHealth(); setInterval(loadHealth,20000);

/* ================= 发送测试 ================= */
(function(){
  var sel=$('level'), want=DEFAULTS.level;
  for(var i=0;i<sel.options.length;i++){ if(sel.options[i].value===want){ sel.value=want; break; } }
})();

$('send').addEventListener('click',async function(){
  var btn=this, out=$('out'), msg=$('sendMsg');
  btn.disabled=true; out.textContent='发送中…'; msg.textContent='';
  var payload={title:$('title').value, body:$('body').value, level:$('level').value,
               source:'网页', sourceName:'发送测试'};
  var url=$('url').value.trim(); if(url) payload.url=url;
  var ttl=parseInt($('ttl').value,10); if(!isNaN(ttl)) payload.ttl=ttl;
  var group=$('group').value.trim(); if(group) payload.group=group;
  try{
    var r=await req('/api/push',{method:'POST',headers:{'Content-Type':'application/json'},body:JSON.stringify(payload)});
    out.textContent=JSON.stringify(r.data,null,2);
    if(r.data.ok){ msg.textContent='已提交给 MeowPush（accepted='+r.data.accepted+'）'; msg.className='msg ok'; }
    else{ msg.textContent='没发出去：'+(r.data.errorMessage||r.status); msg.className='msg bad'; }
  }catch(e){ out.textContent='请求失败：'+e; }
  btn.disabled=false;
});

/* ================= 全局静音（维护模式） ================= */
var muted=false;
async function loadMute(){
  try{
    var r=await req('/api/mute');
    if(r.status!==200) return;
    muted=!!r.data.muted;
    var b=$('muteBtn');
    if(muted){
      b.classList.add('on');
      b.textContent='静音中 · 剩 '+r.data.minutesLeft+' 分（点取消）';
    }else{
      b.classList.remove('on');
      b.textContent='静音 1 小时';
    }
  }catch(e){}
}

$('muteBtn').addEventListener('click',async function(){
  var b=this; b.disabled=true;
  try{
    if(muted){
      await req('/api/mute',{method:'DELETE'});
    }else{
      await req('/api/mute',{method:'POST',headers:{'Content-Type':'application/json'},
        body:JSON.stringify({minutes:60,note:'网页手动静音'})});
    }
    await loadMute();
    if(current==='rules') runEval(true);
  }catch(e){}
  b.disabled=false;
});

loadMute();
setInterval(loadMute,30000);

/* ================= 推送日志 ================= */
function logSay(t,cls){ var m=$('logMsg'); m.textContent=t||''; m.className='msg '+(cls||''); }

async function loadLog(auto){
  try{
    var n=$('logLimit').value||300;
    var r=await req('/api/log?limit='+n);
    if(r.status!==200){ logSay('载入失败：'+(r.data.errorMessage||r.status),'bad'); return; }
    var list=(r.data.entries||[]).slice().reverse();   // 新的在上
    var rows='';
    if(!list.length){
      rows='<tr><td colspan="4" class="msg">还没有记录——跑一条规则，或者在上面的页面发一次测试推送，这里就会出现</td></tr>';
    }
    for(var i=0;i<list.length;i++){
      var e=list[i], bad=e.status!=='ok';
      var res = e.status==='ok'
        ? '<span class="lgpill ok">已送达'+e.accepted+'</span>'
        : e.status==='partial'
          ? '<span class="lgpill warn">部分 '+e.accepted+'/'+(e.accepted+e.failed)+'</span>'
          : '<span class="lgpill bad">失败</span>';
      var name=(e.name?esc(e.name)+'　':'');
      rows+='<tr>'
        + '<td class="muted">'+esc(e.at)+'</td>'
        + '<td><span class="lgpill src">'+esc(e.source||'-')+'</span></td>'
        + '<td>'
          + '<div class="lgtitle">'+name+(esc(e.title)||'<span class="muted">（无标题）</span>')+'</div>'
          + (e.body?'<div class="lgbody">'+esc(e.body)+'</div>':'')
          + (bad&&e.error?'<div class="lgerr">'+esc(e.error)+'</div>':'')
        + '</td>'
        + '<td>'+res+'</td>'
        + '</tr>';
    }
    $('logRows').innerHTML=rows;
    logSay('共 '+(r.data.count||0)+' 条'+(auto?'（自动刷新）':''),'');
  }catch(e){ logSay('载入失败：'+e,'bad'); }
}

$('logRefresh').addEventListener('click',function(){ loadLog(false); });
$('logLimit').addEventListener('change',function(){ loadLog(false); });
$('logClear').addEventListener('click',async function(){
  if(!confirm('清空后历史就找不回来了，确定要清空推送日志吗？')) return;
  try{
    var r=await req('/api/log',{method:'DELETE'});
    if(r.status===200){ logSay('已清空','ok'); loadLog(false); }
    else logSay('清空失败：'+(r.data.errorMessage||r.status),'bad');
  }catch(e){ logSay('清空失败：'+e,'bad'); }
});

/* ================= 规则引擎 ================= */
var rulesLoaded=false;
var ruleBlocks=[];          // [{text, disabled, kind, title, verdict}]
var rulesHash='';           // 打开页面时服务端给的规则文件指纹，保存时带回去防覆盖

function ruleSay(t,cls){ var m=$('ruleMsg'); m.textContent=t; m.className='msg '+(cls||''); }

// 按顶层的空行切块（字符串里、花括号里的空行不算），保持文件本身还是普通文本
function splitBlocks(text){
  var lines=text.replace(/\r\n/g,'\n').split('\n');
  var blocks=[], cur=[], depth=0, start=1;

  function flush(){
    if(cur.length){
      var b=parseBlock(cur.join('\n'));
      if(b){ b.line=start; blocks.push(b); }       // line = 块首行，服务端的 blockLine 也是这个
      cur=[];
    }
  }

  for(var i=0;i<lines.length;i++){
    var line=lines[i];
    if(line.trim()==='' && depth===0){ flush(); continue; }
    if(!cur.length) start=i+1;
    cur.push(line);
    // 统计花括号层级：字符串里的、行尾注释里的括号都不算
    var inStr=false, prev='';
    for(var k=0;k<line.length;k++){
      var ch=line[k];
      if(inStr){
        if(ch==='\\'){ k++; continue; }
        if(ch==='"') inStr=false;
        continue;
      }
      if(ch==='"'){ inStr=true; prev=ch; continue; }
      if(ch==='#' && prev!=='"' && !inStr) break;      // 注释到行尾
      if(ch==='{') depth++;
      else if(ch==='}') depth=Math.max(0,depth-1);
      prev=ch;
    }
  }
  flush();
  return blocks;
}

// 规则块的起头关键词：if / every / at / on，四处用到，统一放一个常量里，免得又漏掉新类型
var RULE_HEAD='if|every|at|on';

function parseBlock(raw){
  var lines=raw.split('\n'), disabled=false, name='', out=[];
  lines.forEach(function(l){
    // 名字标记行：「# 名称: CPU 过热」，只作显示用，引擎不读
    var m=l.match(/^\s*#\s*(?:名称|name)\s*[:：]\s*(.*)$/i);
    if(m){ name=m[1].trim(); return; }
    // 开关标记行不进编辑框：「# 停用」「# off」「# disabled」
    if(/^\s*#\s*(?:off|disabled)\b|^\s*#\s*停用/i.test(l)){ disabled=true; return; }
    out.push(l);
  });
  var text=out.join('\n').replace(/^\s*\n/,'').replace(/\s+$/,'');
  if(!text) return null;

  var head=text.match(new RegExp('(?:^|\\n)\\s*('+RULE_HEAD+')\\b'));
  if(!head) return null;                        // 纯注释块（比如旧模板的说明头）直接丢掉

  var t=(text.match(/notify\(\s*"((?:[^"\\]|\\.)*)"/)||[])[1]||'';
  return { text:text, disabled:disabled, name:name, title:t.replace(/\\(.)/g,'$1'), kind:head[1], verdict:null };
}

function blockName(b){ return b.name || b.title || ''; }

// 增删一条会让序号整体位移，旧的求值结果就指向错了，统一清掉
function clearVerdicts(){
  for(var i=0;i<ruleBlocks.length;i++) ruleBlocks[i].verdict=null;
}

async function loadRules(){
  try{
    var r=await req('/api/rules');
    if(r.status!==200){ ruleSay('载入失败：'+(r.data.errorMessage||r.status),'bad'); return; }
    ruleBlocks=splitBlocks(r.text);
    rulesHash=r.headers.get('X-Rules-Hash')||'';   // 记住打开这一刻的文件指纹，保存时用来防覆盖
    rulesLoaded=true;
    renderRules();
    ruleSay('已载入 '+ruleBlocks.length+' 条规则','');
    runEval(true);                 // 载入完立刻编译一遍，语法错直接标红，不用等点「重新求值」
  }catch(e){ ruleSay('载入失败：'+e,'bad'); }
}
function loadRulesOnce(){ if(!rulesLoaded) loadRules(); }

function renderRules(){
  var box=$('ruleList');
  if(!ruleBlocks.length){
    box.innerHTML='<span class="msg">还没有规则，点右上角「+ 新增规则」</span>';
  }else{
    box.innerHTML=ruleBlocks.map(function(b,i){
      var on=!b.disabled;
      return '<div class="rule'+(on?'':' off')+'" data-i="'+i+'">'
        +'<div class="rhead">'
        +  '<span class="ridx">#'+(i+1)+'</span>'
        +  '<span class="rkind">'+(b.kind||'?')+'</span>'
        +  '<input class="rname" placeholder="给这条规则起个名字" title="点这里可以直接改名">'
        +  '<label class="sw'+(on?' on':'')+'"><input type="checkbox" '+(on?'checked':'')+'> '+(on?'启用':'已停用')+'</label>'
        +  '<button class="reval" type="button" title="只按当前采集值评估这一条">求值</button>'
        +  '<button class="rtest" type="button" title="不看条件不看冷却，直接把这条的正文真发到手机，用来确认能收到">试发</button>'
        +  '<button class="rdel" type="button">删除</button>'
        +'</div>'
        +'<textarea class="rtext" spellcheck="false"></textarea>'
        +'<div class="rverdict"></div>'
        +'</div>';
    }).join('');
  }

  // 值用 JS 填，避免引号转义问题
  var cards=box.querySelectorAll('.rule');
  for(var i=0;i<cards.length;i++){
    (function(card,idx){
      var ta=card.querySelector('.rtext');
      var nameEl=card.querySelector('.rname');
      nameEl.value=blockName(ruleBlocks[idx]);

      nameEl.addEventListener('input',function(){
        ruleBlocks[idx].name=nameEl.value.trim();
        card.querySelector('.rverdict').innerHTML='<span class="msg">名字改过了，保存后写进文件</span>';
      });

      ta.value=ruleBlocks[idx].text;
      autoSize(ta);
      ta.addEventListener('input',function(){
        ruleBlocks[idx].text=ta.value;
        autoSize(ta);
        var head=ta.value.match(new RegExp('(?:^|\\n)\\s*('+RULE_HEAD+')\\b'));
        ruleBlocks[idx].kind=head?head[1]:'';
        card.querySelector('.rkind').textContent=ruleBlocks[idx].kind||'?';
        var t=(ta.value.match(/notify\(\s*"((?:[^"\\]|\\.)*)"/)||[])[1]||'';
        ruleBlocks[idx].title=t.replace(/\\(.)/g,'$1');
        if(!ruleBlocks[idx].name) nameEl.value=blockName(ruleBlocks[idx]);
        card.querySelector('.rverdict').innerHTML='<span class="msg">改过了，保存后再生效</span>';
        ruleBlocks[idx].verdict=null;
      });

      card.querySelector('.sw input').addEventListener('change',function(){
        ruleBlocks[idx].disabled=!this.checked;
        card.classList.toggle('off',this.checked===false);
        var sw=card.querySelector('.sw');
        sw.classList.toggle('on',this.checked);
        sw.lastChild.textContent=' '+(this.checked?'启用':'已停用');
        card.querySelector('.rverdict').innerHTML='<span class="msg">开关改过了，保存后生效</span>';
      });

      card.querySelector('.rdel').addEventListener('click',function(){
        if(!confirm('删掉第 '+(idx+1)+' 条规则？点「保存并生效」后才真正写进文件')) return;
        ruleBlocks.splice(idx,1);
        clearVerdicts();
        renderRules();
        ruleSay('已删除，记得点「保存并生效」','bad');
      });

      // 每张卡片自己的「求值」：只把这一条发给服务端评估，不用滚到底部，也不重算别的规则
      card.querySelector('.reval').addEventListener('click',async function(){
        var b=this; b.disabled=true;
        var box=card.querySelector('.rverdict');
        box.innerHTML='<span class="msg">求值中…</span>';
        try{
          var r=await req('/api/rules/eval',{method:'POST',body:ta.value});
          var v=(r.data.rules||[])[0];
          if(!v){
            box.innerHTML='<span class="msg bad">这块里没有规则，可能整块都是注释或空行</span>';
          }else{
            ruleBlocks[idx].verdict=v;
            paintVerdict(card,v);
            var t=new Date().toLocaleTimeString('zh-CN',{hour12:false});
            box.innerHTML+='<span style="color:#9aa0a6;margin-left:6px">· '+esc(t)+' 求值</span>';
          }
        }catch(e){ box.innerHTML='<span class="msg bad">求值失败：'+esc(e)+'</span>'; }
        b.disabled=false;
      });

      // 「试发」：真的发一次，不看条件也不吃冷却，用来确认手机端确实收得到
      card.querySelector('.rtest').addEventListener('click',async function(){
        var b=this;
        if(!confirm('现在就把这条规则里的 notify 真发到手机？\n（不看条件、不吃冷却，手机上会立刻响一次）')) return;
        b.disabled=true;
        var out=card.querySelector('.rverdict');
        out.innerHTML='<span class="msg">发送中…</span>';
        try{
          var r=await req('/api/rules/test',{method:'POST',body:ta.value});
          if(r.status===200&&r.data.ok){
            out.innerHTML='<span class="tag yes">已发送</span>'
              +esc((r.data.sent||[]).join('；'))
              +'<span style="color:#9aa0a6;margin-left:6px">· 手机上看一眼，日志里也有这一条</span>';
          }else{
            out.innerHTML='<span class="tag down">没发出去</span>'+esc(r.data.errorMessage||('HTTP '+r.status));
          }
        }catch(e){ out.innerHTML='<span class="tag down">没发出去</span>'+esc(e); }
        b.disabled=false;
      });

      paintVerdict(card,ruleBlocks[idx].verdict);
    })(cards[i],i);
  }

  var on=ruleBlocks.filter(function(b){ return !b.disabled; }).length;
  $('ruleCount').textContent=ruleBlocks.length ? (ruleBlocks.length+' 条 · '+on+' 条启用') : '';
  applyRuleFilter();
}

/* ---------- 搜索与筛选 ---------- */
var rFilter={mode:'all',q:''};
var todayNames={};          // 今天推送过的规则名（从日志里来）
var todayLoaded=false;

function applyRuleFilter(){
  var cards=$('ruleList').querySelectorAll('.rule');
  var shown=0;
  for(var i=0;i<cards.length;i++){
    var b=ruleBlocks[i];
    if(!b) continue;
    var hit=true;
    if(rFilter.q){
      var hay=((blockName(b)||'')+'\n'+(b.text||'')).toLowerCase();
      if(hay.indexOf(rFilter.q)<0) hit=false;
    }
    if(hit){
      if(rFilter.mode==='on' && b.disabled) hit=false;
      else if(rFilter.mode==='off' && !b.disabled) hit=false;
      else if(rFilter.mode==='err' && !(b.verdict&&b.verdict.error)) hit=false;
      else if(rFilter.mode==='today' && !(todayNames[blockName(b)]||todayNames[b.title])) hit=false;
    }
    cards[i].style.display=hit?'':'none';
    if(hit) shown++;
  }
  $('ruleEmpty').style.display=(cards.length&&!shown)?'':'none';
}

async function loadTodayNames(force){
  if(todayLoaded&&!force) return;
  try{
    var r=await req('/api/log?limit=1000');
    var d=new Date();
    var prefix=d.getFullYear()+'-'+('0'+(d.getMonth()+1)).slice(-2)+'-'+('0'+d.getDate()).slice(-2);
    todayNames={};
    (r.data.entries||[]).forEach(function(e){
      if((e.at||'').indexOf(prefix)===0 && e.source==='规则'){ todayNames[e.name]=1; }
    });
    todayLoaded=true;
  }catch(e){}
}

$('ruleSearch').addEventListener('input',function(){
  rFilter.q=this.value.trim().toLowerCase();
  applyRuleFilter();
});

Array.prototype.forEach.call(document.querySelectorAll('.chip'),function(chip){
  chip.addEventListener('click',function(){
    rFilter.mode=this.getAttribute('data-mode');
    Array.prototype.forEach.call(document.querySelectorAll('.chip'),function(c){ c.classList.toggle('on',c===chip); });
    if(rFilter.mode==='today') loadTodayNames(true).then(applyRuleFilter);
    else applyRuleFilter();
  });
});

function autoSize(ta){
  ta.style.height='auto';
  ta.style.height=Math.max(52,ta.scrollHeight+2)+'px';
}

function paintVerdict(card,v){
  var box=card.querySelector('.rverdict');
  card.classList.toggle('broken', !!(v&&v.error));
  if(!v){ box.innerHTML=''; return; }
  if(v.error){
    box.innerHTML='<span class="tag no">语法错</span>'+esc(v.reason||'这条写错了');
    return;
  }
  if(v.disabled){
    box.innerHTML='<span class="tag no">已停用</span>'+esc(v.reason||'这条不会被判断');
    return;
  }
  box.innerHTML='<span class="tag '+(v.wouldPush?'yes':'no')+'">'+(v.wouldPush?'会推':'不推')+'</span>'
    +esc(v.reason||'')+(v.preview?'<br><span style="color:#9aa0a6">'+esc(v.preview)+'</span>':'');
}

// 保存：名字写「# 名称: xxx」，关掉的写「# 停用」，都放在规则语句上一行；文件依旧是纯文本
function collectText(){
  return ruleBlocks.map(function(b){
    var lines=b.text.split('\n');
    var marks=[];
    var nm=(b.name||'').trim();
    if(nm && nm!==b.title) marks.push('# 名称: '+nm);
    if(b.disabled) marks.push('# 停用');

    if(marks.length){
      var idx=-1;
      for(var i=0;i<lines.length;i++){ if(new RegExp('^\\s*('+RULE_HEAD+')\\b').test(lines[i])){ idx=i; break; } }
      if(idx<0) idx=0;
      lines.splice.apply(lines,[idx,0].concat(marks));
    }
    return lines.join('\n').replace(/\s+$/,'');
  }).join('\n\n')+'\n';
}

$('save').addEventListener('click',async function(){
  var btn=this; btn.disabled=true; ruleSay('保存中…','');
  try{
    var body=collectText();
    var r=await req('/api/rules',{method:'PUT',body:body,headers:{'X-Base-Hash':rulesHash}});
    if(r.status===409&&r.data.conflict){
      // 同一份文件被别人改过：默认不覆盖，问一句再走
      var go=confirm((r.data.errorMessage||'规则文件已被别处改过')+'\n\n要保存的话点「确定」用现在这版覆盖；想先看别处改了什么，点「取消」再去点「重新载入」。');
      if(go){
        r=await req('/api/rules',{method:'PUT',body:body,headers:{'X-Base-Hash':rulesHash,'X-Force':'1'}});
      }else{
        ruleSay('没有保存，先点「重新载入」看看最新内容','');
        btn.disabled=false; return;
      }
    }
    if(r.status===200&&r.data.ok){
      ruleSay('已保存，'+r.data.count+' 条规则，10 秒内生效','ok');
      await loadRules();
      runEval(true);
    }else if(r.data.line){
      ruleSay('没保存：第 '+r.data.line+' 行 '+r.data.errorMessage+'——改好这一行再存，其它规则仍在跑', 'bad');
      markBroken(r.data.line, r.data.errorMessage);
    }else{
      ruleSay('保存失败：'+(r.data.errorMessage||r.status),'bad');
    }
  }catch(e){ ruleSay('保存失败：'+e,'bad'); }
  btn.disabled=false;
});

// 把出错行标到对应卡片上，省得在一堆卡片里找第几行
function markBroken(line,msg){
  var cards=$('ruleList').querySelectorAll('.rule');
  for(var i=0;i<ruleBlocks.length;i++){
    var s=ruleBlocks[i].line||0;
    var e=(i+1<ruleBlocks.length)? (ruleBlocks[i+1].line||1e9) : 1e9;
    if(line>=s && line<e){
      var card=cards[i];
      if(card){
        card.classList.add('broken');
        card.querySelector('.rverdict').innerHTML='<span class="tag no">语法错</span>第 '+line+' 行：'+esc(msg);
        card.scrollIntoView({block:'center',behavior:'smooth'});
      }
      return;
    }
  }
}

async function runEval(auto){
  var btn=$('eval');
  if(!auto) btn.disabled=true;
  try{
    var r=await req('/api/rules/eval',{method:'POST'});
    if(!r.data.ok){ ruleSay('求值失败：'+(r.data.errorMessage||r.status),'bad'); if(!auto)btn.disabled=false; return; }
    var list=r.data.rules||[];
    // 按块首行对齐，不按顺序：块数可能比规则多（有块语法错），错位就会张冠李戴
    var byLine={};
    list.forEach(function(v){ if(byLine[v.blockLine]===undefined) byLine[v.blockLine]=v; });
    ruleBlocks.forEach(function(b){ b.verdict=byLine[b.line]||null; });
    var cards=$('ruleList').querySelectorAll('.rule');
    for(var j=0;j<cards.length;j++) paintVerdict(cards[j],ruleBlocks[j].verdict);
    var bad=list.filter(function(v){ return v.error; }).length;
    var on=ruleBlocks.filter(function(b){ return !b.disabled && !(b.verdict&&b.verdict.error); }).length;
    var now=new Date().toLocaleTimeString('zh-CN',{hour12:false});
    $('ruleCount').textContent=ruleBlocks.length+' 条 · '+on+' 条启用'+(bad?(' · '+bad+' 条语法错'):'');
    if(bad) ruleSay('有 '+bad+' 条语法错（卡片标红了），只有这几条不生效，其他规则照常 · '+now, 'bad');
    else ruleSay('已按当前采集值求值 · '+now,'');
  }catch(e){ if(!auto) ruleSay('求值失败：'+e,'bad'); }
  if(!auto) btn.disabled=false;
}

$('eval').addEventListener('click',function(){ runEval(false); });

$('reload').addEventListener('click',loadRules);

$('addRule').addEventListener('click',function(){
  ruleBlocks.unshift({
    text:'if (cpu_temp > 80) {\n    notify("新规则", "当前 {cpu_temp}℃");\n}',
    disabled:false, name:'新规则', title:'新规则', kind:'if', verdict:null
  });
  clearVerdicts();
  renderRules();
  // 新卡片放在最上面，立刻滚过去并聚焦，不然会以为按钮没反应
  var first=$('ruleList').querySelector('.rule');
  if(first){
    first.scrollIntoView({block:'center',behavior:'smooth'});
    var nameEl=first.querySelector('.rname');
    if(nameEl){ nameEl.focus(); nameEl.select(); }
  }
  ruleSay('已新增一条（在最上面），改好点「保存并生效」','ok');
});

/* ================= 采集值 / 设备 / 容器 ================= */
function kvHtml(numbers){
  var keys=Object.keys(numbers||{});
  if(!keys.length) return '<span class="msg">没有变量</span>';
  return keys.map(function(k){ return '<div><b>'+esc(k)+'</b><span>'+esc(numbers[k])+'</span></div>'; }).join('');
}

// 带中文说明的采集值卡片：说明来自服务端 VariableCatalog，和变量名一一对应
function varsHtml(vars){
  if(!vars||!vars.length) return '<span class="msg">没有变量</span>';
  return vars.map(function(v){
    var val = (v.text!==null&&v.text!==undefined) ? v.text
            : ((v.value===null||v.value===undefined)?'—':v.value);
    return '<div><b>'+esc(v.label||v.name)+'</b>'
      +'<span>'+esc(val)+'</span>'+((v.unit&&(v.text===null||v.text===undefined))?'<i>'+esc(v.unit)+'</i>':'')
      +'<em>'+esc(v.name)+'</em></div>';
  }).join('');
}

function evtHtml(list){
  if(!list||!list.length) return '<span class="msg">没有</span>';
  return list.map(function(f){
    return '<div><b>'+esc(f.group||'')+'</b><span style="font-family:ui-monospace,Consolas,monospace;font-size:13px">{'+esc(f.name)+'}</span><em>'+esc(f.label)+'</em></div>';
  }).join('');
}

// 探活变量是配置出来的（ping_nas / http_immich），不在固定清单里，这里额外补一排
function probeHtml(d){
  var known={};
  (d.vars||[]).forEach(function(v){ known[v.name]=1; });

  var keys=Object.keys(d.numbers||{}).filter(function(k){
    return (k.indexOf('ping_')===0||k.indexOf('http_')===0) && !known[k];
  });
  if(!keys.length) return '';

  return keys.map(function(k){
    var val=d.numbers[k], ok=true, unit='';
    if(k.indexOf('ping_')===0){ ok=(val===1); unit='1 通 / 0 断'; }
    else if(k.indexOf('_ms')>=0){ unit='毫秒'; }
    else { ok=(val>=200&&val<400); unit='HTTP 状态码'; }

    return '<div><b>'+(ok?'✓ ':'✗ ')+esc(k)+'</b><span>'+esc(val)+'</span><i>'+esc(unit)+'</i><em>'+esc(k)+'</em></div>';
  }).join('');
}

function pullMetrics(){
  return req('/api/metrics').then(function(r){ return r.data; });
}

async function loadMetrics(){
  try{
    var d=await pullMetrics();
    if(!d||!d.numbers) return;
    var at=d.at||'';
    $('at').textContent=at; $('at2').textContent=at;
    $('vars').innerHTML=varsHtml(d.vars)+probeHtml(d);
    $('evt').innerHTML=evtHtml(d.eventFields);
    $('nums2').innerHTML=kvHtml(d.numbers);
    var w=(d.warnings&&d.warnings.length)?d.warnings.join('；'):'';
    $('warns').textContent=w; $('warns2').textContent=w;

    $('netn').textContent=(d.hosts||[]).length+' 台';
    $('hosts').innerHTML=(d.hosts||[]).map(function(h){
      return '<tr><td>'+esc(h.name||'—')+'</td><td>'+esc(h.ip)+'</td><td><code>'+esc(h.mac)+'</code></td><td>'+esc(h.iface)+'</td></tr>';
    }).join('')||'<tr><td colspan="4" class="msg">没读到在线设备</td></tr>';

    var cs=d.containers||[];
    $('cntn').textContent=cs.length+' 个';
    $('conts').innerHTML=cs.map(function(c){
      var up=(c.state||'').toLowerCase()==='running';
      return '<tr><td>'+esc(c.name)+'</td><td><span class="tag '+(up?'yes':'down')+'">'+esc(c.state)+'</span></td></tr>';
    }).join('')||'<tr><td colspan="2" class="msg">没读到容器</td></tr>';
  }catch(e){}
}

setInterval(function(){
  if(current==='devices'||current==='rules') loadMetrics();
  else if(current==='log') loadLog(true);
  else if(!$('nums2').children.length||$('nums2').children.length<2) loadMetrics();
},3000);
loadMetrics();

/* 令牌提前换新，避免页面挂久了 401 */
setInterval(refreshToken,20*60*1000);

/* 支持 /#rules、/#devices 深链接 */
(function(){
  var h=(location.hash||'').replace('#','');
  if(h && $('p-'+h)) activate(h);
})();
</script>
</body>
</html>
""";
}
