using UnityEngine;
using UnityEngine.UI;

namespace NukeOps.NX
{
    // Visor text sits directly over scenery, in the game's HUD font with a soft shadow.
    // Cockpit labels sit on the dark MFD glass in the MFD's bold Barlow and never shrink below the MFD floor.
    internal static class ArgusTypography
    {
        internal static void Apply(Text label, Font font, int size, TextAnchor alignment,
            bool cockpit, int minSize = 0)
        {
            if (cockpit)
            {
                size = Mathf.Max(size, ArgusStyle.CockpitFloor);
                if (minSize > 0) minSize = Mathf.Max(minSize, ArgusStyle.CockpitFloor);
            }
            label.font = font;
            label.fontSize = size;
            label.fontStyle = cockpit ? FontStyle.Bold : FontStyle.Normal;
            label.alignment = alignment;
            label.raycastTarget = false;
            label.supportRichText = false;
            label.horizontalOverflow = HorizontalWrapMode.Overflow;
            label.verticalOverflow = VerticalWrapMode.Overflow;
            if (minSize > 0 && minSize < size)
            {
                label.horizontalOverflow = HorizontalWrapMode.Wrap;
                label.resizeTextForBestFit = true;
                label.resizeTextMinSize = minSize;
                label.resizeTextMaxSize = size;
            }
            if (cockpit) return;
            var shadow = label.gameObject.GetComponent<Shadow>();
            if (shadow == null) shadow = label.gameObject.AddComponent<Shadow>();
            shadow.effectColor = new Color32(1, 12, 10, 218);
            shadow.effectDistance = new Vector2(1, -1);
        }
    }
}
