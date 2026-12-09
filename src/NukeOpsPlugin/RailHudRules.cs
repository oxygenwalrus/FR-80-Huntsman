#if NXF_RAILGUN
using System;
using System.Globalization;

namespace NukeOps.NX
{
    // AIM HUD (P2 presentation round, worker A): the pure rules, no Unity types, so tools/tests/test_railgun_hud.py compiles this file alone with a small harness. Every number
    // comes from the aircraft's data (Data/nx_railgun_<airframe>.json `hud` block -> builder marker RAILHUD|... per round -> HudCfg); nothing is typed here.
    //   track view : the RAIL TRACK HUD word (RailTrackDriver.HudLine: "SOLVE 40%" / "TRK" / "HOLD 3.2" / "COAST 3.2" / "FREE" / "LOST" / "") -> a view + its number
    //   elements   : view -> target ring (arc filling with the solve / solid at TRK and HOLD / broken on COAST / cross on LOST) and hold bar (seconds to arrival, FREE, LOST)
    //   cues       : a change of view or of the gimbal word -> one cue name (RailCues), the same cue not again within cueRepeatS
    //   geometry   : a direction at an angle round an axis (gate ring dashes), the gimbal's superellipse travel outline, the rails pipper (ballistic drop along the rails),
    //                a screen-space ring radius from two projected points
    //   status     : "KE 12  CHG 75%  x3  AIM" (round code, rounds left, charge, shots at this charge, gimbal word); a refused shot flashes CHARGE or POD in place of the numbers
    public sealed class HudCfg
    {
        public string code;
        public float r, g, b;                       // the round's colour, 0..1
        public int gateDashes, gimbalDots;
        public float pipperDefaultM, stockPipperAlpha, ringPx, barPx, flashS, cueRepeatS, projectionM;
    }

    public enum TrackView { None = 0, Solve = 1, Trk = 2, Hold = 3, Coast = 4, Free = 5, Lost = 6 }
    public enum RingMode { None = 0, Arc = 1, Solid = 2, Broken = 3, Cross = 4 }

    public static class RailHudRules
    {
        public const string Prefix = "RAILHUD|";
        const double D2R = Math.PI / 180.0;

        static bool F(string s, out float v) => float.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out v);

        // RAILHUD|KE|62C8FF|24|32|2000|0.25|30|60|1.2|0.25|3000 -> HudCfg; null unless every field is there and in range (fail closed: no AIM HUD, the text cues stay)
        public static HudCfg Parse(string name)
        {
            if (name == null || !name.StartsWith(Prefix, StringComparison.Ordinal)) return null;
            var p = name.Split('|');
            if (p.Length != 12) return null;
            string code = p[1], hex = p[2];
            if (code.Length < 1 || code.Length > 4) return null;
            foreach (var ch in code) if (!((ch >= 'A' && ch <= 'Z') || (ch >= '0' && ch <= '9'))) return null;
            if (!Hex(hex, out var r, out var g, out var b)) return null;
            var v = new float[9];
            for (int i = 0; i < 9; i++) if (!F(p[i + 3], out v[i])) return null;
            var c = new HudCfg { code = code, r = r, g = g, b = b, gateDashes = (int)Math.Round(v[0]), gimbalDots = (int)Math.Round(v[1]), pipperDefaultM = v[2], stockPipperAlpha = v[3],
                                 ringPx = v[4], barPx = v[5], flashS = v[6], cueRepeatS = v[7], projectionM = v[8] };
            if (c.gateDashes < 8 || c.gateDashes > 96 || c.gimbalDots < 8 || c.gimbalDots > 128 || !(c.pipperDefaultM >= 100f && c.pipperDefaultM <= 20000f)
                || !(c.stockPipperAlpha >= 0f && c.stockPipperAlpha <= 1f) || !(c.ringPx >= 8f && c.ringPx <= 200f) || !(c.barPx >= 10f && c.barPx <= 300f)
                || !(c.flashS >= 0f && c.flashS <= 5f) || !(c.cueRepeatS >= 0f && c.cueRepeatS <= 2f) || !(c.projectionM >= 500f && c.projectionM <= 20000f)) return null;
            return c;
        }

        // "62C8FF" (or "#62C8FF") -> 0..1 channels
        public static bool Hex(string s, out float r, out float g, out float b)
        {
            r = g = b = 0f;
            if (s == null) return false;
            if (s.StartsWith("#", StringComparison.Ordinal)) s = s.Substring(1);
            if (s.Length != 6) return false;
            if (!int.TryParse(s, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var n)) return false;
            r = ((n >> 16) & 255) / 255f; g = ((n >> 8) & 255) / 255f; b = (n & 255) / 255f;
            return true;
        }

