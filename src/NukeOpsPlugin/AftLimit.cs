using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Reflection;
using System.Runtime.CompilerServices;
using HarmonyLib;
using NuclearOption.SavedMission;
using TMPro;
using UnityEngine;

namespace NukeOps.NX
{
    // Aft-CG limit as a budget (Huntsmen, DEC-0236 merged loadout menu: "drop the heavy bays idea and have larger lists, we still need to keep the restrictions").
    // Why: the flight sim shows the Huntsmen departs when the pitch margin (neutral point minus CG, full fuel) is under about 0.37 m with the heavy loads aft. The game can only say "this hardpoint
    // set is blocked while that SET carries anything" (HardpointSet.BlockedByOtherHardpoint, decompiled Assembly-CSharp), so a menu of big lists cannot carry the limit as set preclusions: it
    // needs "this OPTION is not offered while those options are loaded". The margin is linear in the store moments, so the limit is a budget (tools/nxs/aft_limit.py, budget form):
    // every (set, option) has two costs in 1/scale kg m (full: every store; aft: only the stores behind the clean CG, what is left after the forward stores are dropped) and a loadout is legal when
    // both sums stay within the budget. Costs are rounded up and the budget down offline, so this rule never admits a loadout the exact margin refuses (checker R8 proves it over every loadout).
    // What it changes in the game:
    //   1. WeaponSelector.SetInteractable (postfix; the game calls it for every selector after each choice, LoadoutSelector.UpdateWeapons): the dropdown of this set lists only the options that keep the
    //      loadout inside the budget (the empty entry and the current choice always stay). Nothing else of the selector is touched; a set the game has greyed (blocked) is left alone.
    //   2. WeaponChecker.VetLoadout (postfix; the server vets every spawn request, Spawner): while the requested loadout is over the budget the costliest option is cleared, so a hand-edited or
    //      stale request cannot spawn an over-budget aircraft. Missions and AI loadouts that never pass through the menu are not vetted by the game either and are not changed here.
    // Data: the builder writes one empty child of the aircraft root AFTLIM.b<budget ticks> and one AFTOPT.<set index>.<mount jsonKey>.f<full ticks>.a<aft ticks> per option
    // (NukeOpsLoadoutWiring.ApplyAftLimit, from the `aftLimit` block of Data/nx_hardpoint_sets_<airframe>.json). No marker = no rule: NX and every vanilla aircraft pay one dictionary lookup.
    // Fail open: a missing game member switches the rule off at load with one log line; an exception inside a patch logs once and switches it off (the game's own menu then applies).
    static class AftLimit
    {
        internal static bool Broken;

        internal sealed class Cfg
        {
            public int Budget;
            public readonly Dictionary<string, int[]> Cost = new Dictionary<string, int[]>();      // "<set>/<jsonKey>" -> { full, aft }
        }

        static readonly Dictionary<int, Cfg> Cache = new Dictionary<int, Cfg>();                    // root transform instance id -> config (null = no markers)
        static readonly FieldInfo JsonKey = AccessTools.Field(typeof(WeaponMount), "jsonKey");
        static readonly FieldInfo SelAircraft = AccessTools.Field(typeof(WeaponSelector), "aircraft");
        static readonly FieldInfo SelSet = AccessTools.Field(typeof(WeaponSelector), "hardpointSet");
        static readonly FieldInfo SelDropdown = AccessTools.Field(typeof(WeaponSelector), "dropdown");
        static readonly FieldInfo SelOptions = AccessTools.Field(typeof(WeaponSelector), "dropdownOptions");
        static readonly ConditionalWeakTable<WeaponSelector, List<object>> Master = new ConditionalWeakTable<WeaponSelector, List<object>>();
        static bool loggedVet;

