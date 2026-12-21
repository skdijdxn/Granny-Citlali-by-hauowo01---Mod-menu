"""Export Granny's pre-split 2-submesh Tavla frames + MiSide Image-3 & Image-4 frame textures
+ full mip-0 crisp inner picture textures (immune to Low-quality globalTextureMipmapLimit)."""
import hashlib
import json
import struct
from pathlib import Path
import numpy as np
from PIL import Image, ImageFilter
import UnityPy
from UnityPy.helpers.MeshHelper import MeshHandler

GRANNY_ROOT = Path(r"F:\Granny\Granny_Data")
GRANNY_ASSET_TEXTURES = Path(r"F:\Granny asset\Textures")
MISIDE_ROOT = Path(r"F:\SteamLibrary\steamapps\common\MiSide\MiSideFull_Data")
OUT = Path(r"F:\Granny\ModFixes\MiSide\build\miside-picture-frames.bin")
REPORT = Path(r"F:\Granny\ModFixes\MiSide\inspection\picture-frames-export.json")
PREVIEW_DIR = Path(r"C:\Users\hauxn\.gemini\antigravity\brain\db992fd1-358f-43f3-b76e-90ef3652c3fd\scratch")


def extract_miside_frame_textures():
    """Crop clean, tileable pure-frame textures directly from MiSide's level21 Mila picture atlases."""
    env21 = UnityPy.load(str(MISIDE_ROOT / "sharedassets21.assets"))
    bed_im = None
    liv_im = None
    for o in env21.objects:
        if o.type.name == "Texture2D":
            nm = o.peek_name()
            if nm == "BedroomPictures Mila":
                bed_im = o.read().image.convert("RGBA")
            elif nm == "LIvingRoomPictures Mila":
                liv_im = o.read().image.convert("RGBA")
    assert bed_im is not None and liv_im is not None

    # Image 4 (BedroomPictures Mila, 1024x1024):
    # Clean uniform smooth warm-ivory frame surface from the horizontal frame bar
    bed_strip = bed_im.crop((630, 330, 790, 348))
    bed_tex = bed_strip.resize((256, 256), Image.Resampling.BICUBIC)

    # Image 3 (LIvingRoomPictures Mila, 1024x1024):
    # Clean smooth warm light-brown wood grain from the vertical right wood bar at (468..506, 120..420)
    # Rotate 90 deg so horizontal grain flows smoothly along frame bars, and make tileable with mirror blend
    wood_strip = liv_im.crop((470, 140, 504, 400)).transpose(Image.Transpose.ROTATE_90)
    w_arr = np.asarray(wood_strip, dtype=np.uint8)
    w_tiled = np.concatenate([w_arr, w_arr[:, ::-1, :]], axis=1)
    wood_tex = Image.fromarray(w_tiled, mode="RGBA").resize((256, 256), Image.Resampling.BICUBIC)

    bed_tex.save(PREVIEW_DIR / "exported_frame_bedroom_img4.png")
    wood_tex.save(PREVIEW_DIR / "exported_frame_wood_img3.png")
    return bed_tex, wood_tex


def load_sharedassets3_textures():
    """Load full mip-0 Texture2D images from sharedassets3.assets."""
    needed = {
        "TavlaOldHouse", "TavlaKitchen", "TavlaLiten1", "TavlaLiten2",
        "TavlaLiten3", "TavlaSR1", "TavlaTVroom", "TavlaHall",
        "Feather", "GrannyPainting",
    }
    env3 = UnityPy.load(str(GRANNY_ROOT / "sharedassets3.assets"))
    images = {}
    for o in env3.objects:
        if o.type.name == "Texture2D":
            nm = o.peek_name()
            if nm in needed:
                images[nm] = o.read().image.convert("RGBA")
    return images


def load_granny_painting_texture(sa3_images):
    """Prefer the user's PNG in F:\\Granny asset\\Textures\\GrannyPainting.png if present."""
    src = GRANNY_ASSET_TEXTURES / "GrannyPainting.png"
    if src.is_file():
        return Image.open(src).convert("RGBA"), str(src)
    return sa3_images["GrannyPainting"], "sharedassets3.assets:GrannyPainting"


