using System.Collections.Generic;
using System.Reflection;
using UnityEngine;
using UnityEngine.UI;

namespace NukeOps.NX
{
    // Live observability from the game's own model:
    //  radar  Unit.RCS is live (bays, stores, pods change it through ModifyRCS); the clean value is definition.radarSize.
    //         The radar's own test (Radar.CanSeeRadarReturn -> RadarParams.GetSignalStrength): seen when
    //         min(maxRange / d * RCS^0.25, maxSignal) - clutterFactor * clutter >= minSignal, with clutter = 2 maxRadius^2 / radarAlt^2
    //         (plus terrain masking, which the ring leaves out). So the range is maxRange * RCS^0.25 / (minSignal + clutterFactor * clutter).
    //         Not counted: own jamming (ECM), the radar's cone, line of sight, whether it is switched on.
    //  heat   the engines' IR sources: JetNozzle intensity = Lerp(IRMin, IRMax, thrust) plus each afterburner's IR x amount.
    internal static class SignatureRules
    {
        internal static float Clutter(float maxRadius, float radarAlt) =>
            radarAlt <= 0.5f ? 1e4f : 2f * maxRadius * maxRadius / (radarAlt * radarAlt);

        internal static float DetectionRange(float maxRange, float maxSignal, float minSignal, float clutterFactor, float rcs, float clutter)
        {
            if (maxRange <= 0f || rcs <= 0f) return 0f;
            float floor = minSignal + clutterFactor * clutter;
            if (maxSignal - clutterFactor * clutter < minSignal) return 0f;        // the cap: never reaches minSignal at any range
            return floor <= 1e-4f ? maxRange * 100f : maxRange * Mathf.Pow(rcs, 0.25f) / floor;
        }

        /// <summary>How far every radar now sees you compared with clean: (RCS / clean RCS)^0.25.</summary>
        internal static float RangeFactor(float rcs, float clean) => clean > 0f && rcs > 0f ? Mathf.Pow(rcs / clean, 0.25f) : 1f;
    }

    internal sealed class ArgusSignature
    {
        internal float Rcs, Clean, RangeFactor = 1f, Clutter;
        internal bool Bays, External, Afterburner;
        float next;
        Aircraft owner;
        readonly List<object> burners = new List<object>();
        static readonly FieldInfo burnersField = typeof(JetNozzle).GetField("afterburners", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
        static MethodInfo burnerIr, burnerMax;

        internal void Refresh(Aircraft aircraft, bool baysOpen)
        {
            if (aircraft == null || Time.time < next) return;
            next = Time.time + 0.25f;
            if (!ReferenceEquals(aircraft, owner))
            {
                owner = aircraft;
                burners.Clear();
                if (burnersField != null)
                    foreach (var nozzle in aircraft.GetComponentsInChildren<JetNozzle>())
                        if (burnersField.GetValue(nozzle) is System.Array array)
                            foreach (var b in array)
                                if (b != null)
                                {
                                    burners.Add(b);
                                    burnerIr = burnerIr ?? b.GetType().GetMethod("GetIRIntensity");
                                    burnerMax = burnerMax ?? b.GetType().GetMethod("GetMaxIRIntensity");
                                }
            }
            Rcs = aircraft.RCS;
            Clean = aircraft.definition != null ? aircraft.definition.radarSize : Rcs;
            RangeFactor = SignatureRules.RangeFactor(Rcs, Clean);
            Clutter = SignatureRules.Clutter(aircraft.maxRadius, aircraft.radarAlt);
            Bays = baysOpen;
            External = !Bays && RangeFactor > 1.03f;
            float ir = 0f, max = 0f;
            if (burnerIr != null && burnerMax != null)
                foreach (var b in burners)
                {
                    ir += (float)burnerIr.Invoke(b, null);
                    max += (float)burnerMax.Invoke(b, null);
                }
            Afterburner = max > 0f && ir > 0.05f * max;
        }

        /// <summary>The range at which this unit's radar sees own-ship now; 0 when it has no radar.</summary>
        internal float SeenAt(Unit unit)
        {
            if (unit == null || !(unit.radar is Radar radar)) return 0f;
            var p = radar.RadarParameters;
            return SignatureRules.DetectionRange(p.maxRange, p.maxSignal, p.minSignal, p.clutterFactor, Rcs, Clutter);
        }
    }

    // On the radar map: the signature meter (top left: "SIG x1.19  BAY AB", a ten-step bar of detection range against clean)
    // and a dashed ring round each radar threat at the range it would see own-ship now; red when inside it.
    internal sealed class SignatureMeter
    {
        const int Rings = 2;
        internal const float MeterY = 318f, BarY = 334f;
        readonly Text label;
        readonly System.Func<Vector3, Vector2> project;
        readonly System.Action<string, Vector2, Vector2, Color> line;
        string shown;
        Vector2 own;
        float radius;

        internal SignatureMeter(RectTransform parent, Font font, System.Func<Vector3, Vector2> project,
            System.Action<string, Vector2, Vector2, Color> line)
        {
            this.project = project;
            this.line = line;
            var rect = (RectTransform)new GameObject("ARGUS signature", typeof(RectTransform)).transform;
            rect.SetParent(parent, false);
            rect.anchorMin = rect.anchorMax = rect.pivot = new Vector2(0f, 1f);
            rect.anchoredPosition = new Vector2(6f, -MeterY);
            rect.sizeDelta = new Vector2(160f, 12f);
            label = rect.gameObject.AddComponent<Text>();
            ArgusTypography.Apply(label, font, ArgusStyle.CockpitFloor, TextAnchor.MiddleLeft, true);
        }

