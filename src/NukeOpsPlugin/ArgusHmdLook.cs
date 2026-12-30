using System;
using System.Collections.Generic;
using BepInEx.Configuration;
using HarmonyLib;
using NuclearOption.PhysicalHUD;
using NuclearOption.PhysicalHUD.Rendering;
using TMPro;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;
using UnityEngine.Rendering.Universal;
using UnityEngine.UI;

namespace NukeOps.NX
{
    // Huntsman helmet display look (director 2026-12-19: "the hmd icons look too solid and not like projections. Its also hard to make
    // out icons"). Game 0.35 physical HUD: every symbol is drawn into HUD_UnifiedCore_RT with alpha = coverage, and HUDUnifiedGlow lays
    // that image over the scene with _CoreOcclusion 1 (PhysicalHUDRoot.WriteCompositeProperties), so the world behind a stroke is
    // replaced by flat colour, plus an additive blurred glow that cannot show on white sky.
    // While the player's own Huntsman flies, and only then:
    //  1. the composite lets part of the world through each stroke and lifts core and glow, so symbols read as projected light;
    //  2. just before the game's composite, a soft dark rim is drawn from the HUD image (HmdRim.shader in the DAS bundle). It dims the
    //     background around and under symbols, which shows on bright sky, cloud and white-hot imagery and is invisible on a dark one;
    //  3. ARGUS cues on the screen canvas get the same idea: a soft dark outline on their text and a faint dark edge on their strokes.
    // Nothing of the game's HUD objects or renderers is changed; leaving the Huntsman (or the switch off) is the game's own look again.
    internal static class ArgusHmdLook
    {
        const string Section = "Huntsmen Pilot";
        static ConfigEntry<bool> on;
        static ConfigEntry<float> seeThrough, glow, rim, thermalSee, thermalGlow, thermalDetail;
        static readonly int ThermalId = Shader.PropertyToID("_HuntsmenThermal");
        static Material rimMat;
        static bool failed, told;
        static int frame = -1;
        static bool activeNow;
        static readonly MaterialPropertyBlock block = new MaterialPropertyBlock();
        static readonly int MainTex = Shader.PropertyToID("_MainTex"), RimParams = Shader.PropertyToID("_RimParams"),
            GlowId = Shader.PropertyToID("_GlowIntensity"), CoreId = Shader.PropertyToID("_CoreIntensity"),
            OcclusionId = Shader.PropertyToID("_CoreOcclusion"), OutlineWidth = Shader.PropertyToID("_OutlineWidth"),
            OutlineSoftness = Shader.PropertyToID("_OutlineSoftness"), OutlineColor = Shader.PropertyToID("_OutlineColor"), FaceDilate = Shader.PropertyToID("_FaceDilate");
        static readonly Dictionary<Material, float> faces = new Dictionary<Material, float>();
        static readonly Dictionary<int, Material> textClones = new Dictionary<int, Material>();
        static readonly List<Shadow> strokes = new List<Shadow>();
        static readonly Dictionary<Material, Material> sources = new Dictionary<Material, Material>();      // clone -> the game's own
        static Shader plain;

        sealed class RimData { public Material material; public MaterialPropertyBlock block; }

