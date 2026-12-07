using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;

namespace NukeOps.NX
{
    // The NX primary flight display (left window of the main cockpit screen): attitude with pitch ladder and bank scale, flight path
    // marker, speed and altitude tapes, vertical speed, radar altitude, heading rose with the track marker, and a top row of Mach, G
    // and AoA. Pure UI: no game types, so the SAME file compiles in the plugin (05_UNITY/NukeOpsPlugin, which feeds it live) and in
    // the Unity project (batch preview, Editor/NukeOpsHudPrefabs.cs RenderTac). The hierarchy it drives is built by
    // Editor/NukeOpsPfdBuilder.cs (names below). A plain class, not a MonoBehaviour: it lives in an Editor folder of the Blueprinter project
    // (a runtime script there would collide with the game's own Assembly-CSharp), and the plugin's NxTacScreenLogic calls Apply each frame.
    public sealed class NxPfdView
    {
        public struct State
        {
            public float pitch, roll;            // deg: nose up positive, right bank positive
            public float heading, track;         // deg, 0..360
            public bool haveTrack;               // false below walking speed
            public float fpa;                    // deg, flight path angle (climb positive)
            public float speed, groundSpeed;     // m/s
            public float altitude, radarAlt;     // m
            public float vs;                     // m/s, climb positive
            public float aoa, g, mach;
            public bool imperial;                // the player's unit setting: kt / ft / fpm instead of km/h / m / m/s
            public bool assist;                  // flight assist on
        }

        // geometry shared with the builder (display pixels in the 1024 x 512 canvas)
        public const float Ppd = 5.2f;                       // pitch scale, px per degree
        public const float TapeH = 230f;                     // tape and attitude window height
        public const int SpeedTicks = 14, SpeedLabels = 8, AltTicks = 30, AltLabels = 9;
        public const float DriftClampDeg = 8f;               // flight path marker sideways travel, deg (keeps it between the tapes)
        public const float SpeedTickX = 44f, AltTickX = 0f;  // tick x offsets (from the tape centre line) are set by the builder; labels likewise

        // unit tables: value = m/s or m times Factor; a tick every TickStep display units, a label every LabelEvery ticks, PxPerUnit scale
        struct TapeUnits { public float factor, tickStep, pxPerUnit; public int labelEvery; }
        static readonly TapeUnits SpeedMetric = new TapeUnits { factor = 3.6f, tickStep = 10f, labelEvery = 2, pxPerUnit = 2.2f };
        static readonly TapeUnits SpeedImperial = new TapeUnits { factor = 1.94384f, tickStep = 5f, labelEvery = 2, pxPerUnit = 4.4f };
        static readonly TapeUnits AltMetric = new TapeUnits { factor = 1f, tickStep = 20f, labelEvery = 5, pxPerUnit = 0.42f };
        static readonly TapeUnits AltImperial = new TapeUnits { factor = 3.28084f, tickStep = 50f, labelEvery = 4, pxPerUnit = 0.22f };

        static readonly Color Green = new Color(0.30f, 1f, 0.50f, 1f);
        static readonly Color Amber = new Color(1f, 0.75f, 0.15f, 1f);
        static readonly Color White = Color.white;

        readonly Transform root;
        public NxPfdView(Transform root) { this.root = root; }

        RectTransform attGroup, pitch, fpm, rose, trackPivot, ladderGroup, ladderPitch, bankGroup;
        Image bankImg;
        Text spdBox, altBox, radarText, vsText, machText, gText, aoaText, hdgText, trkText, modeText, spdUnit, altUnit;
        Image radarBg;
        RectTransform[] spdTick, altTick, spdLab, altLab;
        Text[] spdLabText, altLabText;
        Image[] spdTickImg, altTickImg;
        float spdLabX, altLabX, spdTickX, altTickX;
        bool bound;

        public bool Bound => bound;

