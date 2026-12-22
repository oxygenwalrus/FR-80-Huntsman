using System;

namespace NukeOps.NX
{
    // REACTOR RUN on the main pane (0..768 x 0..378): a small perspective renderer on the boot screen's own quads, far to near.
    internal abstract partial class BootDrawing
    {
        internal BootRun Run;           // set on the one start in a hundred that plays it (BootRun.cs)

        const float ViewX = 384f, ViewY = 185f, Focal = 330f, Near = 2f, Far = 240f;
        const int Sky = 0x02060A, Haze = 0x0A1A14, Glow = 0x39E6FF;
        float camX, camY;

        // screen space, clipped to the pane, so nothing spills onto the other screens
        void Poly(int c, params float[] p)
        {
            var a = new System.Collections.Generic.List<float>(p);
            for (int edge = 0; edge < 4 && a.Count >= 6; edge++)
            {
                int axis = edge < 2 ? 0 : 1;
                float limit = edge == 0 ? 3f : edge == 1 ? 765f : edge == 2 ? 27f : 375f;
                bool low = edge == 0 || edge == 2;
                var o = new System.Collections.Generic.List<float>();
                for (int i = 0; i < a.Count; i += 2)
                {
                    int j = (i + 2) % a.Count;
                    float u = a[i + axis], v = a[j + axis];
                    bool uin = low ? u >= limit : u <= limit, vin = low ? v >= limit : v <= limit;
                    if (uin) { o.Add(a[i]); o.Add(a[i + 1]); }
                    if (uin != vin)
                    {
                        float k = (limit - u) / (v - u);
                        o.Add(a[i] + (a[j] - a[i]) * k); o.Add(a[i + 1] + (a[j + 1] - a[i + 1]) * k);
                    }
                }
                a = o;
            }
            int n = a.Count / 2;
            for (int i = 1; i + 1 < n; i += 2)
            {
                int k = Math.Min(i + 2, n - 1);
                Quad(c, a[0], a[1], a[i * 2], a[i * 2 + 1], a[i * 2 + 2], a[i * 2 + 3], a[k * 2], a[k * 2 + 1]);
            }
        }

        float SX(float x, float z) => ViewX + (x - camX) * Focal / z;
        float SY(float y, float z) => ViewY - (y - camY) * Focal / z;
        static int Fog(int c, float z) => Mix(c, Haze, (z - 20f) / (Far - 20f));

        void Face(int c, float x0, float y0, float z0, float x1, float y1, float z1, float x2, float y2, float z2, float x3, float y3, float z3)
            => Poly(c, SX(x0, z0), SY(y0, z0), SX(x1, z1), SY(y1, z1), SX(x2, z2), SY(y2, z2), SX(x3, z3), SY(y3, z3));

        void Edge3(int c, float x0, float y0, float z0, float x1, float y1, float z1, float weight = 1.4f)
        {
            float x = SX(x0, z0), y = SY(y0, z0), u = SX(x1, z1), v = SY(y1, z1);
            float a = u - x, b = v - y, k = .5f * weight / (float)Math.Sqrt(a * a + b * b + .00001f);
            Poly(c, x - b * k, y + a * k, u - b * k, v + a * k, u + b * k, v - a * k, x + b * k, y - a * k);
        }

        void Block(float x0, float x1, float y0, float y1, float z, int face, int rim)
        {
            Face(Fog(face, z), x0, y0, z, x1, y0, z, x1, y1, z, x0, y1, z);
            int c = Fog(rim, z);
            Edge3(c, x0, y0, z, x1, y0, z, 2f); Edge3(c, x1, y0, z, x1, y1, z, 2f);
            Edge3(c, x1, y1, z, x0, y1, z, 2f); Edge3(c, x0, y1, z, x0, y0, z, 2f);
            if (face != 0x3A2408) return;
            for (float s = x0 + 2.5f; s < x1; s += 2.5f) Edge3(c, s, y0, z, s, y1, z, 1f);
        }

