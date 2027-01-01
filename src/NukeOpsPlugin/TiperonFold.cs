using System;
using System.Globalization;
using HarmonyLib;
using UnityEngine;

namespace NukeOps.NX
{
    // Tiperon ground fold (DEC-0124): the two all-moving wing tips fold up on the ground, look only.
    // The builder puts a FOLD_Tiperon_<side> layer inside each CS_Tiperon_<side> pivot and moves the pivot's mesh children under it; the layer
    // sits on the tiperon root rib with aircraft-aligned axes, so its local Z is the chordwise root joint line. This script turns only that layer.
    // Nothing physical is touched: the Rigidbody, AeroPart, joint, collider and the lift frame are not under the layer.
    // No networking: the target comes from state every client already has (the aircraft's own velocity and the landing gear's spring compression),
    // evaluated locally in Update. Fold below foldBelowMs on the wheels, unfold above unfoldAboveMs or when airborne (hysteresis between).
    // Tuning arrives in the name of a FOLDCFG_a<angle>_s<seconds>_b<foldBelow>_u<unfoldAbove> marker under the aircraft root (nx_tuning_v8.json "fold").
    public sealed class TiperonFold : MonoBehaviour
    {
        float angleDeg = 100f, seconds = 1.5f, foldBelow = 12f, unfoldAbove = 15f;
        Rigidbody rb;
        Transform[] layers;
        Quaternion[] rest;
        Quaternion[] foldedRot;
        Component[] gears;
        System.Reflection.FieldInfo compression;
        float amount;          // 0 = open, 1 = folded
        bool wantFold;

        internal static void Attach(Component aircraft)
        {
            if (aircraft == null || aircraft.GetComponent<TiperonFold>() != null) return;
            Transform l = null, r = null; string cfg = null;
            foreach (var t in aircraft.GetComponentsInChildren<Transform>(true))
            {
                if (t.name == "FOLD_Tiperon_L") l = t;
                else if (t.name == "FOLD_Tiperon_R") r = t;
                else if (t.name.StartsWith("FOLDCFG_")) cfg = t.name;
            }
            if (l == null || r == null) return;                    // not an NX with the fold layers
            var s = aircraft.gameObject.AddComponent<TiperonFold>();
            s.rb = aircraft.GetComponent<Rigidbody>();
            if (cfg != null) s.ParseConfig(cfg);
            s.layers = new[] { l, r };
            s.rest = new[] { l.localRotation, r.localRotation };
            s.foldedRot = new Quaternion[2];
            for (int i = 0; i < 2; i++) s.foldedRot[i] = s.rest[i] * Quaternion.Euler(0f, 0f, s.UpSign(s.layers[i], aircraft.transform) * s.angleDeg);
            var gearType = global::NukeOps.NX.GameTypes.Named("LandingGear");
            if (gearType != null)
            {
                s.gears = aircraft.GetComponentsInChildren(gearType, true);
                s.compression = AccessTools.Field(gearType, "compressionDistance");
            }
            Plugin.Log.LogInfo($"Tiperon fold on {aircraft.name}: {s.angleDeg} deg, {s.seconds} s, fold below {s.foldBelow} m/s, unfold above {s.unfoldAbove} m/s, {(s.gears != null ? s.gears.Length : 0)} gear(s)");
        }

        void ParseConfig(string name)
        {   // FOLDCFG_a100_s1.5_b12_u15
            foreach (var part in name.Split('_'))
            {
                if (part.Length < 2) continue;
                if (!float.TryParse(part.Substring(1), NumberStyles.Float, CultureInfo.InvariantCulture, out var v)) continue;
                switch (part[0]) { case 'a': angleDeg = v; break; case 's': seconds = Mathf.Max(0.05f, v); break; case 'b': foldBelow = v; break; case 'u': unfoldAbove = v; break; }
            }
        }

        // +1 or -1: the sense of a turn about the layer's local Z that lifts the tip's outboard mass toward aircraft up (works for either handedness/side)
        float UpSign(Transform layer, Transform aircraft)
        {
            var rs = layer.GetComponentsInChildren<Renderer>(true);
            if (rs.Length == 0) return 1f;
            var b = rs[0].bounds; foreach (var r in rs) b.Encapsulate(r.bounds);
            var o = b.center - layer.position;
            var p = layer.parent != null ? layer.parent.rotation : Quaternion.identity;
            var up = aircraft.up;
            float plus = Vector3.Dot(p * (Quaternion.Euler(0f, 0f, 30f) * (Quaternion.Inverse(p) * o)), up);
            float minus = Vector3.Dot(p * (Quaternion.Euler(0f, 0f, -30f) * (Quaternion.Inverse(p) * o)), up);
            return plus >= minus ? 1f : -1f;
        }

        bool OnWheels()
        {
            if (gears == null || compression == null) return false;
            foreach (var g in gears)
            {
                if (g == null) continue;
                try { if ((float)compression.GetValue(g) > 0.001f) return true; } catch { }
            }
            return false;
        }

        void Update()
        {
            if (rb == null || layers == null) return;
            float v = rb.velocity.magnitude;
            bool ground = OnWheels();
            if (!ground || v > unfoldAbove) wantFold = false;
            else if (v < foldBelow) wantFold = true;
            float target = wantFold ? 1f : 0f;
            if (Mathf.Approximately(amount, target)) return;
            amount = Mathf.MoveTowards(amount, target, Time.deltaTime / seconds);
            float e = amount * amount * (3f - 2f * amount);        // ease in/out
            for (int i = 0; i < layers.Length; i++)
                if (layers[i] != null) layers[i].localRotation = Quaternion.Slerp(rest[i], foldedRot[i], e);
        }
    }

    static class TiperonFoldPatch
    {
        internal static void Apply(Harmony harmony)
        {
            var aircraft = global::NukeOps.NX.GameTypes.Named("Aircraft");
            var awake = aircraft != null ? AccessTools.Method(aircraft, "Awake") : null;
            if (awake == null) { Plugin.Log.LogError("Tiperon fold: Aircraft.Awake not found; tiperons stay open"); return; }
            harmony.Patch(awake, postfix: new HarmonyMethod(typeof(TiperonFoldPatch), nameof(AfterAwake)));
        }

        static void AfterAwake(object __instance)
        {
            try { TiperonFold.Attach(__instance as Component); }
            catch (Exception e) { Plugin.Log.LogError("Tiperon fold attach failed: " + e); }
        }
    }
}
