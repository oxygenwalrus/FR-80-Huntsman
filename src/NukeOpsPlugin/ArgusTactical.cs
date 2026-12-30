using System;
using BepInEx.Configuration;
using UnityEngine;

namespace NukeOps.NX
{
    [Serializable]
    internal sealed class ArgusSettings
    {
        public int bingo_kg = 1200, max_hmd_cues = 3;
        public float isolation_cone_deg = 12f, isolation_dim_alpha = 0.15f, isolation_hold_s = 3.5f;
        public float ghost_max_age_s = 18f, hades_burn_margin_s = 1.5f;
        public WeaponMatch[] weapons = Array.Empty<WeaponMatch>();

        [Serializable]
        internal sealed class WeaponMatch
        {
            public string name = "", label = "", target = "";
            public int priority = 0;
            internal TargetClass Classes;
        }

        internal static ArgusSettings Read(string payload)
        {
            if (int.TryParse(payload, out int reserve))
                return reserve > 0 ? new ArgusSettings { bingo_kg = reserve } : null;
            var result = new ArgusSettings();
            JsonUtility.FromJsonOverwrite(payload, result);
            if (result.bingo_kg <= 0 || result.isolation_hold_s <= 0 || result.ghost_max_age_s <= 4
                || result.isolation_cone_deg <= 0 || result.isolation_cone_deg >= 90
                || result.isolation_dim_alpha < 0 || result.isolation_dim_alpha > 1
                || result.max_hmd_cues < 1 || result.max_hmd_cues > 3 || result.hades_burn_margin_s < 0)
                throw new ArgumentException("Invalid ARGUS aircraft settings");
            if (result.weapons != null)
                foreach (var weapon in result.weapons)
                    if (!Enum.TryParse(weapon.target, out weapon.Classes) || string.IsNullOrEmpty(weapon.label)
                        || string.IsNullOrEmpty(weapon.name))
                        throw new ArgumentException("Invalid ARGUS weapon mapping");
            return result;
        }
    }

    internal struct TalosThreat
    {
        internal Unit Unit;
        internal ThreatStage Stage;
        internal Vector3 Position; // Floating-origin independent.
        internal float Distance, Bearing, Score, TimeToGo, EnvelopeRange;
        internal bool Positioned, Observed, HadesMasked, BearingKnown;
        internal bool HadesInReach, HadesLasing;    // a missile: inside the laser's limits with line of sight; the one it is on now
        internal float HadesRoll;                   // HadesMasked: the roll (+ right) that puts it in the arc
        internal float HadesRollFar;                // HadesMasked: the roll at which the arc is left again
        internal int HadesTurn;                     // no roll works but a turn in time does: +1 right, -1 left
        internal bool IsMissile => Unit is Missile;
    }

    internal struct TalosState
    {
        internal int Count;
        internal TalosHadesStatus Hades;
        internal TalosThreat Emitter, Isolated, Masked, Engaged;
        internal float UnmaskRoll, UnmaskFar, NotchLeft, NotchRight, PreferredNotch;
        internal bool Isolation, Manual, Notch;
        internal bool HadesHasIt;           // the radar missile that would be notched is the laser's: keep the nose on it
        internal int Turn;                  // turn this way to bring the laser onto the nearest missile it cannot reach by rolling
        internal RadarPicture Radar;        // what the most urgent radar missile can see
        internal DefenceMove Move;          // the one manoeuvre to fly, its heading, and for hiding the seconds to get there
        internal float MoveHeading, MoveSeconds, RingKm;
        internal RunRules.Answer RunAnswer;
        internal float RunWait, ThreatSeconds;
        internal string Shared;             // a move against several missiles: "  BEATS 2/2" and who has the rest; null for one
        internal bool Hot, ShooterSemiActive;
        internal Unit Shooter;              // who fired the soonest missile, when their launch was seen
        internal int Defeated;              // missiles just beaten
        internal int Missiles; // closing on own-ship
        internal int HadesReach; // inside the laser limits with line of sight
    }

    internal struct ArgusTrack
    {
        internal Unit Unit;
        internal Vector3 Position;
        internal float Alpha, Heading;
        internal bool HasHeading;
    }

    public sealed partial class TalosBus
    {
        struct Warning
        {
            internal Unit Unit;
            internal float Seen, Tracked, Guided, Launched, Radar, Range, DirectionTime, Direction;
        }

