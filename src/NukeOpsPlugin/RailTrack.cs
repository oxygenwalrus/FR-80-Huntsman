#if NXF_RAILGUN
using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Reflection;
using HarmonyLib;
using UnityEngine;
using UnityEngine.UI;

namespace NukeOps.NX
{
    // RAIL TRACK (brief R6, railgun stage 2; updated 2026-12-09 for physical artillery-style guided projectiles).
    // Built only with NXF_RAILGUN, attached by RailgunPod.AttachTracking to a railgun Gun whose round carries lock mode "track" (pod marker L1) AND RAILTRK_... child.
    //   solve   : the aircraft's selected target (WeaponManager target list, first entry = newest) inside the gate around the nose (or gimbal travel) for solveS -> TRK
    //   shot    :
    //     - Physical guided projectile rounds (KE Lance, AB Halo; Gun.guidedProjectile -> MissileDefinition cloned from Shell_155mm_guided):
    //       Gun.SpawnBullet spawns a real 3D Missile via Spawner.SpawnMissile. InertialSeekerShell.Initialize postfix attaches RailProjectileController (reading its RAILPRJ_ marker)
    //       and registers the Missile with the firing aircraft's RailTrackDriver. InertialSeekerShell.Seek prefix delegates guidance to RailProjectileController:
    //       HOLD feeds the gravity-compensated intercept point to Missile.SetAimpoint so the dart's aerodynamic fins physically steer up to gLimit (6 G Lance / 4 G Halo);
    //       COAST / FREE / LOST / unguided shots align the nose along velocity (zero AoA -> pure ballistic artillery trajectory).
    //       AB Halo (proxRadiusM > 0) also runs a swept-CPA proximity airburst fuse (and ground airburst at airburstHeightM) calling Missile.Detonate.
    //     - Legacy BulletSim fallback: rounds with lock "track" and no `projectile` block continue steering BulletSim.Bullet as before.
    //   HUD     : WeaponIndicator.weaponAmmo gets "SOLVE 40%" / "TRK" / "HOLD 3.2" / "COAST 3.2" / "FREE" / "LOST" appended; state changes write once to AircraftActionsReport.
    //   setting : Plugin.RailTrackOn (BepInEx, section "Huntsmen Railgun", key "RAIL TRACK", default on, read live). Off: no solve, no tracked shot, projectiles fly ballistically.
    static class RailTrack
    {
        internal const string Section = "Huntsmen Railgun", Key = "RAIL TRACK";
        internal const string Description = "The railgun pod's Lance and Halo guided projectiles track the selected target: keep the target inside the gate around the nose until TRK, fire, then keep it in the gate (HOLD) while the projectile's fins course-correct. Untick to fly every round ballistically without guidance; takes effect at once.";

        static FieldInfo bulletSimField, bulletsField, ammoTextField, indAircraftField, seekerMissileField;
        static bool ready, loggedApply;
        internal static readonly RailTrackFallback Fallback = new RailTrackFallback();
        static readonly Dictionary<Gun, RailTrackDriver> ByGun = new Dictionary<Gun, RailTrackDriver>();

        internal static bool On => Plugin.RailTrackOn == null || Plugin.RailTrackOn.Value;

