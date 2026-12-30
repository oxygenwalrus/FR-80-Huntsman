using System;
using UnityEngine;

namespace NukeOps.NX
{
    // The defence picture (director 2026-12-16: "all these systems to tie in with each and compliment"): one manoeuvre against
    // the most urgent missile the laser is not taking, ground to hide behind, who to shoot back at, missiles defeated, and a SAM
    // ring ahead while we are easy to see.
    public sealed partial class TalosBus
    {
        readonly DefenceRules.Defeats defeats = new DefenceRules.Defeats();
        Aircraft defeatsOwner;
        float nextMask, nextRing, maskHeading, maskSeconds = float.PositiveInfinity, ringKm;
        Missile maskFor;
        readonly DefeatCauses causes = new DefeatCauses();
        readonly System.Collections.Generic.Dictionary<int, Missile> inboundById = new System.Collections.Generic.Dictionary<int, Missile>();
        readonly System.Collections.Generic.List<int> beatenIds = new System.Collections.Generic.List<int>();
        DefeatNote defeatNote;
        internal string DefeatText => defeatNote.Text(Time.time);

        readonly HuntsmanDircm dircm = new HuntsmanDircm();
        readonly Ladder ladder = new Ladder();
        readonly Missile[] inboundSorted = new Missile[Ladder.Max];
        readonly Incoming[] incomingSorted = new Incoming[Ladder.Max];
        readonly Call[] ladderCalls = new Call[Ladder.Max];
        internal int LadderCount { get; private set; }
        internal Missile LadderMissile(int index) => inboundSorted[index];
        internal ref readonly Incoming LadderIncoming(int index) => ref incomingSorted[index];
        internal Call LadderCall(int index) => ladderCalls[index];
        internal Missile LadderBreak { get; private set; }
        internal float RunClearance { get; private set; }
        internal bool RunPartial { get; private set; }
        Act requested;
        bool towSpent;
        float ladderAt, towQuietUntil, adviceAt, adviceStart, adviceGoal, ladderLogAt;
        // The capacitor's recharge as a share per second, learnt while it climbs and the laser is not burning.
        const float DefaultChargeRate = 0.025f;
        float chargeSeen = -1f, chargeSeenAt, chargeRate = DefaultChargeRate;

        float ReadCharge(float now, bool burning)
        {
            var supply = aircraft.GetPowerSupply();
            float charge = supply != null ? supply.GetCharge() : 0f;
            if (chargeSeen < 0f || now < chargeSeenAt) { chargeSeen = charge; chargeSeenAt = now; return charge; }
            float dt = now - chargeSeenAt;
            if (dt < 0.5f) return charge;
            float rate = (charge - chargeSeen) / dt;
            if (!burning && rate > 0.002f) chargeRate = Mathf.Lerp(chargeRate, Mathf.Clamp(rate, 0.005f, 0.1f), 0.3f);
            chargeSeen = charge; chargeSeenAt = now;
            return charge;
        }
        DefenceMove advisedMove;
        Missile advisedFor;
        internal Act LadderActions(Aircraft owner) =>
            owner == defeatsOwner && Time.time - ladderAt <= .35f ? requested : Act.None;

        internal bool LadderSoftKill(Aircraft owner, Missile m, out bool soft)
        {
            soft = false;
            if (owner != defeatsOwner || Time.time - ladderAt > .35f) return false;
            for (int i = 0; i < LadderCount; i++)
            {
                if (inboundSorted[i] != m) continue;
                var call = ladderCalls[i];
                // Preserve the existing HADES pilot override and envelope tests. Move a
                // failing decoy to the front of the laser queue when the laser can help.
                soft = incomingSorted[i].Captured || call.Effect == Effect.Beaten ||
                    (call.Do & Act.Laser) == 0 && (call.Do & (Act.Flares | Act.Jam | Act.Echo | Act.Dircm)) != 0;
                return true;
            }
            return false;
        }

        PilotMove PilotResponse(float heading, float now)
        {
            if (advisedFor == null || advisedMove == DefenceMove.None || now - ladderAt > .35f) return default;
            float error = Mathf.Abs(Mathf.DeltaAngle(heading, adviceGoal));
            return new PilotMove { Advised = true, AdvisedFor = now - adviceAt,
                Flown = error <= 12f || error <= adviceStart - 5f };
        }

