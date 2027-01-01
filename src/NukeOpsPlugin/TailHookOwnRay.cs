#if NXF_HOOKCOVER
using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using HarmonyLib;
using UnityEngine;

namespace NukeOps.NX
{
    // Huntsmen tail hook: the hook's own ray and its own contacts ignore the aircraft's parts (hotfix hook_sparks, the director: "the sparks are coming from inside the bay itself").
    // What the game does (decompiled TailHook.FixedUpdate): every fixed step while the hook is out it casts Physics.Linecast(hinge, hookEnd) on EVERY layer; any hit within the arm's length
    // pushes the arm back (deployedAmount -= 4/s) and, when the collider's material is not the terrain material, calls Aircraft.ThrowSparks. A stock aircraft has its hinge inside its own
    // fuselage collider (a ray that starts inside a collider does not hit it), so the ray only ever meets a wire or the ground. The Huntsmen's tail collider (a convex hull of the tail
    // skin) stopped 85 mm behind the hinge once the cover opening was cut into the skin (bundle 0.4.42 on; bundle 0.4.41: hinge inside the hull), so from then on the ray entered the
    // tail's own hull from outside at 0.09-0.10 m on every arm angle: sparks on every fixed step, and the arm pushed back as fast as it came out.
    // Two things here, for the aircraft whose hook carries the TAILHOOK_a marker (the same gate as TailHookTrim, so it only ever touches the Huntsmen):
    //   1. the hook's ray is the game's own call with one difference: colliders that belong to this aircraft (a part of it, or anything below it) are skipped, everything else (wires, runway,
    //      terrain, other aircraft) is hit as before, so the hook still catches the arrestor wire and still touches the ground. Done by replacing the one Physics.Linecast call in
    //      TailHook.FixedUpdate (Harmony transpiler: the call's operand only, same signature).
    //   2. the hook mount's own colliders, if it has any, and the aircraft's colliders ignore each other (Physics.IgnoreCollision), once when the hook starts and again after
    //      Aircraft.SetComplexPhysics, the way ColliderGuard does for the parts (the mount is spawned from the loadout after ColliderGuard ran, so it is not in that guard's set).
    // Per fixed step: one dictionary lookup, one RaycastNonAlloc into a static buffer; no allocation.
    static class TailHookOwnRay
    {
        static readonly ConditionalWeakTable<Component, Owner> Owners = new ConditionalWeakTable<Component, Owner>();
        static readonly RaycastHit[] Buffer = new RaycastHit[48];
        static Owner current;                                     // the hook being stepped right now (set by the prefix on TailHook.FixedUpdate; null = a hook that is not ours)
        static bool brokenRay;

        sealed class Owner
        {
            public Component aircraft;
            public Component hook;
            public int hits, hookColliders, pairs;                // hits that counted (not own); the hook mount's colliders and the pairs set
            public bool loggedSkip;
            public List<Collider> hookCols = new List<Collider>(), others = new List<Collider>();
        }

        static readonly List<Owner> All = new List<Owner>();

        internal static void Apply(Harmony harmony)
        {
            var hook = global::NukeOps.NX.GameTypes.Named("TailHook");
            var fixedUpdate = hook != null ? AccessTools.Method(hook, "FixedUpdate") : null;
            if (fixedUpdate == null) { Plugin.Log.LogWarning("Tail hook ray: TailHook.FixedUpdate not found; the hook's ray stays stock"); return; }
            try
            {
                swapped = 0;
                harmony.Patch(fixedUpdate,
                    prefix: new HarmonyMethod(typeof(TailHookOwnRay), nameof(Mark)) { priority = Priority.First },
                    transpiler: new HarmonyMethod(typeof(TailHookOwnRay), nameof(Swap)));
                // the transpiler runs when the patched method is first compiled, which Patch forces (Harmony builds the replacement at once)
                Plugin.Log.LogInfo($"Tail hook ray: {swapped} Physics.Linecast call(s) in TailHook.FixedUpdate now skip the aircraft's own colliders" + (swapped == 0 ? " (NONE found: the hook's ray stays stock)" : ""));
            }
            catch (Exception e) { Plugin.Log.LogError("Tail hook ray: patch failed, the hook's ray stays stock: " + e); }
        }

        static int swapped;

        // our method with exactly the parameter list of the game's Physics.Linecast overload, or null (not a Linecast, or an overload this does not cover)
        static MethodInfo Replacement(CodeInstruction ins)
        {
            var m = ins.operand as MethodInfo;
            if (ins.opcode != OpCodes.Call || m == null || m.DeclaringType != typeof(Physics) || m.Name != "Linecast") return null;
            var types = Array.ConvertAll(m.GetParameters(), p => p.ParameterType);
            return typeof(TailHookOwnRay).GetMethod("Linecast", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public, null, types, null);
        }

        static IEnumerable<CodeInstruction> Swap(IEnumerable<CodeInstruction> code)
        {
            foreach (var ins in code)
            {
                var r = Replacement(ins);
                if (r != null) { ins.operand = r; swapped++; }
                yield return ins;
            }
        }

        static void Mark(Component __instance)
        {
            Owners.TryGetValue(__instance, out current);
        }

