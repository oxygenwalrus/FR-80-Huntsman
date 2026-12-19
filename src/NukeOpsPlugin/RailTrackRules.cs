#if NXF_RAILGUN
using System;
using System.Globalization;

namespace NukeOps.NX
{
    // RAIL TRACK (brief R6, railgun stage 2; rounds design "THE LOCK", concept A "hold the gate"): the pure rules, no Unity types, so tools/tests/test_rail_track.py compiles
    // this file alone with a small harness and runs the cases. Every number comes from the aircraft's data (Data/nx_railgun_<airframe>.json `track` block and each round's
    // `lock` block -> builder marker RAILTRK_... -> TrackCfg); nothing is typed here.
    //   gate     : the selected target's off-nose angle <= gateDeg (a round that holds to arrival: gateFinalDeg in the last finalS seconds of its flight)
    //   solve    : time spent with the SAME target inside the gate; leaving the gate or a new target starts it again; full at solveS -> TRK (a shot now is tracked)
    //   a round  : HOLD (steers) while the gate is kept; COAST (no steering) while it is not; FREE after holdShare of the flight (no steering, the pilot may turn away);
    //              LOST when the target has been gone for lostAfterS (no steering, for good)
    //   steering : at most steerG x 9.81 m/s2 sideways: a turn of steerG g dt / speed radians per step
    //   fallback : anything that throws drops the tracking of that one shot (the round flies on as the stage 1 gun round); the first failure is logged, never again
    public sealed class TrackCfg
    {
        public float gateDeg, gateFinalDeg, finalS, lostAfterS, solveS, holdShare, steerG, reportS;
        public int roundsMax;
    }

    public enum RoundState { Hold = 0, Coast = 1, Free = 2, Lost = 3 }

    public static class RailTrackRules
    {
        public const string Prefix = "RAILTRK_";
        public const float G = 9.81f;
        const string Letters = "GETONSHAR";

        static bool F(string s, out float v) => float.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out v);

        // RAILTRK_G10_E6_T1_O1_N2_S1.5_H1_A6_R3 -> TrackCfg; null unless every letter is there and every value is in range (fail closed: no tracking, the stage 1 gun round)
        public static TrackCfg Parse(string name)
        {
            if (name == null || !name.StartsWith(Prefix, StringComparison.Ordinal)) return null;
            var seen = new System.Collections.Generic.Dictionary<char, float>();
            foreach (var part in name.Substring(Prefix.Length).Split('_'))
                if (part.Length >= 2 && F(part.Substring(1), out var v)) seen[part[0]] = v;
            foreach (var c in Letters) if (!seen.ContainsKey(c)) return null;
            var t = new TrackCfg { gateDeg = seen['G'], gateFinalDeg = seen['E'], finalS = seen['T'], lostAfterS = seen['O'], roundsMax = (int)Math.Round(seen['N']),
                                   solveS = seen['S'], holdShare = seen['H'], steerG = seen['A'], reportS = seen['R'] };
            if (!(t.gateDeg > 0f && t.gateDeg <= 90f) || !(t.gateFinalDeg > 0f && t.gateFinalDeg <= t.gateDeg) || t.finalS < 0f || t.lostAfterS < 0f || t.roundsMax < 1
                || t.solveS < 0f || !(t.holdShare > 0f && t.holdShare <= 1f) || !(t.steerG > 0f) || t.reportS < 0f) return null;
            return t;
        }

        // the gate in force for a round: the final (smaller) gate in the last finalS seconds, only for a round that holds to arrival (holdShare 1)
        public static float GateFor(TrackCfg c, float timeToGo) => c.holdShare >= 0.999f && timeToGo <= c.finalS ? c.gateFinalDeg : c.gateDeg;

        public static bool InGate(float offNoseDeg, float gateDeg) => offNoseDeg >= 0f && offNoseDeg <= gateDeg;

        // one step of the solve timer; returns the new solve time. Out of the gate, no target, or a new target: back to 0
        public static float Solve(float solved, bool hasTarget, bool sameTarget, bool inGate, float dt)
        {
            if (!hasTarget || !sameTarget || !inGate) return 0f;
            return solved + (dt > 0f ? dt : 0f);
        }