def build_split_tavla_meshes(sa3_images):
    env = UnityPy.load(str(GRANNY_ROOT / "level3"))
    obs = {o.path_id: o for o in env.objects}
    gos = {p: o.read() for p, o in obs.items() if o.type.name == "GameObject"}
    trans = {}
    for p, o in obs.items():
        if o.type.name == "Transform":
            t = o.read()
            trans[t.m_GameObject.path_id] = t

    def get_path(gid):
        g = gos.get(gid)
        if not g:
            return str(gid)
        t = trans.get(gid)
        if t and t.m_Father.path_id and t.m_Father.path_id in obs:
            try:
                return get_path(obs[t.m_Father.path_id].read().m_GameObject.path_id) + "/" + g.m_Name
            except Exception:
                pass
        return g.m_Name

    entries = []
    for gid, g in gos.items():
        p = get_path(gid)
        if not p.startswith("AllaMoveObject/") or "tavla" not in p.lower():
            continue
        mr = mf = None
        for c in g.m_Component:
            if c.component.type.name == "MeshRenderer":
                mr = c.component.read()
            elif c.component.type.name == "MeshFilter":
                mf = c.component.read()
        if not mr or not mf or not mf.m_Mesh.path_id:
            continue
        m = mf.m_Mesh.read()
        if len(m.m_SubMeshes) != 1:
            continue  # TavlaSR3 already has 2 submeshes (sub0=frame, sub1=Feather inner picture)

        mat = mr.m_Materials[0].read()
        tex_name = None
        for k, val in mat.m_SavedProperties.m_TexEnvs:
            if k == "_MainTex" and val.m_Texture.path_id:
                tex_name = val.m_Texture.read().m_Name
                break
        assert tex_name in sa3_images, f"{p}: missing _MainTex {tex_name}"
        src_im = sa3_images[tex_name]
        tw, th = src_im.width, src_im.height

        h = MeshHandler(m)
        h.process()
        v = np.asarray(h.m_Vertices, dtype=np.float32)[:, :3]
        n = np.asarray(h.m_Normals, dtype=np.float32)[:, :3]
        uv = np.asarray(h.m_UV0, dtype=np.float32)[:, :2]
        ti = np.asarray(h.get_triangles()[0], dtype=np.int32).reshape(-1, 3)

        frame_tris = []
        canvas_tris = []
        for tri in ti:
            tv = v[tri]
            fn = np.cross(tv[1] - tv[0], tv[2] - tv[0])
            area = float(np.linalg.norm(fn) * 0.5)
            fn = fn / (np.linalg.norm(fn) + 1e-9)
            zc = float(tv[:, 2].mean())
            if area > 40.0 and zc < 0.15 and fn[2] < -0.9:
                canvas_tris.append(tri)
            else:
                frame_tris.append(tri)

        assert len(canvas_tris) == 2, f"{p}: expected 2 canvas tris, got {len(canvas_tris)}"
        assert len(frame_tris) == len(ti) - 2

        # Compute exact pixel-aligned crop box for the inner canvas from original mip-0 texture.
        c_uvs = np.asarray([uv[vi] for tri in canvas_tris for vi in tri], dtype=np.float64)
        umin, vmin = float(c_uvs[:, 0].min()), float(c_uvs[:, 1].min())
        umax, vmax = float(c_uvs[:, 0].max()), float(c_uvs[:, 1].max())
        x0 = max(0, int(np.floor(umin * tw)))
        x1 = min(tw, int(np.ceil(umax * tw)))
        # Unity v=0 is bottom, PIL y=0 is top:
        y0 = max(0, int(np.floor((1.0 - vmax) * th)))
        y1 = min(th, int(np.ceil((1.0 - vmin) * th)))
        cw, ch = x1 - x0, y1 - y0
        assert cw > 16 and ch > 16
        inner_crop = src_im.crop((x0, y0, x1, y1))

        # Duplicate vertices cleanly per submesh:
        #   Submesh 0 = frame border (clean 0..1 box UVs)
        #   Submesh 1 = inner picture (exact original positions/normals, UVs linearly remapped into inner_crop)
        out_v, out_n, out_uv = [], [], []
        out_frame_idx = []
        out_canvas_idx = []

        for tri in frame_tris:
            tv = v[tri]
            fn = np.cross(tv[1] - tv[0], tv[2] - tv[0])
            ax = int(np.argmax(np.abs(fn)))
            for vi in tri:
                pt = v[vi]
                if ax == 2:
                    u_c, v_c = pt[0] * 0.12 + 0.5, pt[1] * 0.12 + 0.5
                elif ax == 0:
                    u_c, v_c = pt[1] * 0.12 + 0.5, pt[2] * 0.5
                else:
                    u_c, v_c = pt[0] * 0.12 + 0.5, pt[2] * 0.5
                out_frame_idx.append(len(out_v))
                out_v.append(pt)
                out_n.append(n[vi])
                out_uv.append([u_c, v_c])

        v_bottom_px = th - y1
        for tri in canvas_tris:
            for vi in tri:
                ou, ov = float(uv[vi][0]), float(uv[vi][1])
                nu = (ou * tw - x0) / float(cw)
                nv = (ov * th - v_bottom_px) / float(ch)
                out_canvas_idx.append(len(out_v))
                out_v.append(v[vi])
                out_n.append(n[vi])
                out_uv.append([nu, nv])

        entries.append((
            g.m_Name,
            tex_name,
            inner_crop,
            np.asarray(out_v, dtype=np.float32),
            np.asarray(out_n, dtype=np.float32),
            np.asarray(out_uv, dtype=np.float32),
            np.asarray(out_frame_idx, dtype=np.int32),
            np.asarray(out_canvas_idx, dtype=np.int32),
        ))
    return entries


