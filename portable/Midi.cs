// Virtual MIDI ports for macOS (CoreMIDI) and Linux (ALSA sequencer). No extra tool is needed:
// PadDeck creates the port itself, and the DJ software sees it as a MIDI input.
using System;
using System.Runtime.InteropServices;

namespace PadDeck
{
    class CoreMidi : IMidiPort
    {
        const string Midi = "/System/Library/Frameworks/CoreMIDI.framework/CoreMIDI";
        const string Foundation = "/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation";
        const uint Utf8 = 0x08000100;

        [DllImport(Foundation)] static extern IntPtr CFStringCreateWithCString(IntPtr allocator, string text, uint encoding);
        [DllImport(Foundation)] static extern void CFRelease(IntPtr value);
        [DllImport(Midi)] static extern int MIDIClientCreate(IntPtr name, IntPtr notify, IntPtr refCon, out uint client);
        [DllImport(Midi)] static extern int MIDISourceCreate(uint client, IntPtr name, out uint source);
        [DllImport(Midi)] static extern int MIDIReceived(uint source, byte[] packetList);
        [DllImport(Midi)] static extern int MIDIClientDispose(uint client);

        uint client, source;

        public bool IsOpen { get { return source != 0; } }
        public string Waiting(string name) { return "Could not create the CoreMIDI port '" + name + "'. Trying again."; }

        public bool Open(string name)
        {
            IntPtr text = CFStringCreateWithCString(IntPtr.Zero, name, Utf8);
            try
            {
                if (MIDIClientCreate(text, IntPtr.Zero, IntPtr.Zero, out client) != 0) return false;
                if (MIDISourceCreate(client, text, out source) == 0) return true;
                Close();
                return false;
            }
            finally { CFRelease(text); }
        }

        public bool Send(int status, int data1, int data2)
        {
            if (source == 0) return false;
            // A MIDIPacketList with one packet, packed to 4 bytes: packet count (4 bytes),
            // time stamp (8, 0 = now), length (2), data.
            var list = new byte[20];
            list[0] = 1;
            list[12] = 3;
            list[14] = (byte)status; list[15] = (byte)data1; list[16] = (byte)data2;
            return MIDIReceived(source, list) == 0;
        }

        public void Close()
        {
            if (client != 0) MIDIClientDispose(client);
            client = source = 0;
        }
    }

    class AlsaMidi : IMidiPort
    {
        const string Alsa = "libasound.so.2";

        [DllImport(Alsa)] static extern int snd_seq_open(out IntPtr seq, string name, int streams, int mode);
        [DllImport(Alsa)] static extern int snd_seq_set_client_name(IntPtr seq, string name);
        [DllImport(Alsa)] static extern int snd_seq_create_simple_port(IntPtr seq, string name, uint caps, uint type);
        [DllImport(Alsa)] static extern int snd_seq_event_output_direct(IntPtr seq, byte[] ev);
        [DllImport(Alsa)] static extern int snd_seq_close(IntPtr seq);
        [DllImport(Alsa)] static extern int snd_midi_event_new(nint size, out IntPtr coder);
        [DllImport(Alsa)] static extern nint snd_midi_event_encode(IntPtr coder, byte[] bytes, nint count, byte[] ev);
        [DllImport(Alsa)] static extern void snd_midi_event_free(IntPtr coder);

        IntPtr seq, coder;
        int port;

        public bool IsOpen { get { return seq != IntPtr.Zero; } }
        public string Waiting(string name) { return "Could not open the ALSA sequencer (is /dev/snd/seq there? try: sudo modprobe snd-seq). Trying again."; }

        public bool Open(string name)
        {
            IntPtr handle;
            if (snd_seq_open(out handle, "default", 1 /* output */, 0) < 0) return false;
            seq = handle;
            snd_seq_set_client_name(seq, name);
            // Others may read this port and subscribe to it.
            port = snd_seq_create_simple_port(seq, name, (1u << 0) | (1u << 5), (1u << 1) | (1u << 20));
            if (port >= 0 && snd_midi_event_new(16, out coder) >= 0) return true;
            Close();
            return false;
        }

        public bool Send(int status, int data1, int data2)
        {
            if (seq == IntPtr.Zero) return false;
            var ev = new byte[64];     // snd_seq_event_t is 28 bytes
            if (snd_midi_event_encode(coder, new[] { (byte)status, (byte)data1, (byte)data2 }, 3, ev) != 3) return false;
            ev[3] = 253;               // no queue: send at once
            ev[13] = (byte)port;       // from our port
            ev[14] = 254;              // to whoever subscribed
            ev[15] = 253;
            return snd_seq_event_output_direct(seq, ev) >= 0;
        }

        public void Close()
        {
            if (coder != IntPtr.Zero) snd_midi_event_free(coder);
            if (seq != IntPtr.Zero) snd_seq_close(seq);
            coder = seq = IntPtr.Zero;
        }
    }
}
