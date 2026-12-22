using System;
using System.Collections.Generic;
using System.Globalization;
using HarmonyLib;
using UnityEngine;

namespace NukeOps.NX
{
    // Huntsmen belly laser turret (r12 F10, DEC-0256 "yes it follows with the laser"): the vanilla Medusa laser (`Laser`, mount HP_Laser) steers an invisible aim point
    // (`directionTransform`) toward its target every FixedUpdate, at most `maxAngle` off the mount's forward, and moves nothing visible. The aircraft's turret head
    // (the part `laser_turret`, tools/parts/library/laser_turret.py) hangs on two pivots the builder leaves in the hierarchy:
    //   LASER_TurretYaw    about the aircraft's vertical (the yaw bearing, inside the belly)
    //   LASER_TurretPitch  child of the yaw pivot, about the trunnion axis (carries the head)
    // This copies the aim point's direction to those two pivots, every FixedUpdate of that aircraft's Laser (Harmony postfix on Laser.FixedUpdate), rate limited so the head
    // swings instead of snapping. It only turns the two pivots: no key (no pivots under the aircraft) = no motion, and nothing else is touched, so nx and every aircraft
    // without the part are unchanged. Per-client and visual only (every client runs the same Laser, whose aim point already follows the network target).
    //   yaw      = atan2(d.x, d.z) in the aircraft's frame (x right, y up, z forward), positive to the right      (limit +-30 deg: the Laser's own maxAngle)
    //   pitch    = rotation about the aircraft's right axis, positive = nose down = -elevation of the aim        (limit 30 down, 5 up: the belly blocks the beam above that)
    // The rest pose is whatever the pivots had when the aircraft spawned; every turn is applied on top of it in the aircraft's frame.
    //
    // Rotary pod (r12a, DEC-0284 a, the director: "I agree with the rotary pod design ... It will need to deploy when it is selected only"; only with the builder's marker
    // LASERPOD_... under the aircraft root AND the pivot LASER_TurretRoll, which the part makes with its overlay key `pod`): head and housing stand on a panel that turns about a
    // cross-ship axis. The bundle RESTS STOWED (panel flush, turret inside the belly, the head at its stow pitch); a driver on the aircraft turns the pod out while the laser is wanted:
    //   wanted   = the selected weapon station holds the Laser (WeaponManager.currentWeaponStation.Weapons: the game sends the selection to every client,
    //              Aircraft.SetActiveStation -> RpcSetActiveStation -> WeaponManager.SetActiveStation; an AI pilot sets currentWeaponStation where it is simulated)
    //              OR another component holds a request (LaserTurretDriver.SetDeployRequest; nothing in this plugin does)
    //              OR, only on a machine that does not simulate the aircraft (Unit.remoteSim), the Laser itself worked in the last `A` seconds (it only works for the
    //              selected station: covers a client that sees another machine's AI aircraft fire, whose selection is not sent)
    //              AND, with G1, the gear is locked up (Aircraft.gearState == LockedRetracted, the test the game's own laser safety and the bay interlock use)
    //   deploy   = the pod turns by R degrees about the aircraft's right axis at S deg/s, the head held at its stow pitch P; then the head is free to follow the aim at H deg/s
    //   stow     = the head returns to centre and its stow pitch, then the pod turns back; a change of mind half-way reverses from wherever the pod is
    //   safety   = with F1, the laser station's trigger is refused until the pod is fully out (prefix on WeaponStation.Fire(Unit, Unit): the trigger's and Hades' own call). Hotfix
    //              pod_lockout (the director, flight 0.4.43: "when I select it even with the gear up it is doing the weapon lock out as though it is down"): the first version answered
    //              WeaponStation.SafetyIsOn true while the pod turned, so the game showed its "Weapon safety lock Enabled" message and grey weapon, word for word the gear lock-out, every
    //              time the laser was selected. SafetyIsOn is no longer touched: the game's lock-out now means the gear or the ground, and nothing else.
    //              Fail open (PodRules.HoldFire): the hold is dropped when the driver is not running (no step for AliveSeconds), when the pod was asked out for longer than
    //              PodRules.StuckLimit and is still not out (logged as an error), after an exception (logged once), and the pod's own log lines say why each request changed.
    //              Only on a machine that SIMULATES the aircraft (Unit.LocalSim: the owner's, or the server's for an AI): every caller of WeaponStation.Fire (WeaponManager.Fire, Hades) runs
    //              there. A machine that only shows the aircraft plays the beam from the owner's firing state (Unit.RemoteFireWeaponStation -> WeaponStation.RemoteFireAuto ->
    //              Laser.Fire, which never calls WeaponStation.Fire) and the server's damage is in Laser.FixedUpdate, so the hold is neither needed nor applied there (r12a antagonist S6).
    // Every number is the marker's (Data/nx_laser_<airframe>.json `turret`, written by NukeOpsLaser.cs ApplyLaserPodMarker, checked by tools/nxs/laser_gate.py): nothing is typed here.
    // The pose, in the aircraft's frame, s = how far the pod is out (0 at rest .. |R|):
    //   roll.rotation  = aircraft * AngleAxis(sign(R) s, right) * restRoll
    //   yaw.rotation   = aircraft * body * AngleAxis(yaw, up) * full * restYaw            body = AngleAxis(sign(R) s, right) * inverse(full), full = AngleAxis(R, right)
    //   pitch.rotation = aircraft * body * AngleAxis(yaw, up) * AngleAxis(pitch - P, right) * full * restPitch
    // so at rest (s 0, yaw 0, pitch P) every pivot keeps the rotation the bundle gave it, and fully out the head turns about the aircraft's up and right axes as before.
    //
    // Hinge-down unit (Huntsmen r12b, DEC-0407 a, the director: "the laser start facing downwards and then hinges down from the top to position"; on the sheet "Thats exactly
    // what I want for the hades"): the SAME driver and formulas with other numbers. The part (overlay pod.mechanism "hinge") puts LASER_TurretRoll on a transverse hinge at the
    // opening's forward edge; the unit rests stowed lying flat with the window looking down, R = -90 turns it down about the aircraft's right axis until the window looks
    // forward (in 1 s at S 90), P = 0 (the head stays centred and level while the unit swings). The only addition is the two actuators: pivots LASER_StrutCyl_<s> (on the
    // bay roof) and LASER_StrutRod_<s> (child of the roll pivot, at the unit's lug) are both turned each step so that they lie on the line clevis -> lug (the same turn,
    // from the line's direction at spawn to its direction now, in the aircraft's frame). Missing strut pivots move nothing else.
    //
    // Older stow (r12 turret_opus2, option b, off unless the part leaves the marker LASER_TurretStow_Y<yaw>_P<up> under the yaw pivot): the head alone turns round into the housing.
    // Kept as it was; a pod marker takes precedence.
    static class LaserTurret
    {
        const string YawName = "LASER_TurretYaw", PitchName = "LASER_TurretPitch", RollName = "LASER_TurretRoll", StowPrefix = "LASER_TurretStow_", PodPrefix = "LASERPOD_";
        const string ShutterName = "LASER_Shutter", ShutterPrefix = "LASERSHUTTER_";
        const string StrutCylPrefix = "LASER_StrutCyl_", StrutRodPrefix = "LASER_StrutRod_";

