using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using UnityEngine;
using UnityEngine.UI;

namespace NukeOps.NX
{
    // Runtime of the Huntsmen (D19 cockpit) tac screen: drives the elements Editor/NukeOpsHuntsmenScreens.cs built from Data/huntsmen_tac_layout.json
    // (sketch v13: flight display, radar window, stores, engines, systems / events / damage, fuel page B, threat strip). Attached by
    // NxTacScreenLogic.Attach when the canvas has Canvas/NxHuntsmen (the NX canvas has not, so NX never reaches this file).
    // Elements are found by NAME (the layout's ids). Geometry constants below repeat hs_layout.py (flight display, tapes, damage labels).
    // Every value shown comes from a game signal listed next to it; where the game has none the element is hidden (listed in the record):
    //   JAM charge, radar range, wing / part damage (only engines are reported), bay-door state per half (any door of the set open).
    // Computed here from game signals: fuel flow (kg lost between readings, smoothed), time left (kg / flow), range (time x ground speed), TWR (healthy
    // engines' max thrust / weight), IR % (IRSource.intensity / 12), the events list (Harmony postfix on AircraftActionsReport.ReportText).
    // BINGO is a configured reserve (BingoKg), not a game value.
    public sealed class HuntsmenScreenLogic : MonoBehaviour
    {
#if NXF_ARGUS
        TalosBus argus;
        PilotGlass glass;
        ArgusPanels panels;
        bool panelsFailed;
        bool stripRtb;

        void LateUpdate()
        {
            if (panelsFailed || (argus == null && panels == null)) return;
            try
            {
                var state = argus != null && !broken ? argus.State : default;
                if (panels == null && (state.BannerText != null || state.RtbActive || state.PulseDamagePanel)
                    && TX.TryGetValue("cw.l1", out var source) && source != null && source.font != null)
                {
                    panels = new ArgusPanels(root, source.font);
                    RefreshTheme(true);
                }
                panels?.Draw(state);
            }
            catch (Exception e)
            {
                panelsFailed = true;
                OnDisable();
                Plugin.Log.LogWarning("ARGUS panels disabled: " + e);
            }
        }

        void OnDisable() { panels?.Dispose(); panels = null; }
        int BingoKg = 1200;
        string BingoStr = "1200";
        bool showingRtb;
#else
        const float BingoKg = 1200f;                  // layout JSON bingo_kg
#endif
        static readonly Dictionary<string, Color> P = new Dictionary<string, Color>
        {
            ["green"] = C(26, 255, 90), ["mid"] = C(70, 225, 120), ["dim"] = C(168, 222, 186), ["faint"] = C(52, 104, 72), ["amber"] = C(255, 176, 32),
            ["red"] = C(255, 48, 40), ["white"] = C(225, 235, 230), ["grey"] = C(160, 170, 165), ["grid"] = C(22, 70, 40), ["bg"] = C(7, 11, 9),
            ["selfill"] = C(8, 52, 26), ["ambfill"] = C(60, 38, 6), ["redfill"] = C(90, 16, 12), ["panel"] = C(12, 21, 16), ["pbord"] = C(30, 86, 52),
            ["tabtxt"] = C(180, 236, 198), ["fired"] = C(70, 105, 82), ["tankback"] = C(4, 20, 10), ["fill_ok"] = C(11, 84, 40), ["fill_caution"] = C(160, 104, 12),
            ["fill_fail"] = C(160, 30, 24), ["sil"] = C(14, 44, 26), ["ptab"] = C(20, 50, 32), ["hatch"] = C(46, 98, 64),
            ["tape"] = C(6, 10, 8), ["radarbg"] = C(3, 8, 5), ["edge"] = C(70, 160, 105), ["cyan"] = C(56, 224, 255),
        };
        static Color C(int r, int g, int b) => new Color(r / 255f, g / 255f, b / 255f, 1f);
        static readonly Dictionary<string, string> hexCache = new Dictionary<string, string>();
        static string Hex(string n) { if (!hexCache.TryGetValue(n, out var h)) hexCache[n] = h = ColorUtility.ToHtmlStringRGB(P[n]); return h; }       // made once per palette name (the same string object each time)

        // ------------------------------------------------------------------------------------------------ state
        Aircraft ac;
        Transform root;
        readonly HuntsmenMfdTheme mfdTheme = new HuntsmenMfdTheme();
        bool themeFailed;
        void RefreshTheme(bool newPanels = false)
        {
            if (themeFailed || root == null) return;
            try { mfdTheme.Refresh(root, P, newPanels); }
            catch (Exception e)
            {
                themeFailed = true;
                Plugin.Log.LogWarning("Huntsman MFD theme updates disabled: " + e);
            }
        }
        Sprite sprDisc, sprRing;
        readonly Dictionary<string, Transform> T = new Dictionary<string, Transform>();
        readonly Dictionary<string, Text> TX = new Dictionary<string, Text>();
        readonly Dictionary<string, Image> IM = new Dictionary<string, Image>();
        float next;
        readonly List<IEngine> engines = new List<IEngine>();       // [0] = left, [1] = right (part name suffix _L / _R)
        readonly bool[] engDamaged = new bool[2], engFailed = new bool[2];
        readonly List<Action> unsubscribe = new List<Action>();
        readonly List<(float time, float bearing, bool tracking, bool guide, string name)> rwr = new List<(float, float, bool, bool, string)>();
        float lastKg = -1f, lastKgTime, flow;                       // kg/min, smoothed
        static readonly string[] Zones = { "MAIN", "CTR", "WGL", "WGR" };
        static readonly Dictionary<string, string[]> ZoneParts = new Dictionary<string, string[]>
        {
            ["MAIN"] = new[] { "NX" }, ["CTR"] = new[] { "NX_Intake_L", "NX_Intake_R" },
            ["WGL"] = new[] { "NX_Wing_LERX_L", "NX_Wing_Root_L", "NX_Wing_Mid_L" }, ["WGR"] = new[] { "NX_Wing_LERX_R", "NX_Wing_Root_R", "NX_Wing_Mid_R" },
        };
        // Damage page, one zone per damageable part (director 2026-11-30: "can we make the damage model more granular and detailed"): the part names
        // without NX_ (tools/cockpit/screens/hs_layout.py damage_parts draws each with its real outline, id dm.z.<name>), GEAR last (the three wells).
        static readonly string[] DmgZones = {
            "Fuselage_Nose", "Fuselage_Cockpit", "Fuselage_Centre", "Fuselage_Tail", "Intake_L", "Intake_R", "Engine_L", "Engine_R", "Engine_Aft_L", "Engine_Aft_R",
            "Wing_LERX_L", "Wing_LERX_R", "Wing_Root_L", "Wing_Root_R", "Wing_Mid_L", "Wing_Mid_R", "Wing_Outer_L", "Wing_Outer_R",
            "Slat_Inner_L", "Slat_Inner_R", "Slat_Mid_L", "Slat_Mid_R", "Slat_Outer_L", "Slat_Outer_R",
            "Elevon_Inner_L", "Elevon_Inner_R", "Elevon_Outer_L", "Elevon_Outer_R", "Tiperon_L", "Tiperon_R", "GEAR" };
        const int ZEngL = 6, ZEngR = 7, ZCentre = 2, ZGear = 30;
#if NXF_ARGUS
        static readonly string[] LossLabels = Array.ConvertAll(DmgZones, name =>
            name.Replace("Fuselage_", "").Replace("_", " ").ToUpperInvariant() + " PART LOST");
#endif
        // The fault list under the picture names major components, not parts (director 2026-11-30: "We can be a bit smarter with the damage text focusing it on
        // major components and doing a bit of bundling, for example engines can be one. The wings can be grouped together etc"). The picture stays per part.
        // Each line: the group's worst part; "PART LOST" when one of its parts is gone; engines also carry their state (FAIL / DMG). Intakes go with their engine.
        static readonly string[] DmgGroupLabel = { "FUSELAGE", "L ENGINE", "R ENGINE", "L WING", "R WING", "GEAR" };
        static readonly int[][] DmgGroups = MakeDmgGroups();
        static int[][] MakeDmgGroups()
        {
            int Z(string n) => Array.IndexOf(DmgZones, n);
            int[] Wing(string sd) => new[] { Z("Wing_LERX_" + sd), Z("Wing_Root_" + sd), Z("Wing_Mid_" + sd), Z("Wing_Outer_" + sd), Z("Slat_Inner_" + sd), Z("Slat_Mid_" + sd),
                                             Z("Slat_Outer_" + sd), Z("Elevon_Inner_" + sd), Z("Elevon_Outer_" + sd), Z("Tiperon_" + sd) };
            return new[] {
                new[] { Z("Fuselage_Nose"), Z("Fuselage_Cockpit"), Z("Fuselage_Centre"), Z("Fuselage_Tail") },
                new[] { Z("Intake_L"), Z("Engine_L"), Z("Engine_Aft_L") }, new[] { Z("Intake_R"), Z("Engine_R"), Z("Engine_Aft_R") },
                Wing("L"), Wing("R"), new[] { ZGear } };
        }
        static readonly string[] DmgZoneImg = MakeDmgZoneIds();
        static string[] MakeDmgZoneIds() { var a = new string[DmgZones.Length]; for (int i = 0; i < a.Length; i++) a[i] = "dm.z." + DmgZones[i]; return a; }
        static readonly string[] Codes = { "HW", "HL", "PI", "PO", "FB", "RB", "WB" };
        static readonly AccessTools.FieldRef<BayDoor, float> DoorOpen = MakeDoorRef();      // typed: no boxing per door per tick
        static AccessTools.FieldRef<BayDoor, float> MakeDoorRef() { try { return AccessTools.FieldRefAccess<BayDoor, float>("openAmount"); } catch (Exception) { return null; } }
        FieldInfo cmStations;

        // ---- ids and strings made once (audit 2.1 / 2.2: no string built from a counter in the 4 Hz block, no Find in the per-frame path)
        static string[] Ids(string pre, string post, int n) { var a = new string[n]; for (int i = 0; i < n; i++) a[i] = pre + i + post; return a; }
        // stores page (hs_layout.py stores()): one station per mounting point, [code * 2 + side] of the four wing codes, then the three bays
        static readonly string[] StKey = { "HW0", "HW1", "HL0", "HL1", "PI0", "PI1", "PO0", "PO1", "FB", "RB", "WB" };
        static string[] CodeIds(string pre, string post) { var a = new string[StKey.Length]; for (int i = 0; i < a.Length; i++) a[i] = pre + StKey[i] + post; return a; }
        static readonly string[] WBox = CodeIds("w.", ".box"), WIcon = CodeIds("w.", ".icon"), WNum = CodeIds("w.", ".n"), WDl = CodeIds("w.", ".dl"), WDr = CodeIds("w.", ".dr"),
            FvId = CodeIds("fv.", "");
        static readonly string[] Kinds = { "lrm", "irm", "agm", "arm", "bomb", "pod" };      // hs_layout.py WEAPON_SHAPES
        static readonly float[] DotSize = { 5.2f, 3.6f, 7.2f, 6f, 6.8f, 6f };                // front-view dot by weapon kind
        const int KPod = 5;
        const float LongRangeM = 25000f;                                                     // an air-to-air missile reaching this far is drawn as the long one
        static readonly string[] EngPanel = Ids("eng.", ".panel", 2), EngStateId = Ids("eng.", ".state", 2), EngRpmId = Ids("eng.", ".rpm", 2), EngThrId = Ids("eng.", ".thr", 2),
            EngRpmV = Ids("eng.", ".rpm.v", 2), EngThrV = Ids("eng.", ".thr.v", 2);
        static string[] ZoneIds(string post) { var a = new string[Zones.Length]; for (int i = 0; i < a.Length; i++) a[i] = "tank." + Zones[i] + post; return a; }
        static readonly string[] TankFill = ZoneIds(".fill"), TankLine = ZoneIds(".line"), TankPct = ZoneIds(".pct");
        static readonly string[] DmS = Ids("dm.", ".s", 3), DmV = Ids("dm.", ".v", 3), DmRow = Ids("dm.", ".row", 3), DmTick = Ids("dm.", ".tick", 3),
            DmBar = Ids("dm.", ".bar", 3), DmLvl = Ids("dm.", ".lvl", 3);
        static readonly string[] DmRim = Array.ConvertAll(DmgZones, n => "dm.rim." + n);
        static readonly string[] numStr = new string[1024], slashStr = new string[1024], pctStr = new string[201];
        static string N(int n) => n >= 0 && n < numStr.Length ? numStr[n] ?? (numStr[n] = n.ToString()) : n.ToString();
        static string Sl(int n) => n >= 0 && n < slashStr.Length ? slashStr[n] ?? (slashStr[n] = "/" + n) : "/" + n;
        static string Pct(int n) => n >= 0 && n < pctStr.Length ? pctStr[n] ?? (pctStr[n] = n + "%") : n + "%";

        sealed class Slot { public int n, cap, kind = -1; public bool any; public string store = ""; public WeaponInfo info; }
        sealed class SetInfo { public string code, letter; public List<Hardpoint> hps = new List<Hardpoint>(); public List<int> side = new List<int>(); }
        readonly List<SetInfo> sets = new List<SetInfo>();
        readonly Dictionary<int, int> capSeen = new Dictionary<int, int>();   // hardpoint index -> rounds when first seen (the loaded capacity)

