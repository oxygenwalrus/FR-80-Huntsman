using UnityEngine;

namespace NukeOps.NX
{
    // Pilot-assist guides on the visor, one at a time (ArgusGuides.Pick): ground-collision pull-up, missile break, Hades roll,
    // notch window, landing tunnel. Missile threats also carry a closing clock and the countermeasure word when it would work.
    internal sealed partial class ArgusHmd
    {
        Cue pullCue, missileCue, echoCue, statusCue;
        bool statusShown;
        long statusKey;
        string statusLine;
        EchoDecoyDriver echoDisplay;
        readonly Cue[] salvoClocks = new Cue[2];

        // The words beside a missile (DefenceWords.Threat): what the pilot must do, else what the jet is doing about it.
        string MissileWords(TalosBus bus, Missile missile, float timeToGo, out string detail)
        {
            detail = null;
            for (int i = 0; bus != null && missile != null && i < bus.LadderCount; i++)
            {
                if (bus.LadderMissile(i) != missile) continue;
                ref readonly var inbound = ref bus.LadderIncoming(i);
                var call = bus.LadderCall(i);
                return DefenceWords.Threat(inbound, call, DefenceWords.Press(inbound, call, autoPress, hasFlares, hasJammer), buttonNow, buttonSet, out detail);
            }
            return CueWord(OffLadderCue(missile, timeToGo)) ?? DefenceWords.Missile;
        }
        bool autoPress;                         // ARGUS presses the countermeasure button itself now
        Decoy buttonNow;                        // what the button is doing
        Decoy? buttonSet;                       // and what it is set to (ArgusAutoCm.Picked)
        float nextStores;
        bool hasFlares = true, hasJammer;
        ArgusGuides.GuideKind topGuide;
        readonly Vector3[] recovery = new Vector3[8];
        readonly Vector3[] approach = new Vector3[ArgusGuides.TrackGates];
        float nextGround;
        bool pullUp, terrainCaution;
        Aircraft glassOwner;
        PilotGlass glass;

        PilotGlass Glass(Aircraft aircraft)
        {
            if (!ReferenceEquals(aircraft, glassOwner))
            {
                glassOwner = aircraft;
                glass = aircraft != null ? aircraft.GetComponent<PilotGlass>() : null;
            }
            return glass;
        }

        // ---- Ground collision (10 Hz) ----

        // The recovery path (reaction, roll wings level, pull at 0.8 of the G limit) cast against terrain and water, as the game's
        // TerrainWarningSystem casts its look-ahead (statics layer, water plane). PULL UP when starting now would just clear;
        // TERRAIN two seconds earlier. Quiet with the gear down near the ground: the approach itself would trip it.
        void CheckGround(Aircraft aircraft)
        {
            if (Time.time < nextGround) return;
            nextGround = Time.time + 0.1f;
            pullUp = terrainCaution = false;
            if (aircraft == null || aircraft.rb == null || aircraft.speed < 40f) return;
            if (aircraft.gearDeployed && aircraft.radarAlt < 200f) return;
            var tf = aircraft.transform;
            float bank = ArgusGuides.Bank(tf.right, tf.up);
            var parameters = aircraft.GetAircraftParameters();
            float limit = parameters != null ? parameters.aircraftGLimit : 9f;
            float pull = ArgusGuides.PullG(aircraft.speed, limit, parameters != null ? parameters.landingSpeed : 0f);
            // The path starts at the aircraft (a cast from under the ground misses it); each point must keep the clearance above
            // terrain and water.
            var start = tf.position;
            float clearance = ArgusGuides.ClearanceFor(aircraft.radarAlt) + aircraft.maxRadius;
            var velocity = aircraft.rb.velocity;
            pullUp = Hits(ArgusGuides.RecoveryPath(start, velocity, bank, pull, 0f, recovery), clearance);
            if (!pullUp) terrainCaution = Hits(ArgusGuides.RecoveryPath(start, velocity, bank, pull, ArgusGuides.CautionLead, recovery), clearance);
        }

