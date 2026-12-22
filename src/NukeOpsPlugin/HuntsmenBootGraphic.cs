using System;
using System.Collections.Generic;
#if !BOOT_PREVIEW
using UnityEngine;
using UnityEngine.UI;
#endif

namespace NukeOps.NX
{
#if !BOOT_PREVIEW
    // Batch all vector geometry into one mesh. Keep text in a reusable pool so
    // Unity rasterizes the cockpit font at the tac camera's supersampled resolution.
    public sealed class HuntsmenBootGraphic : MaskableGraphic
    {
        readonly List<Text> labels = new List<Text>();
        readonly List<UIVertex> vertices = new List<UIVertex>(16000);
        Font face;
        Panel drawing;
        int used;

        internal void Init(Font font) { face = font; drawing = new Panel(this); drawing.Extra = BootJokes.Roll(new System.Random()); }

        internal BootRun Run { set { drawing.Run = value; } }

        internal void Tick(float time)
        {
            vertices.Clear();
            used = 0;
            drawing.Frame(time);
            for (int i = used; i < labels.Count; i++) labels[i].enabled = false;
            SetVerticesDirty();
        }

        protected override void OnPopulateMesh(VertexHelper mesh)
        {
            mesh.Clear();
            for (int i = 0; i < vertices.Count; i++) mesh.AddVert(vertices[i]);
            for (int i = 0; i < vertices.Count; i += 4)
            {
                mesh.AddTriangle(i, i + 1, i + 2);
                mesh.AddTriangle(i, i + 2, i + 3);
            }
        }

        static Color32 Ink(int rgb) => new Color32((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb, 255);

        void Label(float x, float y, int size, int rgb, string value, int align, bool bold)
        {
            if (used == labels.Count)
            {
                var go = new GameObject("Boot caption", typeof(RectTransform));
                go.layer = gameObject.layer;
                var r = (RectTransform)go.transform;
                r.SetParent(transform, false);
                r.anchorMin = r.anchorMax = Vector2.up;
                r.sizeDelta = new Vector2(400, 64);
                var caption = go.AddComponent<Text>();
                caption.font = face;
                caption.raycastTarget = false;
                labels.Add(caption);
            }
            var t = labels[used++];
            t.enabled = true;
            t.alignment = align == 0 ? TextAnchor.MiddleCenter : align < 0 ? TextAnchor.MiddleLeft : TextAnchor.MiddleRight;
            t.rectTransform.anchoredPosition = new Vector2(x - align * 200, -y);
            t.fontSize = size;
            t.fontStyle = bold ? FontStyle.Bold : FontStyle.Normal;
            t.color = Ink(rgb);
            t.text = value;
        }

        sealed class Panel : BootDrawing
        {
            readonly HuntsmenBootGraphic target;
            public Panel(HuntsmenBootGraphic graphic) { target = graphic; }
            protected override void TextAt(float x, float y, int size, int color, string value, int align = 0, bool bold = false)
                => target.Label(x, y, size, color, value, align, bold);
            protected override void Quad(int c, float a, float b, float d, float e, float f, float g, float h, float i)
            {
                var v = UIVertex.simpleVert;
                v.color = Ink(c);
                v.position = new Vector3(a, -b); target.vertices.Add(v);
                v.position = new Vector3(d, -e); target.vertices.Add(v);
                v.position = new Vector3(f, -g); target.vertices.Add(v);
                v.position = new Vector3(h, -i); target.vertices.Add(v);
            }
        }
    }
#endif

    // Authentic 6-pane FR-80 Huntsman power-on and pre-flight IBIT in the native 1024x512 atlas.
    // Geometry and palette match the live Huntsman MFD layout (hs_layout.py / HuntsmenScreens.cs).
    internal abstract partial class BootDrawing
    {
        protected abstract void Quad(int c, float a, float b, float d, float e, float f, float g, float h, float i);
        protected abstract void TextAt(float x, float y, int size, int color, string value, int align = 0, bool bold = false);

        // Live Huntsman MFD palette (exact RGBs from hs_samples.py / HuntsmenScreens.cs)
        const int Off = 0x030605, Bg = 0x070B09, RadarBg = 0x030805, Tape = 0x060A08,
            PanelFill = 0x0C1510, PBord = 0x1E5634, PTab = 0x143220, TabTxt = 0xB4ECC6,
            Grid = 0x164628, Sil = 0x0E2C1A, Edge = 0x46A069, Faint = 0x346848,
            Green = 0x1AFF5A, Mid = 0x46E178, Dim = 0xA8DEBA,
            White = 0xE1EBE6, Grey = 0xA0AAA5, Amber = 0xFFB020, Red = 0xFF3028,
            SelFill = 0x08341A, AmbFill = 0x3C2606, RedFill = 0x5A100C;

        const float Rad = 0.017453293f;
        float t;
        internal string Extra;      // the rare joke line, or null (BootJokes.cs)

        static float Sat(float f) => Math.Max(0f, Math.Min(1f, f));
        static float Ease(float f) { f = Sat(f); return f * f * (3f - 2f * f); }
        static float Sin(float deg) => (float)Math.Sin(deg * Rad);
        static float Cos(float deg) => (float)Math.Cos(deg * Rad);
        static int Mix(int a, int b, float f)
        {
            f = Sat(f);
            int Ch(int sh) => (int)(((a >> sh) & 255) * (1f - f) + ((b >> sh) & 255) * f);
            return (Ch(16) << 16) | (Ch(8) << 8) | Ch(0);
        }

        // Drawing primitives
        void Box(float x, float y, float w, float h, int c)
            => Quad(c, x, y, x + w, y, x + w, y + h, x, y + h);

