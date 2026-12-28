using System;
using System.Collections.Generic;
using BepInEx.Configuration;
using Rewired;
using UnityEngine;
using UnityEngine.UI;

namespace NukeOps.NX
{
    // The ARGUS task wheel: one button. Tap = do what ARGUS suggests; hold = the wheel; release on a task to do it.
    // Bound in the game's controls menu ("Huntsmen / ARGUS wheel", so a stick button works) or the keyboard key below.
    // It never fires a weapon and never flies the aircraft. Locking a target for the pilot is single player only.
    internal sealed partial class ArgusWheel : MonoBehaviour
    {
        const string Section = "A.R.G.U.S. & T.A.L.O.S.";
        const float Radius = 172f, PlateWidth = 184f;
        static ConfigEntry<KeyCode> key, expandKey, hushKey, configKey;
        static BepInEx.BaseUnityPlugin manager;
        static System.Reflection.PropertyInfo window;
        internal static bool ConfigOpen => manager != null && window != null && (bool)window.GetValue(manager);
        internal static bool Expanded { get; private set; }

        static bool Down(ConfigEntry<KeyCode> binding) =>
            binding.Value != KeyCode.None && UnityEngine.Input.GetKeyDown(binding.Value);

        // Configuration Manager is optional. Resolve it on the first frame after plugin startup.
        void Start()
        {
            if (!BepInEx.Bootstrap.Chainloader.PluginInfos.TryGetValue("com.bepis.bepinex.configurationmanager", out var plugin)) return;
            manager = plugin.Instance;
            var property = manager?.GetType().GetProperty("DisplayingWindow");
            if (property?.PropertyType == typeof(bool) && property.CanRead && property.CanWrite) window = property;
        }
        internal static bool IsOpen { get; private set; }

        HoldTap button;
        bool wasHeld;
        string shownOffer, capturedOffer;
        TalosBus pressOwner;
        Suggestion capturedSuggestion, shownSuggestion;
        bool showingAction, cancelled;
        TalosBus shownOwner;
        float nextPreview;
        string offerKey;
        KeyCode previousBinding;
        int selected = -1;
        Vector2 pointer;
        float centredSince;
        RectTransform root, wheel;
        readonly Image[] plates = new Image[ArgusWheelRules.Count];
        readonly Text[] names = new Text[ArgusWheelRules.Count];
        Text centre, centreDetail, toast, report;
        Image toastPlate, reportPlate, needle, ringFrame, sectorArc, hubPlate;
        float builtSetting;
        bool failed;

        internal static void Start(ConfigFile config)
        {
            key = config.Bind(Section, "ARGUS Wheel Key", KeyCode.Mouse3,
                "Mouse3 is the fourth mouse button. Tap to accept, hold for the task wheel. None disables this shortcut. A stick button can be bound in the game's controls menu.");
            expandKey = config.Bind(Section, "Expanded Visor Key", KeyCode.Mouse4,
                "Hold to show extra visor layers. Release to restore your visor settings. Mouse4 is the fifth mouse button.");
            hushKey = config.Bind(Section, "Acknowledge Alarm Key", KeyCode.CapsLock,
                "Silence an acknowledgeable repeating alarm. None restores alarm acknowledgement on wheel tap.");
            configKey = config.Bind(Section, "Mod Config Key", key.Value == KeyCode.F6 ? KeyCode.None : KeyCode.F6,
                "Open BepInEx Configuration Manager in flight if installed. None disables this shortcut. Choose a different key from the wheel.");
            var host = new GameObject("NukeOps_ArgusWheel") { hideFlags = HideFlags.HideAndDontSave };
            DontDestroyOnLoad(host);
            instance = host.AddComponent<ArgusWheel>();
        }

        void OnDisable()
        {
            Expanded = false;
            Close();
            button.Reset();
            if (root != null) Destroy(root.gameObject);
            root = null;
        }

        void Close()
        {
            if (panel != null) panel.EndSettings();
            panel = null;
            menuOwner = null;
            IsOpen = false;
            selected = -1;
            if (wheel != null) wheel.gameObject.SetActive(false);
        }

        void Update()
        {
            Expanded = false;
            if (failed) return;
            try { Tick(); }
            catch (Exception e)
            {
                failed = true;
                Close();
                if (root != null) root.gameObject.SetActive(false);
                Plugin.Log.LogWarning("ARGUS wheel disabled: " + e);
            }
        }

