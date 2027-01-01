using System.Runtime.CompilerServices;
using BepInEx.Configuration;
using HarmonyLib;

namespace NukeOps.NX
{
    // Huntsman passive sensing (director 2026-12-31: "Test both"): the sensor skin also places airborne radars (as the game's EW-25 does, by the stock locator's own
    // surface-only switch) and its stock all-round optical detector sees further and scans faster. Two settings, both read live, so each can be compared in flight.
    internal static class SensorSkin
    {
        const string Section = "Huntsman Sensor Skin";
        const float Magnification = 5f, Range = 30000f, Interval = 1f;          // stock Huntsman: 3, 16000 m, 2 s
        internal static ConfigEntry<bool> AirRadars, LongEyes;

        sealed class Stock { internal float Magnification, Range, Interval; }
        static readonly ConditionalWeakTable<TargetDetector, Stock> stock = new ConditionalWeakTable<TargetDetector, Stock>();

        internal static void Apply(Harmony harmony, ConfigFile config)
        {
            AirRadars = config.Bind(Section, "Locate airborne radars", true, "A radar warning from an aircraft also puts it on your team's map (stock fighters: surface radars only). Works with your radar off.");
            LongEyes = config.Bind(Section, "Long-range optics", true, "The all-round optical sensors see moving targets about two thirds further (up to 30 km) and look twice as often.");
            harmony.Patch(AccessTools.Method(typeof(RadarLocator), "RadarLocator_OnRadarWarning"), prefix: new HarmonyMethod(typeof(SensorSkin), nameof(Locate)));
            harmony.Patch(AccessTools.Method(typeof(TargetDetector), "VisualCheck"), prefix: new HarmonyMethod(typeof(SensorSkin), nameof(Look)));
        }

        static void Locate(Aircraft ___aircraft, ref bool ___onlySurface)
        {
            if (NxOwn.Is(___aircraft)) ___onlySurface = !AirRadars.Value;
        }

        // The radars run the same check for stationary things only (maxSpeed 0); the optical detector is the one with a speed limit above that.
        static void Look(TargetDetector __instance, Unit ___attachedUnit, float ___maxSpeed, ref float ___magnification, ref float ___visualRange, ref float ___checkInterval, ref float ___alertCheckInterval)
        {
            if (___maxSpeed <= 0f || !(___attachedUnit is Aircraft) || !NxOwn.Is(___attachedUnit)) return;
            if (!stock.TryGetValue(__instance, out var s))
                stock.Add(__instance, s = new Stock { Magnification = ___magnification, Range = ___visualRange, Interval = ___checkInterval });
            bool on = LongEyes.Value;
            ___magnification = on ? Magnification : s.Magnification;
            ___visualRange = on ? Range : s.Range;
            ___checkInterval = ___alertCheckInterval = on ? Interval : s.Interval;
        }
    }
}