        void FrameRect(float x, float y, float w, float h, int fill, int border)
        {
            if (fill >= 0) Box(x, y, w, h, fill);
            if (border >= 0)
            {
                Box(x, y, w, 1, border);
                Box(x, y + h - 1, w, 1, border);
                Box(x, y, 1, h, border);
                Box(x + w - 1, y, 1, h, border);
            }
        }

        void TabPanel(float x, float y, float w, float h, string title, float tabW, int fill = PanelFill, int border = PBord)
        {
            FrameRect(x, y, w, h, fill, border);
            if (!string.IsNullOrEmpty(title))
            {
                FrameRect(x, y, tabW, 13, PTab, border);
                TextAt(x + 4, y + 6.5f, 10, TabTxt, title, -1, true);
            }
        }

        void Line(float x, float y, float u, float v, int c, float weight = 1f)
        {
            float a = u - x, b = v - y, k = 0.5f * weight / (float)Math.Sqrt(a * a + b * b + 0.00001f);
            float dx = b * k, dy = -a * k;
            Quad(c, x + dx, y + dy, u + dx, v + dy, u - dx, v - dy, x - dx, y - dy);
        }

        void Arc(float x, float y, float r, float start, float span, int color, float width = 2f)
        {
            int n = (int)Math.Ceiling(Math.Abs(span) / 7f);
            if (n <= 0) return;
            for (int i = 0; i < n; i++)
            {
                float a = start + span * i / n, b = start + span * (i + 1) / n;
                Quad(color,
                    x + r * Cos(a), y + r * Sin(a),
                    x + r * Cos(b), y + r * Sin(b),
                    x + (r - width) * Cos(b), y + (r - width) * Sin(b),
                    x + (r - width) * Cos(a), y + (r - width) * Sin(a));
            }
        }

        void FlagBox(float cx, float cy, float w, float h, string label, int fg = Amber, int bg = AmbFill)
        {
            FrameRect(cx - w * 0.5f, cy - h * 0.5f, w, h, bg, fg);
            TextAt(cx, cy + 0.5f, 11, fg, label, 0, true);
        }

        // Subsystem BIT schedule (matches mechanical sweep 1.6..6.2s and HADES 6.2..9.0s)
        // Indices:
        //  0:BATT  1:DCBUS  2:ACBUS  3:APU   4:HYDA  5:HYDB  6:FUEL  7:ECS
        //  8:ADC   9:INS   10:GPS   11:AHRS 12:RALT 13:FMS  14:COM  15:DLK  16:XPDR
        // 17:FCC  18:ENGL  19:ENGR  20:RDR  21:EOTS 22:EW   23:SMS  24:HADES
        static readonly float[] Begin = {
            0.25f, 0.55f, 1.35f, 0.70f, 1.20f, 1.45f, 1.10f, 3.60f,
            1.40f, 1.80f, 1.30f, 2.20f, 2.90f, 5.40f, 3.40f, 5.80f, 4.60f,
            1.60f, 2.40f, 3.20f, 2.60f, 3.10f, 1.90f, 2.50f, 6.20f
        };
        static readonly float[] End = {
            0.90f, 1.25f, 2.40f, 2.10f, 2.20f, 2.50f, 2.40f, 5.20f,
            3.35f, 7.20f, 3.90f, 5.20f, 5.00f, 7.60f, 5.60f, 8.10f, 6.50f,
            6.20f, 4.50f, 5.30f, 5.40f, 6.00f, 4.40f, 4.80f, 9.00f
        };

        float Prog(int id) => Ease((t - Begin[id]) / (End[id] - Begin[id]));
        bool Started(int id) => t >= Begin[id];
        bool Done(int id) => t >= End[id];
        int StateCol(int id) => !Started(id) ? Grey : Done(id) ? Mid : Amber;

        int PassCount()
        {
            int n = 0;
            for (int i = 0; i < End.Length; i++) if (t >= End[i]) n++;
            return n;
        }

        // Half outline traced from cockpit_unity/plan_huntsmen, mirrored across centerline.
        static readonly float[] Hull = {
            0, -165, 3, -161, 65, -5, 147, 86, 147, 112, 94, 86, 56, 110, 8, 148, 8, 158, 0, 165
        };

        // ------------------------------------------------------------------
        // Pane A: Main WAD [0, 0, 768, 378]
        // ------------------------------------------------------------------
        void PaneA_Post()
        {
            if (t < 0.40f) return;
            Box(0, 0, 768, 378, Bg);
            // Crisp corner fiducial brackets
            const int B = 16;
            Box(12, 12, B, 2, Faint); Box(12, 12, 2, B, Faint);
            Box(756 - B, 12, B, 2, Faint); Box(754, 12, 2, B, Faint);
            Box(12, 364, B, 2, Faint); Box(12, 366 - B, 2, B, Faint);
            Box(756 - B, 364, B, 2, Faint); Box(754, 366 - B, 2, B, Faint);

            // Subtle registration reticle
            Line(368, 189, 400, 189, Grid, 1f);
            Line(384, 173, 384, 205, Grid, 1f);

            // Discrete avionics hardware POST lines
            TextAt(36, 44, 13, White, "FR-80 HUNTSMAN  //  WAD-1  SW 4.2.18-B", -1, true);
            TextAt(732, 44, 11, Dim, "CHKSUM 9A4F", 1);
            Box(36, 56, 696, 1, PBord);
            if (t >= 0.48f) TextAt(36, 76, 11, Dim, "DISP CTRL / VRAM 64M .............. OK", -1);
            if (t >= 0.58f) TextAt(36, 94, 11, Dim, "MIL-STD-1553B BUS A/B ............. SYNC", -1);
            if (t >= 0.70f) TextAt(36, 112, 11, Dim, "FCC QUAD-REDUNDANT LINK ........... OK", -1);
            if (t >= 0.82f) TextAt(36, 130, 11, Amber, "INITIATING PRE-FLIGHT IBIT ........", -1, true);
        }

