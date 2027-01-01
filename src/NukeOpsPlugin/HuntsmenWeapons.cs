#if NXF_HUNTSMEN_WEAPONS
using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using UnityEngine;

namespace NukeOps.NX
{
    // Runtime controllers for Huntsman's bespoke weapons (compiled only when NXF_HUNTSMEN_WEAPONS is defined via Data/nx_weapons_<airframe>.json):
    //   - HW_aerospace_craft : Stratos dual-pulse interceptor.
    //   - HW_hypersonic_*    : Helios, Helios-M and Helios-N 2-stage skip-glide; HW_starhammer_rv is the Helios re-entry vehicle.
    //   - HW_ashm            : Sea Wraith sea-skimmer.
    // Archangel and Maul run 100% natively on stock Nuclear Option components with zero runtime hooks.
    // Longspear, Hive + Darts and Shrike II do not ship (director 2026-12-09); their controllers are in git before 2026-12-15.
    internal static class HuntsmenWeapons
    {
        internal const string KeyStratos = "HW_aerospace_craft";
        internal const string KeyHypersonic = "HW_hypersonic_2stage";
        internal const string KeyHypersonicMirv = "HW_hypersonic_mirv";
        internal const string KeyHypersonicNuke = "HW_hypersonic_nuke";
        internal const string KeyHeliosRv = "HW_starhammer_rv";
        internal const string KeyAShM = "HW_ashm";

        static bool IsHypersonicCarrier(string key) =>
            key == KeyHypersonic || key == KeyHypersonicMirv || key == KeyHypersonicNuke;

        internal static bool Broken;

        // Cached reflection for private Missile / Seeker fields (verified against Assembly-CSharp.dll v0.34.1)
        static readonly FieldInfo F_Motors = AccessTools.Field(typeof(Missile), "motors");
        static readonly FieldInfo F_MotorStage = AccessTools.Field(typeof(Missile), "motorStage");
        static readonly FieldInfo F_FinArea = AccessTools.Field(typeof(Missile), "finArea");
        static readonly FieldInfo F_CurrentFinArea = AccessTools.Field(typeof(Missile), "currentFinArea");
        static readonly FieldInfo F_SupersonicDrag = AccessTools.Field(typeof(Missile), "supersonicDrag");
        static readonly FieldInfo F_GLimit = AccessTools.Field(typeof(Missile), "gLimit");
        static readonly FieldInfo F_PierceDamage = AccessTools.Field(typeof(Missile), "pierceDamage");
        static readonly FieldInfo F_BlastYield = AccessTools.Field(typeof(Missile), "blastYield");
        static readonly FieldInfo F_EffectsTransform = AccessTools.Field(typeof(Missile), "effectsTransform");

        static readonly FieldInfo F_SeekerMissile = AccessTools.Field(typeof(MissileSeeker), "missile");
        static readonly FieldInfo F_SeekerTarget = AccessTools.Field(typeof(MissileSeeker), "targetUnit");
        static readonly FieldInfo F_ArhKnownPos = AccessTools.Field(typeof(ARHSeeker), "knownPos");
        static readonly FieldInfo F_ArhKnownVel = AccessTools.Field(typeof(ARHSeeker), "knownVel");
        static readonly FieldInfo F_ArhGuidance = AccessTools.Field(typeof(ARHSeeker), "guidance");

        static readonly FieldInfo F_OptKnownPos = AccessTools.Field(typeof(OpticalSeeker), "knownPos");
        static readonly FieldInfo F_OptKnownVel = AccessTools.Field(typeof(OpticalSeeker), "knownVel");
        static readonly FieldInfo F_OptLoftAmount = AccessTools.Field(typeof(OpticalSeeker), "loftAmount");

        // Helios and Helios-N, unchanged: in the faction's database at all (they have their own seeker inside 25 km)
        static bool Tracked(FactionHQ hq, Unit u) => hq != null && (hq.IsTargetBeingTracked(u) || hq.trackingDatabase.ContainsKey(u.persistentID));

        // What our side knows of a unit (NOMNOM policy 4, as HuntsmenContacts): live while it is observed, then its last known position, standing still.
        static bool Known(FactionHQ hq, Unit u, out GlobalPosition pos, out Vector3 vel, out bool live)
        {
            pos = default; vel = Vector3.zero; live = false;
            if (u == null) return false;
            if (hq != null && u.NetworkHQ != hq)
            {
                if (!hq.trackingDatabase.TryGetValue(u.persistentID, out var track) || track == null) return false;
                live = track.Observed();
                if (!live) { pos = track.GetPosition(); return true; }
            }
            live = true;
            pos = u.GlobalPosition();
            if (u.rb != null) vel = u.rb.velocity;
            return true;
        }

        static readonly FieldInfo F_CmKnownPos = AccessTools.Field(typeof(OpticalSeekerCruiseMissile), "knownPos");
        static readonly FieldInfo F_CmAimPos = AccessTools.Field(typeof(OpticalSeekerCruiseMissile), "aimPos");
        static readonly FieldInfo F_CmGuidance = AccessTools.Field(typeof(OpticalSeekerCruiseMissile), "guidance");
        static readonly FieldInfo F_CmFinsDeployed = AccessTools.Field(typeof(OpticalSeekerCruiseMissile), "finsDeployed");
        static readonly FieldInfo F_CmAltitudeTarget = AccessTools.Field(typeof(OpticalSeekerCruiseMissile), "altitudeTarget");
        static readonly FieldInfo F_CmTargetHQAtLaunch = AccessTools.Field(typeof(OpticalSeekerCruiseMissile), "targetHQAtLaunch");
        static readonly FieldInfo F_CmTargetPart = AccessTools.Field(typeof(OpticalSeekerCruiseMissile), "targetPart");

        static FieldInfo F_MotorTopSpeed;
        static FieldInfo F_MotorFuelMass;
        static FieldInfo F_MotorDelayTimer;

        // =========================================================================
        // HELIOS-M TARGETS: what the faction knows, for HeliosRules to share out
        // =========================================================================
        static readonly List<HeliosRvController> LiveRvs = new List<HeliosRvController>();
        static readonly List<HeliosTarget> TargetBuf = new List<HeliosTarget>(64);
        static readonly List<Unit> TargetUnits = new List<Unit>(64);
        static Aircraft salvoAircraft;
        static List<Unit> salvoLocks;
        static float salvoTime;

        // Counted from the RVs in flight, so one that is shot down, or retasked, frees its target at once.
        static int Inbound(FactionHQ hq, Unit u)
        {
            int n = 0;
            for (int i = LiveRvs.Count - 1; i >= 0; i--)
            {
                var rv = LiveRvs[i];
                if (rv == null || rv.Dead) LiveRvs.RemoveAt(i);
                else if (rv.Target == u && rv.Side == hq) n++;
            }
            return n;
        }

        static HeliosKind KindOf(Unit u)
        {
            if (u is Ship) return HeliosKind.Ship;
            if (u is Aircraft) return HeliosKind.Ground;        // a parked one
            if (u.definition != null && u.definition.typeIdentity.radar > 0) return HeliosKind.AirDefence;
            var stations = u.weaponStations;
            for (int i = 0; stations != null && i < stations.Count; i++)
            {
                var info = stations[i]?.WeaponInfo;
                if (info != null && info.effectiveness.antiAir > 0.2f) return HeliosKind.AirDefence;
            }
            return HeliosKind.Ground;
        }

        static void AddTarget(FactionHQ hq, Unit u, int lockRank, GlobalPosition around, float radius, Predicate<GlobalPosition> reachable)
        {
            if (u == null || u.disabled || u is Missile || u is Scenery || (hq != null && u.NetworkHQ == hq) || TargetUnits.Contains(u)) return;
            if (!Known(hq, u, out var pos, out var vel, out bool live)) return;
            // picked by the missile: hostile, never a neutral, and tracked now or seen lately standing still
            if (lockRank < 0 && (u.NetworkHQ == null || (!live && !HeliosWatch.Remembered(hq, u)))) return;
            if (vel.sqrMagnitude > 60f * 60f) return;
            float distance = (pos - around).magnitude;
            if (distance > radius || (reachable != null && !reachable(pos))) return;
            TargetUnits.Add(u);
            TargetBuf.Add(new HeliosTarget { lockRank = lockRank, kind = KindOf(u), value = u.definition != null ? u.definition.value : 0f,
                distance = distance, inbound = Inbound(hq, u), remembered = !live });
        }

        // Fills TargetBuf / TargetUnits: the missile's own lock, the pilot's other locks, then the hostile units tracked now or remembered.
        static void GatherTargets(FactionHQ hq, Unit own, List<Unit> locks, GlobalPosition around, float radius, Predicate<GlobalPosition> reachable)
        {
            TargetBuf.Clear();
            TargetUnits.Clear();
            AddTarget(hq, own, 0, around, radius, reachable);
            for (int i = 0; locks != null && i < locks.Count; i++) AddTarget(hq, locks[i], i + 1, around, radius, reachable);
            if (hq == null) return;
            foreach (var pair in hq.trackingDatabase)
                if (pair.Value != null && pair.Value.TryGetUnit(out var u)) AddTarget(hq, u, -1, around, radius, reachable);
        }

        /// <summary>The pilot's trigger with several locks (SalvoLocks): one Helios-M per group of up to six near each other, not one per lock.</summary>
        internal static List<Unit> HeliosSalvo(Aircraft ac, WeaponInfo info, List<Unit> locks)
        {
            if (Broken || info == null || info.weaponPrefab == null || KeyOf(info.weaponPrefab.GetComponent<Missile>()) != KeyHypersonicMirv) return locks;
            salvoAircraft = ac;
            salvoLocks = new List<Unit>(locks);
            salvoTime = Time.time;
            var units = new List<Unit>();
            var x = new List<float>();
            var z = new List<float>();
            foreach (var u in locks)
            {
                if (u == null || u.disabled || !Known(ac.NetworkHQ, u, out var pos, out _, out _)) continue;
                var at = pos.AsVector3();
                units.Add(u); x.Add(at.x); z.Add(at.z);
            }
            if (units.Count == 0) return locks;
            return HeliosRules.Missiles(x, z, HeliosRules.RvCount).ConvertAll(i => units[i]);
        }

        // The locks a Helios-M leaves with: the salvo's own copy where it was fired, else the launcher's list (the game sends it to the server).
        static List<Unit> LocksAtLaunch(Unit owner, Unit target)
        {
            if (!(owner is Aircraft ac)) return null;
            if (ac == salvoAircraft && salvoLocks != null && Time.time - salvoTime < 15f && salvoLocks.Contains(target)) return new List<Unit>(salvoLocks);
            var list = ac.weaponManager != null ? ac.weaponManager.GetTargetList() : null;
            return list != null ? new List<Unit>(list) : null;
        }

        internal static string KeyOf(Missile m) => m != null && m.definition != null ? m.definition.jsonKey : null;

        internal static void Apply(Harmony harmony)
        {
            try
            {
                if (F_Motors != null && F_Motors.FieldType.IsArray)
                {
                    var elemT = F_Motors.FieldType.GetElementType();
                    F_MotorTopSpeed = AccessTools.Field(elemT, "topSpeed");
                    F_MotorFuelMass = AccessTools.Field(elemT, "fuelMass");
                    F_MotorDelayTimer = AccessTools.Field(elemT, "delayTimer");
                }

                var arhInit = AccessTools.Method(typeof(ARHSeeker), "Initialize");
                var arhSeek = AccessTools.Method(typeof(ARHSeeker), "Seek");
                var mFixed = AccessTools.Method(typeof(Missile), "FixedUpdate");
                var mDisappear = AccessTools.Method(typeof(Missile), "Disappear");
                var mDisabled = AccessTools.Method(typeof(Missile), "UnitDisabled");
                var optInit = AccessTools.Method(typeof(OpticalSeeker), "Initialize");
                var optSeek = AccessTools.Method(typeof(OpticalSeeker), "Seek");
                var optSlow = AccessTools.Method(typeof(OpticalSeeker), "SlowChecks");
                var cmInit = AccessTools.Method(typeof(OpticalSeekerCruiseMissile), "Initialize");
                var cmSeek = AccessTools.Method(typeof(OpticalSeekerCruiseMissile), "Seek");

                if (arhInit != null) harmony.Patch(arhInit, postfix: new HarmonyMethod(typeof(HuntsmenWeapons), nameof(AfterArhInit)));
                if (arhSeek != null) harmony.Patch(arhSeek, postfix: new HarmonyMethod(typeof(HuntsmenWeapons), nameof(AfterArhSeek)));
                if (mFixed != null) harmony.Patch(mFixed, prefix: new HarmonyMethod(typeof(HuntsmenWeapons), nameof(BeforeMissileFixed)));
                if (mDisappear != null) harmony.Patch(mDisappear, postfix: new HarmonyMethod(typeof(HuntsmenWeapons), nameof(AfterMissileDisappear)));
                if (mDisabled != null) harmony.Patch(mDisabled, postfix: new HarmonyMethod(typeof(HuntsmenWeapons), nameof(AfterMissileDisabled)));
                if (optInit != null) harmony.Patch(optInit, postfix: new HarmonyMethod(typeof(HuntsmenWeapons), nameof(AfterOpticalInit)));
                if (optSeek != null) harmony.Patch(optSeek, prefix: new HarmonyMethod(typeof(HuntsmenWeapons), nameof(BeforeOpticalSeek)), postfix: new HarmonyMethod(typeof(HuntsmenWeapons), nameof(AfterOpticalSeek)));
                if (optSlow != null) harmony.Patch(optSlow, prefix: new HarmonyMethod(typeof(HuntsmenWeapons), nameof(BeforeOpticalSlowChecks)));
                if (cmInit != null) harmony.Patch(cmInit, postfix: new HarmonyMethod(typeof(HuntsmenWeapons), nameof(AfterCruiseInit)));
                if (cmSeek != null) harmony.Patch(cmSeek, prefix: new HarmonyMethod(typeof(HuntsmenWeapons), nameof(BeforeCruiseSeek)));

                Plugin.Log.LogInfo("Huntsmen weapons runtime controllers active (Stratos, Sea Wraith, Helios)");
            }
            catch (Exception e)
            {
                Broken = true;
                Plugin.Log.LogError($"Huntsmen weapons: patch failed ({e.GetType().Name}: {e.Message})");
            }
        }

