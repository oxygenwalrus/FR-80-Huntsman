using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;

namespace NukeOps.NX
{
    // Ground-only inset in the existing left recovery pane. North up, in field-relative metres.
    internal sealed class ArgusTaxi : MaskableGraphic
    {
        internal Text Title, State, Readout;
        LandingGear[] gear;
        Airbase airport;
        internal bool Arriving;
        internal Airbase ArrivalField;
        internal Transform Exit;
        Transform anchor;
        ArgusTaxiGraph graph;
        readonly List<(Vector2 a, Vector2 b, float width, bool usable, bool reversible)> strips =
            new List<(Vector2,Vector2,float,bool,bool)>();
        readonly List<Vector2> path = new List<Vector2>(), candidate = new List<Vector2>();
        float checkField, nextRoute, lastContact = -10, scale, retryGear;
        Vector2 centre, position, forward, threshold, far;
        int selected = -1;
        bool onStrip, failed;
        static Vector2 Flat(Vector3 v) => new Vector2(v.x,v.z);
        static int Course(Vector2 v) => (Mathf.RoundToInt(Mathf.Atan2(v.x,v.y)*Mathf.Rad2Deg)+360)%360;

        internal void Refresh(Aircraft aircraft, Image page)
        {
            if (failed) return;
            try
            {
                bool show = UpdateMap(aircraft);
                if (page.gameObject.activeSelf != show) page.gameObject.SetActive(show);
                if (show) SetVerticesDirty();
            }
            catch (Exception ex)
            {
                failed = true;
                page.gameObject.SetActive(false);
                Plugin.Log.LogWarning("Taxi map unavailable, retaining landing instruments: " + ex);
            }
        }

        bool UpdateMap(Aircraft ac)
        {
            float now = Time.time;
            if (gear == null || (gear.Length == 0 && now >= retryGear))
            {
                var wheels = new System.Collections.Generic.HashSet<LandingGear>(ac.GetComponentsInChildren<LandingGear>(true));
                if (ac.partLookup != null)
                    foreach (var part in ac.partLookup)
                        if (part != null && !part.IsDetached()) wheels.UnionWith(part.GetComponentsInChildren<LandingGear>(true));
                gear = new LandingGear[wheels.Count];
                wheels.CopyTo(gear);
                retryGear = now+2;
            }
            foreach (var wheel in gear)
                if (wheel != null && wheel.isActiveAndEnabled && wheel.WeightOnWheel(.01f))
                { lastContact = now; break; }
            // Absorb a brief suspension bounce, but never switch during a low approach.
            if (now < lastContact || now-lastContact > .3f || ac.NetworkHQ == null) return false;
            var pos = ac.transform.position;
            if (now >= checkField)
            {
                checkField = now+1;
                var parameters = ac.GetAircraftParameters();
                if (parameters == null) return false;
                var query = new RunwayQuery { RunwayType = RunwayQueryType.Takeoff, MinSize = parameters.takeoffDistance,
                    LandingSpeed = parameters.landingSpeed };
                // Inverno includes short strips such as Olis and Tyrzo. Ground position
                // selects the chart. Keep the full aircraft limits for departure routing.
                var chartQuery = new RunwayQuery { RunwayType = RunwayQueryType.Takeoff,
                    MinSize = 0, LandingSpeed = parameters.landingSpeed };
                var field = ac.NetworkHQ.GetNearestAirbase(pos,chartQuery);
                if (field == null || field.AttachedAirbase || !ac.NetworkHQ.ContainsAirbase(field))
                { airport = null; return false; }
                if (field != airport || anchor == null || strips.Count == 0 ||
                    (graph.Edges.Count == 0 && field.GetTaxiNetwork()?.roads?.Count > 0)) Load(field, query);
            }
            if (airport == null || anchor == null || strips.Count == 0 || !ac.NetworkHQ.ContainsAirbase(airport)) return false;
            position = Flat(pos-anchor.position);
            forward = Flat(ac.transform.forward).normalized;
            if (Mathf.Max(Mathf.Abs(position.x-centre.x),Mathf.Abs(position.y-centre.y))*scale > 82) return false;
            if (now >= nextRoute)
            {
                nextRoute = now+.4f;
                SelectRoute();
            }
            // Show the published network and ownship even where no runway is
            // suitable. Never suggest that a short field is cleared for departure.
            bool mapOnly = selected < 0;
            bool showExit = Arriving && Exit != null && ArrivalField == airport;
            if (Arriving)
            {
                path.Clear();
                if (showExit)
                {
                    path.Add(position);
                    path.Add(Flat(Exit.position-anchor.position));
                }
            }
            int heading = Course(far-threshold);
            int number = Mathf.RoundToInt(heading/10f);
            Title.text = Arriving ? "ARRIVAL" : mapOnly ? "TAXI MAP" : $"RWY {(number == 0 ? 36 : number):00}    CRS {heading:000}°";
            State.color = onStrip || path.Count > 1 ? ArgusStyle.MfdGreen : ArgusStyle.MfdAmber;
            State.text = Arriving ? (showExit ? "RUNWAY EXIT" : onStrip ? "ON RUNWAY" : "TAXI MAP") : mapOnly ? "NO DEP RWY" : onStrip ? "ON RUNWAY" : path.Count > 1 ? "TAXI   /   TO ENTRY" : "MAP ONLY";
            float speed = Flat(ac.rb.velocity).magnitude;
            string gs = PlayerSettings.unitSystem == PlayerSettings.UnitSystem.Imperial ?
                $"{speed*1.94384f:0} KT" : $"{speed*3.6f:0} KM/H";
            Readout.text = $"GS {gs}    HDG {Course(forward):000}°";
            return true;
        }

