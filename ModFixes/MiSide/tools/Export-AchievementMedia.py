"""Pack Achievement & Card media into build/miside-achievement-audio.bin (MIACH003):
  - orb.mp3 raw float32 PCM (44100 Hz mono) + 120 Hz RMS beat envelope
  - Crisp MiSide-font RGBA32 UI textures:
      ACHIEVEMENTS, BACK, eat,
      "I should do something to unlock it",
      "Need Safe administrator card"
  - Safe administrator card texture (1024x512):
      Left half (Front +Z): light pink + dark pink border + Citlali emoji + "Safe administrator card"
      Right half (Back -Z): plain blank light pink
  - Padlock Code base texture (1024x512):
      Left & right halves: pure white + black border
  - 10 crisp black digit glyphs (0..9, 96x140 RGBA32) for per-run random spaced 4-digit Padlock Code!
And stage F:/animation/Granny/New animation/dejavu.mp4 -> build/dejavu.mp4."""
import importlib.util
import shutil
import struct
import subprocess
import sys
from pathlib import Path
import numpy as np
from PIL import Image, ImageDraw, ImageFont

sys.path.insert(0, str(Path(__file__).resolve().parent))

FFMPEG = Path(r"F:\voice studio\ffmpeg.exe")
ORB_MP3 = Path(r"C:\Users\hauxn\Music\effect\minecraft\orb.mp3")
DEJAVU_MP4 = Path(r"F:\animation\Granny\New animation\dejavu.mp4")
CITLALI_EMOJI = Path(r"C:\Users\hauxn\OneDrive\Pictures\Icon_Emoji_Paimon%27s_Paintings_37_Citlali_2.webp")
BUILD = Path(r"F:\Granny\ModFixes\MiSide\build")
OUT_AUDIO = BUILD / "miside-achievement-audio.bin"
OUT_VIDEO = BUILD / "dejavu.mp4"


def load_font_helpers():
    spec = importlib.util.spec_from_file_location(
        "export_miside_fonts", Path(__file__).resolve().parent / "Export-MiSideFonts.py"
    )
    mod = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(mod)
    return mod


def to_unity_rgba(im: Image.Image):
    flipped = im.convert("RGBA").transpose(Image.Transpose.FLIP_TOP_BOTTOM)
    return im.width, im.height, flipped.tobytes("raw", "RGBA")


