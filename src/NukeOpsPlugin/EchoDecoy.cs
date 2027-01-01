using System;
using System.Collections.Generic;
using System.Globalization;
using HarmonyLib;
using UnityEngine;

namespace NukeOps.NX
{
    // ECHO Towed Active Radar Decoy runtime driver (gated by paired bay geometry or NXECHO).
    // Mirrors HadesDefence.cs conventions:
    //   - zero effect on nx, taipan, vanilla aircraft, or any Huntsman without paired bays or the NXECHO marker
    //   - NOMNOM Policy 4: off in multiplayer unless the host runs the mod and allows automation (Modes.MpBlocked, EchoDecoyRules.AutoAllowed)
    //   - zero heap allocations in FixedUpdate / seeker postfixes
    //   - fail-open exception guards: on error, logs once and cleanly disables for that aircraft
    //
    // Hook points (verified against installed Assembly-CSharp.dll):
    //   - Aircraft.Awake postfix: attach EchoDecoyDriver when fitted
    //   - ARHSeeker.Seek postfix / SARHSeeker.Seek postfix: re-aim captured missiles at the towed
    //     decoy and move their proximity fuse onto the decoy body (so the warhead detonates on ECHO).
    //   - Missile.Detonate postfix: a captured missile whose own fuse fires at the decoy destroys it.
    //
    static class EchoDecoy
    {
        internal const string Section = "ECHO Towed Decoy";
        internal const string Key = "Automatic towed decoy";
        internal const string Description = "Automatically deploys an aft ventral towed active radar decoy against incoming ARH/SARH missiles (angle-dependent; never affects IR/ARM). Online only if the host allows automation.";
        internal const string MarkerName = "NXECHO";

        internal static readonly Dictionary<Aircraft, EchoDecoyDriver> ByAircraft = new Dictionary<Aircraft, EchoDecoyDriver>();
        static readonly Dictionary<Missile, EchoDecoyDriver> Captured = new Dictionary<Missile, EchoDecoyDriver>();
        static readonly HashSet<Missile> CapturedHoj = new HashSet<Missile>();

        static AccessTools.FieldRef<MissileSeeker, Missile> seekerMissile;
        static AccessTools.FieldRef<ARHSeeker, bool> arhHomeOnJam;
        static AccessTools.FieldRef<ARHSeeker, float> arhJamTolerance;
        static AccessTools.FieldRef<SARHSeeker, float> sarhJamTolerance;
        static bool settingOn = true, installed;
        internal static BepInEx.Configuration.ConfigEntry<bool> Setting;

        internal static bool Multiplayer => GameManager.gameState == GameState.Multiplayer;
        internal static BepInEx.Configuration.ConfigEntry<KeyCode> ManualKey;
        internal static bool On => installed && !Modes.Vanilla && !Modes.MpBlocked;
        internal static bool Automatic => installed && !Modes.Vanilla && EchoDecoyRules.AutoAllowed(Setting != null ? Modes.Read(Setting) : settingOn, Modes.MpBlocked);

        internal static void SetEnabled(bool enabled)
        {
            settingOn = enabled;
            if (!On)
            {
                foreach (var d in ByAircraft.Values)
                    if (d != null) d.Stop("disabled");
            }
        }

        internal static void Apply(Harmony harmony)
        {
            try
            {
                seekerMissile = AccessTools.FieldRefAccess<MissileSeeker, Missile>("missile");
                arhHomeOnJam = AccessTools.FieldRefAccess<ARHSeeker, bool>("homeOnJam");
                arhJamTolerance = AccessTools.FieldRefAccess<ARHSeeker, float>("jamTolerance");
                sarhJamTolerance = AccessTools.FieldRefAccess<SARHSeeker, float>("jamTolerance");
                GameManager.OnGameStateChanged.AddListener(() => SetEnabled(settingOn));

                EchoStation.Install(harmony);
                var awake = AccessTools.Method(typeof(Aircraft), "Awake");
                if (awake != null)
                    harmony.Patch(awake, postfix: new HarmonyMethod(typeof(EchoDecoy), nameof(AfterAwake)));

                var arhSeek = AccessTools.Method(typeof(ARHSeeker), "Seek");
                if (arhSeek != null)
                    harmony.Patch(arhSeek, postfix: new HarmonyMethod(typeof(EchoDecoy), nameof(AfterSeekerSeek)));

                var sarhSeek = AccessTools.Method(typeof(SARHSeeker), "Seek");
                if (sarhSeek != null)
                    harmony.Patch(sarhSeek, postfix: new HarmonyMethod(typeof(EchoDecoy), nameof(AfterSeekerSeek)));
                var detonate = AccessTools.Method(typeof(Missile), "Detonate");
                if (detonate != null)
                    harmony.Patch(detonate, postfix: new HarmonyMethod(typeof(EchoDecoy), nameof(AfterDetonate)));
                else Plugin.Log.LogWarning("ECHO: Missile.Detonate not found; a missile bursting by its own fuse will not destroy the decoy");
                installed = awake != null && arhSeek != null && sarhSeek != null;
                Plugin.Log.LogInfo("ECHO ladder integration installed="+installed);
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning("ECHO: failed to apply patches (disabled): " + e.Message);
            }
        }

