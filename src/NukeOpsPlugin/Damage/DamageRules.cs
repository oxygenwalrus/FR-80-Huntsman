using System;
using System.Collections.Generic;
using System.Text;

namespace NukeOps.NX
{
    [Flags]
    internal enum DamageSide : byte { None = 0, Left = 1, Right = 2, Both = 3 }
    internal enum PartKind : byte { Body, Engine, Nacelle, Wing, Surface, Gear, Slat }
    internal enum PartState : byte { Sound, Hurt, Failed, Gone }
    internal enum DamageLevel : byte { None, Caution, Critical }

    /// <summary>One part of the aircraft that can be hurt or lost: what it is called, what carries it and what is missed without it.</summary>
    internal sealed class DamagePart
    {
        internal string Name, Label, GoneLabel, Tag, Effect;     // GoneLabel: "L WING" for the inner wing, which carries the rest
        internal string Lost, LostHome, HurtHome;       // "L TIPERON LOST", "L OUT WING LOST - RTB", "L OUT WING DAMAGED - RTB": made once
        internal PartKind Kind;
        internal DamageSide Side;
        internal int Parent = -1;                       // the part it hangs on: when that goes, this goes with it
    }

    internal struct DamageFault
    {
        internal int Part;
        internal PartState State;
        internal DamageLevel Level;
        internal float Hp;
        internal string Label;
    }

    /// <summary>
    /// The aircraft's damageable parts and what their damage means (no Unity here). The names are the prefab's AeroParts without "NX_", in the order
    /// ArgusHandling.Assess counts on (0..29); the three gear legs follow. Parent is the prefab's own hierarchy, along which the game breaks the airframe up.
    /// </summary>
    internal static class DamageRules
    {
        internal const float Sound = 95f, Critical = 40f;       // hit points of 100: below Sound a part is reported, below Critical a part of the airframe is a warning
        internal const int Centre = 2, EngineLeft = 6, EngineRight = 7, GearNose = 30, GearLeft = 31, GearRight = 32;
        internal static readonly DamagePart[] Parts = Build();
        internal static int Count => Parts.Length;

        static DamagePart[] Build()
        {
            var list = new List<DamagePart>();
            var above = new List<string>();
            void One(string name, string parent, PartKind kind, DamageSide side, string label, string tag, string effect, string gone = null)
            {
                gone = gone ?? label;
                list.Add(new DamagePart { Name = name, Kind = kind, Side = side, Label = label, GoneLabel = gone, Tag = tag, Effect = effect,
                    Lost = gone + " LOST", LostHome = gone + " LOST - RTB", HurtHome = label + " DAMAGED - RTB" });
                above.Add(parent);
            }
            void Pair(string name, string parent, PartKind kind, string label, string tag, string effect, string gone = null)
            {
                One(name + "_L", parent == "Fuselage_Centre" ? parent : parent + "_L", kind, DamageSide.Left, "L " + label, tag, effect, gone == null ? null : "L " + gone);
                One(name + "_R", parent == "Fuselage_Centre" ? parent : parent + "_R", kind, DamageSide.Right, "R " + label, tag, effect, gone == null ? null : "R " + gone);
            }
            // The effects are what this aircraft loses: the surfaces' own travel in the prefab (tiperon +-22 deg of roll, the most; inner elevon 32 deg of pitch; the outer elevon is
            // also the split flap, which is the yaw control and the airbrake) and the limits ArgusHandling lowers.
            One("Fuselage_Nose", "Fuselage_Cockpit", PartKind.Body, DamageSide.None, "NOSE", "NOSE", "FLT CTL DEGRADES");
            One("Fuselage_Cockpit", "Fuselage_Centre", PartKind.Body, DamageSide.None, "COCKPIT", "COCKPIT", "FLT CTL DEGRADES");
            One("Fuselage_Centre", null, PartKind.Body, DamageSide.None, "FUSELAGE", "FUSELAGE", "CHECK DAMAGE PAGE");
            One("Fuselage_Tail", "Fuselage_Centre", PartKind.Body, DamageSide.None, "TAIL", "TAIL", "CHECK DAMAGE PAGE");
            Pair("Intake", "Fuselage_Centre", PartKind.Nacelle, "INTAKE", "INTAKE", "CHECK ENGINE PAGE");
            Pair("Engine", "Fuselage_Centre", PartKind.Engine, "ENGINE", "ENGINE", "CHECK ENGINE PAGE");
            Pair("Engine_Aft", "Engine", PartKind.Nacelle, "AFT ENG", "AFT ENG", "CHECK ENGINE PAGE");
            Pair("Wing_LERX", "Fuselage_Centre", PartKind.Wing, "LERX", "LERX", "LOWER AOA LIMIT");
            Pair("Wing_Root", "Fuselage_Centre", PartKind.Wing, "IN WING", "WING", "G + AOA LIMITED", "WING");      // it carries the rest: without it there is no wing on that side
            Pair("Wing_Mid", "Wing_Root", PartKind.Wing, "MID WING", "WING", "G + AOA LIMITED");
            Pair("Wing_Outer", "Wing_Mid", PartKind.Wing, "OUT WING", "WING", "G + AOA LIMITED");
            Pair("Slat_Inner", "Wing_Mid", PartKind.Slat, "IN SLAT", "SLAT", "LOWER AOA LIMIT");
            Pair("Slat_Mid", "Wing_Mid", PartKind.Slat, "MID SLAT", "SLAT", "LOWER AOA LIMIT");
            Pair("Slat_Outer", "Wing_Outer", PartKind.Slat, "OUT SLAT", "SLAT", "LOWER AOA LIMIT");
            Pair("Elevon_Inner", "Wing_Root", PartKind.Surface, "IN ELEVON", "ELEVON", "LESS PITCH");
            Pair("Elevon_Outer", "Wing_Outer", PartKind.Surface, "OUT ELEVON", "ELEVON", "LESS ROLL YAW BRAKE");
            Pair("Tiperon", "Wing_Outer", PartKind.Surface, "TIPERON", "TIPERON", "LESS ROLL");
            One("Gear_Nose", "Fuselage_Cockpit", PartKind.Gear, DamageSide.None, "NOSE GEAR", "GEAR", "NO NORMAL LANDING");
            Pair("Gear_Main", "Engine", PartKind.Gear, "GEAR", "GEAR", "NO NORMAL LANDING");
            for (int i = 0; i < list.Count; i++)
                if (above[i] != null) list[i].Parent = list.FindIndex(p => p.Name == above[i]);
            return list.ToArray();
        }

