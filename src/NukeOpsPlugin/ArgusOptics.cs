using System;
using BepInEx.Configuration;
using UnityEngine;
using UnityEngine.UI;

namespace NukeOps.NX
{
    // Local-space intersection against the actual floor, sidewalls and aft seal.
    // No physics colliders, layer edits or scene queries.
    internal sealed class ArgusLiner
    {
        MeshRenderer renderer;
        Vector3[] vertices;
        int[] faces;
        internal void Bind(MeshRenderer r)
        {
            renderer=r;
            var mesh=r!=null ? r.GetComponent<MeshFilter>()?.sharedMesh : null;
            vertices=mesh!=null && mesh.isReadable ? mesh.vertices : null;
            faces=vertices!=null ? mesh.triangles : null;
        }
        internal static bool Hit(Vector3 origin,Vector3 ray,Vector3[] v,int[] indices)
        {
            for (int i=0;i+2<indices.Length;i+=3)
            {
                var a=v[indices[i]];
                var e=v[indices[i+1]]-a;
                var f=v[indices[i+2]]-a;
                var p=Vector3.Cross(ray,f);
                float det=Vector3.Dot(e,p);
                if (Mathf.Abs(det)<1e-8f) continue;
                var s=origin-a;
                float u=Vector3.Dot(s,p)/det;
                if (u<-.0001f || u>1.0001f) continue;
                var q=Vector3.Cross(s,e);
                float b=Vector3.Dot(ray,q)/det;
                if (b<-.0001f || u+b>1.0001f) continue;
                if (Vector3.Dot(f,q)/det>.001f) return true;
            }
            return false;
        }
        // Probe rays from the middle of the view downward: degrees down, degrees across, how far open a hit there makes it.
        static readonly Vector3[] Probes = { new Vector3(0,0,1), new Vector3(9,0,.7f), new Vector3(18,0,.45f),
            new Vector3(18,-25,.35f), new Vector3(18,25,.35f), new Vector3(27,0,.22f) };
        readonly System.Collections.Generic.List<Renderer> wings = new System.Collections.Generic.List<Renderer>();
        internal void ClearWings() => wings.Clear();
        internal void Wing(Renderer wing) => wings.Add(wing);

        bool OnWing(Vector3 from, Vector3 dir)
        {
            foreach (var wing in wings)
            {
                if (wing == null || !wing.enabled || !wing.gameObject.activeInHierarchy) continue;
                var local = wing.transform.worldToLocalMatrix;
                var bounds = wing.localBounds;
                var origin = local.MultiplyPoint3x4(from);
                if (!bounds.Contains(origin) && bounds.IntersectRay(new Ray(origin, local.MultiplyVector(dir)))) return true;
            }
            return false;
        }

        internal float Opening(Camera cam,Vector3 gaze)
        {
            if (renderer==null || !renderer.enabled || !renderer.gameObject.activeInHierarchy ||
                faces==null || faces.Length==0 || cam==null)
                return ArgusAperture.Opening(gaze);
            var local=renderer.transform.worldToLocalMatrix;
            var origin=local.MultiplyPoint3x4(cam.transform.position);
            bool ahead=gaze.z>.5f;
            // The coaming can occlude the forward edge of the liner: keep the elevation curve there.
            float best=ahead ? ArgusAperture.Opening(gaze) : 0;
            // Level flight stays solid: looking ahead, the probes below the middle only count as the head tips down.
            float lead=ahead ? Mathf.InverseLerp(-.02f,.3f,-gaze.y) : 1;
            for (int i=0;i<Probes.Length;i++)
            {
                float weight=i==0 ? 1 : Probes[i].z*lead;
                if (weight<=best) continue;
                var dir=Quaternion.AngleAxis(Probes[i].y,cam.transform.up)*(Quaternion.AngleAxis(Probes[i].x,cam.transform.right)*cam.transform.forward);
                if (Hit(origin,local.MultiplyVector(dir),vertices,faces) || (!ahead && OnWing(cam.transform.position,dir))) best=weight;
            }
            return best;
        }
    }

