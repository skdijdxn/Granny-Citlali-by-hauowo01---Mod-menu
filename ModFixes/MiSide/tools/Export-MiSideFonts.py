"""Extract MiSide's native Rounded Mplus 1c font (FontRu.ttf) and re-render Granny's
baked UI text textures (Menu, Options, Difficulty boxes, Days, Pause, Game Over,
and all item/status prompts) in authentic MiSide typography -> build/miside-font-textures.bin."""
import gzip
import io
import shutil
import struct
import tempfile
from pathlib import Path
import UnityPy
import numpy as np
from PIL import Image, ImageDraw, ImageFilter, ImageFont

GRANNY_ROOT = Path(__file__).resolve().parents[3]
MISIDE_RESOURCES = Path(r"F:\SteamLibrary\steamapps\common\MiSide\MiSideFull_Data\resources.assets")
GRANNY_SA1 = GRANNY_ROOT / "Granny_Data" / "sharedassets1.assets"
GRANNY_SA3 = GRANNY_ROOT / "Granny_Data" / "sharedassets3.assets"
UNITY_FONT_DIR = Path(tempfile.gettempdir()) / "MiSideFontTmp"
OUT_BIN = GRANNY_ROOT / "BepInEx" / "plugins" / "CitlaliMod" / "miside-font-textures.bin"


def extract_miside_font() -> Path:
    UNITY_FONT_DIR.mkdir(parents=True, exist_ok=True)
    out_ttf = UNITY_FONT_DIR / "MiSideFont.ttf"
    if not out_ttf.is_file() or out_ttf.stat().st_size < 100000:
        env = UnityPy.load(str(MISIDE_RESOURCES))
        for o in env.objects:
            if o.type.name == "Font" and o.peek_name() == "FontRu":
                d = o.read()
                out_ttf.write_bytes(bytes(d.m_FontData))
                print(f"Extracted MiSide FontRu -> {out_ttf.name} ({out_ttf.stat().st_size} bytes)")
                break
    assert out_ttf.is_file(), "Failed to extract MiSide FontRu.ttf"
    return out_ttf


