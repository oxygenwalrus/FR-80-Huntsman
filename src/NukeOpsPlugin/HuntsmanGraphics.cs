using System;
using System.Collections.Generic;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;
using UnityEngine.Rendering;

namespace NukeOps.NX
{
    // How much the Huntsman costs the graphics card and the processor to draw. One setting, "Graphics load":
    //   Original    = everything drawn all the time, as before this setting existed. Also the way to rule this file out when something looks wrong.
    //   Quality     = the same picture with less work: parts sealed inside the closed jet are not drawn (ClosedJet below), and a part goes once it is shorter than one pixel
    //                 on this player's screen. Nothing that can be seen may be taken away here (director, 2026-12-24: no quality given up).
    //   Performance = for weaker PCs, and it shows a little up close: parts go at about 5 pixels, small parts cast no shadow, smaller cockpit-screen, loading and
    //                 pod pictures, the plain flame from 120 m.
    // The bundle has the whole jet (526 parts, 611 draw calls) up to about 410 m and 30 simple shapes after that, with nothing in between.
    internal static class HuntsmanGraphics
    {
        public enum Load { Original, Quality, Performance }
#if NXF_LIGHT
        // The performance build, which also carries smaller textures. A name of its own: the saved file of the normal build says "Quality" and would win over this default.
        const Load Usual = Load.Performance;
        internal const string Section = "Graphics", Key = "Graphics load (performance build)";
#else
        const Load Usual = Load.Quality;
        internal const string Section = "Graphics", Key = "Graphics load";
#endif
        // A part's longest side, in pixels, at which it is no longer drawn; and a whole weapon's.
        static float Pixels => Light ? 5f : 1f;
        static float WeaponPixels => Light ? 2f : .5f;
        // Picture height those pixels are counted on: the real one (window or screen, whichever is larger), so a 4K player loses nothing either.
        static float Lines => Light ? 1080f : Mathf.Max(1080f, Mathf.Max(Screen.height, Screen.currentResolution.height));

        static ConfigEntry<Load> setting;
        internal static Load Now => setting != null ? setting.Value : Load.Original;
        internal static bool Light => Now == Load.Performance;
        internal static float PlumeRange => Light ? 120f : 250f;

        internal static void Apply(Harmony harmony, ConfigFile config)
        {
            setting = config.Bind(Section, Key, Usual,
                "How much the Huntsman asks of your PC. Quality: the full picture, only parts nobody can see are left out. Performance: for weaker PCs, detail goes sooner with distance and cockpit screens are a little softer. "
                + "Original: everything is always drawn, also what is hidden. Detail by distance changes with your next aircraft, screens and loading pictures with the next start.");
            setting.SettingChanged += (_, e) => Redo();
            harmony.Patch(AccessTools.Method(typeof(Aircraft), "Awake"), postfix: new HarmonyMethod(typeof(HuntsmanGraphics), nameof(AfterAwake)));
        }

        static void AfterAwake(Aircraft __instance)
        {
            try
            {
                if (GameManager.IsHeadless || !NxOwn.Is(__instance)) return;
                Weapons();
                ClosedJet.Attach(__instance);
            }
            catch (Exception e) { Quiet.Note("Graphics: new aircraft", e); }
        }

        static void Redo()
        {
            try
            {
                if (group != null) LevelAirframe();
                foreach (var w in weapons) LevelWeapon(w);
            }
            catch (Exception e) { Quiet.Note("Graphics: setting change", e); }
        }

        // ---- airframe -----------------------------------------------------------------------------------------------------------------------------------

        sealed class Part
        {
            public Renderer Renderer;
            public string Name;
            public float Size;                  // longest side, metres
            public bool Fixed;                  // lamps, flames, cockpit, plates that close a wound: in every level
            public bool Structure, Rack;
            public bool Casts;
        }

        static LODGroup group;
        static LOD[] stock;
        static readonly List<Part> parts = new List<Part>();