        static void AfterAwake(object __instance)
        {
            try
            {
                var ac = __instance as Aircraft;
                if (ac == null || !NxOwn.Is(ac)) return;
                Transform marker = null;
                for (int i = 0; i < ac.transform.childCount; i++)
                {
                    var c = ac.transform.GetChild(i);
                    if (c.name == MarkerName) { marker = c; break; }
                }
                if (!installed || Modes.Vanilla || Modes.MpBlocked || ac.GetComponent<EchoDecoyDriver>() != null) return;
                // The 0.35 prefab ships two static bays without the optional tuning marker.
                if(marker==null && (!EchoDecoyDriver.FindChild(ac.transform,"CMDOOR_Echo_1_L") ||
                    !EchoDecoyDriver.FindChild(ac.transform,"CMDOOR_Echo_1_R")))return;
                // Defaults from nx_echo_huntsmen.json. Only the defence ladder can spend a charge.
                var p = new Dictionary<string, string>{
                    ["tow_length_m"]="100.0",
                    ["deploy_speed_mps"]="45.0",
                    ["sag_m"]="3.5",
                    ["destroy_radius_m"]="12.0",
                    ["burst_radius_m"]="30.0",
                    ["memory_s"]="1.0",
                    ["min_time_to_go_s"]="1.5",
                    ["max_capture_range_m"]="18000.0",
                    ["clearance_m"]="30.0",
                    ["hold_clearance_m"]="20.0",
                    ["capture_chance"]="0.90",
                    ["jam_tolerance_weight"]="0.25",
                    ["home_on_jam_bonus"]="0.10",
                    ["count_per_sortie"]="2",
                    ["assess_interval_s"]="0.2",
                    ["open_deg"]="105.0",
                    ["open_speed"]="10.0",
                    ["close_speed"]="2.0",
                    ["stow_after_s"]="1.5",
                    ["spring_k"]="14.0",
                    ["damping"]="4.2",
                    ["lateral_sway_gain"]="0.35",
                    ["segments"]="16",
                    ["width_start_m"]="0.035",
                    ["width_end_m"]="0.025",
                };
                for (int i = 0; marker != null && i < marker.childCount; i++)
                {
                    string n = marker.GetChild(i).name;
                    int eq = n.IndexOf('=');
                    if (eq > 0) p[n.Substring(0, eq)] = n.Substring(eq + 1);
                }
                var cfg = EchoConfig.Parse(p, out string why);
                if (cfg == null)
                {
                    Plugin.Log.LogWarning($"ECHO on {ac.name}: marker unusable ({why})");
                    return;
                }
                ac.gameObject.AddComponent<EchoDecoyDriver>().Init(ac, cfg);
            }
            catch (Exception e)
            {
                Plugin.Log.LogError("ECHO attach failed: " + e);
            }
        }

        // Zero-alloc postfix on ARHSeeker.Seek / SARHSeeker.Seek: only runs for missiles actively captured by a local decoy.
        static void AfterSeekerSeek(MissileSeeker __instance)
        {
            if (Captured.Count == 0 || !On || __instance == null || seekerMissile == null) return;
            var m = seekerMissile(__instance);
            if (m == null || m.disabled) return;
            if (!Captured.TryGetValue(m, out var drv) || drv == null || !(drv.IsTowed || drv.OnMemory(m))) return;
            drv.SteerCapturedMissile(m);
        }

        static void AfterDetonate(Missile __instance)
        {
            if (Captured.Count == 0 || !On || ReferenceEquals(__instance, null)) return;
            if (Captured.TryGetValue(__instance, out var drv) && drv != null) drv.CapturedBurst(__instance);
        }

        internal static bool IsCapturedBy(Missile m, EchoDecoyDriver drv)
            => m != null && Captured.TryGetValue(m, out var d) && d == drv;

        internal static void MarkCaptured(Missile m, EchoDecoyDriver drv)
        {
            if (m != null && drv != null) Captured[m] = drv;
        }

        internal static void ClearCaptured(Missile m)
        {
            if (!ReferenceEquals(m,null)) Captured.Remove(m);
        }

        internal static void ReadSeekerMeta(Missile m, out bool homeOnJam, out float jamTolerance)
        {
            homeOnJam = false;
            jamTolerance = EchoDecoyRules.StockJamTolerance;
            if (m == null) return;
            var arh = m.GetComponent<ARHSeeker>();
            if (arh != null)
            {
                if (arhHomeOnJam != null) homeOnJam = arhHomeOnJam(arh);
                if (arhJamTolerance != null) jamTolerance = arhJamTolerance(arh);
                return;
            }
            var sarh = m.GetComponent<SARHSeeker>();
            if (sarh != null && sarhJamTolerance != null)
                jamTolerance = sarhJamTolerance(sarh);
        }
    }

    sealed class EchoConfig
    {
        public EchoParams p;
        public int countPerSortie;
        public float assessIntervalS;
        public float hatchOpenDeg, hatchOpenSpeed, hatchCloseSpeed, hatchStowAfterS;
        public float springK, damping, lateralSwayGain;
        public int cableSegments;
        public float cableWidthStart, cableWidthEnd;


