using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;

namespace NukeOps.NX
{
    // Offence (director 2026-12-16: "genuinely useful and impactful without adding clutter"): one answer on the lock, from the
    // game's own seeker rules - will this shot work, keep supporting, free, hit, shoot again, or pop up for a SAM - and a log of
    // what was said at launch against what happened.
    public sealed partial class TalosBus
    {
        internal struct ShotCall
        {
            internal ShotWord Word;
            internal float Seconds, Fill;       // SUPPORT: seconds left and the share of the wait still to run
            internal float Since;               // when this word came up (the brackets snap once)
            internal CutRules.Solution Cut;     // the course that clears a notch, clutter or a hill
        }

        struct Fired { internal Missile Missile; internal Unit Target; internal string Weapon; internal ShotWord Said; }
        struct Result { internal Unit Target; internal bool Hit; internal float Until; }

        readonly List<Fired> fired = new List<Fired>();
        readonly Result[] results = new Result[6];
        Aircraft shooterJet;
        ShotRules.Latch latch;
        Unit judged;
        CutRules.Solution cut;
        float nextCut;
        ShotCall call;
        float nextJudge, supportStart;
        static AccessTools.FieldRef<ARHSeeker, float> terminalRange;
        static bool noTerminalRange;

        void WatchShots(Aircraft aircraft)
        {
            if (ReferenceEquals(aircraft, shooterJet)) return;
            if (shooterJet != null) shooterJet.onRegisterMissile -= OnFired;
            shooterJet = aircraft;
            fired.Clear();
            System.Array.Clear(results, 0, results.Length);
            latch.Reset();
            judged = null;
            if (shooterJet != null) shooterJet.onRegisterMissile += OnFired;
        }

        void OnFired(Missile missile)
        {
            if (missile == null || missile.targetID.NotValid || !UnitRegistry.TryGetUnit(missile.targetID, out var target) || target == null) return;
            var info = missile.GetWeaponInfo();
            if (fired.Count >= 24) fired.RemoveAt(0);
            var shot = new Fired { Missile = missile, Target = target, Weapon = info != null ? info.shortName : "MSL",
                Said = target == judged ? call.Word : ShotWord.None };
            fired.Add(shot);
            missile.onDisableUnit += OnShotOver;
            Plugin.Log.LogInfo($"ARGUS shot: {shot.Weapon} at {ShotCode(target)}, said {shot.Said}, {Vector3.Distance(missile.transform.position, target.transform.position) / 1000f:0.0} km");
        }

        void OnShotOver(Unit unit)
        {
            unit.onDisableUnit -= OnShotOver;
            for (int i = fired.Count - 1; i >= 0; i--)
            {
                var shot = fired[i];
                if (!ReferenceEquals(shot.Missile, unit)) continue;
                fired.RemoveAt(i);
                if (shot.Target == null) return;
                float miss = Vector3.Distance(unit.transform.position, shot.Target.transform.position);
                bool hit = ShotRules.Hit(shot.Target.disabled, miss, shot.Target.maxRadius);
                Plugin.Log.LogInfo($"ARGUS shot result: {shot.Weapon} at {ShotCode(shot.Target)}, said {shot.Said}, {(hit ? "hit" : "missed")}, {miss:0} m");
                int slot = 0;
                for (int k = 1; k < results.Length; k++) if (results[k].Until < results[slot].Until) slot = k;
                results[slot] = new Result { Target = shot.Target, Hit = hit, Until = Time.time + ShotRules.ResultSeconds };
                return;
            }
        }

        static string ShotCode(Unit unit) => unit.definition != null ? unit.definition.code : unit.unitName;

        /// <summary>Hit or missed for this target in the last seconds; a miss with another missile still coming is not news.</summary>
        internal ShotWord ResultFor(Unit target)
        {
            if (target == null) return ShotWord.None;
            for (int i = 0; i < results.Length; i++)
            {
                var r = results[i];
                if (r.Until <= Time.time || !ReferenceEquals(r.Target, target)) continue;
                if (r.Hit) return ShotWord.Hit;
                foreach (var shot in fired) if (ReferenceEquals(shot.Target, target)) return ShotWord.None;
                return ShotWord.Again;
            }
            return ShotWord.None;
        }

