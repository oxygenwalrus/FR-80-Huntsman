using System;
using System.IO;
using System.Collections.Generic;
using System.Linq;
using BepInEx;
using HarmonyLib;
using UnityEngine;
using O = UnityEngine.Object;



public class Kestrel : MonoBehaviour
{
    internal static BepInEx.Logging.ManualLogSource Logger;
    static void Log(object o) => Logger.LogInfo(o);
    static bool ready; static GameState lastState;
    // the donor IRM-S2's flare resistance, used against flares
    internal static float FlareRejection = 1f, FlareExtra, FlareExtraFrom, FlareExtraTo = 1f;
    internal static AnimationCurve FlareRange;
    void Start() { if (BepInEx.Bootstrap.Chainloader.PluginInfos.ContainsKey("nomad.huntsman.kestrel")) { enabled = false; Logger.LogWarning("Standalone Kestrel detected. Embedded M92 disabled to prevent duplicate registration."); } }
    void Update()
    {
        if (GameManager.gameState != lastState) { ids.Clear(); lastState = GameManager.gameState; }
        if (!ready) NukeOps.NX.PackStores.Register();                 // only a late load gets here first; the order is kept by Register
#if TEST
 Trial();
#endif
    }

    // Called by PackStores.Register only: it fixes the place of the pod and the Dart II in the index list, after the packed stores.
    internal static void Register()
    {
        if (ready || Logger == null || BepInEx.Bootstrap.Chainloader.PluginInfos.ContainsKey("nomad.huntsman.kestrel")) return;
        if (Encyclopedia.Lookup == null || !Encyclopedia.Lookup.ContainsKey("NukeOps_Huntsmen") || Encyclopedia.WeaponLookup == null || !Encyclopedia.WeaponLookup.ContainsKey("AAM3_single_internal")) return;
        ready = true;
        try { Build(); } catch (Exception e) { Logger.LogError(e); }
    }

