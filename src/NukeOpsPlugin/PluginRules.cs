using System;
using System.Globalization;

namespace NukeOps.NX
{
    // The plugin's pure rules (production Build 1, code task): no UnityEngine types, so tools/tests/test_plugin_rules.py compiles this file alone with a small harness and runs the cases.
    //   OwnRules   which aircraft belongs to which DLL (the two-DLL rule, NxOwn.cs applies it)
    //   FcsParams / FcsState / FcsLaw   the pitch shaper's law (FcsShaper.cs reads the game and calls it; tools/nx_sim/closedloop.py is its offline mirror: test_plugin_rules.py runs both)
    //   PackRules  the pure parts of the packed bay options (PackStores.cs)
    //   CollideRules   which pairs of the aircraft's own colliders ignore each other (ColliderGuard.cs)

    public static class OwnRules
    {
        // A DLL's aircraft is named by its plugin GUID ("nukeops.<aircraft>", tools/nxs/aircraft.py slots meta_id): the key is the part after the last dot.
        public static string KeyOf(string guid)
        {
            if (string.IsNullOrEmpty(guid)) return "";
            int i = guid.LastIndexOf('.');
            return i >= 0 ? guid.Substring(i + 1) : guid;
        }

        // A spawned aircraft (or the prefab itself) is named after its prefab: "Huntsmen(Clone)", "NX(Clone)" (the prefab slot of tools/nxs/aircraft.py is the title, "NX" for nx).
        // Own = exactly the key or key + "(Clone)" (any case): "NX-2", "NX 1", "Huntsmen-B" (other mods' aircraft) are not. An empty key (a build without ids) owns everything, as before.
        public static bool IsOwnName(string rootName, string key)
        {
            if (string.IsNullOrEmpty(key)) return true;
            if (rootName == null) return false;
            if (rootName.Length == key.Length) return string.Equals(rootName, key, StringComparison.OrdinalIgnoreCase);
            const string clone = "(Clone)";
            return rootName.Length == key.Length + clone.Length && rootName.StartsWith(key, StringComparison.OrdinalIgnoreCase)
                && string.Compare(rootName, key.Length, clone, 0, clone.Length, StringComparison.OrdinalIgnoreCase) == 0;
        }

        // The marker / part names this DLL's own aircraft carry (review S1): an aircraft that is NOT own but has one is a name mismatch (every feature would be off, silently).
        public static bool IsMarkerName(string n)
        {
            if (n == null) return false;
            return n == "FIN_Fold_L" || n == "NXHADES" || n == "NX_Afterburner_L" || n == "NX_Afterburner_R" || n.StartsWith("FCSCFG_", StringComparison.Ordinal) || n.StartsWith("TAILHOOK_", StringComparison.Ordinal)
                || n.StartsWith("TAILHOOKCOVER_", StringComparison.Ordinal) || n.StartsWith("AFTLIM.b", StringComparison.Ordinal) || n.StartsWith("PACKST.", StringComparison.Ordinal)
                || n.StartsWith("GEARDROP.", StringComparison.Ordinal);
        }
    }

    // ---------------------------------------------------------------------------------------------------------------------------------------------------- pitch shaper law
    // The numbers are the aircraft's `fcs` tuning block (FCSCFG_ marker); the law is documented in FcsShaper.cs and mirrored in tools/nx_sim/closedloop.py (keep identical).
    public sealed class FcsParams
    {
        public float pushScale = 1f, alphaMax = 90f, alphaMin = -90f, alphaBand = 4f, alphaPush = 1f, onsetPerSec = 1000f, minSpeed = 30f, ffGain = 0f, ffLow = 1f;
        public float groundPitchMax = 0f, groundPitchBand = 2f, groundAlt = 3f;
        public float nPos = 0f, nNeg = 0f, gPredict = 0.1f, gGain = 6f, gOpen = 0f, rollG = 0f, rollGain = 0.1f, rollMin = 0.5f, alphaMaxOff = 0f, alphaPredict = 0f;
        public float groundSlope = 0f, groundPredict = 0f, groundPushAlt = 1f, pitchHiQ = 0f, pushThrow = 0f;

        // FCSCFG_p1.5_A27_... : one letter per value; false when no token was understood
        public bool Parse(string name)
        {
            var ci = CultureInfo.InvariantCulture;
            int seen = 0;
            foreach (var tok in name.Substring(Math.Min(7, name.Length)).Split('_'))
            {
                if (tok.Length < 2 || !float.TryParse(tok.Substring(1), NumberStyles.Float, ci, out var v)) continue;
                seen++;
                switch (tok[0])
                {
                    case 'p': pushScale = v; break;
                    case 'A': alphaMax = v; break;
                    case 'a': alphaMin = v; break;
                    case 'b': alphaBand = MathF.Max(v, 0.1f); break;
                    case 'k': alphaPush = v; break;
                    case 'o': onsetPerSec = v; break;
                    case 'v': minSpeed = v; break;
                    case 'f': ffGain = v; break;
                    case 'l': ffLow = v; break;
                    case 'G': groundPitchMax = v; break;
                    case 'g': groundPitchBand = MathF.Max(v, 0.1f); break;
                    case 'h': groundAlt = v; break;
                    case 'n': nPos = v; break;
                    case 'm': nNeg = v; break;
                    case 't': gPredict = v; break;
                    case 'K': gGain = v; break;
                    case 'r': rollG = v; break;
                    case 'R': rollGain = v; break;
                    case 'q': rollMin = v; break;
                    case 'x': alphaMaxOff = v; break;
                    case 'd': alphaPredict = v; break;
                    case 's': groundSlope = v; break;
                    case 'e': groundPredict = v; break;
                    case 'u': groundPushAlt = v; break;
                    case 'O': gOpen = v; break;
                    case 'Q': pitchHiQ = v; break;
                    case 'P': pushThrow = v; break;
                    default: seen--; break;
                }
            }
            return seen > 0;
        }
    }

