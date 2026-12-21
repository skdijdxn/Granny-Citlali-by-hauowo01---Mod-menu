"""Export Hilichurl Archery Target from Blender into a self-contained binary payload:
  F:\Granny\ModFixes\MiSide\build\miside-archery-target.bin (magic MIARC001)

Run via:
  "F:\blender 5.1\blender.exe" -b "F:\blender file 3.6\obj\Hilichurl Archery Target.blend" -P "F:\Granny\ModFixes\MiSide\tools\Export-ArcheryTarget.py"
"""
import os
import struct
from pathlib import Path
import bpy
import numpy as np

OUT_PATH = Path(r"F:\Granny\ModFixes\MiSide\build\miside-archery-target.bin")
TEX_DIR = Path(r"F:\blender file 3.6\obj\fbx\Hilichurl Archery Target")
OBJ_NAME = "Area_Common_Build_Hili_House_14_Lod0.002"
TEX_FILES = [
    TEX_DIR / "Area_Common_Build_Hili_House_01_Diffuse.png",
    TEX_DIR / "Area_Common_Build_Hili_House_12_Diffuse.png",
]


def load_rgba_flipped(png_path: Path, max_sz: int = 512):
    img = bpy.data.images.load(str(png_path), check_existing=True)
    w, h = int(img.size[0]), int(img.size[1])
    if w > max_sz or h > max_sz:
        img.scale(min(w, max_sz), min(h, max_sz))
        w, h = int(img.size[0]), int(img.size[1])
    px = np.array(img.pixels[:], dtype=np.float32).reshape(h, w, 4)
    # Blender pixels are already bottom-to-top (Unity Texture2D RGBA32 order!)
    rgba = np.clip(px * 255.0 + 0.5, 0, 255).astype(np.uint8)
    return w, h, rgba.tobytes()


def avg_dot(v, n, tris):
    a, b, c = v[tris[:, 0]], v[tris[:, 1]], v[tris[:, 2]]
    fn = np.cross(b - a, c - a)
    fl = np.linalg.norm(fn, axis=1, keepdims=True)
    ok = fl[:, 0] > 1e-10
    if not np.any(ok):
        return 1.0
    fn = fn[ok] / fl[ok]
    vn = n[tris[ok]].mean(axis=1)
    vn = vn / np.maximum(np.linalg.norm(vn, axis=1, keepdims=True), 1e-10)
    return float(np.mean(np.sum(fn * vn, axis=1)))


