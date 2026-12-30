// What the pads do. No Windows calls here, so SelfTest can drive it with fake pads.
using System;
using System.Collections.Generic;

namespace PadDeck
{
    struct PadInput
    {
        public int Buttons;          // Btn bits
        public byte LT, RT;
        public short LX, LY;
    }

    interface ISink { bool Send(int status, int data1, int data2); }

    enum Side { None, Left, Right }

    // Turns a stick axis into discrete steps: faster the further it is pushed and the longer it is held.
    class Axis
    {
        const double DeadZone = 0.35;
        readonly double slow, fast;   // steps per second
        int dir;
        long next, since;
        bool armed;                   // must pass through centre after a mode/deck change

        public Axis(double slow, double fast) { this.slow = slow; this.fast = fast; }
        public void Disarm() { armed = false; dir = 0; }

        public int Step(double v, long now)
        {
            double m = Math.Abs(v);
            if (m < DeadZone) { armed = true; dir = 0; return 0; }
            if (!armed) return 0;
            int d = v > 0 ? 1 : -1;
            double t = Math.Min(1.0, (m - DeadZone) / (0.97 - DeadZone));
            double rate = slow + (fast - slow) * t * t;
            if (d != dir) { dir = d; since = now; next = now + Math.Max(250, (long)(1000.0 / rate)); return d; }
            if (now < next) return 0;
            rate *= 1.0 + Math.Min(2.0, Math.Max(0, now - since - 1000) / 1000.0);
            next = now + (long)(1000.0 / rate);
            return d;
        }
    }

    // State shared by both pads.
    class Hub
    {
        public readonly ISink Sink;
        public readonly List<Mapper> Pads = new List<Mapper>();           // connected
        public readonly Dictionary<string, Side> Saved = new Dictionary<string, Side>();
        public Action<Mapper, int, bool> Buzz = delegate { };            // pad, pulses, long pulses
        public Action<string> Log = delegate { };
        public Action Save = delegate { };
        // One mode for both pads: either both browse or both play decks.
        public bool Browsing { get; private set; }
        public Mapper TempoBy;               // the pad whose trigger is moving the master tempo
        public bool TreeFocus;               // browser mode: up/down moves the folder tree, not the track list
        public bool ShareAvailable;          // false: View+Menu together stands in for Share
        public bool Previewing { get; private set; }
        // The web UI's "press the button you want" mode: pads are read but do nothing, and the first
        // digital button pressed is kept here (0 until then). The UI keeps it from lasting.
        public bool Learning;
        public int Learned;
        // Follows what is connected right now: a pad left on its own reaches A and B again.
        public bool TwoPads { get { return Pads.Count > 1; } }

        readonly Dictionary<string, Mapper> parked = new Dictionary<string, Mapper>();
        readonly bool[] looped = new bool[4];                            // per deck, what the loop button last asked for
        readonly bool[] synced = new bool[4];                            // per deck, switched on since its last load
        int focus = -1;

        public Hub(ISink sink) { Sink = sink; }

        public void On(int ch, int note) { Sink.Send(0x90 | (ch - 1), note, 127); }
        public void Off(int ch, int note) { Sink.Send(0x80 | (ch - 1), note, 0); }
        public void Cc(int ch, int number, int value) { Sink.Send(0xB0 | (ch - 1), number, value); }

        public void Tap(string key)          // browser / global actions only
        {
            var a = Actions.Get(key);
            On(Actions.GlobalChannel, a.Note);
            Off(Actions.GlobalChannel, a.Note);
        }

        // ---- connecting
        public Mapper Connect() { var m = new Mapper(this); Pads.Add(m); return m; }

        public void Disconnect(Mapper m)
        {
            m.ReleaseAll();
            Pads.Remove(m);
            if (m.Id != null) parked[m.Id] = m;
            if (Holder(Side.Left, null) == null && Holder(Side.Right, null) == null) SetBrowsing(false, null);   // nobody left to close it
        }

