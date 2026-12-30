using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;
using UnityEngine.Rendering.Universal;
using Object = UnityEngine.Object;

namespace NukeOps.NX
{
    // Two cameras, one local aircraft. The world pass runs before cockpit glass.
    // Terrain, resolved water and fair-play tracked units share one relief target with hardware Z-testing.
    internal sealed class ArgusDas : IDisposable
    {
        sealed class Pass : ScriptableRenderPass
        {
            readonly ArgusDas das;
            readonly bool window;
            public Pass(ArgusDas owner,bool cockpit)
            {
                das=owner;
                window=cockpit;
                renderPassEvent=cockpit ? RenderPassEvent.AfterRenderingTransparents : RenderPassEvent.BeforeRenderingPostProcessing;
                if (!cockpit) ConfigureInput(ScriptableRenderPassInput.Depth | ScriptableRenderPassInput.Color);
            }
            bool reported;
            sealed class FrameData
            {
                public ArgusDas owner;
                public TextureHandle color;
                public RenderTextureDescriptor desc;
                public bool window,flip,friendly;
                public Pass pass;
                public RendererListHandle land,bases;
            }

            public override void RecordRenderGraph(RenderGraph graph,ContextContainer frame)
            {
                var camera=frame.Get<UniversalCameraData>();
                if (!das.enabled || das.failed || camera.camera!=(window ? das.cockpit : das.eye)) return;
                var res=frame.Get<UniversalResourceData>();
                if (window && (das.snapshot!=Time.frameCount || das.outside==null)) return;
                try
                {
                    using (var builder=graph.AddUnsafePass<FrameData>(window ? "FR80 cockpit aperture" : "FR80 relief",out var f))
                    {
                        f.pass=this; f.owner=das; f.window=window; f.desc=camera.cameraTargetDescriptor;
                        f.color=res.activeColorTexture;
                        f.flip=SystemInfo.graphicsUVStartsAtTop && !res.isActiveTargetBackBuffer;
                        builder.UseTexture(f.color,AccessFlags.ReadWrite);
                        if (!window)
                        {
                            if (res.cameraDepthTexture.IsValid()) builder.UseTexture(res.cameraDepthTexture,AccessFlags.Read);
                            var cull=frame.Get<UniversalRenderingData>().cullResults;
                            var sort=new SortingSettings(das.eye){ criteria=SortingCriteria.CommonOpaque };
                            var draw=new DrawingSettings(forward,sort){overrideMaterial=das.land,overrideMaterialPassIndex=0,enableInstancing=true};
                            draw.SetShaderPassName(1,simple); draw.SetShaderPassName(2,only);
                            var filter=new FilteringSettings(RenderQueueRange.opaque,das.statics & das.eye.cullingMask);
                            f.land=graph.CreateRendererList(new RendererListParams(cull,draw,filter));
                            builder.UseRendererList(f.land);
                            f.friendly=das.unitSilhouettes && !das.threatOnly && !(das.paletteMode>=1 && das.paletteMode<=5) &&
                                das.targets.TagFriendlyAirbases(Time.unscaledTime);
                            if (f.friendly)
                            {
                                draw.overrideMaterial=das.unitBack[ArgusDasRules.SurfaceFriendly];
                                filter.renderingLayerMask=ArgusDasTargets.FriendlyBaseLayer;
                                f.bases=graph.CreateRendererList(new RendererListParams(cull,draw,filter));
                                builder.UseRendererList(f.bases);
                            }
                        }
                        builder.AllowPassCulling(false);
                        builder.AllowGlobalStateModification(true);
                        builder.SetRenderFunc((FrameData d,UnsafeGraphContext ctx) =>
                        {
                            var cmd=CommandBufferHelpers.GetNativeCommandBuffer(ctx.cmd);
                            RTHandle color=d.color;
                            try
                            {
                                if (d.window) d.owner.Window(cmd,d.desc,color,d.flip);
                                else d.owner.World(cmd,d.desc,color,d.flip,d.land,d.bases,d.friendly);
                                if (!d.pass.reported) { d.pass.reported=true; Plugin.Log.LogInfo("DAS graph executed: "+(d.window?"window":"world")); }
                            }
                            catch (Exception e) { d.owner.Fail(e); }
                            finally { cmd.DisableScissorRect(); cmd.SetRenderTarget(color); }
                        });
                    }
                }
                catch(Exception e) { das.Fail(e); }
            }
        }

