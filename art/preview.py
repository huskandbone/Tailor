# A picture of roughly what Tailor's window looks like, put together from the real art and fonts (not a screenshot:
# the game draws the real thing). For looking at the art in place.  python3 art/preview.py out.png
import os, sys
from PIL import Image, ImageDraw, ImageFont
HERE = os.path.dirname(os.path.abspath(__file__)); A = os.path.join(HERE, '..', 'Tailor', 'Assets')
sys.path.insert(0, HERE)
import icons as IC
S = 2
W, H = 1060 * S, 800 * S
def rgb(h, a=255): return ((h >> 16) & 255, (h >> 8) & 255, h & 255, a)
GOLD, BRIGHT, ACCENT, MINT, PEACH, CREAM, MUTED = 0xFFD98F, 0xC3B1FF, 0x8466F0, 0x8FF0C4, 0xFFC58F, 0xF5F2FF, 0xA8A2C6
NIGHT, NIGHTL, FRAME = 0x191630, 0x231F40, 0x332C58
img = Image.new('RGBA', (W, H), rgb(0x0E0C1E))
font = lambda px: ImageFont.truetype(os.path.join(A, 'Nunito.ttf'), int(px * S))
F, FS, FT = font(18), font(15.5), ImageFont.truetype(os.path.join(A, 'Fredoka.ttf'), 34 * S)
sheet = Image.open(os.path.join(A, 'icons.png')); names = list(IC.ICONS)

def layer():
    return Image.new('RGBA', (W, H), (0, 0, 0, 0))
def rrect(x0, y0, x1, y1, r, fill, outline=None, width=1):
    global img
    l = layer(); ImageDraw.Draw(l).rounded_rectangle([x0 * S, y0 * S, x1 * S, y1 * S], r * S, fill=fill, outline=outline, width=width * S)
    img = Image.alpha_composite(img, l)
def text(x, y, t, col=CREAM, f=None, a=255):
    ImageDraw.Draw(img).text((x * S, y * S), t, font=f or F, fill=rgb(col, a))
