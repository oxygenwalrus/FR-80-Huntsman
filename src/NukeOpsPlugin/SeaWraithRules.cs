#if NXF_HUNTSMEN_WEAPONS || SEA_WRAITH_TESTS
using System;
using System.Collections.Generic;

namespace NukeOps.NX
{
    /// <summary>
    /// Pure deterministic planning, altitude, terrain-lookahead, jink, and Time-On-Target (TOT) rules
    /// for the Huntsman's AShM-X Sea Wraith (HW_ashm). Zero UnityEngine dependencies so it can be
    /// simulated and regression-tested directly under dotnet.
    /// </summary>
    public static class SeaWraithRules
    {
        public enum Role
        {
            LowStraight = 0,
            FlankLeft = 1,
            FlankRight = 2,
            LateJink = 3,
            PopUpDive = 4,
        }

        public struct Vec2
        {
            public float X;
            public float Z;

            public Vec2(float x, float z) { X = x; Z = z; }
            public float SqrMag => X * X + Z * Z;
            public float Mag => (float)Math.Sqrt(SqrMag);
            public Vec2 Normalized()
            {
                float m = Mag;
                return m > 1e-5f ? new Vec2(X / m, Z / m) : new Vec2(0f, 1f);
            }
            public static Vec2 operator +(Vec2 a, Vec2 b) => new Vec2(a.X + b.X, a.Z + b.Z);
            public static Vec2 operator -(Vec2 a, Vec2 b) => new Vec2(a.X - b.X, a.Z - b.Z);
            public static Vec2 operator *(Vec2 a, float s) => new Vec2(a.X * s, a.Z * s);
            public static float Dot(Vec2 a, Vec2 b) => a.X * b.X + a.Z * b.Z;
            public static Vec2 RightOf(Vec2 fwd) => new Vec2(fwd.Z, -fwd.X); // Cross(Up=(0,1,0), fwd) in Unity LH (X,Z)
        }

        public struct TerrainSample
        {
            public float Dist;
            public float GroundY;
            public bool IsLand;

            public TerrainSample(float dist, float groundY, bool isLand)
            {
                Dist = dist;
                GroundY = groundY;
                IsLand = isLand;
            }
        }

        public struct RoleSlot
        {
            public Role Role;
            public int Lane;

            public RoleSlot(Role role, int lane)
            {
                Role = role;
                Lane = lane;
            }
        }

        public struct SalvoMember
        {
            public int Serial;
            public float DistToTarget;
            public float CrossTrack; // negative = left (port), positive = right (starboard) relative to salvo axis
            public float Speed;
            public float RemainingPath;
            public Role Role;
            public int Lane;
            public bool HasRole;
            public bool Locked; // inside commit range or already climbing in pop-up
        }

        public struct JinkState
        {
            public uint Rng;
            public int Sign;
            public float Timer;
            public float TargetLat;
            public float CurrentLat;
            public float StartDist;
            public bool Initialized;
        }

        public struct FlankPlan
        {
            public Vec2 Apex;
            public float EntryDist;
            public float BearingDeg;
            public bool PassedApex;
        }

        public struct AltitudeState
        {
            public float Trim;
        }

        // Sea-skimming and terrain-following constants (metres)
        public const float SeaCruiseAlt = 5.0f;
        public const float SeaFinalAlt = 3.5f;
        public const float SeaJinkFinalAlt = 4.0f;
        public const float SeaGroundApproachAlt = 7.5f;
        public const float LandClearAlt = 22.0f;
        public const float CoordRange = 20000f;
        public const float CoordEntryRange = 22000f;
        public const float ArmRange = 11500f;
        public const float ArmMinTime = 2.0f;
        public const float RoleLockRange = 3500f;
        public const float MinPopUpAdaptRange = 4000f;
        public const float MinFlankAdaptRange = 6000f;

        // Speed / throttle limits for TOT synchronization
        public const float MinCruiseThrottle = 0.45f;
        public const float MaxCruiseThrottle = 1.00f;
        public const float NominalCruiseSpeed = 620f;
        public const float FastCruiseSpeed = 720f;
        public const float SlowCruiseSpeed = 480f;
        public const float WaveJoinEtaWindow = 10.0f;
        public const float FinalSprintRange = 1800f;

        // Pop-up dive envelope (baseline constants; ground top-attack dynamically adapts to speed, altitude & terrain)
        public const float PopUpStartRange = 3600f;
        public const float PopUpCrestAlt = 235f;
        public const float PopUpDiveCommitRange = 1950f;
        public const float GroundPopUpStartRange = 3400f;
        public const float GroundPopUpCrestAlt = 230f;
        public const float GroundDiveCommitRange = 1850f;
        public const float MaxAirframeG = 18.0f;
        public const float MaxTurnRateRad = 38.0f * (float)(Math.PI / 180.0);
        public const float Gravity = 9.81f;
        public const float TerminalTerrainClearAlt = 22.0f;
        public const float RidgeCrestMargin = 32.0f;

        // Standard multi-point terrain lookahead time horizons (seconds): dense near-field prevents crest-dive
        public static readonly float[] LookaheadSeconds = { 0.22f, 0.55f, 1.15f, 2.10f, 3.40f, 5.20f };

        // Fractional sampling distances along [0..hDist] for terrain-aware terminal pop-up and top-attack dive
        public static readonly float[] TerminalSampleFractions = { 0.06f, 0.14f, 0.24f, 0.36f, 0.48f, 0.60f, 0.72f, 0.82f, 0.90f, 0.96f };

