#if NXF_ARGUS
using UnityEngine;
using UnityEngine.UI;
using Request = NukeOps.NX.ArgusDasInput.Request;

namespace NukeOps.NX
{
    internal sealed partial class ArgusWheel
    {
        enum Page { Flight, Displays, Tasks }
        enum Command { Das, View, Displays, Tasks, Cancel, Alarm, Visor, Defences,
            ZoomIn, ZoomOut, Threats, FlightPage, Back, Night, Auto, Settings }
        static readonly string[] labels = {
            "DAS VIEW", "VIEW", "DISPLAYS >", "ARGUS >", "CANCEL", "HUSH ALARM", "VISOR ON/OFF", "AUTO DEFENCES",
            "ZOOM IN", "ZOOM OUT", "TAC FILTER", "FLIGHT PAGE", "BACK", "DAS NIGHT", "DAS AUTO", "SETTINGS >"
        };
        static readonly string[] details = {
            "SEE THROUGH THE JET", "", "MAP AND DAS", "PILOT TASKS", "CLOSE MENU", "SILENCE ALERT", "", "",
            "SHORTER RANGE", "LONGER RANGE", "CYCLE THREATS", "", "FLIGHT MENU", "WHITE NIGHT", "ADAPT TO LIGHT", "VISOR OPTIONS"
        };
        static ArgusWheel instance;
        TalosBus menuOwner;
        Page page;
        bool armed, waitCentre;
        ArgusVisor panel;
        float expires;
        Text help;
        Image helpPlate;

        internal static bool Browsing => instance != null && instance.menuOwner != null;
        internal static void CancelMenu() { if (Browsing) instance.Close(); }
        internal static void OpenMenu(Aircraft aircraft)
        {
            var bus = TalosBus.PassiveFor(aircraft);
            if (instance == null || instance.failed || bus == null || !TalosBus.VisorAllowed()
                || ConfigOpen || HuntsmenRadarMap.TypingInField()) return;
            instance.button.Reset();
            instance.wasHeld = false;
            instance.menuOwner = bus;
            instance.Show(Page.Flight);
        }

        void Show(Page next)
        {
            page = next;
            IsOpen = true;
            armed = false;
            selected = -1;
            pointer = Vector2.zero;
            centredSince = Time.unscaledTime;
            expires = centredSince + 12f;
            waitCentre = PlayerSettings.radialControl == 0;
            ArgusAudio.Click(Tone.WheelOpen);
        }

        // The game triggers the entry on release. Require a fresh press and release for each page.
        void Browse(TalosBus bus)
        {
            var player = GameManager.playerInput;
            float now = Time.unscaledTime;
            if (menuOwner != bus || player == null || !Rewired.ReInput.isReady || !Application.isFocused
                || (!armed && now > expires) || player.GetButtonDown("Weapon Wheel"))
            { Close(); return; }
            bool held = player.GetButton("Radial Menu");
            if (!armed && held) armed = true;
            if (armed && !held)
            {
                if (panel != null) { Close(); return; }
                if (selected < 0) { bus.MenuMessage("NOTHING CHOSEN", true); Close(); return; }
                string why = Reason(bus, selected);
                if (why != null) { bus.MenuMessage(why, true); Close(); return; }
                if (page == Page.Tasks) { bus.Do(ArgusWheelRules.Tasks[selected]); Close(); return; }
                Run(bus, Choice(selected));
                return;
            }
            if (panel != null)
            {
                if (!panel.LocalPanel || !panel.MenuEditing) Close();
                else if (panel.MoveSetting()) expires = now + 30f;
                return;
            }
            if (waitCentre)
            {
                var axis = new Vector2(player.GetAxis("Radial Menu Horizontal"), player.GetAxis("Radial Menu Vertical"));
                waitCentre = axis.sqrMagnitude > .1f;
                return;
            }
            Point(now);
        }