        // The prefab, once, before any aircraft is made from it.
        internal static void Airframe(GameObject prefab)
        {
            if (setting == null || GameManager.IsHeadless) return;
            try
            {
                var found = prefab.GetComponent<LODGroup>();
                if (found == null) { Plugin.Log.LogWarning("Graphics: the airframe has no detail levels to extend; left as it is"); return; }
                if (found == group) return;
                var levels = found.GetLODs();
                if (levels.Length == 0 || levels[0].renderers == null) return;
                group = found;
                stock = levels;
                parts.Clear();
                var toRoot = prefab.transform.worldToLocalMatrix;
                foreach (var r in levels[0].renderers)
                {
                    if (r == null) continue;
                    var p = new Part { Renderer = r, Name = r.name, Casts = r.shadowCastingMode == ShadowCastingMode.On };
                    bool known = Box(r, toRoot, out var box);
                    p.Size = known ? Longest(box) : 0f;
                    p.Rack = Rack(p.Name);
                    p.Structure = p.Rack || Structure(p.Name);
                    p.Fixed = !known || !Shown(r, prefab.transform) || Starts(p.Name, "NX_Cockpit_") || p.Name.Contains("Light") || p.Name.Contains("Beacon")
                        || p.Name.EndsWith("_CAP", StringComparison.Ordinal) || p.Name.Contains("_Screen_");
                    parts.Add(p);
                }
                LevelAirframe();
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning("Graphics: airframe detail left as it is: " + e.Message);
                group = null;
            }
        }

        static void LevelAirframe()
        {
            bool on = Now != Load.Original;
            foreach (var p in parts)
            {
                if (p.Renderer == null || !p.Casts) continue;
                // Frames and pipes sit inside the skin, which casts the shadow. Bay walls, racks and small parts only stop on Performance: with the doors open theirs can be seen.
                bool pointless = p.Structure && !p.Rack
                    || Light && (p.Rack || Starts(p.Name, "NX_Bay_") || Starts(p.Name, "NX_GearWell_") || (!p.Fixed && p.Size < .5f));
                p.Renderer.shadowCastingMode = on && pointless ? ShadowCastingMode.Off : ShadowCastingMode.On;
            }
            if (!on) { group.SetLODs(stock); Plugin.Log.LogInfo("Graphics: airframe detail as shipped"); return; }

            // Where each level ends, as the jet's share of the picture height: about 124, 206 and 308 m at a 60 degree view (28, 62 and 132 m on Performance).
            float[] ends = Light ? new[] { .65f, .30f, .14f } : new[] { .15f, .09f, .06f };
            var levels = new List<LOD>(stock.Length + ends.Length);
            var counts = new List<int>();
            for (int i = 0; i <= ends.Length; i++)
            {
                float smallest = i == 0 ? 0f : Pixels * group.size / (Lines * ends[i - 1]);
                var keep = new List<Renderer>(parts.Count);
                foreach (var p in parts)
                {
                    if (p.Renderer == null) continue;
                    // The cockpit furniture as seen from outside is tiny but the heaviest part of the jet (the stick alone 22,800 triangles): first to go on Performance.
                    float least = i > 0 && Light && Starts(p.Name, "NX_ExtCockpit_") ? Mathf.Max(smallest, .3f) : smallest;
                    if (p.Fixed || (p.Size >= least && !(i > 1 && p.Structure))) keep.Add(p.Renderer);
                }
                float end = i < ends.Length ? ends[i] : stock[0].screenRelativeTransitionHeight * (Light ? 1.6f : 1f);
                levels.Add(new LOD(end, keep.ToArray()) { fadeTransitionWidth = stock[0].fadeTransitionWidth });
                counts.Add(keep.Count);
            }
            for (int i = 1; i < stock.Length; i++) { levels.Add(stock[i]); counts.Add(stock[i].renderers?.Length ?? 0); }
            group.SetLODs(levels.ToArray());

            // A part listed in several levels is meant to show in each of them. Read it back, and keep the shipped levels if the game took it differently.
            var back = group.GetLODs();
            bool same = back.Length == levels.Count;
            for (int i = 0; same && i < back.Length; i++) same = (back[i].renderers?.Length ?? 0) == counts[i];
            if (same) Plugin.Log.LogInfo($"Graphics: {Now}, airframe parts per detail level {string.Join(" / ", counts)} (for {Lines:0} lines)");
            else { group.SetLODs(stock); Plugin.Log.LogWarning("Graphics: the game did not take the new airframe detail levels; shipped ones kept"); }
        }