        internal sealed class Shutter
        {
            public float liftM, slideM, openS;
        }

        // one actuator of the hinge-down unit: the cylinder turns about its roof clevis, the rod about the unit's lug; both lie on the line between them
        internal sealed class Strut
        {
            public Transform cyl, rod;
            public Vector3 restDir;                   // clevis -> lug at spawn, aircraft frame, unit length
            public Quaternion restCyl, restRod;       // their rotations in the aircraft's frame at spawn
        }
        const float YawLimit = 30f, PitchDownLimit = 30f, PitchUpLimit = 5f;      // the fixed turret (no pod marker); a pod reads its own from the marker
        internal const float DegPerS = 120f, AimHold = 1.0f;      // the fixed turret and the older stow; AimHold: seconds after the Laser's last aim that the head still counts as wanted

        // the pod's numbers, from the marker LASERPOD_R<deg>_S<deg/s>_H<deg/s>_P<deg>_Y<deg>_D<deg>_U<deg>_G<0|1>_A<s>_F<0|1>
        internal sealed class Pod
        {
            public float roll, rollSpeed, headSpeed, stowPitch, yawLimit, pitchDown, pitchUp, aimHold;
            public bool gearUp, fireSafety;
            public float Travel => Mathf.Abs(roll);
        }

        internal sealed class Rig
        {
            public Transform root, yaw, pitch, roll, shutter;
            public Quaternion restYaw, restPitch, restRoll;   // rotations in the aircraft's frame at spawn
            public Vector3 restShutterPos;                    // shutter pivot position in the aircraft's frame at spawn (closed flush)
            public float yawDeg, pitchDeg, rollDeg, shutterFrac;  // current turn / shutter progress (0 = closed, 1 = retracted into aft pocket)
            public float aimYaw, aimPitch, aimTime = -100f;   // the Laser's last aim (driver mode)
            public Laser firing; public float firingTime = -100f;   // the mount carries two Lasers (steady and pulse): while one fires, the other does not steer the head
            public bool stow; public float stowYaw = 180f, stowUp = 35f;
            public Pod pod;
            public Shutter shutterCfg;
            public Aircraft aircraft;
            public bool ShutterOpen => shutterCfg == null || shutter == null || shutterFrac >= 1f - 0.0001f;
            public bool Out => pod == null || (ShutterOpen && rollDeg >= pod.Travel - 0.01f);
            // the pod's request state (written by the driver, read by the trigger hold): the last driver step, since when the pod has been asked out and is not, and whether the hold was dropped
            public float lastStep = -100f, wantSince = -1f, refusedAt = -100f;
            public bool gaveUp, refusalLogged, wasOut, wasIn = true;
            public int staleChecks;                         // trigger pulls in a row that found the driver stamp old (PodRules.DriverAlive)
            public int logState;
            public Transform rollParent;                    // the roll pivot's parent at spawn: where to look (and what to list) when the pivots are lost
            public LaserTurretDriver driver;
            public bool inactiveLogged, selfHitLogged;
            public List<Strut> struts;                     // the hinge-down unit's actuators (null: none)
        }

        // the actuators found under the aircraft (pairs LASER_StrutCyl_<s> / LASER_StrutRod_<s>); a half pair is left alone
        static List<Strut> MakeStruts(Dictionary<string, Transform> cyl, Dictionary<string, Transform> rod, Quaternion inv)
        {
            List<Strut> list = null;
            foreach (var kv in cyl)
            {
                if (!rod.TryGetValue(kv.Key, out var r) || kv.Value == null || r == null) continue;
                Vector3 d = inv * (r.position - kv.Value.position);
                if (d.sqrMagnitude < 1e-8f) continue;
                if (list == null) list = new List<Strut>();
                list.Add(new Strut { cyl = kv.Value, rod = r, restDir = d.normalized, restCyl = inv * kv.Value.rotation, restRod = inv * r.rotation });
            }
            return list;
        }

        // the actuators on the line clevis -> lug (called after the roll pivot has its pose: the lug moved with it)
        internal static void AimStruts(Rig rig, Quaternion world)
        {
            if (rig.struts == null) return;
            var inv = Quaternion.Inverse(world);
            foreach (var s in rig.struts)
            {
                if (s.cyl == null || s.rod == null) continue;
                Vector3 d = inv * (s.rod.position - s.cyl.position);
                if (d.sqrMagnitude < 1e-8f) continue;
                Quaternion q = Quaternion.FromToRotation(s.restDir, d.normalized);
                s.cyl.rotation = world * (q * s.restCyl);
                s.rod.rotation = world * (q * s.restRod);
            }
        }

