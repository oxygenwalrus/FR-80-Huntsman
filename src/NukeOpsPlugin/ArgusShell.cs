using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

namespace NukeOps.NX
{
    // Camera-local copy of the D19 shell. The screen panes and controls are separate renderers.
    internal sealed class ArgusShell
    {
        internal static float Feather(float cosine,float outer,float inner)
        {
            float t=Mathf.InverseLerp(outer,inner,cosine);
            return t*t*(3-2*t);
        }

        internal static float Opacity(float mask,float opening,float bezel)
            => 1-opening*.82f*mask*(1-.92f*bezel);

        internal static float Bezel(float distance)
            => Mathf.SmoothStep(1,0,Mathf.InverseLerp(.018f,.065f,distance));

        internal struct Ridge
        {
            internal int a,b;
            internal Vector3 first,second;
            internal int count;
            internal bool Feature => count==1 || (count==2 && Vector3.Dot(first,second)<.65f);
            internal bool Facing(Vector3 toEye)
                => Vector3.Dot(first,toEye)>0 || (count==2 && Vector3.Dot(second,toEye)>0);
        }

        // Weld positions only for adjacency. UV islands and split normals stay intact on the surface.
        internal static List<Ridge> Ridges(Vector3[] points,int[][] faces)
        {
            var weld=new Dictionary<Vector3Int,int>();
            var ids=new int[points.Length];
            for (int i=0;i<points.Length;i++)
            {
                Vector3Int key=Vector3Int.RoundToInt(points[i]*10000);
                if (!weld.TryGetValue(key,out int id)) weld[key]=id=i;
                ids[i]=id;
            }
            var edges=new Dictionary<(int,int),Ridge>();
            void Add(int a,int b,Vector3 n)
            {
                a=ids[a]; b=ids[b];
                if (a>b) (a,b)=(b,a);
                if ((points[a]-points[b]).sqrMagnitude<.045f*.045f) return;
                if (!edges.TryGetValue((a,b),out Ridge edge))
                    edge=new Ridge { a=a,b=b,first=n };
                else edge.second=n;
                edge.count++;
                edges[(a,b)]=edge;
            }
            foreach (var triangles in faces)
                for (int i=0;i<triangles.Length;i+=3)
                {
                    int a=triangles[i], b=triangles[i+1], c=triangles[i+2];
                    var n=Vector3.Cross(points[b]-points[a],points[c]-points[a]).normalized;
                    if (n.sqrMagnitude<.5f) continue;
                    Add(a,b,n); Add(b,c,n); Add(c,a,n);
                }
            var result=new List<Ridge>();
            foreach (var edge in edges.Values) if (edge.Feature) result.Add(edge);
            return result;
        }

        // Some floor triangles span almost two metres. Bisect long edges once at bind
        // time so a narrow gaze cone can open in the middle of a flat panel.
        internal static void Refine(List<Vector3> p,List<Vector2> uv,List<Vector3> normals,int[][] faces)
        {
            var midpoints=new Dictionary<(int,int),int>();
            var output=new List<int>();
            void Split(int a,int b,int c)
            {
                float ab=(p[a]-p[b]).sqrMagnitude,bc=(p[b]-p[c]).sqrMagnitude,ca=(p[c]-p[a]).sqrMagnitude;
                float longest=Mathf.Max(ab,Mathf.Max(bc,ca));
                if (longest<=.12f*.12f)
                {
                    output.Add(a); output.Add(b); output.Add(c);
                    return;
                }
                if (bc==longest) (a,b,c)=(b,c,a);
                else if (ca==longest) (a,b,c)=(c,a,b);
                var key=a<b ? (a,b) : (b,a);
                if (!midpoints.TryGetValue(key,out int m))
                {
                    if (p.Count>=100000) throw new InvalidOperationException("D19 shell exceeds aperture vertex budget");
                    midpoints[key]=m=p.Count;
                    p.Add((p[a]+p[b])*.5f);
                    uv.Add((uv[a]+uv[b])*.5f);
                    normals.Add((normals[a]+normals[b]).normalized);
                }
                Split(a,m,c); Split(m,b,c);
            }
            for (int j=0;j<faces.Length;j++)
            {
                output.Clear();
                var t=faces[j];
                for (int i=0;i<t.Length;i+=3) Split(t[i],t[i+1],t[i+2]);
                faces[j]=output.ToArray();
            }
        }

        MeshFilter filter;
        Mesh original,copy;
        Material[] materials;
        Material[] sources;
        Vector3[] positions;
        Color32[] colours;
        float[] mask;
        float[] guard;
        List<Ridge> ridges;
        bool swapped, failed;
        int surfaceCount;

