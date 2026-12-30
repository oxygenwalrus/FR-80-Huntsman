using UnityEngine;
using UnityEngine.UI;

namespace NukeOps.NX
{
    // Additive graphics in the 1024 px Huntsman layout. Never recolor a stock warning.
    internal sealed class ArgusPanels
    {
        readonly RectTransform root;
        readonly Image[] fuel, damage;
        readonly Image pip;
        readonly Text ticker;
        string previous;
        float changed;

        RectTransform Node(string name, float x, float y, float w, float h)
        {
            var rect = (RectTransform)new GameObject(name, typeof(RectTransform)).transform;
            rect.SetParent(root, false);
            rect.anchorMin = rect.anchorMax = rect.pivot = new Vector2(0, 1);
            rect.anchoredPosition = new Vector2(x, -y);
            rect.sizeDelta = new Vector2(w, h);
            return rect;
        }

        Image Line(string name, float x, float y, float w, float h)
        {
            var line = Node(name, x, y, w, h).gameObject.AddComponent<Image>();
            line.raycastTarget = false;
            return line;
        }

        Image[] Border(string name, int x, int height) => new[] {
            Line(name, x, 2, 124, 1), Line(name, x, height + 1, 124, 1),
            Line(name, x, 3, 1, height - 2), Line(name, x + 123, 3, 1, height - 2)
        };

        internal ArgusPanels(Transform parent, Font font)
        {
            root = (RectTransform)new GameObject("ARGUS panels", typeof(RectTransform)).transform;
            root.SetParent(parent, false);
            root.anchorMin = root.anchorMax = root.pivot = new Vector2(0, 1);
            root.anchoredPosition = Vector2.zero;
            root.gameObject.SetActive(false);
            fuel = Border("Fuel", 898, 116);
            damage = Border("Damage", 770, 195);
            // Between the existing missile and radar lines in the threat strip (st.msl: x 380, w 138). The pip marks ARGUS
            // as the source, so the line drops the "TALOS: " / "ARGUS: " tag; MFD floor 10 px, never shrunk below it.
            pip = Line("ARGUS", 379, 401, 3, 5);
            ticker = Node("Advisory", 384, 398, TickerWidth, 11).gameObject.AddComponent<Text>();
            ArgusTypography.Apply(ticker, font, ArgusStyle.CockpitFloor, TextAnchor.MiddleLeft, true);
        }

        internal const float TickerWidth = 134f;
        string shownFor, shown;

        // The full banner when it fits the strip at 10 px, else its short head ("ENG L FAILED - RTB" without the course,
        // "RADAR HIGHLIGHTED" without bearing and weapon). Measured once per new banner.
        string Fit(string alert, string head)
        {
            if (ReferenceEquals(alert, shownFor)) return shown;
            shownFor = alert;
            shown = ArgusRules.Untagged(alert);
            ticker.text = shown;
            if (head != null && !ReferenceEquals(head, alert) && ticker.preferredWidth > TickerWidth)
                ticker.text = shown = ArgusRules.Untagged(head);
            // No short form, or still too long: drop trailing words (never shrink under the 10 px floor or spill into the next tile).
            while (ticker.preferredWidth > TickerWidth)
            {
                int cut = shown.LastIndexOf(' ');
                if (cut <= 0) break;
                ticker.text = shown = shown.Substring(0, cut).TrimEnd(' ', '-', '/', '|');
            }
            return shown;
        }

        static void Paint(Image[] edges, Color color)
        {
            foreach (var edge in edges) edge.color = color;
        }

        internal void Draw(ArgusState state)
        {
            string alert = state.BannerText ?? state.DamageText;
            bool visible = ArgusOptions.Compact ? state.PulseDamagePanel || state.PulseFuelPanel || state.RtbActive
                : alert != null || state.RtbActive || state.PulseDamagePanel;
            if (root.gameObject.activeSelf != visible) root.gameObject.SetActive(visible);
            string head = state.BannerText != null ? state.BannerHead ?? alert : alert;
            if (previous != head) { changed = Time.time; previous = head; }
            if (!visible) return;
            float t = 0.5f + 0.5f * Mathf.Cos(Time.time * 8f);
            Color amber = ArgusStyle.MfdAmber, red = ArgusStyle.MfdRed;
            Paint(fuel, state.PulseFuelPanel ? Color.Lerp(ArgusStyle.MfdBorder, amber, t) : Color.clear);
            Paint(damage, state.PulseDamagePanel ? Color.Lerp(red, amber, t) : Color.clear);
            pip.enabled = ticker.enabled = alert != null;
            if (alert == null) return;
            pip.color = Time.time - changed < 1.5f ? Color.Lerp(Color.clear, ArgusStyle.ArgusMark, t) : ArgusStyle.ArgusMark;
            // The MFD colour rule: warning red, caution amber, an information line is a normal state (green).
            ticker.color = state.BannerSeverity == ArgusSeverity.Critical ? red :
                state.BannerSeverity == ArgusSeverity.Info ? ArgusStyle.MfdGreen : amber;
            var text = Fit(alert, state.BannerText != null ? state.BannerHead : null);
            if (!ReferenceEquals(ticker.text, text)) ticker.text = text;
        }

