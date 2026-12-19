using System;

namespace NukeOps.NX
{
    // What ARGUS can say and which call wins. No Unity types (tools/tests/test_argus_audio.py compiles this file alone).
    // The warnings are spoken: a short alert sound, then words, rendered by tools/argus_voice.py into the DLL
    // ("ARGUS.Voice.<Tone>.wav"). The laser tick and the wheel clicks are made here.

    internal enum Tone : byte
    {
        PullUp, Terrain, BreakRight, BreakLeft, Flares, Saturated, MaskedLeft, MaskedRight, NoLaser, LaserOn, LaserKill, LaserLow, LaserReady,
        EngineFire, Engine, EngineLeft, EngineRight, WingLeft, WingRight, Wings, Controls,
        Stall, Overspeed, Aoa, OverG, Slow, Sink, GearUp, GearDown,
        Launch1, Launch2, Launch3, Launch4, Launch5, Launch6, Launch7, Launch8, Launch9, Launch10, Launch11, Launch12,
        Shoot, Bingo, FuelLow, FlaresLow, Winchester, Weapon, Bays,
        Bandit, Sam, HeatSam, TripleA, Warship, RadarLock, Merge,
        Clock1, Clock2, Clock3, Clock4, Clock5, Clock6, Clock7, Clock8, Clock9, Clock10, Clock11, Clock12, High, Low,
        NotchLeft, NotchRight, Jam, Throttle, Defeated, FlaresOut, Eject, GunsOnly,
        FoxOne, FoxTwo, FoxThree, Rifle, BombsAway, GoodKill, Active, Crank, Support, Missed,
        Status, Locked, Selected, RouteOn, RouteOff, Cleared, FocusOn, FocusOff, VisorFull, VisorCombat, Unable,
        CrewReady, CrewAirborne, CrewAgain, CrewMach, CrewTrapped, CrewDown, CrewHard, CrewWelcome, CrewService, CrewReserve, CrewNavLost, CrewDivert, CrewNavBack, CrewData, CrewRestored, CrewClear, CrewHome, CrewBusy, CrewDamage, CrewEstimate,
        LaserBurn, PulseReady, LockHold, StallBed, AoaBed, OverspeedBed, WheelOpen, WheelMove, Accept, Deny
    }

    /// <summary>The kinds of call the pilot can switch off separately.</summary>
    internal enum CallGroup : byte { Missile, Ground, Flight, Systems, Shoot, Advisory, GameSounds, Laser, Click, Contacts, Weapons, Replies }

    internal static class ArgusAudioRules
    {
        internal const int Rate = 44100;
        /// <summary>Director 2026-12-16: no voice in this version, it needs more refinement and comes in a later release. Only the
        /// laser tones and control clicks sound, and the game's own voice stays. To ship it: true here and -p:NxArgusVoiceShipped=true (Directory.Build.targets).</summary>
        internal static readonly bool VoiceShipped = false;

        internal static CallGroup Group(Tone tone)
        {
            if (tone >= Tone.Launch1 && tone <= Tone.Launch12) return CallGroup.Missile;
            if (tone >= Tone.Bandit && tone <= Tone.Low) return CallGroup.Contacts;
            if (tone >= Tone.FoxOne && tone <= Tone.Missed) return CallGroup.Weapons;
            if (Reply(tone)) return CallGroup.Replies;
            switch (tone)
            {
                case Tone.BreakRight: case Tone.BreakLeft: case Tone.Flares: case Tone.Saturated:
                case Tone.MaskedLeft: case Tone.MaskedRight: case Tone.NoLaser:
                case Tone.NotchLeft: case Tone.NotchRight: case Tone.Jam: case Tone.Throttle: case Tone.Defeated: return CallGroup.Missile;
                case Tone.PullUp: case Tone.Terrain: case Tone.Sink: return CallGroup.Ground;
                case Tone.Aoa: case Tone.OverG: case Tone.Slow: case Tone.AoaBed: return CallGroup.Flight;
                case Tone.Stall: case Tone.Overspeed: case Tone.StallBed: case Tone.OverspeedBed:
                case Tone.GearUp: case Tone.GearDown: return CallGroup.GameSounds;
                case Tone.Shoot: case Tone.LockHold: return CallGroup.Shoot;
                case Tone.Weapon: case Tone.Bays: return CallGroup.Advisory;
                case Tone.LaserBurn: case Tone.PulseReady: case Tone.LaserOn: case Tone.LaserKill: case Tone.LaserLow:
                case Tone.LaserReady: return CallGroup.Laser;
                case Tone.WheelOpen: case Tone.WheelMove: case Tone.Accept: case Tone.Deny: return CallGroup.Click;
                default: return CallGroup.Systems;
            }
        }

