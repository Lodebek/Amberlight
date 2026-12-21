// Adds or removes Amberlight's hooks in your Claude Code user settings (~/.claude/settings.json),
// leaving every other setting alone. A timestamped backup is written before any change.
//
//   node settings.js add <path to node.exe> <path to amberlight-hook.js>
//   node settings.js remove [pattern]        (removes hooks whose command mentions pattern;
//                                             default: amberlight-hook.js)
'use strict';
const fs = require('fs');
const os = require('os');
const path = require('path');

// Event -> tool matcher (null: every occurrence). See README "How it works".
const EVENTS = {
  SessionStart: null,
  UserPromptSubmit: null,
  PreToolUse: 'AskUserQuestion|ExitPlanMode',
  PermissionRequest: null,
  PostToolUse: null,
  PostToolUseFailure: null,
  Elicitation: null,
  Notification: null,
  Stop: null,
  StopFailure: null, // the turn ended on an API error: FAILED
  SessionEnd: null, // runs in the foreground so it finishes before Claude exits; the rest run in the background
};

const dir = process.env.CLAUDE_CONFIG_DIR || path.join(os.homedir(), '.claude');
const file = path.join(dir, 'settings.json');
const [cmd, arg1, arg2] = process.argv.slice(2);
const fwd = (s) => String(s).replace(/\\/g, '/');

if (cmd !== 'add' && cmd !== 'remove') fail('usage: node settings.js add <node.exe> <amberlight-hook.js> | remove [pattern]');
if (cmd === 'add' && (!arg1 || !arg2)) fail('usage: node settings.js add <node.exe> <amberlight-hook.js>');

let settings = {};
if (fs.existsSync(file)) {
  const text = fs.readFileSync(file, 'utf8');
  try { settings = JSON.parse(text); } catch (e) { fail(`${file} is not valid JSON, so it was left alone (${e.message}).`); }
  const stamp = new Date().toISOString().replace(/[-:]/g, '').replace('T', '-').slice(0, 15);
  fs.writeFileSync(`${file}.bak-amberlight-${stamp}`, text);
}

// Take out our previous entries first, so running install again never duplicates them.
const pattern = fwd(cmd === 'remove' && arg1 ? arg1 : 'amberlight-hook.js').toLowerCase();
const isOurs = (h) => [h.command, ...(h.args || [])].some((s) => fwd(s || '').toLowerCase().includes(pattern));
const hooks = settings.hooks && typeof settings.hooks === 'object' ? settings.hooks : {};
let removed = 0;
for (const ev of Object.keys(hooks)) {
  if (!Array.isArray(hooks[ev])) continue;
  hooks[ev] = hooks[ev].filter((group) => {
    if (!Array.isArray(group.hooks)) return true;
    const before = group.hooks.length;
    group.hooks = group.hooks.filter((h) => !isOurs(h));
    removed += before - group.hooks.length;
    return group.hooks.length > 0 || before === 0;
  });
  if (hooks[ev].length === 0) delete hooks[ev];
}

let added = 0;
if (cmd === 'add') {
  for (const [ev, matcher] of Object.entries(EVENTS)) {
    const hook = { type: 'command', command: fwd(arg1), args: [fwd(arg2)], timeout: 10 };
    if (ev !== 'SessionEnd') hook.async = true;
    (hooks[ev] = hooks[ev] || []).push(matcher ? { matcher, hooks: [hook] } : { hooks: [hook] });
    added++;
  }
}

if (Object.keys(hooks).length > 0) settings.hooks = hooks; else delete settings.hooks;
fs.mkdirSync(dir, { recursive: true });
fs.writeFileSync(file, JSON.stringify(settings, null, 2) + '\n');
console.log(`${file}: removed ${removed} old hook(s), added ${added}.`);

function fail(msg) { console.error(msg); process.exit(1); }
