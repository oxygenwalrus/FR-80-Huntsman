using System;
using UnityEngine;
using UnityEngine.UI;

namespace NukeOps.NX
{
    internal enum PilotLayout { NAV, A2A, A2G, LDG }
    // Older D19 bundles have the screens but no ARGUS marker.
    internal sealed class PilotGlass : MonoBehaviour
    {
        internal int Reserve;
        internal Transform LandingThreshold, LandingEnd;     // threshold and far end of the approach the recovery page flies
        internal float LandingWidth;                         // that runway's width, m
        internal bool OnSpeed;                               // inside the on-speed AOA bracket
        internal float ThresholdExpires;
        internal TalosBus Advisory;
        internal bool Owns(Aircraft ac) => ac != null && ac.LocalSim && GameManager.IsLocalAircraft(ac) &&
            (Advisory == null || Advisory.Owns(ac));
        internal PilotLayout Layout;
        internal bool LayoutSelected, AutoLanding;
        internal bool AllContacts;                           // VIEW ALL was asked for: the game's own A/A and A/G buttons hide nothing on the visor
        internal PilotLayout Effective => AutoLanding ? PilotLayout.LDG : Layout;
        internal int FuelKg, Minutes = -1, RangeKm = -1;
    }

    // Local instruments only. Never register a landing or change runway usage.
    internal sealed class ArgusRecovery : MonoBehaviour
    {
        Aircraft ac;
        PilotGlass bus;
        TailHook hook;
        Transform portal, optical, landingCam;
        CanvasGroup portalVisibility;
        float visibleAlpha;
        FcsShaper fcs;
        HuntsmenRadarMap map;
        Airbase field;
        Airbase.Runway strip;
        bool reverse;
        float search, next;
        Font font;
        Image nav, panel, ribbon, lateral, glide, deck, energy, speed, corner, fold, ceiling, bracket;
        Text limits, endurance, summary, header, status, approach, config, fuel, angle;
        Image window, alphaCeiling, supplement;
        Text supplementTitle, supplementData;
        Image taxiPage;
        ArgusTaxi taxi;
        // The Huntsman MFD palette (ArgusStyle cockpit family): symbology green, tile fill, caution amber, faint scales.
        static readonly Color green = ArgusStyle.MfdGreen, dark = ArgusStyle.MfdPanel,
            amber = ArgusStyle.MfdAmber, dim = ArgusStyle.MfdFaint, value = ArgusStyle.MfdWhite;

        internal static void Attach(Component screen, Transform root, Aircraft aircraft, PilotGlass owner)
        {
            var view = screen.gameObject.AddComponent<ArgusRecovery>();
            view.bus = owner; view.ac = aircraft;
            view.map = screen.GetComponent<HuntsmenRadarMap>();
            view.portal = root.Find("combatportal");
            view.optical = screen.transform.Find("Canvas/TargetCam");
            view.landingCam = screen.transform.Find("Canvas/LandingCam");
            try
            {
                if (view.portal != null)
                {
                    view.portalVisibility = view.portal.GetComponent<CanvasGroup>() ?? view.portal.gameObject.AddComponent<CanvasGroup>();
                    view.visibleAlpha = view.portalVisibility.alpha;
                }
                view.font = root.GetComponentInChildren<Text>(true).font;
                view.Build(root);
                if (owner.GetComponent<ArgusVisor>() == null) owner.gameObject.AddComponent<ArgusVisor>();
            }
            catch (Exception e) { view.Stop(e); }
        }

