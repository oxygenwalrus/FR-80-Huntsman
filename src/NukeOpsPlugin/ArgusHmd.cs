using TMPro;
using System;
using UnityEngine;
using UnityEngine.UI;

namespace NukeOps.NX
{
    // ARGUS / TALOS cues on the helmet display. They follow the game's own HUD look (ArgusStyle, visor family):
    // the game's HUD font at the player's HMD text size, the active colour theme, the game's distance format, and
    // places that keep clear of the game's own HMD items (1080-high root):
    //   the game's speed / altitude boxes and its horizon / heading box come from the player's HMD settings
    //   (HeadMountedDisplay: boxes at (-+side*cos a, side*sin a) = (-+247, 247) by default, horizon at hmdTopHeight 300,
    //   heading box 50 above it). ARGUS's top items stay under GameTop(), the lowest edge of those.
    //   Missile warning text near +150, target info at the left (x -524, y 105..150), weapon / power panel top right,
    //   threat list and map bottom left. Below the centre ARGUS stays above -0.40 of the half height (the coaming).
    [DefaultExecutionOrder(30000)]
    internal sealed partial class ArgusHmd : MonoBehaviour
    {
        // Cockpit-side colours other files still read (the MFD palette; the visor itself draws in ArgusStyle's theme colours).
        internal static readonly Color Cyan = ArgusStyle.ArgusMark;
        internal static readonly Color Amber = ArgusStyle.MfdAmber;
        internal static readonly Color Red = ArgusStyle.MfdRed;
        internal static readonly Color Green = ArgusStyle.MfdGreen;

        // Layout fractions of the half screen and offsets under the game's top items (tests read these).
        internal const float PillY = -0.30f, SecondLineY = -0.37f, NotchBottom = -0.25f, NotchSide = 0.38f;
        internal const float EdgeX = 0.77f, EdgeYDown = 0.33f, CentreFloor = -0.18f, CentreColumn = 160f;
        // Hades roll gate (E1): a scale fixed to the glass round the centre; visor units.
        internal const float GateRadius = 150f, GateScale = 75f, GateMostWidth = 120f, GateTextY = 52f, GateHold = 1.2f;
        // Below GameTop(): RTB caret (its reason line ends above the game's missile-warning text near +150), chevron ellipse top,
        // notch gate (its top under the game's target info, y 105..150).
        internal const float RtbUnder = 8f, EdgeUnder = 35f, NotchUnder = 158f;

        /// <summary>The lowest edge of the game's own top HMD items in root units: its side boxes (40 high) and horizon (30 high).</summary>
        internal static float GameTop()
        {
            float side = PlayerSettings.hmdSideDist * Mathf.Sin(PlayerSettings.hmdSideAngle * Mathf.Deg2Rad);
            return Mathf.Min(side - 20f, PlayerSettings.hmdTopHeight - 15f);
        }

        /// <summary>The game's side boxes: x of the altitude box (speed at -x) and its centre height.</summary>
        internal static Vector2 GameSideBox() => new Vector2(
            PlayerSettings.hmdSideDist * Mathf.Cos(PlayerSettings.hmdSideAngle * Mathf.Deg2Rad),
            PlayerSettings.hmdSideDist * Mathf.Sin(PlayerSettings.hmdSideAngle * Mathf.Deg2Rad));

        ArgusWheelRules.Contacts filter;
        static readonly string[] courses = MakeCourses("RTB "), notches = MakeCourses("NOTCH "), engaging = MakeSeconds(ArgusRules.HadesEngaging + "  ");
        static readonly string[] rollsLeft = MakeDegrees("ROLL LEFT  "), rollsRight = MakeDegrees("ROLL RIGHT  ");
        float gateWidth;          // the last roll window shown, signed; the green gate keeps it
        RectTransform root, defenceGroup;
        Cue defensive, noteCue, notchCue, trackCue, rollCue;
        readonly Vector3[] gates = new Vector3[ArgusGuides.TrackGates];
        readonly float[] gateHeadings = new float[ArgusGuides.TrackGates], gateBanks = new float[ArgusGuides.TrackGates];
        bool wasMasked;
        float unmaskedUntil, builtSetting, top;
        readonly Cue[] cues = new Cue[5];       // the limit's three, and the suggestion and "1 AWAY" never crowded out
        Vector2 mid, half;
        float scale;
        int used;

        sealed class Cue
        {
            internal readonly RectTransform Node;
            internal readonly TextMeshProUGUI Label, Detail, Value;
            internal readonly Image[] Lines;
            readonly float labelY;
            bool paired;
            int count;

            internal Cue(Transform root, TextMeshProUGUI font, int size, int lineCount)
            {
                Node = Rect(root, "Cue", 0, 0);
                Lines = new Image[lineCount];
                for (int i = 0; i < lineCount; i++)
                {
                    var image = Rect(Node, "Stroke", 1, 1).gameObject.AddComponent<Image>();
                    image.raycastTarget = false;
                    ArgusHmdLook.Stroke(image);
                    Lines[i] = image;
                }
                labelY = -(13f + 0.6f * size);
                Label = TextLine(Node, font, "Label", size, new Vector2(0, labelY));
                Detail = TextLine(Node, font, "Detail", Mathf.RoundToInt(size * 0.85f), new Vector2(0, labelY - 1.15f * size));
                Value = TextLine(Node, font, "Value", size, new Vector2(0, labelY));
                Pair(false);
            }

            internal float LabelY => labelY;

            // "SAM | 24km": label and value meet at the symbol's centre line, like the game's "[ARH] 12km" notch label.
            void Pair(bool on)
            {
                paired = on;
                Place(Label, on ? new Vector2(1f, 0.5f) : new Vector2(0.5f, 0.5f), on ? -4f : 0f, on ? TextAlignmentOptions.Right : TextAlignmentOptions.Center);
                Place(Value, new Vector2(0f, 0.5f), 4f, TextAlignmentOptions.Left);
            }

            void Place(TextMeshProUGUI text, Vector2 pivot, float x, TextAlignmentOptions alignment)
            {
                var rect = text.rectTransform;
                rect.pivot = pivot;
                rect.anchoredPosition = new Vector2(x, labelY);
                text.alignment = alignment;
            }

            internal void Begin(Vector2 point, Color color, string text = null, string detail = null, string value = null)
            {
                Node.gameObject.SetActive(true);
                Node.anchoredPosition = point;
                Label.color = Detail.color = Value.color = color;
                bool pair = value != null && text != null;
                if (pair != paired) Pair(pair);
                Label.text = text;
                Detail.text = detail;
                Value.text = value;
                count = 0;
            }

            internal void Line(Vector2 a, Vector2 b, Color color, float width = 2f)
            {
                if (count >= Lines.Length) return;          // a full cue drops the extra line; it never stops the visor
                var image = Lines[count++];
                var delta = b - a;
                var rect = image.rectTransform;
                rect.anchoredPosition = (a + b) * 0.5f;
                rect.sizeDelta = new Vector2(delta.magnitude, width);
                rect.localRotation = Quaternion.Euler(0, 0, Mathf.Atan2(delta.y, delta.x) * Mathf.Rad2Deg);
                image.sprite = ArgusSprites.SoftLine;
                image.type = Image.Type.Simple;
                image.color = color;
                image.enabled = true;
            }

