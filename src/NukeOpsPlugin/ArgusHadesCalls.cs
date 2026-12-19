using System.Collections.Generic;
using UnityEngine;

namespace NukeOps.NX
{
    // What ARGUS says about the Hades laser (director 2026-12-14): the beam going onto a missile, a kill, no laser when one
    // is coming, low and ready, and the pulse laser recharged. It only reads what Hades does; it never changes it.
    internal sealed partial class ArgusAudio
    {
        Missile lased, laserKilled;
        float lasedAt = -100f, lasedRange, nextLaser;
        bool wasMasked, recharging;
        LaserCharge charge;

        void AdoptLaser()
        {
            lased = laserKilled = null;
            lasedAt = -100f;
            wasMasked = recharging = false;
            charge = default;
        }

#if NXF_HADES
        static HadesDefenceDriver Defence(Aircraft ac) =>
            ac != null && HadesDefence.ByAircraft.TryGetValue(ac, out var driver) ? driver : null;
#endif

        // Every frame: a missile the laser destroys is gone by the next one.
        void TrackLaser(Aircraft ac, float now)
        {
#if NXF_HADES
            var defence = Defence(ac);
            if (defence == null) return;
            // the kill first: the beam may already be on the next one
            if (!ReferenceEquals(lased, null) && (lased == null || lased.disabled))
            {
                if (ArgusAudioRules.LaserKilled(now - lasedAt, lasedRange) && ArgusOptions.Allows(Tone.LaserKill))
                {
                    laserKilled = lased;        // "Laser kill" says it; "Missile defeated" stays quiet for this one
                    Play(Tone.LaserKill, 0f, false);
                }
                lased = null;
            }
            var beam = defence.EngagedMissile;
            if (beam != null && !beam.disabled)
            {
                var delta = beam.transform.position - ac.transform.position;
                if (!ReferenceEquals(beam, lased))
                {
                    float pan = Pan(ArgusRules.RelativeHeading(TalosBus.Heading(delta), TalosBus.Heading(ac.transform.forward)));
                    Play(Tone.LaserBurn, pan, true);        // the tick is on its own channel: heard over any call
                    if (ArgusAudioRules.SayEngaging(now - lasedAt, wasMasked)) Play(Tone.LaserOn, pan, false);
                    wasMasked = false;
                    lased = beam;
                }
                lasedAt = now;
                lasedRange = delta.magnitude;
            }
            if (now < nextLaser) return;
            nextLaser = now + 0.2f;
            bool active = defence.ReadTelemetry(out _, out bool charged);
            var say = charge.Update(active, charged, defence.Recovering, beam != null, now);
            if (say.HasValue) Play(say.Value, 0f, false);
            bool was = recharging;
            recharging = defence.PulseRecharging(out bool selected);
            if (was && !recharging && selected) Play(Tone.PulseReady, 0f, true);
#endif
        }

        // More coming than the laser can stop, or it cannot fire at all.
        void Overwhelmed()
        {
            var call = Tone.Saturated;
#if NXF_HADES
            var defence = Defence(watched);
            if (defence != null && defence.EngagedMissile == null && defence.ReadTelemetry(out _, out bool charged) && !charged)
            {
                call = Tone.NoLaser;
                charge.Warned();            // so "Laser ready" follows
            }
#endif
            Play(call, 0f, false);
        }

        // The laser's part of the spoken status.
        void LaserStatus(Aircraft ac, List<float[]> parts)
        {
#if NXF_HADES
            var defence = Defence(ac);
            if (defence == null || !defence.Fitted) return;
            string word = !defence.ReadTelemetry(out _, out bool charged) ? "LaserOff"
                : charged || defence.EngagedMissile != null ? "LaserReady" : "LaserLow";
            parts.Add(Voice(word, out _));
#endif
        }
    }
}
