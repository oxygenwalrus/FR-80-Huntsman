using System;
using System.Collections.Generic;
using System.Text;
using UnityEngine;
using UnityEngine.UI;

namespace NukeOps.NX
{
    // Text-fit rule of the Huntsmen tac screens (r12, F1: "the cockpit screens text are not all fitting yet"). ONE table for two readers:
    //   - this file's rule, at run time, for every label HuntsmenScreens.cs writes: measure the string with the game's own text measure (Text.preferredWidth,
    //     real font, real size) against the label's rectangle (the layout's w, as built into the prefab), then
    //       1. shrink the font in 1 px steps down to the label's floor size, 2. shorten with the abbreviations of Abbr (whole words, longest first),
    //       3. cut the end and mark it with "." (names only). Numbers are never cut: their box is sized for the widest value the format can produce.
    //   - tools/nxs/screens_gate.py (parsed by regex: keep ONE quoted entry per line inside each array), which measures every label's worst-case string in the
    //     Barlow font against its rectangle and its neighbours, offline, on every bundle gate of the Huntsmen: a label that is not in the table, or whose worst
    //     case does not fit after this rule, fails the gate. Rectangles and anchors come from Data/huntsmen_tac_layout.json (tools/cockpit/screens/hs_layout.py).
    // Table entry: "label id pattern ('*' = one dotted segment);kind;floor px;worst-case text;more worst-case texts ..."
    //   kind  n = number (never shortened), s = name or word (may be abbreviated, then cut), r = rich (runs, see below), x = never shown (hidden by the plugin)
    //   worst '#' = the widest digit of the font; '$NAME' = the widest member of the set NAME (Sets); the widest of the listed texts is the worst case.
    //   rich: "size[b]:text~size[b]:text~..." one run per '~' (the sizes are THE sizes: the plugin builds the string from them, it has none of its own).
    //   '@w=26,px=11,b=1,a=rm' at the end: a label the Editor builder makes inside a widget (not in the layout's text list), with its own box.
    static class HuntsmenTextFit
    {
        internal static readonly string[] Table =
        {
            "pfd.mach;n;11;#.##",
            "pfd.g;n;11;-##.#",
            "pfd.aoa;n;11;-###.#",
            "pfd.hdg;n;11;###",
            "pfd.gs;n;10;####",
            "pfd.vs;n;9;+#####;+###.#",
            "pfd.ralt;n;10;####",
            "pfd.trk;n;10;###°;---",
            "pfd.assist;s;10;OFF",
            "pfd.spdbox;n;11;####",
            "pfd.altbox;n;11;#####",
            "pfd.spdunit;s;10;KM/H;KT",
            "pfd.altunit;s;10;ALT FT;ALT M",
            "pfd.settitle;s;10;SELECTED SET WB A",
            "pfd.store;s;12;$STORE",
            "pfd.count;r;12;22b:###~13b:/###",
            "w.*.n;n;10;##",
            "wsel.name;s;10;$STORE;NO WEAPON",
            "wsel.n;n;12;##",
            "eng.*.state;s;10;DAMAGED",
            "eng.*.rpm.v;n;10;###%",
            "eng.*.thr.v;n;10;###%",
            "rd.state;s;10;OPTICAL",
            "dm.*.s;s;10;FUSELAGE;L ENGINE;R ENGINE;R AFT ENG;R INTAKE;R MID WING;R OUT WING;R LERX;R OUT ELEVON;R TIPERON;R OUT SLAT;R SLATS;NOSE GEAR;+## MORE",
            "dm.*.v;s;10;FAIL;LOST;DMG;##%",
            "dm.none;s;10;ALL NOMINAL",
            "dm.chip;s;10;NOMINAL;DAMAGED;CRITICAL",
            "dm.lim.g;n;10;##.#;--",
            "dm.lim.a;n;10;##°;--",
            "dm.lim.f;s;10;NORM;DEGD;DIRECT;--",
            "dm.rtb;s;10;RTB ### / ### KM",
            "dm.had.lab;s;10;HADES;LASER",
            "dm.had.val;s;10;READY;SAFE;FIRING;ENGAGE;CHG ###%",
            "tank.*.pct;n;10;###%",
            "fu.pct;n;14;###%",
            "fu.kg;n;12;#####",
            "fu.time;r;10;12b:#:##",
            "fu.range;r;10;12b:####~10: KM",
            "fu.flow;r;10;12b:####~10: KG/MIN",
            "fu.bingo;r;10;12b:####~10: KG ~12b:CRIT",
            "fu.mass;n;10;###,### LB;##.# T",
            "fu.twr;n;10;#.##",
            "msl.*.top;s;10;MSL",
            "msl.*.sub;s;10;SARH;ARH;OPT;IR",
            "msl.*.stby;s;10;MSL",
            "spk.*.txt;s;10;LOCK;SPK",
            "st.msl.clr;s;10;MSL CLEAR",
            "st.msl;s;10;## INB ##.# KM ## S",
            "st.rwr.clr;s;10;RWR CLEAR",
            "st.rwr.name;s;10;$RADAR",
            "st.rwr.brg;n;10;###",
            "st.rwr.st;s;10;GUIDE;LNCH;SRCH;TRK;MEM",
            "cm.mode;s;10;FLARE;JAM;TOW;OUT;CAP",
            "cm.flare;n;12;###",
            "cm.cap.pct;n;10;###%",
            "cm.ir;n;10;###%",
            "cm.rcs;n;10;x#.#",
            "cw.title;s;10;WARNING;CAUTION;ARGUS;STATUS",
            "cw.cnt;s;10;NOMINAL;## ACT;#/#",
            "cw.ok;s;10;ALL SYSTEMS NOMINAL",
            "cw.l1;s;10;ENG L;ENG R;FUEL;FUSELAGE;L ENGINE;R ENGINE;R AFT ENG;R INTAKE;R MID WING;R OUT WING;R LERX;R OUT ELEVON;R TIPERON;R OUT SLAT;R SLATS;NOSE GEAR;MORE DAMAGE;FCS;BAY INH;FLARES;CAP;HADES;RTB",
            "cw.v1;s;10;+##;FAILED;DAMAGED;CRIT ##%;LOW ##%;DEGRADED;DIRECT;OFF;LOST;##%;GEAR;EMPTY;LOW ##;ENGAGE;###/###K",
            "cw.l2;s;10;ENG L;ENG R;FUEL;FUSELAGE;L ENGINE;R ENGINE;R AFT ENG;R INTAKE;R MID WING;R OUT WING;R LERX;R OUT ELEVON;R TIPERON;R OUT SLAT;R SLATS;NOSE GEAR;MORE DAMAGE;FCS;BAY INH;FLARES;CAP;HADES;RTB",
            "cw.v2;s;10;+##;FAILED;DAMAGED;CRIT ##%;LOW ##%;DEGRADED;DIRECT;OFF;LOST;##%;GEAR;EMPTY;LOW ##;ENGAGE;###/###K",
            "cw.sub;s;10;SINGLE ENG ASYM THR;LESS ROLL YAW BRAKE;NO NORMAL LANDING;CHECK DAMAGE PAGE;FLT CTL DEGRADES;CHECK ENGINE PAGE;RTB IMMEDIATELY;REDUCE THROTTLE;G #.# AOA ##°;RETRACT GEAR;USE JAM / EVADE;CAP ###%;HDG ### ### KM",
            "lamp.wpn;s;10;ARMED",
            "lamp.gear;s;10;MOVE",
            "lamp.bays;s;10;CLSD;OPEN",
            "lamp.hook;s;10;DN",
            "stby.spd;n;9;####",
            "stby.alt;n;9;#####",
            "chk.*;s;9;ENG L;ENG R;FUEL;MSL;LOCK;HADES;BAYS;GEAR",
            "tape.spd.lb;n;10;####@w=26,px=11,b=1,a=rm",
            "tape.alt.lb;n;9;#####@w=28,px=11,b=1,a=lm",
            "hdg.lb;n;10;##@w=20,px=10,b=1,a=mm",
            // radar map (HuntsmenRadarMap.cs): boxes and sizes come from Data/nx_screens_<aircraft>.json radar_map, judged by tools/nxs/screens_radar.py ('radar map text fit')
            "rmap.rng;s;10;RNG ### KM",
            "rmap.ring.*;n;9;###",
            "rmap.lst.title;s;9;THREATS TRK+;THREATS ALL;THREATS",
            "rmap.lst.*.code;s;9;$RADAR",
            "rmap.lst.*.brg;n;9;###",
            "rmap.lst.*.st;s;9;GUIDE;LNCH;SRCH;TRK;MEM",
            "rmap.thr.lab;s;9;$RADAR",
            "rmap.tgt.lab;n;9;###.# KM",
            "rmap.notch;s;9;NOTCH ###/###;FLARE IR",
            // combat portal (HuntsmenCombatPortal.cs): boxes and sizes come from Data/nx_screens_<aircraft>.json combat_portal
            "cp.mode;s;9;A/A;A/G",
            "cp.tgt;s;9;$TARGET",
            "cp.cue;s;9;SHOOT;IN RNG;HOLD;OUT",
            "cp.rng;n;8;###.#KM;###.#NM",
            "cp.alt;n;8;##.#K;####M",
            "cp.mach;n;8;M#.#",
            "cp.asp;s;8;HOT;FLK;CLD",
            "cp.vc;n;8;+####;-####",
            "cp.scale;s;8;## KM;## NM",
            "cp.notch;s;9;NOTCH ###/###;FLARE IR",
            "cp.dlz.lab;s;8;DLZ",
            "cp.dlz.rng;n;8;###.#",
            "cp.rwr;s;8;RWR CLR;# THR;LOCK;MSL",
            "cp.hades;s;8;HD RDY;HD ACT;HD OFF",
            "cp.tcnt;s;8;TGT #/##",
            "cp.trk.alt;n;8;##.#",
            "cp.pdt.num;n;8;#",
            "cp.lock.num;n;8;#",
            "cp.thr.lab;s;8;$RADAR",
            "cp.msl.lab;s;8;ACT",
            "cp.jam.lab;s;8;J",
        };

