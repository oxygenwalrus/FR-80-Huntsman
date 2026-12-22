using System;

namespace NukeOps.NX
{
    // A rare extra line on the boot screen (player-facing Easter egg, 2026-12-20): one boot in twenty.
    // Our own wording; the nods are to Ace Combat, Yukikaze and Top Gun.
    public static class BootJokes
    {
        public const int OneIn = 20;

        internal static readonly string[] Lines =
        {
            // the squadron
            Line("PILOT COFFEE RESERVOIR", "LOW"),
            Line("SNACK BAY DOORS", "STUCK"),
            Line("WINGS STILL ATTACHED", "PROBABLY"),
            Line("NOMAD APPROVAL", "PENDING"),
            // Ace Combat
            Line("MOBIUS CALLSIGN", "ALREADY TAKEN"),
            Line("STONEHENGE FIRING SOLUTION", "NOT FOUND"),
            Line("TUNNEL FLIGHT CLEARANCE", "WHY"),
            Line("THIRD STRIKE COUNTER", "ARMED"),
            // Yukikaze
            Line("JAM DETECTION", "NEGATIVE ?"),
            Line("MISSION PRIORITY", "RETURN ALIVE"),
            Line("YUKIKAZE HAS CONTROL", "STANDBY"),
            Line("TRUST IN HUMAN PILOT", "UNDER REVIEW"),
            // Top Gun
            Line("NEED FOR SPEED", "CONFIRMED"),
            Line("TOWER FLYBY REQUEST", "DENIED"),
            Line("DANGER ZONE PROXIMITY", "HIGH"),
            Line("INVERTED CAMERA DRILL", "READY"),
        };

        static string Line(string check, string result) => check + " " + new string('.', Math.Max(3, 32 - check.Length)) + " " + result;

        // null on most boots
        internal static string Roll(Random random) => random.Next(OneIn) == 0 ? Lines[random.Next(Lines.Length)] : null;
    }
}