        void Tick()
        {
            var bus = TalosBus.Local;
            var combat = SceneSingleton<CombatHUD>.i;
            if (bus == null || combat == null || !combat.isActiveAndEnabled || !bus.Flies(combat.aircraft)
                || !TalosBus.VisorAllowed())
            {
                button.Reset();
                Close();
                showingAction = wasHeld = false;
                if (root != null && root.gameObject.activeSelf) root.gameObject.SetActive(false);
                return;
            }
            var hud = SceneSingleton<FlightHud>.i;
            var parent = hud != null ? hud.GetHUDCenter() : null;
            var manager = SceneSingleton<CameraStateManager>.i;
            var camera = manager != null ? manager.mainCamera : null;
            if (parent == null || camera == null) { showingAction = false; button.Reset(); Close(); return; }
            if (root == null || root.parent != parent || builtSetting != ArgusStyle.VisorSetting) Build(parent);
            root.gameObject.SetActive(true);
            root.rotation = Quaternion.identity;
            float scale = Mathf.Clamp(camera.pixelHeight / 1080f, 0.7f, 2.5f);
            root.localScale = Vector3.one * (scale / Mathf.Max(0.001f, parent.lossyScale.x));
            root.position = new Vector3(camera.pixelRect.center.x, camera.pixelRect.center.y, 0);
            root.SetAsLastSibling();
            Vector2 half = camera.pixelRect.size / (2f * scale);

            Input(bus);
            Draw(bus, half);
        }

        void Input(TalosBus bus)
        {
            if (IsOpen && !Browsing && !button.Open) Close();
            if (button.Open && !(ArgusOptions.Wheel && ArgusOptions.Enabled)) { Close(); button.Reset(); }
            bool typing = HuntsmenRadarMap.TypingInField();
            if (typing || ConfigOpen || GameWheelUp())
            {
                button.Reset();
                Close();
                return;
            }
            if (Browsing) { Browse(bus); return; }
            if (!button.Open && configKey.Value != key.Value && Down(configKey) && manager != null && window != null)
            {
                button.Reset();
                window.SetValue(manager, true);
                return;
            }
            if (!ArgusOptions.Enabled) { button.Reset(); return; }
            if (Down(hushKey) && ArgusAudio.Hush()) bus.Hushed();
            Expanded = expandKey.Value != KeyCode.None && UnityEngine.Input.GetKey(expandKey.Value);
            float now = Time.unscaledTime;
            bool held = ArgusOptions.Wheel && (ArgusDasInput.Held(ArgusDasInput.Control.Wheel)
                || (key.Value != KeyCode.None && UnityEngine.Input.GetKey(key.Value)));
            if (held && (!wasHeld || pressOwner != bus))
            {
                capturedOffer = shownOffer;
                capturedSuggestion = shownSuggestion;
                cancelled = !showingAction || shownOwner != bus;
                pressOwner = bus;
            }
            if (wasHeld && (shownOffer != capturedOffer || shownSuggestion != capturedSuggestion || !showingAction)) cancelled = true;
            wasHeld = held;
            float hold = Mathf.Clamp(PlayerSettings.pressDelay, 0.15f, 0.4f);
            switch (button.Update(held, now, hold))
            {
                case WheelEvent.Tap:
                    if (cancelled || bus.Defending || !TalosBus.VisorOn) break;
                    if (capturedOffer == "HUSH ALARM" && hushKey.Value == KeyCode.None && ArgusAudio.Hush()) bus.Hushed();
                    else if (pressOwner != bus || capturedOffer == "HUSH ALARM") break;
                    else if (capturedSuggestion == bus.Suggested()) bus.Accept();
                    break;
                case WheelEvent.Open:
                    IsOpen = true;
                    selected = -1;
                    pointer = Vector2.zero;
                    centredSince = now;
                    ArgusAudio.Click(Tone.WheelOpen);
                    break;
                case WheelEvent.Release:
                    int choice = selected;
                    Close();
                    if (choice >= 0) bus.Do(ArgusWheelRules.Tasks[choice]);
                    else bus.MenuMessage("NOTHING CHOSEN", true);
                    break;
            }
            if (button.Open) Point(now);
            else
            {
                if (ArgusDasInput.Pressed(ArgusDasInput.Control.LockThreat)) bus.Do(WheelItem.LockThreat);
                if (ArgusDasInput.Pressed(ArgusDasInput.Control.Focus)) bus.Do(WheelItem.Focus);
                if (ArgusDasInput.Pressed(ArgusDasInput.Control.Visor)) bus.Do(WheelItem.Visor);
            }
        }

