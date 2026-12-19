using System.Collections.Generic;
using UnityEngine;

namespace NukeOps.NX
{
    // Airport-relative metres, east / north. Never use the AI's mutable pathfinding state.
    internal sealed class ArgusTaxiGraph
    {
        internal readonly List<Vector2> Points = new List<Vector2>();
        internal readonly List<(int a, int b)> Edges = new List<(int, int)>();
        readonly List<List<int>> neighbours = new List<List<int>>();
        readonly Dictionary<Vector2,int> indices = new Dictionary<Vector2,int>();
        readonly List<float> cost = new List<float>();
        readonly List<int> parent = new List<int>();
        readonly List<bool> closed = new List<bool>();
        int originEdge = -1;
        Vector2 origin;

        int Index(Vector2 p)
        {
            if (indices.TryGetValue(p, out int i)) return i;
            i = Points.Count;
            Points.Add(p); indices.Add(p,i); neighbours.Add(new List<int>());
            cost.Add(0); parent.Add(-1); closed.Add(false);
            return i;
        }

        internal void Link(Vector2 a, Vector2 b)
        {
            if ((a-b).sqrMagnitude < .01f) return;
            int i = Index(a), j = Index(b);
            neighbours[i].Add(j); neighbours[j].Add(i); Edges.Add((i,j));
        }

        internal static Vector2 Project(Vector2 p, Vector2 a, Vector2 b)
        {
            Vector2 d = b-a;
            return a + d * Mathf.Clamp01(Vector2.Dot(p-a,d) / Mathf.Max(.01f,d.sqrMagnitude));
        }

        int Snap(Vector2 p, float limit, out Vector2 nearest)
        {
            int edge = -1;
            nearest = p;
            float best = limit*limit;
            for (int i=0; i<Edges.Count; i++)
            {
                var e = Edges[i];
                var q = Project(p,Points[e.a],Points[e.b]);
                float distance = (q-p).sqrMagnitude;
                if (distance >= best) continue;
                edge = i; best = distance; nearest = q;
            }
            return edge;
        }

        // Seed both ends of the current segment so a mid-block start never backtracks.
        internal bool From(Vector2 here)
        {
            originEdge = Snap(here,80,out origin);
            if (originEdge < 0) return false;
            for (int i=0; i<Points.Count; i++)
            {
                cost[i] = float.PositiveInfinity; parent[i] = -1; closed[i] = false;
            }
            var e = Edges[originEdge];
            cost[e.a] = (origin-Points[e.a]).magnitude;
            cost[e.b] = (origin-Points[e.b]).magnitude;
            while (true)
            {
                int next = -1;
                float best = float.PositiveInfinity;
                for (int i=0; i<Points.Count; i++)
                    if (!closed[i] && cost[i]<best) { next=i; best=cost[i]; }
                if (next < 0) return true;
                closed[next] = true;
                foreach (int j in neighbours[next])
                {
                    float via = best + (Points[next]-Points[j]).magnitude;
                    if (via >= cost[j]) continue;
                    cost[j] = via; parent[j] = next;
                }
            }
        }

        // Stop at the mapped pavement. Never draw an invented shortcut to a threshold.
        internal float Route(Vector2 target, List<Vector2> path)
        {
            path.Clear();
            int edge = Snap(target,120,out var end);
            if (originEdge < 0 || edge < 0) return float.PositiveInfinity;
            if (edge == originEdge)
            {
                path.Add(origin); path.Add(end);
                return (end-origin).magnitude;
            }
            var e = Edges[edge];
            float a = cost[e.a]+(end-Points[e.a]).magnitude;
            float b = cost[e.b]+(end-Points[e.b]).magnitude;
            if (float.IsInfinity(a) && float.IsInfinity(b)) return float.PositiveInfinity;
            path.Add(end);
            for (int i = a <= b ? e.a : e.b; i >= 0; i = parent[i]) path.Add(Points[i]);
            path.Add(origin); path.Reverse();
            return Mathf.Min(a,b);
        }
    }
}
