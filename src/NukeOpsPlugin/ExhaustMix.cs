using System;

namespace NukeOps.NX
{
    // Relative motion, not indicated airspeed, distinguishes a pass from a chase camera.
    internal struct PassEnvelope
    {
        float x, y, z, vx, vy, vz, closingTime, armed, level;
        bool ready;
        internal float Step(float dx, float dy, float dz, float dt, float speed)
        {
            if (!(dt > 0 && dt < .20f)) { this = default; return 0; }
            float a = (dx - x) / dt, b = (dy - y) / dt, c = (dz - z) / dt;
            bool jump = !ready || a*a + b*b + c*c > 1500f*1500f;
            if (jump) this = default;
            float previousRange = (float)Math.Sqrt(x*x + y*y + z*z);
            x = dx; y = dy; z = dz; ready = true;
            if (jump) return 0;
            float k = 1f - (float)Math.Exp(-dt / .064f);
            vx += k*(a-vx); vy += k*(b-vy); vz += k*(c-vz);
            float r2 = x*x + y*y + z*z;
            float v2 = vx*vx + vy*vy + vz*vz;
            float dot = x*vx + y*vy + z*vz;
            float crossing = 1 - Math.Min(1f, dot*dot / Math.Max(1, v2*r2));
            float range = (float)Math.Sqrt(r2);
            // Constant-radius camera orbits and one-frame cuts are not passes.
            float closure = (previousRange - range) / dt;
            closingTime = closure > 55 && speed > 100 ? closingTime + Math.Min(dt, .05f) : 0;
            armed = closingTime >= .09f ? .85f : Math.Max(0, armed - dt);
            float target = ExhaustMix.Ramp(100, 240, Math.Min(speed, (float)Math.Sqrt(v2)))
                         * (1 - ExhaustMix.Ramp(75, 510, range))
                         * ExhaustMix.Ramp(0, .22f, armed)
                         * (.24f + .76f * crossing);
            level += (target-level) * (1f - (float)Math.Exp(-dt / (target > level ? .038f : .36f)));
            return level;
        }
    }

    internal static class ExhaustMix
    {
        internal static float Ramp(float a, float b, float x)
        {
            float t = Math.Max(0, Math.Min(1, (x-a)/(b-a)));
            return t*t*(3-2*t);
        }

        // Gains relative to the stock directional emitters. The exhaust already
        // carries thrust, rear aspect, LOD and the aircraft's own flight volume.
        internal static (float body, float crackle, float rush) Gains(
            float thrust, float burner, float exhaust, float intake, float pass)
        {
            float power = Ramp(.21f, .94f, thrust);
            float dry = Ramp(.62f, .99f, thrust);
            float weight = exhaust * power;
            return (weight * (.28f + .15f*burner + .16f*pass),
                    weight * (.095f*dry + .28f*burner + .075f*pass),
                    pass * Math.Min(1f, intake + exhaust) * (.32f + .075f*burner));
        }
    }
}
