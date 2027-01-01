using System;
using System.Collections.Generic;
using System.Globalization;
using System.Reflection;
using HarmonyLib;
using UnityEngine;

namespace NukeOps.NX
{
    // Bay options of the Huntsman made of ANOTHER mod's stores, built at load (Aryx Weapon Pack; DEC-0261, director 2026-11-14: for the main bays "maximise individual fit"; DEC-0250 for our own weapons).
    // Why a plugin step: the game clones ONE WeaponMount per hardpoint set at ONE pose (HardpointSet.SpawnMounts -> Hardpoint.SpawnMount = Instantiate(mount.prefab, hardpoint.transform)), so an option that
    // carries N single stores at packed positions has to be a mount that holds them. Ours are built in the Unity builder from a stock store (NukeOpsLoadoutWiring.BuildPackMount). The Aryx pack's stores
    // are not in our project, and copying its meshes into our bundle is not allowed; Blueprinter's op OpAddWeaponToHardpoint can only add a mount that already exists. So the option is DATA in our bundle
    // (a PACKST marker per option) and the mount is made here, at load, only when the pack is installed:
    //   1. wait for Blueprinter to be Ready (Harmony postfix on Blueprinter.Api.SetState, the state it sets after every bundle's entries and ops are in), so the pack's mounts are in Encyclopedia.WeaponLookup;
    //   2. per marker: the pack's mount `baseKey` (its own internal rack with the fewest stores) -> its first store child (the Weapon nearest the recorded slot), cloned N times at the packed
    //      positions under a hidden inactive holder (nothing awakes); that root is the new mount's prefab. Their objects, instantiated at run time; nothing of theirs is copied or shipped;
    //   3. the WeaponMount is a copy of the pack's own mount (WeaponInfo, costs, masses, flags all theirs) under OUR key, ammo N, our name; drag and RCS are rescaled to N stores
    //      (WeaponMount.GetDragPerRound = (drag - emptyDrag) / ammo, and every store adds it);
    //   4. it is registered the way Blueprinter registers an entry (Encyclopedia.weaponMounts, WeaponLookup, IndexLookup with LookupIndex: appended after everything Blueprinter added, in marker order, the
    //      same on every machine that has the same pack) and added to the hardpoint set's weaponOptions (what OpAddWeaponToHardpoint does for a mount that exists).
    // Pack absent: no base mount is found, nothing is built, registered or offered; one log line says how many options were left out. The menu, the data and the saved missions of the aircraft are
    // then exactly what they are without this file. A saved mission or loadout that names one of these keys without the pack gets the game's own "unknown weapon" handling (empty set, log error).
    // Server: the dedicated server runs the same step (same plugin, same Blueprinter Ready), so its vetting (WeaponChecker: weaponOptions.Contains) accepts the options; Blueprinter's version string
    // carries every bundle's name and version, so a client without the pack cannot join a server that has it.
    // Data (written by NukeOpsLoadoutWiring.ApplyPackStores from Data/nx_hardpoint_sets_<airframe>.json): a child of the aircraft prefab root  PACKST.<set index>.<our key>.<base jsonKey>  with the children
    //   name:<mount name>                      the menu text
    //   s0   (localPosition)                   where the data measured the base store child (mount frame); the child nearest to it is the source, more than 10 mm off = a log warning
    //   p0 .. p<N-1>  (localPosition)          translation of store k, mount frame, metres, added to the source child's own position
    // No marker = nothing happens (NX, vanilla aircraft, Huntsman builds without such options).
    // Fail open: a missing game member switches the step off at load with one log line; an exception inside it logs once and stops it (options built so far stay; the others are not offered).
    static class PackStores
    {
        internal static bool Broken;
        static bool done;
        static PropertyInfo currentState;
        static GameObject holder;

        sealed class Opt
        {
            public int Set;
            public string Key, BaseKey, Name = "";
            public Vector3 Slot0;
            public readonly SortedDictionary<int, Vector3> Tr = new SortedDictionary<int, Vector3>();
        }

        internal static void Apply(Harmony harmony)
        {
            try
            {
                var api = global::NukeOps.NX.GameTypes.Named("Blueprinter.Api");
                var setState = api != null ? AccessTools.Method(api, "SetState") : null;
                currentState = api != null ? AccessTools.Property(api, "CurrentState") : null;
                if (setState == null || currentState == null)
                { Plugin.Log.LogError("Packed stores: Blueprinter.Api.SetState / CurrentState not found (Blueprinter 2.x expected); off, the bays list our own stores only"); Broken = true; return; }
                if (AccessTools.Field(typeof(WeaponMount), "jsonKey") == null || AccessTools.Field(typeof(Encyclopedia), "weaponMounts") == null || AccessTools.Field(typeof(Encyclopedia), "IndexLookup") == null
                    || AccessTools.Field(typeof(Encyclopedia), "WeaponLookup") == null)
                { Plugin.Log.LogError("Packed stores: WeaponMount.jsonKey / Encyclopedia.weaponMounts / IndexLookup / WeaponLookup not found in this game version; off"); Broken = true; return; }
                harmony.Patch(setState, postfix: new HarmonyMethod(typeof(PackStores), nameof(Register)));
                Register();                                         // Blueprinter already Ready (a late load): run now
            }
            catch (Exception e) { Fail("load", e); }
        }

