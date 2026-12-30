using TMPro;
using System;
using System.Collections.Generic;
using BepInEx.Configuration;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.UI;

namespace NukeOps.NX
{
    // After the game's HUD and camera (both in LateUpdate at the default order), so the missile rings and the runway outline are placed
    // on this frame's view; before the other overlays (30000).
    [DefaultExecutionOrder(29500)]
    internal sealed partial class ArgusVisor : MonoBehaviour
    {
        enum View { Off, Aperture, Day, Night, Auto }
        const string Section = "Huntsmen Pilot";
        static ConfigEntry<KeyCode> layoutKey, viewKey;
        static ConfigEntry<float> opacity, tint, contour, lattice;
        static ConfigEntry<bool> telemetry, landingZone, gpu;
        static ConfigEntry<float> resolution;
        static ConfigEntry<float> transition, feather, outlines;
        static ConfigEntry<bool> unitSilhouettes, thermalUnits;
        static ConfigEntry<float> outlineWidth, flirHot, nightGrain;
        internal static void Configure(ConfigFile config)
        {
            ArgusDasInput.Install();
            ConfigureOptics(config);
            gpu = config.Bind(Section,"D19 shader",true,"Depth-based terrain and cockpit composition. Disable for sampled terrain.");
            resolution = config.Bind(Section,"Relief resolution",1f,new ConfigDescription("Relative width and height of the terrain pass.",new AcceptableValueRange<float>(.5f,1)));
            layoutKey = config.Bind(Section,"Cycle layout",KeyCode.BackQuote,"The view key. Tap: all contacts, air only, ground only, landing page. Hold: back to automatic.");
            viewKey = config.Bind(Section,"Cycle DAS",KeyCode.Z,"Tap to toggle the last visor mode. Hold and use arrows or A for Auto.");
            opacity = config.Bind(Section,"Airframe opacity",0f,new ConfigDescription("Minimum exterior opacity when looking through the airframe. Zero for crystal-clear see-through.",new AcceptableValueRange<float>(0f,.6f)));
            tint = config.Bind(Section,"Night grade",1f,new ConfigDescription("White monochrome night vision. Use 1 for full desaturation.",new AcceptableValueRange<float>(0,1)));
            contour = config.Bind(Section,"Contour strength",.28f,new ConfigDescription("Terrain, coast and flight-level line intensity. Zero for clear aperture.",new AcceptableValueRange<float>(0,1)));
            lattice = config.Bind(Section,"Night terrain grid",.06f,new ConfigDescription("Fine white surface grid near the aircraft. Zero hides it.",new AcceptableValueRange<float>(0,1)));
            unitSilhouettes = Modes.Shared(config.Bind(Section,"Unit silhouettes",false,"Highlight tracked units, buildings, TALOS isolated emitters, HADES targets and locks in 3D."), "outline");
            thermalUnits = Modes.Shared(config.Bind(Section,"Thermal unit marking",true,"The thermal colours show tracked units as heat sources, also with Unit silhouettes off. Off: they mark only what Unit silhouettes already shows."), "thermal");
            outlineWidth = config.Bind(Section,"Outline width",1.25f,new ConfigDescription("Silhouette and contour edge width in pixels.",new AcceptableValueRange<float>(.6f,3f)));
            flirHot = config.Bind(Section,"Night FLIR hot units",.38f,new ConfigDescription("White-hot thermal interior boost on tracked units in Night DAS.",new AcceptableValueRange<float>(0,1)));
            nightGrain = config.Bind(Section,"Night grain",.06f,new ConfigDescription("Subtle night-vision sensor grain in Night DAS. Zero disables it.",new AcceptableValueRange<float>(0,.5f)));
            feather = config.Bind(Section,"Cockpit feather",26f,new ConfigDescription("Angular width in degrees of the fade around the gaze centre.",new AcceptableValueRange<float>(8,50)));
            outlines = config.Bind(Section,"Structural outlines",.14f,new ConfigDescription("Opacity of the cockpit rim and crease lines inside the aperture.",new AcceptableValueRange<float>(0,1)));
            transition = config.Bind(Section,"Aperture transition",.24f,new ConfigDescription("Seconds for the shell to fade",new AcceptableValueRange<float>(.05f,.8f)));
            landingZone = config.Bind(Section,"Landing reference",false,"Show a 500 m reference dome around the selected landing threshold in LDG.");
            telemetry = config.Bind(Section,"Off-axis instruments",true,"Show angle of attack and G under the game's speed and altitude boxes, and the nose direction.");
        }

