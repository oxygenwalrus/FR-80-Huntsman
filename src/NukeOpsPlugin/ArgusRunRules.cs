using System;
using System.Collections.Generic;

namespace NukeOps.NX
{
    /// <summary>Ground height above the sea on a coarse grid, filled lazily from a source the game side supplies (a down cast
    /// per cell). Terrain does not move, so cells are kept between calls; keys are absolute world metres. The source should
    /// return the highest ground in the cell (or add a margin) and NaN where it does not know.</summary>
    internal sealed class GroundGrid
    {
        internal const int MaxCells = 8192;
        readonly Func<float, float, float> source;
        readonly Dictionary<long, float> cells = new Dictionary<long, float>(512);
        internal readonly float Cell;

        internal GroundGrid(Func<float, float, float> source, float cell = 100f)
        {
            this.source = source;
            Cell = Math.Max(10f, cell);
        }

        internal float Height(float x, float z)
        {
            int ix = (int)Math.Floor(x / Cell), iz = (int)Math.Floor(z / Cell);
            long key = ((long)ix << 32) | (long)(uint)iz;
            if (cells.TryGetValue(key, out float h)) return h;
            if (cells.Count >= MaxCells) cells.Clear();
            h = source((ix + 0.5f) * Cell, (iz + 0.5f) * Cell);
            // A transient miss (streaming or cast budget) must be retried next cycle.
            if (!float.IsNaN(h) && !float.IsInfinity(h)) cells[key] = h;
            return h;
        }

        internal void Clear() => cells.Clear();
    }

    /// <summary>Can this missile be outrun, and by doing what. Flown forward in time with no Unity types
    /// (tools/tests/test_run.py compiles this file).</summary>
    internal static class RunRules
    {
        internal enum Answer : byte { No, Holding, Run, Dive }

        internal struct Missile
        {
            internal float Speed, Mass, FinArea, Drag, Supersonic, DeadSpeed, DragScale, Age;
            internal float Thrust, Burn, Delay;      // the motor left: newtons, seconds of burn, seconds before it lights
            internal float FuelRate;                 // kg/s while burning
        }

        internal struct State
        {
            internal float X, Y, Z, Vx, Vy, Vz;      // missile relative to us (metres), and its velocity
            internal float Ux, Uy, Uz;               // our velocity
            internal float Altitude, Floor;          // our height above the sea, and how low we may dive
            // With terrain (Ground set) the flat Floor is not used: the dive stops short of the ground under the track ahead, and
            // a path that would meet the ground is no escape. PosX/PosZ: where we are in the grid's absolute metres.
            internal GroundGrid Ground;
            internal float PosX, PosZ;
        }

        internal struct Plan
        {
            internal Answer Answer;
            internal float Wait;                     // seconds we can still wait before turning (0 = turn now)
            internal float Seconds;                  // until the missile gives up
            internal float OffsetDeg;                // turn away this far to one side of straight away (a hill is in the way)
            internal float Clearance;                // lowest height over the ground on the path (metres; infinity with no terrain)
        }

        /// <summary>One missile against us: its body and where it is relative to us.</summary>
        internal struct Threat
        {
            internal Missile Body;
            internal State At;
        }

        /// <summary>One manoeuvre scored against every missile at once.</summary>
        internal struct GroupPlan
        {
            internal Plan Plan;
            internal int Count, Escaped;
            internal uint EscapedMask;               // bit i: threat i is beaten by this plan
            internal bool Partial => Escaped < Count;
        }

        internal const float Step = 0.1f, Horizon = 45f, TurnG = 6f, Accel = 3f, TopSpeed = 320f, DiveTop = 390f,
            DiveSin = 0.34f, HitRange = 40f, Pessimism = 0.85f, MaxWait = 10f, ReactSpare = 1.5f;
        // Terrain: stay this far over the ground at the bottom of a dive (plus the pull-out), never fall under HardClear, look
        // LookSeconds along the track, check every TerrainEvery steps.
        internal const float ClearAbove = 100f, HardClear = 30f, PullOutG = 5f, LowSlack = 10f;
        internal const int LookSeconds = 3, TerrainEvery = 5, MaxThreats = 8;
        internal static readonly float[] Offsets = { 0f, 30f, -30f, 60f, -60f };

