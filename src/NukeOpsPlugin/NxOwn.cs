using UnityEngine;

namespace NukeOps.NX
{
    // Which aircraft is this DLL's (r12a antagonist 1.1; production Build 1, the two-DLL rule). One DLL ships one aircraft (DEC-0144: NukeOps_NX, NukeOps_Taipan, NukeOps_Huntsmen) from one shared source, so
    // every DLL carries every feature. With two DLLs loaded each used to attach each feature to every aircraft that has its markers: two FinFold, two FcsShaper (pitch shaped twice), two flames on a Huntsman.
    // Now a DLL acts only on the aircraft it ships: the spawned object is named after its prefab ("Huntsmen(Clone)", "NX(Clone)"), the DLL's key is the part of its plugin GUID after the last dot
    // (nukeops.huntsmen -> huntsmen; OwnRules.IsOwnName, tested in tools/tests/test_plugin_rules.py). Every Aircraft.Awake postfix, the tail-hook patches, the tac-screen attach and the load-time
    // packed-stores / aft-limit readers ask this first; a vanilla aircraft or another mod's aircraft therefore also costs no hierarchy scan.
    internal static class NxOwn
    {
        internal static readonly string Key = OwnRules.KeyOf(PluginIds.Guid);

        // an Aircraft (or any component of it, or the prefab's root transform) of this DLL
        internal static bool Is(Component c)
        {
            if (c == null) return false;
            if (OwnRules.IsOwnName(c.name, Key)) return true;
            WarnIfMarked(c);
            return false;
        }

        // Review S1 (production Build 1): a name mismatch must not be silent. Once per aircraft instance, the direct children of a NOT-own root are looked at for this DLL's marker names; one found
        // = the aircraft is built for this DLL but named otherwise, so every feature stays off: one warning. Direct children only (the markers are root children), so a vanilla aircraft costs a few
        // string compares once.
        static readonly System.Collections.Generic.HashSet<int> seenForeign = new System.Collections.Generic.HashSet<int>();

        static void WarnIfMarked(Component c)
        {
            try
            {
                var root = c.transform;
                if (!seenForeign.Add(root.GetInstanceID())) return;
                if (seenForeign.Count > 4096) { seenForeign.Clear(); seenForeign.Add(root.GetInstanceID()); }
                foreach (var kv in BepInEx.Bootstrap.Chainloader.PluginInfos)                       // every DLL carries every feature's marker names: an aircraft that another Nuke Ops DLL owns is not a mismatch
                    if (kv.Key != PluginIds.Guid && kv.Key.StartsWith("nukeops.", System.StringComparison.Ordinal) && OwnRules.IsOwnName(root.name, OwnRules.KeyOf(kv.Key))) return;
                for (int i = 0; i < root.childCount; i++)
                {
                    var n = root.GetChild(i).name;
                    if (!OwnRules.IsMarkerName(n)) continue;
                    Plugin.Log.LogWarning("'" + root.name + "' carries this DLL's marker '" + n + "' but is not '" + Key + "' (or '" + Key + "(Clone)'): every feature of " + PluginIds.Guid + " stays OFF on it");
                    return;
                }
            }
            catch (System.Exception) { }
        }

        // the aircraft above a component (a hook, a screen), or null
        internal static bool IsAbove(Component c)
        {
            if (c == null) return false;
            var ac = c.GetComponentInParent<Aircraft>();
            return ac != null && OwnRules.IsOwnName(ac.name, Key);
        }

        // One walk over the aircraft's hierarchy per spawn instead of one per feature (about ten): every Aircraft.Awake postfix of a spawn runs in the same frame, so the list of the first is
        // reused by the others. Nothing in this plugin adds children to an aircraft during Awake.
        static Component scanOf;
        static int scanFrame = -1;
        static Transform[] scan;

        internal static Transform[] Scan(Component ac)
        {
            if (scan != null && scanFrame == Time.frameCount && (object)scanOf == (object)ac) return scan;
            scan = ac.GetComponentsInChildren<Transform>(true);
            scanOf = ac; scanFrame = Time.frameCount;
            return scan;
        }
    }
}