        // The physical pad behind a connection is now known. Returns the mapper to use from now on.
        public Mapper Identify(Mapper m, string id)
        {
            Mapper old;
            if (parked.TryGetValue(id, out old))
            {
                parked.Remove(id);
                m.ReleaseAll();
                Pads.Remove(m);
                old.Rearm();
                Pads.Add(old);
                Side s0;
                Place(old, old.Side != Side.None ? old.Side : Saved.TryGetValue(id, out s0) ? s0 : Side.None);
                return old;
            }
            m.Id = id;
            if (m.Side != Side.None) { Remember(m); return m; }      // claimed before it was identified
            Side s;
            if (Saved.TryGetValue(id, out s)) Place(m, s);
            return m;
        }

        Mapper Holder(Side side, Mapper except)
        {
            foreach (var p in Pads) if (p != except && p.Side == side) return p;
            return null;
        }

        static Side Opposite(Side s) { return s == Side.Left ? Side.Right : Side.Left; }

        void Place(Mapper m, Side wanted)
        {
            if (wanted == Side.None) return;
            if (Holder(wanted, m) != null) wanted = Opposite(wanted);
            m.Side = Holder(wanted, m) == null ? wanted : Side.None;
            if (m.Side != Side.None) Announce(m);
        }

        void Announce(Mapper m)
        {
            Remember(m);
            Buzz(m, m.Side == Side.Left ? 1 : 2, true);
            Log(m.Side + " pad -> deck " + "ABCD"[m.Deck]);
        }

        public void Remember(Mapper m)
        {
            Side s;
            if (m.Id == null || (Saved.TryGetValue(m.Id, out s) && s == m.Side)) return;
            Saved[m.Id] = m.Side;
            Save();
        }

        public void Claim(Mapper m)
        {
            Side target = m.Side != Side.None ? Opposite(m.Side)
                        : Holder(Side.Left, m) == null ? Side.Left
                        : Holder(Side.Right, m) == null ? Side.Right : Side.None;
            if (target == Side.None) return;
            var other = Holder(target, m);
            SetBrowsing(false, null);
            m.ReleaseAll();
            if (other != null)
            {
                other.ReleaseAll();
                other.Side = m.Side;
                Announce(other);
            }
            m.Side = target;
            Announce(m);
            Focus(m.Deck);
        }

        // ---- browser
        public void ToggleBrowser(Mapper m) { SetBrowsing(!Browsing, m); }

        // `by` is the pad that asked and lets go of everything. The other pad keeps what it holds (a cue, flux)
        // until its button comes up, so opening the browser does not cut it off. Null: every pad lets go.
        public void SetBrowsing(bool on, Mapper by)
        {
            if (on == Browsing) return;
            foreach (var p in Pads) if (by == null || p == by) p.ReleaseAll(); else p.ModeChanged();
            if (on) TreeFocus = false;
            Browsing = on;
            StopPreview();
            Tap(on ? "maximize" : "restore");
            Log("Browser: " + (on ? "open" : "closed"));
        }

        public void TogglePreview()
        {
            if (Previewing) { StopPreview(); return; }
            Tap("previewLoad");
            Tap("previewPlay");
            Previewing = true;
        }

        void StopPreview()
        {
            if (!Previewing) return;
            Tap("previewUnload");
            Previewing = false;
        }

        // ---- decks
        public void Focus(int deck)
        {
            if (deck == focus) return;
            focus = deck;
            Tap("focus" + "ABCD"[deck]);
        }

        // Two big decks at a time: this pair (0 = A and B, 1 = C and D) large, the other a thin strip. Only for an
        // explicit deck choice, not on every focus change.
        // Sent every time, since Traktor does not say what is on screen. Shrink first, to make room.
        // Sizes belong to pairs, and Traktor 4.5.1 reads the command's deck as the number of the pair: deck A's
        // resizes A and B, deck B's resizes C and D, and deck C's resizes A and B again (seen in Traktor).
        public void ShowPair(int pair)
        {
            Shown = pair;
            if (pair < 0) return;
            TapDeck(1 - pair, "sizeMicro");
            TapDeck(pair, "sizeBig");
        }
        public int Shown = -1;               // the pair last asked for, -1 until then

        void TapDeck(int deck, string key)
        {
            int ch = Actions.FirstDeckChannel + deck, note = Actions.Get(key).Note;
            On(ch, note);
            Off(ch, note);
        }

        // What PadDeck last asked for (Traktor says nothing back), for the web UI.
        public bool Looped(int deck) { return looped[deck]; }
        public bool Synced(int deck) { return synced[deck]; }
        public int Focused { get { return focus; } }

