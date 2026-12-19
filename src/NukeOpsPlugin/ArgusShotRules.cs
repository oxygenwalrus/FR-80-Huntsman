namespace NukeOps.NX
{
    /// <summary>The one answer on the lock.</summary>
    public enum ShotWord : byte { None, Shoot, Notching, LowClutter, Jamming, Faint, Masked, HeadOn, NotLased, NoLaser, OffNose, Support, Free, Hit, Again, Pop, TrackLost, LaserLost, RadarQuiet }

    /// <summary>A missile is coming while our own is still in the air: what it costs to defend.</summary>
    public enum ShotTrade : byte { None, Safe, Hold, Lose, Lost }

    // Offensive verdict decisions with no Unity types (tools/tests/test_offence.py compiles this file).
    internal static class ShotRules
    {
        internal const float Steady = 1f, NotchSpeed = 70f, LowHeight = 500f, HeadOnShare = 0.5f, ResultSeconds = 3f, HitSlack = 25f;

        /// <summary>A radar shot at an aircraft: what would stop the missile's radar once it turns on, best reason first.</summary>
        internal static ShotWord Radar(bool masked, bool lost, bool lostWithoutJamming, bool lostWithoutClutter, float radialSpeed, float height)
        {
            if (masked) return ShotWord.Masked;
            bool beam = System.Math.Abs(radialSpeed) < NotchSpeed;
            if (beam && (lost || height < LowHeight)) return ShotWord.Notching;
            if (!lost) return ShotWord.Shoot;
            if (!lostWithoutJamming) return ShotWord.Jamming;
            return !lostWithoutClutter ? ShotWord.LowClutter : ShotWord.Faint;
        }

        internal const float TurnBy = 8f;       // with no outrun call, leave this long before impact to turn

        /// <summary>need: seconds our shot still needs us; budget: seconds before we must turn; safe: a shot is up that
        /// no longer needs us; lost: one has already lost its guidance.</summary>
        internal static ShotTrade Trade(float need, float budget, bool safe, bool lost) =>
            need > 0f ? need <= budget ? ShotTrade.Hold : ShotTrade.Lose : lost ? ShotTrade.Lost : safe ? ShotTrade.Safe : ShotTrade.None;

        /// <summary>A heat shot: from the front and far out, flares pull it off far more easily.</summary>
        internal static ShotWord Heat(bool masked, float fromBehind, float distance, float maxRange) =>
            masked ? ShotWord.Masked : fromBehind < -0.7f && maxRange > 0f && distance > maxRange * HeadOnShare ? ShotWord.HeadOn : ShotWord.Shoot;

        internal static bool Holds(ShotWord word) => word >= ShotWord.Notching && word <= ShotWord.OffNose;

        internal static bool Urgent(ShotWord word) => word == ShotWord.Hit || word == ShotWord.Again || word >= ShotWord.TrackLost;

        internal static bool Hit(bool targetDestroyed, float missDistance, float targetRadius) =>
            targetDestroyed || missDistance <= targetRadius + HitSlack;

        /// <summary>A new answer waits until the old one has been up a second; a result shows at once.</summary>
        internal struct Latch
        {
            internal ShotWord Shown;
            float since;

            internal ShotWord Step(ShotWord now, float time)
            {
                if (now == Shown) return Shown;
                if (Shown == ShotWord.None || Urgent(now) || time - since >= Steady)
                {
                    Shown = now;
                    since = time;
                }
                return Shown;
            }

            internal void Reset() { Shown = ShotWord.None; since = 0f; }
        }
    }
}