    internal sealed partial class ArgusVisor
    {
        enum Field { Focused, Standard, Panoramic, Sphere }
        internal enum MfdMode { Visible, Ghost, Through }
        enum Colour { White, Green, Ice, Daylight, Ironbow, Fusion, WhiteHot, BlackHot, Arctic, Amber }
        const int ColourCount = 10;
        const string Optics="Huntsmen Visor";
        static ConfigEntry<Field> field;
        static ConfigEntry<Colour> colour;
        static ConfigEntry<MfdMode> mfdMode;
        static ConfigEntry<KeyCode> settingsKey;
        static ConfigEntry<float> brightness,contrast,walls,minPixels,clarity,windowDetail;
        static ConfigEntry<bool> adaptive,depthCull,plumeFlash,synthDeck;
        static readonly ConfigEntry<bool> samMask=null;     // withdrawn, see ConfigureOptics
        static ConfigEntry<int> targetRate;
        readonly ArgusLiner linerProbe=new ArgusLiner();
        readonly ArgusQuality quality=new ArgusQuality();
        RectTransform settings;
        Text settingsRows,settingsValues,settingsFooter;
        int selected, page;
        Text settingsTitle;
        static readonly string[] titles={"QUICK SETTINGS","DISPLAY","TERRAIN & NIGHT","PERFORMANCE"};
        static readonly int[][] pages={
            new[]{21,2,0,1,4,3}, new[]{5,6,7,9,20}, new[]{10,11,12,13,14}, new[]{15,16,17,18,19}
        };
        bool adjusting;
        float refreshPanel;
        static readonly string[] names={"Aperture","MFD screens","Colour mode","Optics clarity","Transparency","Edge softness","Cockpit outline",
            "Missile plumes","SAM threat mask","Synthetic deck","Terrain intensity","Terrain contrast","Building edges",
            "Night gain","Night grain","Render scale","Adaptive quality","Target FPS","GPU occlusion","Small details","Fade time","Visor mode"};
        static void ConfigureOptics(ConfigFile c)
        {
            ConfigEntry<float> Range(string name,float value,float lo,float hi,string text) =>
                c.Bind(Optics,name,value,new ConfigDescription(text,new AcceptableValueRange<float>(lo,hi)));
            field=c.Bind(Optics,"Aperture profile",Field.Standard,"Full width including the soft edge. Focused 45, Standard 70, Panoramic 110, or Sphere (360 seamless).");
            mfdMode=c.Bind(Optics,"MFD visibility",MfdMode.Visible,"Visible: solid MFDs. Ghost: transparent black background with floating glowing symbology. Through: see straight through MFDs.");
            colour=c.Bind(Optics,"Phosphor",Colour.White,"Visor colour preset: phosphor tints (White, Green, Ice, Amber), 6th-gen Daylight colour NV (Daylight), or thermal / false colour (Ironbow, Fusion, WhiteHot, BlackHot, Arctic).");
            clarity=Range("Optics clarity",.75f,0,1,"Local micro-sharpening and fog-piercing terrain ridge/building reconstruction.");
            windowDetail=Range("Window detail",.75f,.5f,1,"Resolution and model detail of the see-through window, which renders the outside world a second time. Lower is faster and softer; 1 is full detail.");
            plumeFlash=c.Bind(Optics,"Missile plume flash",true,"Highlight hot tracked missile plumes and draw EODAS directional launch rings through the airframe.");
            // Withdrawn until it traces real line of sight. It only compares heights, so ground in plain view of a hilltop site was
            // painted green (safe). Unbound, SamMask reads false and nothing is drawn. To bring it back, bind it and restore row 8.
            // Its settings key was "SAM threat mask", its shared id "sammask".
            synthDeck=c.Bind(Optics,"Synthetic deck",true,"Project a synthetic carrier/runway deck outline through fog, night and the cockpit floor in LDG mode.");
            settingsKey=c.Bind(Optics,"Visor settings",KeyCode.F9,"Open or close the cockpit settings page. Arrows edit, Enter changes page.");
            brightness=Range("Night gain",1,.5f,2,"Brightness of night imagery.");
            contrast=Range("Terrain contrast",1,.5f,1.8f,"Contrast of relief shading.");
            walls=Range("Building edges",.72f,0,1,"Highlight near-vertical static surfaces.");
            minPixels=Range("Minimum detail",1.5f,.5f,5,"Projected pixel threshold for small facade detail.");
            adaptive=c.Bind(Optics,"Adaptive quality",true,"Adjust render scale below the selected maximum based on sustained frame time.");
            depthCull=c.Bind(Optics,"GPU occlusion",true,"Use scene depth to reject hidden relief fragments outside optical capture.");
            targetRate=c.Bind(Optics,"Frame target",60,new ConfigDescription("Target FPS for adaptive quality.",new AcceptableValueRange<int>(30,144)));
        }
        internal static bool IsSphere => field!=null && field.Value==Field.Sphere;
        internal static float Radius => field.Value==Field.Focused ? 22.5f : field.Value==Field.Panoramic ? 55 : field.Value==Field.Sphere ? 89 : 35;
        internal static MfdMode MfdVisibility => mfdMode==null ? MfdMode.Visible : mfdMode.Value;
        internal static void ToggleMfds() { if (mfdMode!=null) mfdMode.Value=(MfdMode)(((int)mfdMode.Value+1)%3); }
        internal static void CycleColour() { if (colour!=null) colour.Value=(Colour)(((int)colour.Value+1)%ColourCount); }
        internal static float WindowDetail => windowDetail==null ? .75f : windowDetail.Value;
        internal static float Clarity => clarity==null ? .75f : clarity.Value;
        internal static bool PlumeFlash => plumeFlash==null || plumeFlash.Value;
        internal static bool SamMask => samMask!=null && Modes.Read(samMask);
        internal static bool SynthDeck => synthDeck==null || synthDeck.Value;
        internal static int PaletteMode => colour==null ? 0 : colour.Value switch
        {
            Colour.BlackHot => 1,
            Colour.Ironbow => 2,
            Colour.Fusion => 3,
            Colour.Arctic => 4,
            Colour.WhiteHot => 5,
            Colour.Daylight => 6,
            _ => 0
        };
        internal static bool IsFalseColour => PaletteMode>0;
        internal static bool IsDaylight => colour!=null && colour.Value==Colour.Daylight;
        internal static string ColourLabel => colour==null ? "White" : colour.Value switch
        {
            Colour.Daylight => "Daylight NV",
            Colour.WhiteHot => "White Hot",
            Colour.BlackHot => "Black Hot",
            _ => colour.Value.ToString()
        };
        internal static Color Phosphor => colour==null ? Color.white : colour.Value switch
        {
            Colour.Green => new Color(.55f,1f,.62f),
            Colour.Ice => new Color(.72f,.93f,1f),
            Colour.Amber => new Color(1f,.76f,.30f),
            _ => Color.white
        };
        internal static Vector4 OpticsVector => new Vector4(contrast.Value-1,brightness.Value-1,walls.Value,minPixels.Value);
        internal static bool CullDepth => depthCull.Value;
        internal static float NightGain => brightness.Value;

