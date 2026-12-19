using System;

namespace NukeOps.NX
{
    public enum ArgusCueId : byte
    {
        None, ArgusBingo, ArgusDamage, TalosHadesEngaging, TalosHadesMaskedLeft, TalosHadesMaskedRight,
        TalosSaturated, TalosEmitterIsolated, TalosEmitterDown, ArgusWeaponMismatch, ArgusSplash, ArgusBayStealthWarn
    }
    public struct ArgusCue
    {
        public ArgusCueId Id;
        public ArgusSeverity Severity;
        public float BearingDeg, DistanceM;
    }

    public static class ArgusCues
    {
        static Action<ArgusCue> subscribers;
        static Delegate[] handlers;
        public static event Action<ArgusCue> OnCue
        {
            add { subscribers += value; handlers = subscribers?.GetInvocationList(); }
            remove { subscribers -= value; handlers = subscribers?.GetInvocationList(); }
        }

        internal static void Emit(ArgusCue cue)
        {
            var snapshot = handlers;
            if (snapshot == null) return;
            foreach (Action<ArgusCue> handler in snapshot)
            {
                try { handler(cue); }
                catch (Exception e) { Plugin.Log.LogWarning("ARGUS subscriber: " + e); }
            }
        }
    }
}
