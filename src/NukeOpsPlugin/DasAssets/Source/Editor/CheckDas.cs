using UnityEngine;
using UnityEngine.Rendering;
using UnityEditor;
using System;
using System.IO;

// Batch-only pixel checks. Uses the built shader and tiny generated inputs, never game assets.
public static class CheckDas
{
    const int N=64;
    static Texture2D Solid(Color colour)
    {
        var tex=new Texture2D(N,N,TextureFormat.RGBAFloat,false,true);
        var pixels=new Color[N*N];
        for (int i=0;i<pixels.Length;i++) pixels[i]=colour;
        tex.SetPixels(pixels);
        tex.Apply();
        return tex;
    }
    static Texture2D Ramp(float perRow)
    {
        var tex=Solid(Color.black);
        for (int y=0;y<N;y++) for (int x=0;x<N;x++) tex.SetPixel(x,y,new Color(500,600+perRow*(y-N/2),0,1));
        tex.Apply();
        return tex;
    }
    static void Require(bool ok,string reason)
    {
        if (!ok) throw new Exception("DAS check failed: "+reason);
    }
    public static void BakeAndCheck()
    {
        BuildDas.Bake();
        Run();
    }
    // HMD rim: a symbol pixel and its neighbours dim a white scene, far pixels leave it untouched.
    static void CheckRim(Shader rim)
    {
        Require(rim!=null && rim.isSupported && rim.passCount==1,"HMD rim shader availability");
        var m=new Material(rim);
        var hud=new Texture2D(N,N,TextureFormat.RGBAFloat,false,true);
        var px=new Color[N*N];
        px[(N/2)*N+N/2]=new Color(0,1,0,1);
        hud.SetPixels(px); hud.filterMode=FilterMode.Point; hud.Apply();
        m.SetTexture("_MainTex",hud);
        m.SetVector("_RimParams",new Vector4(1f/N,1f/N,2f,.5f));
        var rt=new RenderTexture(N,N,0,RenderTextureFormat.ARGBFloat,RenderTextureReadWrite.Linear);
        rt.Create();
        RenderTexture.active=rt;
        GL.Clear(false,true,Color.white);
        Require(m.SetPass(0),"rim pass");
        Graphics.DrawProceduralNow(MeshTopology.Triangles,3);
        var read=new Texture2D(N,N,TextureFormat.RGBAFloat,false,true);
        read.ReadPixels(new Rect(0,0,N,N),0,0);
        float at=read.GetPixel(N/2,N/2).r, near=read.GetPixel(N/2+1,N/2).r, far=read.GetPixel(4,4).r;
        Require(Mathf.Abs(at-.5f)<.02f && Mathf.Abs(near-.5f)<.02f && Mathf.Abs(far-1f)<.001f,"HMD rim "+at+"/"+near+"/"+far);
        RenderTexture.active=null;
    }
    public static void Run()
    {
        var bundle=AssetBundle.LoadFromFile(Path.GetFullPath("Output/huntsmen.das"));
        var shader=bundle.LoadAsset<Shader>("Assets/Huntsmen.shader");
        Require(shader.isSupported && shader.passCount==5,"shader availability");
        CheckRim(bundle.LoadAsset<Shader>("Assets/HmdRim.shader"));
        var mat=new Material(shader);
        var mesh=new Mesh();
        mesh.vertices=new[]{new Vector3(-1,-1),new Vector3(1,-1),new Vector3(1,1),new Vector3(-1,1)};
        mesh.uv=new[]{Vector2.zero,Vector2.right,Vector2.one,Vector2.up};
        mesh.triangles=new[]{0,1,2,0,2,3};
        var rt=new RenderTexture(N,N,24,RenderTextureFormat.ARGBFloat,RenderTextureReadWrite.Linear);
        rt.Create();
        var pixel=Solid(Color.black);
        Color Read(int pass,int x)
        {
            RenderTexture.active=rt;
            GL.Clear(false,true,Color.black);
            Require(mat.SetPass(pass),"pass "+pass);
            Graphics.DrawMeshNow(mesh,Matrix4x4.identity);
            pixel.ReadPixels(new Rect(0,0,N,N),0,0);
            return pixel.GetPixel(x,N/2);
        }
        // Place a panel one metre ahead of an orthographic test eye.
        RenderTexture.active=rt;
        GL.PushMatrix();
        GL.modelview=Matrix4x4.identity;
        GL.LoadProjectionMatrix(Matrix4x4.Ortho(-1,1,-1,1,.1f,10));
        mat.SetVector("_Origin",new Vector4(0,123,0,0));
        mat.SetFloat("_SurfaceId",1);
        mesh.triangles=new[]{0,2,1,0,3,2};
        var panel=Matrix4x4.Translate(Vector3.back);
        for (int pass=0;pass<2;pass++)
        {
            GL.Clear(true,true,Color.black);
            Require(mat.SetPass(pass),"geometry pass");
            Graphics.DrawMeshNow(mesh,panel);
            pixel.ReadPixels(new Rect(0,0,N,N),0,0);
            var value=pixel.GetPixel(32,32);
            Require(Mathf.Abs(value.r-1)<.01f && (pass!=0 || Mathf.Abs(value.g-123)<.1f),"geometry "+pass+" "+value);
        }
        GL.PopMatrix();
        mat.SetVector("_Tone",new Vector4(0,1,0,0));
        mat.SetVector("_Lens",new Vector4(1,1,0,0));
        mat.SetVector("_Aperture",new Vector4(.2f,.6f,.8f,.36f));
        mat.SetTexture("_Outside",Solid(new Color(.5f,.4f,.2f,1)));
        mat.SetTexture("_Window",Solid(Color.black));
        Require(Read(3,32).r<.001f,"protected screen");
        mat.SetTexture("_Window",Solid(Color.white));
        float centre=Read(3,32).r, edge=Read(3,46).r, canopy=Read(3,62).r;
        Require(centre>.35f && centre<.45f && edge>0 && edge<centre && canopy<.001f,"feather and canopy "+centre+"/"+edge+"/"+canopy);
        var ramp=Solid(Color.black);
        for(int y=0;y<N;y++) for(int x=0;x<N;x++) ramp.SetPixel(x,y,new Color((x+.5f)/N,0,0));
        ramp.Apply();
        mat.SetTexture("_Outside",ramp);
        mat.SetVector("_Crop",new Vector4(.5f,1,0,0));
        Require(Mathf.Abs(Read(3,36).r-.8f*(.5f+9f/64))<.01f,"cropped feed registration");
        mat.SetVector("_Crop",Vector4.zero);
        mat.SetTexture("_Outside",Solid(new Color(.5f,.4f,.2f,1)));
        mat.SetVector("_Vision",new Vector4(1,1,0,1));
        mat.SetVector("_Lens",new Vector4(1,1,0,1));
        Color pane=Read(3,32);
        Require(pane.r>.1f && Mathf.Abs(pane.r-pane.g)<.001f && Mathf.Abs(pane.g-pane.b)<.001f,"night aperture");
        mat.SetVector("_Phosphor",new Vector4(.8f,1,.7f,1));
        var green=Read(3,32);
        Require(green.g>green.r && green.g>green.b,"green phosphor");
        mat.SetVector("_Phosphor",Vector4.zero);
        mat.SetTexture("_Outside",Solid(new Color(2,2,2,1)));
        float lamp=Read(3,32).r;
        mat.SetTexture("_Outside",Solid(new Color(5,5,5,1)));
        Require(Read(3,32).r>lamp && lamp>pane.r,"night highlight compression");
        mat.SetVector("_Tone",new Vector4(0,0,1,0));
        Require(Read(3,32).r<.001f,"sensor dropout");
        mat.SetVector("_Tone",new Vector4(0,1,0,0));
        mat.SetVector("_Vision",new Vector4(1,1,0,1));
        mat.SetVector("_Origin",new Vector4(0,0,0,310));
        mat.SetTexture("_Relief",Solid(new Color(1,310,0,1)));
        Require(Read(2,62).r<.001f,"terrain outside window");
        mat.SetVector("_Aperture",new Vector4(10,11,1,1));
        Color night=Read(2,32);
        Require(night.r>.9f && Mathf.Abs(night.r-night.g)<.01f && Mathf.Abs(night.g-night.b)<.01f,"white level "+night);
        mat.SetVector("_Vision",new Vector4(0,1,0,1));
        Color day=Read(2,32);
        Require(day.r>day.g && day.g>day.b,"amber level "+day);
        mat.SetVector("_Tone",new Vector4(1,1,0,0));
        mat.SetVector("_Landing",new Vector4(.5f,.5f,0,1.8f));
        Require(Read(2,32).r<.2f,"approach declutter");
        mat.SetVector("_Landing",new Vector4(.8125f,.5f,0,1.8f));
        Require(Read(2,52).r<.2f && Read(2,32).r>.9f,"off-axis deck follows head turn");
        mat.SetTexture("_Relief",Solid(new Color(1,310,0,2)));
        Require(Read(2,32).r<.001f,"water exclusion");
        // Tracked unit silhouette + Night FLIR white-hot + TALOS isolated emitter checks.
        mat.SetVector("_Tone",new Vector4(0,1,0,0));
        mat.SetVector("_Vision",new Vector4(0,0,0,1));
        mat.SetVector("_Style",new Vector4(1.25f,.92f,.14f,.38f));
        mat.SetVector("_Fx",Vector4.zero);
        mat.SetColor("_Clear",new Color(.1f,1f,.35f,1f));
        mat.SetColor("_Caution",new Color(1f,.69f,.12f,1f));
        mat.SetColor("_Alert",new Color(1f,.19f,.16f,1f));
        mat.SetColor("_Hostile",new Color(1f,.25f,.18f,1f));
        mat.SetColor("_Argus",new Color(.22f,.88f,1f,1f));
        mat.SetColor("_Friendly",new Color(.25f,.85f,1f,1f));
        mat.SetColor("_Neutral",new Color(.82f,.84f,.88f,1f));
        mat.SetTexture("_Relief",Solid(new Color(1200,500,0,7))); // TALOS isolated emitter
        Color iso=Read(2,32);
        Require(iso.r>.05f && iso.r>iso.b,"isolated emitter fill");
        mat.SetVector("_Vision",new Vector4(1,0,0,1));
        mat.SetTexture("_Relief",Solid(new Color(1200,500,0,4))); // Night FLIR enemy air
        Color flir=Read(2,32);
        Require(flir.r>.15f && flir.g>.10f && flir.b>.10f,"night FLIR white-hot unit");
        mat.SetVector("_Vision",new Vector4(0,1,0,1));
        mat.SetVector("_Optics",new Vector4(0,0,1,1));
        mat.SetTexture("_Relief",Solid(new Color(10,25,-1,1)));
        Color wall=Read(2,32);
        Require(wall.b>wall.r && wall.b>.001f,"facade shading "+wall);
        // 6th-gen thermal (ground/sky/unit separation) + Daylight colour NV + outline-only checks.
        mat.SetVector("_Tone",new Vector4(0,1,0,0));
        mat.SetVector("_Vision",new Vector4(0,0,0,1));
        mat.SetVector("_Lens",new Vector4(1,1,0,1));
        mat.SetVector("_Optics",Vector4.zero);
        mat.SetVector("_Aperture",new Vector4(.2f,.6f,1,1));
        mat.SetTexture("_Outside",Solid(new Color(.5f,.5f,.5f,1)));
        mat.SetTexture("_Window",Solid(Color.white));
        mat.SetTexture("_Relief",Solid(new Color(500,200,0,0))); // sky (cold)
        mat.SetVector("_Palette",new Vector4(2,1,0,0)); // Ironbow
        Color ironSky=Read(3,32);
        mat.SetTexture("_Relief",Solid(new Color(500,200,0,1))); // ground (mid)
        Color ironGround=Read(3,32);
        mat.SetTexture("_Relief",Solid(new Color(500,200,0,4))); // unit (hot)
        Color ironUnit=Read(3,32);
        Require(ironSky.b>ironSky.r && ironGround.r>ironSky.r+.15f && ironUnit.r>.9f && ironUnit.g>.75f,"ironbow sky/ground/unit "+ironSky+"/"+ironGround+"/"+ironUnit);
        mat.SetVector("_Palette",new Vector4(1,1,0,0)); // BlackHot
        mat.SetTexture("_Relief",Solid(new Color(500,200,0,0)));
        Color bhotSky=Read(3,32);
        mat.SetTexture("_Relief",Solid(new Color(500,200,0,4)));
        Color bhotUnit=Read(3,32);
        Require(bhotSky.r>bhotUnit.r+.5f,"black-hot sky vs unit "+bhotSky+"/"+bhotUnit);
        // Thermal see-through and target bloom (global _HuntsmenThermal from ArgusHmdLook; zero is the old picture).
        mat.SetVector("_Palette",new Vector4(5,1,0,0)); // WhiteHot
        mat.SetTexture("_Outside",Solid(new Color(.9f,.9f,.9f,1))); // flat white cloud
        var rampUp=Ramp(20); var rampDown=Ramp(-20);
        Shader.SetGlobalVector("_HuntsmenThermal",Vector4.zero);
        mat.SetTexture("_Relief",rampUp); float flatUp=Read(3,32).r;
        mat.SetTexture("_Relief",rampDown); float flatDown=Read(3,32).r;
        Shader.SetGlobalVector("_HuntsmenThermal",new Vector4(1,1,1,0));
        mat.SetTexture("_Relief",rampUp); float seeUp=Read(3,32).r;
        mat.SetTexture("_Relief",rampDown); float seeDown=Read(3,32).r;
        Require(Mathf.Abs(flatUp-flatDown)<.02f && Mathf.Abs(seeUp-seeDown)>.15f,"thermal terrain through cloud "+flatUp+"/"+flatDown+"/"+seeUp+"/"+seeDown);
        mat.SetTexture("_Outside",Solid(new Color(.1f,.1f,.1f,1)));
        var beside=Solid(new Color(500,200,0,1));
        for (int y=0;y<N;y++) { beside.SetPixel(34,y,new Color(500,200,0,5)); beside.SetPixel(35,y,new Color(500,200,0,5)); }
        beside.Apply();
        mat.SetTexture("_Relief",beside); float bloom=Read(3,32).r;
        Shader.SetGlobalVector("_HuntsmenThermal",new Vector4(1,0,1,0));
        float noBloom=Read(3,32).r;
        Require(bloom>noBloom+.15f,"thermal bloom beside a tracked unit "+bloom+"/"+noBloom);
        Shader.SetGlobalVector("_HuntsmenThermal",Vector4.zero);
        Debug.Log("HUNTSMEN_THERMAL cloud "+flatUp+"/"+flatDown+" -> "+seeUp+"/"+seeDown+" bloom "+noBloom+" -> "+bloom);
        mat.SetVector("_Palette",new Vector4(6,1,0,0)); // Daylight colour NV (night-to-day)
        mat.SetVector("_Vision",new Vector4(1,0,0,1));
        mat.SetVector("_Lens",new Vector4(1,1,0,4));
        mat.SetTexture("_Outside",Solid(new Color(.03f,.08f,.04f,1)));
        Color dayNv=Read(3,32);
        Require(dayNv.g>dayNv.r && dayNv.g>.35f,"daylight colour NV lifts dark green "+dayNv);
        // Direct world grading in Topography pass.
        mat.SetVector("_Vision",new Vector4(0,0,0,1));
        mat.SetVector("_Lens",new Vector4(1,1,0,1));
        mat.SetVector("_Palette",new Vector4(2,1,1,0));
        mat.SetTexture("_SceneColor",Solid(new Color(.5f,.5f,.5f,1)));
        mat.SetTexture("_Relief",Solid(new Color(500,200,0,1)));
        Color worldIron=Read(2,32);
        Require(worldIron.r>.3f,"world ironbow ground "+worldIron);
        float rim=Read(2,46).r;
        Require(rim>0 && rim<worldIron.r && Read(2,62).r<.001f,"world feather and clear canopy");
        mat.SetVector("_Lens",new Vector4(2,1,0,1));
        foreach (float radius in new[]{22.5f,35f,55f})
        {
            mat.SetVector("_Aperture",new Vector4((radius-4)*Mathf.Deg2Rad,radius*Mathf.Deg2Rad,1,1));
            int x=32+Mathf.RoundToInt(16*Mathf.Tan(radius*Mathf.Deg2Rad));
            foreach (int mode in new[]{0,1,2,3,4,5,6})
            {
                mat.SetVector("_Palette",new Vector4(mode,1,1,0));
                Require(Read(2,32).maxColorComponent>.01f && Read(2,x+1).maxColorComponent<.001f,
                    "world aperture "+radius+" mode "+mode);
                Require(pixel.GetPixel(x-4,32).maxColorComponent>.01f,"inside "+radius);
            }
        }
        mat.SetVector("_Aperture",new Vector4(10,11,1,1));
        Require(Read(2,62).maxColorComponent>.01f,"sphere periphery");
        mat.SetVector("_Lens",new Vector4(1,1,0,1));
        mat.SetVector("_Aperture",new Vector4(.2f,.6f,1,1));
        mat.SetVector("_Palette",Vector4.zero);
        // Outline-only check: internal normal jump with solid w=1 must NOT draw a crease line.
        var split=Solid(new Color(1,0,0,1));
        for(int y=0;y<N;y++) for(int x=N/2;x<N;x++) split.SetPixel(x,y,new Color(1,1,1,1));
        split.Apply();
        mat.SetTexture("_Window",split);
        mat.SetTexture("_Outside",Solid(new Color(.2f,.2f,.2f,1)));
        mat.SetColor("_Clear",new Color(0,1,0,1));
        Color noCrease=Read(3,N/2);
        Require(Mathf.Abs(noCrease.g-noCrease.r)<.02f,"outline-only suppresses internal creases "+noCrease);
        // Ghost MFD check: w=0.5 makes black MFD background transparent and floats bright green symbology.
        mat.SetTexture("_Window",Solid(new Color(.5f,0,0,1)));
        mat.SetVector("_VisorOpt",new Vector4(0,1,0,0));
        mat.SetTexture("_Outside",Solid(new Color(.6f,.2f,.2f,1)));
        mat.SetTexture("_CabinColor",Solid(Color.black));
        Color ghostBg=Read(3,32);
        Require(ghostBg.r>.5f && ghostBg.g<.25f,"ghost MFD black bg transparent "+ghostBg);
        mat.SetTexture("_CabinColor",Solid(new Color(0,1,0,1)));
        Color ghostSym=Read(3,32);
        Require(ghostSym.g>.85f,"ghost MFD bright symbology visible "+ghostSym);
        mat.SetVector("_VisorOpt",Vector4.zero);
        // Synthetic deck & EODAS missile plume ring check in Pass 2.
        mat.SetVector("_Landing",new Vector4(.5f,.5f,0,1));
        mat.SetTexture("_Relief",Solid(Color.clear));
        mat.SetVector("_Deck0",new Vector4(.2f,.5f,1,1));
        mat.SetVector("_Deck1",new Vector4(.8f,.5f,0,0));
        mat.SetVector("_Deck2",new Vector4(.8f,.8f,0,0));
        mat.SetVector("_Deck3",new Vector4(.2f,.8f,0,0));
        Read(2,32);
        float deckPeak=0;
        for(int dy=-1;dy<=1;dy++) for(int dx=-1;dx<=1;dx++) { var c=pixel.GetPixel(32+dx,N/2+dy); deckPeak=Mathf.Max(deckPeak,Mathf.Min(c.r,c.g)); }
        Require(deckPeak>.35f,"synthetic deck threshold bar "+deckPeak);
        mat.SetVector("_Deck0",Vector4.zero);
        Require(mat.SetPass(4),"depth culling pass");
        RenderTexture.active=null;
        rt.Release();
        Debug.Log("HUNTSMEN_DAS_PASS "+SystemInfo.graphicsDeviceType+" centre="+centre+" feather="+edge+" day="+day+" night="+night);
        bundle.Unload(true);
    }
}
