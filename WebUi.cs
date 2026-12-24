// The web UI's side of PadDeck: a page on http://localhost:8765 to watch the pads, play virtual pads,
// remap buttons and change settings. Shared by both builds, so C# 5.
//
// Threads: Hub and Mapper belong to the host loop. The web server's threads never touch them. They put commands
// in a queue that Tick() empties on the host thread, and read text that Tick() has published (state, keymap)
// or that is guarded by a lock (the two logs).
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;

namespace PadDeck
{
    class LogEntry
    {
        public int Seq, Rev, Count = 1;
        public long T;
        public string Kind, Key, Text;
        public bool Bad;
    }

    // The last few lines of something. Lines that repeat (a fader moving) merge into one that changes in place;
    // a reader asks for what changed since the revision it has.
    class LogRing
    {
        readonly object gate = new object();
        readonly List<LogEntry> items = new List<LogEntry>();
        readonly int capacity;
        int seq, rev;

        public LogRing(int capacity) { this.capacity = capacity; }

        public void Push(long t, string kind, string key, string text, bool bad)
        {
            lock (gate)
            {
                var last = items.Count > 0 ? items[items.Count - 1] : null;
                if (key != null && last != null && last.Key == key)
                {
                    last.T = t; last.Text = text; last.Count++; last.Rev = ++rev;
                    return;
                }
                items.Add(new LogEntry { Seq = ++seq, Rev = ++rev, T = t, Kind = kind, Key = key, Text = text, Bad = bad });
                if (items.Count > capacity) items.RemoveAt(0);
            }
        }

        public int Count { get { lock (gate) return items.Count; } }

        public string[] Texts()
        {
            lock (gate) return items.ConvertAll(delegate(LogEntry e) { return e.Text; }).ToArray();
        }

        public string Json(int since)
        {
            lock (gate)
            {
                var b = new StringBuilder("{\"rev\":" + rev + ",\"items\":[");
                bool first = true;
                foreach (var e in items)
                {
                    if (e.Rev <= since) continue;
                    if (!first) b.Append(',');
                    first = false;
                    b.Append("{\"s\":" + e.Seq + ",\"t\":" + e.T + ",\"k\":" + PadJson.Quote(e.Kind) + ",\"x\":" + PadJson.Quote(e.Text)
                        + ",\"n\":" + e.Count + ",\"bad\":" + (e.Bad ? 1 : 0) + "}");
                }
                return b.Append("]}").ToString();
            }
        }
    }

    // Everything the hub sends goes through here: to the MIDI port, or (dry run) nowhere, and into the MIDI log.
    class UiSink : ISink
    {
        readonly ISink real, console;
        readonly Stopwatch clock;
        public volatile bool Dry;
        public readonly LogRing Log = new LogRing(300);

        // console: where a dry run also prints what it would send (the command line option), or null.
        public UiSink(ISink real, ISink console, bool dry, Stopwatch clock)
        {
            this.real = real; this.console = console; Dry = dry; this.clock = clock;
        }

        public bool Send(int status, int data1, int data2)
        {
            bool ok = true;
            if (!Dry) ok = real.Send(status, data1, data2);
            else if (console != null) console.Send(status, data1, data2);
            string label = Actions.Describe(status, data1);
            int type = status & 0xF0;
            if (type == 0xB0) Log.Push(clock.ElapsedMilliseconds, "cc", "cc " + label, label + " = " + data2, !ok);
            else Log.Push(clock.ElapsedMilliseconds, type == 0x90 ? "on" : "off", null, label, !ok);
            return ok;
        }
    }

    // Copies finished lines of the console to a callback, so the UI can show what the console shows.
    class LineTee : TextWriter
    {
        readonly TextWriter inner;
        readonly Action<string> onLine;
        readonly StringBuilder line = new StringBuilder();

        public LineTee(TextWriter inner, Action<string> onLine) { this.inner = inner; this.onLine = onLine; }
        public override Encoding Encoding { get { return inner.Encoding; } }

        public override void Write(char c)
        {
            inner.Write(c);
            if (c == '\n')
            {
                string s = line.ToString();
                line.Length = 0;
                onLine(s);
            }
            else if (c != '\r') line.Append(c);
        }
        public override void Write(string s) { if (s != null) foreach (char c in s) Write(c); }
        public override void WriteLine(string s) { Write(s); Write('\n'); }
        public override void WriteLine() { Write('\n'); }
        public override void Flush() { inner.Flush(); }
    }

