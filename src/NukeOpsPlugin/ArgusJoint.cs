using System.Collections.Generic;
using UnityEngine;

namespace NukeOps.NX
{
    // Several missiles at once: reads them all, also the ones we are outrunning, and asks JointRules for the one course against
    // them. What that course does not beat is left to the automatic defences, which then start on it at once (Incoming.Auto).
    public sealed partial class TalosBus
    {
        readonly JointRules.Foe[] jointFoes = new JointRules.Foe[RunRules.MaxThreats];
        readonly Missile[] jointMembers = new Missile[RunRules.MaxThreats], jointNow = new Missile[RunRules.MaxThreats],
            trailing = new Missile[RunRules.MaxThreats];     // trailing: after us but not closing; a turn can bring them back
        readonly Call[] trailingCalls = new Call[RunRules.MaxThreats];
        readonly RadarPicture[] jointRadar = new RadarPicture[RunRules.MaxThreats];
        readonly string[] jointBy = new string[RunRules.MaxThreats], jointType = new string[RunRules.MaxThreats];
        readonly HashSet<int> jointAuto = new HashSet<int>();
        JointRules.Plan joint;
        int jointCount, trailingCount;
        float jointUntil;
        string jointWords;

        void ClearJoint()
        {
            joint = default;
            jointCount = 0;
            jointUntil = 0f;
            jointWords = null;
            jointAuto.Clear();
        }

        static void AddJoint(Missile[] list, ref int size, Missile m)
        {
            if (size == list.Length || !m || m.disabled) return;
            int at = size++;                                 // by id, so a salvo that changes order is still the same salvo
            for (; at > 0 && list[at - 1].GetInstanceID() > m.GetInstanceID(); at--) list[at] = list[at - 1];
            list[at] = m;
        }

        /// <summary>A course against every missile on us, when there are two or more and it beats at least one of them.</summary>
        bool Joint(Missile worst, float soonest, in Kit kit, Vector3 origin, Vector3 velocity, float now)
        {
            int size = 0;
            for (int i = 0; i < LadderCount; i++) if (ladderCalls[i].Effect != Effect.Beaten) AddJoint(jointNow, ref size, inboundSorted[i]);
            for (int i = 0; i < trailingCount; i++) AddJoint(jointNow, ref size, trailing[i]);
            if (size < 2) { ClearJoint(); return false; }
            bool changed = size != jointCount;
            for (int i = 0; i < size && !changed; i++) changed = jointNow[i] != jointMembers[i];
            if (!changed && now < jointUntil) return joint.Valid;

            var held = joint;
            var heldFor = held.Valid && held.For >= 0 ? jointMembers[held.For] : null;
            if (held.Valid && held.For >= 0) { held.For = System.Array.IndexOf(jointNow, heldFor, 0, size); held.Valid = held.For >= 0; }
            ClearJoint();
            jointCount = size;
            jointUntil = now + .25f;
            System.Array.Copy(jointNow, jointMembers, size);
            ReadyRun();
            runBudget = 320;
            int heads = JointRules.Bits(kit.DircmFree), mask = -1;
            for (int i = 0; i < size; i++)
            {
                var m = jointMembers[i];
                if (!ReadThreat(m, origin, velocity, now, out var threat)) { joint = default; return false; }
                if (m == worst && DefenceRules.MaskUsable(maskSeconds, soonest)) mask = i;
                jointFoes[i] = ReadFoe(i, m, threat, kit, origin, velocity, ref heads);
            }
            joint = JointRules.Choose(jointFoes, size, held, mask, maskHeading, maskSeconds);
            if (!joint.Valid) return false;
            jointWords = JointRules.Words(joint, size, JointRules.Cover(jointBy, jointType, size, joint.First, out bool covered), covered);
            // The turrets work on every heat seeker in reach, also one this course should beat; the rest only on what it leaves over.
            for (int i = 0; i < size; i++)
                if (jointBy[i] == "DIRCM" || ((joint.First & (1u << i)) == 0 && jointBy[i] != null)) jointAuto.Add(jointMembers[i].GetInstanceID());
            return true;
        }

