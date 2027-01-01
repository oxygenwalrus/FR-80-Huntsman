using System.Collections.Generic;
using NuclearOption.SavedMission;
using UnityEngine;

namespace NukeOps.NX
{
    // Only for the legacy 0.4.125 bundle. Its three old loadouts[].weapons references
    // no longer deserialize on 0.35. Wait for Blueprinter to register all mounts.
    internal sealed class ColdFrontLoadout : MonoBehaviour
    {
        const float Every = .25f, Patience = 60f;
        GameObject prepared;
        float next, since = -1f;
        bool toldSet, toldWait;
        static void PrepareAirframe(GameObject prefab)
        {
            // Set the prefab before any spawned rigidbody is created.
            int adjusted=0;
            foreach(var part in prefab.GetComponentsInChildren<AeroPart>(true))
            {
                switch (part.name)
                {
                    case "NX_Wing_Mid_L": case "NX_Wing_Mid_R":
                    case "NX_Wing_Outer_L": case "NX_Wing_Outer_R":
                    case "NX_Tiperon_L": case "NX_Tiperon_R": break;
                    default: continue;
                }
                if (part.Joints == null) continue;
                foreach (var joint in part.Joints)
                    if (joint != null && joint.solverIterations > 19)
                    {
                        Plugin.Log.LogInfo($"Wing solver {part.name}: {joint.solverIterations} -> 19");
                        joint.solverIterations=19;
                        adjusted++;
                    }
            }
            Plugin.Log.LogInfo($"Wing solver capped at 19 on {adjusted} joints");
        }

        void Update()
        {
            // Waits for the game's lists, a few times a second instead of every frame.
            float now = Time.unscaledTime;
            if (now < next) return;
            next = now + Every;
            if (Encyclopedia.Lookup == null ||
                !Encyclopedia.Lookup.TryGetValue("NukeOps_Huntsmen", out var entry) ||
                !(entry is AircraftDefinition def) || def.unitPrefab == null) return;
            if (prepared != def.unitPrefab)
            {
                PrepareAirframe(def.unitPrefab);
                HuntsmanGraphics.Airframe(def.unitPrefab);
                prepared = def.unitPrefab;
            }
            if (!def.aircraftParameters) return;
            // 0.35 Aircraft builds and initializes the physical instrument set from this slot.
            // Reuse the stock multirole layout, leaving the legacy HUDExtras reference intact.
            var parameters=def.aircraftParameters;
            if (!parameters.physicalHUDExtras)
            {
                foreach (var pair in Encyclopedia.Lookup)
                {
                    if (!(pair.Value is AircraftDefinition stock) || stock == def || !stock.aircraftParameters) continue;
                    var extras = stock.aircraftParameters.physicalHUDExtras;
                    if (!extras || extras.name != "Multirole1_PhysicalHUDExtras") continue;
                    parameters.physicalHUDExtras = extras;
                    break;
                }
                if (!parameters.physicalHUDExtras)
                    parameters.physicalHUDExtras = Resources.Load<GameObject>("Multirole1_PhysicalHUDExtras")
                        ?? Resources.Load<GameObject>("PhysicalHUDExtras/Multirole1_PhysicalHUDExtras");
                if (parameters.physicalHUDExtras) Plugin.Log.LogInfo("Huntsmen instrument set: "+parameters.physicalHUDExtras.name);
                else if (!toldSet) { toldSet = true; Plugin.Log.LogWarning("Huntsmen physical instrument set unavailable"); }
            }
            if (Encyclopedia.WeaponLookup == null) return;
            if (since < 0f) since = now;
            else if (!toldWait && now - since > Patience)
            {
                // Something the default loadout needs never came (another mod changed the weapon lists): say so once and look rarely.
                toldWait = true;
                Plugin.Log.LogWarning("Huntsmen default loadout not set: a weapon it uses is not offered on this installation");
            }
            if (toldWait) next = now + 10f;
            Systems056.RestorePrefab();
            var wm = def.unitPrefab.GetComponentInChildren<WeaponManager>(true);
            if (wm == null || wm.hardpointSets == null || wm.hardpointSets.Length < 9) return;
            var sets = wm.hardpointSets;
            var mounts = new List<Loadout.Mount>(sets.Length);
            for (int i = 0; i < sets.Length; ++i)
            {
                string key = i == 0 ? "AAM3_double_internal" : i == 1 ? "AAM2_single_internal" : i == 8 ? "TailHook_Multirole1" : null;
                if (key == null) { mounts.Add(Loadout.Mount.Empty); continue; }
                if (!Encyclopedia.WeaponLookup.TryGetValue(key, out var weapon) || weapon == null ||
                    sets[i]?.weaponOptions == null || !sets[i].weaponOptions.Contains(weapon)) return;
                mounts.Add(Loadout.Mount.FromWeaponMountSafe(weapon));
            }
            var config = def.aircraftParameters;
            config.DefaultPlayerLoadout = new Loadout(mounts);
            config.StandardLoadouts = new[] { new StandardLoadout { Name = "Air superiority", FuelRatio = 1f,
                loadout = new Loadout(new List<Loadout.Mount>(mounts)) } };
            HuntsmanOptions.Presets(def);
            Plugin.Log.LogInfo($"Cold Front default loadout restored for {sets.Length} hardpoint sets");
            enabled = false;
        }
    }
}


