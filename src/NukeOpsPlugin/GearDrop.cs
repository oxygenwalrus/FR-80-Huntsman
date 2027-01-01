using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using UnityEngine;

namespace NukeOps.NX
{
    // A main-gear leg that falls off with the engine part that carries it (Huntsmen break-up round 6, DEC-0350). In the Huntsmen the main gear well and leg are owned by NX_Engine_L / _R, so a bay is
    // never left hanging on nothing when a body side goes; LandingGear.attachedPart stays the root (landing loads unchanged). The game breaks a leg only through attachedPart.OnDetach (the root
    // never detaches) or an overload on the ground, so without this the leg would ride away with the detached engine while its suspension kept pushing on the root from far away.
    // One marker child of the root per leg, written by the Unity builder from Data/nx_geardrop_<airframe>.json (NukeOpsGearDrop.cs): GEARDROP.<gear object>.<part object>, for example
    // GEARDROP.GEAR_Main_L_Sprung.NX_Engine_L. When that part's OnDetach fires (the part detached, or a part above it did) LandingGear.BreakWheel (private, by reflection) is called once.
    // No marker (nx, taipan, any other aircraft) = nothing attached.
    // Cases: (1) simple physics (Aircraft.simplePhysics, a distant or inactive aircraft): UnitPart.Detach raises the event before AeroPart.Detach gives the part its own rigidbody; BreakWheel only needs
    // attachedPart.rb, which in simple physics is the unit's rigidbody, so it behaves as in full physics. (2) Leg already broken (overload on the ground, vanilla path, or an earlier call): BreakWheel
    // ends with Destroy(this), the LandingGear then compares equal to null and nothing is called again; our handler also removes itself on the first event. (3) Network client: the detach is a Mirage
    // ClientRpc (Unit.RpcBreakPart) that runs UnitPart.Detach on the host and on every client, so the event, and BreakWheel with it, run on every peer exactly like the game's own break of a leg
    // through its parent's detach (LandingGear.FixedUpdate is off on a remote sim, but BreakWheel does not depend on it). Nothing is sent or authoritative here.
    public sealed class GearDrop : MonoBehaviour
    {
        static MethodInfo breakWheel;
        static bool warned;
        readonly List<Pair> pairs = new List<Pair>();

        sealed class Pair { public UnitPart part; public LandingGear gear; public Action<UnitPart> handler; public string label; }

        internal static void Attach(Component owner)
        {
            var ac = owner as Aircraft;
            if (ac == null || !NxOwn.Is(ac) || ac.GetComponent<GearDrop>() != null) return;
            List<string[]> marks = null;
            for (int i = 0; i < ac.transform.childCount; i++)
            {
                var n = ac.transform.GetChild(i).name;
                if (!n.StartsWith("GEARDROP.", StringComparison.Ordinal)) continue;
                var p = n.Split('.');
                if (p.Length != 3) { Plugin.Log.LogWarning($"Gear drop: marker '{n}' is not GEARDROP.<gear>.<part>"); continue; }
                (marks ?? (marks = new List<string[]>())).Add(p);
            }
            if (marks == null) return;                                      // nx, taipan, any aircraft without the markers: unchanged
            var scan = NxOwn.Scan(ac);
            var g = ac.gameObject.AddComponent<GearDrop>();
            foreach (var m in marks)
            {
                Transform gt = null, pt = null;
                foreach (var t in scan) { if (gt == null && t.name == m[1]) gt = t; if (pt == null && t.name == m[2]) pt = t; }
                var gear = gt != null ? gt.GetComponent<LandingGear>() : null;
                var part = pt != null ? pt.GetComponent<UnitPart>() : null;
                if (gear == null || part == null) { Plugin.Log.LogWarning($"Gear drop: {m[1]} (LandingGear) or {m[2]} (UnitPart) not found on {ac.name}"); continue; }
                var pair = new Pair { part = part, gear = gear, label = m[1] + " <- " + m[2] };
                pair.handler = _ => g.OnPartDetached(pair);
                part.OnDetach += pair.handler;
                g.pairs.Add(pair);
            }
            Plugin.Log.LogInfo($"Gear drop on {ac.name}: {g.pairs.Count} leg(s) break away with their part ({string.Join(", ", g.pairs.ConvertAll(x => x.label))})");
        }

        void OnPartDetached(Pair p)
        {
            try
            {
                if (p.part != null) p.part.OnDetach -= p.handler;       // once
                if (p.gear == null) return;                                     // already broken (Unity null: destroyed by BreakWheel)
                if (breakWheel == null) breakWheel = AccessTools.Method(typeof(LandingGear), "BreakWheel");
                if (breakWheel == null) { if (!warned) { warned = true; Plugin.Log.LogError("Gear drop: LandingGear.BreakWheel not found; the leg stays on the detached part"); } return; }
                breakWheel.Invoke(p.gear, null);
                Plugin.Log.LogInfo($"Gear drop: {p.label} detached, {p.gear.name} broken off");
            }
            catch (Exception e) { Plugin.Log.LogError("Gear drop failed: " + e); }
        }
    }

    static class GearDropPatch
    {
        internal static void Apply(Harmony harmony)
        {
            var aircraft = global::NukeOps.NX.GameTypes.Named("Aircraft");
            var awake = aircraft != null ? AccessTools.Method(aircraft, "Awake") : null;
            if (awake == null) { Plugin.Log.LogError("Gear drop: Aircraft.Awake not found; the legs stay on their parts"); return; }
            harmony.Patch(awake, postfix: new HarmonyMethod(typeof(GearDropPatch), nameof(AfterAwake)));
        }

        static void AfterAwake(object __instance)
        {
            try { GearDrop.Attach(__instance as Component); }
            catch (Exception e) { Plugin.Log.LogError("Gear drop attach failed: " + e); }
        }
    }
}