        /// <summary>An answer to something the pilot asked for on the wheel.</summary>
        internal static bool Reply(Tone tone) => tone >= Tone.Status && tone <= Tone.Unable;

        /// <summary>A repeating alarm the pilot may silence with a tap, until what caused it has gone. Never the ones that need
        /// action now (ground, missile decoys and break, stall).</summary>
        internal static bool Hushable(Tone tone) => tone == Tone.EngineFire || tone == Tone.Aoa || tone == Tone.OverG || tone == Tone.Slow
            || tone == Tone.Overspeed || tone == Tone.Eject || tone == Tone.Throttle || tone == Tone.Jam;

        /// <summary>A recorded callout; the rest are made in code.</summary>
        internal static bool Spoken(Tone tone) => tone < Tone.LaserBurn;

        /// <summary>Calls the NuclearOption-VWS mod also speaks: left to it unless the pilot asks ARGUS to speak anyway.</summary>
        internal static bool VoiceModSpeaks(Tone tone)
        {
            if (tone >= Tone.Launch1 && tone <= Tone.Launch12) return true;
            if (Group(tone) == CallGroup.Contacts) return tone != Tone.RadarLock && tone != Tone.Merge;
            switch (tone)
            {
                case Tone.NotchLeft: case Tone.NotchRight: case Tone.Jam: case Tone.Throttle: case Tone.Eject:
                case Tone.PullUp: case Tone.Terrain: case Tone.Sink: case Tone.Aoa: case Tone.OverG:
                case Tone.Flares: case Tone.Bingo: case Tone.FuelLow: case Tone.FlaresLow:
                    return true;
                default: return false;
            }
        }

        /// <summary>The missile-launch call for a bearing off the nose in degrees (right = positive).</summary>
        internal static Tone Launch(float relativeBearing)
        {
            int hour = ((int)Math.Round(relativeBearing / 30f) % 12 + 12) % 12;
            return (Tone)((int)Tone.Launch1 + (hour == 0 ? 11 : hour - 1));
        }

