using System;
using System.Globalization;
using HarmonyLib;
using UnityEngine;

namespace NukeOps.NX
{
    // Gear lever in the Huntsmen (D19) cockpit: PIVOT_GearLever (made by the Unity builder, NukeOpsCockpitWiring.GearLever, under LOC_PIVOT_GearLever_Mount; zero local
    // rest rotation, the mount carries the frame, as PIVOT_Stick / PIVOT_Throttle) carries the lever mesh NX_Cockpit_D19_GearLever. This turns the pivot about its local X
    // between DOWN (rest) and UP with the aircraft's landing-gear state: Aircraft.gearState Extending / LockedExtended (and Uninitialized) = down, Retracting / LockedRetracted = up.
    // The throw is fast (a hand moves a lever in a fraction of a second) and follows the command, not the gear: it moves when the gear starts to move.
    // Config marker child of the pivot: GEARLEVERCFG_a<throwDeg>_s<seconds>_k<sign>   (sign +1/-1 found by the builder from the lever's own geometry).
    // Cosmetic and local: nothing physical is touched, nothing is networked.
    public sealed class GearLever : MonoBehaviour
    {
        float throwDeg = 24f, seconds = 0.45f, sign = 1f;
        Aircraft aircraft;
        Transform pivot;
        float amount = -1f;        // 0 = down, 1 = up; -1 = first frame

        internal static void Attach(Component owner)
        {
            var ac = owner as Aircraft;
            if (ac == null || !NxOwn.Is(ac) || ac.GetComponent<GearLever>() != null) return;
            Transform pivot = null; string cfg = null;
            foreach (var t in NxOwn.Scan(ac))
            {
                if (t.name == "PIVOT_GearLever") pivot = t;
                else if (t.name.StartsWith("GEARLEVERCFG_", StringComparison.Ordinal)) cfg = t.name;
            }
            if (pivot == null) return;                                      // nx and any cockpit without the lever pivot: unchanged
            var g = ac.gameObject.AddComponent<GearLever>();
            g.aircraft = ac; g.pivot = pivot;
            if (cfg != null) g.Parse(cfg);
            Plugin.Log.LogInfo($"Gear lever on {ac.name}: {g.throwDeg} deg in {g.seconds} s, sign {g.sign}");
        }

        void Parse(string name)
        {
            foreach (var part in name.Split('_'))
            {
                if (part.Length < 2) continue;
                if (!float.TryParse(part.Substring(1), NumberStyles.Float, CultureInfo.InvariantCulture, out var v)) continue;
                switch (part[0]) { case 'a': throwDeg = v; break; case 's': seconds = Mathf.Max(0.05f, v); break; case 'k': sign = v < 0f ? -1f : 1f; break; }
            }
        }

        void Update()
        {
            if (aircraft == null || pivot == null) return;
            var st = aircraft.gearState;
            float target = (st == LandingGear.GearState.Retracting || st == LandingGear.GearState.LockedRetracted) ? 1f : 0f;
            amount = amount < 0f ? target : Mathf.MoveTowards(amount, target, Time.deltaTime / seconds);
            float e = amount * amount * (3f - 2f * amount);
            pivot.localRotation = Quaternion.AngleAxis(sign * throwDeg * e, Vector3.right);
        }
    }

    // Gear lamps in the Huntsmen (D19) cockpit (director 2026-11-29: "keep the triangular ones, they should be green for down and off when retracted"):
    // NX_Cockpit_D19_Controls_Signal_GearNose / GearLeft / GearRight, three lenses in a triangle on the left cheek. Their colour is in the cockpit sheet's
    // emission map; this raises _EmissionColor on those three renderers when the gear is down and locked (Aircraft.gearState LockedExtended) and sets it to
    // black in every other state (retracting, up, extending). CockpitEmission leaves these three out, so the night glow never lights a lamp that should be off.
    // Cosmetic and local, same attach pattern as GearLever.
    public sealed class GearLamps : MonoBehaviour
    {
        public const float OnIntensity = 2.5f;                 // HDR multiplier on the lens emission when lit (reads in daylight)
        internal static readonly string[] Names = { "NX_Cockpit_D19_Controls_Signal_GearNose", "NX_Cockpit_D19_Controls_Signal_GearLeft", "NX_Cockpit_D19_Controls_Signal_GearRight" };
        static readonly int EmissionId = Shader.PropertyToID("_EmissionColor");
        Aircraft aircraft;
        Renderer[] lamps;
        MaterialPropertyBlock block;
        int lit = -1;                                          // -1 = not set yet, 0 = off, 1 = green

        internal static void Attach(Component owner)
        {
            var ac = owner as Aircraft;
            if (ac == null || !NxOwn.Is(ac) || ac.GetComponent<GearLamps>() != null) return;
            var list = new System.Collections.Generic.List<Renderer>(3);
            foreach (var t in NxOwn.Scan(ac))
                if (Array.IndexOf(Names, t.name) >= 0) { var r = t.GetComponent<Renderer>(); if (r != null) list.Add(r); }
            if (list.Count == 0) return;                       // nx and any cockpit without the gear lamps: unchanged
            var g = ac.gameObject.AddComponent<GearLamps>();
            g.aircraft = ac; g.lamps = list.ToArray(); g.block = new MaterialPropertyBlock();
            Plugin.Log.LogInfo($"Gear lamps on {ac.name}: {list.Count} lens(es)");
        }

        void LateUpdate()
        {
            if (aircraft == null) return;
            int want = aircraft.gearState == LandingGear.GearState.LockedExtended ? 1 : 0;
            if (want == lit) return;
            lit = want;
            var col = want == 1 ? Color.white * OnIntensity : Color.black;
            col.a = 1f;
            foreach (var r in lamps)
            {
                if (r == null) continue;
                r.GetPropertyBlock(block);
                block.SetColor(EmissionId, col);
                r.SetPropertyBlock(block);
            }
        }
    }

    static class GearLeverPatch
    {
        internal static void Apply(Harmony harmony)
        {
            var aircraft = global::NukeOps.NX.GameTypes.Named("Aircraft");
            var awake = aircraft != null ? AccessTools.Method(aircraft, "Awake") : null;
            if (awake == null) { Plugin.Log.LogError("Gear lever: Aircraft.Awake not found; the lever stays still"); return; }
            harmony.Patch(awake, postfix: new HarmonyMethod(typeof(GearLeverPatch), nameof(AfterAwake)));
        }

        static void AfterAwake(object __instance)
        {
            try { GearLever.Attach(__instance as Component); }
            catch (Exception e) { Plugin.Log.LogError("Gear lever attach failed: " + e); }
            try { GearLamps.Attach(__instance as Component); }
            catch (Exception e) { Plugin.Log.LogError("Gear lamps attach failed: " + e); }
        }
    }
}