        static void AfterArhInit(ARHSeeker __instance, Unit target, GlobalPosition aimpoint)
        {
            if (Broken) return;
            try
            {
                var m = F_SeekerMissile?.GetValue(__instance) as Missile;
                if (KeyOf(m) != KeyStratos) return;
                var sc = m.GetComponent<StratosController>() ?? m.gameObject.AddComponent<StratosController>();
                sc.Setup(m, __instance, target, aimpoint);
            }
            catch (Exception e) { Plugin.Log.LogWarning("Stratos Init: " + e.Message); }
        }

        static void BeforeMissileFixed(Missile __instance)
        {
            if (Broken) return;
            try
            {
                if (!__instance.LocalSim) return;
                string key = KeyOf(__instance);
                if (key == KeyStratos)
                {
                    var sc = __instance.GetComponent<StratosController>();
                    if (sc != null) sc.OnFixedUpdate();
                }
                else if (IsHypersonicCarrier(key))
                {
                    var hc = __instance.GetComponent<HypersonicController>();
                    if (hc != null) hc.OnFixedUpdate();
                }
                else if (key == KeyHeliosRv)
                {
                    var rv = __instance.GetComponent<HeliosRvController>();
                    if (rv != null) rv.OnFixedUpdate();
                }
            }
            catch (Exception e) { Quiet.Note("Huntsmen weapons: missile update", e); }
        }

        static void AfterArhSeek(ARHSeeker __instance)
        {
            if (Broken) return;
            try
            {
                var m = F_SeekerMissile?.GetValue(__instance) as Missile;
                if (m == null || !m.LocalSim) return;
                if (KeyOf(m) != KeyStratos) return;
                var sc = m.GetComponent<StratosController>();
                if (sc != null) sc.HandleSeek();
            }
            catch (Exception e) { Quiet.Note("Huntsmen weapons: Stratos seeker", e); }
        }

        // =========================================================================
        // 2. OPTICAL SEEKER HOOKS (Helios and its re-entry vehicle)
        // =========================================================================
        static void AfterOpticalInit(OpticalSeeker __instance, Unit target, GlobalPosition aimpoint)
        {
            if (Broken) return;
            try
            {
                var m = F_SeekerMissile?.GetValue(__instance) as Missile;
                string key = KeyOf(m);
                if (IsHypersonicCarrier(key))
                {
                    var hc = m.GetComponent<HypersonicController>() ?? m.gameObject.AddComponent<HypersonicController>();
                    hc.Setup(m, __instance, target, aimpoint);
                }
                else if (key == KeyHeliosRv)
                {
                    var rv = m.GetComponent<HeliosRvController>() ?? m.gameObject.AddComponent<HeliosRvController>();
                    rv.BindSeeker(m, __instance, target, aimpoint);
                }
            }
            catch (Exception e) { Quiet.Note("Huntsmen weapons: seeker setup", e); }
        }

        static bool BeforeOpticalSeek(OpticalSeeker __instance)
        {
            if (Broken) return true;
            try
            {
                var m = F_SeekerMissile?.GetValue(__instance) as Missile;
                if (m == null || !m.LocalSim) return true;
                if (KeyOf(m) == KeyHeliosRv)
                {
                    var rv = m.GetComponent<HeliosRvController>();
                    if (rv != null)
                    {
                        rv.HandleSeek();
                        return false; // bypass stock OpticalSeeker's 10m cone so it never drops or overwrites datalink guidance
                    }
                }
            }
            catch (Exception e) { Quiet.Note("Huntsmen weapons: Helios seeker", e); }
            return true;
        }

        static void AfterOpticalSeek(OpticalSeeker __instance)
        {
            if (Broken) return;
            try
            {
                var m = F_SeekerMissile?.GetValue(__instance) as Missile;
                if (m == null || !m.LocalSim) return;
                string key = KeyOf(m);
                if (IsHypersonicCarrier(key))
                {
                    var hc = m.GetComponent<HypersonicController>();
                    if (hc != null) hc.HandleSeek();
                }
            }
            catch (Exception e) { Quiet.Note("Huntsmen weapons: seeker update", e); }
        }

        static bool BeforeOpticalSlowChecks(OpticalSeeker __instance)
        {
            if (Broken) return true;
            try
            {
                var m = F_SeekerMissile?.GetValue(__instance) as Missile;
                if (m == null) return true;
                string key = KeyOf(m);
                if (IsHypersonicCarrier(key))
                {
                    if (!m.IsTangible() && m.timeSinceSpawn > 1.2f)
                        m.SetTangible(true);
                    if (!m.IsArmed() && m.timeSinceSpawn > 3.0f)
                        m.Arm();
                    // Never prematurely self-destruct during stratospheric climb/skip-glide coast
                    if (m.timeSinceSpawn > 240f || (m.timeSinceSpawn > 35f && m.speed < 220f))
                        m.Detonate(m.rb != null ? m.rb.velocity : Vector3.zero, false, false);
                    return false;
                }
                else if (key == KeyHeliosRv)
                {
                    if (!m.IsTangible() && m.timeSinceSpawn > 0.25f)
                        m.SetTangible(true);
                    if (!m.IsArmed() && m.timeSinceSpawn > 0.45f)
                        m.Arm();
                    if (m.timeSinceSpawn > 90f || (m.timeSinceSpawn > 6f && m.speed < 180f))
                        m.Detonate(m.rb != null ? m.rb.velocity : Vector3.zero, false, false);
                    return false;
                }
            }
            catch (Exception e) { Quiet.Note("Huntsmen weapons: slow checks", e); }
            return true;
        }

        // =========================================================================
        // 3. CRUISE SEEKER HOOKS (Sea Wraith)
        // =========================================================================
        static void AfterCruiseInit(OpticalSeekerCruiseMissile __instance, Unit target, GlobalPosition aimpoint)
        {
            if (Broken) return;
            try
            {
                var m = F_SeekerMissile?.GetValue(__instance) as Missile;
                if (KeyOf(m) == KeyAShM)
                {
                    // Lower base cruise altitude from 10 m to 5 m so even early pre-coordination cruise hugs the sea
                    F_CmAltitudeTarget?.SetValue(__instance, SeaWraithRules.SeaCruiseAlt);
                    var a = m.GetComponent<AShMController>() ?? m.gameObject.AddComponent<AShMController>();
                    a.Setup(m, __instance, target, aimpoint);
                }
            }
            catch (Exception e) { Plugin.Log.LogWarning("Cruise Init: " + e.Message); }
        }

        static bool BeforeCruiseSeek(OpticalSeekerCruiseMissile __instance)
        {
            if (Broken) return true;
            try
            {
                var m = F_SeekerMissile?.GetValue(__instance) as Missile;
                if (KeyOf(m) == KeyAShM)
                {
                    var a = m.GetComponent<AShMController>();
                    if (a != null && a.HandleSeek()) return false;
                }
            }
            catch (Exception e) { Quiet.Note("Huntsmen weapons: anti-ship seeker", e); }
            return true;
        }

        // =========================================================================
        // 4. STRATOS (HW_aerospace_craft) — Dual-Pulse Anti-Stealth / Anti-Missile Interceptor
        // =========================================================================
        static void AfterMissileDisappear(Missile __instance)
        {
            if (Broken) return;
            try { StopStratosFlames(__instance); } catch (Exception e) { Quiet.Note("Huntsmen weapons: Stratos flames", e); }
        }

        static void AfterMissileDisabled(Missile __instance, bool newState)
        {
            if (Broken || !newState) return;
            try { StopStratosFlames(__instance); } catch (Exception e) { Quiet.Note("Huntsmen weapons: Stratos flames", e); }
        }

        static void StopStratosFlames(Missile m)
        {
            if (m == null || KeyOf(m) != KeyStratos) return;
            ClearFlamesUnder(m.transform);
            if (F_EffectsTransform?.GetValue(m) is Transform fx && fx != null && !fx.IsChildOf(m.transform))
                ClearFlamesUnder(fx);
        }

        static void ClearFlamesUnder(Transform root)
        {
            var systems = root.GetComponentsInChildren<ParticleSystem>(true);
            for (int i = 0; i < systems.Length; i++)
            {
                var ps = systems[i];
                if (ps == null) continue;
                bool isSmoke = ps.name.IndexOf("smoke", StringComparison.OrdinalIgnoreCase) >= 0;
                ps.Stop(false, isSmoke ? ParticleSystemStopBehavior.StopEmitting : ParticleSystemStopBehavior.StopEmittingAndClear);
            }
            var lights = root.GetComponentsInChildren<Light>(true);
            for (int i = 0; i < lights.Length; i++)
            {
                if (lights[i] != null) lights[i].enabled = false;
            }
        }

        sealed class StratosController : MonoBehaviour
        {
            Missile missile;
            ARHSeeker seeker;
            bool pulse2Fired;
            float launchDist;

            public void Setup(Missile m, ARHSeeker s, Unit target, GlobalPosition aim)
            {
                missile = m;
                seeker = s;
                GlobalPosition tPos = target != null ? target.GlobalPosition() : aim;
                launchDist = Vector3.Distance(m.GlobalPosition() - tPos, Vector3.zero);
                SetPulse2Delay(18f);
            }

            void SetPulse2Delay(float val)
            {
                if (F_Motors == null || F_MotorDelayTimer == null || missile == null) return;
                var arr = F_Motors.GetValue(missile) as Array;
                if (arr != null && arr.Length > 1)
                {
                    var m1 = arr.GetValue(1);
                    if (m1 != null) F_MotorDelayTimer.SetValue(m1, val);
                }
            }

            public void OnFixedUpdate()
            {
                if (missile == null || missile.disabled || missile.rb == null) return;
                int stage = F_MotorStage != null ? (int)F_MotorStage.GetValue(missile) : 0;
                if (stage == 0 || pulse2Fired) return;

                GlobalPosition mPos = missile.GlobalPosition();
                GlobalPosition kPos = seeker != null && F_ArhKnownPos != null ? (GlobalPosition)F_ArhKnownPos.GetValue(seeker) : mPos + missile.transform.forward * 15000f;
                Vector3 kVel = seeker != null && F_ArhKnownVel != null ? (Vector3)F_ArhKnownVel.GetValue(seeker) : Vector3.zero;
                Vector3 rel = kPos - mPos;
                float dist = rel.magnitude;
                Vector3 relVel = kVel - missile.rb.velocity;
                float vc = Mathf.Max(-Vector3.Dot(relVel, dist > 1f ? rel / dist : missile.transform.forward), Mathf.Max(missile.speed * 0.5f, 200f));
                float tGo = dist / vc;

                // Fire terminal second pulse inside 11 km or 4.5 s to intercept (or if slowing down during long coast)
                if (dist <= 11500f || tGo <= 4.5f || missile.speed < 520f || missile.timeSinceSpawn >= 22f)
                {
                    pulse2Fired = true;
                    SetPulse2Delay(0f);
                    F_GLimit?.SetValue(missile, 65f);
                }
                else
                {
                    SetPulse2Delay(0.15f);
                }
            }

