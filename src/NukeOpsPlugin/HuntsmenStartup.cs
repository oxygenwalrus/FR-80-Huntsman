using System;
using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.UI;

namespace NukeOps.NX
{
    // One local visual test per airframe. Never feed test positions into the simulation.
    public sealed class HuntsmenStartup : MonoBehaviour
    {
        Aircraft aircraft;
        Transform canvas;
        CanvasGroup mask;
        HuntsmenBootGraphic instruments;
        readonly List<Joint> joints = new List<Joint>();
        LaserTurret.Rig live, display;
        float start, elapsed;
        BootRun game;                                    // the rare playable start (BootRun.cs), else null
        float Length => game != null ? BootRun.Length : End;
        int depth, poseFrame;
        const float End = 10f;
        const float SweepEnd = 1.6f + 2.6f + 2f;            // the last surface's sweep is over (Before: start 1.6 s + spread 2.6 s + 2 s each)
        readonly List<ControlSurface> held = new List<ControlSurface>();

        // While the checks move the surfaces the pilot's stick and pedals do not (director 2026-12-14). Only the surfaces are locked, with the game's own lock:
        // engines, brakes and nose-wheel steering read the inputs themselves and keep working. A surface the game had locked already is left alone.
        // The lock starts on the first frame after spawn, not when the sweep is bound, so no stick input gets through at all.
        // Airbrakes (director 2026-12-15): the sweep starts with the airbrakes fully open and they stay open until the sweep ends, whatever the throttle. The locked split
        // elevons open by themselves (a locked surface reads throttle 0); the game's Airbrake panels read the real throttle (open only at exactly 0, 0.8/s from closed at
        // spawn), so their open amount is set to 1 here every frame after their own Update. On release they follow the throttle again.
        readonly List<Airbrake> brakes = new List<Airbrake>();
        static readonly System.Reflection.FieldInfo brakeOpen = AccessTools.Field(typeof(Airbrake), "openAmount"),
            brakeTransforms = AccessTools.Field(typeof(Airbrake), "transforms"), brakeBase = AccessTools.Field(typeof(Airbrake), "baseAngles"),
            brakeMax = AccessTools.Field(typeof(Airbrake), "maxAngle");
        bool holding;

        // Physics can reparent intact surfaces away from the aircraft transform.
        IEnumerable<T> Attached<T>() where T : Component
        {
            var seen = new HashSet<T>();
            foreach (var c in aircraft.GetComponentsInChildren<T>(true))
                if (seen.Add(c) && c.GetComponentInParent<UnitPart>()?.IsDetached() != true) yield return c;
            if (aircraft.partLookup == null) yield break;
            foreach (var part in aircraft.partLookup)
            {
                if (part == null || part.IsDetached()) continue;
                foreach (var c in part.GetComponentsInChildren<T>(true))
                    if (seen.Add(c) && c.GetComponentInParent<UnitPart>()?.IsDetached() != true) yield return c;
            }
        }

        IEnumerable<ControlSurface> Surfaces()
        {
            var seen = new HashSet<ControlSurface>();
            if (Traverse.Create(aircraft).Field("controlSurfaces").GetValue() is IList<ControlSurface> registered)
                foreach (var cs in registered)
                    if (cs != null && seen.Add(cs) && cs.GetComponentInParent<UnitPart>()?.IsDetached() != true)
                        yield return cs;
            foreach (var cs in Attached<ControlSurface>())
                if (seen.Add(cs)) yield return cs;
        }

        void Hold()
        {
            holding = true;
            foreach (var cs in Surfaces())
            {
                if (Traverse.Create(cs).Field("locked").GetValue<bool>()) continue;
                cs.SetLocked(true);
                held.Add(cs);
            }
            brakes.AddRange(Attached<Airbrake>());
        }

        void OpenBrakes()
        {
            foreach (var b in brakes)
            {
                if (b == null || !(brakeBase.GetValue(b) is IList<Vector3> rest) || !(brakeTransforms.GetValue(b) is Transform[] tr)) continue;   // Start has not run yet
                brakeOpen.SetValue(b, 1f);
                float max = (float)brakeMax.GetValue(b);
                for (int i = 0; i < tr.Length && i < rest.Count; i++)
                    if (tr[i] != null) { tr[i].localEulerAngles = rest[i]; tr[i].Rotate(new Vector3(max, 0f, 0f), Space.Self); }   // the game's own pose at openAmount 1
            }
        }

        void Release()
        {
            holding = false;
            foreach (var cs in held) if (cs != null) cs.SetLocked(false);
            held.Clear();
            brakes.Clear();
        }

        internal static void Attach(Transform root, Aircraft ac)
        {
            if (ac == null || ac.GetComponent<HuntsmenStartup>() != null) return;
            var boot = ac.gameObject.AddComponent<HuntsmenStartup>();
            boot.aircraft = ac;
            boot.canvas = root;
            boot.start = Time.time;
        }

