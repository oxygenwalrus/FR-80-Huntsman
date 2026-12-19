using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using UnityEngine;
using UnityEngine.UI;

namespace NukeOps.NX
{
    // Runtime of the Huntsmen 6th-Gen Unified Fused Attack + EW Combat Portal (Option B).
    // Built by Editor/NukeOpsCombatPortal.cs from Data/nx_screens_<aircraft>.json "combat_portal"; every colour, size, threshold and conversion lives in
    // Canvas/NxHuntsmen/Params/combat_portal.* (ScreenCrisp.ReadParams).
    // Automatically replaces the left PFD horizon (x 3..196, y 3..335) when vanilla TargetCam is active or the weapon system holds a target lock,
    // holding for release_hold_s after lock loss to avoid flicker while cycling targets. Subscribes to radar warnings and jamming continuously from spawn so
    // the 360-degree EW memory is already warm on first lock. Standby Screen_G continues updating in HuntsmenScreens.cs regardless.
    public sealed class HuntsmenCombatPortal : MonoBehaviour
    {
        Aircraft ac;
        Transform tcam;
        Dictionary<string, string> P;
        RectTransform win, scopeRt, plotRt, sym, notch, dlzRt, rmaxBrk, rneBar, rmaxTk, rneTk, rminTk, caret;
        GameObject cue, nbox, aesaWedge;
        Image modeB, modeF, cueB, cueF, nboxB, nboxF, caretIm, rwrB, rwrF, hdB, hdF;
        Text modeTxt, cueTxt, ntext, rwrTxt, hdTxt;
        Transform tpl;
        Vector2 c;                                  // own-ship in Plot local coordinates (x right, y down)
        float plotW, plotH, ewR, fwdPx;
        float[] stepsKm;
        float next, lastLockTime = -1e9f;
        bool portalActive;

        bool notchShow, notchShowCue, notchFlash, notchIsIr;
        float notchHz;
        int notchPhase = -1;

        readonly Dictionary<string, Text> tx = new Dictionary<string, Text>();
        readonly Dictionary<string, List<GameObject>> pools = new Dictionary<string, List<GameObject>>();
        readonly Dictionary<string, int> used = new Dictionary<string, int>();
        readonly List<Action> unsubscribe = new List<Action>();

        sealed class Look { public Color col; public bool line, blink; public string word, thrKind; }
        readonly Look[] looks = new Look[States.Length];
        Look LookOf(string st)
        {
            int r = Array.IndexOf(States, st);
            return looks[r] ?? (looks[r] = new Look { col = Col($"threats.{st}.colour"), line = F($"threats.{st}.line") != 0f, blink = F($"threats.{st}.blink") != 0f, word = S($"threats.{st}.word"), thrKind = "T_thr_" + st });
        }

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
        readonly List<(Thr t, string st, float brg, Vector2 p, bool known)> live = new List<(Thr, string, float, Vector2, bool)>();
        readonly List<Unit> dropBuf = new List<Unit>();
        readonly List<Unit> lockBuf = new List<Unit>();
        readonly List<(Unit u, Vector2 p, float altM, int prio)> trackBuf = new List<(Unit, Vector2, float, int)>();
        readonly List<Rect> placedRects = new List<Rect>();
        readonly HashSet<Unit> drawnLocks = new HashSet<Unit>();
        bool wideZoomOk;
        readonly Dictionary<Unit, string> codeOf = new Dictionary<Unit, string>();
        readonly Dictionary<int, string> altTagCache = new Dictionary<int, string>();
        static readonly string[] States = { "memory", "search", "track", "guide", "launch" };
        static readonly string[] LockNums = { "1", "2", "3", "4", "5", "6", "7", "8" };
        static readonly string[] CueKeys = { "shoot", "inrng", "hold", "out" };
        enum CueKind { Shoot, InRng, Hold, Out }
        const int cacheCap = 0x100;

        // Cached change keys (zero allocations in Frame at steady state)
        int lastMode = -1, lastAsp = -1, lastScale = -1, lastImp = -1;
        CueKind lastCue = (CueKind)(-1);
        int lastRngKey = int.MinValue, lastAltKey = int.MinValue, lastMachKey = int.MinValue, lastVcKey = int.MinValue, lastDlzRngKey = int.MinValue;
        int lastRwrKey = int.MinValue, lastHadesKey = int.MinValue, lastTcntKey = int.MinValue;
        int lastB1 = -1, lastB2 = -1;
#if NXF_ARGUS
        TalosScope talosScope;
        OrdnanceStrip ordnanceStrip;

        TalosBus ActiveTalos()
        {
            var bus = TalosBus.Local;
            return bus != null && bus.Owns(ac) ? bus : null;
        }
        TalosBus BearingTalos() => TalosBus.PassiveFor(ac);
#endif
        string lastTgtTxt;

        // ------------------------------------------------------------------------------------------------ parameters
        readonly Dictionary<string, float> fc = new Dictionary<string, float>();
        readonly Dictionary<string, Color> cc = new Dictionary<string, Color>();
        float F(string k) { if (fc.TryGetValue(k, out var c0)) return c0; if (P.TryGetValue("combat_portal." + k, out var s) && float.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var v)) return fc[k] = v; throw new KeyNotFoundException("combat_portal." + k); }
        string S(string k) { if (P.TryGetValue("combat_portal." + k, out var s)) return s; throw new KeyNotFoundException("combat_portal." + k); }
        Color Col(string k) { if (cc.TryGetValue(k, out var c0)) return c0; if (ColorUtility.TryParseHtmlString(S(k), out var col)) return cc[k] = col; throw new FormatException("combat_portal." + k); }

