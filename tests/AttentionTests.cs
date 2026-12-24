// Tests for what a row says and when something counts as read or alerts you. Built together with src\Amberlight.cs by
// test.ps1 (the app's own classes, no copies). Run: .\test.ps1
// Every session, folder and name here is made up. Nothing touches the real data folder: the board tests use a scratch one.
using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading;

namespace Amberlight
{
    static class Tests
    {
        static int passed, failed;

        static void Check(bool ok, string what)
        {
            if (ok) passed++; else failed++;
            Console.WriteLine((ok ? "ok    " : "FAIL  ") + what);
        }

        static void Eq<T>(T got, T want, string what)
        {
            bool ok = EqualityComparer<T>.Default.Equals(got, want);
            Check(ok, what + (ok ? "" : "   got <" + got + "> want <" + want + ">"));
        }

        static Session S(string id, string state, long ts, bool asks = false, long since = 0)
        {
            return new Session { Id = id, Project = id, State = state, Asks = asks, Ts = ts, Since = since > 0 ? since : ts, Detail = "", Task = "", Entry = "cli" };
        }

        [STAThread]
        static int Main()
        {
            Labels();
            Ordering();
            Dwell();
            Store();
            MarksInbox();
            AlertRules();
            Ageing();
            Board_();
            Remote();
            Console.WriteLine();
            Console.WriteLine(passed + " passed, " + failed + " failed");
            return failed == 0 ? 0 : 1;
        }

        // ---------- the label and colour of every state ----------

        static void Labels()
        {
            var table = new[]
            {
                new { st = "needs",   asks = false, seen = false, kind = Kind.Needs,   label = "NEEDS YOU", fill = Color.FromArgb(255, 176, 0) },
                new { st = "done",    asks = true,  seen = false, kind = Kind.Needs,   label = "NEEDS YOU", fill = Color.FromArgb(255, 176, 0) },
                new { st = "done",    asks = true,  seen = true,  kind = Kind.Needs,   label = "NEEDS YOU", fill = Color.FromArgb(255, 176, 0) }, // reading a question does not answer it
                new { st = "failed",  asks = false, seen = false, kind = Kind.Failed,  label = "FAILED",    fill = Color.FromArgb(248, 81, 73) },
                new { st = "failed",  asks = false, seen = true,  kind = Kind.Idle,    label = "IDLE",      fill = Attn.Grey },
                new { st = "done",    asks = false, seen = false, kind = Kind.New,     label = "NEW",       fill = Color.FromArgb(56, 139, 253) },
                new { st = "done",    asks = false, seen = true,  kind = Kind.Idle,    label = "IDLE",      fill = Attn.Grey },
                new { st = "working", asks = false, seen = false, kind = Kind.Working, label = "WORKING",   fill = Color.FromArgb(63, 185, 80) },
                new { st = "ready",   asks = false, seen = false, kind = Kind.Ready,   label = "IDLE",      fill = Attn.Grey },
            };
            foreach (var t in table)
            {
                var s = S("x", t.st, 1000, t.asks);
                s.Seen = t.seen;
                string name = t.st + (t.asks ? "+asks" : "") + (t.seen ? "+read" : "");
                Eq(s.Kind, t.kind, "kind of " + name);
                Eq(Attn.Label(s.Kind), t.label, "label of " + name);
                Eq(Attn.Fill(s.Kind).ToArgb(), t.fill.ToArgb(), "colour of " + name);
            }
            Check(Attn.Label(Kind.Ready) == Attn.Label(Kind.Idle) && Kind.Ready != Kind.Idle, "Ready looks like Idle but is a separate kind in code");

            // Readable in both themes: label text on the window background, and dark text on each solid fill.
            foreach (var light in new[] { false, true })
            {
                Color bg = light ? Attn.BgLight : Attn.BgDark;
                foreach (Kind k in Enum.GetValues(typeof(Kind)))
                    Check(Attn.Contrast(Attn.TextOn(k, light), bg) >= 4.5, (light ? "light " : "dark ") + k + " text contrast " + Attn.Contrast(Attn.TextOn(k, light), bg).ToString("0.0") + " >= 4.5");
            }
            foreach (Kind k in new[] { Kind.Needs, Kind.Failed, Kind.New, Kind.Working })
                Check(Attn.Contrast(Theme.OnLit, Attn.Fill(k)) >= 4.5, k + " label on its pill: contrast " + Attn.Contrast(Theme.OnLit, Attn.Fill(k)).ToString("0.0"));

            long now = 10L * 3600 * 1000;
            Eq(Attn.Why(S("a", "done", 1000, false, now - 2L * 3600 * 1000), now), "Finished \u00b7 2 h ago", "why: finished 2 h ago");
            Eq(Attn.Why(S("a", "needs", 1000, false, now - 5 * 60 * 1000), now), "Asked \u00b7 5 min ago", "why: asked 5 min ago");
            Eq(Attn.Why(S("a", "failed", 1000, false, now - 3600 * 1000), now), "Failed \u00b7 1 h ago", "why: failed 1 h ago");
            Eq(Attn.Why(S("a", "working", 1000, false, now - 12 * 60 * 1000), now), "Running \u00b7 12 min", "why: running 12 min");
            var bgJob = S("a", "working", 1000, false, now - 3 * 60 * 1000); bgJob.Detail = Attn.BackgroundJob;
            Eq(Attn.Why(bgJob, now), "Background job \u00b7 3 min", "why: background job");

            var mix = new List<Session> { S("a", "needs", 1), S("b", "done", 2), S("c", "done", 3), S("d", "done", 4), S("e", "failed", 5), S("f", "working", 6) };
            Eq(Attn.Summary(mix), "1 needs you \u00b7 1 failed \u00b7 3 new \u00b7 1 working", "summary with every state");
            Eq(Attn.Summary(new List<Session> { S("a", "needs", 1), S("b", "done", 2), S("c", "done", 3), S("d", "done", 4) }), "1 needs you \u00b7 3 new", "summary: 1 needs you, 3 new");
            Eq(Attn.Summary(new List<Session>()), "No sessions", "summary of nothing");
            Eq(Attn.Summary(new List<Session> { new Session { Id = "q", State = "ready", Project = "q" } }), "All idle", "summary all idle");
            Eq(Attn.Top(mix), Kind.Needs, "summary colour follows the most urgent");
        }

