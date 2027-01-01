using System;

namespace NukeOps.NX
{
    // ECHO Towed Active Radar Decoy: pure rules (zero Unity references), so tools/tests/test_echo_decoy.py
    // compiles this file standalone with dotnet and runs every case. Every tuning number lives in
    // 05_UNITY/NukeOpsTools/Data/nx_echo_huntsmen.json; nothing is hardcoded here.
    public struct EchoParams
    {
        public float towLengthM;
        public float deploySpeedMps;
        public float sagM;
        public float destroyRadiusM;       // a captured missile passing this close sets off its warhead on the decoy
        public float burstRadiusM;         // a captured missile bursting by its own fuse this close destroys the decoy
        public float memoryS;              // how long missiles close behind fly on to where a destroyed decoy was
        public float minTimeToGoS;
        public float maxCaptureRangeM;
        public float clearanceM;           // how far from the jet the missile's new path must pass for the decoy to take it
        public float holdClearanceM;       // ... and to keep it
        public float captureChance;        // one roll per missile, for a stock radar seeker (jam tolerance 0.6)
        public float jamToleranceWeight;   // chance lost per point of jam tolerance above that, gained below it
        public float homeOnJamBonus;       // chance added for a seeker that homes on jamming
    }

    public enum EchoState : byte
    {
        Stowed = 0,
        Deploying = 1,
        Towed = 2,
        Destroyed = 3,
        Exhausted = 4,
    }

    public static class EchoDecoyRules
    {
        // Same NOMNOM Policy 4 session rule as HadesRules.AutoAllowed: the second argument is Modes.MpBlocked (online without the host's permission).
        public static bool AutoAllowed(bool setting, bool multiplayerSession) => setting && !multiplayerSession;

        // Only radar-guided seekers respond to an active radar decoy; IR, ARM, Optical and Laser never do.
        public static bool IsEligibleSeeker(string seekerType)
            => seekerType == "ARH" || seekerType == "SARH";

        // Approximate closest-approach miss distance (m) past the jet when a missile chases a decoy towed towLengthM behind.
        // This is what decides whether the decoy can help: dead ahead the missile flies through the jet to reach it (0), at 17.5
        // degrees off the nose it passes 30 m away, from the side and behind it never gets nearer than the decoy.
        public static float ApproxMissDistanceM(float towLengthM, float angleOffNoseDeg)
        {
            float a = Math.Abs(angleOffNoseDeg);
            if (a > 180f) a = 360f - a;
            if (a >= 90f) return Math.Max(0f, towLengthM); // decoy is beside or behind the jet toward the missile
            return Math.Max(0f, towLengthM * (float)Math.Sin(a * Math.PI / 180.0));
        }

        // The one roll a missile gets: does this seeker fall for the decoy at all? Never rolled again, so a missile that saw
        // through it stays on the jet and one that did not can be taken by the spare as well.
        public const float StockJamTolerance = 0.6f, MaxChance = 0.95f;
        public const float CutGuardS = 1.5f; // s after a launch in which the countermeasure button does not cut
        public const int MaxHeld = 2;      // missiles one decoy can lead at a time; the next goes for the aircraft
        public static float CaptureChance(string seekerType, bool homeOnJam, float jamTolerance, in EchoParams p)
        {
            if (!IsEligibleSeeker(seekerType)) return 0f;
            float jt = Math.Max(0f, Math.Min(1f, jamTolerance));
            float chance = p.captureChance + p.jamToleranceWeight * (StockJamTolerance - jt);
            if (seekerType == "ARH" && homeOnJam) chance += p.homeOnJamBonus;
            return Math.Max(0f, Math.Min(MaxChance, chance));
        }

        // Can the decoy pull this missile clear of the jet from here? clearanceM is ApproxMissDistanceM for where the decoy is now,
        // so it also covers the pay-out. Minimum time governs acquisition, not an established capture.
        public static bool InReach(bool held, float clearanceM, float distanceM, float timeToGoS, in EchoParams p)
        {
            if (!(distanceM >= 0f) || distanceM > p.maxCaptureRangeM) return false;
            if (held) return clearanceM >= p.holdClearanceM;
            return timeToGoS >= p.minTimeToGoS && clearanceM >= p.clearanceM;
        }

        // Closest the missile came to the decoy between two physics steps, from its position relative to the decoy at each.
        // At 800 m/s of closure it covers 16 m a step, so testing the position alone can miss a hit.
        public static float ClosestPass(float x0, float y0, float z0, float x1, float y1, float z1)
        {
            float dx = x1 - x0, dy = y1 - y0, dz = z1 - z0, len2 = dx * dx + dy * dy + dz * dz;
            float t = len2 > 1e-6f ? Math.Max(0f, Math.Min(1f, -(x0 * dx + y0 * dy + z0 * dz) / len2)) : 0f;
            float x = x0 + dx * t, y = y0 + dy * t, z = z0 + dz * t;
            return (float)Math.Sqrt(x * x + y * y + z * z);
        }

        // Expendable tow cable pays out monotonically to targetLen (never reels back in).
        public static float PayOutLength(float currentLenM, float targetLenM, float deploySpeedMps, float dt)
        {
            if (dt <= 0f || deploySpeedMps <= 0f) return currentLenM;
            float next = currentLenM + deploySpeedMps * dt;
            return next >= targetLenM ? targetLenM : next;
        }

        // Hatch door angle step (degrees), 0 = closed flush, openDeg = swung open.
        public static float StepHatchDeg(float currentDeg, bool wantOpen, float openDeg, float openSpeed, float closeSpeed, float dt)
        {
            if (dt <= 0f) return currentDeg;
            float speed = (wantOpen ? openSpeed : closeSpeed) * openDeg;
            float target = wantOpen ? openDeg : 0f;
            if (currentDeg < target) return Math.Min(target, currentDeg + speed * dt);
            if (currentDeg > target) return Math.Max(target, currentDeg - speed * dt);
            return target;
        }

        // Normalized parabolic drag/gravity sag along tow cable t in [0, 1], peaking slightly aft of midpoint.
        public static float CableSagOffset(float t, float sagM)
        {
            if (t <= 0f || t >= 1f || sagM <= 0f) return 0f;
            return sagM * 4f * t * (1f - t) * (0.75f + 0.50f * t);
        }
    }
}
