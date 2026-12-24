// The macOS and Linux main loop: pads through SDL3. It also runs on Windows, which is
// handy for trying this path without another machine.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using SDL;
using static SDL.SDL3;

namespace PadDeck
{
    static unsafe class Host
    {
        public const string OptionHelp = "  --list-pads  --send-test  --auto-claim";

        static bool listPads, sendTest, autoClaim;

        public static bool Option(string arg)
        {
            if (arg == "--list-pads") listPads = true;
            else if (arg == "--send-test") sendTest = true;
            else if (arg == "--auto-claim") autoClaim = true;
            else return false;
            return true;
        }

        class Slot
        {
            public SDL_Gamepad* Handle;
            public Mapper Pad;
            public int Tapped;      // presses seen since the last update, however short
            public readonly ShareLatch Share = new ShareLatch();
            public readonly Buzzer Buzz = new Buzzer();
        }

        static readonly Dictionary<SDL_GamepadButton, int> Buttons = new Dictionary<SDL_GamepadButton, int>
        {
            { SDL_GamepadButton.SDL_GAMEPAD_BUTTON_SOUTH, Btn.A },
            { SDL_GamepadButton.SDL_GAMEPAD_BUTTON_EAST, Btn.B },
            { SDL_GamepadButton.SDL_GAMEPAD_BUTTON_WEST, Btn.X },
            { SDL_GamepadButton.SDL_GAMEPAD_BUTTON_NORTH, Btn.Y },
            { SDL_GamepadButton.SDL_GAMEPAD_BUTTON_DPAD_UP, Btn.Up },
            { SDL_GamepadButton.SDL_GAMEPAD_BUTTON_DPAD_DOWN, Btn.Down },
            { SDL_GamepadButton.SDL_GAMEPAD_BUTTON_DPAD_LEFT, Btn.Left },
            { SDL_GamepadButton.SDL_GAMEPAD_BUTTON_DPAD_RIGHT, Btn.Right },
            { SDL_GamepadButton.SDL_GAMEPAD_BUTTON_LEFT_SHOULDER, Btn.LB },
            { SDL_GamepadButton.SDL_GAMEPAD_BUTTON_RIGHT_SHOULDER, Btn.RB },
            { SDL_GamepadButton.SDL_GAMEPAD_BUTTON_LEFT_STICK, Btn.L3 },
            { SDL_GamepadButton.SDL_GAMEPAD_BUTTON_RIGHT_STICK, Btn.R3 },
            { SDL_GamepadButton.SDL_GAMEPAD_BUTTON_BACK, Btn.View },
            { SDL_GamepadButton.SDL_GAMEPAD_BUTTON_START, Btn.Menu },
            { SDL_GamepadButton.SDL_GAMEPAD_BUTTON_GUIDE, Btn.Guide },
        };
        const SDL_GamepadButton ShareButton = SDL_GamepadButton.SDL_GAMEPAD_BUTTON_MISC1;

        static readonly Dictionary<SDL_JoystickID, Slot> slots = new Dictionary<SDL_JoystickID, Slot>();
        static readonly Stopwatch clock = Stopwatch.StartNew();

        static IMidiPort CreateMidi()
        {
            if (OperatingSystem.IsMacOS()) return new CoreMidi();
            if (OperatingSystem.IsLinux()) return new AlsaMidi();
            return new WinMidi();
        }

        public static void Run(string port, bool dry, int seconds)
        {
            // Covers Ctrl+C and closing the terminal, so nothing stays held in the DJ software.
            Action<PosixSignalContext> stop = c => { c.Cancel = true; Program.Running = false; };
            using var onInt = PosixSignalRegistration.Create(PosixSignal.SIGINT, stop);
            using var onTerm = PosixSignalRegistration.Create(PosixSignal.SIGTERM, stop);
            using var onHup = PosixSignalRegistration.Create(PosixSignal.SIGHUP, stop);

            var midi = CreateMidi();
            if (sendTest) { SendTest(midi, port, seconds == 0 ? 10 : seconds); return; }

            // The DJ software has the focus, not us.
            SDL_SetHint(SDL_HINT_JOYSTICK_ALLOW_BACKGROUND_EVENTS, "1");
            SDL_SetHint(SDL_HINT_NO_SIGNAL_HANDLERS, "1");
            if (!SDL_Init(SDL_InitFlags.SDL_INIT_GAMEPAD)) throw new Exception("SDL did not start: " + SDL_GetError());
            try
            {
                if (listPads) ListPads();
                else Loop(midi, port, dry, seconds);
            }
            finally
            {
                midi.Close();
                SDL_Quit();
            }
        }

