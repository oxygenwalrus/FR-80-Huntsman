#if NXF_RAILGUN
using System;
using System.Collections.Generic;
using System.Reflection;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;
using UnityEngine.UI;

namespace NukeOps.NX
{
    // AIM HUD (P2 presentation round, worker A; director 2026-11-30: "Okay we want the entire custom aiming setup for the hud"). Built only with NXF_RAILGUN.
    // How the game draws its gun symbology (Assembly-CSharp 0.34: CombatHUD.ShowWeaponStation instantiates the station's HUDWeaponState prefab (HUDBoresightState for a gun)
    // under FlightHud.GetHUDCenter(); its images are placed each LateUpdate at mainCamera.WorldToScreenPoint(world point) with z zeroed, on the HUD's screen-space canvas; the
    // HUD centre itself sits on the nose (cockpit forward x 4000 m) and turns with the camera's roll against the cockpit). This overlay does the same: one root under the HUD
    // centre, made at run time, sprites drawn in code, nothing in any prefab.
    //   when     : the player's own aircraft (CombatHUD.aircraft, simulated here), a railgun round the selected station (its Gun carries a RailgunPodDriver), the pod wanted out
    //              or not yet stowed; the round's RAILHUD| marker (builder, Data/nx_railgun_<airframe>.json `hud`) present and understood; setting "Huntsmen Railgun / AIM HUD" on
    //   elements : gate ring (dashes at the RAIL TRACK gate round the nose; the final gate in a Lance's last second), gimbal travel outline (dots round the rails' rest line;
    //              only with the gimbal on and the pod out), rails pipper (the round's point at the target's range along the rails now, gravity drop included; the stock pipper
    //              and its lead line faded to the data's alpha meanwhile, by CanvasRenderer alpha, which the game never sets), target ring (arc filling with SOLVE, solid at
    //              TRK / HOLD, broken on COAST, cross on LOST), hold bar (seconds to arrival running down; FREE / LOST), status line (code, rounds, charge, shots; POD / CHARGE
    //              flash on a refused shot; AIM / LIMIT)
    //   cues     : RailCues.Cue on every change of the RAIL TRACK word and of the gimbal word, and on a refused trigger, whatever the setting (the pod sounds listen)
    //   sources  : read only: RailTrackDriver.HudLine (the existing text cue), RailGimbal.HudWord, RailgunPod.MayFire / Supply, the pod driver's p / Out / Wanting, the markers
    // Never blocks anything: nothing here touches the trigger, the ammunition, the capacitor, the pod or the rails. The stock HUD and the text cues stay as they are; anything
    // that throws is logged once, the overlay is hidden for the rest of the session and the stock pipper's alpha is put back.
    static class RailHud
    {
        internal const string Section = "Huntsmen Railgun", Key = "AIM HUD";
        internal const string Description = "The railgun pod's own aiming symbology on the HUD while a railgun round is selected and the pod is out: the RAIL TRACK gate ring, the gimbal's travel, the rails pipper, the target's SOLVE / TRK / COAST / LOST ring, the hold bar and a status line. Untick to keep only the stock HUD and the RAIL TRACK text on the weapon line; takes effect at once.";

        internal static ConfigEntry<bool> Setting;
        internal static bool On => !Modes.Vanilla && (Setting == null || Setting.Value);
        static FieldInfo ticksField;

        internal static void Apply(Harmony harmony, ConfigFile config)
        {
            Setting = config.Bind(Section, Key, true, Description);
            ticksField = AccessTools.Field(typeof(Gun), "ticksSinceTriggerPull");
            var fire = AccessTools.Method(typeof(Gun), "Fire");
            if (fire != null && ticksField != null) harmony.Patch(fire, postfix: new HarmonyMethod(typeof(RailHud), nameof(AfterFire)));
            else Plugin.Log.LogWarning("AIM HUD: Gun.Fire / ticksSinceTriggerPull not found; no POD / CHARGE flash and no REFUSED cue (the rest of the HUD works)");
            var go = new GameObject("NukeOps_RailHud");
            UnityEngine.Object.DontDestroyOnLoad(go);
            go.hideFlags = HideFlags.HideAndDontSave;
            go.AddComponent<RailHudDriver>();
            Plugin.Log.LogInfo($"AIM HUD: ready; setting '{Key}' is {(On ? "on" : "off")} (a round without a RAILHUD| marker keeps the stock HUD and the text cues only)");
        }

