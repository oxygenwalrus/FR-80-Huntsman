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
        readonly Transform[] heads = new Transform[3];
        readonly DircmTrack[] tracks = new DircmTrack[3];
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
        }

        internal byte Ready(Aircraft ac)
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
                if(owner!=ac) retries=3;
                else --retries;
                retryAt=Time.time+1f;
                owner = ac;
                heads[0] = heads[1] = heads[2] = null;
                tracks[0] = tracks[1] = tracks[2] = default;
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

        IRSeeker Locked(Missile m)
        {
            if (!m || m.disabled || !m.LocalSim || m.NetworkHQ == null || owner.NetworkHQ == null ||
                m.NetworkHQ == owner.NetworkHQ || m.targetID != owner.persistentID) return null;
            var ir = m.GetComponent<IRSeeker>();
            if (!ir) return null;
            var hit = source.GetValue(ir) as IRSource;
            return hit != null && hit.transform && hit == owner.GetIRSource() ? ir : null;
        }

        /// <summary>A heat missile that has us in its seeker now.</summary>
        internal bool Sees(Missile m) => owner && Locked(m);

        /// <summary>Missiles whose lock the turrets broke in this look (ArgusDefence clears it).</summary>
        internal readonly System.Collections.Generic.List<int> Broken = new System.Collections.Generic.List<int>();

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
                    if(!mount || !mount.Aim(i,m) || supply.DrawPower(4f)<3f) continue;
                    active |= 1 << i;
                    if (!tracks[i].Illuminate(m.GetInstanceID(), now, Vector3.Distance(heads[i].position, m.transform.position),
                        (float)resistance.GetValue(ir))) continue;
                    // Same two operations as the game's terrain occlusion path. Leave inertial guidance intact.
                    lose.Invoke(ir, null);
                    source.SetValue(ir, null);
                    tracks[i] = default;
                    Broken.Add(m.GetInstanceID());
                    Plugin.Log.LogInfo($"DIRCM BREAK head={i} missile={m.GetInstanceID()}");
                }
            }
            catch (System.Exception ex)
            {
                failed = true;
                Plugin.Log.LogWarning("DIRCM disabled: " + ex);
            }
            for (int i=0; i<heads.Length; ++i) if ((active & (1<<i)) == 0) tracks[i] = default;
            Firing = active != 0;
            return active;
        }
    }
}