    const string Key = "NX_M62_Kestrel";
    const string DefinitionKey = "NX_DartII";
    // Dart II performance over the donor airframe (director 2026-12-15: "further improvement to tracking, speed and launch speed")
    const float Thrust = 1.8f, TurnRate = 1.7f, Torque = 1.35f, GLimit = 75f, LaunchKick = 110f, RailDelay = .12f, RailSpeed = 16f, RailLength = .8f;
    internal const string FallbackKey = "Dart II optical fallback";
    static BepInEx.Configuration.ConfigEntry<bool> fallback;
    internal static bool Fallback => fallback != null && NukeOps.NX.Modes.Read(fallback) && GameManager.gameState == GameState.SinglePlayer;
    internal static void Bind(BepInEx.Configuration.ConfigFile config) => fallback = config.Bind("M92 Kestrel", FallbackKey, false,
        "Single player only. A Dart II that a flare drew off can find its target again by eye, if the target is ahead of it and in clear view. The target gets a new missile warning, marked Optical; more flares do not help, but terrain or getting behind the missile does. Applies to every Dart II, also those fired at you. Off (standard): a decoyed Dart II stays decoyed. Never active in multiplayer.");
    static GameObject ir;
    static WeaponInfo dart;
    static WeaponMount mount;
    static Harmony harmony = new Harmony("nomad.huntsman.kestrel");
    static Dictionary<Color, Material> paints = new Dictionary<Color, Material>();
    static Dictionary<Color, Material> enamel = new Dictionary<Color, Material>();
    static Texture2D finish;
    static Vector3 V(BinaryReader r) => new Vector3(r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
    static void Art(string file, Transform root, Material basis)
    {
        using var r = new BinaryReader(typeof(Kestrel).Assembly.GetManifestResourceStream("Kestrel." + file + ".bin"));
        if (file == "pod" && finish == null)
        {
            using var data = typeof(Kestrel).Assembly.GetManifestResourceStream("Kestrel.Finish.png");
            using var br = new BinaryReader(data);
            finish = new Texture2D(4, 4, NukeOps.NX.HuntsmanGraphics.Light ? TextureFormat.DXT5 : TextureFormat.RGB24, true, false);      // Performance: block-compressed by LoadImage, 6 MB of graphics memory instead of 22
            if (!ImageConversion.LoadImage(finish, br.ReadBytes((int)data.Length), true)) throw new InvalidDataException("Pod finish could not load");
            finish.name = "Kestrel enamel"; finish.wrapMode = TextureWrapMode.Clamp; finish.anisoLevel = 4;
        }
        int count = r.ReadInt32();
        for (int i = 0; i < count; i++)
        {
            var obj = new GameObject(r.ReadString()); obj.transform.SetParent(root, false); obj.transform.localPosition = V(r);
            int n = r.ReadInt32(); var vs = new Vector3[n]; var ns = new Vector3[n];
            for (int j = 0; j < n; j++) { vs[j] = V(r); ns[j] = V(r); }
            var mesh = new Mesh { name = obj.name, indexFormat = n > 65535 ? UnityEngine.Rendering.IndexFormat.UInt32 : UnityEngine.Rendering.IndexFormat.UInt16 };
            mesh.vertices = vs; mesh.normals = ns;
            bool coated = file == "pod" && (obj.name == "Shell" || obj.name.StartsWith("H", StringComparison.Ordinal));
            var cache = coated ? enamel : paints;
            if (coated)
            {
                Vector2[] uv = new Vector2[n];
                for (int j = 0; j < n; j++)
                {
                    Vector3 pos = vs[j] + obj.transform.localPosition;
                    uv[j] = new Vector2((1.8f - pos.z) / 8.1f, (1f - pos.x) * .5f);
                }
                mesh.uv = uv;
            }
            int parts = r.ReadInt32(); mesh.subMeshCount = parts; var materials = new Material[parts];
            for (int j = 0; j < parts; j++)
            {
                var rgb = V(r); var col = new Color(rgb.x, rgb.y, rgb.z).gamma;
                if (!cache.TryGetValue(col, out var mat))
                {
                    var shader = Shader.Find("Universal Render Pipeline/Lit");
                    mat = shader != null ? new Material(shader) : new Material(basis);
                    if (mat.HasProperty("_BaseMap")) mat.SetTexture("_BaseMap", coated ? finish : Texture2D.whiteTexture);
                    if (mat.HasProperty("_MainTex")) mat.SetTexture("_MainTex", coated ? finish : Texture2D.whiteTexture);
                    if (mat.HasProperty("_BaseColor")) mat.SetColor("_BaseColor", col);
                    if (mat.HasProperty("_Color")) mat.SetColor("_Color", col);
                    if (coated && mat.HasProperty("_Smoothness")) mat.SetFloat("_Smoothness", .32f);
                    mat.enableInstancing = true; cache.Add(col, mat);
                }
                materials[j] = mat;
                int[] ix = new int[r.ReadInt32()]; for (int k = 0; k < ix.Length; k++) ix[k] = r.ReadInt32();
                mesh.SetTriangles(ix, j);
            }
            mesh.RecalculateBounds(); obj.AddComponent<MeshFilter>().sharedMesh = mesh; obj.AddComponent<MeshRenderer>().sharedMaterials = materials;
        }
    }
    static void Set(object obj, string name, object val) => AccessTools.Field(obj.GetType(), name).SetValue(obj, val);
    static void Scale(object obj, string name, float by) { var f = AccessTools.Field(obj.GetType(), name); f.SetValue(obj, (float)f.GetValue(obj) * by); }
    static GameObject Skin(GameObject sample, Transform sleeping, GameObject art)
    {
        var go = Instantiate(sample, sleeping, false); go.name = "M92_DartII_" + sample.name;
        var m = go.GetComponent<Missile>();
        var identity = go.GetComponent<Mirage.NetworkIdentity>();
        Log($"Dart II separate prefab ID (inherited {identity.PrefabHash})");
        identity.PrefabHash = 0x4E584432;
        Set(m, "info", dart); Set(m, "pierceDamage", 0f); Set(m, "blastYield", 2.4f);
        // its own identity (the donor's definition is the IRM-S2: that is the name the warnings and the kill feed showed)
        var def = Instantiate((MissileDefinition)m.definition); m.definition = def;
        def.name = def.jsonKey = DefinitionKey; def.unitName = def.bogeyName = "Dart II"; def.code = "DART"; def.description = dart.description; def.unitPrefab = go;
        // speed and agility
        foreach (var motor in (Array)AccessTools.Field(typeof(Missile), "motors").GetValue(m)) Scale(motor, "thrust", Thrust);
        Scale(m, "maxTurnRate", TurnRate); Scale(m, "torque", Torque);
        var g = AccessTools.Field(typeof(Missile), "gLimit"); g.SetValue(m, Mathf.Max((float)g.GetValue(m) * 1.5f, GLimit));
        // its own seeker in place of the donor's infrared one
        foreach (var old in go.GetComponents<MissileSeeker>()) DestroyImmediate(old);
        var seeker = go.AddComponent<DartSeeker>();
        AccessTools.Field(typeof(MissileSeeker), "missile").SetValue(seeker, m); seeker.proximityFuse = true; seeker.triggerMissileWarning = true;
        foreach (var r in go.GetComponentsInChildren<MeshRenderer>(true)) r.enabled = false;
        foreach (var r in go.GetComponentsInChildren<SkinnedMeshRenderer>(true)) r.enabled = false;
        foreach (var lod in go.GetComponentsInChildren<LODGroup>(true)) lod.enabled = false;
        var skin = Instantiate(art, go.transform, false); skin.name = "Dart II";
        go.SetActive(true);
        return go;
    }
    // The copied stock missile keeps only what launches the round. Its models and their level-of-detail groups are taken away.
    static void RemoveDonorModel(GameObject store)
    {
        foreach (var lod in store.GetComponentsInChildren<LODGroup>(true)) DestroyImmediate(lod);
        foreach (var r in store.GetComponentsInChildren<Renderer>(true))
        {
            if (!(r is MeshRenderer) && !(r is SkinnedMeshRenderer)) { r.enabled = false; continue; }
            var filter = r.GetComponent<MeshFilter>();
            DestroyImmediate(r);
            if (filter != null) DestroyImmediate(filter);
        }
    }

    static void Build()
    {
        var enc = Encyclopedia.i;
        var aircraft = Encyclopedia.Lookup["NukeOps_Huntsmen"].unitPrefab;
        var wm = aircraft.GetComponentInChildren<WeaponManager>(true);
        var set = wm.hardpointSets.Single(h => h.name == "Whole Bay" && h.hardpoints.Count == 1 && h.hardpoints[0].transform.name == "HP_CombinedBay");
        if (Encyclopedia.WeaponLookup.ContainsKey(Key)) return;
        var donor = Encyclopedia.WeaponLookup["AAM3_single_internal"];
        var holder = new GameObject("Kestrel library"); holder.SetActive(false); DontDestroyOnLoad(holder);
        var baseObj = Instantiate(donor.prefab, holder.transform, false);
        var sample = baseObj.GetComponentInChildren<MountedMissile>(true);
        var paint = baseObj.GetComponentInChildren<MeshRenderer>(true).sharedMaterial;
        dart = Instantiate(donor.info); dart.name = "NX_DartII_info"; dart.weaponName = "Dart II"; dart.shortName = "DART II";
        dart.description = "M92 Kestrel carries 92 compact Dart II rounds in the Huntsman's main bay. Hybrid optical and infrared seeker, one round for air, surface and missile targets; flares can decoy it, and once decoyed it does not find the target again. Fast, very agile compact round. Direct hits against a fresh land vehicle: one for a tier 2 truck, two for a tier 3 IFV, APC or mobile air defence, three for a tier 4 Linebreaker, SPAAG or radar SAM. No damage to ships, buildings or tier 5 and heavier armor.";
        dart.fireInterval = .25f; dart.armorTierEffectiveness = 4; dart.blastDamage = 2.4f; dart.pierceDamage = 0;
        var roles = dart.effectiveness; roles.antiAir = 1; roles.antiSurface = .6f; roles.antiMissile = .5f; dart.effectiveness = roles;
        var req = dart.targetRequirements; req.minIR = 0; req.minRadar = 0; req.minAltitude = -100; req.minAlignment = -1; dart.targetRequirements = req;
        var art = new GameObject("Dart II"); art.transform.SetParent(holder.transform, false); Art("dart", art.transform, paint);
        var heat = donor.info.weaponPrefab.GetComponent<IRSeeker>();
        if (heat != null)
        {
            float Read(string n) => (float)AccessTools.Field(typeof(IRSeeker), n).GetValue(heat);
            FlareRejection = Read("flareRejectionBase"); FlareExtra = Read("flareRejectionExtra");
            FlareExtraFrom = Read("extraRejectionStartTime"); FlareExtraTo = Read("extraRejectionEndTime");
            FlareRange = (AnimationCurve)AccessTools.Field(typeof(IRSeeker), "rangeFactor").GetValue(heat);
        }
        else Logger.LogWarning("Kestrel: donor has no heat seeker; flare resistance uses defaults");
        ir = Skin(donor.info.weaponPrefab, holder.transform, art);
        dart.weaponPrefab = ir;
        var pod = new GameObject(Key); pod.transform.SetParent(holder.transform, false);
        var model = new GameObject("M92 Kestrel"); model.transform.SetParent(pod.transform, false);
        var hp = set.hardpoints[0].transform;
        model.transform.localRotation = Quaternion.Inverse(hp.rotation) * aircraft.transform.rotation;
        model.transform.localPosition = hp.InverseTransformPoint(aircraft.transform.position);
        Art("pod", model.transform, paint);
        var sheet = KestrelSheet.Build(model.transform, 92);
        for (int i = 1; i <= 92; i++)
        {
            string id = i.ToString("00");
            var cover = model.transform.Find("H" + id); var tip = model.transform.Find("D" + id);
            var store = Instantiate(sample.gameObject, pod.transform, false); store.name = "Dart II " + id;
            store.transform.localPosition = model.transform.localPosition + model.transform.localRotation * tip.localPosition;
            store.transform.localScale = Vector3.one; store.transform.localRotation = Quaternion.identity;
            RemoveDonorModel(store);   // not just switched off: something can switch them on again, and they are four times the pod's length
            var weapon = store.GetComponent<MountedMissile>(); weapon.info = dart;
            Set(weapon, "railDelay", RailDelay); Set(weapon, "railSpeed", RailSpeed); Set(weapon, "railLength", RailLength);   // ejected hard, as the cap clears
            var lid = cover.gameObject.AddComponent<KestrelLid>(); lid.source = weapon; lid.tip = tip.gameObject;
            lid.Configure(sheet, i - 1);
        }
        mount = Instantiate(donor); mount.jsonKey = mount.name = Key; mount.mountName = "M92 Kestrel  /  92× Dart II";
        mount.prefab = pod; mount.info = dart; mount.ammo = 92; mount.emptyMass = 220; mount.emptyCost = .5f;
        mount.sortWeapons = false; mount.Initialize(); mount.mountName = "M92 Kestrel  /  92× Dart II"; dart.SetMassPerRound(12); dart.SetCostPerRound(.035f); mount.mass = mount.emptyMass + 92 * dart.massPerRound;
        Patch();
        enc.weaponMounts.Add(mount); Encyclopedia.WeaponLookup.Add(Key, mount);
        ((INetworkDefinition)mount).LookupIndex = enc.IndexLookup.Count; enc.IndexLookup.Add(mount);
        set.weaponOptions.Add(mount);
        var definition = (MissileDefinition)ir.GetComponent<Missile>().definition;
        enc.missiles.Add(definition); Encyclopedia.Lookup.Add(DefinitionKey, definition);
        ((INetworkDefinition)definition).LookupIndex = enc.IndexLookup.Count; enc.IndexLookup.Add(definition);
        Log($"READY {mount.mountName} mass={mount.mass} cost={dart.costPerRound} wholeBay={set.weaponOptions.Count} stores={pod.GetComponentsInChildren<MountedMissile>(true).Length} paint={paints.First().Value.shader.name} finish={finish.width}x{finish.height}");
    }

    static HarmonyMethod Hook(string n) => new HarmonyMethod(typeof(Kestrel), n);
    static void Patch()
    {
        harmony.Patch(AccessTools.Method(typeof(MountedMissile), "Fire"), prefix: Hook(nameof(OpenCover)));
        var spawn = AccessTools.Method(typeof(Spawner), "SpawnMissile", new[] { typeof(GameObject), typeof(Vector3), typeof(Quaternion), typeof(Vector3), typeof(Unit), typeof(Unit) });
        harmony.Patch(spawn, postfix: Hook(nameof(Spawned)));
        harmony.Patch(AccessTools.Method(typeof(DamageEffects), "BlastFrag"), prefix: Hook(nameof(Begin)), finalizer: Hook(nameof(End)));
        harmony.Patch(AccessTools.Method(typeof(Missile), "PenetrateObject"), prefix: Hook(nameof(Contact)));
        foreach (var t in typeof(Unit).Assembly.GetTypes().Where(t => typeof(IDamageable).IsAssignableFrom(t) && !t.IsAbstract && !t.IsInterface))
            foreach (var method in t.GetInterfaceMap(typeof(IDamageable)).TargetMethods.Where(m => m.DeclaringType == t && (m.Name == "TakeDamage" || m.Name == "TakeShockwave")))
                harmony.Patch(method, prefix: Hook(nameof(Allow)));
    }
    static readonly Dictionary<PersistentID, float> ids = new Dictionary<PersistentID, float>();
    static readonly List<KestrelLid> pending = new List<KestrelLid>();
    static void OpenCover(MountedMissile __instance, Unit __0)
    {
        if (__instance.info != dart || __0 == null || __instance.ammo <= 0) return;
        var lid = __instance.transform.parent.GetComponentsInChildren<KestrelLid>(true).FirstOrDefault(x=>x.source==__instance);
        if (!lid) return;
        pending.RemoveAll(x=>!x || Time.time-x.opened>2 || x==lid);
        lid.Open(__0);
        pending.Add(lid);
    }
    static void Spawned(GameObject __0, Unit __5, Missile __result)
    {
        if (__0 != ir || __result == null) return;
        if (__result.rb != null) __result.NetworkstartingVelocity = __result.rb.velocity += __result.transform.forward * LaunchKick;       // the launch charge
        var cell = pending.FirstOrDefault(x=>x && x.owner==__5 && Time.time-x.opened<2);
        if (cell) {
            pending.Remove(cell);
            var art = __result.transform.Find("Dart II");
            if (art) art.gameObject.AddComponent<DartReveal>().Begin(cell);
        }
        foreach (var k in ids.Where(k => k.Value < Time.time).Select(k => k.Key).ToArray()) ids.Remove(k);
        if (!__result.persistentID.Equals(PersistentID.None)) ids[__result.persistentID] = Time.time + 180;
#if TEST
 Log($"SPAWN {__result.name} {__result.GetSeekerType()} id={__result.persistentID} power={__result.GetYield()}");
#endif
    }
    [ThreadStatic] static bool filtered;
    static void Begin(PersistentID __3, out bool __state) { __state = filtered; filtered = ids.TryGetValue(__3, out var expiry) && expiry >= Time.time; }
    static void End(bool __state) { filtered = __state; }
    static readonly System.Reflection.FieldInfo critical = AccessTools.Field(typeof(UnitPart), "criticalPart");
    static UnitPart Pool(Unit unit) => unit.GetComponentsInChildren<UnitPart>().FirstOrDefault(p => p.parentUnit == unit && (bool)critical.GetValue(p));
    static void Chip(Unit unit, PersistentID owner)
    {
        if (unit == null || unit.definition == null || unit.Networkdisabled) return;
        float tier = unit.definition.armorTier;
        if (tier < 2 || tier > 4 || (tier == 4 && !(unit is GroundVehicle))) return;   // tier 4 only for land vehicles: ships, tanks and buildings of that tier stay immune
        var pool = Pool(unit); if (pool == null) return;
        var budget = unit.GetComponent<KestrelHealth>() ?? unit.gameObject.AddComponent<KestrelHealth>();
        if (budget.initial <= 0) budget.initial = pool.hitPoints;
        // share of the critical part's full hit points one Dart II takes (impact damage, armor does not reduce it):
        // tier 4 land vehicles (Linebreaker, SPAAG, radar SAM) three hits, tier 3 (IFV, APC, mobile air defence) two hits, tier 2 (light trucks, emplacements) one hit
        // (director 2026-12-16: too many darts for SAM launchers and IFVs; "Allow tier 4")
        float points = budget.initial * (tier == 4 ? .36f : tier == 3 ? .55f : 1f);
        ((IDamageable)pool).TakeDamage(0, 0, 1, 0, points, owner);
    }
    static bool Contact(Missile __instance, IDamageable __0, ref bool __result)
    {
        if (__instance.GetWeaponInfo() != dart) return true;
        if (__instance.IsServer && __instance.GetComponent<KestrelHit>() == null)      // damage is the server's (the host's in single player)
        {
            __instance.gameObject.AddComponent<KestrelHit>();
            Chip(__0?.GetUnit(), __instance.ownerID);
        }
        __result = false; return false;
    }
    static bool Allow(IDamageable __instance)
    {
        if (!filtered) return true;
        var unit = __instance.GetUnit();
        return unit != null && unit.definition != null && unit.definition.armorTier < 2;
    }

#if TEST
 float next;bool started; int step;
 void Trial(){
 if(!started && ready && mount!=null && Time.unscaledTime>13){
 var network=NuclearOption.Networking.NetworkManagerNuclearOption.i;
 if(network==null||network.Server.Active)return;
 started=true;
 var mission=NuclearOption.BuildScripts.CommandLineArgParser.LoadMission("Kestrel Preview",false);
 MissionManager.SetMission(mission,false);
 network.StartHostAsync(new NuclearOption.Networking.HostOptions(NuclearOption.Networking.SocketType.Offline,GameState.SinglePlayer,mission.MapKey));
 return;}
 if(!MissionManager.IsRunning||Time.unscaledTime<next)return;
 next=Time.unscaledTime+4;
 foreach(var a in UnitRegistry.allAircraft.Where(x=>x!=null&&x.definition.jsonKey=="NukeOps_Huntsmen")){
 var w=a.GetComponentsInChildren<MountedMissile>(true).Where(k=>k.info==dart).ToArray();
 var station=a.weaponStations.FirstOrDefault(z=>z.WeaponInfo==dart);
 var foe=UnitRegistry.allAircraft.FirstOrDefault(u=>u!=null && u.UniqueName=="Vector One");
 var surface=UnitRegistry.allUnits.FirstOrDefault(u=>u!=null && u.definition!=null && u.definition.typeIdentity.surface>0 && !u.HQ.Equals(a.HQ));
 foreach(var u in UnitRegistry.allUnits.Where(v=>v!=null && v.UniqueName!=null && v.UniqueName.StartsWith("Test ")).ToArray()){
 var p=Pool(u);float before=p==null?-1:p.hitPoints;
 if(step<4)Chip(u,a.persistentID);
 Log($"HEALTH {u.UniqueName} tier={u.definition.armorTier} step={step} before={before} after={p?.hitPoints} disabled={u.Networkdisabled}");
 }
 Log($"STATE {GameManager.gameState} station={station?.GetAmmoTotal()} foe={foe?.name} surface={surface?.name} darts={ids.Count} open={a.GetComponentsInChildren<KestrelLid>(true).Count(l=>!l.tip.activeSelf)}");
 if(station!=null && step==1 && foe!=null)station.LaunchMount(a,foe,default);
 if(station!=null && step==2 && surface!=null)station.LaunchMount(a,surface,default);
 step++;
 if(step>=5)Application.Quit();
 Log($"TRIAL {a.UniqueName} active={w.Count(k=>k.gameObject.activeInHierarchy)} count={w.Length} ammo={w.Sum(k=>k.ammo)} lids={a.GetComponentsInChildren<KestrelLid>(true).Length}");
 }
 }
#endif

}
// The shut lids as one mesh: one draw instead of 92. A lid that opens is taken out of it and drawn by itself until it has closed again.
public class KestrelSheet : MonoBehaviour
{
    public int[] from;                  // each lid's first index in the sheet, and the end
    int[] all, some;
    bool[] open;
    Mesh mesh;
    internal static KestrelSheet Build(Transform model, int count)
    {
        var vs = new List<Vector3>(); var ns = new List<Vector3>(); var uv = new List<Vector2>(); var ix = new List<int>();
        var from = new int[count + 1];
        Material paint = null;
        for (int i = 0; i < count; i++)
        {
            var lid = model.Find("H" + (i + 1).ToString("00"));
            var part = lid.GetComponent<MeshFilter>().sharedMesh;
            paint = lid.GetComponent<MeshRenderer>().sharedMaterial;
            int first = vs.Count;
            foreach (var v in part.vertices) vs.Add(v + lid.localPosition);
            ns.AddRange(part.normals); uv.AddRange(part.uv);
            foreach (int t in part.triangles) ix.Add(first + t);
            from[i + 1] = ix.Count;
        }
        var go = new GameObject("Lids"); go.transform.SetParent(model, false);
        var mesh = new Mesh { name = "Kestrel lids" };
        mesh.SetVertices(vs); mesh.SetNormals(ns); mesh.SetUVs(0, uv); mesh.SetTriangles(ix, 0); mesh.RecalculateBounds();
        go.AddComponent<MeshFilter>().sharedMesh = mesh;
        var r = go.AddComponent<MeshRenderer>(); r.sharedMaterial = paint;
        r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;         // 2 mm plates flush with the pod, which casts its own
        var sheet = go.AddComponent<KestrelSheet>(); sheet.from = from;
        return sheet;
    }
    internal void Show(int lid, bool shut)
    {
        if (!mesh)
        {
            mesh = GetComponent<MeshFilter>().mesh;         // this pod's own copy, from its first launch on
            all = mesh.GetTriangles(0); some = new int[all.Length]; open = new bool[from.Length - 1];
        }
        if (open[lid] != shut) return;
        open[lid] = !shut;
        int n = 0;
        for (int i = 0; i < open.Length; i++)
        {
            if (open[i]) continue;
            Array.Copy(all, from[i], some, n, from[i + 1] - from[i]);
            n += from[i + 1] - from[i];
        }
        mesh.SetTriangles(some, 0, n, 0, false);
    }
    void OnDestroy() { if (mesh) Destroy(mesh); }
}
public class KestrelLid : MonoBehaviour
{
    public MountedMissile source;
    public GameObject tip;
    public Vector3 axis, pivot, rest;
    public float opened = -100f;
    public Unit owner;
    public KestrelSheet sheet;
    public int number;
    // At rest this lid costs nothing: it is drawn as part of the sheet, and the dart behind it cannot be seen.
    void Rest()
    {
        tip.SetActive(false);
        GetComponent<Renderer>().enabled = false;
        enabled = false;
    }
    public void Configure(KestrelSheet with, int index)
    {
        sheet = with; number = index;
        rest = transform.localPosition;
        // The cap has clipped corners. Measure consecutive perimeter edges, not vertex pairs.
        var corners = GetComponent<MeshFilter>().sharedMesh.vertices
            .Where(v=>v.y<.0001f).Distinct().ToArray();
        var center = corners.Aggregate(Vector3.zero,(a,b)=>a+b)/corners.Length;
        var ring = corners.OrderBy(v=>Mathf.Atan2(v.z-center.z,v.x-center.x)).ToArray();
        float longest=0;
        for(int i=0;i<ring.Length;i++){
            var d=ring[(i+1)%ring.Length]-ring[i];
            if(d.sqrMagnitude<=longest) continue;
            longest=d.sqrMagnitude; pivot=ring[i]; axis=d.normalized;
        }
        if(Vector3.Cross(axis,center-pivot).y>0) axis=-axis;
        Rest();
    }
    public void Open(Unit unit)
    {
        owner=unit; opened=Time.time;
        GetComponent<Renderer>().enabled = true;
        sheet.Show(number, false);
        enabled = true;
    }
    void LateUpdate()
    {
        float age=Time.time-opened;
        bool visible=source && source.ammo>0 && age>.15f;
        if(tip.activeSelf!=visible) tip.SetActive(visible);
        if(age>.86f && transform.localRotation==Quaternion.identity) { sheet.Show(number, true); Rest(); return; }
        float u=Mathf.Min(age/.115f,(.84f-age)/.2f);
        var q=Quaternion.AngleAxis(Mathf.SmoothStep(0,88,u),axis);
        transform.localRotation=q;
        transform.localPosition=rest+pivot-q*pivot;
    }
}

// Render the art in the moving bay frame, then blend to the normal game transform.
// No changes to game physics or collision transforms.
[DefaultExecutionOrder(9000)]
public class DartReveal : MonoBehaviour
{
    // Only the skin rides the tube. The live missile is already moving at spawn.
    const float Ignition = .322f, CatchUp = .46f, Handoff = Ignition + CatchUp;
    const float FadeEnd = Handoff + .11f;
    const float Length = 0.63f, Leave = .105f, Speed = 17f;      // the whole round lies inside the pod (Kestrel084/dart.py)
    KestrelLid cell;
    float start;
    static Material flareMaterial;
    LineRenderer flare;
    void Flash(float t)
    {
        if(t<Ignition || t>=FadeEnd) { if(flare) flare.enabled=false; return; }
        if(!flare){
            if(!flareMaterial){
                var shader=Shader.Find("Sprites/Default");
                if(!shader)shader=Shader.Find("Universal Render Pipeline/Particles/Unlit");
                if(!shader)return;
                flareMaterial=new Material(shader);
            }
            var fx=new GameObject("Dart ignition");
            fx.transform.SetParent(transform,false);
            flare=fx.AddComponent<LineRenderer>();
            flare.sharedMaterial=flareMaterial; flare.useWorldSpace=false;
            flare.positionCount=2; flare.SetPosition(0,Vector3.zero);
            flare.shadowCastingMode=UnityEngine.Rendering.ShadowCastingMode.Off;
            flare.receiveShadows=false;
        }
        float u=Mathf.SmoothStep(0,1,(t-Ignition)/.065f)*Mathf.SmoothStep(0,1,(FadeEnd-t)/(FadeEnd-Handoff));
        flare.startWidth=.08f*u; flare.endWidth=.005f*u;
        flare.startColor=new Color(2f,1.6f,2.6f,u);
        flare.endColor=new Color(.6f,.15f,1f,0f);
        flare.SetPosition(1,Vector3.back*(Mathf.Lerp(.65f,1.9f,Mathf.SmoothStep(0,1,(t-Ignition)/.18f))*u));
    }
    Renderer[] hidden;
    Light[] glow;
    public void Begin(KestrelLid lid)
    {
        cell=lid; start=Time.time;
        hidden=transform.parent.GetComponentsInChildren<Renderer>(true)
            .Where(x=>!x.forceRenderingOff && (x is ParticleSystemRenderer || x is TrailRenderer || x is LineRenderer)).ToArray();
        foreach(var x in hidden) x.forceRenderingOff=true;
        glow=transform.parent.GetComponentsInChildren<Light>(true).Where(x=>x.enabled).ToArray();
        foreach(var x in glow)x.enabled=false;
        LateUpdate();
    }
    void Restore()
    {
        if(hidden==null)return;
        foreach(var x in hidden) if(x){
            if(x is TrailRenderer trail) trail.Clear();
            var ps=x.GetComponent<ParticleSystem>(); if(ps) ps.Clear(false);
            x.forceRenderingOff=false;
        }
        foreach(var x in glow) if(x)x.enabled=true;
        hidden=null;
    }
    void OnDisable(){ if(flare)Destroy(flare.gameObject); Restore(); transform.localPosition=Vector3.zero; transform.localRotation=Quaternion.identity; }
    void LateUpdate()
    {
        float t=Time.time-start;
        if(t>=FadeEnd){enabled=false;Destroy(this);return;}
        if(t>=Handoff){
            // Resume native exhaust at the real nozzle before fading our plume.
            transform.localPosition=Vector3.zero;
            transform.localRotation=Quaternion.identity;
            Restore();
            Flash(t);
            return;
        }
        if(!cell || !cell.tip){enabled=false;Destroy(this);return;}
        var tip=cell.tip.transform;
        var basis=tip.rotation*Quaternion.Euler(45,0,0);
        float roll=cell.axis.x<0?180:0;
        var facing=basis*Quaternion.AngleAxis(roll,Vector3.forward);
        var pos=tip.position+facing*Vector3.forward*(-Length+Mathf.Max(0,t-Leave)*Speed);
        float mix=Mathf.SmoothStep(0,1,(t-Ignition)/CatchUp);
        transform.SetPositionAndRotation(Vector3.Lerp(pos,transform.parent.position,mix),Quaternion.Slerp(basis,transform.parent.rotation,mix)*Quaternion.AngleAxis(roll*(1-mix),Vector3.forward));
        Flash(t);
    }
}
public class KestrelHealth : MonoBehaviour { public float initial; }
public class KestrelHit : MonoBehaviour { }

// Dart II's hybrid optical / infrared seeker (director 2026-12-15: "a hybrid optical ir seeker with amazing tracking").
//   in sight        = optical: the target's own position and velocity, no seeker error.
//   flares          = can decoy it in every mode, by the IRM-S2's own rule and resistance; once decoyed it does not go back to the target (director 2026-12-23).
//   optical fallback = setting, single player, off by default: after FallbackDelay it looks for the target ahead in clear view and, once, tracks it by eye: flares no longer count,
//                     but the first look without it (terrain, or behind the missile) loses it for good. It reports itself as "Optical" from then on.
//   behind terrain  = the side's datalink track; with neither, it flies on along the last motion until it sees the target again.
//   steering        = zero-effort miss: it turns out the miss it would have if it coasted, gravity included; surface targets are approached from above.
public class DartSeeker : MissileSeeker
{
    Transform aim;
    GlobalPosition known;
    Vector3 velocity, previous, accel;
    bool fins, seen, surface;
    float looked = -1f;
    Unit flaring;          // the target whose flares are listened for
    IRSource heat, lure;
    float dazzle;
    // The delay is also what keeps the warning right: the game files a warning under the seeker type and looks for ended ones every .2 s, so the type may
    // only change after the infrared warning has gone. Never shorten it below about .5 s.
    const float FallbackDelay = 1.5f, FindCone = 30f, KeepCone = 90f;
    Unit former; Transform formerAim;          // the target a flare drew it off, while it may look for it again
    float decoyedAt;
    bool optical;

