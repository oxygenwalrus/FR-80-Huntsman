#if NXF_RAILGUN
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Reflection;
using HarmonyLib;
using UnityEngine;

namespace NukeOps.NX
{
    // Huntsmen Keel Railgun (brief R5, stage 1). Built only into a DLL compiled with NXF_RAILGUN (tools/nxs/aircraft.py plugin_features: Data/nx_railgun_<airframe>.json exists).
    // The railgun is a Huntsman-only clone of the stock 57 mm gun pod (Editor/NukeOpsRailgun.cs): the game's own Gun fires it, BulletSim flies the round, the game's hit code
    // applies the damage. This file adds only what the stock gun pod does not have, and only to a Gun whose GameObject carries the builder's marker:
    //   RAILPOD_D<deploy s>_S<stow s>_G<gear up 0|1>_F<fire only deployed 0|1>_A<hold s>_K<shot energy kJ>_X<extra drag out>_Y<extra RCS out>_L<RAIL TRACK round 0|1>
    // with one child per motion:
    //   RAILMOV|<part>|<phase start>|<phase end>|<dx>|<dy>|<dz>|<rx deg>|<scale y from>|<scale y to>      (Unity frame of the mount: x right, y up, z forward)
    // Every number is the data file's (Data/nx_railgun_<airframe>.json motion / deploy / rounds[].energyKj), written by the builder, rebuilt by tools/nxs/railgun_gate.py.
    //   driver  : the mount rests STOWED (the bundle pose). p (0 stowed .. 1 out) runs to 1 in D s while the pod is wanted, back to 0 in S s; each part's motion runs in its
    //             phase [a, b] of p (smoothstep): position = rest + delta f, rotation = rest * Euler(rx f, 0, 0), scale y = rest.y * lerp(from, to, f) / from (a link squashed at rest).
    //   wanted  : the selected weapon station holds this Gun (WeaponManager.currentWeaponStation, the laser pod's rule) AND, with G1, the gear is locked up
    //             (Aircraft.gearState == LockedRetracted); on a machine that does not simulate the aircraft also "this gun fired in the last A s" (an AI's selection is not sent).
    //   fire    : on the machine that simulates the aircraft (Unit.LocalSim), Gun.FixedUpdate is told the trigger is not held (ticksSinceTriggerPull) while the pod is not
    //             fully out (F1) or the aircraft's PowerSupply holds less than K kJ: no round leaves, no ammunition is counted. Each round that does leave draws K kJ at once from
    //             PowerSupply.charge (owner only; a remote copy's capacitor is not the owner's and is not touched).
    //   HUD     : the weapon name is WeaponInfo.shortName / weaponName, set by the builder from the round (nothing here).
    //   gimbal  : (brief R10, art v8) RailGimbal.cs turns the rails on their gimbal while the pod is out; this driver gives it the rails' base pose and, before stowing, waits for
    //             the rails to be back at centre (RailGimbalDriver.HoldsStow, bounded by the data's stowWaitMaxS; never while deploying, never on a broken gimbal).
    // Hits in multiplayer: the game's, unchanged. BulletSim traces the round on the machine that simulates the shooter (visualOnly = owner.remoteSim, the template's
    // ForceServerAuthority is off), that machine calls Unit.RegisterHit, and the server checks it (HitValidator.LogFiring on the server); other machines draw the tracer only.
    // Fail open: a marker this code does not fully understand moves nothing and holds nothing; an exception in a patch is logged once and the gun behaves as the stock gun.
    static class RailgunPod
    {
        const string PodPrefix = "RAILPOD_", MovePrefix = "RAILMOV|";

        internal sealed class Cfg { public float deploy, stow, hold, energyKj, dragOut, rcsOut; public bool gearUp, fireOnlyOut, track; }
        internal sealed class Move { public string part; public float a, b, rx, s0, s1; public Vector3 d; }

        static readonly Dictionary<Gun, RailgunPodDriver> Drivers = new Dictionary<Gun, RailgunPodDriver>();
        static FieldInfo ticksField, chargeField;
        static bool broken, loggedError;