        readonly Pass world,window;
        readonly List<MeshRenderer> protectedParts=new List<MeshRenderer>();
        readonly List<MeshRenderer> panels=new List<MeshRenderer>();
        readonly List<MeshRenderer> mfdParts=new List<MeshRenderer>();
        readonly List<Material> slots=new List<Material>();
        readonly ArgusDasTargets targets=new ArgusDasTargets();
        Aircraft ownAircraft;
        Camera eye,cockpit,feed;
        MeshRenderer shell;
        Material land,sea,include,ghost,exclude,composite;
        Material[] unitBack,unitOff;
        RenderTexture relief,mask,outside,sceneCopy,cabinCopy;
        Mesh quad,flipped;
        Texture2D blank;
        int snapshot=-1;
        float lastWindow,lastRelief,lastScene,lastCabin;
        int statics;
        bool enabled,failed,upturned;
        float strength,opening,scale,night,grid,damage,width,lines;
        float outlinePx,unitIntensity,flirBoost,grainStrength,sweepProgress,clarityStrength;
        bool unitSilhouettes,threatOnly,defending,sphereMode,thermalUnits;
        ArgusVisor.MfdMode mfdMode=ArgusVisor.MfdMode.Visible;
        float sceneGrade;
        int paletteMode,samCount,plumeCount;
        readonly Vector4[] sams=new Vector4[4];
        readonly Vector4[] plumes=new Vector4[4];
        readonly Vector4[] deck=new Vector4[4];
        bool deckActive;
        Vector3 landing;
        static readonly ShaderTagId forward=new ShaderTagId("UniversalForward");
        static readonly ShaderTagId simple=new ShaderTagId("SRPDefaultUnlit");
        static readonly ShaderTagId only=new ShaderTagId("UniversalForwardOnly");
        static readonly Color FriendlyCol=new Color(.25f,.85f,1f,1f);
        static readonly Color ArgusCol=new Color(.22f,.88f,1f,1f);
        static readonly Color NeutralCol=new Color(.82f,.84f,.88f,1f);

        internal ArgusDas()
        {
            world=new Pass(this,false);
            window=new Pass(this,true);
        }
        internal void Protect(MeshRenderer renderer) => protectedParts.Add(renderer);
        internal void Panel(MeshRenderer renderer) => panels.Add(renderer);
        internal void Mfd(MeshRenderer renderer) => mfdParts.Add(renderer);
        internal void Shell(MeshRenderer renderer) => shell=renderer;
        internal void Liner(MeshRenderer renderer) => liners.Add(renderer);
        internal void ResetParts() { protectedParts.Clear(); panels.Clear(); mfdParts.Clear(); liners.Clear(); airframe.Clear(); shell=null; }
        // The aircraft outside the cockpit: the clean feed already hides it, so the mask must cover it to see through it.
        readonly List<(Renderer mesh, UnitPart part)> airframe=new List<(Renderer, UnitPart)>();
        internal void Airframe(Renderer mesh, UnitPart part) => airframe.Add((mesh,part));
        void PaintAirframe(CommandBuffer cmd)
        {
            if (airframe.Count==0) return;
            // The cockpit camera stops a few metres out; the wing tips are further.
            var view=cockpit.worldToCameraMatrix;
            cmd.SetViewProjectionMatrices(view,Matrix4x4.Perspective(cockpit.fieldOfView,cockpit.aspect,.05f,200f));
            foreach (var item in airframe)
            {
                var r=item.mesh;
                if (r==null || r.forceRenderingOff || !r.enabled || !r.gameObject.activeInHierarchy || !r.isVisible) continue;
                if (item.part!=null && item.part.IsDetached()) continue;
                slots.Clear();
                r.GetSharedMaterials(slots);
                for (int i=0;i<slots.Count;i++)
                    if (slots[i]!=null && slots[i].renderQueue<3000) cmd.DrawRenderer(r,include,i,1);
            }
            cmd.SetViewProjectionMatrices(view,cockpit.projectionMatrix);
            cmd.ClearRenderTarget(true,false,Color.clear);     // its depth is not comparable with the cockpit's
        }
        readonly System.Collections.Generic.List<MeshRenderer> liners=new System.Collections.Generic.List<MeshRenderer>();
        internal bool Available => !failed;
        readonly MaterialPropertyBlock feedProperties=new MaterialPropertyBlock();
        float adaptedGain=-1;
        int gainFrame=-1;
        Vector4 crop=Vector4.one;
        internal bool Active => enabled && !failed;
        internal bool HasWindow(Camera cam) => Active && cam==cockpit && shell!=null &&
            shell.enabled && snapshot==Time.frameCount && opening>0;

