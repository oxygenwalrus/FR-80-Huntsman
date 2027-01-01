using System;
using System.Collections.Generic;
using System.Globalization;
using System.Reflection;
using HarmonyLib;
using UnityEngine;

namespace NukeOps.NX
{
    // Retract-compression for taller landing gear (Huntsmen +20 cm): the legs deploy longer for ground clearance and
    // compress early in the fold back to the original stowed length so they fit the existing wells and doors unchanged.
    // Driven by optional root marker children: GEARSHRINK.<gearHingeName>.<shrinkMeters>.<foldEnd>
    // (for example GEARSHRINK.GEAR_Main_L_Hinge.0.2078.0.30). No marker (nx, taipan, older Huntsmen builds) = no-op.
    // Cosmetic & local: runs only when foldAmount > 0 so ground suspension physics at foldAmount == 0 are untouched.
    public sealed class GearRetractShrink : MonoBehaviour
    {
        static FieldInfo fFold, fBumpStop, fUnsprung, fTravel, fWheelR, fCompression, fJoints;
        static MethodInfo mUpdateMoving, mJointUpdate;
        static AccessTools.FieldRef<LandingGear, float> foldOf, compressionOf;
        static bool reflected;

        sealed class Entry
        {
            public LandingGear gear;
            public Transform bumpStop;
            public Transform unsprung;
            public float travel;
            public float wheelRadius;
            public float shrinkMeters;
            public float foldEnd;
            public float lastShrink = -1f;
        }

        readonly List<Entry> entries = new List<Entry>();

        static void EnsureReflection()
        {
            if (reflected) return;
            reflected = true;
            var t = typeof(LandingGear);
            const BindingFlags F = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;
            fFold = t.GetField("foldAmount", F);
            fBumpStop = t.GetField("bumpStop", F);
            fUnsprung = t.GetField("unsprung", F);
            fTravel = t.GetField("suspensionTravel", F);
            fWheelR = t.GetField("wheelRadius", F);
            fCompression = t.GetField("compressionDistance", F);
            fJoints = t.GetField("joints", F);
            mUpdateMoving = t.GetMethod("UpdateMovingParts", F);
            var ikType = t.GetNestedType("IKJoint", F);
            if (ikType != null) mJointUpdate = ikType.GetMethod("Update", F);
            if (fFold != null) foldOf = AccessTools.FieldRefAccess<LandingGear, float>(fFold);
            if (fCompression != null) compressionOf = AccessTools.FieldRefAccess<LandingGear, float>(fCompression);
        }

        internal static void Attach(Component owner)
        {
            var ac = owner as Aircraft;
            if (ac == null || !NxOwn.Is(ac) || ac.GetComponent<GearRetractShrink>() != null) return;
            List<string[]> marks = null;
            for (int i = 0; i < ac.transform.childCount; i++)
            {
                var n = ac.transform.GetChild(i).name;
                if (!n.StartsWith("GEARSHRINK.", StringComparison.Ordinal)) continue;
                var p = n.Split('.');
                if (p.Length != 4)
                {
                    Plugin.Log.LogWarning($"Gear retract shrink: marker '{n}' is not GEARSHRINK.<hinge>.<shrinkM>.<foldEnd>");
                    continue;
                }
                (marks ?? (marks = new List<string[]>())).Add(p);
            }
            if (marks == null) return;

            EnsureReflection();
            if (fFold == null || fBumpStop == null || fUnsprung == null || fTravel == null || fWheelR == null)
            {
                Plugin.Log.LogWarning("Gear retract shrink: LandingGear reflection fields missing; skipping");
                return;
            }

            var scan = NxOwn.Scan(ac);
            var comp = ac.gameObject.AddComponent<GearRetractShrink>();
            foreach (var m in marks)
            {
                if (!float.TryParse(m[2], NumberStyles.Float, CultureInfo.InvariantCulture, out float shrinkM) || shrinkM <= 0f)
                {
                    Plugin.Log.LogWarning($"Gear retract shrink: bad shrink value in '{string.Join(".", m)}'");
                    continue;
                }
                if (!float.TryParse(m[3], NumberStyles.Float, CultureInfo.InvariantCulture, out float foldEnd))
                    foldEnd = 0.30f;

                Transform ht = null;
                foreach (var tr in scan) { if (tr.name == m[1]) { ht = tr; break; } }
                var gear = ht != null ? ht.GetComponent<LandingGear>() : null;
                if (gear == null)
                {
                    Plugin.Log.LogWarning($"Gear retract shrink: LandingGear '{m[1]}' not found on {ac.name}");
                    continue;
                }
                var bs = fBumpStop.GetValue(gear) as GameObject;
                var us = fUnsprung.GetValue(gear) as GameObject;
                if (bs == null || us == null)
                {
                    Plugin.Log.LogWarning($"Gear retract shrink: bumpStop/unsprung missing on '{m[1]}'");
                    continue;
                }
                comp.entries.Add(new Entry
                {
                    gear = gear,
                    bumpStop = bs.transform,
                    unsprung = us.transform,
                    travel = (float)fTravel.GetValue(gear),
                    wheelRadius = (float)fWheelR.GetValue(gear),
                    shrinkMeters = shrinkM,
                    foldEnd = foldEnd
                });
            }
            Plugin.Log.LogInfo($"Gear retract shrink on {ac.name}: {comp.entries.Count} leg(s) configured");
        }

        void LateUpdate()
        {
            for (int i = 0; i < entries.Count; i++)
            {
                var e = entries[i];
                if (e.gear == null || e.bumpStop == null || e.unsprung == null) continue;
                float f = foldOf(e.gear);
                float t = e.foldEnd <= 0f ? (f > 0f ? 1f : 0f) : Mathf.Clamp01(f / e.foldEnd);
                float shrink = e.shrinkMeters * t;
                if (shrink <= 0.0001f)
                {
                    e.lastShrink = 0f;
                    continue;
                }
                float comp = compressionOf != null ? compressionOf(e.gear) : 0f;
                float dist = e.travel - e.wheelRadius - Mathf.Max(comp, shrink);
                e.unsprung.position = e.bumpStop.position - e.unsprung.up * dist;

                if (Mathf.Abs(shrink - e.lastShrink) > 0.0001f)
                {
                    e.lastShrink = shrink;
                    if (fJoints != null && mJointUpdate != null)
                    {
                        var joints = fJoints.GetValue(e.gear) as Array;
                        if (joints != null)
                        {
                            for (int j = 0; j < joints.Length; j++)
                            {
                                var jj = joints.GetValue(j);
                                if (jj != null) mJointUpdate.Invoke(jj, null);
                            }
                        }
                    }
                    if (mUpdateMoving != null) mUpdateMoving.Invoke(e.gear, null);
                }
            }
        }
    }

    static class GearRetractShrinkPatch
    {
        internal static void Apply(Harmony harmony)
        {
            var aircraft = global::NukeOps.NX.GameTypes.Named("Aircraft");
            var awake = aircraft != null ? AccessTools.Method(aircraft, "Awake") : null;
            if (awake == null) { Plugin.Log.LogError("Gear retract shrink: Aircraft.Awake not found"); return; }
            harmony.Patch(awake, postfix: new HarmonyMethod(typeof(GearRetractShrinkPatch), nameof(AfterAwake)));
        }

        static void AfterAwake(object __instance)
        {
            try { GearRetractShrink.Attach(__instance as Component); }
            catch (Exception e) { Plugin.Log.LogError("Gear retract shrink attach failed: " + e); }
        }
    }
}