            internal void Glyph(Sprite sprite, Vector2 at, Vector2 size, float angleDeg, Color color,
                bool sliced = false, bool radial = false, float fill = 1f)
            {
                if (count >= Lines.Length) return;
                var image = Lines[count++];
                var rect = image.rectTransform;
                rect.anchoredPosition = at;
                rect.sizeDelta = size;
                rect.localRotation = Quaternion.Euler(0, 0, angleDeg);
                image.sprite = sprite;
                if (radial)
                {
                    image.type = Image.Type.Filled;
                    image.fillMethod = Image.FillMethod.Radial360;
                    image.fillOrigin = (int)Image.Origin360.Top;
                    image.fillClockwise = true;
                    image.fillAmount = Mathf.Clamp01(fill);
                }
                else image.type = sliced ? Image.Type.Sliced : Image.Type.Simple;
                image.color = color;
                image.enabled = true;
            }

            internal void End()
            {
                for (int i = count; i < Lines.Length; i++) Lines[i].enabled = false;
            }

            internal void Hide() { if (Node.gameObject.activeSelf) Node.gameObject.SetActive(false); }
        }

        internal static void StartOverlay()
        {
            var host = new GameObject("NukeOps_ArgusHmd") { hideFlags = HideFlags.HideAndDontSave };
            DontDestroyOnLoad(host);
            host.AddComponent<ArgusHmd>();
        }

        static RectTransform Rect(Transform parent, string name, float w, float h)
        {
            var rect = (RectTransform)new GameObject(name, typeof(RectTransform)).transform;
            rect.SetParent(parent, false);
            rect.gameObject.layer = parent.gameObject.layer;
            rect.sizeDelta = new Vector2(w, h);
            return rect;
        }

        static TextMeshProUGUI TextLine(Transform parent, TextMeshProUGUI font, string name, int size, Vector2 position)
        {
            var rect = Rect(parent, name, 420, size * 1.3f);
            rect.anchoredPosition = position;
            return ArgusStyle.HudText(rect.gameObject, font, size);
        }

        TextMeshProUGUI nativeSource;
        void Build(Transform center)
        {
            Release();
            var font = nativeSource = ArgusStyle.NativeLabel();
            Plugin.Log.LogInfo($"HUD migration physical={HuntsmanPhysicalHud.Active} text={HuntsmanPhysicalHud.TextScale} icons={HuntsmanPhysicalHud.IconScale} bearingCos={HuntsmanPhysicalHud.BearingCos}");
            Plugin.Log.LogInfo("ARGUS HMD target style: " + (font && font.font ? font.font.name : "TMP fallback"));
            int size = ArgusStyle.VisorSize();
            builtSetting = ArgusStyle.VisorSetting;
            root = Rect(center, "ARGUS", 0, 0);
            defenceGroup = Rect(root, "Defence", 0, 0);
            defensive = new Cue(defenceGroup, font, size, 4);
            noteCue = new Cue(root, font, size, 2);
            notchCue = new Cue(defenceGroup, font, size, 20);       // 12 box, 2 caret, 4 label marks: 18
            trackCue = new Cue(defenceGroup, font, size, ArgusGuides.TrackGates * 16);    // a gate: outline, four corner brackets, four side ticks
            rollCue = new Cue(defenceGroup, font, size, 96);   // roll guide, or the Hades gate (about 80)
            foreach (var cue in new[] { defensive, noteCue, notchCue, trackCue, rollCue })
            {
                if (cue != trackCue) foreach (var line in cue.Lines) DarkEdge(line);
            }
            foreach (var cue in new[] { defensive, noteCue, notchCue, rollCue })
            {
                cue.Label.fontSize = Mathf.RoundToInt(cue.Label.fontSize * (cue == notchCue ? .9f : 1.1f));
            }
            pullCue = new Cue(defenceGroup, font, size, 8);
            for (int i = 0; i < salvoClocks.Length; i++) salvoClocks[i] = new Cue(root, font, size, 22);
            echoCue = new Cue(root, font, size, 0);
            statusCue = new Cue(root, font, Mathf.RoundToInt(size * .85f), 0);
            statusCue.Label.richText = true;             // each system in its own colour
            statusLine = null;                           // the theme's colours may have changed
            missileCue = new Cue(root, font, size, 22);      // clock 12, Hades mark 7
            crankCue = new Cue(root, font, size, 3);
            shootCue = new Cue(root, font, size, 10);
            BuildEngage(root, font, size);
            for (int i = 0; i < cues.Length; i++) cues[i] = new Cue(root, font, size, 24);   // corners or chevron, a missile's ring and its Hades mark
        }

        static string[] MakeCourses(string prefix)
        {
            var result = new string[360];
            for (int i = 0; i < result.Length; i++) result[i] = prefix + i.ToString("000");
            return result;
        }

        static string[] MakeDegrees(string prefix)
        {
            var result = new string[181];
            for (int i = 0; i < result.Length; i++) result[i] = prefix + i + "\u00b0";
            return result;
        }

        static string[] MakeSeconds(string prefix)
        {
            var result = new string[102];
            for (int i = 0; i < 101; i++) result[i] = prefix + (i / 10) + "." + (i % 10) + "s";
            result[101] = prefix + "10+s";
            return result;
        }

        void Release()
        {
            if (root != null) { root.gameObject.SetActive(false); Destroy(root.gameObject); }
            root = null;
        }

        void OnDisable()
        {
            RestoreTargetLabel();
            HideGameNotch(null, false);
            Release();
        }

        // The game's notch box (CombatHUD.notchIndicatorPrefab clones under iconLayer, driven by ThreatItem, which only moves and
        // recolours it): its image and label are switched off while the ARGUS gate shows, and back on when it goes.
        readonly System.Collections.Generic.List<Behaviour> hiddenNotch = new System.Collections.Generic.List<Behaviour>();
        float nextNotchScan;

        void HideGameNotch(CombatHUD combat, bool hide)
        {
            if (!hide || HuntsmanPhysicalHud.Active)
            {
                if (hiddenNotch.Count == 0) return;
                foreach (var part in hiddenNotch) if (part != null) part.enabled = true;
                hiddenNotch.Clear();
                nextNotchScan = 0f;
                return;
            }
            if (hiddenNotch.Count > 0 && Time.time < nextNotchScan) return;
            if (combat == null) return;
            nextNotchScan = Time.time + 0.25f;       // new missiles bring new boxes
            var layer = combat.iconLayer;
            var prefab = combat.notchIndicatorPrefab;
            if (layer == null || prefab == null) return;
            string clone = prefab.name + "(Clone)";
            for (int i = layer.childCount - 1; i >= 0; i--)
            {
                var child = layer.GetChild(i);
                if (!child.gameObject.activeSelf || child.name != clone) continue;
                foreach (var part in child.GetComponentsInChildren<Graphic>())
                    if (part.enabled) { part.enabled = false; hiddenNotch.Add(part); }
            }
            hiddenNotch.RemoveAll(part => part == null);
        }