        static bool GameWheelUp() => !IsOpen && SceneSingleton<RadialMenuMain>.i != null && RadialMenuMain.IsInUse();

        // Pointing follows the game's radial-menu setting: stick axes, mouse movement, or four buttons.
        void Point(float now)
        {
            var player = GameManager.playerInput;
            if (!ReInput.isReady || player == null) return;
            int before = selected;
            if (PlayerSettings.radialControl >= 2)
            {
                if (player.GetButtonDown("Radial Menu Horizontal")) selected = ArgusWheelRules.Step(selected, 1, SectorCount);
                if (player.GetNegativeButtonDown("Radial Menu Horizontal")) selected = ArgusWheelRules.Step(selected, -1, SectorCount);
                if (player.GetButtonDown("Radial Menu Vertical")) selected = 0;
                if (player.GetNegativeButtonDown("Radial Menu Vertical")) selected = Browsing ? -1 : SectorCount / 2;
            }
            else
            {
                var stick = PlayerSettings.radialControl == 0
                    ? new Vector2(player.GetAxis("Radial Menu Horizontal"), -player.GetAxis("Radial Menu Vertical"))
                    : Vector2.zero;
                if (stick.sqrMagnitude > 0.1f)
                {
                    selected = ArgusWheelRules.Sector(stick.x, stick.y, 0.3f, SectorCount);
                    pointer = Vector2.zero;
                    centredSince = now;
                }
                else if (Browsing && PlayerSettings.radialControl == 0)
                {
                    if (ArgusWheelRules.Dropped(now, centredSince)) selected = -1;
                }
                else
                {
                    var move = new Vector2(player.GetAxis("Pan View"), -player.GetAxis("Tilt View"));
                    if (move.sqrMagnitude > 1e-4f)
                    {
                        pointer = Vector2.ClampMagnitude(pointer + move * 0.5f, 1.5f); // move back to the middle to cancel
                        selected = ArgusWheelRules.Sector(pointer.x, pointer.y, 0.45f, SectorCount);
                        centredSince = now;
                    }
                    else if (PlayerSettings.radialControl == 0 && pointer == Vector2.zero && ArgusWheelRules.Dropped(now, centredSince))
                        selected = -1;                                                   // stick left centred: cancel
                }
            }
            if (selected != before && selected >= 0) ArgusAudio.Click(Tone.WheelMove);
        }