            public void HandleSeek()
            {
                if (missile == null || seeker == null || missile.rb == null) return;
                if (F_ArhGuidance != null && !(bool)F_ArhGuidance.GetValue(seeker)) return;

                GlobalPosition mPos = missile.GlobalPosition();
                GlobalPosition kPos = F_ArhKnownPos != null ? (GlobalPosition)F_ArhKnownPos.GetValue(seeker) : mPos + missile.transform.forward * 10000f;
                Vector3 kVel = F_ArhKnownVel != null ? (Vector3)F_ArhKnownVel.GetValue(seeker) : Vector3.zero;
                Vector3 rel = kPos - mPos;
                float dist = rel.magnitude;
                if (dist < 10f) return;

                Vector3 mVel = missile.rb.velocity;
                float spd = Mathf.Max(mVel.magnitude, 80f);
                Vector3 relVel = kVel - mVel;
                float vc = Mathf.Max(-Vector3.Dot(relVel, rel / dist), spd * 0.5f);
                float tGo = dist / Mathf.Max(vc, 100f);

                // Midcourse gentle high-altitude loft on >22 km shots; direct 65G ZEM-APN in endgame or close anti-missile shots
                if (!pulse2Fired && launchDist > 22000f && dist > 14000f && tGo > 9f)
                {
                    Vector3 horiz = new Vector3(rel.x, 0f, rel.z);
                    float hDist = Mathf.Max(horiz.magnitude, 1f);
                    Vector3 hDir = horiz / hDist;
                    float targetAlt = Mathf.Min(Mathf.Max(mPos.y, kPos.y) + 5500f, 16000f);
                    float yPred = mPos.y + mVel.y * 2.5f;
                    float gammaCmd = Mathf.Clamp((targetAlt - yPred) / 3800f, -0.08f, 0.35f);
                    gammaCmd = Mathf.Max(gammaCmd, Mathf.Atan2(rel.y, hDist));
                    Vector3 aimDir = (hDir * Mathf.Cos(gammaCmd) + Vector3.up * Mathf.Sin(gammaCmd)).normalized;
                    missile.SetAimpoint(mPos + aimDir * 8000f, kVel);
                    return;
                }

                // High-G terminal ZEM-APN for stealth fighters and supersonic/hypersonic missile intercepts
                float tEff = Mathf.Min(tGo, 10f);
                Vector3 zem = rel + relVel * tEff;
                Vector3 vDir = mVel / spd;
                Vector3 zemPerp = zem - Vector3.Dot(zem, vDir) * vDir;
                Vector3 aCmd = (4.5f * zemPerp) / Mathf.Max(tEff * tEff, 0.16f) + Vector3.up * 9.81f;
                aCmd -= Vector3.Dot(aCmd, vDir) * vDir;
                float maxA = (pulse2Fired ? 65f : 42f) * 9.81f;
                if (aCmd.magnitude > maxA) aCmd = aCmd.normalized * maxA;
                Vector3 desiredDir = (mVel + aCmd * Mathf.Min(tEff * 0.35f, 1.2f)).normalized;
                missile.SetAimpoint(mPos + desiredDir * Mathf.Min(dist, 8000f), kVel);
            }
        }

        // =========================================================================
        // 5. HYPERSONIC 2-STAGE (HW_hypersonic_2stage) — 2-Stage Stratospheric Skip-Glide (15-28 km) + Steep Vertical Plunge
        // =========================================================================
        sealed class HypersonicController : MonoBehaviour, IDamageable
        {
            Missile missile;
            OpticalSeeker seeker;
            GlobalPosition lastKnownPos;
            Vector3 lastKnownVel;
            float targetRadius = 10f;
            DamageableIndex dmgId;
            bool registered;
            bool separated;
            bool diving;
            bool isMirv;
            bool mirvDispensed;
            float launchHorizDist;
            float launchAlt;
            float skipLowAlt;
            float skipHighAlt;
            float skipCycles;
            float diveStartFrac;
            float maxClimbRad;
            Vector3 smoothedAimDir;
            Transform rearBooster;
            Unit ownLock;
            List<Unit> locks;

            public void Setup(Missile m, OpticalSeeker s, Unit target, GlobalPosition aim)
            {
                missile = m;
                seeker = s;
                string key = KeyOf(m);
                isMirv = (key == KeyHypersonicMirv);
                lastKnownPos = target != null ? target.GlobalPosition() : aim;
                lastKnownVel = target != null && target.rb != null ? target.rb.velocity : Vector3.zero;
                if (isMirv)
                {
                    ownLock = target;
                    lastKnownPos = Known(m.NetworkHQ, target, out var kp, out var kv, out _) ? kp : aim;
                    lastKnownVel = kv;
                }
                targetRadius = target != null ? Mathf.Clamp(target.maxRadius, 6f, 45f) : 10f;
                rearBooster = FindChild(m.transform, key + "_rear") ?? FindChild(m.transform, "HW_hypersonic_2stage_rear");

                GlobalPosition mPos = m.GlobalPosition();
                Vector3 d0 = lastKnownPos - mPos;
                launchHorizDist = Mathf.Max(new Vector2(d0.x, d0.z).magnitude, 12000f);
                launchAlt = Mathf.Max(mPos.y, 100f);

                // Smooth, physically graceful skip-glide envelope (each skip wavelength >= 34 km — zero janky short-range porpoising!):
                //   < 55 km  : single clean high-loft ballistic arc (14..18 km apogee) -> smooth vertical plunge
                //   55..105 km: 1.5..2 smooth upper-atmosphere skips (15..24 km) -> smooth vertical plunge
                //   > 105 km : 2.5..3 smooth upper-atmosphere skips (15..28 km) -> smooth vertical plunge
                float rangeFrac = Mathf.Clamp01((launchHorizDist - 25000f) / 100000f);
                skipLowAlt = Mathf.Lerp(12000f, 15000f, rangeFrac);
                skipHighAlt = Mathf.Lerp(15500f, 28000f, rangeFrac);
                skipCycles = launchHorizDist >= 115000f ? 2.5f : (launchHorizDist >= 60000f ? 1.5f : 0.0f);
                diveStartFrac = Mathf.Lerp(0.42f, 0.20f, rangeFrac);
                maxClimbRad = Mathf.Deg2Rad * Mathf.Lerp(52f, 44f, rangeFrac);
                smoothedAimDir = m.transform.forward;

                // Give Stage-1 clean snapshot turn authority + realistic hypersonic plasma RCS & value >= 6.5 so StratoLance R9 (minValue=5) locks & fires!
                F_GLimit?.SetValue(m, 45f);
                m.SetTorque(9.5f, 115f);
                m.ModifyRCS(0.18f); // plasma-sheathed hypersonic missile is trackable by long-range SAM radar (StratoLance)
                if (m.definition != null && m.definition.value < 6.5f)
                    m.definition.value = isMirv ? 8.0f : 6.5f;
                if (key == KeyHypersonic)
                {
                    F_PierceDamage?.SetValue(m, 14000f);
                    F_BlastYield?.SetValue(m, 450f);
                }

                if (!registered)
                {
                    dmgId = m.RegisterDamageable(this);
                    registered = true;
                }
            }

            Vector3 ComputeSkipGlideDir(GlobalPosition mPos, Vector3 mVel, Vector3 hDir, float hDist, float remFrac)
            {
                float spd = Mathf.Max(mVel.magnitude, 250f);
                // Single continuous analytical profile from progress = 0 (launch) -> 1 (dive entry): ZERO phase-switch jumps!
                float prog = Mathf.Clamp01(Mathf.InverseLerp(1.0f, diveStartFrac, remFrac));
                float targetAlt;
                if (skipCycles <= 0.01f)
                {
                    // Short-range (< 60 km): smooth bell-shaped high-loft arc peaking at prog = 0.55
                    float bell = Mathf.Sin(prog * Mathf.PI * 0.85f);
                    targetAlt = Mathf.Lerp(launchAlt, skipHighAlt, Mathf.Pow(Mathf.Clamp01(bell), 0.75f));
                }
                else
                {
                    // Medium/Long-range: smooth Hermite climb into 1.5-2.5 gentle sinusoidal skips (15..28 km),
                    // ending cleanly near a high crest right before the vertical plunge
                    float climbEnv = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(0.0f, 0.26f, prog));
                    float skipU = Mathf.Clamp01(Mathf.InverseLerp(0.22f, 1.0f, prog));
                    float midAlt = 0.5f * (skipLowAlt + skipHighAlt);
                    float ampAlt = 0.5f * (skipHighAlt - skipLowAlt);
                    // Starts at +1 crest, dips smoothly to -1 (15 km), crests back to +1 (28 km)
                    float waveAlt = midAlt + ampAlt * Mathf.Cos(skipU * skipCycles * 2f * Mathf.PI);
                    targetAlt = Mathf.Lerp(launchAlt + 2500f, waveAlt, climbEnv);
                }

                float yPred = mPos.y + mVel.y * 3.0f;
                float altErr = targetAlt - yPred;
                float lookHoriz = Mathf.Clamp(spd * 5.2f, 5500f, Mathf.Max(hDist * 0.40f, 5500f));
                float maxUp = prog < 0.22f ? maxClimbRad : 0.34f; // gentle +-19 deg undulations during skip-glide!
                float pitchCmd = Mathf.Clamp(Mathf.Atan2(altErr, lookHoriz), -0.34f, maxUp);
                return (hDir * Mathf.Cos(pitchCmd) + Vector3.up * Mathf.Sin(pitchCmd)).normalized;
            }

            void RefreshTarget()
            {
                if (missile == null || seeker == null) return;
                // Helios-M has no seeker of its own: it flies on what our side knows, and to the last known position when the track is lost
                if (isMirv)
                {
                    if (ownLock == null) ownLock = F_SeekerTarget?.GetValue(seeker) as Unit;
                    lastKnownVel = Vector3.zero;
                    if (ownLock != null && !ownLock.disabled && Known(missile.NetworkHQ, ownLock, out var pos, out var vel, out _))
                    {
                        lastKnownPos = pos;
                        lastKnownVel = vel;
                    }
                    return;
                }
                Unit tgt = F_SeekerTarget?.GetValue(seeker) as Unit;
                if (tgt != null && !tgt.disabled)
                {
                    bool tracked = Tracked(missile.NetworkHQ, tgt);
                    if (tracked || missile.NetworkHQ == null || Vector3.Distance(tgt.GlobalPosition() - missile.GlobalPosition(), Vector3.zero) < 25000f)
                    {
                        lastKnownPos = tgt.GlobalPosition();
                        lastKnownVel = tgt.rb != null ? tgt.rb.velocity : Vector3.zero;
                        targetRadius = Mathf.Clamp(tgt.maxRadius, 6f, 45f);
                        return;
                    }
                }
                if (F_OptKnownPos != null)
                {
                    var kp = (GlobalPosition)F_OptKnownPos.GetValue(seeker);
                    if (kp != default) lastKnownPos = kp;
                }
                if (F_OptKnownVel != null)
                    lastKnownVel = (Vector3)F_OptKnownVel.GetValue(seeker);
            }

