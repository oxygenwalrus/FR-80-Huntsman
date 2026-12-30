using System;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;

// The name is what the configuration manager looks for; it reads these fields by reflection.
#pragma warning disable 0649
internal sealed class ConfigurationManagerAttributes
{
    public string Category, DispName;
    public int? Order;
    public bool? IsAdvanced, Browsable;
}
#pragma warning restore 0649

namespace NukeOps.NX
{
    // Groups the mod configuration menu (F1). Only what the menu shows: the saved file keeps its sections and keys, so nobody's settings are lost.
    // The menu opens on the settings a new pilot needs; the rest wait behind the menu's own "Advanced settings" tick.
    internal static class MenuLayout
    {
        const string Quick = "1. Start here", Auto = "2. Automatic defences", Online = "3. Multiplayer (host)", Big = "4. ARGUS and combat features",
            Keys = "5. Keys", Audio = "6. Sounds and copilot", Picture = "7. Visor, HUD and screens", Speed = "8. Performance and testing";

        struct Item
        {
            internal readonly string Category, Key, Name;
            internal readonly bool Basic;
            internal Item(string category, string key, bool basic = false, string name = null) { Category = category; Key = key; Basic = basic; Name = name; }
        }

        // Listed settings, in the order shown. Name: what the menu calls it when the saved key says too little.
        static readonly Item[] Listed =
        {
            new Item(Quick, "I like Nuclear Option", true), new Item(Quick, "Enabled", true, "ARGUS and TALOS"),
            new Item(Quick, "HMD Overlay", true, "Show the ARGUS visor"), new Item(Quick, "Adaptive visor", true, "Calm visor (less detail)"),
            new Item(Auto, "Automatic defences", true), new Item(Auto, "Automatic belly laser", true, "Belly laser (HADES)"),
            new Item(Auto, "Automatic towed decoy", true, "Towed decoy (ECHO)"), new Item(Auto, "Automatic flares and jammer", true, "Flares and jammer"),
            new Item(Auto, "Automatic DIRCM", true, "Turrets against heat missiles (DIRCM)"),
            new Item(Online, "Everyone uses my settings", true), new Item(Online, "Allow automation in multiplayer", true),
            new Item(Big, "See-through visor", true), new Item(Big, "Shoot cue and engagement card", true), new Item(Big, "Task Wheel"),
            new Item(Big, "Threat markers"), new Item(Big, "Missile defence cues"), new Item(Big, "Unit silhouettes"),
            new Item(Big, "Automatic radar highlight", false, "Mark a radar that tracks you"), new Item(Big, "Thermal unit marking"),
            new Item(Big, "RAIL TRACK"), new Item(Big, "GIMBAL AIM"), new Item(Big, "Long-range pulse laser"), new Item(Big, "Dart II optical fallback"),
            new Item(Keys, "ARGUS Wheel Key", true, "ARGUS key (tap: accept, hold: wheel)"), new Item(Keys, "Acknowledge Alarm Key", true, "Hush the alarm"),
            new Item(Keys, "Cycle layout", true, "View (all, air, ground, landing)"), new Item(Keys, "Cycle DAS", true, "See through the jet"),
            new Item(Keys, "Expanded Visor Key", true, "Full visor while held"), new Item(Keys, "Deploy towed decoy", true),
            new Item(Keys, "Visor settings", true, "Visor settings page"), new Item(Keys, "Mod Config Key", true, "Open this menu in flight"),
            new Item(Keys, "Threat Isolation Focus Key", false, "Highlight radar"), new Item(Keys, "WSO Quick-Designate Key", false, "Lock the highlighted radar"),
            new Item(Audio, "Warning Tones", true, "ARGUS sounds"), new Item(Audio, "Voice Volume", true, "ARGUS sound volume"),
            new Item(Speed, HuntsmanGraphics.Key, true), new Item(Speed, "Flight recorder"),
        };

        // They only steer spoken lines (every repeating alarm is one). A release without the voice hides them rather than show switches that do nothing.
        static readonly string[] SpokenOnly = { "Personality", "Contextual dialogue", "Flight milestones", "Degraded data calls", "Copilot subtitles",
            "Ambient commentary", "Extra repetition suppression", "Dynamic urgency", "Acknowledge Alarm Key" };

        internal static void Apply(ConfigFile config)
        {
            var tags = AccessTools.Field(typeof(ConfigDescription), "<Tags>k__BackingField");
            if (tags == null) { Plugin.Log.LogWarning("Config menu grouping unavailable on this BepInEx version"); return; }
            foreach (var definition in config.Keys)
            {
                var entry = config[definition];
                var item = new ConfigurationManagerAttributes { Category = Fallback(entry), Order = 0, IsAdvanced = true };
                for (int i = 0; i < Listed.Length; i++)
                    if (Listed[i].Key == definition.Key)
                    {
                        item.Category = Listed[i].Category;
                        item.Order = 1000 - i;
                        item.DispName = Listed[i].Name;
                        item.IsAdvanced = !Listed[i].Basic;
                        break;
                    }
                if (!ArgusAudioRules.VoiceShipped && Array.IndexOf(SpokenOnly, definition.Key) >= 0) item.Browsable = false;
                tags.SetValue(entry.Description, new object[] { item });
            }
        }

        static string Fallback(ConfigEntryBase entry)
        {
            if (entry.SettingType == typeof(KeyCode)) return Keys;
            string section = entry.Definition.Section;
            return section == ArgusOptions.Sound || section == ArgusOptions.Crew || entry.Definition.Key == "Warning Tones"
                || entry.Definition.Key == "Voice Volume" || entry.Definition.Key == "POD SOUNDS" ? Audio : Picture;
        }
    }
}