        static void Loop(IMidiPort midi, string port, bool dry, int seconds)
        {
            string config = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData, Environment.SpecialFolderOption.DoNotVerify);
            var ui = new WebUi(midi, port, dry, Path.Combine(config, "PadDeck", "keymap.txt"))
            { Platform = OperatingSystem.IsMacOS() ? "macOS" : OperatingSystem.IsLinux() ? "Linux" : "Windows (SDL)" };
            var hub = new Hub(ui.Sink);
            SidesFile.Attach(hub, Path.Combine(config, "PadDeck", "sides.txt"));
            hub.Log = s => Console.WriteLine(s);
            hub.Buzz = (m, pulses, isLong) =>
            {
                foreach (var s in slots.Values)
                    if (s.Pad == m) s.Buzz.Start(pulses, isLong, clock.ElapsedMilliseconds);
            };

            ui.Attach(hub);
            if (!Program.UiOff)
            {
                string url = ui.StartServer(Program.UiPort);
                if (url != null)
                {
                    Console.WriteLine("Web UI: " + url);
                    if (Program.UiOpen) WebUi.OpenBrowser(url);
                }
            }

            Console.WriteLine("PadDeck  -  Xbox button = claim side, View/Menu = top/bottom deck, Ctrl+C = quit");
            Console.WriteLine("Share = browser mode. Until Share has been seen once, View + Menu together does it too.");

            long retryMidi = 0;
            bool warned = false;
            string openedPort = ui.Port;
            try
            {
                while (Program.Running && (seconds == 0 || clock.ElapsedMilliseconds < seconds * 1000L))
                {
                    long now = clock.ElapsedMilliseconds;

                    if (openedPort != ui.Port) { openedPort = ui.Port; retryMidi = 0; warned = false; }      // changed in the web UI
                    if (!ui.Dry && !midi.IsOpen && now >= retryMidi)
                    {
                        retryMidi = now + 2000;
                        if (midi.Open(ui.Port)) { Console.WriteLine("MIDI port '" + ui.Port + "' is ready."); warned = false; ui.MidiProblem = null; hub.Resync(); }
                        else if (!warned) { warned = true; ui.MidiProblem = midi.Waiting(ui.Port); Console.WriteLine(ui.MidiProblem); }
                    }

                    SDL_Event e;
                    while (SDL_PollEvent(&e))
                    {
                        switch ((SDL_EventType)e.type)
                        {
                            case SDL_EventType.SDL_EVENT_GAMEPAD_ADDED: Add(hub, e.gdevice.which); break;
                            case SDL_EventType.SDL_EVENT_GAMEPAD_REMOVED: Remove(hub, e.gdevice.which); break;
                            case SDL_EventType.SDL_EVENT_GAMEPAD_BUTTON_DOWN: Button(hub, e.gbutton.which, (SDL_GamepadButton)e.gbutton.button, true); break;
                            case SDL_EventType.SDL_EVENT_GAMEPAD_BUTTON_UP: Button(hub, e.gbutton.which, (SDL_GamepadButton)e.gbutton.button, false); break;
                        }
                    }

                    foreach (var s in slots.Values)
                    {
                        s.Pad.Update(Read(s), now);
                        bool on;
                        int ms;
                        if (s.Buzz.Tick(now, out on, out ms))
                        {
                            ushort strength = on ? (ushort)22000 : (ushort)0;
                            SDL_RumbleGamepad(s.Handle, strength, strength, on ? (uint)ms + 100 : 0);
                        }
                    }
                    ui.Tick(now);
                    Thread.Sleep(4);
                }
            }
            finally
            {
                ui.Stop();
                hub.SetBrowsing(false, null);
                hub.ReleaseAll();
                foreach (var s in slots.Values) { SDL_RumbleGamepad(s.Handle, 0, 0, 0); SDL_CloseGamepad(s.Handle); }
                slots.Clear();
            }
        }

        static void Add(Hub hub, SDL_JoystickID which)
        {
            if (slots.ContainsKey(which)) return;
            SDL_Gamepad* handle = SDL_OpenGamepad(which);
            if (handle == null) { Console.WriteLine("Could not open a pad: " + SDL_GetError()); return; }

            // The serial number is the Bluetooth address on most systems. The path is the fallback.
            string id = SDL_GetGamepadSerial(handle);
            if (string.IsNullOrEmpty(id)) id = SDL_GetGamepadPath(handle) ?? SDL_GetGamepadName(handle) ?? "pad";
            for (int n = 2; hub.Pads.Exists(m => m.Id == id); n++) id = id.Split('#')[0] + "#" + n;

            var slot = new Slot { Handle = handle, Pad = hub.Connect() };
            slots[which] = slot;
            slot.Pad.Name = SDL_GetGamepadName(handle) ?? "Pad";
            Console.WriteLine("Pad connected: " + SDL_GetGamepadName(handle));
            var known = hub.Identify(slot.Pad, id);      // may hand back the mapper this pad had before
            slot.Pad = known;
            if (known.Side == Side.None && autoClaim) hub.Claim(known);
            if (known.Side != Side.None) slot.Buzz.Start(known.Side == Side.Left ? 1 : 2, true, clock.ElapsedMilliseconds);
            else Console.WriteLine("New pad: press its Xbox button to give it a side.");
        }

