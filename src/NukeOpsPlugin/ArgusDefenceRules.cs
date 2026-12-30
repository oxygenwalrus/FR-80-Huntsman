using System.Collections.Generic;

namespace NukeOps.NX
{
    /// <summary>The one manoeuvre shown: hide behind ground, turn away early, notch, or beam a heat missile.</summary>
    public enum DefenceMove : byte { None, Mask, Early, Notch, Beam, Run }

    // Defence decisions with no Unity types (tools/tests/test_defence_tie_in.py compiles this file).
    internal static class DefenceRules
    {
        internal const float MaskSpare = 1f, EarlySeconds = 10f, BeamSeconds = 12f, HotThrottle = 0.35f, TurnCost = 0.3f,
            DefeatSpare = 0.5f, RingWarn = 1.2f, LeadKeep = 1.5f;

        internal const float TurnRate = 18f, MaskFloor = 50f, MaskDescent = 60f, MaskMargin = 25f, MaskSwitchGain = 3f;
        internal const int MaskGrace = 1;
        internal enum MaskChoice : byte { None, Held, Grace, Best }

        /// <summary>Keep the course already advised while it still hides us; change only for one that hides us MaskSwitchGain
        /// seconds sooner; a held course that fails one look is kept once more before it is dropped.</summary>
        internal static MaskChoice MaskPick(bool held, float heldSeconds, float bestSeconds, ref int misses)
        {
            bool heldOk = held && !float.IsInfinity(heldSeconds);
            if (heldOk && !(bestSeconds < heldSeconds - MaskSwitchGain)) { misses = 0; return MaskChoice.Held; }
            if (held && !heldOk && ++misses <= MaskGrace) return MaskChoice.Grace;
            misses = 0;
            return float.IsInfinity(bestSeconds) ? MaskChoice.None : MaskChoice.Best;
        }

        /// <summary>Hidden soon enough to matter.</summary>
        internal static bool MaskUsable(float seconds, float timeToGo) => seconds <= timeToGo - MaskSpare;

        /// <summary>Lower is better: seconds to be hidden, a long turn counting a little against it.</summary>
        internal static float MaskCost(float seconds, float turnDegrees) => seconds + System.Math.Abs(turnDegrees) / TurnRate * TurnCost;

        /// <summary>The manoeuvre against the most urgent missile the laser is not taking. Ground beats everything because it
        /// beats every seeker; a radar that already cannot see us keeps the notch words ("unseen - hold").</summary>
        internal static DefenceMove Choose(bool radar, bool datalinkOnly, bool heat, float timeToGo, bool radarHidden, float maskSeconds)
        {
            if (radar && radarHidden) return DefenceMove.Notch;
            if (MaskUsable(maskSeconds, timeToGo)) return DefenceMove.Mask;
            if (radar) return datalinkOnly && timeToGo > EarlySeconds ? DefenceMove.Early : DefenceMove.Notch;
            return heat && timeToGo < BeamSeconds ? DefenceMove.Beam : DefenceMove.None;
        }

        /// <summary>A SAM ring just ahead, while we are easy to see.</summary>
        internal static bool RingAhead(float distance, float envelope, bool closing, bool loud) =>
            loud && closing && envelope > 0f && distance > envelope && distance < envelope * RingWarn;

        /// <summary>Counts the missiles that stopped coming for us before they could have arrived.</summary>
        internal sealed class Defeats
        {
            readonly Dictionary<int, float> last = new Dictionary<int, float>();
            readonly HashSet<int> seen = new HashSet<int>();
            readonly List<int> gone = new List<int>();

            internal void Begin() => seen.Clear();
            internal void Incoming(int id, float timeToGo) { seen.Add(id); last[id] = timeToGo; }

            /// <summary>The towed decoy has it: it goes off at the decoy, a few tenths of a second behind us, and still counts as beaten.</summary>
            internal void Held(int id, float timeToGo) => Incoming(id, timeToGo + 2f * DefeatSpare);

            internal int End(List<int> beaten = null)
            {
                gone.Clear();
                beaten?.Clear();
                int count = 0;
                foreach (var pair in last)
                    if (!seen.Contains(pair.Key))
                    {
                        gone.Add(pair.Key);
                        if (pair.Value <= DefeatSpare) continue;
                        count++;
                        beaten?.Add(pair.Key);
                    }
                foreach (int id in gone) last.Remove(id);
                return count;
            }

            internal int Count => last.Count;
            internal void Clear() { last.Clear(); seen.Clear(); }
        }
    }
}
