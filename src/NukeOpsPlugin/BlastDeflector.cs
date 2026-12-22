using System;
using HarmonyLib;
using UnityEngine;

namespace NukeOps.NX
{
    // The carriers of Aryx's FS-41 Eclipse mod (Penumbra class, light carrier) raise the jet blast deflector only for an aircraft whose catapult component says so, and for an aircraft it
    // sets up by itself it says so only below 17.5 m of length. The Huntsman is 18.9 m, so its deflector stayed down. Its tail is about 13.7 m behind the nose wheel; the deflectors hinge
    // 19.8 m (Penumbra) and 17.2 m (light carrier) behind it, so it fits. Only the flag is set, on this DLL's aircraft: the rest of Aryx's automatic nose-wheel setup stays.
    // By name, no reference to that mod: without it nothing is patched. (A .catapults rule file would replace the automatic setup.)
    static class BlastDeflector
    {
        internal const string TypeName = "AryxCatapultableAircraft", FlagName = "ShouldDeployBlastDeflectors";

        internal static void Apply(Harmony harmony)
        {
            var awake = AccessTools.Method(typeof(Aircraft), "Awake");
            if (awake == null) { Plugin.Log.LogWarning("Blast deflectors: Aircraft.Awake not found"); return; }
            harmony.Patch(awake, postfix: new HarmonyMethod(typeof(BlastDeflector), nameof(AfterAwake)));
        }

        static void AfterAwake(Aircraft __instance)
        {
            if (__instance != null && NxOwn.Is(__instance)) __instance.gameObject.AddComponent<BlastDeflectorFlag>();
        }
    }

    // Start runs after every mod's Aircraft.Awake patch, so the load order of the two mods does not matter.
    public sealed class BlastDeflectorFlag : MonoBehaviour
    {
        void Start()
        {
            try
            {
                foreach (var c in GetComponentsInChildren<MonoBehaviour>(true))
                {
                    if (c == null || c.GetType().Name != BlastDeflector.TypeName) continue;
                    var flag = c.GetType().GetField(BlastDeflector.FlagName);
                    if (flag == null || flag.FieldType != typeof(bool)) { Plugin.Log.LogWarning("Blast deflectors: " + BlastDeflector.FlagName + " not found on this version of the Aryx carriers"); break; }
                    flag.SetValue(c, true);
                    Plugin.Log.LogInfo("Blast deflectors: raised for " + name + " on the Aryx carriers");
                }
            }
            catch (Exception e) { Plugin.Log.LogError("Blast deflectors failed: " + e); }
            Destroy(this);
        }
    }
}
