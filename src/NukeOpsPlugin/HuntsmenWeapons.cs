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
    //   - HW_longspear : 35 km NEZ hyper-agile Mach 6.55 ARH interceptor (75G ZEM-APN + thin-air TVC divert) + wide-envelope 28 m swept-CPA proximity fuse for 60-yield warhead.
    //   - HW_hive      : 10 m AGL terrain-hugging cruise, 1.85 km crisp pitch-up pop-up to ~410 m AGL, 680 m bay door open + 12x HW_dart ripple spawn (Unit.RpcDamage MP sync).
    //   - HW_dart      : DeployFins HW_dart_folded -> HW_dart_open swap + 3-phase top-attack profile:
    //                    (1) strong aerobrake slowing ~195 -> 45-60 m/s while holding rocket off and pitching nose steeply down onto unique target,
    //                    (2) immediate boost ignition once braked & aligned downward,
    //                    (3) high-G 3D ZEM-APN top-attack dive at ~430-460 m/s.
    //   - HW_shrike2   : 10 m AGL SEAD cruise + 15 km rear-stage separation (Unit.RpcDamage debris detach, mass/aero/RCS shift, immediate Stage-2 Mach 4.17 ignition).
    // Archangel (HW_archangel) and Maul (HW_maul) run 100% natively on stock Nuclear Option components with zero runtime hooks.
    internal static class HuntsmenWeapons
    {
        internal const string KeyLongspear = "HW_longspear";
        internal const string KeyHive = "HW_hive";
        internal const string KeyDart = "HW_dart";
        internal const string KeyShrike = "HW_shrike2";
        internal const string KeyStratos = "HW_aerospace_craft";
        internal const string KeyHypersonic = "HW_hypersonic_2stage";
        internal const string KeyAShM = "HW_ashm";

        internal static bool Broken;

        // Cached reflection for private Missile / Seeker fields (verified against Assembly-CSharp.dll v0.34.1)
        static readonly FieldInfo F_Motors = AccessTools.Field(typeof(Missile), "motors");
        static readonly FieldInfo F_MotorStage = AccessTools.Field(typeof(Missile), "motorStage");
        static readonly FieldInfo F_FinArea = AccessTools.Field(typeof(Missile), "finArea");
        static readonly FieldInfo F_CurrentFinArea = AccessTools.Field(typeof(Missile), "currentFinArea");
        static readonly FieldInfo F_SupersonicDrag = AccessTools.Field(typeof(Missile), "supersonicDrag");
        static readonly FieldInfo F_GLimit = AccessTools.Field(typeof(Missile), "gLimit");
        static readonly FieldInfo F_ProxyFuse = AccessTools.Field(typeof(Missile), "proxyFuse");
        static readonly FieldInfo F_AirDensity = AccessTools.Field(typeof(Missile), "airDensity");
        static readonly FieldInfo F_MissileTarget = AccessTools.Field(typeof(Missile), "target");

        static readonly FieldInfo F_SeekerMissile = AccessTools.Field(typeof(MissileSeeker), "missile");
        static readonly FieldInfo F_SeekerTarget = AccessTools.Field(typeof(MissileSeeker), "targetUnit");
        static readonly FieldInfo F_ArhKnownPos = AccessTools.Field(typeof(ARHSeeker), "knownPos");
        static readonly FieldInfo F_ArhKnownVel = AccessTools.Field(typeof(ARHSeeker), "knownVel");
        static readonly FieldInfo F_ArhGuidance = AccessTools.Field(typeof(ARHSeeker), "guidance");
        static readonly FieldInfo F_ArhTermRange = AccessTools.Field(typeof(ARHSeeker), "terminalRange");

        static readonly FieldInfo F_OptKnownPos = AccessTools.Field(typeof(OpticalSeeker), "knownPos");
        static readonly FieldInfo F_OptKnownVel = AccessTools.Field(typeof(OpticalSeeker), "knownVel");
        static readonly FieldInfo F_OptGuidance = AccessTools.Field(typeof(OpticalSeeker), "guidance");
        static readonly FieldInfo F_OptLoftAmount = AccessTools.Field(typeof(OpticalSeeker), "loftAmount");

        static readonly FieldInfo F_CmKnownPos = AccessTools.Field(typeof(OpticalSeekerCruiseMissile), "knownPos");
        static readonly FieldInfo F_CmKnownVel = AccessTools.Field(typeof(OpticalSeekerCruiseMissile), "knownVel");
        static readonly FieldInfo F_CmGuidance = AccessTools.Field(typeof(OpticalSeekerCruiseMissile), "guidance");
        static readonly FieldInfo F_CmAltTarget = AccessTools.Field(typeof(OpticalSeekerCruiseMissile), "altitudeTarget");

        static FieldInfo F_MotorTopSpeed;
        static FieldInfo F_MotorFuelMass;
        static FieldInfo F_MotorDelayTimer;

        // Global short-lived claim table so neither Darts from one Hive nor multi-Hive salvos double-target the same unit
        static readonly Dictionary<PersistentID, float> ClaimedTargets = new Dictionary<PersistentID, float>();
        static readonly List<Unit> UnitBuf = new List<Unit>(128);

        static void PruneClaims(float now)
        {
            if (ClaimedTargets.Count == 0) return;
            var expired = new List<PersistentID>();
            foreach (var kv in ClaimedTargets)
                if (kv.Value <= now) expired.Add(kv.Key);
            for (int i = 0; i < expired.Count; i++) ClaimedTargets.Remove(expired[i]);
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
                var mDeploy = AccessTools.Method(typeof(Missile), "DeployFins");
                var optInit = AccessTools.Method(typeof(OpticalSeeker), "Initialize");
                var optSeek = AccessTools.Method(typeof(OpticalSeeker), "Seek");
                var optSlow = AccessTools.Method(typeof(OpticalSeeker), "SlowChecks");
                var cmInit = AccessTools.Method(typeof(OpticalSeekerCruiseMissile), "Initialize");
                var cmSeek = AccessTools.Method(typeof(OpticalSeekerCruiseMissile), "Seek");
                var cmSlow = AccessTools.Method(typeof(OpticalSeekerCruiseMissile), "SlowChecks");

                if (arhInit != null) harmony.Patch(arhInit, postfix: new HarmonyMethod(typeof(HuntsmenWeapons), nameof(AfterArhInit)));
                if (arhSeek != null) harmony.Patch(arhSeek, postfix: new HarmonyMethod(typeof(HuntsmenWeapons), nameof(AfterArhSeek)));
                if (mFixed != null) harmony.Patch(mFixed, prefix: new HarmonyMethod(typeof(HuntsmenWeapons), nameof(BeforeMissileFixed)));
                if (mDeploy != null) harmony.Patch(mDeploy, postfix: new HarmonyMethod(typeof(HuntsmenWeapons), nameof(AfterDeployFins)));
                if (optInit != null) harmony.Patch(optInit, postfix: new HarmonyMethod(typeof(HuntsmenWeapons), nameof(AfterOpticalInit)));
                if (optSeek != null) harmony.Patch(optSeek, postfix: new HarmonyMethod(typeof(HuntsmenWeapons), nameof(AfterOpticalSeek)));
                if (optSlow != null) harmony.Patch(optSlow, prefix: new HarmonyMethod(typeof(HuntsmenWeapons), nameof(BeforeOpticalSlowChecks)));
                if (cmInit != null) harmony.Patch(cmInit, postfix: new HarmonyMethod(typeof(HuntsmenWeapons), nameof(AfterCruiseInit)));
                if (cmSeek != null) harmony.Patch(cmSeek, prefix: new HarmonyMethod(typeof(HuntsmenWeapons), nameof(BeforeCruiseSeek)));
                if (cmSlow != null) harmony.Patch(cmSlow, prefix: new HarmonyMethod(typeof(HuntsmenWeapons), nameof(BeforeCruiseSlowChecks)));

                Plugin.Log.LogInfo("Huntsmen weapons runtime controllers active (Longspear, Stratos, Hive+Dart, Shrike II, Sea Wraith AShM, Starhammer Hypersonic)");
            }
            catch (Exception e)
            {
                Broken = true;
                Plugin.Log.LogError($"Huntsmen weapons: patch failed ({e.GetType().Name}: {e.Message})");
            }
        }

        // =========================================================================
        // 1. LONGSPEAR — 35 km NEZ Hyper-Agile Mach 6.5 Interceptor + Wide-Envelope Prox Fuse
        // =========================================================================
        sealed class LongspearState : MonoBehaviour
        {
            public ARHSeeker seeker;
            public bool loftMode;
            public bool inTerminal;
            public float cruiseAlt;
            public float climbMaxRad;
            public float diveTriggerDist;
            public bool fused;
        }

        static void AfterArhInit(ARHSeeker __instance, Unit target, GlobalPosition aimpoint)
        {
            if (Broken) return;
            try
            {
                var m = F_SeekerMissile?.GetValue(__instance) as Missile;
                string key = KeyOf(m);
                if (key == KeyStratos)
                {
                    var sc = m.GetComponent<StratosController>() ?? m.gameObject.AddComponent<StratosController>();
                    sc.Setup(m, __instance, target, aimpoint);
                    return;
                }
                if (key != KeyLongspear) return;
                var st = m.GetComponent<LongspearState>() ?? m.gameObject.AddComponent<LongspearState>();
                st.seeker = __instance;
                st.fused = false;

                // Replace stock single-part ProxyFuse (which can trigger early at 0.25*speed ~ 540 m on high-speed near misses)
                // with our dedicated wide-envelope 28 m swept-CPA proximity fuse calibrated to the 60-yield warhead.
                if (F_ProxyFuse != null) F_ProxyFuse.SetValue(m, null);

                GlobalPosition mPos = m.GlobalPosition();
                GlobalPosition tPos = target != null ? target.GlobalPosition() : aimpoint;
                Vector3 tVel = target != null && target.rb != null ? target.rb.velocity : Vector3.zero;
                Vector3 rel = tPos - mPos;
                float dist = rel.magnitude;
                Vector3 los = dist > 1f ? rel / dist : m.transform.forward;
                float closing = Vector3.Dot(los, -tVel);
                float rEff = Mathf.Max(0f, dist - closing * 17.0f); // 17.0 s high-energy Mach 6.5 burn

                // Inside 36 km NEZ: pure direct flat 75G ZEM-APN; beyond 36 km: mild energy-preserving arc only
                st.loftMode = rEff > 36000f;
                st.inTerminal = !st.loftMode;
                float excessKm = Mathf.Max((rEff - 36000f) / 1000f, 0f);
                float refAlt = Mathf.Max(mPos.y, tPos.y);
                st.cruiseAlt = Mathf.Min(refAlt + Mathf.Min(2200f + 120f * excessKm, 4200f), 14500f);
                st.climbMaxRad = Mathf.Deg2Rad * Mathf.Min(10f + 0.35f * excessKm, 16f);
                st.diveTriggerDist = Mathf.Clamp(0.55f * rEff, 22000f, 30000f);
            }
            catch (Exception e) { Plugin.Log.LogWarning("Longspear Init: " + e.Message); }
        }

        static bool TrySweptProxDetonate(Missile m, LongspearState st, Vector3 mPosLocal, Vector3 mVel, Vector3 tPosLocal, Vector3 tVel, float fuseRadius)
        {
            Vector3 rel = tPosLocal - mPosLocal; // missile -> target
            float distSq = rel.sqrMagnitude;
            float dtStep = Time.fixedDeltaTime * 1.15f;
            Vector3 vRel = mVel - tVel;
            float vRelSq = vRel.sqrMagnitude;
            float maxCheck = fuseRadius + Mathf.Sqrt(vRelSq) * dtStep + 10f;
            if (distSq > maxCheck * maxCheck) return false;

            float u = vRelSq > 1e-2f ? Vector3.Dot(rel, vRel) / vRelSq : 0f;
            // Trigger at exact closest point of approach (CPA) during this tick, or immediately if already inside fuse radius & receding
            if (u <= dtStep)
            {
                float uClamped = Mathf.Clamp(u, 0f, dtStep);
                float cpaDist = (rel - vRel * uClamped).magnitude;
                if (cpaDist <= fuseRadius)
                {
                    st.fused = true;
                    Vector3 detPos = mPosLocal + mVel * uClamped;
                    m.transform.position = detPos;
                    if (m.rb != null) m.rb.MovePosition(detPos);
                    m.Detonate(mVel, false, false);
                    return true;
                }
            }
            return false;
        }

        static void CheckLongspearLargeProxFuse(Missile m)
        {
            if (m == null || m.disabled || !m.IsServer || !m.IsArmed() || m.rb == null || m.timeSinceSpawn < 0.45f) return;
            var st = m.GetComponent<LongspearState>();
            if (st == null || st.fused) return;

            // Keep stock ProxyFuse nulled even if ARHSeeker re-acquires and calls SetProxyFuse
            if (F_ProxyFuse != null && F_ProxyFuse.GetValue(m) != null)
                F_ProxyFuse.SetValue(m, null);

            Vector3 mPosLocal = m.transform.position;
            Vector3 mVel = m.rb.velocity;
            Unit primary = (st.seeker != null ? F_SeekerTarget?.GetValue(st.seeker) as Unit : null)
                        ?? (F_MissileTarget != null ? F_MissileTarget.GetValue(m) as Unit : null);
            if (primary != null && !primary.disabled)
            {
                Vector3 tVel = primary.rb != null ? primary.rb.velocity : Vector3.zero;
                float fuseR = 26.0f + Mathf.Clamp(primary.maxRadius * 0.40f, 0f, 12.0f); // 28-38 m large-warhead fuse envelope
                if (TrySweptProxDetonate(m, st, mPosLocal, mVel, primary.transform.position, tVel, fuseR))
                    return;
            }

            // Secondary wide-envelope RF/laser prox scan for any hostile aircraft/missile crossing our 26 m fuse sphere (handles HOJ / detached parts)
            UnitBuf.Clear();
            BattlefieldGrid.GetUnitsInRangeNonAlloc(m.GlobalPosition(), 65f, UnitBuf);
            for (int i = 0; i < UnitBuf.Count; i++)
            {
                Unit u = UnitBuf[i];
                if (u == null || u.disabled || u == m || u == primary || u == m.owner) continue;
                if (!(u is Aircraft) && !(u is Missile)) continue;
                if (m.NetworkHQ != null && u.NetworkHQ == m.NetworkHQ) continue;
                Vector3 tVel = u.rb != null ? u.rb.velocity : Vector3.zero;
                float fuseR = 24.0f + Mathf.Clamp(u.maxRadius * 0.35f, 0f, 10.0f);
                if (TrySweptProxDetonate(m, st, mPosLocal, mVel, u.transform.position, tVel, fuseR))
                    return;
            }
        }

        static void BeforeMissileFixed(Missile __instance)
        {
            if (Broken) return;
            try
            {
                if (!__instance.LocalSim) return;
                string key = KeyOf(__instance);
                if (key == KeyLongspear)
                {
                    float alt = Mathf.Max(0f, __instance.GlobalPosition().y);
                    float sos = LevelInfo.GetSpeedOfSound(alt);
                    float cap = 6.55f * sos; // Blazing Mach 6.55 NEZ sprint governor

                    if (F_Motors != null && F_MotorStage != null && F_MotorTopSpeed != null)
                    {
                        var arr = F_Motors.GetValue(__instance) as Array;
                        int stage = (int)F_MotorStage.GetValue(__instance);
                        if (arr != null && stage >= 0 && stage < arr.Length)
                        {
                            var motor = arr.GetValue(stage);
                            if (motor != null) F_MotorTopSpeed.SetValue(motor, cap);
                        }
                    }
                    float spd = __instance.speed;
                    float featherStart = 0.985f * cap;
                    float thr = spd <= featherStart ? 1f : Mathf.Clamp01((cap - spd) / Mathf.Max(cap - featherStart, 1f));
                    __instance.SetThrottle(thr);

                    CheckLongspearLargeProxFuse(__instance);
                }
                else if (key == KeyDart)
                {
                    var dc = __instance.GetComponent<DartController>();
                    if (dc != null) dc.OnFixedUpdate();
                }
                else if (key == KeyStratos)
                {
                    var sc = __instance.GetComponent<StratosController>();
                    if (sc != null) sc.OnFixedUpdate();
                }
                else if (key == KeyHypersonic)
                {
                    var hc = __instance.GetComponent<HypersonicController>();
                    if (hc != null) hc.OnFixedUpdate();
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
                string key = KeyOf(m);
                if (key == KeyStratos)
                {
                    var sc = m.GetComponent<StratosController>();
                    if (sc != null) sc.HandleSeek();
                    return;
                }
                if (key != KeyLongspear) return;
                if (F_ArhGuidance != null && !(bool)F_ArhGuidance.GetValue(__instance)) return;

                var st = m.GetComponent<LongspearState>();
                if (st == null || m.rb == null) return;

                GlobalPosition mPos = m.GlobalPosition();
                GlobalPosition kPos = F_ArhKnownPos != null ? (GlobalPosition)F_ArhKnownPos.GetValue(__instance) : mPos + m.transform.forward * 10000f;
                Vector3 kVel = F_ArhKnownVel != null ? (Vector3)F_ArhKnownVel.GetValue(__instance) : Vector3.zero;
                Vector3 rel = kPos - mPos;
                float dist = rel.magnitude;
                if (dist < 10f) return;

                Vector3 mVel = m.rb.velocity;
                float spd = Mathf.Max(mVel.magnitude, 60f);
                Vector3 relVel = kVel - mVel;
                float vc = Mathf.Max(-Vector3.Dot(relVel, rel / dist), spd * 0.55f);
                float tGo = dist / Mathf.Max(vc, 100f);

                if (!st.inTerminal && (dist <= st.diveTriggerDist || tGo <= 13f))
                    st.inTerminal = true;

                if (st.inTerminal)
                {
                    // High-gain 75G 3D ZEM-APN with gravity compensation for razor-sharp Mach 6.5 NEZ intercepts
                    float tEff = Mathf.Min(tGo, 9.0f);
                    Vector3 zem = rel + relVel * tEff;
                    Vector3 vDir = mVel / spd;
                    Vector3 zemPerp = zem - Vector3.Dot(zem, vDir) * vDir;
                    Vector3 aCmd = (4.8f * zemPerp) / Mathf.Max(tEff * tEff, 0.12f) + Vector3.up * 9.81f;
                    aCmd -= Vector3.Dot(aCmd, vDir) * vDir;
                    float maxA = 75f * 9.81f;
                    if (aCmd.magnitude > maxA) aCmd = aCmd.normalized * maxA;

                    // Subtle TVC jet-vane lateral divert assist while powered in thin upper air so high-alt NEZ shots stay 75G-agile
                    int stage = F_MotorStage != null ? (int)F_MotorStage.GetValue(m) : 99;
                    float airRho = F_AirDensity != null ? (float)F_AirDensity.GetValue(m) : 1f;
                    if (stage < 2 && airRho < 0.45f && m.timeSinceSpawn > 0.35f)
                    {
                        float thinBoost = Mathf.Clamp01((0.45f - airRho) / 0.40f);
                        Vector3 tvcDivert = Vector3.ClampMagnitude(aCmd * (0.45f * thinBoost), 28f * 9.81f);
                        m.rb.AddForce(tvcDivert * m.rb.mass, ForceMode.Force);
                    }

                    Vector3 desiredDir = (mVel + aCmd * Mathf.Min(tEff * 0.38f, 1.0f)).normalized;
                    m.SetAimpoint(mPos + desiredDir * Mathf.Min(dist, 9000f), kVel);
                }
                else
                {
                    // Mild energy-preserving arc only for >36 km edge shots
                    Vector3 horiz = new Vector3(rel.x, 0f, rel.z);
                    float hDist = Mathf.Max(horiz.magnitude, 1f);
                    Vector3 hDir = horiz / hDist;
                    float yPred = mPos.y + mVel.y * 2.5f;
                    float directLosAngle = Mathf.Atan2(rel.y, hDist);
                    float gammaCmd = Mathf.Clamp((st.cruiseAlt - yPred) / 3600f, -0.08f, st.climbMaxRad);
                    gammaCmd = Mathf.Max(gammaCmd, directLosAngle);
                    Vector3 aimDir = (hDir * Mathf.Cos(gammaCmd) + Vector3.up * Mathf.Sin(gammaCmd)).normalized;
                    m.SetAimpoint(mPos + aimDir * 9000f, kVel);
                }
            }
            catch (Exception) { }
        }

        // =========================================================================
        // 2. DART — Fin Swap + Aerobrake -> Nose-Over -> Top-Attack Boost Dive
        // =========================================================================
        static void AfterDeployFins(Missile __instance)
        {
            if (Broken) return;
            try
            {
                if (KeyOf(__instance) != KeyDart) return;
                Transform folded = FindChild(__instance.transform, "HW_dart_folded");
                Transform open = FindChild(__instance.transform, "HW_dart_open");
                if (folded != null) folded.gameObject.SetActive(false);
                if (open != null) open.gameObject.SetActive(true);
            }
            catch (Exception) { }
        }

        static void AfterOpticalInit(OpticalSeeker __instance, Unit target, GlobalPosition aimpoint)
        {
            if (Broken) return;
            try
            {
                var m = F_SeekerMissile?.GetValue(__instance) as Missile;
                string key = KeyOf(m);
                if (key == KeyDart)
                {
                    var dc = m.GetComponent<DartController>() ?? m.gameObject.AddComponent<DartController>();
                    dc.BindSeeker(m, __instance, target, aimpoint);
                }
                else if (key == KeyHypersonic)
                {
                    var hc = m.GetComponent<HypersonicController>() ?? m.gameObject.AddComponent<HypersonicController>();
                    hc.Setup(m, __instance, target, aimpoint);
                }
            }
            catch (Exception) { }
        }

        static void AfterOpticalSeek(OpticalSeeker __instance)
        {
            if (Broken) return;
            try
            {
                var m = F_SeekerMissile?.GetValue(__instance) as Missile;
                if (m == null || !m.LocalSim) return;
                string key = KeyOf(m);
                if (key == KeyDart)
                {
                    var dc = m.GetComponent<DartController>();
                    if (dc != null) dc.HandleSeek();
                }
                else if (key == KeyHypersonic)
                {
                    var hc = m.GetComponent<HypersonicController>();
                    if (hc != null) hc.HandleSeek();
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
                if (key == KeyDart)
                {
                    var dc = m.GetComponent<DartController>();
                    if (dc != null && !dc.boostIgnited)
                    {
                        if (!m.IsTangible() && m.timeSinceSpawn > 0.2f)
                            m.SetTangible(true);
                        return false; // never self-destruct or force loftAmount=1 during low-speed aerobrake / nose-over
                    }
                }
                else if (key == KeyHypersonic)
                {
                    if (!m.IsTangible() && m.timeSinceSpawn > 1.2f)
                        m.SetTangible(true);
                    if (!m.IsArmed() && m.timeSinceSpawn > 3.0f)
                        m.Arm();
                    // Never prematurely self-destruct during stratospheric climb/apogee coast
                    if (m.timeSinceSpawn > 240f || (m.timeSinceSpawn > 35f && m.speed < 220f))
                        m.Detonate(m.rb != null ? m.rb.velocity : Vector3.zero, false, false);
                    return false;
                }
            }
            catch (Exception) { }
            return true;
        }

        sealed class DartController : MonoBehaviour
        {
            Missile missile;
            OpticalSeeker seeker;
            Unit assignedTarget;
            GlobalPosition aimPos;
            Vector3 aimVel;
            bool hasCustomAim;
            float lastReacquire;
            public bool boostIgnited;

            public void Assign(Missile m, Unit target, GlobalPosition fallbackAim)
            {
                missile = m;
                assignedTarget = target;
                aimPos = target != null ? target.GlobalPosition() : fallbackAim;
                aimVel = target != null && target.rb != null ? target.rb.velocity : Vector3.zero;
                hasCustomAim = true;
                if (seeker == null) seeker = m.GetComponent<OpticalSeeker>();
            }

            public void BindSeeker(Missile m, OpticalSeeker s, Unit target, GlobalPosition aimpoint)
            {
                missile = m;
                seeker = s;
                if (!hasCustomAim)
                {
                    assignedTarget = target;
                    aimPos = target != null ? target.GlobalPosition() : aimpoint;
                    aimVel = target != null && target.rb != null ? target.rb.velocity : Vector3.zero;
                    hasCustomAim = true;
                }
            }

            void RefreshTarget()
            {
                if (assignedTarget != null && !assignedTarget.disabled)
                {
                    aimPos = assignedTarget.GlobalPosition();
                    aimVel = assignedTarget.rb != null ? assignedTarget.rb.velocity : Vector3.zero;
                    return;
                }
                if (seeker != null)
                {
                    Unit st = F_SeekerTarget?.GetValue(seeker) as Unit;
                    if (st != null && !st.disabled)
                    {
                        assignedTarget = st;
                        aimPos = st.GlobalPosition();
                        aimVel = st.rb != null ? st.rb.velocity : Vector3.zero;
                        return;
                    }
                }
                // Opportunistic lock onto a live unclaimed hostile surface target near our fanned aimpoint
                if (missile.IsServer && Time.time - lastReacquire > 0.35f)
                {
                    lastReacquire = Time.time;
                    float now = Time.time;
                    PruneClaims(now);
                    UnitBuf.Clear();
                    BattlefieldGrid.GetUnitsInRangeNonAlloc(aimPos, 450f, UnitBuf);
                    Unit best = null;
                    float bestScore = float.NegativeInfinity;
                    foreach (var u in UnitBuf)
                    {
                        if (u == null || u.disabled || u is Missile || u is Scenery) continue;
                        if (missile.NetworkHQ != null && u.NetworkHQ == missile.NetworkHQ) continue;
                        if (u.speed > 45f) continue;
                        if (ClaimedTargets.TryGetValue(u.persistentID, out float exp) && exp > now) continue;
                        float sc = (u.radar != null ? 100f : 0f) + (u.definition != null ? u.definition.value * 10f : 0f)
                                 - Vector3.Distance(u.GlobalPosition() - aimPos, Vector3.zero) * 0.05f;
                        if (sc > bestScore) { bestScore = sc; best = u; }
                    }
                    if (best != null)
                    {
                        assignedTarget = best;
                        ClaimedTargets[best.persistentID] = now + 20f;
                        missile.SetTarget(best);
                        aimPos = best.GlobalPosition();
                        aimVel = best.rb != null ? best.rb.velocity : Vector3.zero;
                    }
                }
            }

            void SetMotorDelay(float val)
            {
                if (F_Motors == null || F_MotorDelayTimer == null || missile == null) return;
                var arr = F_Motors.GetValue(missile) as Array;
                if (arr != null && arr.Length > 0)
                {
                    var m0 = arr.GetValue(0);
                    if (m0 != null) F_MotorDelayTimer.SetValue(m0, val);
                }
            }

            public void OnFixedUpdate()
            {
                if (missile == null || missile.disabled || missile.rb == null) return;
                RefreshTarget();

                float t = missile.timeSinceSpawn;
                Vector3 vel = missile.rb.velocity;
                float spd = vel.magnitude;

                if (!boostIgnited)
                {
                    GlobalPosition mPos = missile.GlobalPosition();
                    Vector3 rel = aimPos - mPos;
                    float angToTgt = rel.sqrMagnitude > 1f ? Vector3.Angle(missile.transform.forward, rel) : 0f;

                    // Transition to top-attack boost once aerobraked slow AND angled cleanly down onto target (or safety timeout)
                    bool ready = (t >= 1.20f && spd <= 65f && angToTgt <= 14f);
                    bool timeout = (t >= 2.10f);
                    if (ready || timeout)
                    {
                        boostIgnited = true;
                        SetMotorDelay(0f); // ignite rocket immediately with full flame/smoke trail
                        if (!missile.IsArmed()) missile.Arm();
                    }
                    else
                    {
                        SetMotorDelay(0.08f); // keep booster off during aerobrake & nose-over
                        // Strong quadratic aerodynamic braking (capped at 18 G) slows Dart from ~195 -> ~45-55 m/s
                        if (t >= 0.15f && spd > 30f)
                        {
                            float decel = Mathf.Min(0.015f * spd * spd, 18f * 9.81f);
                            missile.rb.AddForce(-(vel / spd) * (decel * missile.rb.mass), ForceMode.Force);
                        }
                    }
                }
            }

            public void HandleSeek()
            {
                if (missile == null || missile.disabled || missile.rb == null) return;
                if (seeker != null && F_OptLoftAmount != null)
                    F_OptLoftAmount.SetValue(seeker, 0f); // never allow stock OpticalSeeker post-burn loft pull-up

                RefreshTarget();
                GlobalPosition mPos = missile.GlobalPosition();
                float t = missile.timeSinceSpawn;

                // Clear Hive belly cleanly for first 0.15 s
                if (t < 0.15f)
                {
                    missile.SetAimpoint(mPos + missile.transform.forward * 500f, Vector3.zero);
                    return;
                }

                // Phase 1: Pure nose-over straight downward onto target during aerobrake
                if (!boostIgnited)
                {
                    missile.SetAimpoint(aimPos, aimVel);
                    return;
                }

                // Phase 3: High-G 3D ZEM-APN with gravity compensation drives velocity vector dead-center onto target
                Vector3 rel = aimPos - mPos;
                float dist = rel.magnitude;
                if (dist < 2f)
                {
                    missile.SetAimpoint(aimPos, aimVel);
                    return;
                }

                Vector3 mVel = missile.rb.velocity;
                float spd = Mathf.Max(mVel.magnitude, 20f);
                Vector3 vDir = mVel / spd;
                Vector3 relVel = aimVel - mVel;
                float vc = Mathf.Max(-Vector3.Dot(relVel, rel / dist), Mathf.Max(spd * 0.5f, 40f));
                float tGo = Mathf.Min(dist / vc, 6f);
                Vector3 zem = rel + relVel * tGo;
                Vector3 zemPerp = zem - Vector3.Dot(zem, vDir) * vDir;
                Vector3 aCmd = (4.5f * zemPerp) / Mathf.Max(tGo * tGo, 0.08f) + Vector3.up * 9.81f;
                aCmd -= Vector3.Dot(aCmd, vDir) * vDir;
                float maxA = 35f * 9.81f;
                if (aCmd.magnitude > maxA) aCmd = aCmd.normalized * maxA;
                Vector3 desiredDir = (mVel + aCmd * Mathf.Min(tGo * 0.45f, 0.55f)).normalized;
                missile.SetAimpoint(mPos + desiredDir * Mathf.Min(dist, 2000f), aimVel);
            }
        }

        // =========================================================================
        // 3. HIVE (+ 12 DARTS) & SHRIKE II (2-STAGE SEPARATION)
        // =========================================================================
        static void AfterCruiseInit(OpticalSeekerCruiseMissile __instance, Unit target, GlobalPosition aimpoint)
        {
            if (Broken) return;
            try
            {
                var m = F_SeekerMissile?.GetValue(__instance) as Missile;
                string key = KeyOf(m);
                if (key == KeyHive)
                {
                    var h = m.GetComponent<HiveController>() ?? m.gameObject.AddComponent<HiveController>();
                    h.Setup(m, __instance, target, aimpoint);
                }
                else if (key == KeyShrike)
                {
                    var s = m.GetComponent<ShrikeController>() ?? m.gameObject.AddComponent<ShrikeController>();
                    s.Setup(m, __instance, target, aimpoint);
                }
                else if (key == KeyAShM)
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
                string key = KeyOf(m);
                if (key == KeyHive)
                {
                    var h = m.GetComponent<HiveController>();
                    if (h != null && h.HandleSeek()) return false;
                }
                else if (key == KeyShrike)
                {
                    var s = m.GetComponent<ShrikeController>();
                    if (s != null && s.HandleSeek()) return false;
                }
                else if (key == KeyAShM)
                {
                    var a = m.GetComponent<AShMController>();
                    if (a != null && a.HandleSeek()) return false;
                }
            }
            catch (Exception) { }
            return true;
        }

        static bool BeforeCruiseSlowChecks(OpticalSeekerCruiseMissile __instance)
        {
            if (Broken) return true;
            try
            {
                var m = F_SeekerMissile?.GetValue(__instance) as Missile;
                if (m == null || KeyOf(m) != KeyHive) return true;
                if (m.disabled) return false;
                m.UpdateRadarAlt();
                if (!m.IsTangible() && m.timeSinceSpawn > 2f)
                    m.SetTangible(true);
                // Keep Hive alive if primary target dies before arrival or while pitching up to dispense
                if (m.timeSinceSpawn > 10f && (m.speed < 75f || m.timeSinceSpawn > 320f))
                    m.Detonate(m.rb.velocity, false, false);
                return false;
            }
            catch (Exception) { }
            return true;
        }

        // -------------------------------------------------------------------------
        // Hive Dispenser Controller (IDamageable for zero-IL Unit.RpcDamage MP sync)
        // -------------------------------------------------------------------------
        sealed class HiveController : MonoBehaviour, IDamageable
        {
            Missile missile;
            OpticalSeekerCruiseMissile seeker;
            GlobalPosition lastKnownPos;
            Vector3 dispenseHeading;
            byte dmgId;
            bool registered;
            bool doorsOpened;
            bool dispensing;
            bool dispensedAll;
            float doorAnim;
            Transform doorL, doorR;
            readonly Transform[] dartSlots = new Transform[12];

            public void Setup(Missile m, OpticalSeekerCruiseMissile s, Unit target, GlobalPosition aim)
            {
                missile = m;
                seeker = s;
                lastKnownPos = target != null ? target.GlobalPosition() : aim;
                doorL = FindChild(m.transform, "HW_hive_door_L");
                doorR = FindChild(m.transform, "HW_hive_door_R");
                for (int i = 0; i < 12; i++)
                    dartSlots[i] = FindChild(m.transform, $"HW_hive_dart_{i + 1:00}");
                if (!registered)
                {
                    dmgId = m.RegisterDamageable(this);
                    registered = true;
                }
            }

            void Update()
            {
                if (doorsOpened && doorAnim < 1f)
                {
                    doorAnim = Mathf.MoveTowards(doorAnim, 1f, Time.deltaTime * 4f);
                    if (doorL != null) doorL.localEulerAngles = new Vector3(0f, 0f, -105f * doorAnim);
                    if (doorR != null) doorR.localEulerAngles = new Vector3(0f, 0f, 105f * doorAnim);
                }
            }

            public bool HandleSeek()
            {
                if (missile == null || seeker == null || !missile.LocalSim) return false;
                if (F_CmGuidance != null && !(bool)F_CmGuidance.GetValue(seeker)) return false;

                Unit tgt = F_SeekerTarget?.GetValue(seeker) as Unit;
                if (tgt != null && !tgt.disabled)
                    lastKnownPos = tgt.GlobalPosition();
                else if (F_CmKnownPos != null)
                {
                    var kp = (GlobalPosition)F_CmKnownPos.GetValue(seeker);
                    if (kp != default) lastKnownPos = kp;
                }

                GlobalPosition mPos = missile.GlobalPosition();
                Vector3 delta = lastKnownPos - mPos;
                float horizDist = new Vector2(delta.x, delta.z).magnitude;

                // Trigger bay doors & dispense at 680 m horizontal range while pitched up high (~390-410 m AGL)
                if (missile.IsServer && !dispensing && !dispensedAll && horizDist <= 680f && delta.magnitude <= 1250f && missile.timeSinceSpawn > 2.5f)
                {
                    dispensing = true;
                    Vector3 flat = horizDist > 10f
                        ? new Vector3(delta.x, 0f, delta.z) / horizDist
                        : new Vector3(missile.transform.forward.x, 0f, missile.transform.forward.z).normalized;
                    dispenseHeading = flat.sqrMagnitude > 0.01f ? flat : missile.transform.forward;
                    missile.Damage(dmgId, new DamageInfo(0f, 0f, 0f, 1f)); // sync bay doors open on all clients
                    StartCoroutine(DispenseRoutine());
                }

                // Crisp pop-up pitch-up starting at 1.85 km -> climb to ~410 m AGL so Darts drop into a steep top-attack geometry
                if (dispensing || dispensedAll || horizDist <= 1850f)
                {
                    Vector3 flatDir;
                    float pitchRad;
                    if (dispensing || dispensedAll)
                    {
                        flatDir = dispenseHeading.sqrMagnitude > 0.01f ? dispenseHeading : new Vector3(missile.transform.forward.x, 0f, missile.transform.forward.z).normalized;
                        pitchRad = Mathf.Deg2Rad * 14f; // hold gentle nose-up climb clear above dropping Darts
                    }
                    else
                    {
                        flatDir = horizDist > 15f
                            ? new Vector3(delta.x, 0f, delta.z) / horizDist
                            : new Vector3(missile.transform.forward.x, 0f, missile.transform.forward.z).normalized;
                        float groundY = Mathf.Max(lastKnownPos.y, mPos.y - missile.radarAlt);
                        float targetAlt = groundY + 410f;
                        float altErr = targetAlt - mPos.y;
                        pitchRad = Mathf.Clamp(Mathf.Deg2Rad * 16f + altErr / 1100f, Mathf.Deg2Rad * 6f, Mathf.Deg2Rad * 28f);
                    }
                    Vector3 aimDir = (flatDir * Mathf.Cos(pitchRad) + Vector3.up * Mathf.Sin(pitchRad)).normalized;
                    missile.SetAimpoint(mPos + aimDir * 3000f, Vector3.zero);
                    return true;
                }

                // Keep low 10 m AGL terrain-hugging cruise until 1.85 km pop-up
                if (F_CmAltTarget != null)
                    F_CmAltTarget.SetValue(seeker, 10f);
                return false;
            }

            IEnumerator DispenseRoutine()
            {
                yield return new WaitForSeconds(0.25f); // doors swing open (~50 m travel -> drops start around ~630 m)
                if (missile == null || missile.disabled) yield break;

                MissileDefinition dartDef = null;
                if (Encyclopedia.Lookup != null && Encyclopedia.Lookup.TryGetValue(KeyDart, out var ud))
                    dartDef = ud as MissileDefinition;
                if (dartDef == null)
                {
                    Plugin.Log.LogWarning("Hive: HW_dart MissileDefinition not found in Encyclopedia.Lookup");
                    dispensedAll = true;
                    yield break;
                }

                // Gather distinct unclaimed hostile surface targets within 1,400 m of target cluster center
                float now = Time.time;
                PruneClaims(now);
                var candidates = new List<Unit>();
                UnitBuf.Clear();
                BattlefieldGrid.GetUnitsInRangeNonAlloc(lastKnownPos, 1400f, UnitBuf);
                foreach (var u in UnitBuf)
                {
                    if (u == null || u.disabled || u is Missile || u is Scenery) continue;
                    if (missile.NetworkHQ != null && u.NetworkHQ == missile.NetworkHQ) continue;
                    if (u.speed > 60f) continue;
                    if (ClaimedTargets.TryGetValue(u.persistentID, out float exp) && exp > now) continue;
                    candidates.Add(u);
                }
                // Prioritize radar/SAM emitters first, then high-value vehicles/ships/buildings, then proximity
                candidates.Sort((a, b) =>
                {
                    float sa = (a.radar != null ? 100f : 0f) + (a.definition != null ? a.definition.value * 10f : 0f)
                             - Vector3.Distance(a.GlobalPosition() - lastKnownPos, Vector3.zero) * 0.01f;
                    float sb = (b.radar != null ? 100f : 0f) + (b.definition != null ? b.definition.value * 10f : 0f)
                             - Vector3.Distance(b.GlobalPosition() - lastKnownPos, Vector3.zero) * 0.01f;
                    return sb.CompareTo(sa);
                });

                // Claim up to 12 strictly unique targets (zero overlap across all 12 Darts and across salvos)
                var assigned = new Unit[12];
                int uniqueCount = Mathf.Min(12, candidates.Count);
                for (int i = 0; i < uniqueCount; i++)
                {
                    assigned[i] = candidates[i];
                    ClaimedTargets[candidates[i].persistentID] = now + 20f;
                }

                // Spawner.SpawnMissile requires a non-null owner (computes launchPosition - owner.transform.position)
                Unit ownerUnit = missile.owner != null ? missile.owner : (Unit)missile;
                int spawned = 0;
                for (int i = 0; i < 12; i++)
                {
                    if (missile == null || missile.disabled) yield break;
                    missile.Damage(dmgId, new DamageInfo(0f, 0f, 0f, 10f + i)); // hide slot on all clients

                    Vector3 spawnPos = dartSlots[i] != null ? dartSlots[i].position : missile.transform.position - missile.transform.up * 0.35f;
                    int col = i % 3;       // -1, 0, +1 lateral stagger
                    int row = i / 3;       // 0..3 longitudinal stagger
                    float lat = (col - 1) * 3.5f;
                    Vector3 baseVel = missile.rb != null ? missile.rb.velocity : missile.transform.forward * 200f;
                    Vector3 ejectVel = baseVel - missile.transform.up * 6.0f + missile.transform.right * lat;

                    Unit tgt = assigned[i];
                    GlobalPosition fallbackAim;
                    if (tgt != null && !tgt.disabled)
                    {
                        fallbackAim = tgt.GlobalPosition();
                    }
                    else
                    {
                        // Fan out excess Darts across the target zone (DartController also opportunistically acquires targets)
                        float spreadX = (col - 1) * 75f;
                        float spreadZ = (row - 1.5f) * 60f;
                        Vector3 fwdFlat = dispenseHeading.sqrMagnitude > 0.01f ? dispenseHeading : missile.transform.forward;
                        Vector3 rightFlat = Vector3.Cross(Vector3.up, fwdFlat).normalized;
                        fallbackAim = lastKnownPos + rightFlat * spreadX + fwdFlat * spreadZ;
                    }

                    // Spawn aligned with Hive's pitched-up body so Darts visibly drop, aerobrake, nose-over down, then boost!
                    Quaternion rot = missile.transform.rotation;
                    Missile dart = NetworkSceneSingleton<Spawner>.i.SpawnMissile(dartDef, spawnPos, rot, ejectVel, tgt, ownerUnit);
                    if (dart != null)
                    {
                        var dc = dart.GetComponent<DartController>() ?? dart.gameObject.AddComponent<DartController>();
                        dc.Assign(dart, tgt, fallbackAim);
                    }
                    spawned++;
                    yield return new WaitForSeconds(0.06f);
                }
                dispensedAll = true;
                Plugin.Log.LogInfo($"Hive dispensed {spawned}/12 top-attack Darts ({uniqueCount} unique non-overlapping targets locked, {spawned - uniqueCount} fanned area-search)");

                // Retire empty Hive carrier cleanly after fly-over (matches stock SubmunitionDispenser)
                yield return new WaitForSeconds(2.5f);
                if (missile != null && !missile.disabled && missile.IsServer)
                {
                    missile.Networkdisabled = true;
                    UnityEngine.Object.Destroy(missile.gameObject, 5f);
                }
            }

            // Unit.RpcDamage client/server sync receiver (impactDamage encodes event: 1=open doors, 10..21=hide dart slot)
            public void ApplyDamage(float pierceDamage, float blastDamage, float fireDamage, float impactDamage)
            {
                int code = Mathf.RoundToInt(impactDamage);
                if (code == 1) doorsOpened = true;
                else if (code >= 10 && code < 22)
                {
                    int idx = code - 10;
                    if (dartSlots[idx] != null) dartSlots[idx].gameObject.SetActive(false);
                }
            }
            public void TakeDamage(float p, float b, float a, float f, float i, PersistentID d) { }
            public void TakeShockwave(Vector3 o, float op, float bp) { }
            public void Detach(Vector3 v, Vector3 r) { }
            public ArmorProperties GetArmorProperties() => default;
            public Unit GetUnit() => missile;
            public float GetMass() => 0f;
            public Transform GetTransform() => transform;
        }

        // -------------------------------------------------------------------------
        // Shrike II 2-Stage SEAD Cruise Controller (15 km Separation + Mach 4 Sprint)
        // -------------------------------------------------------------------------
        sealed class ShrikeController : MonoBehaviour, IDamageable
        {
            Missile missile;
            OpticalSeekerCruiseMissile seeker;
            GlobalPosition lastKnownPos;
            Vector3 lastKnownVel;
            byte dmgId;
            bool registered;
            bool separated;
            Transform rearSection;

            public void Setup(Missile m, OpticalSeekerCruiseMissile s, Unit target, GlobalPosition aim)
            {
                missile = m;
                seeker = s;
                lastKnownPos = target != null ? target.GlobalPosition() : aim;
                lastKnownVel = target != null && target.rb != null ? target.rb.velocity : Vector3.zero;
                rearSection = FindChild(m.transform, "HW_shrike2_rear");
                if (!registered)
                {
                    dmgId = m.RegisterDamageable(this);
                    m.onRadarPing += OnPing;
                    registered = true;
                }
            }

            void OnDestroy()
            {
                if (missile != null && registered) missile.onRadarPing -= OnPing;
            }

            void OnPing(Aircraft.OnRadarWarning ping)
            {
                if (missile == null || ping.emitter == null || ping.emitter.disabled) return;
                if (missile.NetworkHQ != null && ping.emitter.NetworkHQ == missile.NetworkHQ) return;
                // Update inertial memory if emitter is within 45 deg forward cone
                Vector3 toEmit = ping.emitter.GlobalPosition() - missile.GlobalPosition();
                if (Vector3.Angle(missile.transform.forward, toEmit) <= 45f)
                {
                    lastKnownPos = ping.emitter.GlobalPosition();
                    lastKnownVel = ping.emitter.rb != null ? ping.emitter.rb.velocity : Vector3.zero;
                }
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
                }

                GlobalPosition mPos = missile.GlobalPosition();
                Vector3 delta = lastKnownPos - mPos;
                float dist = delta.magnitude;

                // Trigger 2-stage separation at 15 km slant range (after 4 s launch clearance)
                if (!separated && missile.IsServer && dist <= 15000f && missile.timeSinceSpawn > 4.0f)
                {
                    PerformSeparationServer(tgt);
                    missile.Damage(dmgId, new DamageInfo(0f, 0f, 0f, 50f)); // sync visual detach on all clients
                }

                if (separated)
                {
                    // Stage 2 Mach 4.17 sprint: direct lead with shallow +1 deg pop clearance above terrain until final 2 km
                    float spd = Mathf.Max(missile.speed, 300f);
                    float tGo = Mathf.Min(dist / spd, 12f);
                    GlobalPosition lead = lastKnownPos + lastKnownVel * tGo;
                    if (dist > 2000f)
                    {
                        float clearY = Mathf.Max(lead.y + 15f, mPos.y);
                        lead = new GlobalPosition(lead.x, Mathf.Lerp(lead.y, clearY, 0.35f), lead.z);
                    }
                    missile.SetAimpoint(lead, lastKnownVel);
                    return true;
                }
                return false; // Stage 1 uses native OpticalSeekerCruiseMissile 10 m AGL TerrainWaypoint cruise
            }

            void PerformSeparationServer(Unit tgt)
            {
                separated = true;
                if (missile.rb != null) missile.rb.mass = 160f;
                F_FinArea?.SetValue(missile, 0.22f);
                F_CurrentFinArea?.SetValue(missile, 0.22f);
                F_SupersonicDrag?.SetValue(missile, 0.25f);
                F_GLimit?.SetValue(missile, 22f);
                missile.SetTorque(4.0f, 90f);
                missile.ModifyRCS(-0.0008f); // 0.0020 -> 0.0012

                // Zero Stage-1 turbojet fuel so Missile.MotorThrust() advances immediately to motors[1] (28 kN x 5.5 s)
                if (F_Motors != null && F_MotorFuelMass != null)
                {
                    var arr = F_Motors.GetValue(missile) as Array;
                    if (arr != null && arr.Length > 1)
                    {
                        var stg1 = arr.GetValue(0);
                        if (stg1 != null) F_MotorFuelMass.SetValue(stg1, 0f);
                    }
                }
                missile.Arm();
                if (tgt != null && !tgt.disabled)
                    missile.SetProxyFuse(tgt.transform, tgt.rb);
            }

            void DetachRearVisual()
            {
                separated = true;
                if (rearSection == null) return;
                rearSection.SetParent(null, true);
                var drb = rearSection.gameObject.AddComponent<Rigidbody>();
                drb.mass = 55f;
                drb.useGravity = true;
                drb.drag = 0.25f;
                Vector3 vel = missile != null && missile.rb != null ? missile.rb.velocity : Vector3.zero;
                drb.velocity = vel - transform.forward * 12f - transform.up * 3f;
                drb.angularVelocity = new Vector3(1.5f, 0.8f, 2.2f);
                UnityEngine.Object.Destroy(rearSection.gameObject, 10f);
                rearSection = null;
            }

            public void ApplyDamage(float pierceDamage, float blastDamage, float fireDamage, float impactDamage)
            {
                if (Mathf.RoundToInt(impactDamage) == 50)
                    DetachRearVisual();
            }
            public void TakeDamage(float p, float b, float a, float f, float i, PersistentID d) { }
            public void TakeShockwave(Vector3 o, float op, float bp) { }
            public void Detach(Vector3 v, Vector3 r) { }
            public ArmorProperties GetArmorProperties() => default;
            public Unit GetUnit() => missile;
            public float GetMass() => 0f;
            public Transform GetTransform() => transform;
        }

        // =========================================================================
        // 4. STRATOS (HW_aerospace_craft) — Dual-Pulse Anti-Stealth / Anti-Missile Interceptor
        // =========================================================================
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
        // 5. STARHAMMER (HW_hypersonic_2stage) — Progressive 2-Stage Stratospheric Loft + Precision ~Mach 9.5 Dive
        // =========================================================================
        sealed class HypersonicController : MonoBehaviour, IDamageable
        {
            Missile missile;
            OpticalSeeker seeker;
            GlobalPosition lastKnownPos;
            Vector3 lastKnownVel;
            float targetRadius = 10f;
            byte dmgId;
            bool registered;
            bool separated;
            bool diving;
            float launchHorizDist;
            float targetApogee;
            float maxClimbRad;
            Transform rearBooster;

            public void Setup(Missile m, OpticalSeeker s, Unit target, GlobalPosition aim)
            {
                missile = m;
                seeker = s;
                lastKnownPos = target != null ? target.GlobalPosition() : aim;
                lastKnownVel = target != null && target.rb != null ? target.rb.velocity : Vector3.zero;
                targetRadius = target != null ? Mathf.Clamp(target.maxRadius, 6f, 45f) : 10f;
                rearBooster = FindChild(m.transform, "HW_hypersonic_2stage_rear");

                GlobalPosition mPos = m.GlobalPosition();
                Vector3 d0 = lastKnownPos - mPos;
                launchHorizDist = Mathf.Max(new Vector2(d0.x, d0.z).magnitude, 12000f);

                // Scale stratospheric apogee cleanly to range so short shots never overshoot and long shots arc high (6.5..38 km)
                targetApogee = Mathf.Clamp(launchHorizDist * 0.28f, 6500f, 38000f);
                float rangeFrac = Mathf.Clamp01((launchHorizDist - 15000f) / 110000f);
                maxClimbRad = Mathf.Deg2Rad * Mathf.Lerp(28f, 48f, rangeFrac);

                if (!registered)
                {
                    dmgId = m.RegisterDamageable(this);
                    registered = true;
                }
            }

            void RefreshTarget()
            {
                if (missile == null || seeker == null) return;
                Unit tgt = F_SeekerTarget?.GetValue(seeker) as Unit;
                if (tgt != null && !tgt.disabled)
                {
                    bool tracked = missile.NetworkHQ == null || missile.NetworkHQ.IsTargetBeingTracked(tgt);
                    if (tracked || Vector3.Distance(tgt.GlobalPosition() - missile.GlobalPosition(), Vector3.zero) < 25000f)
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

                // Trigger Stage-1 booster separation cleanly as Stage 1 burns out (0.4 s delay + 13.0 s burn)
                if (!separated && missile.IsServer && missile.timeSinceSpawn >= 13.45f)
                {
                    PerformStageSeparationServer();
                    missile.Damage(dmgId, new DamageInfo(0f, 0f, 0f, 60f)); // MP-sync rear booster detach
                }

                // Gentle Mach ~9.5 governor (3250 m/s) so speed ramps smoothly without physics overshoot
                float cap = 3250f;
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

                if (missile.timeSinceSpawn > 1.2f && vMag > 80f)
                {
                    Vector3 vDir = mVel / vMag;
                    Vector3 horiz = new Vector3(rel.x, 0f, rel.z);
                    float hDist = Mathf.Max(horiz.magnitude, 1f);
                    float remFrac = Mathf.Clamp01(hDist / launchHorizDist);

                    // During apogee pitch-over and terminal dive, apply clean DACS divert force perpendicular to velocity
                    // so thin stratospheric air (airDensity < 0.05) never prevents turning onto the target!
                    if (diving || remFrac <= 0.62f)
                    {
                        Vector3 relVel = lastKnownVel - mVel;
                        float vc = Mathf.Max(-Vector3.Dot(relVel, rel / Mathf.Max(dist, 1f)), vMag * 0.55f);
                        float tGo = Mathf.Clamp(dist / Mathf.Max(vc, 150f), 0.08f, 35f);

                        Vector3 aDivert;
                        if (diving)
                        {
                            // Exact 3D ZEM-APN with gravity compensation straight into target center
                            Vector3 zem = rel + relVel * tGo;
                            Vector3 zemPerp = zem - Vector3.Dot(zem, vDir) * vDir;
                            aDivert = (5.2f * zemPerp) / Mathf.Max(tGo * tGo, 0.10f) + Vector3.up * 9.81f;
                            aDivert -= Vector3.Dot(aDivert, vDir) * vDir;
                            float maxDivG = dist < 12000f ? 42f : 28f;
                            float maxA = maxDivG * 9.81f;
                            if (aDivert.magnitude > maxA) aDivert = aDivert.normalized * maxA;
                        }
                        else
                        {
                            // Smooth apogee pitch-over assist into dive corridor
                            Vector3 hDir = horiz / hDist;
                            float blend = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(0.62f, 0.36f, remFrac));
                            float losPitch = Mathf.Atan2(rel.y, hDist);
                            float desiredPitch = Mathf.Lerp(0.05f, losPitch, blend);
                            Vector3 wantDir = (hDir * Mathf.Cos(desiredPitch) + Vector3.up * Mathf.Sin(desiredPitch)).normalized;
                            Vector3 dirErr = wantDir - vDir;
                            dirErr -= Vector3.Dot(dirErr, vDir) * vDir;
                            aDivert = Vector3.ClampMagnitude(dirErr * (vMag * 0.65f), 20f * 9.81f);
                        }
                        missile.rb.AddForce(aDivert * missile.rb.mass, ForceMode.Force);
                    }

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
                missile.ModifyRCS(-0.004f);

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

                // First 0.7 s: clear aircraft belly cleanly before smooth gravity-turn climb
                if (missile.timeSinceSpawn < 0.7f)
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

                // Commit to terminal hypersonic dive early enough that high speed never overshoots!
                float diveTriggerHoriz = Mathf.Max(mPos.y * 2.0f, 15000f);
                if (!diving && (remFrac <= 0.40f || hDist <= diveTriggerHoriz))
                    diving = true;

                if (!diving)
                {
                    // Phase 1 (remFrac 1.0 -> 0.62): Smooth climb to range-matched stratospheric apogee
                    // Phase 2 (remFrac 0.62 -> 0.40): Smooth continuous pitch-over from apogee straight into dive LOS
                    float yPred = mPos.y + mVel.y * 3.5f;
                    float apexClimb = Mathf.Clamp(Mathf.Atan2(targetApogee - yPred, Mathf.Max(hDist * 0.40f, 4000f)), -0.05f, maxClimbRad);
                    float pitchOverBlend = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(0.62f, 0.40f, remFrac));
                    float pitchCmd = Mathf.Lerp(apexClimb, losPitch, pitchOverBlend);
                    Vector3 aimDir = (hDir * Mathf.Cos(pitchCmd) + Vector3.up * Mathf.Sin(pitchCmd)).normalized;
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

            public void ApplyDamage(float pierceDamage, float blastDamage, float fireDamage, float impactDamage)
            {
                if (Mathf.RoundToInt(impactDamage) == 60)
                    DetachBoosterVisual();
            }
            public void TakeDamage(float p, float b, float a, float f, float i, PersistentID d) { }
            public void TakeShockwave(Vector3 o, float op, float bp) { }
            public void Detach(Vector3 v, Vector3 r) { }
            public ArmorProperties GetArmorProperties() => default;
            public Unit GetUnit() => missile;
            public float GetMass() => 0f;
            public Transform GetTransform() => transform;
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
