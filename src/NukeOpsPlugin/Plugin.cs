using System;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;

// Per-aircraft features (r12a antagonist B1). The plugin source is shared by every aircraft's DLL; tools/Build-NX.ps1 compiles a feature in only for an aircraft that has its data file
// (tools/nxs/aircraft.py plugin_features -> -p:NxFeatures, read by Directory.Build.targets): NXF_HADES (Data/nx_hades_<airframe>.json) and NXF_HOOKCOVER (a `cover` block in
// Data/nx_tailhook_<airframe>.json). Without the define the setting is not bound (no config entry, nothing in the player's settings list) and the feature's patches are not applied; the
// assembly then carries no nx.feature.* tag, which tools/nxs/hades_gate.py and tailhook_cover_gate.py read from the DLL beside the bundle.
#if NXF_ARGUS
[assembly: System.Reflection.AssemblyMetadata("nx.feature.argus", "1")]
#endif
#if NXF_HADES
[assembly: System.Reflection.AssemblyMetadata("nx.feature.hades", "1")]
#endif
#if NXF_HOOKCOVER
[assembly: System.Reflection.AssemblyMetadata("nx.feature.tailhook_cover", "1")]
#endif
#if NXF_HUNTSMEN_WEAPONS
[assembly: System.Reflection.AssemblyMetadata("nx.feature.huntsmen_weapons", "1")]
#endif
#if NXF_RAILGUN
[assembly: System.Reflection.AssemblyMetadata("nx.feature.railgun", "1")]
#endif

namespace NukeOps.NX
{
    // Nuke-Ops NX mod entry point. Carries the NX aircraft bundle as an embedded resource (Blueprinter loads it) and,
    // later, the NX flight-control system. Patches: Aircraft.Awake postfix adds the LEVCON AoA schedule to NX (LevconSchedule.cs);
    // Aircraft.Awake postfix also scales the NX afterburner flame length (ExhaustPlume.cs); TacScreen.Initialize postfix drives the NX tac screen's fuel tank view and alert text (CockpitScreens.cs).
    [BepInPlugin(Guid, PluginIds.Title, PluginVersion)]
    [BepInDependency("com.nikkorap.blueprinter", BepInDependency.DependencyFlags.HardDependency)]
    public sealed class Plugin : BaseUnityPlugin
    {
        public const string Guid = PluginIds.Guid;      // MSBuild NxPluginGuid (NukeOps.NX.csproj): nukeops.nx for NX, one per aircraft (DEC-0144)
        public const string PluginVersion = PluginBuild.Version;    // the bundle version x.y.z of this build (tools/Build-NX.ps1 -Version; Directory.Build.targets writes PluginBuild), what BepInEx lists and orders by
        internal static ManualLogSource Log;
        internal static ConfigEntry<bool> CustomRadarScreen;    // Huntsmen custom tactical radar screen (HuntsmenRadarMap.cs): BepInEx setting, on by default on the Huntsman, read live
#if NXF_ARGUS
        internal static ConfigEntry<bool> RunEveryStart;        // try the rare boot game (BootRun.cs) on every start
        internal static ConfigEntry<bool> StartupChecks;        // Huntsman cockpit startup checks (HuntsmenStartup.cs): BepInEx setting, default on, read when the cockpit screens are made
#endif
#if NXF_HADES
        internal static ConfigEntry<bool> HadesAuto;    // Hades Missiles Defence automatic mode (HadesDefence.cs): BepInEx setting, default on, read live; bound only in a DLL built with NXF_HADES
#else
        internal static ConfigEntry<bool> HadesAuto => null;     // this aircraft's DLL has no Hades: never bound (HadesDefence.On then reads "on", and nothing applies it)
#endif
#if NXF_RAILGUN
        internal static ConfigEntry<bool> RailTrackOn;  // RAIL TRACK (RailTrack.cs, brief R6): BepInEx setting "Huntsmen Railgun / RAIL TRACK", default on, read live; bound only in a DLL built with NXF_RAILGUN
        internal static ConfigEntry<bool> RailGimbalOn; // GIMBAL AIM (RailGimbal.cs, brief R10): BepInEx setting "Huntsmen Railgun / GIMBAL AIM", default on, read live; bound only in a DLL built with NXF_RAILGUN
#endif