        internal static void Attach(Component tacScreen, Component aircraft)
        {
            if (tacScreen == null || aircraft == null) return;
            if (tacScreen.GetComponent<HuntsmenScreenLogic>() != null) return;
            var root = tacScreen.transform.Find("Canvas/NxHuntsmen");
            if (root == null) return;
            var s = tacScreen.gameObject.AddComponent<HuntsmenScreenLogic>();
            s.ac = aircraft as Aircraft; s.root = root;
#if NXF_ARGUS
            try
            {
                s.argus = TalosBus.Attach(s.ac);
                if (s.argus != null)
                {
                    s.BingoKg = s.argus.Reserve;
                    s.BingoStr = s.BingoKg.ToString();
                }
            }
            catch (Exception e) { Plugin.Log.LogWarning("ARGUS unavailable: " + e); }
#endif
            foreach (var app in tacScreen.GetComponentsInChildren<HUDApp>(true)) if (!app.gameObject.activeInHierarchy) s.sleeping.Add(app);
            GuardTargetCam(s.ac);
            if (s.ac == null) { Plugin.Log.LogWarning("Huntsmen screens: not an Aircraft, screens stay static"); return; }
            foreach (var t in root.GetComponentsInChildren<Transform>(true)) s.T[t.name] = t;
            foreach (var kv in s.T) { var tx = kv.Value.GetComponent<Text>(); if (tx != null && !s.TX.ContainsKey(kv.Key)) s.TX[kv.Key] = tx; }
            foreach (var kv in s.T) { var im = kv.Value.GetComponent<Image>(); if (im != null && !s.IM.ContainsKey(kv.Key)) s.IM[kv.Key] = im; }
            EnsureFonts(root);
            ScreenCrisp.Attach(tacScreen, root, aircraft);         // own supersampled render texture when the prefab carries render parameters (Data/nx_screens_<aircraft>.json)
            s.Bind();
            s.CacheUplift();
            s.CachePfd();
            HuntsmenRadarMap.Attach(tacScreen, root, s.ac);         // main radar screen as map + radar warning overlay when the prefab has Canvas/NxHuntsmen/radarmap
            HuntsmenCombatPortal.Attach(tacScreen, root, s.ac);     // 6th-gen unified fused attack + EW portal over left PFD horizon on target lock
#if NXF_ARGUS
            if (TalosBus.Overlay != null && NxOwn.Is(s.ac))
            {
                s.glass = s.ac.GetComponent<PilotGlass>() ?? s.ac.gameObject.AddComponent<PilotGlass>();
                s.glass.Advisory = s.argus;
                s.glass.Reserve = s.BingoKg;
                ArgusRecovery.Attach(tacScreen, root, s.ac, s.glass);
            }
#endif
            Plugin.Log.LogInfo($"Huntsmen tac screen: {s.T.Count} named objects, {s.engines.Count} engines, {s.sets.Count} hardpoint sets");
        }

        // Safety net, once at attach: a Text whose font Blueprinter could not patch in (it addresses the component by object-name path; 31 unnamed labels
        // failed that way in 0.4.39: "Component UnityEngine.UI.Text, UnityEngine.UI not found on NxHuntsmen") would draw nothing. Give it the font its siblings got
        // (the layout's Barlow-Medium), else the game's Barlow, else Unity's built-in. Texts that already have a font are not touched.
        static void EnsureFonts(Transform root)
        {
            try
            {
                var texts = root.GetComponentsInChildren<Text>(true);
                Font good = null; int missing = 0;
                foreach (var t in texts) { if (t.font != null) { if (good == null) good = t.font; } else missing++; }
                if (missing == 0) return;
                if (good == null) good = Resources.FindObjectsOfTypeAll<Font>().FirstOrDefault(f => f != null && f.name.StartsWith("Barlow", StringComparison.OrdinalIgnoreCase));
                if (good == null) good = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
                foreach (var t in texts) if (t.font == null) t.font = good;
                Plugin.Log.LogWarning($"Huntsmen screens: {missing} of {texts.Length} Text objects had no font (Blueprinter patch missed them); set to {(good != null ? good.name : "none")}");
            }
            catch (Exception e) { Plugin.Log.LogError("Huntsmen screens: font check failed: " + e.Message); }
        }

        // Restart crash (player log, two reports): the layout switches the game's vanilla gauge blocks off, but MFDAppManager still calls Initialize on every app,
        // and an app that subscribes to ThemeManager.ThemeGroupChanged / HUDOptions.OnApplyOptions there is never woken, so Unity never runs its OnDestroy. After
        // the aircraft is gone the handlers stay and throw on the destroyed images (SystemStatusDisplay_OnThemeGroupChanged inside GameManager.SetupGame), which
        // aborts the mission restart. Run the OnDestroy of each such app ourselves when the tac screen goes (a second run of an unsubscribe is harmless).
        readonly List<HUDApp> sleeping = new List<HUDApp>();
        static void RunSleepingCleanup(List<HUDApp> apps)
        {
            foreach (var app in apps)
            {
                try
                {
                    if (app == null || app.gameObject.activeInHierarchy) continue;
                    var m = app.GetType().GetMethod("OnDestroy", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.DeclaredOnly);
                    m?.Invoke(app, null);
                }
                catch (Exception) { }
            }
            apps.Clear();
        }

