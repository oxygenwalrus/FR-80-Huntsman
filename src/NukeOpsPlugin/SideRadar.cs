using System;
using HarmonyLib;
using UnityEngine;

namespace NukeOps.NX
{
    // Huntsmen side-looking radars (DEC-0448: working, no effect on other characteristics or flight). The builder (NukeOpsAircraftBuilder, tuning "sideRadar") puts two extra Radar components on
    // SIDERADAR_L / SIDERADAR_R under the locators LOC_SideRadar_L / _R: copies of the main radar with a 45 degree cone about the locator's +Z, their own range, no power draw. A game Radar
    // makes itself the unit's radar when it wakes (Radar.Awake: attachedUnit.radar = this) and Aircraft keeps the last one as its default radar, so left alone the HUD toggle, the radar map and
    // the range ring would follow a side radar. This patch (1) after a side radar wakes, hands Aircraft.radar back to the main radar (the one not named SIDERADAR_), and (2) adds a driver that
    // mirrors the main radar's on / off to the side radars, so "Radar Disarmed" silences all three and a destroyed main radar silences the sides. Contacts found by a side radar go through the
    // game's own detection path (DetectTarget -> faction tracking), so they show on the map and the HUD like any radar contact.
    // No-op without SIDERADAR_ objects.
    public sealed class SideRadarLink : MonoBehaviour
    {
        Radar side, main;
        internal static readonly string Prefix = "SIDERADAR_";

        internal static Radar MainOf(Aircraft ac)
        {
            foreach (var r in ac.GetComponentsInChildren<Radar>(true))
                if (r != null && !r.name.StartsWith(Prefix, StringComparison.Ordinal)) return r;
            return null;
        }

        internal static void AfterWake(Radar r)
        {
            if (r == null || !r.name.StartsWith(Prefix, StringComparison.Ordinal)) return;
            var ac = r.GetComponentInParent<Aircraft>();
            if (ac == null || !NxOwn.Is(ac)) return;
            var main = MainOf(ac);
            if (main != null) ac.radar = main;             // a side radar must not become the aircraft's radar (if the main radar wakes after this, it sets itself)
            var link = r.GetComponent<SideRadarLink>() ?? r.gameObject.AddComponent<SideRadarLink>();
            link.side = r; link.main = main;
        }

        void Update()
        {
            if (side == null) { enabled = false; return; }
            if (main == null) { main = MainOf(side.GetComponentInParent<Aircraft>()); }
            side.activated = main != null && main.activated;
        }
    }

    static class SideRadarPatch
    {
        internal static void Apply(Harmony harmony)
        {
            var awake = AccessTools.Method(typeof(Radar), "Awake");
            if (awake == null) { Plugin.Log.LogError("Side radar: Radar.Awake not found; side radars would take over the aircraft's radar slot"); return; }
            harmony.Patch(awake, postfix: new HarmonyMethod(typeof(SideRadarPatch), nameof(AfterAwake)));
        }

        static void AfterAwake(Radar __instance)
        {
            try { SideRadarLink.AfterWake(__instance); }
            catch (Exception e) { Plugin.Log.LogError("Side radar link failed: " + e); }
        }
    }
}
