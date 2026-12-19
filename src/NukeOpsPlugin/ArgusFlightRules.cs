namespace NukeOps.NX
{
    internal enum GearPosition : byte { Moving, Up, Down }
    public enum FlightNotice : byte { None, Full, Combat, GearUp, GearDown, HookUp, HookDown, HomeLost, HomeFound }

    // One short callout at a time. Discard superseded transitions instead of replaying stale advice.
    internal struct ArgusFlightRules
    {
        bool initialized, returning, home;
        bool? hook;
        GearPosition gear;
        ArgusMode mode;
        FlightNotice current;
        float until, routeCooldown;

        internal static bool Caution(FlightNotice cue) => cue == FlightNotice.HomeLost;

        // The cockpit warning slot shows ARGUS mode and route notices only: gear has its three lamps, the hook its strip chip.
        internal static bool OnCockpit(FlightNotice cue) => cue == FlightNotice.Full || cue == FlightNotice.Combat
            || cue == FlightNotice.HomeLost || cue == FlightNotice.HomeFound;

        internal static bool Fits(int occupied) => occupied >= 0 && occupied < 3;

        internal float Remaining(float now) => current == FlightNotice.None ? 0 :
            System.Math.Max(0, System.Math.Min(1, (until - now) / (Caution(current) ? 4f : 2f)));

        internal static bool CanShow(FlightNotice cue, ArgusState state)
        {
            if (cue == FlightNotice.None || state.Mode == ArgusMode.Standby || state.DamageText != null)
                return false;
            if (state.BannerSeverity == ArgusSeverity.Critical) return false;
            if (cue == FlightNotice.HomeLost) return state.RtbActive && !state.HasDestination;
            if (cue == FlightNotice.HomeFound) return state.RtbActive && state.HasDestination;
            return state.BannerText == null;
        }

        internal FlightNotice Step(ArgusMode nextMode, GearPosition position, bool? hookDown,
            bool rtb, bool hasBase, float now)
        {
            if (nextMode == ArgusMode.Standby)
            {
                this = default;
                return FlightNotice.None;
            }
            bool full = nextMode == ArgusMode.Full;
            bool changed = !initialized || mode != nextMode;
            bool hookChanged = hook != hookDown;
            bool newRoute = rtb && (!returning || hasBase != home);
            bool gearChanged = initialized && gear != position;
            if (changed || now >= until || (gearChanged && (current == FlightNotice.GearUp || current == FlightNotice.GearDown))
                || ((current == FlightNotice.HomeFound || current == FlightNotice.HomeLost) && (!rtb || newRoute))
                || (hookChanged && (current == FlightNotice.HookUp || current == FlightNotice.HookDown)))
                current = FlightNotice.None;

            FlightNotice next = FlightNotice.None;
            if (newRoute && !hasBase && now >= routeCooldown)
            {
                next = FlightNotice.HomeLost;
                routeCooldown = now + 6;
            }
            else if (!Caution(current))
            {
                if (changed) next = full ? FlightNotice.Full : FlightNotice.Combat;
                else if (full && newRoute && returning && hasBase) next = FlightNotice.HomeFound;
                else if (full && gearChanged && position != GearPosition.Moving)
                    next = position == GearPosition.Up ? FlightNotice.GearUp : FlightNotice.GearDown;
                else if (full && hookChanged && hook.HasValue && hookDown.HasValue)
                    next = hookDown.Value ? FlightNotice.HookDown : FlightNotice.HookUp;
            }
            if (next != FlightNotice.None)
            {
                current = next;
                until = now + (Caution(next) ? 4f : 2f);
            }
            mode = nextMode;
            initialized = true;
            gear = position;
            returning = rtb;
            home = hasBase;
            hook = hookDown;
            return current;
        }
    }
}