            public void OnFixedUpdate()
            {
                if (missile == null || missile.disabled || missile.rb == null) return;
                if (!missile.IsTangible() && missile.timeSinceSpawn >= 1.2f)
                    missile.SetTangible(true);
                if (!missile.IsArmed() && missile.timeSinceSpawn >= 3.0f)
                    missile.Arm();
                RefreshTarget();
                if (isMirv && locks == null) locks = LocksAtLaunch(missile.owner, ownLock) ?? new List<Unit>();

                // Trigger Stage-1 booster separation cleanly as Stage 1 burns out (0.4 s delay + 13.0 s burn)
                if (!separated && missile.IsServer && missile.timeSinceSpawn >= 13.45f)
                {
                    PerformStageSeparationServer();
                    missile.Damage(dmgId, new DamageInfo(0f, 0f, 0f, 60f)); // MP-sync rear booster detach
                }

                // Helios-M (MIRV-6): dispense 6 datalink-only kinetic RVs ONLY once pitched over & aligned onto the target area
                // (so RVs inherit a clean nose-down dive vector instead of off-axis boost velocity!)
                if (isMirv && !mirvDispensed && missile.IsServer && missile.timeSinceSpawn > 5.0f)
                {
                    Vector3 toTgt = lastKnownPos - missile.GlobalPosition();
                    float distToTgt = toTgt.magnitude;
                    Vector3 curVel = missile.rb.velocity;
                    float alignDeg = curVel.sqrMagnitude > 100f ? Vector3.Angle(curVel, toTgt) : 180f;
                    bool alignedWindow = diving && distToTgt <= 17500f && alignDeg <= 14f;
                    bool emergencyFloor = distToTgt <= 7000f;
                    if (alignedWindow || emergencyFloor)
                    {
                        try { DispenseMirvServer(); }
                        catch (Exception e) { Plugin.Log.LogError("Helios-M dispense: " + e); }
                        return;
                    }
                }

                // Mach ~6.6 governor (2250 m/s): genuinely hypersonic while giving StratoLance R9 (1392 m/s) a real intercept window!
                float cap = 2250f;
                if (F_Motors != null && F_MotorStage != null && F_MotorTopSpeed != null)
                {
                    var arr = F_Motors.GetValue(missile) as Array;
                    int stage = (int)F_MotorStage.GetValue(missile);
                    if (arr != null && stage >= 0 && stage < arr.Length)
                    {
                        var motor = arr.GetValue(stage);
                        if (motor != null) F_MotorTopSpeed.SetValue(motor, cap);
                    }
                }
                float spd = missile.speed;
                float featherStart = 0.96f * cap;
                float thr = spd <= featherStart ? 1f : Mathf.Clamp01((cap - spd) / Mathf.Max(cap - featherStart, 1f));
                missile.SetThrottle(thr);

                // Direct DACS / RCS divert trim in thin stratospheric air + terminal precision steering
                GlobalPosition mPos = missile.GlobalPosition();
                Vector3 rel = lastKnownPos - mPos;
                float dist = rel.magnitude;
                Vector3 mVel = missile.rb.velocity;
                float vMag = mVel.magnitude;

                if (missile.timeSinceSpawn > 0.45f && vMag > 60f)
                {
                    Vector3 vDir = mVel / vMag;
                    Vector3 horiz = new Vector3(rel.x, 0f, rel.z);
                    float hDist = Mathf.Max(horiz.magnitude, 1f);
                    Vector3 hDir = horiz / hDist;
                    float remFrac = Mathf.Clamp01(hDist / launchHorizDist);

                    // Full-envelope DACS / TVC divert:
                    //   - Early snapshot boost (0.45s -> skipStart): aggressive 38G azimuth snap + steep vertical pop-up climb!
                    //   - Midcourse skip-glide: 28G DACS wave shaping (15 km bounce <-> 28 km crest)
                    //   - Terminal plunge: 45G ZEM-APN pitch-over & pinpoint dive
                    Vector3 relVel = lastKnownVel - mVel;
                    float vc = Mathf.Max(-Vector3.Dot(relVel, rel / Mathf.Max(dist, 1f)), vMag * 0.55f);
                    float tGo = Mathf.Clamp(dist / Mathf.Max(vc, 150f), 0.04f, 35f);

                    Vector3 aDivert;
                    if (diving)
                    {
                        // Exact 3D ZEM-APN with gravity compensation straight into target center
                        Vector3 zem = rel + relVel * tGo;
                        Vector3 zemPerp = zem - Vector3.Dot(zem, vDir) * vDir;
                        aDivert = (5.5f * zemPerp) / Mathf.Max(tGo * tGo, 0.008f) + Vector3.up * 9.81f;
                        aDivert -= Vector3.Dot(aDivert, vDir) * vDir;
                        float maxDivG = isMirv ? 48f : (dist < 12000f ? 38f : 32f);
                        float maxA = maxDivG * 9.81f;
                        if (aDivert.magnitude > maxA) aDivert = aDivert.normalized * maxA;
                    }
                    else
                    {
                        // Smoothly rate-limited boost snapshot turn + continuous upper-atmosphere skip-glide DACS shaping
                        Vector3 rawWantDir = ComputeSkipGlideDir(mPos, mVel, hDir, hDist, remFrac);
                        bool inBoostSnap = missile.timeSinceSpawn < 7.0f;
                        float maxRateRad = Mathf.Deg2Rad * (inBoostSnap ? 42f : 18f);
                        if (smoothedAimDir.sqrMagnitude < 0.01f) smoothedAimDir = vDir;
                        smoothedAimDir = Vector3.RotateTowards(smoothedAimDir, rawWantDir, maxRateRad * Time.fixedDeltaTime, 0f).normalized;

                        Vector3 dirErr = smoothedAimDir - vDir;
                        dirErr -= Vector3.Dot(dirErr, vDir) * vDir;
                        float gain = inBoostSnap ? 1.45f : 0.72f;
                        float maxG = inBoostSnap ? 34f : 16f;
                        aDivert = Vector3.ClampMagnitude(dirErr * (vMag * gain) + Vector3.up * 9.81f, maxG * 9.81f);
                        aDivert -= Vector3.Dot(aDivert, vDir) * vDir;
                    }
                    missile.rb.AddForce(aDivert * missile.rb.mass, ForceMode.Force);
                    // Direct impacts are resolved by stock Missile.DetectCollisions() (1.1*dt swept linecast)
                    // so PenetrateObject -> ArmorPenetrate delivers full kinetic pierce damage at the hull.
                }
            }

            void PerformStageSeparationServer()
            {
                separated = true;
                if (missile.rb != null) missile.rb.mass = Mathf.Max(missile.rb.mass - 210f, 410f);
                F_FinArea?.SetValue(missile, 0.55f);
                F_CurrentFinArea?.SetValue(missile, 0.55f);
                F_SupersonicDrag?.SetValue(missile, 0.014f);
                F_GLimit?.SetValue(missile, 65f);
                missile.SetTorque(8.5f, 95f);

                if (F_Motors != null && F_MotorFuelMass != null)
                {
                    var arr = F_Motors.GetValue(missile) as Array;
                    if (arr != null && arr.Length > 1)
                    {
                        var stg1 = arr.GetValue(0);
                        if (stg1 != null) F_MotorFuelMass.SetValue(stg1, 0f);
                    }
                }
            }

            void DetachBoosterVisual()
            {
                separated = true;
                if (rearBooster == null) return;
                rearBooster.SetParent(null, true);
                var drb = rearBooster.gameObject.AddComponent<Rigidbody>();
                drb.mass = 210f;
                drb.useGravity = true;
                drb.drag = 0.18f;
                Vector3 vel = missile != null && missile.rb != null ? missile.rb.velocity : Vector3.zero;
                drb.velocity = vel - transform.forward * 18f - transform.up * 4f;
                drb.angularVelocity = new Vector3(1.1f, 0.7f, 1.8f);
                UnityEngine.Object.Destroy(rearBooster.gameObject, 12f);
                rearBooster = null;
            }

            public void HandleSeek()
            {
                if (missile == null || seeker == null || missile.rb == null) return;
                if (F_OptLoftAmount != null) F_OptLoftAmount.SetValue(seeker, 0f);

                RefreshTarget();
                GlobalPosition mPos = missile.GlobalPosition();
                Vector3 rel = lastKnownPos - mPos;
                float dist = rel.magnitude;
                if (dist < 20f)
                {
                    missile.SetAimpoint(lastKnownPos, lastKnownVel);
                    return;
                }

                // First 0.45 s: clear aircraft belly cleanly before immediate snapshot pop-up & azimuth snap
                if (missile.timeSinceSpawn < 0.45f)
                {
                    missile.SetAimpoint(mPos + missile.transform.forward * 2000f, lastKnownVel);
                    return;
                }

                Vector3 horiz = new Vector3(rel.x, 0f, rel.z);
                float hDist = Mathf.Max(horiz.magnitude, 1f);
                Vector3 hDir = horiz / hDist;
                Vector3 mVel = missile.rb.velocity;
                float spd = Mathf.Max(mVel.magnitude, 100f);
                float remFrac = Mathf.Clamp01(hDist / launchHorizDist);
                float losPitch = Mathf.Atan2(rel.y, hDist);

                // Commit to steep vertical hypersonic plunge from the final skip crest (MIRV commits slightly earlier to align bus!)
                float diveTriggerHoriz = Mathf.Max(mPos.y * (isMirv ? 1.15f : 0.90f), isMirv ? 18500f : 13000f);
                if (!diving && (remFrac <= diveStartFrac || hDist <= diveTriggerHoriz))
                    diving = true;

                if (!diving)
                {
                    // Smooth rate-limited boost/skip-glide aimpoint (zero abrupt snaps!)
                    Vector3 aimDir = smoothedAimDir.sqrMagnitude > 0.1f ? smoothedAimDir : ComputeSkipGlideDir(mPos, mVel, hDir, hDist, remFrac);
                    missile.SetAimpoint(mPos + aimDir * 15000f, lastKnownVel);
                    return;
                }

                // Phase 3: Quasi-ballistic hypersonic terminal dive (3D ZEM-APN matched with OnFixedUpdate DACS trim)
                Vector3 relVel = lastKnownVel - mVel;
                float vc = Mathf.Max(-Vector3.Dot(relVel, rel / dist), spd * 0.6f);
                float tGo = Mathf.Clamp(dist / Mathf.Max(vc, 200f), 0.04f, 16f);
                Vector3 zem = rel + relVel * tGo;
                Vector3 vDir = mVel / spd;
                Vector3 zemPerp = zem - Vector3.Dot(zem, vDir) * vDir;
                Vector3 aCmd = (5.0f * zemPerp) / Mathf.Max(tGo * tGo, 0.01f) + Vector3.up * 9.81f;
                aCmd -= Vector3.Dot(aCmd, vDir) * vDir;
                float maxA = 55f * 9.81f;
                if (aCmd.magnitude > maxA) aCmd = aCmd.normalized * maxA;
                Vector3 desiredDir = (mVel + aCmd * Mathf.Min(tGo * 0.40f, 1.3f)).normalized;
                missile.SetAimpoint(mPos + desiredDir * Mathf.Min(dist, 12000f), lastKnownVel);
            }

            void DispenseMirvServer()
            {
                mirvDispensed = true;
                MissileDefinition rvDef = null;
                if (Encyclopedia.Lookup != null && Encyclopedia.Lookup.TryGetValue(KeyHeliosRv, out var ud))
                    rvDef = ud as MissileDefinition;
                if (rvDef == null)
                {
                    Plugin.Log.LogWarning("Helios-M: HW_starhammer_rv MissileDefinition not found in Encyclopedia.Lookup");
                    return;
                }

                // Only what our side knows (HeliosRules): the pilot's locks, then hostile units tracked now or remembered; spare RVs double up on the toughest
                GatherTargets(missile.NetworkHQ, ownLock, locks, lastKnownPos, HeliosRules.Footprint, null);
                var targets = TargetUnits.ToArray();
                var share = HeliosRules.Allocate(TargetBuf, HeliosRules.RvCount);
                var given = new int[targets.Length];

                Unit ownerUnit = missile.owner != null ? missile.owner : (Unit)missile;
                Vector3 baseVel = missile.rb != null ? missile.rb.velocity : missile.transform.forward * 1800f;
                Vector3 fwd = missile.transform.forward;
                Vector3 right = missile.transform.right;
                Vector3 up = missile.transform.up;

                int spawned = 0;
                float busSpd = Mathf.Clamp(baseVel.magnitude, 900f, 2400f);
                for (int i = 0; i < share.Length; i++)
                {
                    float ang = Mathf.Deg2Rad * (i * 60f + 30f);
                    Vector3 radial = (right * Mathf.Sin(ang) + up * Mathf.Cos(ang)).normalized;
                    Vector3 spawnPos = missile.transform.position + fwd * 0.65f + radial * 0.16f;

                    Unit tgt = share[i] >= 0 ? targets[share[i]] : null;
                    int before = share[i] >= 0 ? given[share[i]]++ : 0;
                    GlobalPosition fallbackAim = Known(missile.NetworkHQ, tgt, out var known, out _, out _)
                        ? known
                        : lastKnownPos + new Vector3(Mathf.Sin(ang) * 140f, 0f, Mathf.Cos(ang) * 140f);

                    // Post-Boost Vehicle (PBV) aim-and-kick: orient each RV cleanly toward its assigned datalinked target
                    Vector3 toRvTgt = (fallbackAim - missile.GlobalPosition()).normalized;
                    Vector3 ejectDir = Vector3.Slerp(fwd, toRvTgt, 0.55f).normalized;
                    // RVs on one target leave at slightly different speeds, so the first burst does not take the next with it
                    Vector3 ejectVel = ejectDir * (busSpd * (1f - 0.04f * before)) + radial * 18f;
                    Quaternion rvRot = Quaternion.LookRotation(ejectDir, up);

                    Missile rv = NetworkSceneSingleton<Spawner>.i.SpawnMissile(rvDef, spawnPos, rvRot, ejectVel, tgt, ownerUnit);
                    if (rv != null)
                    {
                        if (tgt != null && !tgt.disabled) rv.SetTarget(tgt);
                        var rvc = rv.GetComponent<HeliosRvController>() ?? rv.gameObject.AddComponent<HeliosRvController>();
                        rvc.Assign(rv, tgt, fallbackAim, locks);
                        spawned++;
                    }
                }

                var plan = new List<string>();
                for (int i = 0; i < targets.Length; i++)
                    if (given[i] > 0) plan.Add($"{targets[i].unitName} x{given[i]}{(TargetBuf[i].lockRank >= 0 ? " (lock)" : "")}{(TargetBuf[i].remembered ? " (last known)" : "")}");
                Plugin.Log.LogInfo($"Helios-M dispensed {spawned}/{share.Length} RVs: {(plan.Count > 0 ? string.Join(", ", plan) : "no known target, spread on the aim point")}");
                missile.Networkdisabled = true;
                UnityEngine.Object.Destroy(missile.gameObject, 4f);
            }

