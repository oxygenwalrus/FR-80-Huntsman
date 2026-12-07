using System;
using System.Reflection;
using HarmonyLib;
using UnityEngine;

namespace NukeOps.NX
{
    // Afterburner flame length follows the afterburner amount. The vanilla JetNozzle only sets _Brightness / _Temperature from the amount
    // and writes the flame's local scale (1, 1, 1 + 5 % Perlin flicker) each time it runs; so the shock-diamond plume would always have
    // its full length once lit. This scales the flame along its length axis from MinLength (just lit) to 1 (full afterburner), on top of
    // the flicker. The amount is read back from the flame material (_Brightness / flameBrightness), so there is no reflection per frame and
    // no allocation. Only an aircraft that has NX_Afterburner_L / _R under it gets the component; every lookup is null-safe.
    //
    // Huntsmen slot nozzles (an aircraft whose engines also carry NX_AfterburnerLight_L / _R, built by NukeOpsProductionPass.ApplyLight): the same
    // component also drives the stages the game does not draw by itself, per engine, from the JetNozzle's afterburner amount and thrust ratio and
    // the Turbojet's state (a few boxed field reads per engine per frame):
    //   dry power   (thrust ratio above DryStart, no afterburner): the flame is switched on short and faint, the nozzle glow lit at its dry share,
    //               the point light at its dry share;
    //   light-up    the flame grows from MinLength to full with the afterburner amount (as for NX), glow, flame and light follow the amount;
    //   full        the point light at its full intensity with the flame's flicker;
    //   depth fade  the vanilla Afterburner shader multiplies the flame's alpha by saturate(depth behind / _FadeDepth) (5 m on the vanilla material): a thin
    //               flame lying 0.1-0.4 m over the deck fades out against it. With a key in the profile, the flame's OWN material instance gets that
    //               _FadeDepth once (Renderer.material: never the shared vanilla material); no key leaves the material as it is.
    //   engine out  (Turbojet.operable false): flame, glow and light off, so an engine failure darkens that side only.
    // The stage numbers are the light's own fields (see NukeOpsProductionPass.ApplyLight); an aircraft without that light behaves exactly as before.
    public sealed class ExhaustPlume : MonoBehaviour
    {
        public const float MinLength = 0.45f;            // plume length at the first flicker of afterburner, as a share of full length
        public const float DryStart = 0.25f;             // thrust ratio where the dry-power stage starts to show
        public const float DryFull = 0.95f;              // ... and where it is complete

        static readonly int BrightnessId = Shader.PropertyToID("_Brightness");
        static readonly int TemperatureId = Shader.PropertyToID("_Temperature");
        static readonly int EmissionId = Shader.PropertyToID("_EmissionColor");
        static readonly int FadeDepthId = Shader.PropertyToID("_FadeDepth");

        sealed class Flame
        {
            public Transform t;
            public Renderer r;
            public Renderer glow;                      // nozzleGlowRenderer of the same afterburner entry
            public float flameBrightness;
            public float glowBrightness;
            public int axis;                           // local axis the plume runs along (longest mesh extent)
            public float lastApplied = float.NaN;      // what this component wrote last; a different value means JetNozzle wrote
            public float baseScale = 1f;               // JetNozzle's own value (1 + flicker) on the length axis
            public float restScale = 1f;               // the flame's own length-axis scale at build time (dry power starts from it)
            // Huntsmen stages (light == null: NX behaviour, nothing below runs)
            public Light light;                        // the afterburner point light
            public float lightMax, dryLight, dryGlow, dryLength, dryFlame;
            public object nozzle, jet, ab;             // JetNozzle, its Turbojet, the afterburner entry of this flame
            public bool dryOn;
            public float fadeDepth;                    // metres, from the light's cookieSize (0 = the profile has no key: the material keeps the vanilla value)
            public bool fadeSet;
        }

        Flame[] flames;
        // the engine state the stages read every frame: typed field references made once (AccessTools.FieldRefAccess, as HadesDefence.cs does), so a frame costs a delegate call and no boxing.
        // The instance type is object: JetNozzle.Afterburner is a private nested class of the game, which this plugin cannot name.
        static AccessTools.FieldRef<object, float> amountRef, thrustRef;
        static AccessTools.FieldRef<object, bool> operableRef;