        // ---------------------------------------------------------------- track view (RailTrackRules.SolveLine / RoundLine words)
        public static TrackView ParseTrack(string line, out float value)
        {
            value = float.NaN;
            if (string.IsNullOrEmpty(line)) return TrackView.None;
            var parts = line.Trim().Split(' ');
            string w = parts[0];
            float n = float.NaN;
            if (parts.Length > 1) { var s = parts[1].TrimEnd('%'); if (F(s, out var x)) n = x; }
            switch (w)
            {
                case "SOLVE": value = float.IsNaN(n) ? 0f : Clamp01(n / 100f); return TrackView.Solve;
                case "TRK": value = 1f; return TrackView.Trk;
                case "HOLD": value = n; return TrackView.Hold;
                case "COAST": value = n; return TrackView.Coast;
                case "FREE": return TrackView.Free;
                case "LOST": return TrackView.Lost;
                default: return TrackView.None;
            }
        }

        // the state -> element table (the rounds design's HUD sketch)
        public static RingMode RingFor(TrackView v)
        {
            switch (v)
            {
                case TrackView.Solve: return RingMode.Arc;
                case TrackView.Trk: case TrackView.Hold: return RingMode.Solid;
                case TrackView.Coast: return RingMode.Broken;
                case TrackView.Lost: return RingMode.Cross;
                default: return RingMode.None;
            }
        }

        public static bool BarShown(TrackView v) => v == TrackView.Hold || v == TrackView.Coast || v == TrackView.Free || v == TrackView.Lost;

        // the bar's fill: seconds to arrival over the seconds at the first reading of this round (runs down to 0); FREE / LOST: empty
        public static float BarFill(TrackView v, float ttg, float ttg0)
        {
            if (v != TrackView.Hold && v != TrackView.Coast) return 0f;
            if (float.IsNaN(ttg) || float.IsNaN(ttg0) || ttg0 <= 0f) return 1f;
            return Clamp01(ttg / ttg0);
        }

        public static string BarText(TrackView v, float ttg)
        {
            string t = float.IsNaN(ttg) || float.IsInfinity(ttg) ? "" : " " + Math.Max(0f, ttg).ToString("0.0", CultureInfo.InvariantCulture);
            switch (v)
            {
                case TrackView.Hold: return "HOLD" + t;
                case TrackView.Coast: return "COAST" + t;
                case TrackView.Free: return "FREE";
                case TrackView.Lost: return "LOST";
                default: return "";
            }
        }

        // a change of view -> its cue (entering the view); no change, or back to nothing: none
        public static string CueFor(TrackView was, TrackView now)
        {
            if (was == now) return null;
            switch (now)
            {
                case TrackView.Solve: return RailCues_Solve;
                case TrackView.Trk: return "TRK";
                case TrackView.Hold: return "HOLD";
                case TrackView.Coast: return "COAST";
                case TrackView.Free: return "FREE";
                case TrackView.Lost: return "LOST";
                default: return null;
            }
        }
        const string RailCues_Solve = "SOLVE";       // the names are RailCues' (kept literal here so this file compiles alone)

        public static string GimbalCue(string was, string now) => was == now || string.IsNullOrEmpty(now) ? null : now;      // "AIM" / "LIMIT"

        // the same cue again within repeatS of the last time it was raised: dropped (HOLD / COAST flapping at the gate's edge)
        public static bool CueAllowed(float now, float lastSame, float repeatS) => now - lastSame >= repeatS;

        // ---------------------------------------------------------------- status line
        public static int ShotsAt(float chargeKj, float energyKj) => energyKj <= 0f ? 99 : Math.Max(0, (int)Math.Floor(chargeKj / energyKj + 1e-4f));

        // refused: "" none, "POD" pod not out, "CHARGE" capacitor short; flashOn: the flash's bright half
        public static string StatusLine(string code, int ammo, float chargeFrac, int shots, string gimbalWord, float podOut, string refused, bool flashOn)
        {
            string head = code + " " + Math.Max(0, ammo).ToString(CultureInfo.InvariantCulture);
            if (!string.IsNullOrEmpty(refused)) return head + "  " + (flashOn ? refused : new string(' ', refused.Length));
            if (podOut < 0.999f) return head + "  POD " + ((int)Math.Floor(Clamp01(podOut) * 100f)).ToString(CultureInfo.InvariantCulture) + "%";
            string s = head + "  CHG " + ((int)Math.Round(Clamp01(chargeFrac) * 100f)).ToString(CultureInfo.InvariantCulture) + "%  x" + Math.Min(99, shots).ToString(CultureInfo.InvariantCulture);
            return string.IsNullOrEmpty(gimbalWord) ? s : s + "  " + gimbalWord;
        }

        public static string RefuseWord(bool podOut, bool chargeOk) => !podOut ? "POD" : (!chargeOk ? "CHARGE" : "");

        public static bool FlashOn(float sinceRefuse, float flashS) => sinceRefuse >= 0f && sinceRefuse < flashS && ((int)Math.Floor(sinceRefuse * 6f)) % 2 == 0;     // 3 blinks a second

