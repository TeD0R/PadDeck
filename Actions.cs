// The Traktor command table: every action PadDeck can send, with its MIDI note or controller.
using System;
using System.Collections.Generic;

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
            D("syncOn",      "Sync on",             125, Mode.Direct, Kind.Bool, 1, 0, 1);
            D("loopOff",     "Loop off",            202, Mode.Direct, Kind.Bool, 0, 0, 1);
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
            // Loop Set makes a loop of the deck's current size; "Loop Active On" (202) alone only arms one.
            D("loopSet",      "Loop on, at the deck's loop size", 2192, Mode.Hold, Kind.Bool, 0, 0, 1);
            D("phaseSync",    "Line the beats up with the tempo master", 124, Mode.Trigger, Kind.Bool, 0, 0, 1);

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
}
