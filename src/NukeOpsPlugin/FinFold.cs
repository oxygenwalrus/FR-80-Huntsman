using System;
using System.Globalization;
using HarmonyLib;
using UnityEngine;

namespace NukeOps.NX
{
    // Huntsmen folding tails (spec: 01_SPECIFICATION/aircraft/huntsmen map "fins" -> gaps.json fins_left.fold, amalgam record "Folding fins", modelled on the Alkyon).
    // The builder leaves FIN_Fold_<side> (the hinge, rest pose = folded flat in the pod top) with FIN_Rudder_<side> (the whole fin, a ControlSurface for yaw) below it.
    // What the Alkyon does and the spec copies: the fins stand up (105 deg) below Mach 0.88 and lie folded flat above Mach 0.90, 30 deg/s, and the rudders are locked
    // while the fins are not fully up. The game does this on the Alkyon with SwingWingController (speed / speed of sound -> customAxis1 -> rotator + SetLocked);
    // that component moves AeroParts on hinge joints, which the fin (a mesh below the engine-aft part) is not, so this is the same law on the transform only:
    //   input   = InverseLerp(foldMach, foldedMach, aircraft.speed / LevelInfo.GetSpeedOfSound(altitude))   (1 = folded)
    //   angle   = MoveTowards(angle, (1 - input) * deployDeg, degPerS * dt)
    //   locks   = ControlSurface.SetLocked(angle < deployDeg) on the fin rudders (and, when lockAero is set, on the hidden AFT_Rudder yaw surfaces of the same parts).
    // Per-client, visual + control lock only; no networking (every client has the aircraft's speed). Tuning arrives in a FINCFG_ marker under the aircraft root:
    //   FINCFG_a<deployDeg>_m<foldMach>_f<foldedMach>_s<degPerS>_L<signL>_R<signR>_l<lockAero 0|1>   (the builder's `fins` tuning block; defaults are the spec's numbers).
    // sign = +1/-1: the turn of FIN_Fold about its local X that stands the fin up, found by the builder from the model's own geometry.
    public sealed class FinFold : MonoBehaviour
    {
        float deployDeg = 105f, foldMach = 0.88f, foldedMach = 0.90f, degPerS = 30f;
        bool lockAero = true;
        Aircraft aircraft;
        Transform[] hinge;
        Quaternion[] rest;
        float[] sign = { 1f, -1f };
        ControlSurface[] finRudders;       // FIN_Rudder_<side>
        ControlSurface[] aeroRudders;      // the hidden AFT_Rudder_<side> yaw surfaces on the same engine-aft parts (may be null entries)
        float angle = -1f;                 // 0 = folded, deployDeg = standing; -1 = not started (first frame snaps to the target, no visible unfold at spawn)
        bool locked;
        internal bool RuddersLocked => locked;         // SplitFlap: the fins cannot steer (not fully up)

        internal static void Attach(Component owner)
        {
            var ac = owner as Aircraft;
            if (ac == null || !NxOwn.Is(ac) || ac.GetComponent<FinFold>() != null) return;
            Transform l = null, r = null, rl = null, rr = null, al = null, ar = null; string cfg = null;
            foreach (var t in NxOwn.Scan(ac))
            {
                switch (t.name)
                {
                    case "FIN_Fold_L": l = t; break;
                    case "FIN_Fold_R": r = t; break;
                    case "FIN_Rudder_L": rl = t; break;
                    case "FIN_Rudder_R": rr = t; break;
                    case "AFT_Rudder_L": al = t; break;
                    case "AFT_Rudder_R": ar = t; break;
                    default: if (t.name.StartsWith("FINCFG_", StringComparison.Ordinal)) cfg = t.name; break;
                }
            }
            if (l == null || r == null) return;                            // not an aircraft with folding fins (nx)
            var f = ac.gameObject.AddComponent<FinFold>();
            f.aircraft = ac;
            if (cfg != null) f.Parse(cfg);
            f.hinge = new[] { l, r };
            f.rest = new[] { l.localRotation, r.localRotation };
            var surfaces = ac.GetComponentsInChildren<ControlSurface>(true);       // once, with the field: not once per fin (audit 2.3)
            var meshField = AccessTools.Field(typeof(ControlSurface), "visibleMesh");
            f.finRudders = new[] { FindSurface(surfaces, meshField, rl), FindSurface(surfaces, meshField, rr) };
            f.aeroRudders = new[] { FindSurface(surfaces, meshField, al), FindSurface(surfaces, meshField, ar) };
            Plugin.Log.LogInfo($"Fin fold on {ac.name}: {f.deployDeg} deg, Mach {f.foldMach}-{f.foldedMach}, {f.degPerS} deg/s, signs {f.sign[0]}/{f.sign[1]}, fin rudders {(f.finRudders[0] != null ? 1 : 0) + (f.finRudders[1] != null ? 1 : 0)}, aero rudders {(f.aeroRudders[0] != null ? 1 : 0) + (f.aeroRudders[1] != null ? 1 : 0)} (lock {f.lockAero})");
        }