        // find the objects the builder made, by name (names are unique inside the PFD)
        public bool Bind()
        {
            var map = new Dictionary<string, Transform>();
            foreach (var t in root.GetComponentsInChildren<Transform>(true)) map[t.name] = t;
            T Get<T>(string n) where T : Component => map.TryGetValue(n, out var t) ? t.GetComponent<T>() : null;
            attGroup = Get<RectTransform>("AttGroup"); pitch = Get<RectTransform>("Pitch"); fpm = Get<RectTransform>("Fpm");
            // optional (0.4.29 builder): the pitch ladder and the bank scale live in their own clip between the two tapes; older prefabs have neither
            ladderGroup = Get<RectTransform>("LadderGroup"); ladderPitch = Get<RectTransform>("LadderPitch");
            bankGroup = Get<RectTransform>("BankGroup"); bankImg = Get<Image>("BankArc");
            rose = Get<RectTransform>("Rose"); trackPivot = Get<RectTransform>("TrackPivot");
            spdBox = Get<Text>("Txt_SpdBox"); altBox = Get<Text>("Txt_AltBox"); radarText = Get<Text>("Txt_Radar"); vsText = Get<Text>("Txt_Vs");
            machText = Get<Text>("Txt_Mach"); gText = Get<Text>("Txt_G"); aoaText = Get<Text>("Txt_Aoa"); hdgText = Get<Text>("Txt_Hdg");
            trkText = Get<Text>("Txt_Trk"); modeText = Get<Text>("Txt_Mode"); spdUnit = Get<Text>("Txt_SpdUnit"); altUnit = Get<Text>("Txt_AltUnit");
            radarBg = Get<Image>("Img_RadarBg");
            spdTick = new RectTransform[SpeedTicks]; spdTickImg = new Image[SpeedTicks]; altTick = new RectTransform[AltTicks]; altTickImg = new Image[AltTicks];
            spdLab = new RectTransform[SpeedLabels]; spdLabText = new Text[SpeedLabels]; altLab = new RectTransform[AltLabels]; altLabText = new Text[AltLabels];
            for (int i = 0; i < SpeedTicks; i++) { spdTick[i] = Get<RectTransform>($"SpdTick_{i:00}"); spdTickImg[i] = Get<Image>($"SpdTick_{i:00}"); }
            for (int i = 0; i < AltTicks; i++) { altTick[i] = Get<RectTransform>($"AltTick_{i:00}"); altTickImg[i] = Get<Image>($"AltTick_{i:00}"); }
            for (int i = 0; i < SpeedLabels; i++) { spdLab[i] = Get<RectTransform>($"SpdLab_{i}"); spdLabText[i] = Get<Text>($"SpdLab_{i}"); }
            for (int i = 0; i < AltLabels; i++) { altLab[i] = Get<RectTransform>($"AltLab_{i}"); altLabText[i] = Get<Text>($"AltLab_{i}"); }
            bound = attGroup != null && pitch != null && rose != null && spdBox != null && altBox != null && spdTick[0] != null && altTick[0] != null
                    && spdLab[0] != null && altLab[0] != null;
            if (bound)
            {
                spdLabX = spdLab[0].anchoredPosition.x; altLabX = altLab[0].anchoredPosition.x;
                spdTickX = spdTick[0].anchoredPosition.x; altTickX = altTick[0].anchoredPosition.x;
            }
            return bound;
        }

        public void Apply(in State s)
        {
            if (!bound) return;
            // ---- attitude: the horizon group rolls about the boresight; the pitch container slides along its up axis
            attGroup.localRotation = Quaternion.Euler(0f, 0f, s.roll);
            pitch.anchoredPosition = new Vector2(0f, -s.pitch * Ppd);
            if (ladderGroup != null) ladderGroup.localRotation = attGroup.localRotation;
            if (ladderPitch != null) ladderPitch.anchoredPosition = pitch.anchoredPosition;
            if (bankGroup != null) bankGroup.localRotation = attGroup.localRotation;
            if (bankImg != null)
            {
                // between the tapes only about +-30 deg of the scale is visible, and the scale swings out of that window as the bank grows:
                // fade it out between 25 and 55 deg of bank instead of leaving a stray arc piece
                float a = Mathf.Clamp01((55f - Mathf.Abs(Mathf.DeltaAngle(0f, s.roll))) / 30f);
                if (!Mathf.Approximately(bankImg.color.a, a)) bankImg.color = new Color(1f, 1f, 1f, a);
            }
            if (fpm != null)
            {
                bool show = s.haveTrack && s.speed > 10f;
                if (fpm.gameObject.activeSelf != show) fpm.gameObject.SetActive(show);
                // clamped to the window between the tapes (+-8 deg of drift = 42 px; the window is +-48 px wide)
                if (show) fpm.anchoredPosition = new Vector2(Mathf.Clamp(Mathf.DeltaAngle(s.heading, s.track), -DriftClampDeg, DriftClampDeg) * Ppd, s.fpa * Ppd);
            }

            // ---- speed and altitude tapes
            var su = s.imperial ? SpeedImperial : SpeedMetric;
            var au = s.imperial ? AltImperial : AltMetric;
            float spd = s.speed * su.factor, alt = s.altitude * au.factor;
            // label keep-out zones (tape-centre coordinates, y up): the value box, the unit text above the tape, and on the altitude tape the radar
            // altitude box (only while shown) and the vertical speed box at the bottom. A label inside a zone is hidden, within a few px of it faded.
            bool radarShown = s.radarAlt < 1500f && s.radarAlt >= 0f;
            zones[0] = -BoxHalf; zones[1] = BoxHalf; zones[2] = TapeH / 2f - 14f; zones[3] = TapeH / 2f;
            Tape(spd, su, 0f, spdTick, spdTickImg, spdLab, spdLabText, spdTickX, spdLabX, zones, 2);
            zones[4] = -BoxHalf - 8f - 18f; zones[5] = -BoxHalf - 8f + 2f; zones[6] = -TapeH / 2f; zones[7] = -TapeH / 2f + 17f;
            if (!radarShown) { zones[4] = zones[6]; zones[5] = zones[7]; }
            Tape(alt, au, -9999f, altTick, altTickImg, altLab, altLabText, altTickX, altLabX, zones, radarShown ? 4 : 3);
            if (spdUnit != null) spdUnit.text = s.imperial ? "KT" : "KM/H";
            if (altUnit != null) altUnit.text = s.imperial ? "FT" : "M";
            spdBox.text = Mathf.RoundToInt(spd).ToString();
            altBox.text = Mathf.RoundToInt(alt).ToString();
            if (radarText != null)
            {
                bool low = s.radarAlt < 1500f && s.radarAlt >= 0f;
                if (radarText.enabled != low) radarText.enabled = low;
                if (radarBg != null && radarBg.enabled != low) radarBg.enabled = low;
                if (low) radarText.text = "R " + Mathf.RoundToInt(s.radarAlt * au.factor);
            }
            if (vsText != null)
            {
                float v = s.imperial ? s.vs * 196.85f : s.vs;
                vsText.text = (v > 0.5f ? "+" : "") + (s.imperial ? Mathf.RoundToInt(v).ToString() : v.ToString("F1")) + (s.imperial ? " fpm" : " m/s");
            }

            // ---- top row
            if (machText != null) machText.text = "M " + s.mach.ToString("0.00");
            if (gText != null) gText.text = "G " + s.g.ToString("0.0");
            if (aoaText != null) aoaText.text = "AOA " + s.aoa.ToString("0.0");
            if (modeText != null) { modeText.text = s.assist ? "FLT ASST" : "MANUAL"; modeText.color = s.assist ? Green : Amber; }

            // ---- heading rose: rotate so the heading is under the lubber line; the track marker sits on the ring at the track bearing
            rose.localRotation = Quaternion.Euler(0f, 0f, s.heading);
            if (trackPivot != null)
            {
                bool show = s.haveTrack;
                if (trackPivot.gameObject.activeSelf != show) trackPivot.gameObject.SetActive(show);
                if (show) trackPivot.localRotation = Quaternion.Euler(0f, 0f, -s.track);
            }
            if (hdgText != null) hdgText.text = (Mathf.RoundToInt(s.heading) % 360).ToString("000") + "°";
            if (trkText != null)
                trkText.text = (s.haveTrack ? "TRK " + (Mathf.RoundToInt(s.track) % 360).ToString("000") : "TRK ---") + "   GS " + Mathf.RoundToInt(s.groundSpeed * su.factor);
        }