    class UiCommand
    {
        public Dictionary<string, string> Args;
        public string Result;
        public ManualResetEvent Done;      // null: nobody waits for the answer
    }

    class VirtualPad
    {
        public Mapper Pad;
        public int Held, Tapped, Lt, Rt, Lx, Ly;
        public bool Active { get { return Held != 0 || Tapped != 0 || Lt != 0 || Rt != 0 || Lx != 0 || Ly != 0; } }
        public void Release() { Held = Tapped = Lt = Rt = Lx = Ly = 0; }
    }

    class WebUi
    {
        const int LearnTimeout = 10000;
        const int SnapshotEvery = 40;

        static readonly string[] BtnNames = { "A", "B", "X", "Y", "Up", "Down", "Left", "Right", "LB", "RB", "L3", "R3", "View", "Menu", "Share" };
        static readonly int[] BtnBits = { Btn.A, Btn.B, Btn.X, Btn.Y, Btn.Up, Btn.Down, Btn.Left, Btn.Right, Btn.LB, Btn.RB, Btn.L3, Btn.R3, Btn.View, Btn.Menu, Btn.Share };

        public readonly UiSink Sink;
        public readonly LogRing Events = new LogRing(200);
        public string Port;                    // the MIDI port name; the host loop opens whatever this says
        public string MidiProblem;             // set by the host while the port will not open
        public string Platform = "";
        public bool Echo = true;               // Say also prints to the console
        public int HttpPort;
        public int PollTimeout = 2000;         // ms without the page asking: let go of its virtual buttons
        public Hub Hub { get; private set; }

        readonly IMidiPort midi;
        readonly string keymapPath;
        readonly Stopwatch clock = Stopwatch.StartNew();
        readonly Queue<UiCommand> queue = new Queue<UiCommand>();
        readonly List<VirtualPad> virtuals = new List<VirtualPad>();
        readonly Dictionary<Mapper, int> uids = new Dictionary<Mapper, int>();
        readonly Dictionary<Mapper, long> buzzedAt = new Dictionary<Mapper, long>();
        readonly TextWriter console = Console.Out;
        HttpServer server;
        TextWriter teeWas;
        long lastPoll, lastSnapshot, learnUntil;
        int nextUid = 1, keymapVersion = 1;
        volatile string snapshot, keymapJson;

        public bool Dry { get { return Sink.Dry; } }
        public long Ms { get { return clock.ElapsedMilliseconds; } }

        public WebUi(IMidiPort midi, string port, bool dry, string keymapPath)
        {
            this.midi = midi; Port = port; this.keymapPath = keymapPath;
            Sink = new UiSink(midi, dry ? new PrintSink() : null, dry, clock);
        }

        // ------------------------------------------------------------ set-up
        public void Attach(Hub hub)
        {
            Hub = hub;
            var buzz = hub.Buzz;
            hub.Buzz = delegate(Mapper m, int pulses, bool isLong) { buzz(m, pulses, isLong); buzzedAt[m] = Ms; };
            if (keymapPath != null && File.Exists(keymapPath))
            {
                try
                {
                    foreach (var problem in Keymap.Apply(File.ReadAllLines(keymapPath))) Say(problem);
                    if (!Keymap.IsDefault()) Say("Using your remapped buttons from " + keymapPath);
                }
                catch (IOException e) { Say("Could not read the keymap: " + e.Message); }
            }
            keymapJson = BuildKeymap();
        }

        // Starts the page. Returns the address, or null if no port was free.
        public string StartServer(int firstPort)
        {
            server = new HttpServer();
            if (!server.Start(firstPort, Handle)) { Say("The web UI could not start: ports " + firstPort + "-" + (firstPort + 9) + " are all in use."); return null; }
            HttpPort = server.Port;
            teeWas = Console.Out;
            Console.SetOut(new LineTee(teeWas, delegate(string s) { if (!s.StartsWith("  midi ")) Events.Push(Ms, "info", null, s, false); }));
            return "http://localhost:" + HttpPort + "/";
        }

