namespace NukeOps.NX
{
    // What one turret has left. Every break spends one shot; shots come back one at a time.
    internal struct DircmCharge
    {
        internal const float Full = 2f, RecoverS = 10f;
        float spent, at;

        float Spent(float now) => System.Math.Max(0f, spent - System.Math.Max(0f, now - at) / RecoverS);
        internal bool Ready(float now) => Spent(now) <= Full - 1f + 1e-3f;
        internal void Spend(float now) { spent = Spent(now) + 1f; at = now; }
    }
}
