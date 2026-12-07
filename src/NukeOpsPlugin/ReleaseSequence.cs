using System;
using System.Collections.Generic;
using System.Globalization;
using System.Reflection;
using HarmonyLib;
using UnityEngine;

namespace NukeOps.NX
{
    // Weapon release sequence for bay-carried stores (Huntsmen; director 2026-11-12: "some weapons ... clip through doors as they eject out and some fire just straight through
    // the body without ejection force"). What the game does (decompiled MountedMissile / BayDoor / Hardpoint, tools/output/unity_huntsmen_ready/release/WRAPUP.md):
    //   Fire() at t = 0 opens the hardpoint's bay doors (BayDoor.OpenDoor(doorOpenDuration); the Huntsmen main doors take 0.5 s to open, heater doors 0.2 s) and starts RailLaunch
    //   without waiting for them: after railDelay (0 to 0.1 s on every stock internal mount) the visual store slides along its rail (down at 1 to 4 m/s) and, when the rail is
    //   done, the real missile / bomb is spawned with the rail speed as its only ejection velocity and its motor lit at once. So (a) the store leaves before the door is open and
    //   slides through the door plate, and (b) AGM1_quad_internal has railLength 0 / railSpeed 0 / railDelay 0.5: the missile is spawned inside the bay at rest and its motor
    //   flies it forward through the other stores, the bay front wall and the nose.
    // This component corrects the stores' own numbers on the Huntsmen only (per mount, from the offline release simulation: tools/release/ + Data/nx_release_<airframe>.json):
    //   railDelay   the store does not start to move until the door it falls through is open (the simulated minimum plus margin);
    //   rail*       a mount with no ejection gets the stock bay-missile ejector (down, 1.0 m at 4 m/s), so the motor lights below the belly like every other bay missile;
    //   priority    a mount whose stores sit one above the other fires the lower ones first (WeaponStation.SortWeapons: farthest first, minus priority), so the upper store
    //               does not have to fall through the lower one.
    // The doors are kept open long enough by the hardpoint's own doorOpenDuration (data, written by tools/make_unity_hardpoints.py from the same file).
    // A store fired while its doors are already fully open (the next round of a salvo) keeps the stock railDelay (MountedMissile.Fire prefix).
    // How it is applied: MountedMissile.AttachToHardpoint (postfix) sets the private serialized fields railDelay / railSpeed / railLength / railDirection and Weapon.priority of
    // THAT instance; the mount prefab asset and every other aircraft are untouched. It runs on every client (mounts are spawned from the loadout everywhere), so the host that
    // spawns the missile and the clients that animate the store use the same numbers. The AI fires through the same Fire() and only sees a longer railDelay; the release always happens.
    // Data: the builder writes one empty child  RELEASE.<mount jsonKey>.d<delay ms>.v<speed cm/s>.l<length cm>.r<RailDirection 0..5>.s<1 = lower stores first>  of the aircraft root
    // per mount (NukeOpsLoadoutWiring.ApplyReleaseSequence, from Data/nx_release_<airframe>.json); a token that is absent leaves the stock value. No marker = no component:
    // NX and every vanilla aircraft pay one dictionary lookup and are untouched.
    // Fail open: a missing game member switches it off at load with one log line; an exception inside the patch logs once and switches it off (the stores then behave as the game has them).
    public sealed class ReleaseSequence : MonoBehaviour
    {
        internal static readonly Dictionary<Aircraft, ReleaseSequence> ByAircraft = new Dictionary<Aircraft, ReleaseSequence>();
        internal static bool Broken;

        static readonly FieldInfo RailDelay = AccessTools.Field(typeof(MountedMissile), "railDelay");
        static readonly FieldInfo RailSpeed = AccessTools.Field(typeof(MountedMissile), "railSpeed");
        static readonly FieldInfo RailLength = AccessTools.Field(typeof(MountedMissile), "railLength");
        static readonly FieldInfo RailDirection = AccessTools.Field(typeof(MountedMissile), "railDirection");
        static readonly FieldInfo HardpointField = AccessTools.Field(typeof(Weapon), "hardpoint");
        static readonly FieldInfo OpenAmountField = AccessTools.Field(typeof(BayDoor), "openAmount");

        sealed class Cfg { public float delay = -1f, speed = -1f, length = -1f; public int dir = -1; public bool lowerFirst; }
        readonly Dictionary<string, Cfg> cfg = new Dictionary<string, Cfg>();
        readonly Dictionary<MountedMissile, KeyValuePair<float, float>> waits = new Dictionary<MountedMissile, KeyValuePair<float, float>>();   // store -> (configured railDelay, stock railDelay)
        Aircraft aircraft;

        internal static void Attach(Component owner)
        {
            var ac = owner as Aircraft;
            if (ac == null || !NxOwn.Is(ac) || ac.GetComponent<ReleaseSequence>() != null) return;
            var rs = new Dictionary<string, Cfg>();
            foreach (var t in NxOwn.Scan(ac))
            {
                if (!t.name.StartsWith("RELEASE.", StringComparison.Ordinal)) continue;
                var parts = t.name.Split('.');
                if (parts.Length < 2) continue;
                var c = new Cfg();
                for (int i = 2; i < parts.Length; i++)
                {
                    if (parts[i].Length < 2 || !int.TryParse(parts[i].Substring(1), NumberStyles.Integer, CultureInfo.InvariantCulture, out int v)) continue;
                    switch (parts[i][0])
                    {
                        case 'd': c.delay = v / 1000f; break;
                        case 'v': c.speed = v / 100f; break;
                        case 'l': c.length = v / 100f; break;
                        case 'r': c.dir = v; break;
                        case 's': c.lowerFirst = v != 0; break;
                    }
                }
                rs[parts[1]] = c;
            }
            if (rs.Count == 0) return;                                     // nx, vanilla aircraft, any airframe without the list: unchanged
            var comp = ac.gameObject.AddComponent<ReleaseSequence>();
            comp.aircraft = ac;
            foreach (var kv in rs) comp.cfg[kv.Key] = kv.Value;
            ByAircraft[ac] = comp;
            Plugin.Log.LogInfo($"Release sequence on {ac.name}: {rs.Count} mounts get their own door wait / ejection ({string.Join(", ", rs.Keys)})");
        }