        // the trigger got through Gun.Fire (it zeroed ticksSinceTriggerPull) on the player's selected railgun while the pod refuses the shot: a refused press
        static void AfterFire(Gun __instance)
        {
            var drv = RailHudDriver.Instance;
            if (drv == null || __instance == null || !ReferenceEquals(__instance, RailHudDriver.CurrentGun)) return;
            try
            {
                if ((int)ticksField.GetValue(__instance) != 0) return;
                var pod = RailHudDriver.CurrentPod;
                if (pod == null || pod.aircraft == null || !pod.aircraft.LocalSim || RailgunPod.MayFire(pod)) return;
                var ps = RailgunPod.Supply(pod.aircraft);
                drv.NoteRefused(RailHudRules.RefuseWord(pod.Out, ps == null || ps.GetChargeKJ() >= pod.cfg.energyKj));
            }
            catch (Exception e) { drv.Fail("refused shot", e); }
        }
    }

    [DefaultExecutionOrder(30000)]      // after the game's HUD and camera (both in LateUpdate at the default order): the overlay is placed on this frame's view
    public sealed class RailHudDriver : MonoBehaviour
    {
        internal static RailHudDriver Instance;
        internal static Gun CurrentGun;
        internal static RailgunPodDriver CurrentPod;

        sealed class GunInfo
        {
            public RailgunPodDriver pod; public RailTrackDriver trk; public TrackCfg track; public GimbalCfg gimbal; public GimbalPivot pivot; public HudCfg hud;
            public Transform muzzle, rails; public RailGimbalDriver gim;
        }
        readonly Dictionary<Gun, GunInfo> infos = new Dictionary<Gun, GunInfo>();
        Aircraft lastAc;

        // cue state
        TrackView lastView = TrackView.None;
        string lastGim = "";
        readonly Dictionary<string, float> lastCue = new Dictionary<string, float>();
        float refuseT = -100f; string refuseWord = "";
        bool cuesBroken, hudBroken, failLogged;

        // overlay
        Transform hudCenter; GameObject root;
        Image[] dashes = new Image[0], dots = new Image[0];
        Image pipper, pipperDot, ringArc, ringSolid, ringBroken, ringCross, barBack, barFill;
        Text status, barText;
        Vector3[] scr = new Vector3[0];
        float ttg0 = float.NaN, lastTtg = float.NaN;
        readonly List<Graphic> faded = new List<Graphic>();
        static FieldInfo weaponStateField, projField, lineField, indAmmoField;
        static Sprite sRing, sBroken, sCross, sDot, sWhite;

        void Awake() { Instance = this; }

        void OnDestroy() { if (Instance == this) Instance = null; RestoreStock(); }

        internal void NoteRefused(string word)
        {
            if (string.IsNullOrEmpty(word)) return;
            float now = Time.time;
            bool newPress = now - refuseT > 0.25f;                                           // Fire is called every frame the trigger is held: one cue per press
            refuseT = now; refuseWord = word;
            if (newPress) RaiseCue(RailCues.Refused, 0f);
        }

        internal void Fail(string where, Exception e)
        {
            hudBroken = true;
            try { Hide(); RestoreStock(); } catch (Exception) { }
            if (failLogged) return;
            failLogged = true;
            Plugin.Log.LogError($"AIM HUD {where} failed; the railgun overlay is off for this session, the stock HUD and the RAIL TRACK text stay (logged once): {e}");
        }

        void RaiseCue(string cue, float repeatS)
        {
            if (cue == null || cuesBroken) return;
            float now = Time.time;
            if (lastCue.TryGetValue(cue, out var t) && !RailHudRules.CueAllowed(now, t, repeatS)) return;
            lastCue[cue] = now;
            RailCues.Raise(cue);
        }