        void LateUpdate()
        {
            try
            {
                RestoreTargetLabel();
                var bus = TalosBus.Local;
                var combat = SceneSingleton<CombatHUD>.i;
                if (bus == null || combat == null || !combat.isActiveAndEnabled || !bus.Owns(combat.aircraft)
                    || !TalosBus.VisorOn || !TalosBus.VisorAllowed())
                {
                    if (root != null && root.gameObject.activeSelf) root.gameObject.SetActive(false);
                    HideGameNotch(null, false);
                    // Visor hidden (big map open, external cam, overlay off): the ground and missile tones keep working.
                    if (bus != null && combat != null && bus.Owns(combat.aircraft) && Time.timeScale > 0f) ListenOnly(bus, combat.aircraft);
                    return;
                }
                var hud = SceneSingleton<FlightHud>.i;
                var center = hud != null ? hud.GetHUDCenter() : null;
                var manager = SceneSingleton<CameraStateManager>.i;
                var camera = manager != null ? manager.mainCamera : null;
                if (center == null || camera == null) { Release(); return; }
                // Rebuilt when the player changes the HMD text size, so ARGUS always matches the game's own HMD text.
                if (root == null || root.parent != center || (!nativeSource && ArgusStyle.NativeLabel()) || builtSetting != ArgusStyle.VisorSetting) Build(center);
                root.gameObject.SetActive(true);
                root.rotation = Quaternion.identity;
                scale = Mathf.Clamp(camera.pixelHeight / 1080f, 0.7f, 2.5f);
                root.localScale = Vector3.one * (scale / Mathf.Max(0.001f, center.lossyScale.x));
                mid = camera.pixelRect.center;
                half = camera.pixelRect.size / (2f * scale);
                top = Mathf.Clamp(GameTop(), 0.15f * half.y, half.y - 60f);
                root.position = new Vector3(mid.x, mid.y, 0);
                HuntsmanPhysicalHud.CheckStartup(combat.aircraft);
                Render(bus, combat, camera);
                if (engageNode != null && engageNode.gameObject.activeSelf && root.GetSiblingIndex() != center.childCount - 1)
                    root.SetAsLastSibling();
            }
            catch (Exception e)
            {
                enabled = false;
                Plugin.Log.LogWarning("ARGUS visor disabled: " + e);
            }
        }

        void Render(TalosBus bus, CombatHUD combat, Camera camera)
        {
            var state = bus.State;
            var talos = bus.Talos;
            defenceGroup.gameObject.SetActive(false);
            defensive.Hide();
            notchCue.Hide();
            trackCue.Hide();
            rollCue.Hide();
            // Hades was masked and the pilot rolled it clear: the gate turns green and confirms the laser can see the missile.
            bool masked = talos.Hades == TalosHadesStatus.Masked;
            if (wasMasked && (talos.Hades == TalosHadesStatus.Engaging || (talos.Hades == TalosHadesStatus.Ready && talos.HadesReach > 0)))
                unmaskedUntil = Time.time + GateHold;
            else if (masked || talos.Hades == TalosHadesStatus.Off || talos.Missiles == 0) unmaskedUntil = 0f;
            wasMasked = masked;
            bool unmasked = Time.time < unmaskedUntil;
            // Notch: the 3D track and the ARGUS gate at its end. The gate takes over from the game's own notch box (ARH / SARH),
            // which is hidden while the gate shows (user, 2026-12-12: "The gate can override the game one").
            bool guide = (talos.Notch || talos.Move == DefenceMove.Mask || talos.Move == DefenceMove.Early || talos.Move == DefenceMove.Beam || talos.Move == DefenceMove.Run) && !masked;
            // How to break the lock travels with the guide (ArgusRadar).
            // One 3D guide at a time (ArgusGuides.Pick); the notch gate and track show only when the notch window is on top,
            // otherwise the game's own notch box comes back.
            var top = PickGuide(bus, talos, combat.aircraft, masked, guide, out var urgent, out var defence);
            bool notch = top == ArgusGuides.GuideKind.Notch, gateShown = false;
            guide = notch;
            // How much may be on the glass: in a missile fight or near the ground only the defence cues; with a target
            // locked the last-known ghosts and SAM domes go.
            var manager = combat.aircraft.weaponManager;
            var stationTarget = manager?.currentWeaponStation?.GetStationTarget();
            bool locked = combat.GetTargetList()?.Count > 0 || manager?.GetTargetList()?.Count > 0 ||
                (stationTarget != null && !stationTarget.disabled);
            var phase = attention.Update(pullUp, urgent.Unit != null ? urgent.TimeToGo : float.PositiveInfinity,
                talos.Hades == TalosHadesStatus.Saturated || masked, locked, Time.time);
            if (!ArgusOptions.Declutter) phase = VisorPhase.Cruise;
            bus.Phase = phase;
            bool defend = phase == VisorPhase.Defend;
            ReportSounds(bus, combat.aircraft, urgent, defence, defend);
            used = 0;
            int slots = ArgusOptions.Compact ? 2 : bus.CueLimit;     // adaptive: the defence line and the worst threat
            // The defence guides keep the pilot alive, so they follow the missile cues switch, not the optional guides one.
            if (ArgusOptions.MissileCues && ArgusRules.UseSlot(ref slots, talos.HadesHasIt || talos.Turn != 0 || talos.Hades == TalosHadesStatus.Masked
                || talos.Hades == TalosHadesStatus.Saturated || talos.Hades == TalosHadesStatus.Engaging
                || talos.Hades == TalosHadesStatus.LowCap || guide || unmasked))
            {
                defenceGroup.gameObject.SetActive(true);
                DrawDefence(talos, camera, combat.aircraft, unmasked, notch, guide, top == ArgusGuides.GuideKind.Roll);
                gateShown = notch;
            }
            HideGameNotch(combat, gateShown);
            statusShown = ArgusOptions.MissileCues && (bus.ShowDefences || ArgusWheel.Expanded);
            DrawAssist(camera, combat.aircraft, urgent, defence);
            // An explicit lock is pilot-requested information even in adaptive mode.
            // The shot back at whoever fired shows even with the shoot cue off and in the middle of a missile fight.
            bool shootBack = talos.Shooter != null && bus.Shoot.Target == talos.Shooter;
            bool showCard = ArgusOptions.ShootCue && (locked || (!defend && !ArgusOptions.Compact));
            showCard |= shootBack;
            if (showCard)
            {
                // In a missile fight the only shot worth showing is the one back at who fired.
                if (!defend || shootBack) DrawShoot(bus, camera); else shootCue.Hide();
                offenceQuiet = defend && !shootBack;
                DrawEngage(bus, camera, combat.aircraft);
            }
            if (!showCard)
            {
                shootCue.Hide();
                if (engageNode != null) engageNode.gameObject.SetActive(false);
            }

            var emitter = talos.Isolated;
            bool markers = ArgusOptions.Markers;
            filter = TalosIsolation.ContactMode();
            if (!defend && !ArgusOptions.Compact && state.WeaponMismatch && bus.Guidance.Unit != null
                && slots > (talos.Missiles > 0 ? 1 : 0) && Project(camera, bus.Guidance.Position, out var mismatch))
            {
                mismatch.y -= 27f;
                var cue = cues[used++];
                cue.Begin(mismatch, ArgusStyle.Normal, state.MismatchPrompt);
                cue.End();
                slots--;
            }
            if (!ArgusOptions.Compact && !defend && (engageNode == null || !engageNode.gameObject.activeSelf)
                && bus.LockedAway != null && Project(camera, bus.LockedAwayPosition, out var sent))
            {
                var tag = cues[used++];
                sent.y -= 2f * tag.LabelY;      // above the marker: the words under it belong to the emitter and shoot cues
                tag.Begin(sent, ArgusStyle.Normal, bus.LockedAway);
                tag.End();
            }
            if (markers && !defend && slots > 0 && talos.Isolation && emitter.Positioned && TalosIsolation.Visible(filter, bus, emitter.Unit))
            {
                bool onScreen = Project(camera, emitter.Position, out var p);
                // The counter-fire store only beside an on-screen emitter (the strip ticker carries it otherwise).
                DrawThreat(cues[used++], emitter, p, onScreen, "RADAR", onScreen ? bus.CounterFireWeapon(emitter) : null, talos.Hades);
                slots--;
            }
            int scanned = 0;
            int edgeThreats = markers ? DrawEdgeThreats(bus, combat, camera, ref slots, ref scanned, 0, 1, defend) : 0;

            // BINGO / damage text owns the second line; the ordnance word yields to it.
            bool ordnanceLine = DrawOrdnance(bus, camera, combat.aircraft,
                (state.RtbActive && !state.HasDestination) || (!state.RtbActive && state.DamageText != null));
            if (ArgusOptions.Compact || defend || !ArgusOptions.Ordnance) crankCue.Hide();
            if (!ArgusOptions.Ordnance) ordnanceLine = false;
            // BINGO and damage text always show; the weapon cue never costs them their place.
            bool lineTaken = ordnanceLine && crankCue.Node.gameObject.activeSelf;
            if (!defend && (state.RtbActive || state.DamageText != null) && (!ArgusOptions.Compact || state.HasDestination))
            {
                lineTaken |= !state.HasDestination;
                DrawUtility(cues[used++], state, camera);
                slots--;
            }
            else if (!ArgusOptions.Compact && !defend && slots > 0 && state.BayStealthWarn && !ordnanceLine)
            {
                var cue = cues[used++];
                cue.Begin(TextAt(cue, SecondLineY), ArgusStyle.Caution, "BAYS OPEN");
                cue.End();
                slots--;
                lineTaken = true;
            }
            DrawDefenceLine(bus, lineTaken);
            if (markers) DrawEdgeThreats(bus, combat, camera, ref slots, ref scanned, edgeThreats, 2, defend);
            if (markers && !ArgusOptions.Compact && state.Mode == ArgusMode.Full && phase == VisorPhase.Cruise)
                DrawGhosts(bus, camera, ref slots);
            if (ArgusOptions.Markers && locked && engageNode != null && engageNode.gameObject.activeSelf)
                DrawSecondaryLocks(bus, Mathf.Min(2, cues.Length - used));
            for (int i = used; i < cues.Length; i++) cues[i].Hide();
            DrawNote(talos, locked);
        }

