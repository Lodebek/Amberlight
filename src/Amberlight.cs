// Amberlight: a pinnable taskbar light for Claude Code sessions.
// Reads %LOCALAPPDATA%\Amberlight\status\*.json, which hook\amberlight-hook.js writes from Claude Code hooks.
// Taskbar button: amber badge + bar when any session waits on you, green while they all work.
// Build: build.ps1 (uses the .NET Framework C# compiler that ships with Windows; no SDK needed).
// Copyright (c) 2026 Lodebek Computer Services LLC. MIT License.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using Microsoft.Win32;

[assembly: System.Reflection.AssemblyTitle("Amberlight")]
[assembly: System.Reflection.AssemblyProduct("Amberlight")]
[assembly: System.Reflection.AssemblyVersion("1.0.0.0")]

namespace Amberlight
{
    static class Program
    {
        [STAThread]
        static int Main(string[] args)
        {
            if (args.Length == 2 && args[0] == "--make-icon")
            {
                File.WriteAllBytes(args[1], Art.IcoBytes(new[] { 16, 20, 24, 32, 40, 48, 64, 256 }));
                return 0;
            }
            // Per-monitor DPI so text stays sharp at 125%/150% and follows scaling changes.
            if (!Native.SetProcessDpiAwarenessContext(new IntPtr(-4))) Native.SetProcessDPIAware();
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);

            // --demo shows made-up sessions (for screenshots, or to try it before installing hooks).
            if (args.Contains("--demo")) { Application.Run(new Board(false, true)); return 0; }

            bool created;
            using (var mutex = new Mutex(true, "Local\\Amberlight.Board", out created))
            {
                if (!created) { ShowExisting(); return 0; }
                Application.Run(new Board(args.Contains("--min"), false));
            }
            return 0;
        }

