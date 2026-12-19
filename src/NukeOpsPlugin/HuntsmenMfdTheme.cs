using System.Collections.Generic;
using NuclearOption.UIStyleSystem;
using UnityEngine;
using UnityEngine.UI;

namespace NukeOps.NX
{
    // The game edits themes in place. Compare RGB, not the theme reference or its alpha
    // (Tac Screen styles may have zero alpha). Keep the D19 shades for vanilla settings.
    sealed class HuntsmenMfdTheme
    {
        const int Green = 0x00ff00, Secondary = 0x909000, Yellow = 0xffff00, Red = 0xff0000;
        readonly Dictionary<int, Color32> text = new Dictionary<int, Color32>();
        readonly Dictionary<int, Color32> images = new Dictionary<int, Color32>();
        (int, int, int, int, int, int) last = (Green, Green, Secondary, Green, Yellow, Red);
        int lastGraphicCount = -1;

        internal static int Rgb(Color32 c) => (c.r << 16) | (c.g << 8) | c.b;

        internal void Refresh(Transform root, Dictionary<string, Color> palette, bool newPanels = false)
        {
            var active = ThemeManager.Active;
            var tac = active != null ? active.TacScreenTheme : null;
            var state = active != null ? active.ColorTheme : null;
            int image = Green, primary = Green, secondary = Secondary;
            if (tac != null && tac.TextStyles != null)
                foreach (var item in tac.TextStyles)
                {
                    if (item?.Style == null) continue;
                    string key = item.Label != null ? item.Label.name : item.labelName;
                    if (key == "TacScreen_TextMainColor") primary = Rgb(item.Style.Color);
                    if (key == "TacScreen_TextSecondaryColor") secondary = Rgb(item.Style.Color);
                }
            if (tac != null && tac.ImageStyles != null)
                foreach (var item in tac.ImageStyles)
                    if (item?.Style != null && (item.Label != null ? item.Label.name : item.labelName) == "TacScreen_ImageMainColor")
                        image = Rgb(item.Style.Color);

            int ok = state != null ? Rgb(state.AllClear) : Green;
            int warn = state != null ? Rgb(state.Warning) : Yellow;
            int alert = state != null ? Rgb(state.Alert) : Red;
            var current = (image, primary, secondary, ok, warn, alert);
            var graphics = root.GetComponentsInChildren<Graphic>(true);
            if (current == last && !newPanels && graphics.Length == lastGraphicCount) return;
            lastGraphicCount = graphics.Length;
            bool hadTint = text.Count + images.Count != 0;
            last = current;
            text.Clear();
            images.Clear();

            void Map(Dictionary<int, Color32> table, string name, int target, int strength = 255)
            {
                table[Rgb(palette[name])] = new Color32((byte)((target >> 16) * strength / 255),
                    (byte)(((target >> 8) & 255) * strength / 255), (byte)((target & 255) * strength / 255), 255);
            }
            if (primary != Green)
            {
                Map(text, "white", primary);
                Map(text, "mid", primary);
            }
            if (secondary != Secondary)
            {
                Map(text, "dim", secondary);
                Map(text, "tabtxt", secondary);
            }
            if (image != Green)
            {
                Map(images, "mid", image);
                Map(images, "dim", image, 222);
                foreach (string key in new[] { "grid", "faint", "pbord", "selfill", "panel", "bg", "tankback", "sil", "ptab", "hatch", "tape", "radarbg" })
                    Map(images, key, image, ((Color32)palette[key]).g);
            }
            if (ok != Green)
            {
                Map(text, "green", ok);
                Map(images, "green", ok);
                Map(images, "fill_ok", ok, 84);
#if NXF_ARGUS
                images[Rgb(ArgusStyle.ArgusMark)] = new Color32((byte)(ok >> 16), (byte)((ok >> 8) & 255), (byte)(ok & 255), 255);
#endif
            }
            if (warn != Yellow)
            {
                Map(text, "amber", warn);
                Map(images, "amber", warn);
                Map(images, "ambfill", warn, 60);
                Map(images, "fill_caution", warn, 160);
            }
            if (alert != Red)
            {
                Map(text, "red", alert);
                Map(images, "red", alert);
                Map(images, "redfill", alert, 90);
                Map(images, "fill_fail", alert, 160);
            }
            if (!hadTint && text.Count + images.Count == 0) return;
            foreach (var g in graphics)
            {
                if (!(g is Text || g is Image || g is MaskableGraphic)) continue;
                var table = g is Text ? text : images;
                var tint = g.GetComponent<HuntsmenMfdTint>();
                if (tint == null && table.Count == 0) continue;
                if (tint == null) tint = g.gameObject.AddComponent<HuntsmenMfdTint>();
                tint.Table = table;
                tint.enabled = table.Count != 0;
                g.SetVerticesDirty();
            }
        }
    }

    // Recolour generated vertices so cached rich text, static artwork and live values use
    // the same mapping. Never write back to the source colours or accumulate tints.
    sealed class HuntsmenMfdTint : BaseMeshEffect
    {
        internal Dictionary<int, Color32> Table;

        public override void ModifyMesh(VertexHelper mesh)
        {
            if (!IsActive() || Table == null) return;
            UIVertex vertex = default;
            for (int i = 0; i < mesh.currentVertCount; i++)
            {
                mesh.PopulateUIVertex(ref vertex, i);
                if (!Table.TryGetValue(HuntsmenMfdTheme.Rgb(vertex.color), out var color)) continue;
                color.a = vertex.color.a;
                vertex.color = color;
                mesh.SetUIVertex(vertex, i);
            }
        }
    }
}