        bool Hits(int count, float clearance)
        {
            var water = Datum.WaterPlane();
            var down = Vector3.down * clearance;
            for (int i = 1; i < count; i++)
            {
                var p = recovery[i];
                if (!water.GetSide(p + down)) return true;
                if (Physics.Linecast(recovery[i - 1], p, PhysicsLayers.StaticsMask)) return true;
                if (Physics.Linecast(p, p + down, PhysicsLayers.StaticsMask)) return true;
            }
            return false;
        }

        // ---- Missiles ----

        // The missile closing soonest, and its defence cue from the game's seeker rules.
        bool UrgentMissile(TalosBus bus, TalosState talos, Aircraft aircraft, out TalosThreat threat, out ArgusGuides.DefenceCue cue)
        {
            threat = default;
            cue = ArgusGuides.DefenceCue.None;
            float best = float.PositiveInfinity;
            for (int i = 0; i < talos.Count; i++)
            {
                var t = bus.Threat(i);
                if (!(t.Unit is Missile missile) || missile == null) continue;
                if (missile == bus.LadderBreak)
                {
                    threat = t;
                    cue = ArgusGuides.DefenceCue.Break;
                    return true;
                }
                if (!(t.TimeToGo < best)) continue;
                best = t.TimeToGo;
                threat = t;
            }
            if (!(threat.Unit is Missile urgent) || urgent == null) return false;
            if (!LadderCue(bus, urgent, out cue)) cue = OffLadderCue(urgent, threat.TimeToGo);
            return true;
        }

        // Off the ladder: it no longer points at us (decoyed, overshooting: nothing to press, never BREAK; bench: a jammed SAM
        // flying past called BREAK), or the ladder is full.
        ArgusGuides.DefenceCue OffLadderCue(Missile missile, float timeToGo)
        {
            var aircraft = storesOf;
            if (missile == null || aircraft == null || Vector3.Angle(missile.transform.forward,
                    aircraft.GlobalPosition().AsVector3() - missile.GlobalPosition().AsVector3()) >= 50f) return ArgusGuides.DefenceCue.None;
            return ArgusGuides.MissileCue(missile.GetSeekerType(), timeToGo, hasFlares, hasJammer);
        }

        // The ladder has the last word on a missile it answers: no BREAK while the laser burns it, the tow has it or a decoy is
        // working, and the flare / jam word when the ladder asks for them or the pilot must press.
        bool LadderCue(TalosBus bus, Missile missile, out ArgusGuides.DefenceCue cue)
        {
            cue = ArgusGuides.DefenceCue.None;
            if (bus == null) return false;
            for (int i = 0; i < bus.LadderCount; i++)
            {
                if (bus.LadderMissile(i) != missile) continue;
                var call = bus.LadderCall(i);
                if (call.Effect == Effect.Beaten || call.Effect == Effect.Working) return true;
                // With the automatic countermeasures off the ladder never asks for flares or the jammer; the pilot still needs the word.
                var press = DefenceWords.Press(bus.LadderIncoming(i), call, autoPress, hasFlares, hasJammer);
                if ((call.Do & Act.Break) != 0) cue = ArgusGuides.DefenceCue.Break;
                else if (press == Decoy.Flare || ((call.Do & Act.Flares) != 0 && hasFlares)) cue = ArgusGuides.DefenceCue.Flare;
                else if (press == Decoy.Jam || ((call.Do & Act.Jam) != 0 && hasJammer)) cue = ArgusGuides.DefenceCue.Jam;
                return true;
            }
            return false;
        }

        // What we can defend with, once a second. No flare ejector found is treated as unknown (cue allowed); a jammer must be there.
        Aircraft storesOf;
        void CheckStores(Aircraft aircraft)
        {
            storesOf = aircraft;
            autoPress = ArgusAutoCm.Automatic(aircraft);
            buttonNow = ArgusAutoCm.Pressed(aircraft);
            buttonSet = ArgusAutoCm.Picked(aircraft);
            if (Time.time < nextStores || aircraft == null) return;
            nextStores = Time.time + 1f;
            var flares = TalosBus.FindPartComponents<FlareEjector>(aircraft);
            hasFlares = flares.Length == 0;
            foreach (var f in flares) hasFlares |= f.ammo > 0;
            hasJammer = TalosBus.FindPartComponents<RadarJammer>(aircraft).Length > 0;
        }