            public void ApplyDamage(float pierceDamage, float blastDamage, float fireDamage, float impactDamage)
            {
                if (Mathf.RoundToInt(impactDamage) == 60)
                    DetachBoosterVisual();
            }
            public void TakeDamage(float p, float b, float a, float f, float i, PersistentID d) { }
            public void TakeShockwave(Vector3 o, float op, float bp) { }
            public void Break(Vector3 v, Vector3 r) { }
            public ArmorProperties GetArmorProperties() => default;
            public Unit GetUnit() => missile;
            public float GetMass() => 0f;
            public Transform GetTransform() => transform;
        }

        // =========================================================================
        // 5b. HELIOS RV (HW_starhammer_rv) — Datalink-Only Kinetic MaRV Submunition (Zero Onboard Lock-On)
        // =========================================================================
        sealed class HeliosRvController : MonoBehaviour
        {
            Missile missile;
            OpticalSeeker seeker;
            Unit assignedTarget;
            GlobalPosition lastKnownPos;
            Vector3 lastKnownVel;
            float targetRadius = 8f;
            float lastDatalinkPoll;
            bool hasCustomAssign;
            bool finsDeployed;

            List<Unit> locks;

            internal bool Dead => missile == null || missile.disabled;
            internal Unit Target => assignedTarget;
            internal FactionHQ Side => missile.NetworkHQ;

            void OnDestroy() => LiveRvs.Remove(this);

            void Aim(Unit target, GlobalPosition fallback)
            {
                assignedTarget = target;
                if (target != null && !target.disabled) missile.SetTarget(target);
                lastKnownPos = Known(missile.NetworkHQ, target, out var pos, out var vel, out _) ? pos : fallback;
                lastKnownVel = vel;
                targetRadius = target != null ? Mathf.Clamp(target.maxRadius, 6f, 32f) : 8f;
                if (!LiveRvs.Contains(this)) LiveRvs.Add(this);
            }

            public void Assign(Missile m, Unit target, GlobalPosition fallbackAim, List<Unit> pilotLocks)
            {
                missile = m;
                locks = pilotLocks;
                Aim(target, fallbackAim);
                hasCustomAssign = true;
                F_GLimit?.SetValue(m, 48f);
                F_PierceDamage?.SetValue(m, 9500f);
                F_BlastYield?.SetValue(m, 180f);
                m.SetTorque(9.0f, 115f);
                if (seeker == null) seeker = m.GetComponent<OpticalSeeker>();
            }

            public void BindSeeker(Missile m, OpticalSeeker s, Unit target, GlobalPosition aimpoint)
            {
                missile = m;
                seeker = s;
                F_GLimit?.SetValue(m, 48f);
                F_PierceDamage?.SetValue(m, 9500f);
                F_BlastYield?.SetValue(m, 180f);
                m.SetTorque(9.0f, 115f);
                if (!hasCustomAssign)
                {
                    Aim(target, aimpoint);
                    hasCustomAssign = true;
                }
            }

            void RefreshDatalinkOnly()
            {
                if (missile == null) return;
                // Its target is gone, or it never had one: take another that our side knows of and that it can still turn onto
                if ((assignedTarget == null || assignedTarget.disabled) && missile.IsServer && missile.rb != null && Time.time - lastDatalinkPoll > 0.30f)
                {
                    lastDatalinkPoll = Time.time;
                    GlobalPosition from = missile.GlobalPosition();
                    float speed = missile.rb.velocity.magnitude;
                    Vector3 dir = missile.rb.velocity / Mathf.Max(speed, 1f);
                    GatherTargets(missile.NetworkHQ, null, locks, lastKnownPos, HeliosRules.RetaskRadius, at =>
                    {
                        Vector3 to = at - from;
                        float along = Vector3.Dot(to, dir);
                        return HeliosRules.CanReach(along, (to - along * dir).magnitude, speed);
                    });
                    int pick = HeliosRules.Retask(TargetBuf);
                    if (pick >= 0) Aim(TargetUnits[pick], lastKnownPos);
                }
                lastKnownVel = Vector3.zero;
                if (assignedTarget != null && !assignedTarget.disabled)
                {
                    if (Known(missile.NetworkHQ, assignedTarget, out var pos, out var vel, out _)) lastKnownPos = pos;
                    lastKnownVel = vel;
                    targetRadius = Mathf.Clamp(assignedTarget.maxRadius, 6f, 32f);
                }
            }

            public void OnFixedUpdate()
            {
                if (missile == null || missile.disabled || missile.rb == null) return;
                // Because BeforeOpticalSeek bypasses stock OpticalSeeker.Seek(), deploy fins, set tangible, and arm here every tick
                if (!finsDeployed && missile.timeSinceSpawn >= 0.15f)
                {
                    missile.DeployFins();
                    finsDeployed = true;
                }
                if (!missile.IsTangible() && missile.timeSinceSpawn >= 0.25f)
                    missile.SetTangible(true);
                if (!missile.IsArmed() && missile.timeSinceSpawn >= 0.45f)
                    missile.Arm();

                RefreshDatalinkOnly();

                Vector3 mVel = missile.rb.velocity;
                float vMag = mVel.magnitude;
                if (missile.timeSinceSpawn < 0.35f || vMag < 100f) return;

                GlobalPosition mPos = missile.GlobalPosition();
                Vector3 rel = lastKnownPos - mPos;
                float dist = rel.magnitude;
                Vector3 vDir = mVel / vMag;

                // High-authority MaRV trim-flap / DACS divert (48G) so Mach 5-8 RVs steer crisply onto datalinked targets
                Vector3 relVel = lastKnownVel - mVel;
                float vc = Mathf.Max(-Vector3.Dot(relVel, rel / Mathf.Max(dist, 1f)), vMag * 0.55f);
                float tGo = Mathf.Clamp(dist / Mathf.Max(vc, 150f), 0.04f, 25f);
                Vector3 zem = rel + relVel * tGo;
                Vector3 zemPerp = zem - Vector3.Dot(zem, vDir) * vDir;
                Vector3 aDivert = (5.4f * zemPerp) / Mathf.Max(tGo * tGo, 0.008f) + Vector3.up * 9.81f;
                aDivert -= Vector3.Dot(aDivert, vDir) * vDir;
                float maxA = HeliosRules.DivertG * 9.81f;
                if (aDivert.magnitude > maxA) aDivert = aDivert.normalized * maxA;
                missile.rb.AddForce(aDivert * missile.rb.mass, ForceMode.Force);
                // Direct impacts are resolved by stock Missile.DetectCollisions() (1.1*dt swept linecast)
                // so PenetrateObject -> ArmorPenetrate delivers full 9,500 kinetic pierce damage at the hull.
            }

            public void HandleSeek()
            {
                if (missile == null || seeker == null || missile.rb == null) return;
                if (F_OptLoftAmount != null) F_OptLoftAmount.SetValue(seeker, 0f);
                RefreshDatalinkOnly();

                GlobalPosition mPos = missile.GlobalPosition();
                Vector3 rel = lastKnownPos - mPos;
                float dist = rel.magnitude;
                if (dist < 25f)
                {
                    missile.SetAimpoint(lastKnownPos, lastKnownVel);
                    return;
                }
                Vector3 mVel = missile.rb.velocity;
                float spd = Mathf.Max(mVel.magnitude, 150f);
                float tGo = Mathf.Min(dist / spd, 12f);
                GlobalPosition lead = lastKnownPos + lastKnownVel * tGo;
                missile.SetAimpoint(lead, lastKnownVel);
            }
        }

        // =========================================================================
        // 6. SEA WRAITH (HW_ashm) — Ultra-Low Sea-Skimmer, Multi-Point Terrain Following,
        //    Coordinated Multi-Axis Salvo Attacks, TOT Arrival Sync, Kill Adaptation & Warhead Arming
        // =========================================================================
        static BepInEx.Configuration.ConfigEntry<SeaWraithRules.LandProfile> landProfile;

        internal static void BindSeaWraith(BepInEx.Configuration.ConfigFile config)
        {
            landProfile = config.Bind("Huntsmen Sea Wraith", "Land attack profile", SeaWraithRules.LandProfile.Auto,
                "Applies at launch to land targets only. Auto follows terrain and uses a high arc for close ridges. " +
                "Direct prefers a straight approach on clear ground and keeps terrain avoidance. " +
                "HighArc climbs early for a steep approach, increasing exposure. Short launches use Auto.");
        }

        sealed class SeaWraithSalvo
        {
            public readonly int WaveId;
            public readonly uint TargetKey;
            public readonly int HqKey;
            public readonly uint Seed;
            public readonly float CreatedAt;
            public float CoordEnteredAt;
            public readonly List<AShMController> Members = new List<AShMController>(8);
            public readonly List<SeaWraithRules.SalvoMember> Scratch = new List<SeaWraithRules.SalvoMember>(8);
            public SeaWraithRules.Vec2 Axis;
            public bool AxisInitialized;
            public int PreferredSide;
            public float LeftMaskScore;
            public float RightMaskScore;
            public float TargetTtg;
            public float LastRoleSync;
            public float LastTotSync;
            public float LastTerrainScan;
            public bool Dirty;

            public SeaWraithSalvo(int waveId, uint targetKey, int hqKey, float now)
            {
                WaveId = waveId;
                TargetKey = targetKey;
                HqKey = hqKey;
                CreatedAt = now;
                Seed = SeaWraithRules.MixSeed(waveId, targetKey, (int)(now * 100f));
                PreferredSide = (Seed & 1u) == 0u ? -1 : +1;
                Dirty = true;
            }
        }

        static class SeaWraithSalvoCoordinator
        {
            static int nextSerial;
            static int nextWaveId;
            static readonly List<SeaWraithSalvo> ActiveSalvos = new List<SeaWraithSalvo>(16);

            public static int NextSerial() => ++nextSerial;

            public static uint TargetKeyOf(Unit tgt, GlobalPosition aim)
            {
                if (tgt != null) return unchecked((uint)tgt.persistentID.Id);
                int qx = Mathf.RoundToInt(aim.x / 1500f);
                int qz = Mathf.RoundToInt(aim.z / 1500f);
                return unchecked((uint)((qx * 73856093) ^ (qz * 19349663) ^ 0x5A5A));
            }

            public static int HqKeyOf(FactionHQ hq) => hq != null ? hq.GetInstanceID() : 0;

            public static SeaWraithSalvo Join(AShMController ctrl, uint targetKey, int hqKey, GlobalPosition targetPos)
            {
                float now = Time.time;
                PruneDead();

                Vector3 rel = targetPos - ctrl.MissilePos;
                float dist = new Vector2(rel.x, rel.z).magnitude;
                float myNomTtg = dist / SeaWraithRules.NominalCruiseSpeed;

                SeaWraithSalvo best = null;
                float bestDiff = SeaWraithRules.WaveJoinEtaWindow;
                for (int i = 0; i < ActiveSalvos.Count; i++)
                {
                    var s = ActiveSalvos[i];
                    if (s.TargetKey != targetKey || s.HqKey != hqKey || s.Members.Count == 0) continue;

                    // Compute existing salvo's min distance and representative ETA
                    float minD = float.PositiveInfinity;
                    float refTtg = s.TargetTtg;
                    if (refTtg <= 0.1f)
                    {
                        float sum = 0f;
                        int cnt = 0;
                        for (int j = 0; j < s.Members.Count; j++)
                        {
                            var m = s.Members[j];
                            if (!m.IsAlive) continue;
                            float d = m.CurrentHorizDist(targetPos);
                            if (d < minD) minD = d;
                            sum += d / SeaWraithRules.NominalCruiseSpeed;
                            cnt++;
                        }
                        if (cnt == 0) continue;
                        refTtg = sum / cnt;
                    }
                    else
                    {
                        for (int j = 0; j < s.Members.Count; j++)
                        {
                            var m = s.Members[j];
                            if (!m.IsAlive) continue;
                            float d = m.CurrentHorizDist(targetPos);
                            if (d < minD) minD = d;
                        }
                    }

                    // Do not drag a wave that has already committed to final terminal run (< 4 km)
                    if (minD < 4000f && Math.Abs(myNomTtg - refTtg) > 4.5f) continue;

                    float diff = Math.Abs(myNomTtg - refTtg);
                    if (diff <= bestDiff)
                    {
                        bestDiff = diff;
                        best = s;
                    }
                }

                if (best == null)
                {
                    best = new SeaWraithSalvo(++nextWaveId, targetKey, hqKey, now);
                    ActiveSalvos.Add(best);
                }

                if (!best.Members.Contains(ctrl))
                {
                    best.Members.Add(ctrl);
                    best.Dirty = true;
                }
                return best;
            }

            public static void Leave(SeaWraithSalvo salvo, AShMController ctrl)
            {
                if (salvo == null) return;
                if (salvo.Members.Remove(ctrl))
                    salvo.Dirty = true;
                if (salvo.Members.Count == 0)
                    ActiveSalvos.Remove(salvo);
            }

