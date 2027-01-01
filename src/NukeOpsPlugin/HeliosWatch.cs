#if NXF_HUNTSMEN_WEAPONS
using System;
using System.Collections.Generic;
using UnityEngine;

namespace NukeOps.NX
{
    // Which hostile units stood still when a side last saw them: Helios-M may pick those for a while after the track is lost.
    // The tracking database keeps only a position. A unit is read here only while its track is observed (NOMNOM policy 4), never after.
    sealed class HeliosWatch : MonoBehaviour
    {
        const float Every = 1f, FindEvery = 10f;
        struct Sighting { public float time; public bool still; }

        static readonly Dictionary<FactionHQ, Dictionary<PersistentID, Sighting>> seen = new Dictionary<FactionHQ, Dictionary<PersistentID, Sighting>>();
        FactionHQ[] sides = Array.Empty<FactionHQ>();
        float next, nextFind;

        /// <summary>Seen lately, and standing still at the time.</summary>
        internal static bool Remembered(FactionHQ hq, Unit u) =>
            hq != null && seen.TryGetValue(hq, out var units) && units.TryGetValue(u.persistentID, out var last)
            && HeliosRules.StillThere(Time.time - last.time, last.still);

        void Update()
        {
            float now = Time.time;
            if (now < next) return;
            next = now + Every;
            try
            {
                bool gone = false;
                foreach (var hq in sides) gone |= hq == null;
                if (gone) { seen.Clear(); nextFind = 0f; }          // another mission: unit ids start again
                if (now >= nextFind)
                {
                    nextFind = now + FindEvery;
                    sides = new System.Collections.Generic.List<FactionHQ>(FactionRegistry.GetAllHQs()).ToArray();
                }
                foreach (var hq in sides)
                {
                    if (hq == null || hq.trackingDatabase == null) continue;
                    if (!seen.TryGetValue(hq, out var units)) seen[hq] = units = new Dictionary<PersistentID, Sighting>();
                    foreach (var pair in hq.trackingDatabase)
                    {
                        var track = pair.Value;
                        if (track == null || !track.Observed() || !track.TryGetUnit(out var u) || u == null || u is Missile) continue;
                        units[u.persistentID] = new Sighting { time = now,
                            still = u.rb == null || u.rb.velocity.sqrMagnitude < HeliosRules.StillSpeed * HeliosRules.StillSpeed };
                    }
                }
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning("Helios watch off: " + e.Message);
                seen.Clear();
                enabled = false;
            }
        }
    }
}
#endif
