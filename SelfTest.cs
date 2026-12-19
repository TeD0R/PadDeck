// PadDeck.exe --selftest : drives two fake pads through the mapper.
using System;
using System.Collections.Generic;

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
            return new PadInput { Buttons = buttons, LT = lt, RT = rt, LX = lx, LY = ly };
        }
        static string Step(Mapper m, PadInput p, long advance = 10) { now += advance; m.Update(p, now); return cap.Take(); }
        static string Click(Mapper m, int buttons) { var a = Step(m, P(buttons)); var b = Step(m, P()); return (a + " " + b).Trim(); }
        static string Hold(Mapper m, PadInput p, int ms)
        {
            var all = new List<string>();
            for (int t = 0; t < ms; t += 10) { var s = Step(m, p); if (s != "") all.Add(s); }
            return string.Join(" ", all.ToArray());
        }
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
            Safety();
            Flicks();
            Browser();
            Effects();
            Reconnect();
            Matching();
            SharePulse();
            Fuzz();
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
                Check("one pad: sync goes to " + decks[i], Count(Click(left, Btn.X), "+" + decks[i] + ":phaseSync"), 1);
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

            // Once a second pad has joined, each keeps its side, even if one drops out.
            right = hub.Connect(); Step(right, P()); now += 2000;
            Click(right, Btn.Guide);
            hub.Disconnect(right);
            Click(left, Btn.Menu);
            Check("two pads seen: Menu means bottom deck", left.Deck, 2);
        }

        static void DeckButtons()
        {
            var plain = new Dictionary<int, string> {
                { Btn.A, "play" }, { Btn.B, "cue" },
                { Btn.Up, "loopBigger" }, { Btn.Down, "loopSmaller" }, { Btn.Left, "jumpBack4" }, { Btn.Right, "jumpFwd4" },
                { Btn.RB, "flux" }, { Btn.L3, "keylock" }, { Btn.R3, "master" } };
            var shifted = new Dictionary<int, string> { { Btn.Up, "loopMoveFwd" }, { Btn.Down, "loopMoveBack" } };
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
                    Check(deck + " X turns sync on, then lines the beats up", Click(m, Btn.X),
                        "+" + deck + ":syncOn -" + deck + ":syncOn +" + deck + ":phaseSync -" + deck + ":phaseSync");
                    foreach (var k in new[] { "loopSet", "loopOff", "loopSet" })     // Y: on, off, on
                        Check(deck + " Y sends " + k, Click(m, Btn.Y), "+" + deck + ":" + k + " -" + deck + ":" + k);
                    Step(m, P(Btn.LB));
                    foreach (var kv in shifted)
                        Check(deck + " shift " + kv.Value, Step(m, P(Btn.LB | kv.Key)) + " " + Step(m, P(Btn.LB)), "+" + deck + ":" + kv.Value + " -" + deck + ":" + kv.Value);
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
                    Step(m, P(Btn.LB));
                    Step(m, P(Btn.LB | Btn.Up));
                    Check(deck + " release after shift let go first", Step(m, P()), "-" + deck + ":loopMoveFwd");
                    // beat jump size: up to 32, down to 1, remembered per deck
                    Step(m, P(Btn.LB));
                    Step(m, P(Btn.LB | Btn.Right)); Step(m, P(Btn.LB));
                    Step(m, P());
                    Check(deck + " size 8", Click(m, Btn.Right), "+" + deck + ":jumpFwd8 -" + deck + ":jumpFwd8");
                    Step(m, P(Btn.LB));
                    for (int i = 0; i < 9; i++) { Step(m, P(Btn.LB | Btn.Right)); Step(m, P(Btn.LB)); }
                    Step(m, P());
                    Check(deck + " size clamps at 32", Click(m, Btn.Left), "+" + deck + ":jumpBack32 -" + deck + ":jumpBack32");
                    Step(m, P(Btn.LB));
                    for (int i = 0; i < 9; i++) { Step(m, P(Btn.LB | Btn.Left)); Step(m, P(Btn.LB)); }
                    Step(m, P());
                    Check(deck + " size clamps at 1", Click(m, Btn.Left), "+" + deck + ":jumpBack1 -" + deck + ":jumpBack1");
                    foreach (int size in Actions.JumpSizes)      // every size, both directions
                    {
                        Check(deck + " back " + size, Click(m, Btn.Left), "+" + deck + ":jumpBack" + size + " -" + deck + ":jumpBack" + size);
                        Check(deck + " forward " + size, Click(m, Btn.Right), "+" + deck + ":jumpFwd" + size + " -" + deck + ":jumpFwd" + size);
                        Step(m, P(Btn.LB)); Step(m, P(Btn.LB | Btn.Right)); Step(m, P());
                    }
                    Click(m, bottom ? Btn.View : Btn.Menu);
                    Check(deck + " other deck keeps 4", Count(Click(m, Btn.Right), "+" + (isRight ? (bottom ? "B" : "D") : (bottom ? "A" : "C")) + ":jumpFwd4"), 1);
                    Check(deck + " other deck has its own loop", Count(Click(m, Btn.Y), "+" + (isRight ? (bottom ? "B" : "D") : (bottom ? "A" : "C")) + ":loopSet"), 1);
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
            Check("View+Menu opens browser when Share is not set up", hub.BrowserOwner == left, true);
            Check("chord keeps the deck", left.Deck, 0);

            Fresh();
            hub.ShareAvailable = true;
            Step(left, P(Btn.View));
            Step(left, P(Btn.View | Btn.Menu));
            Check("no chord when Share works", hub.BrowserOwner == null, true);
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
            Step(left, P(Btn.LB));
            for (int i = 0; i < 2; i++) { Step(left, P(Btn.LB | Btn.Left)); Step(left, P(Btn.LB)); }   // jump size 1
            Step(left, P());
            Step(left, P(Btn.Right));
            Check("no second note while the d-pad holds the same jump", Step(left, P(Btn.Right, 0, 0, 32767, 0)), "");
            Step(left, P());
            Check("nothing stuck", cap.Open.Count, 0);
        }

        static void Browser()
        {
            Fresh();
            Click(left, Btn.Y);
            Click(left, Btn.Share); Click(left, Btn.Share);
            Check("browsing keeps the loop state", Click(left, Btn.Y), "+A:loopOff -A:loopOff");
            Click(left, Btn.Y);
            Click(left, Btn.Share); Click(left, Btn.A);
            Check("loading a track forgets its loop", Click(left, Btn.Y), "+A:syncOn -A:syncOn +A:loopSet -A:loopSet");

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
            Check("share enters and maximizes", Count(s, "+maximize") + "," + (hub.BrowserOwner == left), "1,True");
            s = Click(right, Btn.Share);
            Check("other pad takes it, stays maximized", (hub.BrowserOwner == right) + "," + Count(s, "+maximize") + Count(s, "+restore"), "True,00");
            Check("first pad plays again", Count(Click(left, Btn.A), "+A:play"), 1);
            Check("owner does not play", Count(Click(right, Btn.X), "+B:phaseSync"), 0);
            s = Click(right, Btn.Share);
            Check("share leaves and restores", Count(s, "+restore") + "," + (hub.BrowserOwner == null), "1,True");

            Fresh();
            Click(left, Btn.Share);
            Check("no cue in browser", Click(left, Btn.B), "+folderUp -folderUp");
            Step(left, P(Btn.B));
            Check("B and D-pad left can overlap", Step(left, P(Btn.B | Btn.Left)), "+treeClose");
            Step(left, P());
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
            Check("and leaves the browser", (hub.BrowserOwner == null) + "," + Count(s, "+restore"), "True,1");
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
                    Check(other + " load leaves the browser", hub.BrowserOwner == null, true);
                    Check(other + " still-held LB+X is silent", Hold(m, P(Btn.LB | Btn.X), 200) + Step(m, P()), "");
                }
        }

        static void Effects()
        {
            Fresh();
            Check("light touch ignored", Step(left, P(0, 20)), "");
            var s = Step(left, P(0, 255));
            Check("engage order", s, "fxMix1=127 +A:fxAssign1 +fxOn1");
            Check("no resend without change", Step(left, P(0, 255)), "");
            Check("pressure changes dry/wet", Step(left, P(0, 135)), "fxMix1=63");
            Check("release order", Step(left, P()), "-fxOn1 -A:fxAssign1 fxMix1=0");
            Check("right pad uses unit 2", Step(right, P(0, 0, 255)), "+focusB -focusB fxMix2=127 +B:fxAssign2 +fxOn2");
            s = Step(right, P(Btn.Menu, 0, 255));
            Check("deck change releases the old deck", Count(s, "-B:fxAssign2") + Count(s, "-fxOn2"), 2);
            Check("trigger must be released first", Hold(right, P(0, 0, 255), 200), "");
            Step(right, P());
            Check("then works on the new deck", Count(Step(right, P(0, 0, 255)), "+D:fxAssign2"), 1);
            Step(right, P());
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
            Check("owner unplugging frees the browser", (hub.BrowserOwner == null) + "," + cap.Maximized, "True,False");
            hub.Disconnect(right);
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
                Check("short Share pulse " + (press == 0 ? "opens" : "closes") + " the browser", hub.BrowserOwner == left, press == 0);
            }
            device.SetShare(true);
            for (int i = 0; i < 20; i++) Step(left, P(device.TakeShare() ? Btn.Share : 0));
            Check("a held Share counts once", hub.BrowserOwner == left, true);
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
                if (hub.BrowserOwner != null && !hub.Pads.Contains(hub.BrowserOwner)) badOwner++;
                if (cap.Maximized != (hub.BrowserOwner != null)) badLayout++;
                if (step % 500 == 499)      // let go of everything: nothing may remain held
                {
                    for (int k = 0; k < 2; k++) if (hub.Pads.Contains(pads[k])) { state[k] = P(); Step(pads[k], state[k], 2000); }
                    if (cap.Open.Count != 0) stuckAfterIdle++;
                }
            }
            Check("fuzz: no stuck notes", stuckAfterIdle, 0);
            Check("fuzz: no note sent on twice", cap.DoubleOn, 0);
            Check("fuzz: owner always connected", badOwner, 0);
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
                if (a.Key == "hotcue2") continue;     // its button is now "play from cue"; still mapped in Traktor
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
