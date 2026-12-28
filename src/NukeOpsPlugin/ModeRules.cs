using System.Collections.Generic;
using System.Text;

namespace NukeOps.NX
{
    // The rules behind the quick switches and the host's multiplayer settings (player requests, 2026-12-20). Pure: tested offline.
    public enum AutoLevel { Off, Custom, All }

    public static class ModeRules
    {
        public const string Version = "1";
        const string Automation = "mp";

        // "I like Nuclear Option" always wins on this machine; then the host's value while joined to a sharing host; then our own.
        public static bool Effective(bool own, bool vanilla, bool? host) => !vanilla && (host ?? own);

        // The one switch over the four automatic defences: all off, each as its own switch says, or all on.
        public static bool Own(bool own, bool automation, AutoLevel level) => !automation || level == AutoLevel.Custom ? own : level == AutoLevel.All;
        // Changing one defence's own switch against All or Off means the pilot wants their own mix: the one switch then steps aside.
        public static bool StepsAside(AutoLevel level, bool own) => level != AutoLevel.Custom && own != (level == AutoLevel.All);
        public static AutoLevel Next(AutoLevel level) => level == AutoLevel.Custom ? AutoLevel.All : level == AutoLevel.All ? AutoLevel.Off : AutoLevel.Custom;
        public static string Word(AutoLevel level) => level == AutoLevel.All ? "ALL ON" : level == AutoLevel.Off ? "ALL OFF" : "MY SWITCHES";

        // Automatic countermeasures in a multiplayer session need the host's permission (never the joiner's own choice).
        public static bool MpBlocked(bool multiplayer, bool hosting, bool ownAllow, bool hostAllows)
            => multiplayer && !(hosting ? ownAllow : hostAllows);

        // A switch only the server's game acts on (what a weapon does): joined to a host who shares nothing, the standard is shown, not the joiner's own choice.
        public static bool ServerSide(bool own, bool vanilla, bool? host, bool joined) => Effective(own, vanilla, host ?? (joined ? false : (bool?)null));

        public static string Pack(bool allowAutomation, bool share, IEnumerable<KeyValuePair<string, bool>> values)
        {
            var s = new StringBuilder(Version).Append(';').Append(Automation).Append('=').Append(allowAutomation ? '1' : '0');
            if (share) foreach (var v in values) s.Append(';').Append(v.Key).Append('=').Append(v.Value ? '1' : '0');
            return s.ToString();
        }

        // False (and nothing allowed) for an empty, foreign or other-version string.
        public static bool Parse(string text, IDictionary<string, bool> values, out bool allowAutomation)
        {
            values.Clear();
            allowAutomation = false;
            if (string.IsNullOrEmpty(text)) return false;
            var parts = text.Split(';');
            if (parts[0] != Version) return false;
            for (int i = 1; i < parts.Length; i++)
            {
                int eq = parts[i].IndexOf('=');
                if (eq <= 0) continue;
                string key = parts[i].Substring(0, eq);
                bool on = parts[i].Substring(eq + 1) == "1";
                if (key == Automation) allowAutomation = on; else values[key] = on;
            }
            return true;
        }
    }
}
