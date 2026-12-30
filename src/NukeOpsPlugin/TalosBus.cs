using System;
using BepInEx.Configuration;
using UnityEngine;

namespace NukeOps.NX
{
    public sealed partial class TalosBus : MonoBehaviour
    {
        const string Section = "A.R.G.U.S. & T.A.L.O.S.";
        static ConfigEntry<ArgusMode> mode;
        static ConfigEntry<KeyCode> cycle;
        internal static ConfigEntry<bool> Overlay;
        internal static TalosBus Local { get; private set; }
        Airbase destination;
        float refreshBase;
        bool navFailed;
        float fieldDistance;
        bool changedField;
        internal static bool Suitable(Airbase field, RunwayQuery query)
        {
            if (field == null || field.runways == null || !field.IsSuitable(query)) return false;
            foreach (var runway in field.runways)
                if (runway != null && runway.Landing && runway.Start != null && runway.End != null && runway.IsSuitable(query)) return true;
            return false;
        }
        DamageReport airframe;                  // the damage page's own; null until its first look
        DamageSide engineFailed => airframe != null ? airframe.Engines : DamageSide.None;
        DamageSide wingCritical => airframe != null ? airframe.Wings : DamageSide.None;
        ulong lostParts => airframe != null ? airframe.Lost : 0;
        DamagePulse pulse;
        TextCache routeText;
        AdvisoryTransition damage;
        Aircraft aircraft;
        float next;
        AdvisoryTransition bingo;
        public ArgusState State { get; private set; }
        internal int Reserve { get; private set; }
        internal VisorPhase Phase { get; set; }
        internal bool Defending => Phase == VisorPhase.Defend;

        /// <summary>The aircraft's TalosBus even with ARGUS switched off, so passive RWR bearings keep feeding the cockpit MFDs.</summary>
        internal static TalosBus PassiveFor(Aircraft ac)
        {
            var bus = Local;
            return bus != null && bus.Flies(ac) ? bus : null;
        }

        /// <summary>Shared visibility gate for every visor overlay (cockpit-only by default, hidden on big map and pause).</summary>
        internal static bool VisorAllowed(bool requireCockpit = true)
        {
            if (DynamicMap.mapMaximized || Time.timeScale == 0f) return false;
            if (!requireCockpit || !ArgusOptions.CockpitOnly) return true;
            var cam = SceneSingleton<CameraStateManager>.i;
            return cam == null || cam.currentState == cam.cockpitState;
        }

        /// <summary>Finds a component across the aircraft and any reparented AeroParts in partLookup.</summary>
        internal static T FindPartComponent<T>(Aircraft ac) where T : Component
        {
            if (ac == null) return null;
            var found = ac.GetComponentInChildren<T>(true);
            if (found != null) return found;
            var parts = ac.partLookup;
            for (int i = 0; parts != null && i < parts.Count; i++)
            {
                var p = parts[i];
                if (p == null) continue;
                found = p.GetComponentInChildren<T>(true);
                if (found != null) return found;
            }
            return null;
        }

        /// <summary>Collects unique components across the aircraft and any reparented AeroParts in partLookup.</summary>
        internal static T[] FindPartComponents<T>(Aircraft ac) where T : Component
        {
            if (ac == null) return Array.Empty<T>();
            var list = new System.Collections.Generic.List<T>();
            var seen = new System.Collections.Generic.HashSet<T>();
            void Scan(Component root)
            {
                if (root == null) return;
                foreach (var c in root.GetComponentsInChildren<T>(true))
                    if (c != null && seen.Add(c)) list.Add(c);
            }
            Scan(ac);
            var parts = ac.partLookup;
            for (int i = 0; parts != null && i < parts.Count; i++) Scan(parts[i]);
            return list.ToArray();
        }