        /// <summary>Higher wins. 0 = a control click, played on its own channel and never blocking a warning.</summary>
        internal static int Priority(Tone tone)
        {
            if (tone >= Tone.Launch1 && tone <= Tone.Launch12) return 78;
            if (tone >= Tone.Clock1 && tone <= Tone.Low) return 1;      // pieces of a report, never said alone
            if (tone >= Tone.CrewReady && tone < Tone.LaserBurn) return tone < Tone.CrewReserve ? 8 : 31;
            if (Reply(tone)) return tone == Tone.Status ? 50 : 51;      // asked for: said even in a fight, when the voice is free
            switch (tone)
            {
                case Tone.Eject: return 99;
                case Tone.NotchLeft: case Tone.NotchRight: return 81;
                case Tone.Jam: return 72;
                case Tone.Throttle: return 71;
                case Tone.RadarLock: return 66;
                case Tone.Merge: return 49;
                case Tone.Defeated: return 46;
                case Tone.Sam: case Tone.HeatSam: case Tone.Warship: return 43;
                case Tone.TripleA: return 42;
                case Tone.Bandit: return 41;
                case Tone.FlaresOut: return 40;
                case Tone.GoodKill: return 36;
                case Tone.Support: return 44;
                case Tone.Crank: return 39;
                case Tone.Missed: return 38;
                case Tone.Active: return 37;
                case Tone.GunsOnly: return 34;
                case Tone.FoxOne: case Tone.FoxTwo: case Tone.FoxThree: case Tone.Rifle: case Tone.BombsAway: return 33;
                case Tone.PullUp: return 100;
                case Tone.Saturated: case Tone.NoLaser: return 90;
                case Tone.LaserLow: return 53;              // said even in a fight: nothing is covering you
                case Tone.LaserKill: return 52;
                case Tone.LaserOn: case Tone.LaserReady: return 50;
                case Tone.BreakRight: case Tone.BreakLeft: return 85;
                case Tone.Flares: return 80;
                case Tone.MaskedLeft: case Tone.MaskedRight: return 70;
                case Tone.EngineFire: return 68;
                case Tone.Engine: case Tone.EngineLeft: case Tone.EngineRight:
                case Tone.WingLeft: case Tone.WingRight: case Tone.Wings: return 65;
                case Tone.Controls: return 62;
                case Tone.Terrain: return 60;
                case Tone.Sink: return 58;
                case Tone.Stall: return 57;
                case Tone.OverG: return 55;
                case Tone.Aoa: return 52;
                case Tone.Shoot: return 50;
                case Tone.Slow: return 48;
                case Tone.Overspeed: return 47;
                case Tone.GearDown: return 46;              // the game's own gear prompts, in the ARGUS voice
                case Tone.Bingo: return 45;
                case Tone.FuelLow: return 44;
                case Tone.FlaresLow: return 35;
                case Tone.Winchester: return 34;
                case Tone.Weapon: return 30;
                case Tone.GearUp: return 29;
                case Tone.Bays: return 25;
                default: return 0;
            }
        }

        /// <summary>Quiet seconds between repeats while the condition holds; 0 = said once.</summary>
        internal static float Gap(Tone tone)
        {
            switch (tone)
            {
                case Tone.PullUp: return 0.1f;
                case Tone.Eject: return 0.8f;
                case Tone.BreakRight: case Tone.BreakLeft: return 0.2f;
                case Tone.Sink: return 0.4f;
                case Tone.OverG: return 1f;
                case Tone.Flares: return 0.7f;
                case Tone.Stall: return 1.2f;
                case Tone.Overspeed: return 3f;
                case Tone.Aoa: return 3.5f;
                case Tone.Terrain: case Tone.MaskedLeft: case Tone.MaskedRight: return 0.8f;
                case Tone.Slow: return 1.6f;
                case Tone.EngineFire: return 2.5f;
                case Tone.Throttle: return 4f;
                case Tone.Jam: return 6f;
                default: return 0f;
            }
        }

        /// <summary>One-time calls that must not be lost when something else is talking: held and said straight after it.</summary>
        internal static bool Held(Tone tone) => tone < Tone.CrewReady && Spoken(tone) && Gap(tone) <= 0f && tone != Tone.Shoot && Group(tone) != CallGroup.Contacts;

        /// <summary>The steady tone that sounds under the voice for as long as a condition holds; null = words only.</summary>
        internal static Tone? Bed(Tone tone) =>
            tone == Tone.Stall ? Tone.StallBed : tone == Tone.Overspeed ? Tone.OverspeedBed : tone == Tone.Aoa ? Tone.AoaBed : (Tone?)null;

        /// <summary>A steady tone's level: it drops back while something is being said, and never stops for it.</summary>
        internal static float BedLevel(bool talking) => talking ? 0.4f : 1f;

        /// <summary>"High" or "Low" for something well above or below us (elevation in degrees); null = about level.</summary>
        internal static Tone? Height(float elevation) => elevation > 12f ? Tone.High : elevation < -12f ? Tone.Low : (Tone?)null;

        /// <summary>The clock position of a bearing off the nose in degrees (right = positive).</summary>
        internal static Tone Clock(float relativeBearing)
        {
            int hour = ((int)Math.Round(relativeBearing / 30f) % 12 + 12) % 12;
            return (Tone)((int)Tone.Clock1 + (hour == 0 ? 11 : hour - 1));
        }

