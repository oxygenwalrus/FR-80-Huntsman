using System;

namespace NukeOps.NX
{
    // Hades Missiles Defence (r12a, the director 2026-11-15): the pure rules, no Unity types, so tools/tests/test_hades_defence.py compiles this file alone with a small
    // harness and runs the cases. Every number comes from the aircraft's data (Data/nx_hades_<airframe>.json -> builder marker -> HadesDefence.Limits); nothing is typed here.
    //   in limits   = distance <= maxRange AND angle off the mount's forward <= maxOffNose AND |azimuth| <= maxYaw AND -maxDown <= elevation <= maxUp
    //                 (the game Laser steers its beam only inside its maxAngle cone; the turret head only inside its yaw / pitch box; the gate keeps the data inside both)
    //   time to go  = distance / closing speed; a missile that is not closing gets +infinity (it ranks after every closing one, by distance)
    //   choice      = among the missiles in limits, the shortest time to go; the current target is kept unless another one is shorter by more than switchMargin seconds
    public struct HadesLimits
    {
        public float maxRange, maxOffNose, maxYaw, maxUp, maxDown, switchMargin;
    }

    public struct HadesCandidate
    {
        public float distance, closing, offNose, azimuth, elevation;
        public bool lineOfSight;
#if NXF_ARGUS
        public bool softKill;      // flares or the jammer can beat it: the laser takes the others first
#endif
    }

    // Why the rotary pod is (not) asked to turn out (hotfix pod_lockout, 2026-11-16; the director: "when I select it even with the gear up it is doing the weapon lock out").
    // Pure, no Unity types: tools/tests/test_hades_defence.py compiles this file alone. The plugin logs a line each time this changes (LaserTurret.cs, LaserTurretDriver).
    public enum PodWhy { Idle = 0, Selected = 1, Request = 2, Aim = 3, RefusedGear = 4 }

    public static class PodRules
    {
        // The deploy rule, the only place it is decided: the gear rule first (a pod with G1 never turns out unless the gear is locked up; if someone does want it out that is a REFUSAL,
        // reported), then any one reason: the aim hold (a machine that does not simulate the aircraft), a held request, the laser is the selected weapon.
        public static PodWhy Decide(bool gearRequired, bool gearUp, bool aimRecent, bool requested, bool selected)
        {
            bool someone = aimRecent || requested || selected;
            if (gearRequired && !gearUp) return someone ? PodWhy.RefusedGear : PodWhy.Idle;
            if (aimRecent) return PodWhy.Aim;
            if (requested) return PodWhy.Request;
            return selected ? PodWhy.Selected : PodWhy.Idle;
        }

        public static bool WantsOut(PodWhy why) => why == PodWhy.Selected || why == PodWhy.Request || why == PodWhy.Aim;

        // The laser is held safe (the trigger is refused, nothing else: the game's own "weapon safety lock" is left to the gear and the ground) only while ALL of these hold:
        // the pod asks for it (marker F1), it is not fully out, its driver is running (stepped a moment ago) and it has not given up on getting the pod out (GaveUp).
        // A driver that is not running or is stuck can never leave the laser safe for good: fail open.
        public static bool HoldFire(bool fireSafety, bool podOut, bool driverAlive, bool gaveUp) => fireSafety && !podOut && driverAlive && !gaveUp;

        // May the beam fire in this direction (deg off the aircraft's nose; yaw either side, elevation positive up)? The game's Laser steers anywhere inside a cone and damages
        // the first collider on its line, the own aircraft included; the box is what the belly aperture can see (director 2026-12-09: "doesn't move to hit the aircraft").
        public static bool BeamAllowed(float yaw, float elevation, float yawLimit, float up, float down)
            => System.Math.Abs(yaw) <= yawLimit && elevation <= up && elevation >= -down;

        // how long a pod may be wanted out and still not out before the hold is dropped: three times the turn, at least 2 s
        public static float StuckLimit(float travelDeg, float rollDegPerS) => System.Math.Max(2f, 3f * travelDeg / (rollDegPerS > 0.001f ? rollDegPerS : 0.001f));

        public static bool GaveUp(float wantedForS, float limitS) => wantedForS > limitS;

        // Is the pod's driver stepping? (hotfix review S4: one frame hitch must not count as "driver not running", which lets a trigger through with the pod still stowed.) The driver stamps the time of every
        // fixed step; the driver counts as stopped only when the stamp is older than AliveSeconds on StaleChecks checks IN A ROW (each check is a trigger pull; a fresh stamp resets the count). A driver
        // that really is not there (stamp never set) is therefore held for one trigger pull, then fails open.
        public const float AliveSeconds = 2f;
        public const int StaleChecks = 2;
        public static bool DriverAlive(float now, float lastStep, ref int stale)
        {
            if (now - lastStep < AliveSeconds) { stale = 0; return true; }
            stale++;
            return stale < StaleChecks;
        }

        // 0 idle (stowed / stowing, nobody asks), 1 asked out, 2 asked out and refused (gear): the pod's log line is written when this changes
        public static int LogState(PodWhy why) => why == PodWhy.RefusedGear ? 2 : WantsOut(why) ? 1 : 0;
    }

