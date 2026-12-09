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

    public static class HadesRules
    {
        public const float NotClosing = float.PositiveInfinity;

        // May the automatic mode run at all? (director 2026-11-15: a setting, default on; DEC-0300 b 2026-12-08: never in multiplayer)
        //   the setting ("Automatic missile defence") off = off in every session; in a multiplayer session (GameManager.gameState == Multiplayer) it is always off:
        //   the mod registry (NOMNOM policy 4) only accepts automatic countermeasures that the host controls, and this mod has no host control.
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

        // a is better than b: shorter time to go; two non-closing missiles: the nearer one
        static bool Better(in HadesCandidate a, in HadesCandidate b)
        {
            float ta = TimeToGo(a.distance, a.closing), tb = TimeToGo(b.distance, b.closing);
            if (ta != tb) return ta < tb;
            return a.distance < b.distance;
        }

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
            float tc = TimeToGo(c[current].distance, c[current].closing), tb = TimeToGo(c[best].distance, c[best].closing);
            if (float.IsPositiveInfinity(tc)) return best;                              // the current one stopped closing: take the threat
            return tb < tc - l.switchMargin ? best : current;
        }
    }
}