        /// <summary>A call that follows one of its own kind runs straight on: the words without the alert sound. Pull up and stall keep theirs.</summary>
        internal static bool Chained(Tone tone, Tone previous, float quietFor) =>
            tone != Tone.PullUp && tone != Tone.Stall && quietFor < 0.8f && Group(tone) == Group(previous);

        // Spoken pieces that are joined into a report (not tones): distances, counts, fuel. tools/argus_voice.py renders each.
        static readonly int[] Kilometres = { 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 12, 15, 20, 25, 30, 40, 50, 60, 80, 100 };
        static readonly int[] Miles = { 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 12, 15, 20, 25, 30, 40, 50, 60 };
        internal const int MostCounted = 32;

        /// <summary>The spoken distance nearest to a range, in the units the game is set to.</summary>
        internal static string Range(float metres, bool imperial)
        {
            float value = metres / (imperial ? 1852f : 1000f);
            var table = imperial ? Miles : Kilometres;
            int best = table[0];
            foreach (int step in table)
                if (Math.Abs(step - value) < Math.Abs(best - value)) best = step;
            return (imperial ? "Nm" : "Km") + best;
        }

        internal static string Number(int count) => "Num" + Math.Max(1, Math.Min(MostCounted, count));

        /// <summary>Fuel to the nearest tenth of the tanks.</summary>
        internal static string Fuel(float fraction) => "Fuel" + (int)Math.Round(Math.Max(0f, Math.Min(1f, fraction)) * 10f) * 10;

        /// <summary>Closer than this when it goes, a missile may have hit.</summary>
        internal const float NearMiss = 150f, OwnNearMiss = 300f;

        /// <summary>What became of a missile that was on us, looked at every frame. One that has lost us but still closes is
        /// watched until it is going away, so "defeated" is never said of a missile that then hits.</summary>
        internal static Fate Incoming(bool flying, bool onUs, float range, float before)
        {
            if (flying && onUs) return Fate.Watching;
            if (!flying) return range > NearMiss ? Fate.Defeated : Fate.Silent;
            return range > before && range > NearMiss ? Fate.Defeated : Fate.Watching;
        }

        /// <summary>Our own missile has gone: a miss only when we can see the target, it is still there and the missile ended
        /// well short of it.</summary>
        internal static bool Missed(bool targetAlive, bool seen, float range) => targetAlive && seen && range > OwnNearMiss;

        /// <summary>The beam has moved onto a missile. It always ticks; "Laser engaging" is also said at the start of a
        /// fight and after a roll that uncovered the missile.</summary>
        internal static bool SayEngaging(float quietFor, bool wasMasked) => wasMasked || quietFor > 8f;

        /// <summary>The missile under the beam has gone: the laser's kill, unless it went off next to us.</summary>
        internal static bool LaserKilled(float sinceBeam, float range) => sinceBeam < 0.5f && range > NearMiss;

        /// <summary>16-bit mono PCM out of a WAV file; null when it is not one.</summary>
        internal static float[] ReadWav(byte[] data, out int rate)
        {
            rate = 0;
            if (data == null || data.Length < 44 || data[0] != 'R' || data[8] != 'W') return null;
            int at = 12;
            while (at + 8 <= data.Length)
            {
                int size = BitConverter.ToInt32(data, at + 4);
                if (size < 0 || size > data.Length - at - 8) return null;
                if (data[at] == 'f' && data[at + 1] == 'm' && data[at + 2] == 't')
                {
                    if (BitConverter.ToInt16(data, at + 10) != 1 || BitConverter.ToInt16(data, at + 22) != 16) return null;
                    rate = BitConverter.ToInt32(data, at + 12);
                }
                else if (data[at] == 'd' && data[at + 1] == 'a' && data[at + 2] == 't' && data[at + 3] == 'a')
                {
                    var samples = new float[size / 2];
                    for (int i = 0; i < samples.Length; i++) samples[i] = BitConverter.ToInt16(data, at + 8 + i * 2) / 32768f;
                    return rate > 0 ? samples : null;
                }
                at += 8 + size + (size & 1);
            }
            return null;
        }