        internal void Prepare(MeshRenderer renderer,List<MeshRenderer> panels)
        {
            var next=renderer.GetComponent<MeshFilter>();
            if (failed || next==null || (filter==next && original==next.sharedMesh)) return;
            Dispose();
            filter=next;
            original=next.sharedMesh;
            if (original==null || !original.isReadable) return;
            var shader=Shader.Find("Universal Render Pipeline/Particles/Unlit");
            if (shader==null || !shader.isSupported) return;
            sources=renderer.sharedMaterials;
            if (sources.Length!=original.subMeshCount) return;
            foreach (var source in sources)
                if (source==null || !source.HasProperty("_BaseMap") || source.renderQueue>=3000) return;
            var v=original.vertices;
            var uv=new List<Vector2>(original.uv);
            var normals=new List<Vector3>(original.normals);
            if (v.Length!=uv.Count || v.Length!=normals.Count) return;
            var faces=new int[sources.Length][];
            for (int j=0;j<faces.Length;j++) faces[j]=original.GetTriangles(j);
            ridges=Ridges(v,faces);
            var points=new List<Vector3>(v);
            Refine(points,uv,normals,faces);
            surfaceCount=points.Count;
            guard=new float[surfaceCount];
            mask=new float[surfaceCount];
            foreach (var panel in panels)
            {
                if (panel.gameObject.layer!=renderer.gameObject.layer) continue;
                var local=panel.transform.worldToLocalMatrix*renderer.transform.localToWorldMatrix;
                var bounds=panel.localBounds;
                var lo=bounds.min; var hi=bounds.max;
                for (int i=0;i<surfaceCount;i++)
                {
                    Vector3 point=local.MultiplyPoint3x4(points[i]);
                    float d=(point-Vector3.Min(hi,Vector3.Max(lo,point))).sqrMagnitude;
                    if (d<.065f*.065f) guard[i]=Mathf.Max(guard[i],Bezel(Mathf.Sqrt(d)));
                }
            }
            var lines=new int[2*ridges.Count];
            for (int i=0;i<lines.Length;i++)
            {
                var edge=ridges[i/2];
                lines[i]=points.Count;
                points.Add(points[i%2==0 ? edge.a : edge.b]);
                uv.Add(Vector2.zero);
                normals.Add(edge.first);
            }
            positions=points.ToArray();
            colours=new Color32[positions.Length];
            copy=new Mesh { name="D19 feathered aperture",hideFlags=HideFlags.HideAndDontSave,
                indexFormat=positions.Length>65535 ? IndexFormat.UInt32 : IndexFormat.UInt16 };
            copy.MarkDynamic();
            copy.SetVertices(points);
            copy.SetNormals(normals);
            copy.SetUVs(0,uv);
            copy.subMeshCount=faces.Length+1;
            for (int i=0;i<faces.Length;i++) copy.SetTriangles(faces[i],i);
            copy.SetIndices(lines,MeshTopology.Lines,faces.Length);
            materials=new Material[faces.Length+1];
            var lit=Shader.Find("Universal Render Pipeline/Particles/Lit");
            for (int i=0;i<materials.Length;i++)
            {
                bool line=i==faces.Length;
                var m=new Material(!line && lit!=null && lit.isSupported ? lit : shader) { hideFlags=HideFlags.HideAndDontSave };
                materials[i]=m;
                ArgusAperture.Transparent(m);
                if (line) { m.renderQueue=3010; continue; }
                var src=sources[i];
                m.SetTexture("_BaseMap",src.GetTexture("_BaseMap"));
                m.SetTextureScale("_BaseMap",src.GetTextureScale("_BaseMap"));
                m.SetTextureOffset("_BaseMap",src.GetTextureOffset("_BaseMap"));
                m.SetColor("_BaseColor",src.GetColor("_BaseColor"));
                if (src.HasProperty("_Cull")) m.SetFloat("_Cull",src.GetFloat("_Cull"));
            }
        }

        internal bool Apply(MeshRenderer renderer,List<Material> current,Camera cam,float opening,
            float width,float outline,bool night)
        {
            if (failed || copy==null || filter==null || filter.gameObject!=renderer.gameObject ||
                filter.sharedMesh!=original || sources.Length!=current.Count) return false;
            for (int i=0;i<current.Count;i++) if (current[i]!=sources[i]) return false;
            var eye=renderer.transform.InverseTransformPoint(cam.transform.position);
            var gaze=renderer.transform.InverseTransformDirection(cam.transform.forward);
            float inner=Mathf.Cos(14*Mathf.Deg2Rad),outer=Mathf.Cos((14+width)*Mathf.Deg2Rad);
            for (int i=0;i<surfaceCount;i++)
            {
                Vector3 delta=positions[i]-eye;
                float cosine=Vector3.Dot(delta,gaze)/Mathf.Sqrt(Mathf.Max(1e-8f,delta.sqrMagnitude));
                mask[i]=Feather(cosine,outer,inner);
                float opacity=Opacity(mask[i],opening,guard[i]);
                colours[i]=new Color32(255,255,255,(byte)(255*opacity+.5f));
            }
            Color32 tint=night ? new Color32(232,240,255,255) : (Color32)ArgusStyle.Normal;   // day: the game's HUD colour (theme); night: the NVG white
            for (int i=0;i<ridges.Count;i++)
            {
                var edge=ridges[i];
                var mid=(positions[edge.a]+positions[edge.b])*.5f;
                float weight=edge.Facing(eye-mid) ? outline*opening : 0;
                colours[surfaceCount+2*i]=LineColour(tint,mask[edge.a]*weight);
                colours[surfaceCount+2*i+1]=LineColour(tint,mask[edge.b]*weight);
            }
            copy.colors32=colours;
            swapped=true;
            filter.sharedMesh=copy;
            renderer.sharedMaterials=materials;
            return true;
        }

        static Color32 LineColour(Color32 tint,float weight)
        {
            byte alpha=(byte)(255*weight);
            tint.a=alpha;
            return tint;
        }

        internal void Restore()
        {
            if (swapped && filter!=null && filter.sharedMesh==copy) filter.sharedMesh=original;
            swapped=false;
        }

        internal void Disable(Exception error)
        {
            Dispose();
            failed=true;
            Plugin.Log.LogWarning("D19 using material fade: "+error.Message);
        }
        internal void Dispose()
        {
            Restore();
            if (copy!=null) Object.Destroy(copy);
            if (materials!=null) foreach (var material in materials) if (material!=null) Object.Destroy(material);
            filter=null; copy=null; materials=null;
        }
    }
}