        static ConfigEntry<bool> autoIsolation;
        static ConfigEntry<KeyCode> focus, designate;
        internal static ConfigEntry<bool> ReticlePriority;
        readonly Warning[] warnings = new Warning[64];
        readonly TalosThreat[] threats = new TalosThreat[16];
        readonly AdvisoryTransition[] tacticalEdges = new AdvisoryTransition[(int)ArgusCueId.ArgusBayStealthWarn + 1];
        readonly ArgusTrack[] ghosts = new ArgusTrack[2];
        readonly float[] ghostAge = new float[2];
        readonly System.Collections.Generic.Dictionary<PersistentID, float> headings =
            new System.Collections.Generic.Dictionary<PersistentID, float>(256);
        readonly string[] storeLabels = new string[256], storePrompts = new string[256], storeBanners = new string[256];
        readonly WeaponInfo[] storeInfo = new WeaponInfo[256];
        ArgusSettings settings;
        IsolationHold isolation;
        TextCache emitterText, saturatedText;
        float headingsReset;
        const string IsolatedHead = ArgusRules.Talos + ArgusRules.EmitterIsolated, SaturatedHead = ArgusRules.Talos + ArgusRules.HadesSaturated,
            MaskedLeft = ArgusRules.Talos + ArgusRules.HadesMaskedLeft, MaskedRight = ArgusRules.Talos + ArgusRules.HadesMaskedRight,
            BaysBanner = ArgusRules.Argus + ArgusRules.BaysOpen, EngagingBanner = ArgusRules.Talos + ArgusRules.HadesEngaging;
        TalosThreat anchor;
        bool subscribed, focusPressed, designatePressed, baysOpen, splash;
        internal TalosState Talos { get; private set; }
        internal ArgusTrack Guidance { get; private set; }
        internal int GhostCount { get; private set; }
        internal float DimAlpha => settings.isolation_dim_alpha;
        internal const float MapDimAlpha = 0.25f; // brief 5.2.4: radar-map clutter around an isolated emitter
        internal float ConeCos => Mathf.Cos(settings.isolation_cone_deg * Mathf.Deg2Rad);
        internal int CueLimit => settings.max_hmd_cues;
        internal TalosThreat Threat(int index) => threats[index];
        internal ArgusTrack Ghost(int index) => ghosts[index];
        internal void ReportBays(bool open) => baysOpen = open;
        internal bool Owns(Aircraft ac) => this == Local && aircraft == ac && State.Mode != ArgusMode.Standby;
        internal static Vector3 LocalPosition(Vector3 global) => new GlobalPosition(global).ToLocalPosition();
        internal static float Heading(Vector3 v) => TalosRules.Heading(Mathf.Atan2(v.x, v.z) * Mathf.Rad2Deg);

        static void ConfigureTactics(ConfigFile config)
        {
            // A new key, so the old default "off" saved under "Auto Threat Isolation" does not carry over.
            autoIsolation = Modes.Shared(config.Bind(Section, "Automatic radar highlight", true, "When an enemy radar tracks you or guides a missile at you, mark it on the visor. It only marks: nothing else is hidden and your locks are not steered. Highlight radar (the task wheel or its key) does that."), "isolate");
            ReticlePriority = config.Bind(Section, "Reticle Emitter Priority", true, "Favor an isolated emitter in the manual lock reticle.");
            focus = config.Bind(Section, "Threat Isolation Focus Key", KeyCode.None, "Highlight radar on and off: mark the most dangerous enemy radar and quiet the rest of the visor.");
            designate = config.Bind(Section, "WSO Quick-Designate Key", KeyCode.None, "Designate an observed emitter in single player.");
        }

        bool ReadTacticalInput()
        {
            focusPressed = focusRequest || (focus.Value != KeyCode.None && Input.GetKeyDown(focus.Value));
            focusRequest = false;
            designatePressed = designate.Value != KeyCode.None && Input.GetKeyDown(designate.Value);
            return focusPressed || designatePressed;
        }

        void ClearTactics()
        {
            if (subscribed && aircraft != null)
            {
                aircraft.onRadarWarning -= OnRadarWarning;
                aircraft.onJam -= OnJam;
            }
            subscribed = false;
            splash = false;
            isolation = default;
            anchor = default;
            Talos = default;
            Guidance = default;
            GhostCount = 0;
            ClearTargets();
            Array.Clear(warnings, 0, warnings.Length);
            Array.Clear(threats, 0, threats.Length);
            Array.Clear(tacticalEdges, 0, tacticalEdges.Length);
            headings.Clear();
        }

        bool Hostile(Unit unit) => unit != null && unit.NetworkHQ != null && aircraft.NetworkHQ != null
            && unit.NetworkHQ != aircraft.NetworkHQ;

        // Never use HuntsmenContacts.Current's untracked-unit fallback for hostile contacts.
        bool TryTrack(Unit unit, out Vector3 position, out bool observed) =>
            TryTrack(aircraft, unit, out position, out observed);