        internal bool CanCapture => Active && opening>0 && eye!=null && cockpit!=null && cockpit!=eye &&
            cockpit.isActiveAndEnabled && shell!=null && shell.enabled && !shell.forceRenderingOff &&
            shell.gameObject.activeInHierarchy && (cockpit.cullingMask & (1<<shell.gameObject.layer))!=0;

        // RenderSingleCamera does not invoke the camera stack. Use a disabled base
        // camera with the same projection, without HUD, post processing or shadows.
        internal void Capture(ScriptableRenderContext context)
        {
            snapshot=-1;
            try
            {
                if (feed==null)
                {
                    var go=new GameObject("D19 optical feed") { hideFlags=HideFlags.HideAndDontSave };
                    feed=go.AddComponent<Camera>();
                    feed.enabled=false;
                    var options=feed.GetUniversalAdditionalCameraData();
                    options.renderShadows=false;
                    options.renderPostProcessing=false;
                    options.requiresColorTexture=false;
                    options.requiresDepthTexture=false;
                }
                float detail=ArgusVisor.WindowDetail;
                float ratio=ArgusDasRules.Scale(eye.pixelWidth,eye.pixelHeight,scale)*detail;
                float t=Mathf.Tan(eye.fieldOfView*.5f*Mathf.Deg2Rad);
                float limit=Mathf.Tan(ArgusVisor.Radius*Mathf.Deg2Rad);
                crop=sphereMode ? new Vector4(1,1,0,0) : new Vector4(ArgusDasRules.Crop(t*eye.aspect,limit),ArgusDasRules.Crop(t,limit),0,0);
                Target(ref outside,Mathf.Max(1,Mathf.RoundToInt(eye.pixelWidth*ratio*crop.x)),
                    Mathf.Max(1,Mathf.RoundToInt(eye.pixelHeight*ratio*crop.y)),24,RenderTextureFormat.ARGBHalf,"DAS exterior");
                outside.filterMode=FilterMode.Bilinear;
                feed.CopyFrom(eye);
                feed.enabled=false;
                feed.transform.SetPositionAndRotation(eye.transform.position,eye.transform.rotation);
                feed.targetTexture=outside;
                feed.rect=new Rect(0,0,1,1);
                feed.allowMSAA=false;
                feed.allowDynamicResolution=false;
                feed.aspect=eye.aspect*crop.x/crop.y;
                feed.worldToCameraMatrix=eye.worldToCameraMatrix;
                var projection=eye.projectionMatrix;
                projection.SetRow(0,projection.GetRow(0)/crop.x);
                projection.SetRow(1,projection.GetRow(1)/crop.y);
                feed.projectionMatrix=projection;
                feed.cullingMatrix=projection*feed.worldToCameraMatrix;
                if (feed.clearFlags==CameraClearFlags.Depth || feed.clearFlags==CameraClearFlags.Nothing)
                    feed.clearFlags=CameraClearFlags.Skybox;
                // URP 14's request API dispatches beginCameraRendering recursively.
                // This context overload bypasses those game and mod callbacks.
                // Coarser models for this render only; the pilot's own view keeps the game's setting.
                float bias=QualitySettings.lodBias;
                try
                {
                    QualitySettings.lodBias=bias*detail;
#pragma warning disable CS0618
                    UniversalRenderPipeline.RenderSingleCamera(context,feed);
#pragma warning restore CS0618
                }
                finally { QualitySettings.lodBias=bias; }
                snapshot=Time.frameCount;
            }
            catch (Exception e) { Fail(e); }
            finally { if (feed!=null) feed.targetTexture=null; }
        }

