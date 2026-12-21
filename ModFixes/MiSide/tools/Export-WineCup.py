r"""Export Angel's Share Wine Cups (Empty + Full) from F:\goo engine 4.1.1\obj\Angels_Share_Wine_Cups.blend
plus MiSide Rounded Mplus 1c bottom HUD captions/prompts into self-contained binary:
  F:\Granny\ModFixes\MiSide\build\miside-wine-cup.bin  (magic: MIWINE01)

Run via:
  & "F:\blender 5.1\blender.exe" -b "F:\goo engine 4.1.1\obj\Angels_Share_Wine_Cups.blend" --python "F:\Granny\ModFixes\MiSide\tools\Export-WineCup.py"
"""
import os
import struct
import sys
from pathlib import Path

import bpy
import bmesh
import numpy as np

OUT_PATH = Path(r"F:\Granny\ModFixes\MiSide\build\miside-wine-cup.bin")
FONT_PATH = Path(r"F:\Granny\ModFixes\MiSide\build\FontRu.ttf")
# Target real-world height in Granny units for the empty cup body (~0.56u tall -> natural mug size on kitchen table & in hand)
TARGET_EMPTY_HEIGHT = 0.56


def extract_mesh_unity(obj, scale_factor, base_offset_b):
    """Triangulate & convert Blender Z-up right-handed -> Unity Y-up left-handed:
       (bx, by, bz) -> (bx, bz, by) with triangle winding flipped (0, 2, 1) to preserve outward normals!"""
    deps = bpy.context.evaluated_depsgraph_get()
    eval_obj = obj.evaluated_get(deps)
    me = eval_obj.to_mesh()
    bm = bmesh.new()
    bm.from_mesh(me)
    bmesh.ops.triangulate(bm, faces=bm.faces[:])
    bm.to_mesh(me)
    bm.free()

    mw = eval_obj.matrix_world
    uv_layer = me.uv_layers.active.data if me.uv_layers.active else None

    verts = []
    nrms = []
    uvs = []
    tris = []
    vert_map = {}

    for poly in me.polygons:
        if len(poly.loop_indices) != 3:
            continue
        tri_idx = []
        for li in poly.loop_indices:
            loop = me.loops[li]
            vi = loop.vertex_index
            co_w = mw @ me.vertices[vi].co
            # Center X/Y around base_offset_b and put bottom at Z=0 in Blender space
            bx = (co_w.x - base_offset_b[0]) * scale_factor
            by = (co_w.y - base_offset_b[1]) * scale_factor
            bz = (co_w.z - base_offset_b[2]) * scale_factor

            # Normal
            no_w = (mw.to_3x3() @ loop.normal).normalized()
            if no_w.length < 1e-6:
                no_w = (mw.to_3x3() @ poly.normal).normalized()
            # Blender -> Unity: (x, y, z) -> (x, z, y)
            ux, uy, uz = bx, bz, by
            nx, ny, nz = no_w.x, no_w.z, no_w.y
            uv = uv_layer[li].uv if uv_layer else (0.5, 0.5)
            u, v = float(uv[0]), float(uv[1])

            key = (round(ux, 5), round(uy, 5), round(uz, 5), round(nx, 3), round(ny, 3), round(nz, 3), round(u, 4), round(v, 4))
            idx = vert_map.get(key)
            if idx is None:
                idx = len(verts)
                vert_map[key] = idx
                verts.append((ux, uy, uz))
                nrms.append((nx, ny, nz))
                uvs.append((u, v))
            tri_idx.append(idx)
        # Flip winding for handedness swap (0, 2, 1)
        tris.append((tri_idx[0], tri_idx[2], tri_idx[1]))

    eval_obj.to_mesh_clear()

    v_arr = np.array(verts, dtype=np.float32)
    n_arr = np.array(nrms, dtype=np.float32)
    u_arr = np.array(uvs, dtype=np.float32)
    t_arr = np.array(tris, dtype=np.int32)

    # Verify outward winding dot product
    a, b, c = v_arr[t_arr[:, 0]], v_arr[t_arr[:, 1]], v_arr[t_arr[:, 2]]
    fn = np.cross(b - a, c - a)
    fl = np.linalg.norm(fn, axis=1, keepdims=True)
    ok = fl[:, 0] > 1e-9
    if np.any(ok):
        fn = fn[ok] / fl[ok]
        vn = n_arr[t_arr[ok]].mean(axis=1)
        vn = vn / (np.linalg.norm(vn, axis=1, keepdims=True) + 1e-9)
        dot = float(np.mean(np.sum(fn * vn, axis=1)))
        print(f"  {obj.name}: verts={len(v_arr)}, tris={len(t_arr)}, dot={dot:.3f}, lo={v_arr.min(0).round(3)}, hi={v_arr.max(0).round(3)}")
        if dot < 0:
            t_arr = t_arr[:, [0, 2, 1]].copy()
            print(f"    flipped winding -> dot={-dot:.3f}")
    return v_arr, n_arr, u_arr, t_arr


