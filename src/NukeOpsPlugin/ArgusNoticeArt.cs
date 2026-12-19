using System;

namespace NukeOps.NX
{
    // Coordinates are in display pixels from the top left. Both renderers use the same
    // paths so the small cockpit symbols retain the visor's silhouette.
    internal static class ArgusNoticeArt
    {
        internal const int Width = 180, Height = 42, PanelWidth = 88, PanelHeight = 42;
        internal const int Segments = 8;
        internal enum Ink { Rule, Accent, White }
        internal interface Surface
        {
            void Quad(Ink ink, float ax, float ay, float bx, float by, float cx, float cy, float dx, float dy);
        }

        internal static string Title(FlightNotice n, bool small)
        {
            switch (n)
            {
                case FlightNotice.GearUp:
                case FlightNotice.GearDown: return small ? "GEAR" : "LANDING GEAR";
                case FlightNotice.HookUp:
                case FlightNotice.HookDown: return small ? "HOOK" : "TAILHOOK";
                case FlightNotice.HomeLost:
                case FlightNotice.HomeFound: return small ? "RTB" : "RETURN ROUTE";
                default: return small ? "ARGUS" : n == FlightNotice.Full ? "ARGUS  /  FULL" : "ARGUS  /  COMBAT";
            }
        }

        internal const int TitlePx = 12, StatePx = 14, PanelTitlePx = 10, PanelStatePx = 11;

        // distance: the game's own distance reading for the visor ("38km"); without it the MFD form ("38.2 KM").
        internal static string Detail(FlightNotice n, GearPosition gear, bool? hook, ArgusState state, string distance = null)
        {
            switch (n)
            {
                case FlightNotice.GearDown:
                case FlightNotice.GearUp:
                    return !hook.HasValue ? "LANDING GEAR" : hook.Value ? "HOOK DOWN" : "HOOK UP";
                case FlightNotice.HookDown:
                case FlightNotice.HookUp:
                    return gear == GearPosition.Down ? "GEAR DOWN" :
                        gear == GearPosition.Up ? "GEAR UP" : "GEAR TRANSIT";
                case FlightNotice.HomeFound:
                    if (!state.HasDestination || !(state.RtbDistanceM >= 0 && state.RtbDistanceM < 1000000)
                        || !(state.RtbHeadingDeg >= -360 && state.RtbHeadingDeg <= 360)) return "RETURN ROUTE";
                    int heading = ((int)Math.Round(state.RtbHeadingDeg)+360)%360;
                    // The visor caret's words ("RTB 090" then the range); the game's HUD font has no degree sign.
                    return distance != null ? "RTB " + heading.ToString("000") + "  " + distance
                        : string.Format(System.Globalization.CultureInfo.InvariantCulture,
                            "RTB {0:000}  {1:0.#} KM", heading, state.RtbDistanceM/1000f);
                default: return Title(n,false);
            }
        }

        internal static string Status(FlightNotice n, bool small)
        {
            switch (n)
            {
                case FlightNotice.GearDown: return small ? "DOWN" : "GEAR DOWN";
                case FlightNotice.GearUp: return small ? "UP" : "GEAR UP";
                case FlightNotice.HookDown: return small ? "DOWN" : "HOOK DOWN";
                case FlightNotice.HookUp: return small ? "UP" : "HOOK UP";
                case FlightNotice.HomeLost: return small ? "NO BASE" : "NO BASE FOUND";
                case FlightNotice.HomeFound: return small ? "READY" : "BASE FOUND";
                case FlightNotice.Full: return small ? "FULL" : "FLIGHT CUES ON";
                case FlightNotice.Combat: return small ? "COMBAT" : "CUES REDUCED";
                default: return null;
            }
        }

        static void Box(Surface s, Ink ink, float x, float y, float w, float h) =>
            s.Quad(ink, x,y, x+w,y, x+w,y+h, x,y+h);

        static void Line(Surface s, Ink ink, float x, float y, float u, float v, float width)
        {
            float dx = u-x, dy = v-y;
            float k = width * 0.5f / (float)Math.Sqrt(dx*dx + dy*dy);
            float a = dy*k, b = -dx*k;
            s.Quad(ink, x+a,y+b, u+a,v+b, u-a,v-b, x-a,y-b);
        }

        internal static void Draw(Surface s, FlightNotice n, bool small, int remaining)
        {
            if (n == FlightNotice.None) return;
            // The MFD has its own bezel. On the visor leave the sky visible between strokes.

            // Time left: a level row of segments under the text that empties left to right (an upright column read as gear travel).
            float x0 = small ? 32 : 49, x1 = small ? PanelWidth - 4 : Width - 6, y = (small ? PanelHeight : Height) - 3;
            float step = (x1 - x0) / Segments;
            for (int i = 0; i < Segments; i++)
                Box(s, Segments - 1 - i < remaining ? Ink.Accent : Ink.Rule, x0 + i * step, y, step - 1.5f, 1.5f);
            Glyph(s, n, small);
        }