        // One short line above the defence pill: a missile beaten, else a SAM ring ahead while we are loud, else whose radar to kill.
        void DrawNote(TalosState talos, bool locked)
        {
            noteCue.Hide();
            if (!ArgusOptions.MissileCues) return;
            string text = null;
            var color = ArgusStyle.Caution;
            ShotTrade trade;
            if (talos.Defeated > 0)
            {
                text = TalosBus.Local?.DefeatText;       // and what did it
                color = ArgusStyle.Normal;
            }
            else if (TalosBus.Local != null && (trade = TalosBus.Local.Trade(talos, out int held)) != ShotTrade.None)
            {
                text = TradeText(trade, held);
                color = trade == ShotTrade.Safe || trade == ShotTrade.Hold ? ArgusStyle.Normal : ArgusStyle.Caution;
            }
            else if (talos.RingKm > 0f)
                text = rings[Mathf.Clamp(Mathf.CeilToInt(talos.RingKm), 1, rings.Length - 1)];
            else if (talos.ShooterSemiActive && talos.Shooter != null && !talos.Shooter.disabled)
                text = locked ? null : "SHOOT EMITTER";
            var other = TalosBus.Local != null && talos.Defeated == 0 ? TalosBus.Local.OtherResult(TalosBus.Local.Shoot.Target != null && !TalosBus.Local.Shoot.Target.disabled ? TalosBus.Local.Shoot.Target : null) : ShotWord.None;
            if (text == null && other != ShotWord.None)
            {
                text = other == ShotWord.Hit ? "TARGET HIT" : "SHOT MISSED";
                color = other == ShotWord.Hit ? ArgusStyle.Normal : ArgusStyle.Caution;
            }
            if (text == null && talos.Move == DefenceMove.None && TalosBus.Local != null && TalosBus.Local.QuietOffer())
            {
                text = "DL TRACK  RADAR SILENT";
                color = ArgusStyle.Normal;
            }
            if (text == null) return;
            var at = TextAt(noteCue, PillY);
            at.y += 40f;
            noteCue.Begin(at, color, text);
            noteCue.End();
            if (TalosBus.Local != null) TalosBus.Local.NoteUntil = Time.unscaledTime + 0.2f;
        }

        int tradeKey = -1;
        string tradeText;

        string TradeText(ShotTrade trade, int seconds)
        {
            int key = (int)trade * 1000 + seconds;
            if (key != tradeKey)
            {
                tradeKey = key;
                tradeText = trade == ShotTrade.Hold ? "SUPPORT " + seconds + "s" : trade == ShotTrade.Lose ? "ABORT  TURN COLD"
                    : trade == ShotTrade.Lost ? "SHOT TRASHED" : "TURN COLD";
            }
            return tradeText;
        }

        // The node position that puts a cue's text line at a fraction of the half height.
        Vector2 TextAt(Cue cue, float fraction) => new Vector2(0, half.y * fraction - cue.LabelY);

        VisorAttention attention;

        void ListenOnly(TalosBus bus, Aircraft aircraft)
        {
            CheckGround(aircraft);
            CheckStores(aircraft);
            UrgentMissile(bus, bus.Talos, aircraft, out var missile, out var defence);
            var talos = bus.Talos;
            var phase = attention.Update(pullUp, missile.Unit != null ? missile.TimeToGo : float.PositiveInfinity,
                talos.Hades == TalosHadesStatus.Saturated || talos.Hades == TalosHadesStatus.Masked, false, Time.time);
            if (!ArgusOptions.Declutter) phase = VisorPhase.Cruise;
            bus.Phase = phase;
            ReportSounds(bus, aircraft, missile, defence, phase == VisorPhase.Defend);
        }

        // The visor knows about the ground and the missile; the tones (ArgusAudio) read it from here.
        void ReportSounds(TalosBus bus, Aircraft aircraft, TalosThreat missile, ArgusGuides.DefenceCue defence, bool defend)
        {
            bool incoming = missile.Unit != null && missile.TimeToGo < VisorAttention.MissileSeconds;
            string seeker = incoming && missile.Unit is Missile inbound && inbound != null ? inbound.GetSeekerType() : null;
            var talos = bus.Talos;
            bus.Sounds = new TalosBus.SoundState
            {
                PullUp = pullUp,
                Terrain = terrainCaution,
                Break = incoming && missile.Positioned && defence == ArgusGuides.DefenceCue.Break,
                BreakRight = incoming && missile.Positioned && aircraft != null && ArgusGuides.BreakRoll(
                    aircraft.transform.InverseTransformPoint(TalosBus.LocalPosition(missile.Position))) >= 0f,
                Flares = incoming && defence == ArgusGuides.DefenceCue.Flare,
                Defending = defend,
                Radar = seeker == "ARH" || seeker == "SARH",
                Heat = seeker == "IR",
                NotchTurn = incoming && talos.Notch && defence != ArgusGuides.DefenceCue.Break && aircraft != null
                    ? ArgusRules.RelativeHeading(talos.PreferredNotch, TalosBus.Heading(aircraft.transform.forward)) : float.NaN,
                MissileBearing = incoming && missile.BearingKnown && aircraft != null
                    ? ArgusRules.RelativeHeading(missile.Bearing, TalosBus.Heading(aircraft.transform.forward)) : float.NaN,
                Until = Time.time + 0.3f
            };
        }

