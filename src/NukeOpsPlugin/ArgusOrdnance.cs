using System.Collections.Generic;
using System.Reflection;
using UnityEngine;
using UnityEngine.UI;

namespace NukeOps.NX
{
    // Own ordnance in flight: what each missile is doing and whether the pilot may turn away. From the game's seekers:
    //  ARH  flies on the faction datalink (FactionHQ known position, dropped when it drifts 2 km off the target) until it is
    //       12 km from the target, then searches and locks on its own radar (seekerMode activeLock = pitbull). Until then
    //       someone must keep the target tracked: CRANK (keep it inside the radar cone, turn as far as the cone allows).
    //  SARH needs the launching radar's line of sight to the target to the end (SARHSeeker tracking strength): SUPPORT.
    //  IR / laser / optical: nothing the shooter can add.
    internal static class OrdnanceRules
    {
        internal enum Phase { Guided, Heat, Datalink, Search, Active, Support, Lost }
        internal enum Advice { None, Cold, Crank, Support }
        internal const int ModeActiveLock = 1, ModeActiveSearch = 2, ModePassive = 3;    // Missile.SeekerMode values
        internal const float DefaultCone = 60f, ConeMargin = 5f;

        internal static Phase Of(string seeker, int mode, bool hasTarget, bool hadTarget = true)
        {
            if (!hasTarget) return hadTarget ? Phase.Lost : Phase.Guided;
            switch (seeker)
            {
                case "ARH": return mode == ModeActiveLock ? Phase.Active : mode == ModeActiveSearch ? Phase.Search : Phase.Datalink;
                case "SARH": return Phase.Support;
                case "IR": return Phase.Heat;
                default: return Phase.Guided;
            }
        }

        internal static string Word(Phase phase)
        {
            switch (phase)
            {
                case Phase.Datalink: return "DL";
                case Phase.Search: return "SRCH";
                case Phase.Active: return "ACT";
                case Phase.Support: return "SUPT";
                case Phase.Heat: return "IR";
                case Phase.Lost: return "LOST";
                default: return "GUID";
            }
        }

        /// <summary>SARH in flight beats everything (turning away breaks it); then any ARH still on datalink; cold once all are active.</summary>
        internal static Advice For(IList<Phase> phases, int count)
        {
            bool support = false, crank = false, active = false;
            for (int i = 0; i < count; i++)
            {
                support |= phases[i] == Phase.Support;
                crank |= phases[i] == Phase.Datalink || phases[i] == Phase.Search;
                active |= phases[i] == Phase.Active;
            }
            return support ? Advice.Support : crank ? Advice.Crank : active ? Advice.Cold : Advice.None;
        }

        /// <summary>The visor word for the portal's launch solution: 0 SHOOT, 1 IN RANGE, 2 OFF NOSE (the portal's HOLD), -1 none (out of range stays on the portal).</summary>
        internal static int ShootWord(int portalKind, bool aligned, bool inRange) =>
            portalKind == 0 ? 0 : !inRange ? -1 : aligned ? 1 : 2;

        /// <summary>Does this phase need the shooter (SARH support, or ARH before it goes active)?</summary>
        internal static bool Needs(Phase phase, Advice advice) =>
            advice == Advice.Support ? phase == Phase.Support : advice == Advice.Crank && (phase == Phase.Datalink || phase == Phase.Search);

        internal static float TimeToImpact(float distance, float closing) => closing > 1f ? distance / closing : float.PositiveInfinity;

        /// <summary>Heading that puts the target at the edge of the radar cone (less a margin), on the side the pilot is already on.</summary>
        internal static float CrankHeading(float heading, float targetBearing, float cone)
        {
            float limit = Mathf.Clamp(cone - ConeMargin, 0f, 90f);      // an all-round radar: the beam, never past it
            float rel = Mathf.DeltaAngle(heading, targetBearing);
            float side = rel > 0f ? 1f : -1f;                   // target right: put it on the right edge, so turn left
            return Mathf.Repeat(targetBearing - side * limit, 360f);
        }
    }