        static readonly string[] Keys = {
            "tow_length_m", "deploy_speed_mps", "sag_m", "destroy_radius_m", "burst_radius_m", "memory_s",
            "min_time_to_go_s", "max_capture_range_m", "clearance_m", "hold_clearance_m",
            "capture_chance", "jam_tolerance_weight", "home_on_jam_bonus",
            "count_per_sortie", "assess_interval_s", "open_deg", "open_speed", "close_speed",
            "stow_after_s", "spring_k", "damping", "lateral_sway_gain", "segments",
            "width_start_m", "width_end_m", // deployment policy comes from the live BepInEx setting
        };

        internal static EchoConfig Parse(Dictionary<string, string> d, out string why)
        {
            foreach (var k in Keys) if (!d.ContainsKey(k)) { why = "missing " + k; return null; }
            float F(string k) => float.Parse(d[k], NumberStyles.Float, CultureInfo.InvariantCulture);
            int I(string k) => int.Parse(d[k], NumberStyles.Integer, CultureInfo.InvariantCulture);
            try
            {
                var c = new EchoConfig
                {
                    p = new EchoParams
                    {
                        towLengthM = F("tow_length_m"),
                        deploySpeedMps = F("deploy_speed_mps"),
                        sagM = F("sag_m"),
                        destroyRadiusM = F("destroy_radius_m"),
                        burstRadiusM = F("burst_radius_m"),
                        memoryS = F("memory_s"),
                        minTimeToGoS = F("min_time_to_go_s"),
                        maxCaptureRangeM = F("max_capture_range_m"),
                        clearanceM = F("clearance_m"),
                        holdClearanceM = F("hold_clearance_m"),
                        captureChance = F("capture_chance"),
                        jamToleranceWeight = F("jam_tolerance_weight"),
                        homeOnJamBonus = F("home_on_jam_bonus"),
                    },
                    countPerSortie = I("count_per_sortie"),
                    assessIntervalS = F("assess_interval_s"),
                    hatchOpenDeg = F("open_deg"),
                    hatchOpenSpeed = F("open_speed"),
                    hatchCloseSpeed = F("close_speed"),
                    hatchStowAfterS = F("stow_after_s"),
                    springK = F("spring_k"),
                    damping = F("damping"),
                    lateralSwayGain = F("lateral_sway_gain"),
                    cableSegments = Math.Max(4, I("segments")),
                    cableWidthStart = F("width_start_m"),
                    cableWidthEnd = F("width_end_m"),
                    
                };
                if (c.p.towLengthM <= 0f || c.p.deploySpeedMps <= 0f || c.countPerSortie < 1 || c.assessIntervalS <= 0f)
                { why = "value out of range"; return null; }
                why = null;
                return c;
            }
            catch (FormatException e) { why = e.Message; return null; }
        }
    }

    public sealed class EchoDecoyDriver : MonoBehaviour
    {
        const int MaxMissiles = 32;

        internal Aircraft Aircraft;
        internal bool PilotCut { get; private set; }
        internal void ResumeAutomatic() => PilotCut=false;
        readonly Dictionary<Missile,float> weakSince=new Dictionary<Missile,float>(MaxMissiles);
        EchoCable line;
        EchoHardware hardware;
        Quaternion pose;
        static Material cableMaterial;
        static Material TowMaterial()
        {
            if(cableMaterial)return cableMaterial;
            var shader=Shader.Find("Universal Render Pipeline/Lit") ?? Shader.Find("Sprites/Default");
            if(!shader)return null;
            cableMaterial=new Material(shader){name="ECHO cable",color=new Color(.105f,.105f,.11f)};
            return cableMaterial;
        }
        internal EchoConfig Cfg;
        internal EchoState State { get; private set; } = EchoState.Stowed;
        internal int Remaining { get; private set; }
        internal bool IsTowed => (State == EchoState.Deploying || State == EchoState.Towed) && decoyBody != null;

        Transform hatchL, hatchR;
        Transform anchorL, anchorR;
        Transform activeAnchor;
        float cableLenM;
        float nextAssess;
        bool broken;