        void Draw(TalosBus bus, Vector2 half)
        {
            float now = Time.unscaledTime;
            var normal = ArgusStyle.Normal;
            var scrim = new Color(0f, 0.03f, 0.025f, Browsing ? .82f : .34f);
            wheel.gameObject.SetActive(IsOpen && panel == null);
            help.enabled = helpPlate.enabled = Browsing;
            if (IsOpen && panel == null)
            {
                if (Browsing) help.text = PlayerSettings.radialControl >= 2
                    ? "Left/right   Browse     Down   Clear     Radial Menu   Select"
                    : "Hold Radial Menu, point and release    /    Rest in the middle to cancel";
                ringFrame.color = new Color(normal.r, normal.g, normal.b, 0.55f);
                hubPlate.color = new Color(0f, 0.03f, 0.025f, Browsing ? .92f : .52f);
                if (drawnCount != SectorCount) Arrange(SectorCount);
                for (int i = 0; i < drawnCount; i++)
                {
                    names[i].text = Label(bus, i);
                    bool can = Reason(bus, i) == null, on = i == selected;
                    var accent = can ? normal : ArgusStyle.Caution;
                    plates[i].color = on ? (Browsing ? accent : new Color(accent.r, accent.g, accent.b, 0.22f)) : scrim;
                    names[i].color = on ? (Browsing ? Color.black : accent) : can ? new Color(normal.r, normal.g, normal.b, 0.86f) : new Color(normal.r, normal.g, normal.b, Browsing ? .58f : .32f);
                }
                if (selected >= 0)
                {
                    string why = Reason(bus, selected);
                    var accent = why == null ? normal : ArgusStyle.Caution;
                    centre.text = Label(bus, selected);
                    centreDetail.text = why ?? Detail(bus, selected);
                    centre.color = accent;
                    float sectorDeg = selected * 360f / SectorCount;
                    float angle = sectorDeg * Mathf.Deg2Rad;
                    var tip = new Vector2(Mathf.Sin(angle), Mathf.Cos(angle));
                    needle.enabled = true;
                    needle.rectTransform.anchoredPosition = tip * 108f;
                    needle.rectTransform.localRotation = Quaternion.Euler(0f, 0f, -sectorDeg);
                    needle.color = accent;
                    sectorArc.enabled = true;
                    // Radial360 clockwise from top (+Y): offset by half a sector so the wedge straddles the item.
                    sectorArc.rectTransform.localRotation = Quaternion.Euler(0f, 0f, -(sectorDeg - 180f / SectorCount));
                    sectorArc.color = accent;
                }
                else
                {
                    var suggestion = bus.Suggested();
                    centre.text = "TAP";
                    centreDetail.text = hushKey.Value == KeyCode.None && ArgusAudio.Nagging ? "HUSH ALARM" : Offer(bus, suggestion);
                    if (Browsing)
                    {
                        centre.text = PageTitle();
                        centreDetail.text = waitCentre ? "CENTRE STICK" : "CHOOSE ACTION";
                    }
                    centre.color = normal;
                    needle.enabled = false;
                    sectorArc.enabled = false;
                }
                centreDetail.color = new Color(centre.color.r, centre.color.g, centre.color.b, 0.85f);
            }
            bool defending = bus.Defending;
            // The answer to the pilot's own order shows in a missile fight too, unless the "defeated" note has the place.
            bool said = !IsOpen && !ConfigOpen && now < bus.ToastUntil && (!defending || (bus.ToastAnswers && now >= bus.NoteUntil));
            bool available = !said && !IsOpen && !defending && !ConfigOpen && ArgusOptions.Enabled
                && ArgusOptions.Wheel && TalosBus.VisorOn && bus.State.Mode != ArgusMode.Standby
                && now >= bus.ReportUntil && !HuntsmenRadarMap.TypingInField() && !GameWheelUp();
            shownOffer = available && hushKey.Value == KeyCode.None && ArgusAudio.Nagging ? "HUSH ALARM" : null;
            if (!available || shownOffer != null) { shownSuggestion = Suggestion.None; nextPreview = 0; }
            else if (now >= nextPreview || shownOwner != bus)
            {
                shownSuggestion = bus.Suggested();
                nextPreview = now + .1f;
            }
            shownOwner = bus;
            showingAction = shownOffer != null || shownSuggestion != Suggestion.None;
            if (offerKey == null || previousBinding != key.Value)
            {
                previousBinding = key.Value;
                offerKey = key.Value == KeyCode.None ? "TAP" :
                    key.Value >= KeyCode.Mouse0 && key.Value <= KeyCode.Mouse6 ? "M" + ((int)key.Value - (int)KeyCode.Mouse0 + 1) : key.Value.ToString().ToUpperInvariant();
            }
            bool offer = showingAction;
            toast.enabled = toastPlate.enabled = said || offer;
            if (said || offer)
            {
                toast.text = offer ? "[" + offerKey + "]  " + (shownOffer ?? Offer(bus, shownSuggestion)) : bus.ToastText;
                toast.color = !offer && bus.ToastRefused ? ArgusStyle.Caution : normal;
                var at = new Vector2(0f, -0.235f * half.y);
                toast.rectTransform.anchoredPosition = toastPlate.rectTransform.anchoredPosition = at;
                toastPlate.color = scrim;
                toastPlate.rectTransform.sizeDelta = new Vector2(toast.preferredWidth + 20f, toast.fontSize * 1.45f);
            }
            bool status = !said && !IsOpen && !defending && now < bus.ReportUntil;
            report.enabled = reportPlate.enabled = status;
            if (status)
            {
                report.text = bus.ReportText;
                report.color = normal;
                var at = new Vector2(-0.45f * half.x, 0f);
                report.rectTransform.anchoredPosition = reportPlate.rectTransform.anchoredPosition = at;
                reportPlate.color = new Color(0f, 0.03f, 0.025f, 0.48f);
                reportPlate.rectTransform.sizeDelta = new Vector2(report.preferredWidth + 24f, report.preferredHeight + 14f);
            }
        }

        // "BEST WEAPON: LONGSPEAR": what a tap would do, by name.
        static string Offer(TalosBus bus, Suggestion suggestion)
        {
            string what = suggestion == Suggestion.BestWeapon ? bus.Preview(WheelItem.BestWeapon)
                : suggestion == Suggestion.LockThreat ? bus.Preview(WheelItem.LockThreat) : null;
            return ArgusWheelRules.Word(suggestion) + (what != null ? ": " + what : "");
        }

