using System.Collections.Generic;
using UnityEngine;

namespace NukeOps.NX
{
    // All additions are visual children of the corresponding engine. No colliders or UnitParts.
    internal static class Belly
    {
        static Mesh rim, port, starboard, guide;

        // Rings run counterclockwise as seen from outside. Duplicate face vertices for crisp bevels.
        sealed class Shell
        {
            readonly List<Vector3> points = new List<Vector3>();
            readonly List<Vector2> uv = new List<Vector2>();
            Vector3[] last;
            void Face(Vector3 a, Vector3 b, Vector3 c, int slot)
            {
                points.Add(a); points.Add(b); points.Add(c);
                for(int k=0;k<3;k++) uv.Add(new Vector2((slot+(k==1?.65f:.35f))/12f,k==2?.65f:.35f));
            }
            internal void Ring(Vector3[] next, int slot)
            {
                if(last!=null) for(int i=0;i<next.Length;i++){
                    int j=(i+1)%next.Length;
                    Face(last[i],last[j],next[j],slot);
                    Face(last[i],next[j],next[i],slot);
                }
                last=next;
            }
            internal Mesh Finish(string name,int slot)
            {
                for(int i=2;i<last.Length;i++)Face(last[0],last[i-1],last[i],slot);
                var m=new Mesh{name=name};
                m.SetVertices(points); m.SetUVs(0,uv);
                var indices=new int[points.Count];
                for(int i=0;i<indices.Length;i++) indices[i]=i;
                m.triangles=indices; m.RecalculateNormals();m.RecalculateTangents();m.RecalculateBounds();
                return m;
            }
        }

        static Vector3[] Outline(float w,float l,float depth,int half=0)
        {
            float c=.049f;
            var a=new[]{new Vector3(-w+c,-depth,-l),new Vector3(w-c,-depth,-l),
                new Vector3(w,-depth,-l+c),new Vector3(w,-depth,l-c),
                new Vector3(w-c,-depth,l),new Vector3(-w+c,-depth,l),
                new Vector3(-w,-depth,l-c),new Vector3(-w,-depth,-l+c)};
            if(half==0)return a;
            var b=new[]{new Vector3(.001f,-depth,-l),a[1],a[2],a[3],a[4],new Vector3(.001f,-depth,l)};
            if(half<0){for(int i=0;i<b.Length;i++)b[i].x=-b[i].x;System.Array.Reverse(b);}
            return b;
        }
        static Mesh Leaf(int side)
        {
            var s=new Shell();
            s.Ring(Outline(.114f,.143f,.010f,side),0);
            s.Ring(Outline(.112f,.141f,.013f,side),1);
            return s.Finish("DIRCM shutter",1);
        }
        static Vector3[] Outlet(float z,float x,float y,float depth)
        {
            var a=new Vector3[12];
            for(int i=0;i<a.Length;i++){
                float t=-i*Mathf.PI/6;
                a[i]=new Vector3(x*Mathf.Cos(t),y*Mathf.Sin(t)-depth,z);
            }
            return a;
        }
        static void Make()
        {
            if(guide)return;
            var s=new Shell();
            s.Ring(Outline(.137f,.17f,-.012f),0);
            s.Ring(Outline(.124f,.153f,.012f),1);
            s.Ring(Outline(.116f,.145f,.012f),0);
            s.Ring(Outline(.115f,.144f,.006f),4);
            rim=s.Finish("DIRCM seat",3);
            port=Leaf(-1); starboard=Leaf(1);
            s=new Shell();
            s.Ring(Outlet(.085f,.016f,.006f,-.005f),0);
            s.Ring(Outlet(.025f,.036f,.018f,.006f),1);
            s.Ring(Outlet(-.026f,.030f,.021f,.012f),0);
            s.Ring(Outlet(-.038f,.021f,.016f,.016f),1);
            s.Ring(Outlet(-.038f,.013f,.010f,.016f),2);
            s.Ring(Outlet(-.028f,.012f,.009f,.016f),4);
            guide=s.Finish("ECHO fairlead",3);
        }
        static Transform Part(Transform parent,string name,Vector3 position,Mesh mesh,params Material[] materials)
        {
            var t=parent.Find(name);
            if(!t){
                var go=new GameObject(name);go.layer=parent.gameObject.layer;
                t=go.transform;t.SetParent(parent,false);t.localPosition=position;
                go.AddComponent<MeshFilter>().sharedMesh=mesh;go.AddComponent<MeshRenderer>();
            }
            t.GetComponent<MeshRenderer>().sharedMaterials=materials;
            return t;
        }

        internal static void Fit(Transform[] parts,DazzlerMotion motion,Mesh[] meshes,Material paint,Material metal)
        {
            Make();
            for(int i=1;i<=2;i++){
                int sign=i==1?-1:1;
                string side=sign<0?"L":"R";
                Transform engine=null,echo=null;
                foreach(var t in parts){
                    if(!t)continue;
                    if(t.name=="NX_Engine_"+side)engine=t;
                    if(t.name=="NX_Echo_Bay_"+side)echo=t;
                }
                if(echo){
                    var guideBody=Part(echo.parent,"ECHO_Guide_"+side,
                        echo.localPosition+new Vector3(0,.044f,-.19f),guide,metal);
                    guideBody.localRotation=Quaternion.Euler(14,-0f,-sign*4f);
                    string key="EJECT_Echo_1_"+side;
                    if(!guideBody.Find(key)){
                        var exit=new GameObject(key).transform;
                        exit.SetParent(guideBody,false);exit.localPosition=new Vector3(0,-.016f,-.038f);
                    }
                }
                // UnitPart roots can be renamed on spawn. Match the serialized engine pivot too.
                if(!engine && echo && echo.parent) engine=echo.parent.parent;
                if(!engine){
                    var pivot=new Vector3(sign*.92325f,-.0347f,-3.24863f);
                    foreach(var part in parts)
                        if(part && part.parent==motion.transform && (part.localPosition-pivot).sqrMagnitude<.0001f)
                        { engine=part; break; }
                }
                if(!engine)engine=motion.transform;
                // Engine pivots and underside heights measured on the 0.5.14 flight prefab.
                var center=new Vector3(sign*1.31055f,-.77770f,-1.05003f);
                var seat=Part(engine,"NX_Belly_"+side,engine.InverseTransformPoint(motion.transform.TransformPoint(center)),rim,metal);
                seat.rotation=motion.transform.rotation*Quaternion.Euler(.25f,0,-sign*2.4f);
                var l=Part(seat,"Left",Vector3.zero,port,metal);
                var r=Part(seat,"Right",Vector3.zero,starboard,metal);
                // Undo the old tail slope baked into the ventral meshes.
                var axis=Quaternion.FromToRotation(new Vector3(-.0037f,-.0515f,-.0147f),Vector3.down);
                var body=Part(seat,"Pedestal",Vector3.up*.046f,meshes[2],paint,metal);
                body.localRotation=axis*Quaternion.Euler(-90,0,0);
                var head=Part(body,"NX_DIRCM_Belly_"+side+"_Head",Vector3.zero,meshes[3],paint,metal);
                motion.Bind(i,seat,l,r,body,head);
            }
        }
    }
}