        internal static void Attach(Component tacScreen, Transform root, Aircraft ac)
        {
            try
            {
                var w = root != null ? root.Find("combatportal") as RectTransform : null;
                if (w == null || ac == null || tacScreen.GetComponent<HuntsmenCombatPortal>() != null) return;
                var m = tacScreen.gameObject.AddComponent<HuntsmenCombatPortal>();
                m.ac = ac; m.win = w; m.P = ScreenCrisp.ReadParams(root);
                m.tcam = tacScreen.transform.Find("Canvas/TargetCam");
                var hdr = w.Find("Header");
                var mb = hdr.Find("ModeBox"); m.modeB = mb.Find("b").GetComponent<Image>(); m.modeF = mb.Find("f").GetComponent<Image>();
                var cb = hdr.Find("CueBox"); m.cueB = cb.Find("b").GetComponent<Image>(); m.cueF = cb.Find("f").GetComponent<Image>();
                m.scopeRt = (RectTransform)w.Find("Scope");
                m.plotRt = (RectTransform)m.scopeRt.Find("Plot");
                var aw = m.plotRt.Find("AesaWedge");
                m.aesaWedge = aw != null ? aw.gameObject : null;
                m.plotW = m.plotRt.sizeDelta.x; m.plotH = m.plotRt.sizeDelta.y;
                m.sym = (RectTransform)m.plotRt.Find("Sym");
                m.notch = (RectTransform)m.plotRt.Find("Notch"); m.cue = m.notch.Find("Cue").gameObject;
                m.tpl = m.scopeRt.Find("Templates");
                var own = (RectTransform)m.plotRt.Find("Own");
                m.c = new Vector2(own.anchoredPosition.x, -own.anchoredPosition.y);
                var ew = (RectTransform)m.plotRt.Find("EwOuter");
                m.ewR = ew != null ? ew.sizeDelta.x * 0.5f : m.F("scope.ew_radius_px");
                m.fwdPx = m.F("scope.fwd_px");
                var nb = m.scopeRt.Find("NotchBox"); m.nbox = nb.gameObject; m.nboxB = nb.Find("b").GetComponent<Image>(); m.nboxF = nb.Find("f").GetComponent<Image>();
                m.dlzRt = (RectTransform)m.scopeRt.Find("Dlz");
                m.rmaxBrk = (RectTransform)m.dlzRt.Find("RmaxBracket");
                m.rneBar = (RectTransform)m.dlzRt.Find("RneBar");
                m.rmaxTk = (RectTransform)m.dlzRt.Find("RmaxTick");
                m.rneTk = (RectTransform)m.dlzRt.Find("RneTick");
                m.rminTk = (RectTransform)m.dlzRt.Find("RminTick");
                m.caret = (RectTransform)m.dlzRt.Find("Caret");
                m.caretIm = m.caret.GetComponent<Image>();
                var bot = m.scopeRt.Find("BotBar");
                var rb = bot.Find("RwrChip"); m.rwrB = rb.Find("b").GetComponent<Image>(); m.rwrF = rb.Find("f").GetComponent<Image>();
                var hb = bot.Find("HadesChip"); m.hdB = hb.Find("b").GetComponent<Image>(); m.hdF = hb.Find("f").GetComponent<Image>();
                foreach (var t in w.GetComponentsInChildren<Text>(true)) if (t.name.StartsWith("cp.", StringComparison.Ordinal)) m.tx[t.name] = t;
                m.tx.TryGetValue("cp.mode", out m.modeTxt);
                m.tx.TryGetValue("cp.cue", out m.cueTxt);
                m.tx.TryGetValue("cp.notch", out m.ntext);
                m.tx.TryGetValue("cp.rwr", out m.rwrTxt);
                m.tx.TryGetValue("cp.hades", out m.hdTxt);
                m.stepsKm = m.S("scope.steps").Split(',').Select(s => float.Parse(s, NumberStyles.Float, CultureInfo.InvariantCulture)).ToArray();
                m.F("update_s"); m.F("release_hold_s");
                try
                {
                    m.F("tracks.px"); m.F("tracks.alt_h"); m.F("tracks.label_pad_px");
                    m.F("tracks.zoom_ref_m"); m.F("tracks.zoom_max_m"); m.F("tracks.zoom_scale_min");
                    m.F("threats.label_h");
                    m.wideZoomOk = true;
                }
                catch { m.wideZoomOk = false; }
                Action<Aircraft.OnRadarWarning> rw = m.OnWarning; ac.onRadarWarning += rw; m.unsubscribe.Add(() => ac.onRadarWarning -= rw);
                Action<Unit.JamEventArgs> jm = e => { if (e.jammingUnit != null) m.jam[e.jammingUnit] = Time.timeSinceLevelLoad; };
                ac.onJam += jm; m.unsubscribe.Add(() => ac.onJam -= jm);
                w.gameObject.SetActive(false);
                m.portalActive = false;
                Plugin.Log.LogInfo($"Huntsmen combat portal: {w.sizeDelta.x}x{w.sizeDelta.y}, fwd {m.fwdPx} px, EW {m.ewR} px, steps [{string.Join(",", m.stepsKm)}]");
            }
            catch (Exception e) { Plugin.Log.LogError("Huntsmen combat portal: attach failed: " + e.Message); }
        }

        void OnDestroy() { foreach (var u in unsubscribe) { try { u(); } catch { } } unsubscribe.Clear(); }

        void OnWarning(Aircraft.OnRadarWarning w)
        {
            if (w.emitter == null) return;
            if (!thr.TryGetValue(w.emitter, out var t)) thr[w.emitter] = t = new Thr { u = w.emitter };
            float now = Time.timeSinceLevelLoad;
            t.seen = now;
            if (w.detected) t.detected = now;
            if (w.isTarget) t.target = now;
        }

