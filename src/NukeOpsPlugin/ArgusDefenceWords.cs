using System.Collections.Generic;
using System.Text;

namespace NukeOps.NX
{
    // What the visor says about the defences: which button is the pilot's to press, what the jet does by itself, what is
    // holding it back, and what beat a missile. No Unity types, so it can be tested outside the game.
    //
    // One rule for every word here: an order starts with a verb (PRESS FLARES, ROLL LEFT); something the jet is doing by itself
    // never does (FLARING, LASER FIRING). A pilot must be able to tell the two apart without knowing the settings.

    /// <summary>Why the belly laser would not fire at a missile now. None: it would.</summary>
    internal enum LaserHold : byte { None, NotFitted, Off, Failed, Gear, Ground, Pilot, NotSelected, Pulse, Charging }

    /// <summary>What ended a missile. Unsure covers the pilot's own flying, terrain, and decoys nobody can be sure about.</summary>
    internal enum DefeatBy : byte { Unsure, Laser, Decoy, Dircm }

    /// <summary>Everything the status line shows, read once per look.</summary>
    internal struct DefenceStatus
    {
        internal bool Blocked;                              // online, and the host does not allow automation
        internal LaserHold Laser;
        internal bool LaserFiring;
        internal bool DecoyFitted, DecoyAuto, DecoyOut, DecoyIgnored;    // ignored: out, but no missile is following it
        internal int DecoysLeft, DecoyHolds;
        internal bool FlaresFitted, JammerFitted, PressAuto;
        internal Decoy Pressed;                             // what the countermeasure button is doing now, whoever holds it
        internal bool DircmFitted, DircmAuto, DircmPower, DircmFiring, DircmCooling;     // cooling: every turret has spent its shots
    }

    internal static class DefenceWords
    {
        internal const string Evade = "DEFEND", Break = "BREAK", Missile = "MSL", PressFlares = "POP FLARES", PressJammer = "ENGAGE JAMMER",
            PickFlares = "SELECT FLARES", PickJammer = "SELECT JAMMER", Flaring = "FLARING", Jamming = "JAMMING",
            LaserFiring = "LASER FIRING", LaserNext = "LASER TRACK", DecoyHasIt = "DECOYED";

        // Earlier than the automatic timing (AutoCmRules): a pilot needs a moment to react. As ArgusGuides.MissileCue.
        internal const float PressFlaresAt = 6f, PressJammerAt = 10f;

        /// <summary>The countermeasure the pilot must press for this missile, because nothing will press it for them.
        /// automatic: "Automatic flares and jammer" is on and able. It never feeds the planner: this is only what is shown.</summary>
        internal static Decoy Press(in Incoming m, in Call call, bool automatic, bool flares, bool jammer)
        {
            float t = m.TimeToGo;
            if (automatic || m.Captured || float.IsNaN(t) || float.IsInfinity(t) || t < 0f) return Decoy.None;
            if (call.Effect == Effect.Beaten || call.Effect == Effect.Working) return Decoy.None;
            if (m.Seeker == "IR") return flares && m.OnUs && t <= PressFlaresAt ? Decoy.Flare : Decoy.None;
            if (m.Seeker != "ARH" && m.Seeker != "SARH") return Decoy.None;
            // The jammer drinks from the laser's capacitor, does nothing to a radar that is not on yet, and is not needed while hidden.
            if (!jammer || m.Hidden || (call.Do & Act.Laser) != 0 || (m.Seeker == "ARH" && !m.SeekerLit)) return Decoy.None;
            return t <= PressJammerAt ? Decoy.Jam : Decoy.None;
        }

        /// <summary>The words beside a missile. word: what matters most; detail: a second thing to do or know, else null.
        /// press: from Press. pressed: what the button is doing now. picked: what the button is set to (None: something else, such
        /// as the towed decoy; null: not known, so only the button is named).</summary>
        internal static string Threat(in Incoming m, in Call call, Decoy press, Decoy pressed, Decoy? picked, out string detail)
        {
            detail = null;
            if (call.Effect == Effect.Beaten) return Missile;
            bool set = picked == null || picked == press;
            string order = press == Decoy.None ? null : press == pressed ? (press == Decoy.Flare ? Flaring : Jamming)
                : press == Decoy.Flare ? (set ? PressFlares : PickFlares) : (set ? PressJammer : PickJammer);
            if ((call.Do & Act.Break) != 0) { detail = order; return Break; }
            if (m.Captured) { detail = DecoyHasIt; return Missile; }
            string evade = (call.Do & Act.Move) != 0 ? Evade : null;
            if (order != null) { detail = evade; return order; }
            if ((call.Do & Act.Laser) != 0) return call.Plan == LaserPlan.Burning ? LaserFiring : LaserNext;
            if ((call.Do & Act.Flares) != 0) { detail = evade; return Flaring; }
            if ((call.Do & Act.Jam) != 0) { detail = evade; return Jamming; }
            return evade ?? Missile;
        }