        internal static bool TryTrack(Aircraft ac, Unit unit, out Vector3 position, out bool observed)
        {
            position = default;
            observed = false;
            var hq = ac.NetworkHQ;
            if (unit == null || hq == null || !hq.trackingDatabase.TryGetValue(unit.persistentID, out var track) || track == null)
                return false;
            observed = track.Observed();
            position = track.GetPosition().AsVector3();
            return true;
        }

        ref Warning WarningFor(Unit unit, float now)
        {
            int oldest = 0, free = -1;
            for (int i = 0; i < warnings.Length; i++)
            {
                if (warnings[i].Unit == unit) return ref warnings[i];
                if (warnings[i].Unit == null && free < 0) free = i;
                if (warnings[i].Seen < warnings[oldest].Seen) oldest = i;
            }
            int index = free >= 0 ? free : oldest;
            warnings[index] = new Warning { Unit = unit, Seen = now,
                Tracked = float.NegativeInfinity, Guided = float.NegativeInfinity,
                Launched = float.NegativeInfinity, Radar = float.NegativeInfinity, DirectionTime = float.NegativeInfinity };
            return ref warnings[index];
        }

        void OnRadarWarning(Aircraft.OnRadarWarning warning)
        {
            if (!Hostile(warning.emitter)) return;
            float now = Time.timeSinceLevelLoad;
            ref var value = ref WarningFor(warning.emitter, now);
            value.Seen = value.Radar = now;
            if (warning.detected) value.Tracked = now;
            if (warning.isTarget) value.Guided = now;
            if (warning.radar != null) value.Range = warning.radar.GetRadarRange();
        }

        void OnJam(Unit.JamEventArgs warning)
        {
            if (!Hostile(warning.jammingUnit)) return;
            float now = Time.timeSinceLevelLoad;
            ref var value = ref WarningFor(warning.jammingUnit, now);
            value.Seen = now;
        }

        internal void ReportBearing(Unit unit, Vector3 direction)
        {
            if (!Hostile(unit) || direction.sqrMagnitude < 0.0001f) return;
            float now = Time.timeSinceLevelLoad;
            ref var value = ref WarningFor(unit, now);
            value.Seen = now;
            value.Direction = Heading(direction);
            value.DirectionTime = now;
        }

        // the last bearing a stock warning gave, kept through the site's search and memory holds so a sweeping radar does not blink
        const float BearingHold = 30f;

        internal bool TryBearing(Unit unit, out float bearing)
        {
            for (int i = 0; i < warnings.Length; i++)
            {
                ref var warning = ref warnings[i];
                if (warning.Unit != unit || Time.timeSinceLevelLoad - warning.DirectionTime >= BearingHold) continue;
                bearing = warning.Direction;
                return true;
            }
            bearing = 0;
            return false;
        }

        void Insert(ref TalosState state, TalosThreat item)
        {
            int index = state.Count;
            while (index > 0 && item.Score > threats[index - 1].Score)
            {
                if (index < threats.Length) threats[index] = threats[index - 1];
                index--;
            }
            if (index == threats.Length) return;
            threats[index] = item;
            if (state.Count < threats.Length) state.Count++;
        }

        internal bool Protected(Unit unit, bool selected)
        {
            if (unit == null || selected || unit is Missile || unit == Talos.Shooter || (Talos.Manual && unit == Talos.Isolated.Unit)
                || aircraft.weaponManager?.GetTargetList().Contains(unit) == true)
                return true;
            for (int i = 0; i < warnings.Length; i++)
                if (warnings[i].Unit == unit && Stage(warnings[i], Time.timeSinceLevelLoad) >= ThreatStage.Track)
                    return true;
            return unit is Aircraft && Hostile(unit) && TryTrack(unit, out var pos, out _)
                && (pos - aircraft.GlobalPosition().AsVector3()).sqrMagnitude < 8000f * 8000f;
        }

        internal bool GroundOrFriendly(Unit unit) => !(unit is Aircraft) || !Hostile(unit);

        internal bool DimOnMap(Unit unit, Vector3 knownPosition) =>
            Talos.Isolation && !(unit is Aircraft) && !Protected(unit, false)
            && (knownPosition - Talos.Isolated.Position).sqrMagnitude <= 1500f * 1500f;

        static ThreatStage Stage(Warning warning, float now)
        {
            const float active = 2.5f;
            if (now - warning.Launched < active) return ThreatStage.Launch;
            if (now - warning.Guided < active) return ThreatStage.Guide;
            if (now - warning.Tracked < active) return ThreatStage.Track;
            return now - warning.Seen < active ? ThreatStage.Search : ThreatStage.Memory;
        }

