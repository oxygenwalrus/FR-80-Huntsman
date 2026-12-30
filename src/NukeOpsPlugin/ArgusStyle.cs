using System;
using System.Collections.Generic;
using NuclearOption.UIStyleSystem;
using UnityEngine;
using UnityEngine.UI;

namespace NukeOps.NX
{
    // One look per surface (rules: 01_SPECIFICATION/aircraft/huntsmen/ARGUS_DISPLAY_HANDOFF.md, "UI style rules").
    //  Visor   = the game's own HUD: its HUD font (Brass Mono), the player's HMD text size, the active colour theme
    //            (normal / warning / alert, which the player may change for colour vision), the game's distance format.
    //  Cockpit = the Huntsman MFDs: the layout's Barlow font, bold, 10 px floor, the MFD palette and colour rule.
    internal static class ArgusStyle
    {
        // ------------------------------------------------------------------------------------------------ visor
        static readonly Color fallbackNormal = new Color(0f, 1f, 0f), fallbackWarning = new Color(1f, 1f, 0f),
            fallbackAlert = new Color(1f, 0f, 0f), fallbackHostile = new Color(1f, 0.078f, 0.039f);

        static ColorTheme Theme
        {
            get { try { return ThemeManager.Active != null ? ThemeManager.Active.ColorTheme : null; } catch { return null; } }
        }

        /// <summary>Nominal state and ARGUS advice: the game's "all clear" colour (green by default).</summary>
        internal static Color Normal { get { var t = Theme; return t != null ? t.AllClear : fallbackNormal; } }
        /// <summary>Caution: the game's warning colour (yellow by default).</summary>
        internal static Color Caution { get { var t = Theme; return t != null ? t.Warning : fallbackWarning; } }
        /// <summary>Warning: the game's alert colour (red by default).</summary>
        internal static Color Alert { get { var t = Theme; return t != null ? t.Alert : fallbackAlert; } }
        /// <summary>A hostile position (last known): the game's hostile marker colour.</summary>
        internal static Color Hostile { get { var t = Theme; return t != null ? t.HudUnitHostile : fallbackHostile; } }
        /// <summary>Guidance amber for the 3D notch window and roll guide: the theme's caution 30 % toward its alert (orange by default).</summary>
        internal static Color Guide => Color.Lerp(Caution, Alert, 0.3f);

        // The game's HMD labels are fontSize = hmdTextSize on rects scaled 0.5 (GameWorld scene: HMDCenter/Speed/Airspeed,
        // Bearing_Value, IconLayer/targetText all at localScale 0.5), so they draw at half the setting on the 1080 canvas.
        internal const float GameTextScale = 0.5f;

        /// <summary>The game's HMD text size on the 1080-high ARGUS root (20 at the default setting).</summary>
        internal static int VisorSize(float k = 1f) =>
            Mathf.Max(8, Mathf.RoundToInt(VisorSetting * GameTextScale * k * (HuntsmanPhysicalHud.Active ? 1.2f : 1f)));

        internal static float VisorSetting => HuntsmanPhysicalHud.Active ? 40f * HuntsmanPhysicalHud.TextScale : Mathf.Clamp(PlayerSettings.hmdTextSize,16f,80f);