        GunInfo InfoFor(Gun g)
        {
            if (infos.TryGetValue(g, out var gi) && gi != null && gi.pod != null) return gi;
            var pod = g.GetComponent<RailgunPodDriver>();
            if (pod == null) return null;
            gi = new GunInfo { pod = pod, trk = g.GetComponent<RailTrackDriver>(), gim = g.GetComponent<RailGimbalDriver>() };
            foreach (Transform c in g.transform)
            {
                var n = c.name;
                if (n.StartsWith(RailHudRules.Prefix, StringComparison.Ordinal)) gi.hud = RailHudRules.Parse(n);
                else if (n.StartsWith(RailTrackRules.Prefix, StringComparison.Ordinal)) gi.track = RailTrackRules.Parse(n);
                else if (n.StartsWith(RailGimbalRules.Prefix, StringComparison.Ordinal)) gi.gimbal = RailGimbalRules.Parse(n);
                else if (n.StartsWith(RailGimbalRules.PivotPrefix, StringComparison.Ordinal)) gi.pivot = RailGimbalRules.ParsePivot(n);
            }
            foreach (var t in g.GetComponentsInChildren<Transform>(true)) if (t.name == "LOC_Railgun_Muzzle") { gi.muzzle = t; break; }
            if (gi.pivot != null) gi.rails = pod.FindPart(gi.pivot.rails);
            infos[g] = gi;
            bool hadMarker = false; foreach (Transform c in g.transform) if (c.name.StartsWith(RailHudRules.Prefix, StringComparison.Ordinal)) hadMarker = true;
            if (hadMarker && gi.hud == null) Plugin.Log.LogWarning($"AIM HUD on {pod.aircraft.name}: RAILHUD| marker not understood; this round keeps the stock HUD and the text cues");
            return gi;
        }

        void LateUpdate()
        {
            Gun gun = null; GunInfo gi = null; Aircraft ac = null; WeaponStation st = null;
            try
            {
                var hud = SceneSingleton<CombatHUD>.i;
                ac = hud != null ? hud.aircraft : null;
                if (!ReferenceEquals(ac, lastAc)) { infos.Clear(); lastAc = ac; }                 // a new aircraft (respawn, new mission): forget the old guns
                st = ac != null && ac.LocalSim && ac.weaponManager != null ? ac.weaponManager.currentWeaponStation : null;
                if (st != null && st.Weapons != null)
                    foreach (var w in st.Weapons) if (w is Gun g && g != null) { var x = InfoFor(g); if (x != null) { gun = g; gi = x; break; } }
            }
            catch (Exception e) { gun = null; gi = null; Fail("selection", e); }
            CurrentGun = gun; CurrentPod = gi != null ? gi.pod : null;
            if (gi == null) { lastView = TrackView.None; lastGim = ""; Hide(); RestoreStock(); return; }

            // the RAIL TRACK word and the gimbal word: cues (whatever the setting), and what the overlay shows
            TrackView view = TrackView.None; float val = float.NaN; string gim = "";
            try
            {
                if (gi.trk == null) gi.trk = gun.GetComponent<RailTrackDriver>();
                view = RailHudRules.ParseTrack(gi.trk != null ? gi.trk.HudLine() : "", out val);
                gim = RailGimbal.HudWord(gun);
                float rep = gi.hud != null ? gi.hud.cueRepeatS : 0.25f;
                RaiseCue(RailHudRules.CueFor(lastView, view), rep);
                RaiseCue(RailHudRules.GimbalCue(lastGim, gim), rep);
            }
            catch (Exception e) { if (!cuesBroken) { cuesBroken = true; Plugin.Log.LogError("AIM HUD cues failed; no railgun cues for this session (logged once): " + e.Message); } }
            lastView = view; lastGim = gim;

            bool active = gi.pod.Wanting || gi.pod.p > 0.001f;
#if NXF_ARGUS
            if (!active || hudBroken || !RailHud.On || gi.hud == null || !TalosBus.VisorAllowed()) { Hide(); RestoreStock(); return; }
#else
            if (!active || hudBroken || !RailHud.On || gi.hud == null || DynamicMap.mapMaximized) { Hide(); RestoreStock(); return; }
#endif
            try { Draw(ac, st, gun, gi, view, val, gim); }
            catch (Exception e) { Fail("drawing", e); }
        }