        static void Ordering()
        {
            var list = new List<Session>
            {
                S("idle", "done", 10), S("work", "working", 11), S("new-old", "done", 12, false, 100), S("new-recent", "done", 13, false, 500),
                S("fail", "failed", 14, false, 900), S("needs", "needs", 15, false, 800), S("asks", "done", 16, true, 50),
            };
            list.First(x => x.Id == "idle").Seen = true;
            list.Sort(Attn.Urgency);
            // asks (needs, waiting since 50) before needs (since 800): longest-waiting first
            Eq(string.Join(",", list.Select(x => x.Id)), "asks,needs,fail,new-old,new-recent,work,idle", "order: needs you, failed, new, working, idle; longest-waiting first");
        }

        // ---------- when a finished turn is read ----------

        static void Dwell()
        {
            const long T = 1000000000;
            // Opened after the finish: read 3 seconds later.
            var r = new ReadStore();
            Check(!r.Watch("s", T, true, false, T + 20000, 0), "opened: not read in the same instant");
            Check(!r.Watch("s", T, true, false, T + 22000, 100), "opened 2 s ago: not read");
            Check(r.Watch("s", T, true, false, T + 23000, 100), "opened 3 s ago: read");
            Check(r.IsRead("s", T), "...and recorded");

            // In front when the turn ends, for an hour before: 15 s from the finish, not 3.
            r = new ReadStore();
            r.Track("s", true, T - 3600000);
            Check(!r.Watch("s", T, true, false, T + 500, 0), "in front as it finishes: not read");
            Check(!r.Watch("s", T, true, false, T + 14000, 0), "in front 14 s after the finish: not read");
            Check(r.Watch("s", T, true, false, T + 15000, 0), "in front 15 s after the finish: read");

            // A window that other sessions share: opening it does not say which one you looked at.
            r = new ReadStore();
            r.Watch("s", T, true, true, T + 20000, 0);
            Check(!r.Watch("s", T, true, true, T + 34000, 0), "shared window, 14 s: not read");
            Check(r.Watch("s", T, true, true, T + 35000, 0), "shared window, 15 s: read");

            // In front, but nobody at the keyboard.
            r = new ReadStore();
            r.Watch("s", T, true, false, T, 0);
            Check(!r.Watch("s", T, true, false, T + 60000, 40000), "a minute in front without input: not read");
            Check(r.Watch("s", T, true, false, T + 61000, 2000), "input arrives: read");

            // A break resets the clock.
            r = new ReadStore();
            r.Watch("s", T, true, false, T + 1000, 0);
            r.Watch("s", T, false, false, T + 2000, 0);
            Check(!r.Watch("s", T, true, false, T + 5000, 0), "left the front and came back: clock restarts");
            Check(r.Watch("s", T, true, false, T + 8000, 0), "...3 s after coming back: read");

            // Mark unread while it is in front: it is not read again until you have looked away.
            r = new ReadStore();
            r.MarkRead("s", T);
            Check(r.MarkUnread("s", T) && !r.IsRead("s", T), "mark unread puts it back");
            r.Watch("s", T, true, false, T + 100000, 0);
            Check(!r.Watch("s", T, true, false, T + 130000, 0), "still in front after mark unread: stays unread");
            r.Watch("s", T, false, false, T + 131000, 0);
            r.Watch("s", T, true, false, T + 132000, 0);
            Check(r.Watch("s", T, true, false, T + 135000, 0), "after looking away and back: can be read again");

            // A new prompt is a new ts: the old mark no longer applies.
            r = new ReadStore();
            r.MarkRead("s", T);
            Check(!r.IsRead("s", T + 5000), "a new finish (new ts) is unread");
        }