        int DrawEdgeThreats(TalosBus bus, CombatHUD combat, Camera camera, ref int slots, ref int scanned, int edgeThreats, int limit,
            bool missilesOnly)
        {
            var talos = bus.Talos;
            var emitter = talos.Isolated;
            while (scanned < talos.Count && slots > 0 && edgeThreats < limit)
            {
                var threat = bus.Threat(scanned++);
                if (!threat.BearingKnown || !TalosIsolation.Visible(filter, bus, threat.Unit)
                    || (missilesOnly ? !threat.IsMissile : talos.Isolation && threat.Unit == emitter.Unit)) continue;
                bool tail = threat.Unit is Aircraft && threat.Distance < 15000
                    && Mathf.Abs(ArgusRules.RelativeHeading(threat.Bearing, TalosBus.Heading(combat.aircraft.transform.forward))) >= 120f;
                if (threat.Stage < ThreatStage.Track && !tail) continue;
                Vector2 p;
                if (threat.Positioned)
                {
                    if (Project(camera, threat.Position, out p)) continue;
                }
                else
                {
                    float angle = ArgusRules.RelativeHeading(threat.Bearing, TalosBus.Heading(camera.transform.forward)) * Mathf.Deg2Rad;
                    p = new Vector2(Mathf.Sign(angle) * half.x * EdgeX, Mathf.Cos(angle) * half.y * 0.35f);
                }
                // The same words as on screen (DrawMissileClock), so the chevron and the missile never disagree.
                string detail = null, kind = ArgusOptions.MissileCues && threat.Unit is Missile missile && missile != null
                    ? MissileWords(bus, missile, threat.TimeToGo, out detail) : null;
                DrawThreat(cues[used++], threat, p, false, kind, detail, talos.Hades);
                slots--;
                edgeThreats++;
            }
            return edgeThreats;
        }

        // On screen: the diamond, the store and why. Off screen: an edge chevron with what it is, how far, and the clock
        // direction off the nose. Red when it is firing on own-ship.
        void DrawGhosts(TalosBus bus, Camera camera, ref int slots)
        {
            for (int i = 0; i < bus.GhostCount && slots > 0; i++)
            {
                var ghost = bus.Ghost(i);
                if (!TalosIsolation.Visible(filter, bus, ghost.Unit)) continue;
                if (!Project(camera, ghost.Position, out var point)) continue;
                var cue = cues[used++];
                // Last known hostile position: the game's hostile colour, faded with age, open diamond.
                var color = ArgusStyle.Hostile;
                color.a = ghost.Alpha * 0.55f;
                cue.Begin(point, color);
                cue.Glyph(ArgusSprites.Diamond, Vector2.zero, new Vector2(24f, 24f), 0f, color);
                if (ghost.HasHeading)
                {
                    float r = ArgusRules.RelativeHeading(ghost.Heading, TalosBus.Heading(camera.transform.forward)) * Mathf.Deg2Rad;
                    var tick = new Vector2(Mathf.Sin(r), Mathf.Cos(r));
                    cue.Line(tick * 13f, tick * 20f, color, 1.8f);
                }
                cue.End();
                slots--;
            }
        }

        bool Project(Camera camera, Vector3 global, out Vector2 point)
        {
            var p = camera.WorldToScreenPoint(TalosBus.LocalPosition(global));
            point = (new Vector2(p.x, p.y) - mid) / scale;
            if (p.z > 0 && Mathf.Abs(point.x) < half.x - 65 && Mathf.Abs(point.y) < half.y - 55)
                return true;
            if (p.z < 0) point = -point;
            if (point.sqrMagnitude < 1f) point = Vector2.down;
            // Off-screen chevrons ride an ellipse: its top under the game's side boxes and horizon, its bottom above the coaming,
            // and in the centre column above the Hades pill and the second line.
            float x = half.x * EdgeX, y = point.y < 0 ? half.y * EdgeYDown : top - EdgeUnder;
            point /= Mathf.Sqrt(point.x * point.x / (x * x) + point.y * point.y / (y * y));
            if (Mathf.Abs(point.x) < CentreColumn && point.y < CentreFloor * half.y) point.y = CentreFloor * half.y;
            point = VisorRangeScale.Clear(point);
            return false;
        }

        static void Diamond(Cue cue, Color color, float r)
        {
            var from = new Vector2(0, r);
            for (int i = 0; i < 4; i++)
            {
                var to = new Vector2(from.y, -from.x);
                cue.Line(from, Vector2.Lerp(from, to, 0.34f), color);
                cue.Line(Vector2.Lerp(from, to, 0.66f), to, color);
                from = to;
            }
        }

        // kind: what to call it, or null for its class. detail: the line under it (a store, or a second thing to do).
        static void DrawThreat(Cue cue, TalosThreat threat, Vector2 p, bool onScreen, string kind, string detail, TalosHadesStatus hades)
        {
            var color = threat.Stage >= ThreatStage.Guide ? ArgusStyle.Alert : ArgusStyle.Caution;
            kind ??= threat.IsMissile ? DefenceWords.Missile : threat.Unit is Aircraft ? "FTR" : threat.Unit is Ship ? "SHIP" : "SAM";
            cue.Begin(p, color, kind, detail, threat.Positioned ? ArgusStyle.Distance(threat.Distance) : null);
            if (onScreen)
            {
                for (int x = -1; x <= 1; x += 2)
                    for (int y = -1; y <= 1; y += 2)
                    {
                        var corner = new Vector2(x * 19, y * 19);
                        cue.Line(corner, corner + new Vector2(-x * 8, 0), color, 1.8f);
                        cue.Line(corner, corner + new Vector2(0, -y * 8), color, 1.8f);
                    }
            }
            else
            {
                var direction = p.normalized;
                float angle = Mathf.Atan2(-direction.x, direction.y) * Mathf.Rad2Deg;
                cue.Glyph(ArgusSprites.Chevron, Vector2.zero, new Vector2(20f, 20f), angle, color);
                if (threat.IsMissile) HadesMark(cue, -direction * 34f, threat, hades);         // inboard of the chevron, clear of the ring
            }
            if (threat.IsMissile && !float.IsInfinity(threat.TimeToGo) && !float.IsNaN(threat.TimeToGo))
                Clock(cue, ArgusGuides.Clock(threat.TimeToGo), onScreen ? 28f : 22f, color);     // closing clock
            cue.End();
        }