        void Disc(float x, float y, float rx, int c, float ry = 0f)
        {
            if (ry <= 0f) ry = rx;
            var p = new float[36];
            for (int i = 0; i < 18; i++) { p[i * 2] = x + rx * Cos(i * 20f); p[i * 2 + 1] = y + ry * Sin(i * 20f); }
            Poly(c, p);
        }

        void Trench(BootRun g)
        {
            const float Slab = 12f, H = BootRun.Half, D = BootRun.Depth;
            int first = (int)(g.Distance / Slab);
            for (int i = first + (int)(Far / Slab); i >= first; i--)
            {
                float z0 = i * Slab - g.Distance, z1 = z0 + Slab;
                if (z1 <= Near || i * Slab >= BootRun.TargetAt) continue;
                z0 = Math.Max(Near, z0);
                z1 = Math.Min(z1, BootRun.TargetAt - g.Distance);
                if (z1 <= z0) continue;
                bool odd = (i & 1) == 0;
                // the surface above the trench, then floor and walls
                Face(Fog(0x101E18, z0), -H - 60, D, z0, -H, D, z0, -H, D, z1, -H - 60, D, z1);
                Face(Fog(0x101E18, z0), H, D, z0, H + 60, D, z0, H + 60, D, z1, H, D, z1);
                Face(Fog(odd ? 0x0E2A1C : 0x0A2015, z0), -H, 0, z0, H, 0, z0, H, 0, z1, -H, 0, z1);
                Face(Fog(odd ? 0x1B3A2A : 0x152F22, z0), -H, 0, z0, -H, D, z0, -H, D, z1, -H, 0, z1);
                Face(Fog(odd ? 0x1B3A2A : 0x152F22, z0), H, 0, z0, H, D, z0, H, D, z1, H, 0, z1);
                int line = Fog(Edge, z0);
                Edge3(line, -H, 0, z0, H, 0, z0);
                Edge3(line, -H, 0, z0, -H, D, z0); Edge3(line, H, 0, z0, H, D, z0);
                Edge3(line, -H, D, z0, -H, D, z1); Edge3(line, H, D, z0, H, D, z1);
                Edge3(line, -H, 0, z0, -H, 0, z1); Edge3(line, H, 0, z0, H, 0, z1);
                Edge3(Fog(Grid, z0), -H, D * .5f, z0, -H, D * .5f, z1); Edge3(Fog(Grid, z0), H, D * .5f, z0, H, D * .5f, z1);

                // machinery on the walls, floor strip lights and towers on the rim, set by the slab number so they stream past
                int seed = (i * 73 + 29) & 1023;
                for (int side = -1; side <= 1; side += 2)
                {
                    int s = side < 0 ? seed : seed >> 3;
                    float x = side * (H - .05f), lo = .6f + (s & 3), hi = lo + 1.2f + (s >> 2 & 3) * .6f;
                    float a = z0 + (z1 - z0) * .15f, b = z0 + (z1 - z0) * (.45f + (s >> 4 & 3) * .12f);
                    Face(Fog(0x274A38, a), x, lo, a, x, hi, a, x, hi, b, x, lo, b);
                    Edge3(Fog(Faint, a), x, hi, a, x, hi, b, 1f);
                    if ((s & 5) == 0) Face(Fog(Amber, a), x, hi - .5f, a, x, hi - .1f, a, x, hi - .1f, a + 1.2f, x, hi - .5f, a + 1.2f);
                    Edge3(Fog(Glow, z0), side * (H - 1.4f), .05f, a, side * (H - 1.4f), .05f, a + 2.5f, 2f);
                    if ((s & 3) == 1)
                        Block(side < 0 ? -H - 6f : H + 1f, side < 0 ? -H - 1f : H + 6f, D, D + 3f + (s >> 5 & 7), z1, 0x14241C, Faint);
                }
            }
        }