        void EvaluateTactics(ref ArgusState state)
        {
            if (state.Mode == ArgusMode.Standby)
            {
                if (subscribed) ClearTactics();
                return;
            }
            if (!subscribed)
            {
                aircraft.onRadarWarning += OnRadarWarning;
                aircraft.onJam += OnJam;
                subscribed = true;
            }
            var previous = Talos;
            var next = new TalosState();
            float now = Time.timeSinceLevelLoad;
            var origin = aircraft.GlobalPosition().AsVector3();
            float heading = Heading(aircraft.transform.forward);
            var radarMissile = ReadMissiles(ref next, origin);
            var guiding = default(TalosThreat);
            for (int i = 0; i < warnings.Length; i++)
            {
                ref var warning = ref warnings[i];
                var unit = warning.Unit;
                if (unit == null || unit.disabled || !Hostile(unit) || now - warning.Seen > settings.ghost_max_age_s)
                {
                    warning = default;
                    continue;
                }
                var item = new TalosThreat { Unit = unit, Stage = Stage(warning, now), EnvelopeRange = warning.Range,
                    Distance = float.PositiveInfinity, TimeToGo = float.PositiveInfinity };
                item.Positioned = TryTrack(unit, out item.Position, out item.Observed);
                if (item.Positioned)
                {
                    var delta = item.Position - origin;
                    item.Distance = delta.magnitude;
                    item.Bearing = Heading(delta);
                    if (item.Observed && !(unit is Aircraft) && !(unit is Ship))
                        item.EnvelopeRange = SamEnvelope(unit);
                }
                item.BearingKnown = item.Positioned || now - warning.DirectionTime < 4f;
                if (!item.Positioned && item.BearingKnown) item.Bearing = warning.Direction;
                item.Score = TalosRules.ScoreThreat(item.Stage, item.Distance, false, item.TimeToGo,
                    !(unit is Aircraft) && !(unit is Ship) && warning.Range > 0);
                Insert(ref next, item);
                if (item.Positioned && item.Score > next.Emitter.Score) next.Emitter = item;
                if (item.Stage >= ThreatStage.Guide && item.BearingKnown && item.Score > guiding.Score) guiding = item;
            }
            AddKnownContacts(ref next, origin);
            var emitter = next.Emitter;
            bool tracked = emitter.Stage >= ThreatStage.Track;
            if (focusPressed) isolation.Toggle(previous.Manual, emitter.Unit != null);     // a radar marked by itself is taken over, not switched off
            // Manual focus stays on the unit the pilot chose while it is alive and tracked; a new emitter does not take it.
            bool pinned = isolation.Manual && previous.Manual && anchor.Unit != null && !anchor.Unit.disabled
                && Refresh(ref anchor, origin);
            var chosen = pinned ? anchor : emitter;
            bool validAnchor = chosen.Unit != null && (isolation.Manual || tracked);
            next.Isolation = isolation.Update(Modes.Read(autoIsolation), tracked, chosen.Unit != null, now, settings.isolation_hold_s);
            if (next.Isolation && validAnchor) anchor = chosen;
            if (next.Isolation)
            {
                // During the hold keep the last emitter, at its latest known track position.
                if (!validAnchor && anchor.Unit != null && !Refresh(ref anchor, origin)) anchor.Observed = false;
                next.Isolated = anchor;
                if (!validAnchor) next.Isolated.Observed = false;
            }
            else anchor = default;
            next.Manual = isolation.Manual;

            // One manoeuvre, never two that fight: a radar missile the laser can burn is not notched (turning to the beam takes it
            // out of the arc). Otherwise the notch is abeam of whatever is looking at us, which for a semi-active missile is the
            // launcher's radar, not the missile.
            next.HadesHasIt = radarMissile.Unit != null && (radarMissile.HadesLasing
                || (radarMissile.HadesInReach && next.Hades != TalosHadesStatus.Saturated && next.Hades != TalosHadesStatus.LowCap));
            var notch = radarMissile.Unit != null ? radarMissile : guiding;
            next.Radar = default;
            next.Notch = !next.HadesHasIt && notch.BearingKnown;
            float notchBearing = notch.Bearing;
            if (next.Notch && radarMissile.Unit is Missile seen && seen != null
                && ArgusRadar.Read(aircraft, seen, JamStrength(), out next.Radar))
                notchBearing = Heading(next.Radar.Source - origin);
            if (next.Notch)
                next.Turn = 0;              // the beam and the turn-to-laser cue never fight: the radar missile wins
            if (next.Notch)
                next.PreferredNotch = TalosRules.Notch(notchBearing, heading, out next.NotchLeft, out next.NotchRight,
                    previous.Notch ? previous.PreferredNotch : float.NaN);
            Defence(ref next, heading, origin);
            ReadDefences();
            Emit(ArgusCueId.TalosEmitterDown, previous.Isolation && next.Isolation && previous.Isolated.Unit != null
                && previous.Isolated.Unit.disabled, ArgusSeverity.Info, previous.Isolated, heading, now);
            Talos = next;
            if (designatePressed && next.Isolation && next.Isolated.Unit != null && !next.Isolated.Unit.disabled
                && TalosRules.QuickDesignateAllowed(GameManager.gameState == GameState.Multiplayer, next.Isolated.Observed))
                TalosIsolation.QuickDesignate(aircraft, next.Isolated.Unit);
            EvaluateGuidance(ref state, origin, now);
            Advise(ref state, next, heading, now);
        }