        internal static Cfg For(Transform root)
        {
            if (root == null || !NxOwn.Is(root)) return null;                           // this DLL's aircraft only: nothing is cached or logged for any other, and a second DLL does not filter the menu again
            int id = root.GetInstanceID();
            if (Cache.TryGetValue(id, out var c)) return c;
            c = null;
            for (int i = 0; i < root.childCount; i++)
            {
                var n = root.GetChild(i).name;
                if (n.StartsWith("AFTLIM.b", StringComparison.Ordinal))
                {
                    if (c == null) c = new Cfg();
                    if (int.TryParse(n.Substring(8), NumberStyles.Integer, CultureInfo.InvariantCulture, out int b)) c.Budget = b;
                }
            }
            if (c != null)
                for (int i = 0; i < root.childCount; i++)
                {
                    var n = root.GetChild(i).name;
                    if (!n.StartsWith("AFTOPT.", StringComparison.Ordinal)) continue;
                    var p = n.Split('.');                                   // AFTOPT, <set>, <key>, f<full>, a<aft>
                    if (p.Length != 5 || !int.TryParse(p[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out int set)) continue;
                    if (!int.TryParse(p[3].Substring(1), NumberStyles.Integer, CultureInfo.InvariantCulture, out int f) || !int.TryParse(p[4].Substring(1), NumberStyles.Integer, CultureInfo.InvariantCulture, out int a)) continue;
                    c.Cost[set + "/" + p[2]] = new[] { f, a };
                }
            Cache[id] = c;
            if (c != null) Plugin.Log.LogInfo($"Aft-CG limit on {root.name}: budget {c.Budget / 10f:F1} kg m, {c.Cost.Count} option costs");
            return c;
        }

        static string KeyOf(WeaponMount m) => m == null ? null : (string)JsonKey.GetValue(m);

        // sums of the loadout's option costs (full, aft); `set` / `mount` replace that set's entry (the candidate), set < 0 = none
        internal static void Sums(Cfg c, IList<WeaponMount> weapons, int nSets, int set, WeaponMount mount, out long full, out long aft)
        {
            full = aft = 0;
            for (int i = 0; i < nSets; i++)
            {
                var m = i == set ? mount : (weapons != null && i < weapons.Count ? weapons[i] : null);
                var k = KeyOf(m);
                if (k != null && c.Cost.TryGetValue(i + "/" + k, out var t)) { full += t[0]; aft += t[1]; }
            }
        }

        internal static bool Legal(Cfg c, IList<WeaponMount> weapons, int nSets, int set, WeaponMount mount)
        {
            Sums(c, weapons, nSets, set, mount, out long f, out long a);
            return f <= c.Budget && a <= c.Budget;
        }

        // ---------------------------------------------------------------- the loadout menu
        internal static void RefreshSelector(WeaponSelector sel, Loadout loadout)
        {
            var aircraft = SelAircraft.GetValue(sel) as Aircraft;
            var set = SelSet.GetValue(sel) as HardpointSet;
            var dd = SelDropdown.GetValue(sel) as TMP_Dropdown;
            var list = SelOptions.GetValue(sel) as IList;
            if (aircraft == null || set == null || dd == null || list == null || loadout == null || aircraft.weaponManager == null) return;
            var cfg = For(aircraft.transform);
            if (cfg == null) return;
            var sets = aircraft.weaponManager.hardpointSets;
            int idx = Array.IndexOf(sets, set);
            if (idx < 0) return;
            if (!dd.interactable) return;                                   // the game greyed this set (a set that excludes it is loaded): nothing to offer
            if (!Master.TryGetValue(sel, out var master))
            {
                master = new List<object>();
                foreach (var o in list) master.Add(o);                      // the full list the game built (empty entry, every weapon option)
                Master.Add(sel, master);
            }
            var weapons = loadout.mounts.ConvertAll(entry => entry.WeaponMount);
            int cur = dd.value;
            var curMount = cur >= 0 && cur < list.Count ? MountOf(list[cur]) : null;
            bool curEmpty = cur >= 0 && cur < list.Count && KindOf(list[cur]) == "Empty";
            var keep = new List<object>();
            foreach (var o in master)
            {
                var kind = KindOf(o);
                if (kind == "Weapon")
                {
                    var m = MountOf(o);
                    if (m != curMount && !Legal(cfg, weapons, sets.Length, idx, m)) continue;
                }
                else if (kind == "DifferentValues") continue;
                keep.Add(o);
            }
            bool same = keep.Count == list.Count;
            for (int i = 0; same && i < keep.Count; i++) if (!ReferenceEquals(keep[i], list[i]) && !keep[i].Equals(list[i])) same = false;
            if (same) return;
            int newIdx = 0;
            for (int i = 0; i < keep.Count; i++)
                if (curEmpty ? KindOf(keep[i]) == "Empty" : (KindOf(keep[i]) == "Weapon" && MountOf(keep[i]) == curMount)) { newIdx = i; break; }
            list.Clear();
            dd.options.Clear();
            foreach (var o in keep)
            {
                list.Add(o);
                var kind = KindOf(o);
                dd.options.Add(new TMP_Dropdown.OptionData(kind == "Weapon" ? MountOf(o).mountName : "Empty"));
            }
            dd.SetValueWithoutNotify(newIdx);
            dd.RefreshShownValue();
        }

        // an entry of the selector's private (OptionType type, WeaponMount mount) list
        static string KindOf(object tuple) => tuple.GetType().GetField("Item1").GetValue(tuple).ToString();
        static WeaponMount MountOf(object tuple) => tuple.GetType().GetField("Item2").GetValue(tuple) as WeaponMount;

        // ---------------------------------------------------------------- the server's vetting
        internal static void Vet(AircraftDefinition definition, Loadout requested)
        {
            var prefab = definition != null ? definition.unitPrefab : null;
            if (prefab == null || requested == null) return;
            var cfg = For(prefab.transform);
            if (cfg == null) return;
            var weapons = requested.mounts.ConvertAll(entry => entry.WeaponMount);
            int n = weapons.Count;
            for (int guard = 0; guard < 32; guard++)
            {
                Sums(cfg, weapons, n, -1, null, out long f, out long a);
                if (f <= cfg.Budget && a <= cfg.Budget) return;
                int worst = -1; long worstCost = long.MinValue;
                for (int i = 0; i < n; i++)
                {
                    var k = KeyOf(weapons[i]);
                    if (k == null || !cfg.Cost.TryGetValue(i + "/" + k, out var t)) continue;
                    long c = Math.Max(t[0], t[1]);
                    if (c > worstCost) { worstCost = c; worst = i; }
                }
                if (worst < 0) return;
                requested.mounts[worst] = Loadout.Mount.Empty;
                weapons[worst] = null;
                if (!loggedVet) { loggedVet = true; Plugin.Log.LogWarning($"Aft-CG limit: a requested {definition.name} loadout was over the budget; the costliest option was cleared"); }
            }
        }

        internal static void Fail(string where, Exception e)
        {
            if (Broken) return;
            Broken = true;
            Plugin.Log.LogError($"Aft-CG limit: {where} failed ({e.GetType().Name}: {e.Message}); off, the game's own loadout menu applies");
        }
    }

