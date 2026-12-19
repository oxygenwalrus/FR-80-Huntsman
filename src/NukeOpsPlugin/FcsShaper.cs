using System;
using System.Collections.Generic;
using System.Globalization;
using System.Reflection;
using System.Runtime.CompilerServices;
using HarmonyLib;
using UnityEngine;

namespace NukeOps.NX
{
    // Huntsmen flight-control shaper around the game's own filter, version 2 (flight studies tools/output/flight_huntsmen/band/ and band2/, 2026-11-12).
    // Patched method: ControlsFilter.Filter (the one Aircraft.FilterInputs calls every physics step, with the stability-assist switch). If the
    // aircraft's filter is a subclass that overrides Filter, that override is patched too when the aircraft spawns (the log line names the method).
    // The prefab serializes ControlsFilter.minSpeed = minAlt = 0: the stock filter runs at every speed and on the ground. Game sign: pitch + = push.
    //   prefix (before the stock filter), above minSpeed, with OR without stability assist (the protections do not follow the switch):
    //     1. push scale     a push x pushScale (the stock filter has one g limit for both signs)
    //     2. onset          the command moves toward the stick at most onsetPerSec per second
    //     3. g limits       nz = (Aircraft.accel + up) . aircraft up, predicted gPredict s ahead; a pull cap and a push cap (stick units) shut at
    //                       gGain / s per unit of relative excess over nPos / under nNeg and reopen at gOpen (0 = gGain); the command is clamped to them
    //     4. roll at high g raw roll x clamp(1 - rollGain x excess, rollMin, 1) above rollG (push side from rollG x nNeg / nPos)
    //     5. alpha limit    alpha predicted alphaPredict s ahead: a pull fades out over alphaBand below alphaMax (alphaMaxOff with assist off), a push
    //                       of alphaPush per band of excess above it (deep-stall recovery); mirrored at alphaMin
    //   postfix (after it):
    //     6. feedforward    (assist on, filter ran) output += shaped x ffGain x the filter's remap factor x clamp(dynamic-pressure ratio, ffLow, 1)
    //     7. ground limit   below groundAlt radar altitude: attitude limit groundPitchMax, raised groundSlope deg per m of height while climbing
    //                       (blended over the first 2 m/s of climb: lift-off releases it without a switch); attitude predicted groundPredict s ahead
    //                       plus the time to touchdown when descending (at most 1 s); a nose-up output fades over groundPitchBand before the limit,
    //                       a push of 1 per band beyond it (below groundPushAlt or while descending). Tail strike: aft cowl 14.0 deg static.
    //     8. pitch throw    (filter ran) output x lerp(1, pitchHiQ, q / corner q - 1): surface throws sized for the low-speed trim, the loop gain above
    //                       the corner speed brought back (pitchHiQ 0 = off); a push output x pushThrow (0 = off),
    //                       back to x 1 over the alpha band below the alpha limit (the limiter's push keeps its full authority)
    //   the shaper never writes Turbojet.thrustVectoring (Huntsmen: no thrust vectoring in any axis, DEC-0158 / DEC-0214); it logs the built values once.
    //   hand-over: should the filter ever be skipped (minSpeed / minAlt above 0 on another prefab), the stock integrator restarts from the last output.
    // Same law in the offline sim: tools/nx_sim/closedloop.py FcsShaper / shape_inputs / ground_limit / FBW.step (mirror; keep identical).
    // Per aircraft: the builder's `fcs` tuning block becomes an FCSCFG_ marker under the aircraft root (one letter per value, see Parse). No marker
    // (nx, vanilla) = nothing patched does anything. Fail-open: any exception switches the shaper off for that aircraft (stock filter) and logs once.
    // It runs wherever the game runs the filter (the owner's client, the host for AI pilots).
    public sealed class FcsShaper : MonoBehaviour
    {
        // the numbers and the running state live in PluginRules.cs (FcsParams / FcsState / FcsLaw: pure, tested against the offline mirror); this component reads the game and calls the law
        internal readonly FcsParams P = new FcsParams();
        internal readonly FcsState S = new FcsState();
#if NXF_ARGUS
        internal ArgusHandling Handling;
#endif
        bool filterRanPrev = true;
        float cornerSpeed = -1f;
        float lastPre = -1f, lastPost = -1f;    // Time.fixedTime of the last prefix / postfix pass (one each per step)
        internal bool failed;
        Aircraft aircraft;

