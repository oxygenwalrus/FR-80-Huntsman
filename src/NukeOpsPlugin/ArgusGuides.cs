using UnityEngine;

namespace NukeOps.NX
{
    // 3D guidance geometry for the visor, in scene coordinates (y up). Pure maths: ArgusHmd projects the points through the
    // head camera, so the cues sit in the world and move with the sky as the pilot turns, rolls or looks around.
    //  - Notch track: a row of gates along a level 4 G turn from the aircraft onto the notch heading, then straight along it.
    //  - Roll guide: the wing line to roll to before a break turn, a world-fixed bar ahead of the nose that the aircraft's own
    //    wing line meets as the pilot rolls.
    internal static class ArgusGuides
    {
        internal const int TrackGates = 7;
        internal const float GateHalfWidth = 62f, GateHeight = 60f, TurnG = 4f, GateBank = 15f;   // metres; centred on the path, the pilot flies through it; banked into the turn (deg)
        internal const float GuideAhead = 600f, WingInner = 0.04f, WingOuter = 0.12f;   // roll guide: metres ahead, wing bar span as a fraction of that

        /// <summary>Gate centres and headings along a level turn at TurnG from (origin, heading) onto notchDeg at the given
        /// speed; the first gate 1.5 s ahead, the last 2.4 s past the end of the turn.</summary>
        internal static int NotchTrack(Vector3 origin, float headingDeg, float notchDeg, float speed, Vector3[] centres, float[] headings, float[] banks = null)
        {
            float v = Mathf.Max(speed, 80f);
            float radius = v * v / (9.81f * Mathf.Sqrt(TurnG * TurnG - 1f));
            float delta = (((notchDeg - headingDeg + 540f) % 360f) - 180f) * Mathf.Deg2Rad;    // + = turn right
            float sign = delta < 0f ? -1f : 1f;
            float turn = Mathf.Abs(delta) * radius;                                             // length of the turn
            // Spread over the whole turn and 2.4 s of the straight beyond, at least 1.2 s apart, so the row always reaches the heading.
            float first = Mathf.Max(v * 1.5f, 300f);
            float step = Mathf.Max(Mathf.Max(v * 1.2f, 250f), (turn + v * 2.4f - first) / (TrackGates - 1));
            float h0 = headingDeg * Mathf.Deg2Rad;
            int n = Mathf.Min(TrackGates, Mathf.Min(centres.Length, headings.Length));
            for (int k = 0; k < n; k++)
            {
                float s = first + k * step;
                float h = h0 + sign * Mathf.Min(s, turn) / radius;
                // Arc: x = R/sign (cos h0 - cos h), z = R/sign (sin h - sin h0); then straight along the final heading.
                var p = radius / sign * new Vector2(Mathf.Cos(h0) - Mathf.Cos(h), Mathf.Sin(h) - Mathf.Sin(h0));
                if (s > turn) p += (s - turn) * new Vector2(Mathf.Sin(h), Mathf.Cos(h));
                centres[k] = origin + new Vector3(p.x, 0f, p.y);
                headings[k] = h * Mathf.Rad2Deg;
                // Leaning into the turn (+ = right wing down), levelling over 0.6 of a gap once the turn is done.
                if (banks != null && k < banks.Length)
                    banks[k] = turn <= 0f ? 0f : sign * GateBank * Mathf.Clamp01(1f - (s - turn) / (0.6f * step));
            }
            return n;
        }

        /// <summary>A gate's side and up half-vectors: heading's right and world up, banked about the path direction.</summary>
        internal static void GateAxes(float headingDeg, float bankDeg, out Vector3 side, out Vector3 up)
        {
            float h = headingDeg * Mathf.Deg2Rad;
            var along = new Vector3(Mathf.Sin(h), 0f, Mathf.Cos(h));
            side = Rotate(Right(headingDeg), along, -bankDeg) * GateHalfWidth;
            up = Rotate(Vector3.up, along, -bankDeg) * (GateHeight * 0.5f);
        }

        /// <summary>The horizontal right-hand direction for a compass heading.</summary>
        internal static Vector3 Right(float headingDeg)
        {
            float h = headingDeg * Mathf.Deg2Rad;
            return new Vector3(Mathf.Cos(h), 0f, -Mathf.Sin(h));
        }