        // Sets for '$NAME' worst cases. STORE: the shortName (the game's own, upper case, as HuntsmenScreens.cs shows it) of every weapon the Huntsmen's
        // hardpoint sets can carry (Data/nx_hardpoint_sets_huntsmen.json options; names from 00_RESEARCH/normalized/weapons/weapon_infos.json).
        // TARGET: unit names of the game (ripped 0.34.1 UnitDefinition.unitName) that a station can target, the longest ones; RADAR: units with a radar that
        // raises a warning, the longest ones. EVENT: the game's flight messages seen so far (AircraftActionsReport lines are not in the data: names not
        // established, the rule cuts whatever is longer).
        internal static readonly string[] Sets =
        {
            "STORE=MMR-S3;AAM-29;IRM-S2;AAM-36;AGM-68;AGM-48;PAB-250;PAB-250LR;PAB-125;GPO-500;GBM-500LR;GPO-N (1.5KT);GPO-N (250KT);TUSKO-B;GPO-2P;ARAD-116",
            "TARGET=MSV NUCLEAR BALLISTIC MISSILE LAUNCHER;MSV BALLISTIC MISSILE LAUNCHER;MSV R9 STRATOLANCE LAUNCHER;HARDENED AIRCRAFT SHELTER;BOLTSTRIKE RAM45 LAUNCHER;HYPERION CLASS CARRIER",
            "RADAR=HYPERION CLASS CARRIER;DYNAMO CLASS DESTROYER;ARGUS CLASS FRIGATE;BOLTSTRIKE RAM45 LAUNCHER;AFV8 MOBILE AIR DEFENSE;AEROSENTRY SPAAG;MSV RADAR;HLT RADAR TRUCK",
            "EVENT=FLIGHT ASSIST OFF;SAFETY LOCK OFF;ENG L DAMAGED;FUEL LEAK;RADAR ARMED;NAV LIGHTS ON",
        };

