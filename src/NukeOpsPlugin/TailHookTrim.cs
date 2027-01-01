using System;
using System.Globalization;
using HarmonyLib;
using UnityEngine;

namespace NukeOps.NX
{
    // Huntsmen tail hook (DEC-0247, DEC-0258): the hook itself is the game's own mount (TailHook_Multirole1, placed by reference); its component turns the arm between
    // `stowedAngle` and `deployedAngle`, serialised on the game's prefab, which the mod cannot change. The stock 50.2 deg below the horizon hangs the tip below the Huntsmen's
    // wheels, so the aircraft's data (Data/nx_tailhook_<airframe>.json `deploy`, computed by the tail_hook part as the largest angle that keeps the arm 50 mm off the ground on
    // the roll-out) arrives as one empty child TAILHOOK_a<euler deg> of the aircraft root (the builder's ApplyTailHookMarker), and this sets `deployedAngle` on THAT aircraft's
    // hook only, once, when the hook starts. No marker (nx, taipan, any other aircraft) = the stock angle, nothing touched.
    static class TailHookTrim
    {
        const string Prefix = "TAILHOOK_a";

        internal static void Apply(Harmony harmony)
        {
            var hook = global::NukeOps.NX.GameTypes.Named("TailHook");
            var start = hook != null ? AccessTools.Method(hook, "Start") : null;
            if (start == null) { Plugin.Log.LogWarning("Tail hook trim: TailHook.Start not found; the stock deployed angle stays"); return; }
            harmony.Patch(start, postfix: new HarmonyMethod(typeof(TailHookTrim), nameof(AfterStart)));
        }

        static void AfterStart(Component __instance)
        {
            try
            {
                var ac = __instance.GetComponentInParent<Aircraft>();
                if (ac == null || !NxOwn.Is(ac)) return;                                         // only the hook of this DLL's aircraft (no scan for any other)
                foreach (var t in ac.GetComponentsInChildren<Transform>(true))
                {
                    if (!t.name.StartsWith(Prefix, StringComparison.Ordinal)) continue;
                    if (!float.TryParse(t.name.Substring(Prefix.Length), NumberStyles.Float, CultureInfo.InvariantCulture, out var euler) || euler < 90f || euler > 190f) return;
                    var f = AccessTools.Field(__instance.GetType(), "deployedAngle");
                    if (f == null) { Plugin.Log.LogWarning("Tail hook trim: TailHook.deployedAngle not found"); return; }
                    var was = (float)f.GetValue(__instance);
                    f.SetValue(__instance, euler);
                    Plugin.Log.LogInfo($"Tail hook trim on {ac.name}: deployedAngle {was:F2} -> {euler:F2}");
#if NXF_HOOKCOVER
                    TailHookOwnRay.Register(__instance, ac);                // this hook's ray and contacts ignore the aircraft's own parts (TailHookOwnRay.cs)
#endif
                    return;
                }
            }
            catch (Exception e) { Plugin.Log.LogError("Tail hook trim failed: " + e); }
        }
    }
}
