// PadDeck - two Xbox pads as controllers for 4 Traktor Pro decks.
// Sends MIDI to a virtual port. The Traktor mapping is generated from the action
// table below (PadDeck.exe --make-tsi), so the two always match.
// Keymap.cs: which button does what. Mapper.cs: pad logic. Devices.cs: pad identity.
//
// Build with build.bat (uses the C# compiler that ships with Windows; C# 5 only).

using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace PadDeck
{
    // ------------------------------------------------------------------ actions
    enum Kind { Bool, Int, Float }

    // Traktor interaction modes (values as stored in a .tsi)
    static class Mode
    {
        public const int Trigger = 0, Toggle = 1, Hold = 2, Direct = 3, Inc = 5, Dec = 6;
    }

    class Act
    {
        public string Key, Label;
        public int Cmd, Interaction, Value, Min, Max, Note, Target;
        public Kind Kind;
        public bool Global;   // true: channel 13. false: one mapping per deck, channels 9-12.
        public bool Cc;       // true: a continuous controller instead of a note
    }

    static class Actions
    {
        public const int FirstDeckChannel = 9;   // decks A-D = channels 9-12, leaving 1-8 and 16 to other controller mappings
        public const int GlobalChannel = 13;
        public static readonly int[] JumpSizes = { 1, 2, 4, 8, 16, 32 };
        public static readonly List<Act> All = new List<Act>();
        static readonly Dictionary<string, Act> byKey = new Dictionary<string, Act>();
        static int deckNote, globalNote, ccNumber = 1;

        static Act Add(bool global, string key, string label, int cmd, int mode, Kind kind, int value, int min, int max)
        {
            var a = new Act { Key = key, Label = label, Cmd = cmd, Interaction = mode, Kind = kind,
                              Value = value, Min = min, Max = max, Global = global,
                              Note = global ? globalNote++ : deckNote++ };
            All.Add(a);
            byKey.Add(key, a);
            return a;
        }
        static void D(string key, string label, int cmd, int mode, Kind kind, int value, int min, int max)
        { Add(false, key, label, cmd, mode, kind, value, min, max); }
        static Act G(string key, string label, int cmd, int mode, Kind kind, int value, int min, int max)
        { return Add(true, key, label, cmd, mode, kind, value, min, max); }
        static void Fader(string key, string label, int cmd, int target)
        {
            var a = new Act { Key = key, Label = label, Cmd = cmd, Interaction = Mode.Direct, Kind = Kind.Float,
                              Min = 0, Max = 1, Global = true, Cc = true, Target = target, Note = ccNumber++ };
            All.Add(a);
            byKey.Add(key, a);
        }

        static Actions()
        {
            // Command IDs and value encodings: cmdr's KnownCommands / enum files.
            D("play",        "Play/Pause",          100, Mode.Toggle, Kind.Bool, 0, 0, 1);
            D("cue",         "Cue",                 206, Mode.Hold,   Kind.Bool, 0, 0, 1);
            D("sync",        "Sync",                125, Mode.Toggle, Kind.Bool, 0, 0, 1);
            D("loop",        "Loop on/off",         202, Mode.Toggle, Kind.Bool, 0, 0, 1);
            D("loopBigger",  "Loop size bigger",   2196, Mode.Inc,    Kind.Int, 0, 0, 10);
            D("loopSmaller", "Loop size smaller",  2196, Mode.Dec,    Kind.Int, 0, 0, 10);
            D("keylock",     "Keylock",             400, Mode.Toggle, Kind.Bool, 0, 0, 1);
            D("master",      "Set tempo master",   2293, Mode.Trigger, Kind.Bool, 0, 0, 1);
            D("flux",        "Flux (hold)",        2350, Mode.Hold,   Kind.Bool, 0, 0, 1);
            D("fxAssign1",   "FX unit 1 to this deck", 321, Mode.Hold, Kind.Bool, 0, 0, 1);
            D("fxAssign2",   "FX unit 2 to this deck", 322, Mode.Hold, Kind.Bool, 0, 0, 1);
            for (int i = 0; i < 4; i++)
                D("hotcue" + (i + 1), "Hotcue " + (i + 1), 2328, Mode.Hold, Kind.Int, i, 0, 7);
            D("load",        "Load to this deck",  3076, Mode.Trigger, Kind.Bool, 0, 0, 1);
            for (int i = 0; i < JumpSizes.Length; i++)      // MoveSize: 1 beat = 7 ... 32 beats = 12
            {
                D("jumpBack" + JumpSizes[i], "Beatjump -" + JumpSizes[i], 2380, Mode.Direct, Kind.Int, -(7 + i), -13, 13);
                D("jumpFwd" + JumpSizes[i],  "Beatjump +" + JumpSizes[i], 2380, Mode.Direct, Kind.Int, 7 + i, -13, 13);
            }
            D("loopMoveBack", "Move loop back by its length",    2380, Mode.Direct, Kind.Int, -13, -13, 13);
            D("loopMoveFwd",  "Move loop forward by its length", 2380, Mode.Direct, Kind.Int, 13, -13, 13);
            // New deck actions go at the end, so the notes above keep their numbers.
            D("start",        "Play (never pauses)",  100, Mode.Direct, Kind.Bool, 1, 0, 1);
            D("cup",          "CUP: jump to cue and play, leaves the cue where it is", 204, Mode.Hold, Kind.Bool, 0, 0, 1);

            G("trackUp",     "Browser: previous track", 3200, Mode.Dec, Kind.Int, 0, -128, 128);
            G("trackDown",   "Browser: next track",     3200, Mode.Inc, Kind.Int, 0, -128, 128);
            G("pageUp",      "Browser: page up",        3201, Mode.Dec, Kind.Int, 0, -128, 128);
            G("pageDown",    "Browser: page down",      3201, Mode.Inc, Kind.Int, 0, -128, 128);
            G("treeUp",      "Browser: folder above",   3328, Mode.Dec, Kind.Int, 0, -64, 64);
            G("treeDown",    "Browser: folder below",   3328, Mode.Inc, Kind.Int, 0, -64, 64);
            G("treeClose",   "Browser: collapse folder", 3329, Mode.Direct, Kind.Int, -1, -1, 2);
            G("treeOpen",    "Browser: expand folder",   3329, Mode.Direct, Kind.Int, 1, -1, 2);
            G("folderUp",    "Browser: folder up (collapse)", 3329, Mode.Direct, Kind.Int, -1, -1, 2);   // own note: B and D-pad left can overlap
            G("previewLoad", "Preview: load selected",  3137, Mode.Trigger, Kind.Bool, 0, 0, 1);
            G("previewPlay", "Preview: play",            210, Mode.Direct, Kind.Bool, 1, 0, 1);
            G("previewUnload", "Preview: stop (unload)", 2179, Mode.Trigger, Kind.Bool, 0, 0, 1);
            G("maximize",    "Browser: maximize",       4209, Mode.Direct, Kind.Bool, 1, 0, 1);
            G("restore",     "Browser: restore layout", 4209, Mode.Direct, Kind.Bool, 0, 0, 1);
            for (int d = 0; d < 4; d++)
                G("focus" + "ABCD"[d], "Deck focus " + "ABCD"[d], 9, Mode.Direct, Kind.Int, d, 0, 3);
            for (int u = 0; u < 2; u++)
            {
                G("fxOn" + (u + 1), "FX unit " + (u + 1) + " on (hold)", 369, Mode.Hold, Kind.Bool, 0, 0, 1).Target = u;
                Fader("fxMix" + (u + 1), "FX unit " + (u + 1) + " dry/wet", 365, u);
            }
        }

        public static Act Get(string key) { return byKey[key]; }

        // Human-readable form of a MIDI message, for --dry-run and the self-test.
        public static string Describe(int status, int number)
        {
            int ch = (status & 15) + 1;
            bool cc = (status & 0xF0) == 0xB0, global = ch == GlobalChannel;
            foreach (var a in All)
                if (a.Note == number && a.Cc == cc && a.Global == global)
                    return (global ? "" : "ABCD"[ch - FirstDeckChannel] + ":") + a.Key;
            return "ch" + ch + "/" + number + "?";
        }
    }

    // ------------------------------------------------------------------ Traktor mapping file
    static class Tsi
    {
        class Buf
        {
            readonly MemoryStream s = new MemoryStream();
            public Buf I(int v) { s.WriteByte((byte)(v >> 24)); s.WriteByte((byte)(v >> 16)); s.WriteByte((byte)(v >> 8)); s.WriteByte((byte)v); return this; }
            public Buf F(float f) { return I(BitConverter.ToInt32(BitConverter.GetBytes(f), 0)); }
            public Buf S(string v) { I(v.Length); var b = Encoding.BigEndianUnicode.GetBytes(v); s.Write(b, 0, b.Length); return this; }
            public Buf Frame(string tag, Buf body)
            {
                var t = Encoding.ASCII.GetBytes(tag); s.Write(t, 0, 4);
                var b = body.Bytes(); I(b.Length); s.Write(b, 0, b.Length); return this;
            }
            public Buf Raw(byte[] data) { s.Write(data, 0, data.Length); return this; }
            public byte[] Bytes() { return s.ToArray(); }
        }

        static readonly string[] Names = { "C", "C#", "D", "D#", "E", "F", "F#", "G", "G#", "A", "A#", "B" };
        static string ControlName(int ch, Act a)
        {
            string prefix = "Ch" + ch.ToString("00");
            return a.Cc ? prefix + ".CC." + a.Note.ToString("000") : prefix + ".Note." + Names[a.Note % 12] + (a.Note / 12 - 1);
        }

        // One CMAD frame body: the settings of a single mapping.
        static Buf Settings(Act a, int target)
        {
            var c = new Buf();
            bool isFloat = a.Kind == Kind.Float;
            bool hasValue = !a.Cc && (a.Interaction == Mode.Direct || (a.Interaction == Mode.Hold && a.Kind == Kind.Int));
            int uiType = isFloat ? 2 : 1;
            c.I(4).I(a.Cc ? 1 : 0).I(a.Interaction).I(target);   // generic MIDI, button/fader, mode, deck or FX unit
            c.I(0).I(0).I(0).F(5f).F(0f);                  // autorepeat, invert, takeover, sensitivity, acceleration
            c.I(hasValue ? 1 : 0).I(uiType).I(hasValue ? a.Value : 0);
            c.S(a.Label);
            c.I(0).I(0).I(0).I(0).I(0).I(0);               // no modifier conditions
            c.I(uiType); if (isFloat) c.F(a.Min); else c.I(a.Min);
            c.I(uiType); if (isFloat) c.F(a.Max); else c.I(a.Max);
            c.I(0).I(127).I(0).I(isFloat ? 1 : 0);         // LED midi range, invert, blend
            c.I(uiType).I(isFloat ? 0x3D800000 : 1).I(0);  // resolution, factory map
            return c;
        }

        public static string Build(string port)
        {
            var controls = new List<string>();
            var mappings = new Buf();
            var bindings = new Buf();
            int id = 0;
            foreach (var a in Actions.All)
            {
                for (int deck = 0; deck < (a.Global ? 1 : 4); deck++)
                {
                    int ch = a.Global ? Actions.GlobalChannel : Actions.FirstDeckChannel + deck;
                    string name = ControlName(ch, a);
                    controls.Add(name);
                    mappings.Frame("CMAI", new Buf().I(id).I(0).I(a.Cmd).Frame("CMAD", Settings(a, a.Global ? a.Target : deck)));
                    bindings.Frame("DCBM", new Buf().I(id).S(name));
                    id++;
                }
            }

            var defsIn = new Buf().I(controls.Count);
            var list = new Buf();
            foreach (var n in controls) list.Frame("DCDT", new Buf().S(n).I(7).F(0f).F(127f).I(1).I(-1));

            var dev = new Buf()
                .Frame("DDIF", new Buf().I(0))
                .Frame("DDIV", new Buf().S("3.2.0").I(107))
                .Frame("DDIC", new Buf().S("PadDeck"))
                .Frame("DDPT", new Buf().S(port).S(""))
                .Frame("DDDC", new Buf()
                    .Frame("DDCI", Concat(defsIn, list))
                    .Frame("DDCO", new Buf().I(0)))
                .Frame("DDCB", new Buf()
                    .Frame("CMAS", Concat(new Buf().I(id), mappings))
                    .Frame("DCBM", Concat(new Buf().I(id), bindings)))
                .Frame("DVST", new Buf().I(1).I(0).I(0).I(0).I(0));

            var device = new Buf().S("Generic MIDI").Frame("DDAT", dev);
            var root = new Buf().Frame("DIOM", new Buf()
                .Frame("DIOI", new Buf().I(1))
                .Frame("DEVS", Concat(new Buf().I(1), new Buf().Frame("DEVI", device))));

            return "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"no\" ?>\n"
                 + "<NIXML><TraktorSettings><Entry Name=\"DeviceIO.Config.Controller\" Type=\"3\" Value=\""
                 + Convert.ToBase64String(root.Bytes())
                 + "\"></Entry></TraktorSettings></NIXML>\n";
        }

        static Buf Concat(Buf head, Buf tail)
        {
            return new Buf().Raw(head.Bytes()).Raw(tail.Bytes());
        }
    }

    // ------------------------------------------------------------------ Windows glue
    static class Native
    {
        [StructLayout(LayoutKind.Sequential)]
        public struct Pad { public uint Packet; public ushort Buttons; public byte LT, RT; public short LX, LY, RX, RY; }
        [StructLayout(LayoutKind.Sequential)]
        public struct Vibration { public ushort Left, Right; }
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        public struct OutCaps
        {
            public ushort Mid, Pid; public uint Version;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string Name;
            public ushort Technology, Voices, Notes, ChannelMask; public uint Support;
        }
        public delegate bool ConsoleHandler(uint type);

        // Ordinal 100 = XInputGetStateEx: the same as XInputGetState, plus the Xbox button (0x0400).
        [DllImport("xinput1_4.dll", EntryPoint = "#100")] public static extern uint XInputGetStateEx(uint index, out Pad pad);
        [DllImport("xinput1_4.dll")] public static extern uint XInputSetState(uint index, ref Vibration v);
        [DllImport("kernel32.dll")] public static extern bool SetConsoleCtrlHandler(ConsoleHandler handler, bool add);
        [DllImport("winmm.dll")] public static extern uint midiOutGetNumDevs();
        [DllImport("winmm.dll", CharSet = CharSet.Unicode)] public static extern uint midiOutGetDevCapsW(UIntPtr id, out OutCaps caps, int size);
        [DllImport("winmm.dll")] public static extern uint midiOutOpen(out IntPtr handle, uint id, IntPtr cb, IntPtr inst, uint flags);
        [DllImport("winmm.dll")] public static extern uint midiOutShortMsg(IntPtr handle, uint msg);
        [DllImport("winmm.dll")] public static extern uint midiOutClose(IntPtr handle);
        [DllImport("winmm.dll")] public static extern uint timeBeginPeriod(uint ms);
    }

    class WinMidi : ISink
    {
        IntPtr handle = IntPtr.Zero;
        public bool IsOpen { get { return handle != IntPtr.Zero; } }

        public static List<string> Ports()
        {
            var names = new List<string>();
            uint n = Native.midiOutGetNumDevs();
            for (uint i = 0; i < n; i++)
            {
                Native.OutCaps c;
                Native.midiOutGetDevCapsW((UIntPtr)i, out c, Marshal.SizeOf(typeof(Native.OutCaps)));
                names.Add(c.Name);
            }
            return names;
        }

        public bool Open(string name)
        {
            int i = Ports().FindIndex(delegate(string p) { return string.Equals(p, name, StringComparison.OrdinalIgnoreCase); });
            IntPtr h;
            if (i < 0 || Native.midiOutOpen(out h, (uint)i, IntPtr.Zero, IntPtr.Zero, 0) != 0) return false;
            handle = h;
            return true;
        }

        public bool Send(int status, int data1, int data2)
        {
            if (handle == IntPtr.Zero) return false;
            if (Native.midiOutShortMsg(handle, (uint)(status | (data1 << 8) | (data2 << 16))) == 0) return true;
            Close();
            return false;
        }

        public void Close()
        {
            if (handle != IntPtr.Zero) Native.midiOutClose(handle);
            handle = IntPtr.Zero;
        }
    }

    class PrintSink : ISink
    {
        public bool Send(int status, int data1, int data2)
        {
            string kind = (status & 0xF0) == 0x90 ? "on " : (status & 0xF0) == 0x80 ? "off" : "cc " + data2;
            Console.WriteLine("  midi " + kind + " " + Actions.Describe(status, data1));
            return true;
        }
    }

    // ------------------------------------------------------------------ program
    static class Program
    {
        static volatile bool running = true;
        static readonly ManualResetEvent finished = new ManualResetEvent(false);
        static Native.ConsoleHandler onClose;     // kept alive for Windows

        class Slot
        {
            public Mapper Pad;
            public int Pulses, Length;
            public long At;
            public bool Motor;
        }

        static int Main(string[] args)
        {
            string port = "PadDeck";
            int seconds = 0;
            bool dry = false;
            var utf8 = new UTF8Encoding(false);
            for (int i = 0; i < args.Length; i++)
            {
                bool more = i + 1 < args.Length;
                if (args[i] == "--dry-run") dry = true;
                else if (args[i] == "--port" && more) port = args[++i];
                else if (args[i] == "--seconds" && more) seconds = int.Parse(args[++i]);
                else if (args[i] == "--make-tsi" && more) { File.WriteAllText(args[++i], Tsi.Build(port), utf8); return 0; }
                else if (args[i] == "--cheatsheet" && more) { File.WriteAllText(args[++i], Keymap.CheatSheet(), utf8); return 0; }
                else if (args[i] == "--checklist" && more) { File.WriteAllText(args[++i], Keymap.Checklist(), utf8); return 0; }
                else if (args[i] == "--selftest") return SelfTest.Run();
                else
                {
                    Console.WriteLine("Options: --port NAME  --dry-run  --seconds N  --make-tsi FILE  --cheatsheet FILE  --checklist FILE  --selftest");
                    return 1;
                }
            }
            bool first;
            using (var mutex = new Mutex(true, "PadDeck-single-instance", out first))
            {
                if (!first) { Console.WriteLine("PadDeck is already running in another window."); return 1; }
                // Catching here guarantees Run's clean-up (release everything) happens after an error.
                try { Run(port, dry, seconds); }
                catch (Exception e) { Console.WriteLine("PadDeck stopped: " + e); return 1; }
            }
            return 0;
        }

        static void Run(string port, bool dry, int seconds)
        {
            string dir = AppDomain.CurrentDomain.BaseDirectory;
            string sidesFile = Path.Combine(dir, "sides.txt");
            Native.timeBeginPeriod(2);

            // Also covers closing the window, so nothing stays held in Traktor.
            onClose = delegate(uint type) { running = false; finished.WaitOne(3000); return true; };
            Native.SetConsoleCtrlHandler(onClose, true);

            var midi = new WinMidi();
            var hub = new Hub(dry ? (ISink)new PrintSink() : midi);
            var raw = new RawPads(Path.Combine(dir, "share-button.txt"));
            hub.ShareAvailable = raw.HasShare;
            var slots = new Slot[4];
            for (int i = 0; i < 4; i++) slots[i] = new Slot();
            var clock = System.Diagnostics.Stopwatch.StartNew();
            long retryMidi = 0, rescan = 0, lastChange = 0;
            bool warnedPort = false;

            if (File.Exists(sidesFile))
                foreach (var line in File.ReadAllLines(sidesFile))
                {
                    int eq = line.LastIndexOf('=');
                    Side side;
                    if (eq > 0 && Enum.TryParse(line.Substring(eq + 1), out side)) hub.Saved[line.Substring(0, eq)] = side;
                }
            hub.Save = delegate
            {
                var lines = new List<string>();
                foreach (var kv in hub.Saved) lines.Add(kv.Key + "=" + kv.Value);
                try { File.WriteAllLines(sidesFile, lines.ToArray()); }
                catch (IOException e) { Console.WriteLine("Could not save sides: " + e.Message); }
            };
            hub.Log = delegate(string s) { Console.WriteLine(s); };
            hub.Buzz = delegate(Mapper m, int pulses, bool isLong)
            {
                foreach (var s in slots)
                    if (s.Pad == m) { s.Pulses = pulses; s.Length = isLong ? 450 : 90; s.At = clock.ElapsedMilliseconds; s.Motor = false; }
            };

            Console.WriteLine("PadDeck  -  Xbox button = claim side, View/Menu = top/bottom deck, Ctrl+C = quit");
            Console.WriteLine(raw.HasShare ? "Share = browser mode."
                : "Share is not set up yet (run probe\\Run probe.bat). Until then: View + Menu together = browser mode.");

            try
            {
                while (running && (seconds == 0 || clock.ElapsedMilliseconds < seconds * 1000L))
                {
                    long now = clock.ElapsedMilliseconds;

                    if (!dry && !midi.IsOpen && now >= retryMidi)
                    {
                        retryMidi = now + 2000;
                        if (midi.Open(port)) { Console.WriteLine("MIDI port '" + port + "' connected."); warnedPort = false; hub.Resync(); }
                        else if (!warnedPort)
                        {
                            warnedPort = true;
                            Console.WriteLine("Waiting for a MIDI port named '" + port + "' (open loopMIDI). Ports now: " + string.Join(", ", WinMidi.Ports().ToArray()));
                        }
                    }

                    bool scan = now >= rescan;       // polling empty slots is slow, so only once a second
                    if (scan) { rescan = now + 1000; raw.Refresh(); }
                    RawPads.Pump();

                    var states = new Native.Pad[4];
                    for (uint i = 0; i < 4; i++)
                    {
                        var s = slots[i];
                        if (s.Pad == null && !scan) continue;
                        bool connected = Native.XInputGetStateEx(i, out states[i]) == 0;
                        if (connected && s.Pad == null) { s.Pad = hub.Connect(); s.Motor = false; s.Pulses = 0; lastChange = now; Console.WriteLine("Pad connected (slot " + i + ")."); }
                        else if (!connected && s.Pad != null) { hub.Disconnect(s.Pad); s.Pad = null; lastChange = now; Console.WriteLine("Pad disconnected (slot " + i + ")."); }
                    }

                    Identify(hub, slots, states, raw, now - lastChange > 600);

                    for (int i = 0; i < 4; i++)
                    {
                        var s = slots[i];
                        if (s.Pad == null) continue;
                        var input = new PadInput { Buttons = states[i].Buttons & ~Btn.Share, LT = states[i].LT, RT = states[i].RT, LX = states[i].LX, LY = states[i].LY };
                        var device = raw.Devices.Find(delegate(RawDevice d) { return d.Id == s.Pad.Id; });
                        if (device != null && device.TakeShare()) input.Buttons |= Btn.Share;
                        s.Pad.Update(input, now);
                        Rumble((uint)i, s, now);
                    }
                    Thread.Sleep(4);
                }
            }
            finally
            {
                hub.SetOwner(null);
                hub.ReleaseAll();
                for (uint i = 0; i < 4; i++) { var v = new Native.Vibration(); if (slots[i].Pad != null) Native.XInputSetState(i, ref v); }
                midi.Close();
                finished.Set();
            }
        }

        // Gives each connected slot the identity of its physical pad.
        static void Identify(Hub hub, Slot[] slots, Native.Pad[] states, RawPads raw, bool settled)
        {
            var free = raw.Devices.FindAll(delegate(RawDevice d) { return !hub.Pads.Exists(delegate(Mapper m) { return m.Id == d.Id; }); });
            if (free.Count == 0) return;
            var buttons = new int[4];
            for (int i = 0; i < 4; i++) buttons[i] = slots[i].Pad != null && slots[i].Pad.Id == null ? states[i].Buttons : -1;
            var deviceButtons = new List<int>();
            foreach (var d in free) deviceButtons.Add(d.Buttons);
            for (int i = 0; i < 4; i++)
            {
                if (buttons[i] < 0) continue;
                int found = RawPads.Match(i, buttons, deviceButtons, settled);
                if (found < 0) continue;
                // The mapper may be swapped for the remembered one, so record the slot first.
                var pad = slots[i].Pad;
                slots[i].Pad = null;
                var known = hub.Identify(pad, free[found].Id);
                slots[i].Pad = known;
                if (known.Side != Side.None) { slots[i].Pulses = known.Side == Side.Left ? 1 : 2; slots[i].Length = 450; slots[i].At = 0; slots[i].Motor = false; }
                else Console.WriteLine("New pad: press its Xbox button to give it a side.");
                return;      // one per pass: the free list has changed
            }
        }

        static void Rumble(uint index, Slot s, long now)
        {
            if (now < s.At || (s.Pulses == 0 && !s.Motor)) return;
            s.Motor = !s.Motor && s.Pulses > 0;
            var v = new Native.Vibration();
            if (s.Motor) { v.Left = 22000; v.Right = 22000; }
            Native.XInputSetState(index, ref v);
            s.At = now + (s.Motor ? s.Length : 130);
            if (!s.Motor && s.Pulses > 0) s.Pulses--;
        }
    }
}
