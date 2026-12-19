using System;
using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;

namespace NukeOps.NX
{
    // The calls about other people and about missiles: new contacts (only what our side's picture holds, the same as the map),
    // a radar locking on, our own weapons leaving and how they end, what to do against a missile, and the spoken status.
    // Looked at with the rest five times a second; missiles in flight every frame.
    internal sealed partial class ArgusAudio
    {
        const float BanditRange = 15000f, MergeRange = 1800f, ContactGap = 6f, NearestRange = 50000f;
        const int KeptReports = 32;

        // called once, and again only after it has been gone this long
        readonly Recall<Unit> contacts = new Recall<Unit>(60f), merged = new Recall<Unit>(15f), locks = new Recall<Unit>(8f);
        readonly HashSet<Missile> ownShots = new HashSet<Missile>();
        readonly Dictionary<long, AudioClip> reports = new Dictionary<long, AudioClip>();
        readonly float[] launchRange = new float[16];
        float nextContact, nextPicture, nextShot, nextActive;
        bool shotsKnown, jamOn, throttleOn;
        Excursion notch, crank, support;
        AudioClip statusClip;

        struct Own
        {
            internal Missile Missile;
            internal Unit Target;
            internal float Range;
            internal bool Seen, Counts;
            internal OrdnanceRules.Phase Phase;
        }
        readonly Own[] own = new Own[12];

        void AdoptContacts()
        {
            contacts.Clear();
            merged.Clear();
            locks.Clear();
            ownShots.Clear();
            Array.Clear(own, 0, own.Length);
            shotsKnown = jamOn = throttleOn = false;
            nextContact = nextPicture = nextShot = nextActive = 0f;
            notch = crank = support = default;
        }

        // ---- against a missile ----

        static AccessTools.FieldRef<Missile, MissileSeeker> seekerOf;
        static AccessTools.FieldRef<ARHSeeker, bool> homesOnJam;

        void WatchDefence(TalosBus bus, Aircraft ac, float now)
        {
            var cues = bus.Sounds;
            bool fresh = Time.time < cues.Until;
            float turn = fresh ? cues.NotchTurn : float.NaN;
            if (notch.Update(Mathf.Abs(turn) > 25f, float.IsNaN(turn), now, 0f)) Play(turn < 0f ? Tone.NotchLeft : Tone.NotchRight, 0f, false);
            // The radar jammer only weakens our return, so it helps against any radar missile; a jamming pod can draw one that
            // homes on jamming. Nothing to say once it is running, or while the laser burns: they share its capacitor.
            jamOn = fresh && cues.Radar && Time.unscaledTime - lasedAt > 1f
                && (radarJammer ? !Jamming(ac) : JammingHelps(bus, ac) && HasJammer(ac));
            var inputs = ac.GetInputs();
            throttleOn = fresh && cues.Heat && inputs != null && inputs.throttle > (throttleOn ? 0.6f : 0.75f);
        }

        // Some radar missiles home on jamming (ARHSeeker.homeOnJam) and would switch to us. "Jam it" only when at least one
        // radar missile on us can be jammed and none of them homes on it.
        static bool JammingHelps(TalosBus bus, Aircraft ac)
        {
            seekerOf ??= AccessTools.FieldRefAccess<Missile, MissileSeeker>("seeker");
            homesOnJam ??= AccessTools.FieldRefAccess<ARHSeeker, bool>("homeOnJam");
            bool jammable = false;
            var talos = bus.Talos;
            for (int i = 0; i < talos.Count; i++)
            {
                if (!(bus.Threat(i).Unit is Missile missile) || missile == null || missile.disabled
                    || missile.targetID != ac.persistentID) continue;
                var seeker = seekerOf(missile);
                if (seeker is ARHSeeker radar)
                {
                    if (homesOnJam(radar)) return false;
                    jammable = true;
                }
                else if (seeker is SARHSeeker) jammable = true;
            }
            return jammable;
        }

        static bool Jamming(Aircraft ac)
        {
            var manager = ac.countermeasureManager;
            return ac.countermeasureTrigger && manager != null && manager.activeIndex == ArgusAutoCm.Loaded<RadarJammer>(manager);
        }

        static bool HasJammer(Aircraft ac)
        {
            var stations = ac.weaponStations;
            for (int i = 0; stations != null && i < stations.Count; i++)
                if (stations[i]?.WeaponInfo != null && stations[i].WeaponInfo.jammer) return true;
            return false;
        }

