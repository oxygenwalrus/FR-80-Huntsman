#if NXF_RAILGUN
using System;

namespace NukeOps.NX
{
    // The railgun's cue surface (P2 presentation round, worker A; read by the pod sounds, RailAudio.cs). Raised by the AIM HUD's watcher (RailHud.cs) on the player's own
    // aircraft only, whether the AIM HUD setting is on or off. Keep it tiny and stable: subscribers get one cue name per state change.
    //   SOLVE   the solve starts filling          TRK    the solve is full (a shot now is tracked)
    //   HOLD    a tracked round steers            COAST  the gate was lost, the round flies on unsteered
    //   FREE    the round's hold share is over    LOST   the target is gone, the round flies on blind
    //   REFUSED the trigger was refused (pod not out or capacitor short)
    //   AIM     the gimbal aims at the target     LIMIT  the target is outside the gimbal's travel
    // A subscriber that throws is caught here, logged once and kept; nothing a subscriber does can reach the HUD, the trigger or the pod.
    public static class RailCues
    {
        public const string Solve = "SOLVE", Trk = "TRK", Hold = "HOLD", Coast = "COAST", Free = "FREE", Lost = "LOST", Refused = "REFUSED", Aim = "AIM", Limit = "LIMIT";

        public static event Action<string> Cue;

        static bool logged;

        internal static void Raise(string cue)
        {
            var h = Cue;
            if (h == null || string.IsNullOrEmpty(cue)) return;
            foreach (Action<string> d in h.GetInvocationList())
            {
                try { d(cue); }
                catch (Exception e) { if (!logged) { logged = true; Plugin.Log.LogError($"Railgun cue '{cue}': a listener failed (logged once; the HUD and the gun go on): {e.Message}"); } }
            }
        }
    }
}
#endif
