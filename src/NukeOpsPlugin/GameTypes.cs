using System;
using System.Collections.Generic;
using HarmonyLib;

namespace NukeOps.NX
{
    // The game's own classes by name. AccessTools.TypeByName looks through every class of every loaded program each time (about 19 ms); at a spawn that was over half of the freeze.
    // Main thread only, like everything that asks. A name that is not found is asked again next time: its program may load later.
    internal static class GameTypes
    {
        static readonly Dictionary<string, Type> known = new Dictionary<string, Type>(StringComparer.Ordinal);

        internal static Type Named(string name)
        {
            if (known.TryGetValue(name, out var type)) return type;
            type = typeof(Aircraft).Assembly.GetType(name, false) ?? AccessTools.TypeByName(name);
            if (type != null) known[name] = type;
            return type;
        }
    }
}