        /// <summary>The sounds made in code; null for a spoken call.</summary>
        internal static float[] Render(Tone tone)
        {
            switch (tone)
            {
                case Tone.LockHold: return Steady(1040, 0.22f);
                case Tone.StallBed: return Pulsed(140, 22, 0.55f, 0.3f, 6);     // stick shaker
                case Tone.AoaBed: return Pulsed(520, 5, 0.5f, 0.16f, 2);        // slow beeping at the limit
                case Tone.OverspeedBed: return Pulsed(1800, 14, 0.18f, 0.2f, 2); // clacker
                case Tone.LaserBurn: return Sweep(1050f, 1320f, 0.14f, 0.28f);
                case Tone.PulseReady: return Join(Beep(1320f, 0.05f, 0.25f), Silence(0.03f), Beep(1760f, 0.07f, 0.25f));
                case Tone.WheelOpen: return Beep(1500f, 0.04f, 0.3f);
                case Tone.WheelMove: return Beep(2200f, 0.018f, 0.18f);
                case Tone.Accept: return Join(Beep(900f, 0.05f, 0.4f), Beep(1400f, 0.08f, 0.4f));
                case Tone.Deny: return Join(Beep(230f, 0.08f, 0.5f, 7), Silence(0.04f), Beep(230f, 0.1f, 0.5f, 7));
                default: return null;
            }
        }

        // ---- synthesis: sine with a few odd harmonics (the edge of a cockpit tone), 4 ms ramps so nothing clicks ----

        static float[] Silence(float seconds) => new float[(int)(seconds * Rate)];

        static float[] Beep(float hz, float seconds, float level, int harmonics = 1) => Sweep(hz, hz, seconds, level, harmonics);

        static float[] Sweep(float from, float to, float seconds, float level, int harmonics = 1)
        {
            var samples = new float[(int)(seconds * Rate)];
            double phase = 0, norm = 0;
            for (int k = 1; k <= harmonics; k += 2) norm += 1.0 / (k * k);
            int ramp = Math.Min(samples.Length / 2, (int)(0.004f * Rate));
            for (int i = 0; i < samples.Length; i++)
            {
                double value = 0;
                for (int k = 1; k <= harmonics; k += 2) value += Math.Sin(phase * k) / (k * k);
                float edge = i < ramp ? i / (float)ramp : i >= samples.Length - ramp ? (samples.Length - 1 - i) / (float)ramp : 1f;
                samples[i] = (float)(value / norm) * level * edge;
                phase += 2 * Math.PI * (from + (to - from) * i / samples.Length) / Rate;
            }
            return samples;
        }

        // The lock tone held: exactly one second of a whole-hertz pitch, so it loops without a seam.
        static float[] Steady(int hz, float level)
        {
            var samples = new float[Rate];
            for (int i = 0; i < samples.Length; i++)
            {
                double phase = 2 * Math.PI * hz * i / Rate;
                samples[i] = (float)(Math.Sin(phase) + 0.3 * Math.Sin(2 * phase) + 0.1 * Math.Sin(3 * phase)) / 1.25f * level;
            }
            return samples;
        }

        // One second that loops without a seam: a whole-hertz tone switched on for part of each of a whole number of beats.
        static float[] Pulsed(int hz, int beats, float duty, float level, int harmonics)
        {
            var samples = new float[Rate];
            double norm = 0;
            for (int k = 1; k <= harmonics; k++) norm += 1.0 / k;
            const int ramp = 90;    // 2 ms
            for (int i = 0; i < samples.Length; i++)
            {
                int at = (int)((long)i * beats % Rate) / beats, on = (int)(duty * Rate / beats);
                if (at >= on) continue;
                double value = 0, phase = 2 * Math.PI * hz * i / Rate;
                for (int k = 1; k <= harmonics; k++) value += Math.Sin(k * phase) / k;
                float edge = Math.Min(1f, Math.Min(at, on - at) / (float)ramp);
                samples[i] = (float)(value / norm) * level * edge;
            }
            return samples;
        }

        internal static float[] Join(params float[][] parts)
        {
            int length = 0;
            foreach (var part in parts) length += part.Length;
            var all = new float[length];
            int at = 0;
            foreach (var part in parts)
            {
                Array.Copy(part, 0, all, at, part.Length);
                at += part.Length;
            }
            return all;
        }
    }