        PilotGlass bus;
        Aircraft ac;
        FcsShaper fcs;
        RectTransform root, caret;
        TextMeshProUGUI left, right, mode;
        readonly TextMeshProUGUI[] wheel = new TextMeshProUGUI[5];
        bool pressed, layoutPressed;
        float layoutStart;
        float held;
        View pending;
        float opening, effectiveOpening, darkness, adapted=-1;
        bool fineDetail=true;
        float revealScale=1;
        readonly ArgusDas das=new ArgusDas();
        readonly ArgusShell detail = new ArgusShell();
        ArgusContours contours;
        float refresh, notice, sweepStart = -10f;
        View view = View.Off, resumeView = View.Aperture, lastView;
        Camera main, cockpit, active;
        readonly ArgusAperture aperture = new ArgusAperture();
        readonly List<(MeshRenderer mesh, UnitPart part, Material[] original, Material[] fade)> shell =
            new List<(MeshRenderer, UnitPart, Material[], Material[])>();
        readonly List<Renderer> hiddenNow = new List<Renderer>();
        readonly List<Material> current = new List<Material>();
        readonly List<(MeshRenderer mesh, Material[] original)> changed = new List<(MeshRenderer, Material[])>();
        bool rendering, toldWindow;
        readonly List<(Renderer mesh, UnitPart part)> solids = new List<(Renderer, UnitPart)>();
        readonly Vector4[] samScratch = new Vector4[4];
        readonly Vector4[] plumeScratch = new Vector4[4];
        readonly Vector4[] deckScratch = new Vector4[4];
        int boundParts;
        Camera boundCabin;
        // Structural children share the skin prefix, but must never receive a translucent skin.
        internal static bool Skin(string n) =>
            (n.StartsWith("NX_Wing_",StringComparison.Ordinal) ||
             n.StartsWith("NX_Fuselage_",StringComparison.Ordinal) ||
             n.StartsWith("NX_Intake_",StringComparison.Ordinal)) &&
            !n.Contains("_Internal") && !n.Contains("_BAYSB") && !n.Contains("_PSTR") &&
            !n.Contains("_CAP") && !n.Contains("_TRUNNION") && !n.Contains("_Blocker");
        // The game's HUD colour (active theme "all clear"); the selected wheel entry in its warning colour.
        static Color Ink => ArgusStyle.Normal;
        float builtSetting;

