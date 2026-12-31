# Renders docs/demo.gif, a drawn mock-up of a Snapus capture (select, pixelate, arrow, text, border, append, copy),
# and docs/demo-icons.gif, the default toolbar with icons; demo.gif shows Toolbar=text. Two files: in one loop the toolbars look like steps of one capture.
# The frames imitate the overlay and toolbar of src/Snapus/Overlay.cs; they are not a screen recording.
# Run: uv run --no-project --with Pillow python scripts/make-demo-gif.py [out-dir]
import math, os, random, sys
from PIL import Image, ImageDraw, ImageFont

W, H, CAP_H = 960, 540, 40
BLUE, RED, DARK = (0x1E, 0x88, 0xE5), (0xE5, 0x39, 0x35), (0x20, 0x20, 0x20)
PALETTE = [0x000000, 0xFFFFFF, 0xE53935, 0xFB8C00, 0xFDD835, 0x43A047, 0x1E88E5, 0x8E24AA]

def font(names, size):
    for n in names:
        for d in ("/mnt/c/Windows/Fonts", "C:/Windows/Fonts", "/usr/share/fonts/truetype/dejavu"):
            p = os.path.join(d, n)
            if os.path.exists(p):
                return ImageFont.truetype(p, size)
    return ImageFont.load_default(size)

UI = font(["segoeui.ttf", "DejaVuSans.ttf"], 13)
UI_B = font(["segoeuib.ttf", "DejaVuSans-Bold.ttf"], 15)
BODY = font(["segoeui.ttf", "DejaVuSans.ttf"], 17)
BIG = font(["segoeuib.ttf", "DejaVuSans-Bold.ttf"], 26)
MARK = font(["segoeuib.ttf", "DejaVuSans-Bold.ttf"], 24)
CAPF = font(["segoeui.ttf", "DejaVuSans.ttf"], 17)

def rgb(c): return ((c >> 16) & 255, (c >> 8) & 255, c & 255)

