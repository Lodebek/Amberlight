// Amberlight: runs in each Claude or Gemini tab and reports whether a reply is being written.
// It looks only for the Stop button and the tab title. It never reads the conversation.
// Copyright (c) 2026 Lodebek Computer Services LLC. MIT License.
(() => {
  'use strict';
  // Installing or reloading the extension injects this again: the new copy replaces the old one.
  if (typeof window.__amberlightStop === 'function') window.__amberlightStop();

  const site = location.hostname === 'gemini.google.com' ? 'Gemini' : 'Claude';

  // While a reply is being written, both sites swap Send for a Stop button: "Stop response" on both (checked
  // against their page code in December 2026), plus "Stop" and "Stop research" for longer Claude tasks.
  const CANDIDATES = 'button[aria-label*="stop" i], [role="button"][aria-label*="stop" i], ' +
                     'button[title*="stop" i], button[data-testid*="stop" i], button.send-button.stop';
  // Other things these pages can stop, which say nothing about a reply.
  const NOT_A_REPLY = /record|dictat|listen|sharing|speak|playback|playing|audio|voice|read aloud|reading|timer|window|stopped/i;

  function busy() {
    for (const el of document.querySelectorAll(CANDIDATES)) {
      const label = [el.getAttribute('aria-label'), el.getAttribute('title'), el.getAttribute('data-testid')].join(' ');
      if (NOT_A_REPLY.test(label)) continue;
      if (el.disabled || el.getAttribute('aria-disabled') === 'true') continue;
      if (el.getClientRects().length) return true; // it is on the page, not a hidden template
    }
    return false;
  }

  // "Trip plan - Claude" -> "Trip plan". A bare site name means a chat with no title yet.
  function chatTitle() {
    const t = document.title.replace(/^‎/, '').trim();
    const cut = t.replace(/\s*[-|–—]\s*(Claude|Google Gemini|Gemini)\s*$/i, '').replace(/^(Google Gemini|Gemini)\s*[-|–—]\s*/i, '').trim();
    return /^(Claude|Google Gemini|Gemini)$/i.test(cut) ? '' : cut;
  }

  let last = '';
  let timer = 0;
  let stopped = false;

  function report(force) {
    timer = 0;
    if (stopped) return;
    if (!chrome.runtime || !chrome.runtime.id) { stop(); return; } // the extension went away: this copy is orphaned
    const state = {
      type: 'state',
      site,
      busy: busy(),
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
