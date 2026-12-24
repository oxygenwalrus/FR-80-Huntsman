using System;
using System.Collections.Generic;

namespace NukeOps.NX
{
    // For errors that must not stop the game but must not vanish either: one log line per place, then silence.
    internal static class Quiet
    {
        static readonly HashSet<string> told = new HashSet<string>();

        internal static void Note(string where, Exception e)
        {
            if (!told.Add(where)) return;
            Plugin.Log.LogWarning(where + " (logged once): " + e);
        }
    }
}