        internal static void Attach(Component aircraft)
        {
            if (aircraft == null || !NxOwn.Is(aircraft) || aircraft.GetComponent<ExhaustPlume>() != null) return;
            var list = new System.Collections.Generic.List<Flame>(2);
            foreach (var t in NxOwn.Scan(aircraft))
            {
                if (t.name != "NX_Afterburner_L" && t.name != "NX_Afterburner_R") continue;
                var r = t.GetComponent<Renderer>();
                var mf = t.GetComponent<MeshFilter>();
                if (r == null || mf == null || mf.sharedMesh == null) continue;
                var size = mf.sharedMesh.bounds.size;
                int axis = size.z >= size.x && size.z >= size.y ? 2 : (size.y >= size.x ? 1 : 0);
                var f = new Flame { t = t, r = r, axis = axis };
                ReadNozzle(aircraft, f);
                var ls = t.localScale;
                f.restScale = axis == 0 ? ls.x : axis == 1 ? ls.y : ls.z;
                var lt = FindLight(aircraft, t.name.EndsWith("_L") ? "NX_AfterburnerLight_L" : "NX_AfterburnerLight_R");
                if (lt != null && f.glow != null && f.nozzle != null && f.ab != null) BindStages(f, lt);
                list.Add(f);
            }
            if (list.Count == 0) return;                                    // not an NX with the v8 flame
            var c = aircraft.gameObject.AddComponent<ExhaustPlume>();
            c.flames = list.ToArray();
            int staged = 0;
            foreach (var f in c.flames) if (f.light != null) staged++;
            Plugin.Log.LogInfo($"Exhaust plume length on {aircraft.name}: {list.Count} flame(s), {MinLength:0.00}..1 of full length" + (staged > 0 ? $"; dry power / light-up / light stages on {staged} engine(s)" : ""));
        }

        static Light FindLight(Component aircraft, string name)
        {
            foreach (var t in NxOwn.Scan(aircraft))
                if (t.name == name) return t.GetComponent<Light>();
            return null;
        }

        static void BindStages(Flame f, Light lt)
        {
            try
            {
                if (amountRef == null)
                {
                    var amountField = AccessTools.Field(f.ab.GetType(), "afterburnerAmount");
                    var thrustField = AccessTools.Field(f.nozzle.GetType(), "thrustRatio");
                    if (amountField != null && thrustField != null && amountField.FieldType == typeof(float) && thrustField.FieldType == typeof(float))
                    {
                        thrustRef = AccessTools.FieldRefAccess<object, float>(thrustField);
                        amountRef = AccessTools.FieldRefAccess<object, float>(amountField);
                    }
                    var operableField = f.jet != null ? AccessTools.Field(f.jet.GetType(), "operable") : null;
                    if (operableField != null && operableField.FieldType == typeof(bool)) operableRef = AccessTools.FieldRefAccess<object, bool>(operableField);
                }
            }
            catch (Exception e) { amountRef = null; thrustRef = null; Plugin.Log.LogError("Exhaust stages: could not bind engine state: " + e.Message); }
            if (amountRef == null || thrustRef == null) return;              // no engine state: leave the vanilla behaviour alone
            f.light = lt;
            f.lightMax = lt.intensity;                                      // full afterburner, written by the builder
            f.dryLight = lt.bounceIntensity;                                // dry-power share of the light
            f.dryGlow = lt.shadowStrength;                                  // dry-power share of the nozzle glow
            f.dryLength = lt.shadowBias;                                    // dry-power flame length share
            f.dryFlame = lt.shadowNormalBias;                               // dry-power flame brightness share
            f.fadeDepth = lt.cookieSize > 0f && lt.cookieSize < 10f ? lt.cookieSize : 0f;   // 10 = Unity's default = the builder wrote no key
            lt.enabled = false;
        }

        // JetNozzle.afterburners[i] for the entry whose flameRenderer is `f.r`: flameBrightness, nozzleGlowBrightness, nozzleGlowRenderer, the
        // JetNozzle itself and its Turbojet (private members, read once with reflection).
        static void ReadNozzle(Component aircraft, Flame f)
        {
            try
            {
                var nozzleType = AccessTools.TypeByName("JetNozzle");
                if (nozzleType == null) return;
                var arrField = AccessTools.Field(nozzleType, "afterburners");
                foreach (var nozzle in aircraft.GetComponentsInChildren(nozzleType, true))
                {
                    var arr = arrField?.GetValue(nozzle) as Array;
                    if (arr == null) continue;
                    foreach (var ab in arr)
                    {
                        if (ab == null) continue;
                        var abType = ab.GetType();
                        var fr = AccessTools.Field(abType, "flameRenderer")?.GetValue(ab) as Renderer;
                        if (fr != f.r) continue;
                        var v = AccessTools.Field(abType, "flameBrightness")?.GetValue(ab);
                        f.flameBrightness = v is float fb ? fb : 0f;
                        var g = AccessTools.Field(abType, "nozzleGlowBrightness")?.GetValue(ab);
                        f.glowBrightness = g is float gb ? gb : 0f;
                        f.glow = AccessTools.Field(abType, "nozzleGlowRenderer")?.GetValue(ab) as Renderer;
                        f.nozzle = nozzle;
                        f.ab = ab;
                        f.jet = AccessTools.Field(nozzleType, "turbojet")?.GetValue(nozzle);
                        return;
                    }
                }
            }
            catch (Exception e) { Plugin.Log.LogError("Exhaust plume: could not read flameBrightness: " + e.Message); }
        }

        void LateUpdate()                                                   // after JetNozzle has set this frame's scale
        {
            var fl = flames;
            for (int i = 0; i < fl.Length; i++)
            {
                var f = fl[i];
                if (f.t == null || f.r == null) continue;
                if (f.light != null) { Staged(f); continue; }
                if (!f.r.enabled || f.flameBrightness <= 0f) continue;      // flame off or destroyed: nothing to do
                var mat = f.r.sharedMaterial;                                // JetNozzle's .material instance
                if (mat == null || !mat.HasProperty(BrightnessId)) continue;
                float amount = Mathf.Clamp01(mat.GetFloat(BrightnessId) / f.flameBrightness);
                Scale(f, Mathf.Lerp(MinLength, 1f, amount));
            }
        }

