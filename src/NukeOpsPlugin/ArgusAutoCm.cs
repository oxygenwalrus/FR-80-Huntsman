using System;
using System.Collections;
using System.Reflection;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;

namespace NukeOps.NX
{
    // Option, on by default: ARGUS presses the countermeasure button for the pilot when a countermeasure can do some good
    // (director 2026-12-14: "add options worth adding"; "jamming is used to defeat ARH threats"; own code).
    // It goes through the game's own button path (Aircraft.Countermeasures), so ammunition and multiplayer behave as for the
    // pilot. Flares against heat, the radar jammer against radar missiles (it only weakens our radar return, so a missile
    // that homes on jamming gains nothing from it). The pilot's selected station comes back; their button and switch win.
    // The laser comes first (director 2026-12-14): the jammer shares its capacitor, so it stands down while a laser is
    // firing or HADES is short of the charge it needs to start.
    internal sealed class ArgusAutoCm : MonoBehaviour
    {
        static ConfigEntry<bool> on;
        static ArgusAutoCm instance;
        static FieldInfo stationList, stationEjectors, stationAmmo;

        Aircraft jet, fittedOn;
        RadarJammer fitted;
        byte borrowed;
        byte? pilots;
        bool holding, pressing;
        AutoCmRules.Schedule schedule;

        internal static void Start(ConfigFile config)
        {
            // A new key, so the old default "off" saved under "Auto flares and jammer" does not carry over.
            on = Modes.Automation(config.Bind(ArgusOptions.Main, "Automatic flares and jammer", true,
                "ARGUS drops flares against heat missiles and runs the radar jammer against radar missiles for you. The laser gets the power first. Your own button and station choice win. Online only if the host allows automation."), "autocm");
            if (instance != null) return;
            try
            {
                var station = AccessTools.Inner(typeof(CountermeasureManager), "CountermeasureStation");
                stationList = AccessTools.Field(typeof(CountermeasureManager), "countermeasureStations");
                stationEjectors = AccessTools.Field(station, "countermeasures");
                stationAmmo = AccessTools.Field(station, "ammo");
                if (stationList == null || stationEjectors == null || stationAmmo == null) throw new MissingFieldException("countermeasure stations");
                new Harmony(Plugin.Guid + ".argus.autocm").Patch(AccessTools.Method(typeof(Aircraft), nameof(Aircraft.Countermeasures), new[] { typeof(bool), typeof(byte?) }),     // compatibility mods add a (bool, byte) one
                    prefix: new HarmonyMethod(typeof(ArgusAutoCm), nameof(BeforeCountermeasures)));
                var host = new GameObject("NukeOps_ArgusAutoCm") { hideFlags = HideFlags.HideAndDontSave };
                DontDestroyOnLoad(host);
                instance = host.AddComponent<ArgusAutoCm>();
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning("ARGUS auto flares and jammer unavailable: " + e);
            }
        }

        void OnDisable() => Release();

        void Update()
        {
            try { Run(Time.time); }
            catch (Exception e)
            {
                Plugin.Log.LogWarning("ARGUS auto flares and jammer disabled: " + e);
                enabled = false;
            }
        }

        /// <summary>Will the automatic countermeasures beat this one? Flares held against heat, or a radar lock the jammer breaks.
        /// False when they are off: the laser then takes missiles strictly by time.</summary>
        // NOMNOM policy 4: automatic countermeasures online only when the host allows it (Modes.cs).
        static bool Allowed => on != null && Modes.Read(on) && !Modes.MpBlocked;

        internal static bool Beats(Aircraft ac, Missile missile)
        {
            var bus = TalosBus.Local;
            if (bus != null && bus.LadderSoftKill(ac, missile, out bool soft)) return soft;
            var a = instance;
            if (a == null || !Allowed || ac == null || ac.countermeasureManager == null) return false;
            string seeker = missile.GetSeekerType();
            if (seeker == "IR") return Loaded<FlareEjector>(ac.countermeasureManager) >= 0;
            if ((seeker != "ARH" && seeker != "SARH") || Loaded<RadarJammer>(ac.countermeasureManager) < 0) return false;
            if (a.fitted == null || a.fittedOn != ac) { a.fittedOn = ac; a.fitted = TalosBus.FindPartComponent<RadarJammer>(ac); }
            ArgusRadar.Jamming(ac, missile, a.fitted != null ? a.fitted.GetMaxJammingIntensity() : 0f, out bool hidden, out bool breaks);
            return hidden || breaks;
        }

        /// <summary>The switch, for the status line: on, and allowed in this session.</summary>
        internal static bool On => Allowed && ArgusOptions.Enabled && instance != null && instance.isActiveAndEnabled;

        /// <summary>ARGUS would press the button itself now: switched on, off the ground, and the pilot's hand is not on it.</summary>
        internal static bool Automatic(Aircraft ac) => On && ac != null && ac.countermeasureManager != null && ac.radarAlt > AutoCmRules.MinHeight
            && !(GameManager.playerInput != null && GameManager.playerInput.GetButton("Countermeasures"));

        /// <summary>What the countermeasure button is set to, whoever set it: None for anything but flares and the jammer (the towed
        /// decoy has a station too), null when it cannot be read.</summary>
        internal static Decoy? Picked(Aircraft ac)
        {
            var cm = ac != null ? ac.countermeasureManager : null;
            if (cm == null || !(stationList?.GetValue(cm) is IList stations)) return null;
            int? index = cm.activeIndex;
            if (!index.HasValue || index.Value < 0 || index.Value >= stations.Count) return null;
            var ejectors = stationEjectors?.GetValue(stations[index.Value]) as IList;
            if (ejectors == null || ejectors.Count == 0) return null;
            return ejectors[0] is FlareEjector ? Decoy.Flare : ejectors[0] is RadarJammer ? Decoy.Jam : Decoy.None;
        }

