using System;
using System.Collections;
using System.Diagnostics;
using System.Reflection;
using UnityEngine;

namespace NukeOps.NX
{
    // The game compiles each method the first time it runs. The first Huntsman ran hundreds of them in its first pictures, a quarter of a second of standing still.
    // This does it while the game loads, a few milliseconds a picture, on the main thread. It runs no code of the plugin and changes nothing else.
    internal sealed class WarmUp : MonoBehaviour
    {
        const double Budget = 4;                            // ms a picture

        IEnumerator Start()
        {
            yield return new WaitForSecondsRealtime(2f);
            Type[] types;
            try { types = typeof(WarmUp).Assembly.GetTypes(); }
            catch (ReflectionTypeLoadException e) { types = Array.FindAll(e.Types, t => t != null); }
            var watch = Stopwatch.StartNew(); double spent = 0; int done = 0, left = 0;
            foreach (var type in types)
            {
                if (type.ContainsGenericParameters || type.IsInterface) continue;
                foreach (var m in type.GetMethods(BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
                {
                    if (m.IsAbstract || m.ContainsGenericParameters || (m.Attributes & MethodAttributes.PinvokeImpl) != 0 || (m.GetMethodImplementationFlags() & (MethodImplAttributes.InternalCall | MethodImplAttributes.Runtime)) != 0) continue;
                    // PrepareMethod does nothing in this runtime; asking for the address compiles
                    try { m.MethodHandle.GetFunctionPointer(); done++; } catch (Exception) { left++; }
                    if (watch.Elapsed.TotalMilliseconds < Budget) continue;
                    spent += watch.Elapsed.TotalMilliseconds; yield return null; watch.Restart();
                }
            }
            spent += watch.Elapsed.TotalMilliseconds;
            Plugin.Log.LogInfo($"Warm-up: {done} methods compiled ahead in {spent:0} ms, {left} left for later");
            Destroy(this);
        }
    }
}
