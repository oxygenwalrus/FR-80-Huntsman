using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using UnityEngine;
using UnityEngine.UI;

namespace NukeOps.NX
{
    internal sealed class FieldFootprint : MaskableGraphic
    {
        readonly List<Vector2> points = new List<Vector2>();
        internal void Draw(List<Vector2> hull, Vector2 p, float heading, float scale, Color ink, float radius)
        {
            points.Clear();
            foreach (var vertex in hull) points.Add(vertex / scale);
            rectTransform.sizeDelta = Vector2.one * (2 * radius);
            rectTransform.anchoredPosition = new Vector2(p.x, -p.y);
            rectTransform.localRotation = Quaternion.Euler(0, 0, heading);
            ink.a = .32f;
            color = ink;
            SetVerticesDirty();
        }

        protected override void OnPopulateMesh(VertexHelper vh)
        {
            vh.Clear();
            foreach (var v in points) vh.AddVert(v, color, Vector2.zero);
            for (int i = 2; i < points.Count; ++i) vh.AddTriangle(0, i, i - 1);
        }
    }

    public sealed partial class HuntsmenRadarMap
    {
        // Map texture detail is independent of the lower-frequency elevation grid.
        const int Cells = 512, Side = Cells + 1, ReliefSize = Cells * 3;
        Task<Color32[]> tint;
        Task<Color32[][]> relief;
        RawImage slopes, contours;
        float[] elevations;
        Vector2 extent;
        int cursor, hits;
        bool near, failed;

        static int TerrainResolution(Texture source, int requested)
        {
            // Upgrade legacy 512px bundles too. Respect GPU and source limits.
            int cap = SystemInfo.graphicsMemorySize > 0 && SystemInfo.graphicsMemorySize < 4096 ? 2048 : 4096;
            int size = requested == 512 ? cap : Math.Min(requested, cap);
            return Math.Min(Math.Min(source.width, source.height), Math.Min(SystemInfo.maxTextureSize, size));
        }

        void ClearDetail()
        {
            tint = null;
            relief = null;
            elevations = null;
            cursor = hits = 0;
            failed = false;
            foreach (var layer in new[] { slopes, contours })
                if (layer != null)
                {
                    Destroy(layer.texture);
                    Destroy(layer.gameObject);
                }
            slopes = contours = null;
        }

        void QueueTint(Color32[] pixels, int n, Color sea, Color land, float low, float span, float gamma, float fade)
        {
            var palette = new Color32[256];
            for (int j = 0; j < palette.Length; j++)
                palette[j] = Color.Lerp(sea, land, Mathf.Pow(Mathf.Clamp01((j / 255f - low) / span), gamma));
            var alpha = new byte[n];
            for (int i = 0; i < n; ++i)
                alpha[i] = fade <= 0 ? (byte)255 : (byte)(255 * Mathf.SmoothStep(0, 1, (Math.Min(i, n-1-i) + .5f) / (n * fade)));
            tint = Task.Run(() =>
            {
                for (int y = 0, i = 0; y < n; ++y)
                    for (int x = 0; x < n; ++x, ++i)
                    {
                        var p = pixels[i];
                        int lum = ((77*p.r + 150*p.g + 29*p.b)*p.a + 32640) / 65280;
                        var c = palette[lum];
                        c.a = Math.Min(alpha[x], alpha[y]);
                        pixels[i] = c;
                    }
                return pixels;
            });
        }

        void DetailRange(Vector2 metres, float range)
        {
            if (failed || procTex == null) return;
            near = wideZoomKeysOk && range <= F("units.zoom_ref_m") / 2;
            if (slopes != null) slopes.enabled = true;
            if (contours != null) contours.enabled = near;
            if (elevations != null || cursor != 0) return;
            extent = metres;
            elevations = new float[Side * Side];
        }