        // Traktor does not say whether a deck is looping, so this remembers what was last asked for.
        public string NextLoop(int deck)
        {
            looped[deck] = !looped[deck];
            return looped[deck] ? "loopSet" : "loopOff";
        }

        void SyncOn(int deck) { TapDeck(deck, "syncOn"); }

        // Sync is on by default: the first thing a pad does on a deck switches it on. Only the first,
        // so that switching it off in Traktor is not undone by the next button.
        public void SyncByDefault(int deck)
        {
            if (synced[deck]) return;
            synced[deck] = true;
            SyncOn(deck);
        }

        // A new track starts without a loop and with sync on. The first press asks for sync once more,
        // in case Traktor was still loading.
        public void Loaded(int deck)
        {
            looped[deck] = false;
            synced[deck] = false;
            SyncOn(deck);
        }

        public void ReleaseAll() { foreach (var p in Pads) p.ReleaseAll(); }

        // Forget what Traktor was told, e.g. after the MIDI port comes back.
        public void Resync()
        {
            SetBrowsing(false, null);
            ReleaseAll();
            focus = -1;
            // Clear anything an earlier crash may have left held.
            for (int d = 0; d < 4; d++)
                foreach (var k in new[] { "cue", "flux" }) Off(Actions.FirstDeckChannel + d, Actions.Get(k).Note);
        }
    }

    // One physical pad.
    class Mapper
    {

        readonly Hub hub;
        public string Id, Name;
        public PadInput Last;        // the latest input, for the web UI
        public Side Side;
        public bool Bottom;

        int prev;
        bool lt, rt, primed;
        long connectedAt, guideAt;
        int deckBeforeChord, pairBeforeChord = -1;
        Mapper movedWith;             // the other pad, if this pad's last deck choice took it along
        readonly Dictionary<int, int[]> held = new Dictionary<int, int[]>();   // input -> channel, note

        readonly Axis stick = new Axis(5, 30);
        const double FlickOn = 0.7, FlickRest = 0.35;   // a firm push, so a bumped stick does not jump the track
        bool flickArmed;              // the stick has been back in the middle
        int repeatInput;
        long repeatAt, repeatSince;

        public Mapper(Hub hub) { this.hub = hub; }

        public int Deck { get { return (Side == Side.Right ? 1 : 0) + (Bottom ? 2 : 0); } }

        int Channel(Act a) { return a.Global ? Actions.GlobalChannel : Actions.FirstDeckChannel + Deck; }

        void Tap(string key)
        {
            var a = Actions.Get(key);
            hub.On(Channel(a), a.Note);
            hub.Off(Channel(a), a.Note);
        }

        bool Holds(int ch, int note)
        {
            foreach (var h in held.Values) if (h[0] == ch && h[1] == note) return true;
            return false;
        }

        void Press(int input, string key)
        {
            var a = Actions.Get(key);
            int ch = Channel(a);
            foreach (var pad in hub.Pads)                    // another button holds it (two controls can share one action),
                if (pad.Holds(ch, a.Note)) return;           // or the other pad does (global actions are one note for both pads)
            hub.On(ch, a.Note);
            held[input] = new[] { ch, a.Note };
        }

        // Scripted presses: the pad button only starts them, so holding it makes no difference.
        // Steps are spaced out because Traktor ignores a press and release that arrive at once.
        const int Gap = 60;
        class Msg { public int Wait, Channel, Note; public bool On; }
        readonly List<Msg> script = new List<Msg>();
        long scriptAt;

        // Adds one press and release of a deck action to the script.
        void Queue(string key, int waitBefore, int heldFor)
        {
            var a = Actions.Get(key);
            script.Add(new Msg { Wait = waitBefore, Channel = Channel(a), Note = a.Note, On = true });
            script.Add(new Msg { Wait = heldFor, Channel = Channel(a), Note = a.Note });
        }

        // Sends what is due; each wait counts from when the step before it was really sent.
        void ContinueScript(long now)
        {
            while (script.Count > 0 && now >= scriptAt)
            {
                var m = script[0];
                script.RemoveAt(0);
                if (m.On) hub.On(m.Channel, m.Note); else hub.Off(m.Channel, m.Note);
                if (script.Count > 0) scriptAt = now + script[0].Wait;
            }
        }

