using System;
using System.Reflection;
using UnityEngine;

namespace NukeOps.NX
{
    // Reads the closing missiles (speed, motor left, drag, the speed it gives up at) and asks RunRules whether it can be outrun.
    public sealed partial class TalosBus
    {
        static readonly FieldInfo motorsField = Hidden(typeof(Missile), "motors"), stageField = Hidden(typeof(Missile), "motorStage"),
            finField = Hidden(typeof(Missile), "finArea"), superField = Hidden(typeof(Missile), "supersonicDrag"),
            curveField = Hidden(typeof(Missile), "dragCurve");
        static FieldInfo thrustField, burnTimeField, fuelField, rateField, delayField;
        static bool runUnavailable;

        readonly RunRules.Threat[] runThreats = new RunRules.Threat[RunRules.MaxThreats];
        readonly Missile[] runMembers = new Missile[RunRules.MaxThreats];
        Aircraft runOwner;
        GroundGrid runGround;
        int runBudget, runCount;
        float runUntil, runHeading;
        RunRules.GroupPlan runGroup;

        sealed class Coast
        {
            public float scale = 1f, speed, time, age, dead;
        }
        readonly System.Runtime.CompilerServices.ConditionalWeakTable<Missile, Coast> runDrag =
            new System.Runtime.CompilerServices.ConditionalWeakTable<Missile, Coast>();

        static FieldInfo Hidden(Type type, string name) => type.GetField(name, BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);

        static float Read(FieldInfo field, object from) => field != null ? (float)field.GetValue(from) : 0f;

        /// <summary>The missile's motor and body as it is now; false when the game's fields are not there.</summary>
        static bool Body(Missile missile, out RunRules.Missile body)
        {
            body = default;
            if (runUnavailable || missile.rb == null) return false;
            try
            {
                var motors = motorsField?.GetValue(missile) as Array;
                var curve = curveField?.GetValue(missile) as AnimationCurve;
                if (motors == null || curve == null || finField == null) { runUnavailable = true; return false; }
                body = new RunRules.Missile { Speed = missile.speed, Mass = missile.rb.mass, FinArea = Read(finField, missile),
                    Drag = curve.Evaluate(Mathf.PI / 360f), Supersonic = Read(superField, missile), Age = missile.timeSinceSpawn };
                float impulse = 0f;
                for (int i = stageField != null ? (int)stageField.GetValue(missile) : 0; i < motors.Length; i++)
                {
                    var motor = motors.GetValue(i);
                    if (motor == null) continue;
                    if (thrustField == null)
                    {
                        var type = motor.GetType();
                        thrustField = Hidden(type, "thrust"); burnTimeField = Hidden(type, "burnTime"); fuelField = Hidden(type, "fuelMass");
                        rateField = Hidden(type, "burnRate"); delayField = Hidden(type, "delayTimer");
                    }
                    float fuel = Read(fuelField, motor), rate = Read(rateField, motor);
                    float burn = fuel <= 0f ? 0f : rate > 0f ? fuel / rate : Read(burnTimeField, motor);
                    if (burn <= 0f) continue;
                    impulse += Read(thrustField, motor) * burn;
                    body.Burn += burn;
                    body.FuelRate = fuel / burn;
                    body.Delay += Mathf.Max(0f, Read(delayField, motor));
                }
                if (body.Burn > 0f) body.Thrust = impulse / body.Burn;
                return body.FinArea > 0f && body.Drag > 0f;
            }
            catch (Exception e)
            {
                runUnavailable = true;
                Plugin.Log.LogWarning("ARGUS: missile motor unreadable, no outrun calls: " + e.Message);
                return false;
            }
        }

        static float DeadSpeed(Missile missile)
        {
            var seeker = missile.GetComponent<MissileSeeker>();
            var field = seeker != null ? Hidden(seeker.GetType(), "selfDestructAtSpeed") : null;
            return field != null ? (float)field.GetValue(seeker) : 200f;
        }

