using TMPro;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;

namespace NukeOps.NX
{
    // Dedicated off-boresight target lock wrap and tactical engagement details:
    // wraps the locked target with 4 crisp corner brackets, an integrated DLZ range rail, a nose-pull tick when outside
    // launch limits, a clean top ID/range header, and a side column (status, weapon/turn feasibility, target kinematics).
    // Off-screen targets get a cohesive edge chevron + inboard tag.
    internal sealed partial class ArgusHmd
    {
        const float WrapHalf = 32f, WrapCorner = 10f, WrapRailX = 41f, WrapRailHalf = 28f, WrapTextX = 54f;

        RectTransform engageNode, engageTextNode;
        Cue engageWrap;
        TextMeshProUGUI engageHeader, engageStore;
        readonly TextMeshProUGUI[] engageLines = new TextMeshProUGUI[4];
        float engageStamp = -1f, engageLineH;
        bool engageWasOnScreen, splitWrap, wasSplitWrap;
        float acquiredAt, clearSince = -1f, storeAt, flightAt, splitAt = -1f;

        static void Reveal(TextMeshProUGUI label, float progress, Vector2 travel, float settledAlpha = 1f)
        {
            label.rectTransform.anchoredPosition += travel * (1f - progress);
            label.canvasRenderer.SetAlpha(ArgusWrapMotion.Alpha(progress, settledAlpha));
        }

        void BuildEngage(Transform parent, TextMeshProUGUI font, int size)
        {
            engageNode = Rect(parent, "Engage", 0, 0);
            engageWrap = new Cue(engageNode, font, size, 32);
            int hdrSize = Mathf.Max(9, Mathf.RoundToInt(size * 0.78f));
            int verdictSize = Mathf.Max(9, Mathf.RoundToInt(size * 0.75f));
            int lineSize = Mathf.Max(8, Mathf.RoundToInt(size * 0.68f));
            engageLineH = lineSize * 1.26f;
            engageHeader = TextLine(engageNode, font, "Header", hdrSize, Vector2.zero);
            engageStore = TextLine(engageNode, font, "Selected", lineSize, Vector2.zero);
            engageTextNode = Rect(engageNode, "Details", 0, 0);
            for (int i = 0; i < engageLines.Length; i++)
                engageLines[i] = TextLine(engageTextNode, font, "Line" + i, i == 0 ? verdictSize : lineSize, new Vector2(0f, -i * engageLineH));
            // A thin dark edge so the lock reads over a bright sky.
            foreach (var line in engageWrap.Lines) DarkEdge(line);
            splitWrap = false;
            wasSplitWrap = false;
            clearSince = -1f;
            splitAt = -1f;
            engageStamp = -1f;
            engageWasOnScreen = false;
            engageNode.gameObject.SetActive(false);
        }

        static void DarkEdge(Graphic graphic)
        {
            var edge = graphic.gameObject.GetComponent<Outline>() ?? graphic.gameObject.AddComponent<Outline>();
            edge.effectColor = new Color(0f, 0.03f, 0.02f, 0.75f);
            edge.effectDistance = new Vector2(1f, -1f);
        }

        static Color ReadinessColor(EngageRules.Readiness r) =>
            r == EngageRules.Readiness.Blocked ? ArgusStyle.Alert
            : r == EngageRules.Readiness.Caution ? ArgusStyle.Caution : ArgusStyle.Normal;

        readonly ArgusLockLayout layout = new ArgusLockLayout();
        readonly List<Unit> visibleLocks = new List<Unit>();
        readonly List<Vector3> nearby = new List<Vector3>();
        float nextPictureTime;
        int packedLocks, primaryGroup;
        static readonly int[] capSigns = { -1, 1 };

        void CollectLocks(Aircraft aircraft, Camera camera, Unit primary)
        {
            layout.Clear();
            visibleLocks.Clear();
            var locks = aircraft.weaponManager?.GetTargetList();
            var hq = aircraft.NetworkHQ;
            if (hq == null || locks == null) return;
            foreach (var unit in locks)
            {
                if (unit == null || unit == primary || unit.disabled || visibleLocks.Contains(unit)
                    || !hq.trackingDatabase.TryGetValue(unit.persistentID, out var track)
                    || track == null || !track.Observed()
                    || !MarkerPoint(unit, camera, track.GetPosition().AsVector3(), out var point)) continue;
                visibleLocks.Add(unit);
                layout.Add(point);
            }
            // Sample the rest of the faction picture only for spacing. No extra icons.
            if (Time.time >= nextPictureTime)
            {
                nextPictureTime = Time.time + .25f;
                nearby.Clear();
                foreach (var pair in hq.trackingDatabase)
                {
                    var track = pair.Value;
                    if (track != null && track.Observed() && track.TryGetUnit(out var u)
                        && u != null && u != aircraft && u != primary && !locks.Contains(u))
                        nearby.Add(track.GetPosition().AsVector3());
                }
            }
            foreach (var known in nearby)
                if (Project(camera, known, out var point)) layout.Neighbours.Add(point);
        }

