using System;
using System.Collections.Generic;
using HarmonyLib;
using Contacts = NukeOps.NX.ArgusWheelRules.Contacts;
using UnityEngine;
using UnityEngine.UI;

namespace NukeOps.NX
{
    [DefaultExecutionOrder(29000)]
    internal sealed class TalosIsolation : MonoBehaviour
    {
        static AccessTools.FieldRef<CombatHUD, List<HUDUnitMarker>> markers;
        static HUDUnitMarker boosted;
        static Unit warningSource;
        static TalosIsolation instance;
        static bool failed;
        readonly List<(CanvasRenderer renderer, float alpha)> modified =
            new List<(CanvasRenderer renderer, float alpha)>();
        // The isolated emitter's icon is drawn above the other unit icons, below non-marker HUD widgets.
        Transform promoted, promotedParent;
        int promotedIndex;

        internal static void Apply(Harmony harmony)
        {
            markers = AccessTools.FieldRefAccess<CombatHUD, List<HUDUnitMarker>>("markers");
            var select = AccessTools.DeclaredMethod(typeof(CombatHUD), "TargetSelect", new[] { typeof(bool) });
            var priority = AccessTools.DeclaredMethod(typeof(HUDUnitMarker), nameof(HUDUnitMarker.AssessPriority));
            harmony.Patch(select, prefix: new HarmonyMethod(typeof(TalosIsolation), nameof(BeforeSelect)),
                finalizer: new HarmonyMethod(typeof(TalosIsolation), nameof(AfterSelect)));
            harmony.Patch(priority, postfix: new HarmonyMethod(typeof(TalosIsolation), nameof(AfterPriority)));
            var host = new GameObject("NukeOps_TalosIsolation") { hideFlags = HideFlags.HideAndDontSave };
            DontDestroyOnLoad(host);
            instance = host.AddComponent<TalosIsolation>();
        }

        internal static void ApplyKillCue(Harmony harmony)
        {
            var method = AccessTools.GetDeclaredMethods(typeof(MessageManager)).Find(m =>
                m.Name.StartsWith("UserCode_RpcKillMessage_", StringComparison.Ordinal) &&
                m.GetParameters() is System.Reflection.ParameterInfo[] args && args.Length == 4 &&
                args[0].ParameterType == typeof(PersistentID) && args[1].ParameterType == typeof(PersistentID) &&
                args[2].ParameterType == typeof(KillType) && args[3].ParameterType == typeof(KillCause));
            if (method == null) throw new MissingMethodException("MessageManager kill notification");
            harmony.Patch(method, postfix: new HarmonyMethod(typeof(TalosIsolation), nameof(AfterKill)));
        }

        internal static void ApplyWarningBearings(Harmony harmony)
        {
            var type = typeof(RadarWarning);
            harmony.Patch(AccessTools.DeclaredMethod(type, "RadarWarning_OnRadarWarning"),
                prefix: new HarmonyMethod(typeof(TalosIsolation), nameof(BeginWarning)),
                finalizer: new HarmonyMethod(typeof(TalosIsolation), nameof(EndWarning)));
            harmony.Patch(AccessTools.DeclaredMethod(type, "ShowDirectionalWarning"),
                postfix: new HarmonyMethod(typeof(TalosIsolation), nameof(AfterDirection)));
            var jammer = AccessTools.Inner(type, "JammingIcon");
            harmony.Patch(AccessTools.DeclaredMethod(jammer, "Position"),
                postfix: new HarmonyMethod(typeof(TalosIsolation), nameof(AfterJamPosition)));
        }

        static void BeginWarning(Aircraft.OnRadarWarning source) => warningSource = source.emitter;
        static void EndWarning() => warningSource = null;
        static bool bearingsFailed;

        static void AfterDirection(Vector3 direction)
        {
            if (bearingsFailed || warningSource == null) return;
            try { TalosBus.Local?.ReportBearing(warningSource, direction); }
            catch (Exception error) { FailBearings(error); }
        }

