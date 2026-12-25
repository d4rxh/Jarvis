# Draws JARVIS's own icon: nine curved leaves around a light, the original Aperture. Needs Pillow. Writes assets/jarvis.ico.
import math, os
from PIL import Image, ImageDraw, ImageFilter
N = 1024; C = N / 2
im = Image.new('RGBA', (N, N), (0, 0, 0, 0)); d = ImageDraw.Draw(im)
d.ellipse((24, 24, N - 24, N - 24), fill=(8, 14, 24, 255)); d.ellipse((40, 40, N - 40, N - 40), outline=(70, 170, 245, 255), width=26)
leaves = Image.new('RGBA', (N, N), (0, 0, 0, 0)); l = ImageDraw.Draw(leaves)
for k in range(9):
    a = k * 2 * math.pi / 9; edge = []; back = []
    for i in range(41):
        t = i / 40; r = 170 + 240 * t; edge.append((C + r * math.cos(a + 1.05 * t), C + r * math.sin(a + 1.05 * t))); back.append((C + r * math.cos(a + .50 + .78 * t), C + r * math.sin(a + .50 + .78 * t)))
    s = k / 9; l.polygon(edge + back[::-1], fill=(int(34 + 26 * s), int(104 + 60 * s), int(176 + 60 * s), 255)); l.line(edge, fill=(170, 228, 255, 255), width=9)
im.alpha_composite(leaves); glow = Image.new('RGBA', (N, N), (0, 0, 0, 0)); g = ImageDraw.Draw(glow); g.ellipse((C - 130, C - 130, C + 130, C + 130), fill=(120, 215, 255, 255)); im.alpha_composite(glow.filter(ImageFilter.GaussianBlur(46))); ImageDraw.Draw(im).ellipse((C - 92, C - 92, C + 92, C + 92), fill=(232, 248, 255, 255))
out = os.path.join(os.path.dirname(__file__), '..', 'assets', 'jarvis.ico'); sizes = [256, 128, 64, 48, 32, 24, 16]; im.resize((256, 256), Image.LANCZOS).save(out, sizes=[(s, s) for s in sizes]); print('wrote', os.path.abspath(out))
