using System;

namespace NukeOps.NX
{
    /// <summary>One course against several missiles at once. A heat seeker being outrun and a radar missile that has just gone
    /// active each have a good answer, and flown one after the other those answers undo each other: the notch turns us back in
    /// front of the heat seeker. So every course worth flying is flown forward against all of them, also those not closing at the
    /// moment, and the one most likely to survive them all wins. The automatic defences count for what the course leaves over.
    /// No Unity types.</summary>
    internal static class JointRules
    {
        internal enum Leg : byte { None, Hold, Notch, Run, Dive, Beam, Mask }

        internal struct Foe
        {
            internal RunRules.Threat Threat;        // its body, and where it is relative to us
            internal bool Radar, Heat;
            internal float Notch;                   // how surely it loses us while we fly across its view, 0..1
            internal bool Blind;                    // it cannot see us now on any course (jammed, or we are too small)
            internal float ActiveAt;                // metres at which its own radar starts looking; infinity: it looks now
            internal bool FromLauncher;             // semi-active: it is the launcher's radar that has to lose us
            internal float EyeX, EyeZ;              // that radar relative to us
            internal float Kit;                     // how surely the automatic defences beat it with no help from the course
            internal float Flares;                  // the little that flares gain when it arrives from the side
        }

        internal struct Plan
        {
            internal bool Valid;
            internal Leg Kind, Next;                // the move to fly now, and the one after it (None: no second move)
            internal int For;                       // whose notch, beam or hiding place it is; -1 for running
            internal float Heading, NextHeading, NextIn;    // degrees; seconds until the second move
            internal float Seconds, Clearance, Score;
            internal uint First, Flown;             // bit per foe: beaten by this move alone; by both moves
        }

        struct Way
        {
            internal Leg Kind, Next;
            internal int For, NextFor;
            internal float Heading;                 // radians
            internal float NextSide;                // notch second: which beam (+1 / -1)
            internal bool OnTime;                   // the second move starts when NextFor leaves just time enough for it, not when For is beaten
        }

        internal const float Step = 0.2f, Horizon = 40f, React = 0.5f, NotchBand = 60f, NotchNeed = 2.5f, NotchSpare = 2f, Lean = 8f,
            TerrainSeconds = 12f, Outrun = 0.95f, SecondMove = 0.9f, Least = 0.05f, LaterWeight = 0.85f, Keep = 0.12f, KeepWithin = 25f,
            TurnCost = 0.04f, Counts = 0.5f, NarrowCost = 0.15f, NarrowM = 1000f;
        const float Rad = (float)(Math.PI / 180.0);
        const int Max = RunRules.MaxThreats;

        static readonly float[] x = new float[Max], y = new float[Max], z = new float[Max], v = new float[Max], mass = new float[Max],
            burn = new float[Max], lit = new float[Max], hidden = new float[Max], ex = new float[Max], ez = new float[Max];
        static readonly float[] odds = new float[Max], weight = new float[Max];

        static float Wrap(float a) => (float)Math.IEEERemainder(a, 2.0 * Math.PI);

