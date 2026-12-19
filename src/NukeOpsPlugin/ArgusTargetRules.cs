namespace NukeOps.NX
{
    internal static class ArgusTargetRules
    {
        /// <summary>A radar that tracked or guided stays that threat this long: a sweeping radar must not flicker the list.</summary>
        internal const float HeldSeconds = 8f;

        /// <summary>How far outside a store's range the target is, too near or too far; 0 inside.</summary>
        internal static float RangeMiss(float distance, float minimum, float maximum) =>
            distance < minimum ? minimum - distance : maximum > 0f && distance > maximum ? distance - maximum : 0f;

        internal static ThreatStage Held(float now, float seen, float tracked, float guided, float launched) =>
            now - launched < HeldSeconds ? ThreatStage.Launch :
            now - guided < HeldSeconds ? ThreatStage.Guide :
            now - tracked < HeldSeconds ? ThreatStage.Track :
            now - seen < HeldSeconds ? ThreatStage.Search : ThreatStage.Memory;

        static readonly string[] AwayWords = { "1 AWAY", "2 AWAY", "3 AWAY", "4+ AWAY" };
        internal static string Away(int away) => away > 0 ? AwayWords[System.Math.Min(away, 4) - 1] : null;
    }
}
