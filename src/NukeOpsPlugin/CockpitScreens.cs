using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace NukeOps.NX
{
    // Runtime logic of the NX cockpit tac screen (Unity side: Editor/NukeOpsTacLayout.cs builds NX_TacScreen.prefab).
    // Vanilla tac-screen apps drive the radar, flight instruments, engine panels, system cells and the missile light. Two NX pieces
    // have no vanilla app, so this component drives them:
    //   NxFuelView   the fuel page: one Image per fuel tank (Fill_<part>), filled by that tank's level, tinted green / amber / red,
    //                plus the total in FuelTotal. The tanks are the FuelTank components of the NX parts (builder: nx_tuning_v8.json).
    //   NxPfd        the primary flight display (left window): attitude, speed / altitude tapes, heading rose. The page logic is
    //                NxPfdView (shared with the Unity preview); this component feeds it the aircraft's state every frame.
    //   NxAlertText  the status strip's alert line: the most urgent active alert (low fuel, engine damage / failure, engine fire),
    //                cycling when there are several. The missile alert is the vanilla MissileWarningLight and is not duplicated here.
    //   NxStores     the stores pane's per-station count (Cnt_<hardpoint index>): rounds left on that station. The colours come from the
    //                vanilla PylonIndicator (builder: NukeOpsStoresView), which is rebuilt over NX's hardpoints.
    // Game parts are NOT found by walking the aircraft's transforms: the game's physics reparents every AeroPart to the scene root when
    // an aircraft is simulated locally (AeroPart.CreateRB / Aircraft.SetComplexPhysics), so GetComponentsInChildren from the aircraft sees only
    // the root's own components (0.4.25: 'no FuelTank on part ...' for 9 of 10 tanks, 870 kg shown instead of 5000). The game's own lists
    // are used instead (Aircraft.GetFuelTanks, engineStates, partLookup, damageables), the way the vanilla StatusDisplay does.
    // Attached by a Harmony postfix on TacScreen.Initialize, which the game calls only for the local player's aircraft.
    public sealed class NxTacScreenLogic : MonoBehaviour
    {
        const float Period = 0.25f;                  // s between display updates
        const float CycleSeconds = 1.5f;             // s per alert when several are active
        static readonly Color Green = new Color(0.25f, 1f, 0.45f, 1f);
        static readonly Color Amber = new Color(1f, 0.75f, 0.15f, 1f);
        static readonly Color Red = new Color(1f, 0.25f, 0.2f, 1f);

        sealed class TankView { public FuelTank tank; public Image fill; public string part; }
        sealed class StoreView { public int index; public TMP_Text count; public string shown; }
        sealed class Alert { public string text; public int priority; public Color color; }

        Component aircraft;
        readonly List<TankView> tanks = new List<TankView>();
        readonly List<StoreView> stores = new List<StoreView>();
        bool loggedFirst;
        string lastAlert = "";
        TMP_Text fuelTotal, alertText;
        readonly Dictionary<string, bool> engineDamaged = new Dictionary<string, bool>();
        readonly Dictionary<string, bool> engineFailed = new Dictionary<string, bool>();
        readonly Dictionary<string, string> reports = new Dictionary<string, string>();   // engine fire etc.: key = reporter name
        readonly List<Action> unsubscribe = new List<Action>();
        float next;
        NxPfdView pfd;
        Aircraft pfdAircraft;

        internal static void Attach(Component tacScreen, Component aircraft)
        {
            if (tacScreen == null || aircraft == null || !NxOwn.Is(aircraft)) return;
            if (tacScreen.transform.Find("Canvas/NxHuntsmen") != null)
            {
                HuntsmenScreenLogic.Attach(tacScreen, aircraft);
#if NXF_ARGUS
                ArgusFlightDisplay.Attach(tacScreen, aircraft as Aircraft);
#endif
                return;
            }
            var view = tacScreen.transform.Find("Canvas/NxFuelView");
            if (view == null) return;                                            // not the NX tac screen
            if (tacScreen.GetComponent<NxTacScreenLogic>() != null) return;
            var s = tacScreen.gameObject.AddComponent<NxTacScreenLogic>();
            s.aircraft = aircraft;
            // the aircraft's registered tanks (FuelTank.Awake registers itself): independent of where physics has put the part's transform
            var ac = aircraft as Aircraft;
            var registered = ac != null ? ac.GetFuelTanks() : null;
            var byKey = new Dictionary<string, FuelTank>();
            if (registered != null)
            {
                foreach (var t in registered)
                {
                    if (t == null) continue;
                    var key = TankKey(t, aircraft);
                    if (byKey.ContainsKey(key)) Plugin.Log.LogWarning($"fuel view: two tanks on part {key}, using the first");
                    else byKey[key] = t;
                }
            }
            else   // not an Aircraft (cannot happen in the game): fall back to the transform walk
            {
                foreach (var t in aircraft.GetComponentsInChildren<FuelTank>(true)) if (t != null) byKey[TankKey(t, aircraft)] = t;
            }
            foreach (var fill in view.GetComponentsInChildren<Image>(true))
            {
                if (!fill.name.StartsWith("Fill_", StringComparison.Ordinal)) continue;
                var part = fill.name.Substring(5);
                if (!byKey.TryGetValue(part, out var tank)) { Plugin.Log.LogWarning($"fuel view: no FuelTank on part {part} (registered: {string.Join(", ", byKey.Keys)})"); continue; }
                s.tanks.Add(new TankView { tank = tank, fill = fill, part = part });
            }
            var unused = byKey.Where(kv => kv.Value != null && kv.Value.GetCapacity() > 0f && !s.tanks.Any(t => t.tank == kv.Value)).Select(kv => kv.Key).ToList();
            if (unused.Count > 0) Plugin.Log.LogWarning($"fuel view: tanks with capacity but no picture: {string.Join(", ", unused)}");
            s.fuelTotal = view.Find("FuelTotal")?.GetComponent<TMP_Text>();
            var title = view.Find("FuelTitle")?.GetComponent<TMP_Text>();
            if (title != null) title.text = "FUEL";
            s.alertText = tacScreen.transform.Find("Canvas/NxAlertText")?.GetComponent<TMP_Text>();
            s.SubscribeEngines();
            foreach (var cnt in tacScreen.transform.GetComponentsInChildren<TMP_Text>(true))
                if (cnt.name.StartsWith("Cnt_", StringComparison.Ordinal) && int.TryParse(cnt.name.Substring(4), out var idx))
                    s.stores.Add(new StoreView { index = idx, count = cnt });
            var pfdRoot = tacScreen.transform.Find("Canvas/NxPfd");
            if (pfdRoot != null)
            {
                s.pfd = new NxPfdView(pfdRoot);
                s.pfdAircraft = aircraft as Aircraft;
                if (!s.pfd.Bind() || s.pfdAircraft == null) { Plugin.Log.LogWarning("NX PFD: bind failed, the page stays static"); s.pfd = null; }
            }
            float capAll = 0f, kgAll = 0f; int nReg = 0;
            if (registered != null) foreach (var t in registered) if (t != null) { nReg++; capAll += t.GetCapacity(); kgAll += t.GetLevel(); }
            Plugin.Log.LogInfo($"NX tac screen: fuel view on {s.tanks.Count} of {nReg} registered tanks (capacity {capAll:F0} kg, now {kgAll:F0} kg), stores pane on {s.stores.Count} stations, alert text {(s.alertText != null ? "on" : "missing")}");
        }

        // engines: the aircraft's own list (Turbojet registers itself); damage reports: every part (partLookup) and every damageable, as the vanilla
        // StatusDisplay does. The old walk over aircraft.GetComponentsInChildren missed every reparented part, so no engine alert ever fired.
        void SubscribeEngines()
        {
            var ac = aircraft as Aircraft;
            var seen = new HashSet<object>();
            int nEng = 0, nRep = 0;
            void AddEngine(IEngine eng)
            {
                if (eng == null || !seen.Add(eng)) return;
                var key = eng.transform.gameObject.name;
                Action dmg = () => engineDamaged[key] = true;
                Action dis = () => engineFailed[key] = true;
                eng.OnEngineDamage += dmg; eng.OnEngineDisable += dis;
                unsubscribe.Add(() => { eng.OnEngineDamage -= dmg; eng.OnEngineDisable -= dis; });
                nEng++;
            }
            void AddReporter(IReportDamage rep, string key)
            {
                if (rep == null || !seen.Add(rep)) return;
                Action<OnReportDamage> h = e => { if (!string.IsNullOrEmpty(e.failureMessage)) reports[key] = e.failureMessage; };
                rep.onReportDamage += h;
                unsubscribe.Add(() => rep.onReportDamage -= h);
                nRep++;
            }
            if (ac != null)
            {
                foreach (var e in ac.engineStates) AddEngine(e);
                foreach (var part in ac.partLookup)
                    if (part != null) foreach (var rep in part.GetComponents<IReportDamage>()) AddReporter(rep, part.gameObject.name);
                foreach (var d in ac.damageables)
                {
                    if (!(d.Damageable is IReportDamage rep)) continue;
                    var tr = d.Damageable.GetTransform();
                    AddReporter(rep, tr != null ? tr.gameObject.name : "part");
                }
            }
            foreach (var comp in aircraft.GetComponentsInChildren<MonoBehaviour>(true))    // whatever is still under the root (also the non-Aircraft fallback)
            {
                if (comp == null) continue;
                if (comp is IEngine eng) AddEngine(eng);
                if (comp is IReportDamage rep) AddReporter(rep, comp.gameObject.name);
            }
            Plugin.Log.LogInfo($"NX tac screen: alerts subscribed to {nEng} engines and {nRep} damage reporters");
        }

        // the tank's part name as the fuel view names its picture (Fill_<part>): the root's tank is 'NX', whatever the clone is called
        static string TankKey(FuelTank t, Component aircraft)
        {
            if (t.gameObject == aircraft.gameObject) return "NX";
            var n = t.gameObject.name;
            return n.EndsWith("(Clone)", StringComparison.Ordinal) ? n.Substring(0, n.Length - 7) : n;
        }

        void OnDestroy()
        {
            foreach (var u in unsubscribe) { try { u(); } catch { } }
            unsubscribe.Clear();
        }

        static Color FuelColor(float level) => level > 0.5f ? Green : level > 0.2f ? Amber : Red;

        static string Side(string partName) => partName.EndsWith("_L", StringComparison.Ordinal) ? "L" : partName.EndsWith("_R", StringComparison.Ordinal) ? "R" : "";

        void Update()
        {
            if (pfd != null) UpdatePfd();
            if (Time.unscaledTime < next) return;
            next = Time.unscaledTime + Period;
            float sum = 0f, cap = 0f;
            foreach (var t in tanks)
            {
                if (t.fill == null) continue;
                if (t.tank == null) { t.fill.fillAmount = 0f; continue; }          // the part (and its tank) broke off
                float c = t.tank.GetCapacity(), l = t.tank.GetLevel();
                float level = c > 0f ? Mathf.Clamp01(l / c) : 0f;
                t.fill.fillAmount = level;
                t.fill.color = FuelColor(level);
            }
            // the total is the game's own: every registered tank, with or without a picture (what Aircraft.GetFuelLevel / GetFuelQuantity add up)
            var ac = aircraft as Aircraft;
            if (ac != null)
            {
                foreach (var t in ac.GetFuelTanks()) { if (t == null) continue; cap += t.GetCapacity(); sum += t.GetLevel(); }
            }
            else
            {
                foreach (var t in tanks) if (t.tank != null) { cap += t.tank.GetCapacity(); sum += t.tank.GetLevel(); }
            }
            float ratio = cap > 0f ? sum / cap : 0f;
            if (fuelTotal != null)
            {
                bool lb = PlayerSettings.unitSystem == PlayerSettings.UnitSystem.Imperial;
                fuelTotal.text = lb ? $"{sum * 2.20462f:N0} lb  {ratio * 100f:F0}%" : $"{sum:N0} kg  {ratio * 100f:F0}%";
                fuelTotal.color = FuelColor(ratio);
            }
            if (!loggedFirst && cap > 0f)
            {
                loggedFirst = true;
                Plugin.Log.LogInfo($"NX fuel view first reading: {sum:F0} of {cap:F0} kg ({ratio * 100f:F0}%) over {tanks.Count(t => t.tank != null)} pictured tanks");
            }
            UpdateStores(ac);
            if (alertText != null) ShowAlerts(ratio, cap > 0f);
        }

        // the aircraft's flight state, as the vanilla HUD apps compute it (Altitude, MachIndicator, GIndicators, AoADisplay, Bearing, Climbrate)
        void UpdatePfd()
        {
            var a = pfdAircraft;
            if (a == null) { pfd = null; return; }
            var tr = a.transform;
            Vector3 f = tr.forward, up = tr.up, r = tr.right;
            var rb = a.CockpitRB();
            Vector3 v = rb != null ? rb.velocity : Vector3.zero;
            float horiz = new Vector2(v.x, v.z).magnitude;
            var s = new NxPfdView.State
            {
                pitch = Mathf.Asin(Mathf.Clamp(f.y, -1f, 1f)) * Mathf.Rad2Deg,
                roll = Mathf.Atan2(-r.y, up.y) * Mathf.Rad2Deg,                          // right bank positive
                heading = Mathf.Repeat(Mathf.Atan2(f.x, f.z) * Mathf.Rad2Deg, 360f),
                track = Mathf.Repeat(Mathf.Atan2(v.x, v.z) * Mathf.Rad2Deg, 360f),
                haveTrack = horiz > 5f,
                fpa = Mathf.Atan2(v.y, horiz) * Mathf.Rad2Deg,
                speed = a.speed,
                groundSpeed = horiz,
                altitude = tr.position.GlobalY(),
                radarAlt = a.radarAlt,
                vs = v.y,
                imperial = PlayerSettings.unitSystem == PlayerSettings.UnitSystem.Imperial,
                assist = a.flightAssist,
            };
            s.mach = a.speed / Mathf.Max(LevelInfo.GetSpeedOfSound(a.GlobalPosition().y), 1f);
            if (a.pilots != null && a.pilots.Length > 0 && a.pilots[0] != null) s.g = Vector3.Dot(a.pilots[0].GetAccel() + Vector3.up, up);
            if (a.speed > 10f && a.cockpit != null && a.cockpit.rb != null)
            {
                var vc = a.cockpit.transform.InverseTransformDirection(a.cockpit.rb.velocity);
                s.aoa = Mathf.Atan2(vc.y, vc.z) * -57.29578f;
            }
            pfd.Apply(s);
        }

        // rounds left per station: the sum over the weapons on that hardpoint index (the PylonIndicator colours the digits: green armed, red empty, grey no store)
        void UpdateStores(Aircraft ac)
        {
            if (stores.Count == 0 || ac == null || ac.weaponManager == null) return;
            var map = ac.weaponManager.HardpointsIndexes;
            foreach (var sv in stores)
            {
                if (sv.count == null) continue;
                string text = "-";
                if (map.TryGetValue(sv.index, out var list))
                {
                    int ammo = 0;
                    foreach (var w in list) if (w != null) ammo += w.ammo;
                    text = ammo.ToString();
                }
                if (text != sv.shown) { sv.shown = text; sv.count.text = text; }
            }
        }

        void ShowAlerts(float fuelRatio, bool hasFuel)
        {
            var list = new List<Alert>();
            if (hasFuel && fuelRatio < 0.10f) list.Add(new Alert { text = "FUEL CRIT", priority = 80, color = Red });
            else if (hasFuel && fuelRatio < 0.20f) list.Add(new Alert { text = "FUEL LOW", priority = 40, color = Amber });
            foreach (var kv in reports) list.Add(new Alert { text = kv.Value, priority = 100, color = Red });
            foreach (var kv in engineFailed) if (kv.Value) list.Add(new Alert { text = $"ENG {Side(kv.Key)} FAIL".Replace("  ", " "), priority = 90, color = Red });
            foreach (var kv in engineDamaged) if (kv.Value && !(engineFailed.TryGetValue(kv.Key, out var f) && f)) list.Add(new Alert { text = $"ENG {Side(kv.Key)} DMG".Replace("  ", " "), priority = 50, color = Amber });
            if (list.Count == 0) { if (lastAlert != "") { lastAlert = ""; alertText.text = ""; } return; }
            list.Sort((a, b) => b.priority.CompareTo(a.priority));
            var shown = list[(int)(Time.unscaledTime / CycleSeconds) % list.Count];
            if (shown.text != lastAlert) { lastAlert = shown.text; alertText.text = shown.text; Plugin.Log.LogInfo("NX alert: " + shown.text); }
            // red alerts blink, amber ones are steady
            bool on = shown.color != Red || ((int)(Time.unscaledTime * 3f) & 1) == 0;
            alertText.color = on ? shown.color : new Color(shown.color.r, shown.color.g, shown.color.b, 0.25f);
        }
    }

    static class CockpitScreensPatch
    {
        internal static void Apply(Harmony harmony)
        {
#if NXF_ARGUS
#endif
            var tac = global::NukeOps.NX.GameTypes.Named("TacScreen");
            var init = tac != null ? AccessTools.Method(tac, "Initialize") : null;
            if (init == null) { Plugin.Log.LogError("NX tac screen: TacScreen.Initialize not found; the fuel view and alert text stay static"); return; }
            harmony.Patch(init, postfix: new HarmonyMethod(typeof(CockpitScreensPatch), nameof(AfterInitialize)));
        }

        // parameter names must match the game's: Initialize(Aircraft aircraft, Cockpit cockpit)
        static void AfterInitialize(object __instance, object aircraft)
        {
            try { NxTacScreenLogic.Attach(__instance as Component, aircraft as Component); }
            catch (Exception e) { Plugin.Log.LogError("NX tac screen attach failed: " + e); }
        }
    }
}
