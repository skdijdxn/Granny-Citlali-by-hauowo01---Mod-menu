r"""Export Sweet Madame cooking assets for La Peace 'Yummy' achievement into:
  F:\Granny\ModFixes\MiSide\build\miside-cooking-items.bin (magic MICKOK01)

Contains:
  - 4 RGBA32 textures (bottom-up Unity layout):
      0: SweetFlower  (Item_Plant_LY_GogoFruit_Diffuse.png)
      1: Fowl         (Item_Drop_Plant_Wheat01_Diffuse.png)
      2: FoodPlate    (Property_Prop_Food_01_Diffuse.png)
      3: GivePrompt   ("Give Sweet Madame to Citlali" in crisp MiSide UI font)
  - 4 normalized Unity meshes (double-sided safe normals, bottom-center origin):
      0: SweetFlower  (tex 0, height ~1.05u for kitchen pots)
      1: Fowl         (tex 1, length ~0.62u, laid nicely horizontal for fridge/plate)
      2: EmptyPlate   (tex 2, diameter ~1.08u for kitchen counter & oven)
      3: SweetMadame  (tex 2, exact same plate reference origin & scale!)
  - 2 procedural realistic oven AudioClips (44100 Hz mono float32):
      0: OvenTickLoop (1.0s seamless mechanical kitchen oven timer tick-tock)
      1: OvenTing     (1.8s bright metallic oven bell 'TING!')
"""
import importlib.util
import math
import struct
import subprocess
import sys
import tempfile
from pathlib import Path
import numpy as np
from PIL import Image, ImageDraw, ImageFont

BLENDER_EXE = r"F:\blender 5.1\blender.exe"
OUT_BIN = Path(r"F:\Granny\ModFixes\MiSide\build\miside-cooking-items.bin")

BLEND_FLOWER = r"F:\animation\Granny\obj\Sweet Flower.blend"
BLEND_FOWL = r"F:\animation\Granny\obj\thịt gia cầm.blend"
BLEND_DISH = r"F:\animation\Granny\obj\gà nấu hoa ngọt.blend"

TEX_FLOWER = Path(r"F:\blender file 3.6\mmd\hoa ngọt genshin\Item_Plant_LY_GogoFruit_Diffuse.png")
TEX_FOWL = Path(r"F:\blender file 3.6\mmd\thịt gia cầm genshin\Item_Drop_Plant_Wheat01_Diffuse.png")
TEX_DISH = Path(r"F:\blender file 3.6\mmd\gà nấu hoa ngọt\Property_Prop_Food_01_Diffuse.png")

BLENDER_DUMP_SCRIPT = r"""
import sys, bpy, numpy as np

args = sys.argv[sys.argv.index("--") + 1:]
out_npz = args[0]
want_names = args[1:]
deps = bpy.context.evaluated_depsgraph_get()
data = {}

for obj_name in want_names:
    obj = bpy.data.objects[obj_name]
    ev = obj.evaluated_get(deps)
    me = ev.to_mesh()
    me.calc_loop_triangles()
    uv_layer = me.uv_layers[0] if len(me.uv_layers) > 0 else None
    mw = obj.matrix_world
    nm_mat = mw.to_3x3().inverted_safe().transposed()
    ps, ns, us = [], [], []
    for tri in me.loop_triangles:
        poly = me.polygons[tri.polygon_index]
        for li in tri.loops:
            lp = me.loops[li]
            v = me.vertices[lp.vertex_index]
            co = mw @ v.co
            no = (nm_mat @ (v.normal if poly.use_smooth else poly.normal)).normalized()
            uv = uv_layer.data[li].uv if uv_layer is not None else (0.5, 0.5)
            ps.append((co.x, co.y, co.z))
            ns.append((no.x, no.y, no.z))
            us.append((uv[0], uv[1]))
    data[f"{obj_name}__p"] = np.asarray(ps, dtype=np.float32)
    data[f"{obj_name}__n"] = np.asarray(ns, dtype=np.float32)
    data[f"{obj_name}__u"] = np.asarray(us, dtype=np.float32)
    ev.to_mesh_clear()

np.savez(out_npz, **data)
"""


