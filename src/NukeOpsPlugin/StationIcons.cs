// The stores page draws each station with the carried weapon's own icon (the game's, Aryx's or ours), filled and stood nose up.
// The shared WeaponInfo and its sprite are only read. No icon, or one that cannot be read: the page keeps its generic weapon shape.
using System;
using System.Collections.Generic;
using UnityEngine;

namespace NukeOps.NX
{
    static class StationIcons
    {
        internal sealed class Icon { public Sprite Full, Hollow; public float Width; }

        const int PerUnit = 4;                  // sprite px per canvas px
        const byte Lit = 60;                    // icons are white lines on black
        static readonly Dictionary<WeaponInfo, Icon> made = new Dictionary<WeaponInfo, Icon>();        // null = generic shape

        /// height = the station picture's height in canvas px (fixed per weapon kind, so one picture per weapon).
        internal static Icon For(WeaponInfo info, float height)
        {
            if (info == null) return null;
            Icon icon;
            if (made.TryGetValue(info, out icon)) return icon;
            try { icon = Make(info.weaponIcon, height); }
            catch (Exception e) { Plugin.Log.LogWarning("Stores page: " + info.name + " keeps the generic shape (" + e.Message + ")"); }
            made[info] = icon;
            return icon;
        }

        static Icon Make(Sprite source, float height)
        {
            if (source == null) return null;
            int w, h;
            var px = Read(source, out w, out h);            // rows bottom-up
            // each column of the side view is filled from its lowest to its highest line: a solid outline of the weapon
            var lo = new int[w]; var hi = new int[w];
            int first = -1, last = -1, bottom = h, top = -1;
            for (int x = 0; x < w; x++)
            {
                lo[x] = h; hi[x] = -1;
                for (int y = 0; y < h; y++)
                {
                    var c = px[y * w + x];
                    if (Mathf.Max(c.r, Mathf.Max(c.g, c.b)) * c.a / 255 <= Lit) continue;
                    if (y < lo[x]) lo[x] = y;
                    hi[x] = y;
                }
                if (hi[x] < 0) continue;
                if (first < 0) first = x;
                last = x;
                if (lo[x] < bottom) bottom = lo[x];
                if (hi[x] > top) top = hi[x];
            }
            if (first < 0) return null;
            int length = last - first + 1, girth = top - bottom + 1;
            // a little wider than to scale so a thin missile still reads, and never wider than its box
            float width = Mathf.Clamp(height * girth / length * 1.5f, 8f, 16f);
            int ow = Mathf.RoundToInt(width * PerUnit), oh = Mathf.RoundToInt(height * PerUnit);
            var full = new byte[ow * oh];
            for (int oy = 0; oy < oh; oy++)
                for (int ox = 0; ox < ow; ox++)
                {
                    int inside = 0;
                    for (int sy = 0; sy < 4; sy++)
                        for (int sx = 0; sx < 4; sx++)
                        {
                            // nose (left of the icon) to the top, the icon's top to the right
                            int x = first + Mathf.Min(length - 1, (int)((oh - oy - (sy + .5f) / 4f) / oh * length));
                            int y = bottom + Mathf.Min(girth - 1, (int)((ox + (sx + .5f) / 4f) / ow * girth));
                            if (y >= lo[x] && y <= hi[x]) inside++;
                        }
                    full[oy * ow + ox] = (byte)(inside * 255 / 16);
                }
            // none left: the outline only, one canvas px thick
            var hollow = new byte[ow * oh];
            for (int y = 0; y < oh; y++)
                for (int x = 0; x < ow; x++)
                {
                    int least = 255;
                    for (int dy = -PerUnit; dy <= PerUnit && least > 0; dy++)
                        for (int dx = -PerUnit; dx <= PerUnit && least > 0; dx++)
                        {
                            int xx = x + dx, yy = y + dy;
                            least = Mathf.Min(least, xx < 0 || yy < 0 || xx >= ow || yy >= oh ? 0 : full[yy * ow + xx]);
                        }
                    hollow[y * ow + x] = (byte)Mathf.Min(full[y * ow + x], 255 - least);
                }
            return new Icon { Full = ToSprite(full, ow, oh), Hollow = ToSprite(hollow, ow, oh), Width = width };
        }

        // read on the graphics card: the icon's texture need not be readable
        static Color32[] Read(Sprite icon, out int w, out int h)
        {
            RenderTexture rt = null;
            Texture2D read = null;
            var before = RenderTexture.active;
            try
            {
                var tex = icon.texture;
                var rect = icon.textureRect;                // throws for a tightly packed sprite: the generic shape then
                w = (int)rect.width; h = (int)rect.height;
                rt = RenderTexture.GetTemporary(tex.width, tex.height, 0, RenderTextureFormat.ARGB32);
                Graphics.Blit(tex, rt);
                RenderTexture.active = rt;
                read = new Texture2D(w, h, TextureFormat.RGBA32, false);
                read.ReadPixels(new Rect(rect.x, rect.y, w, h), 0, 0, false);
                return read.GetPixels32();
            }
            finally
            {
                RenderTexture.active = before;
                if (rt != null) RenderTexture.ReleaseTemporary(rt);
                if (read != null) UnityEngine.Object.Destroy(read);
            }
        }

        static Sprite ToSprite(byte[] alpha, int w, int h)
        {
            var px = new Color32[w * h];
            for (int i = 0; i < px.Length; i++) px[i] = new Color32(255, 255, 255, alpha[i]);
            var tex = new Texture2D(w, h, TextureFormat.RGBA32, true) { hideFlags = HideFlags.DontSave, wrapMode = TextureWrapMode.Clamp };
            tex.SetPixels32(px);
            tex.Apply(true, true);
            var s = Sprite.Create(tex, new Rect(0f, 0f, w, h), new Vector2(0.5f, 0.5f), 100f);
            s.hideFlags = HideFlags.DontSave;
            return s;
        }
    }
}
