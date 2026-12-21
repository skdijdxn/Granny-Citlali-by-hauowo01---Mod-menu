r"""Pack all downloaded official Genshin Impact Citlali Paimon's Paintings emojis +
base MiSide small-picture-frame atlases into:
  F:\Granny\ModFixes\MiSide\build\miside-citlali-emojis.bin (gzip, magic MICEMO01)

At runtime, MiSidePictureFrames randomizes every small picture frame in the house
on every run (100% offline):
  - Granny's 3 small wall frames: LitenTavla1, LitenTavla2, LitenTavla3
  - Cappie Dining 3 small table frames (LIvingRoomPictures Cap) + small wall frame
  - Living Room small wall frames (LIvingRoomPictures, LIvingRoomPictures Mila)
  - Kitchen 3 small wall frames (KitchenPictures, KitchenPictures Mila)
  - All 3 Bedrooms small framed picture (BedroomPictures*)
  - Bathroom small round frame (BathroomPicture)
"""
import gzip
import struct
from pathlib import Path
import numpy as np
from PIL import Image, ImageFilter
import UnityPy

MISIDE = Path(r"F:\SteamLibrary\steamapps\common\MiSide\MiSideFull_Data")
EMOJI_DIR = Path(r"F:\Granny\ModFixes\MiSide\assets\citlali-emojis")
OUT_BIN = Path(r"F:\Granny\ModFixes\MiSide\build\miside-citlali-emojis.bin")

EMOJI_SIZE = 340   # Full native Wiki resolution (zero downscale blur!)
ATLAS_SIZE = 1024  # Full MiSide base resolution (upscaled to 2048x2048 at runtime -> 16x sharper small frames!)

# Each slot: (pil_x0, pil_y0, pil_x1, pil_y1, rot_deg, bg_r, bg_g, bg_b) in 1024x1024 coords (512x512 for BathroomPicture)
# rot_deg is CCW angle in PIL (top-down) space so emoji TOP aligns with 3D world +Y!
LIVING_CAP_SLOTS = [
    (194, 562, 348, 764, +90, 246, 236, 255),  # Frame A (Cappie table)
    (532, 348, 690, 544,   0, 246, 236, 255),  # Frame B (Cappie table)
    (568, 764, 752,1000,   0, 246, 236, 255),  # Frame C (Cappie table)
    (368, 568, 526, 792, -90, 246, 236, 255),  # Extra small frame slot
]

LIVING_SMALL_SLOTS = [
    (178, 840, 348,1007,   0, 246, 236, 255),  # Small square wall frame (E_LivingPic6 / South_WallPicture)
    (770, 656,1020, 832,   0, 242, 240, 255),  # Living Room East small frame 1 (full UV width -> 0 right-edge leftover!)
    (770, 838,1020,1016,   0, 242, 240, 255),  # Living Room East small frame 2 (full UV width -> 0 right-edge leftover!)
    (194, 562, 348, 764, +90, 246, 236, 255),  # Small tabletop photo slot A
    (532, 348, 690, 544,   0, 246, 236, 255),  # Small tabletop photo slot B
    (568, 764, 752,1000,   0, 246, 236, 255),  # Small tabletop photo slot C
    (368, 568, 526, 792, -90, 246, 236, 255),  # Living Room East_LivingRoomTumb tabletop photo (rid=7995)
]

KITCHEN_SMALL_SLOTS = [
    (304,   6, 500, 290, -90, 250, 242, 255),  # Kitchen West wall small frame 1
    (544,  12, 768, 248,   0, 250, 242, 255),  # Kitchen West wall small frame 2
    (788,  20,1014, 258,   0, 250, 242, 255),  # Kitchen West wall small frame 3
    (690, 696,1020, 948,   0, 250, 242, 255),  # Kitchen tabletop small frame on cabinet beside fridge (rid=8257)
]

BEDROOM_SMALL_SLOTS = [
    (  6, 397, 230, 777, 360, 246, 234, 255),  # Bedroom wall poster 2 (rid=7907: Player West / Mid-South East)
    (241, 397, 465, 777, 180, 246, 234, 255),  # Bedroom wall poster 1 (rid=7984: Player South / Mid-South North)
    (664, 828, 790, 956,   0, 246, 234, 255),  # Bedroom small framed picture (rid=7913)
]