    internal enum Fate : byte { Watching, Defeated, Silent }

    /// <summary>
    /// Who talks, and when. One voice at a time; calls that hold share it:
    ///  - only something far more urgent (or pull up, eject, break, a missile launch) cuts another off; a near equal lets it
    ///    finish; a new answer to the pilot replaces the last one;
    ///  - a call that repeats does so when the voice is free (pull up and eject never wait);
    ///  - something newly true is said before anything is repeated, so a long alarm never hides a new one;
    ///  - among repeats the one kept waiting longest catches up, so two alarms take turns instead of the higher one winning for ever;
    ///  - one-time calls that cannot be said yet, or are cut off early, queue and follow; while defending a missile, small talk and
    ///    flying-warning repeats wait (their steady tones carry on);
    ///  - the pilot can hush a repeating alarm until what caused it has gone.
    /// </summary>
    internal sealed class CallBoard
    {
        internal const float SystemsKept = 20f;     // fuel, damage: still news after a fight
        internal const float StatusKept = 8f;       // a status asked for: stale after that
        internal const float LaserKept = 5f;        // engaging and kill, while the decoy calls have the voice
        const float Grace = 0.8f, Turn = 10f;       // a condition that blinks off is not new; priority points per second kept waiting

        static readonly int Count = Enum.GetValues(typeof(Tone)).Length;
        readonly bool[] wanted = new bool[Count], said = new bool[Count], hushed = new bool[Count];
        readonly float[] due = new float[Count], lost = new float[Count];
        readonly Func<Tone, bool, float> length;     // seconds a call takes: words only, or with its alert sound
        const int Room = 4;                          // one-time calls kept waiting
        readonly Tone[] held = new Tone[Room];
        readonly float[] heldAt = new float[Room];
        int waiting;
        Tone playing, last;
        float busyUntil, saidUntil = -10f, startedAt;

        internal bool Fighting;                      // a missile is being defended

        internal CallBoard(Func<Tone, bool, float> length) => this.length = length;

        internal Tone Playing => playing;
        internal bool Free(float now) => now >= busyUntil;

        static bool Launch(Tone tone) => tone >= Tone.Launch1 && tone <= Tone.Launch12;

        static bool Cuts(Tone call, Tone over) => (ArgusAudioRules.Reply(call) && ArgusAudioRules.Reply(over))
            || ArgusAudioRules.Priority(call) >= ArgusAudioRules.Priority(over)
            + (call == Tone.PullUp || call == Tone.Eject || call == Tone.BreakLeft || call == Tone.BreakRight || Launch(call) ? 0 : 15);

        /// <summary>Is there a repeating alarm a tap would silence?</summary>
        internal bool Nagging
        {
            get
            {
                for (int i = 0; i < Count; i++)
                    if (wanted[i] && said[i] && !hushed[i] && ArgusAudioRules.Hushable((Tone)i)) return true;
                return false;
            }
        }

        internal bool Hushed(Tone tone) => hushed[(int)tone];

        /// <summary>Silence every repeating alarm that may be hushed. cut = the one being said now is among them.</summary>
        internal bool Hush(float now, out bool cut)
        {
            bool any = false;
            cut = false;
            for (int i = 0; i < Count; i++)
            {
                if (!wanted[i] || !said[i] || hushed[i] || !ArgusAudioRules.Hushable((Tone)i)) continue;
                any = hushed[i] = true;
                if (playing != (Tone)i || now >= saidUntil) continue;
                busyUntil = saidUntil = now;
                cut = true;
            }
            return any;
        }

        /// <summary>No alert sound in front: it follows its own kind, or its steady tone is already sounding.</summary>
        internal bool WordsOnly(Tone tone, float now) =>
            ArgusAudioRules.Spoken(tone) && (ArgusAudioRules.Bed(tone) != null || ArgusAudioRules.Chained(tone, last, now - saidUntil));

