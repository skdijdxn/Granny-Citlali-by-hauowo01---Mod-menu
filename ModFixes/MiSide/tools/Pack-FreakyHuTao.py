"""Packs freaky_hutao_geo.npz + Hu Tao's Genshin PrimoToon textures + Tongue texture +
Granny 3 BloodScreenNY3 into F:\Granny\ModFixes\MiSide\build\miside-freaky-hutao.bin (MIFHT001),
and renders a 3D visual verification PNG (full body + face/tongue close-up)."""
import struct
from pathlib import Path
import numpy as np
from PIL import Image
import UnityPy

GEO_NPZ = Path(r"C:\Users\hauxn\.gemini\antigravity\brain\db992fd1-358f-43f3-b76e-90ef3652c3fd\scratch\freaky_hutao_geo.npz")
HUTAO_TEX_DIR = Path(r"F:\genshit assets\character\Hu Tao")
GRANNY3_SA2 = Path(r"F:\Granny 3\Granny 3_Data\sharedassets2.assets")
OUT_BIN = Path(r"F:\Granny\ModFixes\MiSide\build\miside-freaky-hutao.bin")
VERIFY_PNG = Path(r"C:\Users\hauxn\.gemini\antigravity\brain\db992fd1-358f-43f3-b76e-90ef3652c3fd\scratch\verify_freaky_hutao.png")


def load_tex_rgba(path: Path, max_dim: int = 1024, flip_v: bool = True) -> tuple[int, int, bytes]:
    im = Image.open(path).convert("RGBA")
    if max(im.size) > max_dim:
        scale = max_dim / max(im.size)
        nw = max(1, int(round(im.width * scale)))
        nh = max(1, int(round(im.height * scale)))
        # IMPORTANT: Resize RGB and Alpha SEPARATELY! Genshin Diffuse PNGs use A=0 for non-emissive
        # skin/cloth; PIL's RGBA resize premultiplies by A and erases all A=0 RGB pixels to black!
        rgb = im.convert("RGB").resize((nw, nh), Image.LANCZOS)
        a = im.getchannel("A").resize((nw, nh), Image.LANCZOS)
        im = Image.merge("RGBA", (*rgb.split(), a))
    if flip_v:
        im = im.transpose(Image.FLIP_TOP_BOTTOM)
    return im.width, im.height, im.tobytes()


def make_tongue_tex(size: int = 128) -> tuple[int, int, bytes]:
    # Rich anime pink-red tongue matching Tongue-Normal linear (0.658, 0.162, 0.122) -> sRGB (0.831, 0.439, 0.385)
    # with subtle vertical gloss/gradient so PrimoToon cel-shading makes the tongue pop!
    yy, xx = np.mgrid[0:size, 0:size].astype(np.float32) / (size - 1)
    center = 1.0 - np.abs(xx - 0.5) * 2.0
    # Slightly richer deeper pink near base/groove, brighter glossy rosy pink along ridges
    r = np.clip(0.84 + 0.08 * center - 0.05 * yy, 0.0, 1.0)
    g = np.clip(0.41 + 0.07 * center - 0.04 * yy, 0.0, 1.0)
    b = np.clip(0.38 + 0.06 * center - 0.04 * yy, 0.0, 1.0)
    rgba = np.zeros((size, size, 4), dtype=np.uint8)
    rgba[:, :, 0] = (r * 255).astype(np.uint8)
    rgba[:, :, 1] = (g * 255).astype(np.uint8)
    rgba[:, :, 2] = (b * 255).astype(np.uint8)
    rgba[:, :, 3] = 255
    return size, size, rgba.tobytes()


def load_blood_screen() -> tuple[int, int, bytes]:
    env = UnityPy.load(str(GRANNY3_SA2))
    for o in env.objects:
        if o.type.name == "Texture2D" and o.peek_name() == "BloodScreenNY3":
            im = o.read().image.convert("RGBA").transpose(Image.FLIP_TOP_BOTTOM)
            return im.width, im.height, im.tobytes()
    raise RuntimeError("BloodScreenNY3 not found in Granny 3 sharedassets2.assets")


def write_tex(f, w: int, h: int, raw: bytes):
    f.write(struct.pack("<iii", w, h, len(raw)))
    f.write(raw)