        /// <summary>The best course, or Valid false when no course beats any of them (then the rules for one missile stand).
        /// maskFor / maskHeading / maskSeconds: ground that hides us from one of them, or maskFor -1. held: the plan on the visor.</summary>
        internal static Plan Choose(Foe[] foes, int count, in Plan held, int maskFor = -1, float maskHeading = 0f, float maskSeconds = 0f)
        {
            count = Math.Min(Math.Min(count, foes.Length), Max);
            var best = new Plan { For = -1, Score = float.NegativeInfinity };
            if (count < 2) return best;
            Weigh(foes, count);
            var own = foes[0].Threat.At;
            float heading = (float)Math.Atan2(own.Ux, own.Uz);
            uint all = (1u << count) - 1;

            Try(foes, count, new Way { Kind = Leg.Hold, For = -1, Heading = heading }, held, maskSeconds, ref best);
            if (maskFor >= 0 && maskFor < count)
                Try(foes, count, new Way { Kind = Leg.Mask, For = maskFor, Heading = maskHeading * Rad }, held, maskSeconds, ref best);
            float away = Away(foes, count, all);
            foreach (float offset in RunRules.Offsets) Runs(foes, count, away + offset * Rad, held, ref best);
            for (int i = 0; i < count; i++)
            {
                float bearing = (float)Math.Atan2(foes[i].Threat.At.X, foes[i].Threat.At.Z);
                Runs(foes, count, bearing + (float)Math.PI, held, ref best);
                if (foes[i].Heat && foes[i].Flares > 0f)
                    for (int side = -1; side <= 1; side += 2)
                        Try(foes, count, new Way { Kind = Leg.Beam, For = i, Heading = bearing + side * 90f * Rad }, held, 0f, ref best);
                if (!foes[i].Radar || foes[i].Notch <= 0f || foes[i].Blind) continue;
                if (foes[i].FromLauncher) bearing = (float)Math.Atan2(foes[i].EyeX, foes[i].EyeZ);
                for (int side = -1; side <= 1; side += 2)
                {
                    // The notch is some ten degrees wide each way: leaning inside it can be what keeps the other missile behind.
                    for (int lean = -1; lean <= 1; lean++)
                    {
                        var way = new Way { Kind = Leg.Notch, For = i, NextFor = -1, Heading = bearing + (side * 90f + lean * Lean) * Rad };
                        Try(foes, count, way, held, 0f, ref best);
                        way.Next = Leg.Run;
                        Try(foes, count, way, held, 0f, ref best);
                        way.Next = Leg.Dive;
                        Try(foes, count, way, held, 0f, ref best);
                    }
                    // Run from the others first and notch this one when it gets close.
                    float others = Away(foes, count, all & ~(1u << i));
                    var late = new Way { Kind = Leg.Run, For = -1, Heading = others, Next = Leg.Notch, NextFor = i, NextSide = side, OnTime = true };
                    Try(foes, count, late, held, 0f, ref best);
                    late.Kind = Leg.Dive;
                    Try(foes, count, late, held, 0f, ref best);
                }
            }
            best.Valid = best.Flown != 0;
            return best;
        }

        static void Runs(Foe[] foes, int count, float heading, in Plan held, ref Plan best)
        {
            Try(foes, count, new Way { Kind = Leg.Run, For = -1, Heading = heading }, held, 0f, ref best);
            Try(foes, count, new Way { Kind = Leg.Dive, For = -1, Heading = heading }, held, 0f, ref best);
        }

        // The sooner missile counts a little more: beating it buys the time to deal with the next one.
        static void Weigh(Foe[] foes, int count)
        {
            for (int i = 0; i < count; i++)
            {
                int sooner = 0;
                for (int k = 0; k < count; k++) if (Arrives(foes[k]) < Arrives(foes[i])) sooner++;
                weight[i] = (float)Math.Pow(LaterWeight, sooner);
            }
        }

        static float Arrives(in Foe f)
        {
            var s = f.Threat.At;
            float r = (float)Math.Sqrt(s.X * s.X + s.Y * s.Y + s.Z * s.Z);
            float closing = r > 0f ? -((s.Vx - s.Ux) * s.X + (s.Vy - s.Uy) * s.Y + (s.Vz - s.Uz) * s.Z) / r : 0f;
            return closing > 0f ? r / closing : float.PositiveInfinity;
        }

        static float Away(Foe[] foes, int count, uint of)
        {
            float sx = 0f, sz = 0f;
            for (int i = 0; i < count; i++)
            {
                if ((of & (1u << i)) == 0) continue;
                var s = foes[i].Threat.At;
                float r = (float)Math.Sqrt(s.X * s.X + s.Z * s.Z);
                if (r < 1f) continue;
                sx += s.X / r; sz += s.Z / r;
            }
            return (float)Math.Atan2(-sx, -sz);
        }

        static float AwayNow(int count, uint alive)
        {
            float sx = 0f, sz = 0f;
            for (int i = 0; i < count; i++)
            {
                if ((alive & (1u << i)) == 0) continue;
                float r = (float)Math.Sqrt(x[i] * x[i] + z[i] * z[i]);
                if (r < 1f) continue;
                sx += x[i] / r; sz += z[i] / r;
            }
            return (float)Math.Atan2(-sx, -sz);
        }