    public override string GetSeekerType() => optical ? "Optical" : "IR";

    bool Sees(Transform t, float cone) => Vector3.Angle(t.position - transform.position, transform.forward) < cone
        && !Physics.Linecast(transform.position, t.position + Vector3.up, out _, PhysicsLayers.StaticsMask);

    void LookAgain()
    {
        if (former.disabled) { former = null; return; }
        float now = Time.timeSinceLevelLoad;
        if (now - decoyedAt < FallbackDelay || now - looked < .1f) return;
        looked = now;
        var part = formerAim != null ? formerAim : former.transform;
        if (!Sees(part, FindCone)) return;
        optical = seen = true;
        targetUnit = former; aim = part; former = null; lure = null;
        velocity = previous = targetUnit.rb != null ? targetUnit.rb.velocity : Vector3.zero; accel = Vector3.zero;
        missile.SetProxyFuse(aim, targetUnit.rb);
        missile.SetTarget(targetUnit);          // the game's own warning to the target, now of an optical missile
    }

    void LoseSight()
    {
        aim = null; targetUnit = null;
        missile.SetTarget(null);
    }

    // IRSeeker's own flare test: each flare adds dazzle (most when it lines up with the target); the lock breaks once that passes the target's apparent heat.
    void Flared(IRSource flare)
    {
        if (lure != null || missile.disabled || heat?.transform == null || flare?.transform == null) return;
        var at = heat.transform.position;
        Vector3 toTarget = (at - transform.position).normalized;
        float range = Kestrel.FlareRange?.Evaluate(Vector3.Distance(transform.position, at) / Mathf.Max(missile.GetWeaponInfo().targetRequirements.maxRange, 1f)) ?? 1f;
        float aspect = Mathf.Clamp01(Vector3.Dot(-heat.transform.forward, toTarget)) * .5f + Mathf.Clamp01(Vector3.Dot(heat.transform.forward, toTarget)) * 2f;
        var level = NetworkSceneSingleton<LevelInfo>.i;
        float glare = Mathf.Clamp01(Mathf.Clamp01(Vector3.Dot(toTarget, -level.sun.transform.forward)) * (1f - level.GetCloudOcclusion(transform.position)) * level.sun.color.b) * 2f;
        float rejection = Mathf.Lerp(Kestrel.FlareRejection, Kestrel.FlareRejection + Kestrel.FlareExtra, Mathf.InverseLerp(Kestrel.FlareExtraFrom, Kestrel.FlareExtraTo, missile.timeSinceSpawn));
        float lineUp = Mathf.Clamp01(1f - Mathf.Abs(Vector3.Dot(toTarget, (at - flare.transform.position).normalized)));
        dazzle += (1f + lineUp) / Mathf.Max(rejection, .01f);
        if (dazzle <= heat.intensity * (1f + aspect) / Mathf.Max(range + glare, .01f)) return;
        lure = flare;
        StopListening();
        if (Kestrel.Fallback) { former = targetUnit; formerAim = aim; decoyedAt = Time.timeSinceLevelLoad; }
        aim = null; targetUnit = null; velocity = accel = Vector3.zero;
        missile.SetTarget(null);
    }

