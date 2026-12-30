using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;

namespace NukeOps.NX
{
    // Off-boresight engagement card (user, 2026-12-13: "we lose a lot of information when we freelook during engagements ...
    // if the selected munition can turn hard enough to reach the target and other such details").
    //
    // Game facts used (Assembly-CSharp):
    //   Missile.FixedUpdate caps the body rate at min(maxTurnRate deg/s, 9.81 * gLimit / speed) rad/s (private gLimit, maxTurnRate).
    //   A missile launched along the nose turning at that rate flies a circle of radius v / w; a target at distance d and angle
    //   theta off the nose lies inside that circle (cannot be reached without overshooting) when d < 2 (v / w) sin theta.
    //   The rate is taken at launch speed (the missile's speed early in the turn), so a long boost makes the real turn a little wider.
    //   TargetRequirements.minAlignment is the launch angle the portal and the game's AI use (> 1: degrees; 0..1: a dot product).
    //   CombatAI.AnalyzeTarget refuses a target below minAltitude * d / maxRange or above maxAltitude (radar altitude), faster than
    //   maxSpeed, without an IR signature when minIR > 0, not emitting when minRadar > 0; lineOfSight weapons need
    //   Unit.LineOfSight(shooter, 1000).
    internal static class EngageRules
    {
        internal enum Turn { Ok, Tight, No, Unknown }
        internal enum Need { None, NotSeen, NoLos, TooLow, TooHigh, TooFast, NoIr, NotEmitting }
        internal enum Readiness { Ready, Caution, Blocked }

        internal static float PullDeg(float offDeg, float limitDeg) =>
            offDeg > limitDeg ? offDeg - limitDeg : 0f;

        internal static Readiness Verdict(Need need, Turn turn, float offDeg, float limitDeg,
            float distance, float rMin, float rMax, bool isMissile)
        {
            if (need != Need.None) return need == Need.NotSeen ? Readiness.Caution : Readiness.Blocked;
            if (isMissile && turn == Turn.No) return Readiness.Blocked;
            if (offDeg > limitDeg) return Readiness.Caution;
            if (isMissile && turn == Turn.Tight) return Readiness.Caution;
            if (rMax > 0f && (distance < rMin || distance > rMax)) return Readiness.Caution;
            return Readiness.Ready;
        }

        internal static float LaunchLimitDeg(float minAlignment, float fallbackDeg) =>
            minAlignment > 1f ? minAlignment
            : minAlignment > 0f ? Mathf.Acos(Mathf.Clamp(minAlignment, -1f, 1f)) * Mathf.Rad2Deg
            : fallbackDeg;

        /// <summary>The missile's body-rate limit in rad/s; a term of 0 is no limit (infinity when neither is set).</summary>
        internal static float TurnRate(float maxTurnRateDeg, float gLimit, float speed)
        {
            float rate = float.PositiveInfinity;
            if (maxTurnRateDeg > 0f) rate = maxTurnRateDeg * Mathf.Deg2Rad;
            if (gLimit > 0f) rate = Mathf.Min(rate, 9.81f * gLimit / Mathf.Max(speed, 1f));
            return rate;
        }

        /// <summary>The least distance at which a target theta off the nose can be reached: the turn circle's chord, 2 r sin theta.</summary>
        internal static float TurnNeeds(float offDeg, float speed, float rate)
        {
            if (float.IsInfinity(rate)) return 0f;
            if (!(rate > 0f)) return float.PositiveInfinity;
            return 2f * Mathf.Max(speed, 1f) / rate * Mathf.Sin(Mathf.Clamp(offDeg, 0f, 180f) * Mathf.Deg2Rad);
        }

        internal static Turn TurnVerdict(float distance, float needs)
        {
            if (float.IsNaN(needs)) return Turn.Unknown;
            if (needs <= 0f) return Turn.Ok;
            float margin = distance / needs;
            return margin >= 1.5f ? Turn.Ok : margin >= 1f ? Turn.Tight : Turn.No;
        }

