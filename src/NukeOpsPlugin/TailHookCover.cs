using System;
using System.Collections.Generic;
using System.Globalization;
using HarmonyLib;
using UnityEngine;

namespace NukeOps.NX
{
    // Huntsmen tail-hook cover door (DEC-0287, the director: "the hook needs to be sealed" -> "Cover door"). The stock hook (TailHook_Multirole1, placed by reference) deploys itself (TailHook.
    // CheckDeployConditions, once a second: radar altitude 30..120 m, under 100 m/s, descending -> `deployed`) and FixedUpdate then moves `deployedAmount` toward 1 at 0.5 per second, turning the
    // arm to Lerp(stowedAngle, deployedAngle, deployedAmount). The game has no door for it, so the aircraft carries two of the GAME'S OWN BayDoor components on the cover leaves'
    // pivots BAY_TailHook_Door_L / _R (Editor: ApplyTailHookCover from the aircraft's data file; the leaf shuts flush with the belly, the pivot's rest rotation is the closed pose) and this
    // drives them from the hook's own state, the way the game drives its bay doors (BayDoor.OpenDoor(duration): open while the timer runs, close at closeSpeed when it does not):
    //   - every fixed step the hook is out (deployed, or the arm not yet back at 0) the leaves are asked to stay open for K seconds, so they close K seconds after the arm is stowed;
    //   - the arm is held stowed (TailHook.FixedUpdate skipped) until both leaves are at least O open, because the stowed arm lies 10 mm inside the belly line and leaves the mouth at the
    //     first degree it turns. The hold gives up after M seconds (the hook then behaves as stock: a stuck door must never stop the hook catching a wire).
    // K, M and O are the aircraft's data (Data/nx_tailhook_<airframe>.json `cover`: holdS, maxHoldS, fullOpen), carried by the builder's marker TAILHOOKCOVER_K<s>_M<s>_O<amount> under the
    // aircraft root (NukeOpsTailHook.cs ApplyTailHookCover) and checked by tools/nxs/tailhook_cover_gate.py: nothing is typed here, and an aircraft with the doors but no marker is not driven.
    // Only a hook that has BayDoors named BAY_TailHook_Door* under its aircraft is touched (nx, taipan and every other airframe: nothing is registered, both patches return at once).
    // Per fixed step a hook costs one dictionary lookup and three typed field reads (AccessTools.FieldRefAccess made once: no reflection, no boxing). An entry is removed when its hook is destroyed.
    static class TailHookCover
    {
        const string DoorPrefix = "BAY_TailHook_Door", MarkerPrefix = "TAILHOOKCOVER_";

        sealed class Cover
        {
            public BayDoor[] doors;
            public TailLeaf[] manual;
            public bool Ready(float threshold) {
                foreach(var leaf in manual) if(leaf && leaf.fraction<threshold)return false;
                return AllOpen(doors,threshold);
            }
            public float keep, maxHold, open;       // the marker's K, M, O
            public float heldSince = -1f;           // when the arm began to wait for the leaves (< 0: not waiting)
            public int phase;                       // for the log only: 0 stowed, 1 leaves opening / arm held, 2 arm released
            public string aircraft;
        }

        // Review S3: only a hook that really has a cover is stored (never a null entry, so nothing outlives a hook that was never ours: the AI aircraft, another DLL's aircraft, a vanilla hook). A hook that was
        // looked at and has no cover is remembered in a weak table (nothing is kept alive; no per-step scan).
        static readonly Dictionary<Component, Cover> Covers = new Dictionary<Component, Cover>();
        static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Component, object> Looked = new System.Runtime.CompilerServices.ConditionalWeakTable<Component, object>();
        static readonly object Seen = new object();
        static void MarkLooked(Component hook) { try { Looked.Add(hook, Seen); } catch (ArgumentException) { } }
        static AccessTools.FieldRef<TailHook, bool> deployedRef;
        static AccessTools.FieldRef<TailHook, float> amountRef;
        static AccessTools.FieldRef<BayDoor, float> openAmountRef;
        static bool broken;

