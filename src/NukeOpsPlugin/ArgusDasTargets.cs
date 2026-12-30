// Target registry, water source, solid classifier and instanced batching adapted from
// Astervolans' NO-VISR 1.0.3 (MIT, see DasAssets/NOTICE.txt), extended for Huntsman
// TALOS/HADES/ARGUS tactical silhouette fusion and NOMNOM Policy 4 fair play.
using System;
using System.Collections.Generic;
using System.Reflection;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

namespace NukeOps.NX
{
    internal sealed class ArgusDasTargets : IDisposable
    {
        // --- Solid material & own-aircraft glass classifier (adapted from NO-VISR SolidClassifier) ---
        static readonly string[] TransparentShaderMarkers =
        {
            "transparent", "glass", "smoke", "cloud", "particle", "sprite", "decal", "flare", "glow", "beam",
            "laser", "tracer", "hologram", "water", "ocean", "skybox", "fog", "volume", "halo", "lightcard",
            "lightdecal", "lightcone", "fade", "additive", "multiply", "alphablend", "vfx", "fx/", "afterburner",
            "exhaust", "propblur", "windshield", "refract", "distort", "shockwave", "grassblocker", "invisible",
            "trail", "ribbon", "billboard", "heathaze", "heatshimmer", "heatdistort", "shimmer", "haze", "plume", "flame"
        };
        static readonly string[] TransparentMaterialMarkers =
        {
            "grassblocker", "lightblocker", "lightcard", "lightcone", "lightdecal", "invisible", "shadowonly",
            "windshield", "canopyglass", "cockpitglass", "heathaze", "heatshimmer", "heatdistort",
            "afterburner", "exhaust", "plume", "flame"
        };
        static readonly string[] OwnGlassMarkers = { "glass", "windshield", "windscreen", "visor", "hologram", "hud" };
        static readonly string[] OwnFrameAllowMarkers = { "frame", "strut", "brace", "hinge", "trim", "rail", "seal" };
        static readonly string[] TransparentKeywords =
        {
            "_SURFACE_TYPE_TRANSPARENT", "_ALPHABLEND_ON", "_ALPHAPREMULTIPLY_ON",
            "_ALPHAMODULATE_ON", "_FADING_ON", "_SOFTPARTICLES_ON", "SOFTPARTICLES_ON"
        };

        readonly Dictionary<Material, bool> solidCache = new Dictionary<Material, bool>(512);
        readonly Dictionary<Material, bool> doubleSidedCache = new Dictionary<Material, bool>(512);

        static bool ContainsAny(string value, string[] markers)
        {
            if (string.IsNullOrEmpty(value)) return false;
            for (int i = 0; i < markers.Length; i++)
                if (value.IndexOf(markers[i], StringComparison.OrdinalIgnoreCase) >= 0) return true;
            return false;
        }

        internal static bool IsGlassName(string name)
            => ContainsAny(name, OwnGlassMarkers) && !ContainsAny(name, OwnFrameAllowMarkers);

        internal bool IsSolid(Material mat)
        {
            if (mat == null) return false;
            if (solidCache.TryGetValue(mat, out bool v)) return v;
            bool ok = ComputeSolid(mat, false);
            if (solidCache.Count > 4096) solidCache.Clear();
            solidCache[mat] = ok;
            return ok;
        }

        internal bool IsDoubleSided(Material mat)
        {
            if (mat == null) return false;
            if (doubleSidedCache.TryGetValue(mat, out bool v)) return v;
            bool ds = false;
            try
            {
                if (mat.HasProperty("_Cull") && mat.GetFloat("_Cull") < .5f) ds = true;
                else if (mat.HasProperty("_DoubleSidedEnable") && mat.GetFloat("_DoubleSidedEnable") > .5f) ds = true;
                else if (mat.IsKeywordEnabled("_DOUBLESIDED_ON")) ds = true;
            }
            catch { ds = false; }
            if (doubleSidedCache.Count > 4096) doubleSidedCache.Clear();
            doubleSidedCache[mat] = ds;
            return ds;
        }

