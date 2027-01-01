using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using UnityEngine;
using UnityEngine.UI;

namespace NukeOps.NX
{
    // Geometry in map pixels. Keep strokes the same width at every range step.
    internal sealed class TacRadarSector : MaskableGraphic
    {
        internal Radar sensor;
        internal float half;
        Color32 ink, fill;
        float stroke;
        internal void LoadStyle()
        {
            using (var file = typeof(TacRadarSector).Assembly.GetManifestResourceStream("Huntsmen.TacSector"))
            using (var reader = new System.IO.StreamReader(file))
            {
                bool side = sensor.name.StartsWith(SideRadarLink.Prefix, StringComparison.Ordinal);
                var mainLine = reader.ReadLine();
                var mainFill = reader.ReadLine();
                var sideLine = reader.ReadLine();
                var sideFill = reader.ReadLine();
                if (!ColorUtility.TryParseHtmlString(side ? sideLine : mainLine, out var edge) ||
                    !ColorUtility.TryParseHtmlString(side ? sideFill : mainFill, out var area))
                    throw new FormatException("Invalid TAC sector palette");
                ink = edge;
                fill = area;
                stroke = float.Parse(reader.ReadLine(), CultureInfo.InvariantCulture);
            }
        }
        float radius;
        internal void Project(float pixels, float rotation)
        {
            rectTransform.localRotation = Quaternion.Euler(0, 0, rotation);
            if (radius == pixels) return;
            radius = pixels;
            rectTransform.sizeDelta = Vector2.one * (2 * (radius + stroke));
            SetVerticesDirty();
        }

        protected override void OnPopulateMesh(VertexHelper mesh)
        {
            mesh.Clear();
            if (radius <= 0) return;
            void Stroke(Vector2 a, Vector2 b)
            {
                var n = Vector2.Perpendicular(b - a).normalized * stroke;
                int j = mesh.currentVertCount;
                mesh.AddVert(a + n, ink, Vector2.zero);
                mesh.AddVert(b + n, ink, Vector2.zero);
                mesh.AddVert(b - n, ink, Vector2.zero);
                mesh.AddVert(a - n, ink, Vector2.zero);
                mesh.AddTriangle(j, j+1, j+2);
                mesh.AddTriangle(j, j+2, mesh.currentVertCount-1);
            }
            int count = Mathf.CeilToInt(half); // at most two degrees per segment
            mesh.AddVert(Vector2.zero, fill, Vector2.zero);
            var prev = Vector2.zero;
            int last = 0;
            for (int i = 0; i <= count; i++)
            {
                float angle = Mathf.Lerp(-half, half, (float)i / count) * Mathf.Deg2Rad;
                var p = new Vector2(Mathf.Sin(angle), Mathf.Cos(angle)) * radius;
                int j = mesh.currentVertCount;
                mesh.AddVert(p, fill, Vector2.zero);
                if (i > 0)
                {
                    mesh.AddTriangle(0, last, j);
                    Stroke(prev, p);
                }
                last = j;
                prev = p;
            }
            if (half < 180)
            {
                Stroke(Vector2.zero, prev);
                Stroke(Vector2.zero, new Vector2(-prev.x, prev.y));
            }
        }
    }


    // Main radar screen of the Huntsmen: heading-up tactical map with a radar warning overlay (director, r12a: "a proper RWR system ... overlaid over the game map,
    // the radar range should also be shown to be the max range of the hunstmen radar ... main radar contains all this information so we don't have to use the small
    // mini map ... our own looks and style but it needs to suit the vanilla game").
    // The objects are built by Editor/NukeOpsRadarMap.cs from Data/nx_screens_<aircraft>.json "radar_map"; this file has no look numbers: geometry is read from the
    // built objects (window, centre = Own, range ring radius = Ring_0), everything else from Canvas/NxHuntsmen/Params/radar_map.* (ScreenCrisp.ReadParams).
    // Game signals only (the game's own data, read, not re-derived):
    //   map picture       DynamicMap.mapImage's sprite (the level's MapSettings.MapImage); its size in metres = mapImage size / DynamicMap.mapDisplayFactor, centred on the
    //                     world origin as the game places its icons (global position x mapDisplayFactor). Processed once per map sprite into an auto-levelled emerald
    //                     texture with feathered borders. See HuntsmenMapDetail for the sampled relief overlay.
    //   units             DynamicMap.mapIcons (UnitMapIcon: unit, its map sprite, its tracked position as the game draws it = icon position / mapDisplayFactor; units the
    //                     player's faction knows), colour by DynamicMap.GetFactionMode; priority-layered (air over surface, hostile over friendly) with wide-zoom scaling & ground declutter
    //   range ring        a STEP of radar_map.range.steps (0 = Radar.GetRadarRange, which the builder sets from nx_stats_<aircraft>.json; without a radar the stats value written
    //                     by the builder). Two keys from the data file (range.key_closer / key_wider) step it; the step is kept across respawns and printed in the header
    //   radar warnings    Aircraft.onRadarWarning: emitter, detected (they see us: TRACK), isTarget (a ground emitter guiding a missile at us: GUIDE); else SEARCH
    //   launches          MissileWarning.knownMissiles (position, velocity, seeker mode; owner = the emitter that launched: LAUNCH)
    //   jamming           Unit.onJam on the own aircraft: line of bearing to the jammer
    //   emitter position  shown where the faction's tracking database has it (FactionHQ.trackingDatabase / TrackingInfo.GetPosition), else bearing only (inside the ring)
    //   notch             beam bearings (threat bearing +-90 deg) of the highest threat: derived, no game signal; the cue (line, chevrons) and the banner flash
    //                     (radar_map.notch.flash.*: rate, faster with a missile inbound, lit share of the cycle), one clock (Time.timeSinceLevelLoad) as the threat blink
    public sealed partial class HuntsmenRadarMap : MonoBehaviour
    {
        internal const string Section = "Cockpit Screens";
#if NXF_ARGUS
        // on by default on the Huntsman (director 2026-12-13). A new key, so an "off" saved under the old "(WIP)" key does not keep it off
        internal const string Key = "Custom radar screen";
        internal const string Description = "Use the Huntsman's own tactical radar map instead of the vanilla radar screen (on by default). Takes effect at once.";
        internal const bool Default = true;
#else
        internal const string Key = "Custom radar screen (WIP)";
        internal const string Description = "Use the work-in-progress custom tactical radar map instead of the vanilla radar screen (off by default). Takes effect at once.";
        internal const bool Default = false;
#endif
        static readonly List<HuntsmenRadarMap> Active = new List<HuntsmenRadarMap>();
        internal static bool UseCustom => Plugin.CustomRadarScreen != null && Plugin.CustomRadarScreen.Value && !Modes.Vanilla;
        internal static void OnSettingChanged()
        {
            for (int i = Active.Count - 1; i >= 0; i--)
            {
                if (Active[i] == null) { Active.RemoveAt(i); continue; }
                Active[i].ApplyMode();
            }
        }

        Aircraft ac;
        Dictionary<string, string> P;
        RectTransform win, mapRot, sym, notch, radarCone, rcFill, rcArc, rcRayL, rcRayR, hadesCone;
        Transform tcam, lcam, vanillaRadar, hdrRng;                      // the game's camera windows, vanilla radar disc, and custom header range label
        GameObject cue, nbox;                       // notch: the flashing line and chevrons, the banner
        Image nboxB, nboxF;
        Text ntext;
        bool notchShow, notchShowCue, notchFlash, notchIsIr;
        float notchHz;
        int notchPhase = -1;                        // -1 = not applied yet
        Transform rose, tpl;
        Sprite airIcon, shipIcon, groundIcon, buildingIcon, cargoIcon, vehicleIcon, pilotIcon;
        Image map;
        Sprite srcMapSprite, procSprite;
        Texture2D procTex;
        Vector2 c;                                  // own ship in window coordinates (x right, y down)
        float ringPx, next;
        float[] steps;                              // radar_map.range.steps in metres, 0 = the radar's own range
        int step, filterMode;
#if NXF_ARGUS
        PilotLayout activeLayout;
        bool preset;
        int savedStep;
        internal void Layout(PilotLayout layout, bool selected)
        {
            activeLayout = layout;
            if (selected != preset)
            {
                if (selected) savedStep = step;
                else step = savedStep;
                preset = selected;
                ApplyMode();
            }
            if (!selected) return;
            if (steps == null || steps.Length == 0) return;
            // Respect the bundle's ordered zoom stops. Zero denotes the native range.
            step = Mathf.Clamp(Mathf.RoundToInt(F("range.default_step")), 0, steps.Length - 1);
            for (int i = 0; i < steps.Length; i++)
            {
                if (layout == PilotLayout.A2A && steps[i] == 0) { step = i; break; }
                if (layout == PilotLayout.A2G || steps[i] <= 0) continue;
                if (steps[step] <= 0 || (layout == PilotLayout.LDG ? steps[i] < steps[step] : steps[i] > steps[step])) step = i;
            }
            next = 0;
        }
#endif
        static int stepKept = -1;                   // the chosen step survives a respawn (a new component)
        KeyCode kCloser, kWider, kFilter;
        bool terrainKeysOk = true;                  // review S1: the data keys of the terrain layer (map.*) were read; false = a prefab / data from before them: the layer stays off, nothing else
        bool procTerrainOk;                         // auto-level + edge-fade terrain processing keys present
        bool wideZoomKeysOk;                        // wide-zoom unit/threat declutter keys present
        string lastWhy, lastListTitle;              // review N6: the last "terrain not found" reason, compared instead of building the string every tick
        Func<KeyCode, bool> keyDown;                // UnityEngine.Input.GetKeyDown, bound by name (the plugin project does not reference the legacy input module); null = no keys
        string terrain = "";                        // what the log says about the terrain layer; logged when it or the step changes
        bool logDirty;
        readonly List<(RectTransform rt, float frac)> rings = new List<(RectTransform, float)>();
        readonly Dictionary<string, Text> tx = new Dictionary<string, Text>();
        readonly Dictionary<string, List<GameObject>> pools = new Dictionary<string, List<GameObject>>();
        readonly Dictionary<string, int> used = new Dictionary<string, int>();
        readonly List<Action> unsubscribe = new List<Action>();