        void PaneA_LeftPfd()
        {
            // Top telemetry strip (matches live MACH / G / AOA row)
            bool adcOk = Done(8);
            FrameRect(3, 3, 192, 18, PanelFill, PBord);
            TextAt(7, 12, 10, Dim, "MACH", -1);
            TextAt(60, 12, 12, adcOk ? White : Amber, adcOk ? "0.00" : "---", 1, true);
            Box(64, 5, 1, 14, Grid);
            TextAt(69, 12, 10, Dim, "G", -1);
            TextAt(118, 12, 12, adcOk ? White : Amber, adcOk ? "1.0" : "---", 1, true);
            Box(122, 5, 1, 14, Grid);
            TextAt(127, 12, 10, Dim, "AOA", -1);
            TextAt(190, 12, 12, adcOk ? White : Amber, adcOk ? "0.0" : "---", 1, true);

            // Heading tape box (matches live PFD heading strip)
            bool insOk = Done(9);
            FrameRect(3, 24, 192, 24, Tape, PBord);
            if (!insOk)
            {
                // Dim static scale behind amber HDG flag
                for (int i = -4; i <= 4; i++)
                {
                    float tx = 99 + i * 20;
                    Box(tx, 41, 1, i % 2 == 0 ? 6 : 3, Faint);
                }
                FlagBox(99, 36, 46, 16, "HDG");
            }
            else
            {
                float hdg = 360f;
                for (int i = -4; i <= 4; i++)
                {
                    float tx = 99 + i * 22;
                    int deg = (360 + i * 5) % 360;
                    bool maj = deg % 10 == 0;
                    Box(tx, 41, 1, maj ? 6 : 3, Mid);
                    if (maj) TextAt(tx, 33, 10, Dim, deg == 0 ? "N" : (deg / 10).ToString("00"), 0, false);
                }
                FrameRect(84, 25, 30, 15, Bg, Mid);
                TextAt(99, 33, 11, White, ((int)hdg % 360).ToString("000"), 0, true);
            }

            // Attitude & Air Data Tapes (matches live PFD center + left/right tapes)
            FrameRect(3, 51, 192, 160, Tape, PBord);
            // Left speed tape column (3..43)
            Box(43, 52, 1, 158, Grid);
            TextAt(23, 60, 9, Dim, "KM/H", 0);
            if (!adcOk)
            {
                FlagBox(23, 131, 34, 16, "IAS");
            }
            else
            {
                for (int i = 0; i < 6; i++)
                {
                    float ty = 78 + i * 22;
                    Box(37, ty, 6, 1, Faint);
                }
                FrameRect(5, 122, 36, 18, Bg, White);
                TextAt(38, 131, 12, White, "000", 1, true);
            }

            // Right altitude tape column (155..195)
            Box(155, 52, 1, 158, Grid);
            TextAt(175, 60, 9, Dim, "ALT M", 0);
            if (!adcOk)
            {
                FlagBox(175, 131, 34, 16, "ALT");
            }
            else
            {
                for (int i = 0; i < 6; i++)
                {
                    float ty = 78 + i * 22;
                    Box(155, ty, 6, 1, Faint);
                }
                FrameRect(157, 122, 36, 18, Bg, White);
                TextAt(190, 131, 12, White, "0000", 1, true);
                TextAt(175, 198, 9, Dim, Done(12) ? "RALT 0" : "RALT --", 0);
            }

            // Center artificial horizon (44..154)
            if (!insOk)
            {
                // Subtle horizon reference lines, amber ATT flag, discrete INS alignment readout
                Line(52, 131, 82, 131, Grid, 1f);
                Line(116, 131, 146, 131, Grid, 1f);
                FlagBox(99, 122, 46, 18, "ATT");
                int alignPct = Started(9) ? ((int)(Prog(9) * 20f)) * 5 : 0; // discrete 5% steps
                TextAt(99, 148, 10, Started(9) ? Amber : Grey, Started(9) ? "INS ALIGN " + alignPct + "%" : "INS STBY", 0, true);
            }
            else
            {
                // Snapped level horizon + pitch rungs + aircraft waterline
                Line(48, 131, 150, 131, Mid, 1.5f);
                Line(76, 103, 122, 103, Faint, 1f);
                Line(76, 159, 122, 159, Faint, 1f);
                // Waterline symbol -v-
                Line(84, 131, 93, 131, White, 2f);
                Line(93, 131, 99, 136, White, 2f);
                Line(99, 136, 105, 131, White, 2f);
                Line(105, 131, 114, 131, White, 2f);
                TextAt(99, 198, 10, Mid, "INS NAV", 0, true);
            }

            // Bottom Left: Avionics Bus LRU table (3..195, 215..374)
            TabPanel(3, 215, 192, 159, "AVIONICS BIT", 80);
            DrawLruRow(10, 240, 82, "ADC", 8);
            DrawLruRow(104, 240, 84, "GPS", 10);
            DrawLruRow(10, 265, 82, "INS", 9);
            DrawLruRow(104, 265, 84, "AHRS", 11);
            DrawLruRow(10, 290, 82, "RALT", 12);
            DrawLruRow(104, 290, 84, "FMS", 13);
            DrawLruRow(10, 315, 82, "COM", 14);
            DrawLruRow(104, 315, 84, "DLK", 15);
            DrawLruRow(10, 340, 82, "XPDR", 16);
            DrawLruRow(104, 340, 84, "EW", 22);
            Box(98, 232, 1, 134, Grid);
            // Status line at bottom
            bool navReady = Done(9) && Done(10) && Done(13);
            TextAt(10, 362, 10, Dim, "BUS 1553B", -1);
            TextAt(188, 362, 10, navReady ? Mid : Amber, navReady ? "NOMINAL" : "POLLING", 1, true);
        }