        // Abbreviations, applied by whole word (and only to kind s). "CHG " = the word CHG and the space after it dropped (the tile says LASER above it);
        // " KM" and " S" drop the unit of a range or a time that does not fit (the number stays).
        internal static readonly string[] Abbr =
        {
            "DAMAGED=DMGD",
            "ELEVON=ELVN",
            "UNAVAIL=N/A",
            "RELOAD=RLD",
            "TRACKING=TRK",
            "INBOUND=INB",
            "SELECTED=SEL",
            "MISSILE=MSL",
            "LAUNCHER=LNCHR",
            "CLASS=CL",
            "MOBILE=MOB",
            "DEFENSE=DEF",
            "BALLISTIC=BAL",
            "NUCLEAR=NUC",
            "FLIGHT=FLT",
            "ASSIST=ASST",
            "SAFETY=SAFE",
            "AIRCRAFT=ACFT",
            "CHG =",
            "MASTER=MSTR",
            " KM=",
            " S=",
        };

        // Labels that are never shown together (the plugin shows one or the other): the gate does not count them as neighbours. Two labels at the same anchor
        // are alternatives without an entry here.
        internal static readonly string[] Exclusive =
        {
            "dm.none|dm.*.s",
            "dm.none|dm.*.v",
            "msl.l.stby|msl.l.top",
            "msl.l.stby|msl.l.sub",
            "msl.r.stby|msl.r.top",
            "msl.r.stby|msl.r.sub",
            "st.msl.clr|st.msl",
            "st.rwr.clr|st.rwr.*",
            "cm.flare|cm.cap.pct",
            "cw.ok|cw.l1",
            "cw.ok|cw.v1",
            "cw.ok|cw.l2",
            "cw.ok|cw.v2",
            "cw.ok|cw.sub",
            "cw.sub|cw.l2",
            "cw.sub|cw.v2",
        };

