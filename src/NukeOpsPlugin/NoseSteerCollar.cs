using System;
using HarmonyLib;
using UnityEngine;

namespace NukeOps.NX
{
    // Nose-gear steering collar (Huntsmen, flight 0.4.61: "the nose gear linkage ... was disconnected"). The game steers the nose by writing GEAR_Nose_Unsprung's
    // localEulerAngles = (0, steer, 0) (about the leg axis: the builder tilts the frames so that axis runs hinge -> axle) and re-solves the torque links' IKJoint only
    // in the physics steps where the compression changed. The upper torque links used to ride the strut, which does not steer, so the lower half turned away from
    // them with the wheel and the pair came apart at the knee. On a real nose leg the upper links sit on a steering collar that turns with the wheel but does not
    // slide: the generator (tools/parts/library/landing_gear.py, torque_nose.steer_collar) now puts them on GEAR_Nose_SteerCollar (a ring round the barrel at the
    // gland, origin on the leg axis), and this copies the unsprung's steering turn onto it every frame: same angle, same axis line, no compression.
    // Kinematics and the "linkage" gate model the same body ('collar' in tools/parts/gear_linkage.py). Cosmetic and local: no physics, nothing networked.
    public sealed class NoseSteerCollar : MonoBehaviour
    {
        Transform collar, unsprung, frame;    // frame = the unsprung's parent: the space the game writes the steering in
        Quaternion unsprungRest = Quaternion.identity, collarRest = Quaternion.identity;
        Vector3 axisPoint, collarRestPos;

        internal static void Attach(Component owner)
        {
            var ac = owner as Aircraft;
            if (ac == null || !NxOwn.Is(ac) || ac.GetComponent<NoseSteerCollar>() != null) return;
            Transform collar = null, unsprung = null;
            foreach (var t in NxOwn.Scan(ac))
            {
                if (t.name == "GEAR_Nose_SteerCollar") collar = t;
                else if (t.name == "GEAR_Nose_Unsprung") unsprung = t;
            }
            if (collar == null) return;                                     // an aircraft without the collar (nx, Taipan, older Huntsmen builds): unchanged
            if (unsprung == null || unsprung.parent == null) { Plugin.Log.LogWarning("Nose steer collar: GEAR_Nose_SteerCollar found but GEAR_Nose_Unsprung (or its parent) is missing; the collar stays still"); return; }
            var c = ac.gameObject.AddComponent<NoseSteerCollar>();
            c.collar = collar; c.unsprung = unsprung; c.frame = unsprung.parent;
            // rest pose, in the frame's space (spawned with the gear down and centred: the prefab pose)
            c.unsprungRest = unsprung.localRotation;
            c.axisPoint = unsprung.localPosition;                           // on the steering axis; compression slides the unsprung along that same axis
            c.collarRest = Quaternion.Inverse(c.frame.rotation) * collar.rotation;
            c.collarRestPos = c.frame.InverseTransformPoint(collar.position);
            Plugin.Log.LogInfo($"Nose steer collar on {ac.name}: {collar.name} follows {unsprung.name}'s steering (frame {c.frame.name})");
        }

        void LateUpdate()
        {
            if (collar == null || unsprung == null || frame == null) return;
            var turn = unsprung.localRotation * Quaternion.Inverse(unsprungRest);     // the steering turn since rest, in the frame's space
            collar.rotation = frame.rotation * (turn * collarRest);
            collar.position = frame.TransformPoint(axisPoint + turn * (collarRestPos - axisPoint));
        }
    }

    static class NoseSteerCollarPatch
    {
        internal static void Apply(Harmony harmony)
        {
            var aircraft = global::NukeOps.NX.GameTypes.Named("Aircraft");
            var awake = aircraft != null ? AccessTools.Method(aircraft, "Awake") : null;
            if (awake == null) { Plugin.Log.LogError("Nose steer collar: Aircraft.Awake not found; the collar stays still"); return; }
            harmony.Patch(awake, postfix: new HarmonyMethod(typeof(NoseSteerCollarPatch), nameof(AfterAwake)));
        }

        static void AfterAwake(object __instance)
        {
            try { NoseSteerCollar.Attach(__instance as Component); }
            catch (Exception e) { Plugin.Log.LogError("Nose steer collar attach failed: " + e); }
        }
    }
}