        internal void Dispose()
        {
            if (root != null) { root.gameObject.SetActive(false); Object.Destroy(root.gameObject); }
        }
    }


    internal sealed class TalosScope
    {
        static readonly string[] ranks = { "T1", "T2", "T3" };
        readonly Text[] tags = new Text[ranks.Length];
        readonly System.Func<Vector3, Vector2> project;
        readonly System.Action<string, Vector2, Vector2, Color> line;
        Vector2 own;
        float radius;

        internal TalosScope(RectTransform parent, Font font, System.Func<Vector3, Vector2> project,
            System.Action<string, Vector2, Vector2, Color> line)
        {
            this.project = project;
            this.line = line;
            for (int i = 0; i < tags.Length; i++)
            {
                var rect = (RectTransform)new GameObject(ranks[i], typeof(RectTransform)).transform;
                rect.SetParent(parent, false);
                rect.anchorMin = rect.anchorMax = new Vector2(0f, 1f);
                rect.sizeDelta = new Vector2(20, 12);
                var text = rect.gameObject.AddComponent<Text>();
                ArgusTypography.Apply(text, font, ArgusStyle.CockpitFloor, TextAnchor.MiddleCenter, true);
                text.text = ranks[i];
                tags[i] = text;
            }
        }

        internal void Draw(TalosBus bus, Vector2 center, float scopeRadius, bool showEnvelopes)
        {
            foreach (var tag in tags) tag.enabled = false;
            if (bus == null || scopeRadius <= 0) return;
            own = center;
            radius = scopeRadius;
            var state = bus.Talos;
            if (state.Hades == TalosHadesStatus.Engaging && state.Engaged.Positioned)
            {
                var end = Clamp(project(state.Engaged.Position), 0);
                for (int i = 0; i < 12; i += 2)
                    Stroke(Vector2.Lerp(own, end, i / 12f), Vector2.Lerp(own, end, (i + 1) / 12f), ArgusHmd.Green);
            }
            int rank = 0;
            for (int i = 0; i < state.Count; i++)
            {
                var item = bus.Threat(i);
                if (!item.Positioned || (item.Stage < ThreatStage.Track && !item.IsMissile)) continue;
                var p = project(item.Position);
                if (item.HadesMasked) Ring(Clamp(p, 5), 5, 8, ArgusHmd.Amber);
                if (rank >= ranks.Length) continue;
                var tag = tags[rank++];
                tag.enabled = true;
                tag.color = item.Stage >= ThreatStage.Guide ? ArgusHmd.Red : ArgusHmd.Amber;
                var at = Clamp(p + new Vector2(12, -9), 10);
                tag.rectTransform.anchoredPosition = new Vector2(at.x, -at.y);
            }
            if (state.Isolation && state.Isolated.Positioned)
            {
                var item = state.Isolated;
                var raw = project(item.Position);
                var p = Clamp(raw, 11);
                float pulse = 0.5f + 0.5f * Mathf.Cos(Time.time * 8f);
                Color color = Color.Lerp(ArgusHmd.Amber, ArgusHmd.Red, pulse);
                Ring(p, 7 + 3 * pulse, 12, color);
                if (showEnvelopes && item.EnvelopeRange > 0 && !(item.Unit is Aircraft) && !(item.Unit is Ship))
                {
                    float extent = (project(item.Position + Vector3.right * item.EnvelopeRange) - raw).magnitude;
                    color.a = 0.45f;
                    Ring(raw, extent, 48, color);
                }
            }
        }

        Vector2 Clamp(Vector2 position, float inset) => own + Vector2.ClampMagnitude(position - own, Mathf.Max(0, radius - inset));

        void Ring(Vector2 center, float range, int segments, Color color)
        {
            var previous = center + Vector2.right * range;
            for (int i = 1; i <= segments; i++)
            {
                float angle = i * (2 * Mathf.PI / segments);
                var next = center + new Vector2(Mathf.Cos(angle), Mathf.Sin(angle)) * range;
                Stroke(previous, next, color);
                previous = next;
            }
        }

        void Stroke(Vector2 a, Vector2 b, Color color)
        {
            if ((a - own).sqrMagnitude > radius * radius || (b - own).sqrMagnitude > radius * radius) return;
            line("T_line", a, b, color);
        }
    }
}
