using System;
using System.Reflection;
using HarmonyLib;

namespace NukeOps.NX
{
    // The game of 2026-12-21 (Steam build 27560655) changed Laser.FixedUpdate in two ways that a laser built for an earlier game does not survive:
    //   power  = x InverseLerp(minCharge, minCharge * 1.2, charge). Our bundles have no minCharge, so it loads as 0, the ramp is always 0 and the beam does no damage at all (no colour either).
    //   colour = x air density of the last damage tick x 5. That tick runs only on the server and never for a pulse, so without one the beam and the pulse's bolt are black.
    // So a laser hung on this DLL's aircraft gets the game's own charge limit (its Laser_EW1 now carries 50 kJ) and starts at the full colour. A value the bundle does carry is kept;
    // an older game without these fields needs nothing.
    static class LaserPower
    {
        internal const float MinCharge = 50f;
        const float FullColour = 0.2f;                  // x 5 = the colour as it was before that game

        static FieldInfo minCharge, air;
        static bool told;

        internal static void Apply(Harmony harmony)
        {
            minCharge = AccessTools.Field(typeof(Laser), "minCharge");
            air = AccessTools.Field(typeof(Laser), "atmoAttenuation");
            var attach = AccessTools.Method(typeof(Laser), "AttachToUnit");
            if (minCharge == null || attach == null) { Plugin.Log.LogWarning("Laser power: Laser.minCharge / AttachToUnit not found; the lasers keep the bundle's values"); return; }
            harmony.Patch(attach, postfix: new HarmonyMethod(typeof(LaserPower), nameof(After)));
        }

        static void After(Laser __instance, Unit unit)
        {
            try
            {
                if (!(unit is Aircraft) || !NxOwn.Is(unit)) return;
                float was = (float)minCharge.GetValue(__instance), now = ChargeRules.MinCharge(was, MinCharge);
                if (now != was) minCharge.SetValue(__instance, now);
                if (air != null && (float)air.GetValue(__instance) <= 0f) air.SetValue(__instance, FullColour);
                if (told) return;
                told = true;
                Plugin.Log.LogInfo($"Laser power on {unit.name}: least charge {was:0.#} -> {now:0.#} kJ" + (air != null ? ", beam colour set" : ""));
            }
            catch (Exception e) { Plugin.Log.LogError("Laser power failed (the laser may do no damage): " + e); }
        }
    }
}