        static Mesh Quad(bool flip)
        {
            var m=new Mesh { hideFlags=HideFlags.HideAndDontSave };
            m.vertices=new[]{new Vector3(-1,-1),new Vector3(1,-1),new Vector3(1,1),new Vector3(-1,1)};
            m.uv=new[]{new Vector2(0,flip?1:0),new Vector2(1,flip?1:0),new Vector2(1,flip?0:1),new Vector2(0,flip?0:1)};
            m.triangles=new[]{0,1,2,0,2,3};
            return m;
        }
        void Load()
        {
            if (composite!=null) return;
            statics=LayerMask.GetMask("Statics");
            if (!SystemInfo.SupportsRenderTextureFormat(RenderTextureFormat.ARGBHalf))
                throw new NotSupportedException("half-float colour targets");
            using var stream=typeof(ArgusDas).Assembly.GetManifestResourceStream("Huntsmen.DAS.shaders");
            if (stream==null) throw new FileNotFoundException("D19 shader resource");
            using var buffer=new MemoryStream();
            stream.CopyTo(buffer);
            var bundle=AssetBundle.LoadFromMemory(buffer.ToArray());
            if (bundle==null) throw new IOException("D19 shader bundle");
            Shader shader;
            try { shader=bundle.LoadAsset<Shader>("Assets/Huntsmen.shader"); }
            finally { bundle.Unload(false); }
            if (shader==null || !shader.isSupported || shader.passCount!=5) throw new NotSupportedException("D19 shader passes");
            Material Make(float value,float cull=2f,bool instanced=false)
            {
                var m=new Material(shader) { hideFlags=HideFlags.HideAndDontSave, enableInstancing=instanced };
                m.SetFloat("_SurfaceId",value);
                m.SetFloat("_Cull",cull);
                return m;
            }
            land=Make(ArgusDasRules.SurfaceTerrain,2f,true);
            sea=Make(ArgusDasRules.SurfaceWater,0f,false);
            include=Make(1); ghost=Make(.5f); exclude=Make(0); composite=Make(1);
            unitBack=new Material[ArgusDasRules.SurfaceCount];
            unitOff=new Material[ArgusDasRules.SurfaceCount];
            for (int i=ArgusDasRules.SurfaceFriendly;i<ArgusDasRules.SurfaceCount;i++)
            {
                unitBack[i]=Make(i,2f,true);
                unitOff[i]=Make(i,0f,true);
            }
            quad=Quad(false); flipped=Quad(true);
            // Stands in for the relief when nothing needs it. The shader takes the runway outline's thickness from this texture's
            // height, so a small one (Texture2D.blackTexture) turns the outline into a blob over the middle of the view.
            blank=new Texture2D(1,2048,TextureFormat.RGBA32,false,true) { name="DAS no relief",hideFlags=HideFlags.HideAndDontSave };
            blank.SetPixels32(new Color32[2048]);
            blank.Apply(false,true);
        }

        internal void SetTactical(Vector4[] samList,int sCount,Vector4[] plumeList,int pCount,Vector4[] deckCorners,bool hasDeck)
        {
            samCount=Mathf.Clamp(sCount,0,4);
            for (int i=0;i<4;i++) sams[i]=i<samCount ? samList[i] : Vector4.zero;
            plumeCount=Mathf.Clamp(pCount,0,4);
            for (int i=0;i<4;i++) plumes[i]=i<plumeCount ? plumeList[i] : Vector4.zero;
            deckActive=hasDeck;
            for (int i=0;i<4;i++) deck[i]=hasDeck ? deckCorners[i] : Vector4.zero;
        }