        static bool ComputeSolid(Material mat, bool allowPreGeo)
        {
            try
            {
                if (mat.shader == null) return false;
                int q = mat.renderQueue;
                if (q < (allowPreGeo ? 0 : 2000) || q >= 3000) return false;
                string tag = mat.GetTag("RenderType", false, string.Empty);
                if (!string.IsNullOrEmpty(tag) &&
                    (tag.IndexOf("transparent", StringComparison.OrdinalIgnoreCase) >= 0 ||
                     tag.IndexOf("overlay", StringComparison.OrdinalIgnoreCase) >= 0 ||
                     (allowPreGeo && tag.IndexOf("background", StringComparison.OrdinalIgnoreCase) >= 0)))
                    return false;
                if (ContainsAny(mat.shader.name, TransparentShaderMarkers)) return false;
                if (ContainsAny(mat.name, TransparentMaterialMarkers)) return false;
                if (mat.HasProperty("_Surface") && mat.GetFloat("_Surface") > .5f) return false;
                if (mat.HasProperty("_Mode") && mat.GetFloat("_Mode") > 1.5f) return false;
                for (int i = 0; i < TransparentKeywords.Length; i++)
                    if (mat.IsKeywordEnabled(TransparentKeywords[i])) return false;
                if (mat.HasProperty("_ZWrite") && mat.GetFloat("_ZWrite") < .5f) return false;
                if (mat.HasProperty("_DstBlend") && mat.GetFloat("_DstBlend") > .5f) return false;
                return true;
            }
            catch { return false; }
        }

        // --- Water source (adapted from NO-VISR WaterSource) ---
        static readonly FieldInfo WaterPlaneField = typeof(LevelInfo).GetField("waterPlane", BindingFlags.Instance | BindingFlags.NonPublic);
        LevelInfo resolvedLevel;
        Mesh waterMesh, waterProxy;
        Transform waterTransform;
        bool waterResolved, waterUsingProxy;

        internal bool TryGetWater(Camera cam, out Mesh mesh, out Matrix4x4 matrix)
        {
            var level = NetworkSceneSingleton<LevelInfo>.i;
            if (level != resolvedLevel) { resolvedLevel = level; waterResolved = false; waterMesh = null; waterTransform = null; }
            if (!waterResolved && level != null) ResolveWater(level);
            if (!waterUsingProxy && waterMesh != null && waterTransform != null)
            {
                mesh = waterMesh;
                matrix = waterTransform.localToWorldMatrix;
                return true;
            }
            if (waterProxy == null) waterProxy = CreateWaterQuad();
            float span = 80000f;
            var p = cam.transform.position;
            mesh = waterProxy;
            matrix = Matrix4x4.TRS(new Vector3(p.x, Datum.LocalSeaY, p.z), Quaternion.identity, new Vector3(span, 1f, span));
            return true;
        }

        void ResolveWater(LevelInfo level)
        {
            waterResolved = true;
            waterUsingProxy = true;
            try
            {
                var wp = WaterPlaneField?.GetValue(level) as Transform;
                if (TryWaterTransform(wp)) return;
                if (level.ocean != null && TryWaterHierarchy(level.ocean.transform)) return;
                if (TryWaterHierarchy(level.transform)) return;
            }
            catch (Exception e) { Quiet.Note("Visor: the map's water was not found, a plain sheet is used", e); }
        }

        bool TryWaterTransform(Transform t)
        {
            if (t == null) return false;
            var r = t.GetComponent<MeshRenderer>() ?? t.GetComponentInChildren<MeshRenderer>(true);
            return TryWaterRenderer(r);
        }

        bool TryWaterHierarchy(Transform root)
        {
            if (root == null) return false;
            MeshRenderer best = null;
            float bestScore = 0f;
            foreach (var r in root.GetComponentsInChildren<MeshRenderer>(true))
            {
                if (r == null) continue;
                float score = r.gameObject.layer == PhysicsLayers.Water ? 6f : 0f;
                var mats = r.sharedMaterials;
                for (int i = 0; mats != null && i < mats.Length; i++)
                {
                    var s = mats[i]?.shader?.name;
                    if (!string.IsNullOrEmpty(s) &&
                        (s.IndexOf("water", StringComparison.OrdinalIgnoreCase) >= 0 ||
                         s.IndexOf("ocean", StringComparison.OrdinalIgnoreCase) >= 0))
                    { score += 5f; break; }
                }
                if (score <= 0f) continue;
                if (Mathf.Abs(r.bounds.center.y - Datum.LocalSeaY) < 5f) score += 2f;
                if (r.bounds.extents.magnitude > 5000f) score += 2f;
                if (score > bestScore) { bestScore = score; best = r; }
            }
            return TryWaterRenderer(best);
        }