    public sealed class FcsState
    {
        public float cmd, shaped, capP = 1f, capN = 1f;
        public float aPrev, aDot, nPrev, nDot, thPrev, thDot;
        public bool havePrev, haveTh, active;
        public float lastOut;
        public float aFade = 1f;            // 0 below the alpha band, 1 at the alpha limit: the push throw is back to full there
    }

    public static class FcsLaw
    {
        static float Clamp(float x, float a, float b) => x < a ? a : x > b ? b : x;
        static float Clamp01(float x) => x < 0f ? 0f : x > 1f ? 1f : x;
        static float MoveTowards(float cur, float target, float maxDelta) => MathF.Abs(target - cur) <= maxDelta ? target : (target >= cur ? cur + maxDelta : cur - maxDelta);      // = Mathf.Sign(target - cur) * maxDelta, NaN included (Mathf.Sign(NaN) = -1; MathF.Sign(NaN) throws)
        static float Lerp(float a, float b, float t) => a + (b - a) * Clamp01(t);
        public static float Lp(float prev, float x, float dt, float tau) => prev + (x - prev) * Clamp01(dt / MathF.Max(tau, dt));

        // items 1-5 (before the stock filter). pitch / roll are the stick inputs and are replaced by the shaped values; returns whether the stability assist is on for the postfix.
        public static bool Before(FcsParams p, FcsState s, float speed, float alpha, float n, float dt, bool assist, ref float pitch, ref float roll)
        {
            if (s.havePrev) { s.aDot = Lp(s.aDot, (alpha - s.aPrev) / dt, dt, 0.06f); s.nDot = Lp(s.nDot, (n - s.nPrev) / dt, dt, 0.06f); }
            s.aPrev = alpha; s.nPrev = n; s.havePrev = true;
            s.active = false;
            if (speed < p.minSpeed) { s.cmd = pitch; s.capP = s.capN = 1f; s.aFade = 1f; return false; }
            float x = pitch > 0f ? pitch * p.pushScale : pitch;
            s.cmd = MoveTowards(s.cmd, x, p.onsetPerSec * dt);
            x = s.cmd;
            float pred = n + p.gPredict * s.nDot;
            if (p.nPos > 0f)
            {
                if (pred > p.nPos) s.capP = MathF.Min(s.capP, MathF.Max(-x, 0f));
                float e = (p.nPos - pred) / p.nPos;
                s.capP = Clamp01(s.capP + (e < 0f || p.gOpen <= 0f ? p.gGain : p.gOpen) * e * dt);
                x = MathF.Max(x, -s.capP);
            }
            if (p.nNeg < 0f)
            {
                if (pred < p.nNeg) s.capN = MathF.Min(s.capN, MathF.Max(x, 0f));
                float e = (pred - p.nNeg) / -p.nNeg;
                s.capN = Clamp01(s.capN + (e < 0f || p.gOpen <= 0f ? p.gGain : p.gOpen) * e * dt);
                x = MathF.Min(x, s.capN);
            }
            if (p.rollG > 0f)
            {
                float ex = MathF.Max(n - p.rollG, 0f);
                if (p.nNeg < 0f && p.nPos > 0f) ex = MathF.Max(ex, (p.rollG * p.nNeg / p.nPos - n) * p.nPos / -p.nNeg);
                roll *= Clamp(1f - p.rollGain * ex, p.rollMin, 1f);
            }
            float amax = (assist || p.alphaMaxOff <= 0f) ? p.alphaMax : p.alphaMaxOff;
            float ap = alpha + p.alphaPredict * s.aDot;
            s.aFade = Clamp01((ap - (amax - p.alphaBand)) / p.alphaBand);
            if (x < 0f) x *= Clamp01((amax - ap) / p.alphaBand);
            else if (x > 0f) x *= Clamp01((ap - p.alphaMin) / p.alphaBand);
            if (ap > amax) x += p.alphaPush * (ap - amax) / p.alphaBand;
            else if (ap < p.alphaMin) x -= p.alphaPush * (p.alphaMin - ap) / p.alphaBand;
            s.shaped = Clamp(x, -1f, 1f);
            pitch = s.shaped;
            s.active = assist;
            return s.active;
        }

