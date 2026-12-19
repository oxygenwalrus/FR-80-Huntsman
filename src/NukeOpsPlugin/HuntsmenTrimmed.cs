using System.Collections.Generic;
using HarmonyLib;

namespace NukeOps.NX
{
    // Huntsman build only (Directory.Build.targets): stands in for the bay gear lock (BayInterlock.cs) and the LEVCON schedule (LevconSchedule.cs), which the Huntsman
    // does not carry. The model has no BAYLOCK_ marker and no LEV_AoA_ layer, so what shared files read here is what they read before: no lock, no schedule.
    static class LevconSchedule { public const float MaxDeg = 20f; }

    static class LevconSchedulePatch { internal static void Apply(Harmony harmony) { } }

    sealed class BayInterlock
    {
        internal static readonly bool Broken = false;
        internal static readonly Dictionary<Aircraft, BayInterlock> ByAircraft = new Dictionary<Aircraft, BayInterlock>();
        internal bool GearNotUp => false;
        internal static bool CautionFor(Aircraft aircraft) => false;
    }

    static class BayInterlockPatch { internal static void Apply(Harmony harmony) { } }
}