def render_verify(anim_pos, uvs, sub_tris, tex_map):
    # Software Z-buffered renderer of frame 0 (full body + face/tongue close-up) to verify UVs, facing, and tongue!
    pts = anim_pos[0]
    W, H = 900, 620
    canvas = np.full((H, W, 3), (38, 28, 48), dtype=np.uint8)

    # Load unflipped PIL images for UV sampling (u in [0,1], v=0 bottom -> row H-1)
    pil_tex = {}
    for sid, (tw, th, raw) in tex_map.items():
        arr = np.frombuffer(raw, dtype=np.uint8).reshape(th, tw, 4)
        pil_tex[sid] = arr  # already flipped bottom-up so row = int(v*(th-1))!

    views = [
        # (x0, x1, cx, cy, scale_px, title)
        (0, 450, 0.05, 1.98, 132.0),   # full body front view
        (450, 900, 0.13, 3.35, 620.0), # tight close-up on face, eyes & tongue!
    ]
    for x0, x1, cx, cy, sc in views:
        vw = x1 - x0
        zbuf = np.full((H, vw), -1e9, dtype=np.float32)
        fb = np.full((H, vw, 3), (38, 28, 48), dtype=np.uint8)
        for sid, tris in enumerate(sub_tris):
            tex = pil_tex[sid]
            th, tw, _ = tex.shape
            t = tris.reshape(-1, 3)
            p0, p1, p2 = pts[t[:, 0]], pts[t[:, 1]], pts[t[:, 2]]
            # Front-face cull from +Z camera looking toward -Z (facing viewer): normal.z > 0
            # Wait: Unity left-handed (0,1,2) CW from front -> (p1-p0)x(p2-p0) points -Z when facing +Z? Let's draw both sides cleanly with Z-buffer!
            sx0 = (vw * 0.5 - (p0[:, 0] - cx) * sc)  # viewer looks from +Z toward -Z, so +X is to viewer's left
            sy0 = (H * 0.5 - (p0[:, 1] - cy) * sc)
            sx1 = (vw * 0.5 - (p1[:, 0] - cx) * sc)
            sy1 = (H * 0.5 - (p1[:, 1] - cy) * sc)
            sx2 = (vw * 0.5 - (p2[:, 0] - cx) * sc)
            sy2 = (H * 0.5 - (p2[:, 1] - cy) * sc)
            z_avg = (p0[:, 2] + p1[:, 2] + p2[:, 2]) / 3.0
            uv0, uv1, uv2 = uvs[t[:, 0]], uvs[t[:, 1]], uvs[t[:, 2]]
            uv_c = (uv0 + uv1 + uv2) / 3.0
            u_idx = np.clip((np.mod(uv_c[:, 0], 1.0) * (tw - 1)).astype(np.int32), 0, tw - 1)
            v_idx = np.clip((np.mod(uv_c[:, 1], 1.0) * (th - 1)).astype(np.int32), 0, th - 1)
            colors = tex[v_idx, u_idx, :3]

            # Painter's algorithm sorted back-to-front by z_avg (fast, exact enough for visual check)
            order = np.argsort(z_avg)
            for k in order:
                x_min = max(0, int(min(sx0[k], sx1[k], sx2[k])))
                x_max = min(vw - 1, int(max(sx0[k], sx1[k], sx2[k])))
                y_min = max(0, int(min(sy0[k], sy1[k], sy2[k])))
                y_max = min(H - 1, int(max(sy0[k], sy1[k], sy2[k])))
                if x_min > x_max or y_min > y_max:
                    continue
                # Fill triangle pixels via barycentric test
                ax, ay = sx0[k], sy0[k]
                bx, by = sx1[k], sy1[k]
                ccx, ccy = sx2[k], sy2[k]
                denom = (by - ccy) * (ax - ccx) + (ccx - bx) * (ay - ccy)
                if abs(denom) < 1e-4:
                    continue
                xs = np.arange(x_min, x_max + 1, dtype=np.float32) + 0.5
                ys = np.arange(y_min, y_max + 1, dtype=np.float32) + 0.5
                gx, gy = np.meshgrid(xs, ys)
                w0 = ((by - ccy) * (gx - ccx) + (ccx - bx) * (gy - ccy)) / denom
                w1 = ((ccy - ay) * (gx - ccx) + (ax - ccx) * (gy - ccy)) / denom
                w2 = 1.0 - w0 - w1
                mask = (w0 >= -0.001) & (w1 >= -0.001) & (w2 >= -0.001)
                if not np.any(mask):
                    continue
                zz = w0 * p0[k, 2] + w1 * p1[k, 2] + w2 * p2[k, 2]
                sub_z = zbuf[y_min:y_max + 1, x_min:x_max + 1]
                upd = mask & (zz > sub_z)
                if np.any(upd):
                    sub_z[upd] = zz[upd]
                    sub_fb = fb[y_min:y_max + 1, x_min:x_max + 1]
                    sub_fb[upd] = colors[k]
        canvas[:, x0:x1] = fb

    Image.fromarray(canvas).save(VERIFY_PNG)
    print(f"Saved 3D verification render -> {VERIFY_PNG}")