        void BuildSettings(Font font)
        {
            settings=Rect(root,"D19 optics",430,316);
            var bg=settings.gameObject.AddComponent<Image>();
            bg.color=new Color(.018f,.046f,.054f,.95f);
            bg.raycastTarget=false;
            Text Make(string name,float y,int size,TextAnchor align,int height)
            {
                var r=Rect(settings,name,386,height);
                r.anchoredPosition=new Vector2(0,y);
                var t=r.gameObject.AddComponent<Text>();
                ArgusTypography.Apply(t,font,size,align,false);
                t.raycastTarget=false;
                t.supportRichText=true;
                t.lineSpacing=.96f;
                t.color=Color.white;
                return t;
            }
            var head=settingsTitle=Make("Title",128,20,TextAnchor.MiddleLeft,34);
            head.text="D19   /   VISOR SETTINGS";
            head.color=new Color(.44f,.95f,.88f);
            settingsRows=Make("Parameters",8,20,TextAnchor.MiddleLeft,188);
            settingsValues=Make("Values",8,20,TextAnchor.MiddleRight,188);
            settingsFooter=Make("Keys",-118,17,TextAnchor.MiddleLeft,60);
            settingsFooter.color=head.color;
            settings.gameObject.SetActive(false);
            refreshPanel=0;
        }
        void Adjust(int row,int d)
        {
            void Step(ConfigEntry<float> v,float amount) => v.Value+=d*amount;
            switch(row)
            {
                case 21: view=(View)(((int)view+wheel.Length+d)%wheel.Length); refresh=0; break;
                case 0: field.Value=(Field)(((int)field.Value+4+d)%4); break;
                case 1: mfdMode.Value=(MfdMode)(((int)mfdMode.Value+3+d)%3); break;
                case 2: colour.Value=(Colour)(((int)colour.Value+ColourCount+d)%ColourCount); break;
                case 3: Step(clarity,.05f); break;
                case 4: Step(opacity,-.025f); break;
                case 5: feather.Value=Mathf.Min(Radius-1,Mathf.Min(Radius-1,feather.Value)+d); break;
                case 6: Step(outlines,.05f); break;
                case 7: plumeFlash.Value=!plumeFlash.Value; break;
                case 8: if (samMask!=null) samMask.Value=!samMask.Value; break;
                case 9: synthDeck.Value=!synthDeck.Value; break;
                case 10: Step(contour,.05f); break;
                case 11: Step(contrast,.05f); break;
                case 12: Step(walls,.05f); break;
                case 13: Step(brightness,.05f); break;
                case 14: Step(nightGrain,.01f); break;
                case 15: Step(resolution,.05f); break;
                case 16: adaptive.Value=!adaptive.Value; break;
                case 17: targetRate.Value+=d*5; break;
                case 18: depthCull.Value=!depthCull.Value; break;
                case 19: Step(minPixels,.25f); break;
                case 20: Step(transition,.05f); break;
            }
        }
        internal bool LocalPanel => bus != null && bus.Owns(ac) && !pressed && !layoutPressed;
        internal string NextLayout => "NEXT " + (PilotLayout)(((int)bus.Layout+1)%4);
        internal string ChangeLayout(bool manual)
        {
            bus.LayoutSelected = manual;
            bus.Layout = manual ? (PilotLayout)(((int)bus.Layout+1)%4) : PilotLayout.NAV;
            refresh = 0;
            return manual ? "LAYOUT " + bus.Layout : "AUTO LAYOUT";
        }