        string PageTitle() => page == Page.Flight ? "HUNTSMAN" : page == Page.Tasks ? "ARGUS" : "DISPLAYS";
        Command Choice(int i) => (Command)(i + (page == Page.Displays ? ArgusWheelRules.Count : 0));
        bool Tasks => !Browsing || page == Page.Tasks;
        int SectorCount => Tasks ? ArgusWheelRules.Tasks.Length : ArgusWheelRules.Count;
        string Label(TalosBus bus, int i) => Tasks ? bus.TaskName(ArgusWheelRules.Tasks[i]) : labels[(int)Choice(i)];
        string Detail(TalosBus bus, int i)
        {
            if (Tasks) return bus.Preview(ArgusWheelRules.Tasks[i]);
            switch (Choice(i))
            {
                case Command.View: return bus.Preview(WheelItem.ContactMode);
                case Command.Defences: return ModeRules.Word(Modes.Automatic) + " > " + ModeRules.Word(ModeRules.Next(Modes.Automatic));
                case Command.FlightPage: return TalosIsolation.FlightPage ? "BACK TO AUTO" : "KEEP IT UP";
                case Command.Visor: return bus.Preview(WheelItem.Visor);
                default: return details[(int)Choice(i)];
            }
        }
        string Reason(TalosBus bus, int i)
        {
            if (Tasks) return bus.Unavailable(ArgusWheelRules.Tasks[i]);
            switch (Choice(i))
            {
                case Command.Tasks: return ArgusOptions.Enabled && ArgusOptions.Wheel ? null : "ARGUS WHEEL OFF";
                case Command.Alarm: return ArgusAudio.Nagging ? null : "NO ALARM";
                case Command.View: case Command.FlightPage: return bus.Unavailable(WheelItem.ContactMode);
                case Command.Defences: return !ArgusOptions.Enabled ? "ARGUS IS OFF" : Modes.HostSets ? "THE HOST DECIDES" : Modes.MpBlocked ? "OFF ONLINE" : null;
                case Command.Visor: return ArgusOptions.Enabled ? null : "ARGUS IS OFF";
                case Command.ZoomIn: case Command.ZoomOut: case Command.Threats:
                    var map = HuntsmenRadarMap.ForMenu(bus);
                    return map == null ? "TAC OFF" : map.Limit(Choice(i) == Command.ZoomIn ? -1 : Choice(i) == Command.ZoomOut ? 1 : 0);
                case Command.Settings:
                    return ArgusDasInput.Ready ? null : "VISOR OFFLINE";
                case Command.Das: case Command.Night: case Command.Auto:
                    if (ArgusDasInput.StandaloneActive()) return "VISR ACTIVE";
                    return ArgusDasInput.Ready ? null : "DAS OFFLINE";
                default: return null;
            }
        }

        void Run(TalosBus bus, Command command)
        {
            switch (command)
            {
                case Command.Displays: Show(Page.Displays); return;
                case Command.Tasks: Show(Page.Tasks); return;
                case Command.Back: Show(Page.Flight); return;
                case Command.Das: ArgusDasInput.Queue(Request.Cycle); break;
                case Command.Night: ArgusDasInput.Queue(Request.Night); break;
                case Command.Auto: ArgusDasInput.Queue(Request.Auto); break;
                case Command.Settings:
                    panel = ArgusDasInput.Panel;
                    panel.BeginSettings();
                    armed = false;
                    expires = Time.unscaledTime + 30f;
                    return;
                case Command.View: bus.Do(WheelItem.ContactMode); break;
                case Command.FlightPage: bus.MenuMessage(TalosIsolation.ToggleFlightPage()); break;
                case Command.Defences:
                    Modes.Automatic = ModeRules.Next(Modes.Automatic);
                    bus.MenuMessage("AUTO DEFENCES: " + ModeRules.Word(Modes.Automatic));
                    bus.ShowDefencesFor(TalosBus.StatusOnChange);
                    break;
                case Command.ZoomIn: case Command.ZoomOut: case Command.Threats:
                    HuntsmenRadarMap.ForMenu(bus)?.AdjustMap(command == Command.ZoomIn ? -1 : command == Command.ZoomOut ? 1 : 0);
                    break;
                case Command.Visor: bus.Do(WheelItem.Visor); break;
                case Command.Alarm: if (ArgusAudio.Hush()) bus.Hushed(); break;
            }
            Close();
        }
    }

    public sealed partial class TalosBus
    {
        internal void MenuMessage(string text, bool refused = false) => Said(text, refused);
    }

    public sealed partial class HuntsmenRadarMap
    {
        internal static HuntsmenRadarMap ForMenu(TalosBus bus)
        {
            foreach (var m in Active)
                if (m != null && m.isActiveAndEnabled && m.CustomVisible && m.steps != null && m.steps.Length > 0 && bus.Flies(m.ac)) return m;
            return null;
        }
        internal string Limit(int delta) => step + delta < 0 ? "MIN RANGE" : step + delta >= steps.Length ? "MAX RANGE" : null;
    }
}
#endif
