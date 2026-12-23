"""Loadout icon in the game's style: white outline on black, 512 x 256, seen from above with the fins out. Drawn from model.py, so it follows the shape.
  python icon.py   writes Solstice_Icon.png"""
import numpy as np
from PIL import Image, ImageDraw
from model import table, reach, L, FIN, ANGLES
K = 4; W, H = 512 * K, 256 * K; S = 484 * K / L; img = Image.new('L', (W, H), 0); d = ImageDraw.Draw(img)
def pts(x, y): return list(zip(W / 2 - (np.asarray(x) - .5) * L * S, H / 2 - np.asarray(y) * S))      # nose to the left, as the game's icons
def line(x, y, w=2.0): d.line(pts(x, y), fill=255, width=round(w * K), joint='curve')
c = np.cos(ANGLES[0]); r0, r1 = (reach(np.array([FIN[k]]), ANGLES[0])[0, 0] for k in ('back', 'front')); R = r1 + FIN['tip']
ft = FIN['front'] - FIN['sweep'] / L; bt = ft - FIN['tipc'] / L
for s in (1, -1): line([FIN['front'], ft, bt, FIN['back']], [s * r1 * c * .8, s * R * c, s * R * c, s * r0 * c * .8])
u = np.linspace(0, 1, 400); w = table(u)[:, 0]; ring = pts(np.r_[u, u[::-1]], np.r_[w, -w[::-1]]); d.polygon(ring, fill=0); d.line(ring + ring[:2], fill=255, width=2 * K, joint='curve')
q = lambda x: float(table(x)[0, 0])
line([.03, .03], [q(.03), -q(.03)])
for x in (.80, .815, .30): line([x, x], [q(x), -q(x)])
line([.815, .885, .815], [q(.815) * .55, 0, -q(.815) * .55], 1.5)                              # saw-tooth joint of the nose
line([.42, .72, .74, .72, .42, .40, .42], [.06, .06, 0, -.06, -.06, 0, .06], 1.5)              # carrying panel on the back
img.resize((512, 256), Image.LANCZOS).convert('RGBA').save('Solstice_Icon.png'); print('Solstice_Icon.png')