        internal static void Apply(Harmony harmony)
        {
            var attach = AccessTools.Method(typeof(Gun), "AttachToHardpoint", new[] { typeof(Aircraft), typeof(Hardpoint), typeof(WeaponMount) });
            var fixedUpdate = AccessTools.Method(typeof(Gun), "FixedUpdate");
            var spawn = AccessTools.Method(typeof(Gun), "SpawnBullet", new[] { typeof(float) });
            ticksField = AccessTools.Field(typeof(Gun), "ticksSinceTriggerPull");
            chargeField = AccessTools.Field(typeof(PowerSupply), "charge");
            if (attach == null || fixedUpdate == null || spawn == null || ticksField == null || chargeField == null)
            { Plugin.Log.LogWarning("Railgun pod: Gun.AttachToHardpoint / FixedUpdate / SpawnBullet / ticksSinceTriggerPull or PowerSupply.charge not found in this game version; the railgun fires as the stock gun, the pod does not move"); broken = true; return; }
            harmony.Patch(attach, postfix: new HarmonyMethod(typeof(RailgunPod), nameof(AfterAttach)));
            harmony.Patch(fixedUpdate, prefix: new HarmonyMethod(typeof(RailgunPod), nameof(BeforeFixedUpdate)));
            harmony.Patch(spawn, postfix: new HarmonyMethod(typeof(RailgunPod), nameof(AfterSpawn)));
        }

        static bool F(string s, out float v) => float.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out v);

        // RAILPOD_D1.45_S1.3_G1_F1_A1_K100 -> Cfg; null unless every letter is there and the times are positive
        internal static Cfg ParsePod(string name)
        {
            if (name == null || !name.StartsWith(PodPrefix, StringComparison.Ordinal)) return null;
            var seen = new Dictionary<char, float>();
            foreach (var part in name.Substring(PodPrefix.Length).Split('_'))
                if (part.Length >= 2 && F(part.Substring(1), out var v)) seen[part[0]] = v;
            foreach (var c in "DSGFAKXYL") if (!seen.ContainsKey(c)) return null;
            if (seen['D'] <= 0f || seen['S'] <= 0f || seen['K'] < 0f || seen['X'] < 0f || seen['Y'] < 0f) return null;
            return new Cfg { deploy = seen['D'], stow = seen['S'], gearUp = seen['G'] > 0.5f, fireOnlyOut = seen['F'] > 0.5f, hold = seen['A'], energyKj = seen['K'],
                             dragOut = seen['X'], rcsOut = seen['Y'], track = seen['L'] > 0.5f };
        }

        // RAILMOV|HW_railgun_pod_rails|0.4|1|0|0|1.92|0|1|1 -> Move; null if not ten fields or the phase is empty
        internal static Move ParseMove(string name)
        {
            if (name == null || !name.StartsWith(MovePrefix, StringComparison.Ordinal)) return null;
            var p = name.Split('|');
            if (p.Length != 10 || string.IsNullOrEmpty(p[1])) return null;
            var v = new float[8];
            for (int i = 0; i < 8; i++) if (!F(p[i + 2], out v[i])) return null;
            if (v[1] <= v[0] || Mathf.Abs(v[6]) < 1e-4f) return null;
            return new Move { part = p[1], a = v[0], b = v[1], d = new Vector3(v[2], v[3], v[4]), rx = v[5], s0 = v[6], s1 = v[7] };
        }

        internal static float Phase(float p, float a, float b) { float f = Mathf.Clamp01((p - a) / (b - a)); return f * f * (3f - 2f * f); }

        // THE seam for RAIL TRACK (stage 2, RailTrack.cs: hold the gate and steering; rounds with lock mode "track", marker L1, plus the builder's RAILTRK_ child). A round without it,
        // or any failure here, attaches nothing: the round flies as the stage 1 gun round on the game's gun pipper.
        internal static void AttachTracking(RailgunPodDriver drv)
        {
            if (drv == null || !drv.cfg.track) return;
            try { RailTrack.Attach(drv); }
            catch (Exception e) { Plugin.Log.LogError($"RAIL TRACK attach failed on {drv.aircraft.name}; the round flies as a plain gun round: {e.Message}"); }
        }

