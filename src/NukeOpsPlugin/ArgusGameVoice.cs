using System;
using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;

namespace NukeOps.NX
{
    // Director 2026-12-16: "they should also replace vanilla voice". While ARGUS runs on the player's own Huntsman and the
    // "Replace game voice" switch is on, the game's own spoken lines are not played and ARGUS says them in its voice,
    // so there is one voice in the cockpit:
    //  - raise gear / lower gear (GearIndicator via SoundManager.PlayInterfaceOneShot) -> "Gear up." / "Gear down!";
    //  - stall and overspeed voices -> silent here; ArgusCallouts already sounds Stall / Overspeed (and swaps the stall horn);
    //  - engine failure reports (StatusDisplay.AddMessage) -> silent; ArgusCallouts names the engine ("Left engine.").
    // The game's tones (missile alarm, radar warning blips, clicks, hit and kill sounds) are not voices and are left alone.
    // Every other aircraft, Standby, the switch off, or an ARGUS fault: the game's voice plays as before.
    internal static class ArgusGameVoice
    {
        static bool started;
        static readonly HashSet<string> logged = new HashSet<string>();

        internal static void Start()
        {
            if (started) return;
            started = true;
            try
            {
                var harmony = new Harmony(Plugin.Guid + ".argus.gamevoice");
                harmony.Patch(AccessTools.Method(typeof(SoundManager), nameof(SoundManager.PlayInterfaceOneShot)),
                    prefix: new HarmonyMethod(typeof(ArgusGameVoice), nameof(BeforeInterface)));
                harmony.Patch(AccessTools.Method(typeof(StatusDisplay), nameof(StatusDisplay.AddMessage)),
                    prefix: new HarmonyMethod(typeof(ArgusGameVoice), nameof(BeforeDamageReport)));
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning("ARGUS cannot replace the game's voice; the game's own voice stays: " + e);
            }
        }

        /// <summary>Is this one of the game's spoken lines, and what ARGUS says instead (null = nothing: ARGUS has its own call).</summary>
        internal static bool GameVoice(string clip, out Tone? instead)
        {
            instead = null;
            if (string.IsNullOrEmpty(clip)) return false;
            string name = clip.ToLowerInvariant();
            if (name.Contains("raisegear")) { instead = Tone.GearUp; return true; }
            if (name.Contains("lowergear")) { instead = Tone.GearDown; return true; }
            // stall1, overSpeedJennifer, <side>EngineFailureJennifer: all the game's recorded voice ("Jennifer")
            return name == "stall1" || name.Contains("jennifer");
        }

        static bool BeforeInterface(AudioClip audioClip)
        {
            try
            {
                if (audioClip == null || !ArgusAudio.ReplacesGameVoice || !GameVoice(audioClip.name, out var instead)) return true;
                if (logged.Add(audioClip.name)) Plugin.Log.LogInfo("ARGUS speaks in place of the game's voice line " + audioClip.name);
                if (instead.HasValue) ArgusAudio.SayForGame(instead.Value);
                return false;
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning("ARGUS game voice check failed, the game's sound plays: " + e);
                return true;
            }
        }

        // The spoken damage report queue; the damage text and the status picture are made elsewhere and stay.
        static bool BeforeDamageReport(AudioClip message)
        {
            try { return message == null || !ArgusAudio.ReplacesGameVoice; }
            catch { return true; }
        }
    }
}
