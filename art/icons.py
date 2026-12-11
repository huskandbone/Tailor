# Tailor's sticker icons, drawn as little SVGs on a 64 x 64 canvas. make_art.py renders them into one sheet
# (Tailor/Assets/icons.png) and writes the matching list (Tailor/ArtIcons.cs).
import math

G, GD = '#FFD98F', '#F5B94A'          # gold
L, V, VD = '#C9B8FF', '#8E72F5', '#5F47D0'   # lavender, violet
P, PD = '#FFB3D9', '#FF85BF'          # pink
M, MD = '#93F0C8', '#5ED3A4'          # mint
C, W = '#FFF7EA', '#FFFFFF'           # cream, white
K = '#3A2F6B'                         # ink (faces, small details)
B = '#9ED9FF'                         # sky
R = '#FF9AAE'                         # rose
O = '#FFC58F'                         # peach
SKIN = '#FFE7D6'
STEEL = '#E8ECF8'
RND = 'stroke-linecap="round" stroke-linejoin="round"'

def star(cx, cy, R_, r=None, n=5, rot=-90):
    r = R_ * 0.5 if r is None else r
    pts = []
    for i in range(n * 2):
        a = math.radians(rot + i * 180.0 / n)
        rad = R_ if i % 2 == 0 else r
        pts.append(f'{cx + rad * math.cos(a):.2f},{cy + rad * math.sin(a):.2f}')
    return ' '.join(pts)

def Star(cx, cy, R_, fill=G, sw=None):
    sw = R_ * 0.28 if sw is None else sw
    return f'<polygon points="{star(cx, cy, R_)}" fill="{fill}" stroke="{fill}" stroke-width="{sw:.2f}" stroke-linejoin="round"/>'

def Sparkle(cx, cy, s, fill=G):
    k = s * 0.14
    return (f'<path d="M{cx} {cy - s} C{cx + k} {cy - k * 2.2} {cx + k * 2.2} {cy - k} {cx + s} {cy} '
            f'C{cx + k * 2.2} {cy + k} {cx + k} {cy + k * 2.2} {cx} {cy + s} '
            f'C{cx - k} {cy + k * 2.2} {cx - k * 2.2} {cy + k} {cx - s} {cy} '
            f'C{cx - k * 2.2} {cy - k} {cx - k} {cy - k * 2.2} {cx} {cy - s}Z" fill="{fill}"/>')

def line(x1, y1, x2, y2, c, w):
    return f'<path d="M{x1} {y1} L{x2} {y2}" stroke="{c}" stroke-width="{w}" fill="none" {RND}/>'

def path(d, c, w):
    return f'<path d="{d}" stroke="{c}" stroke-width="{w}" fill="none" {RND}/>'

def shape(d, fill, sw=3):
    return f'<path d="{d}" fill="{fill}" stroke="{fill}" stroke-width="{sw}" {RND}/>'

def circ(cx, cy, r, fill, extra=''):
    return f'<circle cx="{cx}" cy="{cy}" r="{r}" fill="{fill}" {extra}/>'

ICONS = {}
def icon(name, fa):
    def deco(fn):
        ICONS[name] = (fn, fa)
        return fn
    return deco

# ---------------------------------------------------------------- stars and sky
@icon('Star', 'Star')
def _(): return Star(32, 33, 24) + path('M21 25 q3 -6 9 -7', '#FFF3D0', 3)

@icon('StarOff', 'Star')
def _(): return f'<polygon points="{star(32, 33, 22)}" fill="none" stroke="#7667BE" stroke-width="5" stroke-linejoin="round"/>'

@icon('Sparkle', 'Star')
def _(): return Sparkle(28, 34, 24) + Sparkle(52, 13, 9, W)

@icon('Moon', 'Moon')
def _():
    return ('<defs><mask id="m"><rect width="64" height="64" fill="white"/><circle cx="42" cy="26" r="19" fill="black"/></mask></defs>'
            + f'<circle cx="30" cy="34" r="25" fill="{G}" mask="url(#m)"/>'
            + path('M15 37 q3 3 6 0', K, 2.4) + circ(13, 44, 3, P, 'opacity="0.9"') + Star(47, 21, 6, W))

@icon('Misc', 'Star')
def _(): return Sparkle(25, 36, 20) + Sparkle(49, 15, 9, W) + Sparkle(50, 49, 8, P)