        // The urgent missile, on screen: a ring that empties as it closes around the game's own marker, and the decoy word.
        // Off screen its edge chevron carries the same ring (DrawThreat).
        void DrawMissileClock(Cue missileCue, Camera camera, TalosThreat threat, ArgusGuides.DefenceCue cue)
        {
            if (!threat.Positioned || float.IsInfinity(threat.TimeToGo) || !Project(camera, threat.Position, out var p)) return;
            var color = cue == ArgusGuides.DefenceCue.None ? ArgusStyle.Caution : ArgusStyle.Alert;
            string word = MissileWords(TalosBus.Local, threat.Unit as Missile, threat.TimeToGo, out string detail);
            // Avoid triple "BREAK" when the boresight BREAK cue is already on screen: the button to press takes its place.
            if (word == DefenceWords.Break && topGuide == ArgusGuides.GuideKind.Break) { word = detail; detail = null; }
            bool diverted = echoDisplay && echoDisplay.Holding(threat.Unit as Missile);
            if (!diverted && detail == DefenceWords.DecoyHasIt) detail = null;       // assessed as caught, but its seeker has not turned yet
            // Red is an order. What the jet does by itself is amber.
            if (word == DefenceWords.Flaring || word == DefenceWords.Jamming) color = ArgusStyle.Caution;
            missileCue.Begin(p, color, word, detail);
            if (diverted) missileCue.Detail.color = Color.cyan;
            Clock(missileCue, ArgusGuides.Clock(threat.TimeToGo), 30f, color);
            HadesMark(missileCue, new Vector2(42f, 22f), threat, TalosBus.Local != null ? TalosBus.Local.Talos.Hades : TalosHadesStatus.Off);
            missileCue.End();
        }

        // Pick the one 3D guide (pull-up, break, Hades roll, notch, landing) and draw the pull-up / break / landing ones.
        // Hades roll and notch are drawn by DrawDefence when they win; a guide that loses keeps its text line only
        // (the Hades pill, the game's own notch box, the recovery page).
        ArgusGuides.GuideKind PickGuide(TalosBus bus, TalosState talos, Aircraft aircraft, bool masked, bool notch,
            out TalosThreat missile, out ArgusGuides.DefenceCue defence)
        {
            CheckGround(aircraft);
            CheckStores(aircraft);
            UrgentMissile(bus, talos, aircraft, out missile, out defence);
            var g = Glass(aircraft);
            bool landing = ApproachReady(g, aircraft, out _, out _, out _);
            return topGuide = ArgusGuides.Pick(pullUp, defence == ArgusGuides.DefenceCue.Break && missile.Positioned,
                masked && aircraft != null, notch, landing);
        }