        // Constants the plugin and the layout must agree on (kept for backwards-compatible table parsing).
        internal const float RwrBottom = 427f;
        internal static readonly string[] Const =
        {
            "rwr.bottom=427",
        };

        // ------------------------------------------------------------------------------------------------ rule (run time)
        sealed class Spec { public string pattern; public char kind; public int floor; public int[] runSize; public bool[] runBold; }
        sealed class State { public int nominal, applied; public string raw; public float avail; public string shown; }
        static readonly List<Spec> specs = new List<Spec>();
        static readonly Dictionary<string, Spec> byId = new Dictionary<string, Spec>();
        static readonly Dictionary<Text, State> states = new Dictionary<Text, State>();
        static readonly List<KeyValuePair<string, string>> abbr = new List<KeyValuePair<string, string>>();

        static HuntsmenTextFit()
        {
            foreach (var row in Table)
            {
                var f = row.Split('@')[0].Split(';');
                var sp = new Spec { pattern = f[0], kind = f[1][0], floor = int.Parse(f[2]) };
                if (sp.kind == 'r')
                {
                    var runs = string.Join(";", f, 3, f.Length - 3).Split('~');
                    sp.runSize = new int[runs.Length]; sp.runBold = new bool[runs.Length];
                    for (int i = 0; i < runs.Length; i++)
                    {
                        string head = runs[i].Substring(0, runs[i].IndexOf(':'));
                        sp.runBold[i] = head.EndsWith("b", StringComparison.Ordinal);
                        sp.runSize[i] = int.Parse(sp.runBold[i] ? head.Substring(0, head.Length - 1) : head);
                    }
                }
                specs.Add(sp);
            }
            foreach (var a in Abbr) { int k = a.IndexOf('='); abbr.Add(new KeyValuePair<string, string>(a.Substring(0, k), a.Substring(k + 1))); }
            abbr.Sort((x, y) => y.Key.Length.CompareTo(x.Key.Length));
        }

        static bool Match(string pattern, string id)
        {
            var p = pattern.Split('.'); var s = id.Split('.');
            if (p.Length != s.Length) return false;
            for (int i = 0; i < p.Length; i++) if (p[i] != "*" && p[i] != s[i]) return false;
            return true;
        }
        static Spec Find(string id)
        {
            if (byId.TryGetValue(id, out var sp)) return sp;
            foreach (var c in specs) if (Match(c.pattern, id)) { sp = c; break; }
            if (sp == null) { sp = new Spec { pattern = id, kind = 's', floor = 10 }; Plugin.Log.LogWarning("Huntsmen screens: label '" + id + "' has no entry in HuntsmenTextFit.Table (default rule: floor 10, name)"); }
            byId[id] = sp;
            return sp;
        }

        static float Avail(Text t) => ((RectTransform)t.transform).rect.width;
        static float Wide(Text t) => t.preferredWidth;

        static State St(Text t)
        {
            if (!states.TryGetValue(t, out var s)) states[t] = s = new State { nominal = t.fontSize };
            return s;
        }

        // Whole words of the table's abbreviations in `s` (kind s only).
        internal static string Shorten(string s)
        {
            foreach (var kv in abbr)
            {
                int i = 0;
                while ((i = s.IndexOf(kv.Key, i, StringComparison.Ordinal)) >= 0)
                {
                    bool startOk = i == 0 || kv.Key[0] == ' ' || !char.IsLetterOrDigit(s[i - 1]);
                    int e = i + kv.Key.Length;
                    bool endOk = kv.Key.EndsWith(" ", StringComparison.Ordinal) || e >= s.Length || !char.IsLetterOrDigit(s[e]);
                    if (startOk && endOk) { s = s.Substring(0, i) + kv.Value + s.Substring(e); i += kv.Value.Length; }
                    else i = e;
                }
            }
            return s;
        }

        static string Cut(Text t, string s, float avail)
        {
            for (int n = s.Length - 1; n >= 1; n--)
            {
                string c = s.Substring(0, n).TrimEnd() + ".";
                t.text = c;
                if (Wide(t) <= avail) return c;
            }
            return s.Substring(0, 1);
        }

