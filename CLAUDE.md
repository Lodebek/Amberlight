# Working on Amberlight

Amberlight is a Windows taskbar app that shows which AI coding sessions are working and which are waiting on
their owner. The README says what it does for a user; keep it true as the code changes. This file is for whoever
changes the code.

If `CLAUDE.local.md` exists beside this file, read it first: it says how Amberlight is installed on this
particular PC, which may differ from what `install.ps1` does.

## Layout

| Path | What |
|---|---|
| `src/Amberlight.cs` | The whole app: one file, C# 5, WinForms |
| `hook/amberlight-hook.js` | The Claude Code hook. Writes one status file per session |
| `hook/amberlight-browser-host.js` | Native-messaging helper the browser extension starts. Writes one status file per chat tab |
| `extension/` | Manifest V3 extension for Chrome, Edge and Brave |
| `install/settings.js` | Adds and removes the hooks in `~/.claude/settings.json` |
| `build.ps1`, `install.ps1`, `uninstall.ps1` | Build, install, remove. The last two start with `Amberlight.exe --quit` |
| `test.ps1`, `tests/AttentionTests.cs` | Builds the app together with its tests and runs them |
| `tests/hook-test.js` | Runs the hook on made-up events |
| `docs/` | README pictures |

## Build and try

```powershell
.\build.ps1                       # bin\Amberlight.exe, using the C# compiler that ships with Windows
.\bin\Amberlight.exe --demo       # made-up rows, no hooks, no data folder: safe beside an installed copy
.\test.ps1                        # the app's own classes and tests\AttentionTests.cs; exit code 1 on a failure
node tests\hook-test.js           # the hook, in a temporary LOCALAPPDATA; sets no exit code: read the last line
.\install.ps1                     # build into %LOCALAPPDATA%\Amberlight, add hooks, register the browser helper
```

What `Program.Main` takes:

| Switch | What |
|---|---|
| `--demo` | Made-up rows. With `--strip`, as the strip, over the bottom of the main screen, reserving nothing |
| `--home <folder>` | The real code on a scratch data folder. See "Testing without disturbing a running copy" |
| `--light`, `--dark` | Force the colours, for pictures |
| `--min` | Start with the list minimized (what Start with Windows uses) |
| `--quit` | Ask the running copy to close and give back its edge. Every copy with the same mutex name hears it |
| `--make-icon <file>` | Write the app icon. `build.ps1` uses it |

`--strip` matters only with `--demo`. A `--home` copy shows the strip unless its folder's `board.ini` has
`strip=0`.

The compiler is .NET Framework's `csc.exe`, which stops at **C# 5**. No `?.`, no `$"..."`, no `nameof`, no
`out var`, no expression-bodied members, no auto-property initialisers, no tuples or pattern matching. The same
holds for `tests\AttentionTests.cs`, which goes through the same compiler.

## How it fits together

Most rows meet in `%LOCALAPPDATA%\Amberlight\status\*.json`: one small file per row. The app reads that folder
once a second (`Board.Scan`). Four things feed the list:

1. **Claude Code sessions.** The hook writes `{session, project, projectDir, entry, pid, state, detail, asks,
   carry, question, task, since, ts, event, turnStart, bg}`, and `ran` when a turn ends. `state` is `ready`,
   `working`, `needs`, `done` or `failed` (a `StopFailure`: the turn ended on an API error). `pid` is the
   `claude` process; when it is gone the app deletes the file, or moves it to `parked\` if it is a finish nobody
   has read (`Board.Park`). `install/settings.js` lists the events the hook is registered for; the README's
   table of events and states must match it and `handle()` in the hook.
2. **Browser chat tabs.** `extension/content.js` looks for a visible Stop button, `background.js` passes it to
   the helper, and the helper writes the same kind of file with `entry: "browser"`. It writes only `ready`,
   `working` and `done`. A click on the row goes back the other way through a named pipe,
   `amberlight-browser-<helper pid>`.
3. **Antigravity.** No file. `ScanAntigravity` reads the end of
   `~/.gemini/antigravity/brain/<id>/.system_generated/logs/transcript.jsonl` when it changes.
4. **Other PCs.** No file of the app's own. `RemoteRows.Load` reads `remote\*.json`, which the DashLamp PC
   program writes, but only while `remote\alive.txt` (a Unix time in seconds) is under 120 s old. These rows
   have `Session.Remote` set and an id that starts `remote-`. A click opens their page (`Board.OpenUrl`). The
   menu switch "Show sessions from my other PCs" (`remoteOn`) turns them off.

`MatchWindows` then ties each local row to a window: VS Code by the folder name in the window title, a terminal
by walking up from the `claude` process, Antigravity by the start of the conversation title. It also adds a row
for every VS Code window that no session has claimed.

**Words.** The code and this file say *strip* and *chip*. The menu and the README say *taskbar* and *session*,
because readers did not know the other two. Keep them out of anything a user sees.

There are two views of the same `sessions` list. The **strip** (`Strip`, a form docked to a screen edge) is the
default; the **list** (`Board`) is the older window. `Board.Scan` sorts the list (`BySlot`: by urgency first if
the owner turned that on, local rows before remote ones, then the order saved in `order.txt`, then by name) and
then calls `strip.Sync`. `Card` is the hover card. `Dock` wraps `SHAppBarMessage` to reserve the edge. `RowKit`
draws one full row, for both the list and the card. `Theme` holds the window colours and follows the Windows
light/dark setting; the colours of the states are in `Attn`. `StripOptions` is the strip's saved place and
switches (`Board.SaveIni`). Menus are built in `Board.BuildMenus`; a drag ends in `Board.Reorder`; `NextWaiting`
serves the count click and Ctrl+Alt+N (lit rows, NEEDS YOU first, longest-waiting first); `CloseSession` posts
`WM_CLOSE` to a window, or asks the browser helper to close a tab.

**States** (`Kind`, `Attn`). `Attn.KindOf` decides what a row is, from its `state`, `Asks` and `Seen`:

| `state` | Shows | Colour |
|---|---|---|
| `needs`, or `done` with `asks` | NEEDS YOU, read or not, until the owner answers | amber |
| `failed` | FAILED until read, IDLE after | red |
| `done` | NEW until read, IDLE after | blue |
| `working` | WORKING, also for a turn that waits on a background job (`Attn.BackgroundJob`) | green |
| `ready`, or anything else | IDLE, as `Kind.Ready`: drawn like `Kind.Idle` but kept apart in code | grey |

NEEDS YOU, FAILED and NEW are *lit* (`Attn.Lit`, `Session.Waiting`). The label, the colour, the text beside the
pill (`Attn.Why`), the summary at the head of the list and the strip (`Attn.Summary`) and the urgency order
(`Attn.Urgency`) all come from `Attn`. The taskbar badge and tray icon count NEEDS YOU, FAILED and, unless the
owner turned it off (`Alerts.Level2`), NEW; with none of those they count WORKING. The taskbar bar is yellow for
NEEDS YOU, red for FAILED, green for WORKING (`ApplyStatus`).

**What reads a finished turn** (`ReadStore`, `seen.txt`). `Scan` sets `Session.Seen` afresh each time: a `done`
or `failed` row is read only if `seen.txt` holds its exact session and `ts`. Only these put it there: a click that
opened its window or tab (`Board.Opened`, from `Jump`), Mark read and Mark all read (`Board.MarkRead`,
`MarkAllRead`), a request in `marks\` (`Marks.Apply`), and its window (or browser tab, `BrowserFront`) staying in
front while the last key press or mouse move is under 15 s old (`ReadStore.Watch`, `Native.IdleMs`). That takes
`Attn.OpenMs` (3 s) if the window came forward after the finish, and `Attn.DwellMs` (15 s, from the finish) if it
was in front already or other rows share it. `Scan` calls `ReadStore.Track` for every row, working ones too, so
that "in front already" is known. A new prompt ends the finish, and the next one has a new `ts`. A click that
found nothing to open, and age, never read anything. A question stays NEEDS YOU whatever `seen.txt` says, and `Scan` does not run the dwell for it.
Mark unread while the window is in front holds until the window has left the front. Remote rows skip all of
this: `unread` in their file decides, and their Mark read and Mark unread go out as requests in `remote-marks\`
(`RemoteRows.WriteMark`).

**Alerts** (`Alerts.Decide`, `Board.Announce`). Level 1 is NEEDS YOU, FAILED, and the next finish of a session
the owner chose to watch. It gets one tray toast and one taskbar flash per event, unless level 1 is off, it is
quiet hours, the row's window is in front, or the session is muted (a watch beats a mute). Level 2 is NEW: no
toast, no flash. `Decide` also returns every row that has just lit up as `fresh`, muted or not, and the strip
pulses those; a hidden strip comes out only for NEEDS YOU and FAILED.

Other files and folders in the data folder: `board.ini` (window and strip place and switches, `urgency`,
`remote`, and the alerts: `notify` for level 1, `level2`, `quiet`, and `mute` and `watch`, which hold session
ids), `order.txt` (lower-cased project names in the order the owner dragged them, one per line),
`seen.txt` (finished turns that are read, `<session> <ts>` a line), `parked\` (finishes of sessions that ended,
kept for when they come back), `marks\` (mark requests from other programs), `remote\` (other PCs' sessions,
from DashLamp), `remote-marks\` (the app's mark requests for those), `board.log` (what each click and each mark
request did), `hook-errors.log`, `browser-host-errors.log`. Read the logs first when a row misbehaves.

## Rules the design follows

These came from the owner using it all day. Do not trade them away for something tidier.

- **A row exists only for something a click can bring up right now, and every such thing has a row.**
- **Antigravity has exactly one row**, for the conversation on show in its window. It shows one at a time, so
  no other conversation could be reached by a click.
- **Every open VS Code window is listed**, and a session whose process is still running never expires,
  however long it has sat idle.
- **Each row says which app it is in** (VS Code, Terminal, or the browser's name). A row from another PC says
  which PC instead (`remote · <PC>`).
- **A reply that ends on a question stays NEEDS YOU until the owner types an answer.** Having the window in
  front does not clear it; that is how questions got missed.
- **Opening a finished session reads it.** NEW means "you have not opened this yet", nothing more. Asking for 15
  unbroken seconds in front, whatever was clicked, left a chat on NEW that the owner had opened again and again.
- **Missing a wait is worse than a false alarm.** The owner lost half an hour to an unseen question.
- State is read down a column of same-sized pills. Keep them the same size and place on every row of the list.
- **On the strip, amber means it needs you and nothing else.** Green is working, red is failed, blue is new
  (finished and not yet read). Do not use any of them for decoration. Every lit or working chip also says its
  state in words.
- **What a chip waits for is written on that chip and nowhere else.** A separate area at the end that repeated
  the newest question, with "+1" for the others, read as one more session and a riddle.
- **A chip must say which chat it is.** A browser tab is named after its site and two sessions of one project
  share a name, so those chips carry the start of the chat title, and keep it until two rows are full. Three
  chips that all say "Claude" sent the owner hovering over each one.
- **Too many chips for one row means a second row, before any title is dropped or name shortened.** The row
  count follows sessions coming and going, not their states: a change of rows moves the owner's windows, so
  `Strip.Relayout` keeps the same spare room whether or not anything waits, and wants a good deal more room to
  go back to one row than it took to leave it. The chip that starts the second row keeps doing so while that
  still fits (`Break`).
- **Chips keep a fixed order.** They are not sorted by urgency, because a chip that jumps is a chip you click
  by mistake. The owner can reorder them by hand; that order is saved. The one exception is the owner's own
  switch, "Order sessions by urgency" (`sortUrgency`), which orders the list too and is off by default. Rows
  from other PCs come after the local ones, in a fixed order of their own (PC, then title).
- **A colour change alone is missed at the screen edge.** That is why a chip that starts waiting pulses for a few
  seconds. Keep the pulse.
- **The strip never takes the keyboard** (`WS_EX_NOACTIVATE`). It borrows the foreground only while its menu is
  open, so the menu closes on a click elsewhere, and hands it back after.

## Things that bite

- **The question test exists twice**: `question()` in the hook and `Question()` in the app (for Antigravity).
  Change both together.
- **The hook must print nothing.** Output from some hooks goes to Claude. It must also never throw: errors go
  to `hook-errors.log`.
- **Hooks are `async` and can finish out of order.** The hook drops an event when a later one has already
  written (`prev.ts > started`). Keep that.
- **A prompt is not always the owner typing.** Subagent reports and task notices arrive as `UserPromptSubmit`
  starting with `<` or with "Another Claude session sent a message". They must not answer an open question
  (`carry`), replace `task`, or restart the clock of a turn that is still working (`turnStart`).
- **Antigravity's transcript is undocumented and has changed once already** (2.39 to 2.41: several tools per
  reply, and a housekeeping tool, `update_focus`, that returns first). A prompt to allow a tool is not written
  anywhere; `Owed` infers it from tools that were asked for and have not come back after `ApproveMs`
  (`ApproveSlowMs` when every tool still out is one of the `SlowTools`). When the row is wrong, look at the last
  few lines of the real transcript before changing anything.
- **The chat-site list lives in `extension/manifest.json`** (twice: host permissions and content script).
  `content.js` only gives each a name. Bump `version` when the extension changes; a loaded copy needs
  "reload" on the browser's extensions page.
- **The extension's id is fixed by `key` in its manifest**, and `install.ps1` names that id in
  `allowed_origins`. Change one and the helper stops answering.
- **WinForms `OnMouseMove` reports the real mouse buttons, not the message's.** A posted `WM_MOUSEMOVE` cannot
  fake a drag in a test.
- **A reserved strip moves the owner's windows.** Say so before running a test copy with `strippin=1` in its
  `board.ini`. When only the drawing matters, use `--demo --strip`, which reserves nothing. A `--home` copy
  never reserves either.
- **Three literals must each appear exactly once in the source**, because the test and deploy copies swap them:
  `"Local\\Amberlight.Board"`, `const string RunName = "Amberlight";` and `LocalApplicationData), "Amberlight");`.
- **`--quit` and the second-launch signal take their names from the mutex name.** A test copy with a renamed
  mutex does not quit the installed one, and the installed one does not hear it. A `--demo` or `--home` copy
  keeps the name: `--quit` closes it along with the installed copy, and a second launch of the installed exe
  also brings up a `--home` copy's list.
- **If the process is killed, Windows takes the reserved edge back by itself** (measured on Windows 11 build
  26300). `--quit` is still the clean way, and what the installer uses.
- **Windows Snap needs the maximize box.** Do not turn it off.
- **The order of `Kind` is the order of urgency.** `Attn.Lit` is `k <= Kind.New`, and `Rank`, `Urgency`, `Top`,
  `NextWaiting` and the strip's arrows compare kinds by number. A new state goes in its place in that order.
- **Each state's label and colour is written once, in `Attn`.** Take them from there. The tests hold every
  label colour to a contrast of 4.5:1 on both window backgrounds, and the dark text on each fill too.
- **A finished turn is known by its session and `ts`.** `seen.txt`, both kinds of mark request and the alert
  keys name it that way. Whatever rewrites the record of the same finish must keep its `ts` (the hook's
  `SessionStart` does, when a session comes back); a new finish must get a new `ts`, or it counts as read
  before anyone has seen it.
- **`seen.txt` has one writer, the app** (`ReadStore.Save`, called from `Board.SaveSeen`; whole file, through a
  temporary file and a rename). The hook does not touch it, the browser helper no longer sends a seen flag, and
  other programs ask through `marks\`. `SaveSeen` drops the lines of sessions no longer listed but keeps
  `offBoard` (Antigravity conversations not on show), and drops nothing when the list is empty: a lost line
  turns a read finish unread again.
- **The order of the steps in `Scan` matters.** `Marks.Apply` and the read loop see local rows only. Remote rows
  are added after both, so their `Seen` stays what their file said and `marks\` cannot reach them.
- **One alert per event.** `Alerts.Decide` keys an event on session, kind and `Since` for NEEDS YOU, `Ts` for
  the others. The hook keeps `since` while the state does not change; if it stopped, every hook event during
  one wait would toast again. The first call only learns what is already lit. A toast missed in quiet hours is
  not shown later. A watch lasts one finish (`Alerts.Dirty` then saves `board.ini`).
- **`"Background job running"` is written by the hook and matched by the app** (`Attn.BackgroundJob`). Change
  both together.
- **Finishes are parked in two places.** The hook moves a `done` or `failed` record to `parked\` at
  `SessionEnd` (it cannot see `seen.txt`, so read ones go too) and takes it back at `SessionStart`.
  `Board.Park` moves an unread one when its process is gone. Both delete parked files after seven days
  (`sweepParked` in the hook, `PruneParked` in the app): change them together.
- **Everything in `remote\` is untrusted** (`RemoteRows`). A file over 4 KB, past the first 60, malformed, or
  with an unknown `state` or `app` is skipped; a `session` must match `^[A-Za-z0-9_.:-]{1,80}$`; text goes
  through `Clean` (control characters out, length cut). A page opens only through `Board.OpenUrl`, which checks
  `SafeUrl` (https, or http://localhost, no user name) and hands the address to `UrlOpener` as a URL, never as
  a command line. The app never writes into `remote\`, and `Forget` never deletes there. Times in those files
  are seconds; `Session.Since` and `Ts` are milliseconds, and `RemoteTs` keeps the seconds for mark requests.
- **`marks\` reads only `*.txt`**, so a writer writes under another name and renames. A request is applied only
  if its `ts` is the session's current finish and the row is `done` or `failed`; the file is deleted either
  way, and unapplied once it is over 1 KB or ten minutes old. In `remote-marks\` the app writes `.tmp`, renames
  to `.txt`, and deletes anything there older than ten minutes (`RemoteRows.Prune`).
- **A `--home` copy matches no windows**, so its rows say "window not found". Use `--demo` for pictures. Its
  menu's "Start with Windows" writes the real Run entry, pointing at the test exe.
- Working-tree files use CRLF. Keep them that way when editing by script.

## Tests

`.\test.ps1` compiles `src\Amberlight.cs` and `tests\AttentionTests.cs` in one go, with `/main:Amberlight.Tests`,
into `obj\test\AmberlightTests.exe`, and runs it. The tests sit in the app's assembly and namespace, so they
call the real classes, not copies, and reach what is `internal`: `Board.Scan`, `Sessions`, `MarkRead`,
`MarkUnread`, `MarkAllRead`, `Jump`, `Age`, `Now`, `UrlOpener` and the `sortUrgency` and `remoteOn` switches, as
well as the public `HomeOverride`. Keep those reachable. It exits with 1 if any check fails.

They cover each state's kind, label, colour and contrast in both themes, the text beside the pill and the
summary, the urgency order, when a finish is read (`ReadStore.Watch`), `seen.txt` across a restart, the
`marks\` inbox, the alert rules (once per event, level 1 off, quiet hours, mute, watch, window in front),
`Board.Age`, a real `Board` on a scratch folder (a click that opens nothing reads nothing, opening reads, Mark read, Mark unread, Mark all read, a
restart, parking a dead session), and remote rows (freshness, bad and oversized files, length limits,
addresses, order, `remote-marks\` requests, alerts).

What the C# tests must not touch:

- **The real data folder.** Set `Board.HomeOverride` to a scratch folder before making a `Board`, and back to
  null after.
- **The screen.** A `Board` is made and scanned, never shown, so no window comes up. Keep it so.
- **Anything a click starts.** Swap `Board.UrlOpener` before a `Jump` on a remote row, or a browser opens. A
  `Jump` on a VS Code row whose folder exists runs `code`. The made-up rows use `entry: "cli"` and no folder.

`node tests\hook-test.js` pipes made-up events to the hook with `LOCALAPPDATA` pointed at a temporary folder:
states, the question test (from the event and from the transcript), subagent reports and task notices,
`StopFailure`, background jobs, `ran`, and parking across `SessionEnd` and `SessionStart`. It prints
`!! hook printed` if the hook wrote anything. It sets no exit code: read its last line.

## Testing without disturbing a running copy

`--home <folder>` runs the real code on a scratch data folder that you fill with made-up status files,
`marks\` requests or `remote\` files. It matches no windows, reads no Antigravity, reserves no screen edge,
shows no tray icon and takes no instance lock, so it runs beside the installed copy. It does put its strip and
a taskbar button on the screen.

When a test needs what `--home` leaves out (window matching, Antigravity, a reserved edge, the tray), build a
test copy: the same source with the data folder (in the `Board` constructor), the mutex name (`Instance`) and
`AntigravityDir` swapped for scratch ones, compiled to another exe. It runs beside the installed one and can be
fed made-up status files or transcripts.

The hook takes its folder from `%LOCALAPPDATA%`, so run it with that variable pointed at a scratch folder and
pipe it an event as JSON; `tests\hook-test.js` does just that. The browser helper writes to
`%AMBERLIGHT_HOME%`, or else to the folder it sits in. Launching any copy of the app puts a window on the
owner's screen: say so before doing it.

## Before committing

- The repo is public. No real project names, client names, conversation titles, file paths, machine names or
  addresses in code, comments, tests or docs. Make examples up.
- Status files (also those in `parked\` and `remote\`), logs, `board.ini`, `order.txt` and `seen.txt` hold the
  start of real prompts, project names, paths or session ids. None of them belongs in the repo: when the data
  folder gains a file or folder, check `.gitignore`.
- Run `.\test.ps1` and `node tests\hook-test.js`.
- If behaviour changed, the README changed: the section for that feature, **Limits**, and **Privacy** if
  anything new is read or saved.
- `docs/screenshot.png` is the `--demo` board at 900 px wide. If rows look different, retake it.
- `docs/desktop.png` is the real taskbar and hover card, drawn off-screen with demo sessions over an illustrated
  desktop. If either looks different, retake it.
- `docs/strip.png` is made from the `--demo --strip` strip. If chips look different, retake it.
- `docs/taskbar.png` is the taskbar button with an amber count. If the badge or the bar changes, retake it.
- Commit and push only when the owner asks.