        internal static void Apply(Harmony harmony)
        {
            var spawn = AccessTools.Method(typeof(Gun), "SpawnBullet", new[] { typeof(float) });
            var refresh = AccessTools.Method(typeof(WeaponIndicator), "Refresh");
            var seekerInit = AccessTools.Method(typeof(InertialSeekerShell), "Initialize", new[] { typeof(Unit), typeof(GlobalPosition) });
            var seekerSeek = AccessTools.Method(typeof(InertialSeekerShell), "Seek");
            bulletSimField = AccessTools.Field(typeof(Gun), "bulletSim");
            bulletsField = AccessTools.Field(typeof(BulletSim), "bullets");
            ammoTextField = AccessTools.Field(typeof(WeaponIndicator), "weaponAmmo");
            indAircraftField = AccessTools.Field(typeof(WeaponIndicator), "aircraft");
            seekerMissileField = AccessTools.Field(typeof(MissileSeeker), "missile");

            if (spawn != null && bulletSimField != null && bulletsField != null)
                harmony.Patch(spawn, prefix: new HarmonyMethod(typeof(RailTrack), nameof(BeforeSpawn)), postfix: new HarmonyMethod(typeof(RailTrack), nameof(AfterSpawn)));

            if (seekerInit != null && seekerSeek != null && seekerMissileField != null)
            {
                harmony.Patch(seekerInit, postfix: new HarmonyMethod(typeof(RailTrack), nameof(AfterShellInit)));
                harmony.Patch(seekerSeek, prefix: new HarmonyMethod(typeof(RailTrack), nameof(BeforeShellSeek)));
            }
            else
            {
                Plugin.Log.LogWarning("RAIL TRACK: InertialSeekerShell.Initialize / Seek not found; guided artillery projectiles will use stock seeker");
            }

            if (refresh != null && ammoTextField != null && indAircraftField != null)
                harmony.Patch(refresh, postfix: new HarmonyMethod(typeof(RailTrack), nameof(AfterIndicator)));
            else
                Plugin.Log.LogWarning("RAIL TRACK: WeaponIndicator.Refresh / weaponAmmo not found; no HUD line (tracking itself still works)");

            ready = true;
        }

        // RailgunPod.AttachTracking: the RAILTRK_ child of the Gun -> a driver; no child or a child not understood = no tracking
        internal static void Attach(RailgunPodDriver pod)
        {
            if (!ready) { if (!loggedApply) { loggedApply = true; Plugin.Log.LogInfo("RAIL TRACK: not active (patch step not made); the railgun flies unguided rounds"); } return; }
            Transform marker = null;
            foreach (Transform c in pod.gun.transform) if (c.name.StartsWith(RailTrackRules.Prefix, StringComparison.Ordinal)) { marker = c; break; }
            var cfg = marker != null ? RailTrackRules.Parse(marker.name) : null;
            if (cfg == null) { Plugin.Log.LogWarning($"RAIL TRACK on {pod.aircraft.name}: marker {(marker != null ? marker.name : "RAILTRK_ (missing)")} not understood; this round flies unguided"); return; }
            var d = pod.gun.GetComponent<RailTrackDriver>() ?? pod.gun.gameObject.AddComponent<RailTrackDriver>();
            d.Init(pod, cfg);
            ByGun[pod.gun] = d;
            Plugin.Log.LogInfo($"RAIL TRACK on {pod.aircraft.name}: gate {cfg.gateDeg} deg (last {cfg.finalS} s {cfg.gateFinalDeg} deg when held to arrival), solve {cfg.solveS} s, hold {cfg.holdShare:P0} of the flight, "
                               + $"steer {cfg.steerG} g, {cfg.roundsMax} tracked rounds at most, target lost after {cfg.lostAfterS} s; setting '{Key}' is {(On ? "on" : "off")}");
        }

        internal static void Forget(Gun g) { if (g != null) ByGun.Remove(g); }

        internal static void Fail(string where, Exception e, bool shouldLog)
        {
            if (shouldLog) Plugin.Log.LogError($"RAIL TRACK {where} failed; that shot flies unguided (logged once): {e}");
        }

        // Find the firing aircraft's active RailTrackDriver (selected railgun station first, else most recently fired railgun on that aircraft)
        static RailTrackDriver FindDriverFor(Unit owner)
        {
            if (owner == null || ByGun.Count == 0) return null;
            RailTrackDriver fallback = null;
            float bestShot = -1e9f;
            foreach (var kv in ByGun)
            {
                var d = kv.Value;
                if (d == null || d.Ac != owner) continue;
                if (d.IsSelected()) return d;
                if (d.LastShotTime > bestShot) { bestShot = d.LastShotTime; fallback = d; }
            }
            return fallback;
        }