        static void AfterJamPosition(bool __result, Image ___image, Unit ___unit, MeshRenderer ___meshRenderer)
        {
            if (bearingsFailed || !__result || TalosBus.Local == null || !___unit) return;
            try
            {
                var cameras = SceneSingleton<CameraStateManager>.i;
                if (!cameras) return;
                if (HuntsmanPhysicalHud.Active && ___meshRenderer)
                {
                    if (___meshRenderer.enabled && ___meshRenderer.gameObject.activeInHierarchy)
                        TalosBus.Local.ReportBearing(___unit, (___unit.transform.position - cameras.transform.position).normalized);
                    return;
                }
                var camera = cameras.mainCamera;
                if (camera && ___image && ___image.enabled)
                    TalosBus.Local.ReportBearing(___unit, camera.ScreenPointToRay(___image.transform.position).direction);
            }
            catch (Exception error) { FailBearings(error); }
        }

        static void FailBearings(Exception error)
        {
            bearingsFailed = true;
            Plugin.Log.LogWarning("TALOS stock warning bearings disabled: " + error);
        }

        static bool killCueFailed;
        static void AfterKill(PersistentID killerID, KillType killedType)
        {
            if (killCueFailed) return;
            try { TalosBus.Local?.ReportKill(killerID, killedType); }
            catch (Exception error)
            {
                killCueFailed = true;
                Plugin.Log.LogWarning("ARGUS splash cue disabled: " + error);
            }
        }

        static bool Suppressed(TalosBus bus, HUDUnitMarker marker, Camera camera, Vector3 ray)
        {
            if (marker.unit == null || marker.unit.disabled || marker.image == null || !marker.image.isActiveAndEnabled)
                return false;
            Vector3 p = marker.image.transform.position;
            var direction = camera.ScreenPointToRay(p).direction;
            return TalosRules.Suppress(bus.Protected(marker.unit, marker.selected), bus.Talos.Manual,
                bus.GroundOrFriendly(marker.unit), Vector3.Dot(ray, direction) >= bus.ConeCos);
        }

        static bool Context(CombatHUD hud, out TalosBus bus, out Camera camera, out Vector3 ray)
        {
            bus = TalosBus.Local;
            camera = null;
            ray = default;
            if (failed || bus == null || hud == null || !hud.isActiveAndEnabled || !bus.Owns(hud.aircraft) || !TalosBus.VisorOn
                || !bus.Talos.Isolation || !bus.Talos.Isolated.Positioned || DynamicMap.mapMaximized) return false;
            var manager = SceneSingleton<CameraStateManager>.i;
            camera = manager != null ? manager.mainCamera : null;
            if (camera == null) return false;
            ray = (TalosBus.LocalPosition(bus.Talos.Isolated.Position) - camera.transform.position).normalized;
            return true;
        }

        // 0.35 builds physical marker inputs on the main thread, before dispatching the draw job.
        // Filter the transient input only. No persistent changes to tracking or selection.
        internal static void ApplyPhysical(Harmony harmony)
        {
            harmony.Patch(AccessTools.DeclaredMethod(typeof(NuclearOption.PhysicalHUD.PhysicalHUDMarkerManager), "SetupMarkerForUnit"),
                postfix:new HarmonyMethod(typeof(TalosIsolation), nameof(FilterPhysical)));
        }

        static int sampledFrame = -1;
        static Contacts sampledMode;
        static TalosBus sampledBus;
        static Camera sampledCamera;
        static Vector3 sampledRay;
        static bool samplingIsolation, physicalFailed;

