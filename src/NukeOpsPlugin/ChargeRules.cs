namespace NukeOps.NX
{
    // No game types here: tested offline.
    internal static class ChargeRules
    {
        // the bundle's own limit when it has one, else the game's
        internal static float MinCharge(float bundled, float stock) => bundled > 0f ? bundled : stock;
    }
}