        void DrawAssist(Camera camera, Aircraft aircraft, TalosThreat missile, ArgusGuides.DefenceCue defence)
        {
            pullCue.Hide();
            missileCue.Hide();
            echoCue.Hide();
            echoDisplay=null;
            if(aircraft && ArgusOptions.MissileCues && EchoDecoy.On &&
                EchoDecoy.ByAircraft.TryGetValue(aircraft,out echoDisplay) && echoDisplay)
            {
                string state=statusShown ? null : echoDisplay.Status;      // the defence line says it during an attack
                if(state!=null)
                {
                    var tint=echoDisplay.Closing>echoDisplay.Held ? ArgusStyle.Caution :
                        echoDisplay.Held>0 ? Color.cyan : ArgusStyle.Normal;
                    echoCue.Begin(TextAt(echoCue,-.49f),tint,state);
                    echoCue.End();
                }
            }
            foreach (var clock in salvoClocks) clock.Hide();
            if (aircraft == null) return;
            var tf = aircraft.transform;
            if (topGuide == ArgusGuides.GuideKind.PullUp || topGuide == ArgusGuides.GuideKind.Break || topGuide == ArgusGuides.GuideKind.Landing
                || terrainCaution)
                defenceGroup.gameObject.SetActive(true);        // safety cues are not held back by the cue limit
            switch (topGuide)
            {
                case ArgusGuides.GuideKind.PullUp when ArgusOptions.GroundWarnings:
                    DrawPull(camera, tf, -ArgusGuides.Bank(tf.right, tf.up), "PULL UP", ArgusStyle.Alert, 3, true);
                    break;
                case ArgusGuides.GuideKind.Break when ArgusOptions.MissileCues:
                    var local = tf.InverseTransformPoint(TalosBus.LocalPosition(missile.Position));
                    DrawPull(camera, tf, ArgusGuides.BreakRoll(local), "BREAK", ArgusStyle.Alert, 3, true);
                    break;
                case ArgusGuides.GuideKind.Landing when ArgusOptions.Guides:
                    var g = Glass(aircraft);
                    if (ApproachReady(g, aircraft, out var distance, out var axis, out var touchdown))
                        DrawApproach(camera, aircraft, g, distance, axis, touchdown);
                    break;
            }
            if (ArgusOptions.GroundWarnings && terrainCaution && topGuide != ArgusGuides.GuideKind.PullUp && topGuide != ArgusGuides.GuideKind.Break)
                DrawPull(camera, tf, -ArgusGuides.Bank(tf.right, tf.up), "TERRAIN", ArgusStyle.Caution, 1, false);   // chevron toward the sky
            if (!ArgusOptions.MissileCues || missile.Unit == null) return;
            DrawMissileClock(missileCue, camera, missile, defence);
            var bus = TalosBus.Local;
            if (bus == null) return;
            int used = 0;
            for (int i = 0; i < bus.LadderCount && used < salvoClocks.Length; i++)
            {
                var other = bus.LadderMissile(i);
                if (other == null || other == missile.Unit || bus.LadderCall(i).Effect == Effect.Beaten) continue;
                for (int j = 0; j < bus.Talos.Count; j++)
                {
                    var t = bus.Threat(j);
                    if (t.Unit != other || !t.Positioned || !Project(camera, t.Position, out _)) continue;
                    DrawMissileClock(salvoClocks[used++], camera, t, LadderCue(bus, other, out var cue) ? cue : OffLadderCue(other, t.TimeToGo));
                    break;
                }
            }
        }

        internal static string CueWord(ArgusGuides.DefenceCue cue) =>
            cue == ArgusGuides.DefenceCue.Flare ? DefenceWords.PressFlares : cue == ArgusGuides.DefenceCue.Jam ? DefenceWords.PressJammer
            : cue == ArgusGuides.DefenceCue.Break ? DefenceWords.Break : null;

        // Smooth antialiased radial closing ring (full at 20 s, empties clockwise as the missile closes).
        static void Clock(Cue cue, float share, float radius, Color color)
        {
            var size = new Vector2(radius * 2f, radius * 2f);
            var track = color; track.a *= 0.18f;
            cue.Glyph(ArgusSprites.Ring, Vector2.zero, size, 0f, track);
            cue.Glyph(ArgusSprites.Ring, Vector2.zero, size, 0f, color, radial: true, fill: Mathf.Max(0.04f, share));
        }

        // ---- The automatic defences in one line ----

        // On the second text line, which nothing else uses in a missile fight; in quiet flight it waits for a free line.
        void DrawDefenceLine(TalosBus bus, bool lineTaken)
        {
            var s = bus.Defences;
            long key = DefenceWords.StatusKey(s);
            if (statusLine == null || key != statusKey)
            {
                statusKey = key;
                var idle = ArgusStyle.Normal;
                idle.a *= 0.55f;
                statusLine = DefenceWords.Status(s, Hex(ArgusStyle.Normal), Hex(idle), Hex(ArgusStyle.Caution));
            }
            statusCue.Hide();
            if (!statusShown || lineTaken) return;
            statusCue.Begin(TextAt(statusCue, SecondLineY), Color.white, statusLine);
            statusCue.End();
        }

        static string Hex(Color color) => "#" + ColorUtility.ToHtmlStringRGBA(color);

        // ---- Pull-up and break ----