        static void FilterPhysical(Unit __1, ref NuclearOption.PhysicalHUD.PhysicalHUDMarkerManager.MarkerInput __result)
        {
            if (physicalFailed || __result.isSelected != 0 || __result.drawState == 0 || !__1) return;
            try
            {
                if (sampledFrame != Time.frameCount)
                {
                    sampledFrame = Time.frameCount;
                    sampledMode = Contacts.All;
                    samplingIsolation = false;
                    var hud = SceneSingleton<CombatHUD>.i;
                    if (HuntsmanPhysicalHud.Active && hud && hud.isActiveAndEnabled && !hud.landingMode &&
                        !DynamicMap.mapMaximized && hud.aircraft && NxOwn.Is(hud.aircraft))
                    {
                        sampledMode = ContactMode();
                        samplingIsolation = Context(hud, out sampledBus, out sampledCamera, out sampledRay);
                    }
                }
                bool hide = !Visible(sampledMode, sampledBus, __1);
                if (!hide && samplingIsolation && sampledCamera && sampledBus)
                {
                    var direction = (__result.worldPos - sampledCamera.transform.position).normalized;
                    hide = TalosRules.Suppress(sampledBus.Protected(__1, false), sampledBus.Talos.Manual,
                        sampledBus.GroundOrFriendly(__1), Vector3.Dot(sampledRay,direction) >= sampledBus.ConeCos);
                }
                if (hide) __result.drawState = 0;
            }
            catch (Exception error)
            {
                physicalFailed = true;
                Plugin.Log.LogWarning("TALOS physical marker filtering disabled: " + error);
            }
        }

        static PilotGlass Glass
        {
            get
            {
                var hud = SceneSingleton<CombatHUD>.i;
                return hud != null && hud.aircraft != null ? hud.aircraft.GetComponent<PilotGlass>() : null;
            }
        }

        internal static Contacts ContactMode()
        {
            var bus = Glass;
            if (bus != null && (bus.LayoutSelected || bus.AutoLanding))
                return bus.Effective == PilotLayout.A2A ? Contacts.Air :
                    bus.Effective == PilotLayout.A2G ? Contacts.Surface : Contacts.All;
            if (bus != null && bus.AllContacts) return Contacts.All;
            var options = SceneSingleton<HUDOptions>.i;
            if (options == null) return Contacts.All;
            var presets = options.listModes;
            // Cockpit clicks change the buttons without updating currentMode.
            if (presets.Count > (int)HUDOptions.HUDMode.A2G)
            {
                var air = presets[(int)HUDOptions.HUDMode.A2A];
                var ground = presets[(int)HUDOptions.HUDMode.A2G];
                if (air != null && air.status) return Contacts.Air;
                if (ground != null && ground.status) return Contacts.Surface;
            }
            return Contacts.All;
        }

        internal static bool CanCycle => Glass != null;

        // The view the pilot has now. The game's own A/A and A/G buttons count while nothing was chosen here.
        internal static ArgusWheelRules.View View
        {
            get
            {
                var bus = Glass;
                if (bus != null && bus.LayoutSelected && bus.Layout == PilotLayout.LDG) return ArgusWheelRules.View.Landing;
                var mode = ContactMode();
                return mode == Contacts.Air ? ArgusWheelRules.View.Air : mode == Contacts.Surface ? ArgusWheelRules.View.Ground : ArgusWheelRules.View.All;
            }
        }

        internal static string ViewPreview => ArgusWheelRules.ViewWord(View) + " > " + ArgusWheelRules.ViewWord(ArgusWheelRules.Next(View));

        /// <summary>The one view control: the wheel, the radial menu and the view key all call this.</summary>
        internal static string CycleView()
        {
            var next = ArgusWheelRules.Next(View);
            SetView(next);
            return "VIEW: " + ArgusWheelRules.ViewWord(next);
        }

