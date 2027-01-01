using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using UnityEngine;

namespace NukeOps.NX
{
    // Huntsman slot prefabs preserve the sloped entrance with a per-renderer dynamic mesh.
    // Other aircraft use the original transform path described below.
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
            public Vector3 restScaleVec = Vector3.one; // full rest localScale for subtle altitude/Mach cross-section expansion
            public float seed;                         // per-engine Perlin phase offset so L/R shimmer independently
            // Huntsmen stages (light == null: NX behaviour, nothing below runs)
            public Light light;                        // the afterburner point light
            public Color lightBaseColor;               // warm amber-orange rest colour from the profile
            public float lightMax, dryLight, dryGlow, dryLength, dryFlame;
            public float flashTimer;       // ignition light-off flash state (0.18 s decay)
            public object nozzle, jet, ab;             // JetNozzle, its Turbojet, the afterburner entry of this flame
            public bool dryOn;
            public float fadeDepth;                    // metres, from the light's cookieSize (0 = the profile has no key: the material keeps the vanilla value)
            public bool fadeSet;
            public SlotPlume slot;
            public bool armed = true;
        }

        Flame[] flames;
        Rigidbody body;                                // optional: for subtle Mach/airspeed plume expansion (null-safe)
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
                f.restScaleVec = ls;
                f.seed = t.name.EndsWith("_L") ? 13.7f : 47.3f;
                var lt = FindLight(aircraft, t.name.EndsWith("_L") ? "NX_AfterburnerLight_L" : "NX_AfterburnerLight_R");
                if (lt != null && f.glow != null && f.nozzle != null && f.ab != null) BindStages(f, lt);
                // Only the Huntsman slot prefab has this sibling emitter. Round nozzles retain vanilla scaling.
                var emitter = t.parent?.Find(t.name.EndsWith("_L") ? "NX_GlowEffect_L" : "NX_GlowEffect_R");
                if (f.light != null && axis == 2 && emitter != null && mf.sharedMesh.isReadable)
                    f.slot = new SlotPlume(mf, emitter.GetComponent<ParticleSystem>(), t.name.EndsWith("_L"), f.light, f.glow);
                list.Add(f);
            }
            if (list.Count == 0) return;                                    // not an NX with the v8 flame
            var c = aircraft.gameObject.AddComponent<ExhaustPlume>();
            c.flames = list.ToArray();
            c.body = aircraft.GetComponent<Rigidbody>();
            int staged = 0;
            foreach (var f in c.flames) if (f.light != null) staged++;
            if (staged == 2 && NxOwn.Key == "huntsmen") HuntsmanExhaust.Attach(c);
            Plugin.Log.LogInfo($"Exhaust plume length on {aircraft.name}: {list.Count} flame(s), {MinLength:0.00}..1 of full length" + (staged > 0 ? $"; dry power / light-up / light stages on {staged} engine(s)" : ""));
        }

        internal static void Warm() => SlotGlow.Prepare();

        // Reuse the flame controller's engine bindings, including engine-out state.
        internal void EnginePower(out float thrust, out float burner)
        {
            thrust = burner = 0;
            foreach (var f in flames)
            {
                if (!f.light || !f.r || !(f.nozzle is JetNozzle nozzle) || !nozzle ||
                    (f.jet != null && operableRef != null && !operableRef(f.jet))) continue;
                thrust += .5f * Mathf.Clamp01(thrustRef(f.nozzle));
                burner += .5f * Mathf.Clamp01(amountRef(f.ab));
            }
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
            f.lightBaseColor = lt.color;                                    // warm orange-amber at light-up; shifts cooler at full AB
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
                var nozzleType = global::NukeOps.NX.GameTypes.Named("JetNozzle");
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

        // A single 4:1 emission map shared by the two sides and all Huntsman instances.
        // Authored in sRGB. The game's nozzle still supplies the per-engine emission colour.
        static class SlotGlow
        {
            const int Width = 512, Height = 128;

            static double Bell(double x) => Math.Exp(-x * x);
            static double Smooth(double x)
            {
                x = Math.Max(0, Math.Min(1, x));
                return x * x * (3 - 2 * x);
            }
            static byte Channel(double x) => (byte)(255 * Math.Min(1, Math.Max(0, x)) + 0.5);

            internal static Color32[] Pixels()
            {
                var pixels = new Color32[Width * Height];
                for (int col = 0; col < Width; col++)
                {
                    double x = Math.Abs((2.0 * col + 1) / Width - 1);
                    double end = Math.Max(0, (x - 0.77) / 0.23);
                    double centre = Bell(x / 0.48);
                    double span = 1 - Smooth((x - 0.66) / 0.32);
                    double ribs = 0.5 + 0.5 * Math.Cos(26 * Math.PI * x);
                    for (int row = 0; row < Height; row++)
                    {
                        double y = Math.Abs((2.0 * row + 1) / Height - 1);
                        double radius = Math.Sqrt(y * y + end * end);
                        double edge = 1 - Smooth((radius - 0.65) / 0.34);
                        double band = Bell(y / (0.21 + 0.13 * centre)) * span;
                        double core = Bell(y / 0.115) * centre;
                        double rim = Bell((radius - 0.73) / 0.057) * (0.72 + 0.28 * ribs);
                        double wake = Bell(5 * Math.Sin(5 * Math.PI * (x - 0.045 * y)));
                        double bed = edge * (0.88 + 0.12 * ribs) * (0.68 + 0.32 * centre) * (1 - 0.35 * wake);
                        band *= (0.62 + 0.38 * centre) * (1 - 0.22 * wake * (1 - centre));
                        double r = 0.14 * bed + 0.49 * band + 0.42 * core + 0.10 * rim;
                        double g = 0.23 * bed + 0.50 * band + 0.35 * core + 0.26 * rim;
                        double b = 0.52 * bed + 0.45 * band + 0.17 * core + 0.34 * rim;
                        pixels[row * Width + col] = new Color32(Channel(r), Channel(g), Channel(b), 255);
                    }
                }
                return pixels;
            }
            static readonly int MapId = Shader.PropertyToID("_EmissionMap");
            static Texture2D sharedMap;              // kept for the next jet once made
            static System.Threading.Tasks.Task<Color32[]> ready;

            // plain arithmetic, no Unity call: worked out in the background while the game loads
            internal static void Prepare()
            {
                if (sharedMap == null && ready == null) ready = System.Threading.Tasks.Task.Run(() => Pixels());
            }

            // Only override the glow renderer on this aircraft. Never edit the imported
            // texture or drive emission here. JetNozzle and Staged own brightness and shutoff.
            internal static Material Bind(Renderer renderer, out Texture previous)
            {
                previous = null;
                if (renderer == null || renderer.sharedMaterial == null || !renderer.sharedMaterial.HasProperty(MapId))
                    return null;
                var old = renderer.sharedMaterial.GetTexture(MapId);
                if (old == null || old.width != 4 * old.height || old.name != "NX_AfterburnerGlow_E_huntsmen")
                    return null;
                if (sharedMap == null)
                {
                    sharedMap = new Texture2D(Width, Height, TextureFormat.RGBA32, true, false)
                    {
                        name = "Huntsman slot glow",
                        wrapMode = TextureWrapMode.Clamp,
                        filterMode = FilterMode.Trilinear
                    };
                    sharedMap.SetPixels32(ready != null ? ready.Result : Pixels());
                    ready = null;
                    sharedMap.Apply(true, true);
                }
                previous = old;
                var instance = renderer.material;
                instance.SetTexture(MapId, sharedMap);
                return instance;
            }

            internal static void Release(Material instance, Texture previous)
            {
                if (instance != null && instance.GetTexture(MapId) == sharedMap)
                    instance.SetTexture(MapId, previous);
            }
        }

        sealed class SlotPlume
        {
            readonly Material glowInstance;
            readonly Texture previousMap;
            readonly MeshFilter filter;
            readonly ParticleSystem fx;
            readonly float rake;
            readonly Vector3 lightOrigin;
            readonly float range;
            readonly float[] wave = new float[Waves];
            readonly bool left;
            Mesh mesh;
            Mesh original;
            Shape shape;
            Vector3[] rest, current;
            byte[] band;
            float nextFrame, previousLength = -1f;
            bool playing;

            public SlotPlume(MeshFilter mf, ParticleSystem particles, bool left, Light light, Renderer glow)
            {
                filter = mf;
                this.left = left;
                glowInstance = SlotGlow.Bind(glow, out previousMap);
                fx = particles;
                rake = left ? 0.816f : -0.816f;
                lightOrigin = light.transform.localPosition;
                range = light.range;
                // The emitter is flat. Place it beyond the aftmost corner of the angled lip.
                if (fx != null) fx.transform.localPosition = mf.transform.localPosition + Vector3.back * 0.72f;
                Prepare();
            }

            public void Stop(bool clear)
            {
                if (fx != null && (playing || (clear && fx.particleCount > 0)))
                    fx.Stop(false, clear ? ParticleSystemStopBehavior.StopEmittingAndClear : ParticleSystemStopBehavior.StopEmitting);
                playing = false;
                nextFrame = 0f;
                previousLength = -1f;
            }

            // Bake once on the private mesh. Keep the slot plane and outer width intact.
            // The shader uses UV0.x for intensity and its normal for view-dependent fading.
            void ShapeVolume()
            {
                var normals = mesh.normals;
                var uv = mesh.uv;
                var colors = mesh.colors32;
                for (int i = 0; i < rest.Length; i++)
                {
                    float d = -rest[i].z - rake * rest[i].x;
                    band[i] = (byte)Mathf.Clamp(Mathf.RoundToInt(d * 16f), 0, Waves - 1);
                    // At shallow underside angles individual inlet faces cross the shader's orange
                    // threshold. Limit UV.x * red at the lip and blend back to the authored cells.
                    if (d < 2.05f && uv.Length == rest.Length && colors.Length == rest.Length && colors[i].r > 0)
                    {
                        float outer = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(0.45f, 0.78f, Mathf.Abs(rest[i].x)));
                        float release = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(1.35f, 2.05f, d));
                        float limit = 0.054f * 255f / colors[i].r;
                        float inlet = Mathf.Min(uv[i].x, limit) * (1f - 0.60f * outer);
                        uv[i].x = Mathf.Lerp(inlet, uv[i].x, release);
                    }
                    float body = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(0.90f, 1.95f, d));
                    float tail = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(2.30f, 4.40f, d));
                    rest[i].y *= 1f + body * (0.78f + 0.18f * tail);
                    // Spread only the inner layers through the narrow section. The floor is
                    // closer than the roof. Gain below 3 keeps y*(1+gain*(1-|y|/cap)^2)
                    // monotone, so layers cannot fold back or cross either limit.
                    if (d < 1.95f)
                    {
                        float blend = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(1.05f, 1.95f, d));
                        float gain = 2.85f * (1f - blend) * Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(0.10f, 0.70f, d));
                        float cap = Mathf.Lerp(rest[i].y < 0f ? 0.13f : 0.17f, 0.26f, blend);
                        float inside = Mathf.Max(0f, 1f - Mathf.Abs(rest[i].y) / cap);
                        rest[i].y *= 1f + gain * inside * inside;
                    }
                    // Keep shallow faces visible from aft without brightening the entire plume.
                    if (normals.Length == rest.Length)
                        normals[i] = (normals[i] + Vector3.back * (0.075f * body)).normalized;
                    if (uv.Length == rest.Length)
                    {
                        float edge = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(0.48f, 0.82f, Mathf.Abs(rest[i].x)));
                        float fade = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(0.90f, 1.55f, d));
                        uv[i].x *= 1f - 0.65f * edge * fade;
                        // Feather the two projecting shell corners at the same axial station
                        // on both sides. Using raked distance here leaves one tab visible.
                        float rim = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(0.56f, 0.705f, Mathf.Abs(rest[i].x)));
                        float recover = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(2.55f, 4.50f, -rest[i].z));
                        uv[i].x *= 1f - rim * (1f - recover);
                    }
                }
                if (normals.Length == rest.Length) mesh.normals = normals;
                if (uv.Length == rest.Length) mesh.uv = uv;
            }

            // The glow panel and lip have different slopes. Join them with nested soft shells
            // in the existing renderer so the same material, depth test and shutdown apply.
            const int DuctSides = 24, DuctRows = 9, DuctLayers = 4;
            const int DuctVertices = DuctSides * DuctRows * DuctLayers;
            const int DuctIndices = DuctSides * (DuctRows - 1) * DuctLayers * 6;

            static void FillDuct(float rake, Vector3[] positions, Vector3[] normals, Vector4[] tangents,
                                 Vector2[] uv, Vector2[] noise, Color32[] colors, int[] triangles)
            {
                int start = positions.Length - DuctVertices, index = triangles.Length - DuctIndices;
                float panelSlope = rake > 0 ? 0.405f : -0.405f;
                for (int layer = 0; layer < DuctLayers; layer++)
                for (int side = 0; side < DuctSides; side++)
                {
                    double angle = 2 * Math.PI * side / DuctSides;
                    float c = (float)Math.Cos(angle), s = (float)Math.Sin(angle);
                    float radius = 1f - 0.205f * layer;
                    for (int row = 0; row < DuctRows; row++)
                    {
                        int i = start + (layer * DuctRows + row) * DuctSides + side;
                        float t = row / (DuctRows - 1f);
                        float swell = (float)Math.Sin(t * Math.PI);
                        float x = c * radius * (0.46f + 0.11f * t + 0.025f * swell);
                        float y = s * radius * (0.108f + 0.017f * t + 0.016f * swell) - 0.012f;
                        float panel = 0.885f - panelSlope * x;
                        float lip = -rake * x - 0.86f;
                        positions[i] = new Vector3(x, y, panel + (lip - panel) * t);
                        normals[i] = new Vector3(c, s, -0.29f).normalized;
                        tangents[i] = new Vector4(-s, c, 0f, 1f);
                        float fade = Math.Min(1f, Math.Max(0f, (t - 0.42f) / 0.58f));
                        float weight = (0.028f + 0.008f * layer) * (1f - fade * fade * (3f - 2f * fade));
                        uv[i] = new Vector2(weight, t);
                        noise[i] = new Vector2(x, t * 0.3f);
                        colors[i] = new Color32(255, 255, 255, 255);
                        if (row == DuctRows - 1) continue;
                        int j = side == DuctSides - 1 ? i + 1 - DuctSides : i + 1;
                        triangles[index++] = i; triangles[index++] = i + DuctSides; triangles[index++] = j;
                        triangles[index++] = j; triangles[index++] = i + DuctSides; triangles[index++] = j + DuctSides;
                    }
                }
            }

            void ExtendToGlow()
            {
                int size = rest.Length + DuctVertices;
                if (mesh.subMeshCount != 1 || size > 65535 || glowInstance == null) return;
                var normals = mesh.normals;
                var tangents = mesh.tangents;
                var uv = mesh.uv;
                var noise = mesh.uv2;
                var colors = mesh.colors32;
                var triangles = mesh.triangles;
                if (uv.Length != rest.Length || colors.Length != rest.Length || normals.Length != rest.Length) return;
                Array.Resize(ref current, size);
                Array.Copy(rest, current, rest.Length);
                Array.Resize(ref normals, size);
                Array.Resize(ref tangents, size);
                Array.Resize(ref uv, size);
                Array.Resize(ref noise, size);
                Array.Resize(ref colors, size);
                Array.Resize(ref triangles, triangles.Length + DuctIndices);
                FillDuct(rake, current, normals, tangents, uv, noise, colors, triangles);
                mesh.vertices = current;
                mesh.normals = normals;
                mesh.tangents = tangents;
                mesh.uv = uv;
                mesh.uv2 = noise;
                mesh.colors32 = colors;
                mesh.triangles = triangles;
            }


            // What the flame needs per frame, worked out once per nozzle side and shared by every aircraft: the shaped mesh, and the points that
            // move. The imported mesh has three vertices for every point (split by normal and texture) and a fifth of them never move.
            const int Waves = 96;
            sealed class Shape
            {
                public Mesh Mesh;
                public Vector3[] Rest;              // every vertex, at rest
                public int[] Vertex, Point;         // a moving vertex and the point it sits on
                public float[] X, Y, D, T, Tail;    // per point: position, distance behind the slot, share of the wave, share of the stretch
                public byte[] Band;
            }
            static readonly Dictionary<Mesh, Shape> shapes = new Dictionary<Mesh, Shape>();
            static Vector3[] moved = new Vector3[0];

            // Done when the aircraft is made, so the first afterburner light does not stall the game.
            void Prepare()
            {
                original = filter.sharedMesh;
                if (shapes.TryGetValue(original, out shape) && shape.Mesh != null) return;
                mesh = UnityEngine.Object.Instantiate(original);
                mesh.name = original.name + " shaped";
                mesh.hideFlags = HideFlags.DontUnloadUnusedAsset;
                rest = mesh.vertices;
                band = new byte[rest.Length];
                ShapeVolume();
                current = (Vector3[])rest.Clone();
                ExtendToGlow();
                mesh.bounds = new Bounds(new Vector3(0f, 0f, -2.7f), new Vector3(2.4f, 0.8f, 8.0f));
                shape = Points();
                shapes[original] = shape;
                mesh = null; rest = null; current = null; band = null;
            }

            Shape Points()
            {
                var index = new Dictionary<Vector3, int>(rest.Length / 2);
                var vertex = new List<int>(rest.Length);
                var point = new List<int>(rest.Length);
                var first = new List<int>(rest.Length / 2);
                for (int i = 0; i < rest.Length; i++)
                {
                    if (-rest[i].z - rake * rest[i].x <= 0.90f) continue;       // in front of the lip: never moves
                    if (!index.TryGetValue(rest[i], out int p)) { index.Add(rest[i], p = first.Count); first.Add(i); }
                    vertex.Add(i);
                    point.Add(p);
                }
                int n = first.Count;
                var s = new Shape
                {
                    Mesh = mesh, Rest = current, Vertex = vertex.ToArray(), Point = point.ToArray(), X = new float[n], Y = new float[n],
                    D = new float[n], T = new float[n], Tail = new float[n], Band = new byte[n]
                };
                for (int p = 0; p < n; p++)
                {
                    var v = rest[first[p]];
                    float d = -v.z - rake * v.x;
                    float t = Mathf.Clamp01((d - 0.90f) / 1.30f);
                    t *= t * (3f - 2f * t);
                    s.X[p] = v.x; s.Y[p] = v.y; s.D[p] = d; s.T[p] = t; s.Band[p] = band[first[p]];
                    // Preserve the complete 90 cm entrance fade, shortening only the downstream plume.
                    s.Tail[p] = d - 0.90f;
                }
                if (moved.Length < n) moved = new Vector3[n];
                return s;
            }

            public void Draw(Flame f, float amount, float length, float width, bool near)
            {
                // JetNozzle writes a fresh Z scale. All deformation is in slot coordinates instead.
                f.t.localScale = f.restScaleVec;
                if (!f.r.isVisible) { Stop(true); return; }
                if (mesh == null)
                {
                    mesh = UnityEngine.Object.Instantiate(shape.Mesh);
                    mesh.MarkDynamic();
                    current = (Vector3[])shape.Rest.Clone();
                    filter.sharedMesh = mesh;
                }
                float time = Time.time;
                if (time < nextFrame) return;
                if (!near && !playing && Mathf.Abs(length - previousLength) < 0.002f) return;
                previousLength = near ? -1f : length;
                // The two engines take turns, so one frame never pays for both.
                nextFrame = time + (near ? 1f / 30f : 1f / 8f) * (nextFrame == 0f && !left ? 1.5f : 1f);
                if (fx != null)
                {
                    if (near && amount > 0.06f)
                    {
                        var emission = fx.emission;
                        emission.rateOverTime = 120f * amount * amount;
                        if (!playing) fx.Play(false);
                        playing = true;
                    }
                    else if (playing) { fx.Stop(false, ParticleSystemStopBehavior.StopEmitting); playing = false; }
                }
                float phase = time * 13f + f.seed;
                for (int i = 0; i < wave.Length; i++)
                {
                    float d = i / 16f;
                    wave[i] = near ? amount * Mathf.Min(1f, d / 3f) * (0.032f * Mathf.Sin(phase - d * 4.8f)
                        + 0.013f * Mathf.Sin(phase * 1.61f - d * 8f)) : 0f;
                }
                var s = shape;
                float[] xs = s.X, ys = s.Y, ds = s.D, ts = s.T, tails = s.Tail;
                var bands = s.Band;
                var to = moved;
                float wider = width - 1f, longer = length - 1f;
                for (int p = 0; p < xs.Length; p++)
                {
                    float t = ts[p], w = wave[bands[p]] * t, cross = 1f + wider * t, x = xs[p] * cross;
                    to[p].x = x;
                    to[p].y = ys[p] * (cross + w * 0.65f) + w * 0.24f;
                    to[p].z = -rake * x - ds[p] - tails[p] * longer - w;
                }
                int[] vertex = s.Vertex, point = s.Point;
                for (int i = 0; i < vertex.Length; i++) current[vertex[i]] = to[point[i]];
                mesh.SetVertices(current, 0, current.Length, UnityEngine.Rendering.MeshUpdateFlags.DontRecalculateBounds);
            }

            public void LightPool(Light light, float amount)
            {
                light.range = range * Mathf.Lerp(0.44f, 0.78f, amount);
                light.transform.localPosition = lightOrigin + Vector3.back * (0.38f * amount);
            }

            public void Dispose()
            {
                Stop(true);
                // A Unity object may have been destroyed before the aircraft's OnDestroy.
                if (!ReferenceEquals(glowInstance, null)) SlotGlow.Release(glowInstance, previousMap);
                if (mesh != null)
                {
                    if (filter != null && filter.sharedMesh == mesh) filter.sharedMesh = original;
                    UnityEngine.Object.Destroy(mesh);
                }
            }
        }

        void OnDestroy()
        {
            if (flames != null) foreach (var f in flames) f.slot?.Dispose();
        }

        void LateUpdate()                                                   // after JetNozzle has set this frame's scale
        {
            var fl = flames;
            var camera = fl.Length > 0 && fl[0].slot != null ? Camera.main : null;
            bool near = camera != null && (camera.transform.position - transform.position).sqrMagnitude < HuntsmanGraphics.PlumeRange * HuntsmanGraphics.PlumeRange;
            // Subtle supersonic/high-altitude plume expansion (under-expanded exhaust at lower ambient pressure / high Mach)
            float altT = Mathf.Clamp01((transform.position.y - 6000f) / 10000f);
            float spd = body != null ? body.velocity.magnitude : 0f;
            float machT = Mathf.Clamp01((spd - 300f) / 260f);
            float expandLen = 1f + 0.12f * Mathf.Max(altT, machT);          // up to +12 % length at high altitude / supersonic
            float expandCross = 1f + 0.10f * altT + 0.04f * machT;          // up to +14 % cross-section at high altitude
            for (int i = 0; i < fl.Length; i++)
            {
                var f = fl[i];
                if (f.t == null || f.r == null) continue;
                if (f.light != null) { Staged(f, expandLen, expandCross, near); continue; }
                if (!f.r.enabled || f.flameBrightness <= 0f) continue;      // flame off or destroyed: nothing to do
                var mat = f.r.sharedMaterial;                                // JetNozzle's .material instance
                if (mat == null || !mat.HasProperty(BrightnessId)) continue;
                float amount = Mathf.Clamp01(mat.GetFloat(BrightnessId) / f.flameBrightness);
                Scale(f, Mathf.Lerp(MinLength, 1f, amount), 1f);
            }
        }

        static void Scale(Flame f, float kLen, float kCross)
        {
            var s = f.t.localScale;
            float cur = f.axis == 0 ? s.x : f.axis == 1 ? s.y : s.z;
            if (float.IsNaN(f.lastApplied) || cur != f.lastApplied) f.baseScale = cur;               // JetNozzle wrote a new value
            float applied = f.baseScale * kLen;
            if (f.axis == 0) { s.x = applied; s.y = f.restScaleVec.y * kCross; s.z = f.restScaleVec.z * kCross; }
            else if (f.axis == 1) { s.x = f.restScaleVec.x * kCross; s.y = applied; s.z = f.restScaleVec.z * kCross; }
            else { s.x = f.restScaleVec.x * kCross; s.y = f.restScaleVec.y * kCross; s.z = applied; }
            f.t.localScale = s;
            f.lastApplied = applied;
        }

        // One engine of an aircraft with the afterburner stages (Huntsmen).
        static void Staged(Flame f, float expandLen, float expandCross, bool near)
        {
            if (!f.fadeSet && f.fadeDepth > 0f) SetFadeDepth(f);
            bool alive = true;
            if (f.jet != null && operableRef != null) alive = operableRef(f.jet);
            var mat = f.r.sharedMaterial;                                    // JetNozzle's .material instance of the flame
            if (!alive)                                                      // engine out: this side goes dark
            {
                f.slot?.Stop(true);
                f.armed = true;
                if (f.dryOn || f.r.enabled) f.r.enabled = false;
                f.dryOn = false;
                f.flashTimer = 0f;
                if (f.glow != null && f.glow.sharedMaterial != null && f.glow.sharedMaterial.HasProperty(EmissionId)) f.glow.sharedMaterial.SetColor(EmissionId, Color.black);
                SetLight(f, 0f);
                return;
            }
            float thrust = Mathf.Clamp01(thrustRef(f.nozzle));
            float amount = Mathf.Clamp01(amountRef(f.ab));
            float dry = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(DryStart, DryFull, thrust));
            if (amount > 0.01f)
            {                                                                // light-up and full afterburner: as NX, plus dynamic light colour shift, ignition flash & altitude/Mach expansion
                f.dryOn = false;
                if (f.armed && amount > 0.04f) { f.flashTimer = 0.18f; f.armed = false; }
                if (f.flashTimer > 0f) f.flashTimer = Mathf.Max(0f, f.flashTimer - Time.deltaTime);
                float flash = f.flashTimer > 0f ? (f.flashTimer / 0.18f) * (f.flashTimer / 0.18f) : 0f;
                float cross = Mathf.Lerp(1f, expandCross, amount);
                if (f.slot != null)
                {
                    f.slot.LightPool(f.light, amount);
                    if (f.r.enabled) f.slot.Draw(f, amount, Mathf.Lerp(MinLength, expandLen, amount), cross, near);
                    else f.slot.Stop(true);
                }
                else if (f.r.enabled) Scale(f, Mathf.Lerp(MinLength, expandLen, amount), cross);
                // Shift light colour from warm amber-orange (light-up) toward cool peach-violet-white (full burner, matching temperature 0.8 plume)
                float coolT = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(0.25f, 0.95f, amount));
                var fullCol = new Color(0.76f, 0.68f, 1.0f);
                var flashCol = new Color(1.0f, 0.84f, 0.60f);
                f.light.color = Color.Lerp(Color.Lerp(f.lightBaseColor, fullCol, coolT), flashCol, flash * 0.7f);
                float flicker = Mathf.Clamp(f.restScale > 0f ? f.baseScale / f.restScale : 1f, 0.9f, 1.1f)
                    * (0.94f + 0.12f * Mathf.PerlinNoise(Time.time * 18f + f.seed, f.seed * 0.13f));
                SetLight(f, f.lightMax * Mathf.Max(f.dryLight * dry, amount) * flicker * (1f + 0.22f * flash));
                if (flash > 0.01f && f.glow != null && f.glow.sharedMaterial != null && f.glow.sharedMaterial.HasProperty(EmissionId) && f.glowBrightness > 0f)
                    f.glow.sharedMaterial.SetColor(EmissionId, Color.white * (f.glowBrightness * amount * (1f + 0.28f * flash)));
                return;
            }
            f.flashTimer = 0f;
            f.slot?.Stop(false);
            f.armed = true;
            f.light.color = f.lightBaseColor;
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
            var aircraft = global::NukeOps.NX.GameTypes.Named("Aircraft");
            var awake = aircraft != null ? AccessTools.Method(aircraft, "Awake") : null;
            if (awake == null) { Plugin.Log.LogError("Exhaust plume: Aircraft.Awake not found; the flame keeps its full length"); return; }
            harmony.Patch(awake, postfix: new HarmonyMethod(typeof(ExhaustPlumePatch), nameof(AfterAwake)));
            ExhaustPlume.Warm();
        }

        static void AfterAwake(object __instance)
        {
            try { ExhaustPlume.Attach(__instance as Component); }
            catch (Exception e) { Plugin.Log.LogError("Exhaust plume attach failed: " + e); }
        }
    }
}
