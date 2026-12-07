using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using UnityEngine;

namespace NukeOps.NX
{
    // Bay-door / landing-gear interlock (Huntsmen, DEC-0211: "those bay doors stay shut while the gear is down or moving").
    // Why: an open main gear door can cross the open BAY_HeaterRootIn_Door / BAY_MainAft_Door next to it (tools/parts/probes/door_cross_blender.py lists them).
    // What the game already does (decompiled Assembly-CSharp, tools/output/unity_huntsmen_ready/interlock/WRAPUP.md): WeaponStation.SafetyIsOn blocks WeaponManager.Fire
    // (player and AI both go through Pilot.Fire) when the station's WeaponMount has GearSafety and the gear is not LockedRetracted; every stock internal-bay mount has it.
    // The bay doors only open from MountedMissile.Fire / Hardpoint.SpringOpenBayDoors, so the crossing needs a loophole: a mount without GearSafety, a multi-target salvo
    // that was started before the gear came down (SalvoFire checks the safety once), or a door that is still open when the gear lever is thrown. This closes those:
    //   1. WeaponStation.SafetyIsOn (postfix): true while the gear is not LockedRetracted for a station that has a store on a listed door's hardpoint (same lock, same HUD
    //      "Weapon safety lock" message and grey weapon icon as the game's own; the Huntsmen screens show SAFE).
    //   2. BayDoor.OpenDoor (prefix): a listed door does not open while the gear is not LockedRetracted (covers the salvo and any other path).
    //   3. Update: a listed door that is open when the gear leaves LockedRetracted is told to close now (openTimer = 0; the game's BayDoor closes it at its own closeSpeed).
    //   4. WeaponManager.Fire (prefix): remembers a refused trigger pull for 4 s; the Huntsmen caution box shows "BAY INH / GEAR" (HuntsmenScreens.UpdateStrip).
    // Data: the builder writes the list as markers (NukeOpsLoadoutWiring.ApplyBayInterlock, from Data/nx_bay_interlock_<airframe>.json which tools/bay_interlock.py makes from the
    // door-crossing measurement): one empty child BAYLOCK_<door group> of the aircraft root per group (BAY_HeaterRootIn_Door matches the doors
    // BAY_HeaterRootIn_Door_L / _R). No marker = no component and every patch returns at the first line: NX and all vanilla aircraft are untouched.
    // Fail open: a missing game member switches the interlock off at load with one log line; an exception inside a patch logs once and switches it off
    // (weapons and doors then behave as the game does); nothing here throws into the game. AI-flown aircraft are not special-cased: the AI fires through the same
    // WeaponManager.Fire that the game already refuses with the gear out, and it retracts the gear when it enters combat (AIPilotCombatState), so it cannot get stuck on it.
    public sealed class BayInterlock : MonoBehaviour
    {
        const float CautionSeconds = 4f;
        internal static readonly Dictionary<Aircraft, BayInterlock> ByAircraft = new Dictionary<Aircraft, BayInterlock>();
        internal static readonly Dictionary<BayDoor, BayInterlock> ByDoor = new Dictionary<BayDoor, BayInterlock>();
        internal static readonly Dictionary<WeaponManager, BayInterlock> ByManager = new Dictionary<WeaponManager, BayInterlock>();
        internal static bool Broken;                                   // set by Fail(): every patch then returns at its first line

        static readonly FieldInfo HardpointField = AccessTools.Field(typeof(Weapon), "hardpoint");
        static readonly FieldInfo MissileDoorsField = AccessTools.Field(typeof(MountedMissile), "bayDoors");
        static readonly FieldInfo OpenTimerField = AccessTools.Field(typeof(BayDoor), "openTimer");

        Aircraft aircraft;
        WeaponManager manager;
        readonly List<BayDoor> doors = new List<BayDoor>();
        readonly HashSet<BayDoor> doorSet = new HashSet<BayDoor>();
        readonly Dictionary<WeaponStation, KeyValuePair<int, bool>> stationCache = new Dictionary<WeaponStation, KeyValuePair<int, bool>>();
        float blockedAt = -100f;