        internal static string Defeated(int count, DefeatBy by, Decoy running)
        {
            string head = count > 1 ? count + " MISSILES DEFEATED" : "MISSILE DEFEATED";
            switch (by)
            {
                case DefeatBy.Laser: return head + " - LASER";
                case DefeatBy.Decoy: return head + " - DECOY";
                case DefeatBy.Dircm: return head + " - DIRCM";
            }
            // Never credited: the missile may have missed for another reason. Only what was running is stated.
            return running == Decoy.Jam ? head + " - JAMMING" : running == Decoy.Flare ? head + " - FLARING" : head;
        }

        internal static string Why(LaserHold hold)
        {
            switch (hold)
            {
                case LaserHold.Off: return "OFF";
                case LaserHold.Failed: return "FAULT";
                case LaserHold.Gear: return "INHIBIT GEAR";
                case LaserHold.Ground: return "INHIBIT GND";
                case LaserHold.Pilot: return "MANUAL";
                case LaserHold.NotSelected: return "NOT SELECTED";
                case LaserHold.Pulse: case LaserHold.Charging: return "CHARGING";
                default: return "READY";
            }
        }

        /// <summary>"AUTO  LASER READY  DECOY x2  FLARES/JAMMER OFF  DIRCM READY". Good: it will act, or is acting, by itself.
        /// Idle: it will not, that one is the pilot's. Warn: switched on but not able now. Each argument is a rich-text colour.</summary>
        internal static string Status(in DefenceStatus s, string good, string idle, string warn)
        {
            if (s.Blocked) return Tag(idle, "AUTO DEFENCES OFF ONLINE");
            bool laser = s.Laser != LaserHold.NotFitted, press = s.FlaresFitted || s.JammerFitted;
            bool any = (laser && s.Laser != LaserHold.Off) || (s.DecoyFitted && s.DecoyAuto) || (press && s.PressAuto) || (s.DircmFitted && s.DircmAuto);
            bool busy = s.DecoyOut || s.Pressed != Decoy.None;
            if (!any && !busy) return Tag(idle, "DEFENCES MANUAL");
            var text = new StringBuilder(200);
            text.Append(Tag(idle, "AUTO"));
            if (laser)
                Item(text, s.LaserFiring ? good : s.Laser == LaserHold.Off ? idle : s.Laser == LaserHold.None ? good : warn,
                    "LASER " + (s.LaserFiring ? "FIRING" : Why(s.Laser)));
            if (s.DecoyFitted)
                Item(text, s.DecoyHolds > 0 ? good : s.DecoyIgnored ? warn : s.DecoyOut ? good : s.DecoysLeft <= 0 ? warn : s.DecoyAuto ? good : idle,
                    s.DecoyHolds > 1 ? "DECOYED " + s.DecoyHolds : s.DecoyHolds == 1 ? DecoyHasIt : s.DecoyIgnored ? "DECOY REJECTED" : s.DecoyOut ? "DECOY DEPLOYED"
                    : s.DecoysLeft <= 0 ? "DECOY EXPENDED" : s.DecoyAuto ? "DECOY x" + s.DecoysLeft : "DECOY OFF");
            if (press)
            {
                string what = s.FlaresFitted && s.JammerFitted ? "FLARES/JAMMER" : s.FlaresFitted ? "FLARES" : "JAMMER";
                Item(text, s.PressAuto ? good : idle, s.Pressed == Decoy.Flare ? Flaring : s.Pressed == Decoy.Jam ? Jamming
                    : what + (s.PressAuto ? " READY" : " OFF"));
            }
            if (s.DircmFitted)
                Item(text, !s.DircmAuto ? idle : s.DircmFiring || (s.DircmPower && !s.DircmCooling) ? good : warn,
                    !s.DircmAuto ? "DIRCM OFF" : s.DircmFiring ? "DIRCM FIRING" : s.DircmCooling ? "DIRCM COOLING" : s.DircmPower ? "DIRCM READY" : "DIRCM NO POWER");
            return text.ToString();
        }