            public static void UpdateSalvo(SeaWraithSalvo salvo, GlobalPosition targetPos, bool isShipTarget, float now)
            {
                if (salvo == null) return;

                // Prune any dead or shot-down members -> triggers immediate role adaptation!
                for (int i = salvo.Members.Count - 1; i >= 0; i--)
                {
                    var m = salvo.Members[i];
                    if (m == null || !m.IsAlive)
                    {
                        salvo.Members.RemoveAt(i);
                        salvo.Dirty = true;
                    }
                }
                if (salvo.Members.Count == 0)
                {
                    ActiveSalvos.Remove(salvo);
                    return;
                }

                // Compute salvo centroid and min/max distances
                float cx = 0f, cz = 0f;
                float minDist = float.PositiveInfinity, maxDist = 0f;
                for (int i = 0; i < salvo.Members.Count; i++)
                {
                    var p = salvo.Members[i].MissilePos;
                    cx += p.x;
                    cz += p.z;
                    float d = salvo.Members[i].CurrentHorizDist(targetPos);
                    if (d < minDist) minDist = d;
                    if (d > maxDist) maxDist = d;
                }
                cx /= salvo.Members.Count;
                cz /= salvo.Members.Count;

                var toTarget = new SeaWraithRules.Vec2(targetPos.x - cx, targetPos.z - cz);
                if (toTarget.SqrMag > 100f)
                {
                    var curAxis = toTarget.Normalized();
                    if (!salvo.AxisInitialized)
                    {
                        salvo.Axis = curAxis;
                        salvo.AxisInitialized = true;
                    }
                    else if (minDist > 5000f)
                    {
                        // Gently track slow ship motion without rotating the flank reference frame abruptly
                        salvo.Axis = (salvo.Axis * 0.96f + curAxis * 0.04f).Normalized();
                    }
                }

                // Terrain-masking scan for ship targets: favour the flank side where islands/land hide the missiles from ship radar
                if (isShipTarget && maxDist > 6500f && maxDist <= 28000f && (salvo.LastTerrainScan <= 0f || now - salvo.LastTerrainScan >= 2.0f))
                {
                    salvo.LastTerrainScan = now;
                    ScanTerrainMasking(salvo, targetPos, maxDist);
                }

                // Mark coordination entry time once the salvo actually reaches the 22 km split zone (matters for 35-50 km shots!)
                if (salvo.CoordEnteredAt <= 0f && minDist <= SeaWraithRules.CoordEntryRange)
                {
                    salvo.CoordEnteredAt = now;
                    salvo.Dirty = true;
                }

                // Role assignment & shootdown adaptation (anti-ship salvos)
                if (isShipTarget && (salvo.Dirty || now - salvo.LastRoleSync >= 0.40f))
                {
                    bool wasDirty = salvo.Dirty;
                    salvo.LastRoleSync = now;
                    salvo.Dirty = false;
                    var right = SeaWraithRules.Vec2.RightOf(salvo.Axis);
                    salvo.Scratch.Clear();
                    for (int i = 0; i < salvo.Members.Count; i++)
                    {
                        var m = salvo.Members[i];
                        var mp = m.MissilePos;
                        var fromTgt = new SeaWraithRules.Vec2(mp.x - targetPos.x, mp.z - targetPos.z);
                        float dist = fromTgt.Mag;
                        float cross = SeaWraithRules.Vec2.Dot(fromTgt, right);
                        bool locked = dist < SeaWraithRules.RoleLockRange || m.IsCommittedTerminal;
                        salvo.Scratch.Add(new SeaWraithRules.SalvoMember
                        {
                            Serial = m.Serial,
                            DistToTarget = dist,
                            CrossTrack = cross,
                            Speed = m.CurrentSpeed,
                            RemainingPath = m.EstimatedRemainingPath,
                            Role = m.AssignedRole,
                            Lane = m.AssignedLane,
                            HasRole = m.HasAssignedRole,
                            Locked = locked,
                        });
                    }

                    // Only do full geometric rebalance when membership/terrain preference actually changed early on
                    float refT = salvo.CoordEnteredAt > 0f ? salvo.CoordEnteredAt : salvo.CreatedAt;
                    bool allowFullRebalance = wasDirty && (now - refT < 6.0f) && minDist > 11000f;
                    SeaWraithRules.AssignAndAdaptRoles(salvo.Scratch, salvo.PreferredSide, allowFullRebalance);
                    for (int i = 0; i < salvo.Members.Count; i++)
                        salvo.Members[i].ApplyRoleAssignment(salvo.Scratch[i].Role, salvo.Scratch[i].Lane, targetPos, salvo.Axis, salvo.PreferredSide);
                }

                // Time-On-Target arrival sync (both anti-ship and coordinated ground salvos)
                if (now - salvo.LastTotSync >= 0.10f)
                {
                    salvo.LastTotSync = now;
                    salvo.Scratch.Clear();
                    for (int i = 0; i < salvo.Members.Count; i++)
                    {
                        var m = salvo.Members[i];
                        m.RefreshPathEstimate(targetPos);
                        salvo.Scratch.Add(new SeaWraithRules.SalvoMember
                        {
                            Serial = m.Serial,
                            DistToTarget = m.CurrentHorizDist(targetPos),
                            Speed = m.CurrentSpeed,
                            RemainingPath = m.EstimatedRemainingPath,
                            Role = m.AssignedRole,
                            Lane = m.AssignedLane,
                        });
                    }
                    salvo.TargetTtg = SeaWraithRules.ComputeSalvoTargetTtg(salvo.Scratch);
                }
            }

            static void ScanTerrainMasking(SeaWraithSalvo salvo, GlobalPosition targetPos, float maxDist)
            {
                if (!salvo.AxisInitialized) return;
                Vector3 shipLocal = targetPos.ToLocalPosition();
                Vector3 radarOrigin = new Vector3(shipLocal.x, Mathf.Max(shipLocal.y, Datum.LocalSeaY) + 22f, shipLocal.z);
                int mask = PhysicsLayers.AutopilotAvoid.value;
                var back = new SeaWraithRules.Vec2(-salvo.Axis.X, -salvo.Axis.Z);
                var right = SeaWraithRules.Vec2.RightOf(salvo.Axis);

                float EvalSide(int side)
                {
                    float score = 0f;
                    float span = Mathf.Clamp(maxDist * 0.72f, 5500f, 15500f);
                    float[] fracs = { 0.28f, 0.50f, 0.74f, 0.96f };
                    float[] degs = { 34f, 44f, 38f, 24f };
                    for (int i = 0; i < fracs.Length; i++)
                    {
                        float r = span * fracs[i];
                        float rad = degs[i] * Mathf.Deg2Rad;
                        var off = (back * Mathf.Cos(rad) + right * (side * Mathf.Sin(rad))) * r;
                        Vector3 probeLocal = new Vector3(shipLocal.x + off.X, Datum.LocalSeaY, shipLocal.z + off.Z);

                        float groundLocalY = Datum.LocalSeaY;
                        if (Physics.Linecast(probeLocal + Vector3.up * 4000f, probeLocal - Vector3.up * 500f, out var gHit, mask))
                            groundLocalY = Mathf.Max(gHit.point.y, Datum.LocalSeaY);

                        float elevAboveSea = groundLocalY - Datum.LocalSeaY;
                        Vector3 probePoint = new Vector3(probeLocal.x, groundLocalY + 14f, probeLocal.z);

                        // Check if terrain blocks ship radar line-of-sight to this corridor point
                        Vector3 toProbe = probePoint - radarOrigin;
                        float d = toProbe.magnitude;
                        if (d > 250f)
                        {
                            Vector3 checkEnd = radarOrigin + toProbe * ((d - 60f) / d);
                            if (Physics.Linecast(radarOrigin, checkEnd, mask))
                                score += elevAboveSea < 350f ? 0.25f : 0.08f;
                        }
                    }
                    return score;
                }

                salvo.LeftMaskScore = EvalSide(-1);
                salvo.RightMaskScore = EvalSide(+1);
                int newPref = SeaWraithRules.ChoosePreferredSide(salvo.LeftMaskScore, salvo.RightMaskScore, salvo.Seed);
                if (newPref != salvo.PreferredSide)
                {
                    salvo.PreferredSide = newPref;
                    if (maxDist > 13000f)
                        salvo.Dirty = true;
                }
            }

            static void PruneDead()
            {
                for (int i = ActiveSalvos.Count - 1; i >= 0; i--)
                {
                    var s = ActiveSalvos[i];
                    for (int j = s.Members.Count - 1; j >= 0; j--)
                    {
                        if (s.Members[j] == null || !s.Members[j].IsAlive)
                        {
                            s.Members.RemoveAt(j);
                            s.Dirty = true;
                        }
                    }
                    if (s.Members.Count == 0)
                        ActiveSalvos.RemoveAt(i);
                }
            }
        }

        sealed class AShMController : MonoBehaviour
        {
            Missile missile;
            OpticalSeekerCruiseMissile seeker;
            FactionHQ targetHQAtLaunch;
            Transform targetPart;
            GlobalPosition lastKnownPos;
            Vector3 lastKnownVel;
            bool isGroundTarget;
            bool committedDive;
            SeaWraithRules.GroundAttackState groundAttackState;

            int serial;
            uint targetKey;
            SeaWraithSalvo salvo;
            SeaWraithRules.Role role = SeaWraithRules.Role.LateJink;
            int lane;
            bool hasRole;
            bool hasFlankPlan;
            SeaWraithRules.FlankPlan flankPlan;
            SeaWraithRules.JinkState jinkState;
            SeaWraithRules.AltitudeState altState;
            float groundWeavePhase;
            float groundWeaveOmega;
            float lastRadarAltTick;
            float lastFlankStretch = 1.0f;
            float estRemainingPath;
            readonly SeaWraithRules.TerrainSample[] terrainSamples = new SeaWraithRules.TerrainSample[Math.Max(SeaWraithRules.LookaheadSeconds.Length, SeaWraithRules.TerminalSampleFractions.Length)];

            public int Serial => serial;
            public bool IsAlive => this != null && missile != null && !missile.disabled && missile.rb != null;
            public GlobalPosition MissilePos => missile != null ? missile.GlobalPosition() : default;
            public float CurrentSpeed => missile != null ? Mathf.Max(missile.speed, 120f) : SeaWraithRules.NominalCruiseSpeed;
            public SeaWraithRules.Role AssignedRole => role;
            public int AssignedLane => lane;
            public bool HasAssignedRole => hasRole;
            public float EstimatedRemainingPath => estRemainingPath;
            public bool IsCommittedTerminal => committedDive || groundAttackState.IsActive || (role == SeaWraithRules.Role.PopUpDive && hasRole && CurrentHorizDist(lastKnownPos) <= SeaWraithRules.PopUpStartRange);

            static bool IsShipUnit(Unit u)
            {
                return u != null && u.GetType().Name.IndexOf("Ship", StringComparison.OrdinalIgnoreCase) >= 0;
            }

            public float CurrentHorizDist(GlobalPosition tgt)
            {
                if (missile == null) return 0f;
                Vector3 d = tgt - missile.GlobalPosition();
                return new Vector2(d.x, d.z).magnitude;
            }

            public void Setup(Missile m, OpticalSeekerCruiseMissile s, Unit target, GlobalPosition aim)
            {
                missile = m;
                seeker = s;
                serial = SeaWraithSalvoCoordinator.NextSerial();
                targetHQAtLaunch = target != null ? target.NetworkHQ : (F_CmTargetHQAtLaunch?.GetValue(s) as FactionHQ);
                targetPart = target != null ? target.GetRandomPart() : null;
                lastKnownPos = target != null ? target.GlobalPosition() : aim;
                lastKnownVel = target != null && target.rb != null ? target.rb.velocity : Vector3.zero;
                isGroundTarget = target != null ? !IsShipUnit(target) : (aim.y > 4.0f);
                committedDive = false;
                groundAttackState = default;
                groundAttackState.Profile = landProfile?.Value ?? SeaWraithRules.LandProfile.Auto;
                hasRole = false;
                hasFlankPlan = false;
                jinkState = default;
                altState = default;

                targetKey = SeaWraithSalvoCoordinator.TargetKeyOf(target, lastKnownPos);
                uint gSeed = SeaWraithRules.MixSeed(serial, targetKey, 0x7E3B);
                groundWeavePhase = SeaWraithRules.NextRange(ref gSeed, 0f, Mathf.PI * 2f);
                groundWeaveOmega = SeaWraithRules.NextRange(ref gSeed, 1.15f, 1.65f);
                estRemainingPath = CurrentHorizDist(lastKnownPos);

                if (m.LocalSim)
                    salvo = SeaWraithSalvoCoordinator.Join(this, targetKey, SeaWraithSalvoCoordinator.HqKeyOf(m.NetworkHQ), lastKnownPos);
            }

            void OnDisable()
            {
                if (salvo != null)
                {
                    SeaWraithSalvoCoordinator.Leave(salvo, this);
                    salvo = null;
                }
            }

