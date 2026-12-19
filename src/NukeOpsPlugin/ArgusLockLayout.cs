using System.Collections.Generic;
using UnityEngine;

namespace NukeOps.NX
{
    // Screen space only. Connected components keep a long, closely spaced column
    // together even when its two ends are well apart.
    internal sealed class ArgusLockLayout
    {
        internal readonly List<Vector2> Points = new List<Vector2>();
        readonly List<int> groups = new List<int>();
        internal readonly List<Vector2> Neighbours = new List<Vector2>();
        internal readonly List<Rect> Reserved = new List<Rect>();

        internal void Clear()
        {
            Points.Clear();
            groups.Clear();
            Neighbours.Clear();
            Reserved.Clear();
        }

        internal void Add(Vector2 point)
        {
            int group = Points.Count;
            groups.Add(group);
            for (int i = 0; i < Points.Count; i++)
            {
                if ((Points[i] - point).sqrMagnitude > 40f * 40f || groups[i] == group) continue;
                int old = Mathf.Max(group, groups[i]);
                group = Mathf.Min(group, groups[i]);
                for (int j = 0; j < groups.Count; j++)
                    if (groups[j] == old) groups[j] = group;
            }
            Points.Add(point);
        }

        internal int IncludePrimary(Vector2 point)
        {
            Add(point);
            return groups[groups.Count - 1];
        }

        internal int Size(int root)
        {
            int n = 0;
            foreach (int group in groups) if (group == root) n++;
            return n;
        }

        internal int Density(Rect area)
        {
            int n = 0;
            foreach (var p in Points) if (area.Contains(p)) n++;
            foreach (var p in Neighbours) if (area.Contains(p)) n++;
            return n;
        }

        internal bool Free(Rect area)
        {
            foreach (var used in Reserved) if (used.Overlaps(area)) return false;
            return true;
        }

        // For a row running through both sides of the wrap, try just above
        // and below it, keeping the first placement in a tie.
        internal float ClearRow(Rect area, float step, float bottom, float top)
        {
            int best = Density(area);
            if (best == 0) return 0f;
            float shift = 0f;
            float start = area.y;
            for (int sign = 1; sign >= -1; sign -= 2)
            {
                area.y = start + sign * step;
                if (area.yMin < bottom || area.yMax > top) continue;
                int score = Density(area);
                if (score >= best) continue;
                best = score;
                shift = sign * step;
            }
            return shift;
        }

        internal bool PreferRight(Vector2 p, float width, float height, float halfWidth, bool fallback)
        {
            float reach = width + 60f;
            if (p.x + reach > halfWidth && p.x > 0f) return false;
            if (p.x - reach < -halfWidth && p.x < 0f) return true;
            int left = Density(new Rect(p.x - reach, p.y - height, reach - 1f, 2f * height));
            int right = Density(new Rect(p.x + 1f, p.y - height, reach, 2f * height));
            return left == right ? fallback : left > right;
        }
    }
}
