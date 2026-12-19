// The keymap: every control in one table. The bridge dispatches from it, and the
// cheat sheet and test checklist are generated from it. Edit, then run build.bat.
// Actions starting with @ are handled by the bridge; the others are names from the
// action table in PadDeck.cs and are held for as long as the button is held.
using System;
using System.Collections.Generic;
using System.Text;

namespace PadDeck
{
    static class Btn
    {
        public const int Up = 0x0001, Down = 0x0002, Left = 0x0004, Right = 0x0008,
                         Menu = 0x0010, View = 0x0020, L3 = 0x0040, R3 = 0x0080,
                         LB = 0x0100, RB = 0x0200, Guide = 0x0400,
                         Share = 0x0800,          // filled in from Raw Input, XInput has no Share
                         A = 0x1000, B = 0x2000, X = 0x4000, Y = 0x8000,
                         LT = 0x10000, RT = 0x20000, Stick = 0x40000, StickX = 0x80000;   // analog

        public static readonly int[] Digital = { A, B, X, Y, Up, Down, Left, Right, LB, RB, L3, R3 };
    }

    enum Ctx { Global, Deck, Shift, Browser, BrowserShift }

    class Bind
    {
        public Ctx Ctx; public int Input; public string Action, Help;
    }

    static class Keymap
    {
        public static readonly List<Bind> All = new List<Bind>();

        static void K(Ctx ctx, int input, string action, string help)
        {
            All.Add(new Bind { Ctx = ctx, Input = input, Action = action, Help = help });
        }

        static Keymap()
        {
            K(Ctx.Global, Btn.View,  "@top",     "One pad: deck A, with LB deck C. Two pads: top deck (left A, right B)");
            K(Ctx.Global, Btn.Menu,  "@bottom",  "One pad: deck B, with LB deck D. Two pads: bottom deck (left C, right D)");
            K(Ctx.Global, Btn.Share, "@browser", "Enter / leave browser mode (takes it from the other pad)");
            K(Ctx.Global, Btn.Guide, "@claim",   "Claim or swap this pad's side. Left = 1 long buzz, right = 2");

            K(Ctx.Deck, Btn.A,     "play",        "Play / pause");
            K(Ctx.Deck, Btn.B,     "cue",         "Cue (held)");
            K(Ctx.Deck, Btn.X,     "@sync",       "Snap the beats to the tempo master (also turns Sync on)");
            K(Ctx.Deck, Btn.Y,     "@loop",       "Loop on / off at the deck's loop size (press twice if Traktor already ended it)");
            K(Ctx.Deck, Btn.Up,    "loopBigger",  "Loop size x2");
            K(Ctx.Deck, Btn.Down,  "loopSmaller", "Loop size /2");
            K(Ctx.Deck, Btn.Left,  "@jumpBack",   "Beat jump back");
            K(Ctx.Deck, Btn.Right, "@jumpFwd",    "Beat jump forward");
            K(Ctx.Deck, Btn.LB,    "@shift",      "SHIFT (held)");
            K(Ctx.Deck, Btn.RB,    "flux",        "Flux (held)");
            K(Ctx.Deck, Btn.LT,    "@fx",         "FX unit on while pressed, pressure = dry/wet (left pad unit 1, right unit 2)");
            K(Ctx.Deck, Btn.RT,    "@fx",         "Same as LT");
            K(Ctx.Deck, Btn.L3,    "keylock",     "Keylock on / off");
            K(Ctx.Deck, Btn.R3,    "master",      "Set tempo master");
            K(Ctx.Deck, Btn.StickX, "@nudge",     "Flick: one beat back / forward (for when Sync lands on the wrong beat of the bar)");

            K(Ctx.Shift, Btn.A,     "hotcue1",      "Hot cue 1: jump there and keep playing");
            K(Ctx.Shift, Btn.B,     "@cuePlay",     "Jump to the cue and keep playing (never moves the cue)");
            K(Ctx.Shift, Btn.X,     "hotcue3",      "Hot cue 3: jump there and keep playing");
            K(Ctx.Shift, Btn.Y,     "hotcue4",      "Hot cue 4: jump there and keep playing");
            K(Ctx.Shift, Btn.Left,  "@sizeDown",    "Smaller beat jump size (min 1)");
            K(Ctx.Shift, Btn.Right, "@sizeUp",      "Bigger beat jump size (max 32)");
            K(Ctx.Shift, Btn.Up,    "loopMoveFwd",  "Move the loop forward by its length");
            K(Ctx.Shift, Btn.Down,  "loopMoveBack", "Move the loop back by its length");

            K(Ctx.Browser, Btn.A,     "@load",       "Load into this pad's deck, then back to deck mode");
            K(Ctx.Browser, Btn.B,     "folderUp",    "Folder up (collapses the folder)");
            K(Ctx.Browser, Btn.X,     "@preview",    "Preview play / stop");
            K(Ctx.Browser, Btn.Y,     "@pane",       "Switch up/down between track list and folder tree");
            K(Ctx.Browser, Btn.Up,    "@scrollUp",   "Scroll up (hold to repeat, speeds up)");
            K(Ctx.Browser, Btn.Down,  "@scrollDown", "Scroll down (hold to repeat, speeds up)");
            K(Ctx.Browser, Btn.Left,  "treeClose",   "Collapse folder");
            K(Ctx.Browser, Btn.Right, "treeOpen",    "Expand folder");
            K(Ctx.Browser, Btn.LT,    "@pageUp",     "Page up");
            K(Ctx.Browser, Btn.RT,    "@pageDown",   "Page down");
            K(Ctx.Browser, Btn.Stick, "@stick",      "Scroll; push further or hold longer to go faster");

            K(Ctx.BrowserShift, Btn.X, "@loadOther", "Load into the other side's deck (A<->B, C<->D), then back to deck mode");
        }