def desktop():
    """The 'screen' being captured: a desktop with an order page window."""
    im = Image.new("RGB", (W, H), (0x2B, 0x4C, 0x6F))
    d = ImageDraw.Draw(im)
    for y in range(H):
        d.line([(0, y), (W, y)], fill=(0x2B, 0x4C + y // 20, 0x6F + y // 12))
    d.rectangle([60, 30, 900, 470], fill=(250, 250, 250), outline=(180, 180, 180))
    d.rectangle([60, 30, 900, 62], fill=(235, 235, 238))
    d.text((76, 38), "Order 1042 - Checkout", font=UI, fill=(60, 60, 60))
    for i, x in enumerate((842, 862, 882)):
        d.ellipse([x - 5, 41, x + 5, 51], fill=[(0xFD, 0xB8, 0x2E), (0x43, 0xA0, 0x47), RED][i])
    d.text((100, 90), "Checkout", font=BIG, fill=(30, 30, 30))
    rows = [("Item", "Wireless keyboard"), ("Quantity", "1"), ("Delivery", "Courier, 2-3 days"),
            ("Card", "4111 1111 1111 1111"), ("Expires", "12/29")]
    for i, (k, v) in enumerate(rows):
        y = 150 + i * 40
        d.text((100, y), k, font=BODY, fill=(110, 110, 110))
        d.text((230, y), v, font=BODY, fill=(30, 30, 30))
        d.line([(100, y + 30), (600, y + 30)], fill=(225, 225, 225))
    d.text((100, 362), "Total", font=BODY, fill=(110, 110, 110))
    d.text((230, 358), "49.90 EUR", font=BIG, fill=(30, 30, 30))
    d.rounded_rectangle([440, 400, 600, 440], 6, fill=(0x43, 0xA0, 0x47))
    d.text((520, 420), "Pay now", font=UI_B, fill="white", anchor="mm")
    d.rectangle([660, 90, 870, 440], fill=(240, 244, 248), outline=(220, 226, 232))
    d.text((680, 106), "Help", font=UI_B, fill=(40, 40, 40))
    for i, t in enumerate(["Payment fails?", "Check the card", "number and the", "expiry date."]):
        d.text((680, 140 + i * 24), t, font=UI, fill=(90, 90, 90))
    return im

def pixelate(im, box, seed=7):
    """Coarse blocks with shuffled colours, as Geom.Pixelate does: unreadable, not just blurred."""
    x0, y0, x1, y1 = box
    region = im.crop(box)
    bs = 9
    small = region.resize((max(1, (x1 - x0) // bs), max(1, (y1 - y0) // bs)), Image.BOX)
    rnd = random.Random(seed)
    px = small.load()
    for y in range(small.height):
        for x in range(small.width):
            j = rnd.randint(-18, 18)
            px[x, y] = tuple(max(0, min(255, c + j)) for c in px[x, y])
    im.paste(small.resize(region.size, Image.NEAREST), box)

def arrow(d, a, b, width, color):
    d.line([a, b], fill=color, width=width)
    dx, dy = b[0] - a[0], b[1] - a[1]
    ln = math.hypot(dx, dy)
    if ln < 1:
        return
    size = min(max(width * 4, 12), ln)
    ux, uy = dx / ln, dy / ln
    bx, by = b[0] - ux * size, b[1] - uy * size
    px, py = -uy * size * 0.5, ux * size * 0.5
    d.polygon([b, (bx + px, by + py), (bx - px, by - py)], fill=color)

TOOLS = ["Pixel", "Rect", "Fill", "Line", "Arrow", "Free", "Text"]
HINTS = {"Pixel": "Pixelate (P): hides text such as card numbers", "Arrow": "Arrow (A)", "Free": "Freeform (F)",
         "Undo": "Undo (Ctrl+Z), redo (Ctrl+Y)"}
ROW_H, ICON_ROW_H = 28, 32
BAR_H = 3 + ROW_H + 2 + ROW_H + 3

def icon(d, name, cx, cy, back):
    """Mirrors Overlay.Icon; drawn 4x larger and scaled down for smooth edges."""
    k, n = 4, 26
    im = Image.new("RGB", (n * k, n * k), back)
    g = ImageDraw.Draw(im)
    P = lambda x, y: ((n / 2 + x) * k, (n / 2 + y) * k)
    if name == "Pixel":
        for i in range(9):
            x, y = i % 3 * 6 - 9, i // 3 * 6 - 9
            g.rectangle([P(x, y), P(x + 6, y + 6)], fill="white" if i % 2 == 0 else (128, 128, 128))
    elif name == "Rect":
        g.rectangle([P(-10, -8), P(10, 8)], outline="white", width=2 * k)
    elif name == "Fill":
        g.rectangle([P(-10, -8), P(10, 8)], fill="white")
    elif name == "Line":
        g.line([P(-8, 8), P(8, -8)], fill="white", width=2 * k)
    elif name == "Arrow":
        g.line([P(-8, 8), P(4, -4)], fill="white", width=2 * k)
        g.polygon([P(9, -9), P(4.8, 3.7), P(-3.7, -4.8)], fill="white")
    elif name == "Free":
        g.line([P(i / 4 - 10, 6 * math.sin(i * math.pi / 20)) for i in range(81)], fill="white", width=2 * k, joint="curve")
    elif name == "Text":
        g.text(P(0, 0), "T", font=font(["segoeuib.ttf", "DejaVuSans-Bold.ttf"], 19 * k), fill="white", anchor="mm")
    else:  # Undo
        g.line([P(6 * math.cos(a), 6 * math.sin(a) + 1) for a in (math.pi * (1 + i / 40) for i in range(57))],
               fill="white", width=2 * k, joint="curve")
        g.polygon([P(-6, 6), P(-10, -2), P(-2, -2)], fill="white")
    d._image.paste(im.resize((n, n), Image.LANCZOS), (round(cx - n / 2), round(cy - n / 2)))

def toolbar(d, sel, tool, border, pressed=None, icons=False, hover=None):
    """Mirrors Overlay.LayoutToolbar: two rows on the left, tall Append, Save and Copy on the right."""
    row_h = ICON_ROW_H if icons else ROW_H
    bar_h = 3 + row_h + 2 + row_h + 3
    top = [(42 if icons else 46, ("tool", t)) for t in TOOLS]
    top_right = [(28, ("btn", "✕")), (42 if icons else 44, ("btn", "Undo"))]
    bottom = [(22, ("color", c)) for c in PALETTE] + [(22, ("color", 0x808080)), (24, ("btn", "…")), (8, None)]
    bottom += [(24, ("size", s)) for s in "SML"] + [(8, None), (54, ("border", None))]
    width = lambda items: sum(w + 2 for w, _ in items)
    left = max(width(top) + 10 + width(top_right), width(bottom))
    total = left + 10 + 58 + 2 * (52 + 2) + 4
    bw = 3 if border else 0
    y = sel[3] + bw + 8
    if y + bar_h > H:
        y = sel[1] - bw - 8 - bar_h
    x0 = min(max(sel[0], 0), max(W - total, 0)) + 4
    tall = x0 + left + 8
    d.rectangle([x0 - 4, y, tall + 164 + 4, y + bar_h], fill=DARK)

    pointer = []

    def button(r, it):
        kind, v = it
        if kind == "color":
            d.rectangle([r[0] + 2, r[1] + 2, r[2] - 2, r[3] - 2], fill=rgb(v))
            ring = (255, 255, 255) if v == 0xE53935 else (96, 96, 96)
            d.rectangle([r[0] + 1, r[1] + 1, r[2] - 1, r[3] - 1], outline=ring, width=2 if v == 0xE53935 else 1)
            return
        active = (kind == "tool" and v == tool) or (kind == "border" and border) or (kind == "size" and v == "M") \
            or (kind == "btn" and v == pressed)
        if active or v in ("Append", "Save", "Copy"):
            d.rectangle(r, fill=BLUE if active else (0x2B, 0x2B, 0x2B))
        cx, cy = (r[0] + r[2]) / 2, (r[1] + r[3]) / 2
        if v == "✕":  # drawn: the fallback fonts lack the glyph
            d.line([(cx - 4, cy - 4), (cx + 4, cy + 4)], fill="white", width=1)
            d.line([(cx - 4, cy + 4), (cx + 4, cy - 4)], fill="white", width=1)
            return
        if icons and (kind == "tool" or v == "Undo"):
            icon(d, v, cx, cy, BLUE if active else DARK)
        if hover and v == hover:
            hint = HINTS[v]
            hw = d.textlength(hint, font=UI) + 12
            d.rectangle([r[0], y - 24, r[0] + hw, y - 2], fill=DARK)
            d.text((r[0] + 6, y - 13), hint, font=UI, fill="white", anchor="lm")
            pointer.extend((cx + 6, cy + 4))
        if icons and (kind == "tool" or v == "Undo"):
            return
        label = {"tool": v, "border": "Border", "size": v, "btn": v}[kind]
        d.text((cx, cy), label, font=UI, fill="white", anchor="mm")

    def row(items, x, ty):
        for w, it in items:
            if it:
                button([x, ty, x + w - 1, ty + row_h - 1], it)
            x += w + 2

    row(top, x0, y + 3)
    row(top_right, x0 + left - width(top_right), y + 3)
    row(bottom, x0, y + 5 + row_h)
    for x, w, name in ((0, 56, "Append"), (58, 52, "Save"), (112, 52, "Copy")):
        button([tall + x, y + 3, tall + x + w - 1, y + bar_h - 4], ("btn", name))
    if pointer:
        px, py = pointer
        d.polygon([(px, py), (px, py + 16), (px + 4, py + 12), (px + 11, py + 11)], fill="white", outline="black")

BANNER_W = 420

def banner(d, at, pressed=False):
    """Mirrors the Overlay banner for waiting pieces: question on top, Append below and Start new."""
    bx = min(max(at[0] - BANNER_W // 2, 0), W - BANNER_W)
    by = min(max(at[1] - BAR_H // 2, 0), H - BAR_H)
    d.rectangle([bx, by, bx + BANNER_W, by + BAR_H], fill=DARK, outline=BLUE)
    d.text((bx + 8, by + 3 + ROW_H / 2), "1 appended piece(s) waiting since 10:42", font=UI, fill="white", anchor="lm")
    ry = by + 5 + ROW_H
    for x, w, text, color in ((bx + 4, 180, "Append below (Enter)", BLUE if pressed else (0x1A, 0x6F, 0xC0)),
                              (bx + 188, 150, "Start new (Del)", (0x2B, 0x2B, 0x2B))):
        d.rectangle([x, ry, x + w - 1, ry + ROW_H - 1], fill=color)
        d.text((x + w / 2, ry + ROW_H / 2), text, font=UI, fill="white", anchor="mm")

def frame(base, sel=None, ops=(), tool=None, border=False, sizing=False, pressed=None, caption="", cursor=None, ask=None, icons=False, hover=None):
    im = base.copy()
    if sel:
        sel = [min(sel[0], sel[2]), min(sel[1], sel[3]), max(sel[0], sel[2]), max(sel[1], sel[3])]
        inner = im.crop(sel)
        for op in ops:
            op(inner, sel)
    dim = Image.new("RGB", (W, H), (0, 0, 0))
    im = Image.blend(im, dim, 0.45)
    d = ImageDraw.Draw(im)
    if sel:
        im.paste(inner, sel[:2])
        if border:
            d.rectangle([sel[0] - 3, sel[1] - 3, sel[2] + 2, sel[3] + 2], outline=RED, width=3)
        else:
            d.rectangle([sel[0] - 1, sel[1] - 1, sel[2], sel[3]], outline=BLUE, width=1)
        if sizing:
            ty = sel[1] - 20 if sel[1] >= 22 else sel[3] + 4
            label = f"{sel[2] - sel[0]} × {sel[3] - sel[1]}" + (f"  piece {sizing}" if sizing is not True else "")
            d.rectangle([sel[0], ty, sel[0] + (150 if sizing is not True else 90), ty + 18], fill=DARK)
            d.text((sel[0] + 4, ty + 2), label, font=UI, fill="white")
        elif tool is not None or pressed:
            toolbar(d, sel, tool, border, pressed, icons, hover)
    if ask:
        banner(d, *ask)
    if cursor:
        cx, cy = cursor
        for c, w in (((0, 0, 0), 3), ((255, 255, 255), 1)):
            d.line([(cx - 9, cy), (cx + 9, cy)], fill=c, width=w)
            d.line([(cx, cy - 9), (cx, cy + 9)], fill=c, width=w)
    out = Image.new("RGB", (W, H + CAP_H), (24, 24, 24))
    out.paste(im, (0, 0))
    ImageDraw.Draw(out).text((W / 2, H + CAP_H / 2), caption, font=CAPF, fill=(235, 235, 235), anchor="mm")
    return out

def ease(t): return 1 - (1 - t) ** 3

def save(path, frames, durations):
    pal = frames[len(frames) // 2].quantize(colors=128, method=Image.Quantize.MEDIANCUT)
    q = [f.quantize(palette=pal, dither=Image.Dither.NONE) for f in frames]
    q[0].save(path, save_all=True, append_images=q[1:], duration=durations, loop=0, optimize=True, disposal=1)

def main(folder):
    base = desktop()
    frames, durations = [], []
    def add(im, ms):
        frames.append(im)
        durations.append(ms)

    a, b = (84, 74), (628, 456)
    card = (226, 270, 405, 298)
    arr_from, arr_to = (290, 420), (432, 420)

    def local(p, sel): return (p[0] - sel[0], p[1] - sel[1])
    def op_pix(box):
        return lambda im, sel: pixelate(im, (box[0] - sel[0], box[1] - sel[1], box[2] - sel[0], box[3] - sel[1]))
    def op_arrow(p, q):
        return lambda im, sel: arrow(ImageDraw.Draw(im), local(p, sel), local(q, sel), 4, RED)
    def op_text(t):
        return lambda im, sel: ImageDraw.Draw(im).text(local((150, 412), sel), t, font=MARK, fill=RED, anchor="lm")

    add(frame(base, caption="PrintScreen: the screen freezes", cursor=(120, 110)), 900)
    for i in range(1, 15):
        t = ease(i / 14)
        p = (int(a[0] + (b[0] - a[0]) * t), int(a[1] + (b[1] - a[1]) * t))
        add(frame(base, sel=(*a, *p), sizing=True, caption="Drag over an area", cursor=p), 50)
    add(frame(base, sel=(*a, *b), sizing=True, caption="Drag over an area", cursor=b), 400)
    sel = (*a, *b)
    add(frame(base, sel, tool="Arrow", caption="Mark it up in place"), 900)

    ops = []
    for i in range(1, 9):
        x = int(card[0] + (card[2] - card[0]) * i / 8)
        add(frame(base, sel, ops + [op_pix((card[0], card[1], x, card[3]))], tool="Pixel",
                  caption="P: pixelate the card number", cursor=(x, card[3])), 60)
    ops.append(op_pix(card))
    add(frame(base, sel, ops, tool="Pixel", caption="P: pixelate the card number"), 700)

    for i in range(1, 9):
        t = ease(i / 8)
        q = (int(arr_from[0] + (arr_to[0] - arr_from[0]) * t), int(arr_from[1] + (arr_to[1] - arr_from[1]) * t))
        add(frame(base, sel, ops + [op_arrow(arr_from, q)], tool="Arrow", caption="A: arrow", cursor=q), 50)
    ops.append(op_arrow(arr_from, arr_to))
    add(frame(base, sel, ops, tool="Arrow", caption="A: arrow"), 600)

    msg = "Click here"
    for i in range(1, len(msg) + 1):
        add(frame(base, sel, ops + [op_text(msg[:i] + "|")], tool="Text", caption="T: text"), 70)
    ops.append(op_text(msg))
    add(frame(base, sel, ops, tool="Text", caption="T: text"), 600)

    add(frame(base, sel, ops, tool="Text", border=True, caption="B: border"), 1000)
    add(frame(base, sel, ops, tool="Text", border=True, pressed="Append",
              caption="N: append, keep this piece and capture the next one"), 1200)

    # Second piece: the hotkey again, the banner about the waiting piece, then the help box.
    at = (700, 300)
    add(frame(base, caption="PrintScreen again: the waiting piece is shown", cursor=at, ask=(at,)), 1400)
    add(frame(base, caption="Enter: append below, Del: start a new image", cursor=at, ask=(at, True)), 800)
    a2, b2 = (650, 82), (880, 250)
    for i in range(1, 11):
        t = ease(i / 10)
        p = (int(a2[0] + (b2[0] - a2[0]) * t), int(a2[1] + (b2[1] - a2[1]) * t))
        add(frame(base, sel=(*a2, *p), sizing=2, caption="Drag over the next area", cursor=p), 50)
    sel2 = (*a2, *b2)
    add(frame(base, sel2, (), tool="Text", border=True, pressed="Copy",
              caption="Enter or Ctrl+C: copy to the clipboard, Ctrl+S: save PNG"), 1200)

    # The result as it lands in the clipboard: pieces stacked, left-aligned, white gap, one border.
    first, second = base.crop(sel), base.crop(sel2)
    for op in ops:
        op(first, sel)
    stack = Image.new("RGB", (max(first.width, second.width), first.height + second.height), "white")
    stack.paste(first, (0, 0))
    stack.paste(second, (0, first.height))
    res = Image.new("RGB", (stack.width + 6, stack.height + 6), RED)
    res.paste(stack, (3, 3))
    k = min(1, (H - 24) / res.height)
    res = res.resize((int(res.width * k), int(res.height * k)), Image.LANCZOS)
    out = Image.new("RGB", (W, H + CAP_H), (24, 24, 24))
    out.paste(Image.new("RGB", (W, H), (0xEE, 0xEE, 0xEE)), (0, 0))
    out.paste(res, ((W - res.width) // 2, (H - res.height) // 2))
    ImageDraw.Draw(out).text((W / 2, H + CAP_H / 2), "One image, pieces stacked; only the edited image reaches the clipboard",
                             font=CAPF, fill=(235, 235, 235), anchor="mm")
    add(out, 2600)

    save(os.path.join(folder, "demo.gif"), frames, durations)

    frames, durations = [], []
    for name, ms in ((None, 1200), ("Pixel", 1300), ("Arrow", 1000), ("Free", 1000), ("Undo", 1300)):
        add(frame(base, sel, ops, tool="Arrow", icons=True, hover=name,
                  caption="Point at a button: the hint shows its name and key"), ms)
    save(os.path.join(folder, "demo-icons.gif"), frames, durations)

if __name__ == "__main__":
    main(sys.argv[1] if len(sys.argv) > 1 else os.path.join(os.path.dirname(__file__), "..", "docs"))
