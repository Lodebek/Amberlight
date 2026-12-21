// Checks the hook's states and its "ends on a question" test with made-up events, in a private LOCALAPPDATA
// (a temporary folder), so the installed hook and the board's status folder are not touched.
//     node tests/hook-test.js
const { spawnSync } = require('child_process');
const fs = require('fs'), path = require('path');
const hook = path.join(__dirname, '..', 'hook', 'amberlight-hook.js');
const root = path.join(require('os').tmpdir(), 'amberlight-hooktest-' + process.pid);
fs.rmSync(root, { recursive: true, force: true });
fs.mkdirSync(root, { recursive: true });
const env = Object.assign({}, process.env, { LOCALAPPDATA: root, CLAUDE_PROJECT_DIR: 'C:\\x\\demo', CLAUDE_CODE_ENTRYPOINT: 'claude-vscode' });
function fire(ev) {
  const r = spawnSync(process.execPath, [hook], { input: JSON.stringify(ev), env });
  if (r.stdout.length || r.stderr.length) console.log('  !! hook printed:', String(r.stdout), String(r.stderr));
  const f = path.join(root, 'Amberlight', 'status', ev.session_id + '.json');
  const j = fs.existsSync(f) ? JSON.parse(fs.readFileSync(f, 'utf8')) : null;
  return j;
}
let n = 0, bad = 0;
function check(label, ev, want) {
  const j = fire(ev) || {};
  const got = { state: j.state, asks: !!j.asks, detail: j.detail || '' };
  const ok = got.state === want.state && got.asks === want.asks && (want.detail === undefined || got.detail === want.detail);
  n++; if (!ok) bad++;
  console.log((ok ? 'ok   ' : 'FAIL ') + label + '  ->  ' + got.state + (got.asks ? ' ASKS "' + got.detail + '"' : '') + (j.task ? '   task="' + j.task.slice(0, 30) + '"' : ''));
}
const S = (id, name, extra) => Object.assign({ session_id: id, hook_event_name: name, cwd: 'C:\\x\\demo' }, extra);
// 1. the message arrives in the event
check('typed prompt', S('a', 'UserPromptSubmit', { prompt: 'Run the import' }), { state: 'working', asks: false });
check('stop on a statement', S('a', 'Stop', { last_assistant_message: 'The import is still running. No output file yet.' }), { state: 'done', asks: false });
check('subagent report arrives', S('a', 'UserPromptSubmit', { prompt: '<agent-message from="x"> done </agent-message>' }), { state: 'working', asks: false });
check('stop on a question', S('a', 'Stop', { last_assistant_message: 'The import finished with two warnings. Is the output good to publish? Say "good", or tell me what is wrong.' }), { state: 'done', asks: true, detail: 'Is the output good to publish?' });
check('task notice arrives', S('a', 'UserPromptSubmit', { prompt: '<task-notification> x </task-notification>' }), { state: 'working', asks: false });
check('tool runs', S('a', 'PostToolUse', {}), { state: 'working', asks: false });
check('stop on a statement, question still open', S('a', 'Stop', { last_assistant_message: 'Noted. Still waiting on you.' }), { state: 'done', asks: true, detail: 'Is the output good to publish?' });
check('another notice, then statement', S('a', 'UserPromptSubmit', { prompt: 'Another Claude session sent a message: <agent-message from="y">' }), { state: 'working', asks: false });
check('stop again, still open', S('a', 'Stop', { last_assistant_message: 'Nothing new.' }), { state: 'done', asks: true, detail: 'Is the output good to publish?' });
check('you answer', S('a', 'UserPromptSubmit', { prompt: 'good' }), { state: 'working', asks: false });
check('stop on a statement after your answer', S('a', 'Stop', { last_assistant_message: 'Published.' }), { state: 'done', asks: false });
check('question mark only inside code', S('a', 'Stop', { last_assistant_message: 'Changed it to:\n```js\nconst x = a ? b : c;\n```\nand `y ?? z` too. See https://example.com/?q=1 for more.' }), { state: 'done', asks: false });
check('question far above a long ending', S('a', 'Stop', { last_assistant_message: 'Should I? ' + 'Here is what I did instead. '.repeat(40) }), { state: 'done', asks: false });
check('markdown question', S('a', 'Stop', { last_assistant_message: 'Done with the first part.\n\n**Do you want me to push it to GitHub?**' }), { state: 'done', asks: true, detail: 'Do you want me to push it to GitHub?' });
// 2. no message in the event: read it from the transcript
const tr = path.join(root, 't.jsonl');
const line = (o) => JSON.stringify(o) + '\n';
fs.writeFileSync(tr, line({ type: 'user', message: { content: 'do it' } }) + line({ type: 'assistant', message: { content: [{ type: 'thinking', thinking: 'hm?' }] } })
  + line({ type: 'assistant', message: { content: [{ type: 'text', text: 'All set. Shall I delete the old branch myself? Say "yes" or "no".' }] } }) + line({ type: 'system' }));