        void DrawSecondaryLocks(TalosBus bus, int budget)
        {
            var color = ArgusStyle.Normal;
            color.a *= .72f;
            for (int i = 0; i < visibleLocks.Count && budget > 0 && used < cues.Length; i++)
            {
                int n = layout.Size(i);
                if (i == primaryGroup || n == 0) continue;
                var p = layout.Points[i];
                var box = new UnityEngine.Rect(p.x - 17f, p.y - 17f, 34f, 34f);
                if (!layout.Free(box) || p.y + 17f > top) continue;
                var cue = cues[used];
                string label = null;
                var outcome = bus.ResultFor(visibleLocks[i]);
                if (outcome != ShotWord.None) label = outcome == ShotWord.Hit ? "HIT" : "REATTACK";
                else if (n > 1) label = "x" + n;
                else
                {
                    float first = float.PositiveInfinity;
                    for (int j = 0; j < bus.Ordnance.Count; j++)
                    {
                        var shot = bus.Ordnance[j];
                        if (shot.Target == visibleLocks[i] && shot.Missile != null && !shot.Missile.disabled
                            && shot.Tti >= 0f && shot.Tti < first) first = shot.Tti;
                    }
                    if (!float.IsInfinity(first)) label = first < 1f ? "<1S" : Mathf.CeilToInt(first) + "S";
                }
                if (label != null)
                {
                    float h = cue.Label.fontSize * .65f;
                    float w = h * label.Length * .58f + 5f;
                    var text = new UnityEngine.Rect(p.x - w, p.y + cue.LabelY - h, 2f*w, 2f*h);
                    if (text.yMin < -half.y || Mathf.Abs(p.x) + w > half.x || !layout.Free(text)
                        || layout.Density(text) > 0) label = null;
                    else layout.Reserved.Add(text);
                }
                cue.Begin(p, color, label);
                for (int k = -1; k <= 1; k += 2)
                {
                    var corner = new Vector2(k * 15f, k * 15f);
                    cue.Line(corner, corner - Vector2.right * (k * 6f), color, 1.5f);
                    cue.Line(corner, corner - Vector2.up * (k * 6f), color, 1.5f);
                }
                cue.End();
                layout.Reserved.Add(box);
                used++;
                budget--;
            }
        }

        static readonly System.Reflection.FieldInfo stockInfo =
            HarmonyLib.AccessTools.Field(typeof(CombatHUD), "targetInfo");
        Graphic suppressed;
        float previousAlpha;
        Unit priorPrimary;
        bool wasFallback, notedJam;
        bool columnRight, pendingRight;
        float switchAfter;
        void RestoreTargetLabel()
        {
            if (suppressed != null) suppressed.canvasRenderer.SetAlpha(previousAlpha);
            suppressed = null;
        }

        // Follow the final rendered marker, including the game's visual effects.
        // Do not change marker transforms, visibility, hit testing or selection.
        bool MarkerPoint(Unit unit, Camera camera, Vector3 known, out Vector2 point)
        {
            if (HuntsmanPhysicalHud.TryMarker(unit, camera, out var physicalPixel))
            {
                point = (physicalPixel - mid) / scale;
                return true;
            }
            if (!Project(camera, known, out point)) return false;
            if (HuntsmanPhysicalHud.Active) return true;
            var hud = SceneSingleton<CombatHUD>.i;
            if (hud != null && hud.TryGetMarker(unit, out var marker) && marker != null &&
                marker.image != null && marker.image.isActiveAndEnabled && marker.selected)
            {
                var screen = (Vector2)marker.image.transform.position;
                if (camera.pixelRect.Contains(screen)) point = (screen - mid) / scale;
            }
            return true;
        }

        static float IconClearance => Mathf.Max(0f, HuntsmanPhysicalHud.IconScale - 1f) * 24f;
        const float LookDeg = 12f, HoldHalf = 38f, ShootHalf = 25f;
        TalosBus.ShotCall shot;
        bool shotQuiet;          // our radar off and a shot that does not need it
        int shotKey;
        internal bool offenceQuiet;      // a missile fight: nothing offensive but the shot back

