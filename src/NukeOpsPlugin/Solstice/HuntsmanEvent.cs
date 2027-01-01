using System;
using System.Collections.Generic;
using System.Linq;
using BepInEx;
using HarmonyLib;
using UnityEngine;

[BepInPlugin(Id, "Huntsman Event", "0.8.1")]
[BepInDependency("com.nikkorap.blueprinter")]
public sealed class HuntsmanEvent : BaseUnityPlugin
{
    const string Id = "nukeops.huntsman.event";
    const string Key = "HW_Solstice";
    const string MountKey = Key + "_single";
    const string Label = "Solstice (1 Mt)";
    const float GameYield = 1000000000f;
    // Stats. The stock 250 kt bomb it is copied from: 28, 0.2, 4000 m, 400 kg.
    const float Cost = 95f;               // millions; the dearest stock weapon is 36
    const float Signature = .0008f;       // radar cross section: seen at a quarter of the stock bomb's distance (range goes with the fourth root)
    const float SeenFrom = 1500f;         // metres, as the stock low-observable cruise missile
    const float Mass = 1100f;             // kg
    const string About = "Low-observable strategic bomb, 1 Mt. The smooth sharp-edged body and stowed fins give it a radar signature about 250 times smaller than the GPO-N. "
        + "Takes one warhead from the airbase's stockpile and needs strategic release. Detonates below 500 m (1650 ft), no sooner than 16 seconds after release. "
        + "Release from high altitude and turn away at once: the blast reaches about 13 km (7 nm). Occupies the whole weapons bay.";
    static HuntsmanEvent plugin;
    static GameObject templates;

    void Awake()
    {
        plugin = this;
        var loader = global::NukeOps.NX.GameTypes.Named("Blueprinter.Ops.EncyclopediaLoader");
        new Harmony(Id).Patch(AccessTools.Method(loader, "Collect"),
            postfix: new HarmonyMethod(typeof(HuntsmanEvent), nameof(Collect)));
    }

    void Start()
    {
        if (Environment.GetCommandLineArgs().Contains("-solsticeCheck"))
            InvokeRepeating(nameof(CheckRegistration), 1f, 1f);
    }

    void CheckRegistration()
    {
        if (Encyclopedia.WeaponLookup == null || !Encyclopedia.WeaponLookup.TryGetValue(MountKey, out var mount)) return;
        CancelInvoke(nameof(CheckRegistration));
        var plane = Encyclopedia.Lookup["NukeOps_Huntsmen"].unitPrefab.GetComponent<Aircraft>();
        var sets = plane.weaponManager.hardpointSets;
        var stock = Encyclopedia.WeaponLookup["nuclearBomb1_strategic_internal"];
        var copy = Instantiate(mount.prefab, templates.transform);
        var round = copy.GetComponentsInChildren<MountedMissile>(true).Single().info.weaponPrefab;
        var clone = Instantiate(round, templates.transform);
        var missile = clone.GetComponent<Missile>();
        var hash = clone.GetComponent<Mirage.NetworkIdentity>().PrefabHash;
        var warhead = AccessTools.Field(typeof(Missile), "warhead").GetValue(missile);
        var effect = (GameObject)AccessTools.Field(warhead.GetType(), "airEffect").GetValue(warhead);
        var cloud = effect.GetComponentInChildren<MushroomCloud>(true);
        var stockData = AccessTools.Field(typeof(Missile), "warhead").GetValue(stock.info.weaponPrefab.GetComponent<Missile>());
        var source = ((GameObject)AccessTools.Field(stockData.GetType(), "airEffect").GetValue(stockData)).GetComponentInChildren<MushroomCloud>(true);
        bool ok = SolsticeCloud.Check(cloud, source) && SolsticeArt.Check(copy, clone, stock.prefab, stock.info.weaponPrefab) && sets.Sum(s => s.weaponOptions.Count(m => m == mount)) == 1 &&
            sets.Single(s => s.name == "Whole Bay").weaponOptions.Contains(mount) &&
            mount.IsAllowed(true) && !mount.IsAllowed(false) && mount.ammo == 1 &&
            missile.definition == Encyclopedia.Lookup[Key] && missile.GetYield() == GameYield &&
            mount.info.nuclear && mount.info.strategic && mount.info.costPerRound == Cost && mount.mass == Mass && missile.GetMass() == Mass &&
            missile.definition.radarSize == Signature && stock.info.costPerRound < Cost && stock.info.weaponPrefab.GetComponent<Missile>().definition.radarSize > Signature &&
            mount.info.weaponIcon != stock.info.weaponIcon &&
            cloud.yield == GameYield && effect.activeSelf && round.activeSelf && copy.activeSelf &&
            stock.info.weaponPrefab.GetComponent<Missile>().GetYield() == 250000000f &&
            stock.info.weaponPrefab.GetComponent<Mirage.NetworkIdentity>().PrefabHash != hash;
        Logger.LogInfo($"Solstice check {(ok ? "PASS" : "FAIL")} hash={hash:X} cloud={cloud.yield} item={missile.definition.unitName}");
        Destroy(copy);
        Destroy(clone);
    }