        static void Try(Foe[] foes, int count, in Way way, in Plan held, float maskSeconds, ref Plan best)
        {
            var plan = Fly(foes, count, way, maskSeconds);
            if (plan.Clearance < 0f) return;                    // into the ground
            float score = 0f;
            for (int i = 0; i < count; i++)
            {
                float lives = 1f - (1f - odds[i]) * (1f - foes[i].Kit);
                score += weight[i] * (float)Math.Log(Math.Max(Least, lives));
            }
            var own = foes[0].Threat.At;
            score -= TurnCost * Math.Abs(Wrap(way.Heading - (float)Math.Atan2(own.Ux, own.Uz))) / (float)Math.PI;
            if (held.Valid && held.Kind == way.Kind && held.For == way.For && Math.Abs(Wrap(way.Heading - held.Heading * Rad)) < KeepWithin * Rad) score += Keep;
            if (score <= best.Score) return;
            plan.Score = score;
            best = plan;
        }

        /// <summary>Fly one way out against every missile. Each missile holds the collision course (a constant bearing, its turns
        /// free of charge), which favours the missile; its drag is taken RunRules.Pessimism lower than we think.</summary>
        static Plan Fly(Foe[] foes, int count, in Way way, float maskSeconds)
        {
            var own = foes[0].Threat.At;
            float ux = own.Ux, uy = own.Uy, uz = own.Uz, altitude = own.Altitude, trackX = 0f, trackZ = 0f;
            float heading = (float)Math.Atan2(ux, uz), speed = (float)Math.Sqrt(ux * ux + uy * uy + uz * uz), goal = way.Heading;
            bool terrain = own.Ground != null, dive = way.Kind == Leg.Dive, turning = way.Kind != Leg.Hold;
            uint alive = 0, first = 0, flown = 0;
            var plan = new Plan { Kind = way.Kind, Next = Leg.None, For = way.For, Heading = TalosRules.Heading(way.Heading / Rad),
                Clearance = float.PositiveInfinity };
            for (int i = 0; i < count; i++)
            {
                var s = foes[i].Threat.At; var b = foes[i].Threat.Body;
                x[i] = s.X; y[i] = s.Y; z[i] = s.Z; v[i] = Math.Max(1f, b.Speed); mass[i] = b.Mass; burn[i] = b.Burn; lit[i] = b.Delay;
                hidden[i] = 0f; odds[i] = 0f; ex[i] = foes[i].EyeX; ez[i] = foes[i].EyeZ;
                alive |= 1u << i;
            }
            bool second = false, last = way.Next == Leg.None;
            float hard = RunRules.HardClear, ahead = 0f;
            int tick = 0;
            for (float t = 0f; t < Horizon && alive != 0; t += Step, tick++)
            {
                if (terrain && t <= TerrainSeconds && tick % 5 == 0)
                {
                    float here = altitude - Ground(own, trackX, trackZ), next = altitude + uy - Ground(own, trackX + ux, trackZ + uz);
                    if (tick == 0) hard = Math.Max(5f, Math.Min(RunRules.HardClear, here - RunRules.LowSlack));
                    plan.Clearance = Math.Min(plan.Clearance, here);
                    if (here < hard || next < hard) { plan.Clearance = -1f; return plan; }
                    if (dive) ahead = Math.Max(Ground(own, trackX + ux, trackZ + uz), Ground(own, trackX + 3f * ux, trackZ + 3f * uz));
                }
                bool settled = true;
                if (turning && t >= React)
                {
                    float turn = Wrap(goal - heading), rate = RunRules.TurnG * 9.81f / Math.Max(speed, 100f) * Step;
                    heading += Math.Max(-rate, Math.Min(rate, turn));
                    settled = Math.Abs(turn) <= rate;
                    float floor = terrain ? ahead + RunRules.ClearAbove + RunRules.PullOutDrop(Math.Max(speed, RunRules.DiveTop)) : own.Floor;
                    bool down = dive && altitude > floor;
                    float sin = down ? -RunRules.DiveSin : 0f;
                    speed = Math.Min(Math.Max(speed, down ? RunRules.DiveTop : RunRules.TopSpeed),
                        speed + (RunRules.Accel + (down ? 9.81f * RunRules.DiveSin * 0.5f : 0f)) * Step);
                    float flat = speed * (float)Math.Sqrt(1f - sin * sin);
                    ux = (float)Math.Sin(heading) * flat; uz = (float)Math.Cos(heading) * flat; uy = speed * sin;
                }
                else if (turning) settled = false;

                for (int i = 0; i < count; i++)
                {
                    uint bit = 1u << i;
                    if ((alive & bit) == 0) continue;
                    float range = (float)Math.Sqrt(x[i] * x[i] + y[i] * y[i] + z[i] * z[i]);
                    if (range <= RunRules.HitRange) { Arrive(foes[i], i, ux, uy, uz, range); alive &= ~bit; continue; }
                    float dx = -x[i] / range, dy = -y[i] / range, dz = -z[i] / range, along = dx * ux + dy * uy + dz * uz;
                    float win = 0f;
                    if (foes[i].Radar && foes[i].Notch > 0f && (range <= foes[i].ActiveAt || foes[i].FromLauncher))
                    {
                        float radial = Math.Abs(along);
                        if (foes[i].FromLauncher)
                        {
                            float far = (float)Math.Sqrt(ex[i] * ex[i] + ez[i] * ez[i]);
                            radial = far > 1f ? Math.Abs(ex[i] * ux + ez[i] * uz) / far : 0f;
                        }
                        hidden[i] = foes[i].Blind || radial < NotchBand ? hidden[i] + Step : 0f;
                        if (hidden[i] >= NotchNeed) win = foes[i].Notch;
                    }
                    if (way.Kind == Leg.Mask && i == way.For && t >= maskSeconds) win = 0.9f;
                    float across = speed * speed - along * along, reach = v[i] * v[i] - across;
                    float closing = (reach > 0f ? (float)Math.Sqrt(reach) : 0f) - along;
                    bool powered = lit[i] <= 0f && burn[i] > 0f, spent = !powered && lit[i] <= 0f && foes[i].Threat.Body.Age + t > 2f;
                    // Slower than we run away is only the end of it while we keep running.
                    if (win <= 0f && spent && (v[i] < foes[i].Threat.Body.DeadSpeed || (last && settled && closing <= 0f)))
                        win = Outrun - NarrowCost * Math.Max(0f, 1f - range / NarrowM);        // a close shave is worth less
                    if (win > 0f)
                    {
                        odds[i] = second ? win * SecondMove : win;
                        alive &= ~bit;
                        if (win < Counts) continue;         // a chance, but not one to call a missile beaten for
                        flown |= bit;
                        if (!second) first |= bit;
                        plan.Seconds = t;
                        continue;
                    }
                    if (closing > 0f && closing * Step >= range - RunRules.HitRange) { Arrive(foes[i], i, ux, uy, uz, range); alive &= ~bit; continue; }
                    var body = foes[i].Threat.Body;
                    body.DragScale *= RunRules.Pessimism;
                    float change = -RunRules.Slowing(body, v[i], mass[i], altitude) - 9.81f * dy;
                    if (powered) change += body.Thrust / Math.Max(1f, mass[i]);
                    if (lit[i] > 0f) lit[i] -= Step;
                    else if (burn[i] > 0f) { burn[i] -= Step; mass[i] -= body.FuelRate * Step; }
                    v[i] = Math.Max(1f, v[i] + change * Step);
                    x[i] += dx * closing * Step; y[i] += dy * closing * Step; z[i] += dz * closing * Step;
                    ex[i] -= ux * Step; ez[i] -= uz * Step;
                }
                altitude = Math.Max(0f, altitude + uy * Step);
                trackX += ux * Step; trackZ += uz * Step;

                if (last || alive == 0) continue;
                bool switchNow = way.OnTime ? (alive & (1u << way.NextFor)) == 0 || Close(way, foes, ux, uy, uz, speed, heading)
                    : (alive & (1u << way.For)) == 0;
                if (!switchNow) continue;
                if (way.OnTime && (alive & (1u << way.NextFor)) == 0) { last = true; continue; }     // nothing left to notch
                second = last = true;
                turning = true;
                dive = way.Next == Leg.Dive;
                goal = way.Next != Leg.Notch ? AwayNow(count, alive) : Beam(way, foes);
                plan.Next = way.Next;
                plan.NextIn = t + Step;
                plan.NextHeading = TalosRules.Heading(goal / Rad);
            }
            plan.First = first;
            plan.Flown = flown;
            return plan;
        }

