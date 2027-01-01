// PadDeck.exe --selftest : drives two fake pads through the mapper.
using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;

namespace PadDeck
{
    static class SelfTest
    {
        // Records messages and keeps track of which notes are currently on.
        class Capture : ISink
        {
            public readonly List<string> Log = new List<string>();
            public readonly HashSet<string> Open = new HashSet<string>();
            public readonly HashSet<string> Seen = new HashSet<string>();
            public int DoubleOn;
            public bool Maximized;

            public bool Send(int status, int number, int value)
            {
                string who = Actions.Describe(status, number);
                Seen.Add(who);
                if ((status & 0xF0) == 0xB0) { Log.Add(who + "=" + value); return true; }
                bool on = (status & 0xF0) == 0x90;
                if (on) { if (!Open.Add(who)) DoubleOn++; } else Open.Remove(who);
                if (on && who == "maximize") Maximized = true;
                if (on && who == "restore") Maximized = false;
                Log.Add((on ? "+" : "-") + who);
                return true;
            }
            public string Take() { var s = string.Join(" ", Log.ToArray()); Log.Clear(); return s; }
        }

        static int failed, passed;
        static Capture cap;
        static Hub hub;
        static Mapper left, right;
        static long now;
        static readonly HashSet<string> allSeen = new HashSet<string>();
        static readonly List<string> buzzes = new List<string>();

        static PadInput P(int buttons = 0, byte lt = 0, byte rt = 0, short lx = 0, short ly = 0)
        {
            // Btn.LT / Btn.RT in the buttons mean "pressed all the way in"
            if ((buttons & Btn.LT) != 0) lt = 255;
            if ((buttons & Btn.RT) != 0) rt = 255;
            return new PadInput { Buttons = buttons & ~(Btn.LT | Btn.RT), LT = lt, RT = rt, LX = lx, LY = ly };
        }
        static string Step(Mapper m, PadInput p, long advance = 10) { now += advance; m.Update(p, now); return cap.Take(); }
        static string Click(Mapper m, int buttons) { var a = Step(m, P(buttons)); var b = Step(m, P()); return (a + " " + b).Trim(); }
        static string Hold(Mapper m, PadInput p, int ms)
        {
            var all = new List<string>();
            for (int t = 0; t < ms; t += 10) { var s = Step(m, p); if (s != "") all.Add(s); }
            return string.Join(" ", all.ToArray());
        }
        // For buttons that start a script: long enough for all of it to be sent.
        static string ClickAndWait(Mapper m, int buttons) { return (Click(m, buttons) + " " + Hold(m, P(), 300)).Trim(); }
        static int Count(string log, string token)
        {
            int n = 0;
            foreach (var t in log.Split(' ')) if (t == token) n++;
            return n;
        }

        // Two connected pads, sides claimed, both on their top deck.
        static void Fresh()
        {
            if (cap != null) allSeen.UnionWith(cap.Seen);
            cap = new Capture();
            hub = new Hub(cap) { ShareAvailable = true };
            hub.Buzz = delegate(Mapper m, int n, bool isLong) { buzzes.Add((m == left ? "L" : m == right ? "R" : "?") + n + (isLong ? "long" : "short")); };
            left = hub.Connect(); right = hub.Connect();
            now = 1000;
            foreach (var m in hub.Pads.ToArray()) Step(m, P());
            now += 2000;
            Click(left, Btn.Guide);
            Click(right, Btn.Guide);
            Click(left, Btn.A); Click(right, Btn.A);   // settle deck focus
            hub.Focus(0);
            cap.Take(); buzzes.Clear();
        }

        static void Check(string name, object actual, object expected)
        {
            if (Equals(actual, expected)) { passed++; return; }
            failed++;
            Console.WriteLine("FAIL " + name + "\n  expected: '" + expected + "'\n  actual:   '" + actual + "'");
        }

        public static int Run()
        {
            Claiming();
            OnePad();
            DeckButtons();
            DeckView();
            PadsApart();
            Safety();
            Flicks();
            Browser();
            Triggers();
            Reconnect();
            Matching();
            SharePulse();
            Fuzz();
            Remapping();
            WebUiCommands();
            WebUiSecurity();
            Coverage();
            Console.WriteLine(passed + " passed, " + failed + " failed (" + Mappings() + " mappings)");
            return failed == 0 ? 0 : 1;
        }

        static void Claiming()
        {
            cap = new Capture(); hub = new Hub(cap); buzzes.Clear();
            hub.Buzz = delegate(Mapper m, int n, bool isLong) { buzzes.Add((m == left ? "L" : "R") + n + (isLong ? "long" : "short")); };
            left = hub.Connect(); right = hub.Connect(); now = 1000;
            Step(left, P()); Step(right, P());
            Check("unclaimed pad does nothing", Click(left, Btn.A), "");
            Click(left, Btn.Guide);
            Check("Xbox within 1 s of connecting is ignored", left.Side, Side.None);
            now += 2000;
            Step(left, P(Btn.Guide)); Step(left, P(Btn.Guide), 3000); Step(left, P());
            Check("long press does not claim", left.Side, Side.None);
            Click(left, Btn.Guide);
            Check("first claim is left", left.Side, Side.Left);
            Click(right, Btn.Guide);
            Check("second claim is right", right.Side, Side.Right);
            Check("side rumbles", string.Join(",", buzzes.ToArray()), "L1long,R2long");
            buzzes.Clear();
            Click(left, Btn.Guide);
            Check("Xbox swaps", left.Side + "/" + right.Side, "Right/Left");
            Check("both buzz on swap", string.Join(",", buzzes.ToArray()), "R1long,L2long");
        }

        // The order the deck sizes were asked for in a log, e.g. "B- A+" (- thin strip, = medium, + big).
        // The letter is the deck the command is sent for: A stands for the pair A and B, B for C and D.
        static string Sizes(string log)
        {
            var all = new List<string>();
            foreach (var t in log.Split(' '))
                if (t.StartsWith("+") && t.EndsWith(":sizeMicro")) all.Add(t[1] + "-");
                else if (t.StartsWith("+") && t.EndsWith(":sizeMedium")) all.Add(t[1] + "=");
                else if (t.StartsWith("+") && t.EndsWith(":sizeBig")) all.Add(t[1] + "+");
            return string.Join(" ", all.ToArray());
        }

        static void DeckView()
        {
            const string AB = "B- A+", All = "A= B=";
            Fresh();
            Check("view: left View shows A and B", Sizes(Click(left, Btn.View)), AB);
            Check("view: left on C, right on B: all medium", Sizes(Click(left, Btn.Menu)), All);
            Check("view: right View, left still on C: all medium", Sizes(Click(right, Btn.View)), All);
            Check("view: both on C and D: all medium", Sizes(Click(right, Btn.Menu)), All);
            Check("view: left on A, right on D: all medium", Sizes(Click(left, Btn.View)), All);
            Check("view: playing does not send it again", Sizes(Click(right, Btn.A) + " " + Click(left, Btn.A) + " " + Click(right, Btn.A)), "");
            Check("view: back on A and B: those are big", Sizes(Click(right, Btn.View)), AB);
            Check("view: the browser leaves it alone", Sizes(Click(left, Btn.Share) + " " + Click(left, Btn.Share)), "");
            Check("view: nothing stuck", cap.Open.Count, 0);

            // View + Menu for the browser: the first of the two to land is taken back, on screen too.
            Fresh();
            hub.ShareAvailable = false;
            Click(left, Btn.View);
            Step(left, P(Btn.Menu));
            Check("view: chord puts A and B back", Sizes(Step(left, P(Btn.Menu | Btn.View))), AB);
            Check("view: chord opened the browser", hub.Browsing, true);
            Step(left, P());

            hub.Disconnect(right);
            Click(left, Btn.Share);
            Check("view, one pad: LB + Menu (D): all medium", Sizes(Click(left, Btn.LB | Btn.Menu)), All);
            Check("view, one pad: Menu shows A and B", Sizes(Click(left, Btn.Menu)), AB);
        }