        // per state, made once (the keys are built from the state name once, not per threat per tick): look from the data file
        sealed class Look { public Color col; public bool line, blink; public string word, thrKind; }
        readonly Look[] looks = new Look[States.Length];
        Look LookOf(string st)
        {
            int r = Array.IndexOf(States, st);
            return looks[r] ?? (looks[r] = new Look { col = Col($"threats.{st}.colour"), line = F($"threats.{st}.line") != 0f, blink = F($"threats.{st}.blink") != 0f, word = S($"threats.{st}.word"), thrKind = "T_thr_" + st });
        }
        // reused per tick (0 allocations in Frame at steady state)
        readonly List<(Thr t, string st, float brg, Vector2 p, bool known)> live = new List<(Thr, string, float, Vector2, bool)>();
        readonly List<(UnitMapIcon um, Vector2 p, int prio, bool isAir, bool isShip, FactionMode mode)> unitBuf = new List<(UnitMapIcon, Vector2, int, bool, bool, FactionMode)>();
        readonly List<Vector2> displayPoints = new List<Vector2>();
        readonly List<Rect> placedRects = new List<Rect>();
        readonly List<Unit> dropBuf = new List<Unit>();
        readonly Dictionary<Unit, string> codeOf = new Dictionary<Unit, string>();
        const int codeCap = 0x100;
        static readonly string[] CardIds = { "rmap.card.N", "rmap.card.E", "rmap.card.S", "rmap.card.W" };
        static readonly string[] LampNames = { "AIR", "GND", "SEA", "MSL", "JAM" };
        readonly int[] lampOn = { -1, -1, -1, -1, -1 };
        string[] ringIds;
        int rngKey = -1, lastB1 = -1, lastB2 = -1;
#if NXF_ARGUS
        TalosScope talosScope;
        SignatureMeter signatureMeter;

        TalosBus ActiveTalos()
        {
            var bus = TalosBus.Local;
            return bus != null && bus.Owns(ac) ? bus : null;
        }
        TalosBus BearingTalos() => TalosBus.PassiveFor(ac);
#endif
        float ringRange = -1f;
        string[] lstCodeId, lstBrgId, lstStId;
        string[] lstCode; int[] lstBrg; Look[] lstLook;

        sealed class Thr
        {
            public Unit u;
            public float seen = -1e9f, detected = -1e9f, target = -1e9f, launch = -1e9f;
#if !NXF_ARGUS
            public Vector3 lastPos;
            public bool hasLastPos, lastKnown;
#else
            public Vector3 heldPos;
            public float heldAt = -1e9f;
#endif
        }
        readonly Dictionary<Unit, Thr> thr = new Dictionary<Unit, Thr>();
        readonly Dictionary<Unit, float> jam = new Dictionary<Unit, float>();
        static readonly string[] States = { "memory", "search", "track", "guide", "launch" };

        // ------------------------------------------------------------------------------------------------ parameters
        readonly Dictionary<string, float> fc = new Dictionary<string, float>(); readonly Dictionary<string, Color> cc = new Dictionary<string, Color>();   // parsed once
        float F(string k) { if (fc.TryGetValue(k, out var c0)) return c0; if (P.TryGetValue("radar_map." + k, out var s) && float.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var v)) return fc[k] = v; throw new KeyNotFoundException("radar_map." + k); }
        string S(string k) { if (P.TryGetValue("radar_map." + k, out var s)) return s; throw new KeyNotFoundException("radar_map." + k); }
        Color Col(string k) { if (cc.TryGetValue(k, out var c0)) return c0; if (ColorUtility.TryParseHtmlString(S(k), out var col)) return cc[k] = col; throw new FormatException("radar_map." + k); }

        internal static void Attach(Component tacScreen, Transform root, Aircraft ac)
        {
            try
            {
                var w = root != null ? root.Find("radarmap") as RectTransform : null;
                if (w == null || ac == null || tacScreen.GetComponent<HuntsmenRadarMap>() != null) return;    // no radar map in this prefab: nothing to do
                var m = tacScreen.gameObject.AddComponent<HuntsmenRadarMap>();
                m.ac = ac; m.win = w; m.P = ScreenCrisp.ReadParams(root);
                m.tcam = tacScreen.transform.Find("Canvas/TargetCam"); m.lcam = tacScreen.transform.Find("Canvas/LandingCam");
                m.vanillaRadar = tacScreen.transform.Find("Canvas/Radar");
                m.hdrRng = root.Find("rmap.rng");
                m.mapRot = (RectTransform)(w.Find("MapRot") ?? w.Find("ScopeClip/MapRot"));
                m.map = m.mapRot.Find("Map").GetComponent<Image>();
                m.sym = (RectTransform)w.Find("Sym"); m.notch = (RectTransform)w.Find("Notch"); m.cue = m.notch.Find("Cue").gameObject; m.rose = w.Find("Rose"); m.tpl = w.Find("Templates");
                // Older bundles baked dark outlines into the icon templates. Disable
                // only the root image effects before pooling, leaving child text alone.
                if (m.tpl != null)
                    foreach (Transform template in m.tpl)
                    {
                        var edge = template.GetComponent<UnityEngine.UI.Outline>();
                        if (edge != null && template.GetComponent<Image>() != null) edge.enabled = false;
                    }
                m.radarCone = w.Find("RadarCone") as RectTransform;
                if (m.radarCone != null)
                {
                    m.rcFill = m.radarCone.Find("Fill") as RectTransform;
                    m.rcArc = m.radarCone.Find("Arc") as RectTransform;
                    m.rcRayL = m.radarCone.Find("RayL") as RectTransform;
                    m.rcRayR = m.radarCone.Find("RayR") as RectTransform;
                }
                m.hadesCone = w.Find("HadesCone") as RectTransform;
                var nb = w.Find("NotchBox"); m.nbox = nb.gameObject; m.nboxB = nb.Find("b").GetComponent<Image>(); m.nboxF = nb.Find("f").GetComponent<Image>();
                var own = (RectTransform)w.Find("Own");
                m.c = new Vector2(own.anchoredPosition.x, -own.anchoredPosition.y);
                var r0 = (RectTransform)w.Find("Ring_0");
                m.airIcon = m.tpl?.Find("AirIcon")?.GetComponent<Image>()?.sprite;
                m.shipIcon = m.tpl?.Find("ShipIcon")?.GetComponent<Image>()?.sprite;
                m.groundIcon = m.tpl?.Find("GroundIcon")?.GetComponent<Image>()?.sprite;
                m.buildingIcon = m.tpl?.Find("BuildingIcon")?.GetComponent<Image>()?.sprite;
                m.cargoIcon = m.tpl?.Find("CargoIcon")?.GetComponent<Image>()?.sprite;
                m.vehicleIcon = m.tpl?.Find("VehicleIcon")?.GetComponent<Image>()?.sprite;
                m.pilotIcon = m.tpl?.Find("PilotIcon")?.GetComponent<Image>()?.sprite;
                m.BindSectors(own, r0);
                m.ringPx = r0.sizeDelta.x / 2f;
                for (int i = 0; w.Find("Ring_" + i) is RectTransform ri; i++) m.rings.Add((ri, ri.sizeDelta.x / 2f / m.ringPx));
                m.ringIds = new string[m.rings.Count]; for (int i = 0; i < m.ringIds.Length; i++) m.ringIds[i] = "rmap.ring." + i;
                foreach (var t in w.GetComponentsInChildren<Text>(true)) if (t.name.StartsWith("rmap.", StringComparison.Ordinal)) m.tx[t.name] = t;
                m.tx.TryGetValue("rmap.notch", out m.ntext);
                var hr = root.Find("rmap.rng"); if (hr != null) m.tx[hr.name] = hr.GetComponent<Text>();
                m.F("update_s"); m.F("stats_range_m");                                                // fail early on a prefab without parameters
                try
                {
                    m.steps = m.S("range.steps").Split(',').Select(s => float.Parse(s, NumberStyles.Float, CultureInfo.InvariantCulture)).ToArray();
                    if (m.steps.Length == 0) throw new FormatException("radar_map.range.steps is empty");
                    m.step = Mathf.Clamp(stepKept >= 0 ? stepKept : Mathf.RoundToInt(m.F("range.default_step")), 0, m.steps.Length - 1);
                    m.kCloser = (KeyCode)Enum.Parse(typeof(KeyCode), m.S("range.key_closer")); m.kWider = (KeyCode)Enum.Parse(typeof(KeyCode), m.S("range.key_wider"));
                    m.keyDown = BindKeys();
                }
                catch (Exception e)
                {
                    m.steps = new[] { 0f }; m.step = 0; m.keyDown = null;
                    Plugin.Log.LogWarning("Huntsmen radar map: range zoom keys not in the prefab's data (" + e.Message + "); the radar's own range only, no zoom (the rest of the screen runs)");
                }
                try
                {
                    m.kFilter = (KeyCode)Enum.Parse(typeof(KeyCode), m.S("threats.filter_key"));
                    if (m.keyDown == null) m.keyDown = BindKeys();
                }
                catch { m.kFilter = KeyCode.None; }
                try { m.F("map.target_luma"); m.F("map.alpha_min"); m.F("map.alpha_max"); m.F("map.tint_gain_max"); m.F("map.sample_px"); m.Col("map.tint"); }
                catch (Exception e)
                {
                    m.terrainKeysOk = false;
                    Plugin.Log.LogWarning("Huntsmen radar map: terrain look keys not in the prefab's data (" + e.Message + "); the map picture stays hidden (the rest of the screen runs)");
                }
                try
                {
                    m.F("map.tex_px"); m.Col("map.sea_colour"); m.Col("map.land_colour"); m.F("map.lift_gamma");
                    m.F("map.low_pct"); m.F("map.high_pct"); m.F("map.min_span"); m.F("map.edge_fade_frac"); m.F("map.alpha");
                    m.procTerrainOk = true;
                }
                catch { m.procTerrainOk = false; }
                try
                {
                    m.F("units.zoom_ref_m"); m.F("units.zoom_max_m"); m.F("units.zoom_air_scale_min"); m.F("units.zoom_gnd_scale_min");
                    m.F("units.cluster_gnd_px"); m.F("units.gnd_alpha_wide");
                    m.F("threats.px"); m.F("threats.zoom_scale_min"); m.F("threats.label_w"); m.F("threats.label_h");
                    m.F("threats.label_pad_px"); m.F("threats.label_dx"); m.F("threats.label_dy");
                    m.wideZoomKeysOk = true;
                }
                catch { m.wideZoomKeysOk = false; }
                Action<Aircraft.OnRadarWarning> rw = m.OnWarning; ac.onRadarWarning += rw; m.unsubscribe.Add(() => ac.onRadarWarning -= rw);
                Action<Unit.JamEventArgs> jm = e => { if (e.jammingUnit != null) m.jam[e.jammingUnit] = Time.timeSinceLevelLoad; };
                ac.onJam += jm; m.unsubscribe.Add(() => ac.onJam -= jm);
                Active.Add(m);
                m.ApplyMode();
                Plugin.Log.LogInfo($"Huntsmen radar map: mode={(UseCustom ? "custom" : "vanilla")}, window {w.sizeDelta.x}x{w.sizeDelta.y}, ring {m.ringPx} px, {m.rings.Count} rings, range steps [{string.Join(",", m.steps)}] m, keys {(m.keyDown != null ? m.kCloser + " / " + m.kWider : "none")}, {m.P.Count(kv => kv.Key.StartsWith("radar_map.", StringComparison.Ordinal))} parameters");
            }
            catch (Exception e) { Plugin.Log.LogError("Huntsmen radar map: attach failed (window left static): " + e.Message); }
        }

