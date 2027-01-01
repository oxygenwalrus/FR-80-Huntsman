using System;
using HarmonyLib;
using UnityEngine;

namespace NukeOps.NX
{
    // Angle-of-attack scheduled LEVCONs, after the FS-41 (Aryx AryxAlphaEffector: LEVCON = 1.0 x AoA, 0..45 deg).
    // The builder puts a LEV_AoA_<side> layer between each LEVCON part and its CS_LEVCON_<side> hinge, in the hinge's
    // frame (+X = aircraft right). This turns that layer about its local X; +angle = leading edge down. The stick
    // (ControlSurface pitch/roll/yaw) keeps turning CS_LEVCON_<side> relative to the layer, so the two add up.
    // The LEVCON lift frame is a child of the hinge, so the schedule changes its lift: leading edge down as AoA rises
    // unloads the LEVCONs ahead of the CG (nose-down, stabilising).
    public sealed class LevconSchedule : MonoBehaviour
    {
        public const float Gain = 1.0f;          // deg of LEVCON per deg of AoA (FS-41: 1.0)
        public const float MaxDeg = 20f;         // leading edge down; spec travel is -12..+22 and the stick adds on top
        public const float RateDegPerSec = 40f;  // actuator speed
        public const float MinSpeed = 20f;       // m/s; below it (taxi, parked) the schedule returns to neutral

        Rigidbody rb;
        Transform[] layers;
        AeroPart[] parts;
        Quaternion[] rest;
        float[] angle;

        public float Alpha { get; private set; }

        internal static void Attach(Component aircraft)
        {
            if (aircraft == null || !NxOwn.Is(aircraft) || aircraft.GetComponent<LevconSchedule>() != null) return;
            Transform l = null, r = null;
            foreach (var t in NxOwn.Scan(aircraft))
            {
                if (t.name == "LEV_AoA_L") l = t;
                else if (t.name == "LEV_AoA_R") r = t;
            }
            if (l == null || r == null) return;                    // not an NX with the v8 LEVCON layer
            var s = aircraft.gameObject.AddComponent<LevconSchedule>();
            s.rb = aircraft.GetComponent<Rigidbody>();
            s.layers = new[] { l, r };
            s.parts = new[] { l.parent.GetComponent<AeroPart>(), r.parent.GetComponent<AeroPart>() };
            s.rest = new[] { l.localRotation, r.localRotation };
            s.angle = new float[2];
            Plugin.Log.LogInfo($"LEVCON schedule on {aircraft.name}: {Gain} x AoA, 0..{MaxDeg} deg, {RateDegPerSec} deg/s");
        }

#if NXF_ARGUS
        FcsShaper shaper;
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
            var tr = rb.transform;
            float target = 0f;
            if (v.magnitude > MinSpeed)
            {   // AoA in the aircraft's symmetry plane; + when the velocity is below the nose
                Alpha = Vector3.SignedAngle(tr.forward, Vector3.ProjectOnPlane(v, tr.right), tr.right);
                float authority = 1;
#if NXF_ARGUS
                authority += .18f * (law?.Slide ?? 0) * Mathf.InverseLerp(25, 45, Alpha);
#endif
                rate *= authority;
                target = Mathf.Clamp(Alpha * Gain, 0f, MaxDeg * authority);
            }
            for (int i = 0; i < layers.Length; i++)
            {
                // stop driving a LEVCON that has broken off; not IsChildOf(transform): full physics moves every part out from under the aircraft
                if (layers[i] == null || (parts[i] != null && parts[i].IsDetached())) continue;
                angle[i] = Mathf.MoveTowards(angle[i], target, RateDegPerSec * rate * Time.fixedDeltaTime);
                layers[i].localRotation = rest[i] * Quaternion.Euler(angle[i], 0f, 0f);
            }
        }
    }

    static class LevconSchedulePatch
    {
        internal static void Apply(Harmony harmony)
        {
            var aircraft = global::NukeOps.NX.GameTypes.Named("Aircraft");
            var awake = aircraft != null ? AccessTools.Method(aircraft, "Awake") : null;
            if (awake == null) { Plugin.Log.LogError("LEVCON schedule: Aircraft.Awake not found; LEVCONs stay stick-only"); return; }
            harmony.Patch(awake, postfix: new HarmonyMethod(typeof(LevconSchedulePatch), nameof(AfterAwake)));
        }

        static void AfterAwake(object __instance)
        {
            try { LevconSchedule.Attach(__instance as Component); }
            catch (Exception e) { Plugin.Log.LogError("LEVCON schedule attach failed: " + e); }
        }
    }
}