        static T Node<T>(Transform root, string name, float x, float y, float w, float h, Color color) where T : Graphic
        {
            var item = new GameObject(name, typeof(RectTransform), typeof(CanvasRenderer), typeof(T));
            item.layer = root.gameObject.layer;
            var g = item.GetComponent<T>();
            var r = g.rectTransform;
            r.SetParent(root, false);
            r.anchorMin = r.anchorMax = new Vector2(0,1);
            r.sizeDelta = new Vector2(w,h);
            r.anchoredPosition = new Vector2(x,-y);
            g.color = color; g.raycastTarget = false;
            return g;
        }
        Text Label(Image root, string key, float y, int size = 12)
        {
            var t = Node<Text>(root.transform,key,97,y,190,size+5,value);
            ArgusTypography.Apply(t,font,size,TextAnchor.MiddleCenter,true,ArgusStyle.CockpitFloor);
            return t;
        }
        Image Bar(float x,float y,float w,float h,Color color) => Node<Image>(panel.transform,"Guide",x,y,w,h,color);

        void Build(Transform root)
        {
            ribbon = Node<Image>(root,"Envelope",100,65,192,22,dark);
            summary = Label(ribbon,"Limits",7,10);
            Node<Image>(ribbon.transform,"Speed scale",96,17,180,2,dim);
            corner = Node<Image>(ribbon.transform,"Corner",0,17,12,4,green);
            fold = Node<Image>(ribbon.transform,"Fold",0,17,4,5,amber);
            window = Node<Image>(ribbon.transform,"PSM range",0,14,1,2,green);
            Node<Image>(ribbon.transform,"G track",49,21,86,2,dim);
            Node<Image>(ribbon.transform,"Alpha track",143,21,86,2,dim);
            ceiling = Node<Image>(ribbon.transform,"G capacity",6,21,1,2,green);
            alphaCeiling = Node<Image>(ribbon.transform,"Alpha capacity",100,21,1,2,green);
            speed = Node<Image>(ribbon.transform,"Current",0,16,2,7,value);
            // Use the left pane footer only while a flight or recovery preset owns it.
            supplement = Node<Image>(root,"Pilot footer",100,355,192,38,dark);
            supplementTitle=Label(supplement,"Page",10,11);
            supplementData=Label(supplement,"Data",27,12);
            nav = Node<Image>(root,"Navigation",100,304,192,20,dark);
            endurance = Label(nav,"Endurance",10,11);
            panel = Node<Image>(root,"Recovery",100,169,194,332,dark);
            header = Label(panel,"Field",14,14);
            header.color = ArgusStyle.MfdLabel;     // title: label pale green; plain readouts white, state lines green / amber (MFD colour rule)
            status = Label(panel,"Range",35);
            for (int i = -2; i <= 2; i++)
            {
                Bar(97+i*28,118,3,3,dim);
                Bar(97,118+i*28,3,3,dim);
            }
            deck = Bar(97,118,24,96,dim);
            Node<Image>(deck.transform,"Deck",12,48,21,93,dark);
            for (int i = 0; i < 5; i++) Node<Image>(deck.transform,"Stripe",12,12+i*18,1,10,dim);
            lateral = Bar(97,118,2,128,green);
            glide = Bar(97,118,128,2,green);
            Bar(97,118,28,3,value); Bar(97,117,3,12,value);
            Bar(17,118,1,96,dim); bracket = Bar(17,118,10,4,green);
            Bar(177,118,1,96,dim); energy = Bar(177,118,10,4,green);
            angle = Label(panel,"Alpha",196);
            approach = Label(panel,"Energy",218);
            Bar(97,235,178,1,dim);
            config = Label(panel,"Configuration",251);
            fuel = Label(panel,"Fuel",275);
            limits = Label(panel,"Damage",304,11);
            taxiPage = Node<Image>(panel.transform,"Airport",97,117,194,234,dark);
            taxiPage.gameObject.SetActive(false);
            taxi = Node<ArgusTaxi>(taxiPage.transform,"Taxiways",97,125,188,176,Color.white);
            taxi.Title = Label(taxiPage,"Departure",12,14);
            taxi.Title.color = ArgusStyle.MfdLabel;
            taxi.State = Label(taxiPage,"Surface",30);
            taxi.Readout = Label(taxiPage,"Motion",222);
            var north = Node<Text>(taxiPage.transform,"North",12,50,20,18,value);
            ArgusTypography.Apply(north,font,12,TextAnchor.MiddleCenter,true,ArgusStyle.CockpitFloor);
            north.text = "N";
            OnDisable();
        }