        internal static void Attach(Component owner)
        {
            var ac = owner as Aircraft;
            if (ac == null || !NxOwn.Is(ac) || ac.GetComponent<BayInterlock>() != null) return;
            var groups = new List<string>();
            foreach (var c in NxOwn.Scan(ac)) if (c.name.StartsWith("BAYLOCK_", StringComparison.Ordinal)) groups.Add(c.name.Substring("BAYLOCK_".Length));
            if (groups.Count == 0) return;                                 // nx, vanilla aircraft, any airframe without the list: unchanged
            var il = ac.gameObject.AddComponent<BayInterlock>();
            il.aircraft = ac; il.manager = ac.weaponManager;
            foreach (var bd in ac.GetComponentsInChildren<BayDoor>(true))
                foreach (var g in groups)
                    if (bd.name == g || bd.name == g + "_L" || bd.name == g + "_R") { il.doors.Add(bd); il.doorSet.Add(bd); break; }
            if (il.doors.Count == 0)
            {
                Plugin.Log.LogWarning($"Bay interlock on {ac.name}: none of {string.Join(", ", groups)} is a BayDoor here; interlock off");
                Destroy(il); return;
            }
            ByAircraft[ac] = il;
            foreach (var d in il.doors) ByDoor[d] = il;
            if (il.manager != null) ByManager[il.manager] = il;
            Plugin.Log.LogInfo($"Bay interlock on {ac.name}: {il.doors.Count} doors held shut while the gear is not locked up ({string.Join(", ", groups)})");
        }

        void OnDestroy()
        {
            if (aircraft != null) ByAircraft.Remove(aircraft);
            foreach (var d in doors) if (d != null) ByDoor.Remove(d);
            if (manager != null) ByManager.Remove(manager);
        }

        internal bool GearNotUp => aircraft != null && aircraft.gearState != LandingGear.GearState.LockedRetracted;

        // does this station hold a store on a listed door's hardpoint? (the doors that open on release: MountedMissile's own list if it has one, else the hardpoint's)
        internal bool Holds(WeaponStation st)
        {
            var ws = st.Weapons;
            if (ws == null) return false;
            if (stationCache.TryGetValue(st, out var c) && c.Key == ws.Count) return c.Value;
            bool hit = false;
            foreach (var w in ws)
            {
                if (w == null) continue;
                BayDoor[] arr = null;
                if (MissileDoorsField != null && w is MountedMissile) arr = MissileDoorsField.GetValue(w) as BayDoor[];
                if ((arr == null || arr.Length == 0) && HardpointField != null) arr = (HardpointField.GetValue(w) as Hardpoint)?.bayDoors;
                if (arr == null) continue;
                foreach (var d in arr) if (d != null && doorSet.Contains(d)) { hit = true; break; }
                if (hit) break;
            }
            stationCache[st] = new KeyValuePair<int, bool>(ws.Count, hit);
            return hit;
        }

        internal void NoteBlocked() { blockedAt = Time.time; }

        // the Huntsmen caution box: a trigger pull or door request was refused in the last 4 s because of the interlock
        internal static bool CautionFor(Aircraft ac)
        {
            if (Broken || ac == null || ByAircraft.Count == 0) return false;
            return ByAircraft.TryGetValue(ac, out var il) && il.GearNotUp && Time.time - il.blockedAt < CautionSeconds;
        }

        void Update()
        {
            if (Broken || aircraft == null || OpenTimerField == null || !GearNotUp) return;
            try
            {
                foreach (var d in doors)
                {
                    if (d == null || !d.enabled) continue;             // BayDoor is enabled only while it is open, opening or closing
                    if ((float)OpenTimerField.GetValue(d) > 0f) OpenTimerField.SetValue(d, 0f);
                }
            }
            catch (Exception e) { Fail("close open doors", e); }
        }

