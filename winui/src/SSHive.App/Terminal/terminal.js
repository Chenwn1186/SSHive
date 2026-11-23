// SSHive 终端宿主页（WinUI 版）。
//
// 与 Flutter 版的差异只有"桥"这一层：
//   - Flutter 版：Dart→JS 走 WebView2 原生 web message，JS→Dart 走插件的 callHandler；
//   - 这里：两个方向都走 chrome.webview 的 postMessage（原生侧 = CoreWebView2），
//     于是不再依赖任何"执行脚本"的通道（历史上 Dart→JS 静默失效的根因）。
//
// 协议（与 C# 侧 TerminalMessages.cs 对应）：
//   JS → 原生：{ t: "ready" | "loaded" | "input" | "resize" | "title" | "bell" |
//                    "copy" | "selection" | "openurl" | "error" | "log" | "ack" | "diag",
//               v?, cols?, rows?, chunks?, bytes?, total? }
//   原生 → JS：{ t: "d", v: base64(原始字节) }   远端输出
//              { t: "p", v: base64(文本) }       粘贴（交给 xterm 处理 bracketed paste）
//              { t: "c", v: "focus|fit|clear|reset|scrollBottom|ping|diag" }
//              { t: "s", v: number }             滚轮倍率（scrollSensitivity）
//              { t: "theme", v: {...} }          运行时换肤
(function () {
  'use strict';

  var CFG = window.__SSHIVE_TERM_CONFIG__ || {};
  var term = null, fit = null, container = null;
  var rxBytes = 0, rxChunks = 0;

  function post(msg) {
    try {
      if (window.chrome && window.chrome.webview) {
        window.chrome.webview.postMessage(msg);
      }
    } catch (e) { /* 页面正在销毁时忽略 */ }
  }

  function send(type, extra) {
    var msg = { t: type };
    if (extra) { for (var k in extra) { if (Object.prototype.hasOwnProperty.call(extra, k)) { msg[k] = extra[k]; } } }
    post(msg);
  }

  function errText(e) { return 'err:' + (e && e.message ? e.message : ('' + e)); }

  window.addEventListener('error', function (e) {
    send('error', { v: 'JS 错误: ' + (e && e.message ? e.message : e) });
  });
  window.addEventListener('unhandledrejection', function (e) {
    send('error', { v: 'Promise 拒绝: ' + (e && e.reason ? e.reason : e) });
  });

  function b64ToBytes(b64) {
    var bin = atob(b64), n = bin.length, out = new Uint8Array(n);
    for (var i = 0; i < n; i++) { out[i] = bin.charCodeAt(i); }
    return out;
  }
  function b64ToText(b64) {
    try { return new TextDecoder('utf-8').decode(b64ToBytes(b64)); }
    catch (e) { return atob(b64); }
  }

  // xterm.js 的 UMD 产物把插件挂在 window.FitAddon.FitAddon 这类命名空间上，
  // 少数构建直接挂 window.FitAddon。两种都要兼容，否则 fit 插件取不到、
  // 行列会永远停在 80x24（PTY 尺寸同步随之失效）。
  function ctor(ns, name) {
    if (!window[ns]) { return null; }
    var m = window[ns];
    if (typeof m === 'function') { return m; }
    return (m && name) ? m[name] : null;
  }

  var DEFAULT_DARK = {
    background: '#1e1e1e', foreground: '#cccccc', cursor: '#ffffff', cursorAccent: '#1e1e1e',
    selectionBackground: 'rgba(38,79,120,0.60)',
    black: '#484f58', red: '#ff7b72', green: '#3fb950', yellow: '#d29922',
    blue: '#58a6ff', magenta: '#bc8cff', cyan: '#39c5cf', white: '#b1bac4',
    brightBlack: '#6e7681', brightRed: '#ffa198', brightGreen: '#56d364', brightYellow: '#e3b341',
    brightBlue: '#79c0ff', brightMagenta: '#d2a8ff', brightCyan: '#56d4dd', brightWhite: '#f0f6fc'
  };

  try {
    container = document.getElementById('t');
    term = new Terminal({
      allowProposedApi: true,
      convertEol: false,
      cursorBlink: CFG.cursorBlink !== false,
      cursorStyle: 'block',
      fontFamily: CFG.fontFamily ||
        'Consolas, "Cascadia Mono", "Cascadia Code", "Courier New", "Microsoft YaHei", monospace',
      fontSize: CFG.fontSize || 14,
      lineHeight: CFG.lineHeight || 1.2,
      letterSpacing: 0,
      scrollback: CFG.scrollback || 10000,
      scrollSensitivity: CFG.scrollSensitivity || 1,
      smoothScrollDuration: 0,
      theme: CFG.theme || DEFAULT_DARK,
      rightClickSelectsWord: false,
      logLevel: 'off'
    });

    var Fit = ctor('FitAddon', 'FitAddon');
    if (Fit) { fit = new Fit(); term.loadAddon(fit); }

    var U11 = ctor('Unicode11Addon', 'Unicode11Addon');
    if (U11) {
      try { term.loadAddon(new U11()); term.unicode.activeVersion = '11'; } catch (e) { /* 退化到默认宽度表 */ }
    }

    var Links = ctor('WebLinksAddon', 'WebLinksAddon');
    if (Links) {
      try {
        term.loadAddon(new Links(function (ev, uri) { send('openurl', { v: uri }); }));
      } catch (e) { /* 忽略 */ }
    }

    term.open(container);
    if (fit) { try { fit.fit(); } catch (e) { /* 容器尚未布局 */ } }
  } catch (err) {
    send('error', { v: 'xterm 初始化失败: ' + errText(err) });
  }

  if (term) {
    term.onData(function (data) { send('input', { v: data }); });
    term.onTitleChange(function (title) {
      document.title = title || 'terminal';
      send('title', { v: title || '' });
    });
    term.onBell(function () { send('bell'); });
    term.onResize(function (size) { send('resize', { cols: size.cols, rows: size.rows }); });
    term.onSelectionChange(function () {
      var sel = term.getSelection();
      if (sel) { send('selection', { v: sel }); }
    });

    // Ctrl+Shift+C 复制（Ctrl+C 仍是 SIGINT，交给远端）
    if (term.attachCustomKeyEventHandler) {
      term.attachCustomKeyEventHandler(function (ev) {
        if (ev.type === 'keydown' && ev.ctrlKey && ev.shiftKey && (ev.key === 'C' || ev.key === 'c')) {
          var sel = term.getSelection();
          if (sel) { send('copy', { v: sel }); return false; }
        }
        return true;
      });
    }
    document.addEventListener('copy', function () {
      var sel = term.getSelection();
      if (sel) { send('copy', { v: sel }); }
    });

    var scheduled = false;
    function refit() {
      if (scheduled) { return; }
      scheduled = true;
      requestAnimationFrame(function () {
        scheduled = false;
        if (fit) { try { fit.fit(); } catch (e) { /* 忽略 */ } }
      });
    }
    if (window.ResizeObserver) { new ResizeObserver(refit).observe(container); }
    window.addEventListener('resize', refit);
    setTimeout(refit, 30);
    setTimeout(refit, 250);

    if (document.fonts && document.fonts.ready && document.fonts.ready.then) {
      document.fonts.ready.then(function () { setTimeout(refit, 0); });
    }

    var fitRetry = 0;
    function ensureFit() {
      if (!fit || !term) { return; }
      if (term.cols > 2 && term.rows > 1) { return; }
      if (fitRetry++ > 5) {
        send('diag', { v: 'ensureFit 放弃：cols=' + term.cols + ' rows=' + term.rows });
        return;
      }
      try { fit.fit(); } catch (e) { /* 忽略 */ }
      setTimeout(ensureFit, 100 * fitRetry);
    }
    setTimeout(ensureFit, 60);
  }

  function doWrite(b64) {
    if (!term) { send('error', { v: 'write 到达但 term 为空' }); return; }
    try {
      var bytes = b64ToBytes(b64);
      rxBytes += bytes.length;
      rxChunks++;
      term.write(bytes);
      send('ack', { chunks: rxChunks, bytes: bytes.length, total: rxBytes });
    } catch (e) {
      send('error', { v: 'write 失败: ' + errText(e) });
    }
  }

  function diagJson() {
    var out = {};
    try {
      out.ready = document.readyState;
      out.inner = window.innerWidth + 'x' + window.innerHeight;
      out.container = container ? (container.clientWidth + 'x' + container.clientHeight) : 'no-container';
      out.cols = term ? term.cols : -1;
      out.fit = fit ? 'ok' : 'missing';
      out.active = document.activeElement ? (document.activeElement.tagName + '.' + (document.activeElement.className || '')) : 'none';
      out.rows = term ? term.rows : -1;
      out.dpr = window.devicePixelRatio;
      out.rxChunks = rxChunks;
      out.rxBytes = rxBytes;
      out.core = (typeof Terminal !== 'undefined') ? 'ok' : 'missing';
      out.renderer = (term && term._core && term._core._renderService && term._core._renderService._renderer)
        ? (term._core._renderService._renderer.constructor.name || 'unknown') : 'unknown';
    } catch (e) {
      out.err = '' + e;
    }
    return JSON.stringify(out);
  }

  function doCommand(cmd) {
    if (cmd === 'ping') { send('diag', { v: 'pong ' + diagJson() }); return; }
    if (cmd === 'diag') { send('diag', { v: diagJson() }); return; }
    if (cmd === 'focus') { if (term) { try { term.focus(); } catch (e) { /* 忽略 */ } } return; }
    if (cmd === 'blur') { if (term && term.blur) { try { term.blur(); } catch (e) { /* 忽略 */ } } return; }
    if (!term) { send('error', { v: '命令 ' + cmd + ' 到达但 term 为空' }); return; }
    try {
      if (cmd === 'fit') { if (fit) { fit.fit(); } }
      else if (cmd === 'clear') { term.clear(); }
      else if (cmd === 'reset') { term.reset(); }
      else if (cmd === 'scrollBottom') { term.scrollToBottom(); }
      else { send('error', { v: '未知命令: ' + cmd }); }
    } catch (e) {
      send('error', { v: '命令 ' + cmd + ' 失败: ' + errText(e) });
    }
  }

  function applyTheme(theme) {
    if (!term || !theme) { return; }
    try { term.options.theme = theme; } catch (e) { send('error', { v: '换肤失败: ' + errText(e) }); }
  }

  if (window.chrome && window.chrome.webview && window.chrome.webview.addEventListener) {
    window.chrome.webview.addEventListener('message', function (ev) {
      var m = ev.data;
      if (typeof m === 'string') {
        try { m = JSON.parse(m); } catch (e) { send('error', { v: 'message 解析失败: ' + errText(e) }); return; }
      }
      if (!m || !m.t) { send('error', { v: 'message 缺少类型字段' }); return; }
      if (m.t === 'd') { doWrite(m.v); return; }
      if (m.t === 'p') {
        if (term) { try { term.paste(b64ToText(m.v)); } catch (e) { send('error', { v: 'paste 失败: ' + errText(e) }); } }
        return;
      }
      if (m.t === 'c') { doCommand(m.v); return; }
      if (m.t === 's') {
        if (term) { try { term.options.scrollSensitivity = Number(m.v) || 1; } catch (e) { /* 忽略 */ } }
        return;
      }
      if (m.t === 'theme') { applyTheme(m.v); return; }
      send('error', { v: '未知 envelope 类型: ' + m.t });
    });
  } else {
    send('error', { v: 'chrome.webview 通道缺失（原生侧未注入 web message）' });
  }

  function signalLoaded() { send('loaded'); }
  if (document.readyState === 'complete') {
    setTimeout(signalLoaded, 0);
  } else {
    window.addEventListener('load', function () { setTimeout(signalLoaded, 0); });
  }

  send('ready', { v: diagJson() });
})();