        public static Bind Find(Ctx ctx, int input)
        {
            foreach (var b in All) if (b.Ctx == ctx && b.Input == input) return b;
            return null;
        }

        // Which control does a given action (0 if none).
        public static int InputFor(Ctx ctx, string action)
        {
            foreach (var b in All) if (b.Ctx == ctx && b.Action == action) return b.Input;
            return 0;
        }

        public static string Name(int input)
        {
            switch (input)
            {
                case Btn.A: return "A";
                case Btn.B: return "B";
                case Btn.X: return "X";
                case Btn.Y: return "Y";
                case Btn.Up: return "D-pad up";
                case Btn.Down: return "D-pad down";
                case Btn.Left: return "D-pad left";
                case Btn.Right: return "D-pad right";
                case Btn.LB: return "LB";
                case Btn.RB: return "RB";
                case Btn.LT: return "LT";
                case Btn.RT: return "RT";
                case Btn.L3: return "Left stick click";
                case Btn.R3: return "Right stick click";
                case Btn.Stick: return "Left stick up/down";
                case Btn.StickX: return "Left stick left/right";
                case Btn.View: return "View";
                case Btn.Menu: return "Menu";
                case Btn.Share: return "Share";
                case Btn.Guide: return "Xbox";
                default: return "?";
            }
        }

        static string Control(Bind b) { return (b.Ctx == Ctx.Shift || b.Ctx == Ctx.BrowserShift ? "LB + " : "") + Name(b.Input); }

        static void Table(StringBuilder s, string title, params Ctx[] contexts)
        {
            s.Append("\n## " + title + "\n\n| Control | Does |\n|---|---|\n");
            foreach (var c in contexts)
                foreach (var b in All) if (b.Ctx == c) s.Append("| " + Control(b) + " | " + b.Help + " |\n");
        }

        public static string CheatSheet()
        {
            var s = new StringBuilder("# PadDeck cheat sheet\n\n(generated from Keymap.cs)\n\n"
                + "**One pad: View = deck A, Menu = deck B** (LB + View = C, LB + Menu = D). Buzzes: A 1, B 2, C 3, D 4.\n\n"
                + "Two pads: left pad = decks A / C, right pad = decks B / D, and View / Menu buzz 1 (top) or 2 (bottom).\n"
                + "In deck mode the only stick control is a flick of the left stick to either side.\n"
                + "Sync is on by default: loading from the pad, or your first button on a deck, switches it on.\n"
                + "Without a Share button set up, press View + Menu together for browser mode.\n");
            Table(s, "Anytime", Ctx.Global);
            Table(s, "Deck mode", Ctx.Deck);
            Table(s, "Shift (hold LB)", Ctx.Shift);
            Table(s, "Browser mode", Ctx.Browser, Ctx.BrowserShift);
            return s.ToString();
        }

