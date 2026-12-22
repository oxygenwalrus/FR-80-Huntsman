using System;
using UnityEngine;

namespace NukeOps.NX
{
    // Cached procedural SDF sprites for crisp, antialiased HMDS symbology (no external texture assets required).
    // Every sprite is white with smooth alpha edges so Unity UI Images tint cleanly to the active ArgusStyle theme.
    internal static class ArgusSprites
    {
        static Sprite softLine, ring, pointer, wheelArc, wheelRing, taskRing, chevron, caret, diamond, chamferPill;

        internal static Sprite SoftLine => softLine != null ? softLine : (softLine = Make(8, 8, (x, y, w, h) =>
        {
            // Smooth vertical edge feathering so rotated vector strokes are antialiased along their length.
            float v = (y + 0.5f) / h * 2f - 1f;
            return Smooth(1f, 0.45f, Mathf.Abs(v));
        }));

        // A filled triangle, tip up: the fixed own-aircraft pointer of the Hades roll gate.
        internal static Sprite Pointer => pointer != null ? pointer : (pointer = Make(64, 64, (x, y, w, h) =>
        {
            float px = Mathf.Abs((x + 0.5f) / w * 2f - 1f), py = (y + 0.5f) / h;
            return Mathf.Clamp01(((1f - py) * 0.94f - px) * w * 0.5f + 0.5f);
        }));

        internal static Sprite Ring => ring != null ? ring : (ring = Make(128, 128, (x, y, w, h) =>
        {
            float dx = (x + 0.5f) / w * 2f - 1f, dy = (y + 0.5f) / h * 2f - 1f;
            float r = Mathf.Sqrt(dx * dx + dy * dy);
            return Smooth(0.065f, 0.025f, Mathf.Abs(r - 0.88f));
        }));

        internal static Sprite WheelArc => wheelArc != null ? wheelArc : (wheelArc = Make(256, 256, (x, y, w, h) =>
        {
            float dx = (x + 0.5f) / w * 2f - 1f, dy = (y + 0.5f) / h * 2f - 1f;
            float r = Mathf.Sqrt(dx * dx + dy * dy);
            float outer = Smooth(0.97f, 0.945f, r);
            float inner = Smooth(0.56f, 0.585f, r);
            // Bright crisp rim at the outer edge + translucent body inside the radial wedge.
            float rim = Smooth(0.024f, 0.008f, Mathf.Abs(r - 0.945f));
            return Mathf.Clamp01(outer * inner * (0.28f + 0.72f * rim));
        }));

        internal static Sprite WheelRing => wheelRing != null ? wheelRing : (wheelRing = MakeWheelRing(ArgusWheelRules.Count));
        internal static Sprite TaskRing => taskRing != null ? taskRing : (taskRing = MakeWheelRing(ArgusWheelRules.Tasks.Length));
        static Sprite MakeWheelRing(int count) => Make(256, 256, (x, y, w, h) =>
        {
            float dx = (x + 0.5f) / w * 2f - 1f, dy = (y + 0.5f) / h * 2f - 1f;
            float r = Mathf.Sqrt(dx * dx + dy * dy);
            float outer = Smooth(0.016f, 0.005f, Mathf.Abs(r - 0.955f)) * 0.65f;
            float inner = Smooth(0.016f, 0.005f, Mathf.Abs(r - 0.565f)) * 0.55f;
            float sector = 360f / count;
            float angle = Mathf.Atan2(dx, dy) * Mathf.Rad2Deg;
            float sep = Mathf.Abs(Mathf.Repeat(angle, sector) - sector * .5f);
            float tick = r > 0.57f && r < 0.95f ? Smooth(1.3f, 0.45f, sep) * 0.25f : 0f;
            return Mathf.Clamp01(Mathf.Max(Mathf.Max(outer, inner), tick));
        });

        // Sleek tapered aerospace chevron pointing +Y (notched tail, crisp SDF edges).
        internal static Sprite Chevron => chevron != null ? chevron : (chevron = Make(64, 64, (x, y, w, h) =>
        {
            float px = Mathf.Abs((x + 0.5f) / w * 2f - 1f);
            float py = (y + 0.5f) / h * 2f - 1f;
            // Outer V boundary: y <= 0.88 - 1.75 * |x|
            float dOuter = (py + 1.75f * px - 0.88f) / 2.015f;
            // Inner notch boundary: y >= -0.25 - 0.95 * |x|
            float dInner = (-py - 0.95f * px - 0.25f) / 1.38f;
            float dSide = px - 0.72f;
            float d = Mathf.Max(Mathf.Max(dOuter, dInner), dSide);
            return Smooth(0.055f, -0.02f, d);
        }));

        // Crisp filled triangle pointing +X (for DLZ range caret and RTB compass caret).
        internal static Sprite Caret => caret != null ? caret : (caret = Make(32, 32, (x, y, w, h) =>
        {
            float px = (x + 0.5f) / w * 2f - 1f;
            float py = Mathf.Abs((y + 0.5f) / h * 2f - 1f);
            float dTop = (py + 0.65f * px - 0.58f) / 1.19f;
            float dLeft = -0.65f - px;
            return Smooth(0.08f, -0.03f, Mathf.Max(dTop, dLeft));
        }));

        // Crisp hollow diamond (for last-known ghosts and guidance targets).
        internal static Sprite Diamond => diamond != null ? diamond : (diamond = Make(64, 64, (x, y, w, h) =>
        {
            float m = Mathf.Abs((x + 0.5f) / w * 2f - 1f) + Mathf.Abs((y + 0.5f) / h * 2f - 1f);
            return Smooth(0.09f, 0.03f, Mathf.Abs(m - 0.82f));
        }));

        // 9-sliced chamfered (45-deg beveled corner) military HUD scrim panel.
        internal static Sprite ChamferPill => chamferPill != null ? chamferPill : (chamferPill = Make(64, 64, (x, y, w, h) =>
        {
            float px = Mathf.Abs((x + 0.5f) / w * 2f - 1f);
            float py = Mathf.Abs((y + 0.5f) / h * 2f - 1f);
            float dBox = Mathf.Max(px - 0.96f, py - 0.96f);
            float dChamfer = (px + py - 1.66f) * 0.7071f;
            float d = Mathf.Max(dBox, dChamfer);
            return Smooth(0.045f, -0.02f, d);
        }, new Vector4(16f, 16f, 16f, 16f)));

        static float Smooth(float edge0, float edge1, float x)
        {
            float t = Mathf.Clamp01((x - edge0) / (edge1 - edge0));
            return t * t * (3f - 2f * t);
        }

        static Sprite Make(int w, int h, Func<int, int, int, int, float> alpha, Vector4 border = default)
        {
            var tex = new Texture2D(w, h, TextureFormat.RGBA32, false)
            {
                filterMode = FilterMode.Bilinear,
                wrapMode = TextureWrapMode.Clamp,
                hideFlags = HideFlags.DontSave
            };
            var px = new Color32[w * h];
            for (int y = 0; y < h; y++)
                for (int x = 0; x < w; x++)
                    px[y * w + x] = new Color32(255, 255, 255, (byte)Mathf.RoundToInt(255f * Mathf.Clamp01(alpha(x, y, w, h))));
            tex.SetPixels32(px);
            tex.Apply(false, true);
            var sprite = Sprite.Create(tex, new Rect(0, 0, w, h), new Vector2(0.5f, 0.5f), 100f, 0, SpriteMeshType.FullRect, border);
            sprite.hideFlags = HideFlags.DontSave;
            return sprite;
        }
    }
}
