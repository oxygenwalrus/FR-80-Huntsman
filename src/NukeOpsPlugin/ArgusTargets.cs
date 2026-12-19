using UnityEngine;

namespace NukeOps.NX
{
    public sealed partial class TalosBus
    {
        /// <summary>The pilot's newest lock with our side's missiles on the way, and "1 AWAY"; null when none.</summary>
        internal string LockedAway { get; private set; }
        internal Vector3 LockedAwayPosition { get; private set; }

        void ClearTargets() => LockedAway = null;

        static int MissilesAway(TrackingInfo track) => track != null && track.missileAttacks > 0 ? track.missileAttacks : 0;

        ThreatStage HeldStage(Unit unit, float now)
        {
            for (int i = 0; i < warnings.Length; i++)
                if (warnings[i].Unit == unit)
                    return ArgusTargetRules.Held(now, warnings[i].Seen, warnings[i].Tracked, warnings[i].Guided, warnings[i].Launched);
            return ThreatStage.Memory;
        }

        /// <summary>A threat firing on own-ship that a loaded store can shoot now: what a tap may lock over a lock.</summary>
        bool FiringAndShootable(Unit unit)
        {
            if (unit == null || HeldStage(unit, Time.timeSinceLevelLoad) < ThreatStage.Guide
                || !TryTrack(unit, out var position, out _)
                || (aircraft.NetworkHQ.trackingDatabase.TryGetValue(unit.persistentID, out var track)
                    && MissilesAway(track) > 0)) return false;     // answered already: never invite a second tap
            float distance = (position - aircraft.GlobalPosition().AsVector3()).magnitude;
            var store = FindStore(unit, distance);
            return store != null && WeaponPriority(store, unit, distance) > 1;
        }

        // Only report on the pilot's own lock. Missiles away never trigger a new target.
        void FollowLock(Unit target)
        {
            var hq = aircraft.NetworkHQ;
            ClearTargets();
            if (target != null && !target.disabled && hq.trackingDatabase.TryGetValue(target.persistentID, out var own)
                && MissilesAway(own) > 0 && own.Observed())
            {
                LockedAway = ArgusTargetRules.Away(MissilesAway(own));
                LockedAwayPosition = own.GetPosition().AsVector3();
            }
            if (target == null || target.disabled || !Hostile(target) || target is Missile
                || !hq.trackingDatabase.TryGetValue(target.persistentID, out var track) || track == null || !track.Observed())
                return;
            Guidance = new ArgusTrack { Unit = target, Position = track.GetPosition().AsVector3() };
        }
    }
}
