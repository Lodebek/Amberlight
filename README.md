# Amberlight

**A taskbar light for Claude Code. See at a glance which of your sessions are working and which are waiting on you.**

<img src="docs/taskbar.png" alt="Amberlight's taskbar button with an amber badge showing 3" height="72" align="right">

Running six or eight Claude Code sessions at once is great until you lose track of them. One finished ten minutes
ago, one has been sitting on a permission prompt, and you're tiling windows across a 4K screen trying to work out
which is which.

Amberlight puts one button on your taskbar:

- **Amber, with a count**, when any session is waiting on you: a permission prompt, a question, a plan to review,
  or a finished turn.
- **Green** while they're all working.
- A **Windows notification** the moment a session starts waiting. Click it to jump straight to that session.

Click the button for the list: one row per session with the project, what it's doing, how long it's been in that
state, and the chat title. **Click a row to bring that session's VS Code or terminal window to the front.**
With the optional browser extension, your AI chat tabs (Claude, ChatGPT, Gemini, Grok and others) are on the list too.
Conversations in Google's Antigravity are listed with nothing to set up.

![Amberlight showing seven sessions in VS Code, a terminal, Chrome and Antigravity: three waiting, three working, one idle](docs/screenshot.png)

> Not affiliated with or endorsed by Anthropic. Claude and Claude Code are trademarks of Anthropic.

## Install

You need Windows 10 or 11, [Claude Code](https://code.claude.com) (the VS Code extension or the CLI) and
[Node.js](https://nodejs.org). Nothing else: Amberlight compiles with the C# compiler built into Windows.

```powershell
git clone https://github.com/Lodebek/Amberlight.git
cd Amberlight
.\install.ps1 -StartWithWindows
```

Then right-click Amberlight's taskbar button and choose **Pin to taskbar**.

Every open VS Code window gets a row straight away. A session that was already running says READY until it next
does something, so send each one any message to get its real state. A session already running in a terminal
appears when it next does something. New sessions show up as soon as they start.

If PowerShell refuses to run the script, use `powershell -ExecutionPolicy Bypass -File .\install.ps1 -StartWithWindows`.

To try it first without installing anything: `.\build.ps1`, then `.\bin\Amberlight.exe --demo`.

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

Every open VS Code window has a row, whether or not its session has reported anything yet, and each row names the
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

## Using it

- **Click a row** to jump to that session's window. A finished session stays amber ("YOUR TURN") until you've
  looked at it, then turns grey.
- **Right-click a row** for: Jump to its window, Mark as seen, Open project folder, and Remove from list.
- **Right-click the header, or the icon by the clock,** for: Keep on top, Fit height to sessions, Pop-up
  notifications, Start with Windows, Mark all finished as seen, Clear idle sessions, Open status folder, and Quit.
- The **X** button and the Esc key keep Amberlight running on the taskbar, so the badge keeps working. Quit is in
  the right-click menu.
- The window sizes itself to fit every session until you resize or snap it. It works with Windows Snap
  (Win+arrows, snap layouts, drag to an edge); once you set a height, the rows scroll if they don't all fit.
  Right-click and tick "Fit height to sessions" to go back to automatic.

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

Nothing leaves your PC. Amberlight makes no network calls. To label each row, the hook saves the project folder,
the session's state, and the first 160 characters of your most recent prompt, in
`%LOCALAPPDATA%\Amberlight\status\`. When a session stops, the hook also looks at the end of its last reply (handed
to it by Claude Code, or read from the end of the session's transcript) to see whether it ends on a question, and
saves that question, up to 160 characters. Those files are deleted when a session ends. The browser extension runs only
on the chat sites listed in its `manifest.json`, and saves only the tab's title, whether a reply is being written,
and the label of the Stop button that showed it. It never reads the conversation.
For Antigravity the app reads the last 128 KB of each recent transcript, in memory only, and keeps the state, the
title and the first 160 characters of your latest request. It writes nothing to Antigravity's folders.

## Limits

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

## License

[MIT](LICENSE)

## About

Built by [John Van Straalen](https://www.linkedin.com/in/john-van-straalen-6b16b65/) at
[Lodebek Computer Services LLC](https://lodebek.com). Twenty-five years shipping software: two decades in QA,
product management since 2020, and AI delivery for paying clients since 2024.

Want a tool like this built for your team? Get in touch at [lodebek.com](https://lodebek.com).

See also [Warden](https://github.com/Lodebek/Warden), a tray app that spots Windows problems and hands
them to Claude Code with the diagnosis already started.