        void Awake() { bus = GetComponent<PilotGlass>(); ac = GetComponent<Aircraft>(); }
        void OnDisable()
        {
            adjusting=false;
            ArgusDasInput.Release(this);
            pressed = layoutPressed = false;
            Unbind();
            if (root != null) root.gameObject.SetActive(false);
        }
        void OnDestroy()
        {
            Unbind();
            if (root != null) Destroy(root.gameObject);
            das.Dispose();
            detail.Dispose();
            aperture.Dispose();
        }
        // Lets go of everything and tries again after a pause. The third fault with no good minute in between switches the visor off for this aircraft.
        int faults;
        float retryAt;
        void Fault(string what,Exception e)
        {
            float now = Time.unscaledTime;
            if (now > retryAt+60) faults = 0;
            faults++;
            retryAt = now+5;
            bool last = faults >= 3;
            Plugin.Log.LogWarning(what + (last ? ", off for this aircraft: " : ", trying again: ") + e);
            if (last) enabled = false;      // runs OnDisable
            else OnDisable();
            TalosBus.PassiveFor(ac)?.MenuMessage(last ? "VISOR OFF - FAULT" : "VISOR RESTARTING",true);
        }
        void Unbind()
        {
            linerProbe.Bind(null); linerProbe.ClearWings();
            das.Stop();
            opening = 0;
            if (!rendering) return;
            RenderPipelineManager.beginCameraRendering -= Begin;
            RenderPipelineManager.endCameraRendering -= End;
            Restore();
            shell.Clear();
            solids.Clear();
            rendering = false;
        }
        const string Liner = "NX_Cockpit_D19_Liner";   // the 6G cockpit refit's sealing floor and rear wall
        void Bind()
        {
            int count = ac.partLookup?.Count ?? 0;
            if (rendering && boundParts == count && boundCabin == cockpit) return;
            if (rendering)
            {
                float prior = opening;
                Unbind();
                opening = prior;
            }
            boundParts = count;
            boundCabin = cockpit;
            // Flight physics moves the cockpit and wings out of the aircraft root.
            // Visit those parts once at activation and never alter detached debris.
            var seen = new HashSet<MeshRenderer>();
            var panels = new List<MeshRenderer>();
            MeshRenderer interior = null;
            var solidSet = new HashSet<Renderer>();
            void Collect(Component parent)
            {
                foreach (var renderer in parent.GetComponentsInChildren<Renderer>(true))
                {
                    if (!(renderer is MeshRenderer || renderer is SkinnedMeshRenderer) || !solidSet.Add(renderer)) continue;
                    solids.Add((renderer,renderer.GetComponentInParent<UnitPart>()));
                    string name = renderer.name;
                    bool inCabin = cockpit != null && (cockpit.cullingMask & (1 << renderer.gameObject.layer)) != 0;
                    if (inCabin || name.StartsWith("NX_Cockpit_",StringComparison.Ordinal) || name.Contains("Glass") ||
                        name.Contains("Canopy") || name.Contains("HUD")) continue;
                    das.Airframe(renderer,renderer.GetComponentInParent<UnitPart>());
                    if (name.StartsWith("NX_Wing_",StringComparison.Ordinal)) linerProbe.Wing(renderer);
                }
                foreach (var mesh in parent.GetComponentsInChildren<MeshRenderer>(true))
                {
                    if (!seen.Add(mesh)) continue;
                    string n = mesh.name;
                    bool onCockpitCam = cockpit != null && (cockpit.cullingMask & (1 << mesh.gameObject.layer)) != 0;
                    bool isMfd = n.StartsWith("NX_Cockpit_D19_Screen_",StringComparison.Ordinal);
                    if (isMfd)
                    {
                        panels.Add(mesh);
                        if (onCockpitCam) das.Mfd(mesh);
                    }
                    else if (onCockpitCam && (n.StartsWith("NX_Cockpit_",StringComparison.Ordinal) || n.StartsWith("NX_Canopy_",StringComparison.Ordinal)) && n!="NX_Cockpit_D19_Shell" && n!=Liner &&
                        !n.Contains("Glass") && !n.Contains("HUD")) das.Panel(mesh);
                    // The bundle can contain an exterior copy with the same name.
                    if (n=="NX_Cockpit_D19_Shell" && (onCockpitCam || cockpit==null)) interior=mesh;
                    bool isInteriorShell = (n == "NX_Cockpit_D19_Shell" || n == Liner) && (onCockpitCam || cockpit == null);
                    if (n == Liner && onCockpitCam) { das.Liner(mesh); linerProbe.Bind(mesh); }
                    bool isOuterSkin = Skin(n);
                    if (isInteriorShell || isOuterSkin)
                    {
                        var mats = mesh.sharedMaterials;
                        shell.Add((mesh,mesh.GetComponentInParent<UnitPart>(),mats,new Material[mats.Length]));
                    }
                }
            }
            Collect(ac);
            if (ac.partLookup != null)
                foreach (var part in ac.partLookup)
                    if (part != null && !part.IsDetached()) Collect(part);
            das.Shell(interior);
            if (interior!=null)
            {
                try { detail.Prepare(interior,panels); }
                catch (Exception error) { detail.Disable(error); }
            }
            rendering = true;
            RenderPipelineManager.beginCameraRendering += Begin;
            RenderPipelineManager.endCameraRendering += End;
        }
        void Begin(ScriptableRenderContext context,Camera cam)
        {
            try { ApplyCamera(context,cam); }
            catch (Exception e)
            {
                Restore();
                Fault("DAS camera",e);
            }
        }
        void CaptureOutside(ScriptableRenderContext context,Camera cam)
        {
            // Render the clean feed BEFORE enqueueing the normal camera's passes.
            // Both cameras can share the same URP renderer and its pass queue.
            if (cam == main && das.CanCapture && opening >= .005f)
            {
                try
                {
                    foreach (var item in solids)
                    {
                        var r = item.mesh;
                        if (r == null || r.forceRenderingOff || !r.enabled || !r.gameObject.activeInHierarchy) continue;
                        if (item.part != null ? item.part.IsDetached() : !r.transform.IsChildOf(transform)) continue;
                        if ((cam.cullingMask & (1 << r.gameObject.layer)) == 0) continue;
                        hiddenNow.Add(r);
                        r.forceRenderingOff = true;
                    }
                    das.Capture(context);
                }
                finally { RestoreVisibility(); }
            }
        }
        void ApplyCamera(ScriptableRenderContext context,Camera cam)
        {
            if (cam == null || active != null || bus == null || !bus.Owns(ac)) return;
            bool post = cam != main && cam != cockpit;
            if (post && cam.name != "postProcessingRenderer") return;
            active = cam;
            CaptureOutside(context,cam);
            if (!post) das.Queue(cam);
            if (cam == main || post) aperture.Begin();
            if (post || opening < .005f) return;
            if (das.HasWindow(cam) && !toldWindow)
            {
                toldWindow = true;
                Plugin.Log.LogInfo($"D19 masked aperture: clean feed from {main.name}, mask on {cam.name}");
            }
            // Leave both normal views intact. Only the cockpit composite exposes the feed.
            if (das.CanCapture || das.HasWindow(cam)) return;
            // Without GPU composition, keep the canopy and external assemblies solid.
            foreach (var item in shell)
            {
                if (item.mesh == null || !item.mesh.enabled || !item.mesh.gameObject.activeInHierarchy) continue;
                if (item.part != null ? item.part.IsDetached() : !item.mesh.transform.IsChildOf(transform)) continue;
                if ((cam.cullingMask & (1 << item.mesh.gameObject.layer)) == 0) continue;
                if (item.mesh.name.StartsWith("NX_Wing_",StringComparison.Ordinal)) continue;
                current.Clear();
                item.mesh.GetSharedMaterials(current);
                if (current.Count != item.original.Length) continue;
                current.CopyTo(item.original);
                changed.Add((item.mesh,item.original));
                bool liner = item.mesh.name == Liner, interior = liner || item.mesh.name == "NX_Cockpit_D19_Shell";
                if (interior && !liner)
                {
                    try
                    {
                        if (detail.Apply(item.mesh,current,cam,effectiveOpening,feather.Value,outlines.Value,darkness>.5f)) continue;
                    }
                    catch (Exception error) { detail.Disable(error); }
                }
                for (int i = 0; i < current.Count; i++)
                    item.fade[i] = aperture.Fade(current[i],interior);
                item.mesh.sharedMaterials = item.fade;
            }
        }
        void End(ScriptableRenderContext context,Camera cam) { if (cam == active) Restore(); }
        void Restore()
        {
            if (ReferenceEquals(active,null)) return;
            detail.Restore();
            RestoreVisibility();
            foreach (var item in changed) if (item.mesh != null) item.mesh.sharedMaterials = item.original;
            changed.Clear();
            aperture.End();
            active = null;
        }
        void RestoreVisibility()
        {
            for (int i = 0; i < hiddenNow.Count; i++) if (hiddenNow[i] != null) hiddenNow[i].forceRenderingOff = false;
            hiddenNow.Clear();
        }
        static RectTransform Rect(Transform parent,string name,float w,float h)
        {
            var obj = new GameObject(name,typeof(RectTransform));
            obj.layer = parent.gameObject.layer;
            var rect = (RectTransform)obj.transform;
            rect.SetParent(parent,false);
            rect.sizeDelta = new Vector2(w,h);
            return rect;
        }
        void Build(Transform center)
        {
            if (root != null) Destroy(root.gameObject);
            root = Rect(center,"Huntsmen pilot",0,0);
            Unbind();
            contours = Rect(root,"Altitude contours",0,0).gameObject.AddComponent<ArgusContours>();
            var font = ArgusStyle.VisorFont(); int size = ArgusStyle.VisorSize(); builtSetting = ArgusStyle.VisorSetting;
            TextMeshProUGUI Label(string name)
            {
                var label = ArgusStyle.HudText(Rect(root,name,280,65).gameObject,ArgusStyle.NativeLabel(),size);
                label.color = Ink;
                return label;
            }
            left = Label("AOA"); right = Label("G"); mode = Label("Mode");
            left.alignment = TextAlignmentOptions.Right; right.alignment = TextAlignmentOptions.Left;   // outboard of the game's boxes
            for (int i = 0; i < wheel.Length; i++)
            {
                wheel[i] = Label("DAS selection");
                wheel[i].text = new[] { "<  OFF", "^  APERTURE", "DAY  >", "v  NIGHT", "A  AUTO" }[i];
                wheel[i].rectTransform.anchoredPosition = new Vector2(i == 0 ? -180 : i == 2 ? 180 : 0,i == 1 ? 115 : i == 3 ? -115 : i == 4 ? -170 : 0);
            }
            caret = Rect(root,"Nose",20,20);
            var caretImg = caret.gameObject.AddComponent<Image>();
            caretImg.sprite = ArgusSprites.Chevron;
            caretImg.color = Ink;
            caretImg.raycastTarget = false;
            BuildSettings(font);
        }
        static bool Pressed(ConfigEntry<KeyCode> key) => key != null && key.Value != KeyCode.None && Input.GetKeyDown(key.Value);
        void LateUpdate()
        {
            if (Time.unscaledTime < retryAt) return;
            try { Frame(); }
            catch (Exception e) { Fault("Pilot visor",e); }
        }
        void Frame()
        {
            Restore();
            var cameras = SceneSingleton<CameraStateManager>.i;
            var hud = SceneSingleton<FlightHud>.i;
            if (bus == null || !bus.Owns(ac) || cameras == null || CameraStateManager.cameraMode != CameraMode.cockpit ||
                cameras.mainCamera == null || hud == null || !hud.isActiveAndEnabled || hud.GetHUDCenter() == null || DynamicMap.mapMaximized)
            { OnDisable(); return; }
            if (Time.timeScale == 0f || ArgusWheel.ConfigOpen)
            {
                layoutPressed = pressed = false;
                return;
            }
            main = cameras.mainCamera; cockpit = cameras.cockpitCamRender;
            if (root == null || root.parent != hud.GetHUDCenter() || builtSetting != ArgusStyle.VisorSetting) Build(hud.GetHUDCenter());
            PanelInput();
            float qualityScale=quality.Sample(Time.unscaledDeltaTime,resolution.Value,targetRate.Value,
                adaptive.Value && view!=View.Off && gpu.Value);
            var request=adjusting ? ArgusDasInput.Request.None : ArgusDasInput.Poll(this);
            if (request!=ArgusDasInput.Request.None && !pressed && !Pressed(viewKey) && !HuntsmenRadarMap.TypingInField())
            {
                switch (request)
                {
                    case ArgusDasInput.Request.Cycle: view=(View)(((int)view+1)%wheel.Length); break;
                    case ArgusDasInput.Request.Auto: view=View.Auto; break;
                    case ArgusDasInput.Request.Night: view=View.Night; break;
                    case ArgusDasInput.Request.Detail: fineDetail=!fineDetail; break;
                    case ArgusDasInput.Request.Clearer: revealScale=Mathf.Min(1.2f,revealScale+.1f); break;
                    case ArgusDasInput.Request.Darker: revealScale=Mathf.Max(.2f,revealScale-.1f); break;
                    case ArgusDasInput.Request.Mfds: ToggleMfds(); break;
                    case ArgusDasInput.Request.Palette: CycleColour(); break;
                    case ArgusDasInput.Request.Reset: view=View.Off; fineDetail=true; adapted=-1; revealScale=1; break;
                }
                refresh=0; notice=Time.unscaledTime+2;
            }
            if (!adjusting && (Pressed(layoutKey) || Pressed(viewKey)) && !HuntsmenRadarMap.TypingInField())
            {
                if (Pressed(layoutKey))
                {
                    layoutPressed = true;
                    layoutStart = Time.unscaledTime;
                }
                if (Pressed(viewKey)) { pressed = true; held = Time.unscaledTime; pending = view; }
                notice = Time.unscaledTime + 2;
                refresh = 0;
            }
            if (layoutPressed && (layoutKey.Value == KeyCode.None || HuntsmenRadarMap.TypingInField())) layoutPressed = false;
            if (layoutPressed && !Input.GetKey(layoutKey.Value))
            {
                layoutPressed = false;
                if (Time.unscaledTime-layoutStart < .6f) TalosIsolation.CycleView();
                else TalosIsolation.ResetView();
                notice = Time.unscaledTime + 2;
                refresh = 0;
            }
            bool menu = pressed && Time.unscaledTime-held >= .3f;
            if (pressed && (viewKey.Value == KeyCode.None || HuntsmenRadarMap.TypingInField())) pressed = menu = false;
            if (menu)
            {
                if (Input.GetKeyDown(KeyCode.LeftArrow)) pending = View.Off;
                if (Input.GetKeyDown(KeyCode.UpArrow)) pending = View.Aperture;
                if (Input.GetKeyDown(KeyCode.RightArrow)) pending = View.Day;
                if (Input.GetKeyDown(KeyCode.DownArrow)) pending = View.Night;
                if (Input.GetKeyDown(KeyCode.A)) pending = View.Auto;
            }
            if (pressed && !Input.GetKey(viewKey.Value))
            {
                view = menu ? pending : (view==View.Off ? resumeView : View.Off);
                pressed = menu = false;
                notice = Time.unscaledTime + 2;
                refresh = 0;
            }
            for (int i = 0; i < wheel.Length; i++)
            {
                wheel[i].enabled = menu;
                if (menu) wheel[i].color = (int)pending == i ? ArgusStyle.Caution : Ink;
            }
            if (!Modes.SeeThrough || Modes.Vanilla) view = View.Off;
            if (view!=View.Off) resumeView=view;
            if (fcs == null) fcs = GetComponent<FcsShaper>();
            var law = fcs != null && !fcs.failed ? fcs.Handling : null;
            float damage = law?.Sensor ?? 0;
            bool standby = view!=View.Off && ArgusDasInput.StandaloneActive();
            bool dropout = standby || damage >= .85f;
            var level=NetworkSceneSingleton<LevelInfo>.i;
            if (view==View.Auto && level!=null)
                adapted=ArgusDasRules.Adapt(adapted,ArgusDasRules.Night(level.GetAmbientLight()),Time.unscaledDeltaTime);
            else adapted=-1;
            float targetNight=view==View.Night ? 1 : Mathf.Max(0,adapted);
            darkness=Mathf.MoveTowards(darkness,targetNight,Time.unscaledDeltaTime/.32f);
            bool synth=!dropout && (view==View.Day || view==View.Night || view==View.Auto);
            var fix=bus.Effective==PilotLayout.LDG && Time.time<bus.ThresholdExpires ? bus.LandingThreshold : null;
            // Share the recovery portal's live runway direction and touchdown offset.
            // Keep the clearance centred on the moving deck even during an off-axis scan.
            Vector3 landing=new Vector3(.5f,.5f,0);
            bool hasDeck=false;
            if (fix!=null && bus.LandingEnd!=null)
            {
                var along=bus.LandingEnd.position-fix.position;
                var point=fix.position+along.normalized*ArgusGuides.TouchdownOffset(along.magnitude)
                    + Vector3.up*(ac.definition!=null ? ac.definition.spawnOffset.y : 0);
                var projection=main.WorldToViewportPoint(point);
                if (along.sqrMagnitude>1 && projection.z>0)
                    landing=new Vector3(projection.x,projection.y,ArgusDasRules.Final(Vector3.Distance(main.transform.position,point)));
                if (SynthDeck && along.sqrMagnitude>100f)
                {
                    var rightDir=Vector3.Cross(Vector3.up,along).normalized;
                    float halfW=ArgusDasRules.DeckHalfWidth(bus.LandingWidth,along.magnitude);
                    var p0=main.WorldToViewportPoint(fix.position-rightDir*halfW);
                    var p1=main.WorldToViewportPoint(fix.position+rightDir*halfW);
                    var p2=main.WorldToViewportPoint(bus.LandingEnd.position+rightDir*halfW);
                    var p3=main.WorldToViewportPoint(bus.LandingEnd.position-rightDir*halfW);
                    if (p0.z>1f && p1.z>1f && p2.z>1f && p3.z>1f)
                    {
                        deckScratch[0]=new Vector4(p0.x,p0.y,1f,main.aspect);
                        deckScratch[1]=new Vector4(p1.x,p1.y,0f,0f);
                        deckScratch[2]=new Vector4(p2.x,p2.y,0f,0f);
                        deckScratch[3]=new Vector4(p3.x,p3.y,0f,0f);
                        hasDeck=true;
                    }
                }
            }
            int samCount=0, plumeCount=0;
            var talosBus=TalosBus.Local;
            if (talosBus!=null && talosBus.Owns(ac))
            {
                int tCount=talosBus.Talos.Count;
                for (int i=0;i<tCount && (samCount<4 || plumeCount<4);i++)
                {
                    var th=talosBus.Threat(i);
                    if (PlumeFlash && plumeCount<4 && th.Unit is Missile m && m!=null && !m.disabled)
                    {
                        var vp=main.WorldToViewportPoint(m.transform.position);
                        if (vp.z>5f && vp.x>-.05f && vp.x<1.05f && vp.y>-.05f && vp.y<1.05f)
                        {
                            float prox=Mathf.Clamp01(1f-th.Distance/18000f);
                            plumeScratch[plumeCount++]=new Vector4(vp.x,vp.y,prox,1f);
                        }
                    }
                    if (SamMask && samCount<4 && th.EnvelopeRange>100f && th.Positioned)
                    {
                        var lp=TalosBus.LocalPosition(th.Position);
                        samScratch[samCount++]=new Vector4(lp.x,lp.y,lp.z,th.EnvelopeRange);
                    }
                }
            }
            float final=landing.z;
            float detailLevel=fineDetail ? 1 : .35f;
            float grid=fineDetail ? lattice.Value*darkness*(1-final) : 0;
            bool defending = TalosBus.Local != null && TalosBus.Local.Defending;
            if (view != lastView)
            {
                if (view != View.Off) sweepStart = Time.unscaledTime;
                lastView = view;
            }
            float sweep = ArgusDasRules.Sweep(Time.unscaledTime - sweepStart);
            if (dropout || (view == View.Off && opening <= 0)) Unbind();
            else
            {
                Bind();
                var gaze = transform.InverseTransformDirection(main.transform.forward);
                float target = view == View.Off ? 0 : IsSphere ? 1f : (gpu.Value && das.Available
                    ? linerProbe.Opening(cockpit,gaze) : ArgusAperture.Opening(gaze));
                opening = Mathf.MoveTowards(opening,target,Time.unscaledDeltaTime/(transition.Value*2));   // twice as long as the setting: it popped
                effectiveOpening = Mathf.Clamp01(opening*revealScale)*ArgusDasRules.Signal(damage);
                bool silOn = !dropout && gpu.Value && Modes.Read(unitSilhouettes) && view != View.Off;
                bool threatsOnly = view == View.Aperture;
                // With the D19 shader off nothing may ask for it: any one of these being on loads it again.
                bool shader = gpu.Value;
                das.SetTactical(samScratch,shader ? samCount : 0,plumeScratch,shader ? plumeCount : 0,deckScratch,shader && hasDeck);
                das.Frame(ac,main,cockpit,gpu.Value && synth ? contour.Value*detailLevel : 0,
                    gpu.Value ? Mathf.Clamp01(opening*revealScale*(1-opacity.Value)) : 0,qualityScale,darkness,grid,damage,landing,
                    feather.Value,outlines.Value,
                    silOn,threatsOnly,outlineWidth.Value,flirHot.Value,nightGrain.Value,defending,shader ? sweep : 0,MfdVisibility,shader ? PaletteMode : 0,Clarity,IsSphere,
                    shader ? tint.Value : 0,Modes.Read(thermalUnits));
                // The shader brightens the night inside its window. The whole-view grade does it in Sphere, and whenever the shader is not there.
                bool wholeView = IsSphere || !shader || !das.Available;
                aperture.Update(effectiveOpening,opacity.Value,wholeView ? darkness*tint.Value*ArgusDasRules.Signal(damage) : 0f);
            }
            Vector3 nose = main.transform.InverseTransformDirection(transform.forward);
            bool show = !defending && telemetry.Value && TalosBus.VisorOn && nose.z < HuntsmanPhysicalHud.BearingCos && law != null;
            bool showMode = !defending && notice > Time.unscaledTime;
            root.gameObject.SetActive(adjusting || menu || show || showMode);
            if (!root.gameObject.activeSelf) return;
            float scale = Mathf.Clamp(main.pixelHeight/1080f,.7f,2.5f);
            var size = main.pixelRect.size/scale;
            PaintSettings(size);
            root.position = main.pixelRect.center;
            root.rotation = Quaternion.identity;
            root.localScale = Vector3.one * (scale/Mathf.Max(.001f,root.parent.lossyScale.x));
            var threshold=landingZone.Value ? fix : null;
            float sampled=das.Active ? 0 : contour.Value*detailLevel*ArgusDasRules.Signal(damage)*(1-.65f*final);
            contours.enabled=synth && (sampled>0 || threshold!=null);
            if (contours.enabled) contours.Draw(main,sampled,darkness>.5f,grid,threshold);
            left.enabled = right.enabled = show;
            caret.gameObject.SetActive(show);
            mode.enabled = showMode;
            mode.rectTransform.anchoredPosition = new Vector2(-size.x*.34f,size.y*.36f);
            if (show)
            {
                // Speed and altitude are the game's own HMD boxes (placed by the player's HMD settings, 150 x 40); AOA and G sit
                // level with them on their outer side, so the space under the boxes stays free for the RTB caret.
                var box = ArgusHmd.GameSideBox();
                float outboard = box.x + 75f + 10f + 140f;     // box half width, gap, half of the 280-wide label
                left.rectTransform.anchoredPosition = new Vector2(-outboard,box.y);
                right.rectTransform.anchoredPosition = new Vector2(outboard,box.y);
                Vector2 direction = new Vector2(nose.x,nose.y);
                if (direction.sqrMagnitude < .00001f) direction = Vector2.down;
                caret.anchoredPosition = direction.normalized * size.y*.26f;
                caret.localRotation = Quaternion.Euler(0,0,Mathf.Atan2(-direction.x,direction.y)*Mathf.Rad2Deg);
            }
            if (Time.time < refresh) return;
            refresh = Time.time + .1f;
            string name=view==View.Auto ? (darkness>.8f ? "AUTO N" : darkness<.2f ? "AUTO D" : "AUTO TWILIGHT") : view.ToString().ToUpperInvariant();
            string status=standby ? "VISR" : dropout ? "FAIL" : damage>.42f ? "DEG" : final>.5f && synth ? "FINAL" : !fineDetail ? "MIN" : "";
            if (notice>Time.unscaledTime && status=="" && Mathf.Abs(revealScale-1)>.01f) status=$"{revealScale*100:0}%";
            if (notice>Time.unscaledTime && status=="" && IsFalseColour) status=ColourLabel.ToUpperInvariant();
            mode.text = $"VIEW {ArgusWheelRules.ViewWord(TalosIsolation.View)}   DAS {name} {status}".TrimEnd();
            left.color = right.color = mode.color = Ink;
            if (!show) return;
            // The game's HUD font has no degree sign; the game's AOA reading is a bare number too.
            left.text = $"AOA {law.Alpha:0.0}";
            right.text = $"{law.G:0.0}G";
        }
    }
}