        const float BoxHalf = 11f;                           // half height of the value boxes (22 px), also the radar altitude box offset base
        readonly float[] zones = new float[8];               // keep-out intervals [lo, hi] pairs for the tape labels

        // label text is 14 px high; fade = distance of the label's edge to the nearest zone / FadePx
        const float LabelHalf = 7f, FadePx = 6f;
        static float LabelAlpha(float y, float[] z, int n)
        {
            float a = 1f;
            for (int k = 0; k < n; k++)
            {
                float d = Mathf.Max(z[2 * k] - (y + LabelHalf), (y - LabelHalf) - z[2 * k + 1]);   // < 0: overlaps the zone
                a = Mathf.Min(a, Mathf.Clamp01(d / FadePx));
            }
            return a;
        }

        static void Tape(float v, TapeUnits u, float minValue, RectTransform[] ticks, Image[] tickImg, RectTransform[] labs, Text[] labText, float tickX, float labX, float[] z, int nz)
        {
            float half = TapeH / 2f;
            int mid = ticks.Length / 2;
            float baseV = Mathf.Floor(v / u.tickStep) * u.tickStep;
            int li = 0;
            for (int i = 0; i < ticks.Length; i++)
            {
                float value = baseV + (i - mid) * u.tickStep;
                float y = (value - v) * u.pxPerUnit;
                bool visible = Mathf.Abs(y) < half - 1f && value >= minValue;
                if (tickImg[i].enabled != visible) tickImg[i].enabled = visible;
                if (!visible) continue;
                int idx = Mathf.RoundToInt(value / u.tickStep);
                bool isLabel = (((idx % u.labelEvery) + u.labelEvery) % u.labelEvery) == 0;
                ticks[i].anchoredPosition = new Vector2(tickX, y);
                ticks[i].sizeDelta = new Vector2(isLabel ? 11f : 6f, isLabel ? 2f : 1.5f);
                if (isLabel && li < labs.Length)
                {
                    float alpha = LabelAlpha(y, z, nz);
                    labText[li].enabled = alpha > 0.02f;
                    labText[li].text = Mathf.RoundToInt(value).ToString();
                    if (alpha > 0.02f) labText[li].color = new Color(1f, 1f, 1f, alpha);
                    labs[li].anchoredPosition = new Vector2(labX, y);
                    li++;
                }
            }
            for (; li < labs.Length; li++) labText[li].enabled = false;
        }

        // a plausible state for the batch preview and for the page before the first live frame
        public static State Demo => new State
        {
            pitch = 5f, roll = -12f, heading = 161f, track = 158f, haveTrack = true, fpa = 3f, speed = 133f,        // 133 m/s = 479 km/h
            groundSpeed = 131f, altitude = 1260f, radarAlt = 100f, vs = 4.2f, aoa = 4.5f, g = 1.1f, mach = 0.39f, imperial = false, assist = true,
        };
    }
}