        static RectTransform Node(Transform parent, string name, float w, float h)
        {
            var rect = (RectTransform)new GameObject(name, typeof(RectTransform)).transform;
            rect.SetParent(parent, false);
            rect.sizeDelta = new Vector2(w, h);
            return rect;
        }

        static Image Plate(Transform parent, string name, float w, float h, Color color, Sprite sprite = null, bool sliced = false)
        {
            var image = Node(parent, name, w, h).gameObject.AddComponent<Image>();
            image.raycastTarget = false;
            image.color = color;
            if (sprite != null)
            {
                image.sprite = sprite;
                if (sliced) image.type = Image.Type.Sliced;
            }
            return image;
        }

        static Text Line(Transform parent, string name, Font font, int size, float width)
        {
            var text = Node(parent, name, width, size * 1.3f).gameObject.AddComponent<Text>();
            ArgusTypography.Apply(text, font, size, TextAnchor.MiddleCenter, false, 16);
            return text;
        }

        int drawnCount;
        void Arrange(int count)
        {
            drawnCount = count;
            ringFrame.sprite = Tasks ? ArgusSprites.TaskRing : ArgusSprites.WheelRing;
            sectorArc.fillAmount = 1f / count;
            for (int i = 0; i < plates.Length; i++)
            {
                plates[i].gameObject.SetActive(i < count);
                if (i >= count) continue;
                float angle = i * 360f / count * Mathf.Deg2Rad;
                plates[i].rectTransform.anchoredPosition =
                    new Vector2(Mathf.Sin(angle) * (Radius + 62f), Mathf.Cos(angle) * Radius);
            }
        }

        void Build(Transform parent)
        {
            if (root != null) Destroy(root.gameObject);
            var font = ArgusStyle.VisorFont();
            int size = Mathf.Clamp(ArgusStyle.VisorSize(), 21, 25);
            builtSetting = ArgusStyle.VisorSetting;
            root = Node(parent, "ARGUSWheel", 0, 0);
            wheel = Node(root, "Wheel", 0, 0);
            var dark = new Color(0f, 0.03f, 0.025f, 0.34f);
            var pill = ArgusSprites.ChamferPill;
            // Concentric HMDS radial ring + sweeping active-sector wedge behind the labels.
            ringFrame = Plate(wheel, "RingFrame", 412f, 412f, ArgusStyle.Normal, ArgusSprites.WheelRing);
            sectorArc = Plate(wheel, "SectorArc", 412f, 412f, ArgusStyle.Normal, ArgusSprites.WheelArc);
            sectorArc.type = Image.Type.Filled;
            sectorArc.fillMethod = Image.FillMethod.Radial360;
            sectorArc.fillOrigin = (int)Image.Origin360.Top;
            sectorArc.fillClockwise = true;
            drawnCount = 0;
            sectorArc.enabled = false;
            float plateHeight = size * 1.65f;
            for (int i = 0; i < ArgusWheelRules.Count; i++)
            {
                plates[i] = Plate(wheel, "Plate" + i, PlateWidth, plateHeight, dark, pill, true);
                names[i] = Line(plates[i].transform, "Name", font, size, PlateWidth);
            }
            hubPlate = Plate(wheel, "Centre", 240f, plateHeight * 2.0f, dark, pill, true);
            centre = Line(wheel, "CentreName", font, size, 232f);
            centre.rectTransform.anchoredPosition = new Vector2(0f, size * 0.65f);
            centreDetail = Line(wheel, "CentreDetail", font, Mathf.RoundToInt(size * 0.82f), 232f);
            centreDetail.rectTransform.anchoredPosition = new Vector2(0f, -size * 0.65f);
            needle = Plate(wheel, "Needle", 18f, 18f, ArgusStyle.Normal, ArgusSprites.Chevron);
            helpPlate = Plate(wheel, "MenuHelp", 680, 40, new Color(0f,.03f,.025f,.88f), pill, true);
            help = Line(wheel, "Controls", font, 21, 670);
            help.rectTransform.anchoredPosition = helpPlate.rectTransform.anchoredPosition = new Vector2(0, -255);
            toastPlate = Plate(root, "ToastPlate", 0, 0, dark, pill, true);
            toast = Line(root, "Toast", font, size, 500f);
            reportPlate = Plate(root, "ReportPlate", 0, 0, dark, pill, true);
            report = Line(root, "Report", font, size, 420f);
            wheel.gameObject.SetActive(false);
            toast.enabled = toastPlate.enabled = report.enabled = reportPlate.enabled = false;
        }
    }

