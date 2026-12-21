# Amberlight

**A taskbar light for Claude Code. See at a glance which of your sessions are working and which are waiting on you.**

<img src="docs/taskbar.png" alt="Amberlight's taskbar button with an amber badge showing 3" height="72" align="right">

Running six or eight Claude Code sessions at once is great until you lose track of them. One finished ten minutes
ago, one has been sitting on a permission prompt, and you're tiling windows across a 4K screen trying to work out
which is which.

Amberlight puts a thin **strip** along the top or bottom edge of a screen, with one chip for every session:

- **Amber**, when a session is waiting on you: a permission prompt, a question, a plan to review, or a finished
  turn you have not looked at.
- **A green dot** while a session is working.
- A **count** at the left ("3 waiting"), and on each amber chip the start of what it is waiting for.
- A **Windows notification** the moment a session starts waiting. Click it to jump straight to that session.

**Click a chip to bring that session's VS Code or terminal window to the front.** Rest the mouse on a chip for the
full detail: the project, what it's doing, how long it's been in that state, and the chat title. The strip is
about 30 pixels tall (58 when the chips need a second row), and other windows stop short of it, so it takes very
little of the screen.
With the optional browser extension, your AI chat tabs (Claude, ChatGPT, Gemini, Grok and others) are on it too.
Conversations in Google's Antigravity are listed with nothing to set up.

There is also a fuller view, the list: one tall row per session. Open it from the menu ("Show the full list") or
by clicking Amberlight's taskbar button, which shows an amber badge with the count.

![The full list: seven sessions in VS Code, a terminal, Chrome and Antigravity: three waiting, three working, one idle](docs/screenshot.png)

> Not affiliated with or endorsed by Anthropic. Claude and Claude Code are trademarks of Anthropic.

## Install