        // Every frame, so that the last range we saw is where the missile really ended.
        void TrackMissiles()
        {
            var ac = watched;
            if (ac == null || ac.disabled) return;
            Vector3 origin = ac.GlobalPosition().AsVector3();
            for (int i = 0; i < launches.Length; i++)
            {
                var missile = launches[i];
                if (ReferenceEquals(missile, null)) continue;
                bool flying = missile != null && !missile.disabled;
                bool onUs = flying && missile.targetID == ac.persistentID;
                float before = launchRange[i];
                if (before <= 0f && !onUs)              // never seen on us: nothing to say about it
                {
                    if (!flying) launches[i] = null;
                    continue;
                }
                float range = flying ? Vector3.Distance(missile.GlobalPosition().AsVector3(), origin) : before;
                launchRange[i] = range;
                var fate = ArgusAudioRules.Incoming(flying, onUs, range, before);
                if (fate == Fate.Watching) continue;
                launches[i] = null;
                if (fate == Fate.Defeated && !ReferenceEquals(missile, laserKilled)) Play(Tone.Defeated, 0f, false);
            }
        }

        // ---- our own weapons: leaving, going active, what they need from us, missing ----

        void WatchOwnShots(TalosBus bus, Aircraft ac, float now)
        {
            var ordnance = bus.Ordnance;
            ordnance.Refresh(ac);           // here too, so the calls do not depend on the visor or the combat screen being up
            for (int i = 0; i < ordnance.Count; i++)
            {
                var shot = ordnance[i];
                var missile = shot.Missile;
                if (missile == null) continue;
                Follow(missile, shot);
                if (!ownShots.Add(missile) || !shotsKnown || now < nextShot) continue;
                nextShot = now + 1.5f;      // a ripple is one call
                var info = missile.GetWeaponInfo();
                if (info == null) continue;
                bool air = info.effectiveness.antiAir > info.effectiveness.antiSurface;
                string seeker = missile.GetSeekerType();
                Play(info.bomb || info.glideBomb ? Tone.BombsAway : !air ? Tone.Rifle
                    : seeker == "IR" ? Tone.FoxTwo : seeker == "SARH" ? Tone.FoxOne : Tone.FoxThree, 0f, false);
            }
            shotsKnown = true;
            // said when it stays true for a moment (the shot call goes first), once until it stops being true
            var advice = ordnance.Advice;
            if (support.Update(advice == OrdnanceRules.Advice.Support, advice != OrdnanceRules.Advice.Support, now, 1.2f))
                Play(Tone.Support, 0f, false);
            if (crank.Update(advice == OrdnanceRules.Advice.Crank, advice != OrdnanceRules.Advice.Crank, now, 1.2f))
                Play(Tone.Crank, 0f, false);
        }

        void Follow(Missile missile, ArgusOrdnance.Shot shot)
        {
            int free = -1;
            for (int i = 0; i < own.Length; i++)
            {
                if (ReferenceEquals(own[i].Missile, missile))
                {
                    if (shot.Phase == OrdnanceRules.Phase.Active && own[i].Phase != OrdnanceRules.Phase.Active && Time.time >= nextActive)
                    {
                        nextActive = Time.time + 3f;        // a ripple going active is one call
                        Play(Tone.Active, 0f, false);
                    }
                    own[i].Phase = shot.Phase;
                    if (shot.Target != null) own[i].Target = shot.Target;
                    return;
                }
                if (free < 0 && ReferenceEquals(own[i].Missile, null)) free = i;
            }
            if (free < 0) return;
            var info = missile.GetWeaponInfo();
            own[free] = new Own { Missile = missile, Target = shot.Target, Phase = shot.Phase,
                Counts = info != null && info.missile && !info.bomb && !info.glideBomb };
        }

        // Every frame: how far each of ours is from what it was fired at, and "Missed" when it ends well short.
        void TrackOwn()
        {
            var ac = watched;
            if (ac == null) return;
            for (int i = 0; i < own.Length; i++)
            {
                var missile = own[i].Missile;
                if (ReferenceEquals(missile, null)) continue;
                var target = own[i].Target;
                if (missile != null && !missile.disabled)
                {
                    if (target == null) continue;
                    own[i].Seen = HuntsmenContacts.Current(ac, target, out var known);
                    own[i].Range = Vector3.Distance(missile.GlobalPosition().AsVector3(), known);
                    continue;
                }
                var gone = own[i];
                own[i] = default;
                if (gone.Counts && ArgusAudioRules.Missed(target != null && !target.disabled, gone.Seen, gone.Range) && !StillFlyingAt(target))
                    Play(Tone.Missed, 0f, false);
            }
        }

        bool StillFlyingAt(Unit target)
        {
            for (int i = 0; i < own.Length; i++)
                if (own[i].Missile != null && !own[i].Missile.disabled && own[i].Target == target) return true;
            return false;
        }

        // ---- the picture: new bandits and air defences, and radars locking on ----

