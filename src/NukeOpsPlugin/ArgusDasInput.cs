// Rewired / radial integration adapted from Astervolans' NO-VISR 1.0.3 (MIT).
// See DasAssets/NOTICE.txt. No standalone VISR actions, map edits or default bindings.
using System;
using System.Collections.Generic;
using HarmonyLib;
using Rewired;
using Rewired.Data;
using Rewired.UI.ControlMapper;
using UnityEngine;

namespace NukeOps.NX
{
    internal static class ArgusDasInput
    {
        internal enum Request { None, Cycle, Night, Auto, Detail, Reset, Clearer, Darker, Mfds, Palette }
        static readonly string[] Labels={"","Cycle DAS","DAS white night","DAS automatic","DAS terrain detail","DAS reset mode and detail","DAS increase see-through","DAS decrease see-through","DAS toggle MFD see-through","DAS cycle colour mode"};
        static readonly int[] ActionIds={0,9241,9242,9243,9244,9245,9246,9247,9252,9253};
        static readonly int[] Ids={-1,-1,-1,-1,-1,-1,-1,-1,-1,-1};
        static RadialMenuAction radial;
        static ArgusVisor owner;
        static Request queued;
        internal static ArgusVisor Panel => owner;
        internal static bool Ready => owner!=null && owner.isActiveAndEnabled && owner.LocalPanel;
        internal static void Queue(Request request) { if (Ready) queued=request; }
        static bool disabled, controlsDisabled, checkedVisr;
        static Func<bool> visrActive;

        // ARGUS controls, listed first in the Huntsman group (ids 9248 up; no default bindings).
        internal enum Control { Wheel, LockThreat, Focus, Visor }
        static readonly string[] ControlNames={"Huntsmen_ArgusWheel","Huntsmen_ArgusLock","Huntsmen_ArgusFocus","Huntsmen_ArgusVisor"};
        static readonly string[] ControlLabels={"Huntsman / ARGUS wheel (tap accepts)","ARGUS lock threat","ARGUS highlight radar","ARGUS visor on/off"};
        static readonly int[] ControlIds={-1,-1,-1,-1};

        internal static bool Held(Control control) => Read(control,false);
        internal static bool Pressed(Control control) => Read(control,true);
        static bool Read(Control control,bool down)
        {
            if (controlsDisabled || !ReInput.isReady || GameManager.playerInput==null) return false;
            int id=ControlIds[(int)control];
            if (id<0) return false;
            try { return down ? GameManager.playerInput.GetButtonDown(id) : GameManager.playerInput.GetButton(id); }
            catch (Exception e) { controlsDisabled=true; Plugin.Log.LogWarning("ARGUS controls using keys only: "+e.Message); return false; }
        }

        // Read-only coexistence with standalone NO-VISR 1.0.3. Never toggle someone else's mod.
        internal static bool StandaloneActive()
        {
            if (!checkedVisr)
            {
                if (!BepInEx.Bootstrap.Chainloader.PluginInfos.TryGetValue("com.astervolans.novisr",out var info))
                { checkedVisr=true; return false; }
                if (info.Instance==null) return false;
                try
                {
                    object state=AccessTools.Property(info.Instance.GetType(),"State")?.GetValue(null);
                    if (state==null) return false;
                    var getter=AccessTools.PropertyGetter(state.GetType(),"Active");
                    visrActive=(Func<bool>)Delegate.CreateDelegate(typeof(Func<bool>),state,getter);
                }
                catch (Exception e) { Plugin.Log.LogWarning("Standalone VISR status unavailable: "+e.Message); }
                checkedVisr=true;
            }
            return visrActive!=null && visrActive();
        }

