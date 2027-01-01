#if NXF_HUNTSMEN_WEAPONS && NXF_ARGUS
using System;
using HarmonyLib;
using UnityEngine;

namespace NukeOps.NX
{
    // 0.35 split the jet noise into individual channels. Bind fresh sources on
    // the local aircraft, using the game's live mixer and clip references.
    internal static class ColdFrontAudio
    {
        static void Bind(Component target, object reference, params string[] names)
        {
            BindFields(target,target,reference,names);
        }
        static void BindFields(Component target, object fields, object reference, params string[] names)
        {
            foreach (var name in names)
            {
                var field = AccessTools.Field(reference.GetType(), name);
                if (field == null) throw new MissingFieldException(name);
                var value = field.GetValue(reference);
                if (field.FieldType != typeof(AudioSource))
                {
                    field.SetValue(fields, value);
                    continue;
                }
                var template = value as AudioSource;
                if (!template || field.GetValue(fields) as AudioSource) continue;
                var holder = new GameObject("FR80 " + name);
                holder.SetActive(false);
                holder.transform.SetParent(target.transform, false);
                var channel = holder.AddComponent<AudioSource>();
                channel.outputAudioMixerGroup = template.outputAudioMixerGroup;
                channel.clip = template.clip;
                channel.loop = template.loop;
                channel.playOnAwake = template.playOnAwake;
                channel.volume = template.volume;
                channel.pitch = template.pitch;
                channel.priority = template.priority;
                channel.spatialBlend = template.spatialBlend;
                channel.minDistance = template.minDistance;
                channel.maxDistance = template.maxDistance;
                channel.dopplerLevel = template.dopplerLevel;
                channel.spread = template.spread;
                channel.rolloffMode = template.rolloffMode;
                if (channel.rolloffMode == AudioRolloffMode.Custom)
                    channel.SetCustomCurve(AudioSourceCurveType.CustomRolloff,template.GetCustomCurve(AudioSourceCurveType.CustomRolloff));
                channel.enabled = template.enabled;
                field.SetValue(fields, channel);
                holder.SetActive(true);
            }
        }
        static void Cockpit(Aircraft aircraft, Aircraft model)
        {
            var warning = aircraft.GetComponentInChildren<CockpitWarningLights>(true);
            var original = model.GetComponentInChildren<CockpitWarningLights>(true);
            var terrain = AccessTools.Field(typeof(CockpitWarningLights),"terrainWarningRenderer");
            if (warning && !(terrain.GetValue(warning) as Renderer))
            {
                var lights = (Renderer[])AccessTools.Field(typeof(CockpitWarningLights),"lightRenderers").GetValue(warning);
                var lamp = Array.Find(aircraft.GetComponentsInChildren<MeshRenderer>(true),
                    r => r.name == "NX_Cockpit_D19_Controls_Signal_GearNose");
                if (!lamp) throw new MissingReferenceException("gear annunciator");
                var nativeLamp = original ? terrain.GetValue(original) as Renderer : null;
                Renderer Make(string key, float offset)
                {
                    var indicator = new GameObject("NX_Cockpit_D19_" + key);
                    indicator.layer = lamp.gameObject.layer;
                    indicator.transform.SetParent(lamp.transform.parent,false);
                    indicator.transform.localScale = lamp.transform.localScale;
                    indicator.transform.SetPositionAndRotation(lamp.transform.position +
                        aircraft.transform.right * offset, lamp.transform.rotation);
                    indicator.AddComponent<MeshFilter>().sharedMesh = lamp.GetComponent<MeshFilter>().sharedMesh;
                    var lens = indicator.AddComponent<MeshRenderer>();
                    lens.sharedMaterial = nativeLamp ? nativeLamp.sharedMaterial : lamp.sharedMaterial;
                    lens.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                    lens.enabled = false;
                    return lens;
                }
                terrain.SetValue(warning,Make("TerrainLamp",.024f));
                if (lights == null || lights.Length == 0)
                    AccessTools.Field(typeof(CockpitWarningLights),"lightRenderers").SetValue(warning,
                        new Renderer[] { Make("MissileLamp",.042f) });
                if (original)
                {
                    var clip = AccessTools.Field(typeof(CockpitWarningLights),"terrainWarningClip");
                    clip.SetValue(warning,clip.GetValue(original));
                }
                Plugin.Log.LogInfo("Cold Front terrain annunciator attached");
            }
        }

        internal static void Apply(Harmony harmony) =>
            harmony.Patch(AccessTools.Method(typeof(Aircraft), "Awake"), prefix: new HarmonyMethod(typeof(ColdFrontAudio), nameof(Attach)));

        static void Attach(Aircraft __instance)
        {
            if (!NxOwn.Is(__instance)) return;
            try
            {
                foreach (var kv in Encyclopedia.Lookup)
                {
                    if (!(kv.Value is AircraftDefinition def) || !def.unitPrefab || kv.Key == "NukeOps_Huntsmen") continue;
                    var source = def.unitPrefab.GetComponent<Aircraft>();
                    var engine = def.unitPrefab.GetComponentInChildren<Turbojet>(true);
                    if (!source || !engine || !(bool)AccessTools.Field(typeof(Aircraft),"useDirectionalAudio").GetValue(source) ||
                        !(AccessTools.Field(typeof(Turbojet),"turbineIntakeAudio").GetValue(engine) as AudioSource)) continue;
                    var nozzles = global::NukeOps.NX.GameTypes.Named("JetNozzle");
                    var burners = AccessTools.Field(nozzles, "afterburners");
                    object model = null;
                    foreach (var nozzle in source.GetComponentsInChildren(nozzles,true))
                        if (burners.GetValue(nozzle) is Array items && items.Length > 0)
                            model = items.GetValue(0);
                    if (model == null || !(AccessTools.Field(model.GetType(),"distantSource").GetValue(model) as AudioSource)) continue;
                    var localNozzles = __instance.GetComponentsInChildren<JetNozzle>(true);
                    if (localNozzles.Length == 0) throw new MissingReferenceException("No jet nozzles");
                    AccessTools.Field(typeof(Aircraft),"nozzles").SetValue(__instance,localNozzles);
                    Plugin.Log.LogInfo($"Cold Front audio tracking {localNozzles.Length} nozzles");
                    foreach (var nozzle in localNozzles)
                        if (burners.GetValue(nozzle) is Array stages)
                            foreach (var stage in stages)
                                BindFields(nozzle,stage,model,"source","distantSource","interiorSound","exteriorSound","afterburnerVolume");
                    Bind(__instance,source,"turbineAirAudio","turbineAirBasePitch","turbineAirPitchRange","turbineAirInteriorSound","turbineAirExteriorSound",
                        "intakeAirAudio","intakeAirDistantAudio","exhaustAirMaxAudio","exhaustAirMinAudio","exhaustAirDistantAudio","useDirectionalAudio");
                    foreach (var jet in __instance.GetComponentsInChildren<Turbojet>(true))
                        Bind(jet,engine,"turbineSpoolAudio","turbineIntakeAudio","interiorSpoolSound","exteriorSpoolSound",
                            "turbineAudioBasePitch","turbineAudioPitchRange","turbineAudioVolume");
                    Plugin.Log.LogInfo("Cold Front jet audio linked via " + kv.Key);
                    Cockpit(__instance,source);
                    return;
                }
                Plugin.Log.LogError("No compatible jet audio available");
            }
            catch (Exception e) { Plugin.Log.LogError("Cold Front jet audio: " + e); }
        }
    }
}

#endif



