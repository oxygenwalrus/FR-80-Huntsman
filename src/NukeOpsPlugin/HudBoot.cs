using System.Collections.Generic;
using Cysharp.Threading.Tasks;
using NuclearOption.PhysicalHUD;
using UnityEngine;

namespace NukeOps.NX
{
    // The game's helmet display start-up for the Huntsman (director 2026-12-31: "there is a startup animation for hmd icons in the base game we need to add").
    // The stock cockpit screens' BootHandler does this and ours do not have one: taken on the ground, the helmet display stays dark until the first throttle,
    // then PhysicalLoadingScreen.PlayStartupAnimation builds it up as in a stock jet (the animation turns the overlays and visor docking back on itself).
    internal sealed class HudBoot : MonoBehaviour
    {
        const float AfterChecks = 4f;       // with our 10 s cockpit checks running, start late enough that both end together
        Aircraft aircraft;
        PhysicalLoadingScreen loading;
        GameObject hmd, centre;
        float born, throttleAt = -1f;
        bool hidden;

        internal static void Attach(Aircraft ac)
        {
            if (ac == null || !GameManager.IsLocalAircraft(ac) || ac.GetComponent<HudBoot>() != null) return;
            var boot = ac.gameObject.AddComponent<HudBoot>();
            boot.aircraft = ac;
            boot.born = Time.time;
        }

        void LateUpdate()      // after the pilot's inputs are in, as HuntsmenStartup reads them
        {
            if (aircraft == null || aircraft.disabled) { Destroy(this); return; }
            if (!hidden) { Hide(); return; }
            NoBackups();
            // Moving off without a throttle input (carried, catapulted, thrown): never fly with a dark helmet.
            if (aircraft.rb != null && aircraft.rb.velocity.sqrMagnitude > 400f) { Destroy(this); return; }
            if (throttleAt < 0f)
            {
                if (aircraft.GetInputs().throttle > 0f) throttleAt = Time.time;
                return;
            }
            bool checks = Plugin.StartupChecks != null && Plugin.StartupChecks.Value;
            if (Time.time - throttleAt >= (checks ? AfterChecks : 0f)) Play();
        }

        void Hide()
        {
            var mode = SceneSingleton<HUDModeManager>.i;
            var root = SceneSingleton<PhysicalHUDRoot>.i;
            var apps = SceneSingleton<PhysicalHUDAppManager>.i;
            var cameras = SceneSingleton<CameraStateManager>.i;
            var h = SceneSingleton<PhysicalHMDCenter>.i;
            var c = SceneSingleton<PhysicalHUDCenter>.i;
            if (mode == null || root == null || apps == null || apps.Aircraft != aircraft || root.LoadingScreen == null || h == null || c == null
                || !aircraft.IsLanded())
            {
                if (Time.time - born > 3f) Destroy(this);       // air start, flat HUD or no physical HUD: nothing to start
                return;
            }
            if (!mode.IsPhysical3D || cameras == null || cameras.currentState != cameras.cockpitState) { Destroy(this); return; }
            loading = root.LoadingScreen; hmd = h.gameObject; centre = c.gameObject;
            apps.SetVisorDockingAllowed(false);
            hmd.SetActive(false);
            centre.SetActive(false);
            loading.gameObject.SetActive(false);
            hidden = true;
        }

        // With its physical apps off, the game counts them as missing and switches the flat HUD's copies on (HUDAppManager.EvaluateGranularFallback).
        // Keep those off while dark; the game's own check sorts them out again once the display is back.
        static void NoBackups()
        {
            var flat = SceneSingleton<HUDAppManager>.i;
            var physical = SceneSingleton<PhysicalHUDAppManager>.i;
            if (flat == null || physical == null || physical.Apps == null) return;
            var covered = new HashSet<System.Type>();
            foreach (var app in physical.Apps)
                if (app != null && app.SupportedLegacyTypes != null)
                    foreach (var type in app.SupportedLegacyTypes) covered.Add(type);
            foreach (var app in flat.GetComponentsInChildren<HUDApp>(true))
                if (app.gameObject.activeSelf && covered.Contains(app.GetType())) app.gameObject.SetActive(false);
        }

        static void Recheck()
        {
            var flat = SceneSingleton<HUDAppManager>.i;
            if (flat != null) flat.EvaluateGranularFallback();
        }

        void Show()
        {
            if (hmd != null) hmd.SetActive(true);
            if (centre != null) centre.SetActive(true);
        }

        void Play()
        {
            Show();
            if (loading != null)
            {
                loading.gameObject.SetActive(true);
                loading.PlayStartupAnimation(loading.destroyCancellationToken).Forget();
                Plugin.Log.LogInfo("Huntsman helmet display start-up playing");
            }
            Recheck();
            hidden = false;
            Destroy(this);
        }

        // Left before the throttle (ejected, respawned, moved off): give the game's display back as it was.
        void OnDestroy()
        {
            if (!hidden) return;
            Show();
            var apps = SceneSingleton<PhysicalHUDAppManager>.i;
            if (apps != null) apps.SetVisorDockingAllowed(true);
            if (loading != null) loading.gameObject.SetActive(false);
            Recheck();
        }
    }
}