def main():
    d = np.load(GEO_NPZ)
    anim_pos = d["anim_pos"].astype(np.float32)  # (F, V, 3)
    uvs = d["uvs"].astype(np.float32)            # (V, 2)
    norms = d["norms"].astype(np.float32)        # (V, 3)
    cols = d["cols"].astype(np.float32)          # (V, 4)
    sub_tris = [d[f"sub{i}"].astype(np.int32) for i in range(5)]
    duration = float(d["duration"][0])

    num_frames, num_verts, _ = anim_pos.shape

    # Quantize animated positions to int16 with exact global min/extent (~0.06mm precision!)
    p_min = anim_pos.min(axis=(0, 1))
    p_max = anim_pos.max(axis=(0, 1))
    p_ext = np.maximum(p_max - p_min, 1e-4)
    q_pos = np.clip(np.round(((anim_pos - p_min) / p_ext) * 65535.0 - 32768.0), -32768, 32767).astype(np.int16)

    # Load all Hu Tao PrimoToon textures + Tongue + BloodScreenNY3
    tex_face_diff = load_tex_rgba(HUTAO_TEX_DIR / "Avatar_Girl_Pole_Hutao_Tex_Face_Diffuse.png", 1024)
    tex_face_lm = load_tex_rgba(HUTAO_TEX_DIR / "Avatar_Girl_Tex_FaceLightmap.png", 512)
    tex_face_shadow = load_tex_rgba(HUTAO_TEX_DIR / "Avatar_Tex_Face_Shadow.png", 512)
    tex_body_diff = load_tex_rgba(HUTAO_TEX_DIR / "Avatar_Girl_Pole_Hutao_Tex_Body_Diffuse.png", 1024)
    tex_body_lm = load_tex_rgba(HUTAO_TEX_DIR / "Avatar_Girl_Pole_Hutao_Tex_Body_Lightmap.png", 1024)
    tex_body_ramp = load_tex_rgba(HUTAO_TEX_DIR / "Avatar_Girl_Pole_Hutao_Tex_Body_Shadow_Ramp.png", 256)
    tex_hair_diff = load_tex_rgba(HUTAO_TEX_DIR / "Avatar_Girl_Pole_Hutao_Tex_Hair_Diffuse.png", 1024)
    tex_hair_lm = load_tex_rgba(HUTAO_TEX_DIR / "Avatar_Girl_Pole_Hutao_Tex_Hair_Lightmap.png", 1024)
    tex_hair_ramp = load_tex_rgba(HUTAO_TEX_DIR / "Avatar_Girl_Pole_Hutao_Tex_Hair_Shadow_Ramp.png", 256)
    tex_metal = load_tex_rgba(HUTAO_TEX_DIR / "Avatar_Tex_MetalMap.png", 256)
    tex_tongue = make_tongue_tex(128)
    tex_blood = load_blood_screen()

    OUT_BIN.parent.mkdir(parents=True, exist_ok=True)
    with open(OUT_BIN, "wb") as f:
        f.write(b"MIFHT001")
        f.write(struct.pack("<iif", num_verts, num_frames, duration))
        f.write(struct.pack("<6f", float(p_min[0]), float(p_min[1]), float(p_min[2]),
                                   float(p_ext[0]), float(p_ext[1]), float(p_ext[2])))
        f.write(uvs.tobytes())
        f.write(norms.tobytes())
        # Pack vertex colors as RGBA8 (Color32 -> 4 bytes/vert)
        cols_u8 = np.clip(np.round(cols * 255.0), 0, 255).astype(np.uint8)
        f.write(cols_u8.tobytes())
        # 5 submeshes
        f.write(struct.pack("<i", len(sub_tris)))
        for st in sub_tris:
            f.write(struct.pack("<i", len(st)))
            f.write(st.tobytes())
        # Quantized 25-frame vertex positions
        f.write(q_pos.tobytes())
        # 12 textures in fixed order
        for t in (tex_face_diff, tex_face_lm, tex_face_shadow,
                  tex_body_diff, tex_body_lm, tex_body_ramp,
                  tex_hair_diff, tex_hair_lm, tex_hair_ramp,
                  tex_metal, tex_tongue, tex_blood):
            write_tex(f, *t)

    print(f"Wrote {OUT_BIN} ({OUT_BIN.stat().st_size / (1024*1024):.2f} MB), verts={num_verts}, frames={num_frames}, dur={duration:.3f}s")
    render_verify(anim_pos, uvs, sub_tris, {
        0: tex_face_diff,
        1: tex_body_diff,
        2: tex_hair_diff,
        3: tex_hair_diff,
        4: tex_tongue,
    })


if __name__ == "__main__":
    main()