    internal sealed class ArgusOrdnance
    {
        internal struct Shot
        {
            internal Missile Missile;
            internal string Name;
            internal OrdnanceRules.Phase Phase;
            internal float Tti, Distance;
            internal Unit Target;
            internal Vector3 TargetPosition;      // the faction's known position (HuntsmenContacts), not the unit's true one
        }

        internal const int Max = 6, Kept = 24;
        readonly List<Missile> live = new List<Missile>();
        readonly List<bool> hadTarget = new List<bool>();
        readonly List<Shot> scratch = new List<Shot>(Kept);
        readonly Shot[] shots = new Shot[Max];
        readonly OrdnanceRules.Phase[] phases = new OrdnanceRules.Phase[Max];
        Aircraft owner;
        float nextRefresh;
        internal int Count { get; private set; }
        internal OrdnanceRules.Advice Advice { get; private set; }
        internal Unit SupportTarget { get; private set; }
        internal Vector3 SupportPosition { get; private set; }
        internal Shot this[int i] => shots[i];

        static readonly FieldInfo coneField = typeof(Radar).GetField("radarCone", BindingFlags.Instance | BindingFlags.NonPublic);

        /// <summary>Own radar cone in degrees (Radar.radarCone, 0 = all round in the game), or the default when unknown.</summary>
        internal static float Cone(Aircraft aircraft)
        {
            if (aircraft != null && aircraft.radar is Radar radar && coneField != null)
            {
                float cone = (float)coneField.GetValue(radar);
                if (cone > 0f) return cone;
                return 180f;
            }
            return OrdnanceRules.DefaultCone;
        }

        void OnLaunch(Missile missile)
        {
            if (missile == null) return;
            if (live.Count >= Kept) { live.RemoveAt(0); hadTarget.RemoveAt(0); }
            live.Add(missile);
            hadTarget.Add(!missile.targetID.NotValid);
        }

        /// <summary>Follow the given aircraft's launches and refresh the list (4 Hz).</summary>
        internal void Refresh(Aircraft aircraft)
        {
            if (!ReferenceEquals(aircraft, owner))
            {
                if (owner != null) owner.onRegisterMissile -= OnLaunch;
                owner = aircraft;
                live.Clear();
                hadTarget.Clear();
                Count = 0;
                Advice = OrdnanceRules.Advice.None;
                if (owner != null) owner.onRegisterMissile += OnLaunch;
            }
            if (Time.time < nextRefresh || owner == null) return;
            nextRefresh = Time.time + 0.25f;
            for (int i = live.Count - 1; i >= 0; i--)
                if (live[i] == null || live[i].disabled) { live.RemoveAt(i); hadTarget.RemoveAt(i); }
            scratch.Clear();
            for (int i = 0; i < live.Count; i++)
            {
                var m = live[i];
                Unit target = null;
                bool has = !m.targetID.NotValid && UnitRegistry.TryGetUnit(m.targetID, out target) && target != null && !target.disabled;
                var phase = OrdnanceRules.Of(m.GetSeekerType(), (int)m.seekerMode, has, hadTarget[i]);
                float distance = 0f, tti = float.PositiveInfinity;
                var known = Vector3.zero;
                if (has)
                {
                    HuntsmenContacts.Current(owner, target, out known);
                    var to = known - m.GlobalPosition().AsVector3();
                    distance = to.magnitude;
                    var dir = distance > 1f ? to / distance : Vector3.forward;
                    var mv = m.rb != null ? m.rb.velocity : Vector3.zero;
                    var tv = target.rb != null ? target.rb.velocity : Vector3.zero;
                    tti = OrdnanceRules.TimeToImpact(distance, Vector3.Dot(mv - tv, dir));
                }
                var info = m.GetWeaponInfo();
                scratch.Add(new Shot { Missile = m, Name = info != null && !string.IsNullOrEmpty(info.shortName) ? info.shortName : "MSL",
                    Phase = phase, Tti = tti, Distance = distance, Target = has ? target : null, TargetPosition = known });
            }
            // Advice over every live launch, so a ripple of bombs never pushes out a missile that still needs the pilot.
            Count = 0;
            for (int i = 0; i < scratch.Count && Count < Max; i++) phases[Count++] = scratch[i].Phase;
            bool support = false, crank = false, active = false;
            foreach (var s in scratch)
            {
                support |= s.Phase == OrdnanceRules.Phase.Support;
                crank |= s.Phase == OrdnanceRules.Phase.Datalink || s.Phase == OrdnanceRules.Phase.Search;
                active |= s.Phase == OrdnanceRules.Phase.Active;
            }
            Advice = support ? OrdnanceRules.Advice.Support : crank ? OrdnanceRules.Advice.Crank : active ? OrdnanceRules.Advice.Cold : OrdnanceRules.Advice.None;
            // The rows: shots that need the pilot first, then the rest, newest last.
            Count = 0;
            SupportTarget = null;
            for (int pass = 0; pass < 2; pass++)
                foreach (var s in scratch)
                {
                    bool needs = s.Phase == OrdnanceRules.Phase.Support || s.Phase == OrdnanceRules.Phase.Datalink
                        || s.Phase == OrdnanceRules.Phase.Search || s.Phase == OrdnanceRules.Phase.Active;
                    if ((pass == 0) != needs || Count >= Max) continue;
                    shots[Count++] = s;
                }
            // The caret's target: the first shot the advice is about (SUPPORT: a SARH's target; CRANK: an ARH's still on datalink).
            foreach (var s in scratch)
                if (s.Target != null && OrdnanceRules.Needs(s.Phase, Advice))
                {
                    SupportTarget = s.Target;
                    SupportPosition = s.TargetPosition;
                    break;
                }
        }