        // Roll to the attitude (guide when a real roll is needed), then pull: sleek tapered chevrons along the lift vector.
        void DrawPull(Camera camera, Transform tf, float roll, string word, Color color, int chevrons, bool rollGuide)
        {
            if (rollGuide && Mathf.Abs(roll) >= 12f) DrawRollGuide(camera, tf, roll, color, 0f);
            var centre = tf.position + tf.forward * ArgusGuides.GuideAhead;
            if (!ToRoot(camera, centre, out var nose) || Mathf.Abs(nose.x) > half.x - 120f || Mathf.Abs(nose.y) > half.y - 120f)
                nose = new Vector2(0f, half.y * 0.12f);
            var lift = camera.transform.InverseTransformDirection(ArgusGuides.Rotate(tf.up, tf.forward, -roll));
            var dir = new Vector2(lift.x, lift.y);
            dir = dir.sqrMagnitude > 1e-4f ? dir.normalized : Vector2.up;
            float angle = Mathf.Atan2(-dir.x, dir.y) * Mathf.Rad2Deg;
            pullCue.Begin(nose, color, word);
            for (int i = 0; i < chevrons; i++)
            {
                var c = color;
                c.a *= Mathf.Lerp(1f, 0.55f, i / (float)Mathf.Max(1, chevrons));
                float sz = Mathf.Lerp(34f, 26f, i / (float)Mathf.Max(1, chevrons));
                pullCue.Glyph(ArgusSprites.Chevron, dir * (50f + 19f * i), new Vector2(sz, sz), angle, c);
            }
            pullCue.End();
        }

        // ---- Own missiles: crank / support / cold ----

        Cue crankCue;

        // CRANK: a caret on the horizon at the heading that keeps the target on the edge of the radar cone, while an ARH is still
        // on datalink. SUPPORT: the caret on the target bearing while a SARH flies. COLD OK: a green line once every ARH is active.
        // With a higher 3D guide up the caret drops to its word on the second line.
        bool DrawOrdnance(TalosBus bus, Camera camera, Aircraft aircraft, bool lineTaken)
        {
            crankCue.Hide();
            if (aircraft == null) return false;
            var ordnance = bus.Ordnance;
            ordnance.Refresh(aircraft);
            if (ordnance.Count == 0 || ordnance.Advice == OrdnanceRules.Advice.None) return false;
            string word = ArgusOrdnance.AdviceWord(ordnance.Advice);
            bool cold = ordnance.Advice == OrdnanceRules.Advice.Cold;
            var target = ordnance.SupportTarget;
            bool horizon = !cold && target != null && (topGuide == ArgusGuides.GuideKind.None || topGuide == ArgusGuides.GuideKind.Landing);
            var color = cold ? ArgusStyle.Normal : ArgusStyle.Guide;
            if (horizon)
            {
                float heading = TalosBus.Heading(aircraft.transform.forward);
                float bearing = TalosBus.Heading(ordnance.SupportPosition - aircraft.GlobalPosition().AsVector3());
                float to = ordnance.Advice == OrdnanceRules.Advice.Crank
                    ? OrdnanceRules.CrankHeading(heading, bearing, ArgusOrdnance.Cone(aircraft)) : bearing;
                crankCue.Begin(HeadingPoint(camera, to), color, word);
                crankCue.Glyph(ArgusSprites.Caret, new Vector2(0f, 6f), new Vector2(12f, 12f), -90f, color);
                crankCue.End();
                return false;
            }
            if (lineTaken) return false;
            crankCue.Begin(TextAt(crankCue, SecondLineY), color, word);
            crankCue.End();
            return true;
        }

        // ---- Shoot cue ----

        Cue shootCue;
        static readonly string[] shootWords = { "SHOOT", "IN RANGE", "OFF BORESIGHT" };   // OrdnanceRules.ShootWord order
        internal const float RailHalf = 30f, RailX = 44f;

        /// <summary>Rail position of a range (root units, + up): the far end of the scale at the top.</summary>
        internal static float RailY(float range, float scale) => -RailHalf + 2f * RailHalf * Mathf.Clamp01(range / Mathf.Max(1f, scale));

