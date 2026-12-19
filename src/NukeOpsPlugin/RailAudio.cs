#if NXF_RAILGUN
using System;
using System.Collections.Generic;
using BepInEx.Configuration;
using UnityEngine;
using Random = UnityEngine.Random;

namespace NukeOps.NX
{
    // POD SOUNDS (brief P2, worker D): the railgun pod's mechanical and cue sounds. Presentation only: no value, trigger, ammunition or capacitor is touched. Built only with NXF_RAILGUN,
    // attached by RailgunPod.AfterAttach (hook line under `// RAILGUN-PRESENT-HOOKS`) to a railgun Gun that carries the builder's RAILSND_... child (Editor/NukeOpsRailgunAudio.cs; the numbers are
    // Data/nx_railgun_<airframe>.json `audio`, rules RailAudioRules.cs). A Gun without the marker (every other gun in the game) gets nothing.
    //   setting : BepInEx "Huntsmen Railgun / POD SOUNDS", default on, read live; off = silence from this file (the firing sounds are clips on the Gun and stay)
    //   pod     : from the pod driver's p (RailgunPodDriver.p): cowling open / close (LOC_Railgun_Snd_Cowl), rails lower (Snd_Charge, on the breech) and extend / retract (Snd_Lock), the
    //             locks (Snd_Lock): stock clips found by name at run time (RailAudioRules.Voices), the servo is our own clip (the builder's RAILSND_SERVO child); a missing clip is skipped silently
    //   whine   : the stock capacitor clip, looped on LOC_Railgun_Snd_Charge, only while the pod is out and the charge is rising and below the store; pitch and volume follow the charge share
    //   cues    : RailCues.Cue (the HUD's aim states) on the local player's aircraft only: SOLVE / TRK / LOST soft tones (2D), REFUSED a dull click on the pod (our own RAILSND_CLICK clip,
    //             else the stock button click lowered)
    //   fallback: every entry is caught; the first error is logged once and the sounds of that mount stop; deploying, stowing and firing never depend on this file
    static class RailAudio
    {
        internal const string Section = "Huntsmen Railgun", Key = "POD SOUNDS";
        internal const string Description = "The railgun pod's own sounds: cowlings, rails and locks, the capacitor whine that follows the charge, and soft tones for SOLVE / TRK / LOST and a dull click on a refused shot. Off = the pod is silent apart from the round's firing sound.";

        static ConfigEntry<bool> on;
        static bool loggedError;
        static Dictionary<string, AudioClip> stock;
        static float lastScan = -100f;

        internal static bool On => on == null || on.Value;

        // Plugin.cs hook: the setting, default on
        internal static void Setup(ConfigFile cfg) { on = cfg.Bind(Section, Key, true, Description); }

        // RailgunPod.AfterAttach: the RAILSND_ child of the Gun -> a driver; none or not understood = no pod sounds
        internal static void Attach(RailgunPodDriver pod)
        {
            try
            {
                if (pod == null || pod.gun == null) return;
                Transform m = null;
                foreach (Transform c in pod.gun.transform) if (c.name.StartsWith(RailAudioRules.Prefix, StringComparison.Ordinal)) { m = c; break; }
                if (m == null) return;                                                          // a mount built without the audio block: silent as before
                var cfg = RailAudioRules.Parse(m.name);
                if (cfg == null) { Plugin.Log.LogWarning($"POD SOUNDS on {pod.aircraft.name}: marker {m.name} not understood; no pod sounds"); return; }
                var d = pod.gun.GetComponent<RailAudioDriver>() ?? pod.gun.gameObject.AddComponent<RailAudioDriver>();
                d.Init(pod, cfg);
                Plugin.Log.LogInfo($"POD SOUNDS on {pod.aircraft.name}: levels master {cfg.master} mech {cfg.mech} tone {cfg.tone} click {cfg.click} whine {cfg.whine}; setting '{Key}' is {(On ? "on" : "off")}");
            }
            catch (Exception e) { LogOnce("attach", e); }
        }

        internal static void LogOnce(string where, Exception e)
        {
            if (loggedError) return;
            loggedError = true;
            Plugin.Log.LogError($"POD SOUNDS {where} failed (the pod stays silent; nothing else is affected): {e}");
        }