        // Sample static surfaces once per map. Recalculate the local origin each frame
        // because the game can shift it during collection. Never probe units or ships.
        void PumpDetail()
        {
            if (failed) return;
            try
            {
                if (tint != null && tint.IsCompleted)
                {
                    procTex.SetPixels32(tint.Result);
                    tint = null;
                    procTex.filterMode = FilterMode.Trilinear;
                    procTex.Apply(true, true);
                    procSprite = Sprite.Create(procTex, new Rect(0, 0, procTex.width, procTex.height),
                        Vector2.one * .5f, 100, 0, SpriteMeshType.FullRect);
                    map.sprite = procSprite;
                    map.color = new Color(1, 1, 1, F("map.alpha"));
                    terrain = terrain.Replace("queued", "processed");
                    logDirty = true;
                }
                if (elevations != null)
                {
                    var origin = ac.transform.position - ac.GlobalPosition().AsVector3();
                    var start = System.Diagnostics.Stopwatch.GetTimestamp();
                    int stop = Math.Min(cursor + 384, elevations.Length);
                    while (cursor < stop)
                    {
                        var top = origin + new Vector3((cursor % Side / (float)Cells - .5f) * extent.x,
                            10000, (cursor / Side / (float)Cells - .5f) * extent.y);
                        if (Physics.Raycast(top, Vector3.down, out var hit, 11000, PhysicsLayers.StaticsMask, QueryTriggerInteraction.Ignore))
                        {
                            elevations[cursor] = Math.Max(0, hit.point.y - origin.y);
                            ++hits;
                        }
                        ++cursor;
                        if ((cursor & 15) == 0 && System.Diagnostics.Stopwatch.GetTimestamp() - start >
                            System.Diagnostics.Stopwatch.Frequency / 2000) break;
                    }
                    if (cursor == elevations.Length)
                    {
                        var grid = elevations;
                        elevations = null;
                        var size = extent;
                        float fade = F("map.edge_fade_frac");
                        if (hits > 0) relief = Task.Run(() => BakeRelief(grid, size.x / Cells, size.y / Cells, fade));
                        else Plugin.Log.LogWarning("Huntsmen map: no static heights, keeping base terrain");
                    }
                }
                if (relief != null && relief.IsCompleted)
                {
                    slopes = Layer("Hillshade", relief.Result[0]);
                    contours = Layer("Contours", relief.Result[1]);
                    contours.enabled = near;
                    relief = null;
                    Plugin.Log.LogInfo($"Huntsmen map: relief ready, {hits}/{cursor} surface hits");
                }
            }
            catch (Exception ex)
            {
                failed = true;
                tint = null;
                relief = null;
                elevations = null;
                Plugin.Log.LogWarning("Huntsmen map: keeping available layers. " + ex.Message);
            }
        }

        RawImage Layer(string id, Color32[] pixels)
        {
            var obj = new GameObject(id, typeof(RectTransform), typeof(CanvasRenderer), typeof(RawImage));
            obj.layer = map.gameObject.layer;
            var im = obj.GetComponent<RawImage>();
            im.raycastTarget = false;
            var r = im.rectTransform;
            r.SetParent(map.transform, false);
            r.anchorMin = Vector2.zero;
            r.anchorMax = Vector2.one;
            r.offsetMin = r.offsetMax = Vector2.zero;
            var tex = new Texture2D(ReliefSize, ReliefSize, TextureFormat.RGBA32, true)
                { wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Trilinear };
            tex.SetPixels32(pixels);
            tex.Apply(true, true);
            im.texture = tex;
            return im;
        }

        // Bilinear heights and analytic slopes, lit from geographic NW.
        // The extra close-range overlay traces 250 m intervals above sea level.
        static Color32[][] BakeRelief(float[] grid, float dx, float dz, float fade)
        {
            var shade = new Color32[ReliefSize * ReliefSize];
            var lines = new Color32[shade.Length];
            for (int y = 0, i = 0; y < ReliefSize; y++)
                for (int x = 0; x < ReliefSize; x++, i++)
                {
                    float u = (x + .5f) / 3, v = (y + .5f) / 3;
                    int k = (int)v * Side + (int)u;
                    u -= (int)u;
                    v -= (int)v;
                    float a = grid[k], b = grid[k+1], c = grid[k+Side], d = grid[k+Side+1];
                    float east = ((b-a)*(1-v) + (d-c)*v) / dx;
                    float north = ((c-a)*(1-u) + (d-b)*u) / dz;
                    float h = (a*(1-u) + b*u)*(1-v) + (c*(1-u) + d*u)*v;
                    float edge = Math.Min(Math.Min(x, ReliefSize-1-x), Math.Min(y, ReliefSize-1-y));
                    float weight = fade <= 0 ? 1 : Math.Min(1, edge / (fade * ReliefSize));
                    float light = (east - north)*1.4f + Math.Min(.12f, h / 12000);
                    shade[i] = light > 0
                        ? new Color32(136, 224, 168, (byte)(weight * Math.Min(82, light*180)))
                        : new Color32(1, 12, 9, (byte)(weight * Math.Min(155, -light*320)));
                    float delta = Math.Abs(h - 250 * (float)Math.Round(h/250));
                    float width = Math.Min(48, (Math.Abs(east)*dx + Math.Abs(north)*dz)*.18f);
                    if (h > 125 && delta < width)
                        lines[i] = new Color32(180, 243, 187, (byte)(weight * 90 * (1 - delta / width)));
                }
            return new[] { shade, lines };
        }
    }
}
