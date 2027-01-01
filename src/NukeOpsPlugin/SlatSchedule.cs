using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using UnityEngine;

namespace NukeOps.NX
{
    // Dual-schedule leading-edge slats and balanced high-lift effect for Huntsmen:
    //   1. Speed schedule (HighLiftDevice style): full 1.0 at <= 100 m/s, retracts linearly to 0.0 at >= 130 m/s.
    //   2. Combat AoA schedule (FS-41 AryxAlphaEffector style): ramps 0.0 -> 1.0 from 4 deg -> 24 deg AoA (above 20 m/s).
    //   Combined target = max(speedFrac, aoaFrac), rate-limited at 1.0/s (25 deg/s).
    // Visually droops CS_Slat_{Inner,Mid,Outer}_{L,R} about local +X (+25 deg = leading edge down) and attaches
    // a child liftNormal to each slat hinge. Also drives balanced high-lift on NX_Wing_LERX_{L,R} (-5 deg liftNormal,
    // +2 m2) and NX_Wing_Mid_{L,R} (+1 m2) so low-speed rotation/approach and high-AoA lift improve without pitch-up.
    public sealed class SlatSchedule : MonoBehaviour
    {
        public const float SpeedDeployed = 100f;   // m/s; full high-lift at and below this speed
        public const float SpeedRetracted = 130f;  // m/s; retracted above this speed (at low AoA)
        public const float AoAStartDeg = 4f;       // deg; clean cruise below 4 deg AoA
        public const float AoASpanDeg = 20f;       // deg; full AoA droop at AoAStartDeg + AoASpanDeg = 24 deg
        public const float MinAoASpeed = 20f;      // m/s; ignore AoA while parked/taxiing slowly
        public const float MaxSlatDeg = 25f;       // deg; leading edge down (+X in CS_Slat_* frame)
        public const float LerxTiltDeg = -5f;      // deg; LERX liftNormal tilt (-5 deg = +5 deg incidence, FS-41 style)
        public const float LerxAreaAdd = 2.0f;     // m2 per side at full deployment
        public const float MidAreaAdd = 1.0f;      // m2 per side at full deployment (balances LERX ahead of CG)
        public const float RatePerSec = 1.0f;      // fraction per second (matches stock HighLiftDevice)

        static readonly string[] SlatSides = { "L", "R" };
        static readonly string[] SlatKeys = { "Inner", "Mid", "Outer" };
        static readonly FieldInfo LiftNormalField = AccessTools.Field(typeof(AeroPart), "liftNormal");

        struct SlatEntry
        {
            public Transform hinge;
            public AeroPart aero;
            public Quaternion rest;
        }

        struct AreaEntry
        {
            public AeroPart part;
            public Transform tr;
            public float baseArea;
            public float addArea;
            public Transform tiltTr;
            public Quaternion tiltRest;
            public float tiltDeg;
        }

        Rigidbody rb;
        SlatEntry[] slats;
        AreaEntry[] liftParts;
        float frac;

        public float DeployedFraction => frac;
        public float Alpha { get; private set; }

