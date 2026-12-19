using System;

namespace NukeOps.NX
{
    /// <summary>The course that gets a hidden or notching target back in view: fly each candidate forward, the target carrying
    /// on as it is, and take the soonest one the caller's test calls clear. No Unity types (tools/tests/test_cut.py).</summary>
    internal static class CutRules
    {
        internal const float TurnG = 6f, Look = 20f, ClimbSin = 0.26f, Spread = 110f, HeadingStep = 10f, TurnCost = 0.3f, Keep = 2f;

        internal struct Solution
        {
            internal bool Found, Climb;
            internal float Course, Seconds;       // heading in degrees, seconds until the line is clear
        }

        /// <summary>Our place after some seconds on this course (metres from where we are: east, up, north).</summary>
        internal static void Fly(float heading, float speed, float course, bool climb, float seconds, out float x, out float y, out float z)
        {
            x = y = z = 0f;
            float turn = (float)Math.IEEERemainder(course - heading, 360.0), rate = TurnG * 9.81f / Math.Max(speed, 100f) * 57.29578f;
            for (float t = 0f; t < seconds; t += 0.25f)
            {
                float step = Math.Min(0.25f, seconds - t);
                float turned = Math.Sign(turn) * Math.Min(Math.Abs(turn), rate * (t + step * 0.5f));
                float rad = (heading + turned) * 0.0174533f;
                float sin = climb ? ClimbSin : 0f, flat = speed * (float)Math.Sqrt(1f - sin * sin);
                x += (float)Math.Sin(rad) * flat * step;
                z += (float)Math.Cos(rad) * flat * step;
                y += speed * sin * step;
            }
        }

        /// <summary>clear(x, y, z, seconds): would the shot be good from there, then. The bearing to the target steers the search.
        /// The last answer is kept unless a new one is clearly better, so the caret does not wander.</summary>
        internal static Solution Solve(float heading, float bearing, float speed, Func<float, float, float, float, bool> clear, Solution last)
        {
            var best = new Solution();
            float cost = float.PositiveInfinity;
            for (int climb = 0; climb <= 1; climb++)
            {
                for (float offset = -Spread; offset <= Spread; offset += HeadingStep)
                {
                    float course = (bearing + offset + 360f) % 360f;
                    float turn = Math.Abs((float)Math.IEEERemainder(course - heading, 360.0));
                    float seconds = First(heading, speed, course, climb == 1, clear);
                    float c = seconds + turn / 18f * TurnCost;
                    if (c >= cost) continue;
                    cost = c;
                    best = new Solution { Found = true, Course = course, Seconds = seconds, Climb = climb == 1 };
                }
                if (best.Found) break;                  // climbing only when no level course does it
            }
            if (best.Found && last.Found)
            {
                float held = First(heading, speed, last.Course, last.Climb, clear);
                if (held <= best.Seconds + Keep) return new Solution { Found = true, Course = last.Course, Climb = last.Climb, Seconds = held };
            }
            return best;
        }

        static float First(float heading, float speed, float course, bool climb, Func<float, float, float, float, bool> clear)
        {
            for (float t = 1f; t <= Look; t += 1f)
            {
                Fly(heading, speed, course, climb, t, out float x, out float y, out float z);
                if (clear(x, y, z, t)) return t;
            }
            return float.PositiveInfinity;
        }
    }
}
