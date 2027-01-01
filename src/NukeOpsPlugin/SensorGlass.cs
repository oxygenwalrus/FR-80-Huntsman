using System;
using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;

namespace NukeOps.NX
{
    // Colour-shift sensor glass (Huntsmen; director 2026-11-24, an F-35 EOTS picture: "where the angel you view from changes the colour as real glass does" / "build the plugin").
    // Round 4 (2026-11-30): the DAS windows are dark smoked glass without markers (builder, M_NX_DasGlass) and are not touched here; only the EOTS window shifts colour.
    // The builder (NukeOpsSensorGlass.cs) splits the EOTS window into one submesh per flat pane and leaves one empty child per pane,
    // "SGLASS_<submesh>", at the pane's centre with its +Z along the pane's outward normal. This driver colours each pane by the angle between that normal and the camera:
    // gold seen straight on, then green, teal, blue, violet towards grazing. A MaterialPropertyBlock per submesh: no material instances, no allocation per frame.
    // Attached by an Aircraft.Awake postfix to this DLL's aircraft when it carries the markers; beyond FarM from the camera the panes keep their last colour.
    public sealed class SensorGlass : MonoBehaviour
    {
        const float FarM = 250f, StepDeg = 0.6f;
        static readonly int BaseColorId = Shader.PropertyToID("_BaseColor");
        // facing = 1 - cos(view angle): 0 straight on .. 1 grazing
        static readonly float[] Stops = { 0.00f, 0.25f, 0.45f, 0.65f, 0.82f, 1.00f };
        static readonly Color[] Ramp =
        {
            new Color(0.75f, 0.64f, 0.25f), new Color(0.58f, 0.74f, 0.34f), new Color(0.24f, 0.68f, 0.63f),
            new Color(0.34f, 0.53f, 0.74f), new Color(0.64f, 0.38f, 0.66f), new Color(0.43f, 0.31f, 0.58f),
        };

        struct Pane { public Renderer r; public int sub; public Transform m; public float last; }
        Pane[] panes;
        MaterialPropertyBlock block;

        internal static Color Colour(float facing)
        {
            facing = Mathf.Clamp01(facing);
            for (int i = 1; i < Stops.Length; i++)
                if (facing <= Stops[i]) return Color.Lerp(Ramp[i - 1], Ramp[i], (facing - Stops[i - 1]) / (Stops[i] - Stops[i - 1]));
            return Ramp[Ramp.Length - 1];
        }

        internal static void Attach(Component aircraft)
        {
            if (aircraft == null || !NxOwn.Is(aircraft) || aircraft.GetComponent<SensorGlass>() != null) return;
            var list = new List<Pane>();
            foreach (var t in NxOwn.Scan(aircraft))
            {
                if (!t.name.StartsWith("SGLASS_", StringComparison.Ordinal) || t.parent == null) continue;
                var r = t.parent.GetComponent<Renderer>();
                if (r == null || !int.TryParse(t.name.Substring(7), out int sub) || sub < 0 || sub >= r.sharedMaterials.Length) continue;
                list.Add(new Pane { r = r, sub = sub, m = t, last = -1f });
            }
            if (list.Count == 0) return;
            var s = aircraft.gameObject.AddComponent<SensorGlass>();
            s.panes = list.ToArray();
            s.block = new MaterialPropertyBlock();
            Plugin.Log.LogInfo($"Sensor glass on {aircraft.name}: {list.Count} panes");
        }

        void LateUpdate()
        {
            var cam = Camera.main;
            if (cam == null || panes == null) return;
            var eye = cam.transform.position;
            if ((eye - transform.position).sqrMagnitude > FarM * FarM) return;
            bool refresh = Time.frameCount % 240 == 0;                      // re-apply now and then in case a renderer was rebuilt (damage swap)
            for (int i = 0; i < panes.Length; i++)
            {
                if (panes[i].r == null || panes[i].m == null) continue;
                var d = eye - panes[i].m.position;
                float cos = Mathf.Clamp01(Mathf.Abs(Vector3.Dot(d.normalized, panes[i].m.forward)));
                float deg = Mathf.Acos(cos) * Mathf.Rad2Deg;
                if (!refresh && Mathf.Abs(deg - panes[i].last) < StepDeg) continue;
                panes[i].last = deg;
                panes[i].r.GetPropertyBlock(block, panes[i].sub);
                block.SetColor(BaseColorId, Colour(1f - cos));
                panes[i].r.SetPropertyBlock(block, panes[i].sub);
            }
        }
    }

    static class SensorGlassPatch
    {
        internal static void Apply(Harmony harmony)
        {
            var aircraft = global::NukeOps.NX.GameTypes.Named("Aircraft");
            var awake = aircraft != null ? AccessTools.Method(aircraft, "Awake") : null;
            if (awake == null) { Plugin.Log.LogError("Sensor glass: Aircraft.Awake not found; panes keep their plain colour"); return; }
            harmony.Patch(awake, postfix: new HarmonyMethod(typeof(SensorGlassPatch), nameof(AfterAwake)));
        }

        static void AfterAwake(object __instance)
        {
            try { SensorGlass.Attach(__instance as Component); }
            catch (Exception e) { Plugin.Log.LogError("Sensor glass attach failed: " + e); }
        }
    }
}
