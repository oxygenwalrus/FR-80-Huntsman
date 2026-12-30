using System.Collections.Generic;
using HarmonyLib;
using NuclearOption.PhysicalHUD;
using TMPro;
using UnityEngine;

namespace NukeOps.NX
{
    // The game hangs a missile's launch range scale at the right of the visor, and its MAX / NEZ / MIN words run into the altitude, the climb rate and the store count beside it.
    // In the Huntsman the whole scale stands a little further in, just clear of that column. (The column is measured, as its letters follow the pilot's text size.)
    internal static class VisorRangeScale
    {
        const float Gap = .7f, Most = 6f;
        static readonly System.Reflection.FieldInfo top = AccessTools.Field(typeof(PhysicalHUDMissileState), "rMaxTransform");
        static readonly System.Reflection.FieldInfo[] words =
        {
            AccessTools.Field(typeof(PhysicalHUDMissileState), "maxRangeText"), AccessTools.Field(typeof(PhysicalHUDMissileState), "minRangeText"), AccessTools.Field(typeof(PhysicalHUDMissileState), "noEscapeRangeText"),
        };
        static PhysicalAltitudeGauge gauge; static float column;        // where the altitude block hangs on the visor's centre
        static PhysicalHUDMissileState state; static Transform scale; static TextMeshPro[] says; static float built, widest, next;

        // words that start at `left` (in `frame`) and are `width` wide would run into the scale or the TGT beside it
        // The game's gauges are objects seen by its HUD camera, the visor's own words are laid out on the screen: a gauge's place in the words' units.
        static bool OnGlass(Vector3 world, out Vector2 at)
        {
            at = default;
            var hud = SceneSingleton<PhysicalHUDRoot>.i != null ? SceneSingleton<PhysicalHUDRoot>.i.HUDOverlayCamera : null;
            var eye = SceneSingleton<CameraStateManager>.i != null ? SceneSingleton<CameraStateManager>.i.mainCamera : null;
            if (hud == null || eye == null) return false;
            var v = hud.WorldToViewportPoint(world);
            at = Vector2.Scale(new Vector2(v.x - .5f, v.y - .5f), eye.pixelRect.size) / Mathf.Clamp(eye.pixelHeight / 1080f, .7f, 2.5f);
            return v.z > 0f;
        }
        // words that start at `left` and are `width` wide would run into the scale or the TGT beside it
        internal static bool Crosses(float left, float width)
        {
            var bar = state != null ? top.GetValue(state) as Transform : null;      // the MAX mark stands on the bar
            if (bar == null || !bar.gameObject.activeInHierarchy || !OnGlass(bar.position, out var at)) return false;
            return left < at.x + 40f && left + width > at.x - 45f;
        }

        static PhysicalHUDAppManager manager; static float blocksAt;
        static readonly Dictionary<MonoBehaviour, Rect> blocks = new Dictionary<MonoBehaviour, Rect>();
        // Where the arrow and the words under it may stand: pushed outward past any gauge they would cover.
        internal static Vector2 Clear(Vector2 point)
        {
            if (manager == null) return point;
            if (Time.unscaledTime >= blocksAt)
            {
                blocksAt = Time.unscaledTime + .5f; blocks.Clear();
                foreach (var t in manager.GetComponentsInChildren<TextMeshPro>())
                {
                    if (!t.enabled || t.textBounds.size.x < .1f || t.textBounds.size.x > 50f) continue;
                    MonoBehaviour owner = null;
                    foreach (var m in t.GetComponentsInParent<MonoBehaviour>()) { var n = m.GetType().Name; if (n.StartsWith("Physical") && n != "PhysicalTextStyleApplier" && !n.StartsWith("PhysicalHUD")) { owner = m; break; } }
                    if (owner == null) continue;
                    if (!OnGlass(t.transform.TransformPoint(t.textBounds.min), out var a) || !OnGlass(t.transform.TransformPoint(t.textBounds.max), out var b)) continue;
                    var r = Rect.MinMaxRect(Mathf.Min(a.x, b.x), Mathf.Min(a.y, b.y), Mathf.Max(a.x, b.x), Mathf.Max(a.y, b.y));
                    if (blocks.TryGetValue(owner, out var was)) r = Rect.MinMaxRect(Mathf.Min(r.xMin, was.xMin), Mathf.Min(r.yMin, was.yMin), Mathf.Max(r.xMax, was.xMax), Mathf.Max(r.yMax, was.yMax));
                    blocks[owner] = r;
                }
            }
            float side = point.x < 0f ? -1f : 1f;
            for (int pass = 0; pass < 3; pass++)
                foreach (var r in blocks.Values)
                    if (r.width < 500f && Mathf.Abs(r.center.x) > 120f && r.Overlaps(new Rect(point.x - 70f, point.y - 60f, 140f, 76f)))
                        point.x = side > 0f ? Mathf.Max(point.x, r.xMax + 72f) : Mathf.Min(point.x, r.xMin - 72f);
            return point;
        }

        internal static void Apply(Harmony harmony)
        {
            if (top == null) { Plugin.Log.LogWarning("Visor range scale stays where the game has it: its parts are not found"); return; }
            harmony.Patch(AccessTools.Method(typeof(PhysicalHUDMissileState), "UpdateWeaponDisplay"), postfix: new HarmonyMethod(typeof(VisorRangeScale), nameof(Place)));
        }
        // before the game notes the docking places, so the block hangs where it was made to
        internal static void Column(PhysicalHUDAppManager apps)
        {
            manager = apps; blocksAt = 0f;
            gauge = apps.GetComponentInChildren<PhysicalAltitudeGauge>(true);
            var centre = SceneSingleton<PhysicalHUDRoot>.i != null ? SceneSingleton<PhysicalHUDRoot>.i.HUDCenter : null;
            if (gauge != null && centre != null) column = centre.InverseTransformPoint(gauge.transform.position).x; else gauge = null;
        }
        static void Place(PhysicalHUDMissileState __instance, Aircraft __0)
        {
            if (state != __instance)
            {
                state = __instance; widest = 0f; next = 0f;
                scale = (top.GetValue(state) as Transform)?.parent; if (scale == null) return;
                built = scale.localPosition.x; var found = new List<TextMeshPro>();
                foreach (var w in words) if (w?.GetValue(state) is TextMeshPro t && t) found.Add(t);
                says = found.ToArray();
            }
            if (scale == null || Time.unscaledTime < next) return;
            next = Time.unscaledTime + .25f;
            float x = built;
            if (gauge != null && NxOwn.Is(__0))
            {
                float edge = float.MaxValue;
                foreach (var t in gauge.GetComponentsInChildren<TextMeshPro>()) if (t.enabled && t.textBounds.size.x > .1f && t.textBounds.size.x < 50f) edge = Mathf.Min(edge, gauge.transform.InverseTransformPoint(t.transform.TransformPoint(t.textBounds.min)).x);
                foreach (var t in says) if (t.enabled && t.textBounds.size.x > .1f && t.textBounds.size.x < 50f) widest = Mathf.Max(widest, scale.InverseTransformPoint(t.transform.TransformPoint(t.textBounds.max)).x);
                if (edge < 1000f && widest > 0f) x = Mathf.Clamp(column + edge - Gap - widest, built - Most, built);
            }
            var p = scale.localPosition;
            if (Mathf.Abs(p.x - x) < .01f) return;
            p.x = x; scale.localPosition = p;
        }
    }
}