        void TrackAdvice(Missile missile, in TalosState state, float heading, float now)
        {
            if (missile != advisedFor || advisedMove != state.Move ||
                Mathf.Abs(Mathf.DeltaAngle(adviceGoal,state.MoveHeading)) > 25f)
            {
                adviceAt = now;
                adviceGoal = state.MoveHeading;
                adviceStart = Mathf.Abs(Mathf.DeltaAngle(heading, adviceGoal));
            }
            advisedFor = missile;
            advisedMove = state.Move;
        }

        void Defence(ref TalosState next, float heading, Vector3 origin)
        {
            float now = Time.time;
            WatchShots(aircraft);
            if (defeatsOwner != aircraft)
            {
                defeatsOwner = aircraft;
                defeats.Clear();
                causes.Clear();
                inboundById.Clear();
                defeatNote.Clear();
                ladder.Clear();
                towSpent = false;
                towQuietUntil = 0;
                advisedFor = null;
                advisedMove = DefenceMove.None;
                ClearJoint();
                maskFor = null;
                chargeSeen = -1f;
                chargeRate = DefaultChargeRate;
            }
            var velocity = aircraft.rb != null ? aircraft.rb.velocity : Vector3.zero;
            var known = aircraft.GetMissileWarningSystem()?.knownMissiles;
#if NXF_HADES
            HadesDefence.ByAircraft.TryGetValue(aircraft, out var driver);
            Transform mount = null;
            // On means it would act; the capacitor is part of the plan (Kit.LaserCharge), not a reason to leave the laser out.
            bool laser = driver != null && driver.ReadTelemetry(out mount, out _);
            float charge = driver != null ? ReadCharge(now, driver.EngagedMissile != null) : 0f;
#endif
            Missile worst = null, shooterFor = null;
            float soonest = float.PositiveInfinity, shooterSoonest = float.PositiveInfinity;
            Array.Clear(inboundSorted, 0, LadderCount);
            LadderCount = trailingCount = 0;
            LadderBreak = null;
            RunClearance = float.PositiveInfinity;
            RunPartial = false;
            requested = Act.None;
            defeats.Begin();
            for (int i = 0; known != null && i < known.Count; i++)
            {
                var missile = known[i];
                if (missile == null || missile.disabled || missile.targetID != aircraft.persistentID) continue;
                var delta = missile.GlobalPosition().AsVector3() - origin;
                float distance = delta.magnitude;
                if (distance <= 0f) continue;
                inboundById[missile.GetInstanceID()] = missile;
                float time = TalosRules.TimeToGo(distance, -Vector3.Dot(delta, missile.transform.forward * missile.speed - velocity) / distance);
                if (float.IsInfinity(time))                      // no longer closing: beaten, unless it is still getting going
                {
                    if (missile.timeSinceSpawn < 6f || missile.EngineOn()) defeats.Incoming(missile.GetInstanceID(), 99f);
                    // Outrun for now, but still after us: a turn for another missile can bring it back.
                    if (trailingCount < trailing.Length && Vector3.Angle(missile.transform.forward, -delta) < 50f) trailing[trailingCount++] = missile;
                    continue;
                }
                defeats.Incoming(missile.GetInstanceID(), time);
                if (time < shooterSoonest && Hostile(missile.owner) && HasWarning(missile.owner)) { shooterSoonest = time; shooterFor = missile; }
                if (float.IsNaN(time) || time < 0f || Vector3.Angle(missile.transform.forward, -delta) >= 50f) continue;
                int at = LadderCount;
                while (at > 0 && incomingSorted[at-1].TimeToGo > time) at--;
                if (at == Ladder.Max) continue;
                if (LadderCount < Ladder.Max) LadderCount++;
                for (int k=LadderCount-1; k>at; --k)
                {
                    incomingSorted[k] = incomingSorted[k-1];
                    inboundSorted[k] = inboundSorted[k-1];
                }
                inboundSorted[at] = missile;
                incomingSorted[at] = new Incoming { Id=missile.GetInstanceID(), TimeToGo=time, OnUs=true,
                    OffNose=Vector3.Angle(aircraft.transform.forward, delta),
                    Notching=Mathf.Abs(Vector3.Dot(delta, velocity))/distance < AutoCmRules.NotchSpeed };
            }

            var kit = LadderCount > 0 ? ArgusAutoCm.Available(aircraft) : default;
            if (LadderCount > 0) kit.DircmFree = dircm.Ready(aircraft);
#if NXF_HADES
            if (LadderCount > 0 && laser)
            {
                kit.LaserCharge = charge;
                kit.LaserRate = chargeRate;
                kit.LaserStart = driver.Cfg.startCharge;
            }
#endif
#if NXF_ECHO
            EchoDecoy.ByAircraft.TryGetValue(aircraft, out var echo);
            // One tow per salvo, except that a missile destroying it frees the spare at once.
            if (now >= towQuietUntil || (echo != null && echo.Hit)) towSpent = false;
            if (echo != null && EchoDecoy.On)
            {
                kit.EchoAllowed = echo.AutoReady && !towSpent;
                kit.EchoOut = echo.IsTowed;
                kit.EchoCharges = echo.Remaining;
            }
#endif
            var button = LadderCount > 0 ? ArgusAutoCm.Pressed(aircraft) : Decoy.None;
            for (int i=0; i<LadderCount; i++)
            {
                var m = inboundSorted[i];
                ref var t = ref incomingSorted[i];
                t.Seeker = m.GetSeekerType();
                if (t.Seeker == "IR") { t.DircmCover = dircm.Cover(m, kit.DircmFree); t.DircmHad = dircm.Had(m, now); }
                t.SeekerLit = m.seekerMode != Missile.SeekerMode.passive;
                t.Auto = jointAuto.Contains(t.Id);
                if (t.Seeker == "ARH" || t.Seeker == "SARH")
                {
                    towQuietUntil = now + 8f;
                    ArgusRadar.Jamming(aircraft, m, JamStrength(), out t.Hidden, out t.Breaks);
#if NXF_ECHO
                    t.Captured = echo != null && EchoDecoy.On && EchoDecoy.IsCapturedBy(m,echo);
                    t.EchoResists = echo != null && EchoDecoy.On && (echo.Resisted(m) || (echo.Full && !t.Captured));    // a full decoy is no help to the others
#endif
                }
#if NXF_HADES
                t.LaserHas = driver != null && driver.EngagedMissile == m;
                t.LaserIn = 0f;
                t.LaserBlocked = !t.LaserHas && !(laser && driver.ReadArc(mount, m, out t.LaserIn));
                if (!t.LaserBlocked) kit.Laser = true;
#endif
                if (t.Captured) defeats.Held(t.Id, t.TimeToGo);
                bool heat = t.Seeker == "IR";
                causes.Look(t.Id, now, t.LaserHas, t.Captured, heat && dircm.Sees(m),
                    button == Decoy.Flare ? (heat ? button : Decoy.None) : heat ? Decoy.None : button);     // flares do nothing to radar, jamming nothing to heat
            }
#if NXF_ECHO
            // A manual cut suppresses the spare until this radar salvo has cleared.
            if(echo != null && echo.PilotCut && now >= towQuietUntil) echo.ResumeAutomatic();
#endif
            requested = ladder.Step(now, incomingSorted, LadderCount, kit, PilotResponse(heading, now), ladderCalls, out _);
#if NXF_HADES
            // More coming than the laser can take in turn before they arrive (the ladder's queue, with the capacitor).
            if (laser && ladder.Saturated) next.Hades = TalosHadesStatus.Saturated;
#endif
            // The laser has it or takes it when it comes into range: hold it in the arc (unless a manoeuvre below wins).
            next.HadesHasIt = false;
            for (int i = 0; i < LadderCount; i++)
            {
                var c = ladderCalls[i];
                if (c.Effect != Effect.Beaten && (c.Plan == LaserPlan.Burning || c.Plan == LaserPlan.Next || c.Plan == LaserPlan.Queued))
                    next.HadesHasIt = true;
            }
            dircm.Begin();
            dircm.Fire(now, inboundSorted, ladderCalls, LadderCount);
            DazzleTrailing(kit.DircmFree, now);
            foreach (int id in dircm.Broken) causes.Dircm(id, now);
            ladderAt = now;
#if NXF_ECHO
            if ((requested & Act.Echo) != 0 && echo != null && !towSpent && echo.AutoReady)
                for (int i=0; i<LadderCount; ++i)
                    if ((ladderCalls[i].Do & Act.Echo) != 0 && ladderCalls[i].TimeToGo <= Ladder.EchoDeployAt)
                    {
                        towSpent = echo.RequestDeploy();
                        break;
                    }
#endif
            bool log = LadderCount > 0 && now >= ladderLogAt;
            if (log) ladderLogAt = now + 1f;
            for (int i=0; i<LadderCount; ++i)
            {
                var c = ladderCalls[i];
                if (log) Plugin.Log.LogInfo($"ARGUS defence ladder #{c.Id} {c.TimeToGo:F1}s {c.Rung} {c.Effect} {c.Do} laser {c.Plan} {c.LaserAt:F1}s");
                if ((c.Do & Act.Break) != 0 && LadderBreak == null) LadderBreak = inboundSorted[i];
                if (worst != null || c.Effect == Effect.Beaten || (c.Do & Act.Move) == 0) continue;
                worst = inboundSorted[i]; soonest = c.TimeToGo;
            }
            // Keep flying against the missile already advised while a salvo's arrival order shuffles (the run heading and the
            // notch side follow it); change only for one clearly sooner. Bench: two launchers 60 deg apart swung TURN AWAY 140 / 200.
            if (worst != null && advisedFor != null && advisedFor != worst)
                for (int i = 0; i < LadderCount; ++i)
                {
                    var c = ladderCalls[i];
                    if (inboundSorted[i] != advisedFor) continue;
                    if (c.Effect != Effect.Beaten && (c.Do & Act.Move) != 0 && c.TimeToGo <= soonest + DefenceRules.LeadKeep) worst = advisedFor;
                    break;
                }
            if (LadderBreak != null)
            {
                next.Move = DefenceMove.None;
                next.Turn = 0;
                next.Notch = false;
                next.HadesHasIt = false;
                worst = null;
            }
            defeats.End(beatenIds);
            foreach (int id in beatenIds)
            {
                // Gone or blown up (shot down, or its own warhead at the decoy), rather than flying on without us.
                bool destroyed = !inboundById.TryGetValue(id, out var gone) || gone == null || gone.disabled;
                var by = causes.Judge(id, now, destroyed, out var running);
                defeatNote.Add(by, running, now);
                Plugin.Log.LogInfo($"ARGUS defence: #{id} {DefenceWords.Defeated(1, by, running)} ({(destroyed ? "destroyed" : "lost us, flew on")})");
            }
            if (LadderCount == 0 && defeats.Count == 0) { inboundById.Clear(); causes.Clear(); }
            next.Defeated = defeatNote.Count(now);

            if (shooterFor != null)
            {
                next.Shooter = shooterFor.owner;
                next.ShooterSemiActive = shooterFor.GetSeekerType() == "SARH";   // killing the launcher's radar ends it
            }

            if (worst != null)
            {
                string type = worst.GetSeekerType();
                bool radar = type == "ARH" || type == "SARH" || worst.seekerMode == Missile.SeekerMode.activeLock;
                var picture = default(RadarPicture);
                if (radar) ArgusRadar.Read(aircraft, worst, JamStrength(), out picture);
                var source = worst.GetEvasionPoint().AsVector3();
                float bearing = Heading(source - origin);
                FindMask(worst, source - origin, type != "SARH", heading, soonest, now);
                var move = DefenceRules.Choose(radar, type == "ARH" && worst.seekerMode == Missile.SeekerMode.passive, type == "IR",
                    soonest, picture.Advice == NotchAdvice.Hidden, maskSeconds);
                // Outrunning beats every seeker, so it beats the notch and the beam; ground, and a radar that cannot see us, come first.
                // Two or more: one course against them all, and the automatic defences for what it leaves over.
                bool shared = Joint(worst, soonest, kit, origin, velocity, now);
                var run = !shared && move != DefenceMove.Mask && picture.Advice != NotchAdvice.Hidden ? Outrun(worst, origin, velocity, now, inboundSorted, LadderCount) : default;
                if (run.Answer != RunRules.Answer.No) move = DefenceMove.Run;
                if (shared)
                {
                    move = JointMove();
                    if (joint.For >= 0) picture = jointRadar[joint.For];
                    if (move == DefenceMove.Run)
                        run = new RunRules.Plan { Answer = JointAnswer(), Seconds = joint.Seconds, Clearance = joint.Clearance };
                    next.Shared = jointWords;
                }
                next.Move = move;
                next.ThreatSeconds = soonest;
                next.Radar = picture;
                if (move != DefenceMove.None) { next.Turn = 0; next.HadesHasIt = false; }     // one manoeuvre: the missile the laser cannot take wins
                // A roll to bring the laser on beats the turn only for the missile the turn is for; a roll for another missile would
                // undo the turn (bench: a four-missile salvo flipped ROLL / TURN AWAY every second). Holding course loses nothing.
                if (move != DefenceMove.None && !(move == DefenceMove.Run && run.Answer == RunRules.Answer.Holding)
                    && next.Hades == TalosHadesStatus.Masked && next.Masked.Unit != worst)
                {
                    next.Hades = TalosHadesStatus.Ready;
                    next.UnmaskRoll = 0f;
                }
                next.Notch = move == DefenceMove.Notch;
                if (move == DefenceMove.Notch || move == DefenceMove.Beam)
                {
                    if (shared && joint.For >= 0)
                        bearing = Heading((picture.Valid ? picture.Source : jointMembers[joint.For].GlobalPosition().AsVector3()) - origin);
                    float side = TalosRules.Notch(bearing, heading, out next.NotchLeft, out next.NotchRight,
                        Talos.Move == move ? Talos.MoveHeading : move == DefenceMove.Notch && Talos.Notch ? Talos.PreferredNotch : float.NaN);
                    if (shared) side = joint.Heading;
                    next.MoveHeading = side;
                    if (move == DefenceMove.Notch) next.PreferredNotch = side;
                    var inputs = aircraft.GetInputs();
                    next.Hot = move == DefenceMove.Beam && inputs != null && inputs.throttle > DefenceRules.HotThrottle;
                }
                else if (move == DefenceMove.Mask) { next.MoveHeading = maskHeading; next.MoveSeconds = maskSeconds; }
                else if (move == DefenceMove.Early) next.MoveHeading = TalosRules.Heading(bearing + 180f);
                else if (move == DefenceMove.Run)
                {
                    RunClearance = run.Clearance;
                    RunPartial = !shared && runGroup.Partial;
                    next.RunAnswer = run.Answer;
                    next.RunWait = Talos.Move == DefenceMove.Run && Talos.RunAnswer == run.Answer && Talos.RunWait <= 0f ? 0f : run.Wait;
                    next.MoveSeconds = run.Seconds;
                    next.MoveHeading = run.Answer == RunRules.Answer.Holding ? heading : shared ? joint.Heading : runHeading;
                }
                LogDefence(worst, next);
            }
            else
            {
                maskFor = null;
                ClearJoint();
                if (next.HadesHasIt) next.Notch = false;
            }

            TrackAdvice(worst, next, heading, now);
            RingAhead(origin, velocity, now);
            next.RingKm = ringKm;
        }

