"""Solstice's shape: smooth body with a sharp side edge, four fins that slide out of slots (director, 2026-12-23: "smooth with the sharp edge is the best").
  python model.py   writes Solstice.bin: vertices (position, normal, uv, way the vertex moves when the fins come out), then triangles. Metres, x right, y up, z forward (Unity).
paint.py imports the same functions, so paint and shape cannot drift apart. Needs numpy."""
import struct
from pathlib import Path
import numpy as np

L, P = 4.30, 2.35                                   # length; section power: side edge about 50 degrees either way
#            station  half width  top    bottom      (0 = tail, 1 = nose)
ROWS = np.array([(0, .120, .100, .100), (.03, .150, .128, .128), (.20, .245, .200, .190), (.38, .285, .225, .215), (.62, .285, .225, .215), (.80, .225, .175, .165), (.93, .105, .080, .072), (1, .012, .010, .010)])
SHELL_V = .75                                       # share of the paint sheet's height for the body; the rest: fin and tail cap
ANGLES = np.radians([28, 152, 208, 332])            # directions of the fins, nose-on
FIN = dict(back=.045, front=.215, tip=.215, sweep=.27, tipc=.26, root=.013, end=.006)      # stations of the root, reach beyond the body at the front, tip chord, thicknesses
FIN_BOX, FIN_PX = (24, 1560), 1350.                 # corner on the 4096 x 2048 sheet (from the top left), pixels per metre
CAP_BOX, CAP_PX = (1300, 1800), 1500.


def table(x):
    """Half width, top, bottom at stations x: monotone cubic through ROWS."""
    x = np.atleast_1d(np.asarray(x, float)); u, r = ROWS[:, 0], ROWS[:, 1:]; h = np.diff(u); d = np.diff(r, axis=0) / h[:, None]
    m = np.zeros_like(r); m[0], m[-1] = d[0], d[-1]; a, b = d[:-1], d[1:]; s = a * b > 0; m[1:-1][s] = 2 * a[s] * b[s] / (a[s] + b[s])
    i = np.clip(np.searchsorted(u, x, side='right') - 1, 0, len(u) - 2); t = ((x - u[i]) / h[i])[:, None]; k = h[i][:, None]
    return (2*t**3 - 3*t**2 + 1) * r[i] + (t**3 - 2*t**2 + t) * k * m[i] + (-2*t**3 + 3*t**2) * r[i+1] + (t**3 - t**2) * k * m[i+1]


def surface(u, a):
    """Point and outward normal; a in degrees round the section: 0 right edge, 90 top, 180 left edge, 270 bottom."""
    u, a = np.broadcast_arrays(np.asarray(u, float), np.asarray(a, float)); q = u.ravel(); w, t, b = table(q).T; e = 5e-4; q0, q1 = np.clip(q - e, 0, 1), np.clip(q + e, 0, 1); dw, dt, db = ((table(q1) - table(q0)) / (q1 - q0)[:, None]).T
    c = np.cos(np.radians(a.ravel())); up = np.sin(np.radians(a.ravel())) >= -1e-9; up &= a.ravel() <= 180; g, gc = 1 - abs(c) ** P, P * abs(c) ** (P - 1) * np.sign(c)
    h, dh = np.where(up, t, b), np.where(up, dt, db); s = np.where(up, 1, -1)
    p = np.stack([w * c, s * h * g, (q - .5) * L], 1); around = np.stack([w, -s * h * gc, 0 * w], 1); along = np.stack([dw * c, s * dh * g, np.full_like(q, L)], 1)
    n = np.cross(around, along); n *= np.where((n[:, 1] * s) < 0, -1, 1)[:, None]; n /= np.linalg.norm(n, axis=1, keepdims=True)
    return p.reshape(*u.shape, 3), n.reshape(*u.shape, 3)


def reach(u, phi):
    """Distance from the axis to the skin in direction phi, and the angle a there."""
    a = np.linspace(0, 360, 14401) if np.ndim(phi) == 0 else None; w, t, b = table(u).T; c = np.cos(np.radians(a)); s = np.where(a <= 180, 1, -1); out = []
    for wi, ti, bi in zip(w, t, b):
        y = s * np.where(a <= 180, ti, bi) * (1 - abs(c) ** P); ang = np.arctan2(y, wi * c); i = np.argmin(abs(np.angle(np.exp(1j * (ang - phi))))); out.append((np.hypot(wi * c[i], y[i]), a[i]))
    return np.array(out)