        public static bool Ready(float solved, TrackCfg c) => solved >= c.solveS;

        // is the shot that leaves now a tracked one? (setting on, TRK, a target, and fewer than roundsMax tracked rounds in the air)
        public static bool ShotTracked(bool settingOn, bool ready, bool hasTarget, int inFlight, TrackCfg c) => settingOn && ready && hasTarget && inFlight < c.roundsMax;

        // the round's flight time as judged at the shot (distance over the round's closing speed; never below one step)
        public static float FlightEstimate(float distance, float closing) => closing > 1f ? Math.Max(0.02f, distance / closing) : 0.02f;

        public static float TimeToGo(float distance, float closing) => closing > 1f ? distance / closing : float.PositiveInfinity;

        // a round's state this step. Lost is for good (the caller keeps it); Free once elapsed passes holdShare of the estimated flight (a round with holdShare 1 never frees)
        public static RoundState Step(RoundState was, float elapsed, float flightEst, float holdShare, bool targetPresent, float goneFor, float lostAfterS, bool inGate)
        {
            if (was == RoundState.Lost) return RoundState.Lost;
            if (!targetPresent && goneFor >= lostAfterS) return RoundState.Lost;
            if (was == RoundState.Free) return RoundState.Free;
            if (holdShare < 0.999f && elapsed >= holdShare * flightEst) return RoundState.Free;
            if (!targetPresent) return RoundState.Coast;
            return inGate ? RoundState.Hold : RoundState.Coast;
        }

        public static bool Steers(RoundState s, bool settingOn) => settingOn && s == RoundState.Hold;

        // the most the round's course may turn in one step, radians (steerG g of sideways pull at this speed)
        public static float MaxTurn(float steerG, float speed, float dt) => speed > 1f && dt > 0f ? steerG * G * dt / speed : 0f;

        // the turn actually made towards the wanted course (radians): all of it when it is small enough, else the most allowed
        public static float Turn(float angleToWanted, float maxTurn) => Math.Max(0f, Math.Min(angleToWanted, maxTurn));

        // ---------------------------------------------------------------- HUD words (the rounds design: SOLVE ring / TRK / HOLD seconds / COAST / FREE / LOST)
        // before the shot: "" (no target or not in the gate), "SOLVE 40%" (filling), "TRK" (full)
        public static string SolveLine(bool hasTarget, bool inGate, float solved, TrackCfg c)
        {
            if (!hasTarget || !inGate) return "";
            if (Ready(solved, c)) return "TRK";
            int pct = c.solveS > 0f ? (int)Math.Floor(100f * solved / c.solveS) : 100;
            return "SOLVE " + Math.Max(0, Math.Min(99, pct)).ToString(CultureInfo.InvariantCulture) + "%";
        }

        // a round in the air: "HOLD 3.2" / "COAST 3.2" / "FREE" / "LOST" (seconds to arrival, one decimal; no number when it is not known)
        public static string RoundLine(RoundState s, float timeToGo)
        {
            string t = float.IsInfinity(timeToGo) || float.IsNaN(timeToGo) ? "" : " " + Math.Max(0f, timeToGo).ToString("0.0", CultureInfo.InvariantCulture);
            switch (s)
            {
                case RoundState.Hold: return "HOLD" + t;
                case RoundState.Coast: return "COAST" + t;
                case RoundState.Free: return "FREE";
                default: return "LOST";
            }
        }
    }

    // The safety net (brief R6 priority 2): a step that throws is caught here; the caller then drops what that step was doing (one shot's tracking, this frame's HUD line)
    // and the gun goes on as the stage 1 gun. Only the first failure asks to be logged.
    public sealed class RailTrackFallback
    {
        public int failures;
        public bool Logged => failures > 0;

        // runs step; true = it ran; false = it threw (shouldLog true only for the very first failure)
        public bool Run(Action step, out Exception error, out bool shouldLog)
        {
            error = null; shouldLog = false;
            try { step(); return true; }
            catch (Exception e) { error = e; shouldLog = failures == 0; failures++; return false; }
        }
    }
}
#endif
