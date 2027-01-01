using System;
using HarmonyLib;
using UnityEngine;

namespace NukeOps.NX
{
    // The game tags a livery upload with its aircraft's WorkshopTag and refuses one without. Our definition carries none
    // (player request, 2026-12-20). The tag equals the unit name, so liveries already made for the Huntsman still match.
    internal sealed class WorkshopTags : MonoBehaviour
    {
        const string Key = "NukeOps_Huntsmen", Tag = "FR-80 Huntsman";
        float next;

        internal static void Start()
        {
            var go = new GameObject("NukeOps_WorkshopTags") { hideFlags = HideFlags.HideAndDontSave };
            DontDestroyOnLoad(go);
            go.AddComponent<WorkshopTags>();
        }

        // The aircraft is loaded after us: look until it is there.
        void Update()
        {
            if (Time.unscaledTime < next) return;
            next = Time.unscaledTime + 3f;
            try
            {
                foreach (var def in Resources.FindObjectsOfTypeAll<AircraftDefinition>())
                {
                    if (def.jsonKey != Key) continue;
                    // Steam/Discord presence only knows the game's own aircraft names: keep showing one, as before.
                    if (string.IsNullOrEmpty(def.RichPresenceOverride)) def.RichPresenceOverride = PresenceName();
                    def.WorkshopTag = Tag;
                    Plugin.Log.LogInfo("Workshop tag set: " + Tag);
                    enabled = false;
                }
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning("Workshop tag: " + e.Message);
                enabled = false;
            }
        }

        // The stand-in the game already shows for an aircraft without a tag.
        static string PresenceName()
        {
            var field = AccessTools.Field(global::NukeOps.NX.GameTypes.Named("NuclearOption.Social.RichPresenceManager"), "fallbackAircraft");
            if (field != null)
                foreach (var manager in Resources.FindObjectsOfTypeAll(field.DeclaringType))
                    if (field.GetValue(manager) is AircraftDefinition stand && !string.IsNullOrEmpty(stand.WorkshopTag)) return stand.WorkshopTag;
            return "KR-67 Ifrit";
        }
    }
}
