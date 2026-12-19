#if NXF_RAILGUN
using System;
using System.Globalization;

namespace NukeOps.NX
{
    // GIMBAL AIM (brief R10, railgun art v8: the rails sit in a gimbal at the rail root): the pure rules, no Unity types, so tools/tests/test_rail_gimbal.py compiles this
    // file alone with a small harness and runs the cases. Every number comes from the aircraft's data (Data/nx_railgun_<airframe>.json `gimbal` block -> builder markers
    // RAILGIM_... and RAILPIV|... -> GimbalCfg / GimbalPivot); nothing is typed here.
    //   lead     : the point the round has to be fired at: target offset + (target velocity - own velocity) t + gravity drop 0.5 g t^2 up, t the round's flight time
    //              (the game's own TargetCalc.TargetLeadTime when the driver can call it, else LeadTime here: t = |offset + relative velocity t| / muzzle speed, iterated)
    //   angles   : that direction in the rails' rest frame (x right, y up, z along the rails): elevation up +, traverse right +, degrees
    //   travel   : per side limit (up / down / left / right) joined by a superellipse |e/E|^p + |t/T|^p <= 1 (the measured sweep: the box corners touch the pod);
    //              a side with limit 0 is fixed. Inside: the rails aim there (AIM). Outside: they go back to straight ahead (LIMIT), never to the edge
    //   slew     : at most slewDegS per second on each axis, towards the wanted angles
    //   stow     : the pod waits for the rails to be back at centre before it stows, never longer than stowWaitS
    //   RAIL TRACK link: its gate counts as kept when the nose gate is kept OR (data switch T1) the gimbal is aiming at that same target (AIM)
    public sealed class GimbalCfg
    {
        public float upDeg, downDeg, leftDeg, rightDeg, exponent, slewDegS, stowWaitS;
        public bool trackByTravel;
    }

    public sealed class GimbalPivot
    {
        public string breech, rails;
        public float ex, ey, ez, tx, ty, tz;      // elevation / traverse pivot, breech-local, Unity frame (x right, y up, z forward)
    }

    public enum GimbalState { Off = 0, Aim = 1, Limit = 2 }

    public static class RailGimbalRules
    {
        public const string Prefix = "RAILGIM_", PivotPrefix = "RAILPIV|";
        public const float G = 9.81f;
        const string Letters = "UWLRPVCT";

        static bool F(string s, out float v) => float.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out v);

        // RAILGIM_U0.27_W0.97_L1.35_R1.35_P2_V10_C0.5_T1 -> GimbalCfg; null unless every letter is there and in range (fail closed: rails straight ahead)
        public static GimbalCfg Parse(string name)
        {
            if (name == null || !name.StartsWith(Prefix, StringComparison.Ordinal)) return null;
            var seen = new System.Collections.Generic.Dictionary<char, float>();
            foreach (var part in name.Substring(Prefix.Length).Split('_'))
                if (part.Length >= 2 && F(part.Substring(1), out var v)) seen[part[0]] = v;
            foreach (var c in Letters) if (!seen.ContainsKey(c)) return null;
            var g = new GimbalCfg { upDeg = seen['U'], downDeg = seen['W'], leftDeg = seen['L'], rightDeg = seen['R'], exponent = seen['P'], slewDegS = seen['V'],
                                    stowWaitS = seen['C'], trackByTravel = seen['T'] > 0.5f };
            foreach (var lim in new[] { g.upDeg, g.downDeg, g.leftDeg, g.rightDeg }) if (!(lim >= 0f && lim <= 45f)) return null;
            if (!(g.exponent >= 0.5f && g.exponent <= 8f) || !(g.slewDegS > 0f) || !(g.stowWaitS >= 0f)) return null;
            return g;
        }

        // RAILPIV|HW_railgun_pod_breech|HW_railgun_pod_rails|0|0|1|0|0|0.66 -> GimbalPivot; null if not nine fields
        public static GimbalPivot ParsePivot(string name)
        {
            if (name == null || !name.StartsWith(PivotPrefix, StringComparison.Ordinal)) return null;
            var p = name.Split('|');
            if (p.Length != 9 || string.IsNullOrEmpty(p[1]) || string.IsNullOrEmpty(p[2])) return null;
            var v = new float[6];
            for (int i = 0; i < 6; i++) if (!F(p[i + 3], out v[i])) return null;
            return new GimbalPivot { breech = p[1], rails = p[2], ex = v[0], ey = v[1], ez = v[2], tx = v[3], ty = v[4], tz = v[5] };
        }

        public static bool AxisFixed(float a, float b) => a <= 0f && b <= 0f;

