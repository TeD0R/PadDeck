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
        static int deckNote, globalNote;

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
            for (int i = 0; i < 4; i++)
                D("hotcue" + (i + 1), "Hotcue " + (i + 1), 2328, Mode.Hold, Kind.Int, i, 0, 7);
            D("load",        "Load to this deck",  3076, Mode.Trigger, Kind.Bool, 0, 0, 1);
            // Fixed jumps. Only the one-beat jump is on a pad now (the stick flick); the D-pad jumps by the loop size
            // (MoveSize 13). The rest stay so that every later note keeps its number and the .tsi needs no re-import.
            // MoveSize: 1 beat = 7 ... 32 beats = 12. Hold, not Direct: a repeated Direct value is no change,
            // so Traktor ignored every click after the first.
            for (int i = 0; i < JumpSizes.Length; i++)
            {
                D("jumpBack" + JumpSizes[i], "Beatjump -" + JumpSizes[i], 2380, Mode.Hold, Kind.Int, -(7 + i), -13, 13);
                D("jumpFwd" + JumpSizes[i],  "Beatjump +" + JumpSizes[i], 2380, Mode.Hold, Kind.Int, 7 + i, -13, 13);
            }
            D("loopMoveBack", "Move loop back by its length",    2380, Mode.Hold, Kind.Int, -13, -13, 13);
            D("loopMoveFwd",  "Move loop forward by its length", 2380, Mode.Hold, Kind.Int, 13, -13, 13);
            // New deck actions go at the end, so the notes above keep their numbers.
            D("start",        "Play (never pauses)",  100, Mode.Direct, Kind.Bool, 1, 0, 1);
            D("cup",          "CUP: jump to cue and play, leaves the cue where it is", 204, Mode.Hold, Kind.Bool, 0, 0, 1);
            // Loop Set makes a loop of the deck's current size; "Loop Active On" (202) alone only arms one.
            D("loopSet",      "Loop on, at the deck's loop size", 2192, Mode.Hold, Kind.Bool, 0, 0, 1);
            D("phaseSync",    "Line the beats up with the tempo master", 124, Mode.Trigger, Kind.Bool, 0, 0, 1);
            // Moving the loop itself (Beatjump 2380 moves the playhead): set Traktor's Move panel to "Loop" and "Loop size",
            // then step it. Same commands and modes as Traktor's own DDJ-FLX4 mapping.
            D("moveModeLoop", "Move mode: loop",             2391, Mode.Direct, Kind.Int, 1, 0, 3);
            D("moveSizeLoop", "Move size: the loop's length", 2372, Mode.Direct, Kind.Int, 12, 0, 12);
            D("shiftLoopBack", "Move the loop back",         2351, Mode.Dec, Kind.Int, 0, -1, 1);
            D("shiftLoopFwd",  "Move the loop forward",      2351, Mode.Inc, Kind.Int, 0, -1, 1);
            // Deck Size Selector: Micro 0, Small 1, Essential 2, Full 3, Advanced 4, Parallel Slim 5, Parallel Full 6.
            // Traktor cannot hide decks A and B, so Micro (a thin strip) is as small as the other pair gets.
            D("sizeMicro",    "Deck size: Micro",            2300, Mode.Direct, Kind.Int, 0, 0, 6);
            D("sizeBig",      "Deck size: Parallel Full",    2300, Mode.Direct, Kind.Int, 6, 0, 6);
            // On a stopped deck Loop Set only places the loop and leaves it off (seen in Traktor 4.5.1), so this follows it.
            D("loopOn",       "Loop active, after Loop Set", 202, Mode.Direct, Kind.Bool, 1, 0, 1);
            // The size in use, for all four decks. The two above are kept so the other notes keep their numbers.
            D("sizeMedium",   "Deck size: Parallel Slim",    2300, Mode.Direct, Kind.Int, 5, 0, 6);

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
            // Master clock tempo bend, for as long as the button is held. IDs from cmdr's KnownCommands
            // (2476 = Tempo Bend Up, 2477 = Tempo Bend Down). They do nothing audible while a deck is tempo master.
            // No longer on a pad (LT / RT set the tempo itself, below); kept so that later notes keep their numbers.
            G("masterDown",  "Master tempo bend down (hold)", 2477, Mode.Hold, Kind.Bool, 0, 0, 1);
            G("masterUp",    "Master tempo bend up (hold)",   2476, Mode.Hold, Kind.Bool, 0, 0, 1);
            // New global actions go at the end, so the notes above keep their numbers.
            G("autoMasterOff", "Master clock: AUTO master off", 60, Mode.Direct, Kind.Bool, 0, 0, 1);
            G("clockMaster",   "Master clock is tempo master",  69, Mode.Direct, Kind.Int, -1, -1, 3);   // -1 = clock, 0-3 = decks
            // Set Master Tempo, 40-300 BPM. The step is Traktor's default resolution (1/16): with
            // 0.1/260 one step was seen to be about 0.001 BPM, so this should be roughly 0.06 to 0.16.
            G("tempoDown",   "Master tempo down one step",    64, Mode.Dec, Kind.Float, 0, 40, 300);
            G("tempoUp",     "Master tempo up one step",      64, Mode.Inc, Kind.Float, 0, 40, 300);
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
