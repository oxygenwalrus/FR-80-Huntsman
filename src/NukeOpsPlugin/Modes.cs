using System;
using System.Collections.Generic;
using BepInEx.Configuration;
using HarmonyLib;
using NuclearOption.Networking;
using NuclearOption.Networking.Lobbies;
using Steamworks;
using UnityEngine;

namespace NukeOps.NX
{
    // Quick switches and the host's multiplayer settings.
    //  - "I like Nuclear Option": every extra of ours off on this machine. Saved settings are not changed, only ignored.
    //  - The host writes its big gameplay switches into the Steam lobby's data; players who joined read them from there. Lobby data
    //    instead of a network message: a player or host without the mod is never sent anything (Mirage counts unknown messages as errors).
    //    A dedicated or direct-IP server has no such data: players keep their own settings and automation stays off.
    internal sealed class Modes : MonoBehaviour
    {
        const string Quick = "Quick switches", Host = "Multiplayer (host)", LobbyKey = "nukeops.huntsman.cfg";
        const float Every = 2f, Refresh = 10f;

        static ConfigEntry<bool> vanilla, share, allow, seeThrough;
        static ConfigEntry<AutoLevel> automatic;
        static readonly HashSet<ConfigEntry<bool>> automation = new HashSet<ConfigEntry<bool>>();
        static readonly Dictionary<ConfigEntry<bool>, string> ids = new Dictionary<ConfigEntry<bool>, string>();
        static readonly Dictionary<string, bool> host = new Dictionary<string, bool>();
        static bool hostAllows, multiplayer, hosting;
        static AccessTools.FieldRef<SteamLobby, HostedLobbyInstance> hosted;
        static AccessTools.FieldRef<SteamLobby, LobbyInstance> joined;
        static Func<LobbyInstance, string, string> read;
        static string applied = "", written;
        float next, refresh;
        bool wasJoined;

        internal static event Action Changed;

        internal static bool Vanilla => vanilla != null && vanilla.Value;
        internal static bool MpBlocked => ModeRules.MpBlocked(multiplayer || GameManager.gameState == GameState.Multiplayer, hosting,
            allow != null && allow.Value, hostAllows);
        internal static bool SeeThrough => seeThrough == null || Read(seeThrough);

        // The value that counts for a switch of ours.
        internal static bool Read(ConfigEntry<bool> entry)
        {
            if (entry == null) return !Vanilla;
            bool? theirs = ids.TryGetValue(entry, out var id) && host.TryGetValue(id, out var v) ? v : (bool?)null;
            return ModeRules.Effective(Own(entry), Vanilla, theirs);
        }

        // What this player chose: the entry itself, or for an automatic defence what "Automatic defences" makes of it.
        static bool Own(ConfigEntry<bool> entry) => ModeRules.Own(entry.Value, automation.Contains(entry), Automatic);

        /// <summary>The one switch over the automatic defences.</summary>
        internal static AutoLevel Automatic
        {
            get => automatic?.Value ?? AutoLevel.Custom;
            set { if (automatic != null) automatic.Value = value; }
        }

        /// <summary>Joined to a host whose choices count for everyone.</summary>
        internal static bool HostSets => host.Count > 0;

        /// <summary>A switch for something ARGUS does by itself: "Automatic defences" is over it, and the host's choice applies.</summary>
        internal static ConfigEntry<bool> Automation(ConfigEntry<bool> entry, string id)
        {
            if (entry != null && automation.Add(entry))
                entry.SettingChanged += (s, e) => { if (ModeRules.StepsAside(Automatic, entry.Value)) Automatic = AutoLevel.Custom; };
            return Shared(entry, id);
        }

        // Joined to somebody else's game (any kind of server).
        static bool Joined => GameManager.gameState == GameState.Multiplayer && !(NetworkManagerNuclearOption.i != null && NetworkManagerNuclearOption.i.Server.Active);

        // The value of a switch that only the server's game acts on.
        internal static bool ReadServerSide(ConfigEntry<bool> entry)
            => ModeRules.ServerSide(Own(entry), Vanilla, ids.TryGetValue(entry, out var id) && host.TryGetValue(id, out var v) ? v : (bool?)null, Joined);

        // A switch the host's choice applies to for everyone.
        internal static ConfigEntry<bool> Shared(ConfigEntry<bool> entry, string id)
        {
            if (entry == null) return null;
            ids[entry] = id;
            entry.SettingChanged += (s, e) => Raise();
            return entry;
        }