        // One plain string into a label: measure, shrink to the floor, abbreviate, cut. `availOverride` > 0: the room is not the rect (tiles).
        // `nominal` > 0: the size this string starts from (the RWR rows are 10 px for a search contact, 12 px for a tracking one); else the size the builder gave.
        internal static void Apply(Text t, string id, string text, float availOverride = 0f, int nominal = 0)
        {
            var sp = Find(id); var st = St(t);
            if (nominal > 0) st.nominal = nominal;
            float avail = availOverride > 0f ? availOverride : Avail(t);
            if (st.raw == text && Mathf.Approximately(st.avail, avail) && st.applied == st.nominal && t.text == st.shown) return;       // unchanged since the last fit
            st.raw = text; st.avail = avail; st.applied = st.nominal;
            t.fontSize = st.nominal; t.text = text;
            if (sp.kind != 'x' && Wide(t) > avail)
            {
                bool done = false;
                for (int s = st.nominal - 1; s >= sp.floor && !done; s--) { t.fontSize = s; done = Wide(t) <= avail; }
                if (!done && sp.kind == 's')
                {
                    string a = Shorten(text);
                    if (a != text) { t.text = a; done = Wide(t) <= avail; }
                    if (!done) Cut(t, a, avail);
                }
            }
            st.shown = t.text;
        }

        // A rich label: texts and colours per run, sizes from the table. Same steps; the whole line shrinks together (every run by the same number of px, the
        // smallest run stops at the floor), then each run is shortened, then the longest run is cut.
        internal static void ApplyRich(Text t, string id, string[] texts, string[] hexColors)
        {
            var sp = Find(id);
            if (sp.runSize == null || sp.runSize.Length != texts.Length) { Plugin.Log.LogWarning("Huntsmen screens: rich label '" + id + "': table has " + (sp.runSize == null ? 0 : sp.runSize.Length) + " runs, plugin gives " + texts.Length); t.text = string.Concat(texts); return; }
            var st = St(t);
            float avail = Avail(t);
            string key = string.Join("\u0001", texts) + string.Join("", hexColors);
            if (st.raw == key && Mathf.Approximately(st.avail, avail)) return;
            st.raw = key; st.avail = avail;
            int minSize = int.MaxValue; foreach (var z in sp.runSize) minSize = Math.Min(minSize, z);
            int maxDelta = Math.Max(0, minSize - sp.floor);
            var cur = (string[])texts.Clone();
            bool fits = false;
            for (int d = 0; d <= maxDelta && !fits; d++) { t.text = Build(sp, cur, hexColors, d); fits = Wide(t) <= avail; }
            if (!fits && sp.runSize.Length > 0)
            {
                for (int i = 0; i < cur.Length; i++) cur[i] = Shorten(cur[i]);
                t.text = Build(sp, cur, hexColors, maxDelta); fits = Wide(t) <= avail;
                int guard = 0;
                var cutRun = new bool[cur.Length];
                while (!fits && guard++ < 80)
                {
                    int li = 0; for (int i = 1; i < cur.Length; i++) if (cur[i].Length > cur[li].Length) li = i;
                    if (cur[li].Length <= 1) break;
                    cur[li] = cur[li].Substring(0, cur[li].Length - 1).TrimEnd(); cutRun[li] = true;
                    var tmp = (string[])cur.Clone();
                    for (int i = 0; i < tmp.Length; i++) if (cutRun[i]) tmp[i] += ".";             // every run that was cut ends with "."
                    t.text = Build(sp, tmp, hexColors, maxDelta); fits = Wide(t) <= avail;
                }
            }
            st.shown = t.text;
        }

        static string Build(Spec sp, string[] texts, string[] hex, int delta)
        {
            var b = new StringBuilder();
            for (int i = 0; i < texts.Length; i++)
            {
                if (texts[i].Length == 0) continue;
                b.Append("<color=#").Append(hex[i]).Append("><size=").Append(sp.runSize[i] - delta).Append('>');
                if (sp.runBold[i]) b.Append("<b>");
                b.Append(texts[i]);
                if (sp.runBold[i]) b.Append("</b>");
                b.Append("</size></color>");
            }
            return b.ToString();
        }

        // Cached fit state of a Text is dropped with the screen.
        internal static void Forget(Component root)
        {
            if (root == null) return;
            foreach (var tx in root.GetComponentsInChildren<Text>(true)) states.Remove(tx);
        }
    }
}
