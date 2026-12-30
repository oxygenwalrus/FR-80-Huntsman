using System.Collections.Generic;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;

namespace NukeOps.NX
{
    internal sealed class HuntsmanDircm
    {
        static ConfigEntry<bool> enabled;
        static readonly System.Reflection.FieldInfo source = AccessTools.Field(typeof(IRSeeker), "IRTarget");
        static readonly System.Reflection.FieldInfo resistance = AccessTools.Field(typeof(IRSeeker), "flareRejectionCurrent");
        static readonly System.Reflection.MethodInfo lose = AccessTools.Method(typeof(IRSeeker), "LoseLock", System.Type.EmptyTypes);
        static readonly System.Reflection.FieldInfo drift = AccessTools.Field(typeof(IRSeeker), "driftError");
        const float ThrowM = 150f;      // how far off a broken missile's aim is thrown
        readonly Transform[] heads = new Transform[3];
        readonly Dictionary<int, DircmTrack> tracks = new Dictionary<int, DircmTrack>();
        readonly DircmCharge[] charge = new DircmCharge[3];
        readonly List<int> stale = new List<int>();
        Aircraft owner;
        bool failed;
        int retries;
        float retryAt;

        internal static void Bind(ConfigFile config)
        {
            enabled = Modes.Automation(config.Bind(ArgusOptions.Main, "Automatic DIRCM", true,
                "IR lock disruption using the dorsal and ventral heads while ARGUS is active. Independent of auto flares. Online only if the host allows automation; the host runs it for players who joined."), "dircm");
            if (source == null || resistance == null || lose == null)
                Plugin.Log.LogWarning("DIRCM unavailable: IR seeker API changed");
            else if (drift == null || drift.FieldType != typeof(Vector3))
                Plugin.Log.LogWarning("DIRCM breaks locks but cannot throw the aim off: IR seeker API changed");
        }

        /// <summary>The turrets that can take a missile now: working, and with a shot left.</summary>
        internal byte Ready(Aircraft ac)
        {
            byte mask = Able(ac);
            for (int i=0; i<charge.Length; i++)
                if (!charge[i].Ready(Time.time)) mask &= (byte)~(1 << i);
            return mask;
        }

        /// <summary>The turrets that are there and have power, recovering or not.</summary>
        internal byte Able(Aircraft ac)
        {
            if (failed || !On || !ac || ac.disabled || !Look(ac)) return 0;
            var supply = ac.GetPowerSupply();
            if (supply == null || supply.GetCharge() < .10f || supply.GetPowerAvailable() < .75f) return 0;
            byte mask = 0;
            for (int i=0; i<heads.Length; i++)
                if (heads[i] && heads[i].gameObject.activeInHierarchy && heads[i].IsChildOf(ac.transform))
                    mask |= (byte)(1 << i);
            return mask;
        }

        /// <summary>Finds this aircraft's turret heads; false when the turrets cannot work here (also read with the switch off, so
        /// the status line can say so).</summary>
        internal bool Look(Aircraft ac)
        {
            if (failed || !ac || source == null || resistance == null || lose == null) return false;
            if (owner != ac || (retries>0 && (!heads[0] || !heads[1] || !heads[2]) && Time.time>=retryAt))
            {
                if(owner!=ac) { retries=3; System.Array.Clear(charge,0,charge.Length); }
                else --retries;
                retryAt=Time.time+1f;
                owner = ac;
                heads[0] = heads[1] = heads[2] = null;
                tracks.Clear();
                if (BepInEx.Bootstrap.Chainloader.PluginInfos.TryGetValue("nomad.ewarsensors2080", out var mod)
                    && mod.Instance && mod.Instance.GetType().Assembly.GetType("EwarSensors2080.DircmTurretDriver") != null)
                {
                    retries=0;
                    Plugin.Log.LogInfo("DIRCM delegated to Signal Horizon");
                    return false;
                }
                DazzlerSkin.Apply(ac);
                foreach (var part in ac.GetComponentsInChildren<Transform>(true))
                {
                    if (!part) continue;
                    if (part.name == "NX_DIRCM_Dorsal_Head") heads[0] = part;
                    if (part.name == "NX_DIRCM_Belly_L_Head") heads[1] = part;
                    if (part.name == "NX_DIRCM_Belly_R_Head") heads[2] = part;
                }
                if(heads[0] && heads[1] && heads[2])retries=0;
                Plugin.Log.LogInfo($"DIRCM dorsal={heads[0] != null} bellyL={heads[1] != null} bellyR={heads[2] != null}");
            }
            return true;
        }

        // Not GetIRSource(): with several engines it answers with one of them at random, so a turret dropped its missile about every other look.
        static readonly System.Reflection.FieldInfo sources = AccessTools.Field(typeof(Unit), "IRSources");
        bool Ours(IRSource hit) => !hit.flare && (sources?.GetValue(owner) is List<IRSource> own ? own.Contains(hit) : hit == owner.GetIRSource());