        void DrawLruRow(float x, float y, float w, string name, int id)
        {
            TextAt(x, y, 11, Dim, name, -1);
            string st = !Started(id) ? "STBY" : Done(id) ? "GO" : "BIT";
            int c = StateCol(id);
            if (Started(id) && !Done(id))
                FrameRect(x + w - 30, y - 8, 30, 15, AmbFill, Amber);
            TextAt(x + w - 2, y, 11, c, st, 1, true);
        }

        void PaneA_CenterFcs()
        {
            // Seamless center field (199..570) flanked by live-matching 1px PBORD hairlines
            Box(199, 0, 372, 378, RadarBg);
            Box(198, 0, 1, 378, PBord);
            Box(571, 0, 1, 378, PBord);

            // Header bar (matches live RADAR header row at y=7..24)
            int pass = PassCount();
            bool allOk = pass == End.Length;
            FrameRect(201, 7, 368, 18, PanelFill, PBord);
            TextAt(207, 16, 11, Dim, "IBIT", -1);
            string phase = t < 1.6f ? "BUS INIT" : t < 6.2f ? "FCS SWEEP" :
                t < 7.6f ? "HADES EXT" : t < 9.0f ? "HADES STOW" : "COMPLETE";
            TextAt(238, 16, 12, allOk ? Green : Amber, phase, -1, true);
            TextAt(563, 16, 11, allOk ? Mid : White, "PASS " + pass.ToString("00") + "/" + End.Length, 1, true);
            if (Extra != null && t >= 1.6f) TextAt(385, 36, 11, Amber, Extra, 0, true);

            // Clean FR-80 planform schematic (cx=384, cy=165, zoom=0.72)
            const float cx = 384f, cy = 165f, z = 0.72f;
            float Y(float v) => cy + v * z;

            for (int side = -1; side <= 1; side += 2)
            {
                float X(float u) => cx + side * u * z;
                // Silhouette fill
                for (int j = 0; j < Hull.Length - 2; j += 2)
                {
                    float x0 = X(Hull[j]), y0 = Y(Hull[j + 1]), x1 = X(Hull[j + 2]), y1 = Y(Hull[j + 3]);
                    Quad(Sil, cx, y0, x0, y0, x1, y1, cx, y1);
                }
                // Crisp outline only (no cluttered sci-fi rib mesh)
                for (int j = 0; j < Hull.Length - 2; j += 2)
                    Line(X(Hull[j]), Y(Hull[j + 1]), X(Hull[j + 2]), Y(Hull[j + 3]), Edge, 1.4f);

                // Subtle internal bay / nacelle structural lines
                Line(X(22), Y(-20), X(22), Y(108), Grid, 1f);
                Line(X(42), Y(22), X(42), Y(96), Grid, 1f);
                // Twin engine nozzle boxes tucked inboard along tail spine (clear of inner elevons)
                int engId = side < 0 ? 18 : 19;
                int engCol = !Started(engId) ? Grid : Done(engId) ? Mid : Amber;
                FrameRect(side < 0 ? X(20) : X(8), Y(108), 12 * z, 22 * z, PanelFill, engCol);

                // Control surfaces synced to port-to-starboard mechanical sweep (1.6..6.2s)
                // 4 surface stations per wing: inner elevon, outer elevon, tiperon, leading-edge slat
                for (int s = 0; s < 4; s++)
                {
                    // Spatial X fraction across wingspan [0..1] left-to-right matches HuntsmenStartup.Bind()
                    float spanU = s == 0 ? 44f : s == 1 ? 78f : s == 2 ? 120f : 96f;
                    float frac = 0.5f + side * (spanU / 294f);
                    float delay = 2.6f * Sat(frac);
                    float u = (t - 1.6f - delay) / 2.0f;
                    bool active = u > 0f && u < 1f;
                    bool done = u >= 1f;
                    int sc = active ? Amber : done ? Mid : Faint;
                    int fill = active ? AmbFill : done ? SelFill : Bg;

                    if (s < 3)
                    {
                        // Trailing-edge surfaces (ELV IN, ELV OUT, TIP)
                        float a = s == 0 ? 28f : s == 1 ? 60f : 100f;
                        float b = s == 0 ? 56f : s == 1 ? 94f : 138f;
                        float TeY(float ux) => ux < 94f ? 86f + (94f - ux) * 0.74f : 86f + (ux - 94f) * 0.48f;
                        Quad(fill, X(a), Y(TeY(a) - 3), X(b), Y(TeY(b) - 3), X(b), Y(TeY(b) - 14), X(a), Y(TeY(a) - 14));
                        Line(X(a), Y(TeY(a) - 3), X(b), Y(TeY(b) - 3), sc, active ? 2.0f : 1.3f);
                        Line(X(a), Y(TeY(a) - 14), X(b), Y(TeY(b) - 14), sc, 1.1f);
                        Line(X(a), Y(TeY(a) - 3), X(a), Y(TeY(a) - 14), sc, 1.1f);
                        Line(X(b), Y(TeY(b) - 3), X(b), Y(TeY(b) - 14), sc, 1.1f);
                    }
                    else
                    {
                        // Leading-edge slat
                        float a = 74f, b = 132f;
                        float LeY(float ux) => -5f + (ux - 65f) * 1.11f;
                        Quad(fill, X(a), Y(LeY(a) + 2), X(b), Y(LeY(b) + 2), X(b), Y(LeY(b) + 11), X(a), Y(LeY(a) + 11));
                        Line(X(a), Y(LeY(a) + 2), X(b), Y(LeY(b) + 2), sc, active ? 2.0f : 1.2f);
                        Line(X(a), Y(LeY(a) + 11), X(b), Y(LeY(b) + 11), sc, 1.1f);
                    }
                }
            }

            // Subtle centerline + canopy outline
            Line(cx, Y(-150), cx, Y(146), Grid, 1f);
            FrameRect(cx - 5, Y(-108), 10, 44, Bg, Faint);

            // Real FCS actuator degree readouts on left & right wings (F/A-18 / F-35 style)
            DrawSurfaceReadout(212, 134, "L SLT", 0.22f, true, -1);
            DrawSurfaceReadout(212, 248, "L ELV", 0.34f, false, -1);
            DrawSurfaceReadout(212, 266, "L TIP", 0.12f, false, -1);

            DrawSurfaceReadout(558, 134, "R SLT", 0.78f, true, 1);
            DrawSurfaceReadout(558, 248, "R ELV", 0.66f, false, 1);
            DrawSurfaceReadout(558, 266, "R TIP", 0.88f, false, 1);

            // Dorsal HADES DIRCM turret bay indicator & clean technical callout
            bool hadesActive = t >= 6.2f && t < 9.0f;
            bool hadesDone = t >= 9.0f;
            float hadesPhase = 1.4f - Math.Abs(t - 7.6f);
            float hadesExt = hadesActive ? Ease((hadesPhase - 0.32f) / 0.92f) : 0f;
            int hCol = hadesActive ? Amber : hadesDone ? Mid : Faint;
            FrameRect(cx - 6, Y(-22), 12, 28, hadesActive ? AmbFill : hadesDone ? SelFill : Bg, hCol);
            if (hadesActive && hadesExt > 0.05f)
                Box(cx - 3, Y(-18), 6, 20 * hadesExt, Amber);

            if (t >= 6.0f)
            {
                Line(cx + 7, Y(-8), 446, 78, hCol, 1f);
                Line(446, 78, 456, 78, hCol, 1f);
                TabPanel(456, 56, 106, 58, "HADES DIRCM", 78, PanelFill, hCol);
                string shut = !hadesActive ? "CLSD" : hadesPhase > 0.15f ? "OPEN" : "CLSD";
                string tur = hadesDone ? "STOW" : !hadesActive ? "STOW" : (t < 7.6f ? "EXT " : "RET ") + ((int)(hadesExt * 45f)) + "°";
                string lsr = hadesDone ? "RDY" : hadesActive ? "SAFE" : "STBY";
                TextAt(462, 78, 10, Dim, "SHTR", -1); TextAt(556, 78, 10, hadesActive ? Amber : Mid, shut, 1, true);
                TextAt(462, 92, 10, Dim, "TURR", -1); TextAt(556, 92, 10, hCol, tur, 1, true);
                TextAt(462, 106, 10, Dim, "LSR", -1); TextAt(556, 106, 10, hadesDone ? Green : Amber, lsr, 1, true);
            }

            // Bottom Center Panels (y=307..373, aligned with Engine panels on right!)
            // Left: Quad-redundant FCC voting channels
            TabPanel(204, 307, 178, 66, "FCC CHANNELS", 82);
            bool fccDone = Done(17);
            for (int ch = 0; ch < 4; ch++)
            {
                float bx = 211 + ch * 42;
                bool chStart = t >= 1.25f + ch * 0.15f;
                bool chOk = t >= 5.60f + ch * 0.15f;
                int c = !chStart ? Grey : chOk ? Mid : Amber;
                FrameRect(bx, 325, 38, 28, chOk ? SelFill : chStart ? AmbFill : Bg, c);
                TextAt(bx + 19, 333, 9, Dim, "CH " + (ch + 1), 0);
                TextAt(bx + 19, 345, 11, c, !chStart ? "--" : chOk ? "GO" : "BIT", 0, true);
            }
            TextAt(211, 363, 10, Dim, "CTRL LAW", -1);
            TextAt(375, 363, 10, fccDone ? Mid : Amber, fccDone ? "NORMAL" : "IBIT", 1, true);

            // Right: Hydraulic Systems A & B (real MPa with subtle actuator load dip during sweep)
            TabPanel(386, 307, 180, 66, "HYDRAULICS", 72);
            bool sweepLoad = t >= 1.6f && t <= 6.2f;
            float loadDipA = sweepLoad ? 0.6f + 0.4f * Math.Abs(Sin(t * 140f)) : 0f;
            float loadDipB = sweepLoad ? 0.5f + 0.3f * Math.Abs(Cos(t * 115f)) : 0f;
            float mpaA = Started(4) ? 20.7f * Prog(4) - loadDipA * Prog(4) : 0f;
            float mpaB = Started(5) ? 20.7f * Prog(5) - loadDipB * Prog(5) : 0f;

            TextAt(393, 332, 11, Dim, "SYS A", -1);
            TextAt(496, 332, 12, Started(4) ? White : Grey, Started(4) ? mpaA.ToString("0.0") + " MPa" : "---", 1, true);
            TextAt(559, 332, 11, StateCol(4), !Started(4) ? "OFF" : Done(4) ? "NORM" : "PRSS", 1, true);

            TextAt(393, 352, 11, Dim, "SYS B", -1);
            TextAt(496, 352, 12, Started(5) ? White : Grey, Started(5) ? mpaB.ToString("0.0") + " MPa" : "---", 1, true);
            TextAt(559, 352, 11, StateCol(5), !Started(5) ? "OFF" : Done(5) ? "NORM" : "PRSS", 1, true);
        }