        GameObject decoyObj;
        Transform decoyBody;
        Rigidbody decoyRb;
        LineRenderer cableLine;
        Vector3[] cablePts;
        Vector3 decoyPosWorld;
        Vector3 decoyVelWorld;
        readonly List<Missile> activeCaptured = new List<Missile>(MaxMissiles);
        readonly List<Missile> scratchRemove = new List<Missile>(MaxMissiles);
        // Each missile's one roll: true, the decoy can take it; false, it saw through it. Kept from the first decoy to the spare.
        readonly Dictionary<Missile,bool> fooled=new Dictionary<Missile,bool>(MaxMissiles);
        // Where each captured missile was relative to the decoy at the last physics step.
        readonly Dictionary<Missile,Vector3> passing=new Dictionary<Missile,Vector3>(MaxMissiles);
        bool burstOnDecoy;
        // Seeker memory: when a missile destroys the decoy, the ones close behind it fly on to where it was, along its last course,
        // for memoryS (as the game's own radar seekers coast on the last known position). The unseen body carries their aim and fuse.
        GameObject ghostObj;
        Transform ghostBody;
        Rigidbody ghostRb;
        GlobalPosition ghostAt;      // survives a floating-origin jump
        Vector3 ghostVel;
        float ghostUntil;
        readonly List<Missile> onMemory=new List<Missile>(MaxMissiles);
        internal bool OnMemory(Missile m) => onMemory.Count>0 && ghostBody && onMemory.Contains(m);
        internal bool Resisted(Missile m) => m && fooled.TryGetValue(m,out bool taken) && !taken;
        // A captured missile flies on the decoy's signal. When a notch or the jammer makes it lose the aircraft, the game clears its
        // target; it stays with the decoy. Only a missile sent after somebody else is let go.
        bool Ours(Missile m) => m.targetID==Aircraft.persistentID || m.targetID.NotValid;
        // Only a successful seeker callback confirms a redirect. An assessment
        // roll alone (or the line being out) is not confirmation.
        readonly Dictionary<Missile,float> redirects=new Dictionary<Missile,float>(MaxMissiles);
        internal bool Holding(Missile m) => m && !m.disabled && Aircraft && (IsTowed || OnMemory(m)) &&
            Ours(m) && redirects.TryGetValue(m,out var stamp) &&
            Time.time-stamp<=.45f && EchoDecoy.IsCapturedBy(m,this);
        internal int Held {
            get {
                int count=0;
                for(int i=0;i<activeCaptured.Count;i++) if(Holding(activeCaptured[i])) count++;
                return count;
            }
        }
        internal bool Full => IsTowed && activeCaptured.Count >= EchoDecoyRules.MaxHeld;
        internal int Closing { get; private set; }
        internal float LastRedirect { get; private set; }=-10;
        internal float EndUntil { get; private set; }=-10;
        internal bool Hit { get; private set; }
        internal string Status {
            get {
                if(!IsTowed) return Time.time<EndUntil ? (Hit?"DECOY HIT":"DECOY CUT") : null;
                if(Time.time<hitUntil) return "DECOY HIT";          // the spare may already be on its way out
                if(Proxy) return "DECOY OUT";
                int held=Held;
                if(held>0) {
                    int total=Mathf.Max(held,Closing);
                    if(total!=shownTotal || held!=shownHeld) {
                        shownTotal=total; shownHeld=held;
                        summary="DECOY HAS "+held+" OF "+total;
                    }
                    return summary;
                }
                return Ignored ? "DECOY IGNORED" : "DECOY OUT";
            }
        }
        float hitUntil=-10;
        internal bool Fitted => !broken && (anchorL || anchorR);
        /// <summary>Fully out with a radar missile closing, and none of them is following it.</summary>
        internal bool Ignored => !Proxy && State==EchoState.Towed && Closing>0 && Held==0;
        int shownHeld,shownTotal;
        string summary;

        internal void Init(Aircraft ac, EchoConfig cfg)
        {
            Aircraft = ac;
            Cfg = cfg;
            Remaining = cfg.countPerSortie;
            EchoDecoy.ByAircraft[ac] = this;

            hatchL = FindChild(ac.transform, "CMDOOR_Echo_1_L");
            hatchR = FindChild(ac.transform, "CMDOOR_Echo_1_R");
            anchorL = FindChild(ac.transform, "EJECT_Echo_1_L") ?? hatchL;
            anchorR = FindChild(ac.transform, "EJECT_Echo_1_R") ?? hatchR;


            Plugin.Log.LogInfo($"ECHO on {ac.name}: {Remaining} decoy(s), tow {cfg.p.towLengthM:F0} m, clearance {cfg.p.clearanceM:F0} m, chance {cfg.p.captureChance:P0}");
        }

        internal static Transform FindChild(Transform root, string target)
        {
            if (root == null) return null;
            if (root.name == target) return root;
            for (int i = 0; i < root.childCount; i++)
            {
                var found = FindChild(root.GetChild(i), target);
                if (found != null) return found;
            }
            return null;
        }

        bool Mine => Aircraft && Aircraft.LocalSim && GameManager.IsLocalAircraft(Aircraft);
        bool Served => HostDefence.Served(Aircraft);                 // on the host, another player's aircraft
        bool Proxy => Mine && GameManager.gameState == GameState.Multiplayer && !Aircraft.IsServer;   // we joined

        // A served aircraft's body is moved by the network, so its speed is measured from where it is.
        Vector3 tracked, trackedAt;
        bool hasTracked;
        void Track(float dt)
        {
            if (!Served || dt <= 0f) { hasTracked = false; return; }
            var at = Aircraft.GlobalPosition().AsVector3();
            if (hasTracked) tracked = Vector3.Lerp(tracked, (at - trackedAt) / dt, .2f);
            else tracked = Aircraft.rb ? Aircraft.rb.velocity : Vector3.zero;
            trackedAt = at; hasTracked = true;
        }
        Vector3 Speed(Vector3 point) => Served ? tracked : Aircraft.rb.GetPointVelocity(point);

        // One short press of the stock countermeasure button on the TOW station: the game carries it to the host.
        System.Collections.IEnumerator PressForHost()
        {
            var cm = Aircraft.countermeasureManager;
            int station = EchoStation.IndexIn(cm);
            if (station < 0) yield break;
            byte? before = cm.activeIndex;
            Aircraft.Countermeasures(true, (byte)station);
            yield return new WaitForSeconds(.15f);
            if (!Aircraft) yield break;
            Aircraft.Countermeasures(false, (byte)station);
            yield return new WaitForSeconds(.25f);
            if (Aircraft && before.HasValue) Aircraft.Countermeasures(false, before);
        }

