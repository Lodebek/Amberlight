// Amberlight: runs in each AI chat tab (the sites in manifest.json) and reports whether a reply is being written.
// It looks only for the Stop button and the tab title. It never reads the conversation.
// Copyright (c) 2026 Lodebek Computer Services LLC. MIT License.
(() => {
  'use strict';
  // Installing or reloading the extension injects this again: the new copy replaces the old one.
  if (typeof window.__amberlightStop === 'function') window.__amberlightStop();

  // The sites are listed in manifest.json; this only gives each a name for its row.
  const NAMES = {
    'claude.ai': 'Claude', 'chatgpt.com': 'ChatGPT', 'gemini.google.com': 'Gemini', 'grok.com': 'Grok',
    'copilot.microsoft.com': 'Copilot', 'copilot.com': 'Copilot', 'www.perplexity.ai': 'Perplexity',
    'chat.deepseek.com': 'DeepSeek', 'chat.mistral.ai': 'Mistral', 'www.meta.ai': 'Meta AI',
  };
  const site = NAMES[location.hostname] || location.hostname;

  // While a reply is being written, these sites swap Send for a Stop button. Labels found in their page code in
  // December 2026: "Stop response" (Claude, Gemini), "Stop generating" (ChatGPT, Perplexity), "Stop" (Grok),
  // "Stop generation" and a "composer-stop-button" test id (Meta AI). Copilot, DeepSeek and Mistral could not be
  // checked without signing in, so for them this is a best guess.
  const CANDIDATES = ['aria-label', 'title', 'data-testid'].map((a) =>
    `button[${a}*="stop" i], [role="button"][${a}*="stop" i], button[${a}*="interrupt" i]`).join(', ') + ', button.send-button.stop';
  // Other things these pages can stop, which say nothing about a reply.
  const NOT_A_REPLY = /record|dictat|listen|sharing|speak|playback|playing|audio|voice|read aloud|reading|timer|window|stopped|buying|waiting/i;

  // Returns a short description of the Stop button it found ('' when there is none). The description goes into
  // the row's status file as "why", so a wrong "working" can be traced to the element that caused it.
  function busy() {
    for (const el of document.querySelectorAll(CANDIDATES)) {
      const label = ['aria-label', 'title', 'data-testid'].map((a) => el.getAttribute(a) || '').join(' ');
      if (NOT_A_REPLY.test(label)) continue;
      if (el.disabled || el.getAttribute('aria-disabled') === 'true') continue;
      if (!shown(el)) continue;
      const cls = String(el.className && el.className.baseVal !== undefined ? el.className.baseVal : el.className || '');
      return (el.tagName.toLowerCase() + ' [' + label.trim() + '] .' + cls.trim().split(/\s+/).slice(0, 6).join('.')).slice(0, 200);
    }
    return '';
  }

  // Really on screen: laid out with a size, and not hidden by visibility or opacity on it or anything above it.
  // Some pages keep a Stop button in place all the time and only hide it.
  function shown(el) {
    const r = el.getBoundingClientRect();
    if (r.width < 2 || r.height < 2) return false;
    if (typeof el.checkVisibility === 'function') return el.checkVisibility({ checkOpacity: true, checkVisibilityCSS: true });
    const s = getComputedStyle(el);
    return s.visibility !== 'hidden' && s.opacity !== '0';
  }

  // "Trip plan - Claude" -> "Trip plan". A bare site name means a chat with no title yet.
  const BRAND = '(Claude|ChatGPT|Google Gemini|Gemini|Grok|Microsoft Copilot|Copilot|Perplexity|DeepSeek|Le Chat|Mistral AI|Mistral|Meta AI)';
  const BRAND_AFTER = new RegExp('\\s*[-|\u2013\u2014]\\s*' + BRAND + '\\s*$', 'i');
  const BRAND_BEFORE = new RegExp('^' + BRAND + '\\s*[-|\u2013\u2014:]\\s*', 'i');
  const BRAND_ONLY = new RegExp('^' + BRAND + '$', 'i');
  function chatTitle() {
    const t = document.title.replace(/^\u200e/, '').trim();
    const cut = t.replace(BRAND_AFTER, '').replace(BRAND_BEFORE, '').trim();
    return BRAND_ONLY.test(cut) ? '' : cut;
  }

  let last = '';
  let timer = 0;
  let stopped = false;

  function report(force) {
    timer = 0;
    if (stopped) return;
    if (!chrome.runtime || !chrome.runtime.id) { stop(); return; } // the extension went away: this copy is orphaned
    const why = busy();
    const state = {
      type: 'state',
      site,
      busy: why !== '',
      why,
      focused: document.visibilityState === 'visible' && document.hasFocus(),
      title: chatTitle(),
      tabTitle: document.title,
    };
    const key = JSON.stringify(state);
    if (!force && key === last) return;
    last = key;
    try { chrome.runtime.sendMessage(state).catch(() => {}); } catch (e) { stop(); }
  }

  // Mutations arrive many times a second while a reply streams in: look at most five times a second.
  // (A timer started from here still fires within a second in a background tab; a bare interval can be held a minute.)
  function soon() { if (!timer && !stopped) timer = setTimeout(report, 200); }

  const observer = new MutationObserver(soon);
  observer.observe(document.documentElement, {
    subtree: true, childList: true, attributes: true,
    attributeFilter: ['aria-label', 'aria-disabled', 'class', 'disabled', 'title', 'data-testid', 'hidden'],
  });
  const onFocus = () => report(false);
  const onAsk = (msg) => { if (msg && msg.type === 'report') report(true); };
  window.addEventListener('focus', onFocus);
  window.addEventListener('blur', onFocus);
  document.addEventListener('visibilitychange', onFocus);
  chrome.runtime.onMessage.addListener(onAsk);
  const heartbeat = setInterval(() => report(true), 30000); // lets a restarted helper catch up

  function stop() {
    stopped = true;
    observer.disconnect();
    clearInterval(heartbeat);
    clearTimeout(timer);
    window.removeEventListener('focus', onFocus);
    window.removeEventListener('blur', onFocus);
    document.removeEventListener('visibilitychange', onFocus);
    try { chrome.runtime.onMessage.removeListener(onAsk); } catch (e) { /* orphaned */ }
    if (window.__amberlightStop === stop) delete window.__amberlightStop;
  }
  window.__amberlightStop = stop;

  report(true);
})();
