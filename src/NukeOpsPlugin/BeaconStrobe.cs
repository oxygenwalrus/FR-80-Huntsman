using System;
using HarmonyLib;
using UnityEngine;

namespace NukeOps.NX
{
    // Anti-collision beacons (Huntsmen): the two NX_SensorDeck_Beacon_L / _R meshes flash as a double strobe.
    // The game has no strobe component for aircraft (its blinking lights are the MeshLightSettings + MeshLightBlinking shader on ships and buildings, a billboard glow
    // that cannot colour a lens mesh), so this does what CockpitEmission does for the cockpit: a MaterialPropertyBlock raises _EmissionColor on the red lens material
    // of each beacon renderer (material index found by name, the metal housing is left alone), no material instances, no allocation per frame.
    // Between flashes the lens is dark (the lit material is only the colour; the builder leaves it with constant emission, which the block overrides).
    // Attached by an Aircraft.Awake postfix to an aircraft that has BOTH NX_SensorDeck_Beacon_L and _R (NX has a single beacon: unchanged).
    // Pattern (typical anti-collision: two quick flashes, a pause): flash 0.07 s, gap 0.11 s, flash 0.07 s, then dark to 1.2 s. Both beacons flash together.
    public sealed class BeaconStrobe : MonoBehaviour
    {
        const float Period = 1.2f, Flash = 0.07f, Gap = 0.11f;
        static readonly Color On = new Color(5.0f, 0.4f, 0.25f, 1f);       // HDR red-white, 2.5x the builder's constant glow (2.0, 0.16, 0.1)
        static readonly Color Off = new Color(0.02f, 0f, 0f, 1f);
        static readonly int EmissionId = Shader.PropertyToID("_EmissionColor");

        Renderer[] beacons;
        int[] lensIndex;
        MaterialPropertyBlock block;
        bool lit;
        float phase;

        internal static void Attach(Component aircraft)
        {
            if (aircraft == null || !NxOwn.Is(aircraft) || aircraft.GetComponent<BeaconStrobe>() != null) return;
            Renderer l = null, r = null;
            foreach (var t in NxOwn.Scan(aircraft))
            {
                if (t.name == "NX_SensorDeck_Beacon_L") l = t.GetComponent<Renderer>();
                else if (t.name == "NX_SensorDeck_Beacon_R") r = t.GetComponent<Renderer>();
            }
            if (l == null || r == null) return;
            var s = aircraft.gameObject.AddComponent<BeaconStrobe>();
            s.beacons = new[] { l, r };
            s.lensIndex = new int[2];
            for (int i = 0; i < 2; i++)
            {
                var mats = s.beacons[i].sharedMaterials;
                int idx = -1;
                for (int m = 0; m < mats.Length; m++) if (mats[m] != null && mats[m].name.Contains("Light")) idx = m;
                if (idx < 0) idx = mats.Length - 1;
                s.lensIndex[i] = idx;
            }
            s.block = new MaterialPropertyBlock();
            s.phase = UnityEngine.Random.value * Period;                   // each aircraft starts at its own point of the pattern
            Plugin.Log.LogInfo($"Beacon strobe on {aircraft.name}: {l.name}, {r.name}, lens material slots {s.lensIndex[0]}/{s.lensIndex[1]}");
        }

        static bool InFlash(float t)
        {
            t %= Period;
            return t < Flash || (t >= Flash + Gap && t < 2f * Flash + Gap);
        }

        void Update()
        {
            bool now = InFlash(Time.time + phase);
            if (now == lit && Time.frameCount % 120 != 0) return;           // re-apply now and then in case the renderer was rebuilt (damage swap)
            lit = now;
            var col = now ? On : Off;
            for (int i = 0; i < beacons.Length; i++)
            {
                var r = beacons[i];
                if (r == null) continue;
                r.GetPropertyBlock(block, lensIndex[i]);
                block.SetColor(EmissionId, col);
                r.SetPropertyBlock(block, lensIndex[i]);
            }
        }
    }

    static class BeaconStrobePatch
    {
        internal static void Apply(Harmony harmony)
        {
            var aircraft = global::NukeOps.NX.GameTypes.Named("Aircraft");
            var awake = aircraft != null ? AccessTools.Method(aircraft, "Awake") : null;
            if (awake == null) { Plugin.Log.LogError("Beacon strobe: Aircraft.Awake not found; beacons stay steady"); return; }
            harmony.Patch(awake, postfix: new HarmonyMethod(typeof(BeaconStrobePatch), nameof(AfterAwake)));
        }

        static void AfterAwake(object __instance)
        {
            try { BeaconStrobe.Attach(__instance as Component); }
            catch (Exception e) { Plugin.Log.LogError("Beacon strobe attach failed: " + e); }
        }
    }
}
