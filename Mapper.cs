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
        public Mapper BrowserOwner { get; private set; }
        public bool ShareAvailable;          // false: View+Menu together stands in for Share
        public bool Previewing { get; private set; }
        // Set once two pads have been connected together, and kept: a pad going to sleep
        // must not change what View and Menu do on the other one.
        public bool TwoPads { get; private set; }

        readonly Dictionary<string, Mapper> parked = new Dictionary<string, Mapper>();
        readonly int[] jump = { 2, 2, 2, 2 };                            // per deck, index into Actions.JumpSizes
        readonly bool[] looped = new bool[4];                            // per deck, what Y last asked for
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
        public Mapper Connect() { var m = new Mapper(this); Pads.Add(m); if (Pads.Count > 1) TwoPads = true; return m; }

        public void Disconnect(Mapper m)
        {
            if (BrowserOwner == m) SetOwner(null);
            m.ReleaseAll();
            Pads.Remove(m);
            if (m.Id != null) parked[m.Id] = m;
        }

        // The physical pad behind a connection is now known. Returns the mapper to use from now on.
        public Mapper Identify(Mapper m, string id)
        {
            Mapper old;
            if (parked.TryGetValue(id, out old))
            {
                parked.Remove(id);
                if (BrowserOwner == m) SetOwner(null);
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
            if (BrowserOwner != null && (BrowserOwner == m || BrowserOwner == other)) SetOwner(null);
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
        public void ToggleBrowser(Mapper m) { SetOwner(BrowserOwner == m ? null : m); }

        public void SetOwner(Mapper next)
        {
            var was = BrowserOwner;
            if (next == was) return;
            if (was != null) was.ReleaseAll();
            if (next != null) { next.ReleaseAll(); next.TreeFocus = false; }
            BrowserOwner = next;
            StopPreview();
            if (was == null) Tap("maximize");
            else if (next == null) Tap("restore");
            Log("Browser: " + (next == null ? "closed" : next.Side + " pad"));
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

        public int JumpSize(int deck) { return Actions.JumpSizes[jump[deck]]; }

        public void Resize(int deck, int delta)
        {
            jump[deck] = Math.Max(0, Math.Min(Actions.JumpSizes.Length - 1, jump[deck] + delta));
            Log("Deck " + "ABCD"[deck] + " beat jump: " + JumpSize(deck));
        }

        // Traktor does not say whether a deck is looping, so this remembers what was last asked for.
        public string NextLoop(int deck)
        {
            looped[deck] = !looped[deck];
            return looped[deck] ? "loopSet" : "loopOff";
        }

        void SyncOn(int deck)
        {
            int ch = Actions.FirstDeckChannel + deck, note = Actions.Get("syncOn").Note;
            On(ch, note);
            Off(ch, note);
        }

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
            SetOwner(null);
            ReleaseAll();
            focus = -1;
            // Clear anything an earlier crash may have left held.
            for (int d = 0; d < 4; d++)
                foreach (var k in new[] { "cue", "flux" }) Off(Actions.FirstDeckChannel + d, Actions.Get(k).Note);
            foreach (var k in new[] { "fxOn1", "fxOn2" }) Off(Actions.GlobalChannel, Actions.Get(k).Note);
        }
    }

    // One physical pad.
    class Mapper
    {
        const int TriggerRest = 15, TriggerOn = 25;

        readonly Hub hub;
        public string Id;
        public Side Side;
        public bool Bottom, TreeFocus;

        int prev;
        bool lt, rt, primed;
        long connectedAt, guideAt;
        int deckBeforeChord;
        readonly Dictionary<int, int[]> held = new Dictionary<int, int[]>();   // input -> channel, note

        bool fxEngaged, fxWait;
        int fxDeckChannel, fxAssignNote, fxUnitNote, fxCc, fxValue;

        readonly Axis stick = new Axis(5, 30);
        const double FlickOn = 0.7, FlickRest = 0.35;   // a firm push, so a bumped stick does not jump the track
        bool flickArmed;              // the stick has been back in the middle
        int repeatInput;
        long repeatAt, repeatSince;

        public Mapper(Hub hub) { this.hub = hub; }

        public int Deck { get { return (Side == Side.Right ? 1 : 0) + (Bottom ? 2 : 0); } }
        public bool Browsing { get { return hub.BrowserOwner == this; } }

        int Channel(Act a) { return a.Global ? Actions.GlobalChannel : Actions.FirstDeckChannel + Deck; }

        void Tap(string key)
        {
            var a = Actions.Get(key);
            hub.On(Channel(a), a.Note);
            hub.Off(Channel(a), a.Note);
        }

        void Press(int input, string key)
        {
            var a = Actions.Get(key);
            int ch = Channel(a);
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

        // Every note goes off on the channel it went on, whatever the pad is pointing at now.
        public void ReleaseAll()
        {
            foreach (var h in held.Values) hub.Off(h[0], h[1]);
            held.Clear();
            CancelScript();
            FxRelease();
            fxWait = true;
            repeatInput = 0;
            stick.Disarm();
            flickArmed = false;
        }

        public void Rearm() { primed = false; }      // after a reconnect

        public void Update(PadInput p, long now)
        {
            bool wasLt = lt, wasRt = rt;
            lt = lt ? p.LT > 60 : p.LT > 128;
            rt = rt ? p.RT > 60 : p.RT > 128;

            if (!primed)      // ignore whatever is already held, e.g. the button that woke the pad
            {
                prev = p.Buttons; wasLt = lt; wasRt = rt; primed = true;
                connectedAt = now; guideAt = 0;
                fxWait = Math.Max(p.LT, p.RT) > TriggerRest;
            }
            int pressed = p.Buttons & ~prev, released = prev & ~p.Buttons;
            prev = p.Buttons;

            foreach (int input in Btn.Digital)
            {
                if ((released & input) == 0) continue;
                int[] h;
                if (held.TryGetValue(input, out h)) { hub.Off(h[0], h[1]); held.Remove(input); }
                if (repeatInput == input) repeatInput = 0;
            }
            // Releases come first, whatever else this update does. (Engaging happens in Play.)
            if (fxEngaged && FxLevel(p) < TriggerRest) FxRelease();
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

            if (Browsing) Browse(p, pressed, now, lt && !wasLt, rt && !wasRt);
            else Play(p, pressed, now);
        }

        void SelectDeck(int pressed, int down, int top, int bottom)
        {
            int both = top | bottom;
            if (!hub.ShareAvailable && (down & both) == both)
            {
                if ((pressed & both) != both) SetDeck(deckBeforeChord);
                hub.ToggleBrowser(this);
                hub.Focus(Deck);
                return;
            }
            deckBeforeChord = Deck;
            bool second = (pressed & bottom) != 0;
            if (hub.TwoPads)     // each pad keeps its side: View = top deck, Menu = bottom
                SetDeck((Deck & 1) + (second ? 2 : 0));
            else                 // one pad on its own: View = A, Menu = B, with LB held C and D
                SetDeck((second ? 1 : 0) + ((down & Btn.LB) != 0 ? 2 : 0));
            hub.Buzz(this, hub.TwoPads ? (Bottom ? 2 : 1) : Deck + 1, false);
            hub.Log("Pad -> deck " + "ABCD"[Deck]);
            hub.Focus(Deck);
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
            foreach (int input in Btn.Digital)
            {
                if ((pressed & input) == 0) continue;
                var b = (shift ? Keymap.Find(Ctx.Shift, input) : null) ?? Keymap.Find(Ctx.Deck, input);
                if (b == null || b.Action == "@shift") continue;
                hub.SyncByDefault(Deck);
                Run(b, input, now);
            }
            Fx(p);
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
                if (!Browsing) return;                  // A loaded a track and left the browser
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
            if (s != 0) Tap(s > 0 ? (TreeFocus ? "treeUp" : "trackUp") : (TreeFocus ? "treeDown" : "trackDown"));
        }

        void Run(Bind b, int input, long now)
        {
            switch (b.Action)
            {
                case "@shift": case "@fx": break;
                case "@jumpBack": Press(input, "jumpBack" + hub.JumpSize(Deck)); break;
                case "@jumpFwd": Press(input, "jumpFwd" + hub.JumpSize(Deck)); break;
                case "@sizeDown": hub.Resize(Deck, -1); break;
                case "@sizeUp": hub.Resize(Deck, 1); break;
                case "@cuePlay": CuePlay(now); break;
                case "@loop": Press(input, hub.NextLoop(Deck)); break;
                case "@sync": Tap("syncOn"); Press(input, "phaseSync"); break;
                case "hotcue1": case "hotcue3": case "hotcue4": HotcuePlay(b.Action, now); break;
                case "@load": Load(Deck); break;
                case "@loadOther": Load(Deck ^ 1); break;       // same row, other side
                case "@preview": hub.TogglePreview(); break;
                case "@pane": TreeFocus = !TreeFocus; hub.Log("Up/down now moves the " + (TreeFocus ? "folder tree" : "track list")); break;
                case "@scrollUp": case "@scrollDown": StartRepeat(input, now); break;
                default: Press(input, b.Action); break;
            }
        }

        void Load(int deck)
        {
            int ch = Actions.FirstDeckChannel + deck, note = Actions.Get("load").Note;
            hub.On(ch, note);
            hub.Off(ch, note);
            hub.Loaded(deck);
            hub.SetOwner(null);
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
            if (b.Action == "@scrollUp") Tap(TreeFocus ? "treeUp" : "trackUp");
            else if (b.Action == "@scrollDown") Tap(TreeFocus ? "treeDown" : "trackDown");
            else if (b.Action == "@pageUp") Tap("pageUp");
            else if (b.Action == "@pageDown") Tap("pageDown");
        }

        // Pressure of whichever triggers the keymap gives to FX.
        static int FxLevel(PadInput p)
        {
            var l = Keymap.Find(Ctx.Deck, Btn.LT);
            var r = Keymap.Find(Ctx.Deck, Btn.RT);
            return Math.Max(l != null && l.Action == "@fx" ? p.LT : 0, r != null && r.Action == "@fx" ? p.RT : 0);
        }

        void Fx(PadInput p)
        {
            int level = FxLevel(p);
            if (fxWait) { if (level <= TriggerRest) fxWait = false; return; }
            int value = Math.Max(0, (level - TriggerRest) * 127 / (255 - TriggerRest));
            if (!fxEngaged)
            {
                if (level <= TriggerOn) return;
                int unit = Side == Side.Left ? 1 : 2;
                fxDeckChannel = Actions.FirstDeckChannel + Deck;
                fxAssignNote = Actions.Get("fxAssign" + unit).Note;
                fxUnitNote = Actions.Get("fxOn" + unit).Note;
                fxCc = Actions.Get("fxMix" + unit).Note;
                fxValue = value;
                hub.Focus(Deck);
                hub.Cc(Actions.GlobalChannel, fxCc, value);
                hub.On(fxDeckChannel, fxAssignNote);
                hub.On(Actions.GlobalChannel, fxUnitNote);
                fxEngaged = true;
            }
            else if (value != fxValue)
            {
                fxValue = value;
                hub.Cc(Actions.GlobalChannel, fxCc, value);
            }
        }

        void FxRelease()
        {
            if (!fxEngaged) return;
            hub.Off(Actions.GlobalChannel, fxUnitNote);
            hub.Off(fxDeckChannel, fxAssignNote);
            hub.Cc(Actions.GlobalChannel, fxCc, 0);
            fxEngaged = false;
        }
    }
}
