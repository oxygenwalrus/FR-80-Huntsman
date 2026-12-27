"""Plan-view outlines of the Huntsman's damageable parts, for the damage page (DamagePicture.cs).

    python outline.py ../../../model/FR-80_Huntsman.blend [DamagePlan.cs]

Needs Python with `bpy` (Blender as a module) and `shapely` 2.1 or newer. Run it again when the airframe's shape changes;
DamagePlan.cs is generated, do not edit it by hand.

Each damageable part is one or more skin meshes seen from above: the moving surfaces' meshes carry a `_Mesh` suffix (NX_Tiperon_L_Mesh), which is why
the first damage picture, framed on the NX_<part> objects alone, cut the tiperons, the nose and the tail off. Here the frame is measured from every part.
The left half is taken from the model and mirrored, so both sides are the same shape.
"""
import os
import sys

import bpy
from shapely import constrained_delaunay_triangles
from shapely.geometry import LineString, MultiPolygon, Polygon
from shapely.ops import linemerge, unary_union

CENTRE = ["Fuselage_Nose", "Fuselage_Cockpit", "Fuselage_Centre", "Fuselage_Tail"]
SIDES = ["Intake", "Engine", "Engine_Aft", "Wing_LERX", "Wing_Root", "Wing_Mid", "Wing_Outer", "Slat_Inner", "Slat_Mid", "Slat_Outer",
         "Elevon_Inner", "Elevon_Outer", "Tiperon"]
MESHES = {"Elevon_Outer": ["NX_Elevon_OuterUpper_L_Mesh", "NX_Elevon_OuterLower_L_Mesh", "NX_Elevon_Outer_L_Mesh"]}
SURFACES = ("Slat", "Elevon", "Tiperon")
# What is drawn as one area while nothing in it is hurt: thirty outlines are too many to read at a glance. Surfaces that move by themselves stay apart.
PANELS = {"Body": ["Fuselage_", "Intake_", "Engine_", "Wing_LERX_"], "Wing": ["Wing_Root_", "Wing_Mid_", "Wing_Outer_"], "Slats": ["Slat_"],
          "Elevon_Inner": ["Elevon_Inner_"], "Elevon_Outer": ["Elevon_Outer_"], "Tiperon": ["Tiperon_"]}
# What goes with a part that comes off (the prefab's hierarchy, DamageRules.Parts): drawn as one torn-off piece.
CARRIES = {"Fuselage_Cockpit": ["Fuselage_Nose"], "Engine": ["Engine_Aft"], "Wing_Outer": ["Slat_Outer", "Elevon_Outer", "Tiperon"]}
CARRIES["Wing_Mid"] = ["Wing_Outer", "Slat_Inner", "Slat_Mid"] + CARRIES["Wing_Outer"]
CARRIES["Wing_Root"] = ["Wing_Mid", "Elevon_Inner"] + CARRIES["Wing_Mid"]
SEAM = 0.075        # m taken off each side of a joint: the dark line between two areas
DETAIL = 0.06       # m of outline error allowed: half a pixel on the page
SLAT = 0.62         # m; the slats are 0.27 m deep, one pixel on the page: drawn this deep so that a lost one can be seen
SPUR = 0.06         # m; slivers thinner than twice this, left by cutting one part out of another, are rubbed off; so are nicks


def shadow(names):
    """The parts' triangles seen from above, as one shape: x to the right of the aircraft, y forward, metres."""
    tris = []
    for name in names:
        ob = bpy.data.objects.get(name)
        if ob is None or ob.type != "MESH":
            raise SystemExit("not in the model: " + name)
        at = [ob.matrix_world @ v.co for v in ob.data.vertices]
        ob.data.calc_loop_triangles()
        for t in ob.data.loop_triangles:
            p = Polygon([(-at[i].x, -at[i].y) for i in t.vertices])
            if p.area > 1e-7:
                tris.append(p)
    return unary_union([p.buffer(0.004, join_style="mitre") for p in tris]).buffer(-0.004, join_style="mitre")


def solid(shape):
    """The largest piece without its holes."""
    if isinstance(shape, MultiPolygon):
        shape = max(shape.geoms, key=lambda g: g.area)
    return Polygon(shape.exterior)


