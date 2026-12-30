namespace NukeOps.NX
{
    internal static class AiSalvoRules
    {
        internal const int Pair = 2;

        /// <summary>The game compares "missiles flying > needed" to decide to wait, so a hair under two makes it wait at two. When it
        /// fills a salvo it takes whole missiles, and only for its own target does it forget those already flying.</summary>
        internal static float Needed(float stock, bool filling, bool own, int flying)
        {
            if (stock > Pair) return stock;                      // weak rounds it already fires in numbers
            if (!filling) return Pair - .01f;
            return own ? System.Math.Max(1, Pair - flying) : Pair;
        }
    }
}