        internal void Frame(Aircraft ac,Camera main,Camera cabin,float intensity,float reveal,float quality,
                            float darkness,float lattice,float wear,Vector3 approach,float feather,float outline,
                            bool silhouettes,bool threatsOnly,float outlineWidthPx,float flir,float grain,
                            bool isDefending,float sweep,ArgusVisor.MfdMode mfds,int palette,float clarity,bool sphere,float nightTint,bool hotUnits)
        {
            enabled=false;
            // Delay reclamation across brief head movements to avoid allocation churn.
            float now=Time.unscaledTime;
            bool needThermal=palette>=1 && palette<=5 && !failed;
            bool needOverlay=(samCount>0 || plumeCount>0 || deckActive) && !failed;
            bool needRelief=(intensity>0 || (silhouettes && !failed) || sweep>0 || needThermal || samCount>0 || (palette==6 && clarity>.01f)) && !failed;
            // Only Sphere uses the camera-wide night volume. Windowed phosphor needs a scene copy too.
            sceneGrade=palette>0 ? 1f : sphere ? 0f : darkness*nightTint;
            bool needPalette=sceneGrade>.001f && !failed;
            bool needCabin=reveal>0 && mfds==ArgusVisor.MfdMode.Ghost && !failed;
            if (reveal>0 && !failed) lastWindow=now;
            else if (now-lastWindow>2) { Drop(ref outside); Drop(ref mask); }
            if (needRelief) lastRelief=now;
            else if (now-lastRelief>2) Drop(ref relief);
            if (needPalette) lastScene=now;
            else if (now-lastScene>2) Drop(ref sceneCopy);
            if (needCabin) lastCabin=now;
            else if (now-lastCabin>2) Drop(ref cabinCopy);
            if (failed || (!needRelief && !needPalette && !needOverlay && reveal<=0)) return;
            try
            {
                Load();
                ownAircraft=ac; eye=main; cockpit=cabin; strength=intensity; opening=reveal; scale=quality;
                night=darkness; grid=lattice; damage=wear; landing=approach; width=feather; lines=outline;
                unitSilhouettes=silhouettes; threatOnly=threatsOnly;
                outlinePx=Mathf.Clamp(outlineWidthPx,.6f,3f);
                unitIntensity=silhouettes ? .92f : 0f;
                flirBoost=Mathf.Clamp01(flir);
                grainStrength=Mathf.Clamp01(grain);
                defending=isDefending;
                sweepProgress=sweep;
                mfdMode=mfds;
                paletteMode=palette;
                clarityStrength=Mathf.Clamp01(clarity);
                sphereMode=sphere;
                thermalUnits=hotUnits;
                enabled=true;
            }
            catch (Exception e) { Fail(e); }
        }

        internal void Queue(Camera cam)
        {
            if (!Active) return;
            try
            {
                if (cam==eye) cam.GetUniversalAdditionalCameraData().scriptableRenderer.EnqueuePass(world);
                else if (HasWindow(cam))
                    cam.GetUniversalAdditionalCameraData().scriptableRenderer.EnqueuePass(window);
            }
            catch (Exception e) { Fail(e); }
        }