        internal static void Apply(Harmony harmony, ConfigFile config)
        {
            on = config.Bind(Section, "HMD projection look", true,
                "Draw the helmet display as projected light: symbols let some of the world through, glow more, and get a soft dark rim that "
                + "only shows against bright sky, cloud or white-hot imagery. Off is the game's own look. Huntsman only.");
            seeThrough = config.Bind(Section, "HMD see-through", .4f, new ConfigDescription(
                "Share of the outside world that shows through a symbol's stroke. 0 is the game's solid look.", new AcceptableValueRange<float>(0f, .8f)));
            glow = config.Bind(Section, "HMD glow", 1.35f, new ConfigDescription(
                "Glow around helmet display symbols, as a multiple of the game's glow.", new AcceptableValueRange<float>(.5f, 2.5f)));
            rim = config.Bind(Section, "HMD contrast rim", .75f, new ConfigDescription(
                "Darkness of the soft rim around symbols on bright backgrounds. 0 turns it off.", new AcceptableValueRange<float>(0f, 1f)));
            // Visor thermal / false-colour modes (D19 shader reads the global _HuntsmenThermal; zero is the old picture).
            thermalSee = config.Bind(Section, "Thermal see-through cloud", .8f, new ConfigDescription(
                "Thermal and false-colour visor modes: ground under cloud or haze is drawn from the terrain the visor knows (height, slopes, "
                + "ridges, coast) instead of a flat warm sheet. Tracked units stay hot through cloud; untracked ones are never shown through it.",
                new AcceptableValueRange<float>(0f, 1f)));
            thermalGlow = config.Bind(Section, "Thermal target glow", .8f, new ConfigDescription(
                "Thermal and false-colour visor modes: hot halo around tracked units so small or distant vehicles still stand out.",
                new AcceptableValueRange<float>(0f, 1f)));
            thermalDetail = config.Bind(Section, "Thermal detail", .8f, new ConfigDescription(
                "Thermal and false-colour visor modes: things that stand out from their surroundings in clear air (vehicles, buildings) "
                + "run warmer.", new AcceptableValueRange<float>(0f, 1f)));
            thermalSee.SettingChanged += (_, __) => Thermal();
            thermalGlow.SettingChanged += (_, __) => Thermal();
            thermalDetail.SettingChanged += (_, __) => Thermal();
            Thermal();
            on.SettingChanged += (_, __) => Refresh();
            rim.SettingChanged += (_, __) => Refresh();

            harmony.Patch(AccessTools.Method(typeof(PhysicalHUDRoot), nameof(PhysicalHUDRoot.WriteCompositeProperties)),
                postfix: new HarmonyMethod(typeof(ArgusHmdLook), nameof(Composite)));
            var pass = AccessTools.Inner(typeof(HUDUnifiedGlowFeature), "HUDUnifiedGlowPass");
            harmony.Patch(AccessTools.Method(pass, "RecordRenderGraph"), prefix: new HarmonyMethod(typeof(ArgusHmdLook), nameof(BeforeComposite)));
            Plugin.Log.LogInfo("Huntsman HMD look: composite and rim hooks installed");
        }

        // The player's own Huntsman is the aircraft on the HUD (checked once per frame).
        static bool Active
        {
            get
            {
                if (on == null || !on.Value || Modes.Vanilla || failed) return false;
                if (frame == Time.frameCount) return activeNow;
                frame = Time.frameCount;
                var combat = SceneSingleton<CombatHUD>.i;
                var ac = combat != null ? combat.aircraft : null;
                activeNow = ac != null && GameManager.IsLocalAircraft(ac) && NxOwn.Is(ac);
                return activeNow;
            }
        }

        static void Composite(MaterialPropertyBlock mpb)
        {
            if (mpb == null || !Active) return;
            float through = Mathf.Clamp(seeThrough.Value, 0f, .8f);
            mpb.SetFloat(OcclusionId, 1f - through);
            // Light lost to the see-through is given back to the stroke so a symbol keeps its brightness on a dark background.
            mpb.SetFloat(CoreId, mpb.GetFloat(CoreId) * (1f + .5f * through));
            mpb.SetFloat(GlowId, mpb.GetFloat(GlowId) * Mathf.Clamp(glow.Value, .5f, 2.5f));
        }

        // Runs as the game records its HUD composite: our rim pass goes into the same graph first, on the same camera and conditions.
        static void BeforeComposite(RenderGraph renderGraph, ContextContainer frameContext)
        {
            if (!Active || rim.Value <= .001f) return;
            try
            {
                var cam = frameContext.Get<UniversalCameraData>();
                if (cam.cameraType != CameraType.Game || !cam.resolveFinalTarget || cam.camera.targetTexture != null) return;
                var root = SceneSingleton<PhysicalHUDRoot>.i;
                if (root == null || !root.gameObject.activeInHierarchy || root.HUDRenderTexture == null || root.HUDOverlayCamera == null
                    || !root.HUDOverlayCamera.enabled || cam.camera == root.HUDOverlayCamera) return;
                if (!Material()) return;
                var hud = root.HUDRenderTexture;
                var res = frameContext.Get<UniversalResourceData>();
                block.SetTexture(MainTex, hud);
                float px = Mathf.Max(1.8f, 3.6f * hud.height / 1080f);
                block.SetVector(RimParams, new Vector4(1f / hud.width, 1f / hud.height, px, Mathf.Min(.9f, Mathf.Clamp01(rim.Value) * 1.15f)));
                using (var builder = renderGraph.AddRasterRenderPass<RimData>("FR80 HMD contrast rim", out var data))
                {
                    data.material = rimMat;
                    data.block = block;
                    builder.SetRenderAttachment(res.activeColorTexture, 0, AccessFlags.ReadWrite);
                    builder.AllowPassCulling(false);
                    builder.SetRenderFunc((RimData d, RasterGraphContext ctx) =>
                        ctx.cmd.DrawProcedural(Matrix4x4.identity, d.material, 0, MeshTopology.Triangles, 3, 1, d.block));
                }
                if (!told) { told = true; Plugin.Log.LogInfo($"Huntsman HMD rim: {hud.width}x{hud.height}, {px:0.0} px"); }
            }
            catch (Exception e) { Fail(e); }
        }