        // items 6-8 (after the stock filter). ffAllowed = the filter ran and the fly-by-wire is enabled (the caller reads the game for it); remap = its remap factor (only read when ffAllowed);
        // num2 = dynamic pressure over the corner's; ran = the filter ran; vy = vertical speed (only read below groundAlt).
        public static void After(FcsParams p, FcsState s, ref float pitch, bool ran, bool ffAllowed, float remap, float num2, float radar, float theta, float vy, float dt)
        {
            if (s.active && p.ffGain > 0f && ffAllowed && radar > 0.5f)                                                       // 6. feedforward
                pitch = Clamp(pitch + s.shaped * p.ffGain * remap * Clamp(num2, p.ffLow, 1f), -1f, 1f);
            if (p.pitchHiQ > 0f && ran)                                                                                      // 8. pitch throw by dynamic pressure
                pitch *= Lerp(1f, p.pitchHiQ, num2 - 1f);
            if (p.pushThrow > 0f && ran && pitch > 0f)                                                                       //    push throw
                pitch *= Lerp(p.pushThrow, 1f, s.aFade);
            if (s.haveTh) s.thDot = Lp(s.thDot, (theta - s.thPrev) / dt, dt, 0.06f);                                         // 7. ground limit
            s.thPrev = theta; s.haveTh = true;
            if (p.groundPitchMax > 0f && radar < p.groundAlt)
            {
                float lim = p.groundPitchMax + p.groundSlope * MathF.Max(radar, 0f) * Clamp01(vy / 2f);
                float tc = vy < 0f ? Clamp01(radar / MathF.Max(-vy, 0.5f)) : 0f;
                float thp = theta + (p.groundPredict + tc) * s.thDot;
                float q = pitch;
                if (q < 0f) q *= Clamp01((lim - thp) / p.groundPitchBand);
                if (thp > lim && (radar < p.groundPushAlt || vy < 0f)) q += (thp - lim) / p.groundPitchBand;
                pitch = Clamp(q, -1f, 1f);
            }
            s.lastOut = pitch;
        }
    }

    // ---------------------------------------------------------------------------------------------------------------------------------------------------- packed bay options
    public static class PackRules
    {
        // PACKST.<set index>.<our key>.<base jsonKey> -> true with the three parts; false for any other name or a bad index
        public static bool ParseMarker(string name, out int set, out string key, out string baseKey)
        {
            set = -1; key = baseKey = null;
            if (name == null || !name.StartsWith("PACKST.", StringComparison.Ordinal)) return false;
            var p = name.Split('.');
            if (p.Length != 4 || !int.TryParse(p[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out set)) return false;
            key = p[2]; baseKey = p[3];
            return key.Length > 0 && baseKey.Length > 0;
        }

        // the marker's children: "name:<text>" -> kind 'n', "s0" -> 's', "p<k>" -> 'p' with the index; anything else 0
        public static char ChildKind(string name, out int index, out string text)
        {
            index = -1; text = null;
            if (name == null) return '\0';
            if (name.StartsWith("name:", StringComparison.Ordinal)) { text = name.Substring(5); return 'n'; }
            if (name == "s0") return 's';
            if (name.Length > 1 && name[0] == 'p' && int.TryParse(name.Substring(1), NumberStyles.Integer, CultureInfo.InvariantCulture, out index)) return 'p';
            return '\0';
        }

        // a mount of `stores` single stores made from a base mount: the base's per-round drag / RCS (what the stores add each) times the new count, on the empty value
        // (WeaponMount.GetDragPerRound = (drag - emptyDrag) / ammo); a base of ammo 0 counts as 1
        public static float Scaled(float baseValue, float emptyValue, int baseAmmo, int stores)
        {
            float per = (baseValue - emptyValue) / MathF.Max(1, baseAmmo);
            return emptyValue + per * stores;
        }
    }

    // ---------------------------------------------------------------------------------------------------------------------------------------------------- own collider pairs
    // ColliderGuard.cs: a moving control surface's collider ignores the aircraft's other part colliders while both parts are attached to the same piece of the aircraft.
    public static class CollideRules
    {
        // a pair of colliders that the control-surface rule covers: at least one is on a moving surface, and they are on two different parts
        public static bool Candidate(bool movingA, bool movingB, int partA, int partB)
        {
            return (movingA || movingB) && partA != partB;
        }

        // an unordered pair of collider indices as one number
        public static long Key(int a, int b)
        {
            return a < b ? ((long)a << 32) | (uint)b : ((long)b << 32) | (uint)a;
        }

        // the piece each part is in: the part reached by going up the attachment tree until a part without a parent, or one that broke off its parent.
        // parent[i] = -1 for the first part; broken[i] = this part came off its parent (a part below it stays with it). Into `piece` (same length; no allocation).
        public static void Islands(int[] parent, bool[] broken, int[] piece)
        {
            for (int i = 0; i < parent.Length; i++)
            {
                int k = i;
                for (int n = 0; n < parent.Length && !broken[k] && parent[k] >= 0 && parent[k] < parent.Length; n++) k = parent[k];
                piece[i] = k;
            }
        }

        public static bool Ignore(int pieceA, int pieceB)
        {
            return pieceA == pieceB;
        }
    }
}