        static bool Structure(string n) => n.Contains("_PSTR") || n.Contains("_CSTR") || n.Contains("_BAYSB") || n.Contains("_TRUNNION") || Starts(n, "NX_Struct_")
            || Starts(n, "NX_AvionicsRack_");
        static bool Rack(string n) => Starts(n, "NX_DoorArm_") || Starts(n, "NX_DoorLip_") || Starts(n, "NX_EjectorRack_") || Starts(n, "NX_LauncherRail_");

        // ---- weapons ------------------------------------------------------------------------------------------------------------------------------------

        // The Huntsman's own weapons come without any detail levels: every fin of every bomb, however far away.
        sealed class Weapon
        {
            public LODGroup Group;
            public Renderer[] All, Big;
            public float Extent, Small, Large;
        }

        static readonly List<Weapon> weapons = new List<Weapon>();
        static bool weaponsDone;

        static void Weapons()
        {
            if (weaponsDone || setting == null || Encyclopedia.WeaponLookup == null) return;
            weaponsDone = true;
            var prefabs = new HashSet<GameObject>();
            foreach (var mount in Encyclopedia.WeaponLookup.Values)
            {
                if (mount == null) continue;
                if (mount.prefab != null) prefabs.Add(mount.prefab);
                if (mount.info != null && mount.info.weaponPrefab != null) prefabs.Add(mount.info.weaponPrefab);
            }
            foreach (var prefab in prefabs)
            {
                if (!Starts(prefab.name, "HW_") || prefab.GetComponent<LODGroup>() != null) continue;
                try
                {
                    var w = Measure(prefab);
                    if (w == null) continue;
                    weapons.Add(w);
                    LevelWeapon(w);
                }
                catch (Exception e) { Quiet.Note("Graphics: weapon " + prefab.name, e); }
            }
            Plugin.Log.LogInfo($"Graphics: detail levels on {weapons.Count} weapon models");
        }

        static Weapon Measure(GameObject prefab)
        {
            var taken = new HashSet<Renderer>();
            foreach (var other in prefab.GetComponentsInChildren<LODGroup>(true))
                foreach (var level in other.GetLODs())
                    if (level.renderers != null) taken.UnionWith(level.renderers);
            var toRoot = prefab.transform.worldToLocalMatrix;
            var found = new List<(Renderer r, float size)>();
            var whole = default(Bounds);
            float large = 0f;
            foreach (var r in prefab.GetComponentsInChildren<MeshRenderer>(true))
            {
                if (taken.Contains(r) || !Shown(r, prefab.transform) || !Box(r, toRoot, out var box)) continue;
                if (found.Count == 0) whole = box; else whole.Encapsulate(box);
                float size = Longest(box);
                found.Add((r, size));
                large = Mathf.Max(large, size);
            }
            if (found.Count < 2 || large <= 0f) return null;
            var w = new Weapon { Extent = Longest(whole), Large = large };
            var all = new List<Renderer>();
            var big = new List<Renderer>();
            foreach (var (r, size) in found)
            {
                all.Add(r);
                if (size >= large * .35f) big.Add(r); else w.Small = Mathf.Max(w.Small, size);
            }
            w.All = all.ToArray();
            w.Big = big.ToArray();
            w.Group = prefab.AddComponent<LODGroup>();
            w.Group.localReferencePoint = whole.center;
            w.Group.size = w.Extent;
            return w;
        }

        static void LevelWeapon(Weapon w)
        {
            if (w.Group == null) return;
            w.Group.enabled = Now != Load.Original;             // switched off, the game draws every part again
            float gone = Mathf.Min(.5f, WeaponPixels * w.Extent / (Lines * w.Large));
            float fins = w.Small > 0f ? Mathf.Min(.9f, Pixels * w.Extent / (Lines * w.Small)) : 0f;
            w.Group.SetLODs(fins > gone * 1.2f ? new[] { new LOD(fins, w.All), new LOD(gone, w.Big) } : new[] { new LOD(gone, w.All) });
        }