        /// <summary>A condition that repeats while it holds: tell the board every frame.</summary>
        internal void Want(Tone tone, bool on, float now)
        {
            int i = (int)tone;
            if (on)
            {
                wanted[i] = true;
                lost[i] = float.NaN;
                return;
            }
            if (!wanted[i]) return;
            if (float.IsNaN(lost[i])) lost[i] = now;
            if (now - lost[i] >= Grace) wanted[i] = said[i] = hushed[i] = false;
        }

        /// <summary>A one-time call: true when it starts now (cutting off a lesser one).</summary>
        internal bool Once(Tone tone, float now, out bool words, float seconds = 0f)
        {
            words = WordsOnly(tone, now);
            Retire(tone);
            int priority = ArgusAudioRules.Priority(tone);
            if ((!Free(now) && !Cuts(tone, playing)) || (Fighting && priority < 50 && ArgusAudioRules.Held(tone)))
            {
                Keep(tone, now);
                return false;
            }
            Start(tone, now, seconds > 0f ? seconds : length(tone, words));
            return true;
        }

        /// <summary>After the conditions: the repeating or waiting call that should start now.</summary>
        internal bool Next(float now, out Tone tone, out bool words)
        {
            tone = default;
            words = false;
            float best = float.NegativeInfinity;
            bool found = false;
            int queued = -1;
            for (int i = 0; i < Count; i++)
            {
                var candidate = (Tone)i;
                if (!wanted[i] || hushed[i] || !float.IsNaN(lost[i])) continue;
                int priority = ArgusAudioRules.Priority(candidate);
                bool never = candidate == Tone.PullUp || candidate == Tone.Eject;
                // in a missile fight a flying warning is said once; its steady tone and the visor carry it
                bool quiet = Fighting && priority < 70 && ArgusAudioRules.Group(candidate) != CallGroup.Ground;
                bool may = !said[i] ? Free(now) || Cuts(candidate, playing)
                    : now >= due[i] && !quiet && (Free(now) || never);
                if (!may) continue;
                float rank = candidate == Tone.PullUp ? 1000f : candidate == Tone.Eject ? 900f
                    : said[i] ? priority + (now - due[i]) * Turn : priority + 30f;
                if (rank <= best) continue;
                best = rank;
                tone = candidate;
                found = true;
            }
            for (int i = waiting - 1; i >= 0; i--)
                if (now - heldAt[i] > Kept(held[i])) Drop(i);
            for (int i = 0; Free(now) && i < waiting; i++)
            {
                int priority = ArgusAudioRules.Priority(held[i]);
                if ((Fighting && priority < 50) || priority + 30f <= best) continue;
                best = priority + 30f;
                tone = held[i];
                queued = i;
                found = true;
            }
            if (!found) return false;
            words = WordsOnly(tone, now);
            if (queued >= 0) Drop(queued);
            Start(tone, now, length(tone, words));
            return true;
        }

        // news that makes a waiting call out of date
        void Retire(Tone news)
        {
            Tone? old = news == Tone.LaserKill ? Tone.LaserOn : news == Tone.LaserReady ? Tone.LaserLow
                : news == Tone.LaserLow || news == Tone.NoLaser ? Tone.LaserReady : (Tone?)null;
            for (int i = waiting - 1; old.HasValue && i >= 0; i--)
                if (held[i] == old.Value) Drop(i);
        }

        static float Kept(Tone tone) => tone == Tone.Status ? StatusKept
            : ArgusAudioRules.Group(tone) == CallGroup.Systems ? SystemsKept
            : ArgusAudioRules.Group(tone) == CallGroup.Laser ? LaserKept : Launch(tone) ? 4.5f : 2.5f;

        void Keep(Tone tone, float now)
        {
            if (!ArgusAudioRules.Held(tone)) return;
            int at = waiting;
            for (int i = 0; i < waiting; i++)
                if (held[i] == tone) return;
            if (waiting == Room)
            {
                at = 0;
                for (int i = 1; i < Room; i++)
                    if (ArgusAudioRules.Priority(held[i]) < ArgusAudioRules.Priority(held[at])) at = i;
                if (ArgusAudioRules.Priority(tone) < ArgusAudioRules.Priority(held[at])) return;
            }
            else waiting++;
            held[at] = tone;
            heldAt[at] = now;
        }