            void OnDestroy()
            {
                if (salvo != null)
                {
                    SeaWraithSalvoCoordinator.Leave(salvo, this);
                    salvo = null;
                }
            }

            public void ApplyRoleAssignment(SeaWraithRules.Role newRole, int newLane, GlobalPosition targetPos, SeaWraithRules.Vec2 salvoAxis, int preferredSide)
            {
                bool changed = !hasRole || role != newRole || lane != newLane;
                role = newRole;
                lane = newLane;
                hasRole = true;

                if (changed)
                {
                    if (role == SeaWraithRules.Role.FlankLeft || role == SeaWraithRules.Role.FlankRight)
                    {
                        int side = role == SeaWraithRules.Role.FlankLeft ? -1 : +1;
                        float sideBonus = side < 0 ? (salvo != null ? salvo.LeftMaskScore : 0f) : (salvo != null ? salvo.RightMaskScore : 0f);
                        float d = CurrentHorizDist(targetPos);
                        flankPlan = SeaWraithRules.ComputeFlankPlan(
                            new SeaWraithRules.Vec2(targetPos.x, targetPos.z),
                            salvoAxis,
                            d,
                            side,
                            lane,
                            lastFlankStretch,
                            sideBonus);
                        hasFlankPlan = true;
                    }
                    else
                    {
                        hasFlankPlan = false;
                    }
                }
            }

            public void RefreshPathEstimate(GlobalPosition targetPos)
            {
                if (missile == null) return;
                var mp = missile.GlobalPosition();
                estRemainingPath = SeaWraithRules.EstimateRemainingPath(
                    new SeaWraithRules.Vec2(mp.x, mp.z),
                    new SeaWraithRules.Vec2(targetPos.x, targetPos.z),
                    isGroundTarget ? SeaWraithRules.Role.LowStraight : role,
                    flankPlan,
                    hasFlankPlan);
            }

            void SampleForwardTerrain(Vector3 localPos, Vector3 horizDir, float speed, float hDist, out float curGroundGlobalY, out bool curOverLand, out int sampleCount, Vector3? velHorizDir = null)
            {
                int mask = PhysicsLayers.AutopilotAvoid.value;
                float seaLocalY = Datum.LocalSeaY;

                // Ground height directly beneath missile
                curGroundGlobalY = 0f;
                curOverLand = false;
                if (Physics.Linecast(localPos + Vector3.up * 50f, new Vector3(localPos.x, seaLocalY - 10f, localPos.z), out var underHit, mask))
                {
                    float gY = underHit.point.y - seaLocalY;
                    if (gY > 0.5f)
                    {
                        curGroundGlobalY = gY;
                        curOverLand = true;
                    }
                }

                bool checkVelDir = velHorizDir.HasValue && Vector3.Dot(horizDir, velHorizDir.Value) < 0.996f;
                Vector3 vDir = velHorizDir ?? horizDir;

                float maxProbeDist = Mathf.Max(hDist - 120f, 100f);
                sampleCount = 0;
                float prevDist = 0f;
                for (int i = 0; i < SeaWraithRules.LookaheadSeconds.Length; i++)
                {
                    float d = Mathf.Clamp(speed * SeaWraithRules.LookaheadSeconds[i], 100f, Mathf.Min(maxProbeDist, 4500f));
                    if (d <= prevDist + 45f) continue;
                    prevDist = d;

                    Vector3 probe = localPos + horizDir * d;
                    float gGlobalY = 0f;
                    bool isLand = false;
                    if (Physics.Linecast(new Vector3(probe.x, seaLocalY + 5000f, probe.z), new Vector3(probe.x, seaLocalY - 50f, probe.z), out var hit, mask))
                    {
                        float hy = hit.point.y - seaLocalY;
                        if (hy > 0.5f)
                        {
                            gGlobalY = hy;
                            isLand = true;
                        }
                    }

                    // When turning or S-weaving over land, also probe along current velocity heading and keep the higher ground
                    if (checkVelDir)
                    {
                        Vector3 vProbe = localPos + vDir * d;
                        if (Physics.Linecast(new Vector3(vProbe.x, seaLocalY + 5000f, vProbe.z), new Vector3(vProbe.x, seaLocalY - 50f, vProbe.z), out var vHit, mask))
                        {
                            float vhy = vHit.point.y - seaLocalY;
                            if (vhy > 0.5f && vhy > gGlobalY)
                            {
                                gGlobalY = vhy;
                                isLand = true;
                            }
                        }
                    }

                    terrainSamples[sampleCount++] = new SeaWraithRules.TerrainSample(d, gGlobalY, isLand);
                }
            }

            static bool CheckGroundCleanLos(Vector3 localPos, Vector3 targetLocalPos, float hDist, float curAgl)
            {
                if (hDist <= 90f) return true;
                int mask = PhysicsLayers.AutopilotAvoid.value;

                // Stop slightly short of the target so the ground directly under the target doesn't false-block LOS
                Vector3 tgtAim = targetLocalPos + Vector3.up * 2.5f;
                Vector3 startMain = localPos + Vector3.up * 1.5f;
                Vector3 delta = tgtAim - startMain;
                float len = delta.magnitude;
                if (len <= 40f) return true;

                float stopShort = Mathf.Clamp(hDist * 0.08f, 18f, 55f);
                Vector3 endMain = startMain + delta * Mathf.Clamp01((len - stopShort) / len);
                if (Physics.Linecast(startMain, endMain, mask))
                    return false;

                // Second belly-clearance ray so a razor-thin ridge graze never counts as a clean terminal LOS
                if (hDist > 260f && curAgl > 6f)
                {
                    float bellyDrop = Mathf.Clamp(curAgl * 0.35f, 3f, 11f);
                    Vector3 startBelly = localPos - Vector3.up * bellyDrop;
                    Vector3 tgtBelly = targetLocalPos + Vector3.up * 4.5f;
                    Vector3 dBelly = tgtBelly - startBelly;
                    float bLen = dBelly.magnitude;
                    if (bLen > 60f)
                    {
                        float bStop = Mathf.Clamp(hDist * 0.10f, 30f, 75f);
                        Vector3 endBelly = startBelly + dBelly * Mathf.Clamp01((bLen - bStop) / bLen);
                        if (Physics.Linecast(startBelly, endBelly, mask))
                            return false;
                    }
                }

                return true;
            }

            void SampleTerminalTerrain(Vector3 localPos, Vector3 horizDir, float hDist, out float curGroundGlobalY, out bool curOverLand, out int sampleCount)
            {
                int mask = PhysicsLayers.AutopilotAvoid.value;
                float seaLocalY = Datum.LocalSeaY;

                curGroundGlobalY = 0f;
                curOverLand = false;
                if (Physics.Linecast(localPos + Vector3.up * 50f, new Vector3(localPos.x, seaLocalY - 10f, localPos.z), out var underHit, mask))
                {
                    float gY = underHit.point.y - seaLocalY;
                    if (gY > 0.5f)
                    {
                        curGroundGlobalY = gY;
                        curOverLand = true;
                    }
                }

                float maxProbeDist = Mathf.Min(hDist - 25f, 9500f);
                sampleCount = 0;
                if (maxProbeDist < 50f) return;

                float prevDist = 0f;
                var fracs = SeaWraithRules.TerminalSampleFractions;
                for (int i = 0; i < fracs.Length && sampleCount < terrainSamples.Length; i++)
                {
                    float d = Mathf.Clamp(hDist * fracs[i], 45f, maxProbeDist);
                    if (d <= prevDist + 30f) continue;
                    prevDist = d;

                    Vector3 probe = localPos + horizDir * d;
                    float gGlobalY = 0f;
                    bool isLand = false;
                    if (Physics.Linecast(new Vector3(probe.x, seaLocalY + 5000f, probe.z), new Vector3(probe.x, seaLocalY - 50f, probe.z), out var hit, mask))
                    {
                        float hy = hit.point.y - seaLocalY;
                        if (hy > 0.5f)
                        {
                            gGlobalY = hy;
                            isLand = true;
                        }
                    }
                    terrainSamples[sampleCount++] = new SeaWraithRules.TerrainSample(d, gGlobalY, isLand);
                }
            }

