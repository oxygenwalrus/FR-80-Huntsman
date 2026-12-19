using System;

namespace NukeOps.NX
{
    internal enum CrewStyle { Minimal, Professional, Companion }
    internal enum FlightStage { Startup, Ground, Taxi, Departure, Airborne, Recovery, Approach, Rollout, Turnaround }
    internal enum FlightEvent { None, Ready, Airborne, Returning, Touchdown, Arrested, HardLanding, Welcome, Serviced, MachOne }

    // One aircraft, one clock (scaled game time). A low pass alone never completes a recovery.
    internal sealed class SortieRules
    {
        internal FlightStage Stage { get; private set; }
        internal bool Arrival { get; private set; }
        internal bool Flying { get; private set; }
        internal int Legs { get; private set; }
        bool started, mach, pending, caught, hard, returned;
        float began, contact, slowSince = -1, lastSink;
        internal void Touch(float now, bool wire, float sink)
        {
            if (!Flying) return;
            if (!pending) { pending = true; contact = now; }
            caught |= wire;
            hard |= sink > 3.5f || lastSink > 3.5f;
        }

        internal FlightEvent Step(float now, float height, float speed, float sink, bool landed,
            bool approach, bool route, bool wire, bool service, float machNumber)
        {
            if (!started) { started = true; began = now; }
            if (service && landed)
            {
                Arrival = Flying = pending = caught = hard = returned = mach = false;
                slowSince = -1;
                Stage = FlightStage.Turnaround;
                return FlightEvent.Serviced;
            }
            if (Flying && (landed || wire)) Touch(now, wire, sink);
            lastSink = sink;
            if (pending)
            {
                caught |= wire;
                if (height > 10 && !caught) pending = hard = false;
                else if (now - contact >= .75f)
                {
                    var evt = caught ? FlightEvent.Arrested : hard ? FlightEvent.HardLanding : FlightEvent.Touchdown;
                    Flying = pending = caught = hard = mach = false;
                    Arrival = true;
                    Stage = FlightStage.Rollout;
                    return evt;
                }
                else return FlightEvent.None;
            }
            if (!Flying && height > 15 && !landed && speed > 15)
            {
                Flying = true;
                Legs++;
                Arrival = returned = false;
                slowSince = -1;
                Stage = FlightStage.Departure;
                return Legs > 1 ? FlightEvent.Returning : FlightEvent.Airborne;
            }
            if (Flying)
            {
                Stage = approach ? FlightStage.Approach : route ? FlightStage.Recovery : FlightStage.Airborne;
                if (!mach && machNumber >= 1.02f) { mach = true; return FlightEvent.MachOne; }
            }
            else if (Arrival)
            {
                Stage = landed ? FlightStage.Turnaround : FlightStage.Rollout;
                if (!landed) slowSince = -1;
                else if (slowSince < 0) slowSince = now;
                else if (!returned && now - slowSince >= 2) { returned = true; return FlightEvent.Welcome; }
            }
            else if (now - began >= 3)
            {
                bool ready = Stage == FlightStage.Startup;
                Stage = speed > 2 ? FlightStage.Taxi : FlightStage.Ground;
                if (ready && landed) return FlightEvent.Ready;
            }
            return FlightEvent.None;
        }
    }

    // Trend only. Reject tank changes and discontinuities, never turn invalid data into a range claim.
    internal sealed class ReturnEstimate
    {
        float sample = -1, previous, size, rate, steady, lowSince = -1;
        internal int ArrivalKg { get; private set; } = -1;
        internal int Minutes { get; private set; } = -1;
        internal bool Low { get; private set; }
        internal void Reset()
        {
            sample = lowSince = -1;
            steady = rate = 0;
            ArrivalKg = Minutes = -1;
            Low = false;
        }
        internal void Step(float now, float fuel, float capacity, float groundSpeed, float metres, int reserve)
        {
            if (!(capacity > 0 && fuel > 0 && fuel <= capacity && groundSpeed >= 0)) { Reset(); return; }
            float dt = now - sample;
            if (sample >= 0 && dt < 1 && dt >= 0 && capacity == size && fuel <= previous) return;
            float used = previous - fuel;
            if (sample < 0 || dt <= 0 || dt > 3 || size != capacity || used < 0 || used > capacity * .02f * dt)
                Reset();
            else
            {
                float current = used / dt;
                rate = steady == 0 ? current : rate + .2f * (current - rate);
                steady += dt;
            }
            sample = now; previous = fuel; size = capacity;
            bool valid = steady >= 10 && rate > .01f;
            Minutes = valid ? (int)(fuel / rate / 60) : -1;
            ArrivalKg = valid && metres > 0 && groundSpeed > 35
                ? (int)Math.Max(0, fuel - metres / groundSpeed * rate) : -1;
            if (ArrivalKg < 0 || ArrivalKg > reserve + (Low ? 100 : 0))
            { lowSince = -1; Low = false; }
            else if (lowSince < 0) lowSince = now;
            else if (now - lowSince >= 5) Low = true;
        }
    }
}