        /// <summary>The part a game object belongs to: its exact name (NX_Wing_Mid_L), the fins to the aft engine section they stand on, the root and anything
        /// unnamed to the centre fuselage; -1 without a name.</summary>
        internal static int PartOf(string name)
        {
            if (string.IsNullOrEmpty(name)) return -1;
            string n = name.StartsWith("NX_", StringComparison.Ordinal) ? name.Substring(3) : name;
            for (int i = 0; i < Parts.Length; i++) if (Parts[i].Name == n) return i;
            if (n.IndexOf("GEAR", StringComparison.OrdinalIgnoreCase) >= 0) return Leg(n);
            if (n.IndexOf("Fin_L", StringComparison.OrdinalIgnoreCase) >= 0) return EngineLeft + 2;
            if (n.IndexOf("Fin_R", StringComparison.OrdinalIgnoreCase) >= 0) return EngineRight + 2;
            return Centre;
        }

        /// <summary>Which leg a gear object is part of (GEAR_Main_L_Sprung, GEAR_Nose_Sprung).</summary>
        internal static int Leg(string name)
        {
            string n = name + "_";
            return n.IndexOf("_L_", StringComparison.Ordinal) >= 0 ? GearLeft : n.IndexOf("_R_", StringComparison.Ordinal) >= 0 ? GearRight : GearNose;
        }

        internal static bool Has(ulong parts, int part) => (parts >> part & 1) != 0;
    }

    /// <summary>
    /// The state of the airframe, worked out from what was measured. A part that came off is reported once, by its own name; what it carried is gone too but is not
    /// listed again (the outer wing takes its tiperon, elevon and slat along: "L OUT WING LOST", not four lines). A wing is only called lost when a wing part is.
    /// </summary>
    internal sealed class DamageReport
    {
        // measured
        internal readonly float[] Hp = new float[DamageRules.Count];
        internal readonly bool[] Off = new bool[DamageRules.Count];
        internal readonly bool[] EngineFailed = new bool[2], EngineDamaged = new bool[2];

        // worked out
        internal readonly PartState[] State = new PartState[DamageRules.Count];
        internal readonly DamageLevel[] Level = new DamageLevel[DamageRules.Count];
        internal readonly List<DamageFault> Faults = new List<DamageFault>(DamageRules.Count);       // the worst first
        internal ulong Lost;                        // the parts that came off by themselves (bit = part)
        internal DamageSide Engines, Wings, NoWing; // engine failed; a wing part lost or below Critical; inner or mid wing gone, so nothing is left to fly on
        internal int SurfacesGone;                  // tiperons and elevons, also those that went with a wing
        internal string EngineBanner, WingBanner, SurfaceBanner;    // the reasons to go home, or null
        internal string Banner => EngineBanner ?? WingBanner ?? SurfaceBanner;

        internal DamageLevel Worst => Faults.Count == 0 ? DamageLevel.None : Faults[0].Level;

