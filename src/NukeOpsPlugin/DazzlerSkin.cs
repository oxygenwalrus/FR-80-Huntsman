using System;
using System.IO;
using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;

namespace NukeOps.NX
{
    // The replacement meshes are authored fully extended at the original stowed pivots.
    internal sealed class DazzlerMotion : MonoBehaviour
    {
        sealed class Station
        {
            internal Transform left, right, body, head;
            internal Vector3 l, r, b, h, normal;
            internal float extension, until = -1;
            internal bool nested, belly;

            // DZR2 mesh coordinates in metres. The original transform is down inside
            // the aircraft. Rotate the fork about its socket and the optic at the drum.
            internal Missile target;
            internal Quaternion baseRotation, opticRotation;
            internal Vector3 center, opticHome, up, forward;
            internal float yaw, pitch;
            internal bool aligned;
            internal void Calibrate()
            {
                var frame=body.parent;
                baseRotation=body.localRotation;
                opticRotation=Quaternion.Inverse(frame.rotation)*head.rotation;
                opticHome=frame.InverseTransformPoint(head.position);
                Vector3 pivot=belly ? new Vector3(-.0083405f,.03279813f,-.11495577f)
                                    : new Vector3(0,.00425526f,.12007890f);
                center=frame.InverseTransformPoint(head.TransformPoint(pivot));
                up=opticRotation*(belly ? new Vector3(-.06960071f,.27369693f,-.95929676f)
                                        : new Vector3(0,.03541335f,.99937135f));
                forward=opticRotation*(belly ? new Vector3(-.01980553f,-.96181804f,-.27297932f)
                                             : new Vector3(0,-.99937135f,.03541335f));
            }
            internal bool OnTarget(Missile m)
            {
                if(!aligned || target!=m || !head || !body || extension<1) return false;
                var delta=m.transform.position-body.parent.TransformPoint(center);
                return Vector3.Dot(head.TransformDirection(Quaternion.Inverse(opticRotation)*forward),delta.normalized)>.99863f;
            }
            internal void Step()
            {
                if(!head || !body || !left || !right) { aligned=false; return; }
                bool live=Time.time<until && target && !target.disabled;
                if(!live) target=null;
                if(!live && extension==0) return;
                float dt=Time.deltaTime;
                bool home=Mathf.Abs(yaw)<.001f && Mathf.Abs(pitch)<.001f;
                extension=Mathf.MoveTowards(extension,live || !home ? 1f : 0f,dt*5f);
                float az=0,el=0;
                if(live && extension>=1f)
                {
                    var frame=body.parent;
                    Vector3 aim=frame.InverseTransformDirection(target.transform.position-frame.TransformPoint(center)).normalized;
                    var flat=Vector3.ProjectOnPlane(aim,up);
                    az=flat.sqrMagnitude<.000001f ? yaw : Vector3.SignedAngle(forward,flat,up);
                    el=Mathf.Asin(Mathf.Clamp(Vector3.Dot(up,aim),-1,1))*Mathf.Rad2Deg;
                }
                yaw=Mathf.DeltaAngle(0,Mathf.MoveTowardsAngle(yaw,az,720f*dt));
                pitch=Mathf.MoveTowards(pitch,el,540f*dt);
                Pose();
                aligned=live && extension>=1f;
            }
            internal void Pose()
            {
                if (!left || !right || !body || !head) return;
                float drop = Mathf.SmoothStep(0, belly ? .024f : .008f, extension / .12f);
                float slide = Mathf.SmoothStep(0, .138f, (extension - .12f) / .28f);
                float inward = Mathf.SmoothStep(.128f, 0, (extension - .4f) / .6f);
                left.localPosition = l - normal * drop - Vector3.right * slide;
                right.localPosition = r - normal * drop + Vector3.right * slide;
                var pan=Quaternion.AngleAxis(yaw,up);
                var tilt=Quaternion.AngleAxis(pitch,Vector3.Cross(forward,up));
                var pivot=center-normal*inward;
                body.localRotation=pan*baseRotation;
                body.localPosition=pivot+pan*(b-center);
                var frame=body.parent;
                head.SetPositionAndRotation(frame.TransformPoint(pivot+pan*tilt*(opticHome-center)),
                    frame.rotation*pan*tilt*opticRotation);
            }
        }
        readonly Station[] stations = new Station[3];
        internal void Bind(int i, Transform bay, Transform left, Transform right, Transform body, Transform head)
        {
            if (!bay || !left || !right) return;
            if (stations[i] != null && stations[i].head == head) return;
            var s = stations[i] = new Station {
                belly=i!=0, left=left, right=right, body=body, head=head, nested=head.IsChildOf(body),
                l=left.localPosition, r=right.localPosition, b=body.localPosition, h=head.localPosition,
                normal=body.parent.InverseTransformDirection((bay.position-head.position).normalized)
            };
            s.Calibrate(); s.Pose();
        }
        void Start()
        {
            var ac=GetComponent<Aircraft>();
            if(ac) DazzlerSkin.Apply(ac);
            Plugin.Log.LogInfo($"DIRCM mount check dorsal={stations[0]!=null} bellyL={stations[1]!=null} bellyR={stations[2]!=null}");
        }

