using System;

namespace NukeOps.NX
{
    public enum TalosHadesStatus : byte { Off, Ready, Engaging, Masked, LowCap, Saturated }
    public enum ThreatStage : byte { None, Memory, Search, Track, Guide, Launch }
    /// <summary>Hidden now; the jammer alone hides us; turning to the beam does; beam and jammer; beam, jammer and going low;
    /// nothing hides us (notch and jam anyway).</summary>
    public enum NotchAdvice : byte { None, Hidden, Jam, Turn, TurnJam, Low, Exposed }

    internal static class TalosRules
    {
        internal static float ScoreThreat(ThreatStage stage, float distance, bool missile, float timeToGo, bool sam)
        {
            if (missile) return 1000f + 500f / (1f + timeToGo);
            return (int)stage * 100f + (sam && stage >= ThreatStage.Track ? 25f : 0f)
                + 20f / (1f + distance / 1000f);
        }

        internal static float TimeToGo(float distance, float closing) =>
            closing > 0f ? distance / closing : float.PositiveInfinity;

        internal const float SaturateWindow = 8f, NotchKeep = 30f, RollLeast = 1.5f;

        /// <summary>Off; Engaging while it burns (a running burn holds down to the hold charge); Saturated when it cannot start
        /// and a missile arrives inside SaturateWindow; LowCap; Masked; Ready. More missiles than the laser can take in turn is
        /// the defence ladder's call (Ladder.Saturated, applied in TalosBus.Defence).</summary>
        internal static TalosHadesStatus HadesStatus(bool on, bool charge, bool engaging, bool masked, float first)
        {
            if (!on) return TalosHadesStatus.Off;
            if (engaging) return TalosHadesStatus.Engaging;
            if (!charge) return first <= SaturateWindow ? TalosHadesStatus.Saturated : TalosHadesStatus.LowCap;
            return masked ? TalosHadesStatus.Masked : TalosHadesStatus.Ready;
        }

        // Signed roll (+ right) that turns the belly (-y) toward a missile at body-frame (x right, y up).
        // A right roll swings the belly to the left, so a missile on the right needs a left roll.
        internal static float UnmaskRoll(float x, float y) => (float)(-Math.Atan2(x, -y) * 180 / Math.PI);
        internal static float Heading(float degrees) => (degrees % 360f + 360f) % 360f;

        // ---- Radar missiles: what breaks the lock (from the game's own return formula, asked five ways) ----
        internal static NotchAdvice Advise(bool hidden, bool jamBreaks, bool beamBreaks, bool beamJamBreaks, bool lowBreaks) =>
            hidden ? NotchAdvice.Hidden : jamBreaks ? NotchAdvice.Jam : beamBreaks ? NotchAdvice.Turn
            : beamJamBreaks ? NotchAdvice.TurnJam : lowBreaks ? NotchAdvice.Low : NotchAdvice.Exposed;

        /// <summary>The beam heading to fly: the nearer side, but the side already shown (previous) is kept unless the other
        /// is NotchKeep degrees nearer, so a head-on shot does not flick the gates left and right.</summary>
        internal static float Notch(float bearing, float heading, out float left, out float right, float previous = float.NaN)
        {
            left = Heading(bearing - 90f);
            right = Heading(bearing + 90f);
            float l = Math.Abs(ArgusRules.RelativeHeading(left, heading)), r = Math.Abs(ArgusRules.RelativeHeading(right, heading));
            if (!float.IsNaN(previous))
            {
                bool wasLeft = Math.Abs(ArgusRules.RelativeHeading(left, previous)) <= Math.Abs(ArgusRules.RelativeHeading(right, previous));
                if (wasLeft ? l <= r + NotchKeep : r <= l + NotchKeep) return wasLeft ? left : right;
            }
            return l <= r ? left : right;
        }

        /// <summary>Quiet this icon for the highlighted radar? Only when the pilot asked for it: a radar highlighted by itself
        /// is marked and nothing else, so no contact fades or disappears unasked.</summary>
        internal static bool Suppress(bool protectedIcon, bool manual, bool groundOrFriendly, bool inCone) =>
            manual && !protectedIcon && (inCone || groundOrFriendly);

        internal static bool QuickDesignateAllowed(bool multiplayer, bool observed) => !multiplayer && observed;
    }

    internal struct IsolationHold
    {
        internal float Until { get; private set; }
        internal bool Manual { get; private set; }
        bool inhibited;

        internal void Toggle(bool active, bool candidate)
        {
            if (active) { Manual = false; Until = 0; inhibited = true; }
            else if (candidate) { Manual = true; inhibited = false; }
        }

        internal bool Update(bool auto, bool tracked, bool candidate, float now, float hold)
        {
            if (!tracked) inhibited = false;
            if (Manual && !candidate) Manual = false;
            if (Manual || (auto && tracked && !inhibited)) Until = now + hold;
            return !inhibited && (Manual || now < Until);
        }
    }
}