You need Windows 10 or 11, [Claude Code](https://code.claude.com) (the VS Code extension or the CLI) and
[Node.js](https://nodejs.org). Nothing else: Amberlight compiles with the C# compiler built into Windows.

```powershell
git clone https://github.com/Lodebek/Amberlight.git
cd Amberlight
.\install.ps1 -StartWithWindows
```

Then right-click Amberlight's taskbar button and choose **Pin to taskbar**. The strip appears along the bottom of
your main screen.

Every open VS Code window gets a row straight away. A session that was already running says READY until it next
does something, so send each one any message to get its real state. A session already running in a terminal
appears when it next does something. New sessions show up as soon as they start.

If PowerShell refuses to run the script, use `powershell -ExecutionPolicy Bypass -File .\install.ps1 -StartWithWindows`.

To try it first without installing anything: `.\build.ps1`, then `.\bin\Amberlight.exe --demo` for the list, or
`.\bin\Amberlight.exe --demo --strip` for the strip, floating over the bottom of your main screen without
reserving any room.

Running the installer again, or the uninstaller, asks a running Amberlight to close cleanly first
(`Amberlight.exe --quit`), so the strip gives its room back before the new copy starts.

### AI chat tabs in your browser (optional)

Amberlight can also list your browser chats: green while a reply is being written, amber when it finishes in a tab
you aren't looking at. Clicking the row brings that browser window forward on that tab.

Sites: Claude, ChatGPT, Gemini, Grok (grok.com), Perplexity and Meta AI. Copilot, DeepSeek and Mistral are included
on a best guess: their pages could not be checked without an account, so tell us if a row stays on "ready".

After running the installer, in Chrome, Edge or Brave: open the extensions page (`chrome://extensions`), turn on
**Developer mode**, choose **Load unpacked** and pick `%LOCALAPPDATA%\Amberlight\extension`. Do this once in each
browser profile you chat in. Tabs that are already open show up straight away.

### Google Antigravity (nothing to install)

While Antigravity is open it has one row, named "Antigravity", for the conversation on show in its window: green
while the agent works, amber when it replies and hands back to you, when it asks you a question, or when it is
waiting for you to allow a tool. Antigravity
shows one conversation at a time, so that is the only one a click can bring up, and the only one listed. Open
another conversation and the row follows you. Clicking the row brings the Antigravity window forward.

### Questions wait until you answer

A reply that ends by asking you something ("Shall I push this to GitHub?") is not finished business. Its row says
NEEDS YOU, with the question on it, and stays amber until you type an answer in that session, even after you have
had its window in front. A finished reply that asks nothing turns grey once you have looked at it. Right-click a
row and choose "Mark as seen" to dismiss a question you do not mean to answer. This covers Claude Code sessions
and Antigravity, not browser tabs.

Every open VS Code window has a row (a chip on the strip), whether or not its session has reported anything yet, and each row names the
app it lives in (VS Code, Terminal, or the browser) beside the project name. The third line of a row is the start
of your latest request there.

### What the installer does

1. Builds `Amberlight.exe` into `%LOCALAPPDATA%\Amberlight` and copies the hook script next to it.
2. Backs up `~/.claude/settings.json`, then adds the hooks listed below. Your other settings are left alone, and
   running the installer again replaces its hooks rather than adding duplicates.
3. Copies the browser extension to `%LOCALAPPDATA%\Amberlight\extension` and registers its helper for Chrome, Edge
   and Brave under `HKCU\Software\<browser>\NativeMessagingHosts`. Nothing runs until you load the extension.
4. With `-StartWithWindows`, adds a sign-in entry under `HKCU\...\Run`. You can also toggle this from the app.
5. Starts Amberlight.

No admin rights needed. To remove everything: `.\uninstall.ps1`.

## The strip

The strip is the main view. It sits along the top or bottom edge of a screen, about 30 pixels tall, with every
session as a chip.

![The strip: a count and seven chips, three of them amber and saying what they wait for](docs/strip.png)

**A chip** shows the project name and how long the session has been in its state, in one unit: 31s, 12m, 3h, 2d.

**A chip whose name does not say which chat it is also shows the start of the chat's title.** That is every
browser tab, which is named after its site ("Claude", "Gemini"), and every session that shares its project name
with another.

**A chip that is waiting says why**, after its name: the question, the permission it wants, or for one that has
just finished, what it was about. The text gets whatever room its row has left over. When several chips wait, the
short texts are shown whole and the long ones share the rest evenly. With no room left the chip is amber with no
text, and resting the mouse on it shows the whole thing.

**Rows.** While the chips fit, there is one row. When they stop fitting, idle chips lose their age, and after that
the strip grows a second row (58 pixels in all) and the ages come back. Past two full rows the ages go again, then
the chat titles, then idle names are shortened, and past that the mouse wheel slides the chips along. It
goes back to one row when there is comfortably room, not the moment it would just fit, so it does not flip back
and forth. "A second row when the chips do not fit in one" in the menu turns the second row off.

| Chip | Means |
|---|---|
| Solid amber | NEEDS YOU |
| Amber outline | YOUR TURN: finished, not looked at yet |
| Green dot | Working |
| Plain | Idle or ready |

A chip that starts waiting pulses slowly for about seven seconds, then stays lit.

**The ends.** At the left is a grip, then a count: "3 waiting", "2 working" or "All idle". Click the count to go
to the session that has waited longest; each further click goes to the next.

**Click a chip** to jump to its window. **Rest the mouse on a chip** to see that session as the full list row
(name, app, state, time, title, and the question or latest request) in a card beside the strip.

**Reorder** by dragging a chip, along its row or to the other one. Sessions of the same project move together. Once you have dragged
anything, new projects join at the end, and the order is kept. "Put the sessions back in name order" in the menu
undoes it.

**Move the strip** by dragging the grip to the top or bottom edge of any screen. Whichever half of the screen the
mouse is in decides. The menu item "Put the strip on" lists the same choices.

**Right-click the strip** (or the icon by the clock) for the menu. The strip options:

- **Strip along a screen edge.** Off brings back the list window as the main view.
- **Put the strip on.** The top or bottom of each screen.
- **Other windows make room for the strip.** On by default. Windows reserves the edge, so maximized and snapped
  windows stop short of it. On the taskbar's edge, the strip stacks just inside the taskbar.
- **Hide the strip until the mouse reaches its edge.** The strip shrinks to a thin line, amber while something
  waits. It comes out when the mouse reaches that edge, and comes out by itself for a few seconds when a session
  starts waiting. It reserves no room.
- **Keep the strip on top.**
- **A second row when the chips do not fit in one.** On by default. Off keeps the strip to one row whatever
  happens: ages go, then chat titles, then names are shortened, and then the wheel slides them.
- **Ctrl+Alt+N goes to the next one waiting.** Off by default. A system-wide key.

While a full-screen app has that monitor, the strip gets out from in front of it. The strip never takes the
keyboard, so clicking it does not pull typing away from the window you were in.

Colours follow Windows: light or dark as "Windows mode" is set in Settings > Personalization > Colors, and the
accent colour for the drop marker when you drag. Amber and green keep their meaning in both. This applies to the
list window and the hover card too.

## Using it

- **Click a chip or a row** to jump to that session's window. A finished session stays amber ("YOUR TURN") until
  you've looked at it, then turns grey.
- **Right-click a chip or a row** for: Jump to its window, Mark as seen, Open project folder, a close item, and
  Remove from list. The close item says what it will close: "Close its VS Code window", "Close its terminal
  window", "Close Antigravity" or "Close tab". It asks the window to close the way its own X would, so the app
  still asks about unsaved work. A terminal window closes with all its tabs. A session that is still working asks
  first. Closing a browser tab needs the browser extension at version 1.2.0 or later: reload it on the browser's
  extensions page after updating.
- **Right-click the strip, the list's header, or the icon by the clock,** for: Show the full list, the strip
  options above, Put the sessions back in name order, Keep the list on top, Fit the list's height to sessions,
  Pop-up notifications, Start with Windows, Mark all finished as seen, Clear idle sessions, Open status folder, and
  Quit.
- **The list window.** The X button and the Esc key keep Amberlight running, so the strip and the badge keep
  working. Quit is in the right-click menu. With the strip turned off, the list is the main view and waits on the
  taskbar when closed.
- The list sizes itself to fit every session until you resize or snap it. It works with Windows Snap
  (Win+arrows, snap layouts, drag to an edge); once you set a height, the rows scroll if they don't all fit.
  Right-click and tick "Fit the list's height to sessions" to go back to automatic.

## How it works

Claude Code [hooks](https://code.claude.com/docs/en/hooks) run `amberlight-hook.js` when a session changes state.
The hook writes one small JSON file per session to `%LOCALAPPDATA%\Amberlight\status\`, and the app reads that
folder every second.

| Hook | Shows as |
|---|---|
| `UserPromptSubmit`, `PostToolUse`, `PostToolUseFailure` | working |
| `PermissionRequest`, `Notification` (permission prompt), `Elicitation`, `PreToolUse` for `AskUserQuestion` / `ExitPlanMode` | **needs you** |
| `Stop` | **your turn** (finished) |
| `SessionStart` | ready |
| `SessionEnd` | removed from the list |

The hooks run in the background (`async`), so they never slow Claude down. Each takes about 50 ms. `SessionEnd` is
the one exception: it runs in the foreground, so the row is gone before Claude exits.

VS Code sessions are matched to their window by the folder name in the window title. Terminal sessions are found by
walking up from the `claude` process to the window that hosts it (Windows Terminal or a classic console). If a
session's `claude` process goes away without saying goodbye, its row disappears on its own.

Browser tabs work the same way from the other side. The extension's content script watches each chat tab for the
Stop button these sites show while a reply is being written. It passes "busy" or "not busy" and the tab title to
`amberlight-browser-host.js`, a helper the browser starts (native messaging), which writes the same kind of status
file. When you click a row, the app asks that helper, and the extension switches to the tab.

Antigravity needs no hook. It appends each step of a conversation to
`~/.gemini/antigravity/brain/<id>/.system_generated/logs/transcript.jsonl` as the step finishes, and the app reads
the end of that file when it changes. The newest step decides the row: your request or a tool step means working,
a reply with nothing more to run means your turn, and a reply that asks a question means needs you. The title comes
from `~/.gemini/antigravity/annotations/<id>.pbtxt`. This layout is not documented by Google. It was worked out
from Antigravity 2.39 on Windows and checked again on 2.41, which began asking for several tools in one reply, so
a later version may change it again.

### Privacy

Nothing leaves your PC. Amberlight makes no network calls. The order you drag projects into is saved in
`order.txt`, which holds project folder names. Nothing new is read for the strip. To label each row, the hook saves the project folder,
the session's state, and the first 160 characters of your most recent prompt, in
`%LOCALAPPDATA%\Amberlight\status\`. When a session stops, the hook also looks at the end of its last reply (handed
to it by Claude Code, or read from the end of the session's transcript) to see whether it ends on a question, and
saves that question, up to 160 characters. Those files are deleted when a session ends. The browser extension runs only
on the chat sites listed in its `manifest.json`, and saves only the tab's title, whether a reply is being written,
and the label of the Stop button that showed it. It never reads the conversation.
For Antigravity the app reads the last 128 KB of each recent transcript, in memory only, and keeps the state, the
title and the first 160 characters of your latest request. It writes nothing to Antigravity's folders.

## Limits

- The strip goes on the top or bottom edge only, not the sides. Dragging it picks the top or bottom half of a
  screen; there is no free placement.
- The strip cannot sit inside the Windows taskbar itself. Windows 11 has no supported way to do that.
- With more chips than two rows hold, idle names are shortened first, then the mouse
  wheel slides the chips along. An arrow at each end shows there are more, amber if one of those is waiting.
- When the strip gains or loses its second row, windows on that screen move by one row's height.
- A waiting chip shows only as much of its text as its row has room for. The card has all of it.
- Reordering is by project, so two sessions of one project cannot be separated.
- Beside a taskbar set to hide itself automatically, a strip that reserves room is untested.
- Several sessions in one Windows Terminal window, as tabs: clicking brings up the window, not the right tab.
- Two VS Code windows open on folders with the same name: clicking goes to the first one.
- A VS Code window gets a row whether or not Claude Code is in use in it. One without a session stays on READY.
- After you approve a permission prompt, the row stays amber until that tool finishes running, because Claude Code
  has no hook for the moment you approve.
- The test for a question is the last 600 characters of the reply, code and links left out, containing a "?".
  A question asked earlier in a long reply is missed, and a closing "Anything else?" counts as one.
- Browser tabs show working and finished only, not "needs you". A tab the browser has put to sleep to save memory
  drops off the list until you open it again.
- Antigravity: only the conversation on show is listed. One still running in the background has no row until you
  open it. The app tells which one is on show from the window title, which Antigravity cuts to 25 characters: if
  two titles start the same way it takes the one opened last, and for a conversation with no name yet it takes the
  newest unnamed one.
  A prompt to allow a tool (write a file, run a command) is not in the transcript. The app goes by the silence:
  when the agent has asked for a tool and no step has come of it for 10 seconds (90 for web and image tools), the
  row turns to NEEDS YOU, "Waiting for you to allow write_file". A reply can ask for several tools at once: the
  app counts the steps that came back, and if some are still owed after the same silence the row says "Waiting
  for you to allow a tool (4 of 5 not started)". A tool that is just slow to start looks the same until its step
  arrives.
  An agent you stop part-way stays green until nothing has been written for 15 minutes, then turns grey.

## Files

| Path | What |
|---|---|
| `src/Amberlight.cs` | The app (one file, C# 5, WinForms) |
| `hook/amberlight-hook.js` | The Claude Code hook |
| `extension/` | The browser extension for AI chat tabs (Chrome, Edge, Brave) |
| `hook/amberlight-browser-host.js` | The helper the extension talks to |
| `install/settings.js` | Adds and removes the hooks in your Claude Code settings |
| `build.ps1`, `install.ps1`, `uninstall.ps1` | Build, install, remove |
| `docs/` | The two pictures in this README |
| `CLAUDE.md` | Notes for working on the code with Claude Code |

Amberlight's own data is in `%LOCALAPPDATA%\Amberlight`: `status\` (one file per session), `board.ini` (where the
strip and the list sit, and their options), `order.txt` (the order you dragged projects into), `seen.txt`, and the
logs.

## License

[MIT](LICENSE)

## About

Built by [John Van Straalen](https://www.linkedin.com/in/john-van-straalen-6b16b65/) at
[Lodebek Computer Services LLC](https://lodebek.com). Twenty-five years shipping software: two decades in QA,
product management since 2020, and AI delivery for paying clients since 2024.

Want a tool like this built for your team? Get in touch at [lodebek.com](https://lodebek.com).

See also [Warden](https://github.com/Lodebek/Warden), a tray app that spots Windows problems and hands
them to Claude Code with the diagnosis already started.