        // the same lookup as Make's, for a rig whose pivots went missing: true when yaw, pitch (and roll for a pod) are found again; the new objects are at the bundle's rest pose,
        // so the rest rotations are taken from them and the pod starts stowed. `missing` says what was searched and what exists under the old roll pivot's parent.
        internal static bool Refind(Rig rig, Aircraft ac, out string missing)
        {
            Transform y = null, p = null, r = null, sh = null;
            foreach (var t in ac.GetComponentsInChildren<Transform>(true))
            {
                if (t.name == YawName) y = t; else if (t.name == PitchName) p = t; else if (t.name == RollName) r = t; else if (t.name == ShutterName) sh = t;
            }
            if (y != null && p != null && (rig.pod == null || r != null))
            {
                var inv = Quaternion.Inverse(ac.transform.rotation);
                rig.yaw = y; rig.pitch = p; rig.roll = r; rig.rollParent = r != null ? r.parent : rig.rollParent;
                rig.restYaw = inv * y.rotation; rig.restPitch = inv * p.rotation; if (r != null) rig.restRoll = inv * r.rotation;
                rig.yawDeg = 0f; rig.pitchDeg = rig.pod != null ? rig.pod.stowPitch : 0f; rig.rollDeg = 0f;
                if (sh != null && rig.shutterCfg != null) { rig.shutter = sh; rig.restShutterPos = ac.transform.InverseTransformPoint(sh.position); rig.shutterFrac = 0f; }
                missing = null;
                return true;
            }
            var sb = new System.Text.StringBuilder();
            sb.Append($"searched under {ac.name}: {YawName} {(y != null ? "found" : "MISSING")}, {PitchName} {(p != null ? "found" : "MISSING")}, {RollName} {(r != null ? "found" : "MISSING")}; ");
            var par = rig.rollParent;
            if (par == null) sb.Append("the roll pivot's parent is gone too");
            else
            {
                sb.Append($"under {par.name}: ");
                for (int i = 0; i < par.childCount; i++) sb.Append(par.GetChild(i).name).Append(i + 1 < par.childCount ? ", " : "");
            }
            missing = sb.ToString();
            return false;
        }

        static readonly Dictionary<int, Rig> Rigs = new Dictionary<int, Rig>();
        // N7 (antagonist review 1): the Laser's aim point is read through a typed field reference made once, and the aircraft a Laser belongs to is looked up once per Laser (weak keys:
        // nothing is kept alive, nothing to clear when the aircraft goes), so a Laser fixed update costs two lookups and no reflection, boxing or hierarchy walk
        static AccessTools.FieldRef<Laser, Transform> dirRef, targetPartRef;
        static AccessTools.FieldRef<Laser, bool> fireRef;
        static AccessTools.FieldRef<Laser, Unit> targetRef;
        static AccessTools.FieldRef<Laser, Renderer> beamRef;
        sealed class LaserOwner { public Aircraft aircraft; }
        static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Laser, LaserOwner> Owners = new System.Runtime.CompilerServices.ConditionalWeakTable<Laser, LaserOwner>();
        internal static Type LaserType;
        internal static bool SafetyBroken;
        internal const float AliveSeconds = PodRules.AliveSeconds;      // the driver steps every fixed update (0.02 s): no step for this long on two trigger pulls in a row = it is not running, the laser is not held (a frame hitch is not that: review S4)

        internal static void Apply(Harmony harmony)
        {
#if NXF_HADES
            LaserPulse.Apply(harmony);                  // pulse mode (LaserPulse.cs); its patches do nothing without the NXPULSE marker
#endif
            LaserType = typeof(Laser);                  // the game's own class (this file already names it), never another mod's type that happens to be called "Laser"
            var fixedUpdate = LaserType != null ? AccessTools.Method(LaserType, "FixedUpdate") : null;
            try { dirRef = AccessTools.FieldRefAccess<Laser, Transform>("directionTransform"); } catch (Exception) { dirRef = null; }
            if (fixedUpdate == null || dirRef == null) { Plugin.Log.LogWarning("Laser turret: Laser.FixedUpdate / directionTransform not found; the head stays at rest"); return; }
            harmony.Patch(fixedUpdate, postfix: new HarmonyMethod(typeof(LaserTurret), nameof(After)));
            try
            {
                targetPartRef = AccessTools.FieldRefAccess<Laser, Transform>("currentTargetTransform");
                fireRef = AccessTools.FieldRefAccess<Laser, bool>("fireCommanded");
                targetRef = AccessTools.FieldRefAccess<Laser, Unit>("currentTarget");
                harmony.Patch(fixedUpdate, prefix: new HarmonyMethod(typeof(LaserTurret), nameof(BeforeBeam)));
                beamRef = AccessTools.FieldRefAccess<Laser, Renderer>("beamRenderer");
                var draw = AccessTools.Method(typeof(Laser), "LateUpdate");
                if (draw != null) harmony.Patch(draw, postfix: new HarmonyMethod(typeof(LaserTurret), nameof(AfterDraw)));
            }
            catch (Exception e) { Plugin.Log.LogWarning("Laser turret: the beam limit could not be installed (the beam can cross the own aircraft): " + e.Message); }
            var awake = AccessTools.Method(typeof(Aircraft), "Awake");
            if (awake != null) harmony.Patch(awake, postfix: new HarmonyMethod(typeof(LaserTurret), nameof(AfterAwake)));
            else Plugin.Log.LogWarning("Laser turret: Aircraft.Awake not found; the head is never stowed and a pod stays in");
            var fire = AccessTools.Method(typeof(WeaponStation), "Fire", new[] { typeof(Unit), typeof(Unit) });
            if (fire != null) harmony.Patch(fire, prefix: new HarmonyMethod(typeof(LaserTurret), nameof(BeforeFire)));
            else { SafetyBroken = true; Plugin.Log.LogWarning("Laser turret: WeaponStation.Fire(Unit, Unit) not found; the laser is not held safe while a pod turns"); }
        }

        // the stow marker's numbers: LASER_TurretStow_Y180_P35 -> (180, 35); false for any other name
        internal static bool ParseStow(string name, out float yaw, out float up)
        {
            yaw = 180f; up = 35f;
            if (name == null || !name.StartsWith(StowPrefix, StringComparison.Ordinal)) return false;
            foreach (var part in name.Substring(StowPrefix.Length).Split('_'))
            {
                if (part.Length < 2 || !float.TryParse(part.Substring(1), NumberStyles.Float, CultureInfo.InvariantCulture, out var v)) continue;
                if (part[0] == 'Y') yaw = v; else if (part[0] == 'P') up = v;
            }
            return true;
        }

