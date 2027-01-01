using System;
using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;

namespace NukeOps.NX
{
    // Huntsmen: no spark effect from the aircraft's own colliders.
    // What the game does (decompiled Aircraft.SetComplexPhysics, AeroPart.CreateRB/CreateJoints/OnCollisionStay): while the aircraft is within 10 km of the camera
    // and below 2 g every AeroPart gets its own Rigidbody and a FixedJoint to its connected parts with enableCollision = false for THOSE pairs only. Every other pair
    // of the aircraft's own colliders collides, and OnCollisionStay (relative speed above 5 m/s, other collider without a physic material) calls Aircraft.ThrowSparks
    // (scrape sound, contact smoke). The Huntsmen's neighbouring hulls that are not jointed (elevon against the next wing part, slat against the LERX, aft elevon
    // against the wing root) sit 10 mm apart: inside the contact distance of two colliders (2 x Physics.defaultContactOffset 0.01 m), so PhysX builds contacts for them.
    // This component ignores collisions between every pair of the aircraft's own AeroPart colliders that are closer than ignoreWithin (default 0.05 m, found once at Awake
    // while the parts are still in place) and re-applies the ignores after SetComplexPhysics (which moves the parts out of the hierarchy). Pairs that are far apart,
    // and everything outside the aircraft (ground, other aircraft, weapons), collide as before. Attaches only to an aircraft with the folding fins (the Huntsmen).
    //
    // Control surfaces (r12e, the director: the elevon corner may clip visually "and not cause collosions"): a surface's hull belongs to its AeroPart and does not turn with the throw (the game
    // turns ControlSurface.visibleMesh, a child), but the part is a rigidbody of its own on a joint that gives under load, so it can still reach parts that are further away than ignoreWithin.
    // Every collider of a moving control surface (an AeroPart whose own ControlSurface turns something drawn, and any collider below the turned transforms) ignores every part collider of the same
    // aircraft, whatever the distance, as long as both are attached to the same piece (CollideRules). A part that breaks off (UnitPart.OnDetach: the game raises it on every peer, from the
    // break RPC) collides again with the rest of the aircraft; surfaces that went with it keep ignoring the parts that went with them. Only colliders of AeroParts that are on the aircraft at Awake
    // are in the set: weapons, mounts, the pilot, the gear, the ground and other units are never in it. Nothing runs per frame: once at Awake, after SetComplexPhysics and when a part detaches.
    public sealed class ColliderGuard : MonoBehaviour
    {
        const float IgnoreWithin = 0.05f;
        const int MaxDetachLines = 3;
        readonly List<Collider[]> pairs = new List<Collider[]>();          // neighbours at rest: always ignored

        // moving surfaces: colliders, the part each belongs to, and the pairs (index into both); parents and broken are per part
        sealed class Pair { public int A, B; public bool Ignored; }
        Collider[] cols = new Collider[0];
        UnitPart[] parts = new UnitPart[0];
        int[] parent = new int[0], owner = new int[0], island = new int[0];
        bool[] broken = new bool[0];
        readonly List<Pair> surfacePairs = new List<Pair>();
        int detachLines;

        internal static void Attach(Component component)
        {
            var ac = component as Aircraft;
            if (ac == null || !NxOwn.Is(ac) || ac.GetComponent<ColliderGuard>() != null) return;
            bool huntsmen = false;
            foreach (var t in NxOwn.Scan(ac)) if (t.name == "FIN_Fold_L") { huntsmen = true; break; }
            if (!huntsmen) return;                                            // nx and the others: untouched
            var aero = global::NukeOps.NX.GameTypes.Named("AeroPart");
            if (aero == null) return;
            var cols = new List<Collider>();
            var found = ac.GetComponentsInChildren(aero, true);
            foreach (var p in found)
            {
                var c = p.GetComponent<Collider>();
                if (c != null && c.enabled) cols.Add(c);
            }
            var g = ac.gameObject.AddComponent<ColliderGuard>();
            for (int i = 0; i < cols.Count; i++)
                for (int j = i + 1; j < cols.Count; j++)
                    if (Near(cols[i], cols[j])) g.pairs.Add(new[] { cols[i], cols[j] });
            string surfaces;
            try { surfaces = g.CollectSurfaces(ac, found); }
            catch (Exception e)
            {
                g.surfacePairs.Clear();                                       // the neighbour pairs above stay
                surfaces = "control surfaces NOT guarded";
                Plugin.Log.LogError("Collider guard: control surfaces not collected: " + e);
            }
            g.Apply();
            Plugin.Log.LogInfo($"Collider guard on {ac.name}: {cols.Count} part colliders, {g.pairs.Count} neighbouring pairs ignore each other; {surfaces}");
        }

