r"""Export interactive Sandrone framed painting payload for the 'WHAT ARE YOU LOOKING AT!?' achievement.
Outputs:
  - F:\Granny\ModFixes\MiSide\build\miside-sandrone.bin (gzip-compressed, magic MISND002)
    * Image 0: sandrone 1.png (540x720, exact 3:4 aspect ratio, zero cropping)
    * Image 1: Sandrone 2.png (540x720, exact 3:4 aspect ratio, zero cropping)
    * GIF frames: ALL frames of sandrone picture.gif at FULL NATIVE 400x533 resolution (zero downscaling!)
"""
import gzip
import struct
from pathlib import Path
from PIL import Image, ImageSequence

SRC_DIR = Path(r"F:\animation\Granny\New animation")
OUT_PATH = Path(r"F:\Granny\ModFixes\MiSide\build\miside-sandrone.bin")

STILL_W, STILL_H = 540, 720   # exact 3:4 matching 1080x1440 (zero cropping!)


def encode_rgba_unity(im: Image.Image, w: int, h: int) -> bytes:
    rgba = im.convert("RGBA")
    if rgba.size != (w, h):
        rgba = rgba.resize((w, h), Image.Resampling.LANCZOS)
    return rgba.transpose(Image.Transpose.FLIP_TOP_BOTTOM).tobytes("raw", "RGBA")


def main():
    p1 = SRC_DIR / "sandrone 1.png"
    p2 = SRC_DIR / "Sandrone 2.png"
    pg = SRC_DIR / "sandrone picture.gif"
    for p in (p1, p2, pg):
        if not p.exists():
            raise FileNotFoundError(f"Missing Sandrone source asset: {p}")

    raw1 = encode_rgba_unity(Image.open(p1), STILL_W, STILL_H)
    raw2 = encode_rgba_unity(Image.open(p2), STILL_W, STILL_H)

    gif = Image.open(pg)
    gif_w, gif_h = gif.size  # FULL NATIVE 400x533 — ZERO downscaling!
    frames = []
    durs = []
    canvas = Image.new("RGBA", (gif_w, gif_h), (0, 0, 0, 255))
    for frame in ImageSequence.Iterator(gif):
        dur_ms = frame.info.get("duration", 65)
        if dur_ms <= 0:
            dur_ms = 65
        fr_rgba = frame.convert("RGBA")
        canvas = Image.alpha_composite(canvas, fr_rgba) if frame.info.get("transparency") is not None else fr_rgba
        frames.append(encode_rgba_unity(canvas, gif_w, gif_h))
        durs.append(float(dur_ms) / 1000.0)

    OUT_PATH.parent.mkdir(parents=True, exist_ok=True)
    with gzip.open(OUT_PATH, "wb", compresslevel=6) as f:
        f.write(b"MISND002")
        f.write(struct.pack("<iii", STILL_W, STILL_H, len(raw1)))
        f.write(raw1)
        f.write(struct.pack("<iii", STILL_W, STILL_H, len(raw2)))
        f.write(raw2)
        f.write(struct.pack("<iii", len(frames), gif_w, gif_h))
        for dur, fraw in zip(durs, frames):
            f.write(struct.pack("<fi", dur, len(fraw)))
            f.write(fraw)

    print(f"Wrote {OUT_PATH.name} (gzip MISND002): still={STILL_W}x{STILL_H}, gif={len(frames)} frames @ FULL NATIVE {gif_w}x{gif_h} ({sum(durs):.2f}s), compressed={OUT_PATH.stat().st_size:,} bytes")


if __name__ == "__main__":
    main()
