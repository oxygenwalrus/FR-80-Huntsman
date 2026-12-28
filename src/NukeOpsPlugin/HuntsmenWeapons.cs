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
        static readonly FieldInfo F_CmGuidance = AccessTools.Field(typeof(OpticalSeekerCruiseMissile), "guidance");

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
            catch (Exception) { }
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
            catch (Exception) { }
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
            catch (Exception) { }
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
            catch (Exception) { }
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
                else if (key == KeyHeliosRv)
                {
                    var rv = m.GetComponent<HeliosRvController>();
                    if (rv != null) rv.HandleSeek();
                }
            }
            catch (Exception) { }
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
            catch (Exception) { }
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
            catch (Exception) { }
            return true;
        }

        // =========================================================================
        // 4. STRATOS (HW_aerospace_craft) — Dual-Pulse Anti-Stealth / Anti-Missile Interceptor
        // =========================================================================
        static void AfterMissileDisappear(Missile __instance)
        {
            if (Broken) return;
            try { StopStratosFlames(__instance); } catch (Exception) { }
        }

        static void AfterMissileDisabled(Missile __instance, bool newState)
        {
            if (Broken || !newState) return;
            try { StopStratosFlames(__instance); } catch (Exception) { }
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
                    float tGo = Mathf.Clamp(dist / Mathf.Max(vc, 150f), 0.08f, 35f);

                    Vector3 aDivert;
                    if (diving)
                    {
                        // Exact 3D ZEM-APN with gravity compensation straight into target center
                        Vector3 zem = rel + relVel * tGo;
                        Vector3 zemPerp = zem - Vector3.Dot(zem, vDir) * vDir;
                        aDivert = (5.5f * zemPerp) / Mathf.Max(tGo * tGo, 0.10f) + Vector3.up * 9.81f;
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

                    // Swept-segment impact guard: prevents 3,000+ m/s (~60 m/tick) warhead from tunneling through targets!
                    if (missile.IsServer && missile.IsArmed() && dist < Mathf.Max(vMag * Time.fixedDeltaTime * 2.5f, 80f))
                    {
                        Vector3 step = (mVel - lastKnownVel) * Time.fixedDeltaTime;
                        float stepSq = step.sqrMagnitude;
                        float u = stepSq > 1e-4f ? Mathf.Clamp01(Vector3.Dot(rel, step) / stepSq) : 0f;
                        float closest = (rel - step * u).magnitude;
                        float hitRad = Mathf.Clamp(targetRadius * 0.85f, 10f, 28f);
                        if (closest <= hitRad)
                        {
                            missile.Detonate(mVel, true, false);
                        }
                    }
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
                float tGo = Mathf.Min(dist / Mathf.Max(vc, 200f), 16f);
                Vector3 zem = rel + relVel * tGo;
                Vector3 vDir = mVel / spd;
                Vector3 zemPerp = zem - Vector3.Dot(zem, vDir) * vDir;
                Vector3 aCmd = (5.0f * zemPerp) / Mathf.Max(tGo * tGo, 0.14f) + Vector3.up * 9.81f;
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
                float tGo = Mathf.Clamp(dist / Mathf.Max(vc, 150f), 0.06f, 25f);
                Vector3 zem = rel + relVel * tGo;
                Vector3 zemPerp = zem - Vector3.Dot(zem, vDir) * vDir;
                Vector3 aDivert = (5.4f * zemPerp) / Mathf.Max(tGo * tGo, 0.10f) + Vector3.up * 9.81f;
                aDivert -= Vector3.Dot(aDivert, vDir) * vDir;
                float maxA = HeliosRules.DivertG * 9.81f;
                if (aDivert.magnitude > maxA) aDivert = aDivert.normalized * maxA;
                missile.rb.AddForce(aDivert * missile.rb.mass, ForceMode.Force);

                // Swept-segment kinetic impact guard against tunneling at Mach 5-8
                if (missile.IsServer && missile.IsArmed() && dist < Mathf.Max(vMag * Time.fixedDeltaTime * 2.5f, 65f))
                {
                    Vector3 step = (mVel - lastKnownVel) * Time.fixedDeltaTime;
                    float stepSq = step.sqrMagnitude;
                    float u = stepSq > 1e-4f ? Mathf.Clamp01(Vector3.Dot(rel, step) / stepSq) : 0f;
                    float closest = (rel - step * u).magnitude;
                    float hitRad = Mathf.Clamp(targetRadius * 0.80f, 8f, 22f);
                    if (closest <= hitRad)
                        missile.Detonate(mVel, true, false);
                }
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
        // 6. SEA WRAITH (HW_ashm) — Stealth Supersonic Sea-Skimmer + Smooth Wide Sweeping Terminal Arcs
        // =========================================================================
        sealed class AShMController : MonoBehaviour
        {
            Missile missile;
            OpticalSeekerCruiseMissile seeker;
            GlobalPosition lastKnownPos;
            Vector3 lastKnownVel;
            float phaseOffset;
            bool isGroundTarget;
            bool committedDive;

            static bool IsShipUnit(Unit u)
            {
                return u != null && u.GetType().Name.IndexOf("Ship", StringComparison.OrdinalIgnoreCase) >= 0;
            }

            public void Setup(Missile m, OpticalSeekerCruiseMissile s, Unit target, GlobalPosition aim)
            {
                missile = m;
                seeker = s;
                lastKnownPos = target != null ? target.GlobalPosition() : aim;
                lastKnownVel = target != null && target.rb != null ? target.rb.velocity : Vector3.zero;
                phaseOffset = (m.GetInstanceID() & 7) * 0.7854f; // de-sync salvo arcs so multiple missiles weave smoothly out of phase
                isGroundTarget = target != null ? !IsShipUnit(target) : (aim.y > 4.0f);
                committedDive = false;
            }

            public bool HandleSeek()
            {
                if (missile == null || seeker == null || !missile.LocalSim) return false;
                if (F_CmGuidance != null && !(bool)F_CmGuidance.GetValue(seeker)) return false;

                Unit tgt = F_SeekerTarget?.GetValue(seeker) as Unit;
                if (tgt != null && !tgt.disabled)
                {
                    lastKnownPos = tgt.GlobalPosition();
                    lastKnownVel = tgt.rb != null ? tgt.rb.velocity : Vector3.zero;
                    isGroundTarget = !IsShipUnit(tgt);
                }
                else if (F_CmKnownPos != null)
                {
                    var kp = (GlobalPosition)F_CmKnownPos.GetValue(seeker);
                    if (kp != default) lastKnownPos = kp;
                }

                GlobalPosition mPos = missile.GlobalPosition();
                Vector3 delta = lastKnownPos - mPos;
                float dist = delta.magnitude;

                // Outside 9.5 km: let native OpticalSeekerCruiseMissile fly ultra-low terrain/sea-skimming cruise
                if (dist > 9500f || missile.timeSinceSpawn < 3.0f)
                    return false;

                float spd = Mathf.Max(missile.speed, 220f);
                float tGo = Mathf.Min(dist / spd, 15f);
                GlobalPosition lead = lastKnownPos + lastKnownVel * tGo;
                Vector3 toLead = lead - mPos;
                Vector3 horiz = new Vector3(toLead.x, 0f, toLead.z);
                float hDist = Mathf.Max(horiz.magnitude, 1f);
                Vector3 fwd = horiz / hDist;
                Vector3 right = Vector3.Cross(Vector3.up, fwd).normalized;
                float groundY = Mathf.Max(lead.y, mPos.y - missile.radarAlt);

                // DUAL-ROLE GROUND ATTACK: terrain-following S-weave -> terminal pop-up climb (2.4..1.05 km) -> steep top-attack dive!
                if (isGroundTarget)
                {
                    if (committedDive || hDist <= 1050f)
                    {
                        committedDive = true;
                        GlobalPosition strikeAim = new GlobalPosition(lead.x, lead.y + 1.0f, lead.z);
                        missile.SetAimpoint(strikeAim, lastKnownVel);
                        return true;
                    }

                    // 2.4 km -> 1.05 km: crisp pop-up climb to ~280 m above target for steep top-attack dive geometry
                    if (hDist <= 2400f)
                    {
                        float popupAlt = groundY + 280f;
                        float altErr = popupAlt - mPos.y;
                        float pitchRad = Mathf.Clamp(Mathf.Deg2Rad * 16f + altErr / 950f, Mathf.Deg2Rad * 4f, Mathf.Deg2Rad * 30f);
                        Vector3 aimDir = (fwd * Mathf.Cos(pitchRad) + Vector3.up * Mathf.Sin(pitchRad)).normalized;
                        missile.SetAimpoint(mPos + aimDir * 2500f, lastKnownVel);
                        return true;
                    }

                    // 9.5 km -> 2.4 km: terrain-hugging evasive S-weave safely clear of hills
                    float envInG = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(9500f, 7000f, dist));
                    float envOutG = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(2400f, 3800f, hDist));
                    float weaveG = envInG * envOutG;
                    float lookG = Mathf.Min(hDist, Mathf.Max(spd * 1.6f, 1000f));
                    float latG = Mathf.Sin(missile.timeSinceSpawn * 1.45f + phaseOffset) * 360f * weaveG;
                    float targetYG = groundY + 26f + (0.5f + 0.5f * Mathf.Cos(missile.timeSinceSpawn * 0.85f + phaseOffset)) * 10f * weaveG;
                    Vector3 aimFlatG = fwd * lookG + right * latG;
                    missile.SetAimpoint(new GlobalPosition(mPos.x + aimFlatG.x, targetYG, mPos.z + aimFlatG.z), lastKnownVel);
                    return true;
                }

                // ANTI-SHIP MODE: inside 9.5 km carve wide, smooth sweeping high-speed S-arcs (~4.0 s cycle, ±480 m sweep)
                // easing smoothly into a dead-straight waterline strike over the final 950 m!
                float envIn = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(9500f, 7000f, dist));
                float envOut = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(950f, 2600f, dist));
                float weaveEnv = envIn * envOut;

                float omega = 1.55f;
                float lookAheadDist = Mathf.Min(hDist, Mathf.Max(spd * 1.8f, 1100f));
                float phase = missile.timeSinceSpawn * omega + phaseOffset;
                float latOffset = Mathf.Sin(phase) * 480f * weaveEnv;
                float vertUndulate = (0.5f + 0.5f * Mathf.Cos(missile.timeSinceSpawn * 0.85f + phaseOffset)) * 12f * weaveEnv;

                float targetY = dist > 950f
                    ? Mathf.Max(lead.y + 5.5f, 7.5f) + vertUndulate
                    : Mathf.Max(lead.y + 2.5f, 4.0f);

                Vector3 aimFlat = fwd * lookAheadDist + right * latOffset;
                GlobalPosition finalAim = new GlobalPosition(mPos.x + aimFlat.x, targetY, mPos.z + aimFlat.z);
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
