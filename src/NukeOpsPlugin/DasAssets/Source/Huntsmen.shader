// Huntsmen D19. Depth, mask, silhouette and composite passes adapted from Astervolans NO-VISR 1.0.3 (MIT, see NOTICE.txt).
Shader "Hidden/Huntsmen/D19"
{
    Properties
    {
        _SurfaceId ("Surface", Float) = 1
        _Cull ("Cull", Float) = 2
    }
    SubShader
    {
        CGINCLUDE
        #include "UnityCG.cginc"
        float _SurfaceId;
        struct Input { float4 vertex : POSITION; float2 uv : TEXCOORD0; UNITY_VERTEX_INPUT_INSTANCE_ID };
        struct Geo { float4 pos : SV_POSITION; float3 world : TEXCOORD0; float depth : TEXCOORD1; };
        Geo geoVert(Input v)
        {
            UNITY_SETUP_INSTANCE_ID(v);
            Geo o;
            o.pos=UnityObjectToClipPos(v.vertex);
            o.world=mul(unity_ObjectToWorld,v.vertex).xyz;
            o.depth=-UnityObjectToViewPos(v.vertex).z;
            return o;
        }
        struct Screen { float4 pos: SV_POSITION; float2 uv:TEXCOORD0; };
        Screen screenVert(Input v)
        {
            Screen o;
            o.pos=float4(v.vertex.xy,0,1);
            o.uv=v.uv;
            return o;
        }
        sampler2D _Relief, _Window, _Outside, _SceneColor, _CabinColor;
        float4 _Relief_TexelSize, _Window_TexelSize, _SceneColor_TexelSize, _Outside_TexelSize;
        float4 _Origin, _Landing, _Vision, _Tone, _Clear, _Caution, _Alert, _Aperture, _Lens;
        // optics: contrast, night gain, static-edge strength, pixel threshold
        float4 _Crop, _Optics, _Phosphor, _DepthStep, _Palette, _VisorOpt;
        float4 _CamPos, _CamRight, _CamUp, _CamFwd;
        float4 _Sam0, _Sam1, _Sam2, _Sam3;
        float4 _Plume0, _Plume1, _Plume2, _Plume3;
        float4 _Deck0, _Deck1, _Deck2, _Deck3;
        float4 _Style, _Fx, _Friendly, _Hostile, _Argus, _Neutral;
        float3 sharpenSample(sampler2D tex, float2 uv, float2 texel, float strength)
        {
            float3 c=tex2D(tex,uv).rgb;
            if (strength<=.001) return c;
            float2 d=abs(texel);
            float3 blur=.25*(tex2D(tex,uv+float2(d.x,0)).rgb+tex2D(tex,uv-float2(d.x,0)).rgb
                            +tex2D(tex,uv+float2(0,d.y)).rgb+tex2D(tex,uv-float2(0,d.y)).rgb);
            return saturate(c+(c-blur)*(strength*1.35));
        }
        float segDist(float2 p, float2 a, float2 b, float aspect)
        {
            float2 pa=(p-a)*float2(aspect,1);
            float2 ba=(b-a)*float2(aspect,1);
            float h=saturate(dot(pa,ba)/max(dot(ba,ba),1e-6));
            return length(pa-ba*h);
        }
        float3 outlineColour(float3 scene, float mode, float night)
        {
            if (mode>.5 && mode<1.5) return float3(.03,.05,.08);
            if (mode>=1.5 && mode<2.5) return float3(.35,.98,1);
            float edgeLuma=dot(scene,float3(.2126,.7152,.0722));
            float3 edge=lerp(_Clear.rgb,float3(.85,.93,1),night);
            return lerp(edge,float3(.035,.07,.085),smoothstep(.42,.82,edgeLuma));
        }
        float reliefEdgeDetail(float2 uv, float4 c)
        {
            if (c.a<.5 || c.a>=1.5 || c.x<=0) return 0;
            float2 stepUV=abs(_Relief_TexelSize.xy)*1.35;
            float4 a=tex2D(_Relief,uv+float2(stepUV.x,0));
            float4 b=tex2D(_Relief,uv-float2(stepUV.x,0));
            float4 d=tex2D(_Relief,uv+float2(0,stepUV.y));
            float4 e=tex2D(_Relief,uv-float2(0,stepUV.y));
            float delta=max(max(a.x,b.x),max(d.x,e.x))-c.x;
            float rim=smoothstep(.025,.12,delta/max(c.x,10));
            float coast=any(abs(float4(a.a,b.a,d.a,e.a)-2)<.25) ? .9 : 0;
            float facade=step(c.z,-.5)*.65;
            return saturate(max(max(rim,coast),facade))*(1-smoothstep(12000,24000,c.x));
        }
        float4 _HuntsmenThermal;   // x: see through cloud, y: tracked target bloom, z: scene detail (ArgusHmdLook; 0 = off)
        // Thermal cues for one pixel: x cloud/haze cover of the scene image, y local contrast, z tracked unit close by, w terrain slope shade.
        float4 thermalCues(sampler2D tex, float2 suv, float2 texel, float2 ruv, float4 c)
        {
            float4 k=_HuntsmenThermal;
            if (max(k.x,max(k.y,k.z))<=.001) return float4(0,0,0,.5);
            const float3 W=float3(.2126,.7152,.0722);
            float3 s0=tex2Dlod(tex,float4(suv,0,0)).rgb;
            float l0=dot(s0,W);
            float2 r=abs(texel)*3;
            float sum=0, sq=0, dlo=1e4, dhi=-1e4;
            [unroll] for (int i=0;i<8;i++)
            {
                float an=i*.7853982;
                float l=dot(tex2Dlod(tex,float4(suv+float2(cos(an),sin(an))*r,0,0)).rgb,W);
                sum+=l; sq+=l*l; dlo=min(dlo,l0-l); dhi=max(dhi,l0-l);
            }
            float m=sum/8;
            float spread=max(0,sq/8-m*m);
            float hi=max(s0.r,max(s0.g,s0.b)), lo=min(s0.r,min(s0.g,s0.b));
            float sat=(hi-lo)/max(hi,.001);
            // Cloud and haze: bright, grey and smooth. Far terrain counts as hazy too.
            float cloud=smoothstep(.38,.70,m)*(1-smoothstep(.08,.24,sat))*(1-smoothstep(.0008,.006,spread));
            if (c.a>=.5 && c.a<2.5) cloud=max(cloud,smoothstep(6000,20000,c.x)*.6);
            // Point-like only: a spot brighter (or darker) than every sample around it. Edges of cloud, fields and roads score 0.
            float detail=max(0,max(dlo,-dhi))/max(m,.08);
            float2 rr=abs(_Relief_TexelSize.xy)*2.5;
            float4 a=tex2Dlod(_Relief,float4(ruv+float2(rr.x,0),0,0)), b=tex2Dlod(_Relief,float4(ruv-float2(rr.x,0),0,0));
            float4 d=tex2Dlod(_Relief,float4(ruv+float2(0,rr.y),0,0)), e=tex2Dlod(_Relief,float4(ruv-float2(0,rr.y),0,0));
            float4 f=tex2Dlod(_Relief,float4(ruv+rr*.7,0,0)), g=tex2Dlod(_Relief,float4(ruv-rr*.7,0,0));
            float4 h=tex2Dlod(_Relief,float4(ruv+float2(rr.x,-rr.y)*.7,0,0)), j=tex2Dlod(_Relief,float4(ruv+float2(-rr.x,rr.y)*.7,0,0));
            float ids=max(max(max(a.a,b.a),max(d.a,e.a)),max(max(f.a,g.a),max(h.a,j.a)));
            float near=c.a>=2.5 ? 0 : step(2.5,ids);
            float shade=.5;
            float lowId=min(min(a.a,b.a),min(d.a,e.a)), highId=max(max(a.a,b.a),max(d.a,e.a));
            if (c.a>=.5 && c.a<1.5 && c.x>0 && lowId>=.5 && highId<2.5)
            {
                float run=max(1,c.x*2*_Lens.y*rr.y*2);
                float2 grad=float2(a.y-b.y,d.y-e.y)/run;
                shade=saturate(.5+.45*clamp(dot(grad,float2(-.6,.8)),-1.2,1.2));
            }
            return float4(cloud,detail,near,shade);
        }
        void addPlumeRing(float2 vp, float4 pl, float aspect, float sig, inout float3 rgb, inout float alpha)
        {
            if (pl.w<.5) return;
            float2 d=(vp-pl.xy)*float2(aspect,1);
            float r=length(d);
            float pulse=.5+.5*sin(_Tone.w*8);
            float rad=lerp(.022,.028,pulse);
            float ring=1-smoothstep(.0012,.0032,abs(r-rad));
            float ticks=(1-smoothstep(.001,.0025,min(abs(d.x),abs(d.y))))*step(rad-.006,r)*step(r,rad+.010);
            float k=saturate(max(ring,ticks*.85))*sig*saturate(.65+pl.z*.35);
            if (k>.001)
            {
                float3 col=lerp(float3(1,.62,.12),float3(1,.96,.72),pulse);
                rgb=lerp(rgb,col,k);
                alpha=saturate(alpha+k);
            }
        }
        void addTacticalOverlay(float2 vp, float4 rel, float sig, inout float3 rgb, inout float alpha)
        {
            float aspect=max(.5,_Landing.w);
            // 1. TALOS SAM threat terrain masking (only for tracked emitters; exposed vs masked valleys)
            if (_VisorOpt.w>.5 && rel.a>=.5 && rel.a<1.5 && rel.x>0)
            {
                float2 ndc=vp*2-1;
                float3 ray=normalize(_CamFwd.xyz+_CamRight.xyz*(ndc.x*_Lens.x)+_CamUp.xyz*(ndc.y*_Lens.y));
                float3 wp=_CamPos.xyz+ray*rel.x;
                float exposed=0, masked=0, border=0;
                float4 sams[4]={_Sam0,_Sam1,_Sam2,_Sam3};
                for (int idx=0;idx<4;idx++)
                {
                    if (idx>=_VisorOpt.w || sams[idx].w<=1) continue;
                    float3 diff=wp-sams[idx].xyz;
                    float dist=length(diff.xz);
                    if (dist<sams[idx].w)
                    {
                        float elev=diff.y/max(dist,50);
                        float expK=smoothstep(-.018,.010,elev);
                        exposed=max(exposed,expK);
                        masked=max(masked,1-expK);
                        border=max(border,1-smoothstep(40,140,abs(sams[idx].w-dist)));
                    }
                }
                float distFade=1-smoothstep(18000,34000,rel.x);
                if (exposed>.01 || border>.01)
                {
                    float w=saturate(exposed*.22+border*.55)*distFade*sig;
                    rgb=lerp(rgb,lerp(float3(.95,.22,.14),float3(1,.62,.15),border),w);
                    alpha=saturate(alpha+w);
                }
                else if (masked>.01)
                {
                    float w=masked*.10*distFade*sig;
                    rgb=lerp(rgb,float3(.10,.72,.45),w);
                    alpha=saturate(alpha+w);
                }
            }
            // 2. EODAS missile launch / inbound plume rings
            if (_CamPos.w>.5)
            {
                addPlumeRing(vp,_Plume0,aspect,sig,rgb,alpha);
                addPlumeRing(vp,_Plume1,aspect,sig,rgb,alpha);
                addPlumeRing(vp,_Plume2,aspect,sig,rgb,alpha);
                addPlumeRing(vp,_Plume3,aspect,sig,rgb,alpha);
            }
            // 3. Synthetic carrier / runway deck alignment in LDG mode
            if (_Deck0.z>.5)
            {
                float2 p0=_Deck0.xy, p1=_Deck1.xy, p2=_Deck2.xy, p3=_Deck3.xy;
                float dEdge=min(min(segDist(vp,p0,p1,aspect),segDist(vp,p1,p2,aspect)),
                                min(segDist(vp,p2,p3,aspect),segDist(vp,p3,p0,aspect)));
                float dThr=segDist(vp,p0,p1,aspect);
                float dCl=segDist(vp,.5*(p0+p1),.5*(p2+p3),aspect);
                float lineW=max(.0022,abs(_Relief_TexelSize.y)*.85);
                float deckLine=max(1-smoothstep(lineW*.5,lineW*1.6,dEdge),
                                   .75*(1-smoothstep(lineW*.4,lineW*1.3,dCl)));
                float thrLine=1-smoothstep(lineW*.8,lineW*2.2,dThr);
                float dk=saturate(max(deckLine,thrLine))*sig;
                if (dk>.001)
                {
                    float3 dCol=lerp(float3(.22,.96,.82),float3(1,.88,.25),thrLine);
                    rgb=lerp(rgb,dCol,dk*.92);
                    alpha=saturate(alpha+dk*.92);
                }
            }
        }
        float3 falseColour(float v, float mode)
        {
            v=saturate(v);
            if (mode<1.5)
            {
                // 1: 6th-gen Black-Hot FLIR (pale cool sky, crisp mid-grey ground, ink-black hot targets)
                float inv=1-v;
                return inv*float3(.92,.96,1);
            }
            if (mode<2.5)
            {
                // 2: 6th-gen Ironbow (deep indigo sky -> violet/magenta/orange ground -> blazing yellow-white targets)
                float3 c0=float3(.02,.005,.10);
                float3 c1=float3(.14,.02,.32);
                float3 c2=float3(.48,.05,.46);
                float3 c3=float3(.92,.28,.08);
                float3 c4=float3(1,.96,.68);
                float t=v*4;
                if (t<1) return lerp(c0,c1,t);
                if (t<2) return lerp(c1,c2,t-1);
                if (t<3) return lerp(c2,c3,t-2);
                return lerp(c3,c4,t-3);
            }
            if (mode<3.5)
            {
                // 3: 6th-gen Fusion (deep navy/cobalt -> cyan -> gold -> blazing orange-white targets)
                float3 c0=float3(.03,.05,.22);
                float3 c1=float3(.10,.24,.64);
                float3 c2=float3(.18,.62,.68);
                float3 c3=float3(.92,.78,.14);
                float3 c4=float3(1,.96,.88);
                float t=v*4;
                if (t<1) return lerp(c0,c1,t);
                if (t<2) return lerp(c1,c2,t-1);
                if (t<3) return lerp(c2,c3,t-2);
                return lerp(c3,c4,t-3);
            }
            if (mode<4.5)
            {
                // 4: 6th-gen Arctic (deep navy sky/water -> crisp teal/cyan terrain -> warm gold/white targets)
                float3 c0=float3(.02,.05,.14);
                float3 c1=float3(.05,.26,.42);
                float3 c2=float3(.32,.68,.78);
                float3 c3=float3(.96,.68,.18);
                float3 c4=float3(1,.97,.86);
                float t=v*4;
                if (t<1) return lerp(c0,c1,t);
                if (t<2) return lerp(c1,c2,t-1);
                if (t<3) return lerp(c2,c3,t-2);
                return lerp(c3,c4,t-3);
            }
            // 5: 6th-gen White-Hot FLIR (dark charcoal sky, crisp silver-grey ground, pure white hot targets)
            return v*float3(.95,.98,1);
        }
        float3 gradeOptics(float3 sc, float4 rel, float edgeDetail, float mode, float4 cue)
        {
            float luma=dot(sc,float3(.2126,.7152,.0722));
            float clarity=_VisorOpt.x;
            if (mode>5.5)
            {
                // 6: 6th-gen Daylight / Colour Night Vision (turns night into crystal-clear natural-colour day + fog piercing)
                float safeLuma=max(luma,1e-4);
                float gain=max(1,_Lens.w*(1+_Vision.x*1.35))*max(.2,1+_Optics.y);
                float x=safeLuma*gain;
                float lifted=pow(x/(.58+x),.74);
                float3 col=sc*(lifted/safeLuma);
                col=lerp(lifted.xxx,col,1.18);
                col=saturate((col-.45)*(1.08+_Optics.x*.35)+.45);
                // Fog-piercing subtle ridge/building clarity reconstruction from _Relief
                if (edgeDetail>.01 && clarity>.01)
                    col=lerp(col,saturate(col*1.25+float3(.08,.12,.10)),edgeDetail*clarity*.45);
                return col;
            }
            float x=max(0,luma*_Lens.w*max(.01,1+_Optics.y));
            float v=pow(x/(.72+x),.78);
            float heat;
            float see=saturate(cue.x*_HuntsmenThermal.x*1.25);
            if (rel.a>=11.5) heat=1;                                                   // boosting missile plume: peak IR
            else if (rel.a>=2.5) heat=lerp(.90,1.0,saturate(v*1.15));                  // tracked unit: hot target, clear of the brightest ground
            else if (rel.a>=1.5) heat=lerp(.04,.14,lerp(v,.25,see));                   // water: cool, calm under cloud
            else if (rel.a>=.5)                                                        // ground/terrain: high-clarity + fog-piercing
            {
                float g=saturate((v-.12)*1.45);
                float elev=smoothstep(0,1400,rel.y)*.12;
                float pierce=edgeDetail*clarity*.34;
                float seen=saturate(g+elev+pierce);
                // Under cloud or haze the image says little: ground heat from the terrain the visor knows (height, slope, ridges, coast).
                float known=saturate(.18+smoothstep(0,1400,rel.y)*.30+(cue.w-.5)*.9+edgeDetail*.45);
                float t=lerp(seen,known,see);
                heat=lerp(.12,.62,saturate(t));
                // A small spot unlike everything around it in clear air (a vehicle, a hut) runs hot: above the ground band, below
                // tracked targets. Never through cloud.
                heat=max(heat,lerp(heat,.78,saturate(cue.y*3.5)*_HuntsmenThermal.z*(1-see)));
            }
            else heat=lerp(.02,.10,v*.55);                                             // sky & clouds: always cold
            // Hot bloom around tracked units (friend or foe), so a vehicle a few pixels wide still reads.
            heat=max(heat,lerp(heat,.84,cue.z*_HuntsmenThermal.y));
            return falseColour(heat,mode);
        }
        float3 nightColour(float3 scene)
        {
            float luma=dot(scene,float3(.2126,.7152,.0722));
            // A soft shoulder preserves differences in bright lights, with lifted shadows.
            float x=max(0,luma*_Lens.w*max(.01,1+_Optics.y));
            float value=pow(x/(.72+x),.78);
            float3 phosphor=lerp(float3(1,1,1),_Phosphor.rgb,_Phosphor.a);
            return value*phosphor;
        }
        float cone(float2 uv)
        {
            float2 tangent=(uv*2-1)*_Lens.xy;
            return 1-smoothstep(_Aperture.x,_Aperture.y,atan(length(tangent)));
        }
        // A damaged sensor loses peripheral sectors first. Never cover a failed sector in black.
        float signal(float2 uv)
        {
            float2 p=uv*2-1;
            float wear=_Tone.z;
            float side=smoothstep(.15,.85,abs(p.x-.18*p.y));
            float dropout=smoothstep(.35,.77,wear)*side*(.6+.4*sin(_Tone.w+5*p.y));
            return saturate(1-dropout)*_Tone.y;
        }
        float3 unitColour(float id, out float boost, out float hot, out float prio)
        {
            boost=1; hot=.75; prio=0;
            if (id>11.5) { boost=1.55; hot=1; prio=1; return float3(1,.94,.65); }                              // 12: EODAS hot missile plume
            if (id>10.5) { boost=1.25; hot=1; prio=1; return float3(1,1,1); }                                  // 11: player locked
            if (id>9.5)  { boost=1.1;  hot=.85; prio=1; return _Argus.rgb; }                                   // 10: ARGUS recommended
            if (id>8.5)  { boost=1.3;  hot=1; prio=1; return _Caution.rgb; }                                   // 9: HADES masked missile
            if (id>7.5)  { boost=1.35; hot=1; prio=1; return _Clear.rgb; }                                     // 8: HADES engaged missile
            if (id>6.5)  { boost=1.4;  hot=1; prio=1; return lerp(_Caution.rgb,_Alert.rgb,.5+.5*sin(_Tone.w*6.283)); } // 7: TALOS isolated emitter
            if (id>5.5)  { boost=.75;  hot=.35; prio=0; return _Neutral.rgb; }                                 // 6: neutral
            if (id>4.5)  { boost=1;    hot=.7;  prio=0; return _Hostile.rgb; }                                 // 5: enemy sea/ground/building
            if (id>3.5)  { boost=1.15; hot=1;   prio=1; return _Hostile.rgb; }                                 // 4: enemy air/missile
            return _Friendly.rgb;                                                                              // 3: friendly
        }
        float hash12(float2 p)
        {
            float3 p3=frac(float3(p.xyx)*.1031);
            p3+=dot(p3,p3.yzx+33.33);
            return frac((p3.x+p3.y)*p3.z);
        }
        ENDCG

        Pass
        {
            Name "Relief"
            ZTest LEqual ZWrite On Cull [_Cull]
            CGPROGRAM
            #pragma target 3.5
            #pragma multi_compile_instancing
            #pragma vertex geoVert
            #pragma fragment relief
            float4 relief(Geo i):SV_Target
            {
                float3 p=i.world+_Origin.xyz;
                float2 cell=p.xz/60;
                float2 grid=abs(frac(cell+.5)-.5)/max(fwidth(cell),.0001);
                float wire=1-smoothstep(.1,.9,min(grid.x,grid.y));
                // Store facade orientation separately from the positive ground grid.
                float3 n=cross(ddx(i.world),ddy(i.world));
                if (_SurfaceId==1 && n.y*n.y<.12*dot(n,n)) wire=-1;
                return float4(min(i.depth,64000),clamp(p.y,-4000,16000),wire,_SurfaceId);
            }
            ENDCG
        }
        Pass
        {
            Name "Window"
            ZTest LEqual ZWrite On Cull Off
            CGPROGRAM
            #pragma vertex geoVert
            #pragma fragment mask
            float4 mask(Geo i):SV_Target
            {
                float3 n=normalize(cross(ddx(i.world),ddy(i.world)));
                return float4(_SurfaceId,n*.5+.5);
            }
            ENDCG
        }
        Pass
        {
            Name "Topography"
            Cull Off ZWrite Off ZTest Always Blend One OneMinusSrcAlpha ColorMask RGB
            CGPROGRAM
            #pragma target 3.5
            #pragma vertex screenVert
            #pragma fragment topo
            UNITY_DECLARE_DEPTH_TEXTURE(_CameraDepthTexture);
            float4 topo(Screen i):SV_Target
            {
                float2 uv=i.uv;
                if (_DepthStep.z>.5) uv=(uv-.5)*_Crop.xy+.5;
                float sig=signal(uv);
                // The cropped feed is feathered later by Window. Mask the direct world view once here.
                float coverage=_DepthStep.z>.5 ? 1 : cone(uv);
                if (sig<=.001 || coverage<=0) return 0;
                float4 c=tex2D(_Relief,uv);
                float wPx=_Style.x>.01 ? _Style.x : _Vision.w;
                float2 stepUV=abs(_Relief_TexelSize.xy)*wPx;
                float4 a=tex2D(_Relief,uv+float2(stepUV.x,0));
                float4 b=tex2D(_Relief,uv-float2(stepUV.x,0));
                float4 d=tex2D(_Relief,uv+float2(0,stepUV.y));
                float4 e=tex2D(_Relief,uv-float2(0,stepUV.y));

                float scene=LinearEyeDepth(SAMPLE_DEPTH_TEXTURE(_CameraDepthTexture,uv));
                // The aircraft depth in the main camera must not clip the clean feed.
                if (_DepthStep.z>.5) scene=0;
                float night=_Vision.x;
                float3 outRgb=0;
                float outA=0;

                // --- Tracked unit & TALOS/HADES/ARGUS tactical silhouettes (id >= 3) ---
                float unitStrength=_Style.y;
                if (unitStrength>.001)
                {
                    float maxNId=max(max(a.a,b.a),max(d.a,e.a));
                    if (c.a>=2.5 && c.x>0)
                    {
                        bool occ=scene>0 && scene+max(2,c.x*.004)<c.x;
                        if (!occ)
                        {
                            float diffId=step(.5,max(max(abs(a.a-c.a),abs(b.a-c.a)),max(abs(d.a-c.a),abs(e.a-c.a))));
                            float dMax=max(max(a.x,b.x),max(d.x,e.x));
                            float dEdge=smoothstep(.04,.16,max(0,dMax-c.x)/max(c.x,8));
                            float edge=saturate(max(diffId,dEdge));
                            float boost,hot,prio;
                            float3 col=unitColour(c.a,boost,hot,prio);
                            float declutter=lerp(1,lerp(.25,1,prio),_Fx.z);
                            float distFade=1-smoothstep(28000,42000,c.x);
                            float flir=night*_Style.w*hot;
                            float3 hotCol=(_Palette.x>.5 && _Palette.x<1.5) ? float3(.05,.06,.08) : float3(.95,.98,1);
                            float3 fillCol=lerp(col,hotCol,saturate(flir*1.4));
                            float fillA=saturate(_Style.z+flir*.42)*declutter;
                            float edgeA=saturate(edge*unitStrength*boost)*declutter;
                            float3 uRgb=lerp(fillCol,col*min(1.5,boost),edge);
                            outRgb=uRgb;
                            outA=max(fillA,edgeA)*distFade*sig;
                        }
                    }
                    else if (maxNId>=2.5)
                    {
                        // Outer 1-px silhouette halo onto sky/terrain so distant air targets stay crisp.
                        float4 pick=a.a>=2.5 ? a : (b.a>=2.5 ? b : (d.a>=2.5 ? d : e));
                        bool occ=scene>0 && pick.x>0 && scene+max(2,pick.x*.004)<pick.x;
                        if (!occ && pick.x>0)
                        {
                            float boost,hot,prio;
                            float3 col=unitColour(pick.a,boost,hot,prio);
                            float declutter=lerp(1,lerp(.25,1,prio),_Fx.z);
                            float distFade=1-smoothstep(28000,42000,pick.x);
                            outRgb=col*min(1.4,boost);
                            outA=saturate(.85*unitStrength*boost)*declutter*distFade*sig;
                        }
                    }
                }

                // --- Terrain topography, coastlines, flight-level & 60m night grid (id == 1) ---
                if (c.a>=.5 && c.a<1.5 && c.x>0 && _Vision.y>.001)
                {
                    if (!(scene>0 && scene+max(2,c.x*.003)<c.x))
                    {
                        float h=c.y;
                        float pixel=max(.65,fwidth(h));
                        // Test each neighbour so another surface cannot obscure the water boundary.
                        float coast=any(abs(float4(a.a,b.a,d.a,e.a)-2)<.25)?1:0;
                        float delta=max(max(a.x,b.x),max(d.x,e.x))-c.x;
                        float sky=1-step(.5,min(min(a.a,b.a),min(d.a,e.a)));
                        float rim=max(sky,smoothstep(.035,.16,delta/max(c.x,10)));
                        float gap=_Origin.w-h;
                        float3 day=lerp(_Alert.rgb,_Caution.rgb,smoothstep(-30,200,gap));
                        day=lerp(day,_Clear.rgb,smoothstep(200,500,gap));
                        float grey=lerp(.09,.55,smoothstep(0,1100,h));
                        float3 base=lerp(day,grey.xxx,night);
                        if (_Palette.x>.5 && _Palette.x<5.5 && _Palette.y>.001)
                            base=lerp(base,falseColour(lerp(.14,.60,smoothstep(0,1100,h)),_Palette.x),_Palette.y);
                        float major=abs(frac(h/200+.5)-.5)*200;
                        float minor=abs(frac(h/50+.5)-.5)*50;
                        float contour=(1-smoothstep(.1,1.25,major/pixel))+
                            .32*(1-smoothstep(.1,.9,minor/pixel))*(1-smoothstep(5,18,pixel));
                        contour*=smoothstep(2,12,h)*(1-smoothstep(15,65,pixel));
                        float level=(1-smoothstep(.3,1.8,abs(gap)/pixel))*smoothstep(25,40,_Origin.w);
                        // Suppress subpixel clutter. Project a 3 m facade detail to relief pixels.
                        float detail=1.5*abs(_Relief_TexelSize.w)/max(1,c.x*_Lens.y);
                        float facade=step(c.z,-.5)*smoothstep(.5,1.5,detail/max(.1,_Optics.w));
                        float border=max(max(a.z,b.z),max(d.z,e.z));
                        float wallEdge=max(rim,step(-.5,border));
                        float grid=max(0,c.z)*_Vision.z*(1-smoothstep(1100,3200,c.x));
                        float stroke=saturate(max(max(rim,contour),grid));
                        float3 rgb=lerp(base,float3(.88,.96,1),stroke);
                        rgb=lerp(rgb,lerp(float3(1,.56,.09),float3(1,1,1),night),level);
                        rgb=lerp(rgb,lerp(float3(.25,.85,1),float3(.8,.86,.9),night),coast);
                        float fill=lerp(lerp(.22,.035,smoothstep(120,750,gap)),.30,night);
                        float alpha=max(max(coast,level),lerp(fill,.84,stroke));
                        alpha*=sig*_Vision.y*(1-smoothstep(8000,16500,c.x));
                        float walls=facade*saturate(_Optics.z);
                        float3 masonry=lerp(float3(.52,.77,.93),float3(.78,.84,.87),night);
                        rgb=lerp(rgb,masonry*lerp(.45,1,wallEdge),walls);
                        alpha=lerp(alpha,(.08+.82*wallEdge)*sig*_Vision.y,walls);
                        rgb=saturate((rgb-.4)*(1+_Optics.x)+.4);
                        float2 viewport=float2(uv.x,lerp(uv.y,1-uv.y,_Landing.z));
                        float2 offset=(viewport-_Landing.xy)*float2(_Landing.w,1);
                        alpha*=1-_Tone.x*(1-smoothstep(.09,.38,length(offset)))*.88;
                        // Blend terrain underneath any outer unit halo
                        outRgb=lerp(rgb,outRgb,outA);
                        outA=saturate(outA+alpha*(1-outA));
                    }
                }

                // --- Optional subtle night-vision grain & diegetic mode-switch scanline sweep ---
                if (_Fx.x>.001 && night>.05 && outA>.01)
                {
                    float g=(hash12(floor(uv*_Relief_TexelSize.zw)+_Fx.y)-.5)*_Fx.x*night;
                    outRgb=saturate(outRgb+g);
                }
                if (_Fx.w>.001 && _Fx.w<.999)
                {
                    float y=lerp(uv.y,1-uv.y,_Landing.z);
                    float band=exp(-abs(y-(1-_Fx.w))*55)*sig;
                    float3 sweepCol=lerp(_Argus.rgb,float3(.9,.96,1),night);
                    outRgb=lerp(outRgb,sweepCol,saturate(band*.75));
                    outA=saturate(outA+band*.32);
                }
                float2 vp=float2(uv.x,lerp(uv.y,1-uv.y,_Landing.z));
                addTacticalOverlay(vp,c,sig,outRgb,outA);

                if (_Palette.y>.001 && _Palette.z>.5 && _DepthStep.z<.5)
                {
                    float2 sUv=float2(uv.x,lerp(uv.y,1-uv.y,_Palette.w));
                    float3 sc=sharpenSample(_SceneColor,sUv,_SceneColor_TexelSize.xy,_VisorOpt.x);
                    float4 cue=float4(0,0,0,.5);
                    if (_Palette.x>.5 && _Palette.x<5.5) cue=thermalCues(_SceneColor,sUv,_SceneColor_TexelSize.xy,uv,c);
                    float3 effect=_Palette.x>.5
                        ? gradeOptics(sc,c,reliefEdgeDetail(uv,c),_Palette.x,cue)
                        : nightColour(sc);
                    float3 graded=lerp(sc,effect,_Palette.y*sig);
                    float3 finalRgb=lerp(graded,outRgb,outA);
                    return float4(finalRgb*coverage,coverage);
                }
                outA*=coverage;
                return float4(outRgb*outA,outA);
            }
            ENDCG
        }
        Pass
        {
            Name "D19 aperture"
            Cull Off ZWrite Off ZTest Always Blend One OneMinusSrcAlpha ColorMask RGB
            CGPROGRAM
            #pragma target 3.5
            #pragma vertex screenVert
            #pragma fragment aperture
            float4 aperture(Screen i):SV_Target
            {
                float2 uv=i.uv;
                float2 px=abs(_Window_TexelSize.xy)*1.5;
                float4 centre=tex2D(_Window,uv);
                float w=centre.r;
                if (w<.001 || cone(uv)<=0) return 0;
                bool isGhost=w>.25 && w<.75;
                // Keep only the outer cockpit silhouette outline (and solid MFD borders).
                // For Ghost MFDs (w ~ 0.5), treat any w > 0.25 as inside the aperture so there is no heavy double border.
                float s0=step(.25,tex2D(_Window,uv+px).r);
                float s1=step(.25,tex2D(_Window,uv-px).r);
                float s2=step(.25,tex2D(_Window,uv+float2(px.x,-px.y)).r);
                float s3=step(.25,tex2D(_Window,uv+float2(-px.x,px.y)).r);
                float s4=step(.25,tex2D(_Window,uv+float2(px.x,0)).r);
                float s5=step(.25,tex2D(_Window,uv-float2(px.x,0)).r);
                float s6=step(.25,tex2D(_Window,uv+float2(0,px.y)).r);
                float s7=step(.25,tex2D(_Window,uv-float2(0,px.y)).r);
                float bound=min(min(min(s0,s1),min(s2,s3)),min(min(s4,s5),min(s6,s7)));
                float alpha=(isGhost ? 1 : w)*cone(uv)*signal(uv)*_Aperture.z;
                float2 src=float2(uv.x,lerp(uv.y,1-uv.y,_Lens.z));
                if (_Crop.x>0) src=(src-.5)/_Crop.xy+.5;
                float3 scene=sharpenSample(_Outside,src,_Outside_TexelSize.xy,_VisorOpt.x);
                float4 rel=tex2D(_Relief,uv);
                // The exterior copy precedes post-processing. Bring it into the same
                // monochrome, thermal or daylight-NV range as the visor without changing solid cockpit screens.
                if (_Palette.x>.5 && _Palette.y>.001)
                {
                    float edgeDet=reliefEdgeDetail(uv,rel);
                    float4 cue=float4(0,0,0,.5);
                    if (_Palette.x<5.5) cue=thermalCues(_Outside,src,_Outside_TexelSize.xy,uv,rel);
                    scene=lerp(scene,gradeOptics(scene,rel,edgeDet,_Palette.x,cue),_Palette.y);
                }
                else
                {
                    scene=lerp(scene,nightColour(scene),_Vision.x);
                }
                // Project SAM threat mask, EODAS missile launch rings & synthetic carrier deck through the plane too.
                float2 vp=float2(uv.x,lerp(uv.y,1-uv.y,_Landing.z));
                float ovA=0; float3 ovRgb=scene;
                addTacticalOverlay(vp,rel,signal(uv),ovRgb,ovA);
                scene=lerp(scene,ovRgb,ovA);
                // Ghost MFD mode: float glowing MFD symbology cleanly over the see-through world (black background transparent).
                if (isGhost && _VisorOpt.y>.5)
                {
                    float2 cUv=float2(uv.x,lerp(uv.y,1-uv.y,_VisorOpt.z));
                    float3 mfd=tex2D(_CabinColor,cUv).rgb;
                    float sym=saturate(max(mfd.r,max(mfd.g,mfd.b))*1.45-.08);
                    scene*=lerp(1,.62,sym);
                    scene=lerp(scene,saturate(mfd*1.18),saturate(sym*.92));
                }
                float3 edge=outlineColour(scene,_Palette.x,_Vision.x);
                scene=lerp(scene,edge,(1-bound)*_Aperture.w);
                alpha*=lerp(.85,1,bound);
                return float4(scene*alpha,alpha);
            }
            ENDCG
        }
        Pass
        {
            Name "Conservative depth"
            ZWrite On ZTest Always ColorMask 0 Cull Off
            CGPROGRAM
            #pragma target 3.5
            #pragma vertex screenVert
            #pragma fragment depthSeed
            UNITY_DECLARE_DEPTH_TEXTURE(_CameraDepthTexture);
            float depthSeed(Screen i):SV_Depth
            {
                // Seed hardware occlusion with the farthest of four corners.
                float2 p=_DepthStep.xy;
                float a=SAMPLE_DEPTH_TEXTURE(_CameraDepthTexture,i.uv+p);
                float b=SAMPLE_DEPTH_TEXTURE(_CameraDepthTexture,i.uv-p);
                float c=SAMPLE_DEPTH_TEXTURE(_CameraDepthTexture,i.uv+float2(p.x,-p.y));
                float d=SAMPLE_DEPTH_TEXTURE(_CameraDepthTexture,i.uv+float2(-p.x,p.y));
                #if defined(UNITY_REVERSED_Z)
                    return max(0,min(min(a,b),min(c,d))*.99-.000001);
                #else
                    return min(1,1-(1-max(max(a,b),max(c,d)))*.99+.000001);
                #endif
            }
            ENDCG
        }
    }
    Fallback Off
}