        // Re-reads a held threat from the faction track (never the unit's transform).
        bool Refresh(ref TalosThreat threat, Vector3 origin)
        {
            if (!TryTrack(threat.Unit, out var position, out bool observed)) return false;
            var delta = position - origin;
            threat.Position = position;
            threat.Observed = observed;
            threat.Distance = delta.magnitude;
            threat.Bearing = Heading(delta);
            threat.Positioned = threat.BearingKnown = true;
            return true;
        }

        void AddKnownContacts(ref TalosState state, Vector3 origin)
        {
            var hq = aircraft.NetworkHQ;
            if (hq == null) return;
            foreach (var pair in hq.trackingDatabase)
            {
                var track = pair.Value;
                if (track == null || !track.Observed() || !track.TryGetUnit(out var unit) || !Hostile(unit)
                    || unit.disabled || unit is Missile || HasWarning(unit)) continue;
                bool isAir = unit is Aircraft;
                bool isSam = !isAir && !(unit is Ship) && unit.definition != null && unit.definition.typeIdentity.radar > 0;
                if (!isAir && !isSam) continue;
                var pos = track.GetPosition().AsVector3();
                var delta = pos - origin;
                float distance = delta.magnitude;
                if (isAir && distance >= 15000f) continue;
                var item = new TalosThreat { Unit = unit, Stage = ThreatStage.Memory, Position = pos, Observed = true,
                    Positioned = true, BearingKnown = true, Distance = distance, Bearing = Heading(delta), TimeToGo = float.PositiveInfinity,
                    Score = TalosRules.ScoreThreat(ThreatStage.Memory, distance, false, float.PositiveInfinity, isSam) };
                if (isSam)
                {
                    item.EnvelopeRange = SamEnvelope(unit);
                    if (item.Score > state.Emitter.Score) state.Emitter = item;
                }
                else Insert(ref state, item);
            }
        }

        static float SamEnvelope(Unit unit)
        {
            float range = 0;
            if (unit.weaponStations == null) return range;
            foreach (var station in unit.weaponStations)
            {
                var info = station?.WeaponInfo;
                if (info != null && info.missile && info.effectiveness.antiAir > 0f)
                    range = Mathf.Max(range, info.targetRequirements.maxRange);
            }
            return range;
        }