        void Reactor(BootRun g)
        {
            float z = BootRun.TargetAt - g.Distance;
            if (z <= Near || z > Far) return;
            const float H = BootRun.Half, D = BootRun.Depth, P = BootRun.PortHalf;
            float x = g.PortX, y = BootRun.PortY;
            Face(Fog(0x233F34, z), -H, 0, z, H, 0, z, H, D + 5, z, -H, D + 5, z);
            Edge3(Fog(Amber, z), -H, D + 5, z, H, D + 5, z, 2f);
            float pulse = .5f + .5f * Sin(t * 420f);
            Face(Mix(0x0B5C6E, Glow, pulse), x - P, y - P, z, x + P, y - P, z, x + P, y + P, z, x - P, y + P, z);
            for (float r = P; r <= P + 2.4f; r += .8f)
            {
                int c = r == P ? White : Fog(Amber, z);
                Edge3(c, x - r, y - r, z, x + r, y - r, z); Edge3(c, x + r, y - r, z, x + r, y + r, z);
                Edge3(c, x + r, y + r, z, x - r, y + r, z); Edge3(c, x - r, y + r, z, x - r, y - r, z);
            }
        }

        // the cloud after a hit, seen behind us as we climb away
        void Mushroom(float age)
        {
            float grow = Ease(age / 2f), x = 384f, ground = 318f, top = ground - 40f - 175f * grow, r = 24f + 62f * grow;
            int hot = Mix(0xFFFFFF, 0xFFB030, age / 1.6f), mid = Mix(0xFFD060, 0xD0501A, age / 2.2f), dark = Mix(0xD07020, 0x6A2410, age / 2.2f);
            Disc(x, ground - 60f, 130f + 230f * grow, Mix(0x40200A, Sky, age / 2.5f), 80f + 100f * grow);
            Box(3, ground, 762, 375 - ground, 0x160E08);
            Disc(x, ground, 70f + 170f * grow, dark, 10f + 16f * grow);                              // base surge
            for (int i = -3; i <= 3; i++) Disc(x + i * (20f + 28f * grow), ground - 4f, 14f + 12f * grow, i % 2 == 0 ? dark : mid, 10f + 9f * grow);
            Poly(mid, x - r * .75f, ground, x - r * .28f, (ground + top) * .5f, x + r * .28f, (ground + top) * .5f, x + r * .75f, ground);   // stem
            Poly(mid, x - r * .28f, (ground + top) * .5f, x - r * .5f, top, x + r * .5f, top, x + r * .28f, (ground + top) * .5f);
            Poly(hot, x - r * .12f, ground, x - r * .08f, top, x + r * .08f, top, x + r * .12f, ground);
            Disc(x, (ground + top) * .5f + 14f, r * .75f, dark, r * .14f);                           // collar
            Disc(x, top + r * .28f, r * 1.75f, dark, r * .55f);                                      // cap, underside first
            for (int i = -3; i <= 3; i++) Disc(x + i * r * .46f, top - (3 - Math.Abs(i)) * r * .13f, r * .55f, mid);
            for (int i = -2; i <= 2; i++) Disc(x + i * r * .4f, top - r * .22f - (2 - Math.Abs(i)) * r * .14f, r * .42f, Mix(mid, hot, .55f));
            Disc(x, top - r * .42f, r * .5f, hot, r * .34f);
            Arc(x, ground - 6f, 70f + 300f * grow, 190, 160, Mix(Amber, Sky, age / 2.5f), 3f);        // shock ring
            if (age < .35f) Box(3, 27, 762, 348, Mix(0xFFFFFF, 0xFFC060, age / .35f));               // the flash
        }

