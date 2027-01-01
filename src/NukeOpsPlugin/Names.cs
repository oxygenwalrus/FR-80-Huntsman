using System;
using HarmonyLib;
using UnityEngine;

namespace NukeOps.NX
{
    // Player-facing names only (player suggestions, 2026-12-20). Hardpoint sets and weapon keys keep their names inside the game:
    // saved loadouts, other mods and our own lookups use those.
    internal sealed class Names : MonoBehaviour
    {
        static AccessTools.FieldRef<WeaponSelector, HardpointSet> setOf;
        static AccessTools.FieldRef<WeaponSelector, TMPro.TMP_Text> labelOf;
        float next;

        internal static void Apply(Harmony harmony)
        {
            var go = new GameObject("NukeOps_Names") { hideFlags = HideFlags.HideAndDontSave };
            DontDestroyOnLoad(go);
            go.AddComponent<Names>();
            setOf = AccessTools.FieldRefAccess<WeaponSelector, HardpointSet>("hardpointSet");
            labelOf = AccessTools.FieldRefAccess<WeaponSelector, TMPro.TMP_Text>("hardpointName");
            var after = new HarmonyMethod(typeof(Names), nameof(Relabel));
            foreach (var m in AccessTools.GetDeclaredMethods(typeof(WeaponSelector)))
                if (m.Name == "Initialize" || m.Name == "UpdateSymmetry" || m.Name == "SplitSymmetry" || m.Name == "SetInteractable")
                    harmony.Patch(m, postfix: after);
        }

        // Keyed on the Huntsman's own hardpoint locators, so no other aircraft's bays are touched.
        internal static string BayName(HardpointSet set)
        {
            if (set == null || set.hardpoints == null || set.hardpoints.Count == 0 || set.hardpoints[0].transform == null) return null;
            string at = set.hardpoints[0].transform.name;
            if (at.StartsWith("HP_HeaterWide", StringComparison.Ordinal)) return "Outer Heater";
            if (at.StartsWith("HP_HeaterLong", StringComparison.Ordinal)) return "Inner Heater";
            return at == "HP_CombinedBay" ? "Combined Bay" : null;
        }

        static void Relabel(WeaponSelector __instance)
        {
            try
            {
                var label = labelOf(__instance);
                if (label == null || label.text == "-") return;
                string name = BayName(setOf(__instance));
                if (name != null) label.text = name;
            }
            catch (Exception e) { Plugin.Log.LogWarning("Bay name: " + e.Message); }
        }

        // Each weapon's designation, as its own unit name already has it (Archangel had none: "AIM-Y", player suggestion).
        // The loadout list and weapon panel showed only the bare word.
        static readonly System.Collections.Generic.Dictionary<string, string> designations = new System.Collections.Generic.Dictionary<string, string>
        {
            ["Archangel"] = "AIM-Y", ["Stratos"] = "AIM-X", ["Maul"] = "AGM-X", ["Maul-250"] = "AGM-X", ["Maul-P"] = "AGM-XP",
            ["Sea Wraith"] = "AShM-X", ["Helios"] = "AGM-XH", ["Helios-M"] = "AGM-XH", ["Helios-N"] = "AGM-XN",
        };

        // "Maul x6" -> "AGM-X Maul x6"; null when the text is not a bare name of ours.
        internal static string Designated(string text)
        {
            if (string.IsNullOrEmpty(text)) return null;
            foreach (var d in designations)
                if (text == d.Key || text.StartsWith(d.Key + " ", StringComparison.Ordinal)) return d.Value + " " + text;
            return null;
        }

        // The encyclopedia shows the missile's definition text, the loadout screen the weapon's. Each of our definitions was copied from a stock missile
        // and still had that missile's text (a Maul read "The AGM-68 is ..."): give it the weapon's own.
        static void EncyclopediaText(WeaponInfo info)
        {
            var missile = info.weaponPrefab != null ? info.weaponPrefab.GetComponent<Missile>() : null;
            var definition = missile != null ? missile.definition : null;
            if (definition != null && definition.name.StartsWith("HW_", StringComparison.Ordinal) && !string.IsNullOrEmpty(info.description))
                definition.description = info.description;
        }

        // Only our weapons (their assets are named HW_...). The add-on loads them after us: look until they are there.
        void Update()
        {
            if (Time.unscaledTime < next) return;
            next = Time.unscaledTime + 3f;
            try
            {
                int done = 0;
                foreach (var info in Resources.FindObjectsOfTypeAll<WeaponInfo>())
                {
                    if (!info.name.StartsWith("HW_", StringComparison.Ordinal)) continue;
                    EncyclopediaText(info);
                    var name = Designated(info.weaponName);
                    if (name != null) { info.weaponName = name; done++; }
                }
                if (done == 0) return;
                foreach (var mount in Resources.FindObjectsOfTypeAll<WeaponMount>())
                    if (mount.name.StartsWith("HW_", StringComparison.Ordinal)) mount.mountName = Designated(mount.mountName) ?? mount.mountName;
                foreach (var unit in Resources.FindObjectsOfTypeAll<UnitDefinition>())
                    if (unit.name.StartsWith("HW_", StringComparison.Ordinal)) unit.unitName = Designated(unit.unitName) ?? unit.unitName;   // the same name as the loadout (Archangel, Helios RV)
                Plugin.Log.LogInfo($"Weapon designations set on {done} weapons");
                enabled = false;
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning("Weapon designations: " + e);
                enabled = false;
            }
        }
    }
}