        // ALL is the automatic state: the pages follow the flight again (combat portal, landing page) and nothing is hidden.
        static void SetView(ArgusWheelRules.View view)
        {
            var bus = Glass;
            if (bus == null) return;
            bus.LayoutSelected = view != ArgusWheelRules.View.All;
            bus.AllContacts = view == ArgusWheelRules.View.All;
            bus.Layout = view == ArgusWheelRules.View.Air ? PilotLayout.A2A : view == ArgusWheelRules.View.Ground ? PilotLayout.A2G :
                view == ArgusWheelRules.View.Landing ? PilotLayout.LDG : PilotLayout.NAV;
        }

        /// <summary>Back to fully automatic, the game's own A/A and A/G buttons included (holding the view key).</summary>
        internal static void ResetView()
        {
            SetView(ArgusWheelRules.View.All);
            if (Glass != null) Glass.AllContacts = false;
        }

        internal static bool FlightPage => Glass != null && Glass.LayoutSelected && Glass.Layout == PilotLayout.NAV;

        /// <summary>Keep the flight page up while a target is locked (the combat page takes its place otherwise).</summary>
        internal static string ToggleFlightPage()
        {
            bool on = !FlightPage;
            SetView(ArgusWheelRules.View.All);
            if (on && Glass != null) Glass.LayoutSelected = true;
            return on ? "FLIGHT PAGE HELD" : "FLIGHT PAGE AUTO";
        }

        internal static bool Visible(Contacts mode, TalosBus bus, Unit unit, bool selected = false)
        {
            if (mode == Contacts.All || unit == null) return true;
            if (ArgusWheelRules.Visible(mode, unit is Aircraft,
                unit is GroundVehicle || unit is Building || unit is Ship, selected || unit is Missile)) return true;
            return bus != null && bus.Protected(unit, false);
        }

        void LateUpdate()
        {
            try
            {
                Restore();
                var hud = SceneSingleton<CombatHUD>.i;
                bool isolate = Context(hud, out var bus, out var camera, out var ray);
                var mode = hud != null && hud.isActiveAndEnabled && !hud.landingMode && !DynamicMap.mapMaximized
                    && NxOwn.Is(hud.aircraft) ? ContactMode() : Contacts.All;
                if (!isolate && mode == Contacts.All) { Demote(); return; }
                var list = markers(hud);
                var isolated = isolate ? bus.Talos.Isolated.Unit : null;
                Transform emitter = null;
                int top = -1;
                for (int i = 0; i < list.Count; i++)
                {
                    var marker = list[i];
                    if (marker.image == null) continue;
                    var icon = marker.image.transform;
                    if (isolate)
                    {
                        if (marker.unit == isolated && isolated != null) emitter = icon;
                        else top = Mathf.Max(top, icon.GetSiblingIndex()); // every marker lives in CombatHUD.iconLayer
                    }
                    bool hide = marker.image.isActiveAndEnabled && !Visible(mode, bus, marker.unit, marker.selected);
                    if (!hide && (!isolate || !Suppressed(bus, marker, camera, ray))) continue;
                    var renderer = marker.image.canvasRenderer;
                    // Leave Image.enabled under the game's control so HUD selection still uses its own rules.
                    float alpha = renderer.GetAlpha();
                    modified.Add((renderer, alpha));
                    renderer.SetAlpha(hide ? 0f : alpha * bus.DimAlpha);
                }
                Promote(emitter, top);
            }
            catch (Exception error) { Fail(error); }
        }

        void Promote(Transform icon, int top)
        {
            if (icon != promoted) Demote();
            if (icon == null || icon.parent == null) return;
            if (promoted == null)
            {
                promoted = icon;
                promotedParent = icon.parent;
                promotedIndex = icon.GetSiblingIndex();
            }
            if (top > icon.GetSiblingIndex()) icon.SetSiblingIndex(top);
        }

        void Demote()
        {
            var icon = promoted;
            promoted = null;
            if (icon == null || promotedParent == null || icon.parent != promotedParent) return;
            icon.SetSiblingIndex(Mathf.Min(promotedIndex, promotedParent.childCount - 1));
        }