        // the pod marker's numbers; null unless every letter is there (a marker this code does not fully understand moves nothing)
        internal static Pod ParsePod(string name)
        {
            if (name == null || !name.StartsWith(PodPrefix, StringComparison.Ordinal)) return null;
            var seen = new Dictionary<char, float>();
            foreach (var part in name.Substring(PodPrefix.Length).Split('_'))
                if (part.Length >= 2 && float.TryParse(part.Substring(1), NumberStyles.Float, CultureInfo.InvariantCulture, out var v)) seen[part[0]] = v;
            foreach (var c in "RSHPYDUGAF") if (!seen.ContainsKey(c)) return null;
            if (Mathf.Abs(seen['R']) < 1f || seen['S'] <= 0f || seen['H'] <= 0f) return null;
            return new Pod
            {
                roll = seen['R'], rollSpeed = seen['S'], headSpeed = seen['H'], stowPitch = seen['P'], yawLimit = seen['Y'], pitchDown = seen['D'], pitchUp = seen['U'],
                gearUp = seen['G'] > 0.5f, aimHold = seen['A'], fireSafety = seen['F'] > 0.5f,
            };
        }

        // optional sliding belly shutter marker: LASERSHUTTER_L<liftM>_X<slideM>_O<openS>
        internal static Shutter ParseShutter(string name)
        {
            if (name == null || !name.StartsWith(ShutterPrefix, StringComparison.Ordinal)) return null;
            var seen = new Dictionary<char, float>();
            foreach (var part in name.Substring(ShutterPrefix.Length).Split('_'))
                if (part.Length >= 2 && float.TryParse(part.Substring(1), NumberStyles.Float, CultureInfo.InvariantCulture, out var v)) seen[part[0]] = v;
            foreach (var c in "LXO") if (!seen.ContainsKey(c)) return null;
            if (seen['X'] <= 0f || seen['O'] <= 0f) return null;
            return new Shutter { liftM = seen['L'], slideM = seen['X'], openS = seen['O'] };
        }

        static Rig Make(Aircraft ac)
        {
            int id = ac.GetInstanceID();
            if (Rigs.TryGetValue(id, out var rig)) return rig;
            Transform y = null, p = null, r = null, sh = null; string stow = null, pod = null, shMark = null;
            var sCyl = new Dictionary<string, Transform>(); var sRod = new Dictionary<string, Transform>();
            foreach (var t in NxOwn.Scan(ac))
            {
                if (t.name == YawName) y = t; else if (t.name == PitchName) p = t; else if (t.name == RollName) r = t; else if (t.name == ShutterName) sh = t;
                else if (t.name.StartsWith(StowPrefix, StringComparison.Ordinal)) stow = t.name;
                else if (t.name.StartsWith(PodPrefix, StringComparison.Ordinal)) pod = t.name;
                else if (t.name.StartsWith(ShutterPrefix, StringComparison.Ordinal)) shMark = t.name;
                else if (t.name.StartsWith(StrutCylPrefix, StringComparison.Ordinal)) sCyl[t.name.Substring(StrutCylPrefix.Length)] = t;
                else if (t.name.StartsWith(StrutRodPrefix, StringComparison.Ordinal)) sRod[t.name.Substring(StrutRodPrefix.Length)] = t;
            }
            if (y != null && p != null)
            {
                var inv = Quaternion.Inverse(ac.transform.rotation);
                rig = new Rig { root = ac.transform, yaw = y, pitch = p, restYaw = inv * y.rotation, restPitch = inv * p.rotation, aircraft = ac };
                if (pod != null && r != null && (rig.pod = ParsePod(pod)) != null)
                {
                    rig.roll = r; rig.rollParent = r.parent; rig.restRoll = inv * r.rotation; rig.pitchDeg = rig.pod.stowPitch;      // the rest pose: in, the head at its stow pitch
                    rig.struts = MakeStruts(sCyl, sRod, inv);
                    if (sh != null && shMark != null && (rig.shutterCfg = ParseShutter(shMark)) != null)
                    {
                        rig.shutter = sh;
                        rig.restShutterPos = ac.transform.InverseTransformPoint(sh.position);
                    }
                    Plugin.Log.LogInfo($"Laser turret on {ac.name}: {(rig.pod.Travel > 179f ? "rotary pod" : "hinge-down unit")}, rests stowed; out by {rig.pod.roll} deg at {rig.pod.rollSpeed} deg/s while the laser is the selected weapon"
                                       + $"; {(rig.struts != null ? rig.struts.Count : 0)} actuator(s)"
                                       + (rig.shutterCfg != null ? $"; sliding shutter (lift {rig.shutterCfg.liftM * 1000f:F0} mm, slide {rig.shutterCfg.slideM * 1000f:F0} mm in {rig.shutterCfg.openS:F2} s)" : "")
                                       + (rig.pod.gearUp ? " and the gear is locked up" : "") + $"; head {rig.pod.headSpeed} deg/s, +-{rig.pod.yawLimit} yaw, {rig.pod.pitchDown} down / {rig.pod.pitchUp} up, stow pitch {rig.pod.stowPitch}"
                                       + (rig.pod.fireSafety ? "; the laser is held safe until the pod is out" : ""));
                }
                else
                {
                    if (pod != null) Plugin.Log.LogWarning($"Laser turret on {ac.name}: pod marker {pod} without {RollName} or not understood; the pod stays where it is");
                    if (stow != null) rig.stow = ParseStow(stow, out rig.stowYaw, out rig.stowUp);
                    Plugin.Log.LogInfo($"Laser turret on {ac.name}: head follows the laser aim, +-{YawLimit} deg yaw, {PitchDownLimit} down / {PitchUpLimit} up, {DegPerS} deg/s"
                                       + (rig.stow ? $"; stows (turn {rig.stowYaw}, up {rig.stowUp}) while the laser is not selected or the gear is not up" : ""));
                }
            }
            Rigs[id] = rig;                                // null = no turret on this aircraft: asked once
            return rig;
        }

        internal static void Forget(int id) { Rigs.Remove(id); }