        // Ground to hide behind (director 2026-12-19: "jumps around the terrain too much ... once locked stick to a course more
        // consistently"). 36 fixed compass courses, so turning the nose does not reshuffle them; samples every half second up to ten
        // seconds; hidden only when the line of sight is also blocked 25 m higher, so a grazing ridge does not count. A chosen course
        // is kept while it still hides us in time; another replaces it only when it hides us clearly sooner, and the held course
        // survives one bad look before it is dropped.
        const int MaskCourses = 36;
        const float MaskStep = 0.5f, MaskHorizon = 10f;
        float maskLock = float.NaN;
        int maskMisses;

        void FindMask(Missile missile, Vector3 toSource, bool sourceMoves, float heading, float timeToGo, float now)
        {
            if (maskFor == missile && now < nextMask) return;
            if (maskFor == null) { maskLock = float.NaN; maskMisses = 0; maskSeconds = float.PositiveInfinity; }
            maskFor = missile;
            nextMask = now + 0.5f;
            var start = aircraft.transform.position;
            var velocity = aircraft.rb != null ? aircraft.rb.velocity : Vector3.zero;
            float speed = Mathf.Max(aircraft.speed, 100f), sea = LocalPosition(Vector3.zero).y;
            var source = start + toSource;
            var drift = sourceMoves && missile.rb != null ? missile.rb.velocity : Vector3.zero;
            float horizon = Mathf.Min(MaskHorizon, timeToGo - DefenceRules.MaskSpare);
            float bestCost = float.PositiveInfinity, bestSeconds = float.PositiveInfinity, bestCourse = 0f;
            float exact = float.PositiveInfinity, near = float.PositiveInfinity, nearCourse = 0f;
            bool held = !float.IsNaN(maskLock);
            for (int i = 0; i < MaskCourses; i++)
            {
                float course = i * (360f / MaskCourses);
                float seconds = MaskCourse(course, heading, start, velocity, speed, sea, source, drift, horizon);
                if (float.IsInfinity(seconds)) continue;
                float cost = DefenceRules.MaskCost(seconds, Mathf.DeltaAngle(heading, course));
                if (cost < bestCost) { bestCost = cost; bestSeconds = seconds; bestCourse = course; }
                if (!held) continue;
                float off = Mathf.Abs(Mathf.DeltaAngle(course, maskLock));
                if (off < 1f) exact = seconds;
                else if (off < 2f * 360f / MaskCourses + 1f && seconds < near) { near = seconds; nearCourse = course; }
            }
            // the held course, or one up to 20 degrees off it when the ground shifts under it: the cue slides, it does not jump
            float heldSeconds = exact, heldCourse = maskLock;
            if (float.IsInfinity(exact) && !float.IsInfinity(near)) { heldSeconds = near; heldCourse = nearCourse; }
            switch (DefenceRules.MaskPick(held, heldSeconds, bestSeconds, ref maskMisses))
            {
                case DefenceRules.MaskChoice.Held: maskLock = maskHeading = heldCourse; maskSeconds = heldSeconds; break;
                case DefenceRules.MaskChoice.Grace: maskSeconds = Mathf.Max(0f, maskSeconds - 0.5f); break;
                case DefenceRules.MaskChoice.Best: maskLock = maskHeading = bestCourse; maskSeconds = bestSeconds; break;
                default: maskLock = float.NaN; maskSeconds = float.PositiveInfinity; break;
            }
        }