        // ---- small helpers -----------------------------------------------------------------------------------------------------------------------------

        static bool Starts(string n, string with) => n.StartsWith(with, StringComparison.Ordinal);
        static float Longest(Bounds b) => Mathf.Max(b.size.x, Mathf.Max(b.size.y, b.size.z));

        // activeInHierarchy says nothing about a prefab that is not in a scene.
        static bool Shown(Renderer r, Transform root)
        {
            if (!r.enabled) return false;
            for (var t = r.transform; t != null; t = t.parent)
            {
                if (t == root) return true;                     // the prefab's own root may be asleep: it is woken when it is used
                if (!t.gameObject.activeSelf) return false;
            }
            return true;
        }

        // The part's box in the root's axes, from the mesh: Renderer.bounds is not kept up to date on a prefab.
        static bool Box(Renderer r, Matrix4x4 toRoot, out Bounds box)
        {
            box = default;
            var mesh = r is SkinnedMeshRenderer skin ? skin.sharedMesh : r.GetComponent<MeshFilter>()?.sharedMesh;
            if (mesh == null || mesh.vertexCount == 0) return false;
            var m = toRoot * r.transform.localToWorldMatrix;
            var b = mesh.bounds;
            box = new Bounds(m.MultiplyPoint3x4(b.center), Vector3.zero);
            for (int i = 0; i < 8; i++)
                box.Encapsulate(m.MultiplyPoint3x4(b.center + Vector3.Scale(b.extents, new Vector3((i & 1) * 2 - 1, (i & 2) - 1, (i >> 1 & 2) - 1))));
            return true;
        }
    }

    // Does not draw what is sealed inside an undamaged, closed jet, and draws it again in the same frame a door moves, the gear comes out or a part is hit:
    //   racks and stores in the bays = while every bay door is shut;
    //   gear and its door hardware   = while the gear is locked up;
    //   frames, pipes, boxes         = while both hold (some can be seen through the open gear wells).
    // The list of frames is measured, not guessed: every part was looked for from 360 directions outside and from the cockpit, with the flaps, slats and fins taken off and
    // again with the laser, decoy and sensor hatches open. A part is only on it if it never showed more than 1 pixel on the clean jet and 10 in those worst cases (34 m away,
    // 1,536 lines): a dark frame behind a panel gap keeps the sky from shining through. A part this list does not know is always drawn.
    [DefaultExecutionOrder(9500)]                                // after the doors have moved
    internal sealed class ClosedJet : MonoBehaviour
    {
        // "NX_" goes in front; # stands for L and for R.
        const string Sealed =
            "AvionicsRack_# Engine_#_CAP Engine_#_PSTR Fuselage_Centre_BAYSB Fuselage_Centre_BAYSB__Engine_# Fuselage_Centre_BAYSB__Engine_Aft_# " +
            "Fuselage_Centre_BAYSB__Wing_Root_# Fuselage_Centre_HANG_PSTR Fuselage_Centre_HANG_PSTRB Fuselage_Centre_TRUNNION Fuselage_Cockpit_BAYSB " +
            "Fuselage_Cockpit_TRUNNION Fuselage_Nose_CAP Fuselage_Tail_PSTRB__Engine_Aft_# Intake_#_PSTRB__Fuselage_Centre " +
            "Intake_#_PSTRB__Fuselage_Cockpit Intake_L_PSTR__Engine_L Intake_L_PSTR__Fuselage_Centre Slat_Inner_R_Mesh_CAP Slat_Mid_L_Mesh_CAP " +
            "Slat_Outer_#_Mesh_CAP Struct_Fill_Accumulator_1_# Struct_Fill_Avionics_A_0_# Struct_Fill_Avionics_A_1_# Struct_Fill_Avionics_A_1_#_TRAY " +
            "Struct_Fill_Avionics_A_2_# Struct_Fill_Avionics_B_0_# Struct_Fill_Avionics_B_1_# Struct_Fill_Avionics_B_1_#_TRAY Struct_Fill_ECS_1 " +
            "Struct_Fill_ECS_1_TRAY Struct_Fill_FuelPump_1_# Struct_Fill_FuelPump_1_#_TRAY Struct_Fill_Gearbox_1_# Struct_Fill_Gearbox_1_#_TRAY " +
            "Struct_Fill_OBOGS_1 Struct_Fill_OBOGS_1_TRAY Struct_Honey_Elevon_OuterUpper_#_Mesh Struct_Honey_Slat_Inner_#_Mesh " +
            "Struct_Honey_Slat_Mid_#_Mesh Struct_Honey_Tiperon_#_Mesh Struct_HydEnd_rear_# Struct_HydPort_front_# Struct_HydPort_rear_# " +
            "Struct_HydPort_rear_out_# Struct_Pipes_Engine_# Struct_Pipes_Engine_#__Fuselage_Centre Struct_Pipes_Engine_#__Intake_# " +
            "Struct_Pipes_Engine_#__Wing_Root_# Struct_Pipes_Engine_Aft_#__Engine_# Struct_Pipes_Engine_Aft_#__Wing_Root_# " +
            "Struct_Pipes_Fuselage_Centre__Engine_# Struct_Pipes_Fuselage_Centre__Fuselage_Tail Struct_Pipes_Intake_# Struct_Pipes_Wing_Root_# " +
            "Struct_Radome Struct_WingAct_Wing_Mid_# Struct_WingAct_Wing_Root_# Struct_WingHyd_Wing_Mid_# Struct_WingHyd_Wing_Root_# Wing_LERX_#_PSTRB " +
            "Wing_Root_#_PSTRB Wing_Root_#_PSTRB__Engine_# Wing_Root_#_PSTRB__Engine_Aft_#";