        static bool TryParsePrjMarker(Transform root, out float proxM, out float lifeS, out float airburstM, out float minRangeM)
        {
            proxM = 0f; lifeS = 10f; airburstM = 0f; minRangeM = 400f;
            const string Prefix = "RAILPRJ_";
            if (root == null) return false;
            Transform marker = null;
            foreach (Transform c in root) if (c.name.StartsWith(Prefix, StringComparison.Ordinal)) { marker = c; break; }
            if (marker == null) return false;
            var seen = new Dictionary<char, float>();
            foreach (var part in marker.name.Substring(Prefix.Length).Split('_'))
                if (part.Length >= 2 && float.TryParse(part.Substring(1), NumberStyles.Float, CultureInfo.InvariantCulture, out var v))
                    seen[part[0]] = v;
            if (seen.TryGetValue('P', out var p)) proxM = Mathf.Max(0f, p);
            if (seen.TryGetValue('L', out var l) && l > 0.5f) lifeS = l;
            if (seen.TryGetValue('A', out var a)) airburstM = Mathf.Max(0f, a);
            if (seen.TryGetValue('M', out var m)) minRangeM = Mathf.Max(0f, m);
            return true;
        }

        static void AfterShellInit(InertialSeekerShell __instance, Unit target, GlobalPosition aimpoint)
        {
            try
            {
                var m = seekerMissileField?.GetValue(__instance) as Missile;
                if (m == null) return;
                if (!TryParsePrjMarker(m.transform, out var proxM, out var lifeS, out var airburstM, out var minRangeM)) return;

                var ctrl = m.GetComponent<RailProjectileController>() ?? m.gameObject.AddComponent<RailProjectileController>();
                var drv = FindDriverFor(m.owner);
                ctrl.Setup(m, drv, proxM, lifeS, airburstM, minRangeM);
                if (drv != null) drv.OnProjectileSpawned(m, ctrl);
            }
            catch (Exception e) { bool first = !Fallback.Logged; Fallback.failures++; Fail("projectile init", e, first); }
        }

        static bool BeforeShellSeek(InertialSeekerShell __instance)
        {
            try
            {
                var m = seekerMissileField?.GetValue(__instance) as Missile;
                if (m == null) return true;
                var ctrl = m.GetComponent<RailProjectileController>();
                if (ctrl == null) return true;
                ctrl.StepGuidance();
                return false;   // our RAIL TRACK / ballistic artillery controller owns this projectile's guidance
            }
            catch (Exception e)
            {
                bool first = !Fallback.Logged; Fallback.failures++; Fail("projectile seek", e, first);
                return false;
            }
        }

        // Legacy BulletSim fallback hooks (for any track round without a `projectile` block)
        static int Count(Gun g)
        {
            var sim = bulletSimField.GetValue(g) as BulletSim;
            if (sim == null) return 0;
            var list = bulletsField.GetValue(sim) as IList;
            return list != null ? list.Count : 0;
        }

        static void BeforeSpawn(Gun __instance, out int __state)
        {
            __state = -1;
            if (ByGun.Count == 0) return;
            int n = -1;
            var g = __instance;
            if (!ByGun.ContainsKey(g)) return;
            if (Fallback.Run(() => n = Count(g), out var e, out var log)) __state = n; else Fail("shot (before)", e, log);
        }

        static void AfterSpawn(Gun __instance, int __state)
        {
            if (__state < 0 || ByGun.Count == 0) return;
            if (!ByGun.TryGetValue(__instance, out var d) || d == null) return;
            var g = __instance;
            if (!Fallback.Run(() =>
            {
                var sim = bulletSimField.GetValue(g) as BulletSim;
                var list = sim != null ? bulletsField.GetValue(sim) as IList : null;
                if (list == null) return;
                for (int i = __state; i < list.Count; i++) if (list[i] is BulletSim.Bullet b) d.OnShot(b);
            }, out var e, out var log)) { d.DropPending(); Fail("shot", e, log); }
        }