        // ---------- the file, and surviving a restart ----------

        static string Scratch(string name)
        {
            string d = Path.Combine(Path.GetTempPath(), "amberlight-test-" + name + "-" + Guid.NewGuid().ToString("N").Substring(0, 8));
            Directory.CreateDirectory(d);
            return d;
        }

        static void Store()
        {
            string dir = Scratch("store"), f = Path.Combine(dir, "seen.txt");
            try
            {
                var r = new ReadStore();
                r.MarkRead("a", 100); r.MarkRead("b", 200);
                Check(r.Save(f, null), "seen.txt is written");
                Check(!File.Exists(f + ".tmp"), "...through a temporary file that is gone");
                var again = new ReadStore();
                again.Load(f);
                Check(again.IsRead("a", 100) && again.IsRead("b", 200), "restart: read marks come back");
                Check(!again.IsRead("a", 101), "restart: a newer finish is still unread");
                again.MarkUnread("a", 100);
                again.Save(f, null);
                var third = new ReadStore(); third.Load(f);
                Check(!third.IsRead("a", 100) && third.IsRead("b", 200), "mark unread survives a restart");
                Eq(File.ReadAllLines(f).Length, 1, "unread = no line for it");
            }
            finally { Directory.Delete(dir, true); }
        }

        // ---------- the marks inbox ----------