        public static float Clamp(float v, float lo, float hi) => v < lo ? lo : (v > hi ? hi : v);
        public static float Clamp01(float v) => v < 0f ? 0f : (v > 1f ? 1f : v);
        public static float Lerp(float a, float b, float t) => a + (b - a) * Clamp01(t);
        public static float InverseLerp(float a, float b, float v)
        {
            if (Math.Abs(b - a) < 1e-6f) return 0f;
            return Clamp01((v - a) / (b - a));
        }
        public static float SmoothStep(float a, float b, float v)
        {
            float t = InverseLerp(a, b, v);
            return t * t * (3f - 2f * t);
        }

        /// <summary>
        /// High-avalanche 32-bit hash (Murmur3 finalizer) so consecutive launches never collide.
        /// </summary>
        public static uint MixSeed(int serial, uint targetKey, int salt)
        {
            uint h = (uint)serial * 0x9E3779B9u ^ (targetKey * 0x85EBCA6Bu) ^ ((uint)salt * 0xC2B2AE35u) ^ 0x27D4EB2Du;
            h ^= h >> 16;
            h *= 0x85EBCA6Bu;
            h ^= h >> 13;
            h *= 0xC2B2AE35u;
            h ^= h >> 16;
            return h == 0u ? 0x6D2B79F5u : h;
        }

        public static uint NextUInt(ref uint state)
        {
            if (state == 0u) state = 0x6D2B79F5u;
            uint x = state;
            x ^= x << 13;
            x ^= x >> 17;
            x ^= x << 5;
            state = x;
            return x;
        }

        public static float NextFloat01(ref uint state)
        {
            return (NextUInt(ref state) & 0x00FFFFFFu) / 16777216f;
        }

        public static float NextRange(ref uint state, float min, float max)
        {
            return min + (max - min) * NextFloat01(ref state);
        }

        /// <summary>
        /// Whether warhead should be armed right now. Fixes the bug where custom takeover bypassed stock arming.
        /// </summary>
        public static bool ShouldArm(float timeSinceSpawn, float distToTarget, bool isArmed)
        {
            if (isArmed) return false;
            if (timeSinceSpawn < ArmMinTime) return false;
            return distToTarget <= ArmRange || timeSinceSpawn >= 6.0f;
        }

        /// <summary>
        /// Choose preferred flank side (-1 = Left, +1 = Right) from ship-radar terrain masking scores.
        /// </summary>
        public static int ChoosePreferredSide(float leftMaskScore, float rightMaskScore, uint salvoSeed)
        {
            const float tieTol = 0.08f;
            if (leftMaskScore > rightMaskScore + tieTol) return -1;
            if (rightMaskScore > leftMaskScore + tieTol) return +1;
            return (salvoSeed & 1u) == 0u ? -1 : +1;
        }

        /// <summary>
        /// Monotonic Huntsman-tailored role roster for N missiles attacking the same ship:
        ///   N=1: LateJink
        ///   N=2: LateJink, FlankA
        ///   N=3 (1 bay): LateJink, FlankA, PopUpDive
        ///   N=4: LateJink, FlankA, PopUpDive, FlankB
        ///   N=5: LateJink, FlankA, PopUpDive, FlankB, LowStraight
        ///   N=6 (whole bay): LateJink(0), FlankA(0), PopUpDive(0), FlankB(0), LowStraight(0), LateJink(1)
        ///   N=7: + PopUpDive(1)
        ///   N=8 (whole bay + 2 wing pylons): + FlankA(1)
        /// </summary>
        public static List<RoleSlot> BuildRoleRoster(int count, int preferredSide)
        {
            var list = new List<RoleSlot>(Math.Max(count, 0));
            Role flankA = preferredSide < 0 ? Role.FlankLeft : Role.FlankRight;
            Role flankB = preferredSide < 0 ? Role.FlankRight : Role.FlankLeft;

            int[] laneCount = new int[5];
            void Add(Role r)
            {
                int lane = laneCount[(int)r]++;
                list.Add(new RoleSlot(r, lane));
            }

            Role[] baseOrder =
            {
                Role.LateJink,     // 1: best solo survivor
                flankA,            // 2: wide flank on land-masked/preferred side
                Role.PopUpDive,    // 3: Huntsman 3-bay salvo splits azimuth + elevation
                flankB,            // 4: opposite wide flank
                Role.LowStraight,  // 5: direct ultra-low 3.5 m arrow
                Role.LateJink,     // 6: Huntsman 6-bay full mix (all 4 attack styles)
                Role.PopUpDive,    // 7: second pop-up diver ("one or two pop up and dive")
                flankA,            // 8: Huntsman 8-missile full loadout (extra flank on masked side)
            };

            Role[] overflow = { Role.LowStraight, flankB, Role.LateJink, flankA };

            for (int i = 0; i < count; i++)
            {
                if (i < baseOrder.Length)
                    Add(baseOrder[i]);
                else
                    Add(overflow[(i - baseOrder.Length) % overflow.Length]);
            }
            return list;
        }