        void WatchContacts(TalosBus bus, Aircraft ac, float now)
        {
            if (now < nextPicture) return;
            nextPicture = now + 1f;
            var cues = bus.Sounds;
            // in a missile fight nothing about new contacts, but what is still there is still noted
            bool quiet = (Time.time < cues.Until && cues.Defending) || !board.Free(Time.unscaledTime);
            var origin = ac.GlobalPosition().AsVector3();
            float nose = TalosBus.Heading(ac.transform.forward);
            var talos = bus.Talos;
            Unit locker = null;
            float lockBearing = 0f;
            for (int i = 0; i < talos.Count; i++)
            {
                var threat = bus.Threat(i);
                if (threat.Unit == null || threat.Unit is Missile || threat.Stage != ThreatStage.Guide || !threat.BearingKnown
                    || locks.Same(threat.Unit, now) || locker != null) continue;
                locker = threat.Unit;
                lockBearing = ArgusRules.RelativeHeading(threat.Bearing, nose);
            }
            var hq = ac.NetworkHQ;
            Unit nearest = null, close = null;
            Tone kind = Tone.Bandit;
            float best = float.PositiveInfinity, bearing = 0f, rise = 0f;
            if (hq != null)
                foreach (var pair in hq.trackingDatabase)
                {
                    var track = pair.Value;
                    if (track == null || !track.Observed() || !track.TryGetUnit(out var unit) || !Foe(hq, unit)) continue;
                    var delta = track.GetPosition().AsVector3() - origin;
                    float distance = delta.magnitude;
                    Tone what;
                    if (unit is Aircraft)
                    {
                        if (distance < MergeRange * 2f && merged.Same(unit, now)) { contacts.Called(unit, now); continue; }
                        if (distance < MergeRange) { close = unit; continue; }
                        if (distance > BanditRange) continue;
                        what = Tone.Bandit;
                    }
                    else if (!Threatens(unit, distance, out what, out float reach) || distance >= reach * 1.1f) continue;
                    if (contacts.Same(unit, now) || distance >= best) continue;
                    best = distance;
                    nearest = unit;
                    kind = what;
                    bearing = ArgusRules.RelativeHeading(TalosBus.Heading(delta), nose);
                    rise = Mathf.Atan2(delta.y, new Vector2(delta.x, delta.z).magnitude) * Mathf.Rad2Deg;
                }
            if (quiet) return;
            if (locker != null)
            {
                if (Report(Tone.RadarLock, lockBearing, null, null)) locks.Called(locker, now);
                return;
            }
            if (close != null)
            {
                if (Play(Tone.Merge, 0f, false)) { merged.Called(close, now); contacts.Called(close, now); }
                return;
            }
            if (nearest == null || now < nextContact) return;
            var height = kind != Tone.Bandit ? (Tone?)null : ArgusAudioRules.Height(rise);
            if (!Report(kind, bearing, Range(best), height)) return;
            contacts.Called(nearest, now);
            nextContact = now + ContactGap;
        }

        static bool Foe(FactionHQ hq, Unit unit) =>
            unit != null && !unit.disabled && !(unit is Missile) && unit.NetworkHQ != null && unit.NetworkHQ != hq;

        // An air defence with something that reaches aircraft, which kind it is and how far it reaches.
        static bool Threatens(Unit unit, float distance, out Tone kind, out float reach)
        {
            float missiles = 0f, guns = 0f;
            var stations = unit.weaponStations;
            for (int i = 0; stations != null && i < stations.Count; i++)
            {
                var info = stations[i]?.WeaponInfo;
                if (info == null || info.effectiveness.antiAir <= 0.2f) continue;
                if (info.missile) missiles = Mathf.Max(missiles, info.targetRequirements.maxRange);
                else if (info.gun) guns = Mathf.Max(guns, info.targetRequirements.maxRange);
            }
            reach = Mathf.Max(missiles, guns);
            kind = unit is Ship ? Tone.Warship : missiles <= 0f ? Tone.TripleA
                : unit.definition != null && unit.definition.typeIdentity.radar > 0 ? Tone.Sam : Tone.HeatSam;
            return reach > 0f;
        }

        static string Range(float metres) => ArgusAudioRules.Range(metres, (int)PlayerSettings.unitSystem != 0);