ATLAS_SPECS = [
    ("sharedassets9.assets",  "LIvingRoomPictures Cap",  1024, LIVING_CAP_SLOTS),
    ("sharedassets4.assets",  "LIvingRoomPictures",      1024, LIVING_SMALL_SLOTS),
    ("sharedassets21.assets", "LIvingRoomPictures Mila", 1024, LIVING_SMALL_SLOTS),
    ("sharedassets4.assets",  "KitchenPictures",         1024, KITCHEN_SMALL_SLOTS),
    ("sharedassets21.assets", "KitchenPictures Mila",    1024, KITCHEN_SMALL_SLOTS),
    ("sharedassets4.assets",  "BedroomPictures",         1024, BEDROOM_SMALL_SLOTS),
    ("sharedassets9.assets",  "BedroomPictures Cap",     1024, BEDROOM_SMALL_SLOTS),
    ("sharedassets12.assets", "BedroomPictures NoMita",  1024, BEDROOM_SMALL_SLOTS),
    ("sharedassets19.assets", "BedroomPictures Dream",   1024, BEDROOM_SMALL_SLOTS),
    ("sharedassets21.assets", "BedroomPictures Mila",    1024, BEDROOM_SMALL_SLOTS),
]


def load_normalized_emoji(path: Path) -> bytes:
    """Trim transparent margins & fit centered inside EMOJI_SIZE x EMOJI_SIZE top-down RGBA."""
    im = Image.open(path).convert("RGBA")
    bbox = im.getbbox()
    if bbox:
        im = im.crop(bbox)
    inner = int(round(EMOJI_SIZE * 0.88))
    scale = min(inner / float(im.width), inner / float(im.height))
    nw = max(1, int(round(im.width * scale)))
    nh = max(1, int(round(im.height * scale)))
    im = im.resize((nw, nh), Image.Resampling.LANCZOS)
    # Subtle crisp edge sharpen on RGB while preserving exact clean alpha
    r, g, b, a = im.split()
    rgb = Image.merge("RGB", (r, g, b)).filter(ImageFilter.UnsharpMask(radius=0.8, percent=95, threshold=2))
    r2, g2, b2 = rgb.split()
    im = Image.merge("RGBA", (r2, g2, b2, a))
    canvas = Image.new("RGBA", (EMOJI_SIZE, EMOJI_SIZE), (0, 0, 0, 0))
    canvas.alpha_composite(im, ((EMOJI_SIZE - nw) // 2, (EMOJI_SIZE - nh) // 2))
    return canvas.tobytes("raw", "RGBA")  # Top-down RGBA (flipped to Unity bottom-up on upload!)


def load_miside_textures():
    by_file = {}
    for fn, nm, _, _ in ATLAS_SPECS:
        by_file.setdefault(fn, set()).add(nm)
    loaded = {}
    for fn, want in by_file.items():
        env = UnityPy.load(str(MISIDE / fn))
        for o in env.objects:
            if o.type.name == "Texture2D" and o.peek_name() in want:
                t = o.read()
                im = t.image.convert("RGBA")
                if im.size != (ATLAS_SIZE, ATLAS_SIZE):
                    im = im.resize((ATLAS_SIZE, ATLAS_SIZE), Image.Resampling.LANCZOS)
                loaded[t.m_Name] = im.tobytes("raw", "RGBA")  # Top-down RGBA
    return loaded


def write_str(parts, s: str):
    b = s.encode("utf-8")
    parts.append(struct.pack("<i", len(b)))
    parts.append(b)


def main():
    emoji_files = sorted(EMOJI_DIR.glob("*.png"))
    assert len(emoji_files) >= 5, f"Expected downloaded Citlali emojis in {EMOJI_DIR}, found {len(emoji_files)}"

    emojis = [(p.stem, load_normalized_emoji(p)) for p in emoji_files]
    atlases = load_miside_textures()

    parts = [b"MICEMO01"]
    parts.append(struct.pack("<ii", len(emojis), EMOJI_SIZE))
    for nm, raw in emojis:
        write_str(parts, nm)
        parts.append(raw)

    parts.append(struct.pack("<ii", len(ATLAS_SPECS), ATLAS_SIZE))
    for _, mat_name, src_dim, slots in ATLAS_SPECS:
        assert mat_name in atlases, f"Missing MiSide atlas {mat_name}"
        write_str(parts, mat_name)
        parts.append(atlases[mat_name])
        scale = ATLAS_SIZE / float(src_dim)
        parts.append(struct.pack("<i", len(slots)))
        for x0, y0, x1, y1, rot_deg, r, g, b in slots:
            sx0 = int(round(x0 * scale))
            sy0 = int(round(y0 * scale))
            sx1 = int(round(x1 * scale))
            sy1 = int(round(y1 * scale))
            parts.append(struct.pack("<iiiiiiii", sx0, sy0, sx1 - sx0, sy1 - sy0, rot_deg, r, g, b))

    raw = b"".join(parts)
    OUT_BIN.parent.mkdir(parents=True, exist_ok=True)
    with gzip.open(OUT_BIN, "wb", compresslevel=6) as f:
        f.write(raw)
    print(f"=> Wrote {OUT_BIN.name}: {len(raw)/1e6:.2f} MB raw, {OUT_BIN.stat().st_size/1e6:.2f} MB gz "
          f"(emojis={len(emojis)}@{EMOJI_SIZE}px, atlases={len(ATLAS_SPECS)}@{ATLAS_SIZE}px)")


if __name__ == "__main__":
    main()