def main():
    obj = bpy.data.objects[OBJ_NAME]
    deps = bpy.context.evaluated_depsgraph_get()
    eval_obj = obj.evaluated_get(deps)
    me = eval_obj.to_mesh()
    me.calc_loop_triangles()

    mw = obj.matrix_world
    rot_m = mw.to_3x3()
    uv_layer = me.uv_layers.active.data if me.uv_layers.active else None

    # Compute full bounds in Blender world space so we center X/Y and ground Z=0 cleanly
    raw_co = np.array([list(mw @ v.co) for v in me.vertices], dtype=np.float64)
    cx = 0.5 * (raw_co[:, 0].min() + raw_co[:, 0].max())
    cy = 0.5 * (raw_co[:, 1].min() + raw_co[:, 1].max())
    cz0 = raw_co[:, 2].min()

    # Map Blender (X, Y, Z) -> Unity (X, Z, Y) so front (-Y in Blender) becomes -Z in Unity (facing straight South down tunnel!)
    def to_unity_pos(p):
        return np.array([p[0] - cx, p[2] - cz0, p[1] - cy], dtype=np.float64)

    def to_unity_nrm(n):
        u = np.array([n[0], n[2], n[1]], dtype=np.float64)
        ln = np.linalg.norm(u)
        return u / ln if ln > 1e-8 else np.array([0.0, 1.0, 0.0])

    # Extract per-material triangles with per-loop UVs/normals
    sub_verts = [[], []]
    sub_nrms = [[], []]
    sub_uvs = [[], []]
    sub_tris = [[], []]
    mat1_pts = []

    for lt in me.loop_triangles:
        mi = lt.material_index if lt.material_index in (0, 1) else 0
        base = len(sub_verts[mi])
        for li in lt.loops:
            vi = me.loops[li].vertex_index
            co_b = mw @ me.vertices[vi].co
            up = to_unity_pos(co_b)
            n_b = rot_m @ me.vertices[vi].normal
            un = to_unity_nrm(n_b)
            uv = uv_layer[li].uv if uv_layer is not None else (0.0, 0.0)
            sub_verts[mi].append(up)
            sub_nrms[mi].append(un)
            sub_uvs[mi].append([float(uv[0]), float(uv[1])])
            if mi == 1:
                mat1_pts.append(up)
        sub_tris[mi].append([base, base + 1, base + 2])

    # Merge both submeshes into one vertex buffer with 2 submesh index lists
    all_v, all_n, all_uv = [], [], []
    sub_idx = []
    v_off = 0
    for mi in range(2):
        va = np.array(sub_verts[mi], dtype=np.float64)
        na = np.array(sub_nrms[mi], dtype=np.float64)
        ua = np.array(sub_uvs[mi], dtype=np.float64)
        ta = np.array(sub_tris[mi], dtype=np.int64)
        dot = avg_dot(va, na, ta)
        if dot < 0:
            ta = ta[:, [0, 2, 1]]
            dot = avg_dot(va, na, ta)
        print(f"  sub[{mi}]: verts={len(va)} tris={len(ta)} dot={dot:.3f} lo={va.min(0).round(3)} hi={va.max(0).round(3)}")
        all_v.append(va)
        all_n.append(na)
        all_uv.append(ua)
        sub_idx.append((ta + v_off).flatten().astype("<i4"))
        v_off += len(va)

    verts = np.concatenate(all_v, axis=0).astype("<f4")
    nrms = np.concatenate(all_n, axis=0).astype("<f4")
    uvs = np.concatenate(all_uv, axis=0).astype("<f4")

    # Compute exact local bullseye center & board radius from mat[1] (circular target board!)
    m1 = np.array(mat1_pts, dtype=np.float64)
    m1_lo, m1_hi = m1.min(0), m1.max(0)
    board_ctr = np.array([0.5 * (m1_lo[0] + m1_hi[0]), 0.5 * (m1_lo[1] + m1_hi[1]), m1_lo[2]], dtype=np.float64)
    board_rad = 0.25 * ((m1_hi[0] - m1_lo[0]) + (m1_hi[1] - m1_lo[1]))
    bullseye_rad = board_rad * 0.34  # Painted red center bullseye ring (~34% of circular board radius)
    print(f"  Target Board local: ctr={board_ctr.round(4)}, boardRad={board_rad:.4f}, bullseyeRad={bullseye_rad:.4f}")

    OUT_PATH.parent.mkdir(parents=True, exist_ok=True)
    with OUT_PATH.open("wb") as f:
        f.write(b"MIARC001")
        f.write(struct.pack("<5f", float(board_ctr[0]), float(board_ctr[1]), float(board_ctr[2]), float(board_rad), float(bullseye_rad)))
        f.write(struct.pack("<i", len(TEX_FILES)))
        for tp in TEX_FILES:
            w, h, raw = load_rgba_flipped(tp, 512)
            print(f"  Tex {tp.name}: {w}x{h} ({len(raw)} bytes)")
            f.write(struct.pack("<iii", w, h, len(raw)))
            f.write(raw)
        f.write(struct.pack("<ii", len(verts), 2))
        f.write(verts.tobytes())
        f.write(nrms.tobytes())
        f.write(uvs.tobytes())
        for idx in sub_idx:
            f.write(struct.pack("<i", len(idx)))
            f.write(idx.tobytes())

    eval_obj.to_mesh_clear()
    print(f"=> Wrote {OUT_PATH.name} ({OUT_PATH.stat().st_size} bytes)")


if __name__ == "__main__":
    main()
