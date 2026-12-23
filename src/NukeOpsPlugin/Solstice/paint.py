"""Solstice's paint, relief and gloss, drawn in metres on the shape of model.py. Needs numpy, scipy, Pillow and the Windows fonts.
  python paint.py   writes Solstice.png (colour), Solstice_N.png (relief, Unity's packed form) and Solstice_S.png (metal in red, gloss in alpha)."""
from pathlib import Path
import numpy as np
from PIL import Image, ImageDraw, ImageFont
from scipy.ndimage import gaussian_filter, zoom
import model as M
W, H = 4096, 2048; HB = int(H * M.SHELL_V); here = Path(__file__).parent; rng = np.random.default_rng(71)
F = lambda n, b=False: ImageFont.truetype('C:/Windows/Fonts/' + ('consolab.ttf' if b else 'bahnschrift.ttf'), n)
col = np.zeros((H, W, 3), np.float32); rough = np.full((H, W), .62, np.float32); metal = np.zeros((H, W), np.float32); high = np.zeros((H, W), np.float32)      # high: relief in metres
rgb = lambda h: np.array([int(h[i:i + 2], 16) for i in (1, 3, 5)], np.float32) / 255
SKIN, DARK, TAPE, LINE, GOLD, PALE, GLASS = map(rgb, ('#4b4f53', '#33363a', '#5b5f62', '#1b1d20', '#a08a60', '#a3a9a6', '#5c4313'))

# where every pixel of the body is: station u, angle a, distance s round the section from the right edge (a = 0) or the left edge, metres
u = (np.arange(W) + .5) / W; a = (1 - (np.arange(HB) + .5) / HB) * 360                # rows from the top of the sheet: a falls from 360 to 0
order = np.argsort(a); cu = np.linspace(0, 1, 257); arc = np.zeros((HB, 257)); aa = a[order]
P0 = M.surface(np.broadcast_to(cu, (HB, 257)), np.broadcast_to(aa[:, None], (HB, 257)))[0]; step = np.linalg.norm(np.diff(P0[..., :2], axis=0), axis=-1); arc[order] = np.concatenate([np.zeros((1, 257)), np.cumsum(step, 0)])
S = zoom(arc, (1, W / 257), order=1)[:, :W].astype(np.float32); half = S[np.argmin(abs(a - 180))]; whole = S.max(0); U = np.broadcast_to(u, (HB, W)).astype(np.float32); A = np.broadcast_to(a[:, None], (HB, W)).astype(np.float32); X = (U - .5) * M.L
PX = M.L / W; GIRTH = 1.5
aline = lambda d, w: np.clip((w / 2 - abs(d)) / PX + .5, 0, 1)
edge_d = np.minimum(np.minimum(S, abs(S - half)), whole - S)                                      # distance to the nearer side edge
upper = A <= 180; mid = np.where(upper, S - half / 2, S - (half + whole) / 2)                     # distance from the back line or belly line


def tooth(n): q = S / whole * n; return 2 * abs(q - np.floor(q + .5)) - .5                          # -.5 .. .5, n teeth round, closes at the seam


