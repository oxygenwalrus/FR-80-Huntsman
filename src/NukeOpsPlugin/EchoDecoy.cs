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
                    if (d != null) d.Cut("disabled");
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
                    ["rcs_multiplier"]="6.0",
                    ["destroy_radius_m"]="12.0",
                    ["min_time_to_go_s"]="1.5",
                    ["max_capture_range_m"]="18000.0",
                    ["head_on_deadzone_deg"]="15.0",
                    ["tail_floor"]="0.85",
                    ["capture_threshold"]="0.45",
                    ["random_spread"]="0.12",
                    ["recapture_hysteresis"]="0.15",
                    ["home_on_jam_bonus"]="1.35",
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
            if (!Captured.TryGetValue(m, out var drv) || drv == null || !drv.IsTowed) return;
            drv.SteerCapturedMissile(m);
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
            jamTolerance = 0.25f;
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
            "tow_length_m", "deploy_speed_mps", "sag_m", "rcs_multiplier", "destroy_radius_m",
            "min_time_to_go_s", "max_capture_range_m", "head_on_deadzone_deg", "tail_floor",
            "capture_threshold", "random_spread", "recapture_hysteresis", "home_on_jam_bonus",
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
                        rcsMultiplier = F("rcs_multiplier"),
                        destroyRadiusM = F("destroy_radius_m"),
                        minTimeToGoS = F("min_time_to_go_s"),
                        maxCaptureRangeM = F("max_capture_range_m"),
                        headOnDeadzoneDeg = F("head_on_deadzone_deg"),
                        tailFloor = F("tail_floor"),
                        captureThreshold = F("capture_threshold"),
                        randomSpread = F("random_spread"),
                        recaptureHysteresis = F("recapture_hysteresis"),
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
        // Only a successful seeker callback confirms a redirect. An assessment
        // roll alone (or the line being out) is not confirmation.
        readonly Dictionary<Missile,float> redirects=new Dictionary<Missile,float>(MaxMissiles);
        internal bool Holding(Missile m) => IsTowed && m && !m.disabled && Aircraft &&
            m.targetID==Aircraft.persistentID && redirects.TryGetValue(m,out var stamp) &&
            Time.time-stamp<=.45f && EchoDecoy.IsCapturedBy(m,this);
        internal int Held {
            get {
                int count=0;
                for(int i=0;i<activeCaptured.Count;i++) if(Holding(activeCaptured[i])) count++;
                return count;
            }
        }
        internal int Closing { get; private set; }
        internal float LastRedirect { get; private set; }=-10;
        internal float EndUntil { get; private set; }=-10;
        internal bool Hit { get; private set; }
        internal string Status {
            get {
                if(!IsTowed) return Time.time<EndUntil ? (Hit?"ECHO  HIT":"ECHO  CUT") : null;
                if(Proxy) return State==EchoState.Deploying ? "ECHO  PAYOUT" : "ECHO  OUT";
                int held=Held;
                if(held>0) {
                    int total=Mathf.Max(held,Closing);
                    if(total!=shownTotal || held!=shownHeld) {
                        shownTotal=total; shownHeld=held;
                        summary="ECHO  CAPTURED "+held+"/"+total;
                    }
                    return summary;
                }
                if(Closing>0 && Time.time-LastRedirect<1.75f)return "ECHO  LOST";
                if(Closing>0)return "ECHO  NO CAPTURE";
                return State==EchoState.Deploying ? "ECHO  PAYOUT" : "ECHO  OUT";
            }
        }
        int shownHeld,shownTotal;
        string summary;
        uint rngState = 0x9E3779B9u;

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


            Plugin.Log.LogInfo($"ECHO on {ac.name}: {Remaining} decoy(s), tow {cfg.p.towLengthM:F0} m, head-on deadzone {cfg.p.headOnDeadzoneDeg:F0} deg");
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

        // Fast allocation-free xorshift PRNG returning [0, 1].
        float NextRoll01()
        {
            uint x = rngState;
            x ^= x << 13;
            x ^= x >> 17;
            x ^= x << 5;
            rngState = x;
            return (x & 0x00FFFFFFu) / 16777215f;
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
                if(IsTowed) { PilotCut=true; Cut("pilot"); }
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
                Cut("driver error");
                Plugin.Log.LogError("ECHO failed (disabled for this aircraft): " + e.Message);
            }
        }

        void Tick(float dt, float now)
        {
            if (Aircraft == null || Aircraft.disabled || !(Aircraft.LocalSim || Served) || !EchoDecoy.On)
            {
                Cut("inactive");
                return;
            }

            Track(dt);
            if (IsTowed && (!activeAnchor || !(GameManager.IsLocalAircraft(Aircraft) || Served) || !Aircraft.rb))
            { Cut("station lost"); return; }
            if (!IsTowed) return;
            // A joined player's copy only draws the decoy: the missiles are the host's.
            if (!Proxy && now >= nextAssess)
            {
                nextAssess = now + Cfg.assessIntervalS;
                AssessThreats(now);
            }

            // Keep paying out and assessing across quiet gaps between attacks.
            if (State == EchoState.Deploying || State == EchoState.Towed)
            {
                StepCableAndDecoy(dt);
                if(IsTowed)CheckDecoyHit();
            }
        }

        void AssessThreats(float now)
        {
            Closing=0;
            var mw = Aircraft.GetMissileWarningSystem();
            IList<Missile> known = Served ? LiveMissiles.All() : mw != null ? mw.knownMissiles : null;
            if (known == null || known.Count == 0)
            {
                ReleaseAll();
                return;
            }


            Vector3 acPos = Aircraft.transform.position;
            Vector3 acFwd = Aircraft.transform.forward;
            Vector3 acVel = Served ? tracked : Aircraft.rb != null ? Aircraft.rb.velocity : Vector3.zero;
            float deployedRatio = Cfg.p.towLengthM > 0f ? Mathf.Clamp01(cableLenM / Cfg.p.towLengthM) : 0f;

            for (int i = 0; i < known.Count; i++)
            {
                var m = known[i];
                if (m == null || m.disabled || m.targetID != Aircraft.persistentID) continue;
                string st = m.GetSeekerType();
                if (!EchoDecoyRules.IsEligibleSeeker(st)) continue;


                if (!IsTowed) continue;
                Vector3 toMissile = m.transform.position - acPos;
                float dist = toMissile.magnitude;
                Vector3 relVel = m.transform.forward * m.speed - acVel;
                float closing = dist > 0.01f ? -Vector3.Dot(toMissile, relVel) / dist : 0f;
                float ttg = closing > 0.001f ? dist / closing : float.PositiveInfinity;
                float angleOffNose = Vector3.Angle(acFwd, toMissile);

                if(closing<=0f) { if(EchoDecoy.IsCapturedBy(m,this)) { Release(m); activeCaptured.Remove(m); } continue; }
                Closing++;
                // Minimum time governs acquisition, not maintaining an established capture.
                if (ttg<Cfg.p.minTimeToGoS && EchoDecoy.IsCapturedBy(m,this)) continue;
                EchoDecoy.ReadSeekerMeta(m, out bool hoj, out float jamTol);
                float score = EchoDecoyRules.CaptureScore(st, hoj, angleOffNose, dist, ttg, jamTol, deployedRatio, Cfg.p);
                bool already = EchoDecoy.IsCapturedBy(m, this);
                bool cap = EchoDecoyRules.ShouldCapture(score, already, already ? 0f : NextRoll01(), Cfg.p);
                // Bridge brief turns, independently per missile. Hard gates still release immediately.
                if (already && !cap && score>0f)
                {
                    if(!weakSince.TryGetValue(m,out float start)) weakSince[m]=start=now;
                    if(now-start<.6f) continue;
                }
                else if(already) weakSince.Remove(m);

                if (cap && !already)
                {
                    EchoDecoy.MarkCaptured(m, this);
                    activeCaptured.Add(m);
                    DivertFuse(m);
                    Plugin.Log.LogInfo("ECHO captured "+m.name);
                }
                else if (!cap && already)
                {
                    Release(m);
                    activeCaptured.Remove(m);
                }
            }



            ReleaseStale();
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
            Closing=0; LastRedirect=EndUntil=-10; Hit=false;
            State=EchoState.Deploying;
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

        void CheckDecoyHit()
        {
            float r2 = Cfg.p.destroyRadiusM * Cfg.p.destroyRadiusM;
            for (int i = 0; i < activeCaptured.Count; i++)
            {
                var m = activeCaptured[i];
                if (m == null || m.disabled) continue;
                if ((m.transform.position - decoyPosWorld).sqrMagnitude <= r2)
                {
                    Cut("decoy hit");
                    return;
                }
            }
        }

        internal void SteerCapturedMissile(Missile m)
        {
            if (m == null || decoyBody == null || !Aircraft || m.targetID != Aircraft.persistentID) return;
            // A native seeker can reassign its fuse on reacquisition.
            DivertFuse(m);
            m.SetAimpoint(decoyBody.GlobalPosition(), decoyVelWorld);
            redirects[m]=LastRedirect=Time.time;
        }

        // Preserve the native target, including missiles whose fuse was never enabled.
        static readonly System.Reflection.FieldInfo fuse=AccessTools.Field(typeof(Missile),"proxyFuse");
        static readonly System.Reflection.FieldInfo fuseTarget=AccessTools.Field(fuse.FieldType,"targetTransform");
        static readonly System.Reflection.FieldInfo fuseBody=AccessTools.Field(fuse.FieldType,"targetRB");
        readonly Dictionary<Missile,(Transform target,Rigidbody rb)> original=new Dictionary<Missile,(Transform,Rigidbody)>();
        void DivertFuse(Missile m)
        {
            var f=fuse.GetValue(m);
            if(f==null || !(fuseTarget.GetValue(f) is Transform old) || !old || old == decoyBody)return;
            original[m]=(old,fuseBody.GetValue(f) as Rigidbody);
            fuseTarget.SetValue(f,decoyBody);
            fuseBody.SetValue(f,decoyRb);
        }
        void Release(Missile m)
        {
            if(ReferenceEquals(m,null))return;
            weakSince.Remove(m);
            redirects.Remove(m);
            EchoDecoy.ClearCaptured(m);
            if(original.TryGetValue(m,out var saved)){
                original.Remove(m);
                if(m){
                    var f=fuse.GetValue(m);
                    if(f!=null && ReferenceEquals(fuseTarget.GetValue(f),decoyBody)){
                        fuseTarget.SetValue(f,saved.target);
                        fuseBody.SetValue(f,saved.rb);
                    }
                }
            }
        }
        internal void Cut(string why)
        {
            if(State!=EchoState.Towed && State!=EchoState.Deploying && activeCaptured.Count==0)return;
            Hit=why=="decoy hit"; EndUntil=Time.time+2f; Closing=0;
            Plugin.Log.LogInfo($"ECHO released ({why}); {Remaining} remaining");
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

        void ReleaseStale()
        {
            scratchRemove.Clear();
            // The warning list only counts for the pilot of this machine: the host's copy of a joined player's aircraft may
            // have an empty one, and testing it dropped every capture in the same pass that made it.
            bool served = Served;
            var mw = served ? null : Aircraft.GetMissileWarningSystem();
            for (int i = 0; i < activeCaptured.Count; i++)
            {
                var m = activeCaptured[i];
                if (m == null || m.disabled || m.targetID != Aircraft.persistentID ||
                    (!served && (mw == null || !mw.knownMissiles.Contains(m))) ||
                    !EchoDecoyRules.IsEligibleSeeker(m.GetSeekerType()))
                    scratchRemove.Add(m);
            }
            for (int i = 0; i < scratchRemove.Count; i++)
            {
                var m = scratchRemove[i];
                Release(m);
                activeCaptured.Remove(m);
            }
        }

        internal void ReleaseAll()
        {
            for (int i = 0; i < activeCaptured.Count; i++)
                Release(activeCaptured[i]);
            activeCaptured.Clear();
        }

        void OnDisable() => Cut("disabled");

        void OnDestroy()
        {
            ReleaseAll();
            if (decoyObj != null) Destroy(decoyObj);
            if (!ReferenceEquals(Aircraft,null)) EchoDecoy.ByAircraft.Remove(Aircraft);
        }
    }
}