def dump_blend(blend_path: str, obj_names: list[str], td: Path, tag: str) -> dict:
    script_path = td / "dump_cook.py"
    if not script_path.exists():
        script_path.write_text(BLENDER_DUMP_SCRIPT, encoding="utf-8")
    npz_path = td / f"{tag}.npz"
    subprocess.run(
        [BLENDER_EXE, "--factory-startup", "-b", blend_path, "--python", str(script_path), "--", str(npz_path), *obj_names],
        check=True,
        stdout=subprocess.PIPE,
        stderr=subprocess.STDOUT,
    )
    with np.load(npz_path, allow_pickle=True) as npz:
        return {k: npz[k].copy() for k in npz.files}


def blender_to_unity(pts: np.ndarray, nrms: np.ndarray, uvs: np.ndarray):
    up = np.stack([pts[:, 0], pts[:, 2], pts[:, 1]], axis=1).astype(np.float32)
    un = np.stack([nrms[:, 0], nrms[:, 2], nrms[:, 1]], axis=1).astype(np.float32)
    un = un / np.maximum(np.linalg.norm(un, axis=1, keepdims=True), 1e-8)
    up = up.reshape(-1, 3, 3)[:, [0, 2, 1], :].reshape(-1, 3)
    un = un.reshape(-1, 3, 3)[:, [0, 2, 1], :].reshape(-1, 3)
    uu = uvs.reshape(-1, 3, 2)[:, [0, 2, 1], :].reshape(-1, 2).astype(np.float32)
    return up, un, uu


def load_rgba_file(path: Path, max_dim: int = 1024):
    assert path.is_file(), f"Missing texture: {path}"
    im = Image.open(path).convert("RGBA")
    if max(im.size) > max_dim:
        im.thumbnail((max_dim, max_dim), Image.Resampling.LANCZOS)
    flipped = im.transpose(Image.Transpose.FLIP_TOP_BOTTOM)
    return im.width, im.height, flipped.tobytes("raw", "RGBA")


