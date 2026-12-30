using System;
using System.Collections.Generic;

namespace NukeOps.NX
{
    // The defence ladder: for every missile on us, what to do now, and what to do next when it is not working. No Unity types
    // (tools/tests/test_ladder.py compiles this file with ArgusAutoCmRules.cs, whose decoy timing it builds on).
    //
    // Rungs, lowest first: Watch, Advise (the one manoeuvre), Decoy (flares, jammer, ECHO tow, DIRCM), Laser (HADES), Break
    // (hard turn into it), AllIn (everything that can still do any good). A rung is reached by time to go, and earlier when
    // the laser cannot get to the missile in time, when a decoy has been out a moment and the missile is still closing as
    // fast as before, when the pilot has not flown the advice, or when several missiles are close together.
    // While any missile is inside AllInTime and is not being beaten, the ladder is never silent.
    //
    // The laser (0.5.24): it takes missiles one at a time, and a new engagement needs the start charge. A kill spends about
    // KillShare of the capacitor, so the second missile waits for the charge to come back (laser numbers at 9 km: 0.2 to 0.34;
    // recharge about 0.025 a second at cruise). A missile still outside the laser's range but inside its arc is planned for
    // the moment it comes in. A missile the laser will take is held for it: no evasive move (a notch or beam turn swings it
    // out of the belly arc) and no jamming (the jammer draws on the same capacitor). A missile planned for the laser that the
    // laser has not started on LaserGrace seconds after it could have is dropped from the plan (Late) and gets the full ladder.
    // The plan waits for the capacitor ChargeHold seconds at most: a time to go read early in a missile's flight is too long.

    internal enum Rung : byte { Watch, Advise, Decoy, Laser, Break, AllIn }

    /// <summary>Is what we are doing to this missile working?</summary>
    internal enum Effect : byte { Unknown, Working, NotWorking, Beaten }

    /// <summary>The laser's plan for a missile: it cannot see it (None), it is burning it, it takes it next, it takes it after
    /// another, or it cannot get to it in time (Late: the queue, the capacitor, or a laser that did not start).</summary>
    internal enum LaserPlan : byte { None, Burning, Next, Queued, Late }

    [Flags]
    internal enum Act : byte { None = 0, Move = 1, Flares = 2, Jam = 4, Echo = 8, Dircm = 16, Laser = 32, Break = 64 }

    internal struct Incoming
    {
        internal int Id;
        internal string Seeker;          // "IR", "ARH", "SARH" (others are not answered by decoys)
        internal float TimeToGo;         // infinity or negative: not closing (beaten)
        internal bool OnUs;              // still points our way (a flare has not pulled it off)
        internal bool SeekerLit;         // its radar is on
        internal float OffNose;          // degrees off our nose: 0 head on, 90 beam, 180 tail on
        internal bool Notching, Hidden, Breaks;   // as ArgusAutoCm: in the notch / radar cannot see us / jammer breaks its lock
        internal bool Captured;          // the ECHO tow has it
        internal bool EchoResists;       // the ECHO tow had its one chance at it and it was not fooled
        internal bool LaserBlocked;      // the laser cannot see it: outside its arc, no line of sight, or the laser is off
        internal bool LaserHas;          // HADES is burning it now
        internal float LaserIn;          // seconds until it is inside the laser's range (0: inside now)
        internal byte DircmCover;        // bit per DIRCM turret that can see it
        internal byte DircmHad;          // bit of the DIRCM turret that is on it now
        internal bool Auto;              // the course on the visor is for another missile: this one is the automatic defences'
    }

    internal struct Kit
    {
        internal int Flares;
        internal bool Jammer, Laser;
        // The capacitor as a share of full: now, gained per second when idle, and what a new engagement needs.
        // LaserStart 0 (not filled in) leaves the capacitor out of the plan.
        internal float LaserCharge, LaserRate, LaserStart;
        internal bool EchoAllowed;       // fitted, on, and not multiplayer
        internal bool EchoOut;
        internal int EchoCharges;
        internal byte DircmFree;         // bit per turret that is working and not busy
    }

    internal struct PilotMove
    {
        internal bool Advised;           // a manoeuvre is on the visor
        internal bool Flown;             // the pilot is flying it (turning toward the advised heading)
        internal float AdvisedFor;       // how long it has been up
    }