        static readonly ConditionalWeakTable<ControlsFilter, FcsShaper> byControls = new ConditionalWeakTable<ControlsFilter, FcsShaper>();
        static readonly AccessTools.FieldRef<Turbojet, Vector3> tvField = SafeRef<Turbojet, Vector3>("thrustVectoring");
        static readonly AccessTools.FieldRef<ControlsFilter, float> cfMinSpeed = SafeRef<ControlsFilter, float>("minSpeed");
        static readonly AccessTools.FieldRef<ControlsFilter, float> cfMinAlt = SafeRef<ControlsFilter, float>("minAlt");
        static readonly AccessTools.FieldRef<ControlsFilter.FlyByWire, float> fbwAdjuster = SafeRef<ControlsFilter.FlyByWire, float>("pitchAdjuster");
        static readonly AccessTools.FieldRef<ControlsFilter.FlyByWire, float> fbwI = SafeRef<ControlsFilter.FlyByWire, float>("i");
        static readonly AccessTools.FieldRef<ControlsFilter.FlyByWire, float> fbwPPrev = SafeRef<ControlsFilter.FlyByWire, float>("pPrev");

        static AccessTools.FieldRef<T, F> SafeRef<T, F>(string name)
        {
            try { return AccessTools.FieldRefAccess<T, F>(name); }
            catch (Exception e) { Plugin.Log?.LogWarning($"FCS shaper: field {typeof(T).Name}.{name} not found ({e.Message})"); return null; }
        }

