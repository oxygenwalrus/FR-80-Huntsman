using System;

namespace NukeOps.NX
{
    // What ARGUS uses by itself and when (option "Automatic flares and jammer", ArgusAutoCm.cs). The timing is the FLARES / JAM
    // cue's own (ArgusGuides.MissileCue). tools/tests/test_argus_autocm.py compiles this file with ArgusGuides.cs.
    internal enum Decoy : byte { None, Flare, Jam }

    internal static class AutoCmRules
    {
        internal const float Burst = 0.25f, Rest = 1.25f, MinHeight = 5f, LaserHold = 1f;
        // Later than the cue: flares in the last seconds only, the jammer early only from the notch (our speed along the
        // missile's line of sight under NotchSpeed, where the game's radar loses its Doppler gain and jamming counts most).
        internal const float FlareTime = 4.5f, BeamFlareTime = 6f, JamTime = 6f, NotchJamTime = 20f, NotchSpeed = 70f;

        /// <summary>What a missile calls for, carried on to the end. onUs: the missile still points our way (not one a flare
        /// has already pulled off). seekerLit: its radar is on; an ARH still flying on datalink has nothing to jam.</summary>
        /// <summary>hidden: the radar cannot see us even without jamming, so the capacitor is kept for the laser. breaks: the
        /// jammer is what takes us out of its sight, so it starts as early as from the notch.</summary>
        internal static Decoy Due(string seeker, float timeToGo, bool onUs = true, bool seekerLit = true, bool notching = false,
            bool hidden = false, bool breaks = false)
        {
            if (float.IsNaN(timeToGo) || timeToGo < 0f) return Decoy.None;
            // Side-on, a flare leaves the line of sight fastest and pulls hardest, so it is worth starting earlier.
            if (seeker == "IR") return onUs && timeToGo <= (notching ? BeamFlareTime : FlareTime) ? Decoy.Flare : Decoy.None;
            if (seeker == "ARH" && !seekerLit) return Decoy.None;
            if (seeker != "ARH" && seeker != "SARH") return Decoy.None;
            if (hidden) return Decoy.None;
            return timeToGo <= (notching || breaks ? NotchJamTime : JamTime) ? Decoy.Jam : Decoy.None;
        }

        /// <summary>One button, one station: flares go out in bursts, the jammer is held the rest of the time. The laser comes
        /// first: while it needs the power, and for a moment after, no jamming (flares use none).</summary>
        internal struct Schedule
        {
            float burstUntil, nextBurst, laserUntil;

            internal Decoy Step(bool flare, bool jam, bool laser, float now)
            {
                if (laser) laserUntil = now + LaserHold;
                if (flare && now >= nextBurst)
                {
                    burstUntil = now + Burst;
                    nextBurst = burstUntil + Rest;
                }
                if (flare && now < burstUntil) return Decoy.Flare;
                return jam && now >= laserUntil ? Decoy.Jam : Decoy.None;
            }
        }

        /// <summary>The station the pilot gets when they cycle while ARGUS has another one borrowed: the one after their own.</summary>
        internal static int PilotNext(int asked, int borrowed, int pilots, int count) =>
            count > 0 && asked == (borrowed + 1) % count ? (pilots + 1) % count : asked;
    }
}