    // Pulse mode (LaserPulse.cs, the director 2026-12-13): one heavy shot, then a recharge. Pure, so the tests compile it alone.
    public static class PulseRules
    {
        public const int Held = 0, Running = 1, New = 2;

        // one step of a commanded laser: inside a running burst, ready for a new pulse (`slack` seconds early where the aircraft is not simulated), or held
        public static int Step(float now, float burstUntil, float readyAt, float slack) => now < burstUntil ? Running : now >= readyAt - slack ? New : Held;

        // the trigger where the aircraft is simulated: a running burst, or recharged with a full pulse in the capacitor
        public static bool TriggerAllowed(float now, float burstUntil, float readyAt, float chargeKJ, float energyKJ) => now < burstUntil || (now >= readyAt && chargeKJ >= energyKJ);

        // A pulse hits at once and the turret aims itself, so the target's chance is time and distance: body hits first, then one through the cockpit, only from close enough.
        // Losing the target for Sustain seconds (or changing it) starts the count again.
        // Range (the director, 2026-12-22: "it should only kill at like 1-2 and then progressively damage on a decreasing scale with range"): whole to KillRange, then less and less,
        // nothing at Reach. `far` = the setting "Long-range pulse laser" (off unless switched on): 5 and 12 km.
        public const float Sustain = 4f;
        public static float KillRange(bool far) => far ? 5000f : 2000f;
        public static float Reach(bool far) => far ? 12000f : 8000f;
        public static int BodyHits(float pierce) => pierce >= 800f ? 3 : 5;                 // HADES 900, Medusa 500
        public static int Turn(int last, bool sameTarget, float since) => sameTarget && since < Sustain ? last + 1 : 0;
        public static bool AtCockpit(int turn, float pierce, float range, bool far) => range <= KillRange(far) && turn >= BodyHits(pierce);

        // the share of the hit itself left at this range, on aircraft: evenly less from KillRange to nothing at Reach
        public static float AirShare(float range, bool far) => System.Math.Max(0f, System.Math.Min(1f, (Reach(far) - range) / (Reach(far) - KillRange(far))));

        // how many times the plain blast an aircraft gets: AirBlast to KillRange, the plain one from BlastFade past it (both weaken with AirShare on top). The extra has to go first:
        // the game's blast reaches with the cube root of its size, so faded with the hit a full charge at 3 km still destroyed 16 of 32. The long-range setting keeps the extra.
        public const float BlastFade = 1000f;
        public static float AirBlastAt(float range, bool far)
        {
            if (far) return AirBlast;
            float left = System.Math.Max(0f, System.Math.Min(1f, (KillRange(false) + BlastFade - range) / BlastFade));
            return 1f + (AirBlast - 1f) * left * left * left;
        }

        // the share of the pierce a glancing hit keeps (as the game's cannons: DamageEffects.ArmorPenetrate)
        public static float Square(float facing) => System.Math.Max(facing, 0.5f);

        // On an aircraft the blast is this much larger (the director, 2026-12-22: it must destroy aircraft): HADES 0.4 -> 5, Medusa 0.05 -> 0.6. Measured in the game on every stock
        // type (Fix080/ingame.py --kill): with 0.4 the target died looking whole in 8 of 36 trials, with 5 in 1, and 10 or 20 gained nothing. Other targets keep the plain blast.
        public const float AirBlast = 12.5f;

        // the share of a pulse's pierce and blast that arrives: the laser's own range falloff, never more than all of it
        public static float Share(float falloff) => System.Math.Max(0f, System.Math.Min(1f, falloff));

        // the blast of a pulse at this distance from the muzzle: none closer than `clear` (it would reach the own aircraft)
        public static float Blast(float blast, float share, float distance, float clear) => distance < clear ? 0f : blast * share;
    }

    public static class HadesRules
    {
        public const float NotClosing = float.PositiveInfinity;

        // May the automatic mode run at all? (director 2026-11-15: a setting, default on; DEC-0300 b 2026-12-08: never in multiplayer)
        //   the setting ("Automatic missile defence") off = off in every session; in a multiplayer session it is off unless the host runs the mod and allows it (Modes.MpBlocked, passed in as multiplayerSession):
        //   the mod registry (NOMNOM policy 4) only accepts automatic countermeasures that the host controls.
        public static bool AutoAllowed(bool setting, bool multiplayerSession) => setting && !multiplayerSession;

        public static bool InLimits(in HadesCandidate c, in HadesLimits l)
        {
            if (!(c.distance >= 0f) || c.distance > l.maxRange) return false;
            if (c.offNose > l.maxOffNose) return false;
            if (c.azimuth > l.maxYaw || c.azimuth < -l.maxYaw) return false;
            if (c.elevation > l.maxUp || c.elevation < -l.maxDown) return false;
            return c.lineOfSight;
        }

        public static float TimeToGo(float distance, float closing) => closing > 0.001f ? distance / closing : NotClosing;

#if NXF_ARGUS
        public const float SoftKillHandicap = 3f;
#endif
        static float Order(in HadesCandidate c)
        {
#if NXF_ARGUS
            return TimeToGo(c.distance, c.closing) + (c.softKill ? SoftKillHandicap : 0f);
#else
            return TimeToGo(c.distance, c.closing);
#endif
        }

