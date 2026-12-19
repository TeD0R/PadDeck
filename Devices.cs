// Raw Input: tells the pads apart (XInput slots have no identity) and reads the
// Share button (XInput has none). Listens in the background; never touches keyboards or mice.
using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Windows.Forms;

namespace PadDeck
{
    class RawDevice
    {
        public IntPtr Handle, Preparsed;
        public string Id;
        public int Buttons;      // mapped to Btn bits, for matching against XInput

        // Share can arrive as a pulse of a few milliseconds, down and up again before the
        // main loop looks. So a press is remembered until it has been taken.
        bool shareDown, shareTapped;
        public void SetShare(bool down)
        {
            if (down && !shareDown) shareTapped = true;
            shareDown = down;
        }
        public bool TakeShare()
        {
            bool pressed = shareDown || shareTapped;
            shareTapped = false;
            return pressed;
        }
    }

    class RawPads : NativeWindow
    {
        [StructLayout(LayoutKind.Sequential)] struct DevList { public IntPtr Device; public uint Type; }
        [StructLayout(LayoutKind.Sequential)] struct Reg { public ushort Page, Usage; public uint Flags; public IntPtr Window; }
        [StructLayout(LayoutKind.Sequential)] struct UsagePage { public ushort Usage, Page; }

        [DllImport("user32.dll")] static extern uint GetRawInputDeviceList([In, Out] DevList[] list, ref uint count, uint size);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern uint GetRawInputDeviceInfoW(IntPtr device, uint command, IntPtr data, ref uint size);
        [DllImport("user32.dll")] static extern bool RegisterRawInputDevices(Reg[] devices, uint count, uint size);
        [DllImport("user32.dll")] static extern uint GetRawInputData(IntPtr input, uint command, IntPtr data, ref uint size, uint headerSize);
        [DllImport("hid.dll")] static extern int HidP_GetUsagesEx(int reportType, ushort collection, [Out] UsagePage[] list, ref uint length, IntPtr preparsed, byte[] report, uint reportLength);

        // HID button 1..10 of an XInput pad, in order.
        static readonly int[] Order = { Btn.A, Btn.B, Btn.X, Btn.Y, Btn.LB, Btn.RB, Btn.View, Btn.Menu, Btn.L3, Btn.R3 };
        public const int MatchMask = Btn.A | Btn.B | Btn.X | Btn.Y | Btn.LB | Btn.RB | Btn.View | Btn.Menu | Btn.L3 | Btn.R3;

        public readonly List<RawDevice> Devices = new List<RawDevice>();
        readonly int sharePage, shareUsage;
        public bool HasShare { get { return shareUsage != 0; } }

        public RawPads(string shareFile)
        {
            // share-button.txt is written by the probe, e.g. "09:0C" (usage page : usage, hex).
            try
            {
                var m = Regex.Match(File.ReadAllText(shareFile), @"^\s*([0-9A-Fa-f]{2}):([0-9A-Fa-f]{2})");
                if (m.Success) { sharePage = Convert.ToInt32(m.Groups[1].Value, 16); shareUsage = Convert.ToInt32(m.Groups[2].Value, 16); }
            }
            catch (IOException) { }

            CreateHandle(new CreateParams());
            var wanted = new List<int[]> { new[] { 1, 4 }, new[] { 1, 5 } };
            if (sharePage == 0x0C) wanted.Add(new[] { 0x0C, 1 });
            foreach (var w in wanted)
            {
                var r = new[] { new Reg { Page = (ushort)w[0], Usage = (ushort)w[1], Flags = 0x100 /* background */, Window = Handle } };
                RegisterRawInputDevices(r, 1, (uint)Marshal.SizeOf(typeof(Reg)));
            }
        }

        public static void Pump() { Application.DoEvents(); }

        static IntPtr Info(IntPtr device, uint command)
        {
            uint size = 0;
            GetRawInputDeviceInfoW(device, command, IntPtr.Zero, ref size);
            if (size == 0) return IntPtr.Zero;
            IntPtr p = Marshal.AllocHGlobal((int)(command == 0x20000007 ? size * 2 : size));
            GetRawInputDeviceInfoW(device, command, p, ref size);
            return p;
        }