    // Join Blueprinter's normal sorted registration pass before it assigns indices.
    static void Collect(List<INetworkDefinition> __1, HashSet<string> __2, HashSet<string> __3)
    {
        if (__2.Contains(Key) || __3.Contains(MountKey)) return;
        var plane = __1.OfType<AircraftDefinition>().FirstOrDefault(a => a.jsonKey == "NukeOps_Huntsmen");
        if (!plane) return;
        try
        {
            var bay = plane.unitPrefab.GetComponent<Aircraft>().weaponManager.hardpointSets.Single(s => s.name == "Whole Bay");
            var stock = Encyclopedia.WeaponLookup["nuclearBomb1_strategic_internal"];
            if (templates == null)
            {
                templates = new GameObject("Solstice templates");
                templates.SetActive(false);
                DontDestroyOnLoad(templates);
            }
            var mount = Instantiate(stock);
            mount.name = mount.jsonKey = MountKey;
            mount.mountName = Label;
            AccessTools.Field(typeof(WeaponMount), "isEventContent").SetValue(mount, true);
            var info = mount.info = Instantiate(stock.info);
            info.name = Key + "_info";
            info.weaponName = Label;
            info.shortName = "SOL 1Mt";
            info.description = About;
            info.weaponIcon = SolsticeArt.Icon(stock.info.weaponIcon);
            var go = info.weaponPrefab = Instantiate(stock.info.weaponPrefab, templates.transform);
            go.name = Key;
            // Stable distinct Mirage identity for this definition across all clients.
            go.GetComponent<Mirage.NetworkIdentity>().PrefabHash = 0x534F4C31;
            var missile = go.GetComponent<Missile>();
            var def = Instantiate((MissileDefinition)missile.definition);
            missile.definition = def;
            def.name = def.jsonKey = Key;
            def.unitName = Label;
            def.description = info.description;
            def.unitPrefab = go;
            def.value = Cost;             // the game copies it to the price per round
            def.radarSize = Signature;
            def.visibleRange = SeenFrom;
            def.length = 4.30f; def.width = .57f; def.height = .44f;
            // Heavier, with the fin area scaled alike, so it falls, glides and steers exactly as the stock bomb does.
            var weight = AccessTools.Field(typeof(Missile), "mass");
            var fins = AccessTools.Field(typeof(Missile), "finArea");
            fins.SetValue(missile, (float)fins.GetValue(missile) * Mass / (float)weight.GetValue(missile));
            weight.SetValue(missile, Mass);
            def.mass = Mass;
            AccessTools.Field(typeof(Missile), "info").SetValue(missile, info);
            AccessTools.Field(typeof(Missile), "blastYield").SetValue(missile, GameYield);

            // Unity deep-copies the serialized Warhead inline. Its prefab references remain shared.
            var field = AccessTools.Field(typeof(Missile), "warhead");
            var warhead = field.GetValue(missile);
            if (ReferenceEquals(warhead, field.GetValue(stock.info.weaponPrefab.GetComponent<Missile>())))
                throw new InvalidOperationException("Shared effect settings");
            var effects = new Dictionary<GameObject, GameObject>();
            foreach (var slot in new[] { "airEffect", "terrainEffect", "armorEffect", "underwaterEffect" })
            {
                var link = AccessTools.Field(warhead.GetType(), slot);
                var original = (GameObject)link.GetValue(warhead);
                if (!original) continue;
                if (!effects.TryGetValue(original, out var fx))
                {
                    fx = Instantiate(original, templates.transform);
                    fx.name = Key + "_Cloud";
                    fx.GetComponentInChildren<MushroomCloud>(true).yield = GameYield;
                    SolsticeCloud.Apply(fx.GetComponentInChildren<MushroomCloud>(true), original.GetComponentInChildren<MushroomCloud>(true));
                    effects.Add(original, fx);
                }
                link.SetValue(warhead, fx);
            }
            mount.prefab = Instantiate(stock.prefab, templates.transform);
            mount.prefab.name = MountKey;
            mount.prefab.GetComponentsInChildren<MountedMissile>(true).Single().info = info;
            SolsticeArt.Apply(mount.prefab, go);
            mount.Initialize();
            if (mount.IsAllowed(false) || !mount.IsAllowed(true) || mount.ammo != 1 ||
                !info.nuclear || !info.strategic || effects.Count == 0 || missile.GetYield() != GameYield)
                throw new InvalidOperationException("Event validation failed");
            bay.weaponOptions.RemoveAll(m => m && m.jsonKey == MountKey);
            bay.weaponOptions.Add(mount);
            __2.Add(Key);
            __3.Add(MountKey);
            __1.Add(def);
            __1.Add(mount);
            plugin.Logger.LogInfo($"Solstice registered in {bay.name}, ammo={mount.ammo}, event only, cloud={effects.Values.First().GetComponentInChildren<MushroomCloud>(true).yield}");
        }
        catch (Exception e)
        {
            plugin.Logger.LogError(e);
        }
    }
}