        internal static void Install()
        {
            var h=new Harmony(Plugin.Guid + ".das.input");
            void Prefix(Type t,string method,string patch,Type[] types=null)
            {
                try
                {
                    var m=AccessTools.Method(t,method,types);
                    if (m!=null) h.Patch(m,prefix:new HarmonyMethod(typeof(ArgusDasInput),patch));
                }
                catch (Exception e) { Plugin.Log.LogWarning("DAS controls "+method+": "+e.Message); }
            }
            Prefix(typeof(InputManager_Base),"Awake",nameof(Register));
            Prefix(typeof(ControlMapper),"Initialize",nameof(Mapper));
            Prefix(typeof(ControlMapper),"Open",nameof(Mapper),new[]{typeof(bool)});
            Prefix(typeof(RadialMenuMain),"OpenMenu",nameof(Opening));
            Prefix(typeof(RadialMenuMain),"SetupMain",nameof(Menu));
            Prefix(typeof(RadialMenuAction),nameof(RadialMenuAction.TriggerAction),nameof(Trigger));
            try
            {
                var inUse=AccessTools.Method(typeof(RadialMenuMain),nameof(RadialMenuMain.IsInUse));
                if (inUse!=null) h.Patch(inUse,postfix:new HarmonyMethod(typeof(ArgusDasInput),nameof(WheelInUse)));
            }
            catch (Exception e) { Plugin.Log.LogWarning("ARGUS wheel: "+e.Message); }
        }

        // While the ARGUS wheel is up the game treats it as its own: the mouse moves the pointer, not the view or the stick.
        static void WheelInUse(ref bool __result) => __result|=ArgusWheel.IsOpen;

        static void Register(InputManager_Base __instance)
        {
            try
            {
                var data=AccessTools.Field(typeof(InputManager_Base),"_userData")?.GetValue(__instance) as UserData;
                var night=data?.GetAction("Night Vis");
                if (night==null) return;
                Ids[0]=night.id;
                var counter=AccessTools.Field(typeof(UserData),"actionIdCounter");
                int Add(string name,string label,int id)
                {
                    var action=data.GetAction(name);
                    if (action==null)
                    {
                        if (counter==null || data.ContainsAction(id)) return -1;
                        int previous=(int)counter.GetValue(data);
                        try { counter.SetValue(data,id-1); data.AddAction(night.categoryId); }
                        finally { counter.SetValue(data,Math.Max(previous,id+1)); }
                        var actions=data.GetActions_Copy();
                        action=actions[actions.Count-1];
                        void Set(string field,object value) => AccessTools.Field(typeof(InputAction),field).SetValue(action,value);
                        Set("_name",name); Set("_descriptiveName","Huntsmen / "+label);
                        Set("_type",InputActionType.Button); Set("_userAssignable",true);
                        Set("_behaviorId",night.behaviorId); Set("_categoryId",night.categoryId);
                    }
                    return action.id;
                }
                for(int i=1;i<Ids.Length;i++) Ids[i]=Add("Huntsmen_"+(Request)i,Labels[i],ActionIds[i]);
                for(int i=0;i<ControlIds.Length;i++) ControlIds[i]=Add(ControlNames[i],ControlLabels[i],9248+i);
            }
            catch (Exception e) { Plugin.Log.LogWarning("DAS action registration: "+e.Message); }
        }
        static void Mapper(ControlMapper __instance)
        {
            try
            {
                if (Ids[0]<0 || !(AccessTools.Field(typeof(ControlMapper),"_mappingSets")?.GetValue(__instance) is Array sets)) return;
                foreach (var set in sets)
                {
                    if (set==null || Convert.ToInt32(AccessTools.Field(set.GetType(),"_actionListMode")?.GetValue(set))!=1) continue;
                    var field=AccessTools.Field(set.GetType(),"_actionIds");
                    if (!(field?.GetValue(set) is int[] ids)) continue;
                    int at=Array.IndexOf(ids,Ids[0]);
                    if (at<0) continue;
                    var next=new List<int>(ids);
                    foreach (int id in ControlIds) if (id>=0 && !next.Contains(id)) next.Insert(++at,id);
                    for(int i=1;i<Ids.Length;i++) if (Ids[i]>=0 && !next.Contains(Ids[i])) next.Insert(++at,Ids[i]);
                    if (next.Count==ids.Length) continue;
                    field.SetValue(set,next.ToArray());
                    AccessTools.Field(set.GetType(),"_actionIdsReadOnly")?.SetValue(set,null);
                }
            }
            catch (Exception e) { Plugin.Log.LogWarning("DAS binding menu: "+e.Message); }
        }
        internal static void Release(ArgusVisor visor)
        {
            if (owner!=visor) return;
            owner=null; queued=Request.None;
        }
        internal static Request Poll(ArgusVisor visor)
        {
            owner=visor;
            if (queued!=Request.None) { var request=queued; queued=Request.None; return request; }
            if (disabled || !ReInput.isReady || GameManager.playerInput==null) return Request.None;
            try
            {
                for(int i=1;i<Ids.Length;i++)
                    if (Ids[i]>=0 && GameManager.playerInput.GetButtonDown(Ids[i])) return (Request)i;
            }
            catch (Exception e) { disabled=true; Plugin.Log.LogWarning("DAS using F1 binding: "+e.Message); }
            return Request.None;
        }
        // A visor frame, horizon and the D19 nose chevron in the radial menu's tint.
        static Sprite Icon()
        {
            const int n=96;
            var pixels=new Color32[n*n];
            for (int y=0;y<n;y++)
                for (int x=0;x<n;x++)
                {
                    float u=Mathf.Abs(x-47.5f),v=y-47.5f;
                    float border=Mathf.Max(u-41,Mathf.Max(Mathf.Abs(v)-29,u+Mathf.Abs(v)-59));
                    bool rim=border<=0 && border>=-4;
                    bool horizon=u>=19 && u<34 && Mathf.Abs(v)<2;
                    bool nose=u<=16 && Mathf.Abs(v+u*.66f-5)<2.7f;
                    if (rim || horizon || nose) pixels[y*n+x]=new Color32(255,255,255,255);
                }
            var tex=new Texture2D(n,n,TextureFormat.RGBA32,false){hideFlags=HideFlags.DontSave};
            tex.SetPixels32(pixels);
            tex.Apply(false,true);
            var sprite=Sprite.Create(tex,new Rect(0,0,n,n),new Vector2(.5f,.5f),100,0,SpriteMeshType.FullRect);
            sprite.hideFlags=HideFlags.DontSave;
            return sprite;
        }
        // A second hold belongs to the open Huntsman page. Leave the weapon wheel alone.
        static bool Opening(RadialMenuMain __instance, RadialMenuMain.RadialMenuType ___currentState)
        {
            if (!ArgusWheel.Browsing) return true;
            if (___currentState!=RadialMenuMain.RadialMenuType.Main) { ArgusWheel.CancelMenu(); return true; }
            __instance.CloseMenu();
            return false;
        }