        const float Settle = 1f;                // a door or leg must have been still this long
        const float FullHealth = 99.5f;

        static HashSet<string> names;
        static AccessTools.FieldRef<BayDoor, float> openAmount;
        static bool told;

        sealed class Lot
        {
            public readonly List<Renderer> Parts = new List<Renderer>();
            public bool Hidden;
            float since = float.MaxValue;

            public void Set(bool closed, float now)
            {
                if (!closed) since = float.MaxValue;
                else if (since == float.MaxValue) since = now;
                bool hide = closed && now - since >= Settle;
                if (hide != Hidden) Put(hide);
            }
            public void Put(bool hide)
            {
                Hidden = hide;
                foreach (var r in Parts) if (r != null) r.forceRenderingOff = hide;
            }
        }

        Aircraft ac;
        BayDoor[] doors;
        Hardpoint[] bays;
        readonly Lot frames = new Lot(), racks = new Lot(), gear = new Lot(), stores = new Lot();
        readonly List<Renderer> scratch = new List<Renderer>();
        int storesSeen, partCount;
        float nextLook;
        bool whole;

        internal static void Attach(Aircraft ac)
        {
            if (ac.GetComponent<ClosedJet>() != null) return;
            if (names == null)
            {
                names = new HashSet<string>(StringComparer.Ordinal);
                foreach (var n in Sealed.Split(' ')) { names.Add("NX_" + n.Replace('#', 'L')); names.Add("NX_" + n.Replace('#', 'R')); }
                openAmount = AccessTools.FieldRefAccess<BayDoor, float>("openAmount");
            }
            var c = ac.gameObject.AddComponent<ClosedJet>();
            c.ac = ac;
            c.doors = ac.GetComponentsInChildren<BayDoor>(true);
            var with = new List<Hardpoint>();
            if (ac.weaponManager != null && ac.weaponManager.hardpointSets != null)
                foreach (var set in ac.weaponManager.hardpointSets)
                    if (set != null && set.hardpoints != null)
                        foreach (var hp in set.hardpoints)
                            if (hp != null && hp.transform != null && hp.bayDoors != null && hp.bayDoors.Length > 0) with.Add(hp);
            c.bays = with.ToArray();
            foreach (var t in NxOwn.Scan(ac))
            {
                string n = t.name;
                if (!n.StartsWith("NX_", StringComparison.Ordinal)) continue;
                Lot lot = names.Contains(n) ? c.frames
                    : n.StartsWith("NX_Gear_", StringComparison.Ordinal) || n.StartsWith("NX_Wheel_", StringComparison.Ordinal)
                        || n.StartsWith("NX_DoorArm_DOOR_", StringComparison.Ordinal) || n.StartsWith("NX_DoorLip_DOOR_", StringComparison.Ordinal) ? c.gear
                    : n.StartsWith("NX_DoorArm_BAY_", StringComparison.Ordinal) || n.StartsWith("NX_DoorLip_BAY_", StringComparison.Ordinal)
                        || n.StartsWith("NX_EjectorRack_", StringComparison.Ordinal) || n.StartsWith("NX_LauncherRail_", StringComparison.Ordinal) ? c.racks : null;
                if (lot == null) continue;
                var r = t.GetComponent<MeshRenderer>();
                if (r != null) lot.Parts.Add(r);
            }
            if (c.doors.Length == 0) { Plugin.Log.LogWarning("Graphics: no bay doors found, so nothing inside the jet is hidden"); Destroy(c); return; }
            if (told) return;
            told = true;
            Plugin.Log.LogInfo($"Graphics: closed up, the jet leaves out {c.frames.Parts.Count} frame, {c.racks.Parts.Count} rack and {c.gear.Parts.Count} gear parts, and the stores of {c.bays.Length} bay positions ({c.doors.Length} doors)");
        }

