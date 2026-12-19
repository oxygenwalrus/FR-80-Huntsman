using System;
using HarmonyLib;
using UnityEngine;
using UnityEngine.UI;

namespace NukeOps.NX
{
    // Silent event surface. Keep subscriber failures separate from cockpit rendering.
    public static class ArgusFlightCues
    {
        static Action<FlightNotice> subscribers;
        static Delegate[] handlers;
        public static event Action<FlightNotice> OnNotice
        {
            add { subscribers += value; handlers = subscribers?.GetInvocationList(); }
            remove { subscribers -= value; handlers = subscribers?.GetInvocationList(); }
        }

        internal static void Emit(FlightNotice cue)
        {
            var snapshot = handlers;
            if (snapshot == null) return;
            foreach (Action<FlightNotice> handler in snapshot)
            {
                try { handler(cue); }
                catch (Exception e) { Plugin.Log.LogWarning("ARGUS flight listener: " + e); }
            }
        }
    }

    // Draw last so higher-priority visor graphics and existing cockpit warnings keep their space.
    [DefaultExecutionOrder(30100)]
    internal sealed class ArgusFlightDisplay : MonoBehaviour
    {
        TalosBus bus;
        Aircraft ac;
        ArgusFlightRules rules;
        FlightNotice notice;
        string detail;
        TextCache detailText;
        bool announced;
        readonly float[] nextEvent = new float[(int)FlightNotice.HomeFound + 1];
        ArgusNoticeView visor, panel;
        Text warning;
        Transform tab, existing;
        float nextSample, nextPanel, visorBuiltSetting;
        ArgusMode previousMode;
        bool local;

        TailHook hook;
        float retryHook;
        AccessTools.FieldRef<TailHook, bool> deployed;

        internal static void Attach(Component screen, Aircraft aircraft)
        {
            try
            {
                if (aircraft == null || screen.GetComponent<ArgusFlightDisplay>() != null) return;
                var owner = aircraft.GetComponent<TalosBus>();
                if (owner == null) return;
                var display = screen.gameObject.AddComponent<ArgusFlightDisplay>();
                display.bus = owner;
                display.ac = aircraft;
                try { display.deployed = AccessTools.FieldRefAccess<TailHook, bool>("deployed"); }
                catch (Exception) { display.deployed = null; }
            }
            catch (Exception e) { Plugin.Log.LogWarning("ARGUS flight notices unavailable: " + e); }
        }

        static void Remove(ref ArgusNoticeView label)
        {
            if (label != null) { label.gameObject.SetActive(false); Destroy(label.gameObject); }
            label = null;
        }

        void OnDisable() => Clear();

        void Clear()
        {
            Remove(ref visor);
            Remove(ref panel);
            existing = tab = null;
            warning = null;
            local = false;
            announced = false;
            Array.Clear(nextEvent, 0, nextEvent.Length);
            rules = default;
            notice = FlightNotice.None;
            nextSample = nextPanel = 0;
        }

        void Sample(ArgusState state, float now)
        {
            if (hook == null && deployed != null && now >= retryHook)
            {
                retryHook = now + 5f;
                hook = TalosBus.FindPartComponent<TailHook>(ac);
            }
            var gear = ac.gearState == LandingGear.GearState.LockedExtended ? GearPosition.Down :
                ac.gearState == LandingGear.GearState.LockedRetracted ? GearPosition.Up : GearPosition.Moving;
            bool? down = hook != null && deployed != null ? deployed(hook) : (bool?)null;
            var next = rules.Step(state.Mode, gear, down,
                state.RtbActive, state.HasDestination, now);
            if (next != notice) announced = false;
            notice = next;
            // Rebuild the detail line only when what it shows changes (the RTB line is formatted text).
            int shown = (int)next * 16 + (int)gear * 4 + (down.HasValue ? (down.Value ? 2 : 1) : 0);
            long key = next == FlightNotice.HomeFound && state.HasDestination
                ? ArgusRules.Key(shown, ArgusRules.Degrees(state.RtbHeadingDeg), (int)(state.RtbDistanceM / 100f))
                : ArgusRules.Key(shown, state.HasDestination ? 1 : 0);
            if (next == FlightNotice.None) detail = null;
            else if (!detailText.TryGet(null, key, out detail))
                detail = detailText.Store(null, key, ArgusNoticeArt.Detail(next, gear, down, state,
                    state.HasDestination ? ArgusStyle.Distance(state.RtbDistanceM) : null));
            nextSample = now + 0.1f;
            previousMode = state.Mode;
        }