        void Load(Airbase field, RunwayQuery query)
        {
            airport = field;
            anchor = field.center != null ? field.center : field.transform;
            strips.Clear(); path.Clear(); selected = -1; nextRoute = 0;
            graph = new ArgusTaxiGraph();
            Plugin.Log.LogInfo($"Taxi map: {field.name}, {(field.runways == null ? 0 : field.runways.Length)} runway(s), {(gear == null ? 0 : gear.Length)} wheel(s) watched");
            if (field.runways == null) return;
            var origin = anchor.position;
            Vector2 lo = default, hi = default;
            foreach (var strip in field.runways)
            {
                if (strip == null || strip.Start == null || strip.End == null) continue;
                var a = Flat(strip.Start.position-origin);
                var b = Flat(strip.End.position-origin);
                if ((b-a).sqrMagnitude < 1) continue;
                if (strips.Count == 0) lo = hi = a;
                lo = Vector2.Min(lo,Vector2.Min(a,b)); hi = Vector2.Max(hi,Vector2.Max(a,b));
                strips.Add((a,b,Mathf.Max(8,strip.GetWidth()),strip.Takeoff && strip.IsSuitable(query),strip.Reversable));
            }
            var network = field.GetTaxiNetwork();
            if (network?.roads != null)
                foreach (var road in network.roads)
                {
                    if (road?.points == null || road.points.Count < 2) continue;
                    Vector2 previous = default;
                    for (int i=0; i<road.points.Count; i++)
                    {
                        // Shared endpoints may have been snapped together by the game.
                        var p = i == 0 && road.startNode != null ? road.startNode.position :
                            i == road.points.Count-1 && road.endNode != null ? road.endNode.position : road.points[i];
                        Vector2 point = Flat(p.ToLocalPosition()-origin);
                        lo = Vector2.Min(lo,point); hi = Vector2.Max(hi,point);
                        if (i > 0) graph.Link(previous,point);
                        previous = point;
                    }
                }
            centre = (lo+hi)*.5f;
            scale = 148f/Mathf.Max(300,Mathf.Max(hi.x-lo.x,hi.y-lo.y));
        }