def deepen(shape, depth):
    """A long thin part as a bar of the given depth, on the same centre line and just as long."""
    a, b, c, d = list(shape.minimum_rotated_rectangle.exterior.coords)[:4]
    if LineString([a, b]).length < LineString([b, c]).length:
        a, b, c, d = b, c, d, a
    return LineString([((a[0] + d[0]) / 2, (a[1] + d[1]) / 2), ((b[0] + c[0]) / 2, (b[1] + c[1]) / 2)]).buffer(depth / 2, cap_style="flat")


def mirror(shape):
    return Polygon([(-x, y) for x, y in shape.exterior.coords])


def leg(name):
    """Where a gear leg stands, seen from above."""
    at = bpy.data.objects[name].matrix_world.translation
    return -at.x, -at.y


def tidy(shape, seam):
    """Slivers and nicks rubbed off, the seam taken off, no more points than the page can show."""
    return solid(shape.buffer(2 * SPUR, join_style="mitre").buffer(-3 * SPUR - seam, join_style="mitre").buffer(SPUR, join_style="mitre").simplify(DETAIL))


def joined(shapes):
    """Parts side by side as one, without the lines between them."""
    return unary_union([p.buffer(0.12, join_style="mitre") for p in shapes]).buffer(-0.12, join_style="mitre")


def fill(shape):
    """The ring's points and its triangles, as indices into them."""
    ring = list(shape.exterior.coords)[:-1]
    index = {(round(x, 6), round(y, 6)): i for i, (x, y) in enumerate(ring)}
    tris = []
    for t in constrained_delaunay_triangles(shape).geoms:
        tris += [index[(round(x, 6), round(y, 6))] for x, y in list(t.exterior.coords)[:3]]
    return ring, tris


def lines(shape):
    if shape.geom_type == "MultiLineString":
        shape = linemerge(shape)
    return [list(g.coords) for g in getattr(shape, "geoms", [shape]) if g.geom_type == "LineString" and g.length > 0.25]


def ints(points):
    return ", ".join(f"{round(x * 100)}, {round(y * 100)}" for x, y in points)