def extract_diffuse_rgba(img_name, max_dim=512):
    img = bpy.data.images.get(img_name)
    if img is None:
        raise RuntimeError(f"Image '{img_name}' not found in blend")
    w, h = img.size[0], img.size[1]
    px = np.array(img.pixels[:], dtype=np.float32).reshape(h, w, 4)
    # Blender image pixels are ALREADY bottom-up (row 0 = bottom), matching Unity Texture2D RGBA32!
    rgba = np.clip(np.round(px * 255.0), 0, 255).astype(np.uint8)
    if w > max_dim or h > max_dim:
        # Clean 2x box downsample (1024 -> 512) without needing PIL inside Blender
        factor = w // max_dim
        rgba = rgba.reshape(h // factor, factor, w // factor, factor, 4).mean(axis=(1, 3)).astype(np.uint8)
        w, h = rgba.shape[1], rgba.shape[0]
    print(f"  Texture '{img_name}': {w}x{h} RGBA32 ({rgba.nbytes} bytes)")
    return w, h, rgba.tobytes()


def main():
    empty_obj = bpy.data.objects.get("AngelShare_WineCup_Empty")
    full_obj = bpy.data.objects.get("AngelShare_WineCup_Foam")
    if empty_obj is None or full_obj is None:
        raise RuntimeError("Missing AngelShare_WineCup_Empty or AngelShare_WineCup_Foam in blend!")

    # Compute common scale & base offset from each object's own world bounding box so both share exact mug radius & Y=0 floor!
    def world_bbox(o):
        deps = bpy.context.evaluated_depsgraph_get()
        eo = o.evaluated_get(deps)
        me = eo.to_mesh()
        pts = np.array([list(eo.matrix_world @ v.co) for v in me.vertices], dtype=np.float64)
        eo.to_mesh_clear()
        return pts.min(0), pts.max(0)

    e_lo, e_hi = world_bbox(empty_obj)
    f_lo, f_hi = world_bbox(full_obj)
    e_h = float(e_hi[2] - e_lo[2])
    scale = TARGET_EMPTY_HEIGHT / max(e_h, 1e-5)

    e_off = ((e_lo[0] + e_hi[0]) * 0.5, (e_lo[1] + e_hi[1]) * 0.5, e_lo[2])
    f_off = ((f_lo[0] + f_hi[0]) * 0.5, (f_lo[1] + f_hi[1]) * 0.5, f_lo[2])

    ev, en, eu, et = extract_mesh_unity(empty_obj, scale, e_off)
    fv, fn, fu, ft = extract_mesh_unity(full_obj, scale, f_off)
    tw, th, traw = extract_diffuse_rgba("Indoor_MdProps_AngelShare_Item02_Diffuse.png", max_dim=512)

    OUT_PATH.parent.mkdir(parents=True, exist_ok=True)
    with OUT_PATH.open("wb") as f:
        f.write(b"MIWINE01")
        # Texture
        f.write(struct.pack("<iii", tw, th, len(traw)))
        f.write(traw)
        # 2 Meshes: Empty then Full
        for v, n, u, t in ((ev, en, eu, et), (fv, fn, fu, ft)):
            f.write(struct.pack("<ii", len(v), len(t) * 3))
            f.write(v.astype("<f4").tobytes())
            f.write(n.astype("<f4").tobytes())
            f.write(u.astype("<f4").tobytes())
            f.write(t.reshape(-1).astype("<i4").tobytes())

    print(f"=> Wrote {OUT_PATH} ({OUT_PATH.stat().st_size} bytes)")


if __name__ == "__main__":
    main()