        IRSeeker Locked(Missile m)
        {
            if (!m || m.disabled || !m.LocalSim || m.NetworkHQ == null || owner.NetworkHQ == null ||
                m.NetworkHQ == owner.NetworkHQ || m.targetID != owner.persistentID) return null;
            var ir = m.GetComponent<IRSeeker>();
            if (!ir) return null;
            var hit = source.GetValue(ir) as IRSource;
            return hit != null && hit.transform && Ours(hit) ? ir : null;
        }

        /// <summary>A heat missile that has us in its seeker now, so one the turrets can work on once it is in reach.</summary>
        internal bool Sees(Missile m) => owner && Locked(m);

        /// <summary>Missiles whose lock the turrets broke in this look.</summary>
        internal readonly List<int> Broken = new List<int>();

        /// <summary>Starts a look. Fire may run twice in one: for the closing missiles, then for the ones being outrun.</summary>
        internal void Begin() { Broken.Clear(); Firing = false; }

        // For the status line: the switch, and whether the heads are there and have the power to work.
        internal static bool On => enabled != null && Modes.Read(enabled) && ArgusOptions.Enabled && !Modes.MpBlocked;
        internal bool Fitted => !failed && heads[0] && heads[1] && heads[2];
        internal bool Firing { get; private set; }

        internal byte Cover(Missile m, byte available)
        {
            if (available == 0 || !Locked(m)) return 0;
            byte mask = 0;
            for (int i=0; i<heads.Length; ++i)
            {
                if ((available & (1 << i)) == 0) continue;
                var origin = heads[i].position;
                var delta = m.transform.position - origin;
                if (DircmTrack.Covers(i, Vector3.Dot(owner.transform.up, delta.normalized), delta.magnitude)
                    && !Physics.Linecast(origin, m.transform.position, PhysicsLayers.StaticsMask, QueryTriggerInteraction.Ignore))
                    mask |= (byte)(1 << i);
            }
            return mask;
        }

        /// <summary>Bit of the turret that is on this missile now; 0 none.</summary>
        internal byte Had(Missile m, float now) =>
            m && tracks.TryGetValue(m.GetInstanceID(), out var t) && now - t.AimedAt <= DircmTrack.HeldS ? t.Head : (byte)0;

        // A blind missile flies on to where it last saw the jet, and a jet flying straight can still be there when it arrives. So the
        // glare also throws its aim off, across its path and to the belly side: a pull takes the jet the other way.
        void ThrowOff(IRSeeker ir, Missile m)
        {
            if (drift == null || drift.FieldType != typeof(Vector3)) return;
            var path = m.transform.forward * m.speed - (owner.rb ? owner.rb.velocity : Vector3.zero);
            var side = Vector3.ProjectOnPlane(-owner.transform.up, path);
            if (side.sqrMagnitude < .01f) side = Vector3.ProjectOnPlane(-owner.transform.forward, path);
            drift.SetValue(ir, side.normalized * ThrowM);
        }

        internal int Fire(float now, Missile[] missiles, Call[] calls, int count)
        {
            int active = 0;
            try
            {
                for (int j=0; j<count; ++j)
                {
                    int i = calls[j].Turret;
                    if (i < 0 || (calls[j].Do & Act.Dircm) == 0) continue;
                    var m = missiles[j];
                    var ir = Locked(m);
                    var supply = owner.GetPowerSupply();
                    if (!ir || supply == null || supply.GetCharge() < .1f) continue;
                    var mount=owner.GetComponent<DazzlerMotion>();
                    if (!mount) continue;
                    int id = m.GetInstanceID();
                    tracks.TryGetValue(id, out var track);
                    track.Head = (byte)(1 << i);
                    track.AimedAt = now;
                    bool broken = false;
                    if (mount.Aim(i,m) && supply.DrawPower(4f) >= 3f)
                    {
                        active |= 1 << i;
                        broken = track.Illuminate(now, Vector3.Distance(heads[i].position, m.transform.position),
                            (float)resistance.GetValue(ir));
                    }
                    tracks[id] = track;
                    if (!broken) continue;
                    charge[i].Spend(Time.time);
                    // The first two operations are the game's own terrain occlusion path.
                    lose.Invoke(ir, null);
                    source.SetValue(ir, null);
                    ThrowOff(ir, m);
                    tracks.Remove(id);
                    Broken.Add(id);
                    Plugin.Log.LogInfo($"DIRCM BREAK head={i} missile={m.GetInstanceID()}");
                }
            }
            catch (System.Exception ex)
            {
                failed = true;
                Plugin.Log.LogWarning("DIRCM disabled: " + ex);
            }
            stale.Clear();
            foreach (var kv in tracks) if (now - kv.Value.AimedAt > DircmTrack.FadeS) stale.Add(kv.Key);
            foreach (int id in stale) tracks.Remove(id);
            Firing |= active != 0;
            return active;
        }
    }
}