        void DrawSurfaceReadout(float x, float y, string label, float spanFrac, bool single, int align)
        {
            float delay = 2.6f * spanFrac;
            float u = (t - 1.6f - delay) / 2.0f;
            bool active = u > 0f && u < 1f;
            bool done = u >= 1f;
            int col = active ? Amber : done ? Mid : Grey;
            string val;
            if (u <= 0f) val = "---";
            else if (done) val = "00°";
            else
            {
                float deg = single ? 22f * Ease((u - 0.15f) / 0.55f) : 24f * (float)Math.Sin(2.0 * Math.PI * u);
                int id = (int)Math.Round(deg);
                val = (id >= 0 ? "+" : "") + id.ToString("00") + "°";
            }
            if (align < 0)
            {
                TextAt(x, y, 10, Dim, label, -1);
                TextAt(x + 42, y, 11, col, val, -1, true);
            }
            else
            {
                TextAt(x, y, 10, Dim, label, 1);
                TextAt(x - 42, y, 11, col, val, 1, true);
            }
        }

        void PaneA_RightSensorsAndEngines()
        {
            // Top: Sensors & Stores Management BIT (573..763, 7..204)
            TabPanel(573, 7, 190, 198, "SENSORS / SMS", 88);
            DrawSensorRow(28, "AESA RADAR", 20, "STBY", "IBIT", "STBY");
            DrawSensorRow(51, "EOTS / IRST", 21, "OFF", "COOL", "RDY");
            DrawSensorRow(74, "RWR / ESM", 22, "INIT", "BIT", "GO");
            DrawSensorRow(97, "HADES DIRCM", 24, "STBY", t < 7.6f ? "EXT" : "RET", "STOW");
            DrawSensorRow(120, "SMS BUS", 23, "INIT", "INV", "SAFE");
            DrawSensorRow(143, "BAY DOORS", 23, "CHK", "BIT", "CLSD");
            DrawSensorRow(166, "CMDS", 22, "STBY", "BIT", "RDY");
            Box(580, 182, 176, 1, Grid);
            TextAt(581, 194, 10, Dim, "MASTER ARM", -1);
            TextAt(755, 194, 11, White, "SAFE", 1, true);

            // Middle: BIT Summary box (573..763, 210..302)
            TabPanel(573, 210, 190, 92, "BIT SUMMARY", 78);
            int pass = PassCount();
            bool allOk = pass == End.Length;
            TextAt(581, 234, 10, Dim, "STATUS", -1);
            TextAt(755, 234, 12, allOk ? Green : Amber, allOk ? "PREFLIGHT OK" : "IBIT ACTIVE", 1, true);
            TextAt(581, 254, 10, Dim, "SUBSYSTEMS", -1);
            TextAt(755, 254, 12, White, pass.ToString("00") + " / " + End.Length, 1, true);
            TextAt(581, 274, 10, Dim, "FAULTS", -1);
            TextAt(755, 274, 12, Mid, "0", 1, true);
            TextAt(581, 291, 10, Dim, "WAD HANDOFF", -1);
            TextAt(755, 291, 10, allOk ? Mid : Grey, allOk ? "READY" : "HOLD", 1, true);

            // Bottom: Dual Engine Gauges — EXACT live geometry from hs_layout.py (EX0=573, EY0=307, EW=190, EH=66)
            for (int i = 0; i < 2; i++)
            {
                int id = 18 + i;
                int hw = 94;
                int x0 = 573 + i * 96;
                string nm = i == 0 ? "ENG L" : "ENG R";
                TabPanel(x0, 307, hw, 66, nm, 44);
                bool st = Started(id), dn = Done(id);
                string estate = !st ? "OFF" : dn ? "IDLE" : "START";
                TextAt(x0 + hw - 4, 314, 10, !st ? Grey : dn ? Mid : Amber, estate, 1, true);

                float p = Prog(id);
                // Realistic ground-idle spool: 0 -> 62% / 64% RPM, 0 -> 12% THR
                float rpm = st ? (i == 0 ? 62f : 64f) * p : 0f;
                float thr = st ? 12f * p : 0f;
                int dialCol = !st ? Faint : dn ? Mid : Amber;

                DrawMiniDial(x0 + 23, 334, rpm / 100f, dialCol, "RPM", ((int)rpm) + "%");
                DrawMiniDial(x0 + 70, 334, thr / 100f, dialCol, "THR", ((int)thr) + "%");
            }
        }

