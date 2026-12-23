using System;
using System.Linq;
using System.Reflection;
using UnityEngine;
using Random = UnityEngine.Random;

// Authoring only: these values are serialized into the private visual template by Unity.
// No global patches, additional render loops or modifications to shared materials.
internal static class SolsticeCloud
{
    static FieldInfo Field(object obj, string key) =>
        obj.GetType().GetField(key, BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)
        ?? throw new MissingFieldException(obj.GetType().Name, key);

    static object Read(object obj, string key) => Field(obj, key).GetValue(obj);

    // Optional<T> may be a value type. Write each edited container back to its owner.
    static void Put(object obj, string path, object value)
    {
        int dot = path.IndexOf('.');
        if (dot < 0) { Field(obj,path).SetValue(obj,value); return; }
        var field = Field(obj,path.Substring(0,dot));
        var child = field.GetValue(obj);
        Put(child,path.Substring(dot+1),value);
        field.SetValue(obj,child);
    }

    // Piecewise cubic easing with monotone slopes so the ember tail never dips below zero.
    static AnimationCurve Curve(params float[] points)
    {
        var keys = new Keyframe[points.Length/2];
        for(int i=0;i<keys.Length;i++)
        {
            int j=2*i;
            float slope=0;
            if(i>0 && i+1<keys.Length)
            {
                float a=(points[j+1]-points[j-1])/(points[j]-points[j-2]);
                float b=(points[j+3]-points[j+1])/(points[j+2]-points[j]);
                if(a*b>0) slope=2*a*b/(a+b);
            }
            keys[i]=new Keyframe(points[j],points[j+1],slope,slope);
        }
        return new AnimationCurve(keys);
    }

    static Gradient Tint(Gradient original, params GradientColorKey[] colors)
    {
        var gradient = new Gradient();
        gradient.SetKeys(colors,original.alphaKeys);
        return gradient;
    }

    static Gradient Keys(GradientColorKey[] colors, params float[] alpha)
    {
        var gradient = new Gradient(); var a = new GradientAlphaKey[alpha.Length/2];
        for(int i=0;i<a.Length;i++) a[i]=new GradientAlphaKey(alpha[2*i+1],alpha[2*i]);
        gradient.SetKeys(colors,a);
        return gradient;
    }

    static GradientColorKey Stop(float t,float r,float g,float b) =>
        new GradientColorKey(new Color(r,g,b),t);