        // the shooter's HUD: the stock Refresh has just written the ammo count; the RAIL TRACK word goes after it
        static void AfterIndicator(WeaponIndicator __instance)
        {
            if (ByGun.Count == 0 && !RailGimbal.Any) return;
            try
            {
                var ac = indAircraftField.GetValue(__instance) as Aircraft;
                var st = ac != null && ac.weaponManager != null ? ac.weaponManager.currentWeaponStation : null;
                if (st == null || st.Weapons == null) return;
                RailTrackDriver d = null;
                string gim = "";
                foreach (var w in st.Weapons)
                    if (w is Gun gg)
                    {
                        if (d == null && ByGun.TryGetValue(gg, out var found) && found != null) d = found;
                        if (gim.Length == 0) gim = RailGimbal.HudWord(gg);                  // brief R10: the gimbal's AIM / LIMIT on the same line (no new HUD route)
                    }
                var line = d != null ? d.HudLine() : "";
                if (gim.Length > 0) line = string.IsNullOrEmpty(line) ? gim : line + " " + gim;
                if (string.IsNullOrEmpty(line)) return;
                var t = ammoTextField.GetValue(__instance) as Text;
                if (t != null) t.text = t.text + "  " + line;
            }
            catch (Exception e) { bool first = !Fallback.Logged; Fallback.failures++; Fail("HUD line", e, first); }
        }
    }

    // Per-projectile runtime controller attached to each physical railgun Missile (HW_railgun_lance / HW_railgun_halo).
    // Drives aerodynamic fin steering via Missile.SetAimpoint during RAIL TRACK HOLD, ballistic weathervane coasting otherwise,
    // tangibility arming, max-lifetime self-destruct, and AB Halo's swept-CPA proximity airburst fuse.
    public sealed class RailProjectileController : MonoBehaviour
    {
        internal Missile missile;
        internal RailTrackDriver driver;
        internal RailTrackDriver.Round trackedRound;
        float proxRadiusM, maxLifetimeS, airburstHeightM, minRangeM;
        GlobalPosition spawnPos, prevPos;
        bool hasPrev, detonated;

        internal void Setup(Missile m, RailTrackDriver drv, float proxM, float lifeS, float airburstM, float minRange)
        {
            missile = m;
            driver = drv;
            proxRadiusM = proxM;
            maxLifetimeS = lifeS;
            airburstHeightM = airburstM;
            minRangeM = minRange;
            spawnPos = m.GlobalPosition();
            prevPos = spawnPos;
            hasPrev = true;
            detonated = false;

            // Align initial aimpoint along muzzle velocity so the dart never jerks on frame 0
            Vector3 v = m.rb != null && m.rb.velocity.sqrMagnitude > 1f ? m.rb.velocity.normalized : m.transform.forward;
            m.SetAimpoint(spawnPos + v * 5000f, Vector3.zero);
        }

        static float PointToSegmentDistSqr(Vector3 p, Vector3 a, Vector3 b, out float tOut)
        {
            Vector3 ab = b - a;
            float lenSq = ab.sqrMagnitude;
            if (lenSq < 1e-6f) { tOut = 0f; return (p - a).sqrMagnitude; }
            tOut = Mathf.Clamp01(Vector3.Dot(p - a, ab) / lenSq);
            Vector3 closest = a + ab * tOut;
            return (p - closest).sqrMagnitude;
        }