        // A heat seeker we are outrunning is not on the ladder, and the turn for the other missile brings it back. Turrets the closing
        // missiles leave free go to it now, so that it is blinded before the turn and not after.
        void DazzleTrailing(byte free, float now)
        {
            if (free == 0 || trailingCount == 0 || jointAuto.Count == 0) return;
            for (int i = 0; i < LadderCount; i++) if (ladderCalls[i].Turret >= 0) free &= (byte)~(1 << ladderCalls[i].Turret);
            byte held = 0;
            for (int i = 0; i < trailingCount; i++) held |= dircm.Had(trailing[i], now);
            for (int i = 0; i < trailingCount; i++)
            {
                var m = trailing[i];
                int turret = jointAuto.Contains(m.GetInstanceID()) ? DircmTrack.Pick(free, dircm.Cover(m, free), dircm.Had(m, now), held) : -1;
                trailingCalls[i] = new Call { Turret = turret, Do = turret >= 0 ? Act.Dircm : Act.None };
                if (turret >= 0) free &= (byte)~(1 << turret);
            }
            dircm.Fire(now, trailing, trailingCalls, trailingCount);
        }

        JointRules.Foe ReadFoe(int slot, Missile m, in RunRules.Threat threat, in Kit kit, Vector3 origin, Vector3 velocity, ref int heads)
        {
            string type = jointType[slot] = m.GetSeekerType();
            var foe = new JointRules.Foe { Threat = threat, Heat = type == "IR", Radar = type == "ARH" || type == "SARH", ActiveAt = float.PositiveInfinity };
            jointRadar[slot] = default;
            jointBy[slot] = null;
            if (foe.Radar)
            {
                bool read = ArgusRadar.Read(aircraft, m, JamStrength(), out var picture);
                jointRadar[slot] = picture;
                foe.Notch = JointRules.NotchOdds(read ? picture.Advice : NotchAdvice.Exposed);
                var eye = m.GetEvasionPoint().AsVector3() - origin;
                float along = Mathf.Abs(Vector3.Dot(velocity, eye.normalized));
                // Unseen on the beam lasts only while we stay on it; unseen on any other course is not about the course.
                foe.Blind = (picture.Advice == NotchAdvice.Hidden && along >= AutoCmRules.NotchSpeed) || (picture.Advice == NotchAdvice.Jam && kit.Jammer);
                foe.FromLauncher = type == "SARH";
                foe.EyeX = eye.x;
                foe.EyeZ = eye.z;
                if (type == "ARH" && m.seekerMode == Missile.SeekerMode.passive) foe.ActiveAt = Terminal(m.GetComponent<ARHSeeker>(), 0f);
            }
            if (foe.Heat && kit.Flares > 0) foe.Flares = .2f;

            int at = System.Array.IndexOf(inboundSorted, m, 0, LadderCount);
            var call = at >= 0 ? ladderCalls[at] : default;
            bool resists = at >= 0 && incomingSorted[at].EchoResists;
            void By(string name, float odds) { jointBy[slot] = name; foe.Kit = odds; }
            if (at >= 0 && incomingSorted[at].Captured) By("DECOY", .95f);
            else if (at >= 0 && (call.Plan == LaserPlan.Burning || call.Plan == LaserPlan.Next || call.Plan == LaserPlan.Queued)) By("LASER", .9f);
            else if (foe.Heat && heads > 0 && call.Effect != Effect.NotWorking && dircm.Sees(m)) { heads--; By("DIRCM", .9f); }
            else if (foe.Heat && kit.Flares > 0) By("FLARES", .5f);
            else if (foe.Radar && !resists && (kit.EchoOut || (kit.EchoAllowed && kit.EchoCharges > 0))) By("DECOY", .7f);
            return foe;
        }

        DefenceMove JointMove() =>
            joint.Kind == JointRules.Leg.Notch ? DefenceMove.Notch : joint.Kind == JointRules.Leg.Beam ? DefenceMove.Beam
            : joint.Kind == JointRules.Leg.Mask ? DefenceMove.Mask : DefenceMove.Run;

        RunRules.Answer JointAnswer() =>
            joint.Kind == JointRules.Leg.Dive ? RunRules.Answer.Dive : joint.Kind == JointRules.Leg.Run ? RunRules.Answer.Run : RunRules.Answer.Holding;
    }
}