CUSTOM_INNER_OVERRIDES = {
    # Image 3 (Hallway / RumBVTavla): HD Citlali in blue corridor with wine bottle (exact 3D canvas aspect 1.4579)
    "RumBVTavla": (Path(r"C:\Users\hauxn\OneDrive\Pictures\0308.png"), 0.50),
    # Image 4 (TV Room / TavlaVR): HD Citlali reading book on pillow (slightly left-biased so full open book + Citlali + lamp stay framed)
    "TavlaVR": (Path(r"C:\Users\hauxn\OneDrive\Pictures\726420909_2211574916358697_5396190477558441711_n.jpg"), 0.10),
}


def fit_custom_painting(path: Path, target_aspect: float, horiz_bias: float = 0.5) -> Image.Image:
    im = Image.open(path).convert("RGBA")
    w, h = im.size
    cur_aspect = w / float(h)
    if cur_aspect > target_aspect:
        new_w = int(round(h * target_aspect))
        x0 = int(round((w - new_w) * horiz_bias))
        x0 = max(0, min(w - new_w, x0))
        im = im.crop((x0, 0, x0 + new_w, h))
    elif cur_aspect < target_aspect:
        new_h = int(round(w / target_aspect))
        y0 = max(0, (h - new_h) // 2)
        im = im.crop((0, y0, w, y0 + new_h))
    return im


def enhance_inner_picture(im: Image.Image) -> Image.Image:
    """Cleanly upscale small atlas crops (2x Lanczos) and apply subtle edge-preserving sharpening
    so inner painting textures stay sharp even when viewed up close or zoomed."""
    w, h = im.size
    if min(w, h) < 768:
        im = im.resize((w * 2, h * 2), Image.Resampling.LANCZOS)
        return im.filter(ImageFilter.UnsharpMask(radius=1.0, percent=120, threshold=2))
    return im.filter(ImageFilter.UnsharpMask(radius=0.8, percent=80, threshold=2))


def write_texture_rgba(f, im: Image.Image):
    # Unity Texture2D.LoadRawTextureData expects bottom-to-top rows!
    flipped = im.transpose(Image.Transpose.FLIP_TOP_BOTTOM)
    raw = flipped.tobytes("raw", "RGBA")
    f.write(struct.pack("<iii", im.width, im.height, len(raw)))
    f.write(raw)


FEATHER_CUSTOM_SRC = Path(r"C:\Users\hauxn\OneDrive\Pictures\1504229099443d55e901cf2cd331923e.webp")


def build_white_bg_feather(src_path: Path, target_w: int = 1750, target_h: int = 1200) -> Image.Image:
    """Composite transparent Citlali splash art onto pure solid white and crop/fit cleanly
    into TavlaSR3's exact 3D canvas aspect ratio (12.5152 / 8.5847 = 1.45785) at crisp HD."""
    im = Image.open(src_path).convert("RGBA")
    bbox = im.getbbox()
    if bbox:
        im = im.crop(bbox)
    # Composite onto pure white with ~4% clean breathing margin around Citlali's splash art
    pad_w = int(round(im.width * 0.04))
    pad_h = int(round(im.height * 0.04))
    padded = Image.new("RGBA", (im.width + pad_w * 2, im.height + pad_h * 2), (255, 255, 255, 255))
    padded.alpha_composite(im, (pad_w, pad_h))

    target_aspect = target_w / float(target_h)
    cur_aspect = padded.width / float(padded.height)
    if cur_aspect > target_aspect:
        # Wider than frame -> center-crop horizontally so Citlali + main ring stay perfectly framed
        new_w = int(round(padded.height * target_aspect))
        x0 = max(0, (padded.width - new_w) // 2)
        cropped = padded.crop((x0, 0, x0 + new_w, padded.height))
    else:
        # Taller than frame -> center-crop vertically or pad white subtly if nearly square
        new_h = int(round(padded.width / target_aspect))
        y0 = max(0, (padded.height - new_h) // 2)
        cropped = padded.crop((0, y0, padded.width, y0 + new_h))

    out = cropped.resize((target_w, target_h), Image.Resampling.LANCZOS)
    return out.filter(ImageFilter.UnsharpMask(radius=0.8, percent=90, threshold=2))


def main():
    bed_tex, wood_tex = extract_miside_frame_textures()
    sa3_images = load_sharedassets3_textures()
    if FEATHER_CUSTOM_SRC.is_file():
        feather_tex = build_white_bg_feather(FEATHER_CUSTOM_SRC)
        feather_src_desc = f"{FEATHER_CUSTOM_SRC} on pure white ({feather_tex.width}x{feather_tex.height})"
    else:
        feather_tex = enhance_inner_picture(sa3_images["Feather"])
        feather_src_desc = f"sharedassets3.assets:Feather ({feather_tex.width}x{feather_tex.height} mip0)"
    gp_raw, gp_source = load_granny_painting_texture(sa3_images)
    granny_painting_tex = enhance_inner_picture(gp_raw)
    entries = build_split_tavla_meshes(sa3_images)
    enhanced_entries = []
    for name, tex_name, inner_im, verts, norms, uvs, f_idx, c_idx in entries:
        if name in CUSTOM_INNER_OVERRIDES:
            ov_path, bias = CUSTOM_INNER_OVERRIDES[name]
            assert ov_path.is_file(), f"Missing custom painting override: {ov_path}"
            sharp_im = fit_custom_painting(ov_path, 2.8241 / 1.9372, bias)
            sharp_im.save(PREVIEW_DIR / f"custom_inner_{name}.png")
        else:
            sharp_im = enhance_inner_picture(inner_im)
            if name in ("RumBVTavla", "TavlaSR1"):
                sharp_im.save(PREVIEW_DIR / f"sharp_inner_{name}.png")
        enhanced_entries.append((name, tex_name, sharp_im, verts, norms, uvs, f_idx, c_idx))
    entries = enhanced_entries

    OUT.parent.mkdir(parents=True, exist_ok=True)
    with OUT.open("wb") as f:
        f.write(b"MIFRM002")
        write_texture_rgba(f, bed_tex)
        write_texture_rgba(f, wood_tex)
        write_texture_rgba(f, feather_tex)
        write_texture_rgba(f, granny_painting_tex)
        f.write(struct.pack("<i", len(entries)))
        for name, _, inner_im, verts, norms, uvs, f_idx, c_idx in entries:
            nb = name.encode("utf-8")
            f.write(struct.pack("<i", len(nb)))
            f.write(nb)
            write_texture_rgba(f, inner_im)
            f.write(struct.pack("<ii", len(verts), 2))
            f.write(verts.astype("<f4").tobytes())
            f.write(norms.astype("<f4").tobytes())
            f.write(uvs.astype("<f4").tobytes())
            f.write(struct.pack("<i", f_idx.size))
            f.write(f_idx.astype("<i4").tobytes())
            f.write(struct.pack("<i", c_idx.size))
            f.write(c_idx.astype("<i4").tobytes())

    report = {
        "format": "MIFRM002",
        "bedroomFrameSource": "MiSide sharedassets21.assets BedroomPictures Mila (Image 4)",
        "woodFrameSource": "MiSide sharedassets21.assets LIvingRoomPictures Mila (Image 3)",
        "featherInnerSource": feather_src_desc,
        "grannyPaintingInnerSource": f"{gp_source} ({granny_painting_tex.width}x{granny_painting_tex.height})",
        "splitMeshes": [
            {
                "object": name,
                "sourceTexture": tex_name,
                "innerSize": [inner_im.width, inner_im.height],
                "vertices": int(len(v)),
                "frameTris": int(fi.size // 3),
                "canvasTris": int(ci.size // 3),
            }
            for name, tex_name, inner_im, v, _, _, fi, ci in entries
        ],
        "payloadBytes": OUT.stat().st_size,
        "sha256": hashlib.sha256(OUT.read_bytes()).hexdigest(),
    }
    REPORT.parent.mkdir(parents=True, exist_ok=True)
    REPORT.write_text(json.dumps(report, indent=2), encoding="utf-8")
    print(json.dumps(report, indent=2))


if __name__ == "__main__":
    main()
