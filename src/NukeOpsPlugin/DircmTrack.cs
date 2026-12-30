namespace NukeOps.NX
{
    // How dazzled one missile is. The dose belongs to the missile, not to the turret, so a roll that hands it to another turret
    // does not start over; without light it fades over FadeS.
    internal struct DircmTrack
    {
        internal const float FadeS = 2f, HeldS = .35f, ReachM = 4000f;
        internal byte Head;             // bit of the turret pointed at it last
        internal float AimedAt;
        float last, dose;

        internal static bool Covers(int head, float elevation, float range) =>
            range >= 150 && range <= ReachM && (head == 0 ? elevation >= -.035f : elevation <= .035f);

        /// <summary>The turret for a missile: the one already on it, else one no other missile has; -1 none. A turret at work is
        /// not taken away: it is done within about two seconds, and moving it would cost both.</summary>
        internal static int Pick(byte free, byte cover, byte had, byte held)
        {
            int usable = free & cover;
            usable = (usable & had) != 0 ? usable & had : usable & ~held;
            for (int i = 0; i < 3; i++) if ((usable & (1 << i)) != 0) return i;
            return -1;
        }

        internal bool Illuminate(float now, float range, float rejection)
        {
            float dt = now - last;
            if (last <= 0 || dt < 0) dose = 0;
            else if (dt > .32f) dose = System.Math.Max(0f, dose - dt / FadeS);
            else dose += System.Math.Min(dt, .15f) / (.45f + .65f * range / 5500f +
                .12f * System.Math.Min(6f, System.Math.Max(0f, rejection)));
            last = now;
            return dose >= 1;
        }
    }
}
