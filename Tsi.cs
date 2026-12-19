// Writes the Traktor mapping (.tsi) from the action table, so the two always match.
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace PadDeck
{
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
}