        static void MarksInbox()
        {
            string dir = Scratch("marks");
            try
            {
                long now = (long)(DateTime.UtcNow - new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalMilliseconds;
                var done = S("one", "done", 5000); var other = S("two", "done", 6000); var work = S("three", "working", 7000);
                var byId = new Dictionary<string, Session> { { "one", done }, { "two", other }, { "three", work } };
                var r = new ReadStore();
                Action<string, string, int> put = (name, text, ageMinutes) =>
                {
                    string p = Path.Combine(dir, name);
                    File.WriteAllText(p, text);
                    File.SetLastWriteTimeUtc(p, DateTime.UtcNow.AddMinutes(-ageMinutes));
                };
                put("good.txt", "read one 5000\n", 0);
                put("wrong-ts.txt", "read two 5999", 0);
                put("old.txt", "read two 6000", 11);
                put("not-done.txt", "read three 7000", 0);
                put("junk.txt", "hello", 0);
                put("unknown.txt", "read nobody 1", 0);
                put("ignored.tmp", "read two 6000", 0);
                int n = Marks.Apply(dir, byId, r, now, null);
                Eq(n, 1, "marks inbox: one request applied");
                Check(r.IsRead("one", 5000) && done.Seen, "good request marks it read");
                Check(!r.IsRead("two", 6000) && !r.IsRead("two", 5999), "wrong ts: dropped, nothing marked");
                Check(!r.IsRead("three", 7000), "a working session is not marked");
                Check(Directory.GetFiles(dir, "*.txt").Length == 0, "every request file is deleted (applied, dropped, expired, junk)");
                Check(File.Exists(Path.Combine(dir, "ignored.tmp")), "a file still under its temporary name is left alone");

                put("back.txt", "unread one 5000", 0);
                Marks.Apply(dir, byId, r, now, null);
                Check(!r.IsRead("one", 5000) && !done.Seen, "unread request puts it back");

                put("fresh.txt", "read two 6000", 9);
                Marks.Apply(dir, byId, r, now, null);
                Check(r.IsRead("two", 6000), "a 9 minute old request is still honoured");
            }
            finally { Directory.Delete(dir, true); }
        }

        // ---------- notifications ----------

        static void AlertRules()
        {
            var noon = new DateTime(2026, 12, 21, 12, 0, 0);
            var a = new Alerts();
            var q = S("q", "needs", 100, false, 100);
            var list = new List<Session> { q, S("n", "done", 50) };
            List<Session> fresh;
            Check(a.Decide(list, noon, out fresh).Count == 0 && fresh.Count == 0, "first look at what is already there alerts nothing");
            Check(a.Decide(list, noon, out fresh).Count == 0, "...and neither does the next scan");

            var q2 = S("q2", "needs", 200, false, 200);
            list.Add(q2);
            var got = a.Decide(list, noon, out fresh);
            Check(got.Count == 1 && got[0].Id == "q2", "a new question: one alert");
            Check(a.Decide(list, noon, out fresh).Count == 0, "same question on the next scan: no second alert");
            q2.Ts = 250; // another hook event while it still waits: still the same wait
            Check(a.Decide(list, noon, out fresh).Count == 0, "same open question, newer ts: no second alert");
            q2.State = "working"; q2.Since = 260; a.Decide(list, noon, out fresh);
            q2.State = "needs"; q2.Since = 300; q2.Ts = 300;
            Check(a.Decide(list, noon, out fresh).Count == 1, "asks again after working: a second alert");

            var fin = S("f", "done", 400);
            list.Add(fin);
            got = a.Decide(list, noon, out fresh);
            Check(got.Count == 0 && fresh.Count == 1, "new results: no toast, but it is fresh (the bar pulses it)");
            var fail = S("x", "failed", 500);
            list.Add(fail);
            got = a.Decide(list, noon, out fresh);
            Check(got.Count == 1 && got[0].Id == "x", "failed: alert");
            fin.Seen = true; fin.Seen = false;
            Check(a.Decide(list, noon, out fresh).Count == 0, "unread again (mark unread): not announced again");

            // level off
            a = new Alerts { Level1 = false };
            a.Decide(new List<Session>(), noon, out fresh);
            Check(a.Decide(new List<Session> { S("z", "needs", 1) }, noon, out fresh).Count == 0, "level 1 off: no alert");

            // quiet hours
            a = new Alerts(); int f, t;
            Check(Alerts.ParseQuiet("22:00-07:00", out f, out t), "quiet hours parse");
            a.QuietFrom = f; a.QuietTo = t;
            a.Decide(new List<Session>(), noon, out fresh);
            Check(Alerts.InQuiet(f, t, 23 * 60) && Alerts.InQuiet(f, t, 3 * 60) && !Alerts.InQuiet(f, t, 12 * 60) && !Alerts.InQuiet(f, t, 7 * 60), "quiet hours wrap past midnight; 07:00 is out");
            Check(a.Decide(new List<Session> { S("z", "needs", 1) }, new DateTime(2026, 12, 21, 23, 30, 0), out fresh).Count == 0, "inside quiet hours: no alert");
            Check(fresh.Count == 1, "...but the row is still fresh");
            Check(a.Decide(new List<Session> { S("z", "needs", 1) }, noon, out fresh).Count == 0, "the one missed in quiet hours is not announced later");
            Check(a.Decide(new List<Session> { S("z", "needs", 1), S("y", "needs", 2) }, noon, out fresh).Count == 1, "outside quiet hours: alerts again");

            // mute
            a = new Alerts(); a.Muted.Add("m");
            a.Decide(new List<Session>(), noon, out fresh);
            got = a.Decide(new List<Session> { S("m", "needs", 1), S("o", "needs", 2) }, noon, out fresh);
            Check(got.Count == 1 && got[0].Id == "o", "muted session: no alert, others still alert");
            Check(fresh.Count == 2, "...the muted row still shows as fresh");

            // watch
            a = new Alerts();
            var wl = new List<Session> { S("w", "working", 1) };
            a.Decide(wl, noon, out fresh);
            a.Watched.Add("w");
            wl[0].State = "done"; wl[0].Ts = wl[0].Since = 900;
            got = a.Decide(wl, noon, out fresh);
            Check(got.Count == 1 && got[0].Id == "w", "watched session finishing: treated as level 1");
            Check(!a.Watched.Contains("w") && a.Dirty, "...and the watch ends");
            wl[0].State = "working"; wl[0].Ts = wl[0].Since = 1000; a.Decide(wl, noon, out fresh);
            wl[0].State = "done"; wl[0].Ts = wl[0].Since = 1100;
            Check(a.Decide(wl, noon, out fresh).Count == 0, "its next finish is level 2 again: no toast");

            // looking at it
            a = new Alerts();
            a.Decide(new List<Session>(), noon, out fresh);
            var seen = S("l", "needs", 1); seen.Front = true;
            Check(a.Decide(new List<Session> { seen }, noon, out fresh).Count == 0, "its window is in front: no alert");
        }

        // ---------- ageing ----------

        static void Ageing()
        {
            var done = S("d", "done", 1); Board.Age(done);
            Eq(done.Kind, Kind.New, "ageing leaves an unread finish unread");
            var work = S("w", "working", 1); Board.Age(work);
            Eq(work.Kind, Kind.Ready, "ageing ends a turn that was still 'running'");
        }

        // ---------- the real Board, on a scratch data folder ----------

        static void Put(string dir, string id, string state, long ts, bool asks = false, long pid = 0, string extra = "")
        {
            string json = "{\"session\":\"" + id + "\",\"project\":\"proj-" + id + "\",\"projectDir\":\"\",\"entry\":\"cli\",\"pid\":" + pid + ",\"state\":\"" + state
                + "\",\"detail\":\"\",\"asks\":" + (asks ? "true" : "false") + ",\"task\":\"made up\",\"since\":" + ts + ",\"ts\":" + ts + extra + "}";
            File.WriteAllText(Path.Combine(dir, "status", id + ".json"), json);
        }

        static Kind KindIn(Board b, string id) { return b.Sessions.First(x => x.Id == id).Kind; }

        static void Board_()
        {
            string home = Scratch("board");
            Directory.CreateDirectory(Path.Combine(home, "status"));
            Board.HomeOverride = home;
            long now = Board.Now();
            try
            {
                Put(home, "fin", "done", now - 60000);
                Put(home, "ask", "done", now - 60000, true);
                Put(home, "bad", "failed", now - 60000);
                Put(home, "aaa", "working", now - 60000);
                Put(home, "gone", "done", now - 60000, false, 3999999999L);
                var b = new Board(false, false, false);
                b.Scan();
                Eq(KindIn(b, "fin"), Kind.New, "board: a finished turn is New");
                Eq(KindIn(b, "ask"), Kind.Needs, "board: a reply that ends on a question is Needs you");
                Eq(KindIn(b, "bad"), Kind.Failed, "board: a failed status file is Failed");
                Eq(KindIn(b, "aaa"), Kind.Working, "board: working");
                Eq(string.Join(",", b.Sessions.Select(x => x.Id)), "aaa,ask,bad,fin", "board: default order is the fixed one (by name), whatever the states");
                b.sortUrgency = true; b.Scan();
                Eq(string.Join(",", b.Sessions.Select(x => x.Id)), "ask,bad,fin,aaa", "board: with the urgency toggle on, needs you, failed, new, working");
                b.sortUrgency = false; b.Scan();

                // These rows have no window: a click that opens nothing reads nothing.
                foreach (var s in b.Sessions.ToList()) b.Jump(s);
                b.Scan();
                Eq(KindIn(b, "fin"), Kind.New, "click that found no window: still New");
                Eq(KindIn(b, "bad"), Kind.Failed, "click that found no window, failed row: still Failed");
                Check(!File.Exists(Path.Combine(home, "seen.txt")), "click that found no window writes nothing to seen.txt");
                // Many scans with nobody looking: still unread (no age, no window rule).
                for (int i = 0; i < 3; i++) b.Scan();
                Eq(KindIn(b, "fin"), Kind.New, "repeated scans: still New");
                // A click that did open its window or tab reads it at once. A question it does not touch.
                foreach (var s in b.Sessions.ToList()) b.Opened(s);
                Check(b.Sessions.First(x => x.Id == "fin").Kind == Kind.Idle, "opened: Idle at once");
                b.Scan();
                Eq(KindIn(b, "fin"), Kind.Idle, "opened: read, and stays read");
                Eq(KindIn(b, "bad"), Kind.Idle, "opened a failed one: read");
                Eq(KindIn(b, "ask"), Kind.Needs, "opened a question: still needs you");
                b.MarkUnread(b.Sessions.First(x => x.Id == "fin"));
                b.MarkUnread(b.Sessions.First(x => x.Id == "bad"));

                // The session starts again: same finish, new process, same ts. Still unread.
                Put(home, "fin", "done", now - 60000, false, 0, ",\"extra\":1");
                b.Scan();
                Eq(KindIn(b, "fin"), Kind.New, "session reloaded (record rewritten, same ts): still New");

                // Mark read, mark unread, mark all.
                b.MarkRead(b.Sessions.First(x => x.Id == "fin"));
                Eq(KindIn(b, "fin"), Kind.Idle, "Mark read: Idle");
                b.MarkUnread(b.Sessions.First(x => x.Id == "fin"));
                Eq(KindIn(b, "fin"), Kind.New, "Mark unread: New again");
                b.MarkRead(b.Sessions.First(x => x.Id == "fin"));
                b.MarkRead(b.Sessions.First(x => x.Id == "ask"));
                Eq(KindIn(b, "ask"), Kind.Needs, "Mark read on a question: still Needs you");
                b.MarkAllRead();
                Eq(KindIn(b, "bad"), Kind.Idle, "Mark all read: the failure is read");
                Eq(KindIn(b, "ask"), Kind.Needs, "Mark all read: the question is not touched");
                b.MarkUnread(b.Sessions.First(x => x.Id == "bad"));

                // The phone's request, through the inbox.
                Directory.CreateDirectory(Path.Combine(home, "marks"));
                File.WriteAllText(Path.Combine(home, "marks", "r1.txt"), "read bad " + b.Sessions.First(x => x.Id == "bad").Ts);
                File.WriteAllText(Path.Combine(home, "marks", "r2.txt"), "unread fin 1");
                b.Scan();
                Eq(KindIn(b, "bad"), Kind.Idle, "inbox: a good request marks it read at the next scan");
                Eq(KindIn(b, "fin"), Kind.Idle, "inbox: a request with the wrong ts changes nothing");
                Check(Directory.GetFiles(Path.Combine(home, "marks")).Length == 0, "inbox: both files deleted");

                // A restart: a new Board on the same folder sees the same read and unread.
                b.Dispose();
                var b2 = new Board(false, false, false);
                b2.Scan();
                Eq(KindIn(b2, "fin"), Kind.Idle, "restart: a read finish is still read");
                Eq(KindIn(b2, "bad"), Kind.Idle, "restart: the read failure is still read");
                b2.MarkUnread(b2.Sessions.First(x => x.Id == "fin"));
                b2.Dispose();
                var b3 = new Board(false, false, false);
                b3.Scan();
                Eq(KindIn(b3, "fin"), Kind.New, "restart: marked unread stays unread");

                // A session whose process is gone: an unread finish is parked, a read one is dropped.
                Check(!b3.Sessions.Any(x => x.Id == "gone"), "dead session is not listed");
                Check(File.Exists(Path.Combine(home, "parked", "gone.json")), "its unread finish is parked, not deleted");
                Check(!File.Exists(Path.Combine(home, "status", "gone.json")), "...and leaves the status folder");
                b3.Dispose();
            }
            finally { Board.HomeOverride = null; try { Directory.Delete(home, true); } catch { } }
        }

        // ---------- sessions from other PCs (remote\) ----------

        static void PutRemote(string home, string id, string state, long since, long ts, bool unread = false, string app = "claude-code", string url = "https://dash.example.test/s/1", string pc = "Laptop-2", string project = "remote-proj", string detail = "")
        {
            string j = "{\"session\":\"" + id + "\",\"pc\":\"" + pc + "\",\"project\":\"" + project + "\",\"app\":\"" + app + "\",\"state\":\"" + state + "\",\"unread\":" + (unread ? "true" : "false")
                + ",\"detail\":\"" + detail + "\",\"since\":" + since + ",\"ts\":" + ts + ",\"url\":\"" + url + "\"}";
            Directory.CreateDirectory(Path.Combine(home, "remote"));
            File.WriteAllText(Path.Combine(home, "remote", id + ".json"), j);
        }

        static void Alive(string home, long sec) { Directory.CreateDirectory(Path.Combine(home, "remote")); File.WriteAllText(Path.Combine(home, "remote", "alive.txt"), sec.ToString()); }

        static void Remote()
        {
            string home = Scratch("remote");
            long nowSec = (long)(DateTime.UtcNow - new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalSeconds;
            try
            {
                // every state, as the same kinds, labels and colours as a local row
                Alive(home, nowSec - 10);
                PutRemote(home, "r-needs", "needs", nowSec - 300, nowSec - 300, false, "claude-code", "https://dash.example.test/s/needs", "Laptop-2", "p1", "Wants to use Bash");
                PutRemote(home, "r-fail", "failed", nowSec - 3600, nowSec - 3600, true);
                PutRemote(home, "r-failread", "failed", nowSec - 3600, nowSec - 3600, false);
                PutRemote(home, "r-new", "done", nowSec - 7200, nowSec - 7200, true);
                PutRemote(home, "r-idle", "done", nowSec - 7200, nowSec - 7200, false);
                PutRemote(home, "r-work", "working", nowSec - 600, nowSec - 600);
                PutRemote(home, "r-ready", "ready", nowSec - 600, nowSec - 600);
                var rows = RemoteRows.Load(home, nowSec).ToDictionary(x => x.RemoteId);
                Eq(rows.Count, 7, "remote: seven files, seven rows");
                Eq(rows["r-needs"].Kind, Kind.Needs, "remote needs: Needs you");
                Eq(rows["r-fail"].Kind, Kind.Failed, "remote failed + unread: Failed");
                Eq(rows["r-failread"].Kind, Kind.Idle, "remote failed + read: Idle");
                Eq(rows["r-new"].Kind, Kind.New, "remote done + unread: New");
                Eq(rows["r-idle"].Kind, Kind.Idle, "remote done + read: Idle");
                Eq(rows["r-work"].Kind, Kind.Working, "remote working: Working");
                Eq(rows["r-ready"].Kind, Kind.Ready, "remote ready: Ready");
                Eq(Attn.Label(rows["r-new"].Kind) + "/" + Attn.Label(rows["r-fail"].Kind) + "/" + Attn.Label(rows["r-needs"].Kind), "NEW/FAILED/NEEDS YOU", "remote labels are the local ones");
                long now = nowSec * 1000;
                Eq(Attn.Why(rows["r-new"], now), "Finished \u00b7 2 h ago", "remote why and since when");
                Eq(Attn.Why(rows["r-needs"], now), "Asked \u00b7 5 min ago", "remote asked why and since when");
                Eq(RowKit.Where(rows["r-new"]), "remote \u00b7 Laptop-2", "remote tag: remote \u00b7 <pc>");
                Eq(rows["r-needs"].Detail, "Wants to use Bash", "remote detail is the row's reason line");
                Eq(Attn.Summary(rows.Values.ToList()), "1 needs you \u00b7 1 failed \u00b7 1 new \u00b7 1 working", "summary counts remote rows");

                // stale or missing alive.txt hides everything
                Alive(home, nowSec - 121);
                Eq(RemoteRows.Load(home, nowSec).Count, 0, "alive.txt 121 s old: no remote rows");
                Alive(home, nowSec - 119);
                Eq(RemoteRows.Load(home, nowSec).Count, 7, "alive.txt 119 s old: rows shown");
                Alive(home, nowSec + 3600);
                Eq(RemoteRows.Load(home, nowSec).Count, 0, "alive.txt from the future: no rows");
                File.WriteAllText(Path.Combine(home, "remote", "alive.txt"), "yesterday");
                Eq(RemoteRows.Load(home, nowSec).Count, 0, "alive.txt not a number: no rows");
                File.Delete(Path.Combine(home, "remote", "alive.txt"));
                Eq(RemoteRows.Load(home, nowSec).Count, 0, "alive.txt missing: no rows");
                Alive(home, nowSec);

                // malformed and oversized files, and fields that must not be trusted
                File.WriteAllText(Path.Combine(home, "remote", "bad1.json"), "{not json");
                File.WriteAllText(Path.Combine(home, "remote", "bad2.json"), "[1,2,3]");
                File.WriteAllText(Path.Combine(home, "remote", "bad3.json"), "{\"session\":\"x y\",\"state\":\"done\",\"app\":\"browser\",\"since\":1,\"ts\":1}");
                File.WriteAllText(Path.Combine(home, "remote", "bad4.json"), "{\"session\":\"ok\",\"state\":\"exploding\",\"app\":\"browser\",\"since\":1,\"ts\":1}");
                File.WriteAllText(Path.Combine(home, "remote", "bad5.json"), "{\"session\":\"ok5\",\"state\":\"done\",\"app\":\"toaster\",\"since\":1,\"ts\":1}");
                File.WriteAllText(Path.Combine(home, "remote", "bad6.json"), "{\"session\":\"ok6\",\"state\":\"done\",\"app\":\"browser\",\"since\":\"soon\",\"ts\":1}");
                PutRemote(home, "huge", "done", nowSec, nowSec, true, "browser", "https://dash.example.test/x", "pc", "big", new string('a', 6000));
                Eq(RemoteRows.Load(home, nowSec).Count, 7, "malformed, wrong-typed, unknown-state and oversized files are ignored");
                PutRemote(home, "long", "done", nowSec, nowSec, true, "browser", "https://dash.example.test/x", new string('p', 300), new string('q', 300), new string('d', 900));
                var lg = RemoteRows.Load(home, nowSec).First(x => x.RemoteId == "long");
                Check(lg.Pc.Length <= 40 && lg.Project.Length <= 60 && lg.Task.Length <= 160, "long fields are cut (pc 40, title 60, detail 160)");
                PutRemote(home, "ctl", "done", nowSec, nowSec, true, "browser", "https://dash.example.test/x", "pc", "a\\u0007b\\nc", "x");
                Check(RemoteRows.Load(home, nowSec).First(x => x.RemoteId == "ctl").Project == "a b c", "control characters in text are replaced");

                // addresses: only https (or http://localhost)
                Check(RemoteRows.SafeUrl("https://dash.example.test/s/1") && RemoteRows.SafeUrl("http://localhost:8080/s/1"), "https and http://localhost are usable");
                foreach (var bad in new[] { "http://dash.example.test/", "file:///C:/Windows/notepad.exe", "C:\\Windows\\notepad.exe", "javascript:alert(1)", "ftp://x/y", "cmd /c calc", "http://localhost.evil.test/", "http://localhost@evil.test/", "https://user:pw@evil.test/", "", "https://" + new string('a', 2100) })
                    Check(!RemoteRows.SafeUrl(bad), "address ignored: " + (bad.Length > 30 ? bad.Substring(0, 30) : bad));
                PutRemote(home, "nourl", "done", nowSec, nowSec, true, "browser", "file:///C:/x");
                Check(RemoteRows.Load(home, nowSec).First(x => x.RemoteId == "nourl").Url == "", "a row with an unusable address is kept, with no address");
                foreach (var f in new[] { "bad1", "bad2", "bad3", "bad4", "bad5", "bad6", "huge", "long", "ctl", "nourl" }) File.Delete(Path.Combine(home, "remote", f + ".json"));

                // on the board
                Directory.CreateDirectory(Path.Combine(home, "status"));
                Put(home, "zlocal", "done", Board.Now() - 60000);
                Put(home, "alocal", "working", Board.Now() - 60000);
                Board.HomeOverride = home;
                var opened = new List<string>();
                var saved = Board.UrlOpener;
                Board.UrlOpener = u => opened.Add(u);
                var b = new Board(false, false, false);
                try
                {
                    b.Scan();
                    var ids = b.Sessions.Select(x => x.Id).ToList();
                    Check(ids.Take(2).All(x => x.EndsWith("local")) && ids.Skip(2).All(x => x.StartsWith("remote-")), "chip order: local first, remote after");
                    Eq(string.Join(",", ids.Skip(2)), "remote-r-needs,remote-r-fail,remote-r-failread,remote-r-idle,remote-r-new,remote-r-ready,remote-r-work", "chip order: remote ones keep their own fixed order (by PC, title, id), whatever their states");
                    Eq(Attn.Summary(b.Sessions), "1 needs you \u00b7 1 failed \u00b7 2 new \u00b7 2 working", "board summary counts local and remote rows");

                    var rn = b.Sessions.First(x => x.RemoteId == "r-needs");
                    b.Jump(rn);
                    Eq(string.Join("|", opened), "https://dash.example.test/s/needs", "click on a remote row opens its address, once");
                    b.Jump(b.Sessions.First(x => x.RemoteId == "r-ready"));
                    Eq(opened.Count, 2, "click on a remote row opens its page");
                    Check(File.Exists(Path.Combine(home, "remote", "r-needs.json")) && !File.Exists(Path.Combine(home, "seen.txt")), "click writes nothing: not into remote\\, not into seen.txt");

                    // marks
                    var rnew = b.Sessions.First(x => x.RemoteId == "r-new");
                    b.MarkRead(rnew);
                    var outbox = Directory.GetFiles(Path.Combine(home, "remote-marks"));
                    Eq(outbox.Length, 1, "Mark read on a remote row: one request file");
                    Check(outbox[0].EndsWith(".txt") && !Directory.GetFiles(Path.Combine(home, "remote-marks"), "*.tmp").Any(), "...named .txt, no temporary left");
                    Eq(File.ReadAllText(outbox[0]), "read r-new " + (nowSec - 7200) + "\n", "...containing: read <session> <ts>");
                    b.MarkUnread(b.Sessions.First(x => x.RemoteId == "r-idle"));
                    var all = Directory.GetFiles(Path.Combine(home, "remote-marks")).Select(File.ReadAllText).OrderBy(x => x).ToList();
                    Check(all.Contains("unread r-idle " + (nowSec - 7200) + "\n"), "Mark unread: unread <session> <ts>");
                    Check(!File.Exists(Path.Combine(home, "seen.txt")), "remote marks never touch seen.txt");
                    Check(RemoteRows.WriteMark(Path.Combine(home, "remote-marks"), "read", b.Sessions.First(x => !x.Remote)) == null, "a local row never writes a remote request");
                    string oldf = outbox[0];
                    File.SetLastWriteTimeUtc(oldf, DateTime.UtcNow.AddMinutes(-11));
                    b.Scan();
                    Check(!File.Exists(oldf), "a request older than 10 minutes is deleted unsent");
                    Eq(RemoteRows.WriteMark(Path.Combine(home, "remote-marks"), "delete", rnew), (string)null, "only read and unread are written");

                    // notifications, mute, watch work for remote rows
                    var al = new Alerts();
                    var l1 = new List<Session>(); List<Session> fresh;
                    al.Decide(l1, DateTime.Now, out fresh);
                    var q = RemoteRows.Load(home, nowSec).First(x => x.RemoteId == "r-needs");
                    l1.Add(q);
                    Eq(al.Decide(l1, DateTime.Now, out fresh).Count, 1, "a remote question alerts like a local one");
                    Eq(al.Decide(l1, DateTime.Now, out fresh).Count, 0, "...once");
                    al.Muted.Add(q.Id);
                    var q2 = RemoteRows.Load(home, nowSec).First(x => x.RemoteId == "r-fail"); q2.Id = "remote-other"; l1.Add(q2);
                    Eq(al.Decide(l1, DateTime.Now, out fresh).Count, 1, "a muted remote row stays quiet, others still alert");
                    var w = RemoteRows.Load(home, nowSec).First(x => x.RemoteId == "r-new"); w.State = "working"; w.Seen = false; w.Id = "remote-watch";
                    var l2 = new List<Session> { w };
                    var a2 = new Alerts(); a2.Decide(l2, DateTime.Now, out fresh);
                    a2.Watched.Add(w.Id); w.State = "done"; w.Ts += 1000; w.Since = w.Ts;
                    Eq(a2.Decide(l2, DateTime.Now, out fresh).Count, 1, "watching a remote row: its finish is level 1");

                    // the setting
                    b.remoteOn = false;
                    b.Scan();
                    Check(b.Sessions.Count == 2 && b.Sessions.All(x => !x.Remote), "setting off: no remote rows");
                    b.remoteOn = true;
                    Alive(home, nowSec - 500);
                    b.Scan();
                    Check(b.Sessions.All(x => !x.Remote), "board with a stale alive.txt: no remote rows");
                }
                finally { b.Dispose(); Board.UrlOpener = saved; }
            }
            finally { Board.HomeOverride = null; try { Directory.Delete(home, true); } catch { } }
        }
    }
}