        internal static void Apply(Harmony harmony)
        {
            var hook = global::NukeOps.NX.GameTypes.Named("TailHook");
            var start = hook != null ? AccessTools.Method(hook, "Start") : null;
            var fixedUpdate = hook != null ? AccessTools.Method(hook, "FixedUpdate") : null;
            try
            {
                deployedRef = AccessTools.FieldRefAccess<TailHook, bool>("deployed");
                amountRef = AccessTools.FieldRefAccess<TailHook, float>("deployedAmount");
                openAmountRef = AccessTools.FieldRefAccess<BayDoor, float>("openAmount");
            }
            catch (Exception) { deployedRef = null; }
            if (start == null || fixedUpdate == null || deployedRef == null || amountRef == null || openAmountRef == null)
            { Plugin.Log.LogWarning("Tail hook cover: TailHook.Start / FixedUpdate / deployed / deployedAmount or BayDoor.openAmount not found; the cover door is not driven"); return; }
            harmony.Patch(start, postfix: new HarmonyMethod(typeof(TailHookCover), nameof(AfterStart)));
            harmony.Patch(fixedUpdate, prefix: new HarmonyMethod(typeof(TailHookCover), nameof(BeforeFixedUpdate)));
        }

        // the marker's numbers: TAILHOOKCOVER_K0.25_M1.5_O0.999 -> keep 0.25 s, wait at most 1.5 s, 0.999 counts as fully open; false unless all three are there and sane
        internal static bool ParseMarker(string name, out float keep, out float maxHold, out float open)
        {
            keep = maxHold = open = 0f;
            if (name == null || !name.StartsWith(MarkerPrefix, StringComparison.Ordinal)) return false;
            bool k = false, m = false, o = false;
            foreach (var part in name.Substring(MarkerPrefix.Length).Split('_'))
            {
                if (part.Length < 2 || !float.TryParse(part.Substring(1), NumberStyles.Float, CultureInfo.InvariantCulture, out var v)) continue;
                if (part[0] == 'K') { keep = v; k = true; } else if (part[0] == 'M') { maxHold = v; m = true; } else if (part[0] == 'O') { open = v; o = true; }
            }
            return k && m && o && keep > 0f && maxHold > 0f && open > 0f && open <= 1f;
        }

        static void AfterStart(TailHook __instance)
        {
            if (broken) return;
            Attach(__instance, "start");
        }

