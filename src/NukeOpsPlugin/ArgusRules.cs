namespace NukeOps.NX
{
    public enum ArgusMode : byte { Full, Combat, Standby }
    public enum ArgusSeverity : byte { Nominal, Info, Caution, Critical }
    [System.Flags]
    internal enum TargetClass : byte { None = 0, Air = 1, Ground = 2, Ship = 4, Emitter = 8 }

    public struct ArgusState
    {
        public ArgusMode Mode;
        public bool RtbActive;
        public bool PulseFuelPanel, PulseDamagePanel;
        public bool WeaponMismatch, BayStealthWarn, PulseStoresPanel;
        public string RecommendedWeapon, MismatchPrompt;
        public int RecommendedStation;
        public bool HasDestination;
        public float RtbHeadingDeg, RtbDistanceM;
        public string BannerText;
        // Stable headline of BannerText: details such as range may change without a new advisory.
        public string BannerHead;
        public string DamageText, RtbReason;
        public ArgusSeverity BannerSeverity;
    }

    internal static class ArgusRules
    {
        internal static ArgusMode Next(ArgusMode mode) =>
            mode == ArgusMode.Full ? ArgusMode.Combat :
            mode == ArgusMode.Combat ? ArgusMode.Standby : ArgusMode.Full;

        /// <summary>The state ARGUS runs in. Standby as a state means switched off; Standby as the pilot's setting only hides the
        /// visor, so it runs as Combat (nothing extra to show) with every warning and defence working.</summary>
        internal static ArgusMode Running(bool enabled, ArgusMode setting) =>
            !enabled ? ArgusMode.Standby : setting == ArgusMode.Standby ? ArgusMode.Combat : setting;

        internal static ArgusState Fuel(ArgusMode mode, float kg, float capacity, int reserve)
        {
            bool bingo = (mode == ArgusMode.Full || mode == ArgusMode.Combat)
                && capacity > 0 && kg >= 0 && kg <= reserve;
            return new ArgusState {
                Mode = mode, RtbActive = bingo, PulseFuelPanel = bingo,
                BannerText = bingo ? "ARGUS: BINGO - RTB" : null,
                RtbReason = bingo ? "BINGO" : null,
                BannerSeverity = bingo ? ArgusSeverity.Caution : ArgusSeverity.Nominal
            };
        }
        internal static void Damage(ref ArgusState state, DamageSide engine, DamageSide wing, string loss)
        {
            if (state.Mode != ArgusMode.Full && state.Mode != ArgusMode.Combat) return;
            state.PulseDamagePanel = loss != null;
            state.DamageText = loss;
            if (engine == DamageSide.None && wing == DamageSide.None) return;
            state.RtbActive = true;
            state.BannerSeverity = ArgusSeverity.Critical;
            state.BannerText = DamageBanner(engine, wing);
            state.RtbReason = state.BannerText;
            if (loss == state.BannerText) state.DamageText = null;
        }

        internal static string DamageBanner(DamageSide engine, DamageSide wing)
        {
            // The MFD's words: engines "ENG L / ENG R" with OK / DAMAGED / FAILED, wings as the damage page names them.
            if (engine != DamageSide.None)
                return engine == DamageSide.Left ? "ENG L FAILED - RTB" :
                    engine == DamageSide.Right ? "ENG R FAILED - RTB" : "ENG L+R FAILED - RTB";
            if (wing == DamageSide.None) return null;
            return wing == DamageSide.Left ? "L WING DAMAGED - RTB" :
                wing == DamageSide.Right ? "R WING DAMAGED - RTB" : "L+R WING DAMAGED - RTB";
        }

        internal static float RelativeHeading(float destination, float view) =>
            ((destination - view + 540f) % 360f) - 180f;

        /// <summary>A relative bearing (+ right) as a clock hour: 12 ahead, 3 right, 6 behind, 9 left.</summary>
        internal static int ClockHour(float relative)
        {
            int hour = ((int)System.Math.Round(relative / 30f) % 12 + 12) % 12;
            return hour == 0 ? 12 : hour;
        }

        internal static bool WeaponMatches(TargetClass effective, TargetClass target) => (effective & target) != 0;
        internal static int WeaponRank(int priority, TargetClass effective, TargetClass target,
            float minimum, float maximum, float distance)
        {
            if (!WeaponMatches(effective, target)) return 0;
            if (distance < minimum || (maximum > 0f && distance > maximum)) return 1;
            return priority + ((effective & target & TargetClass.Emitter) != 0 ? 20 : 0);
        }
        internal static float GhostAlpha(float age, float maximum) => System.Math.Max(0f, 1f - age / maximum);
        internal static bool UseSlot(ref int slots, bool hasCue)
        {
            if (!hasCue || slots <= 0) return false;
            slots--;
            return true;
        }

        // Defensive advisories (brief 3: defence before guidance and utility) replace an equal-severity banner.
        internal static void Banner(ref ArgusState state, string text, ArgusSeverity severity, string head = null,
            bool defensive = false)
        {
            if (text == null || (state.BannerText != null
                && (defensive ? state.BannerSeverity > severity : state.BannerSeverity >= severity))) return;
            state.BannerText = text;
            state.BannerHead = head ?? text;
            state.BannerSeverity = severity;
        }

        // Advisory details. The cockpit strip is 135 px wide, so each line stays under about 30 characters.
        internal static int Degrees(float heading) => ((int)System.Math.Round(heading) % 360 + 360) % 360;
        internal static int Km(float metres) => System.Math.Max(0, System.Math.Min(999, (int)System.Math.Round(metres / 1000f)));
        internal static long Key(int a, int b, int c = 0) => ((long)a << 40) ^ ((long)b << 20) ^ c;

        static string Course(int heading, int km) => heading.ToString("000") + "/" + km + "KM";

        // "ARGUS: BINGO - RTB" -> "ARGUS: BINGO RTB 090/38KM"
        internal static string RouteBanner(string banner, int heading, int km) =>
            (banner.EndsWith(" - RTB", System.StringComparison.Ordinal) ? banner.Substring(0, banner.Length - 6) + " RTB" : banner)
            + " " + Course(heading, km);

        internal static string EmitterBanner(string kind, int bearing, int km, string weapon) =>
            "TALOS: " + kind + " " + Course(bearing, km) + (weapon != null ? " - " + weapon : "");

        internal static string SaturatedBanner(int missiles) =>
            missiles > 0 ? Talos + System.Math.Min(missiles, 9) + "X MSL - " + HadesSaturated : Talos + HadesSaturated;

        // One vocabulary: the visor pill shows these words, the cockpit banner shows them after the "TALOS: " source tag.
        internal const string Talos = "TALOS: ", Argus = "ARGUS: ";
        // An order starts with its verb and names the laser as what it is, not by its project name.
        internal const string HadesSaturated = "LASER TOO LATE", HadesMaskedLeft = "ROLL LEFT FOR LASER",
            HadesMaskedRight = "ROLL RIGHT FOR LASER", HadesTurnLeft = "TURN LEFT FOR LASER", HadesTurnRight = "TURN RIGHT FOR LASER",
            HadesHasIt = "LASER HAS IT - FLY STRAIGHT", HadesEngaging = "LASER FIRING", HadesReady = "LASER READY",
            HadesLowCap = "LASER CHARGING", EmitterIsolated = "RADAR HIGHLIGHTED", BaysOpen = "BAYS OPEN - RADAR";

        /// <summary>A banner without its "TALOS: " / "ARGUS: " source tag (the cockpit ticker marks the source with its pip).</summary>
        internal static string Untagged(string banner)
        {
            if (banner == null) return null;
            if (banner.StartsWith(Talos, System.StringComparison.Ordinal)) return banner.Substring(Talos.Length);
            if (banner.StartsWith(Argus, System.StringComparison.Ordinal)) return banner.Substring(Argus.Length);
            return banner;
        }
    }

    // Holds one composed string until its inputs change, so a steady advisory allocates nothing per tick.
    internal struct TextCache
    {
        object source;
        long key;
        string text;

        internal bool TryGet(object owner, long value, out string cached)
        {
            cached = text;
            return text != null && ReferenceEquals(source, owner) && key == value;
        }

        internal string Store(object owner, long value, string composed)
        {
            source = owner;
            key = value;
            return text = composed;
        }
    }

    [System.Flags]
    internal enum DamageSide : byte { None = 0, Left = 1, Right = 2, Both = 3 }

    internal struct DamagePulse
    {
        uint previous;
        DamageSide previousEngine, previousWing;
        uint recent;
        DamageSide recentEngine, recentWing;
        float until;
        internal string Update(uint lost, DamageSide engine, DamageSide wing, string[] labels, float now)
        {
            uint added = lost & ~previous;
            var newEngine = engine & ~previousEngine;
            var newWing = wing & ~previousWing;
            previous = lost;
            previousEngine = engine;
            previousWing = wing;
            if (added != 0 || newEngine != 0 || newWing != 0)
            {
                until = now + 4f;
                recent = added;
                recentEngine = newEngine == 0 ? 0 : engine;
                recentWing = newWing == 0 ? 0 : wing;
            }
            if (now >= until) return null;
            recent &= lost;
            recentEngine &= engine;
            recentWing &= wing;
            if (recent == 0) return ArgusRules.DamageBanner(recentEngine, recentWing);
            if ((recent & (recent - 1)) != 0) return "MULTIPLE PARTS LOST";
            int index = 0;
            for (uint bit = recent; (bit >>= 1) != 0;) index++;
            return labels[index];
        }
    }

    // One instance per aircraft. A suppressed edge is never replayed later.
    internal struct AdvisoryTransition
    {
        bool active;
        float next;
        internal bool Entered(bool condition, float now, float cooldown)
        {
            bool entered = condition && !active;
            active = condition;
            if (!entered || now < next) return false;
            next = now + cooldown;
            return true;
        }
    }
}