        /// <summary>Changes exactly when the text would, so the line is only rebuilt then.</summary>
        internal static long StatusKey(in DefenceStatus s)
        {
            long key = (long)s.Laser;
            void Bit(bool on) => key = key << 1 | (on ? 1L : 0L);
            Bit(s.Blocked); Bit(s.LaserFiring); Bit(s.DecoyFitted); Bit(s.DecoyAuto); Bit(s.DecoyOut); Bit(s.DecoyIgnored);
            Bit(s.FlaresFitted); Bit(s.JammerFitted); Bit(s.PressAuto); Bit(s.DircmFitted); Bit(s.DircmAuto); Bit(s.DircmPower); Bit(s.DircmFiring); Bit(s.DircmCooling);
            key = key << 2 | (long)s.Pressed;
            key = key << 5 | (long)System.Math.Max(0, System.Math.Min(31, s.DecoysLeft));
            return key << 5 | (long)System.Math.Max(0, System.Math.Min(31, s.DecoyHolds));
        }

        /// <summary>The part of the status a switch changes: a change here shows the line for a moment even in quiet flight.</summary>
        internal static int SwitchKey(in DefenceStatus s) => (s.Blocked ? 1 : 0) | (s.Laser == LaserHold.Off ? 2 : 0) | (s.Laser == LaserHold.NotFitted ? 4 : 0)
            | (s.DecoyAuto ? 8 : 0) | (s.PressAuto ? 16 : 0) | (s.DircmAuto ? 32 : 0);

        static void Item(StringBuilder text, string colour, string words) => text.Append("   ").Append(Tag(colour, words));
        static string Tag(string colour, string words) => colour == null ? words : "<color=" + colour + ">" + words + "</color>";
    }

    /// <summary>Remembers what was on each missile, to say what beat it. Fed ten times a second and by the turrets.</summary>
    internal sealed class DefeatCauses
    {
        // The beam must have been on it to the end (as ArgusAudioRules.LaserKilled); a towed decoy's catch may fly on past it; flares
        // and jamming are only ever reported as running.
        internal const float LaserFresh = 0.5f, DecoyFresh = 3f, PressFresh = 2f;

        struct Record { internal float Laser, Decoy, Dircm, Press; internal Decoy Pressed; }
        readonly Dictionary<int, Record> records = new Dictionary<int, Record>();

        Record Of(int id) => records.TryGetValue(id, out var r) ? r
            : new Record { Laser = float.NegativeInfinity, Decoy = float.NegativeInfinity, Dircm = float.NegativeInfinity, Press = float.NegativeInfinity };

        /// <summary>One look at a missile still coming. relocked: a heat missile sees us again, so an earlier DIRCM break did not beat it.</summary>
        internal void Look(int id, float now, bool laser, bool decoy, bool relocked, Decoy pressed)
        {
            var r = Of(id);
            if (laser) r.Laser = now;
            if (decoy) r.Decoy = now;
            if (relocked) r.Dircm = float.NegativeInfinity;
            if (pressed != Decoy.None) { r.Press = now; r.Pressed = pressed; }
            records[id] = r;
        }

        internal void Dircm(int id, float now)
        {
            var r = Of(id);
            r.Dircm = now;
            records[id] = r;
        }

        /// <summary>What beat it. destroyed: it blew up or was shot down, rather than losing us and flying on.</summary>
        internal DefeatBy Judge(int id, float now, bool destroyed, out Decoy running)
        {
            var r = Of(id);
            records.Remove(id);
            running = now - r.Press <= PressFresh ? r.Pressed : Decoy.None;
            if (destroyed && now - r.Laser <= LaserFresh) return DefeatBy.Laser;
            if (now - r.Decoy <= DecoyFresh) return DefeatBy.Decoy;
            return !float.IsNegativeInfinity(r.Dircm) ? DefeatBy.Dircm : DefeatBy.Unsure;
        }

        internal void Forget(int id) => records.Remove(id);
        internal void Clear() => records.Clear();
    }

    /// <summary>What to call several missiles beaten at about the same time.</summary>
    internal struct DefeatNote
    {
        internal const float Shown = 4f;
        int count;
        DefeatBy by;
        Decoy running;
        float until;
        string text;

        internal void Add(DefeatBy cause, Decoy press, float now)
        {
            if (now >= until) count = 0;
            by = count == 0 || by == cause ? cause : DefeatBy.Unsure;
            running = count == 0 || running == press ? press : Decoy.None;
            count++;
            until = now + Shown;
            text = DefenceWords.Defeated(count, by, running);
        }

        internal int Count(float now) => now < until ? count : 0;
        internal string Text(float now) => now < until ? text : null;
        internal void Clear() => this = default;
    }
}