        bool TryWaterRenderer(MeshRenderer r)
        {
            if (r == null) return false;
            var mf = r.GetComponent<MeshFilter>();
            if (mf == null || mf.sharedMesh == null) return false;
            waterMesh = mf.sharedMesh;
            waterTransform = r.transform;
            waterUsingProxy = false;
            return true;
        }

        static Mesh CreateWaterQuad()
        {
            var m = new Mesh { name = "Huntsmen DAS Water Proxy", hideFlags = HideFlags.HideAndDontSave };
            m.vertices = new[] { new Vector3(-.5f, 0, -.5f), new Vector3(.5f, 0, -.5f), new Vector3(.5f, 0, .5f), new Vector3(-.5f, 0, .5f) };
            m.triangles = new[] { 0, 1, 2, 0, 2, 3 };
            m.RecalculateBounds();
            return m;
        }

        // --- Fair-play tracked unit cache & instanced batching ---
        struct PartEntry
        {
            public Renderer Renderer;
            public MeshFilter Filter;
            public int Submesh;
            public bool DoubleSided;
            public bool Skinned;
            public LodPick Lod;         // null: not part of a level of detail
            public int Levels;          // the levels it belongs to, one bit each
        }

        // The level of detail the game itself shows at this size on screen, so one shape is drawn per unit and not all its levels at once.
        // Past the last level, where the game stops drawing, the last one stays: a silhouette is there to be seen.
        sealed class LodPick
        {
            public LODGroup Group;
            public float[] Heights;
            public int Now;
            public void Update(Vector3 camPos, float perMetre)
            {
                Now = 1;
                if (Group == null) return;
                var t = Group.transform;
                var s = t.lossyScale;
                float size = Group.size * Mathf.Max(Mathf.Abs(s.x), Mathf.Max(Mathf.Abs(s.y), Mathf.Abs(s.z)));
                float height = size * perMetre / Mathf.Max(.1f, Vector3.Distance(t.TransformPoint(Group.localReferencePoint), camPos));
                int level = 0;
                while (level < Heights.Length - 1 && height < Heights[level]) level++;
                Now = 1 << level;
            }
        }

        sealed class TrackedUnit
        {
            public Unit Unit;
            public int BaseSurface;
            public readonly List<PartEntry> Parts = new List<PartEntry>(16);
            public readonly List<LodPick> Lods = new List<LodPick>(1);
        }

        struct BatchKey : IEquatable<BatchKey>
        {
            public Mesh Mesh;
            public int Submesh;
            public int Surface;
            public bool DoubleSided;
            public bool Equals(BatchKey o) => ReferenceEquals(Mesh, o.Mesh) && Submesh == o.Submesh && Surface == o.Surface && DoubleSided == o.DoubleSided;
            public override bool Equals(object o) => o is BatchKey k && Equals(k);
            public override int GetHashCode() => (((Mesh != null ? Mesh.GetInstanceID() : 0) * 397 ^ Submesh) * 31 ^ Surface) * 2 ^ (DoubleSided ? 1 : 0);
        }

        sealed class Batch
        {
            public BatchKey Key;
            public Matrix4x4[] Matrices = new Matrix4x4[64];
            public int Count;
            public void Add(Matrix4x4 m)
            {
                if (Count == Matrices.Length) Array.Resize(ref Matrices, Math.Min(1023, Matrices.Length * 2));
                if (Count < 1023) Matrices[Count++] = m;
            }
        }

        struct DirectDraw
        {
            public Renderer Renderer;
            public int Submesh;
            public int Surface;
            public bool DoubleSided;
        }

        readonly Dictionary<Unit, TrackedUnit> cache = new Dictionary<Unit, TrackedUnit>(128);
        readonly List<TrackedUnit> activeUnits = new List<TrackedUnit>(128);
        readonly List<Unit> staleUnits = new List<Unit>(32);
        readonly HashSet<Unit> lockedSet = new HashSet<Unit>();
        readonly HashSet<Unit> inboundSet = new HashSet<Unit>();
        readonly HashSet<Renderer> seenRenderers = new HashSet<Renderer>();
        readonly List<Material> matScratch = new List<Material>(8);
        readonly List<Renderer> renScratch = new List<Renderer>(32);
        readonly List<LODGroup> lodScratch = new List<LODGroup>(4);
        readonly Dictionary<Renderer, (LodPick pick, int levels)> lodOf = new Dictionary<Renderer, (LodPick, int)>(64);
        readonly Dictionary<BatchKey, Batch> batches = new Dictionary<BatchKey, Batch>(128);
        readonly List<Batch> activeBatches = new List<Batch>(128);
        readonly List<DirectDraw> directDraws = new List<DirectDraw>(32);
        readonly Plane[] frustum = new Plane[6];
        float nextScan;
        const float MaxRange = 42000f;