        // It gets here. Coming in from the side flares still have some chance with a heat seeker.
        static void Arrive(in Foe f, int i, float ux, float uy, float uz, float range)
        {
            if (!f.Heat || f.Flares <= 0f || range < 1f) return;
            float speed = (float)Math.Sqrt(ux * ux + uy * uy + uz * uz), along = Math.Abs(x[i] * ux + y[i] * uy + z[i] * uz) / range;
            if (along < 0.5f * speed) odds[i] = f.Flares;
        }

        static float Beam(in Way way, Foe[] foes)
        {
            int i = way.NextFor;
            return (foes[i].FromLauncher ? (float)Math.Atan2(ex[i], ez[i]) : (float)Math.Atan2(x[i], z[i])) + way.NextSide * 90f * Rad;
        }

        // Is it time to turn to the beam: the turn, the time it takes to lose us, and something to spare.
        static bool Close(in Way way, Foe[] foes, float ux, float uy, float uz, float speed, float heading)
        {
            int i = way.NextFor;
            float lead = Math.Abs(Wrap(Beam(way, foes) - heading)) * Math.Max(speed, 100f) / (RunRules.TurnG * 9.81f) + NotchNeed + NotchSpare;
            float range = (float)Math.Sqrt(x[i] * x[i] + y[i] * y[i] + z[i] * z[i]);
            if (range < 1f) return true;
            float along = -(x[i] * ux + y[i] * uy + z[i] * uz) / range, reach = v[i] * v[i] - speed * speed + along * along;
            float closing = (reach > 0f ? (float)Math.Sqrt(reach) : 0f) - along;
            return closing > 0f && range / closing <= lead;
        }