        // the moving surfaces' colliders against every part collider of this aircraft (a pair that is already a neighbour pair, or on one part, is left out)
        string CollectSurfaces(Aircraft ac, Component[] found)
        {
            var att = AccessTools.Field(typeof(ControlSurface), "attachedSurface");
            var vis = AccessTools.Field(typeof(ControlSurface), "visibleMesh");
            var upper = AccessTools.Field(typeof(ControlSurface), "splitUpper");
            var lower = AccessTools.Field(typeof(ControlSurface), "splitLower");
            if (att == null || vis == null || upper == null || lower == null) throw new MissingFieldException("ControlSurface attachedSurface / visibleMesh / splitUpper / splitLower");

            var moving = new HashSet<UnitPart>();                             // parts that are a surface
            var turned = new List<Transform>();                               // transforms the game turns
            foreach (var cs in ac.GetComponentsInChildren<ControlSurface>(true))
            {
                var roots = new[] { TransformOf(vis.GetValue(cs)), TransformOf(upper.GetValue(cs)), TransformOf(lower.GetValue(cs)) };
                bool drawn = false;                                           // the aft rudder frame on the engine part turns nothing drawn: that part is not a surface
                foreach (var r in roots)
                    if (r != null && r.GetComponentInChildren<Renderer>(true) != null) { drawn = true; turned.Add(r); }
                var part = att.GetValue(cs) as UnitPart;
                if (drawn && part != null && part.gameObject == cs.gameObject) moving.Add(part);      // a fin's ControlSurface sits on the fin, its part is the engine hull: only colliders below the fin count
            }

            var index = new Dictionary<UnitPart, int>();
            var partList = new List<UnitPart>();
            foreach (var f in found)
            {
                var up = f as UnitPart;
                if (up != null && !index.ContainsKey(up)) { index.Add(up, partList.Count); partList.Add(up); }
            }
            parts = partList.ToArray();
            parent = new int[parts.Length]; broken = new bool[parts.Length]; island = new int[parts.Length];
            for (int i = 0; i < parts.Length; i++)
            {
                var above = parts[i].transform.parent != null ? parts[i].transform.parent.GetComponentInParent<UnitPart>(true) : null;
                parent[i] = above != null && index.TryGetValue(above, out int k) ? k : -1;
                parts[i].OnDetach += OnPartDetached;
            }

            var colList = new List<Collider>(); var ownerList = new List<int>(); var isMoving = new List<bool>();
            var seen = new HashSet<Collider>();
            for (int i = 0; i < parts.Length; i++)
                foreach (var c in parts[i].GetComponents<Collider>())
                    if (c.enabled && !c.isTrigger && seen.Add(c)) { colList.Add(c); ownerList.Add(i); isMoving.Add(moving.Contains(parts[i]) || Below(c.transform, turned)); }
            foreach (var r in turned)
                foreach (var c in r.GetComponentsInChildren<Collider>(true))
                {
                    if (!c.enabled || c.isTrigger || !seen.Add(c)) continue;
                    var p = c.GetComponentInParent<UnitPart>(true);
                    if (p != null && index.TryGetValue(p, out int k)) { colList.Add(c); ownerList.Add(k); isMoving.Add(true); }
                }
            cols = colList.ToArray(); owner = ownerList.ToArray();

            var near = new HashSet<long>();
            var at = new Dictionary<Collider, int>();
            for (int i = 0; i < cols.Length; i++) at[cols[i]] = i;
            foreach (var p in pairs)
                if (at.TryGetValue(p[0], out int a) && at.TryGetValue(p[1], out int b)) near.Add(CollideRules.Key(a, b));
            for (int i = 0; i < cols.Length; i++)
                for (int j = i + 1; j < cols.Length; j++)
                    if (CollideRules.Candidate(isMoving[i], isMoving[j], owner[i], owner[j]) && !near.Contains(CollideRules.Key(i, j)))
                        surfacePairs.Add(new Pair { A = i, B = j });
            if (moving.Count == 0) Plugin.Log.LogWarning("Collider guard on " + ac.name + ": no moving control surface found");
            var names = new List<string>();
            foreach (var m in moving) names.Add(m.name);
            names.Sort(StringComparer.Ordinal);
            return $"{moving.Count} control surfaces ({string.Join(", ", names)}) ignore {surfacePairs.Count} more pairs while attached";
        }