        void DrawSensorRow(float y, string label, int id, string pre, string mid, string ok)
        {
            TextAt(581, y, 11, Dim, label, -1);
            string s = !Started(id) ? pre : Done(id) ? ok : mid;
            int c = StateCol(id);
            if (Started(id) && !Done(id))
                FrameRect(713, y - 8, 44, 15, AmbFill, Amber);
            TextAt(755, y, 11, c, s, 1, true);
        }

        void DrawMiniDial(float cx, float cy, float frac, int col, string lab, string val)
        {
            Arc(cx, cy, 13, 135, 270, Faint, 2.5f);
            if (frac > 0.01f) Arc(cx, cy, 13, 135, 270 * Sat(frac), col, 2.5f);
            float a = 135 + 270 * Sat(frac);
            Line(cx + 4 * Cos(a), cy + 4 * Sin(a), cx + 12 * Cos(a), cy + 12 * Sin(a), White, 1.5f);
            TextAt(cx, cy + 17, 9, Dim, lab, 0);
            TextAt(cx, cy + 28, 11, White, val, 0, true);
        }

        // ------------------------------------------------------------------
        // Pane D [768, 0, 128, 199] — ELEC / HYD (matches live DAMAGE pane)
        // ------------------------------------------------------------------
        void PaneD_ElecHyd()
        {
            if (t < 0.38f) return;
            Box(768, 0, 128, 199, Bg);
            if (t < 0.72f)
            {
                FrameRect(770, 2, 124, 195, PanelFill, PBord);
                TextAt(832, 92, 11, Dim, "AUX-L INIT", 0, true);
                TextAt(832, 108, 10, Faint, "BUS 1553B", 0);
                return;
            }
            TabPanel(770, 2, 124, 195, "ELEC / HYD", 68);
            DrawAuxKv(776, 30, 888, "BATT", Done(0) ? "28.2V" : (24.0f + 4.2f * Prog(0)).ToString("0.0") + "V", StateCol(0));
            DrawAuxKv(776, 54, 888, "DC BUS", !Started(1) ? "OFF" : Done(1) ? "28.0V" : "INIT", StateCol(1));
            DrawAuxKv(776, 78, 888, "AC BUS", !Started(2) ? "OFF" : Done(2) ? "115V" : "SYNC", StateCol(2));
            DrawAuxKv(776, 102, 888, "GEN L", !Started(18) ? "OFF" : Done(18) ? "ON" : "STBY", StateCol(18));
            DrawAuxKv(776, 126, 888, "GEN R", !Started(19) ? "OFF" : Done(19) ? "ON" : "STBY", StateCol(19));
            Box(776, 140, 112, 1, Grid);
            float pa = Started(4) ? 20.7f * Prog(4) : 0f;
            float pb = Started(5) ? 20.7f * Prog(5) : 0f;
            DrawAuxKv(776, 156, 888, "HYD A", Started(4) ? pa.ToString("0.0") : "---", StateCol(4));
            DrawAuxKv(776, 178, 888, "HYD B", Started(5) ? pb.ToString("0.0") : "---", StateCol(5));
        }

