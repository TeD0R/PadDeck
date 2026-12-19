// Windows MIDI output. Windows has no virtual ports of its own, so the port comes from loopMIDI.
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace PadDeck
{
    class WinMidi : IMidiPort
    {
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct OutCaps
        {
            public ushort Mid, Pid; public uint Version;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string Name;
            public ushort Technology, Voices, Notes, ChannelMask; public uint Support;
        }
        [DllImport("winmm.dll")] static extern uint midiOutGetNumDevs();
        [DllImport("winmm.dll", CharSet = CharSet.Unicode)] static extern uint midiOutGetDevCapsW(UIntPtr id, out OutCaps caps, int size);
        [DllImport("winmm.dll")] static extern uint midiOutOpen(out IntPtr handle, uint id, IntPtr cb, IntPtr inst, uint flags);
        [DllImport("winmm.dll")] static extern uint midiOutShortMsg(IntPtr handle, uint msg);
        [DllImport("winmm.dll")] static extern uint midiOutClose(IntPtr handle);

        IntPtr handle = IntPtr.Zero;
        public bool IsOpen { get { return handle != IntPtr.Zero; } }

        static List<string> Ports()
        {
            var names = new List<string>();
            uint n = midiOutGetNumDevs();
            for (uint i = 0; i < n; i++)
            {
                OutCaps c;
                midiOutGetDevCapsW((UIntPtr)i, out c, Marshal.SizeOf(typeof(OutCaps)));
                names.Add(c.Name);
            }
            return names;
        }

        public string Waiting(string name)
        {
            return "Waiting for a MIDI port named '" + name + "' (open loopMIDI). Ports now: " + string.Join(", ", Ports().ToArray());
        }

        public bool Open(string name)
        {
            int i = Ports().FindIndex(delegate(string p) { return string.Equals(p, name, StringComparison.OrdinalIgnoreCase); });
            IntPtr h;
            if (i < 0 || midiOutOpen(out h, (uint)i, IntPtr.Zero, IntPtr.Zero, 0) != 0) return false;
            handle = h;
            return true;
        }

        public bool Send(int status, int data1, int data2)
        {
            if (handle == IntPtr.Zero) return false;
            if (midiOutShortMsg(handle, (uint)(status | (data1 << 8) | (data2 << 16))) == 0) return true;
            Close();
            return false;
        }

        public void Close()
        {
            if (handle != IntPtr.Zero) midiOutClose(handle);
            handle = IntPtr.Zero;
        }
    }
}
