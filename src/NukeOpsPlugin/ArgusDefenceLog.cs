using UnityEngine;

namespace NukeOps.NX
{
    // What was said against each missile coming at us and what became of it, so the calls can be checked after a flight.
    public sealed partial class TalosBus
    {
        Missile logged;
        readonly System.Collections.Generic.HashSet<int> watched = new System.Collections.Generic.HashSet<int>();
        string lastCall;
        float firstCall, nextLog;

        void LogDefence(Missile missile, in TalosState state)
        {
            string call = state.Move == DefenceMove.Run ? "Run/" + state.RunAnswer : state.Move.ToString();
            if (state.Move == DefenceMove.Run && RunPartial) call += "/partial";
            if (state.Shared != null) call = "Shared/" + joint.Kind + "/" + JointRules.Bits(joint.First) + " of " + jointCount;
            float now = Time.time;
            if (!ReferenceEquals(missile, logged))
            {
                logged = missile;
                lastCall = null;
                firstCall = now;
                nextLog = 0f;
                if (watched.Add(missile.GetInstanceID())) missile.onDisableUnit += OnThreatOver;
            }
            if (call == lastCall || now < nextLog) return;
            lastCall = call;
            nextLog = now + 1f;
            Plugin.Log.LogInfo($"ARGUS defence: {missile.GetSeekerType()} #{missile.GetInstanceID()} call {call}, impact {state.ThreatSeconds:0} s, "
                + (state.Shared != null ? $"heading {state.MoveHeading:000}{state.Shared}, " : state.Move == DefenceMove.Run ? $"heading {state.MoveHeading:000} clearance {RunClearance:0}m beats {runGroup.Escaped}/{runGroup.Count}, " : "")
                + $"says {state.MoveSeconds:0} s wait {state.RunWait:0} s, missile {missile.speed:0} m/s, {Vector3.Distance(missile.transform.position, aircraft.transform.position):0} m");
        }

        void OnThreatOver(Unit unit)
        {
            unit.onDisableUnit -= OnThreatOver;
            watched.Remove(unit.GetInstanceID());
            if (aircraft == null) return;
            float miss = Vector3.Distance(unit.transform.position, aircraft.transform.position);
            Plugin.Log.LogInfo($"ARGUS defence result: #{unit.GetInstanceID()} {(aircraft.disabled || miss < 60f ? "hit" : "beaten")}, {miss:0} m"
                + (ReferenceEquals(unit, logged) ? $", last call {lastCall}, {Time.time - firstCall:0} s after the first call" : ""));
        }
    }
}