        internal bool AutoReady => !PilotCut && EchoDecoy.Automatic && Ready;
        bool triedStation;
        internal void DeployManual()
        {
            RequestDeploy();
        }

        float launchedAt;
        // The countermeasure button with TOW selected: launches, or cuts the decoy already out.
        internal void PressStation()
        {
            if (!IsTowed) RequestDeploy();
            // Not straight after a launch: a press that crosses an automatic one (or a joined player's forwarded one coming back) must not throw the new decoy away.
            else if (Time.time - launchedAt >= EchoDecoyRules.CutGuardS) PilotRelease();
        }
        void PilotRelease() { PilotCut=true; Cut("pilot"); }

        void Update()
        {
            if (!triedStation && EchoDecoy.On && Aircraft && (Mine || Served) && Aircraft.countermeasureManager!=null &&
                (anchorL || anchorR))
            {
                triedStation=true;
                try {
                    gameObject.AddComponent<EchoStation>().Bind(this);
                    Plugin.Log.LogInfo("ECHO TOW registered, charges="+Remaining);
                }
                catch (Exception ex) { Plugin.Log.LogWarning("ECHO station unavailable: "+ex); }
            }
            var key=EchoDecoy.ManualKey;
            if (key==null || key.Value==KeyCode.None || !Input.GetKeyDown(key.Value) ||
                Time.timeScale<=0 || HuntsmenRadarMap.TypingInField() || !Aircraft ||
                !Aircraft.LocalSim || !GameManager.IsLocalAircraft(Aircraft)) return;
            if(Input.GetKey(KeyCode.LeftShift) || Input.GetKey(KeyCode.RightShift))
            {
                if(IsTowed) PilotRelease();
                return;
            }
            if(Ready) DeployManual();
        }

        void FixedUpdate()
        {
            if (broken) return;
            try { Tick(Time.fixedDeltaTime, Time.timeSinceLevelLoad); }
            catch (Exception e)
            {
                broken = true;
                Stop("driver error");
                Plugin.Log.LogError("ECHO failed (disabled for this aircraft): " + e.Message);
            }
        }

        void Tick(float dt, float now)
        {
            if (Aircraft == null || Aircraft.disabled || !(Aircraft.LocalSim || Served) || !EchoDecoy.On)
            {
                Stop("inactive");
                return;
            }

            Track(dt);
            StepMemory(dt, now);
            if (IsTowed && (!activeAnchor || !(GameManager.IsLocalAircraft(Aircraft) || Served) || !Aircraft.rb))
            { Cut("station lost"); return; }
            if (!IsTowed) return;
            // Keep paying out and assessing across quiet gaps between attacks.
            StepCableAndDecoy(dt);
            // Hits before the review: a missile that has just gone through the decoy reads as "past it" there and would be let go.
            if(IsTowed)CheckDecoyHit();
            // A joined player's copy only draws the decoy: the missiles are the host's.
            if (IsTowed && !Proxy && now >= nextAssess)
            {
                nextAssess = now + Cfg.assessIntervalS;
                AssessThreats(now);
            }
        }

        void AssessThreats(float now)
        {
            Closing=0;
            // Missiles already taken first. They are judged against the decoy, which is what they fly at: from ahead they pass
            // beside the aircraft on the way to it, and letting go there would hand the fuse back at the closest point.
            for (int i = activeCaptured.Count - 1; i >= 0; i--)
            {
                var m = activeCaptured[i];
                if (Keeps(m, now)) { Closing++; continue; }
                Release(m);
                activeCaptured.RemoveAt(i);
            }
            ForgetGone();

            var mw = Aircraft.GetMissileWarningSystem();
            IList<Missile> known = Served ? LiveMissiles.All() : mw != null ? mw.knownMissiles : null;
            if (known == null) return;

            Vector3 acPos = Aircraft.transform.position;
            Vector3 acVel = Served ? tracked : Aircraft.rb != null ? Aircraft.rb.velocity : Vector3.zero;
            for (int i = 0; i < known.Count; i++)
            {
                var m = known[i];
                if (m == null || m.disabled || m.targetID != Aircraft.persistentID || EchoDecoy.IsCapturedBy(m, this)) continue;
                string st = m.GetSeekerType();
                if (!EchoDecoyRules.IsEligibleSeeker(st)) continue;

                Vector3 toMissile = m.transform.position - acPos;
                float dist = toMissile.magnitude;
                Vector3 relVel = m.transform.forward * m.speed - acVel;
                float closing = dist > 0.01f ? -Vector3.Dot(toMissile, relVel) / dist : 0f;
                if (closing <= 0.001f) continue;
                Closing++;
                if (!EchoDecoyRules.InReach(false, Clearance(toMissile), dist, dist / closing, Cfg.p)) continue;
                if (Full) continue;                              // no roll: it keeps its chance for a free place or the spare
                if (!fooled.TryGetValue(m, out bool taken))
                {
                    EchoDecoy.ReadSeekerMeta(m, out bool hoj, out float jamTol);
                    float chance = EchoDecoyRules.CaptureChance(st, hoj, jamTol, Cfg.p);
                    fooled[m] = taken = UnityEngine.Random.value < chance;
                    if (!taken) Plugin.Log.LogInfo($"ECHO resisted by {m.name} (chance {chance:P0})");
                }
                if (!taken) continue;
                EchoDecoy.MarkCaptured(m, this);
                activeCaptured.Add(m);
                DivertFuse(m, decoyBody, decoyRb);
                Plugin.Log.LogInfo($"ECHO captured {m.name} at {dist:F0} m, {dist / closing:F1} s");
            }
        }