        // Two pads: a deck choice moves only the pad it is made on.
        static void PadsApart()
        {
            foreach (bool byLeft in new[] { true, false })
            {
                Fresh();
                Mapper one = byLeft ? left : right, other = byLeft ? right : left;
                string who = byLeft ? "left" : "right", top = byLeft ? "B" : "A", own = byLeft ? "C" : "D";
                string apart = byLeft ? "2,1" : "0,3";
                var s = Click(one, Btn.Menu);
                Check(who + " Menu: only that pad moves", left.Deck + "," + right.Deck, apart);
                Check(who + " Menu: focus goes to its deck", Count(s, "+focus" + own), 1);
                Check(who + " Menu: only that pad buzzes", string.Join(",", buzzes.ToArray()), (byLeft ? "L" : "R") + "2short");
                Check(who + " Menu: it plays " + own, Count(Click(one, Btn.A), "+" + own + ":play"), 1);
                Check(who + " Menu: the other pad still plays " + top, Count(Click(other, Btn.A), "+" + top + ":play"), 1);
                Click(one, Btn.Menu);
                Check(who + " Menu again: no change", left.Deck + "," + right.Deck, apart);
                Click(other, Btn.Menu);
                Check("then the other pad's Menu: both on the bottom decks", left.Deck + "," + right.Deck, "2,3");
                Click(one, Btn.View);
                Click(other, Btn.View);
                Check("View on each: both back on top", left.Deck + "," + right.Deck, "0,1");

                Step(other, P(Btn.B));
                s = Click(one, Btn.Menu);
                Check(who + " Menu: a cue held on the other pad goes on", Count(s, "-" + top + ":cue") + "," + cap.Open.Contains(top + ":cue"), "0,True");
                Check("and ends when let go", Step(other, P()), "-" + top + ":cue");
                Check("nothing stuck", cap.Open.Count, 0);

                // View + Menu for the browser takes back the move, and leaves the other pad alone.
                Fresh();
                one = byLeft ? left : right;
                hub.ShareAvailable = false;
                Step(one, P(Btn.Menu));
                Step(one, P(Btn.Menu | Btn.View));
                Check(who + " chord puts the pad back", left.Deck + "," + right.Deck + "," + hub.Browsing, "0,1,True");
                Step(one, P());
            }

            // The other pad moves between the two presses of the chord: it stays there.
            Fresh();
            hub.ShareAvailable = false;
            Step(left, P(Btn.Menu));
            Click(right, Btn.Menu);
            Step(left, P(Btn.Menu | Btn.View));
            Check("chord after the other pad moved", left.Deck + "," + right.Deck + "," + hub.Browsing, "0,3,True");

            // A pad without a side is left alone.
            Fresh();
            hub.Disconnect(right);
            var t = hub.Connect(); Step(t, P());
            t.Bottom = true;
            Check("an unclaimed pad does not count for the view", Sizes(Click(left, Btn.View)), "B- A+");
            Click(left, Btn.Menu);
            Check("an unclaimed pad stays unclaimed", left.Deck + "," + t.Side, "2,None");
        }

        static void OnePad()
        {
            cap = new Capture(); hub = new Hub(cap) { ShareAvailable = true }; buzzes.Clear();
            hub.Buzz = delegate(Mapper m, int n, bool isLong) { buzzes.Add(n + (isLong ? "long" : "short")); };
            left = hub.Connect(); now = 1000;
            Step(left, P()); now += 2000;
            Click(left, Btn.Guide);

            var order = new[] { Btn.Menu, Btn.View, Btn.LB | Btn.Menu, Btn.LB | Btn.View };
            var decks = new[] { "B", "A", "D", "C" };
            var pulses = new[] { "2short", "1short", "4short", "3short" };
            for (int i = 0; i < 4; i++)
            {
                buzzes.Clear();
                Click(left, order[i]);
                Check("one pad: buzz for " + decks[i], string.Join(",", buzzes.ToArray()), pulses[i]);
                Check("one pad: play goes to " + decks[i], Count(Click(left, Btn.A), "+" + decks[i] + ":play"), 1);
                Check("one pad: sync goes to " + decks[i], Count(Click(left, Btn.Y), "+" + decks[i] + ":phaseSync"), 1);
            }

            Click(left, Btn.View);
            Step(left, P(Btn.B));
            var s = Step(left, P(Btn.B | Btn.Menu));
            Check("one pad: held cue is let go on A", Count(s, "-A:cue"), 1);
            Check("one pad: and does not start on B", Count(s + " " + Hold(left, P(Btn.B), 200), "+B:cue"), 0);
            Step(left, P());
            Check("one pad: nothing stuck", cap.Open.Count, 0);

            Click(left, Btn.Share);
            Click(left, Btn.View);
            Check("one pad: View in the browser picks the load deck", Count(Click(left, Btn.A), "+A:load"), 1);

            // Sleeping and waking a lone pad keeps the one-pad layout.
            left = hub.Identify(left, "aaaaaaaaaaaa");
            hub.Disconnect(left);
            var again = hub.Connect(); Step(again, P());
            left = hub.Identify(again, "aaaaaaaaaaaa");
            Check("one pad: still one pad after reconnecting", hub.TwoPads, false);
            Step(left, P());     // the first reading after a reconnect is ignored on purpose

            // With a second pad each keeps its side; when either drops out, the other reaches A and B again.
            foreach (bool leftStays in new[] { true, false })
            {
                Fresh();
                left = hub.Identify(left, "aaaaaaaaaaaa");
                right = hub.Identify(right, "bbbbbbbbbbbb");
                Mapper stays = leftStays ? left : right, leaves = leftStays ? right : left;
                string who = leftStays ? "left" : "right";
                Click(stays, Btn.Menu);
                Check(who + " of two pads: Menu means bottom deck", stays.Deck, leftStays ? 2 : 3);
                hub.Disconnect(leaves);
                Check(who + " pad left alone stays on its deck", stays.Deck, leftStays ? 2 : 3);
                for (int i = 0; i < 4; i++)
                {
                    buzzes.Clear();
                    Click(stays, order[i]);
                    Check(who + " pad left alone: buzz for " + decks[i], string.Join(",", buzzes.ToArray()), (leftStays ? "L" : "R") + pulses[i]);
                    Check(who + " pad left alone: play goes to " + decks[i], Count(Click(stays, Btn.A), "+" + decks[i] + ":play"), 1);
                }

                // The other pad comes back while this one is on its old side: it takes the free side.
                Click(stays, leftStays ? Btn.Menu : Btn.View);
                var t = hub.Connect(); Step(t, P());
                hub.Identify(t, leaves.Id);
                Check(who + " pad joined again: two sides", stays.Side != leaves.Side && leaves.Side != Side.None, true);
                int side = stays.Deck & 1;
                Click(stays, Btn.Menu);
                Check(who + " pad joined again: Menu means bottom deck", stays.Deck, side + 2);
            }
        }