        /// <summary>The visor pill words: the cockpit banner's words without the "TALOS: " source tag.</summary>
        internal static string PillText(TalosHadesStatus status, float unmaskRoll, int reach)
        {
            switch (status)
            {
                case TalosHadesStatus.Saturated: return ArgusRules.HadesSaturated;
                case TalosHadesStatus.Masked: return unmaskRoll < 0 ? ArgusRules.HadesMaskedLeft : ArgusRules.HadesMaskedRight;
                case TalosHadesStatus.Engaging: return ArgusRules.HadesEngaging;
                case TalosHadesStatus.Ready: return null;       // nominal readiness stays silent on the visor
                case TalosHadesStatus.LowCap: return ArgusRules.HadesLowCap;
                default: return null;
            }
        }

        void DrawDefence(TalosState state, Camera camera, Aircraft aircraft, bool unmasked, bool notch, bool guide, bool roll)
        {
            // One centred line under the rule ("LASER FIRING  2.4s" is made once per tenth of a second, at load).
            string text = PillText(state.Hades, state.UnmaskRoll, state.HadesReach);
            Color color = ArgusStyle.Caution;
            bool quiet = state.Hades == TalosHadesStatus.Ready || state.Hades == TalosHadesStatus.LowCap;
            if (state.HadesHasIt && state.Hades == TalosHadesStatus.Ready) text = ArgusRules.HadesHasIt;
            else if (state.Hades == TalosHadesStatus.Ready && state.Turn != 0) text = state.Turn < 0 ? ArgusRules.HadesTurnLeft : ArgusRules.HadesTurnRight;
            switch (state.Hades)
            {
                case TalosHadesStatus.Saturated:
                    color = ArgusStyle.Alert;
                    color.a = 0.65f + 0.35f * (0.5f + 0.5f * Mathf.Cos(Time.time * 2f * Mathf.PI * 1.5f));   // gentle 1.5 Hz pulse, no hard strobe
                    break;
                case TalosHadesStatus.Engaging:
                    if (!float.IsInfinity(state.Engaged.TimeToGo))
                        text = engaging[Mathf.Clamp(Mathf.RoundToInt(state.Engaged.TimeToGo * 10f), 0, 101)];
                    color = ArgusStyle.Normal;
                    break;
                case TalosHadesStatus.Ready:
                    if (state.Turn == 0 || state.HadesHasIt) color = ArgusStyle.Normal;
                    break;
            }
            if (text != null)
            {
                defensive.Begin(TextAt(defensive, PillY), color, text);
                float halfW = Mathf.Max(84f, defensive.Label.preferredWidth * 0.5f + 16f);
                float y = defensive.LabelY;
                float rule = y + 0.75f * defensive.Label.fontSize;
                float pillH = defensive.Label.fontSize * 1.45f;
                defensive.Glyph(ArgusSprites.ChamferPill, new Vector2(0f, y), new Vector2(halfW * 2f, pillH), 0f,
                    new Color(0f, 0.03f, 0.025f, 0.6f * color.a), sliced: true);
                var hair = color; hair.a *= 0.85f;
                defensive.Line(new Vector2(-halfW + 6f, rule), new Vector2(halfW - 6f, rule), hair, 1.5f);
                defensive.Line(new Vector2(-halfW, y - 5f), new Vector2(-halfW, y + 5f), hair, 2f);
                defensive.Line(new Vector2(halfW, y - 5f), new Vector2(halfW, y + 5f), hair, 2f);
                defensive.End();
            }
            // The roll gate is fixed to the glass. A pull-up or a break outranks it: then the pill alone says which way to roll.
            if (roll)
            {
                gateWidth = Mathf.Clamp(state.UnmaskFar - state.UnmaskRoll, -GateMostWidth, GateMostWidth);
                DrawRollGate(state.UnmaskRoll, gateWidth, false);
            }
            else if (unmasked && topGuide != ArgusGuides.GuideKind.PullUp && topGuide != ArgusGuides.GuideKind.Break)
            {
                // Green, with the pointer inside it.
                float inside = Mathf.Sign(gateWidth) * Mathf.Min(12f, Mathf.Abs(gateWidth) * 0.5f);
                DrawRollGate(-inside, gateWidth, true);
            }
            if (guide && aircraft != null && state.Move != DefenceMove.Notch && state.Move != DefenceMove.None)
            {
                DrawMove(camera, aircraft, state);
                return;
            }
            var advice = state.Radar.Advice;
            var notchColor = advice == NotchAdvice.Hidden ? ArgusStyle.Normal : ArgusStyle.Guide;
            if (guide && aircraft != null && (advice != NotchAdvice.Jam || state.Shared != null))
                DrawNotchTrack(camera, aircraft, state.PreferredNotch, notchColor,
                    advice == NotchAdvice.Low ? Mathf.Max(0f, aircraft.radarAlt - 60f) : 0f);
            // The cockpit HUD's own notch marks know one missile only.
            if (notch && (state.Shared != null || !HuntsmanPhysicalHud.HasNotch()))
            {
                // Minimal horizon notch caret + heading (clean fighter HUD weight instead of an 18-line boxed frame).
                var p = HeadingPoint(camera, state.PreferredNotch);
                var amber = notchColor;
                notchCue.Begin(p, amber, Together(NotchLabel(state.Radar, ArgusRules.Degrees(state.PreferredNotch) % 360, state.Shared != null), state.Shared));
                notchCue.Line(new Vector2(-20, 12), new Vector2(0, -6), amber, 2.5f);
                notchCue.Line(new Vector2(20, 12), new Vector2(0, -6), amber, 2.5f);
                notchCue.Line(new Vector2(-30, -10), new Vector2(-30, 12), amber, 2.5f);
                notchCue.Line(new Vector2(30, -10), new Vector2(30, 12), amber, 2.5f);
                notchCue.End();
            }
        }

        internal const float GateHalf = 36f, GateTop = 24f;     // the horizon notch gate (root units): box to GateTop/2+2 = 14, caret to 23

        // World point to root units; false when it is behind or too close to the head.
        bool ToRoot(Camera camera, Vector3 world, out Vector2 point)
        {
            var s = camera.WorldToScreenPoint(world);
            point = (new Vector2(s.x, s.y) - mid) / scale;
            return s.z > 5f;
        }

        // The notch window: gates along a level turn onto the notch heading, banked into the turn, in the design study's style
        // (thin outline, bold corner brackets, a tick at the middle of each side), fading with distance.
        readonly Vector2[] corners = new Vector2[4];
        static readonly float[] cornerX = { -1f, 1f, 1f, -1f }, cornerY = { -1f, -1f, 1f, 1f };

        // Hide, turn away or beam a heat missile: the same gates and caret as the notch, with its own words.
        int moveKey = -1, moveClearance;
        bool movePartial;
        string moveText, moveShared, togetherMove, togetherShared, togetherText;

        // The notch words and what the notch does to the other missiles, joined only when one of them changes.
        string Together(string move, string shared)
        {
            if (shared == null) return move;
            if (togetherText == null || move != togetherMove || shared != togetherShared)
            {
                togetherMove = move; togetherShared = shared; togetherText = move + shared;
            }
            return togetherText;
        }

        static readonly string[] rings = MakeRings();

        static string[] MakeRings()
        {
            var words = new string[21];
            for (int i = 0; i < words.Length; i++) words[i] = "SAM RING " + i + " KM  HIGH SIGNATURE";
            return words;
        }

