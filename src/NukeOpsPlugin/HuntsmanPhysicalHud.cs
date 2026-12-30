using NuclearOption.PhysicalHUD;
using UnityEngine;
using TMPro;
namespace NukeOps.NX
{
    // Native markers use screen pixels, whereas the ARGUS guidance canvas uses centred reference units.
    // Keep the existing independent canvas for custom cues. Never manipulate physical HUD renderers.
    internal static class HuntsmanPhysicalHud
    {
        internal static bool Active {
            get {
                var mode=SceneSingleton<HUDModeManager>.i;
                var root=SceneSingleton<PhysicalHUDRoot>.i;
                return mode && mode.IsPhysical3D && root && root.isActiveAndEnabled;
            }
        }
        internal static float TextScale => Active ? PhysicalHUDScaling.TextFactor : 1f;
        internal static float IconScale => Active ? PhysicalHUDScaling.UnitIconFactor : 1f;
        internal static float BearingCos => Active && PlayerSettings.hmdBearingAngle>0f
            ? Mathf.Cos(PlayerSettings.hmdBearingAngle*Mathf.Deg2Rad) : .91f;
        static readonly System.Reflection.FieldInfo target=HarmonyLib.AccessTools.Field(typeof(PhysicalHMDCenter),"cachedTarget");
        static readonly System.Reflection.FieldInfo info=HarmonyLib.AccessTools.Field(typeof(PhysicalHMDCenter),"targetInfo");
        internal static bool NativeIdentity(Unit unit)
        {
            if(!Active) return false;
            var hmd=SceneSingleton<PhysicalHMDCenter>.i;
            return hmd && hmd.isActiveAndEnabled && ReferenceEquals(target?.GetValue(hmd),unit)
                && info?.GetValue(hmd) is TMP_Text text && text && text.isActiveAndEnabled && !string.IsNullOrEmpty(text.text);
        }
        internal static bool TryMarker(Unit unit, Camera camera, out Vector2 pixel)
        {
            pixel=default;
            if(!Active) return false;
            var manager=PhysicalHUDMarkerManager.i;
            if(!manager || !manager.isActiveAndEnabled || !manager.TryGetMarker(unit,out var data)) return false;
            pixel=data.screenPos;
            return camera.pixelRect.Contains(pixel);
        }
        // Set the instance anchors before the game caches both HUD and visor docking poses.
        internal static void Apply(HarmonyLib.Harmony harmony)
        {
            harmony.Patch(HarmonyLib.AccessTools.Method(typeof(PhysicalHUDAppManager), "Initialize", new[]{typeof(Aircraft)}),
                prefix:new HarmonyLib.HarmonyMethod(typeof(HuntsmanPhysicalHud), nameof(PlaceInstruments)));
            VisorRangeScale.Apply(harmony);
        }
        static void PlaceInstruments(PhysicalHUDAppManager __instance, Aircraft __0)
        {
            if (!__0 || !NxOwn.Is(__0)) return;
            VisorRangeScale.Column(__instance);
            int moved=0;
            foreach (var app in __instance.GetComponentsInChildren<PhysicalHUDApp>(true))
            {
                if (!(app is PhysicalWeaponIndicator) && !(app is PhysicalCounterMeasureIndicator)) continue;
                var t=app.transform;
                var p=t.localPosition;
                if (!Mathf.Approximately(p.y,-17f)) continue;
                p.y=11f;
                t.localPosition=p;
                moved++;
            }
            if (moved>0) Plugin.Log.LogInfo($"Huntsman HUD raised {moved} lower indicators before visor docking");
        }
        static PhysicalHUDAppManager last;
        static float checkAt;
        internal static void CheckStartup(Aircraft own)
        {
            var apps = SceneSingleton<PhysicalHUDAppManager>.i;
            if(!apps || !own || apps.Aircraft != own || !Active) return;
            if(last!=apps){last=apps;checkAt=Time.time+2f;}
            if(Time.time<checkAt || apps.Apps==null) return;
            checkAt=Time.time+1f;
            foreach(var app in apps.Apps)
            {
                if(!(app is PhysicalLoadingScreen loading) || !loading.isActiveAndEnabled || loading.IsPlaying) continue;
                var label=loading.GetComponentInChildren<TMP_Text>(true);
                if(!label || label.text==null || !label.text.Contains("VeryLongAndVeryCoolAppName")) continue;
                loading.gameObject.SetActive(false);
                Plugin.Log.LogInfo("Huntsmen hid inactive stock instrument loading placeholder");
            }
        }
        internal static bool HasNotch()
        {
            if(!Active) return false;
            var view=PhysicalThreatDisplayOverlay.Instance;
            if(!view || !view.isActiveAndEnabled) return false;
            var t=view.transform;
            for(int i=0;i<t.childCount;i++){
                var child=t.GetChild(i);
                if(child.gameObject.activeInHierarchy && child.name.StartsWith("NotchIndicator_",System.StringComparison.Ordinal))return true;
            }
            return false;
        }
    }
}

