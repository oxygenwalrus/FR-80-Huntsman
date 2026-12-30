using System;
using System.IO;
using UnityEngine;
namespace NukeOps.NX
{
    internal sealed class EchoHardware
    {
        static Mesh casing,blade,link;
        static Material finish;
        readonly Transform[] fins=new Transform[4],links=new Transform[4];
        float lastFold=-1;
        static Stream Data(string name) => typeof(EchoHardware).Assembly.GetManifestResourceStream("Huntsmen.Echo."+name)
            ?? throw new InvalidDataException("ECHO resource "+name);
        static Texture2D Map(string name,bool linear)
        {
            using(var f=Data(name))
            using(var reader=new BinaryReader(f)){
                // Performance: block-compressed by LoadImage, a quarter of the graphics memory.
                var map=new Texture2D(4,4,HuntsmanGraphics.Light?TextureFormat.DXT5:TextureFormat.RGBA32,true,linear){name="ECHO "+name,anisoLevel=4};
                if(!ImageConversion.LoadImage(map,reader.ReadBytes((int)f.Length),true))throw new InvalidDataException(name);
                return map;
            }
        }
        static Mesh Read(BinaryReader r,string name)
        {
            int n=r.ReadInt32()*3;
            if(n<3||n>65535)throw new InvalidDataException(name);
            var v=new Vector3[n];var uv=new Vector2[n];var idx=new int[n];
            for(int i=0;i<n;i++){
                // Blender to Unity handedness. Reverse each triangle with the reflection.
                v[i]=new Vector3(-r.ReadSingle(),r.ReadSingle(),r.ReadSingle());
                uv[i]=new Vector2(r.ReadSingle(),r.ReadSingle());
                idx[i]=i-i%3+2-i%3;
            }
            var mesh=new Mesh{name=name,vertices=v,uv=uv,triangles=idx};
            mesh.RecalculateNormals();mesh.RecalculateTangents();mesh.RecalculateBounds();
            return mesh;
        }
        static void Load()
        {
            if(finish && casing && blade && link)return;
            using(var f=Data("Echo.bin"))
            using(var r=new BinaryReader(f)){
                if(r.ReadInt32()!=0x34484345)throw new InvalidDataException("ECHO mesh header");
                casing=Read(r,"ECHO cartridge");blade=Read(r,"ECHO folding vane");link=Read(r,"ECHO sliding brace");
            }
            var shader=Shader.Find("Universal Render Pipeline/Lit");
            if(!shader)throw new InvalidOperationException("ECHO shader");
            var coat=Map("Coat.png",false);var surface=Map("Surface.png",true);
            finish=new Material(shader){name="ECHO low gloss"};
            finish.SetTexture("_BaseMap",coat);
            finish.SetTexture("_MetallicGlossMap",surface);
            finish.SetFloat("_Smoothness",1f);
            finish.EnableKeyword("_METALLICSPECGLOSSMAP");
        }
        static Transform Part(Transform parent, Mesh mesh)
        {
            var go=new GameObject(mesh.name){layer=parent.gameObject.layer};
            go.transform.SetParent(parent,false);
            go.AddComponent<MeshFilter>().sharedMesh=mesh;
            go.AddComponent<MeshRenderer>().sharedMaterial=finish;
            return go.transform;
        }
        // The shoulder ferrule is the cable attachment. Keep the kinematic target at the body centre.
        internal static readonly Vector3 Socket=new Vector3(0,.0345f,.105f);
        internal EchoHardware(Transform pivot)
        {
            Load();
            var body=Part(pivot,casing);
            body.localPosition=Vector3.forward*.212f;
            for(int i=0;i<fins.Length;i++){
                fins[i]=Part(body,blade);
                links[i]=Part(body,link);
            }
            Open(0);
        }
        internal void Open(float paid)
        {
            float angle=Mathf.Lerp(90f,12f,Mathf.SmoothStep(0,1,Mathf.InverseLerp(.9f,8f,paid)));
            if(angle==lastFold)return;
            lastFold=angle;
            // Slide the aft pin along its rail while maintaining a rigid 62 mm brace.
            float r=.042f*Mathf.Cos(angle*Mathf.Deg2Rad);
            float z=Mathf.Sqrt(.062f*.062f-r*r);
            float slider=.302f+.042f*Mathf.Sin(angle*Mathf.Deg2Rad)+z;
            for(int i=0;i<4;i++){
                var q=Quaternion.Euler(0,0,i*90f);
                fins[i].localPosition=q*new Vector3(-.035f,0,-.302f);
                fins[i].localRotation=q*Quaternion.Euler(0,-angle,0);
                links[i].localPosition=q*new Vector3(-.035f,0,-slider);
                links[i].localRotation=q*Quaternion.Euler(0,Mathf.Atan2(z,r)*Mathf.Rad2Deg,0);
            }
        }
    }
}
