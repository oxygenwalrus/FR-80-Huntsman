using UnityEngine;
using UnityEngine.UI;
using Art = NukeOps.NX.ArgusNoticeArt;

namespace NukeOps.NX
{
    // A single batched vector mesh plus two text labels. Rebuild only when the
    // notice or a duration segment changes, even while the camera is moving.
    internal sealed class ArgusNoticeView : MaskableGraphic, Art.Surface
    {
        Graphic title, status;
        static void SetLabel(Graphic label, string value)
        {
            if (label is Text old) old.text=value;
            else ((TMPro.TextMeshProUGUI)label).text=value;
        }
        bool small;
        FlightNotice notice;
        int remaining;
        Color32 accent, line;
        VertexHelper mesh;

        internal static ArgusNoticeView Create(Transform parent, Font font, bool small)
        {
            var node = new GameObject("ARGUS flight notice", typeof(RectTransform), typeof(CanvasRenderer));
            node.SetActive(false);
            try
            {
                var view = node.AddComponent<ArgusNoticeView>();
                view.raycastTarget = false;
                view.small = small;
                var rect = view.rectTransform;
                rect.SetParent(parent, false);
                if (small)
                {
                    rect.sizeDelta = new Vector2(Art.PanelWidth, Art.PanelHeight);
                    view.title = view.Label("System", font, Art.PanelTitlePx, 2, 14);
                    view.status = view.Label("State", font, Art.PanelStatePx, 14, 21);
                    ((Text)view.status).fontStyle = FontStyle.Bold;
                }
                else
                {
                    int s = ArgusStyle.VisorSize();
                    int sub = Mathf.Max(8, Mathf.RoundToInt(s * 0.8f));
                    rect.sizeDelta = new Vector2(220f, s * 2.2f);
                    view.status = view.Label("State", font, s, 0f, s * 1.2f);
                    view.title = view.Label("System", font, sub, s * 1.15f, sub * 1.2f);
                }
                return view;
            }
            catch { Destroy(node); throw; }
        }

        Graphic Label(string name, Font font, int size, float top, float height)
        {
            var node = new GameObject(name, typeof(RectTransform));
            var rect = (RectTransform)node.transform;
            rect.SetParent(transform, false);
            rect.anchorMin = rect.anchorMax = rect.pivot = new Vector2(0, 1);
            rect.sizeDelta = new Vector2(small ? 56 : 210f, height);
            rect.anchoredPosition = new Vector2(small ? 32 : 10f, -top);
            if (!small)
            {
                var native = ArgusStyle.HudText(node, ArgusStyle.NativeLabel(), size);
                native.alignment=TMPro.TextAlignmentOptions.Left;
                return native;
            }
            var label = node.AddComponent<Text>();
            ArgusTypography.Apply(label, font, size,
                small ? TextAnchor.MiddleCenter : TextAnchor.MiddleLeft, small, small ? ArgusStyle.CockpitFloor : size - 2);
            return label;
        }

        internal void Show(FlightNotice next, float fraction, string detail = null)
        {
            int count = Mathf.CeilToInt(fraction * Art.Segments);
            if (notice != next || remaining != count)
            {
                remaining = count;
                if (notice != next)
                {
                    notice = next;
                    bool caution = ArgusFlightRules.Caution(next);
                    if (small)
                    {
                        // The MFD colour rule: the label pale green, the state word in its state colour.
                        accent = caution ? ArgusStyle.MfdAmber : ArgusStyle.MfdGreen;
                        title.color = ArgusStyle.MfdLabel;
                        line = ArgusStyle.MfdWhite;
                    }
                    else
                    {
                        // The game's HUD: one theme colour per state, subtle hierarchy on the secondary line.
                        accent = caution ? ArgusStyle.Caution : ArgusStyle.Normal;
                        title.color = new Color32(accent.r, accent.g, accent.b, 199);
                        line = accent;
                    }
                    SetLabel(title, detail ?? Art.Title(next, small));
                    SetLabel(status, Art.Status(next, small));
                    status.color = accent;
                }
                SetVerticesDirty();
            }
            if (detail != null) SetLabel(title, detail);
            if (!gameObject.activeSelf) gameObject.SetActive(true);
        }

        protected override void OnPopulateMesh(VertexHelper vh)
        {
            vh.Clear();
            mesh = vh;
            try
            {
                if (small) Art.Draw(this, notice, true, remaining);
                else if (notice != FlightNotice.None)
                {
                    // Sleek dark-glass HUD confirmation backing + 2 px animated accent bar + fine top hairline.
                    var r = rectTransform.sizeDelta;
                    float x0 = -r.x * 0.5f, x1 = r.x * 0.5f, y1 = r.y * 0.5f, y0 = -r.y * 0.5f;
                    void Quad(float ax, float ay, float bx, float by, Color32 col)
                    {
                        int i = vh.currentVertCount;
                        vh.AddVert(new Vector3(ax, by), col, Vector2.zero);
                        vh.AddVert(new Vector3(bx, by), col, Vector2.zero);
                        vh.AddVert(new Vector3(bx, ay), col, Vector2.zero);
                        vh.AddVert(new Vector3(ax, ay), col, Vector2.zero);
                        vh.AddTriangle(i, i + 1, i + 2);
                        vh.AddTriangle(i, i + 2, i + 3);
                    }
                    Quad(x0, y0, x1, y1, new Color32(0, 8, 6, 76));
                    float h = r.y * Mathf.Clamp01(remaining / (float)Art.Segments);
                    Quad(x0, y1 - h, x0 + 2.5f, y1, accent);
                    Quad(x0 + 2.5f, y1 - 1f, x1, y1, new Color32(accent.r, accent.g, accent.b, 96));
                }
            }
            finally { mesh = null; }
        }

        void Art.Surface.Quad(Art.Ink ink, float ax, float ay, float bx, float by, float cx, float cy, float dx, float dy)
        {
            Color32 tint;
            switch (ink)
            {
                case Art.Ink.Rule: tint = new Color32(accent.r,accent.g,accent.b,78); break;
                case Art.Ink.White: tint = line; break;
                default: tint = accent; break;
            }
            int i = mesh.currentVertCount;
            float left = small ? -Art.PanelWidth/2f : -Art.Width/2f;
            float top = small ? Art.PanelHeight/2f : Art.Height/2f;
            mesh.AddVert(new Vector3(left+ax, top-ay), tint, Vector2.zero);
            mesh.AddVert(new Vector3(left+bx, top-by), tint, Vector2.zero);
            mesh.AddVert(new Vector3(left+cx, top-cy), tint, Vector2.zero);
            mesh.AddVert(new Vector3(left+dx, top-dy), tint, Vector2.zero);
            mesh.AddTriangle(i,i+1,i+2);
            mesh.AddTriangle(i,i+2,i+3);
        }
    }
}