        // the first stock clip of `names` that is loaded now (all loaded AudioClips are indexed by name; indexed again at most every 10 s while one is missing); null = none, skipped silently
        internal static AudioClip Stock(string[] names)
        {
            try
            {
                if (stock == null || (Time.realtimeSinceStartup - lastScan > 10f && !AnyFound(names))) Scan();
                foreach (var n in names) if (stock.TryGetValue(n, out var c) && c != null) return c;
            }
            catch (Exception e) { LogOnce("clip lookup", e); }
            return null;
        }

        static bool AnyFound(string[] names)
        {
            foreach (var n in names) if (stock.TryGetValue(n, out var c) && c != null) return true;
            return false;
        }

        static void Scan()
        {
            lastScan = Time.realtimeSinceStartup;
            stock = new Dictionary<string, AudioClip>(StringComparer.OrdinalIgnoreCase);
            foreach (var c in Resources.FindObjectsOfTypeAll<AudioClip>())
                if (c != null && !stock.ContainsKey(c.name)) stock[c.name] = c;
        }
    }

    public sealed class RailAudioDriver : MonoBehaviour
    {
        RailgunPodDriver pod;
        AudioCfg cfg;
        AudioSource cowlSrc, lockSrc, chargeSrc, whineSrc, tonesSrc;
        AudioClip servoClip, clickClip;
        float prevP, prevCharge, lastRise = -100f, whineVol;
        readonly float[] lastCue = { -100f, -100f, -100f, -100f, -100f };
        bool failed, ready;

        internal void Init(RailgunPodDriver p, AudioCfg c)
        {
            pod = p; cfg = c; prevP = p.p; failed = false;
            var g = pod.gun.GetComponentInChildren<AudioSource>(true);                       // the stock mount's own sources: the same mixer group, so the sounds follow the game's volume sliders
            var group = g != null ? g.outputAudioMixerGroup : null;
            cowlSrc = Make("LOC_Railgun_Snd_Cowl", true, false, group);
            lockSrc = Make("LOC_Railgun_Snd_Lock", true, false, group);
            chargeSrc = Make("LOC_Railgun_Snd_Charge", true, false, group);
            whineSrc = Make("LOC_Railgun_Snd_Charge", true, true, group);
            tonesSrc = Make(null, false, false, group);
            servoClip = OwnClip("RAILSND_SERVO");
            clickClip = OwnClip("RAILSND_CLICK");
            ready = true;
        }

        AudioClip OwnClip(string childName)
        {
            var t = pod.gun.transform.Find(childName);
            var s = t != null ? t.GetComponent<AudioSource>() : null;
            return s != null ? s.clip : null;
        }

        AudioSource Make(string locator, bool spatial, bool loop, UnityEngine.Audio.AudioMixerGroup group)
        {
            var parent = (locator != null ? pod.FindPart(locator) : null) ?? pod.gun.transform;
            var go = new GameObject("RAILSND_src");
            go.transform.SetParent(parent, false);
            var s = go.AddComponent<AudioSource>();
            s.playOnAwake = false; s.loop = loop; s.outputAudioMixerGroup = group;
            s.spatialBlend = spatial ? 1f : 0f;
            s.rolloffMode = AudioRolloffMode.Logarithmic; s.minDistance = 4f; s.maxDistance = 200f; s.dopplerLevel = 0.3f;
            s.volume = 1f;
            return s;
        }

        void OnEnable() { RailCues.Cue += OnCue; }
        void OnDisable() { RailCues.Cue -= OnCue; }

        void Update()
        {
            if (!ready || pod == null || pod.aircraft == null) return;
            try
            {
                float p = pod.p;
                var ev = RailAudioRules.Events(prevP, p, cfg);
                prevP = p;
                if (failed || !RailAudio.On) { StopWhine(); return; }
                if (ev != PodSound.None) Play(ev);
                Whine(p);
            }
            catch (Exception e) { failed = true; StopWhine(); RailAudio.LogOnce("update", e); }
        }

        void OnDestroy() { RailCues.Cue -= OnCue; }

        void Play(PodSound ev)
        {
            if ((ev & PodSound.CowlOpen) != 0) Voice("cowl_open", cowlSrc, cfg.mech, 1f);
            if ((ev & PodSound.RailsLower) != 0) Rails(chargeSrc, 1f);
            if ((ev & PodSound.RailsExtend) != 0) Rails(lockSrc, 0.92f);
            if ((ev & PodSound.Lock) != 0) Voice("lock", lockSrc, cfg.mech, 1f);
            if ((ev & PodSound.RailsRetract) != 0) Rails(lockSrc, 0.8f);
            if ((ev & PodSound.CowlClose) != 0) Voice("cowl_close", cowlSrc, cfg.mech, 1f);
            if ((ev & PodSound.Uplock) != 0) Voice("lock", lockSrc, cfg.mech, 0.85f);
        }

