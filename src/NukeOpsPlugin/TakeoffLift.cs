using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using UnityEngine;

namespace NukeOps.NX
{
    // Huntsmen take-off lift. Without thrust vectoring the elevons alone had to lift the nose about the main wheels: full travel until ~320 km/h, then the
    // nose and all the lift came at once ("stuck to the ground", director 2026-12-23; the Ifrit lifts its nose at ~220 on 30 % travel). On the wheels at
    // take-off power the two forward body parts (NX_Intake_L / _R, ahead of the CG) now fly at a higher incidence, partly fixed and partly following the pull;
    // it fades after lift-off, so flight, approach and landing are unchanged. Rules and numbers: TakeoffLiftRules.cs. Look: nothing moves.
    // Attached by SlatSchedule.Attach (own Huntsmen aircraft with slats only).
    public sealed class TakeoffLift : MonoBehaviour
    {
        const float NearGround = 5f;                // m radar altitude; above it the wheels are not asked
        static readonly FieldInfo LiftNormalField = AccessTools.Field(typeof(AeroPart), "liftNormal");

        Aircraft aircraft;
        FcsShaper shaper;
        LandingGear[] gears;
        Transform[] tilts, parts;
        Quaternion[] rest;
        float amount;
        bool applied;

        internal static void Attach(Aircraft ac, Transform left, Transform right)
        {
            if (ac == null || LiftNormalField == null || ac.GetComponent<TakeoffLift>() != null) return;
            var tilts = new List<Transform>(2); var parts = new List<Transform>(2);
            foreach (var tf in new[] { left, right })
            {
                var ap = tf != null ? tf.GetComponent<AeroPart>() : null;
                if (ap == null) { Plugin.Log.LogWarning($"Take-off lift on {ac.name}: forward body part missing; off"); return; }
                parts.Add(tf);
            }
            foreach (var tf in parts)
            {
                var ap = tf.GetComponent<AeroPart>();
                var old = LiftNormalField.GetValue(ap) as Transform;
                if (old == null) old = tf;                                   // AeroPart's own default
                var t = new GameObject("TAKEOFF_LiftNormal_" + tf.name).transform;
                t.SetParent(tf, false);
                t.SetPositionAndRotation(old.position, old.rotation);
                LiftNormalField.SetValue(ap, t);
                tilts.Add(t);
            }
            var s = ac.gameObject.AddComponent<TakeoffLift>();
            s.aircraft = ac;
            s.gears = ac.GetComponentsInChildren<LandingGear>(true);
            s.tilts = tilts.ToArray(); s.parts = parts.ToArray();
            s.rest = new[] { tilts[0].localRotation, tilts[1].localRotation };
            Plugin.Log.LogInfo($"Take-off lift on {ac.name}: {TakeoffLiftRules.BaseDeg} deg + {TakeoffLiftRules.PullDeg} deg with the pull, on the wheels at take-off power, {s.gears.Length} gear(s)");
        }

        bool OnWheels()
        {
            if (aircraft.radarAlt > NearGround) return false;
            foreach (var g in gears) if (g != null && g.WeightOnWheel(0.005f)) return true;
            return false;
        }

        void FixedUpdate()
        {
            if (aircraft == null || aircraft.rb == null) return;
            var inputs = aircraft.GetInputs();
            if (inputs == null) return;
            amount = TakeoffLiftRules.Step(amount, OnWheels(), inputs.throttle, Time.fixedDeltaTime);
            if (amount <= 0f && !applied) return;
            if (shaper == null) shaper = GetComponent<FcsShaper>();
            float pitch = shaper != null && !shaper.failed ? shaper.S.lastOut : inputs.pitch;      // the command the elevons get
            float deg = TakeoffLiftRules.Incidence(amount, aircraft.speed, pitch);
            for (int i = 0; i < tilts.Length; i++)
                // not IsChildOf(transform): full physics moves every part out from under the aircraft, so only a broken-off part is skipped
                if (tilts[i] != null && parts[i] != null && !parts[i].GetComponent<AeroPart>().IsDetached())
                    tilts[i].localRotation = rest[i] * Quaternion.Euler(-deg, 0f, 0f);              // - = leading edge up, as the LERX tilt in SlatSchedule
            applied = deg > 0f;
        }
    }
}