        internal static string AdviceWord(OrdnanceRules.Advice advice) =>
            advice == OrdnanceRules.Advice.Cold ? "COLD OK" : advice == OrdnanceRules.Advice.Crank ? "CRANK"
            : advice == OrdnanceRules.Advice.Support ? "SUPPORT" : null;

        internal void Dispose()
        {
            if (owner != null) owner.onRegisterMissile -= OnLaunch;
            owner = null;
            live.Clear();
        }
    }

    // The combat portal strip: up to four own missiles (name, time to impact, seeker phase) and the advice line, top left of
    // the scope; a small diamond on the plot at each missile. MFD colours: ACT green, LOST red, everything else amber.
    internal sealed class OrdnanceStrip
    {
        const int Rows = 1;
        internal const float StripY = 245f, RowPx = 11f;
        readonly Text[] rows = new Text[Rows + 1];
        readonly string[] last = new string[Rows + 1];
        readonly System.Func<Vector3, Vector2> project;
        readonly System.Action<string, Vector2, Vector2, Color> line;
        float nextText;

        internal OrdnanceStrip(RectTransform parent, Font font, System.Func<Vector3, Vector2> project,
            System.Action<string, Vector2, Vector2, Color> line)
        {
            this.project = project;
            this.line = line;
            for (int i = 0; i < rows.Length; i++)
            {
                var rect = (RectTransform)new GameObject("ARGUS ordnance " + i, typeof(RectTransform)).transform;
                rect.SetParent(parent, false);
                rect.anchorMin = rect.anchorMax = rect.pivot = new Vector2(0f, 1f);
                rect.anchoredPosition = new Vector2(4f, -StripY - RowPx * i);
                rect.sizeDelta = new Vector2(152f, RowPx);
                var text = rect.gameObject.AddComponent<Text>();
                ArgusTypography.Apply(text, font, ArgusStyle.CockpitFloor, TextAnchor.MiddleLeft, true);
                text.enabled = false;
                rows[i] = text;
            }
        }

