using System;
using System.IO;
using BepInEx.Configuration;
using UnityEngine;

namespace NukeOps.NX
{
    // Plays the ARGUS callouts (ArgusAudioRules) on the game's interface channel, so the game's volume sliders apply.
    // Edges come from ArgusCues; pull-up, terrain, break, flares and SHOOT from what the visor and portal worked out;
    // flight, damage, fuel and stores calls from ArgusCallouts.cs.
    internal sealed partial class ArgusAudio : MonoBehaviour
    {
        static ConfigEntry<bool> on;
        static ConfigEntry<float> volume;
        static ArgusAudio instance;

        readonly AudioClip[] clips = new AudioClip[Enum.GetValues(typeof(Tone)).Length];
        readonly float[] pans = new float[Enum.GetValues(typeof(Tone)).Length];
        readonly AudioClip[] words = new AudioClip[Enum.GetValues(typeof(Tone)).Length];
        readonly float[] leadSeconds = new float[Enum.GetValues(typeof(Tone)).Length];
        AudioSource warning, click, hold, bed;
        CallBoard board;
        Tone masked, bedTone;
        bool routed, shootSaid, failed;
        float nextShoot, holdFrom, shootSeen = -10f, maskedSeen = -10f;

        internal static void Start(ConfigFile config)
        {
            on = config.Bind(ArgusOptions.Main, "Warning Tones", true, "Sound ARGUS callouts and tones (all of them).");
            // Director 2026-12-16: louder. A new key at full level (the old "Warning Tone Volume" defaulted to 0.7 and is no longer read);
            // the lines themselves are also levelled louder by tools/argus_voice.py.
            volume = config.Bind(ArgusOptions.Main, "Voice Volume", 1f,
                new ConfigDescription("Level of the ARGUS voice and tones on the game's interface channel.", new AcceptableValueRange<float>(0f, 1f)));
            var host = new GameObject("NukeOps_ArgusAudio") { hideFlags = HideFlags.HideAndDontSave };
            DontDestroyOnLoad(host);
            instance = host.AddComponent<ArgusAudio>();
            if (ArgusAudioRules.VoiceShipped) ArgusGameVoice.Start();
        }

        /// <summary>A control click (wheel, accept, refused): its own channel, never cuts a warning.</summary>
        internal static void Click(Tone tone, float pan = 0f)
        {
            if (instance != null) instance.Play(tone, pan, true);
        }

        /// <summary>The spoken answer to a wheel task.</summary>
        internal static void Reply(Tone tone)
        {
            if (instance != null) instance.Play(tone, 0f, false);
        }

        /// <summary>A repeating alarm is sounding that a tap would silence.</summary>
        internal static bool Nagging => instance != null && !instance.failed && instance.board.Nagging;

        /// <summary>Silence it until what caused it has gone. False when there was nothing to silence.</summary>
        internal static bool Hush()
        {
            if (instance == null || instance.failed || !instance.board.Hush(Time.unscaledTime, out bool cut)) return false;
            if (cut) instance.warning.Stop();
            return true;
        }

        /// <summary>Speak the status the wheel was asked for.</summary>
        internal static void Status(TalosBus bus)
        {
            if (instance == null || instance.failed || on == null) return;
            try { instance.SayStatus(bus); }
            catch (Exception e) { instance.Fail(e); }
        }

        /// <summary>ARGUS is speaking for this jet in place of the game's voice (ArgusGameVoice): the switch is on and ARGUS is
        /// running on the player's own Huntsman. False on any other aircraft, in Standby, or after a fault.</summary>
        internal static bool ReplacesGameVoice
        {
            get
            {
                var a = instance;
                var bus = TalosBus.Local;
                return a != null && !a.failed && on != null && on.Value && ArgusOptions.Enabled && ArgusOptions.GameSounds
                    && bus != null && bus.State.Mode != ArgusMode.Standby;
            }
        }

        /// <summary>A prompt the game would have spoken, said in the ARGUS voice.</summary>
        internal static void SayForGame(Tone tone)
        {
            if (instance != null && Time.timeScale != 0f) instance.Play(tone, 0f, false);
        }

        void Awake()
        {
            warning = Source();
            click = Source();
            hold = Source();
            hold.loop = true;
            bed = Source();
            bed.loop = true;
            board = new CallBoard((tone, words) =>
            {
                var clip = words ? Words(tone) : Clip(tone);
                return clip != null ? clip.length : 0f;
            });
        }

        void OnEnable() => ArgusCues.OnCue += OnCue;