    internal static void Apply(MushroomCloud cloud, MushroomCloud stock)
    {
        if (cloud==stock || ReferenceEquals(Read(cloud,"cloud"),Read(stock,"cloud")))
            throw new InvalidOperationException("Expected a private cloud renderer");
        // Flash: a first pulse, a short dip while the shock front hides the fireball, then the long main pulse.
        Put(cloud,"fireball.value.sizeOverTime",Curve(0,0,.10f,300,.45f,620,1.6f,1040,3.6f,1290,5.6f,1380));
        Put(cloud,"fireball.value.emitOverTime",Curve(0,6500,.03f,6500,.10f,1100,.35f,3300,1,5600,2.2f,2700,4,700,5.6f,0));
        var core=Read(Read(cloud,"fireball"),"value");
        Put(cloud,"fireball.value.colorOverTime",Tint((Gradient)Read(core,"colorOverTime"),
            Stop(0,1,1,.98f),Stop(.22f,1,.90f,.68f),Stop(.55f,1,.66f,.34f),Stop(1,1,.42f,.16f)));
        Put(cloud,"lensFlareIntensity",Curve(0,.9f,.10f,.35f,1,.95f,2.4f,.75f,7,0));
        var lamp=cloud.transform.root.GetComponentsInChildren<LightAnimation>(true);
        foreach(var l in lamp)
        {
            if(!l.transform.IsChildOf(cloud.transform) || (float)Read(l,"lightIntensity")<1e8f) continue;
            Put(l,"intensityCurve",Curve(0,1.5f,.03f,1.5f,.10f,.22f,.35f,1.2f,1,2.488f,2.4f,1.55f,4.6f,.50f,8,.13f,14,.03f,20,0));
            var glow=new Gradient();       // the game reads this over the first second only and holds the last colour
            glow.SetKeys(new[]{Stop(0,1,.95f,.88f),Stop(.4f,1,.80f,.56f),Stop(1,1,.52f,.24f)},new[]{new GradientAlphaKey(1,0),new GradientAlphaKey(1,1)});
            Put(l,"colorAnimation",glow);
        }

        // Cap: grows and flattens for as long as it rises, about 7 km wide after 45 s.
        Put(cloud,"cloud.horizontalSizeOverTime",Curve(0,45,.55f,410,2,1130,7,1620,19,2350,45,3300,100,4700,300,8200));
        Put(cloud,"cloud.relativeHeightOverTime",Curve(0,1,3,.96f,13,.79f,32,.64f,110,.45f,300,.29f));
        Put(cloud,"cloud.riseRateOverTime",Curve(0,39,5,140,24,118,90,62,300,14));
        Put(cloud,"cloud.emitOverTime.value",Curve(0,8,1.85f,4000,7,1150,13,520,19,290,30,130,45,48,62,0));
        Put(cloud,"cloud.emitRoughnessOverTime.value",Curve(0,.94f,12,.97f,45,1));
        Put(cloud,"cloud.scrollOverTime",Curve(0,.18f,6,.80f,29,2.5f,110,5.2f,300,8));
        Put(cloud,"cloud.colorOverTime",Tint((Gradient)Read(Read(cloud,"cloud"),"colorOverTime"),
            Stop(0,.42f,.29f,.20f),Stop(.045f,.36f,.25f,.18f),Stop(.12f,.34f,.27f,.23f),
            Stop(.32f,.45f,.40f,.37f),Stop(.70f,.62f,.59f,.57f),Stop(1,.85f,.84f,.83f)));

        // Stem and ground dust: thicker, earth-coloured, fed until the cap has nearly stopped rising.
        Put(cloud,"stem.value.rateOverTime.value",Curve(0,1.5f,.01f,5,.03f,1.8f,.30f,2.1f,.55f,1.5f,.80f,.4f,1,.02f));
        Put(cloud,"stem.value.startSizeOverTime.value",Curve(0,900,.06f,1250,.30f,1850,1,2500));
        Put(cloud,"stem.value.startColorOverTime",Keys(new[]{Stop(0,.50f,.37f,.27f),Stop(.35f,.52f,.43f,.36f),Stop(1,.62f,.57f,.53f)},0,.86f,.60f,.74f,1,0));
        Put(cloud,"updraft.value.strengthOverTime.value",Curve(0,1,45,1,110,.75f,170,.40f,230,0));      // keeps drawing the stem off the ground
        Put(cloud,"baseCloud.value.radiusOverTime.value",Curve(0,260,.014f,1450,.05f,2300,.14f,3200,.32f,3900));
        Put(cloud,"baseCloud.value.rateOverTime.value",Curve(0,25,.035f,40,.06f,15,.14f,10,.32f,3,1,0));
        Put(cloud,"baseCloud.value.startSizeOverTime.value",Curve(0,480,.05f,820,.14f,1150,.40f,1500,1,1700));
        Put(cloud,"baseCloud.value.colorOverTime",Keys(new[]{Stop(0,.53f,.40f,.29f),Stop(.4f,.56f,.47f,.39f),Stop(1,.60f,.55f,.51f)},0,1,.20f,.80f,.60f,.55f,1,0));

        var cap=(MeshRenderer)Read(Read(cloud,"cloud"),"meshRenderer");
        cap.gameObject.AddComponent<SolsticePlume>();

        // Over water the game removes its stem and ground dust. A spare stem, off until then, carries the sea column.
        foreach(var p in cloud.GetComponentsInChildren<ParticleSystem>(true))
            if(p.name=="stemParticles")
            {
                var sea=UnityEngine.Object.Instantiate(p.gameObject,p.transform.parent);
                sea.name=SolsticePlume.Sea;
                sea.SetActive(false);
                break;
            }

        // Stagger the native translucent layers into a low warm veil and cooler upper wisps.
        var rings=(Array)Read(cloud,"cloudRings");
        for(int i=0;i<rings.Length;i++)
        {
            var ring=rings.GetValue(i);
            if(ReferenceEquals(ring,((Array)Read(stock,"cloudRings")).GetValue(i)))
                throw new InvalidOperationException("Shared ring data");
            float u=i/(float)Math.Max(1,rings.Length-1);
            Put(ring,"altitudeMax",Mathf.Lerp(900,4150,u));
            Put(ring,"maxRadius",Mathf.Lerp(5500,7850,u));
            Put(ring,"emissionOverTime",Curve(0,1.9f,4,1.55f,11,.62f,21,0));
            var veil=Tint((Gradient)Read(ring,"colorOverRadius"),
                Stop(0,.66f,.76f,.86f),Stop(.14f,.85f,.89f,.96f),Stop(.26f,1,.93f,.81f));
            Put(ring,"colorOverRadius",veil);
            rings.SetValue(ring,i);
        }
    }