        /// <summary>The newest result for a target that is no longer the locked one.</summary>
        internal ShotWord OtherResult(Unit primary)
        {
            int best = -1;
            for (int i = 0; i < results.Length; i++)
                if (results[i].Until > Time.time && !ReferenceEquals(results[i].Target, primary) && (best < 0 || results[i].Until > results[best].Until)) best = i;
            return best < 0 ? ShotWord.None : results[best].Hit ? ShotWord.Hit : ShotWord.Again;
        }

        internal ShotCall Judge(Aircraft aircraft, Unit target, Vector3 known, in ArgusEngage.Card card, WeaponInfo weapon)
        {
            WatchShots(aircraft);
            float now = Time.time;
            if (target != judged)
            {
                judged = target;
                latch.Reset();
                supportStart = 0f;
                nextJudge = nextCut = 0f;
                cut = default;
            }
            if (now < nextJudge) return call;
            nextJudge = now + 0.2f;
            float seconds = 0f;
            var word = ResultFor(target);
            if (word == ShotWord.None) word = InFlight(target, out seconds);
            if (word == ShotWord.None && card.Valid) word = Before(aircraft, target, known, card, weapon);
            var shown = latch.Step(word, now);
            if (shown != call.Word) call.Since = now;
            call.Word = shown;
            call.Cut = shown == ShotWord.Notching || shown == ShotWord.LowClutter || shown == ShotWord.Masked ? cut : default;
            if (shown == ShotWord.Support && word == ShotWord.Support)
            {
                supportStart = Mathf.Max(supportStart, seconds);
                call.Seconds = seconds;
                call.Fill = supportStart > 0f ? Mathf.Clamp01(seconds / supportStart) : 1f;
            }
            else if (shown != ShotWord.Support) supportStart = 0f;
            return call;
        }

        // Our own missiles on this target: SARH needs us to the end, ARH until its radar turns on; anything else is free.
        ShotWord InFlight(Unit target, out float seconds)
        {
            seconds = 0f;
            bool any = false;
            var hq = shooterJet != null ? shooterJet.NetworkHQ : null;
            foreach (var shot in fired)
            {
                var m = shot.Missile;
                if (m == null || m.disabled || !ReferenceEquals(shot.Target, target)) continue;
                any = true;
                string seeker = m.GetSeekerType();
                float distance = Vector3.Distance(m.transform.position, target.transform.position);
                float closing = m.speed + (target.rb != null ? Vector3.Dot(target.rb.velocity, (m.transform.position - target.transform.position).normalized) : 0f);
                // Lost guidance beats any countdown: nobody is watching the target, or nothing is lighting it.
                if (seeker == "ARH" && m.seekerMode != Missile.SeekerMode.activeLock && hq != null && !hq.IsTargetBeingTracked(target))
                    return ShotWord.TrackLost;
                if (seeker == "Laser" && hq != null && !hq.IsTargetLased(target)) return ShotWord.LaserLost;
                if (seeker == "ARAD" && !target.HasRadarEmission()) return ShotWord.RadarQuiet;
                if (seeker == "SARH" || seeker == "Laser") seconds = Mathf.Max(seconds, distance / Mathf.Max(closing, 100f));
                else if (seeker == "ARH" && m.seekerMode != Missile.SeekerMode.activeLock)
                    seconds = Mathf.Max(seconds, Mathf.Max(1f, (distance - Terminal(m.GetComponent<ARHSeeker>(), distance)) / Mathf.Max(closing, 100f)));
            }
            return !any ? ShotWord.None : seconds > 0f ? ShotWord.Support : ShotWord.Free;
        }

        float nextTrade, tradeNeed;
        bool tradeSafe, tradeLost;

        /// <summary>Our shots in the air against the missile coming at us: can we finish supporting before we have to turn?</summary>
        internal ShotTrade Trade(in TalosState talos, out int seconds)
        {
            seconds = 0;
            if (talos.Move == DefenceMove.None) return ShotTrade.None;
            float now = Time.time;
            if (now >= nextTrade)
            {
                nextTrade = now + 0.25f;
                tradeNeed = 0f;
                tradeSafe = tradeLost = false;
                foreach (var shot in fired)
                {
                    var m = shot.Missile;
                    if (m == null || m.disabled || shot.Target == null || shot.Target.disabled) continue;
                    var word = InFlight(shot.Target, out float need);
                    if (word == ShotWord.TrackLost || word == ShotWord.LaserLost) tradeLost = true;
                    else if (word != ShotWord.Support) tradeSafe = true;
                    // A radar missile still on datalink only needs somebody watching: a friendly radar may do it for us.
                    else if (m.GetSeekerType() == "ARH" && shooterJet != null && FriendlyRadarHolds(shooterJet, shot.Target)) tradeSafe = true;
                    else tradeNeed = Mathf.Max(tradeNeed, need);
                }
            }
            bool run = talos.Move == DefenceMove.Run;
            float budget = run && talos.RunAnswer == RunRules.Answer.Holding ? float.PositiveInfinity
                : run ? talos.RunWait : talos.ThreatSeconds - ShotRules.TurnBy;
            seconds = Mathf.CeilToInt(tradeNeed);
            return ShotRules.Trade(tradeNeed, budget, tradeSafe, tradeLost);
        }