        internal bool Aim(int index, Missile missile)
        {
            var s=stations[index];
            if(s==null || !isActiveAndEnabled) return false;
            bool ready=s.target==missile && Time.time<s.until && s.OnTarget(missile);
            s.target=missile; s.until=Time.time+.35f;
            return ready;
        }
        void LateUpdate()
        {
            foreach(var s in stations) s?.Step();
        }
        void OnDisable()
        {
            foreach (var s in stations)
                if (s!=null) { s.target=null; s.aligned=false; s.until=-1; s.extension=s.yaw=s.pitch=0; s.Pose(); }
        }
    }

    // Visual meshes only. Keep the original transforms, renderers, damage ownership and physics.
    internal static class DazzlerSkin
    {
        static readonly string[] Stations = {"NX_DIRCM_Dorsal_", "NX_DIRCM_Ventral_"};
        static Mesh[] geometry;
        static Material hardware;
        static bool reportedFailure;

        internal static void Install(Harmony harmony)
        {
            harmony.Patch(AccessTools.Method(typeof(Aircraft),"Awake"),
                postfix:new HarmonyMethod(typeof(DazzlerSkin),nameof(Spawn)));
            harmony.Patch(AccessTools.DeclaredMethod(typeof(LiveryBehaviour),"SetLivery"),
                postfix:new HarmonyMethod(typeof(DazzlerSkin),nameof(Repaint)));
        }

        static void Spawn(Aircraft __instance) => Apply(__instance);
        static void Repaint(Aircraft ___aircraft) => Apply(___aircraft);

        internal static void Apply(Aircraft ac)
        {
            if(!ac || !NxOwn.Is(ac))return;
            try {
                var parts=ac.GetComponentsInChildren<Transform>(true);
                bool delegated=BepInEx.Bootstrap.Chainloader.PluginInfos.TryGetValue("nomad.ewarsensors2080",out var mod)
                    && mod.Instance && mod.Instance.GetType().Assembly.GetType("EwarSensors2080.DircmTurretDriver")!=null;
                if (delegated) return; // Signal Horizon animates the original stowed meshes.
                var motion=ac.GetComponent<DazzlerMotion>() ?? ac.gameObject.AddComponent<DazzlerMotion>();
                Material paint=null;
                // The former lower turret is not a prerequisite for the two new stations.
                foreach(var part in parts){
                    if(!part)continue;
                    if(part.name=="NX_DIRCM_Ventral_HatchL" || part.name=="NX_DIRCM_Dorsal_HatchL"){
                        var skin=part.GetComponent<Renderer>();
                        if(skin && skin.sharedMaterial && (!paint || part.name=="NX_DIRCM_Ventral_HatchL"))
                            paint=skin.sharedMaterial;
                    }
                    if(part.name=="NX_DIRCM_Ventral_Head" || part.name=="NX_DIRCM_Ventral_Pedestal"){
                        var old=part.GetComponent<Renderer>();
                        if(old)old.enabled=false;
                    }
                }
                if(geometry==null)Load(paint);
                Belly.Fit(parts,motion,geometry,paint ? paint : hardware,hardware);
                // Only the dorsal station keeps the original moving parts.
                {
                    const int i=0;
                    string key=Stations[i];
                    Renderer leaf=null;
                    Transform bay=null,right=null;
                    MeshFilter head=null,stand=null;
                    string a=key+"HatchL",b=key+"Head",c=key+"Pedestal";
                    foreach(var t in parts){
                        if(!t)continue;
                        var name=t.name;
                        if(name==key+"Bay")bay=t;
                        if(name==key+"HatchR")right=t;
                        if(name==a)leaf=t.GetComponent<Renderer>();
                        if(name==b)head=t.GetComponent<MeshFilter>();
                        if(name==c)stand=t.GetComponent<MeshFilter>();
                    }
                    if(!leaf || !head || !stand || !leaf.sharedMaterial)return;
                    var body=stand.GetComponent<MeshRenderer>();
                    var optic=head.GetComponent<MeshRenderer>();
                    if(!body || !optic)return;
                    // Use the live per-aircraft skin. UnitPart.SetLivery may replace this on first load.
                    var materials=new[]{leaf.sharedMaterial,hardware};
                    body.sharedMaterials=materials;
                    optic.sharedMaterials=materials;
                    stand.sharedMesh=geometry[i*2];
                    head.sharedMesh=geometry[i*2+1];
                    motion.Bind(i,bay,leaf.transform,right,stand.transform,head.transform);
                }
            } catch(Exception e) {
                if(!reportedFailure)Plugin.Log.LogWarning("DIRCM mount failed, will retry at next bind: "+e);
                reportedFailure=true;
            }
        }