        internal void StepGuidance()
        {
            if (missile == null || missile.disabled || detonated || missile.rb == null) return;
            GlobalPosition curPos = missile.GlobalPosition();
            Vector3 vel = missile.rb.velocity;
            float speed = vel.magnitude;

            // 1. Arm tangibility once safely clear of the firing aircraft (20 m or 0.04 s)
            if (!missile.IsTangible() && (missile.timeSinceSpawn > 0.04f || (missile.owner != null && !FastMath.InRange(missile.owner.GlobalPosition(), curPos, 20f))))
                missile.SetTangible(true);

            // 2. Max lifetime self-destruct so missed hypervelocity shells don't fly forever
            if (missile.timeSinceSpawn >= maxLifetimeS || (speed < 30f && missile.timeSinceSpawn > 0.5f))
            {
                detonated = true;
                missile.Detonate(speed > 1f ? vel : missile.transform.forward, hitArmor: false, hitTerrain: false);
                return;
            }

            // 3. Guidance: RAIL TRACK HOLD steers via aerodynamic fins; COAST / FREE / LOST / unguided flies ballistically
            bool steered = false;
            if (driver != null && trackedRound != null)
            {
                steered = driver.StepProjectileRound(trackedRound, curPos, vel, Time.fixedDeltaTime, out GlobalPosition aimPos, out Vector3 targetVel);
                if (steered) missile.SetAimpoint(aimPos, targetVel);
            }
            if (!steered && speed > 1f)
            {
                // Weathervane along current velocity vector -> zero AoA, pure ballistic artillery trajectory under gravity & drag
                missile.SetAimpoint(curPos + vel.normalized * 5000f, Vector3.zero);
            }

            // 4. Swept-CPA proximity airburst fuse (AB Halo)
            if (proxRadiusM > 0f && hasPrev)
            {
                float distFromSpawn = (curPos - spawnPos).magnitude;
                if (distFromSpawn >= minRangeM || missile.timeSinceSpawn > 0.25f)
                {
                    Unit tgt = trackedRound != null ? trackedRound.target : null;
                    if (tgt != null && !tgt.disabled)
                    {
                        Vector3 segA = prevPos.AsVector3();
                        Vector3 segB = curPos.AsVector3();
                        Vector3 tPos = tgt.GlobalPosition().AsVector3();
                        float triggerR = proxRadiusM + Mathf.Min(tgt.maxRadius * 0.5f, 10f);
                        float dSq = PointToSegmentDistSqr(tPos, segA, segB, out float frac);
                        if (dSq <= triggerR * triggerR)
                        {
                            // Snap to CPA point and detonate the airburst warhead
                            Vector3 cpaLocal = Vector3.Lerp(prevPos.ToLocalPosition(), curPos.ToLocalPosition(), frac);
                            missile.transform.position = cpaLocal;
                            missile.rb.MovePosition(cpaLocal);
                            detonated = true;
                            missile.Detonate(vel, hitArmor: false, hitTerrain: false);
                            return;
                        }
                    }

                    // Ground airburst check (airburstHeightM above terrain when descending toward ground target)
                    if (airburstHeightM > 0f && vel.y < -5f)
                    {
                        missile.UpdateRadarAlt();
                        if (missile.radarAlt > 0.5f && missile.radarAlt <= airburstHeightM)
                        {
                            bool nearTarget = tgt == null || tgt.disabled || FastMath.InRange(curPos, tgt.GlobalPosition(), proxRadiusM * 2.5f);
                            if (nearTarget)
                            {
                                detonated = true;
                                missile.Detonate(vel, hitArmor: false, hitTerrain: false);
                                return;
                            }
                        }
                    }
                }
            }

            prevPos = curPos;
            hasPrev = true;
        }
    }

    public sealed class RailTrackDriver : MonoBehaviour
    {
        internal sealed class Round
        {
            public BulletSim.Bullet b;      // legacy BulletSim fallback
            public Missile m;               // physical artillery-style Missile projectile
            public Unit target;
            public float t0, flightEst, goneFor, ttg = float.PositiveInfinity;
            public RoundState state;
            public int reported = 1;        // bit per state already written (HOLD at the shot)