    internal static bool Check(MushroomCloud cloud, MushroomCloud stock)
    {
        float Width(MushroomCloud c) => ((AnimationCurve)Read(Read(c,"cloud"),"horizontalSizeOverTime")).Evaluate(19);
        float Fade(MushroomCloud c) => ((AnimationCurve)Read(Read(Read(c,"cloud"),"emitOverTime"),"value")).Evaluate(24);
        return cloud.GetComponentInChildren<SolsticePlume>(true) &&
            cloud.GetComponentsInChildren<ParticleSystem>(true).Count(p=>p.name==SolsticePlume.Sea && !p.gameObject.activeSelf)==1 &&
            !stock.GetComponentInChildren<SolsticePlume>(true) && Mathf.Abs(Width(cloud)-2350)<1 && Width(stock)<1000 && Fade(cloud)>50 && Fade(stock)<=0;
    }
}

// Four lightweight render-only layers follow the animated cap. No extra particle systems.
// Borrow its shader and mesh, then vary the scroll and glow per renderer.
public sealed class SolsticePlume : MonoBehaviour
{
    static readonly int ColorId=Shader.PropertyToID("_CloudColor");
    static readonly int GlowId=Shader.PropertyToID("_EmissiveStrength");
    static readonly int RoughId=Shader.PropertyToID("_EmissiveRoughness");
    static readonly int ScrollId=Shader.PropertyToID("_ScrollPosition");
    MeshRenderer cap, mantle, crown, throat, collar;
    MaterialPropertyBlock props;
    internal const string Sea="Solstice sea column";
    ParticleSystem stem, sea;
    Transform surface;
    float age, owed, mist;

    MeshRenderer Layer(string label, Mesh shape)
    {
        var obj=new GameObject(label);
        obj.transform.SetParent(transform,false);
        obj.layer=gameObject.layer;
        obj.AddComponent<MeshFilter>().sharedMesh=shape;
        var r=obj.AddComponent<MeshRenderer>();
        r.sharedMaterial=cap.sharedMaterial;
        r.shadowCastingMode=UnityEngine.Rendering.ShadowCastingMode.Off;
        r.enabled=false;
        return r;
    }

    void OnEnable() { age=0; owed=0; mist=0; }

    void LateUpdate()
    {
        if(!cap)
        {
            cap=GetComponent<MeshRenderer>();
            var filter=GetComponent<MeshFilter>();
            if(!cap || !filter || !filter.sharedMesh || !cap.sharedMaterial)
            {
                enabled=false;
                return;
            }
            props=new MaterialPropertyBlock();
            mantle=Layer("Solstice rolling mantle",filter.sharedMesh);
            crown=Layer("Solstice crown",filter.sharedMesh);
            throat=Layer("Solstice burning throat",filter.sharedMesh);
            collar=Layer("Solstice skirt",filter.sharedMesh);
            foreach(var p in GetComponentsInChildren<ParticleSystem>(true)) { if(p.name=="stemParticles") stem=p; if(p.name==Sea) sea=p; }
            if(!stem && sea) OpenSea();
        }
        age+=Time.deltaTime;
        float Ramp(float a,float b) => Mathf.SmoothStep(0,1,(age-a)/(b-a));
        Feed();
        FeedSea();
        float lift=Ramp(2,14);
        float cool=Ramp(12,34);
        float settle=1-Ramp(95,150);
        float smoke=Ramp(1,8)*settle;
        float top=Ramp(2,10)*settle;
        Draw(mantle,smoke,1.30f,.86f,-.26f,25+age*1.4f,
            Color.Lerp(new Color(.33f,.22f,.15f),new Color(.36f,.32f,.30f),cool),
            250*Ramp(1,5)*(1-Ramp(9,40)),.92f+age*.047f);
        Draw(crown,top,.84f,.82f,.27f+.17f*lift,153-age*1.1f,
            Color.Lerp(new Color(.50f,.33f,.20f),new Color(.47f,.43f,.41f),cool),
            460*Ramp(2,7)*(1-Ramp(12,48)),.31f+age*.089f);
        // Fire drawn up into the cap, then the skirt of condensed air that hangs under the cap.
        Draw(throat,Ramp(2.5f,7)*(1-Ramp(15,27)),.36f,1.15f,-.50f,80-age*2.2f,
            new Color(.36f,.22f,.13f),430*Ramp(3,7)*(1-Ramp(8,24)),.5f+age*.12f);
        Draw(collar,Ramp(13,28)*(1-Ramp(42,68)),.66f,.62f,-.62f,210+age*.8f,
            Color.Lerp(new Color(.40f,.31f,.26f),new Color(.56f,.53f,.51f),cool),0,.15f+age*.03f);
    }