        static void Load(Material previous)
        {
            var shader=Shader.Find("Universal Render Pipeline/Lit");
            if(!shader && previous)shader=previous.shader;
            if(!shader)throw new InvalidOperationException("No lit shader");
            var meshes=new Mesh[4];
            using(var stream=typeof(DazzlerSkin).Assembly.GetManifestResourceStream("Huntsman.Dazzlers"))
            using(var reader=new BinaryReader(stream)){
                if(reader.ReadInt32()!=0x32525a44)throw new InvalidDataException();
                int count=reader.ReadInt32();
                if(count!=12)throw new InvalidDataException();
                var color=new Texture2D(count,1,TextureFormat.RGBA32,false,false){filterMode=FilterMode.Point,wrapMode=TextureWrapMode.Clamp};
                var mask=new Texture2D(count,1,TextureFormat.RGBA32,false,true){filterMode=FilterMode.Point,wrapMode=TextureWrapMode.Clamp};
                for(int i=0;i<count;i++){
                    color.SetPixel(i,0,new Color32(reader.ReadByte(),reader.ReadByte(),reader.ReadByte(),255));
                    mask.SetPixel(i,0,new Color(reader.ReadSingle(),1f,1f,reader.ReadSingle()));
                }
                color.Apply(false,true);mask.Apply(false,true);
                hardware=new Material(shader){name="Huntsman DIRCM optics and hardware"};
                hardware.SetTexture("_BaseMap",color);
                hardware.SetTexture("_MetallicGlossMap",mask);
                hardware.SetFloat("_Smoothness",1f);
                hardware.EnableKeyword("_METALLICSPECGLOSSMAP");
                for(int i=0;i<meshes.Length;i++){
                    int size=reader.ReadInt32()*3;
                    if(size<=0 || size>=65536)throw new InvalidDataException();
                    var v=new Vector3[size];var uv=new Vector2[size];var colors=new Color32[size];
                    var painted=new List<int>();var solid=new List<int>();
                    for(int k=0;k<size;){
                        int slot=reader.ReadByte();
                        bool paint=slot==count;
                        for(int j=0;j<3;j++,k++){
                            v[k]=new Vector3(reader.ReadSingle(),reader.ReadSingle(),reader.ReadSingle());
                            var coord=new Vector2(reader.ReadSingle(),reader.ReadSingle());
                            uv[k]=paint?coord:new Vector2((slot+(j==1?.65f:.35f))/count,j==2?.65f:.35f);
                            colors[k]=new Color32((byte)(paint?255:0),255,255,255);
                            (paint?painted:solid).Add(k);
                        }
                    }
                    var mesh=new Mesh{name=Stations[i/2]+(i%2==0?"Pedestal":"Head"),vertices=v,uv=uv,colors32=colors,subMeshCount=2};
                    mesh.SetTriangles(painted,0);mesh.SetTriangles(solid,1);
                    mesh.RecalculateNormals();mesh.RecalculateTangents();mesh.RecalculateBounds();
                    meshes[i]=mesh;
                }
            }
            geometry=meshes;
        }
    }
}