        void OnDestroy() { if (aircraft != null) ByAircraft.Remove(aircraft); }

        internal void Apply(MountedMissile mm, WeaponMount mount)
        {
            if (mount == null || !cfg.TryGetValue(mount.jsonKey ?? "", out var c)) return;
            if (c.delay >= 0f)
            {
                float stock = (float)RailDelay.GetValue(mm);
                waits[mm] = new KeyValuePair<float, float>(Mathf.Max(c.delay, stock), stock);
                RailDelay.SetValue(mm, Mathf.Max(c.delay, stock));
            }
            if (c.speed >= 0f) RailSpeed.SetValue(mm, c.speed);
            if (c.length >= 0f) RailLength.SetValue(mm, c.length);
            if (c.dir >= 0) RailDirection.SetValue(mm, Enum.ToObject(RailDirection.FieldType, c.dir));
            if (c.lowerFirst && mm.transform.parent != null)
            {
                float minY = float.MaxValue;
                foreach (var sib in mm.transform.parent.GetComponentsInChildren<MountedMissile>(true)) minY = Mathf.Min(minY, sib.transform.localPosition.y);
                mm.priority = mm.transform.localPosition.y > minY + 0.05f ? 1 : 0;      // sort key = distance^2 * 0.001 - priority, farthest first: priority 1 fires later
            }
        }

        // a store fired while its doors are already fully open (the next round of a salvo, doors held open by the previous Fire) does not wait for them again
        internal void BeforeFire(MountedMissile mm)
        {
            if (!waits.TryGetValue(mm, out var w) || HardpointField == null || OpenAmountField == null) return;
            var doors = (HardpointField.GetValue(mm) as Hardpoint)?.bayDoors;
            bool open = doors != null && doors.Length > 0;
            if (open) foreach (var d in doors) if (d == null || (float)OpenAmountField.GetValue(d) < 0.98f) { open = false; break; }
            RailDelay.SetValue(mm, open ? w.Value : w.Key);
        }

        internal static void Fail(string where, Exception e)
        {
            if (Broken) return;
            Broken = true;
            Plugin.Log.LogError($"Release sequence: {where} failed ({e.GetType().Name}: {e.Message}); off, stores release as the game has them");
        }
    }

    static class ReleaseSequencePatch
    {
        internal static void Apply(Harmony harmony)
        {
            try
            {
                var awake = AccessTools.Method(typeof(Aircraft), "Awake");
                var attach = AccessTools.Method(typeof(MountedMissile), "AttachToHardpoint");
                var fire = AccessTools.Method(typeof(MountedMissile), "Fire");
                if (awake == null || attach == null || fire == null) { Plugin.Log.LogError("Release sequence: Aircraft.Awake / MountedMissile.AttachToHardpoint / Fire not found in this game version; off"); ReleaseSequence.Broken = true; return; }
                foreach (var f in new[] { "railDelay", "railSpeed", "railLength", "railDirection" })
                    if (AccessTools.Field(typeof(MountedMissile), f) == null) { Plugin.Log.LogError($"Release sequence: MountedMissile.{f} not found in this game version; off"); ReleaseSequence.Broken = true; return; }
                if (AccessTools.Field(typeof(WeaponMount), "jsonKey") == null) { Plugin.Log.LogError("Release sequence: WeaponMount.jsonKey not found in this game version; off"); ReleaseSequence.Broken = true; return; }
                harmony.Patch(awake, postfix: new HarmonyMethod(typeof(ReleaseSequencePatch), nameof(AfterAwake)));
                harmony.Patch(attach, postfix: new HarmonyMethod(typeof(ReleaseSequencePatch), nameof(AfterAttach)));
                if (AccessTools.Field(typeof(BayDoor), "openAmount") != null && AccessTools.Field(typeof(Weapon), "hardpoint") != null)
                    harmony.Patch(fire, prefix: new HarmonyMethod(typeof(ReleaseSequencePatch), nameof(BeforeFire)));      // only the salvo shortcut depends on it
            }
            catch (Exception e) { ReleaseSequence.Fail("load", e); }
        }

        static void AfterAwake(object __instance)
        {
            try { if (!ReleaseSequence.Broken) ReleaseSequence.Attach(__instance as Component); }
            catch (Exception e) { ReleaseSequence.Fail("attach", e); }
        }

        static void BeforeFire(MountedMissile __instance)
        {
            if (ReleaseSequence.Broken || ReleaseSequence.ByAircraft.Count == 0) return;
            try
            {
                var ac = __instance.attachedUnit as Aircraft;
                if (ac != null && ReleaseSequence.ByAircraft.TryGetValue(ac, out var rs)) rs.BeforeFire(__instance);
            }
            catch (Exception e) { ReleaseSequence.Fail("Fire", e); }
        }

        static void AfterAttach(MountedMissile __instance, Aircraft aircraft, WeaponMount weaponMount)
        {
            if (ReleaseSequence.Broken || ReleaseSequence.ByAircraft.Count == 0 || aircraft == null) return;
            try { if (ReleaseSequence.ByAircraft.TryGetValue(aircraft, out var rs)) rs.Apply(__instance, weaponMount); }
            catch (Exception e) { ReleaseSequence.Fail("AttachToHardpoint", e); }
        }
    }
}
