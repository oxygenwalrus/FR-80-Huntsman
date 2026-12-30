using HarmonyLib;

namespace NukeOps.NX
{
    // The game's AI sends damageTolerance / pK missiles at a target: one at a time at a fighter, whatever defends it. Against a
    // Huntsman whose automatic defences are on it sends a pair, or one when one is already on its way or is all it has, and waits
    // while two are flying at the jet. Nothing changes for other aircraft, nor for a Huntsman flown by the AI (it has no such defences).
    internal static class AiSalvo
    {
        static bool installed, filling;
        static Unit filled;
        static int flying;

        internal static void Apply(Harmony harmony)
        {
            var needed = AccessTools.Method(typeof(WeaponInfo), "CalcAttacksNeeded");
            var fill = AccessTools.Method(typeof(CombatAI), "LookForMissileTargets");
            if (needed == null || fill == null) { Plugin.Log.LogWarning("AI missile pairs unavailable: the game's AI changed"); return; }
            harmony.Patch(fill, prefix: new HarmonyMethod(typeof(AiSalvo), nameof(BeforeFill)), finalizer: new HarmonyMethod(typeof(AiSalvo), nameof(AfterFill)));
            harmony.Patch(needed, postfix: new HarmonyMethod(typeof(AiSalvo), nameof(AfterNeeded)));
            installed = true;
            Plugin.Log.LogInfo("AI missile pairs installed");
        }

        static bool Defended(Unit target) => target is Aircraft ac && ac && !ac.disabled && (GameManager.IsLocalAircraft(ac) || HostDefence.Served(ac))
            && NxOwn.Is(ac) && !Modes.Vanilla && (HuntsmanDircm.On || (EchoDecoy.On && EchoDecoy.Automatic));

        static void BeforeFill(Aircraft aircraft, Unit currentTarget)
        {
            filling = true; filled = currentTarget; flying = 0;
            if (installed && aircraft && aircraft.NetworkHQ != null && currentTarget)
                flying = aircraft.NetworkHQ.GetTrackingData(currentTarget.persistentID)?.missileAttacks ?? 0;
        }
        static void AfterFill() { filling = false; filled = null; }

        static void AfterNeeded(WeaponInfo __instance, Unit target, ref float __result)
        {
            if (!installed || !__instance.missile || __instance.nuclear || !Defended(target)) return;
            __result = AiSalvoRules.Needed(__result, filling, filling && target == filled, flying);
        }
    }
}
