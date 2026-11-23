// SSHive 代码高亮：highlight.js（190+ 语言），离线资产来自 assets/md_viewer。
(function () {
  'use strict';

  var gutter = document.getElementById('gutter');
  var codeBlock = document.querySelector('#code code');
  var lightSheet = document.getElementById('hl-light');
  var darkSheet = document.getElementById('hl-dark');

  function escapeHtml(text) {
    return text.replace(/&/g, '&amp;').replace(/</g, '&lt;').replace(/>/g, '&gt;');
  }

  function applyTheme(dark) {
    document.body.classList.toggle('dark', dark);
    document.body.classList.toggle('light', !dark);
    if (lightSheet) { lightSheet.disabled = dark; }
    if (darkSheet) { darkSheet.disabled = !dark; }
    document.documentElement.style.colorScheme = dark ? 'dark' : 'light';
  }

  function render(text, language) {
    var highlighted;
    try {
      if (language && window.hljs && window.hljs.getLanguage(language)) {
        highlighted = hljs.highlight(text, { language: language, ignoreIllegals: true }).value;
      } else if (window.hljs) {
        highlighted = hljs.highlightAuto(text).value;
      } else {
        highlighted = escapeHtml(text);
      }
    } catch (e) {
      highlighted = escapeHtml(text);
    }

    codeBlock.innerHTML = highlighted;

    var lineCount = text.split('\n').length;
    var numbers = new Array(lineCount);
    for (var i = 0; i < lineCount; i++) { numbers[i] = i + 1; }
    gutter.textContent = numbers.join('\n');
  }

  if (window.chrome && window.chrome.webview) {
    window.chrome.webview.addEventListener('message', function (event) {
      var message = event.data;
      if (typeof message === 'string') {
        try { message = JSON.parse(message); } catch (e) { return; }
      }
      if (!message || !message.t) { return; }
      if (message.t === 'code') { render(message.v || '', message.lang || ''); }
      else if (message.t === 'theme') { applyTheme(message.v === 'dark'); }
    });

    window.chrome.webview.postMessage({ t: 'ready' });
  }
})();