def fit_font(ttf: Path, text: str, max_w: int, max_h: int, start_sz: int = 240, min_sz: int = 12):
    sz = min(start_sz, max(min_sz, int(max_h)))
    dummy = ImageDraw.Draw(Image.new("RGBA", (16, 16)))
    while sz > min_sz:
        f = ImageFont.truetype(str(ttf), sz)
        bbox = dummy.textbbox((0, 0), text, font=f, stroke_width=max(2, sz // 22))
        tw = bbox[2] - bbox[0]
        th = bbox[3] - bbox[1]
        if tw <= max_w and th <= max_h:
            return f, bbox
        sz = max(min_sz, int(sz * 0.90))
    f = ImageFont.truetype(str(ttf), min_sz)
    return f, dummy.textbbox((0, 0), text, font=f, stroke_width=2)


def render_uniform_caption(ttf: Path, text: str, fill=(255, 255, 255, 255),
                           stroke=(35, 16, 48, 225), font_sz: int = 82, canvas_h: int = 130) -> Image.Image:
    """Render any bottom HUD caption at a STRICTLY UNIFORM font height (font_sz on canvas_h)
    with natural 1:1 aspect ratio so short & long captions share the exact same letter size
    and NEVER get squashed when displayed at uniform UI height h=34!"""
    dummy = ImageDraw.Draw(Image.new("RGBA", (16, 16)))
    f = ImageFont.truetype(str(ttf), font_sz)
    sw = max(3, font_sz // 22)
    bb = dummy.textbbox((0, 0), text, font=f, stroke_width=sw)
    tw = bb[2] - bb[0]
    th = bb[3] - bb[1]
    pad_x = 24
    w = max(140, int(round(tw + pad_x * 2)))
    h = canvas_h
    im = Image.new("RGBA", (w, h), (0, 0, 0, 0))
    draw = ImageDraw.Draw(im)
    x = (w - tw) / 2.0 - bb[0]
    # Center vertically using consistent ascent/descent metrics (sample "Ay" so captions with/without descenders align!)
    ref_bb = dummy.textbbox((0, 0), "Ay", font=f, stroke_width=sw)
    ref_h = ref_bb[3] - ref_bb[1]
    y = (h - ref_h) / 2.0 - ref_bb[1]
    draw.text((x + max(2, sw), y + max(2, sw)), text, font=f, fill=(25, 10, 35, 130))
    draw.text((x, y), text, font=f, fill=fill, stroke_width=sw, stroke_fill=stroke)
    return im


def draw_centered_text(im: Image.Image, ttf: Path, text: str, fill=(255, 255, 255, 255),
                       stroke=(35, 16, 48, 225), underline=False, pad_x=0.06, pad_y=0.14,
                       max_sz=640, y_center_frac=0.50):
    w, h = im.size
    draw = ImageDraw.Draw(im)
    max_w = int(w * (1.0 - 2 * pad_x))
    max_h = int(h * (1.0 - 2 * pad_y))
    font, bbox = fit_font(ttf, text, max_w, max_h, start_sz=max_sz)
    sw = max(2, font.size // 22)
    tw = bbox[2] - bbox[0]
    th = bbox[3] - bbox[1]
    x = (w - tw) / 2.0 - bbox[0]
    y = h * y_center_frac - th / 2.0 - bbox[1]
    # Soft MiSide shadow
    draw.text((x + max(2, sw), y + max(2, sw)), text, font=font, fill=(25, 10, 35, 130))
    draw.text((x, y), text, font=font, fill=fill, stroke_width=sw, stroke_fill=stroke)
    if underline:
        uy = int(y + bbox[3] + max(4, font.size // 12))
        ul_h = max(4, font.size // 18)
        ux0 = int((w - tw) / 2.0)
        ux1 = int((w + tw) / 2.0)
        draw.rectangle((ux0, uy, ux1, uy + ul_h), fill=fill)
    return im


def wrap_lines(draw, text: str, font, max_w: int, stroke_width: int = 3) -> list[str]:
    words = text.split(" ")
    wrapped = []
    cur = ""
    for w in words:
        cand = w if not cur else (cur + " " + w)
        bb = draw.textbbox((0, 0), cand, font=font, stroke_width=stroke_width)
        if (bb[2] - bb[0]) <= max_w or not cur:
            cur = cand
        else:
            wrapped.append(cur)
            cur = w
    if cur:
        wrapped.append(cur)
    return wrapped


def compute_uniform_diff_body_size(ttf: Path, size, all_line_lists: list[list[str]], title_sz: int = 76) -> int:
    w, h = size
    draw = ImageDraw.Draw(Image.new("RGBA", (w, h)))
    max_w = w - 68  # 34px left + 34px right margin
    y_start = 18 + title_sz + 30
    avail_h = (h - 22) - y_start
    for sz in range(min(66, title_sz - 12), 28, -2):
        f = ImageFont.truetype(str(ttf), sz)
        sw = max(3, sz // 18)
        line_step = int(sz * 1.24)
        para_gap = max(8, sz // 5)
        fits_all = True
        for lines in all_line_lists:
            total_h = 0
            for idx, ln in enumerate(lines):
                vlines = wrap_lines(draw, ln, f, max_w, stroke_width=sw)
                total_h += len(vlines) * line_step
                if idx < len(lines) - 1:
                    total_h += para_gap
            if total_h > avail_h:
                fits_all = False
                break
        if fits_all:
            return sz
    return 36


def render_diff_box(ttf: Path, size, title_prefix: str, title_val: str, title_val_color, lines: list[str], body_color=None, body_sz: int = 56, title_sz: int = 76):
    w, h = size
    im = Image.new("RGBA", (w, h), (22, 12, 32, 205))
    draw = ImageDraw.Draw(im)
    if body_color is None:
        body_color = (255, 248, 255, 255)
    prefix_color = body_color if body_color != (255, 248, 255, 255) else (255, 255, 255, 255)
    border_col = title_val_color if body_color != (255, 248, 255, 255) else (255, 245, 255, 255)
    draw.rectangle((6, 6, w - 7, h - 7), outline=border_col, width=10)

    # Larger bold title line (Difficulty stays the biggest line across all 5 modes!)
    title_sw = max(4, title_sz // 18)
    f_title = ImageFont.truetype(str(ttf), title_sz)
    b1 = draw.textbbox((0, 0), title_prefix, font=f_title, stroke_width=title_sw)
    b2 = draw.textbbox((0, 0), title_val, font=f_title, stroke_width=title_sw)
    w1, w2 = b1[2] - b1[0], b2[2] - b2[0]
    total_w = w1 + w2
    if total_w > w - 64:
        f_title = ImageFont.truetype(str(ttf), int(title_sz * (w - 64) / total_w))
        b1 = draw.textbbox((0, 0), title_prefix, font=f_title, stroke_width=title_sw)
        b2 = draw.textbbox((0, 0), title_val, font=f_title, stroke_width=title_sw)
        w1, w2 = b1[2] - b1[0], b2[2] - b2[0]
        total_w = w1 + w2
    tx = (w - total_w) / 2.0
    ty = 14
    draw.text((tx, ty), title_prefix, font=f_title, fill=prefix_color, stroke_width=title_sw, stroke_fill=(35, 16, 48, 225))
    draw.text((tx + w1, ty), title_val, font=f_title, fill=title_val_color, stroke_width=title_sw, stroke_fill=(35, 16, 48, 225))
    draw.rectangle((int(tx), ty + f_title.size + 10, int(tx + total_w), ty + f_title.size + 16), fill=border_col)

    # STRICTLY UNIFORM, LARGE, LEFT-ALIGNED body lines across ALL 5 difficulty boxes!
    body_sw = max(3, body_sz // 18)
    f_body = ImageFont.truetype(str(ttf), body_sz)
    left_x = 34
    max_w = w - left_x * 2
    line_step = int(body_sz * 1.22)
    para_gap = 10

    y = ty + f_title.size + 24
    for idx, line in enumerate(lines):
        vlines = wrap_lines(draw, line, f_body, max_w, stroke_width=body_sw)
        for vl in vlines:
            draw.text((left_x, y), vl, font=f_body, fill=body_color, stroke_width=body_sw, stroke_fill=(35, 16, 48, 225))
            y += line_step
        if idx < len(lines) - 1:
            y += para_gap
    return im


def render_multiline(ttf: Path, size, lines: list[str], fill=(255, 255, 255, 255),
                     sub_fill=(255, 225, 245, 255), stroke=(35, 16, 48, 230), pad_x=0.06, pad_y=0.12):
    w, h = size
    im = Image.new("RGBA", (w, h), (0, 0, 0, 0))
    draw = ImageDraw.Draw(im)
    usable_h = h * (1.0 - 2 * pad_y)
    line_h = usable_h / max(1, len(lines))
    y_cur = h * pad_y
    for i, text in enumerate(lines):
        col = fill if i == 0 else sub_fill
        f, bb = fit_font(ttf, text, int(w * (1.0 - 2 * pad_x)), int(line_h * 0.85), start_sz=220, min_sz=16)
        sw = max(2, f.size // 22)
        tw, th = bb[2] - bb[0], bb[3] - bb[1]
        x = (w - tw) / 2.0 - bb[0]
        y = y_cur + (line_h - th) / 2.0 - bb[1]
        draw.text((x + 2, y + 2), text, font=f, fill=(25, 10, 35, 130))
        draw.text((x, y), text, font=f, fill=col, stroke_width=sw, stroke_fill=stroke)
        y_cur += line_h
    return im


def strip_outer_black_bg(im: Image.Image, black_thresh: int = 26) -> Image.Image:
    """Flood-fill outer connected near-black background pixels to transparent while preserving interior dark outlines."""
    from collections import deque
    arr = np.array(im.convert("RGBA"), dtype=np.uint8)
    h, w = arr.shape[:2]
    is_dark = np.max(arr[:, :, :3], axis=2) <= black_thresh
    visited = np.zeros((h, w), dtype=bool)
    q = deque()
    for x in range(w):
        if is_dark[0, x]:
            visited[0, x] = True; q.append((0, x))
        if is_dark[h - 1, x] and not visited[h - 1, x]:
            visited[h - 1, x] = True; q.append((h - 1, x))
    for y in range(h):
        if is_dark[y, 0] and not visited[y, 0]:
            visited[y, 0] = True; q.append((y, 0))
        if is_dark[y, w - 1] and not visited[y, w - 1]:
            visited[y, w - 1] = True; q.append((y, w - 1))
    while q:
        cy, cx = q.popleft()
        for ny, nx in ((cy - 1, cx), (cy + 1, cx), (cy, cx - 1), (cy, cx + 1)):
            if 0 <= ny < h and 0 <= nx < w and not visited[ny, nx] and is_dark[ny, nx]:
                visited[ny, nx] = True
                q.append((ny, nx))
    arr[visited, 3] = 0
    # Soft 1px anti-alias feather on dark fringe pixels directly adjacent to removed background
    adj = np.zeros((h, w), dtype=bool)
    adj[1:, :] |= visited[:-1, :]
    adj[:-1, :] |= visited[1:, :]
    adj[:, 1:] |= visited[:, :-1]
    adj[:, :-1] |= visited[:, 1:]
    fringe = adj & (~visited)
    lum = np.max(arr[:, :, :3], axis=2).astype(np.float32)
    soft_mask = fringe & (lum < 72.0)
    arr[soft_mask, 3] = np.clip((lum[soft_mask] - black_thresh) / (72.0 - black_thresh) * 255.0, 0, 255).astype(np.uint8)
    return Image.fromarray(arr, "RGBA")


def draw_four_point_star(draw: ImageDraw.ImageDraw, cx: float, cy: float, r_outer: float, r_inner: float,
                         fill, outline=None, outline_w: int = 0):
    pts = []
    for k in range(8):
        ang = k * (np.pi / 4.0) - np.pi / 2.0
        r = r_outer if (k % 2 == 0) else r_inner
        pts.append((cx + np.cos(ang) * r, cy + np.sin(ang) * r))
    draw.polygon(pts, fill=fill, outline=outline)
    if outline and outline_w > 1:
        draw.line(pts + [pts[0]], fill=outline, width=outline_w, joint="curve")


def render_citlali_main_logo(ttf: Path, size=(1804, 1020)) -> Image.Image:
    """Redesigned stylized Main Menu 'CITLALI' title logo blending MiSide's crisp rounded anime aesthetic
    with Citlali's Cryo-starlight & sakura-lavender palette: pearlescent multi-stop gradient letters,
    glossy upper highlight, double anime sticker rim (white inner + deep plum-violet outer + soft neon glow),
    geometric 4-point starlight sparkles, and a sleek diamond-centered gradient underline."""
    w, h = size
    canvas = Image.new("RGBA", (w, h), (0, 0, 0, 0))

    text = "CITLALI"
    # Fit bold MiSide rounded letters generously across the canvas with comfortable padding for glow & ornaments
    font, bbox = fit_font(ttf, text, int(w * 0.84), int(h * 0.50), start_sz=520)
    tw = bbox[2] - bbox[0]
    th = bbox[3] - bbox[1]
    tx = (w - tw) / 2.0 - bbox[0]
    ty = h * 0.455 - th / 2.0 - bbox[1]

    outer_sw = max(16, int(font.size * 0.060))
    inner_sw = max(7, int(font.size * 0.024))

    # 1) Soft luminous pastel sakura-lavender outer aura glow
    glow_layer = Image.new("RGBA", (w, h), (0, 0, 0, 0))
    gd = ImageDraw.Draw(glow_layer)
    gd.text((tx, ty), text, font=font, fill=(255, 145, 215, 210),
            stroke_width=outer_sw + 10, stroke_fill=(195, 130, 255, 220))
    glow_layer = glow_layer.filter(ImageFilter.GaussianBlur(radius=22))
    canvas = Image.alpha_composite(canvas, glow_layer)

    # 2) Crisp deep-violet 3D-style anime drop shadow (offset down-right)
    shadow_layer = Image.new("RGBA", (w, h), (0, 0, 0, 0))
    sd = ImageDraw.Draw(shadow_layer)
    sd.text((tx + 12, ty + 18), text, font=font, fill=(32, 11, 56, 225),
            stroke_width=outer_sw + 2, stroke_fill=(32, 11, 56, 225))
    shadow_layer = shadow_layer.filter(ImageFilter.GaussianBlur(radius=4))
    canvas = Image.alpha_composite(canvas, shadow_layer)

    # 3) Deep plum-indigo anime outer contour stroke
    outer_layer = Image.new("RGBA", (w, h), (0, 0, 0, 0))
    od = ImageDraw.Draw(outer_layer)
    od.text((tx, ty), text, font=font, fill=(44, 18, 72, 255),
            stroke_width=outer_sw, stroke_fill=(44, 18, 72, 255))
    canvas = Image.alpha_composite(canvas, outer_layer)

    # 4) Crisp bright white inner sticker rim
    rim_layer = Image.new("RGBA", (w, h), (0, 0, 0, 0))
    rd = ImageDraw.Draw(rim_layer)
    rd.text((tx, ty), text, font=font, fill=(255, 255, 255, 255),
            stroke_width=inner_sw, stroke_fill=(255, 255, 255, 255))
    canvas = Image.alpha_composite(canvas, rim_layer)

    # 5) Multi-stop pearlescent Cryo-white -> ice-periwinkle -> sakura-pink gradient fill inside the letters
    mask = Image.new("L", (w, h), 0)
    md = ImageDraw.Draw(mask)
    md.text((tx, ty), text, font=font, fill=255)
    mask_arr = np.array(mask, dtype=np.uint8)

    y_top = max(0, int(ty + bbox[1]))
    y_bot = min(h - 1, int(ty + bbox[3]))
    span = max(1.0, float(y_bot - y_top))
    yy = np.clip((np.arange(h, dtype=np.float32) - y_top) / span, 0.0, 1.0)[:, None]
    xx = (np.arange(w, dtype=np.float32) / float(w))[None, :]

    # 4-stop vertical pastel gradient: snow-white -> cryo-ice-blue -> soft lavender -> warm sakura pink
    stops = np.array([0.00, 0.34, 0.68, 1.00], dtype=np.float32)
    cols = np.array([
        [255.0, 255.0, 255.0],
        [226.0, 238.0, 255.0],
        [222.0, 190.0, 255.0],
        [255.0, 152.0, 212.0],
    ], dtype=np.float32)
    grad = np.zeros((h, w, 4), dtype=np.uint8)
    for c in range(3):
        ch = np.interp(yy, stops, cols[:, c])
        # Subtle warm-to-cool horizontal shimmer across the word
        ch = np.clip(ch + (10.0 * np.sin(xx * np.pi) if c == 2 else 0.0), 0.0, 255.0)
        grad[:, :, c] = np.broadcast_to(ch, (h, w)).astype(np.uint8)
    grad[:, :, 3] = mask_arr
    canvas = Image.alpha_composite(canvas, Image.fromarray(grad, "RGBA"))

    # 6) Subtle curved anime specular gloss band across the upper ~40% of the letters
    gloss = np.zeros((h, w, 4), dtype=np.uint8)
    wave_y = 0.38 + 0.05 * np.sin(xx * np.pi * 2.0 - 0.5)
    in_gloss = (yy < wave_y) & (yy > 0.04)
    gloss_alpha = np.where(in_gloss, (1.0 - yy / np.maximum(wave_y, 0.05)) * 110.0, 0.0)
    gloss[:, :, 0] = 255
    gloss[:, :, 1] = 255
    gloss[:, :, 2] = 255
    gloss[:, :, 3] = np.minimum(mask_arr, np.clip(gloss_alpha, 0, 255).astype(np.uint8))
    canvas = Image.alpha_composite(canvas, Image.fromarray(gloss, "RGBA"))

    # 7) Sleek tapered gradient underline bar + centered Cryo-Sakura star-diamond emblem
    orn = Image.new("RGBA", (w, h), (0, 0, 0, 0))
    odraw = ImageDraw.Draw(orn)
    bar_y = int(y_bot + max(58, int(th * 0.21)))
    bar_half_w = int(tw * 0.44)
    cx = w // 2
    # Tapered horizontal ribbon left & right of center diamond
    gap = 46
    for side in (-1, 1):
        x_in = cx + side * gap
        x_out = cx + side * bar_half_w
        poly = [
            (x_in, bar_y - 8),
            (x_out, bar_y - 2),
            (x_out, bar_y + 2),
            (x_in, bar_y + 8),
        ]
        # Dark outline behind ribbon
        poly_bg = [
            (x_in - side * 4, bar_y - 14),
            (x_out + side * 6, bar_y - 7),
            (x_out + side * 6, bar_y + 7),
            (x_in - side * 4, bar_y + 14),
        ]
        odraw.polygon(poly_bg, fill=(44, 18, 72, 240))
        odraw.polygon(poly, fill=(246, 224, 255, 255))

    # Center faceted star-diamond emblem
    draw_four_point_star(odraw, cx, bar_y, 38, 15, fill=(44, 18, 72, 250))
    draw_four_point_star(odraw, cx, bar_y, 30, 11, fill=(255, 255, 255, 255))
    draw_four_point_star(odraw, cx, bar_y, 19, 7, fill=(255, 162, 218, 255))

    # Flanking small diamond dots along the ribbon
    for side in (-1, 1):
        dx = cx + side * int(bar_half_w * 0.56)
        draw_four_point_star(odraw, dx, bar_y, 15, 6, fill=(44, 18, 72, 240))
        draw_four_point_star(odraw, dx, bar_y, 10, 4, fill=(210, 238, 255, 255))

    # 8) Tasteful Citlali Cryo/Starlight 4-point sparkles accenting the title corners
    x_left = int(tx + bbox[0])
    x_right = int(tx + bbox[2])
    sparkles = [
        (x_left - 28, y_top + 14, 46, 14, (220, 244, 255, 255)),   # Big star top-left of 'C'
        (x_left + 42, y_top - 42, 22, 7,  (255, 188, 232, 255)),   # Mini pink star above 'C'
        (x_left + int(tw * 0.44), y_top - 52, 28, 9, (255, 255, 255, 255)),  # Star above center
        (x_right + 28, y_top + 38, 34, 11, (255, 192, 234, 255)),  # Pink star top-right of 'I'
        (x_right - 14, y_bot + 10, 26, 8,  (220, 244, 255, 255)),  # Cryo star bottom-right
    ]
    for sx, sy, ro, ri, scol in sparkles:
        # Soft glow behind each sparkle
        draw_four_point_star(odraw, sx, sy, ro + 8, ri + 4, fill=(44, 18, 72, 225))
        draw_four_point_star(odraw, sx, sy, ro, ri, fill=scol)
        draw_four_point_star(odraw, sx, sy, ro * 0.52, ri * 0.52, fill=(255, 255, 255, 255))

    canvas = Image.alpha_composite(canvas, orn)
    return canvas


def render_are_you_sure(ttf: Path, orig_im: Image.Image) -> Image.Image:
    w, h = orig_im.size
    im = Image.new("RGBA", (w, h), (23, 13, 36, 242))
    draw = ImageDraw.Draw(im)
    draw.rectangle((6, 6, w - 7, h - 7), outline=(242, 217, 255, 245), width=8)
    # Preserve the cute chibi Citlali sticker from the lower half of the original AreYouSureMenu
    # with its opaque black background cleanly flood-fill removed!
    chibi_crop = orig_im.crop((int(w * 0.36), int(h * 0.44), int(w * 0.64), int(h * 0.96)))
    chibi_clean = strip_outer_black_bg(chibi_crop)
    im.alpha_composite(chibi_clean, (int(w * 0.36), int(h * 0.44)))
    lines = ["Are you sure you want to end the game?", "Citlali will miss you"]
    f1, b1 = fit_font(ttf, lines[0], w - 90, 90, start_sz=62)
    f2, b2 = fit_font(ttf, lines[1], w - 120, 75, start_sz=54)
    draw.text(((w - (b1[2] - b1[0])) / 2.0, 48), lines[0], font=f1, fill=(255, 255, 255, 255), stroke_width=3, stroke_fill=(35, 16, 48, 220))
    draw.text(((w - (b2[2] - b2[0])) / 2.0, 132), lines[1], font=f2, fill=(255, 195, 235, 255), stroke_width=3, stroke_fill=(35, 16, 48, 220))
    return im


def render_remove_beartrap(ttf: Path, size) -> Image.Image:
    w, h = size
    im = Image.new("RGBA", (w, h), (0, 0, 0, 0))
    draw = ImageDraw.Draw(im)
    pad = 24
    draw.ellipse((pad, pad, w - pad, h - pad), outline=(240, 38, 52, 255), width=22)
    f1, b1 = fit_font(ttf, "HOLD (F)", int(w * 0.68), int(h * 0.22), start_sz=96)
    f2, b2 = fit_font(ttf, "TO REMOVE", int(w * 0.72), int(h * 0.20), start_sz=82)
    sw1 = max(2, f1.size // 20)
    sw2 = max(2, f2.size // 20)
    x1 = (w - (b1[2] - b1[0])) / 2.0 - b1[0]
    y1 = h * 0.38 - (b1[3] - b1[1]) / 2.0 - b1[1]
    x2 = (w - (b2[2] - b2[0])) / 2.0 - b2[0]
    y2 = h * 0.61 - (b2[3] - b2[1]) / 2.0 - b2[1]
    draw.text((x1, y1), "HOLD (F)", font=f1, fill=(255, 255, 255, 255), stroke_width=sw1, stroke_fill=(35, 16, 48, 225))
    draw.text((x2, y2), "TO REMOVE", font=f2, fill=(255, 255, 255, 255), stroke_width=sw2, stroke_fill=(35, 16, 48, 225))
    return im


def render_shoot_text(ttf: Path, size) -> Image.Image:
    w, h = size
    im = Image.new("RGBA", (w, h), (0, 0, 0, 0))
    draw = ImageDraw.Draw(im)
    # Clean mouse icon on left (left button filled white)
    mx0, my0, mx1, my1 = 55, 70, 275, 410
    draw.rounded_rectangle((mx0, my0, mx1, my1), radius=105, outline=(255, 255, 255, 255), width=14)
    mid_x = (mx0 + mx1) // 2
    mid_y = my0 + 145
    draw.pieslice((mx0 + 7, my0 + 7, mx1 - 7, my0 + 220), 180, 270, fill=(255, 255, 255, 255))
    draw.rectangle((mx0 + 7, my0 + 110, mid_x, mid_y), fill=(255, 255, 255, 255))
    draw.line((mx0 + 6, mid_y, mx1 - 6, mid_y), fill=(255, 255, 255, 255), width=12)
    draw.line((mid_x, my0 + 6, mid_x, mid_y), fill=(255, 255, 255, 255), width=12)
    f, bb = fit_font(ttf, "= Shoot", w - 340, int(h * 0.56), start_sz=200)
    sw = max(3, f.size // 22)
    x = 325 - bb[0]
    y = h * 0.50 - (bb[3] - bb[1]) / 2.0 - bb[1]
    draw.text((x + 3, y + 3), "= Shoot", font=f, fill=(25, 10, 35, 130))
    draw.text((x, y), "= Shoot", font=f, fill=(255, 255, 255, 255), stroke_width=sw, stroke_fill=(35, 16, 48, 225))
    return im


def render_veva_brunn(ttf: Path, size) -> Image.Image:
    w, h = size
    im = Image.new("RGBA", (w, h), (0, 0, 0, 0))
    draw = ImageDraw.Draw(im)
    f, bb = fit_font(ttf, "Hold (F) to", int(w * 0.56), int(h * 0.42), start_sz=150)
    sw = max(3, f.size // 22)
    x = 75 - bb[0]
    y = h * 0.50 - (bb[3] - bb[1]) / 2.0 - bb[1]
    draw.text((x + 3, y + 3), "Hold (F) to", font=f, fill=(25, 10, 35, 130))
    draw.text((x, y), "Hold (F) to", font=f, fill=(255, 255, 255, 255), stroke_width=sw, stroke_fill=(35, 16, 48, 225))
    # Clean circular rotate arrow on right
    cx, cy, rad = int(w * 0.78), int(h * 0.50), 108
    draw.arc((cx - rad, cy - rad, cx + rad, cy + rad), start=35, end=330, fill=(255, 255, 255, 255), width=16)
    draw.polygon([(cx + rad + 22, cy - 30), (cx + rad - 28, cy - 52), (cx + rad - 12, cy + 4)], fill=(255, 255, 255, 255))
    return im


def render_controls_panel(ttf: Path, size) -> Image.Image:
    w, h = size
    im = Image.new("RGBA", (w, h), (0, 0, 0, 0))
    draw = ImageDraw.Draw(im)
    lines = [
        "(W, A, S, D) = Move",
        "(E) = Pick up / Interact",
        "(Space) = Drop",
        "(F) = Remove beartraps / Use",
        "(C or Ctrl) = Crouch",
        "(Left Mouse button) = Shoot",
    ]
    f = ImageFont.truetype(str(ttf), 62)
    y = 22
    for line in lines:
        draw.text((34, y), line, font=f, fill=(255, 255, 255, 255), stroke_width=4, stroke_fill=(35, 16, 48, 230))
        y += 94
    return im


def build_all_textures(ttf: Path):
    # Load original AreYouSureMenu so we keep the chibi Citlali sticker
    sa3 = UnityPy.load(str(GRANNY_SA3))
    orig_sa3 = {}
    for o in sa3.objects:
        if o.type.name == "Texture2D" and o.peek_name() == "AreYouSureMenu":
            orig_sa3["AreYouSureMenu"] = o.read().image.convert("RGBA")

    out = {}
    pink = (255, 120, 185, 255)
    purple = (210, 115, 255, 255)
    white = (255, 255, 255, 255)
    soft_pink = (255, 195, 235, 255)
    gold = (255, 200, 90, 255)

    # --- Menu & Options (sharedassets1.assets) ---
    # Uniform font cap for option checkbox/section labels so VSync & Music match Extra locks & Image Effects!
    menu_simple = [
        ("PlayButton", (1920, 1100), "PLAY", white, False, 640),
        ("QuitText", (1920, 600), "QUIT", white, False, 640),
        ("OptionsText", (1200, 480), "Options", white, True, 240),
        ("ContinueButton 1", (1920, 1100), "CONTINUE", white, False, 640),
        ("LoadingText", (800, 200), "Loading...", white, False, 160),
        ("DifficultyText", (1200, 480), "Difficulty", white, False, 190),
        ("ExtraLocksText", (1200, 480), "Extra locks", white, False, 190),
        ("LimpingOnOffText", (1200, 480), "Limping On/Off", white, False, 190),
        ("MusicText", (1200, 480), "Music", white, False, 190),
        ("VolumeText", (1200, 480), "Volume", white, False, 190),
        ("GraphicsText", (1200, 480), "Graphics", white, True, 220),
        ("QualityText", (1200, 480), "Quality", white, False, 190),
        ("ImageEffectsText", (1200, 480), "Image Effects", white, False, 175),
        ("VSyncText", (1200, 480), "VSync", white, False, 175),
        ("ResolutionText", (1200, 480), "Resolution", white, False, 150),
        ("GameThemeText", (800, 200), "Game Theme", gold, False, 140),
        ("LightSourcesText", (1200, 480), "Light sources", white, False, 150),
    ]
    for name, sz, txt, col, ul, cap_sz in menu_simple:
        im = Image.new("RGBA", sz, (0, 0, 0, 0))
        draw_centered_text(im, ttf, txt, fill=col, underline=ul, max_sz=cap_sz)
        out[name] = im
    out["GrannyText"] = render_citlali_main_logo(ttf, (1804, 1020))

    pink_red = (255, 72, 128, 255)
    diff_box_size = (1080, 600)  # Exact 1.80:1 aspect ratio matching level1 Diff*Text (179.8 x 100.0)
    diff_specs = [
        ("DiffTextNormal", "Normal", white, None, [
            "*Citlali moves at a normal speed, just a bit slower than you",
            "*You can't take the card from her pocket even when she's awake",
            "*Creaking floors",
        ]),
        ("DiffEasyText4", "Easy", white, None, [
            "*Citlali moves a bit slower because she's drunk",
            "*You can take the card from her pocket even when she's awake",
            "* No creaking floors",
        ]),
        ("DiffHardText3", "Hard", white, None, [
            "*Citlali moves at the same speed as you",
            "*One extra lock on the maindoor",
            "*Creaking floors",
        ]),
        ("DiffExtremeText3", "Yandere", pink_red, pink_red, [
            "*Citlali uses a special Nightsoul power, reaching a speed of 10,000 km/h",
            "*She can only be knocked out for 5 seconds",
        ]),
        ("DiffPractiseText2", "La peace", white, None, [
            "*Citlali will not attack you",
            "*I'm not adding a \"flap-flap with Citlali\" feature while she's sleeping, so don't even think about it",
        ]),
    ]
    uniform_diff_body_sz = compute_uniform_diff_body_size(ttf, diff_box_size, [s[4] for s in diff_specs], title_sz=76)
    print(f"Difficulty boxes uniform body_sz={uniform_diff_body_sz}px on {diff_box_size} (title=76px, left-aligned)")
    for tex_name, mode_val, val_col, body_col, lines in diff_specs:
        out[tex_name] = render_diff_box(
            ttf, diff_box_size, "Difficulty: ", mode_val, val_col, lines,
            body_color=body_col, body_sz=uniform_diff_body_sz, title_sz=76,
        )

    # --- Gameplay Days, Pause Menu, Game Over, Status & Item Captions (sharedassets3.assets) ---
    out["Day1"] = draw_centered_text(Image.new("RGBA", (1200, 480), (0, 0, 0, 0)), ttf, "DAY 1", fill=white)
    out["Day2"] = draw_centered_text(Image.new("RGBA", (1200, 480), (0, 0, 0, 0)), ttf, "DAY 2", fill=white)
    out["Day3"] = draw_centered_text(Image.new("RGBA", (1200, 480), (0, 0, 0, 0)), ttf, "DAY 3", fill=white)
    out["Day4"] = draw_centered_text(Image.new("RGBA", (1200, 480), (0, 0, 0, 0)), ttf, "DAY 4", fill=white)
    out["Day5"] = draw_centered_text(Image.new("RGBA", (1200, 480), (0, 0, 0, 0)), ttf, "DAY 5", fill=white)
    out["Day5TheLastDay"] = render_multiline(ttf, (1900, 900), ["DAY 5", "(THE LAST DAY)"], fill=white, sub_fill=pink)
    out["Day6TheLastDay"] = render_multiline(ttf, (1900, 900), ["DAY 6", "(THE LAST DAY)"], fill=white, sub_fill=pink)
    out["BonusDayTheLastDay"] = render_multiline(ttf, (1900, 900), ["BONUS DAY", "(THE LAST DAY)"], fill=white, sub_fill=pink)
    out["GameOverText"] = draw_centered_text(Image.new("RGBA", (900, 400), (0, 0, 0, 0)), ttf, "Game Over", fill=pink)
    out["TheEndText"] = draw_centered_text(Image.new("RGBA", (1000, 500), (0, 0, 0, 0)), ttf, "The End", fill=white)
    out["ResumeButtonText"] = draw_centered_text(Image.new("RGBA", (1920, 600), (0, 0, 0, 0)), ttf, "RESUME", fill=white)
    out["MainMenuButtonText"] = draw_centered_text(Image.new("RGBA", (1920, 600), (0, 0, 0, 0)), ttf, "MAIN MENU", fill=white)
    out["YesButton"] = draw_centered_text(Image.new("RGBA", (800, 500), (0, 0, 0, 0)), ttf, "Yes", fill=white)
    out["NoButton"] = draw_centered_text(Image.new("RGBA", (800, 500), (0, 0, 0, 0)), ttf, "No", fill=white)
    out["ControlsText2"] = draw_centered_text(Image.new("RGBA", (1200, 480), (0, 0, 0, 0)), ttf, "Controls", fill=white, underline=True)
    out["ControlsText4"] = render_controls_panel(ttf, (1200, 600))
    out["MouseSensitivityText"] = draw_centered_text(Image.new("RGBA", (1200, 480), (0, 0, 0, 0)), ttf, "Mouse sensitivity", fill=white)
    out["SpaceToDropText2"] = draw_centered_text(Image.new("RGBA", (1000, 300), (0, 0, 0, 0)), ttf, "(Space) to drop", fill=white)
    if "AreYouSureMenu" in orig_sa3:
        out["AreYouSureMenu"] = render_are_you_sure(ttf, orig_sa3["AreYouSureMenu"])

    # Top-of-screen banners keep their native Granny aspect ratio (GrannyIsGone_* & ExtraDayText2)
    top_banners = [
        ("GrannyIsGoneText1", (1134, 200), "Citlali will wake up in 1 minutes", purple),
        ("GrannyIsGoneText2", (1134, 200), "Citlali will wake up in 2 minutes", purple),
        ("GrannyIsGoneText3", (1134, 200), "Citlali will wake up in 30 seconds", purple),
        ("GrannyIsGoneText4", (1134, 200), "Citlali will wake up in 5 seconds", purple),
        ("GrannyIsGoneText_Easy_Shot", (1134, 200), "Citlali will wake up in 2 minutes and 30 seconds", purple),
        ("GrannyIsGoneText_Normal_Shot", (1134, 200), "Citlali will wake up in 1 minutes and 30 seconds", purple),
        ("ExtraDayText2", (1114, 150), "Citlali has rewarded you with a bonus day in the house.", soft_pink),
    ]
    for name, sz, txt, col in top_banners:
        im = Image.new("RGBA", sz, (0, 0, 0, 0))
        draw_centered_text(im, ttf, txt, fill=col, pad_x=0.04, pad_y=0.14)
        out[name] = im

    # Non-bottom action prompts (buttons/car controls) keep their native aspect ratios
    action_prompts = [
        ("DriveForwardText", (800, 200), "Drive forward", white),
        ("DriveBackwardText", (800, 200), "Drive backward", white),
        ("StartCarText", (1024, 160), "Start the car", white),
        ("FillFuelText", (1000, 500), "Fill fuel", white),
        ("UseText", (1200, 480), "Use", white),
        ("SprayText", (1200, 480), "Spray", white),
        ("HelpText", (512, 256), "Help", white),
        ("PlaceplankaText2", (1200, 480), "(F) to place", white),
    ]
    for name, sz, txt, col in action_prompts:
        im = Image.new("RGBA", sz, (0, 0, 0, 0))
        draw_centered_text(im, ttf, txt, fill=col, pad_x=0.04, pad_y=0.14)
        out[name] = im

    # ALL bottom HUD item / need / status captions: STRICTLY UNIFORM font height (82px on 130px canvas)
    # and exact natural 1:1 width so EVERY caption shares identical letter height with ZERO squashing!
    bottom_captions = [
        ("TeddyText", "pillow", pink),
        ("iHaveToLeaveThisHouseText", "I need to find Paimon", white),
        ("HammerText", "Hammer", white),
        ("CuttingPliersText", "Cutting pliers", white),
        ("DangerousCuttinToolText", "A dangerous cutting tool", white),
        ("CrossbowText", "Crossbow", white),
        ("TranquilizerDartText", "Tranquilizer dart", white),
        ("PartOfaShotgun", "A part of a shotgun", white),
        ("ShotgunText", "Shotgun", white),
        ("ShotgunLoaded", "Shotgun loaded", white),
        ("AmmoText", "Ammo", white),
        ("BatteryText", "Battery", white),
        ("CarBatteryText", "Car battery", white),
        ("CarKeyText", "Car key", white),
        ("MasterKeyText", "Master key", white),
        ("PadlockKeyText", "Padlock key", white),
        ("SafeKeyText", "Safe key", white),
        ("WeaponKeyText", "Weapon key", white),
        ("PlayhouseKeyText", "Playhouse key", white),
        ("SpecialKeyText", "Special key", white),
        ("SpiderKeyText", "Spider key", white),
        ("SpiderKey", "Spider key", white),
        ("EnginePartText", "Engine part", white),
        ("SparkPlugText", "Spark plug", white),
        ("GasolineCanText", "Gasoline can", white),
        ("WrenchText", "Wrench", white),
        ("ScrewdriverText", "Screwdriver", white),
        ("PlankText", "Plank", white),
        ("MelonText", "Melon", white),
        ("MeatText", "Meat", white),
        ("BirdSeedText", "Bird seed", white),
        ("BookText", "Book", white),
        ("WinchHandleText", "Safe administrator card", white),
        ("cogwheelText", "Cogwheel", white),
        ("PadlockCodeText", "Padlock code", white),
        ("RemoteControlText", "Remote control", white),
        ("FreezeTrapText", "Freeze trap", white),
        ("PeppersprayText", "Pepper spray", white),
        ("PepperSprayText", "Pepper spray", white),
        ("FlashlightText 1", "Flashlight", white),
        ("FlashlightText", "Flashlight", white),
        ("AFlashlightText", "Flashlight", white),
        ("ALanternText", "A lantern", white),
        ("DeadRatText", "Dead rat", white),
        ("PieceOfPaintingText", "Piece of a painting", white),
        ("EmptyPlateText", "Empty plate", white),
        ("EmptyBowlText", "Empty bowl", white),
        ("ChainCutter", "A chain cutter", white),
        ("aRustyPadlockKey", "A rusty padlock key", white),
        ("aWheelCrank", "A wheel crank", white),
        ("aWoodenStick", "A wooden stick", white),
        ("DoorLockedText", "Locked", white),
        ("CantOpenDoorYet", "Can't open the door yet", white),
        ("ItsEmptyText", "It's empty", white),
        ("NeedHammerText", "Need hammer", white),
        ("NeedCuttingpliersText", "Need cutting pliers", white),
        ("NeedAshotgun", "Need a shotgun", white),
        ("IneedAcrossbowText", "I need a crossbow", white),
        ("NeedBatteryText", "Need battery", white),
        ("NeedCarBattery", "Need car battery", white),
        ("NeedCarKeyText2", "Need car key", white),
        ("NeedEnginePart", "Need engine part", white),
        ("NeedGasoline", "Need gasoline", white),
        ("NeedChainCutter", "Need chain cutter", white),
        ("NeedFindSwitch", "Need to find a switch", white),
        ("NeedMasterKeyText", "Need master key", white),
        ("NeedPadlockKeyText", "Need padlock key", white),
        ("NeedPadlockCodeText", "Need padlock code", white),
        ("NeedSafeKeyText", "Need safe key", white),
        ("NeedPlayhouseKeyText", "Need playhouse key", white),
        ("NeedScrewdriverText", "Need screwdriver", white),
        ("NeedScrewdriver", "I need a screwdriver", white),
        ("NeedWeaponKeyText", "Need weapon key", white),
        ("NeedWinchHandleText", "Need Safe administrator card", white),
        ("NeedWinchHandle", "I need Safe administrator card", white),
        ("NeedWrenchText", "Need wrench", white),
        ("NeedRemoteControlText", "Need remote control", white),
        ("NeedSpecialKey", "Need special key", white),
        ("NeedSpecialKeyText", "I need a special key", white),
        ("NeedSpiderKeyText", "Need spider key", white),
        ("NeedSpiderKey", "I need a spider key", white),
        ("NeedWheelCrankText", "Need wheel crank", white),
        ("NeedWheelCrank", "I need a wheel crank", white),
        ("NeedToGetCloserText", "Need to get closer", white),
        ("NeedToGetCloser", "I need to get closer.", white),
        ("NeedKindOfLever", "I need some kind of a lever", white),
        ("NeedRustyPadlockKey", "I need a rusty padlock key", white),
        ("NeedSparkPlug", "I need a spark plug", white),
        ("NotStartCarYet", "I can not start the car yet.", white),
        ("SaknasBitarAvTavlan", "There are pieces missing.", white),
        ("ShouldopenGarageDoorFirst", "I should probably open the garage door first.", white),
        ("MaybePutSomethingHere", "Maybe put something here", white),
        ("MaybeUsePlanksText", "Maybe use a plank here", white),
        ("SomethingMissingHereText", "Something is missing here", white),
        ("SomethingInsideMelonText2", "There is something inside the melon", white),
    ]
    for name, txt, col in bottom_captions:
        out[name] = render_uniform_caption(ttf, txt, fill=col, font_sz=82, canvas_h=130)

    out["PlacedExtraLockOnDoor2"] = render_multiline(
        ttf, (1200, 220),
        ["You are too good.", "Citlali has placed an extra lock on the main door."],
        fill=white, sub_fill=soft_pink, pad_x=0.04, pad_y=0.08,
    )
    out["RemoveBeartrapText"] = render_remove_beartrap(ttf, (500, 500))
    out["ShootText"] = render_shoot_text(ttf, (1200, 480))
    out["VevaBrunnText 2"] = render_veva_brunn(ttf, (1000, 500))

    return out


def main():
    ttf = extract_miside_font()
    textures = build_all_textures(ttf)

    # Save visual preview sheet of the rendered MiSide-font Menu & Day textures
    # Pack into gzip-compressed MIFNT001 (resize oversized textures down so payload stays crisp & compact!)
    OUT_BIN.parent.mkdir(parents=True, exist_ok=True)
    buf = io.BytesIO()
    buf.write(b"MIFNT001")
    buf.write(struct.pack("<i", len(textures)))
    for name, im in textures.items():
        # Keep redesigned Main Menu CITLALI logo razor-sharp (1280px wide); preserve uniform bottom captions
        cap_w = 1280 if name == "GrannyText" else (1100 if im.height <= 140 else 640)
        if im.width > cap_w:
            nh = max(32, int(round(im.height * (float(cap_w) / im.width))))
            im = im.resize((cap_w, nh), Image.Resampling.LANCZOS)
        flipped = im.transpose(Image.Transpose.FLIP_TOP_BOTTOM)
        raw = flipped.tobytes("raw", "RGBA")
        nb = name.encode("utf-8")
        buf.write(struct.pack("<i", len(nb)))
        buf.write(nb)
        buf.write(struct.pack("<iii", im.width, im.height, len(raw)))
        buf.write(raw)
    raw_bytes = buf.getvalue()
    OUT_BIN.write_bytes(gzip.compress(raw_bytes, compresslevel=6, mtime=0))
    shutil.rmtree(UNITY_FONT_DIR, ignore_errors=True)
    print(f"Wrote gzip {OUT_BIN.name}: count={len(textures)} raw={len(raw_bytes)/1e6:.2f}MB gz={OUT_BIN.stat().st_size/1e6:.2f}MB")


if __name__ == "__main__":
    main()
