// Huntsmen helmet display contrast rim (ArgusHmdLook.cs). Drawn into the camera colour just before the game's HUDUnifiedGlow composite.
// Reads the game's HUD image (HUD_UnifiedCore_RT, alpha = symbol coverage) and dims the scene in a soft band around and under every
// symbol: dst * (1 - a). On a bright background this is a dark rim that keeps symbols legible; on a dark one it changes nothing visible.
// The fullscreen triangle and UVs follow the game's composite (no flip), so the rim lines up with what the composite draws next.
Shader "Hidden/Huntsmen/HmdRim"
{
    Properties { _MainTex ("HUD image", 2D) = "black" {} }
    SubShader
    {
        Tags { "RenderType"="Transparent" "Queue"="Transparent" }
        Pass
        {
            Name "Rim"
            ZTest Always ZWrite Off Cull Off
            Blend Zero OneMinusSrcAlpha
            CGPROGRAM
            #pragma target 3.5
            #pragma vertex vert
            #pragma fragment frag
            #include "UnityCG.cginc"
            sampler2D _MainTex;
            float4 _RimParams;      // texel x, texel y, rim radius in pixels, darkness
            struct Frag { float4 pos : SV_POSITION; float2 uv : TEXCOORD0; };
            Frag vert(uint id : SV_VertexID)
            {
                Frag o;
                float2 uv = float2((id << 1) & 2, id & 2);
                o.pos = float4(uv * 2 - 1, 0, 1);
                o.uv = uv;
                return o;
            }
            float cover(float2 uv)
            {
                float4 c = tex2Dlod(_MainTex, float4(uv, 0, 0));
                return saturate(max(c.a, max(c.r, max(c.g, c.b))));
            }
            float4 frag(Frag i) : SV_Target
            {
                float2 px = _RimParams.xy * _RimParams.z;
                float inner = cover(i.uv);
                float outer = 0;
                // Two rings of eight: the inner ring holds the rim solid next to a stroke, the outer ring fades it out.
                [unroll] for (int k = 0; k < 8; k++)
                {
                    float a = k * 0.785398;
                    float2 d = float2(cos(a), sin(a));
                    inner = max(inner, cover(i.uv + d * px * .5));
                    outer += cover(i.uv + d * px);
                }
                float rim = saturate(max(inner, outer * .25));
                return float4(0, 0, 0, rim * _RimParams.w);
            }
            ENDCG
        }
    }
    Fallback Off
}