        TalosThreat ReadMissiles(ref TalosState next, Vector3 origin)
        {
            var radarMissile = default(TalosThreat);
            float turnTime = float.PositiveInfinity;
            var known = aircraft.GetMissileWarningSystem()?.knownMissiles;
            var velocity = aircraft.rb != null ? aircraft.rb.velocity : Vector3.zero;
            float first = float.PositiveInfinity, second = float.PositiveInfinity;
            bool ready = false, on = false;
#if NXF_HADES
            HadesDefence.ByAircraft.TryGetValue(aircraft, out var driver);
            Transform mount = null;
            on = driver != null && driver.ReadTelemetry(out mount, out ready);
            var engaged = on ? driver.EngagedMissile : null;
#endif
            for (int i = 0; known != null && i < known.Count; i++)
            {
                var missile = known[i];
                if (missile == null || missile.disabled || missile.targetID != aircraft.persistentID) continue;
                var pos = missile.GlobalPosition().AsVector3();
                var delta = pos - origin;
                float dist = delta.magnitude;
                if (dist <= 0f) continue;
                float closing = -Vector3.Dot(delta, missile.transform.forward * missile.speed - velocity) / dist;
                float time = TalosRules.TimeToGo(dist, closing);
                if (time < first) { second = first; first = time; }
                else if (time < second) second = time;
                var item = new TalosThreat { Unit = missile, Stage = ThreatStage.Launch, Position = pos,
                    Positioned = true, Observed = true, BearingKnown = true, Distance = dist, Bearing = Heading(delta), TimeToGo = time,
                    Score = TalosRules.ScoreThreat(ThreatStage.Launch, dist, true, time, false) };
#if NXF_HADES
                if (on)
                {
                    item.HadesInReach = driver.ReadEnvelope(mount, missile, out bool outside);
                    if (outside)
                    {
                        var body = aircraft.transform.InverseTransformDirection(delta);
                        item.HadesMasked = time > TalosRules.RollLeast && time < float.PositiveInfinity
                            && HadesRules.RollToBear(body.x, body.y, body.z, driver.Cfg.limits, out item.HadesRoll) && item.HadesRoll != 0f;
                        if (item.HadesMasked) item.HadesRollFar = HadesRules.RollFar(body.x, body.y, body.z, driver.Cfg.limits, item.HadesRoll);
                        if (!item.HadesMasked) item.HadesTurn = HadesRules.TurnToBear(body.x, body.y, body.z, driver.Cfg.limits, time);
                        if (item.HadesTurn != 0 && time < turnTime) { turnTime = time; next.Turn = item.HadesTurn; }
                    }
                    if (item.HadesInReach) next.HadesReach++;
                    item.HadesLasing = missile == engaged;
                    if (item.HadesMasked && item.Score > next.Masked.Score) next.Masked = item;
                    if (missile == engaged) next.Engaged = item;
                }
#endif
                Insert(ref next, item);
                if (closing <= 0) continue;
                next.Missiles++;
                string type = missile.GetSeekerType();
                bool radar = type == "ARH" || type == "SARH" || missile.seekerMode == Missile.SeekerMode.activeLock;
                if (radar && item.Score > radarMissile.Score) radarMissile = item;
                // Only a launcher that is already painting us (its own warning) is promoted; missile.owner alone is hidden truth.
                if (Hostile(missile.owner) && HasWarning(missile.owner))
                {
                    float now = Time.timeSinceLevelLoad;
                    ref var owner = ref WarningFor(missile.owner, now);
                    owner.Launched = owner.Seen = now;
                }
            }
            next.Hades = TalosRules.HadesStatus(on, ready, next.Engaged.Unit != null, next.Masked.Unit != null, first);
            if (next.Hades == TalosHadesStatus.Masked) { next.UnmaskRoll = next.Masked.HadesRoll; next.UnmaskFar = next.Masked.HadesRollFar; }
            return radarMissile;
        }

        RadarJammer jammerFitted;
        float nextJammerLook;

        // The jammer's full strength, 0 with none fitted; looked for every two seconds.
        float JamStrength()
        {
            if (jammerFitted == null && Time.time >= nextJammerLook)
            {
                nextJammerLook = Time.time + 2f;
                jammerFitted = FindPartComponent<RadarJammer>(aircraft);
            }
            return jammerFitted != null ? jammerFitted.GetMaxJammingIntensity() : 0f;
        }

        bool HasWarning(Unit unit)
        {
            for (int i = 0; i < warnings.Length; i++)
                if (warnings[i].Unit == unit) return true;
            return false;
        }

        void EvaluateGuidance(ref ArgusState state, Vector3 origin, float now)
        {
            Guidance = default;
            GhostCount = 0;
            state.RecommendedStation = -1;
            if (state.Mode == ArgusMode.Standby) { ClearTargets(); return; }
            var wm = aircraft.weaponManager;
            var locked = wm?.GetTargetList();
            Unit target = locked != null && locked.Count > 0 ? locked[0] : null;
            var hq = aircraft.NetworkHQ;
            if (hq == null || wm == null || locked == null) return;
            if (headings.Count >= 256 && now >= headingsReset) { headings.Clear(); headingsReset = now + 60f; }
            foreach (var pair in hq.trackingDatabase)
            {
                var track = pair.Value;
                if (track == null || !track.TryGetUnit(out var unit) || !Hostile(unit) || unit is Missile) continue;
                if (track.Observed())
                {
                    if (unit.disabled) continue; // seen destroyed; an unseen kill keeps its ghost until it fades
                    if (headings.Count < 256) headings[pair.Key] = Heading(unit.transform.forward);
                    continue;
                }
                if (state.Mode != ArgusMode.Full) continue;    // last-known ghosts are the full visor's only
                float age = now - track.lastSpottedTime;
                float alpha = ArgusRules.GhostAlpha(age, settings.ghost_max_age_s);
                if (alpha <= 0f) continue;
                int slot = GhostCount;
                while (slot > 0 && age < ghostAge[slot - 1])
                {
                    if (slot < ghosts.Length) { ghosts[slot] = ghosts[slot - 1]; ghostAge[slot] = ghostAge[slot - 1]; }
                    slot--;
                }
                if (slot == ghosts.Length) continue;
                bool hasHeading = headings.TryGetValue(pair.Key, out float course);
                ghosts[slot] = new ArgusTrack { Unit = unit, Position = track.lastKnownPosition.AsVector3(),
                    Alpha = alpha, Heading = course, HasHeading = hasHeading };
                ghostAge[slot] = age;
                if (GhostCount < ghosts.Length) GhostCount++;
            }
            FollowLock(target);
            if (Guidance.Unit == null) return;
            float range = (Guidance.Position - origin).magnitude;
            var store = FindStore(Guidance.Unit, range);
            if (store == null) return;
            int station = store.Number;
            CacheStore(store);
            state.RecommendedStation = station;
            state.RecommendedWeapon = storeLabels[station];
            if (target == Guidance.Unit && wm.currentWeaponStation != null && !Deliberate(wm.currentWeaponStation.WeaponInfo)
                && WeaponPriority(wm.currentWeaponStation, target, range) == 0)
            {
                state.WeaponMismatch = state.PulseStoresPanel = true;
                state.MismatchPrompt = storePrompts[station];
                ArgusRules.Banner(ref state, storeBanners[station], ArgusSeverity.Info);
            }
        }

