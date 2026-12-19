using UnityEngine;
namespace NukeOps.NX
{
    // Anchor-relative metres, inertial velocities. Recentring the world never moves the cable.
    internal sealed class EchoCable
    {
        internal readonly Vector3[] nodes;
        readonly Vector3[] shape, rate, projected;
        readonly int tip;
        Vector3 end, lastWind;
        internal Vector3 TipVelocity {get; private set;}
        internal float Paid {get; private set;}
        internal EchoCable(int segments, Vector3 outDir, Vector3 wind, float launch)
        {
            tip=Mathf.Clamp(segments,12,32);
            nodes=new Vector3[tip+1];shape=new Vector3[tip+1];
            rate=new Vector3[tip+1];projected=new Vector3[tip+1];
            Paid=.32f;end=outDir*Paid;lastWind=wind;
            TipVelocity=wind+outDir*launch;
            for(int i=1;i<=tip;i++) nodes[i]=end*(i/(float)tip);
        }
        internal void Advance(float dt,Vector3 wind,Vector3 gravity,float length,float payout)
        {
            if(dt<=0)return;
            int steps=Mathf.Clamp(Mathf.CeilToInt(dt*120f),1,16);
            float h=dt/steps;
            var accel=(wind-lastWind)/dt;
            for(int k=0;k<steps;k++){
                lastWind+=accel*h;
                var v=TipVelocity+gravity*h;
                // Implicit quadratic drag. The reel pulls only once the line is taut.
                v/=1f+.0048f*v.magnitude*h;
                var delta=v-lastWind;
                var free=end+delta*h;
                float dist=free.magnitude;
                float left=Mathf.Max(0,length-Paid);
                float brake=Mathf.Min(payout,Mathf.Sqrt(330f*left));
                float step=Mathf.Min(brake*h,left);
                Paid+=Mathf.Min(step,Mathf.Max(0,dist+.015f-Paid));
                // A distributed load consumes a small amount of paid line in curvature.
                var axis=free.normalized;
                var load=gravity-accel*.45f;
                load-=axis*Vector3.Dot(load,axis);
                float tension=1f+.00012f*lastWind.sqrMagnitude;
                float bow=Mathf.Min(.085f*Paid,load.magnitude*.004f*Paid/tension);
                float radius=Paid-2.67f*bow*bow/Paid;
                if(dist>radius){
                    free=axis*radius;
                    float radial=Vector3.Dot(delta,axis);
                    delta-=axis*Mathf.Max(0,radial-step/h);
                }
                end=free;
                TipVelocity=lastWind+delta;
                // First transverse modes of a damped string. The distributed load can
                // swing away from the aircraft's turn even before the tow body catches up.
                var target=load.normalized*bow;
                var normal=gravity.normalized;
                float slack=Mathf.Max(0,Paid-end.magnitude);
                var droop=normal*Mathf.Min(.23f*Paid,Mathf.Sqrt(.375f*Paid*slack));
                for(int i=1;i<tip;i++){
                    float t=i/(float)tip;
                    var desired=(target+droop*(1f-1f/tension))*(4*t*(1-t));
                    float freq=4f+Mathf.Min(7f,tension*.7f);
                    rate[i]+=(desired-shape[i])*(freq*freq*h);
                    rate[i]/=1f+1.65f*freq*h;
                    shape[i]+=rate[i]*h;
                }
            }
            lastWind=wind;
            // Solve an arc-length budget for the complete polyline, then space nodes
            // uniformly along it. The nose and fairlead remain pinned at all times.
            if(Arc(1)>Paid){
                float lo=0,hi=1;
                for(int i=0;i<12;i++){
                    float mid=(lo+hi)*.5f;
                    if(Arc(mid)>Paid)hi=mid;else lo=mid;
                }
                Arc(lo);
            }
            float total=0;
            for(int i=1;i<=tip;i++)total+=(projected[i]-projected[i-1]).magnitude;
            int j=1;float travelled=0;
            for(int i=1;i<tip;i++){
                float at=total*i/tip;
                while(j<tip){
                    float segment=(projected[j]-projected[j-1]).magnitude;
                    if(travelled+segment>=at)break;
                    travelled+=segment;j++;
                }
                var leg=projected[j]-projected[j-1];
                nodes[i]=projected[j-1]+leg.normalized*(at-travelled);
            }
            nodes[tip]=end;
        }
        float Arc(float weight){
            float sum=0;
            for(int i=1;i<=tip;i++){
                projected[i]=end*(i/(float)tip)+shape[i]*weight;
                sum+=(projected[i]-projected[i-1]).magnitude;
            }
            return sum;
        }
    }
}