        // Each Apply is guarded on its own (production Build 1, audit 3.2): a patch step that throws (a game type that changed, a TypeLoad when a method is compiled) is logged and only that feature is off;
        // Awake goes on, so the later patches and the Hades setting are still made and BepInEx does not mark the plugin failed.
        static void Guard(string what, Action apply)
        {
            try { apply(); }
            catch (Exception e) { Log.LogError($"{what}: patch step failed, that feature is off ({e.GetType().Name}: {e.Message})"); }
        }

        // The Harmony id is this DLL's own plugin GUID (nukeops.<aircraft>, one per DLL), so two of our DLLs never share a patch owner; and every feature acts only on the aircraft this DLL ships (NxOwn.cs),
        // so DLLs of two aircraft installed together do not attach anything twice. Other DLLs of ours that BepInEx has already loaded are listed (a second DLL of the SAME aircraft carries the same GUID:
        // BepInEx keeps one and skips the other).
        static void LogOtherNukeOpsDlls()
        {
            try
            {
                var others = new System.Collections.Generic.List<string>();
                foreach (var kv in BepInEx.Bootstrap.Chainloader.PluginInfos)
                    if (kv.Key != Guid && kv.Key.StartsWith("nukeops.", StringComparison.Ordinal)) others.Add(kv.Key + " " + kv.Value.Metadata.Version);
                if (others.Count > 0) Log.LogInfo($"Other Nuke Ops DLLs loaded before this one: {string.Join(", ", others)}; each acts only on its own aircraft (this one: '{NxOwn.Key}')");
            }
            catch (Exception e) { Log.LogWarning("Other Nuke Ops DLLs could not be listed: " + e.Message); }
        }