        // looks for the doors and the marker under the hook's aircraft; says what it found in every case (the 0.4.43 flight log had no line at all from here). Called from Start, and once more from the
        // hook's first fixed step when Start found nothing (the doors or the marker were not there yet).
        static void Attach(TailHook hook, string when)
        {
            try
            {
                if (Covers.ContainsKey(hook)) return;
                var ac = hook.GetComponentInParent<Aircraft>();
                if (ac == null || !NxOwn.Is(ac)) { MarkLooked(hook); return; }                 // not an aircraft of this DLL (vanilla, AI, another DLL's): silent, nothing stored
                bool hasMarker = false;                                                         // the cover's marker is a child of the aircraft root, there from the start
                for (int i = 0; i < ac.transform.childCount && !hasMarker; i++) hasMarker = ac.transform.GetChild(i).name.StartsWith(MarkerPrefix, StringComparison.Ordinal);
                if (!hasMarker) { MarkLooked(hook); return; }                                  // an aircraft of this DLL without the cover: no log line either
                var list = new List<BayDoor>();
                var visual = new List<TailLeaf>();
                var parts = ac.GetComponentsInChildren<Transform>(true);
                foreach(string side in new[]{"L","R"}){
                    Transform pivot=null, skin=null;
                    float x=side=="L" ? -.1116f : .1116f;
                    foreach(var t in parts){
                        if(!t)continue;
                        if(t.name==DoorPrefix+"_"+side) pivot=t;
                        if(t.name=="NX_TailHook_Cover_"+side) skin=t;
                        // Match only this build's two authored tail pivots if the game renamed a door.
                        if(!pivot && t.parent && t.parent.name=="NX_Fuselage_Tail" &&
                            (t.localPosition-new Vector3(x,-.773249f,.109987f)).sqrMagnitude<.000004f) pivot=t;
                    }
                    if(!pivot && skin && skin.parent && skin.parent!=ac.transform &&
                        (skin.parent.localPosition-new Vector3(x,-.773249f,.109987f)).sqrMagnitude<.000004f)
                        pivot=skin.parent;
                    if(!pivot && skin){
                        // Some runtime hierarchies keep the cover mesh but flatten its hinge.
                        // The mesh origin coincides with the authored hinge. Restore the pivot frame.
                        var hinge=new GameObject(DoorPrefix+"_"+side).transform;
                        hinge.SetParent(skin.parent,false);
                        hinge.position=skin.position;
                        hinge.rotation=ac.transform.rotation*Quaternion.Euler(13.07f,0,0);
                        skin.SetParent(hinge,true);
                        pivot=hinge;
                    }
                    if(!pivot)continue;
                    var door=pivot.GetComponent<BayDoor>();
                    if(door)list.Add(door);
                    else {
                        // No active native controller. Preserve the authored closed pose and rates.
                        var leaf=pivot.GetComponent<TailLeaf>() ?? pivot.gameObject.AddComponent<TailLeaf>();
                        leaf.Bind(x<0 ? -100f : 100f);
                        visual.Add(leaf);
                    }
                }
                if(list.Count+visual.Count!=2){
                    if (when!="start") {
                        var attempt=hook.GetComponent<TailAttachRetry>() ?? hook.gameObject.AddComponent<TailAttachRetry>();
                        if(++attempt.frames<30)return;
                        MarkLooked(hook);
                        Plugin.Log.LogWarning($"Tail hook cover on {ac.name}: incomplete after retries, native={list.Count}, visual={visual.Count}");
                    }
                    return;
                }
                var cover = new Cover { doors = list.ToArray(), manual=visual.ToArray(), aircraft = ac.name };
                bool found = false;
                for (int i = 0; i < ac.transform.childCount && !found; i++)
                    found = ParseMarker(ac.transform.GetChild(i).name, out cover.keep, out cover.maxHold, out cover.open);
                if (!found)
                {
                    Plugin.Log.LogWarning($"Tail hook cover ({when}) on {ac.name}: the doors are there but the {MarkerPrefix}K_M_O marker is missing or not understood; the doors are not driven (the hook behaves as stock)");
                    if (when != "start") MarkLooked(hook);
                    return;
                }
                Covers[hook] = cover;
                hook.gameObject.AddComponent<TailHookCoverEntry>().hook = hook;          // removes the entry when the hook is destroyed
                Plugin.Log.LogInfo($"Tail hook cover ({when}) on {ac.name}: attached, {list.Count} native and {visual.Count} visual door(s) follow the hook ({string.Join(", ", list.ConvertAll(d => d.name))}); open for {cover.keep} s per request, the arm waits at most {cover.maxHold} s for {cover.open} open");
            }
            catch (Exception e) { Fail("attach " + when, e); }
        }

        static void Log0(string s) { Plugin.Log.LogInfo(s); }

        internal static void Forget(Component hook) { Covers.Remove(hook); }

