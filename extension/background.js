// Amberlight: passes tab states from content.js to the helper that Amberlight installs, and switches to, or closes, a tab
// when Amberlight asks. Copyright (c) 2026 Lodebek Computer Services LLC. MIT License.
'use strict';

const HOST = 'com.lodebek.amberlight';
const SITES = chrome.runtime.getManifest().host_permissions; // the one list of chat sites: manifest.json
const HOSTS = new Set(SITES.map((p) => new URL(p.replace('/*', '/')).hostname));
const isOurs = (url) => { try { return HOSTS.has(new URL(url).hostname); } catch (e) { return false; } };

let port = null;
let connectedAt = 0;
let retryAfter = 0;

function browserName() {
  const brands = ((navigator.userAgentData && navigator.userAgentData.brands) || []).map((b) => b.brand);
  for (const [brand, name] of [['Microsoft Edge', 'Edge'], ['Brave', 'Brave'], ['Opera', 'Opera'], ['Vivaldi', 'Vivaldi'], ['Google Chrome', 'Chrome']]) {
    if (brands.includes(brand)) return name;
  }
  return 'Browser';
}

function connect() {
  if (port) return port;
  if (Date.now() < retryAfter) return null;
  try { port = chrome.runtime.connectNative(HOST); } catch (e) { retryAfter = Date.now() + 30000; return null; }
  connectedAt = Date.now();
  const mine = port;
  mine.onMessage.addListener(onHelperMessage);
  mine.onDisconnect.addListener(() => {
    void chrome.runtime.lastError; // e.g. the helper is not installed
    if (port === mine) port = null;
    if (Date.now() - connectedAt < 2000) retryAfter = Date.now() + 30000; // it never started: don't retry in a loop
  });
  mine.postMessage({ type: 'hello', browser: browserName() });
  askTabsToReport(); // a new helper starts with an empty list
  return mine;
}

function send(msg) {
  const p = connect();
  if (!p) return;
  try { p.postMessage(msg); } catch (e) { if (port === p) port = null; }
}

async function askTabsToReport() {
  let tabs = [];
  try { tabs = await chrome.tabs.query({ url: SITES }); } catch (e) { return; }
  for (const tab of tabs) chrome.tabs.sendMessage(tab.id, { type: 'report' }).catch(() => {});
}

async function onHelperMessage(msg) {
  if (!msg) return;
  if (msg.cmd === 'close') {
    try { await chrome.tabs.remove(msg.tab); } catch (e) { /* the tab is gone */ }
    return;
  }
  if (msg.cmd !== 'jump') return;
  try {
    const tab = await chrome.tabs.update(msg.tab, { active: true });
    const win = await chrome.windows.get(tab.windowId);
    await chrome.windows.update(tab.windowId, win.state === 'minimized' ? { state: 'normal', focused: true } : { focused: true });
  } catch (e) { /* the tab is gone */ }
}

chrome.runtime.onMessage.addListener((msg, sender) => {
  if (!msg || msg.type !== 'state' || !sender.tab || sender.frameId) return;
  send({
    type: 'tab', tab: sender.tab.id, win: sender.tab.windowId,
    site: msg.site, title: msg.title, tabTitle: msg.tabTitle, busy: !!msg.busy, why: msg.why || '', focused: !!msg.focused,
  });
});

chrome.tabs.onRemoved.addListener((tabId) => send({ type: 'gone', tab: tabId }));
chrome.tabs.onReplaced.addListener((added, removed) => send({ type: 'gone', tab: removed }));
// The tab went to some other site (its address is only visible to us while it is one of ours).
chrome.tabs.onUpdated.addListener((tabId, info, tab) => {
  if ((info.url !== undefined || info.status === 'loading') && !isOurs(tab.url)) send({ type: 'gone', tab: tabId });
});

// Tabs that were already open when the extension was installed or updated have no content script yet.
chrome.runtime.onInstalled.addListener(async () => {
  let tabs = [];
  try { tabs = await chrome.tabs.query({ url: SITES }); } catch (e) { return; }
  for (const tab of tabs) {
    if (tab.discarded) continue;
    chrome.scripting.executeScript({ target: { tabId: tab.id }, files: ['content.js'] }).catch(() => {});
  }
});

chrome.runtime.onStartup.addListener(() => { connect(); });
connect();