        // TargetCam.TargetCam_OnDetach puts the BSOD material on targetScreenRenderer, a field the template prefab leaves empty: it threw when a part came off,
        // cutting UnitPart.Detach's handler chain short. A hidden stand-in takes the material.
        static void GuardTargetCam(Aircraft ac)
        {
            try
            {
                var tc = ac != null ? ac.targetCam : null;
                if (tc == null) return;
                var f = typeof(TargetCam).GetField("targetScreenRenderer", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
                if (f == null) return;
                if ((f.GetValue(tc) as Renderer) != null) return;
                var go = new GameObject("NxTargetCamScreenStandIn");
                go.transform.SetParent(tc.transform, false);
                var r = go.AddComponent<MeshRenderer>();
                r.enabled = false;
                f.SetValue(tc, r);
            }
            catch (Exception e) { Plugin.Log.LogWarning("Huntsmen screens: target camera guard failed: " + e.Message); }
        }

        void OnDestroy() { RunSleepingCleanup(sleeping); foreach (var u in unsubscribe) { try { u(); } catch { } } unsubscribe.Clear(); HuntsmenTextFit.Forget(root); }

        void Bind()
        {
            // engines: the aircraft's own list, left / right by part name
            var list = ac.engineStates.Where(e => e != null).OrderBy(e => e.transform.gameObject.name.EndsWith("_R", StringComparison.Ordinal) ? 1 : 0).ToList();
            for (int i = 0; i < list.Count && i < 2; i++)
            {
                int idx = i; var eng = list[i];
                Action dmg = () => engDamaged[idx] = true, dis = () => engFailed[idx] = true;
#if NXF_ARGUS
                dmg += () => ac.GetComponent<FcsShaper>()?.Handling?.Engine(idx,.35f);
                dis += () => ac.GetComponent<FcsShaper>()?.Handling?.Engine(idx,1);
#endif
                eng.OnEngineDamage += dmg; eng.OnEngineDisable += dis;
                unsubscribe.Add(() => { eng.OnEngineDamage -= dmg; eng.OnEngineDisable -= dis; });
                engines.Add(eng);
            }
            // radar warnings (the game's own event): kept with active/memory timestamps
            Action<Aircraft.OnRadarWarning> rw = w =>
            {
                if (w.emitter == null) return;
#if NXF_ARGUS
                float brg = float.NaN;
                if (TalosBus.TryTrack(ac, w.emitter, out var position, out _))
                    brg = TalosBus.Heading(position - ac.GlobalPosition().AsVector3());
                else if (argus != null && argus.TryBearing(w.emitter, out float bearing)) brg = bearing;
#else
                var d = w.emitter.transform.position - ac.transform.position;
                float brg = Mathf.Repeat(Mathf.Atan2(d.x, d.z) * Mathf.Rad2Deg, 360f);
#endif
                string nm = w.emitter.definition != null ? (!string.IsNullOrEmpty(w.emitter.definition.code) ? w.emitter.definition.code : w.emitter.definition.unitName) : "RADAR";
                rwr.RemoveAll(r => r.name == nm && Mathf.Abs(Mathf.DeltaAngle(r.bearing, brg)) < 3f);
                rwr.Add((Time.unscaledTime, brg, w.detected, w.isTarget, nm.ToUpperInvariant()));
            };
            ac.onRadarWarning += rw;
            unsubscribe.Add(() => ac.onRadarWarning -= rw);
            // hardpoint sets: code and letter from the set's name (Heater Wide / Long, Inner / Outer Wing Pylons, Forward / Rear Bays - ..., Whole Bay - ...)
            if (ac.weaponManager != null && ac.weaponManager.hardpointSets != null)
                foreach (var hs in ac.weaponManager.hardpointSets)
                {
                    if (hs == null || hs.hardpoints == null) continue;
                    string n = (hs.name ?? "").ToLowerInvariant();
                    string code = n.Contains("heater") ? (n.Contains("long") ? "HL" : "HW") : n.Contains("inner") ? "PI" : n.Contains("outer") ? "PO"
                        : n.Contains("whole") || n.Contains("combined") ? "WB" : n.Contains("forward") ? "FB" : n.Contains("rear") ? "RB" : null;
                    if (code == null) continue;
                    string letter = code == "HW" || code == "HL" || code == "PI" || code == "PO" ? "" : n.Contains("scythe") ? "6" : (n.Contains("heavy") || n.Contains("long")) ? "B" : "A";
                    var si = new SetInfo { code = code, letter = letter };
                    foreach (var hp in hs.hardpoints)
                    {
                        if (hp == null) continue;
                        string hn = hp.transform != null ? hp.transform.name : "";
                        si.hps.Add(hp); si.side.Add(hn.EndsWith("_R", StringComparison.Ordinal) ? 1 : 0);
                    }
                    sets.Add(si);
                }
            var cm = ac.countermeasureManager;
            cmStations = cm != null ? cm.GetType().GetField("countermeasureStations", BindingFlags.NonPublic | BindingFlags.Instance) : null;
        }

        // ------------------------------------------------------------------------------------------------ helpers
        // Every string a label shows goes through HuntsmenTextFit (HuntsmenTextFit.cs: measure, shrink to the floor, abbreviate, cut): nothing overflows its rectangle.
        void Txt(string id, string text, string col = null, int px = 0)
        {
            if (TX.TryGetValue(id, out var t))
            {
                if (string.IsNullOrEmpty(text)) t.text = text; else HuntsmenTextFit.Apply(t, id, text, 0f, px);
                t.gameObject.SetActive(!string.IsNullOrEmpty(text)); if (col != null) t.color = P[col];
            }
        }
        // Rich label: one (text, colour) per run of the label's table entry (the sizes are the table's). The runs are compared with the last ones given for this label and the label is
        // rebuilt (HuntsmenTextFit.ApplyRich) only when one differs: no arrays, joins or colour strings are made for an unchanged label (audit 2.2).
        sealed class RichSt { public string[] tx, hx; public bool has; }
        readonly Dictionary<string, RichSt> richLast = new Dictionary<string, RichSt>();
        void Rich(string id, params (string text, string col)[] runs)
        {
            if (!TX.TryGetValue(id, out var t)) return;
            if (!richLast.TryGetValue(id, out var st) || st.tx.Length != runs.Length) richLast[id] = st = new RichSt { tx = new string[runs.Length], hx = new string[runs.Length] };
            bool same = st.has;
            for (int i = 0; i < runs.Length; i++)
            {
                string h = Hex(runs[i].col);
                if (same && (!string.Equals(st.tx[i], runs[i].text) || (object)st.hx[i] != (object)h)) same = false;
                st.tx[i] = runs[i].text; st.hx[i] = h;
            }
            if (!same) HuntsmenTextFit.ApplyRich(t, id, st.tx, st.hx);          // the arrays are not kept by ApplyRich (it clones what it edits)
            st.has = true;
            if (!t.gameObject.activeSelf) t.gameObject.SetActive(true);
        }
        void Show(string id, bool on) { if (T.TryGetValue(id, out var t) && t.gameObject.activeSelf != on) t.gameObject.SetActive(on); }
        void RectCol(string id, string fill, string line)
        {
            if (!T.TryGetValue(id, out var t)) return;
            var f = t.Find("f"); if (f != null && fill != null) f.GetComponent<Image>().color = P[fill];
            if (line == null) return;
            var b = t.Find("b"); if (b != null) b.GetComponent<Image>().color = P[line];
            for (int i = 0; i < t.childCount; i++) { var c = t.GetChild(i); if (c.name.Length == 1 && c.name != "f" && c.name != "b" || c.name == "b" && f == null) c.GetComponent<Image>().color = P[line]; }
        }
        static void Place(Transform t, float x, float y, float w = -1f, float h = -1f)       // top-left anchored node: position from the parent's top-left, y down
        {
            var r = (RectTransform)t; r.anchoredPosition = new Vector2(x, -y); if (w >= 0f) r.sizeDelta = new Vector2(w, h);
        }

        // ------------------------------------------------------------------------------------------------ frame: the flight display every frame, the other pages at 4 Hz
        // Each part runs in its own try (audit 3.1): a missing named node or palette key is logged (the first three times) and the part is skipped for that frame; 100 failures in a row switch the
        // component off, so Player.log never gets a line per frame. Everything the per-frame part touches is found once in Bind (CachePfd) and written only when its value changes (audit 2.1).
        int errPfd, errBlock, errLogged;
        bool broken;
        void Update()
        {
            if (ac == null || broken) return;
            int stamp = Screen.width * 31 + Screen.height;                      // review S5: the readouts are written only when their number changes, so a change of the layout (a resolution / UI-scale change) must refit them all
            if (stamp != layoutStamp) { if (layoutStamp != 0) ResetReadouts(); layoutStamp = stamp; }
            try { UpdatePfd(); UpdateAlertFlash(); AnimateStripGauges(); errPfd = 0; }
            catch (Exception e) { Fail("flight display", e, ref errPfd); }
#if NXF_ARGUS
            if ((showingRtb || stripRtb) && (argus == null || !argus.State.RtbActive)) next = 0;
#endif
            if (broken || Time.unscaledTime < next) return;
            next = Time.unscaledTime + 0.25f;
            RefreshTheme();
            try { UpdateWeapons(); UpdateEngines(); UpdateFuel(); UpdateSystems(); UpdateStrip(); errBlock = 0; }
            catch (Exception e) { Fail("pages", e, ref errBlock); }
        }

        int layoutStamp;
        void ResetReadouts()
        {
            for (int i = 0; i < pk.Length; i++) pk[i] = int.MinValue;
            if (hLbV != null) { for (int i = 0; i < hLbV.Length; i++) hLbV[i] = int.MinValue; for (int i = 0; i < sLbV.Length; i++) sLbV[i] = int.MinValue; for (int i = 0; i < aLbV.Length; i++) aLbV[i] = int.MinValue; }
            fKg = fMass = fTwr = fMm = fRange = fFlow = int.MinValue; fBingo = null;
            richLast.Clear();
        }

        void Fail(string where, Exception e, ref int streak)
        {
            streak++;
            if (errLogged < 10 && streak <= 3) { errLogged++; Plugin.Log.LogError($"Huntsmen screens: {where} update failed (#{streak} in a row): {e}"); }
            if (streak >= 100) { broken = true; enabled = false; Plugin.Log.LogError($"Huntsmen screens: {where} failed 100 times in a row; the screen logic is switched off, the screens stay as they are"); }
        }

        // ------------------------------------------------------------------------------------------------ flight display (every frame; the state is the vanilla HUD's, as NX)
        const float K = 5f, Ppd = 2.4f, StbyK = 1.6f;
        readonly int[] pk = MakeKeys();                              // the last key each readout was written with (a rounded number): a text is formatted and fitted only when its key changes
        static int[] MakeKeys() { var a = new int[16]; for (int i = 0; i < a.Length; i++) a[i] = int.MinValue; return a; }
        const int KMach = 0, KG = 1, KAoa = 2, KHdg = 3, KGs = 4, KVs = 5, KRalt = 6, KTrk = 7, KAssist = 8, KSpd = 9, KAlt = 10, KUnit = 11, KStbySpd = 12, KStbyAlt = 13;
        bool Ch(int slot, int key) { if (pk[slot] == key) return false; pk[slot] = key; return true; }
        static void On(GameObject g, bool on) { if (g.activeSelf != on) g.SetActive(on); }

        // the nodes of the flight display, found once: heading / speed / altitude tapes (ticks Tk_n and labels Lb_n, with the Text of each label and the number it shows), the track mark, the attitude parts
        Transform hdgNode, spdNode, altNode, trkMark, attNode, rollNode, bankPtr, fpmNode, stbyRollNode;
        RectTransform pitchT, pitchTLadder, stbyPitchT;
        Transform[] hTk, hLb, sTk, sLb, aTk, aLb;
        Text[] hLbT, sLbT, aLbT;
        int[] hLbV, sLbV, aLbV;
        static Transform[] Slots(Transform node, string pre)
        {
            if (node == null) return new Transform[0];
            var l = new List<Transform>();
            for (int i = 0; i < 64; i++) { var t = node.Find(pre + i); if (t == null) break; l.Add(t); }
            return l.ToArray();
        }
        static Text[] TextsOf(Transform[] a) { var r = new Text[a.Length]; for (int i = 0; i < a.Length; i++) r[i] = a[i].GetComponent<Text>(); return r; }
        static int[] Unset(int n) { var a = new int[n]; for (int i = 0; i < n; i++) a[i] = int.MinValue; return a; }
        void CachePfd()
        {
            T.TryGetValue("hdg", out hdgNode); T.TryGetValue("spd", out spdNode); T.TryGetValue("alt", out altNode); T.TryGetValue("pfd.trkmark", out trkMark);
            T.TryGetValue("att", out attNode); T.TryGetValue("Roll", out rollNode);
            pitchT = rollNode != null ? rollNode.Find("Pitch") as RectTransform : null;
            pitchTLadder = pitchT != null ? pitchT.Find("Ladder") as RectTransform : null;
            bankPtr = attNode != null ? attNode.Find("BankPtr") : null;
            fpmNode = attNode != null ? attNode.Find("Fpm") : null;
            if (T.TryGetValue("stby.att", out var stbyAtt))
            {
                stbyRollNode = stbyAtt.Find("Roll");
                stbyPitchT = stbyRollNode != null ? stbyRollNode.Find("Pitch") as RectTransform : null;
            }
            hTk = Slots(hdgNode, "Tk_"); hLb = Slots(hdgNode, "Lb_"); sTk = Slots(spdNode, "Tk_"); sLb = Slots(spdNode, "Lb_"); aTk = Slots(altNode, "Tk_"); aLb = Slots(altNode, "Lb_");
            hLbT = TextsOf(hLb); sLbT = TextsOf(sLb); aLbT = TextsOf(aLb);
            hLbV = Unset(hLb.Length); sLbV = Unset(sLb.Length); aLbV = Unset(aLb.Length);
        }

        void UpdatePfd()
        {
            var tr = ac.transform;
            Vector3 f = tr.forward, up = tr.up, r = tr.right;
            var rb = ac.CockpitRB();
            Vector3 v = rb != null ? rb.velocity : Vector3.zero;
            float horiz = new Vector2(v.x, v.z).magnitude;
            float pitch = Mathf.Asin(Mathf.Clamp(f.y, -1f, 1f)) * Mathf.Rad2Deg;
            float roll = Mathf.Atan2(-r.y, up.y) * Mathf.Rad2Deg;
            float hdg = Mathf.Repeat(Mathf.Atan2(f.x, f.z) * Mathf.Rad2Deg, 360f);
            float trk = Mathf.Repeat(Mathf.Atan2(v.x, v.z) * Mathf.Rad2Deg, 360f);
            bool haveTrack = horiz > 5f;
            float fpa = Mathf.Atan2(v.y, horiz) * Mathf.Rad2Deg;
            bool imp = PlayerSettings.unitSystem == PlayerSettings.UnitSystem.Imperial;
            int imp1 = imp ? 1 : 0;
            float sf = imp ? 1.94384f : 3.6f, af = imp ? 3.28084f : 1f;
            float spd = ac.speed * sf, alt = tr.position.GlobalY() * af;
            float mach = ac.speed / Mathf.Max(LevelInfo.GetSpeedOfSound(ac.GlobalPosition().y), 1f);
            float g = ac.pilots != null && ac.pilots.Length > 0 && ac.pilots[0] != null ? Vector3.Dot(ac.pilots[0].GetAccel() + Vector3.up, up) : 1f;
            float aoa = 0f;
            if (ac.speed > 10f && ac.cockpit != null && ac.cockpit.rb != null)
            {
                var vc = ac.cockpit.transform.InverseTransformDirection(ac.cockpit.rb.velocity);
                aoa = Mathf.Atan2(vc.y, vc.z) * -57.29578f;
            }
            if (Ch(KMach, Mathf.RoundToInt(mach * 100f))) Txt("pfd.mach", mach.ToString("0.00"));
            if (Ch(KG, Mathf.RoundToInt(g * 10f))) Txt("pfd.g", g.ToString("0.0"));
            if (Ch(KAoa, Mathf.RoundToInt(aoa * 10f))) Txt("pfd.aoa", aoa.ToString("0.0"));
            int hdgI = Mathf.RoundToInt(hdg) % 360;
            if (Ch(KHdg, hdgI)) Txt("pfd.hdg", hdgI.ToString("000"));
            int gsI = Mathf.RoundToInt(horiz * sf);
            if (Ch(KGs, gsI * 2 + imp1)) Txt("pfd.gs", gsI.ToString());
            int vsI = imp ? Mathf.RoundToInt(v.y * 196.85f) : Mathf.RoundToInt(v.y * 10f);
            if (Ch(KVs, vsI * 2 + imp1)) Txt("pfd.vs", imp ? Mathf.RoundToInt(v.y * 196.85f).ToString("+0;-0;0") : v.y.ToString("+0.0;-0.0;0.0"));
            bool low = ac.radarAlt < 1500f && ac.radarAlt >= 0f;
            Show("pfd.raltbox", low); Show("pfd.ralt.lab", low); Show("pfd.ralt", low);
            if (low) { int raI = Mathf.RoundToInt(ac.radarAlt * af); if (Ch(KRalt, raI * 2 + imp1)) Txt("pfd.ralt", raI.ToString()); }
            int trkI = haveTrack ? Mathf.RoundToInt(trk) % 360 : -1;
            if (Ch(KTrk, trkI)) Txt("pfd.trk", haveTrack ? trkI.ToString("000") + "°" : "---");
            int assistI = ac.flightAssist ? 1 : 0;
            if (Ch(KAssist, assistI)) Txt("pfd.assist", assistI == 1 ? "ON" : "OFF", assistI == 1 ? "mid" : "grey");
            int spdI = Mathf.RoundToInt(spd);
            if (Ch(KSpd, spdI)) Txt("pfd.spdbox", spdI.ToString());
            int altI = Mathf.RoundToInt(alt / 10f);
            if (Ch(KAlt, altI)) Txt("pfd.altbox", (altI * 10).ToString());
            if (Ch(KStbySpd, spdI)) Txt("stby.spd", spdI.ToString());
            if (Ch(KStbyAlt, altI)) Txt("stby.alt", (altI * 10).ToString());
            if (Ch(KUnit, imp1)) { Txt("pfd.spdunit", imp ? "KT" : "KM/H"); Txt("pfd.altunit", imp ? "ALT FT" : "ALT M"); }

            // heading tape (node 'hdg': x 4, y 24; ticks every 5 deg, numbers every 10, +-45 deg)
            if (hdgNode != null)
            {
                int li = 0, ti = 0;
                for (int deg = Mathf.CeilToInt((hdg - 45f) / 5f) * 5; deg <= hdg + 45f && ti < 19; deg += 5)
                {
                    float x = 95f + (deg - hdg) * Ppd;                        // node-local (window x 4 -> hc 99)
                    bool lg = deg % 10 == 0;
                    var tk = ti < hTk.Length ? hTk[ti] : null; ti++;
                    if (tk == null) continue;
                    bool vis = x >= 3f && x <= 188f;
                    On(tk.gameObject, vis);
                    if (vis) Place(tk, x, 25f - (lg ? 6f : 3f) + 0f, 1f, lg ? 6f : 3f);
                    if (lg && vis && li < 10)
                    {
                        int num = (((deg % 360) + 360) % 360) / 10;
                        var lb = li < hLb.Length ? hLb[li] : null;
                        bool ok = Mathf.Abs(x - 95f) >= 21f && x - 6f >= 2f && x + 6f <= 190f;
                        if (lb != null)
                        {
                            On(lb.gameObject, ok);
                            if (ok)
                            {
                                Place(lb, x, 12f);
                                if (hLbV[li] != num) { hLbV[li] = num; HuntsmenTextFit.Apply(hLbT[li], "hdg.lb", num.ToString("00")); }
                            }
                        }
                        li++;
                    }
                }
                for (; ti < 19 && ti < hTk.Length; ti++) On(hTk[ti].gameObject, false);
                for (; li < 10 && li < hLb.Length; li++) On(hLb[li].gameObject, false);
            }
            if (trkMark != null)
            {
                float dx = Mathf.DeltaAngle(hdg, trk) * Ppd;
                bool vis = haveTrack && Mathf.Abs(dx) < 90f;
                On(trkMark.gameObject, vis);
                if (vis) Place(trkMark, 99f + dx - 3.5f, 43f);
            }
            // attitude (node 'att' window x 4, y 54; horizon centre at node-local (95, 130))
            if (rollNode != null && pitchT != null && pitchTLadder != null && attNode != null && bankPtr != null && fpmNode != null)
            {
                rollNode.localRotation = Quaternion.Euler(0f, 0f, roll);
                pitchT.anchoredPosition = new Vector2(0f, -pitch * K);
                float drift = Mathf.Clamp(Mathf.DeltaAngle(hdg, trk), -8f, 8f);      // moves the flight-path marker only; the ladder and the horizon line have no side offset (director 2026-11-13)
                pitchTLadder.anchoredPosition = Vector2.zero;
                bankPtr.localRotation = Quaternion.Euler(0f, 0f, Mathf.Clamp(roll, -50f, 50f));
                bool show = haveTrack && ac.speed > 10f;
                On(fpmNode.gameObject, show);
                if (show) Place(fpmNode, 95f + drift * K - 14f, 130f + (pitch - fpa) * K - 12f);
            }
            if (stbyRollNode != null && stbyPitchT != null)
            {
                stbyRollNode.localRotation = Quaternion.Euler(0f, 0f, roll);
                stbyPitchT.anchoredPosition = new Vector2(0f, -pitch * StbyK);
            }
            Tape(spdNode, sTk, sLb, sLbT, sLbV, 17, spd, 10f, 20f, 1.2f, true, 41f - 5f, 113f);
            Tape(altNode, aTk, aLb, aLbT, aLbV, 21, alt, imp ? 50f : 20f, imp ? 250f : 100f, imp ? 0.152f : 0.5f, false, 0f, 113f);
        }

        // speed / altitude tape: node masked to window y 113-267; value v at window y 184
        void Tape(Transform node, Transform[] tkA, Transform[] lbA, Text[] lbT, int[] lbV, int tickLimit, float v, float step, float labelStep, float ppu, bool speed, float rightX, float topY)
        {
            if (node == null) return;
            int ti = 0, li = 0;
            float span = 90f / ppu;
            for (float val = Mathf.Ceil((v - span) / step) * step; val <= v + span; val += step)
            {
                if (val < 0f) continue;
                float y = 184f - (val - v) * ppu - topY;                      // node-local, y down
                bool lg = Mathf.Abs(val % labelStep) < 0.01f || Mathf.Abs(val % labelStep - labelStep) < 0.01f;
                if (ti >= tkA.Length) break;
                var tk = tkA[ti];
                ti++;
                On(tk.gameObject, true);
                float len = lg ? 7f : 4f;
                Place(tk, speed ? rightX + 5f - len - 5f + 0f : 1f, y - 0.5f, len, 1f);
                if (lg && Mathf.Abs(y + topY - 184f) > 15f && li < 8)
                {
                    int slot = li++;
                    if (slot < lbA.Length)
                    {
                        On(lbA[slot].gameObject, true); Place(lbA[slot], speed ? 27f : 8f, y);
                        int rv = Mathf.RoundToInt(val);
                        if (lbV[slot] != rv) { lbV[slot] = rv; HuntsmenTextFit.Apply(lbT[slot], speed ? "tape.spd.lb" : "tape.alt.lb", rv.ToString()); }
                    }
                }
            }
            for (; ti < tickLimit && ti < tkA.Length; ti++) On(tkA[ti].gameObject, false);
            for (; li < 8 && li < lbA.Length; li++) On(lbA[li].gameObject, false);
        }

        // ------------------------------------------------------------------------------------------------ weapons: stores page, bays, selected set
        // The 4 Hz block builds no lists, closures or LINQ and looks nothing up by a string made on the spot (audit 2.2): slots are pooled, ids are made once (Ids above), and the few labels made
        // of numbers come from small caches.
        Slot[,] slots = new Slot[7, 2];
        readonly Slot[,] pool = new Slot[7, 2];
        readonly Slot[] tmpSlots = new Slot[2];
        string[] letters = new string[7];
        readonly string[] bayLab = new string[7], bayLabFor = new string[7], setNameCache = new string[7], setNameFor = new string[7], setTitleCache = new string[7];
        Slot Fresh(int c, int s, string store)
        {
            var sl = pool[c, s];
            if (sl == null) pool[c, s] = sl = new Slot();
            sl.n = 0; sl.cap = 0; sl.any = false; sl.store = store; sl.kind = -1; sl.info = null;
            return sl;
        }
        // the drawn weapon type from the game's own flags (checked against the 81 weapons of 0.34.1: bombs, anti-radiation, air-to-air by reach, air-to-ground, pods and guns)
        static int KindOf(WeaponInfo i)
        {
            if (i.bomb || i.glideBomb) return 4;
            if (i.gun || i.jammer || i.energy || i.cargo || i.troops || i.sling || !i.missile) return KPod;
            var e = i.effectiveness;
            if (e.antiRadar > Mathf.Max(e.antiAir, e.antiSurface)) return 3;
            if (e.antiAir > e.antiSurface) return i.targetRequirements.maxRange >= LongRangeM ? 0 : 1;
            return 2;
        }

        void Collect()
        {
            for (int c = 0; c < 7; c++) { letters[c] = ""; for (int s = 0; s < 2; s++) slots[c, s] = null; }
            var wm = ac.weaponManager;
            if (wm == null) return;
            for (int q = 0; q < sets.Count; q++)
            {
                var si = sets[q];
                int ci = Array.IndexOf(Codes, si.code);
                var tmp = tmpSlots; tmp[0] = null; tmp[1] = null;
                for (int i = 0; i < si.hps.Count; i++)
                {
                    int idx = si.hps[i].HardpointIndex;
                    if (!wm.HardpointsIndexes.TryGetValue(idx, out var list) || list == null) continue;
                    int n = 0, cap = 0, kind = -1; string name = ""; WeaponInfo info = null;
                    for (int k = 0; k < list.Count; k++)
                    {
                        var w = list[k];
                        if (w == null) continue;
                        n += w.ammo; cap += Mathf.Max(w.ammo, w.GetFullAmmo());
                        if (kind < 0 && w.info != null) { kind = KindOf(w.info); info = w.info; }
                        if (name == "" && w.info != null) name = (string.IsNullOrEmpty(w.info.shortName) ? w.info.weaponName : w.info.shortName ?? "").ToUpperInvariant();
                    }
                    if (cap == 0) continue;
                    int s = si.side[i] > 0 ? 1 : 0;
                    if (tmp[s] == null) tmp[s] = Fresh(ci, s, name);
                    tmp[s].n += n; tmp[s].cap += cap; tmp[s].any = true;
                    if (tmp[s].kind < 0) { tmp[s].kind = kind; tmp[s].info = info; }
                }
                if (tmp[0] == null && tmp[1] == null) continue;
                for (int s = 0; s < 2; s++) if (tmp[s] != null) slots[ci, s] = tmp[s];
                letters[ci] = si.letter;
            }
        }

        static bool AnyOf(List<Weapon> l, WeaponStation st)
        {
            for (int i = 0; i < l.Count; i++) if (l[i] != null && st.Weapons.Contains(l[i])) return true;
            return false;
        }

        // "<code> <letter>" and "SELECTED SET <code> <letter>" per code, rebuilt only when the letter changes
        string SetName(int c)
        {
            if ((object)setNameFor[c] != (object)letters[c] || setNameCache[c] == null)
            {
                setNameFor[c] = letters[c];
                setNameCache[c] = letters[c] != "" ? Codes[c] + " " + letters[c] : Codes[c];
                setTitleCache[c] = "SELECTED SET " + setNameCache[c];
            }
            return setNameCache[c];
        }

        void UpdateWeapons()
        {
            Collect();
            var wm = ac.weaponManager;
            var st = wm != null ? wm.currentWeaponStation : null;
#if NXF_ARGUS
            var advisory = argus != null ? argus.State : default;
            var recommended = advisory.PulseStoresPanel && advisory.RecommendedStation >= 0
                && advisory.RecommendedStation < ac.weaponStations.Count ? ac.weaponStations[advisory.RecommendedStation] : null;
            Color storePulse = Color.Lerp(P["pbord"], ArgusHmd.Cyan, 0.55f + 0.45f * Mathf.Cos(Time.time * 8f));
#endif
            int selCode = -1;
            if (st != null)
                for (int c = 0; c < 7 && selCode < 0; c++)
                    for (int q = 0; q < sets.Count && selCode < 0; q++)
                    {
                        var si = sets[q];
                        if (si.code != Codes[c]) continue;
                        for (int h = 0; h < si.hps.Count; h++)
                            if (wm.HardpointsIndexes.TryGetValue(si.hps[h].HardpointIndex, out var l) && l != null && AnyOf(l, st)) { selCode = c; break; }
                    }
            // one station per mounting point: the weapon as carried, the number left, the box of the selected (white) or suggested (cyan) one, open bay doors, its dot in the front view
            bool wbLoaded = slots[6, 0] != null || slots[6, 1] != null;
            for (int i = 0; i < StKey.Length; i++)
            {
                bool bay = i >= 8;
                int c = bay ? i - 4 : i / 2, n = 0, cap = 0, kind = -1; WeaponInfo info = null;
                if (!bay || (c == 6) == wbLoaded)                                     // the whole-bay load stands alone, else front and rear
                    for (int s = 0; s < 2; s++)
                    {
                        var sl = bay || s == i % 2 ? slots[c, s] : null;
                        if (sl == null) continue;
                        n += sl.n; cap += sl.cap; if (kind < 0) { kind = sl.kind; info = sl.info; }
                    }
                bool on = cap > 0, sel = on && c == selCode, rec = false;
#if NXF_ARGUS
                rec = on && RecommendsStore(recommended, Codes[c], bay ? -1 : i % 2);
#endif
                if (kind < 0) kind = KPod;
                Show(WBox[i], sel || rec); Show(WIcon[i], on); Show(FvId[i], on);
                bool open = on && HardpointDoorsOpen(Codes[c]);
                Show(WDl[i], open); Show(WDr[i], open);
                if (!on) { Txt(WNum[i], ""); continue; }
                string col = sel ? "white" : rec ? "cyan" : n == 0 ? "amber" : "mid";
                float h = kindH[kind];
                if (sel || rec)
                {
                    BoxSize(WBox[i], 16f, h + 20f);
                    RectCol(WBox[i], sel ? "selfill" : "bg", sel ? "white" : "cyan");
                }
                if (IM.TryGetValue(WIcon[i], out var icon))
                {
                    var own = StationIcons.For(info, h);
                    icon.sprite = own != null ? (n == 0 ? own.Hollow : own.Full) : n == 0 ? sprHollow[kind] : sprFull[kind];
                    icon.color = P[col];
                    float w = own != null ? own.Width : 14f;
                    icon.rectTransform.sizeDelta = new Vector2(w, h);
                    icon.rectTransform.anchoredPosition = new Vector2(iconMid[i] - w * 0.5f, icon.rectTransform.anchoredPosition.y);
                }
                Txt(WNum[i], N(n), col);
                if (TX.TryGetValue(WNum[i], out var num)) num.rectTransform.anchoredPosition = new Vector2(numAt[i].x, numAt[i].y + (kindH[0] - h));     // under the weapon, whatever its length
                if (IM.TryGetValue(FvId[i], out var dot))
                {
                    dot.sprite = n == 0 ? sprRing : sprDisc;
                    dot.color = P[col];
                    float d = DotSize[kind];
                    Place(dot.transform, dotAt[i].x - d * 0.5f, dotAt[i].y - d * 0.5f, d, d);
                }
#if NXF_ARGUS
                if (rec && !sel)
                {
                    if (T.TryGetValue(WBox[i], out var bt) && bt.Find("b") is Transform border) border.GetComponent<Image>().color = storePulse;
                    if (TX.TryGetValue(WNum[i], out var pt)) pt.color = storePulse;
                }
#endif
            }
            // the selected weapon and how many; the flight display's SELECTED SET carries the set's name
            int ammo = 0, full = 0; string storeName = "";
            if (selCode >= 0) { SetName(selCode); for (int s = 0; s < 2; s++) if (slots[selCode, s] != null) { ammo += slots[selCode, s].n; full += slots[selCode, s].cap; storeName = slots[selCode, s].store; } }
            bool reloading = st != null && st.Reloading;
            bool lowAmmo = reloading || (selCode >= 0 && ammo == 0);
            Txt("wsel.name", selCode >= 0 ? storeName : "NO WEAPON", selCode >= 0 ? "white" : "dim");
            Txt("wsel.n", selCode >= 0 ? N(ammo) : "", lowAmmo ? "amber" : "white");
            Txt("pfd.settitle", selCode >= 0 ? setTitleCache[selCode] : "SELECTED SET -");
            Txt("pfd.store", storeName);
            Rich("pfd.count", (N(ammo), lowAmmo ? "amber" : "white"), (Sl(full), lowAmmo ? "amber" : "mid"));
        }

#if NXF_ARGUS
        bool RecommendsStore(WeaponStation station, string code, int side)
        {
            if (station == null) return false;
            var wm = ac.weaponManager;
            for (int q = 0; q < sets.Count; q++)
            {
                var set = sets[q];
                if (set.code != code) continue;
                for (int i = 0; i < set.hps.Count; i++)
                {
                    if (side >= 0 && side != (set.side[i] > 0 ? 1 : 0)) continue;
                    if (wm.HardpointsIndexes.TryGetValue(set.hps[i].HardpointIndex, out var weapons)
                        && weapons != null && AnyOf(weapons, station)) return true;
                }
            }
            return false;
        }
#endif

        bool HardpointDoorsOpen(string code)
        {
            if (DoorOpen == null) return false;
            for (int q = 0; q < sets.Count; q++)
            {
                var si = sets[q];
                if (si.code != code) continue;
                for (int h = 0; h < si.hps.Count; h++)
                {
                    var hp = si.hps[h];
                    if (hp == null || hp.bayDoors == null) continue;
                    for (int d = 0; d < hp.bayDoors.Length; d++) if (hp.bayDoors[d] != null && DoorOpen(hp.bayDoors[d]) > 0.1f) return true;     // typed field reference: no boxing
                }
            }
            return false;
        }

        // ------------------------------------------------------------------------------------------------ engines (game signals: RPM ratio, thrust / max thrust, damage and failure events)
        string EngState(int i) => engFailed[i] ? "FAILED" : engDamaged[i] ? "DAMAGED" : "OK";
        static string EngCol(string s) => s == "FAILED" ? "red" : s == "DAMAGED" ? "amber" : "green";
        void UpdateEngines()
        {
            for (int i = 0; i < 2; i++)
            {
                string state = i < engines.Count ? EngState(i) : "OK";
                var pn = T.TryGetValue(EngPanel[i], out var panel) ? panel : null;
                if (pn != null) { var b = pn.Find("b"); if (b != null) b.GetComponent<Image>().color = P[state == "OK" ? "pbord" : EngCol(state)]; }
                Txt(EngStateId[i], state == "OK" ? "" : state, EngCol(state));
                if (i >= engines.Count) continue;
                var e = engines[i];
                float rpm = Mathf.Clamp01(e.GetRPMRatio()), mx = e.GetMaxThrust(), thr = mx > 0f ? Mathf.Clamp01(e.GetThrust() / mx) : 0f;
                Dial(EngRpmId[i], rpm, state); Dial(EngThrId[i], thr, state);
                Txt(EngRpmV[i], Pct(Mathf.RoundToInt(rpm * 100f)), rpm > 0f ? "white" : "red");
                Txt(EngThrV[i], Pct(Mathf.RoundToInt(thr * 100f)), thr > 0f ? "white" : "red");
            }
        }
        void Dial(string id, float frac, string state) => DialCol(id, frac, frac > 0f ? EngCol(state) : "red");
        void DialCol(string id, float frac, string col)
        {
            if (!T.TryGetValue(id, out var d)) return;
            var arc = d.Find("Arc").GetComponent<Image>(); arc.fillAmount = 0.75f * frac; arc.color = P[col];
            d.Find("Needle").localRotation = Quaternion.Euler(0f, 0f, -(135f + 270f * frac + 90f));
        }

        // ------------------------------------------------------------------------------------------------ fuel page (B)
        readonly Dictionary<string, FuelTank> byKey = new Dictionary<string, FuelTank>();
        readonly Dictionary<FuelTank, string> tankKeys = new Dictionary<FuelTank, string>();      // the part name of each tank, made once
        int fKg = int.MinValue, fMass = int.MinValue, fTwr = int.MinValue, fMm = int.MinValue, fRange = int.MinValue, fFlow = int.MinValue;
        string fBingo, fKgState;
#if !NXF_ARGUS
        static readonly string BingoStr = ((int)BingoKg).ToString();
#endif
        void UpdateFuel()
        {
            float cap = 0f, kg = 0f;
            byKey.Clear();
            var tanks = ac.GetFuelTanks();
            for (int i = 0; i < tanks.Count; i++)
            {
                var t = tanks[i];
                if (t == null) continue;
                cap += t.GetCapacity(); kg += t.GetLevel();
                if (!tankKeys.TryGetValue(t, out var key)) tankKeys[t] = key = TankKey(t);
                byKey[key] = t;
            }
            float ratio = cap > 0f ? kg / cap : 0f;
            string fs = ratio >= 0.5f ? "ok" : ratio >= 0.2f ? "caution" : "fail";
            string fill = fs == "ok" ? "fill_ok" : fs == "caution" ? "fill_caution" : "fill_fail", line = fs == "ok" ? "mid" : fs == "caution" ? "amber" : "red";
            for (int zi = 0; zi < Zones.Length; zi++)
            {
                float zc = 0f, zk = 0f;
                var parts = ZoneParts[Zones[zi]];
                for (int pi = 0; pi < parts.Length; pi++) if (byKey.TryGetValue(parts[pi], out var t)) { zc += t.GetCapacity(); zk += t.GetLevel(); }   // a broken-off part counts as empty
                float lv = zc > 0f ? zk / zc : 0f;
                if (IM.TryGetValue(TankFill[zi], out var im)) { im.fillAmount = lv; im.color = P[fill]; }
                if (IM.TryGetValue(TankLine[zi], out var ln)) ln.color = P[line];
                Txt(TankPct[zi], Pct(Mathf.RoundToInt(lv * 100f)), "white");
            }
            // declutter 2026-11-29: one total on the page (kg); it carries the fuel state colour the percent used to carry (fu.pct is no longer in the layout)
            int kgI = Mathf.RoundToInt(kg);
            if (kgI != fKg || (object)fs != (object)fKgState) { fKg = kgI; fKgState = fs; Txt("fu.kg", kgI.ToString(), fs == "ok" ? "white" : fs == "caution" ? "amber" : "red"); }      // the label under it is "KG" in both unit settings, so the value is kilograms in both (director 2026-11-13: "fuel label is kg")
            // flow: kg lost between readings, smoothed over about 5 s (the game has no fuel-flow signal)
            float now = Time.unscaledTime;
            if (lastKg >= 0f && now - lastKgTime >= 0.9f)
            {
                float inst = Mathf.Max(0f, (lastKg - kg) / (now - lastKgTime) * 60f);
                flow = flow <= 0f && inst > 0f ? inst : Mathf.Lerp(flow, inst, 0.2f);
                lastKg = kg; lastKgTime = now;
            }
            else if (lastKg < 0f) { lastKg = kg; lastKgTime = now; }
            float gs = 0f; var rb = ac.CockpitRB(); if (rb != null) gs = new Vector2(rb.velocity.x, rb.velocity.z).magnitude * 3.6f;
            bool havFlow = flow > 1f && kg > 0f;
            int mm = havFlow ? Mathf.RoundToInt(kg / flow) : -1, rangeKm = havFlow ? Mathf.RoundToInt(kg / flow / 60f * gs) : -1, flowI = Mathf.RoundToInt(flow);
#if NXF_ARGUS
            if (glass != null) { glass.FuelKg = Mathf.RoundToInt(kg); glass.Minutes = mm; glass.RangeKm = rangeKm; }
#endif
            if (mm != fMm || rangeKm != fRange || flowI != fFlow)                       // the three rich labels are rebuilt only when one of their numbers changed
            {
                fMm = mm; fRange = rangeKm; fFlow = flowI;
                if (havFlow)
                {
                    Rich("fu.time", ($"{mm / 60}:{mm % 60:00}", "white"));
                    Rich("fu.range", (N(rangeKm), "white"), (" KM", "dim"));
                    Rich("fu.flow", (N(flowI), "white"), (" KG/MIN", "dim"));
                }
                else
                {
                    Rich("fu.time", ("--", "dim")); Rich("fu.range", ("--", "dim"), ("", "dim")); Rich("fu.flow", (flow > 0f ? N(flowI) : "0", "white"), (" KG/MIN", "dim"));
                }
            }
            string bs = kg <= BingoKg ? "red" : kg < 1.5f * BingoKg ? "amber" : "mid";
#if NXF_ARGUS
            bool rtb = bs == "red" && argus != null && argus.State.RtbActive;
            if (showingRtb != rtb) { showingRtb = rtb; fBingo = null; }
            if (rtb)
            {
                if (fBingo == null) { fBingo = bs; Rich("fu.bingo", (BingoStr, "white"), (" KG ", "dim"), ("RTB", bs)); }
            }
            else
#endif
            if ((object)fBingo != (object)bs) { fBingo = bs; Rich("fu.bingo", (BingoStr, "white"), (" KG ", "dim"), (bs == "red" ? "CRIT" : bs == "amber" ? "LOW" : "OK", bs)); }
            // mass and TWR as the vanilla status gauges compute them; TWR counts only the engines that have not failed
            float mass = ac.GetMass();
            int massKey = Mathf.RoundToInt(mass) * 2 + (PlayerSettings.unitSystem == PlayerSettings.UnitSystem.Imperial ? 1 : 0);
            if (massKey != fMass) { fMass = massKey; Txt("fu.mass", UnitConverter.WeightReading(mass), "white"); }
            float thrust = 0f; for (int i = 0; i < engines.Count; i++) if (!engFailed[i]) thrust += engines[i].GetMaxThrust();
            float twr = thrust / Mathf.Max(mass * 9.81f, 1f);
            int twrKey = Mathf.RoundToInt(twr * 100f);
            if (twrKey != fTwr) { fTwr = twrKey; Txt("fu.twr", twr.ToString("0.00"), "white"); }
            fuelState = fs; fuelRatio = ratio;
        }
        string fuelState = "ok"; float fuelRatio = 1f;
        static string TankKey(FuelTank t)
        {
            var n = t.gameObject.name;
            return n.EndsWith("(Clone)", StringComparison.Ordinal) ? n.Substring(0, n.Length - 7) : n;
        }

        // ------------------------------------------------------------------------------------------------ strip: L1/R2 MSL squares, L2/R1 LOCK/SPK squares, telemetry, CM, caution, 2x2 chips, Pane H cheek grid
        bool mslAlertOn, lockAlertRed, lockAlertAmber;
        int alertFlash = -1;
        static readonly string[] b3 = new string[361];
        static string B3(int n) => n >= 0 && n < b3.Length ? b3[n] ?? (b3[n] = n.ToString("000")) : n.ToString("000");
        static FieldInfo cmDisplay, cmAmmo, cmEjectors;              // the fields of the game's private countermeasure station class, resolved once from the first station
        float irDisp, irTgt, rcsDisp, rcsTgt, capDisp, capTgt;
        string irCol = "green", rcsCol = "green", capCol = "green";
        bool jamSelected, stripGaugesInit;
        Image cmIrArc, cmRcsArc, cmCaretIm;
        Transform cmIrNeedle, cmRcsNeedle;
        bool stripGaugeRefsBound;

        void BindStripGaugeRefs()
        {
            if (stripGaugeRefsBound) return;
            stripGaugeRefsBound = true;
            if (T.TryGetValue("cm.ir.dial", out var id)) { cmIrArc = id.Find("Arc")?.GetComponent<Image>(); cmIrNeedle = id.Find("Needle"); }
            if (T.TryGetValue("cm.rcs.dial", out var rd)) { cmRcsArc = rd.Find("Arc")?.GetComponent<Image>(); cmRcsNeedle = rd.Find("Needle"); }
            if (T.TryGetValue("cm.caret", out var ct)) cmCaretIm = ct.GetComponent<Image>();
        }

        void AnimateStripGauges()
        {
            if (!stripGaugesInit) return;
            BindStripGaugeRefs();
            float k = 1f - Mathf.Exp(-10f * Mathf.Clamp(Time.unscaledDeltaTime, 0f, 0.1f));
            irDisp = Mathf.Lerp(irDisp, irTgt, k);
            rcsDisp = Mathf.Lerp(rcsDisp, rcsTgt, k);
            capDisp = Mathf.Lerp(capDisp, capTgt, k);
            if (cmIrArc != null) { cmIrArc.fillAmount = 0.75f * irDisp; cmIrArc.color = P[irCol]; }
            if (cmIrNeedle != null) cmIrNeedle.localRotation = Quaternion.Euler(0f, 0f, -(135f + 270f * irDisp + 90f));
            if (cmRcsArc != null) { cmRcsArc.fillAmount = 0.75f * rcsDisp; cmRcsArc.color = P[rcsCol]; }
            if (cmRcsNeedle != null) cmRcsNeedle.localRotation = Quaternion.Euler(0f, 0f, -(135f + 270f * rcsDisp + 90f));
            if (jamSelected)
            {
                BoxSize("cm.cap.lvl", 49f * capDisp, 10f);
                RectCol("cm.cap.lvl", capCol, null);
            }
        }
        internal static readonly AccessTools.FieldRef<TailHook, bool> hookDeployedRef = MakeHookRef();
        static AccessTools.FieldRef<TailHook, bool> MakeHookRef() { try { return AccessTools.FieldRefAccess<TailHook, bool>("deployed"); } catch (Exception) { return null; } }
        TailHook hook;                                               // the aircraft's tail hook, looked up once (again every 5 s while there is none), not scanned out of every part four times a second
        float hookNext;

        void UpdateAlertFlash()
        {
            if (!mslAlertOn && !lockAlertRed) { alertFlash = -1; return; }
            int lit = Mathf.Repeat(Time.timeSinceLevelLoad * 4f, 1f) < 0.55f ? 1 : 0;
            if (lit == alertFlash) return;
            alertFlash = lit;
            if (mslAlertOn)
            {
                string fl = lit == 1 ? "redfill" : "bg", ln = "red", tc = lit == 1 ? "white" : "red";
                RectCol("msl.l.box", fl, ln); RectCol("msl.r.box", fl, ln);
                RectCol("chk.msl.box", fl, ln);
                Txt("msl.l.top", "MSL", tc); Txt("msl.r.top", "MSL", tc);
                Txt("chk.msl", "MSL", tc);
            }
            if (lockAlertRed)
            {
                string fl = lit == 1 ? "redfill" : "bg", ln = "red", tc = lit == 1 ? "white" : "red";
                RectCol("spk.l.box", fl, ln); RectCol("spk.r.box", fl, ln);
                RectCol("chk.lock.box", fl, ln);
                Txt("spk.l.txt", "LOCK", tc); Txt("spk.r.txt", "LOCK", tc);
                Txt("chk.lock", "LOCK", tc);
            }
        }

        void UpdateStrip()
        {
            // missile warning: actively homing on THIS aircraft and closing
            var mw = ac.GetMissileWarningSystem();
            int mslCount = 0; float minDist = float.MaxValue, minTti = 0f; string seekerTag = ""; bool radarMslHoming = false;
            Vector3 acPos = ac.GlobalPosition().AsVector3();
            if (mw != null)
                for (int i = 0; i < mw.knownMissiles.Count; i++)
                {
                    var m = mw.knownMissiles[i];
                    if (m == null || m.disabled || m.targetID != ac.persistentID) continue;
                    Vector3 mPos = m.GlobalPosition().AsVector3();
                    Vector3 mVel = m.rb != null ? m.rb.velocity : m.transform.forward;
                    float closing = Vector3.Dot((acPos - mPos).normalized, mVel);
                    if (closing <= 0f) continue;
                    mslCount++;
                    string stype = m.GetSeekerType();
                    if (stype == "ARH" || stype == "SARH" || m.seekerMode == Missile.SeekerMode.activeLock || m.seekerMode == Missile.SeekerMode.activeSearch) radarMslHoming = true;
                    float dist = Vector3.Distance(acPos, mPos);
                    if (dist < minDist)
                    {
                        minDist = dist;
                        minTti = dist / Mathf.Max(1f, closing);
                        seekerTag = stype == "ARH" ? "ARH" : stype == "SARH" ? "SARH" : stype == "IR" ? "IR" : "OPT";
                    }
                }
            bool inbound = mslCount > 0;
            mslAlertOn = inbound;
            Show("st.msl.clr", !inbound);
            if (inbound)
                Txt("st.msl", $"{mslCount} INB {(minDist / 1000f):0.0} KM {Mathf.RoundToInt(minTti)} S", "red");
            else
                Txt("st.msl", "");
            Show("msl.l.stby", !inbound); Show("msl.r.stby", !inbound);
            if (!inbound)
            {
                RectCol("msl.l.box", "bg", "pbord"); RectCol("msl.r.box", "bg", "pbord");
                Txt("msl.l.stby", "MSL", "dim"); Txt("msl.r.stby", "MSL", "dim");
                Txt("msl.l.top", ""); Txt("msl.l.sub", ""); Txt("msl.r.top", ""); Txt("msl.r.sub", "");
                RectCol("chk.msl.box", "bg", "pbord"); Txt("chk.msl", "MSL", "dim");
            }
            else
            {
                Txt("msl.l.sub", seekerTag, "white"); Txt("msl.r.sub", seekerTag, "white");
            }

            // RWR telemetry: highest threat (GUIDE > TRACK > SEARCH > MEM)
            rwr.RemoveAll(staleWarning);
            float now = Time.unscaledTime;
            int bestRank = -1; float bestTime = -1e9f; float bestBrg = 0f; string bestName = "";
            for (int i = 0; i < rwr.Count; i++)
            {
                var r = rwr[i];
                float age = now - r.time;
                int rk = r.guide && age < 10f ? 3 : r.tracking && age < 10f ? 2 : age < 8f ? 1 : 0;
                if (rk > bestRank || (rk == bestRank && r.time > bestTime)) { bestRank = rk; bestTime = r.time; bestBrg = r.bearing; bestName = r.name; }
            }
            bool hasRwr = bestRank >= 0;
            Show("st.rwr.clr", !hasRwr);
            if (hasRwr)
            {
                string stWord = bestRank == 3 ? "GUIDE" : bestRank == 2 ? "TRK" : bestRank == 1 ? "SRCH" : "MEM";
                string rc = bestRank >= 2 ? "red" : bestRank == 1 ? "amber" : "grey";
                Txt("st.rwr.name", bestName, rc);
#if NXF_ARGUS
                Txt("st.rwr.brg", float.IsNaN(bestBrg) ? "---" : B3(Mathf.RoundToInt(bestBrg)), rc);
#else
                Txt("st.rwr.brg", B3(Mathf.RoundToInt(bestBrg)), rc);
#endif
                Txt("st.rwr.st", stWord, rc);
            }
            else
            {
                Txt("st.rwr.name", ""); Txt("st.rwr.brg", ""); Txt("st.rwr.st", "");
            }
            lockAlertRed = bestRank == 3 || radarMslHoming;
            lockAlertAmber = !lockAlertRed && bestRank == 2;
            if (!lockAlertRed)
            {
                if (lockAlertAmber)
                {
                    RectCol("spk.l.box", "ambfill", "amber"); RectCol("spk.r.box", "ambfill", "amber");
                    Txt("spk.l.txt", "SPK", "amber"); Txt("spk.r.txt", "SPK", "amber");
                    RectCol("chk.lock.box", "ambfill", "amber"); Txt("chk.lock", "LOCK", "amber");
                }
                else
                {
                    RectCol("spk.l.box", "bg", "pbord"); RectCol("spk.r.box", "bg", "pbord");
                    Txt("spk.l.txt", "LOCK", "dim"); Txt("spk.r.txt", "LOCK", "dim");
                    RectCol("chk.lock.box", "bg", "pbord"); Txt("chk.lock", "LOCK", "dim");
                }
            }
            if (mslAlertOn || lockAlertRed) { alertFlash = -1; UpdateAlertFlash(); }

            // countermeasures (FLARE count or JAM capacitor bar) + animated adaptive IR & RCS gauges
            BindStripGaugeRefs();
            int flares = -1;
            bool isJam = false;
            var cmMgr = ac.countermeasureManager;
            if (cmStations != null && cmMgr != null && cmStations.GetValue(cmMgr) is System.Collections.IList cml)
            {
                int activeIdx = (int?)cmMgr.activeIndex ?? -1;
                for (int i = 0; i < cml.Count; i++)
                {
                    var s = cml[i];
                    if (s == null) continue;
                    if (cmDisplay == null) { var tp = s.GetType(); cmDisplay = tp.GetField("displayName"); cmAmmo = tp.GetField("ammo"); cmEjectors = tp.GetField("countermeasures", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public); }
                    var dn = cmDisplay != null ? cmDisplay.GetValue(s) as string : null; var am = cmAmmo != null ? cmAmmo.GetValue(s) : null;
                    if (dn != null && dn.IndexOf("flare", StringComparison.OrdinalIgnoreCase) >= 0 && am is int a) flares = Mathf.Max(flares, 0) + a;
                    if (i == activeIdx)
                    {
                        if (cmEjectors != null && cmEjectors.GetValue(s) is System.Collections.IList ej)
                            for (int j = 0; j < ej.Count; j++) if (ej[j] is RadarJammer) { isJam = true; break; }
                        if (!isJam && dn != null && dn.IndexOf("jam", StringComparison.OrdinalIgnoreCase) >= 0) isJam = true;
                    }
                }
            }
            jamSelected = isJam;
            if (cmMgr?.GetActiveCountermeasure() is EchoStation tow)
            {
                Show("cm.flare", true);
                Show("cm.cap.bar", false); Show("cm.cap.lvl", false); Show("cm.cap.pct", false);
                string tint = tow.Out ? "cyan" : tow.ammo==0 ? "red" : "white";
                Txt("cm.mode", tow.Captured ? "CAP" : tow.Out ? "OUT" : "TOW", tint);
                Txt("cm.flare", tow.Count, tint);
                if (cmCaretIm != null) cmCaretIm.color=P[tint];
            }
            else if (!jamSelected)
            {
                Show("cm.flare", true);
                Show("cm.cap.bar", false); Show("cm.cap.lvl", false); Show("cm.cap.pct", false);
                string flCol = flares == 0 ? "red" : (flares > 0 && flares <= 15) ? "amber" : "white";
                Txt("cm.mode", "FLARE", "dim");
                if (cmCaretIm != null) cmCaretIm.color = P[flares == 0 ? "red" : (flares > 0 && flares <= 15) ? "amber" : "mid"];
                Txt("cm.flare", flares >= 0 ? N(flares) : "-", flCol);
            }
            else
            {
                Show("cm.flare", false);
                Show("cm.cap.bar", true); Show("cm.cap.lvl", true); Show("cm.cap.pct", true);
                var ps = ac.GetPowerSupply();
                float cap = ps != null ? Mathf.Clamp01(ps.GetCharge()) : 0f;
                bool jamming = ac.countermeasureTrigger && cap > 0.01f;
                capTgt = cap;
                capCol = cap < 0.20f ? "red" : jamming ? "cyan" : cap < 0.50f ? "amber" : "green";
                Txt("cm.mode", "JAM", jamming ? "cyan" : "mid");
                if (cmCaretIm != null) cmCaretIm.color = P[jamming ? "cyan" : "green"];
                Txt("cm.cap.pct", Pct(Mathf.RoundToInt(cap * 100f)), capCol == "green" ? "white" : capCol);
            }
            var ir = ac.GetIRSource();
            float irFrac = ir != null ? Mathf.Clamp01(ir.intensity / 12f) : 0f;
            irTgt = irFrac;
            irCol = irFrac >= 0.70f ? "red" : irFrac >= 0.35f ? "amber" : "green";
            Txt("cm.ir", ir != null ? Pct(Mathf.RoundToInt(irFrac * 100f)) : "", irCol == "green" ? "white" : irCol);
            float rcs = ac.RCS;
            float cleanRcs = ac.definition != null && ac.definition.radarSize > 0f ? ac.definition.radarSize : rcs;
            float rf = cleanRcs > 0f && rcs > 0f ? Mathf.Pow(rcs / cleanRcs, 0.25f) : 1f;
            rcsTgt = Mathf.Clamp01(0.15f + Mathf.Max(0f, rf - 1f) * 0.85f);
            rcsCol = rf >= 1.35f ? "red" : rf >= 1.08f ? "amber" : "green";
            Txt("cm.rcs", "x" + Mathf.Clamp(rf, 0f, 9.9f).ToString("0.0"), rcsCol == "green" ? "white" : rcsCol);
            if (!stripGaugesInit)
            {
                irDisp = irTgt; rcsDisp = rcsTgt; capDisp = capTgt;
                stripGaugesInit = true;
                AnimateStripGauges();
            }

            bool bayInh = BayInterlock.CautionFor(ac);
            var psCw = ac.GetPowerSupply();
            UpdateCautionPanel(flares, bayInh, psCw != null ? Mathf.Clamp01(psCw.GetCharge()) : 1f, psCw != null);

            // lamps (2x2 roomy chips)
            var st = ac.weaponManager != null ? ac.weaponManager.currentWeaponStation : null;
            bool armed = st != null && !st.SafetyIsOn(ac);
            Txt("lamp.wpn", armed ? "ARMED" : "SAFE", armed ? "white" : "mid"); RectCol("lamp.wpn.box", armed ? "selfill" : "panel", armed ? "green" : "pbord");
            var gs = ac.gearState;
            string gearTxt = gs == LandingGear.GearState.LockedExtended ? "DN" : gs == LandingGear.GearState.LockedRetracted ? "UP" : "MOVE";
            Txt("lamp.gear", gearTxt, gs == LandingGear.GearState.LockedExtended ? "white" : "mid");
            bool anyOpen = HardpointDoorsOpen("FB") || HardpointDoorsOpen("RB") || HardpointDoorsOpen("WB") || HardpointDoorsOpen("HW") || HardpointDoorsOpen("HL");
#if NXF_ARGUS
            if (argus != null) argus.ReportBays(anyOpen);
#endif
            Txt("lamp.bays", anyOpen ? "OPEN" : "CLSD", anyOpen ? "white" : "mid");
            if (hook == null && Time.unscaledTime >= hookNext)
            {
                hookNext = Time.unscaledTime + 5f;
                for (int i = 0; i < ac.partLookup.Count && hook == null; i++) { var p = ac.partLookup[i]; if (p != null) hook = p.GetComponentInChildren<TailHook>(); }
            }
            bool hasHook = hook != null, hookDeployed = hasHook && hookDeployedRef != null && hookDeployedRef(hook);
            Show("lamp.hook", hasHook); Show("lamp.hook.box", hasHook);
            if (hasHook) Txt("lamp.hook", hookDeployed ? "DN" : "UP", "grey");

            // Pane H: 2x4 cheek caution/warning grid (ENG L, ENG R, FUEL, MSL, LOCK, HADES, BAYS, GEAR)
            SetCheek("chk.engl", "ENG L", engFailed[0] ? 2 : engDamaged[0] ? 1 : 0);
            SetCheek("chk.engr", "ENG R", engines.Count > 1 && engFailed[1] ? 2 : engines.Count > 1 && engDamaged[1] ? 1 : 0);
            SetCheek("chk.fuel", "FUEL", fuelState == "fail" ? 2 : fuelState == "caution" ? 1 : 0);
            HadesDefence.ByAircraft.TryGetValue(ac, out var hdd);
            SetCheek("chk.hades", "HADES", HadesLight(hdd));
            SetCheek("chk.bays", "BAYS", bayInh ? 1 : anyOpen ? 3 : 0);
            SetCheek("chk.gear", "GEAR", gs == LandingGear.GearState.LockedRetracted ? 0 : (gs == LandingGear.GearState.LockedExtended ? 3 : 1));
        }

        // Dark: it would not fire by itself (off, gear down, or the pilot has it). Green: ready. Amber: firing, or on but not able
        // now (charging, or the airframe is in the way). Red: missiles it cannot get to in time.
        int HadesLight(HadesDefenceDriver laser)
        {
            if (laser == null) return 0;
#if NXF_ARGUS
            if (!laser.ReadTelemetry(out _, out bool charged)) return 0;
            if (argus != null && argus.Owns(ac))
            {
                if (argus.Talos.Hades == TalosHadesStatus.Saturated) return 2;
                if (argus.Talos.Hades == TalosHadesStatus.Masked) return 1;
            }
            return laser.Engaging || !charged ? 1 : 3;
#else
            return laser.Engaging ? 1 : HadesDefence.On ? 3 : 0;
#endif
        }

        void SetCheek(string id, string label, int state)
        {
            // state: 0 = standby, 1 = amber caution, 2 = red warning, 3 = green active
            string fl = state == 2 ? "redfill" : state == 1 ? "ambfill" : state == 3 ? "selfill" : "bg";
            string ln = state == 2 ? "red" : state == 1 ? "amber" : state == 3 ? "green" : "pbord";
            string tc = state == 2 ? "white" : state == 1 ? "amber" : state == 3 ? "mid" : "dim";
            RectCol(id + ".box", fl, ln);
            Txt(id, label, tc);
        }

        struct CwAlert { public int sev; public string lab, val, sub, col; }   // sev: 3=WARNING(red), 2=CAUTION(amber), 1=ADVISORY(cyan/green)
        readonly List<CwAlert> cwAlerts = new List<CwAlert>(12);
        float cwCycleNext;
        int cwCycleIdx;

        void UpdateCautionPanel(int flares, bool bayInh, float capCharge, bool hasPower)
        {
            cwAlerts.Clear();
            int fuelPct = Mathf.RoundToInt(Mathf.Clamp01(fuelRatio) * 100f);
            // 1. WARNINGS (sev = 3, red)
            for (int i = 0; i < engines.Count; i++)
                if (engFailed[i])
                    cwAlerts.Add(new CwAlert { sev = 3, lab = i == 0 ? "ENG L" : "ENG R", val = "FAILED", sub = "SINGLE ENG ASYM THR", col = "red" });
            if (fuelState == "fail")
                cwAlerts.Add(new CwAlert { sev = 3, lab = "FUEL", val = "CRIT " + Pct(fuelPct), sub = "RTB IMMEDIATELY", col = "red" });
#if NXF_ARGUS
            if (fcs == null) fcs = ac.GetComponent<FcsShaper>();
            if (fcs != null && fcs.failed)
                cwAlerts.Add(new CwAlert { sev = 3, lab = "FCS", val = "OFF", sub = "MANUAL CONTROL", col = "red" });
#endif
            // Critical structural damage (skip engine groups already covered by engFailed/engDamaged)
            for (int i = 0; i < faultList.Count; i++)
            {
                var (g, hp, det) = faultList[i];
                if (g == 1 || g == 2) continue;
                if (det || hp < 40f)
                    cwAlerts.Add(new CwAlert { sev = 3, lab = DmgGroupLabel[g], val = det ? "LOST" : Pct(Mathf.RoundToInt(hp)), sub = "CHECK DAMAGE PAGE", col = "red" });
            }
            // 2. CAUTIONS (sev = 2, amber)
            for (int i = 0; i < engines.Count; i++)
                if (engDamaged[i] && !engFailed[i])
                    cwAlerts.Add(new CwAlert { sev = 2, lab = i == 0 ? "ENG L" : "ENG R", val = "DAMAGED", sub = "CHECK ENGINE PAGE", col = "amber" });
            if (fuelState == "caution")
                cwAlerts.Add(new CwAlert { sev = 2, lab = "FUEL", val = "LOW " + Pct(fuelPct), sub = "REDUCE THROTTLE", col = "amber" });
#if NXF_ARGUS
            if (fcs != null && !fcs.failed && fcs.Handling != null && (fcs.Handling.Law == "DEGD" || fcs.Handling.Law == "DIRECT"))
            {
                string limSub = "G " + fcs.Handling.MaxG.ToString("0.0") + " AOA " + Mathf.RoundToInt(fcs.Handling.MaxAlpha) + "°";
                cwAlerts.Add(new CwAlert { sev = 2, lab = "FCS", val = fcs.Handling.Law == "DEGD" ? "DEGRADED" : "DIRECT", sub = limSub, col = "amber" });
            }
#endif
            if (bayInh)
                cwAlerts.Add(new CwAlert { sev = 2, lab = "BAY INH", val = "GEAR", sub = "RETRACT GEAR", col = "amber" });
            for (int i = 0; i < faultList.Count; i++)
            {
                var (g, hp, det) = faultList[i];
                if (g == 1 || g == 2) continue;
                if (!det && hp >= 40f && hp < 95f)
                    cwAlerts.Add(new CwAlert { sev = 2, lab = DmgGroupLabel[g], val = Pct(Mathf.RoundToInt(hp)), sub = "CHECK DAMAGE PAGE", col = "amber" });
            }
            if (flares == 0)
                cwAlerts.Add(new CwAlert { sev = 2, lab = "FLARES", val = "EMPTY", sub = "USE JAM / EVADE", col = "amber" });
            else if (flares > 0 && flares <= 10)
                cwAlerts.Add(new CwAlert { sev = 2, lab = "FLARES", val = "LOW " + N(flares), sub = "CONSERVE DECOYS", col = "amber" });
            if (hasPower && capCharge < 0.25f)
                cwAlerts.Add(new CwAlert { sev = 2, lab = "CAP", val = "LOW " + Pct(Mathf.RoundToInt(capCharge * 100f)), sub = "POWER RECHARGING", col = "amber" });
            // 3. ADVISORIES (sev = 1, cyan / green)
            if (HadesDefence.ByAircraft.TryGetValue(ac, out var hd) && hd != null && hd.Engaging)
                cwAlerts.Add(new CwAlert { sev = 1, lab = "HADES", val = "ENGAGE", sub = "CAP " + Pct(Mathf.RoundToInt(capCharge * 100f)), col = "cyan" });
#if NXF_ARGUS
            stripRtb = argus != null && argus.State.RtbActive;
            if (stripRtb)
            {
                bool homeOnly = argus.State.RtbReason == "HOME" && !argus.State.PulseFuelPanel;
                int hdg = Mathf.RoundToInt(Mathf.Repeat(argus.State.RtbHeadingDeg, 360f));
                int km = Mathf.RoundToInt(argus.State.RtbDistanceM * 0.001f);
                string rtbVal = B3(hdg) + "/" + N(km) + "K";
                string rtbSub = argus.State.PulseFuelPanel ? "BINGO FUEL RTB" : homeOnly ? "HDG " + B3(hdg) + " " + N(km) + " KM" : "DAMAGE RTB";
                cwAlerts.Add(new CwAlert { sev = 1, lab = "RTB", val = rtbVal, sub = rtbSub, col = homeOnly ? "green" : "amber" });
            }
#endif
            int count = cwAlerts.Count;
            if (count == 0)
            {
                cwCycleIdx = 0;
                RectCol("cw.panel", "panel", "pbord");
                Show("cw.tab", true); Show("cw.title", true);
                RectCol("cw.tab", null, "pbord"); Txt("cw.title", "STATUS", "tabtxt");
                Txt("cw.cnt", "NOMINAL", "mid");
                Txt("cw.ok", "ALL SYSTEMS NOMINAL", "mid");
                Show("cw.t1", false); Show("cw.t2", false);
                Txt("cw.l1", ""); Txt("cw.v1", ""); Txt("cw.l2", ""); Txt("cw.v2", ""); Txt("cw.sub", "");
                return;
            }
            var top = cwAlerts[0];
            string kind = top.sev == 3 ? "WARNING" : top.sev == 2 ? "CAUTION" : top.col == "green" ? "NAV" : "ARGUS";
            string cc = top.sev == 3 ? "red" : top.sev == 2 ? "amber" : top.col;
            string bgFill = top.sev == 3 ? "redfill" : top.sev == 2 ? "ambfill" : "selfill";
            RectCol("cw.panel", bgFill, cc);
            Show("cw.tab", true); Show("cw.title", true);
            RectCol("cw.tab", null, cc); Txt("cw.title", kind, "tabtxt");
            Txt("cw.ok", "");
            Show("cw.t1", true); RectCol("cw.t1", top.col, null);
            Txt("cw.l1", top.lab, top.col);
            Txt("cw.v1", top.val, top.sev == 3 ? "white" : top.col);
            if (count == 1)
            {
                cwCycleIdx = 0;
                Txt("cw.cnt", "1 ACT", cc);
                Show("cw.t2", false);
                Txt("cw.l2", ""); Txt("cw.v2", "");
                Txt("cw.sub", top.sub, "dim");
            }
            else
            {
                if (count > 2 && Time.unscaledTime >= cwCycleNext)
                {
                    cwCycleNext = Time.unscaledTime + 2.5f;
                    cwCycleIdx = (cwCycleIdx + 1) % (count - 1);
                }
                else if (count <= 2) cwCycleIdx = 0;
                int idx2 = 1 + (cwCycleIdx % (count - 1));
                var sec = cwAlerts[idx2];
                Txt("cw.cnt", count > 2 ? N(idx2 + 1) + "/" + N(count) : N(count) + " ACT", cc);
                Show("cw.t2", true); RectCol("cw.t2", sec.col, null);
                Txt("cw.l2", sec.lab, sec.col);
                Txt("cw.v2", sec.val, sec.sev == 3 ? "white" : sec.col);
                Txt("cw.sub", "");
            }
        }

        static readonly Predicate<(float time, float bearing, bool tracking, bool guide, string name)> staleWarning = StaleWarning;
        static bool StaleWarning((float time, float bearing, bool tracking, bool guide, string name) r) => Time.unscaledTime - r.time > 30f;

        // ------------------------------------------------------------------------------------------------ laser tile (the Medusa-type mount of Data/nx_laser_huntsmen.json)
        // Game signals only: the station whose WeaponInfo.energy is set, WeaponStation.SafetyIsOn (gear out / on the ground), WeaponStation.LastFiredTime (set by Laser.Fire
        // every fixed update while the trigger is held; the beam stops 0.2 s after the last one), PowerSupply.GetCharge (the game's own indicator value). Below 70 % charge
        // the supply curve (EW1 PowerSupply.supplyAtCharge) cuts the beam's output, so READY needs 70 %. No such station in the loadout = no tile.
        const float LaserFullOutput = 0.7f;
        (string lab, string val, string st)? LaserTile()
        {
            var stns = ac.weaponStations;
            if (stns == null) return null;
            WeaponStation ls = null;
            for (int i = 0; i < stns.Count; i++) if (stns[i] != null && stns[i].WeaponInfo != null && stns[i].WeaponInfo.energy) { ls = stns[i]; break; }
            if (ls == null) return null;
            var ps = ac.GetPowerSupply();
            float charge = ps != null ? ps.GetCharge() : 0f;
            // Hades Missiles Defence (HadesDefence.cs): the tile label and the automatic-engagement word come from the aircraft's marker (Data/nx_hades_<airframe>.json); without it as before
            HadesDefence.ByAircraft.TryGetValue(ac, out var hd);
            string lab = hd != null ? hd.Cfg.label : "LASER";
            if (hd != null && hd.Engaging) return (lab, hd.Cfg.engage, "caution");
            if (Time.timeSinceLevelLoad - ls.LastFiredTime < 0.25f) return (lab, "FIRING", "caution");
            if (ls.SafetyIsOn(ac)) return (lab, "SAFE", "ok");
            if (charge >= LaserFullOutput) return (lab, "READY", "ok");
            return (lab, "CHG " + Mathf.RoundToInt(charge * 100f) + "%", charge >= 0.35f ? "caution" : "fail");
        }

        // ------------------------------------------------------------------------------------------------ pane D: structural damage
        // Uplift 2026-12-13 (hs_layout.py pane_d): state chip; airframe dark where sound, hurt parts lit with a rim; a row per hurt major component; the G and
        // angle-of-attack limits and control law ARGUS computes from that damage; the way home when ARGUS says return; the Hades charge.
        Sprite[] sprFull, sprHollow;
        float[] kindH;
        readonly Vector2[] numAt = new Vector2[StKey.Length], dotAt = new Vector2[StKey.Length];
        readonly float[] iconMid = new float[StKey.Length];                       // each station picture's centre line (top-left pivot)
        readonly List<RectTransform> art = new List<RectTransform>();             // every sprite of the damage picture: one rectangle
        Vector2 artPos, artSize;
        int artGrown = -1;
        const float ArtMidX = 832f, ArtTopY = 18f, ArtGrow = 1.25f;              // nothing hurt: no rows under it, so the picture is drawn larger
        static readonly string[] gText = new string[200], degText = new string[91];
        int rtbKey = -1;
        string rtbText = "";
#if NXF_ARGUS
        FcsShaper fcs;
#endif

        // what the two pages move or swap, found once
        void CacheUplift()
        {
            Sprite Of(string id) => IM.TryGetValue(id, out var im) ? im.sprite : null;
            sprDisc = Of("tpl.disc"); sprRing = Of("tpl.ring");
            sprFull = new Sprite[Kinds.Length]; sprHollow = new Sprite[Kinds.Length]; kindH = new float[Kinds.Length];
            for (int k = 0; k < Kinds.Length; k++)
            {
                sprFull[k] = Of("tpl.wk_" + Kinds[k]); sprHollow[k] = Of("tpl.wk_" + Kinds[k] + "_o");
                kindH[k] = T.TryGetValue("tpl.wk_" + Kinds[k], out var t) ? ((RectTransform)t).sizeDelta.y : 40f;
            }
            for (int i = 0; i < StKey.Length; i++)
            {
                if (T.TryGetValue(WNum[i], out var n)) numAt[i] = ((RectTransform)n).anchoredPosition;
                if (T.TryGetValue(WIcon[i], out var w)) { var r = (RectTransform)w; iconMid[i] = r.anchoredPosition.x + r.sizeDelta.x * 0.5f; }
                if (T.TryGetValue(FvId[i], out var d)) { var r = (RectTransform)d; dotAt[i] = new Vector2(r.anchoredPosition.x + r.sizeDelta.x * 0.5f, -r.anchoredPosition.y + r.sizeDelta.y * 0.5f); }
            }
            art.Clear();
            void Art(string id) { if (T.TryGetValue(id, out var t)) art.Add((RectTransform)t); }
            Art("dm.edge");
            for (int z = 0; z < DmgZones.Length; z++) { Art(DmgZoneImg[z]); Art(DmRim[z]); }
            if (art.Count > 0) { artPos = art[0].anchoredPosition; artSize = art[0].sizeDelta; }
            artGrown = -1;
        }

        void Picture(bool sound)
        {
            int want = sound ? 1 : 0;
            if (artGrown == want) return;
            artGrown = want;
            float g = sound ? ArtGrow : 1f;
            for (int i = 0; i < art.Count; i++)
            {
                art[i].anchoredPosition = new Vector2(ArtMidX + (artPos.x - ArtMidX) * g, -(ArtTopY + (-artPos.y - ArtTopY) * g));
                art[i].sizeDelta = artSize * g;
            }
        }

        // a framed box's frame and fill, or a plain bar's fill, resized
        void BoxSize(string id, float w, float h)
        {
            if (!T.TryGetValue(id, out var t)) return;
            if (t.Find("b") is RectTransform b) { b.sizeDelta = new Vector2(w, h); if (t.Find("f") is RectTransform f) f.sizeDelta = new Vector2(w - 2f, h - 2f); }
            else if (t.Find("f") is RectTransform bar) bar.sizeDelta = new Vector2(w, h);
        }

        // the G and angle-of-attack cells: amber while the damage holds that limit down
        void Limit(string g, bool gLow, string a, bool aLow)
        {
            Txt("dm.lim.g", g, gLow ? "amber" : "white");
            RectCol("dm.lim.g.box", gLow ? "ambfill" : "panel", gLow ? "amber" : "pbord");
            Txt("dm.lim.a", a, aLow ? "amber" : "white");
            RectCol("dm.lim.a.box", aLow ? "ambfill" : "panel", aLow ? "amber" : "pbord");
        }

        void Limits()
        {
#if NXF_ARGUS
            if (fcs == null) fcs = ac.GetComponent<FcsShaper>();
            var law = fcs != null && !fcs.failed ? fcs.Handling : null;
            if (law != null && law.MaxG > 0f)
            {
                int g = Mathf.Clamp(Mathf.RoundToInt(law.MaxG * 10f), 0, gText.Length - 1), deg = Mathf.Clamp(Mathf.RoundToInt(law.MaxAlpha), 0, degText.Length - 1);
                Limit(gText[g] ?? (gText[g] = (g / 10f).ToString("0.0", System.Globalization.CultureInfo.InvariantCulture)), law.GCapacity < 0.99f,
                    degText[deg] ?? (degText[deg] = deg + "\u00b0"), law.AlphaCapacity < 0.99f);
                Txt("dm.lim.f", law.Law, law.Law == "DIRECT" ? "red" : law.Law == "DEGD" ? "amber" : "white");
                return;
            }
#endif
            Limit("--", false, "--", false); Txt("dm.lim.f", "--", "dim");
        }

        void Home()
        {
            bool on = false;
            string text = "";
#if NXF_ARGUS
            if (argus != null)
            {
                var a = argus.State;
                on = a.RtbActive;
                if (on && !a.HasDestination) text = "RTB";
                else if (on)
                {
                    int hdg = ArgusRules.Degrees(a.RtbHeadingDeg), km = ArgusRules.Km(a.RtbDistanceM), key = hdg + km * 1000;
                    if (key != rtbKey) { rtbKey = key; rtbText = "RTB " + hdg.ToString("000") + " / " + km + " KM"; }
                    text = rtbText;
                }
            }
#endif
            Show("dm.rtb.box", on);
            Txt("dm.rtb", text);
        }

        void Hades()
        {
            var lz = LaserTile();
            bool on = lz.HasValue;
            Show("dm.had.box", on); Show("dm.had.bar", on); Show("dm.had.lvl", on);
            if (!on) { Txt("dm.had.lab", ""); Txt("dm.had.val", ""); return; }
            var (lab, val, state) = lz.Value;
            string col = state == "caution" ? "amber" : state == "fail" ? "red" : "green";
            RectCol("dm.had.box", state == "caution" ? "ambfill" : state == "fail" ? "redfill" : "selfill", col);
            Txt("dm.had.lab", lab, "dim");
            Txt("dm.had.val", val, col);
            var ps = ac.GetPowerSupply();
            BoxSize("dm.had.lvl", 23f * Mathf.Clamp01(ps != null ? ps.GetCharge() : 0f), 3f);
            RectCol("dm.had.lvl", col, null);
        }

        readonly List<(UnitPart part, int zone)> partZones = new List<(UnitPart, int)>();
        readonly float[] zoneHp = new float[DmgZones.Length];
        readonly bool[] zoneDet = new bool[DmgZones.Length];
        readonly List<(int zone, float hp, bool det)> faultList = new List<(int, float, bool)>();
        int cachedPartsCount = -1;

        internal static int ZoneOfPart(string name)
        {
            // exact part name (NX_Wing_Mid_L -> Wing_Mid_L); gear parts -> GEAR; the root / anything unnamed -> the centre fuselage (as before)
            if (string.IsNullOrEmpty(name)) return -1;
            if (name.IndexOf("GEAR", StringComparison.OrdinalIgnoreCase) >= 0) return ZGear;
            string n = name.StartsWith("NX_", StringComparison.Ordinal) ? name.Substring(3) : name;
            int i = Array.IndexOf(DmgZones, n);
            if (i >= 0) return i;
            if (n.IndexOf("Fin_L", StringComparison.OrdinalIgnoreCase) >= 0) return Array.IndexOf(DmgZones, "Engine_Aft_L");      // the fins ride on the aft engine sections
            if (n.IndexOf("Fin_R", StringComparison.OrdinalIgnoreCase) >= 0) return Array.IndexOf(DmgZones, "Engine_Aft_R");
            return ZCentre;
        }

        void UpdateSystems()
        {
            // per-part structural damage from ac.partLookup + engine states
            if (ac.partLookup != null && ac.partLookup.Count != cachedPartsCount)
            {
                cachedPartsCount = ac.partLookup.Count;
                partZones.Clear();
                for (int i = 0; i < ac.partLookup.Count; i++)
                {
                    var p = ac.partLookup[i];
                    if (p == null) continue;
                    int z = ZoneOfPart(p.gameObject.name);
                    if (z >= 0) partZones.Add((p, z));
                }
            }
            for (int z = 0; z < DmgZones.Length; z++) { zoneHp[z] = 100f; zoneDet[z] = false; }
            for (int i = 0; i < partZones.Count; i++)
            {
                var (p, z) = partZones[i];
                if (p == null || p.IsDetached()) { zoneHp[z] = 0f; zoneDet[z] = true; continue; }
                float hp = Mathf.Clamp(p.hitPoints, 0f, 100f);
                if (hp < zoneHp[z]) zoneHp[z] = hp;
            }
            for (int i = 0; i < engines.Count && i < 2; i++)
            {
                int z = i == 0 ? ZEngL : ZEngR;
                if (engFailed[i]) { zoneHp[z] = 0f; zoneDet[z] = true; }
                else if (engDamaged[i] && zoneHp[z] > 65f) zoneHp[z] = 65f;
            }
#if NXF_ARGUS
            if (argus != null)
            {
                uint lost = 0;
                DamageSide wing = DamageSide.None;
                DamageSide engine = (engFailed[0] ? DamageSide.Left : 0) | (engFailed[1] ? DamageSide.Right : 0);
                for (int z = 0; z < DmgZones.Length; z++)
                {
                    // Engine failure also marks the zone detached for the diagram.
                    if (zoneDet[z] && !(z == ZEngL && engFailed[0]) && !(z == ZEngR && engFailed[1]))
                        lost |= 1u << z;
                    if (zoneHp[z] < 40f && DmgZones[z].StartsWith("Wing_", StringComparison.Ordinal))
                        wing |= DmgZones[z].EndsWith("_L", StringComparison.Ordinal) ? DamageSide.Left : DamageSide.Right;
                }
                argus.ReportDamage(lost, engine, wing, LossLabels);
            }
#endif
            for (int z = 0; z < DmgZones.Length; z++)
            {
                bool gone = zoneDet[z];
                bool crit = gone || zoneHp[z] < 40f;
                bool dmg = !crit && zoneHp[z] < 95f;
                if (IM.TryGetValue(DmgZoneImg[z], out var zim)) zim.color = P[gone ? "redfill" : crit ? "red" : dmg ? "amber" : "grid"];       // a part that is gone shows dark red
                Show(DmRim[z], crit || dmg);
                if ((crit || dmg) && IM.TryGetValue(DmRim[z], out var rim)) rim.color = P[crit ? "red" : "amber"];
            }
            faultList.Clear();
            for (int g = 0; g < DmgGroups.Length; g++)
            {
                float hp = 100f; bool det = false;
                foreach (int z in DmgGroups[g]) { if (z < 0) continue; if (zoneHp[z] < hp) hp = zoneHp[z]; det |= zoneDet[z]; }
                if (hp < 95f || det) faultList.Add((g, det ? 0f : hp, det));
            }
            // sort worst-first: lowest HP / a lost part first
            for (int i = 1; i < faultList.Count; i++)
            {
                var it = faultList[i]; int j = i - 1;
                while (j >= 0 && (it.hp < faultList[j].hp)) { faultList[j + 1] = faultList[j]; j--; }
                faultList[j + 1] = it;
            }
            bool sound = faultList.Count == 0, critical = false;
            Picture(sound);
            Txt("dm.none", sound ? "ALL NOMINAL" : "", "green");
            for (int k = 0; k < 3; k++)
            {
                bool on = k < faultList.Count;
                Show(DmRow[k], on); Show(DmTick[k], on); Show(DmBar[k], on);
                if (!on) { Show(DmLvl[k], false); Txt(DmS[k], ""); Txt(DmV[k], ""); continue; }
                var (g, hp, det) = faultList[k];
                int ei = g == 1 ? 0 : g == 2 ? 1 : -1;                                       // engine groups carry the engine's own state
                bool eFail = ei >= 0 && ei < engines.Count && engFailed[ei], eDmg = ei >= 0 && ei < engines.Count && engDamaged[ei];
                float worst = 100f; bool partLost = false;
                foreach (int z in DmgGroups[g]) { if (z < 0) continue; if (zoneHp[z] < worst) worst = zoneHp[z]; partLost |= zoneDet[z] && !((z == ZEngL || z == ZEngR) && eFail); }
                bool crit = eFail || det || worst < 40f;
                string col = crit ? "red" : "amber";
                float level = eFail || partLost ? 0f : Mathf.Clamp01(worst / 100f);
                Txt(DmS[k], DmgGroupLabel[g], "white");
                Txt(DmV[k], eFail ? "FAIL" : partLost ? "LOST" : eDmg && worst >= 65f ? "DMG" : Pct(Mathf.RoundToInt(worst)), col);
                RectCol(DmRow[k], crit ? "redfill" : "panel", null);
                RectCol(DmTick[k], col, null);
                Show(DmLvl[k], level > 0f);
                BoxSize(DmLvl[k], 25f * level, 3f);
                RectCol(DmLvl[k], col, null);
            }
            for (int g = 0; g < faultList.Count; g++)
            {
                var (grp, hp, det) = faultList[g];
                critical |= det || hp < 40f || (grp == 1 && engines.Count > 0 && engFailed[0]) || (grp == 2 && engines.Count > 1 && engFailed[1]);
            }
            string word = sound ? "NOMINAL" : critical ? "CRITICAL" : "DAMAGED", edge = sound ? "mid" : critical ? "red" : "amber";
            Txt("dm.chip", word, edge);
            RectCol("dm.chip.box", sound ? "selfill" : critical ? "redfill" : "ambfill", edge);
            Limits();
            Home();
            Hades();
            // radar header: ON / OFF from the radar's own flag, OPTICAL when the aircraft has no radar
            Txt("rd.state", ac.radar != null ? (ac.radar.activated ? "ON" : "OFF") : "OPTICAL", ac.radar != null && !ac.radar.activated ? "grey" : "mid");
        }

    }
}
