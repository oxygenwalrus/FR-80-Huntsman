using System;
using UnityEngine;

namespace NukeOps.NX
{
    public sealed partial class TalosBus
    {
        SortieRules flight = new SortieRules();
        static readonly System.Reflection.FieldInfo crossings = typeof(Airbase.Runway).GetField("crossingRunways",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public);
        readonly ReturnEstimate estimate = new ReturnEstimate();
        readonly float[] repeatAfter = new float[Enum.GetValues(typeof(Tone)).Length];
        static readonly System.Reflection.FieldInfo caughtField = typeof(TailHook).GetField("hooked",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
        static readonly string[] captions = {
            "Systems ready.",
            "Airborne.",
            "Airborne again.",
            "Mach one.",
            "Wire caught.",
            "Touchdown.",
            "Hard landing. Check damage.",
            "Welcome back.",
            "Rearm complete.",
            "Short of fuel for home.",
            "Home field lost.",
            "New home field.",
            "Home field back.",
            "Fuel data lost.",
            "Fuel data back.",
            "Fuel good for home.",
            "Home. Welcome back.",
            "Runway busy.",
            "Damage update.",
            "Fuel estimate on hold.",
        };
        Aircraft flightAircraft;
        TailHook cable;
        Airbase departure;
        bool serviced, haveSample, hadFuel, hadNav, wasLow, wasDamaged, wasBusy, fault;
        float quietUntil, damageUntil, recalculating, nextTraffic;
        ulong priorLost;
        DamageSide priorEngine, priorWing;
        internal bool Arrival => flight.Arrival;
        internal Airbase RecoveryField => State.RtbActive && State.HasDestination ? destination : null;
        internal int ArrivalFuel => estimate.ArrivalKg;
        internal bool PrepareLanding => ArgusOptions.AutoPages && flight.Flying && RecoveryField != null
            && State.RtbDistanceM < 6500 && aircraft.radarAlt < 750;
        internal bool RunwayBusy { get; private set; }
        bool Wire => cable != null && caughtField?.GetValue(cable) is bool held && held;
        void Touchdown()
        {
            if (aircraft != null && aircraft.rb != null) flight.Touch(Time.time, Wire, -aircraft.rb.velocity.y);
        }
        void Service() => serviced = true;
        void ResetFlight()
        {
            if (flightAircraft != null)
            {
                flightAircraft.OnTouchdown -= Touchdown;
                flightAircraft.OnRearmUnit -= Service;
            }
            flightAircraft = null;
            flight = new SortieRules();
            estimate.Reset();
            cable = null; departure = null;
            serviced = haveSample = wasLow = wasBusy = RunwayBusy = fault = false;
            quietUntil = damageUntil = recalculating = nextTraffic = 0;
            Array.Clear(repeatAfter, 0, repeatAfter.Length);
        }

        void Speak(Tone tone)
        {
            float now = Time.time;
            if (!ArgusOptions.Situational || Defending || now < quietUntil || now < repeatAfter[(int)tone]
                || DynamicMap.mapMaximized || Time.timeScale == 0 || ArgusWheel.ConfigOpen) return;
            if (ArgusOptions.Urgency && tone < Tone.CrewReserve &&
                (State.BannerSeverity == ArgusSeverity.Critical || RunwayBusy || Phase != VisorPhase.Cruise)) return;
            if (!ArgusAudio.SpeakFlight(tone)) return;
            quietUntil = now + 3;
            repeatAfter[(int)tone] = now + (ArgusOptions.Suppress ? 45 : 8);
            if (ArgusOptions.Captions && Time.unscaledTime >= ToastUntil)
            {
                ToastText = captions[(int)tone - (int)Tone.CrewReady];
                ToastRefused = ToastAnswers = false;
                ToastUntil = Time.unscaledTime + 3;
            }
        }

        internal void Traffic(Airbase.Runway strip)
        {
            if (!flight.Flying || State.Mode == ArgusMode.Standby || strip == null) { RunwayBusy = wasBusy = false; return; }
            if (Time.time < nextTraffic) return;
            nextTraffic = Time.time + 1;
            RunwayBusy = strip.OtherAircraftUsingRunway(aircraft);
            if (!RunwayBusy && crossings?.GetValue(strip) is System.Collections.Generic.List<Airbase.Runway> nearby)
                foreach (var other in nearby)
                    if (other != null && other.OtherAircraftUsingRunway(aircraft)) { RunwayBusy = true; break; }
            if (RunwayBusy && !wasBusy && flight.Flying) Speak(Tone.CrewBusy);
            wasBusy = RunwayBusy;
        }

        void Fly(float now, float kg, float capacity, float distance, bool changedField)
        {
            if (fault) return;
            try
            {
                if (flightAircraft == null)
                {
                    flightAircraft = aircraft;
                    flightAircraft.OnTouchdown += Touchdown;
                    flightAircraft.OnRearmUnit += Service;
                    cable = FindPartComponent<TailHook>(aircraft);
                }
                var velocity = aircraft.rb.velocity;
                bool landed = aircraft.IsLanded();
                bool turn = serviced && landed;
                serviced = false;
                var evt = flight.Step(now, aircraft.radarAlt, aircraft.speed, -velocity.y, landed,
                    aircraft.gearDeployed || PrepareLanding, State.RtbActive, Wire, turn,
                    aircraft.speed / Mathf.Max(1, LevelInfo.GetSpeedOfSound(aircraft.GlobalPosition().y)));
                bool nav = destination != null && distance > 0;
                bool fuel = capacity > 0;
                bool damaged = engineFailed != DamageSide.None || wingCritical != DamageSide.None || lostParts != 0;
                if (landed && !Arrival && nav && distance < 3000) departure = destination;
                if (turn || evt == FlightEvent.Welcome) homeRequested = false;
                if (turn) { damageUntil = 0; estimate.Reset(); }
                if (haveSample && (priorLost != lostParts || priorEngine != engineFailed || priorWing != wingCritical))
                {
                    damageUntil = damaged ? now + 15 : 0;
                    recalculating = now + 2;
                    estimate.Reset();
                    if (damaged && !wasDamaged && !State.PulseDamagePanel) Speak(Tone.CrewDamage);
                }
                priorLost = lostParts; priorWing = wingCritical; priorEngine = engineFailed;
                if (flight.Flying && fuel && now >= recalculating)
                    estimate.Step(now, kg, capacity, new Vector2(velocity.x, velocity.z).magnitude, nav ? distance : -1, Reserve);
                else estimate.Reset();
                if (haveSample && ArgusOptions.Health)
                {
                    if (hadFuel != fuel) Speak(fuel ? Tone.CrewRestored : Tone.CrewData);
                    if (flight.Flying && hadNav != nav) Speak(nav ? Tone.CrewNavBack : Tone.CrewNavLost);
                }
                if (changedField && State.RtbActive && nav) { estimate.Reset(); Speak(Tone.CrewDivert); }
                if (estimate.Low && !wasLow && kg > Reserve) Speak(Tone.CrewReserve);
                if (wasLow && !estimate.Low && flight.Flying && !turn)
                {
                    if (estimate.ArrivalKg > Reserve) Speak(Tone.CrewClear);
                    else if (ArgusOptions.Health && estimate.ArrivalKg < 0) Speak(Tone.CrewEstimate);
                }
                wasLow = estimate.Low; hadFuel = fuel; hadNav = nav; haveSample = true; wasDamaged = damaged;
                if (evt == FlightEvent.Serviced) Speak(Tone.CrewService);
                if (evt == FlightEvent.HardLanding) Speak(Tone.CrewHard);
                if (ArgusOptions.Ambient && evt == FlightEvent.Ready) Speak(Tone.CrewReady);
                if (ArgusOptions.Ambient && evt == FlightEvent.Welcome && nav && distance < 3000)
                    Speak(departure != null && departure == destination ? Tone.CrewHome : Tone.CrewWelcome);
                if (ArgusOptions.Milestones)
                    switch (evt)
                    {
                        case FlightEvent.Airborne: Speak(Tone.CrewAirborne); break;
                        case FlightEvent.Returning: Speak(Tone.CrewAgain); break;
                        case FlightEvent.MachOne: Speak(Tone.CrewMach); break;
                        case FlightEvent.Touchdown: Speak(Tone.CrewDown); break;
                        case FlightEvent.Arrested: Speak(Tone.CrewTrapped); break;
                    }
            }
            catch (Exception e)
            {
                ResetFlight(); fault = true;
                Plugin.Log.LogWarning("Sortie assistance unavailable: " + e);
            }
        }

        internal string FlightSummary()
        {
            string result = "\n" + flight.Stage.ToString().ToUpperInvariant() + "   LEG " + flight.Legs;
            if (!hadFuel) result += "\nFUEL DATA UNAVAILABLE";
            else if (flight.Flying)
                result += estimate.Minutes < 0 ? "\nENDURANCE --" : "\nEST " + estimate.Minutes + " MIN";
            if (!hadNav) result += "\nNO RECOVERY DATA";
            else if (estimate.ArrivalKg >= 0)
                result += "   EST ARR " + estimate.ArrivalKg + " KG";
            if (RunwayBusy) result += "\nRUNWAY ACTIVITY";
            if (homeRequested) result += "\nROUTE REQUESTED";
            return result;
        }

        internal string PilotOffer()
        {
            if (State.Mode == ArgusMode.Standby || Defending || !flight.Flying || flight.Stage == FlightStage.Approach) return null;
            if (Time.time < damageUntil) return "DAMAGE   /   ASSESS";
            if (estimate.Low && !State.RtbActive && hadNav) return "ARRIVAL BELOW RESERVE   /   ROUTE HOME";
            return null;
        }

        internal void AcceptOffer(string offer)
        {
            if (offer == null || offer != PilotOffer()) { Said("ADVISORY CHANGED", true); return; }
            if (Time.time < damageUntil) { damageUntil = 0; Report(); }
            else Do(WheelItem.Home);
        }
    }
}