        // --- Friendly airbase structures ---
        // Static meshes, not units. A spare rendering-layer bit marks them, so Unity still culls and
        // picks LODs; no per-frame list. Hostile and neutral bases stay plain, as in NO-VISR's limited mode.
        internal const uint FriendlyBaseLayer = 1u << 27;
        readonly List<(Airbase airbase, List<Renderer> parts)> bases = new List<(Airbase, List<Renderer>)>();
        LevelInfo basesLevel;
        float nextBaseCheck;
        int baseScans;
        bool anyFriendlyBase;

        internal bool TagFriendlyAirbases(float now)
        {
            var level = NetworkSceneSingleton<LevelInfo>.i;
            if (level != basesLevel) { ClearBases(); basesLevel = level; }
            if (level == null) return false;
            if (now < nextBaseCheck) return anyFriendlyBase;
            nextBaseCheck = now + 5f;
            // Scene search: twice per level (the second catches late spawns), again only while none is found.
            if (baseScans < 2 || bases.Count == 0) { ScanBases(); baseScans++; }
            FactionHQ hq = null;
            try { GameManager.GetLocalHQ(out hq); } catch { }
            anyFriendlyBase = false;
            for (int i = 0; i < bases.Count; i++)
            {
                var (airbase, parts) = bases[i];
                bool friendly = airbase != null && hq != null && hq.faction != null &&
                    airbase.CurrentHQ != null && airbase.CurrentHQ.faction == hq.faction;
                anyFriendlyBase |= friendly;
                Mark(parts, friendly);
            }
            return anyFriendlyBase;
        }

        void ScanBases()
        {
            foreach (var entry in bases) Mark(entry.parts, false);
            bases.Clear();
            foreach (var airbase in Object.FindObjectsOfType<Airbase>())
            {
                var parts = new List<Renderer>();
                foreach (var r in airbase.GetComponentsInChildren<MeshRenderer>(true))
                {
                    if (r.GetComponentInParent<Unit>() != null) continue;
                    var size = r.bounds.size;
                    // Runways, aprons and roads keep the terrain look.
                    if (size.y < .75f || (size.y < 1.8f && Mathf.Max(size.x, size.z) > 10f)) continue;
                    parts.Add(r);
                }
                if (parts.Count > 0) bases.Add((airbase, parts));
            }
        }

        static void Mark(List<Renderer> parts, bool friendly)
        {
            for (int i = 0; i < parts.Count; i++)
            {
                var r = parts[i];
                if (r == null) continue;
                if (friendly) r.renderingLayerMask |= FriendlyBaseLayer;
                else r.renderingLayerMask &= ~FriendlyBaseLayer;
            }
        }

        void ClearBases()
        {
            foreach (var entry in bases) Mark(entry.parts, false);
            bases.Clear();
            nextBaseCheck = 0f;
            baseScans = 0;
            anyFriendlyBase = false;
        }

        internal void Reset()
        {
            ClearBases();
            basesLevel = null;
            cache.Clear();
            activeUnits.Clear();
            staleUnits.Clear();
            batches.Clear();
            activeBatches.Clear();
            directDraws.Clear();
            solidCache.Clear();
            doubleSidedCache.Clear();
            nextScan = 0f;
        }

        void RefreshUnits(Aircraft own, FactionHQ localHq, Faction localFaction, float now)
        {
            if (now < nextScan) return;
            nextScan = now + .25f;
            activeUnits.Clear();
            var all = UnitRegistry.allUnits;
            if (all == null) return;
            int n = all.Count;
            for (int i = 0; i < n; i++)
            {
                var u = all[i];
                if (u == null || ReferenceEquals(u, own) || u.disabled || !u.gameObject.activeInHierarchy) continue;
                int baseSurf = ClassifyBase(u, localHq, localFaction);
                if (baseSurf == ArgusDasRules.SurfaceSky) continue;
                if (!cache.TryGetValue(u, out var entry))
                {
                    entry = new TrackedUnit { Unit = u };
                    CollectRenderers(u, entry);
                    cache[u] = entry;
                }
                entry.BaseSurface = baseSurf;
                if (entry.Parts.Count > 0) activeUnits.Add(entry);
            }
            if (cache.Count > activeUnits.Count + 64)
            {
                staleUnits.Clear();
                foreach (var kv in cache)
                    if (kv.Key == null || kv.Key.disabled) staleUnits.Add(kv.Key);
                for (int i = 0; i < staleUnits.Count; i++) cache.Remove(staleUnits[i]);
            }
        }

