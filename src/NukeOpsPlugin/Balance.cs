using System;

namespace NukeOps.NX
{
    internal static class Balance
    {
        // Select a real subset, with deterministic tie breaking at millimetre resolution.
        // Even the largest case (20 choose 12) visits only 125970 candidate subsets at registration.
        internal static int Select((int x,int y,int z)[] points,int count)
        {
            if (count<1 || count>points.Length || points.Length>20) throw new ArgumentOutOfRangeException();
            int n=points.Length,tx=0,ty=0,tz=0,chosen=0;
            long best=long.MaxValue;
            foreach (var p in points) {tx+=p.x;ty+=p.y;tz+=p.z;}
            void Search(int start,int left,int mask,int x,int y,int z)
            {
                if (left==0)
                {
                    long dx=x*n-tx*count,dy=y*n-ty*count,dz=z*n-tz*count;
                    long score=16*dx*dx+dy*dy+dz*dz;
                    if (score<best) {best=score;chosen=mask;}
                    return;
                }
                for (int k=start;k<=n-left && best!=0;k++)
                {
                    var p=points[k];
                    Search(k+1,left-1,mask|(1<<k),x+p.x,y+p.y,z+p.z);
                }
            }
            Search(0,count,0,0,0,0);
            return chosen;
        }
    }
}