    // The tasks behind the wheel. Targets come only from the faction's tracks and the warnings (as the rest of ARGUS).
    public sealed partial class TalosBus
    {
        internal string ToastText { get; private set; }
        internal float ToastUntil { get; private set; }
        internal bool ToastRefused { get; private set; }
        internal bool ToastAnswers { get; private set; }        // it answers the pilot's own order (not a remark)
        internal float NoteUntil { get; set; }                  // the visor's note line is in the toast's place until then (ArgusHmd.DrawNote)
        internal string ReportText { get; private set; }
        internal float ReportUntil { get; private set; }
        bool homeRequested, focusRequest;

        internal bool Flies(Aircraft ac) => ac != null && ac == aircraft;

        void ClearTasks()
        {
            homeRequested = focusRequest = false;
            asked = null;
            ToastUntil = ReportUntil = 0f;
        }

        static bool Multiplayer => GameManager.gameState == GameState.Multiplayer;
        static bool Alive(Unit unit) => unit != null && !unit.disabled;
        static string Code(Unit unit) => unit.definition != null ? unit.definition.code : unit.unitName;

        List<Unit> Locks => aircraft != null ? aircraft.weaponManager?.GetTargetList() : null;
        Unit PrimaryLock { get { var locks = Locks; return locks != null && locks.Count > 0 ? locks[0] : null; } }

        string Named(Unit unit) =>
            TryTrack(unit, out var position, out _)
                ? Code(unit) + " " + ArgusStyle.Distance((position - aircraft.GlobalPosition().AsVector3()).magnitude)
                : Code(unit);

        /// <summary>The radar on the pilot that could be locked now: the isolated emitter, else one tracking or guiding.</summary>
        Unit LockableThreat()
        {
            var talos = Talos;
            bool isolated = talos.Isolation && talos.Isolated.Unit != null;
            var threat = isolated ? talos.Isolated : talos.Emitter;
            if (!Alive(threat.Unit) || !threat.Observed || (!isolated && threat.Stage < ThreatStage.Track)) return null;
            var locks = Locks;
            return locks == null || locks.Contains(threat.Unit) ? null : threat.Unit;
        }

        internal Suggestion Suggested()
        {
            if (State.Mode == ArgusMode.Standby) return Suggestion.None;
            return ArgusWheelRules.Suggest(!Multiplayer && LockableThreat() != null && FiringAndShootable(LockableThreat()),
                State.WeaponMismatch && PrimaryLock != null);
        }

        internal void Accept()
        {
            switch (Suggested())
            {
                case Suggestion.LockThreat: Do(WheelItem.LockThreat); break;
                case Suggestion.BestWeapon: Do(WheelItem.BestWeapon); break;
                default:
                    Said("NOTHING SUGGESTED", true);
                    break;
            }
        }

        /// <summary>Why a task cannot be done now, or null when it can.</summary>
        internal string TaskName(WheelItem item)
        {
            if (item == WheelItem.Home && homeRequested) return "END ROUTE";
            if (item == WheelItem.Status && wasDamaged) return "DAMAGE REPORT";
            if (item == WheelItem.Status && Arrival) return "ARRIVAL STATUS";
            return ArgusWheelRules.Names[(int)item];
        }

        internal string Unavailable(WheelItem item)
        {
            if (State.Mode == ArgusMode.Standby && item != WheelItem.ContactMode && item != WheelItem.Status && item != WheelItem.ClearLocks)
                return "ARGUS IS OFF";
            switch (item)
            {
                case WheelItem.LockThreat:
                    return Multiplayer ? "SINGLE PLAYER ONLY" : LockableThreat() == null ? "NO RADAR ON YOU" : null;
                case WheelItem.ContactMode: return TalosIsolation.CanCycle ? null : "HUD UNAVAILABLE";
                case WheelItem.BestWeapon: return PrimaryLock == null ? "LOCK A TARGET FIRST" : null;
                case WheelItem.Home: return !homeRequested && !hadNav ? "NO RECOVERY FIELD" : State.RtbActive && !homeRequested ? "ROUTE ALREADY SHOWN" : null;
                case WheelItem.ClearLocks: return PrimaryLock == null ? "NO LOCKS" : null;
                case WheelItem.Focus: return !TalosBus.VisorOn ? "VISOR IS HIDDEN" : !Talos.Isolation && Talos.Emitter.Unit == null ? "NO RADAR FOUND" : null;
                default: return null;
            }
        }