        // ---------------------------------------------------------------- overlay
        static Color HudColour(bool warn)
        {
            try { var th = NuclearOption.UIStyleSystem.ThemeManager.Active.ColorTheme; return warn ? th.Warning : th.AllClear; }
            catch (Exception) { return warn ? new Color(1f, 0.35f, 0.2f) : Color.green; }
        }

        static Sprite MakeSprite(int size, Func<int, int, float> alpha)
        {
            var tex = new Texture2D(size, size, TextureFormat.RGBA32, false) { filterMode = FilterMode.Bilinear, wrapMode = TextureWrapMode.Clamp, hideFlags = HideFlags.DontSave };
            var px = new Color32[size * size];
            for (int y = 0; y < size; y++) for (int x = 0; x < size; x++) px[y * size + x] = new Color32(255, 255, 255, (byte)Mathf.RoundToInt(255f * Mathf.Clamp01(alpha(x, y))));
            tex.SetPixels32(px); tex.Apply(false, true);
            var s = Sprite.Create(tex, new Rect(0, 0, size, size), new Vector2(0.5f, 0.5f), 100f);
            s.hideFlags = HideFlags.DontSave;
            return s;
        }

        static void Sprites()
        {
            if (sRing != null) return;
            sRing = MakeSprite(64, (x, y) => RailHudRules.RingAlpha(x, y, 64, 3f));
            sBroken = MakeSprite(64, (x, y) => RailHudRules.BrokenRingAlpha(x, y, 64, 3f, 8));
            sCross = MakeSprite(32, (x, y) => RailHudRules.CrossAlpha(x, y, 32, 3f));
            sDot = MakeSprite(16, (x, y) => RailHudRules.DotAlpha(x, y, 16));
            sWhite = MakeSprite(4, (x, y) => 1f);
        }

        Image NewImage(string name, Sprite s, float w, float h)
        {
            var go = new GameObject(name, typeof(RectTransform));
            go.transform.SetParent(root.transform, false);
            var im = go.AddComponent<Image>();
            im.sprite = s; im.raycastTarget = false;
            ((RectTransform)go.transform).sizeDelta = new Vector2(w, h);
            return im;
        }

        Text NewText(string name, Font font, int size, TextAnchor anchor, Vector2 box)
        {
            var go = new GameObject(name, typeof(RectTransform));
            go.transform.SetParent(root.transform, false);
            var t = go.AddComponent<Text>();
            t.font = font; t.fontSize = size; t.alignment = anchor; t.raycastTarget = false; t.horizontalOverflow = HorizontalWrapMode.Overflow; t.verticalOverflow = VerticalWrapMode.Overflow;
            ((RectTransform)go.transform).sizeDelta = box;
            return t;
        }

        static Font HudFont()
        {
            try
            {
                if (indAmmoField == null) indAmmoField = AccessTools.Field(typeof(WeaponIndicator), "weaponAmmo");
                var ind = UnityEngine.Object.FindObjectOfType<WeaponIndicator>();
                if (ind != null && indAmmoField != null && indAmmoField.GetValue(ind) is Text t && t.font != null) return t.font;      // the stock weapon line's own font
            }
            catch (Exception e) { Quiet.Note("AIM HUD: stock font", e); }
            foreach (var n in new[] { "LegacyRuntime.ttf", "Arial.ttf" }) { try { var f = Resources.GetBuiltinResource<Font>(n); if (f != null) return f; } catch (Exception) { } }
            return null;
        }