        public void Stop()
        {
            if (server != null) server.Stop();
            if (teeWas != null) { Console.SetOut(teeWas); teeWas = null; }
        }

        void Say(string text)
        {
            Events.Push(Ms, "info", null, text, false);
            if (Echo) console.WriteLine(text);
        }

        public static void OpenBrowser(string url)
        {
            try
            {
                string opener = File.Exists("/usr/bin/open") ? "/usr/bin/open" : File.Exists("/usr/bin/xdg-open") ? "/usr/bin/xdg-open" : null;
                if (opener != null) Process.Start(opener, url);
                else Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
            }
            catch (Exception e) { Console.WriteLine("Could not open the browser: " + e.Message); }
        }

        // ------------------------------------------------------------ host thread
        public void Tick(long now)
        {
            while (true)
            {
                UiCommand c;
                lock (queue) { if (queue.Count == 0) break; c = queue.Dequeue(); }
                string result;
                try { result = Execute(c.Args, now); }
                catch (Exception e) { result = Fail("Failed: " + e.Message); }
                c.Result = result;
                if (c.Done != null) c.Done.Set();
            }

            // A closed or frozen page must not leave a button held down in the DJ software.
            if (Ms - Interlocked.Read(ref lastPoll) > PollTimeout)
                foreach (var v in virtuals) v.Release();
            if (Hub.Learning && (now > learnUntil || Ms - Interlocked.Read(ref lastPoll) > PollTimeout)) { Hub.Learning = false; Hub.Learned = 0; }

            foreach (var v in virtuals)
            {
                var input = new PadInput { Buttons = v.Held | v.Tapped, LT = (byte)v.Lt, RT = (byte)v.Rt, LX = (short)v.Lx, LY = (short)v.Ly };
                v.Tapped = 0;
                v.Pad.Update(input, now);
            }

            if (now - lastSnapshot >= SnapshotEvery || snapshot == null) { lastSnapshot = now; snapshot = BuildState(now); }
        }

        static string Ok() { return "{\"ok\":true}"; }
        static string Fail(string why) { return "{\"ok\":false,\"error\":" + PadJson.Quote(why) + "}"; }
        static bool Yes(string v) { return v == "1" || v == "true"; }

        static bool Number(Dictionary<string, string> a, string key, int min, int max, out int value)
        {
            string text;
            value = 0;
            if (!a.TryGetValue(key, out text) || !int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out value)) return false;
            value = Math.Max(min, Math.Min(max, value));
            return true;
        }

        static string Arg(Dictionary<string, string> a, string key) { string v; return a.TryGetValue(key, out v) ? v : ""; }

        Mapper PadFor(Dictionary<string, string> a)
        {
            int id;
            if (!Number(a, "p", 0, int.MaxValue, out id)) return null;
            foreach (var m in Hub.Pads) if (UidOf(m) == id) return m;
            return null;
        }

        VirtualPad VirtualFor(Dictionary<string, string> a)
        {
            var m = PadFor(a);
            foreach (var v in virtuals) if (v.Pad == m && m != null) return v;
            return null;
        }

        int UidOf(Mapper m)
        {
            int id;
            if (!uids.TryGetValue(m, out id)) { id = nextUid++; uids[m] = id; }
            return id;
        }

