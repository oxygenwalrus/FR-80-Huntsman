using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Text;
using HarmonyLib;
using UnityEngine;

namespace NukeOps.NX
{
    internal static class Systems056
    {
        static readonly System.Reflection.FieldInfo rejection = AccessTools.Field(typeof(IRSeeker),"flareRejectionBase");
        static bool restored, diagnosticError;
        static float nextScan, nextIdle;
        static bool recording;
        static bool Archangel(IRSeeker ir) => ir && (ir.name == "HW_archangel" || ir.name == "HW_archangel(Clone)");
        static void Restore(IRSeeker ir)
        {
            if (!Archangel(ir) || rejection == null || (float)rejection.GetValue(ir) > 0f) return;
            rejection.SetValue(ir,5f);
            Plugin.Log.LogInfo("SYS056 Archangel base flare rejection restored to 5 on "+ir.name);
        }
        internal static void RestorePrefab()
        {
            if (restored || Time.unscaledTime < nextScan) return;
            nextScan=Time.unscaledTime+1f;
            foreach(var ir in Resources.FindObjectsOfTypeAll<IRSeeker>())
                if(Archangel(ir) && !ir.gameObject.scene.IsValid()) { Restore(ir); restored=true; }
        }
        internal static void InstallIR(Harmony h)
        {
            h.Patch(AccessTools.DeclaredMethod(typeof(IRSeeker),"Initialize"),prefix:new HarmonyMethod(typeof(Systems056),nameof(BeforeIR)));
        }
        static void BeforeIR(IRSeeker __instance) => Restore(__instance);

        static readonly ConditionalWeakTable<Transform,Rest> rest = new ConditionalWeakTable<Transform,Rest>();
        sealed class Rest { public Quaternion rotation; }
        static void Remember(ControlSurface __instance,Aircraft ___aircraft)
        {
            try {
                if(!___aircraft || !NxOwn.Is(___aircraft))return;
                surfaces.GetOrCreateValue(___aircraft).Add(__instance);
                __instance.GetJobTransforms(out var mesh,out _,out _);
                if(mesh) rest.GetValue(mesh,t=>new Rest{rotation=t.localRotation});
            } catch(Exception e){Warn(e);}
        }
        // Aircraft.controlSurfaces only contains split surfaces. Capture every owned surface at Awake.
        static readonly ConditionalWeakTable<Aircraft,List<ControlSurface>> surfaces=new ConditionalWeakTable<Aircraft,List<ControlSurface>>();
        static void Warn(Exception e)
        {
            if(diagnosticError)return;
            diagnosticError=true;
            Plugin.Log.LogWarning("SYS056 diagnostic error "+e);
        }
        internal static void Flight(Aircraft ac,bool assist,Vector3 raw,Vector3 shaped,Vector3 output)
        {
            try {
                if(!recording || !GameManager.IsLocalAircraft(ac) || !ac.rb)return;
                if(ac.speed<1f && raw.sqrMagnitude<.0025f){
                    if(Time.fixedTime<nextIdle)return;
                    nextIdle=Time.fixedTime+5f;
                }
                var rate=ac.transform.InverseTransformDirection(ac.rb.angularVelocity)*Mathf.Rad2Deg;
                var v=ac.transform.InverseTransformDirection(ac.rb.linearVelocity);
                var aoa=ac.speed<1f ? 0f : -Mathf.Atan2(v.y,v.z)*Mathf.Rad2Deg;
                var g=Vector3.Dot(ac.accel+Vector3.up,ac.transform.up);
                var sb=new StringBuilder(380);
                sb.Append(FormattableString.Invariant($"SYS056 FLT t={Time.fixedTime:F3} assist={assist} speed={ac.speed:F1} agl={ac.radarAlt:F1} aoa={aoa:F2} g={g:F2} raw={raw.ToString("F3")} shaped={shaped.ToString("F3")} out={output.ToString("F3")} rateXYZ={rate.ToString("F2")}"));
                if(surfaces.TryGetValue(ac,out var list))
                    foreach(var c in list){
                        if(!c)continue;
                        c.GetJobTransforms(out var mesh,out _,out _);
                        if(!mesh || !rest.TryGetValue(mesh,out var zero))continue;
                        var delta=Quaternion.Inverse(zero.rotation)*mesh.localRotation;
                        sb.Append(' ').Append(c.name).Append('=').Append(Mathf.DeltaAngle(0,delta.eulerAngles.x).ToString("F1",System.Globalization.CultureInfo.InvariantCulture));
                    }
                Plugin.Log.LogInfo(sb.ToString());
            } catch(Exception e){Warn(e);}
        }