        static void Rows(StringBuilder s, params Ctx[] contexts)
        {
            foreach (var c in contexts)
                foreach (var b in All)
                    if (b.Ctx == c && b.Action != "@shift") s.Append("- [ ] " + Control(b) + ": " + b.Help + "\n");
        }

        public static string Checklist()
        {
            var s = new StringBuilder("# PadDeck test checklist\n\n(generated from Keymap.cs)\n\n## Before\n"
                + "- [ ] Old \"PadDeck\" device deleted in Controller Manager, new PadDeck.tsi imported (In-Port PadDeck, Out-Port None)\n"
                + "- [ ] probe\\Run probe.bat done with both pads (Share and Xbox both detected)\n"
                + "- [ ] Effects chosen in FX units 1 and 2, effect buttons on\n"
                + "- [ ] A track with a beatgrid and 4 free hot cues on each of decks A, B, C, D\n"
                + "\n## One pad (restart PadDeck with only one connected)\n"
                + "- [ ] View: deck A, 1 buzz. Menu: deck B, 2 buzzes. Play, cue, sync, loop and load all follow\n"
                + "- [ ] LB + View: deck C, 3 buzzes. LB + Menu: deck D, 4 buzzes\n"
                + "- [ ] Hold B (cue) on A, press Menu while holding: A stops cueing, B does not start\n"
                + "\n## Pads\n"
                + "- [ ] Xbox on the left pad: 1 long buzz. Xbox on the right pad: 2 long buzzes\n"
                + "- [ ] Xbox again on one pad: the two swap sides; press it once more to swap back\n");
            string[] decks = { "A: left pad, press View", "C: left pad, press Menu", "B: right pad, press View", "D: right pad, press Menu" };
            foreach (var d in decks)
            {
                s.Append("\n## Deck " + d + "\n");
                s.Append("- [ ] " + (d.EndsWith("View") ? "1 short buzz" : "2 short buzzes") + ", and deck focus moves to this deck\n");
                Rows(s, Ctx.Deck, Ctx.Shift);
            }
            foreach (var side in new[] { "left", "right" })
            {
                s.Append("\n## Browser mode, " + side + " pad\n");
                s.Append("- [ ] Share: browser maximizes\n");
                Rows(s, Ctx.Browser, Ctx.BrowserShift);
                s.Append("- [ ] View, then Share again, then A: loads into the top deck. Repeat with Menu for the bottom deck\n");
                s.Append("- [ ] A / B / X do not play, cue or sync while browsing\n");
                s.Append("- [ ] Share: layout restored\n");
            }
            s.Append("\n## Safety\n"
                + "- [ ] Hold B (cue) on A, press Menu while holding: A stops cueing, C does not start\n"
                + "- [ ] Same on the right pad from B to D\n"
                + "- [ ] Hold RB (flux) and press Menu: flux ends on the first deck\n"
                + "- [ ] Hold LT and press Menu: effect leaves the first deck; press LT again for the new one\n"
                + "- [ ] Hold B and press Share: cue stops\n"
                + "- [ ] Hold B and switch the pad off (hold Xbox 6 s): cue stops\n"
                + "- [ ] Hold B and close the PadDeck window: cue stops\n"
                + "- [ ] With a deck playing, close and restart PadDeck: the deck keeps playing\n"
                + "- [ ] With a deck playing, try Browse A onto it: note what Traktor does (your settings block loading a playing deck)\n"
                + "- [ ] Share on left, then Share on right: only the right pad browses, left pad plays decks again\n"
                + "\n## Reconnect\n"
                + "- [ ] Switch both pads off, switch on right first then left: each gets its old side (buzz) and deck\n"
                + "- [ ] Leave a pad 15+ minutes to sleep, wake it: same side and deck, and no side swap from the wake press\n"
                + "- [ ] Restart PadDeck: sides are remembered\n");
            return s.ToString();
        }
    }
}