        void LateUpdate()
        {
            try
            {
                float now = Time.time;
                if (HuntsmanGraphics.Now == HuntsmanGraphics.Load.Original) { ShowAll(); return; }
                if (now >= nextLook)
                {
                    nextLook = now + .1f;
                    whole = Whole();
                    Stores();
                }
                bool shut = whole && Shut();
                bool up = whole && ac.gearState == LandingGear.GearState.LockedRetracted;
                racks.Set(shut, now);
                stores.Set(shut, now);
                gear.Set(up, now);
                frames.Set(shut && up, now);
            }
            catch (Exception e)
            {
                ShowAll();
                enabled = false;
                Quiet.Note("Graphics: closed jet, everything drawn again", e);
            }
        }

        // A bay door runs only while it is open or moving; one that has never moved may still be switched on, so its opening counts too.
        bool Shut()
        {
            foreach (var d in doors)
                if (d == null || (d.enabled && openAmount(d) > .001f)) return false;
            return true;
        }

        bool Whole()
        {
            var lookup = ac.partLookup;
            if (ac.disabled || lookup == null || lookup.Count == 0 || lookup.Count < partCount) return false;
            partCount = lookup.Count;
            foreach (var part in lookup)
                if (part == null || part.IsDetached() || part.hitPoints < FullHealth) return false;
            return true;
        }

        // Rearming replaces what hangs in the bays. Guns, lasers and pods that swing out of the belly are left alone.
        void Stores()
        {
            int seen = 17;
            foreach (var hp in bays)
            {
                var at = hp.transform;
                if (at == null) continue;
                for (int i = 0; i < at.childCount; i++) seen = seen * 31 + at.GetChild(i).GetInstanceID();
            }
            if (seen == storesSeen) return;
            storesSeen = seen;
            bool hidden = stores.Hidden;
            if (hidden) stores.Put(false);
            stores.Parts.Clear();
            foreach (var hp in bays)
            {
                var at = hp.transform;
                if (at == null) continue;
                for (int i = 0; i < at.childCount; i++)
                {
                    var child = at.GetChild(i);
                    if (child.GetComponentInChildren<MountedMissile>(true) == null || child.GetComponentInChildren<Gun>(true) != null
                        || child.GetComponentInChildren<Laser>(true) != null) continue;
                    child.GetComponentsInChildren(true, scratch);
                    foreach (var r in scratch) if (r is MeshRenderer || r is SkinnedMeshRenderer) stores.Parts.Add(r);
                }
            }
            scratch.Clear();
            if (hidden) stores.Put(true);
        }

        void ShowAll()
        {
            if (frames.Hidden) frames.Put(false);
            if (racks.Hidden) racks.Put(false);
            if (gear.Hidden) gear.Put(false);
            if (stores.Hidden) stores.Put(false);
        }

        void OnDisable() => ShowAll();
    }
}