        void Awake()
        {
            Log = Logger;
            if (NxOwn.Key == "huntsmen") gameObject.AddComponent<ColdFrontLoadout>();
            var names = typeof(Plugin).Assembly.GetManifestResourceNames();
            Log.LogInfo($"{PluginIds.Title} {typeof(Plugin).Assembly.GetName().Version} loaded (plugin {Guid} {PluginVersion}, acts on the aircraft '{NxOwn.Key}'); embedded bundles: {string.Join(", ", names)}");
            LogOtherNukeOpsDlls();
            gameObject.AddComponent<WarmUp>();
            var harmony = new HarmonyLib.Harmony(Guid);
            Guard("Quick switches and host settings", () => Modes.Bind(Config));
#if NXF_HUNTSMEN_WEAPONS && NXF_ARGUS
            if (NxOwn.Key == "huntsmen") Guard("Cold Front audio", () => ColdFrontAudio.Apply(harmony));
#endif
#if NXF_ARGUS
            if (NxOwn.Key == "huntsmen") Guard("Huntsman HUD placement", () => HuntsmanPhysicalHud.Apply(harmony));
            if (NxOwn.Key == "huntsmen") Guard("Huntsman HMD look", () => ArgusHmdLook.Apply(harmony, Config));
            if (NxOwn.Key == "huntsmen")
            {
                Guard("Archangel IR migration", () => Systems056.InstallIR(harmony));
                Guard("Flight recorder", () =>
                {
                    // Ten lines a second, about 15 MB an hour: for testing, not for every player.
                    if (Config.Bind("Testing", "Flight recorder", false,
                        "Writes the flight controls and every missile of yours to the BepInEx log, ten times a second. For test flights. Applies from the next start of the game.").Value)
                        Systems056.InstallDiagnostics(harmony);
                });
            }
#if NXF_ECHO
            if (NxOwn.Key == "huntsmen") Guard("ECHO", () => {
                var tow = Config.Bind(EchoDecoy.Section,EchoDecoy.Key,true,EchoDecoy.Description);
                EchoDecoy.ManualKey=Config.Bind(EchoDecoy.Section,"Deploy towed decoy",UnityEngine.KeyCode.Insert,
                    "Deploy ECHO. To cut the tow, hold Shift and press this key, or press the countermeasure button with TOW selected. Works with automatic deployment off. None disables the key.");
                EchoDecoy.Setting = Modes.Automation(tow, "echo");
                EchoDecoy.SetEnabled(tow.Value);
                tow.SettingChanged += (_, e) => EchoDecoy.SetEnabled(tow.Value);
                Modes.Changed += () => EchoDecoy.SetEnabled(tow.Value);
                EchoDecoy.Apply(harmony);
            });
#endif
            Guard("ARGUS", () => TalosBus.Configure(Config));
            if (NxOwn.Key == "huntsmen") Guard("TALOS physical markers", () => TalosIsolation.ApplyPhysical(harmony));
            Guard("TALOS isolation", () => TalosIsolation.Apply(harmony));
            Guard("ARGUS splash cue", () => TalosIsolation.ApplyKillCue(harmony));
            Guard("TALOS warning bearings", () => TalosIsolation.ApplyWarningBearings(harmony));
#endif
            Guard("Sensor skin", () => SensorSkin.Apply(harmony, Config));   // Huntsman passive sensing (SensorSkin.cs)
            Guard("LEVCON schedule", () => LevconSchedulePatch.Apply(harmony));
            Guard("Slat schedule", () => SlatSchedulePatch.Apply(harmony));
            if (NxOwn.Key == "huntsmen") Guard("Graphics", () => HuntsmanGraphics.Apply(harmony, Config));     // what is drawn, by what can be seen (HuntsmanGraphics.cs)
            if (NxOwn.Key == "huntsmen") Guard("Exhaust mix", () => HuntsmanExhaust.Configure(Config));
            Guard("Exhaust plume", () => ExhaustPlumePatch.Apply(harmony));            // NX afterburner flame length follows the afterburner amount (ExhaustPlume.cs)
#if NXF_ARGUS
            Guard("Startup checks setting", () => StartupChecks = Config.Bind(HuntsmenRadarMap.Section, "Startup checks", true,
                "Play the cockpit startup checks, with control surfaces and laser moving, when you take a Huntsman on the ground. Applies from your next aircraft."));
            Guard("Boot game setting", () => RunEveryStart = Config.Bind(HuntsmenRadarMap.Section, "Reactor run on every start", false,
                "The startup checks rarely (1 in 100) turn into Reactor Run, a short 3D game played with the stick. Tick to get it every time."));
#endif
            Guard("Cockpit screens", () =>
            {
                CustomRadarScreen = Config.Bind(HuntsmenRadarMap.Section, HuntsmenRadarMap.Key, HuntsmenRadarMap.Default, HuntsmenRadarMap.Description);
                CustomRadarScreen.SettingChanged += (s, e) => HuntsmenRadarMap.OnSettingChanged();
                Modes.Changed += HuntsmenRadarMap.OnSettingChanged;
                CockpitScreensPatch.Apply(harmony);          // NX tac screen: fuel tank view and alert text (CockpitScreens.cs)
            });
            Guard("Cockpit emission", () => CockpitEmissionPatch.Apply(harmony));         // NX cockpit legends and lenses glow at night (CockpitEmission.cs)
            Guard("Fin fold", () => FinFoldPatch.Apply(harmony));                 // Huntsmen folding tails: stand up below Mach 0.88, fold above 0.90, rudders locked while folded (FinFold.cs; no-op without FIN_Fold_*)
            Guard("Split flap", () => SplitFlapPatch.Apply(harmony));              // Huntsmen split outer elevons: yaw only with the fins folded, airbrake at idle (SplitFlap.cs; no-op without SPLITCFG_g1)
            Guard("Beacon strobe", () => BeaconStrobePatch.Apply(harmony));            // Huntsmen anti-collision beacons flash (BeaconStrobe.cs; no-op without NX_SensorDeck_Beacon_L and _R)
            if (NxOwn.Key == "huntsmen") Guard("DIRCM housing", () => DazzlerSkin.Install(harmony));
            Guard("Sensor glass", () => SensorGlassPatch.Apply(harmony));              // Huntsmen EOTS / DAS panes shift colour with the view angle (SensorGlass.cs; no-op without SGLASS_ markers)
            Guard("Gear lever", () => GearLeverPatch.Apply(harmony));               // Huntsmen D19 cockpit gear lever follows the landing-gear state (GearLever.cs; no-op without PIVOT_GearLever)
            Guard("Nose steer collar", () => NoseSteerCollarPatch.Apply(harmony));   // Huntsmen: the nose torque links' collar turns with the nose wheel steering (NoseSteerCollar.cs; no-op without GEAR_Nose_SteerCollar)
            Guard("Gear drop", () => GearDropPatch.Apply(harmony));                 // Huntsmen: a main leg breaks off when the engine part that carries it detaches (GearDrop.cs; no-op without GEARDROP.* markers)
            Guard("Gear retract shrink", () => GearRetractShrinkPatch.Apply(harmony)); // Huntsmen: longer gear compresses early in retraction to fit existing wells (GearRetractShrink.cs; no-op without GEARSHRINK.* markers)
            Guard("Collider guard", () => ColliderGuardPatch.Apply(harmony));           // Huntsmen: own part colliders that sit 10 mm apart stop colliding (spark effect; ColliderGuard.cs; no-op without FIN_Fold_L)
            Guard("Release sequence", () => ReleaseSequencePatch.Apply(harmony));         // Huntsmen: bay-carried stores wait for their door and get an ejector, per mount (ReleaseSequence.cs; no-op without RELEASE.* markers)
            Guard("Bay interlock", () => BayInterlockPatch.Apply(harmony));            // Huntsmen: listed bay doors (and the stores behind them) stay shut while the gear is not locked up (BayInterlock.cs; no-op without BAYLOCK_* markers)
            Guard("Packed stores", () => PackStores.Apply(harmony));
            Guard("Huntsman host limits", () => HostLimits.Apply(Config, harmony));                   // Huntsmen: bay options packed with single stores of the Aryx Weapon Pack, built at load from the pack's own store child, only when the pack is installed (PackStores.cs; no-op without PACKST.* markers)
            Guard("Aft-CG limit", () => AftLimitPatch.Apply(harmony));                // Huntsmen: aft-CG limit as a budget on the merged loadout menu and the server's vetting (AftLimit.cs; no-op without AFTLIM.* markers)
            Guard("Blast deflectors", () => BlastDeflector.Apply(harmony));             // Huntsmen: the Aryx carriers raise their jet blast deflectors for it (BlastDeflector.cs; no-op without that mod)
            Guard("Tail hook trim", () => TailHookTrim.Apply(harmony));                 // Huntsmen: the stock hook's deployed angle from the aircraft's TAILHOOK_a<deg> marker, on that hook only (TailHookTrim.cs; no-op without the marker)
#if NXF_HOOKCOVER
            Guard("Tail hook own ray", () => TailHookOwnRay.Apply(harmony));               // Huntsmen tail hook: its ray skips the aircraft's own colliders (TailHookOwnRay.cs; only a hook that TailHookTrim registered)
            Guard("Tail hook cover", () => TailHookCover.Apply(harmony));                // tail-hook cover door follows the stock hook (opens first, arm waits, closes after it is stowed; TailHookCover.cs; no-op without BAY_TailHook_Door*); built only with NXF_HOOKCOVER
#endif
            Guard("Laser power", () => LaserPower.Apply(harmony));                  // Huntsmen: the lasers get the charge limit the game of 2026-12-21 needs, or they do no damage (LaserPower.cs)
            Guard("Laser turret", () => LaserTurret.Apply(harmony));                  // Huntsmen: the belly laser turret's head follows the Laser's aim point through LASER_TurretYaw / LASER_TurretPitch (LaserTurret.cs; no-op without those pivots)
            Guard("Side radar", () => SideRadarPatch.Apply(harmony));                 // Huntsmen: side-looking radars keep the main radar as Aircraft.radar and follow its on / off (SideRadar.cs; no-op without SIDERADAR_ objects)
            Guard("FCS shaper", () => FcsShaperPatch.Apply(harmony));              // Huntsmen: pitch input shaper around the stock flight-control filter (push scale, onset, alpha limit, feedforward; FcsShaper.cs; no-op without an FCSCFG_ marker)
#if NXF_HADES
            Guard("Hades setting", () =>
            {
                HadesAuto = Config.Bind(HadesDefence.Section, HadesDefence.Key, true, HadesDefence.Description);
                Modes.Automation(HadesAuto, "hades");
                Modes.Changed += HadesDefence.OnSettingChanged;
                HadesAuto.SettingChanged += (s, e) => HadesDefence.OnSettingChanged();
            });
            Guard("Pulse laser setting", () => LaserPulse.BindFar(Config));
            Guard("Hades", () => HadesDefence.Apply(harmony));                 // Hades Missiles Defence, the laser engages missiles fired at this aircraft (HadesDefence.cs; no-op without the NXHADES marker); setting and patches only with NXF_HADES
#endif
#if NXF_HUNTSMEN_WEAPONS
            Guard("Loading pictures", () => LoadingPictures.Apply(harmony));
            Guard("Salvo locks", () => SalvoLocks.Apply(harmony));             // a salvo keeps its own copy of the pilot's locks, every launch logged (SalvoLocks.cs)
            Guard("Sea Wraith settings", () => HuntsmenWeapons.BindSeaWraith(Config));
            Guard("Huntsmen weapons", () => HuntsmenWeapons.Apply(harmony));   // Huntsman bespoke weapons (Longspear dual-mode Mach-6, Hive+12 Darts dispenser, Dart fin swap, Shrike II 2-stage separation); built only with NXF_HUNTSMEN_WEAPONS
            Guard("Helios watch", () => gameObject.AddComponent<HeliosWatch>());
            Guard("Dart II setting", () => global::Kestrel.Bind(Config));
            Guard("M92 Kestrel pod", () => { global::Kestrel.Logger = Logger; gameObject.AddComponent<global::Kestrel>(); });   // adds itself to the whole bay once the game's weapon list is up
#endif
#if NXF_RAILGUN
            Guard("Railgun pod", () => RailgunPod.Apply(harmony));             // Huntsmen Keel Railgun: pod deploys while selected (gear up), fires only out, draws the capacitor per shot (RailgunPod.cs; no-op without a RAILPOD_ marker); built only with NXF_RAILGUN
            Guard("RAIL TRACK setting", () => RailTrackOn = Modes.Shared(Config.Bind(RailTrack.Section, RailTrack.Key, true, RailTrack.Description), "railtrack"));    // brief R6: default on, read live; off = every round a plain gun round (stage 1)
            Guard("RAIL TRACK", () => RailTrack.Apply(harmony));                // Huntsmen railgun stage 2: Lance / Halo lock-and-hold, steering of the stock round, HUD words (RailTrack.cs; no-op without a RAILTRK_ marker)
            Guard("GIMBAL AIM setting", () => RailGimbalOn = Modes.Shared(Config.Bind(RailGimbal.Section, RailGimbal.Key, true, RailGimbal.Description), "gimbal"));  // brief R10: default on, read live; off = rails straight ahead (no patch: RailgunPod attaches the driver)
            // RAILGUN-PRESENT-HOOKS
            Guard("AIM HUD", () => RailHud.Apply(harmony, Config));            // P2 worker A: the railgun's own aim symbology on the HUD + the RailCues surface (RailHud.cs; setting 'Huntsmen Railgun / AIM HUD', default on; no RAILHUD| marker = stock HUD only)
            Guard("POD SOUNDS setting", () => RailAudio.Setup(Config));         // brief P2 (RailAudio.cs): BepInEx "Huntsmen Railgun / POD SOUNDS", default on, read live; off = the pod is silent
#endif
            if (NxOwn.Key == "huntsmen") Guard("Names", () => Names.Apply(harmony));
            if (NxOwn.Key == "huntsmen") Guard("DIRCM for joined players", HostDefence.Start);
            if (NxOwn.Key == "huntsmen") Guard("AI missile pairs", () => AiSalvo.Apply(harmony));
            if (NxOwn.Key == "huntsmen") Guard("Workshop tag", WorkshopTags.Start);
            Guard("Config menu groups", () => MenuLayout.Apply(Config));
        }
    }
}