        // Everything this DLL appends to Encyclopedia.IndexLookup goes through here, in ONE order: the packed stores, then the Kestrel pod, then the Dart II.
        // A position in that list is what the network sends for a unit or a weapon, so a client and a dedicated server must append alike. Two separate
        // triggers did not: whichever ran first depended on startup timing, and a joining player could read NX_DartII's number as a packed weapon mount.
        internal static void Register()
        {
            try
            {
                string state = currentState?.GetValue(null, null)?.ToString();
                if (currentState != null && state != "Ready" && state != "Failed") return;        // nothing is appended while Blueprinter is still adding its own entries
                if (!Broken && !done && state == "Ready")
                {
                    done = true;
                    try { Run(); } catch (Exception e) { Fail("Run", e); }
                }
                GateEventWeapons();
                global::Kestrel.Register();                                                      // always after the packed stores, also when they are off
            }
            catch (Exception e) { Plugin.Log.LogError($"Weapon registration failed ({e.GetType().Name}: {e.Message})"); }
        }

        // The 20 kt Helios-N is event content, but the bundle leaves it open in every mission. Flagged like this the game leaves it out of the loadout menu and the server
        // refuses it unless the mission allows event content (as for Solstice). Set at load, before any mission, on client and server alike.
        static void GateEventWeapons()
        {
            if (Encyclopedia.WeaponLookup != null && Encyclopedia.WeaponLookup.TryGetValue("HW_hypersonic_nuke_x2_combined", out var mount) && mount != null)
                AccessTools.Field(typeof(WeaponMount), "isEventContent").SetValue(mount, true);
        }

        static void Run()
        {
            var enc = Encyclopedia.i;
            if (enc == null || Encyclopedia.WeaponLookup == null || enc.aircraft == null) return;
            foreach (var def in enc.aircraft.ToArray())
            {
                var prefab = def != null ? def.unitPrefab : null;
                if (prefab == null || !NxOwn.Is(prefab.transform)) continue;            // only this DLL's aircraft (a second DLL would find the keys taken and warn)
                var opts = Read(prefab.transform);
                if (opts.Count == 0) continue;
                Build(enc, def, prefab, opts);
                HuntsmanOptions.Install(def);
            }
        }

        static List<Opt> Read(Transform root)
        {
            var list = new List<Opt>();
            for (int i = 0; i < root.childCount; i++)
            {
                var t = root.GetChild(i);
                if (!t.name.StartsWith("PACKST.", StringComparison.Ordinal)) continue;
                if (!PackRules.ParseMarker(t.name, out int set, out string key, out string baseKey)) continue;          // PACKST.<set>.<key>.<base> (PluginRules.cs)
                var o = new Opt { Set = set, Key = key, BaseKey = baseKey };
                for (int k = 0; k < t.childCount; k++)
                {
                    var c = t.GetChild(k);
                    switch (PackRules.ChildKind(c.name, out int idx, out string text))
                    {
                        case 'n': o.Name = text; break;
                        case 's': o.Slot0 = c.localPosition; break;
                        case 'p': o.Tr[idx] = c.localPosition; break;
                    }
                }
                if (o.Tr.Count > 0 && o.Name.Length > 0) list.Add(o);
            }
            return list;
        }