def tw(t, f=None): return ImageDraw.Draw(img).textlength(t, font=f or F) / S
def icon(name, x, y, size, alpha=1.0):
    global img
    i = names.index(name)
    cell = sheet.crop((i % 8 * 96, i // 8 * 96, i % 8 * 96 + 96, i // 8 * 96 + 96)).resize((int(size * S), int(size * S)), Image.LANCZOS)
    if alpha < 1: cell.putalpha(cell.getchannel('A').point(lambda v: int(v * alpha)))
    l = layer(); l.alpha_composite(cell, (int(x * S), int(y * S))); img = Image.alpha_composite(img, l)
def stitch(x0, y0, x1, y1, col=GOLD, a=230):
    d = ImageDraw.Draw(img); dash, gap = 5, 4
    if y0 == y1:
        t = x0
        while t < x1: d.line([t * S, y0 * S, min(x1, t + dash) * S, y0 * S], fill=rgb(col, a), width=int(1.6 * S)); t += dash + gap
    else:
        t = y0
        while t < y1: d.line([x0 * S, t * S, x0 * S, min(y1, t + dash) * S], fill=rgb(col, a), width=int(1.6 * S)); t += dash + gap
def stitchbox(x0, y0, x1, y1, inset=3.5, c=6):
    stitch(x0 + inset + c, y0 + inset, x1 - inset - c, y0 + inset); stitch(x0 + inset + c, y1 - inset, x1 - inset - c, y1 - inset)
    stitch(x0 + inset, y0 + inset + c, x0 + inset, y1 - inset - c); stitch(x1 - inset, y0 + inset + c, x1 - inset, y1 - inset - c)
def button(x, y, label, ic=None, fill=FRAME, col=CREAM, h=28, padx=10, r=10, sel=False, big=False):
    isz = 21 if ic else 0
    w = padx * 2 + isz + (6 if ic and label else 0) + tw(label)
    rrect(x, y, x + w, y + h, r, rgb(fill))
    if ic: icon(ic, x + padx, y + (h - isz) / 2, isz)
    text(x + padx + isz + (6 if ic and label else 0), y + (h - 22) / 2 - 1, label, col)
    if sel or big: stitchbox(x, y, x + w, y + h, 2.5 if not big else 3, 7)
    return x + w
def check(x, y, label, on=True):
    rrect(x, y, x + 28, y + 28, 8, rgb(FRAME))
    if on: icon('Star', x + 2, y + 2, 24)
    text(x + 36, y + 2, label); return x + 36 + tw(label)
def section(x, y, ic, title, right):
    icon(ic, x, y - 2, 25); text(x + 32, y, title); stitch(x + 42 + tw(title), y + 13, right, y + 13, GOLD, 120)
def slider(x, y, w, t, label):
    rrect(x, y, x + w, y + 28, 10, rgb(FRAME)); cx = x + 2 + 6 + (w - 16) * t
    rrect(x + 1, y + 1, cx, y + 27, 10, rgb(ACCENT, 110))
    d = ImageDraw.Draw(img); d.line([cx * S, (y + 2) * S, cx * S, (y + 27) * S], fill=rgb(CREAM, 230), width=int(1.6 * S))
    d.ellipse([(cx - 3.6) * S, (y - 2.1) * S, (cx + 3.6) * S, (y + 5.1) * S], fill=rgb(GOLD))
    text(x + w / 2 - tw(label) / 2, y + 2, label)

# the window
rrect(0, 0, 1060, 800, 12, rgb(NIGHT), rgb(BRIGHT, 70))
rrect(0, 0, 1060, 30, 12, rgb(0x4B3CA6)); rrect(0, 16, 1060, 30, 0, rgb(0x4B3CA6)); text(14, 3, 'Tailor', CREAM, FS)
x0, x1 = 12, 1048
# banner
ban = Image.open(os.path.join(A, 'banner.png')); bh = 76; full = bh * 9 * (1 - 760 / 1440)
left = ban.crop((0, 0, 760, 160)).resize((int((x1 - x0 - full) * S), bh * S), Image.LANCZOS)
right = ban.crop((760, 0, 1440, 160)).resize((int(full * S), bh * S), Image.LANCZOS)
strip = Image.new('RGBA', (int((x1 - x0) * S), bh * S)); strip.paste(left, (0, 0)); strip.paste(right, (left.size[0], 0))
mask = Image.new('L', strip.size, 0); ImageDraw.Draw(mask).rounded_rectangle([0, 0, strip.size[0] - 1, strip.size[1] - 1], 14 * S, fill=255)
l = layer(); l.paste(strip, (x0 * S, 40 * S), mask); img = Image.alpha_composite(img, l)
for sx, sy, sz, a, n in [(210, 52, 12, .9, 'Sparkle'), (290, 86, 9, .6, 'Star'), (372, 58, 14, .8, 'Sparkle'), (452, 92, 9, .7, 'Star'), (520, 56, 11, .5, 'Sparkle'), (585, 84, 12, .9, 'Star')]:
    icon(n, sx, sy, sz, a)
text(32, 47 + 3, 'Tailor', 0x120E3A, FT, 150); text(30, 47, 'Tailor', 0xFFFFFF, FT); icon('Star', 30 + tw('Tailor', FT) + 6, 52, 18)
text(30, 88, 'fit, fix and style everything you wear', 0xE4DCFF)
y = 126
icon('Check', x0, y, 21); text(x0 + 27, y - 1, 'Body: your YAS body - chest, legs, hands and feet')
# main tabs
y = 160; x = x0
for label, ic, on in [('Dress up', 'Hanger', True), ('My body', 'Mannequin', False), ('Physics', 'Jelly', False), ('Backups', 'Clock', False)]:
    nx = button(x, y, label, ic, ACCENT if on else FRAME, 0xFFFFFF if on else MUTED, h=30, padx=13, r=15)
    if on: stitch(x + 12, y + 33, nx - 12, y + 33)
    x = nx + 6
# outfit panel
py = 204
rrect(x0, py, x0 + 256, 788, 10, rgb(NIGHTL, 220), rgb(BRIGHT, 66))
for sx, sy, sz, a, n in [(40, 420, 12, .16, 'Sparkle'), (200, 510, 10, .14, 'Star'), (120, 640, 13, .16, 'Sparkle'), (220, 330, 9, .13, 'Star')]:
    icon(n, x0 + sx, sy, sz, a)
icon('Hanger', x0 + 12, py + 12, 21); text(x0 + 40, py + 11, 'Your outfit'); icon('Refresh', x0 + 222, py + 12, 20)
cy = py + 46
def card(slot, mod, ic, tags=(), open_=False):
    global cy
    rrect(x0 + 12, cy, x0 + 244, cy + 58, 11, rgb(ACCENT, 107) if open_ else rgb(BRIGHT, 18))
    if open_: stitchbox(x0 + 12, cy, x0 + 244, cy + 58, 3.5, 8)
    ImageDraw.Draw(img).ellipse([(x0 + 20) * S, (cy + 9) * S, (x0 + 60) * S, (cy + 49) * S], fill=rgb(NIGHT, 130))
    icon(ic, x0 + 25, cy + 14, 30)
    text(x0 + 70, cy + 7, slot); text(x0 + 70, cy + 29, mod, MUTED, FS)
    rx = x0 + 236
    for t, bg, fg in tags:
        w = tw(t, FS) + 14; rx -= w; rrect(rx, cy + 8, rx + w, cy + 28, 10, rgb(bg, 230)); text(rx + 7, cy + 8, t, fg, FS); rx -= 4
    cy += 62
def group(t):
    global cy
    text(x0 + 14, cy + 2, t, MUTED, FS); cy += 24
group('Clothes')
card('Chest', 'Sweet Talk set', 'Top', [('saved', BRIGHT, NIGHT), ('YAS', MINT, NIGHT)])
card('Legs', 'Sweet Talk set', 'Bottoms', [('YAS', MINT, NIGHT)])
card('Feet', 'Platform boots', 'Shoes')
group('Hair & hats')
card('Hair', 'Long twintails', 'Hair', open_=True)
card('Head', 'Witchy hat', 'Hat')
group('Accessories')
card('Earrings', 'Piercing pack', 'Earring')
button(x0 + 12, 722, 'Open from any mod', 'Folder'); button(x0 + 12, 754, 'Piercing toggles', 'Toggle')
# the open piece
ex = x0 + 268; ey = py
ImageDraw.Draw(img).ellipse([(ex) * S, (ey - 2) * S, (ex + 50) * S, (ey + 48) * S], fill=rgb(ACCENT, 72))
icon('Hair', ex + 4, ey + 2, 42)
text(ex + 62, ey + 2, 'Hair'); text(ex + 62 + tw('Hair '), ey + 2, 'from', GOLD); text(ex + 62 + tw('Hair from '), ey + 2, 'Long twintails')
text(ex + 62, ey + 25, 'chara/human/c1801/obj/hair/h0123/model/c1801h0123_hir.mdl', MUTED, FS)
y = ey + 58
x = check(ex, y, 'Live preview') + 12
for label, ic in [('Show original', 'EyeOff'), ('Open body view', 'Eye'), ('Guide', 'Book'), ('Close piece', 'Close')]:
    x = button(x, y, label, ic) + 8
y += 42; x = ex
for label, ic, on in [('Hair / Hats', 'Hair', True), ('Edits', 'Move', False)]:
    nx = button(x, y, label, ic, ACCENT if on else FRAME, 0xFFFFFF if on else MUTED, h=30, padx=13, r=15)
    if on: stitch(x + 12, y + 33, nx - 12, y + 33)
    x = nx + 6
y += 46
icon('Refresh', ex + 3, y + 3, 20); text(ex + 34, y + 2, 'Your hair bones: 14 that move (hairstyle h0160), read from your character.', MUTED)
y += 36; x = ex
for label, ic, on in [('Bones', 'Bone', False), ('Movement', 'Wind', True), ('Weights', 'Sliders', False), ('Parts', 'Puzzle', False), ('Hats', 'Hat2', False)]:
    nx = button(x, y, label, ic, ACCENT if on else FRAME, 0xFFFFFF if on else MUTED, h=30, padx=13, r=15)
    if on: stitch(x + 12, y + 33, nx - 12, y + 33)
    x = nx + 6
y += 50
section(ex, y, 'Wind', 'How it moves', x1)
y += 32
text(ex, y, 'Changes on top of the physics of game hairstyle skeleton h0160. 100% = as it is.', MUTED)
y += 34; x = ex
for label, on in [('As it is', False), ('Floaty', True), ('Bouncy', False), ('Heavy', False), ('Calm', False)]:
    x = button(x, y, label, None, ACCENT if on else FRAME, 0xFFFFFF if on else CREAM, sel=on) + 4
y += 44
for label, ic, v in [('Bounce', 'Jelly', 140), ('Swing', 'Move', 120), ('Heavy', 'Leaf', 80), ('Wind', 'Wind', 140), ('Keeps its shape', 'Bow', 80)]:
    icon(ic, ex, y + 3, 22); text(ex + 30, y + 2, label); slider(ex + 170, y, 420, (v - 25) / 175, f'{v}%'); y += 36
# footer
fy = 716
ImageDraw.Draw(img).line([ex * S, fy * S, x1 * S, fy * S], fill=rgb(BRIGHT, 64), width=S)
text(ex, fy + 6, 'On its own copy of the game\'s hair skeleton h0160, its movement changed.', MUTED)
nx = button(ex, fy + 34, 'Save into mod', 'Needle', ACCENT, 0xFFFFFF, h=38, padx=16, r=14, big=True)
button(nx + 10, fy + 39, 'Reset all edits', 'Undo')
out = sys.argv[1] if len(sys.argv) > 1 else '/tmp/tailor_preview.png'
img.convert('RGB').resize((W * 3 // 4, H * 3 // 4), Image.LANCZOS).save(out)
print('wrote', out)