        /// <summary>Seconds to come round to the target at the turn-rate limit.</summary>
        internal static float TurnTime(float offDeg, float rate) =>
            float.IsInfinity(rate) ? 0f : rate > 0f ? Mathf.Clamp(offDeg, 0f, 180f) * Mathf.Deg2Rad / rate : float.PositiveInfinity;

        /// <summary>The first of the game's target requirements this target fails, in the order CombatAI.AnalyzeTarget checks them.</summary>
        internal static Need Requirement(bool seen, float distance, float radarAlt, float speed, float minAltitude, float maxAltitude,
            float maxRange, float maxSpeed, bool irNeeded, bool hasIr, bool radarNeeded, bool emitting, bool losNeeded, bool los)
        {
            if (!seen) return Need.NotSeen;
            float floor = maxRange > 0f ? minAltitude * distance / maxRange : minAltitude;
            if (radarAlt < floor) return Need.TooLow;
            if (maxAltitude > 0f && radarAlt > maxAltitude) return Need.TooHigh;
            if (maxSpeed > 0f && speed > maxSpeed) return Need.TooFast;
            if (irNeeded && !hasIr) return Need.NoIr;
            if (radarNeeded && !emitting) return Need.NotEmitting;
            if (losNeeded && !los) return Need.NoLos;
            return Need.None;
        }

        internal static string Word(Need need)
        {
            switch (need)
            {
                case Need.NotSeen: return "LAST KNOWN";
                case Need.NoLos: return "NO LOS";
                case Need.TooLow: return "TOO LOW";
                case Need.TooHigh: return "TOO HIGH";
                case Need.TooFast: return "TOO FAST";
                case Need.NoIr: return "NO IR";
                case Need.NotEmitting: return "NOT EMITTING";
                default: return null;
            }
        }

        internal static string Word(Turn turn)
        {
            switch (turn)
            {
                case Turn.Ok: return "TURN OK";
                case Turn.Tight: return "TURN TIGHT";
                case Turn.No: return "NO SOLUTION";
                default: return null;
            }
        }

        internal static string AspectWord(int aspect) => aspect == 0 ? "HOT" : aspect == 1 ? "FLANK" : aspect == 2 ? "COLD" : null;

        /// <summary>Show the card when looking well away from the nose, or when the target itself is well off the nose.</summary>
        internal static bool Show(float lookOffNoseDeg, float targetOffNoseDeg) => lookOffNoseDeg > 20f || targetOffNoseDeg > 30f;
    }

    /// <summary>The card's numbers, refreshed at 4 Hz from the portal's shoot solution (the faction's known target position).</summary>
    internal sealed class ArgusEngage
    {
        internal struct Card
        {
            internal bool Valid, Seen, IsAir, IsMissile, Emitting;
            internal float Stamp;           // when it was read (the visor rebuilds its text only then)
            internal string Target, Weapon;
            internal float Distance, Closure, Altitude, OffDeg, LimitDeg, TurnSeconds, TurnNeeds, TargetSpeed, RMin, RNe, RMax;
            internal int Aspect, Ammo;
            internal EngageRules.Turn Turn;
            internal EngageRules.Need Need;
            internal EngageRules.Readiness Readiness;
        }

        struct Agility { internal float GLimit, MaxTurnRate; internal bool Known; }

        static readonly Dictionary<WeaponInfo, Agility> agility = new Dictionary<WeaponInfo, Agility>();
        static readonly AccessTools.FieldRef<Missile, float> gLimitField = Field("gLimit"), maxTurnRateField = Field("maxTurnRate");
        internal const float FallbackLaunchDeg = 30f;
        float next;
        internal Card Current;
        Unit lastTarget;
        WeaponInfo lastWeapon;

        static AccessTools.FieldRef<Missile, float> Field(string name)
        {
            try { return AccessTools.FieldRefAccess<Missile, float>(name); }
            catch { return null; }
        }