        /// <summary>
        /// Assigns roles cleanly across the salvo, preserving locked missiles, assigning longer paths to
        /// leading missiles and geometrically matching Left/Right flanks, and adapting smoothly when a
        /// missile is shot down so a surviving unlocked missile takes over the missing high-priority role.
        /// </summary>
        public static void AssignAndAdaptRoles(List<SalvoMember> members, int preferredSide, bool allowFullRebalance)
        {
            int n = members.Count;
            if (n == 0) return;

            var roster = BuildRoleRoster(n, preferredSide);

            // Track remaining slots needed per role (and specific lane indices)
            var remainingSlots = new List<RoleSlot>(roster);

            // 1. Locked missiles always keep their role & consume a matching slot if present.
            var assigned = new bool[n];
            for (int i = 0; i < n; i++)
            {
                var m = members[i];
                if (!m.Locked || !m.HasRole) continue;
                assigned[i] = true;
                int idx = FindSlotIndex(remainingSlots, m.Role, m.Lane);
                if (idx < 0) idx = FindSlotIndex(remainingSlots, m.Role, -1);
                if (idx >= 0) remainingSlots.RemoveAt(idx);
            }

            // 2. If not doing a full initial geometric rebalance, keep unlocked missiles whose role is still needed.
            if (!allowFullRebalance)
            {
                for (int i = 0; i < n; i++)
                {
                    if (assigned[i]) continue;
                    var m = members[i];
                    if (!m.HasRole) continue;
                    int idx = FindSlotIndex(remainingSlots, m.Role, m.Lane);
                    if (idx < 0) idx = FindSlotIndex(remainingSlots, m.Role, -1);
                    if (idx >= 0)
                    {
                        var slot = remainingSlots[idx];
                        m.Role = slot.Role;
                        m.Lane = slot.Lane;
                        members[i] = m;
                        assigned[i] = true;
                        remainingSlots.RemoveAt(idx);
                    }
                }
            }

            // 3. Assign remaining slots (new joiners, full initial rebalance, or adapting after a shootdown)
            // Assign geometrically hardest / longest roles first: FlankLeft, FlankRight, PopUpDive, LateJink, LowStraight.
            Role[] assignOrder = { Role.FlankLeft, Role.FlankRight, Role.PopUpDive, Role.LateJink, Role.LowStraight };
            for (int p = 0; p < assignOrder.Length; p++)
            {
                Role targetRole = assignOrder[p];
                while (true)
                {
                    int slotIdx = FindSlotIndex(remainingSlots, targetRole, -1);
                    if (slotIdx < 0) break;

                    int bestMember = PickBestUnassignedMember(members, assigned, targetRole);
                    if (bestMember < 0) break;

                    var slot = remainingSlots[slotIdx];
                    var m = members[bestMember];
                    // Respect range feasibility when adapting mid-flight
                    Role chosenRole = slot.Role;
                    int chosenLane = slot.Lane;
                    if (!allowFullRebalance && m.HasRole)
                    {
                        if ((chosenRole == Role.FlankLeft || chosenRole == Role.FlankRight) && m.DistToTarget < MinFlankAdaptRange)
                        {
                            // Too close to start a brand-new wide flank; take LateJink instead
                            chosenRole = Role.LateJink;
                        }
                        else if (chosenRole == Role.PopUpDive && m.DistToTarget < MinPopUpAdaptRange)
                        {
                            chosenRole = Role.LateJink;
                        }
                    }

                    m.Role = chosenRole;
                    m.Lane = chosenLane;
                    m.HasRole = true;
                    members[bestMember] = m;
                    assigned[bestMember] = true;
                    remainingSlots.RemoveAt(slotIdx);
                }
            }

            // Fallback: any still-unassigned member gets LowStraight with unique lane
            int fallbackLane = 0;
            for (int i = 0; i < n; i++)
            {
                if (assigned[i]) continue;
                var m = members[i];
                m.Role = Role.LowStraight;
                m.Lane = fallbackLane++;
                m.HasRole = true;
                members[i] = m;
            }
        }

        static int FindSlotIndex(List<RoleSlot> slots, Role role, int exactLane)
        {
            for (int i = 0; i < slots.Count; i++)
            {
                if (slots[i].Role == role && (exactLane < 0 || slots[i].Lane == exactLane))
                    return i;
            }
            return -1;
        }

        static int PickBestUnassignedMember(List<SalvoMember> members, bool[] assigned, Role role)
        {
            int best = -1;
            float bestScore = float.NegativeInfinity;
            for (int i = 0; i < members.Count; i++)
            {
                if (assigned[i]) continue;
                var m = members[i];
                float score = 0f;
                switch (role)
                {
                    case Role.FlankLeft:
                        // Prefer leading missiles (smaller DistToTarget burns off head start) and those already further left (-CrossTrack)
                        score = -m.DistToTarget * 0.6f - m.CrossTrack * 1.4f;
                        if (m.DistToTarget < MinFlankAdaptRange) score -= 50000f;
                        break;
                    case Role.FlankRight:
                        score = -m.DistToTarget * 0.6f + m.CrossTrack * 1.4f;
                        if (m.DistToTarget < MinFlankAdaptRange) score -= 50000f;
                        break;
                    case Role.PopUpDive:
                        // Prefer near-centerline missiles with enough distance to climb cleanly
                        score = -m.DistToTarget * 0.25f - Math.Abs(m.CrossTrack) * 0.8f;
                        if (m.DistToTarget < MinPopUpAdaptRange) score -= 50000f;
                        break;
                    case Role.LateJink:
                        // Prefer trailing/mid missiles
                        score = m.DistToTarget * 0.35f - Math.Abs(m.CrossTrack) * 0.2f;
                        break;
                    case Role.LowStraight:
                        // Shortest path goes to the furthest-back missile so TOT converges naturally!
                        score = m.DistToTarget * 0.8f - Math.Abs(m.CrossTrack) * 0.3f;
                        break;
                }
                // Deterministic tie-breaker on serial
                score -= m.Serial * 1e-4f;
                if (score > bestScore)
                {
                    bestScore = score;
                    best = i;
                }
            }
            return best;
        }