        // NOMNOM Policy 4: Friendly units are always known; hostile/neutral units MUST be tracked by localHq.
        static int ClassifyBase(Unit u, FactionHQ localHq, Faction localFaction)
        {
            FactionHQ hq = u.NetworkHQ;
            if (hq == null && u is Missile m && m.owner != null) hq = m.owner.NetworkHQ;
            if (hq == null) hq = u.MapHQ;
            bool friendly = hq != null && localFaction != null && hq.faction == localFaction;
            if (friendly) return ArgusDasRules.SurfaceFriendly;
            if (localHq == null || localHq.trackingDatabase == null) return ArgusDasRules.SurfaceSky;
            bool tracked;
            try { tracked = localHq.IsTargetBeingTracked(u); }
            catch { tracked = false; }
            if (!tracked) return ArgusDasRules.SurfaceSky;
            if (hq == null || hq.faction == null) return ArgusDasRules.SurfaceNeutral;
            if (u is Aircraft || u is Missile) return ArgusDasRules.SurfaceEnemyAir;
            return ArgusDasRules.SurfaceEnemySurface;
        }

        void CollectLevels(Component root, TrackedUnit entry)
        {
            lodScratch.Clear();
            root.GetComponentsInChildren(true, lodScratch);
            foreach (var group in lodScratch)
            {
                if (!group.enabled || entry.Lods.Exists(l => l.Group == group)) continue;
                var levels = group.GetLODs();
                if (levels.Length < 2) continue;
                var pick = new LodPick { Group = group, Heights = new float[levels.Length] };
                for (int i = 0; i < levels.Length; i++)
                {
                    pick.Heights[i] = levels[i].screenRelativeTransitionHeight;
                    if (levels[i].renderers == null) continue;
                    foreach (var r in levels[i].renderers)
                        if (r != null) lodOf[r] = (pick, lodOf.TryGetValue(r, out var had) ? had.levels | 1 << i : 1 << i);
                }
                entry.Lods.Add(pick);
            }
        }

        // Which level each group shows now; the same sum as the game's, with the player's detail setting in it.
        static float PerMetre(Camera cam) => cam.orthographic ? 1e6f
            : .5f * QualitySettings.lodBias / Mathf.Tan(cam.fieldOfView * .5f * Mathf.Deg2Rad);

        void CollectRenderers(Unit u, TrackedUnit entry)
        {
            var dst = entry.Parts;
            dst.Clear();
            entry.Lods.Clear();
            lodOf.Clear();
            seenRenderers.Clear();
            // The game moves the parts of a locally simulated aircraft out of its root (see CockpitScreens.cs).
            var ac = u as Aircraft;
            CollectLevels(u, entry);
            if (ac != null && ac.partLookup != null)
                foreach (var part in ac.partLookup)
                    if (part != null && !part.IsDetached()) CollectLevels(part, entry);
            CollectRenderers((Component)u, dst);
            if (ac != null && ac.partLookup != null)
                foreach (var part in ac.partLookup)
                    if (part != null && !part.IsDetached()) CollectRenderers((Component)part, dst);
            seenRenderers.Clear();
        }