        void OnDisable()
        {
            ArgusCues.OnCue -= OnCue;
            RestoreGameSounds();
        }

        AudioSource Source()
        {
            var source = gameObject.AddComponent<AudioSource>();
            source.playOnAwake = false;
            source.spatialBlend = 0f;
            source.ignoreListenerPause = false;
            source.priority = 32;
            return source;
        }

        // A spoken call comes out of the DLL as two pieces (alert sound, words); the clicks and the lock tone are made in code.
        static float[] Voice(string name, out int rate)
        {
            rate = ArgusAudioRules.Rate;
            using var stream = typeof(ArgusAudio).Assembly.GetManifestResourceStream("ARGUS.Voice." + name + ".wav");
            if (stream == null) return null;
            using var copy = new MemoryStream();
            stream.CopyTo(copy);
            return ArgusAudioRules.ReadWav(copy.ToArray(), out rate);
        }

        static AudioClip Make(string name, float[] samples, int rate)
        {
            if (samples == null || samples.Length == 0) return null;
            var clip = AudioClip.Create(name, samples.Length, 1, rate, false);
            clip.SetData(samples, 0);
            clip.hideFlags = HideFlags.DontSave;
            return clip;
        }

        /// <summary>The whole call: alert sound, then words.</summary>
        AudioClip Clip(Tone tone)
        {
            int index = (int)tone;
            if (clips[index] != null) return clips[index];
            if (!ArgusAudioRules.Spoken(tone)) return clips[index] = Make("ARGUS_" + tone, ArgusAudioRules.Render(tone), ArgusAudioRules.Rate);
            var said = Voice(tone.ToString(), out int rate);
            var lead = Voice(tone + ".lead", out _);
            if (said == null || lead == null) return null;
            var whole = new float[lead.Length + said.Length];
            Array.Copy(lead, whole, lead.Length);
            Array.Copy(said, 0, whole, lead.Length, said.Length);
            leadSeconds[index] = lead.Length / (float)rate;
            return clips[index] = Make("ARGUS_" + tone, whole, rate);
        }

        AudioClip Words(Tone tone)
        {
            int index = (int)tone;
            if (words[index] != null) return words[index];
            var said = Voice(tone.ToString(), out int rate);
            return words[index] = Make("ARGUS_" + tone + "_words", said, rate);
        }

        bool Play(Tone tone, float pan, bool control, AudioClip report = null)
        {
            if (failed || on == null || !on.Value || !ArgusOptions.Allows(tone)) return false;
            try
            {
                if (NativeBusy()) return false;
                Route();
                if (control)
                {
                    var tick = Clip(tone);
                    if (tick == null) return false;
                    click.panStereo = pan;
                    click.PlayOneShot(tick, volume.Value);
                    return true;
                }
                if (report == null && Clip(tone) == null) return false;
                if (!board.Once(tone, Time.unscaledTime, out bool words, report != null ? report.length : 0f)) return false;
                Sound(report != null ? report : words ? Words(tone) : Clip(tone), pan);
                return true;
            }
            catch (Exception e)
            {
                Fail(e);
                return false;
            }
        }

        // Anything going wrong ends ARGUS sounds for good, with the game's own stall and overspeed sounds put back.
        void Fail(Exception error)
        {
            if (failed) return;
            failed = true;
            Plugin.Log.LogWarning("ARGUS sounds disabled, the game's own are back: " + error);
            try { Quiet(); }
            finally { RestoreGameSounds(); }
        }

        void Sound(AudioClip clip, float pan)
        {
            if (clip == null) return;
            warning.Stop();
            warning.clip = clip;
            warning.panStereo = pan;
            warning.volume = volume.Value;
            warning.Play();
        }

        void Route()
        {
            if (routed || SoundManager.i == null) return;
            warning.outputAudioMixerGroup = click.outputAudioMixerGroup = SoundManager.i.InterfaceMixer;
            hold.outputAudioMixerGroup = bed.outputAudioMixerGroup = SoundManager.i.InterfaceMixer;
            routed = true;
        }

        // The lock tone stays for as long as the shot does: under its own "Shoot.", well back under anything else,
        // and out of the way of a stall, angle-of-attack or overspeed tone.
        void Hold(bool active, float now)
        {
            if (!active || failed || !ArgusOptions.Allows(Tone.LockHold) || bed.isPlaying)
            {
                if (hold.isPlaying) hold.Stop();
                return;
            }
            if (now < holdFrom) return;
            bool talking = !board.Free(now) && board.Playing != Tone.Shoot;
            hold.volume = volume.Value * ArgusAudioRules.BedLevel(talking);
            if (hold.isPlaying) return;
            Route();
            hold.clip = Clip(Tone.LockHold);
            hold.Play();
        }