        /// <summary>The wing line to roll to: the aircraft's right axis turned by unmaskRoll about its nose
        /// (positive = roll right, so the right wing goes down).</summary>
        internal static Vector3 TargetWing(Vector3 forward, Vector3 right, float unmaskRoll) =>
            Rotate(right, forward, -unmaskRoll);

        /// <summary>A point of the roll track: the leading wing tip (the one that goes down) part way through the roll.</summary>
        internal static Vector3 RollTrack(Vector3 forward, Vector3 right, float unmaskRoll, float t)
        {
            var tip = unmaskRoll >= 0f ? right : -right;
            return Rotate(tip, forward, -unmaskRoll * t);
        }

        // ---- One guide at a time (highest first): pull-up, missile break, Hades roll, notch window, landing tunnel. ----
        internal enum GuideKind { None, Landing, Notch, Roll, Break, PullUp }

        internal static GuideKind Pick(bool pullUp, bool breakTurn, bool roll, bool notch, bool landing) =>
            pullUp ? GuideKind.PullUp : breakTurn ? GuideKind.Break : roll ? GuideKind.Roll
            : notch ? GuideKind.Notch : landing ? GuideKind.Landing : GuideKind.None;

        // ---- Missile defence timing, from the game's seeker rules. IR seekers are dazzled by each flare that appears beside the
        // target (IRSeeker.OnTargetFlare), best with the flare off the missile's line of sight, so at the beam. ARH / SARH are
        // jammed: the radar jammer weakens our return (Aircraft.GetRadarReturn). No aircraft carries chaff. Last, a break turn
        // into the missile. ----
        internal enum DefenceCue { None, Flare, Jam, Break }
        internal const float BreakTime = 2.5f, FlareTime = 6f, JamTime = 10f, ClockFull = 20f;

        // Only what we have: flares with ammo, a radar jammer fitted. Not tied to the seeker's lock: jamming breaks the lock,
        // and it has to stay on after it does.
        internal static DefenceCue MissileCue(string seeker, float timeToGo, bool flares = true, bool jammer = true)
        {
            if (float.IsNaN(timeToGo) || float.IsInfinity(timeToGo) || timeToGo < 0f) return DefenceCue.None;
            if (timeToGo <= BreakTime) return DefenceCue.Break;
            if (seeker == "IR" && flares && timeToGo <= FlareTime) return DefenceCue.Flare;
            if ((seeker == "ARH" || seeker == "SARH") && jammer && timeToGo <= JamTime) return DefenceCue.Jam;
            return DefenceCue.None;
        }

        /// <summary>Closing clock: the share of a full ring left (full at ClockFull seconds or more).</summary>
        internal static float Clock(float timeToGo) => float.IsInfinity(timeToGo) || float.IsNaN(timeToGo) ? 1f : Mathf.Clamp01(timeToGo / ClockFull);

        /// <summary>Roll that puts the lift vector toward the missile (break into it): + = right. local = missile in the aircraft frame.</summary>
        internal static float BreakRoll(Vector3 local) => Mathf.Atan2(local.x, local.y) * Mathf.Rad2Deg;

        /// <summary>Bank angle from the aircraft axes: + = right wing down, +-180 inverted.</summary>
        internal static float Bank(Vector3 right, Vector3 up) => Mathf.Atan2(-right.y, up.y) * Mathf.Rad2Deg;

        // ---- Ground collision: the recovery the pilot would fly if he started after `delay` seconds: reaction, roll wings level at
        // RollRate, then a pull at PullFraction of the G limit until climbing ClimbOut degrees. ArgusHmd casts it against terrain
        // and water like the game's TerrainWarningSystem (statics layer, water plane), Clearance metres low. ----
        internal const float ReactionTime = 0.6f, RollRate = 180f, PullFraction = 0.8f, ClimbOut = 5f, Clearance = 40f, CautionLead = 2f;

