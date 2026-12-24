using System;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;

// The name is what the configuration manager looks for; it reads these fields by reflection.
#pragma warning disable 0649
internal sealed class ConfigurationManagerAttributes
{
    public string Category;
    public int? Order;
}
#pragma warning restore 0649

namespace NukeOps.NX
{
    // Groups the mod configuration menu (F1). Only what the menu shows: the saved file keeps its sections and keys, so nobody's settings are lost.
    internal static class MenuLayout
    {
        const string Quick = "1. Quick switches", Online = "2. Multiplayer (host)", Auto = "3. Automation", Big = "4. Big ARGUS and combat features",
            Keys = "5. Keys", Audio = "6. Sounds and copilot", Picture = "7. Visor, HUD and screens", Speed = "8. Performance and testing";

        // Listed settings, in the order shown.
        static readonly (string Category, string Key)[] Listed =
        {
            (Speed, HuntsmanGraphics.Key), (Speed, "Flight recorder"),
            (Quick, "I like Nuclear Option"), (Quick, "Enabled"),
            (Online, "Everyone uses my settings"), (Online, "Allow automation in multiplayer"),
            (Auto, "Auto flares and jammer"), (Auto, "Automatic DIRCM"), (Auto, "Automatic missile defence"), (Auto, "Automatic towed decoy"),
            (Big, "See-through visor"), (Big, "Shoot cue and engagement card"), (Big, "Threat markers"), (Big, "Missile defence cues"),
            (Big, "Unit silhouettes"), (Big, "Auto Threat Isolation"), (Big, "SAM threat mask"), (Big, "RAIL TRACK"), (Big, "GIMBAL AIM"), (Big, "Long-range pulse laser"), (Big, "Dart II optical fallback"), (Big, "Task Wheel"),
        };

        internal static void Apply(ConfigFile config)
        {
            var tags = AccessTools.Field(typeof(ConfigDescription), "<Tags>k__BackingField");
            if (tags == null) { Plugin.Log.LogWarning("Config menu grouping unavailable on this BepInEx version"); return; }
            foreach (var definition in config.Keys)
            {
                var entry = config[definition];
                var item = new ConfigurationManagerAttributes { Category = Fallback(entry), Order = 0 };
                for (int i = 0; i < Listed.Length; i++)
                    if (Listed[i].Key == definition.Key) { item.Category = Listed[i].Category; item.Order = 1000 - i; break; }
                tags.SetValue(entry.Description, new object[] { item });
            }
        }

        static string Fallback(ConfigEntryBase entry)
        {
            if (entry.SettingType == typeof(KeyCode)) return Keys;
            string section = entry.Definition.Section;
            return section == ArgusOptions.Sound || section == "A.R.G.U.S. Copilot" || entry.Definition.Key == "Warning Tones"
                || entry.Definition.Key == "Voice Volume" || entry.Definition.Key == "POD SOUNDS" ? Audio : Picture;
        }
    }
}
