#if NXF_RAILGUN
using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using UnityEngine;

namespace NukeOps.NX
{
    // GIMBAL AIM (brief R10; railgun art v8: the rails sit in a gimbal at the rail root, an open fork with trunnion drums). Built only with NXF_RAILGUN, attached by
    // RailgunPod.AttachGimbal to every railgun Gun whose GameObject carries the builder's RAILGIM_... and RAILPIV|... children (numbers: Data/nx_railgun_<airframe>.json `gimbal`).
    //   when    : the pod fully out (RailgunPodDriver.Out) and wanted, the aircraft simulated here (Unit.LocalSim), a target selected (WeaponManager target list, first entry),
    //             setting Plugin.RailGimbalOn (BepInEx "Huntsmen Railgun / GIMBAL AIM", default on, read live)
    //   aim     : the lead point (RailGimbalRules.LeadPoint) with the round's flight time from the game's TargetCalc.TargetLeadTime (its own drag-aware gun lead time), or the
    //             first-order RailGimbalRules.LeadTime if that call is not there; the direction in the rails' rest frame -> elevation / traverse; inside the measured travel
    //             the rails slew there (AIM), outside they go back to straight ahead (LIMIT); no target / not out / setting off: back to straight ahead
    //   motion  : traverse about the fork's king axis, elevation about the trunnion axis carried by the fork, both through the art's pivots (breech-local, so they ride on
    //             the lowered breech): position = T + Ry (E + Rx (base - E) - T), rotation = Ry Rx base, on top of the pod driver's pose of the rails each LateUpdate
    //   shots   : the Gun fires along its muzzle transform (Gun.SpawnBullet: BulletSim.AddBullet(muzzle, inherited + muzzle.forward * muzzleVelocity)); the muzzle sits on
    //             LOC_Railgun_Muzzle under the rails, so a round leaves along the turned rails. Nothing here touches the trigger, the ammunition or the capacitor
    //   stow    : RailgunPodDriver asks HoldsStow() before it stows: the rails come back to centre first (at most stowWaitS)
    //   fallback: anything that throws is logged once, the rails are put back on the pod driver's pose and the gimbal stops for this mount (rails straight ahead);
    //             deploying, stowing and firing never wait on it
    static class RailGimbal
    {
        internal const string Section = "Huntsmen Railgun", Key = "GIMBAL AIM";
        internal const string Description = "The railgun pod's rails turn on their gimbal (a few degrees, measured from the art) to the lead point of the selected target while the pod is out; outside that travel they stay straight ahead (HUD LIMIT). With RAIL TRACK, a target inside the travel also keeps the gate. Untick to keep the rails straight ahead; takes effect at once.";

        static readonly Dictionary<Gun, RailGimbalDriver> ByGun = new Dictionary<Gun, RailGimbalDriver>();
        static bool loggedError;

        internal static bool On => Plugin.RailGimbalOn == null || Plugin.RailGimbalOn.Value;
        internal static bool Any => ByGun.Count > 0;

        // RailgunPod.AttachGimbal: the RAILGIM_ / RAILPIV| children of the Gun -> a driver; none or not understood = rails fixed straight ahead, said once in the log
        internal static void Attach(RailgunPodDriver pod)
        {
            Transform cfgT = null, pivT = null;
            foreach (Transform c in pod.gun.transform)
            {
                if (c.name.StartsWith(RailGimbalRules.Prefix, StringComparison.Ordinal)) cfgT = c;
                else if (c.name.StartsWith(RailGimbalRules.PivotPrefix, StringComparison.Ordinal)) pivT = c;
            }
            if (cfgT == null && pivT == null) return;                                       // a mount built without the gimbal block: rails fixed, as before
            var cfg = cfgT != null ? RailGimbalRules.Parse(cfgT.name) : null;
            var piv = pivT != null ? RailGimbalRules.ParsePivot(pivT.name) : null;
            if (cfg == null || piv == null) { Plugin.Log.LogWarning($"GIMBAL AIM on {pod.aircraft.name}: marker {(cfgT != null ? cfgT.name : "RAILGIM_ (missing)")} / {(pivT != null ? pivT.name : "RAILPIV| (missing)")} not understood; the rails stay straight ahead"); return; }
            var d = pod.gun.GetComponent<RailGimbalDriver>() ?? pod.gun.gameObject.AddComponent<RailGimbalDriver>();
            if (!d.Init(pod, cfg, piv)) { UnityEngine.Object.Destroy(d); return; }
            ByGun[pod.gun] = d;
            pod.gimbal = d;
            Plugin.Log.LogInfo($"GIMBAL AIM on {pod.aircraft.name}: up {cfg.upDeg} / down {cfg.downDeg} / left {cfg.leftDeg} / right {cfg.rightDeg} deg (superellipse {cfg.exponent}), slew {cfg.slewDegS} deg/s, "
                               + $"stow waits up to {cfg.stowWaitS} s; RAIL TRACK gate by travel {(cfg.trackByTravel ? "on" : "off")}; setting '{Key}' is {(On ? "on" : "off")}");
        }