        /// <summary>The pull the pilot can make now: 0.8 of the G limit, or less when slow, n = 0.8 (v / Vs)^2 with the stall speed
        /// taken from the approach speed (about 1.3 Vs, AircraftParameters.landingSpeed).</summary>
        internal static float PullG(float speed, float gLimit, float approachSpeed)
        {
            float limit = gLimit * PullFraction;
            if (approachSpeed > 0f)
            {
                float ratio = speed * 1.3f / approachSpeed;
                limit = Mathf.Min(limit, PullFraction * ratio * ratio);
            }
            return Mathf.Clamp(limit, 1.2f, 9f);
        }

        /// <summary>Height kept under the recovery path: half the height above the ground, 10 to 40 m, so level low flying
        /// stays quiet while a path into the ground still warns.</summary>
        internal static float ClearanceFor(float radarAlt) => Mathf.Clamp(radarAlt * 0.5f, 10f, Clearance);

        internal static int RecoveryPath(Vector3 origin, Vector3 velocity, float bankDeg, float pullG, float delay, Vector3[] points)
        {
            if (points.Length < 3) return 0;
            float v = Mathf.Max(velocity.magnitude, 30f);
            var dir = velocity.sqrMagnitude > 1f ? velocity / velocity.magnitude : Vector3.forward;
            float wait = delay + ReactionTime + Mathf.Abs(bankDeg) / RollRate;
            points[0] = origin;
            points[1] = origin + dir * (v * wait);
            float gamma = Mathf.Asin(Mathf.Clamp(dir.y, -1f, 1f));
            var flat = new Vector3(dir.x, 0f, dir.z);
            var h = flat.sqrMagnitude > 1e-6f ? flat.normalized : Vector3.forward;
            float n = Mathf.Clamp(pullG, 1.2f, 9f);
            float radius = v * v / (9.81f * n);
            float sweep = ClimbOut * Mathf.Deg2Rad - gamma;
            int count = points.Length;
            for (int i = 2; i < count; i++)
            {
                float t = (i - 1) / (float)(count - 2);
                if (sweep <= 0f) { points[i] = points[1] + dir * (v * t * 2f); continue; }   // already climbing: two more seconds straight
                float g = gamma + sweep * t;
                points[i] = points[1] + radius * ((Mathf.Sin(g) - Mathf.Sin(gamma)) * h + (Mathf.Cos(gamma) - Mathf.Cos(g)) * Vector3.up);
            }
            return count;
        }

        // ---- Landing tunnel: gates on the 3 degree glide path from the aircraft's range in to the threshold. ----
        // The game's own approach (Airbase.Runway): touchdown 20-300 m past the threshold on runways over 500 m, glide path rising
        // 0.06 per metre back from it (about 3.4 deg), the aircraft's gear height (definition.spawnOffset.y) above the surface.
        internal const float GlideSlope = 0.06f, ApproachHalfWidth = 22f, ApproachHeight = 18f;

        internal static float TouchdownOffset(float runwayLength) =>
            runwayLength > 500f ? Mathf.Lerp(20f, 300f, (runwayLength - 500f) * 0.0005f) : 0f;

        internal static int ApproachTrack(Vector3 threshold, Vector3 axis, float distance, float speed, Vector3[] centres)
        {
            float v = Mathf.Max(speed, 40f);
            float first = Mathf.Max(v * 1.5f, 150f), step = Mathf.Max(v * 1.2f, 100f);
            float slope = GlideSlope;
            int n = 0;
            for (int k = 0; k < Mathf.Min(TrackGates, centres.Length); k++)
            {
                float d = distance - first - k * step;        // metres before the threshold
                if (d < 0f) break;
                centres[n++] = threshold - axis * d + Vector3.up * (d * slope);
            }
            return n;
        }

        /// <summary>v turned by degrees about a unit axis, the same way as Quaternion.AngleAxis (managed, so tests can run it).</summary>
        internal static Vector3 Rotate(Vector3 v, Vector3 axis, float degrees)
        {
            float a = degrees * Mathf.Deg2Rad, c = Mathf.Cos(a), s = Mathf.Sin(a);
            // Rodrigues; as AngleAxis, +90 about forward turns right into up (a roll to the left).
            return v * c + Vector3.Cross(axis, v) * s + axis * (Vector3.Dot(axis, v) * (1f - c));
        }
    }
}