        // the ControlSurface whose visibleMesh is this transform (it sits on the transform itself for the fin rudders, on the engine-aft part for the AFT_Rudder frames)
        static ControlSurface FindSurface(ControlSurface[] surfaces, System.Reflection.FieldInfo field, Transform visible)
        {
            if (visible == null) return null;
            foreach (var cs in surfaces)
            {
                var go = field != null ? field.GetValue(cs) as GameObject : null;
                if (go != null && go.transform == visible) return cs;
            }
            return null;
        }

        void Parse(string name)
        {
            foreach (var part in name.Split('_'))
            {
                if (part.Length < 2) continue;
                if (!float.TryParse(part.Substring(1), NumberStyles.Float, CultureInfo.InvariantCulture, out var v)) continue;
                switch (part[0])
                {
                    case 'a': deployDeg = Mathf.Max(1f, v); break;
                    case 'm': foldMach = v; break;
                    case 'f': foldedMach = Mathf.Max(v, foldMach + 0.001f); break;
                    case 's': degPerS = Mathf.Max(0.1f, v); break;
                    case 'L': sign[0] = v < 0f ? -1f : 1f; break;
                    case 'R': sign[1] = v < 0f ? -1f : 1f; break;
                    case 'l': lockAero = v > 0.5f; break;
                }
            }
        }

        float Target()
        {
            float mach = 0f;
            try { mach = aircraft.speed / Mathf.Max(1f, LevelInfo.GetSpeedOfSound(aircraft.GlobalPosition().y)); } catch (Exception e) { Quiet.Note("Fin fold: speed of sound", e); }
            return (1f - Mathf.InverseLerp(foldMach, foldedMach, mach)) * deployDeg;   // standing below foldMach, flat above foldedMach
        }

        void SetLocked(bool on)
        {
            locked = on;
            foreach (var cs in finRudders) if (cs != null) cs.SetLocked(on);
            if (lockAero) foreach (var cs in aeroRudders) if (cs != null) cs.SetLocked(on);
        }

        void Update()
        {
            if (aircraft == null || hinge == null) return;
            float target = Target();
            if (angle < 0f) angle = target;
            else angle = Mathf.MoveTowards(angle, target, degPerS * Time.deltaTime);
            for (int i = 0; i < hinge.Length; i++)
                if (hinge[i] != null) hinge[i].localRotation = rest[i] * Quaternion.AngleAxis(sign[i] * angle, Vector3.right);
            bool wantLock = angle < deployDeg - 0.01f;                      // vanilla SwingWingController locks as soon as the rotator leaves its forward end
            if (wantLock != locked) SetLocked(wantLock);
        }
    }

    static class FinFoldPatch
    {
        internal static void Apply(Harmony harmony)
        {
            var aircraft = global::NukeOps.NX.GameTypes.Named("Aircraft");
            var awake = aircraft != null ? AccessTools.Method(aircraft, "Awake") : null;
            if (awake == null) { Plugin.Log.LogError("Fin fold: Aircraft.Awake not found; fins stay folded"); return; }
            harmony.Patch(awake, postfix: new HarmonyMethod(typeof(FinFoldPatch), nameof(AfterAwake)));
        }

        static void AfterAwake(object __instance)
        {
            try { FinFold.Attach(__instance as Component); }
            catch (Exception e) { Plugin.Log.LogError("Fin fold attach failed: " + e); }
        }
    }
}
