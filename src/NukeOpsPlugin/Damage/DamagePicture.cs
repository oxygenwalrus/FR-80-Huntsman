using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;

namespace NukeOps.NX
{
    /// <summary>
    /// The aircraft on the damage page, whole, seen from above, by its real outline (DamagePlan, made from the model by outline.py). It takes the
    /// place of the prefab's dm.z / dm.rim / dm.edge pictures, which end at the wing root's frame and cut the tiperons, the nose and the tail off.
    ///   sound    a few large areas (body, wing, slats, elevons, tiperon) in dark green, the moving surfaces a shade lighter; no line between parts that belong together
    ///   hurt     that part alone comes out of its area, solid, amber or red as DamageRules judges it
    ///   gone     hollow, in one piece with what it carried, with its outline in that colour; the aircraft's own outline ends there
    /// What is hurt is named beside the wing ("TIPERON") with a line to the part. Redrawn only when something changed.
    /// Units are the layout's (1024 x 512, y down); palette colours only, so that HuntsmenMfdTheme can recolour it.
    /// </summary>
    internal sealed class DamagePicture : MaskableGraphic
    {
        // the pane between its title and the fault rows, and down to the "ALL NOMINAL" line while there are no rows
        const float X = 770f, Y = 17f, W = 124f, HurtH = 90f, SoundH = 112f;
        const int TagRows = 3;
        const float TagStep = 11f, TagFoot = 41f, TagInset = 2f;               // the lowest tag's bottom; the leading edge starts under it

        struct Tag { public int part; public Vector2 at; public Text text; public bool on; }

        readonly Tag[] left = new Tag[TagRows], right = new Tag[TagRows];
        readonly PartState[] state = new PartState[DamageRules.Count];
        readonly DamageLevel[] level = new DamageLevel[DamageRules.Count];
        readonly Vector2[] centre = new Vector2[DamageRules.Count];           // cm, aircraft axes
        readonly DamagePlan.Shape[] shapes = new DamagePlan.Shape[DamageRules.Count];
        Color32 sound, surface, edge, back, amber, red, amberBack, redBack;
        float scale;
        Vector2 origin;
        bool drawn;

        internal static DamagePicture Create(Transform parent, int sibling, Text style, Dictionary<string, Color> palette)
        {
            var go = new GameObject("dm.picture", typeof(RectTransform)) { layer = parent.gameObject.layer };
            var r = Place(go, parent, X, Y, W, SoundH);
            r.SetSiblingIndex(sibling);
            var p = go.AddComponent<DamagePicture>();
            p.raycastTarget = false;
            p.sound = palette["grid"]; p.surface = palette["faint"]; p.edge = palette["edge"]; p.back = palette["bg"];
            p.amber = palette["amber"]; p.red = palette["red"]; p.amberBack = palette["ambfill"]; p.redBack = palette["redfill"];
            foreach (var shape in DamagePlan.Shapes)
            {
                int i = DamageRules.PartOf(shape.Part);
                p.shapes[i] = shape;
                p.centre[i] = Centre(shape);
            }
            for (int i = 0; i < 3; i++) p.centre[DamageRules.GearNose + i] = new Vector2(DamagePlan.Gear[2 * i], DamagePlan.Gear[2 * i + 1]);
            for (int i = 0; i < TagRows; i++)
            {
                p.left[i].text = Label(go.transform, style, i, TextAnchor.MiddleLeft);
                p.right[i].text = Label(go.transform, style, i, TextAnchor.MiddleRight);
            }
            p.Frame(true);
            return p;
        }

        static RectTransform Place(GameObject go, Transform parent, float x, float y, float w, float h)
        {
            var r = (RectTransform)go.transform;
            r.SetParent(parent, false);
            r.anchorMin = r.anchorMax = r.pivot = new Vector2(0f, 1f);
            r.anchoredPosition = new Vector2(x, -y);
            r.sizeDelta = new Vector2(w, h);
            return r;
        }

        static Text Label(Transform parent, Text style, int row, TextAnchor anchor)
        {
            var go = new GameObject("dm.tag", typeof(RectTransform)) { layer = parent.gameObject.layer };
            Place(go, parent, TagInset, TagFoot - TagStep * (row + 1), W - 2f * TagInset, TagStep);
            var t = go.AddComponent<Text>();
            t.font = style.font; t.fontStyle = style.fontStyle; t.fontSize = 10; t.alignment = anchor;
            t.horizontalOverflow = HorizontalWrapMode.Overflow; t.verticalOverflow = VerticalWrapMode.Overflow;
            t.raycastTarget = false;
            go.SetActive(false);
            return t;
        }

