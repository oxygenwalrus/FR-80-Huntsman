using System;
using System.Collections.Generic;
using System.Linq;
using NukeOps.NX;

int failed = 0;
void Check(string name, string want, string got)
{
    bool ok = want == got;
    if (!ok) failed++;
    Console.WriteLine($"{(ok ? "ok  " : "FAIL")} {name}: {got}{(ok ? "" : "  (wanted " + want + ")")}");
}
HeliosTarget T(int rank, HeliosKind kind, float value = 10, float distance = 0, int inbound = 0) =>
    new HeliosTarget { lockRank = rank, kind = kind, value = value, distance = distance, inbound = inbound };
// RVs per target, in the order the targets were given
string Share(params HeliosTarget[] t)
{
    var a = HeliosRules.Allocate(t, HeliosRules.RvCount);
    return a.Length + ":" + string.Join(",", t.Select((_, i) => a.Count(x => x == i)));
}
const HeliosKind G = HeliosKind.Ground, AD = HeliosKind.AirDefence, S = HeliosKind.Ship;

Check("no targets", "-1,-1,-1,-1,-1,-1", string.Join(",", HeliosRules.Allocate(new List<HeliosTarget>(), 6)));
Check("lone ship gets all six", "6:6", Share(T(0, S)));
Check("locked truck among six air defences keeps two", "6:2,1,1,1,1,0,0",
    Share(T(0, G, 2), T(-1, AD, 60), T(-1, AD, 50), T(-1, AD, 40), T(-1, AD, 30), T(-1, AD, 20), T(-1, AD, 10)));
Check("six locks get one each, before any other target", "6:1,1,1,1,1,1,0",
    Share(T(0, G), T(1, G), T(2, G), T(3, G), T(4, G), T(5, G), T(-1, AD, 200)));
Check("seventh lock waits for the next missile", "6:1,1,1,1,1,1,0", Share(T(0, G), T(1, G), T(2, G), T(3, G), T(4, G), T(5, G), T(6, G)));
Check("spares go to the ship", "6:4,1,1", Share(T(0, S), T(-1, G), T(-1, G)));
Check("spares go to a tougher target than the lock", "6:2,1,3", Share(T(0, G), T(-1, G), T(-1, S)));
Check("a value cannot lift a target over its tier", "6:2,1,1,1,1,0",
    Share(T(0, G), T(-1, AD), T(-1, AD), T(-1, AD), T(-1, AD), T(-1, S, 5000)));
Check("second missile on a covered site still attacks", "6:3,3", Share(T(0, AD, inbound: 3), T(-1, AD, inbound: 3)));
Check("second missile takes what the first left", "6:1,1,1,1,1,1",
    Share(T(0, G, inbound: 2), T(-1, G), T(-1, G), T(-1, G), T(-1, G), T(-1, G)));
Check("own lock dead: the rest is still shared", "6:3,3", Share(T(1, G), T(2, G)));

Check("retask, nothing reachable", "-1", HeliosRules.Retask(new List<HeliosTarget>()).ToString());
Check("retask prefers an uncovered target", "1", HeliosRules.Retask(new[] { T(1, S, 100, 0, 1), T(-1, G) }).ToString());
Check("retask prefers a lock", "1", HeliosRules.Retask(new[] { T(-1, AD), T(1, G) }).ToString());
Check("retask doubles up when all are covered", "1", HeliosRules.Retask(new[] { T(1, G, 10, 0, 1), T(-1, S, 10, 0, 1) }).ToString());
HeliosTarget Old(HeliosTarget t) { t.remembered = true; return t; }
Check("remembered site is covered", "6:3,3", Share(T(0, G), Old(T(-1, AD))));
Check("spares prefer the target in sight", "6:2,3,1", Share(T(0, G), T(-1, AD), Old(T(-1, AD))));
Check("still, seen a minute ago", "True", HeliosRules.StillThere(60, true).ToString());
Check("still, seen too long ago", "False", HeliosRules.StillThere(121, true).ToString());
Check("was moving when last seen", "False", HeliosRules.StillThere(5, false).ToString());
Check("reach: 1 km off with 5 km to run", "True", HeliosRules.CanReach(5000, 900, 2250).ToString());
Check("reach: 3 km off with 5 km to run", "False", HeliosRules.CanReach(5000, 3000, 2250).ToString());
Check("reach: behind", "False", HeliosRules.CanReach(-10, 0, 2250).ToString());

string Fire(params (float x, float z)[] p) => string.Join(",", HeliosRules.Missiles(p.Select(q => q.x).ToArray(), p.Select(q => q.z).ToArray(), 6));
Check("one lock, one missile", "0", Fire((0, 0)));
Check("six near locks, one missile", "0", Fire((0, 0), (1000, 0), (2000, 0), (3000, 0), (0, 4000), (0, 5000)));
Check("seven near locks, two missiles", "0,6", Fire((0, 0), (1, 0), (2, 0), (3, 0), (4, 0), (5, 0), (6, 0)));
Check("two sites, two missiles", "0,2", Fire((0, 0), (500, 0), (20000, 0), (20500, 0)));

// any mix: every RV has a valid target and the missile's own lock is always attacked
var rnd = new Random(1);
bool sound = true;
for (int n = 0; n < 20000; n++)
{
    var t = Enumerable.Range(0, rnd.Next(1, 30)).Select(i => T(i == 0 ? 0 : rnd.Next(3) == 0 ? i : -1, (HeliosKind)rnd.Next(3),
        rnd.Next(2000), rnd.Next(6500), rnd.Next(4))).OrderBy(_ => rnd.Next()).ToArray();
    var a = HeliosRules.Allocate(t, 6);
    sound &= a.Length == 6 && a.All(i => i >= 0 && i < t.Length) && a.Any(i => t[i].lockRank == 0);
}
Check("20,000 random mixes", "True", sound.ToString());
Console.WriteLine(failed == 0 ? "all passed" : failed + " failed");
return failed == 0 ? 0 : 1;
