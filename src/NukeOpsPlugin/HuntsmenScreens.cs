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
        const float BingoKg = 1200f;                  // layout JSON bingo_kg
        static readonly Dictionary<string, Color> P = new Dictionary<string, Color>
        {
            ["green"] = C(26, 255, 90), ["mid"] = C(70, 225, 120), ["dim"] = C(168, 222, 186), ["faint"] = C(52, 104, 72), ["amber"] = C(255, 176, 32),
            ["red"] = C(255, 48, 40), ["white"] = C(225, 235, 230), ["grey"] = C(160, 170, 165), ["grid"] = C(22, 70, 40), ["bg"] = C(7, 11, 9),
            ["selfill"] = C(8, 52, 26), ["ambfill"] = C(60, 38, 6), ["redfill"] = C(90, 16, 12), ["panel"] = C(12, 21, 16), ["pbord"] = C(30, 86, 52),
            ["tabtxt"] = C(180, 236, 198), ["fired"] = C(70, 105, 82), ["tankback"] = C(4, 20, 10), ["fill_ok"] = C(11, 84, 40), ["fill_caution"] = C(160, 104, 12),
            ["fill_fail"] = C(160, 30, 24),
        };
        static Color C(int r, int g, int b) => new Color(r / 255f, g / 255f, b / 255f, 1f);
        static readonly Dictionary<string, string> hexCache = new Dictionary<string, string>();
        static string Hex(string n) { if (!hexCache.TryGetValue(n, out var h)) hexCache[n] = h = ColorUtility.ToHtmlStringRGB(P[n]); return h; }       // made once per palette name (the same string object each time)

        // ------------------------------------------------------------------------------------------------ state
        Aircraft ac;
        Transform root;
        Sprite sprDisc, sprRingDot;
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
        static string[] MakeStn(string post) { var a = new string[8]; for (int c = 0; c < 4; c++) for (int s = 0; s < 2; s++) a[c * 2 + s] = "stn." + Codes[c] + "." + s + post; return a; }
        static readonly string[] StnId = MakeStn(""), StnCode = MakeStn(".code");     // [code * 2 + side] of the four marker sets
        static readonly string[] HdoorId = Ids("hdoor.", "", 2), DotId = Ids("Dot_", "", 24), TileId = Ids("Tile_", "", 3);
        static readonly string[] BayKeys = { "FB", "RB", "WB" }, BayBox = { "Bay_FB", "Bay_RB", "Bay_WB" }, DoorSide = { "Door_l", "Door_r" };
        static readonly string[] EngPanel = Ids("eng.", ".panel", 2), EngStateId = Ids("eng.", ".state", 2), EngRpmId = Ids("eng.", ".rpm", 2), EngThrId = Ids("eng.", ".thr", 2),
            EngRpmV = Ids("eng.", ".rpm.v", 2), EngThrV = Ids("eng.", ".thr.v", 2);
        static string[] ZoneIds(string post) { var a = new string[Zones.Length]; for (int i = 0; i < a.Length; i++) a[i] = "tank." + Zones[i] + post; return a; }
        static readonly string[] TankFill = ZoneIds(".fill"), TankLine = ZoneIds(".line"), TankPct = ZoneIds(".pct");
        static readonly string[] DmS = Ids("dm.", ".s", 3);
        static readonly string[] numStr = new string[1024], slashStr = new string[1024], pctStr = new string[201];
        static string N(int n) => n >= 0 && n < numStr.Length ? numStr[n] ?? (numStr[n] = n.ToString()) : n.ToString();
        static string Sl(int n) => n >= 0 && n < slashStr.Length ? slashStr[n] ?? (slashStr[n] = "/" + n) : "/" + n;
        static string Pct(int n) => n >= 0 && n < pctStr.Length ? pctStr[n] ?? (pctStr[n] = n + "%") : n + "%";

        sealed class Slot { public int n, cap; public bool any; public string store = ""; public int ln = -1, lc = -1; public string label = ""; }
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
            foreach (var app in tacScreen.GetComponentsInChildren<HUDApp>(true)) if (!app.gameObject.activeInHierarchy) s.sleeping.Add(app);
            GuardTargetCam(s.ac);
            if (s.ac == null) { Plugin.Log.LogWarning("Huntsmen screens: not an Aircraft, screens stay static"); return; }
            foreach (var t in root.GetComponentsInChildren<Transform>(true)) s.T[t.name] = t;
            foreach (var kv in s.T) { var tx = kv.Value.GetComponent<Text>(); if (tx != null && !s.TX.ContainsKey(kv.Key)) s.TX[kv.Key] = tx; }
            foreach (var kv in s.T) { var im = kv.Value.GetComponent<Image>(); if (im != null && !s.IM.ContainsKey(kv.Key)) s.IM[kv.Key] = im; }
            var d0 = root.Find("stn.HW.0/Dot_0")?.GetComponent<Image>();
            var r0 = root.Find("stn.HW.0/RingTpl")?.GetComponent<Image>();
            s.sprDisc = d0 != null ? d0.sprite : null;
            s.sprRingDot = r0 != null ? r0.sprite : s.sprDisc;
            EnsureFonts(root);
            ScreenCrisp.Attach(tacScreen, root, aircraft);         // own supersampled render texture when the prefab carries render parameters (Data/nx_screens_<aircraft>.json)
            s.Bind();
            s.CachePfd();
            HuntsmenRadarMap.Attach(tacScreen, root, s.ac);         // main radar screen as map + radar warning overlay when the prefab has Canvas/NxHuntsmen/radarmap
            HuntsmenCombatPortal.Attach(tacScreen, root, s.ac);     // 6th-gen unified fused attack + EW portal over left PFD horizon on target lock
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
                eng.OnEngineDamage += dmg; eng.OnEngineDisable += dis;
                unsubscribe.Add(() => { eng.OnEngineDamage -= dmg; eng.OnEngineDisable -= dis; });
                engines.Add(eng);
            }
            // radar warnings (the game's own event): kept with active/memory timestamps
            Action<Aircraft.OnRadarWarning> rw = w =>
            {
                if (w.emitter == null) return;
                var d = w.emitter.transform.position - ac.transform.position;
                float brg = Mathf.Repeat(Mathf.Atan2(d.x, d.z) * Mathf.Rad2Deg, 360f);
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
            try { UpdatePfd(); UpdateAlertFlash(); errPfd = 0; }
            catch (Exception e) { Fail("flight display", e, ref errPfd); }
            if (broken || Time.unscaledTime < next) return;
            next = Time.unscaledTime + 0.25f;
            try { UpdateWeapons(); UpdateEngines(); UpdateFuel(); UpdateStrip(); UpdateSystems(); errBlock = 0; }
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
            sl.n = 0; sl.cap = 0; sl.any = false; sl.store = store;
            return sl;
        }
        static string Rounds(Slot sl)
        {
            if (sl.ln != sl.n || sl.lc != sl.cap) { sl.ln = sl.n; sl.lc = sl.cap; sl.label = sl.n + "/" + sl.cap; }
            return sl.label;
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
                    int n = 0, cap = 0; string name = "";
                    for (int k = 0; k < list.Count; k++)
                    {
                        var w = list[k];
                        if (w == null) continue;
                        n += w.ammo; cap += Mathf.Max(w.ammo, w.GetFullAmmo());
                        if (name == "" && w.info != null) name = (string.IsNullOrEmpty(w.info.shortName) ? w.info.weaponName : w.info.shortName ?? "").ToUpperInvariant();
                    }
                    if (cap == 0) continue;
                    int s = si.side[i] > 0 ? 1 : 0;
                    if (tmp[s] == null) tmp[s] = Fresh(ci, s, name);
                    tmp[s].n += n; tmp[s].cap += cap; tmp[s].any = true;
                }
                if (tmp[0] == null && tmp[1] == null) continue;
                for (int s = 0; s < 2; s++) if (tmp[s] != null) slots[ci, s] = tmp[s];
                letters[ci] = si.letter;
            }
        }

        static string RoundsCol(int n, int cap, bool sel) => n == 0 ? (sel ? "amber" : "grey") : n < cap ? "white" : (sel ? "green" : "mid");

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
            int fired = 0;
            for (int c = 0; c < 7; c++) for (int s = 0; s < 2; s++) if (slots[c, s] != null) fired += slots[c, s].cap - slots[c, s].n;
            bool wbLoaded = slots[6, 0] != null;
            // dot-based wing/heater markers (HW HL PI PO): empty hardpoints completely hidden
            for (int c = 0; c < 4; c++)
                for (int s = 0; s < 2; s++)
                {
                    string id = StnId[c * 2 + s];
                    if (!T.TryGetValue(id, out var node)) continue;
                    var sl = slots[c, s]; bool sel = c == selCode;
                    bool showStn = sl != null;
                    node.gameObject.SetActive(showStn);
                    if (T.TryGetValue(StnCode[c * 2 + s], out var codeT))
                    {
                        codeT.gameObject.SetActive(showStn);
                        if (showStn)
                        {
                            var mk = node.GetComponent<Marker>();
                            if (!mk) { var r0 = (RectTransform)node; mk = node.gameObject.AddComponent<Marker>(); mk.cx = r0.anchoredPosition.x; mk.cy = -r0.anchoredPosition.y; }
                            int cap = Mathf.Min(sl.cap, 8), cols = cap > 3 ? 2 : 1, rows = (cap + cols - 1) / cols;
                            float bw = cols * 6f + 1f, bh = rows * 6f + 2f;
                            Place(node, mk.cx - bw * 0.5f, mk.cy - bh * 0.5f, bw, bh);
                            for (int i = 0; i < 8; i++)
                            {
                                var dot = node.Find(DotId[i]);
                                if (dot == null) continue;
                                bool on = i < cap;
                                dot.gameObject.SetActive(on);
                                if (!on) continue;
                                Place(dot, 1f + (i % cols) * 6f, 1f + (i / cols) * 6f, 5f, 5f);
                                var im = dot.GetComponent<Image>();
                                bool loaded = i < sl.n;
                                im.sprite = loaded ? sprDisc : sprRingDot;
                                im.color = P[loaded ? (sel ? "green" : "mid") : (sel ? "amber" : "fired")];
                            }
                            var ct = codeT.GetComponent<Text>();
                            bool above = c == 1 || c == 2;
                            HuntsmenTextFit.Apply(ct, StnCode[c * 2 + s], Codes[c] + " " + N(sl.n));
                            ct.color = P[sel ? "white" : "mid"];
                            float nudge = c == 0 ? (s == 0 ? -3f : 3f) : 0f;
                            var cr = (RectTransform)codeT; cr.pivot = new Vector2(0.5f, above ? 0f : 1f); ct.alignment = above ? TextAnchor.LowerCenter : TextAnchor.UpperCenter;
                            cr.anchoredPosition = new Vector2(mk.cx + nudge, -(above ? mk.cy - bh * 0.5f - 1f : mk.cy + bh * 0.5f + 2f));
                        }
                    }
                }
            for (int s = 0; s < 2; s++)
                if (T.TryGetValue(HdoorId[s], out var hd) && T.TryGetValue(StnId[0 * 2 + s], out var a) && T.TryGetValue(StnId[1 * 2 + s], out var b2))
                {
                    bool anyHtr = slots[0, s] != null || slots[1, s] != null;
                    hd.gameObject.SetActive(anyHtr);
                    if (!anyHtr) continue;
                    float x0 = float.MaxValue, y0 = float.MaxValue, x1 = float.MinValue, y1 = float.MinValue;
                    for (int hc = 0; hc < 2; hc++)
                    {
                        if (slots[hc, s] == null) continue;
                        var rr0 = (RectTransform)(hc == 0 ? a : b2);
                        x0 = Mathf.Min(x0, rr0.anchoredPosition.x); y0 = Mathf.Min(y0, -rr0.anchoredPosition.y);
                        x1 = Mathf.Max(x1, rr0.anchoredPosition.x + rr0.sizeDelta.x); y1 = Mathf.Max(y1, -rr0.anchoredPosition.y + rr0.sizeDelta.y);
                    }
                    x0 -= 2f; y0 -= 2f; x1 += 2f; y1 += 2f;
                    Place(hd, x0, y0, x1 - x0, y1 - y0);
                    float w = x1 - x0, h2 = y1 - y0;
                    ((RectTransform)hd.Find("t")).sizeDelta = new Vector2(w, 1f);
                    var bb = (RectTransform)hd.Find("b"); bb.sizeDelta = new Vector2(w, 1f); bb.anchoredPosition = new Vector2(0f, -(h2 - 1f));
                    var ll = (RectTransform)hd.Find("l"); ll.sizeDelta = new Vector2(1f, h2);
                    var rr = (RectTransform)hd.Find("r"); rr.sizeDelta = new Vector2(1f, h2); rr.anchoredPosition = new Vector2(w - 1f, 0f);
                    bool open = HardpointDoorsOpen("HW") || HardpointDoorsOpen("HL");
                    var col = P[open ? "white" : "dim"];
                    for (int ci = 0; ci < hd.childCount; ci++) hd.GetChild(ci).GetComponent<Image>().color = col;
                }
            // bays (halves or whole bay, dot-based, empty hidden)
            var bays = T.TryGetValue("bays", out var bt) ? bt : null;
            if (bays != null)
                for (int bi = 0; bi < 3; bi++)
                {
                    string k = BayKeys[bi];
                    int c = Array.IndexOf(Codes, k);
                    var box = bays.Find(BayBox[bi]);
                    bool hasAny = slots[c, 0] != null || slots[c, 1] != null;
                    bool visible = (k == "WB" ? wbLoaded : !wbLoaded) && hasAny;
                    box.gameObject.SetActive(visible);
                    if (!visible) continue;
                    bool sel = c == selCode;
                    var rt = (RectTransform)box; float bh = rt.sizeDelta.y;
                    box.Find("b").GetComponent<Image>().color = P[sel ? "green" : "pbord"];
                    box.Find("f").GetComponent<Image>().color = P[sel ? "selfill" : "bg"];
                    int bayTot = (slots[c, 0] != null ? slots[c, 0].n : 0) + (slots[c, 1] != null ? slots[c, 1].n : 0);
                    var lab = box.Find("lab").GetComponent<Text>();
                    HuntsmenTextFit.Apply(lab, "bay.lab", k + " " + N(bayTot)); lab.color = P[sel ? "white" : "mid"];
                    for (int pi = 0; pi < 24; pi++) { var p = box.Find(DotId[pi]); if (p != null && p.gameObject.activeSelf) p.gameObject.SetActive(false); }
                    float hw = 15f;
                    if (k == "WB")
                    {
                        var sl = slots[6, 0] ?? slots[6, 1];
                        if (sl != null)
                        {
                            int cap = Mathf.Min(sl.cap, 24), cols = cap > 8 ? 4 : 3, rows = (cap + cols - 1) / cols;
                            float gw = cols * 6f - 1f, gx0 = hw - gw * 0.5f, pitch = Mathf.Max(6f, Mathf.Min(10f, (bh - 16f) / Mathf.Max(1, rows)));
                            for (int i = 0; i < cap; i++)
                            {
                                var dot = box.Find(DotId[i]); if (dot == null) continue;
                                dot.gameObject.SetActive(true);
                                Place(dot, gx0 + (i % cols) * 6f, 15f + (i / cols) * pitch, 5f, 5f);
                                var im = dot.GetComponent<Image>();
                                bool loaded = i < sl.n;
                                im.sprite = loaded ? sprDisc : sprRingDot;
                                im.color = P[loaded ? (sel ? "green" : "mid") : "fired"];
                            }
                        }
                    }
                    else
                        for (int s = 0; s < 2; s++)
                        {
                            var sl = slots[c, s]; if (sl == null) continue;
                            int cap = Mathf.Min(sl.cap, 12), cols = cap > 4 ? 2 : 1;
                            float gx0 = s == 0 ? 3f : hw + 3f;
                            for (int i = 0; i < cap; i++)
                            {
                                var dot = box.Find(DotId[s * 12 + i]); if (dot == null) continue;
                                dot.gameObject.SetActive(true);
                                Place(dot, gx0 + (i % cols) * 6f, 14f + (i / cols) * 6f, 5f, 5f);
                                var im = dot.GetComponent<Image>();
                                bool loaded = i < sl.n;
                                im.sprite = loaded ? sprDisc : sprRingDot;
                                im.color = P[loaded ? (sel ? "green" : "mid") : "fired"];
                            }
                        }
                    bool open = HardpointDoorsOpen(k);
                    for (int di = 0; di < 2; di++)
                    {
                        var d = (RectTransform)box.Find(DoorSide[di]);
                        d.GetComponent<Image>().color = P[open ? "white" : "dim"];
                        d.localRotation = open ? Quaternion.Euler(0f, 0f, (di == 0 ? 1f : -1f) * Mathf.Atan2(6f, bh - 4f) * Mathf.Rad2Deg) : Quaternion.identity;
                    }
                }
            // bar and 2-line footer
            string setName = selCode >= 0 ? SetName(selCode) : "-";
            int ammo = 0, full = 0; string storeName = "";
            if (selCode >= 0) for (int s = 0; s < 2; s++) if (slots[selCode, s] != null) { ammo += slots[selCode, s].n; full += slots[selCode, s].cap; storeName = slots[selCode, s].store; }
            bool reloading = st != null && st.Reloading;
            bool lowAmmo = reloading || (selCode >= 0 && ammo == 0);
            string status = selCode < 0 ? "" : reloading ? "RELOAD" : "READY";
            Txt("st.chip", setName);
            Rich("st.line", (storeName, "white"), ("  ", "white"), (N(ammo), lowAmmo ? "amber" : "white"),
                (Sl(full), lowAmmo ? "amber" : "mid"), ("  ", "white"), (status, reloading ? "amber" : "mid"));
            bool safe = st == null || st.SafetyIsOn(ac);
            Txt("st.safe", safe ? "SAFE" : "ARMED", safe ? "mid" : "white");
            RectCol("st.safebox", safe ? "bg" : "selfill", safe ? "pbord" : "green");
            Rich("st.sel", (storeName, "white"), ("  ", "white"), (N(ammo), lowAmmo ? "amber" : "white"), (Sl(full), lowAmmo ? "amber" : "mid"));
            Unit tgt = st != null ? st.GetStationTarget() : null;
            Txt("st.tgtname", tgt != null ? (tgt.unitName ?? "").ToUpperInvariant() : "NONE", tgt != null ? "white" : "dim");
            Txt("st.tgtrng", tgt != null ? (Vector3.Distance(ac.transform.position, tgt.transform.position) / 1000f).ToString("0.0") + " KM" : "");
            Txt("st.fired", N(fired));
            // flight display: the selected set (name and rounds only; the stores page holds the rest)
            Txt("pfd.settitle", selCode >= 0 ? setTitleCache[selCode] : "SELECTED SET -");
            Txt("pfd.store", storeName);
            Rich("pfd.count", (N(ammo), lowAmmo ? "amber" : "white"), (Sl(full), lowAmmo ? "amber" : "mid"));
        }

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
        void Dial(string id, float frac, string state)
        {
            if (!T.TryGetValue(id, out var d)) return;
            var arc = d.Find("Arc").GetComponent<Image>(); arc.fillAmount = 0.75f * frac; arc.color = P[frac > 0f ? EngCol(state) : "red"];
            d.Find("Needle").localRotation = Quaternion.Euler(0f, 0f, -(135f + 270f * frac + 90f));
        }

        // ------------------------------------------------------------------------------------------------ fuel page (B)
        readonly Dictionary<string, FuelTank> byKey = new Dictionary<string, FuelTank>();
        readonly Dictionary<FuelTank, string> tankKeys = new Dictionary<FuelTank, string>();      // the part name of each tank, made once
        int fKg = int.MinValue, fMass = int.MinValue, fTwr = int.MinValue, fMm = int.MinValue, fRange = int.MinValue, fFlow = int.MinValue;
        string fBingo, fKgState;
        static readonly string BingoStr = ((int)BingoKg).ToString();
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
        static FieldInfo cmDisplay, cmAmmo;                          // the fields of the game's private countermeasure station class, resolved once from the first station
        static readonly AccessTools.FieldRef<TailHook, bool> hookDeployedRef = MakeHookRef();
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
                Txt("st.rwr.brg", B3(Mathf.RoundToInt(bestBrg)), rc);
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

            // countermeasures: flare count + IR % (JAM removed)
            int flares = -1;
            if (cmStations != null && ac.countermeasureManager != null && cmStations.GetValue(ac.countermeasureManager) is System.Collections.IList cml)
                for (int i = 0; i < cml.Count; i++)
                {
                    var s = cml[i];
                    if (s == null) continue;
                    if (cmDisplay == null) { var tp = s.GetType(); cmDisplay = tp.GetField("displayName"); cmAmmo = tp.GetField("ammo"); }
                    var dn = cmDisplay != null ? cmDisplay.GetValue(s) as string : null; var am = cmAmmo != null ? cmAmmo.GetValue(s) : null;
                    if (dn != null && dn.IndexOf("flare", StringComparison.OrdinalIgnoreCase) >= 0 && am is int a) flares = Mathf.Max(flares, 0) + a;
                }
            Txt("cm.flare", flares >= 0 ? N(flares) : "-", "white");
            var ir = ac.GetIRSource();
            Txt("cm.ir", ir != null ? Pct(Mathf.RoundToInt(Mathf.Clamp(ir.intensity, 0f, 12f) / 12f * 100f)) : "", "white");

            // caution / warning: the highest active (engine failed > fuel crit > engine damaged > fuel low > bay inhibit)
            string kind = null, l1 = "", l2 = "";
            for (int i = 0; i < engines.Count && kind == null; i++) if (engFailed[i]) { kind = "WARNING"; l1 = i == 0 ? "ENG L" : "ENG R"; l2 = "FAILED"; }
            if (kind == null && fuelState == "fail") { kind = "WARNING"; l1 = "FUEL"; l2 = "CRIT"; }
            for (int i = 0; i < engines.Count && kind == null; i++) if (engDamaged[i]) { kind = "CAUTION"; l1 = i == 0 ? "ENG L" : "ENG R"; l2 = "DAMAGED"; }
            if (kind == null && fuelState == "caution") { kind = "CAUTION"; l1 = "FUEL"; l2 = "LOW"; }
            bool bayInh = BayInterlock.CautionFor(ac);
            if (kind == null && bayInh) { kind = "CAUTION"; l1 = "BAY INH"; l2 = "GEAR"; }
            string cc = kind == "WARNING" ? "red" : "amber";
            RectCol("cw.panel", kind == null ? "panel" : kind == "WARNING" ? "redfill" : "ambfill", kind == null ? "pbord" : cc);
            Show("cw.tab", kind != null); Show("cw.title", kind != null);
            if (kind != null) { RectCol("cw.tab", null, cc); Txt("cw.title", kind, "tabtxt"); }
            Txt("cw.l1", l1, cc); Txt("cw.l2", l2, cc);

            // lamps (2x2 roomy chips)
            var st = ac.weaponManager != null ? ac.weaponManager.currentWeaponStation : null;
            bool armed = st != null && !st.SafetyIsOn(ac);
            Txt("lamp.wpn", armed ? "ARMED" : "SAFE", armed ? "white" : "mid"); RectCol("lamp.wpn.box", armed ? "selfill" : "panel", armed ? "green" : "pbord");
            var gs = ac.gearState;
            string gearTxt = gs == LandingGear.GearState.LockedExtended ? "DN" : gs == LandingGear.GearState.LockedRetracted ? "UP" : "MOVE";
            Txt("lamp.gear", gearTxt, gs == LandingGear.GearState.LockedExtended ? "white" : "mid");
            bool anyOpen = HardpointDoorsOpen("FB") || HardpointDoorsOpen("RB") || HardpointDoorsOpen("WB") || HardpointDoorsOpen("HW") || HardpointDoorsOpen("HL");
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
            SetCheek("chk.hades", "HADES", hdd != null ? (hdd.Engaging ? 1 : 3) : 0);
            SetCheek("chk.bays", "BAYS", bayInh ? 1 : anyOpen ? 3 : 0);
            SetCheek("chk.gear", "GEAR", gs == LandingGear.GearState.LockedRetracted ? 0 : (gs == LandingGear.GearState.LockedExtended ? 3 : 1));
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

        // ------------------------------------------------------------------------------------------------ pane D: systems tiles, 11-zone structural damage
        readonly List<(string lab, string val, string st)> tileList = new List<(string, string, string)>();
        readonly List<(UnitPart part, int zone)> partZones = new List<(UnitPart, int)>();
        readonly float[] zoneHp = new float[DmgZones.Length];
        readonly bool[] zoneDet = new bool[DmgZones.Length];
        readonly List<(int zone, float hp, bool det)> faultList = new List<(int, float, bool)>();
        int cachedPartsCount = -1;

        static int ZoneOfPart(string name)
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
            // declutter 2026-11-29: ENG and FUEL left this row (the right-cheek warning screen is their one place) and the SYSTEMS box is gone (director: "You
            // can proceed"); the row at the bottom of the DAMAGE pane shows only a fitted laser, and nothing (all tiles hidden) without one.
            var tiles = tileList; tiles.Clear();
            var lz = LaserTile();
            if (lz.HasValue) { tiles.Insert(0, lz.Value); while (tiles.Count > 3) tiles.RemoveAt(2); }
            if (T.TryGetValue("tiles", out var tn))
            {
                var rt = (RectTransform)tn; float w = rt.sizeDelta.x, h = rt.sizeDelta.y;
                int n = tiles.Count; float tw = n > 0 ? Mathf.Floor((w - (n - 1)) / n) : w;
                for (int i = 0; i < 3; i++)
                {
                    var tile = tn.Find(TileId[i]); if (tile == null) continue;
                    tile.gameObject.SetActive(i < n);
                    if (i >= n) continue;
                    var (lab, val, st) = tiles[i];
                    Place(tile, i * (tw + 1f), 0f, tw, h);
                    string col = st == "caution" ? "amber" : st == "fail" ? "red" : "mid", lc = st == "ok" ? "dim" : col;
                    var b = (RectTransform)tile.Find("b"); b.sizeDelta = new Vector2(tw, h); b.GetComponent<Image>().color = P[st == "ok" ? "pbord" : col];
                    var f = (RectTransform)tile.Find("f"); f.sizeDelta = new Vector2(tw - 2f, h - 2f); f.GetComponent<Image>().color = P[st == "ok" ? "bg" : st == "caution" ? "ambfill" : "redfill"];
                    var l = tile.Find("lab").GetComponent<Text>(); HuntsmenTextFit.Apply(l, "tile.lab", lab, tw - 4f); l.color = P[lc]; ((RectTransform)l.transform).anchoredPosition = new Vector2(tw / 2f, -1f);
                    var v = tile.Find("val").GetComponent<Text>(); HuntsmenTextFit.Apply(v, "tile.val", val, tw - 4f); v.color = P[col]; ((RectTransform)v.transform).anchoredPosition = new Vector2(tw / 2f, -(h - 1f));
                }
            }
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
            for (int z = 0; z < DmgZones.Length; z++)
            {
                bool gone = zoneDet[z];
                bool crit = gone || zoneHp[z] < 40f;
                bool dmg = !crit && zoneHp[z] < 95f;
                string col = gone ? "redfill" : crit ? "red" : dmg ? "amber" : "mid";       // a part that is gone shows dark red
                if (IM.TryGetValue(DmgZoneImg[z], out var zim)) zim.color = P[col];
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
            Show("dm.none", faultList.Count == 0);
            for (int k = 0; k < 3; k++)
            {
                if (k < faultList.Count)
                {
                    var (g, hp, det) = faultList[k];
                    int ei = g == 1 ? 0 : g == 2 ? 1 : -1;                                       // engine groups carry the engine's own state
                    bool eFail = ei >= 0 && ei < engines.Count && engFailed[ei], eDmg = ei >= 0 && ei < engines.Count && engDamaged[ei];
                    float worst = 100f; bool partLost = false;
                    foreach (int z in DmgGroups[g]) { if (z < 0) continue; if (zoneHp[z] < worst) worst = zoneHp[z]; partLost |= zoneDet[z] && !((z == ZEngL || z == ZEngR) && eFail); }
                    bool crit = eFail || det || worst < 40f;
                    string st = eFail ? "FAIL" : partLost ? "PART LOST" : eDmg && worst >= 65f ? "DMG" : Pct(Mathf.RoundToInt(worst));
                    Txt(DmS[k], DmgGroupLabel[g] + " " + st, crit ? "red" : "amber");
                }
                else Txt(DmS[k], "");
            }
            // radar header: ON / OFF from the radar's own flag, OPTICAL when the aircraft has no radar
            Txt("rd.state", ac.radar != null ? (ac.radar.activated ? "ON" : "OFF") : "OPTICAL", ac.radar != null && !ac.radar.activated ? "grey" : "mid");
        }

        sealed class Marker : MonoBehaviour { public float cx, cy; }
    }
}