        // Grid coordinates and heights remain absolute across datum shifts. A submerged
        // bottom counts as sea level. Unknown cells block escape and are retried next tick.
        float RunGroundHeight(float x, float z)
        {
            if (runBudget <= 0) return float.PositiveInfinity;
            --runBudget;
            Vector3 top = LocalPosition(new Vector3(x, 10000f, z));
            if (!Physics.Raycast(top, Vector3.down, out var hit, 20000f, PhysicsLayers.StaticsMask,
                    QueryTriggerInteraction.Ignore)) return float.PositiveInfinity;
            float h = hit.point.ToGlobalPosition().y;
            return h <= 0f ? 0f : h + 20f; // allowance for slope within a 100 m cell
        }

        bool ReadThreat(Missile missile, Vector3 origin, Vector3 velocity, float now, out RunRules.Threat threat)
        {
            threat = default;
            if (!Body(missile, out var body) || body.Speed <= 1f) return false;
            var v = missile.rb.linearVelocity;
            var p = missile.GlobalPosition().AsVector3() - origin;
            if (!runDrag.TryGetValue(missile, out var coast) || body.Age < coast.age)
            {
                runDrag.Remove(missile);
                runDrag.Add(missile, coast = new Coast { dead = DeadSpeed(missile) });
            }
            coast.age = body.Age;
            if (body.Burn > 0f) coast.time = 0f;
            else
            {
                float dt = now - coast.time;
                if (coast.time > 0f && dt >= 1f && dt < 2f)
                {
                    body.DragScale = coast.scale;
                    float predicted = RunRules.Slowing(body, coast.speed, body.Mass, origin.y + p.y) * dt;
                    coast.scale = RunRules.Learn(coast.scale, predicted, coast.speed - body.Speed - 9.81f * v.y / body.Speed * dt);
                }
                if (coast.time <= 0f || dt >= 1f) { coast.speed = body.Speed; coast.time = now; }
            }
            body.DragScale = coast.scale;
            body.DeadSpeed = coast.dead;
            threat.Body = body;
            threat.At = new RunRules.State { X = p.x, Y = p.y, Z = p.z, Vx = v.x, Vy = v.y, Vz = v.z,
                Ux = velocity.x, Uy = velocity.y, Uz = velocity.z, Altitude = origin.y,
                Floor = origin.y - aircraft.radarAlt + 150f, Ground = runGround, PosX = origin.x, PosZ = origin.z };
            return true;
        }

        void ReadyRun()
        {
            if (runOwner == aircraft) return;
            runOwner = aircraft;
            runGround = new GroundGrid(RunGroundHeight);
            runUntil = 0f;
        }

        // Always score the primary first so that its escape bit and heading agree with the HUD.
        RunRules.Plan Outrun(Missile primary, Vector3 origin, Vector3 velocity, float now, Missile[] sorted, int count)
        {
            ReadyRun();
            bool changed = runMembers[0] != primary;
            runMembers[0] = primary;
            int size = 1;
            for (int i = 0; i < count && size < runMembers.Length; ++i)
            {
                Missile m = sorted[i];
                if (!m || m == primary || m.disabled) continue;
                changed |= runMembers[size] != m;
                runMembers[size++] = m;
            }
            if (changed || size != runCount || now >= runUntil)
            {
                // Even a rapidly changing salvo cannot trigger a fresh raycast burst every frame: until the next scoring the last
                // plan stays up (dropping it flicked the gate to a notch and back each time the salvo's order changed).
                if (now < runUntil) return (runGroup.EscapedMask & 1u) != 0 ? runGroup.Plan : default;
                runCount = size;
                runGroup = default;
                runUntil = now + .25f;
                runBudget = 192;
                for (int i = 0; i < size; ++i)
                    if (!ReadThreat(runMembers[i], origin, velocity, now, out runThreats[i])) return default;
                runGroup = RunRules.ChooseGroup(runThreats, size);
                runHeading = TalosRules.Heading(RunRules.GroupAway(runThreats, size, runGroup.Plan.OffsetDeg) * Mathf.Rad2Deg);
            }
            // Keep the immediate defensive call if a partial solution leaves the urgent threat alive.
            return (runGroup.EscapedMask & 1u) != 0 ? runGroup.Plan : default;
        }
    }
}