        // The one steady warning tone for the jet's state (the worst of stall, overspeed, angle of attack): under the voice.
        void Bed(Tone? tone, float now)
        {
            if (tone == null || failed || !ArgusOptions.Allows(tone.Value))
            {
                if (bed.isPlaying) bed.Stop();
                return;
            }
            bed.volume = volume.Value * ArgusAudioRules.BedLevel(!board.Free(now));
            if (bed.isPlaying && bedTone == tone.Value) return;
            Route();
            bedTone = tone.Value;
            bed.clip = Clip(bedTone);
            bed.Play();
        }

        // Left or right of the nose -> that ear, not fully (both ears always hear a warning).
        static float Pan(float relativeBearing) =>
            float.IsNaN(relativeBearing) ? 0f : 0.6f * Mathf.Sin(relativeBearing * Mathf.Deg2Rad);

        void OnCue(ArgusCue cue)
        {
            if (Time.timeScale == 0f) return;
            switch (cue.Id)
            {
                case ArgusCueId.ArgusBingo: Play(Tone.Bingo, 0f, false); break;
                case ArgusCueId.ArgusSplash: Play(Tone.GoodKill, 0f, false); break;
                case ArgusCueId.TalosSaturated: Overwhelmed(); break;
                // "roll left / right" comes from the side to roll toward
                case ArgusCueId.TalosHadesMaskedLeft: masked = Tone.MaskedLeft; maskedSeen = Time.unscaledTime; break;
                case ArgusCueId.TalosHadesMaskedRight: masked = Tone.MaskedRight; maskedSeen = Time.unscaledTime; break;
                case ArgusCueId.ArgusWeaponMismatch: Play(Tone.Weapon, 0f, false); break;
                case ArgusCueId.ArgusBayStealthWarn: Play(Tone.Bays, 0f, false); break;
                // The beam going onto a missile is followed frame by frame (ArgusHadesCalls.cs).
                // Damage is named by ArgusCallouts.cs. Emitter isolated / down stay silent: the game already sounds the radar warning.
            }
        }

        // A condition that sounds again and again while it holds; the board decides whose turn it is.
        void Loop(Tone tone, bool active, float pan)
        {
            pans[(int)tone] = pan;
            board.Want(tone, active && !failed && ArgusOptions.Allows(tone) && Clip(tone) != null, Time.unscaledTime);
        }