        static void DeckButtons()
        {
            var plain = new Dictionary<int, string> {
                { Btn.A, "play" }, { Btn.B, "cue" }, { Btn.Left, "loopMoveBack" }, { Btn.Right, "loopMoveFwd" },
                { Btn.Up, "loopBigger" }, { Btn.Down, "loopSmaller" },
                { Btn.RB, "flux" }, { Btn.L3, "keylock" } };
            var hotcues = new Dictionary<int, string> { { Btn.A, "hotcue1" }, { Btn.X, "hotcue3" }, { Btn.Y, "hotcue4" } };
            foreach (bool isRight in new[] { false, true })
                foreach (bool bottom in new[] { false, true })
                {
                    Fresh();
                    var m = isRight ? right : left;
                    string deck = isRight ? (bottom ? "D" : "B") : (bottom ? "C" : "A");
                    Click(m, bottom ? Btn.Menu : Btn.View);
                    Check(deck + " select buzz", string.Join(",", buzzes.ToArray()), (isRight ? "R" : "L") + (bottom ? "2short" : "1short"));
                    Click(m, Btn.L3);
                    foreach (var kv in plain)
                        Check(deck + " " + kv.Value, Click(m, kv.Key), "+" + deck + ":" + kv.Value + " -" + deck + ":" + kv.Value);
                    Check(deck + " Y turns sync on, then lines the beats up", Click(m, Btn.Y),
                        "+" + deck + ":syncOn -" + deck + ":syncOn +" + deck + ":phaseSync -" + deck + ":phaseSync");
                    Check(deck + " R3 sets the tempo master", Click(m, Btn.R3), "+" + deck + ":master -" + deck + ":master");
                    Check(deck + " LT and RT step the master tempo", Click(m, Btn.LT) + " " + Click(m, Btn.RT), "+autoMasterOff -autoMasterOff +clockMaster -clockMaster +tempoDown -tempoDown +autoMasterOff -autoMasterOff +clockMaster -clockMaster +tempoUp -tempoUp");
                    string loopOn = "+" + deck + ":loopSet -" + deck + ":loopSet +" + deck + ":loopOn -" + deck + ":loopOn";
                    string loopOff = "+" + deck + ":loopOff -" + deck + ":loopOff";
                    foreach (var k in new[] { loopOn, loopOff, loopOn })     // X: on, off, on
                        Check(deck + " X sends " + k, ClickAndWait(m, Btn.X), k);
                    // Off again before the "on" has been sent in full: off must come last.
                    Click(m, Btn.X); Hold(m, P(), 300);
                    Check(deck + " quick loop on and off ends up off", (Click(m, Btn.X) + " " + Click(m, Btn.X) + " " + Hold(m, P(), 400)).Replace("  ", " "),
                        loopOn + " " + loopOff);
                    Click(m, Btn.X); Hold(m, P(), 300);
                    Step(m, P(Btn.LB));
                    // Shift + cue: CUP pressed and released by the bridge, however long the button is held.
                    Check(deck + " shift cue presses CUP, never Cue", Step(m, P(Btn.LB | Btn.B)), "+" + deck + ":cup");
                    Check(deck + " CUP stays down a moment", Step(m, P(Btn.LB | Btn.B), 50), "");
                    Check(deck + " then lets go by itself", Step(m, P(Btn.LB | Btn.B), 10), "-" + deck + ":cup");
                    Check(deck + " once only, release is silent", Hold(m, P(Btn.LB | Btn.B), 200) + Hold(m, P(Btn.LB), 200), "");
                    Step(m, P());
                    foreach (var kv in hotcues)
                    {
                        string hc = deck + ":" + kv.Value, start = deck + ":start";
                        Step(m, P(Btn.LB));
                        Check(deck + " " + kv.Value + " pressed", Step(m, P(Btn.LB | kv.Key)), "+" + hc);
                        Check(deck + " " + kv.Value + " let go, then Play, while still held", Hold(m, P(Btn.LB | kv.Key), 300), "-" + hc + " +" + start + " -" + start);
                        Check(deck + " " + kv.Value + " release is silent", Step(m, P()), "");
                        Step(m, P(Btn.LB));
                        Step(m, P(Btn.LB | kv.Key));
                        Check(deck + " " + kv.Value + " quick click still finishes", Hold(m, P(), 300), "-" + hc + " +" + start + " -" + start);
                    }
                    foreach (bool fwd in new[] { false, true })
                    {
                        int arrow = fwd ? Btn.Right : Btn.Left;
                        string step = deck + (fwd ? ":shiftLoopFwd" : ":shiftLoopBack");
                        Step(m, P(Btn.LB));
                        Check(deck + " shift + arrow moves the loop, no beat jump", Step(m, P(Btn.LB | arrow)),
                            "+" + deck + ":moveModeLoop -" + deck + ":moveModeLoop +" + deck + ":moveSizeLoop -" + deck + ":moveSizeLoop +" + step);
                        Check(deck + " loop move ends when shift is let go first", Step(m, P(arrow)) + Step(m, P()), "-" + step);
                    }
                    Step(m, P(Btn.LB));
                    Step(m, P(Btn.LB | Btn.Up));
                    Check(deck + " release after shift let go first", Step(m, P()), "-" + deck + ":loopBigger");
                    Click(m, bottom ? Btn.View : Btn.Menu);
                    Check(deck + " other deck jumps too", Count(Click(m, Btn.Right), "+" + (isRight ? (bottom ? "B" : "D") : (bottom ? "A" : "C")) + ":loopMoveFwd"), 1);
                    Check(deck + " other deck has its own loop", Count(ClickAndWait(m, Btn.X), "+" + (isRight ? (bottom ? "B" : "D") : (bottom ? "A" : "C")) + ":loopSet"), 1);
                }
            Fresh();
            Step(left, P(Btn.LB | Btn.B));
            Check("deck switch during shift cue ends it on the old deck", Count(Step(left, P(Btn.Menu)), "-A:cup"), 1);
            Fresh();
            Step(left, P(Btn.LB | Btn.A));
            Check("deck switch during a hot cue lets it go", Count(Step(left, P(Btn.Menu)), "-A:hotcue1"), 1);
            Check("and no Play follows", Hold(left, P(), 300), "");
            Fresh();
            Step(left, P(Btn.LB | Btn.A));
            Step(left, P(Btn.LB));
            Check("a second hot cue replaces the first", Step(left, P(Btn.LB | Btn.X)), "-A:hotcue1 +A:hotcue3");
            Check("and finishes once", Hold(left, P(), 300), "-A:hotcue3 +A:start -A:start");
            Check("nothing left on", cap.Open.Count, 0);
            Fresh();
            Check("focus follows the last pad used",Click(right, Btn.A), "+focusB -focusB +B:play -B:play");
            Check("focus not resent", Click(right, Btn.A), "+B:play -B:play");
        }