def main():
    model = sys.argv[1]
    target = sys.argv[2] if len(sys.argv) > 2 else os.path.join(os.path.dirname(os.path.abspath(__file__)), "DamagePlan.cs")
    bpy.ops.wm.open_mainfile(filepath=os.path.abspath(model))
    raw = {}
    for name in CENTRE:
        half = shadow(["NX_" + name])
        raw[name] = solid(unary_union([half, mirror(solid(half))]))
    for name in SIDES:
        moving = name.startswith(SURFACES)
        raw[name + "_L"] = solid(shadow(MESHES.get(name, [f"NX_{name}_L" + ("_Mesh" if moving else "")])))
        if name.startswith("Slat"):
            raw[name + "_L"] = deepen(raw[name + "_L"], SLAT)

    # Where two parts overlap from above, the one seen on top wins: a moving surface over the lips of its cut-out, the cockpit over the intakes, the
    # engine and intake decks over the belly of the centre body.
    order = [n for n in raw if n.startswith(SURFACES)]
    order += [n for n in raw if n not in order and n != "Fuselage_Centre"] + ["Fuselage_Centre"]
    parts, taken = {}, None
    for name in order:
        shape = raw[name] if taken is None else raw[name].difference(taken)
        parts[name] = solid(shape)
        taken = shape if taken is None else taken.union(shape)
        if name.endswith("_L"):
            taken = taken.union(mirror(solid(shape)))
    for name in [n for n in parts if n.endswith("_L")]:
        parts[name[:-2] + "_R"] = mirror(parts[name])

    whole = solid(unary_union([p.buffer(0.06, join_style="mitre") for p in parts.values()]).buffer(-0.06, join_style="mitre"))
    left, bottom, right, top = whole.bounds
    rim = whole.exterior.buffer(0.09 + SEAM)
    panels, rows = [], []
    edges = {}
    for panel, prefixes in PANELS.items():
        members = [n for n in parts if n.startswith(tuple(prefixes)) and not n.endswith("_R")]
        area = tidy(joined([parts[n] for n in members] + ([mirror(parts[n]) for n in members] if panel == "Body" else [])), SEAM)     # the body: both halves
        ring, tris = fill(area)
        moving = panel != "Body" and panel != "Wing"
        panels.append((panel, moving, ring, tris))
        if panel != "Body":
            panels.append((panel, moving, [(-x, y) for x, y in ring], tris))
        for name in members:                                # the part's share of the panel's edge, where that is the outline of the aircraft
            edges[name] = lines(LineString(area.exterior.coords).intersection(rim).intersection(parts[name].buffer(SEAM + 0.02, join_style="mitre")))
    for name in CENTRE + [n + "_L" for n in SIDES]:
        shape = tidy(parts[name], SEAM)
        if shape.is_empty:
            raise SystemExit("too thin to draw: " + name)
        ring, tris = fill(shape)
        side = "_L" if name.endswith("_L") else ""
        more = CARRIES.get(name[:-2] if side else name)
        torn, torn_tris = fill(tidy(joined([parts[n] for n in [name] + [m + side for m in more]]), SEAM)) if more else ([], [])
        rows.append((name, ring, tris, edges[name], torn, torn_tris))
        if side:
            flip = lambda points: [(-x, y) for x, y in points]
            rows.append((name[:-2] + "_R", flip(ring), tris, [flip(g) for g in edges[name]], flip(torn), torn_tris))
    canopy = solid(shadow(["NX_Canopy_Frame", "NX_Canopy_Glass_Ext"])).simplify(DETAIL)

    out = ["// Generated by outline.py from model/FR-80_Huntsman.blend: do not edit by hand.",
           "// Centimetres seen from above, x to the right of the aircraft, y forward; x, y pairs. Ring = the outline, Fill = its triangles (indices into the ring).",
           "// Panels = what is drawn while it is sound: parts that belong together as one area. Shapes = the single parts, drawn over them when hurt or gone; Edge = the",
           "// part's share of the outline of the whole aircraft, Torn = the part with everything it carries, for when it has come off (null: it carries nothing).",
           "namespace NukeOps.NX", "{", "    internal static class DamagePlan", "    {",
           "        internal sealed class Panel { internal bool Moving; internal short[] Ring, Fill; }",
           "        internal sealed class Shape { internal string Part; internal short[] Ring, Fill, Torn, TornFill; internal short[][] Edge; }",
           f"        internal const int Left = {round(left * 100)}, Right = {round(right * 100)}, Aft = {round(bottom * 100)}, Nose = {round(top * 100)};",
           f"        internal static readonly short[] Gear = {{ {ints(leg('GEAR_' + n + '_Unsprung') for n in ('Nose', 'Main_L', 'Main_R'))} }};     // nose, left, right",
           f"        internal static readonly short[] Canopy = {{ {ints(list(canopy.exterior.coords)[:-1])} }};",
           "        internal static readonly Panel[] Panels =", "        {"]
    for name, moving, ring, tris in panels:
        out.append(f"            new Panel {{ Moving = {str(moving).lower()},      // {name}")
        out.append(f"                Ring = new short[] {{ {ints(ring)} }},")
        out.append(f"                Fill = new short[] {{ {', '.join(map(str, tris))} }} }},")
    out += ["        };", "        internal static readonly Shape[] Shapes =", "        {"]
    for name, ring, tris, edge, torn, torn_tris in rows:
        out.append(f'            new Shape {{ Part = "{name}",')
        out.append(f"                Ring = new short[] {{ {ints(ring)} }},")
        out.append(f"                Fill = new short[] {{ {', '.join(map(str, tris))} }},")
        if torn:
            out.append(f"                Torn = new short[] {{ {ints(torn)} }},")
            out.append(f"                TornFill = new short[] {{ {', '.join(map(str, torn_tris))} }},")
        out.append("                Edge = new short[][] { " + ", ".join(f"new short[] {{ {ints(e)} }}" for e in edge) + " } },")
    out += ["        };", "    }", "}", ""]
    with open(target, "w", encoding="utf-8", newline="\n") as f:
        f.write("\n".join(out))
    print(f"{len(panels)} panels, {sum(len(p[2]) for p in panels)} points: " + " ".join(f"{p[0]}:{len(p[2])}" for p in panels))
    print(f"{len(rows)} parts, {sum(len(r[1]) for r in rows)} points; {right - left:.2f} m wide, {top - bottom:.2f} m long -> {target}")
    print(" ".join(f"{r[0]}:{len(r[1])}" for r in rows))


main()