        internal static void Attach(Component owner)
        {
            var ac = owner as Aircraft;
            if (ac == null || !NxOwn.Is(ac) || ac.GetComponent<FcsShaper>() != null) return;
            string cfg = null;
            foreach (var t in NxOwn.Scan(ac))
                if (t.name.StartsWith("FCSCFG_", StringComparison.Ordinal)) { cfg = t.name; break; }
            if (cfg == null) return;                                         // not an aircraft with the shaper (nx, vanilla)
            var s = ac.gameObject.AddComponent<FcsShaper>();
            s.aircraft = ac;
            if (!s.P.Parse(cfg)) { Destroy(s); Plugin.Log.LogWarning($"FCS shaper on {ac.name}: marker {cfg} not readable; stock filter"); return; }
#if NXF_ARGUS
            s.Handling = new ArgusHandling(cfg);
#endif
            var jets = ac.GetComponentsInChildren<Turbojet>(true);
            float tvSum = 0f;                                                // read only: the built nozzles (the bundle gate requires 0 for the Huntsmen)
            foreach (var j in jets) if (tvField != null) { var v = tvField(j); tvSum += Mathf.Abs(v.x) + Mathf.Abs(v.y) + Mathf.Abs(v.z); }
            var cf = ac.GetControlsFilter();
#if NXF_ARGUS
            // The game can reparent physics components after Awake. Keep the known owner.
            if (cf != null) { byControls.Remove(cf); byControls.Add(cf,s); }
#endif
            string path = FcsShaperPatch.EnsurePatched(cf);
            Plugin.Log.LogInfo($"FCS shaper on {ac.name}: {path}, ground limit {(s.P.groundPitchMax > 0f ? "live" : "off")}, assist-independent protections on " +
                $"(push x{s.P.pushScale}, onset {s.P.onsetPerSec}/s, g {s.P.nNeg}..{s.P.nPos}, alpha {s.P.alphaMin}..{s.P.alphaMax} / off {s.P.alphaMaxOff}, feedforward {s.P.ffGain}, " +
                $"ground {s.P.groundPitchMax} deg +{s.P.groundSlope}/m below {s.P.groundAlt} m, thrust vectoring as built {(tvField != null ? tvSum.ToString("0.##", CultureInfo.InvariantCulture) : "?")} deg (sum of |pitch|+|yaw|+|roll| on {jets.Length} engines; not written by the shaper); filter gates {(cf != null && cfMinSpeed != null ? cfMinSpeed(cf) : -1f)} m/s {(cf != null && cfMinAlt != null ? cfMinAlt(cf) : -1f)} m)");
        }

        static FcsShaper For(ControlsFilter cf)
        {
            if (byControls.TryGetValue(cf, out var s)) return s;
            var ac = cf != null ? cf.GetComponentInParent<Aircraft>() : null;
            s = ac != null ? ac.GetComponent<FcsShaper>() : null;
            byControls.Add(cf, s);
            return s;
        }

        bool FilterRuns(ControlsFilter cf)
        {
            float ms = cfMinSpeed != null ? cfMinSpeed(cf) : 25f, ma = cfMinAlt != null ? cfMinAlt(cf) : 1f;
            return !(aircraft.speed < ms) && !(aircraft.radarAlt < ma);
        }

        Vector3 raw056, shaped056;
        float nextSample056;
        bool assist056;
        void Before(ControlsFilter cf, ControlInputs inputs, bool flightAssist)
        {
            var ac = aircraft;
            float dt = Time.fixedDeltaTime;
            raw056 = new Vector3(inputs.pitch, inputs.roll, inputs.yaw);
            assist056 = flightAssist;
            bool assist = flightAssist || ac.IsAutoHoverEnabled();                  // FlyByWire.Filter does the same
            bool runs = FilterRuns(cf);
            var fbw = cf.GetFlyByWire();
            if (runs && !filterRanPrev && fbw != null && fbwAdjuster != null)          // hand-over after a skipped stretch: no stale integrator
            {
                fbwAdjuster(fbw) = Mathf.Clamp(S.lastOut, -1f, 1f);
                if (fbwI != null) fbwI(fbw) = 0f;
                if (fbwPPrev != null) fbwPPrev(fbw) = 0f;
            }
            filterRanPrev = runs;
            Vector3 v = Quaternion.Inverse(ac.transform.rotation) * ac.rb.velocity;
            float alpha = -Mathf.Atan2(v.y, v.z) * Mathf.Rad2Deg;                   // + when the velocity is below the nose (sim: atan2(-v.y, v.z))
            float n = Vector3.Dot(ac.accel + Vector3.up, ac.transform.up);            // normal load factor (Aircraft.accel is in g; the game's GLimiter reads it so)
            float pitch = inputs.pitch, roll = inputs.roll;
#if NXF_ARGUS
            Handling.Sample(ac);
            float yaw = inputs.yaw;
            Handling.Shape(P, ac.speed, ac.radarAlt, alpha, n, assist, dt, ref pitch, ref roll, ref yaw);
            inputs.yaw = yaw;
#endif
            FcsLaw.Before(P, S, ac.speed, alpha, n, dt, assist, ref pitch, ref roll);   // items 1-5 (PluginRules.cs)
#if NXF_ARGUS
            Handling.ScheduleLift(pitch);
            if (Handling.Slide > 0 && alpha > 72)
                pitch = Mathf.Max(pitch, Mathf.InverseLerp(72, 79, alpha));
#endif
            inputs.pitch = pitch; inputs.roll = roll;
            shaped056 = new Vector3(pitch, roll, inputs.yaw);
        }

        void After(ControlsFilter cf, ControlInputs inputs)
        {
            var ac = aircraft;
            float dt = Time.fixedDeltaTime;
            var fbw = cf.GetFlyByWire();
            bool ran = fbw != null && FilterRuns(cf);
            if (ran && cornerSpeed <= 0f) cornerSpeed = fbw.GetParameters().Item2[2];     // FlyByWire.cornerSpeed (GetParameters slot 2)
            float num2 = cornerSpeed > 0f ? ac.speed * ac.speed * ac.airDensity / Mathf.Max(cornerSpeed * cornerSpeed * 1.225f, 1f) : 0f;
#if NXF_ARGUS
            Handling.Corner = cornerSpeed * Mathf.Sqrt(1.225f / Mathf.Max(.01f, ac.airDensity));
#endif
            bool ff = S.active && P.ffGain > 0f && ran && fbw.Enabled;
            float remap = ff ? fbw.GetRemapFactor() : 0f;
            float theta = Mathf.Asin(Mathf.Clamp(ac.transform.forward.y, -1f, 1f)) * Mathf.Rad2Deg;
            float radar = ac.radarAlt;
            float vy = P.groundPitchMax > 0f && radar < P.groundAlt ? ac.rb.velocity.y : 0f;
            float pitch = inputs.pitch;
#if NXF_ARGUS
            // Give the shaped recovery command priority when leaving a slide.
            if (Handling.Slide > 0 && S.shaped > pitch)
                pitch = Mathf.Lerp(pitch, S.shaped, Handling.Slide * Mathf.InverseLerp(12, 30, Handling.Alpha));
            // Arrest the pitch-down overshoot at the end of a fast recovery.
            if (Handling.Slide > 0 && S.aDot < -15 && Handling.Alpha < 28)
                pitch = Mathf.Clamp(pitch - .65f * Handling.RecoveryDamping(S.aDot), -1, 1);
            // Relax stock pitch damping before applying the ground and throw protections.
            if (S.active && ran && radar > 10 && Handling.DampingLoss > 0)
                pitch = Mathf.Lerp(pitch, S.shaped, Handling.DampingLoss);
#endif
            FcsLaw.After(P, S, ref pitch, ran, ff, remap, num2, radar, theta, vy, dt);      // items 6-8 (PluginRules.cs)
            inputs.pitch = pitch;
            if (Time.fixedTime >= nextSample056)
            {
                nextSample056 = Time.fixedTime + .1f;
                Systems056.Flight(ac, assist056, raw056, shaped056, new Vector3(inputs.pitch, inputs.roll, inputs.yaw));
            }
        }

        internal static void Prefix(ControlsFilter cf, ControlInputs inputs, bool flightAssist)
        {
            FcsShaper s = null;
            try
            {
                s = For(cf);
                if (s == null || s.failed || s.aircraft == null || s.lastPre == Time.fixedTime) return;
                s.lastPre = Time.fixedTime;
                s.Before(cf, inputs, flightAssist);
            }
            catch (Exception e) { Fail(s, e); }
        }

        internal static void Postfix(ControlsFilter cf, ControlInputs inputs)
        {
            FcsShaper s = null;
            try
            {
                if (!byControls.TryGetValue(cf, out s) || s == null || s.failed || s.aircraft == null || s.lastPost == Time.fixedTime) return;
                s.lastPost = Time.fixedTime;
                s.After(cf, inputs);
            }
            catch (Exception e) { Fail(s, e); }
        }

        static void Fail(FcsShaper s, Exception e)
        {
            if (s != null) { s.failed = true; s.S.active = false; }
            Plugin.Log.LogError("FCS shaper off (stock filter from now on): " + e);
        }
    }