        // Releases whatever the script has down and drops the rest.
        void CancelScript()
        {
            var due = new List<string>();      // releases whose press has not been sent yet
            foreach (var m in script)
            {
                string key = m.Channel + ":" + m.Note;
                if (m.On) due.Add(key);
                else if (!due.Remove(key)) hub.Off(m.Channel, m.Note);
            }
            script.Clear();
        }

        // CUP jumps to the cue and starts on release, without ever moving the cue.
        void CuePlay(long now)
        {
            CancelScript();
            Queue("cup", 0, Gap);
            scriptAt = now;
            ContinueScript(now);
        }

        // A hot cue alone only plays while held, so let it go and then press Play (never pauses).
        void HotcuePlay(string hotcue, long now)
        {
            CancelScript();
            Queue(hotcue, 0, Gap);
            Queue("start", Gap, 0);
            scriptAt = now;
            ContinueScript(now);
        }

        // Loop Set places the loop, but on a stopped deck it stays off until "Loop Active On". On a playing deck that
        // second step changes nothing. Added behind whatever is still being sent, so a quick on and off ends up off,
        // and a hot cue just pressed still gets its Play.
        void ToggleLoop(long now)
        {
            bool idle = script.Count == 0;
            string key = hub.NextLoop(Deck);
            Queue(key, Gap, key == "loopSet" ? Gap : 0);
            if (key == "loopSet") Queue("loopOn", Gap, 0);
            if (idle) scriptAt = now;
            ContinueScript(now);
        }

        // Every note goes off on the channel it went on, whatever the pad is pointing at now.
        public void ReleaseAll()
        {
            foreach (var h in held.Values) hub.Off(h[0], h[1]);
            held.Clear();
            CancelScript();
            ModeChanged();
        }

        // Scrolling and tempo changes stop, and the stick must pass through the middle before it counts again.
        public void ModeChanged()
        {
            repeatInput = 0;
            stick.Disarm();
            flickArmed = false;
        }

        public void Rearm() { primed = false; }      // after a reconnect

        public void Update(PadInput p, long now)
        {
            Last = p;
            bool wasLt = lt, wasRt = rt;
            lt = lt ? p.LT > 60 : p.LT > 128;
            rt = rt ? p.RT > 60 : p.RT > 128;

            if (!primed)      // ignore whatever is already held, e.g. the button that woke the pad
            {
                prev = p.Buttons | (lt ? Btn.LT : 0) | (rt ? Btn.RT : 0); wasLt = lt; wasRt = rt; primed = true;
                connectedAt = now; guideAt = 0;
            }
            int buttons = p.Buttons | (lt ? Btn.LT : 0) | (rt ? Btn.RT : 0);      // a trigger pressed in counts as a button
            int pressed = buttons & ~prev, released = prev & ~buttons;
            prev = buttons;

            if (hub.Learning)
            {
                if (hub.Learned == 0)
                    foreach (int input in Btn.Digital) if ((pressed & input) != 0) { hub.Learned = input; break; }
                return;
            }

            foreach (int input in Btn.Deck)
            {
                if ((released & input) == 0) continue;
                int[] h;
                if (held.TryGetValue(input, out h)) { hub.Off(h[0], h[1]); held.Remove(input); }
                if (repeatInput == input) repeatInput = 0;
            }
            // Releases come first, whatever else this update does.
            ContinueScript(now);

            int claim = Keymap.InputFor(Ctx.Global, "@claim");
            if ((pressed & claim) != 0 && now - connectedAt >= 1000) guideAt = now;
            if ((released & claim) != 0)           // short press only: a long one powers the pad off
            {
                if (guideAt != 0 && now - guideAt < 1000) hub.Claim(this);
                guideAt = 0;
                return;
            }
            if (Side == Side.None) return;

            if ((pressed & Keymap.InputFor(Ctx.Global, "@browser")) != 0) { hub.ToggleBrowser(this); hub.Focus(Deck); return; }
            int top = Keymap.InputFor(Ctx.Global, "@top"), bottom = Keymap.InputFor(Ctx.Global, "@bottom");
            if ((pressed & (top | bottom)) != 0) { SelectDeck(pressed, p.Buttons, top, bottom); return; }
            if ((pressed & ~claim) != 0) hub.Focus(Deck);

            if (hub.Browsing) Browse(p, pressed, now, lt && !wasLt, rt && !wasRt);
            else Play(p, pressed, now);
        }

