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
        Missile[] missiles = new Missile[0];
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
                foreach (var ac in FindObjectsOfType<Aircraft>())
                    if (NxOwn.Is(ac) && Served(ac) && !ac.disabled && !served.ContainsKey(ac)) served.Add(ac, new HuntsmanDircm());
            }
            if (served.Count == 0) return;
            missiles = FindObjectsOfType<Missile>();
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
}
