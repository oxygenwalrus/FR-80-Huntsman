using System.Collections.Generic;
using UnityEngine;

namespace NukeOps.NX
{
    // What the cockpit screens may show of another unit: exactly what the game's own map shows (UnitMapIcon.UpdateIcon). A unit in the faction's tracking database is
    // live only while TrackingInfo.Observed() (spotted in the last 4 s); after that only its last known position and the last heading seen, no altitude / speed / heading
    // read from the unit itself. Friendly and untracked units are as before. (0.4.76; NOMNOM policy 4: nothing the player's faction does not know.)
    static class HuntsmenContacts
    {
        static readonly Dictionary<Unit, float> seenHeading = new Dictionary<Unit, float>();

        public static bool Current(Aircraft ac, Unit u, out Vector3 pos)
        {
            var hq = ac != null ? ac.NetworkHQ : null;
            if (hq != null && u.NetworkHQ != hq && hq.trackingDatabase.TryGetValue(u.persistentID, out var ti) && ti != null)
            {
                pos = ti.GetPosition().AsVector3();
                return ti.Observed();
            }
            pos = u.GlobalPosition().AsVector3();
            return true;
        }

        public static float Heading(Unit u, bool current, float liveDeg, float unknownDeg)
        {
            if (current)
            {
                if (seenHeading.Count > 512) seenHeading.Clear();
                seenHeading[u] = liveDeg;
                return liveDeg;
            }
            return seenHeading.TryGetValue(u, out var h) ? h : unknownDeg;
        }
    }
}