        static T Add<T>(Transform parent, string name, float x, float y, float w, float h) where T : Graphic
        {
            var go = new GameObject(name, typeof(RectTransform));
            go.layer = parent.gameObject.layer;
            var r = (RectTransform)go.transform;
            r.SetParent(parent, false);
            r.anchorMin = r.anchorMax = r.pivot = Vector2.up;
            r.anchoredPosition = new Vector2(x, -y);
            r.sizeDelta = new Vector2(w, h);
            var g = go.AddComponent<T>();
            g.raycastTarget = false;
            return g;
        }

        void Build()
        {
            Font font = null;
            foreach (var t in canvas.GetComponentsInChildren<Text>(true))
                if (t.font != null) { font = t.font; break; }
            if (font == null) throw new InvalidOperationException("Missing cockpit font");
            var bg = Add<Image>(canvas, "Startup", 0, 0, 1024, 512);
            bg.color = new Color32(7, 11, 9, 255);
            mask = bg.gameObject.AddComponent<CanvasGroup>();
            mask.blocksRaycasts = false;
            instruments = Add<HuntsmenBootGraphic>(bg.transform, "Flight systems", 0, 0, 1024, 512);
            instruments.Init(font);
            var random = new System.Random();
            if (random.Next(BootRun.OneIn) == 0 || (Plugin.RunEveryStart != null && Plugin.RunEveryStart.Value))
                instruments.Run = game = new BootRun(random);
        }

        sealed class Joint
        {
            public Transform pivot;
            public UnitPart owner;
            public Quaternion rest, saved;
            public float angle, delay;
            public bool single;
        }

        void Bind()
        {
            var seen = new HashSet<Transform>();
            void Track(Transform pivot, float angle, bool single, Quaternion? rest = null)
            {
                if (pivot == null || angle == 0 || !seen.Add(pivot)) return;
                joints.Add(new Joint { pivot = pivot, owner = pivot.GetComponentInParent<UnitPart>(), rest = rest ?? pivot.localRotation,
                    single = single, angle = angle, delay = transform.InverseTransformPoint(pivot.position).x });
            }
            foreach (var cs in Surfaces())
            {
                var fields = Traverse.Create(cs);
                float Range(string key) => Mathf.Abs(fields.Field(key).GetValue<float>());
                var mesh = fields.Field("visibleMesh").GetValue<GameObject>();
                if (mesh != null)
                {
                    bool flap = fields.Field("flap").GetValue<bool>();
                    float travel = Range("pitchRange") + Range("rollRange") + Range("yawRange");
                    Track(mesh.transform, flap ? -Range("pitchRange") : travel, flap);
                }
                float split = Range("maxSplit");
                var upper = fields.Field("splitUpper").GetValue<Transform>();
                if (upper == null || split <= 0) continue;
                var closed = upper.localRotation * Quaternion.AngleAxis(-Range("splitAmount"), Vector3.right);
                Track(upper, split, true, closed);
                Track(fields.Field("splitLower").GetValue<Transform>(), -split, true, closed);
            }
            var schedule = aircraft.GetComponent<SlatSchedule>();
            if (schedule != null && Traverse.Create(schedule).Field("slats").GetValue() is Array slats)
                foreach (var entry in slats)
                {
                    var s = Traverse.Create(entry);
                    Track(s.Field("hinge").GetValue<Transform>(), SlatSchedule.MaxSlatDeg, true, s.Field("rest").GetValue<Quaternion>());
                }
            foreach (var t in Attached<Transform>())
                if (t.name.StartsWith("LEV_AoA_", StringComparison.Ordinal)) Track(t, LevconSchedule.MaxDeg, true);
            joints.Sort((a,b) => a.delay.CompareTo(b.delay));
            if (joints.Count > 0)
            {
                float left = joints[0].delay, right = joints[joints.Count-1].delay;
                foreach (var j in joints) j.delay = 2.6f * Mathf.InverseLerp(left, right, j.delay);
            }
            live = LaserTurret.RigOf(aircraft);
            if (live?.pod != null)
                display = new LaserTurret.Rig { root = live.root, roll = live.roll, yaw = live.yaw, pitch = live.pitch,
                    restRoll = live.restRoll, restYaw = live.restYaw, restPitch = live.restPitch,
                    shutter = live.shutter, shutterCfg = live.shutterCfg, restShutterPos = live.restShutterPos,
                    pod = live.pod, pitchDeg = live.pod.stowPitch, struts = live.struts };
            Plugin.Log.LogInfo($"Huntsman startup: {joints.Count} pivots, {held.Count} held, {brakes.Count} brakes");
            RenderPipelineManager.beginCameraRendering += Before;
            RenderPipelineManager.endCameraRendering += After;
        }