        // the middle of the part's area
        static Vector2 Centre(DamagePlan.Shape s)
        {
            var sum = Vector2.zero;
            float area = 0f;
            for (int i = 0; i < s.Fill.Length; i += 3)
            {
                Vector2 a = At(s.Ring, s.Fill[i]), b = At(s.Ring, s.Fill[i + 1]), c = At(s.Ring, s.Fill[i + 2]);
                float t = Mathf.Abs((b.x - a.x) * (c.y - a.y) - (b.y - a.y) * (c.x - a.x));
                sum += (a + b + c) * (t / 3f);
                area += t;
            }
            return sum / area;
        }

        static Vector2 At(short[] points, int i) => new Vector2(points[2 * i], points[2 * i + 1]);

        // the whole aircraft as large as the room allows, tiperon to tiperon and nose to tail
        void Frame(bool nothingHurt)
        {
            float h = nothingHurt ? SoundH : HurtH;
            const float length = DamagePlan.Nose - DamagePlan.Aft, span = DamagePlan.Right - DamagePlan.Left;
            scale = Mathf.Min((W - 4f) / span, (h - 2f) / length);
            origin = new Vector2(W * 0.5f - scale * 0.5f * (DamagePlan.Right + DamagePlan.Left), -h * 0.5f - scale * 0.5f * (DamagePlan.Nose + DamagePlan.Aft));
        }

        Vector2 Plot(Vector2 p) => origin + p * scale;

        internal void Show(DamageReport report)
        {
            bool same = drawn;
            for (int i = 0; i < state.Length; i++)
            {
                if (state[i] == report.State[i] && level[i] == report.Level[i]) continue;
                state[i] = report.State[i]; level[i] = report.Level[i];
                same = false;
            }
            if (same) return;
            drawn = true;
            Frame(report.Faults.Count == 0);
            Name(report);
            SetVerticesDirty();
        }

        // The worst faults, up to three a side: a tag stands on its part's side (the fuselage's on the emptier one), the part farthest out on the lowest row, so that no two lines cross.
        void Name(DamageReport report)
        {
            int l = 0, r = 0;
            for (int i = 0; i < report.Faults.Count; i++)
            {
                int part = report.Faults[i].Part;
                var side = DamageRules.Parts[part].Side;
                if (side == DamageSide.Left || (side == DamageSide.None && l <= r)) { if (l < TagRows) left[l++].part = part; }
                else if (r < TagRows) right[r++].part = part;
            }
            Fill(left, l);
            Fill(right, r);
        }

        void Fill(Tag[] tags, int count)
        {
            for (int i = 1; i < count; i++)
                for (int j = i; j > 0 && Mathf.Abs(centre[tags[j].part].x) > Mathf.Abs(centre[tags[j - 1].part].x); j--)
                {
                    int swap = tags[j].part; tags[j].part = tags[j - 1].part; tags[j - 1].part = swap;
                }
            for (int i = 0; i < TagRows; i++)
            {
                tags[i].on = i < count;
                if (tags[i].text.gameObject.activeSelf != tags[i].on) tags[i].text.gameObject.SetActive(tags[i].on);
                if (!tags[i].on) continue;
                tags[i].text.text = DamageRules.Parts[tags[i].part].Tag;
                tags[i].text.color = Ink(tags[i].part);
                tags[i].at = Plot(centre[tags[i].part]);
            }
        }

        Color32 Ink(int part) => level[part] == DamageLevel.Critical ? red : amber;

        protected override void OnPopulateMesh(VertexHelper mesh)
        {
            mesh.Clear();
            foreach (var panel in DamagePlan.Panels) Area(mesh, panel.Ring, panel.Fill, panel.Moving ? surface : sound);
            for (int i = 0; i < shapes.Length; i++)
                if (Marked(i)) Area(mesh, Outline(i), Torn(i) ? shapes[i].TornFill : shapes[i].Fill, state[i] == PartState.Gone ? (level[i] == DamageLevel.Critical ? redBack : amberBack) : Ink(i));
            for (int i = 0; i < shapes.Length; i++)
            {
                if (shapes[i] == null || state[i] != PartState.Sound) continue;
                foreach (var line in shapes[i].Edge) Path(mesh, line, false, 0.8f, edge);
            }
            Path(mesh, DamagePlan.Canopy, true, 0.6f, back);
            for (int i = 0; i < shapes.Length; i++)      // over the sound neighbours
                if (Marked(i)) Path(mesh, Outline(i), true, 1f, Ink(i));
            for (int i = DamageRules.GearNose; i <= DamageRules.GearRight; i++) if (state[i] != PartState.Sound) Leg(mesh, Plot(centre[i]), Ink(i));
            Leaders(mesh, left, 1f);
            Leaders(mesh, right, -1f);
        }