        static void Safety()
        {
            Fresh();
            Step(left, P(Btn.B));
            var s = Step(left, P(Btn.B | Btn.Menu));
            Check("deck switch mid-cue releases on the old deck", Count(s, "-A:cue"), 1);
            Check("held cue does not restart on the new deck", Count(s, "+C:cue") + Count(Hold(left, P(Btn.B), 200), "+C:cue"), 0);
            Check("late release is silent", Step(left, P()), "");
            Check("nothing stuck", cap.Open.Count, 0);

            Fresh();
            Step(left, P(Btn.B));
            Step(right, P(Btn.B));
            hub.Disconnect(left);
            Check("disconnect releases that pad only", cap.Take(), "-A:cue");
            Check("other pad still holds", cap.Open.Contains("B:cue"), true);

            Fresh();
            Step(left, P(Btn.B));
            Step(left, P(Btn.B | Btn.Guide));
            Check("side swap releases on the old deck", Count(Step(left, P(Btn.B)), "-A:cue"), 1);

            Fresh();
            Step(left, P(Btn.RB));
            Check("flux released by share", Count(Step(left, P(Btn.RB | Btn.Share)), "-A:flux"), 1);

            Fresh();
            hub.ShareAvailable = false;
            Step(left, P(Btn.View));
            Step(left, P(Btn.View | Btn.Menu));
            Check("View+Menu opens browser when Share is not set up", hub.Browsing, true);
            Check("chord keeps the deck", left.Deck, 0);

            Fresh();
            hub.ShareAvailable = true;
            Step(left, P(Btn.View));
            Step(left, P(Btn.View | Btn.Menu));
            Check("no chord when Share works", !hub.Browsing, true);
        }

        static void Flicks()
        {
            var right1 = P(0, 0, 0, 32767, 0);
            var left1 = P(0, 0, 0, -32768, 0);
            Fresh();
            Check("flick right: one beat on, once however long", Hold(left, right1, 500), "+A:jumpFwd1 -A:jumpFwd1");
            Step(left, P());
            Check("flick left: one beat back", Step(left, left1), "+A:jumpBack1 -A:jumpBack1");
            Step(left, P());
            Check("drift and half pushes do nothing", Step(left, P(0, 0, 0, 9000, 0)) + Step(left, P(0, 0, 0, 20000, 0)), "");
            Check("nor does a mostly vertical push", Step(left, P(0, 0, 0, 25000, 32000)), "");
            Step(left, P());
            Check("the other pad moves its own deck", Count(Step(right, right1), "+B:jumpFwd1"), 1);

            Fresh();
            Step(left, right1);
            Check("a held stick does not jump the next deck", Count(Step(left, P(Btn.Menu, 0, 0, 32767, 0)) + " " + Hold(left, right1, 200), "+C:jumpFwd1"), 0);

            Fresh();
            Click(left, Btn.Share);
            Check("no flick in the browser", Step(left, right1), "");
            Check("nor on leaving it with the stick held", Count(Step(left, P(Btn.Share, 0, 0, 32767, 0)) + " " + Hold(left, right1, 200), "+A:jumpFwd1"), 0);

            Fresh();
            Step(left, P(Btn.B));
            Check("a flick still works while the d-pad jumps by the loop size", Step(left, P(Btn.B, 0, 0, 32767, 0)), "+A:jumpFwd1 -A:jumpFwd1");
            Step(left, P());
            Check("nothing stuck", cap.Open.Count, 0);
        }

        static void Browser()
        {
            Fresh();
            ClickAndWait(left, Btn.X);
            Click(left, Btn.Share); Click(left, Btn.Share);
            Check("browsing keeps the loop state", Click(left, Btn.X), "+A:loopOff -A:loopOff");
            ClickAndWait(left, Btn.X);
            Click(left, Btn.Share); Click(left, Btn.A);
            Check("loading a track forgets its loop", ClickAndWait(left, Btn.X), "+A:syncOn -A:syncOn +A:loopSet -A:loopSet +A:loopOn -A:loopOn");

            Fresh();
            Click(left, Btn.Menu);      // deck C, untouched so far
            Check("LB alone sends nothing", Click(left, Btn.LB), "");
            Check("first press on a deck turns sync on", Click(left, Btn.A), "+C:syncOn -C:syncOn +C:play -C:play");
            Check("later presses leave sync alone", Click(left, Btn.A), "+C:play -C:play");
            Click(left, Btn.Share);
            Check("a loaded track gets sync at once", Count(Click(left, Btn.A), "+C:syncOn"), 1);
            Check("and again on its first press", Click(left, Btn.A), "+C:syncOn -C:syncOn +C:play -C:play");

            Fresh();
            var s = Click(left, Btn.Share);
            Check("share enters and maximizes", Count(s, "+maximize") + "," + hub.Browsing, "1,True");
            Check("the other pad browses too", Count(Click(right, Btn.Down), "+trackDown"), 1);
            Click(right, Btn.B);
            Check("folder focus is shared", Count(Click(left, Btn.Down), "+treeDown"), 1);
            s = Click(right, Btn.Share);
            Check("share on either pad leaves and restores", Count(s, "+restore") + "," + hub.Browsing, "1,False");
            Check("left pad plays again", Count(Click(left, Btn.A), "+A:play"), 1);
            Check("right pad plays again", Count(Click(right, Btn.A), "+B:play"), 1);

            Fresh();
            Click(left, Btn.Share);
            s = Click(right, Btn.A);
            Check("A loads into the deck of the pad it is pressed on", Count(s, "+B:load") + "," + Count(s, "+A:load"), "1,0");
            Check("and both pads are back on decks", Count(Click(left, Btn.A), "+A:play") + Count(Click(right, Btn.A), "+B:play"), 2);

            Fresh();
            Step(right, P(Btn.B));
            s = Click(left, Btn.Share);
            Check("opening the browser does not cut the other pad's cue", Count(s, "-B:cue"), 0);
            Check("which ends when it lets go", Step(right, P()), "-B:cue");
            Click(left, Btn.Share);
            Hold(right, P(0, 0, 0, 0, -32768), 100);
            Click(left, Btn.Share);
            Check("a stick already pushed does not scroll", Hold(right, P(0, 0, 0, 0, -32768), 500), "");
            Hold(right, P(), 50);
            hub.Disconnect(left);
            Check("one pad unplugging leaves the browser open", hub.Browsing, true);
            hub.Disconnect(right);
            Check("the last one closes it", hub.Browsing + "," + cap.Maximized, "False,False");

            Fresh();
            Click(left, Btn.Share);
            Check("B goes to the folders, no cue", Click(left, Btn.B) + "," + hub.TreeFocus, ",True");
            Check("up/down then moves folders", Count(Click(left, Btn.Down), "+treeDown") + Count(Click(left, Btn.Up), "+treeUp"), 2);
            Check("B again is folder up", Click(left, Btn.B) + "," + hub.TreeFocus, "+folderUp -folderUp,True");
            Step(left, P(Btn.B));
            Check("B and D-pad left can overlap", Step(left, P(Btn.B | Btn.Left)), "+treeClose");
            Step(left, P());
            Click(left, Btn.Y);
            Check("Y goes back to the tracks", hub.TreeFocus, false);
            Check("down", Count(Click(left, Btn.Down), "+trackDown"), 1);
            Check("up", Count(Click(left, Btn.Up), "+trackUp"), 1);
            Check("collapse", Count(Click(left, Btn.Left), "+treeClose"), 1);
            Check("expand", Count(Click(left, Btn.Right), "+treeOpen"), 1);
            Click(left, Btn.Y);
            Check("tree focus moves folders", Count(Click(left, Btn.Down), "+treeDown") + Count(Click(left, Btn.Up), "+treeUp"), 2);
            Click(left, Btn.Y);
            Check("list focus again", Count(Click(left, Btn.Down), "+trackDown"), 1);
            s = Click(left, Btn.X);
            Check("preview starts", Count(s, "+previewLoad") + Count(s, "+previewPlay"), 2);
            Check("preview stops", Count(Click(left, Btn.X), "+previewUnload"), 1);
            Click(left, Btn.X);
            Check("leaving stops preview", Count(Click(left, Btn.Share), "+previewUnload"), 1);

            Fresh();
            Click(left, Btn.Share);
            s = Hold(left, P(Btn.Down), 3000);
            int firstHalf = Count(Hold(left, P(), 100) + " " + Hold(left, P(Btn.Down), 1000), "+trackDown");
            Check("d-pad repeats and speeds up", Count(s, "+trackDown") > 3 * firstHalf - 5 && firstHalf >= 5, true);
            Check("stops on release", Hold(left, P(), 500), "");
            Check("page up", Count(Hold(left, P(0, 255), 200), "+pageUp"), 1);
            Hold(left, P(), 50);
            Check("page down repeats", Count(Hold(left, P(0, 0, 255), 800), "+pageDown") >= 3, true);
            Hold(left, P(), 50);
            Check("stick drift ignored", Hold(left, P(0, 0, 0, 7000, -9000), 1000), "");
            Check("stick scrolls", Count(Hold(left, P(0, 0, 0, 0, -32768), 200), "+trackDown"), 1);

            Fresh();
            Click(right, Btn.Share);
            Click(right, Btn.Menu);
            s = Step(right, P(Btn.A));
            Check("A loads into the selected deck", Count(s, "+D:load"), 1);
            Check("and leaves the browser", (!hub.Browsing) + "," + Count(s, "+restore"), "True,1");
            Check("still-held A does not play", Hold(right, P(Btn.A), 200) + Step(right, P()), "");

            foreach (bool isRight in new[] { false, true })
                foreach (bool bottom in new[] { false, true })
                {
                    Fresh();
                    var m = isRight ? right : left;
                    string other = isRight ? (bottom ? "C" : "A") : (bottom ? "D" : "B");
                    Click(m, bottom ? Btn.Menu : Btn.View);
                    Click(m, Btn.Share);
                    Step(m, P(Btn.LB));
                    s = Step(m, P(Btn.LB | Btn.X));
                    Check("LB+X loads into " + other, Count(s, "+" + other + ":load") + "," + Count(s, "+previewLoad"), "1,0");
                    Check(other + " load leaves the browser", !hub.Browsing, true);
                    Check(other + " still-held LB+X is silent", Hold(m, P(Btn.LB | Btn.X), 200) + Step(m, P()), "");
                }
        }