        static void Drop(ref RenderTexture texture)
        {
            if (texture==null) return;
            texture.Release();
            Object.Destroy(texture);
            texture=null;
        }
        static void Target(ref RenderTexture rt,int w,int h,int bits,RenderTextureFormat format,string name)
        {
            if (rt!=null && rt.width==w && rt.height==h && rt.format==format && rt.IsCreated()) return;
            Drop(ref rt);
            rt=new RenderTexture(w,h,bits,format,RenderTextureReadWrite.Linear) {
                name=name,hideFlags=HideFlags.HideAndDontSave,wrapMode=TextureWrapMode.Clamp,
                filterMode=bits==0 ? FilterMode.Bilinear : FilterMode.Point };
            if (!rt.Create()) throw new NotSupportedException(name);
        }
        void Parameters(Camera camera,bool flip)
        {
            float t=Mathf.Tan(camera.fieldOfView*.5f*Mathf.Deg2Rad);
            var level=NetworkSceneSingleton<LevelInfo>.i;
            float gain=level==null || night<=0 ? 1 : Mathf.Pow(2,Mathf.Lerp(-.55f,2.8f,Mathf.InverseLerp(.4f,.01f,level.GetAmbientLight())));
            if (gainFrame!=Time.frameCount)
            {
                adaptedGain=adaptedGain<0 ? gain : Mathf.Lerp(adaptedGain,gain,1-Mathf.Exp(-Time.unscaledDeltaTime*2));
                gainFrame=Time.frameCount;
            }
            composite.SetVector("_Lens",new Vector4(t*camera.aspect,t,flip?1:0,adaptedGain<0 ? gain : adaptedGain));
            composite.SetVector("_Crop",crop);
            composite.SetVector("_Optics",ArgusVisor.OpticsVector);
            composite.SetColor("_Phosphor",ArgusVisor.Phosphor);
            composite.SetVector("_Palette",new Vector4(paletteMode,paletteMode>0 ? 1f : 0f,0f,0f));
            composite.SetVector("_VisorOpt",new Vector4(clarityStrength,0f,0f,samCount));
            var tr=camera.transform;
            composite.SetVector("_CamPos",new Vector4(tr.position.x,tr.position.y,tr.position.z,plumeCount));
            composite.SetVector("_CamRight",tr.right);
            composite.SetVector("_CamUp",tr.up);
            composite.SetVector("_CamFwd",tr.forward);
            composite.SetVector("_Sam0",sams[0]); composite.SetVector("_Sam1",sams[1]);
            composite.SetVector("_Sam2",sams[2]); composite.SetVector("_Sam3",sams[3]);
            composite.SetVector("_Plume0",plumes[0]); composite.SetVector("_Plume1",plumes[1]);
            composite.SetVector("_Plume2",plumes[2]); composite.SetVector("_Plume3",plumes[3]);
            composite.SetVector("_Deck0",deck[0]); composite.SetVector("_Deck1",deck[1]);
            composite.SetVector("_Deck2",deck[2]); composite.SetVector("_Deck3",deck[3]);
            composite.SetVector("_Vision",new Vector4(night,strength,grid,1.25f));
            composite.SetVector("_Landing",new Vector4(landing.x,landing.y,upturned?1:0,camera.aspect));
            composite.SetVector("_Tone",new Vector4(landing.z,ArgusDasRules.Signal(damage),damage,Time.unscaledTime*2));
            ArgusDasRules.Cone(ArgusVisor.Radius,width,damage,out float inner,out float outer);
            composite.SetVector("_Aperture",sphereMode
                ? new Vector4(10f,11f,opening,lines)
                : new Vector4(inner*Mathf.Deg2Rad,outer*Mathf.Deg2Rad,opening,lines));
            composite.SetVector("_Style",new Vector4(outlinePx,unitIntensity,.14f,flirBoost));
            composite.SetVector("_Fx",new Vector4(grainStrength,Mathf.Repeat(Time.unscaledTime*30f,4096f),defending?1f:0f,sweepProgress));
            composite.SetColor("_Clear",ArgusStyle.Normal);
            composite.SetColor("_Alert",ArgusStyle.Alert);
            composite.SetColor("_Caution",ArgusStyle.Caution);
            composite.SetColor("_Friendly",FriendlyCol);
            composite.SetColor("_Hostile",ArgusStyle.Hostile);
            composite.SetColor("_Argus",ArgusCol);
            composite.SetColor("_Neutral",NeutralCol);
        }
        void World(CommandBuffer cmd,RenderTextureDescriptor desc,RTHandle target,bool projectionFlip,RendererListHandle terrain,RendererListHandle bases,bool friendly)
        {
            if (desc.dimension!=TextureDimension.Tex2D) throw new NotSupportedException("array camera");
            upturned=ArgusDasRules.Upturned(projectionFlip,SystemInfo.graphicsUVStartsAtTop);
            bool needThermal=paletteMode>=1 && paletteMode<=5;
            bool needOverlay=samCount>0 || plumeCount>0 || deckActive;
            bool needRelief=strength>0 || unitSilhouettes || sweepProgress>0 || needThermal || samCount>0 || (paletteMode==6 && clarityStrength>.01f);
            if (needRelief || sceneGrade>.001f || needOverlay)
            {
                var screen=SystemInfo.graphicsUVStartsAtTop ? flipped : quad;
                var depthStep=Vector4.zero;
                if (needRelief)
                {
                    float resolution=ArgusDasRules.Scale(desc.width,desc.height,scale);
                    int w=Mathf.Max(1,Mathf.RoundToInt(desc.width*resolution));
                    int h=Mathf.Max(1,Mathf.RoundToInt(desc.height*resolution));
                    Target(ref relief,w,h,24,RenderTextureFormat.ARGBHalf,"DAS relief");
                    var origin=Vector3.zero.ToGlobalPosition().AsVector3();
                    var offset=new Vector4(Mathf.Repeat(origin.x,60),origin.y,Mathf.Repeat(origin.z,60),eye.transform.position.y+origin.y);
                    land.SetVector("_Origin",offset); sea.SetVector("_Origin",offset); composite.SetVector("_Origin",offset);
                    cmd.SetRenderTarget(relief);
                    cmd.ClearRenderTarget(true,true,Color.clear);
                    depthStep=new Vector4(.5f/w,.5f/h,0,0);
                    composite.SetVector("_DepthStep",depthStep);
                    if (ArgusVisor.CullDepth && snapshot!=Time.frameCount)
                        cmd.DrawMesh(screen,Matrix4x4.identity,composite,0,4);
                    cmd.DrawRendererList(terrain);
                    if (friendly) cmd.DrawRendererList(bases);
                    if (targets.TryGetWater(eye,out var waterMesh,out var waterMatrix) && waterMesh!=null)
                    {
                        int subs=waterMesh.subMeshCount;
                        for (int s=0;s<subs;s++) cmd.DrawMesh(waterMesh,waterMatrix,sea,s,0);
                    }
                    // Marking units in the thermal colours is a switch of its own. Off, they add nothing to what the silhouettes show.
                    bool hot=needThermal && thermalUnits;
                    if (unitSilhouettes || hot)
                        targets.DrawUnits(cmd,eye,ownAircraft,threatOnly && !hot,unitBack,unitOff);
                    Parameters(eye,false);
                    composite.SetTexture("_Relief",relief);
                    if (snapshot==Time.frameCount && outside!=null)
                    {
                        cmd.SetRenderTarget(outside);
                        depthStep.z=1;
                        feedProperties.SetVector("_DepthStep",depthStep);
                        cmd.DrawMesh(screen,Matrix4x4.identity,composite,0,2,feedProperties);
                    }
                }
                else
                {
                    Parameters(eye,false);
                    composite.SetVector("_DepthStep",Vector4.zero);
                    composite.SetTexture("_Relief",blank);
                }
                if (sceneGrade>.001f)
                {
                    Target(ref sceneCopy,desc.width,desc.height,0,desc.colorFormat,"DAS scene");
                    cmd.Blit(target,sceneCopy);
                    composite.SetTexture("_SceneColor",sceneCopy);
                    float sceneFlip=upturned ? 1f : 0f;
                    composite.SetVector("_Palette",new Vector4(paletteMode,sceneGrade,1f,sceneFlip));
                }
                cmd.SetRenderTarget(target);
                cmd.DrawMesh(screen,Matrix4x4.identity,composite,0,2);
            }
        }
        void Paint(CommandBuffer cmd,MeshRenderer renderer,Material m,int max)
        {
            if (renderer==null || renderer.forceRenderingOff || !renderer.enabled || !renderer.gameObject.activeInHierarchy) return;
            slots.Clear();
            renderer.GetSharedMaterials(slots);
            for (int i=0;i<slots.Count && i<max;i++) cmd.DrawRenderer(renderer,m,i,1);
        }
        static void Clip(CommandBuffer cmd,Camera camera,int w,int h)
        {
            float radius=.5f*h*Mathf.Tan(ArgusVisor.Radius*Mathf.Deg2Rad)/Mathf.Max(.001f,Mathf.Tan(camera.fieldOfView*.5f*Mathf.Deg2Rad));
            int x=Mathf.Max(0,Mathf.FloorToInt(w*.5f-radius)-3);
            int y=Mathf.Max(0,Mathf.FloorToInt(h*.5f-radius)-3);
            cmd.EnableScissorRect(new Rect(x,y,w-2*x,h-2*y));
        }
        void Window(CommandBuffer cmd,RenderTextureDescriptor desc,RTHandle target,bool projectionFlip)
        {
            if (snapshot!=Time.frameCount || shell==null || outside==null) return;
            // The optical feed always renders into a texture, even if the main view uses a backbuffer.
            bool flip=upturned=ArgusDasRules.Upturned(projectionFlip,SystemInfo.graphicsUVStartsAtTop);
            var format=RenderTextureFormat.ARGB32;
            float resolution=ArgusDasRules.Scale(desc.width,desc.height,1);
            Target(ref mask,Mathf.RoundToInt(desc.width*resolution),Mathf.RoundToInt(desc.height*resolution),24,format,"DAS D19 mask");
            cmd.SetRenderTarget(mask);
            cmd.ClearRenderTarget(true,true,Color.clear);
            if (!sphereMode) Clip(cmd,cockpit,mask.width,mask.height);
            PaintAirframe(cmd);
            Paint(cmd,shell,include,int.MaxValue);
            foreach (var liner in liners) Paint(cmd,liner,include,int.MaxValue);
            foreach (var panel in panels) Paint(cmd,panel,include,int.MaxValue);
            var mfdMat=mfdMode==ArgusVisor.MfdMode.Visible ? exclude : (mfdMode==ArgusVisor.MfdMode.Ghost ? ghost : include);
            foreach (var mfd in mfdParts) Paint(cmd,mfd,mfdMat,int.MaxValue);
            foreach (var part in protectedParts) Paint(cmd,part,exclude,int.MaxValue);
            if (!sphereMode) cmd.DisableScissorRect();
            bool useGhost=mfdMode==ArgusVisor.MfdMode.Ghost;
            if (useGhost)
            {
                Target(ref cabinCopy,desc.width,desc.height,0,desc.colorFormat,"DAS cabin");
                cmd.Blit(target,cabinCopy);
                composite.SetTexture("_CabinColor",cabinCopy);
            }
            Parameters(cockpit,flip);
            if (useGhost)
            {
                float cabinFlip=flip ? 1f : 0f;
                composite.SetVector("_VisorOpt",new Vector4(clarityStrength,1f,cabinFlip,samCount));
            }
            composite.SetTexture("_Window",mask); composite.SetTexture("_Outside",outside);
            composite.SetTexture("_Relief",relief!=null ? (Texture)relief : blank);
            cmd.SetRenderTarget(target);
            if (!sphereMode) Clip(cmd,cockpit,desc.width,desc.height);
            cmd.DrawMesh(SystemInfo.graphicsUVStartsAtTop ? flipped : quad,Matrix4x4.identity,composite,0,3);
            if (!sphereMode) cmd.DisableScissorRect();
        }

        void Fail(Exception e)
        {
            failed=true;
            Plugin.Log.LogWarning("DAS using sampled relief: "+e);
        }
        internal void Stop()
        {
            enabled=false; snapshot=-1; adaptedGain=-1;
            Drop(ref mask); Drop(ref outside); Drop(ref relief); Drop(ref sceneCopy); Drop(ref cabinCopy);
            targets.Reset();
            ResetParts();
        }
        public void Dispose()
        {
            Stop();
            targets.Dispose();
            if (feed!=null) Object.Destroy(feed.gameObject);
            var shader=composite!=null ? composite.shader : null;
            if (unitBack!=null) foreach (var m in unitBack) if (m!=null) Object.Destroy(m);
            if (unitOff!=null) foreach (var m in unitOff) if (m!=null) Object.Destroy(m);
            foreach (var obj in new Object[]{land,sea,include,ghost,exclude,composite,quad,flipped,blank,shader})
                if (obj!=null) Object.Destroy(obj);
        }
    }
}