        static float Ground(in RunRules.State s, float dx, float dz)
        {
            float g = s.Ground.Height(s.PosX + dx, s.PosZ + dz);
            return float.IsNaN(g) ? Math.Max(0f, s.Floor - 150f) : g;
        }

        internal static int Bits(uint mask)
        {
            int n = 0;
            for (; mask != 0; mask &= mask - 1) n++;
            return n;
        }

        /// <summary>How surely the beam makes this radar lose us, from the game's own return formula (ArgusRadar).</summary>
        internal static float NotchOdds(NotchAdvice advice) =>
            advice == NotchAdvice.Hidden || advice == NotchAdvice.Jam || advice == NotchAdvice.Turn ? 0.85f
            : advice == NotchAdvice.TurnJam ? 0.75f : advice == NotchAdvice.Low ? 0.5f : 0.3f;

        /// <summary>Which automatic defence has the missiles this move does not beat: "DIRCM ON IR", at most two of them; null
        /// when none. all: every one of them is covered. by and type: per foe, by null when nothing covers it.</summary>
        internal static string Cover(string[] by, string[] type, int count, uint first, out bool all)
        {
            string words = null;
            int named = 0;
            all = true;
            for (int i = 0; i < count; i++)
            {
                if ((first & (1u << i)) != 0) continue;
                if (by[i] == null) { all = false; continue; }
                string one = by[i] + " ON " + type[i];
                if (named == 2 || (words != null && words.Contains(one))) continue;
                words = words == null ? one : words + ", " + one;
                named++;
            }
            return words;
        }

        /// <summary>What the visor adds to the move: how many missiles it beats and who has the rest. Only when neither this move
        /// nor the automatic defences can take the rest, the move that follows.</summary>
        internal static string Words(in Plan plan, int count, string cover, bool covered)
        {
            if (!plan.Valid) return "";
            int beats = Bits(plan.First);
            if (!covered && plan.Next != Leg.None && plan.Flown != plan.First)
                return "  THEN " + (plan.Next == Leg.Notch ? "NOTCH " : "DRAG ") + ((int)Math.Round(plan.NextHeading) % 360).ToString("000")
                    + " IN " + Math.Max(1, (int)Math.Round(plan.NextIn)) + "s";
            return "  DEFEATS " + beats + "/" + count + (beats < count && cover != null ? " - " + cover : "");
        }
    }
}
