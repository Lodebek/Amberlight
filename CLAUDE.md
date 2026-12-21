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
| `docs/` | README pictures |

## Build and try

```powershell
.\build.ps1                       # bin\Amberlight.exe, using the C# compiler that ships with Windows
.\bin\Amberlight.exe --demo       # made-up rows, no hooks, no data folder: safe beside an installed copy
.\install.ps1                     # build into %LOCALAPPDATA%\Amberlight, add hooks, register the browser helper
```

The compiler is .NET Framework's `csc.exe`, which stops at **C# 5**. No `?.`, no `$"..."`, no `nameof`, no
`out var`, no expression-bodied members, no auto-property initialisers, no tuples or pattern matching.

## How it fits together

Everything meets in `%LOCALAPPDATA%\Amberlight\status\*.json`: one small file per row. The app reads that folder
once a second (`Board.Scan`). Three things feed the list:

1. **Claude Code sessions.** The hook writes `{session, project, projectDir, entry, pid, state, detail, asks,
   carry, question, task, since, ts}`. `state` is `ready`, `working`, `needs` or `done`. `pid` is the `claude`
   process; when it is gone the app deletes the file. The table in the README maps hook events to states, and
   `install/settings.js` holds the same list.
2. **Browser chat tabs.** `extension/content.js` looks for a visible Stop button, `background.js` passes it to
   the helper, and the helper writes the same kind of file with `entry: "browser"`. A click on the row goes
   back the other way through a named pipe, `amberlight-browser-<helper pid>`.
3. **Antigravity.** No file. `ScanAntigravity` reads the end of
   `~/.gemini/antigravity/brain/<id>/.system_generated/logs/transcript.jsonl` when it changes.

`MatchWindows` then ties each row to a window: VS Code by the folder name in the window title, a terminal by
walking up from the `claude` process, Antigravity by the start of the conversation title. It also adds a row
for every VS Code window that no session has claimed.

There are two views of the same `sessions` list. The **strip** (`Strip`, a form docked to a screen edge) is the
default; the **list** (`Board`) is the older window. `Board.Scan` sorts the list (`BySlot`, which applies the
order saved in `order.txt`) and then calls `strip.Sync`. `Card` is the hover card. `Dock` wraps `SHAppBarMessage`
to reserve the edge. `RowKit` draws one full row, for both the list and the card. `Theme` holds the colours and
follows the Windows light/dark setting. `StripOptions` is the strip's saved place and switches (`SaveIni`). Menus
are built in `Board.BuildMenus`; a drag ends in `Board.Reorder`; `NextWaiting` serves the count click and
Ctrl+Alt+N; `CloseSession` posts `WM_CLOSE` to a window, or asks the browser helper to close a tab.

Labels on screen: `needs` is NEEDS YOU, `done` is YOUR TURN until looked at and IDLE after, `done` with `asks`
is NEEDS YOU until answered, `working` is WORKING, `ready` is READY.

Other files in the data folder: `board.ini` (window and strip place and options), `order.txt` (project names in
the order the owner dragged them, one per line), `seen.txt` (finished rows already
looked at), `board.log` (what each click did), `hook-errors.log`, `browser-host-errors.log`. Read the logs
first when a row misbehaves.

## Rules the design follows

These came from the owner using it all day. Do not trade them away for something tidier.

- **A row exists only for something a click can bring up right now, and every such thing has a row.**
- **Antigravity has exactly one row**, for the conversation on show in its window. It shows one at a time, so
  no other conversation could be reached by a click.
- **Every open VS Code window is listed**, and a session whose process is still running never expires,
  however long it has sat idle.