        internal static void Attach(Component aircraft)
        {
            if (aircraft == null || !NxOwn.Is(aircraft) || aircraft.GetComponent<SlatSchedule>() != null) return;

            var byName = new Dictionary<string, Transform>(StringComparer.Ordinal);
            foreach (var t in NxOwn.Scan(aircraft))
                if (!byName.ContainsKey(t.name)) byName[t.name] = t;

            // Only attach when CS_Slat_* hinges exist and their parent NX_Slat_* has no ControlSurface
            var slatList = new List<SlatEntry>(6);
            foreach (var side in SlatSides)
            {
                foreach (var key in SlatKeys)
                {
                    if (!byName.TryGetValue($"CS_Slat_{key}_{side}", out var hinge)) continue;
                    var part = hinge.parent;
                    if (part == null || part.GetComponent<ControlSurface>() != null) continue;
                    var ap = part.GetComponent<AeroPart>();
                    if (ap != null && LiftNormalField != null)
                    {
                        var ln = new GameObject($"SLAT_LiftNormal_{key}_{side}").transform;
                        ln.SetParent(hinge, false);
                        ln.position = hinge.position;
                        ln.rotation = aircraft.transform.rotation;
                        LiftNormalField.SetValue(ap, ln);
                    }
                    slatList.Add(new SlatEntry { hinge = hinge, aero = ap, rest = hinge.localRotation });
                }
            }
            if (slatList.Count == 0) return;

            var liftList = new List<AreaEntry>(4);
            foreach (var side in SlatSides)
            {
                if (byName.TryGetValue($"NX_Wing_LERX_{side}", out var lerxTf))
                {
                    var ap = lerxTf.GetComponent<AeroPart>();
                    if (ap != null)
                    {
                        Transform tilt = null;
                        if (LiftNormalField != null)
                        {
                            tilt = new GameObject($"LERX_HighLift_{side}").transform;
                            tilt.SetParent(lerxTf, false);
                            tilt.position = lerxTf.position;
                            tilt.rotation = aircraft.transform.rotation;
                            LiftNormalField.SetValue(ap, tilt);
                        }
                        liftList.Add(new AreaEntry
                        {
                            part = ap,
                            tr = lerxTf,
                            baseArea = ap.GetWingArea(),
                            addArea = LerxAreaAdd,
                            tiltTr = tilt,
                            tiltRest = tilt != null ? tilt.localRotation : Quaternion.identity,
                            tiltDeg = LerxTiltDeg
                        });
                    }
                }
                if (byName.TryGetValue($"NX_Wing_Mid_{side}", out var midTf))
                {
                    var ap = midTf.GetComponent<AeroPart>();
                    if (ap != null)
                    {
                        liftList.Add(new AreaEntry
                        {
                            part = ap,
                            tr = midTf,
                            baseArea = ap.GetWingArea(),
                            addArea = MidAreaAdd
                        });
                    }
                }
            }

            var s = aircraft.gameObject.AddComponent<SlatSchedule>();
            s.rb = aircraft.GetComponent<Rigidbody>();
            s.slats = slatList.ToArray();
#if NXF_ARGUS
            s.owner = aircraft as Aircraft;
            foreach (var side in SlatSides)
                foreach (var name in new[] { "NX_Elevon_Inner_", "NX_Elevon_Outer_", "NX_Tiperon_" })
                    if (byName.TryGetValue(name + side,out var t) && t.TryGetComponent<AeroPart>(out var part))
                        s.trailing.Add(part);
#endif
            s.liftParts = liftList.ToArray();
            byName.TryGetValue("NX_Intake_L", out var foreL);
            byName.TryGetValue("NX_Intake_R", out var foreR);
            TakeoffLift.Attach(aircraft as Aircraft, foreL, foreR);
            Plugin.Log.LogInfo($"Slat schedule on {aircraft.name}: {s.slats.Length} slats (0..{MaxSlatDeg} deg, <={SpeedDeployed}..{SpeedRetracted} m/s + AoA {AoAStartDeg}..{AoAStartDeg + AoASpanDeg} deg)");
        }

#if NXF_ARGUS
        FcsShaper shaper;
        float vortex;
        Aircraft owner;
        readonly List<AeroPart> trailing = new List<AeroPart>();
        void SlideLoad(float demand)
        {
            if (owner == null || demand <= 0 || rb.isKinematic) return;
            // Extra normal load on the deflected trailing surfaces during the slide.
            // Use actual surface locations, their live areas and local air density.
            float q = Mathf.Min(10500, .5f * owner.airDensity * rb.velocity.sqrMagnitude);
            float gain = 2.1f * Mathf.InverseLerp(8, 5, shaper.Handling.G);
            foreach (var surface in trailing)
            {
                if (surface == null || surface.IsDetached()) continue;
                Vector3 at = surface.transform.position;
                if ((at - rb.worldCenterOfMass).sqrMagnitude > 225) continue;
                float load = q * surface.GetWingArea() * demand * gain;
                // Lift is normal to each surface's local airflow. A body-down
                // force alone would add energy as the angle of attack increases.
                Vector3 flow = rb.GetPointVelocity(at);
                Vector3 normal = Vector3.ProjectOnPlane(-transform.up, flow);
                if (normal.sqrMagnitude > .04f)
                    rb.AddForceAtPosition(normal.normalized * load, at);
            }
        }
#endif
        void FixedUpdate()
        {
            if (rb == null) return;
            float rate = 1;
#if NXF_ARGUS
            if (shaper == null) shaper = GetComponent<FcsShaper>();
            var law = shaper != null && !shaper.failed ? shaper.Handling : null;
            rate = law?.Rate ?? 1;
#endif
            var v = rb.velocity;
            float speed = v.magnitude;
            float speedFrac = Mathf.Clamp01(1f - Mathf.Max(speed - SpeedDeployed, 0f) / (SpeedRetracted - SpeedDeployed));
            float aoaFrac = 0f;
            if (speed > MinAoASpeed)
            {
                var tr = rb.transform;
                Alpha = Vector3.SignedAngle(tr.forward, Vector3.ProjectOnPlane(v, tr.right), tr.right);
                aoaFrac = Mathf.Clamp01((Alpha - AoAStartDeg) / AoASpanDeg);
            }
            else
            {
                Alpha = 0f;
            }

            float target = Mathf.Clamp01(Mathf.Max(speedFrac, aoaFrac));
            bool steady = frac == target;
#if NXF_ARGUS
            float demand = law?.LiftDemand ?? 0;
            vortex = Mathf.MoveTowards(vortex, demand, rate * Time.fixedDeltaTime * (demand > vortex ? 3 : 5));
            if (law != null && demand > 0 && law.Alpha < law.MaxAlpha)
                SlideLoad(Mathf.Min(vortex, demand));
#endif
            if (steady) return;
            frac = Mathf.MoveTowards(frac, target, RatePerSec * rate * Time.fixedDeltaTime);

            float slatAngle = frac * MaxSlatDeg;
            // not IsChildOf(transform): full physics moves every part out from under the aircraft, so only a broken-off part is skipped
            for (int i = 0; i < slats.Length; i++)
            {
                ref var e = ref slats[i];
                if (e.hinge == null || (e.aero != null && e.aero.IsDetached())) continue;
                e.hinge.localRotation = e.rest * Quaternion.Euler(slatAngle, 0f, 0f);
            }

            for (int i = 0; i < liftParts.Length; i++)
            {
                ref var lp = ref liftParts[i];
                if (lp.part == null || lp.tr == null || lp.part.IsDetached()) continue;
                lp.part.SetWingArea(lp.baseArea + lp.addArea * frac);
                if (lp.tiltTr != null)
                    lp.tiltTr.localRotation = lp.tiltRest * Quaternion.Euler(lp.tiltDeg * frac, 0f, 0f);
            }
        }
    }

    static class SlatSchedulePatch
    {
        internal static void Apply(Harmony harmony)
        {
            var aircraft = global::NukeOps.NX.GameTypes.Named("Aircraft");
            var awake = aircraft != null ? AccessTools.Method(aircraft, "Awake") : null;
            if (awake == null) { Plugin.Log.LogError("Slat schedule: Aircraft.Awake not found; slats stay fixed"); return; }
            harmony.Patch(awake, postfix: new HarmonyMethod(typeof(SlatSchedulePatch), nameof(AfterAwake)));
        }

        static void AfterAwake(object __instance)
        {
            try { SlatSchedule.Attach(__instance as Component); }
            catch (Exception e) { Plugin.Log.LogError("Slat schedule attach failed: " + e); }
        }
    }
}
