using UnityEngine;
using UnityEngine.UI;

namespace NukeOps.NX
{
    // The cockpit screens cost about half a millisecond each time they are drawn, and they were drawn in every picture, also at 280 a second.
    // Now every second, third ... picture once that still is 60 a second or more: a whole number, so the beat stays even. Below 120 pictures a second nothing changes.
    // What the camera would not draw is not checked against the edges of its window either (PacedMask). "Graphics load: Original" draws them every picture as before.
    [DefaultExecutionOrder(-900)]
    internal sealed class ScreenPace : MonoBehaviour
    {
        const float Least = 60f;                            // drawings a second
        internal static bool Drawing { get; private set; } = true;
        Camera cam;
        float mean = 1f / Least;
        int every = 1, since;
        bool held;

        internal static void Attach(Component tacScreen, Camera cam)
        {
            if (tacScreen.GetComponent<ScreenPace>() != null) return;
            tacScreen.gameObject.AddComponent<ScreenPace>().cam = cam;
        }

        void Start()
        {
            int n = 0;
            foreach (var old in GetComponentsInChildren<RectMask2D>(true))
            {
                if (old.GetType() != typeof(RectMask2D)) continue;
                var on = old.gameObject; var padding = old.padding; var softness = old.softness; bool enabled = old.enabled;
                DestroyImmediate(old);
                var mask = on.AddComponent<PacedMask>(); mask.padding = padding; mask.softness = softness; mask.enabled = enabled; n++;
            }
            Plugin.Log.LogInfo($"Cockpit screens: even pace of {Least:0} drawings a second or more, {n} windows");
        }

        void Update()
        {
            if (cam == null || (!held && !cam.enabled)) { Drawing = true; return; }      // somebody else switched it off: not ours to touch
            mean += (Mathf.Min(Time.unscaledDeltaTime, .1f) - mean) * .05f;
            float fits = HuntsmanGraphics.Now == HuntsmanGraphics.Load.Original ? 1f : 1f / (mean * Least);
            if (fits < every) every = Mathf.Max(1, (int)fits);
            else if (fits > every + 1.1f) every++;                                       // a little to spare, or it would change back and forth
            Drawing = ++since >= every;
            if (Drawing) since = 0;
            held = !Drawing;
            if (cam.enabled != Drawing) cam.enabled = Drawing;
        }

        void OnDisable()
        {
            if (held && cam != null) cam.enabled = true;
            held = false;
            Drawing = true;
        }
    }

    internal sealed class PacedMask : RectMask2D
    {
        public override void PerformClipping() { if (ScreenPace.Drawing) base.PerformClipping(); }
    }
}