        // How far from the aircraft a missile there passes on its way to the decoy, with the decoy where it is now (also while it
        // is paying out, and in a turn, when it is not straight behind).
        float Clearance(Vector3 toMissile)
        {
            Vector3 toDecoy = decoyPosWorld - Aircraft.transform.position;
            return EchoDecoyRules.ApproxMissDistanceM(toDecoy.magnitude, 180f - Vector3.Angle(toDecoy, toMissile));
        }

        bool Keeps(Missile m, float now)
        {
            if (m == null || m.disabled || !Ours(m) || !EchoDecoyRules.IsEligibleSeeker(m.GetSeekerType())) return false;
            Vector3 fromDecoy = m.transform.position - decoyPosWorld;
            if (Vector3.Dot(fromDecoy, m.transform.forward * m.speed - decoyVelWorld) >= 0f) return false;      // went past it
            Vector3 toMissile = m.transform.position - Aircraft.transform.position;
            if (EchoDecoyRules.InReach(true, Clearance(toMissile), toMissile.magnitude, 0f, Cfg.p)) { weakSince.Remove(m); return true; }
            // Bridge brief turns, independently per missile.
            if (!weakSince.TryGetValue(m, out float start)) weakSince[m] = start = now;
            return now - start < .6f;
        }

        void ForgetGone()
        {
            scratchRemove.Clear();
            foreach (var pair in fooled) if (!pair.Key || pair.Key.disabled) scratchRemove.Add(pair.Key);
            for (int i = 0; i < scratchRemove.Count; i++) fooled.Remove(scratchRemove[i]);
        }

        internal bool Ready => !broken && isActiveAndEnabled && EchoDecoy.On && Aircraft && !Aircraft.disabled
            && (Mine || Served) && Aircraft.rb && Remaining>0
            && State==EchoState.Stowed && (anchorL || anchorR);
        internal bool RequestDeploy()
        {
            if(!Ready)return false;
            try {
                DeployNext(Time.timeSinceLevelLoad);
                // Not already on the button: tell the host, whose copy of this aircraft deploys the decoy that counts.
                if (IsTowed && Proxy && !Aircraft.countermeasureTrigger) StartCoroutine(PressForHost());
                return IsTowed;
            }
            catch(Exception e){broken=true; Cut("deployment failure"); Plugin.Log.LogWarning("ECHO: "+e.Message);return false;}
        }

        void DeployNext(float now)
        {
            Remaining--;
            // Alternate left/right bays per sortie decoy
            bool useLeft = (Cfg.countPerSortie - Remaining) % 2 == 1;
            if(!anchorL)useLeft=false;
            if(!anchorR)useLeft=true;
            // Aircraft.Awake postfix order varies. Look up the fitted guide at launch.
            activeAnchor = FindChild(Aircraft.transform, useLeft ? "EJECT_Echo_1_L" : "EJECT_Echo_1_R")
                ?? (useLeft ? anchorL : anchorR);
            Closing=0; LastRedirect=EndUntil=-10; Hit=burstOnDecoy=false;
            State=EchoState.Deploying;
            launchedAt=Time.time;
            decoyObj=new GameObject("ECHO_Decoy_Active");
            decoyBody=decoyObj.transform;
            var anchor=activeAnchor.position;
            var aft=(-Aircraft.transform.forward-.18f*Aircraft.transform.up).normalized;
            line=new EchoCable(Mathf.Max(24,Cfg.cableSegments),aft,Speed(anchor),Cfg.p.deploySpeedMps);
            cablePts=new Vector3[line.nodes.Length];
            cableLenM=line.Paid;
            pose=Quaternion.LookRotation(-aft,Aircraft.transform.up);
            decoyPosWorld=anchor+line.nodes[line.nodes.Length-1]-pose*EchoHardware.Socket;
            decoyVelWorld=line.TipVelocity;
            decoyBody.SetPositionAndRotation(decoyPosWorld,pose);
            decoyRb=decoyObj.AddComponent<Rigidbody>();
            decoyRb.isKinematic=true;
            decoyRb.useGravity=false;
            decoyRb.interpolation=RigidbodyInterpolation.Interpolate;
            hardware=new EchoHardware(decoyBody);
            cableLine=decoyObj.AddComponent<LineRenderer>();
            cableLine.sharedMaterial=TowMaterial();
            cableLine.useWorldSpace=true;
            cableLine.positionCount=cablePts.Length;
            cableLine.startWidth=.004f;
            cableLine.endWidth=.0032f;
            cableLine.numCornerVertices=2;
            cableLine.shadowCastingMode=UnityEngine.Rendering.ShadowCastingMode.Off;
            cableLine.receiveShadows=false;
            PilotCut=false;
            DrawLine();
            Plugin.Log.LogInfo($"ECHO deployed ({(useLeft ? "L" : "R")} bay); {Remaining} remaining");
        }