        void PaneA_Run()
        {
            var g = Run;
            Box(0, 0, 768, 378, Sky);
            camX = g.X; camY = g.Y;
            bool cloud = g.Now == BootRun.State.Destroyed;
            if (cloud) Mushroom(g.Since);
            else
            {
                Poly(0x07100C, 3, ViewY, 765, ViewY, 765, 375, 3, 375);
                Trench(g);
                Reactor(g);
                for (int i = g.Barriers.Count - 1; i >= 0; i--)
                {
                    var b = g.Barriers[i];
                    float z = b.At - g.Distance;
                    if (z > Near && z < Far) Block(b.X0, b.X1, b.Y0, b.Y1, z, 0x3A2408, Amber);
                }
                if (g.Now == BootRun.State.Dropped && g.Since < BootRun.Drop)
                {
                    float k = g.Since / BootRun.Drop, z = 6f + (BootRun.TargetAt - g.Distance - 6f) * k;
                    float bx = g.DropX + (g.PortX - g.DropX) * k * k, by = g.DropY - 1.5f + (BootRun.PortY - g.DropY + 1.5f) * k;
                    Disc(SX(bx, z), SY(by, z), 110f / z + 3f, White);
                    Disc(SX(bx, z), SY(by, z), 60f / z + 1f, Amber);
                }
            }
            if (g.Flash > 0f) FrameRect(3, 27, 762, 348, -1, Red);
            if (g.Flash > .2f) Box(3, 27, 762, 6, Red);
            if (g.Now == BootRun.State.Caught || g.Now == BootRun.State.Crashed)
                Box(3, 27, 762, 348, Mix(0xFFF2D0, 0x3A0A06, g.Since / 1.2f));

            // flight symbols
            if (g.Now == BootRun.State.Run || g.Now == BootRun.State.Dropped)
            {
                Line(360, ViewY, 374, ViewY, Green, 2f); Line(394, ViewY, 408, ViewY, Green, 2f);
                Line(374, ViewY, 384, ViewY + 8, Green, 2f); Line(384, ViewY + 8, 394, ViewY, Green, 2f);
            }
            FrameRect(3, 3, 762, 22, PanelFill, PBord);
            TextAt(12, 14, 12, Amber, "REACTOR RUN", -1, true);
            float to = Math.Max(0f, BootRun.ReleaseAt - g.Distance);
            TextAt(384, 14, 11, Dim, g.Now == BootRun.State.Run ? "RELEASE IN " + ((int)to).ToString("000") + " M" : "BOMB AWAY", 0, true);
            string hull = "";
            for (int i = 0; i < BootRun.Lives; i++) hull += i < BootRun.Lives - g.Hits ? "■ " : "□ ";
            TextAt(756, 14, 12, g.Hits == 0 ? Mid : Amber, "HULL " + hull, 1, true);

            if (g.Clock < BootRun.PlayFrom)
            {
                FrameRect(164, 250, 440, 76, Bg, Mid);
                TextAt(384, 270, 17, Green, "PUT THE BOMB DOWN THE REACTOR PORT", 0, true);
                TextAt(384, 292, 12, Dim, "STICK STEERS  //  LINE UP ON THE PORT  //  THEN PULL UP", 0);
                TextAt(384, 310, 12, Amber, "DODGE THE BARRIERS", 0, true);
            }
            else if (g.Now == BootRun.State.Run && to < 130f) TextAt(384, 62, 16, Glow, "LINE UP ON THE PORT", 0, true);
            else if (g.Now == BootRun.State.Dropped && (int)(g.Since * 8) % 2 == 0) TextAt(384, 90, 30, Red, "PULL UP", 0, true);
            else if (g.Now == BootRun.State.Destroyed) Verdict("REACTOR DESTROYED", "AND YOU LIVED", Green);
            else if (g.Now == BootRun.State.Missed) Verdict("MISSED THE PORT", "COMMAND WOULD LIKE A WORD", Amber);
            else if (g.Now == BootRun.State.Caught) Verdict("CAUGHT IN YOUR OWN BLAST", "NEXT TIME, PULL UP", Amber);
            else if (g.Now == BootRun.State.Crashed) Verdict("AIRFRAME LOST", "SIMULATED, FORTUNATELY", Amber);
        }

        void Verdict(string title, string sub, int colour)
        {
            FrameRect(204, 306, 360, 62, Bg, colour);
            TextAt(384, 328, 19, colour, title, 0, true);
            TextAt(384, 352, 12, White, sub, 0, true);
        }
    }
}