            public bool Alive => m != null ? !m.disabled : (b != null && b.active);
        }

        RailgunPodDriver pod;
        TrackCfg cfg;
        readonly List<Round> rounds = new List<Round>();
        Unit solveTarget;
        float solved, offNose = -1f;
        bool hasTarget, inGate;
        string lastReport = "";
        const string TrkText = "RAIL TRACK <b>TRK</b>";
        bool trkShown;

        internal void Init(RailgunPodDriver p, TrackCfg c) { pod = p; cfg = c; rounds.Clear(); solved = 0f; solveTarget = null; }

        internal Aircraft Ac => pod != null ? pod.aircraft : null;
        internal float LastShotTime => pod != null ? pod.lastShot : -100f;

        internal bool IsSelected()
        {
            var ac = Ac;
            var st = ac != null && ac.weaponManager != null ? ac.weaponManager.currentWeaponStation : null;
            return st != null && st.Weapons != null && st.Weapons.Contains(pod.gun);
        }

        internal static Unit FirstTarget(Aircraft ac)                                      // also GIMBAL AIM's target (RailGimbal.cs)
        {
            var list = ac.weaponManager != null ? ac.weaponManager.GetTargetList() : null;
            if (list == null || list.Count == 0) return null;
            var u = list[0];
            return u != null && !u.disabled ? u : null;
        }

        static Vector3 Vel(Unit u) => u != null && u.rb != null ? u.rb.velocity : Vector3.zero;

        // the solve, every frame on the shooter's machine (nothing on a remote copy)
        void Update()
        {
            if (pod == null || pod.gun == null || Ac == null) { if (pod != null) RailTrack.Forget(pod.gun); Destroy(this); return; }
            var ac = Ac;
            if (!ac.LocalSim || !RailTrack.On || !IsSelected()) { solved = 0f; hasTarget = false; inGate = false; solveTarget = null; trkShown = false; return; }
            if (!RailTrack.Fallback.Run(() =>
            {
                var tgt = FirstTarget(ac);
                hasTarget = tgt != null;
                offNose = hasTarget ? Vector3.Angle(ac.transform.forward, (tgt.GlobalPosition() - pod.gun.transform.position.ToGlobalPosition())) : -1f;
                inGate = hasTarget && (RailTrackRules.InGate(offNose, cfg.gateDeg) || RailGimbal.Covers(pod.gun, tgt));     // brief R10 link: or the gimbal aims at it (data switch)
                solved = RailTrackRules.Solve(solved, hasTarget, tgt == solveTarget, inGate, Time.deltaTime);
                solveTarget = tgt;
                bool trk = RailTrackRules.Ready(solved, cfg);
                if (trk && !trkShown) { lastReport = ""; Report(TrkText); }                // once each time the solve fills, not every frame or after every shot
                trkShown = trk;
            }, out var e, out var log)) { solved = 0f; hasTarget = false; inGate = false; solveTarget = null; RailTrack.Fail("solve", e, log); }
        }

        Round pending;
        internal void DropPending() { if (pending != null) rounds.Remove(pending); pending = null; }

        int LiveTrackedCount()
        {
            int live = 0;
            for (int i = rounds.Count - 1; i >= 0; i--)
            {
                if (!rounds[i].Alive) { rounds.RemoveAt(i); continue; }
                if (rounds[i].state != RoundState.Lost) live++;
            }
            return live;
        }