        void DrawEngage(TalosBus bus, Camera camera, Aircraft aircraft)
        {
            if (engageNode == null) return;
            var s = bus.Shoot;
            bus.Engage.Refresh(aircraft, s);
            var c = bus.Engage.Current;

            var hud = SceneSingleton<CombatHUD>.i;
            var locks = hud.GetTargetList();
            var station = aircraft.weaponManager?.currentWeaponStation;
            var primary = locks != null && locks.Count > 0 ? locks[0] : station?.GetStationTarget();
            bool fallback = !c.Valid || primary != s.Target;
            if (primary == null || primary.disabled || aircraft.NetworkHQ == null ||
                !aircraft.NetworkHQ.TryGetKnownPosition(primary, out var known))
            {
                priorPrimary = null;
                if (engageNode.gameObject.activeSelf) engageNode.gameObject.SetActive(false);
                return;
            }
            // Off-boresight wrap owns the target rail & pointer so we never double-draw with DrawShoot.
            float now = Time.unscaledTime;
            bool entering = !engageNode.gameObject.activeSelf || priorPrimary != primary;
            if (entering)
            {
                acquiredAt = storeAt = flightAt = splitAt = now;
                clearSince = -1f;
                wasSplitWrap = false;
            }
            shootCue.Hide();
            engageNode.gameObject.SetActive(true);

            bool onScreen = MarkerPoint(primary, camera, known.AsVector3(), out var p);
            bool newPrimary = priorPrimary != primary;
            if (newPrimary || wasFallback != fallback)
            {
                priorPrimary = primary;
                wasFallback = fallback;
                engageStamp = -1f;
                Plugin.Log.LogInfo($"ARGUS lock card: {(fallback ? "identity" : "full")}, adaptive={ArgusOptions.Compact}");
            }
            if (!notedJam && hud.jamAccumulation > 0f)
            {
                notedJam = true;
                Plugin.Log.LogInfo("ARGUS: native HUD marker distortion active during lock");
            }
            if (fallback)
            {
                // A lock can precede the portal data. Never borrow another contact's details.
                var w = station != null ? station.WeaponInfo : null;
                c = new ArgusEngage.Card {
                    Target = primary.definition != null ? primary.definition.code : primary.unitName,
                    Weapon = w != null ? w.shortName : null,
                    Ammo = station != null ? station.Ammo : -1,
                    Distance = Vector3.Distance(known.AsVector3(), aircraft.GlobalPosition().AsVector3()),
                    Stamp = Mathf.Floor(Time.time * 10f) * .1f
                };
            }
            shot = offenceQuiet ? default : bus.Judge(aircraft, primary, known.AsVector3(), c, station != null ? station.WeaponInfo : null);
            var frameColor = shot.Word == ShotWord.TrackLost || shot.Word == ShotWord.LaserLost ? ArgusStyle.Alert
                : ShotRules.Holds(shot.Word) || shot.Word == ShotWord.Support || shot.Word == ShotWord.RadarQuiet ? ArgusStyle.Caution
                : shot.Word != ShotWord.None ? ArgusStyle.Normal : ReadinessColor(c.Readiness);
            var held = station != null && station.WeaponInfo != null ? station.WeaponInfo.weaponPrefab : null;
            shotQuiet = aircraft.radar != null && !aircraft.radar.activated && held != null && held.GetComponent<SARHSeeker>() == null;
            int key = (shotQuiet ? 100000 : 0) + (int)shot.Word * 1000 + Mathf.CeilToInt(shot.Seconds)
                + (shot.Cut.Found ? 200000 + (int)shot.Cut.Course * 1000000 + (int)shot.Cut.Seconds * 100 + (shot.Cut.Climb ? 50 : 0) : 0);
            CollectLocks(aircraft, camera, primary);
            primaryGroup = onScreen ? layout.IncludePrimary(p) : -1;
            int packed = onScreen && ArgusOptions.Markers ? layout.Size(primaryGroup) - 1 : 0;

            if (c.Stamp != engageStamp || onScreen != engageWasOnScreen || packed != packedLocks || key != shotKey)
            {
                shotKey = key;
                engageStamp = c.Stamp;
                engageWasOnScreen = onScreen;
                packedLocks = packed;
                string oldStore = engageStore.text;
                bool hadFlight = engageLines[3].enabled;
                if (fallback)
                {
                    engageHeader.text = (c.Target ?? "TGT") + "  " + ArgusStyle.Distance(c.Distance);
                    engageStore.text = FormatStore(c.Weapon, c.Ammo);
                    for (int i = 0; i < engageLines.Length; i++) Set(i, null, ArgusStyle.Normal);
                }
                else Fill(c, onScreen);
                Answer(c);
                if (packed > 0) engageHeader.text += "  +" + packed;
                Set(3, FlightLabel(bus, c.Seen, out var flightColor), flightColor);
                if (oldStore != engageStore.text) storeAt = now;
                if (!hadFlight && engageLines[3].enabled) flightAt = now;
            }

            if (engageNode.GetSiblingIndex() != root.childCount - 1) engageNode.SetAsLastSibling();
            engageHeader.enabled = !onScreen || !HuntsmanPhysicalHud.NativeIdentity(primary);
            if (!HuntsmanPhysicalHud.Active && onScreen && engageHeader.isActiveAndEnabled && stockInfo?.GetValue(hud) is Graphic native && native != null)
            {
                suppressed = native;
                previousAlpha = native.canvasRenderer.GetAlpha();
                native.canvasRenderer.SetAlpha(0f);
            }
            if (shot.Cut.Found)          // where to point the nose for the clear shot
            {
                shootCue.Begin(HeadingPoint(camera, shot.Cut.Course), ArgusStyle.Guide, "CLEAR SHOT");
                shootCue.Line(new Vector2(-12, 6), new Vector2(0, -4), ArgusStyle.Guide, 2f);
                shootCue.Line(new Vector2(12, 6), new Vector2(0, -4), ArgusStyle.Guide, 2f);
                shootCue.End();
            }
            // The answer and the weapon under the icon, distance above; the side details only when looking at the target.
            float age = now - acquiredAt;
            bool looking = onScreen && Vector3.Angle(camera.transform.forward, TalosBus.LocalPosition(known.AsVector3()) - camera.transform.position) < LookDeg;
            if (onScreen) DrawTargetWrap(p, c, frameColor, 1f, camera, aircraft, age);
            else
            {
                engageWrap.Begin(p, frameColor);
                var dir = p.sqrMagnitude > 1e-4f ? p.normalized : Vector2.up;
                float angle = Mathf.Atan2(-dir.x, dir.y) * Mathf.Rad2Deg;
                engageWrap.Glyph(ArgusSprites.Chevron, Vector2.zero, new Vector2(22f, 22f), angle, frameColor);
                engageWrap.End();
            }
            var at = onScreen ? p : p - (p.sqrMagnitude > 1e-4f ? p.normalized : Vector2.up) * 90f;
            float head = onScreen ? 48f + IconClearance : engageLineH, answer = onScreen ? 48f + IconClearance : 0f;
            layout.Reserved.Add(new UnityEngine.Rect(at.x - 90f, at.y - answer - 2f * engageLineH, 180f, answer + head + 3f * engageLineH));
            engageTextNode.anchoredPosition = at;
            engageHeader.color = frameColor;
            engageStore.color = c.Ammo == 0 ? ArgusStyle.Alert : ArgusStyle.Normal;
            Place(engageHeader, .5f, new Vector2(at.x, Mathf.Min(at.y + head, top - engageLineH)));
            Place(engageStore, .5f, at + new Vector2(0f, -answer - engageLineH));
            Reveal(engageHeader, ArgusWrapMotion.Ease(age, 0f), Vector2.up * 5f, 1f);
            Reveal(engageStore, ArgusWrapMotion.Ease(now - storeAt, .035f), Vector2.down * 5f, c.Ammo == 0 ? 1f : .86f);
            bool left = onScreen && VisorRangeScale.Crosses(at.x + 58f + IconClearance, engageLines[2].preferredWidth);
            for (int i = 0; i < engageLines.Length; i++)
            {
                var line = engageLines[i];
                bool wanted = !string.IsNullOrEmpty(line.text) && (i == 0 || looking);
                line.enabled = wanted;
                if (!wanted) continue;
                if (i == 0) Place(line, .5f, new Vector2(0f, -answer));
                else if (i == 3) Place(line, .5f, new Vector2(0f, -answer - 2f * engageLineH));
                else if (left) Place(line, 1f, new Vector2(-44f - IconClearance, i == 1 ? engageLineH : -engageLineH));
                else Place(line, i == 1 ? 1f : 0f, new Vector2(i == 1 ? -44f - IconClearance : 58f + IconClearance, 0f));
                Reveal(line, ArgusWrapMotion.Ease(age, .025f * i), Vector2.zero, i == 0 || i == 3 ? 1f : .9f);
            }
        }

