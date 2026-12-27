using System;
using System.Collections.Generic;
using UnityEngine;

namespace NukeOps.NX
{
    internal static class ApproachNeedles
    {
        // Gear-down, 17.2 t, 69 m/s. Low approach measured 7.48 degrees,
        // with 8.08 higher up. Adjust the reference for wing loading and density.
        internal static float OnSpeed(float mass, float density, float reference)
        {
            if (density <= 0 || mass <= 0 || reference <= 0) return 7.5f;
            float ratio = (mass/17200) * (1.2f/density) * (69/reference) * (69/reference);
            return Mathf.Clamp(7.5f*ratio, 6, 10);
        }

        // Positive means right / up on the display. Caller hides both past the threshold.
        internal static (float x, float y) Offset(float forward, float right, float height)
        {
            if (forward <= 1) return (0, 0);
            const float degrees = 180 / MathF.PI;
            return (Mathf.Clamp(MathF.Atan2(right, forward) * degrees / 4, -1, 1),
                    Mathf.Clamp((3 - MathF.Atan2(height, forward) * degrees) / 1.5f, -1, 1));
        }
    }

    // One per shaper, independent of cockpit visibility. Never compound last tick's limits.
    internal sealed class ArgusHandling
    {
        readonly FcsParams clean = new FcsParams();
        readonly List<(UnitPart part, int zone)> parts = new List<(UnitPart, int)>();
        readonly float[] loss = new float[DamageRules.Count];
        int observed;
        float sample, left, right, engine, structure, strength, leading, phase;
        internal float Sensor, Trim, Rate = 1, Slide, MaxAlpha, MaxG, Corner, Alpha, G, Split;
        internal string Law = "NORM";
        const float ReadyThreshold=.8f, FullSpeed=70, FadeSpeed=175, Cutoff=200;
        internal bool Ready => Slide > ReadyThreshold;
        internal bool WindowAvailable;
        internal float WindowLow, WindowHigh, GCapacity, AlphaCapacity;
        internal float LeftLoss => left;
        internal float RightLoss => right;

        internal float LiftDemand;
        internal float RecoveryDamping(float alphaRate)
        {
            return Slide * Mathf.InverseLerp(-15, -45, alphaRate) *
                Mathf.InverseLerp(28, 9, Alpha) * Mathf.InverseLerp(-5, 0, Alpha);
        }
        internal void ScheduleLift(float command)
        {
            LiftDemand = Slide * Mathf.InverseLerp(9, 21, Alpha) * Mathf.InverseLerp(-.35f, -1, command)
                * Mathf.InverseLerp(MaxAlpha, MaxAlpha-14, Alpha);
        }
        internal float DampingLoss => Law == "DIRECT" ? .48f : Law == "DEGD" ? .18f : 0;
        internal bool Limited => structure > .05f || leading > .05f || engine > .05f || Law != "NORM";

        internal ArgusHandling(string marker) { clean.Parse(marker); }

        readonly float[] motor = new float[2];
        internal void Engine(int side, float severity) => motor[side] = Mathf.Max(motor[side],severity);

        internal void Sample(Aircraft ac)
        {
            if (Time.fixedTime < sample || ac.partLookup == null) return;
            sample = Time.fixedTime + .12f;
            if (parts.Count == 0 || ac.partLookup.Count > observed)
            {
                observed = ac.partLookup.Count;
                foreach (var part in ac.partLookup)
                {
                    if (part == null) continue;
                    int z = DamageRules.PartOf(part.name);
                    if (z >= 0 && z != 2 && !parts.Contains((part,z))) parts.Add((part, z));
                }
            }
            Array.Clear(loss, 0, loss.Length);
            foreach (var (part, z) in parts)
                loss[z] = Mathf.Max(loss[z], part == null || part.IsDetached() ? 1 : Mathf.Clamp01(1 - part.hitPoints / 100));
            loss[6] = Mathf.Max(loss[6],motor[0]);
            loss[7] = Mathf.Max(loss[7],motor[1]);
            Assess(loss);
        }

