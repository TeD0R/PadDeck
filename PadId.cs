// Small pieces of pad handling that both builds and the self-test use.
using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;

namespace PadDeck
{
    // Share can arrive as a pulse of a few milliseconds, down and up again before the
    // main loop looks. So a press is remembered until it has been taken.
    class ShareLatch
    {
        bool shareDown, shareTapped;
        public void SetShare(bool down)
        {
            if (down && !shareDown) shareTapped = true;
            shareDown = down;
        }
        public bool TakeShare()
        {
            bool pressed = shareDown || shareTapped;
            shareTapped = false;
            return pressed;
        }
    }

    // Turns "buzz n times" into motor on/off changes over time.
    class Buzzer
    {
        int pulses, length;
        long at;
        bool motor;

        public void Start(int count, bool isLong, long now)
        {
            pulses = count; length = isLong ? 450 : 90; at = now; motor = false;
        }

        // True when the motor must change now: on (for `ms`) or off.
        public bool Tick(long now, out bool on, out int ms)
        {
            on = false; ms = length;
            if (now < at || (pulses == 0 && !motor)) return false;
            motor = !motor && pulses > 0;
            on = motor;
            at = now + (motor ? length : 130);
            if (!motor && pulses > 0) pulses--;
            return true;
        }
    }

    // Windows only in practice: XInput slots carry no identity, so they are matched to Raw Input devices.
    static class PadId
    {
        public const int MatchMask = Btn.A | Btn.B | Btn.X | Btn.Y | Btn.LB | Btn.RB | Btn.View | Btn.Menu | Btn.L3 | Btn.R3;

        // Stable per pad over Bluetooth (its address). Over USB it can depend on the port.
        public static string FromPath(string path)
        {
            string p = path.ToLowerInvariant();
            var m = Regex.Match(p, @"&([0-9a-f]{12})&ig_");
            if (m.Success) return m.Groups[1].Value;
            var parts = p.Split('#');
            return parts.Length > 2 ? "usb:" + parts[1] + ":" + parts[2] : p;
        }

        // Which unclaimed device is the pad in XInput slot `slot`?  slotButtons holds -1 for slots that
        // need no match. Returns an index into deviceButtons, or -1 if it can't be told yet.
        public static int Match(int slot, int[] slotButtons, IList<int> deviceButtons, bool allowByElimination)
        {
            int unknown = 0;
            foreach (int b in slotButtons) if (b >= 0) unknown++;
            if (allowByElimination && unknown == 1 && deviceButtons.Count == 1) return 0;
            int mine = slotButtons[slot] & MatchMask;
            if (mine == 0) return -1;
            for (int s = 0; s < slotButtons.Length; s++)
                if (s != slot && slotButtons[s] >= 0 && (slotButtons[s] & MatchMask) == mine) return -1;
            int found = -1;
            for (int d = 0; d < deviceButtons.Count; d++)
            {
                if (deviceButtons[d] != mine) continue;
                if (found >= 0) return -1;
                found = d;
            }
            return found;
        }
    }
}
