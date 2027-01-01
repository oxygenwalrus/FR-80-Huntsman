using System.Collections.Generic;
using UnityEngine;

namespace NukeOps.NX
{
    // The game simulates every missile on the host, so a joined player's DIRCM and towed decoy can only act there.
    // "Served": on the host, an aircraft flown by another player. DIRCM for it runs here (the host's switch and ARGUS setting apply);
    // the decoy's driver serves it too (EchoDecoy.cs), deployed by the joiner's own countermeasure press.
    internal sealed class HostDefence : MonoBehaviour
    {
        const float Every = .1f, Find = 2f;
        readonly Dictionary<Aircraft, HuntsmanDircm> served = new Dictionary<Aircraft, HuntsmanDircm>();
        readonly List<Aircraft> gone = new List<Aircraft>();
        readonly List<(float Range, Missile M, byte Cover, byte Had)> seen = new List<(float, Missile, byte, byte)>();
        readonly Missile[] shot = new Missile[3];
        readonly Call[] calls = new Call[3];
        float next, find;
        bool failed;

        internal static bool Served(Aircraft ac) => ac && GameManager.gameState == GameState.Multiplayer
            && ac.IsServer && !ac.LocalSim && ac.Player != null;

        internal static void Start()
        {
            var go = new GameObject("NukeOps_HostDefence") { hideFlags = HideFlags.HideAndDontSave };
            DontDestroyOnLoad(go);
            go.AddComponent<HostDefence>();
        }

        void Update()
        {
            float now = Time.time;
            if (failed || now < next) return;
            next = now + Every;
            try { Run(now); }
            catch (System.Exception e)
            {
                failed = true;
                Plugin.Log.LogWarning("DIRCM for joined players disabled: " + e);
            }
        }

        void Run(float now)
        {
            if (GameManager.gameState != GameState.Multiplayer || Modes.MpBlocked) { served.Clear(); return; }
            if (Time.unscaledTime >= find)
            {
                find = Time.unscaledTime + Find;
                gone.Clear();
                foreach (var kv in served) if (!Served(kv.Key) || kv.Key.disabled) gone.Add(kv.Key);
                foreach (var ac in gone) served.Remove(ac);
                var units = UnitRegistry.allUnits;
                for (int i = 0; units != null && i < units.Count; i++)
                    if (units[i] is Aircraft ac && NxOwn.Is(ac) && Served(ac) && !ac.disabled && !served.ContainsKey(ac)) served.Add(ac, new HuntsmanDircm());
            }
            if (served.Count == 0) return;
            var missiles = LiveMissiles.All();
            foreach (var kv in served)
            {
                var ac = kv.Key;
                if (!ac || ac.disabled) continue;
                var dircm = kv.Value;
                byte free = dircm.Ready(ac);
                if (free == 0) continue;
                seen.Clear();
                byte held = 0;
                foreach (var m in missiles)
                {
                    byte cover = dircm.Cover(m, free);
                    if (cover == 0) continue;
                    byte had = (byte)(dircm.Had(m, now) & cover);
                    held |= had;
                    seen.Add(((m.transform.position - ac.transform.position).sqrMagnitude, m, cover, had));
                }
                seen.Sort((x, y) => x.Range.CompareTo(y.Range));         // nearest first
                int count = 0;
                foreach (var s in seen)
                {
                    int head = DircmTrack.Pick(free, s.Cover, s.Had, held);
                    if (head < 0) continue;
                    shot[count] = s.M;
                    calls[count++] = new Call { Turret = head, Do = Act.Dircm };
                    free &= (byte)~(1 << head);
                }
                dircm.Fire(now, shot, calls, count);
            }
        }
    }

    // Every missile in flight, shared by the host's DIRCM and decoy work and read from the game's own unit list. A search through every
    // object of the scene, which each of them did up to ten times a second, now only checks that list now and then.
    internal static class LiveMissiles
    {
        const float Every = .1f, Check = 5f, Seldom = 80f;
        static float gap = Check;
        static readonly List<Missile> list = new List<Missile>();
        static float at = -1f, checkAt;
        static bool search;

        // Read it, do not keep it: the next call may refill it.
        internal static List<Missile> All()
        {
            float now = Time.unscaledTime;
            if (now >= at && now < at + Every) return list;
            at = now;
            list.Clear();
            if (!search)
            {
                var units = UnitRegistry.allUnits;
                for (int i = 0; units != null && i < units.Count; i++)
                    if (units[i] is Missile m && m) list.Add(m);
                if (now < checkAt) return list;
                checkAt = now + gap;
                gap = Mathf.Min(gap * 2f, Seldom);
                foreach (var m in Object.FindObjectsOfType<Missile>())
                {
                    if (m.disabled || m.timeSinceSpawn < 1f) continue;
                    if (list.Contains(m)) { checkAt = float.PositiveInfinity; continue; }      // it is kept there: no need to ask again
                    search = true;      // a game version that keeps missiles out of the unit list: search as before
                    Plugin.Log.LogInfo("Missiles are not in the unit list on this game version; searching the scene instead");
                    break;
                }
                if (!search) return list;
                list.Clear();
            }
            list.AddRange(Object.FindObjectsOfType<Missile>());
            return list;
        }
    }
}