        // ---- the three overloads the game could be calling (same parameters as Physics.Linecast, so the call site is untouched)
        internal static bool Linecast(Vector3 start, Vector3 end, out RaycastHit hit)
        { return Cast(start, end, out hit, Physics.DefaultRaycastLayers, QueryTriggerInteraction.UseGlobal); }

        internal static bool Linecast(Vector3 start, Vector3 end, out RaycastHit hit, int layerMask)
        { return Cast(start, end, out hit, layerMask, QueryTriggerInteraction.UseGlobal); }

        internal static bool Linecast(Vector3 start, Vector3 end, out RaycastHit hit, int layerMask, QueryTriggerInteraction triggers)
        { return Cast(start, end, out hit, layerMask, triggers); }

        static bool Cast(Vector3 start, Vector3 end, out RaycastHit hit, int mask, QueryTriggerInteraction qti)
        {
            var own = current;
            if (own == null || brokenRay) return Physics.Linecast(start, end, out hit, mask, qti);
            try
            {
                var d = end - start;
                float len = d.magnitude;
                hit = default(RaycastHit);
                if (len < 1e-5f) return false;
                int n = Physics.RaycastNonAlloc(new Ray(start, d / len), Buffer, len, mask, qti);
                int best = -1, skipped = 0;
                for (int i = 0; i < n; i++)
                {
                    var c = Buffer[i].collider;
                    if (c == null) continue;
                    if (IsOwn(c, own.aircraft)) { skipped++; continue; }
                    if (best < 0 || Buffer[i].distance < Buffer[best].distance) best = i;
                }
                if (skipped > 0 && !own.loggedSkip)
                {
                    own.loggedSkip = true;
                    Plugin.Log.LogInfo($"Tail hook ray on {own.aircraft.name}: skipped {skipped} collider(s) of the aircraft itself on the first step it met them (the hook still hits wires, ground and other aircraft)");
                }
                if (best < 0) return false;
                hit = Buffer[best];
                if (own.hits++ < 5) Plugin.Log.LogInfo($"Tail hook ray on {own.aircraft.name}: hit {hit.collider.name} (layer {hit.collider.gameObject.layer}) at {hit.distance:F2} m of {len:F2} m");
                return true;
            }
            catch (Exception e)
            {
                brokenRay = true;
                Plugin.Log.LogError("Tail hook ray failed, the hook's ray is stock from now on: " + e);
                return Physics.Linecast(start, end, out hit, mask, qti);
            }
        }

        // a collider of this aircraft: below its transform, or on a part whose parent unit it is (parts are moved out of the hierarchy by SetComplexPhysics)
        static bool IsOwn(Collider c, Component aircraft)
        {
            if (c.transform.IsChildOf(aircraft.transform)) return true;
            var part = c.GetComponentInParent<UnitPart>();
            return part != null && (object)part.parentUnit == (object)aircraft;
        }

        // ---- registration, from TailHookTrim.AfterStart (the hook of an aircraft that carries the TAILHOOK_a marker)
        internal static void Register(Component hook, Component aircraft)
        {
            try
            {
                Owners.Remove(hook);
                var o = new Owner { aircraft = aircraft, hook = hook };
                Owners.Add(hook, o);
                All.RemoveAll(x => x.hook == null || x.aircraft == null);                    // a mission ended: those hooks and aircraft are destroyed
                All.Add(o);
                Pair(o, true);
                Plugin.Log.LogInfo($"Tail hook own parts on {aircraft.name}: {o.hookColliders} collider(s) on the hook mount, {o.pairs} pair(s) with the aircraft's colliders ignore each other; the hook's ray skips the aircraft's own colliders");
            }
            catch (Exception e) { Plugin.Log.LogError("Tail hook own parts failed: " + e); }
        }

        // the colliders are collected once, while the parts are still in the hierarchy; the pairs are set again after SetComplexPhysics from the same lists
        static void Pair(Owner o, bool collect)
        {
            if (collect)
            {
                o.hookCols = new List<Collider>(o.hook.GetComponentsInChildren<Collider>(true));
                o.others = new List<Collider>();
                foreach (var c in o.aircraft.GetComponentsInChildren<Collider>(true))
                    if (c != null && !c.transform.IsChildOf(o.hook.transform)) o.others.Add(c);
            }
            int pairs = 0;
            foreach (var h in o.hookCols)
            {
                if (h == null) continue;
                foreach (var c in o.others)
                    if (c != null) { Physics.IgnoreCollision(h, c, true); pairs++; }
            }
            o.hookColliders = o.hookCols.Count;
            o.pairs = pairs;
        }

        // after Aircraft.SetComplexPhysics (parts leave the hierarchy): ignore again, for every registered hook of this aircraft that has colliders
        internal static void Reapply(Component aircraft)
        {
            try
            {
                foreach (var o in All)
                    if (o.aircraft == aircraft && o.hook != null && o.hookColliders > 0)
                    {
                        Pair(o, false);
                        Plugin.Log.LogInfo($"Tail hook own parts on {aircraft.name} (after complex physics): {o.hookColliders} hook collider(s), {o.pairs} pair(s)");
                    }
            }
            catch (Exception e) { Plugin.Log.LogError("Tail hook own parts (reapply) failed: " + e); }
        }
    }
}
#endif