        void LateUpdate()
        {
            try
            {
                elapsed = Time.time - start;
                if (canvas == null || aircraft == null || (locked && elapsed >= Length)) { enabled = false; return; }
                if (!aircraft.IsLanded())
                {
                    // Wheel contact can arrive after the cockpit, especially on a cold spawn.
                    if (grounded || elapsed > 3f || (aircraft.rb != null && aircraft.rb.velocity.sqrMagnitude > 100f))
                        enabled = false;
                    return;
                }
                grounded = true;
                if (mask == null) Build();
                if (!locked)
                {
                    // Keep the panel dark without holding surfaces while parked.
                    mask.transform.SetAsLastSibling();
                    instruments.gameObject.SetActive(false);
                    if (aircraft.GetInputs().throttle <= 0f) return;
                    start = Time.time;
                    elapsed = 0f;
                    instruments.gameObject.SetActive(true);
                    Hold();
                    locked = true;
                }
                if (!bound && elapsed >= .5f) { Bind(); bound = true; }
                if (holding && elapsed >= SweepEnd) Release();
                if (holding) OpenBrakes();
                mask.transform.SetAsLastSibling();
                mask.alpha = Mathf.Clamp01((Length - elapsed) / .45f);
                if (game != null)
                {
                    // The game never stays over the screens of an aircraft that is moving off.
                    if (aircraft.rb != null && aircraft.rb.velocity.sqrMagnitude > 225f) { enabled = false; return; }
                    var stick = aircraft.GetInputs();
                    game.Step(elapsed, Time.deltaTime, stick.roll, stick.pitch);
                }
                instruments.Tick(elapsed);
            }
            catch (Exception e) { Fail(e); }
        }

        bool posed, bound, locked, grounded, reportedSweep;
        int captured;
        void Before(ScriptableRenderContext context, Camera camera)
        {
            // A skipped camera-end callback must not block every subsequent frame.
            if (depth > 0 && poseFrame != Time.frameCount) Restore();
            if (depth++ != 0) return;
            poseFrame = Time.frameCount;
            try
            {
                foreach (var j in joints)
                {
                    captured++;
                    if (j.pivot == null) continue;
                    j.saved = j.pivot.localRotation;
                    float u = (elapsed - 1.6f - j.delay) / 2f;
                    if (u <= 0 || u >= 1) continue;
                    if (j.owner != null ? j.owner.IsDetached() : !j.pivot.IsChildOf(transform)) continue;
                    // Slats and split brakes may already be fully open at idle.
                    float wave = j.single ? Mathf.SmoothStep(0, 1, (u - .2f) / .5f) : Mathf.Sin(2 * Mathf.PI * u);
                    var target = j.rest * Quaternion.AngleAxis(wave * j.angle, Vector3.right);
                    j.pivot.localRotation = Quaternion.Slerp(j.saved, target, Mathf.Min(u, 1-u) * 6);
                    if (!reportedSweep && Quaternion.Angle(j.saved, j.pivot.localRotation) > 2f)
                    {
                        reportedSweep = true;
                        Plugin.Log.LogInfo($"Huntsman startup sweep: {j.pivot.name} moved on {camera.name}");
                    }
                }
                float phase = 1.4f - Mathf.Abs(elapsed - 7.6f);
                if (phase <= 0 || display == null || live.rollDeg > 0 || live.shutterFrac > 0 ||
                    display.roll == null || display.pitch == null || display.yaw == null || live.roll != display.roll) return;
                float opening = display.shutter != null ? .32f : 0f;
                display.shutterFrac = opening > 0 ? Mathf.SmoothStep(0, 1, phase / opening) : 1;
                display.rollDeg = Mathf.SmoothStep(0, display.pod.Travel, (phase - opening) / (1.24f - opening));
                posed = true;
                LaserTurret.Pose(display);
            }
            catch (Exception e) { Fail(e); }
        }

        void After(ScriptableRenderContext context, Camera camera)
        {
            if (depth > 0 && --depth == 0) Restore();
        }

        void Restore()
        {
            depth = 0;
            for (int i = 0; i < captured; ++i)
                if (joints[i].pivot != null) joints[i].pivot.localRotation = joints[i].saved;
            captured = 0;
            if (posed)
            {
                posed = false;
                if (live.roll != null && live.yaw != null && live.pitch != null) LaserTurret.Pose(live);
            }
        }

        void Fail(Exception e)
        {
            enabled = false;
            Plugin.Log.LogWarning("Huntsman startup skipped: " + e);
        }

        void OnDisable()
        {
            Release();
            RenderPipelineManager.beginCameraRendering -= Before;
            RenderPipelineManager.endCameraRendering -= After;
            if (mask != null) Destroy(mask.gameObject);
            if (depth > 0) Restore();
            bound = locked = false;
            joints.Clear();
            instruments = null;
            live = display = null;
            game = null;
        }
    }
}