        void Place(TextMeshProUGUI label, float pivotX, Vector2 at)
        {
            var rect = label.rectTransform;
            rect.pivot = new Vector2(pivotX, .5f);
            label.alignment = pivotX == .5f ? TextAlignmentOptions.Center : pivotX > .5f ? TextAlignmentOptions.Right : TextAlignmentOptions.Left;
            rect.anchoredPosition = at;
        }

        // The answer takes the verdict line. What stops a shot outright (no ammo, can't turn, range) stays as it was.
        void Answer(in ArgusEngage.Card c)
        {
            var word = shot.Word;
            if (word == ShotWord.None) return;
            string now = engageLines[0].enabled ? engageLines[0].text : null;
            string text = null;
            var color = ArgusStyle.Normal;
            switch (word)
            {
                case ShotWord.Shoot: if (now == "IN RANGE") text = shotQuiet ? "SHOOT  SILENT" : "SHOOT"; break;
                case ShotWord.TrackLost: text = "TRACK LOST"; color = ArgusStyle.Alert; break;
                case ShotWord.LaserLost: text = "LASE TARGET"; color = ArgusStyle.Alert; break;
                case ShotWord.RadarQuiet: text = "EMITTER SILENT"; color = ArgusStyle.Caution; break;
                case ShotWord.NotLased: text = NoShot + "NOT LASED"; color = ArgusStyle.Caution; break;
                case ShotWord.NoLaser: text = NoShot + "NO DESIGNATOR"; color = ArgusStyle.Caution; break;
                case ShotWord.OffNose: text = NoShot + "OFF BORESIGHT"; color = ArgusStyle.Caution; break;
                case ShotWord.Support: text = supportWords[Mathf.Clamp(Mathf.CeilToInt(shot.Seconds), 0, supportWords.Length - 1)]; color = ArgusStyle.Caution; break;
                case ShotWord.Free: text = "COLD OK"; break;
                case ShotWord.Hit: text = "HIT"; break;
                case ShotWord.Again: text = "REATTACK"; break;
                case ShotWord.Pop: text = "POP"; break;
                case ShotWord.Notching: text = NoShot + "TGT NOTCHING"; color = ArgusStyle.Caution; break;
                case ShotWord.LowClutter: text = NoShot + "TGT IN CLUTTER"; color = ArgusStyle.Caution; break;
                case ShotWord.Jamming: text = NoShot + "TGT JAMMING"; color = ArgusStyle.Caution; break;
                case ShotWord.Faint: text = NoShot + "WEAK RETURN"; color = ArgusStyle.Caution; break;
                case ShotWord.Masked: text = NoShot + "TGT MASKED"; color = ArgusStyle.Caution; break;
                case ShotWord.HeadOn: text = NoShot + "HOT ASPECT"; color = ArgusStyle.Caution; break;
            }
            if (text != null && shot.Cut.Found)        // HOLD FIRE becomes what to do about it
                text = text.Replace(NoShot, "") + "  FLY " + (ArgusRules.Degrees(shot.Cut.Course) % 360).ToString("000")
                    + (shot.Cut.Climb ? " UP" : "") + " " + Mathf.CeilToInt(shot.Cut.Seconds) + "s";
            if (text != null) Set(0, text, color);
        }