        static bool BeforeFixedUpdate(TailHook __instance)
        {
            if (broken) return true;
            if (!Covers.TryGetValue(__instance, out var c))
            {
                if (!Looked.TryGetValue(__instance, out _)) Attach(__instance, "first fixed step");    // Start found nothing (or has not run through here): look once more, then the stock step
                return true;                                                                            // looked, nothing to drive on this hook
            }
            try
            {
                bool deployed = deployedRef(__instance);
                float amount = amountRef(__instance);
                if (!deployed && amount <= 0f)                                                           // stowed and not asked to deploy: the stock step (it switches itself off)
                {
                    c.heldSince = -1f;
                    if (c.phase != 0) Phase(c, 0, "arm stowed, leaves close in " + c.keep + " s");
                    return true;
                }
                foreach(var leaf in c.manual)if(leaf)leaf.Hold(c.keep);
                var doors = c.doors;
                for (int i = 0; i < doors.Length; i++) if (doors[i] != null) doors[i].OpenDoor(c.keep);  // out, or on its way back: leaves open
                if (c.phase == 0) Phase(c, 1, "hook asked out, leaves opening, arm held");
                if (amount > 0f) { c.heldSince = -1f; if (c.phase < 2) Phase(c, 2, "arm released (already moving)"); return true; }   // the arm is already moving: never stop it halfway
                if (c.Ready(c.open)) { c.heldSince = -1f; if (c.phase < 2) Phase(c, 2, "both leaves open, arm released"); return true; }
                if (c.heldSince < 0f) c.heldSince = Time.time;
                if (Time.time - c.heldSince > c.maxHold) { if (c.phase < 2) Phase(c, 2, "gave up waiting, arm released as stock"); return true; }
                return false;                                                                            // skip the stock step while the leaves open
            }
            catch (Exception e) { Fail("fixed update", e); return true; }
        }

        internal static string Display(TailHook hook)
        {
            if (broken || hook == null || openAmountRef == null || !Covers.TryGetValue(hook, out var cover)) return "--";
            bool closed = true, open = true;
            foreach (var leaf in cover.manual){
                if(!leaf)return "--";
                closed &= leaf.fraction < .02f;
                open &= leaf.fraction >= cover.open;
            }
            foreach (var door in cover.doors)
            {
                if (door == null) return "--";
                float fraction = openAmountRef(door);
                closed &= fraction < .02f;
                open &= fraction >= cover.open;
            }
            return closed ? "SHUT" : open ? "OPEN" : "MOVE";
        }

        static bool AllOpen(BayDoor[] doors, float open)
        {
            for (int i = 0; i < doors.Length; i++) if (doors[i] != null && openAmountRef(doors[i]) < open) return false;
            return true;
        }

        static void Fail(string where, Exception e)
        {
            broken = true;
            Plugin.Log.LogError($"Tail hook cover ({where}) failed, the cover door is no longer driven and the hook behaves as stock: {e}");
        }

        // one log line per change of state (the hook's phase: 0 stowed, 1 leaves opening with the arm held, 2 arm released), so a flight log shows the order and the times
        static void Phase(Cover c, int phase, string what)
        {
            c.phase = phase;
            var sb = new System.Text.StringBuilder();
            for (int i = 0; i < c.doors.Length; i++)
                if (c.doors[i] != null) sb.Append(i > 0 ? ", " : "").Append(c.doors[i].name).Append(' ').Append(openAmountRef(c.doors[i]).ToString("F2", CultureInfo.InvariantCulture));
            Plugin.Log.LogInfo($"Tail hook cover on {c.aircraft} t={Time.time:F2}: {what}; leaves open: {sb}");
        }
    }

    internal sealed class TailAttachRetry : MonoBehaviour { internal int frames; }

    internal sealed class TailLeaf : MonoBehaviour
    {
        internal float fraction;
        float angle, until=-1f;
        Quaternion rest;
        internal void Bind(float degrees){
            if(angle!=0)return;
            angle=degrees;
            rest=transform.localRotation;
        }
        internal void Hold(float seconds){until=Time.time+seconds;}
        void LateUpdate(){
            bool opening=Time.time<until;
            float goal=opening?1:0;
            if(fraction==goal)return;
            fraction=Mathf.MoveTowards(fraction,goal,Time.deltaTime/(opening?.35f:.8f));
            transform.localRotation=rest*Quaternion.AngleAxis(angle*fraction,Vector3.forward);
        }
    }

    // sits on a hook that TailHookCover drives and removes its entry when the hook is destroyed (a mission ends, the aircraft despawns), so the table never outlives the aircraft
    public sealed class TailHookCoverEntry : MonoBehaviour
    {
        internal Component hook;
        void OnDestroy() { if ((object)hook != null) TailHookCover.Forget(hook); }
    }
}