    static class FcsShaperPatch
    {
        static Harmony harmony;
        static readonly HashSet<MethodBase> patched = new HashSet<MethodBase>();
        static readonly Type[] sig = { typeof(ControlInputs), typeof(Vector3), typeof(Rigidbody), typeof(float), typeof(bool) };

        internal static void Apply(Harmony h)
        {
            harmony = h;
            try
            {
                var awake = AccessTools.Method(typeof(Aircraft), "Awake");
                if (awake == null) { Plugin.Log.LogError("FCS shaper: Aircraft.Awake not found; stock filter"); return; }
                harmony.Patch(awake, postfix: new HarmonyMethod(typeof(FcsShaperPatch), nameof(AfterAwake)));
                var outer = AccessTools.Method(typeof(ControlsFilter), "Filter", sig);
                if (outer == null) Plugin.Log.LogError("FCS shaper: ControlsFilter.Filter not found; stock filter");
                else PatchMethod(outer);
            }
            catch (Exception e) { Plugin.Log.LogError("FCS shaper patch failed; stock filter: " + e); }
        }

        static void PatchMethod(MethodBase m)
        {
            if (m == null || patched.Contains(m)) return;
            harmony.Patch(m, prefix: new HarmonyMethod(typeof(FcsShaperPatch), nameof(BeforeFilter)), postfix: new HarmonyMethod(typeof(FcsShaperPatch), nameof(AfterFilter)));
            patched.Add(m);
        }

        // The method this aircraft's filter really runs: the class's own Filter override if it has one (patched now), else the base one.
        internal static string EnsurePatched(ControlsFilter cf)
        {
            if (cf == null) return "no ControlsFilter (nothing patched for it)";
            var m = cf.GetType().GetMethod("Filter", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic, null, sig, null);
            if (m == null) return cf.GetType().Name + ".Filter not found";
            try { PatchMethod(m); }
            catch (Exception e) { Plugin.Log.LogError("FCS shaper: could not patch " + m.DeclaringType.Name + ".Filter: " + e.Message); return "UNPATCHED " + m.DeclaringType.Name + ".Filter"; }
            return m.DeclaringType.Name + "." + m.Name;
        }

        static void AfterAwake(object __instance)
        {
            try { FcsShaper.Attach(__instance as Component); }
            catch (Exception e) { Plugin.Log.LogError("FCS shaper attach failed: " + e); }
        }

        // A subclass override that calls base.Filter runs both patches: FcsShaper keeps one prefix and one postfix per physics step.
        static void BeforeFilter(ControlsFilter __instance, ControlInputs inputs, bool flightAssist)
        {
            FcsShaper.Prefix(__instance, inputs, flightAssist);
        }

        static void AfterFilter(ControlsFilter __instance, ControlInputs inputs)
        {
            FcsShaper.Postfix(__instance, inputs);
        }
    }
}