        // GIMBAL AIM (brief R10, art v8; RailGimbal.cs): the builder's RAILGIM_ / RAILPIV| children of the Gun. None, or any failure here: the rails stay straight ahead.
        internal static void AttachGimbal(RailgunPodDriver drv)
        {
            if (drv == null) return;
            try { RailGimbal.Attach(drv); }
            catch (Exception e) { Plugin.Log.LogError($"GIMBAL AIM attach failed on {drv.aircraft.name}; the rails stay straight ahead: {e.Message}"); }
        }

        static void AfterAttach(Gun __instance, Aircraft aircraft, Hardpoint hardpoint)
        {
            try
            {
                if (broken || __instance == null || aircraft == null) return;
                Transform marker = null;
                foreach (Transform c in __instance.transform) if (c.name.StartsWith(PodPrefix, StringComparison.Ordinal)) { marker = c; break; }
                if (marker == null) return;                                                 // every other gun in the game: nothing
                var cfg = ParsePod(marker.name);
                if (cfg == null) { Plugin.Log.LogWarning($"Railgun pod: marker {marker.name} not understood; the pod stays stowed and the gun fires as the stock gun"); return; }
                var moves = new List<Move>();
                foreach (Transform c in marker) { var m = ParseMove(c.name); if (m != null) moves.Add(m); else Plugin.Log.LogWarning($"Railgun pod: motion {c.name} not understood; skipped"); }
                var drv = __instance.GetComponent<RailgunPodDriver>() ?? __instance.gameObject.AddComponent<RailgunPodDriver>();
                drv.Init(__instance, aircraft, hardpoint, cfg, moves);
                Drivers[__instance] = drv;
                AttachTracking(drv);
                AttachGimbal(drv);
                // RAILGUN-PRESENT-HOOKS
                RailAudio.Attach(drv);                                                       // POD SOUNDS (RailAudio.cs): catches its own errors, none = silent pod
                Plugin.Log.LogInfo($"Railgun pod on {aircraft.name}: rests stowed; out in {cfg.deploy} s while it is the selected weapon" + (cfg.gearUp ? " and the gear is locked up" : "")
                                   + $", stows in {cfg.stow} s; {moves.Count} motions; {cfg.energyKj} kJ per shot; out adds drag {cfg.dragOut}, RCS {cfg.rcsOut}" + (cfg.fireOnlyOut ? "; fires only when fully out" : ""));
            }
            catch (Exception e) { LogOnce("attach", e); }
        }

        internal static void Forget(Gun g) { if (g != null) Drivers.Remove(g); }

        internal static PowerSupply Supply(Aircraft ac) { try { return ac != null ? ac.GetPowerSupply() : null; } catch (Exception) { return null; } }

        // true = this gun may fire now (the pod is out, the capacitor holds the shot); everything without a driver: true
        internal static bool MayFire(RailgunPodDriver d)
        {
            if (d.cfg.fireOnlyOut && !d.Out) return false;
            if (d.cfg.energyKj <= 0f) return true;
            var ps = Supply(d.aircraft);
            return ps == null || ps.GetChargeKJ() >= d.cfg.energyKj;               // no capacitor found: fail open (logged by the driver once)
        }

        static void BeforeFixedUpdate(Gun __instance)
        {
            if (Drivers.Count == 0) return;
            try
            {
                if (!Drivers.TryGetValue(__instance, out var d) || d == null) return;
                if (d.aircraft == null || !d.aircraft.LocalSim) return;                      // only where the shooter is simulated: elsewhere the owner's shots arrive as RemoteSingleFire
                if (!MayFire(d)) { ticksField.SetValue(__instance, 100); d.NoteRefused(); }  // the trigger counts as released this step: queuedBullets falls to 0, nothing fires
            }
            catch (Exception e) { LogOnce("fire hold", e); }
        }