        static void Triggers()
        {
            Fresh();
            Check("light touch ignored", Step(left, P(0, 20)) + Step(left, P(0, 0, 20)), "");
            const string take = "+autoMasterOff -autoMasterOff +clockMaster -clockMaster ";
            Check("LT takes the clock and steps down", Step(left, P(0, 255)), take + "+tempoDown -tempoDown");
            Check("a tap is one step", Step(left, P(0, 255), 100) + Step(left, P()) + Hold(left, P(), 1000), "");
            Check("RT steps up", Step(left, P(0, 0, 255)), take + "+tempoUp -tempoUp");
            string first = Hold(left, P(0, 0, 255), 1000), later = Hold(left, P(0, 0, 255), 3000);
            later = Hold(left, P(0, 0, 255), 1000);
            Check("holding keeps going", Count(first, "+tempoUp") >= 5 * 16 && Count(first, "+tempoUp") <= 10 * 16, true);
            Check("and speeds up, within limits", Count(later, "+tempoUp") >= 20 * 16 && Count(later, "+tempoUp") <= 31 * 16, true);
            Check("the clock is taken once per press", Count(first + " " + later, "+clockMaster"), 0);
            Check("letting go sends nothing back", Step(left, P()) + Hold(left, P(), 1000), "");
            Check("half-way is not enough, then firm is", Step(left, P(0, 0, 100)) + "|" + Step(left, P(0, 0, 200)), "|" + take + "+tempoUp -tempoUp");
            Check("a trigger stays down until nearly let go", Count(Hold(left, P(0, 0, 90), 600), "+tempoUp") > 0, true);
            Check("and stops when let go", Hold(left, P(0, 0, 40), 600), "");
            Step(left, P()); Step(left, P(0, 255)); Step(right, P(0, 0, 255));
            Check("two pads: the last to press has it", Hold(left, P(0, 255), 1000) + "," + (Count(Hold(right, P(0, 0, 255), 1000), "+tempoUp") > 0), ",True");
            Step(left, P()); Step(right, P());
            Step(left, P(0, 255));
            Step(left, P(Btn.Menu, 255));
            Check("changing deck stops it", Hold(left, P(0, 255), 1000), "");
            Step(left, P()); Step(left, P(0, 255)); Click(right, Btn.Share);
            Check("opening the browser on the other pad stops it", Hold(left, P(0, 255), 1000), "");
            Step(left, P());
            Check("nothing stuck", cap.Open.Count, 0);
        }

        static void Reconnect()
        {
            Fresh();
            left = hub.Identify(left, "aaaaaaaaaaaa");
            right = hub.Identify(right, "bbbbbbbbbbbb");
            Click(left, Btn.Menu);
            var l = left; var r = right;
            Click(left, Btn.Share);
            hub.Disconnect(left);
            hub.Disconnect(right);
            Check("both unplugging closes the browser", hub.Browsing + "," + cap.Maximized, "False,False");
            // come back in the other order, as fresh connections
            var t = hub.Connect(); Step(t, P(Btn.Guide));
            var back = hub.Identify(t, "bbbbbbbbbbbb");
            Check("right pad gets its side back", back == r && back.Side == Side.Right, true);
            t = hub.Connect(); Step(t, P());
            back = hub.Identify(t, "aaaaaaaaaaaa");
            Check("left pad gets side and deck back", back == l && back.Side == Side.Left && back.Deck == 2, true);
            Step(r, P(Btn.Guide)); Step(r, P());
            Check("wake-up press does not swap", r.Side, Side.Right);
            Check("saved", hub.Saved["aaaaaaaaaaaa"] + "/" + hub.Saved["bbbbbbbbbbbb"], "Left/Right");

            var fresh = new Hub(new Capture());
            fresh.Saved["aaaaaaaaaaaa"] = Side.Right;
            var one = fresh.Identify(fresh.Connect(), "aaaaaaaaaaaa");
            Check("saved side restored after restart", one.Side, Side.Right);
        }