        static void AfterAwake(object __instance)
        {
            try
            {
                var ac = __instance as Aircraft;
                if (ac == null || !NxOwn.Is(ac)) return;
                var rig = Make(ac);                                                    // one look through the hierarchy per aircraft; null = no turret
                if (rig == null || (!rig.stow && rig.pod == null) || ac.GetComponent<LaserTurretDriver>() != null) return;   // nx, vanilla aircraft, a Huntsmen with the fixed turret: unchanged
                var drv = ac.gameObject.AddComponent<LaserTurretDriver>();
                drv.aircraft = ac; drv.id = ac.GetInstanceID(); rig.driver = drv;
                Plugin.Log.LogInfo($"Laser pod driver on {ac.name}: component {drv.GetType().Name} on GameObject '{drv.gameObject.name}', enabled {drv.enabled}, active in hierarchy {drv.gameObject.activeInHierarchy}");
            }
            catch (Exception e) { Plugin.Log.LogError("Laser turret driver attach failed: " + e); }
        }

        internal static Rig RigOf(Aircraft ac) => ac != null ? Make(ac) : null;

        // does this station carry the Laser?
        internal static bool HoldsLaser(WeaponStation st)
        {
            var ws = st != null ? st.Weapons : null;
            if (ws == null || LaserType == null) return false;
            foreach (var w in ws) if (w != null && LaserType.IsInstanceOfType(w)) return true;
            return false;
        }

        // the laser's trigger is refused until the pod is fully out (only an aircraft whose rig was made with a pod marker that asks for it; everything else returns at the first lines).
        // Returns false = the game's WeaponStation.Fire is skipped: no beam, no firing state. WeaponStation.SafetyIsOn is not touched (hotfix pod_lockout, see the header).
        static bool BeforeFire(WeaponStation __instance, Unit owner)
        {
            if (SafetyBroken || Rigs.Count == 0) return true;
            try
            {
                var ac = owner as Aircraft;
                if (ac == null || !ac.LocalSim) return true;                                  // S6: only where this machine simulates the aircraft (see the header)
                if (!Rigs.TryGetValue(ac.GetInstanceID(), out var rig) || rig == null || rig.pod == null) return true;
                if (!rig.Out && rig.pod.fireSafety && !rig.inactiveLogged && HoldsLaser(__instance) && (rig.driver == null || !rig.driver.isActiveAndEnabled))
                {
                    rig.inactiveLogged = true;                                              // a request came in and nothing is there to turn the pod: say why, and do not hold (the driver is not stepping)
                    Plugin.Log.LogError($"Laser pod on {ac.name}: a trigger came in but the driver is {(rig.driver == null ? "missing" : "not running (enabled " + rig.driver.enabled + ", GameObject active " + rig.driver.gameObject.activeInHierarchy + ", aircraft active " + ac.gameObject.activeInHierarchy + ")")}; the laser is not held");
                }
                if (!HoldsLaser(__instance) || !PodRules.HoldFire(rig.pod.fireSafety, rig.Out, PodRules.DriverAlive(Time.time, rig.lastStep, ref rig.staleChecks), rig.gaveUp)) return true;
                rig.refusedAt = Time.time;
                if (!rig.refusalLogged)
                {
                    rig.refusalLogged = true;
                    Plugin.Log.LogInfo($"Laser pod on {ac.name}: trigger held, the pod is {rig.rollDeg:F0} of {rig.pod.Travel:F0} deg out (the laser fires once it is fully out)");
                }
                return false;
            }
            catch (Exception e) { SafetyBroken = true; Plugin.Log.LogError("Laser turret: trigger hold failed (the laser is no longer held safe while the pod turns): " + e); return true; }
        }

        // an aircraft of another DLL or a vanilla one is treated as "no aircraft": its Laser is never looked at again (no rig, no hierarchy walk)
        static Aircraft OwnOnly(Aircraft a) => NxOwn.Is(a) ? a : null;

        // The aircraft a laser hangs on: what the game attached it to. NOT the transform's parents: a flying aircraft's parts are separate root objects (AeroPart.CreateRB), so in flight that
        // search finds nothing. Until 0.5.29 it did, and in the player's own flying Huntsman pulse mode, the beam limits and the self-hit lockout were all off (no flight log ever showed them).
        internal static Aircraft AircraftOf(Laser laser)
        {
            var unit = laser.attachedUnit;
            return unit != null ? unit as Aircraft : laser.GetComponentInParent<Aircraft>();
        }

        static bool TryOwner(Laser laser, out LaserOwner owner)
        {
            if (Owners.TryGetValue(laser, out owner)) return true;
            if (laser.attachedUnit == null) return false;                               // not attached yet: asked again, nothing cached
            Owners.Add(laser, owner = new LaserOwner { aircraft = OwnOnly(AircraftOf(laser)) });
            return true;
        }

        // The beam stays inside the pod's yaw / pitch box: outside it this step's fire command is dropped (no beam, no power drawn, no damage). Every machine, not only the
        // simulating one: damage is dealt by the server. The aim point is worked out as Laser.FixedUpdate does it.
        static void BeforeBeam(Laser __instance)
        {
            try
            {
                if (!fireRef(__instance)) return;
                if (!TryOwner(__instance, out var owner)) return;
                var ac = owner.aircraft;
                var rig = ac != null ? Make(ac) : null;
                var dt = rig != null && rig.pod != null ? dirRef(__instance) : null;
                if (dt == null) return;
                var mount = __instance.transform;
                var part = targetPartRef(__instance);
                Vector3 aim = part != null ? part.position : mount.position + mount.forward * 20000f;
                var target = targetRef(__instance);
                if (target != null && ac.NetworkHQ != null && !ac.NetworkHQ.IsTargetBeingTracked(target) && ac.NetworkHQ.TryGetKnownPosition(target, out var known)) aim = known.ToLocalPosition();
                Vector3 d = rig.root.InverseTransformDirection(aim - dt.position);
                float yaw = Mathf.Atan2(d.x, d.z) * Mathf.Rad2Deg;
                float elev = Mathf.Atan2(d.y, Mathf.Sqrt(d.x * d.x + d.z * d.z)) * Mathf.Rad2Deg;
                if (!PodRules.BeamAllowed(yaw, elev, rig.pod.yawLimit, rig.pod.pitchUp, rig.pod.pitchDown)) { fireRef(__instance) = false; return; }
                // Self-hit lockout (the director, 2026-12-13: "can ... it can have lockouts to prevent this"): the angles above are numbers measured on one airframe; this casts the
                // game's own line for this step, and if the first thing on it belongs to this aircraft (any part or mounted store, flexed, damaged or added later), the step does not fire
                // (director 2026-12-17: it still happened flying over a target fast in a tight pull) so the line is cast from both poses the aircraft has in a fixed step (drawn and
                // physics: they differ by metres at speed) and a little to each side of it, not only dead on it
                if (CrossesOwn(dt, aim, ac, rig.root, out var hit))
                {
                    fireRef(__instance) = false;
                    if (!rig.selfHitLogged) { rig.selfHitLogged = true; Plugin.Log.LogInfo($"Laser turret on {ac.name}: beam held, {hit.collider.name} is in its path (yaw {yaw:F1}, elevation {elev:F1}); logged once"); }
                }
            }
            catch (Exception e) { Plugin.Log.LogError("Laser turret: beam limit failed: " + e); }
        }