        static void Build(Encyclopedia enc, AircraftDefinition def, GameObject prefab, List<Opt> opts)
        {
            var wm = prefab.GetComponentInChildren<WeaponManager>(true);
            if (wm == null || wm.hardpointSets == null) { Plugin.Log.LogWarning($"Packed stores: {def.name} has no weapon manager / hardpoint sets; {opts.Count} options not offered"); return; }
            var missing = new SortedSet<string>();
            int built = 0, stores = 0;
            foreach (var o in opts)
            {
                if (o.Set < 0 || o.Set >= wm.hardpointSets.Length || wm.hardpointSets[o.Set] == null) { Plugin.Log.LogWarning($"Packed stores: option {o.Key} names set {o.Set} that {def.name} does not have"); continue; }
                if (!Encyclopedia.WeaponLookup.TryGetValue(o.BaseKey, out var baseMount) || baseMount == null || baseMount.prefab == null) { missing.Add(o.BaseKey); continue; }
                if (Encyclopedia.WeaponLookup.ContainsKey(o.Key)) { Plugin.Log.LogWarning($"Packed stores: key {o.Key} already exists in the encyclopedia; skipped"); continue; }
                var mount = BuildMount(o, baseMount);
                if (mount == null) continue;
                enc.weaponMounts.Add(mount);
                Encyclopedia.WeaponLookup[o.Key] = mount;
                ((INetworkDefinition)mount).LookupIndex = enc.IndexLookup.Count;
                enc.IndexLookup.Add(mount);
                var set = wm.hardpointSets[o.Set];
                if (set.weaponOptions == null) set.weaponOptions = new List<WeaponMount>();
                if (!set.weaponOptions.Contains(mount)) set.weaponOptions.Add(mount);
                built++; stores += o.Tr.Count;
            }
            if (missing.Count > 0)
                Plugin.Log.LogInfo($"Packed stores: {opts.Count - built} of {opts.Count} bay options of {def.name} not offered: the pack's own mount{(missing.Count > 1 ? "s" : "")} {string.Join(", ", missing)} not found (the pack is not installed)");
            if (built > 0)
                Plugin.Log.LogInfo($"Packed stores: {built} bay options of {def.name} built from the pack's own stores ({stores} store positions) and added to its hardpoint sets");
        }

        // pose of a transform relative to `root`, by its local transforms (works on a prefab asset as on a scene object)
        static Matrix4x4 RootRel(Transform t, Transform root)
        {
            var m = Matrix4x4.identity;
            while (t != null && t != root) { m = Matrix4x4.TRS(t.localPosition, t.localRotation, t.localScale) * m; t = t.parent; }
            return m;
        }

        static WeaponMount BuildMount(Opt o, WeaponMount baseMount)
        {
            if (holder == null)
            {
                holder = new GameObject("NukeOps_PackStores");
                holder.SetActive(false);                           // everything under it stays asleep: no Awake, no OnEnable
                holder.hideFlags |= HideFlags.HideInHierarchy;
                UnityEngine.Object.DontDestroyOnLoad(holder);
            }
            var tmp = UnityEngine.Object.Instantiate(baseMount.prefab, holder.transform);      // the pack's own mount, asleep: its store child is cloned from this scene object
            try
            {
                var weapons = tmp.GetComponentsInChildren<Weapon>(true);
                Weapon src = null; float best = float.MaxValue;
                foreach (var w in weapons)
                {
                    float d = Vector3.Distance(RootRel(w.transform, tmp.transform).GetColumn(3), o.Slot0);
                    if (d < best) { best = d; src = w; }
                }
                if (src == null) { Plugin.Log.LogWarning($"Packed stores: the pack's mount {o.BaseKey} has no store (Weapon) child; {o.Key} not offered"); return null; }
                if (best > 0.01f) Plugin.Log.LogWarning($"Packed stores: {o.Key}: the pack's store child nearest the recorded slot is {best * 1000f:F0} mm off (pack version changed?); the packed positions may be shifted");
                var rel = RootRel(src.transform, tmp.transform);
                var pos = (Vector3)rel.GetColumn(3);
                var root = new GameObject(o.Key);
                root.transform.SetParent(holder.transform, false);
                int n = 0;
                foreach (var kv in o.Tr)
                {
                    var c = UnityEngine.Object.Instantiate(src.gameObject, root.transform, false);
                    c.name = "store" + (++n);
                    c.transform.localPosition = pos + kv.Value;
                    c.transform.localRotation = rel.rotation;
                    c.transform.localScale = rel.lossyScale;
                }
                var mount = UnityEngine.Object.Instantiate(baseMount);       // every other field (info, costs, masses, flags) is the pack's own
                mount.name = o.Key;
                mount.jsonKey = o.Key;
                mount.mountName = o.Name;
                mount.ammo = o.Tr.Count;
                mount.prefab = root;
                mount.drag = PackRules.Scaled(baseMount.drag, baseMount.emptyDrag, baseMount.ammo, o.Tr.Count);
                mount.RCS = PackRules.Scaled(baseMount.RCS, baseMount.emptyRCS, baseMount.ammo, o.Tr.Count);
                try { mount.Initialize(); }                                  // mass = emptyMass + massPerRound x ammo (it finds no Weapon under the sleeping holder, so name and ammo stay)
                catch (Exception e) { Plugin.Log.LogWarning($"Packed stores: {o.Key}: WeaponMount.Initialize failed ({e.GetType().Name}: {e.Message}); the mount's mass is the pack's"); }
                return mount;
            }
            finally { UnityEngine.Object.Destroy(tmp); }
        }

        internal static void Fail(string where, Exception e)
        {
            if (Broken) return;
            Broken = true;
            Plugin.Log.LogError($"Packed stores: {where} failed ({e.GetType().Name}: {e.Message}); stopped, the options not built yet are not offered");
        }
    }
}