        float Jit() => RailAudioRules.Jitter(cfg, Random.value);

        void Voice(string role, AudioSource src, float level, float pitchMul)
        {
            var v = RailAudioRules.VoiceFor(role);
            var clip = v != null ? RailAudio.Stock(v.names) : null;
            if (clip == null || src == null) return;                                         // no such clip loaded: skipped silently
            src.pitch = v.pitch * pitchMul * Jit();
            src.PlayOneShot(clip, Mathf.Clamp(cfg.master * level * v.volume, 0f, 2f));
        }

        void Rails(AudioSource src, float pitchMul)
        {
            if (servoClip == null) { Voice("rails_fallback", src, cfg.mech, pitchMul); return; }
            if (src == null) return;
            src.pitch = pitchMul * Jit();
            src.PlayOneShot(servoClip, Mathf.Clamp(cfg.master * cfg.mech, 0f, 2f));
        }

        void Whine(float p)
        {
            bool localSim = pod.aircraft.LocalSim;                                            // the charge is the owner's; a remote copy has no rising charge to follow
            var ps = localSim ? RailgunPod.Supply(pod.aircraft) : null;
            float charge = ps != null ? ps.GetChargeKJ() : 0f;
            if (charge > prevCharge + 0.01f) lastRise = Time.time;
            prevCharge = charge;
            float share = RailAudioRules.Share(charge, cfg.storeKj);
            float target = RailAudioRules.WhineVolume(cfg, pod.Out, Time.time - lastRise < RailAudioRules.WhineLiveS, share);
            whineVol = Mathf.MoveTowards(whineVol, target, Time.deltaTime * 3f);
            if (whineVol <= 0.001f) { StopWhine(); return; }
            var v = RailAudioRules.VoiceFor("whine");
            var clip = v != null ? RailAudio.Stock(v.names) : null;
            if (clip == null || whineSrc == null) return;
            if (whineSrc.clip != clip) { whineSrc.Stop(); whineSrc.clip = clip; }
            whineSrc.volume = Mathf.Clamp01(whineVol * v.volume);
            whineSrc.pitch = v.pitch * RailAudioRules.WhinePitch(cfg, share);
            if (!whineSrc.isPlaying) whineSrc.Play();
        }

        void StopWhine()
        {
            whineVol = 0f;
            if (whineSrc != null && whineSrc.isPlaying) whineSrc.Stop();
        }

        // only the local player's aircraft hears the HUD's cues (the HUD itself is drawn for that aircraft only)
        bool IsPlayersAircraft()
        {
            var hud = SceneSingleton<CombatHUD>.i;
            return hud != null && pod != null && hud.aircraft == pod.aircraft;
        }

        void OnCue(string cue)
        {
            if (failed || !ready || !RailAudio.On) return;
            try
            {
                var tone = RailAudioRules.ForCue(cue);
                if (tone == CueTone.None || !IsPlayersAircraft()) return;
                if (!RailAudioRules.CueGateOpen(Time.time, lastCue[(int)tone])) return;
                lastCue[(int)tone] = Time.time;
                switch (tone)
                {
                    case CueTone.Solve: Tone("tone_solve"); break;
                    case CueTone.Track: Tone("tone_track"); break;
                    case CueTone.Lost: Tone("tone_lost"); break;
                    case CueTone.Refused:
                        if (clickClip != null && chargeSrc != null) { chargeSrc.pitch = Jit(); chargeSrc.PlayOneShot(clickClip, Mathf.Clamp(cfg.master * cfg.click, 0f, 2f)); }
                        else Voice("click_fallback", chargeSrc, cfg.click, 1f);
                        break;
                }
            }
            catch (Exception e) { failed = true; RailAudio.LogOnce("cue", e); }
        }

        void Tone(string role)
        {
            var v = RailAudioRules.VoiceFor(role);
            var clip = v != null ? RailAudio.Stock(v.names) : null;
            if (clip == null || tonesSrc == null) return;
            tonesSrc.pitch = v.pitch * Jit();
            tonesSrc.PlayOneShot(clip, Mathf.Clamp(cfg.master * cfg.tone * v.volume, 0f, 2f));
        }
    }
}
#endif