        /// <summary>
        /// Computes a smooth flank apex waypoint relative to target ship along salvoAxis.
        /// totStretch in [0.55..1.40] tightens (if late) or widens (if early) the flank arc for TOT sync.
        /// </summary>
        public static FlankPlan ComputeFlankPlan(
            Vec2 targetPos,
            Vec2 salvoAxis,
            float entryDist,
            int side,
            int lane,
            float totStretch,
            float sideMaskBonus)
        {
            Vec2 axis = salvoAxis.Normalized();
            Vec2 right = Vec2.RightOf(axis);
            float dEff = Clamp(entryDist, 5500f, CoordRange);
            float stretch = Clamp(totStretch, 0.55f, 1.40f);

            // Bearing off-axis: inner flank ~42 deg, outer flank ~56 deg, gently reduced at short launch ranges
            float baseBearing = lane == 0 ? 42f : 56f;
            float rangeScale = Lerp(0.45f, 1.0f, InverseLerp(5500f, 14000f, dEff));
            // Slightly tighter toward land cover if strongly masked, or wider if stretching TOT
            float bearingDeg = Clamp(baseBearing * rangeScale * Lerp(0.72f, 1.24f, InverseLerp(0.55f, 1.40f, stretch)) + sideMaskBonus * 5f, 16f, 66f);

            float apexRadius = Clamp(dEff * (lane == 0 ? 0.31f : 0.36f) * Lerp(0.80f, 1.22f, InverseLerp(0.55f, 1.40f, stretch)), 1800f, 7400f);

            float rad = bearingDeg * (float)(Math.PI / 180.0);
            // Back-azimuth from target is -axis, rotated by side * bearingDeg
            Vec2 backDir = new Vec2(-axis.X, -axis.Z);
            Vec2 apexOffset = (backDir * (float)Math.Cos(rad) + right * (side * (float)Math.Sin(rad))) * apexRadius;

            return new FlankPlan
            {
                Apex = targetPos + apexOffset,
                EntryDist = dEff,
                BearingDeg = bearingDeg,
                PassedApex = false,
            };
        }

        /// <summary>
        /// Computes horizontal aim direction for a flanking missile using smooth apex turn-in.
        /// </summary>
        public static Vec2 ComputeFlankHorizTarget(
            Vec2 pos,
            Vec2 targetPos,
            ref FlankPlan plan,
            float speed,
            float lookAheadDist)
        {
            Vec2 toTarget = targetPos - pos;
            float distTarget = toTarget.Mag;
            Vec2 toApex = plan.Apex - pos;
            float distApex = toApex.Mag;

            // Turn-in anticipation distance scaled to speed (~2.4 s -> ~1.5 km at 620 m/s)
            float turnInDist = Clamp(speed * 2.5f, 1200f, 2400f);

            // Once close to apex or closer to ship than apex is, commit smoothly to final bearing onto ship
            float apexToShip = (targetPos - plan.Apex).Mag;
            if (!plan.PassedApex && (distApex <= turnInDist || distTarget <= apexToShip * 0.88f || distTarget <= 2200f))
                plan.PassedApex = true;

            float stepDist = Math.Min(Math.Max(lookAheadDist, 450f), Math.Max(distTarget, 450f));
            if (plan.PassedApex)
                return pos + toTarget.Normalized() * stepDist;

            // Smooth blend from steering at apex to steering at target as we enter the turn-in zone.
            // Keep returned horizontal target at lookAheadDist so vertical skim pitch angle stays exact.
            float blend = SmoothStep(turnInDist * 2.10f, turnInDist * 0.85f, distApex);
            Vec2 dirApex = toApex.Normalized();
            Vec2 dirTarget = toTarget.Normalized();
            Vec2 blended = (dirApex * (1f - blend) + dirTarget * blend).Normalized();
            return pos + blended * stepDist;
        }

        /// <summary>
        /// Estimates true remaining path length (metres) for a missile given its role and geometry.
        /// </summary>
        public static float EstimateRemainingPath(
            Vec2 pos,
            Vec2 targetPos,
            Role role,
            FlankPlan flankPlan,
            bool hasFlankPlan)
        {
            float direct = (targetPos - pos).Mag;
            switch (role)
            {
                case Role.FlankLeft:
                case Role.FlankRight:
                    if (hasFlankPlan && !flankPlan.PassedApex)
                    {
                        float d1 = (flankPlan.Apex - pos).Mag;
                        float d2 = (targetPos - flankPlan.Apex).Mag;
                        // Subtract ~450 m corner-rounding shortcut
                        return Math.Max(direct, d1 + d2 - 450f);
                    }
                    return direct;

                case Role.LateJink:
                    // Account for modest lateral zig-zag path length inside 6.5 km
                    return direct + SmoothStep(650f, 6500f, direct) * 260f;

                case Role.PopUpDive:
                    // Pop-up climb + dive adds ~140 m vertical triangle excess
                    return direct + SmoothStep(900f, 3500f, direct) * 140f;

                default:
                    return direct;
            }
        }

        /// <summary>
        /// Computes shared salvo arrival time (seconds from now) so all missiles in the wave arrive
        /// within ~1-2 s of each other.
        /// </summary>
        public static float ComputeSalvoTargetTtg(List<SalvoMember> members)
        {
            if (members.Count == 0) return 0f;
            if (members.Count == 1)
                return members[0].RemainingPath / Math.Max(members[0].Speed, NominalCruiseSpeed);

            // Compute achievable arrival window [minTtg, maxTtg] for each member
            float minFeasibleCommon = 0f;
            float maxFeasibleCommon = float.PositiveInfinity;
            float sumNom = 0f;
            for (int i = 0; i < members.Count; i++)
            {
                float s = Math.Max(members[i].RemainingPath, 100f);
                float curSpd = Clamp(members[i].Speed, 300f, 820f);
                // Blend current speed with achievable cruise speeds based on remaining distance
                float fastSpd = Lerp(curSpd, FastCruiseSpeed, SmoothStep(1000f, 6000f, s));
                float slowSpd = Lerp(curSpd, SlowCruiseSpeed, SmoothStep(1500f, 7000f, s));
                float nomSpd = Lerp(curSpd, NominalCruiseSpeed, SmoothStep(1000f, 6000f, s));

                float tFast = s / Math.Max(fastSpd, 250f);
                float tSlow = s / Math.Max(slowSpd, 220f);
                if (tFast > minFeasibleCommon) minFeasibleCommon = tFast;
                if (tSlow < maxFeasibleCommon) maxFeasibleCommon = tSlow;
                sumNom += s / Math.Max(nomSpd, 250f);
            }

            float avgNom = sumNom / members.Count;
            // Aim slightly slower than the slowest missile's fast-ETA (+0.5 s margin so trailing missiles aren't pegged)
            float desired = Math.Max(avgNom, minFeasibleCommon + 0.45f);
            if (maxFeasibleCommon >= minFeasibleCommon)
                return Clamp(desired, minFeasibleCommon, maxFeasibleCommon);
            // If spread exceeds pure throttle authority, pick minFeasibleCommon so path stretching handles the early ones
            return minFeasibleCommon + 0.5f;
        }