        static float SeekerAngle(LaserSeeker seeker)
        {
            var field = Hidden(typeof(LaserSeeker), "maxSeekerAngle");
            return field != null ? (float)field.GetValue(seeker) : 10f;
        }

        Unit offered;
        float nextQuiet, offerUntil;
        bool quietOffer;

        /// <summary>Radar on, a radar missile selected against an aircraft a friendly radar already holds: switching ours off
        /// stops it being warned, and the shot still goes on the shared picture. Shown for a few seconds per target.</summary>
        internal bool QuietOffer()
        {
            var aircraft = shooterJet;
            float now = Time.time;
            if (aircraft == null || aircraft.radar == null || !aircraft.radar.activated || now > Shoot.Expires) return false;
            if (now < nextQuiet) return quietOffer;
            nextQuiet = now + 1f;
            quietOffer = false;
            var target = Shoot.Target;
            var weapon = Shoot.Weapon;
            if (!(target is Aircraft) || target.disabled || weapon == null || weapon.weaponPrefab == null
                || weapon.weaponPrefab.GetComponent<ARHSeeker>() == null || Shoot.RMax <= 0f || Shoot.Distance > Shoot.RMax * 2f) return false;
            if (target == offered && now > offerUntil) return false;
            if (!FriendlyRadarHolds(aircraft, target)) return false;
            if (target != offered) { offered = target; offerUntil = now + 8f; }
            return quietOffer = true;
        }

        static bool FriendlyRadarHolds(Aircraft own, Unit target)
        {
            var hq = own.NetworkHQ;
            if (hq == null) return false;
            foreach (var unit in UnitRegistry.allUnits)
                if (unit != null && unit != own && !unit.disabled && unit.NetworkHQ == hq && unit.radar is Radar radar && radar.activated
                    && Vector3.Distance(unit.transform.position, target.transform.position) < radar.RadarParameters.maxRange * 0.5f
                    && target.LineOfSight(unit.transform.position, 1000f)) return true;
            return false;
        }

        static float Terminal(ARHSeeker seeker, float fallback)
        {
            if (seeker == null) return fallback;
            if (!noTerminalRange)
                try
                {
                    if (terminalRange == null) terminalRange = AccessTools.FieldRefAccess<ARHSeeker, float>("terminalRange");
                    return terminalRange(seeker);
                }
                catch (System.Exception e) { noTerminalRange = true; Plugin.Log.LogWarning("ARGUS: missile terminal range unavailable: " + e.Message); }
            return seeker.GetRadarParams().maxRange * 0.5f;
        }

