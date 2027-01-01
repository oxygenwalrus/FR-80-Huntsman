using System;
using System.Collections.Generic;
using System.Linq;
using NuclearOption.SavedMission;
using UnityEngine;
using Object = UnityEngine.Object;

namespace NukeOps.NX
{
    internal static partial class HuntsmanOptions
    {
        static HardpointSet[] sets;
        static Transform aircraft, holder;
        static readonly Dictionary<string,string> release = new Dictionary<string,string>();
        internal static readonly Dictionary<string,string> Sources = new Dictionary<string,string>();
        static int offered;
        static readonly HashSet<string> markers = new HashSet<string>();
        static WeaponMount Find(string key) => Encyclopedia.WeaponLookup.TryGetValue(key,out var m) ? m : null;

        internal static void Install(AircraftDefinition def)
        {
            if (def.jsonKey!="NukeOps_Huntsmen" || aircraft==def.unitPrefab.transform) return;
            aircraft=def.unitPrefab.transform;
            sets=aircraft.GetComponentInChildren<WeaponManager>(true).hardpointSets;
            if (sets.Length<9 || sets[2].name!="Forward Bays" || sets[3].name!="Rear Bays")
                throw new InvalidOperationException("Unexpected Huntsman station layout");
            var root=new GameObject("Huntsman loadout templates");
            root.SetActive(false);
            Object.DontDestroyOnLoad(root);
            holder=root.transform;
            foreach (Transform t in aircraft)
            {
                if (t.name.StartsWith("RELEASE.",StringComparison.Ordinal))
                {
                    var parts=t.name.Split('.');
                    release[parts[1]]=t.name.Substring(8+parts[1].Length);
                }
            }
            for (int i=2;i<=3;i++)
            {
                string p=i==2?"NXP_F_":"NXP_R_", a=i==2?"NXA_F_":"NXA_R_";
                Cut(i,p+"AAM2_single_internal_x6",4);
                Cut(i,p+"AAM4_single_internal_x6",4);
                Replace(i,p+"AAM1_single_internal_x5",4);
                foreach (int count in new[]{2,4,6}) Make(i,"AAM3_single_internal",count,true);
                Replace(i,a+"Aryx_SRIRM1_Single_Internal_x7",2,4,6);
                Cut(i,a+"Aryx_LRIRM1_Triple_Internal_x6",2,4);
                Cut(i,"HW_archangel_x6_bay",2,4);
                Cut(i,"HW_stratos_x4_bay",2);
                Cut(i,p+"AGM_heavy_internal_x4",2);
                Cut(i,p+"bomb_glide1_double_inernal_x10",4,6);
                Cut(i,p+"bomb_125_internalx2_line_x12",4,8);
                Cut(i,p+"bomb_250_internal_x6",2,4);
                Cut(i,p+"bomb_250_glide_internal_x6",2,4);
                Cut(i,p+"bomb_500_internal_x4",1,2);
                if (i==3)
                {
                    Cut(i,p+"bomb_500_glide_internalx1_x4",1,2);
                    Cut(i,p+"AShM3_internalx2_x3",1,2);
                }
                Cut(i,a+"Aryx_FastAGM1_Internal_x2_x8",2,4);
                if (i==2) Cut(i,a+"Aryx_SmallCruiseMissile1_Double_Internal_x7",2,4);
                else Cut(i,a+"Aryx_SmallCruiseMissile1_Double_Internal_x10",2,4,6);
                Replace(i,a+"Aryx_Wep_ARM2_single_internal_x5",2,4);
                Cut(i,a+"Aryx_ClusterBomb1_Single_Internal_x4",2);
                Cut(i,a+"aryx_glidebomb400_single_internal_x3",2);
                Cut(i,"HW_maul_x3_bay",1,2);
                Cut(i,"HW_maul_250_x6_bay",2,4);
                Cut(i,"HW_ashm_x3_bay",1,2);
            }
            Cut(4,"NXP_W_AGM_heavy_internal_x12",8);
            Cut(4,"NXP_W_bomb_500_internal_x9",6);
            Cut(4,"NXP_W_bomb_500_glide_internalx1_x8",4,6);
            Cut(4,"NXP_W_AShM3_internalx2_x6",2,4);
            Cut(4,"NXP_W_bomb_penetrator1_internalx2_x4",1,2);
            Cut(4,"NXP_W_ARM1_internalx2_x3",1,2);
            Cut(4,"NXA_W_Aryx_FastAShM1_double_internal_x2",1);
            Cut(4,"NXA_W_Aryx_SmallCruiseMissile1_Double_Internal_x20",12);
            Cut(4,"NXA_W_Aryx_ClusterBomb1_Single_Internal_x12",8);
            Cut(4,"HW_maul_p_x3_combined",1,2);
            Cut(4,"HW_hypersonic_x3_combined",1,2);
            Cut(4,"HW_hypersonic_mirv_x3_combined",1,2);
            for (int i=5;i<=6;i++)
            {
                Remove(i,"Aryx_HeavyRocket1_x4");
                Native(i,"Aryx_HeavyRocket1_x2 AAM1_single AAM3_single AAM3_double AGM_heavy_single bomb_glide1_single bomb_glide1_double bomb_250_single bomb_250_glide_single bomb_500_single Aryx_SRIRM1_Single Aryx_FastAGM1_x1 Aryx_FastAGM1_x2 Aryx_SmallCruiseMissile1_Single Aryx_SmallCruiseMissile1_Double");
                Cut(i,"bomb_250_triple",2);
                Cut(i,"HW_archangel_double",1);
                Cut(i,"HW_maul_250_double",1);
            }
            Native(5,"AAM2_single AAM4_single Aryx_LRIRM1_Single Aryx_LRIRM1_Double Aryx_Wep_ARM2_single aryx_glidebomb400_single");
            Cut(5,"HW_stratos_double",1);
            Native(1,"AAM1_single_internal AAM3_single_internal");
            Make(1,"Aryx_LRIRM1_Triple_Internal",1,true);
            Make(1,"Aryx_SRIRM1_Single_Internal",1,true);
            Make(0,"Aryx_SRIRM1_Single_Internal",1,true);
            Presets(def);
            Plugin.Log.LogInfo($"Huntsman options added {offered} station choices");
        }