        /// <summary>
        /// Closed-loop throttle + flank-arc stretch command to hit shared salvo TTG.
        /// </summary>
        public static void ComputeTotControl(
            float remainingPath,
            float currentSpeed,
            float distToTarget,
            float targetTtg,
            int salvoSize,
            out float throttle,
            out float flankStretch,
            out float straightPathStretchLat)
        {
            flankStretch = 1.0f;
            straightPathStretchLat = 0f;

            // Solo missile or final terminal sprint: always full throttle
            if (salvoSize <= 1 || distToTarget <= FinalSprintRange || targetTtg <= 0.5f)
            {
                throttle = MaxCruiseThrottle;
                return;
            }

            float spd = Math.Max(currentSpeed, 220f);
            float reqSpeed = remainingPath / Math.Max(targetTtg, 0.5f);
            float spdErr = reqSpeed - spd; // positive = we are late (speed up), negative = we are early (slow down)

            // Smooth proportional throttle around 0.78 nominal
            throttle = Clamp(0.78f + spdErr / 145f, MinCruiseThrottle, MaxCruiseThrottle);

            // Time error at nominal speed: positive = we are EARLY (arriving too soon), negative = LATE
            float estTtg = remainingPath / spd;
            float earlySec = targetTtg - estTtg;

            // Adjust flank arc width smoothly when > 4.5 km out
            if (distToTarget > 4500f)
            {
                // Early (+earlySec) -> widen arc up to 1.40x; Late (-earlySec) -> tighten arc down to 0.55x
                flankStretch = Clamp(1.0f + earlySec * 0.085f, 0.55f, 1.40f);
            }

            // If a LowStraight missile is STILL significantly early (> 1.4 s) even at min throttle and > 6 km out,
            // allow a gentle midcourse S-bow (smoothly fades out before 5.5 km) to soak up excess time.
            if (earlySec > 1.4f && distToTarget > 5500f)
            {
                float fade = SmoothStep(5500f, 9500f, distToTarget);
                straightPathStretchLat = Clamp((earlySec - 1.2f) * 320f, 0f, 1100f) * fade;
            }
        }

        /// <summary>
        /// Lane offset (metres) for LowStraight missiles so multiple straight skimmers never fly single-file.
        /// </summary>
        public static float StraightLaneOffset(int lane, int preferredSide)
        {
            if (lane <= 0) return 0f;
            int step = (lane + 1) / 2;
            int sign = (lane & 1) == 1 ? preferredSide : -preferredSide;
            return sign * step * 65f;
        }

        /// <summary>
        /// Unpredictable per-missile late jink state machine (replaces synchronized timeSinceSpawn sine wave).
        /// </summary>
        public static float StepLateJink(
            ref JinkState st,
            int serial,
            int lane,
            uint targetKey,
            float hDist,
            float dt)
        {
            if (!st.Initialized)
            {
                st.Rng = MixSeed(serial, targetKey, 0x51A7 + lane * 97);
                st.Sign = ((lane + serial) & 1) == 0 ? 1 : -1;
                // Stagger start distance per missile so no two missiles ever jink at the same range
                st.StartDist = 5600f + NextRange(ref st.Rng, 0f, 1200f);
                st.Timer = NextRange(ref st.Rng, 0.15f, 0.85f);
                st.TargetLat = 0f;
                st.CurrentLat = 0f;
                st.Initialized = true;
            }

            // Slight lane offset before jinking so multiple LateJink missiles never share a line at 4-8 km
            float baseLane = lane == 0 ? 0f : (((lane & 1) == 1 ? 1f : -1f) * ((lane + 1) / 2) * 85f);

            float envIn = SmoothStep(st.StartDist, st.StartDist - 900f, hDist);
            // Fade jinks cleanly by 1.35 km (~1.9 s before impact at Mach 2) so the missile always straightens onto the hull
            float envOut = SmoothStep(1350f, 2350f, hDist);
            float env = envIn * envOut;

            if (env > 0.02f)
            {
                st.Timer -= dt;
                if (st.Timer <= 0f)
                {
                    // Reverse direction 85% of the time for sharp CIWS lead spoiling, 15% unexpected double-step
                    if (NextFloat01(ref st.Rng) < 0.85f)
                        st.Sign = -st.Sign;
                    st.Timer = NextRange(ref st.Rng, 1.00f, 1.65f);
                    float amp = NextRange(ref st.Rng, 190f, 320f);
                    st.TargetLat = st.Sign * amp;
                }
            }
            else
            {
                st.TargetLat = 0f;
            }

            float desired = baseLane * SmoothStep(900f, 2400f, hDist) + st.TargetLat * env;
            // Slew-rate limit so the missile pulls crisp ~9-13 G horizontal weaves without overshooting or rolling into water
            float maxStep = 460f * dt;
            float diff = desired - st.CurrentLat;
            st.CurrentLat += Clamp(diff, -maxStep, maxStep);
            return st.CurrentLat;
        }