    static class AftLimitPatch
    {
        internal static void Apply(Harmony harmony)
        {
            try
            {
                var set = AccessTools.Method(typeof(WeaponSelector), "SetInteractable");
                // by parameter count: compatibility mods add a second, empty VetLoadout for old mods
                var vet = System.Linq.Enumerable.FirstOrDefault(AccessTools.GetDeclaredMethods(typeof(WeaponChecker)), m => m.Name == "VetLoadout" && m.GetParameters().Length == 6);
                if (set == null || vet == null) { Plugin.Log.LogError("Aft-CG limit: WeaponSelector.SetInteractable / WeaponChecker.VetLoadout not found in this game version; off"); AftLimit.Broken = true; return; }
                foreach (var f in new[] { "aircraft", "hardpointSet", "dropdown", "dropdownOptions" })
                    if (AccessTools.Field(typeof(WeaponSelector), f) == null) { Plugin.Log.LogError($"Aft-CG limit: WeaponSelector.{f} not found in this game version; off"); AftLimit.Broken = true; return; }
                if (AccessTools.Field(typeof(WeaponMount), "jsonKey") == null || AccessTools.Field(typeof(AircraftDefinition), "unitPrefab") == null && AccessTools.Property(typeof(AircraftDefinition), "unitPrefab") == null)
                { Plugin.Log.LogError("Aft-CG limit: WeaponMount.jsonKey / AircraftDefinition.unitPrefab not found in this game version; off"); AftLimit.Broken = true; return; }
                harmony.Patch(set, postfix: new HarmonyMethod(typeof(AftLimitPatch), nameof(AfterSetInteractable)));
                harmony.Patch(vet, postfix: new HarmonyMethod(typeof(AftLimitPatch), nameof(AfterVet)));
            }
            catch (Exception e) { AftLimit.Fail("load", e); }
        }

        static void AfterSetInteractable(WeaponSelector __instance, Loadout loadout)
        {
            if (AftLimit.Broken) return;
            try { AftLimit.RefreshSelector(__instance, loadout); }
            catch (Exception e) { AftLimit.Fail("SetInteractable", e); }
        }

        static void AfterVet(AircraftDefinition definition, Loadout requestedLoadout)
        {
            if (AftLimit.Broken) return;
            try { AftLimit.Vet(definition, requestedLoadout); }
            catch (Exception e) { AftLimit.Fail("VetLoadout", e); }
        }
    }
}
