using HarmonyLib;
using UnityEngine;

namespace NukeOps.NX
{
    // Can this radar missile see us, and what would stop it? The game's own return formula (RadarParams.GetSignalStrength with
    // the seeker's clutter terms) asked for now, with the jammer, on the beam and down low. The point it looks from is the game's
    // evasion point: the missile itself for an active seeker, the launcher's radar for a semi-active one.
    internal struct RadarPicture
    {
        internal Missile Missile;
        internal Vector3 Source;          // floating-origin independent
        internal NotchAdvice Advice;
        internal bool Jammer;             // a radar jammer is fitted
        internal bool Valid => Advice != NotchAdvice.None;
    }

    internal static class ArgusRadar
    {
        const float LowHeight = 60f;
        static AccessTools.FieldRef<SARHSeeker, RadarParams> semiActive;
        static bool noSemiActive;

        static bool Params(Missile missile, out RadarParams radar)
        {
            radar = default;
            var active = missile.GetComponent<ARHSeeker>();
            if (active != null) radar = active.GetRadarParams();
            else
            {
                var semi = missile.GetComponent<SARHSeeker>();
                if (semi == null || noSemiActive) return false;
                try
                {
                    if (semiActive == null) semiActive = AccessTools.FieldRefAccess<SARHSeeker, RadarParams>("radarParams");
                    radar = semiActive(semi);
                }
                catch (System.Exception e) { noSemiActive = true; Plugin.Log.LogWarning("ARGUS: semi-active radar numbers unavailable: " + e.Message); return false; }
            }
            return radar.maxRange > 0f;
        }

        // The seeker's clutter: looking down on us adds ground return, and so does being low.
        static float Clutter(float distance, float sourceHeight, float height, float radarAlt, float size, float flat)
        {
            float clutter = 0f, horizon = Mathf.Sqrt(12742000f * Mathf.Max(0f, sourceHeight));
            float above = Mathf.Max(1f, radarAlt);
            if (flat < horizon && height < sourceHeight * (1f - flat / horizon))
                clutter += Mathf.Min(distance, 1000f) / (distance * above / (sourceHeight - height));
            return clutter + size * size * 2f / (above * above);
        }

        internal static bool Read(Aircraft aircraft, Missile missile, float jam, out RadarPicture picture)
        {
            picture = default;
            if (aircraft == null || aircraft.rb == null || missile == null || !Params(missile, out var radar)) return false;
            var source = missile.GetEvasionPoint().AsVector3();
            var own = aircraft.GlobalPosition().AsVector3();
            var delta = own - source;
            float distance = delta.magnitude;
            if (distance <= 1f) return false;
            var direction = delta / distance;
            float flat = new Vector2(delta.x, delta.z).magnitude;
            float ecm = aircraft.GetECMIntensity(), jammed = Mathf.Max(ecm, jam);
            float clean = Mathf.Max(0f, ecm - jam);                    // our own jamming taken out, so it can be let go
            float clutter = Clutter(distance, source.y, own.y, aircraft.radarAlt, aircraft.maxRadius, flat);
            bool Lost(Rigidbody body, float noise, float ground) =>
                radar.GetSignalStrength(direction, distance, body, aircraft.RCS, ground, noise) < radar.minSignal;
            bool lower = aircraft.radarAlt > LowHeight * 1.5f;
            float low = lower ? Clutter(distance, source.y, own.y - (aircraft.radarAlt - LowHeight), LowHeight, aircraft.maxRadius, flat) : clutter;
            bool hidden = Lost(aircraft.rb, ecm, clutter);
            picture.Missile = missile;
            picture.Source = source;
            picture.Jammer = jam > 0f;
            picture.Advice = TalosRules.Advise(hidden, jam > 0f && Lost(aircraft.rb, jammed, clutter), Lost(null, clean, clutter),
                jam > 0f && Lost(null, jammed, clutter), lower && Lost(null, jammed, low));
            return true;
        }

        /// <summary>For the automatic jammer: unseen even without it, or the jammer is what hides us.</summary>
        internal static void Jamming(Aircraft aircraft, Missile missile, float jam, out bool hiddenWithout, out bool jamHides)
        {
            hiddenWithout = jamHides = false;
            if (jam <= 0f || !Read(aircraft, missile, jam, out _) || !Params(missile, out var radar)) return;
            var source = missile.GetEvasionPoint().AsVector3();
            var own = aircraft.GlobalPosition().AsVector3();
            var delta = own - source;
            float distance = delta.magnitude, flat = new Vector2(delta.x, delta.z).magnitude;
            float clutter = Clutter(distance, source.y, own.y, aircraft.radarAlt, aircraft.maxRadius, flat);
            float clean = Mathf.Max(0f, aircraft.GetECMIntensity() - jam);
            hiddenWithout = radar.GetSignalStrength(delta / distance, distance, aircraft.rb, aircraft.RCS, clutter, clean) < radar.minSignal;
            jamHides = !hiddenWithout
                && radar.GetSignalStrength(delta / distance, distance, aircraft.rb, aircraft.RCS, clutter, clean + jam) < radar.minSignal;
        }
    }
}
