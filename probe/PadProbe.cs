// PadProbe: diagnostic only. Prints what Windows reports for Xbox pads, from two
// sources: XInput (incl. the hidden variant that reports the Xbox/Guide button)
// and Raw Input HID. It sends no MIDI and does not touch Traktor.
// Only Microsoft (VID 045E) HID controller devices are recorded, never keyboards or mice.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Forms;

static class PadProbe
{
    [StructLayout(LayoutKind.Sequential)] struct Pad { public uint Packet; public ushort Buttons; public byte LT, RT; public short LX, LY, RX, RY; }
    [StructLayout(LayoutKind.Sequential)] struct DevList { public IntPtr Device; public uint Type; }
    [StructLayout(LayoutKind.Sequential)] struct Reg { public ushort Page, Usage; public uint Flags; public IntPtr Window; }
    [StructLayout(LayoutKind.Sequential)] struct UsagePage { public ushort Usage, Page; }

    [DllImport("xinput1_4.dll", EntryPoint = "#100")] static extern uint XInputGetStateEx(uint index, out Pad pad);
    [DllImport("user32.dll")] static extern uint GetRawInputDeviceList([In, Out] DevList[] list, ref uint count, uint size);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern uint GetRawInputDeviceInfoW(IntPtr device, uint command, IntPtr data, ref uint size);
    [DllImport("user32.dll")] static extern bool RegisterRawInputDevices(Reg[] devices, uint count, uint size);
    [DllImport("user32.dll")] static extern uint GetRawInputData(IntPtr input, uint command, IntPtr data, ref uint size, uint headerSize);
    [DllImport("hid.dll")] static extern int HidP_GetUsagesEx(int reportType, ushort collection, [Out] UsagePage[] list, ref uint length, IntPtr preparsed, byte[] report, uint reportLength);

    class Device
    {
        public int Number; public string Path; public ushort Page, Usage;
        public IntPtr Preparsed; public string Buttons = ""; public string Last = "";
    }

    class Window : NativeWindow
    {
        protected override void WndProc(ref Message m)
        {
            if (m.Msg == 0x00FF) OnInput(m.LParam);     // WM_INPUT
            base.WndProc(ref m);
        }
    }

    static readonly Dictionary<IntPtr, Device> devices = new Dictionary<IntPtr, Device>();
    static readonly Stopwatch clock = Stopwatch.StartNew();
    static StreamWriter log, raw;
    static readonly List<string> events = new List<string>();   // events since the current step began
    static readonly Pad[] last = new Pad[4];
    static readonly bool[] connected = new bool[4];
    static int rawLines, rawReports;

    static void Say(string s) { Console.WriteLine(s); log.WriteLine(clock.ElapsedMilliseconds + "  " + s); log.Flush(); }

    static IntPtr Info(IntPtr device, uint command)
    {
        uint size = 0;
        GetRawInputDeviceInfoW(device, command, IntPtr.Zero, ref size);
        if (size == 0) return IntPtr.Zero;
        uint bytes = command == 0x20000007 ? size * 2 : size;    // the name size is in characters
        IntPtr p = Marshal.AllocHGlobal((int)bytes);
        GetRawInputDeviceInfoW(device, command, p, ref size);
        return p;
    }

    static void Enumerate()
    {
        uint count = 0, size = (uint)Marshal.SizeOf(typeof(DevList));
        GetRawInputDeviceList(null, ref count, size);
        var list = new DevList[count];
        GetRawInputDeviceList(list, ref count, size);
        foreach (var d in list)
        {
            if (d.Type != 2 || devices.ContainsKey(d.Device)) continue;          // HID only
            IntPtr name = Info(d.Device, 0x20000007);
            if (name == IntPtr.Zero) continue;
            string path = Marshal.PtrToStringUni(name);
            Marshal.FreeHGlobal(name);
            string low = path.ToLowerInvariant();
            if (!low.Contains("vid_045e") && !low.Contains("vid&02045e") && !low.Contains("vid&0002045e")) continue;
            uint infoSize = 32;
            IntPtr info = Marshal.AllocHGlobal(32);
            Marshal.WriteInt32(info, 32);
            GetRawInputDeviceInfoW(d.Device, 0x2000000b, info, ref infoSize);
            var dev = new Device { Number = devices.Count + 1, Path = path,
                                   Page = (ushort)Marshal.ReadInt16(info, 20), Usage = (ushort)Marshal.ReadInt16(info, 22),
                                   Preparsed = Info(d.Device, 0x20000005) };
            Marshal.FreeHGlobal(info);
            devices[d.Device] = dev;
            Say(string.Format("RAW device #{0}: usage {1:X2}/{2:X2}  {3}", dev.Number, dev.Page, dev.Usage, path));
        }
    }