        // a text field (the game's chat, a menu field: TextMeshPro or legacy) has the keyboard focus. Only called on the frame a range key went down, so it costs nothing otherwise.
        internal static bool TypingInField()
        {
            var es = UnityEngine.EventSystems.EventSystem.current;
            var go = es != null ? es.currentSelectedGameObject : null;
            if (go == null) return false;
            var tmp = go.GetComponent<TMPro.TMP_InputField>();
            if (tmp != null && tmp.isFocused) return true;
            var ui = go.GetComponent<InputField>();
            return ui != null && ui.isFocused;
        }

        static Func<KeyCode, bool> BindKeys()
        {
            try { return (Func<KeyCode, bool>)Delegate.CreateDelegate(typeof(Func<KeyCode, bool>), Type.GetType("UnityEngine.Input, UnityEngine.InputLegacyModule").GetMethod("GetKeyDown", new[] { typeof(KeyCode) })); }
            catch (Exception e) { Plugin.Log.LogWarning("Huntsmen radar map: range keys unavailable (" + e.Message + "); the default step stays"); return null; }
        }

        void FreeProcTerrain()
        {
            ClearDetail();
            if (procSprite != null) { Destroy(procSprite); procSprite = null; }
            if (procTex != null && procTex != keptTex) Destroy(procTex);
            procTex = null;
        }

#if NXF_ARGUS
        bool CustomVisible => UseCustom || preset;
#else
        bool CustomVisible => UseCustom;
#endif
        void ApplyMode()
        {
            bool custom = CustomVisible;
            bool camUp = (tcam != null && tcam.gameObject.activeInHierarchy) || (lcam != null && lcam.gameObject.activeInHierarchy);
            if (custom)
            {
                if (vanillaRadar != null && vanillaRadar.gameObject.activeSelf) vanillaRadar.gameObject.SetActive(false);
                if (win != null && win.gameObject.activeSelf != !camUp) win.gameObject.SetActive(!camUp);
                if (hdrRng != null && !hdrRng.gameObject.activeSelf) hdrRng.gameObject.SetActive(true);
                next = 0f;
            }
            else
            {
                if (win != null && win.gameObject.activeSelf) win.gameObject.SetActive(false);
                if (hdrRng != null && hdrRng.gameObject.activeSelf) hdrRng.gameObject.SetActive(false);
                if (vanillaRadar != null && vanillaRadar.gameObject.activeSelf != !camUp) vanillaRadar.gameObject.SetActive(!camUp);
            }
        }

        void OnDestroy()
        {
            Active.Remove(this);
            foreach (var u in unsubscribe) { try { u(); } catch { } }
            unsubscribe.Clear();
            FreeProcTerrain();
        }

        void OnWarning(Aircraft.OnRadarWarning w)
        {
            if (w.emitter == null) return;
            if (!thr.TryGetValue(w.emitter, out var t)) thr[w.emitter] = t = new Thr { u = w.emitter };
            float now = Time.timeSinceLevelLoad;
            t.seen = now;
            if (w.detected) t.detected = now;
            if (w.isTarget) t.target = now;
        }

        // ------------------------------------------------------------------------------------------------ pools of template clones in Sym
        GameObject Take(string kind)
        {
            if (!pools.TryGetValue(kind, out var list)) pools[kind] = list = new List<GameObject>();
            used.TryGetValue(kind, out int n);
            if (n >= list.Count)
            {
                bool airport = kind == "Airport" || kind == "AirportStrip";
                if (kind == "FieldFill" || kind == "FieldName")
                {
                    var obj = kind == "FieldFill"
                        ? new GameObject(kind, typeof(RectTransform), typeof(CanvasRenderer), typeof(FieldFootprint))
                        : Instantiate(tpl.Find("T_tgt/lab").gameObject);
                    var rt = (RectTransform)obj.transform;
                    rt.SetParent(sym, false);
                    obj.layer = sym.gameObject.layer;
                    rt.anchorMin = rt.anchorMax = new Vector2(0, 1);
                    rt.pivot = Vector2.one * .5f;
                    rt.localScale = Vector3.one;
                    rt.SetAsFirstSibling();
                    obj.GetComponent<Graphic>().raycastTarget = false;
                    list.Add(obj);
                }
                else
                {
                    var g = Instantiate(tpl.Find(airport ? "T_line" : kind).gameObject, sym, false);
                    if (airport)
                    {
                        g.transform.SetAsFirstSibling();
                        ((RectTransform)g.transform).sizeDelta = new Vector2(1, kind == "AirportStrip" ? 2f : 1f);
                    }
                    g.name = kind + "_" + list.Count;
                    list.Add(g);
                }
            }
            var go = list[n]; used[kind] = n + 1;
            if (!go.activeSelf) go.SetActive(true);
            return go;
        }
        void EndFrame() { foreach (var kv in pools) { used.TryGetValue(kv.Key, out int n); for (int i = n; i < kv.Value.Count; i++) if (kv.Value[i].activeSelf) kv.Value[i].SetActive(false); } used.Clear(); }

        void Set(string id, string text, Color? col = null)
        {
            if (!tx.TryGetValue(id, out var t)) return;
            if (string.IsNullOrEmpty(text)) { if (t.gameObject.activeSelf) t.gameObject.SetActive(false); return; }
            if (!t.gameObject.activeSelf) t.gameObject.SetActive(true);
            HuntsmenTextFit.Apply(t, id, text);
            if (col.HasValue) t.color = col.Value;
        }
        static void Put(RectTransform r, Vector2 p) => r.anchoredPosition = new Vector2(p.x, -p.y);

        // ------------------------------------------------------------------------------------------------ frame
        float hdg, mpp;
        Vector3 g0;
        Vector2 ToWin(Vector3 global)                    // global position -> window px, heading up, own ship at c
        {
            float dx = global.x - g0.x, dz = global.z - g0.z, a = hdg * Mathf.Deg2Rad;
            float x = dx * Mathf.Cos(a) - dz * Mathf.Sin(a), y = dx * Mathf.Sin(a) + dz * Mathf.Cos(a);
            return new Vector2(c.x + x / mpp, c.y - y / mpp);
        }
        // heading from the forward vector on the horizontal plane (euler yaw jumps by 180 deg when the aircraft passes the vertical or flies inverted)
        static float Heading(Transform t) { var f = t.forward; return Mathf.Repeat(Mathf.Atan2(f.x, f.z) * Mathf.Rad2Deg, 360f); }
        void Turn() { mapRot.localRotation = Quaternion.Euler(0f, 0f, hdg); if (rose != null) rose.localRotation = Quaternion.Euler(0f, 0f, hdg); }
        float Bearing(Vector3 global) => Mathf.Repeat(Mathf.Atan2(global.x - g0.x, global.z - g0.z) * Mathf.Rad2Deg, 360f);
        Vector2 OnBearing(float brg, float px) { float a = (brg - hdg) * Mathf.Deg2Rad; return new Vector2(c.x + Mathf.Sin(a) * px, c.y - Mathf.Cos(a) * px); }

        void Line(string kind, Vector2 a, Vector2 b, Color col)
        {
            var r = (RectTransform)Take(kind).transform;
            var d = b - a;
            Put(r, a); r.sizeDelta = new Vector2(d.magnitude, r.sizeDelta.y);
            r.localRotation = Quaternion.Euler(0f, 0f, -Mathf.Atan2(d.y, d.x) * Mathf.Rad2Deg);
            var im = r.GetComponent<Image>(); im.color = col;
        }

        string StateOf(Thr t, float now)
        {
            float eL = t.launch + F("threats.launch.hold_s");
            float eG = t.target + F("threats.guide.hold_s");
            float eT = t.detected + F("threats.track.hold_s");
            float eS = t.seen + F("threats.search.hold_s");
            if (now < eL) return "launch";
            if (now < eG) return "guide";
            if (now < eT) return "track";
            if (now < eS) return "search";
            float eMax = Mathf.Max(Mathf.Max(eL, eG), Mathf.Max(eT, eS));
            if (now < eMax + F("threats.memory.hold_s")) return "memory";
            return null;
        }
        string Code(Unit u)
        {
            if (codeOf.TryGetValue(u, out var cached)) return cached;
            var d = u.definition;
            string s = d == null ? "RDR" : (!string.IsNullOrEmpty(d.code) ? d.code : d.unitName ?? "").ToUpperInvariant();
            if (codeOf.Count > codeCap) codeOf.Clear();
            return codeOf[u] = s;                                        // once per unit, not an upper-cased string per tick
        }

        bool OverlapsPlaced(Rect r, float pad)
        {
            float x0 = r.xMin - pad, y0 = r.yMin - pad, x1 = r.xMax + pad, y1 = r.yMax + pad;
            for (int i = 0; i < placedRects.Count; i++)
            {
                var o = placedRects[i];
                if (x0 < o.xMax && o.xMin < x1 && y0 < o.yMax && o.yMin < y1) return true;
            }
            return false;
        }

