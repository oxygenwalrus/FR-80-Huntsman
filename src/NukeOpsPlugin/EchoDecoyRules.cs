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
        public float rcsMultiplier;
        public float destroyRadiusM;
        public float minTimeToGoS;
        public float maxCaptureRangeM;
        public float headOnDeadzoneDeg;
        public float tailFloor;
        public float captureThreshold;
        public float randomSpread;
        public float recaptureHysteresis;
        public float homeOnJamBonus;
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

        // Aspect factor for a missile arriving at angleDeg off the aircraft's nose (0 = head-on, 90 = beam, 180 = tail-on).
        // Head-on sits inside headOnDeadzoneDeg -> 0 (the decoy trails directly behind the jet, so miss distance ~ 0).
        // Beam peaks at 1.0 (matches the game's chaff rule 1 - |cos(theta)|).
        // Rear quarter stays >= tailFloor because the decoy sits between the missile and the jet.
        public static float AspectFactor(float angleOffNoseDeg, float headOnDeadzoneDeg, float tailFloor)
        {
            float a = Math.Abs(angleOffNoseDeg);
            if (a > 180f) a = 360f - a;
            if (a <= headOnDeadzoneDeg) return 0f;
            float tf = Math.Max(0f, Math.Min(1f, tailFloor));
            if (a <= 90f)
            {
                float rad = a * (float)(Math.PI / 180.0);
                float deadRad = headOnDeadzoneDeg * (float)(Math.PI / 180.0);
                float raw = 1f - Math.Abs((float)Math.Cos(rad));
                float deadRaw = 1f - Math.Abs((float)Math.Cos(deadRad));
                float denom = 1f - deadRaw;
                return denom > 1e-5f ? Math.Max(0f, Math.Min(1f, (raw - deadRaw) / denom)) : 0f;
            }
            // 90..180: smooth blend from 1.0 (beam) to tailFloor (dead tail-on)
            float t = (a - 90f) / 90f;
            return 1f - (1f - tf) * t;
        }

        // Approximate closest-approach miss distance (m) past the jet when a missile chases a decoy towed towLengthM behind.
        public static float ApproxMissDistanceM(float towLengthM, float angleOffNoseDeg)
        {
            float a = Math.Abs(angleOffNoseDeg);
            if (a > 180f) a = 360f - a;
            if (a >= 90f) return Math.Max(0f, towLengthM); // decoy is beside or behind the jet toward the missile
            return Math.Max(0f, towLengthM * (float)Math.Sin(a * Math.PI / 180.0));
        }

        // Normalized capture score [0..~2] combining angle, decoy-vs-jet return advantage, home-on-jam bonus,
        // range/time gates, and missile jam tolerance. Returns 0 whenever a hard gate blocks capture.
        public static float CaptureScore(
            string seekerType,
            bool homeOnJam,
            float angleOffNoseDeg,
            float distanceM,
            float timeToGoS,
            float jamTolerance,
            float deployedRatio,
            in EchoParams p)
        {
            if (!IsEligibleSeeker(seekerType)) return 0f;
            if (deployedRatio < 0.25f) return 0f; // still inside or barely past the hatch
            if (!(distanceM >= 0f) || distanceM > p.maxCaptureRangeM) return 0f;
            if (!(timeToGoS >= p.minTimeToGoS)) return 0f; // too late to pull the missile off line

            float aspect = AspectFactor(angleOffNoseDeg, p.headOnDeadzoneDeg, p.tailFloor);
            if (aspect <= 0f) return 0f;

            float jt = Math.Max(0f, Math.Min(1f, jamTolerance));
            float resist = 1f - 0.42f * jt;
            // Smooth advantage term from decoy RCS multiplier (diminishing returns past ~6x)
            float power = p.rcsMultiplier / (p.rcsMultiplier + 2.0f);
            float hoj = (seekerType == "ARH" && homeOnJam) ? p.homeOnJamBonus : 1f;
            float cableFactor = Math.Max(0f, Math.Min(1f, deployedRatio));
            return aspect * power * resist * hoj * cableFactor;
        }

        // Decide whether a missile is captured (or remains captured with hysteresis).
        // roll01 in [0, 1] supplies the optional small random spread around captureThreshold.
        public static bool ShouldCapture(float score, bool alreadyCaptured, float roll01, in EchoParams p)
        {
            if (score <= 0f) return false;
            // Acquisition varies per check. A held track only drops for a real
            // change in geometry or signal, never because of another random roll.
            if (alreadyCaptured) return score >= p.captureThreshold - p.recaptureHysteresis;
            float r = Math.Max(0f, Math.Min(1f, roll01));
            float jitter = (r - 0.5f) * 2f * p.randomSpread;
            return score + jitter >= p.captureThreshold;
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