        void DrawMove(Camera camera, Aircraft aircraft, in TalosState state)
        {
            int heading = ArgusRules.Degrees(state.MoveHeading) % 360;
            bool run = state.Move == DefenceMove.Run, holding = run && state.RunAnswer == RunRules.Answer.Holding;
            int seconds = state.Move == DefenceMove.Mask || run ? Mathf.RoundToInt(state.MoveSeconds) : 0;
            int wait = run ? Mathf.RoundToInt(state.RunWait) : 0;
            int key = (((((int)state.Move * 360 + heading) * 100 + Mathf.Min(seconds, 99)) * 100 + wait) * 8 + (int)state.RunAnswer) * 2 + (state.Hot ? 1 : 0);
            var bus = TalosBus.Local;
            int clearance = run && bus != null && bus.RunClearance >= 0 && bus.RunClearance < 300f ? Mathf.FloorToInt(bus.RunClearance / 10f) * 10 : -1;
            bool partialRun = run && bus != null && bus.RunPartial;
            if (key != moveKey || clearance != moveClearance || partialRun != movePartial || state.Shared != moveShared)
            {
                moveShared = state.Shared;
                moveKey = key;
                moveClearance = clearance;
                movePartial = partialRun;
                string course = heading.ToString("000");
                moveText = state.Move == DefenceMove.Mask ? "MASK " + course + "  " + seconds + "s"
                    : state.Move == DefenceMove.Early ? "DRAG " + course + " + LOW"
                    : holding ? (state.Shared != null ? "HOLD " + course : "EXTENDING  CONTINUE " + seconds + "s")
                    : run ? (wait > 0 ? "DRAG IN " + wait + "s: " : "DRAG ") + course
                        + (state.RunAnswer == RunRules.Answer.Dive ? " + DIVE" : "") + (wait > 0 || state.Shared != null ? "" : "  EXTEND " + seconds + "s")
                    : "BEAM " + course + (state.Hot ? " + IDLE" : "");
                if (partialRun) moveText += " PARTIAL";
                moveText += state.Shared;
                if (clearance >= 0) moveText += " MIN " + clearance + "m";
            }
            var color = state.Move == DefenceMove.Mask || holding ? ArgusStyle.Normal : ArgusStyle.Guide;
            DrawNotchTrack(camera, aircraft, state.MoveHeading, color,
                state.Move == DefenceMove.Beam || run && state.RunAnswer != RunRules.Answer.Dive ? 0f : Mathf.Max(0f, aircraft.radarAlt - 60f));
            notchCue.Begin(HeadingPoint(camera, state.MoveHeading), color, moveText);
            var p = color;
            notchCue.Line(new Vector2(-20, 12), new Vector2(0, -6), p, 2.5f);
            notchCue.Line(new Vector2(20, 12), new Vector2(0, -6), p, 2.5f);
            notchCue.End();
        }

        // The notch caret says what actually breaks this radar's view of us. Strings are made once.
        readonly string[] notchLabels = new string[360 * 8];

        // shared: the course also counts for other missiles, so it is always named.
        string NotchLabel(in RadarPicture radar, int heading, bool shared)
        {
            if (radar.Advice == NotchAdvice.Hidden && !shared) return "NO LOCK  CONTINUE";
            if (radar.Advice == NotchAdvice.Jam && !shared) return "JAM";
            int kind = radar.Advice == NotchAdvice.TurnJam || radar.Advice == NotchAdvice.Jam ? 1 : radar.Advice == NotchAdvice.Low ? 2
                : radar.Advice == NotchAdvice.Exposed ? (radar.Jammer ? 3 : 4) : 0;
            return notchLabels[kind * 360 + heading] ??= notches[heading]
                + (kind == 1 ? " + JAM" : kind == 2 || kind == 4 ? " + LOW" : kind == 3 ? " + JAM + LOW" : "");
        }

        // drop: metres to come down by the far end of the track (when only going low will hide us).
        void DrawNotchTrack(Camera camera, Aircraft aircraft, float notchHeading, Color color, float drop)
        {
            var tf = aircraft.transform;
            int n = ArgusGuides.NotchTrack(tf.position, TalosBus.Heading(tf.forward), notchHeading, aircraft.speed, gates, gateHeadings, gateBanks);
            trackCue.Begin(Vector2.zero, color);
            gateSeen = false;
            // Every gate of the turn as corner brackets, fading with distance so the next one stands out.
            for (int k = 0; k < n; k++)
            {
                gates[k].y -= drop * (k + 1) / n;
                var faded = color; faded.a *= Mathf.Lerp(1f, 0.35f, n > 1 ? k / (float)(n - 1) : 0f);
                ArgusGuides.GateAxes(gateHeadings[k], gateBanks[k], out var side, out var up);
                Gate(camera, gates[k], side, up, k, faded);
            }
            trackCue.End();
        }

        Vector2 lastGate;
        bool gateSeen;

        // One bracket gate of a 3D track: subtle corner brackets only (no full outlines or outward ticks).
        void Gate(Camera camera, Vector3 centreWorld, Vector3 side, Vector3 up, int k, Color color)
        {
            for (int i = 0; i < 4; i++)
                if (!ToRoot(camera, centreWorld + side * cornerX[i] + up * cornerY[i], out corners[i])) return;
            var shade = color;
            shade.a *= .72f;
            float width = k == 0 ? 3f : k == 1 ? 2.25f : 1.6f;
            var middle = (corners[0] + corners[1] + corners[2] + corners[3]) * 0.25f;
            var soft = shade; soft.a *= 0.32f;
            if (k == 0)          // the gate to fly through next is drawn whole, with its centre marked
            {
                for (int i = 0; i < 4; i++) trackCue.Line(corners[i], corners[(i + 1) % 4], soft, 1.25f);
                trackCue.Line(middle + new Vector2(-6f, 0f), middle + new Vector2(6f, 0f), shade, 2f);
                trackCue.Line(middle + new Vector2(0f, -6f), middle + new Vector2(0f, 6f), shade, 2f);
            }
            else if (gateSeen) trackCue.Line(Vector2.Lerp(lastGate, middle, 0.2f), Vector2.Lerp(lastGate, middle, 0.8f), soft, 1.25f);   // the way on
            lastGate = middle;
            gateSeen = true;
            for (int i = 0; i < 4; i++)
            {
                Vector2 p = corners[i], along = corners[i ^ 1], across = corners[3 - i];
                trackCue.Line(p, Vector2.Lerp(p, along, 0.21f), shade, width);
                trackCue.Line(p, Vector2.Lerp(p, across, 0.24f), shade, width);
            }
        }

        /// <summary>A point of the gate's scale: degrees from the top, clockwise (+ = a right roll).</summary>
        static Vector2 GatePoint(float degrees, float radius)
        {
            float a = degrees * Mathf.Deg2Rad;
            return new Vector2(Mathf.Sin(a), Mathf.Cos(a)) * radius;
        }

