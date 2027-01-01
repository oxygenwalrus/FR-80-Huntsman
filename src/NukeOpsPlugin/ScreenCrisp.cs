using System;
using System.Collections.Generic;
using System.Globalization;
using UnityEngine;
using UnityEngine.UI;

namespace NukeOps.NX
{
    // Sharper cockpit-screen text (director, r12a: "the text on the cockpit displays is a little fuzzy can we make it crisp and clear as well").
    // Cause (measured on 0.4.41, tools/nxs/screens_sharp.py): every screen samples the game's TacScreenRenderer, 1024 x 512, no mip maps, bilinear, into which the
    // canvas is drawn at one texel per layout unit, so a 10-12 px label is rasterised as 10-12 px glyphs (Barlow-Medium, smooth, unhinted; 180 of 244 labels
    // synthetic bold); the glass then shows one texel over 1.1 screen px (main display) to 2.0 px (threat strip) on a 1080 p screen at the default 50 deg FOV,
    // magnified bilinearly, and shimmers when minified (no mip maps).
    // Fix: this aircraft's tac camera draws into its own render texture <supersample> times the vanilla size, with mip maps and trilinear + anisotropic filtering; the
    // canvas scale factor is multiplied by the same number (layout units unchanged, glyphs rasterised <supersample> times larger) and each screen glass that showed the
    // vanilla texture gets the new one through a per-renderer property block (the shared vanilla material and texture are not touched, so a vanilla aircraft flown
    // afterwards is unchanged). Every value comes from Canvas/NxHuntsmen/Params (written by the builder from Data/nx_screens_<aircraft>.json); no parameters = nothing done.
    // If no glass shows the vanilla texture, nothing is changed (a screen must never go black because of this).
    public sealed class ScreenCrisp : MonoBehaviour
    {
        static readonly int EmissionMapId = Shader.PropertyToID("_EmissionMap");
        RenderTexture rt, vanilla;
        Camera cam;
        CanvasScaler scaler;
        Canvas canvas;
        float oldScale;
        readonly List<(Renderer r, int slot)> glass = new List<(Renderer, int)>();
        MaterialPropertyBlock block;

        // Canvas/<own>/Params/<key>=<value> -> key, value
        internal static Dictionary<string, string> ReadParams(Transform own)
        {
            var d = new Dictionary<string, string>();
            var p = own != null ? own.Find("Params") : null;
            if (p == null) return d;
            foreach (Transform c in p)
            {
                int i = c.name.IndexOf('=');
                if (i > 0) d[c.name.Substring(0, i)] = c.name.Substring(i + 1);
            }
            return d;
        }

        internal static bool TryF(Dictionary<string, string> p, string key, out float v)
        {
            v = 0f;
            return p.TryGetValue(key, out var s) && float.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out v);
        }