# ---------------------------------------------------------------- what you wear
@icon('Top', 'Tshirt')
def _():
    return (shape('M22 12 L11 18 L7 30 L17 33 L19 28 L19 54 L45 54 L45 28 L47 33 L57 30 L53 18 L42 12 Q32 22 22 12Z', P)
            + path('M23 12 Q32 21 41 12', W, 3) + Star(32, 39, 6))

@icon('Bottoms', 'Socks')
def _():
    return (shape('M19 22 L45 22 L56 50 Q32 58 8 50Z', L)
            + path('M26 25 L21 52', '#A590F5', 2) + path('M32 25 L32 54', '#A590F5', 2) + path('M38 25 L43 52', '#A590F5', 2)
            + f'<rect x="18" y="13" width="28" height="9" rx="3.5" fill="{V}"/>' + circ(32, 17.5, 2.2, G))

@icon('Gloves', 'Mitten')
def _():
    return (shape('M22 10 Q34 5 39 16 L41 31 Q51 27 53 35 Q52 44 41 45 L41 48 L18 48 L16 20 Q16 12 22 10Z', O)
            + f'<rect x="14" y="45" width="31" height="11" rx="4.5" fill="{C}"/>' + Star(28, 28, 5.5, W))

@icon('Shoes', 'ShoePrints')
def _():
    return (shape('M20 10 L38 10 L38 30 Q53 32 55 44 L55 49 L16 49 L18 30Z', V)
            + f'<rect x="13" y="48" width="44" height="7" rx="3.5" fill="{C}"/>'
            + f'<rect x="17" y="6" width="24" height="9" rx="4.5" fill="{L}"/>' + Star(28, 37, 4.5))

@icon('Dress', 'PersonHalfDress')
def _():
    return (shape('M24 8 L28 17 L36 17 L40 8 L42 22 L38 28 L52 53 Q32 60 12 53 L26 28 L22 22Z', P)
            + f'<rect x="24" y="24" width="16" height="6" rx="3" fill="{PD}"/>' + circ(32, 27, 2.6, W)
            + path('M22 46 Q32 50 42 46', '#FFD0E8', 2.2))

@icon('Hat', 'HatWizard')
def _():
    return (f'<ellipse cx="32" cy="45" rx="27" ry="9" fill="#7A60EE"/>'
            + shape('M21 40 Q25 14 41 6 Q36 18 44 40Z', V)
            + '<path d="M20.5 35 Q32 40 44 35 L45.5 42 Q32 48 19 42Z" fill="' + G + '"/>'
            + Star(31, 24, 5))

@icon('Hair', 'Feather')
def _():
    return (f'<ellipse cx="10" cy="42" rx="7.5" ry="12" fill="#FF9ECF"/><ellipse cx="54" cy="42" rx="7.5" ry="12" fill="#FF9ECF"/>'
            + circ(32, 36, 15, SKIN)
            + '<path d="M15 38 Q12 12 32 12 Q52 12 49 38 Q46 26 32 25 Q18 26 15 38Z" fill="#FF9ECF"/>'
            + circ(26.5, 38, 1.9, K) + circ(37.5, 38, 1.9, K) + circ(22.5, 42.5, 2.6, P) + circ(41.5, 42.5, 2.6, P)
            + path('M30 43 q2 2 4 0', K, 1.6) + Star(14, 29, 4.5) + Star(50, 29, 4.5))

@icon('Earring', 'Gem')
def _():
    return (path('M32 20 Q40 20 40 13 Q40 6 32 6', C, 3) + f'<circle cx="32" cy="31" r="10" fill="none" stroke="{G}" stroke-width="4"/>'
            + line(32, 41, 32, 45, G, 3) + Star(32, 52, 7.5))

@icon('Necklace', 'Gem')
def _():
    return (f'<path d="M10 10 Q12 42 32 44 Q52 42 54 10" stroke="{G}" stroke-width="4" fill="none" stroke-dasharray="0.1 6.2" stroke-linecap="round"/>'
            + f'<polygon points="32,43 40,51 32,61 24,51" fill="{B}" stroke="{W}" stroke-width="1.6" stroke-linejoin="round"/>')

@icon('Bracelet', 'Gem')
def _():
    return (f'<ellipse cx="32" cy="32" rx="22" ry="16" fill="none" stroke="{P}" stroke-width="6"/>'
            + circ(19, 45, 5, G) + circ(32, 48.5, 5, W) + circ(45, 45, 5, M))