        // The locked target's launch zone beside the game's own target box: a rail from the minimum range (bottom) up to past the
        // maximum, ticks at Rmin / Rne / Rmax, a caret at the target's range, and the portal's word. Looking away from the target
        // (off boresight) the cue rides the visor edge pointing at it, so SHOOT shows wherever the pilot is looking. OUT stays
        // on the portal only.
        void DrawShoot(TalosBus bus, Camera camera)
        {
            shootCue.Hide();
            var s = bus.Shoot;
            if (s.Target == null || s.Target.disabled || Time.time > s.Expires || s.Kind < 0 || s.Kind > 2) return;
            // The portal's (known) target position, the same one its ladder uses.
            var color = s.Kind == 2 ? ArgusStyle.Caution : ArgusStyle.Normal;
            if (s.Kind == 1) color.a = 0.7f;
            string word = shootWords[s.Kind];
            if (Project(camera, s.Position, out var p))
            {
                shootCue.Begin(p + new Vector2(RailX, 0f), color, word);
                float scale = Mathf.Max(s.RMax * 1.2f, s.Distance * 1.1f);
                var thin = color;
                thin.a *= 0.45f;
                shootCue.Line(new Vector2(0f, -RailHalf), new Vector2(0f, RailHalf), thin, 1.5f);
                float yMin = RailY(s.RMin, scale), yNe = RailY(s.RNe, scale), yMax = RailY(s.RMax, scale), y = RailY(s.Distance, scale);
                shootCue.Line(new Vector2(-7f, yMin), new Vector2(0f, yMin), color, 1.8f);
                shootCue.Line(new Vector2(-7f, yMax), new Vector2(0f, yMax), color, 1.8f);
                var neBand = color; neBand.a *= 0.72f;
                shootCue.Line(new Vector2(-3.5f, yMin), new Vector2(-3.5f, yNe), neBand, 4.5f);       // shaded no-escape zone
                shootCue.Glyph(ArgusSprites.Caret, new Vector2(6f, y), new Vector2(11f, 11f), 180f, color);
            }
            else
            {
                shootCue.Begin(p, color, word);
                var direction = p.normalized;
                float angle = Mathf.Atan2(-direction.x, direction.y) * Mathf.Rad2Deg;
                shootCue.Glyph(ArgusSprites.Chevron, Vector2.zero, new Vector2(20f, 20f), angle, color);
            }
            shootCue.End();
        }

        // ---- Landing tunnel ----

        bool ApproachReady(PilotGlass g, Aircraft aircraft, out float distance, out Vector3 axis, out Vector3 touchdown)
        {
            distance = 0f;
            axis = Vector3.forward;
            touchdown = Vector3.zero;
            if (g == null || aircraft == null || g.Effective != PilotLayout.LDG || g.LandingThreshold == null || g.LandingEnd == null
                || Time.time >= g.ThresholdExpires) return false;
            var start = g.LandingThreshold.position;
            var along = g.LandingEnd.position - start;
            axis = Vector3.ProjectOnPlane(along, Vector3.up);
            if (axis.sqrMagnitude < 1f) return false;
            axis.Normalize();
            touchdown = start + along.normalized * ArgusGuides.TouchdownOffset(along.magnitude)
                + Vector3.up * (aircraft.definition != null ? aircraft.definition.spawnOffset.y : 0f);
            distance = Vector3.Dot(touchdown - aircraft.transform.position, axis);
            return distance > 300f && distance < 15000f;
        }

        // Gates on the game's glide path in to its touchdown point (the deck of a carrier moves with it); green when on speed.
        void DrawApproach(Camera camera, Aircraft aircraft, PilotGlass g, float distance, Vector3 axis, Vector3 touchdown)
        {
            int n = ArgusGuides.ApproachTrack(touchdown, axis, distance, aircraft.speed, approach);
            var color = g.OnSpeed ? ArgusStyle.Normal : ArgusStyle.Guide;
            var side = Vector3.Cross(Vector3.up, axis).normalized * ArgusGuides.ApproachHalfWidth;
            var up = Vector3.up * (ArgusGuides.ApproachHeight * 0.5f);
            trackCue.Begin(Vector2.zero, color);
            for (int k = 0; k < n && k <= 4; k += 2) Gate(camera, approach[k], side, up, k, color);
            trackCue.End();
        }
    }
}