        // Stable per pad over Bluetooth (its address). Over USB it can depend on the port.
        public static string IdFromPath(string path)
        {
            string p = path.ToLowerInvariant();
            var m = Regex.Match(p, @"&([0-9a-f]{12})&ig_");
            if (m.Success) return m.Groups[1].Value;
            var parts = p.Split('#');
            return parts.Length > 2 ? "usb:" + parts[1] + ":" + parts[2] : p;
        }

        public void Refresh()
        {
            uint count = 0, size = (uint)Marshal.SizeOf(typeof(DevList));
            GetRawInputDeviceList(null, ref count, size);
            var list = new DevList[count];
            if (GetRawInputDeviceList(list, ref count, size) == uint.MaxValue) return;
            var present = new List<IntPtr>();
            foreach (var d in list)
            {
                if (d.Type != 2) continue;          // HID only
                present.Add(d.Device);
                if (Devices.Exists(delegate(RawDevice x) { return x.Handle == d.Device; })) continue;
                IntPtr name = Info(d.Device, 0x20000007);
                if (name == IntPtr.Zero) continue;
                string path = Marshal.PtrToStringUni(name);
                Marshal.FreeHGlobal(name);
                string low = path.ToLowerInvariant();
                bool microsoft = low.Contains("vid_045e") || low.Contains("vid&02045e") || low.Contains("vid&0002045e");
                if (!microsoft || !low.Contains("ig_")) continue;
                Devices.Add(new RawDevice { Handle = d.Device, Id = IdFromPath(path), Preparsed = Info(d.Device, 0x20000005) });
            }
            Devices.RemoveAll(delegate(RawDevice x) { return !present.Contains(x.Handle); });
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == 0x00FF) Read(m.LParam);     // WM_INPUT
            base.WndProc(ref m);
        }

        void Read(IntPtr handle)
        {
            uint header = (uint)(8 + 2 * IntPtr.Size), size = 0;
            GetRawInputData(handle, 0x10000003, IntPtr.Zero, ref size, header);
            if (size == 0) return;
            IntPtr p = Marshal.AllocHGlobal((int)size);
            try
            {
                if (GetRawInputData(handle, 0x10000003, p, ref size, header) != size || Marshal.ReadInt32(p) != 2) return;
                IntPtr from = Marshal.ReadIntPtr(p, 8);
                var dev = Devices.Find(delegate(RawDevice x) { return x.Handle == from; });
                if (dev == null || dev.Preparsed == IntPtr.Zero) return;
                int each = Marshal.ReadInt32(p, (int)header), count = Marshal.ReadInt32(p, (int)header + 4);
                for (int i = 0; i < count; i++)
                {
                    var report = new byte[each];
                    Marshal.Copy(new IntPtr(p.ToInt64() + header + 8 + i * each), report, 0, each);
                    var usages = new UsagePage[64];
                    uint n = 64;
                    if (HidP_GetUsagesEx(0, 0, usages, ref n, dev.Preparsed, report, (uint)each) != 0x00110000) continue;
                    int buttons = 0;
                    bool share = false;
                    for (int u = 0; u < n; u++)
                    {
                        if (usages[u].Page == 9 && usages[u].Usage >= 1 && usages[u].Usage <= Order.Length) buttons |= Order[usages[u].Usage - 1];
                        if (usages[u].Page == sharePage && usages[u].Usage == shareUsage) share = true;
                    }
                    dev.Buttons = buttons;
                    dev.SetShare(share);
                }
            }
            finally { Marshal.FreeHGlobal(p); }
        }

        // Which unclaimed device is the pad in XInput slot `slot`?  slotButtons holds -1 for slots that
        // need no match. Returns an index into deviceButtons, or -1 if it can't be told yet.
        public static int Match(int slot, int[] slotButtons, IList<int> deviceButtons, bool allowByElimination)
        {
            int unknown = 0;
            foreach (int b in slotButtons) if (b >= 0) unknown++;
            if (allowByElimination && unknown == 1 && deviceButtons.Count == 1) return 0;
            int mine = slotButtons[slot] & MatchMask;
            if (mine == 0) return -1;
            for (int s = 0; s < slotButtons.Length; s++)
                if (s != slot && slotButtons[s] >= 0 && (slotButtons[s] & MatchMask) == mine) return -1;
            int found = -1;
            for (int d = 0; d < deviceButtons.Count; d++)
            {
                if (deviceButtons[d] != mine) continue;
                if (found >= 0) return -1;
                found = d;
            }
            return found;
        }
    }
}