@icon('Ring', 'Gem')
def _():
    return (f'<circle cx="32" cy="41" r="15" fill="none" stroke="{G}" stroke-width="6"/>'
            + f'<polygon points="32,6 43,15 32,28 21,15" fill="{B}" stroke="{W}" stroke-width="2" stroke-linejoin="round"/>')

@icon('Face', 'Smile')
def _():
    return (circ(32, 33, 25, SKIN) + path('M19 31 q4.5 -5 9 0', K, 3) + path('M36 31 q4.5 -5 9 0', K, 3)
            + circ(16, 40, 5, P, 'opacity="0.9"') + circ(48, 40, 5, P, 'opacity="0.9"') + path('M27 42 q5 4.5 10 0', K, 2.6))

@icon('Ears', 'Paw')
def _():
    return (f'<g transform="rotate(-12 22 30)"><ellipse cx="22" cy="30" rx="9.5" ry="23" fill="{L}"/><ellipse cx="22" cy="32" rx="4.5" ry="15" fill="{P}"/></g>'
            + f'<g transform="rotate(12 42 30)"><ellipse cx="42" cy="30" rx="9.5" ry="23" fill="{L}"/><ellipse cx="42" cy="32" rx="4.5" ry="15" fill="{P}"/></g>'
            + f'<ellipse cx="32" cy="55" rx="15" ry="6.5" fill="{L}"/>')

@icon('Tail', 'Paw')
def _():
    return (path('M14 54 Q12 22 34 16 Q54 12 51 27 Q48 38 38 32', L, 10) + path('M51 27 Q48 38 38 32', W, 10))

# ---------------------------------------------------------------- the sewing box
@icon('Needle', 'Star')
def _():
    return (path('M45 15 Q62 26 44 36 Q26 46 36 55 Q42 60 52 55', G, 3) + line(50, 10, 15, 49, STEEL, 4.6)
            + line(48.3, 10.6, 45.2, 14.2, '#6A62A0', 1.8) + Sparkle(12, 53, 6, W))

@icon('Scissors', 'Cut')
def _():
    return (f'<polygon points="32,37 19,7 26,5" fill="{STEEL}"/><polygon points="32,37 45,7 38,5" fill="#CFD6EC"/>'
            + line(32, 35, 25, 44, P, 5) + line(32, 35, 39, 44, P, 5)
            + f'<circle cx="21" cy="50" r="8" fill="none" stroke="{P}" stroke-width="5"/><circle cx="43" cy="50" r="8" fill="none" stroke="{P}" stroke-width="5"/>'
            + circ(32, 35, 2.6, G))

@icon('Spool', 'Star')
def _():
    return (f'<rect x="19" y="15" width="26" height="34" fill="{P}"/>'
            + ''.join(line(19.5, y, 44.5, y + 2, PD, 2) for y in (21, 27, 33, 39))
            + f'<rect x="13" y="7" width="38" height="10" rx="4.5" fill="#F2B27A"/><rect x="13" y="47" width="38" height="10" rx="4.5" fill="#F2B27A"/>'
            + path('M45 36 Q57 38 55 50', PD, 2.6))

@icon('Tape', 'RulerCombined')
def _():
    return (f'<rect x="22" y="44" width="38" height="11" rx="2.5" fill="#FFEBB0"/>'
            + ''.join(line(x, 44.8, x, 49 if i % 2 else 51, '#B08A3A', 1.7) for i, x in enumerate((31, 37, 43, 49, 55)))
            + circ(24, 29, 18, M) + circ(24, 29, 6.5, W, 'opacity="0.95"') + path('M12 23 q3 -6 9 -8', '#D6FBEA', 2.6))

@icon('Mannequin', 'PersonHalfDress')
def _():
    return (line(32, 44, 32, 56, '#F2B27A', 4) + line(22, 57, 42, 57, '#F2B27A', 4.5)
            + shape('M22 11 Q32 17 42 11 L46 19 Q40 27 42 36 Q44 43 46 46 L18 46 Q20 43 22 36 Q24 27 18 19Z', L, 2.5)
            + f'<ellipse cx="32" cy="9.5" rx="6" ry="3.2" fill="{G}"/>' + Star(32, 29, 5))

@icon('Jelly', 'Running')
def _():
    return (f'<ellipse cx="32" cy="52" rx="26" ry="6.5" fill="{C}"/>'
            + f'<path d="M14 50 Q11 27 23 19 Q32 14 41 19 Q53 27 50 50Z" fill="{P}"/>'
            + path('M21 28 q3 -6 9 -6', W, 3) + Star(32, 12, 6)
            + path('M5 30 q-3 4 0 8', L, 2.6) + path('M59 30 q3 4 0 8', L, 2.6)
            + circ(26.5, 38, 1.8, K) + circ(37.5, 38, 1.8, K) + path('M30 42 q2 2 4 0', K, 1.6))

