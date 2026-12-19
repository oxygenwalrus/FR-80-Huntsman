using UnityEngine;

namespace NukeOps.NX
{
    internal static class ArgusWrapMotion
    {
        // Animate only local label/bracket offsets. Never interpolate the projected marker.
        internal static float Ease(float elapsed, float delay)
        {
            float t = Mathf.Clamp01((elapsed - delay) / .22f);
            return t * (2f - t);
        }

        internal static float BracketExpand(float elapsed) => 12f * (1f - Ease(elapsed, 0f));

        internal static float Alpha(float progress, float settled = 1f) => settled * (.45f + .55f * progress);

        internal static bool Fits(ArgusLockLayout layout, Vector2 p, float direction,
            float width, float height, float screenHalf)
        {
            float x = p.x + direction * 42f;
            if (direction < 0f) x -= width + 12f;
            var box = new Rect(x, p.y - height, width + 12f, 2f * height);
            return box.xMin > -screenHalf + 10f && box.xMax < screenHalf - 10f
                && layout.Density(box) == 0;
        }
    }
}