        void Restore()
        {
            foreach (var (renderer, alpha) in modified)
                if (renderer != null) renderer.SetAlpha(alpha);
            modified.Clear();
        }

        void OnDisable()
        {
            Restore();
            try { Demote(); }
            catch (Exception error) { Plugin.Log.LogWarning("TALOS icon order not restored: " + error); }
        }

        static void BeforeSelect(CombatHUD __instance, bool paint)
        {
            boosted = null;
            try
            {
                if (paint || !TalosBus.ReticlePriority.Value
                    || !Context(__instance, out var bus, out var camera, out var ray)) return;
                var emitter = bus.Talos.Isolated;
                if (!emitter.Observed || emitter.Stage < ThreatStage.Track || emitter.Unit == null || emitter.Unit.disabled)
                    return;
                var selector = SceneSingleton<TargetListSelector>.i;
                var reticle = __instance.targetDesignator.gameObject;
                var station = __instance.aircraft.weaponManager?.currentWeaponStation;
                if (selector == null) return;

                HUDUnitMarker candidate = null, best = null;
                float bestPriority = float.NegativeInfinity;
                var list = markers(__instance);
                for (int i = 0; i < list.Count; i++)
                {
                    var marker = list[i];
                    if (marker.unit == null || marker.selected || marker.image == null || !marker.image.enabled
                        || !FastMath.InRange(reticle.transform.position, marker.image.transform.position, 100f)
                        || selector.CheckExclusions(marker.unit)) continue;
                    if (marker.unit == emitter.Unit) candidate = marker;
                    var ac = __instance.aircraft;
                    bool friendly = marker.unit.NetworkHQ == ac.NetworkHQ;
                    float distance;
                    if (friendly) distance = Vector3.Distance(ac.transform.position, marker.unit.transform.position);
                    else if (TalosBus.TryTrack(ac, marker.unit, out var position, out _))
                        distance = (position - ac.GlobalPosition().AsVector3()).magnitude;
                    else return;
                    float weight = 0.1f;
                    if (!friendly && marker.unit.NetworkHQ != null && station != null)
                    {
                        var opportunity = station.CalcOpportunityThreat(marker.unit.definition, ac);
                        weight = Mathf.Max(opportunity.opportunity + opportunity.threat, 0.2f);
                    }
                    float screenDistance = (reticle.transform.position - marker.image.transform.position).sqrMagnitude;
                    float priority = weight / (distance * screenDistance);
                    if (priority <= bestPriority) continue;
                    best = marker;
                    bestPriority = priority;
                }
                if (candidate != null && best != null && best != candidate && Suppressed(bus, best, camera, ray))
                    boosted = candidate;
            }
            catch (Exception error) { Fail(error); }
        }

        static void AfterPriority(HUDUnitMarker __instance, ref float __result)
        {
            if (__instance == boosted) __result = float.PositiveInfinity;
        }

        static void AfterSelect() => boosted = null;

        internal static void QuickDesignate(Aircraft aircraft, Unit unit)
        {
            try
            {
                if (failed || GameManager.gameState == GameState.Multiplayer) return;
                var hud = SceneSingleton<CombatHUD>.i;
                var selector = SceneSingleton<TargetListSelector>.i;
                if (hud == null || hud.aircraft != aircraft || selector == null || selector.CheckExclusions(unit)
                    || aircraft.weaponManager == null || aircraft.weaponManager.GetTargetList().Contains(unit)) return;
                var list = markers?.Invoke(hud);
                if (list == null) return;
                for (int i = 0; i < list.Count; i++)
                    if (list[i].unit == unit) { hud.SelectUnit(unit); break; }
            }
            catch (Exception error) { Fail(error); }
        }

        static void Fail(Exception error)
        {
            if (failed) return;
            failed = true;
            boosted = null;
            if (instance != null) instance.enabled = false;
            Plugin.Log.LogWarning("TALOS isolation disabled: " + error);
        }
    }
}