        // Seconds until this course puts ground between us and the eye, or infinity: turn onto it, then fly it, coming down no faster
        // than 60 m/s and never below 50 m over the ground.
        float MaskCourse(float course, float heading, Vector3 start, Vector3 velocity, float speed, float sea, Vector3 source,
            Vector3 drift, float horizon)
        {
            float rad = course * Mathf.Deg2Rad, turn = Mathf.Abs(Mathf.DeltaAngle(heading, course)) / DefenceRules.TurnRate;
            var along = new Vector3(Mathf.Sin(rad), 0f, Mathf.Cos(rad)) * speed;
            var flat = new Vector3(velocity.x, 0f, velocity.z);
            var from = start;
            for (float t = MaskStep; t <= horizon + 0.01f; t += MaskStep)
            {
                float turning = Mathf.Min(t, turn * 0.5f);
                var p = start + flat * turning + along * (t - turning);
                float ground = sea;
                if (Physics.Linecast(new Vector3(p.x, start.y + 2000f, p.z), new Vector3(p.x, sea, p.z), out var below, PhysicsLayers.StaticsMask))
                    ground = Mathf.Max(sea, below.point.y);
                if (ground > start.y + 20f) return float.PositiveInfinity;          // a hillside in the way
                p.y = Mathf.Max(ground + DefenceRules.MaskFloor, start.y - DefenceRules.MaskDescent * t);
                if (Physics.Linecast(from, p, PhysicsLayers.StaticsMask)) return float.PositiveInfinity;
                from = p;
                var eye = source + drift * t;
                if (!Physics.Linecast(p, eye, PhysicsLayers.StaticsMask)) continue;
                if (!Physics.Linecast(p + Vector3.up * DefenceRules.MaskMargin, eye, PhysicsLayers.StaticsMask)) continue;
                return t;
            }
            return float.PositiveInfinity;
        }

        void RingAhead(Vector3 origin, Vector3 velocity, float now)
        {
            if (now < nextRing) return;
            nextRing = now + 0.5f;
            ringKm = 0f;
            RefreshSams();
            Signature.Refresh(aircraft, BaysOpen);
            bool loud = Signature.Bays || Signature.Afterburner || Signature.External;
            for (int i = 0; i < KnownSamCount; i++)
            {
                var sam = KnownSamAt(i);
                if (sam.Unit == null || sam.Unit.disabled) continue;
                var to = sam.Position - origin;
                if (!DefenceRules.RingAhead(to.magnitude, sam.Envelope, Vector3.Dot(to, velocity) > 0f, loud)) continue;
                ringKm = (to.magnitude - sam.Envelope) / 1000f;
                return;
            }
        }
    }
}
