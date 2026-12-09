#if NXF_RAILGUN
using System;
using System.Globalization;

namespace NukeOps.NX
{
    // POD SOUNDS (brief P2, worker D): the pure rules of RailAudio.cs, no Unity types, so tools/tests/test_railgun_audio.py compiles this file alone with a small harness and runs
    // the cases. Every level and phase comes from the aircraft's data (Data/nx_railgun_<airframe>.json `audio` and `motion` -> the builder's RAILSND_ marker -> AudioCfg); the
    // per-role table of stock clips below is mirrored in the data (`audio.stockClips`, reasons there) and the gate row checks the two agree.
    //   marker  : RAILSND_V<master>_J<pitch jitter>_W<whine>_M<mech>_T<tone>_K<click>_S<store kJ>_A<cowl end p>_B<rail drop start p>_E<rail extend start p>_Q<whine pitch low>_R<whine pitch high>
    //   events  : the pod's p (0 stowed .. 1 out, RailgunPodDriver.p) crossing a threshold: opening  cowl opens (p leaves 0), rails lower (B), rails extend (E), uplock reached (p = 1, the lock);
    //             closing  rails retract (p leaves 1), cowl closes (p crosses A downwards), stowed latch (p reaches 0)
    //   cues    : RailCues names -> a tone (SOLVE, TRK, LOST) or the dull dry-fire click (REFUSED); every other name is ignored
    //   whine   : the capacitor note follows the charge: audible only while the pod is out and the charge is rising and below the store; volume and pitch rise with the fraction
    public sealed class AudioCfg
    {
        public float master, jitter, whine, mech, tone, click, storeKj, cowlEnd, dropStart, extendStart, whineLow, whineHigh;
    }

    [Flags]
    public enum PodSound { None = 0, CowlOpen = 1, RailsLower = 2, RailsExtend = 4, Lock = 8, RailsRetract = 16, CowlClose = 32, Uplock = 64 }

    public enum CueTone { None = 0, Solve = 1, Track = 2, Lost = 3, Refused = 4 }

    public sealed class Voice
    {
        public string role; public float volume, pitch; public string[] names;
        public Voice(string role, float volume, float pitch, params string[] names) { this.role = role; this.volume = volume; this.pitch = pitch; this.names = names; }
    }

    public static class RailAudioRules
    {
        public const string Prefix = "RAILSND_";
        const string Letters = "VJWMTKSABEQR";
        public const float OutP = 0.999f;                 // RailgunPodDriver.Out
        public const float CueGapS = 0.15f;               // the same cue is not repeated inside this time (a HUD flicker is not a stutter)
        public const float WhineLiveS = 0.25f;            // the charge counts as rising for this long after the last rise seen (the supply charges in fixed steps)
        public const float FullShare = 0.995f;            // at or above this share of the store the whine stops

        // role, volume, pitch, stock clip names in order of preference (the first one found at run time is used; none = silent). Mirrored by the data's audio.stockClips.
        public static readonly Voice[] Voices =
        {
            new Voice("cowl_open", 0.8f, 0.85f, "DoorSmallOpen", "weaponDoorOpen030s"),
            new Voice("cowl_close", 0.8f, 0.85f, "DoorSmallClose", "weaponBayClose050s"),
            new Voice("lock", 0.9f, 0.9f, "latch1"),
            new Voice("rails_fallback", 0.7f, 0.9f, "winchstart", "gearfold"),
            new Voice("whine", 1.0f, 1.0f, "capacitor"),
            new Voice("tone_solve", 0.5f, 1.3f, "radarblip1", "beep1"),
            new Voice("tone_track", 0.55f, 1.0f, "radarblip2", "beep1"),
            new Voice("tone_lost", 0.6f, 0.7f, "deselectBeep", "errorTone"),
            new Voice("click_fallback", 0.8f, 0.6f, "buttonClick"),
        };

        static bool F(string s, out float v) => float.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out v);