        const float SelfMarginDeg = 1.5f;      // how close to the airframe the line may pass

        static bool CrossesOwn(Transform dt, Vector3 aim, Aircraft ac, Transform root, out RaycastHit hit)
        {
            Vector3 from = dt.position, line = aim - from;
            if (OwnOnLine(from, line, ac, root, out hit)) return true;
            var body = dt.GetComponentInParent<Rigidbody>();
            if (body == null) return false;
            // where the muzzle is for the physics engine (the colliders are there); the drawn pose lags it by up to a step of flight
            Vector3 local = Quaternion.Inverse(body.transform.rotation) * (from - body.transform.position);
            Vector3 physical = body.position + body.rotation * local;
            return (physical - from).sqrMagnitude > 0.01f && OwnOnLine(physical, aim - physical, ac, root, out hit);
        }

        static bool OwnOnLine(Vector3 from, Vector3 line, Aircraft ac, Transform root, out RaycastHit hit)
        {
            hit = default;
            float length = line.magnitude;
            if (length < 0.1f) return false;
            Vector3 dir = line / length;
            Vector3 side = Vector3.Cross(dir, root.up);
            side = side.sqrMagnitude < 1e-4f ? root.right : side.normalized;
            Vector3 up = Vector3.Cross(side, dir);
            float off = Mathf.Tan(SelfMarginDeg * Mathf.Deg2Rad);
            for (int i = 0; i < 5; i++)
            {
                Vector3 d = dir;
                if (i > 0) d = (dir + (i == 1 ? side : i == 2 ? -side : i == 3 ? up : -up) * off).normalized;
                if (Physics.Linecast(from, from + d * length, out hit, ~(int)PhysicsLayers.ExclusionZonesMask) && IsOwn(hit.collider, ac, root)) return true;
            }
            return false;
        }

        // The game draws its beam from the muzzle to the LAST struck point, every frame, with no angle limit (Laser.LateUpdate), and keeps that point when a step's line hits
        // nothing: after flying over a target the drawn beam went back through the airframe. A drawn beam that has left the aim line is put back on it.
        static void AfterDraw(Laser __instance)
        {
            try
            {
                var beam = beamRef(__instance);
                if (beam == null || !beam.enabled) return;
                if (!Owners.TryGetValue(__instance, out var owner) || owner.aircraft == null) return;
                var dt = dirRef(__instance);
                var drawn = beam.transform;
                if (dt == null || Vector3.Angle(drawn.forward, dt.forward) <= 2f) return;
                drawn.rotation = dt.rotation;
                drawn.localScale = new Vector3(drawn.localScale.x, drawn.localScale.y, 20000f);
            }
            catch (Exception e) { Plugin.Log.LogError("Laser turret: beam redraw failed: " + e); }
        }

        static bool IsOwn(Collider c, Aircraft ac, Transform root)
        {
            if (c.transform.IsChildOf(root)) return true;
            var part = c.GetComponentInParent<UnitPart>();
            return part != null && part.parentUnit == ac;
        }

        static void After(Laser __instance)
        {
            try
            {
                if (!TryOwner(__instance, out var owner)) return;
                var ac = owner.aircraft;                                                // null (also once destroyed) = a Laser that is not on an aircraft
                var rig = ac != null ? Make(ac) : null;
                if (rig == null || rig.yaw == null || rig.pitch == null) return;
                if (fireRef != null && fireRef(__instance)) { rig.firing = __instance; rig.firingTime = Time.time; }
                else if (rig.firing != __instance && Time.time - rig.firingTime < 0.25f) return;
                var dt = dirRef(__instance);
                if (dt == null) return;
                float yl = rig.pod != null ? rig.pod.yawLimit : YawLimit, dn = rig.pod != null ? rig.pod.pitchDown : PitchDownLimit, up = rig.pod != null ? rig.pod.pitchUp : PitchUpLimit;
                Vector3 d = rig.root.InverseTransformDirection(dt.forward);
                float yawT = Mathf.Clamp(Mathf.Atan2(d.x, d.z) * Mathf.Rad2Deg, -yl, yl);
                float elev = Mathf.Atan2(d.y, Mathf.Sqrt(d.x * d.x + d.z * d.z)) * Mathf.Rad2Deg;
                float pitchT = Mathf.Clamp(-elev, -up, dn);
                if (rig.stow || rig.pod != null) { rig.aimYaw = yawT; rig.aimPitch = pitchT; rig.aimTime = Time.time; return; }   // the driver moves the head
                Step(rig, yawT, pitchT, DegPerS * Time.fixedDeltaTime);
            }
            catch (Exception e) { Plugin.Log.LogError("Laser turret failed: " + e); }
        }

        // one rate-limited step toward (yawT, pitchT); a move that leaves the laser's yaw box goes pitch to zero, turn, then tilt (the path the housing's cup allows)
        internal static void Step(Rig rig, float yawT, float pitchT, float step)
        {
            bool outside = Mathf.Abs(yawT) > YawLimit + 0.01f || Mathf.Abs(rig.yawDeg) > YawLimit + 0.01f;
            if (outside && Mathf.Abs(rig.yawDeg - yawT) > 0.01f)
            {
                if (Mathf.Abs(rig.pitchDeg) > 0.01f) rig.pitchDeg = Mathf.MoveTowards(rig.pitchDeg, 0f, step);
                else rig.yawDeg = Mathf.MoveTowards(rig.yawDeg, yawT, step);
            }
            else
            {
                rig.yawDeg = Mathf.MoveTowards(rig.yawDeg, yawT, step);
                rig.pitchDeg = Mathf.MoveTowards(rig.pitchDeg, pitchT, step);
            }
            Pose(rig);
        }