        internal DamageReport() => Clear();

        internal void Clear()
        {
            for (int i = 0; i < Hp.Length; i++) { Hp[i] = 100f; Off[i] = false; }
        }

        bool Gone(int part)
        {
            for (; part >= 0; part = DamageRules.Parts[part].Parent) if (Off[part]) return true;
            return false;
        }

        internal void Assess()
        {
            var parts = DamageRules.Parts;
            Lost = 0;
            Engines = (EngineFailed[0] || Gone(DamageRules.EngineLeft) ? DamageSide.Left : 0) | (EngineFailed[1] || Gone(DamageRules.EngineRight) ? DamageSide.Right : 0);
            Wings = NoWing = DamageSide.None;
            SurfacesGone = 0;
            Faults.Clear();
            for (int i = 0; i < parts.Length; i++)
            {
                bool gone = Gone(i), failed = parts[i].Kind == PartKind.Engine && (Engines & parts[i].Side) != 0;
                State[i] = gone ? PartState.Gone : failed ? PartState.Failed : Hp[i] < DamageRules.Sound || Smoking(i) ? PartState.Hurt : PartState.Sound;
                if (gone && parts[i].Kind == PartKind.Surface) SurfacesGone++;
            }
            for (int i = 0; i < parts.Length; i++) Level[i] = Judge(i);
            for (int i = 0; i < parts.Length; i++)
            {
                var part = parts[i];
                if (part.Kind == PartKind.Wing && Level[i] == DamageLevel.Critical) Wings |= part.Side;
                if (State[i] == PartState.Gone && (part.Name.StartsWith("Wing_Root", StringComparison.Ordinal) || part.Name.StartsWith("Wing_Mid", StringComparison.Ordinal)))
                    NoWing |= part.Side;
                if (State[i] == PartState.Sound) continue;
                if (part.Parent >= 0 && State[part.Parent] == PartState.Gone)
                {
                    Level[i] = Level[Carrier(i)];        // drawn like the part that took it along, and not reported again
                    continue;
                }
                if (State[i] == PartState.Gone) Lost |= 1UL << i;
                Add(new DamageFault { Part = i, State = State[i], Level = Level[i], Hp = State[i] == PartState.Hurt ? Left(i) : 0f,
                    Label = State[i] == PartState.Gone ? part.GoneLabel : part.Label });
            }
            Bundle(DamageSide.Left, "L SLATS");
            Bundle(DamageSide.Right, "R SLATS");
            EngineBanner = Engines == DamageSide.None ? null : Engines == DamageSide.Left ? "ENG L FAILED - RTB" :
                Engines == DamageSide.Right ? "ENG R FAILED - RTB" : "ENG L+R FAILED - RTB";
            WingBanner = Wings == DamageSide.None ? null : WorstWing();
            int n = Math.Min(SurfacesGone, surfaceBanners.Length - 1);
            SurfaceBanner = n < 2 ? null : surfaceBanners[n] ?? (surfaceBanners[n] = n + " SURFACES LOST - RTB");
        }

        /// <summary>The faults in words, one to a line, the worst first; what does not fit in the lines is counted. Null without damage.</summary>
        internal string Text(int lines)
        {
            if (Faults.Count == 0) return null;
            var text = new StringBuilder();
            for (int i = 0; i < Faults.Count; i++)
            {
                if (i > 0) text.Append('\n');
                if (i == lines - 1 && Faults.Count > lines) return text.Append('+').Append(Faults.Count - i).Append(" MORE").ToString();
                var f = Faults[i];
                text.Append(f.Label);
                if (f.State == PartState.Gone) text.Append(" LOST");
                else if (f.State == PartState.Failed) text.Append(" FAILED");
                else text.Append(' ').Append((int)Math.Round(f.Hp)).Append('%');
            }
            return text.ToString();
        }

        bool Smoking(int part) => part == DamageRules.EngineLeft && EngineDamaged[0] || part == DamageRules.EngineRight && EngineDamaged[1];

        // hit points left; an engine that reports damage counts as 65 at most, whatever its casing has
        float Left(int part) => Smoking(part) ? Math.Min(Hp[part], 65f) : Hp[part];

        int Carrier(int part)
        {
            int top = part;
            for (int p = part; p >= 0; p = DamageRules.Parts[p].Parent) if (State[p] == PartState.Gone) top = p;
            return top;
        }