        bool neutral;
        internal bool MenuEditing { get; private set; }
        internal void BeginSettings()
        {
            adjusting = MenuEditing = true;
            neutral = false;
            page = selected = 0;
            refreshPanel = 0;
        }
        internal void EndSettings() { adjusting = MenuEditing = false; }

        // One detent per stick excursion. Moving past either end changes page.
        internal bool MoveSetting()
        {
            var player = GameManager.playerInput;
            int x = 0, y = 0;
            if (PlayerSettings.radialControl >= 2)
            {
                x = player.GetButtonDown("Radial Menu Horizontal") ? 1 : player.GetNegativeButtonDown("Radial Menu Horizontal") ? -1 : 0;
                y = player.GetButtonDown("Radial Menu Vertical") ? -1 : player.GetNegativeButtonDown("Radial Menu Vertical") ? 1 : 0;
            }
            else
            {
                bool stick = PlayerSettings.radialControl == 0;
                float h = player.GetAxis(stick ? "Radial Menu Horizontal" : "Pan View");
                float v = player.GetAxis(stick ? "Radial Menu Vertical" : "Tilt View");
                float strength = Mathf.Max(Mathf.Abs(h), Mathf.Abs(v));
                if (strength < .25f) neutral = true;
                if (!neutral || strength < .55f) return false;
                neutral = false;
                if (Mathf.Abs(h) > Mathf.Abs(v)) x = h > 0 ? 1 : -1;
                else y = v > 0 ? 1 : -1;
            }
            if (y != 0)
            {
                selected += y;
                if (selected < 0 || selected >= pages[page].Length)
                {
                    page = (page + y + pages.Length) % pages.Length;
                    selected = y > 0 ? 0 : pages[page].Length - 1;
                }
            }
            else if (x != 0) Adjust(pages[page][selected], x);
            else return false;
            refreshPanel = 0;
            return true;
        }