        // Runs one command on the host thread and returns the JSON answer.
        public string Execute(Dictionary<string, string> a, long now)
        {
            switch (Arg(a, "c"))
            {
                case "btn":
                {
                    var v = VirtualFor(a);
                    if (v == null) return Fail("That is not a virtual pad");
                    string name = Arg(a, "b");
                    bool down = Yes(Arg(a, "d"));
                    int level;
                    if (!Number(a, "v", 1, 255, out level)) level = 255;
                    if (name == "LT") v.Lt = down ? level : 0;
                    else if (name == "RT") v.Rt = down ? level : 0;
                    else
                    {
                        int i = Array.IndexOf(BtnNames, name);
                        if (i < 0) return Fail("Unknown button " + name);
                        if (down) { v.Held |= BtnBits[i]; v.Tapped |= BtnBits[i]; } else v.Held &= ~BtnBits[i];
                    }
                    return Ok();
                }
                case "axis":
                {
                    var v = VirtualFor(a);
                    if (v == null) return Fail("That is not a virtual pad");
                    int n;
                    if (Number(a, "lx", -32768, 32767, out n)) v.Lx = n;
                    if (Number(a, "ly", -32768, 32767, out n)) v.Ly = n;
                    return Ok();
                }
                case "vpad.add":
                {
                    if (virtuals.Count >= 2) return Fail("Two virtual pads is the most");
                    var m = Hub.Connect();
                    int number = virtuals.Exists(delegate(VirtualPad p) { return p.Pad.Name == "Virtual pad 1"; }) ? 2 : 1;
                    m.Name = "Virtual pad " + number;
                    virtuals.Add(new VirtualPad { Pad = m });
                    Say(m.Name + " added.");
                    return Ok();
                }
                case "vpad.remove":
                {
                    var v = VirtualFor(a);
                    if (v == null) return Fail("That is not a virtual pad");
                    Hub.Disconnect(v.Pad);
                    virtuals.Remove(v);
                    Say(v.Pad.Name + " removed.");
                    return Ok();
                }
                case "claim":
                {
                    var m = PadFor(a);
                    if (m == null) return Fail("No such pad");
                    Hub.Claim(m);
                    return Ok();
                }
                case "buzz":
                {
                    var m = PadFor(a);
                    if (m == null) return Fail("No such pad");
                    Hub.Buzz(m, 2, false);
                    return Ok();
                }
                case "dry":
                {
                    bool on = Yes(Arg(a, "on"));
                    if (on == Sink.Dry) return Ok();
                    // Let go of everything on the sink that took it, so no note stays held on either side.
                    Hub.SetBrowsing(false, null);
                    Hub.ReleaseAll();
                    Sink.Dry = on;
                    if (!on) Hub.Resync();     // Traktor missed everything sent while dry
                    Say(on ? "Dry run: nothing is sent to MIDI." : "Live: sending to MIDI port '" + Port + "'.");
                    return Ok();
                }
                case "port":
                {
                    string name = Arg(a, "name").Trim();
                    if (name.Length == 0 || name.Length > 80) return Fail("Give a port name (up to 80 characters)");
                    foreach (char c in name) if (c < 32) return Fail("The port name has a control character");
                    if (name == Port) return Ok();
                    Hub.SetBrowsing(false, null);
                    Hub.ReleaseAll();
                    midi.Close();
                    Port = name;
                    MidiProblem = null;
                    Say("MIDI port is now '" + name + "'.");
                    return Ok();
                }
                case "rebind":
                {
                    var before = Keymap.Overrides();
                    string err = Keymap.Rebind(Arg(a, "ctx"), Arg(a, "action"), Arg(a, "to"));
                    if (err == null && !Keymap.Consistent()) { Keymap.Apply(before); err = "That would leave two controls on one button"; }
                    if (err != null) return Fail(err);
                    KeymapChanged();
                    return Ok();
                }
                case "keymap.reset":
                    Keymap.Reset();
                    KeymapChanged();
                    return Ok();
                case "learn":
                    if (Yes(Arg(a, "on")))
                    {
                        if (!Hub.Learning)       // from here the pads do nothing until it ends
                        {
                            Hub.ReleaseAll();
                            Hub.Learned = 0;      // not on a refresh: that could wipe a press the page has not read yet
                        }
                        Hub.Learning = true;
                        learnUntil = now + LearnTimeout;
                    }
                    else { Hub.Learning = false; Hub.Learned = 0; }
                    return Ok();
                case "panic":
                    Hub.Resync();
                    foreach (var v in virtuals) v.Release();
                    Say("Everything released.");
                    return Ok();
            }
            return Fail("Unknown command");
        }

