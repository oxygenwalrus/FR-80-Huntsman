using BepInEx.Bootstrap;
using BepInEx.Configuration;

namespace NukeOps.NX
{
    // Every ARGUS / TALOS switch for the mod configuration menu (F1). All are read live.
    internal static class ArgusOptions
    {
        internal const string Main = "A.R.G.U.S. & T.A.L.O.S.", Visor = "A.R.G.U.S. Visor", Sound = "A.R.G.U.S. Sounds";
        const string VoiceMod = "com.Aeriicatmeow.NuclearOptionVWS";

        static ConfigEntry<bool> enabled, wheel, shoot, markers, missileCues, groundWarnings, guides, ordnance, declutter, cockpitOnly,
            missileCalls, groundCalls, flightCalls, systemCalls, shootCall, contactCalls, weaponCalls, replyCalls, advisoryCalls, laserSound, clicks, replace, yield;
        static bool? voiceMod;
        internal const string Crew = "A.R.G.U.S. Copilot";
        static ConfigEntry<CrewStyle> style;
        static ConfigEntry<bool> concise, context, milestones, degraded, subtitles, ambient, suppress, pages, urgency;
        internal static CrewStyle Style => style?.Value ?? CrewStyle.Professional;
        internal static bool Compact => Read(concise) && !ArgusWheel.Expanded;
        // Director 2026-12-16: "they should also replace vanilla voice". On: ARGUS is the only voice on this jet and never waits
        // for the game's interface sounds. Off: the game's own voice as before, and ARGUS gives way to it.
        internal static bool NativeFirst => !Read(replace);
        internal static bool Captions => subtitles?.Value == true;
        internal static bool Milestones => milestones?.Value == true;
        internal static bool Ambient => Style == CrewStyle.Companion && Read(ambient);
        internal static bool Suppress => Read(suppress);
        internal static bool AutoPages => Read(pages);
        internal static bool Situational => Read(context) && Style != CrewStyle.Minimal;
        internal static bool Health => Read(degraded);
        internal static bool Urgency => Read(urgency);

        internal static void Bind(ConfigFile config)
        {
            style = config.Bind(Crew, "Personality", CrewStyle.Professional, "Minimal keeps warnings and requested reports. Companion adds occasional arrival and departure remarks. One computer voice throughout.");
            concise = config.Bind(Crew, "Adaptive visor", true, "Keep optional detail off the visor until expanded. Persistent warnings stay available.");
            context = config.Bind(Crew, "Contextual dialogue", true, "Announce changes to the current flight and recovery.");
            milestones = config.Bind(Crew, "Flight milestones", false, "Announce departure, Mach one and landing.");
            degraded = config.Bind(Crew, "Degraded data calls", true, "Report unavailable or restored fuel and recovery information.");
            subtitles = config.Bind(Crew, "Copilot subtitles", false, "Show the current sortie phrase in the existing notification line.");
            ambient = config.Bind(Crew, "Ambient commentary", true, "Allow Companion startup and return remarks.");
            suppress = config.Bind(Crew, "Extra repetition suppression", true, "Keep repeated routine announcements quiet for longer.");
            pages = config.Bind(Crew, "Automatic recovery page", true, "Prepare the approach page near the selected field unless a manual page or camera is in use.");
            urgency = config.Bind(Crew, "Dynamic urgency", true, "Shorten routine dialogue under workload by dropping nonessential remarks. Voice stays unchanged.");
            enabled = Modes.Shared(On(config, Main, "Enabled", "Master switch for A.R.G.U.S. and T.A.L.O.S. (visor, sounds, task wheel, cockpit advisories)."), "argus");
            wheel = On(config, Main, "Task Wheel", "Tap the wheel key to accept, hold it for the task wheel.");

            shoot = Modes.Shared(On(config, Visor, "Shoot cue and engagement card", "SHOOT / IN RANGE, the launch-zone ladder and the off-boresight target card."), "shoot");
            markers = Modes.Shared(On(config, Visor, "Threat markers", "Emitter bracket, off-screen threat chevrons and last-known positions."), "markers");
            missileCues = Modes.Shared(On(config, Visor, "Missile defence cues", "Missile closing clock, the button to press (PRESS FLARES / PRESS JAMMER), the BREAK roll guide, the notch gates, the laser roll / turn guide and the line that says what the automatic defences are doing."), "missile");
            groundWarnings = On(config, Visor, "Ground warnings", "PULL UP and TERRAIN on the visor.");
            guides = Off(config, Visor, "Laser, notch and landing guides", "The landing tunnel. (The notch gates and Hades guides are under Missile defence cues.)");
            ordnance = Off(config, Visor, "Own missile status", "The word about your own missiles in flight (crank, support, turn away).");
            declutter = On(config, Visor, "Declutter in a missile fight", "Show only defence cues while a missile is close or near the ground.");
            cockpitOnly = On(config, Visor, "Cockpit view only", "Hide ARGUS visor overlays in external and chase cameras.");

            if (ArgusAudioRules.VoiceShipped) BindVoice(config);
            laserSound = On(config, Sound, "Laser sound", "The Hades laser: engaging, kill, low and ready, the tick on a new target and the pulse-recharged tone.");
            clicks = On(config, Sound, "Control clicks", "Task wheel clicks.");
        }