def render_prompt_tex(text: str, width: int = 2400):
    spec = importlib.util.spec_from_file_location(
        "export_miside_fonts", Path(__file__).resolve().parent / "Export-MiSideFonts.py"
    )
    mod = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(mod)
    ttf = mod.extract_miside_font()

    w, h = width, 220
    font_size = 145
    im = Image.new("RGBA", (w, h), (0, 0, 0, 0))
    draw = ImageDraw.Draw(im)
    f = ImageFont.truetype(str(ttf), font_size)
    sw = max(2, font_size // 22)
    bbox = draw.textbbox((0, 0), text, font=f, stroke_width=sw)
    tw, th = bbox[2] - bbox[0], bbox[3] - bbox[1]
    max_w = int(w * 0.94)
    if tw > max_w:
        font_size = int(font_size * max_w / tw)
        f = ImageFont.truetype(str(ttf), font_size)
        sw = max(2, font_size // 22)
        bbox = draw.textbbox((0, 0), text, font=f, stroke_width=sw)
        tw, th = bbox[2] - bbox[0], bbox[3] - bbox[1]
    x = (w - tw) / 2.0 - bbox[0]
    y = (h - th) / 2.0 - bbox[1]
    draw.text((x + max(2, sw), y + max(2, sw)), text, font=f, fill=(25, 10, 35, 130))
    draw.text((x, y), text, font=f, fill=(255, 255, 255, 255), stroke_width=sw, stroke_fill=(35, 16, 48, 225))
    flipped = im.convert("RGBA").transpose(Image.Transpose.FLIP_TOP_BOTTOM)
    return w, h, flipped.tobytes("raw", "RGBA")


def synth_oven_tick_loop(sr: int = 44100) -> np.ndarray:
    """1.0-second crisp mechanical oven timer tick-tock loop (tick at 0.0s, tock at 0.5s)."""
    n = sr
    t = np.arange(n, dtype=np.float64) / sr
    y = np.zeros(n, dtype=np.float64)
    rng = np.random.default_rng(1337)
    noise = rng.standard_normal(n)

    def add_click(t0: float, f1: float, f2: float, amp: float):
        i0 = int(round(t0 * sr))
        dur = int(0.045 * sr)
        tt = np.arange(dur, dtype=np.float64) / sr
        env = np.exp(-tt * 145.0)
        body = (
            0.55 * np.sin(2.0 * math.pi * f1 * tt)
            + 0.30 * np.sin(2.0 * math.pi * f2 * tt)
            + 0.25 * noise[i0:i0 + dur] * np.exp(-tt * 280.0)
        )
        y[i0:i0 + dur] += amp * env * body

    # Crisp mechanical spring tick (0.0s) and slightly lower tock (0.5s)
    add_click(0.02, 2350.0, 4120.0, 0.72)
    add_click(0.52, 1920.0, 3480.0, 0.58)
    # Faint warm oven electric hum underneath so player can hear oven is running
    y += 0.022 * np.sin(2.0 * math.pi * 100.0 * t) + 0.012 * np.sin(2.0 * math.pi * 200.0 * t)
    peak = max(1e-6, float(np.max(np.abs(y))))
    return (y / peak * 0.85).astype("<f4")


def synth_oven_ting(sr: int = 44100) -> np.ndarray:
    """1.8-second bright metallic kitchen oven timer 'TING!' bell."""
    dur = 1.8
    n = int(round(sr * dur))
    t = np.arange(n, dtype=np.float64) / sr
    # Metallic bell partials (fundamental ~2620 Hz + bright inharmonic overtones)
    partials = [
        (2620.0, 1.00, 3.2),
        (5248.0, 0.52, 4.8),
        (7895.0, 0.28, 7.2),
        (3985.0, 0.22, 6.0),
        (10420.0, 0.14, 11.5),
    ]
    y = np.zeros(n, dtype=np.float64)
    for freq, amp, decay in partials:
        y += amp * np.exp(-t * decay) * np.sin(2.0 * math.pi * freq * t)
    # Sharp metallic striker transient in first 8ms
    attack = 1.0 - np.exp(-t * 2200.0)
    rng = np.random.default_rng(4242)
    strike = 0.22 * np.exp(-t * 360.0) * rng.standard_normal(n)
    y = y * attack + strike
    # Smooth fade-out tail in last 80ms
    fade = np.clip((dur - t) / 0.08, 0.0, 1.0)
    y *= fade
    peak = max(1e-6, float(np.max(np.abs(y))))
    return (y / peak * 0.92).astype("<f4")


def normalize_mesh(up, un, uu, target_scale, ref_origin=None):
    if ref_origin is None:
        lo, hi = up.min(0), up.max(0)
        ref_origin = np.array([0.5 * (lo[0] + hi[0]), lo[1], 0.5 * (lo[2] + hi[2])], dtype=np.float32)
    lp = (up - ref_origin) * target_scale
    return lp.astype("<f4"), un.astype("<f4"), uu.astype("<f4"), ref_origin


def main():
    with tempfile.TemporaryDirectory() as td_str:
        td = Path(td_str)
        d_flw = dump_blend(BLEND_FLOWER, ["Sweet Flower"], td, "flower")
        d_fwl = dump_blend(BLEND_FOWL, ["fowl"], td, "fowl")
        d_dsh = dump_blend(BLEND_DISH, ["plate", "Sweet Madame"], td, "dish")

    # 1. Sweet Flower: height ~1.05u so it blooms nicely from both kitchen pots
    fp, fn, fu = blender_to_unity(d_flw["Sweet Flower__p"], d_flw["Sweet Flower__n"], d_flw["Sweet Flower__u"])
    flw_h = float(fp[:, 1].max() - fp[:, 1].min())
    flw_scale = 1.05 / max(flw_h, 1e-4)
    fp, fn, fu, _ = normalize_mesh(fp, fn, fu, flw_scale)

    # 2. Fowl: check orientation — if tall along Y (standing drumstick), rotate +90 around X so it lies flat on fridge shelf & plate!
    wp, wn, wu = blender_to_unity(d_fwl["fowl__p"], d_fwl["fowl__n"], d_fwl["fowl__u"])
    wsz = wp.max(0) - wp.min(0)
    if wsz[1] > max(wsz[0], wsz[2]) * 1.15:
        # Rotate +90 deg around X: (x, y, z) -> (x, -z, y)
        wp = np.stack([wp[:, 0], -wp[:, 2], wp[:, 1]], axis=1).astype(np.float32)
        wn = np.stack([wn[:, 0], -wn[:, 2], wn[:, 1]], axis=1).astype(np.float32)
        wsz = wp.max(0) - wp.min(0)
    fwl_scale = 0.62 / max(float(wsz.max()), 1e-4)
    wp, wn, wu, _ = normalize_mesh(wp, wn, wu, fwl_scale)

    # 3. EmptyPlate + SweetMadame share EXACT plate bottom-center & scale (plate diameter ~1.08u)
    pp, pn, pu = blender_to_unity(d_dsh["plate__p"], d_dsh["plate__n"], d_dsh["plate__u"])
    psz = pp.max(0) - pp.min(0)
    plate_scale = 1.08 / max(float(max(psz[0], psz[2])), 1e-4)
    pp, pn, pu, plate_origin = normalize_mesh(pp, pn, pu, plate_scale)

    sp, sn, su = blender_to_unity(d_dsh["Sweet Madame__p"], d_dsh["Sweet Madame__n"], d_dsh["Sweet Madame__u"])
    sp, sn, su, _ = normalize_mesh(sp, sn, su, plate_scale, ref_origin=plate_origin)

    meshes = [
        ("SweetFlower", 0, fp, fn, fu),
        ("Fowl", 1, wp, wn, wu),
        ("EmptyPlate", 2, pp, pn, pu),
        ("SweetMadame", 2, sp, sn, su),
    ]
    for nm, tidx, v, _, _ in meshes:
        print(f"  Mesh {nm:12s} (tex={tidx}): verts={len(v):4d} tris={len(v)//3:4d} lo={v.min(0).round(3)} hi={v.max(0).round(3)}")

    textures = [
        ("SweetFlower", *load_rgba_file(TEX_FLOWER, 1024)),
        ("Fowl", *load_rgba_file(TEX_FOWL, 1024)),
        ("FoodPlate", *load_rgba_file(TEX_DISH, 1024)),
        ("GivePrompt", *render_prompt_tex("Give Sweet Madame to Citlali", 2400)),
        ("OvenCleanPrompt", *render_prompt_tex("I need to clean out what's in the oven first", 3200)),
    ]
    for nm, w, h, raw in textures:
        print(f"  Tex  {nm:12s}: {w}x{h} ({len(raw):,} bytes)")

    tick_pcm = synth_oven_tick_loop(44100)
    ting_pcm = synth_oven_ting(44100)
    audios = [
        ("OvenTickLoop", 44100, tick_pcm),
        ("OvenTing", 44100, ting_pcm),
    ]

    OUT_BIN.parent.mkdir(parents=True, exist_ok=True)
    with OUT_BIN.open("wb") as f:
        f.write(b"MICKOK01")
        f.write(struct.pack("<i", len(textures)))
        for nm, w, h, raw in textures:
            nb = nm.encode("utf-8")
            f.write(struct.pack("<i", len(nb)))
            f.write(nb)
            f.write(struct.pack("<iii", w, h, len(raw)))
            f.write(raw)
        f.write(struct.pack("<i", len(meshes)))
        for nm, tidx, v, n, u in meshes:
            nb = nm.encode("utf-8")
            f.write(struct.pack("<i", len(nb)))
            f.write(nb)
            f.write(struct.pack("<ii", tidx, len(v)))
            f.write(v.tobytes())
            f.write(n.tobytes())
            f.write(u.tobytes())
        f.write(struct.pack("<i", len(audios)))
        for nm, sr, pcm in audios:
            nb = nm.encode("utf-8")
            f.write(struct.pack("<i", len(nb)))
            f.write(nb)
            f.write(struct.pack("<ii", sr, len(pcm)))
            f.write(pcm.tobytes())

    print(f"=> Wrote {OUT_BIN.name}: {OUT_BIN.stat().st_size:,} bytes")


if __name__ == "__main__":
    main()
