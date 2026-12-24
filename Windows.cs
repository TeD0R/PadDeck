// The Windows build's main loop: XInput for the pads, Raw Input (Devices.cs) for identity and Share.
using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;

namespace PadDeck
{
    static class Native
    {
        [StructLayout(LayoutKind.Sequential)]
        public struct Pad { public uint Packet; public ushort Buttons; public byte LT, RT; public short LX, LY, RX, RY; }
        [StructLayout(LayoutKind.Sequential)]
        public struct Vibration { public ushort Left, Right; }
        public delegate bool ConsoleHandler(uint type);

        // Ordinal 100 = XInputGetStateEx: the same as XInputGetState, plus the Xbox button (0x0400).
        [DllImport("xinput1_4.dll", EntryPoint = "#100")] public static extern uint XInputGetStateEx(uint index, out Pad pad);
        [DllImport("xinput1_4.dll")] public static extern uint XInputSetState(uint index, ref Vibration v);
        [DllImport("kernel32.dll")] public static extern bool SetConsoleCtrlHandler(ConsoleHandler handler, bool add);
        [DllImport("winmm.dll")] public static extern uint timeBeginPeriod(uint ms);
    }

    static class Host
    {
        public const string OptionHelp = "";
        public static bool Option(string arg) { return false; }

        static readonly ManualResetEvent finished = new ManualResetEvent(false);
        static Native.ConsoleHandler onClose;     // kept alive for Windows

        class Slot
        {
            public Mapper Pad;
            public Buzzer Buzz = new Buzzer();
        }

        public static void Run(string port, bool dry, int seconds)
        {
            string dir = AppDomain.CurrentDomain.BaseDirectory;
            Native.timeBeginPeriod(2);

            // Also covers closing the window, so nothing stays held in Traktor.
            onClose = delegate(uint type) { Program.Running = false; finished.WaitOne(3000); return true; };
            Native.SetConsoleCtrlHandler(onClose, true);

            var midi = new WinMidi();
            var ui = new WebUi(midi, port, dry, Path.Combine(dir, "keymap.txt")) { Platform = "Windows" };
            var hub = new Hub(ui.Sink);
            var raw = new RawPads(Path.Combine(dir, "share-button.txt"));
            hub.ShareAvailable = raw.HasShare;
            var slots = new Slot[4];
            for (int i = 0; i < 4; i++) slots[i] = new Slot();
            var clock = System.Diagnostics.Stopwatch.StartNew();
            long retryMidi = 0, rescan = 0, lastChange = 0;
            bool warnedPort = false;
            string openedPort = ui.Port;

            SidesFile.Attach(hub, Path.Combine(dir, "sides.txt"));
            hub.Log = delegate(string s) { Console.WriteLine(s); };
            hub.Buzz = delegate(Mapper m, int pulses, bool isLong)
            {
                foreach (var s in slots)
                    if (s.Pad == m) s.Buzz.Start(pulses, isLong, clock.ElapsedMilliseconds);
            };

            ui.Attach(hub);
            StartUi(ui);

            Console.WriteLine("PadDeck  -  Xbox button = claim side, View/Menu = top/bottom deck, Ctrl+C = quit");
            Console.WriteLine(raw.HasShare ? "Share = browser mode."
                : "Share is not set up yet (run probe\\Run probe.bat). Until then: View + Menu together = browser mode.");

            try
            {
                while (Program.Running && (seconds == 0 || clock.ElapsedMilliseconds < seconds * 1000L))
                {
                    long now = clock.ElapsedMilliseconds;

                    if (openedPort != ui.Port) { openedPort = ui.Port; retryMidi = 0; warnedPort = false; }      // changed in the web UI
                    if (!ui.Dry && !midi.IsOpen && now >= retryMidi)
                    {
                        retryMidi = now + 2000;
                        if (midi.Open(ui.Port)) { Console.WriteLine("MIDI port '" + ui.Port + "' connected."); warnedPort = false; ui.MidiProblem = null; hub.Resync(); }
                        else if (!warnedPort) { warnedPort = true; ui.MidiProblem = midi.Waiting(ui.Port); Console.WriteLine(ui.MidiProblem); }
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
                        if (connected && s.Pad == null) { s.Pad = hub.Connect(); s.Pad.Name = "Xbox pad (slot " + (i + 1) + ")"; s.Buzz = new Buzzer(); lastChange = now; Console.WriteLine("Pad connected (slot " + i + ")."); }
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
                    ui.Tick(now);
                    Thread.Sleep(4);
                }
            }
            finally
            {
                hub.SetBrowsing(false, null);
                hub.ReleaseAll();
                for (uint i = 0; i < 4; i++) { var v = new Native.Vibration(); if (slots[i].Pad != null) Native.XInputSetState(i, ref v); }
                midi.Close();
                ui.Stop();
                finished.Set();
            }
        }

        static void StartUi(WebUi ui)
        {
            if (Program.UiOff) return;
            string url = ui.StartServer(Program.UiPort);
            if (url == null) return;
            Console.WriteLine("Web UI: " + url);
            if (Program.UiOpen) WebUi.OpenBrowser(url);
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
                int found = PadId.Match(i, buttons, deviceButtons, settled);
                if (found < 0) continue;
                // The mapper may be swapped for the remembered one, so record the slot first.
                var pad = slots[i].Pad;
                slots[i].Pad = null;
                var known = hub.Identify(pad, free[found].Id);
                slots[i].Pad = known;
                if (known.Side != Side.None) slots[i].Buzz.Start(known.Side == Side.Left ? 1 : 2, true, 0);
                else Console.WriteLine("New pad: press its Xbox button to give it a side.");
                return;      // one per pass: the free list has changed
            }
        }

        static void Rumble(uint index, Slot s, long now)
        {
            bool on;
            int ms;
            if (!s.Buzz.Tick(now, out on, out ms)) return;
            var v = new Native.Vibration();
            if (on) { v.Left = 22000; v.Right = 22000; }
            Native.XInputSetState(index, ref v);
        }
    }
}