        void CollectRenderers(Component root, List<PartEntry> dst)
        {
            renScratch.Clear();
            root.GetComponentsInChildren(true, renScratch);
            int skipMask = (1 << PhysicsLayers.Cockpit) | (1 << PhysicsLayers.Water) | (1 << PhysicsLayers.UI)
                | (1 << PhysicsLayers.HUD) | (1 << PhysicsLayers.Effects);
            for (int i = 0; i < renScratch.Count; i++)
            {
                var r = renScratch[i];
                if (r == null || !seenRenderers.Add(r) || (skipMask & (1 << r.gameObject.layer)) != 0) continue;
                bool skinned = r is SkinnedMeshRenderer;
                MeshFilter mf = skinned ? null : r.GetComponent<MeshFilter>();
                if (!skinned && (mf == null || mf.sharedMesh == null)) continue;
                matScratch.Clear();
                r.GetSharedMaterials(matScratch);
                var geometry = skinned ? ((SkinnedMeshRenderer)r).sharedMesh : mf.sharedMesh;
                if (geometry == null) continue;
                int sections = Mathf.Min(matScratch.Count,geometry.subMeshCount);
                lodOf.TryGetValue(r, out var lod);
                for (int s = 0; s < sections; s++)
                {
                    var mat = matScratch[s];
                    if (!IsSolid(mat)) continue;
                    dst.Add(new PartEntry
                    {
                        Renderer = r,
                        Filter = mf,
                        Submesh = s,
                        DoubleSided = IsDoubleSided(mat),
                        Skinned = skinned,
                        Lod = lod.pick,
                        Levels = lod.levels
                    });
                }
            }
        }

        internal void DrawUnits(CommandBuffer cmd, Camera cam, Aircraft own, bool threatOnly,
            Material[] cullBack, Material[] cullOff)
        {
            if (cam == null || own == null || cullBack == null || cullOff == null) return;
            FactionHQ localHq = null;
            try { GameManager.GetLocalHQ(out localHq); } catch { }
            Faction localFaction = localHq != null ? localHq.faction : null;
            RefreshUnits(own, localHq, localFaction, Time.unscaledTime);

            var bus = TalosBus.Local;
            Unit engaged = null, masked = null, isolated = null;
            if (bus != null && bus.Owns(own))
            {
                var t = bus.Talos;
                engaged = t.Engaged.Unit;
                masked = t.Masked.Unit;
                isolated = t.Isolation ? t.Isolated.Unit : null;
            }
            lockedSet.Clear();
            var targetList = own.weaponManager?.GetTargetList();
            if (targetList != null)
                for (int i = 0; i < targetList.Count; i++)
                    if (targetList[i] != null) lockedSet.Add(targetList[i]);
            var filter = TalosIsolation.ContactMode();

            // Missiles the game's own warning system reports as coming at this aircraft.
            inboundSet.Clear();
            if (bus != null && bus.Owns(own))
                for (int i = 0; i < bus.Talos.Count; i++)
                {
                    var threat = bus.Threat(i);
                    if (threat.IsMissile) inboundSet.Add(threat.Unit);
                }
            // Hades only takes missiles from the same warnings, but the list above keeps just the worst sixteen.
            if (engaged != null) inboundSet.Add(engaged);
            if (masked != null) inboundSet.Add(masked);

            GeometryUtility.CalculateFrustumPlanes(cam, frustum);
            var camPos = cam.transform.position;
            float maxSq = MaxRange * MaxRange, perMetre = PerMetre(cam);

            for (int i = 0; i < activeBatches.Count; i++) activeBatches[i].Count = 0;
            activeBatches.Clear();
            directDraws.Clear();

            for (int i = 0; i < activeUnits.Count; i++)
            {
                var entry = activeUnits[i];
                var u = entry.Unit;
                if (u == null || u.disabled || !u.gameObject.activeInHierarchy) continue;
                if (!TalosIsolation.Visible(filter, bus, u, lockedSet.Contains(u))) continue;
                int surf = ArgusDasRules.PromoteSurface(
                    entry.BaseSurface,
                    ReferenceEquals(u, engaged),
                    ReferenceEquals(u, masked),
                    ReferenceEquals(u, isolated),
                    lockedSet.Contains(u),
                    false,
                    threatOnly,
                    inboundSet.Contains(u));
                if (surf == ArgusDasRules.SurfaceEnemyAir && u is Missile && ArgusVisor.PlumeFlash)
                    surf = ArgusDasRules.SurfaceMissilePlume;
                if (surf < ArgusDasRules.SurfaceFriendly || surf >= cullBack.Length) continue;
                if ((u.transform.position - camPos).sqrMagnitude > maxSq) continue;

                var parts = entry.Parts;
                for (int l = 0; l < entry.Lods.Count; l++) entry.Lods[l].Update(camPos, perMetre);
                for (int p = 0; p < parts.Count; p++)
                {
                    var part = parts[p];
                    if (part.Lod != null && (part.Levels & part.Lod.Now) == 0) continue;
                    var r = part.Renderer;
                    if (r == null || !r.enabled || r.forceRenderingOff || !r.gameObject.activeInHierarchy) continue;
                    if (!GeometryUtility.TestPlanesAABB(frustum, r.bounds)) continue;
                    if (part.Skinned)
                    {
                        directDraws.Add(new DirectDraw { Renderer = r, Submesh = part.Submesh, Surface = surf, DoubleSided = part.DoubleSided });
                        continue;
                    }
                    var mesh = part.Filter != null ? part.Filter.sharedMesh : null;
                    if (mesh == null) continue;
                    var key = new BatchKey { Mesh = mesh, Submesh = part.Submesh, Surface = surf, DoubleSided = part.DoubleSided };
                    if (!batches.TryGetValue(key, out var batch))
                    {
                        batch = new Batch { Key = key };
                        batches[key] = batch;
                    }
                    if (batch.Count == 0) activeBatches.Add(batch);
                    batch.Add(r.localToWorldMatrix);
                }
            }

            // Inbound missiles come from the game's own warnings, which can know one before the faction tracks it.
            foreach (var missile in inboundSet)
                DrawSpecialIfMissing(missile, ReferenceEquals(missile, engaged) ? ArgusDasRules.SurfaceHadesEngaged :
                    ReferenceEquals(missile, masked) ? ArgusDasRules.SurfaceHadesMasked :
                    ArgusVisor.PlumeFlash ? ArgusDasRules.SurfaceMissilePlume : ArgusDasRules.SurfaceEnemyAir, camPos, maxSq, perMetre);
            // An emitter stays isolated for a while after contact is lost. Its true position is only shown while it is tracked.
            if (isolated != null && ClassifyBase(isolated, localHq, localFaction) != ArgusDasRules.SurfaceSky)
                DrawSpecialIfMissing(isolated, ArgusDasRules.SurfaceIsolatedEmitter, camPos, maxSq, perMetre);

            for (int i = 0; i < activeBatches.Count; i++)
            {
                var b = activeBatches[i];
                if (b.Count <= 0) continue;
                var mat = (b.Key.DoubleSided ? cullOff : cullBack)[b.Key.Surface];
                if (mat != null && b.Key.Mesh != null && (uint)b.Key.Submesh < (uint)b.Key.Mesh.subMeshCount) cmd.DrawMeshInstanced(b.Key.Mesh, b.Key.Submesh, mat, 0, b.Matrices, b.Count);
            }
            for (int i = 0; i < directDraws.Count; i++)
            {
                var d = directDraws[i];
                var mat = (d.DoubleSided ? cullOff : cullBack)[d.Surface];
                if (mat == null || d.Renderer == null) continue;
                var geometry = d.Renderer is SkinnedMeshRenderer skin ? skin.sharedMesh : d.Renderer.GetComponent<MeshFilter>()?.sharedMesh;
                if (geometry != null && (uint)d.Submesh < (uint)geometry.subMeshCount) cmd.DrawRenderer(d.Renderer, mat, d.Submesh, 0);
            }
        }