            public bool HandleSeek()
            {
                if (missile == null || seeker == null || !missile.LocalSim || missile.rb == null) return false;

                // Ensure folding wings deploy even if we take over early
                if (F_CmFinsDeployed != null && !(bool)F_CmFinsDeployed.GetValue(seeker) && missile.timeSinceSpawn > 0.4f)
                {
                    missile.DeployFins();
                    F_CmFinsDeployed.SetValue(seeker, true);
                }
                if (F_CmGuidance != null && !(bool)F_CmGuidance.GetValue(seeker))
                    return false;

                // Refresh target position/velocity and guard against friendly-capture hits
                Unit tgt = F_SeekerTarget?.GetValue(seeker) as Unit;
                if (tgt != null && !tgt.disabled)
                {
                    if (targetHQAtLaunch != null && tgt.NetworkHQ != targetHQAtLaunch && tgt.NetworkHQ == missile.NetworkHQ && missile.timeSinceSpawn > 10f)
                    {
                        missile.Detonate(missile.rb.velocity, false, false);
                        return true;
                    }
                    isGroundTarget = !IsShipUnit(tgt);
                    if (targetPart == null)
                        targetPart = (F_CmTargetPart?.GetValue(seeker) as Transform) ?? tgt.GetRandomPart();

                    GlobalPosition? hqPos = missile.NetworkHQ != null ? missile.NetworkHQ.GetKnownPosition(tgt) : null;
                    float roughDist = Vector3.Distance(tgt.GlobalPosition() - missile.GlobalPosition(), Vector3.zero);
                    if (roughDist <= 12500f || hqPos == null || tgt.LineOfSight(missile.transform.position, 1000f))
                    {
                        lastKnownPos = tgt.GlobalPosition();
                        lastKnownVel = tgt.rb != null ? tgt.rb.velocity : Vector3.zero;
                    }
                    else
                    {
                        lastKnownPos = hqPos.Value;
                        lastKnownVel = tgt.rb != null ? tgt.rb.velocity : Vector3.zero;
                    }
                    F_CmKnownPos?.SetValue(seeker, lastKnownPos);
                }
                else if (F_CmKnownPos != null)
                {
                    var kp = (GlobalPosition)F_CmKnownPos.GetValue(seeker);
                    if (kp != default) lastKnownPos = kp;
                }

                GlobalPosition mPos = missile.GlobalPosition();
                Vector3 delta = lastKnownPos - mPos;
                float dist = delta.magnitude;

                // WARHEAD ARMING FIX: arm reliably once clear of launcher and approaching target (never arrive unarmed!)
                if (SeaWraithRules.ShouldArm(missile.timeSinceSpawn, dist, missile.IsArmed()))
                    missile.Arm();
                if (!missile.IsTangible() && missile.timeSinceSpawn > 1.0f)
                    missile.SetTangible(true);

                // First 2.2 s: let booster clear the aircraft and wings unfold cleanly
                if (missile.timeSinceSpawn < 2.2f)
                    return false;

                // Keep radarAlt fresh at low altitude so ship radar sea-clutter (1/radarAlt^2) reflects true 3.5-5 m skim
                float now = Time.time;
                if (mPos.y < 140f && now - lastRadarAltTick >= 0.10f)
                {
                    lastRadarAltTick = now;
                    missile.UpdateRadarAlt();
                }

                // Respect player-assigned tactical waypoints outside coordination range
                bool hasCustomWaypoint = false;
                GlobalPosition navGoal = lastKnownPos;
                if (dist > SeaWraithRules.CoordEntryRange && F_CmAimPos != null)
                {
                    var wp = (GlobalPosition)F_CmAimPos.GetValue(seeker);
                    if (wp != default && !FastMath.InRange(wp, lastKnownPos, 600f) && !seeker.CheckWaypoint())
                    {
                        hasCustomWaypoint = true;
                        navGoal = wp;
                    }
                }

                // Join/update salvo once heading for target inside scan range (28 km allows terrain masking before 22 km split)
                if (!hasCustomWaypoint && dist <= 28000f)
                {
                    if (salvo == null)
                        salvo = SeaWraithSalvoCoordinator.Join(this, targetKey, SeaWraithSalvoCoordinator.HqKeyOf(missile.NetworkHQ), lastKnownPos);
                    SeaWraithSalvoCoordinator.UpdateSalvo(salvo, lastKnownPos, !isGroundTarget, now);
                }

                float spd = Mathf.Max(missile.speed, 180f);
                float dt = Time.fixedDeltaTime;
                float tGo = Mathf.Min(dist / spd, 15f);
                GlobalPosition lead = hasCustomWaypoint ? navGoal : (lastKnownPos + lastKnownVel * tGo);
                Vector3 toLead = lead - mPos;
                Vector3 horiz = new Vector3(toLead.x, 0f, toLead.z);
                float hDist = Mathf.Max(horiz.magnitude, 1f);
                Vector3 fwd = horiz / hDist;
                Vector3 right = Vector3.Cross(Vector3.up, fwd).normalized;

                // Compute TOT throttle & path stretch when part of a coordinated salvo
                float throttle = SeaWraithRules.MaxCruiseThrottle;
                float flankStretch = 1.0f;
                float straightStretchLat = 0f;
                if (!hasCustomWaypoint && salvo != null && salvo.Members.Count > 1 && dist <= SeaWraithRules.CoordRange)
                {
                    RefreshPathEstimate(lastKnownPos);
                    SeaWraithRules.ComputeTotControl(
                        estRemainingPath,
                        spd,
                        hDist,
                        salvo.TargetTtg,
                        salvo.Members.Count,
                        out throttle,
                        out flankStretch,
                        out straightStretchLat);
                }
                missile.SetThrottle(throttle);

                // =================================================================
                // DUAL-ROLE GROUND ATTACK (multi-point terrain hugging + terrain/speed-aware top-attack dive)
                // =================================================================
                Vector3 mVel = missile.rb.velocity;
                float vCloseH = Mathf.Max(
                    Vector3.Dot(new Vector3(mVel.x - lastKnownVel.x, 0f, mVel.z - lastKnownVel.z), fwd),
                    spd * 0.45f);

                if (isGroundTarget)
                {
                    float groundTargetY = lead.y;
                    float lookG = Mathf.Min(hDist, Mathf.Max(spd * 1.6f, 900f));
                    float popStartRange = SeaWraithRules.GroundPopUpStartRange;

                    if (!hasCustomWaypoint && (groundAttackState.IsActive || hDist <= 10500f))
                    {
                        Vector3 localPos = missile.transform.position;
                        Vector3 targetLocalPos = localPos + toLead;
                        SampleTerminalTerrain(localPos, fwd, hDist, out float termCurGY, out _, out int termCnt);
                        float curAgl = Mathf.Max(mPos.y - termCurGY, 0f);
                        bool hasPhysicsCleanLos = CheckGroundCleanLos(localPos, targetLocalPos, hDist, curAgl);

                        // A short reverse slope can fall between the long-range terrain samples.
                        if (!groundAttackState.IsActive && groundAttackState.Profile == SeaWraithRules.LandProfile.HighArc
                            && hDist >= 10000f && curAgl < 1000f)
                            groundAttackState.SteepApproach = true;
                        else if (!groundAttackState.IsActive && hDist > 8000f && !hasPhysicsCleanLos)
                        {
                            Vector3 end = targetLocalPos + Vector3.up * 3f;
                            Vector3 back = Vector3.up * 0.45f - fwd;
                            groundAttackState.SteepApproach = Physics.Linecast(end + back * 500f,
                                end + back * 30f, PhysicsLayers.AutopilotAvoid.value);
                        }

                        if (SeaWraithRules.ComputeGroundAttack(
                            ref groundAttackState,
                            mPos.y,
                            mVel.y,
                            spd,
                            vCloseH,
                            hDist,
                            groundTargetY,
                            termCurGY,
                            lookG,
                            terrainSamples,
                            termCnt,
                            hasPhysicsCleanLos,
                            dt,
                            out float strikeAimY,
                            out float strikeThrottle,
                            out popStartRange,
                            out bool aimAtTarget))
                        {
                            committedDive = groundAttackState.IsTerminal;
                            missile.SetThrottle(strikeThrottle);
                            GlobalPosition strikeAim = aimAtTarget
                                ? new GlobalPosition(lead.x, strikeAimY, lead.z)
                                : new GlobalPosition(mPos.x + fwd.x * lookG, strikeAimY, mPos.z + fwd.z * lookG);
                            missile.SetAimpoint(strikeAim, lastKnownVel);
                            return true;
                        }
                    }

                    // En-route terrain-following with dual-direction (aim + velocity) lookahead and higher overland clearance
                    Vector3 velHoriz = new Vector3(mVel.x, 0f, mVel.z);
                    Vector3? velDirH = velHoriz.sqrMagnitude > 25f ? (Vector3?)velHoriz.normalized : null;

                    float latG = 0f;
                    if (!hasCustomWaypoint && !groundAttackState.IsActive && hDist <= 9500f && hDist > popStartRange + 1200f)
                    {
                        float envInG = SeaWraithRules.SmoothStep(9500f, 7200f, hDist);
                        float envOutG = SeaWraithRules.SmoothStep(popStartRange + 1200f, popStartRange + 2400f, hDist);
                        latG = Mathf.Sin(now * groundWeaveOmega + groundWeavePhase) * 260f * envInG * envOutG;
                    }
                    Vector3 aimFlatG = fwd * lookG + right * latG;
                    Vector3 dirG = aimFlatG.sqrMagnitude > 1f ? aimFlatG.normalized : fwd;
                    SampleForwardTerrain(missile.transform.position, dirG, spd, hDist, out float curGY, out bool curLandG, out int cntG, velDirH);
                    float aimYG = SeaWraithRules.ComputeSkimAimY(
                        ref altState, mPos.y, mVel.y, spd, 0f, curGY, curLandG,
                        SeaWraithRules.SeaGroundApproachAlt, lookG, terrainSamples, cntG, dt,
                        SeaWraithRules.GroundLandClearAlt);
                    missile.SetAimpoint(new GlobalPosition(mPos.x + aimFlatG.x, aimYG, mPos.z + aimFlatG.z), lastKnownVel);
                    return true;
                }

                // =================================================================
                // ANTI-SHIP COORDINATED ATTACK (5 m -> 3.5 m skim + 4 salvo roles)
                // =================================================================
                float lookAhead = Mathf.Min(hDist, Mathf.Max(spd * 1.7f, 950f));
                var activeRole = (!hasCustomWaypoint && hasRole && dist <= SeaWraithRules.CoordEntryRange)
                    ? role
                    : SeaWraithRules.Role.LowStraight;

                // 1. POP-UP & DIVE role: stay ultra-low (5 m) until ~3.6 km, climb smoothly to ~235 m with predictive crest braking, then PN dive onto ship deck
                if (activeRole == SeaWraithRules.Role.PopUpDive && !hasCustomWaypoint && (committedDive || hDist <= 5500f))
                {
                    float shipDeckY = targetPart != null ? Mathf.Clamp(targetPart.position.y - Datum.LocalSeaY, 3f, 22f) : Mathf.Max(lead.y, 4f);
                    SampleTerminalTerrain(missile.transform.position, fwd, hDist, out float termCurGY, out _, out int termCnt);
                    if (SeaWraithRules.ComputePopUpDive(
                        ref committedDive,
                        mPos.y,
                        mVel.y,
                        spd,
                        vCloseH,
                        hDist,
                        shipDeckY,
                        termCurGY,
                        lookAhead,
                        terrainSamples,
                        termCnt,
                        false,
                        lane,
                        out float popAimY,
                        out float popThrottle,
                        out _))
                    {
                        missile.SetThrottle(popThrottle);
                        float popLaneLat = lane == 0 ? 0f : ((lane & 1) == 1 ? 120f : -120f) * SeaWraithRules.SmoothStep(1100f, 3400f, hDist);
                        GlobalPosition popAim = committedDive
                            ? new GlobalPosition(lead.x, popAimY, lead.z)
                            : new GlobalPosition(mPos.x + fwd.x * lookAhead + right.x * popLaneLat, popAimY, mPos.z + fwd.z * lookAhead + right.z * popLaneLat);
                        missile.SetAimpoint(popAim, lastKnownVel);
                        return true;
                    }
                }

                // 2. Horizontal track selection by role
                Vector3 aimDirHoriz = fwd;
                Vector3 aimFlat = fwd * lookAhead;
                int prefSide = salvo != null ? salvo.PreferredSide : -1;

                if (!hasCustomWaypoint && (activeRole == SeaWraithRules.Role.FlankLeft || activeRole == SeaWraithRules.Role.FlankRight) && dist <= SeaWraithRules.CoordEntryRange)
                {
                    int side = activeRole == SeaWraithRules.Role.FlankLeft ? -1 : +1;
                    // Smoothly adjust flank apex for TOT synchronization while still before turn-in
                    if (!hasFlankPlan || (!flankPlan.PassedApex && hDist > 4500f && Math.Abs(flankStretch - lastFlankStretch) > 0.04f))
                    {
                        lastFlankStretch = Mathf.Lerp(lastFlankStretch, flankStretch, 0.25f);
                        float sideBonus = side < 0 ? (salvo != null ? salvo.LeftMaskScore : 0f) : (salvo != null ? salvo.RightMaskScore : 0f);
                        var salvoAxis = (salvo != null && salvo.AxisInitialized)
                            ? salvo.Axis
                            : new SeaWraithRules.Vec2(fwd.x, fwd.z);
                        var updated = SeaWraithRules.ComputeFlankPlan(
                            new SeaWraithRules.Vec2(lead.x, lead.z),
                            salvoAxis,
                            hasFlankPlan ? flankPlan.EntryDist : hDist,
                            side,
                            lane,
                            lastFlankStretch,
                            sideBonus);
                        updated.PassedApex = hasFlankPlan && flankPlan.PassedApex;
                        flankPlan = updated;
                        hasFlankPlan = true;
                    }

                    var hGoal = SeaWraithRules.ComputeFlankHorizTarget(
                        new SeaWraithRules.Vec2(mPos.x, mPos.z),
                        new SeaWraithRules.Vec2(lead.x, lead.z),
                        ref flankPlan,
                        spd,
                        lookAhead);
                    Vector3 toH = new Vector3(hGoal.X - mPos.x, 0f, hGoal.Z - mPos.z);
                    float toHMag = toH.magnitude;
                    if (toHMag > 1f)
                    {
                        aimDirHoriz = toH / toHMag;
                        aimFlat = aimDirHoriz * Mathf.Min(Mathf.Max(toHMag, 450f), Mathf.Max(lookAhead, 950f));
                    }
                }
                else if (!hasCustomWaypoint && activeRole == SeaWraithRules.Role.LateJink && dist <= SeaWraithRules.CoordEntryRange)
                {
                    float lat = SeaWraithRules.StepLateJink(ref jinkState, serial, lane, targetKey, hDist, dt);
                    aimFlat = fwd * lookAhead + right * lat;
                    aimDirHoriz = aimFlat.sqrMagnitude > 1f ? aimFlat.normalized : fwd;
                }
                else if (!hasCustomWaypoint)
                {
                    // LowStraight (or PopUpDive prior to pop-up): slight lane spread + gentle midcourse TOT bow if very early
                    float laneOff = SeaWraithRules.StraightLaneOffset(lane, prefSide) * SeaWraithRules.SmoothStep(450f, 2200f, hDist);
                    float bowSide = ((serial & 1) == 0 ? 1f : -1f) * straightStretchLat;
                    aimFlat = fwd * lookAhead + right * (laneOff + bowSide);
                    aimDirHoriz = aimFlat.sqrMagnitude > 1f ? aimFlat.normalized : fwd;
                }

                // 3. Final hull impact run (< 450 m): steer horizontally onto ship hull while keeping damped sea-skim & wave-clip guard active!
                float seaWantAlt = SeaWraithRules.DesiredSeaSkimAlt(activeRole, hDist, false);
                if (!hasCustomWaypoint && hDist <= 450f)
                {
                    aimFlat = new Vector3(lead.x - mPos.x, 0f, lead.z - mPos.z);
                    aimDirHoriz = aimFlat.sqrMagnitude > 1f ? aimFlat.normalized : fwd;
                    float partY = targetPart != null ? (targetPart.position.y - Datum.LocalSeaY) : (lead.y + 3.5f);
                    seaWantAlt = Mathf.Clamp(partY, 3.5f, 10.0f);
                }

                // 4. Ultra-low sea-skimming (5.0 m cruise -> 3.5-4.0 m final) + multi-point land lookahead
                SampleForwardTerrain(missile.transform.position, aimDirHoriz, spd, hDist, out float curGroundY, out bool curOverLand, out int sampleCount);
                float aimY = SeaWraithRules.ComputeSkimAimY(
                    ref altState,
                    mPos.y,
                    missile.rb.velocity.y,
                    spd,
                    0f,
                    curGroundY,
                    curOverLand,
                    seaWantAlt,
                    Mathf.Max(aimFlat.magnitude, 250f),
                    terrainSamples,
                    sampleCount,
                    dt);

                GlobalPosition finalAim = new GlobalPosition(mPos.x + aimFlat.x, aimY, mPos.z + aimFlat.z);
                missile.SetAimpoint(finalAim, lastKnownVel);
                return true;
            }
        }

        static Transform FindChild(Transform root, string name)
        {
            if (root == null) return null;
            foreach (var t in root.GetComponentsInChildren<Transform>(true))
                if (t.name == name) return t;
            return null;
        }
    }
}
#endif
