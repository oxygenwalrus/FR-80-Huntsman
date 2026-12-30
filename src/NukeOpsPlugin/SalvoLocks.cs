#if NXF_HUNTSMEN_WEAPONS
using System;
using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;

namespace NukeOps.NX
{
    // Firing at several locks (director 2026-12-15: "I tried to fire stratos at two locked targets but I could only fire one"). The game's salvo walks the pilot's live lock list
    // by position, so a lock that leaves the list while it runs skips the next one. The Huntsmen's salvo takes its own copy of the locks as they were at the trigger, and every
    // shot is written to the log with its target, so the next flight shows exactly what was asked for and what left the aircraft.
    static class SalvoLocks
    {
        internal static void Apply(Harmony harmony)
        {
            var salvo = AccessTools.Method(typeof(WeaponManager), "SalvoFire");
            var launch = AccessTools.Method(typeof(WeaponStation), "LaunchMount");
            if (salvo == null || launch == null) { Plugin.Log.LogWarning("Salvo locks: WeaponManager.SalvoFire / WeaponStation.LaunchMount not found in this game version; off"); return; }
            harmony.Patch(salvo, prefix: new HarmonyMethod(typeof(SalvoLocks), nameof(Salvo)));
            harmony.Patch(launch, postfix: new HarmonyMethod(typeof(SalvoLocks), nameof(Launched)));
        }

        static void Salvo(WeaponManager __instance, ref List<Unit> __0)
        {
            try
            {
                var ac = __instance.GetComponent<Aircraft>();
                if (ac == null || !NxOwn.Is(ac) || __0 == null) return;
                __0 = new List<Unit>(__0);
                var st = __instance.currentWeaponStation;
                int locked = __0.Count;
                __0 = HuntsmenWeapons.HeliosSalvo(ac, st != null ? st.WeaponInfo : null, __0);
                if (__0.Count != locked) Plugin.Log.LogInfo($"Salvo: {locked} locks shared by {__0.Count} Helios-M");
                Plugin.Log.LogInfo($"Salvo: {(st != null && st.WeaponInfo != null ? st.WeaponInfo.weaponName : "?")} at {__0.Count} locks ({string.Join(", ", __0.ConvertAll(u => u != null ? u.unitName : "gone"))}), {(st != null ? st.Ammo : 0)} loaded");
            }
            catch (Exception e) { Plugin.Log.LogWarning("Salvo locks: " + e.Message); }
        }

        static void Launched(WeaponStation __instance, Unit __0, Unit __1)
        {
            try
            {
                var ac = __0 as Aircraft;
                if (ac == null || !ac.LocalSim || ac.Player == null || !NxOwn.Is(ac) || __instance.WeaponInfo == null) return;
                Plugin.Log.LogInfo($"Launch: {__instance.WeaponInfo.weaponName} at {(__1 != null ? __1.unitName : "no target")}, {__instance.Ammo} left");
            }
            catch (Exception e) { Plugin.Log.LogWarning("Salvo locks: " + e.Message); }
        }
    }
}
#endif