class Sheet:
    def __init__(s): s.v, s.n, s.t, s.m, s.f = [], [], [], [], []
    def add(s, p, n, t, f, move=None):
        k = sum(map(len, s.v)); p = np.asarray(p, float); n = np.broadcast_to(np.asarray(n, float), p.shape); f = np.asarray(f, int); q = p[f]; g = np.cross(q[:, 1] - q[:, 0], q[:, 2] - q[:, 0]); keep = np.linalg.norm(g, axis=1) > 1e-10; f, g = f[keep], g[keep]
        turn = (g * n[f].mean(1)).sum(1) < 0; f[turn] = f[turn][:, ::-1]
        s.v.append(p); s.n.append(n); s.t.append(np.asarray(t, float)); s.f.append(f + k); s.m.append(np.zeros_like(p) if move is None else np.broadcast_to(np.asarray(move, float), p.shape))
    def done(s): return [np.concatenate(x) for x in (s.v, s.n, s.t, s.m, s.f)]


def grid(r, c): i, j = np.meshgrid(np.arange(r - 1), np.arange(c - 1), indexing='ij'); a = (i * c + j).ravel(); return np.concatenate([np.stack([a, a + 1, a + c + 1], 1), np.stack([a, a + c + 1, a + c], 1)])


def body(s):
    u = np.unique(np.concatenate([np.linspace(0, .06, 7), np.linspace(.06, .90, 43), 1 - np.linspace(0, .1 ** .5, 14) ** 2]))
    for a0, a1 in ((0, 180), (180, 360)):                                             # two halves: the side edge stays sharp
        a = a0 + 90 * (1 - np.cos(np.linspace(0, np.pi, 41))) * (a1 - a0) / 180; a = .5 * a + .5 * np.linspace(a0, a1, 41); U, A = np.meshgrid(u, a, indexing='ij')
        p, n = surface(U, np.clip(A, a0 + (1e-6 if a0 else 0), a1)); s.add(p.reshape(-1, 3), n.reshape(-1, 3), np.stack([U, 1 - SHELL_V + A / 360 * SHELL_V], -1).reshape(-1, 2), grid(len(u), 41))
    a = np.concatenate([np.linspace(0, 180, 41), np.linspace(180, 360, 41)[1:]]); e, _ = surface(np.ones_like(a), a); z = e[0, 2]                                    # rounded tip
    p = np.concatenate([e * [k, k, 0] + [0, 0, z + .009 * d] for k, d in ((1, 0), (.8, .6), (.45, .9), (0, 1))]); n = np.concatenate([surface(np.ones_like(a), a)[1] * (1 - q) + np.array([0, 0, 1]) * q for q in (0, .5, .85, 1)]); n /= np.linalg.norm(n, axis=1, keepdims=True)
    s.add(p, n, np.stack([np.full(len(p), .9985), np.tile(1 - SHELL_V + a / 360 * SHELL_V, 4)], 1), grid(4, len(a)))
    e, en = surface(np.zeros_like(a), a); z = e[0, 2]; uv = lambda q: np.stack([(CAP_BOX[0] + 220 + q[:, 0] * CAP_PX) / 4096, 1 - (CAP_BOX[1] + 0 - q[:, 1] * CAP_PX) / 2048], 1)        # tail: rim, step, dished cover
    ring = lambda k, d: e * [k, k, 0] + [0, 0, z + d]
    q = np.concatenate([ring(1, 0), ring(.88, 0)]); s.add(q, [0, 0, -1], uv(q), grid(2, len(a)))
    q = np.concatenate([ring(.88, 0), ring(.84, .030)]); s.add(q, np.tile(-en * [1, 1, 0] / np.linalg.norm(en[:, :2], axis=1)[:, None], (2, 1)), uv(q), grid(2, len(a)))
    q = np.concatenate([ring(.84, .030), ring(.45, .018), ring(0, .014)]); s.add(q, [0, 0, -1], uv(q), grid(3, len(a)))


def fin_plan():
    """Fin outline: stations along the root, skin distance there, tip distance, tip stations; the slide that hides it."""
    c = (FIN['front'] - FIN['back']) * L; return c, (FIN['back'] - .5) * L


