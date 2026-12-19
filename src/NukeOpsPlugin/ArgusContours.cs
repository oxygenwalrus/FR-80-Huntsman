using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace NukeOps.NX
{
    // A fixed geographic grid. The main camera depth-tests the overlay against the world,
    // then the separate cockpit camera renders the instruments normally.
    internal sealed class ArgusContours : MonoBehaviour
    {
        const int Span = 960, Cells = 16, Width = Cells+1, Samples = Width*Width;
        const int Radius = 6, Budget = 192, RampSize = 4096;
        static readonly int BaseColor = Shader.PropertyToID("_BaseColor");
        readonly Dictionary<Vector2Int,Tile> cache = new Dictionary<Vector2Int,Tile>();
        readonly List<Vector2Int> retired = new List<Vector2Int>();
        readonly Vector3[] points = new Vector3[Samples];
        readonly Vector2[] uv = new Vector2[Samples];
        readonly Color32[] white = new Color32[Samples];
        readonly bool[] valid = new bool[Samples];
        readonly List<int> grid = new List<int>(Cells*Cells*4);
        readonly List<int> indices = new List<int>(Cells*Cells*6);
        readonly Color32[] pixels = new Color32[RampSize];
        Material surface, wire;
        MaterialPropertyBlock properties;
        Texture2D ramp;
        Mesh dome;
        int mask, progress;
        Vector2Int building;
        float lastAltitude = float.NegativeInfinity;
        bool lastNight, unavailable;

        struct Tile
        {
            public Mesh mesh;
            public bool hasGrid;
            public float born;
        }

        void Awake()
        {
            for (int i=0;i<Samples;i++) white[i]=new Color32(255,255,255,255);
            mask = LayerMask.GetMask("Statics");
            properties = new MaterialPropertyBlock();
        }

        bool Prepare()
        {
            if (surface != null) return true;
            if (unavailable) return false;
            var shader = Shader.Find("Universal Render Pipeline/Particles/Unlit");
            if (shader == null || !shader.isSupported)
            {
                unavailable=true;
                Plugin.Log.LogWarning("DAS terrain unavailable: URP unlit particles shader missing");
                return false;
            }
            surface = new Material(shader) { hideFlags=HideFlags.HideAndDontSave };
            ArgusAperture.Transparent(surface);
            surface.SetFloat("_Cull",(int)CullMode.Off);
            if (surface.HasProperty("_ZTest")) surface.SetFloat("_ZTest",(int)CompareFunction.LessEqual);
            wire = new Material(surface) { hideFlags=HideFlags.HideAndDontSave };
            ramp = new Texture2D(RampSize,1,TextureFormat.RGBA32,true) {
                wrapMode=TextureWrapMode.Clamp, filterMode=FilterMode.Trilinear, hideFlags=HideFlags.HideAndDontSave };
            surface.SetTexture("_BaseMap",ramp);
            return true;
        }

        // Filtered elevation texture. Mipmaps smooth distant contours and keep colour
        // continuous across tile boundaries without per-frame mesh or canvas rebuilds.
        void Palette(float altitude,bool night)
        {
            // Clearance colours follow the game's colour theme (alert, caution, all clear), like the rest of the visor.
            Color alert=ArgusStyle.Alert,caution=ArgusStyle.Caution,clear=ArgusStyle.Normal;
            if (lastNight==night && Mathf.Abs(lastAltitude-altitude)<2 && alert==low && caution==mid && clear==high) return;
            low=alert; mid=caution; high=clear;
            lastAltitude=altitude;
            lastNight=night;
            for (int i=0;i<RampSize;i++)
            {
                pixels[i]=Elevation(i-128,altitude,night);
            }
            ramp.SetPixels32(pixels);
            ramp.Apply(true,false);
        }

        internal static Color Elevation(float h,float altitude,bool night)
        {
            float clearance=altitude-h;
            float major=Mathf.Abs(Mathf.Repeat(h+100,200)-100);
            float minor=Mathf.Abs(Mathf.Repeat(h+25,50)-25);
            float line=Mathf.Max(.38f*Mathf.InverseLerp(2,0,minor),Mathf.InverseLerp(4,0,major));
            float atLevel=altitude>25 ? Mathf.InverseLerp(5,1,Mathf.Abs(clearance)) : 0;
            float coast=Mathf.InverseLerp(6,1,Mathf.Abs(h));
            float land=Mathf.InverseLerp(-2,1,h);
            if (night)
            {
                // Light-on-dark relief with a charcoal shoulder on the strongest lines.
                // Keep the palette neutral even when the player turns down post-processing.
                float value=Mathf.Lerp(.16f,.68f,Mathf.InverseLerp(0,1100,h));
                float edge=Mathf.InverseLerp(10,3,major);
                if (altitude>25) edge=Mathf.Max(edge,Mathf.InverseLerp(12,4,Mathf.Abs(clearance)));
                value=Mathf.Lerp(value,.065f,edge);
                value=Mathf.Lerp(value,.91f,line);
                value=Mathf.Lerp(value,.82f,coast);
                value=Mathf.Lerp(value,1,atLevel);
                float alpha=Mathf.Max(.39f+.22f*edge,Mathf.Max(.85f*line,Mathf.Max(coast,atLevel)));
                return new Color(value,value,value,alpha*land);
            }
            Color c=Color.Lerp(low,mid,Mathf.InverseLerp(-30,200,clearance));
            c=Color.Lerp(c,high,Mathf.InverseLerp(200,500,clearance));
            c=Color.Lerp(c,new Color(.9f,1,1),line);
            c=Color.Lerp(c,new Color(1,.59f,.1f),atLevel);
            c=Color.Lerp(c,new Color(.25f,.95f,.96f),coast);
            float fill=Mathf.Lerp(.34f,.06f,Mathf.InverseLerp(120,750,clearance));
            c.a=Mathf.Max(Mathf.Lerp(fill,.8f,line),Mathf.Max(coast,atLevel))*land;
            return c;
        }

        static Color low=new Color(.98f,.32f,.23f),mid=new Color(1,.76f,.19f),high=new Color(.19f,.81f,.49f);   // theme colours, set by Palette

        static Vector3 Origin(Vector2Int key) => new Vector3(key.x*Span,0,key.y*Span);
        static Vector3 Offset(Vector2Int key,Vector3 position)
            => Origin(key)+new Vector3(Span*.5f,0,Span*.5f)-position;

        internal static float DomeFade(float distance) =>
            Mathf.InverseLerp(6000,2800,distance)*Mathf.InverseLerp(500,900,distance);

        bool Next(Vector3 position,Vector3 gaze)
        {
            int x=Mathf.FloorToInt(position.x/Span), z=Mathf.FloorToInt(position.z/Span);
            float best=float.PositiveInfinity;
            for (int j=-Radius;j<=Radius;j++)
                for (int i=-Radius;i<=Radius;i++)
                {
                    var key=new Vector2Int(x+i,z+j);
                    if (cache.ContainsKey(key)) continue;
                    var delta=Offset(key,position);
                    float d=delta.magnitude;
                    if (d>Radius*Span) continue;
                    float score=d-.58f*Vector3.Dot(delta,gaze);
                    if (score>=best) continue;
                    best=score;
                    building=key;
                }
            return best<float.PositiveInfinity;
        }

        void Sample(Vector3 position,Vector3 gaze,Vector3 shift)
        {
            if (progress!=0 && Offset(building,position).sqrMagnitude>Span*Span*49) progress=0;
            if (progress==0 && !Next(position,gaze)) return;
            var origin=Origin(building)+shift;
            int stop=Mathf.Min(progress+Budget,Samples);
            for (;progress<stop;progress++)
            {
                int i=progress;
                float x=(i%Width)*(Span/Cells), z=(i/Width)*(Span/Cells);
                valid[i]=Physics.Raycast(origin+new Vector3(x,6000,z),Vector3.down,out var hit,8500,mask,QueryTriggerInteraction.Ignore);
                float h=valid[i] ? hit.point.y-origin.y : -128;
                // A small lift prevents coplanar flicker. Never bridge missing samples.
                points[i]=new Vector3(x,h+1.25f,z);
                uv[i]=new Vector2((h+128.5f)/RampSize,.5f);
            }
            if (progress<Samples) return;
            progress=0;
            indices.Clear();
            grid.Clear();
            void Edge(int a,int b)
            {
                if (!valid[a] || !valid[b] || points[a].y<=2 || points[b].y<=2) return;
                grid.Add(a); grid.Add(b);
            }
            void Triangle(int a,int b,int c)
            {
                if (!valid[a] || !valid[b] || !valid[c]) return;
                if (Mathf.Max(points[a].y,Mathf.Max(points[b].y,points[c].y))<0) return;
                indices.Add(a); indices.Add(b); indices.Add(c);
            }
            for (int j=0;j<Cells;j++)
                for (int i=0;i<Cells;i++)
                {
                    int a=j*Width+i;
                    // Each cell owns two edges. Neighbours complete the grid without
                    // duplicate seams or diagonals. Both passes share the vertex buffer.
                    Edge(a,a+1);
                    Edge(a,a+Width);
                    Triangle(a,a+Width,a+1);
                    Triangle(a+1,a+Width,a+Width+1);
                }
            Mesh mesh=null;
            if (indices.Count>0)
            {
                mesh=new Mesh { name="DAS relief",hideFlags=HideFlags.HideAndDontSave };
                mesh.vertices=points;
                mesh.uv=uv;
                mesh.colors32=white;
                mesh.subMeshCount=grid.Count>0 ? 2 : 1;
                mesh.SetTriangles(indices,0);
                if (grid.Count>0) mesh.SetIndices(grid,MeshTopology.Lines,1);
                mesh.UploadMeshData(true);
            }
            cache[building]=new Tile { mesh=mesh,hasGrid=grid.Count>0,born=Time.unscaledTime };
        }

        // Sparse wire hemisphere in metres. Its base follows a moving deck's transform.
        static Mesh Hemisphere()
        {
            var vertices=new List<Vector3>();
            var lines=new List<int>();
            void Arc(int segments,float azimuth,float elevation,bool parallel)
            {
                for (int i=0;i<=segments;i++)
                {
                    float t=i/(float)segments;
                    float az=parallel ? t*2*Mathf.PI : azimuth;
                    float el=parallel ? elevation : t*Mathf.PI*.5f;
                    if (i>0) { lines.Add(vertices.Count-1); lines.Add(vertices.Count); }
                    vertices.Add(new Vector3(Mathf.Cos(az)*Mathf.Cos(el),Mathf.Sin(el),Mathf.Sin(az)*Mathf.Cos(el)));
                }
            }
            for (int i=0;i<3;i++) Arc(96,0,i*Mathf.PI/6,true);
            for (int i=0;i<8;i++) Arc(24,i*Mathf.PI/4,0,false);
            var mesh=new Mesh { name="Landing reference", hideFlags=HideFlags.HideAndDontSave };
            mesh.SetVertices(vertices);
            var colours=new Color32[vertices.Count];
            for (int i=0;i<colours.Length;i++) colours[i]=new Color32(255,255,255,255);
            mesh.colors32=colours;
            mesh.uv=new Vector2[vertices.Count];
            mesh.SetIndices(lines,MeshTopology.Lines,0);
            mesh.UploadMeshData(true);
            return mesh;
        }

        void Submit(Camera eye,Mesh mesh,Material material,Matrix4x4 matrix,Color color,int submesh=0)
        {
            properties.SetColor(BaseColor,color);
            Graphics.DrawMesh(mesh,matrix,material,0,eye,submesh,properties,ShadowCastingMode.Off,false,null,LightProbeUsage.Off);
        }
        internal void Draw(Camera eye,float strength,bool night,float gridStrength,Transform threshold)
        {
            if (!Prepare()) return;
            if (threshold != null)
            {
                float distance=Vector3.Distance(eye.transform.position,threshold.position);
                float alpha=DomeFade(distance);
                if (alpha>0)
                {
                    if (dome==null) dome=Hemisphere();
                    var matrix=Matrix4x4.TRS(threshold.position+threshold.up*2,threshold.rotation,Vector3.one*500);
                    Submit(eye,dome,wire,matrix,night ? new Color(.85f,.92f,1,.52f*alpha) : new Color(.32f,1,1,.52f*alpha));
                }
            }
            if (strength<=0) return;
            Vector3 shift=new GlobalPosition(Vector3.zero).ToLocalPosition();
            Vector3 pos=eye.transform.position-shift;
            Palette(pos.y,night);
            pos.y=0;
            Sample(pos,eye.transform.forward,shift);
            retired.Clear();
            foreach (var pair in cache)
            {
                float distance=Offset(pair.Key,pos).magnitude;
                if (distance>Span*(Radius+1))
                {
                    if (pair.Value.mesh!=null) Destroy(pair.Value.mesh);
                    retired.Add(pair.Key);
                    continue;
                }
                if (pair.Value.mesh==null) continue;
                float alpha=strength*Mathf.InverseLerp(Span*Radius,Span*4,distance)
                    * Mathf.Clamp01((Time.unscaledTime-pair.Value.born)*3);
                if (alpha<=0) continue;
                var matrix=Matrix4x4.Translate(Origin(pair.Key)+shift);
                Submit(eye,pair.Value.mesh,surface,matrix,new Color(1,1,1,alpha));
                if (night && pair.Value.hasGrid && gridStrength>0)
                {
                    float fade=Mathf.InverseLerp(3200,1100,distance);
                    if (fade>0) Submit(eye,pair.Value.mesh,wire,matrix,new Color(1,1,1,alpha*gridStrength*fade),1);
                }
            }
            foreach (var key in retired) cache.Remove(key);
        }

        void OnDestroy()
        {
            foreach (var item in cache.Values) if (item.mesh!=null) Destroy(item.mesh);
            if (surface!=null) Destroy(surface);
            if (wire!=null) Destroy(wire);
            if (ramp!=null) Destroy(ramp);
            if (dome!=null) Destroy(dome);
        }
    }
}
