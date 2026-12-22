using System;
using System.Collections.Generic;

namespace NukeOps.NX
{
    // The very rare boot screen (player-facing Easter egg, 2026-12-20): one start in a hundred the startup checks turn into REACTOR RUN,
    // a short 3D trench run on the main screen. Our own design. Stick only: dodge the barriers, be lined up with the reactor port when the
    // bomb leaves, then pull up and out of the blast. Rules only, no Unity (test.py runs them). World units are metres, y up.
    internal sealed class BootRun
    {
        public const int OneIn = 100;
        public const float PlayFrom = 3f, Speed = 40f, TargetAt = 720f, ReleaseAt = TargetAt - 30f, Drop = .75f, Escape = 2f, Length = 27f;
        public const float Half = 10f, Depth = 8f, Aim = 12f, Climb = 16f, Dead = .08f, PortHalf = 1.8f, PortY = 2f, PullNeeded = .4f;
        public const int Lives = 3;
        public enum State { Run, Dropped, Destroyed, Missed, Caught, Crashed }

        internal struct Barrier { public float At, X0, X1, Y0, Y1; }

        internal readonly List<Barrier> Barriers = new List<Barrier>();
        internal float X, Y = 4.5f, Distance, Clock, Since, Pulled, Flash;       // Since: seconds in the present state
        internal readonly float PortX;
        internal State Now = State.Run;
        internal int Hits;
        internal float DropX, DropY;                                             // where the bomb left from

        internal BootRun(Random random)
        {
            PortX = (float)(random.NextDouble() * 6.0 - 3.0);
            for (float at = 90f; at < ReleaseAt - 60f; at += 46f)
            {
                var b = new Barrier { At = at, X0 = -Half, X1 = Half, Y0 = 0f, Y1 = Depth };
                switch (random.Next(4))
                {
                    case 0: b.Y1 = 3.8f; break;          // low: go over
                    case 1: b.Y0 = 4.2f; break;          // high: go under
                    case 2: b.X1 = 1f; break;            // left side blocked
                    default: b.X0 = -1f; break;          // right side blocked
                }
                Barriers.Add(b);
            }
        }

        static float Clamp(float v, float a, float b) => v < a ? a : v > b ? b : v;
        static float Push(float v) => Math.Abs(v) < Dead ? 0f : Clamp(v, -1f, 1f);
        void To(State s) { Now = s; Since = 0f; }

        // roll + = right; pitch is the game's sign, + = push: pulling climbs.
        internal void Step(float clock, float dt, float roll, float pitch)
        {
            Clock = clock;
            Flash = Math.Max(0f, Flash - dt);
            if (clock < PlayFrom) return;
            Since += dt;
            if (Now == State.Run)
            {
                X = Clamp(X + Push(roll) * Aim * dt, -Half + 1.2f, Half - 1.2f);
                Y = Clamp(Y - Push(pitch) * Aim * dt, 1f, Depth - 1f);
                float before = Distance;
                Distance += Speed * dt;
                foreach (var b in Barriers)
                    if (before < b.At && Distance >= b.At && X > b.X0 - .6f && X < b.X1 + .6f && Y > b.Y0 - .5f && Y < b.Y1 + .5f)
                    { Hits++; Flash = .35f; }
                if (Hits >= Lives) To(State.Crashed);
                else if (Distance >= ReleaseAt) { DropX = X; DropY = Y; To(State.Dropped); }
            }
            else if (Now == State.Dropped)
            {
                Distance = Math.Min(TargetAt - 8f, Distance + Speed * dt * (Since < Drop ? .5f : 0f));
                if (Push(pitch) < -.4f) { Pulled += dt; Y += Climb * dt; }
                if (Since >= Drop && Math.Abs(DropX - PortX) > PortHalf + .4f || Since >= Drop && Math.Abs(DropY - PortY) > PortHalf + .4f) To(State.Missed);
                else if (Since >= Escape) To(Pulled >= PullNeeded ? State.Destroyed : State.Caught);
            }
        }
    }
}