        static void Scale(Flame f, float k)
        {
            var s = f.t.localScale;
            float cur = f.axis == 0 ? s.x : f.axis == 1 ? s.y : s.z;
            if (float.IsNaN(f.lastApplied) || cur != f.lastApplied) f.baseScale = cur;               // JetNozzle wrote a new value
            float applied = f.baseScale * k;
            if (f.axis == 0) s.x = applied; else if (f.axis == 1) s.y = applied; else s.z = applied;
            f.t.localScale = s;
            f.lastApplied = applied;
        }

        // One engine of an aircraft with the afterburner stages (Huntsmen).
        static void Staged(Flame f)
        {
            if (!f.fadeSet && f.fadeDepth > 0f) SetFadeDepth(f);
            bool alive = true;
            if (f.jet != null && operableRef != null) alive = operableRef(f.jet);
            var mat = f.r.sharedMaterial;                                    // JetNozzle's .material instance of the flame
            if (!alive)                                                      // engine out: this side goes dark
            {
                if (f.dryOn || f.r.enabled) f.r.enabled = false;
                f.dryOn = false;
                if (f.glow != null && f.glow.sharedMaterial != null && f.glow.sharedMaterial.HasProperty(EmissionId)) f.glow.sharedMaterial.SetColor(EmissionId, Color.black);
                SetLight(f, 0f);
                return;
            }
            float thrust = Mathf.Clamp01(thrustRef(f.nozzle));
            float amount = Mathf.Clamp01(amountRef(f.ab));
            float dry = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(DryStart, DryFull, thrust));
            if (amount > 0.01f)
            {                                                                // light-up and full afterburner: as NX, plus the light
                f.dryOn = false;
                if (f.r.enabled) Scale(f, Mathf.Lerp(MinLength, 1f, amount));
                SetLight(f, f.lightMax * Mathf.Max(f.dryLight * dry, amount) * Mathf.Clamp(f.restScale > 0f ? f.baseScale / f.restScale : 1f, 0.9f, 1.1f));
                return;
            }
            bool hasDry = f.dryFlame > 0f || f.dryGlow > 0f || f.dryLight > 0f;           // a profile with the dry shares at 0 leaves military power dark, as in vanilla
            if (hasDry && dry > 0.01f && mat != null && mat.HasProperty(BrightnessId) && f.flameBrightness > 0f)
            {                                                                // dry power: short, faint flame, dim glow, dim light
                if (f.dryFlame > 0f)
                {
                    f.dryOn = true;
                    f.r.enabled = true;
                    mat.SetFloat(BrightnessId, f.dryFlame * f.flameBrightness * dry);
                    if (mat.HasProperty(TemperatureId)) mat.SetFloat(TemperatureId, 0f);
                    var s = f.t.localScale;
                    float len = f.restScale * f.dryLength * Mathf.Lerp(0.5f, 1f, dry);
                    if (f.axis == 0) s.x = len; else if (f.axis == 1) s.y = len; else s.z = len;
                    f.t.localScale = s;
                    f.lastApplied = float.NaN;
                }
                if (f.glow != null && f.glow.sharedMaterial != null && f.glow.sharedMaterial.HasProperty(EmissionId))
                    f.glow.sharedMaterial.SetColor(EmissionId, Color.white * (f.dryGlow * f.glowBrightness * dry));
                SetLight(f, f.lightMax * f.dryLight * dry);
                return;
            }
            if (f.dryOn) { f.dryOn = false; f.r.enabled = false; }          // the engine spooled down
            SetLight(f, 0f);
        }

        static void SetFadeDepth(Flame f)
        {
            f.fadeSet = true;                                                // once, whatever the outcome
            var inst = f.r.material;                                         // an instance: JetNozzle's own when it already made one, else a copy, never the shared asset
            if (inst != null && inst.HasProperty(FadeDepthId)) inst.SetFloat(FadeDepthId, f.fadeDepth);
        }

        static void SetLight(Flame f, float intensity)
        {
            f.light.intensity = intensity;
            f.light.enabled = intensity > 0.01f;
        }
    }

    static class ExhaustPlumePatch
    {
        internal static void Apply(Harmony harmony)
        {
            var aircraft = AccessTools.TypeByName("Aircraft");
            var awake = aircraft != null ? AccessTools.Method(aircraft, "Awake") : null;
            if (awake == null) { Plugin.Log.LogError("Exhaust plume: Aircraft.Awake not found; the flame keeps its full length"); return; }
            harmony.Patch(awake, postfix: new HarmonyMethod(typeof(ExhaustPlumePatch), nameof(AfterAwake)));
        }

        static void AfterAwake(object __instance)
        {
            try { ExhaustPlume.Attach(__instance as Component); }
            catch (Exception e) { Plugin.Log.LogError("Exhaust plume attach failed: " + e); }
        }
    }
}