        internal static void Configure(ConfigFile config)
        {
            ArgusOptions.Bind(config);
            mode = config.Bind(Section, "Mode", ArgusMode.Full, "Full also shows last-known positions and the open-bay warning. Combat leaves them out. Standby hides the visor. Warnings, sounds and the automatic defences keep working in all three.");
            cycle = config.Bind(Section, "Cycle Mode Key", KeyCode.None, "Cycle Full, Combat and Standby (visor hidden).");
            Overlay = config.Bind(Section, "HMD Overlay", true, "Show ARGUS on the visor. Off only hides it: warnings, sounds and the automatic defences keep working.");
            ArgusVisor.Configure(config);
            ConfigureTactics(config);
            ArgusHmd.StartOverlay();
            ArgusAudio.Start(config);
            ArgusWheel.Start(config);
            ArgusAutoCm.Start(config);
            HuntsmanDircm.Bind(config);
        }

        /// <summary>The visor is drawn. Hiding it never stops the warnings, the defence planner or the automatic defences: only
        /// "Enabled" and the stock-aircraft switch do that. (Up to 0.5.35 Standby quietly switched the defences off as well.)</summary>
        internal static bool VisorOn => Overlay != null && Overlay.Value && mode.Value != ArgusMode.Standby;

        static ArgusMode Running => ArgusRules.Running(ArgusOptions.Enabled, mode.Value);

        static void SwitchVisor(bool on)
        {
            if (on && mode.Value == ArgusMode.Standby) mode.Value = ArgusMode.Full;
            Overlay.Value = on;
        }

        internal static TalosBus Attach(Aircraft ac)
        {
            if (Overlay == null || ac == null || !NxOwn.Is(ac)) return null;
            var existing = ac.GetComponent<TalosBus>();
            if (existing != null) return existing;
            foreach (var t in NxOwn.Scan(ac))
            {
                string name = t.name;
                if (!name.StartsWith("ARGUS|", StringComparison.Ordinal)) continue;
                var settings = ArgusSettings.Read(name.Substring(6));
                if (settings == null) continue;
                var bus = ac.gameObject.AddComponent<TalosBus>();
                bus.aircraft = ac;
                bus.settings = settings;
                bus.Reserve = settings.bingo_kg;
                return bus;
            }
            return null;
        }

        void OnDisable() => Clear();

        internal void ReportDamage(DamageReport report) => airframe = report;

        void Navigate(ref ArgusState state, float now)
        {
            fieldDistance = -1; changedField = false;
            if (state.Mode == ArgusMode.Standby) { destination = null; refreshBase = 0; return; }
            if (navFailed && now < refreshBase) return;
            try
            {
                var hq = aircraft.NetworkHQ;
                if (hq == null) { destination = null; refreshBase = 0; return; }
                var pos = aircraft.transform.position;
                if (now >= refreshBase)
                {
                    refreshBase = now + 1f;
                    var parameters = aircraft.GetAircraftParameters();
                    if (parameters == null) { destination = null; return; }
                    var query = new RunwayQuery {
                        RunwayType = RunwayQueryType.Landing, LandingSpeed = parameters.landingSpeed,
                        TailHook = FindPartComponent<TailHook>(aircraft) != null
                    };
                    var old = destination;
                    if (!state.RtbActive || old == null || !hq.ContainsAirbase(old) || !Suitable(old, query))
                        destination = hq.GetNearestAirbase(pos, query);
                    changedField = old != null && old != destination;
                    navFailed = false;
                }
                if (destination == null || !hq.ContainsAirbase(destination)) return;
                var delta = (destination.center != null ? destination.center : destination.transform).position - pos;
                delta.y = 0;
                fieldDistance = Mathf.Max(1, delta.magnitude);
                if (!state.RtbActive || delta.sqrMagnitude < 1f) return;
                state.RtbDistanceM = delta.magnitude;
                state.RtbHeadingDeg = Mathf.Repeat(Mathf.Atan2(delta.x, delta.z) * Mathf.Rad2Deg, 360f);
                state.HasDestination = true;
            }
            catch (Exception e)
            {
                refreshBase = now + 5; destination = null;
                if (navFailed) return;
                navFailed = true;
                Plugin.Log.LogWarning("ARGUS destination unavailable: " + e);
            }
        }