@icon('Clock', 'History')
def _():
    return (f'<circle cx="34" cy="35" r="20" fill="{C}" stroke="{L}" stroke-width="5"/>' + path('M34 23 L34 35 L42 40', V, 3.6)
            + path('M7 30 A27 27 0 0 1 21 11', G, 4) + f'<polygon points="3,22 8,33 15,25" fill="{G}" stroke="{G}" stroke-width="2" stroke-linejoin="round"/>')

@icon('Pin', 'Star')
def _(): return line(13, 51, 40, 24, STEEL, 3.6) + circ(45, 19, 10, PD) + path('M40 16 q2 -4 6 -4', W, 2.4)

@icon('Bow', 'Ribbon')
def _():
    return (f'<path d="M30 35 L21 55 L30 50 L32 40Z" fill="{PD}"/><path d="M34 35 L43 55 L34 50 L32 40Z" fill="{PD}"/>'
            + f'<path d="M32 32 Q14 13 8 21 Q3 32 8 43 Q14 51 32 32Z" fill="{P}"/><path d="M32 32 Q50 13 56 21 Q61 32 56 43 Q50 51 32 32Z" fill="{P}"/>'
            + f'<rect x="26.5" y="26.5" width="11" height="11" rx="4.5" fill="{PD}"/>' + path('M12 26 q2 -4 6 -4', W, 2.2))

# ---------------------------------------------------------------- places and tools
@icon('Hanger', 'Tshirt')
def _():
    return (path('M27 12 Q27 6 32.5 6 Q38 6 38 11 Q38 15 32 18 L32 23', C, 3.6)
            + f'<path d="M32 23 L56 42 Q59 47 54 47 L10 47 Q5 47 8 42Z" fill="none" stroke="{L}" stroke-width="5" stroke-linejoin="round"/>' + Star(32, 38, 5))

@icon('Eye', 'Eye')
def _():
    return (f'<path d="M5 32 Q32 7 59 32 Q32 57 5 32Z" fill="{W}"/>' + circ(32, 32, 11.5, V) + circ(32, 32, 5.5, K) + circ(36.5, 27.5, 3.2, W))

@icon('EyeOff', 'EyeSlash')
def _():
    return (path('M8 28 Q32 48 56 28', C, 4.6) + line(16, 39, 12, 46, C, 3.6) + line(32, 43, 32, 51, C, 3.6) + line(48, 39, 52, 46, C, 3.6))

@icon('Book', 'BookOpen')
def _():
    return (f'<path d="M32 16 Q20 10 8 14 L8 48 Q20 44 32 50Z" fill="{C}"/><path d="M32 16 Q44 10 56 14 L56 48 Q44 44 32 50Z" fill="#FFEFD6"/>'
            + path('M6 15 L6 52 Q20 48 32 54 Q44 48 58 52 L58 15', V, 4)
            + path('M14 24 Q20 22 26 25', L, 2.2) + path('M14 32 Q20 30 26 33', L, 2.2) + Star(44, 30, 5.5))

@icon('Wand', 'Magic')
def _(): return line(13, 55, 38, 28, C, 5) + Star(43, 21, 12) + Sparkle(16, 18, 7, W) + Sparkle(54, 46, 6, P)

@icon('Hand', 'HandPointer')
def _():
    return (f'<polygon points="14,8 14,47 24,39 31,55 39,52 32,37 45,37" fill="{C}" stroke="{C}" stroke-width="3.5" stroke-linejoin="round"/>' + Star(50, 17, 6.5))

@icon('Bone', 'Bone')
def _():
    return (f'<g transform="rotate(-35 32 32)"><rect x="15" y="27" width="34" height="10" rx="5" fill="{C}"/>'
            + circ(15, 25.5, 7.5, C) + circ(15, 38.5, 7.5, C) + circ(49, 25.5, 7.5, C) + circ(49, 38.5, 7.5, C) + '</g>')

@icon('Wind', 'Wind')
def _():
    return (path('M8 22 Q26 18 36 22 Q46 25 46 18 Q46 12 40 12', B, 4.6) + path('M6 35 Q30 31 49 35 Q58 37 56 43 Q54 49 47 46', L, 4.6)
            + path('M14 48 Q24 46 33 48', B, 4.6))

