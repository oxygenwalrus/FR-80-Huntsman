using System;
using System.Text;

namespace NukeOps.NX
{
    // The ARGUS task wheel and the visor's attention budget, with no Unity types (tools/tests/test_argus_wheel.py).

    /// <summary>Wheel sectors, clockwise from the top.</summary>
    internal enum WheelItem : byte { LockThreat, ContactMode, BestWeapon, Home, Status, Visor, ClearLocks, Focus }

    internal enum WheelEvent : byte { None, Tap, Open, Release }

    /// <summary>One button: a tap (released before the hold time) accepts the suggestion, a hold opens the wheel.</summary>
    internal struct HoldTap
    {
        float since;
        bool down;
        internal bool Open { get; private set; }

        internal WheelEvent Update(bool held, float now, float holdSeconds)
        {
            if (held)
            {
                if (!down) { down = true; since = now; return WheelEvent.None; }
                if (!Open && now - since >= holdSeconds) { Open = true; return WheelEvent.Open; }
                return WheelEvent.None;
            }
            if (!down) return WheelEvent.None;
            down = false;
            if (Open) { Open = false; return WheelEvent.Release; }
            return WheelEvent.Tap;
        }

        internal void Reset()
        {
            down = false;
            Open = false;
        }
    }

    internal enum Suggestion : byte { None, LockThreat, BestWeapon }

    internal static class ArgusWheelRules
    {
        // Keep the original IDs and report/route implementations for the voice archive.
        // Only these tasks are selectable. Flight and display pages still have eight sectors.
        // Clockwise from the top. The visor switch is in the game's radial menu, not here: it is not a fight task.
        internal static readonly WheelItem[] Tasks = {
            WheelItem.BestWeapon, WheelItem.LockThreat, WheelItem.Focus, WheelItem.ContactMode, WheelItem.ClearLocks
        };
        internal const int Count = 8;
        internal static readonly string[] Names =
        {
            "LOCK THREAT", "VIEW", "BEST WEAPON", "TAKE ME HOME", "STATUS", "VISOR ON/OFF", "CLEAR LOCKS", "HIGHLIGHT RADAR"
        };

        /// <summary>How long the last highlighted task stays chosen after the stick springs back to the middle: letting go of the
        /// stick and the button together must still count. Resting in the middle for longer cancels.</summary>
        internal const float Linger = 0.5f;
        internal static bool Dropped(float now, float centredSince) => now - centredSince > Linger;

        /// <summary>One control for what the visor and the cockpit pages are about: everything (the automatic state), aircraft
        /// only, ground and ships only, or the landing page.</summary>
        internal enum View : byte { All, Air, Ground, Landing }
        internal static View Next(View view) => (View)(((int)view + 1) % 4);
        internal static string ViewWord(View view) => view == View.Air ? "AIR ONLY" : view == View.Ground ? "GROUND ONLY"
            : view == View.Landing ? "LANDING" : "ALL";

        /// <summary>The sector pointed at (x right, y up), or -1 inside the dead zone.</summary>
        internal static int Sector(float x, float y, float deadZone, int count = Count)
        {
            if (count <= 0 || x * x + y * y <= deadZone * deadZone) return -1;
            double each = 360.0 / count;
            double angle = (Math.Atan2(x, y) * 180 / Math.PI + each * 0.5 + 360) % 360;
            return Math.Min(count - 1, (int)(angle / each));
        }

        /// <summary>A button step round the wheel; from no selection the first step lands on the top or the bottom.</summary>
        internal static int Step(int selected, int delta, int count = Count)
        {
            if (selected < 0) return delta >= 0 ? 0 : count - 1;
            return ((selected + delta) % count + count) % count;
        }

        internal static Suggestion Suggest(bool threatFiring, bool weaponMismatch)
        {
            if (threatFiring) return Suggestion.LockThreat;
            if (weaponMismatch) return Suggestion.BestWeapon;
            return Suggestion.None;
        }

        internal static string Word(Suggestion suggestion)
        {
            switch (suggestion)
            {
                case Suggestion.LockThreat: return "LOCK THREAT";
                case Suggestion.BestWeapon: return "BEST WEAPON";
                default: return "NO SUGGESTION";
            }
        }

        internal enum Contacts { All, Air, Surface }

        internal static bool Visible(Contacts mode, bool air, bool surface, bool priority) =>
            priority || mode == Contacts.All || (mode == Contacts.Air ? air : surface);

        /// <summary>The status report: fuel, damage, stores, laser. Short lines, no sentences.</summary>
        internal static string Status(float fuelKg, float capacityKg, bool bingo, string damage, int partsLost,
            string[] stores, int[] rounds, int storeCount, string hades)
        {
            var text = new StringBuilder(160);
            text.Append("FUEL ").Append(Math.Max(0, (int)Math.Round(fuelKg / 10f) * 10)).Append("KG");
            if (capacityKg > 0) text.Append("  ").Append(Math.Max(0, Math.Min(100, (int)Math.Round(100f * fuelKg / capacityKg)))).Append('%');
            if (bingo) text.Append("  BINGO");
            text.Append('\n');
            if (damage != null) text.Append(damage);
            else if (partsLost > 0) text.Append(partsLost).Append(partsLost == 1 ? " PART LOST" : " PARTS LOST");
            else text.Append("NO DAMAGE");
            for (int i = 0; i < storeCount; i++) text.Append('\n').Append(stores[i]).Append("  ").Append(rounds[i]);
            if (storeCount == 0) text.Append("\nNO STORES");
            if (hades != null) text.Append('\n').Append(hades);
            return text.ToString();
        }
    }

    internal enum VisorPhase : byte { Cruise, Engage, Defend }

    /// <summary>
    /// What the visor may show at once. Defend (ground, a close missile, a saturated or masked laser) shows only the defence
    /// cues; Engage (a target locked) drops the last-known ghosts and SAM domes; Cruise shows the rest. Defend is held for a
    /// few seconds after the danger clears so cues do not flicker back.
    /// </summary>
    internal struct VisorAttention
    {
        internal const float MissileSeconds = 15f, HoldSeconds = 2.5f;
        float until;

        internal VisorPhase Update(bool pullUp, float missileTimeToGo, bool laserInTrouble, bool locked, float now)
        {
            if (pullUp || missileTimeToGo < MissileSeconds || laserInTrouble) until = now + HoldSeconds;
            if (now < until) return VisorPhase.Defend;
            return locked ? VisorPhase.Engage : VisorPhase.Cruise;
        }

        internal void Reset() => until = 0f;
    }
}