        void OnDisable()
        {
            if (portalVisibility != null) portalVisibility.alpha = visibleAlpha;
            if (bus != null)
            {
                bus.AutoLanding=false;
                bus.LandingThreshold=bus.LandingEnd=null;
                bus.OnSpeed=false;
            }
            if (supplement!=null) supplement.gameObject.SetActive(false);
            if (previous != (PilotLayout)(-1) && map != null) map.Layout(PilotLayout.NAV, false);
            previous = (PilotLayout)(-1);
            if (nav != null) nav.gameObject.SetActive(false);
            if (panel != null) panel.gameObject.SetActive(false);
            if (ribbon != null) ribbon.gameObject.SetActive(false);
        }
        void Stop(Exception e) { enabled = false; Plugin.Log.LogWarning("Recovery display disabled: " + e); }
        void LateUpdate()
        {
            try
            {
                if (bus == null || ac == null || !bus.Owns(ac)) { OnDisable(); return; }
                if (Time.time < next) return;
                next = Time.time + .08f;
                if (fcs == null) fcs = ac.GetComponent<FcsShaper>();
                if (hook == null && Time.time >= retry) { retry = Time.time+3; hook = ac.GetComponentInChildren<TailHook>(true); }
                bool? down = hook != null && HuntsmenScreenLogic.hookDeployedRef != null ?
                    HuntsmenScreenLogic.hookDeployedRef(hook) : (bool?)null;
                bool cameraOpen = optical != null && optical.gameObject.activeInHierarchy;
                bool prepare = !bus.LayoutSelected && !cameraOpen && bus.Advisory != null && bus.Advisory.PrepareLanding;
                bool recover = !cameraOpen && (bus.Layout == PilotLayout.LDG || prepare || (!bus.LayoutSelected &&
                    (ac.gearDeployed || ac.gearState == LandingGear.GearState.LockedExtended || down == true)));
                bus.AutoLanding = recover;
                if (!recover && bus.Advisory != null) bus.Advisory.Traffic(null);
                if (previous != bus.Layout || automatic != recover || manual != bus.LayoutSelected)
                {
                    previous = bus.Layout; automatic = recover;
                    manual = bus.LayoutSelected;
                    if (map != null) map.Layout(recover ? PilotLayout.LDG : previous, manual || recover);
                    search = 0;
                }
                var law = fcs != null && !fcs.failed ? fcs.Handling : null;
                bool cameraUp = cameraOpen;
                bool flightPriority = bus.LayoutSelected && (bus.Layout == PilotLayout.NAV ||
                    (bus.Layout == PilotLayout.A2G && cameraUp));
                // The game's camera already owns the centre display. Retain the flight
                // instruments beside it, and return to the normal portal when it closes.
                bool footer = recover || (bus.LayoutSelected && bus.Layout==PilotLayout.NAV);
                supplement.gameObject.SetActive(footer);
                if (footer) Footer(law,recover);
                if (portalVisibility != null) portalVisibility.alpha = flightPriority || recover ? 0 : visibleAlpha;
                bool show = !recover && (flightPriority || portal == null || !portal.gameObject.activeInHierarchy);
                ribbon.gameObject.SetActive(show && law!=null);
                panel.gameObject.SetActive(recover);
                nav.gameObject.SetActive(show);
                if (show)
                {
                    if (law!=null) Envelope(law);
                    endurance.color = green;
                    bool imp = PlayerSettings.unitSystem == PlayerSettings.UnitSystem.Imperial;
                    if (bus.Layout == PilotLayout.A2G)
                    {
                        var v = ac.rb.velocity;
                        float ground = new Vector2(v.x,v.z).magnitude;
                        endurance.text = imp ? $"GS {ground*1.94384f:0} KT   AGL {ac.radarAlt*3.28084f:0} FT" :
                            $"GS {ground*3.6f:0} KM/H   AGL {ac.radarAlt:0} M";
                    }
                    else if (bus.Layout == PilotLayout.A2A && law!=null)
                    {
                        float mach = ac.speed / Mathf.Max(1, LevelInfo.GetSpeedOfSound(ac.GlobalPosition().y));
                        float margin = law.MaxG - law.G;
                        endurance.color = margin < 1 ? amber : green;
                        endurance.text = $"M {mach:0.00}    G MARGIN {margin:+0.0;-0.0;0}    {law.Alpha:0}°";
                    }
                    else
                    {
                        endurance.color = bus.FuelKg <= bus.Reserve ? amber : green;
                        int arrival = bus.Advisory != null ? bus.Advisory.ArrivalFuel : -1;
                        endurance.text = arrival >= 0 ? $"{bus.FuelKg} KG    EST ARR {arrival} KG" : footer ? $"{bus.FuelKg} KG    RES {bus.Reserve} KG" :
                            bus.Minutes < 0 ? $"{bus.FuelKg} KG    -- KM    -- MIN" :
                            $"{bus.FuelKg} KG    {bus.RangeKm} KM    {bus.Minutes} MIN";
                    }
                }
                if (recover)
                {
                    Approach(law,down);
                    taxi.Arriving = bus.Advisory != null && bus.Advisory.Arrival;
                    taxi.ArrivalField = taxi.Arriving && field != null && !field.AttachedAirbase ? field : null;
                    taxi.Exit = null;
                    if (taxi.ArrivalField != null && field.AircraftIsOnRunway(ac, false, out var occupied) && occupied != null
                        && occupied.TryGetExitTaxiPoint(ac.transform, ac.speed, out var exit)) taxi.Exit = exit;
                    taxi.Refresh(ac,taxiPage);
                    if (taxiPage.gameObject.activeSelf)
                    {
                        bus.LandingThreshold = bus.LandingEnd = null;
                        bus.OnSpeed = false;
                    }
                }
            }
            catch (Exception e) { Stop(e); }
        }
        void Footer(ArgusHandling law,bool recovery)
        {
            bool reserve=bus.FuelKg<=bus.Reserve;
            bool imperial=PlayerSettings.unitSystem==PlayerSettings.UnitSystem.Imperial;
            if (recovery)
            {
                bool camera=landingCam!=null && landingCam.gameObject.activeInHierarchy;
                supplementTitle.text=camera ? "LDG    LANDING CAM" : "LDG    AIRFRAME";
                supplementTitle.color=law==null || law.Limited ? amber : ArgusStyle.MfdLabel;
                supplementData.color=law==null || law.Limited ? amber : value;
                supplementData.text=law==null ? "FCS DATA --" :
                    $"L {100*(1-law.LeftLoss):0}%   R {100*(1-law.RightLoss):0}%   ACT {100*law.Rate:0}%";
                return;
            }
            supplementTitle.text=reserve ? "NAV    FUEL RESERVE" : "NAV    RANGE / ENDURANCE";
            supplementTitle.color=reserve ? amber : ArgusStyle.MfdLabel;
            supplementData.color=reserve ? amber : value;
            string range=bus.RangeKm<0 ? "--" : (imperial ? bus.RangeKm*.539957f : bus.RangeKm).ToString("0");
            string minutes=bus.Minutes<0 ? "--" : bus.Minutes.ToString();
            supplementData.text=$"{range} {(imperial ? "NM" : "KM")}     {minutes} MIN";
        }

