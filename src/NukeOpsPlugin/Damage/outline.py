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
SEAM = 0.075        # m taken off each side of a joint: the dark line between two parts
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
    rows = []
    for name in CENTRE + [n + "_L" for n in SIDES]:
        shape = parts[name].buffer(2 * SPUR, join_style="mitre").buffer(-3 * SPUR - SEAM, join_style="mitre").buffer(SPUR, join_style="mitre")
        if shape.is_empty:
            raise SystemExit("too thin to draw: " + name)
        shape = solid(shape.simplify(DETAIL))
        ring = list(shape.exterior.coords)[:-1]
        index = {(round(x, 6), round(y, 6)): i for i, (x, y) in enumerate(ring)}
        tris = []
        for t in constrained_delaunay_triangles(shape).geoms:
            tris += [index[(round(x, 6), round(y, 6))] for x, y in list(t.exterior.coords)[:3]]
        # the stretches of this part's own edge that are the aircraft's outline
        edge = LineString(shape.exterior.coords).intersection(rim)
        edge = linemerge(edge) if edge.geom_type == "MultiLineString" else edge
        lines = [list(g.coords) for g in getattr(edge, "geoms", [edge]) if g.geom_type == "LineString" and g.length > 0.25]
        rows.append((name, ring, tris, lines))
        if name.endswith("_L"):
            rows.append((name[:-2] + "_R", [(-x, y) for x, y in ring], tris, [[(-x, y) for x, y in g] for g in lines]))
    canopy = solid(shadow(["NX_Canopy_Frame", "NX_Canopy_Glass_Ext"])).simplify(DETAIL)

    out = ["// Generated by outline.py from model/FR-80_Huntsman.blend: do not edit by hand.",
           "// Centimetres seen from above, x to the right of the aircraft, y forward; x, y pairs. Ring = the part's outline, Fill = its triangles (indices into the",
           "// ring), Edge = the stretches of the ring that are the outline of the whole aircraft.",
           "namespace NukeOps.NX", "{", "    internal static class DamagePlan", "    {",
           "        internal sealed class Shape { internal string Part; internal short[] Ring, Fill; internal short[][] Edge; }",
           f"        internal const int Left = {round(left * 100)}, Right = {round(right * 100)}, Aft = {round(bottom * 100)}, Nose = {round(top * 100)};",
           f"        internal static readonly short[] Gear = {{ {ints(leg('GEAR_' + n + '_Unsprung') for n in ('Nose', 'Main_L', 'Main_R'))} }};     // nose, left, right",
           f"        internal static readonly short[] Canopy = {{ {ints(list(canopy.exterior.coords)[:-1])} }};",
           "        internal static readonly Shape[] Shapes =", "        {"]
    for name, ring, tris, edges in rows:
        out.append(f'            new Shape {{ Part = "{name}",')
        out.append(f"                Ring = new short[] {{ {ints(ring)} }},")
        out.append(f"                Fill = new short[] {{ {', '.join(map(str, tris))} }},")
        out.append("                Edge = new short[][] { " + ", ".join(f"new short[] {{ {ints(e)} }}" for e in edges) + " } },")
    out += ["        };", "    }", "}", ""]
    with open(target, "w", encoding="utf-8", newline="\n") as f:
        f.write("\n".join(out))
    print(f"{len(rows)} parts, {sum(len(r[1]) for r in rows)} points; {right - left:.2f} m wide, {top - bottom:.2f} m long -> {target}")
    print(" ".join(f"{r[0]}:{len(r[1])}" for r in rows))


main()