- **Each row says which app it is in** (VS Code, Terminal, or the browser's name).
- **A reply that ends on a question stays NEEDS YOU until the owner types an answer.** Having the window in
  front does not clear it; that is how questions got missed.
- **Missing a wait is worse than a false alarm.** The owner lost half an hour to an unseen question.
- State is read down a column of same-sized pills. Keep them the same size and place on every row of the list.
- **On the strip, amber means waiting and nothing else.** Green is working. Do not use either for decoration.
- **What a chip waits for is written on that chip and nowhere else.** A separate area at the end that repeated
  the newest question, with "+1" for the others, read as one more session and a riddle.
- **A chip must say which chat it is.** A browser tab is named after its site and two sessions of one project
  share a name, so those chips carry the start of the chat title, and keep it until two rows are full. Three
  chips that all say "Claude" sent the owner hovering over each one.
- **Too many chips for one row means a second row, before any title is dropped or name shortened.** The row count follows sessions
  coming and going, not their states: a change of rows moves the owner's windows, so `Strip.Relayout` keeps the
  same spare room whether or not anything waits, and wants a good deal more room to go back to one row than it
  took to leave it. The chip that starts the second row keeps doing so while that still fits (`Break`).
- **Chips keep a fixed order.** They are never sorted by urgency, because a chip that jumps is a chip you click
  by mistake. The owner can reorder them by hand; that order is saved.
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
  starting with `<`. They must not answer an open question (`carry`) or replace `task`.
- **Antigravity's transcript is undocumented and has changed once already** (2.39 to 2.41: several tools per
  reply, and a housekeeping tool, `update_focus`, that returns first). A prompt to allow a tool is not written
  anywhere; `Owed` infers it from tools that were asked for and have not come back after `ApproveMs`. When the
  row is wrong, look at the last few lines of the real transcript before changing anything.
- **The chat-site list lives in `extension/manifest.json`** (twice: host permissions and content script).
  `content.js` only gives each a name. Bump `version` when the extension changes; a loaded copy needs
  "reload" on the browser's extensions page.
- **The extension's id is fixed by `key` in its manifest**, and `install.ps1` names that id in
  `allowed_origins`. Change one and the helper stops answering.
- **WinForms `OnMouseMove` reports the real mouse buttons, not the message's.** A posted `WM_MOUSEMOVE` cannot
  fake a drag in a test.
- **A reserved strip moves the owner's windows.** Say so before running a test copy with `strippin=1` in its
  `board.ini`. When only the drawing matters, use `--demo --strip`, which reserves nothing.
- **Three literals must each appear exactly once in the source**, because the test and deploy copies swap them:
  `"Local\\Amberlight.Board"`, `const string RunName = "Amberlight";` and `LocalApplicationData), "Amberlight");`.
- **`--quit` and the second-launch signal take their names from the mutex name.** A test copy with a renamed
  mutex does not quit the installed one, and the installed one does not hear it.
- **If the process is killed, Windows takes the reserved edge back by itself** (measured on Windows 11 build
  26300). `--quit` is still the clean way, and what the installer uses.
- **Windows Snap needs the maximize box.** Do not turn it off.
- Working-tree files use CRLF. Keep them that way when editing by script.

## Testing without disturbing a running copy

The app takes its data folder, its mutex name and the Antigravity folder from three string literals near the
top of `Amberlight.cs`. A test copy is the same source with those swapped for a scratch folder, compiled to
another exe: it runs beside the installed one and can be fed made-up status files or transcripts. The hook
takes its folder from `%LOCALAPPDATA%`, so run it with that variable pointed at a scratch folder and pipe it
an event as JSON. Launching a test copy puts a window on the owner's screen: say so before doing it.

## Before committing

- The repo is public. No real project names, client names, conversation titles, file paths, machine names or
  addresses in code, comments, tests or docs. Make examples up.
- Status files, logs, `board.ini` and `seen.txt` hold the start of real prompts. They are git-ignored; keep
  it so.
- If behaviour changed, the README changed: the section for that feature, **Limits**, and **Privacy** if
  anything new is read or saved.
- `docs/screenshot.png` is the `--demo` board at 900 px wide. If rows look different, retake it.
- `docs/strip.png` is the `--demo --strip` strip, its left 2560 px (at 150% scaling). If chips look different, retake it.
- Commit and push only when the owner asks.