        sealed class Track { internal float next, lastJam=-1f; internal Missile.SeekerMode mode; internal PersistentID target; internal bool jam; }
        static readonly ConditionalWeakTable<Missile,Track> tracks=new ConditionalWeakTable<Missile,Track>();
        static readonly System.Reflection.FieldInfo seekerMissile=AccessTools.Field(typeof(MissileSeeker),"missile");
        static readonly System.Reflection.FieldInfo jammed=AccessTools.Field(typeof(ARHSeeker),"isJammed");
        static readonly System.Reflection.FieldInfo irCurrent=AccessTools.Field(typeof(IRSeeker),"flareRejectionCurrent");
        static void Event(Missile m,string kind,MissileSeeker seeker=null)
        {
            try {
                if(!m || !m.owner || !GameManager.IsLocalAircraft(m.owner) || !NxOwn.Is(m.owner))return;
                var tr=tracks.GetOrCreateValue(m);
                float t=m.timeSinceSpawn;
                if(kind=="jam" && t>=tr.lastJam && t-tr.lastJam<.25f)return;
                if(kind=="jam")tr.lastJam=t;
                if(kind=="init"){tr.next=0;tr.lastJam=-1;}
                bool jam=seeker is ARHSeeker && jammed?.GetValue(seeker) is bool value && value;
                if(kind=="track" && t<tr.next && m.seekerMode==tr.mode && m.targetID==tr.target && jam==tr.jam)return;
                tr.mode=m.seekerMode;tr.target=m.targetID;tr.jam=jam;
                string state="mode="+m.seekerMode+" target="+(m.targetID.NotValid?"none":m.targetID.Id.ToString());
                if(seeker is ARHSeeker)state+=" jammed="+jam;
                if(seeker is IRSeeker)state+=" rejection="+irCurrent?.GetValue(seeker);
                tr.next=t+.5f;
                Plugin.Log.LogInfo(FormattableString.Invariant($"SYS056 MSL t={Time.fixedTime:F3} id={m.GetInstanceID()} name={m.name} age={t:F2} event={kind} {state}"));
            } catch(Exception e){Warn(e);}
        }
        static void Note(MissileSeeker seeker,string kind)
        {
            try { Event(seekerMissile?.GetValue(seeker) as Missile,kind,seeker); }
            catch(Exception e){ Warn(e); }
        }
        static void Init(MissileSeeker __instance)=>Note(__instance,"init");
        static void Seek(MissileSeeker __instance)=>Note(__instance,"track");
        static void Jam(MissileSeeker __instance)=>Note(__instance,"jam");
        static void Flare(MissileSeeker __instance)=>Note(__instance,"target-flare");
        static void Lost(MissileSeeker __instance)=>Note(__instance,"ir-loss");
        static void Burst(Missile __instance,bool hitArmor,bool hitTerrain)=>Event(__instance,hitArmor?"armor":hitTerrain?"terrain":"detonate");
        internal static void InstallDiagnostics(Harmony h)
        {
            void Post(Type type,string method,string callback)
            {
                h.Patch(AccessTools.DeclaredMethod(type,method),postfix:new HarmonyMethod(typeof(Systems056),callback));
            }
            Post(typeof(ControlSurface),"Awake",nameof(Remember));
            foreach(var type in new[]{typeof(IRSeeker),typeof(ARHSeeker),typeof(SARHSeeker)}){
                Post(type,"Initialize",nameof(Init));
                Post(type,"Seek",nameof(Seek));
            }
            Post(typeof(IRSeeker),"IRSeeker_OnTargetFlare",nameof(Flare));
            Post(typeof(IRSeeker),"LoseLock",nameof(Lost));
            Post(typeof(ARHSeeker),"ARHSeeker_OnJam",nameof(Jam));
            Post(typeof(Missile),"Detonate",nameof(Burst));
            recording=true;
            Plugin.Log.LogInfo("SYS056 local flight and seeker diagnostics ready");
        }
    }
}