        // ---------------------------------------------------------------- geometry (directions in any frame: x right, y up, z forward)
        // a direction at angleDeg off +z, turned phiDeg round +z (phi 0 = up, 90 = right): the gate ring's dash k of n is at phi = 360 k / n
        public static void ConeDir(float angleDeg, float phiDeg, out float x, out float y, out float z)
        {
            double a = angleDeg * D2R, p = phiDeg * D2R;
            double s = Math.Sin(a);
            x = (float)(s * Math.Sin(p)); y = (float)(s * Math.Cos(p)); z = (float)Math.Cos(a);
        }

        // the gimbal's travel outline: |e/E|^p + |t/T|^p = 1 at parameter psi (0 = right, 90 = up), E / T the side's limit (RailGimbalRules.Inside's edge)
        public static void TravelEdge(float psiDeg, GimbalCfg c, out float elevDeg, out float travDeg)
        {
            double ps = psiDeg * D2R, sn = Math.Sin(ps), cs = Math.Cos(ps), k = 2.0 / Math.Max(0.5f, c.exponent);
            float E = sn >= 0 ? c.upDeg : c.downDeg, T = cs >= 0 ? c.rightDeg : c.leftDeg;
            elevDeg = (float)(Math.Sign(sn) * Math.Pow(Math.Abs(sn), k) * E);
            travDeg = (float)(Math.Sign(cs) * Math.Pow(Math.Abs(cs), k) * T);
        }

        // elevation (up +) / traverse (right +) -> a unit direction in the rails' rest frame (the inverse of RailGimbalRules.Angles)
        public static void DirFromAngles(float elevDeg, float travDeg, out float x, out float y, out float z)
        {
            double e = elevDeg * D2R, t = travDeg * D2R;
            x = (float)(Math.Sin(t) * Math.Cos(e)); y = (float)Math.Sin(e); z = (float)(Math.Cos(t) * Math.Cos(e));
        }

        // the rails pipper: where a round fired now along (dx, dy, dz) (unit, world axes, y up) at speed v with the shooter's velocity is after the time it takes to cover range,
        // gravity included (drag left out: the rounds' dragCoef is the stock 0.1); offset from the muzzle, metres
        public static void PipperOffset(float dx, float dy, float dz, float vx, float vy, float vz, float speed, float range, out float ox, out float oy, out float oz, out float t)
        {
            float wx = dx * speed + vx, wy = dy * speed + vy, wz = dz * speed + vz;
            float w = (float)Math.Sqrt(wx * wx + wy * wy + wz * wz);
            t = w > 1f && range > 0f ? range / w : 0f;
            ox = wx * t; oy = wy * t - 0.5f * RailGimbalRulesG * t * t; oz = wz * t;
        }
        const float RailGimbalRulesG = 9.81f;

        // a ring's radius on the screen: the distance between the projected centre and one projected edge point, in canvas units (screen pixels over the canvas scale)
        public static float ScreenRadius(float cx, float cy, float ex, float ey, float canvasScale) => canvasScale > 1e-4f ? (float)Math.Sqrt((ex - cx) * (ex - cx) + (ey - cy) * (ey - cy)) / canvasScale : 0f;

        // a dash's angle on the screen (degrees, counter-clockwise from +x) from its two neighbours: the tangent of the ring
        public static float TangentDeg(float ax, float ay, float bx, float by) => (float)(Math.Atan2(by - ay, bx - ax) * 180.0 / Math.PI);

        // ---------------------------------------------------------------- sprites (alpha of one pixel of a size x size image, centre at size / 2)
        public static float RingAlpha(int px, int py, int size, float thick)
        {
            float c = size * 0.5f, x = px + 0.5f - c, y = py + 0.5f - c;
            float r = (float)Math.Sqrt(x * x + y * y), ro = c - 1f, ri = ro - thick;
            return Clamp01(Math.Min(ro - r + 0.5f, r - ri + 0.5f));
        }

        // the broken ring: the ring with gaps (gaps of n equal, half-dark sectors)
        public static float BrokenRingAlpha(int px, int py, int size, float thick, int gaps)
        {
            float c = size * 0.5f, x = px + 0.5f - c, y = py + 0.5f - c;
            double a = Math.Atan2(y, x) + Math.PI;                                          // 0 .. 2 pi
            double sector = 2.0 * Math.PI / Math.Max(1, gaps);
            return (a % sector) < sector * 0.55 ? RingAlpha(px, py, size, thick) : 0f;
        }

        public static float CrossAlpha(int px, int py, int size, float thick)
        {
            float x = px + 0.5f, y = py + 0.5f, m = size - 2f;
            float d1 = Math.Abs(x - y) / 1.41421f, d2 = Math.Abs(x + y - size) / 1.41421f;
            bool inside = x > 2f && x < m && y > 2f && y < m;
            return inside ? Clamp01(thick * 0.5f - Math.Min(d1, d2) + 0.5f) : 0f;
        }

        public static float DotAlpha(int px, int py, int size)
        {
            float c = size * 0.5f, x = px + 0.5f - c, y = py + 0.5f - c;
            return Clamp01(c - 0.5f - (float)Math.Sqrt(x * x + y * y) + 0.5f);
        }

        static float Clamp01(float v) => v < 0f ? 0f : (v > 1f ? 1f : v);
    }
}
#endif
