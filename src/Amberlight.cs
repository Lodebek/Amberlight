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
            // --quit asks the running copy to close itself, so it can give back the screen edge its strip reserved.
            if (args.Contains("--quit")) { Tell("Quit"); return 0; }
            // Per-monitor DPI so text stays sharp at 125%/150% and follows scaling changes.
            if (!Native.SetProcessDpiAwarenessContext(new IntPtr(-4))) Native.SetProcessDPIAware();
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);

            // --home <folder> runs against a scratch data folder instead of the real one (made-up sessions, no windows matched,
            // no Antigravity, nothing reserved on a screen). --light and --dark force the colours, for pictures.
            for (int i = 0; i + 1 < args.Length; i++) if (args[i] == "--home") Board.HomeOverride = args[i + 1];
            if (args.Contains("--light")) Theme.Force = true; else if (args.Contains("--dark")) Theme.Force = false;
            Theme.Load();

            // --demo shows made-up sessions (for screenshots, or to try it before installing hooks).
            // With --strip they come as the strip, floating over the bottom of the main screen and reserving nothing.
            if (args.Contains("--demo")) { Application.Run(new Board(false, true, args.Contains("--strip"))); return 0; }

            if (Board.HomeOverride != null) { Application.Run(new Board(args.Contains("--min"), false, args.Contains("--strip"))); return 0; }

            bool created;
            using (var mutex = new Mutex(true, Instance, out created))
            {
                // A second launch (e.g. clicking the pinned icon) just brings the running copy's list forward.
                if (!created) { Native.AllowSetForegroundWindow(-1); Tell("Show"); return 0; }
                Application.Run(new Board(args.Contains("--min"), false, false));
            }
            return 0;
        }

        // One copy of a build runs at a time, and another launch of it talks to that copy by this name.
        const string Instance = "Local\\Amberlight.Board";

        public static uint Signal(string what) { return Native.RegisterWindowMessage(Instance.Replace('\\', '.') + "." + what); }

        static void Tell(string what) { Native.PostMessage(new IntPtr(0xFFFF) /*every top-level window*/, Signal(what), IntPtr.Zero, IntPtr.Zero); }
    }

    class ProcInfo { public uint Parent; public string Exe; }

    class Session
    {
        public string Id, Project, ProjectDir, State, Detail, Task, Entry, FilePath;
        public long Since, Ts, Pid;      // Pid: the claude process, recorded by hook.js
        public IntPtr Window;            // the VS Code window showing this project, if found
        public string Conversation = ""; // active tab title in that window (usually the Claude chat)
        public bool Seen;                // finished (or failed), and read: see ReadStore for the only ways that happens
        public bool Asks;                // finished on a question to you (Detail holds it): reading is not answering
        public bool Front;               // its window (or its tab) is the one in front right now
        public long Ran, Bg;             // seconds the turn ran; background tasks still running when it ended
        public bool Remote;              // lives on another PC of the account: listed from remote\, opened on DashLamp
        public string Pc = "", Url = "", RemoteId = ""; // its PC's name, the page to open, and DashLamp's own id for it
        public long RemoteTs;            // DashLamp's ts for it, in seconds: what a mark request names
        public Kind Kind { get { return Attn.KindOf(this); } }
        public bool Waiting { get { return Attn.Lit(Kind); } } // needs you, failed or new: lit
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

    // The five things a row can be. The order is the order everywhere (list, strip, next-one-waiting).
    // Ready (never started, or a window with no session) is drawn and labelled like Idle but is kept apart in code.
    enum Kind { Needs, Failed, New, Working, Ready, Idle }

    // What each state looks like and says: one place, so the list, the strip, the tray and the phone agree.
    static class Attn
    {
        // How long a finished turn's window has to be in front, with you at the keyboard, before the turn is read.
        public const long OpenMs = 3000;   // you brought the window forward after the finish: you opened it
        public const long DwellMs = 15000; // it was already in front, or other sessions share it: being in front says less
        public static readonly Color Amber = Color.FromArgb(255, 176, 0);
        public static readonly Color Red = Color.FromArgb(248, 81, 73);
        public static readonly Color Blue = Color.FromArgb(56, 139, 253);
        public static readonly Color Green = Color.FromArgb(63, 185, 80);
        public static readonly Color Grey = Color.FromArgb(120, 124, 130);
        public static readonly Color BgLight = Color.FromArgb(243, 243, 243), BgDark = Color.FromArgb(30, 30, 30);

        public static Kind KindOf(Session s)
        {
            switch (s.State)
            {
                case "needs": return Kind.Needs;
                case "failed": return s.Seen ? Kind.Idle : Kind.Failed;
                // A reply that ends on a question is not "new results": it waits on you, and reading it does not answer it.
                case "done": return s.Asks ? Kind.Needs : s.Seen ? Kind.Idle : Kind.New;
                case "working": return Kind.Working;
                default: return Kind.Ready;
            }
        }

        public static bool Lit(Kind k) { return k <= Kind.New; }
        public static int Rank(Kind k) { return k == Kind.Ready ? (int)Kind.Idle : (int)k; }

        public static string Label(Kind k)
        {
            switch (k)
            {
                case Kind.Needs: return "NEEDS YOU";
                case Kind.Failed: return "FAILED";
                case Kind.New: return "NEW";
                case Kind.Working: return "WORKING";
                default: return "IDLE";
            }
        }

        public static Color Fill(Kind k)
        {
            switch (k)
            {
                case Kind.Needs: return Amber;
                case Kind.Failed: return Red;
                case Kind.New: return Blue;
                case Kind.Working: return Green;
                default: return Grey;
            }
        }

        // The colour of a label or a count written on the window's own background (light or dark): the fills themselves
        // are too pale for text on a light background.
        public static Color TextOn(Kind k, bool light)
        {
            if (!light) return Lit(k) || k == Kind.Working ? Fill(k) : Color.FromArgb(150, 150, 156);
            switch (k)
            {
                case Kind.Needs: return Color.FromArgb(146, 92, 0);
                case Kind.Failed: return Color.FromArgb(207, 34, 46);
                case Kind.New: return Color.FromArgb(9, 105, 218);
                case Kind.Working: return Color.FromArgb(26, 127, 55);
                default: return Color.FromArgb(96, 96, 102);
            }
        }

        // Longest-waiting first inside the three lit states; 0 when the order is not decided here.
        public static int Urgency(Session a, Session b)
        {
            Kind ka = a.Kind, kb = b.Kind;
            int ra = Rank(ka), rb = Rank(kb);
            if (ra != rb) return ra.CompareTo(rb);
            if (Lit(ka) && a.Since != b.Since) return a.Since.CompareTo(b.Since);
            return 0;
        }

        public static string Span(long ms)
        {
            long sec = Math.Max(0, ms / 1000);
            if (sec < 60) return "under a minute";
            if (sec < 3600) return (sec / 60) + " min";
            if (sec < 86400) return (sec / 3600) + " h";
            return (sec / 86400) + " d";
        }

        public static string Ago(long ms) { return ms < 60000 ? "just now" : Span(ms) + " ago"; }

        // Why the row is lit and since when ("Finished · 2 h ago"). Adds no text of the session's own.
        public static string Why(Session s, long now)
        {
            if (s.Since <= 0) return "";
            long age = now - s.Since;
            switch (s.Kind)
            {
                case Kind.Needs: return "Asked · " + Ago(age);
                case Kind.Failed: return "Failed · " + Ago(age);
                case Kind.New: return "Finished · " + Ago(age);
                case Kind.Working: return (s.Detail == BackgroundJob ? "Background job · " : "Running · ") + Span(age);
                case Kind.Ready: return "";
                default: return "Idle · " + Ago(age);
            }
        }

        public const string BackgroundJob = "Background job running";

        public static string Summary(IList<Session> list)
        {
            int needs = 0, failed = 0, fresh = 0, working = 0;
            foreach (var s in list)
            {
                switch (s.Kind)
                {
                    case Kind.Needs: needs++; break;
                    case Kind.Failed: failed++; break;
                    case Kind.New: fresh++; break;
                    case Kind.Working: working++; break;
                }
            }
            var parts = new List<string>();
            if (needs > 0) parts.Add(needs + " needs you");
            if (failed > 0) parts.Add(failed + " failed");
            if (fresh > 0) parts.Add(fresh + " new");
            if (working > 0) parts.Add(working + " working");
            return parts.Count > 0 ? string.Join(" \u00b7 ", parts) : list.Count == 0 ? "No sessions" : "All idle";
        }

        // The colour the summary is written in: that of the most urgent thing on the list.
        public static Kind Top(IList<Session> list)
        {
            Kind top = Kind.Idle;
            foreach (var s in list) if (Rank(s.Kind) < Rank(top)) top = s.Kind;
            return top;
        }

        // WCAG contrast ratio of two colours.
        public static double Contrast(Color a, Color b)
        {
            double la = Lum(a), lb = Lum(b);
            return (Math.Max(la, lb) + 0.05) / (Math.Min(la, lb) + 0.05);
        }

        static double Lum(Color c)
        {
            Func<int, double> f = v => { double x = v / 255.0; return x <= 0.03928 ? x / 12.92 : Math.Pow((x + 0.055) / 1.055, 2.4); };
            return 0.2126 * f(c.R) + 0.7152 * f(c.G) + 0.0722 * f(c.B);
        }
    }

    // Which finished turns have been read: seen.txt, lines "<session> <ts>" meaning "read at this ts". Amberlight is its only
    // writer. A turn is unread unless its exact session and ts are here. What reads one: opening it from Amberlight (a click
    // that found its window or tab), a mark, a new prompt (a new ts), or its window staying in front (OpenMs, DwellMs).
    class ReadStore
    {
        readonly Dictionary<string, long> at = new Dictionary<string, long>();
        readonly Dictionary<string, long> front = new Dictionary<string, long>(); // session -> since when its window has been in front without a break
        readonly HashSet<string> latched = new HashSet<string>();                 // marked unread by you: not read again until its window has left the front

        public bool IsRead(string id, long ts) { long v; return at.TryGetValue(id, out v) && v == ts; }
        public int Count { get { return at.Count; } }

        public bool MarkRead(string id, long ts)
        {
            latched.Remove(id);
            if (IsRead(id, ts)) return false;
            at[id] = ts;
            return true;
        }

        public bool MarkUnread(string id, long ts)
        {
            latched.Add(id); // you said unread while looking at it: do not read it again until you have looked away
            if (!IsRead(id, ts)) return false;
            at.Remove(id);
            return true;
        }

        // Called at each scan for every row, whatever its state: a window has to be known to have been in front
        // before the turn ended, or it would look as if you had just opened it.
        public void Track(string id, bool inFront, long now)
        {
            if (!inFront) { front.Remove(id); latched.Remove(id); }
            else if (!front.ContainsKey(id)) front[id] = now;
        }

        // Called at each scan for a finished, unread turn. True when it has just been read.
        public bool Watch(string id, long ts, bool inFront, bool shared, long now, long idleMs)
        {
            Track(id, inFront, now);
            if (!inFront || latched.Contains(id)) return false;
            // The clock starts when the turn finished, if the window was in front already.
            long since = front[id], start = Math.Max(since, ts);
            long need = since >= ts && !shared ? Attn.OpenMs : Attn.DwellMs;
            if (now - start < need || idleMs > Attn.DwellMs) return false;
            return MarkRead(id, ts);
        }

        public void Load(string path)
        {
            try
            {
                if (!File.Exists(path)) return;
                foreach (var line in File.ReadAllLines(path))
                {
                    var p = line.Split(' ');
                    long ts;
                    if (p.Length == 2 && long.TryParse(p[1], out ts)) at[p[0]] = ts;
                }
            }
            catch { }
        }

        // Written whole to a temporary file and renamed, so a reader never meets half of it.
        public bool Save(string path, ICollection<string> live)
        {
            try
            {
                if (live != null) foreach (var k in at.Keys.Where(k => !live.Contains(k)).ToList()) at.Remove(k);
                string tmp = path + ".tmp";
                File.WriteAllLines(tmp, at.Select(kv => kv.Key + " " + kv.Value));
                if (File.Exists(path)) File.Replace(tmp, path, null); else File.Move(tmp, path);
                return true;
            }
            catch { return false; }
        }
    }

    // The inbox other programs (the phone's cloud link) use to ask for a mark: one file per request, any name ending
    // .txt, one line "read <session> <ts>" or "unread <session> <ts>". Applied at the next scan only if the ts is the
    // session's current finish; deleted after, and deleted unapplied once ten minutes old.
    static class Marks
    {
        public const long ExpireMs = 10 * 60 * 1000;

        // Returns how many marks changed. byId: the sessions as they are now.
        public static int Apply(string dir, Dictionary<string, Session> byId, ReadStore reads, long nowMs, Action<string> log)
        {
            string[] files;
            try { if (!Directory.Exists(dir)) return 0; files = Directory.GetFiles(dir, "*.txt"); } catch { return 0; }
            int changed = 0, seen = 0;
            foreach (var f in files)
            {
                if (++seen > 200) break;
                try
                {
                    var fi = new FileInfo(f);
                    long written = (long)(fi.LastWriteTimeUtc - new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalMilliseconds;
                    if (nowMs - written > ExpireMs || fi.Length > 1024) { File.Delete(f); continue; }
                    string text;
                    using (var fs = new FileStream(f, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                    using (var r = new StreamReader(fs, Encoding.UTF8)) text = r.ReadToEnd();
                    var p = text.Trim().Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
                    long ts;
                    Session s;
                    bool ok = p.Length == 3 && (p[0] == "read" || p[0] == "unread") && long.TryParse(p[2], out ts) && byId.TryGetValue(p[1], out s)
                              && s.Ts == ts && (s.State == "done" || s.State == "failed");
                    if (ok)
                    {
                        s = byId[p[1]];
                        bool did = p[0] == "read" ? reads.MarkRead(s.Id, s.Ts) : reads.MarkUnread(s.Id, s.Ts);
                        if (did) changed++;
                        s.Seen = reads.IsRead(s.Id, s.Ts);
                    }
                    if (log != null) log("mark request " + (ok ? "applied" : "dropped") + ": " + (p.Length > 0 ? p[0] : "?"));
                    File.Delete(f);
                }
                catch { /* in use or gone: the next scan tries again */ }
            }
            return changed;
        }
    }

    // Sessions that live on the account's other PCs, written by the DashLamp PC program into remote\ (the layout of
    // those files is agreed with that program). Everything in those files is untrusted text from another machine:
    // it is length-limited and control characters are stripped, nothing is interpreted, a file that is malformed or
    // too big is ignored, and a url is used only if it is https (or http://localhost). Amberlight never writes into remote\.
    static class RemoteRows
    {
        public const long FreshSec = 120;      // alive.txt older than this: the data is stale, no remote rows at all
        public const int MaxBytes = 4096, MaxFiles = 60;
        static readonly string[] States = { "needs", "failed", "done", "working", "ready" };
        static readonly string[] Apps = { "claude-code", "antigravity", "browser" };

        public static bool Fresh(string home, long nowSec)
        {
            try
            {
                string f = Path.Combine(home, "remote", "alive.txt");
                var fi = new FileInfo(f);
                if (!fi.Exists || fi.Length > 64) return false;
                long at;
                if (!long.TryParse(File.ReadAllText(f).Trim(), out at)) return false;
                return at <= nowSec + FreshSec && nowSec - at <= FreshSec; // not stale, and not from the far future either
            }
            catch { return false; }
        }

        public static bool SafeUrl(string url)
        {
            if (string.IsNullOrEmpty(url) || url.Length > 2000) return false;
            bool https = url.StartsWith("https://", StringComparison.OrdinalIgnoreCase);
            bool local = url.StartsWith("http://localhost", StringComparison.OrdinalIgnoreCase);
            if (!https && !local) return false;
            Uri u;
            if (!Uri.TryCreate(url, UriKind.Absolute, out u) || u.UserInfo.Length > 0) return false;
            return https ? u.Scheme == Uri.UriSchemeHttps : (u.Scheme == Uri.UriSchemeHttp && u.Host == "localhost");
        }

        static string Clean(object v, int max)
        {
            var s = v as string;
            if (s == null) return "";
            var sb = new StringBuilder();
            foreach (char c in s) { sb.Append(char.IsControl(c) ? ' ' : c); if (sb.Length >= max * 2) break; }
            string t = System.Text.RegularExpressions.Regex.Replace(sb.ToString(), @"\s+", " ").Trim();
            return t.Length > max ? t.Substring(0, max) : t;
        }

        static long Number(object v)
        {
            if (v is int) return (int)v;
            if (v is long) return (long)v;
            if (v is decimal) return (long)(decimal)v;
            if (v is double) { double d = (double)v; return d > 0 && d < 4e12 ? (long)d : 0; }
            return 0;
        }

        // The remote rows as Sessions (Remote = true), or none when the data is stale or missing.
        public static List<Session> Load(string home, long nowSec)
        {
            var rows = new Dictionary<string, Session>();
            if (!Fresh(home, nowSec)) return new List<Session>();
            string[] files;
            try { files = Directory.GetFiles(Path.Combine(home, "remote"), "*.json"); } catch { return new List<Session>(); }
            Array.Sort(files, StringComparer.OrdinalIgnoreCase);
            var json = new JavaScriptSerializer();
            int seen = 0;
            foreach (var f in files)
            {
                if (++seen > MaxFiles) break;
                try
                {
                    if (new FileInfo(f).Length > MaxBytes) continue;
                    string text;
                    using (var fs = new FileStream(f, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                    using (var r = new StreamReader(fs, Encoding.UTF8)) text = r.ReadToEnd();
                    var d = json.Deserialize<Dictionary<string, object>>(text);
                    if (d == null) continue;
                    object v;
                    string id = d.TryGetValue("session", out v) ? v as string : null;
                    if (id == null || !System.Text.RegularExpressions.Regex.IsMatch(id, @"^[A-Za-z0-9_.:-]{1,80}$")) continue;
                    string state = d.TryGetValue("state", out v) ? v as string : null;
                    string app = d.TryGetValue("app", out v) ? v as string : null;
                    if (Array.IndexOf(States, state) < 0 || Array.IndexOf(Apps, app) < 0) continue;
                    long since = d.TryGetValue("since", out v) ? Number(v) : 0, ts = d.TryGetValue("ts", out v) ? Number(v) : 0;
                    if (since <= 0 || ts <= 0) continue;
                    bool unread = d.TryGetValue("unread", out v) && v is bool && (bool)v;
                    string url = d.TryGetValue("url", out v) ? v as string : null;
                    string detail = Clean(d.TryGetValue("detail", out v) ? v : null, 160);
                    bool lit = state == "needs" || state == "failed";
                    var s = new Session
                    {
                        Id = "remote-" + id, Remote = true, RemoteId = id, RemoteTs = ts, Entry = "remote", FilePath = "",
                        Pc = Clean(d.TryGetValue("pc", out v) ? v : null, 40), Project = Clean(d.TryGetValue("project", out v) ? v : null, 60),
                        State = state, Since = Math.Min(since, nowSec) * 1000, Ts = Math.Min(ts, nowSec) * 1000,
                        // The cloud says what is unread; Amberlight does not look in seen.txt for these.
                        Seen = (state == "done" || state == "failed") && !unread,
                        Detail = lit ? detail : "", Task = lit ? "" : detail, Url = SafeUrl(url) ? new Uri(url).AbsoluteUri : "",
                    };
                    if (s.Pc.Length == 0) s.Pc = "other PC";
                    if (s.Project.Length == 0) s.Project = "(untitled)";
                    Session old;
                    if (!rows.TryGetValue(s.Id, out old) || old.Ts <= s.Ts) rows[s.Id] = s;
                }
                catch { /* malformed or mid-write: ignored */ }
            }
            return rows.Values.ToList();
        }

        // Mark read / unread for a remote row goes out as a request in remote-marks\ for the DashLamp PC program.
        // One line, written under a temporary name and renamed into place. Returns the file written, or null.
        public static string WriteMark(string dir, string verb, Session s)
        {
            if (!s.Remote || (verb != "read" && verb != "unread")) return null;
            try
            {
                Directory.CreateDirectory(dir);
                string name = "m-" + DateTime.UtcNow.Ticks + "-" + Guid.NewGuid().ToString("N").Substring(0, 6);
                string tmp = Path.Combine(dir, name + ".tmp"), final = Path.Combine(dir, name + ".txt");
                File.WriteAllText(tmp, verb + " " + s.RemoteId + " " + s.RemoteTs + "\n", new UTF8Encoding(false));
                File.Move(tmp, final);
                return final;
            }
            catch { return null; }
        }

        // Unsent requests older than ten minutes are deleted.
        public static void Prune(string dir)
        {
            try
            {
                if (!Directory.Exists(dir)) return;
                foreach (var f in Directory.GetFiles(dir))
                    if (DateTime.UtcNow - File.GetLastWriteTimeUtc(f) > TimeSpan.FromMinutes(10)) File.Delete(f);
            }
            catch { }
        }
    }

    // Level 1 (needs you, failed) gets a toast and a taskbar flash; level 2 (new results) gets neither, only colour and counts.
    // One alert per event, however many scans see it. Pure: Board does the showing.
    class Alerts
    {
        public bool Level1 = true, Level2 = true;      // Level2: new results count on the taskbar badge and the tray icon
        public int QuietFrom = -1, QuietTo = -1;        // minutes after midnight; -1: no quiet hours
        public readonly HashSet<string> Muted = new HashSet<string>(), Watched = new HashSet<string>();
        public bool Dirty;                              // Watched changed: the settings want saving
        readonly HashSet<string> handled = new HashSet<string>();
        bool primed;

        public static bool InQuiet(int from, int to, int minute)
        {
            if (from < 0 || to < 0 || from == to) return false;
            return from < to ? minute >= from && minute < to : minute >= from || minute < to;
        }

        public bool Quiet(DateTime local) { return InQuiet(QuietFrom, QuietTo, local.Hour * 60 + local.Minute); }

        public static bool ParseQuiet(string v, out int from, out int to)
        {
            from = to = -1;
            var m = System.Text.RegularExpressions.Regex.Match(v ?? "", @"^(\d{1,2}):(\d{2})-(\d{1,2}):(\d{2})$");
            if (!m.Success) return false;
            int a = int.Parse(m.Groups[1].Value) * 60 + int.Parse(m.Groups[2].Value), b = int.Parse(m.Groups[3].Value) * 60 + int.Parse(m.Groups[4].Value);
            if (a >= 1440 || b >= 1440) return false;
            from = a; to = b;
            return true;
        }

        public string QuietText { get { return QuietFrom < 0 ? "off" : string.Format("{0:00}:{1:00}-{2:00}:{3:00}", QuietFrom / 60, QuietFrom % 60, QuietTo / 60, QuietTo % 60); } }

        // fresh: every session whose lit state is new since the last call (the strip pulses them).
        // Returns the ones to toast and flash for. The first call only learns what is already there.
        public List<Session> Decide(IList<Session> list, DateTime local, out List<Session> fresh)
        {
            fresh = new List<Session>();
            var alert = new List<Session>();
            bool quiet = Quiet(local);
            foreach (var s in list)
            {
                Kind k = s.Kind;
                if (!Attn.Lit(k)) continue;
                // A question is one event for as long as it stays open; a finish is one event per finish.
                string key = s.Id + "|" + (k == Kind.Needs ? s.Since : s.Ts) + "|" + k;
                if (!handled.Add(key) || !primed) continue;
                fresh.Add(s);
                bool watched = k != Kind.Needs && Watched.Contains(s.Id);
                if (watched) { Watched.Remove(s.Id); Dirty = true; } // the watch lasts for one finish
                bool level1 = k == Kind.Needs || k == Kind.Failed || watched;
                if (!level1 || !Level1 || quiet || s.Front) continue;
                if (Muted.Contains(s.Id) && !watched) continue;
                alert.Add(s);
            }
            primed = true;
            if (handled.Count > 4000) { handled.Clear(); primed = false; } // start again from what is there
            return alert;
        }
    }


    class Board : Form
    {
        public static readonly Color Amber = Attn.Amber, Red = Attn.Red, Blue = Attn.Blue, Green = Attn.Green, Grey = Attn.Grey;
        public static string HomeOverride;                     // --home: a scratch data folder (test runs)
        internal static bool Isolated { get { return HomeOverride != null; } }
        const TextFormatFlags One = RowKit.One;
        const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        const string RunName = "Amberlight";
        const long DayMs = 24L * 3600 * 1000;
        const long QuietMs = 15L * 60 * 1000; // Antigravity: "working" with nothing written for this long has stopped
        const long ApproveMs = 10 * 1000;     // Antigravity: a tool that has not started this long after being asked for
        const long ApproveSlowMs = 90 * 1000; // the same, for the tools that take their time (web, images, subagents)
        static readonly string[] SlowTools = { "search_web", "read_url_content", "webview_browser", "generate_image", "invoke_subagent", "manage_subagents", "schedule" };
        static readonly string AntigravityDir =
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".gemini", "antigravity");

        readonly string home, statusDir, iniPath, seenPath, orderPath, marksDir, parkDir, remoteMarksDir;
        readonly StripOptions opt = new StripOptions();
        List<string> order = new List<string>(); // projects in the order the owner dragged them into; empty: by name
        Strip strip;
        bool hotkeyOn, hotkeyHeld;
        int nextRank = -1;     // where NextWaiting last went: its rank, since when, and its id
        long nextSince;
        string nextId = "";
        IntPtr menuBack, menuFrom;               // the window that was in front when a menu opened from the strip (menuFrom outlives the menu)
        readonly uint quitMsg = Program.Signal("Quit"), showMsg = Program.Signal("Show");
        readonly Dictionary<string, Transcript> transcripts = new Dictionary<string, Transcript>(StringComparer.OrdinalIgnoreCase);
        readonly Dictionary<string, long> hidden = new Dictionary<string, long>(); // an Antigravity row you removed, until it moves again
        readonly HashSet<string> offBoard = new HashSet<string>(); // Antigravity conversations that are not the one on show
        readonly System.Windows.Forms.Timer timer = new System.Windows.Forms.Timer();
        readonly NotifyIcon tray = new NotifyIcon();
        readonly JavaScriptSerializer json = new JavaScriptSerializer();
        readonly Dictionary<string, Session> lastGood = new Dictionary<string, Session>();
        readonly ReadStore reads = new ReadStore();
        readonly Alerts alerts = new Alerts();
        internal bool remoteOn = true;    // list the sessions of the account's other PCs
        internal bool sortUrgency;      // opt-in: needs you, failed, new, working, idle. Off (the default): the owner's own fixed order
        List<Session> sessions = new List<Session>();
        bool keepOnTop, quitting, flashing, startMin, userResizing;
        bool autoHeight = true, fitting; // autoHeight: the window grows and shrinks with the session count
        int fitH = -1, scrollY;          // fitH: the client height FitHeight last set, to tell our resizes from the owner's drags
        readonly bool demo;
        List<Session> demoSessions;
        string appliedSig;
        int hover = -1, dpi = 96;
        float scale = 1f;
        RowKit kit;
        Font fSmall, fHead;
        int pad, rowH, headH;
        Rectangle? savedBounds;
        ITaskbarList3 taskbar;
        readonly uint taskbarCreatedMsg;
        IntPtr overlayIcon = IntPtr.Zero, trayIcon = IntPtr.Zero;
        string balloonSessionId;
        ContextMenuStrip boardMenu, rowMenu;
        Session menuSession;

        public Board(bool startMinimized, bool demoMode, bool demoStrip)
        {
            startMin = startMinimized;
            demo = demoMode;
            home = HomeOverride ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Amberlight");
            statusDir = Path.Combine(home, "status");
            iniPath = Path.Combine(home, "board.ini");
            seenPath = Path.Combine(home, "seen.txt");
            orderPath = Path.Combine(home, "order.txt");
            marksDir = Path.Combine(home, "marks");
            parkDir = Path.Combine(home, "parked");
            remoteMarksDir = Path.Combine(home, "remote-marks");
            if (!demo) { Directory.CreateDirectory(statusDir); PruneParked(); }
            opt.On = !demo || demoStrip;

            Text = "Amberlight";
            BackColor = Theme.Bg;
            ForeColor = Theme.Fg;
            DoubleBuffered = true;
            ResizeRedraw = true;
            // The maximize box stays on: Windows Snap (Win+arrows, snap layouts, drag to an edge) skips windows without it.
            StartPosition = FormStartPosition.Manual;
            KeyPreview = true;
            Icon = Art.AppIcon();

            ApplyDpi(Native.DpiOf(Handle));
            if (demo) demoSessions = MakeDemo();
            else { LoadIni(); reads.Load(seenPath); LoadOrder(); }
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
            tray.Visible = !demo && !Isolated; // a test copy leaves no icon in the owner's tray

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
            var oldKit = kit;
            var oldHead = fHead;
            kit = new RowKit(dpi);
            fSmall = kit.Small;
            fHead = new Font("Segoe UI Semibold", 11.5f * dpi / 72f, GraphicsUnit.Pixel);
            if (oldKit != null) oldKit.Dispose();
            if (oldHead != null) oldHead.Dispose();
            pad = kit.Pad;
            rowH = kit.RowH;
            headH = TextRenderer.MeasureText("Ag", fHead, Size.Empty, TextFormatFlags.NoPadding).Height + pad * 2;
            MinimumSize = new Size(S(420), 0);
            appliedSig = null; // redraw badges at the new size
        }
        internal static long Now() { return (long)(DateTime.UtcNow - new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalMilliseconds; }

        internal List<Session> Sessions { get { return sessions; } }
        internal bool Demo { get { return demo; } }
        internal bool NoReserve { get { return demo || Isolated; } } // a demo or a test copy never takes room on a screen
        internal bool MenuOpen { get { return boardMenu.Visible || rowMenu.Visible; } }
        internal StripOptions Options { get { return opt; } }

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
            // The strip goes where the list was, the first time: that is the screen the owner watches it on.
            if (opt.Screen.Length == 0) opt.Screen = (savedBounds.HasValue ? Screen.FromRectangle(Bounds) : Screen.PrimaryScreen).DeviceName;
            Scan();
            timer.Start();
            // With the strip on show the list waits on the taskbar until it is asked for.
            if (startMin || opt.On) WindowState = FormWindowState.Minimized;
            if (opt.On) { strip = new Strip(this); strip.Show(); }
            SetHotkey(hotkeyOn);
        }

        // Turns the strip on or off. Off, the list comes back; on, the list goes to the taskbar.
        void SetStrip(bool on)
        {
            opt.On = on;
            if (on && strip == null)
            {
                strip = new Strip(this);
                strip.Show();
                WindowState = FormWindowState.Minimized;
            }
            else if (!on && strip != null)
            {
                var old = strip;
                strip = null;
                old.Shut();
                ShowBoard();
            }
            SaveIni();
        }

        // Ctrl+Alt+N from anywhere goes to the next session that waits on you. Off unless the owner turns it on:
        // a system-wide key is taken from every other program.
        void SetHotkey(bool on)
        {
            if (demo) return;
            if (hotkeyHeld) { Native.UnregisterHotKey(Handle, 1); hotkeyHeld = false; }
            if (on)
            {
                hotkeyHeld = Native.RegisterHotKey(Handle, 1, 0x0001 /*ALT*/ | 0x0002 /*CTRL*/ | 0x4000 /*no repeat*/, (uint)Keys.N);
                if (!hotkeyHeld) tray.ShowBalloonTip(6000, "Ctrl+Alt+N is taken", "Another program already uses that key, so Amberlight left it alone.", ToolTipIcon.None);
            }
            hotkeyOn = on && hotkeyHeld;
        }

        protected override void WndProc(ref Message m)
        {
            // A name that could not be registered is 0, which is also WM_NULL: never act on that.
            if (quitMsg != 0 && m.Msg == (int)quitMsg) { Quit(); return; }
            if (showMsg != 0 && m.Msg == (int)showMsg) { if (!demo) ShowBoard(); return; }
            if (m.Msg == 0x0312 /*WM_HOTKEY*/) { NextWaiting(); return; }
            // Windows went light or dark, or the accent colour changed: follow it.
            if (m.Msg == 0x001A /*WM_SETTINGCHANGE*/ || m.Msg == 0x0320 /*WM_DWMCOLORIZATIONCOLORCHANGED*/)
            {
                Theme.Load();
                BackColor = Theme.Bg;
                ForeColor = Theme.Fg;
                Invalidate();
                if (strip != null) strip.Repaint();
            }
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
            base.OnFormClosing(e);
        }

        // Taken down here, not in OnFormClosing: Windows asks every window before a shutdown or sign-out, and if
        // that is then cancelled the app lives on and still needs its strip, its key and its tray icon.
        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            if (hotkeyHeld) { Native.UnregisterHotKey(Handle, 1); hotkeyHeld = false; }
            if (strip != null) { var old = strip; strip = null; old.Shut(); } // gives the screen edge back
            tray.Visible = false;
            base.OnFormClosed(e);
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

        internal void Scan()
        {
            if (demo)
            {
                demoSessions.Sort(BySlot);
                sessions = demoSessions;
                ApplyStatus();
                FitHeight();
                Invalidate();
                if (strip != null) strip.Sync(null);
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
                // A finish you have not read is parked, not thrown away: a resume of the session brings it back.
                bool stale = now - s.Ts > DayMs && !s.IsBrowser && (s.Pid <= 0 || procs.Count == 0);
                if (stale || IsDead(s, procs)) { Park(s, f); lastGood.Remove(f); continue; }
                list.Add(s);
            }
            if (!Isolated) { ScanAntigravity(list, procs); MatchWindows(list, procs); }
            IntPtr fg = Native.GetForegroundWindow();

            // What is read. These make a finished turn read: opening it from here (Opened), a mark (menu, or a request
            // in marks\), a new prompt (a new ts), and its window staying in front with you at the keyboard: 3 seconds
            // if you brought it forward after the finish, 15 if it was there already or other sessions share it.
            var byId = new Dictionary<string, Session>();
            foreach (var s in list) byId[s.Id] = s;
            bool readChanged = Marks.Apply(marksDir, byId, reads, now, Log) > 0;
            long idle = Native.IdleMs();
            foreach (var s in list)
            {
                s.Front = s.IsBrowser ? BrowserFront(s, fg, procs) : Looking(s, fg);
                s.Seen = false;
                reads.Track(s.Id, s.Front, now);
                if (s.State != "done" && s.State != "failed") continue;
                if (reads.IsRead(s.Id, s.Ts)) { s.Seen = true; continue; }
                if (s.State == "done" && s.Asks) continue; // a question is not read away: only your answer ends it
                bool shared = !s.IsBrowser && !s.IsAntigravity && s.Window != IntPtr.Zero && list.Any(o => o != s && o.Window == s.Window);
                if (reads.Watch(s.Id, s.Ts, s.Front, shared, now, idle)) { s.Seen = true; readChanged = true; }
            }
            // Sessions of the other PCs: the cloud decides what is unread, so they skip the read rules above.
            if (remoteOn) list.AddRange(RemoteRows.Load(home, now / 1000));
            RemoteRows.Prune(remoteMarksDir);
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
            if (readChanged) SaveSeen();

            List<Session> fresh;
            var toast = alerts.Decide(list, DateTime.Now, out fresh);
            if (alerts.Dirty) { alerts.Dirty = false; SaveIni(); }

            // Once the owner has put things in an order, a project seen for the first time joins at the end,
            // the way a new browser tab does, and nothing that was placed moves.
            if (order.Count > 0)
            {
                bool added = false;
                foreach (var s in list)
                {
                    if (s.Remote) continue; // remote rows follow the local ones, in their own order
                    string k = Key(s);
                    if (order.Contains(k)) continue;
                    order.Add(k);
                    added = true;
                }
                if (added) SaveOrder();
            }
            list.Sort(BySlot);
            sessions = list;
            if (toast.Count > 0) Announce(toast);
            ApplyStatus();
            FitHeight();
            if (hover >= sessions.Count) hover = -1;
            Invalidate();
            if (strip != null) strip.Sync(fresh);
        }

        // ---------- order ----------

        // Rows are placed by project: every session of one project sits together and moves together.
        internal static string Key(Session s) { return s.Project.ToLowerInvariant(); }

        // The owner's order first; what they have not placed goes by name, as the whole list does until they drag something.
        int BySlot(Session a, Session b)
        {
            if (sortUrgency)
            {
                int u = Attn.Urgency(a, b);
                if (u != 0) return u;
            }
            if (a.Remote != b.Remote) return a.Remote ? 1 : -1; // remote chips come after the local ones
            if (a.Remote)
            {
                int rc = string.Compare(a.Pc, b.Pc, StringComparison.OrdinalIgnoreCase);
                if (rc == 0) rc = string.Compare(a.Project, b.Project, StringComparison.OrdinalIgnoreCase);
                return rc != 0 ? rc : a.Id.CompareTo(b.Id);
            }
            string ka = Key(a), kb = Key(b);
            if (ka != kb)
            {
                int ia = order.IndexOf(ka), ib = order.IndexOf(kb);
                if (ia != ib) return ia < 0 ? 1 : ib < 0 ? -1 : ia.CompareTo(ib);
            }
            int c = string.Compare(a.Project, b.Project, StringComparison.OrdinalIgnoreCase);
            return c != 0 ? c : a.Id.CompareTo(b.Id);
        }

        // A chip was dragged: its project goes in front of another one's, or to the end (before == null).
        internal void Reorder(Session moved, Session before)
        {
            if (order.Count == 0) order = sessions.Select(Key).Distinct().ToList(); // the first drag starts from what is on screen
            string k = Key(moved), b = before == null ? null : Key(before);
            if (k == b) return;
            order.Remove(k);
            int at = b == null ? -1 : order.IndexOf(b);
            if (at < 0) order.Add(k); else order.Insert(at, k);
            SaveOrder();
            Scan();
        }

        void LoadOrder()
        {
            try { if (File.Exists(orderPath)) order = File.ReadAllLines(orderPath).Where(l => l.Length > 0).Distinct().ToList(); }
            catch { }
        }

        void SaveOrder()
        {
            if (demo) return;
            try
            {
                // Projects that are gone keep their place for when they come back, up to a point.
                var live = new HashSet<string>(sessions.Select(Key));
                for (int i = 0; order.Count > 300 && i < order.Count; ) { if (live.Contains(order[i])) i++; else order.RemoveAt(i); }
                if (order.Count == 0) File.Delete(orderPath); else File.WriteAllLines(orderPath, order);
            }
            catch { }
        }

        // The session that has waited on you longest, then on each further call the next longest, round again.
        internal void NextWaiting()
        {
            var waiting = sessions.Where(s => s.Waiting).OrderBy(s => Attn.Rank(s.Kind)).ThenBy(s => s.Since).ThenBy(s => s.Id, StringComparer.Ordinal).ToList();
            if (waiting.Count == 0) return;
            // Going to a new result reads it, so it is no longer on this list the next time: carry on from the place
            // it had, not from the top.
            var next = waiting.FirstOrDefault(s => Attn.Rank(s.Kind) > nextRank || (Attn.Rank(s.Kind) == nextRank
                && (s.Since > nextSince || (s.Since == nextSince && string.CompareOrdinal(s.Id, nextId) > 0)))) ?? waiting[0];
            nextRank = Attn.Rank(next.Kind);
            nextSince = next.Since;
            nextId = next.Id;
            Jump(next);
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
                    Ran = Num(d, "ran"),
                    Bg = Num(d, "bg"),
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

        // A browser chat tab is in front when the foreground window is its browser's and shows this tab's title.
        static bool BrowserFront(Session s, IntPtr fg, Dictionary<uint, ProcInfo> procs)
        {
            if (s.TabTitle.Length == 0 || fg == IntPtr.Zero) return false;
            if (!TitleOf(fg).StartsWith(s.TabTitle + " ", StringComparison.Ordinal)) return false;
            uint owner;
            Native.GetWindowThreadProcessId(fg, out owner);
            return Family(s, procs).Contains(owner);
        }

        static string TitleOf(IntPtr h)
        {
            var sb = new StringBuilder(512);
            Native.GetWindowText(h, sb, sb.Capacity);
            return sb.ToString();
        }

        // The helper's process and the ones above it, up to the browser: what a browser window of this tab belongs to.
        static HashSet<uint> Family(Session s, Dictionary<uint, ProcInfo> procs)
        {
            var family = new HashSet<uint>();
            uint pid = (uint)s.Pid;
            for (int depth = 0; depth < 5 && pid != 0 && family.Add(pid); depth++)
            {
                ProcInfo p;
                if (!procs.TryGetValue(pid, out p) || StopAt.Contains(p.Exe.ToLowerInvariant())) { family.Remove(pid); break; }
                pid = p.Parent;
            }
            return family;
        }

        // A finish nobody has read is kept for when its session comes back; anything else is deleted.
        void Park(Session s, string f)
        {
            bool keep = !demo && (s.State == "done" || s.State == "failed") && !s.IsBrowser && !reads.IsRead(s.Id, s.Ts);
            if (keep)
            {
                try
                {
                    Directory.CreateDirectory(parkDir);
                    string dst = Path.Combine(parkDir, Path.GetFileName(f));
                    if (File.Exists(dst)) File.Delete(dst);
                    File.Move(f, dst);
                    return;
                }
                catch { }
            }
            TryDelete(f);
        }

        void PruneParked()
        {
            try
            {
                if (!Directory.Exists(parkDir)) return;
                foreach (var f in Directory.GetFiles(parkDir))
                    if (DateTime.UtcNow - File.GetLastWriteTimeUtc(f) > TimeSpan.FromDays(7)) File.Delete(f);
            }
            catch { }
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
                if (old) Age(s);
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

        // A conversation untouched for a day: what was still going has stopped, but a finish stays unread until you read it.
        internal static void Age(Session s) { if (s.State != "done") s.State = "ready"; }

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

        // One toast and one taskbar flash for the events Alerts chose (level 1: needs you, failed, or a watched finish).
        void Announce(List<Session> alert)
        {
            if (alert.Count == 0) return;
            if (Native.GetForegroundWindow() != Handle) Flash(true);
            string title, text;
            if (alert.Count == 1)
            {
                var s = alert[0];
                Kind k = s.Kind;
                title = s.Project + (k == Kind.Needs ? " needs you" : k == Kind.Failed ? " failed" : " finished");
                text = k == Kind.New ? FirstOf(s.Conversation, s.Task) : Join(s.Detail, s.Conversation);
                balloonSessionId = s.Id;
            }
            else
            {
                title = alert.Count + " sessions need your attention";
                text = string.Join(", ", alert.Select(s => s.Project));
                balloonSessionId = null;
            }
            tray.ShowBalloonTip(8000, title, FirstOf(text, "Click to jump to it"), ToolTipIcon.None);
        }

        void ApplyStatus()
        {
            int needs = sessions.Count(s => s.Kind == Kind.Needs), failed = sessions.Count(s => s.Kind == Kind.Failed);
            int fresh = sessions.Count(s => s.Kind == Kind.New), working = sessions.Count(s => s.Working);
            int badgeNew = alerts.Level2 ? fresh : 0; // level 2 off: new results stay blue on the rows but are not counted on the badge
            if (needs + failed == 0 && flashing) Flash(false);
            string sig = needs + "/" + failed + "/" + badgeNew + "/" + fresh + "/" + working + "/" + sessions.Count;
            if (sig == appliedSig) return;
            appliedSig = sig;

            string summary = Attn.Summary(sessions);
            Text = needs + failed + fresh > 0 ? "Amberlight (" + summary + ")" : "Amberlight";
            Kind top = needs > 0 ? Kind.Needs : failed > 0 ? Kind.Failed : badgeNew > 0 ? Kind.New : working > 0 ? Kind.Working : Kind.Idle;
            Color c = Attn.Fill(top);
            int n = needs + failed + badgeNew;
            if (n == 0) n = working;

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
                IntPtr ov = top != Kind.Idle ? Art.StatusIcon(c, n, iconPx) : IntPtr.Zero;
                taskbar.SetOverlayIcon(Handle, ov, summary);
                if (overlayIcon != IntPtr.Zero) Native.DestroyIcon(overlayIcon);
                overlayIcon = ov;
                if (needs > 0 || failed > 0 || working > 0)
                {
                    taskbar.SetProgressValue(Handle, 100, 100);
                    taskbar.SetProgressState(Handle, needs > 0 ? TBPF.PAUSED : failed > 0 ? TBPF.ERROR : TBPF.NORMAL); // yellow : red : green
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
                mk("export-job", "claude-vscode", "failed", "API error: rate limit", "Nightly export", "Run the nightly export and compare the row counts.", 25 * 60),
                mk("firmware", "claude-vscode", "working", "", "Port the display driver to the new board", "Port the display driver to the rev C board and keep the old one building.", 41 * 60),
                mk("Gemini", "browser", "done", "", "", "Compare three ways to cache search results", 65 * 60),
                mk("legacy-importer", "cli", "done", "", "Tidy the importer tests", "Tidy the importer tests.", 5 * 3600),
                mk("mobile-app", "claude-vscode", "done", "Should the sync queue survive a sign-out?", "Offline sync design", "Design offline sync for the notes screen.", 2 * 60),
                mk("scratch-pad", "claude-vscode", "ready", "", "", "", 0),
            };
            list[6].Browser = "Chrome";
            list[7].Seen = true;  // finished, and read
            list[8].Asks = true;  // finished on a question: it waits until you answer
            return list;
        }

        // Opens a remote row's DashLamp page: handed to Windows as a URL (never as a command line), and only if it is https
        // (or http://localhost). Tests swap UrlOpener so nothing is launched.
        internal static Action<string> UrlOpener = url =>
        {
            try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); } catch { }
        };

        internal static bool OpenUrl(string url)
        {
            if (!RemoteRows.SafeUrl(url)) return false;
            UrlOpener(url);
            return true;
        }

        internal void Jump(Session s)
        {
            if (demo) return;
            if (s.Remote) { Log("jump remote: " + (OpenUrl(s.Url) ? "opened its DashLamp page" : "no usable address")); return; }
            if (s.IsBrowser)
            {
                string failed = JumpToTab(s);
                Log("jump " + s.Project + " (" + s.Browser + "): " + (failed ?? "asked for tab " + s.TabId));
                if (failed == null) Opened(s);
            }
            else if (s.Window != IntPtr.Zero && Native.IsWindow(s.Window))
            {
                Log("jump " + s.Project + " -> 0x" + s.Window.ToInt64().ToString("X") + ": " + Native.Focus(s.Window));
                Opened(s);
            }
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
            if (strip != null) strip.Sync(null);
        }

        // You opened this row's window or tab from here, so a new result or a failure in it is read. A question is not:
        // only your answer ends that. A click that found nothing to open does not get this far.
        internal void Opened(Session s)
        {
            if (s.Remote || (s.Kind != Kind.New && s.Kind != Kind.Failed)) return;
            s.Seen = true;
            if (reads.MarkRead(s.Id, s.Ts)) SaveSeen();
        }

        // Browser tabs: the helper that wrote the row listens on a pipe and has the extension switch to the tab.
        // Null when it was asked; else why not.
        string JumpToTab(Session s)
        {
            Native.AllowSetForegroundWindow(-1); // we were just clicked, so we can let the browser bring its window forward
            string failed = TellTab(s, "jump");
            if (failed != null) return failed;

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
            return null;
        }

        // Sends one request about a tab ("jump", "close") to the helper that reported it. Null when it went; else why not.
        static string TellTab(Session s, string cmd)
        {
            try
            {
                using (var pipe = new NamedPipeClientStream(".", "amberlight-browser-" + s.Pid, PipeDirection.Out))
                {
                    pipe.Connect(700);
                    byte[] line = Encoding.UTF8.GetBytes("{\"cmd\":\"" + cmd + "\",\"tab\":" + s.TabId + "}\n");
                    pipe.Write(line, 0, line.Length);
                }
                return null;
            }
            catch (Exception ex) { return "the browser helper did not answer (" + ex.GetType().Name + ")"; }
        }

        // What "close" would close for this row, as the menu words it; "" when there is nothing to close.
        static string CloseWhat(Session s)
        {
            if (s.IsBrowser) return "Close tab";
            if (s.Window == IntPtr.Zero || !Native.IsWindow(s.Window)) return "";
            return s.IsAntigravity ? "Close Antigravity" : s.IsVsCode ? "Close its VS Code window" : "Close its terminal window";
        }

        // Asks the row's window (or tab) to close, the way its own X would: the app it belongs to still gets to
        // ask about unsaved work. A session in the middle of a turn would lose it, so that one is checked first.
        void CloseSession(Session s)
        {
            s = sessions.FirstOrDefault(x => x.Id == s.Id) ?? s; // the menu may have been open a while: go by what is true now
            if (demo || CloseWhat(s).Length == 0) return;
            // One window can hold several sessions (terminal tabs, two chats in a VS Code window), and they all go with it.
            var busy = sessions.Where(x => x.Working && (x == s || (!s.IsBrowser && !x.IsBrowser && x.Window == s.Window))).Select(x => x.Project).Distinct().ToList();
            if (busy.Count > 0)
            {
                IntPtr back = menuFrom;
                var answer = MessageBox.Show(string.Join(", ", busy) + (busy.Count == 1 ? " is" : " are") + " still working. Close anyway?", "Amberlight",
                    MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2, (MessageBoxOptions)0x50000 /*in front, on top*/);
                // The question took the foreground from the strip and gave it back there: pass it on to where it was.
                if (strip != null && Native.GetForegroundWindow() == strip.Handle && Native.IsWindow(back)) Native.SetForegroundWindow(back);
                if (answer != DialogResult.Yes) return;
            }
            if (s.IsBrowser) Log("close " + s.Project + " (" + s.Browser + ") tab " + s.TabId + ": " + (TellTab(s, "close") ?? "asked"));
            else
            {
                Native.PostMessage(s.Window, 0x0010 /*WM_CLOSE*/, IntPtr.Zero, IntPtr.Zero);
                Log("close " + s.Project + " -> 0x" + s.Window.ToInt64().ToString("X"));
            }
        }

        // The strip never takes the keyboard, so a menu opened from it would not close on a click elsewhere.
        // It borrows the foreground for as long as the menu is up and hands it back after.
        internal void ShowMenu(Session s, Point screen, IntPtr from)
        {
            menuSession = s;
            menuBack = menuFrom = Native.GetForegroundWindow();
            Native.SetForegroundWindow(from);
            (s != null ? rowMenu : boardMenu).Show(screen);
        }

        void MenuClosed(object sender, ToolStripDropDownClosedEventArgs e)
        {
            IntPtr back = menuBack;
            menuBack = IntPtr.Zero;
            if (back == IntPtr.Zero || strip == null) return;
            // Posted, so what the chosen item does (a jump, say) happens first and keeps whatever it brought forward.
            BeginInvoke((Action)(() =>
            {
                if (strip != null && Native.GetForegroundWindow() == strip.Handle && Native.IsWindow(back)) Native.SetForegroundWindow(back);
            }));
        }

        // The browser window whose active tab is this session: owned by an ancestor of the helper, titled "<tab> - <browser>".
        static IntPtr BrowserWindow(Session s)
        {
            if (s.TabTitle.Length == 0) return IntPtr.Zero;
            var family = Family(s, Native.Processes());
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
            if (s.Remote) return; // its file is DashLamp's
            if (s.IsAntigravity) { hidden[s.Id] = s.Ts; return; }
            TryDelete(s.FilePath);
            lastGood.Remove(s.FilePath);
        }

        void BuildMenus()
        {
            boardMenu = new ContextMenuStrip();
            var show = new ToolStripMenuItem("Show the full list", null, (s, e) => ShowBoard());

            // The strip: where it sits and how it behaves there.
            var stripOn = new ToolStripMenuItem("Taskbar along a screen edge", null, (s, e) => SetStrip(!opt.On));
            var dockTo = new ToolStripMenuItem("Put the taskbar on");
            var pin = new ToolStripMenuItem("Other windows make room for the taskbar", null, (s, e) =>
            {
                opt.Pin = !opt.Pin;
                if (opt.Pin) opt.Hide = false; // a hidden strip has no room to keep
                StripChanged();
            });
            var hide = new ToolStripMenuItem("Hide the taskbar until the mouse reaches its edge", null, (s, e) =>
            {
                opt.Hide = !opt.Hide;
                if (opt.Hide) opt.Pin = false;
                StripChanged();
            });
            var stripTop = new ToolStripMenuItem("Keep the taskbar on top", null, (s, e) => { opt.OnTop = !opt.OnTop; StripChanged(); });
            var twoRows = new ToolStripMenuItem("A second row when the sessions do not fit in one", null, (s, e) => { opt.TwoRows = !opt.TwoRows; StripChanged(); });
            var byName = new ToolStripMenuItem("Put the sessions back in name order", null, (s, e) => { order.Clear(); SaveOrder(); Scan(); });
            var hotkey = new ToolStripMenuItem("Ctrl+Alt+N goes to the next one waiting", null, (s, e) => { SetHotkey(!hotkeyOn); SaveIni(); });

            var top = new ToolStripMenuItem("Keep the list on top", null, (s, e) => { keepOnTop = !keepOnTop; TopMost = keepOnTop; SaveIni(); });
            var fit = new ToolStripMenuItem("Fit the list's height to sessions", null, (s, e) =>
            {
                autoHeight = !autoHeight;
                fitH = -1; // forget the old height so the next resize isn't mistaken for the owner's
                FitHeight();
                SaveIni();
            });
            var lvl1 = new ToolStripMenuItem("Toast and taskbar flash when one needs you or fails", null, (s, e) => { alerts.Level1 = !alerts.Level1; SaveIni(); });
            var lvl2 = new ToolStripMenuItem("Count new results on the taskbar badge", null, (s, e) => { alerts.Level2 = !alerts.Level2; appliedSig = null; SaveIni(); Scan(); });
            var quiet = new ToolStripMenuItem("Quiet hours (no toast, no flash)");
            foreach (var spec in new[] { "off", "22:00-07:00", "21:00-08:00", "23:00-06:00", "00:00-08:00" })
            {
                string v = spec;
                var item = new ToolStripMenuItem(v == "off" ? "Off" : v.Replace("-", " to "), null, (s, e) =>
                {
                    int f, t;
                    if (Alerts.ParseQuiet(v, out f, out t)) { alerts.QuietFrom = f; alerts.QuietTo = t; } else alerts.QuietFrom = alerts.QuietTo = -1;
                    SaveIni();
                });
                item.Tag = v;
                quiet.DropDownItems.Add(item);
            }
            var remoteItem = new ToolStripMenuItem("Show sessions from my other PCs", null, (s, e) => { remoteOn = !remoteOn; SaveIni(); Scan(); });
            var urgent = new ToolStripMenuItem("Order sessions by urgency (needs you first)", null, (s, e) => { sortUrgency = !sortUrgency; SaveIni(); Scan(); });
            var start = new ToolStripMenuItem("Start with Windows", null, (s, e) => SetStartup(!StartupOn()));
            var readAll = new ToolStripMenuItem("Mark all read", null, (s, e) => MarkAllRead());
            var clear = new ToolStripMenuItem("Clear idle sessions", null, (s, e) =>
            {
                foreach (var x in sessions.Where(x => !x.Remote && (x.Kind == Kind.Ready || x.Kind == Kind.Idle)).ToList()) Forget(x);
                Scan();
            });
            var folder = new ToolStripMenuItem("Open status folder", null, (s, e) => Process.Start("explorer.exe", statusDir));
            var quit = new ToolStripMenuItem("Quit Amberlight", null, (s, e) => Quit());
            boardMenu.Items.AddRange(new ToolStripItem[] { show, new ToolStripSeparator(), stripOn, dockTo, pin, hide, stripTop, twoRows, new ToolStripSeparator(),
                byName, hotkey, top, fit, urgent, remoteItem, new ToolStripSeparator(), lvl1, lvl2, quiet, start, new ToolStripSeparator(), readAll, clear, folder, new ToolStripSeparator(), quit });
            boardMenu.Opening += (s, e) =>
            {
                top.Checked = keepOnTop; fit.Checked = autoHeight; lvl1.Checked = alerts.Level1; lvl2.Checked = alerts.Level2; urgent.Checked = sortUrgency; remoteItem.Checked = remoteOn; start.Checked = StartupOn();
                foreach (ToolStripMenuItem q in quiet.DropDownItems) q.Checked = (string)q.Tag == alerts.QuietText;
                stripOn.Checked = opt.On; pin.Checked = opt.Pin; hide.Checked = opt.Hide; stripTop.Checked = opt.OnTop || opt.Hide; hotkey.Checked = hotkeyOn;
                dockTo.Enabled = pin.Enabled = hide.Enabled = twoRows.Enabled = opt.On;
                twoRows.Checked = opt.TwoRows;
                stripTop.Enabled = opt.On && !opt.Hide; // hidden, it has to come out over whatever is there
                byName.Enabled = order.Count > 0;
                // One entry for each edge it can take: the top and the bottom of every screen.
                dockTo.DropDownItems.Clear();
                var screens = Screen.AllScreens;
                foreach (var each in screens)
                {
                    foreach (bool edge in new[] { true, false })
                    {
                        Screen sc = each;
                        bool atTop = edge;
                        string digits = new string(sc.DeviceName.Where(char.IsDigit).ToArray());
                        string name = screens.Length == 1 ? (atTop ? "The top" : "The bottom")
                            : (atTop ? "Top of screen " : "Bottom of screen ") + digits + (sc.Primary ? " (main)" : "");
                        var item = new ToolStripMenuItem(name, null, (s2, e2) => { opt.Screen = sc.DeviceName; opt.Top = atTop; StripChanged(); });
                        item.Checked = opt.On && opt.Top == atTop && sc.DeviceName == opt.Screen;
                        dockTo.DropDownItems.Add(item);
                    }
                }
            };
            boardMenu.Closed += MenuClosed;

            rowMenu = new ContextMenuStrip();
            rowMenu.Closed += MenuClosed;
            var jump = new ToolStripMenuItem("Jump to its window", null, (s, e) => { if (menuSession != null) Jump(menuSession); });
            var read = new ToolStripMenuItem("Mark read", null, (s, e) => { if (menuSession != null) MarkRead(menuSession); });
            var unread = new ToolStripMenuItem("Mark unread", null, (s, e) => { if (menuSession != null) MarkUnread(menuSession); });
            var mute = new ToolStripMenuItem("Mute notifications for this session", null, (s, e) =>
            {
                if (menuSession == null) return;
                if (!alerts.Muted.Remove(menuSession.Id)) alerts.Muted.Add(menuSession.Id);
                SaveIni();
            });
            var watch = new ToolStripMenuItem("Watch this one (toast when it next finishes)", null, (s, e) =>
            {
                if (menuSession == null) return;
                if (!alerts.Watched.Remove(menuSession.Id)) alerts.Watched.Add(menuSession.Id);
                SaveIni();
            });
            var explore = new ToolStripMenuItem("Open project folder", null, (s, e) =>
            {
                if (menuSession != null && Directory.Exists(menuSession.ProjectDir)) Process.Start("explorer.exe", menuSession.ProjectDir);
            });
            var remove = new ToolStripMenuItem("Remove from list", null, (s, e) => { if (menuSession != null) RemoveSession(menuSession); });
            var close = new ToolStripMenuItem("Close its window", null, (s, e) => { if (menuSession != null) CloseSession(menuSession); });
            rowMenu.Items.AddRange(new ToolStripItem[] { jump, read, unread, new ToolStripSeparator(), mute, watch, new ToolStripSeparator(), explore, close, remove });
            rowMenu.Opening += (s, e) =>
            {
                bool rem = menuSession != null && menuSession.Remote;
                jump.Text = rem ? "Open on DashLamp" : "Jump to its window";
                remove.Enabled = !rem;
                var k = menuSession == null ? Kind.Idle : menuSession.Kind;
                read.Enabled = k == Kind.New || k == Kind.Failed;
                unread.Enabled = menuSession != null && menuSession.Seen && (menuSession.State == "done" || menuSession.State == "failed");
                mute.Checked = menuSession != null && alerts.Muted.Contains(menuSession.Id);
                watch.Checked = menuSession != null && alerts.Watched.Contains(menuSession.Id);
                explore.Enabled = menuSession != null && Directory.Exists(menuSession.ProjectDir);
                string what = menuSession == null || demo ? "" : CloseWhat(menuSession);
                close.Text = what.Length > 0 ? what : "Close its window";
                close.Enabled = what.Length > 0;
            };
        }

        internal void MarkRead(Session s)
        {
            if (s.Remote) { RemoteRows.WriteMark(remoteMarksDir, "read", s); return; }
            if (reads.MarkRead(s.Id, s.Ts)) { SaveSeen(); Scan(); }
        }

        internal void MarkUnread(Session s)
        {
            if (s.State != "done" && s.State != "failed") return;
            if (s.Remote) { RemoteRows.WriteMark(remoteMarksDir, "unread", s); return; }
            bool did = reads.MarkUnread(s.Id, s.Ts);
            if (did) SaveSeen();
            Scan();
        }

        // Every new result and failure; a question that is waiting is not touched.
        internal void MarkAllRead()
        {
            bool any = false;
            foreach (var x in sessions.Where(x => x.Kind == Kind.New || x.Kind == Kind.Failed))
            {
                if (x.Remote) RemoteRows.WriteMark(remoteMarksDir, "read", x);
                else any |= reads.MarkRead(x.Id, x.Ts);
            }
            if (any) SaveSeen();
            Scan();
        }

        // A strip setting changed from the menu: move or re-dock it, and remember.
        void StripChanged()
        {
            if (strip != null) strip.Place();
            SaveIni();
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

            if (sessions.Count == 0)
                TextRenderer.DrawText(g, "Sessions show up when they start or when you send them a message.", fSmall,
                    new Rectangle(pad, headH, w - pad * 2, rowH), Theme.Dim, TextFormatFlags.WordBreak | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);

            long now = Now();
            for (int i = 0; i < sessions.Count; i++)
            {
                var r = new Rectangle(0, headH + i * rowH - scrollY, w, rowH);
                if (r.Bottom <= headH) continue;
                if (r.Top > ClientSize.Height) break;
                kit.Draw(g, r, sessions[i], i == hover, now, demo);
            }

            // The header goes on last, over any row that has scrolled up underneath it.
            using (var b = new SolidBrush(Theme.Bg)) g.FillRectangle(b, 0, 0, w, headH);
            var head = new Rectangle(pad, 0, w - pad * 2, headH);
            Color hc = Attn.TextOn(Attn.Top(sessions), Theme.Light);
            bool cut = headH + sessions.Count * rowH > ClientSize.Height;
            TextRenderer.DrawText(g, sessions.Count == 0 ? "No sessions yet" : Attn.Summary(sessions), fHead, head, hc, One);
            TextRenderer.DrawText(g, cut ? "scroll to see all " + sessions.Count : "click a row to jump to it", fSmall, head, Theme.Dim,
                One | TextFormatFlags.Right);
            using (var p = new Pen(Theme.Divider)) g.DrawLine(p, 0, headH - 1, w, headH - 1);
        }

        internal static string Elapsed(long ms)
        {
            long sec = Math.Max(0, ms / 1000);
            if (sec < 60) return sec + "s";
            if (sec < 3600) return (sec / 60) + "m";
            if (sec < 86400) return (sec / 3600) + "h " + (sec % 3600 / 60).ToString("00") + "m";
            return (sec / 86400) + "d";
        }

        internal static string FirstOf(string a, string b) { return string.IsNullOrEmpty(a) ? (b ?? "") : a; }

        internal static string Join(string a, string b)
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
                if (d.TryGetValue("notify", out v)) alerts.Level1 = v != "0";
                if (d.TryGetValue("level2", out v)) alerts.Level2 = v != "0";
                if (d.TryGetValue("urgency", out v)) sortUrgency = v != "0";
                if (d.TryGetValue("remote", out v)) remoteOn = v != "0";
                int qf, qt;
                if (d.TryGetValue("quiet", out v) && Alerts.ParseQuiet(v, out qf, out qt)) { alerts.QuietFrom = qf; alerts.QuietTo = qt; }
                if (d.TryGetValue("mute", out v)) foreach (var id in v.Split(',')) if (id.Length > 0) alerts.Muted.Add(id);
                if (d.TryGetValue("watch", out v)) foreach (var id in v.Split(',')) if (id.Length > 0) alerts.Watched.Add(id);
                if (d.TryGetValue("top", out v)) keepOnTop = v == "1";
                if (d.TryGetValue("strip", out v)) opt.On = v != "0";
                if (d.TryGetValue("stripedge", out v)) opt.Top = v == "top";
                if (d.TryGetValue("stripscreen", out v)) opt.Screen = v;
                if (d.TryGetValue("strippin", out v)) opt.Pin = v != "0";
                if (d.TryGetValue("striphide", out v)) opt.Hide = v == "1";
                if (d.TryGetValue("striptop", out v)) opt.OnTop = v != "0";
                if (d.TryGetValue("striprows", out v)) opt.TwoRows = v != "1";
                if (d.TryGetValue("hotkey", out v)) hotkeyOn = v == "1";
                if (opt.Hide) opt.Pin = false;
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

        void SaveSeen()
        {
            if (demo) return;
            var live = new HashSet<string>(sessions.Select(s => s.Id));
            live.UnionWith(offBoard); // off the board, but still there: forgetting one would turn it unread again
            reads.Save(seenPath, sessions.Count > 0 ? live : null);
        }

        internal void SaveIni()
        {
            if (demo) return;
            try
            {
                var b = WindowState == FormWindowState.Normal ? Bounds : RestoreBounds;
                File.WriteAllLines(iniPath, new[]
                {
                    "x=" + b.X, "y=" + b.Y, "w=" + b.Width, "h=" + b.Height,
                    "fit=" + (autoHeight && !(IsHandleCreated && Native.Arranged(Handle)) ? "1" : "0"),
                    "top=" + (keepOnTop ? "1" : "0"), "notify=" + (alerts.Level1 ? "1" : "0"), "level2=" + (alerts.Level2 ? "1" : "0"),
                    "urgency=" + (sortUrgency ? "1" : "0"), "remote=" + (remoteOn ? "1" : "0"), "quiet=" + alerts.QuietText,
                    "mute=" + string.Join(",", alerts.Muted.Take(100)), "watch=" + string.Join(",", alerts.Watched.Take(100)),
                    "strip=" + (opt.On ? "1" : "0"), "stripedge=" + (opt.Top ? "top" : "bottom"), "stripscreen=" + opt.Screen,
                    "strippin=" + (opt.Pin ? "1" : "0"), "striphide=" + (opt.Hide ? "1" : "0"), "striptop=" + (opt.OnTop ? "1" : "0"),
                    "striprows=" + (opt.TwoRows ? "2" : "1"),
                    "hotkey=" + (hotkeyOn ? "1" : "0"),
                });
            }
            catch { }
        }
    }

    // Colours follow Windows: light or dark as the taskbar is ("Windows mode" in Settings), and the accent
    // colour for the marks the strip adds. Amber and green keep their meaning in both.
    static class Theme
    {
        public static bool Light;
        public static bool? Force; // --light / --dark: for pictures
        public static Color Bg, RowHover, Divider, Fg, Dim, PillIdle, PillIdleText, Chip, ChipHover, Accent, AmberText, GreenText, RedText, BlueText;
        public static readonly Color OnLit = Color.FromArgb(30, 30, 30); // text on an amber, red, blue or green fill, in either mode

        static Theme() { Load(); }

        public static void Load()
        {
            Light = Force.HasValue ? Force.Value : Reg(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "SystemUsesLightTheme", 0) == 1;
            if (Light)
            {
                Bg = Color.FromArgb(243, 243, 243); RowHover = Color.FromArgb(230, 230, 232); Divider = Color.FromArgb(208, 208, 212);
                Fg = Color.FromArgb(27, 27, 27); Dim = Color.FromArgb(96, 96, 102);
                PillIdle = Color.FromArgb(216, 216, 221); PillIdleText = Color.FromArgb(60, 60, 66);
                Chip = Color.FromArgb(226, 226, 230); ChipHover = Color.FromArgb(210, 210, 216);
            }
            else
            {
                Bg = Color.FromArgb(30, 30, 30); RowHover = Color.FromArgb(46, 46, 50); Divider = Color.FromArgb(52, 52, 56);
                Fg = Color.FromArgb(236, 236, 236); Dim = Color.FromArgb(150, 150, 156);
                PillIdle = Color.FromArgb(66, 68, 74); PillIdleText = Color.FromArgb(206, 206, 212);
                Chip = Color.FromArgb(46, 47, 52); ChipHover = Color.FromArgb(64, 65, 72);
            }
            AmberText = Attn.TextOn(Kind.Needs, Light); RedText = Attn.TextOn(Kind.Failed, Light);
            BlueText = Attn.TextOn(Kind.New, Light); GreenText = Attn.TextOn(Kind.Working, Light);
            int abgr = Reg(@"Software\Microsoft\Windows\DWM", "AccentColor", unchecked((int)0xFFD47800)); // stored as A B G R
            Accent = Color.FromArgb(abgr & 0xFF, (abgr >> 8) & 0xFF, (abgr >> 16) & 0xFF);
        }

        static int Reg(string key, string name, int fallback)
        {
            try
            {
                using (var k = Registry.CurrentUser.OpenSubKey(key))
                {
                    object v = k == null ? null : k.GetValue(name);
                    return v is int ? (int)v : fallback;
                }
            }
            catch { return fallback; }
        }

        public static Color Mix(Color a, Color b, float t)
        {
            t = Math.Max(0f, Math.Min(1f, t));
            return Color.FromArgb((int)(a.R + (b.R - a.R) * t), (int)(a.G + (b.G - a.G) * t), (int)(a.B + (b.B - a.B) * t));
        }
    }

    // Fonts and sizes for drawing one session as a full row, at one monitor's scaling. The list draws every
    // row with it; the strip's hover card draws one.
    class RowKit : IDisposable
    {
        public const TextFormatFlags One = TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding |
                                           TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis;
        public readonly Font Name, State, Small;
        public readonly int Pad, RowH;
        readonly int vpad, line1, line2, topH, stripe, pillW, pillH, elapsedW;
        readonly float scale;

        public RowKit(int dpi)
        {
            scale = dpi / 96f;
            float px = dpi / 72f;
            Name = new Font("Segoe UI Semibold", 14f * px, GraphicsUnit.Pixel);
            State = new Font("Segoe UI", 11.5f * px, FontStyle.Bold, GraphicsUnit.Pixel);
            Small = new Font("Segoe UI", 10.5f * px, GraphicsUnit.Pixel);
            Pad = S(12);
            stripe = S(7);
            line1 = TextRenderer.MeasureText("Ag", Name, Size.Empty, TextFormatFlags.NoPadding).Height;
            line2 = TextRenderer.MeasureText("Ag", Small, Size.Empty, TextFormatFlags.NoPadding).Height;
            topH = line1 + S(2) + line2;            // name and title, with the state and the time beside them
            vpad = S(8);                            // three lines a row: keep the rows close, so more of them fit
            RowH = vpad + topH + S(2) + line2 + vpad; // and under those, across the whole row, what you last asked
            var widest = TextRenderer.MeasureText("NEEDS YOU", State, Size.Empty, TextFormatFlags.NoPadding);
            pillW = widest.Width + S(26);
            pillH = widest.Height + S(10);
            elapsedW = Math.Max(TextRenderer.MeasureText("Finished \u00b7 59 min ago", Small, Size.Empty, TextFormatFlags.NoPadding).Width,
                                TextRenderer.MeasureText("Background job \u00b7 59 min", Small, Size.Empty, TextFormatFlags.NoPadding).Width);
        }

        int S(int v) { return (int)Math.Round(v * scale); }

        public void Dispose() { Name.Dispose(); State.Dispose(); Small.Dispose(); }

        // Finished on a question, and not yet answered: it reads NEEDS YOU. Reading it does not answer it.
        public static bool Asking(Session s) { return s.State == "done" && s.Asks; }

        public static string Label(Session s) { return Attn.Label(s.Kind); }

        // The app the session lives in: a folder name alone does not say where to look.
        public static string Where(Session s)
        {
            return s.Remote ? "remote \u00b7 " + s.Pc : s.IsBrowser ? s.Browser : s.IsAntigravity ? "" : s.IsVsCode ? "VS Code" : "Terminal";
        }

        public void Draw(Graphics g, Rectangle r, Session s, bool hot, long now, bool demo)
        {
            int w = r.Right, pad = Pad;
            Kind kind = s.Kind;
            Color c = Attn.Fill(kind);
            if (hot) using (var b = new SolidBrush(Theme.RowHover)) g.FillRectangle(b, r);
            if (s.Waiting) using (var b = new SolidBrush(Color.FromArgb(28, c))) g.FillRectangle(b, r);
            using (var b = new SolidBrush(c)) g.FillRectangle(b, r.X, r.Y, stripe, r.Height);

            bool asking = Asking(s);
            string el = Attn.Why(s, now); // why it is lit, and since when
            int y1 = r.Y + vpad;
            int xr = w - pad;
            TextRenderer.DrawText(g, el, Small, new Rectangle(xr - elapsedW, y1, elapsedW, topH), Theme.Dim, One | TextFormatFlags.Right);
            xr -= elapsedW + pad;
            // The state is a solid pill, the same size and place on every row, so one look down the column reads them all.
            var pill = new Rectangle(xr - pillW, y1 + (topH - pillH) / 2, pillW, pillH);
            bool lit = s.Waiting || s.Working;
            bool failed = kind == Kind.Failed;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (var path = Art.RoundRect(pill, pillH / 2f))
            using (var b = new SolidBrush(lit ? c : Theme.PillIdle)) g.FillPath(b, path);
            g.SmoothingMode = SmoothingMode.Default;
            TextRenderer.DrawText(g, Label(s), State, pill, lit ? Theme.OnLit : Theme.PillIdleText, One | TextFormatFlags.HorizontalCenter);
            xr -= pillW + pad;

            int x = r.X + stripe + pad;
            TextRenderer.DrawText(g, s.Project, Name, new Rectangle(x, y1, Math.Max(0, xr - x), line1),
                s.Waiting || s.Working ? Theme.Fg : Theme.Dim, One);
            string where = Where(s);
            int nameW = TextRenderer.MeasureText(g, s.Project, Name, Size.Empty, TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix).Width;
            int xw = x + nameW + S(12);
            if (where.Length > 0 && xw < xr)
                TextRenderer.DrawText(g, where, Small, new Rectangle(xw, y1, xr - xw, line1), Theme.Dim, One);

            string sub = Board.FirstOf(s.Conversation, s.Task);
            if (s.State == "needs") sub = Board.Join(s.Detail, sub);
            if (s.IsAntigravity) sub = Board.FirstOf(sub, "Untitled conversation");
            if (s.Window == IntPtr.Zero && !demo && !s.IsBrowser && !s.Remote) sub = Board.Join(sub, "window not found");
            TextRenderer.DrawText(g, sub, Small, new Rectangle(x, y1 + line1 + S(2), Math.Max(0, xr - x), line2),
                s.State == "needs" ? Theme.Fg : Theme.Dim, One);

            // The title of a chat is a few words. Your latest request says more, and gets the full width.
            string asked = s.Conversation.Length > 0 && s.Task != s.Conversation && !s.Task.StartsWith("<", StringComparison.Ordinal) ? s.Task : "";
            // When the session is the one asking, its question takes that line, in full brightness.
            TextRenderer.DrawText(g, asking || failed ? s.Detail : asked, Small, new Rectangle(x, y1 + topH + S(2), Math.Max(0, w - pad - x), line2),
                asking || failed ? Theme.Fg : Theme.Dim, One);

            using (var p = new Pen(Theme.Divider)) g.DrawLine(p, r.X + stripe, r.Bottom - 1, w, r.Bottom - 1);
        }
    }

    class StripOptions
    {
        public bool On = true, Top, Pin = true, Hide, OnTop = true, TwoRows = true;
        public string Screen = ""; // the monitor it is docked to, by device name; "" until it has been placed once
    }

    // The strip: every session as a chip, in one line along the top or bottom edge of a screen. It is another
    // view of the board's list, for when a third of a screen is too much to give it.
    class Strip : Form
    {
        class Chip
        {
            public Session S;
            public Rectangle R;
            public int NameW, ExtraW, LabelW; // what the name and the text after it would take in full; LabelW: the state's word
            public bool ShowLabel;
            public int TagW;              // the "remote · pc" tag on a chip of another PC's session
            public string Tag = "";
            public int Base;              // how much of that text the chip keeps even in a full row
            public int Name, ExtraGot, W; // what each of them got, and the whole chip
            public int Row;
            public string Extra = "";     // after the name: what a waiting chip says, or what a chip with a vague name is about
            public bool Says, ShowAge;    // Says: Extra is what a waiting chip says
        }

        const int None = -1, Grip = -2, Count = -3; // what the mouse is over, when it is not a chip
        const long PulseMs = 7000;
        const TextFormatFlags Clipped = RowKit.One | TextFormatFlags.PreserveGraphicsClipping;

        readonly Board board;
        readonly StripOptions opt;
        readonly Dock dock;
        readonly Card card;
        readonly System.Windows.Forms.Timer anim = new System.Windows.Forms.Timer(), watch = new System.Windows.Forms.Timer();
        readonly Dictionary<string, long> pulse = new Dictionary<string, long>(); // session id -> when its chip stops pulsing
        List<Chip> chips = new List<Chip>();
        Font fName, fText, fAge, fHead, fLabel;
        int dpi = 96, ageW;
        float scale = 1f;
        Rectangle gripR, countR, chipsR, home; // home: where the bar sits when it is on show
        Rectangle dropMark;                    // the line that shows where a dragged chip would land
        int rows = 1;                          // one row of chips, or two when one cannot hold them
        string splitAt = "";                   // the session whose chip starts the second row
        string head = "";
        int hot = None, down = None;
        string downId;
        Point downAt;
        long hotSince, awaySince, peekUntil;
        bool dragging, moving, concealed, placing, placeQueued, shutting, onTop;
        int scrollX, overflow;
        Session dropBefore;

        public Strip(Board owner)
        {
            board = owner;
            opt = owner.Options;
            Text = "Amberlight strip";
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            DoubleBuffered = true;
            ResizeRedraw = true;
            BackColor = Theme.Bg;
            Icon = owner.Icon;
            // Created on the monitor it will dock to, so it starts with that monitor's scaling.
            var b = Where().Bounds;
            Bounds = new Rectangle(b.Left, opt.Top ? b.Top : b.Bottom - 30, b.Width, 30);
            dock = new Dock(this);
            dock.Replace += (s, e) => QueuePlace();
            dock.FullscreenChanged += (s, e) => ApplyTop();
            card = new Card(owner.NoReserve);
            anim.Interval = 40;
            anim.Tick += (s, e) => Animate();
            watch.Interval = 100;
            watch.Tick += (s, e) => Watch();
        }

        // A tool window that never takes the keyboard: no taskbar button, not in Alt+Tab, and a click on it
        // leaves whatever you were typing in as it was.
        protected override CreateParams CreateParams
        {
            get
            {
                var cp = base.CreateParams;
                cp.ExStyle |= 0x00000080 /*TOOLWINDOW*/ | 0x08000000 /*NOACTIVATE*/;
                return cp;
            }
        }

        protected override bool ShowWithoutActivation { get { return true; } }

        int S(int v) { return (int)Math.Round(v * scale); }

        static int Measure(string text, Font f)
        {
            return TextRenderer.MeasureText(text, f, Size.Empty, TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine).Width;
        }

        void ApplyDpi(int d)
        {
            dpi = d > 0 ? d : 96;
            scale = dpi / 96f;
            var old = new[] { fName, fText, fAge, fHead, fLabel };
            float px = dpi / 72f;
            fName = new Font("Segoe UI Semibold", 9.5f * px, GraphicsUnit.Pixel);
            fText = new Font("Segoe UI", 9.5f * px, GraphicsUnit.Pixel);
            fAge = new Font("Segoe UI", 8.25f * px, GraphicsUnit.Pixel);
            fLabel = new Font("Segoe UI Semibold", 8.25f * px, GraphicsUnit.Pixel);
            fHead = new Font("Segoe UI Semibold", 10f * px, GraphicsUnit.Pixel);
            foreach (var f in old) if (f != null) f.Dispose();
            ageW = Math.Max(Measure("59m", fAge), Measure("23h", fAge));
        }

        // ---------- where it sits ----------

        // The monitor it is set to. If that one is unplugged it goes to the main screen, and back when the monitor returns.
        Screen Where()
        {
            foreach (var sc in Screen.AllScreens) if (sc.DeviceName == opt.Screen) return sc;
            return Screen.PrimaryScreen;
        }

        protected override void OnLoad(EventArgs e)
        {
            base.OnLoad(e);
            ApplyDpi(Native.DpiOf(Handle));
            Place();
            watch.Start();
        }

        // Puts the bar on its edge, in the way its settings say. Called again whenever a setting, the taskbar
        // or the monitors change.
        internal void Place()
        {
            if (placing || shutting || !IsHandleCreated) return;
            placing = true;
            try
            {
                // While the owner carries it by the grip it floats; the room is taken when they let go. The demo
                // never takes room: it runs beside a real copy, on a screen someone is using.
                bool reserve = opt.Pin && !opt.Hide && !moving && !board.NoReserve;
                home = dock.Place(Where(), opt.Top, Thick(), reserve);
                if (opt.Hide && concealed) Bounds = Sliver(); else concealed = false;
                ApplyTop();
                Relayout();
                Invalidate();
            }
            finally { placing = false; }
        }

        // Several notices come in a burst (a monitor change sends a handful): one re-placing after them does.
        void QueuePlace()
        {
            if (placeQueued || shutting || !IsHandleCreated) return;
            placeQueued = true;
            BeginInvoke((Action)(() => { placeQueued = false; Place(); }));
        }

        // On top of other windows, unless the owner turned that off, or a full-screen app (a video, a game) has
        // this monitor: then the bar gets out from in front of it.
        void ApplyTop()
        {
            bool want = (opt.OnTop || opt.Hide || moving) && !dock.Fullscreen;
            if (want == onTop && !dock.Fullscreen) return;
            onTop = want;
            Native.SetWindowPos(Handle, new IntPtr(want ? -1 /*topmost*/ : dock.Fullscreen ? 1 /*bottom*/ : -2 /*not topmost*/), 0, 0, 0, 0,
                0x0013 /*NOSIZE|NOMOVE|NOACTIVATE*/);
        }

        protected override void WndProc(ref Message m)
        {
            if (dock != null && dock.Message(ref m)) return;
            if (m.Msg == 0x02E0) // WM_DPICHANGED: it landed on a monitor with other scaling
            {
                // The bar is docked again at the new thickness, not sized the way Windows suggests.
                ApplyDpi((int)(m.WParam.ToInt64() & 0xFFFF));
                QueuePlace();
                m.Result = IntPtr.Zero;
                return;
            }
            base.WndProc(ref m);
        }

        // Closes it for good: the edge it reserved goes back to the other windows.
        internal void Shut()
        {
            shutting = true;
            watch.Stop();
            anim.Stop();
            dock.Release();
            card.Close();
            Close();
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            // Only the board closes it. Anything else that asks (Alt+F4, a stray close) leaves it where it is.
            if (!shutting && e.CloseReason == CloseReason.UserClosing) { e.Cancel = true; return; }
            dock.Release();
            base.OnFormClosing(e);
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            if (!concealed && fName != null) Relayout();
        }

        // ---------- hiding at the edge ----------

        // Hidden, the bar is a line a few pixels thick along its edge.
        Rectangle Sliver()
        {
            int t = S(3);
            return opt.Top ? new Rectangle(home.X, home.Y, home.Width, t) : new Rectangle(home.X, home.Bottom - t, home.Width, t);
        }

        Rectangle Trigger()
        {
            int t = S(12);
            return opt.Top ? new Rectangle(home.X, home.Y, home.Width, t) : new Rectangle(home.X, home.Bottom - t, home.Width, t);
        }

        void Conceal()
        {
            concealed = true;
            card.Hide();
            hot = None;
            Bounds = Sliver();
            Invalidate();
        }

        void Reveal()
        {
            concealed = false;
            awaySince = 0;
            Bounds = home;
            Relayout();
            Invalidate();
        }

        // Ten times a second: bring up the hover card once the mouse has rested on a chip, and, when the strip
        // hides, bring it out for a mouse at its edge and put it away again after the mouse has left.
        void Watch()
        {
            long now = Board.Now();
            Point c = Cursor.Position;
            // On the strip itself, not on a window that lies over it (a full-screen video, or anything at all when the
            // strip is not kept on top).
            bool over = Bounds.Contains(c) && Native.WindowFromPoint(c) == Handle;
            if (card.Visible && !over) card.Hide();
            else if (!card.Visible && over && hot >= 0 && now - hotSince > 450) ShowCard();
            if (!opt.Hide) return;
            // Hidden, it answers to a band a little deeper than the line it shows. Beside a taskbar the line is not
            // at the very edge of the screen, and a mouse heading for the edge only passes through it.
            if (concealed) over = Trigger().Contains(c);
            else over = Bounds.Contains(c);

            // Something just started waiting on you: a hidden strip comes out for a while to say so.
            bool hold = over || board.MenuOpen || moving || dragging || now < peekUntil;
            if (concealed) { if (hold) Reveal(); }
            else if (hold) awaySince = 0;
            else if (awaySince == 0) awaySince = now;
            else if (now - awaySince > 500) Conceal();
        }

        // ---------- what is on it ----------

        static bool Calm(Session s) { return !s.Waiting && !s.Working; }

        // The board read the sessions again: lay the chips out for what it found.
        internal void Sync(List<Session> fresh)
        {
            if (shutting || fName == null) return;
            long now = Board.Now();
            bool news = fresh != null && fresh.Count > 0;
            if (news)
            {
                foreach (var s in fresh) pulse[s.Id] = now + PulseMs;
                if (fresh.Any(s => s.Kind == Kind.Needs || s.Kind == Kind.Failed)) peekUntil = now + PulseMs; // a hidden strip comes out for level 1 only
                anim.Start();
            }
            if (concealed) { Invalidate(); return; }
            Relayout();
            if (news) ScrollTo(fresh[0]);
            if (down == None && !moving) SetHot(UnderMouse());
            if (card.Visible) ShowCard();
            Invalidate();
        }

        internal void Repaint()
        {
            BackColor = Theme.Bg;
            Invalidate();
            card.Invalidate();
        }

        void Relayout()
        {
            var list = board.Sessions;
            int W = ClientSize.Width, H = ClientSize.Height;
            head = Attn.Summary(list);
            gripR = new Rectangle(0, 0, S(18), H);
            countR = new Rectangle(gripR.Right, 0, Measure(head, fHead) + S(14), H);
            int x = countR.Right, gap = S(4);
            int avail = Math.Max(S(60), W - x - S(6));

            var next = new List<Chip>();
            foreach (var s in list)
            {
                var c = new Chip { S = s, NameW = Measure(s.Project, fName) };
                c.LabelW = Measure(Attn.Label(s.Kind), fLabel);
                if (s.Remote) { c.Tag = RowKit.Where(s); c.TagW = Math.Min(S(150), Measure(c.Tag, fAge)); }
                // A browser tab is named after its site, and two sessions of one project share a name: neither
                // name says which chat it is, so those chips also carry the start of what they are about.
                bool vague = s.IsBrowser || list.Any(o => o != s && Board.Key(o) == Board.Key(s));
                if (s.Waiting)
                {
                    // A chip that waits on you says why, right on it, in whatever room its row has to spare.
                    c.Says = true;
                    c.Extra = Says(s);
                    if (c.Extra.Length > 0) c.ExtraW = Math.Min(S(520), Measure(c.Extra, fText));
                    if (vague) c.Base = Math.Min(c.ExtraW, S(160));
                }
                else if (vague)
                {
                    c.Extra = Board.FirstOf(s.Conversation, s.Task);
                    if (c.Extra.Length > 0) c.Base = c.ExtraW = Math.Min(S(160), Measure(c.Extra, fText));
                }
                next.Add(c);
            }

            // One row if everything fits in full, with room kept for what the waiting chips say. If not, things go
            // in this order: the age on chips that are only idle, then a second row (where the ages come back if
            // they fit), then what the vague-named chips are about, then the length of idle names, and after that
            // the wheel slides the chips. A vague chip keeps its text until two rows are full, because without it
            // three tabs of one chat site are three chips nobody can tell apart. The room kept is the same whether or not anything waits, and once there
            // are two rows it takes a good deal more room than "just fits" to go back to one: a change of rows
            // moves the owner's windows, so it should follow sessions coming and going, not one of them starting
            // to work or asking something.
            int spare = Math.Min(S(340), W / 4) + (rows == 2 && opt.TwoRows ? S(300) : 0);
            int want = 1, split = next.Count, level = 0;
            bool fits = false;
            int oneRow = opt.TwoRows && next.Count > 1 ? 2 : 3; // with no second row to go to, one row tries everything
            while (!fits && level < oneRow)
            {
                foreach (var c in next) Fit(c, level, 0);
                fits = Sum(next, 0, next.Count, gap) + spare <= avail;
                if (!fits) level++;
            }
            if (!fits && opt.TwoRows && next.Count > 1)
            {
                want = 2;
                level = 0;
                while (!fits && level < 3)
                {
                    foreach (var c in next) Fit(c, level, 0);
                    split = Break(next, gap, avail);
                    fits = split > 0;
                    if (!fits) level++;
                }
            }
            if (!fits)
            {
                foreach (var c in next) Fit(c, 2, 0);
                int names = next.Where(c => Calm(c.S)).Sum(c => c.NameW);
                // Two rows never pack exactly: with one chip's width to spare there is always a place to break them.
                int over = Sum(next, 0, next.Count, gap) - avail * want + (want == 2 ? next.Max(c => c.W) + gap : 0);
                foreach (var c in next)
                {
                    int cut = Calm(c.S) && names > 0 && over > 0 ? Math.Min(c.NameW - S(26), (int)Math.Ceiling(over * (double)c.NameW / names)) : 0;
                    Fit(c, 2, Math.Max(0, cut));
                }
                split = want == 2 ? Break(next, gap, avail) : next.Count;
            }

            // Still too many: the rows are as long as they have to be, and the wheel slides them.
            int rowW = avail;
            if (want == 1) rowW = Math.Max(avail, Sum(next, 0, next.Count, gap));
            else if (split <= 0)
            {
                split = Split(next, gap, int.MaxValue);
                rowW = Math.Max(avail, Math.Max(Sum(next, 0, split, gap), Sum(next, split, next.Count, gap)));
            }
            splitAt = want == 2 ? next[split].S.Id : "";
            overflow = rowW - avail;
            scrollX = Math.Max(0, Math.Min(scrollX, overflow));
            chipsR = new Rectangle(x, 0, avail, H);
            bool regrow = want != rows;
            rows = want;
            int band = Thick() / rows;
            for (int r = 0; r < want; r++)
            {
                int from = r == 0 ? 0 : split, to = r == 0 && want == 2 ? split : next.Count;
                // What the row has left over goes to its waiting chips for their words: the shortest get all of
                // theirs first, and the others share the rest evenly.
                int left = overflow > 0 ? 0 : rowW - Sum(next, from, to, gap);
                var say = next.Skip(from).Take(to - from).Where(c => c.Says && c.ExtraW > c.ExtraGot).OrderBy(c => c.ExtraW - c.ExtraGot).ToList();
                for (int i = 0; i < say.Count; i++)
                {
                    int lead = say[i].ExtraGot > 0 ? 0 : S(6); // the space between the name and the text
                    int got = Math.Min(say[i].ExtraW - say[i].ExtraGot, left / (say.Count - i) - lead);
                    if (got <= 0 || (lead > 0 && got < S(40))) continue; // a word and a half says nothing
                    say[i].ExtraGot += got;
                    say[i].W += lead + got;
                    left -= lead + got;
                }
                int cx = chipsR.X - scrollX;
                for (int i = from; i < to; i++)
                {
                    next[i].Row = r;
                    next[i].R = new Rectangle(cx, r * band + S(4), next[i].W, S(22));
                    cx += next[i].W + gap;
                }
            }
            chips = next;
            if (hot >= chips.Count) hot = None;
            if (down >= chips.Count) { down = None; dragging = false; }
            // A row more or a row fewer: the bar is docked again at its new thickness.
            if (regrow) QueuePlace();
        }

        void Fit(Chip c, int level, int cut)
        {
            // The rest of what a waiting chip says is handed out afterwards, from what its row has left over.
            c.ExtraGot = level < 2 ? c.Base : 0;
            c.ShowAge = (level < 1 || !Calm(c.S)) && c.S.Since > 0;
            c.ShowLabel = level < 1 || !Calm(c.S); // the state's word stays on every chip that is lit or working
            c.Name = c.NameW - cut;
            c.W = S(9) + (c.S.Working ? S(13) : 0) + c.Name + (c.ExtraGot > 0 ? S(6) + c.ExtraGot : 0) + (c.ShowAge ? S(6) + ageW : 0) + (c.ShowLabel ? S(6) + c.LabelW : 0) + (c.TagW > 0 ? S(6) + c.TagW : 0) + S(9);
        }

        static int Sum(List<Chip> cs, int from, int to, int gap)
        {
            int t = 0;
            for (int i = from; i < to; i++) t += cs[i].W + gap;
            return to > from ? t - gap : 0;
        }

        // Where the second row starts. The chip that started it last time still does, while that fits and leaves
        // neither row much longer than the other, so chips do not hop between rows each time one changes width.
        int Break(List<Chip> cs, int gap, int width)
        {
            int k = cs.FindIndex(c => c.S.Id == splitAt);
            if (k > 0)
            {
                int a = Sum(cs, 0, k, gap), b = Sum(cs, k, cs.Count, gap);
                if (a <= width && b <= width && Math.Abs(a - b) <= (a + b) / 3) return k;
            }
            return Split(cs, gap, width);
        }

        // Where to break the chips into two rows that each fit in `width`, as near to even as can be: the index the
        // second row starts at, or 0 when no break fits.
        static int Split(List<Chip> cs, int gap, int width)
        {
            int total = Sum(cs, 0, cs.Count, gap), best = 0, bestOff = int.MaxValue, first = 0;
            for (int k = 1; k < cs.Count; k++)
            {
                first += cs[k - 1].W + gap;
                int a = first - gap, b = total - first;
                if (a > width || b > width) continue;
                int off = Math.Abs(a - b);
                if (off < bestOff) { bestOff = off; best = k; }
            }
            return best;
        }

        void ScrollTo(Session s)
        {
            var c = chips.FirstOrDefault(k => k.S.Id == s.Id);
            if (c == null || overflow == 0) return;
            int old = scrollX;
            if (c.R.Left < chipsR.Left) scrollX -= chipsR.Left - c.R.Left;
            else if (c.R.Right > chipsR.Right) scrollX += c.R.Right - chipsR.Right;
            if (scrollX != old) Relayout();
        }

        // What a waiting chip says after its name: the question, or the permission it wants, or for one that has
        // just finished, what it was about.
        static string Says(Session s)
        {
            string about = Board.FirstOf(s.Conversation, s.Task);
            if (s.State == "needs") return Board.Join(s.Detail, about);
            return RowKit.Asking(s) || s.State == "failed" ? s.Detail : about;
        }

        // A chip shows one unit of time: the card and the list have the rest.
        static string Age(long ms)
        {
            long sec = Math.Max(0, ms / 1000);
            return sec < 60 ? sec + "s" : sec < 3600 ? (sec / 60) + "m" : sec < 86400 ? (sec / 3600) + "h" : (sec / 86400) + "d";
        }

        // ---------- drawing ----------

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            int W = ClientSize.Width, H = ClientSize.Height;
            var list = board.Sessions;
            Kind top = Attn.Top(list);
            if (concealed)
            {
                // Hidden, it is a line along the edge, in the colour of the most urgent thing on the list.
                using (var b = new SolidBrush(Attn.Lit(top) ? Attn.Fill(top) : Theme.Divider)) g.FillRectangle(b, ClientRectangle);
                return;
            }
            g.Clear(Theme.Bg);
            using (var p = new Pen(Theme.Divider))
            {
                int y = opt.Top ? H - 1 : 0;
                g.DrawLine(p, 0, y, W, y);
            }

            // The grip: hold it to carry the strip to another edge or another screen.
            using (var b = new SolidBrush(hot == Grip || moving ? Theme.Fg : Theme.Dim))
            {
                int d = S(2), gx = gripR.X + S(6), gy = (H - S(12)) / 2;
                for (int row = 0; row < 3; row++)
                    for (int col = 0; col < 2; col++) g.FillRectangle(b, gx + col * S(5), gy + row * S(5), d, d);
            }
            TextRenderer.DrawText(g, head, fHead, new Rectangle(countR.X + S(4), 0, countR.Width - S(4), H),
                Attn.TextOn(top, Theme.Light), RowKit.One);

            long now = Board.Now();
            g.SetClip(chipsR);
            for (int i = 0; i < chips.Count; i++)
            {
                var c = chips[i];
                if (c.R.Right <= chipsR.Left || c.R.Left >= chipsR.Right) continue;
                DrawChip(g, c, i == hot || (dragging && c.S.Id == downId), now);
            }
            g.ResetClip();
            if (overflow > 0)
            {
                // More chips than fit: an arrow at each end that has more, amber if one of those waits on you.
                if (scrollX > 0) DrawMore(g, true, MoreKind(c => c.R.Left < chipsR.Left), H);
                if (scrollX < overflow) DrawMore(g, false, MoreKind(c => c.R.Right > chipsR.Right), H);
            }
            // Where a dragged chip would land.
            if (dragging) using (var b = new SolidBrush(Theme.Accent)) g.FillRectangle(b, dropMark);
        }

        // The most urgent state among the chips an arrow stands for.
        Kind MoreKind(Func<Chip, bool> hidden)
        {
            Kind k = Kind.Idle;
            foreach (var c in chips) if (hidden(c) && Attn.Rank(c.S.Kind) < Attn.Rank(k)) k = c.S.Kind;
            return k;
        }

        // Solid amber: it needs you. Solid red: it failed. Blue outline: it finished and is unread. A green dot: working.
        // Plain: idle. Each colour means that and nothing else, and each chip says its state in words as well.
        void DrawChip(Graphics g, Chip c, bool lit, long now)
        {
            var s = c.S;
            var r = c.R;
            Kind k = s.Kind;
            bool solid = k == Kind.Needs || k == Kind.Failed, outline = k == Kind.New;
            float beat = solid || outline ? Beat(s, now) : 0f;
            Color fill = Attn.Fill(k);
            Color text = s.Working ? Theme.Fg : Theme.PillIdleText, age = Theme.Dim, label = Attn.TextOn(k, Theme.Light);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (var path = Art.RoundRect(new RectangleF(r.X + 0.5f, r.Y + 0.5f, r.Width - 1, r.Height - 1), S(5)))
            {
                if (solid)
                {
                    using (var b = new SolidBrush(Theme.Mix(fill, Color.White, 0.6f * beat + (lit ? 0.18f : 0f)))) g.FillPath(b, path);
                    text = age = label = Theme.OnLit;
                }
                else
                {
                    using (var b = new SolidBrush(lit ? Theme.ChipHover : Theme.Chip)) g.FillPath(b, path);
                    if (outline)
                    {
                        using (var b = new SolidBrush(Color.FromArgb(36 + (int)(120 * beat), fill))) g.FillPath(b, path);
                        using (var p = new Pen(fill, Math.Max(1f, 1.4f * scale))) g.DrawPath(p, path);
                        text = age = Attn.TextOn(k, Theme.Light);
                    }
                }
            }
            int x = r.X + S(9), right = r.Right - S(9);
            if (s.Working)
            {
                using (var b = new SolidBrush(Board.Green)) g.FillEllipse(b, x, r.Y + (r.Height - S(7)) / 2f, S(7), S(7));
                x += S(13);
            }
            g.SmoothingMode = SmoothingMode.Default;
            if (c.ShowAge)
            {
                TextRenderer.DrawText(g, Age(now - s.Since), fAge, new Rectangle(right - ageW, r.Y, ageW, r.Height), age, Clipped | TextFormatFlags.Right);
                right -= ageW + S(6);
            }
            if (c.ShowLabel)
            {
                TextRenderer.DrawText(g, Attn.Label(k), fLabel, new Rectangle(right - c.LabelW, r.Y, c.LabelW, r.Height), label, Clipped | TextFormatFlags.Right);
                right -= c.LabelW + S(6);
            }
            TextRenderer.DrawText(g, s.Project, fName, new Rectangle(x, r.Y, Math.Max(0, Math.Min(c.Name, right - x)), r.Height), text, Clipped);
            x += c.Name + S(6);
            if (c.TagW > 0 && right > x)
            {
                TextRenderer.DrawText(g, c.Tag, fAge, new Rectangle(x, r.Y, Math.Min(c.TagW, right - x), r.Height), age, Clipped);
                x += c.TagW + S(6);
            }
            if (c.ExtraGot > 0 && right > x)
                TextRenderer.DrawText(g, c.Extra, fText, new Rectangle(x, r.Y, Math.Min(c.ExtraGot, right - x), r.Height), text, Clipped);
        }

        void DrawMore(Graphics g, bool left, Kind more, int H)
        {
            int w = S(12), x = left ? chipsR.Left : chipsR.Right - w;
            using (var b = new SolidBrush(Theme.Bg)) g.FillRectangle(b, x, 1, w, H - 2);
            int cx = x + w / 2, cy = H / 2, a = S(4);
            var pts = left ? new[] { new Point(cx + a / 2, cy - a), new Point(cx - a / 2, cy), new Point(cx + a / 2, cy + a) }
                           : new[] { new Point(cx - a / 2, cy - a), new Point(cx + a / 2, cy), new Point(cx - a / 2, cy + a) };
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (var b = new SolidBrush(Attn.Lit(more) ? Attn.Fill(more) : Theme.Dim)) g.FillPolygon(b, pts);
            g.SmoothingMode = SmoothingMode.Default;
        }

        // A change at the edge of your sight is missed if it is only a colour: a chip that starts waiting on
        // you swells and settles slowly for a few seconds, then stays lit.
        float Beat(Session s, long now)
        {
            long until;
            if (!pulse.TryGetValue(s.Id, out until) || now >= until) return 0f;
            return (float)(0.5 - 0.5 * Math.Cos((PulseMs - (until - now)) * 2 * Math.PI / 1400.0));
        }

        void Animate()
        {
            long now = Board.Now();
            foreach (var k in pulse.Where(kv => kv.Value <= now).Select(kv => kv.Key).ToList()) pulse.Remove(k);
            if (pulse.Count == 0) anim.Stop();
            if (!concealed) Invalidate(chipsR);
        }

        // ---------- the mouse ----------

        // A chip is hit anywhere in its column, so a mouse pushed against the screen edge still lands on one.
        int HitTest(Point p)
        {
            if (concealed || !ClientRectangle.Contains(p)) return None;
            if (gripR.Contains(p)) return Grip;
            if (countR.Contains(p)) return Count;
            if (chipsR.Contains(p))
            {
                int row = RowAt(p.Y);
                for (int i = 0; i < chips.Count; i++) if (chips[i].Row == row && p.X >= chips[i].R.Left && p.X < chips[i].R.Right) return i;
            }
            return None;
        }

        // What the mouse is on right now, when no mouse message says so: nothing, if another window lies over the strip there.
        int UnderMouse()
        {
            Point c = Cursor.Position;
            return Native.WindowFromPoint(c) == Handle ? HitTest(PointToClient(c)) : None;
        }

        int Thick() { return S(rows == 1 ? 30 : 58); }

        int RowAt(int y) { return Math.Max(0, Math.Min(rows - 1, y * rows / Thick())); }

        void SetHot(int h)
        {
            if (h == hot) return;
            hot = h;
            hotSince = Board.Now();
            Cursor = h == Grip ? Cursors.SizeAll : h == None ? Cursors.Default : Cursors.Hand;
            if (card.Visible) ShowCard(); // once the card is up it follows the mouse from chip to chip
            Invalidate();
        }

        void ShowCard()
        {
            Session s = hot >= 0 && hot < chips.Count ? chips[hot].S : null;
            if (s == null || dragging || moving || concealed || board.MenuOpen) { card.Hide(); return; }
            var anchor = RectangleToScreen(Rectangle.Intersect(chips[hot].R, chipsR));
            card.ShowFor(s, anchor, Bounds, opt.Top, Screen.FromHandle(Handle).Bounds, dpi);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button != MouseButtons.Left) return;
            down = HitTest(e.Location);
            downAt = e.Location;
            downId = down >= 0 ? chips[down].S.Id : null;
            if (down != Grip) return;
            moving = true;
            card.Hide();
            Invalidate();
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (moving) { MoveBar(); return; }
            if (down >= 0 && (e.Button & MouseButtons.Left) != 0)
            {
                // Pulled far enough, a press on a chip is a drag to a new place, not a click.
                if (!dragging && (Math.Abs(e.X - downAt.X) > S(8) || Math.Abs(e.Y - downAt.Y) > S(14)))
                {
                    dragging = true;
                    card.Hide();
                    Cursor = Cursors.SizeWE;
                }
                if (dragging) { FindDrop(e.Location); Invalidate(); return; }
            }
            SetHot(HitTest(e.Location));
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            if (dragging || moving) return;
            SetHot(None);
            card.Hide();
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (e.Button == MouseButtons.Right)
            {
                int at = HitTest(e.Location);
                card.Hide();
                board.ShowMenu(at >= 0 ? chips[at].S : null, PointToScreen(e.Location), Handle);
                return;
            }
            if (e.Button != MouseButtons.Left) return;
            int was = down;
            string id = downId;
            bool dragged = dragging;
            down = None;
            downId = null;
            dragging = false;
            if (moving)
            {
                moving = false;
                Place(); // takes its room on the edge it was let go at
                board.SaveIni();
                return;
            }
            if (dragged)
            {
                Cursor = Cursors.Default;
                var moved = chips.FirstOrDefault(c => c.S.Id == id);
                var before = dropBefore;
                dropBefore = null;
                Invalidate();
                if (moved != null) board.Reorder(moved.S, before);
                return;
            }
            int h = HitTest(e.Location);
            // The chips may have been laid out again since the press: it is a click only if it ends on the session it began on.
            if (h >= 0) { if (was >= 0 && chips[h].S.Id == id) board.Jump(chips[h].S); }
            else if (h != was) return;
            else if (h == Count) board.NextWaiting();
        }

        // The press was taken away (a UAC prompt, the lock screen, a window that grabbed the foreground): the mouse-up
        // will never come, so whatever was being carried is put down where it is.
        protected override void OnMouseCaptureChanged(EventArgs e)
        {
            base.OnMouseCaptureChanged(e);
            if (Capture || (!moving && !dragging && down == None)) return;
            Drop();
        }

        void Drop()
        {
            bool wasMoving = moving;
            moving = dragging = false;
            down = None;
            downId = null;
            dropBefore = null;
            Cursor = Cursors.Default;
            if (wasMoving) { Place(); board.SaveIni(); }
            Invalidate();
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            base.OnMouseWheel(e);
            if (overflow == 0) return;
            scrollX = Math.Max(0, Math.Min(overflow, scrollX - e.Delta * S(80) / 120));
            Relayout();
            SetHot(UnderMouse());
            Invalidate();
        }

        // Held by the grip, the bar goes to whichever edge of whichever screen the mouse is nearest: the top
        // half of a screen is its top edge, the bottom half its bottom edge.
        void MoveBar()
        {
            if ((MouseButtons & MouseButtons.Left) == 0) { Drop(); return; } // let go without our hearing of it
            Point c = Cursor.Position;
            Screen sc = Screen.FromPoint(c);
            bool top = c.Y < sc.Bounds.Top + sc.Bounds.Height / 2;
            if (sc.DeviceName == Where().DeviceName && top == opt.Top) return;
            opt.Screen = sc.DeviceName;
            opt.Top = top;
            Place();
        }

        // A chip moves with every other chip of its project, and lands in front of the project whose middle
        // the mouse has not passed yet.
        void FindDrop(Point p)
        {
            string mine = chips.Where(c => c.S.Id == downId).Select(c => Board.Key(c.S)).FirstOrDefault();
            int row = RowAt(p.Y);
            dropBefore = null;
            var at = chips.Count > 0 ? chips[chips.Count - 1].R : new Rectangle(chipsR.X, S(4), 0, S(22));
            int markX = at.Right + S(1); // after the last chip, unless one below says otherwise
            for (int i = 0; i < chips.Count; )
            {
                string k = Board.Key(chips[i].S);
                int j = i;
                while (j + 1 < chips.Count && Board.Key(chips[j + 1].S) == k) j++;
                // As much of this project's run as is on the row it starts on.
                int e = i;
                while (e < j && chips[e + 1].Row == chips[i].Row) e++;
                bool before = row < chips[i].Row || (row == chips[i].Row && p.X < (chips[i].R.Left + chips[e].R.Right) / 2);
                if (k != mine && before)
                {
                    dropBefore = chips[i].S;
                    at = chips[i].R;
                    markX = at.Left - S(3);
                    break;
                }
                i = j + 1;
            }
            dropMark = new Rectangle(Math.Max(chipsR.X, markX), at.Y - S(1), S(3), at.Height + S(2));
        }
    }

    // What resting the mouse on a chip shows: that session as the list draws it, just off the strip.
    class Card : Form
    {
        readonly bool demo;
        RowKit kit;
        int dpi;
        Session s;

        public Card(bool demoMode)
        {
            demo = demoMode;
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            DoubleBuffered = true;
            BackColor = Theme.Bg;
        }

        protected override bool ShowWithoutActivation { get { return true; } }

        // On top, and it never takes the keyboard. It sits clear of the strip, so the mouse is never over it:
        // the strip puts it away as soon as the mouse leaves a chip.
        protected override CreateParams CreateParams
        {
            get
            {
                var cp = base.CreateParams;
                cp.ExStyle |= 0x00000008 /*TOPMOST*/ | 0x00000080 /*TOOLWINDOW*/ | 0x08000000 /*NOACTIVATE*/;
                return cp;
            }
        }

        public void ShowFor(Session session, Rectangle anchor, Rectangle bar, bool below, Rectangle screen, int barDpi)
        {
            s = session;
            if (kit == null || dpi != barDpi)
            {
                if (kit != null) kit.Dispose();
                kit = new RowKit(barDpi);
                dpi = barDpi;
            }
            int gap = 6 * dpi / 96, w = Math.Min(640 * dpi / 96, screen.Width - gap * 2), h = kit.RowH + 2;
            int x = Math.Max(screen.Left + gap, Math.Min(anchor.Left, screen.Right - w - gap));
            Bounds = new Rectangle(x, below ? bar.Bottom + gap : bar.Top - h - gap, w, h);
            if (!Visible) Show();
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            if (s == null || kit == null) return;
            var g = e.Graphics;
            g.Clear(Theme.Bg);
            kit.Draw(g, new Rectangle(1, 1, ClientSize.Width - 2, ClientSize.Height - 2), s, false, Board.Now(), demo);
            using (var p = new Pen(Theme.Light ? Color.FromArgb(170, 170, 176) : Color.FromArgb(88, 88, 94)))
                g.DrawRectangle(p, 0, 0, ClientSize.Width - 1, ClientSize.Height - 1);
        }
    }

    // Keeps a thin bar on the top or bottom edge of a monitor. When asked to reserve, it registers the bar with the
    // shell as an application desktop toolbar (appbar), so maximized and snapped windows stop short of it.
    // Every coordinate is in physical pixels: the process is per-monitor DPI aware.
    sealed class Dock : IDisposable
    {
        readonly Form bar;
        readonly int callback;          // the message the shell sends its ABN_ notices with
        readonly int taskbarCreated;    // broadcast when Explorer starts, or starts again

        bool registered;                // the shell has us in its appbar list
        IntPtr regHwnd;                 // under this window handle
        string regDevice;               // on this monitor
        bool regTop;                    // on this edge, as of the last ABM_SETPOS
        Rectangle want;                 // what we last passed to ABM_SETPOS
        Rectangle granted;              // what ABM_SETPOS gave back
        bool renew;                     // the monitors changed: register afresh at the next Place

        bool have;                      // Place has run, and the fields below say what it was asked for
        Rectangle mon;                  // the monitor's bounds then
        string dev;                     // and its device name
        bool atTop; int thick; bool wantReserve;
        Rectangle last;                 // where the bar was put

        bool freedLive;                 // we gave a band back a moment ago and the work area may not show it yet
        Rectangle freed; string freedDevice; bool freedTop; int freedAt;

        bool fullscreen, told;          // what the shell said, and what FullscreenChanged has announced
        bool placing;                   // inside Place
        bool calling;                   // inside SHAppBarMessage
        bool wantReplace;               // Replace is to be raised
        bool posted;                    // a BeginInvoke that will raise the events is on its way
        bool owed;                      // that BeginInvoke could not be posted, or went down with the handle: try at the next message
        bool dead;

        System.Windows.Forms.Timer watch;   // a few looks after anything that might have moved the bar's place
        int looks;
        int fixes, fixSince;

        public Dock(Form bar)
        {
            if (bar == null) throw new ArgumentNullException("bar");
            this.bar = bar;
            // Neither needs a window, so the form's handle is left alone here.
            callback = Win.RegisterWindowMessage("Amberlight.Dock.AppBarNotice");
            taskbarCreated = Win.RegisterWindowMessage("TaskbarCreated");
        }

        public bool Reserved { get { return registered; } }
        public bool Fullscreen { get { return fullscreen; } }
        public event EventHandler FullscreenChanged;
        public event EventHandler Replace;

        public Rectangle Place(Screen screen, bool top, int thickness, bool reserve)
        {
            if (screen == null) throw new ArgumentNullException("screen");
            if (dead || bar.IsDisposed) return last;
            if (placing || calling)
            {
                // Called from inside a message that our own move or shell call set off. Doing it now would nest one
                // negotiation in another, so do nothing and ask to be called again once this one is over.
                wantReplace = true; Want();
                return have ? last : bar.Bounds;
            }
            if (thickness < 1) thickness = 1;
            Rectangle r;
            placing = true;
            try
            {
                IntPtr h = bar.Handle;          // creates the handle if the form has none yet
                Rectangle bounds, work; string device;
                Look(screen.Bounds, out bounds, out work, out device);

                // The shell caches the monitor from ABM_NEW, so a move to another monitor registers again. So does a
                // change of monitors, and a new window handle.
                if (registered && (!reserve || renew || regHwnd != h || regDevice != device))
                {
                    Remove();
                    // Read the work area again now that our band is given back. GetMonitorInfo asks Windows each
                    // time; Screen.WorkingArea is WinForms' copy and is only refreshed after a settings-change
                    // message has been pumped. Whether the shell has already grown the work area by the time
                    // ABM_REMOVE returns is not relied on: see Free.
                    Look(screen.Bounds, out bounds, out work, out device);
                }
                renew = false;

                if (reserve)
                {
                    bool fresh = !registered && Register(h, device);
                    for (int attempt = 0; registered && attempt < 2; attempt++)
                    {
                        // Always start from the monitor's own edge, never from where the bar is now. Asking from the
                        // current place is how a bar creeps inward each time the taskbar comes and goes.
                        Rectangle ask = Edge(bounds, top, thickness);
                        Win.APPBARDATA d = Data();
                        d.uEdge = top ? Win.ABE_TOP : Win.ABE_BOTTOM;
                        d.rc = Rc(ask);
                        Shell(Win.ABM_QUERYPOS, ref d);
                        // The shell moves the edge inward past the taskbar and older appbars but may leave the far
                        // side alone, so the thickness is measured again from the edge it gave.
                        Rectangle fit = d.rc.right > d.rc.left ? Edge(Rect(d.rc), top, thickness) : ask;
                        if (attempt == 0 && !fresh && !bounds.Contains(fit))
                        {
                            // An answer outside the monitor means the shell is working from an old picture of it.
                            Remove();
                            fresh = Register(h, device);
                            continue;
                        }
                        // The same answer as last time needs no ABM_SETPOS, and leaving it out means a round of
                        // ABN_POSCHANGED between two appbars dies down instead of going back and forth. It is sent
                        // all the same if the work area still covers the band, which means the shell is not
                        // holding it for us.
                        if (fresh || top != regTop || fit != want || work.IntersectsWith(fit))
                        {
                            d.rc = Rc(fit);
                            Shell(Win.ABM_SETPOS, ref d);
                            granted = d.rc.right > d.rc.left && d.rc.bottom > d.rc.top ? Rect(d.rc) : fit;
                            want = fit; regTop = top;
                        }
                        break;
                    }
                }
                // Not reserving, or the shell would not take us (Explorer not running): sit against the work area.
                r = registered ? granted : Edge(Free(bounds, work, device, top), top, thickness);

                Move(h, r);
                have = true; mon = bounds; dev = device; atTop = top; thick = thickness; wantReserve = reserve; last = r;
            }
            finally { placing = false; }
            Announce();     // unregistering ends any full-screen notice
            return r;
        }

        public void Release()
        {
            Remove();
            have = false;
            if (watch != null) watch.Stop();
            if (placing || calling) Want(); else Announce();
        }

        public void Dispose()
        {
            dead = true;        // no events from here on
            Remove();
            have = false;
            if (watch != null) { watch.Stop(); watch.Dispose(); watch = null; }
        }

        public bool Message(ref Message m)
        {
            if (dead) return false;
            int msg = m.Msg;
            if (owed && msg != Win.WM_DESTROY && msg != Win.WM_NCDESTROY) { owed = false; Want(); }

            if (msg == callback && callback != 0)
            {
                // A notice can still be on its way after ABM_REMOVE. It is about a registration that is gone.
                if (registered)
                {
                    int note = unchecked((int)m.WParam.ToInt64());
                    if (note == Win.ABN_POSCHANGED)
                    {
                        // Posted, not raised here: the owner will call Place, and this may be arriving inside
                        // someone's shell call.
                        wantReplace = true; Want(); Arm();
                    }
                    else if (note == Win.ABN_FULLSCREENAPP)
                    {
                        fullscreen = m.LParam != IntPtr.Zero;
                        if (placing || calling) Want(); else Announce();
                        Arm();      // the taskbar can shift as a full-screen window comes or goes
                    }
                }
                m.Result = IntPtr.Zero;
                return true;
            }

            if (msg == taskbarCreated && taskbarCreated != 0)
            {
                // Explorer started again and its new taskbar has never heard of us. There is nothing to remove.
                registered = false; fullscreen = false; freedLive = false;
                wantReplace = true; Want(); Arm();
                return false;
            }

            switch (msg)
            {
                case Win.WM_ACTIVATE:
                    if (registered && !calling) { Win.APPBARDATA a = Data(); Shell(Win.ABM_ACTIVATE, ref a); }
                    break;
                case Win.WM_WINDOWPOSCHANGED:
                    if (registered && !calling) { Win.APPBARDATA p = Data(); Shell(Win.ABM_WINDOWPOSCHANGED, ref p); }
                    break;
                case Win.WM_DISPLAYCHANGE:
                    renew = true;
                    wantReplace = true; Want(); Arm();
                    break;
                case Win.WM_SETTINGCHANGE:
                    if (unchecked((int)m.WParam.ToInt64()) == Win.SPI_SETWORKAREA)
                    {
                        freedLive = false;      // the work area is up to date as of this message
                        // An unreserved bar follows the work area at once. That cannot loop: it changes no work
                        // area itself. A reserved bar caused this message as often as not, so it only gets looked
                        // at later, outside any shell call.
                        if (!registered && Adrift(false)) { wantReplace = true; Want(); }
                        Arm();
                    }
                    break;
                case Win.WM_POWERBROADCAST:
                    // Back from sleep. The taskbar and the monitors settle over the next seconds, not always with
                    // a notice to us.
                    int power = unchecked((int)m.WParam.ToInt64());
                    if (power == Win.PBT_APMRESUMEAUTOMATIC || power == Win.PBT_APMRESUMESUSPEND) Arm();
                    break;
                case Win.WM_DESTROY:
                    // The registration must not outlive the window.
                    Remove();
                    posted = false;     // anything posted to this handle is lost with it
                    if (bar.RecreatingHandle) { wantReplace = true; owed = true; }  // WinForms is swapping the handle: place again on the new one
                    else { have = false; if (watch != null) watch.Stop(); }
                    break;
            }
            return false;
        }

        // ---- the shell ----

        Win.APPBARDATA Data()
        {
            Win.APPBARDATA d = new Win.APPBARDATA();
            d.cbSize = Marshal.SizeOf(typeof(Win.APPBARDATA));
            d.hWnd = regHwnd;
            return d;
        }

        // SHAppBarMessage is a SendMessage to the taskbar, and other sent messages reach our window while it waits.
        // `calling` lets their handlers keep from starting a second shell call inside the first.
        IntPtr Shell(int what, ref Win.APPBARDATA d)
        {
            bool was = calling;
            calling = true;
            try { return Win.SHAppBarMessage(what, ref d); }
            finally { calling = was; }
        }

        bool Register(IntPtr h, string device)
        {
            regHwnd = h;
            Win.APPBARDATA d = Data();
            d.uCallbackMessage = callback;
            if (Shell(Win.ABM_NEW, ref d) == IntPtr.Zero)
            {
                // The shell also says no when it already lists this window. Clear that and try once more.
                Shell(Win.ABM_REMOVE, ref d);
                if (Shell(Win.ABM_NEW, ref d) == IntPtr.Zero) return false;
            }
            registered = true; regDevice = device;
            want = Rectangle.Empty; granted = Rectangle.Empty;
            return true;
        }

        void Remove()
        {
            if (!registered) return;
            registered = false;         // first, so nothing that arrives during the call acts on a registration that is going
            // Set before the call: the work-area broadcast that cancels it can arrive inside the call.
            freedLive = !granted.IsEmpty; freed = granted; freedDevice = regDevice; freedTop = regTop;
            freedAt = Environment.TickCount;
            Win.APPBARDATA d = Data();
            Shell(Win.ABM_REMOVE, ref d);
            fullscreen = false;         // no more notices will come to say it ended
        }

        // ---- where things are ----

        // The monitor nearest `near`, asked of Windows now.
        static void Look(Rectangle near, out Rectangle bounds, out Rectangle work, out string device)
        {
            Win.RECT rc = Rc(near);
            IntPtr monitor = Win.MonitorFromRect(ref rc, Win.MONITOR_DEFAULTTONEAREST);
            Win.MONITORINFOEX mi = new Win.MONITORINFOEX();
            mi.cbSize = Marshal.SizeOf(typeof(Win.MONITORINFOEX));
            if (monitor != IntPtr.Zero && Win.GetMonitorInfo(monitor, ref mi))
            {
                bounds = Rect(mi.rcMonitor); work = Rect(mi.rcWork); device = mi.szDevice ?? "";
                return;
            }
            Screen s = Screen.FromRectangle(near);
            bounds = s.Bounds; work = s.WorkingArea; device = s.DeviceName;
        }

        // The band `thickness` deep along the top or bottom of `area`.
        static Rectangle Edge(Rectangle area, bool top, int thickness)
        {
            return new Rectangle(area.Left, top ? area.Top : area.Bottom - thickness, area.Width, thickness);
        }

        // The part of the monitor an unreserved bar sits in: the work area, so it lands inside the taskbar and any
        // appbar. For a moment after we give our own band back the work area may still stop short of it. That is
        // known by the work area ending exactly where our band began, and then the band is counted back in.
        Rectangle Free(Rectangle bounds, Rectangle work, string device, bool top)
        {
            if (freedLive && unchecked(Environment.TickCount - freedAt) > 2000) freedLive = false;
            if (freedLive && device == freedDevice && top == freedTop)
            {
                if (top && work.Top == freed.Bottom) work = Rectangle.FromLTRB(work.Left, freed.Top, work.Right, work.Bottom);
                if (!top && work.Bottom == freed.Top) work = Rectangle.FromLTRB(work.Left, work.Top, work.Right, freed.Bottom);
            }
            return work.Width > 0 && work.Height > 0 ? work : bounds;
        }

        void Move(IntPtr h, Rectangle r)
        {
            // Twice at most: a move onto a monitor with another scale sends WM_DPICHANGED, and the form's answer to
            // that can resize it. The second move is at the new scale and sticks.
            for (int i = 0; i < 2; i++)
            {
                Win.SetWindowPos(h, IntPtr.Zero, r.X, r.Y, r.Width, r.Height,
                    Win.SWP_NOZORDER | Win.SWP_NOOWNERZORDER | Win.SWP_NOACTIVATE);
                Win.RECT now;
                if (!Win.GetWindowRect(h, out now) || Rect(now) == r) break;
            }
        }

        // True when a fresh Place would put the bar somewhere else. Changes nothing: ABM_QUERYPOS only asks.
        bool Adrift(bool askShell)
        {
            if (!have || dead || placing || calling || bar.IsDisposed || !bar.IsHandleCreated) return false;
            Rectangle bounds, work; string device;
            Look(mon, out bounds, out work, out device);
            if (device != dev || bounds != mon) return true;
            if (!registered) return wantReserve || Edge(Free(bounds, work, device, atTop), atTop, thick) != last;
            if (!askShell) return false;
            Win.APPBARDATA d = Data();
            d.uEdge = atTop ? Win.ABE_TOP : Win.ABE_BOTTOM;
            d.rc = Rc(Edge(bounds, atTop, thick));
            Shell(Win.ABM_QUERYPOS, ref d);
            if (d.rc.right > d.rc.left && Edge(Rect(d.rc), atTop, thick) != want) return true;
            if (work.IntersectsWith(last)) return true;     // reserved, yet windows may still use the band
            // Only a reserved bar is held to its exact place. An unreserved one may be slid away by its owner.
            Win.RECT now;
            return Win.GetWindowRect(bar.Handle, out now) && Rect(now) != last;
        }

        // ---- looking again ----

        // After sleep, a full-screen window or a taskbar change, the shell does not always say when things have
        // settled, and a bar placed in the middle of it stays lifted off its edge. So look again 1, 3, 7 and 15
        // seconds after any such sign, and ask for a new Place only if the answer has changed.
        void Arm()
        {
            if (dead || !have) return;
            if (watch == null) { watch = new System.Windows.Forms.Timer(); watch.Tick += Tick; }
            watch.Stop();
            looks = 4;
            watch.Interval = 1000;
            watch.Start();
        }

        void Tick(object sender, EventArgs e)
        {
            if (watch == null) return;
            watch.Stop();
            if (dead || !have) return;
            if (Adrift(true))
            {
                // A drift that Place cannot cure must not become a loop: six corrections a minute at most.
                int now = Environment.TickCount;
                if (unchecked(now - fixSince) > 60000) { fixSince = now; fixes = 0; }
                if (fixes < 6) { fixes++; wantReplace = true; Want(); }
            }
            if (--looks > 0) { watch.Interval = Math.Min(watch.Interval * 2, 8000); watch.Start(); }
        }

        // ---- events ----

        void Announce()
        {
            if (dead || told == fullscreen) return;
            told = fullscreen;
            EventHandler h = FullscreenChanged;
            if (h != null) h(this, EventArgs.Empty);
        }

        // Raises what is waiting from the message loop, once, however many notices asked for it.
        void Want()
        {
            if (dead || posted || (!wantReplace && told == fullscreen)) return;
            if (bar.IsDisposed || !bar.IsHandleCreated) { owed = true; return; }
            posted = true;
            try { bar.BeginInvoke(new MethodInvoker(Fire)); }
            catch (InvalidOperationException) { posted = false; owed = true; }
        }

        void Fire()
        {
            if (!posted) return;        // one left over from a handle that has since been replaced
            posted = false;
            if (dead || bar.IsDisposed) return;
            Announce();
            if (!wantReplace) return;
            wantReplace = false;
            EventHandler h = Replace;
            if (h != null) h(this, EventArgs.Empty);
        }

        static Win.RECT Rc(Rectangle r)
        {
            Win.RECT rc = new Win.RECT();
            rc.left = r.Left; rc.top = r.Top; rc.right = r.Right; rc.bottom = r.Bottom;
            return rc;
        }

        static Rectangle Rect(Win.RECT rc) { return Rectangle.FromLTRB(rc.left, rc.top, rc.right, rc.bottom); }

        static class Win
        {
            public const int WM_DESTROY = 0x0002, WM_ACTIVATE = 0x0006, WM_SETTINGCHANGE = 0x001A,
                WM_WINDOWPOSCHANGED = 0x0047, WM_DISPLAYCHANGE = 0x007E, WM_NCDESTROY = 0x0082, WM_POWERBROADCAST = 0x0218;
            public const int ABM_NEW = 0, ABM_REMOVE = 1, ABM_QUERYPOS = 2, ABM_SETPOS = 3, ABM_ACTIVATE = 6, ABM_WINDOWPOSCHANGED = 9;
            public const int ABN_POSCHANGED = 1, ABN_FULLSCREENAPP = 2;
            public const int ABE_TOP = 1, ABE_BOTTOM = 3;
            public const int SWP_NOZORDER = 0x0004, SWP_NOACTIVATE = 0x0010, SWP_NOOWNERZORDER = 0x0200;
            public const int SPI_SETWORKAREA = 0x002F;
            public const int PBT_APMRESUMESUSPEND = 0x0007, PBT_APMRESUMEAUTOMATIC = 0x0012;
            public const int MONITOR_DEFAULTTONEAREST = 2;

            [StructLayout(LayoutKind.Sequential)]
            public struct RECT { public int left, top, right, bottom; }

            // 48 bytes in a 64-bit process: four bytes of padding follow cbSize, and hWnd and lParam are pointers.
            [StructLayout(LayoutKind.Sequential)]
            public struct APPBARDATA
            {
                public int cbSize;
                public IntPtr hWnd;
                public int uCallbackMessage;
                public int uEdge;
                public RECT rc;
                public IntPtr lParam;
            }

            [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
            public struct MONITORINFOEX
            {
                public int cbSize;
                public RECT rcMonitor;
                public RECT rcWork;
                public int dwFlags;
                [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string szDevice;
            }

            [DllImport("shell32.dll")]
            public static extern IntPtr SHAppBarMessage(int dwMessage, ref APPBARDATA pData);
            [DllImport("user32.dll", CharSet = CharSet.Unicode)]
            public static extern int RegisterWindowMessage(string lpString);
            [DllImport("user32.dll")]
            [return: MarshalAs(UnmanagedType.Bool)]
            public static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int x, int y, int cx, int cy, int flags);
            [DllImport("user32.dll")]
            [return: MarshalAs(UnmanagedType.Bool)]
            public static extern bool GetWindowRect(IntPtr hWnd, out RECT rc);
            [DllImport("user32.dll")]
            public static extern IntPtr MonitorFromRect(ref RECT rc, int flags);
            [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "GetMonitorInfoW")]
            [return: MarshalAs(UnmanagedType.Bool)]
            public static extern bool GetMonitorInfo(IntPtr hMonitor, ref MONITORINFOEX info);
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
        [DllImport("user32.dll")] public static extern bool PostMessage(IntPtr h, uint msg, IntPtr w, IntPtr l);
        [DllImport("user32.dll")] public static extern IntPtr WindowFromPoint(Point p);
        [DllImport("user32.dll")] public static extern bool RegisterHotKey(IntPtr h, int id, uint mods, uint vk);
        [DllImport("user32.dll")] public static extern bool UnregisterHotKey(IntPtr h, int id);
        [DllImport("user32.dll")] static extern bool IsWindowArranged(IntPtr h);
        [StructLayout(LayoutKind.Sequential)] struct LASTINPUTINFO { public uint cbSize; public uint dwTime; }
        [DllImport("user32.dll")] static extern bool GetLastInputInfo(ref LASTINPUTINFO p);

        // Milliseconds since the last key press or mouse move anywhere. If Windows will not say, "a long time": nothing is read on a guess.
        public static long IdleMs()
        {
            var i = new LASTINPUTINFO { cbSize = (uint)Marshal.SizeOf(typeof(LASTINPUTINFO)) };
            if (!GetLastInputInfo(ref i)) return long.MaxValue;
            return unchecked((uint)Environment.TickCount - i.dwTime);
        }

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