        static void Remove(Hub hub, SDL_JoystickID which)
        {
            Slot s;
            if (!slots.TryGetValue(which, out s)) return;
            hub.Disconnect(s.Pad);
            SDL_CloseGamepad(s.Handle);
            slots.Remove(which);
            Console.WriteLine("Pad disconnected.");
        }

        // Presses are taken from events too: Share arrives as a pulse of a few milliseconds.
        static void Button(Hub hub, SDL_JoystickID which, SDL_GamepadButton button, bool down)
        {
            Slot s;
            if (!slots.TryGetValue(which, out s)) return;
            int bit;
            if (button == ShareButton) { hub.ShareAvailable = true; s.Share.SetShare(down); }
            else if (down && Buttons.TryGetValue(button, out bit)) s.Tapped |= bit;
        }

        static PadInput Read(Slot s)
        {
            int buttons = s.Tapped;
            s.Tapped = 0;
            foreach (var pair in Buttons)
                if (SDL_GetGamepadButton(s.Handle, pair.Key)) buttons |= pair.Value;
            if (s.Share.TakeShare()) buttons |= Btn.Share;
            return new PadInput
            {
                Buttons = buttons,
                LT = Trigger(s.Handle, SDL_GamepadAxis.SDL_GAMEPAD_AXIS_LEFT_TRIGGER),
                RT = Trigger(s.Handle, SDL_GamepadAxis.SDL_GAMEPAD_AXIS_RIGHT_TRIGGER),
                LX = SDL_GetGamepadAxis(s.Handle, SDL_GamepadAxis.SDL_GAMEPAD_AXIS_LEFTX),
                // SDL counts down as positive; the mapper, like XInput, counts up.
                LY = (short)Math.Min(short.MaxValue, -SDL_GetGamepadAxis(s.Handle, SDL_GamepadAxis.SDL_GAMEPAD_AXIS_LEFTY)),
            };
        }

        // SDL triggers go 0..32767, XInput 0..255.
        static byte Trigger(SDL_Gamepad* handle, SDL_GamepadAxis axis)
        {
            return (byte)(Math.Max(0, (int)SDL_GetGamepadAxis(handle, axis)) >> 7);
        }

        static void ListPads()
        {
            int version = SDL_GetVersion();
            Console.WriteLine("SDL " + version / 1000000 + "." + version / 1000 % 1000 + "." + version % 1000);
            int found = 0;
            long end = clock.ElapsedMilliseconds + 1500;
            while (Program.Running && clock.ElapsedMilliseconds < end)
            {
                SDL_Event e;
                while (SDL_PollEvent(&e))
                {
                    if ((SDL_EventType)e.type != SDL_EventType.SDL_EVENT_GAMEPAD_ADDED) continue;
                    SDL_Gamepad* h = SDL_OpenGamepad(e.gdevice.which);
                    if (h == null) continue;
                    found++;
                    Console.WriteLine("  " + SDL_GetGamepadName(h)
                        + "  serial: " + (SDL_GetGamepadSerial(h) ?? "-")
                        + "  Share button: " + (SDL_GamepadHasButton(h, ShareButton) ? "yes" : "no")
                        + "  Xbox button: " + (SDL_GamepadHasButton(h, SDL_GamepadButton.SDL_GAMEPAD_BUTTON_GUIDE) ? "yes" : "no"));
                    SDL_CloseGamepad(h);
                }
                Thread.Sleep(10);
            }
            Console.WriteLine(found + " pad(s) found.");
        }

        // Proves the MIDI port works without a pad or a mapping: channel 1 is mapped to nothing.
        static void SendTest(IMidiPort midi, string port, int seconds)
        {
            if (!midi.Open(port)) throw new Exception(midi.Waiting(port));
            Console.WriteLine("Port '" + port + "' is open. Sending a test note on channel 1 twice a second for " + seconds + " s.");
            long end = clock.ElapsedMilliseconds + seconds * 1000L;
            int failed = 0;
            while (Program.Running && clock.ElapsedMilliseconds < end)
            {
                bool sent = midi.Send(0x90, 0, 1);
                sent &= midi.Send(0x80, 0, 0);
                if (!sent && failed++ == 0) Console.WriteLine("Sending a MIDI message failed.");
                Thread.Sleep(500);
            }
            midi.Close();
            if (failed > 0) throw new Exception(failed + " test notes could not be sent.");
        }
    }
}