        void SelectRoute()
        {
            selected = -1; onStrip = false; path.Clear();
            float best = float.PositiveInfinity;
            bool connected = graph.From(position);
            for (int i=0; i<strips.Count; i++)
            {
                var r = strips[i];
                if (!r.usable) continue;
                var closest = ArgusTaxiGraph.Project(position,r.a,r.b);
                if (Vector2.Distance(position,closest) <= r.width*.5f)
                {
                    bool reverse = r.reversible && Vector2.Dot(forward,r.b-r.a)<0;
                    selected = i; onStrip = true; path.Clear();
                    threshold = reverse ? r.b : r.a; far = reverse ? r.a : r.b;
                    return;
                }
                for (int j=0; j<(r.reversible ? 2 : 1); j++)
                {
                    var start = j == 0 ? r.a : r.b;
                    float distance = connected ? graph.Route(start,candidate) : float.PositiveInfinity;
                    bool routed = !float.IsInfinity(distance);
                    float score = routed ? distance + Vector2.Distance(start,candidate[candidate.Count-1]) :
                        100000 + Vector2.Distance(position,start);
                    if (score >= best) continue;
                    best = score; selected = i; threshold = start; far = j == 0 ? r.b : r.a;
                    path.Clear();
                    if (routed && distance > 1) path.AddRange(candidate);
                }
            }
        }

        Vector2 Plot(Vector2 p) => (p-centre)*scale;
        static void Line(VertexHelper vh, Vector2 a, Vector2 b, float width, Color32 c)
        {
            if (vh.currentVertCount >= 64000 || (b-a).sqrMagnitude < .001f) return;
            var d = (b-a).normalized * (width*.5f);
            var n = new Vector2(-d.y,d.x);
            int i = vh.currentVertCount;
            vh.AddVert(a-d+n,c,Vector2.zero); vh.AddVert(b+d+n,c,Vector2.zero);
            vh.AddVert(b+d-n,c,Vector2.zero); vh.AddVert(a-d-n,c,Vector2.zero);
            vh.AddTriangle(i,i+1,i+2); vh.AddTriangle(i,i+2,i+3);
        }

        protected override void OnPopulateMesh(VertexHelper vh)
        {
            vh.Clear();
            if (graph == null || strips.Count == 0) return;
            foreach (var e in graph.Edges)
            {
                if (vh.currentVertCount > 30000) break;
                Line(vh,Plot(graph.Points[e.a]),Plot(graph.Points[e.b]),1.8f,ArgusStyle.MfdFaint);
            }
            for (int i=0; i<strips.Count; i++)
            {
                var r = strips[i];
                var a = Plot(r.a); var b = Plot(r.b);
                var color = i == selected && (!Arriving || onStrip) ? ArgusStyle.MfdAmber : ArgusStyle.MfdGrey;
                Line(vh,a,b,Mathf.Clamp(r.width*scale,5,10),color);
                Line(vh,a,b,1,ArgusStyle.MfdPanel);
            }
            for (int i=1; i<path.Count; i++) Line(vh,Plot(path[i-1]),Plot(path[i]),3,ArgusStyle.MfdGreen);
            if (!Arriving && selected >= 0)
            {
                var t = Plot(threshold);
                var heading = (far-threshold).normalized;
                var side = new Vector2(heading.y,-heading.x);
                Line(vh,t-side*5,t+side*5,2,ArgusStyle.MfdWhite);
                Line(vh,t+heading*7-side*3,t+heading*12,2,ArgusStyle.MfdWhite);
                Line(vh,t+heading*7+side*3,t+heading*12,2,ArgusStyle.MfdWhite);
            }
            var p = Plot(position);
            var wing = new Vector2(forward.y,-forward.x);
            for (int i=0;i<2;i++)
            {
                var c = i==0 ? ArgusStyle.MfdBg : ArgusStyle.MfdWhite;
                float w = i==0 ? 5 : 2;
                Line(vh,p+forward*6,p-forward*4-wing*4,w,c);
                Line(vh,p+forward*6,p-forward*4+wing*4,w,c);
                Line(vh,p+forward*4,p-forward*4,w,c);
            }
        }
    }
}
