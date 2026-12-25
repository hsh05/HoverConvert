import sys, os, wave, struct, math
import numpy as np
from PIL import Image, ImageFilter
out = sys.argv[1]; os.makedirs(out, exist_ok=True)

def scene(name, top, bottom, hills, sun, seed, w=1800, h=1200):
    rng = np.random.default_rng(seed)
    t = np.linspace(0, 1, h)[:, None, None]
    img = np.broadcast_to(np.array(top) * (1 - t) + np.array(bottom) * t, (h, w, 3)).copy()
    yy, xx = np.mgrid[0:h, 0:w]
    d = np.hypot(xx - sun[0] * w, yy - sun[1] * h)
    glow = np.exp(-d / 260)[..., None] * .7
    img = img * (1 - glow) + np.array([255, 244, 214]) * glow
    img[d < 75] = [255, 248, 228]
    x = np.arange(w) / w
    for i, c in enumerate(hills):
        y = .5 + i * .13 + sum(rng.uniform(.3, 1) * .07 / k * np.sin(2 * math.pi * k * 1.3 * x + rng.uniform(0, 6.3)) for k in (1, 2, 3, 5, 9))
        img[yy > y[None, :] * h] = c
    img += rng.normal(0, 2.5, img.shape)
    Image.fromarray(img.clip(0, 255).astype('uint8')).filter(ImageFilter.GaussianBlur(.8)).save(os.path.join(out, name))

scene('Mountains.png', (62, 98, 160), (250, 190, 150), [(120, 116, 160), (82, 84, 130), (48, 56, 96), (24, 32, 60)], (.68, .36), 3)
scene('Forest.png', (120, 180, 200), (226, 240, 220), [(130, 176, 150), (84, 140, 110), (44, 100, 76), (20, 60, 48)], (.3, .25), 8)
scene('Desert.png', (240, 150, 100), (255, 220, 160), [(226, 150, 96), (200, 116, 70), (160, 80, 52), (110, 50, 40)], (.5, .4), 14)
scene('Lake.png', (40, 60, 120), (150, 170, 220), [(90, 110, 170), (60, 80, 140), (36, 54, 104), (18, 28, 64)], (.75, .22), 21)

from reportlab.lib.pagesizes import A4
from reportlab.platypus import SimpleDocTemplate, Paragraph, Spacer, Table, TableStyle, Image as RI
from reportlab.lib.styles import getSampleStyleSheet
from reportlab.lib import colors
s = getSampleStyleSheet()
text = 'This sample report exists to show a conversion. It has headings, paragraphs, a picture and a table. '
SimpleDocTemplate(os.path.join(out, 'Report.pdf'), pagesize=A4).build([
    Paragraph('Trail report', s['Title']), Paragraph(text * 3, s['BodyText']), Spacer(1, 12),
    RI(os.path.join(out, 'Mountains.png'), 420, 280), Spacer(1, 12), Paragraph('Distances', s['Heading2']),
    Table([['Trail', 'Length', 'Climb'], ['Ridge', '12 km', '640 m'], ['Forest', '8 km', '210 m'], ['Lake', '5 km', '90 m']],
          colWidths=140, style=TableStyle([('GRID', (0, 0), (-1, -1), .5, colors.grey), ('BACKGROUND', (0, 0), (-1, 0), colors.lightblue)]))])
import docx
d = docx.Document(); d.add_heading('Packing list'); d.add_paragraph(text * 2); d.save(os.path.join(out, 'Packing list.docx'))
open(os.path.join(out, 'Notes.md'), 'w').write('# Notes\n\n- Start early\n- Bring water\n')