        internal static void Fail(string where, Exception e)
        {
            if (Broken) return;
            Broken = true;
            Plugin.Log.LogError($"Bay interlock: {where} failed ({e.GetType().Name}: {e.Message}); interlock off, weapons and bay doors follow the game");
        }
    }

    static class BayInterlockPatch
    {
        internal static void Apply(Harmony harmony)
        {
            try
            {
                var awake = AccessTools.Method(typeof(Aircraft), "Awake");
                var open = AccessTools.Method(typeof(BayDoor), "OpenDoor", new[] { typeof(float) });
                var safety = AccessTools.Method(typeof(WeaponStation), "SafetyIsOn", new[] { typeof(Aircraft) });
                var fire = AccessTools.Method(typeof(WeaponManager), "Fire", Type.EmptyTypes);
                string missing = awake == null ? "Aircraft.Awake" : open == null ? "BayDoor.OpenDoor(float)" : safety == null ? "WeaponStation.SafetyIsOn(Aircraft)" : null;
                if (missing != null) { Plugin.Log.LogError($"Bay interlock: {missing} not found in this game version; interlock off"); BayInterlock.Broken = true; return; }
                if (AccessTools.Field(typeof(BayDoor), "openTimer") == null || AccessTools.Field(typeof(Weapon), "hardpoint") == null)
                { Plugin.Log.LogError("Bay interlock: BayDoor.openTimer / Weapon.hardpoint not found in this game version; interlock off"); BayInterlock.Broken = true; return; }
                harmony.Patch(awake, postfix: new HarmonyMethod(typeof(BayInterlockPatch), nameof(AfterAwake)));
                harmony.Patch(open, prefix: new HarmonyMethod(typeof(BayInterlockPatch), nameof(BeforeOpen)));
                harmony.Patch(safety, postfix: new HarmonyMethod(typeof(BayInterlockPatch), nameof(AfterSafety)));
                if (fire != null) harmony.Patch(fire, prefix: new HarmonyMethod(typeof(BayInterlockPatch), nameof(BeforeFire)));   // only the caution depends on it
            }
            catch (Exception e) { BayInterlock.Fail("load", e); }
        }

        static void AfterAwake(object __instance)
        {
            try { if (!BayInterlock.Broken) BayInterlock.Attach(__instance as Component); }
            catch (Exception e) { BayInterlock.Fail("attach", e); }
        }

        static bool BeforeOpen(BayDoor __instance)
        {
            if (BayInterlock.Broken || BayInterlock.ByDoor.Count == 0) return true;
            try
            {
                if (BayInterlock.ByDoor.TryGetValue(__instance, out var il) && il.GearNotUp) { il.NoteBlocked(); return false; }
            }
            catch (Exception e) { BayInterlock.Fail("OpenDoor", e); }
            return true;
        }

        static void AfterSafety(WeaponStation __instance, Aircraft aircraft, ref bool __result)
        {
            if (__result || BayInterlock.Broken || BayInterlock.ByAircraft.Count == 0 || aircraft == null) return;
            try
            {
                if (BayInterlock.ByAircraft.TryGetValue(aircraft, out var il) && il.GearNotUp && il.Holds(__instance)) __result = true;
            }
            catch (Exception e) { BayInterlock.Fail("SafetyIsOn", e); }
        }

        static void BeforeFire(WeaponManager __instance)
        {
            if (BayInterlock.Broken || BayInterlock.ByManager.Count == 0) return;
            try
            {
                if (BayInterlock.ByManager.TryGetValue(__instance, out var il) && il.GearNotUp)
                {
                    var st = __instance.currentWeaponStation;
                    if (st != null && il.Holds(st)) il.NoteBlocked();
                }
            }
            catch (Exception e) { BayInterlock.Fail("Fire", e); }
        }
    }
}