        // RAILSND_V1_J0.05_... -> AudioCfg; null unless every letter is there and in range (fail closed: no pod sounds, the gun fires as the stock gun)
        public static AudioCfg Parse(string name)
        {
            if (name == null || !name.StartsWith(Prefix, StringComparison.Ordinal)) return null;
            var seen = new System.Collections.Generic.Dictionary<char, float>();
            foreach (var part in name.Substring(Prefix.Length).Split('_'))
                if (part.Length >= 2 && F(part.Substring(1), out var v)) seen[part[0]] = v;
            foreach (var c in Letters) if (!seen.ContainsKey(c)) return null;
            var a = new AudioCfg
            {
                master = seen['V'], jitter = seen['J'], whine = seen['W'], mech = seen['M'], tone = seen['T'], click = seen['K'], storeKj = seen['S'],
                cowlEnd = seen['A'], dropStart = seen['B'], extendStart = seen['E'], whineLow = seen['Q'], whineHigh = seen['R'],
            };
            foreach (var x in new[] { a.master, a.whine, a.mech, a.tone, a.click }) if (x < 0f || x > 2f) return null;
            if (a.jitter < 0f || a.jitter > 0.3f || a.storeKj <= 0f || a.whineLow <= 0f || a.whineHigh < a.whineLow) return null;
            foreach (var x in new[] { a.cowlEnd, a.dropStart, a.extendStart }) if (x <= 0f || x >= 1f) return null;
            return a;
        }

        // the sounds the pod's travel crosses between two frames (prev -> now, both 0..1)
        public static PodSound Events(float prev, float now, AudioCfg c)
        {
            var e = PodSound.None;
            if (now > prev)
            {
                if (prev <= 0f && now > 0f) e |= PodSound.CowlOpen;
                if (prev < c.dropStart && now >= c.dropStart) e |= PodSound.RailsLower;
                if (prev < c.extendStart && now >= c.extendStart) e |= PodSound.RailsExtend;
                if (prev < OutP && now >= OutP) e |= PodSound.Lock;
            }
            else if (now < prev)
            {
                if (prev >= OutP && now < OutP) e |= PodSound.RailsRetract;
                if (prev > c.cowlEnd && now <= c.cowlEnd) e |= PodSound.CowlClose;
                if (prev > 0f && now <= 0f) e |= PodSound.Uplock;
            }
            return e;
        }

        // RailCues name -> tone
        public static CueTone ForCue(string cue)
        {
            if (string.IsNullOrEmpty(cue)) return CueTone.None;
            switch (cue.Trim().ToUpperInvariant())
            {
                case "SOLVE": return CueTone.Solve;
                case "TRK": case "TRACK": return CueTone.Track;
                case "LOST": return CueTone.Lost;
                case "REFUSED": case "REFUSE": case "CHARGE": case "POD": return CueTone.Refused;
                default: return CueTone.None;
            }
        }

        public static bool CueGateOpen(float now, float last) => now - last >= CueGapS;

        public static float Share(float chargeKj, float storeKj) => storeKj <= 0f ? 0f : Math.Max(0f, Math.Min(1f, chargeKj / storeKj));

        // the capacitor note: wanted level and pitch for a charge share (0 = stopped)
        public static float WhineVolume(AudioCfg c, bool podOut, bool rising, float share)
        {
            if (!podOut || !rising || share >= FullShare) return 0f;
            return c.master * c.whine * (0.35f + 0.65f * share);
        }

        public static float WhinePitch(AudioCfg c, float share) => c.whineLow + (c.whineHigh - c.whineLow) * share;

        // a random take u in [0, 1] -> a pitch factor within +- jitter
        public static float Jitter(AudioCfg c, float u) => 1f + c.jitter * (2f * Math.Max(0f, Math.Min(1f, u)) - 1f);

        public static Voice VoiceFor(string role)
        {
            foreach (var v in Voices) if (v.role == role) return v;
            return null;
        }
    }
}
#endif
