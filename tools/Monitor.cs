// Read-only listener for "I press it and nothing happens": logs pad buttons (XInput) and what
// arrives on the PadDeck MIDI port, side by side. Share is not visible to XInput.
//   csc /out:%TEMP%\Monitor.exe tools\Monitor.cs
//   %TEMP%\Monitor.exe presses.log 120        (seconds, default 120)
using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;

static class Monitor
{
    delegate void Proc(IntPtr h, uint msg, IntPtr inst, IntPtr p1, IntPtr p2);
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct Caps { public ushort Mid, Pid; public uint Ver; [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string Name; public uint Support; }
    [StructLayout(LayoutKind.Sequential)]
    struct Pad { public uint Packet; public ushort Buttons; public byte LT, RT; public short LX, LY, RX, RY; }

    [DllImport("winmm.dll")] static extern uint midiInGetNumDevs();
    [DllImport("winmm.dll", CharSet = CharSet.Unicode)] static extern uint midiInGetDevCapsW(UIntPtr id, out Caps c, int size);
    [DllImport("winmm.dll")] static extern uint midiInOpen(out IntPtr h, uint id, Proc cb, IntPtr inst, uint flags);
    [DllImport("winmm.dll")] static extern uint midiInStart(IntPtr h);
    [DllImport("winmm.dll")] static extern uint midiInStop(IntPtr h);
    [DllImport("winmm.dll")] static extern uint midiInClose(IntPtr h);
    [DllImport("xinput1_4.dll", EntryPoint = "#100")] static extern uint GetState(uint i, out Pad p);

    static readonly object gate = new object();
    static StreamWriter log;

    static void Say(string s)
    {
        lock (gate) log.WriteLine(DateTime.Now.ToString("HH:mm:ss.fff") + "  " + s);
    }

    static int Main(string[] args)
    {
        if (args.Length < 1) { Console.WriteLine("Usage: Monitor LOGFILE [seconds]"); return 1; }
        int seconds = args.Length > 1 ? int.Parse(args[1]) : 120;
        using (log = new StreamWriter(args[0], false) { AutoFlush = true })
        {
            IntPtr h = IntPtr.Zero;
            Proc cb = delegate(IntPtr hm, uint msg, IntPtr inst, IntPtr p1, IntPtr p2)
            {
                if (msg != 0x3C3) return;
                int m = p1.ToInt32(), status = m & 0xFF, d1 = (m >> 8) & 0xFF, d2 = (m >> 16) & 0xFF;
                int type = status & 0xF0;
                Say("MIDI ch" + ((status & 15) + 1) + " " + (type == 0x90 ? "on " : type == 0x80 ? "off" : "cc ") + " " + d1 + " " + d2);
            };
            for (uint i = 0; i < midiInGetNumDevs(); i++)
            {
                Caps c; midiInGetDevCapsW((UIntPtr)i, out c, Marshal.SizeOf(typeof(Caps)));
                if (c.Name == "PadDeck" && midiInOpen(out h, i, cb, IntPtr.Zero, 0x30000) == 0) break;
            }
            if (h == IntPtr.Zero) { Say("could not open the PadDeck port"); return 1; }
            midiInStart(h);
            Say("listening");

            var was = new int[4];
            var clock = Stopwatch.StartNew();
            while (clock.ElapsedMilliseconds < seconds * 1000L)
            {
                for (uint i = 0; i < 4; i++)
                {
                    Pad p;
                    if (GetState(i, out p) != 0) continue;
                    int now = p.Buttons | (p.LT > 128 ? 0x10000 : 0) | (p.RT > 128 ? 0x20000 : 0);
                    if (now == was[i]) continue;
                    was[i] = now;
                    Say("PAD " + i + " buttons 0x" + now.ToString("X5"));
                }
                Thread.Sleep(5);
            }
            midiInStop(h); midiInClose(h);
            GC.KeepAlive(cb);
            Say("done");
        }
        return 0;
    }
}