        // a is better than b: shorter time to go; two non-closing missiles: the nearer one
        static bool Better(in HadesCandidate a, in HadesCandidate b)
        {
            float ta = Order(a), tb = Order(b);
            if (ta != tb) return ta < tb;
            return a.distance < b.distance;
        }

#if NXF_ARGUS
        // ---- Getting a missile into the laser's arc ----
        internal const float RollStep = 2f, ArcMargin = 3f, TurnRate = 18f, KillSeconds = 2.5f;

        static bool InArc(float x, float y, float z, in HadesLimits l, float margin)
        {
            double length = Math.Sqrt(x * x + y * y + z * z);
            if (length <= 0) return false;
            double off = Math.Acos(Math.Max(-1, Math.Min(1, z / length))) * 180 / Math.PI;
            double az = Math.Atan2(x, z) * 180 / Math.PI;
            double el = Math.Atan2(y, Math.Sqrt(x * x + z * z)) * 180 / Math.PI;
            return off <= l.maxOffNose - margin && Math.Abs(az) <= l.maxYaw - margin && el <= l.maxUp - margin && el >= -l.maxDown + margin;
        }

        /// <summary>The smallest roll (+ right) that puts a missile at body-frame (x right, y up, z forward) inside the laser's
        /// arc. False when no roll does it: a roll cannot change how far off the nose it is, so the answer is a turn.</summary>
        internal static bool RollToBear(float x, float y, float z, in HadesLimits l, out float roll)
        {
            roll = 0f;
            double side = Math.Sqrt(x * x + y * y), bearing = Math.Atan2(x, -y);      // from the belly, toward the right
            for (float margin = ArcMargin; margin >= 0f; margin -= ArcMargin)
                for (float step = 0f; step <= 180f; step += RollStep)
                    for (int sign = -1; sign <= 1; sign += 2)
                    {
                        double a = bearing + sign * step * Math.PI / 180;                // a right roll adds to the bearing
                        if (!InArc((float)(side * Math.Sin(a)), (float)(-side * Math.Cos(a)), z, l, margin)) continue;
                        roll = sign * step;
                        return true;
                    }
            return false;
        }

        /// <summary>The far edge of the roll window that starts at near (from RollToBear): roll on past this, the same way, and the
        /// laser loses the missile again. Signed like near.</summary>
        internal static float RollFar(float x, float y, float z, in HadesLimits l, float near)
        {
            double side = Math.Sqrt(x * x + y * y), bearing = Math.Atan2(x, -y);
            int sign = near < 0f ? -1 : 1;
            float far = Math.Abs(near);
            while (far < Math.Abs(near) + 180f)
            {
                double a = bearing + sign * (far + RollStep) * Math.PI / 180;
                if (!InArc((float)(side * Math.Sin(a)), (float)(-side * Math.Cos(a)), z, l, 0f)) break;
                far += RollStep;
            }
            return sign * far;
        }

        /// <summary>No roll works: the side to turn to (+1 right, -1 left) so the laser can bear before the missile arrives, or 0
        /// when there is no time for the turn and the kill.</summary>
        internal static int TurnToBear(float x, float y, float z, in HadesLimits l, float timeToGo)
        {
            double length = Math.Sqrt(x * x + y * y + z * z);
            if (length <= 0 || float.IsNaN(timeToGo)) return 0;
            double off = Math.Acos(Math.Max(-1, Math.Min(1, z / length))) * 180 / Math.PI;
            double excess = off - Math.Min(l.maxOffNose, l.maxYaw) + ArcMargin;
            if (excess <= 0 || excess / TurnRate + KillSeconds > timeToGo) return 0;
            return x < 0 ? -1 : 1;
        }

        // Swing the pod out before the missile is in range, so the swing time is not spent inside it (director 2026-12-16: make Hades
        // more useful). No shot is allowed by this: range, arc, line of sight and charge still decide that.
        public const float PreDeployRange = 1.6f, PreDeployOffNose = 25f;

        public static bool PreDeploy(in HadesCandidate c, in HadesLimits l) =>
            c.closing > 0f && c.distance <= l.maxRange * PreDeployRange && c.offNose <= l.maxOffNose + PreDeployOffNose;
#endif

        // index of the missile to engage in c[0..n), or -1; current = the index of the missile engaged now (-1 = none)
        public static int Choose(HadesCandidate[] c, int n, int current, in HadesLimits l)
        {
            int best = -1;
            for (int i = 0; i < n; i++)
            {
                if (!InLimits(c[i], l)) continue;
                if (best < 0 || Better(c[i], c[best])) best = i;
            }
            if (best < 0 || current < 0 || current >= n || current == best || !InLimits(c[current], l)) return best;
            float tc = Order(c[current]), tb = Order(c[best]);
            if (float.IsPositiveInfinity(tc)) return best;                              // the current one stopped closing: take the threat
            return tb < tc - l.switchMargin ? best : current;
        }
    }
}