        internal static void Forget(Gun g) { if (g != null) ByGun.Remove(g); }

        // RAIL TRACK's link (RailTrack.cs): is the gimbal of this gun aiming at this target now (data switch on, setting on, AIM)? Any failure: false (the nose gate alone)
        internal static bool Covers(Gun g, Unit target)
        {
            if (ByGun.Count == 0 || g == null || target == null) return false;
            try { return ByGun.TryGetValue(g, out var d) && d != null && d.Covers(target); }
            catch (Exception e) { Fail("RAIL TRACK link", e); return false; }
        }

        // the HUD word for this gun (RailTrack.AfterIndicator adds it to the railgun's ammo line): "AIM" / "LIMIT" / ""
        internal static string HudWord(Gun g)
        {
            if (ByGun.Count == 0 || g == null) return "";
            try { return ByGun.TryGetValue(g, out var d) && d != null ? d.HudWord() : ""; }
            catch (Exception e) { Fail("HUD word", e); return ""; }
        }

        internal static void Fail(string where, Exception e)
        {
            if (loggedError) return;
            loggedError = true;
            Plugin.Log.LogError($"GIMBAL AIM {where} failed; the rails go back to straight ahead (logged once): {e}");
        }
    }

    public sealed class RailGimbalDriver : MonoBehaviour
    {
        RailgunPodDriver pod;
        GimbalCfg cfg;
        GimbalPivot piv;
        Transform rails, breech, muzzle;
        float elev, trav, waited;
        bool broken, wasOff = true;
        GimbalState state = GimbalState.Off;
        Unit aimTarget;
        const float maxLeadT = 30f;                                                         // no lead further ahead than 30 s of flight (the rounds reach 20 km in under 7 s)

        internal bool Init(RailgunPodDriver p, GimbalCfg c, GimbalPivot v)
        {
            pod = p; cfg = c; piv = v; elev = trav = 0f; state = GimbalState.Off; broken = false;
            rails = pod.FindPart(v.rails); breech = pod.FindPart(v.breech);
            if (rails == null || breech == null || rails.parent != breech.parent || !pod.HasRig(rails))
            {
                Plugin.Log.LogWarning($"GIMBAL AIM on {p.aircraft.name}: parts {v.rails} / {v.breech} not found side by side under the pod (or the rails have no motion); the rails stay straight ahead");
                return false;
            }
            foreach (var t in rails.GetComponentsInChildren<Transform>(true)) if (t.name == "LOC_Railgun_Muzzle") { muzzle = t; break; }
            if (muzzle == null) muzzle = rails;
            return true;
        }

        bool Active => !broken && enabled && RailGimbal.On;

        internal bool Covers(Unit target) => Active && RailGimbalRules.GateOk(false, cfg.trackByTravel, state == GimbalState.Aim && aimTarget == target);      // RAIL TRACK ORs this with its nose gate

        internal string HudWord() => Active && pod != null && pod.Out ? RailGimbalRules.StateText(state) : "";

        // RailgunPodDriver.Update, once a frame while the pod is not wanted: wait for the rails to be back at centre (never past stowWaitS; a broken gimbal never holds)
        internal bool HoldsStow(bool wanted)
        {
            try
            {
                if (broken || !enabled) return false;
                bool centred = RailGimbalRules.Centred(elev, trav);
                if (wanted || centred) { waited = 0f; return false; }
                bool hold = RailGimbalRules.HoldStow(wanted, centred, waited, cfg);
                waited += Time.deltaTime;
                return hold;
            }
            catch (Exception e) { RailGimbal.Fail("stow wait", e); Stop(); return false; }
        }

        // the game's own gun lead time (drag-aware, used by its gun sights); kept in its own method so a game version without it only fails here
        [MethodImpl(MethodImplOptions.NoInlining)]
        static float GameLeadTime(Unit target, GameObject from, Rigidbody own, float speed, float drag) => TargetCalc.TargetLeadTime(target, from, own, speed, drag, 4);