        static void Glyph(Surface s, FlightNotice n, bool small)
        {
            float x = small ? 14 : 20, y = 21;
            float k = small ? .65f : .96f;
            void Stroke(float a, float b, float c, float d, Ink ink = Ink.Accent, float width = 1.65f) =>
                Line(s, ink, x+a*k,y+b*k, x+c*k,y+d*k, Math.Max(1f,width*k));
            void Block(float a,float b,float w,float h,Ink ink = Ink.Accent) =>
                Box(s,ink,x+a*k,y+b*k,w*k,h*k);
            void Ring(float a, float b, float radius, Ink ink)
            {
                float u=a+radius,v=b;
                for (int i=1;i<=12;i++)
                {
                    double angle=i*Math.PI/6;
                    float p=a+radius*(float)Math.Cos(angle), q=b+radius*(float)Math.Sin(angle);
                    Stroke(u,v,p,q,ink,1.9f);
                    u=p; v=q;
                }
            }
            switch (n)
            {
                case FlightNotice.GearDown:
                case FlightNotice.GearUp:
                    // Fixed frontal silhouette. Only the undercarriage changes position.
                    for (int side=-1; side<=1; side+=2)
                    {
                        Stroke(0,-12,side*4,-8,Ink.White);
                        Stroke(side*4,-8,side*6,-3,Ink.White);
                        Stroke(side*6,-3,side*3,0,Ink.White);
                        Stroke(side*3,0,0,0,Ink.White);
                        Stroke(side*5,-6,side*19,-3,Ink.White,2.3f);
                        Stroke(side*6,-6,side*10,-15,Ink.White,2.2f);
                        Block(side*10-2,-3,4,3,Ink.White);
                        if (n==FlightNotice.GearDown)
                        {
                            Stroke(side*8,0,side*12,8);
                            Stroke(side*5,1,side*11,6,Ink.Rule);
                            Block(side*12-2,7,4,8);
                        }
                        else
                        {
                            Stroke(side*10,3,side*5,3,Ink.Rule);
                            Stroke(0,6,side*5,11);
                        }
                    }
                    if (n==FlightNotice.GearDown)
                    {
                        Stroke(0,0,0,9);
                        Block(-2,8,4,7);
                        Block(-16,17,32,1,Ink.Rule);
                    }
                    else Stroke(0,6,0,17);
                    break;
                case FlightNotice.HookDown:
                case FlightNotice.HookUp:
                    // Aft fuselage, swept fin, hinge and the actual hook profile.
                    Stroke(-18,-12,-1,-12,Ink.White);
                    Stroke(-1,-12,7,-18,Ink.White);
                    Stroke(7,-18,11,-18,Ink.White);
                    Stroke(11,-18,8,-10,Ink.White);
                    Stroke(8,-10,18,-8,Ink.White);
                    Stroke(18,-8,7,-5,Ink.White);
                    Stroke(7,-5,-8,-5,Ink.White);
                    Stroke(-8,-5,-18,-8,Ink.White);
                    Stroke(-18,-8,-18,-12,Ink.White);
                    Block(-13,-10,10,2,Ink.Rule);
                    Ring(-10,-1,2.5f,Ink.Accent);
                    if (n==FlightNotice.HookDown)
                    {
                        Stroke(-8,0,12,13,Ink.Accent,2.6f);
                        Stroke(12,12,10,16,Ink.Accent,2.6f);
                        Stroke(10,15,4,15,Ink.Accent,2.6f);
                        Stroke(4,15,2,11);
                        Stroke(-7,9,-2,9,Ink.Rule);
                    }
                    else
                    {
                        Stroke(-8,-1,15,-1,Ink.Accent,2.6f);
                        Stroke(15,-2,13,3);
                        Stroke(13,3,8,3);
                        Stroke(-9,6,-9,15);
                        Stroke(-9,6,-13,10);
                        Stroke(-9,6,-5,10);
                    }
                    Block(-17,18,34,1,Ink.Rule);
                    break;
                case FlightNotice.HomeLost:
                case FlightNotice.HomeFound:
                    // Perspective runway, threshold stripes and centerline.
                    Stroke(-17,17,-5,-16,Ink.White);
                    Stroke(17,17,5,-16,Ink.White);
                    Stroke(-6,-16,6,-16,Ink.White);
                    for(int i=0;i<3;i++)
                    {
                        Block(-12+i*4,11,2,6);
                        Block(10-i*4,11,2,6);
                    }
                    if (n==FlightNotice.HomeLost)
                    {
                        Stroke(-6,-6,6,6,Ink.Accent,3);
                        Stroke(-6,6,6,-6,Ink.Accent,3);
                    }
                    else
                    {
                        Block(-1,-12,2,4);
                        Block(-1,-4,2,5);
                        Block(-1,5,2,6);
                        Stroke(-18,-5,-13,0);
                        Stroke(-13,0,-18,5);
                        Stroke(18,-5,13,0);
                        Stroke(13,0,18,5);
                    }
                    break;
                default:
                    // Display aperture and the number of visible information layers.
                    for (int side=-1; side<=1; side+=2)
                    {
                        Stroke(side*17,-8,side*17,-15,Ink.White);
                        Stroke(side*18,-15,side*10,-15,Ink.White);
                        Stroke(side*17,8,side*17,15,Ink.White);
                        Stroke(side*18,15,side*10,15,Ink.White);
                        for(int i=0;i<3;i++)
                        {
                            Ink tone=i==1 || n==FlightNotice.Full ? Ink.Accent : Ink.Rule;
                            Stroke(side*12,-11+i*7,0,-6+i*7,tone,2.6f);
                        }
                    }
                    break;
            }
        }
    }
}