        /// <summary>
        /// Computes desired sea-skimming altitude AGL over open water for anti-ship roles.
        /// Never climbs to 15-17 m inside 9.5 km! Cruises at 5.0 m and drops to 3.5-4.0 m on the final run.
        /// </summary>
        public static float DesiredSeaSkimAlt(Role role, float hDist, bool isGroundTarget)
        {
            if (isGroundTarget) return SeaGroundApproachAlt;
            float finalAlt = role == Role.LateJink ? SeaJinkFinalAlt : SeaFinalAlt;
            float finalBlend = SmoothStep(3200f, 1800f, hDist);
            return Lerp(SeaCruiseAlt, finalAlt, finalBlend);
        }

        /// <summary>
        /// Multi-point terrain lookahead + damped sea-skimming altitude controller with wave-clip protection
        /// and smooth flare from high launch altitudes (up to 3.5 km down to 3.5-5 m without dipping below 0).
        /// Returns the vertical Y coordinate of the aimpoint at lookAheadDist.
        /// </summary>
        public static float ComputeSkimAimY(
            ref AltitudeState altState,
            float curY,
            float vy,
            float speed,
            float seaY,
            float curGroundY,
            bool curOverLand,
            float seaWantAlt,
            float lookAheadDist,
            TerrainSample[] forwardSamples,
            int sampleCount,
            float dt)
        {
            float spd = Math.Max(speed, 100f);
            float look = Math.Max(lookAheadDist, 250f);
            float tLook = look / spd;

            // 1. Evaluate multi-point forward terrain envelope
            float localFloor = curOverLand ? (curGroundY + LandClearAlt) : (seaY + seaWantAlt);
            float maxReqSlope = float.NegativeInfinity;
            float nearCrestY = localFloor;
            bool landAhead = curOverLand;

            for (int i = 0; i < sampleCount; i++)
            {
                var s = forwardSamples[i];
                if (s.IsLand) landAhead = true;
                float margin = s.IsLand ? LandClearAlt : seaWantAlt;
                float reqY = s.GroundY + margin;
                if (s.IsLand)
                {
                    if (s.Dist <= Math.Max(spd * 0.9f, 500f) && reqY > nearCrestY)
                        nearCrestY = reqY;
                    if (reqY > localFloor)
                    {
                        float slope = (reqY - curY) / Math.Max(s.Dist, 100f);
                        if (slope > maxReqSlope) maxReqSlope = slope;
                    }
                }
            }

            float baseTargetY = Math.Max(localFloor, nearCrestY);
            float reqClimbVy = maxReqSlope > 0f ? maxReqSlope * spd * 1.18f : 0f;
            if (maxReqSlope > float.NegativeInfinity)
            {
                float slopeTargetY = curY + maxReqSlope * look;
                if (slopeTargetY > baseTargetY) baseTargetY = slopeTargetY;
            }

            // 2. Compute safe desired vertical velocity (smooth flare from high altitude -> 5 m with zero undershoot)
            float altDiff = baseTargetY - curY; // positive = need climb, negative = need descent
            float wantVy;
            if (altDiff < -10f)
            {
                float heightAbove = -altDiff;
                // Kinematic braking curve: aFlare = 28 m/s^2 (~2.85 G vertical flare -> ultra-safe, zero wave clip)
                float maxSink = (float)Math.Sqrt(2f * 28f * heightAbove);
                float maxAngleSink = spd * (curOverLand ? 0.24f : 0.36f); // gentler push-over over ridges
                wantVy = -Math.Min(Math.Min(heightAbove * 0.60f, maxSink), maxAngleSink);
            }
            else
            {
                wantVy = Clamp(altDiff * 0.90f, -10f, spd * 0.42f);
            }
            if (reqClimbVy > 0f && reqClimbVy > wantVy) wantVy = Math.Min(reqClimbVy, spd * 0.45f);

            // 3. Bounded integral trim when settled over open sea to cancel steady-state gravity/AoA droop
            if (!landAhead && Math.Abs(altDiff) < 14f)
            {
                altState.Trim = Clamp(altState.Trim + altDiff * 1.15f * dt, -3.0f, 14.0f);
            }
            else if (landAhead)
            {
                altState.Trim = Lerp(altState.Trim, 0f, Clamp01(dt * 1.5f));
            }

            // 4. Damped PD vertical aimpoint offset + subtle gravity-droop feedforward
            float vyErr = wantVy - vy;
            float cmdVy = wantVy + vyErr * 0.85f;
            float gravLead = 0.0014f * look; // ~1.4 m at 1000 m lookahead to offset 1G level-flight AoA
            float aimDeltaY = cmdVy * tLook + altState.Trim + gravLead;

            // Clamp pitch angle during skim/terrain-following
            float maxDown = -look * 0.40f; // ~-22 deg
            float maxUp = look * 0.49f;    // ~+26 deg
            float aimY = curY + Clamp(aimDeltaY, maxDown, maxUp);

            // 5. Hard wave-clip / ground-clip guard (strong enough to overcome 1G gravity droop even during hard lateral turns!)
            float floorRef = curOverLand ? curGroundY : seaY;
            float agl = curY - floorRef;
            float aglPred = agl + vy * 0.65f;
            float guardFloor = curOverLand ? 10.0f : 2.6f;
            if (agl < guardFloor || aglPred < guardFloor * 0.85f)
            {
                float deficit = guardFloor - Math.Min(agl, aglPred);
                float rescueGain = curOverLand ? 12.0f : (0.045f * look); // ~45 m per metre deficit -> strong upward component in turns
                float rescueY = floorRef + (curOverLand ? LandClearAlt : seaWantAlt) + deficit * rescueGain;
                if (rescueY > aimY) aimY = Math.Min(rescueY, curY + look * 0.45f);
            }

            return aimY;
        }

