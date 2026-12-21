// Amberlight browser helper: the browser extension starts this (native messaging) and tells it what each
// AI chat tab (Claude, ChatGPT, Gemini, Grok...) is doing. It writes one status file per tab, in the same format as amberlight-hook.js,
// and passes "jump to this tab" and "close this tab" requests from the Amberlight app back to the extension.
// stdout belongs to the browser: never print to it.
// Copyright (c) 2026 Lodebek Computer Services LLC. MIT License.
'use strict';
const fs = require('fs');
const net = require('net');
const path = require('path');

const home = process.env.AMBERLIGHT_HOME || __dirname;
const dir = path.join(home, 'status');
const pipeName = '\\\\.\\pipe\\amberlight-browser-' + process.pid;
const tabs = new Map(); // tab id -> { file, state, since, ts, seen, written }
let browser = 'Browser';

// ---------- messages from the extension: 4-byte length, then JSON ----------

let buf = Buffer.alloc(0);
process.stdin.on('data', (chunk) => {
  buf = Buffer.concat([buf, chunk]);
  while (buf.length >= 4) {
    const len = buf.readUInt32LE(0);
    if (buf.length < 4 + len) break;
    const body = buf.slice(4, 4 + len).toString('utf8');
    buf = buf.slice(4 + len);
    try { handle(JSON.parse(body)); } catch (e) { logError(e); }
  }
});
process.stdin.on('end', quit);   // the browser closed, or the extension was turned off
process.stdin.on('error', quit);
process.on('SIGTERM', quit);
process.on('SIGINT', quit);

function sendToExtension(msg) {
  const body = Buffer.from(JSON.stringify(msg), 'utf8');
  const head = Buffer.alloc(4);
  head.writeUInt32LE(body.length, 0);
  try { process.stdout.write(Buffer.concat([head, body])); } catch (e) { logError(e); }
}

function handle(msg) {
  if (!msg) return;
  if (msg.type === 'hello') { browser = oneLine(msg.browser) || browser; return; }
  if (msg.type === 'gone') { forget(msg.tab); return; }
  if (msg.type !== 'tab' || !Number.isInteger(msg.tab)) return;

  const now = Date.now();
  let t = tabs.get(msg.tab);
  if (!t) {
    t = { file: path.join(dir, 'browser-' + process.pid + '-' + msg.tab + '.json'), state: 'ready', since: now, ts: now, seen: false, written: '' };
    tabs.set(msg.tab, t);
  }
  // working while a reply is being written; "done" (your turn) when it finishes; a tab that has not
  // written anything since we started watching is just "ready".
  const state = msg.busy ? 'working' : t.state === 'working' ? 'done' : t.state;
  if (state !== t.state) { t.state = state; t.since = t.ts = now; t.seen = false; }
  if (t.state === 'done' && msg.focused) t.seen = true; // you are looking at it

  const rec = {
    session: 'browser-' + process.pid + '-' + msg.tab,
    project: oneLine(msg.site).slice(0, 24) || 'Chat', // Claude, ChatGPT, Gemini, Grok...
    projectDir: '',
    entry: 'browser',
    pid: process.pid, // this helper: when the browser goes, so does it, and the app drops the rows
    state: t.state,
    detail: '',
    task: oneLine(msg.title).slice(0, 160),
    since: t.since,
    ts: t.ts,
    tab: msg.tab,
    win: Number.isInteger(msg.win) ? msg.win : 0,
    browser,
    tabTitle: oneLine(msg.tabTitle).slice(0, 300),
    seen: t.seen,
    why: oneLine(msg.why).slice(0, 200), // the Stop button the extension saw, when "working": for tracing a wrong state
  };
  const text = JSON.stringify(rec);
  if (text === t.written) return;
  write(t.file, text);
  t.written = text;
}

function forget(tab) {
  const t = tabs.get(tab);
  if (!t) return;
  tabs.delete(tab);
  try { fs.unlinkSync(t.file); } catch (e) { /* never written, or already gone */ }
}

function write(file, text) {
  fs.mkdirSync(dir, { recursive: true });
  const tmp = file + '.' + process.pid + '.tmp';
  fs.writeFileSync(tmp, text);
  for (let i = 0; ; i++) {
    try { fs.renameSync(tmp, file); return; } catch (e) {
      if (i >= 20) { fs.rmSync(tmp, { force: true }); throw e; }
      const until = Date.now() + 15; while (Date.now() < until) { /* the app has it open; retry */ }
    }
  }
}

// ---------- requests from the Amberlight app: one JSON line per connection ----------

const server = net.createServer((sock) => {
  let line = '';
  sock.setEncoding('utf8');
  sock.on('data', (d) => {
    line += d;
    const end = line.indexOf('\n');
    if (end < 0) return;
    try {
      const req = JSON.parse(line.slice(0, end));
      if (req.cmd === 'jump' && Number.isInteger(req.tab)) sendToExtension({ cmd: 'jump', tab: req.tab });
      else if (req.cmd === 'close' && Number.isInteger(req.tab)) sendToExtension({ cmd: 'close', tab: req.tab });
    } catch (e) { logError(e); }
    sock.end();
  });
  sock.on('error', () => {});
});
server.on('error', logError);
server.listen(pipeName);

function quit() {
  for (const tab of Array.from(tabs.keys())) forget(tab);
  try { server.close(); } catch (e) { /* not listening */ }
  process.exit(0);
}

function oneLine(s) { return String(s || '').replace(/\s+/g, ' ').trim(); }

function logError(e) {
  try {
    const log = path.join(home, 'browser-host-errors.log');
    try { if (fs.statSync(log).size > 100000) fs.rmSync(log); } catch (x) { /* no log yet */ }
    fs.appendFileSync(log, new Date().toISOString() + ' ' + (e && e.stack || e) + '\n');
  } catch (x) { /* never crash over a log line */ }
}