        const string NoShot = "HOLD FIRE  ";
        static readonly string[] supportWords = SupportWords();

        static string[] SupportWords()
        {
            var words = new string[100];
            for (int i = 0; i < words.Length; i++) words[i] = "SUPPORT " + i + "s";
            return words;
        }

        static string FormatStore(string weapon, int ammo)
        {
            string name = string.IsNullOrEmpty(weapon) ? "--" : weapon;
            if (ammo == 0) return "SEL " + name + "  EMPTY";
            if (ammo > 0) return "SEL " + name + "  x" + ammo;
            return "SEL " + name;
        }

        static int PhaseRank(OrdnanceRules.Phase phase)
        {
            switch (phase)
            {
                case OrdnanceRules.Phase.Support: return 6;
                case OrdnanceRules.Phase.Datalink: return 5;
                case OrdnanceRules.Phase.Search: return 4;
                case OrdnanceRules.Phase.Active: return 3;
                case OrdnanceRules.Phase.Heat: return 2;
                case OrdnanceRules.Phase.Guided: return 1;
                default: return 0;
            }
        }

        // Only use the game's current ARGUS shot rows for this particular contact.
        static string FlightLabel(TalosBus bus, bool seen, out Color color)
        {
            color = ArgusStyle.Normal;
            if (!seen) return null;
            int count = 0;
            float first = float.PositiveInfinity;
            string name = null;
            var bestPhase = OrdnanceRules.Phase.Lost;
            int bestRank = -1;
            for (int i = 0; i < bus.Ordnance.Count; i++)
            {
                var shot = bus.Ordnance[i];
                if (shot.Target != bus.Shoot.Target || shot.Missile == null || shot.Missile.disabled) continue;
                if (count++ == 0) name = shot.Name;
                if (shot.Tti >= 0f && shot.Tti < first) first = shot.Tti;
                int rank = PhaseRank(shot.Phase);
                if (rank > bestRank) { bestRank = rank; bestPhase = shot.Phase; }
            }
            if (count == 0) return bus.LockedAway;
            if (bestPhase == OrdnanceRules.Phase.Lost)
            {
                color = ArgusStyle.Alert;
                return count == 1 ? (name ?? "MSL") + " LOST" : count + " LOST";
            }
            if (bestPhase == OrdnanceRules.Phase.Support) color = ArgusStyle.Caution;
            string eta = float.IsInfinity(first) ? "--" : first < 1f ? "<1S" : Mathf.CeilToInt(first) + "S";
            bool tagged = bestPhase == OrdnanceRules.Phase.Active || bestPhase == OrdnanceRules.Phase.Datalink
                || bestPhase == OrdnanceRules.Phase.Search || bestPhase == OrdnanceRules.Phase.Support;
            string tag = tagged ? OrdnanceRules.Word(bestPhase) : null;
            if (count == 1)
                return tag != null ? (name ?? "MSL") + " " + tag + "  " + eta : (name ?? "MSL") + " AWAY  " + eta;
            return tag != null ? count + " AWAY  " + tag + "  " + eta : count + " AWAY  " + eta;
        }