        // Physical artillery-style projectile just spawned via Gun.guidedProjectile -> Spawner.SpawnMissile
        internal void OnProjectileSpawned(Missile m, RailProjectileController ctrl)
        {
            var ac = Ac;
            if (m == null || ctrl == null || ac == null || !ac.LocalSim) return;
            int live = LiveTrackedCount();
            if (!RailTrackRules.ShotTracked(RailTrack.On, RailTrackRules.Ready(solved, cfg), solveTarget != null && inGate, live, cfg)) return;
            Vector3 rel = solveTarget.GlobalPosition() - m.GlobalPosition();
            Vector3 mVel = m.rb != null ? m.rb.velocity : m.transform.forward * 2000f;
            float closing = Vector3.Dot(mVel - Vel(solveTarget), rel.normalized);
            var r = new Round { m = m, target = solveTarget, t0 = Time.time, flightEst = RailTrackRules.FlightEstimate(rel.magnitude, closing), state = RoundState.Hold };
            rounds.Add(r);
            ctrl.trackedRound = r;
            Report($"RAIL TRACK <b>HOLD</b> {r.flightEst:0.0} s");
        }

        // Called each physics step by RailProjectileController.StepGuidance(); returns true if the projectile should steer toward aimPos
        internal bool StepProjectileRound(Round r, GlobalPosition projPos, Vector3 projVel, float dt, out GlobalPosition aimPos, out Vector3 targetVel)
        {
            aimPos = projPos;
            targetVel = Vector3.zero;
            var ac = Ac;
            if (r == null || ac == null) return false;

            bool present = r.target != null && !r.target.disabled;
            r.goneFor = present ? 0f : r.goneFor + dt;
            float off = -1f;
            Vector3 rel = Vector3.zero;
            if (present)
            {
                rel = r.target.GlobalPosition() - projPos;
                targetVel = Vel(r.target);
                float closing = Vector3.Dot(projVel - targetVel, rel.normalized);
                r.ttg = RailTrackRules.TimeToGo(rel.magnitude, closing);
                off = Vector3.Angle(ac.transform.forward, r.target.GlobalPosition() - pod.gun.transform.position.ToGlobalPosition());
            }
            bool gate = present && IsSelected() && FirstTarget(ac) == r.target && (RailTrackRules.InGate(off, RailTrackRules.GateFor(cfg, r.ttg)) || RailGimbal.Covers(pod.gun, r.target));
            var was = r.state;
            r.state = RailTrackRules.Step(was, Time.time - r.t0, r.flightEst, cfg.holdShare, present, r.goneFor, cfg.lostAfterS, gate);
            int bit = 1 << (int)r.state;
            if (r.state != was && (r.reported & bit) == 0)
            {
                r.reported |= bit;
                Report("RAIL TRACK <b>" + RailTrackRules.RoundLine(r.state, r.ttg).Split(' ')[0] + "</b>");
            }

            if (!RailTrackRules.Steers(r.state, RailTrack.On) || !present) return false;

            float t = float.IsInfinity(r.ttg) || float.IsNaN(r.ttg) ? 0f : Mathf.Min(r.ttg, r.flightEst);
            // Gravity-compensated ballistic intercept point for aerodynamic fin steering
            Vector3 gravLead = Vector3.up * (0.5f * RailTrackRules.G * t * t);
            aimPos = r.target.GlobalPosition() + targetVel * t + gravLead;
            return true;
        }

        // Legacy BulletSim shot (only used if a track round has no `projectile` block)
        internal void OnShot(BulletSim.Bullet b)
        {
            pending = null;
            var ac = Ac;
            if (b == null || ac == null || !ac.LocalSim) return;
            int live = LiveTrackedCount();
            if (!RailTrackRules.ShotTracked(RailTrack.On, RailTrackRules.Ready(solved, cfg), solveTarget != null && inGate, live, cfg)) return;
            Vector3 rel = solveTarget.GlobalPosition() - b.position;
            float closing = Vector3.Dot(b.velocity - Vel(solveTarget), rel.normalized);
            pending = new Round { b = b, target = solveTarget, t0 = Time.time, flightEst = RailTrackRules.FlightEstimate(rel.magnitude, closing), state = RoundState.Hold };
            rounds.Add(pending);
            Report($"RAIL TRACK <b>HOLD</b> {pending.flightEst:0.0} s");
        }