        void DrawSpecialIfMissing(Unit u, int surf, Vector3 camPos, float maxSq, float perMetre)
        {
            if (u == null || u.disabled || !u.gameObject.activeInHierarchy) return;
            for (int i = 0; i < activeUnits.Count; i++)
                if (ReferenceEquals(activeUnits[i].Unit, u)) return;   // the tracked units above already dealt with it
            if ((u.transform.position - camPos).sqrMagnitude > maxSq) return;
            if (!cache.TryGetValue(u, out var entry))
            {
                entry = new TrackedUnit { Unit = u, BaseSurface = surf };
                CollectRenderers(u, entry);
                cache[u] = entry;
            }
            for (int l = 0; l < entry.Lods.Count; l++) entry.Lods[l].Update(camPos, perMetre);
            for (int p = 0; p < entry.Parts.Count; p++)
            {
                var part = entry.Parts[p];
                if (part.Lod != null && (part.Levels & part.Lod.Now) == 0) continue;
                var r = part.Renderer;
                if (r == null || !r.enabled || !r.gameObject.activeInHierarchy) continue;
                if (!GeometryUtility.TestPlanesAABB(frustum, r.bounds)) continue;
                directDraws.Add(new DirectDraw { Renderer = r, Submesh = part.Submesh, Surface = surf, DoubleSided = part.DoubleSided });
            }
        }

        public void Dispose()
        {
            Reset();
            if (waterProxy != null) Object.Destroy(waterProxy);
            waterProxy = null;
        }
    }
}