    internal struct Call
    {
        internal int Id;
        internal Rung Rung;
        internal Effect Effect;
        internal Act Do;
        internal int Turret;             // DIRCM turret to point at it; -1 none
        internal float TimeToGo;
        internal LaserPlan Plan;
        internal float LaserAt;          // seconds until the laser starts on it (infinity: it does not)
    }

    internal sealed class Ladder
    {
        internal const int Max = 8;
        internal const float AdviseTime = 20f, BreakTime = 2.5f, AllInTime = 6f, AllInLast = 3.5f, AllInBreak = 4f, LaserSeconds = 2f, LaserLeft = 1f,
            NotWorkingLead = 3f, OverrunLead = 2f, MoveGrace = 1.5f, DecoyGrace = 1.5f, WorksBelow = 0.5f, FailsAbove = 0.8f,
            EchoDeployAt = 30f, EchoDeployMin = 2.5f, DircmAt = 12f, DircmSlack = 2f, DircmGrace = 2f,
            CrowdWindow = 8f, KillShare = 0.3f, LaserGrace = 1f, HoldFirst = 8f, ChargeHold = 3f;
        internal const int CrowdSize = 3;

        // Ignored: the pilot did not fly the advice inside AllInTime; kept until they fly it, or the BREAK and the move took
        // turns every MoveGrace (the move's clock restarts when the break hides it).
        struct Record { internal float DecoyAt, DecoyTtg, PlannedAt, DircmSince; internal bool Decoying, Ignored; }

        readonly Dictionary<int, Record> records = new Dictionary<int, Record>();
        readonly HashSet<int> seen = new HashSet<int>();
        readonly List<int> gone = new List<int>();
        readonly int[] order = new int[Max];

        /// <summary>After a Step: a missile inside AllInTime that the laser could see cannot be taken in time (more coming
        /// than it can stop, or no charge for it).</summary>
        internal bool Saturated { get; private set; }

        internal void Clear() { records.Clear(); seen.Clear(); Saturated = false; }

        static bool Heat(in Incoming m) => m.Seeker == "IR";
        static bool Radar(in Incoming m) => m.Seeker == "ARH" || m.Seeker == "SARH";

        /// <summary>Seconds until the capacitor allows a new engagement after this many kills (0 now, infinity never).</summary>
        internal static float ChargeWait(in Kit kit, int kills)
        {
            if (kit.LaserStart <= 0f) return 0f;
            float need = kit.LaserStart - kit.LaserCharge + KillShare * kills;
            if (need <= 0f) return 0f;
            return kit.LaserRate > 0f ? need / kit.LaserRate : float.PositiveInfinity;
        }

        Effect Judge(in Incoming m, float now, in PilotMove pilot, in Record r)
        {
            if (float.IsNaN(m.TimeToGo) || float.IsInfinity(m.TimeToGo) || m.TimeToGo < 0f || !m.OnUs) return Effect.Beaten;
            if (m.Captured || m.LaserHas) return Effect.Working;
            float elapsed = now - r.DecoyAt;
            if (r.Decoying && elapsed >= DecoyGrace)
            {
                float shrunk = (r.DecoyTtg - m.TimeToGo) / elapsed;      // 1: closing as fast as the clock; less: it is slowing or turning
                if (shrunk < WorksBelow) return Effect.Working;
                if (shrunk >= FailsAbove) return Effect.NotWorking;
            }
            if (m.EchoResists || r.Ignored || Unflown(pilot)) return Effect.NotWorking;
            return Effect.Unknown;
        }

        static bool Unflown(in PilotMove pilot) => pilot.Advised && pilot.AdvisedFor >= MoveGrace && !pilot.Flown;

        static Rung RungOf(Act act, bool allIn) => allIn ? Rung.AllIn : (act & Act.Break) != 0 ? Rung.Break
            : (act & (Act.Flares | Act.Jam | Act.Echo | Act.Dircm)) != 0 ? Rung.Decoy
            : (act & Act.Laser) != 0 ? Rung.Laser : (act & Act.Move) != 0 ? Rung.Advise : Rung.Watch;