        static void AfterSpawn(Gun __instance)
        {
            if (Drivers.Count == 0) return;
            try
            {
                if (!Drivers.TryGetValue(__instance, out var d) || d == null) return;
                d.lastShot = Time.time;
                if (d.aircraft == null || !d.aircraft.LocalSim || d.cfg.energyKj <= 0f) return;
                var ps = Supply(d.aircraft);
                if (ps == null) return;
                float c = (float)chargeField.GetValue(ps);
                chargeField.SetValue(ps, Mathf.Max(0f, c - d.cfg.energyKj));
            }
            catch (Exception e) { LogOnce("energy draw", e); }
        }

        static void LogOnce(string where, Exception e)
        {
            if (loggedError) return;
            loggedError = true;
            Plugin.Log.LogError($"Railgun pod {where} failed (the gun falls back to the stock behaviour): {e}");
        }
    }

    public sealed class RailgunPodDriver : MonoBehaviour
    {
        internal Gun gun;
        internal Aircraft aircraft;
        internal RailgunPod.Cfg cfg;
        internal float p, lastShot = -100f;
        float lastRefusedLog = -100f;
        bool wasWanted, supplyWarned;
        sealed class PartRig { public Transform t; public Vector3 pos, scale; public Quaternion rot; public List<RailgunPod.Move> moves = new List<RailgunPod.Move>(); }
        readonly List<PartRig> rigs = new List<PartRig>();

        public bool Out => p >= 0.999f;
        internal bool Wanting => wasWanted;                 // GIMBAL AIM: the pod is wanted out this frame
        internal RailGimbalDriver gimbal;                   // set by RailGimbal.Attach; null = rails fixed straight ahead
        Transform[] mountParts = new Transform[0];

        internal Hardpoint hardpoint;
        float appliedDrag, appliedRcs;      // what this driver has added to the hardpoint so far (drag on the part, RCS on the unit): taken back on stow and on destroy

        internal void Init(Gun g, Aircraft ac, Hardpoint hp, RailgunPod.Cfg c, List<RailgunPod.Move> moves)
        {
            Unapply();
            gun = g; aircraft = ac; hardpoint = hp; cfg = c; p = 0f; rigs.Clear();
            // the whole spawned mount, not only the Gun's object (hotfix spawnfix: in 0.4.65 the Gun sat on a child and the pod beside it, so no part was found); the mount root is
            // the hardpoint's child that holds the Gun
            Transform mountRoot = g.transform;
            var hpT = hp != null ? hp.transform : null;
            while (mountRoot.parent != null && mountRoot.parent != hpT) mountRoot = mountRoot.parent;
            if (hpT == null) mountRoot = g.transform;
            var all = mountRoot.GetComponentsInChildren<Transform>(true);
            mountParts = all;
            foreach (var m in moves)
            {
                Transform t = null;
                foreach (var x in all) if (x.name == m.part) { t = x; break; }
                if (t == null) { Plugin.Log.LogWarning($"Railgun pod on {ac.name}: part {m.part} not in the mount; its motion is skipped"); continue; }
                var r = rigs.Find(q => q.t == t);
                if (r == null) { r = new PartRig { t = t, pos = t.localPosition, rot = t.localRotation, scale = t.localScale }; rigs.Add(r); }
                r.moves.Add(m);
            }
            Pose();
        }

        internal void NoteRefused()
        {
            if (Time.time - lastRefusedLog < 5f) return;
            lastRefusedLog = Time.time;
            var ps = RailgunPod.Supply(aircraft);
            if (ps == null && !supplyWarned) { supplyWarned = true; Plugin.Log.LogWarning($"Railgun pod on {aircraft.name}: no PowerSupply found; the shot energy is not drawn"); }
            Plugin.Log.LogInfo($"Railgun on {aircraft.name}: shot refused (" + (!Out ? $"pod {p * 100f:0}% out" : $"capacitor {(ps != null ? ps.GetChargeKJ() : 0f):0} kJ < {cfg.energyKj} kJ") + ")");
        }

        bool Wanted()
        {
            if (cfg.gearUp && aircraft.gearState != LandingGear.GearState.LockedRetracted) return false;
            var st = aircraft.weaponManager != null ? aircraft.weaponManager.currentWeaponStation : null;
            if (st != null && st.Weapons != null && st.Weapons.Contains(gun)) return true;
            return aircraft.remoteSim && Time.time - lastShot < cfg.hold;
        }

        void Update()
        {
            try
            {
                if (gun == null || aircraft == null) { RailgunPod.Forget(gun); Destroy(this); return; }
                bool want = Wanted();
                if (want != wasWanted) { wasWanted = want; Plugin.Log.LogInfo($"Railgun pod on {aircraft.name}: {(want ? "deploy" : "stow")} (gear {aircraft.gearState})"); }
                float target = want ? 1f : 0f;
                if (Mathf.Approximately(p, target)) return;
                if (!want && gimbal != null && gimbal.HoldsStow(want)) return;            // GIMBAL AIM: the rails come back to centre before the pod stows (bounded; never on deploy)
                float rate = Time.deltaTime / (want ? cfg.deploy : cfg.stow);
                p = Mathf.MoveTowards(p, target, rate);
                Pose();
            }
            catch (Exception e) { Plugin.Log.LogError("Railgun pod driver failed, pod held where it is: " + e); enabled = false; }
        }

        void Pose()
        {
            foreach (var r in rigs)
            {
                if (r.t == null) continue;
                RigPose(r, out var pos, out var rot, out var sc);
                r.t.localPosition = pos; r.t.localRotation = rot; r.t.localScale = sc;
            }
            Signature(p);
        }

        void RigPose(PartRig r, out Vector3 pos, out Quaternion rot, out Vector3 sc)
        {
            pos = r.pos; rot = r.rot; sc = r.scale;
            foreach (var m in r.moves)
            {
                float f = RailgunPod.Phase(p, m.a, m.b);
                pos += m.d * f;
                if (m.rx != 0f) rot = rot * Quaternion.Euler(m.rx * f, 0f, 0f);
                if (!Mathf.Approximately(m.s0, m.s1)) sc.y = r.scale.y * Mathf.Lerp(m.s0, m.s1, f) / m.s0;
            }
        }

        // GIMBAL AIM (RailGimbal.cs): the pose this driver gives a part now (the gimbal turns the rails on top of it), its parts by name, whether a part has a motion
        internal void BasePose(Transform t, out Vector3 pos, out Quaternion rot)
        {
            var r = rigs.Find(q => q.t == t);
            if (r == null) { pos = t.localPosition; rot = t.localRotation; return; }
            RigPose(r, out pos, out rot, out _);
        }

        internal bool HasRig(Transform t) => rigs.Exists(q => q.t == t);

        internal Transform FindPart(string name)
        {
            foreach (var x in mountParts) if (x != null && x.name == name) return x;
            return null;
        }

        // open pod: drag and radar size grow with how far it is out (rounds design: stowed 0.03 / 0.001, out 0.06 / 0.011; the marker carries the differences X / Y)
        void Signature(float k)
        {
            if (hardpoint == null) return;
            float d = cfg.dragOut * k - appliedDrag, r = cfg.rcsOut * k - appliedRcs;
            if (Mathf.Abs(d) > 1e-6f) { hardpoint.ModifyDrag(d); appliedDrag += d; }
            if (Mathf.Abs(r) > 1e-7f) { hardpoint.ModifyRCS(r); appliedRcs += r; }
        }

        void Unapply()
        {
            try { if (hardpoint != null && hardpoint.part != null) Signature(0f); } catch (Exception) { }
            appliedDrag = 0f; appliedRcs = 0f;
        }

        void OnDestroy() { Unapply(); RailgunPod.Forget(gun); }
    }
}
#endif