check('transcript: ends on a question', S('b', 'Stop', { transcript_path: tr }), { state: 'done', asks: true, detail: 'Shall I delete the old branch myself?' });
fs.writeFileSync(tr, line({ type: 'assistant', message: { content: [{ type: 'text', text: 'Old reply with a question?' }] } }) + line({ type: 'user', message: { content: 'next' } })
  + line({ type: 'assistant', message: { content: [{ type: 'tool_use', name: 'Bash' }] } }) + '{"type":"assistant","message":{"content":[{"type":"te');
check('transcript: reply not written yet', S('b', 'Stop', { transcript_path: tr }), { state: 'done', asks: false });
check('transcript: missing file', S('b', 'Stop', { transcript_path: path.join(root, 'nope.jsonl') }), { state: 'done', asks: false });
check('no message, no transcript', S('b', 'Stop', {}), { state: 'done', asks: false });
// 3. failed, background jobs, how long a turn ran, and an unread finish surviving a restart of its session
const rec = (id) => { const f = path.join(root, 'Amberlight', 'status', id + '.json'); return fs.existsSync(f) ? JSON.parse(fs.readFileSync(f, 'utf8')) : null; };
const parked = (id) => fs.existsSync(path.join(root, 'Amberlight', 'parked', id + '.json'));
function yes(label, ok) { n++; if (!ok) bad++; console.log((ok ? 'ok   ' : 'FAIL ') + label); }
check('api error ends the turn', S('f', 'StopFailure', { error: 'rate_limit', error_details: '429', last_assistant_message: 'API Error: Rate limit reached' }), { state: 'failed', asks: false, detail: 'API error: rate limit' });
check('prompt after a failure', S('f', 'UserPromptSubmit', { prompt: 'try again' }), { state: 'working', asks: false });
check('stop with a subagent still running', S('f', 'Stop', { last_assistant_message: 'Started it.', background_tasks: [{ id: 't1', type: 'subagent', status: 'running' }] }), { state: 'working', asks: false, detail: 'Background job running' });
check('the subagent reports back (a notice)', S('f', 'UserPromptSubmit', { prompt: '<task-notification> done </task-notification>' }), { state: 'working', asks: false });
check('stop with nothing running', S('f', 'Stop', { last_assistant_message: 'All done.', background_tasks: [] }), { state: 'done', asks: false });
yes('ran is written on finish', typeof rec('f').ran === 'number' && rec('f').ran >= 0);
check('stop with only a background shell (a server)', S('g', 'Stop', { last_assistant_message: 'Server is up.', background_tasks: [{ id: 't2', type: 'shell', status: 'running', command: 'x' }] }), { state: 'done', asks: false });
yes('...says a job is still running', rec('g').bg === 1);
check('stop on a question with a subagent running', S('h', 'Stop', { last_assistant_message: 'Which one do you want?', background_tasks: [{ type: 'subagent', status: 'running' }] }), { state: 'done', asks: true });
check('agent_completed notice is not a question', S('i', 'UserPromptSubmit', { prompt: 'go' }), { state: 'working', asks: false });
fire(S('i', 'Notification', { notification_type: 'agent_completed', message: 'A background session finished' }));
yes('agent_completed leaves the state alone', rec('i').state === 'working');
// an unread finish survives the session starting again
fire(S('j', 'UserPromptSubmit', { prompt: 'run it' }));
fire(S('j', 'Stop', { last_assistant_message: 'Finished.' }));
const before = rec('j');
fs.writeFileSync(path.join(root, 'Amberlight', 'status', 'j.json'), JSON.stringify(Object.assign({}, before, { pid: 1 }))); // the old process
check('SessionStart (resume) after a finish', S('j', 'SessionStart', { source: 'resume' }), { state: 'done', asks: false });
yes('...keeps the same ts (so the read mark still matches) and takes the new process', rec('j').ts === before.ts && rec('j').pid !== 1);
// the session ends and comes back
fire(S('j', 'SessionEnd', { reason: 'other' }));
yes('SessionEnd after an unread finish: parked, not deleted', rec('j') === null && parked('j'));
check('SessionStart again: the finish is back', S('j', 'SessionStart', { source: 'resume' }), { state: 'done', asks: false });
yes('...with its ts, and no longer parked', rec('j') && rec('j').ts === before.ts && !parked('j'));
fire(S('k', 'UserPromptSubmit', { prompt: 'x' }));
fire(S('k', 'SessionEnd', { reason: 'other' }));
yes('SessionEnd in the middle of a turn: gone, nothing parked', rec('k') === null && !parked('k'));
check('SessionStart for a session never seen', S('k', 'SessionStart', { source: 'startup' }), { state: 'ready', asks: false });
check('SessionStart after working', S('m', 'UserPromptSubmit', { prompt: 'x' }), { state: 'working', asks: false });
check('...is ready (the old turn died with its process)', S('m', 'SessionStart', { source: 'resume' }), { state: 'ready', asks: false });
console.log(n + ' checks, ' + bad + ' failed; hook-errors.log ' + (fs.existsSync(path.join(root, 'Amberlight', 'hook-errors.log')) ? 'EXISTS' : 'absent'));