    void StopListening() { if (flaring != null) flaring.onAddIRSource -= Flared; flaring = null; }
    void OnDestroy() => StopListening();

    public override void Initialize(Unit target, GlobalPosition aimpoint)
    {
        if (!missile) missile = GetComponent<Missile>();
        targetUnit = target;
        missile.NetworkseekerMode = Missile.SeekerMode.passive;
        known = aimpoint;
        if (target != null)
        {
            var track = missile.NetworkHQ != null ? missile.NetworkHQ.GetKnownPosition(target) : null;
            known = track ?? target.GlobalPosition();
            surface = target.definition != null && target.definition.typeIdentity.surface > 0;
            var part = target.GetRandomPart();
            aim = part != null ? part : target.transform;
            if (target.rb != null) velocity = previous = target.rb.velocity;
            if (!surface) missile.SetProxyFuse(aim, target.rb);      // a surface target is struck, not burst beside
            if (!surface && (heat = target.GetIRSource()) != null) { flaring = target; target.onAddIRSource += Flared; }
        }
        missile.SetAimpoint(known, velocity);
        this.StartSlowUpdateDelayed(.5f, SlowChecks);
    }

    void SlowChecks()
    {
        if (!missile.disabled && !missile.EngineOn() && (missile.LosingGround() || missile.MissedTarget() || missile.speed < 150f))
            missile.Detonate(missile.rb.velocity, hitArmor: false, hitTerrain: false);
    }