        WeaponStation FindStore(Unit unit, float range)
        {
            WeaponStation best = null;
            int priority = 0;
            float miss = float.PositiveInfinity;
            var stations = aircraft.weaponStations;
            for (int i = 0; stations != null && i < stations.Count; i++)
            {
                var station = stations[i];
                int score = WeaponPriority(station, unit, range);
                if (score == 0 || score < priority) continue;
                // Level stores (all out of range rank alike): the one whose range comes closest, not the first fitted.
                var limits = station.WeaponInfo.targetRequirements;
                float outside = ArgusTargetRules.RangeMiss(range, limits.minRange, limits.maxRange);
                if (score == priority && outside >= miss) continue;
                best = station;
                priority = score;
                miss = outside;
            }
            return best;
        }

        // Nuclear and strategic stores are the pilot's own decision, and a laser is not a store to aim: ARGUS never
        // suggests them, never selects them and does not nag while one is selected.
        static bool Deliberate(WeaponInfo info) => info != null && (info.nuclear || info.strategic || info.energy);

        int WeaponPriority(WeaponStation station, Unit unit, float range)
        {
            var info = station?.WeaponInfo;
            if (info == null || station.Ammo <= 0 || info.cargo || info.jammer || info.troops || Deliberate(info)) return 0;
            TargetClass target = unit is Aircraft ? TargetClass.Air : unit is Ship ? TargetClass.Ship :
                unit.definition != null && unit.definition.typeIdentity.radar > 0f
                    ? TargetClass.Ground | TargetClass.Emitter : TargetClass.Ground;
            var match = Match(info);
            var limits = info.targetRequirements;
            if (match != null)
                return ArgusRules.WeaponRank(match.priority, match.Classes, target, limits.minRange, limits.maxRange, range);
            // Use the game's declared effectiveness for other stores, without consulting hostile transforms.
            var effectiveness = info.effectiveness;
            var categories = TargetClass.None;
            if (effectiveness.antiAir > 0f) categories |= TargetClass.Air;
            if (effectiveness.antiSurface > 0f) categories |= TargetClass.Ground | TargetClass.Ship;
            if (effectiveness.antiRadar > 0f) categories |= TargetClass.Emitter;
            return ArgusRules.WeaponRank(20, categories, target, limits.minRange, limits.maxRange, range);
        }