        // "ARGUS: BINGO - RTB 090/38KM": the RTB banner carries the course and range once a field is known.
        void Route(ref ArgusState state)
        {
            var banner = state.BannerText;
            if (banner == null || !state.RtbActive || !state.HasDestination) return;
            int heading = ArgusRules.Degrees(state.RtbHeadingDeg), km = ArgusRules.Km(state.RtbDistanceM);
            long key = ArgusRules.Key(heading, km);
            if (!routeText.TryGet(banner, key, out var text))
                text = routeText.Store(banner, key, ArgusRules.RouteBanner(banner, heading, km));
            state.BannerText = text;
            state.BannerHead = banner;
        }

        void Clear()
        {
            routeText = default;
            State = new ArgusState { Mode = ArgusMode.Standby };
            ClearTactics();
            ClearTasks();
            ResetFlight(); navFailed = false;
            Sounds = default;
            bingo = default;
            damage = default;
            pulse = default;
            destination = null;
            refreshBase = 0;
            if (Local == this) Local = null;
            next = 0;
        }

        void Update()
        {
            try
            {
                var hud = SceneSingleton<CombatHUD>.i;
                if (aircraft == null || !aircraft.LocalSim || hud == null || hud.aircraft != aircraft
                    || (aircraft.NetworkunitState != Unit.UnitState.Active && aircraft.NetworkunitState != Unit.UnitState.Damaged))
                {
                    if (next != 0) Clear();
                    return;
                }
                Local = this;
                CheckStation();
                bool canInput = !ArgusWheel.ConfigOpen && Time.timeScale > 0f && !HuntsmenRadarMap.TypingInField();
                var key = cycle.Value;
                if (canInput && key != KeyCode.None && Input.GetKeyDown(key)) mode.Value = ArgusRules.Next(mode.Value);
                bool input = canInput && ReadTacticalInput();
                float now = Time.time;
                var current = Running;
                if (!input && now < next && current == State.Mode) return;
                next = now + 0.1f;
                float kg = 0, capacity = 0;
                if (current != ArgusMode.Standby)
                {
                    var tanks = aircraft.GetFuelTanks();
                    for (int i = 0; tanks != null && i < tanks.Count; i++)
                    {
                        var tank = tanks[i];
                        if (tank == null) continue;
                        kg += tank.GetLevel();
                        capacity += tank.GetCapacity();
                    }
                }
                var state = ArgusRules.Fuel(current, kg, capacity, Reserve);
                var loss = pulse.Update(airframe, now);
                ArgusRules.Damage(ref state, airframe?.Banner, loss);
                Home(ref state);
                Navigate(ref state, now);
                Route(ref state);
                bool critical = state.BannerSeverity == ArgusSeverity.Critical;
                EvaluateTactics(ref state);
                State = state;
                if (current != ArgusMode.Standby) Fly(now, kg, capacity, fieldDistance, changedField);
                else if (flightAircraft != null) { ResetFlight(); homeRequested = false; }
                if (damage.Entered(critical, now, 2f))
                    ArgusCues.Emit(new ArgusCue { Id = ArgusCueId.ArgusDamage, Severity = ArgusSeverity.Critical });
                if (bingo.Entered(state.PulseFuelPanel && !critical, now, 6f))
                    ArgusCues.Emit(new ArgusCue { Id = ArgusCueId.ArgusBingo, Severity = ArgusSeverity.Caution });
            }
            catch (Exception e)
            {
                enabled = false;
                Plugin.Log.LogWarning("ARGUS disabled for this aircraft: " + e);
            }
        }
    }
}