        void SelectDeck(int pressed, int down, int top, int bottom)
        {
            int both = top | bottom;
            if (!hub.ShareAvailable && (down & both) == both)
            {
                if ((pressed & both) != both)
                {
                    SetDeck(deckBeforeChord);
                    if (movedWith != null) movedWith.FollowRow((pressed & bottom) != 0);   // the second press names the old row
                    movedWith = null;
                    if (hub.Shown != pairBeforeChord) hub.ShowPair(pairBeforeChord);
                }
                hub.ToggleBrowser(this);
                hub.Focus(Deck);
                return;
            }
            deckBeforeChord = Deck;
            pairBeforeChord = hub.Shown;
            movedWith = null;
            bool second = (pressed & bottom) != 0;
            if (hub.TwoPads)     // each pad keeps its side: View = top decks (A and B), Menu = bottom (C and D), for both pads
            {
                SetDeck((Deck & 1) + (second ? 2 : 0));
                foreach (var p in hub.Pads)
                    if (p != this && p.Side != Side.None && p.FollowRow(second)) movedWith = p;
            }
            else                 // one pad on its own: View = A, Menu = B, with LB held C and D
                SetDeck((second ? 1 : 0) + ((down & Btn.LB) != 0 ? 2 : 0));
            hub.Buzz(this, hub.TwoPads ? (Bottom ? 2 : 1) : Deck + 1, false);
            hub.Log("Pad -> deck " + "ABCD"[Deck]);
            hub.Focus(Deck);
            hub.ShowPair(Deck >> 1);
        }

        // The other pad chose a row and this one goes along. What this pad holds (a cue, flux) stays on the old deck
        // until its button comes up, so the other pad cannot cut it off. False: already there.
        bool FollowRow(bool bottom)
        {
            if (Bottom == bottom) return false;
            ModeChanged();
            Bottom = bottom;
            hub.Log("Other pad -> deck " + "ABCD"[Deck]);
            return true;
        }

        // Whatever is held is let go on the old deck before the pad moves.
        void SetDeck(int deck)
        {
            if (deck == Deck) return;
            ReleaseAll();
            Side = (deck & 1) != 0 ? Side.Right : Side.Left;
            Bottom = (deck & 2) != 0;
            hub.Remember(this);
        }

        void Play(PadInput p, int pressed, long now)
        {
            bool shift = (p.Buttons & Btn.LB) != 0;
            foreach (int input in Btn.Deck)
            {
                if ((pressed & input) == 0) continue;
                var b = (shift ? Keymap.Find(Ctx.Shift, input) : null) ?? Keymap.Find(Ctx.Deck, input);
                if (b == null || b.Action == "@shift") continue;
                hub.SyncByDefault(Deck);
                Run(b, input, now);
            }
            HoldTempo(now);
            Flick(p);
        }

        // One beat per flick of the stick: Sync matches beats, not bars, so it can land a beat out.
        void Flick(PadInput p)
        {
            double x = p.LX / 32768.0, y = p.LY / 32768.0;
            if (Math.Abs(x) < FlickRest) { flickArmed = true; return; }
            if (!flickArmed || Math.Abs(x) < FlickOn || Math.Abs(x) <= Math.Abs(y)) return;
            flickArmed = false;
            var a = Actions.Get(x > 0 ? "jumpFwd1" : "jumpBack1");
            foreach (var h in held.Values)
                if (h[0] == Channel(a) && h[1] == a.Note) return;    // the d-pad is holding that same jump
            hub.Focus(Deck);
            Tap(a.Key);
        }

        void Browse(PadInput p, int pressed, long now, bool ltPressed, bool rtPressed)
        {
            foreach (int input in Btn.Digital)
            {
                if ((pressed & input) == 0) continue;
                var b = ((p.Buttons & Btn.LB) != 0 ? Keymap.Find(Ctx.BrowserShift, input) : null) ?? Keymap.Find(Ctx.Browser, input);
                if (b != null) Run(b, input, now);
                if (!hub.Browsing) return;                  // A loaded a track and left the browser
            }
            if (ltPressed) StartRepeat(Btn.LT, now);
            if (rtPressed) StartRepeat(Btn.RT, now);
            if ((repeatInput == Btn.LT && !lt) || (repeatInput == Btn.RT && !rt)) repeatInput = 0;
            if (repeatInput != 0 && now >= repeatAt)
            {
                Scroll(repeatInput);
                repeatAt = now + Math.Max(30, 90 - (now - repeatSince) / 35);
            }

            double x = p.LX / 32768.0, y = p.LY / 32768.0;
            int s = stick.Step(Math.Abs(y) > Math.Abs(x) ? y : 0, now);
            if (s != 0) Tap(s > 0 ? (hub.TreeFocus ? "treeUp" : "trackUp") : (hub.TreeFocus ? "treeDown" : "trackDown"));
        }