        float retry;
        PilotLayout previous = (PilotLayout)(-1);
        bool automatic, manual;
        static float Scale(float value) => 6 + 180 * Mathf.Clamp01(value / 400);
        void Envelope(ArgusHandling law)
        {
            summary.color = law.Limited ? amber : green;
            string slide=law.Ready ? "PSM" : law.WindowAvailable ? "ARM" : "TR";
            summary.text = $"{bus.Layout} {law.Law} {law.MaxG:0.0}G {law.MaxAlpha:0}° {slide} {law.Trim*100:+0;-0;0}";
            window.enabled=law.WindowAvailable;
            window.color=law.Ready ? green : ArgusStyle.MfdLabel;
            if (law.WindowAvailable) Band(window,Scale(law.WindowLow),Scale(law.WindowHigh),14);
            float sound = LevelInfo.GetSpeedOfSound(ac.GlobalPosition().y);
            speed.rectTransform.anchoredPosition = new Vector2(Scale(ac.speed),-17);
            corner.enabled = law.Corner > 0;
            corner.rectTransform.anchoredPosition = new Vector2(Scale(law.Corner),-17);
            fold.rectTransform.anchoredPosition = new Vector2(Scale(sound*.89f),-17);
            fold.rectTransform.sizeDelta = new Vector2(Scale(sound*.90f)-Scale(sound*.88f),5);
            ceiling.color=law.GCapacity<.995f ? amber : green;
            alphaCeiling.color=law.AlphaCapacity<.995f ? amber : green;
            Band(ceiling,6,6+86*law.GCapacity,21);
            Band(alphaCeiling,100,100+86*law.AlphaCapacity,21);
        }
        static void Band(Image image,float start,float end,float row)
        {
            image.rectTransform.sizeDelta=new Vector2(end-start,2);
            image.rectTransform.anchoredPosition=new Vector2((start+end)*.5f,-row);
        }

