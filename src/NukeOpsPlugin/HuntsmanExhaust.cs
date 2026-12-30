using System;
using System.IO;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;

namespace NukeOps.NX
{
    // Exterior only. Never write to a stock source, clip, mixer, or the game's Doppler list.
    public sealed class HuntsmanExhaust : MonoBehaviour
    {
        static ConfigEntry<bool> enabledMix;
        static ConfigEntry<float> weight, texture, flyby;
        static readonly string[] Names = { "Huntsman roar", "Huntsman crackle", "Huntsman pass" };
        static readonly AudioClip[] Clips = new AudioClip[3];
        static AccessTools.FieldRef<Aircraft, bool> cockpit;
        static bool available;
        Aircraft aircraft;
        ExhaustPlume engines;
        AudioSource exhaust, intake, roar, crackle, rush;
        PassEnvelope pass;

        internal static void Configure(ConfigFile config)
        {
            const string section = "Huntsman audio";
            enabledMix = config.Bind(section, "Enhanced exterior", true, "Off restores the original engine and flyby mix.");
            ConfigEntry<float> Trim(string label, string help) => config.Bind(section, label, 1f,
                new ConfigDescription(help, new AcceptableValueRange<float>(0, 1.5f)));
            weight = Trim("Exhaust depth", "Additional low roar under load. 0 disables this layer.");
            texture = Trim("Jet crackle", "Irregular exhaust crackle, strongest in afterburner.");
            flyby = Trim("Flyby", "Extra rush and exhaust emphasis in a close pass.");
            cockpit = AccessTools.FieldRefAccess<Aircraft, bool>("usingCockpitSounds");
            using var input = new BinaryReader(typeof(HuntsmanExhaust).Assembly.GetManifestResourceStream("Huntsman.Exhaust"));
            for (int i = 0; i < Clips.Length; ++i)
            {
                int count = input.ReadInt32();
                if (count < 24000 || count > 480000) throw new InvalidDataException(Names[i]);
                var data = new float[count];
                var raw = input.ReadBytes(count * 2);
                if (raw.Length != count * 2) throw new EndOfStreamException();
                for (int j = 0; j < count; ++j) data[j] = (short)(raw[j*2] | raw[j*2+1] << 8) / 32768f;
                var clip = AudioClip.Create(Names[i], count, 1, 24000, false);
                if (!clip.SetData(data, 0)) throw new InvalidDataException(Names[i]);
                clip.hideFlags = HideFlags.DontUnloadUnusedAsset;
                Clips[i] = clip;
            }
            available = true;
        }

        internal static void Attach(ExhaustPlume plume)
        {
            if (!available || plume.GetComponent<HuntsmanExhaust>()) return;
            var ac = plume.GetComponent<Aircraft>();
            if (!ac || !NxOwn.Is(ac)) return;
            var mix = ac.gameObject.AddComponent<HuntsmanExhaust>();
            try
            {
                mix.engines = plume;
                mix.aircraft = ac;
                mix.exhaust = AccessTools.Field(typeof(Aircraft), "exhaustAirMaxAudio")?.GetValue(ac) as AudioSource;
                mix.intake = AccessTools.Field(typeof(Aircraft), "intakeAirAudio")?.GetValue(ac) as AudioSource;
                if (!mix.exhaust || !mix.intake) throw new InvalidOperationException("No exterior sources");
                mix.roar = Make(mix.exhaust, 0);
                mix.crackle = Make(mix.exhaust, 1);
                mix.rush = Make(mix.intake, 2);
            }
            catch (Exception ex) { mix.Fail(ex); }
        }

        static AudioSource Make(AudioSource model, int index)
        {
            var child = new GameObject(Names[index]);
            child.transform.SetParent(model.transform, false);
            var s = child.AddComponent<AudioSource>();
            s.playOnAwake = false;
            s.loop = true;
            s.volume = 0;
            s.clip = Clips[index];
            s.outputAudioMixerGroup = model.outputAudioMixerGroup;
            s.priority = Mathf.Min(255, model.priority + 12);
            s.minDistance = model.minDistance;
            s.maxDistance = model.maxDistance;
            s.spatialBlend = model.spatialBlend;
            s.spread = model.spread;
            s.velocityUpdateMode = model.velocityUpdateMode;
            s.reverbZoneMix = model.reverbZoneMix;
            s.rolloffMode = model.rolloffMode;
            if (model.rolloffMode == AudioRolloffMode.Custom)
                s.SetCustomCurve(AudioSourceCurveType.CustomRolloff, model.GetCustomCurve(AudioSourceCurveType.CustomRolloff));
            return s;
        }

        static void Quiet(AudioSource s)
        {
            if (!s || s.volume == 0) return;
            s.volume = 0;
            s.Stop();
        }

        void OnDisable() => Silence();

        void Silence()
        {
            pass = default;
            Quiet(roar); Quiet(crackle); Quiet(rush);
        }

        void Fail(Exception e)
        {
            enabled = false;
            Plugin.Log.LogWarning("Exhaust mix unavailable, keeping original audio: " + e.Message);
        }

        static void Play(AudioSource s, AudioSource model, float gain, float pitch)
        {
            if (!(gain > .0005f) || model.mute || !model.isActiveAndEnabled || !s.isActiveAndEnabled) { Quiet(s); return; }
            s.dopplerLevel = model.dopplerLevel;
            s.pitch = model.pitch * pitch;
            s.volume = Mathf.Min(.65f, gain);
            if (s.isPlaying) return;
            // No Unity random state changes. Offsets decorrelate aircraft over a formation.
            s.timeSamples = (int)(((uint)s.GetInstanceID() * 7919u + (uint)(AudioSettings.dspTime * 24000)) % (uint)s.clip.samples);
            s.Play();
        }

        void LateUpdate()
        {
            try
            {
                if (!enabledMix.Value || !aircraft || !engines || !exhaust || !intake ||
                    !exhaust.isActiveAndEnabled || cockpit(aircraft) || !aircraft.isActiveAndEnabled)
                { Silence(); return; }
                if (AudioListener.pause || !(Time.deltaTime > 0)) { Silence(); return; }
                var camera = SceneSingleton<CameraStateManager>.i;
                if (!camera) { Silence(); return; }
                Vector3 d = transform.position - camera.transform.position;
                float sweep = pass.Step(d.x, d.y, d.z, Time.deltaTime, aircraft.speed) * flyby.Value;
                engines.EnginePower(out float power, out float burner);
                float rear = exhaust.mute ? 0 : exhaust.volume;
                float front = intake.mute || !intake.isActiveAndEnabled ? 0 : intake.volume;
                var g = ExhaustMix.Gains(power, burner, rear, front, sweep);
                Play(roar, exhaust, g.body * weight.Value, .85f + .15f * power);
                Play(crackle, exhaust, g.crackle * texture.Value, .93f + .09f * burner);
                Play(rush, intake, g.rush, .90f + .15f * Mathf.Clamp01(aircraft.speed / 330f));
            }
            catch (Exception e) { Fail(e); }
        }
    }
}
