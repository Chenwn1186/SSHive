// SSHive Markdown 预览（离线：markdown-it + KaTeX + highlight.js，资产来自 assets/md_viewer）。
(function () {
  'use strict';

  var content = document.getElementById('content');
  var md = window.markdownit({
    html: true,
    linkify: true,
    typographer: false,
    highlight: function (code, lang) {
      try {
        if (lang && window.hljs && window.hljs.getLanguage(lang)) {
          return window.hljs.highlight(code, { language: lang, ignoreIllegals: true }).value;
        }
        if (window.hljs) {
          return window.hljs.highlightAuto(code).value;
        }
      } catch (e) { /* 忽略高亮失败 */ }
      return '';
    }
  });

  function render(text) {
    try {
      content.innerHTML = md.render(text || '');
      if (window.renderMathInElement) {
        window.renderMathInElement(content, {
          delimiters: [
            { left: '$$', right: '$$', display: true },
            { left: '$', right: '$', display: false }
          ],
          throwOnError: false
        });
      }
    } catch (e) {
      content.textContent = 'Markdown 渲染失败：' + e;
    }
  }

  if (window.chrome && window.chrome.webview) {
    window.chrome.webview.addEventListener('message', function (event) {
      var message = event.data;
      if (typeof message === 'string') {
        try { message = JSON.parse(message); } catch (e) { return; }
      }
      if (!message || !message.t) { return; }
      if (message.t === 'md') { render(message.v); }
      else if (message.t === 'theme') { document.body.className = message.v === 'dark' ? 'dark' : ''; }
    });

    // 外部链接交给系统浏览器
    content.addEventListener('click', function (event) {
      var anchor = event.target && event.target.closest ? event.target.closest('a') : null;
      if (anchor && anchor.href) {
        event.preventDefault();
        window.chrome.webview.postMessage({ t: 'open', v: anchor.href });
      }
    });

    window.chrome.webview.postMessage({ t: 'ready' });
  }
})();