    // The game feeds the stem only at the ground, and the cap outruns it. Add smoke along the whole column, up into the cap, until the cloud thins out.
    void Feed()
    {
        if(!stem || age<9 || age>135) return;
        var ground=stem.main.customSimulationSpace;
        if(!ground) return;                                                  // no stem on a high air burst
        var top=ground.InverseTransformPoint(transform.position);
        if(top.y<600) return;
        owed+=Time.deltaTime*Mathf.Lerp(3.2f,1.6f,(age-60)/70);
        for(;owed>=1;owed--)
        {
            float h=1-Mathf.Pow(Random.value,1.25f)*.97f;                     // more of it high up, where the gap opens
            var off=Random.insideUnitCircle*(top.y*.035f+90);
            stem.Emit(new ParticleSystem.EmitParams {
                position=top*(h*.97f)+new Vector3(off.x,0,off.y),
                velocity=Vector3.up*Mathf.Lerp(8,55,h)*Mathf.Clamp01(1.2f-age/130),
                startLifetime=Random.Range(38f,60f),
                startSize=Mathf.Lerp(1050,1750,Mathf.Clamp01(age/80))*Mathf.Lerp(.85f,1.2f,h)*Random.Range(.85f,1.15f)},1);
        }
    }

    // Low burst over water: stand the spare stem on the sea below the burst.
    void OpenSea()
    {
        var at=transform.position;
        var water=WaterManager.GetPositionOnWater(at);
        if(at.y<water.y || at.y-water.y>1800) return;
        surface=new GameObject("Solstice sea level").transform;
        surface.SetParent(Datum.origin,false);
        surface.SetPositionAndRotation(water,Quaternion.identity);
        Destroy(surface.gameObject,260);
        sea.gameObject.SetActive(true);
        sea.transform.rotation=Quaternion.identity;
        var main=sea.main; main.simulationSpace=ParticleSystemSimulationSpace.Custom; main.customSimulationSpace=surface; main.maxParticles=700;
        var emission=sea.emission; emission.enabled=false;                   // only what FeedSea asks for
        sea.Play(false);
    }

    // Spray and steam: a ring of mist running out over the sea, and a white column drawn up into the cap.
    void FeedSea()
    {
        if(!surface || !sea) return;
        var top=surface.InverseTransformPoint(transform.position);
        if(age>1.5f && age<34)
        {
            float out01=Mathf.Clamp01((age-1.5f)/22);
            mist+=Time.deltaTime*Mathf.Lerp(26,3,out01);
            for(;mist>=1;mist--)
            {
                var way=Quaternion.Euler(0,Random.value*360,0)*Vector3.forward;
                float r=Mathf.Lerp(500,3300,Mathf.Sqrt(out01))*Random.Range(.80f,1.05f);
                Puff(way*r+Vector3.up*Random.Range(40f,230f),way*Mathf.Lerp(55,6,out01)+Vector3.up*3,
                    Random.Range(22f,42f),Mathf.Lerp(650,1250,out01)*Random.Range(.8f,1.2f),.55f);
            }
        }
        if(age<4 || age>125 || top.y<500) return;
        float rise=Mathf.Clamp((top.y-500)/age,12,70);
        owed+=Time.deltaTime*(age<30?7:Mathf.Lerp(6,3.4f,(age-30)/80));
        for(;owed>=1;owed--)
        {
            float h=(Random.value<.28f?Random.value*.16f:Random.value)*.97f;             // enough at the foot to keep it on the sea
            var off=Random.insideUnitCircle*(top.y*.045f+130+330*(1-h)*(1-h));      // wider at the foot
            Puff(top*h+new Vector3(off.x,40,off.y),Vector3.up*rise*h*Mathf.Clamp01(1.25f-age/125),
                Random.Range(32f,52f),Mathf.Lerp(800,1650,Mathf.Clamp01(age/70))*Mathf.Lerp(.95f,1.15f,h)*Random.Range(.85f,1.15f),.74f*Mathf.Clamp01((132-age)/45));
        }
    }

    void Puff(Vector3 at,Vector3 speed,float life,float size,float alpha)
    {
        float white=Random.Range(.70f,.86f);
        sea.Emit(new ParticleSystem.EmitParams {position=at,velocity=speed,startLifetime=life,startSize=size,startColor=new Color(white*.96f,white*.99f,white,alpha)},1);
    }

    void Draw(MeshRenderer r,float weight,float width,float height,float offset,
              float yaw,Color color,float glow,float scroll)
    {
        r.enabled=cap.enabled && weight>.01f;
        if(!r.enabled) return;
        var t=r.transform;
        t.localPosition=Vector3.up*(offset*weight);
        t.localScale=new Vector3(width,height,width)*weight;
        t.localRotation=Quaternion.AngleAxis(yaw,Vector3.up);
        props.SetColor(ColorId,color);
        props.SetFloat(GlowId,glow);
        props.SetFloat(RoughId,.99f);
        props.SetFloat(ScrollId,scroll);
        r.SetPropertyBlock(props);
    }

    void OnDisable()
    {
        if(mantle) mantle.enabled=false;
        if(crown) crown.enabled=false;
        if(throat) throat.enabled=false;
        if(collar) collar.enabled=false;
    }
}
