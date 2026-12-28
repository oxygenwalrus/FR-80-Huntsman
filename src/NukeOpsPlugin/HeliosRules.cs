using System;
using System.Collections.Generic;

namespace NukeOps.NX
{
    public enum HeliosKind { Ground = 0, AirDefence = 1, Ship = 2 }

    public struct HeliosTarget
    {
        public int lockRank;        // 0 = the lock this missile was fired at, 1.. = the pilot's other locks in their order, -1 = not locked
        public HeliosKind kind;
        public float value;         // UnitDefinition.value
        public float distance;      // from the missile's aim point, metres
        public int inbound;         // live re-entry vehicles of our side already on it
        public bool remembered;     // out of sight: only its last known position is left
    }

    // Helios-M: which re-entry vehicle (RV) takes which target. Pure, no Unity types: src/HeliosRulesTests compiles this file alone.
    // The caller passes only what the faction knows: the pilot's locks, hostile units tracked now, and those last seen lately, standing still.
    public static class HeliosRules
    {
        public const int RvCount = 6;
        public const float Footprint = 6500f;       // targets this far from the aim point are shared out
        public const float GroupRadius = 6000f;     // locks this close to a missile's own lock ride on that missile (inside Footprint: targets move)
        public const float RetaskRadius = 5000f;
        public const float RememberSeconds = 120f;  // an unlocked target that stood still when last seen may be picked this long after
        public const float StillSpeed = 1f;         // m/s
        public const float DivertG = 48f;
        const float ReachMargin = 0.85f;            // drag and the turn-in cost some of the ideal divert

        // Order of first coverage. The value only orders targets inside one tier.
        static float Score(in HeliosTarget t) =>
            (t.kind == HeliosKind.AirDefence ? 3000f : t.kind == HeliosKind.Ground ? 2000f : 1000f)
            + Math.Min(Math.Max(t.value, 0f) * 5f, 850f) - Math.Min(t.distance * 0.02f, 140f);

        // How many RVs a target deserves, relative to the others: ships and air defences shoot back.
        static float Weight(in HeliosTarget t) =>
            (t.kind == HeliosKind.Ship ? 3f : t.kind == HeliosKind.AirDefence ? 2f : 1f) * (1f + Math.Min(Math.Max(t.value, 0f), 200f) / 400f)
            * (t.remembered ? 0.5f : 1f);     // it may have left: spares rather go where the target is seen

        static int Rank(in HeliosTarget t) => t.lockRank < 0 ? int.MaxValue : t.lockRank;

        /// <summary>The target index of each RV, -1 when there is no target at all.
        /// One on the missile's own lock, one on every other lock, a second on the own lock, one on each tracked target, spares on the toughest.</summary>
        public static int[] Allocate(IList<HeliosTarget> targets, int rvs)
        {
            var result = new int[rvs];
            int n = targets.Count, used = 0;
            if (n == 0)
            {
                for (int i = 0; i < rvs; i++) result[i] = -1;
                return result;
            }
            var on = new int[n];
            var order = new List<int>(n);
            for (int i = 0; i < n; i++) { on[i] = targets[i].inbound; order.Add(i); }
            order.Sort((a, b) =>
            {
                int byRank = Rank(targets[a]).CompareTo(Rank(targets[b]));
                if (byRank != 0) return byRank;
                int byScore = Score(targets[b]).CompareTo(Score(targets[a]));
                return byScore != 0 ? byScore : a.CompareTo(b);
            });
            int own = targets[order[0]].lockRank == 0 ? order[0] : -1;

            void Give(int i) { if (used < rvs) { result[used++] = i; on[i]++; } }

            if (own >= 0) Give(own);                                            // always, whatever else is on its way there
            foreach (int i in order) if (targets[i].lockRank > 0 && on[i] == 0) Give(i);
            if (own >= 0 && on[own] < 2) Give(own);
            foreach (int i in order) if (targets[i].lockRank < 0 && on[i] == 0) Give(i);
            while (used < rvs)
            {
                int best = order[0];
                float bestNeed = float.NegativeInfinity;
                foreach (int i in order)                                        // ties go to the earlier one: locks first
                {
                    float need = Weight(targets[i]) / (on[i] + 1);
                    if (need > bestNeed) { bestNeed = need; best = i; }
                }
                Give(best);
            }
            return result;
        }

        public static bool StillThere(float age, bool still) => still && age >= 0f && age <= RememberSeconds;

        /// <summary>Can an RV still turn onto a point `along` metres ahead of it and `lateral` metres off its flight path?</summary>
        public static bool CanReach(float along, float lateral, float speed)
        {
            if (along <= 0f || speed <= 1f) return false;
            float t = along / speed;
            return lateral <= ReachMargin * 0.5f * DivertG * 9.81f * t * t;
        }

        /// <summary>The new target of an RV whose own is gone, among those it can reach: uncovered before covered, locks before the rest; -1 when none.</summary>
        public static int Retask(IList<HeliosTarget> reachable)
        {
            int best = -1;
            for (int i = 0; i < reachable.Count; i++)
                if (best < 0 || Better(reachable[i], reachable[best])) best = i;
            return best;
        }

        static bool Better(in HeliosTarget a, in HeliosTarget b)
        {
            if ((a.inbound <= 0) != (b.inbound <= 0)) return a.inbound <= 0;
            if (a.inbound > 0) return Weight(a) / (a.inbound + 1) > Weight(b) / (b.inbound + 1);
            if ((a.lockRank >= 0) != (b.lockRank >= 0)) return a.lockRank >= 0;
            return Score(a) > Score(b);
        }

        /// <summary>The locks that need a missile of their own: each missile covers its lock and the next ones near it, up to perMissile.</summary>
        public static List<int> Missiles(IList<float> x, IList<float> z, int perMissile)
        {
            var fire = new List<int>();
            var covered = new bool[x.Count];
            for (int i = 0; i < x.Count; i++)
            {
                if (covered[i]) continue;
                covered[i] = true;
                fire.Add(i);
                int load = 1;
                for (int j = i + 1; j < x.Count && load < perMissile; j++)
                {
                    float dx = x[j] - x[i], dz = z[j] - z[i];
                    if (covered[j] || dx * dx + dz * dz > GroupRadius * GroupRadius) continue;
                    covered[j] = true;
                    load++;
                }
            }
            return fire;
        }
    }
}