        static void Menu(RadialMenuMain __instance, Aircraft ___aircraft)
        {
            try
            {
                var field=AccessTools.Field(typeof(RadialMenuMain),"actionsMain");
                if (!(field?.GetValue(__instance) is RadialMenuAction[] actions)) return;
                var list=new List<RadialMenuAction>(actions);
                if (radial!=null) list.Remove(radial);
                if (NxOwn.Is(___aircraft))
                {
                    if (radial==null)
                    {
                        var template=list.Find(a=>a!=null && a.GetActionType()==RadialMenuAction.ActionType.Nightvis);
                        if (template==null) return;
                        radial=UnityEngine.Object.Instantiate(template);
                        radial.name="NX_Huntsman_Menu";
                        radial.DisplayName="HUNTSMAN  /  Cockpit";
                        radial.hideFlags=HideFlags.DontSave;
                        AccessTools.Field(typeof(RadialMenuAction),"iconSprite")?.SetValue(radial,Icon());
                    }
                    list.Add(radial);
                }
                if (list.Count!=actions.Length) field.SetValue(__instance,list.ToArray());
            }
            catch (Exception e) { Plugin.Log.LogWarning("DAS radial: "+e.Message); }
        }
        static bool Trigger(RadialMenuAction __instance, Aircraft __0)
        {
            if (!ReferenceEquals(__instance,radial)) return true;
            ArgusWheel.OpenMenu(__0);
            return false;
        }
    }
}