def fins(s):
    c, z0 = fin_plan(); box = []
    for phi in ANGLES:
        d = np.array([np.cos(phi), np.sin(phi), 0]); side = np.array([-np.sin(phi), np.cos(phi), 0]); rf = reach([FIN['front']], phi)[0, 0]; tip = rf * .97 + FIN['tip']
        k = np.array([0, .09, .5, .91, 1]); zr = k * c; zt = c - FIN['sweep'] - FIN['tipc'] + k * FIN['tipc']; low = np.interp(zr, np.linspace(0, c, 24), reach(np.linspace(FIN['back'], FIN['front'], 24), phi)[:, 0]) - .010
        T = np.linspace(0, 1, 5); r = low + (tip - low) * T[:, None]; z = zr + (zt - zr) * T[:, None]; th = (FIN['root'] + (FIN['end'] - FIN['root']) * T)[:, None] * np.array([.12, 1, 1, 1, .12]) / 2
        zz = np.linspace(zt[0], zt[-1], 30); hide = tip - reach((z0 + zz) / L + .5, phi)[:, 0].min() + .004
        inner = low[:, None] * 0 + (low - hide)[:, None]; r2 = r - hide; other = np.where(r2 < 0, np.interp(z.ravel(), np.linspace(0, c, 24), reach(np.linspace(FIN['back'], FIN['front'], 24), phi + np.pi)[:, 0]).reshape(z.shape), 9)
        skin = np.interp(z.ravel(), np.linspace(0, c, 60), reach(np.linspace(FIN['back'], FIN['front'], 60), phi)[:, 0]).reshape(z.shape); assert (r2 < skin - .003).all() and (-r2 < other - .003).all(), ('fin shows when folded', (skin - r2).min(), (other + r2).min())
        at = lambda r, z, t: d * np.ravel(r)[:, None] + side * np.ravel(t)[:, None] + np.array([0, 0, 1.]) * (z0 + np.ravel(z))[:, None]
        uv = np.stack([(FIN_BOX[0] + z.ravel() * FIN_PX) / 4096, 1 - (FIN_BOX[1] + 460 - (r.ravel() - (rf - .15)) * FIN_PX) / 2048], 1); move = d * hide; box.append((r.min() - rf + .15, r.max() - rf + .15, hide, tip))
        for sg in (1, -1):
            p = at(r, z, sg * th); q = p.reshape(5, 5, 3); n = np.zeros_like(q)
            for j0, j1 in ((0, 1), (1, 3), (3, 4)):                                   # bevels and the flat, each with its own edge
                b = q[:, j0:j1 + 1]; e1, e2 = b[:, -1:] - b[:, :1], b[-1:] - b[:1]; m = np.cross(np.broadcast_to(e1, b.shape), np.broadcast_to(e2, b.shape)); m *= np.sign((m * side * sg).sum(-1, keepdims=True)); m /= np.linalg.norm(m, axis=-1, keepdims=True)
                i = np.arange(25).reshape(5, 5)[:, j0:j1 + 1].ravel(); s.add(b.reshape(-1, 3) - move, m.reshape(-1, 3), uv[i], grid(5, j1 - j0 + 1), move)
        for i0, nr in ((0, np.array([0, 0, -1.])), (4, np.array([0, 0, 1.]))):         # trailing and leading edge
            p = np.concatenate([at(r[:, i0], z[:, i0], th[:, i0]), at(r[:, i0], z[:, i0], -th[:, i0])]); i = np.arange(25).reshape(5, 5)[:, i0]; s.add(p - move, nr, np.tile(uv[i], (2, 1)), grid(2, 5), move)
        p = np.concatenate([at(r[4], z[4], th[4]), at(r[4], z[4], -th[4])]); s.add(p - move, d, np.tile(uv[20:], (2, 1)), grid(2, 5), move)
    return box


def build():
    s = Sheet(); body(s); box = fins(s); return (*s.done(), box)


if __name__ == '__main__':
    v, n, t, m, f, box = build(); assert np.isfinite(v).all() and np.isfinite(n).all() and abs(np.linalg.norm(n, axis=1) - 1).max() < 1e-3 and (t >= 0).all() and (t <= 1).all() and len(v) < 65536
    Path(__file__).with_name('Solstice.bin').write_bytes(struct.pack('<ii', len(v), 3 * len(f)) + np.concatenate([v, n, t, m], 1).astype('<f4').tobytes() + f.astype('<i4').tobytes())
    print(len(v), 'vertices', len(f), 'triangles; in the bay', np.ptp(v, 0).round(3), 'fins out', np.ptp(v + m, 0).round(3)); print('fin box, slide, tip', np.round(box, 3).tolist())
