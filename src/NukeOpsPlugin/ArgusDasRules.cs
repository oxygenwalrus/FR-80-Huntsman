using System;

namespace NukeOps.NX
{
    // A half-second moving average, sustained load and coarse steps prevent
    // temporary frame spikes from constantly reallocating the render targets.
    internal sealed class ArgusQuality
    {
        const float Wait=3,Trial=8,LongestWait=60;
        float mean,slow,fast,trial,wait=Wait;
        internal float Current { get; private set; }=1;
        internal float Fps => mean>0 ? 1/mean : 0;
        internal float Sample(float dt,float limit,int fps,bool auto)
        {
            Current=Math.Min(Current,limit);
            if (dt>0 && dt<.25f)
                mean=mean<=0 ? dt : mean+(dt-mean)*(1-(float)Math.Exp(-dt/.5));
            if (!auto) { slow=fast=trial=0; wait=Wait; return Current=limit; }
            if (dt<=0 || dt>=.25f) return Current;
            slow=mean*fps>1.12f ? slow+dt : 0;
            // Running at the target counts as recovered: behind a frame cap or vsync it never runs faster.
            fast=mean*fps<1.05f ? fast+dt : 0;
            // Each step up is a trial. One that costs the frame rate doubles the wait before the next; one that holds resets it.
            if (trial>0 && (trial-=dt)<=0) wait=Wait;
            if (slow>=1.5f)
            {
                if (trial>0) { wait=Math.Min(LongestWait,wait*2); trial=0; }
                Current=Math.Max(.5f,Current-.125f); slow=0;
            }
            if (fast>=wait && Current<limit) { Current=Math.Min(limit,Current+.125f); fast=0; trial=Trial; }
            return Current;
        }
    }

    internal static class ArgusDasRules
    {
        static float Smooth(float x)
        {
            x=Math.Max(0,Math.Min(1,x));
            return x*x*(3-2*x);
        }

        // Ambient intensity is the game's own 0.01 to 0.4 night-vision scale.
        internal static float Night(float light) => Smooth((.28f-light)/.22f);
        internal static float Adapt(float previous,float target,float dt)
            => previous<0 ? target : previous+(target-previous)*(1-(float)Math.Exp(-Math.Max(0,dt)/1.6));
        internal static float Final(float distance)
            => distance<0 ? 0 : Smooth((4200-distance)/3200);
        // Cap each camera allocation at the 1440p pixel budget, preserving aspect.
        internal static float Scale(int width,int height,float requested)
        {
            double pixels=(double)width*height;
            if (pixels<=0) return 1;
            return Math.Min(requested,(float)Math.Sqrt(3686400.0/pixels));
        }
        // Round outwards to eighths, keeping a guard band and avoiding
        // per-frame render texture changes during a continuous zoom.
        internal static float Crop(float tangent,float limit)
            => (float)Math.Min(1,Math.Ceiling(8*(limit/Math.Max(.001f,tangent)+.01))/8);
        // Does a full-screen pass see the picture upside down against the viewport (0 at the bottom)? The quad already
        // follows graphicsUVStartsAtTop, so only a target whose projection disagrees with that needs turning.
        internal static bool Upturned(bool projectionFlip,bool uvStartsAtTop) => projectionFlip!=uvStartsAtTop;
        // Half the runway's own width; the old guess when the game gives none.
        internal static float DeckHalfWidth(float width,float length) => width>4 && width<200 ? width*.5f : length<450 ? 18 : 22;
        internal static float Signal(float damage) => 1-Smooth((damage-.18f)/.67f);

        // Lose the periphery before the central view. No periodic full-screen flashing.
        internal static float Coverage(float damage)
            => 1-.76f*Smooth((damage-.42f)/.43f);
        // The see-through cone in degrees: clear to inner, faded out at outer. Damage closes it towards the centre.
        internal static void Cone(float radius,float feather,float damage,out float inner,out float outer)
        {
            float left=Coverage(damage);
            outer=radius*left;
            inner=Math.Max(1,(radius-feather)*left);
        }

        // Surface IDs stored in _Relief.a (exact integers in ARGBHalf).
        internal const int SurfaceSky = 0;
        internal const int SurfaceTerrain = 1;
        internal const int SurfaceWater = 2;
        internal const int SurfaceFriendly = 3;
        internal const int SurfaceEnemyAir = 4;
        internal const int SurfaceEnemySurface = 5;
        internal const int SurfaceNeutral = 6;
        internal const int SurfaceIsolatedEmitter = 7;
        internal const int SurfaceHadesEngaged = 8;
        internal const int SurfaceHadesMasked = 9;
        internal const int SurfaceArgusRecommended = 10;
        internal const int SurfacePlayerLocked = 11;
        internal const int SurfaceMissilePlume = 12;
        internal const int SurfaceCount = 13;

        // Priority order for Huntsman tactical silhouette promotion (highest priority wins).
        // NOMNOM Policy 4: callers must only pass units already known to the local faction or TALOS.
        internal static int PromoteSurface(int baseSurface, bool hadesEngaged, bool hadesMasked,
            bool isolatedEmitter, bool playerLocked, bool argusRecommended, bool threatOnlyMode, bool inbound=false)
        {
            if (hadesEngaged) return SurfaceHadesEngaged;
            if (hadesMasked) return SurfaceHadesMasked;
            if (isolatedEmitter) return SurfaceIsolatedEmitter;
            if (playerLocked) return SurfacePlayerLocked;
            if (argusRecommended) return SurfaceArgusRecommended;
            // A missile coming at this aircraft is a threat whether or not Hades is dealing with it.
            return threatOnlyMode && !inbound ? SurfaceSky : baseSurface;
        }

        // Mode-switch vertical scanline sweep: 0 when inactive, (0..1] during the 0.32 s sweep.
        internal static float Sweep(float elapsed)
            => elapsed <= 0f || elapsed >= .32f ? 0f : elapsed / .32f;
    }
}