        /// <summary>One look at every missile on us. Fills calls (same order as list) and returns what is wanted from the
        /// countermeasure station and the rest, as one set; open = missiles still to be beaten.</summary>
        internal Act Step(float now, Incoming[] list, int count, in Kit kit, in PilotMove pilot, Call[] calls, out int open)
        {
            count = Math.Min(Math.Min(count, list.Length), Math.Min(calls.Length, Max));
            open = 0;
            Saturated = false;
            seen.Clear();
            for (int i = 0; i < count; i++)
            {
                int j = i;
                while (j > 0 && list[order[j - 1]].TimeToGo > list[i].TimeToGo) { order[j] = order[j - 1]; j--; }
                order[j] = i;
                seen.Add(list[i].Id);
            }
            // Who is still to be beaten, and how many of them are close together; is the laser busy now?
            int crowd = 0;
            bool burning = false;
            for (int i = 0; i < count; i++)
            {
                records.TryGetValue(list[i].Id, out var r);
                if (r.Ignored && pilot.Advised && pilot.Flown)
                {
                    r.Ignored = false;
                    records[list[i].Id] = r;
                }
                var effect = Judge(list[i], now, pilot, r);
                if (effect == Effect.NotWorking && !r.Ignored && Unflown(pilot) && list[i].TimeToGo <= AllInTime)
                {
                    r.Ignored = true;
                    records[list[i].Id] = r;
                }
                calls[i] = new Call { Id = list[i].Id, Effect = effect, Turret = -1, TimeToGo = list[i].TimeToGo, LaserAt = float.PositiveInfinity };
                if (effect != Effect.Beaten && list[i].LaserHas && kit.Laser) burning = true;
                if (effect == Effect.Beaten || effect == Effect.Working) continue;
                open++;
                if (list[i].TimeToGo <= CrowdWindow) crowd++;
            }

            // The laser's queue: free at `queue` seconds from now, after `kills` engagements.
            float queue = burning ? LaserLeft : 0f, laserDone = burning ? LaserLeft : float.PositiveInfinity;
            int kills = burning ? 1 : 0;
            byte dircm = kit.DircmFree, held = 0;
            for (int i = 0; i < count; i++) if (calls[i].Effect != Effect.Beaten) held |= (byte)(list[i].DircmHad & list[i].DircmCover);
            bool echoSpent = false;
            for (int k = 0; k < count; k++)
            {
                int i = order[k];
                ref var call = ref calls[i];
                var m = list[i];
                if (call.Effect == Effect.Beaten) continue;
                float ttg = m.TimeToGo;
                bool working = call.Effect == Effect.Working, failing = call.Effect == Effect.NotWorking;
                records.TryGetValue(m.Id, out var rec);

                bool overrun = false, laser = false;
                if (kit.Laser && !m.LaserBlocked && !m.Captured)
                {
                    if (m.LaserHas) { laser = true; call.Plan = LaserPlan.Burning; call.LaserAt = 0f; rec.PlannedAt = 0f; }
                    else
                    {
                        float charging = ChargeWait(kit, kills);
                        float start = Math.Max(Math.Max(queue, Math.Max(0f, m.LaserIn)), charging);
                        bool due = start <= 0f && m.LaserIn <= 0f;           // it could be burning now
                        if (!due) rec.PlannedAt = 0f;
                        else if (rec.PlannedAt <= 0f) rec.PlannedAt = now > 0f ? now : 1e-3f;
                        bool stalled = due && now - rec.PlannedAt > LaserGrace;
                        // Early in its flight a missile's time to go reads two to four times too long (it is still accelerating),
                        // so the plan waits no more than ChargeHold for the capacitor (bench: at 40 % the hold ran into the break).
                        overrun = stalled || charging > ChargeHold || !(ttg - start >= LaserSeconds);
                        if (overrun) call.Plan = LaserPlan.Late;
                        else
                        {
                            laser = true;
                            call.Plan = kills == 0 ? LaserPlan.Next : LaserPlan.Queued;
                            call.LaserAt = start;
                            if (kills == 0) laserDone = start + LaserSeconds;
                            queue = start + LaserSeconds;
                            kills++;
                        }
                    }
                }

                var act = Act.None;
                if (laser) act |= Act.Laser;
                // A missile the laser will take is held in its arc; any other one gets the manoeuvre.
                if (!m.Captured && !laser && ttg <= AdviseTime) act |= Act.Move;

                // Decoys: the usual timing, pulled earlier by a failing decoy and by a laser that cannot get to it.
                float lead = (failing ? NotWorkingLead : 0f) + (overrun ? OverrunLead : 0f);
                bool heat = Heat(m), radar = Radar(m);
                int turret = -1;
                if (heat && (ttg <= DircmAt || failing || m.Auto)) turret = DircmTrack.Pick(dircm, m.DircmCover, m.DircmHad, held);
                float effective = Math.Max(0f, ttg - lead + (turret >= 0 && !failing ? DircmSlack : 0f));
                bool early = m.Notching || (heat && m.Auto && turret < 0);           // nothing but flares has it: start them sooner
                var due2 = AutoCmRules.Due(m.Seeker, effective, m.OnUs, m.SeekerLit, early, m.Hidden, m.Breaks);
                if (due2 == Decoy.Flare && kit.Flares > 0) act |= Act.Flares;
                // The jammer draws on the laser's capacitor: not for a missile the laser is about to take.
                if (due2 == Decoy.Jam && kit.Jammer && !m.Captured && !laser) act |= Act.Jam;
                // The tow goes out as soon as a radar missile is on its way, also head on: it cannot help there, but it is then
                // already out when the pilot turns. Not for a missile that has seen through it, nor for one still following the
                // decoy that was just destroyed. EchoDeployMin is what the pay-out needs. The decoy's memory_s is shorter on purpose
                // (director 2026-12-30): between the two a missile behind a destroyed decoy gets neither, and that is how a stream gets through.
                bool echoOk = radar && kit.EchoAllowed && kit.EchoCharges > 0 && !kit.EchoOut && !echoSpent && !m.EchoResists && !m.Captured;
                if (echoOk && !laser && ttg >= EchoDeployMin && ttg <= EchoDeployAt) { act |= Act.Echo; echoSpent = true; }

                // The last rungs: nothing is beating it and little time is left, the laser cannot get to it and it is close, it is
                // one of a salvo, or what we are doing is not working.
                bool allIn = !working && (ttg <= AllInLast || (overrun && ttg <= AllInTime) || crowd >= CrowdSize || (failing && ttg <= AllInTime));
                if (allIn)
                {
                    act |= Act.Move;
                    if (heat && kit.Flares > 0) act |= Act.Flares;
                    if (radar && kit.Jammer && !m.Captured) act |= Act.Jam;
                    if (echoOk && ttg >= EchoDeployMin && !echoSpent) { act |= Act.Echo; echoSpent = true; }
                    if (heat && turret < 0) turret = DircmTrack.Pick(dircm, m.DircmCover, m.DircmHad, held);
                    if (ttg <= AllInBreak) act |= Act.Break;
                }
                if (!working && ttg <= BreakTime) act |= Act.Break;       // the last resort needs nothing in the kit
                if (turret >= 0)
                {
                    dircm &= (byte)~(1 << turret);
                    act |= Act.Dircm;
                    if (rec.DircmSince <= 0f) rec.DircmSince = now;
                }
                if (call.Plan == LaserPlan.Late && !working && ttg <= AllInTime) Saturated = true;

                call.Do = act;
                call.Turret = turret;
                call.Rung = RungOf(act, allIn);

                // The tow does not start this clock: it says itself what it holds (Captured, EchoResists), and from EchoDeployAt a long
                // chase would average out to "slowing" and hide the break.
                // A turret shows nothing until the lock goes, so its clock starts after the time it needs for that.
                if (((act & (Act.Flares | Act.Jam)) != 0 || (turret >= 0 && now - rec.DircmSince >= DircmGrace)) && !rec.Decoying)
                {
                    rec.Decoying = true; rec.DecoyAt = now; rec.DecoyTtg = ttg;
                }
                records[m.Id] = rec;
            }

            // The missile the laser is about to take stays in its arc first: a manoeuvre for a later missile waits while that one
            // still has HoldFirst seconds left once the laser is done.
            var all = Act.None;
            for (int k = 0; k < count; k++)
            {
                ref var call = ref calls[order[k]];
                if (call.Effect == Effect.Beaten) continue;
                if (!float.IsInfinity(laserDone) && (call.Do & Act.Move) != 0 && call.Rung != Rung.AllIn && (call.Do & Act.Break) == 0
                    && call.TimeToGo - laserDone >= HoldFirst)
                {
                    call.Do &= ~Act.Move;
                    call.Rung = RungOf(call.Do, false);
                }
                all |= call.Do;
            }

            gone.Clear();
            foreach (var pair in records) if (!seen.Contains(pair.Key)) gone.Add(pair.Key);
            foreach (int id in gone) records.Remove(id);
            return all;
        }
    }
}