        /// <summary>What the highlighted task would do, under its name in the middle of the wheel.</summary>
        internal string Preview(WheelItem item)
        {
            switch (item)
            {
                case WheelItem.LockThreat: var threat = LockableThreat(); return threat != null ? Code(threat) : null;
                case WheelItem.ContactMode: return TalosIsolation.ViewPreview;
                case WheelItem.BestWeapon: return State.RecommendedWeapon;    // it picks for the lock
                case WheelItem.Home: return homeRequested ? "HIDE ROUTE" : "SHOW ROUTE";
                case WheelItem.Visor: return VisorOn ? "HIDE THE VISOR" : "SHOW THE VISOR";
                case WheelItem.Focus: return Talos.Isolation ? "TURN OFF" : Alive(Talos.Emitter.Unit) ? Named(Talos.Emitter.Unit) : null;
                default: return null;
            }
        }

        internal void Do(WheelItem item)
        {
            string why = Unavailable(item);
            if (why != null) { Said(why, true, Tone.Unable); return; }
            var hud = SceneSingleton<CombatHUD>.i;
            switch (item)
            {
                case WheelItem.LockThreat:
                    var threat = LockableThreat();
                    if (Lock(threat)) Said("LOCKED " + Named(threat), false, Tone.Locked);
                    else Said("NOT ON YOUR HUD", true, Tone.Unable);
                    break;
                case WheelItem.ContactMode: Said(TalosIsolation.CycleView(), false); break;
                case WheelItem.BestWeapon: BestWeapon(); break;
                case WheelItem.Home:
                    if (!homeRequested && !hadNav) { Said("NO RECOVERY FIELD", true, Tone.Unable); break; }
                    homeRequested = !homeRequested;
                    Said(homeRequested ? "ROUTE HOME ON" : "ROUTE HOME OFF", false, homeRequested ? Tone.RouteOn : Tone.RouteOff);
                    break;
                case WheelItem.Status: Report(); break;
                case WheelItem.Visor:
                    SwitchVisor(!VisorOn);
                    Said(VisorOn ? "VISOR ON" : "VISOR HIDDEN - DEFENCES STILL WORK", false, VisorOn ? Tone.VisorFull : (Tone?)null);
                    break;
                case WheelItem.ClearLocks:
                    hud.DeselectAll(true);
                    Said("LOCKS CLEARED", false, Tone.Cleared);
                    break;
                case WheelItem.Focus:
                    Said(Talos.Isolation ? "HIGHLIGHT OFF" : "HIGHLIGHTING " + Named(Talos.Emitter.Unit), false, Talos.Isolation ? Tone.FocusOff : Tone.FocusOn);
                    focusRequest = true;
                    break;
            }
        }

        internal void Hushed() => Said("ALARM HUSHED", false);

        // The click always; a task from the wheel also answers aloud ("Unable" when it cannot be done).
        void Said(string text, bool refused, Tone? reply = null)
        {
            ToastText = text;
            ToastRefused = refused;
            ToastAnswers = true;
            ToastUntil = Time.unscaledTime + 2.2f;
            ArgusAudio.Click(refused ? Tone.Deny : Tone.Accept);
            if (reply.HasValue) ArgusAudio.Reply(reply.Value);
        }

        // The game's own selection, so its target filters and multiplayer rules stay in charge.
        bool Lock(Unit unit)
        {
            var selector = SceneSingleton<TargetListSelector>.i;
            var weapons = aircraft.weaponManager;
            if (!Alive(unit) || weapons == null || selector == null || selector.CheckExclusions(unit)) return false;
            TalosIsolation.QuickDesignate(aircraft, unit);
            return weapons.GetTargetList().Contains(unit);
        }