        void StepCableAndDecoy(float dt)
        {
            if (!decoyBody || !activeAnchor || line==null)return;
            var anchor=activeAnchor.position;
            var speed=Speed(anchor);
            int n=line.nodes.Length-1;
            var previous=decoyPosWorld;
            line.Advance(dt,speed,Physics.gravity,Cfg.p.towLengthM,Cfg.p.deploySpeedMps);
            cableLenM=line.Paid;
            if(cableLenM>=Cfg.p.towLengthM)State=EchoState.Towed;
            var lead=line.nodes[n-1]-line.nodes[n];
            if(lead.sqrMagnitude>.000001f){
                // Follow the last span, transporting roll continuously through steep manoeuvres.
                var desired=Quaternion.FromToRotation(pose*Vector3.forward,lead.normalized)*pose;
                pose=Quaternion.RotateTowards(pose,desired,300f*dt);
            }
            hardware.Open(cableLenM);
            decoyPosWorld=anchor+line.nodes[n]-pose*EchoHardware.Socket;
            decoyVelWorld=line.TipVelocity;
            // Never interpolate or sweep through a floating-origin jump.
            if((decoyPosWorld-previous-speed*dt).sqrMagnitude>2500f){
                decoyRb.position=decoyPosWorld;
                decoyRb.rotation=pose;
            }else{
                if(Physics.Linecast(previous,decoyPosWorld,PhysicsLayers.StaticsMask,QueryTriggerInteraction.Ignore)){
                    Cut("terrain contact");return;
                }
                decoyRb.MovePosition(decoyPosWorld);
                decoyRb.MoveRotation(pose);
            }
        }

        void LateUpdate()
        {
            if(IsTowed && activeAnchor && cableLine && line!=null) DrawLine();
        }

        void DrawLine()
        {
            int n=cablePts.Length-1;
            var origin=activeAnchor.position;
            var socket=decoyBody.TransformPoint(EchoHardware.Socket);
            var correction=socket-origin-line.nodes[n];
            // Match the rendered (interpolated) transforms, even between physics ticks.
            if(correction.sqrMagnitude>2500f){cableLine.enabled=false;return;}
            cableLine.enabled=true;
            for(int i=0;i<=n;i++)cablePts[i]=origin+line.nodes[i]+correction*(i/(float)n);
            cablePts[n]=socket;
            cableLine.SetPositions(cablePts);
        }

        // One missile, one decoy. Either the missile's own fuse has fired beside it (CapturedBurst), or it is passing within
        // destroyRadiusM and its warhead is set off here. Never only remove the decoy: the missile would fly on, and from behind
        // the aircraft is straight ahead of it.
        void CheckDecoyHit()
        {
            if (burstOnDecoy) { Cut("decoy hit"); return; }
            for (int i = 0; i < activeCaptured.Count; i++)
            {
                var m = activeCaptured[i];
                if (m == null || m.disabled) continue;
                if (!Reached(m, decoyPosWorld)) continue;
                activeCaptured.RemoveAt(i);
                SetOff(m);
                Cut("decoy hit");
                return;
            }
        }

        bool Reached(Missile m, Vector3 body)
        {
            Vector3 at = m.transform.position - body;
            if (!passing.TryGetValue(m, out var was)) was = at;
            passing[m] = at;
            return EchoDecoyRules.ClosestPass(was.x, was.y, was.z, at.x, at.y, at.z) <= Cfg.p.destroyRadiusM;
        }

        void SetOff(Missile m)
        {
            original.Remove(m);                                      // its fuse is not given back to the aircraft
            Release(m);
            m.SetProxyFuse(null, null);
            if (m.LocalSim) m.Detonate(m.rb ? m.rb.velocity : m.transform.forward * m.speed, false, false);
        }

        // The decoy has just been destroyed: hide it and leave it flying for the captured missiles that get there within memoryS.
        // The others are let go now, while there is still time for the spare.
        void StartMemory()
        {
            EndMemory();
            for (int i = activeCaptured.Count - 1; i >= 0; i--)
            {
                var m = activeCaptured[i];
                if (m == null || m.disabled) continue;
                Vector3 from = m.transform.position - decoyPosWorld;
                float dist = from.magnitude, closing = dist > .01f ? -Vector3.Dot(from, m.transform.forward * m.speed - decoyVelWorld) / dist : 0f;
                if (closing <= 0f || dist > closing * Cfg.p.memoryS) continue;
                onMemory.Add(m);
                activeCaptured.RemoveAt(i);
            }
            if (onMemory.Count == 0) return;
            ghostObj = decoyObj; ghostBody = decoyBody; ghostRb = decoyRb; ghostVel = decoyVelWorld;
            ghostAt = decoyPosWorld.ToGlobalPosition();
            ghostUntil = Time.timeSinceLevelLoad + Cfg.p.memoryS + 1f;   // they are slowing down, so they get there a little later
            decoyObj = null;                                         // Cut leaves it alone
            foreach (var r in ghostObj.GetComponentsInChildren<Renderer>(true)) r.enabled = false;
            Plugin.Log.LogInfo($"ECHO {onMemory.Count} more missile(s) following the destroyed decoy");
        }