        /// <summary>Height lost pulling out of the dive at PullOutG: R (1 - cos gamma).</summary>
        internal static float PullOutDrop(float speed) =>
            speed * speed / (9.81f * PullOutG) * (1f - (float)Math.Sqrt(1f - DiveSin * DiveSin));

        static float GroundAt(in State s, float dx, float dz)
        {
            float g = s.Ground.Height(s.PosX + dx, s.PosZ + dz);
            return float.IsNaN(g) ? Math.Max(0f, s.Floor - 150f) : g;     // unknown: the ground under us now
        }

        internal static float AirDensity(float altitude) => 1.225f * (float)Math.Exp(-Math.Max(0f, altitude) / 9000f);

        static float SoundSpeed(float altitude) => Math.Max(295f, 340f - altitude * 0.0041f);

        /// <summary>The missile's own speed change in one second without motor or gravity (a positive number is slowing).</summary>
        internal static float Slowing(in Missile m, float speed, float mass, float altitude)
        {
            float wave = 1f;
            if (m.Supersonic > 0f)
            {
                float sound = SoundSpeed(altitude);
                if (speed > 1.1f * sound) wave = 1f + m.Supersonic;
                else if (speed > 0.9f * sound) wave = 1f + m.Supersonic * 0.6f;
            }
            return m.DragScale * m.Drag * AirDensity(altitude) * speed * speed * 0.5f * m.FinArea * wave / Math.Max(1f, mass);
        }

        /// <summary>Fly it out. course: 0 hold what we are doing, 1 turn away level, 2 turn away and dive; delay before turning.
        /// True when the missile gives up before it reaches us.</summary>
        internal static bool Escapes(in Missile m, in State s, int course, float delay, out float seconds) =>
            Escapes(m, s, course, delay, 0f, out seconds, out _);

        /// <summary>As above, turning away offsetDeg to one side of straight away, and reporting the lowest height over the ground
        /// on the path. With terrain a path that goes under HardClear is no escape (the missile does not have to hit us).</summary>
        internal static bool Escapes(in Missile m, in State s, int course, float delay, float offsetDeg, out float seconds, out float clearance)
            => EscapeOnHeading(m, s, course, delay, Away(s, offsetDeg), out seconds, out clearance);

        static float Away(in State s, float offsetDeg) =>
            (float)Math.Atan2(-s.X, -s.Z) + offsetDeg * (float)(Math.PI / 180.0);

        /// <summary>The way away from the whole group (the middle of their bearings, radians), so a salvo from two launchers gets
        /// one heading that does not swing with whichever missile is first; the lead's own way when they come from all round.</summary>
        internal static float GroupAway(Threat[] threats, int count, float offsetDeg)
        {
            float sx = 0f, sz = 0f;
            for (int i = 0; i < count; i++)
            {
                var a = threats[i].At;
                float r = (float)Math.Sqrt(a.X * a.X + a.Z * a.Z);
                if (r < 1f) continue;
                sx += a.X / r;
                sz += a.Z / r;
            }
            if (count <= 1 || sx * sx + sz * sz < 0.25f * count * count) return Away(threats[0].At, offsetDeg);
            return (float)Math.Atan2(-sx, -sz) + offsetDeg * (float)(Math.PI / 180.0);
        }