        // "SAM, ten o'clock, fifteen kilometres" / "Bandit, two o'clock, high, eight kilometres": the pieces joined into one call.
        bool Report(Tone what, float bearing, string range, Tone? height)
        {
            var clock = ArgusAudioRules.Clock(bearing);
            float now = Time.unscaledTime;
            bool chained = board.WordsOnly(what, now);
            int far = range == null ? 0 : int.Parse(range.Substring(2)) * 2 + (range[0] == 'N' ? 1 : 0);
            long key = ((long)what << 32) | ((long)clock << 24) | ((long)(height.HasValue ? (int)height.Value + 1 : 0) << 16)
                | ((long)far << 1) | (chained ? 1L : 0L);
            if (!reports.TryGetValue(key, out var clip))
            {
                var parts = new List<float[]>();
                int rate = 0;
                if (!chained) parts.Add(Voice(what + ".lead", out _));
                parts.Add(Voice(what.ToString(), out rate));
                parts.Add(Voice(clock.ToString(), out _));
                // one order for every threat call (director 2026-12-16, as the VWS mod): what, where, high / low, then how far
                if (height.HasValue) parts.Add(Voice(height.Value.ToString(), out _));
                if (range != null) parts.Add(Voice(range, out _));
                if (parts.Contains(null)) return false;
                if (reports.Count >= KeptReports) ForgetReports();
                reports[key] = clip = Make("ARGUS_" + what, ArgusAudioRules.Join(parts.ToArray()), rate);
            }
            return clip != null && Play(what, Pan(bearing), false, clip);
        }

        void ForgetReports()
        {
            foreach (var clip in reports.Values)
                if (clip != null && clip != warning.clip) Destroy(clip);
            reports.Clear();
        }

        // ---- "Status": fuel, what is left to shoot, and the nearest threat ----

        static void Count(Aircraft ac, out int missiles, out int bombs, out int guns)
        {
            missiles = bombs = guns = 0;
            var stations = ac.weaponStations;
            for (int i = 0; stations != null && i < stations.Count; i++)
            {
                var info = stations[i]?.WeaponInfo;
                if (info == null || info.cargo || info.troops || info.energy || info.jammer) continue;
                if (info.gun) guns += stations[i].Ammo;
                else if (info.bomb || info.glideBomb) bombs += stations[i].Ammo;
                else missiles += stations[i].Ammo;
            }
        }

        bool SayStatus(TalosBus bus)
        {
            var ac = bus.Jet;
            if (ac == null) return false;
            var parts = new List<float[]>();
            int rate = 0;
            parts.Add(Voice("Status.lead", out _));
            parts.Add(Voice("Status", out rate));
            float kg = 0f, capacity = 0f;
            var tanks = ac.GetFuelTanks();
            for (int i = 0; tanks != null && i < tanks.Count; i++)
                if (tanks[i] != null) { kg += tanks[i].GetLevel(); capacity += tanks[i].GetCapacity(); }
            if (capacity > 0f) parts.Add(Voice(ArgusAudioRules.Fuel(kg / capacity), out _));
            Count(ac, out int missiles, out int bombs, out int guns);
            if (missiles > 0) { parts.Add(Voice("Missiles", out _)); parts.Add(Voice(ArgusAudioRules.Number(missiles), out _)); }
            if (bombs > 0) { parts.Add(Voice("Bombs", out _)); parts.Add(Voice(ArgusAudioRules.Number(bombs), out _)); }
            if (missiles + bombs == 0) parts.Add(Voice((guns > 0 ? Tone.GunsOnly : Tone.Winchester).ToString(), out _));
            LaserStatus(ac, parts);
            NearestThreat(ac, parts);
            if (parts.Contains(null)) return false;
            if (statusClip != null && statusClip != warning.clip) Destroy(statusClip);
            statusClip = Make("ARGUS_status", ArgusAudioRules.Join(parts.ToArray()), rate);
            // kept in the clip tables so that a status that has to wait is still this status
            clips[(int)Tone.Status] = words[(int)Tone.Status] = statusClip;
            return Play(Tone.Status, 0f, false);
        }

        void NearestThreat(Aircraft ac, List<float[]> parts)
        {
            var hq = ac.NetworkHQ;
            var origin = ac.GlobalPosition().AsVector3();
            var kind = Tone.Bandit;
            float best = NearestRange, bearing = 0f;
            bool found = false;
            if (hq != null)
                foreach (var pair in hq.trackingDatabase)
                {
                    var track = pair.Value;
                    if (track == null || !track.Observed() || !track.TryGetUnit(out var unit) || !Foe(hq, unit)) continue;
                    var delta = track.GetPosition().AsVector3() - origin;
                    float distance = delta.magnitude;
                    var what = Tone.Bandit;
                    if (distance >= best || (!(unit is Aircraft) && !Threatens(unit, distance, out what, out _))) continue;
                    best = distance;
                    kind = what;
                    bearing = ArgusRules.RelativeHeading(TalosBus.Heading(delta), TalosBus.Heading(ac.transform.forward));
                    found = true;
                }
            if (!found) { parts.Add(Voice("NoThreats", out _)); return; }
            parts.Add(Voice("Nearest", out _));
            parts.Add(Voice(kind.ToString(), out _));
            parts.Add(Voice(ArgusAudioRules.Clock(bearing).ToString(), out _));
            parts.Add(Voice(Range(best), out _));
        }
    }
}
