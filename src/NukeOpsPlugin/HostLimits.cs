using System;
using System.Linq;
using BepInEx.Configuration;
using HarmonyLib;
using NuclearOption.SavedMission;
using NuclearOption.Networking;
using UnityEngine;

namespace NukeOps.NX
{
    // Applied before the game debits budget or warheads. Never change network registration from settings.
    internal static class HostLimits
    {
        const string Section = "Huntsman multiplayer host";
        static ConfigEntry<int> air, stratos, sea, jester, helios;
        static ConfigEntry<bool> custom, aryx, wings, nuclear;

        internal static void Apply(ConfigFile config, Harmony harmony)
        {
            ConfigEntry<int> Cap(string name) => config.Bind(Section, name, -1,
                new ConfigDescription("Per aircraft. -1 unlimited, 0 disabled. Whole racks are kept in station order.",
                new AcceptableValueRange<int>(-1, 256)));
            ConfigEntry<bool> Allow(string name) => config.Bind(Section, name, true,
                "Allow on this host, subject to all normal game restrictions.");
            air = Cap("Maximum air-to-air missiles");
            stratos = Cap("Maximum Stratos");
            sea = Cap("Maximum Sea Wraith");
            jester = Cap("Maximum Jester");
            helios = Cap("Maximum Helios family");
            custom = Allow("Allow Huntsman weapons");
            aryx = Allow("Allow Aryx weapons");
            wings = Allow("Allow wing pylons");
            nuclear = Allow("Allow nuclear stores");
            harmony.Patch(AccessTools.Method(typeof(WeaponChecker),"MountAllowedHQ"),
                postfix:new HarmonyMethod(typeof(HostLimits),nameof(InheritRestriction)));
            var vet = AccessTools.GetDeclaredMethods(typeof(WeaponChecker)).Single(m => m.Name == "VetLoadout" && m.GetParameters().Length == 6);
            harmony.Patch(vet, prefix:new HarmonyMethod(typeof(HostLimits),nameof(BeforeVet)));
        }

        static void InheritRestriction(WeaponMount mount,FactionHQ hq,ref bool __result)
        {
            if (__result && mount && hq && mount.jsonKey!=null &&
                HuntsmanOptions.Sources.TryGetValue(mount.jsonKey,out var source) &&
                Encyclopedia.WeaponLookup.TryGetValue(source,out var donor) && donor &&
                hq.restrictedWeapons.Contains(donor.name)) __result=false;
        }

        static void BeforeVet(AircraftDefinition definition, Loadout requestedLoadout, Player player)
        {
            if (GameManager.gameState != GameState.Multiplayer || !player || !player.IsServer ||
                !definition || definition.jsonKey != "NukeOps_Huntsmen" || requestedLoadout?.mounts == null) return;
            var sets = definition.unitPrefab.GetComponentInChildren<WeaponManager>(true).hardpointSets;
            var limits = new Inventory(air.Value, stratos.Value, sea.Value, jester.Value, helios.Value,
                custom.Value, aryx.Value, wings.Value, nuclear.Value);
            for (int i=0; i<Math.Min(sets.Length, requestedLoadout.mounts.Count); ++i)
            {
                var mount = requestedLoadout.mounts[i].WeaponMount;
                if (!mount || !sets[i].weaponOptions.Contains(mount)) continue;
                if (limits.Take(i, mount.jsonKey, mount.ammo * sets[i].hardpoints.Count, mount.info && mount.info.nuclear)) continue;
                requestedLoadout.mounts[i] = Loadout.Mount.Empty;
                Plugin.Log.LogInfo($"Huntsman host limits cleared {sets[i].name} ({mount.jsonKey})");
            }
        }
    }
}