        static bool EscapeOnHeading(in Missile m, in State s, int course, float delay, float away, out float seconds, out float clearance)
        {
            float x = s.X, y = s.Y, z = s.Z, mv = Math.Max(1f, m.Speed), mass = m.Mass, burn = m.Burn, lit = m.Delay;
            float ux = s.Ux, uy = s.Uy, uz = s.Uz, altitude = s.Altitude;
            float dx = s.Vx / mv, dy = s.Vy / mv, dz = s.Vz / mv;
            float heading = (float)Math.Atan2(ux, uz), own = (float)Math.Sqrt(ux * ux + uy * uy + uz * uz);
            bool terrain = s.Ground != null;
            float trackX = 0f, trackZ = 0f, groundAhead = float.NegativeInfinity;
            int tick = 0;
            seconds = 0f;
            clearance = float.PositiveInfinity;
            float hard = HardClear;              // already lower than that (low over the sea): only LowSlack under where we are
            for (float t = 0f; t < Horizon; t += Step, tick++)
            {
                if (terrain && tick % TerrainEvery == 0)
                {
                    float here = altitude - GroundAt(s, trackX, trackZ);
                    if (tick == 0) hard = Math.Max(5f, Math.Min(HardClear, here - LowSlack));
                    if (here < clearance) clearance = here;
                    groundAhead = float.NegativeInfinity;
                    for (int k = 1; k <= LookSeconds; k++) groundAhead = Math.Max(groundAhead, GroundAt(s, trackX + ux * k, trackZ + uz * k));
                    if (here < hard || altitude - GroundAt(s, trackX + ux, trackZ + uz) < hard) { seconds = t; return false; }
                }
                if (course > 0 && t >= delay)
                {
                    float turn = (float)Math.IEEERemainder(away - heading, 2.0 * Math.PI);
                    float rate = TurnG * 9.81f / Math.Max(own, 100f) * Step;
                    heading += Math.Max(-rate, Math.Min(rate, turn));
                    float floor = terrain ? groundAhead + ClearAbove + PullOutDrop(Math.Max(own, DiveTop)) : s.Floor;
                    bool dive = course == 2 && altitude > floor;
                    float sin = dive ? -DiveSin : 0f;
                    float gain = Accel + (dive ? 9.81f * DiveSin * 0.5f : 0f);
                    own = Math.Min(Math.Max(own, dive ? DiveTop : TopSpeed), own + gain * Step);
                    float flat = own * (float)Math.Sqrt(1f - sin * sin);
                    ux = (float)Math.Sin(heading) * flat;
                    uz = (float)Math.Cos(heading) * flat;
                    uy = own * sin;
                }
                // The missile points at us (pursuit; its turning costs are left out, which favours the missile).
                float px = x + ux * Step, py = y, pz = z + uz * Step;
                float ox = -x, oy = -y, oz = -z;
                float range = (float)Math.Sqrt(ox * ox + oy * oy + oz * oz);
                if (range <= HitRange) { seconds = t; return false; }
                dx = ox / range; dy = oy / range; dz = oz / range;
                float closing = mv - (dx * ux + dy * uy + dz * uz);
                if (closing * Step >= range - HitRange) { seconds = t; return false; }
                bool powered = lit <= 0f && burn > 0f;
                float change = -Slowing(m, mv, mass, altitude) - 9.81f * dy;
                if (powered) change += m.Thrust / Math.Max(1f, mass);
                if (lit > 0f) lit -= Step;
                else if (burn > 0f) { burn -= Step; mass -= m.FuelRate * Step; }
                mv = Math.Max(1f, mv + change * Step);
                if (!powered && lit <= 0f && m.Age + t > 2f && (mv < m.DeadSpeed || closing <= 0f)) { seconds = t; return true; }
                // move both, keeping the missile relative to us
                x += (dx * mv - ux) * Step;
                y += (dy * mv - uy) * Step;
                z += (dz * mv - uz) * Step;
                altitude = Math.Max(0f, altitude + uy * Step);
                trackX += ux * Step;
                trackZ += uz * Step;
            }
            seconds = Horizon;
            return false;
        }

        static readonly Threat[] One = new Threat[1];

        /// <summary>The least the pilot has to do. Every escape must also work with the missile dragging less than we think.</summary>
        internal static Plan Choose(Missile m, in State s)
        {
            One[0] = new Threat { Body = m, At = s };
            return ChooseGroup(One, 1).Plan;
        }