        bool Build(HudCfg h)
        {
            var fh = SceneSingleton<FlightHud>.i;
            var centre = fh != null ? fh.GetHUDCenter() : null;
            if (centre == null) return false;
            if (root != null && hudCenter == centre && dashes.Length == h.gateDashes && dots.Length == h.gimbalDots) return true;
            if (root != null) Destroy(root);
            Sprites();
            hudCenter = centre;
            root = new GameObject("NukeOps_RailHud_Overlay", typeof(RectTransform));
            root.transform.SetParent(centre, false);
            root.transform.localPosition = Vector3.zero; root.transform.localRotation = Quaternion.identity; root.transform.localScale = Vector3.one;
            dashes = new Image[h.gateDashes];
            for (int i = 0; i < dashes.Length; i++) dashes[i] = NewImage("gate", sWhite, 7f, 2f);
            dots = new Image[h.gimbalDots];
            for (int i = 0; i < dots.Length; i++) dots[i] = NewImage("travel", sDot, 3f, 3f);
            ringArc = NewImage("ring_solve", sRing, 2f * h.ringPx, 2f * h.ringPx);
            ringArc.type = Image.Type.Filled; ringArc.fillMethod = Image.FillMethod.Radial360; ringArc.fillOrigin = (int)Image.Origin360.Top; ringArc.fillClockwise = true;
            ringSolid = NewImage("ring_trk", sRing, 2f * h.ringPx, 2f * h.ringPx);
            ringBroken = NewImage("ring_coast", sBroken, 2f * h.ringPx, 2f * h.ringPx);
            ringCross = NewImage("ring_lost", sCross, 1.2f * h.ringPx, 1.2f * h.ringPx);
            pipper = NewImage("pipper", sRing, 18f, 18f);
            pipperDot = NewImage("pipper_dot", sDot, 3f, 3f);
            barBack = NewImage("bar_back", sWhite, 3f, h.barPx);
            barFill = NewImage("bar_fill", sWhite, 5f, h.barPx);
            barFill.type = Image.Type.Filled; barFill.fillMethod = Image.FillMethod.Vertical; barFill.fillOrigin = (int)Image.OriginVertical.Bottom;
#if NXF_ARGUS
            var font = ArgusStyle.VisorFont();
            int statusPx = ArgusStyle.VisorSize(0.75f), barPx = ArgusStyle.VisorSize(0.7f);
#else
            var font = HudFont();
            int statusPx = 14, barPx = 13;
#endif
            status = NewText("status", font, statusPx, TextAnchor.MiddleCenter, new Vector2(320f, 20f));
            barText = NewText("bar_text", font, barPx, TextAnchor.MiddleLeft, new Vector2(120f, 18f));
            if (font == null) { status.enabled = false; barText.enabled = false; }
            return true;
        }

        void Hide() { if (root != null && root.activeSelf) root.SetActive(false); }

        void RestoreStock()
        {
            foreach (var g in faded) { try { if (g != null) g.canvasRenderer.SetAlpha(1f); } catch (Exception) { } }
            faded.Clear();
        }

        // the stock gun pipper (HUDBoresightState.projectedPosition) and its lead line faded while the rails pipper shows; alpha 1 = untouched
        void FadeStock(float alpha)
        {
            if (alpha >= 0.999f) { RestoreStock(); return; }
            var hud = SceneSingleton<CombatHUD>.i;
            if (hud == null) return;
            if (weaponStateField == null) weaponStateField = AccessTools.Field(typeof(CombatHUD), "weaponState");
            if (projField == null) projField = AccessTools.Field(typeof(HUDBoresightState), "projectedPosition");
            if (lineField == null) lineField = AccessTools.Field(typeof(HUDBoresightState), "line");
            if (weaponStateField == null || projField == null || lineField == null) return;           // a game version without them: the stock pipper stays as it is
            var ws = weaponStateField.GetValue(hud) as HUDBoresightState;
            if (ws == null) { RestoreStock(); return; }
            foreach (var f in new[] { projField, lineField })
                if (f.GetValue(ws) is Graphic gr && gr != null) { gr.canvasRenderer.SetAlpha(alpha); if (!faded.Contains(gr)) faded.Add(gr); }
        }

        static bool Project(Camera cam, Vector3 world, out Vector3 s)
        {
            s = cam.WorldToScreenPoint(world);
            bool front = s.z > 0f;
            s.z = 0f;
            return front;
        }

        static Color A(Color c, float a) { c.a = a; return c; }