        const int Surfaces = 24;     // DamageRules.Parts: from here the elevons and tiperons, left and right in turn
        internal void Assess(float[] d)
        {
            left = right = leading = 0;
            float liftLeft = 0, liftRight = 0;      // the same, but for what the wing can carry: sets the G and angle-of-attack limits
            for (int i = 10; i < 30; i += 2)
            {
                float weight = i == 10 || (i >= 18 && i < 24) ? .45f : 1;
                if (weight < 1) leading = Mathf.Max(leading, Mathf.Max(d[i], d[i+1]));
                // Compound independent surface losses, with diminishing headroom.
                left += (1-left)*weight*Mathf.Clamp01(d[i]);
                right += (1-right)*weight*Mathf.Clamp01(d[i+1]);
                // An elevon or tiperon is control, not lift: 5 to 9 % of the wing's area. The wing still carries nearly the same G and angle of attack
                // without one, and a fifth less without all three (they are 21 % of it).
                float lift = i >= Surfaces ? .2f : weight;
                liftLeft += (1-liftLeft)*lift*Mathf.Clamp01(d[i]);
                liftRight += (1-liftRight)*lift*Mathf.Clamp01(d[i+1]);
            }
            structure = Mathf.Max(left, right);
            strength = Mathf.Max(liftLeft, liftRight);
            // An aft-section loss also removes part of the tail. Keep the primary
            // engine's damage authoritative and avoid counting the same loss twice.
            float port = Mathf.Max(d[6], .5f*d[8]);
            float starboard = Mathf.Max(d[7], .5f*d[9]);
            engine = Mathf.Max(port, starboard);
            Rate = 1 - .45f * engine;
            Sensor = Mathf.Max(d[0], d[1]);
            Law = Sensor >= .7f ? "DIRECT" : Sensor >= .3f ? "DEGD" : "NORM";
            Trim = .16f * (right - left);
            engineBias = .12f * (starboard - port);
        }
        float engineBias;

        internal void Shape(FcsParams p, float speed, float height, float alpha, float g, bool assist,
                            float dt, ref float pitch, ref float roll, ref float yaw)
        {
            Alpha = alpha; G = g;
            float ground = Mathf.InverseLerp(10,30,height);
            float spool = Mathf.InverseLerp(clean.minSpeed,FullSpeed,speed);
            float air = ground * spool;
            float peak = assist ? 0 : ground*(1-Mathf.Max(leading,Mathf.Max(structure,Sensor)));
            Slide = peak*spool*Mathf.InverseLerp(Cutoff,FadeSpeed,speed);
            // Invert the two linear speed ramps at the actual readiness threshold.
            WindowAvailable = peak>ReadyThreshold && clean.minSpeed<FullSpeed;
            float fraction = WindowAvailable ? ReadyThreshold/peak : 1;
            WindowLow = Mathf.Lerp(clean.minSpeed,FullSpeed,fraction);
            WindowHigh = Mathf.Lerp(Cutoff,FadeSpeed,fraction);
            // Keep Slide exclusive to manual PSM (lift, recovery, cues and callouts).
            // Assisted steering fades out over the first quarter of damage.
            const float extraAlpha = 6f;
            float window = air * Mathf.InverseLerp(Cutoff,FadeSpeed,speed);
            float damage = Mathf.Max(Mathf.Max(structure,leading),Mathf.Max(engine,Sensor));
            float assisted = assist ? window * Mathf.Clamp01(1 - 4 * damage) : 0;
            Split = (Slide + .3f * assisted) * Mathf.InverseLerp(25, 32, alpha);
            // The lost surface itself still counts in full above: no post-stall and no assisted extra angle with uneven controls.
            float margin = 1 - .32f * strength - .17f * leading;
            p.alphaMax = clean.alphaMax * margin + extraAlpha * assisted;
            p.alphaMaxOff = Mathf.Lerp(clean.alphaMaxOff * margin, 66, Slide);
            p.alphaPush = clean.alphaPush * (1 - .72f * Slide * Mathf.InverseLerp(0, 15, alpha));
            p.alphaPredict = clean.alphaPredict * (1 - .65f * Slide * Mathf.InverseLerp(0, 15, alpha));
            GCapacity = 1 - .42f * strength;
            p.nPos = clean.nPos * GCapacity;
            p.onsetPerSec = clean.onsetPerSec * Rate;
            p.ffGain = clean.ffGain * (Law == "DIRECT" ? .15f : Law == "DEGD" ? .6f : 1);
            MaxAlpha = assist ? p.alphaMax : p.alphaMaxOff;
            MaxG = p.nPos;
            float intact = assist ? clean.alphaMax + extraAlpha * window :
                Mathf.Lerp(clean.alphaMaxOff,66,window);
            AlphaCapacity = intact>0 ? Mathf.Clamp01(MaxAlpha/intact) : 0;
            if (air <= 0 || (Slide == 0 && Split == 0 && structure == 0 && engine == 0 && Law == "NORM")) return;
            phase = (phase + dt * 32) % (2 * Mathf.PI);
            float ripple = Mathf.Sin(phase);
            float buffet = Mathf.InverseLerp(MaxAlpha - 6,MaxAlpha,alpha)*structure;
            float drop = (right-left)*buffet*.075f;
            float blend = assist ? Split : Mathf.InverseLerp(25, 50, alpha) * Slide;
            float bank = roll * (1 - .52f * (roll < 0 ? left : right) * air);
            yaw = Mathf.Clamp(yaw + bank * blend * .65f + air * (.35f * Trim + engineBias), -1, 1);
            roll = Mathf.Clamp(bank * (1 - .42f * blend) + air * (Trim + drop + .085f * buffet * ripple), -1, 1);
            if (Law != "NORM") pitch = Mathf.Clamp(pitch + .024f * Sensor * ripple * Mathf.InverseLerp(4, 7, g), -1, 1);
        }
    }
}