        void PanelInput()
        {
            if (MenuEditing) { layoutPressed = pressed = false; return; }
            if (ArgusWheel.Browsing) { adjusting=false; return; }
            if (settingsKey.Value==KeyCode.None || HuntsmenRadarMap.TypingInField()) { adjusting=false; return; }
            if (Pressed(settingsKey)) { adjusting=!adjusting; page=selected=0; refreshPanel=0; }
            if (!adjusting) return;
            layoutPressed=pressed=false;
            if (Input.GetKeyDown(KeyCode.Return))
            {
                page=(page+1)%pages.Length;
                selected=0;
                refreshPanel=0;
            }
            int count=pages[page].Length;
            int step=(Input.GetKeyDown(KeyCode.DownArrow)?1:0)-(Input.GetKeyDown(KeyCode.UpArrow)?1:0);
            selected=(selected+step+count)%count;
            int d=(Input.GetKeyDown(KeyCode.RightArrow)?1:0)-(Input.GetKeyDown(KeyCode.LeftArrow)?1:0);
            if (d!=0) Adjust(pages[page][selected],d);
            if (step!=0 || d!=0) refreshPanel=0;
        }
        void PaintSettings(Vector2 size)
        {
            settings.gameObject.SetActive(adjusting);
            if (!adjusting) return;
            settings.localScale=Vector3.one*Mathf.Min(1,Mathf.Min(size.x/450,size.y/336));
            settings.anchoredPosition=new Vector2(Mathf.Min(0,245-size.x*.5f),0);
            if (Time.unscaledTime<refreshPanel) return;
            refreshPanel=Time.unscaledTime+.25f;
            string Percent(float x)=>Mathf.RoundToInt(x*100)+"%";
            string apLabel=IsSphere ? "Sphere 360°" : field.Value+" "+(Radius*2)+"°";
            string mfdLabel=MfdVisibility==MfdMode.Ghost ? "GHOST" : MfdVisibility==MfdMode.Through ? "THROUGH" : "VISIBLE";
            string[] values={apLabel,mfdLabel,ColourLabel,Percent(Clarity),Percent(1-opacity.Value),Mathf.Min(Radius-1,feather.Value)+"°",
                Percent(outlines.Value),PlumeFlash?"ON":"OFF",SamMask?"ON":"OFF",SynthDeck?"ON":"OFF",
                Percent(contour.Value),Percent(contrast.Value),Percent(walls.Value),
                Percent(brightness.Value),Percent(nightGrain.Value),Percent(resolution.Value),adaptive.Value?"ON":"OFF",
                targetRate.Value.ToString(),depthCull.Value?"ON":"OFF",minPixels.Value.ToString("0.00")+" px",transition.Value.ToString("0.00")+" s",view.ToString().ToUpperInvariant()};
            settingsTitle.text="VISOR   /   "+titles[page]+"     "+(page+1)+"/"+pages.Length;
            int[] ids=pages[page];
            var rows=new string[ids.Length];
            var shown=new string[ids.Length];
            for(int i=0;i<ids.Length;i++)
            {
                int id=ids[i];
                rows[i]=i==selected ? "<color=#75FFE0>> "+names[id]+"</color>" : "  "+names[id];
                shown[i]=i==selected ? "<color=#75FFE0>"+values[id]+"</color>" : values[id];
            }
            settingsRows.text=string.Join("\n",rows);
            settingsValues.text=string.Join("\n",shown);
            settingsFooter.text=MenuEditing ? "Up/down   Rows & pages    Left/right   Edit\nRadial Menu   Close" : "Arrows  Edit     Enter  Next page     "+settingsKey.Value+"  Close\n"+view+"   /   "+Percent(quality.Current)+" scale   /   "+Mathf.RoundToInt(quality.Fps)+" FPS";
        }
    }
}
