using HarmonyLib;
using NuclearOption.PhysicalHUD;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace NukeOps.NX
{
    // Register after the ordinary stations. The game sorts by displayName and uses slot zero for flares.
    internal sealed class EchoStation : Countermeasure
    {
        static Sprite symbol;
        EchoDecoyDriver driver;
        bool pressed;
        internal bool Out => driver && driver.IsTowed;
        internal bool Captured => Out && driver.Held>0;
        internal string Label => Captured ? "TOW CAP" : Out ? "TOW OUT" : "TOW";
        internal string Count => ammo > 0 ? ammo.ToString() : "0";

        // The game's station list is private; its order is by name and the same on every machine with the same stations.
        internal static int IndexIn(CountermeasureManager manager)
        {
            if (manager == null) return -1;
            var list = AccessTools.Field(typeof(CountermeasureManager), "countermeasureStations")?.GetValue(manager) as System.Collections.IList;
            if (list == null) return -1;
            for (int i = 0; i < list.Count; i++)
                if (AccessTools.Field(list[i].GetType(), "displayName")?.GetValue(list[i]) as string == "TOW") return i;
            return -1;
        }

        internal static void Install(Harmony h)
        {
            h.Patch(AccessTools.Method(typeof(CountermeasureIndicator),"Refresh"),
                postfix:new HarmonyMethod(typeof(EchoStation),nameof(Legacy)));
            h.Patch(AccessTools.Method(typeof(PhysicalCounterMeasureIndicator),"Refresh"),
                postfix:new HarmonyMethod(typeof(EchoStation),nameof(Physical)));
        }

        internal void Bind(EchoDecoyDriver source)
        {
            driver=source;
            displayName="TOW";
            if (!symbol) symbol=CreateSymbol();
            displayImage=symbol;
            ammo=driver.Remaining;
            // Inventory belongs to the existing per-sortie driver. Do not request rearm every physics tick.
            chargeable=true;
            AttachToUnit(driver.Aircraft);
        }
        public override void Fire()
        {
            if (pressed || !driver) return;
            pressed=true;
            driver.DeployManual();
            ammo=driver.Remaining;
        }
        void LateUpdate()
        {
            if (!driver || !aircraft || aircraft.countermeasureManager==null) return;
            ammo=driver.Remaining;
            bool selected=aircraft.countermeasureManager.GetActiveCountermeasure()==this;
            if (!selected || !aircraft.countermeasureTrigger) pressed=false;
            // Stock CountAmmo hides the last round. Refresh after it, including Insert and ARGUS launches.
            if (selected && EchoDecoy.On && GameManager.IsLocalAircraft(aircraft)) UpdateHUD();
        }
        public override void UpdateHUD()
        {
            var hud=SceneSingleton<CombatHUD>.i;
            if (hud && hud.aircraft==aircraft && driver)
            {
                ammo=driver.Remaining;
                hud.DisplayCountermeasures(Label,displayImage,ammo);
            }
        }

        // Both stock indicators assume every non-flare is a jammer. Keep native placement and visibility.
        static void Legacy(Aircraft ___aircraft, Image ___counterImage, Text ___counterName, Text ___counterAmmo)
        {
            if (!___aircraft || PlayerSettings.hudWeapons!=1 ||
                !(___aircraft.countermeasureManager?.GetActiveCountermeasure() is EchoStation tow)) return;
            ___counterImage.sprite=tow.displayImage;
            ___counterImage.enabled=true;
            ___counterName.text=tow.Label;
            ___counterAmmo.text=tow.Count;
            ___counterImage.color=___counterName.color=___counterAmmo.color=
                tow.ammo==0 && !tow.Out ? Color.gray : Color.green;
        }
        static void Physical(Countermeasure ___lastECM, TextMeshPro ___counterName, TextMeshPro ___counterAmmo)
        {
            if (!(___lastECM is EchoStation tow) || !tow || !___counterName.enabled) return;
            ___counterName.text=tow.Label;
            ___counterAmmo.text=tow.Count;
            ___counterAmmo.color=___counterName.color=tow.ammo==0 && !tow.Out ? Color.gray : ArgusStyle.Normal;
        }

        // White alpha mask for tinting by both HUDs. Swept wings, trailing cable, pod and two RF arcs.
        static Sprite CreateSymbol()
        {
            const int n=128;
            var texture=new Texture2D(n,n,TextureFormat.RGBA32,true) {
                name="ECHO tow", wrapMode=TextureWrapMode.Clamp, filterMode=FilterMode.Trilinear
            };
            var pixels=new Color32[n*n];
            for (int y=0;y<n;y++)
            for (int x=0;x<n;x++)
            {
                float u=Mathf.Abs(x-63.5f), v=y+.5f;
                bool jet=(u<7 && v>73 && v<124-u*1.7f)
                    || (u<48 && v>84-u*.24f && v<109-u*.55f)
                    || (u<19 && v>69 && v<84-u*.6f);
                bool cable=u<3 && v>=39 && v<74;
                float dy=v-25, r=Mathf.Sqrt(u*u+dy*dy);
                bool pod=u<9 && Mathf.Abs(dy)<18-u*.55f;
                bool waves=u>Mathf.Abs(dy)*1.25f && (Mathf.Abs(r-21)<3.5f || Mathf.Abs(r-35)<3.5f);
                pixels[y*n+x]=new Color32(255,255,255,(byte)(jet||cable||pod||waves ? 255 : 0));
            }
            texture.SetPixels32(pixels);
            texture.Apply(true,true);
            return Sprite.Create(texture,new Rect(0,0,n,n),new Vector2(.5f,.5f),100,0,SpriteMeshType.FullRect);
        }
    }
}
