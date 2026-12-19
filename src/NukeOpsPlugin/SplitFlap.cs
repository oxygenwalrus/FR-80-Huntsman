using System;
using System.Reflection;
using System.Runtime.CompilerServices;
using HarmonyLib;
using UnityEngine;

namespace NukeOps.NX
{
    // Huntsmen split flaps (DEC-0353, director: "Fins folded but also airbrake"): the outer elevons split into two halves (the game's own ControlSurface split fields, wired by the
    // builder's `split` tuning block). The game opens a split surface from the yaw input at EVERY speed and opens both sides fully at throttle 0. Wanted: yaw only while the folding
    // fins cannot steer (FinFold has locked the rudders: any fin angle below fully up), and the idle-throttle airbrake at any speed.
    // How: a split surface reads the aircraft's shared ControlInputs object. Each split surface here gets its own ControlInputs copy, refreshed right before the game reads it
    // (prefix on ControlSurface.UpdateJobFields), the same in every field except yaw, which is 0 while the fins are up. Throttle passes through, so the airbrake stays native.
    // A split surface must never be SetLocked: the game zeroes its throttle then, which opens it fully (so FinFold does not lock it). Per-client, no networking.
    // Acts only with a SPLITCFG_g1 marker under the root and a FinFold on the aircraft; otherwise the stock behaviour stays.
    sealed class SplitGate
    {
        internal FinFold fins;
#if NXF_ARGUS
        internal FcsShaper shaper;
#endif
        internal readonly ControlInputs copy = new ControlInputs();
        internal ControlInputs live;
        internal bool failed;                               // set after the first exception: the surface keeps the game's own inputs, nothing is logged again
    }

    static class SplitFlapPatch
    {
        static readonly ConditionalWeakTable<ControlSurface, SplitGate> gates = new ConditionalWeakTable<ControlSurface, SplitGate>();
        static FieldInfo inputsField, upperField;
        static bool any;                                    // false = no own aircraft with split flaps seen yet: the prefix returns at once

        internal static void Apply(Harmony harmony)
        {
            inputsField = AccessTools.Field(typeof(ControlSurface), "controlInputs");
            upperField = AccessTools.Field(typeof(ControlSurface), "splitUpper");
            var update = AccessTools.Method(typeof(ControlSurface), "UpdateJobFields");
            var awake = AccessTools.Method(typeof(Aircraft), "Awake");
            if (inputsField == null || upperField == null || update == null || awake == null)
            { Plugin.Log.LogError("Split flap: ControlSurface fields / UpdateJobFields / Aircraft.Awake not found; the split flaps yaw at every speed"); return; }
            harmony.Patch(awake, postfix: new HarmonyMethod(typeof(SplitFlapPatch), nameof(AfterAwake)) { priority = Priority.Low });   // after FinFold's postfix
            harmony.Patch(update, prefix: new HarmonyMethod(typeof(SplitFlapPatch), nameof(BeforeUpdate)));
        }

        static void AfterAwake(object __instance)
        {
            try { Attach(__instance as Aircraft); }
            catch (Exception e) { Plugin.Log.LogError("Split flap attach failed: " + e); }
        }

        static void Attach(Aircraft ac)
        {
            if (ac == null || !NxOwn.Is(ac)) return;
            bool marked = false;
            foreach (var t in NxOwn.Scan(ac)) if (t.name == "SPLITCFG_g1") { marked = true; break; }
            if (!marked) return;
            var fins = ac.GetComponent<FinFold>();
            if (fins == null) { Plugin.Log.LogWarning("Split flap: SPLITCFG_g1 but no folding fins on " + ac.name + "; the split flaps yaw at every speed"); return; }
            int n = 0;
            foreach (var cs in ac.GetComponentsInChildren<ControlSurface>(true))
            {
                var upper = upperField.GetValue(cs) as Transform;
                if (upper == null) continue;
                if (gates.TryGetValue(cs, out var old))              // Awake ran twice: hand the game's own inputs back before the new gate takes the field
                {
                    if (old.live != null && ReferenceEquals(inputsField.GetValue(cs), old.copy)) inputsField.SetValue(cs, old.live);
                    gates.Remove(cs);
                }
                gates.Add(cs, new SplitGate { fins = fins });
                n++;
            }
            any |= n > 0;
            Plugin.Log.LogInfo($"Split flap on {ac.name}: {n} surface(s), yaw with locked rudders or active post-stall blend, airbrake at idle throttle");
        }

        static void BeforeUpdate(ControlSurface __instance)
        {
            if (!any || !gates.TryGetValue(__instance, out var g) || g.failed) return;
            try
            {
                var now = inputsField.GetValue(__instance) as ControlInputs;
                if (now == null) return;
                if (!ReferenceEquals(now, g.copy)) { g.live = now; inputsField.SetValue(__instance, g.copy); }     // first time (ControlSurface.Awake may run after Aircraft.Awake), or the game set it again
                if (g.live == null) return;
                g.copy.pitch = g.live.pitch; g.copy.roll = g.live.roll; g.copy.throttle = g.live.throttle; g.copy.brake = g.live.brake; g.copy.customAxis1 = g.live.customAxis1;
                float authority = g.fins != null && g.fins.RuddersLocked ? 1f : 0f;
#if NXF_ARGUS
                if (g.fins != null && authority == 0)
                {
                    if (g.shaper == null) g.shaper = g.fins.GetComponent<FcsShaper>();
                    if (g.shaper != null && !g.shaper.failed) authority = g.shaper.Handling?.Split ?? 0;
                }
#endif
                g.copy.yaw = g.live.yaw * authority;
            }
            catch (Exception e)
            {
                g.failed = true;                                    // log once, then the stock behaviour for this surface (a prefix that throws every frame would flood the log)
                try { if (g.live != null && ReferenceEquals(inputsField.GetValue(__instance), g.copy)) inputsField.SetValue(__instance, g.live); } catch (Exception) { }
                Plugin.Log.LogError("Split flap gate failed on " + (__instance != null ? __instance.name : "?") + ", stock behaviour for it from now on: " + e);
            }
        }
    }
}