    public override void Seek()
    {
        var owner = missile.owner;
        if (!missile.IsTangible() && missile.timeSinceSpawn > .2f && (owner == null || (FastMath.OutOfRange(owner.GlobalPosition(), missile.GlobalPosition(), 30f)
            && Vector3.Dot(owner.GlobalPosition() - missile.GlobalPosition(), missile.rb.velocity) < 0f)))
            missile.SetTangible(tangible: true);
        if (!fins && missile.timeSinceSpawn > .08f) { missile.DeployFins(); fins = true; }
        float dt = Time.fixedDeltaTime;
        if (former != null) LookAgain();
        if (optical && targetUnit != null && aim != null && Time.timeSinceLevelLoad - looked > .1f && !Sees(aim, KeepCone)) LoseSight();
        var target = targetUnit;
        if (lure != null && lure.transform != null) known = lure.transform.position.ToGlobalPosition();      // decoyed: it follows the flare
        if (target != null && !target.disabled && aim != null)
        {
            if (Time.timeSinceLevelLoad - looked > .1f)
            {
                looked = Time.timeSinceLevelLoad;
                seen = !Physics.Linecast(transform.position, aim.position + Vector3.up, out _, PhysicsLayers.StaticsMask);
            }
            if (seen)
            {
                known = aim.GlobalPosition();
                velocity = target.rb != null ? target.rb.velocity : Vector3.zero;
            }
            else
            {
                var track = missile.NetworkHQ != null ? missile.NetworkHQ.GetKnownPosition(target) : null;
                if (track.HasValue) known = track.Value; else known += velocity * dt;
            }
            accel = Vector3.ClampMagnitude(Vector3.Lerp(accel, (velocity - previous) / dt, .2f), 90f);
            previous = velocity;
        }
        else { known += velocity * dt; accel = Vector3.zero; }

        var from = missile.GlobalPosition();
        Vector3 own = missile.rb.velocity;
        float speed = Mathf.Max(own.magnitude, 80f);
        Vector3 rel = known - from;
        float range = rel.magnitude;
        if (range < 1f) return;
        if (surface && range > 500f) rel += Vector3.up * Mathf.Min(range * .07f, 150f);
        Vector3 relative = velocity - own;
        float closing = Mathf.Max(-Vector3.Dot(relative, rel / rel.magnitude), speed * .5f);
        float t = Mathf.Min(rel.magnitude / Mathf.Max(closing, 100f), 8f);
        Vector3 want;
        if (missile.timeSinceSpawn < .35f || own.magnitude < 120f) want = (rel + velocity * t).normalized;
        else
        {
            Vector3 miss = rel + relative * t + accel * (.5f * t * t);
            Vector3 along = own / speed;
            Vector3 turn = 4f * (miss - Vector3.Dot(miss, along) * along) / Mathf.Max(t * t, .05f) + Vector3.up * 9.81f;
            turn -= Vector3.Dot(turn, along) * along;
            want = (own + turn * Mathf.Min(t * .35f, 1f)).normalized;
        }
        missile.SetAimpoint(from + want * Mathf.Clamp(range, 50f, 5000f), velocity);
    }
}