        void DrawTargetWrap(Vector2 p, in ArgusEngage.Card c, Color color, float side, Camera camera, Aircraft aircraft, float age)
        {
            engageWrap.Begin(p, color);
            // 4 crisp outer corner brackets framing the locked target cleanly outside the stock diamond.
            float expand = ArgusWrapMotion.BracketExpand(age);
            // The shape says it without the word: wide corners hold, corners snapped in shoot.
            bool likely = shot.Word == ShotWord.Pop || (shot.Word == ShotWord.Shoot || shot.Word == ShotWord.Again)
                && c.Readiness == EngageRules.Readiness.Ready;
            float half0 = ShotRules.Holds(shot.Word) ? HoldHalf
                : likely ? Mathf.Lerp(HoldHalf, ShootHalf, (Time.time - shot.Since) / 0.15f) : WrapHalf;
            float h = half0 + expand + IconClearance, leg = WrapCorner;
            bool noEscapeReady = c.IsMissile && c.Readiness == EngageRules.Readiness.Ready && c.Ammo != 0
                && c.RNe > 0f && c.Distance <= c.RNe && c.Distance >= c.RMin;
            float stroke = noEscapeReady ? 2.2f : 2.0f;
            engageWrap.Line(new Vector2(-h, h), new Vector2(-h + leg, h), color, stroke);
            engageWrap.Line(new Vector2(-h, h), new Vector2(-h, h - leg), color, stroke);
            engageWrap.Line(new Vector2(h, h), new Vector2(h - leg, h), color, stroke);
            engageWrap.Line(new Vector2(h, h), new Vector2(h, h - leg), color, stroke);
            engageWrap.Line(new Vector2(-h, -h), new Vector2(-h + leg, -h), color, stroke);
            engageWrap.Line(new Vector2(-h, -h), new Vector2(-h, -h + leg), color, stroke);
            engageWrap.Line(new Vector2(h, -h), new Vector2(h - leg, -h), color, stroke);
            engageWrap.Line(new Vector2(h, -h), new Vector2(h, -h + leg), color, stroke);
            if (shot.Word == ShotWord.Support || shot.Word == ShotWord.Free)     // the ring drains while we must keep the radar on it
                engageWrap.Glyph(ArgusSprites.Ring, Vector2.zero, new Vector2(42f, 42f), 0f, color, radial: true,
                    fill: shot.Word == ShotWord.Free ? 1f : Mathf.Max(0.04f, shot.Fill));
            if (shot.Word == ShotWord.Hit)
            {
                engageWrap.Line(new Vector2(-16f, -16f), new Vector2(16f, 16f), color, 3f);
                engageWrap.Line(new Vector2(-16f, 16f), new Vector2(16f, -16f), color, 3f);
            }
            if (likely || noEscapeReady && !ShotRules.Holds(shot.Word))
            {
                var accent = color; accent.a *= 0.8f;
                float ih = h - 5f;
                engageWrap.Line(new Vector2(-ih, ih), new Vector2(-ih + 4.5f, ih - 4.5f), accent, 1.8f);
                engageWrap.Line(new Vector2(ih, ih), new Vector2(ih - 4.5f, ih - 4.5f), accent, 1.8f);
                engageWrap.Line(new Vector2(-ih, -ih), new Vector2(-ih + 4.5f, -ih + 4.5f), accent, 1.8f);
                engageWrap.Line(new Vector2(ih, -ih), new Vector2(ih - 4.5f, -ih + 4.5f), accent, 1.8f);
            }

            // Integrated DLZ range rail attached to the wrap side (shows even when OUT so pilot sees closure into RMax).
            if (c.IsMissile && c.RMax > 0f)
            {
                float rx = side * (WrapRailX + IconClearance + expand * 0.45f);
                float scale = Mathf.Max(c.RMax * 1.2f, c.Distance * 1.1f);
                var thin = color; thin.a *= 0.34f;
                engageWrap.Line(new Vector2(rx, -WrapRailHalf), new Vector2(rx, WrapRailHalf), thin, 1.4f);
                float yMin = WrapRailY(c.RMin, scale), yNe = WrapRailY(c.RNe, scale), yMax = WrapRailY(c.RMax, scale), y = WrapRailY(c.Distance, scale);
                float tickDir = -side;
                if (c.RMax > c.RNe && c.RNe > 0f)
                {
                    var maxBand = color; maxBand.a *= 0.34f;
                    engageWrap.Line(new Vector2(rx + tickDir * 2.2f, yNe), new Vector2(rx + tickDir * 2.2f, yMax), maxBand, 2.0f);
                }
                if (c.RNe > c.RMin)
                {
                    var neBand = color; neBand.a *= 0.78f;
                    engageWrap.Line(new Vector2(rx + tickDir * 3f, yMin), new Vector2(rx + tickDir * 3f, yNe), neBand, 4.4f);
                    engageWrap.Line(new Vector2(rx + tickDir * 5.5f, yNe), new Vector2(rx, yNe), color, 1.6f);
                }
                engageWrap.Line(new Vector2(rx + tickDir * 6f, yMin), new Vector2(rx, yMin), color, 1.8f);
                engageWrap.Line(new Vector2(rx + tickDir * 6f, yMax), new Vector2(rx, yMax), color, 1.8f);
                bool inRange = c.Distance >= c.RMin && c.Distance <= c.RMax;
                bool inNe = inRange && c.RNe > 0f && c.Distance <= c.RNe;
                var caretColor = inRange ? color : ArgusStyle.Caution;
                float caretSize = inNe ? 11f : 10f;
                engageWrap.Glyph(ArgusSprites.Caret, new Vector2(rx + side * 5.5f, y), new Vector2(caretSize, caretSize), side > 0f ? 180f : 0f, caretColor);
            }

            // Nose-pull cue tick on the bracket rim when target is outside weapon launch limits.
            if (c.OffDeg > c.LimitDeg && aircraft != null)
            {
                var noseLocal = camera.transform.InverseTransformDirection(aircraft.transform.forward);
                var pullDir = new Vector2(noseLocal.x, noseLocal.y);
                if (pullDir.sqrMagnitude > 1e-4f)
                {
                    pullDir.Normalize();
                    float pullAngle = Mathf.Atan2(-pullDir.x, pullDir.y) * Mathf.Rad2Deg;
                    engageWrap.Glyph(ArgusSprites.Caret, pullDir * (h + 7f), new Vector2(11f, 11f), pullAngle, ArgusStyle.Caution);
                }
            }
            engageWrap.End();
        }