        // The spoken calls' switches, only in a release that ships the voice.
        static void BindVoice(ConfigFile config)
        {
            missileCalls = On(config, Sound, "Missile calls", "Launch with clock direction, Break, Flares, Jam it, laser saturated, masked or unable to fire.");
            groundCalls = On(config, Sound, "Ground calls", "Pull up, Altitude, Sink rate.");
            flightCalls = Off(config, Sound, "Flight calls", "Angle of attack, Over G, Airspeed.");
            systemCalls = On(config, Sound, "System calls", "Engine fire and failure, wing and control damage, Bingo, fuel, countermeasures, Guns only, Winchester.");
            shootCall = Off(config, Sound, "Shoot call", "Lock tone and \"Shoot\" when the locked target is in the launch zone.");
            contactCalls = Off(config, Sound, "Contact calls", "New bandits and air defences with their clock position and range, radar lock, merge.");
            weaponCalls = Off(config, Sound, "Weapon calls", "Fox one, two and three, rifle, bombs away, active, crank, support, missed, good kill.");
            replyCalls = Off(config, Sound, "Spoken replies", "A short spoken answer to a task wheel order, and the spoken status.");
            advisoryCalls = Off(config, Sound, "Advisory calls", "Check weapon, bay doors open.");
            replace = On(config, Sound, "Replace game voice", "On this aircraft only: ARGUS speaks the game's own warnings (stall, overspeed, gear, engine failure) in its voice, the game's voice and stall horn stay silent, and ARGUS no longer pauses for interface sounds. Off: the game's voice as before.");
            yield = On(config, Sound, "Quiet where another voice mod speaks", "With the NuclearOption-VWS mod installed, leave it the calls it also makes (pull up, altitude, angle of attack, over G, missile, flares, fuel).");
        }

        // Director 2026-12-14: warnings that keep you alive start on; advanced cues and chatter start off, to be switched on by choice.
        // Director 2026-12-16: the game's voice is replaced by default (a new key, so an older "off" saved in the config does not carry over).
        static ConfigEntry<bool> On(ConfigFile config, string section, string key, string text) => config.Bind(section, key, true, text);
        static ConfigEntry<bool> Off(ConfigFile config, string section, string key, string text) => config.Bind(section, key, false, text);

        static bool Read(ConfigEntry<bool> entry) => entry == null || entry.Value;

        internal static bool Enabled => !Modes.Vanilla && Modes.Read(enabled);
        internal static bool Wheel => Read(wheel);
        internal static bool ShootCue => Modes.Read(shoot) || ArgusWheel.Expanded;
        internal static bool Markers => Modes.Read(markers) || ArgusWheel.Expanded;
        internal static bool MissileCues => Modes.Read(missileCues);
        internal static bool GroundWarnings => Read(groundWarnings);
        internal static bool Guides => Read(guides) || ArgusWheel.Expanded;
        internal static bool Ordnance => Read(ordnance) || ArgusWheel.Expanded;
        internal static bool Declutter => Read(declutter);
        internal static bool CockpitOnly => Read(cockpitOnly);
        internal static bool GameSounds => ArgusAudioRules.VoiceShipped && !Modes.Vanilla && Read(replace);

        /// <summary>Whether this call may sound now.</summary>
        internal static bool Allows(Tone tone)
        {
            if (!ArgusAudioRules.VoiceShipped && ArgusAudioRules.Spoken(tone)) return false;
            if (Read(yield) && ArgusAudioRules.VoiceModSpeaks(tone))
            {
                if (voiceMod == null) voiceMod = Chainloader.PluginInfos.ContainsKey(VoiceMod);
                if (voiceMod.Value) return false;
            }
            switch (ArgusAudioRules.Group(tone))
            {
                case CallGroup.Missile: return Read(missileCalls);
                case CallGroup.Ground: return Read(groundCalls);
                case CallGroup.Flight: return Read(flightCalls);
                case CallGroup.Systems: return Read(systemCalls);
                case CallGroup.Shoot: return Read(shootCall);
                case CallGroup.Advisory: return Read(advisoryCalls);
                case CallGroup.Laser: return Read(laserSound);
                case CallGroup.Click: return Read(clicks);
                case CallGroup.Contacts: return !Compact && Read(contactCalls);
                case CallGroup.Weapons: return !Compact && Read(weaponCalls);
                case CallGroup.Replies: return Read(replyCalls);
                default: return GameSounds;
            }
        }
    }
}