        // ------------------------------------------------------------------
        // Pane E [896, 0, 128, 199] — PROP / ECS (matches live FUEL pane)
        // ------------------------------------------------------------------
        void PaneE_PropEcs()
        {
            if (t < 0.44f) return;
            Box(896, 0, 128, 199, Bg);
            if (t < 0.80f)
            {
                FrameRect(898, 2, 124, 195, PanelFill, PBord);
                TextAt(960, 92, 11, Dim, "AUX-R INIT", 0, true);
                TextAt(960, 108, 10, Faint, "BUS 1553B", 0);
                return;
            }
            TabPanel(898, 2, 124, 195, "PROP / ECS", 68);
            DrawAuxKv(904, 30, 1016, "APU", !Started(3) ? "OFF" : Done(3) ? "RUN" : "SPOOL", StateCol(3));
            DrawAuxKv(904, 54, 1016, "FUEL", !Started(6) ? "CHK" : Done(6) ? "OK" : "BIT", StateCol(6));
            DrawAuxKv(904, 78, 1016, "PUMP L", Done(6) ? "ON" : "OFF", Done(6) ? Mid : Grey);
            DrawAuxKv(904, 102, 1016, "PUMP R", Done(6) ? "ON" : "OFF", Done(6) ? Mid : Grey);
            Box(904, 116, 112, 1, Grid);
            int oilL = Started(18) ? (int)(48f * Prog(18)) : 0;
            int oilR = Started(19) ? (int)(49f * Prog(19)) : 0;
            DrawAuxKv(904, 132, 1016, "OIL L", Started(18) ? oilL + " PSI" : "---", StateCol(18));
            DrawAuxKv(904, 156, 1016, "OIL R", Started(19) ? oilR + " PSI" : "---", StateCol(19));
            DrawAuxKv(904, 178, 1016, "ECS", !Started(7) ? "OFF" : Done(7) ? "NORM" : "INIT", StateCol(7));
        }

        void DrawAuxKv(float lx, float y, float rx, string k, string v, int vc)
        {
            TextAt(lx, y, 11, Dim, k, -1);
            TextAt(rx, y, 12, vc, v, 1, true);
        }

        // ------------------------------------------------------------------
        // Pane F [280, 378, 640, 53] — Threat & Caution Strip (EXACT live cells)
        // ------------------------------------------------------------------
        void PaneF_Strip()
        {
            if (t < 0.48f) return;
            const int T = 380, H = 49;
            FrameRect(280, 378, 640, 53, Bg, Grid);

            bool lampTest = t >= 0.50f && t < 1.15f;
            // Cell 1: MSL (282..326)
            FrameRect(282, T, 45, H, lampTest ? RedFill : Bg, lampTest ? Red : PBord);
            TextAt(304, 404, 13, lampTest ? White : Dim, "MSL", 0, true);

            // Cell 2: LOCK (330..374)
            FrameRect(330, T, 45, H, lampTest ? AmbFill : Bg, lampTest ? Amber : PBord);
            TextAt(352, 404, 13, lampTest ? White : Dim, "LOCK", 0, true);

            // Cell 3: Threat telemetry (376..522)
            FrameRect(376, T, 147, H, PanelFill, PBord);
            if (!Done(22))
            {
                TextAt(382, 393, 11, Amber, "EW BUS IBIT", -1, true);
                TextAt(382, 415, 11, Grey, "RWR SELF TEST", -1);
            }
            else
            {
                TextAt(382, 393, 12, Mid, "MSL CLEAR", -1, true);
                TextAt(382, 415, 12, Mid, "RWR CLEAR", -1, true);
            }

            // Cell 4: Countermeasures (524..592)
            FrameRect(524, T, 69, H, PanelFill, PBord);
            TextAt(530, 390, 10, Dim, "FLARE", -1);
            TextAt(589, 402, 13, Done(22) ? White : Amber, Done(22) ? "RDY" : "BIT", 1, true);
            TextAt(530, 419, 10, Dim, "IR", -1);
            TextAt(589, 419, 11, Done(21) ? Mid : Grey, Done(21) ? "OK" : "---", 1, true);

            // Cell 5: CAUTION box (594..686)
            bool allOk = PassCount() == End.Length;
            TabPanel(594, T, 93, H, "CAUTION", 52, allOk ? PanelFill : AmbFill, allOk ? PBord : Amber);
            if (!allOk)
            {
                string l1 = t < 1.6f ? "IBIT" : t < 6.2f ? "FCS BIT" : "HADES";
                string l2 = t < 1.6f ? "IN PROG" : t < 6.2f ? "SWEEP" : t < 7.6f ? "EXTEND" : "RETRACT";
                TextAt(599, 401, 11, Amber, l1, -1, true);
                TextAt(599, 417, 11, Amber, l2, -1, true);
            }
            else
            {
                TextAt(599, 409, 11, Mid, "NO FAULTS", -1, true);
            }

            // Cells 6-8: WPN, BAYS, HOOK (688..918)
            DrawStripChip(688, T, H, "WPN", Done(23) ? "SAFE" : "---", Done(23) ? White : Grey);
            DrawStripChip(766, T, H, "BAYS", Done(23) ? "CLSD" : "---", Done(23) ? Mid : Grey);
            DrawStripChip(844, T, H, "HOOK", t >= 1.4f ? "UP" : "---", t >= 1.4f ? White : Grey);
        }