        void Draw(Aircraft ac, WeaponStation st, Gun gun, GunInfo gi, TrackView view, float val, string gim)
        {
            var h = gi.hud; var pod = gi.pod;
            var camMgr = SceneSingleton<CameraStateManager>.i;
            var cam = camMgr != null ? camMgr.mainCamera : null;
            if (cam == null || !Build(h)) { Hide(); return; }
            if (!root.activeSelf) root.SetActive(true);
            root.transform.localPosition = Vector3.zero; root.transform.localRotation = Quaternion.identity;
            Color round = new Color(h.r, h.g, h.b, 1f), ok = HudColour(false), warn = HudColour(true);
            var acT = ac.transform;
            Unit tgt = RailTrackDriver.FirstTarget(ac);
            bool tracking = gi.track != null && RailTrack.On;

            // 1. gate ring: the RAIL TRACK gate round the nose (RailTrack measures the target's angle off the aircraft's forward); the final gate in a Lance's last second
            bool gateShown = false;
            if (tracking)
            {
                float gate = gi.track.gateDeg;
                if ((view == TrackView.Hold || view == TrackView.Coast) && !float.IsNaN(val)) gate = RailTrackRules.GateFor(gi.track, val);
                if (scr.Length < dashes.Length) scr = new Vector3[dashes.Length];
                bool all = true;
                Vector3 o = acT.position;
                for (int i = 0; i < dashes.Length; i++)
                {
                    RailHudRules.ConeDir(gate, 360f * i / dashes.Length, out var x, out var y, out var z);
                    all &= Project(cam, o + (acT.right * x + acT.up * y + acT.forward * z) * h.projectionM, out scr[i]);
                }
                gateShown = all;
                bool inGate = view == TrackView.Solve || view == TrackView.Trk || view == TrackView.Hold;
                var col = inGate ? round : A(ok, 0.55f);
                for (int i = 0; i < dashes.Length; i++)
                {
                    var d = dashes[i];
                    d.enabled = all;
                    if (!all) continue;
                    var a = scr[(i + dashes.Length - 1) % dashes.Length]; var b = scr[(i + 1) % dashes.Length];
                    d.transform.position = scr[i];
                    d.transform.rotation = Quaternion.Euler(0f, 0f, RailHudRules.TangentDeg(a.x, a.y, b.x, b.y));
                    d.color = col;
                }
            }
            if (!gateShown) foreach (var d in dashes) d.enabled = false;

            // 2. gimbal travel: the superellipse edge round the rails' rest line (only with the gimbal on, its driver alive and the pod out)
            bool travel = gi.gimbal != null && gi.rails != null && gi.rails.parent != null && RailGimbal.On && pod.Out && (gi.gim != null || (gi.gim = gun.GetComponent<RailGimbalDriver>()) != null) && gi.gim.enabled;
            if (travel)
            {
                pod.BasePose(gi.rails, out _, out var baseRot);
                Quaternion frame = gi.rails.parent.rotation * baseRot;
                Vector3 o = gi.muzzle != null ? gi.muzzle.position : gi.rails.position;
                var col = gim == "AIM" ? round : (gim == "LIMIT" ? warn : A(ok, 0.5f));
                bool all = true;
                if (scr.Length < dots.Length) scr = new Vector3[dots.Length];
                for (int i = 0; i < dots.Length; i++)
                {
                    RailHudRules.TravelEdge(360f * i / dots.Length, gi.gimbal, out var e, out var t);
                    RailHudRules.DirFromAngles(e, t, out var x, out var y, out var z);
                    all &= Project(cam, o + frame * new Vector3(x, y, z) * h.projectionM, out scr[i]);
                }
                for (int i = 0; i < dots.Length; i++) { dots[i].enabled = all; if (all) { dots[i].transform.position = scr[i]; dots[i].color = col; } }
            }
            else foreach (var d in dots) d.enabled = false;

            // 3. rails pipper: the round's point at the target's range along the rails now (it moves with the gimbal); the stock pipper faded meanwhile
            bool pip = false;
            if (pod.Out && gi.muzzle != null && gun.info != null && gun.info.muzzleVelocity > 1f)
            {
                Vector3 m = gi.muzzle.position, f = gi.muzzle.forward, v = ac.rb != null ? ac.rb.velocity : Vector3.zero;
                float range = tgt != null ? Vector3.Distance(tgt.transform.position, m) : h.pipperDefaultM;
                RailHudRules.PipperOffset(f.x, f.y, f.z, v.x, v.y, v.z, gun.info.muzzleVelocity, range, out var ox, out var oy, out var oz, out _);
                pip = Project(cam, m + new Vector3(ox, oy, oz), out var p);
                if (pip) { pipper.transform.position = p; pipperDot.transform.position = p; pipper.color = round; pipperDot.color = round; }
            }
            pipper.enabled = pip; pipperDot.enabled = pip;
            if (pip) FadeStock(h.stockPipperAlpha); else RestoreStock();

            // 4. target ring: SOLVE arc / TRK and HOLD solid / COAST broken / LOST cross, round the selected target
            var mode = tracking ? RailHudRules.RingFor(view) : RingMode.None;
            Vector3 tp = Vector3.zero;
            bool tVis = mode != RingMode.None && tgt != null && Project(cam, tgt.transform.position, out tp);
            ringArc.enabled = tVis && mode == RingMode.Arc; ringSolid.enabled = tVis && mode == RingMode.Solid;
            ringBroken.enabled = tVis && mode == RingMode.Broken; ringCross.enabled = tVis && mode == RingMode.Cross;
            if (tVis)
            {
                foreach (var r in new[] { ringArc, ringSolid, ringBroken, ringCross }) { r.transform.position = tp; r.color = mode == RingMode.Cross ? warn : round; }
                if (mode == RingMode.Arc) ringArc.fillAmount = float.IsNaN(val) ? 0f : Mathf.Clamp01(val);
            }

            // 5. hold bar: right of the gate ring, seconds to arrival running down from the first reading of this round
            bool bar = tracking && RailHudRules.BarShown(view);
            if (view == TrackView.Hold || view == TrackView.Coast)
            {
                if (float.IsNaN(ttg0) || float.IsNaN(lastTtg) || (!float.IsNaN(val) && val > lastTtg + 0.5f)) ttg0 = val;          // a new round: the bar starts full
                lastTtg = val;
            }
            else if (view != TrackView.Free && view != TrackView.Lost) { ttg0 = float.NaN; lastTtg = float.NaN; }
            float gx = 1.6f * h.ringPx + 70f;
            if (gateShown && dashes.Length > 0) gx = Mathf.Max(gx, (dashes[dashes.Length / 4].transform.localPosition.x) + 24f);     // beside the gate ring's right edge
            barBack.enabled = bar; barFill.enabled = bar; barText.enabled = bar && barText.font != null;
            if (bar)
            {
                var col = view == TrackView.Lost ? warn : (view == TrackView.Coast ? A(round, 0.6f) : round);
                barBack.transform.localPosition = new Vector3(gx, 0f, 0f); barBack.color = A(ok, 0.35f);
                barFill.transform.localPosition = new Vector3(gx, 0f, 0f); barFill.color = col;
                barFill.fillAmount = RailHudRules.BarFill(view, val, ttg0);
                barText.transform.localPosition = new Vector3(gx + 66f, 0f, 0f); barText.color = col; barText.text = RailHudRules.BarText(view, val);
            }

            // 6. status line below the nose (yields during missile/terrain defence so it never collides with ARGUS defensive cues)
#if NXF_ARGUS
            bool defending = TalosBus.Local != null && TalosBus.Local.Defending;
#else
            bool defending = false;
#endif
            if (status.font != null && !defending)
            {
                var ps = RailgunPod.Supply(ac);
                float frac = ps != null ? ps.GetCharge() : 1f;
                int shots = ps != null ? RailHudRules.ShotsAt(ps.GetChargeKJ(), pod.cfg.energyKj) : 99;
                float since = Time.time - refuseT;
                string refused = since >= 0f && since < h.flashS ? refuseWord : "";
                status.enabled = true;
                status.text = RailHudRules.StatusLine(h.code, st.Ammo, frac, shots, gim, pod.p, refused, RailHudRules.FlashOn(since, h.flashS));
                status.color = refused.Length > 0 || gim == "LIMIT" ? warn : round;
                status.transform.localPosition = new Vector3(0f, -(1.6f * h.ringPx + 90f), 0f);
                status.transform.localRotation = Quaternion.identity;
            }
            else if (status != null) status.enabled = false;
        }
    }
}
#endif