        bool PlaceLabel(RectTransform parentR, Text lab, Vector2 anchor, float w, float h, float dx, float dy, float pad, bool forceShow)
        {
            float winW = win.sizeDelta.x, winH = win.sizeDelta.y;
            float rx = parentR.sizeDelta.x * 0.5f, ry = parentR.sizeDelta.y * 0.5f;
            bool picked = false;
            int bestSx = 0, bestSy = 0;
            bool hasInBounds = false;
            int fbSx = 0, fbSy = 0;
            // Try 4 quadrants around the symbol: right-top, left-top, right-bottom, left-bottom
            for (int sy = 0; sy < 2 && !picked; sy++)
            {
                float oy = sy == 0 ? dy : -dy;
                float topY = sy == 0 ? anchor.y + oy : anchor.y + oy - h;
                for (int sx = 0; sx < 2 && !picked; sx++)
                {
                    float ox = sx == 0 ? dx : -dx;
                    float leftX = sx == 0 ? anchor.x + ox : anchor.x + ox - w;
                    bool inB = leftX >= 0f && topY >= 0f && leftX + w <= winW && topY + h <= winH;
                    if (!inB) continue;
                    if (!hasInBounds) { hasInBounds = true; fbSx = sx; fbSy = sy; }
                    var cand = new Rect(leftX, topY, w, h);
                    if (!OverlapsPlaced(cand, pad))
                    {
                        picked = true; bestSx = sx; bestSy = sy;
                        placedRects.Add(cand);
                    }
                }
            }
            if (!picked && !forceShow)
            {
                if (lab.gameObject.activeSelf) lab.gameObject.SetActive(false);
                return false;
            }
            if (!picked) { bestSx = fbSx; bestSy = fbSy; }
            if (!lab.gameObject.activeSelf) lab.gameObject.SetActive(true);
            var labRt = (RectTransform)lab.transform;
            bool left = bestSx == 1, bot = bestSy == 1;
            labRt.pivot = new Vector2(left ? 1f : 0f, bot ? 0f : 1f);
            lab.alignment = bot ? (left ? TextAnchor.LowerRight : TextAnchor.LowerLeft) : (left ? TextAnchor.UpperRight : TextAnchor.UpperLeft);
            labRt.anchoredPosition = new Vector2(rx + (left ? -dx : dx), -(ry + (bot ? -dy : dy)));
            return true;
        }

        readonly List<TacRadarSector> sectors = new List<TacRadarSector>();