        void KeymapChanged()
        {
            Hub.ReleaseAll();      // whatever was held belongs to the old layout
            keymapVersion++;
            keymapJson = BuildKeymap();
            if (keymapPath == null) return;
            try
            {
                var lines = Keymap.Overrides();
                if (lines.Count == 0) { if (File.Exists(keymapPath)) File.Delete(keymapPath); }
                else
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(keymapPath)));
                    lines.Insert(0, "# PadDeck button changes: Context|control=button. Delete this file to go back to the defaults.");
                    File.WriteAllLines(keymapPath, lines.ToArray());
                }
            }
            catch (IOException e) { Say("Could not save the keymap: " + e.Message); }
            catch (UnauthorizedAccessException e) { Say("Could not save the keymap: " + e.Message); }
        }

        // ------------------------------------------------------------ published text
        string BuildKeymap()
        {
            var b = new StringBuilder("{\"v\":" + keymapVersion + ",\"custom\":" + (Keymap.IsDefault() ? 0 : 1) + ",\"binds\":[");
            bool first = true;
            foreach (var k in Keymap.All)
            {
                if (!first) b.Append(',');
                first = false;
                b.Append("{\"ctx\":" + PadJson.Quote(k.Ctx.ToString()) + ",\"a\":" + PadJson.Quote(k.Action) + ",\"help\":" + PadJson.Quote(k.Help)
                    + ",\"name\":" + PadJson.Quote(Keymap.Name(k.Input)) + ",\"tok\":" + PadJson.Quote(Keymap.Token(k.Input))
                    + ",\"defName\":" + PadJson.Quote(Keymap.Name(k.Default)) + ",\"defTok\":" + PadJson.Quote(Keymap.Token(k.Default))
                    + ",\"re\":" + (Keymap.Rebindable(k) ? 1 : 0) + "}");
            }
            return b.Append("]}").ToString();
        }

        // For tests: the latest published text, or one built right now.
        public string StateJson() { return BuildState(0); }
        public string KeymapJson() { return keymapJson; }

        string BuildState(long now)
        {
            var hub = Hub;
            var b = new StringBuilder(2048);
            b.Append("{\"t\":" + Ms + ",\"dry\":" + (Dry ? 1 : 0) + ",\"port\":" + PadJson.Quote(Port) + ",\"midiOpen\":" + (midi.IsOpen ? 1 : 0)
                + ",\"problem\":" + PadJson.Quote(MidiProblem) + ",\"share\":" + (hub.ShareAvailable ? 1 : 0) + ",\"two\":" + (hub.TwoPads ? 1 : 0)
                + ",\"focus\":" + hub.Focused + ",\"preview\":" + (hub.Previewing ? 1 : 0) + ",\"platform\":" + PadJson.Quote(Platform)
                + ",\"kver\":" + keymapVersion + ",\"learning\":" + (hub.Learning ? 1 : 0)
                + ",\"learned\":" + PadJson.Quote(hub.Learned == 0 ? "" : Keymap.Token(hub.Learned) ?? Keymap.Name(hub.Learned))
                + ",\"browser\":" + (hub.Browsing ? 1 : 0) + ",\"decks\":[");
            for (int d = 0; d < 4; d++)
            {
                int owner = -1;
                foreach (var m in hub.Pads) if (m.Side != Side.None && m.Deck == d) owner = UidOf(m);
                if (d > 0) b.Append(',');
                b.Append("{\"pad\":" + owner + ",\"loop\":" + (hub.Looped(d) ? 1 : 0) + ",\"sync\":" + (hub.Synced(d) ? 1 : 0) + "}");
            }
            b.Append("],\"pads\":[");
            bool first = true;
            var warnings = new List<string>();
            foreach (var m in hub.Pads)
            {
                if (!first) b.Append(',');
                first = false;
                long at;
                bool buzzed = buzzedAt.TryGetValue(m, out at) && Ms - at < 700;
                bool virt = virtuals.Exists(delegate(VirtualPad v) { return v.Pad == m; });
                var p = m.Last;
                b.Append("{\"id\":" + UidOf(m) + ",\"name\":" + PadJson.Quote(m.Name ?? "Pad") + ",\"virtual\":" + (virt ? 1 : 0)
                    + ",\"side\":" + PadJson.Quote(m.Side.ToString()) + ",\"deck\":" + m.Deck + ",\"browsing\":" + (hub.Browsing ? 1 : 0)
                    + ",\"tree\":" + (hub.TreeFocus ? 1 : 0) + ",\"b\":" + p.Buttons + ",\"lt\":" + p.LT + ",\"rt\":" + p.RT
                    + ",\"lx\":" + p.LX + ",\"ly\":" + p.LY + ",\"buzz\":" + (buzzed ? 1 : 0) + "}");
                if (m.Side == Side.None) warnings.Add((m.Name ?? "A pad") + " has no side yet: press its Xbox button, or use Claim side.");
            }
            b.Append("],\"warn\":[");
            if (!Dry && !midi.IsOpen) warnings.Insert(0, MidiProblem ?? ("The MIDI port '" + Port + "' is not open yet."));
            if (hub.Pads.Count == 0) warnings.Add("No pad connected. Connect an Xbox pad, or add a virtual pad.");
            for (int i = 0; i < warnings.Count; i++) { if (i > 0) b.Append(','); b.Append(PadJson.Quote(warnings[i])); }
            return b.Append("]}").ToString();
        }

        // ------------------------------------------------------------ web server threads
        bool HostOk(HttpRequest r)
        {
            string host = r.Header("host");
            if (host == null) return false;
            host = host.ToLowerInvariant();
            string p = ":" + HttpPort;
            return host == "localhost" + p || host == "127.0.0.1" + p || host == "[::1]" + p;
        }

        // Answers a request. Called on the server's own threads.
        public HttpReply Handle(HttpRequest r)
        {
            // Only this page may talk to PadDeck. Without these checks any website open in the browser
            // could post commands to localhost (or, through DNS tricks, reach it under another name).
            if (!HostOk(r)) return HttpReply.Error(403, "Wrong host");
            string origin = r.Header("origin");
            if (origin != null && origin.ToLowerInvariant() != "http://" + r.Header("host").ToLowerInvariant()) return HttpReply.Error(403, "Wrong origin");

            if (r.Method == "GET")
            {
                switch (r.Path)
                {
                    case "/":
                    case "/index.html":
                    {
                        string html = LoadPage();
                        return html == null ? HttpReply.Text(404, "text/plain; charset=utf-8", "ui/index.html was not found next to PadDeck.")
                                            : HttpReply.Text(200, "text/html; charset=utf-8", html);
                    }
                    case "/state":
                        Interlocked.Exchange(ref lastPoll, Ms);
                        return HttpReply.Json(snapshot ?? "{\"starting\":true}");
                    case "/keymap":
                        return HttpReply.Json(keymapJson ?? "{\"binds\":[]}");
                    case "/log":
                    {
                        int midiSince = 0, eventSince = 0;
                        int.TryParse(r.Param("m") ?? "0", out midiSince);
                        int.TryParse(r.Param("e") ?? "0", out eventSince);
                        return HttpReply.Json("{\"midi\":" + Sink.Log.Json(midiSince) + ",\"events\":" + Events.Json(eventSince) + "}");
                    }
                }
                return HttpReply.Error(404, "Not found");
            }

            if (r.Method == "POST" && r.Path == "/cmd")
            {
                if (r.Header("x-paddeck") != "1") return HttpReply.Error(403, "Missing header");
                var args = PadJson.ParseFlat(r.Body);
                if (args == null) return HttpReply.Error(400, "Bad JSON");
                return HttpReply.Json(Submit(args));
            }
            return HttpReply.Error(405, "Not allowed");
        }

        // Button and stick changes are not waited for: they come many times a second.
        string Submit(Dictionary<string, string> args)
        {
            string name = Arg(args, "c");
            bool quick = name == "btn" || name == "axis";
            var cmd = new UiCommand { Args = args, Done = quick ? null : new ManualResetEvent(false) };
            lock (queue)
            {
                if (queue.Count > 500) return Fail("PadDeck is busy");
                queue.Enqueue(cmd);
            }
            if (quick) return Ok();
            // Not disposed: if the host answers after the wait gave up, it still sets the event.
            if (!cmd.Done.WaitOne(2000)) return Fail("PadDeck did not answer in time");
            return cmd.Result;
        }

        static string LoadPage()
        {
            string dir = AppDomain.CurrentDomain.BaseDirectory;
            for (int up = 0; up < 5 && dir != null; up++)
            {
                string file = Path.Combine(Path.Combine(dir, "ui"), "index.html");
                if (File.Exists(file)) return File.ReadAllText(file, Encoding.UTF8);
                dir = Path.GetDirectoryName(dir.TrimEnd(Path.DirectorySeparatorChar));
            }
            return null;
        }
    }
}