@icon('Puzzle', 'PuzzlePiece')
def _(): return shape('M14 22 L25 22 Q21 11 32 11 Q43 11 39 22 L50 22 L50 33 Q60 29 60 39 Q60 49 50 45 L50 56 L14 56Z', M)

@icon('Sliders', 'SlidersH')
def _():
    return (''.join(line(8, y, 56, y, '#7667BE', 4) for y in (17, 32, 47)) + Star(22, 17, 6.5) + Star(42, 32, 6.5) + Star(27, 47, 6.5))

@icon('Leaf', 'Leaf')
def _(): return f'<path d="M12 53 Q9 20 51 10 Q55 45 22 53 Q16 55 12 53Z" fill="{M}"/>' + path('M14 51 Q28 34 44 18', MD, 2.6)

@icon('Broom', 'Broom')
def _():
    return (line(47, 8, 27, 33, O, 4.6) + f'<polygon points="20,30 33,41 22,58 7,45" fill="{G}" stroke="{G}" stroke-width="2" stroke-linejoin="round"/>'
            + line(21, 31, 32, 40, PD, 4.4) + Sparkle(49, 41, 6, W) + Sparkle(39, 54, 5, W))

@icon('Refresh', 'Sync')
def _():
    return (path('M49 25 A19 19 0 0 0 17 21', L, 5) + f'<polygon points="9,14 23,13 15,27" fill="{L}" stroke="{L}" stroke-width="2" stroke-linejoin="round"/>'
            + path('M15 39 A19 19 0 0 0 47 43', L, 5) + f'<polygon points="55,50 41,51 49,37" fill="{L}" stroke="{L}" stroke-width="2" stroke-linejoin="round"/>')

@icon('Folder', 'FolderOpen')
def _():
    return (f'<path d="M6 16 Q6 12 10 12 L24 12 L30 18 L54 18 Q58 18 58 22 L58 50 Q58 54 54 54 L10 54 Q6 54 6 50Z" fill="{GD}"/>'
            + f'<rect x="6" y="25" width="52" height="29" rx="4.5" fill="{G}"/>' + Star(32, 40, 7, '#FFF3D0'))

@icon('Toggle', 'ToggleOn')
def _(): return f'<rect x="5" y="19" width="54" height="26" rx="13" fill="{M}"/>' + circ(45, 32, 10, W) + Star(45, 32.5, 5)

@icon('Undo', 'Undo')
def _():
    return (path('M18 26 L40 26 Q54 26 54 40 Q54 52 40 52 L24 52', L, 5)
            + f'<polygon points="20,14 8,26 20,38" fill="{L}" stroke="{L}" stroke-width="2" stroke-linejoin="round"/>')

@icon('Close', 'Times')
def _(): return line(18, 18, 46, 46, R, 7) + line(46, 18, 18, 46, R, 7)

@icon('Check', 'CheckCircle')
def _(): return circ(32, 32, 25, M) + path('M20 33 L29 42 L45 24', '#1F7A58', 6)

@icon('Warn', 'ExclamationCircle')
def _(): return circ(32, 32, 25, O) + line(32, 18, 32, 35, '#8A4B14', 6) + circ(32, 45.5, 3.8, '#8A4B14')

@icon('Info', 'InfoCircle')
def _(): return circ(32, 32, 25, B) + circ(32, 19.5, 3.8, '#1D5E8C') + line(32, 30, 32, 46, '#1D5E8C', 6)

@icon('Brush', 'PaintBrush')
def _():
    return (line(50, 8, 31, 31, O, 5) + line(30.5, 31.5, 26.5, 36.5, C, 7.5) + f'<path d="M27 35 Q15 38 11 55 Q27 55 31 41Z" fill="{P}"/>')

@icon('Copy', 'Copy')
def _():
    return (f'<rect x="21" y="8" width="32" height="38" rx="6" fill="#7667BE"/><rect x="10" y="18" width="32" height="38" rx="6" fill="{L}"/>'
            + line(17, 30, 35, 30, W, 3) + line(17, 38, 35, 38, W, 3) + line(17, 46, 28, 46, W, 3))

@icon('Game', 'Gamepad')
def _():
    return (f'<path d="M14 21 Q32 15 50 21 Q60 25 60 44 Q58 52 50 48 Q44 40 32 40 Q20 40 14 48 Q6 52 4 44 Q4 25 14 21Z" fill="{L}"/>'
            + line(15, 31, 25, 31, W, 4) + line(20, 26, 20, 36, W, 4) + circ(42, 28, 3.3, P) + circ(49, 34, 3.3, G))