        void LateUpdate()
        {
            if (broken) return;
            if (pod == null || pod.gun == null || pod.aircraft == null) { if (pod != null) RailGimbal.Forget(pod.gun); Destroy(this); return; }
            try
            {
                var ac = pod.aircraft;
                bool aiming = false;
                float wantE = 0f, wantT = 0f;
                Unit tgt = null;
                float rawE = 0f, rawT = 0f;
                if (RailGimbal.On && ac.LocalSim && pod.Out && pod.Wanting)
                {
                    tgt = RailTrackDriver.FirstTarget(ac);
                    if (tgt != null)
                    {
                        Vector3 rel = tgt.GlobalPosition() - muzzle.position.ToGlobalPosition();
                        Vector3 vT = tgt.rb != null ? tgt.rb.velocity : Vector3.zero, vO = ac.rb != null ? ac.rb.velocity : Vector3.zero, rv = vT - vO;
                        var info = pod.gun.info;
                        float speed = info != null ? info.muzzleVelocity : 0f;
                        float t;
                        try { t = GameLeadTime(tgt, muzzle.gameObject, ac.rb, speed, info != null ? info.dragCoef : 0f); }
                        catch (Exception) { t = RailGimbalRules.LeadTime(rel.x, rel.y, rel.z, rv.x, rv.y, rv.z, speed, 4, maxLeadT); }
                        if (float.IsNaN(t) || t < 0f) t = RailGimbalRules.LeadTime(rel.x, rel.y, rel.z, rv.x, rv.y, rv.z, speed, 4, maxLeadT);
                        RailGimbalRules.LeadPoint(rel.x, rel.y, rel.z, rv.x, rv.y, rv.z, Mathf.Min(t, maxLeadT), out var ax, out var ay, out var az);
                        // into the rails' rest frame: the pod holder's axes turned by the rails' base rotation (the bore is the rails' +z at rest)
                        pod.BasePose(rails, out _, out var baseRot);
                        Vector3 local = Quaternion.Inverse(baseRot) * rails.parent.InverseTransformDirection(new Vector3(ax, ay, az));
                        RailGimbalRules.Angles(local.x, local.y, local.z, out rawE, out rawT);
                        aiming = true;
                    }
                }
                state = RailGimbalRules.Clamp(aiming, rawE, rawT, cfg, out wantE, out wantT);
                aimTarget = state == GimbalState.Aim ? tgt : null;
                float dt = Time.deltaTime;
                elev = RailGimbalRules.SlewStep(elev, wantE, cfg.slewDegS, dt);
                trav = RailGimbalRules.SlewStep(trav, wantT, cfg.slewDegS, dt);
                bool off = RailGimbalRules.Centred(elev, trav);
                if (off) { elev = 0f; trav = 0f; }
                if (!off || !wasOff) Apply(elev, trav);                                    // centred and already put back: the pod driver's pose stands untouched
                wasOff = off;
            }
            catch (Exception e) { RailGimbal.Fail("aim", e); Stop(); }
        }

        // the pod driver's pose of the rails with the gimbal turn on top (traverse about the king axis, elevation about the trunnions the fork carries)
        void Apply(float e, float t)
        {
            pod.BasePose(rails, out var basePos, out var baseRot);
            Vector3 E = breech.localPosition + breech.localRotation * new Vector3(piv.ex, piv.ey, piv.ez);
            Vector3 T = breech.localPosition + breech.localRotation * new Vector3(piv.tx, piv.ty, piv.tz);
            Quaternion rx = Quaternion.AngleAxis(-e, Vector3.right);                      // Unity: +x turns +z down, so muzzle up is a negative angle
            Quaternion ry = Quaternion.AngleAxis(t, Vector3.up);                          // +y turns +z to the right
            rails.localPosition = T + ry * (E + rx * (basePos - E) - T);
            rails.localRotation = ry * rx * baseRot;
        }

        // after a failure: the rails back on the pod driver's pose, the gimbal off for this mount (rails straight ahead from now on)
        void Stop()
        {
            broken = true; state = GimbalState.Off; aimTarget = null;
            try { if (pod != null && rails != null) { elev = trav = 0f; Apply(0f, 0f); } } catch (Exception) { }
        }

        void OnDestroy() { if (pod != null) { RailGimbal.Forget(pod.gun); if (pod.gimbal == this) pod.gimbal = null; } }
    }
}
#endif
