using System;
using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;

namespace NukeOps.NX
{
    // The director's Huntsman pictures (Splash/, embedded as Huntsmen.Splash.*) join the game's random loading-screen pictures; none of the
    // game's own is replaced. Huntsman DLL only (Directory.Build.targets).
    internal static class LoadingPictures
    {
        const string Prefix = "Huntsmen.Splash.";
        static Sprite[] ours;

        internal static void Apply(Harmony harmony)
        {
            harmony.Patch(AccessTools.Method(typeof(LoadingScreen), nameof(LoadingScreen.ShowLoadingScreen)),
                prefix: new HarmonyMethod(typeof(LoadingPictures), nameof(Add)));
        }

        // Before the game picks a picture: put ours in its list, once per loading screen. Never throws, so a bad picture cannot stop a load.
        static void Add(ref Sprite[] ___images)
        {
            if (GameManager.IsHeadless || ___images == null) return;
            try
            {
                if (ours == null) ours = Load();
                if (ours.Length == 0 || Array.IndexOf(___images, ours[0]) >= 0) return;
                var all = new List<Sprite>(___images);
                all.AddRange(ours);
                ___images = all.ToArray();
            }
            catch (Exception e)
            {
                ours = new Sprite[0];
                Plugin.Log.LogWarning("Loading pictures off: " + e.Message);
            }
        }

        static Sprite[] Load()
        {
            var assembly = typeof(LoadingPictures).Assembly;
            var list = new List<Sprite>();
            foreach (var name in assembly.GetManifestResourceNames())
            {
                if (!name.StartsWith(Prefix, StringComparison.Ordinal)) continue;
                byte[] bytes;
                using (var stream = assembly.GetManifestResourceStream(name))
                using (var memory = new System.IO.MemoryStream())
                {
                    stream.CopyTo(memory);
                    bytes = memory.ToArray();
                }
                // 1 MB instead of 8 each on the graphics card, with slightly blocky gradients: only when asked for.
                var texture = new Texture2D(2, 2, HuntsmanGraphics.Light ? TextureFormat.DXT1 : TextureFormat.RGB24, false) { wrapMode = TextureWrapMode.Clamp, hideFlags = HideFlags.DontUnloadUnusedAsset };
                if (!ImageConversion.LoadImage(texture, bytes, true)) { Plugin.Log.LogWarning("Loading picture unreadable: " + name); continue; }
                var sprite = Sprite.Create(texture, new Rect(0, 0, texture.width, texture.height), new Vector2(0.5f, 0.5f));
                sprite.hideFlags = HideFlags.DontUnloadUnusedAsset;
                list.Add(sprite);
            }
            Plugin.Log.LogInfo($"Loading pictures: {list.Count} added to the game's");
            return list.ToArray();
        }
    }
}