        // Only read the game's channels. Never stop, duck or reroute another source.
        static readonly System.Reflection.FieldInfo uiField = SourceField("interfaceSource");
        static readonly System.Reflection.FieldInfo alertField = SourceField("radarWarningSource");
        static System.Reflection.FieldInfo SourceField(string name) => typeof(SoundManager).GetField(name,
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
        SoundManager owner;
        AudioSource ui, alert, horn;
        AoADisplay gauge;
        float pauseUntil, checkHorn;
        GaugeSearch gaugeSearch;
        TalosBus audioOwner;
        bool NativeBusy()
        {
            if (!ArgusOptions.NativeFirst) return false;
            var sound = SoundManager.i;
            if (sound == null) return false;
            if (owner != sound || ui == null || alert == null)
            {
                owner = sound;
                ui = uiField?.GetValue(sound) as AudioSource;
                alert = alertField?.GetValue(sound) as AudioSource;
            }
            float now = Time.unscaledTime;
            if (now >= checkHorn)
            {
                checkHorn = now + 1;
                if (gauge == null) gauge = stallApp != null ? stallApp : gaugeSearch.Due(now) ? FindObjectOfType<AoADisplay>() : null;
                horn = gauge == null ? null : typeof(AoADisplay).GetField("hornSource",
                    System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)?.GetValue(gauge) as AudioSource;
            }
            if ((ui != null && ui.isPlaying) || (alert != null && alert.isPlaying) || (horn != null && horn.isPlaying))
                pauseUntil = now + .25f;
            return now < pauseUntil;
        }

        void LateUpdate()
        {
            if (failed || warning == null || TalosBus.Local == null) return;
            bool busy = NativeBusy();
            if (busy) board.YieldToGame();
            if (busy && warning.isPlaying) warning.Stop();
            if (busy && click.isPlaying) click.Stop();
            hold.mute = bed.mute = busy;
        }

        internal static bool SpeakFlight(Tone tone)
        {
            var a = instance;
            return a != null && !a.failed && !a.warning.isPlaying && !a.NativeBusy()
                && a.board.Free(Time.unscaledTime) && a.Play(tone, 0f, false);
        }

        void Update()
        {
            if (failed) return;
            try { Tick(); }
            catch (Exception e) { Fail(e); }
        }

        void Tick()
        {
            var bus = TalosBus.Local;
            if (!ReferenceEquals(audioOwner, bus))
            {
                Quiet();
                audioOwner = bus;
                gauge = null;
                horn = null;
                checkHorn = 0;
                gaugeSearch = default;
            }
            if (bus == null || bus.State.Mode == ArgusMode.Standby || on == null || !on.Value)
            {
                Quiet();
                RestoreGameSounds();
                Array.Clear(launches, 0, launches.Length);      // what flew while ARGUS was off is not news afterwards
                Array.Clear(own, 0, own.Length);
                lased = null;
                return;
            }
            if (Time.timeScale == 0f)
            {
                Quiet();
                return;
            }
            var cues = bus.Sounds;
            bool fresh = Time.time < cues.Until;
            board.Fighting = fresh && cues.Defending;
            Loop(Tone.PullUp, fresh && cues.PullUp, 0f);
            Loop(Tone.Terrain, fresh && cues.Terrain && !cues.PullUp, 0f);
            float pan = Pan(cues.MissileBearing);
            Loop(Tone.BreakRight, fresh && cues.Break && cues.BreakRight, pan);
            Loop(Tone.BreakLeft, fresh && cues.Break && !cues.BreakRight, pan);
            Loop(Tone.Flares, fresh && cues.Flares, pan);
            float now = Time.unscaledTime;
            bool stillMasked = now - maskedSeen < 0.3f || (maskedSeen > 0f && bus.Talos.Hades == TalosHadesStatus.Masked);
            Loop(Tone.MaskedLeft, stillMasked && masked == Tone.MaskedLeft, -0.8f);
            Loop(Tone.MaskedRight, stillMasked && masked == Tone.MaskedRight, 0.8f);
            if (!stillMasked) maskedSeen = -10f;
            else wasMasked = true;
            var shot = bus.Shoot;
            bool shoot = !(fresh && cues.Defending) && shot.Target != null && !shot.Target.disabled && Time.time <= shot.Expires && shot.Kind == 0;
            if (shoot) shootSeen = now;
            bool locked = now - shootSeen <= 0.4f;      // a solution flickering at the edge of range does not stutter
            if (!locked) shootSaid = false;
            else if (!shootSaid)
            {
                if (now < nextShoot) shootSaid = true;  // said a moment ago: only the tone comes back
                else if (Play(Tone.Shoot, 0f, false))
                {
                    shootSaid = true;
                    nextShoot = now + 4f;
                    holdFrom = now + leadSeconds[(int)Tone.Shoot];
                }
            }
            Watch(bus);
            TrackLaser(watched, now);      // before TrackMissiles: a laser kill is not also "defeated"
            TrackMissiles();
            TrackOwn();
            GameSounds();
            Repeats(bus, fresh && (cues.PullUp || cues.Terrain));
            if (!failed && !NativeBusy() && board.Next(now, out var next, out bool words))
            {
                Route();
                Sound(words ? Words(next) : Clip(next), pans[(int)next]);
            }
            Hold(locked && shootSaid, now);
        }

        void Quiet()
        {
            if (warning.isPlaying) warning.Stop();
            if (click.isPlaying) click.Stop();
            if (hold.isPlaying) hold.Stop();
            if (bed.isPlaying) bed.Stop();
            board.Reset();
            shootSaid = false;
            shootSeen = maskedSeen = -10f;
        }
    }

    public sealed partial class TalosBus
    {
        /// <summary>What the visor worked out this frame that has a sound (stale after Until, e.g. the map is open).</summary>
        internal struct SoundState
        {
            internal bool PullUp, Terrain, Break, BreakRight, Flares, Defending, Radar, Heat;    // Radar / Heat: what is coming at us
            internal float NotchTurn;               // degrees to the notch heading, right = positive; NaN = none
            internal float MissileBearing, Until;   // bearing relative to the nose, degrees; NaN = unknown
        }

        internal SoundState Sounds;

        internal Aircraft Jet => aircraft;
        internal DamageSide EngineSide => engineFailed;
        internal DamageSide WingSide => wingCritical;
        internal uint LostParts => lostParts;
        internal string LossLabel(int index) => lossLabels != null && index < lossLabels.Length ? lossLabels[index] : null;
    }
}