        static void Thermal() => Shader.SetGlobalVector(ThermalId, new Vector4(Mathf.Clamp01(thermalSee.Value),
            Mathf.Clamp01(thermalGlow.Value), Mathf.Clamp01(thermalDetail.Value), 0f));

        static bool Material()
        {
            if (rimMat != null) return true;
            Shader shader = null;
            try
            {
                // The rim shader travels in the D19 shader bundle (DasAssets/huntsmen.das); the bundle is unloaded again at once.
                using var stream = typeof(ArgusHmdLook).Assembly.GetManifestResourceStream("Huntsmen.DAS.shaders");
                if (stream != null)
                {
                    using var buffer = new System.IO.MemoryStream();
                    stream.CopyTo(buffer);
                    var bundle = AssetBundle.LoadFromMemory(buffer.ToArray());
                    if (bundle != null)
                        try { shader = bundle.LoadAsset<Shader>("Assets/HmdRim.shader"); }
                        finally { bundle.Unload(false); }
                }
            }
            catch (Exception e) { Fail(e); return false; }
            if (shader == null || !shader.isSupported) { Fail(new NotSupportedException("HMD rim shader")); return false; }
            rimMat = new Material(shader) { hideFlags = HideFlags.HideAndDontSave };
            return true;
        }

        static void Fail(Exception e)
        {
            if (failed) return;
            failed = true;
            Plugin.Log.LogWarning("Huntsman HMD look off (the game's own HUD look stays): " + e);
        }

        // ---------------------------------------------------------------------------------------- ARGUS cues on the screen canvas
        // A clone per game text material (never the game's shared one) with a soft black outline; the outline fades with the switch.
        internal static Material TextMaterial(Material source)
        {
            if (source == null || on == null || !source.HasProperty(OutlineWidth) || !source.HasProperty(OutlineColor)) return source;
            int key = source.GetInstanceID();
            if (!textClones.TryGetValue(key, out var clone) || clone == null)
            {
                clone = new Material(source) { name = source.name + " (Huntsman HMD)", hideFlags = HideFlags.HideAndDontSave };
                textClones[key] = clone;
                sources[clone] = source;
                Style(clone);
            }
            return clone;
        }

        // Strokes (gates, brackets, chevrons): a faint dark edge, alpha-blended like the stroke itself.
        internal static void Stroke(Graphic graphic)
        {
            if (graphic == null || on == null) return;
            var edge = graphic.gameObject.AddComponent<Outline>();
            edge.useGraphicAlpha = true;
            strokes.Add(edge);
            Style(edge);
        }

        static float RimOn => on != null && on.Value && !Modes.Vanilla && !failed ? Mathf.Clamp01(rim.Value) : 0f;

        static void Style(Material m)
        {
            if (!sources.TryGetValue(m, out var from) || from == null) return;
            m.shader = from.shader; m.CopyPropertiesFromMaterial(from);
            float r = RimOn;
            if (r <= 0f) return;
            if (plain == null) plain = Shader.Find("TextMeshPro/Distance Field");
            if (plain == null) { Plugin.Log.LogWarning("Huntsman HMD words stay as the game draws them: no plain text shader"); return; }
            m.shader = plain;                                 // the game's additive words vanish on white cloud, and so does any dark edge they are given
            m.SetFloat(FaceDilate, .32f);
            m.SetFloat(OutlineWidth, .22f);
            if (m.HasProperty(OutlineSoftness)) m.SetFloat(OutlineSoftness, .1f);
            m.SetColor(OutlineColor, new Color(0f, 0f, 0f, .95f));
            m.EnableKeyword("UNDERLAY_ON");
            m.SetColor("_UnderlayColor", new Color(0f, 0f, 0f, .85f));
            m.SetFloat("_UnderlayOffsetX", 0f); m.SetFloat("_UnderlayOffsetY", 0f);
            m.SetFloat("_UnderlayDilate", .9f); m.SetFloat("_UnderlaySoftness", .4f);
        }

        static void Style(Shadow edge)
        {
            float r = RimOn;
            edge.enabled = r > 0f;
            edge.effectColor = new Color(0f, 0f, 0f, .4f * r);
            edge.effectDistance = new Vector2(1.1f, -1.1f);
        }

        static void Refresh()
        {
            foreach (var m in textClones.Values) if (m != null) Style(m);
            strokes.RemoveAll(s => s == null);
            foreach (var s in strokes) Style(s);
        }
    }
}