        internal static void Attach(Component tacScreen, Transform own, Component aircraft)
        {
            try
            {
                if (tacScreen == null || tacScreen.GetComponent<ScreenCrisp>() != null) return;
                if (own != null && own.name == "NxHuntsmen" && aircraft is Aircraft pilotAircraft
#if NXF_ARGUS
                    && Plugin.StartupChecks != null && Plugin.StartupChecks.Value && !Modes.Vanilla
#endif
                    )
                    HuntsmenStartup.Attach(own, pilotAircraft);
#if NXF_ARGUS
                if (own != null && own.name == "NxHuntsmen" && aircraft is Aircraft helmetOwner && !Modes.Vanilla) HudBoot.Attach(helmetOwner);
#endif
                var p = ReadParams(own);
                if (!TryF(p, "render.supersample", out var ssF)) return;                    // no render parameters: vanilla rendering
                TryF(p, "render.mipmaps", out var mipF); TryF(p, "render.aniso", out var aniso); TryF(p, "render.mip_bias", out var bias); TryF(p, "render.msaa", out var msaa);
                float ss = Mathf.RoundToInt(ssF);
                if (HuntsmanGraphics.Light) ss = Mathf.Min(ss, 1.5f);
                bool mips = mipF != 0f;
                Camera cam = null;
                foreach (var c in tacScreen.GetComponentsInChildren<Camera>(true)) if (c.targetTexture != null) { cam = c; break; }
                if (cam == null) { Plugin.Log.LogWarning("Screen crisp: the tac screen has no camera with a target texture; vanilla rendering"); return; }
                ScreenPace.Attach(tacScreen, cam);
                var vanilla = cam.targetTexture;
                var glass = new List<(Renderer, int)>();
                var seen = new HashSet<Renderer>();
                var roots = new List<Transform> { tacScreen.transform.root };
                if (aircraft != null) roots.Add(aircraft.transform);
                foreach (var root in roots)
                    foreach (var r in root.GetComponentsInChildren<Renderer>(true))
                    {
                        if (r == null || !seen.Add(r)) continue;
                        var mats = r.sharedMaterials;
                        for (int i = 0; i < mats.Length; i++)
                            if (mats[i] != null && mats[i].HasProperty(EmissionMapId) && mats[i].GetTexture(EmissionMapId) == vanilla) glass.Add((r, i));
                    }
                if (glass.Count == 0) { Plugin.Log.LogWarning("Screen crisp: no screen glass shows the tac-screen texture; vanilla rendering"); return; }
                // Keep the offscreen target inside the main camera allocation on Unity 6.
                // Larger buffers corrupt the volumetric cloud pass at low resolutions.
                if (NxOwn.Key == "huntsmen" && Application.unityVersion.StartsWith("6000.",StringComparison.Ordinal))
                {
                    float fit = Mathf.Min((float)Screen.width / vanilla.width,(float)Screen.height / vanilla.height);
                    ss = Mathf.Min(ss,Mathf.Floor(fit*4f)*.25f);
                    if (ss <= 1f) return;
                }
                var desc = vanilla.descriptor;
                desc.width = Mathf.RoundToInt(vanilla.width * ss); desc.height = Mathf.RoundToInt(vanilla.height * ss);
                desc.useMipMap = mips; desc.autoGenerateMips = mips;
                if (msaa >= 1f) desc.msaaSamples = Mathf.RoundToInt(msaa);
                var rt = new RenderTexture(desc)
                {
                    name = vanilla.name + "_x" + ss,
                    filterMode = mips ? FilterMode.Trilinear : FilterMode.Bilinear,
                    anisoLevel = Mathf.RoundToInt(aniso),
                    mipMapBias = bias,
                    wrapMode = TextureWrapMode.Clamp,
                };
                if (!rt.Create()) { Plugin.Log.LogWarning("Screen crisp: render texture " + desc.width + " x " + desc.height + " could not be created; vanilla rendering"); Destroy(rt); return; }
                var s = tacScreen.gameObject.AddComponent<ScreenCrisp>();
                s.rt = rt; s.vanilla = vanilla; s.cam = cam; s.block = new MaterialPropertyBlock();
                s.glass.AddRange(glass);
                s.canvas = cam.GetComponentInParent<Canvas>() ?? tacScreen.GetComponentInChildren<Canvas>(true);
                foreach (var cv in tacScreen.GetComponentsInChildren<Canvas>(true)) if (cv.worldCamera == cam) { s.canvas = cv; break; }   // the canvas this camera draws
                s.scaler = s.canvas != null ? s.canvas.GetComponent<CanvasScaler>() : null;
                if (s.scaler != null && s.scaler.uiScaleMode != CanvasScaler.ScaleMode.ConstantPixelSize) { Plugin.Log.LogWarning("Screen crisp: canvas scaler is not constant pixel size; vanilla rendering"); s.rt = null; rt.Release(); Destroy(rt); Destroy(s); return; }
                // the camera is switched LAST, so an exception before it leaves every screen on the vanilla texture (the catch below restores the rest)
                try
                {
                    if (s.scaler != null) { s.oldScale = s.scaler.scaleFactor; s.scaler.scaleFactor = s.oldScale * ss; }
                    else if (s.canvas != null) { s.oldScale = s.canvas.scaleFactor; s.canvas.scaleFactor = s.oldScale * ss; }
                    foreach (var (r, i) in s.glass) { r.GetPropertyBlock(s.block, i); s.block.SetTexture(EmissionMapId, rt); r.SetPropertyBlock(s.block, i); }
                    cam.targetTexture = rt;
                }
                catch (Exception) { Destroy(s); throw; }                 // OnDestroy puts back camera, scale and glass
                Plugin.Log.LogInfo($"Screen crisp: tac screen drawn at {desc.width} x {desc.height} (x{ss} of {vanilla.width} x {vanilla.height}), mip maps {mips}, aniso {rt.anisoLevel}, bias {bias}; {glass.Count} screen glass slot(s)");
            }
            catch (Exception e) { Plugin.Log.LogError("Screen crisp failed (vanilla rendering kept): " + e.Message); }
        }

        void OnDestroy()
        {
            try
            {
                if (cam != null && cam.targetTexture == rt) cam.targetTexture = vanilla;
                if (scaler != null) scaler.scaleFactor = oldScale; else if (canvas != null) canvas.scaleFactor = oldScale;
                if (block != null)
                    foreach (var (r, i) in glass) { if (r == null) continue; r.GetPropertyBlock(block, i); block.SetTexture(EmissionMapId, vanilla); r.SetPropertyBlock(block, i); }
            }
            catch (Exception e) { Quiet.Note("Screen crisp: putting the stock screen back", e); }
            if (rt != null) { rt.Release(); Destroy(rt); }
        }
    }
}