        static float WrapRailY(float range, float scale) =>
            -WrapRailHalf + 2f * WrapRailHalf * Mathf.Clamp01(range / Mathf.Max(1f, scale));

        void Fill(in ArgusEngage.Card c, bool onScreen)
        {
            // No degree sign (Brass Mono lacks it). Compact, high-contrast tactical readout.
            string targetId = string.IsNullOrEmpty(c.Target) ? "TGT" : c.Target;
            string dist = ArgusStyle.Distance(c.Distance);
            float pull = EngageRules.PullDeg(c.OffDeg, c.LimitDeg);
            string need = EngageRules.Word(c.Need);

            engageHeader.text = targetId + "  " + dist;
            engageStore.text = FormatStore(c.Weapon, c.Ammo);

            // Line 0: Immediate launch-zone / blocking verdict.
            if (c.Ammo == 0)
                Set(0, "NO AMMO", ArgusStyle.Alert);
            else if (need != null)
                Set(0, need, c.Need == EngageRules.Need.NotSeen ? ArgusStyle.Caution : ArgusStyle.Alert);
            else if (c.IsMissile && c.Turn == EngageRules.Turn.No)
                Set(0, "NO SOLUTION", ArgusStyle.Alert);
            else if (c.IsMissile && c.RMax > 0f && c.Distance < c.RMin)
                Set(0, "MIN RANGE", ArgusStyle.Caution);
            else if (c.IsMissile && c.RMax > 0f && c.Distance > c.RMax)
                Set(0, "OUT  +" + ArgusStyle.Distance(c.Distance - c.RMax), ArgusStyle.Caution);
            else if (c.IsMissile && c.RNe > 0f && c.Distance <= c.RNe)
                Set(0, pull > 0.5f ? "NO ESCAPE  PULL " + Mathf.RoundToInt(pull) : "SHOOT  NO ESCAPE",
                    pull > 0.5f ? ArgusStyle.Caution : ArgusStyle.Normal);
            else if (pull > 0.5f)
                Set(0, "PULL " + Mathf.RoundToInt(pull), ArgusStyle.Caution);
            else
                Set(0, "IN RANGE", ArgusStyle.Normal);

            // Line 1: Off-boresight angle / limit, and missile turn feasibility.
            string line1 = "OFF " + Mathf.RoundToInt(c.OffDeg) + "/" + Mathf.RoundToInt(c.LimitDeg);
            if (c.IsMissile && c.Turn == EngageRules.Turn.No)
            {
                if (pull > 0.5f)
                    line1 += "  PULL " + Mathf.RoundToInt(pull);
                else if (!float.IsNaN(c.TurnNeeds) && c.TurnNeeds > 0f)
                    line1 += "  MIN " + ArgusStyle.Distance(c.TurnNeeds);
            }
            else if (c.IsMissile && c.Turn != EngageRules.Turn.No)
            {
                if (c.Turn == EngageRules.Turn.Tight && !float.IsNaN(c.TurnSeconds))
                    line1 += "  TIGHT " + c.TurnSeconds.ToString("0.0") + "S";
                else
                {
                    string turn = EngageRules.Word(c.Turn);
                    if (turn != null) line1 += "  " + turn;
                }
            }
            Color c1 = c.Turn == EngageRules.Turn.No ? ArgusStyle.Alert
                : (pull > 0.5f || c.Turn == EngageRules.Turn.Tight) ? ArgusStyle.Caution : ArgusStyle.Normal;
            Set(1, line1, c1);

            // Line 2: Target kinematics (air: aspect, closure, altitude, RDR) or surface emitter/motion.
            if (onScreen && c.IsAir && c.Seen)
            {
                string asp = EngageRules.AspectWord(c.Aspect) ?? "";
                int vc = Mathf.RoundToInt(c.Closure);
                string vcStr = vc >= 0 ? "+" + vc : vc.ToString();
                string alt = ArgusStyle.Distance(Mathf.Max(0f, c.Altitude));
                string line2 = (asp.Length > 0 ? asp + " " : "") + vcStr + "\nALT " + alt;
                Set(2, line2, ArgusStyle.Normal);
            }
            else if (onScreen && !c.IsAir && c.Seen)
            {
                if (c.Emitting)
                    Set(2, c.TargetSpeed >= 3f ? "RADAR ON  MOV" : "RADAR ON", ArgusStyle.Caution);
                else if (c.TargetSpeed >= 3f)
                    Set(2, "MOVING  " + Mathf.RoundToInt(c.TargetSpeed) + " M/S", ArgusStyle.Normal);
                else
                    Set(2, null, ArgusStyle.Normal);
            }
            else Set(2, null, ArgusStyle.Normal);
        }