        void BestWeapon()
        {
            var target = PrimaryLock;
            var weapons = aircraft.weaponManager;
            if (weapons == null || !Alive(target) || !TryTrack(target, out var position, out _)) { Said("NO TARGET", true, Tone.Unable); return; }
            float distance = (position - aircraft.GlobalPosition().AsVector3()).magnitude;
            var store = FindStore(target, distance);
            if (store == null) { Said("NOTHING LOADED FITS", true, Tone.Unable); return; }
            CacheStore(store);
            string label = storeLabels[store.Number];
            string far = WeaponPriority(store, target, distance) <= 1 ? " - OUT OF RANGE" : "";
            var now = weapons.currentWeaponStation;
            // The same missile on another station is the same weapon: switching rails would look like nothing happened.
            if (now == store || (now != null && now.WeaponInfo == store.WeaponInfo && now.Ammo > 0)) { Said("ALREADY ON " + label + far, false, Tone.Selected); return; }
            asked = store;
            askedLabel = label + far;
            askedUntil = Time.unscaledTime + (Multiplayer ? 1.5f : 0.7f);
            aircraft.SetActiveStation((byte)store.Number);
            CheckStation();
        }

        // The game changes station by a network message, even alone, so SELECTED is only said once the station really is the one
        // asked for. When it is not, the pilot is told what is still selected, and the game's weapon display is left alone.
        WeaponStation asked;
        string askedLabel;
        float askedUntil;

        void CheckStation()
        {
            if (asked == null) return;
            var now = aircraft.weaponManager != null ? aircraft.weaponManager.currentWeaponStation : null;
            if (now == asked)
            {
                var hud = SceneSingleton<CombatHUD>.i;
                if (hud != null) hud.ShowWeaponStation(asked);
                Said("SELECTED " + askedLabel, false, Tone.Selected);
            }
            else if (Time.unscaledTime < askedUntil) return;
            else
            {
                string still = "NOTHING";
                if (now?.WeaponInfo != null) { CacheStore(now); still = storeLabels[now.Number]; }
                Plugin.Log.LogWarning($"ARGUS best weapon: asked for station {asked.Number} ({askedLabel}), the game stayed on {(now != null ? now.Number.ToString() : "none")} ({still})");
                Said("DID NOT SWITCH - STILL " + still, true, Tone.Unable);
            }
            asked = null;
        }

        readonly string[] reportStores = new string[8];
        readonly int[] reportRounds = new int[8];

        void Report()
        {
            float kg = 0, capacity = 0;
            var tanks = aircraft.GetFuelTanks();
            for (int i = 0; tanks != null && i < tanks.Count; i++)
                if (tanks[i] != null) { kg += tanks[i].GetLevel(); capacity += tanks[i].GetCapacity(); }
            int count = 0;
            var stations = aircraft.weaponStations;
            for (int i = 0; stations != null && i < stations.Count; i++)
            {
                var info = stations[i]?.WeaponInfo;
                if (info == null || stations[i].Ammo <= 0 || info.cargo || info.troops || info.energy) continue;
                string label = Match(info)?.label ?? (info.shortName ?? info.weaponName ?? "STORE").ToUpperInvariant();
                int at = Array.IndexOf(reportStores, label, 0, count);
                if (at < 0)
                {
                    if (count >= reportStores.Length) continue;
                    at = count++;
                    reportStores[at] = label;
                    reportRounds[at] = 0;
                }
                reportRounds[at] += stations[i].Ammo;
            }
            var damaged = ArgusRules.DamageBanner(engineFailed, wingCritical);
            if (damaged != null) damaged = damaged.Replace(" - RTB", "");
            int lost = 0;
            for (uint bits = lostParts; bits != 0; bits &= bits - 1) lost++;
            string hades = Talos.Hades == TalosHadesStatus.Off ? "LASER OFF" : Talos.Hades == TalosHadesStatus.LowCap ? ArgusRules.HadesLowCap : "LASER ON";
            ReportText = ArgusWheelRules.Status(kg, capacity, kg <= Reserve && capacity > 0, damaged, lost,
                reportStores, reportRounds, count, State.Mode == ArgusMode.Standby ? null : hades);
            if (State.Mode != ArgusMode.Standby) ReportText += FlightSummary();
            ReportUntil = Time.unscaledTime + 6f;
            ArgusAudio.Click(Tone.Accept);
            ArgusAudio.Status(this);
        }

        // "Take me home": the low-fuel route, asked for.
        void Home(ref ArgusState state)
        {
            if (!homeRequested || state.RtbActive || state.Mode == ArgusMode.Standby) return;
            state.RtbActive = true;
            state.RtbReason = "HOME";
            ArgusRules.Banner(ref state, ArgusRules.Argus + "HOME", ArgusSeverity.Info);
        }
    }
}