        // one step of the pod (see the header): out = roll first with the head held at its stow pitch, then the head follows the aim; in = the head first, then the roll.
        // Pure state (no transforms): the move order is unit-tested through the same rules in tools/tests/test_laser_pod.py.
        internal static void StepPod(Rig rig, bool want, bool aiming, float dt)
        {
            var pod = rig.pod;
            float travel = pod.Travel, head = pod.headSpeed * dt;
            bool headStowed = Mathf.Abs(rig.yawDeg) < 0.01f && Mathf.Abs(rig.pitchDeg - pod.stowPitch) < 0.01f;
            bool hasShutter = rig.shutterCfg != null && rig.shutter != null;
            float shStep = hasShutter ? dt / Mathf.Max(rig.shutterCfg.openS, 0.01f) : 0f;
            if (want)
            {
                if (hasShutter && rig.shutterFrac < 1f - 0.0001f)
                {
                    rig.shutterFrac = Mathf.MoveTowards(rig.shutterFrac, 1f, shStep);
                    return;
                }
                if (rig.rollDeg < travel - 0.0001f)
                {
                    if (headStowed) rig.rollDeg = Mathf.MoveTowards(rig.rollDeg, travel, pod.rollSpeed * dt);
                    else MoveHead(rig, 0f, pod.stowPitch, head);              // cannot happen from rest; keeps the rule "the pod only turns with the head stowed"
                }
                else MoveHead(rig, aiming ? rig.aimYaw : 0f, aiming ? rig.aimPitch : 0f, head);
            }
            else if (!headStowed && rig.rollDeg >= travel - 0.0001f) MoveHead(rig, 0f, pod.stowPitch, head);
            else if (rig.rollDeg > 0.0001f) rig.rollDeg = Mathf.MoveTowards(rig.rollDeg, 0f, pod.rollSpeed * dt);
            else if (hasShutter) rig.shutterFrac = Mathf.MoveTowards(rig.shutterFrac, 0f, shStep);
        }

        static void PoseShutter(Rig rig)
        {
            if (rig.shutter == null || rig.shutterCfg == null) return;
            float f = Mathf.Clamp01(rig.shutterFrac);
            float u = Mathf.Clamp01(f / 0.25f);
            float v = Mathf.Clamp01((f - 0.25f) / 0.75f);
            u = u * u * (3f - 2f * u);
            v = v * v * (3f - 2f * v);
            rig.shutter.position = rig.root.TransformPoint(rig.restShutterPos + new Vector3(0f, u * rig.shutterCfg.liftM, -v * rig.shutterCfg.slideM));
        }

        static void MoveHead(Rig rig, float yawT, float pitchT, float step)
        {
            rig.yawDeg = Mathf.MoveTowards(rig.yawDeg, yawT, step);
            rig.pitchDeg = Mathf.MoveTowards(rig.pitchDeg, pitchT, step);
        }

        internal static void Pose(Rig rig)
        {
            Quaternion ry = Quaternion.AngleAxis(rig.yawDeg, Vector3.up);
            Quaternion world = rig.root.rotation;
            if (rig.pod != null && rig.roll != null)
            {
                Quaternion full = Quaternion.AngleAxis(rig.pod.roll, Vector3.right);
                Quaternion rr = Quaternion.AngleAxis(Mathf.Sign(rig.pod.roll) * rig.rollDeg, Vector3.right);
                Quaternion body = rr * Quaternion.Inverse(full);
                rig.roll.rotation = world * (rr * rig.restRoll);
                rig.yaw.rotation = world * (body * ry * full * rig.restYaw);
                rig.pitch.rotation = world * (body * ry * Quaternion.AngleAxis(rig.pitchDeg - rig.pod.stowPitch, Vector3.right) * full * rig.restPitch);
                AimStruts(rig, world);
                PoseShutter(rig);
                return;
            }
            Quaternion rp = Quaternion.AngleAxis(rig.pitchDeg, Vector3.right);
            rig.yaw.rotation = world * (ry * rig.restYaw);
            rig.pitch.rotation = world * (ry * rp * rig.restPitch);
        }
    }

    // the driver (only on an aircraft whose turret carries a pod marker or the older stow marker): out while the laser is wanted, in otherwise (see LaserTurret above)
    public sealed class LaserTurretDriver : MonoBehaviour
    {
        internal Aircraft aircraft;
        internal int id;
        bool started, broken, pivotsLost;
        float nextRefind;
        string lastMissing;
        readonly HashSet<string> requests = new HashSet<string>();

        // The hook for other code (r12a, the lead: "ONE place that other code can add a reason to"): hold a named request and the pod counts as wanted for as long as it is held,
        // exactly as if the laser were the selected weapon (the same gear rule, the same move order, the same fire safety until the pod is out). Nothing in this plugin calls it:
        // with no request held the pod deploys only while the laser is selected. Find the driver with aircraft.GetComponent<LaserTurretDriver>() (null = no pod on that aircraft).
        public void SetDeployRequest(string reason, bool held)
        {
            if (string.IsNullOrEmpty(reason)) return;
            if (held) requests.Add(reason); else requests.Remove(reason);
        }

        public bool DeployRequested => requests.Count > 0;

        // true once the pod is fully out (the laser's station is no longer held safe); always true for a turret without a pod
        public bool PodOut { get { var rig = LaserTurret.RigOf(aircraft); return rig != null && rig.Out; } }