        // the round's flight time to the target, first order: t = |offset + relVel t| / speed, a few iterations from t = |offset| / speed; NaN / not closing in time -> maxT
        public static float LeadTime(float rx, float ry, float rz, float vx, float vy, float vz, float speed, int iterations, float maxT)
        {
            if (!(speed > 1f)) return maxT;
            float t = (float)Math.Sqrt(rx * rx + ry * ry + rz * rz) / speed;
            for (int i = 0; i < iterations; i++)
            {
                float ax = rx + vx * t, ay = ry + vy * t, az = rz + vz * t;
                t = (float)Math.Sqrt(ax * ax + ay * ay + az * az) / speed;
                if (float.IsNaN(t) || t > maxT) return maxT;
            }
            return t;
        }

        // the direction to fire along (world axes, y up): offset + relVel t + 0.5 g t^2 up (the round falls that far on its way)
        public static void LeadPoint(float rx, float ry, float rz, float vx, float vy, float vz, float t, out float ax, out float ay, out float az)
        {
            ax = rx + vx * t;
            ay = ry + vy * t + 0.5f * G * t * t;
            az = rz + vz * t;
        }

        // a direction in the rails' rest frame (x right, y up, z along the rails) -> elevation (up +) and traverse (right +), degrees
        public static void Angles(float x, float y, float z, out float elevDeg, out float travDeg)
        {
            const double R2D = 180.0 / Math.PI;
            travDeg = (float)(Math.Atan2(x, z) * R2D);
            elevDeg = (float)(Math.Atan2(y, Math.Sqrt(x * x + z * z)) * R2D);
        }

        // inside the travel: |e / E_side|^p + |t / T_side|^p <= 1 (E_side the up or down limit by the sign of e; a side limit of 0 admits only 0 on that side)
        public static bool Inside(float elevDeg, float travDeg, GimbalCfg c)
        {
            if (float.IsNaN(elevDeg) || float.IsNaN(travDeg)) return false;
            float E = elevDeg >= 0f ? c.upDeg : c.downDeg, T = travDeg >= 0f ? c.rightDeg : c.leftDeg;
            if (E <= 0f && Math.Abs(elevDeg) > 1e-4f) return false;
            if (T <= 0f && Math.Abs(travDeg) > 1e-4f) return false;
            double s = (E > 0f ? Math.Pow(Math.Abs(elevDeg) / E, c.exponent) : 0.0) + (T > 0f ? Math.Pow(Math.Abs(travDeg) / T, c.exponent) : 0.0);
            return s <= 1.0 + 1e-6;
        }

        // the limit clamp: the wanted angles inside the travel, else straight ahead (0, 0); returns the state (AIM / LIMIT; Off when there is nothing to aim at)
        public static GimbalState Clamp(bool aiming, float elevDeg, float travDeg, GimbalCfg c, out float wantElev, out float wantTrav)
        {
            wantElev = 0f; wantTrav = 0f;
            if (!aiming) return GimbalState.Off;
            if (!Inside(elevDeg, travDeg, c)) return GimbalState.Limit;
            wantElev = elevDeg; wantTrav = travDeg;
            return GimbalState.Aim;
        }

        // one slew step on one axis: towards the wanted angle by at most rate dt
        public static float SlewStep(float current, float wanted, float rateDegS, float dt)
        {
            float step = rateDegS > 0f && dt > 0f ? rateDegS * dt : 0f;
            float d = wanted - current;
            if (Math.Abs(d) <= step) return wanted;
            return current + Math.Sign(d) * step;
        }

        public static bool Centred(float elevDeg, float travDeg) => Math.Abs(elevDeg) < 1e-3f && Math.Abs(travDeg) < 1e-3f;

        // the pod's stow waits while the rails are off centre, at most stowWaitS
        public static bool HoldStow(bool wanted, bool centred, float waitedS, GimbalCfg c) => !wanted && !centred && waitedS < c.stowWaitS;

        // the RAIL TRACK gate: the nose gate as before, or (data switch) the gimbal aiming at this very target
        public static bool GateOk(bool noseGate, bool trackByTravel, bool gimbalAimsAtTarget) => noseGate || (trackByTravel && gimbalAimsAtTarget);

        // the HUD word after the railgun's ammo line: "AIM" / "LIMIT" / "" (nothing to aim at, setting off, pod not out)
        public static string StateText(GimbalState s)
        {
            switch (s)
            {
                case GimbalState.Aim: return "AIM";
                case GimbalState.Limit: return "LIMIT";
                default: return "";
            }
        }
    }
}
#endif