        static void Matching()
        {
            var dev = new List<int> { 0, Btn.A };
            Check("match by buttons", PadId.Match(1, new[] { 0, Btn.A, -1, -1 }, dev, true), 1);
            Check("no buttons, no guess", PadId.Match(0, new[] { 0, 0, -1, -1 }, dev, true), -1);
            Check("same buttons on both pads: wait", PadId.Match(0, new[] { Btn.A, Btn.A, -1, -1 }, dev, true), -1);
            Check("only one of each", PadId.Match(0, new[] { 0, -1, -1, -1 }, new List<int> { 0 }, true), 0);
            Check("not before the list settles", PadId.Match(0, new[] { 0, -1, -1, -1 }, new List<int> { 0 }, false), -1);
            Check("id from a Bluetooth path", PadId.FromPath(@"\\?\HID#{x}&Dev&VID_045e&PID_0b13&REV_0523&0123456789ab&IG_00#9&1&0&0000#{y}"), "0123456789ab");
        }

        // Share pressed and released between two looks at the pad must still count, once.
        static void SharePulse()
        {
            Fresh();
            var device = new ShareLatch();
            for (int press = 0; press < 2; press++)
            {
                device.SetShare(true);
                device.SetShare(false);
                Step(left, P(device.TakeShare() ? Btn.Share : 0));
                Step(left, P(device.TakeShare() ? Btn.Share : 0));
                Check("short Share pulse " + (press == 0 ? "opens" : "closes") + " the browser", hub.Browsing, press == 0);
            }
            device.SetShare(true);
            for (int i = 0; i < 20; i++) Step(left, P(device.TakeShare() ? Btn.Share : 0));
            Check("a held Share counts once", hub.Browsing, true);
        }

        // Random mashing of both pads, with disconnects, swaps and browser takeovers.
        static void Fuzz()
        {
            var random = new Random(1);
            var bits = new[] { Btn.A, Btn.B, Btn.X, Btn.Y, Btn.Up, Btn.Down, Btn.Left, Btn.Right, Btn.LB, Btn.RB, Btn.L3, Btn.R3, Btn.View, Btn.Menu, Btn.Share, Btn.Guide };
            int badOwner = 0, badLayout = 0, stuckAfterIdle = 0;
            Fresh();
            var pads = new[] { left, right };
            var state = new PadInput[2];
            for (int step = 0; step < 100000; step++)
            {
                int i = random.Next(2);
                if (!hub.Pads.Contains(pads[i])) { if (random.Next(20) == 0) { var t = hub.Connect(); Step(t, P()); pads[i] = hub.Identify(t, "pad" + i); state[i] = P(); } continue; }
                if (pads[i].Id == null) pads[i] = hub.Identify(pads[i], "pad" + i);
                if (random.Next(400) == 0) { hub.Disconnect(pads[i]); continue; }
                if (random.Next(3) == 0) state[i].Buttons ^= bits[random.Next(bits.Length)];
                if (random.Next(10) == 0) state[i].LT = (byte)(random.Next(2) == 0 ? 0 : random.Next(256));
                if (random.Next(10) == 0) state[i].RT = (byte)(random.Next(2) == 0 ? 0 : random.Next(256));
                if (random.Next(20) == 0) state[i].LX = (short)(random.Next(3) == 0 ? random.Next(-32768, 32767) : 0);
                if (random.Next(20) == 0) state[i].LY =(short)(random.Next(3) == 0 ? random.Next(-32768, 32767) : 0);
                if (random.Next(30) == 0) state[i] = P();
                Step(pads[i], state[i], random.Next(1, 200));
                if (hub.Browsing && hub.Pads.Count == 0) badOwner++;
                if (cap.Maximized != hub.Browsing) badLayout++;
                if (step % 500 == 499)      // let go of everything: nothing may remain held
                {
                    for (int k = 0; k < 2; k++) if (hub.Pads.Contains(pads[k])) { state[k] = P(); Step(pads[k], state[k], 2000); }
                    if (cap.Open.Count != 0) stuckAfterIdle++;
                }
            }
            Check("fuzz: no stuck notes", stuckAfterIdle, 0);
            Check("fuzz: no note sent on twice", cap.DoubleOn, 0);
            Check("fuzz: no browsing without a pad", badOwner, 0);
            Check("fuzz: layout matches ownership", badLayout, 0);
            foreach (var p in hub.Pads.ToArray()) hub.Disconnect(p);
            Check("fuzz: all released at the end", cap.Open.Count, 0);
        }

        static int Mappings()
        {
            int n = 0;
            foreach (var a in Actions.All) n += a.Global ? 1 : 4;
            return n;
        }


        // ---------------------------------------------------------------- web UI
        class FakeMidi : IMidiPort
        {
            public bool Opened = true;
            public bool IsOpen { get { return Opened; } }
            public bool Open(string name) { Opened = true; return true; }
            public void Close() { Opened = false; }
            public string Waiting(string name) { return "waiting"; }
            public bool Send(int status, int data1, int data2) { return cap.Send(status, data1, data2); }
        }