def lay(m, c, k=1.): col[:HB] += (np.asarray(c, np.float32) - col[:HB]) * (m * k)[..., None]
def put(arr, m, v): arr[:HB] += (v - arr[:HB]) * m
def zig(at, amp, n): sl = 2 * amp * n / whole; return (U - at) * M.L - amp * tooth(n), 1 / np.sqrt(1 + sl * sl)
def noise(sx, sy, amp): g = gaussian_filter(rng.standard_normal((HB // 2, W // 2)), (sy, sx), mode='wrap'); return zoom(g / g.std() * amp, 2, order=1).astype(np.float32)


col[:HB] = SKIN; lay(np.ones((HB, W), np.float32), SKIN)
tone = noise(60, 25, .010) + noise(6, 5, .006) + noise(90, 1.2, .006); rough[:HB] += noise(30, 18, .03) + noise(3, 3, .012)
JOINTS = ((.735, .11, 12), (.30, .11, 12))
bay = np.digitize(u, [.30, .735]); shade = np.array([-.012, .0, .010])[bay]; tone += shade
# nose cover and tail cone in the darker coat, with saw-tooth borders
d, k = zig(.80, .12, 12); nose = np.clip(d * k / PX + .5, 0, 1); d2, k2 = zig(.063, .07, 12); tail = np.clip(-d2 * k2 / PX + .5, 0, 1); dark = np.maximum(nose, tail)
lay(dark, DARK); put(rough, dark, .70); tipm = np.clip((U - .986) * M.L / PX, 0, 1); lay(tipm, rgb('#6a6d6e')); put(rough, tipm, .38); put(metal, tipm, .75)
# the coat's thicker strip along the side edge and beside the joints
strip = np.clip((.017 * np.clip(np.minimum((.768 - U) / .03, (U - .09) / .16), 0, 1) - edge_d) / PX + .5, 0, 1) * (U < .766) * (U > .092); lay(strip, TAPE, .75); put(rough, strip, .54); high[:HB] += strip * .00012
for at, amp, n in JOINTS:
    d, k = zig(at, amp, n); lay(aline(d * k, .030), TAPE, .55); lay(aline(d * k, .0030), LINE); high[:HB] -= aline(d * k, .0034) * .0012
    for off in (-.024, .024):                                                                     # flush fasteners on both sides of the joint
        run = S / whole * 96; s0 = np.round(run) / 96 * whole; q = s0 / whole * n; zz = amp * (2 * abs(q - np.floor(q + .5)) - .5); r = np.hypot((U - at) * M.L - zz - off, S - s0); f = np.clip((.0032 - r) / PX + .5, 0, 1); ring = aline(r - .0036, .0012); lay(f, TAPE, .5); lay(ring, LINE, .6); high[:HB] -= ring * .0003
d, k = zig(.782, .10, 12); lay(aline(d * k, .0052), GOLD, .8); put(rough, aline(d * k, .0052), .45)
d, k = zig(.80, .12, 12); lay(aline(d * k, .0022), LINE); high[:HB] -= aline(d * k, .0026) * .0009; d, k = zig(.063, .07, 12); lay(aline(d * k, .0022), LINE); high[:HB] -= aline(d * k, .0026) * .0009
# long seams on the body, back and belly
between = (U > .30) & (U < .735); run = np.zeros((HB, W), np.float32)
for at, amp, n in JOINTS: d, k = zig(at, amp, n); run = np.maximum(run, 0); between &= (d > 0) if at < .5 else (d < 0)
for off in (-.150, .150): m = aline(mid - off, .0024) * between; lay(m, LINE); high[:HB] -= m * .0008


def poly(cx, off, pts, top=True):
    """Signed distance (inside negative, roughly) to a convex panel: corners in metres about station cx and `off` from the back or belly line."""
    x, y = X - (cx - .5) * M.L, mid - off; out = np.full((HB, W), -9., np.float32); q = np.array(pts, float); area = sum(q[i][0] * q[i-1][1] - q[i-1][0] * q[i][1] for i in range(len(q)))
    for p0, p1 in zip(q, np.roll(q, -1, 0)): e = p1 - p0; e /= np.hypot(*e); out = np.maximum(out, np.sign(area) * -1 * ((x - p0[0]) * e[1] - (y - p0[1]) * e[0]) * -1 if False else (((x - p0[0]) * e[1] - (y - p0[1]) * e[0]) * (1 if area < 0 else -1)))
    return np.where(upper == top, out, 9.)


def panel(cx, off, pts, top=True, fill=None, k=.6, lift=0., screws=0):
    d = poly(cx, off, pts, top); inside = np.clip(-d / PX + .5, 0, 1)
    if fill is not None: lay(inside, fill, k)
    high[:HB] += inside * lift; ln = aline(d, .0022); lay(ln, LINE); high[:HB] -= ln * .0009
    if screws:
        q = np.array(pts, float); c = q.mean(0); q = c + (q - c) * (1 - .016 / np.hypot(*(q - c).T))[:, None]
        for p in q: r = np.hypot(X - (cx - .5) * M.L - p[0], mid - off - p[1]); r = np.where(upper == top, r, 9); f = np.clip((.0034 - r) / PX + .5, 0, 1); lay(f, LINE, .55); high[:HB] -= f * .0003


hexa = lambda lx, ly, c: [(-lx, 0), (-lx + c, -ly), (lx - c, -ly), (lx, 0), (lx - c, ly), (-lx + c, ly)]
panel(.515, 0, hexa(.62, .070, .11), True, DARK, .8, .0004, 1)                                    # strongback on the back, with two flush lugs
for cx in (.43, .60):
    x, y = X - (cx - .5) * M.L, np.where(upper, mid, 9); d = np.hypot(np.maximum(abs(x) - .040, 0), y) - .020; m = np.clip(-d / PX + .5, 0, 1); lay(m, LINE, .8); high[:HB] -= m * .004; put(rough, m, .8); r = aline(np.hypot(x, y * 1.0) - .012, .006); lay(r, rgb('#777b7c')); put(metal, r, .8); put(rough, r, .35); high[:HB] += r * .003
for cx in (.355, .69):
    for o in (-.235, .235): panel(cx, o, hexa(.075, .036, .024), True, None, 0, 0, 1)
panel(.40, 0, hexa(.13, .062, .045), False, None, 0, 0, 1); panel(.63, 0, hexa(.17, .062, .045), False, DARK, .35, 0, 1)
# seeker window under the nose: dark gold glass in a slim frame
win = [(-.105, -.036), (.075, -.026), (.115, 0), (.075, .026), (-.105, .036), (-.075, 0)]; d = poly(.895, 0, hexa(.115, .034, .045), False); m = np.clip(-d / PX + .5, 0, 1); fr = np.clip((.009 - d) / PX + .5, 0, 1); lay(fr, LINE, .7); lay(m, GLASS); put(metal, m, .85); put(rough, m, .10); high[:HB] -= m * .0006
# fin slots: dark slit in a slim frame, exactly where the fins come out
c, z0 = M.fin_plan(); us = np.linspace(M.FIN['back'] - .012, M.FIN['front'] + .008, 60)
for phi in M.ANGLES:
    an = M.reach(us, phi)[:, 1]; path = np.interp(u, us, np.polyval(np.polyfit(us, an, 5), us)); row = np.clip(np.searchsorted(a[::-1], path), 1, HB - 1); k = np.arange(W); lo, hi = a[::-1][row - 1], a[::-1][row]; f = np.clip((path - lo) / (hi - lo), 0, 1); sc = S[HB - row, k] * (1 - f) + S[HB - 1 - row, k] * f; d = np.maximum(abs(S - sc) - .0088, abs(U - (M.FIN['back'] + M.FIN['front']) / 2) * M.L - (c / 2 + .012))
    fr = np.clip((.016 - d) / PX + .5, 0, 1); lay(fr, TAPE, .55); ln = aline(d - .016, .0018); lay(ln, LINE, .8); high[:HB] -= ln * .0006; m = np.clip(-d / PX + .5, 0, 1); lay(m, rgb('#0c0d0e')); put(rough, m, .95); high[:HB] -= m * .003


def label(text, size, cx, side, off, colour, k=.9, moon=False, font=None):
    """Lettering on the right (+1) or left (-1) flank, upright and readable from outside; off: distance above the side edge; size: letter height in metres."""
    f = font or F(160); box = f.getbbox(text); pad = 230 if moon else 10; im = Image.new('L', (box[2] + pad + 20, 260)); g = Image.new('L', im.size); d = ImageDraw.Draw(im); d.text((pad, 130), text, font=f, fill=255, anchor='lm')
    if moon: q = ImageDraw.Draw(g); q.ellipse((10, 40, 190, 220), fill=255); q.ellipse((44, 34, 206, 196), fill=0)
    caph = f.getbbox('H')[3] - f.getbbox('H')[1]; mpp = size / caph; w = im.width * mpp; x = (X - (cx - .5) * M.L) * side; e = (S if side > 0 else half - S) - off
    ok = upper & (abs(x) < w / 2) & (abs(e) < 130 * mpp); from scipy.ndimage import map_coordinates as mc; blur = max(.5, PX / mpp / 2)
    for src, cl in ((im, colour), (g, GOLD)):
        m = np.zeros((HB, W), np.float32); m[ok] = mc(gaussian_filter(np.asarray(src, np.float32) / 255, blur * .8), [130 - e[ok] / mpp, (x[ok] + w / 2) / mpp], order=1); lay(np.clip(m, 0, 1), cl, k)


for side in (1, -1):
    label('S O L S T I C E', .046, .55, side, .150, PALE, .85, True); label('01', .030, .648 if side > 0 else .452, side, .150, GOLD, .8, font=F(160, True))
    label('NO STEP', .0135, .255, side, .075, PALE, .45); label('LIFT HERE', .0135, .515, side, .262, PALE, .4); label('FIN SLOT  KEEP CLEAR', .0115, .245 if side > 0 else .245, side, .045, PALE, .4); label('HW-SOL-01   WHOLE BAY ONLY', .0115, .70, side, .070, PALE, .4)
col[:HB] += tone[..., None]
# wear: slightly polished front edges, darker grooves
polish = np.clip((U - .90) / .09, 0, 1) * .10; rough[:HB] -= polish; occ = gaussian_filter(np.clip(-high[:HB] / .001, 0, 1), 3, mode=('wrap', 'nearest')); col[:HB] *= (1 - .28 * occ)[..., None]

# fin and tail cap
x0, y0 = M.FIN_BOX; col[HB:] = DARK; fx, fy = (np.arange(W) - x0) / M.FIN_PX, (y0 + 460 - np.arange(HB, H)) / M.FIN_PX; FX, FY = np.meshgrid(fx, fy); reg = np.arange(W)[None] < 1180
g = gaussian_filter(rng.standard_normal((H - HB, W)), 8); g /= g.std(); col[HB:] += (g * .008)[..., None]; fl = lambda m, cl, k=1.: col[HB:].__iadd__((np.asarray(cl, np.float32) - col[HB:]) * (np.where(reg, m, 0) * k)[..., None])
top = .15 - .03 * 0 + M.FIN['tip']; T = np.clip((FY - .15) / M.FIN['tip'], 0, 1); le = c + (c - M.FIN['sweep'] - c) * T; te = (c - M.FIN['sweep'] - M.FIN['tipc']) * T; chord = le - te; q = (FX - te) / chord
fl(np.clip((abs(q - .5) - .40) * 60, 0, 1), TAPE, .6); lnm = aline((q - .09) * chord, .002) + aline((q - .91) * chord, .002); fl(np.clip(lnm, 0, 1), LINE); fl(aline(FY - .15 - .165, .0022), LINE); fl(aline((q - .62) * chord, .0022) * (FY > .16) * (FY < .315), LINE); high[HB:] -= np.where(reg, np.clip(lnm, 0, 1) + aline(FY - .315, .0022), 0) * .0007
cx, cy = (M.CAP_BOX[0] + 220 - np.arange(W)) / M.CAP_PX, (M.CAP_BOX[1] - np.arange(HB, H)) / M.CAP_PX; CX, CY = np.meshgrid(cx, cy); capr = np.arange(W)[None] >= 1180; R = np.hypot(CX, CY); cap = lambda m, cl, k=1.: col[HB:].__iadd__((np.asarray(cl, np.float32) - col[HB:]) * (np.where(capr, m, 0) * k)[..., None])
cap(np.clip((R - .088) / .001, 0, 1) * 1., rgb('#5d6062')); cap(aline(R - .058, .003), LINE); cap(aline(R - .020, .002), LINE)
for i in range(8): t = np.pi * (i + .5) / 4; m = np.clip((.004 - np.hypot(CX - .073 * np.cos(t), CY - .073 * np.sin(t))) / .0008, 0, 1); cap(m, rgb('#707476')); high[HB:] -= np.where(capr, m, 0) * .0004
rough[HB:] = .66 + (g * .015)

# relief to normals. Texture right = tail to nose; texture up = growing angle. Metres per pixel differ along and round.
hb = gaussian_filter(high, .6); dy = np.empty((H, W), np.float32); dy[:HB] = np.maximum(-np.gradient(S, axis=0), .00012); dy[HB:] = 1 / M.FIN_PX; dx = np.full((H, W), PX, np.float32); dx[HB:] = 1 / M.FIN_PX
gx = np.zeros_like(hb); gx[:, 1:-1] = (hb[:, 2:] - hb[:, :-2]) / 2; gx /= dx; gy = np.zeros_like(hb); gy[1:-1] = (hb[:-2] - hb[2:]) / 2; gy /= dy; gx, gy = np.clip(gx, -1.2, 1.2), np.clip(gy, -1.2, 1.2); n = 1 / np.sqrt(1 + gx**2 + gy**2)
b8 = lambda x: (np.clip(x, 0, 1) * 255 + .5).astype(np.uint8); nx, ny = b8(.5 - gx * n / 2), b8(.5 - gy * n / 2); one = np.full((H, W), 255, np.uint8)
Image.fromarray(b8(col)).save(here / 'Solstice.png'); Image.fromarray(np.stack([one, ny, ny, nx], -1), 'RGBA').save(here / 'Solstice_N.png')
m8 = b8(metal); Image.fromarray(np.stack([m8, m8, m8, b8(1 - rough)], -1), 'RGBA').save(here / 'Solstice_S.png')
print({p.name: p.stat().st_size // 1024 for p in here.glob('Solstice*')}, 'girth', whole.max().round(3))
