namespace NukeOps.NX
{
    // Continuous exposure per head. A missed assessment, target change or pause resets dwell.
    internal struct DircmTrack
    {
        int target;
        float last, dose;
        internal static bool Covers(int head, float elevation, float range) =>
            range >= 150 && range <= 5500 && (head == 0 ? elevation >= -.035f : elevation <= .035f);

        internal bool Illuminate(int id, float now, float range, float rejection)
        {
            float dt = now - last;
            if (target != id || dt <= 0 || dt > .32f) dose = 0;
            else dose += System.Math.Min(dt, .15f) / (.45f + .65f * range / 5500f +
                .12f * System.Math.Min(6f, System.Math.Max(0f, rejection)));
            target = id;
            last = now;
            return dose >= 1;
        }
    }
}
