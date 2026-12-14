// Claude Code hook: records each session's state for the Amberlight taskbar app.
// install.ps1 wires it into ~/.claude/settings.json. Must print nothing: stdout from some hooks goes to Claude.
// Copyright (c) 2026 Lodebek Computer Services LLC. MIT License.
'use strict';
const fs = require('fs');
const path = require('path');

const started = Date.now();
const home = path.join(process.env.LOCALAPPDATA || '', 'Amberlight');
const dir = path.join(home, 'status');

let raw = '';
process.stdin.setEncoding('utf8');
process.stdin.on('data', (d) => { raw += d; });
process.stdin.on('end', () => {
  try { handle(JSON.parse(raw || '{}')); } catch (e) { logError(e); }
});

function handle(ev) {
  const id = String(ev.session_id || '').replace(/[^A-Za-z0-9_-]/g, '');
  if (!id) return;
  fs.mkdirSync(dir, { recursive: true });
  const file = path.join(dir, id + '.json');
  const name = ev.hook_event_name;

  if (name === 'SessionEnd') { try { fs.unlinkSync(file); } catch (e) { /* already gone */ } return; }

  let prev = null;
  try { prev = JSON.parse(fs.readFileSync(file, 'utf8')); } catch (e) { /* first event */ }
  // Hooks run in the background, so a later event may already have written its state.
  if (prev && prev.ts > started) return;

  let state;
  let detail = '';
  let asks = false;
  // A prompt that is a subagent's report or a task notice is not you typing: it answers nothing.
  const typed = name === 'UserPromptSubmit' && !/^\s*(<|Another Claude session sent a message)/.test(ev.prompt || '');
  // A question you have not answered yet stays open through turns that such prompts start.
  const carry = name === 'UserPromptSubmit' ? !typed && !!(prev && ((prev.state === 'done' && prev.asks) || prev.carry)) : !!(prev && prev.carry);
  switch (name) {
    case 'SessionStart': state = 'ready'; break;
    case 'UserPromptSubmit':
    case 'PostToolUse':
    case 'PostToolUseFailure': state = 'working'; break;
    case 'PreToolUse': // only matched for AskUserQuestion and ExitPlanMode
      state = 'needs';
      detail = ev.tool_name === 'ExitPlanMode' ? 'Plan ready for your review' : 'Has a question for you';
      break;
    case 'PermissionRequest': state = 'needs'; detail = 'Wants to use ' + (ev.tool_name || 'a tool'); break;
    case 'Elicitation': state = 'needs'; detail = 'Needs your input'; break;
    case 'Notification': {
      const type = ev.notification_type || '';
      const msg = oneLine(ev.message);
      // idle_prompt repeats what Stop already said; auth_success needs nothing from you
      if (type === 'idle_prompt' || type === 'auth_success' || /waiting for your input/i.test(msg)) return;
      state = 'needs';
      detail = msg || 'Needs you';
      break;
    }
    case 'Stop': {
      // A reply that ends by asking you something is not finished business: the row waits on you until you answer.
      state = 'done';
      detail = question(ev);
      if (!detail && carry) detail = (prev && prev.question) || 'Asked you a question';
      asks = !!detail;
      break;
    }
    default: return;
  }

  // PostToolUse fires on every tool call: skip the write when nothing changed.
  if (prev && prev.pid && prev.state === 'working' && state === 'working' && name !== 'UserPromptSubmit') return;

  const projectDir = process.env.CLAUDE_PROJECT_DIR || ev.cwd || '';
  const rec = {
    session: id,
    project: path.basename(projectDir) || projectDir,
    projectDir,
    entry: process.env.CLAUDE_CODE_ENTRYPOINT || '',
    pid: process.ppid, // the claude process (hooks run in exec form, no shell in between)
    state,
    detail,
    asks,
    carry,
    question: asks ? detail : carry ? (prev && prev.question) || '' : '', // kept so a carried question can be shown again
    task: typed ? oneLine(ev.prompt).slice(0, 160) : (prev && prev.task) || '',
    since: prev && prev.state === state ? prev.since : started,
    ts: started,
    event: name,
  };

  const tmp = file + '.' + process.pid + '.tmp';
  fs.writeFileSync(tmp, JSON.stringify(rec));
  for (let i = 0; ; i++) {
    try { fs.renameSync(tmp, file); return; } catch (e) {
      if (i >= 20) { fs.rmSync(tmp, { force: true }); throw e; }
      const until = Date.now() + 15; while (Date.now() < until) { /* reader has it open; retry */ }
    }
  }
}

function oneLine(s) { return String(s || '').replace(/\s+/g, ' ').trim(); }

// The question a reply ends on, or '' when it ends on a statement. Code and links are left out of the search,
// and only the end of the reply counts: a question half-way up, already followed by the answer, is not one.
function question(ev) {
  let text = typeof ev.last_assistant_message === 'string' ? ev.last_assistant_message : '';
  if (!text) text = lastReply(ev.transcript_path);
  text = text.replace(/```[\s\S]*?```/g, ' ').replace(/`[^`\n]*`/g, ' ').replace(/https?:\/\/\S+/g, ' ');
  const tail = text.slice(-600);
  const end = tail.lastIndexOf('?');
  if (end < 0) return '';
  const before = tail.slice(0, end);
  const start = Math.max(before.lastIndexOf('. '), before.lastIndexOf('! '), before.lastIndexOf('? '), before.lastIndexOf('\n'));
  const q = oneLine(tail.slice(start + 1, end + 1)).replace(/^[\s#>*\-\d.)]+/, '').replace(/\*\*/g, '');
  return q.slice(0, 160) || 'Asked you a question';
}

// The text of the reply that just ended, from the end of the session's transcript.
function lastReply(file) {
  try {
    if (!file) return '';
    const fd = fs.openSync(file, 'r');
    let text;
    try {
      const size = fs.fstatSync(fd).size;
      const len = Math.min(size, 256 * 1024);
      const buf = Buffer.alloc(len);
      fs.readSync(fd, buf, 0, len, size - len);
      text = buf.toString('utf8');
    } finally { fs.closeSync(fd); }
    const lines = text.split('\n');
    for (let i = lines.length - 1; i >= 0; i--) {
      let e;
      try { e = JSON.parse(lines[i]); } catch (x) { continue; } // the line the read started in, or one being written
      if (!e || e.isSidechain || !e.message) continue;
      const c = e.message.content;
      if (e.type === 'assistant' && Array.isArray(c)) {
        const said = c.filter((b) => b && b.type === 'text').map((b) => b.text).join('\n');
        if (said.trim()) return said;
      } else if (e.type === 'user' && (typeof c === 'string' || (Array.isArray(c) && c.some((b) => b && b.type === 'text')))) {
        return ''; // back at the prompt that started the turn: no reply text in it
      }
    }
  } catch (x) { /* unreadable: say nothing */ }
  return '';
}

function logError(e) {
  try {
    const log = path.join(home, 'hook-errors.log');
    try { if (fs.statSync(log).size > 100000) fs.rmSync(log); } catch (x) { /* no log yet */ }
    fs.appendFileSync(log, new Date().toISOString() + ' ' + (e && e.stack || e) + '\n');
  } catch (x) { /* never fail the hook */ }
}