        void BindSectors(RectTransform own, RectTransform ring)
        {
            var field = typeof(Radar).GetField("radarCone", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
            if (field == null) return;
            var main = SideRadarLink.MainOf(ac);
            foreach (var radar in ac.GetComponentsInChildren<Radar>(true))
            {
                if (radar != main && !radar.name.StartsWith(SideRadarLink.Prefix, StringComparison.Ordinal)) continue;
                var go = new GameObject("TAC " + radar.name, typeof(RectTransform), typeof(TacRadarSector));
                go.layer = win.gameObject.layer;
                go.SetActive(false);
                var sector = go.GetComponent<TacRadarSector>();
                sector.raycastTarget = false;
                sector.sensor = radar;
                sector.LoadStyle();
                float angle = (float)field.GetValue(radar);
                sector.half = angle > 0 ? Mathf.Min(180, angle) : 180;
                var rt = sector.rectTransform;
                rt.SetParent(win, false);
                rt.anchorMin = own.anchorMin;
                rt.anchorMax = own.anchorMax;
                rt.anchoredPosition = own.anchoredPosition;
                rt.SetSiblingIndex(ring.GetSiblingIndex());
                sectors.Add(sector);
            }
            if (radarCone != null) radarCone.gameObject.SetActive(false);
        }

        // After SideRadarLink.Update, independent of the slower terrain/contact refresh.
        void LateUpdate()
        {
            if (ac == null || win == null || !CustomVisible || !win.gameObject.activeInHierarchy) return;
            bool on = mpp > 0 && ac.radar != null && ac.radar.activated && ac.radar.IsOperational() && ac.radar.isActiveAndEnabled;
            foreach (var sector in sectors)
            {
                var r = sector.sensor;
                var scan = on && r != null && r.isActiveAndEnabled && r.activated && r.IsOperational() ? r.GetScanPoint() : null;
                float radius = scan != null ? r.GetRadarRange() / mpp : 0;
                if (sector.gameObject.activeSelf != (radius > 0)) sector.gameObject.SetActive(radius > 0);
                if (radius > 0) sector.Project(radius, hdg - Heading(scan));
            }
        }


        // Both keyboard and flight menu use the same range limits and clutter modes.
        internal void AdjustMap(int delta)
        {
            if (delta == 0)
            {
                filterMode = F("threats.filter_search_on_lock") != 0f ? (filterMode >= 2 ? 0 : filterMode + 1) : (filterMode == 0 ? 1 : 0);
            }
            else
            {
                int n = Mathf.Clamp(step + delta, 0, steps.Length - 1);
                if (n == step) return;
                step = stepKept = n;
                logDirty = true;
            }
            next = 0f;
        }

        void Update()
        {
            if (ac == null || win == null || steps == null || !CustomVisible) return;
            // one continuous display (DEC-0401): the radar field is wider than a camera window, so the map is hidden while one is open (no cut labels beside it);
            // threat memory and the rest of this Update keep running
            bool camUp = (tcam != null && tcam.gameObject.activeInHierarchy) || (lcam != null && lcam.gameObject.activeInHierarchy);
            if (win.gameObject.activeSelf == camUp) win.gameObject.SetActive(!camUp);
            float now = Time.timeSinceLevelLoad;
            hdg = Heading(ac.transform); Turn();                         // map and rose turn every frame (the vanilla map does); symbols at update_s
            NotchPhase(now);                                             // the flash runs every frame, whatever update_s
            if (keyDown != null && GameManager.IsLocalAircraft(ac) && !DynamicMap.mapMaximized)
            {
                try
                {
                    if (steps.Length > 1)
                    {
                        int d = keyDown(kWider) ? 1 : keyDown(kCloser) ? -1 : 0;
                        if (d != 0 && TypingInField()) d = 0;                              // review S2: [ and ] typed in the chat or a menu field are not range keys
                        if (d != 0) AdjustMap(d);
                    }
                    if (kFilter != KeyCode.None && keyDown(kFilter) && !TypingInField()) AdjustMap(0);
                }
                catch (Exception e) { keyDown = null; Plugin.Log.LogWarning("Huntsmen radar map: range keys off (" + e.Message + ")"); }
            }
            if (!camUp) PumpDetail();
            if (Time.unscaledTime < next) return;
            try
            {
                next = Time.unscaledTime + F("update_s");
                Frame(now);
            }
            catch (Exception e) { Plugin.Log.LogError("Huntsmen radar map: " + e.Message); next = Time.unscaledTime + 1f; }       // an error is logged at most once a second
        }

        void Frame(float now)
        {
            hdg = Heading(ac.transform);
            g0 = ac.GlobalPosition().AsVector3();
            float range = steps[step];                                   // a step of the data file; 0 = the radar's own range
            if (range <= 0f) range = ac.radar != null ? ac.radar.GetRadarRange() : 0f;
            if (range <= 0f) range = F("stats_range_m");
            mpp = range / ringPx;
            float unit = F("range.unit_m");
            string u = S("range.unit");
            int rk = Mathf.RoundToInt(range / unit);
            if (rk != rngKey) { rngKey = rk; Set("rmap.rng", S("header.prefix") + rk + " " + u); }             // written when the number changes
            if (range != ringRange) { ringRange = range; for (int i = 0; i < rings.Count; i++) Set(ringIds[i], (range * rings[i].frac / unit).ToString("0.#", CultureInfo.InvariantCulture)); }
            // map picture and rose: turned heading-up about the own ship
            var dm = SceneSingleton<DynamicMap>.i;
            Turn();
            var src = dm != null && dm.mapImage != null && dm.mapDisplayFactor > 0f ? dm.mapImage.GetComponent<Image>() : null;
            if (terrainKeysOk && src != null && src.sprite != null)
            {
                var mr = (RectTransform)map.transform;
                if (srcMapSprite != src.sprite) { srcMapSprite = src.sprite; TerrainLook(src.sprite); }
                var spanM = dm.mapImage.GetComponent<RectTransform>().sizeDelta / dm.mapDisplayFactor;
                if (spanM.x > 0 && spanM.y > 0) DetailRange(spanM, range);
                mr.sizeDelta = spanM / mpp;                                   // one quad: the picture is not redrawn, only moved at update_s and turned every frame
                mr.anchoredPosition = new Vector2(-g0.x / mpp, -g0.z / mpp);
                map.enabled = true;
            }
            else
            {
                map.enabled = false;
                if (slopes != null) slopes.enabled = false;
                if (contours != null) contours.enabled = false;
                string why = !terrainKeysOk ? "terrain look keys missing from the prefab's data" : dm == null ? "no DynamicMap" : dm.mapImage == null ? "DynamicMap.mapImage is null" : src == null ? "mapImage has no Image" : dm.mapDisplayFactor <= 0f ? "mapDisplayFactor not set" : "the Image has no sprite";
                if ((object)lastWhy != (object)why) { lastWhy = why; terrain = "not found: " + why; logDirty = true; }       // the reasons are literals: a reference compare, no string built per tick (review N6)
            }
            float inset = F("rose.cardinal_inset_px");
            for (int i = 0; i < CardIds.Length; i++) if (tx.TryGetValue(CardIds[i], out var ct)) Put((RectTransform)ct.transform, OnBearing(i * 90f, ringPx - inset));
            if (sectors.Count == 0 && radarCone != null)
            {
                bool radarOn = ac.radar != null && ac.radar.activated;
                if (radarCone.gameObject.activeSelf != radarOn) radarCone.gameObject.SetActive(radarOn);
                if (radarOn)
                {
                    float rRange = ac.radar.GetRadarRange();
                    if (rRange <= 0f) rRange = F("stats_range_m");
                    float rPx = rRange / mpp;
                    if (rcFill != null) rcFill.sizeDelta = new Vector2(2f * rPx, 2f * rPx);
                    if (rcArc != null) rcArc.sizeDelta = new Vector2(2f * rPx, 2f * rPx);
                    if (rcRayL != null) rcRayL.sizeDelta = new Vector2(rcRayL.sizeDelta.x, rPx);
                    if (rcRayR != null) rcRayR.sizeDelta = new Vector2(rcRayR.sizeDelta.x, rPx);
                }
            }
            if (hadesCone != null)
            {
                bool hasHades = HadesDefence.ByAircraft.TryGetValue(ac, out var hd) && hd != null;
                if (hadesCone.gameObject.activeSelf != hasHades) hadesCone.gameObject.SetActive(hasHades);
                if (hasHades)
                {
                    float hr = hd.Cfg != null && hd.Cfg.limits.maxRange > 0f ? hd.Cfg.limits.maxRange : F("hades.range_m");
                    float rPx = hr / mpp;
                    hadesCone.sizeDelta = new Vector2(2f * rPx, 2f * rPx);
                }
            }
            float zoomT = 0f;
            if (wideZoomKeysOk)
            {
                float zRef = F("units.zoom_ref_m"), zMax = F("units.zoom_max_m");
                zoomT = Mathf.Clamp01((range - zRef) / Mathf.Max(1f, zMax - zRef));
            }
            placedRects.Clear();
            airportExclusions.Clear();
            Units(dm, zoomT);
            var wm = ac.weaponManager;
            var wst = wm != null ? wm.currentWeaponStation : null;
            var tgt = wst != null ? wst.GetStationTarget() : null;
            if (tgt != null && !tgt.disabled && tpl.Find("T_tgt") != null)
            {
                HuntsmenContacts.Current(ac, tgt, out Vector3 tp3);
                Vector2 tp = ToWin(tp3);
                if ((tp - c).magnitude > ringPx) tp = c + (tp - c).normalized * ringPx;
                var tr = (RectTransform)Take("T_tgt").transform;
                Put(tr, tp);
                var lab = tr.Find("lab").GetComponent<Text>();
                string rngTxt = (Vector3.Distance(g0, tp3) / unit).ToString("0.0", CultureInfo.InvariantCulture) + " " + u;
                HuntsmenTextFit.Apply(lab, "rmap.tgt.lab", rngTxt);
                if (wideZoomKeysOk)
                    PlaceLabel(tr, lab, tp, F("threats.label_w"), F("threats.label_h"), F("threats.label_dx"), F("threats.label_dy"), F("threats.label_pad_px"), true);
            }
            Threats(now, zoomT);
            placedRects.AddRange(airportExclusions);
            DrawAirports(dm, range);
            EndFrame();
            if (logDirty)
            {
                logDirty = false;
                Plugin.Log.LogInfo($"Huntsmen radar map: range step {step + 1}/{steps.Length} = {range / unit:0.#} {u} ({mpp:0} m per px); terrain layer {terrain}");
            }
        }

        // One-time terrain preparation per level: percentile auto-level + gamma lift into a sea-to-land emerald ramp + smooth border fade so dark maps (e.g. terrain2_map at 0.05 lum) lift cleanly and no square world edge shows.
        void TerrainLook(Sprite sp)
        {
            FreeProcTerrain();
            try
            {
                if (ReuseTerrain(sp)) return;
                int n = Mathf.RoundToInt(F("map.sample_px"));
                var rt = RenderTexture.GetTemporary(n, n, 0, RenderTextureFormat.ARGB32);
                var prev = RenderTexture.active;
                Texture2D rb = null;
                float[] lums = new float[n * n];
                float sum = 0f;
                try                                                                // review N5: the active render texture is always put back and the temporary one released
                {
                    Graphics.Blit(sp.texture, rt);
                    RenderTexture.active = rt;
                    rb = new Texture2D(n, n, TextureFormat.RGBA32, false);
                    rb.ReadPixels(new Rect(0, 0, n, n), 0, 0);
                    RenderTexture.active = prev;
                    var sPx = rb.GetPixels();
                    for (int i = 0; i < sPx.Length; i++) { float l = sPx[i].grayscale * sPx[i].a; lums[i] = l; sum += l; }
                }
                finally
                {
                    RenderTexture.active = prev; RenderTexture.ReleaseTemporary(rt);
                    if (rb != null) Destroy(rb);
                }
                float lum = sum / (n * n);
                if (procTerrainOk)
                {
                    Array.Sort(lums);
                    int last = lums.Length - 1;
                    float pLow = lums[Mathf.Clamp(Mathf.RoundToInt(last * F("map.low_pct")), 0, last)];
                    float pHigh = lums[Mathf.Clamp(Mathf.RoundToInt(last * F("map.high_pct")), 0, last)];
                    float span = Mathf.Max(pHigh - pLow, F("map.min_span"));
                    float gamma = F("map.lift_gamma");
                    float fade = F("map.edge_fade_frac");
                    Color seaCol = Col("map.sea_colour"), landCol = Col("map.land_colour");
                    int tSz = TerrainResolution(sp.texture, Mathf.RoundToInt(F("map.tex_px")));
                    var prt = RenderTexture.GetTemporary(tSz, tSz, 0, RenderTextureFormat.ARGB32);
                    bool steps8 = Stepwise(tSz);
                    try
                    {
                        Graphics.Blit(sp.texture, prt);
                        if (!steps8) {
                        RenderTexture.active = prt;
                        procTex = new Texture2D(tSz, tSz, TextureFormat.RGBA32, true) { wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Bilinear };
                        procTex.ReadPixels(new Rect(0, 0, tSz, tSz), 0, 0, false);
                        RenderTexture.active = prev;
                        }
                    }
                    finally { RenderTexture.active = prev; if (!steps8) RenderTexture.ReleaseTemporary(prt); }
                    tintSource = sp.texture;
                    if (steps8) StartRead(prt, px => QueueTint(px, tSz, seaCol, landCol, pLow, span, gamma, fade));
                    else QueueTint(procTex.GetPixels32(), tSz, seaCol, landCol, pLow, span, gamma, fade);
                    map.sprite = sp;
                    map.color = Col("map.tint");
                    terrain = $"found: sprite '{sp.name}' {sp.texture.width}x{sp.texture.height}, mean {lum:0.00} (pLow {pLow:0.00}..pHigh {pHigh:0.00}) -> queued {tSz}px, edgeFade {fade:0.00}";
                }
                else
                {
                    map.sprite = sp;
                    var t = Col("map.tint");
                    float need = F("map.target_luma") / Mathf.Max(lum, Mathf.Epsilon) / Mathf.Max(t.grayscale, Mathf.Epsilon);
                    float a = Mathf.Clamp(need, F("map.alpha_min"), F("map.alpha_max"));
                    float boost = Mathf.Clamp(need / a, 1f, F("map.tint_gain_max"));
                    map.color = new Color(Mathf.Min(1f, t.r * boost), Mathf.Min(1f, t.g * boost), Mathf.Min(1f, t.b * boost), a);
                    terrain = $"found: sprite '{sp.name}' {sp.texture.width}x{sp.texture.height}, mean luminance {lum:0.00} -> alpha {a:0.00}, tint x{boost:0.00}";
                }
            }
            catch (Exception e) { map.sprite = sp; terrain = $"found: sprite '{sp.name}', terrain prep failed ({e.Message}); look as built"; }
            lastWhy = null; logDirty = true;
        }

        // Approximate footprint of paved surfaces, in field-relative metres.
        // Keeping the anchor live also handles floating-origin shifts.
        sealed class AirportPlan
        {
            internal Transform anchor;
            internal Airbase source;
            internal readonly List<(Vector2 a, Vector2 b)> strips = new List<(Vector2, Vector2)>();
            internal readonly List<Vector2> hull = new List<Vector2>();
            internal float radius;

            void Append(Vector2 p, int start)
            {
                while (hull.Count >= start + 2)
                {
                    var a = hull[hull.Count - 2];
                    var b = hull[hull.Count - 1] - a;
                    var d = p - a;
                    if (b.x * d.y > b.y * d.x) break;
                    hull.RemoveAt(hull.Count - 1);
                }
                hull.Add(p);
            }

            internal AirportPlan(Airbase field)
            {
                source = field;
                anchor = field.center != null ? field.center : field.transform;
                var origin = anchor.position;
                Vector2 Flat(Vector3 p) => new Vector2(p.x - origin.x, p.z - origin.z);
                var pts = new List<Vector2>();
                foreach (var strip in field.runways)
                {
                    if (strip == null || strip.Start == null || strip.End == null) continue;
                    var a = Flat(strip.Start.position);
                    var b = Flat(strip.End.position);
                    if ((a - b).sqrMagnitude < 1f) continue;
                    strips.Add((a, b));
                    var side = Vector2.Perpendicular((b - a).normalized) * (strip.GetWidth() * 0.5f);
                    pts.Add(a - side); pts.Add(a + side); pts.Add(b - side); pts.Add(b + side);
                }
                if (strips.Count == 0) return;
                var network = field.GetTaxiNetwork();
                if (network?.roads != null)
                    foreach (var road in network.roads)
                        if (road?.points != null)
                            foreach (var point in road.points) pts.Add(Flat(point.ToLocalPosition()));
                foreach (var p in pts) radius = Mathf.Max(radius, p.magnitude);
                pts.Sort((a,b) => a.x == b.x ? a.y.CompareTo(b.y) : a.x.CompareTo(b.x));
                foreach (var p in pts) Append(p, 0);
                int split = hull.Count - 1;
                for (int i = pts.Count - 2; i >= 0; i--) Append(pts[i], split);
                hull.RemoveAt(hull.Count - 1);
            }
        }

        readonly List<AirportPlan> airports = new List<AirportPlan>();
        readonly List<Rect> airportExclusions = new List<Rect>();
        DynamicMap airportMap;

        void DrawAirports(DynamicMap dm, float range)
        {
            if (dm == null) return;
            if (airportMap != dm)
            {
                airportMap = dm;
                airports.Clear();
                foreach (var field in UnityEngine.Object.FindObjectsByType<Airbase>(FindObjectsSortMode.None))
                {
                    if (field.AttachedAirbase || field.runways == null) continue;
                    try { airports.Add(new AirportPlan(field)); }
                    catch (Exception ex) { Plugin.Log.LogWarning($"Skipping airport outline {field.name}: {ex.Message}"); }
                }
            }
            float size = F("units.px");
            placedRects.Add(new Rect(c - Vector2.one * size, Vector2.one * (2 * size)));
            foreach (var plan in airports)
            {
                if (plan.anchor == null || plan.strips.Count == 0) continue;
                var offset = plan.anchor.position - ac.transform.position;
                var origin = g0 + offset;
                var p = ToWin(origin);
                float radius = plan.radius / mpp;
                if (p.x < -radius || p.y < -radius || p.x > win.sizeDelta.x + radius || p.y > win.sizeDelta.y + radius) continue;
                Vector2 Project(Vector2 point) => ToWin(origin + new Vector3(point.x, 0f, point.y));
                if (!plan.source) continue;
                var hq = plan.source.CurrentHQ;
                var mode = hq ? DynamicMap.GetFactionMode(hq) : default;
                var ink = Col(!hq ? "units.neutral" : mode == FactionMode.Friendly ? "units.friendly" :
                              mode == FactionMode.Enemy ? "units.hostile" : "units.neutral");
                ink = Color.Lerp(ink, Color.white, .22f);
                if (radius * 2 > size && plan.hull.Count > 2)
                {
                    var fill = Take("FieldFill").GetComponent<FieldFootprint>();
                    fill.Draw(plan.hull, p, hdg, mpp, ink, radius);
                    var edge = ink;
                    edge.a = .83f;
                    var prev = Project(plan.hull[plan.hull.Count - 1]);
                    foreach (var corner in plan.hull)
                    {
                        var next = Project(corner);
                        if ((next - prev).sqrMagnitude < .25f) continue;
                        Line("Airport", prev, next, edge);
                        prev = next;
                    }
                    foreach (var strip in plan.strips)
                        Line("AirportStrip", Project(strip.a), Project(strip.b), Color.Lerp(ink, Color.white, .62f));
                }
                else
                {
                    // Open diamond with a runway bar, distinct from a moving unit.
                    var x = Vector2.right * size * .49f;
                    var y = Vector2.up * size * .49f;
                    Line("Airport", p-x, p-y, ink); Line("Airport", p-y, p+x, ink);
                    Line("Airport", p+x, p+y, ink); Line("Airport", p+y, p-x, ink);
                    Line("Airport", p-y*.53f, p+y*.53f, ink);
                }
                var name = plan.source.SavedAirbase?.DisplayName;
                if (wideZoomKeysOk && range <= F("units.zoom_ref_m") && !string.IsNullOrWhiteSpace(name) && tpl.Find("T_tgt/lab") != null)
                {
                    var label = Take("FieldName").GetComponent<Text>();
                    label.text = name;
                    label.color = ink;
                    label.supportRichText = false;
                    float height = F("threats.label_h");
                    float pad = F("threats.label_pad_px");
                    label.fontSize = Mathf.Max(1, Mathf.RoundToInt(height - pad));
                    label.resizeTextForBestFit = false;
                    label.horizontalOverflow = HorizontalWrapMode.Overflow;
                    label.verticalOverflow = VerticalWrapMode.Overflow;
                    float width = Mathf.Ceil(label.preferredWidth) + 2;
                    float dy = Mathf.Max(height / 2, radius + pad);
                    var box = new Rect(p.x-width/2, p.y+dy, width, height);
                    if (OverlapsPlaced(box, pad) || box.yMax > win.sizeDelta.y)
                        box.y = p.y-dy-box.height;
                    if (box.xMin < 0 || box.xMax > win.sizeDelta.x || box.yMin < 0 ||
                        box.yMax > win.sizeDelta.y || OverlapsPlaced(box, pad))
                        label.gameObject.SetActive(false);
                    else
                    {
                        placedRects.Add(box);
                        label.alignment = TextAnchor.MiddleCenter;
                        label.rectTransform.sizeDelta = box.size;
                        Put(label.rectTransform, box.center);
                    }
                }
            }
        }

        void Units(DynamicMap dm, float zoomT)
        {
            if (dm == null || dm.mapIcons == null || dm.mapDisplayFactor <= 0f) return;
            int max = Mathf.RoundToInt(F("units.max"));
            float px = F("units.px"), alpha = F("units.alpha");
            float airScale = wideZoomKeysOk ? Mathf.Lerp(1f, F("units.zoom_air_scale_min"), zoomT) : 1f;
            float gndScale = wideZoomKeysOk ? Mathf.Lerp(1f, F("units.zoom_gnd_scale_min"), zoomT) : 1f;
            float gndAlpha = wideZoomKeysOk ? Mathf.Lerp(alpha, F("units.gnd_alpha_wide"), zoomT) : alpha;
            // Keep the prefab spacing parameter, but never collapse neighbours into one symbol.
            float spacing = wideZoomKeysOk ? Mathf.Min(px * gndScale, F("units.cluster_gnd_px")) : 0f;
            Color fr = Col("units.friendly"), ho = Col("units.hostile"), ne = Col("units.neutral");

            unitBuf.Clear();
            foreach (var mi in dm.mapIcons)
            {
                var um = mi as UnitMapIcon;
                if (um == null || um.unit == null || um.unit == ac || um.unit.disabled || um.unit is Missile || !um.gameObject.activeSelf || um.iconImage == null) continue;
                var lp = um.iconImage.transform.localPosition;
                var gp = new Vector3(lp.x / dm.mapDisplayFactor, 0f, lp.y / dm.mapDisplayFactor);        // where the game draws it (its tracked position)
                var p = ToWin(gp);
                if (p.x < 0f || p.y < 0f || p.x > win.sizeDelta.x || p.y > win.sizeDelta.y) continue;
                var mode = DynamicMap.GetFactionMode(um.unit.NetworkHQ);
                bool isAir = um.unit is Aircraft;
#if NXF_ARGUS
                if (preset &&
                    ((activeLayout == PilotLayout.A2A && !isAir) || (activeLayout == PilotLayout.A2G && isAir))) continue;
#endif
                bool isShip = um.unit is Ship;
                int prio = isAir ? (mode == FactionMode.Enemy ? 2 + 2 : (mode == FactionMode.Friendly ? 2 + 1 : 2))
                                 : (mode == FactionMode.Enemy ? 2 : (mode == FactionMode.Friendly ? 1 : 0));
                unitBuf.Add((um, p, prio, isAir, isShip, mode));
            }
            // Stable insertion sort ascending by priority so airborne hostile units ALWAYS draw on top of ground clutter
            for (int i = 1; i < unitBuf.Count; i++)
            {
                var it = unitBuf[i]; int j = i - 1;
                while (j >= 0 && it.prio < unitBuf[j].prio) { unitBuf[j + 1] = unitBuf[j]; j--; }
                unitBuf[j + 1] = it;
            }
            // Reserve space for aircraft and ships before filling the pool with ground icons.
            int remaining = max;
            for (int i = 0; i < unitBuf.Count; i++)
                if (unitBuf[i].isAir || unitBuf[i].isShip) remaining--;
            int count = 0;
            for (int i = 0; i < unitBuf.Count && count < max; i++)
            {
                var item = unitBuf[i];
                if (!item.isAir && !item.isShip)
                {
                    if (remaining <= 0) continue;
                    remaining--;
                }
                unitBuf[count++] = item;
            }
            SpaceGroundIcons(count, spacing, win.sizeDelta);
#if NXF_ARGUS
            var talosBus = ActiveTalos();
#endif
            for (int i = 0; i < count; i++)
            {
                var it = unitBuf[i];
                var r = (RectTransform)Take("T_unit").transform;
                var im = r.GetComponent<Image>();
                // Unity's overrideSprite getter returns the active artwork, including runtime overrides.
                var native = it.um.iconImage.overrideSprite;
                if (native == null) native = it.um.iconImage.sprite;
                im.sprite = native != null ? native : FallbackIcon(it.um.unit);
                im.preserveAspect = true;
                var col = it.mode == FactionMode.Friendly ? fr : it.mode == FactionMode.Enemy ? ho : ne;
                col.a *= it.isAir ? alpha : gndAlpha;
#if NXF_ARGUS
                if (!it.isAir && talosBus != null)
                {
                    var local = it.um.iconImage.transform.localPosition;
                    var known = new Vector3(local.x / dm.mapDisplayFactor, talosBus.Talos.Isolated.Position.y,
                        local.y / dm.mapDisplayFactor);
                    if (talosBus.DimOnMap(it.um.unit, known)) col.a *= TalosBus.MapDimAlpha;
                }
#endif
                im.color = col;
                float size = px * (it.isAir ? airScale : gndScale);
                // Only compress symbols still touching after layout. Keep the
                // normal wide-range artwork size as a legibility floor.
                if (!it.isAir && !it.isShip && spacing > 0f)
                {
                    float gap = spacing;
                    for (int j = 0; j < count; j++)
                        if (i != j && !unitBuf[j].isAir && !unitBuf[j].isShip)
                            gap = Mathf.Min(gap, Vector2.Distance(displayPoints[i], displayPoints[j]));
                    size = Mathf.Lerp(px * F("units.zoom_gnd_scale_min"), size, gap / spacing);
                }
                r.sizeDelta = new Vector2(size, size);
                Put(r, displayPoints[i]);
                airportExclusions.Add(new Rect(displayPoints[i] - Vector2.one * (size / 2), Vector2.one * size));
                bool rotate = (native != null || it.isAir) && it.um.unit.definition != null && it.um.unit.definition.mapOrient;
                r.localRotation = rotate ? Quaternion.Euler(0f, 0f, hdg - HuntsmenContacts.Heading(it.um.unit, HuntsmenContacts.Current(ac, it.um.unit, out _), Heading(it.um.unit.transform), hdg)) : Quaternion.identity;
            }
        }

        Sprite FallbackIcon(Unit unit)
        {
            if (unit is Aircraft && airIcon != null) return airIcon;
            if (unit is Ship && shipIcon != null) return shipIcon;
            if (unit is PilotDismounted && pilotIcon != null) return pilotIcon;
            if (unit is Container && cargoIcon != null) return cargoIcon;
            if (unit is GroundVehicle && vehicleIcon != null) return vehicleIcon;
            if (unit is Building && buildingIcon != null) return buildingIcon;
            return groundIcon;
        }

        // Expand each connected set about its original centre. A single scale keeps
        // bearings and gap ratios intact, even at an edge. Reuse scratch space.
        readonly List<int> formation = new List<int>();
        bool[] visited = Array.Empty<bool>();

        void SpaceGroundIcons(int count, float spacing, Vector2 bounds)
        {
            displayPoints.Clear();
            for (int i = 0; i < count; i++) displayPoints.Add(unitBuf[i].p);
            if (spacing <= 0f) return;
            if (visited.Length < count) visited = new bool[count];
            for (int i = 0; i < count; i++) visited[i] = unitBuf[i].isAir || unitBuf[i].isShip;
            for (int seed = 0; seed < count; seed++)
            {
                if (visited[seed]) continue;
                formation.Clear();
                formation.Add(seed);
                visited[seed] = true;
                Vector2 centre = Vector2.zero;
                float target = spacing + 2f; // clearance on both sides
                float nearest = target;
                for (int k = 0; k < formation.Count; k++)
                {
                    int i = formation[k];
                    var p = unitBuf[i].p;
                    centre += p;
                    for (int j = 0; j < count; j++)
                    {
                        if (i == j || unitBuf[j].isAir || unitBuf[j].isShip || unitBuf[j].mode != unitBuf[i].mode) continue;
                        float d2 = (p - unitBuf[j].p).sqrMagnitude;
                        if (d2 >= target * target) continue;
                        if (d2 > 0f) nearest = Mathf.Min(nearest, Mathf.Sqrt(d2));
                        if (visited[j]) continue;
                        visited[j] = true;
                        formation.Add(j);
                    }
                }
                if (formation.Count == 1) continue;
                centre /= formation.Count;
                // Magnify compact groups around their own centre. Cap displacement
                // in pixels, so even a tight formation can open up at wide ranges.
                // Limit amplification of subpixel motion as tracks converge.
                float extra = target / Mathf.Max(0.5f, nearest) - 1f;
                foreach (int i in formation)
                {
                    var p = unitBuf[i].p;
                    var v = p - centre;
                    if (v.sqrMagnitude > 0f) extra = Mathf.Min(extra, 2f * spacing / v.magnitude);
                    if (v.x != 0f) extra = Mathf.Min(extra, (v.x > 0f ? bounds.x - p.x : -p.x) / v.x);
                    if (v.y != 0f) extra = Mathf.Min(extra, (v.y > 0f ? bounds.y - p.y : -p.y) / v.y);
                }
                foreach (int i in formation)
                    displayPoints[i] += (unitBuf[i].p - centre) * extra;
            }
        }

        void Threats(float now, float zoomT)
        {
            var hq = ac.NetworkHQ;
#if NXF_ARGUS
            var talosBus = ActiveTalos();
#endif
            // launches: inbound missiles actively homing on THIS aircraft and closing
            var mw = ac.GetMissileWarningSystem();
            int msl = 0;
            bool hasPitbull = false; float pitbullDistSq = 1e9f, pitbullBrg = 0f;
            bool hasSarh = false; float sarhDistSq = 1e9f, sarhBrg = 0f; Unit sarhOwner = null;
            bool hasIr = false;
            if (mw != null)
                foreach (var m in mw.knownMissiles)
                {
                    if (m == null || m.disabled || m.targetID != ac.persistentID) continue;
                    Vector3 mPos = m.GlobalPosition().AsVector3();
                    Vector3 mVel = m.rb != null ? m.rb.velocity : m.transform.forward;
                    Vector3 toAc = g0 - mPos;
                    if (Vector3.Dot(toAc, mVel) <= 0f) continue;
                    msl++;
                    string stype = m.GetSeekerType();
                    bool isSarh = stype == "SARH";
                    bool isArh = stype == "ARH";
                    bool isPitbull = !isSarh && m.seekerMode == Missile.SeekerMode.activeLock;
                    bool isRadarMsl = isPitbull || isSarh || isArh || m.seekerMode == Missile.SeekerMode.activeSearch;
                    if (m.owner != null && !m.owner.disabled)
                    {
                        if (!thr.TryGetValue(m.owner, out var t)) thr[m.owner] = t = new Thr { u = m.owner };
                        t.launch = now;
                    }
                    float dSq = toAc.sqrMagnitude;
                    if (isPitbull && dSq < pitbullDistSq) { hasPitbull = true; pitbullDistSq = dSq; pitbullBrg = Bearing(mPos); }
                    else if (isRadarMsl && dSq < sarhDistSq) { hasSarh = true; sarhDistSq = dSq; sarhBrg = Bearing(mPos); sarhOwner = m.owner; }
                    else if (!isRadarMsl) { hasIr = true; }
                    var p = ToWin(mPos);
                    if ((p - c).magnitude > ringPx) p = c + (p - c).normalized * ringPx;
                    var r = (RectTransform)Take("T_msl").transform;
                    Put(r, p);
                    r.localRotation = Quaternion.Euler(0f, 0f, hdg - Mathf.Atan2(mVel.x, mVel.z) * Mathf.Rad2Deg);
                    var lab = r.Find("lab").GetComponent<Text>();
                    string w = m.seekerMode == Missile.SeekerMode.activeLock ? S("missiles.active_word") : "";
                    lab.text = w; lab.transform.rotation = win.rotation;                                       // label stays upright
                    if (!string.IsNullOrEmpty(w) && wideZoomKeysOk)
                        placedRects.Add(new Rect(p.x, p.y - F("threats.label_h"), F("threats.label_w") * 0.5f, F("threats.label_h")));
                }
            // emitters: state, position (tracked) or last-known / bearing only
            live.Clear(); dropBuf.Clear();
            bool hasActiveLock = hasPitbull || hasSarh;
            float guideHold = F("threats.guide.hold_s");
            bool hasGuide = false; float guideBrg = 0f;
            foreach (var kv in thr)
            {
                var t = kv.Value;
                if (t.u == null || t.u.disabled) { dropBuf.Add(kv.Key); continue; }
                var st = StateOf(t, now);
                if (st == null) { dropBuf.Add(kv.Key); continue; }
                bool known = hq != null && hq.trackingDatabase.TryGetValue(t.u.persistentID, out var ti) && ti != null;
                Vector3 pos3;
#if NXF_ARGUS
                float reportedBearing = 0;
                TalosBus.TryTrack(ac, t.u, out pos3, out _);
                if (known) { t.heldPos = pos3; t.heldAt = now; }
                else if (now - t.heldAt < F("threats.memory.hold_s")) { pos3 = t.heldPos; known = true; }   // stays put, no jump to the ring
                var bearingBus = talosBus ?? BearingTalos();
                if (!known && (bearingBus == null || !bearingBus.TryBearing(t.u, out reportedBearing))) continue;
#else
                if (st != "memory" || !t.hasLastPos)
                {
                    pos3 = known ? hq.trackingDatabase[t.u.persistentID].GetPosition().AsVector3() : t.u.GlobalPosition().AsVector3();
                    t.lastPos = pos3; t.lastKnown = known; t.hasLastPos = true;
                }
                else
                {
                    pos3 = known ? hq.trackingDatabase[t.u.persistentID].GetPosition().AsVector3() : t.lastPos;
                    known = known || t.lastKnown;
                }
#endif
#if NXF_ARGUS
                float brg = known ? Bearing(pos3) : reportedBearing;
#else
                float brg = Bearing(pos3);
#endif
                Vector2 p;
                if (known)
                {
                    p = ToWin(pos3);
                    if ((p - c).magnitude > ringPx) p = c + (p - c).normalized * ringPx;                       // beyond the ring: on the ring at its bearing
                }
                else p = OnBearing(brg, ringPx * F("threats.bearing_only_frac"));
                if (st == "guide" || st == "launch") hasActiveLock = true;
                if (now - t.target < guideHold && !hasGuide) { hasGuide = true; guideBrg = brg; }
                live.Add((t, st, brg, p, known));
            }
            for (int i = 0; i < dropBuf.Count; i++) thr.Remove(dropBuf[i]);
            // stable insertion sort: state rank high first, then nearest first
            for (int i = 1; i < live.Count; i++)
            {
                var it = live[i]; int j = i - 1;
                while (j >= 0 && Before(it, live[j])) { live[j + 1] = live[j]; j--; }
                live[j + 1] = it;
            }
            // class lamps reflect active emitters before clutter filtering
            bool air = false, sea = false, gnd = false;
            for (int i = 0; i < live.Count; i++) { if (live[i].st == "memory") continue; var tu = live[i].t.u; if (tu is Aircraft) air = true; else if (tu is Ship) sea = true; else gnd = true; }
            for (int i = 0; i < LampNames.Length; i++) Lamp(i, LampNames[i] == "AIR" ? air : LampNames[i] == "GND" ? gnd : LampNames[i] == "SEA" ? sea : LampNames[i] == "MSL" ? msl > 0 : jam.Count > 0);
            // clutter filter (search/memory hidden when locked or TRK+ selected)
            bool hideClutter = filterMode == 1 || (filterMode == 0 && F("threats.filter_search_on_lock") != 0f && hasActiveLock);
            if (hideClutter)
                for (int i = live.Count - 1; i >= 0; i--)
                    if (live[i].st == "memory" || live[i].st == "search") live.RemoveAt(i);
            string listTitle = hideClutter ? S("threats.filter_trk_title") : (filterMode == 2 ? S("threats.filter_force_all_title") : S("threats.filter_all_title"));
            if ((object)lastListTitle != (object)listTitle) { lastListTitle = listTitle; Set("rmap.lst.title", listTitle); }
            int cap = Mathf.RoundToInt(F("threats.max"));
            if (live.Count > cap) live.RemoveRange(cap, live.Count - cap);
            const float pulseFloor = 0.55f;                                   // a launch breathes; it never vanishes
            float pulse = Mathf.Lerp(pulseFloor, 1f, 0.5f + 0.5f * Mathf.Cos(now * F("threats.blink_hz") * Mathf.PI));
            float la = F("threats.line_alpha");
            float thrSz = wideZoomKeysOk ? F("threats.px") * Mathf.Lerp(1f, F("threats.zoom_scale_min"), zoomT) : 0f;
            for (int k = 0; k < live.Count; k++)
            {
                var x = live[k];
                var lk = LookOf(x.st);
                if (lk.line) { var lc = lk.col; lc.a *= la; Line("T_line", c, x.p, lc); }
                var r = (RectTransform)Take(lk.thrKind).transform;
                if (thrSz > 0f) r.sizeDelta = new Vector2(thrSz, thrSz);
                Put(r, x.p);
                var img = r.GetComponent<Image>();
                img.enabled = true;
                var ic = img.color; ic.a = lk.col.a * (lk.blink ? pulse : 1f); img.color = ic;
                var lab = r.Find("lab").GetComponent<Text>();
                HuntsmenTextFit.Apply(lab, "rmap.thr.lab", Code(x.t.u));
                if (wideZoomKeysOk)
                {
                    bool highPrio = x.st == "launch" || x.st == "guide" || x.st == "track";
                    PlaceLabel(r, lab, x.p, F("threats.label_w"), F("threats.label_h"), F("threats.label_dx"), F("threats.label_dy"), F("threats.label_pad_px"), highPrio);
                }
            }
            // jammers: line of bearing to the ring
            float jh = F("jammer.hold_s");
            dropBuf.Clear();
            foreach (var kv in jam)
            {
                if (kv.Key == null || now - kv.Value > jh) { dropBuf.Add(kv.Key); continue; }
#if NXF_ARGUS
                float jamBearing;
                var jamBus = talosBus ?? BearingTalos();
                if (TalosBus.TryTrack(ac, kv.Key, out var jamPosition, out _)) jamBearing = Bearing(jamPosition);
                else if (jamBus == null || !jamBus.TryBearing(kv.Key, out jamBearing)) continue;
                var end = OnBearing(jamBearing, ringPx);
#else
                var end = OnBearing(Bearing(kv.Key.GlobalPosition().AsVector3()), ringPx);
#endif
                var jr = Take("T_jam");
                var r = (RectTransform)jr.transform; var d = end - c;
                Put(r, c); r.sizeDelta = new Vector2(d.magnitude, r.sizeDelta.y);
                r.localRotation = Quaternion.Euler(0f, 0f, -Mathf.Atan2(d.y, d.x) * Mathf.Rad2Deg);
                var lab = (RectTransform)r.Find("lab"); lab.anchoredPosition = new Vector2(d.magnitude, 0f); lab.rotation = win.rotation;
            }
            for (int i = 0; i < dropBuf.Count; i++) jam.Remove(dropBuf[i]);
            // homing-only notch cue: radar-guided homing missile or active GUIDE emitter -> NOTCH beam line + banner; IR-only -> hide beam line, flash FLARE IR
            int sr = Array.IndexOf(States, S("notch.show_from")), fs = Array.IndexOf(States, S("notch.flash.from_state"));
            var topRadar = default((Thr t, string st, float brg, Vector2 p, bool known));
            if (sr >= 0) for (int i = 0; i < live.Count; i++) if (Rank(live[i].st) >= sr && (live[i].st != "launch" || now - live[i].t.target < guideHold || hasSarh)) { topRadar = live[i]; break; }
            bool radarNotch = F("notch.on") != 0f && (hasPitbull || hasGuide || hasSarh || topRadar.t != null);
#if NXF_ARGUS
            var shared = talosBus != null ? talosBus.Talos : default;
            if (talosBus != null) radarNotch = F("notch.on") != 0f && shared.Notch;
#endif
            bool irBanner = F("notch.on") != 0f && !radarNotch && hasIr;
            bool showNotch = radarNotch || irBanner;
            notchShow = showNotch;
            notchShowCue = radarNotch;
            notchIsIr = irBanner;
            notchFlash = irBanner || (radarNotch && (hasPitbull || hasGuide || hasSarh || (fs >= 0 && topRadar.t != null && Rank(topRadar.st) >= fs)));
            notchHz = F("notch.flash.fast_when_missile") != 0f && msl > 0 ? F("notch.flash.fast_hz") : F("notch.flash.hz");
            if (notch.gameObject.activeSelf != radarNotch) notch.gameObject.SetActive(radarNotch);
            if (nbox.activeSelf != showNotch) nbox.SetActive(showNotch);
            if (radarNotch)
            {
#if NXF_ARGUS
                float nBrg = talosBus != null ? TalosRules.Heading(shared.NotchLeft + 90f) :
                    hasPitbull ? pitbullBrg : topRadar.t != null ? topRadar.brg : hasGuide ? guideBrg : sarhBrg;
#else
                float nBrg = hasPitbull ? pitbullBrg : (topRadar.t != null ? topRadar.brg : (hasGuide ? guideBrg : (sarhOwner != null && !sarhOwner.disabled ? Bearing(sarhOwner.GlobalPosition().AsVector3()) : sarhBrg)));
#endif
                notch.localRotation = Quaternion.Euler(0f, 0f, -(nBrg - hdg));
                int b1 = Mathf.RoundToInt(Mathf.Repeat(nBrg + 90f, 360f)) % 360, b2 = Mathf.RoundToInt(Mathf.Repeat(nBrg + 270f, 360f)) % 360;
                if (b1 != lastB1 || b2 != lastB2 || irBanner) { lastB1 = b1; lastB2 = b2; Set("rmap.notch", S("notch.word") + " " + b1.ToString("000") + "/" + b2.ToString("000")); }
            }
            else if (irBanner)
            {
                if (lastB1 != -2) { lastB1 = -2; lastB2 = -2; Set("rmap.notch", S("notch.ir_word")); }
            }
            else { if (lastB1 != -1) Set("rmap.notch", ""); lastB1 = lastB2 = -1; notchPhase = -1; }
            notchPhase = -1;
            NotchPhase(now);
#if NXF_ARGUS
            if (talosBus != null && talosScope == null && tx.TryGetValue("rmap.notch", out var scopeText))
                talosScope = new TalosScope(win, scopeText.font, ToWin, Line);
            talosScope?.Draw(talosBus, c, ringPx, true);
            if (talosBus != null && signatureMeter == null && tx.TryGetValue("rmap.notch", out var meterText))
                signatureMeter = new SignatureMeter(win, meterText.font, ToWin, Line);
            if (talosBus != null) talosBus.Signature.Refresh(ac, talosBus.BaysOpen);
            signatureMeter?.Draw(talosBus, talosBus?.Signature, c, ringPx);
#endif
            // list: a row is written only when its code, bearing, state or colour changed
            int rows = Mathf.RoundToInt(F("list.rows"));
            if (lstCode == null || lstCode.Length != rows)
            {
                lstCode = new string[rows]; lstBrg = new int[rows]; lstLook = new Look[rows]; lstCodeId = new string[rows]; lstBrgId = new string[rows]; lstStId = new string[rows];
                for (int i = 0; i < rows; i++) { lstCodeId[i] = $"rmap.lst.{i}.code"; lstBrgId[i] = $"rmap.lst.{i}.brg"; lstStId[i] = $"rmap.lst.{i}.st"; }
            }
            if (tx.TryGetValue("rmap.lst.none", out var none) && none.gameObject.activeSelf != (live.Count == 0)) none.gameObject.SetActive(live.Count == 0);   // its word is the builder's
            for (int i = 0; i < rows; i++)
            {
                if (i < live.Count)
                {
                    var x = live[i]; var lk = LookOf(x.st); string code = Code(x.t.u); int brg = Mathf.RoundToInt(x.brg);
                    if ((object)lstCode[i] == (object)code && lstBrg[i] == brg && lstLook[i] == lk) continue;
                    lstCode[i] = code; lstBrg[i] = brg; lstLook[i] = lk;
                    Set(lstCodeId[i], code, lk.col);
                    Set(lstBrgId[i], brg.ToString("000"), lk.col);
                    Set(lstStId[i], lk.word, lk.col);
                }
                else if (lstCode[i] != null) { lstCode[i] = null; lstLook[i] = null; Set(lstCodeId[i], ""); Set(lstBrgId[i], ""); Set(lstStId[i], ""); }
            }
        }

        static int Rank(string s) => Array.IndexOf(States, s);
        bool Before((Thr t, string st, float brg, Vector2 p, bool known) a, (Thr t, string st, float brg, Vector2 p, bool known) b)
        {
            int ra = Rank(a.st), rb = Rank(b.st);
            return ra != rb ? ra > rb : (a.p - c).sqrMagnitude < (b.p - c).sqrMagnitude;
        }

        // the flash: lit for flash.duty of each cycle of notchHz (no allocation; the objects are touched only when the phase changes)
        void NotchPhase(float now)
        {
            if (!notchShow) return;
            bool lit = !notchFlash || Mathf.Repeat(now * notchHz, 1f) < F("notch.flash.duty");
            int ph = (lit ? 1 : 0) + (notchIsIr ? 2 : 0);
            if (ph == notchPhase) return;
            notchPhase = ph;
            bool showCue = notchShowCue && lit;
            if (cue.activeSelf != showCue) cue.SetActive(showCue);
            nboxB.color = notchIsIr ? Col(lit ? "notch.ir_box.on_line" : "notch.ir_box.off_line") : Col(lit ? "notch.box.on_line" : "notch.box.off_line");
            nboxF.color = notchIsIr ? Col(lit ? "notch.ir_box.on_fill" : "notch.ir_box.off_fill") : Col(lit ? "notch.box.on_fill" : "notch.box.off_fill");
            if (ntext != null) ntext.color = notchIsIr ? Col(lit ? "notch.ir_box.on_text" : "notch.ir_box.off_text") : Col(lit ? "notch.box.on_text" : "notch.box.off_text");
        }

        void Lamp(int idx, bool on)
        {
            if (lampOn[idx] == (on ? 1 : 0)) return;
            lampOn[idx] = on ? 1 : 0;
            string name = LampNames[idx];
            var box = win.Find("lamp_" + name);
            if (box == null) return;
            string s = on ? "on_" : "off_";
            box.Find("b").GetComponent<Image>().color = Col("lamps." + s + "line");
            box.Find("f").GetComponent<Image>().color = Col("lamps." + s + "fill");
            if (tx.TryGetValue("rmap.lamp." + name, out var t)) t.color = Col("lamps." + s + "text");
        }
    }
}