        static void Remapping()
        {
            Keymap.Reset();
            Check("json quoting", PadJson.Quote("a\"b\\c\n\u0001"), "\"a\\\"b\\\\c\\n\\u0001\"");
            var j = PadJson.ParseFlat("{ \"c\":\"btn\", \"p\": 12, \"d\":true, \"b\":\"\\u0041\\\"\" }");
            Check("json flat read", j != null && j["c"] == "btn" && j["p"] == "12" && j["d"] == "true" && j["b"] == "A\"", true);
            Check("json nested is refused", PadJson.ParseFlat("{\"a\":{\"b\":1}}"), null);
            Check("json array is refused", PadJson.ParseFlat("[1]"), null);
            Check("json cut short is refused", PadJson.ParseFlat("{\"a\":\"b"), null);

            Check("rebind play to B", Keymap.Rebind("Deck", "play", "B"), null);
            Check("B now plays", Keymap.Find(Ctx.Deck, Btn.B).Action, "play");
            Check("A took the cue (swap)", Keymap.Find(Ctx.Deck, Btn.A).Action, "cue");
            Check("still one control per button", Keymap.Consistent(), true);
            Check("rebind into an empty button", Keymap.Rebind("Shift", "hotcue1", "RB"), null);
            Check("empty button taken", Keymap.Find(Ctx.Shift, Btn.RB).Action, "hotcue1");
            Check("shift context is separate", Keymap.Find(Ctx.Deck, Btn.RB).Action, "flux");
            Check("shift cannot move", Keymap.Rebind("Deck", "@shift", "A") != null, true);
            Check("nothing moves onto LB", Keymap.Rebind("Deck", "play", "LB") != null, true);
            Check("global controls cannot move", Keymap.Rebind("Global", "@browser", "A") != null, true);
            Check("triggers cannot move", Keymap.Rebind("Deck", "@tempoDown", "A") != null, true);
            Check("unknown control refused", Keymap.Rebind("Deck", "nothing", "A") != null, true);
            Check("unknown button refused", Keymap.Rebind("Deck", "play", "Z") != null, true);
            var saved = Keymap.Overrides();
            Keymap.Reset();
            Check("reset", Keymap.IsDefault(), true);
            var problems = Keymap.Apply(saved);
            Check("saved lines apply", problems.Count == 0 && Keymap.Find(Ctx.Deck, Btn.B).Action == "play" && Keymap.Find(Ctx.Shift, Btn.RB).Action == "hotcue1", true);
            Check("saved lines give the same overrides", string.Join(";", Keymap.Overrides().ToArray()), string.Join(";", saved.ToArray()));
            problems = Keymap.Apply(new[] { "junk", "Deck|play=Q", "Nope|play=A", "# comment", "" });
            Check("bad lines are reported, not fatal", problems.Count, 3);
            Check("bad lines leave the defaults", Keymap.IsDefault(), true);

            // The mapper follows the table.
            Fresh();
            Keymap.Rebind("Deck", "play", "B");
            Check("moved play on the pad", Count(Click(left, Btn.B), "+A:play"), 1);
            Check("swapped the cue on the pad", Count(Click(left, Btn.A), "+A:cue"), 1);
            Keymap.Reset();
            Check("every control still reachable after a reset", Keymap.IsDefault(), true);

            var ring = new LogRing(3);
            for (int i = 0; i < 5; i++) ring.Push(i, "cc", "cc x", "x = " + i, false);
            Check("repeated lines merge", ring.Count, 1);
            Check("merged line shows the latest value", ring.Texts()[0], "x = 4");
            for (int i = 0; i < 5; i++) ring.Push(i, "on", null, "n" + i, false);
            Check("log keeps only the last lines", string.Join(",", ring.Texts()), "n2,n3,n4");

            var lines = new List<string>();
            var tee = new LineTee(new StringWriter(), delegate(string l) { lines.Add(l); });
            tee.WriteLine("one"); tee.Write("tw"); tee.Write("o\r\n"); tee.WriteLine();
            Check("console lines are copied", string.Join("|", lines.ToArray()), "one|two|");
        }

        static string Cmd(WebUi ui, string json)
        {
            var a = PadJson.ParseFlat(json);
            now += 10;
            string r = ui.Execute(a, now);
            return r;
        }
        static void Tick(WebUi ui, int times = 1) { for (int i = 0; i < times; i++) { now += 10; ui.Tick(now); } }

        static WebUi NewUi(string keymapFile = null, bool dry = false)
        {
            cap = new Capture();
            var ui = new WebUi(new FakeMidi(), "T", dry, keymapFile) { Echo = false, HttpPort = 1234, PollTimeout = int.MaxValue };
            hub = new Hub(ui.Sink) { ShareAvailable = true };
            hub.Buzz = delegate { };
            ui.Attach(hub);
            now = 1000;
            return ui;
        }

        static void WebUiCommands()
        {
            Keymap.Reset();
            var ui = NewUi();
            Check("add virtual pad", Cmd(ui, "{\"c\":\"vpad.add\"}"), "{\"ok\":true}");
            Cmd(ui, "{\"c\":\"vpad.add\"}");
            Check("two virtual pads at most", Cmd(ui, "{\"c\":\"vpad.add\"}").Contains("\"ok\":false"), true);
            Check("two pads connected", hub.Pads.Count, 2);
            Tick(ui, 3);
            Check("claim", Cmd(ui, "{\"c\":\"claim\",\"p\":1}"), "{\"ok\":true}");
            Check("claimed side", hub.Pads[0].Side, Side.Left);
            Check("a real pad is not a virtual pad", Cmd(ui, "{\"c\":\"btn\",\"p\":99,\"b\":\"A\",\"d\":1}").Contains("\"ok\":false"), true);
            cap.Take();

            // A press shorter than one tick still arrives, and is always let go.
            Cmd(ui, "{\"c\":\"btn\",\"p\":1,\"b\":\"A\",\"d\":1}");
            Cmd(ui, "{\"c\":\"btn\",\"p\":1,\"b\":\"A\",\"d\":0}");
            Tick(ui, 2);
            string sent = cap.Take();
            Check("virtual tap plays", Count(sent, "+A:play"), 1);
            Check("virtual tap lets go", Count(sent, "-A:play"), 1);
            Check("no note left on", cap.Open.Count, 0);
            Check("no double on", cap.DoubleOn, 0);

            // A page that goes away mid-press lets go.
            Cmd(ui, "{\"c\":\"btn\",\"p\":1,\"b\":\"B\",\"d\":1}");
            Tick(ui, 2);
            Check("cue held", cap.Open.Contains("A:cue"), true);
            ui.PollTimeout = -1;
            Tick(ui, 2);
            Check("cue let go when the page stops asking", cap.Open.Contains("A:cue"), false);
            ui.PollTimeout = int.MaxValue;
            cap.Take();

            // Dry run: everything held is let go on the real port first, and nothing more is sent.
            Cmd(ui, "{\"c\":\"btn\",\"p\":1,\"b\":\"B\",\"d\":1}");
            Tick(ui, 2);
            Check("cue held again", cap.Open.Contains("A:cue"), true);
            Check("dry on", Cmd(ui, "{\"c\":\"dry\",\"on\":1}"), "{\"ok\":true}");
            Check("dry run lets go first", cap.Open.Count, 0);
            cap.Take();
            Cmd(ui, "{\"c\":\"btn\",\"p\":1,\"b\":\"B\",\"d\":0}");
            Cmd(ui, "{\"c\":\"btn\",\"p\":1,\"b\":\"A\",\"d\":1}");
            Tick(ui, 2);
            Cmd(ui, "{\"c\":\"btn\",\"p\":1,\"b\":\"A\",\"d\":0}");
            Tick(ui, 2);
            Check("dry run sends nothing", cap.Take(), "");
            Check("dry run still logs", ui.Sink.Log.Count > 0, true);
            Cmd(ui, "{\"c\":\"dry\",\"on\":0}");
            Check("live again, resync clears holds", cap.Open.Count, 0);

            // Learn mode: pads do nothing, the first button is remembered.
            cap.Take();
            Cmd(ui, "{\"c\":\"learn\",\"on\":1}");
            Cmd(ui, "{\"c\":\"btn\",\"p\":1,\"b\":\"Y\",\"d\":1}");
            Cmd(ui, "{\"c\":\"btn\",\"p\":1,\"b\":\"Y\",\"d\":0}");
            Tick(ui, 3);
            Check("learned the button", hub.Learned, Btn.Y);
            Check("learning sends nothing", cap.Take(), "");
            Check("state names the button", ui.StateJson().Contains("\"learned\":\"Y\""), true);
            Cmd(ui, "{\"c\":\"learn\",\"on\":0}");
            Check("learn off", hub.Learning, false);
            Cmd(ui, "{\"c\":\"btn\",\"p\":1,\"b\":\"A\",\"d\":1}");
            Cmd(ui, "{\"c\":\"btn\",\"p\":1,\"b\":\"A\",\"d\":0}");
            Tick(ui, 2);
            Check("pads work again after learning", Count(cap.Take(), "+A:play"), 1);

            // Remapping through the UI, kept on disk.
            string file = Path.Combine(Path.GetTempPath(), "paddeck-keymap-" + Guid.NewGuid().ToString("N") + ".txt");
            try
            {
                ui = NewUi(file);
                Cmd(ui, "{\"c\":\"vpad.add\"}"); Tick(ui, 2); Cmd(ui, "{\"c\":\"claim\",\"p\":1}");
                Check("rebind", Cmd(ui, "{\"c\":\"rebind\",\"ctx\":\"Deck\",\"action\":\"play\",\"to\":\"B\"}"), "{\"ok\":true}");
                Check("rebind refused", Cmd(ui, "{\"c\":\"rebind\",\"ctx\":\"Deck\",\"action\":\"play\",\"to\":\"LB\"}").Contains("\"ok\":false"), true);
                Check("keymap saved", File.Exists(file) && File.ReadAllText(file).Contains("Deck|play=B"), true);
                Check("keymap published", ui.KeymapJson().Contains("\"custom\":1"), true);
                Keymap.Reset();
                ui = NewUi(file);
                Check("keymap loaded at start", Keymap.Find(Ctx.Deck, Btn.B).Action, "play");
                Cmd(ui, "{\"c\":\"keymap.reset\"}");
                Check("reset removes the file", File.Exists(file), false);
                Check("reset restores play", Keymap.Find(Ctx.Deck, Btn.A).Action, "play");
            }
            finally { Keymap.Reset(); if (File.Exists(file)) File.Delete(file); }

            // Port change closes the old port after letting go.
            ui = NewUi();
            Cmd(ui, "{\"c\":\"vpad.add\"}"); Tick(ui, 2); Cmd(ui, "{\"c\":\"claim\",\"p\":1}");
            Cmd(ui, "{\"c\":\"btn\",\"p\":1,\"b\":\"B\",\"d\":1}"); Tick(ui, 2);
            Check("port change", Cmd(ui, "{\"c\":\"port\",\"name\":\"Other\"}"), "{\"ok\":true}");
            Check("port name used", ui.Port, "Other");
            Check("note let go before the port closed", cap.Open.Count, 0);
            Check("empty port name refused", Cmd(ui, "{\"c\":\"port\",\"name\":\"  \"}").Contains("\"ok\":false"), true);
            Cmd(ui, "{\"c\":\"panic\"}");
            Check("panic leaves nothing held", cap.Open.Count, 0);
        }