    [DllImport("hid.dll")] static extern int HidP_GetCaps(IntPtr preparsed, byte[] caps);
    [DllImport("hid.dll")] static extern int HidP_GetButtonCaps(int reportType, byte[] caps, ref ushort length, IntPtr preparsed);

    // Which buttons the pad declares in its HID description (no presses needed).
    static void DumpCaps()
    {
        foreach (var d in devices.Values)
        {
            var caps = new byte[64];
            if (d.Preparsed == IntPtr.Zero || HidP_GetCaps(d.Preparsed, caps) != 0x00110000) { Say("#" + d.Number + ": no capabilities"); continue; }
            ushort n = BitConverter.ToUInt16(caps, 46);      // NumberInputButtonCaps
            Say("#" + d.Number + ": input report " + BitConverter.ToUInt16(caps, 4) + " bytes, " + n + " button group(s)");
            if (n == 0) continue;
            var buffer = new byte[72 * n];
            if (HidP_GetButtonCaps(0, buffer, ref n, d.Preparsed) != 0x00110000) continue;
            for (int i = 0; i < n; i++)
            {
                int o = 72 * i;
                bool range = buffer[o + 12] != 0;
                int min = BitConverter.ToUInt16(buffer, o + 56), max = range ? BitConverter.ToUInt16(buffer, o + 58) : min;
                Say(string.Format("   buttons: page {0:X2}, usage {1:X2} to {2:X2}, report id {3}", BitConverter.ToUInt16(buffer, o), min, max, buffer[o + 2]));
            }
        }
    }

    static void Register(IntPtr window)
    {
        var wanted = new List<int> { 0x00010004, 0x00010005, 0x000C0001 };
        foreach (var d in devices.Values)
            if (!wanted.Contains((d.Page << 16) | d.Usage)) wanted.Add((d.Page << 16) | d.Usage);
        foreach (int w in wanted)     // one at a time, so an unsupported usage cannot block the others
        {
            var r = new[] { new Reg { Page = (ushort)(w >> 16), Usage = (ushort)w, Flags = 0x100 /* background */, Window = window } };
            if (!RegisterRawInputDevices(r, 1, (uint)Marshal.SizeOf(typeof(Reg))))
                Say(string.Format("could not listen on usage {0:X2}/{1:X2}", w >> 16, w & 0xFFFF));
        }
    }

    static void OnInput(IntPtr handle)
    {
        uint header = (uint)(8 + 2 * IntPtr.Size), size = 0;
        GetRawInputData(handle, 0x10000003, IntPtr.Zero, ref size, header);
        if (size == 0) return;
        IntPtr p = Marshal.AllocHGlobal((int)size);
        try
        {
            if (GetRawInputData(handle, 0x10000003, p, ref size, header) != size) return;
            if (Marshal.ReadInt32(p) != 2) return;
            Device dev;
            if (!devices.TryGetValue(Marshal.ReadIntPtr(p, 8), out dev)) return;
            int each = Marshal.ReadInt32(p, (int)header), count = Marshal.ReadInt32(p, (int)header + 4);
            for (int i = 0; i < count; i++)
            {
                var report = new byte[each];
                Marshal.Copy(new IntPtr(p.ToInt64() + header + 8 + i * each), report, 0, each);
                rawReports++;
                string hex = BitConverter.ToString(report);
                if (hex != dev.Last && rawLines++ < 100000) raw.WriteLine(clock.ElapsedMilliseconds + " #" + dev.Number + " " + hex);
                dev.Last = hex;

                var usages = new UsagePage[64];
                uint n = 64;
                if (dev.Preparsed == IntPtr.Zero || HidP_GetUsagesEx(0, 0, usages, ref n, dev.Preparsed, report, (uint)each) != 0x00110000) continue;
                var names = new StringBuilder();
                for (int u = 0; u < n; u++) names.AppendFormat("{0:X2}:{1:X2} ", usages[u].Page, usages[u].Usage);
                string now = names.ToString().Trim();
                if (now == dev.Buttons) continue;
                dev.Buttons = now;
                string line = "RAW #" + dev.Number + " buttons [" + now + "]";
                Say("  " + line + "   " + hex);
                if (now != "") events.Add(line);
            }
        }
        finally { Marshal.FreeHGlobal(p); }
    }