def render_menu_word(ttf: Path, size, text: str, font_size: int):
    w, h = size
    im = Image.new("RGBA", (w, h), (0, 0, 0, 0))
    draw = ImageDraw.Draw(im)
    f = ImageFont.truetype(str(ttf), font_size)
    sw = max(2, font_size // 22)
    bbox = draw.textbbox((0, 0), text, font=f, stroke_width=sw)
    tw = bbox[2] - bbox[0]
    th = bbox[3] - bbox[1]
    max_w = int(w * 0.94)
    if tw > max_w:
        font_size = int(font_size * max_w / tw)
        f = ImageFont.truetype(str(ttf), font_size)
        sw = max(2, font_size // 22)
        bbox = draw.textbbox((0, 0), text, font=f, stroke_width=sw)
        tw = bbox[2] - bbox[0]
        th = bbox[3] - bbox[1]
    x = (w - tw) / 2.0 - bbox[0]
    y = (h - th) / 2.0 - bbox[1]
    draw.text((x + max(2, sw), y + max(2, sw)), text, font=f, fill=(25, 10, 35, 130))
    draw.text((x, y), text, font=f, fill=(255, 255, 255, 255), stroke_width=sw, stroke_fill=(35, 16, 48, 225))
    return to_unity_rgba(im)


def render_safe_admin_card(ttf: Path):
    """1664x512 card texture (each half 832x512 = 1.625:1 matching Box01's exact 41.30:25.52 = 1.618:1 ratio -> ZERO stretch!):
    Left half [0..832]: Front face (+Z) -> light pink bg, dark pink border, Citlali emoji on top,
                        'Safe administrator card' below.
    Right half [832..1664]: Back face (-Z) -> completely blank light pink."""
    assert CITLALI_EMOJI.is_file(), f"Missing Citlali emoji: {CITLALI_EMOJI}"
    light_pink = (255, 214, 234, 255)
    dark_pink = (204, 40, 118, 255)
    text_color = (128, 18, 72, 255)

    hw, hh = 832, 512
    im = Image.new("RGBA", (hw * 2, hh), light_pink)
    draw = ImageDraw.Draw(im)

    # Front face border (x=0..831, y=0..511)
    bw = 22
    draw.rectangle((0, 0, hw - 1, hh - 1), outline=dark_pink, width=bw)

    # Citlali emoji centered in upper area of front half with 1:1 natural proportions
    emoji = Image.open(CITLALI_EMOJI).convert("RGBA")
    ebbox = emoji.getbbox()
    if ebbox:
        emoji = emoji.crop(ebbox)
    target_h = 310
    scale = min(560.0 / emoji.width, target_h / float(emoji.height))
    ew = max(1, int(round(emoji.width * scale)))
    eh = max(1, int(round(emoji.height * scale)))
    emoji = emoji.resize((ew, eh), Image.Resampling.LANCZOS)
    ex = (hw - ew) // 2
    ey = 32 + (target_h - eh) // 2
    im.alpha_composite(emoji, (ex, ey))

    # "Safe administrator card" underneath emoji
    label = "Safe administrator card"
    fsz = 56
    while fsz > 22:
        f = ImageFont.truetype(str(ttf), fsz)
        bb = draw.textbbox((0, 0), label, font=f, stroke_width=2)
        if (bb[2] - bb[0]) <= hw - 96:
            break
        fsz -= 2
    bb = draw.textbbox((0, 0), label, font=f, stroke_width=2)
    tw, th = bb[2] - bb[0], bb[3] - bb[1]
    tx = (hw - tw) / 2.0 - bb[0]
    ty = 368 + (102 - th) / 2.0 - bb[1]
    draw.text((tx, ty), label, font=f, fill=text_color, stroke_width=2, stroke_fill=(255, 240, 248, 255))

    # Back face (x=832..1663): completely blank light pink with matching outer edge border
    draw.rectangle((hw, 0, hw * 2 - 1, hh - 1), outline=dark_pink, width=bw)
    return to_unity_rgba(im)


def render_padlock_card_base():
    """1664x512 white card base (832x512 per side = exact 1.62:1 card ratio) with crisp black border."""
    white = (255, 255, 255, 255)
    black = (18, 18, 22, 255)
    hw, hh = 832, 512
    im = Image.new("RGBA", (hw * 2, hh), white)
    draw = ImageDraw.Draw(im)
    bw = 22
    draw.rectangle((0, 0, hw - 1, hh - 1), outline=black, width=bw)
    draw.rectangle((hw, 0, hw * 2 - 1, hh - 1), outline=black, width=bw)
    return to_unity_rgba(im)


def render_digit_glyphs(ttf: Path):
    """Render 10 crisp black digits '0'..'9' (120x184 RGBA32) for dynamic runtime Padlock Code."""
    glyphs = []
    gw, gh = 120, 184
    f = ImageFont.truetype(str(ttf), 146)
    for d in range(10):
        im = Image.new("RGBA", (gw, gh), (0, 0, 0, 0))
        draw = ImageDraw.Draw(im)
        s = str(d)
        bb = draw.textbbox((0, 0), s, font=f, stroke_width=4)
        tw, th = bb[2] - bb[0], bb[3] - bb[1]
        x = (gw - tw) / 2.0 - bb[0]
        y = (gh - th) / 2.0 - bb[1]
        draw.text((x, y), s, font=f, fill=(18, 18, 22, 255), stroke_width=4, stroke_fill=(18, 18, 22, 255))
        glyphs.append(to_unity_rgba(im))
    return glyphs


def write_tex(f, w, h, raw):
    f.write(struct.pack("<iii", w, h, len(raw)))
    f.write(raw)


def main():
    assert FFMPEG.is_file(), f"Missing ffmpeg at {FFMPEG}"
    assert ORB_MP3.is_file(), f"Missing orb.mp3 at {ORB_MP3}"
    assert DEJAVU_MP4.is_file(), f"Missing dejavu.mp4 at {DEJAVU_MP4}"

    sr = 44100
    ch = 1
    cmd = [
        str(FFMPEG), "-v", "error",
        "-i", str(ORB_MP3),
        "-f", "f32le",
        "-acodec", "pcm_f32le",
        "-ac", str(ch),
        "-ar", str(sr),
        "pipe:1",
    ]
    raw = subprocess.check_output(cmd)
    pcm = np.frombuffer(raw, dtype="<f4").copy()
    assert len(pcm) > 0, "Decoded PCM is empty"

    nz = np.where(np.abs(pcm) > 1e-4)[0]
    if len(nz) > 0:
        pcm = pcm[: min(len(pcm), int(nz[-1]) + int(sr * 0.05))]

    dur = len(pcm) / float(sr)
    fps = 120.0
    bins = max(1, int(np.ceil(dur * fps)))
    env = np.zeros(bins, dtype=np.float32)
    for b in range(bins):
        s0 = int(b * sr / fps)
        s1 = min(len(pcm), int((b + 1) * sr / fps))
        seg = pcm[s0:s1]
        if len(seg) > 0:
            env[b] = float(np.sqrt(np.mean(seg * seg)))
    mx = float(env.max()) or 1.0
    env /= mx

    fmod = load_font_helpers()
    ttf = fmod.extract_miside_font()

    ach_tex = render_menu_word(ttf, (3400, 600), "ACHIEVEMENTS", font_size=410)
    back_tex = render_menu_word(ttf, (1280, 600), "BACK", font_size=410)
    eat_tex = render_menu_word(ttf, (640, 220), "eat", font_size=145)
    book_locked_tex = render_menu_word(ttf, (2600, 220), "I should do something to unlock it", font_size=145)
    need_safe_card_tex = render_menu_word(ttf, (2200, 220), "Need Safe administrator card", font_size=145)
    safe_card_tex = render_safe_admin_card(ttf)
    padlock_base_tex = render_padlock_card_base()
    digit_glyphs = render_digit_glyphs(ttf)

    BUILD.mkdir(parents=True, exist_ok=True)
    with OUT_AUDIO.open("wb") as f:
        f.write(b"MIACH003")
        f.write(struct.pack("<iii", sr, ch, len(pcm)))
        f.write(pcm.astype("<f4").tobytes())
        f.write(struct.pack("<ffi", dur, fps, len(env)))
        f.write(env.astype("<f4").tobytes())
        write_tex(f, *ach_tex)
        write_tex(f, *back_tex)
        write_tex(f, *eat_tex)
        write_tex(f, *book_locked_tex)
        write_tex(f, *need_safe_card_tex)
        write_tex(f, *safe_card_tex)
        write_tex(f, *padlock_base_tex)
        f.write(struct.pack("<i", len(digit_glyphs)))
        for g in digit_glyphs:
            write_tex(f, *g)

    if not OUT_VIDEO.is_file() or OUT_VIDEO.stat().st_size != DEJAVU_MP4.stat().st_size:
        shutil.copy2(DEJAVU_MP4, OUT_VIDEO)

    print(
        f"Wrote {OUT_AUDIO.name} (MIACH003): sr={sr} samples={len(pcm)} | "
        f"safeCard={safe_card_tex[0]}x{safe_card_tex[1]} padlockBase={padlock_base_tex[0]}x{padlock_base_tex[1]} "
        f"digits={len(digit_glyphs)}x{digit_glyphs[0][0]}x{digit_glyphs[0][1]}"
    )


if __name__ == "__main__":
    main()
