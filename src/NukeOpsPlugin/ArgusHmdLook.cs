using System;
using System.Collections.Generic;
using BepInEx.Configuration;
using HarmonyLib;
using NuclearOption.PhysicalHUD;
using NuclearOption.PhysicalHUD.Rendering;
using TMPro;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;
using UnityEngine.Rendering.Universal;
using UnityEngine.UI;

namespace NukeOps.NX
{
    // A dark edge for the A.R.G.U.S. words and marks, and the thermal settings. The game's own helmet symbols are left exactly as the game draws them
    // (director 2026-12-31: the rim round every symbol looked "deep fried").
    internal static class ArgusHmdLook
    {
        const string Section = "Huntsmen Pilot";
        static ConfigEntry<bool> on;
        static ConfigEntry<float> rim, thermalSee, thermalGlow, thermalDetail;
        static readonly int ThermalId = Shader.PropertyToID("_HuntsmenThermal");
        static readonly int OutlineWidth = Shader.PropertyToID("_OutlineWidth"), OutlineSoftness = Shader.PropertyToID("_OutlineSoftness"),
            OutlineColor = Shader.PropertyToID("_OutlineColor"), FaceDilate = Shader.PropertyToID("_FaceDilate");
        static readonly Dictionary<Material, float> faces = new Dictionary<Material, float>();
        static readonly Dictionary<int, Material> textClones = new Dictionary<int, Material>();
        static readonly List<Shadow> strokes = new List<Shadow>();
        static readonly Dictionary<Material, Material> sources = new Dictionary<Material, Material>();      // clone -> the game's own
        static Shader plain;


        internal static void Apply(Harmony harmony, ConfigFile config)
        {
            on = config.Bind(Section, "HMD projection look", true,
                "Give the A.R.G.U.S. words and marks on the helmet display a dark edge. The game's own symbols always look as in a stock aircraft.");
            rim = config.Bind(Section, "HMD contrast rim", .75f, new ConfigDescription(
                "Darkness of that edge. 0 turns it off.", new AcceptableValueRange<float>(0f, 1f)));
            // Visor thermal / false-colour modes (D19 shader reads the global _HuntsmenThermal; zero is the old picture).
            thermalSee = config.Bind(Section, "Thermal see-through cloud", .8f, new ConfigDescription(
                "Thermal and false-colour visor modes: ground under cloud or haze is drawn from the terrain the visor knows (height, slopes, "
                + "ridges, coast) instead of a flat warm sheet. Tracked units stay hot through cloud; untracked ones are never shown through it.",
                new AcceptableValueRange<float>(0f, 1f)));
            thermalGlow = config.Bind(Section, "Thermal target glow", .8f, new ConfigDescription(
                "Thermal and false-colour visor modes: hot halo around tracked units so small or distant vehicles still stand out.",
                new AcceptableValueRange<float>(0f, 1f)));
            thermalDetail = config.Bind(Section, "Thermal detail", .8f, new ConfigDescription(
                "Thermal and false-colour visor modes: things that stand out from their surroundings in clear air (vehicles, buildings) "
                + "run warmer.", new AcceptableValueRange<float>(0f, 1f)));
            thermalSee.SettingChanged += (_, __) => Thermal();
            thermalGlow.SettingChanged += (_, __) => Thermal();
            thermalDetail.SettingChanged += (_, __) => Thermal();
            Thermal();
            on.SettingChanged += (_, __) => Refresh();
            rim.SettingChanged += (_, __) => Refresh();

        }

        static void Thermal() => Shader.SetGlobalVector(ThermalId, new Vector4(Mathf.Clamp01(thermalSee.Value),
            Mathf.Clamp01(thermalGlow.Value), Mathf.Clamp01(thermalDetail.Value), 0f));

        // ---------------------------------------------------------------------------------------- ARGUS cues on the screen canvas
        // A clone per game text material (never the game's shared one) with a soft black outline; the outline fades with the switch.
        internal static Material TextMaterial(Material source)
        {
            if (source == null || on == null || !source.HasProperty(OutlineWidth) || !source.HasProperty(OutlineColor)) return source;
            int key = source.GetInstanceID();
            if (!textClones.TryGetValue(key, out var clone) || clone == null)
            {
                clone = new Material(source) { name = source.name + " (Huntsman HMD)", hideFlags = HideFlags.HideAndDontSave };
                textClones[key] = clone;
                sources[clone] = source;
                Style(clone);
            }
            return clone;
        }

        // Strokes (gates, brackets, chevrons): a faint dark edge, alpha-blended like the stroke itself.
        internal static void Stroke(Graphic graphic)
        {
            if (graphic == null || on == null) return;
            var edge = graphic.gameObject.AddComponent<Outline>();
            edge.useGraphicAlpha = true;
            strokes.Add(edge);
            Style(edge);
        }

        static float RimOn => on != null && on.Value && !Modes.Vanilla ? Mathf.Clamp01(rim.Value) : 0f;

        static void Style(Material m)
        {
            if (!sources.TryGetValue(m, out var from) || from == null) return;
            m.shader = from.shader; m.CopyPropertiesFromMaterial(from);
            float r = RimOn;
            if (r <= 0f) return;
            if (plain == null) plain = Shader.Find("TextMeshPro/Distance Field");
            if (plain == null) { Plugin.Log.LogWarning("Huntsman HMD words stay as the game draws them: no plain text shader"); return; }
            m.shader = plain;                                 // the game's additive words vanish on white cloud, and so does any dark edge they are given
            m.SetFloat(FaceDilate, .32f);
            m.SetFloat(OutlineWidth, .22f);
            if (m.HasProperty(OutlineSoftness)) m.SetFloat(OutlineSoftness, .1f);
            m.SetColor(OutlineColor, new Color(0f, 0f, 0f, .95f));
            m.EnableKeyword("UNDERLAY_ON");
            m.SetColor("_UnderlayColor", new Color(0f, 0f, 0f, .85f));
            m.SetFloat("_UnderlayOffsetX", 0f); m.SetFloat("_UnderlayOffsetY", 0f);
            m.SetFloat("_UnderlayDilate", .9f); m.SetFloat("_UnderlaySoftness", .4f);
        }

        static void Style(Shadow edge)
        {
            float r = RimOn;
            edge.enabled = r > 0f;
            edge.effectColor = new Color(0f, 0f, 0f, .4f * r);
            edge.effectDistance = new Vector2(1.1f, -1.1f);
        }

        static void Refresh()
        {
            foreach (var m in textClones.Values) if (m != null) Style(m);
            strokes.RemoveAll(s => s == null);
            foreach (var s in strokes) Style(s);
        }
    }
}
