using System;
using System.Reflection;
using HarmonyLib;
using UnityEngine;

namespace NukeOps.NX
{
    // Night lighting for the NX cockpit (user 2026-10-12: "all legends and lenses should glow at night; day look unchanged").
    // The cockpit atlases carry an emission map (E: legends and lenses); the editor step NukeOpsCockpitMaterials leaves
    // _EmissionColor BLACK on M_NX_Cockpit / M_NX_Panels, so by day nothing changes. This component raises _EmissionColor through a
    // MaterialPropertyBlock on the two cockpit renderers when LevelInfo's daylight factor falls: no material instances, no allocation per frame.
    //
    // Same pattern as ExhaustPlume.cs / LevconSchedule.cs: a Harmony postfix on Aircraft.Awake attaches it to an aircraft that has
    // NX_Cockpit_Int (the NX); every lookup is null-safe. LevelInfo.i (NetworkSceneSingleton<LevelInfo>.i) and GetDaylightFactor(Vector3)
    // are read with reflection once. If the daylight factor cannot be read the cockpit stays in day mode (emission off).
    public sealed class CockpitEmission : MonoBehaviour
    {
        public const float Intensity = 1.8f;             // HDR multiplier on the emission map at full night
        public const float DayAbove = 0.30f;             // daylight factor at or above which the cockpit is in day mode
        public const float NightBelow = 0.08f;           // daylight factor at or below which the legends are at full glow
        const float Rate = 1.5f;                         // glow changes at most this much per second (dusk fade)

        static readonly int EmissionId = Shader.PropertyToID("_EmissionColor");
        static readonly int EmissionMapId = Shader.PropertyToID("_EmissionMap");

        Renderer[] targets;
        MaterialPropertyBlock block;
        float level = -1f;
        FieldInfo levelInfoField;
        MethodInfo daylight;
        float nextProbe;

        internal static void Attach(Component aircraft)
        {
            if (aircraft == null || !NxOwn.Is(aircraft) || aircraft.GetComponent<CockpitEmission>() != null) return;
            var list = new System.Collections.Generic.List<Renderer>(2);
            foreach (var t in NxOwn.Scan(aircraft))
            {
                if (t.name != "NX_Cockpit_Int" && t.name != "NX_Canopy_FrameInt" && !(t.name.StartsWith("NX_Cockpit_D19_", StringComparison.Ordinal) && !t.name.StartsWith("NX_Cockpit_D19_Screen_", StringComparison.Ordinal))) continue;   // D19 (Huntsmen): every cockpit object but the live screens (their emission is the tac-screen texture); no emission map = skipped just below
                if (Array.IndexOf(GearLamps.Names, t.name) >= 0) continue;   // the gear lamps are lit by GearLamps (green when down, off otherwise), not by the night glow
                var r = t.GetComponent<Renderer>();
                if (r == null) continue;
                bool hasMap = false;
                foreach (var m in r.sharedMaterials) if (m != null && m.HasProperty(EmissionMapId) && m.GetTexture(EmissionMapId) != null) hasMap = true;
                if (hasMap) list.Add(r);
            }
            if (list.Count == 0) return;                                    // not an NX, or a bundle built before the emission map
            var c = aircraft.gameObject.AddComponent<CockpitEmission>();
            c.targets = list.ToArray();
            c.block = new MaterialPropertyBlock();
            var li = global::NukeOps.NX.GameTypes.Named("LevelInfo");
            if (li != null)
            {
                c.levelInfoField = li.GetField("i", BindingFlags.Public | BindingFlags.Static | BindingFlags.FlattenHierarchy);
                c.daylight = AccessTools.Method(li, "GetDaylightFactor", new[] { typeof(Vector3) });
            }
            Plugin.Log.LogInfo($"Cockpit night emission on {aircraft.name}: {list.Count} renderer(s); daylight source {(c.daylight != null ? "LevelInfo.GetDaylightFactor" : "none (day mode)")}");
        }

        float TargetLevel()
        {
            try
            {
                var inst = levelInfoField?.GetValue(null);
                if (inst == null || daylight == null) return 0f;
                float day = (float)daylight.Invoke(inst, new object[] { transform.position });
                return 1f - Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(NightBelow, DayAbove, day));
            }
            catch (Exception) { return 0f; }
        }

        void LateUpdate()
        {
            if (Time.unscaledTime < nextProbe) return;                      // the sun moves slowly: 4 probes per second are plenty
            nextProbe = Time.unscaledTime + 0.25f;
            float want = TargetLevel();
            float step = Rate * 0.25f;
            float next = level < 0f ? want : Mathf.MoveTowards(level, want, step);
            if (Mathf.Abs(next - level) < 0.002f) return;
            level = next;
            var col = Color.white * (level * Intensity);
            col.a = 1f;
            foreach (var r in targets)
            {
                if (r == null) continue;
                r.GetPropertyBlock(block);
                block.SetColor(EmissionId, col);
                r.SetPropertyBlock(block);
            }
        }
    }

    static class CockpitEmissionPatch
    {
        internal static void Apply(Harmony harmony)
        {
            var aircraft = global::NukeOps.NX.GameTypes.Named("Aircraft");
            var awake = aircraft != null ? AccessTools.Method(aircraft, "Awake") : null;
            if (awake == null) { Plugin.Log.LogError("Cockpit emission: Aircraft.Awake not found; legends stay unlit"); return; }
            harmony.Patch(awake, postfix: new HarmonyMethod(typeof(CockpitEmissionPatch), nameof(AfterAwake)));
        }

        static void AfterAwake(object __instance)
        {
            try { CockpitEmission.Attach(__instance as Component); }
            catch (Exception e) { Plugin.Log.LogError("Cockpit emission attach failed: " + e); }
        }
    }
}