        void StepMemory(float dt, float now)
        {
            if (!ghostBody) { if (onMemory.Count > 0) EndMemory(); return; }
            ghostAt += ghostVel * dt;
            Vector3 at = ghostAt.ToLocalPosition();
            if ((at - ghostBody.position).sqrMagnitude > 2500f) ghostRb.position = at; else ghostRb.MovePosition(at);
            for (int i = onMemory.Count - 1; i >= 0; i--)
            {
                var m = onMemory[i];
                bool gone = m == null || m.disabled || !Ours(m);
                if (!gone && !Reached(m, at)) continue;
                onMemory.RemoveAt(i);
                if (gone) Release(m); else SetOff(m);
            }
            if (onMemory.Count == 0 || now >= ghostUntil) EndMemory();
        }

        void EndMemory()
        {
            for (int i = 0; i < onMemory.Count; i++) Release(onMemory[i]);
            onMemory.Clear();
            if (ghostObj) Destroy(ghostObj);
            ghostObj = null; ghostBody = null; ghostRb = null;
        }

        internal void Stop(string why) { EndMemory(); Cut(why); }

        // Called while the missile is still inside its own step, so only noted here; the next Tick removes the decoy.
        internal void CapturedBurst(Missile m)
        {
            if (IsTowed && !OnMemory(m) && (m.transform.position - decoyPosWorld).magnitude <= Cfg.p.burstRadiusM) burstOnDecoy = true;
        }

        internal void SteerCapturedMissile(Missile m)
        {
            if (m == null || !Aircraft || !Ours(m)) return;
            bool memory = OnMemory(m);
            var body = memory ? ghostBody : decoyBody;
            if (body == null) return;
            // A native seeker can reassign its fuse on reacquisition.
            DivertFuse(m, body, memory ? ghostRb : decoyRb);
            m.SetAimpoint(body.GlobalPosition(), memory ? ghostVel : decoyVelWorld);
            redirects[m]=LastRedirect=Time.time;
        }

        // Preserve the native target, including missiles whose fuse was never enabled.
        static readonly System.Reflection.FieldInfo fuse=AccessTools.Field(typeof(Missile),"proxyFuse");
        static readonly System.Reflection.FieldInfo fuseTarget=AccessTools.Field(fuse.FieldType,"targetTransform");
        static readonly System.Reflection.FieldInfo fuseBody=AccessTools.Field(fuse.FieldType,"targetRB");
        readonly Dictionary<Missile,(Transform target,Rigidbody rb)> original=new Dictionary<Missile,(Transform,Rigidbody)>();
        void DivertFuse(Missile m, Transform body, Rigidbody rb)
        {
            var f=fuse.GetValue(m);
            if(f==null || !(fuseTarget.GetValue(f) is Transform old) || !old || old == body)return;
            original[m]=(old,fuseBody.GetValue(f) as Rigidbody);
            fuseTarget.SetValue(f,body);
            fuseBody.SetValue(f,rb);
        }
        void Release(Missile m)
        {
            if(ReferenceEquals(m,null))return;
            weakSince.Remove(m);
            passing.Remove(m);
            redirects.Remove(m);
            EchoDecoy.ClearCaptured(m);
            if(original.TryGetValue(m,out var saved)){
                original.Remove(m);
                if(m){
                    var f=fuse.GetValue(m);
                    var now=f!=null ? fuseTarget.GetValue(f) : null;
                    if(now!=null && (ReferenceEquals(now,decoyBody) || ReferenceEquals(now,ghostBody))){
                        fuseTarget.SetValue(f,saved.target);
                        fuseBody.SetValue(f,saved.rb);
                    }
                }
            }
        }
        internal void Cut(string why)
        {
            if(State!=EchoState.Towed && State!=EchoState.Deploying && activeCaptured.Count==0)return;
            Hit=why=="decoy hit"; EndUntil=Time.time+2f; Closing=0; burstOnDecoy=false;
            if(Hit)hitUntil=EndUntil;
            Plugin.Log.LogInfo($"ECHO released ({why}); {Remaining} remaining");
            if(Hit)StartMemory();
            ReleaseAll();
            if (decoyObj != null) Destroy(decoyObj);
            decoyObj = null;
            decoyBody = null;
            decoyRb = null;
            cableLine = null;
            hardware=null; line=null; cablePts=null;
            cableLenM = 0f;
            State = Remaining > 0 ? EchoState.Stowed : EchoState.Exhausted;
        }

        internal void ReleaseAll()
        {
            for (int i = 0; i < activeCaptured.Count; i++)
                Release(activeCaptured[i]);
            activeCaptured.Clear();
        }

        void OnDisable() => Stop("disabled");

        void OnDestroy()
        {
            EndMemory();
            ReleaseAll();
            if (decoyObj != null) Destroy(decoyObj);
            if (!ReferenceEquals(Aircraft,null)) EchoDecoy.ByAircraft.Remove(Aircraft);
        }
    }
}