        ShotWord Before(Aircraft aircraft, Unit target, Vector3 known, in ArgusEngage.Card card, WeaponInfo weapon)
        {
            if (weapon == null || !weapon.missile || card.Ammo == 0 || card.RMax <= 0f) return ShotWord.None;
            if (card.Distance < card.RMin || card.Distance > card.RMax || card.Turn == EngageRules.Turn.No) return ShotWord.None;
            var from = aircraft.transform.position;
            var at = LocalPosition(known);
            var up = Vector3.up * Mathf.Max(5f, target.maxRadius);
            bool masked = Physics.Linecast(from, at + up, PhysicsLayers.StaticsMask);
            var laser = weapon.weaponPrefab != null ? weapon.weaponPrefab.GetComponent<LaserSeeker>() : null;
            if (laser != null)
            {
                var designator = aircraft.GetLaserDesignator();
                if (designator == null) return ShotWord.NoLaser;
                if (masked) return ShotWord.Masked;
                var body = weapon.weaponPrefab.GetComponent<Missile>();
                if (body != null && body.GetThrust() > 0f && Vector3.Angle(at - from, aircraft.transform.forward) > SeekerAngle(laser))
                    return ShotWord.OffNose;                  // a glide bomb noses down on to it; a rocket has to be pointed
                return designator.IsLased(target) ? ShotWord.Shoot : ShotWord.NotLased;
            }
            if (!(target is Aircraft enemy))
            {
                // Behind ground but a short climb shows it, and it is inside the missile's reach: go.
                if (!masked) return card.Need == EngageRules.Need.None ? ShotWord.Shoot : ShotWord.None;
                return target.definition != null && target.definition.typeIdentity.radar > 0f
                    && !Physics.Linecast(from + Vector3.up * 150f, at + up, PhysicsLayers.StaticsMask) ? ShotWord.Pop : ShotWord.Masked;
            }
            if (!card.Seen || card.Need != EngageRules.Need.None) return ShotWord.None;
            var prefab = weapon.weaponPrefab;
            if (prefab == null) return ShotWord.Shoot;
            var line = at - from;
            float distance = line.magnitude;
            if (distance < 1f) return ShotWord.None;
            var direction = line / distance;
            if (prefab.GetComponent<IRSeeker>() != null)
                return ShotRules.Heat(masked, Vector3.Dot(enemy.transform.forward, direction), distance, card.RMax);
            var active = prefab.GetComponent<ARHSeeker>();
            RadarParams radar;
            float lookLimit = float.PositiveInfinity;
            if (active != null)
            {
                radar = active.GetRadarParams();
                lookLimit = Terminal(active, radar.maxRange * 0.5f) * 0.8f;      // where its radar turns on
            }
            else if (prefab.GetComponent<SARHSeeker>() != null && aircraft.radar is Radar own) radar = own.RadarParameters;
            else return ShotWord.Shoot;
            if (radar.maxRange <= 0f || lookLimit < 1f) return ShotWord.Shoot;
            float alt = Mathf.Max(1f, enemy.radarAlt), ground = enemy.maxRadius * enemy.maxRadius * 2f / (alt * alt);
            float sea = LocalPosition(Vector3.zero).y, ecm = enemy.GetECMIntensity();
            var moving = enemy.rb != null ? enemy.rb.velocity : Vector3.zero;

            // The same test from anywhere, so the course that clears it can be searched for.
            ShotWord From(Vector3 own, Vector3 them, bool hidden)
            {
                var span = them - own;
                float range = span.magnitude;
                if (range < 1f) return ShotWord.None;
                var towards = span / range;
                float reach = active != null ? Mathf.Min(range, lookLimit) : range;
                float height = own.y - sea, theirs = height + (them.y - own.y);
                float flat = new Vector2(span.x, span.z).magnitude;
                float horizon = Mathf.Sqrt(12742000f * Mathf.Max(0f, height));
                float clutter = ground;
                if (flat < horizon && theirs < height * (1f - flat / horizon)) clutter += Mathf.Min(reach, 1000f) / (reach * alt / (height - theirs));
                bool Lost(float noise, float back) => radar.GetSignalStrength(towards, reach, enemy.rb, enemy.RCS, back, noise) < radar.minSignal;
                return ShotRules.Radar(hidden, Lost(ecm, clutter), Lost(0f, clutter), Lost(ecm, 0f), Vector3.Dot(moving, towards), enemy.radarAlt);
            }

            var now = From(from, at, masked);
            if (now != ShotWord.Notching && now != ShotWord.LowClutter && now != ShotWord.Masked) { cut = default; return now; }
            if (Time.time >= nextCut)
            {
                nextCut = Time.time + 1f;
                float furthest = Mathf.Max(card.RMax, card.Distance), nearest = card.RMin;
                cut = CutRules.Solve(Heading(aircraft.transform.forward), Heading(line), Mathf.Max(aircraft.speed, 100f), (x, y, z, t) =>
                {
                    var own = from + new Vector3(x, y, z);
                    var them = at + moving * t;
                    float range = Vector3.Distance(own, them);
                    return range >= nearest && range <= furthest && !Physics.Linecast(from, own, PhysicsLayers.StaticsMask)
                        && From(own, them, Physics.Linecast(own, them + up, PhysicsLayers.StaticsMask)) == ShotWord.Shoot;
                }, cut);
            }
            return now;
        }
    }
}