        void Set(int line, string text, Color color)
        {
            var t = engageLines[line];
            if ((line == 1 || line == 2) && text != null) text = text.Replace("  ", "\n");      // short stacked side lines
            t.text = text;
            t.color = color;
            t.enabled = !string.IsNullOrEmpty(text);
        }

        // An H by a missile: Hades can reach it (green); boxed: lasing it now; amber: in reach but low on charge; amber with a
        // slash: in range but masked by the airframe (roll to clear it). No mark: out of the laser's reach, or Hades off.
        static void HadesMark(Cue cue, Vector2 at, TalosThreat threat, TalosHadesStatus hades)
        {
            if (hades == TalosHadesStatus.Off) return;
            bool lasing = threat.HadesLasing, reach = threat.HadesInReach || lasing;
            if (!reach && !threat.HadesMasked) return;
            var color = !reach || hades == TalosHadesStatus.LowCap ? ArgusStyle.Caution : ArgusStyle.Normal;
            cue.Line(at + new Vector2(-4f, -6f), at + new Vector2(-4f, 6f), color);
            cue.Line(at + new Vector2(4f, -6f), at + new Vector2(4f, 6f), color);
            cue.Line(at + new Vector2(-4f, 0f), at + new Vector2(4f, 0f), color);
            if (lasing)
            {
                cue.Line(at + new Vector2(-9f, 10f), at + new Vector2(9f, 10f), color);
                cue.Line(at + new Vector2(9f, 10f), at + new Vector2(9f, -10f), color);
                cue.Line(at + new Vector2(9f, -10f), at + new Vector2(-9f, -10f), color);
                cue.Line(at + new Vector2(-9f, -10f), at + new Vector2(-9f, 10f), color);
            }
            else if (!reach) cue.Line(at + new Vector2(-8f, -8f), at + new Vector2(8f, 8f), color);
        }
    }
}