        // Cleanup dead rounds and step any legacy BulletSim rounds
        void FixedUpdate()
        {
            if (rounds.Count == 0 || Ac == null) return;
            var ac = Ac;
            float dt = Time.fixedDeltaTime;
            for (int i = rounds.Count - 1; i >= 0; i--)
            {
                var r = rounds[i];
                if (!r.Alive) { rounds.RemoveAt(i); continue; }
                if (r.m != null) continue;   // physical Missile rounds are stepped by RailProjectileController.StepGuidance()
                if (!RailTrack.Fallback.Run(() => StepBulletRound(r, ac, dt), out var e, out var log)) { rounds.RemoveAt(i); RailTrack.Fail("steering", e, log); }
            }
        }

        void StepBulletRound(Round r, Aircraft ac, float dt)
        {
            bool present = r.target != null && !r.target.disabled;
            r.goneFor = present ? 0f : r.goneFor + dt;
            float off = -1f;
            Vector3 rel = Vector3.zero;
            if (present)
            {
                rel = r.target.GlobalPosition() - r.b.position;
                float closing = Vector3.Dot(r.b.velocity - Vel(r.target), rel.normalized);
                r.ttg = RailTrackRules.TimeToGo(rel.magnitude, closing);
                off = Vector3.Angle(ac.transform.forward, r.target.GlobalPosition() - pod.gun.transform.position.ToGlobalPosition());
            }
            bool gate = present && IsSelected() && FirstTarget(ac) == r.target && (RailTrackRules.InGate(off, RailTrackRules.GateFor(cfg, r.ttg)) || RailGimbal.Covers(pod.gun, r.target));
            var was = r.state;
            r.state = RailTrackRules.Step(was, Time.time - r.t0, r.flightEst, cfg.holdShare, present, r.goneFor, cfg.lostAfterS, gate);
            int bit = 1 << (int)r.state;
            if (r.state != was && (r.reported & bit) == 0) { r.reported |= bit; Report("RAIL TRACK <b>" + RailTrackRules.RoundLine(r.state, r.ttg).Split(' ')[0] + "</b>"); }
            if (!RailTrackRules.Steers(r.state, RailTrack.On) || !present) return;
            float t = float.IsInfinity(r.ttg) || float.IsNaN(r.ttg) ? 0f : Mathf.Min(r.ttg, r.flightEst);
            Vector3 aim = rel + Vel(r.target) * t;
            Vector3 v = r.b.velocity;
            float speed = v.magnitude;
            if (speed < 1f || aim.sqrMagnitude < 1f) return;
            float maxTurn = RailTrackRules.MaxTurn(cfg.steerG, speed, dt);
            r.b.velocity = Vector3.RotateTowards(v, aim.normalized * speed, maxTurn, 0f);
        }

        // the shooter's HUD word: a round in the air first (the newest), else the solve
        internal string HudLine()
        {
            if (!RailTrack.On || Ac == null || !Ac.LocalSim) return "";
            for (int i = rounds.Count - 1; i >= 0; i--) if (rounds[i].Alive) return RailTrackRules.RoundLine(rounds[i].state, rounds[i].ttg);
            return RailTrackRules.SolveLine(hasTarget, inGate, solved, cfg);
        }

        void Report(string text)
        {
            if (text == lastReport) return;                                                 // the same word twice in a row is written once (the solve clears it when it starts again)
            lastReport = text;
            var hud = SceneSingleton<CombatHUD>.i;
            if (hud == null || hud.aircraft != Ac) return;                                  // only the player who fires sees it
            var rep = SceneSingleton<AircraftActionsReport>.i;
            if (rep != null) rep.ReportText(text, cfg.reportS);
        }

        void OnDestroy() { if (pod != null) RailTrack.Forget(pod.gun); }
    }
}
#endif