        // THE deploy condition, the only place it is decided: the gear rule first, then any one reason (a held request, the laser is the selected weapon; on a machine that
        // does NOT simulate this aircraft also "its laser worked just now": an AI pilot's selection is not sent, Unit.remoteSim). Where the aircraft is simulated a pod deploys
        // on selection (or a request) only, the director's "deploy when it is selected only"; the older head-only stow keeps its aim hold everywhere, as it was.
        // the rule itself is PodRules.Decide (pure, unit-tested); this only reads the game's state for it
        PodWhy Why(LaserTurret.Rig rig, out bool selected)
        {
            bool gearUp = aircraft.gearState == LandingGear.GearState.LockedRetracted;
            float hold = rig.pod != null ? rig.pod.aimHold : LaserTurret.AimHold;
            bool aimRecent = (rig.pod == null || aircraft.remoteSim) && Time.time - rig.aimTime < hold;
            selected = LaserTurret.HoldsLaser(aircraft.weaponManager != null ? aircraft.weaponManager.currentWeaponStation : null);
            return PodRules.Decide(rig.pod != null ? rig.pod.gearUp : true, gearUp, aimRecent, requests.Count > 0, selected);
        }

        // One line in the log each time the pod's request changes (asked out / refused because of the gear / not asked) and when it is fully out or stowed, so a flight log shows what the
        // pod was told and why. Only on a change: nothing is written per frame.
        void LogRequest(LaserTurret.Rig rig, PodWhy why, bool selected)
        {
            int state = PodRules.LogState(why);
            if (state != rig.logState)
            {
                rig.logState = state;
                string asks = (selected ? "the laser is selected" : "") + (requests.Count > 0 ? (selected ? ", " : "") + "held by " + string.Join(", ", requests) : "") + (why == PodWhy.Aim ? " (it aimed just now)" : "");
                if (state == 2) Plugin.Log.LogInfo($"Laser pod on {aircraft.name}: out REFUSED, the gear is {aircraft.gearState} (the pod turns out only with the gear locked up); asked by: {asks}");
                else if (state == 1) Plugin.Log.LogInfo($"Laser pod on {aircraft.name}: out requested ({asks}); gear {aircraft.gearState}");
                else Plugin.Log.LogInfo($"Laser pod on {aircraft.name}: stow, nothing asks for it (the laser is {(selected ? "selected" : "not selected")}, no held request, gear {aircraft.gearState})");
            }
            bool isOut = rig.Out, isIn = rig.rollDeg <= 0.0001f && (rig.shutterCfg == null || rig.shutterFrac <= 0.0001f);
            if (isOut && !rig.wasOut) Plugin.Log.LogInfo($"Laser pod on {aircraft.name}: fully out after {(rig.wantSince >= 0f ? Time.time - rig.wantSince : 0f):F2} s; the laser is released");
            if (isIn && !rig.wasIn) Plugin.Log.LogInfo($"Laser pod on {aircraft.name}: stowed");
            rig.wasOut = isOut; rig.wasIn = isIn;
        }

        // the watchdog: asked out for longer than PodRules.StuckLimit and still not out = the hold on the trigger is dropped (PodRules.HoldFire) and it is said once; ends with the request
        void Watch(LaserTurret.Rig rig, bool want)
        {
            if (!want) { rig.wantSince = -1f; rig.gaveUp = false; rig.refusalLogged = false; return; }
            if (rig.Out) { rig.refusalLogged = false; rig.wantSince = -1f; return; }                 // review S5: a pod that is out starts a new wait the next time it is asked (a re-found pivot re-stows it)
            if (rig.wantSince < 0f) { rig.wantSince = Time.time; return; }
            if (!rig.gaveUp && PodRules.GaveUp(Time.time - rig.wantSince, PodRules.StuckLimit(rig.pod.Travel, rig.pod.rollSpeed)))
            {
                rig.gaveUp = true;
                Plugin.Log.LogError($"Laser pod on {aircraft.name}: asked out for {Time.time - rig.wantSince:F1} s and only {rig.rollDeg:F0} of {rig.pod.Travel:F0} deg out; the trigger is no longer held (the laser can fire)");
            }
        }

        void FixedUpdate()
        {
            if (broken || aircraft == null) return;
            try
            {
                var rig = LaserTurret.RigOf(aircraft);
                if (rig != null && rig.pod != null && (rig.yaw == null || rig.pitch == null || rig.roll == null) && Time.time >= nextRefind)
                {
                    nextRefind = Time.time + 1f;                                           // at most once a second: look the pivots up again by name before giving up
                    if (LaserTurret.Refind(rig, aircraft, out string missing))
                    {
                        Plugin.Log.LogInfo($"Laser pod on {aircraft.name}: pivots re-found; the pod starts stowed again");
                        pivotsLost = false;
                    }
                    else if (!pivotsLost || missing != lastMissing)
                    {
                        pivotsLost = true; lastMissing = missing;                          // until they are back no step is made, so the trigger is not held (PodRules.HoldFire)
                        Plugin.Log.LogError($"Laser pod on {aircraft.name}: pivots missing: {missing}; the pod stays stowed and the laser is not held");
                    }
                }
                if (rig == null || rig.yaw == null || rig.pitch == null || (!rig.stow && rig.pod == null)) return;
                var why = Why(rig, out bool selected);
                bool want = PodRules.WantsOut(why);
                if (rig.pod != null)
                {
                    rig.lastStep = Time.time;                                              // the trigger hold only counts while this runs (PodRules.HoldFire)
                    bool aimingPod = Time.time - rig.aimTime < rig.pod.aimHold;
                    LaserTurret.StepPod(rig, want, aimingPod, Time.fixedDeltaTime);       // the bundle rests stowed: nothing to do at spawn
                    LaserTurret.Pose(rig);
                    LogRequest(rig, why, selected);
                    Watch(rig, want);
                    return;
                }
                bool aiming = Time.time - rig.aimTime < LaserTurret.AimHold;
                float yT = want ? (aiming ? rig.aimYaw : 0f) : rig.stowYaw;
                float pT = want ? (aiming ? rig.aimPitch : 0f) : -rig.stowUp;
                if (!started)
                {
                    started = true;
                    if (!want) { rig.yawDeg = yT; rig.pitchDeg = pT; LaserTurret.Pose(rig); return; }   // spawned with the laser not wanted: start stowed
                }
                LaserTurret.Step(rig, yT, pT, LaserTurret.DegPerS * Time.fixedDeltaTime);
            }
            catch (Exception e)
            {
                broken = true; LaserTurret.SafetyBroken = true;
                Plugin.Log.LogError("Laser turret driver failed (the turret stays where it is; the laser is no longer held safe): " + e);
            }
        }

        void OnDestroy() { LaserTurret.Forget(id); }
    }
}