        // ------------------------------------------------------------------------------------------------ pools & text helpers
        GameObject Take(string kind)
        {
            if (!pools.TryGetValue(kind, out var list)) pools[kind] = list = new List<GameObject>();
            used.TryGetValue(kind, out int n);
            if (n >= list.Count) { var g = Instantiate(tpl.Find(kind).gameObject, sym, false); g.name = kind + "_" + list.Count; list.Add(g); }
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

        // ------------------------------------------------------------------------------------------------ math & state helpers
        float hdg, mpp;
        Vector3 g0;
        Vector2 ToPlot(Vector3 global)
        {
            float dx = global.x - g0.x, dz = global.z - g0.z, a = hdg * Mathf.Deg2Rad;
            float x = dx * Mathf.Cos(a) - dz * Mathf.Sin(a), y = dx * Mathf.Sin(a) + dz * Mathf.Cos(a);
            return new Vector2(c.x + x / mpp, c.y - y / mpp);
        }
        Vector2 DirToPlot(Vector3 dir)
        {
            float a = hdg * Mathf.Deg2Rad;
            float x = dir.x * Mathf.Cos(a) - dir.z * Mathf.Sin(a), y = dir.x * Mathf.Sin(a) + dir.z * Mathf.Cos(a);
            return new Vector2(x, -y);
        }
        static float Heading(Transform t) { var f = t.forward; return Mathf.Repeat(Mathf.Atan2(f.x, f.z) * Mathf.Rad2Deg, 360f); }
        float Bearing(Vector3 global) => Mathf.Repeat(Mathf.Atan2(global.x - g0.x, global.z - g0.z) * Mathf.Rad2Deg, 360f);
        Vector2 OnBearing(float brg, float px) { float a = (brg - hdg) * Mathf.Deg2Rad; return new Vector2(c.x + Mathf.Sin(a) * px, c.y - Mathf.Cos(a) * px); }

        void Line(string kind, Vector2 a, Vector2 b, Color col)
        {
            var r = (RectTransform)Take(kind).transform;
            var d = b - a;
            Put(r, a); r.sizeDelta = new Vector2(d.magnitude, r.sizeDelta.y);
            r.localRotation = Quaternion.Euler(0f, 0f, -Mathf.Atan2(d.y, d.x) * Mathf.Rad2Deg);
            r.GetComponent<Image>().color = col;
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
            if (codeOf.Count > cacheCap) codeOf.Clear();
            return codeOf[u] = s;
        }

        string AltTag(float altM, bool imp)
        {
            if (imp)
            {
                int kft = Mathf.Max(0, Mathf.RoundToInt(altM * F("scope.ft_per_m") / F("scope.km_m")));
                if (!altTagCache.TryGetValue(kft, out var s))
                {
                    if (altTagCache.Count > cacheCap) altTagCache.Clear();
                    altTagCache[kft] = s = kft.ToString(CultureInfo.InvariantCulture);
                }
                return s;
            }
            float km = Mathf.Max(0f, altM / F("scope.km_m"));
            int key = -1 - Mathf.RoundToInt(altM / (F("dlz.min_span_m") * 0.5f * 0.5f));
            if (!altTagCache.TryGetValue(key, out var ks))
            {
                if (altTagCache.Count > cacheCap) altTagCache.Clear();
                altTagCache[key] = ks = km.ToString("0.0", CultureInfo.InvariantCulture);
            }
            return ks;
        }

        // ------------------------------------------------------------------------------------------------ Update
        void Update()
        {
            if (ac == null || win == null || stepsKm == null) return;
            var wm = ac.weaponManager;
            var wst = wm != null ? wm.currentWeaponStation : null;
            var tgtList = wm != null ? wm.GetTargetList() : null;
            var stTgt = wst != null ? wst.GetStationTarget() : null;
            bool hasLock = (tcam != null && tcam.gameObject.activeInHierarchy)
                        || (tgtList != null && tgtList.Count > 0)
                        || (stTgt != null && !stTgt.disabled);

            float ut = Time.unscaledTime;
            if (hasLock)
            {
                lastLockTime = ut;
                if (!portalActive)
                {
                    portalActive = true;
                    win.gameObject.SetActive(true);
                    next = 0f;
                }
            }
            else if (portalActive && ut - lastLockTime >= F("release_hold_s"))
            {
                portalActive = false;
                win.gameObject.SetActive(false);
                return;
            }
            if (!portalActive) return;

            float now = Time.timeSinceLevelLoad;
            NotchPhase(now);
            if (ut < next) return;
            try
            {
                next = ut + F("update_s");
                Frame(now, wm, wst, tgtList, stTgt);
            }
            catch (Exception e) { Plugin.Log.LogError("Huntsmen combat portal: " + e.Message); next = ut + 1f; }
        }

        void Frame(float now, WeaponManager wm, WeaponStation wst, List<Unit> tgtList, Unit stTgt)
        {
            hdg = Heading(ac.transform);
            g0 = ac.GlobalPosition().AsVector3();
            var acRb = ac.CockpitRB();
            Vector3 v0 = acRb != null ? acRb.velocity : ac.transform.forward * ac.speed;
            bool imp = PlayerSettings.unitSystem == PlayerSettings.UnitSystem.Imperial;
            int imp1 = imp ? 1 : 0;
            float unitM = imp ? F("scope.nm_m") : F("scope.km_m");
            string unitStr = imp ? S("scope.unit_nm") : S("scope.unit_km");

            // Resolve Primary Designated Target (PDT) and multi-lock list
            Unit pdt = (stTgt != null && !stTgt.disabled) ? stTgt : null;
            lockBuf.Clear();
            if (pdt != null) lockBuf.Add(pdt);
            if (tgtList != null)
            {
                for (int i = 0; i < tgtList.Count; i++)
                {
                    var u = tgtList[i];
                    if (u == null || u.disabled) continue;
                    if (pdt == null) pdt = u;
                    if (!lockBuf.Contains(u)) lockBuf.Add(u);
                }
            }

            float distM = 0f;
            float scopeRngM = stepsKm[stepsKm.Length - 1] * unitM;
            bool isAir = true;
            if (pdt != null)
            {
                bool seen = HuntsmenContacts.Current(ac, pdt, out Vector3 tp3);        // a contact no longer observed: last known position, no speed / aspect / closure
                Vector3 los = tp3 - g0;
                distM = los.magnitude;
                isAir = (pdt is Aircraft) || (pdt is Missile) || (tp3.y > F("ag_alt_m"));

                // Scope auto-scale among stepsKm
                float fit = F("scope.fit_frac");
                int chosenStep = stepsKm.Length - 1;
                for (int i = 0; i < stepsKm.Length; i++)
                {
                    if (distM <= stepsKm[i] * unitM * fit) { chosenStep = i; break; }
                }
                scopeRngM = stepsKm[chosenStep] * unitM;
                mpp = scopeRngM / fwdPx;
                int scKey = Mathf.RoundToInt(stepsKm[chosenStep]) * 2 + imp1;
                if (scKey != lastScale) { lastScale = scKey; Set("cp.scale", Mathf.RoundToInt(stepsKm[chosenStep]).ToString(CultureInfo.InvariantCulture) + " " + unitStr); }

                // Mode chip A/A vs A/G
                int mk = isAir ? 1 : 0;
                if (mk != lastMode)
                {
                    lastMode = mk;
                    string pre = isAir ? "header.mode.aa_" : "header.mode.ag_";
                    modeF.color = Col(pre + "fill"); modeB.color = Col(pre + "line");
                    if (modeTxt != null) { HuntsmenTextFit.Apply(modeTxt, "cp.mode", S(pre + "word")); modeTxt.color = Col(pre + "text"); }
                }

                // Target name
                string tName = Code(pdt);
                if (!string.Equals(lastTgtTxt, tName, StringComparison.Ordinal)) { lastTgtTxt = tName; Set("cp.tgt", tName); }

                // Target telemetry: range, alt, Mach, aspect, closure
                float distU = distM / unitM;
                int rngKey = Mathf.RoundToInt(distM / (F("dlz.min_span_m") * 0.5f * 0.5f)) * 2 + imp1;
                if (rngKey != lastRngKey)
                {
                    lastRngKey = rngKey;
                    Set("cp.rng", distU.ToString("0.0", CultureInfo.InvariantCulture) + unitStr);
                }

                float altM = Mathf.Max(0f, tp3.y);
                int altKey = Mathf.RoundToInt(altM / (F("dlz.min_span_m") * 0.5f * 0.5f)) * 2 + imp1;
                if (altKey != lastAltKey)
                {
                    lastAltKey = altKey;
                    if (imp)
                    {
                        float kft = altM * F("scope.ft_per_m") / F("scope.km_m");
                        Set("cp.alt", kft.ToString("0.0", CultureInfo.InvariantCulture) + "K");
                    }
                    else
                    {
                        float akm = altM / F("scope.km_m");
                        Set("cp.alt", akm >= 1f ? akm.ToString("0.0", CultureInfo.InvariantCulture) + "K" : Mathf.RoundToInt(altM).ToString(CultureInfo.InvariantCulture) + "M");
                    }
                }

                float tMach = pdt.speed / Mathf.Max(LevelInfo.GetSpeedOfSound(tp3.y), 1f);
                int mKey = seen ? Mathf.RoundToInt(tMach / (1f - F("scope.fit_frac"))) : -1; // 0.1 Mach resolution using 1 - 0.9 = 0.1!
                if (mKey != lastMachKey) { lastMachKey = mKey; Set("cp.mach", seen ? "M" + tMach.ToString("0.0", CultureInfo.InvariantCulture) : ""); }

                Vector3 losDir = distM > 1f ? los / distM : ac.transform.forward;
                Vector3 tv3 = !seen ? Vector3.zero : pdt.rb != null ? pdt.rb.velocity : pdt.transform.forward * pdt.speed;
                float vcMps = Vector3.Dot(v0 - tv3, losDir);
                float vcDisp = vcMps * (imp ? F("scope.kt_per_mps") : F("scope.kmh_per_mps"));
                int vcKey = seen ? Mathf.RoundToInt(vcMps / 2f) * 2 + imp1 : int.MaxValue;
                if (vcKey != lastVcKey)
                {
                    lastVcKey = vcKey;
                    Set("cp.vc", seen ? Mathf.RoundToInt(vcDisp).ToString("+0;-0;0", CultureInfo.InvariantCulture) : "");
                }

                Vector3 tDir = tv3.sqrMagnitude > 1f ? tv3.normalized : pdt.transform.forward;
                float aspectDot = seen ? Vector3.Dot(tDir, -losDir) : 0f;
                float aspCos = F("header.telem.aspect_cos");
                int aspIdx = !seen ? -1 : aspectDot > aspCos ? 0 : (aspectDot < -aspCos ? 2 : 1);
                if (aspIdx != lastAsp)
                {
                    lastAsp = aspIdx;
                    string ak = aspIdx == 0 ? "hot" : (aspIdx == 2 ? "cld" : "flk");
                    if (aspIdx < 0) Set("cp.asp", "");
                    else Set("cp.asp", S("header.telem." + ak + "_word"), Col("header.telem." + ak + "_colour"));
                }

                // DLZ Ladder & Fire Cue
                var wi = wst != null ? wst.WeaponInfo : null;
                bool hasTr = wi != null;
                TargetRequirements tr = hasTr ? wi.targetRequirements : default;
                float rMin = hasTr ? Mathf.Max(0f, tr.minRange) : 0f;
                float rMax = hasTr && tr.maxRange > 0f ? tr.maxRange : F("dlz.fallback_rmax_m");
                rMax = Mathf.Max(rMax, rMin + F("dlz.min_span_m"));

                float aspFact = Mathf.Clamp01((aspectDot + 1f) * 0.5f);
                float vcFact = Mathf.Clamp01(vcMps / Mathf.Max(1f, F("dlz.vc_norm_mps")));
                float kin = Mathf.Clamp01(F("dlz.kin_aspect_weight") * aspFact + F("dlz.kin_vc_weight") * vcFact);
                float rNe = Mathf.Clamp(rMax * Mathf.Lerp(F("dlz.rne_cold_frac"), F("dlz.rne_hot_frac"), kin), rMin, rMax);

                float scaleMax = Mathf.Max(F("dlz.min_scale_m"), Mathf.Max(rMax * F("dlz.scale_rmax_mult"), distM * F("dlz.scale_tgt_mult")));
                float railY = F("dlz.rail_y"), railH = F("dlz.rail_h");
                float yMax = railY + railH * (1f - Mathf.Clamp01(rMax / scaleMax));
                float yNe = railY + railH * (1f - Mathf.Clamp01(rNe / scaleMax));
                float yMin = railY + railH * (1f - Mathf.Clamp01(rMin / scaleMax));
                float yTgt = railY + railH * (1f - Mathf.Clamp01(distM / scaleMax));

                rmaxTk.anchoredPosition = new Vector2(rmaxTk.anchoredPosition.x, -yMax);
                rneTk.anchoredPosition = new Vector2(rneTk.anchoredPosition.x, -yNe);
                rminTk.anchoredPosition = new Vector2(rminTk.anchoredPosition.x, -yMin);
                rmaxBrk.anchoredPosition = new Vector2(rmaxBrk.anchoredPosition.x, -yMax);
                rmaxBrk.sizeDelta = new Vector2(rmaxBrk.sizeDelta.x, Mathf.Max(1f, yMin - yMax));
                rneBar.anchoredPosition = new Vector2(rneBar.anchoredPosition.x, -yNe);
                rneBar.sizeDelta = new Vector2(rneBar.sizeDelta.x, Mathf.Max(1f, yMin - yNe));
                caret.anchoredPosition = new Vector2(F("dlz.caret_x"), -yTgt);

                if (rngKey != lastDlzRngKey)
                {
                    lastDlzRngKey = rngKey;
                    Set("cp.dlz.rng", distU.ToString("0.0", CultureInfo.InvariantCulture));
                }

                float alignDot = Vector3.Dot(ac.transform.forward, losDir);
                float minAlign = hasTr ? tr.minAlignment : 0f;
                bool aligned = minAlign > 1f ? alignDot >= Mathf.Cos(minAlign * Mathf.Deg2Rad)
                             : minAlign > 0f ? alignDot >= minAlign
                             : alignDot >= Mathf.Cos(F("header.cue.align_deg") * Mathf.Deg2Rad);
                bool safeOn = wst != null && wst.SafetyIsOn(ac);
                bool inRne = distM >= rMin && distM <= rNe;
                bool inRmax = distM >= rMin && distM <= rMax;
                CueKind cueIdx = (inRne && aligned && !safeOn) ? CueKind.Shoot : (inRmax ? CueKind.InRng : (!aligned ? CueKind.Hold : CueKind.Out));
                caretIm.color = Col(cueIdx == CueKind.Shoot ? "dlz.caret_shoot" : (cueIdx == CueKind.InRng ? "dlz.caret_inrng" : "dlz.caret_out"));
#if NXF_ARGUS
                ActiveTalos()?.SetShoot(pdt, tp3, (int)cueIdx, aligned, inRmax, distM, rMin, rNe, rMax, wi, seen, vcMps, aspIdx);
#endif
                if (cueIdx != lastCue)
                {
                    lastCue = cueIdx;
                    string ck = CueKeys[(int)cueIdx];
                    cueF.color = Col($"header.cue.{ck}_fill"); cueB.color = Col($"header.cue.{ck}_line");
                    if (cueTxt != null) { HuntsmenTextFit.Apply(cueTxt, "cp.cue", S($"header.cue.{ck}_word")); cueTxt.color = Col($"header.cue.{ck}_text"); }
                }
            }
            else
            {
                mpp = scopeRngM / fwdPx;
                if (!string.Equals(lastTgtTxt, S("header.tgt.empty_word"), StringComparison.Ordinal))
                {
                    lastTgtTxt = S("header.tgt.empty_word"); Set("cp.tgt", lastTgtTxt);
                    Set("cp.rng", ""); Set("cp.alt", ""); Set("cp.mach", ""); Set("cp.asp", ""); Set("cp.vc", ""); Set("cp.dlz.rng", "");
                    lastRngKey = lastAltKey = lastMachKey = lastVcKey = lastDlzRngKey = lastAsp = int.MinValue;
                }
                if (lastCue != CueKind.Hold)
                {
                    lastCue = CueKind.Hold;
                    cueF.color = Col("header.cue.hold_fill"); cueB.color = Col("header.cue.hold_line");
                    if (cueTxt != null) { HuntsmenTextFit.Apply(cueTxt, "cp.cue", S("header.cue.hold_word")); cueTxt.color = Col("header.cue.hold_text"); }
                }
            }
            lastImp = imp1;

            if (aesaWedge != null)
            {
                bool radarOn = ac.radar != null && ac.radar.activated;
                if (aesaWedge.activeSelf != radarOn) aesaWedge.SetActive(radarOn);
            }
            float zoomT = 0f;
            if (wideZoomOk)
            {
                float zRef = F("tracks.zoom_ref_m"), zMax = F("tracks.zoom_max_m");
                zoomT = Mathf.Clamp01((scopeRngM - zRef) / Mathf.Max(1f, zMax - zRef));
            }
            placedRects.Clear();

            // Plot fused sensor tracks + PDT + secondary multi-locks (deconflicted & priority layered)
            var dm = SceneSingleton<DynamicMap>.i;
            PlotTracks(dm, pdt, isAir, imp, zoomT);

            // Plot 360-degree EW / RWR / Missiles / Jamming / Notch
            (int msl, bool hasGuideOrLaunch, int activeThr) = Threats(now);

            // Bottom status bar: RWR chip, HADES chip, Target count
            int rwrKey = msl > 0 ? 2 : (hasGuideOrLaunch ? 1 : (activeThr > 0 ? -activeThr : 0));
            if (rwrKey != lastRwrKey)
            {
                lastRwrKey = rwrKey;
                if (rwrKey > 0)
                {
                    rwrF.color = Col("bot_bar.rwr_alt_fill"); rwrB.color = Col("bot_bar.rwr_alt_line");
                    if (rwrTxt != null) { HuntsmenTextFit.Apply(rwrTxt, "cp.rwr", S(rwrKey == 2 ? "bot_bar.rwr_msl_word" : "bot_bar.rwr_lock_word")); rwrTxt.color = Col("bot_bar.rwr_alt_text"); }
                }
                else if (rwrKey < 0)
                {
                    rwrF.color = Col("bot_bar.rwr_thr_fill"); rwrB.color = Col("bot_bar.rwr_thr_line");
                    if (rwrTxt != null) { HuntsmenTextFit.Apply(rwrTxt, "cp.rwr", (-rwrKey).ToString(CultureInfo.InvariantCulture) + S("bot_bar.rwr_thr_suffix")); rwrTxt.color = Col("bot_bar.rwr_thr_text"); }
                }
                else
                {
                    rwrF.color = Col("bot_bar.rwr_clr_fill"); rwrB.color = Col("bot_bar.rwr_clr_line");
                    if (rwrTxt != null) { HuntsmenTextFit.Apply(rwrTxt, "cp.rwr", S("bot_bar.rwr_clr_word")); rwrTxt.color = Col("bot_bar.rwr_clr_text"); }
                }
            }

            HadesDefence.ByAircraft.TryGetValue(ac, out var hd);
            int hKey = hd == null ? 0 : (hd.Engaging ? 2 : 1);
#if NXF_ARGUS
            var bus = ActiveTalos();
            if (bus != null) hKey = (int)bus.Talos.Hades;
#endif
            if (hKey != lastHadesKey)
            {
                lastHadesKey = hKey;
                string hk = hKey == 2 ? "act" : hKey == 1 ? "rdy" : "off";
                hdF.color = Col($"bot_bar.hades_{hk}_fill"); hdB.color = Col($"bot_bar.hades_{hk}_line");
                if (hdTxt != null) { HuntsmenTextFit.Apply(hdTxt, "cp.hades", S($"bot_bar.hades_{hk}_word")); hdTxt.color = Col($"bot_bar.hades_{hk}_text"); }
#if NXF_ARGUS
                if (hKey >= (int)TalosHadesStatus.Masked)
                {
                    Color warning = hKey == (int)TalosHadesStatus.Saturated ? ArgusHmd.Red : ArgusHmd.Amber;
                    hdB.color = warning;
                    if (hdTxt != null)
                    {
                        string label = hKey == (int)TalosHadesStatus.Masked ? "MASKED" :
                            hKey == (int)TalosHadesStatus.LowCap ? "LOW CAP" : "SAT";
                        HuntsmenTextFit.Apply(hdTxt, "cp.hades", label);
                        hdTxt.color = warning;
                    }
                }
#endif
            }

            int tCnt = lockBuf.Count;
            if (tCnt != lastTcntKey)
            {
                lastTcntKey = tCnt;
                Set("cp.tcnt", tCnt > 1 ? "TGT 1/" + tCnt.ToString(CultureInfo.InvariantCulture) : (tCnt == 1 ? "TGT 1" : "TGT 0"));
            }

            EndFrame();
        }

        Vector2 ClampPlot(Vector2 p)
        {
            float pad = 1f + 2f;
            return new Vector2(Mathf.Clamp(p.x, pad, plotW - pad), Mathf.Clamp(p.y, pad, plotH - pad));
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

        void PlacePlotLabel(RectTransform parentR, Text lab, Vector2 anchor, float w, float h, float dx, float dy, float pad, bool forceShow)
        {
            float rx = parentR.sizeDelta.x * 0.5f, ry = parentR.sizeDelta.y * 0.5f;
            bool picked = false, hasInBounds = false;
            int bestSx = 0, bestSy = 0, fbSx = 0, fbSy = 0;
            for (int sy = 0; sy < 2 && !picked; sy++)
            {
                float oy = sy == 0 ? dy : -dy;
                float topY = sy == 0 ? anchor.y + oy : anchor.y + oy - h;
                for (int sx = 0; sx < 2 && !picked; sx++)
                {
                    float ox = sx == 0 ? dx : -dx;
                    float leftX = sx == 0 ? anchor.x + ox : anchor.x + ox - w;
                    bool inB = leftX >= 0f && topY >= 0f && leftX + w <= plotW && topY + h <= plotH;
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
                return;
            }
            if (!picked) { bestSx = fbSx; bestSy = fbSy; }
            if (!lab.gameObject.activeSelf) lab.gameObject.SetActive(true);
            var labRt = (RectTransform)lab.transform;
            bool left = bestSx == 1, bot = bestSy == 1;
            lab.transform.rotation = plotRt.rotation;
            labRt.pivot = new Vector2(left ? 1f : 0f, bot ? 0f : 1f);
            lab.alignment = bot ? (left ? TextAnchor.LowerRight : TextAnchor.LowerLeft) : (left ? TextAnchor.UpperRight : TextAnchor.UpperLeft);
            labRt.anchoredPosition = new Vector2(rx + (left ? -dx : dx), -(ry + (bot ? -dy : dy)));
        }

        void PlotTracks(DynamicMap dm, Unit pdt, bool pdtAir, bool imp, float zoomT)
        {
            drawnLocks.Clear();
            trackBuf.Clear();
            int max = Mathf.RoundToInt(F("tracks.max"));
            float vScale = F("tracks.vel_scale"), vMin = F("tracks.vel_min_px"), vMax = F("tracks.vel_max_px");
            float agAlt = F("ag_alt_m");
            float trkSz = wideZoomOk ? F("tracks.px") * Mathf.Lerp(1f, F("tracks.zoom_scale_min"), zoomT) : 0f;

            // Reserve PDT + secondary lock positions first so labels never collide with lock numbers
            for (int i = 0; i < lockBuf.Count; i++)
            {
                var lu = lockBuf[i];
                if (lu == null || lu.disabled) continue;
                HuntsmenContacts.Current(ac, lu, out Vector3 lk3);
                Vector2 lp = ClampPlot(ToPlot(lk3));
                if (wideZoomOk)
                    placedRects.Add(new Rect(lp.x, lp.y - F("tracks.alt_h"), F("tracks.alt_w") * 0.5f, F("tracks.alt_h")));
            }

            if (dm != null && dm.mapIcons != null && dm.mapDisplayFactor > 0f)
            {
                foreach (var mi in dm.mapIcons)
                {
                    var um = mi as UnitMapIcon;
                    if (um == null || um.unit == null || um.unit == ac || um.unit.disabled || um.unit is Missile || !um.gameObject.activeSelf || um.iconImage == null) continue;
                    var u = um.unit;
                    int lockIdx = lockBuf.IndexOf(u);
                    HuntsmenContacts.Current(ac, u, out Vector3 up3);
                    bool isAir = (u is Aircraft) || (up3.y > agAlt);
                    if (!isAir && lockIdx < 0) continue; // keep surface ground/naval clutter off scope unless locked or emitting RWR

                    var lp = um.iconImage.transform.localPosition;
                    Vector3 gp = new Vector3(lp.x / dm.mapDisplayFactor, up3.y, lp.y / dm.mapDisplayFactor);
                    Vector2 p = ToPlot(gp);
                    if (lockIdx >= 0) continue; // locked tracks drawn on top after free tracks
                    if (p.x < 0f || p.y < 0f || p.x > plotW || p.y > plotH) continue;
                    var mode = DynamicMap.GetFactionMode(u.NetworkHQ);
                    int prio = mode == FactionMode.Enemy ? 2 : (mode == FactionMode.Friendly ? 0 : 1);
                    trackBuf.Add((u, p, gp.y, prio));
                }
            }
            // Sort ascending by priority (Friendly -> Unknown -> Hostile on top)
            for (int i = 1; i < trackBuf.Count; i++)
            {
                var it = trackBuf[i]; int j = i - 1;
                while (j >= 0 && it.prio < trackBuf[j].prio) { trackBuf[j + 1] = trackBuf[j]; j--; }
                trackBuf[j + 1] = it;
            }
            int n = 0;
            for (int i = 0; i < trackBuf.Count && n < max; i++)
            {
                var it = trackBuf[i];
                DrawAirTrack(it.u, it.p, it.altM, imp, vScale, vMin, vMax, trkSz, it.prio == 2);
                n++;
            }

            // Draw secondary locks, then PDT (1) on top of all tracks
            for (int i = lockBuf.Count - 1; i >= 0; i--)
            {
                var u = lockBuf[i];
                if (u == null || u.disabled || drawnLocks.Contains(u)) continue;
                drawnLocks.Add(u);
                HuntsmenContacts.Current(ac, u, out Vector3 up3);
                bool isAir = (u is Aircraft) || (up3.y > agAlt);
                DrawLockedTrack(u, i, ToPlot(up3), isAir, imp);
            }
        }

        void DrawAirTrack(Unit u, Vector2 p, float altM, bool imp, float vScale, float vMin, float vMax, float trkSz, bool isHostile)
        {
            var mode = DynamicMap.GetFactionMode(u.NetworkHQ);
            string kind = mode == FactionMode.Friendly ? "T_air_friendly" : (mode == FactionMode.Enemy ? "T_air_hostile" : "T_air_unk");
            Color col = Col(mode == FactionMode.Friendly ? "tracks.friendly_colour" : (mode == FactionMode.Enemy ? "tracks.hostile_colour" : "tracks.unk_colour"));

            Vector3 tv3 = u.rb != null ? u.rb.velocity : u.transform.forward * u.speed;
            Vector2 dir = DirToPlot(tv3);
            bool seen = HuntsmenContacts.Current(ac, u, out _);
            if (seen && dir.sqrMagnitude > 0f)
            {
                float len = Mathf.Clamp(u.speed * vScale, vMin, vMax);
                Line("T_vec", p, p + dir.normalized * len, col);
            }

            var r = (RectTransform)Take(kind).transform;
            if (trkSz > 0f) r.sizeDelta = new Vector2(trkSz, trkSz);
            Put(r, p);
            if (mode == FactionMode.Enemy) r.localRotation = Quaternion.Euler(0f, 0f, hdg - HuntsmenContacts.Heading(u, seen, Heading(u.transform), hdg));
            else r.localRotation = Quaternion.identity;
            var altT = r.Find("alt").GetComponent<Text>();
            HuntsmenTextFit.Apply(altT, "cp.trk.alt", AltTag(altM, imp));
            if (wideZoomOk)
            {
                PlacePlotLabel(r, altT, p, F("tracks.alt_w"), F("tracks.alt_h"), F("tracks.alt_dx"), F("tracks.alt_dy"), F("tracks.label_pad_px"), false);
            }
            else
            {
                var altRt = (RectTransform)altT.transform;
                bool flipL = p.x + F("tracks.alt_dx") + F("tracks.alt_w") > plotW;
                altT.transform.rotation = plotRt.rotation;
                altRt.pivot = new Vector2(flipL ? 1f : 0f, 1f);
                altT.alignment = flipL ? TextAnchor.UpperRight : TextAnchor.UpperLeft;
                float dx = F("tracks.alt_dx");
                altRt.anchoredPosition = new Vector2(r.sizeDelta.x * 0.5f + (flipL ? -dx : dx), -(r.sizeDelta.y * 0.5f + F("tracks.alt_dy")));
            }
        }

        void DrawLockedTrack(Unit u, int lockIdx, Vector2 rawP, bool isAir, bool imp)
        {
            Vector2 p = ClampPlot(rawP);
            if (lockIdx == 0)
            {
                Color lineCol = Col(isAir ? "tracks.pdt_line_colour" : "tracks.pdt_ag_line_colour");
                Line("T_line", c, p, lineCol);

                if (isAir && HuntsmenContacts.Current(ac, u, out _))
                {
                    Vector3 tv3 = u.rb != null ? u.rb.velocity : u.transform.forward * u.speed;
                    Vector2 dir = DirToPlot(tv3);
                    if (dir.sqrMagnitude > 0f)
                    {
                        float len = Mathf.Clamp(u.speed * F("tracks.vel_scale"), F("tracks.vel_min_px"), F("tracks.vel_max_px"));
                        Line("T_vec", p, p + dir.normalized * len, Col("tracks.pdt_aa_colour"));
                    }
                }
                var r = (RectTransform)Take(isAir ? "T_pdt" : "T_surf_lock").transform;
                Put(r, p);
                var num = r.Find("num").GetComponent<Text>();
                HuntsmenTextFit.Apply(num, "cp.pdt.num", LockNums[0]);
            }
            else
            {
                var r = (RectTransform)Take("T_lock_n").transform;
                Put(r, p);
                var num = r.Find("num").GetComponent<Text>();
                string s = lockIdx < LockNums.Length ? LockNums[lockIdx] : (lockIdx + 1).ToString(CultureInfo.InvariantCulture);
                HuntsmenTextFit.Apply(num, "cp.lock.num", s);
            }
        }

        (int msl, bool hasGuide, int activeThr) Threats(float now)
        {
            var hq = ac.NetworkHQ;
#if NXF_ARGUS
            var talosBus = ActiveTalos();
#endif
            var mw = ac.GetMissileWarningSystem();
            int msl = 0;
            bool hasPitbull = false; float pitbullDistSq = 1e9f, pitbullBrg = 0f;
            bool hasSarh = false; float sarhDistSq = 1e9f, sarhBrg = 0f; Unit sarhOwner = null;
            bool hasIr = false;
            Color mslLineCol = Col("missiles.line_colour");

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

                    var p = ToPlot(mPos);
                    if ((p - c).magnitude > ewR) p = c + (p - c).normalized * ewR;
                    Line("T_line", p, c, mslLineCol);
                    var r = (RectTransform)Take("T_msl").transform;
                    Put(r, p);
                    r.localRotation = Quaternion.Euler(0f, 0f, hdg - Mathf.Atan2(mVel.x, mVel.z) * Mathf.Rad2Deg);
                    var lab = r.Find("lab").GetComponent<Text>();
                    string w = m.seekerMode == Missile.SeekerMode.activeLock ? S("missiles.active_word") : "";
                    if (!string.IsNullOrEmpty(w))
                    {
                        HuntsmenTextFit.Apply(lab, "cp.msl.lab", w);
                        if (wideZoomOk)
                            placedRects.Add(new Rect(p.x, p.y - F("threats.label_h"), F("tracks.alt_w"), F("threats.label_h")));
                    }
                    else lab.text = "";
                    lab.transform.rotation = plotRt.rotation;
                }

            live.Clear(); dropBuf.Clear();
            bool hasActiveLock = hasPitbull || hasSarh;
            float guideHold = F("threats.guide.hold_s");
            bool hasGuide = false; float guideBrg = 0f;
            int activeNonMem = 0;

            foreach (var kv in thr)
            {
                var t = kv.Value;
                if (t.u == null || t.u.disabled) { dropBuf.Add(kv.Key); continue; }
                var st = StateOf(t, now);
                if (st == null) { dropBuf.Add(kv.Key); continue; }
                if (st != "memory") activeNonMem++;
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
                    p = ToPlot(pos3);
                    if ((p - c).magnitude > ewR) p = c + (p - c).normalized * ewR;
                }
                else p = OnBearing(brg, ewR * F("threats.bearing_only_frac"));
                if (st == "guide" || st == "launch") hasActiveLock = true;
                if (now - t.target < guideHold && !hasGuide) { hasGuide = true; guideBrg = brg; }
                live.Add((t, st, brg, p, known));
            }
            for (int i = 0; i < dropBuf.Count; i++) thr.Remove(dropBuf[i]);

            for (int i = 1; i < live.Count; i++)
            {
                var it = live[i]; int j = i - 1;
                while (j >= 0 && Before(it, live[j])) { live[j + 1] = live[j]; j--; }
                live[j + 1] = it;
            }

            if (F("threats.filter_search_on_lock") != 0f && hasActiveLock)
                for (int i = live.Count - 1; i >= 0; i--)
                    if (live[i].st == "memory" || live[i].st == "search") live.RemoveAt(i);

            int cap = Mathf.RoundToInt(F("threats.max"));
            if (live.Count > cap) live.RemoveRange(cap, live.Count - cap);

            const float pulseFloor = 0.55f;                                   // a launch breathes; it never vanishes
            float pulse = Mathf.Lerp(pulseFloor, 1f, 0.5f + 0.5f * Mathf.Cos(now * F("threats.blink_hz") * Mathf.PI));
            float la = F("threats.line_alpha");
            for (int k = 0; k < live.Count; k++)
            {
                var x = live[k];
                var lk = LookOf(x.st);
                if (lk.line) { var lc = lk.col; lc.a *= la; Line("T_line", c, x.p, lc); }
                var r = (RectTransform)Take(lk.thrKind).transform;
                Put(r, x.p);
                var img = r.GetComponent<Image>();
                img.enabled = true;
                var ic = img.color; ic.a = lk.col.a * (lk.blink ? pulse : 1f); img.color = ic;
                var lab = r.Find("lab").GetComponent<Text>();
                HuntsmenTextFit.Apply(lab, "cp.thr.lab", Code(x.t.u));
                if (wideZoomOk)
                {
                    bool highPrio = x.st == "launch" || x.st == "guide" || x.st == "track";
                    PlacePlotLabel(r, lab, x.p, F("threats.label_w"), F("threats.label_h"), F("threats.label_dx"), F("threats.label_dy"), F("tracks.label_pad_px"), highPrio);
                }
                else
                {
                    var labRt = (RectTransform)lab.transform;
                    bool flipL = x.p.x + F("threats.label_dx") + F("threats.label_w") > plotW;
                    labRt.pivot = new Vector2(flipL ? 1f : 0f, 1f);
                    lab.alignment = flipL ? TextAnchor.UpperRight : TextAnchor.UpperLeft;
                    float ldx = F("threats.label_dx");
                    labRt.anchoredPosition = new Vector2(r.sizeDelta.x * 0.5f + (flipL ? -ldx : ldx), -(r.sizeDelta.y * 0.5f + F("threats.label_dy")));
                }
            }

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
                var end = OnBearing(jamBearing, ewR);
#else
                var end = OnBearing(Bearing(kv.Key.GlobalPosition().AsVector3()), ewR);
#endif
                var jr = Take("T_jam");
                var r = (RectTransform)jr.transform; var d = end - c;
                Put(r, c); r.sizeDelta = new Vector2(d.magnitude, r.sizeDelta.y);
                r.localRotation = Quaternion.Euler(0f, 0f, -Mathf.Atan2(d.y, d.x) * Mathf.Rad2Deg);
                var lab = (RectTransform)r.Find("lab"); lab.anchoredPosition = new Vector2(d.magnitude, 0f); lab.rotation = plotRt.rotation;
            }
            for (int i = 0; i < dropBuf.Count; i++) jam.Remove(dropBuf[i]);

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
                if (b1 != lastB1 || b2 != lastB2 || irBanner) { lastB1 = b1; lastB2 = b2; Set("cp.notch", S("notch.word") + " " + b1.ToString("000") + "/" + b2.ToString("000")); }
            }
            else if (irBanner)
            {
                if (lastB1 != -2) { lastB1 = -2; lastB2 = -2; Set("cp.notch", S("notch.ir_word")); }
            }
            else { if (lastB1 != -1) Set("cp.notch", ""); lastB1 = lastB2 = -1; notchPhase = -1; }
            notchPhase = -1;
            NotchPhase(now);
#if NXF_ARGUS
            if (talosBus != null && talosScope == null && tx.TryGetValue("cp.notch", out var scopeText))
                talosScope = new TalosScope(plotRt, scopeText.font, ToPlot, Line);
            talosScope?.Draw(talosBus, c, ewR, false);
            if (talosBus != null && ordnanceStrip == null && tx.TryGetValue("cp.notch", out var stripText))
                ordnanceStrip = new OrdnanceStrip(plotRt, stripText.font, ToPlot, Line);
            if (talosBus != null) talosBus.Ordnance.Refresh(ac);
            ordnanceStrip?.Draw(talosBus?.Ordnance, c, ewR);
#endif

            return (msl, hasActiveLock, activeNonMem);
        }

        static int Rank(string s) => Array.IndexOf(States, s);
        bool Before((Thr t, string st, float brg, Vector2 p, bool known) a, (Thr t, string st, float brg, Vector2 p, bool known) b)
        {
            int ra = Rank(a.st), rb = Rank(b.st);
            return ra != rb ? ra > rb : (a.p - c).sqrMagnitude < (b.p - c).sqrMagnitude;
        }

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
    }
}