        static Agility Of(WeaponInfo weapon)
        {
            if (weapon == null) return default;
            if (agility.TryGetValue(weapon, out var known)) return known;
            var result = new Agility();
            var missile = weapon.weaponPrefab != null ? weapon.weaponPrefab.GetComponent<Missile>() : null;
            if (missile != null && gLimitField != null && maxTurnRateField != null)
                result = new Agility { GLimit = gLimitField(missile), MaxTurnRate = maxTurnRateField(missile), Known = true };
            if (agility.Count > 64) agility.Clear();
            agility[weapon] = result;
            return result;
        }

        internal void Refresh(Aircraft aircraft, in TalosBus.ShootSolution s)
        {
            // Never carry the previous contact's text over to a new icon.
            var station = aircraft?.weaponManager?.currentWeaponStation;
            int liveAmmo = station != null && station.WeaponInfo == s.Weapon ? station.Ammo : -1;
            if (Current.Valid && Time.time < next && Time.time <= s.Expires && s.Target != null && !s.Target.disabled
                && lastTarget == s.Target && lastWeapon == s.Weapon && Current.Seen == s.Seen && Current.Ammo == liveAmmo) return;
            lastTarget = s.Target;
            lastWeapon = s.Weapon;
            next = Time.time + 0.25f;
            Current = default;
            var target = s.Target;
            var weapon = s.Weapon;
            if (aircraft == null || target == null || target.disabled || Time.time > s.Expires || weapon == null) return;
            var origin = aircraft.GlobalPosition().AsVector3();      // the portal's known position is floating-origin independent
            var to = s.Position - origin;
            float distance = to.magnitude;
            if (distance < 1f) return;
            var tr = weapon.targetRequirements;
            float off = Vector3.Angle(aircraft.transform.forward, to);
            bool isMissile = weapon.missile;
            var a = isMissile ? Of(weapon) : default;
            float speed = Mathf.Max(aircraft.speed, 1f);
            float rate = a.Known ? EngageRules.TurnRate(a.MaxTurnRate, a.GLimit, speed) : float.NaN;
            float needs = a.Known ? EngageRules.TurnNeeds(off, speed, rate) : float.NaN;
            bool seen = s.Seen;
            bool emitting = seen && target.HasRadarEmission();
            bool los = !tr.lineOfSight || !seen || target.LineOfSight(aircraft.transform.position, 1000f);
            float limitDeg = EngageRules.LaunchLimitDeg(tr.minAlignment, FallbackLaunchDeg);
            var turn = a.Known ? EngageRules.TurnVerdict(distance, needs) : EngageRules.Turn.Unknown;
            var need = EngageRules.Requirement(seen, distance, target.radarAlt, target.speed, tr.minAltitude, tr.maxAltitude, tr.maxRange,
                tr.maxSpeed, tr.minIR > 0f, seen && target.HasIRSignature(), tr.minRadar > 0f, emitting,
                tr.lineOfSight, los);
            Current = new Card
            {
                Valid = true, Seen = seen,
                IsAir = target is Aircraft || target is Missile,
                IsMissile = isMissile,
                Emitting = emitting,
                Stamp = Time.time,
                Target = target.definition != null ? target.definition.code : target.unitName,
                Weapon = !string.IsNullOrEmpty(weapon.shortName) ? weapon.shortName : weapon.weaponName,
                Distance = distance,
                Closure = s.Closure,
                Altitude = seen ? target.radarAlt : 0f,
                Aspect = s.Aspect,
                Ammo = liveAmmo,
                OffDeg = off,
                LimitDeg = limitDeg,
                Turn = turn,
                TurnSeconds = a.Known ? EngageRules.TurnTime(off, rate) : float.NaN,
                TurnNeeds = needs,
                TargetSpeed = seen ? target.speed : 0f,
                Need = need,
                Readiness = EngageRules.Verdict(need, turn, off, limitDeg, distance, s.RMin, s.RMax, isMissile),
                RMin = s.RMin, RNe = s.RNe, RMax = s.RMax,
            };
        }
    }

    public sealed partial class TalosBus
    {
        internal readonly ArgusEngage Engage = new ArgusEngage();
    }
}