        /// <summary>What the held button is doing now, whoever holds it.</summary>
        internal static Decoy Pressed(Aircraft ac) => ac != null && ac.countermeasureTrigger ? Picked(ac) ?? Decoy.None : Decoy.None;

        internal static Kit Available(Aircraft ac)
        {
            var cm = ac.countermeasureManager;
            if (!Automatic(ac)) return default;
            int index = Loaded<FlareEjector>(cm);
            return new Kit {
                Flares = index >= 0 && stationList.GetValue(cm) is IList stations ? (int)stationAmmo.GetValue(stations[index]) : 0,
                Jammer = Loaded<RadarJammer>(cm) >= 0
            };
        }

        void Run(float now)
        {
            var bus = TalosBus.Local;
            var ac = bus != null && bus.State.Mode != ArgusMode.Standby ? bus.Jet : null;
            bool able = Allowed && ArgusOptions.Enabled && ac != null && !ac.disabled && ac.radarAlt > AutoCmRules.MinHeight
                && ac.countermeasureManager != null && (!holding || ac == jet);
            bool pilot = GameManager.playerInput != null && GameManager.playerInput.GetButton("Countermeasures");
            if (!able || pilot || (!holding && ac.countermeasureTrigger))
            {
                Release();
                return;
            }

            Act requested = bus.LadderActions(ac);
            bool flare = (requested & Act.Flares) != 0, jam = (requested & Act.Jam) != 0;
            if (!flare && !jam)
            {
                Release();
                return;
            }

            var manager = ac.countermeasureManager;
            int flares = flare ? Loaded<FlareEjector>(manager) : -1, jammer = jam ? Loaded<RadarJammer>(manager) : -1;
            var pick = schedule.Step(flares >= 0, jammer >= 0, jammer >= 0 && LaserNeedsPower(ac), now);
            if (pick == Decoy.None)
            {
                Release();
                return;
            }
            byte station = (byte)(pick == Decoy.Flare ? flares : jammer);
            if (holding && station == borrowed) return;
            if (!holding) pilots = manager.activeIndex;
            jet = ac;
            borrowed = station;
            holding = true;
            Press(true, station);
        }

        // 0.35 extraGenPower modifies charge rate on the same aircraft supply.
        // It does not isolate the jammer from the laser. Preserve laser priority.
        // A laser beam in the last half second (HADES's or the pilot's), or a missile the laser could burn now but for charge.
        // (Before: any charge under the start level blocked the jammer, so it stayed off after every laser burn.)
        static bool LaserNeedsPower(Aircraft ac)
        {
            var stations = ac.weaponStations;
            for (int i = 0; stations != null && i < stations.Count; i++)
            {
                var station = stations[i];
                if (station == null || Time.timeSinceLevelLoad - station.LastFiredTime > 0.5f) continue;
                for (int j = 0; j < station.Weapons.Count; j++)
                    if (station.Weapons[j] is Laser) return true;
            }
#if NXF_HADES
            var bus = TalosBus.Local;
            if (bus != null && bus.Talos.HadesReach > 0 && HadesDefence.ByAircraft.TryGetValue(ac, out var hades) && hades != null
                && hades.ReadTelemetry(out _, out bool charged) && !charged) return true;
#endif
            return false;
        }

        /// <summary>The first station of this kind of ejector with something in it; -1 = none.</summary>
        internal static int Loaded<T>(CountermeasureManager manager) where T : Countermeasure
        {
            var stations = stationList?.GetValue(manager) as IList;
            for (int i = 0; stations != null && i < stations.Count; i++)
            {
                var ejectors = stationEjectors.GetValue(stations[i]) as IList;
                if (ejectors != null && ejectors.Count > 0 && ejectors[0] is T && (int)stationAmmo.GetValue(stations[i]) > 0) return i;
            }
            return -1;
        }

        void Press(bool active, byte? station)
        {
            pressing = true;
            try { jet.Countermeasures(active, station); }
            finally { pressing = false; }
        }

        // Let go of the button and give the pilot their station back.
        void Release()
        {
            if (!holding) return;
            holding = false;
            if (jet != null && jet.countermeasureManager != null)
            {
                Press(false, pilots);
                if (SceneSingleton<CombatHUD>.i != null) jet.countermeasureManager.UpdateHUD();
            }
            jet = null;
        }

        // The game's player state lets go of the button on every frame it is not held, which would cut ours short.
        // Anything else while we hold it is the pilot's hand (a station switch): we let go and theirs goes through.
        static bool BeforeCountermeasures(Aircraft __instance, bool active, ref byte? index)
        {
            var self = instance;
            if (self == null || !self.holding || self.pressing || __instance != self.jet) return true;
            if (!active && index == self.borrowed) return false;
            if (!active && index.HasValue && self.pilots.HasValue && __instance.countermeasureManager != null && stationList.GetValue(__instance.countermeasureManager) is IList stations)
                index = (byte)AutoCmRules.PilotNext(index.Value, self.borrowed, self.pilots.Value, stations.Count);
            self.holding = false;
            self.jet = null;
            return true;
        }
    }
}
