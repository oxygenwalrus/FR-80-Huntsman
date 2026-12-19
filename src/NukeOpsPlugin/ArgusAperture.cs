using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

namespace NukeOps.NX
{
    // Keep the player's materials, NVG selection and scene exposure untouched.
    internal sealed class ArgusAperture
    {
        readonly Dictionary<Material,Material> shell = new Dictionary<Material,Material>();
        readonly Dictionary<Material,Material> exterior = new Dictionary<Material,Material>();
        Volume grade;
        Bloom bloom;
        float adaptedExposure;
        bool exposureReady;
        VolumeProfile profile;
        ColorAdjustments colour;
        LiftGammaGain tones;
        float opacity, nightWeight;

        internal static float Opening(Vector3 gaze)
        {
            // Aircraft-local elevation only. Yawing across the canopy never opens the floor.
            return Mathf.SmoothStep(0,1,Mathf.InverseLerp(.08f,.53f,-gaze.y));
        }

        internal void Update(float opening,float minimum,float night)
        {
            opacity = Mathf.Lerp(1,minimum,opening);
            nightWeight = night;
            if (night <= 0) { exposureReady=false; End(); return; }
            var level = NetworkSceneSingleton<LevelInfo>.i;
            if (level == null || level.PostProcessing == null) { nightWeight=0; return; }
            if (grade == null)
            {
                var go = new GameObject("Huntsmen night grade") { hideFlags=HideFlags.HideAndDontSave };
                go.layer = level.PostProcessing.gameObject.layer;
                profile = ScriptableObject.CreateInstance<VolumeProfile>();
                colour = profile.Add<ColorAdjustments>();
                // Neutral luminance preserves the game's lighting. Raise the midtones in
                // darkness without lifting black or multiplying the brightest highlights.
                colour.saturation.Override(-100);
                colour.colorFilter.Override(Color.white);
                colour.contrast.Override(14);
                bloom=profile.Add<Bloom>();
                bloom.threshold.Override(1.35f);
                bloom.intensity.Override(.08f);
                tones = profile.Add<LiftGammaGain>();
                grade = go.AddComponent<Volume>();
                grade.weight=0;
                grade.sharedProfile=profile;
                grade.isGlobal=true;
                grade.priority=level.PostProcessing.priority+100;
            }
            // Let native NVG own gain when it has already taken over the scene.
            colour.postExposure.overrideState=level.PostProcessing.enabled;
            float darkness=Mathf.InverseLerp(.4f,.01f,level.GetAmbientLight());
            float wanted=Mathf.Lerp(-.55f,2.8f,darkness)+Mathf.Log(ArgusVisor.NightGain,2);
            adaptedExposure=exposureReady ? Mathf.Lerp(adaptedExposure,wanted,1-Mathf.Exp(-Time.unscaledDeltaTime*2)) : wanted;
            exposureReady=true;
            colour.postExposure.value=adaptedExposure;
            bool falseColour=ArgusVisor.IsFalseColour;
            colour.saturation.value=ArgusVisor.IsDaylight ? 12f : (falseColour ? 0f : -100f);
            colour.colorFilter.value=falseColour ? Color.white : ArgusVisor.Phosphor;
            tones.gamma.overrideState=level.PostProcessing.enabled;
            tones.gamma.value=new Vector4(1,1,1,.14f*darkness);
        }

        internal void Begin() { if (grade != null) grade.weight=nightWeight; }
        internal void End() { if (grade != null) grade.weight=0; }

        internal static void Transparent(Material m)
        {
            m.SetFloat("_Surface",1);
            m.SetFloat("_SrcBlend",(int)BlendMode.SrcAlpha);
            m.SetFloat("_DstBlend",(int)BlendMode.OneMinusSrcAlpha);
            m.SetFloat("_ZWrite",0);
            m.SetOverrideTag("RenderType","Transparent");
            m.EnableKeyword("_SURFACE_TYPE_TRANSPARENT");
            m.DisableKeyword("_ALPHAPREMULTIPLY_ON");
            m.DisableKeyword("_ALPHATEST_ON");
            m.SetShaderPassEnabled("DepthOnly",false);
            m.SetShaderPassEnabled("DepthNormals",false);
            m.SetShaderPassEnabled("ShadowCaster",false);
            m.renderQueue=(int)RenderQueue.Transparent;
        }

        internal Material Fade(Material source,bool interior)
        {
            if (source == null || source.renderQueue >= 3000 || !source.HasProperty("_BaseColor")
                || !source.HasProperty("_Surface") || !source.HasProperty("_SrcBlend")) return source;
            var copies = interior ? shell : exterior;
            if (!copies.TryGetValue(source,out var m))
            {
                m = new Material(source) { hideFlags=HideFlags.HideAndDontSave };
                Transparent(m);
                copies.Add(source,m);
            }
            Color tint=source.GetColor("_BaseColor");
            // D19 has one shell mesh including the bezels. Retain the atlas and a visible sill.
            tint.a *= interior ? Mathf.Lerp(.35f,1,opacity) : opacity;
            m.SetColor("_BaseColor",tint);
            return m;
        }

        internal void Dispose()
        {
            End();
            foreach (var m in shell.Values) Object.Destroy(m);
            foreach (var m in exterior.Values) Object.Destroy(m);
            shell.Clear(); exterior.Clear();
            if (grade != null) Object.Destroy(grade.gameObject);
            if (colour != null) Object.Destroy(colour);
            if (bloom != null) Object.Destroy(bloom);
            if (tones != null) Object.Destroy(tones);
            if (profile != null) Object.Destroy(profile);
        }
    }
}