        static void Native(int i,string keys)
        {
            foreach (var key in keys.Split(' '))
            {
                var m=Find(key);
                if (m && !sets[i].weaponOptions.Contains(m)) Offer(i,m,key);
                else if (!m && !key.StartsWith("Aryx",StringComparison.OrdinalIgnoreCase))
                    Plugin.Log.LogWarning("Missing Huntsman rack "+key);
            }
        }
        static void Remove(int i,string key) => sets[i].weaponOptions.RemoveAll(m=>m && m.jsonKey==key);
        static void Replace(int i,string key,params int[] counts)
        {
            Cut(i,key,counts);
            Remove(i,key);
        }
        static void Cut(int i,string key,params int[] counts)
        {
            foreach (int n in counts) Make(i,key,n,false);
        }

        static void Make(int i,string key,int n,bool fresh)
        {
            var donor=Find(key);
            if (!donor || !donor.prefab)
            {
                if (!key.StartsWith("NXA_") && !key.StartsWith("Aryx_")) Plugin.Log.LogWarning("Missing donor "+key);
                return;
            }
            var id="HS"+i+"_"+key+"_qty"+n;
            if (Find(id)) throw new InvalidOperationException("Duplicate "+id);
            var root=Object.Instantiate(donor.prefab,holder,false);
            root.name=id;
            var stores=root.GetComponentsInChildren<Weapon>(true).ToList();
            if (stores.Count!=donor.ammo || stores.Count==0 || stores.Any(w=>w.transform==root.transform))
            {
                Plugin.Log.LogError($"Skipped {id}, expected {donor.ammo} independent stores, found {stores.Count}");
                Object.Destroy(root);
                return;
            }
            Vector3 Local(Weapon w) => root.transform.InverseTransformPoint(w.transform.position);
            void Place(Weapon w,Vector3 p) => w.transform.position=root.transform.TransformPoint(p);
            if (fresh)
            {
                for (int k=1;k<stores.Count;k++) Object.DestroyImmediate(stores[k].gameObject);
                for (int k=0;k<n;k++)
                {
                    var w=k==0?stores[0]:Object.Instantiate(stores[0],stores[0].transform.parent,false);
                    Place(w,new Vector3((k-(n-1)*.5f)*.30f,i==1?-.115f:-.16f,0));
                }
            }
            else
            {
                // Remove complete stores while preserving the donor's firing order and longitudinal spacing.
                var keep=Balance.Select(stores.Select(w=>{
                    var p=Local(w);
                    return (Mathf.RoundToInt(1000*p.x),Mathf.RoundToInt(1000*p.y),Mathf.RoundToInt(1000*p.z));
                }).ToArray(),n);
                for (int k=stores.Count-1;k>=0;--k)
                {
                    if ((keep & (1<<k))!=0) continue;
                    Object.DestroyImmediate(stores[k].gameObject);
                    stores.RemoveAt(k);
                }
                if (n==1 && key.StartsWith("HW_") && i>=5)
                {
                    var p=Local(stores[0]); p.x=0; Place(stores[0],p);
                }
            }
            if (root.GetComponentsInChildren<Weapon>(true).Length!=n) throw new InvalidOperationException(id);
            var m=Object.Instantiate(donor);
            m.name=m.jsonKey=id;
            m.prefab=root;
            m.mountName=System.Text.RegularExpressions.Regex.Replace(donor.mountName,@"\s+x\d+.*$","")+" x"+n;
            m.ammo=n;
            m.drag=PackRules.Scaled(donor.drag,donor.emptyDrag,donor.ammo,n);
            m.RCS=PackRules.Scaled(donor.RCS,donor.emptyRCS,donor.ammo,n);
            m.Initialize();
            m.mass=m.emptyMass+m.info.massPerRound*n;
            var enc=Encyclopedia.i;
            enc.weaponMounts.Add(m);
            Encyclopedia.WeaponLookup.Add(id,m);
            ((INetworkDefinition)m).LookupIndex=enc.IndexLookup.Count;
            enc.IndexLookup.Add(m);
            Offer(i,m,key);
        }
    }
}