        static int Bits(uint mask)
        {
            int n = 0;
            for (; mask != 0; mask &= mask - 1) n++;
            return n;
        }

        /// <summary>Which of the threats this course beats, turning away offsetDeg off straight away after delay seconds, and
        /// the slowest of them and lowest clearance.</summary>
        static uint Beats(Threat[] threats, int count, int course, float delay, float offset, out float seconds, out float clearance)
        {
            uint mask = 0;
            seconds = 0f;
            clearance = float.PositiveInfinity;
            // Every interceptor must be scored against the same actual flight path.
            // The lead entry defines the heading the cockpit will display.
            float away = GroupAway(threats, count, offset);
            for (int i = 0; i < count; i++)
            {
                var hard = threats[i].Body;
                hard.DragScale *= Pessimism;
                var at = threats[i].At;
                if (!EscapeOnHeading(hard, at, course, delay, away, out float t, out float c)) continue;
                mask |= 1u << i;
                if (t > seconds) seconds = t;
                if (c < clearance) clearance = c;
            }
            return mask;
        }

        /// <summary>One answer for every missile at once: the least action that beats them all, or when none does the one that
        /// beats the most, and never one that loses a missile that holding course already beats. With terrain, headings off
        /// straight away are tried when the way directly away meets a hill, and a dive stops above the ground it would reach.</summary>
        internal static GroupPlan ChooseGroup(Threat[] threats, int count)
        {
            count = Math.Min(Math.Min(count, threats.Length), MaxThreats);
            var group = new GroupPlan { Count = count };
            group.Plan.Clearance = float.PositiveInfinity;
            if (count <= 0) return group;
            uint all = (1u << count) - 1;
            uint hold = Beats(threats, count, 0, 0f, 0f, out float seconds, out float clearance);
            if (hold == all)
            {
                group.Plan = new Plan { Answer = Answer.Holding, Seconds = seconds, Clearance = clearance };
                group.Escaped = count;
                group.EscapedMask = all;
                return group;
            }
            group.Escaped = Bits(hold);
            group.EscapedMask = hold;
            group.Plan.Seconds = seconds;
            bool terrain = threats[0].At.Ground != null;
            int bestCourse = 0, offsets = terrain ? Offsets.Length : 1;
            float bestOffset = 0f;
            uint best = hold;
            for (int o = 0; o < offsets && best != all; o++)
                for (int course = 1; course <= 2 && best != all; course++)
                {
                    uint mask = Beats(threats, count, course, 0f, Offsets[o], out _, out _);
                    if ((mask & hold) != hold || Bits(mask) <= Bits(best)) continue;     // never lose one we already beat
                    best = mask; bestCourse = course; bestOffset = Offsets[o];
                }
            if (bestCourse == 0) return group;
            var plan = new Plan { Answer = bestCourse == 1 ? Answer.Run : Answer.Dive, OffsetDeg = bestOffset };
            Beats(threats, count, bestCourse, 0f, bestOffset, out plan.Seconds, out plan.Clearance);
            for (float wait = 1f; wait <= MaxWait; wait++)
            {
                // the pilot turns a moment after the count reaches zero: the wait shown must still work ReactSpare later
                if (Beats(threats, count, bestCourse, wait + ReactSpare, bestOffset, out float later, out float low) != best) break;
                plan.Wait = wait;
                plan.Seconds = later;
                plan.Clearance = low;
            }
            group.Plan = plan;
            group.Escaped = Bits(best);
            group.EscapedMask = best;
            return group;
        }

        /// <summary>Learn how this missile really slows: the measured loss against the predicted one, taken gently.</summary>
        internal static float Learn(float scale, float predictedLoss, float measuredLoss)
        {
            if (predictedLoss < 3f || measuredLoss <= 0f) return scale;
            float now = scale * measuredLoss / predictedLoss;
            return Math.Max(0.7f, Math.Min(1.6f, scale + (now - scale) * 0.25f));
        }
    }
}