        // A second launch (e.g. clicking the pinned icon) just brings the running board forward.
        static void ShowExisting()
        {
            var me = Process.GetCurrentProcess();
            foreach (var p in Process.GetProcessesByName(me.ProcessName))
            {
                if (p.Id == me.Id) continue;
                if (p.MainWindowHandle != IntPtr.Zero) { Native.Focus(p.MainWindowHandle); return; }
            }
        }
    }

    class ProcInfo { public uint Parent; public string Exe; }

    class Session
    {
        public string Id, Project, ProjectDir, State, Detail, Task, Entry, FilePath;
        public long Since, Ts, Pid;      // Pid: the claude process, recorded by hook.js
        public IntPtr Window;            // the VS Code window showing this project, if found
        public string Conversation = ""; // active tab title in that window (usually the Claude chat)
        public bool Seen;                // finished, and you have looked at its window since
        public bool Asks;                // finished on a question to you (Detail holds it): looking is not answering
        public bool Waiting { get { return State == "needs" || (State == "done" && !Seen); } }
        public bool Working { get { return State == "working"; } }
        public bool IsVsCode { get { return (Entry ?? "").IndexOf("vscode", StringComparison.OrdinalIgnoreCase) >= 0; } }
        // An AI chat tab in a browser, reported by the browser extension through amberlight-browser-host.js (that is Pid).
        public bool IsBrowser { get { return Entry == "browser"; } }
        public long TabId;
        public string Browser = "", TabTitle = "";
        // A conversation in Google's Antigravity, read from the transcript the app keeps (no hook, no status file).
        public bool IsAntigravity { get { return Entry == "antigravity"; } }
        public bool Shown;      // Antigravity: its window is showing this conversation, not another one
        public bool TurnStart;  // Antigravity: Since is when you sent the request, not just the newest step
        public DateTime Recent; // Antigravity: when the conversation last moved or was opened
        public string Asked = ""; // Antigravity: what the agent asked to run that has not come back yet ("" when nothing is owed)
        public bool AskedSlow;    // every tool still owed is one of the slow ones, so the silence may just be it working
        public Session Copy() { return (Session)MemberwiseClone(); }
    }

    class Transcript { public long Length; public DateTime Written; public Session Parsed; }

    class Board : Form
    {
        public static readonly Color Amber = Color.FromArgb(255, 176, 0);
        public static readonly Color Green = Color.FromArgb(63, 185, 80);
        public static readonly Color Grey = Color.FromArgb(120, 124, 130);
        static readonly Color Bg = Color.FromArgb(30, 30, 30);
        static readonly Color RowHover = Color.FromArgb(46, 46, 50);
        static readonly Color Divider = Color.FromArgb(52, 52, 56);
        static readonly Color Fg = Color.FromArgb(236, 236, 236);
        static readonly Color Dim = Color.FromArgb(150, 150, 156);
        static readonly Color PillIdle = Color.FromArgb(66, 68, 74);
        static readonly Color PillIdleText = Color.FromArgb(206, 206, 212);
        const TextFormatFlags One = TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding |
                                    TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis;
        const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        const string RunName = "Amberlight";
        const long DayMs = 24L * 3600 * 1000;
        const long QuietMs = 15L * 60 * 1000; // Antigravity: "working" with nothing written for this long has stopped
        const long ApproveMs = 10 * 1000;     // Antigravity: a tool that has not started this long after being asked for
        const long ApproveSlowMs = 90 * 1000; // the same, for the tools that take their time (web, images, subagents)
        static readonly string[] SlowTools = { "search_web", "read_url_content", "webview_browser", "generate_image", "invoke_subagent", "manage_subagents", "schedule" };
        static readonly string AntigravityDir =
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".gemini", "antigravity");

        readonly string home, statusDir, iniPath, seenPath;
        readonly Dictionary<string, Transcript> transcripts = new Dictionary<string, Transcript>(StringComparer.OrdinalIgnoreCase);
        readonly Dictionary<string, long> hidden = new Dictionary<string, long>(); // an Antigravity row you removed, until it moves again
        readonly HashSet<string> offBoard = new HashSet<string>(); // Antigravity conversations that are not the one on show
        readonly System.Windows.Forms.Timer timer = new System.Windows.Forms.Timer();
        readonly NotifyIcon tray = new NotifyIcon();
        readonly JavaScriptSerializer json = new JavaScriptSerializer();
        readonly Dictionary<string, Session> lastGood = new Dictionary<string, Session>();
        readonly Dictionary<string, long> seenAt = new Dictionary<string, long>();
        readonly Dictionary<string, string> lastState = new Dictionary<string, string>();
        List<Session> sessions = new List<Session>();
        bool firstScan = true, notifyOn = true, keepOnTop, quitting, flashing, startMin, userResizing;
        bool autoHeight = true, fitting; // autoHeight: the window grows and shrinks with the session count
        int fitH = -1, scrollY;          // fitH: the client height FitHeight last set, to tell our resizes from the owner's drags
        readonly bool demo;
        List<Session> demoSessions;
        string appliedSig;
        int hover = -1, dpi = 96;
        float scale = 1f;
        Font fName, fState, fSmall, fHead;
        int pad, vpad, line1, line2, topH, rowH, headH, stripe, pillW, pillH, elapsedW;
        Rectangle? savedBounds;
        ITaskbarList3 taskbar;
        readonly uint taskbarCreatedMsg;
        IntPtr overlayIcon = IntPtr.Zero, trayIcon = IntPtr.Zero;
        string balloonSessionId;
        ContextMenuStrip boardMenu, rowMenu;
        Session menuSession;

        public Board(bool startMinimized, bool demoMode)
        {
            startMin = startMinimized;
            demo = demoMode;
            home = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Amberlight");
            statusDir = Path.Combine(home, "status");
            iniPath = Path.Combine(home, "board.ini");
            seenPath = Path.Combine(home, "seen.txt");
            Directory.CreateDirectory(statusDir);

            Text = "Amberlight";
            BackColor = Bg;
            ForeColor = Fg;
            DoubleBuffered = true;
            ResizeRedraw = true;
            // The maximize box stays on: Windows Snap (Win+arrows, snap layouts, drag to an edge) skips windows without it.
            StartPosition = FormStartPosition.Manual;
            KeyPreview = true;
            Icon = Art.AppIcon();

            ApplyDpi(Native.DpiOf(Handle));
            if (demo) demoSessions = MakeDemo();
            else { LoadIni(); LoadSeen(); }
            BuildMenus();
            TopMost = keepOnTop;

            tray.Text = "Amberlight";
            tray.Icon = Icon;
            tray.ContextMenuStrip = boardMenu;
            tray.MouseClick += (s, e) => { if (e.Button == MouseButtons.Left) ShowBoard(); };
            tray.BalloonTipClicked += (s, e) =>
            {
                var target = sessions.FirstOrDefault(x => x.Id == balloonSessionId);
                if (target != null) Jump(target); else ShowBoard();
            };
            tray.Visible = !demo;

            taskbarCreatedMsg = Native.RegisterWindowMessage("TaskbarButtonCreated");
            timer.Interval = 1000;
            timer.Tick += (s, e) => Scan();
        }

        int S(int v) { return (int)Math.Round(v * scale); }

        // Fonts are sized in pixels for the window's monitor, so nothing depends on the logon-time DPI.
        void ApplyDpi(int newDpi)
        {
            dpi = newDpi > 0 ? newDpi : 96;
            scale = dpi / 96f;
            var old = new[] { fName, fState, fSmall, fHead };
            float px = dpi / 72f;
            fName = new Font("Segoe UI Semibold", 14f * px, GraphicsUnit.Pixel);
            fState = new Font("Segoe UI", 11.5f * px, FontStyle.Bold, GraphicsUnit.Pixel);
            fSmall = new Font("Segoe UI", 10.5f * px, GraphicsUnit.Pixel);
            fHead = new Font("Segoe UI Semibold", 11.5f * px, GraphicsUnit.Pixel);
            foreach (var f in old) if (f != null) f.Dispose();
            pad = S(12);
            stripe = S(7);
            line1 = TextRenderer.MeasureText("Ag", fName, Size.Empty, TextFormatFlags.NoPadding).Height;
            line2 = TextRenderer.MeasureText("Ag", fSmall, Size.Empty, TextFormatFlags.NoPadding).Height;
            topH = line1 + S(2) + line2;            // name and title, with the state and the time beside them
            vpad = S(8);                            // three lines a row: keep the rows close, so more of them fit
            rowH = vpad + topH + S(2) + line2 + vpad; // and under those, across the whole row, what you last asked
            headH = TextRenderer.MeasureText("Ag", fHead, Size.Empty, TextFormatFlags.NoPadding).Height + pad * 2;
            var widest = TextRenderer.MeasureText("NEEDS YOU", fState, Size.Empty, TextFormatFlags.NoPadding);
            pillW = widest.Width + S(26);
            pillH = widest.Height + S(10);
            elapsedW = TextRenderer.MeasureText("23h 59m", fSmall, Size.Empty, TextFormatFlags.NoPadding).Width;
            MinimumSize = new Size(S(420), 0);
            appliedSig = null; // redraw badges at the new size
        }
        static long Now() { return (long)(DateTime.UtcNow - new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalMilliseconds; }

        // ---------- lifecycle ----------

        protected override void OnLoad(EventArgs e)
        {
            base.OnLoad(e);
            var wa = Screen.PrimaryScreen.WorkingArea;
            var want = new Rectangle(wa.Right - S(600) - S(16), wa.Top + S(16), S(600), headH + rowH * 4);
            if (savedBounds.HasValue)
            {
                var sb = savedBounds.Value;
                // Intersection, not Contains: a snapped window's corner sits a few pixels outside the work area.
                var probe = new Rectangle(sb.X, sb.Y, sb.Width, Math.Max(sb.Height, S(100)));
                if (Screen.AllScreens.Any(sc => sc.WorkingArea.IntersectsWith(probe)))
                    want = new Rectangle(sb.Location, new Size(sb.Width, autoHeight ? want.Height : sb.Height));
            }
            Bounds = want;
            int d = Native.DpiOf(Handle);
            if (d != dpi) ApplyDpi(d); // saved position may be on a monitor with different scaling
            Scan();
            timer.Start();
            if (startMin) WindowState = FormWindowState.Minimized;
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == 0x02E0) // WM_DPICHANGED: scaling changed or window moved to another monitor
            {
                ApplyDpi((int)(m.WParam.ToInt64() & 0xFFFF));
                var r = (Native.RECT)Marshal.PtrToStructure(m.LParam, typeof(Native.RECT));
                fitting = true;
                try { Native.SetWindowPos(Handle, IntPtr.Zero, r.L, r.T, r.R - r.L, r.B - r.T, 0x0014 /*NOZORDER|NOACTIVATE*/); }
                finally { fitting = false; }
                if (autoHeight && fitH > 0) fitH = ClientSize.Height; // the rescaled height is still ours, not the owner's
                FitHeight();
                ApplyStatus();
                Invalidate();
                m.Result = IntPtr.Zero;
                return;
            }
            if (taskbarCreatedMsg != 0 && m.Msg == (int)taskbarCreatedMsg)
            {
                try { taskbar = (ITaskbarList3)new TaskbarList(); taskbar.HrInit(); } catch { taskbar = null; }
                appliedSig = null;
                ApplyStatus();
            }
            base.WndProc(ref m);
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            // The X button keeps the board running on the taskbar; Quit is in the right-click menu.
            if (!quitting && !demo && e.CloseReason == CloseReason.UserClosing)
            {
                e.Cancel = true;
                WindowState = FormWindowState.Minimized;
                return;
            }
            SaveIni();
            tray.Visible = false;
            base.OnFormClosing(e);
        }

        protected override void OnResizeBegin(EventArgs e) { base.OnResizeBegin(e); userResizing = true; }

        protected override void OnResizeEnd(EventArgs e)
        {
            base.OnResizeEnd(e);
            userResizing = false;
            // Posted so it runs after the AfterResize for the drag's last size change, and after a snap has settled.
            BeginInvoke((Action)(() => { FitHeight(); SaveIni(); }));
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            // Posted so it runs after a restore or a snap has finished.
            if (WindowState != FormWindowState.Normal || fitting || !IsHandleCreated) return;
            bool dragging = userResizing;
            BeginInvoke((Action)(() => AfterResize(dragging)));
        }

        void AfterResize(bool dragging)
        {
            if (WindowState != FormWindowState.Normal) return;
            // While the window is snapped Windows owns its size, and auto-fit resumes when it leaves the snap.
            // Forgetting fitH keeps the size it gets back on leaving from looking like the owner's choice.
            if (Native.Arranged(Handle)) fitH = -1;
            // A new height from the owner's own drag (top or bottom edge, a tiling tool's zone) is theirs: keep it.
            else if (dragging && autoHeight && fitH > 0 && ClientSize.Height != fitH) autoHeight = false;
            FitHeight();
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            base.OnMouseWheel(e);
            int old = scrollY;
            scrollY -= e.Delta * rowH / 120;
            ClampScroll();
            if (scrollY == old) return;
            hover = RowAt(PointToClient(MousePosition).Y);
            Invalidate();
        }

        void ClampScroll()
        {
            int max = Math.Max(0, headH + sessions.Count * rowH - ClientSize.Height);
            int v = Math.Max(0, Math.Min(scrollY, max));
            if (v == scrollY) return;
            scrollY = v;
            Invalidate();
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Escape) WindowState = FormWindowState.Minimized;
            base.OnKeyDown(e);
        }

        void ShowBoard()
        {
            if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
            Show();
            Native.Focus(Handle);
        }

        void Quit() { quitting = true; Close(); }

        // ---------- reading state ----------

        void Scan()
        {
            if (demo)
            {
                sessions = demoSessions;
                ApplyStatus();
                FitHeight();
                Invalidate();
                return;
            }
            long now = Now();
            var list = new List<Session>();
            string[] files;
            try { files = Directory.GetFiles(statusDir, "*.json"); } catch { files = new string[0]; }
            var present = new HashSet<string>(files, StringComparer.OrdinalIgnoreCase);
            foreach (var key in lastGood.Keys.Where(k => !present.Contains(k)).ToList()) lastGood.Remove(key);
            var procs = Native.Processes();
            foreach (var f in files)
            {
                var s = Read(f);
                if (s == null) continue;
                // Drop a session whose claude process is gone (window closed, crash). One that is still running
                // stays however long it has sat idle: it is open, so it is listed. Only a session with no
                // process on record goes by age. A browser tab's helper removes its row when the tab closes.
                bool stale = now - s.Ts > DayMs && !s.IsBrowser && (s.Pid <= 0 || procs.Count == 0);
                if (stale || IsDead(s, procs)) { TryDelete(f); lastGood.Remove(f); continue; }
                list.Add(s);
            }
            ScanAntigravity(list, procs);

            MatchWindows(list, procs);
            IntPtr fg = Native.GetForegroundWindow();
            bool seenChanged = false;
            foreach (var s in list)
            {
                if (s.State != "done") continue;
                long at;
                if (seenAt.TryGetValue(s.Id, out at) && at == s.Ts) s.Seen = true;
                // A reply that ends on a question stays "needs you" until you answer it (or mark it seen yourself):
                // having its window in front is how the question got missed.
                else if (!s.Asks && Looking(s, fg)) { seenAt[s.Id] = s.Ts; s.Seen = true; seenChanged = true; }
            }
            // Antigravity has one window and shows one conversation in it, so a click can only ever bring up
            // that one. It gets the only row; MatchWindows marked it. The others are not listed.
            offBoard.Clear();
            list.RemoveAll(s =>
            {
                if (!s.IsAntigravity) return false;
                long at;
                bool gone = !s.Shown;
                if (hidden.TryGetValue(s.Id, out at))
                {
                    if (at == s.Ts) gone = true; // you removed this row, and nothing has happened in it since
                    else hidden.Remove(s.Id);
                }
                if (gone) offBoard.Add(s.Id);
                return gone;
            });
            if (seenChanged) SaveSeen();

            var fresh = new List<Session>();
            foreach (var s in list)
            {
                string prev;
                lastState.TryGetValue(s.Id, out prev);
                if (!firstScan && s.State != prev && s.Waiting) fresh.Add(s);
                lastState[s.Id] = s.State;
            }
            firstScan = false;

            list.Sort((a, b) =>
            {
                int c = string.Compare(a.Project, b.Project, StringComparison.OrdinalIgnoreCase);
                return c != 0 ? c : a.Id.CompareTo(b.Id);
            });
            sessions = list;
            if (fresh.Count > 0) Announce(fresh, fg);
            ApplyStatus();
            FitHeight();
            if (hover >= sessions.Count) hover = -1;
            Invalidate();
        }

        Session Read(string f)
        {
            try
            {
                string text;
                using (var fs = new FileStream(f, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                using (var r = new StreamReader(fs, Encoding.UTF8)) text = r.ReadToEnd();
                var d = json.Deserialize<Dictionary<string, object>>(text);
                var s = new Session
                {
                    FilePath = f,
                    Id = Str(d, "session"),
                    Project = Str(d, "project"),
                    ProjectDir = Str(d, "projectDir"),
                    State = Str(d, "state"),
                    Detail = Str(d, "detail"),
                    Asks = Str(d, "asks") == "True",
                    Task = Str(d, "task"),
                    Entry = Str(d, "entry"),
                    Since = Num(d, "since"),
                    Ts = Num(d, "ts"),
                    Pid = Num(d, "pid"),
                    TabId = Num(d, "tab"),
                    Browser = Str(d, "browser"),
                    TabTitle = Str(d, "tabTitle"),
                    Seen = Str(d, "seen") == "True", // browser tabs: the extension saw you look at the finished reply
                };
                if (s.Id.Length == 0) return null;
                if (s.Project.Length == 0) s.Project = "(unknown project)";
                lastGood[f] = s;
                return s;
            }
            catch
            {
                Session old;
                return lastGood.TryGetValue(f, out old) ? old : null; // mid-write; use last good copy
            }
        }

        // You are looking at this session: its window is in front. Antigravity has one window for every
        // conversation, so there it also has to be the conversation on show.
        static bool Looking(Session s, IntPtr fg)
        {
            return s.Window != IntPtr.Zero && s.Window == fg && (!s.IsAntigravity || s.Shown);
        }

        // ---------- Antigravity ----------

        // Antigravity appends each step of a conversation to brain\<id>\.system_generated\logs\transcript.jsonl
        // as the step finishes. The newest step says where the conversation stands, so there is nothing to
        // install. This collects the conversations that moved or were opened in the last day; MatchWindows
        // picks the one on show from them, and Scan drops the rest.
        void ScanAntigravity(List<Session> list, Dictionary<uint, ProcInfo> procs)
        {
            string brain = Path.Combine(AntigravityDir, "brain");
            bool open = procs.Values.Any(p => p.Exe.Equals("Antigravity.exe", StringComparison.OrdinalIgnoreCase));
            string[] dirs = null;
            if (open) try { dirs = Directory.GetDirectories(brain); } catch { }
            if (dirs == null) { transcripts.Clear(); return; }

            var live = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            DateTime utc = DateTime.UtcNow;
            foreach (var dir in dirs)
            {
                string f = Path.Combine(dir, ".system_generated", "logs", "transcript.jsonl");
                long length, quiet;
                DateTime written;
                try
                {
                    var fi = new FileInfo(f);
                    if (!fi.Exists) continue;
                    length = fi.Length;
                    written = fi.LastWriteTimeUtc;
                    quiet = (long)(utc - written).TotalMilliseconds;
                }
                catch { continue; }
                bool old = quiet > DayMs; // long finished, whatever its last step says
                DateTime opened = Opened(Path.GetFileName(dir));
                if (old && (utc - opened).TotalMilliseconds > DayMs) continue;
                live.Add(f);

                Transcript t;
                if (!transcripts.TryGetValue(f, out t)) transcripts[f] = t = new Transcript { Length = -1 };
                if (t.Length != length || t.Written != written)
                {
                    var p = ReadTranscript(f, Path.GetFileName(dir));
                    if (p != null)
                    {
                        // A long turn can push the request out of the part we read: keep what we had of it.
                        if (!p.TurnStart && p.Working && t.Parsed != null && t.Parsed.Working) p.Since = t.Parsed.Since;
                        if (p.Task.Length == 0 && t.Parsed != null) p.Task = t.Parsed.Task;
                        t.Parsed = p;
                        t.Length = length;
                        t.Written = written;
                    }
                }
                if (t.Parsed == null) continue;

                var s = t.Parsed.Copy(); // the scan fills in the window and "seen" on its own copy
                if (old) { s.Seen = s.State == "done"; if (!s.Seen) s.State = "ready"; }
                else if (s.Working && s.Asked.Length > 0 && quiet > (s.AskedSlow ? ApproveSlowMs : ApproveMs))
                {
                    // The agent asked to run tools and at least one has not come back. A tool that runs writes its
                    // step within a second or two, so this one has not started: Antigravity is showing you a prompt
                    // to allow it. The prompt itself is not in the transcript, which is why this goes by the silence.
                    s.State = "needs";
                    s.Detail = "Waiting for you to allow " + s.Asked;
                }
                else if (s.Working && quiet > QuietMs) s.State = "ready"; // stopped part-way, or the app was closed on it
                s.Recent = written > opened ? written : opened;
                list.Add(s);
            }
            foreach (var k in transcripts.Keys.Where(k => !live.Contains(k)).ToList()) transcripts.Remove(k);
        }

        // Antigravity rewrites annotations\<id>.pbtxt when you open a conversation (it holds the time you last did).
        static DateTime Opened(string id)
        {
            try
            {
                var fi = new FileInfo(Path.Combine(AntigravityDir, "annotations", id + ".pbtxt"));
                return fi.Exists ? fi.LastWriteTimeUtc : DateTime.MinValue;
            }
            catch { return DateTime.MinValue; }
        }

        // Reads the end of a transcript, newest step first, until it knows the state and what was asked.
        Session ReadTranscript(string f, string id)
        {
            try
            {
                string text;
                using (var fs = new FileStream(f, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                {
                    const int Tail = 128 * 1024; // a step is one line, at most some 15 KB
                    bool cut = fs.Length > Tail;
                    if (cut) fs.Seek(-Tail, SeekOrigin.End);
                    using (var r = new StreamReader(fs, Encoding.UTF8)) text = r.ReadToEnd();
                    if (cut) text = text.Substring(text.IndexOf('\n') + 1); // drop the line we landed in the middle of
                }

                var s = new Session { Id = "antigravity-" + id, Project = "Antigravity", Entry = "antigravity", FilePath = "", Detail = "", Task = "" };
                var lines = text.Split('\n');
                // Tool steps that came back after the newest reply that asked for tools. A reply asks for several
                // at once and each writes its own line as it finishes, so the newest line being a finished tool
                // does not mean they all ran: the ones that need your go-ahead are still owed. -1: not counting.
                int back = -1;
                bool running = false; // one of them is running right now (a command writes a RUNNING line as it starts)
                for (int i = lines.Length - 1; i >= 0; i--)
                {
                    if (lines[i].Trim().Length == 0) continue;
                    Dictionary<string, object> d;
                    try { d = json.Deserialize<Dictionary<string, object>>(lines[i]); } catch { continue; } // still being written
                    if (d == null) continue;
                    string source = Str(d, "source"), type = Str(d, "type");
                    bool yours = source.StartsWith("USER", StringComparison.Ordinal);
                    long at = Millis(Str(d, "created_at"));

                    if (s.State == null)
                    {
                        if (source == "SYSTEM") continue; // notes to the model: the step before says where things stand
                        if (yours) s.State = "working";
                        else if (type == "PLANNER_RESPONSE")
                        {
                            var tools = ToolNames(d);
                            if (tools.Count == 0)
                            {
                                s.State = "done"; // a reply with nothing more to run: your turn
                                s.Detail = Question(Str(d, "content"));
                                s.Asks = s.Detail.Length > 0;
                            }
                            else if (tools.Contains("ask_question")) { s.State = "needs"; s.Detail = "Has a question for you"; }
                            else { s.State = "working"; Owed(s, tools, 0); } // the newest line: none of these has finished yet
                        }
                        else
                        {
                            s.State = "working"; // a tool ran, or is running: the model picks it up next
                            back = 0;
                        }
                        s.Ts = s.Since = at;
                    }
                    if (back >= 0 && !yours && source != "SYSTEM" && type != "SYSTEM_MESSAGE" && type != "CHECKPOINT")
                    {
                        if (type == "PLANNER_RESPONSE")
                        {
                            if (!running) Owed(s, ToolNames(d), back);
                            back = -1;
                        }
                        else if (Str(d, "status") == "RUNNING") running = true;
                        else back++;
                    }
                    if (!yours) continue;
                    // The request that started this turn: what the row says it is about, and how long it has run.
                    s.Task = Plain(Str(d, "content"));
                    if (s.State == "working" && at > 0) { s.Since = at; s.TurnStart = true; }
                    break;
                }
                if (s.State == null) return null;
                s.Conversation = AntigravityTitle(id);
                return s;
            }
            catch { return null; } // mid-write, or gone: the next scan tries again
        }

        // Sets what a reply's tools still owe: nothing when as many steps came back as were asked for.
        static void Owed(Session s, List<string> tools, int back)
        {
            int left = tools.Count - back;
            if (left <= 0) return;
            int slow = tools.Count(t => SlowTools.Contains(t));
            s.AskedSlow = left <= slow; // the ones still out could all be slow tools at work
            // Which ones are still out is not recorded. update_focus never needs a go-ahead, so it is not one of them.
            var names = tools.Where(t => t != "update_focus" && (s.AskedSlow || !SlowTools.Contains(t))).Distinct().ToList();
            if (names.Count == 0) names = tools.Distinct().ToList();
            string what = names.Count == 1 ? names[0] : "a tool";
            s.Asked = tools.Count == 1 ? what : what + " (" + left + " of " + tools.Count + " not started)";
        }

        static List<string> ToolNames(Dictionary<string, object> step)
        {
            var names = new List<string>();
            object v;
            var calls = step.TryGetValue("tool_calls", out v) ? v as System.Collections.IEnumerable : null;
            if (calls == null || v is string) return names;
            foreach (var c in calls)
            {
                var call = c as Dictionary<string, object>;
                if (call != null) names.Add(Str(call, "name"));
            }
            return names;
        }

        // "2026-12-13T18:53:11Z" -> milliseconds since 1970, like every other time here.
        static long Millis(string iso)
        {
            DateTime t;
            if (!DateTime.TryParse(iso, System.Globalization.CultureInfo.InvariantCulture,
                    System.Globalization.DateTimeStyles.AdjustToUniversal | System.Globalization.DateTimeStyles.AssumeUniversal, out t)) return 0;
            return (long)(t - new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalMilliseconds;
        }

        // The question a reply ends on, or "" when it ends on a statement. The same test as the hook's: code and
        // links are left out, and only the end of the reply counts.
        static string Question(string reply)
        {
            var rx = System.Text.RegularExpressions.RegexOptions.None;
            string text = System.Text.RegularExpressions.Regex.Replace(reply ?? "", @"```[\s\S]*?```", " ", rx);
            text = System.Text.RegularExpressions.Regex.Replace(text, @"`[^`\n]*`", " ");
            text = System.Text.RegularExpressions.Regex.Replace(text, @"https?://\S+", " ");
            string tail = text.Length > 600 ? text.Substring(text.Length - 600) : text;
            int end = tail.LastIndexOf('?');
            if (end < 0) return "";
            string before = tail.Substring(0, end);
            int start = Math.Max(Math.Max(before.LastIndexOf(". ", StringComparison.Ordinal), before.LastIndexOf("! ", StringComparison.Ordinal)),
                                 Math.Max(before.LastIndexOf("? ", StringComparison.Ordinal), before.LastIndexOf('\n')));
            string q = System.Text.RegularExpressions.Regex.Replace(tail.Substring(start + 1, end - start), @"\s+", " ").Trim();
            q = System.Text.RegularExpressions.Regex.Replace(q, @"^[\s#>*\-\d.)]+", "").Replace("**", "");
            if (q.Length > 160) q = q.Substring(0, 160);
            return q.Length > 0 ? q : "Asked you a question";
        }

        // A request arrives wrapped in tags (<USER_REQUEST> and others): keep the words, on one line.
        static string Plain(string s)
        {
            s = System.Text.RegularExpressions.Regex.Replace(s ?? "", @"</?[A-Za-z_][A-Za-z0-9_\-]*>", " ");
            s = System.Text.RegularExpressions.Regex.Replace(s, @"\s+", " ").Trim();
            return s.Length > 160 ? s.Substring(0, 160) : s;
        }

        // The name Antigravity gave the conversation, from annotations\<id>.pbtxt (title:"...").
        static string AntigravityTitle(string id)
        {
            try
            {
                string text;
                using (var fs = new FileStream(Path.Combine(AntigravityDir, "annotations", id + ".pbtxt"), FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                using (var r = new StreamReader(fs, Encoding.UTF8)) text = r.ReadToEnd();
                var m = System.Text.RegularExpressions.Regex.Match(text, "title:\\s*\"((?:[^\"\\\\]|\\\\.)*)\"");
                return m.Success ? m.Groups[1].Value.Replace("\\\"", "\"").Replace("\\\\", "\\").Trim() : "";
            }
            catch { return ""; } // not named yet
        }

        static string Str(Dictionary<string, object> d, string k)
        {
            object v;
            return d.TryGetValue(k, out v) && v != null ? v.ToString() : "";
        }

        static long Num(Dictionary<string, object> d, string k)
        {
            object v;
            try { return d.TryGetValue(k, out v) && v != null ? Convert.ToInt64(v) : 0; } catch { return 0; }
        }

        static void TryDelete(string f) { try { File.Delete(f); } catch { } }

        static bool IsDead(Session s, Dictionary<uint, ProcInfo> procs)
        {
            if (s.Pid <= 0 || procs.Count == 0) return false;
            ProcInfo p;
            if (!procs.TryGetValue((uint)s.Pid, out p)) return true;
            string exe = p.Exe.ToLowerInvariant(); // e.g. claude.exe, or claude.exe.old.123 after a self-update
            return !(exe.StartsWith("claude") || exe.StartsWith("node"));
        }

        static readonly string[] StopAt = { "explorer.exe", "svchost.exe", "services.exe", "wininit.exe", "winlogon.exe", "sihost.exe", "userinit.exe" };

        // VS Code sessions: match "<tab> - <folder> - <profile> - Visual Studio Code" by folder name.
        // Terminal sessions: walk up from the claude process to the first ancestor that owns a window
        // (Windows Terminal), or to a classic console's conhost.
        static void MatchWindows(List<Session> list, Dictionary<uint, ProcInfo> procs)
        {
            var byPid = new Dictionary<uint, List<KeyValuePair<IntPtr, string>>>();
            Native.EnumWindows((h, l) =>
            {
                if (!Native.IsWindowVisible(h)) return true;
                var sb = new StringBuilder(512);
                Native.GetWindowText(h, sb, sb.Capacity);
                if (sb.Length == 0) return true;
                uint pid;
                Native.GetWindowThreadProcessId(h, out pid);
                List<KeyValuePair<IntPtr, string>> wl;
                if (!byPid.TryGetValue(pid, out wl)) byPid[pid] = wl = new List<KeyValuePair<IntPtr, string>>();
                wl.Add(new KeyValuePair<IntPtr, string>(h, sb.ToString()));
                return true;
            }, IntPtr.Zero);

            var codePids = new HashSet<uint>(procs.Where(kv => kv.Value.Exe.Equals("Code.exe", StringComparison.OrdinalIgnoreCase)).Select(kv => kv.Key));
            if (procs.Count == 0) foreach (var p in Process.GetProcessesByName("Code")) { codePids.Add((uint)p.Id); p.Dispose(); }
            var codeWins = byPid.Where(kv => codePids.Contains(kv.Key)).SelectMany(kv => kv.Value)
                .Select(w => new KeyValuePair<IntPtr, string[]>(w.Key, w.Value.Split(new[] { " - ", " — " }, StringSplitOptions.None)))
                .ToList();

            // Antigravity shows every conversation in one window, titled with the start of the one on show
            // ("Fix the login page redire...").
            var agyWins = byPid.Where(kv => { ProcInfo p; return procs.TryGetValue(kv.Key, out p) && p.Exe.Equals("Antigravity.exe", StringComparison.OrdinalIgnoreCase); })
                .SelectMany(kv => kv.Value).ToList();

            foreach (var s in list)
            {
                if (s.IsBrowser) continue; // found by tab when you click it, not by window
                if (s.IsAntigravity)
                {
                    foreach (var w in agyWins)
                    {
                        string shown = w.Value.TrimEnd('.', (char)0x2026 /* ellipsis */, ' ');
                        if (shown.Length == 0 || !s.Conversation.StartsWith(shown, StringComparison.OrdinalIgnoreCase)) continue;
                        s.Window = w.Key;
                        s.Shown = true;
                        break;
                    }
                    if (s.Window == IntPtr.Zero && agyWins.Count > 0) s.Window = agyWins[0].Key;
                    continue;
                }
                foreach (var w in codeWins)
                {
                    int idx = Array.FindIndex(w.Value, x => string.Equals(x.Trim(), s.Project, StringComparison.OrdinalIgnoreCase));
                    if (idx < 0) continue;
                    s.Window = w.Key;
                    s.Conversation = idx > 0 ? w.Value[0].Trim() : "";
                    break;
                }
                if (s.Window == IntPtr.Zero && !s.IsVsCode && s.Pid > 0) FindHostWindow(s, procs, byPid);
            }

            // Every VS Code window has a row, also one whose session has not reported yet (no message sent
            // since the hooks went in, or its status file is gone): you can still see it and jump to it.
            var taken = new HashSet<IntPtr>(list.Where(x => x.Window != IntPtr.Zero).Select(x => x.Window));
            var profiles = new HashSet<string>(codeWins.Where(w => w.Value.Length >= 4).Select(w => w.Value[w.Value.Length - 2].Trim()), StringComparer.OrdinalIgnoreCase);
            foreach (var w in codeWins)
            {
                if (taken.Contains(w.Key)) continue;
                // "<tab> - <folder> - <profile> - Visual Studio Code", where the tab and the profile can be missing
                var parts = w.Value.Select(x => x.Trim()).ToList();
                if (parts.Count > 1 && parts[parts.Count - 1].EndsWith("Visual Studio Code", StringComparison.OrdinalIgnoreCase)) parts.RemoveAt(parts.Count - 1);
                if (parts.Count > 1 && (parts.Count > 2 || profiles.Contains(parts[parts.Count - 1]))) parts.RemoveAt(parts.Count - 1);
                string folder = parts[parts.Count - 1];
                parts.RemoveAt(parts.Count - 1);
                list.Add(new Session { Id = "vscode-window-" + folder.ToLowerInvariant(), Project = folder, Entry = "claude-vscode", State = "ready",
                                       FilePath = "", Detail = "", Task = "", Conversation = string.Join(" - ", parts), Window = w.Key });
            }

            // One Antigravity conversation is on show. If two titles start the same way, it is the one opened last.
            var agy = list.Where(x => x.IsAntigravity).ToList();
            Session on = agy.Where(x => x.Shown).OrderByDescending(x => x.Recent).FirstOrDefault();
            if (on == null && agyWins.Count > 0)
            {
                // The window title matches nothing we know. A conversation Antigravity has not named yet cannot
                // be told by its title, so take the newest of those; failing that, show the window as it is.
                on = agy.Where(x => x.Conversation.Length == 0).OrderByDescending(x => x.Recent).FirstOrDefault();
                if (on == null)
                {
                    on = new Session { Id = "antigravity-window", Project = "Antigravity", Entry = "antigravity", State = "ready",
                                       FilePath = "", Detail = "", Task = "", Conversation = agyWins[0].Value, Window = agyWins[0].Key };
                    list.Add(on);
                }
            }
            foreach (var x in agy) x.Shown = x == on;
            if (on != null) on.Shown = true;
        }

        static void FindHostWindow(Session s, Dictionary<uint, ProcInfo> procs, Dictionary<uint, List<KeyValuePair<IntPtr, string>>> byPid)
        {
            uint pid = (uint)s.Pid;
            var visited = new HashSet<uint>();
            for (int depth = 0; depth < 12 && pid != 0 && visited.Add(pid); depth++)
            {
                ProcInfo p;
                if (!procs.TryGetValue(pid, out p)) return;
                if (depth > 0 && StopAt.Contains(p.Exe.ToLowerInvariant())) return;
                List<KeyValuePair<IntPtr, string>> wins;
                if (byPid.TryGetValue(pid, out wins)) { UseWindow(s, wins[0]); return; }
                foreach (var kv in procs)
                {
                    if (kv.Value.Parent == pid && kv.Value.Exe.Equals("conhost.exe", StringComparison.OrdinalIgnoreCase)
                        && byPid.TryGetValue(kv.Key, out wins)) { UseWindow(s, wins[0]); return; }
                }
                pid = p.Parent;
            }
        }

        // Claude puts the chat title in the terminal title, after a spinner/status glyph.
        static void UseWindow(Session s, KeyValuePair<IntPtr, string> w)
        {
            s.Window = w.Key;
            string t = w.Value;
            int i = 0;
            while (i < t.Length && !char.IsLetterOrDigit(t[i])) i++;
            s.Conversation = t.Substring(i).Trim();
        }

        // ---------- signalling ----------

        void Announce(List<Session> fresh, IntPtr fg)
        {
            var show = fresh.Where(s => !Looking(s, fg)).ToList();
            if (show.Count == 0) return; // you are already looking at it
            if (fg != Handle) Flash(true);
            if (!notifyOn) return;
            string title, text;
            if (show.Count == 1)
            {
                var s = show[0];
                title = s.State == "needs" ? s.Project + " needs you" : s.Project + " is done, your turn";
                text = s.State == "needs" ? Join(s.Detail, s.Conversation) : FirstOf(s.Conversation, s.Task);
                balloonSessionId = s.Id;
            }
            else
            {
                title = show.Count + " sessions are waiting on you";
                text = string.Join(", ", show.Select(s => s.Project));
                balloonSessionId = null;
            }
            tray.ShowBalloonTip(8000, title, FirstOf(text, "Click to jump to it"), ToolTipIcon.None);
        }

        void ApplyStatus()
        {
            int waiting = sessions.Count(s => s.Waiting);
            int working = sessions.Count(s => s.Working);
            if (waiting == 0 && flashing) Flash(false);
            string sig = waiting + "/" + working + "/" + sessions.Count;
            if (sig == appliedSig) return;
            appliedSig = sig;

            string summary = Summary(waiting, working);
            Text = waiting > 0 ? "Amberlight (" + waiting + " waiting)" : "Amberlight";
            Color c = waiting > 0 ? Amber : working > 0 ? Green : Grey;
            int n = waiting > 0 ? waiting : working;

            int iconPx = Native.SmallIconSize(dpi);
            IntPtr th = Art.StatusIcon(c, n, iconPx);
            tray.Icon = Icon.FromHandle(th);
            if (trayIcon != IntPtr.Zero) Native.DestroyIcon(trayIcon);
            trayIcon = th;
            string tip = "Amberlight: " + summary;
            tray.Text = tip.Length > 63 ? tip.Substring(0, 63) : tip;

            if (taskbar == null) return;
            try
            {
                IntPtr ov = (waiting > 0 || working > 0) ? Art.StatusIcon(c, n, iconPx) : IntPtr.Zero;
                taskbar.SetOverlayIcon(Handle, ov, summary);
                if (overlayIcon != IntPtr.Zero) Native.DestroyIcon(overlayIcon);
                overlayIcon = ov;
                if (waiting > 0 || working > 0)
                {
                    taskbar.SetProgressValue(Handle, 100, 100);
                    taskbar.SetProgressState(Handle, waiting > 0 ? TBPF.PAUSED : TBPF.NORMAL); // yellow : green
                }
                else taskbar.SetProgressState(Handle, TBPF.NOPROGRESS);
                taskbar.SetThumbnailTooltip(Handle, tip);
            }
            catch { taskbar = null; }
        }

        void Flash(bool on)
        {
            var fi = new FLASHWINFO();
            fi.cbSize = (uint)Marshal.SizeOf(typeof(FLASHWINFO));
            fi.hwnd = Handle;
            fi.dwFlags = on ? 2u /*TRAY*/ | 12u /*TIMERNOFG*/ : 0u /*STOP*/;
            fi.uCount = on ? 3u : 0u;
            Native.FlashWindowEx(ref fi);
            flashing = on;
        }

        static string Summary(int waiting, int working)
        {
            var parts = new List<string>();
            if (waiting > 0) parts.Add(waiting + " waiting on you");
            if (working > 0) parts.Add(working + " working");
            return parts.Count > 0 ? string.Join(" · ", parts) : "all idle";
        }

        // ---------- actions ----------

        // Made-up rows, in the order the real list sorts them, that between them show every state and every kind of row.
        static List<Session> MakeDemo()
        {
            long now = Now();
            Func<string, string, string, string, string, string, int, Session> mk = (project, entry, state, detail, chat, task, agoSec) => new Session
            {
                Id = project, Project = project, Entry = entry, State = state, Detail = detail, Conversation = chat, Task = task,
                Since = now - agoSec * 1000L, Ts = now,
            };
            var list = new List<Session>
            {
                mk("Antigravity", "antigravity", "working", "", "Speed up the nightly reindex", "The nightly reindex takes four hours. Get it under one.", 5 * 60),
                mk("api-gateway", "claude-vscode", "needs", "Wants to use Bash", "Fix the flaky retry test", "The retry test fails about one run in five on CI. Find out why.", 48),
                mk("billing-service", "claude-vscode", "working", "", "Move invoices to the v2 schema", "Move the invoices table to the v2 schema and keep the old columns until the cutover.", 12 * 60),
                mk("docs-site", "cli", "done", "", "Rewrite the quick-start guide", "Rewrite the quick-start so a new user gets to a first run in five minutes.", 3 * 60),
                mk("firmware", "claude-vscode", "working", "", "Port the display driver to the new board", "Port the display driver to the rev C board and keep the old one building.", 41 * 60),
                mk("Gemini", "browser", "done", "", "", "Compare three ways to cache search results", 65 * 60),
                mk("mobile-app", "claude-vscode", "done", "Should the sync queue survive a sign-out?", "Offline sync design", "Design offline sync for the notes screen.", 2 * 60),
            };
            list[5].Browser = "Chrome";
            list[5].Seen = true; // finished, and already looked at
            list[6].Asks = true; // finished on a question: it waits until you answer
            return list;
        }

        void Jump(Session s)
        {
            if (demo) return;
            if (s.State == "done" && !s.Asks) { seenAt[s.Id] = s.Ts; s.Seen = true; SaveSeen(); }
            if (s.IsBrowser) Log("jump " + s.Project + " (" + s.Browser + "): " + JumpToTab(s));
            else if (s.Window != IntPtr.Zero && Native.IsWindow(s.Window))
                Log("jump " + s.Project + " -> 0x" + s.Window.ToInt64().ToString("X") + ": " + Native.Focus(s.Window));
            else if (s.IsVsCode && Directory.Exists(s.ProjectDir))
            {
                // No window matched by title: ask VS Code to focus (or open) that folder.
                try
                {
                    Process.Start(new ProcessStartInfo("cmd.exe", "/c code \"" + s.ProjectDir + "\"")
                    { CreateNoWindow = true, UseShellExecute = false });
                }
                catch { }
                Log("jump " + s.Project + ": no window matched, asked VS Code to open " + s.ProjectDir);
            }
            else Log("jump " + s.Project + ": no window found (pid " + s.Pid + ")");
            ApplyStatus();
            Invalidate();
        }

        // Browser tabs: the helper that wrote the row listens on a pipe and has the extension switch to the tab.
        string JumpToTab(Session s)
        {
            Native.AllowSetForegroundWindow(-1); // we were just clicked, so we can let the browser bring its window forward
            try
            {
                using (var pipe = new NamedPipeClientStream(".", "amberlight-browser-" + s.Pid, PipeDirection.Out))
                {
                    pipe.Connect(700);
                    byte[] line = Encoding.UTF8.GetBytes("{\"cmd\":\"jump\",\"tab\":" + s.TabId + "}\n");
                    pipe.Write(line, 0, line.Length);
                }
            }
            catch (Exception ex) { return "the browser helper did not answer (" + ex.GetType().Name + ")"; }

            // A browser may only flash its taskbar button. Once the tab has switched, its window carries the
            // tab's title, so find that window and bring it forward from here as well.
            var later = new System.Windows.Forms.Timer { Interval = 350 };
            later.Tick += (o, e) =>
            {
                later.Stop();
                later.Dispose();
                IntPtr w = BrowserWindow(s);
                if (w != IntPtr.Zero && Native.GetForegroundWindow() != w)
                    Log("jump " + s.Project + ": browser window 0x" + w.ToInt64().ToString("X") + ": " + Native.Focus(w));
            };
            later.Start();
            return "asked for tab " + s.TabId;
        }

        // The browser window whose active tab is this session: owned by an ancestor of the helper, titled "<tab> - <browser>".
        static IntPtr BrowserWindow(Session s)
        {
            if (s.TabTitle.Length == 0) return IntPtr.Zero;
            var procs = Native.Processes();
            var family = new HashSet<uint>();
            uint pid = (uint)s.Pid;
            for (int depth = 0; depth < 5 && pid != 0 && family.Add(pid); depth++)
            {
                ProcInfo p;
                if (!procs.TryGetValue(pid, out p) || StopAt.Contains(p.Exe.ToLowerInvariant())) { family.Remove(pid); break; }
                pid = p.Parent;
            }
            IntPtr found = IntPtr.Zero;
            Native.EnumWindows((h, l) =>
            {
                uint owner;
                Native.GetWindowThreadProcessId(h, out owner);
                if (!family.Contains(owner) || !Native.IsWindowVisible(h)) return true;
                var sb = new StringBuilder(512);
                Native.GetWindowText(h, sb, sb.Capacity);
                if (!sb.ToString().StartsWith(s.TabTitle + " ", StringComparison.Ordinal)) return true;
                found = h;
                return false;
            }, IntPtr.Zero);
            return found;
        }

        void RemoveSession(Session s)
        {
            Forget(s);
            Scan();
        }

        // Takes a row off the list. An Antigravity row has no status file to delete: it stays away until
        // the conversation moves again.
        void Forget(Session s)
        {
            if (s.IsAntigravity) { hidden[s.Id] = s.Ts; return; }
            TryDelete(s.FilePath);
            lastGood.Remove(s.FilePath);
        }

        void BuildMenus()
        {
            boardMenu = new ContextMenuStrip();
            var show = new ToolStripMenuItem("Show board", null, (s, e) => ShowBoard());
            var top = new ToolStripMenuItem("Keep on top", null, (s, e) => { keepOnTop = !keepOnTop; TopMost = keepOnTop; SaveIni(); });
            var fit = new ToolStripMenuItem("Fit height to sessions", null, (s, e) =>
            {
                autoHeight = !autoHeight;
                fitH = -1; // forget the old height so the next resize isn't mistaken for the owner's
                FitHeight();
                SaveIni();
            });
            var pop = new ToolStripMenuItem("Pop-up notifications", null, (s, e) => { notifyOn = !notifyOn; SaveIni(); });
            var start = new ToolStripMenuItem("Start with Windows", null, (s, e) => SetStartup(!StartupOn()));
            var seenAll = new ToolStripMenuItem("Mark all finished as seen", null, (s, e) =>
            {
                foreach (var x in sessions.Where(x => x.State == "done")) seenAt[x.Id] = x.Ts;
                SaveSeen();
                Scan();
            });
            var clear = new ToolStripMenuItem("Clear idle sessions", null, (s, e) =>
            {
                foreach (var x in sessions.Where(x => x.State == "ready" || (x.State == "done" && x.Seen)).ToList()) Forget(x);
                Scan();
            });
            var folder = new ToolStripMenuItem("Open status folder", null, (s, e) => Process.Start("explorer.exe", statusDir));
            var quit = new ToolStripMenuItem("Quit Amberlight", null, (s, e) => Quit());
            boardMenu.Items.AddRange(new ToolStripItem[] { show, new ToolStripSeparator(), top, fit, pop, start, new ToolStripSeparator(), seenAll, clear, folder, new ToolStripSeparator(), quit });
            boardMenu.Opening += (s, e) => { top.Checked = keepOnTop; fit.Checked = autoHeight; pop.Checked = notifyOn; start.Checked = StartupOn(); };

            rowMenu = new ContextMenuStrip();
            var jump = new ToolStripMenuItem("Jump to its window", null, (s, e) => { if (menuSession != null) Jump(menuSession); });
            var seen = new ToolStripMenuItem("Mark as seen", null, (s, e) =>
            {
                if (menuSession != null) { seenAt[menuSession.Id] = menuSession.Ts; SaveSeen(); Scan(); }
            });
            var explore = new ToolStripMenuItem("Open project folder", null, (s, e) =>
            {
                if (menuSession != null && Directory.Exists(menuSession.ProjectDir)) Process.Start("explorer.exe", menuSession.ProjectDir);
            });
            var remove = new ToolStripMenuItem("Remove from list", null, (s, e) => { if (menuSession != null) RemoveSession(menuSession); });
            rowMenu.Items.AddRange(new ToolStripItem[] { jump, seen, explore, new ToolStripSeparator(), remove });
            rowMenu.Opening += (s, e) => { seen.Enabled = menuSession != null && menuSession.State == "done" && !menuSession.Seen; };
        }

        static bool StartupOn()
        {
            using (var k = Registry.CurrentUser.OpenSubKey(RunKey)) return k != null && k.GetValue(RunName) != null;
        }

        static void SetStartup(bool on)
        {
            using (var k = Registry.CurrentUser.CreateSubKey(RunKey))
            {
                if (on) k.SetValue(RunName, "\"" + Application.ExecutablePath + "\" --min");
                else k.DeleteValue(RunName, false);
            }
        }

        // ---------- drawing ----------

        // Until the owner sizes or snaps the window, it is exactly tall enough for every session.
        // After that the height is theirs, and the rows scroll if they don't all fit.
        void FitHeight()
        {
            if (WindowState != FormWindowState.Normal || userResizing) return;
            if (autoHeight && !Native.Arranged(Handle))
            {
                var wa = Screen.FromControl(this).WorkingArea;
                int want = Math.Min(headH + Math.Max(1, sessions.Count) * rowH, wa.Height * 9 / 10);
                if (ClientSize.Height != want)
                {
                    fitting = true;
                    try
                    {
                        ClientSize = new Size(ClientSize.Width, want);
                        if (Bottom > wa.Bottom) Top = Math.Max(wa.Top, wa.Bottom - Height);
                    }
                    finally { fitting = false; }
                }
                fitH = ClientSize.Height;
            }
            ClampScroll();
        }

        int RowAt(int y)
        {
            if (y < headH) return -1;
            int i = (y - headH + scrollY) / rowH;
            return i < sessions.Count ? i : -1;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            int i = RowAt(e.Y);
            if (i == hover) return;
            hover = i;
            Cursor = i >= 0 ? Cursors.Hand : Cursors.Default;
            Invalidate();
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            if (hover == -1) return;
            hover = -1;
            Cursor = Cursors.Default;
            Invalidate();
        }

        void Log(string msg)
        {
            try
            {
                string p = Path.Combine(home, "board.log");
                if (File.Exists(p) && new FileInfo(p).Length > 200000) File.Delete(p);
                File.AppendAllText(p, DateTime.Now.ToString("HH:mm:ss.fff") + " " + msg + Environment.NewLine);
            }
            catch { }
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            int i = RowAt(e.Y);
            if (e.Button == MouseButtons.Left && i >= 0) Jump(sessions[i]);
            else if (e.Button == MouseButtons.Right)
            {
                if (i >= 0) { menuSession = sessions[i]; rowMenu.Show(this, e.Location); }
                else boardMenu.Show(this, e.Location);
            }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            int w = ClientSize.Width;
            int waiting = sessions.Count(s => s.Waiting), working = sessions.Count(s => s.Working);

            if (sessions.Count == 0)
                TextRenderer.DrawText(g, "Sessions show up when they start or when you send them a message.", fSmall,
                    new Rectangle(pad, headH, w - pad * 2, rowH), Dim, TextFormatFlags.WordBreak | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);

            long now = Now();
            for (int i = 0; i < sessions.Count; i++)
            {
                var s = sessions[i];
                var r = new Rectangle(0, headH + i * rowH - scrollY, w, rowH);
                if (r.Bottom <= headH) continue;
                if (r.Top > ClientSize.Height) break;
                Color c = s.Waiting ? Amber : s.Working ? Green : Grey;
                if (i == hover) using (var b = new SolidBrush(RowHover)) g.FillRectangle(b, r);
                if (s.Waiting) using (var b = new SolidBrush(Color.FromArgb(28, Amber))) g.FillRectangle(b, r);
                using (var b = new SolidBrush(c)) g.FillRectangle(b, 0, r.Y, stripe, r.Height);

                bool asking = s.State == "done" && s.Asks && !s.Seen;
                string label = s.State == "needs" || asking ? "NEEDS YOU" : s.State == "done" ? (s.Seen ? "IDLE" : "YOUR TURN")
                             : s.State == "working" ? "WORKING" : "READY";
                string el = s.Since > 0 ? Elapsed(now - s.Since) : "";
                int y1 = r.Y + vpad;
                int xr = w - pad;
                TextRenderer.DrawText(g, el, fSmall, new Rectangle(xr - elapsedW, y1, elapsedW, topH), Dim, One | TextFormatFlags.Right);
                xr -= elapsedW + pad;
                // The state is a solid pill, the same size and place on every row, so one look down the column reads them all.
                var pill = new Rectangle(xr - pillW, y1 + (topH - pillH) / 2, pillW, pillH);
                bool lit = s.Waiting || s.Working;
                g.SmoothingMode = SmoothingMode.AntiAlias;
                using (var path = Art.RoundRect(pill, pillH / 2f))
                using (var b = new SolidBrush(lit ? c : PillIdle)) g.FillPath(b, path);
                g.SmoothingMode = SmoothingMode.Default;
                TextRenderer.DrawText(g, label, fState, pill, lit ? Bg : PillIdleText, One | TextFormatFlags.HorizontalCenter);
                xr -= pillW + pad;

                int x = stripe + pad;
                TextRenderer.DrawText(g, s.Project, fName, new Rectangle(x, y1, Math.Max(0, xr - x), line1),
                    s.Waiting || s.Working ? Fg : Dim, One);
                // Beside the name, the app the session lives in: a folder name alone does not say where to look.
                string where = s.IsBrowser ? s.Browser : s.IsAntigravity ? "" : s.IsVsCode ? "VS Code" : "Terminal";
                int nameW = TextRenderer.MeasureText(g, s.Project, fName, Size.Empty, TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix).Width;
                int xw = x + nameW + S(12);
                if (where.Length > 0 && xw < xr)
                    TextRenderer.DrawText(g, where, fSmall, new Rectangle(xw, y1, xr - xw, line1), Dim, One);

                string sub = FirstOf(s.Conversation, s.Task);
                if (s.State == "needs") sub = Join(s.Detail, sub);
                if (s.IsAntigravity) sub = FirstOf(sub, "Untitled conversation");
                if (s.Window == IntPtr.Zero && !demo && !s.IsBrowser) sub = Join(sub, "window not found");
                TextRenderer.DrawText(g, sub, fSmall, new Rectangle(x, y1 + line1 + S(2), Math.Max(0, xr - x), line2),
                    s.State == "needs" ? Fg : Dim, One);

                // The title of a chat is a few words. Your latest request says more, and gets the full width.
                string asked = s.Conversation.Length > 0 && s.Task != s.Conversation && !s.Task.StartsWith("<", StringComparison.Ordinal) ? s.Task : "";
                // When the session is the one asking, its question takes that line, in full brightness.
                TextRenderer.DrawText(g, asking ? s.Detail : asked, fSmall, new Rectangle(x, y1 + topH + S(2), Math.Max(0, w - pad - x), line2),
                    asking ? Fg : Dim, One);

                using (var p = new Pen(Divider)) g.DrawLine(p, stripe, r.Bottom - 1, w, r.Bottom - 1);
            }

            // The header goes on last, over any row that has scrolled up underneath it.
            using (var b = new SolidBrush(Bg)) g.FillRectangle(b, 0, 0, w, headH);
            var head = new Rectangle(pad, 0, w - pad * 2, headH);
            Color hc = waiting > 0 ? Amber : working > 0 ? Green : Dim;
            bool cut = headH + sessions.Count * rowH > ClientSize.Height;
            TextRenderer.DrawText(g, sessions.Count == 0 ? "No sessions yet" : Summary(waiting, working), fHead, head, hc, One);
            TextRenderer.DrawText(g, cut ? "scroll to see all " + sessions.Count : "click a row to jump to it", fSmall, head, Dim,
                One | TextFormatFlags.Right);
            using (var p = new Pen(Divider)) g.DrawLine(p, 0, headH - 1, w, headH - 1);
        }

        static string Elapsed(long ms)
        {
            long sec = Math.Max(0, ms / 1000);
            if (sec < 60) return sec + "s";
            if (sec < 3600) return (sec / 60) + "m";
            if (sec < 86400) return (sec / 3600) + "h " + (sec % 3600 / 60).ToString("00") + "m";
            return (sec / 86400) + "d";
        }

        static string FirstOf(string a, string b) { return string.IsNullOrEmpty(a) ? (b ?? "") : a; }

        static string Join(string a, string b)
        {
            if (string.IsNullOrEmpty(a)) return b ?? "";
            if (string.IsNullOrEmpty(b)) return a;
            return a + "  ·  " + b;
        }

        // ---------- settings ----------

        void LoadIni()
        {
            try
            {
                if (!File.Exists(iniPath)) return;
                var d = File.ReadAllLines(iniPath).Select(l => l.Split(new[] { '=' }, 2)).Where(p => p.Length == 2)
                            .ToDictionary(p => p[0].Trim(), p => p[1].Trim());
                string v;
                if (d.TryGetValue("notify", out v)) notifyOn = v != "0";
                if (d.TryGetValue("top", out v)) keepOnTop = v == "1";
                int x, y, wd, ht = 0;
                if (d.TryGetValue("x", out v) && int.TryParse(v, out x) && d.TryGetValue("y", out v) && int.TryParse(v, out y)
                    && d.TryGetValue("w", out v) && int.TryParse(v, out wd))
                {
                    if (d.TryGetValue("h", out v)) int.TryParse(v, out ht);
                    savedBounds = new Rectangle(x, y, Math.Max(wd, S(380)), Math.Max(ht, 0));
                    // fit=0: the owner chose the height (or had the window snapped), so it comes back at that size.
                    if (d.TryGetValue("fit", out v) && v == "0" && ht > 0) autoHeight = false;
                }
            }
            catch { }
        }

        // Which finished sessions you've already looked at, so a restart doesn't turn them amber again.
        void LoadSeen()
        {
            try
            {
                if (!File.Exists(seenPath)) return;
                foreach (var line in File.ReadAllLines(seenPath))
                {
                    var p = line.Split(' ');
                    long ts;
                    if (p.Length == 2 && long.TryParse(p[1], out ts)) seenAt[p[0]] = ts;
                }
            }
            catch { }
        }

        void SaveSeen()
        {
            if (demo) return;
            try
            {
                var live = new HashSet<string>(sessions.Select(s => s.Id));
                live.UnionWith(offBoard); // off the board, but still there: forgetting one would turn it amber again
                foreach (var k in seenAt.Keys.Where(k => sessions.Count > 0 && !live.Contains(k)).ToList()) seenAt.Remove(k);
                File.WriteAllLines(seenPath, seenAt.Select(kv => kv.Key + " " + kv.Value));
            }
            catch { }
        }

        void SaveIni()
        {
            if (demo) return;
            try
            {
                var b = WindowState == FormWindowState.Normal ? Bounds : RestoreBounds;
                File.WriteAllLines(iniPath, new[]
                {
                    "x=" + b.X, "y=" + b.Y, "w=" + b.Width, "h=" + b.Height,
                    "fit=" + (autoHeight && !(IsHandleCreated && Native.Arranged(Handle)) ? "1" : "0"),
                    "top=" + (keepOnTop ? "1" : "0"), "notify=" + (notifyOn ? "1" : "0"),
                });
            }
            catch { }
        }
    }

    static class Art
    {
        // App icon: dark tile with three status rows (green, amber, grey).
        public static Bitmap AppBitmap(int size)
        {
            var bmp = new Bitmap(size, size, PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.Clear(Color.Transparent);
                using (var path = RoundRect(new RectangleF(0, 0, size, size), size * 0.22f))
                using (var b = new SolidBrush(Color.FromArgb(40, 40, 44))) g.FillPath(b, path);
                Color[] dots = { Board.Green, Board.Amber, Board.Grey };
                for (int i = 0; i < 3; i++)
                {
                    float cy = size * (0.27f + 0.23f * i);
                    float d = size * 0.19f;
                    using (var b = new SolidBrush(dots[i])) g.FillEllipse(b, size * 0.16f, cy - d / 2, d, d);
                    using (var b = new SolidBrush(Color.FromArgb(210, 210, 215)))
                        g.FillRectangle(b, size * 0.44f, cy - size * 0.05f, size * 0.40f, size * 0.10f);
                }
            }
            return bmp;
        }

        public static Icon AppIcon()
        {
            return new Icon(new MemoryStream(IcoBytes(new[] { 16, 20, 24, 32, 40, 48, 64 })));
        }

        // Round badge with a count, used for the taskbar overlay and the tray.
        public static IntPtr StatusIcon(Color c, int n, int size)
        {
            using (var bmp = new Bitmap(size, size, PixelFormat.Format32bppArgb))
            {
                using (var g = Graphics.FromImage(bmp))
                {
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                    g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
                    g.Clear(Color.Transparent);
                    using (var b = new SolidBrush(c)) g.FillEllipse(b, 0, 0, size - 1, size - 1);
                    using (var p = new Pen(Color.FromArgb(150, 0, 0, 0), Math.Max(1f, size / 16f))) g.DrawEllipse(p, 0.5f, 0.5f, size - 2, size - 2);
                    if (n > 0)
                    {
                        string t = n > 9 ? "9+" : n.ToString();
                        using (var f = new Font("Segoe UI", size * (t.Length > 1 ? 0.48f : 0.66f), FontStyle.Bold, GraphicsUnit.Pixel))
                        using (var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
                        using (var b = new SolidBrush(Color.FromArgb(20, 20, 20)))
                            g.DrawString(t, f, b, new RectangleF(0, size * 0.03f, size, size), sf);
                    }
                }
                return bmp.GetHicon();
            }
        }

        public static GraphicsPath RoundRect(RectangleF r, float rad)
        {
            var p = new GraphicsPath();
            float d = rad * 2;
            p.AddArc(r.X, r.Y, d, d, 180, 90);
            p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }

        // Multi-size .ico with classic 32-bit DIB entries (loads everywhere, including WinForms).
        public static byte[] IcoBytes(int[] sizes)
        {
            var entries = sizes.Select(s => { using (var b = AppBitmap(s)) return DibEntry(b); }).ToList();
            using (var ms = new MemoryStream())
            using (var bw = new BinaryWriter(ms))
            {
                bw.Write((short)0); bw.Write((short)1); bw.Write((short)sizes.Length);
                int offset = 6 + 16 * sizes.Length;
                for (int i = 0; i < sizes.Length; i++)
                {
                    byte dim = (byte)(sizes[i] >= 256 ? 0 : sizes[i]);
                    bw.Write(dim); bw.Write(dim); bw.Write((byte)0); bw.Write((byte)0);
                    bw.Write((short)1); bw.Write((short)32);
                    bw.Write(entries[i].Length); bw.Write(offset);
                    offset += entries[i].Length;
                }
                foreach (var e in entries) bw.Write(e);
                bw.Flush();
                return ms.ToArray();
            }
        }

        static byte[] DibEntry(Bitmap bmp)
        {
            int w = bmp.Width, h = bmp.Height, maskStride = ((w + 31) / 32) * 4;
            using (var ms = new MemoryStream())
            using (var bw = new BinaryWriter(ms))
            {
                bw.Write(40); bw.Write(w); bw.Write(h * 2); bw.Write((short)1); bw.Write((short)32);
                bw.Write(0); bw.Write(w * h * 4 + maskStride * h); bw.Write(0); bw.Write(0); bw.Write(0); bw.Write(0);
                for (int y = h - 1; y >= 0; y--)
                    for (int x = 0; x < w; x++)
                    {
                        var c = bmp.GetPixel(x, y);
                        bw.Write(c.B); bw.Write(c.G); bw.Write(c.R); bw.Write(c.A);
                    }
                bw.Write(new byte[maskStride * h]);
                bw.Flush();
                return ms.ToArray();
            }
        }
    }

    static class Native
    {
        public delegate bool EnumWindowsProc(IntPtr h, IntPtr l);
        [DllImport("user32.dll")] public static extern bool EnumWindows(EnumWindowsProc p, IntPtr l);
        [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr h);
        [DllImport("user32.dll")] public static extern bool IsWindow(IntPtr h);
        [DllImport("user32.dll")] public static extern bool IsIconic(IntPtr h);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int GetWindowText(IntPtr h, StringBuilder s, int n);
        [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
        [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr h);
        [DllImport("user32.dll")] public static extern bool BringWindowToTop(IntPtr h);
        [DllImport("user32.dll")] public static extern bool AllowSetForegroundWindow(int pid);
        [DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr h, int cmd);
        [DllImport("user32.dll")] public static extern bool AttachThreadInput(uint a, uint b, bool attach);
        [DllImport("kernel32.dll")] public static extern uint GetCurrentThreadId();
        [DllImport("user32.dll")] public static extern bool FlashWindowEx(ref FLASHWINFO fi);
        [DllImport("user32.dll")] public static extern bool DestroyIcon(IntPtr h);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern uint RegisterWindowMessage(string s);
        [DllImport("user32.dll")] public static extern bool SetProcessDPIAware();
        [DllImport("user32.dll")] public static extern bool SetProcessDpiAwarenessContext(IntPtr ctx);
        [DllImport("user32.dll")] public static extern uint GetDpiForWindow(IntPtr h);
        [DllImport("user32.dll")] public static extern int GetSystemMetricsForDpi(int i, uint dpi);
        [DllImport("user32.dll")] public static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint flags);
        [DllImport("user32.dll")] static extern bool IsWindowArranged(IntPtr h);

        // True while Windows Snap holds the window in a layout zone. The export exists from Windows 10 1903 on.
        public static bool Arranged(IntPtr h)
        {
            try { return IsWindowArranged(h); }
            catch (EntryPointNotFoundException) { return false; }
        }

        [StructLayout(LayoutKind.Sequential)] public struct RECT { public int L, T, R, B; }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct PROCESSENTRY32W
        {
            public uint dwSize, cntUsage, th32ProcessID;
            public IntPtr th32DefaultHeapID;
            public uint th32ModuleID, cntThreads, th32ParentProcessID;
            public int pcPriClassBase;
            public uint dwFlags;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string szExeFile;
        }
        [DllImport("kernel32.dll", SetLastError = true)] static extern IntPtr CreateToolhelp32Snapshot(uint flags, uint pid);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern bool Process32FirstW(IntPtr snap, ref PROCESSENTRY32W e);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern bool Process32NextW(IntPtr snap, ref PROCESSENTRY32W e);
        [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);

        // pid -> (parent pid, exe name) for every process, in one cheap snapshot.
        public static Dictionary<uint, ProcInfo> Processes()
        {
            var map = new Dictionary<uint, ProcInfo>();
            IntPtr snap = CreateToolhelp32Snapshot(2 /*TH32CS_SNAPPROCESS*/, 0);
            if (snap == IntPtr.Zero || snap == new IntPtr(-1)) return map;
            try
            {
                var e = new PROCESSENTRY32W { dwSize = (uint)Marshal.SizeOf(typeof(PROCESSENTRY32W)) };
                for (bool ok = Process32FirstW(snap, ref e); ok; ok = Process32NextW(snap, ref e))
                    map[e.th32ProcessID] = new ProcInfo { Parent = e.th32ParentProcessID, Exe = e.szExeFile ?? "" };
            }
            finally { CloseHandle(snap); }
            return map;
        }

        public static int DpiOf(IntPtr h)
        {
            try { int d = (int)GetDpiForWindow(h); return d > 0 ? d : 96; } catch { return 96; }
        }

        public static int SmallIconSize(int dpi)
        {
            try { return GetSystemMetricsForDpi(49 /*SM_CXSMICON*/, (uint)dpi); } catch { return 16 * dpi / 96; }
        }

        // Bring a window forward even when this app is not the foreground app (e.g. from a toast).
        public static string Focus(IntPtr h)
        {
            if (IsIconic(h)) ShowWindow(h, 9 /*SW_RESTORE*/);
            uint unused;
            IntPtr before = GetForegroundWindow();
            uint fgThread = GetWindowThreadProcessId(before, out unused);
            uint me = GetCurrentThreadId();
            bool attached = fgThread != 0 && fgThread != me && AttachThreadInput(me, fgThread, true);
            bool ok = SetForegroundWindow(h);
            BringWindowToTop(h);
            if (attached) AttachThreadInput(me, fgThread, false);
            return string.Format("fg before=0x{0:X} attached={1} SetForegroundWindow={2} fg after=0x{3:X}",
                before.ToInt64(), attached, ok, GetForegroundWindow().ToInt64());
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    struct FLASHWINFO { public uint cbSize; public IntPtr hwnd; public uint dwFlags; public uint uCount; public uint dwTimeout; }

    enum TBPF { NOPROGRESS = 0, INDETERMINATE = 1, NORMAL = 2, ERROR = 4, PAUSED = 8 }

    [ComImport, Guid("ea1afb91-9e28-4b86-90e9-9e9f8a5eefaf"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface ITaskbarList3
    {
        void HrInit();
        void AddTab(IntPtr hwnd);
        void DeleteTab(IntPtr hwnd);
        void ActivateTab(IntPtr hwnd);
        void SetActiveAlt(IntPtr hwnd);
        void MarkFullscreenWindow(IntPtr hwnd, [MarshalAs(UnmanagedType.Bool)] bool fullscreen);
        void SetProgressValue(IntPtr hwnd, ulong completed, ulong total);
        void SetProgressState(IntPtr hwnd, TBPF state);
        void RegisterTab(IntPtr hwndTab, IntPtr hwndMdi);
        void UnregisterTab(IntPtr hwndTab);
        void SetTabOrder(IntPtr hwndTab, IntPtr hwndInsertBefore);
        void SetTabActive(IntPtr hwndTab, IntPtr hwndMdi, uint reserved);
        void ThumbBarAddButtons(IntPtr hwnd, uint count, IntPtr buttons);
        void ThumbBarUpdateButtons(IntPtr hwnd, uint count, IntPtr buttons);
        void ThumbBarSetImageList(IntPtr hwnd, IntPtr himl);
        void SetOverlayIcon(IntPtr hwnd, IntPtr hIcon, [MarshalAs(UnmanagedType.LPWStr)] string description);
        void SetThumbnailTooltip(IntPtr hwnd, [MarshalAs(UnmanagedType.LPWStr)] string tip);
        void SetThumbnailClip(IntPtr hwnd, IntPtr clip);
    }

    [ComImport, Guid("56fdf344-fd6d-11d0-958a-006097c9a090"), ClassInterface(ClassInterfaceType.None)]
    class TaskbarList { }
}