        void DrawStripChip(float x, float y, float h, string k, string v, int vc)
        {
            FrameRect(x, y, 75, h, PanelFill, PBord);
            TextAt(x + 4, y + 12, 10, Dim, k, -1);
            TextAt(x + 71, y + 32, 13, vc, v, 1, true);
        }

        // ------------------------------------------------------------------
        // Pane G [16, 420, 64, 64] — Standby ISFD (EXACT live geometry)
        // ------------------------------------------------------------------
        void PaneG_Standby()
        {
            if (t < 0.18f) return;
            const int X = 16, Y = 420, W = 64, H = 64;
            FrameRect(X, Y, W, H, Bg, PBord);
            if (t < 0.60f)
            {
                TextAt(X + 32, Y + 28, 10, White, "ISFD", 0, true);
                TextAt(X + 32, Y + 41, 9, Amber, "INIT", 0, true);
                return;
            }
            bool aligned = t >= 2.80f;
            if (!aligned)
            {
                TextAt(X + 4, Y + 8, 9, Grey, "---", -1);
                TextAt(X + W - 4, Y + 8, 9, Grey, "---", 1);
                FlagBox(X + 32, Y + 32, 34, 15, "ATT");
            }
            else
            {
                Line(X + 5, Y + 32, X + W - 5, Y + 32, Mid, 1.3f);
                Line(X + 22, Y + 32, X + 28, Y + 32, White, 1.6f);
                Line(X + 28, Y + 32, X + 32, Y + 35, White, 1.6f);
                Line(X + 32, Y + 35, X + 36, Y + 32, White, 1.6f);
                Line(X + 36, Y + 32, X + 42, Y + 32, White, 1.6f);
                TextAt(X + 4, Y + 8, 9, White, "000", -1, true);
                TextAt(X + W - 4, Y + 8, 9, White, "0000", 1, true);
            }
            TextAt(X + 32, Y + H - 8, 10, Dim, "STBY", 0);
        }

        // ------------------------------------------------------------------
        // Pane H [106, 384, 156, 120] — 4-Tile Warning Screen (EXACT live grid)
        // ------------------------------------------------------------------
        void PaneH_Warnings()
        {
            if (t < 0.25f) return;
            const int X = 106, Y = 384, W = 156, H = 120;
            Box(X, Y, W, H, Bg);
            FrameRect(X + 1, Y + 1, 66, 13, PTab, PBord);
            TextAt(X + 5, Y + 7.5f, 10, TabTxt, "WARNINGS", -1, true);

            bool lampTest = t >= 0.35f && t < 1.15f;
            // 2x2 grid matching hs_layout.cheek_grid()
            DrawWarnTile(X + 2, Y + 17, 74, 49, "ENG L",
                lampTest ? RedFill : !Done(18) ? AmbFill : Bg,
                lampTest ? Red : !Done(18) ? Amber : PBord,
                lampTest ? White : !Done(18) ? Amber : Dim);

            DrawWarnTile(X + 79, Y + 17, 74, 49, "ENG R",
                lampTest ? RedFill : !Done(19) ? AmbFill : Bg,
                lampTest ? Red : !Done(19) ? Amber : PBord,
                lampTest ? White : !Done(19) ? Amber : Dim);

            DrawWarnTile(X + 2, Y + 69, 74, 49, "FUEL",
                lampTest ? AmbFill : !Done(6) ? AmbFill : Bg,
                lampTest ? Amber : !Done(6) ? Amber : PBord,
                lampTest ? White : !Done(6) ? Amber : Dim);

            bool hadesTest = t >= 6.2f && t < 9.0f;
            bool hadesRdy = t >= 9.0f;
            DrawWarnTile(X + 79, Y + 69, 74, 49, "HADES",
                lampTest ? SelFill : hadesTest ? AmbFill : hadesRdy ? SelFill : Bg,
                lampTest ? Green : hadesTest ? Amber : hadesRdy ? Mid : PBord,
                lampTest ? White : hadesTest ? Amber : hadesRdy ? Mid : Dim);
        }

        void DrawWarnTile(float x, float y, float w, float h, string label, int fill, int border, int fg)
        {
            FrameRect(x, y, w, h, fill, border);
            TextAt(x + w * 0.5f, y + h * 0.5f + 1f, 17, fg, label, 0, true);
        }

        internal void Frame(float time)
        {
            t = time;
            Box(0, 0, 1024, 512, Off);

            if (Run != null && t >= 1.05f)
            {
                PaneA_Run();
            }
            else if (t < 1.05f)
            {
                PaneA_Post();
            }
            else
            {
                Box(0, 0, 768, 378, Bg);
                PaneA_LeftPfd();
                PaneA_CenterFcs();
                PaneA_RightSensorsAndEngines();
            }

            PaneD_ElecHyd();
            PaneE_PropEcs();
            PaneF_Strip();
            PaneG_Standby();
            PaneH_Warnings();
        }
    }
}