        void Diamond(ArgusOrdnance.Shot shot, Vector2 own, float radius)
        {
            if (shot.Missile == null) return;
            var p = project(shot.Missile.GlobalPosition().AsVector3());
            if ((p - own).sqrMagnitude > radius * radius) return;
            var c = Colour(shot.Phase);
            line("T_line", p + new Vector2(0, 4), p + new Vector2(4, 0), c);
            line("T_line", p + new Vector2(4, 0), p + new Vector2(0, -4), c);
            line("T_line", p + new Vector2(0, -4), p + new Vector2(-4, 0), c);
            line("T_line", p + new Vector2(-4, 0), p + new Vector2(0, 4), c);
        }

        static Color Colour(OrdnanceRules.Phase phase) =>
            phase == OrdnanceRules.Phase.Active ? ArgusStyle.MfdGreen : phase == OrdnanceRules.Phase.Lost ? ArgusStyle.MfdRed : ArgusStyle.MfdAmber;

        internal void Draw(ArgusOrdnance ordnance, Vector2 own, float radius)
        {
            int total = ordnance == null ? 0 : ordnance.Count;
            int n = Mathf.Min(total, Rows);
            bool text = Time.time >= nextText;
            if (text) nextText = Time.time + 0.5f;
            for (int i = 0; i < total; i++)
            {
                if (i >= Rows) { Diamond(ordnance[i], own, radius); continue; }
                if (i >= n) { rows[i].enabled = false; continue; }
                var shot = ordnance[i];
                rows[i].enabled = true;
                rows[i].color = Colour(shot.Phase);
                if (text)
                {
                    string tti = float.IsInfinity(shot.Tti) ? "--" : Mathf.Min(shot.Tti, 999f).ToString("0") + "s";
                    string s = $"{shot.Name}  {tti}  {OrdnanceRules.Word(shot.Phase)}" + (total > Rows ? $"  +{total - Rows}" : "");
                    if (s != last[i]) rows[i].text = last[i] = s;
                }
                Diamond(shot, own, radius);
            }
            for (int i = total; i < Rows; i++) rows[i].enabled = false;
            var advice = ordnance == null || n == 0 ? null : ArgusOrdnance.AdviceWord(ordnance.Advice);
            var row = rows[Rows];
            row.enabled = advice != null;
            if (advice == null) return;
            row.rectTransform.anchoredPosition = new Vector2(4f, -StripY - RowPx * n);
            row.color = ordnance.Advice == OrdnanceRules.Advice.Cold ? ArgusStyle.MfdGreen : ArgusStyle.MfdAmber;
            if (!ReferenceEquals(last[Rows], advice)) row.text = last[Rows] = advice;
        }
    }

    public sealed partial class TalosBus
    {
        internal readonly ArgusOrdnance Ordnance = new ArgusOrdnance();

        // The combat portal's launch solution for the locked target (its DLZ ladder and SHOOT / IN RNG / HOLD / OUT cue, which
        // already reads the selected weapon's own launch angle, so off-boresight shots count), for the visor.
        internal struct ShootSolution
        {
            internal Unit Target;
            internal Vector3 Position;      // the position the portal uses (the faction's known one)
            internal int Kind;              // visor word: 0 SHOOT, 1 IN RANGE, 2 OFF NOSE (in range, outside the launch angle), -1 none
            internal float Distance, RMin, RNe, RMax, Expires;
            internal WeaponInfo Weapon;     // the selected station's weapon (the engagement card)
            internal float Closure;         // m/s, + closing; NaN when the target is not observed now
            internal int Aspect;            // 0 hot, 1 flank, 2 cold, -1 unknown
            internal bool Seen;             // observed now (otherwise the last known position)
        }
        internal ShootSolution Shoot;

        internal void SetShoot(Unit target, Vector3 known, int kind, bool aligned, bool inRange, float distance, float rMin, float rNe, float rMax,
            WeaponInfo weapon, bool seen, float closure, int aspect) =>
            Shoot = new ShootSolution { Target = target, Position = known, Kind = OrdnanceRules.ShootWord(kind, aligned, inRange),
                Distance = distance, RMin = rMin, RNe = rNe, RMax = rMax, Expires = Time.time + 0.5f,
                Weapon = weapon, Seen = seen, Closure = seen ? closure : float.NaN, Aspect = aspect };
    }
}