        void FindField(Vector3 pos)
        {
            strip = null;
            var hq = ac.NetworkHQ;
            var parameters = ac.GetAircraftParameters();
            if (hq == null || parameters == null) return;
            var query = new RunwayQuery { RunwayType = RunwayQueryType.Landing,
                LandingSpeed = parameters.landingSpeed, TailHook = hook != null };
            field = bus.Advisory != null ? bus.Advisory.RecoveryField : null;
            if (field == null) field = hq.GetNearestAirbase(pos, query);
            if (field == null || field.runways == null || !hq.ContainsAirbase(field)) return;
            float best = float.MaxValue;
            foreach (var r in field.runways)
            {
                if (r == null || !r.Landing || r.Start == null || r.End == null || !r.IsSuitable(query)) continue;
                float a = (pos-r.Start.position).sqrMagnitude, b = (pos-r.End.position).sqrMagnitude;
                bool back = r.Reversable && b < a;
                if ((back ? b : a) >= best) continue;
                best = back ? b : a; strip = r; reverse = back;
            }
        }
        void Approach(ArgusHandling law,bool? down)
        {
            var pos = ac.transform.position;
            if (Time.time >= search) { search = Time.time + 1; FindField(pos); }
            bool valid = field != null && strip != null && strip.Start != null && strip.End != null &&
                ac.NetworkHQ != null && ac.NetworkHQ.ContainsAirbase(field);
            if (bus.Advisory != null) bus.Advisory.Traffic(valid ? strip : null);
            float vs = ac.rb.velocity.y;
            bus.LandingThreshold = bus.LandingEnd = null;
            bus.OnSpeed = false;
            header.text = "NO APPROACH";
            status.text = "RAW FLIGHT DATA";
            if (valid)
            {
                Vector3 start = reverse ? strip.End.position : strip.Start.position;
                Vector3 end = reverse ? strip.Start.position : strip.End.position;
                Vector3 axis = Vector3.ProjectOnPlane(end-start,Vector3.up).normalized;
                float distance = Vector3.Dot(start-pos,axis);
                float offset = Vector3.Dot(start-pos,Vector3.Cross(Vector3.up,axis));
                vs -= strip.GetVelocity().y;
                valid = distance > 1 && axis.sqrMagnitude > .9f;
                bus.LandingThreshold = valid ? (reverse ? strip.End : strip.Start) : null;
                bus.LandingEnd = valid ? (reverse ? strip.Start : strip.End) : null;
                bus.LandingWidth = strip.GetWidth();
                bus.ThresholdExpires = Time.time + .2f;
                header.text = strip.Arrestor ? "CARRIER   /   3°" : "RUNWAY   /   3°";
                status.text = valid ? $"{ArgusStyle.Distance(distance).ToUpperInvariant()}     CRS {Mathf.Repeat(Mathf.Atan2(axis.x,axis.z)*Mathf.Rad2Deg,360):000}" : "PAST THRESHOLD";
                var needles = ApproachNeedles.Offset(distance, offset, pos.y-start.y);
                lateral.rectTransform.anchoredPosition = new Vector2(97+56*needles.x,-118);
                glide.rectTransform.anchoredPosition = new Vector2(97,-118+56*needles.y);
                deck.rectTransform.localRotation = Quaternion.Euler(0,0,-Vector3.SignedAngle(Vector3.ProjectOnPlane(ac.transform.forward,Vector3.up),axis,Vector3.up));
            }
            lateral.enabled = glide.enabled = valid; deck.gameObject.SetActive(valid);
            float alpha = law?.Alpha ?? 0;
            bracket.enabled = law != null && ac.speed > 20;
            var parameters = ac.GetAircraftParameters();
            float reference = parameters == null ? 69 : valid && strip.Arrestor ? parameters.shortLandingSpeed : parameters.landingSpeed;
            float center = ApproachNeedles.OnSpeed(ac.GetMass(), ac.airDensity, reference);
            float delta = alpha-center;
            bracket.rectTransform.anchoredPosition = new Vector2(17,-118+48*Mathf.Clamp(delta/6,-1,1));
            angle.color = bracket.color = Mathf.Abs(delta) <= 1 || !bracket.enabled ? green : amber;
            bus.OnSpeed = bracket.enabled && Mathf.Abs(delta) <= 1;
            angle.text = bracket.enabled ? $"AOA {alpha:0.0}°   [{center-1:0.0} - {center+1:0.0}]" : "AOA  --";
            energy.rectTransform.anchoredPosition = new Vector2(177,-118+48*Mathf.Clamp(vs/10,-1,1));
            bool imp = PlayerSettings.unitSystem == PlayerSettings.UnitSystem.Imperial;
            approach.text = imp
                ? $"{ac.speed*1.94384f:0} KT     VS {vs*196.85f:+0;-0;0} FPM"
                : $"{ac.speed:0} M/S     VS {vs:+0.0;-0.0;0} M/S";
            string cover = "--";
#if NXF_HOOKCOVER
            cover = TailHookCover.Display(hook);
#endif
            string gear = ac.gearState == LandingGear.GearState.LockedExtended ? "DN" :
                ac.gearState == LandingGear.GearState.LockedRetracted ? "UP" : "MOVE";
            config.text = $"GEAR {gear}  HOOK {(down == null ? "--" : down.Value ? "DN" : "UP")}  CVR {cover}";
            string bay = !BayInterlock.Broken && BayInterlock.ByAircraft.TryGetValue(ac,out var il) && il != null ?
                (il.GearNotUp ? "INH" : "FREE") : "--";
            limits.color = law?.Limited == true ? amber : green;
            fuel.color = bus.FuelKg<=bus.Reserve || law?.Limited == true ? amber : green;
            limits.text = bus.Advisory != null && bus.Advisory.RunwayBusy ? "RUNWAY ACTIVITY" : law == null ? "FCS DATA --" : $"LIM {law.MaxG:0.0}G   {law.MaxAlpha:0}°    TRIM {law.Trim*100:+0;-0;0}%";
            string fuelTxt = imp ? $"{Mathf.RoundToInt(bus.FuelKg * 2.20462f)} LB" : $"{bus.FuelKg} KG";
            fuel.text = $"BAY {bay}   {fuelTxt}   {law?.Law ?? "--"}";
        }
    }
}