        ArgusSettings.WeaponMatch Match(WeaponInfo info)
        {
            if (settings.weapons == null) return null;
            foreach (var weapon in settings.weapons)
            {
                var name = info.weaponName;
                if (string.Equals(info.shortName, weapon.name, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(name, weapon.name, StringComparison.OrdinalIgnoreCase)
                    || (name != null && name.StartsWith(weapon.name, StringComparison.OrdinalIgnoreCase)
                        && name.Length > weapon.name.Length && name[weapon.name.Length] == ' '))
                    return weapon;
            }
            return null;
        }

        void CacheStore(WeaponStation store)
        {
            int index = store.Number;
            var info = store.WeaponInfo;
            if (storeInfo[index] == info) return;
            storeInfo[index] = info;
            var label = Match(info)?.label ?? (info.shortName ?? info.weaponName ?? "STORE").ToUpperInvariant();
            storeLabels[index] = label;
            storePrompts[index] = "BEST WEAPON: " + label;
            storeBanners[index] = "ARGUS: USE " + label;            // the cockpit strip is too narrow for the visor's words
        }

        internal string CounterFireWeapon(TalosThreat emitter)
        {
            if (emitter.Unit == null || emitter.Unit.disabled) return null;
            var store = FindStore(emitter.Unit, emitter.Distance);
            if (store == null) return null;
            CacheStore(store);
            return storeLabels[store.Number];
        }

        internal void ReportKill(PersistentID killer, KillType kind)
        {
            if (aircraft != null && killer == aircraft.persistentID && Owns(aircraft) && kind != KillType.Missile)
                splash = true;
        }

        void Advise(ref ArgusState state, TalosState next, float heading, float now)
        {
            bool masked = next.Hades == TalosHadesStatus.Masked;
            bool left = next.UnmaskRoll < 0f;
            bool saturated = next.Hades == TalosHadesStatus.Saturated;
            bool engaging = next.Hades == TalosHadesStatus.Engaging;
            Emit(ArgusCueId.TalosHadesEngaging, engaging, ArgusSeverity.Info, next.Engaged, heading, now);
            Emit(ArgusCueId.TalosHadesMaskedLeft, masked && left, ArgusSeverity.Caution, next.Masked, heading, now);
            Emit(ArgusCueId.TalosHadesMaskedRight, masked && !left, ArgusSeverity.Caution, next.Masked, heading, now);
            Emit(ArgusCueId.TalosSaturated, saturated, ArgusSeverity.Critical, next.Count > 0 ? threats[0] : default, heading, now);
            Emit(ArgusCueId.TalosEmitterIsolated, next.Isolation, ArgusSeverity.Caution, next.Isolated, heading, now);
            Emit(ArgusCueId.ArgusWeaponMismatch, state.WeaponMismatch, ArgusSeverity.Info, default, heading, now);
            Emit(ArgusCueId.ArgusSplash, splash, ArgusSeverity.Info, default, heading, now);
            splash = false;
            state.BayStealthWarn = state.Mode == ArgusMode.Full && baysOpen && Painted();
            Emit(ArgusCueId.ArgusBayStealthWarn, state.BayStealthWarn, ArgusSeverity.Caution, next.Emitter, heading, now);
            if (saturated) ArgusRules.Banner(ref state, SaturatedText(next.Missiles), ArgusSeverity.Critical, SaturatedHead, true);
            else if (masked) ArgusRules.Banner(ref state, left ? MaskedLeft : MaskedRight, ArgusSeverity.Caution, null, true);
            else if (next.Isolation) ArgusRules.Banner(ref state, EmitterText(next.Isolated), ArgusSeverity.Caution, IsolatedHead, true);
            else if (state.BayStealthWarn) ArgusRules.Banner(ref state, BaysBanner, ArgusSeverity.Caution);
            else if (engaging) ArgusRules.Banner(ref state, EngagingBanner, ArgusSeverity.Info);
        }

        // "TALOS: 2X MSL - LASER TOO LATE"
        string SaturatedText(int missiles)
        {
            int count = Math.Min(missiles, 9);
            if (!saturatedText.TryGet(SaturatedHead, count, out var text))
                text = saturatedText.Store(SaturatedHead, count, ArgusRules.SaturatedBanner(count));
            return text;
        }

        // "TALOS: SAM 045/24KM - MAUL". During the hold this is the last known bearing and range.
        string EmitterText(TalosThreat emitter)
        {
            if (!emitter.Positioned || emitter.Unit == null) return IsolatedHead;
            int kind = emitter.Unit is Aircraft ? 1 : emitter.Unit is Ship ? 2 : 0;
            int bearing = ArgusRules.Degrees(emitter.Bearing), km = ArgusRules.Km(emitter.Distance);
            string weapon = CounterFireWeapon(emitter);
            long key = ArgusRules.Key(bearing, km, kind);
            if (!emitterText.TryGet(weapon, key, out var text))
                text = emitterText.Store(weapon, key,
                    ArgusRules.EmitterBanner(kind == 1 ? "FTR" : kind == 2 ? "SHIP" : "SAM", bearing, km, weapon));
            return text;
        }

        bool Painted()
        {
            float now = Time.timeSinceLevelLoad;
            for (int i = 0; i < warnings.Length; i++)
                if (warnings[i].Unit != null && now - warnings[i].Radar < 2.5f) return true;
            return false;
        }

        void Emit(ArgusCueId id, bool condition, ArgusSeverity severity, TalosThreat item, float heading, float now)
        {
            float cooldown = severity == ArgusSeverity.Critical ? 2f : severity == ArgusSeverity.Caution ? 6f : 12f;
            if (tacticalEdges[(int)id].Entered(condition, now, cooldown))
                ArgusCues.Emit(new ArgusCue { Id = id, Severity = severity,
                    DistanceM = item.Positioned ? item.Distance : float.NaN,
                    BearingDeg = item.BearingKnown ? ArgusRules.RelativeHeading(item.Bearing, heading) : float.NaN });
        }
    }
}
