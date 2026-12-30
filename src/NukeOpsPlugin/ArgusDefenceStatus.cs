using UnityEngine;

namespace NukeOps.NX
{
    // The automatic defences as one line on the visor: which of them would act by themselves, which are the pilot's, and what is
    // working now. Read with the rest of the defence picture, ten times a second; the words are in DefenceWords.Status.
    public sealed partial class TalosBus
    {
        internal const float StatusOnStart = 10f, StatusOnChange = 5f;
        DefenceStatus defences;
        Aircraft defencesOf;
        int defenceSwitches;
        float statusUntil, turretLook;
        byte turretsAble, turretsReady;
        internal DefenceStatus Defences => defences;

        /// <summary>The line is worth showing: just after taking the aircraft, when a switch changed, or with a missile coming.</summary>
        internal bool ShowDefences => defencesOf == aircraft && (Time.time < statusUntil || Talos.Missiles > 0);
        internal void ShowDefencesFor(float seconds) => statusUntil = Mathf.Max(statusUntil, Time.time + seconds);

        void ReadDefences()
        {
            float now = Time.time;
            var s = new DefenceStatus { Blocked = Modes.MpBlocked };
#if NXF_HADES
            if (HadesDefence.ByAircraft.TryGetValue(aircraft, out var laser) && laser != null)
            {
                s.Laser = laser.ReadHold(out _);
                s.LaserFiring = laser.Engaging;
            }
            else
#endif
                s.Laser = LaserHold.NotFitted;
#if NXF_ECHO
            if (EchoDecoy.ByAircraft.TryGetValue(aircraft, out var echo) && echo != null && echo.Fitted)
            {
                s.DecoyFitted = true;
                s.DecoyAuto = EchoDecoy.Automatic && !echo.PilotCut;
                s.DecoyOut = echo.IsTowed;
                s.DecoysLeft = echo.Remaining;
                s.DecoyHolds = echo.Held;
                s.DecoyIgnored = echo.Ignored;
            }
#endif
            var cm = aircraft.countermeasureManager;
            if (cm != null)
            {
                s.FlaresFitted = ArgusAutoCm.Loaded<FlareEjector>(cm) >= 0;
                s.JammerFitted = ArgusAutoCm.Loaded<RadarJammer>(cm) >= 0;
            }
            s.PressAuto = ArgusAutoCm.On;
            s.Pressed = ArgusAutoCm.Pressed(aircraft);
            if (now >= turretLook || defencesOf != aircraft)
            {
                turretLook = now + 1f;
                dircm.Look(aircraft);
                turretsAble = dircm.Able(aircraft);
                turretsReady = dircm.Ready(aircraft);
            }
            s.DircmFitted = dircm.Fitted;
            s.DircmAuto = HuntsmanDircm.On;
            s.DircmPower = turretsAble != 0;
            s.DircmCooling = turretsAble != 0 && turretsReady == 0;
            s.DircmFiring = LadderCount > 0 && dircm.Firing;

            int switches = DefenceWords.SwitchKey(s);
            if (defencesOf != aircraft) statusUntil = now + StatusOnStart;
            else if (switches != defenceSwitches) ShowDefencesFor(StatusOnChange);
            defencesOf = aircraft;
            defenceSwitches = switches;
            defences = s;
        }
    }
}
