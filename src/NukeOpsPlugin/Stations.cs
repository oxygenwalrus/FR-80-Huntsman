using System;
using System.Linq;
using System.Collections.Generic;
using NuclearOption.SavedMission;
using UnityEngine;

namespace NukeOps.NX
{
    internal static partial class HuntsmanOptions
    {
        static void Marker(string text)
        {
            if (markers.Add(text)) new GameObject(text).transform.SetParent(aircraft,false);
        }
        static void Offer(int i,WeaponMount m,string source)
        {
            var set=sets[i];
            int at=set.weaponOptions.FindIndex(o=>o && o.jsonKey==source);
            if (at<0) set.weaponOptions.Add(m);
            else set.weaponOptions.Insert(at,m);
            offered++;
            if (m.jsonKey!=source) Sources[m.jsonKey]=source;
            if (m.jsonKey!=source || (i==1 && !release.ContainsKey(source)))
            {
                if (i<=1) Marker("RELEASE."+m.jsonKey+".d250.v400.l100.r1");
                else if (source=="AAM3_single_internal") Marker("RELEASE."+m.jsonKey+".d550.v400.l100.r1");
                else if (release.TryGetValue(source,out var suffix)) Marker("RELEASE."+m.jsonKey+suffix);
            }
            if (source=="Aryx_HeavyRocket1_x2") Marker("RELEASE."+source+".d0.s1");
            // Match tools/nxs/aft_limit.py. Split mass over the physical store positions.
            double full=0,aft=0;
            var stores=m.prefab.GetComponentsInChildren<Weapon>(true);
            foreach (var hp in set.hardpoints)
            {
                double z=aircraft.InverseTransformPoint(hp.transform.position).z;
                foreach (var w in stores)
                {
                    double pos=z+m.prefab.transform.InverseTransformPoint(w.transform.position).z;
                    double cost=(-1.9651-pos)*m.mass/stores.Length;
                    full+=cost;
                    if (pos<=-1.5326) aft+=cost;
                }
            }
            Marker($"AFTOPT.{i}.{m.jsonKey}.f{Math.Ceiling(full*10)}.a{Math.Ceiling(aft*10)}");
        }

        // ColdFrontLoadout restores the default asynchronously. Safe in either start-up order.
        internal static void Presets(AircraftDefinition def)
        {
            if (sets==null || !def.aircraftParameters || def.unitPrefab.transform!=aircraft) return;
            var config=def.aircraftParameters;
            var list=new List<StandardLoadout>(config.StandardLoadouts??Array.Empty<StandardLoadout>());
            void Add(string name,string wide=null,string front=null,string rear=null,string whole=null,string longBay=null)
            {
                if (list.Any(x=>x!=null && x.Name==name)) return;
                var mounts=Enumerable.Repeat(Loadout.Mount.Empty,sets.Length).ToList();
                string[] keys={wide,longBay,front,rear,whole,null,null,null,"TailHook_Multirole1"};
                for (int i=0;i<keys.Length;i++)
                {
                    if (keys[i]==null) continue;
                    var m=Find(keys[i]);
                    if (!m || !sets[i].weaponOptions.Contains(m)) return;
                    mounts[i]=Loadout.Mount.FromWeaponMountSafe(m);
                }
                list.Add(new StandardLoadout{Name=name,FuelRatio=1f,loadout=new Loadout(mounts)});
            }
            const string sc="HS2_NXP_F_AAM2_single_internal_x6_qty4", ir="AAM3_single_internal",
                arch="HW_archangel_single_internal", four="AAM3_double_internal";
            Add("Light Fighter",ir,sc);
            Add("Standard CAP",four,sc,"HS3_NXP_R_AAM2_single_internal_x6_qty4");
            Add("Interceptor",arch,sc,"HW_stratos_x4_bay");
            Add("Air Dominance","HW_archangel_x2_heater",whole:"HW_stratos_x8_combined",longBay:"AAM2_single_internal");
            Add("Vanilla Multirole",ir,sc,"NXP_R_AGM_heavy_internal_x4");
            Add("Aryx Multirole",ir,"HS2_NXA_F_Aryx_LRIRM1_Triple_Internal_x6_qty4","HS3_NXA_R_Aryx_FastAGM1_Internal_x2_x8_qty4");
            Add("Light Strike",ir,rear:"HS3_NXP_R_bomb_250_glide_internal_x6_qty4",longBay:"AAM4_single_internal");
            Add("SEAD",ir,sc,"HS3_NXA_R_Aryx_Wep_ARM2_single_internal_x5_qty2");
            Add("Maritime Patrol",arch,sc,"HS3_HW_ashm_x3_bay_qty1");
            Add("Deep Strike",arch,whole:"HS4_HW_hypersonic_x3_combined_qty1",longBay:"AAM2_single_internal");
            Add("Clean");
            config.StandardLoadouts=list.ToArray();
        }
    }
}