        // Read the live 0.35 HUD style, including any replacement font material.
        static readonly System.Reflection.FieldInfo targetInfoField = typeof(CombatHUD).GetField("targetInfo",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
        internal static TMPro.TextMeshProUGUI NativeLabel()
        {
            var hud=SceneSingleton<CombatHUD>.i;
            return hud ? targetInfoField?.GetValue(hud) as TMPro.TextMeshProUGUI : null;
        }
        internal static TMPro.TextMeshProUGUI HudText(GameObject node, TMPro.TextMeshProUGUI source, int size)
        {
            var t=node.AddComponent<TMPro.TextMeshProUGUI>();
            if(source && source.font)
            {
                t.font=source.font;
                if(source.fontSharedMaterial) t.fontSharedMaterial=ArgusHmdLook.TextMaterial(source.fontSharedMaterial);
                t.fontStyle=source.fontStyle;
                t.characterSpacing=source.characterSpacing;
                t.fontWeight=source.fontWeight;
            }
            t.fontSize=size;
            t.enableAutoSizing=false;
            t.richText=false;
            t.raycastTarget=false;
            t.alignment=TMPro.TextAlignmentOptions.Center;
            t.textWrappingMode=TMPro.TextWrappingModes.NoWrap;
            t.overflowMode=TMPro.TextOverflowModes.Overflow;
            t.text=string.Empty;
            return t;
        }

        static Font visorFont;
        static float visorMissUntil;

        /// <summary>The game's HUD font (Brass Mono, the same asset its missile warning uses). It has no degree sign.</summary>
        internal static Font VisorFont()
        {
            if (visorFont != null) return visorFont;
            if (Time.realtimeSinceStartup < visorMissUntil) return Builtin();
            try
            {
                // Best: the family name. Then the asset's file name in the game ("regular", from regular.otf), only if the
                // family is unknown; "regular_cozy" / "regular_comfortable" are other Brass Mono cuts and are not taken.
                Font byName = null;
                foreach (var f in Resources.FindObjectsOfTypeAll<Font>())
                {
                    if (f == null) continue;
                    var names = f.fontNames;
                    if (names != null && Array.Exists(names, n => n != null && n.StartsWith("Brass Mono", StringComparison.OrdinalIgnoreCase)))
                    { visorFont = f; break; }
                    if (byName == null && (f.name == "regular" || f.name.StartsWith("Brass Mono", StringComparison.OrdinalIgnoreCase))
                        && (names == null || names.Length == 0 || Array.TrueForAll(names, n => string.IsNullOrEmpty(n) || n == f.name)))
                        byName = f;
                }
                if (visorFont == null) visorFont = byName;
            }
            catch (Exception e) { Plugin.Log.LogWarning("ARGUS: game HUD font lookup failed: " + e.Message); }
            if (visorFont == null)
            {
                visorMissUntil = Time.realtimeSinceStartup + 10f;      // the HUD may not be loaded yet: look again later, not every frame
                Plugin.Log.LogWarning("ARGUS: game HUD font not found yet; visor text uses Unity's built-in font");
            }
            else Plugin.Log.LogInfo("ARGUS: visor font " + visorFont.name);
            return visorFont != null ? visorFont : Builtin();
        }

        // Cockpit text takes its font from the MFD's own texts (HuntsmenScreens, HuntsmenRadarMap, HuntsmenCombatPortal,
        // ArgusRecovery and the warning slot pass the layout's Barlow-Medium in), so no lookup is needed here.

        static Font Builtin()
        {
            Font font;
            try { font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf"); }
            catch (ArgumentException) { font = null; }
            return font != null ? font : Resources.GetBuiltinResource<Font>("Arial.ttf");
        }

        // The game's distance reading ("24km", "4.5km", "800m", "12.9nm"), cached per 10 m and unit system.
        static readonly Dictionary<int, string> distances = new Dictionary<int, string>();
        static PlayerSettings.UnitSystem distanceUnits;

        internal static string Distance(float metres)
        {
            if (distanceUnits != PlayerSettings.unitSystem || distances.Count > 4096) { distances.Clear(); distanceUnits = PlayerSettings.unitSystem; }
            int key = Mathf.Clamp(Mathf.RoundToInt(metres / 10f), 0, 100000);
            if (!distances.TryGetValue(key, out var text))
                distances[key] = text = UnitConverter.DistanceReading(key * 10f);
            return text;
        }

        // ------------------------------------------------------------------------------------------------ cockpit
        // The Huntsman MFD palette (HuntsmenScreens.P; tools/tests/test_argus_talos.py keeps the two equal).
        internal static readonly Color MfdGreen = new Color32(26, 255, 90, 255);      // normal state
        internal static readonly Color MfdLabel = new Color32(168, 222, 186, 255);    // labels, units, captions ("dim")
        internal static readonly Color MfdWhite = new Color32(225, 235, 230, 255);    // values read off a signal
        internal static readonly Color MfdAmber = new Color32(255, 176, 32, 255);     // caution
        internal static readonly Color MfdRed = new Color32(255, 48, 40, 255);        // warning
        internal static readonly Color MfdGrey = new Color32(160, 170, 165, 255);     // off
        internal static readonly Color MfdPanel = new Color32(12, 21, 16, 255);       // tile fill
        internal static readonly Color MfdBorder = new Color32(30, 86, 52, 255);      // tile border ("pbord")
        internal static readonly Color MfdFaint = new Color32(52, 104, 72, 255);      // rules and empty segments
        internal static readonly Color MfdBg = new Color32(7, 11, 9, 255);            // glass
        /// <summary>The one ARGUS mark on the MFDs: the source pip and the store pulse (the MFDs use it for nothing else).</summary>
        internal static readonly Color ArgusMark = new Color32(56, 224, 255, 255);

        internal const int CockpitFloor = 10;                 // the MFD fit gate's floor (cockpit-hud record, v11)
    }
}