        void Run(Bind b, int input, long now)
        {
            switch (b.Action)
            {
                case "@shift": break;
                case "@cuePlay": CuePlay(now); break;
                case "@loop": ToggleLoop(now); break;
                case "@sync": Tap("syncOn"); Press(input, "phaseSync"); break;
                case "@loopBack": MoveLoop(input, "shiftLoopBack"); break;
                case "@loopFwd": MoveLoop(input, "shiftLoopFwd"); break;
                case "hotcue1": case "hotcue3": case "hotcue4": HotcuePlay(b.Action, now); break;
                case "@load": Load(Deck); break;
                case "@loadOther": Load(Deck ^ 1); break;       // same row, other side
                case "@preview": hub.TogglePreview(); break;
                case "@tempoDown": case "@tempoUp": StartTempo(input, now); break;
                case "@pane": SetTreeFocus(!hub.TreeFocus); break;
                case "@folders": if (hub.TreeFocus) Press(input, "folderUp"); else SetTreeFocus(true); break;
                case "@scrollUp": case "@scrollDown": StartRepeat(input, now); break;
                default: Press(input, b.Action); break;
            }
        }

        // The mode and size are sent every time: Traktor's Move panel or another controller may have changed them.
        void MoveLoop(int input, string step)
        {
            Tap("moveModeLoop");
            Tap("moveSizeLoop");
            Press(input, step);
        }

        // The clock's tempo only moves the decks while the clock is tempo master, and with AUTO on Traktor gives that
        // to a deck. So take it first, every time: Traktor does not say who has it. The clock keeps it afterwards.
        void StartTempo(int input, long now)
        {
            Tap("autoMasterOff");
            Tap("clockMaster");
            hub.TempoBy = this;
            repeatInput = input;
            repeatSince = now;
            repeatAt = now + 350;
            TempoStep(input);
        }

        void TempoStep(int input) { Tap(input == Keymap.InputFor(Ctx.Deck, "@tempoUp") ? "tempoUp" : "tempoDown"); }

        const int TempoBurst = 16;    // steps sent per repeat while held; a tap stays one step, for fine control

        // While held: 10 repeats a second, rising to 30 over three seconds, each of TempoBurst steps.
        // One pad at a time, the last one to press.
        void HoldTempo(long now)
        {
            if (repeatInput == 0 || now < repeatAt) return;
            if (hub.TempoBy != this) { repeatInput = 0; return; }
            for (int i = 0; i < TempoBurst; i++) TempoStep(repeatInput);
            repeatAt = now + Math.Max(33, 100 - (now - repeatSince) / 45);
        }

        void SetTreeFocus(bool tree)
        {
            hub.TreeFocus = tree;
            hub.Log("Up/down now moves the " + (tree ? "folder tree" : "track list"));
        }

        void Load(int deck)
        {
            int ch = Actions.FirstDeckChannel + deck, note = Actions.Get("load").Note;
            hub.On(ch, note);
            hub.Off(ch, note);
            hub.Loaded(deck);
            hub.SetBrowsing(false, this);
        }

        void StartRepeat(int input, long now)
        {
            repeatInput = input;
            repeatSince = now;
            repeatAt = now + 350;
            Scroll(input);
        }

        void Scroll(int input)
        {
            var b = Keymap.Find(Ctx.Browser, input);
            if (b == null) return;
            if (b.Action == "@scrollUp") Tap(hub.TreeFocus ? "treeUp" : "trackUp");
            else if (b.Action == "@scrollDown") Tap(hub.TreeFocus ? "treeDown" : "trackDown");
            else if (b.Action == "@pageUp") Tap("pageUp");
            else if (b.Action == "@pageDown") Tap("pageDown");
        }
    }
}