        void Drop(int at)
        {
            waiting--;
            for (int i = at; i < waiting; i++)
            {
                held[i] = held[i + 1];
                heldAt[i] = heldAt[i + 1];
            }
        }

        void Start(Tone tone, float now, float seconds)
        {
            // cut off before half way: say it again afterwards (never a launch bearing, which is old news by then)
            if (now < saidUntil && playing != tone && now - startedAt < (saidUntil - startedAt) * 0.5f && !Launch(playing))
            {
                if (wanted[(int)playing]) said[(int)playing] = false;     // a repeating one has not been heard either
                else Keep(playing, now);
            }
            float gap = ArgusAudioRules.Gap(tone);
            playing = last = tone;
            startedAt = now;
            saidUntil = now + seconds;
            // a short gap belongs to the call, so nothing lesser starts in it only to be cut off
            busyUntil = saidUntil + (gap <= 0.4f ? gap : 0f);
            if (!wanted[(int)tone]) return;
            said[(int)tone] = true;
            due[(int)tone] = saidUntil + gap;
        }

        // A stock sound owns the channel. Drop waiting speech, keep active conditions
        // and acknowledgements so a repeating warning cannot restart on every UI click.
        internal void YieldToGame()
        {
            waiting = 0;
            busyUntil = 0;
            saidUntil = -10;
        }

        internal void Reset()
        {
            Array.Clear(wanted, 0, Count);
            Array.Clear(said, 0, Count);
            Array.Clear(hushed, 0, Count);
            waiting = 0;
            Fighting = false;
            busyUntil = 0f;
            saidUntil = -10f;
        }
    }

    /// <summary>"Laser low" and, once that or "No laser" has been said, "Laser ready".</summary>
    internal struct LaserCharge
    {
        Excursion low;
        bool owed, counting;
        float since;

        /// <summary>"No laser" was said: "Laser ready" is owed.</summary>
        internal void Warned() => owed = true;

        /// <summary>on = Hades would act; charged = enough to start (never just after a pulse, which is not "low").</summary>
        internal Tone? Update(bool on, bool charged, bool recovering, bool engaging, float now)
        {
            bool can = on && charged && !recovering;
            if (low.Update(on && !charged && !recovering && !engaging, can, now, 1.5f))
            {
                owed = true;
                counting = false;
                return Tone.LaserLow;
            }
            if (!owed || !can)
            {
                counting = false;
                return null;
            }
            if (!counting)
            {
                counting = true;
                since = now;
            }
            if (now - since < 0.5f) return null;
            owed = false;
            return Tone.LaserReady;
        }
    }

    /// <summary>What has been called already, so that it is called again only after it has been gone for a while.</summary>
    internal sealed class Recall<T>
    {
        readonly float forget;
        readonly System.Collections.Generic.Dictionary<T, float> seen = new System.Collections.Generic.Dictionary<T, float>();

        internal Recall(float forget) => this.forget = forget;

        /// <summary>Is this still the same occurrence as the one called? Asking while it is here keeps it so.</summary>
        internal bool Same(T key, float now)
        {
            if (!seen.TryGetValue(key, out float at) || now - at >= forget) return false;
            seen[key] = now;
            return true;
        }

        internal void Called(T key, float now) => seen[key] = now;

        internal void Clear() => seen.Clear();
    }

    /// <summary>A condition said once: after it has held a moment, and not again until it has clearly gone.</summary>
    internal struct Excursion
    {
        bool said, pending;
        float since;

        /// <summary>Has happened and has not clearly gone: the calls that repeat sound while this is true.</summary>
        internal bool Holding => said;

        internal bool Update(bool on, bool gone, float now, float hold)
        {
            if (said)
            {
                if (gone) said = false;
                return false;
            }
            if (!on)
            {
                pending = false;
                return false;
            }
            if (!pending)
            {
                pending = true;
                since = now;
            }
            if (now - since < hold) return false;
            pending = false;
            return said = true;
        }
    }
}
