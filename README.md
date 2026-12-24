# Amberlight

**A taskbar for your AI sessions.**

![A Windows desktop with two windows open and the Amberlight taskbar along the bottom edge. It says "2 needs you · 1 failed · 1 new · 2 working" and lists seven sessions, each with its state and how long it has been in it. The mouse rests on mobile-app, and a card above the taskbar shows its question: "Should the sync queue survive a sign-out?"](docs/desktop.png)

Amberlight is a small Windows app that shows every AI coding session you have open, which ones are working, and
which ones are waiting on you. Click a session to go to its window.

[DashLamp](https://github.com/Lodebek/dashlamp) puts the same sessions on every other screen you own.

## Why

Running six or eight Claude Code sessions at once is great until you lose track of them. One finished ten minutes
ago, one has been sitting on a permission prompt, and you're tiling windows across a 4K screen trying to work out
which is which.

Amberlight keeps them all in view. Its taskbar is a thin bar along the top or bottom edge of a screen, separate
from the Windows one. It names every session, says what state each is in and for how long, and when a session
is waiting on you, it says why.

- **Amber, NEEDS YOU:** a permission prompt, a question, or a plan to review.
- **Red, FAILED:** the turn ended on an API error and you have not read it.
- **Blue, NEW:** a turn finished and you have not read the result.
- **Green, WORKING:** it is running (also while it waits on a background subagent or workflow).
- **Gray, IDLE:** finished and read, or nothing sent yet.

What it lists:

- **Claude Code sessions** in VS Code and in a terminal, and every open VS Code window.
- **AI chat tabs in your browser** (Claude, ChatGPT, Gemini, Grok and others), with the optional extension.
- **Google Antigravity**, with nothing to set up.
- **Sessions on your other PCs**, when another program feeds them in.

What you do with it:

- **Click a session** to bring its VS Code or terminal window to the front, or its browser tab.
- **Rest the mouse on a session** for the full detail: the project, the app it is in, its state and since when,
  the chat title, and the question or your latest request.
- **Read the summary** at the left of the taskbar ("1 needs you · 3 new"). It is always there. Click it to go to
  the session that has waited longest.
- **Get a Windows notification and a taskbar flash** when a session needs you or fails, unless you are looking
  at it. New results are quiet: color and counts only. Click a notification to jump to that session.

The Amberlight taskbar is about 30 pixels tall (58 when the sessions need a second row), and other windows stop
short of it, so it takes very little of the screen.

There is also a fuller view, the **list**: one tall row per session. Open it from the menu ("Show the full list")
or by clicking Amberlight's button on the Windows taskbar, which shows a badge with how many are waiting, in the
color of the most urgent state.

In the picture at the top, the taskbar and the card are drawn by the app itself, with made-up sessions. The desktop
behind them is an illustration.

> Not affiliated with or endorsed by Anthropic. Claude and Claude Code are trademarks of Anthropic.

## Contents

- [Why](#why)
- [Install](#install)
- [States](#states)
- [The Amberlight taskbar](#the-amberlight-taskbar)
- [The list](#the-list)
- [Clicks and menus](#clicks-and-menus)
- [Unread results, and what reads them](#unread-results-and-what-reads-them)
- [Notifications](#notifications)
- [The Windows taskbar button and the icon by the clock](#the-windows-taskbar-button-and-the-icon-by-the-clock)
- [Sessions on your other PCs](#sessions-on-your-other-pcs)
- [AI chat tabs in your browser](#ai-chat-tabs-in-your-browser)
- [Google Antigravity](#google-antigravity)
- [How it works](#how-it-works)
- [Privacy](#privacy)
- [Limits](#limits)
- [Files](#files)

## Install

You need Windows 10 or 11, [Claude Code](https://code.claude.com) (the VS Code extension or the CLI) and
[Node.js](https://nodejs.org). Nothing else: Amberlight compiles with the C# compiler built into Windows.

```powershell
git clone https://github.com/Lodebek/Amberlight.git
cd Amberlight
.\install.ps1 -StartWithWindows
```

Then right-click Amberlight's button on the Windows taskbar and choose **Pin to taskbar**. Amberlight's own
taskbar appears along the bottom of your main screen.

Every open VS Code window gets a row straight away. A session that was already running says IDLE until it next
does something, so send each one any message to get its real state. A session already running in a terminal
appears when it next does something. New sessions show up as soon as they start.

If PowerShell refuses to run the script, use `powershell -ExecutionPolicy Bypass -File .\install.ps1 -StartWithWindows`.

To try it first without installing anything: `.\build.ps1`, then `.\bin\Amberlight.exe --demo` for the list, or
`.\bin\Amberlight.exe --demo --strip` for the taskbar, floating over the bottom of your main screen without
reserving any room. The demo shows ten made-up sessions. Clicking them jumps nowhere and nothing is saved.

Browser chat tabs need one more step: see [AI chat tabs in your browser](#ai-chat-tabs-in-your-browser).
Antigravity needs none.

### What the installer does

1. Asks a running Amberlight to close cleanly (`Amberlight.exe --quit`), so its taskbar gives its room back, and
   force-stops whatever is left.
2. Builds `Amberlight.exe` into `%LOCALAPPDATA%\Amberlight` and copies the hook script next to it.
3. Backs up `~/.claude/settings.json` (as `settings.json.bak-amberlight-<date>-<time>`), then adds the hooks
   listed under [How it works](#how-it-works). Your other settings are left alone, and running the installer
   again replaces its hooks rather than adding duplicates. If the file is not valid JSON it is left alone and the
   install stops.
4. Copies the browser extension to `%LOCALAPPDATA%\Amberlight\extension`, writes the helper it talks to
   (`amberlight-browser-host.js`, a `.bat` that starts it, and `com.lodebek.amberlight.json`), and registers that
   helper under `HKCU\Software\<browser>\NativeMessagingHosts` for each of Chrome, Edge and Brave that is
   installed. Nothing runs until you load the extension.
5. With `-StartWithWindows`, adds a sign-in entry under `HKCU\Software\Microsoft\Windows\CurrentVersion\Run`. You
   can also toggle this from the app ("Start with Windows").
6. Starts Amberlight.

No admin rights needed. Run it again to update.

### Removing it

`.\uninstall.ps1` closes Amberlight the same way, takes its hooks out of your Claude Code settings (after a
backup), removes the sign-in entry and the helper's registry entries, stops any running helper, and deletes
`%LOCALAPPDATA%\Amberlight` with everything in it. Two things are left for you: unpin the taskbar icon, and
remove "Amberlight for browser chats" on the browser's extensions page if you loaded it. If Node.js is no longer
installed, the uninstaller says so and you take the hooks that mention `amberlight-hook.js` out of
`~/.claude/settings.json` by hand.

### Command line

| Switch | What it does |
|---|---|
| (none) | Starts Amberlight. If it is already running, the running copy's list comes forward instead |
| `--min` | Starts with the list minimized. The sign-in entry uses it. With the Amberlight taskbar on, the list starts minimized anyway |
| `--demo` | Shows ten made-up sessions as the list. No hooks, no data folder, no icon by the clock, nothing saved |
| `--demo --strip` | The same sessions on the Amberlight taskbar, at the bottom of the main screen, reserving no room |
| `--quit` | Asks every running copy of this build to close, a demo included. The taskbar gives its room back first |
| `--home <folder>` | Runs on a scratch data folder instead of the real one, for tests and pictures. Such a copy runs beside the installed one, matches no windows, reads no Antigravity, reserves no room and shows no icon by the clock |
| `--light`, `--dark` | Force light or dark colors, whatever Windows is set to |
| `--make-icon <file>` | Writes the app icon to a file and exits. `build.ps1` uses it |

## States

A row is always in one of five states. The colors mean the same everywhere: the Amberlight taskbar, the list, the summary,
the badge on the Windows taskbar and the icon by the clock.

| Label | Color | Starts when | Ends when |
|---|---|---|---|
| **NEEDS YOU** | Amber | A permission prompt, a question the session puts to you, a plan to review, a request for input, or a Claude Code notification. Also a reply that ends by asking you something | The session moves on: the tool you allowed finishes, or the turn ends. A reply that ended on a question ends only when you type an answer in that session |
| **FAILED** | Red | The turn ended on an API error | You read it (then IDLE), or you send a new prompt (then WORKING) |
| **NEW** | Blue | The turn finished | You read it (then IDLE), or you send a new prompt (then WORKING) |
| **WORKING** | Green | You sent a prompt, or a tool ran. Also a turn that ended while a background subagent, monitor or workflow was still running | The turn finishes or fails, or it needs you |
| **IDLE** | Gray | A result you have read. A session that has started and been sent nothing. A VS Code window whose session has not reported yet | The next prompt |

NEEDS YOU, FAILED and NEW are the three **lit** states. They are the ones the summary counts first, the ones a
click on the summary goes to, and the ones that pulse on the taskbar when they begin.

- **A reply that ends by asking you something** ("Shall I push this to GitHub?") is NEEDS YOU, with the question
  on it, and stays so until you type an answer in that session. Reading it, and Mark read, do not clear it. This
  covers Claude Code sessions and Antigravity, not browser tabs.
- **What counts as reading** a NEW or FAILED row is in
  [Unread results, and what reads them](#unread-results-and-what-reads-them). In short: opening it.
- **The summary** counts the states in that order: "1 needs you · 1 failed · 3 new · 2 working". States with
  none are left out. With nothing to count it says "All idle", and with no rows "No sessions" ("No sessions yet"
  on the list). It is written in the color of the most urgent state on the list.
- **Each row says why and since when**, beside its state: "Asked · 5 min ago", "Failed · 25 min ago",
  "Finished · 2 h ago", "Running · 12 min", "Background job · 12 min", "Idle · 5 h ago". Under a minute it says
  "just now" (or "under a minute" for one that is running). A row that has never run says nothing there.
- **Colors follow Windows:** light or dark as "Windows mode" is set in Settings > Personalization > Colors, and
  the accent color for the drop marker when you drag. Amber, red, blue and green keep their meaning in both.
  Text in those colors is darkened on a light background so it stays readable. This applies to the taskbar, the
  list and the hover card, and they follow a change while Amberlight runs.

## The Amberlight taskbar

The taskbar is the main view. It sits along the top or bottom edge of a screen and shows every session. It is
30 pixels tall at 100% display scaling (45 at 150%). In this README, "the taskbar" is Amberlight's, and the one that
comes with Windows is "the Windows taskbar".

![The Amberlight taskbar in light mode, shown in three pieces: the summary "2 needs you · 1 failed · 2 new · 3 working", then ten sessions. Antigravity, billing-service and firmware are working, with a green dot. api-gateway and mobile-app are solid amber and say NEEDS YOU. docs-site and Gemini are outlined in blue and say NEW. export-job is solid red and says FAILED. legacy-importer and scratch-pad are plain](docs/strip.png)

The picture is one taskbar, cut into three pieces to fit the page.

**Each session** shows its project name, its state in words, and how long it has been in that state, in one
unit: 31s, 12m, 3h, 2d.

| Looks like | Means |
|---|---|
| Solid amber | NEEDS YOU |
| Solid red | FAILED |
| Blue outline | NEW: finished, not read yet |
| Green dot | WORKING |
| Plain | IDLE |

**When the name does not say which chat it is, the start of the chat's title is shown too.** That is every
browser tab, which is named after its site ("Claude", "Gemini"), and every session that shares its project name
with another. With no title yet, it shows the start of your latest request instead.

**A lit session says why**, after its name: the question, the permission it wants, the error, or for one that has
just finished, what it was about. The text gets whatever room its row has left over. When several sessions are lit,
the short texts are shown whole and the long ones share the rest evenly. With no room left, the session keeps its
color with no text, and resting the mouse on it shows the whole thing.

**Rows.** While the sessions fit, there is one row. When they stop fitting, idle sessions lose their age and the word
IDLE, and after that the taskbar grows a second row (58 pixels in all, 87 at 150%) and those come back. Past two
full rows they go again, then the chat titles, then idle names are shortened, and past that the mouse wheel
slides the sessions along. A session that is lit or working always keeps its state word and its age. The taskbar goes
back to one row when there is comfortably room, not the moment it would just fit, so it does not flip back and
forth. "A second row when the sessions do not fit in one" in the menu turns the second row off.

**Order.** Sessions keep your own order and never move on their own. Until you drag one they are in name order.
"Order sessions by urgency (needs you first)" in the menu (off by default, and it orders the list too) puts
needs you first, then failed, then new (each longest-waiting first), then working, then idle.

**The pulse.** A session that starts to need you, fails, or finishes pulses slowly for seven seconds, then stays
lit. If it is out of sight because the wheel has slid the sessions along, the taskbar slides to it. Nothing pulses
for what was already lit when Amberlight started.

**The left end.** First comes a grip, then the summary. Click the summary to go to the session that has waited
longest: those that need you first, then failed, then new. Each further click goes to the next, and round again.

**Click a session** to jump to its window. **Rest the mouse on a session** for about half a second to see it
as the full list row (name, app, state, time, title, and the question or latest request) in a card beside the
taskbar. Once the card is up it follows the mouse from session to session.

**Reorder** by dragging a session, along its row or to the other one. Sessions of the same project move together.
Once you have dragged anything, new projects join at the end, and the order is kept. "Put the sessions back in
name order" in the menu undoes it.

**Move the taskbar** by dragging the grip to the top or bottom edge of any screen. Whichever half of the screen the
mouse is in decides. The menu item "Put the taskbar on" lists the same choices. If that screen is unplugged the
taskbar goes to the main screen, and back when the screen returns.

**Right-click the taskbar** (or the icon by the clock) for the menu. These items are about the taskbar:

- **Taskbar along a screen edge.** Turns the Amberlight taskbar on or off. Off brings back the list window as the main
  view.
- **Put the taskbar on.** The top or bottom of each screen.
- **Other windows make room for the taskbar.** On by default. Windows reserves the edge, so maximized and snapped
  windows stop short of it. On the same edge as the Windows taskbar, Amberlight's sits just inside it. With this
  off, it floats over whatever is at that edge.
- **Hide the taskbar until the mouse reaches its edge.** The taskbar shrinks to a thin line: amber, red or blue for
  the most urgent lit state, gray when nothing is lit. It comes out when the mouse reaches that edge and goes
  back half a second after the mouse leaves. It comes out by itself for seven seconds when a session starts to
  need you or fails, not for a new result. It reserves no room, and it is always on top. Turning this on turns
  "Other windows make room for the taskbar" off, and the other way round.
- **Keep the taskbar on top.** On by default.
- **A second row when the sessions do not fit in one.** On by default. Off keeps the taskbar to one row whatever
  happens: ages go, then chat titles, then names are shortened, and then the wheel slides them.
- **Ctrl+Alt+N goes to the next one waiting.** Off by default. A system-wide key that does what a click on the
  summary does. If another program already has that key, Amberlight says so and leaves the option off.

While a full-screen app has that monitor, a taskbar that reserves its edge gets out from in front of it. The
Amberlight taskbar never takes the keyboard, so clicking it does not pull typing away from the window you were in. It
has no button on the Windows taskbar and is not in Alt+Tab. It puts itself back on its edge after Explorer restarts,
the monitors change, or the PC wakes from sleep.

## The list

The list is the fuller view: one tall row per session, in the same order as on the taskbar.

![The list: ten made-up sessions in VS Code, a terminal, Chrome and Antigravity under the summary "2 needs you · 1 failed · 2 new · 3 working". Two need you, one failed, two are new, three are working and two are idle](docs/screenshot.png)

Open it with "Show the full list" in the menu, by clicking Amberlight's button on the Windows taskbar, by left-clicking the icon
by the clock, or by starting Amberlight again.

**A row** has a stripe in its state's color at the left, and three lines:

1. The project name, and beside it the app the session lives in: VS Code, Terminal, the browser's name, or
   `remote · <PC name>`. An Antigravity row has no app label, since its name says it.
2. The chat title, or with no title yet, the start of your latest request. On a row that waits on a permission
   or a prompt, the reason comes first ("Wants to use Bash"). A row whose window could not be found says
   "window not found" here.
3. The start of your latest request there, up to 160 characters, when the line above holds the title. On a row
   whose reply ended on a question, the question takes this line. On a failed row, the error does.

At the right is the state, as a pill of the same size and in the same place on every row, so one look down the
column reads them all. Beside it is why and since when. A lit row has a faint tint of its color.

**The header** shows the summary, and at the right "click a row to jump to it", or "scroll to see all 12" when
the rows do not all fit. The mouse wheel scrolls them.

**Closing it.** The X button and the Esc key keep Amberlight running, so the taskbar and the badge keep working.
Quit is in the right-click menu. With Amberlight's taskbar turned off, the list is the main view and waits on
the Windows taskbar when closed.

**Size.** The list sizes itself to fit every session, up to nine tenths of the screen's work area, until you
resize or snap it. It works with Windows Snap (Win+arrows, snap layouts, drag to an edge). Once you set a
height, the rows scroll if they don't all fit. Right-click and tick "Fit the list's height to sessions" to go
back to automatic. "Keep the list on top" is in the same menu.

## Clicks and menus

**Click a session**, on the taskbar or in the list, to jump to that session's window. That also reads its result: see
[Unread results](#unread-results-and-what-reads-them). For a VS Code session whose window could not be found by
its title, the click asks VS Code to focus or open that project folder (`code <folder>`).

**Right-click a session** for its menu:

| Item | What it does |
|---|---|
| Jump to its window | The same as a click. On a row from another PC it reads "Open on DashLamp" |
| Mark read | Reads a NEW or FAILED row. Grayed out on any other |
| Mark unread | Puts a read result back to NEW or FAILED. It is not read again until you have looked away from that window and back |
| Mute notifications for this session | No toast and no flash for this one. It still lights up and pulses |
| Watch this one (toast when it next finishes) | A toast when its next turn finishes or fails, then the watch ends |
| Open project folder | Opens the folder in Explorer |
| Close its VS Code window, Close its terminal window, Close Antigravity, Close tab | The item says what it will close. With nothing to close it reads "Close its window" and is grayed out |
| Remove from list | Takes the row off the list |

- **Closing** asks the window to close the way its own X would, so the app still asks about unsaved work. A
  terminal window closes with all its tabs. If a session in that window is still working, Amberlight asks first
  ("api-gateway is still working. Close anyway?"). Closing a browser tab needs the browser extension at version
  1.2.0 or later: reload it on the browser's extensions page after updating.
- **Remove from list** deletes the row's status file. The row comes back when the session next does something,
  and a VS Code window that is still open gets a row again at the next scan. An Antigravity row stays away until
  the conversation moves again.

**Right-click the grip, the summary or an empty spot on the taskbar, the list's header, or the icon by the clock** for
the main menu. In it, "the taskbar" is Amberlight's:

| Item | Default | What it does |
|---|---|---|
| Show the full list | | Opens the list window |
| Taskbar along a screen edge | On | Off makes the list the main view |
| Put the taskbar on | Bottom of the main screen | The top or bottom of each screen |
| Other windows make room for the taskbar | On | See [The Amberlight taskbar](#the-amberlight-taskbar) |
| Hide the taskbar until the mouse reaches its edge | Off | See [The Amberlight taskbar](#the-amberlight-taskbar) |
| Keep the taskbar on top | On | |
| A second row when the sessions do not fit in one | On | |
| Put the sessions back in name order | | Forgets the order you dragged. Grayed out until you have dragged something |
| Ctrl+Alt+N goes to the next one waiting | Off | A system-wide key |
| Keep the list on top | Off | |
| Fit the list's height to sessions | On | |
| Order sessions by urgency (needs you first) | Off | Orders the taskbar and the list by state |
| Show sessions from my other PCs | On | See [Sessions on your other PCs](#sessions-on-your-other-pcs) |
| Toast and taskbar flash when one needs you or fails | On | See [Notifications](#notifications) |
| Count new results on the taskbar badge | On | Off, new results stay blue but are not counted on the badge |
| Quiet hours (no toast, no flash) | Off | Off, 22:00 to 07:00, 21:00 to 08:00, 23:00 to 06:00 or 00:00 to 08:00 |
| Start with Windows | As installed | Adds or removes the sign-in entry |
| Mark all read | | Reads every NEW and FAILED row. A question that is waiting is not touched |
| Clear idle sessions | | Removes every IDLE row, as "Remove from list" would. Rows from other PCs stay |
| Open status folder | | Opens `%LOCALAPPDATA%\Amberlight\status` in Explorer |
| Quit Amberlight | | Closes it, and the taskbar gives its room back |

## Unread results, and what reads them

A turn that finishes is **NEW** (or **FAILED**) from that moment, and stays so across restarts of Amberlight, of
your PC, and of the session itself (a resume or a reload does not erase it). Only these read it:

1. You send that session a new prompt.
2. **You click it** on the taskbar or in the list (or click the summary, or its notification) and Amberlight opens its window or tab. It is
   read at once. A click that finds nothing to open does not read it.
3. **You bring its window or tab forward yourself**, and it stays in front for 3 seconds. It takes 15 seconds when
   the window was already in front as the turn ended (counted from the finish), and when several sessions share
   the window, since being in front then says less. Either way you have to be at the keyboard: if you were
   away, it is read at your first key press or mouse move, provided the window is still in front.
4. **Mark read** on its row (right-click), or **Mark all read** in the menu.
5. Another program asks for it through the `marks\` folder: see [How it works](#how-it-works).

Mark unread puts a read result back. It is not
read again until you click it, or have looked away from that window and back. Nothing reads a result because time passed.

A reply that ends by asking you something is not a result to read. It is NEEDS YOU until you type an answer in
that session.

Rows from other PCs do not follow these rules. Whether one is read is said by the files that feed them in.

## Notifications

There are two levels.

- **Level 1, needs you and failed:** a Windows toast and a flash of Amberlight's button on the Windows taskbar.
- **Level 2, new results:** no sound and no toast, only the blue color, the summary and the badge.

Working and idle say nothing.

- **One per event,** never repeated on a later scan. A question is one event for as long as it stays open. A
  finish is one event per finish.
- **Not when you are looking at it.** There is no toast for a session whose window is in front.
- **The toast** names the project and what happened ("api-gateway needs you", "export-job failed"), with the
  reason and the chat title under it. Click it to jump to that session. When several sessions alert in the same
  second there is one toast that names them all, and a click on it opens the list.
- **The flash** stops when nothing needs you or has failed any more.
- **Mute notifications for this session** (row menu) stops both for one session.
- **Watch this one (toast when it next finishes)** (row menu) gives one session's next finish or failure a toast,
  muted or not. The watch then ends, whether or not the toast could be shown.
- **Toast and taskbar flash when one needs you or fails** (main menu) turns level 1 off altogether, watched
  sessions included.
- **Quiet hours (no toast, no flash)** silences level 1 between two times of day, by the PC's clock. What
  happened in quiet hours is not announced afterwards.
- **Mute, quiet hours and the level 1 switch stop the toast and the flash only.** The session still changes color
  and pulses, and a hidden taskbar still comes out.
- **Nothing is announced for what was already waiting when Amberlight started.** The colors and counts show it.
- **Sessions on other PCs** alert in the same way.

## The Windows taskbar button and the icon by the clock

<img src="docs/taskbar.png" alt="Amberlight's button on the Windows taskbar, with an amber badge showing 3" height="72" align="right">

Both carry the same round badge.

- **Its color** is that of the most urgent state: amber if anything needs you, else red if anything failed,
  else blue if there are new results, else green if anything is working. With all idle, the Windows taskbar button has
  no badge and the icon by the clock is a gray dot.
- **Its number** is how many need you, failed or are new, taken together. With none of those it is how many are
  working. Over nine it says "9+". With "Count new results on the taskbar badge" off, new results are left out
  of the color and the number.
- **The Windows taskbar button** also shows a bar: yellow if anything needs you, else red if anything failed, else green
  while any session works. Its tooltip, and the tooltip of the icon by the clock, is the summary.
- **Click that button, or left-click the icon by the clock,** to open the list. Right-click the icon for
  the main menu.

The list's title reads "Amberlight (1 needs you · 3 new)" while anything is lit.

## Sessions on your other PCs

Amberlight can show sessions that run on your other PCs beside the local ones. It does not find them itself.
Another program on this PC writes them as small files into `remote\` in Amberlight's data folder, and Amberlight
reads them at each scan. That program is [DashLamp](https://github.com/Lodebek/dashlamp), which is separate and not part of this repo. Without it the
folder stays empty and Amberlight shows local sessions only. This section says only what Amberlight does with the
files.

- **They look like local sessions:** the same look on the taskbar and in the list, the same states and colors, with a
  `remote · <PC name>` tag where a local row names its app. They are counted in the same summary and on the same
  badge, and they alert in the same way.
- **They come after the local ones,** ordered by PC name, then project. Dragging does not move them. With
  "Order sessions by urgency (needs you first)" on, they are ordered by state together with the local ones.
- **A click opens that session's page in your browser** instead of a window. The row menu calls this
  "Open on DashLamp". The address comes from the file, and it is opened only if it starts with `https://`, or
  points at this PC as `http://localhost`. A row with no usable address does nothing when clicked.
- **Read and unread come from the files,** not from `seen.txt`. Clicking one, or having its page in front, does not mark it read here.
  Mark read and Mark unread on such a row go out as a request file in `remote-marks\` for that other program to
  pick up. The row changes when the file in `remote\` does. A request nobody has picked up after 10 minutes is
  deleted.
- **If the other program has stopped, they all disappear,** since their state is then unknown. It says it is
  alive by writing the time into `remote\alive.txt`. When that time is more than two minutes old, or the file
  is missing, no remote rows are shown.
- **"Show sessions from my other PCs"** in the menu turns them off.
- **Mute and Watch work on them.** Open project folder, the close item and Remove from list do not, and
  "Clear idle sessions" leaves them alone.
- **Everything in those files is treated as untrusted text:** cut to length, control characters taken out, never
  run. Amberlight never writes into `remote\`.

What Amberlight accepts in `remote\`:

- **`alive.txt`:** one number, the time in seconds since 1970 (UTC), in at most 64 bytes. It counts as alive
  while that time is within 120 seconds of now, in either direction.
- **`*.json`:** one file per session, at most 4,096 bytes each. At most 60 files are read, in name order. A file
  that is too big, is not a JSON object, or fails any check below is ignored whole.

| Field | Rule |
|---|---|
| `session` | Required. 1 to 80 characters from letters, digits and `_ . : -`. If two files name the same session, the one with the newer `ts` is used |
| `state` | Required. `needs`, `failed`, `done`, `working` or `ready` |
| `app` | Required. `claude-code`, `antigravity` or `browser`. It is checked and not shown |
| `since`, `ts` | Required, in seconds since 1970, above zero. A time in the future is taken as now |
| `unread` | `true` makes a `done` row NEW and a `failed` row FAILED. Otherwise they are IDLE |
| `pc` | The PC's name, cut to 40 characters. "other PC" when empty |
| `project` | The row's name, cut to 60 characters. "(untitled)" when empty |
| `detail` | Cut to 160 characters. On a `needs` or `failed` row it is the reason. On any other it is shown as what the session is about |
| `url` | The page a click opens. At most 2,000 characters, `https://` or `http://localhost`, with no user name in it. Otherwise the row is kept with no address |

A request in `remote-marks\` is one file named `m-<number>-<six characters>.txt`, written under a `.tmp` name and
renamed. It holds one line: `read <session> <ts>` or `unread <session> <ts>`, with the `session` and `ts` (in
seconds) from that row's file.

## AI chat tabs in your browser

This part is optional. With the extension loaded, Amberlight also lists your browser chats: green while a reply
is being written, blue when it finishes and you have not read it. Clicking the row brings that browser window
forward on that tab. The row is named after the site and labeled with the browser, and its second line is the
chat's title.

Sites: Claude, ChatGPT, Gemini, Grok (grok.com), Perplexity and Meta AI. Copilot, DeepSeek and Mistral are included
on a best guess: their pages could not be checked without an account, so tell us if a row stays on IDLE while a
reply is being written.

After running the installer, in Chrome, Edge or Brave: open the extensions page (`chrome://extensions`), turn on
**Developer mode**, choose **Load unpacked** and pick `%LOCALAPPDATA%\Amberlight\extension`. Do this once in each
browser profile you chat in. Tabs that are already open show up straight away.

The extension is at version 1.2.0. After an update of Amberlight, press reload on the extensions page in each
profile to get the new copy.

A tab is IDLE until it first writes a reply while Amberlight's helper is watching. A finished reply is read in
the same ways as any other result. "In front" means the browser window in front shows that tab, which Amberlight
tells from the window's title.

## Google Antigravity

Nothing to install. While Antigravity is open it has one row, named "Antigravity", for the conversation on show
in its window: green while the agent works, blue when it replies and hands back to you, amber when it asks you a
question, or when it is waiting for you to allow a tool. The row's second line is the conversation's title.
Before Antigravity has named it, that line is your request, or "Untitled conversation".

Antigravity shows one conversation at a time, so that is the only one a click can bring up, and the only one
listed. Open another conversation and the row follows you. Clicking the row brings the Antigravity window
forward. "Close Antigravity" in the row's menu asks that window to close, with every conversation in it.

## How it works

Everything meets in `%LOCALAPPDATA%\Amberlight\status\`: one small JSON file per row. The app reads that folder
once a second. Claude Code sessions and browser tabs each write files there. Antigravity and the sessions of
other PCs are read from elsewhere and write nothing there.

### Claude Code sessions

Claude Code [hooks](https://code.claude.com/docs/en/hooks) run `amberlight-hook.js` when a session changes state.
The hook writes that session's file.

| Hook | Shows as | Text on the row |
|---|---|---|
| `SessionStart` | idle. A turn that had finished or failed is kept as it was | |
| `UserPromptSubmit` | working | The first 160 characters of the prompt become the row's latest request |
| `PostToolUse`, `PostToolUseFailure` | working | |
| `PreToolUse` for `AskUserQuestion` | **needs you** | "Has a question for you" |
| `PreToolUse` for `ExitPlanMode` | **needs you** | "Plan ready for your review" |
| `PermissionRequest` | **needs you** | "Wants to use Bash" (the tool's name) |
| `Elicitation` | **needs you** | "Needs your input" |
| `Notification` | **needs you** | The notification's message |
| `Stop` | **new** (finished, unread), or **needs you** if the reply ends on a question, or working if a subagent, monitor or workflow is still running | The question |
| `StopFailure` (the turn ended on an API error) | **failed** | "API error: rate limit" (the error's name) |
| `SessionEnd` | removed from the list. A turn that had finished or failed is parked for a resume | |

`install/settings.js` holds the same list of eleven events.

- **Notifications that are ignored:** the types `idle_prompt`, `auth_success` and `agent_completed`, and any
  message that says "waiting for your input". They repeat what `Stop` already said, or need nothing from you.
- **The question test.** When a session stops, the hook looks at the end of its last reply. Claude Code hands it
  the reply, and failing that the hook reads it from the last 256 KB of the session's transcript. Code and links
  are left out. If the last 600 characters hold a "?", the sentence that ends there is the question, cut to 160
  characters.
- **A prompt is not always you typing.** A prompt that starts with `<`, or with "Another Claude session sent a
  message", is a subagent's report or a task notice. It starts a turn, so the row goes to WORKING, but it does
  not answer an open question and does not replace the row's latest request. When that turn ends, the question is
  back on the row.
- **Background jobs.** A turn that ends while a *background shell* is still running (a dev server, say) is
  finished: shells may never end. A background subagent, monitor or workflow keeps the row on WORKING
  ("Background job"), because Claude Code wakes the session when it reports back. The row stays there until the
  session's next hook event. A reply that ends on a question is NEEDS YOU even with a job running.
- **On a finish the hook also writes `ran`,** the seconds the turn ran, and `bg`, how many background tasks were
  still running. The app reads both and shows neither.
- **A resume keeps what was unread.** When a session ends, a finished or failed record is moved to `parked\`
  instead of being deleted. When the same session starts again, the hook takes it back, with the same time on
  it, so it is the same result. Parked records older than a week are deleted.
- **The hooks run in the background** (`async`), so Claude does not wait for them. `SessionEnd` is the one
  exception: it runs in the foreground, so the row is gone before Claude exits. Because background hooks can
  finish out of order, the hook drops an event when a later one has already written.
- **The hook prints nothing and never fails a hook call.** Its errors go to `hook-errors.log`.

A status file holds `session`, `project`, `projectDir`, `entry`, `pid`, `state`, `detail`, `asks`, `carry`,
`question`, `task`, `since`, `ts`, `event`, `turnStart` and `bg`, and `ran` on a finish. `state` is `ready`,
`working`, `needs`, `done` or `failed`. Times are in milliseconds since 1970.

### Finding the window

VS Code sessions are matched to their window by the folder name in the window title. Terminal sessions are found
by walking up from the `claude` process to the window that hosts it (Windows Terminal or a classic console).
Every VS Code window that no session has claimed gets a row of its own, so every open VS Code window is listed.
The Antigravity row is tied to the conversation whose title starts the way the window's title does.

If a session's `claude` process goes away without saying goodbye, its row disappears on its own, and an unread
finish is parked as above. A session whose process is still running never expires, however long it has sat idle.
A status file that names no process is dropped when it has not changed for a day.

### Browser tabs

Browser tabs work the same way from the other side. The extension's content script watches each chat tab for the
Stop button these sites show while a reply is being written. It passes "busy" or "not busy" and the tab title to
`amberlight-browser-host.js`, a helper the browser starts (native messaging), which writes the same kind of status
file. When you click a row, the app asks that helper through a named pipe, and the extension switches to the tab.
Closing a tab goes the same way. When a tab closes or leaves the chat site, its file is deleted, and when the
browser closes the helper deletes them all.

The list of chat sites is in `extension/manifest.json`.

### Antigravity

Antigravity needs no hook. It appends each step of a conversation to
`~/.gemini/antigravity/brain/<id>/.system_generated/logs/transcript.jsonl` as the step finishes, and the app reads
the end of that file when it changes. The newest step decides the row: your request or a tool step means working,
a reply with nothing more to run means finished, and a reply that asks a question means needs you. The title comes
from `~/.gemini/antigravity/annotations/<id>.pbtxt`. Only conversations that moved or were opened in the last day
are looked at, and only while Antigravity is running. This layout is not documented by Google. It was worked out
from Antigravity 2.39 on Windows and checked again on 2.41, which began asking for several tools in one reply, so
a later version may change it again.

### Read marks, and the marks inbox

Which results are read lives in `seen.txt` (lines `<session> <ts>`: "read at this finish"). Amberlight is the only
writer. A result is unread unless its exact session and `ts` are there, which is why a new finish is always
unread.

Another program can ask for a mark by writing one file ending `.txt` into `marks\` (write it under another
name and rename it), containing `read <session> <ts>` or `unread <session> <ts>`. Amberlight applies it at its next
scan if the `ts` is that session's current finish, then deletes the file. A request that does not match is
deleted unapplied, and so is one older than 10 minutes or larger than 1,024 bytes. `board.log` says whether each
was applied or dropped.

### The data folder

Amberlight's own data is in `%LOCALAPPDATA%\Amberlight`, beside the program.

| Path | What |
|---|---|
| `status\` | One file per Claude Code session and per browser chat tab |
| `board.ini` | Where the taskbar and the list sit, every switch in the menu, and which sessions are muted or watched |
| `order.txt` | The order you dragged projects into: project names, one per line. Absent until you drag |
| `seen.txt` | Which results you have read |
| `marks\` | Requests from other programs to mark a result read or unread |
| `parked\` | Finished and failed records of sessions that ended, kept for up to a week in case of a resume |
| `remote\` | Other PCs' sessions and `alive.txt`, written by another program. Amberlight never writes there |
| `remote-marks\` | Mark read and Mark unread requests for those sessions |
| `board.log` | What each click, close and mark request did. Started again when it passes 200 KB |
| `hook-errors.log`, `browser-host-errors.log` | Errors from the hook and the browser helper. Started again past 100 KB |

`board.ini` is plain `name=value` lines, and Amberlight rewrites it whenever a setting changes and when it
closes. Edit it only while Amberlight is not running. Its `quiet=` line takes any `HH:MM-HH:MM`, not only the
four choices in the menu.

## Privacy

Amberlight itself makes no network calls, and nothing it gathers leaves your PC through it. The one thing it
sends anywhere is a click on a row from another PC, which hands that row's page address to your browser.

- **Claude Code sessions.** To label each row, the hook saves the project folder's name and path, the session's
  state, the name of a tool it asks to use, the text of a Claude Code notification, and the first 160 characters
  of your most recent prompt, in `%LOCALAPPDATA%\Amberlight\status\`. When a session stops, the hook also looks
  at the end of its last reply (handed to it by Claude Code, or read from the end of the session's transcript)
  to see whether it ends on a question, and saves that question, up to 160 characters. Those files are deleted
  when a session ends, except that a finished or failed one is moved to `parked\` for up to a week, so a resume
  of the session brings it back.
- **Browser tabs.** The extension runs only on the chat sites listed in its `manifest.json`. It saves the
  site's name, the tab's title, the browser's name, the tab's and window's numbers, whether a reply is being
  written, and a short description of the Stop button that showed it (its tag, label and class names). Whether
  you have read a finished tab is worked out by Amberlight from the browser window in front (its title starts
  with the tab's title). It never reads the conversation.
- **Antigravity.** The app reads the last 128 KB of each recent transcript, in memory only, and keeps the state,
  the title and the first 160 characters of your latest request. It writes nothing to Antigravity's folders.
- **Windows.** Once a second the app reads the titles of the windows that are open and the list of running
  processes, to tie rows to windows, and asks Windows how long ago the last key press or mouse move was, to
  tell whether you are there to read a result. It does not see what you type. None of this is saved, except that `board.log` notes which
  project a click or a close went to, and the folder's path when it had to ask VS Code to open one.
- **Settings and order.** The order you drag projects into is saved in `order.txt`, which holds project folder
  names. `seen.txt` and `board.ini` hold session ids. Nothing more is read for the taskbar.
- **Other PCs.** Files in `remote\` are written by another program, and requests in `remote-marks\` are left for
  it. What that program does with them is outside Amberlight.

## Limits

The Amberlight taskbar:

- It goes on the top or bottom edge only, not the sides. Dragging it picks the top or bottom half of a
  screen. There is no free placement.
- It cannot sit inside the Windows taskbar itself. Windows 11 has no supported way to do that.
- With more sessions than two rows hold, idle names are shortened first, then the mouse wheel slides the sessions
  along. An arrow at each end shows there are more. It is amber, red or blue if one of those is lit, in the
  color of the most urgent, and gray otherwise.
- When it gains or loses its second row, windows on that screen move by one row's height.
- A lit session shows only as much of its text as its row has room for. The card has all of it.
- Reordering is by project, so two sessions of one project cannot be separated. Sessions on other PCs
  cannot be reordered.
- Beside a Windows taskbar set to hide itself automatically, an Amberlight taskbar that reserves room is untested.
- Only a taskbar that reserves its edge is told when a full-screen app takes the monitor. A floating or hidden
  one that is kept on top stays over it.

States and reading:

- After you approve a permission prompt, the row stays amber until that tool finishes running, because Claude Code
  has no hook for the moment you approve.
- The test for a question is the last 600 characters of the reply, code and links left out, containing a "?".
  A question asked earlier in a long reply is missed, and a closing "Anything else?" counts as one.
- An open question is off the row while a subagent's report or a task notice has the session working. It comes
  back when that turn ends.
- A background subagent, monitor or workflow that finishes with nothing to tell the agent leaves the row on
  WORKING until the session's next hook event.
- Reading goes by window. Several sessions in one window (terminal tabs, two chats in one VS Code window) are
  all read when that window has been in front for 15 seconds (a click reads only the one you clicked), and none of them raises a toast while it is in
  front.
- A row that says "window not found" cannot be read by looking at it. Use Mark read, or send it a prompt.
- A session that ended on a result you had read can come back as NEW when it is resumed. The hook parks every
  finished record without knowing what was read, and Amberlight forgets the read marks of sessions that are gone
  the next time it saves `seen.txt`.

Windows and rows:

- Several sessions in one Windows Terminal window, as tabs: clicking brings up the window, not the right tab.
- Two VS Code windows open on folders with the same name: clicking goes to the first one.
- A VS Code window gets a row whether or not Claude Code is in use in it. One without a session stays on IDLE.
- "Remove from list" and "Clear idle sessions" cannot keep an open VS Code window off the list.

Browser tabs:

- Browser tabs show working, new and idle only, not "needs you" or "failed".
- A tab the browser has put to sleep to save memory drops off the list until you open it again.
- What was unread in a tab is forgotten when the browser closes. Every tab starts again on IDLE.
- The installer registers the helper for Chrome, Edge and Brave only.

Antigravity:

- Only the conversation on show is listed. One still running in the background has no row until you
  open it. The app tells which one is on show from the window title, which Antigravity cuts to 25 characters: if
  two titles start the same way it takes the one opened last, and for a conversation with no name yet it takes the
  newest unnamed one.
- A prompt to allow a tool (write a file, run a command) is not in the transcript. The app goes by the silence:
  when the agent has asked for a tool and no step has come of it for 10 seconds (90 for web, image, subagent and
  schedule tools), the row turns to NEEDS YOU, "Waiting for you to allow write_file". A reply can ask for several
  tools at once: the app counts the steps that came back, and if some are still owed after the same silence the
  row says "Waiting for you to allow a tool (4 of 5 not started)". A tool that is just slow to start looks the
  same until its step arrives.
- An agent you stop part-way stays green until nothing has been written for 15 minutes, then turns gray.

Other PCs:

- Their rows are only as fresh as the files in `remote\`. Mark read and Mark unread are requests, and the row
  does not change until the other program answers.

## Files

| Path | What |
|---|---|
| `src/Amberlight.cs` | The app (one file, C# 5, WinForms) |
| `hook/amberlight-hook.js` | The Claude Code hook |
| `extension/` | The browser extension for AI chat tabs (Chrome, Edge, Brave) |
| `hook/amberlight-browser-host.js` | The helper the extension talks to |
| `install/settings.js` | Adds and removes the hooks in your Claude Code settings |
| `build.ps1`, `install.ps1`, `uninstall.ps1` | Build, install, remove |
| `test.ps1`, `tests/` | The tests |
| `docs/` | The pictures in this README |
| `CLAUDE.md` | Notes for working on the code with Claude Code |

What Amberlight keeps on your PC is listed under [The data folder](#the-data-folder).

### Tests

```powershell
.\test.ps1                  # the app's own rules
node tests\hook-test.js     # the hook
```

`test.ps1` compiles `src\Amberlight.cs` together with `tests\AttentionTests.cs` into `obj\test` and runs every
test, with the same compiler `build.ps1` uses. It checks the label and color of every state, the order, what
reads a result, `seen.txt` across a restart, the `marks\` inbox, the notification rules, and the rows from
`remote\`. It ends with "N passed, N failed" and a non-zero exit code if any failed.

`tests\hook-test.js` pipes made-up hook events into the hook and checks the state each one writes, the question
test, failures, background jobs, and an unread finish surviving a resume.

Both use scratch folders and made-up sessions. The installed hook and the real data folder are not touched.

## License

[MIT](LICENSE)

## About

Built by [John Van Straalen](https://www.linkedin.com/in/john-van-straalen-6b16b65/) at
[Lodebek Computer Services LLC](https://lodebek.com). Twenty-five years shipping software: two decades in QA,
product management since 2020, and AI delivery for paying clients since 2024.

Want a tool like this built for your team? Get in touch at [lodebek.com](https://lodebek.com).

See also [Warden](https://github.com/Lodebek/Warden), a tray app that spots Windows problems and hands
them to Claude Code with the diagnosis already started.