        /// <summary>
        /// Backwards-compatible overload of ComputePopUpDive (no forward terrain profile).
        /// </summary>
        public static bool ComputePopUpDive(
            ref bool committedDive,
            float curY,
            float vy,
            float speed,
            float hDist,
            float targetY,
            float seaOrGroundY,
            float lookAheadDist,
            bool isGroundTarget,
            int lane,
            out float aimY,
            out float diveThrottle)
        {
            return ComputePopUpDive(
                ref committedDive,
                curY,
                vy,
                speed,
                speed,
                hDist,
                targetY,
                seaOrGroundY,
                lookAheadDist,
                null,
                0,
                isGroundTarget,
                lane,
                out aimY,
                out diveThrottle,
                out _);
        }

        /// <summary>
        /// Evaluates speed-, altitude-, and terrain-aware pop-up climb vs steep terminal dive for
        /// PopUpDive anti-ship role or land top-attack.
        /// Accounts for airframe G/turn-rate limits, horizontal closing speed, current vertical velocity,
        /// elevation difference, and intervening terrain ridges/valleys along the terminal path.
        /// </summary>
        public static bool ComputePopUpDive(
            ref bool committedDive,
            float curY,
            float vy,
            float speed,
            float vCloseH,
            float hDist,
            float targetY,
            float curGroundY,
            float lookAheadDist,
            TerrainSample[] forwardSamples,
            int sampleCount,
            bool isGroundTarget,
            int lane,
            out float aimY,
            out float diveThrottle,
            out float dynamicStartRange)
        {
            float spd = Math.Max(speed, 150f);
            float vh = vCloseH > 80f ? vCloseH : Math.Max(spd * 0.85f, 120f);
            float look = Math.Max(lookAheadDist, 550f);
            float impactOffset = isGroundTarget ? 0.5f : 3.5f;
            float impactY = targetY + impactOffset;
            diveThrottle = MaxCruiseThrottle;

            // 1. Analyze terrain profile along [0 .. hDist] toward the target
            float maxPathTerrainY = Math.Max(curGroundY, targetY);
            float minSafeSlope = float.NegativeInfinity;
            float maxMaskSlope = 0f; // steepest back-azimuth slope from target over an intervening ridge
            if (forwardSamples != null && sampleCount > 0)
            {
                for (int i = 0; i < sampleCount; i++)
                {
                    var s = forwardSamples[i];
                    if (s.Dist <= 20f || s.Dist >= hDist - 25f) continue;
                    float distToTgt = hDist - s.Dist;
                    float baseClear = s.IsLand ? TerminalTerrainClearAlt : 4.0f;
                    // Smoothly taper clearance to 0 right onto the target so terminal dive never pulls up short
                    float clearMargin = baseClear * SmoothStep(35f, 220f, distToTgt);
                    float reqY = s.GroundY + clearMargin;
                    if (s.IsLand && distToTgt > 60f && s.GroundY > maxPathTerrainY)
                        maxPathTerrainY = s.GroundY;

                    if (s.IsLand && distToTgt >= 180f && reqY > impactY + 30f)
                    {
                        float maskSlope = (reqY - impactY) / distToTgt;
                        if (maskSlope > maxMaskSlope) maxMaskSlope = maskSlope;
                    }

                    float slope = (reqY - curY) / Math.Max(s.Dist, 30f);
                    if (slope > minSafeSlope) minSafeSlope = slope;
                }
            }

            // Immediate ground-clip guard under the missile during terminal phase (only well before impact
            // and never predicting past the target, so a steep dive onto the target never triggers a false pull-up)
            if (isGroundTarget && hDist > 280f)
            {
                float agl = curY - curGroundY;
                float tPred = Math.Min(0.35f, (hDist - 220f) / vh * 0.50f);
                float aglPred = agl + vy * tPred;
                float floorAgl = 14.0f * SmoothStep(240f, 520f, hDist);
                if (floorAgl > 1.5f && (agl < floorAgl || aglPred < floorAgl * 0.85f))
                {
                    float deficit = floorAgl - Math.Min(agl, aglPred);
                    float rescueSlope = Clamp(0.06f + deficit * 0.022f, 0.06f, 0.38f);
                    if (rescueSlope > minSafeSlope) minSafeSlope = rescueSlope;
                }
            }

            // 2. Kinematic vertical turn authority (respecting 18 G and 38 deg/s limits with PID margin)
            float aMax = Math.Min(MaxAirframeG * Gravity, spd * MaxTurnRateRad);
            float aDivePlan = Math.Max(aMax * 0.58f + Gravity * 0.8f, 55f);

            // 3. Speed-, altitude-, and terrain-adaptive crest height, dive commit range, and pop-up start range
            float crestY;
            float commitRange;
            float startRange;
            if (isGroundTarget)
            {
                float desiredCrestAgl = Clamp(175f + spd * 0.16f, 210f, 310f);
                crestY = Math.Max(targetY + desiredCrestAgl, maxPathTerrainY + RidgeCrestMargin);

                // If a close ridge/hill masks a reverse-slope target, raise crestY enough to unmask
                // a clear dive corridor over the ridge crest (bounded so we never balloon excessively)
                if (maxMaskSlope > 0.14f)
                {
                    float effMaskSlope = Math.Min(maxMaskSlope, 0.38f);
                    float unmaskRefDist = Clamp(vh * 3.3f, 1500f, 2600f);
                    float unmaskCrestY = impactY + effMaskSlope * unmaskRefDist;
                    float maxCrestY = Math.Max(targetY + 620f, maxPathTerrainY + 360f);
                    crestY = Math.Max(crestY, Math.Min(unmaskCrestY, maxCrestY));
                }

                // Required dive distance from current/crest altitude using ZEM push-over kinematics
                float dropH = Math.Max(Math.Max(curY, crestY) - impactY, 80f);
                float tDive0 = (float)Math.Sqrt(2.35f * dropH / aDivePlan);
                float tBrakeVy = 0.25f * Math.Max(vy, 0f) / aDivePlan;
                commitRange = Clamp(Math.Max(vh * (tDive0 + tBrakeVy), dropH * 1.45f), 850f, 4800f);

                // Distance needed to climb from current altitude to crestY cleanly before commitRange
                float climbNeeded = Math.Max(crestY - curY, 0f);
                float nomClimbVy = Math.Max(spd * 0.25f, 75f);
                float climbDist = vh * (climbNeeded / nomClimbVy + 1.05f);
                startRange = commitRange + Clamp(climbDist, 750f, 3800f);
            }
            else
            {
                float speedScale = Clamp(vh / NominalCruiseSpeed, 0.72f, 1.32f);
                float crestAlt = PopUpCrestAlt + lane * 35f;
                crestY = Math.Max(Math.Max(curGroundY, targetY) + crestAlt, maxPathTerrainY + RidgeCrestMargin);
                float dropH = Math.Max(Math.Max(curY, crestY) - impactY, 80f);
                commitRange = Clamp(Math.Max(PopUpDiveCommitRange * speedScale, vh * (float)Math.Sqrt(2.6f * dropH / aDivePlan)), 1250f, 3200f);
                startRange = Math.Max(PopUpStartRange - lane * 140f, commitRange + 1100f);
            }

            dynamicStartRange = startRange;

            if (!committedDive && hDist > startRange)
            {
                aimY = 0f;
                return false;
            }

            // 4. Predictive kinematic crest braking & terrain LOS check
            float losSlope = (impactY - curY) / Math.Max(hDist, 1f);
            bool terrainBlocksDive = minSafeSlope > float.NegativeInfinity && (minSafeSlope > losSlope + 0.012f);
            float vyPos = Math.Max(vy, 0f);
            float brakeGain = (vyPos * vyPos) / (2f * aDivePlan);
            float predCrestY = curY + brakeGain;

            if (!committedDive)
            {
                bool reachedCrest = (hDist <= startRange - 450f) && (predCrestY >= crestY) && !terrainBlocksDive;
                bool forcedCommit = hDist <= commitRange;
                if (forcedCommit || reachedCrest)
                    committedDive = true;
            }

            // 5. Committed terminal dive (ZEM / PN vertical guidance + G-demand throttle + terrain clearance floor)
            if (committedDive)
            {
                float tGo = Math.Max(hDist / vh, 0.08f);
                float zemY = (impactY - curY) - vy * tGo;
                float aReqY = 3.0f * zemY / (tGo * tGo);

                // Ease throttle when high downward G is required or while clearing a masking ridge to shrink turn radius
                if (hDist > 350f && (aReqY < -38f || terrainBlocksDive))
                {
                    float severity = terrainBlocksDive
                        ? 1.0f
                        : Clamp01((-aReqY - 38f) / 65f);
                    diveThrottle = Lerp(0.80f, MinCruiseThrottle, severity);
                }

                float diveAimY;
                if (hDist <= 90f)
                {
                    diveAimY = impactY;
                }
                else
                {
                    float leadFade = SmoothStep(90f, 520f, hDist);
                    // Scale PN gain with speed and urgency so steep ridge-dives use full airframe G authority
                    float urgency = Clamp01((-aReqY - 45f) / 80f);
                    float pnGain = Lerp(0.85f, 1.35f, InverseLerp(400f, 800f, spd)) + urgency * 0.90f;
                    float maxDownLead = Math.Max(Math.Max(curY - impactY, 20f) * 1.15f, hDist * 0.48f);
                    float maxUpLead = hDist * 0.35f;
                    float leadY = Clamp(zemY * pnGain * leadFade, -maxDownLead, maxUpLead);
                    diveAimY = impactY + leadY;
                }

                // Enforce terrain clearance envelope along the terminal dive path
                if (minSafeSlope > float.NegativeInfinity)
                {
                    float minSafeVy = minSafeSlope * vh;
                    float extraSlope = vy < minSafeVy ? Clamp((minSafeVy - vy) / vh * 0.65f, 0f, 0.22f) : 0f;
                    float terrainFloorAimY = curY + Clamp(minSafeSlope + extraSlope, -0.65f, 0.48f) * hDist;
                    if (terrainFloorAimY > diveAimY)
                        diveAimY = terrainFloorAimY;
                }

                aimY = diveAimY;
                return true;
            }

            // 6. Pop-up climb to crestY with predictive level-off and terrain clearance
            // If an intervening ridge is masking a lower valley target, ease throttle early to tighten the upcoming dive turn
            if (isGroundTarget && terrainBlocksDive && maxPathTerrainY > targetY + 80f)
                diveThrottle = MinCruiseThrottle;

            float distToCommit = Math.Max(hDist - commitRange, 350f);
            float tClimb = Math.Max(distToCommit / vh, 0.6f);
            float altErr = crestY - (curY + vy * Math.Min(tClimb * 0.45f, 0.90f));
            float wantClimbVy = Clamp(altErr / Math.Min(tClimb, 2.0f), -35f, spd * 0.34f);

            if (minSafeSlope > float.NegativeInfinity)
            {
                float terrainReqVy = minSafeSlope * vh * 1.15f;
                if (terrainReqVy > wantClimbVy)
                    wantClimbVy = Math.Min(terrainReqVy, spd * 0.44f);
            }

            float cmdVy = wantClimbVy + (wantClimbVy - vy) * 0.70f;
            float climbSlope = Clamp(cmdVy / vh, -0.18f, 0.42f);
            if (minSafeSlope > float.NegativeInfinity && minSafeSlope > climbSlope)
                climbSlope = Clamp(minSafeSlope, -0.18f, 0.46f);

            aimY = curY + climbSlope * look;
            return true;
        }
    }
}
#endif