        void DrawPanel(float fraction)
        {
            if (panel == null && Time.time >= nextPanel)
            {
                nextPanel = Time.time + 1f;
                var root = transform.Find("Canvas/NxHuntsmen");
                if (root == null) return;
                tab = root.Find("cw.tab");
                warning = root.Find("cw.l1")?.GetComponent<Text>();
                if (tab == null || warning == null || warning.font == null) return;
                panel = ArgusNoticeView.Create(root, warning.font, true);
                var r = panel.rectTransform;
                r.anchorMin = r.anchorMax = new Vector2(0, 1);
                r.anchoredPosition = new Vector2(640, -404);
            }
            if (panel == null) return;
            // One place per fact (director, declutter 2026-11-29): gear lives on the three gear lamps and the hook on its
            // strip chip, so the cockpit slot shows only the ARGUS mode and return-route notices.
            if (tab != null && !tab.gameObject.activeSelf && warning != null && string.IsNullOrEmpty(warning.text)
                && ArgusFlightRules.OnCockpit(notice))
                panel.Show(notice, fraction);
            else if (panel.gameObject.activeSelf) panel.gameObject.SetActive(false);
        }

        void HideVisor()
        {
            if (visor != null && visor.gameObject.activeSelf) visor.gameObject.SetActive(false);
        }

        void DrawVisor(float fraction)
        {
            var hud = SceneSingleton<FlightHud>.i;
            var center = hud != null ? hud.GetHUDCenter() : null;
            var manager = SceneSingleton<CameraStateManager>.i;
            var camera = manager != null ? manager.mainCamera : null;
            var combat = SceneSingleton<CombatHUD>.i;
            if (ArgusOptions.Compact || !TalosBus.Overlay.Value || center == null || camera == null || combat == null ||
                !combat.isActiveAndEnabled || !TalosBus.VisorAllowed() || (bus != null && bus.Defending))
            {
                HideVisor();
                return;
            }
            if (existing == null || existing.parent != center) existing = center.Find("ARGUS");
            int occupied = 0;
            if (existing != null && existing.gameObject.activeInHierarchy)
                for (int i = 0; i < existing.childCount; i++)
                    if (existing.GetChild(i).gameObject.activeSelf) occupied++;
            if (!ArgusFlightRules.Fits(occupied))
            {
                HideVisor();
                return;
            }
            if (visor == null || visor.transform.parent != center || visorBuiltSetting != ArgusStyle.VisorSetting)
            {
                Remove(ref visor);
                visorBuiltSetting = ArgusStyle.VisorSetting;
                visor = ArgusNoticeView.Create(center, ArgusStyle.VisorFont(), false);
            }
            var rect = camera.pixelRect;
            visor.transform.rotation = Quaternion.identity;
            visor.transform.position = new Vector3(rect.xMin + rect.width * 0.22f, rect.yMin + rect.height * 0.435f, 0);
            // Rendered at native VisorSize() without localScale upscaling blur.
            visor.transform.localScale = Vector3.one * (Mathf.Clamp(rect.height / 1080f, 0.7f, 2.5f)
                / Mathf.Max(0.001f, center.lossyScale.x));
            visor.Show(notice, fraction, detail);
        }

        void LateUpdate()
        {
            try
            {
                if (bus == null || ac == null || bus != TalosBus.Local || bus.State.Mode == ArgusMode.Standby)
                {
                    if (local) Clear();
                    return;
                }
                local = true;
                var state = bus.State;
                if (Time.time >= nextSample || previousMode != state.Mode) Sample(state, Time.time);
                bool caution = ArgusFlightRules.Caution(notice);
                if (!ArgusFlightRules.CanShow(notice, state))
                {
                    HideVisor();
                    if (panel != null && panel.gameObject.activeSelf) panel.gameObject.SetActive(false);
                    return;
                }
                float fraction = rules.Remaining(Time.time);
                DrawPanel(fraction);
                DrawVisor(fraction);
                if (!announced && ((visor != null && visor.isActiveAndEnabled) || (panel != null && panel.isActiveAndEnabled)))
                {
                    announced = true;
                    if (Time.time >= nextEvent[(int)notice])
                    {
                        nextEvent[(int)notice] = Time.time + (caution ? 6f : 12f);
                        ArgusFlightCues.Emit(notice);
                    }
                }
            }
            catch (Exception e)
            {
                enabled = false;
                Plugin.Log.LogWarning("ARGUS flight notices disabled: " + e);
            }
        }
    }
}
