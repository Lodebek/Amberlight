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
    case 'Stop': state = 'done'; break;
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
    task: name === 'UserPromptSubmit' ? oneLine(ev.prompt).slice(0, 160) : (prev && prev.task) || '',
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

function logError(e) {
  try {
    const log = path.join(home, 'hook-errors.log');
    try { if (fs.statSync(log).size > 100000) fs.rmSync(log); } catch (x) { /* no log yet */ }
    fs.appendFileSync(log, new Date().toISOString() + ' ' + (e && e.stack || e) + '\n');
  } catch (x) { /* never fail the hook */ }
}