@icon('Move', 'ArrowsAlt')
def _():
    heads = ['32,4 24,14 40,14', '32,60 24,50 40,50', '4,32 14,24 14,40', '60,32 50,24 50,40']
    return (line(32, 12, 32, 52, L, 4.6) + line(12, 32, 52, 32, L, 4.6)
            + ''.join(f'<polygon points="{h}" fill="{L}" stroke="{L}" stroke-width="2" stroke-linejoin="round"/>' for h in heads))

@icon('Tight', 'CompressAlt')
def _():
    return (line(8, 8, 22, 22, P, 5) + f'<polygon points="27,27 14,27 27,14" fill="{P}" stroke="{P}" stroke-width="2" stroke-linejoin="round"/>'
            + line(56, 56, 42, 42, P, 5) + f'<polygon points="37,37 50,37 37,50" fill="{P}" stroke="{P}" stroke-width="2" stroke-linejoin="round"/>')

@icon('Cloud', 'Wind')
def _():
    return (circ(19, 39, 12, C) + circ(33, 30, 16, C) + circ(47, 40, 11, C) + f'<rect x="18" y="38" width="30" height="13" rx="6.5" fill="{C}"/>'
            + circ(27.5, 37, 1.9, K) + circ(38.5, 37, 1.9, K) + path('M31 41.5 q2 2 4 0', K, 1.6) + circ(23, 41, 2.6, P) + circ(43, 41, 2.6, P))

@icon('List', 'ListUl')
def _(): return ''.join(Star(12, y, 5.5) + line(25, y, 55, y, L, 4.6) for y in (16, 32, 48))

@icon('Plus', 'Plus')
def _(): return circ(32, 32, 25, V) + line(32, 19, 32, 45, W, 6) + line(19, 32, 45, 32, W, 6)

@icon('Mirror', 'Clone')
def _():
    return (f'<path d="M32 8 L32 56" stroke="{C}" stroke-width="2.6" stroke-dasharray="4 5.5" stroke-linecap="round"/>'
            + f'<polygon points="26,16 26,48 8,32" fill="{L}" stroke="{L}" stroke-width="2" stroke-linejoin="round"/>'
            + f'<polygon points="38,16 38,48 56,32" fill="{P}" stroke="{P}" stroke-width="2" stroke-linejoin="round"/>')

@icon('Trash', 'Trash')
def _():
    return (path('M26 17 Q26 9 32 9 Q38 9 38 17', R, 4) + line(12, 18, 52, 18, R, 5)
            + f'<path d="M16 24 L48 24 L45 54 Q45 56 43 56 L21 56 Q19 56 19 54Z" fill="{R}"/>' + line(27, 31, 28, 49, W, 2.6) + line(37, 31, 36, 49, W, 2.6))

@icon('Cog', 'Cog')
def _():
    teeth = ''.join(line(32 + 18 * math.cos(math.radians(a)), 32 + 18 * math.sin(math.radians(a)),
                         32 + 24 * math.cos(math.radians(a)), 32 + 24 * math.sin(math.radians(a)), L, 8) for a in range(0, 360, 45))
    return teeth + f'<circle cx="32" cy="32" r="13" fill="none" stroke="{L}" stroke-width="8"/>'

@icon('Curl', 'Feather')
def _(): return path('M22 8 Q46 14 38 30 Q31 44 44 56', '#FF9ECF', 9) + path('M24 10 Q42 15 36 28', '#FFD0E8', 2.4)

@icon('Search', 'Search')
def _(): return f'<circle cx="27" cy="27" r="15" fill="none" stroke="{L}" stroke-width="5.5"/>' + line(39, 39, 54, 54, L, 6.5) + path('M19 24 q2 -6 8 -6', W, 2.4)

@icon('Hat2', 'HatWizard')     # a hat sitting on hair - hats and hair together
def _():
    return (circ(32, 42, 15, SKIN) + '<path d="M15 46 Q12 26 32 26 Q52 26 49 46 Q46 36 32 35 Q18 36 15 46Z" fill="#FF9ECF"/>'
            + f'<ellipse cx="32" cy="27" rx="24" ry="7" fill="#7A60EE"/>' + shape('M23 24 Q26 9 38 5 Q35 13 41 24Z', V) + Star(32, 17, 3.6)
            + circ(26.5, 44, 1.8, K) + circ(37.5, 44, 1.8, K))