        internal static void Bind(ConfigFile config)
        {
            vanilla = config.Bind(Quick, "I like Nuclear Option", false,
                "Flies the Huntsman as close to a stock aircraft as possible: no ARGUS or TALOS, no automation, no see-through visor, the game's own screens and HUD. The jet and its weapons are unchanged. Your other settings are kept and return when you untick this.");
            automatic = config.Bind(Quick, "Automatic defences", AutoLevel.All,
                "Belly laser, towed decoy, flares and jammer, and the DIRCM turrets. All: ARGUS works all four for you. Off: none of them, you press everything. Custom: each as its own switch below says; switching one of them off picks this for you. Online they only work if the host allows automation.");
            share = config.Bind(Host, "Everyone uses my settings", true,
                "When you host: players who joined use your choices for the big gameplay switches (ARGUS and TALOS, automation, combat aids). Keys, sounds and picture settings stay their own. Does nothing when you are not the host.");
            allow = config.Bind(Host, "Allow automation in multiplayer", false,
                "When you host: lets ARGUS automation run online for every player with the mod (auto flares and jammer, automatic Hades, DIRCM and the towed decoy). Meant for PvE with friends. Off: no automation online.");
            seeThrough = Shared(config.Bind(ArgusOptions.Visor, "See-through visor", true,
                "The ARGUS see-through view (the DAS key). Off: the key does nothing."), "das");
            vanilla.SettingChanged += (s, e) => Raise();
            automatic.SettingChanged += (s, e) => Raise();
            share.SettingChanged += (s, e) => written = null;
            allow.SettingChanged += (s, e) => { written = null; Raise(); };
            try
            {
                hosted = AccessTools.FieldRefAccess<SteamLobby, HostedLobbyInstance>("_hostedLobby");
            }
            catch (Exception)
            {
                hosted = null;
            }
            try
            {
                joined = AccessTools.FieldRefAccess<SteamLobby, LobbyInstance>("_joinedLobby");
                read = AccessTools.MethodDelegate<Func<LobbyInstance, string, string>>(AccessTools.Method(typeof(LobbyInstance), "GetData"));
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning("Host settings cannot be read on this game version: " + e.Message);
            }
            var go = new GameObject("NukeOps_Modes") { hideFlags = HideFlags.HideAndDontSave };
            DontDestroyOnLoad(go);
            go.AddComponent<Modes>();
        }

        static void Raise()
        {
            try { Changed?.Invoke(); }
            catch (Exception e) { Plugin.Log.LogWarning("Settings change: " + e); }
        }

        void Update()
        {
            if (Time.unscaledTime < next) return;
            next = Time.unscaledTime + Every;
            try
            {
                Sync();
                if (Joined != wasJoined) { wasJoined = !wasJoined; Raise(); }
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning("Host settings sync disabled: " + e);
                Forget();
                enabled = false;
            }
        }

        static void Forget()
        {
            hosting = false;
            written = null;
            if (applied.Length == 0) return;
            applied = "";
            host.Clear();
            hostAllows = false;
            Raise();
        }

        void Sync()
        {
            multiplayer = GameManager.gameState == GameState.Multiplayer;
            var lobby = SteamLobby.instance;
            if (!multiplayer || lobby == null) { Forget(); return; }
            var net = NetworkManagerNuclearOption.i;
            hosting = net != null && net.Server.Active;
            if (hosting)
            {
                if (applied.Length > 0) { applied = ""; host.Clear(); hostAllows = false; Raise(); }
                var own = hosted != null ? hosted(lobby) : default;
                if (!own.IsValid) return;
                var values = new List<KeyValuePair<string, bool>>();
                foreach (var kv in ids) values.Add(new KeyValuePair<string, bool>(kv.Value, ModeRules.Effective(Own(kv.Key), Vanilla, null)));
                values.Sort((a, b) => string.CompareOrdinal(a.Key, b.Key));
                string text = ModeRules.Pack(allow.Value, share.Value, values);
                if (text == written) return;
                own.SetData(LobbyKey, text);
                written = text;
                Plugin.Log.LogInfo("Host settings shared: " + text);
                return;
            }
            var their = joined != null ? joined(lobby) : null;
            if (their == null || read == null) { Forget(); return; }
            if (Time.unscaledTime >= refresh && !their.DedicatedServer)
            {
                refresh = Time.unscaledTime + Refresh;
                SteamMatchmaking.RequestLobbyData(their.LobbyId);
            }
            string got = their.DedicatedServer ? "" : read(their, LobbyKey) ?? "";
            if (got == applied) return;
            applied = got;
            if (!ModeRules.Parse(got, host, out hostAllows)) { host.Clear(); hostAllows = false; }
            Plugin.Log.LogInfo("Host settings received: " + (got.Length == 0 ? "none" : got));
            Raise();
        }
    }
}