        internal static string Words(ArgusSignature s) =>
            "SIG x" + s.RangeFactor.ToString("0.00") + (s.Bays ? "  BAY" : "") + (s.External ? "  EXT" : "") + (s.Afterburner ? "  AB" : "");

        internal void Draw(TalosBus bus, ArgusSignature s, Vector2 center, float scopeRadius)
        {
            if (bus == null || s == null) { label.enabled = false; return; }
            own = center;
            radius = scopeRadius;
            bool spiked = s.Bays || s.External || s.Afterburner || s.RangeFactor >= 1.15f;
            label.enabled = spiked;
            if (spiked)
            {
                var color = (s.Bays || s.External || s.Afterburner) ? ArgusStyle.MfdAmber : ArgusStyle.MfdGreen;
                label.color = color;
                var words = Words(s);
                if (words != shown) label.text = shown = words;
                int lit = 1 + Mathf.Clamp(Mathf.RoundToInt((s.RangeFactor - 1f) / 0.05f), 0, 9);
                for (int i = 0; i < 10; i++)
                {
                    var c = i < lit ? color : ArgusStyle.MfdBorder;
                    float x = 8f + i * 6f;
                    line("T_line", new Vector2(x, BarY), new Vector2(x + 4f, BarY), c);
                    line("T_line", new Vector2(x, BarY + 1f), new Vector2(x + 4f, BarY + 1f), c);
                }
            }
            var state = bus.Talos;
            int drawn = 0;
            for (int i = 0; i < state.Count && drawn < Rings; i++)
            {
                var t = bus.Threat(i);
                if (!t.Positioned || t.IsMissile) continue;
                if (Ring(s, t.Unit, t.Position, t.Distance)) ringed[drawn++] = t.Unit;
            }
            bus.RefreshSams();
            for (int i = 0; i < bus.KnownSamCount && drawn < Rings; i++)
            {
                var sam = bus.KnownSamAt(i);
                bool seen = false;
                for (int k = 0; k < drawn; k++) seen |= ringed[k] == sam.Unit;
                if (!seen && Ring(s, sam.Unit, sam.Position, sam.Distance)) ringed[drawn++] = sam.Unit;
            }
        }

        readonly Unit[] ringed = new Unit[Rings];

        bool Ring(ArgusSignature s, Unit unit, Vector3 position, float distance)
        {
            float range = s.SeenAt(unit);
            if (range <= 0f) return false;
            var p = project(position);
            float px = (project(position + Vector3.right * range) - p).magnitude;
            if (px < 3f) return false;
            var ring = distance <= range ? ArgusStyle.MfdRed : ArgusStyle.MfdAmber;
            ring.a = 0.42f;
            for (int k = 0; k < 32; k += 2)       // dashed
            {
                float a0 = k * Mathf.PI / 16f, a1 = (k + 1) * Mathf.PI / 16f;
                Stroke(p + new Vector2(Mathf.Cos(a0), Mathf.Sin(a0)) * px, p + new Vector2(Mathf.Cos(a1), Mathf.Sin(a1)) * px, ring);
            }
            return true;
        }

        void Stroke(Vector2 a, Vector2 b, Color color)
        {
            if ((a - own).sqrMagnitude > radius * radius || (b - own).sqrMagnitude > radius * radius) return;
            line("T_line", a, b, color);
        }
    }

    public sealed partial class TalosBus
    {
        internal readonly ArgusSignature Signature = new ArgusSignature();
        internal bool BaysOpen => baysOpen;

        internal struct KnownSam
        {
            internal Unit Unit;
            internal Vector3 Position;
            internal float Distance, Envelope;
        }

        const int SamRings = 2;
        readonly KnownSam[] knownSams = new KnownSam[SamRings];
        static readonly Dictionary<Unit, float> envelopes = new Dictionary<Unit, float>();
        float nextSams;
        internal int KnownSamCount { get; private set; }
        internal KnownSam KnownSamAt(int i) => knownSams[i];

        internal void RefreshSams()
        {
            if (Time.time < nextSams || aircraft == null) return;
            nextSams = Time.time + 1f;
            KnownSamCount = 0;
            var hq = aircraft.NetworkHQ;
            if (hq == null) return;
            var origin = aircraft.GlobalPosition().AsVector3();
            foreach (var pair in hq.trackingDatabase)
            {
                var track = pair.Value;
                if (track == null || !track.TryGetUnit(out var unit) || unit == null || unit.disabled || unit is Aircraft
                    || unit is Ship || unit is Missile || !Hostile(unit)) continue;
                if (!envelopes.TryGetValue(unit, out var envelope))
                {
                    if (envelopes.Count > 256) envelopes.Clear();
                    envelopes[unit] = envelope = SamEnvelope(unit);
                }
                if (envelope <= 0f) continue;
                var position = track.GetPosition().AsVector3();
                float distance = (position - origin).magnitude;
                if (distance > 2f * envelope) continue;
                var item = new KnownSam { Unit = unit, Position = position, Distance = distance, Envelope = envelope };
                int at = KnownSamCount < knownSams.Length ? KnownSamCount++ : knownSams.Length;
                while (at > 0 && distance < knownSams[at - 1].Distance)
                {
                    if (at < knownSams.Length) knownSams[at] = knownSams[at - 1];
                    at--;
                }
                if (at < knownSams.Length) knownSams[at] = item;
            }
        }
    }
}