        // Hades roll gate (director, 2026-12-20, "the e1 gate looks the best"). Fixed: a pointer at the top of a bank scale and the
        // own-aircraft waterline. Moving: the gate, every roll at which the laser sees the missile, from `near` over `width` (both
        // signed, + = right). The pilot rolls it over the pointer; green once the laser can see.
        void DrawRollGate(float near, float width, bool good)
        {
            var color = good ? ArgusStyle.Normal : ArgusStyle.Guide;
            var own = good ? ArgusStyle.Normal : Color.white;
            var faint = Color.white;
            faint.a = 0.3f;
            int degrees = Mathf.Clamp(Mathf.RoundToInt(Mathf.Abs(near)), 0, 180);
            var text = good ? "LASER UNMASKED" : (near < 0f ? rollsLeft : rollsRight)[degrees];
            rollCue.Begin(new Vector2(0f, GateTextY - rollCue.LabelY), color, text);
            var o = new Vector2(0f, rollCue.LabelY - GateTextY);                       // the scale's centre, from the cue's node
            Vector2 At(float a, float r) => o + GatePoint(a, r);
            void Arc(float from, float to, float r, Color c, float w)
            {
                int steps = Mathf.Max(1, Mathf.CeilToInt(Mathf.Abs(to - from) / 8f));
                for (int i = 0; i < steps; i++)
                    rollCue.Line(At(Mathf.Lerp(from, to, i / (float)steps), r), At(Mathf.Lerp(from, to, (i + 1) / (float)steps), r), c, w);
            }
            Arc(-GateScale, GateScale, GateRadius, faint, 2f);
            for (int a = -70; a <= 70; a += 10) rollCue.Line(At(a, GateRadius - 6f), At(a, GateRadius - 13f), faint, 2f);
            Arc(near, near + width, GateRadius + 2f, color, 14f);
            rollCue.Line(At(near, GateRadius - 14f), At(near, GateRadius + 18f), color, 5f);
            rollCue.Line(At(near + width, GateRadius - 14f), At(near + width, GateRadius + 18f), color, 5f);
            if (!good && Mathf.Abs(near) > 6f)
            {
                float r = GateRadius - 24f, back = near - Mathf.Sign(near) * 5f;       // lead arrow: pointer to the gate's near edge
                Arc(0f, near, r, color, 3f);
                rollCue.Line(At(near, r), At(back, r + 8f), color, 3.5f);
                rollCue.Line(At(near, r), At(back, r - 8f), color, 3.5f);
            }
            rollCue.Glyph(ArgusSprites.Pointer, At(0f, GateRadius - 24.5f), new Vector2(34f, 31f), 0f, own);
            var w0 = new Vector2(-46f, 0f);
            foreach (var w1 in new[] { new Vector2(-18f, 0f), new Vector2(-9f, -11f), new Vector2(0f, 0f), new Vector2(9f, -11f), new Vector2(18f, 0f), new Vector2(46f, 0f) })
            {
                rollCue.Line(o + w0, o + w1, Color.white, 4f);
                w0 = w1;
            }
            rollCue.End();
        }

        bool DrawRollGuide(Camera camera, Transform tf, float wanted, Color color, float least)
        {
            float roll = Mathf.Sign(wanted) * Mathf.Clamp(Mathf.Abs(wanted), least, 180f);
            Vector3 forward = tf.forward, right = tf.right, centre = tf.position + forward * ArgusGuides.GuideAhead;
            float inner = ArgusGuides.GuideAhead * ArgusGuides.WingInner, outer = ArgusGuides.GuideAhead * ArgusGuides.WingOuter;
            var wing = ArgusGuides.TargetWing(forward, right, roll);
            if (!ToRoot(camera, centre, out var middle)) return false;
            var faint = color;
            faint.a = 0.45f;
            rollCue.Begin(Vector2.zero, color);
            for (int s = -1; s <= 1; s += 2)
            {
                if (ToRoot(camera, centre + right * (s * inner), out var a) && ToRoot(camera, centre + right * (s * outer), out var b))
                    rollCue.Line(a, b, faint, 3.5f);                                     // own wing line
                if (ToRoot(camera, centre + wing * (s * inner), out a) && ToRoot(camera, centre + wing * (s * outer), out b))
                    rollCue.Line(a, b, color, 6f);                                       // where to roll to
            }
            if (ToRoot(camera, centre + Vector3.Cross(forward, wing).normalized * (inner * 1.2f), out var fin))
                rollCue.Line(middle, fin, color, 3.5f);                                  // fin tick: which way is up after the roll
            Vector2 from = default, prev = default;
            bool have = false;
            for (int i = 0; i <= 12; i++)
            {
                var tip = ArgusGuides.RollTrack(forward, right, roll, i / 12f) * (outer * 1.12f);
                if (!ToRoot(camera, centre + tip, out var at)) { have = false; continue; }
                if (have) rollCue.Line(from, at, color, 3.5f);
                prev = from;
                from = at;
                have = true;
            }
            if (have && (from - prev).sqrMagnitude > 1f)
            {
                var dir = (from - prev).normalized;
                var perp = new Vector2(-dir.y, dir.x);
                rollCue.Line(from, from - dir * 22f + perp * 12f, color, 4f);
                rollCue.Line(from, from - dir * 22f - perp * 12f, color, 4f);
            }
            rollCue.End();
            return true;
        }

        Vector2 HeadingPoint(Camera camera, float heading)
        {
            float angle = heading * Mathf.Deg2Rad;
            var dir = new Vector3(Mathf.Sin(angle), 0, Mathf.Cos(angle));
            Vector3 ahead = camera.WorldToScreenPoint(camera.transform.position + dir * 10000);
            var p = (new Vector2(ahead.x, ahead.y) - mid) / scale;
            if (ahead.z <= 0)
                p.x = Mathf.Sign(ArgusRules.RelativeHeading(heading, TalosBus.Heading(camera.transform.forward))) * half.x;
            // Sideways inside the flight notice (22 % from the left) and the game's target info; up to just under the game's top items.
            return new Vector2(Mathf.Clamp(p.x, -NotchSide * half.x, NotchSide * half.x),
                Mathf.Clamp(p.y, NotchBottom * half.y, top - NotchUnder));
        }

        void DrawUtility(Cue cue, ArgusState state, Camera camera)
        {
            if (state.HasDestination)
            {
                // Below the game's compass and heading box: "RTB 090 | 38km" with the reason under it.
                Vector2 point = HeadingPoint(camera, state.RtbHeadingDeg);
                point.y = top - RtbUnder + 34f;
                var color = ArgusStyle.Normal;
                cue.Begin(point, color, courses[ArgusRules.Degrees(state.RtbHeadingDeg) % 360], state.RtbReason,
                    ArgusStyle.Distance(state.RtbDistanceM));
                float wide = Mathf.Max(cue.Label.preferredWidth + cue.Value.preferredWidth + 8f, cue.Detail.preferredWidth) * .5f;
                float column = GameSideBox().x, inner = column - 60f - wide, away = Mathf.Abs(point.x);
                if (away > inner && away < column + 60f + wide) point.x = Mathf.Sign(point.x) * Mathf.Max(0f, inner);
                cue.Node.anchoredPosition = point;
                if (Mathf.Abs(point.x) >= 45f) cue.Glyph(ArgusSprites.Caret, Vector2.zero, new Vector2(12f, 12f), 90f, color);      // under the heading readout the arrow says nothing
            }
            else
            {
                string text = state.RtbActive ? (state.RtbReason == "BINGO" ? "BINGO  RTB" : state.RtbReason) : state.DamageText;
                cue.Begin(TextAt(cue, SecondLineY), state.BannerSeverity == ArgusSeverity.Critical ? ArgusStyle.Alert : ArgusStyle.Caution, text);
            }
            cue.End();
        }
    }
}