        static Transform TransformOf(object o)
        {
            if (o is GameObject g) return g != null ? g.transform : null;
            var t = o as Transform;
            return t != null ? t : null;
        }

        static bool Below(Transform t, List<Transform> roots)
        {
            foreach (var r in roots) if (t.IsChildOf(r)) return true;
            return false;
        }

        // raised by the game inside UnitPart.Detach: nothing here may throw into it
        void OnPartDetached(UnitPart part)
        {
            try
            {
                if (this == null) return;                                     // the aircraft is gone
                int i = Array.IndexOf(parts, part);
                if (i < 0) return;
                broken[i] = true;
                int changed = ApplySurfaces(false);
                if (detachLines++ < MaxDetachLines) Plugin.Log.LogInfo($"Collider guard on {name}: {part.name} broke off, {changed} pair(s) collide again");
            }
            catch (Exception e) { Plugin.Log.LogError("Collider guard (part detached) failed: " + e); }
        }

        // sets every surface pair to what CollideRules says; all = also the pairs whose state did not change (after SetComplexPhysics: new rigidbodies). Returns the pairs that collide again.
        int ApplySurfaces(bool all)
        {
            if (surfacePairs.Count == 0) return 0;
            for (int i = 0; i < parts.Length; i++)
                if (broken[i] && parts[i] != null && !parts[i].IsDetached()) broken[i] = false;      // repaired (AeroPart.Repair puts the part back)
            CollideRules.Islands(parent, broken, island);
            int released = 0;
            foreach (var p in surfacePairs)
            {
                bool ignore = CollideRules.Ignore(island[owner[p.A]], island[owner[p.B]]);
                if (ignore == p.Ignored && !(all && ignore)) continue;
                var a = cols[p.A]; var b = cols[p.B];
                if (p.Ignored && !ignore) released++;
                p.Ignored = ignore;
                if (a != null && b != null) Physics.IgnoreCollision(a, b, ignore);
            }
            return released;
        }

        // closer than IgnoreWithin: padded bounds overlap, then the nearest hull vertex of either collider to the other collider
        static bool Near(Collider a, Collider b)
        {
            var ba = a.bounds; ba.Expand(IgnoreWithin * 2f);
            if (!ba.Intersects(b.bounds)) return false;
            return Closest(a, b) < IgnoreWithin || Closest(b, a) < IgnoreWithin;
        }

        static float Closest(Collider from, Collider to)
        {
            var mc = from as MeshCollider;
            if (mc == null || mc.sharedMesh == null) return Vector3.Distance(from.bounds.center, to.ClosestPoint(from.bounds.center));
            float best = float.MaxValue; var tr = from.transform;
            foreach (var v in mc.sharedMesh.vertices)
            {
                var w = tr.TransformPoint(v);
                var d = Vector3.Distance(w, to.ClosestPoint(w));
                if (d < best) best = d;
            }
            return best;
        }

        internal void Apply()
        {
            foreach (var p in pairs)
                if (p[0] != null && p[1] != null) Physics.IgnoreCollision(p[0], p[1], true);
            ApplySurfaces(true);
        }
    }

    static class ColliderGuardPatch
    {
        internal static void Apply(Harmony harmony)
        {
            var aircraft = global::NukeOps.NX.GameTypes.Named("Aircraft");
            if (aircraft == null) return;
            var awake = AccessTools.Method(aircraft, "Awake");
            if (awake != null) harmony.Patch(awake, postfix: new HarmonyMethod(typeof(ColliderGuardPatch), nameof(AfterAwake)));
            var complex = AccessTools.Method(aircraft, "SetComplexPhysics");
            if (complex != null) harmony.Patch(complex, postfix: new HarmonyMethod(typeof(ColliderGuardPatch), nameof(AfterComplex)));
        }

        static void AfterAwake(object __instance)
        {
            try { ColliderGuard.Attach(__instance as Component); }
            catch (Exception e) { Plugin.Log.LogError("Collider guard attach failed: " + e); }
        }

        static void AfterComplex(object __instance)
        {
            try
            {
                var c = __instance as Component; var g = c != null ? c.GetComponent<ColliderGuard>() : null; if (g != null) g.Apply();
#if NXF_HOOKCOVER
                if (c != null) TailHookOwnRay.Reapply(c);
#endif
            }
            catch (Exception e) { Plugin.Log.LogError("Collider guard apply failed: " + e); }
        }
    }
}