        // Red is for what can bring the aircraft down: an engine out, the airframe, a wing part, or the second tiperon / elevon. One surface, a slat or a gear leg is a caution.
        DamageLevel Judge(int i)
        {
            switch (State[i])
            {
                case PartState.Sound: return DamageLevel.None;
                case PartState.Failed: return DamageLevel.Critical;
            }
            bool gone = State[i] == PartState.Gone;
            switch (DamageRules.Parts[i].Kind)
            {
                case PartKind.Slat: case PartKind.Gear: return DamageLevel.Caution;
                case PartKind.Surface: return gone && SurfacesGone >= 2 ? DamageLevel.Critical : DamageLevel.Caution;
                default: return gone || Hp[i] < DamageRules.Critical ? DamageLevel.Critical : DamageLevel.Caution;
            }
        }

        void Add(DamageFault fault)
        {
            int at = Faults.Count;
            while (at > 0 && Compare(fault, Faults[at - 1]) < 0) at--;
            Faults.Insert(at, fault);
        }

        // the worse first: warnings, then what is gone or has failed, then the hit points left (what is gone: engine, wing and body before surfaces, gear and slats)
        static int Compare(DamageFault a, DamageFault b)
        {
            if (a.Level != b.Level) return b.Level.CompareTo(a.Level);
            bool aOut = a.State >= PartState.Failed, bOut = b.State >= PartState.Failed;
            if (aOut != bOut) return aOut ? -1 : 1;
            return aOut ? Rank(a.Part).CompareTo(Rank(b.Part)) : a.Hp.CompareTo(b.Hp);
        }

        static int Rank(int part)
        {
            switch (DamageRules.Parts[part].Kind)
            {
                case PartKind.Engine: return 0;
                case PartKind.Wing: return 1;
                case PartKind.Body: return 2;
                case PartKind.Nacelle: return 3;
                case PartKind.Surface: return 4;
                case PartKind.Gear: return 5;
                default: return 6;
            }
        }

        // two or three slats of one wing in the same state are one line
        void Bundle(DamageSide side, string label)
        {
            for (int s = (int)PartState.Hurt; s <= (int)PartState.Gone; s++)
            {
                int first = -1;
                for (int i = 0; i < Faults.Count; i++)
                {
                    var part = DamageRules.Parts[Faults[i].Part];
                    if (part.Kind != PartKind.Slat || part.Side != side || Faults[i].State != (PartState)s) continue;
                    if (first < 0) { first = i; continue; }
                    var kept = Faults[first];
                    kept.Label = label;                 // the list is sorted: the first is the worst of them
                    Faults[first] = kept;
                    Faults.RemoveAt(i--);
                }
            }
        }

        static readonly string[] surfaceBanners = new string[8];

        // The worst wing part by name; both sides at once when they are equally bad.
        string WorstWing()
        {
            for (int i = 0; i < Faults.Count; i++)
            {
                var part = DamageRules.Parts[Faults[i].Part];
                if (part.Kind != PartKind.Wing || Faults[i].Level != DamageLevel.Critical) continue;
                bool gone = Faults[i].State == PartState.Gone;
                for (int j = i + 1; j < Faults.Count; j++)
                {
                    var other = DamageRules.Parts[Faults[j].Part];
                    if (other.Kind == PartKind.Wing && other.Side != part.Side && Faults[j].Level == DamageLevel.Critical && (Faults[j].State == PartState.Gone) == gone)
                        return gone ? "L+R WING LOST - RTB" : "L+R WING DAMAGED - RTB";
                }
                return gone ? part.LostHome : part.HurtHome;
            }
            return null;
        }
    }

    /// <summary>The line that shows for four seconds when something new has gone: the worst of the new losses by name, "+2" for the others; an engine that
    /// fails or a wing part that turns critical shows its banner.</summary>
    internal struct DamagePulse
    {
        internal const float Seconds = 4f;
        ulong lost;
        DamageSide engines, wings;
        string text;
        float until;

        internal string Update(DamageReport report, float now)
        {
            if (report == null) { this = default; return null; }
            ulong added = report.Lost & ~lost;
            var engine = report.Engines & ~engines;
            var wing = report.Wings & ~wings;
            lost = report.Lost; engines = report.Engines; wings = report.Wings;
            string news = added != 0 ? Name(report, added) : engine != 0 ? report.EngineBanner : wing != 0 ? report.WingBanner : null;
            if (news != null) { text = news; until = now + Seconds; }
            return now < until ? text : null;
        }

        static string Name(DamageReport report, ulong added)
        {
            string first = null;
            int more = 0;
            for (int i = 0; i < report.Faults.Count; i++)
            {
                var fault = report.Faults[i];
                if (fault.State != PartState.Gone || !DamageRules.Has(added, fault.Part)) continue;
                if (first == null) first = fault.Label + " LOST"; else more++;
            }
            if (first == null)                          // a slat that joined others already on one line
                for (int i = 0; i < DamageRules.Count; i++) if (DamageRules.Has(added, i)) { first = DamageRules.Parts[i].Lost; break; }
            return more == 0 ? first : first + " +" + more;
        }
    }
}