        // Answers a web request the way the server would: on another thread, with the host loop ticking.
        static HttpReply Ask(WebUi ui, string method, string path, string host, string origin, string body, bool header)
        {
            var req = new HttpRequest { Method = method, Path = path, Body = body };
            if (host != null) req.Headers["host"] = host;
            if (origin != null) req.Headers["origin"] = origin;
            if (header) req.Headers["x-paddeck"] = "1";
            HttpReply reply = null;
            var t = new Thread(delegate() { reply = ui.Handle(req); });
            t.Start();
            for (int i = 0; i < 300 && t.IsAlive; i++) { Tick(ui); Thread.Sleep(2); }
            t.Join();
            return reply;
        }

        static void WebUiSecurity()
        {
            Keymap.Reset();
            var ui = NewUi();
            Tick(ui);
            Check("state served to localhost", Ask(ui, "GET", "/state", "localhost:1234", null, "", false).Status, 200);
            Check("state served to 127.0.0.1", Ask(ui, "GET", "/state", "127.0.0.1:1234", null, "", false).Status, 200);
            Check("other host name refused (DNS rebinding)", Ask(ui, "GET", "/state", "evil.example:1234", null, "", false).Status, 403);
            Check("other port refused", Ask(ui, "GET", "/state", "localhost:80", null, "", false).Status, 403);
            Check("missing host refused", Ask(ui, "GET", "/state", null, null, "", false).Status, 403);
            Check("foreign origin refused", Ask(ui, "GET", "/state", "localhost:1234", "http://evil.example", "", false).Status, 403);
            Check("own origin accepted", Ask(ui, "GET", "/state", "localhost:1234", "http://localhost:1234", "", false).Status, 200);
            Check("post without the header refused", Ask(ui, "POST", "/cmd", "localhost:1234", null, "{\"c\":\"panic\"}", false).Status, 403);
            Check("post from another site refused", Ask(ui, "POST", "/cmd", "localhost:1234", "http://evil.example", "{\"c\":\"panic\"}", true).Status, 403);
            Check("bad json refused", Ask(ui, "POST", "/cmd", "localhost:1234", null, "nope", true).Status, 400);
            var ok = Ask(ui, "POST", "/cmd", "localhost:1234", "http://localhost:1234", "{\"c\":\"vpad.add\"}", true);
            Check("post accepted", System.Text.Encoding.UTF8.GetString(ok.Body), "{\"ok\":true}");
            Check("it ran on the host thread", hub.Pads.Count, 1);
            Check("unknown path", Ask(ui, "GET", "/etc/passwd", "localhost:1234", null, "", false).Status, 404);
            Check("keymap served", System.Text.Encoding.UTF8.GetString(Ask(ui, "GET", "/keymap", "localhost:1234", null, "", false).Body).Contains("\"binds\""), true);
            Check("log served", System.Text.Encoding.UTF8.GetString(Ask(ui, "GET", "/log", "localhost:1234", null, "", false).Body).Contains("\"events\""), true);
            Keymap.Reset();
        }

        static void Coverage()
        {
            allSeen.UnionWith(cap.Seen);
            foreach (var b in Keymap.All)
            {
                if (b.Action.StartsWith("@")) continue;
                bool exists = true;
                try { Actions.Get(b.Action); } catch (KeyNotFoundException) { exists = false; }
                Check("keymap action exists: " + b.Action, exists, true);
            }
            // two buttons sharing one note could send it on twice
            var used = new HashSet<string>();
            foreach (var b in Keymap.All)
                if (!b.Action.StartsWith("@")) Check("one button per note: " + b.Ctx + " " + b.Action, used.Add(b.Ctx + "/" + b.Action), true);
            var missing = new List<string>();
            foreach (var a in Actions.All)
            {
                if (a.Key == "masterDown" || a.Key == "masterUp") continue;     // the bend, replaced by tempoDown / tempoUp
                if (a.Key.StartsWith("size")) continue;     // one per pair of decks, so only A and B are used: see DeckView
                if (a.Key == "hotcue2") continue;     // its button is now "play from cue"; still mapped in Traktor
                // fixed jumps of 2 beats and up are kept only so the other notes keep their numbers
                if ((a.Key.StartsWith("jumpBack") || a.Key.StartsWith("jumpFwd")) && !a.Key.EndsWith("1")) continue;
                // a pad only ever uses its own side's FX unit
                for (int d = 0; d < (a.Global ? 1 : 4); d++)
                {
                    bool rightDeck = d % 2 == 1;
                    if ((a.Key == "fxAssign1" && rightDeck) || (a.Key == "fxAssign2" && !a.Global && !rightDeck)) continue;
                    string name = a.Global ? a.Key : "ABCD"[d] + ":" + a.Key;
                    if (!allSeen.Contains(name)) missing.Add(name);
                }
            }
            Check("every action is reachable from a pad", string.Join(" ", missing.ToArray()), "");
        }
    }
}