    static void PollXInput()
    {
        for (uint i = 0; i < 4; i++)
        {
            Pad s;
            bool ok = XInputGetStateEx(i, out s) == 0;
            if (ok != connected[i]) { connected[i] = ok; Say("XInput slot " + i + (ok ? " connected" : " disconnected")); }
            if (!ok) continue;
            if (s.Buttons != last[i].Buttons)
            {
                string line = string.Format("XInput slot {0} buttons 0x{1:X4}{2}", i, s.Buttons, (s.Buttons & 0x0400) != 0 ? " (includes Xbox/Guide)" : "");
                Say("  " + line);
                if (s.Buttons != 0) events.Add(line);
            }
            last[i] = s;
        }
    }

    static void Pump(int ms)
    {
        long end = clock.ElapsedMilliseconds + ms;
        do { Application.DoEvents(); PollXInput(); Thread.Sleep(4); } while (clock.ElapsedMilliseconds < end);
    }

    static void Step(string pad, string button)
    {
        Pump(700);
        events.Clear();
        Console.ForegroundColor = ConsoleColor.Yellow;
        Say(">>> " + pad + " pad: press and release " + button + " (10 s; if nothing shows up, just wait)");
        Console.ResetColor();
        long end = clock.ElapsedMilliseconds + 10000;
        while (events.Count == 0 && clock.ElapsedMilliseconds < end) Pump(20);
        Pump(800);
        summary.Add(pad + " " + button + ": " + (events.Count == 0 ? "NOTHING DETECTED" : string.Join(" | ", events.ToArray())));
        foreach (var e in events)
        {
            var m = System.Text.RegularExpressions.Regex.Match(e, @"^RAW #\d+ buttons \[(.+)\]$");
            if (!m.Success) continue;
            foreach (var usage in m.Groups[1].Value.Split(' '))
                if (button.StartsWith("SHARE")) shareUsages.Add(usage);
                else if (!button.StartsWith("XBOX")) otherUsages.Add(usage);
        }
    }

    static readonly List<string> shareUsages = new List<string>(), otherUsages = new List<string>();

    // Tell PadDeck which raw button is Share.
    static void SaveShare(string dir)
    {
        foreach (var usage in shareUsages)
        {
            if (otherUsages.Contains(usage)) continue;
            File.WriteAllText(Path.Combine(dir, "..", "share-button.txt"), usage);
            Say("Share is readable (raw button " + usage + "). Saved for PadDeck.");
            return;
        }
        Say("Share did NOT show up as a separate raw button. PadDeck keeps using View + Menu.");
    }

    static readonly List<string> summary = new List<string>();

    static void Main(string[] args)
    {
        string dir = AppDomain.CurrentDomain.BaseDirectory;
        bool list = args.Length > 0 && args[0] == "--list";
        using (log = new StreamWriter(Path.Combine(dir, list ? "probe-list.txt" : "probe-log.txt")))
        using (raw = new StreamWriter(Path.Combine(dir, list ? "probe-list-raw.txt" : "probe-raw.txt")))
        {
            var window = new Window();
            window.CreateHandle(new CreateParams());
            Enumerate();
            Register(window.Handle);
            Pump(list ? 2000 : 1500);
            int pads = 0;
            foreach (bool c in connected) if (c) pads++;
            Say(pads + " XInput pad(s), " + devices.Count + " Microsoft HID device(s), " + rawReports + " raw report(s) so far");
            if (list) { DumpCaps(); return; }

            foreach (string pad in new[] { "LEFT", "RIGHT" })
            {
                if (pad == "RIGHT" && pads < 2) { summary.Add("RIGHT pad: not connected, not tested"); break; }
                foreach (string button in new[] { "A", "VIEW (two squares)", "MENU (three lines)", "SHARE (middle, below the Xbox button)", "XBOX (the logo, short press)" })
                    Step(pad, button);
            }
            Say("");
            Say("===== SUMMARY =====");
            foreach (var s in summary) Say(s);
            SaveShare(dir);
        }
        Console.WriteLine("\nSaved to probe-log.txt. Press Enter to close.");
        Console.ReadLine();
    }
}
