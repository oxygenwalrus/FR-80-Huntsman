using System;
using System.Collections.Generic;
using System.Globalization;
using HarmonyLib;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace NukeOps.NX
{
    // Hades Missiles Defence (r12a, the director 2026-11-15: "add another element to the laser system, that it can automatically target and engage missiles that are fired at the
    // huntsman, this is only to effect missiles it does not engage other targets automatically. This need to be a setting in he mod manager that can be disabled (default on),
    // the laser system will be called the hades missiles defence as well").
    //
    // Only on an aircraft whose bundle carries the builder's marker NXHADES (Editor/NukeOpsHadesDefence.cs from Data/nx_hades_<airframe>.json): nx, taipan, vanilla aircraft and a
    // Huntsmen built without the file never get a driver, and every patch below returns at its first line for them. Every number and the player-visible strings are the marker's.
    //
    // The game's own rules, reused (no second targeting or weapon system):
    //   which missiles  = Aircraft.GetMissileWarningSystem().knownMissiles (the game's warning list for this aircraft; a missile joins it when its seeker locks this aircraft
    //                     and the aircraft can see it or knows it) AND, re-checked every time, Missile.targetID == this aircraft's persistentID and not disabled: the test of the
    //                     vanilla point-defence turret (Turret.AssessTargetPriority with onlyDefensive, the MBT1 tank's laser). Nothing else is ever a candidate.
    //   the shot        = the laser's own WeaponStation: Aircraft.SetStationTargets(laser station, missile) (the server echoes it to every client, as for a pilot's lock), then
    //                     WeaponStation.Fire every fixed step while engaged (the trigger's own call: weapon safety, Laser.Fire, the networked firing state). The game's Laser then
    //                     steers inside its maxAngle, needs < 1 degree of aim error, draws its power from the aircraft's PowerSupply and does damage on the server only.
    //                     So the automatic mode cannot fire for free, further or wider than the pilot's trigger.
    //   limits          = HadesRules.InLimits (range, cone off the nose, the turret head's yaw / pitch box, line of sight with the vanilla turret's margin), capacitor charge to start
    //                     and to hold, the pod fully out (LaserTurretDriver.PodOut), weapon safety (gear up, not on the ground), WeaponStation.Ready.
    //   choice          = HadesRules.Choose: shortest time to go, kept unless another is shorter by the switch margin.
    //   the pilot first = the laser is the pilot's while it is the selected weapon AND (his target list is not empty OR he pulled the trigger in the last `yield` seconds): then the
    //                     automatic mode lets go at once and sends nothing. With the laser selected and nothing locked it may engage; a pilot's lock overrides it at once.
    //   pod             = auto_deploy 1 (DEC-0288 a): a held deploy request (LaserTurretDriver.SetDeployRequest) while a missile is in limits; 0 (DEC-0288 b): engages only while the
    //                     laser is the selected weapon (the pod is out because it is selected).
    // Runs only where the aircraft is simulated (Unit.LocalSim: the owner's machine, or the server for an AI). Other machines run nothing of it: they see the beam through the
    // game's own firing state and target echo. The switch (Plugin.HadesAuto, BepInEx config) is read live: off = every driver disabled (no fixed update), patches return at once.
    static class HadesDefence
    {
        // The BepInEx setting's identity (section, key) is a settings key, like a JsonKey: it must not change with a spelling change of the name, or players lose their choice.
        // tools/nxs/hades_gate.py checks the section against the data file's name.
        // On by default again (2026-12-28). A new key: the "off" that every config file holds for the old "Automatic missile defence" was only its default.
        internal const string Section = "Hades Missiles Defence", Key = "Automatic belly laser";
        internal const string Description = "The belly laser automatically engages missiles fired at this aircraft (missiles only, never other targets). Manual use of the laser is unchanged. Online only if the host allows automation. Untick to turn the automatic mode off; takes effect at once.";
        internal const string MarkerName = "NXHADES";

        internal static readonly Dictionary<Aircraft, HadesDefenceDriver> ByAircraft = new Dictionary<Aircraft, HadesDefenceDriver>();
        internal static readonly Dictionary<WeaponManager, HadesDefenceDriver> ByManager = new Dictionary<WeaponManager, HadesDefenceDriver>();
        static AccessTools.FieldRef<WeaponIndicator, Aircraft> indAircraft;
        static AccessTools.FieldRef<WeaponStatus, TextMeshProUGUI> statusName;
        static bool nameBroken;

        // The game's own notion of a session with other players: GameManager.gameState == GameState.Multiplayer (a client that joined, a hosted lobby, a dedicated server). A solo mission
        // also runs a host (SocketType.Offline) but with GameState.SinglePlayer, so it is never "multiplayer". A static property read: no reflection, no allocation.
        internal static bool Multiplayer => GameManager.gameState == GameState.Multiplayer;

        // the rule (HadesRules.AutoAllowed): the setting, and in multiplayer only with the host's permission. Without the feature the setting is null: nothing applies anyway.
        internal static bool On => HadesRules.AutoAllowed(Plugin.HadesAuto == null ? !Modes.Vanilla : Modes.Read(Plugin.HadesAuto), Modes.MpBlocked);

        // Aircraft.SetStationTargets(byte, ReadOnlySpan<PersistentID>): the game's span type lives in the game's own mscorlib, which this netstandard plugin cannot name, so a
        // small bridge is emitted ONCE at load (new ReadOnlySpan<PersistentID>(pointer, count) then the call); every later call is a plain delegate call (no reflection per frame)
        internal unsafe delegate void SetTargetsFn(Aircraft aircraft, byte station, PersistentID* ids, int count);
        internal static SetTargetsFn SetStationTargets;

        static unsafe SetTargetsFn MakeSetTargets()
        {
            var mi = AccessTools.Method(typeof(Aircraft), "SetStationTargets");
            var ps = mi != null ? mi.GetParameters() : null;
            if (ps == null || ps.Length != 2 || ps[0].ParameterType != typeof(byte)) return null;
            var spanT = ps[1].ParameterType;
            var ctor = spanT.GetConstructor(new[] { typeof(void*), typeof(int) });
            if (ctor == null) return null;
            var dm = new System.Reflection.Emit.DynamicMethod("HadesSetStationTargets", typeof(void), new[] { typeof(Aircraft), typeof(byte), typeof(PersistentID*), typeof(int) }, typeof(HadesDefence).Module, true);
            var il = dm.GetILGenerator();
            il.Emit(System.Reflection.Emit.OpCodes.Ldarg_0);
            il.Emit(System.Reflection.Emit.OpCodes.Ldarg_1);
            il.Emit(System.Reflection.Emit.OpCodes.Ldarg_2);
            il.Emit(System.Reflection.Emit.OpCodes.Ldarg_3);
            il.Emit(System.Reflection.Emit.OpCodes.Newobj, ctor);
            il.Emit(System.Reflection.Emit.OpCodes.Callvirt, mi);
            il.Emit(System.Reflection.Emit.OpCodes.Ret);
            return (SetTargetsFn)dm.CreateDelegate(typeof(SetTargetsFn));
        }

        internal static void Apply(Harmony harmony)
        {
            try { SetStationTargets = MakeSetTargets(); } catch (Exception e) { Plugin.Log.LogWarning("Hades: " + e.Message); }
            if (SetStationTargets == null) { Plugin.Log.LogWarning("Hades: Aircraft.SetStationTargets(byte, ReadOnlySpan<PersistentID>) not found; no automatic missile defence (the name display still applies)"); }
            try { GameManager.OnGameStateChanged.AddListener(OnSettingChanged); }       // a session starts, is joined or ends: every driver re-reads the rule (a driver also reads it when it spawns)
            catch (Exception e) { Plugin.Log.LogWarning("Hades: game state event not found (a session change is seen at the next setting change or spawn only): " + e.Message); }
            var awake = AccessTools.Method(typeof(Aircraft), "Awake");
            if (awake == null) { Plugin.Log.LogWarning("Hades: Aircraft.Awake not found; no automatic missile defence"); return; }
            harmony.Patch(awake, postfix: new HarmonyMethod(typeof(HadesDefence), nameof(AfterAwake)));
            var fire = AccessTools.Method(typeof(WeaponManager), "Fire");
            if (fire != null) harmony.Patch(fire, prefix: new HarmonyMethod(typeof(HadesDefence), nameof(BeforePilotFire)));
            else Plugin.Log.LogWarning("Hades: WeaponManager.Fire not found; a pilot's trigger on the laser without a lock is not seen (his lock still is)");
            try
            {
                indAircraft = AccessTools.FieldRefAccess<WeaponIndicator, Aircraft>("aircraft");
                statusName = AccessTools.FieldRefAccess<WeaponStatus, TextMeshProUGUI>("nameText");
                harmony.Patch(AccessTools.Method(typeof(WeaponIndicator), "Refresh"), prefix: new HarmonyMethod(typeof(HadesDefence), nameof(BeforeIndicator)),
                              finalizer: new HarmonyMethod(typeof(HadesDefence), nameof(AfterIndicatorAlways)));
                harmony.Patch(AccessTools.Method(typeof(WeaponStatus), "UpdateDisplay", new[] { typeof(WeaponStation) }), postfix: new HarmonyMethod(typeof(HadesDefence), nameof(AfterStatus)));
                harmony.Patch(AccessTools.Method(typeof(RadialMenuAction), "SetWeapon"), postfix: new HarmonyMethod(typeof(HadesDefence), nameof(AfterRadial)));
            }
            catch (Exception e) { nameBroken = true; Plugin.Log.LogWarning("Hades: weapon name display not patched (the game shows the stock laser name): " + e.Message); }
        }

        internal static void OnSettingChanged()
        {
            bool on = On;
            foreach (var d in ByAircraft.Values)
                try { if (d != null) d.SetSwitch(on); } catch (Exception e) { Plugin.Log.LogError("Hades: switch change failed on one aircraft: " + e.Message); }
            Plugin.Log.LogInfo("Hades: automatic missile defence " + (on ? "on" : "off") + (Multiplayer ? " (multiplayer session)" : ""));
        }

        static void AfterAwake(object __instance)
        {
            try
            {
                var ac = __instance as Aircraft;
                if (ac == null || !NxOwn.Is(ac)) return;
                Transform marker = null;
                for (int i = 0; i < ac.transform.childCount; i++) { var c = ac.transform.GetChild(i); if (c.name == MarkerName) { marker = c; break; } }
                if (marker == null || ac.GetComponent<HadesDefenceDriver>() != null) return;          // nx, vanilla aircraft, a Huntsmen without the data: unchanged
                var p = new Dictionary<string, string>();
                for (int i = 0; i < marker.childCount; i++)
                {
                    string n = marker.GetChild(i).name; int eq = n.IndexOf('=');
                    if (eq > 0) p[n.Substring(0, eq)] = n.Substring(eq + 1);
                }
                var cfg = HadesConfig.Parse(p, out string why);
                if (cfg == null) { Plugin.Log.LogWarning($"Hades on {ac.name}: marker not usable ({why}); no automatic missile defence"); return; }
                var d = ac.gameObject.AddComponent<HadesDefenceDriver>();
                d.Init(ac, cfg);
            }
            catch (Exception e) { Plugin.Log.LogError("Hades attach failed: " + e); }
        }

        // the pilot's trigger (WeaponManager.Fire is the trigger's call; the automatic mode calls WeaponStation.Fire directly, so this sees the pilot only)
        static void BeforePilotFire(WeaponManager __instance)
        {
            if (ByManager.Count == 0 || !On) return;
            try { if (ByManager.TryGetValue(__instance, out var d) && d != null) d.NotePilotFire(); }
            catch (Exception e) { ByManager.Clear(); Plugin.Log.LogError("Hades: trigger watch failed (a trigger without a lock is no longer seen): " + e.Message); }
        }

        static bool IsLaser(WeaponStation st)
        {
            var ws = st != null ? st.Weapons : null;
            if (ws == null) return false;
            for (int i = 0; i < ws.Count; i++) if (ws[i] is Laser) return true;
            return false;
        }

        internal static HadesDefenceDriver LocalPlayerDriver()
        {
            if (ByAircraft.Count == 0) return null;
            var hud = SceneSingleton<CombatHUD>.i;
            var ac = hud != null ? hud.aircraft : null;
            return ac != null && ByAircraft.TryGetValue(ac, out var d) ? d : null;
        }

        // the HUD weapon name (stock: WeaponInfo.shortName, which Refresh compares with its text on every call): for the length of this one Refresh of an aircraft with the
        // marker, the selected laser station's WeaponInfo answers the system's name and the finalizer puts the stock value back at once (the WeaponInfo asset is shared with
        // the Medusa; nothing else runs between the two on the main thread). The game itself then sets the text once and finds it equal afterwards: no per-frame rewrite.
        static void BeforeIndicator(WeaponIndicator __instance, out WeaponInfo __state)
        {
            __state = null;
            if (ByAircraft.Count == 0 || nameBroken) return;
            try
            {
                var ac = indAircraft(__instance);
                if (ac == null || !ByAircraft.TryGetValue(ac, out var d) || d == null) return;
                var st = ac.weaponManager != null ? ac.weaponManager.currentWeaponStation : null;
                if (st == null || st.WeaponInfo == null || !IsHades(st)) return;
                stockShort = st.WeaponInfo.shortName;
                st.WeaponInfo.shortName = d.Cfg.hud;
                __state = st.WeaponInfo;
            }
            catch (Exception e) { nameBroken = true; Plugin.Log.LogWarning("Hades: HUD name failed (stock name from now on): " + e.Message); }
        }

        static Exception AfterIndicatorAlways(WeaponInfo __state, Exception __exception)
        {
            if (__state != null) __state.shortName = stockShort;
            return __exception;
        }

        static string stockShort;

        // the weapon panel name (stock: WeaponInfo.weaponName)
        static void AfterStatus(WeaponStatus __instance, WeaponStation weaponStation)
        {
            if (ByAircraft.Count == 0 || nameBroken || weaponStation == null) return;
            try
            {
                var d = LocalPlayerDriver();
                if (d == null || !IsHades(weaponStation)) return;
                var t = statusName(__instance);
                if (t != null && t.text != d.Cfg.name) t.text = d.Cfg.name;
            }
            catch (Exception e) { nameBroken = true; Plugin.Log.LogWarning("Hades: weapon panel name failed (stock name from now on): " + e.Message); }
        }

        // the weapon radial menu entry (stock: WeaponInfo.weaponName)
        static void AfterRadial(RadialMenuAction __instance, int number)
        {
            if (ByAircraft.Count == 0 || nameBroken) return;
            try
            {
                var d = LocalPlayerDriver();
                var stns = d != null ? d.Aircraft.weaponStations : null;
                if (stns == null || number < 0 || number >= stns.Count || !IsHades(stns[number])) return;
                __instance.DisplayName = d.Cfg.name;
            }
            catch (Exception e) { nameBroken = true; Plugin.Log.LogWarning("Hades: radial menu name failed (stock name from now on): " + e.Message); }
        }

        internal static bool StationIsLaser(WeaponStation st) => IsLaser(st);

        static bool IsHades(WeaponStation st) => IsLaser(st) && !IsPulse(st) && (st.WeaponInfo == null || st.WeaponInfo.name.IndexOf("medusa", StringComparison.OrdinalIgnoreCase) < 0);

        // the second laser of the mount (LaserPulse.cs): its own station, its own name; the defence never fires it
        internal static bool IsPulse(WeaponStation st) => st != null && st.WeaponInfo != null && st.WeaponInfo.name.IndexOf("_pulse", StringComparison.OrdinalIgnoreCase) >= 0;
    }

    // the marker's values (the builder writes them from the data file; tools/nxs/hades_gate.py checks them against it)
    sealed class HadesConfig
    {
        public string name, hud, label, engage, report;
        public bool autoDeploy;
        public HadesLimits limits;
        public float lockTime, assess, startCharge, holdCharge, pilotYield, resend, losMargin, stowAfter, shown, reportS, resendTries;

        static readonly string[] Keys = { "name", "hud", "label", "engage", "report", "auto_deploy", "range", "off_nose", "yaw", "up", "down", "switch", "lock", "assess", "start_charge", "hold_charge", "yield", "resend", "los_margin", "stow_after", "shown", "report_s", "resend_tries" };

        internal static HadesConfig Parse(Dictionary<string, string> p, out string why)
        {
            foreach (var k in Keys) if (!p.ContainsKey(k)) { why = "no " + k; return null; }
            float F(string k) => float.Parse(p[k], NumberStyles.Float, CultureInfo.InvariantCulture);
            try
            {
                var c = new HadesConfig
                {
                    name = p["name"], hud = p["hud"], label = p["label"], engage = p["engage"], report = p["report"], autoDeploy = p["auto_deploy"] == "1",
                    limits = new HadesLimits { maxRange = F("range"), maxOffNose = F("off_nose"), maxYaw = F("yaw"), maxUp = F("up"), maxDown = F("down"), switchMargin = F("switch") },
                    lockTime = F("lock"), assess = F("assess"), startCharge = F("start_charge"), holdCharge = F("hold_charge"), pilotYield = F("yield"), resend = F("resend"), losMargin = F("los_margin"), stowAfter = F("stow_after"), shown = F("shown"), reportS = F("report_s"), resendTries = F("resend_tries"),
                };
                if (p["auto_deploy"] != "0" && p["auto_deploy"] != "1") { why = "auto_deploy is " + p["auto_deploy"]; return null; }
                foreach (var k in Keys)
                    if (k != "name" && k != "hud" && k != "label" && k != "engage" && k != "report" && k != "auto_deploy" && !(F(k) >= 0f)) { why = k + " is negative or not a number"; return null; }
                if (string.IsNullOrEmpty(c.name) || c.limits.maxRange <= 0f || c.assess <= 0f || c.resend <= 0f || c.shown <= 0f || c.holdCharge > c.startCharge || c.resendTries < 1f)
                { why = "a value is out of range"; return null; }
                why = null;
                return c;
            }
            catch (FormatException e) { why = e.Message; return null; }
        }
    }

    public sealed class HadesDefenceDriver : MonoBehaviour
    {
        const int MaxCandidates = 32;                     // buffer size only (allocated once); missiles past it in the warning list wait for the next assessment
        internal Aircraft Aircraft;
        internal HadesConfig Cfg;
        WeaponManager wm;
        LaserTurretDriver pod;
        readonly HadesCandidate[] buf = new HadesCandidate[MaxCandidates];
        readonly Missile[] bufMissile = new Missile[MaxCandidates];
        Missile target;
        float nextAssess, nextSend, lockSince = -1f, pilotFire = -100f, lastShot = -100f, lastThreat = -100f;
        bool sentTarget, deployHeld, broken;
        int sends;
        Aircraft key; WeaponManager keyWm;                // the dictionary keys, kept apart from Unity's null check for OnDestroy

        internal bool Engaging => target != null && Time.timeSinceLevelLoad - lastShot < Cfg.shown;
        bool inShot;
        internal bool Shooting => inShot || Engaging;       // the beam the laser is firing now is the defence's (steady), not a pilot's pulse (LaserPulse.cs)

#if NXF_ARGUS
        internal Missile EngagedMissile => Engaging ? target : null;
        /// <summary>False: the laser would not fire by itself at all. capReady: it could start now.</summary>
        internal bool ReadTelemetry(out Transform mount, out bool capReady)
        {
            var hold = ReadHold(out mount);
            capReady = hold == LaserHold.None;
            return capReady || hold == LaserHold.Charging || hold == LaserHold.Pulse;
        }

        /// <summary>What keeps the laser from firing by itself now: the same gates Tick applies before it engages, in its order.
        /// Shown to the pilot, so a laser that stays quiet says why.</summary>
        internal LaserHold ReadHold(out Transform mount)
        {
            mount = null;
            var station = LaserStation();
            var laser = station != null ? LaserOf(station) : null;
            if (laser == null) return LaserHold.NotFitted;
            if (!HadesDefence.On) return LaserHold.Off;
            if (broken || !isActiveAndEnabled) return LaserHold.Failed;
            var ac = Aircraft;
            bool selected = wm != null && HadesDefence.StationIsLaser(wm.currentWeaponStation);
            if (selected && (wm.GetTargetList().Count > 0 || Time.timeSinceLevelLoad - pilotFire < Cfg.pilotYield)) return LaserHold.Pilot;
            if (!selected && !Cfg.autoDeploy) return LaserHold.NotSelected;
            bool podOut = pod == null || pod.PodOut;
            bool gearUp = ac.gearState == LandingGear.GearState.LockedRetracted;
            if (podOut ? station.SafetyIsOn(ac) : !gearUp) return gearUp ? LaserHold.Ground : LaserHold.Gear;
            mount = laser.transform;
#if NXF_HADES
            if (LaserPulse.Recovering(ac)) return LaserHold.Pulse;     // Tick holds off then too
#endif
            var supply = ac.GetPowerSupply();
            return supply != null && supply.GetCharge() >= Cfg.startCharge ? LaserHold.None : LaserHold.Charging;
        }

        internal bool Fitted => LaserStation() != null;             // a laser is in this loadout

#if NXF_HADES
        // for ARGUS: the pause after a pilot's pulse, and whether the pulse laser is still recharging
        internal bool Recovering
        {
            get { return LaserStation() != null && LaserPulse.Recovering(Aircraft); }
        }

        internal bool PulseRecharging(out bool selected)
        {
            selected = wm != null && HadesDefence.IsPulse(wm.currentWeaponStation);
            return LaserStation() != null && LaserPulse.Recharging(Aircraft);
        }
#endif

        internal bool ReadEnvelope(Transform mount, Missile missile, out bool masked)
        {
            Measure(Aircraft.transform, mount, missile, out var candidate);
            var limits = Cfg.limits;
            masked = candidate.distance <= limits.maxRange && candidate.closing > 0f
                && (candidate.offNose > limits.maxOffNose || Math.Abs(candidate.azimuth) > limits.maxYaw
                    || candidate.elevation > limits.maxUp || candidate.elevation < -limits.maxDown);
            return HadesRules.InLimits(candidate, limits);
        }

        /// <summary>For the defence ladder: inside the laser's arc with line of sight, at any range; laserIn = seconds until it
        /// is inside the range (0 inside). Beyond the range the line of sight is not cast: it is checked when it gets there.</summary>
        internal bool ReadArc(Transform mount, Missile missile, out float laserIn)
        {
            Measure(Aircraft.transform, mount, missile, out var candidate);
            var limits = Cfg.limits;
            if (candidate.distance <= limits.maxRange) { laserIn = 0f; return HadesRules.InLimits(candidate, limits); }
            laserIn = candidate.closing > 1f ? (candidate.distance - limits.maxRange) / candidate.closing : float.PositiveInfinity;
            candidate.distance = limits.maxRange;
            candidate.lineOfSight = true;
            return HadesRules.InLimits(candidate, limits);
        }
#endif

        internal void Init(Aircraft ac, HadesConfig cfg)
        {
            Aircraft = ac; Cfg = cfg; wm = ac.weaponManager; key = ac; keyWm = wm;
            HadesDefence.ByAircraft[ac] = this;
            if (wm != null) HadesDefence.ByManager[wm] = this;
            enabled = HadesDefence.On && HadesDefence.SetStationTargets != null;
            var l = cfg.limits;
            Plugin.Log.LogInfo($"Hades on {ac.name}: '{cfg.name}' engages missiles that target this aircraft within {l.maxRange} m, {l.maxOffNose} deg off the nose (yaw {l.maxYaw}, up {l.maxUp}, down {l.maxDown}), "
                               + $"charge {cfg.startCharge:P0} to start / {cfg.holdCharge:P0} to hold, lock {cfg.lockTime} s; pod {(cfg.autoDeploy ? $"deploys on a threat, stows {cfg.stowAfter} s after the last" : "only while the laser is selected")}; switch {(enabled ? "on" : "off")}");
        }

        // the pod driver (LaserTurret.cs) is added by another Aircraft.Awake postfix: look for it once here, after every Awake (null = no pod, the fixed turret: always "out")
        void Start() { pod = Aircraft != null ? Aircraft.GetComponent<LaserTurretDriver>() : null; }

        internal void SetSwitch(bool on)
        {
            if (!on) Release();
            else broken = false;                                    // switching on again gives a driver that failed another chance
            enabled = on && HadesDefence.SetStationTargets != null;
        }

        internal void NotePilotFire()
        {
            if (wm != null && HadesDefence.StationIsLaser(wm.currentWeaponStation)) { pilotFire = Time.timeSinceLevelLoad; lastShot = -100f; }
        }

        WeaponStation LaserStation()
        {
            var stns = Aircraft.weaponStations;
            if (stns == null) return null;
            for (int i = 0; i < stns.Count; i++) if (HadesDefence.StationIsLaser(stns[i]) && !HadesDefence.IsPulse(stns[i])) return stns[i];   // the steady laser
            return null;
        }

        static Laser LaserOf(WeaponStation st)
        {
            var ws = st.Weapons;
            for (int i = 0; i < ws.Count; i++) if (ws[i] is Laser l) return l;
            return null;
        }

        void FixedUpdate()
        {
            if (broken) return;
            try { Tick(); }
            catch (Exception e) { broken = true; try { Release(); } catch (Exception) { } Plugin.Log.LogError("Hades failed (automatic missile defence off for this aircraft): " + e); }
        }

        void Tick()
        {
            var ac = Aircraft;
            if (ac == null || ac.disabled || !ac.LocalSim) { Release(); return; }
            var st = LaserStation();
            if (st == null) { Release(); return; }                                    // no laser in this loadout
            float now = Time.timeSinceLevelLoad;
            bool mine = wm != null && wm.currentWeaponStation == st;                      // the station the defence sends to is the selected one
            bool selected = wm != null && HadesDefence.StationIsLaser(wm.currentWeaponStation);   // either laser: they share the turret
            bool pilotOwns = selected && (wm.GetTargetList().Count > 0 || now - pilotFire < Cfg.pilotYield);
            if (pilotOwns) { Refuse(RPilot, 0f); Drop(); return; }                          // the pilot's laser: send nothing, keep nothing
            if (!selected && !Cfg.autoDeploy) { Refuse(RNotSelected, 0f); Release(); return; }   // DEC-0288 b: only while the laser is selected
            bool podOut = pod == null || pod.PodOut;
            // weapon safety (gear out / on the ground: WeaponStation.SafetyIsOn); a pod still turning out holds the trigger (LaserTurret.BeforeFire), not SafetyIsOn, so until it is out only the gear is asked
            if (podOut ? st.SafetyIsOn(ac) : ac.gearState != LandingGear.GearState.LockedRetracted) { Refuse(ac.gearState != LandingGear.GearState.LockedRetracted ? RGear : RGround, 0f); Release(); return; }
            var laser = LaserOf(st);
            if (laser == null) { Release(); return; }

#if NXF_HADES
            if (LaserPulse.Recovering(ac)) { Refuse(RPulse, 0f); Release(); return; }         // just after a pilot's pulse
#endif

            var ps = ac.GetPowerSupply();
            float charge = ps != null ? ps.GetCharge() : 0f;
            if (now >= nextAssess)
            {
                nextAssess = now + Cfg.assess;
                var before = target;
                Assess(ac.transform, laser.transform, charge);
                if (before != null && target != before) StopBeam(st, laser, now);
            }
            if (target != null && !StillValid(ac.transform, laser.transform, target, charge)) { StopBeam(st, laser, now); target = null; lockSince = -1f; }
            Refuse(chargeBlocked && target == null ? RCharge : 0, charge);                  // hotfix pod_lockout: every refusal is logged once when it starts and once when it ends
            if (target == null)                                                           // no threat in limits
            {
#if NXF_ARGUS
                if (Cfg.autoDeploy && pod != null && Approaching(ac.transform, laser.transform))
                {
                    lastThreat = now;                                                     // coming: get the pod out before it is in range
                    if (!deployHeld) { pod.SetDeployRequest(HadesDefence.MarkerName, true); deployHeld = true; }
                }
#endif
                Release(now - lastThreat < Cfg.stowAfter);                                // stop; the pod stays out stow_after s after the last one
                return;
            }
            lastThreat = now;

            if (Cfg.autoDeploy && pod != null && !deployHeld) { pod.SetDeployRequest(HadesDefence.MarkerName, true); deployHeld = true; }
            if (laser.GetTarget() != target)
            {
                lockSince = -1f;
                if (now >= nextSend)
                {
                    if (sends >= Cfg.resendTries) { Release(); return; }      // the server never echoed it: give up on this missile until an assessment picks one again
                    Send(st, target, mine); nextSend = now + Cfg.resend; sends++;
                }
                return;
            }
            if (!podOut) { lockSince = -1f; return; }
            if (lockSince < 0f) { lockSince = now; sends = 0; }
            if (now - lockSince < Cfg.lockTime || !st.Ready()) return;
            inShot = true;
            try { st.Fire(ac, target); }                                                  // the trigger's own call: safety, Laser.Fire, firing state
            finally { inShot = false; }
            if (now - lastShot >= Cfg.shown) Report();             // a new burst: tell the pilot once
            lastShot = now;
        }

        // the missiles of the game's warning list that target this aircraft, measured; choose by HadesRules
        void Assess(Transform body, Transform mount, float charge)
        {
            var mw = Aircraft.GetMissileWarningSystem();
            var known = mw != null ? mw.knownMissiles : null;
            int n = 0, current = -1;
            if (known != null)
            {
                for (int i = 0; i < known.Count && n < MaxCandidates; i++)
                {
                    var m = known[i];
                    if (!IsThreat(m)) continue;
                    Measure(body, mount, m, out buf[n]);
#if NXF_ARGUS
                    buf[n].softKill = ArgusAutoCm.Beats(Aircraft, m);
#endif
                    bufMissile[n] = m;
                    if (m == target) current = n;
                    n++;
                }
            }
            int pick = HadesRules.Choose(buf, n, current, Cfg.limits);
            Missile next = pick >= 0 ? bufMissile[pick] : null;
            chargeBlocked = next != null && target == null && charge < Cfg.startCharge;
            if (chargeBlocked) next = null;                                                // a new engagement needs the start charge; a running one holds to the hold charge
            if (next != target) { target = next; lockSince = -1f; nextSend = 0f; sends = 0; }
            for (int i = 0; i < n; i++) bufMissile[i] = null;
        }

#if NXF_ARGUS
        bool Approaching(Transform body, Transform mount)
        {
            var known = Aircraft.GetMissileWarningSystem()?.knownMissiles;
            for (int i = 0; known != null && i < known.Count; i++)
            {
                if (!IsThreat(known[i])) continue;
                Measure(body, mount, known[i], out var c);
                if (HadesRules.PreDeploy(c, Cfg.limits)) return true;
            }
            return false;
        }
#endif

        // the vanilla point-defence test (Turret.AssessTargetPriority, onlyDefensive): a missile whose target is this aircraft
        bool IsThreat(Missile m) => m != null && !m.disabled && m.targetID == Aircraft.persistentID;

        bool StillValid(Transform body, Transform mount, Missile m, float charge)
        {
            if (!IsThreat(m) || charge < Cfg.holdCharge) return false;
            Measure(body, mount, m, out var c);
            return HadesRules.InLimits(c, Cfg.limits);
        }

        // distance and closing speed from the laser's mount; the cone off the mount's forward (the frame the game's Laser steers in: maxAngle of its forward) and the yaw / pitch
        // box in the aircraft's frame (the frame of the turret head's limits, LaserTurret.After). The missile's velocity is its nose times its speed (Unit.speed is kept on
        // every machine; a missile simulated elsewhere has no meaningful local rigidbody velocity); the aircraft's own is its rigidbody's (it is simulated here).
        void Measure(Transform body, Transform mount, Missile m, out HadesCandidate c)
        {
#if NXF_ARGUS
            c.softKill = false;
#endif
            Vector3 from = mount.position;
            Vector3 r = m.transform.position - from;
            float dist = r.magnitude;
            Vector3 rv = m.transform.forward * m.speed - (Aircraft.rb != null ? Aircraft.rb.velocity : Vector3.zero);
            c.distance = dist;
            c.closing = dist > 0f ? -Vector3.Dot(r, rv) / dist : 0f;
            c.offNose = Vector3.Angle(Vector3.forward, mount.InverseTransformDirection(r));
            Vector3 local = body.InverseTransformDirection(r);
            c.azimuth = Mathf.Atan2(local.x, local.z) * Mathf.Rad2Deg;
            c.elevation = Mathf.Atan2(local.y, Mathf.Sqrt(local.x * local.x + local.z * local.z)) * Mathf.Rad2Deg;
            // line of sight, stricter than the vanilla turret's 50 m: the game's Laser damages the FIRST collider on its line, so the first thing hit must be the missile itself,
            // or nothing short of its near side (radius + los_margin). The aircraft's own body in the way counts as blocked. Only cast inside the range.
            c.lineOfSight = dist <= Cfg.limits.maxRange
                && (!Physics.Linecast(from, m.transform.position, out var hit, ~(int)PhysicsLayers.ExclusionZonesMask)
                    || hit.transform.IsChildOf(m.transform) || hit.distance >= dist - (m.maxRadius + Cfg.losMargin));
        }

        // the target goes to the laser station the way a pilot's lock does; on the other machines that RPC also replaces the aircraft's target list
        // (Unit.RpcSetStationTargets -> WeaponManager.SetTargetList), so with another station selected the pilot's own list is sent again right after
        unsafe void Send(WeaponStation st, Missile m, bool selected)
        {
            PersistentID one = m != null ? m.persistentID : PersistentID.None;
            HadesDefence.SetStationTargets(Aircraft, st.Number, &one, m != null ? 1 : 0);
            sentTarget = m != null;
            if (!selected && wm != null && wm.currentWeaponStation != null) wm.TargetListChanged();
        }

        // the missile is gone, switched or out of the limits: the game's Laser would go on firing straight ahead for up to 0.2 s (Laser.LateUpdate), the other machines until
        // the firing state drops (Unit.TrackFiringState): stop both now, so nothing on the nose line is hit by a beam meant for a missile
        void StopBeam(WeaponStation st, Laser laser, float now)
        {
            if (now - lastShot >= Cfg.shown) return;                                   // not firing
            laser.enabled = false;                                                      // Laser.FixedUpdate stops here; the next Fire enables it again
            Aircraft.SetFiringState(st.Number, false);
            lastShot = -100f;
        }

        void Report()
        {
            var hud = SceneSingleton<CombatHUD>.i;
            if (hud == null || hud.aircraft != Aircraft) return;
            var rep = SceneSingleton<AircraftActionsReport>.i;
            if (rep != null) rep.ReportText(Cfg.report, Cfg.reportS);
        }

        // Why the automatic mode is not engaging (hotfix pod_lockout: the flight log must show it). One code at a time, written to the log only when it changes (nothing per frame):
        // 0 = nothing holds it, RGear = the gear is not locked up, RGround = the game's ground safety, RNotSelected = the laser is not selected and auto_deploy is 0,
        // RCharge = a missile is in limits but the capacitor is below the start charge.
        // RPilot = the pilot has the laser: it is selected with a target locked, or its trigger was pulled a moment ago.
        const int RGear = 1, RGround = 2, RNotSelected = 3, RCharge = 4, RPulse = 5, RPilot = 6;
        int refusal;
        bool chargeBlocked;

        void Refuse(int code, float charge)
        {
            if (code == refusal) return;
            int was = refusal; refusal = code;
            var ac = Aircraft;
            string gear = ac != null ? ac.gearState.ToString() : "?";
            switch (code)
            {
                case RGear: Plugin.Log.LogInfo($"Hades on {ac.name}: held off, the gear is {gear} (it needs LockedRetracted)"); break;
                case RGround: Plugin.Log.LogInfo($"Hades on {ac.name}: held off, the game's ground safety is on (radar altitude under 0.5 m)"); break;
                case RNotSelected: Plugin.Log.LogInfo($"Hades on {ac.name}: held off, the laser is not selected and the pod does not deploy on a threat"); break;
                case RPulse: Plugin.Log.LogInfo($"Hades on {ac.name}: held off, recovering after a pulse"); break;
                case RPilot: Plugin.Log.LogInfo($"Hades on {ac.name}: held off, the pilot has the laser (selected with a target locked, or just fired)"); break;
                case RCharge: Plugin.Log.LogInfo($"Hades on {ac.name}: a missile is in limits but the charge is {charge:P0}, under the {Cfg.startCharge:P0} needed to start; not engaging"); break;
                default: Plugin.Log.LogInfo($"Hades on {ac.name}: no longer held off (was {(was == RGear ? "gear" : was == RGround ? "ground safety" : was == RNotSelected ? "not selected" : was == RPulse ? "pulse recovery" : was == RPilot ? "the pilot had the laser" : "charge")}); gear {gear}, charge {charge:P0}"); break;
            }
        }

        // stop: clear the laser station's target if this sent it (not when the pilot owns the laser: his lock is already there)
        void Release(bool keepPodOut = false)
        {
            target = null; lockSince = -1f;
            if (!keepPodOut)
            {
                if (deployHeld && pod != null) pod.SetDeployRequest(HadesDefence.MarkerName, false);
                deployHeld = false;
            }
            if (!sentTarget) return;
            sentTarget = false;
            var ac = Aircraft;
            if (ac == null || !ac.LocalSim) return;
            var st = LaserStation();
            if (st == null) return;
            bool selected = wm != null && wm.currentWeaponStation == st;
            if (selected && wm.GetTargetList().Count > 0) return;
            var lz = LaserOf(st);
            if (lz != null) StopBeam(st, lz, Time.timeSinceLevelLoad);                // never leave a live beam without its missile
            Send(st, null, selected);
            sentTarget = false;
        }

        // the pilot took the laser: forget the target. With his lock the station already holds it (send nothing); a trigger without a lock gets the station cleared of the
        // missile this code put there, so his shot is his own (boresight) again
        void Drop()
        {
            bool clear = sentTarget && wm != null && wm.GetTargetList().Count == 0;
            target = null; lockSince = -1f; sentTarget = false;
            if (clear) { var st = LaserStation(); if (st != null) Send(st, null, wm.currentWeaponStation == st); sentTarget = false; lastShot = -100f; }
            if (deployHeld && pod != null) pod.SetDeployRequest(HadesDefence.MarkerName, false);
            deployHeld = false;
        }

        void OnDisable() { if (deployHeld && pod != null) pod.SetDeployRequest(HadesDefence.MarkerName, false); deployHeld = false; }

        void OnDestroy()
        {
            if ((object)key != null) HadesDefence.ByAircraft.Remove(key);
            if ((object)keyWm != null) HadesDefence.ByManager.Remove(keyWm);
        }
    }
}