        // a part that came off takes what it carries along as one piece
        bool Torn(int i) => i >= 0 && state[i] == PartState.Gone && shapes[i] != null && shapes[i].Torn != null;
        bool Marked(int i) => shapes[i] != null && state[i] != PartState.Sound && !Torn(DamageRules.Parts[i].Parent);
        short[] Outline(int i) => Torn(i) ? shapes[i].Torn : shapes[i].Ring;

        void Area(VertexHelper mesh, short[] ring, short[] fill, Color32 ink)
        {
            int at = mesh.currentVertCount;
            for (int v = 0; v < ring.Length / 2; v++) mesh.AddVert(Plot(At(ring, v)), ink, Vector2.zero);
            for (int t = 0; t < fill.Length; t += 3) mesh.AddTriangle(at + fill[t], at + fill[t + 1], at + fill[t + 2]);
        }

        void Leg(VertexHelper mesh, Vector2 at, Color32 ink)
        {
            Line(mesh, at + new Vector2(0f, 3.4f), at - new Vector2(0f, 3.4f), 5.4f, back);
            Line(mesh, at + new Vector2(0f, 2.4f), at - new Vector2(0f, 2.4f), 3.4f, ink);
        }

        // From the lowest tag straight down to its part, from the ones above it past the end of the longest tag and down.
        void Leaders(VertexHelper mesh, Tag[] tags, float inward)
        {
            float clear = 0f;
            for (int i = 0; i < TagRows; i++) if (tags[i].on) clear = Mathf.Max(clear, tags[i].text.preferredWidth);
            float side = inward > 0f ? TagInset : W - TagInset;
            for (int i = 0; i < TagRows; i++)
            {
                if (!tags[i].on) continue;
                var ink = Ink(tags[i].part);
                var to = tags[i].at;
                float end = side + inward * (tags[i].text.preferredWidth + 1.5f), bend = side + inward * (clear + 4f);
                float y = -(TagFoot - TagStep * (i + 0.5f));
                Vector2 from;
                if (i == 0 && (end - to.x) * inward > 0f) from = new Vector2(Mathf.Clamp(to.x, Mathf.Min(side, end), Mathf.Max(side, end)), -TagFoot);
                else
                {
                    from = new Vector2(bend, y);
                    Line(mesh, new Vector2(end, y), from, 0.7f, ink);
                }
                Line(mesh, from, to, 0.7f, ink);
                Line(mesh, to - new Vector2(1.6f, 0f), to + new Vector2(1.6f, 0f), 3.2f, back);
                Line(mesh, to - new Vector2(0.9f, 0f), to + new Vector2(0.9f, 0f), 1.8f, ink);
            }
        }

        void Path(VertexHelper mesh, short[] points, bool closed, float width, Color32 ink)
        {
            int n = points.Length / 2;
            for (int i = closed ? 0 : 1; i < n; i++) Line(mesh, Plot(At(points, (i + n - 1) % n)), Plot(At(points, i)), width, ink);
        }

        // a stroke with a soft rim of a third of a unit: the page is drawn at two pixels to the unit without anti-aliasing
        static void Line(VertexHelper mesh, Vector2 a, Vector2 b, float width, Color32 ink)
        {
            const float soft = 0.35f;
            var along = b - a;
            if (along.sqrMagnitude < 1e-6f) return;
            var n = Vector2.Perpendicular(along.normalized);
            var none = ink;
            none.a = 0;
            float half = width * 0.5f;
            int at = mesh.currentVertCount;
            for (int k = 0; k < 4; k++)
            {
                float off = k == 0 ? half + soft : k == 1 ? half : k == 2 ? -half : -half - soft;
                var c = k == 0 || k == 3 ? none : ink;
                mesh.AddVert(a + n * off, c, Vector2.zero);
                mesh.AddVert(b + n * off, c, Vector2.zero);
            }
            for (int k = 0; k < 6; k += 2)
            {
                mesh.AddTriangle(at + k, at + k + 1, at + k + 3);
                mesh.AddTriangle(at + k, at + k + 3, at + k + 2);
            }
        }
    }
}
