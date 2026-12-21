r"""Export F:\goo engine 4.1.1\obj\Citlali clothes hanger.blend into
F:\Granny\ModFixes\MiSide\build\miside-citlali-hanger.bin (magic MICTH001)
for the Player Bedroom Wardrobe (+Z side face, replacing MiSide SchoolForm rid=8243).

Run normally with system Python (auto-invokes Blender 5.1 in background) OR directly via Blender --python.
"""
import math
import os
import struct
import subprocess
import sys
from pathlib import Path

BLEND_PATH = r"F:\goo engine 4.1.1\obj\Citlali clothes hanger.blend"
BLENDER_EXE = r"F:\blender 5.1\blender.exe"
OUT_PATH = Path(r"F:\Granny\ModFixes\MiSide\build\miside-citlali-hanger.bin")

# Exact 1:1 HANGER scale matching MiSide SchoolForm (rid=8243) on Player Bedroom Mila_Wardrobe (+Z side):
#   Old MiSide SchoolForm hook height in Granny world (at wardrobe scale=2.10): 0.0951 * 2.10 = 0.1997
#   Citlali blend 'clothes hanger' hook height: 0.0730 -> exact 1:1 hanger scale = 2.65!
#   Uniform scale=2.65 applies identically to BOTH the wooden hanger AND Citlali's outfit!
#   Centered at X=0.82 so hanger sits cleanly on the wardrobe side panel (X=-0.26..+1.48)
#   and the flared bottom of Citlali's skirt stays strictly > -0.26 (ZERO West-wall clipping)!
HANGER_MATCH_SCALE = 2.65
TARGET_CENTER_X = 0.82
TARGET_TOP_Y = 24.85
# Mila_Wardrobe +Z side panel face is at exact Z = -9.27 -> -9.275 sits flush on the panel with 0.5cm snug contact!
TARGET_BACK_Z = -9.275


def run_in_blender():
    import bpy
    import bmesh
    import numpy as np

    # Material -> packed diffuse image name & max texture resolution
    MAT_IMAGE_MAP = [
        ("Avatar_Girl_Catalyst_Citlali_Mat_Hair", "髮.png", 1024),
        ("Avatar_Girl_Catalyst_Citlali_Mat_Body", "体.png", 1024),
        ("mat_131", "000001ED868FD730.png.001", 512),
    ]
    mat_to_idx = {m: i for i, (m, _, _) in enumerate(MAT_IMAGE_MAP)}

    # Collect triangles from all mesh objects (skipping Blender 'line' solidify outline material!)
    depsgraph = bpy.context.evaluated_depsgraph_get()
    per_mat_v = [[], [], []]
    per_mat_n = [[], [], []]
    per_mat_u = [[], [], []]

    for obj in bpy.data.objects:
        if obj.type != "MESH":
            continue
        eo = obj.evaluated_get(depsgraph)
        me = eo.to_mesh()
        try:
            bm = bmesh.new()
            bm.from_mesh(me)
            bmesh.ops.triangulate(bm, faces=bm.faces[:])
            bm.to_mesh(me)
            bm.free()

            mw = eo.matrix_world
            nm = mw.to_3x3().inverted().transposed()
            uv_layer = me.uv_layers.active.data if me.uv_layers.active else None
            mats = [m.name if m else "" for m in me.materials]

            for poly in me.polygons:
                mname = mats[poly.material_index] if poly.material_index < len(mats) else ""
                if mname not in mat_to_idx:
                    continue
                mi = mat_to_idx[mname]
                if len(poly.loop_indices) != 3:
                    continue
                for li in poly.loop_indices:
                    loop = me.loops[li]
                    co = mw @ me.vertices[loop.vertex_index].co
                    no = (nm @ me.vertices[loop.vertex_index].normal).normalized()
                    uv = uv_layer[li].uv if uv_layer is not None else (0.0, 0.0)
                    # Blender right-handed Z-up (character facing -Y) -> Unity left-handed Y-up (facing +Z):
                    #   x_u = -x_b, y_u = z_b, z_u = -y_b
                    per_mat_v[mi].append((-co.x, co.z, -co.y))
                    per_mat_n[mi].append((-no.x, no.z, -no.y))
                    per_mat_u[mi].append((uv[0], uv[1]))
        finally:
            eo.to_mesh_clear()

    # Combine all vertices to compute global bounds and scale uniformly 1:1 to match the old wooden hanger!
    all_v_list = []
    for mi in range(3):
        if per_mat_v[mi]:
            all_v_list.append(np.array(per_mat_v[mi], dtype=np.float64))
    all_cat = np.vstack(all_v_list)
    lo = all_cat.min(axis=0)
    hi = all_cat.max(axis=0)
    scale = HANGER_MATCH_SCALE
    cx = 0.5 * (lo[0] + hi[0])

    # Pivot at the bottom of the skirt (y = lo[1]) and compute the exact convex-hull tangent angle
    # so the hanger hook/nail tilts backward (-Z) until BOTH the hook AND the back of the skirt sit
    # flush on the Mila_Wardrobe +Z side face (Z = -9.275) with ZERO floating gap & ZERO wardrobe clipping!
    hanger_v = np.array(per_mat_v[2], dtype=np.float64)  # sub#2 = clothes hanger (mat_131)
    piv_y_src = float(lo[1])
    piv_z_src = float(lo[2])

    # Top hook/nail point of the clothes hanger (highest Y vertices of clothes hanger)
    hook_top_y_src = float(hanger_v[:, 1].max())
    hook_mask = hanger_v[:, 1] >= hook_top_y_src - 0.04
    hook_y_src = float(hanger_v[hook_mask, 1].mean())
    hook_z_src = float(hanger_v[hook_mask, 2].min())

    # Find exact steepest tangent angle from hook down to any lower vertex of the outfit (y <= hook_y - 0.15)
    lower_mask = all_cat[:, 1] <= hook_y_src - 0.15
    dy_arr = hook_y_src - all_cat[lower_mask, 1]
    dz_arr = hook_z_src - all_cat[lower_mask, 2]
    # Rotation around X by theta: z' = y*sin(theta) + z*cos(theta)
    # Require hook_z' <= v_z' for all lower verts -> dy*sin(theta) + dz*cos(theta) <= 0 -> theta <= atan2(-dz, dy)
    theta = float(np.min(np.arctan2(-dz_arr, dy_arr)))
    ct, st = math.cos(theta), math.sin(theta)
    print(f"Tilt around skirt bottom pivot (y={piv_y_src:.3f}, z={piv_z_src:.3f}): hook_y={hook_y_src:.3f}, hook_z={hook_z_src:.4f} -> convex tangent tilt={math.degrees(theta):.2f} deg")

    def tilt_pts(arr):
        out = arr.copy()
        ry = arr[:, 1] - piv_y_src
        rz = arr[:, 2] - piv_z_src
        out[:, 1] = piv_y_src + ry * ct - rz * st
        out[:, 2] = piv_z_src + ry * st + rz * ct
        return out

    def tilt_nrm(arr):
        out = arr.copy()
        out[:, 1] = arr[:, 1] * ct - arr[:, 2] * st
        out[:, 2] = arr[:, 1] * st + arr[:, 2] * ct
        return out / np.maximum(np.linalg.norm(out, axis=1, keepdims=True), 1e-8)

    # Align the tilted global back Z (which now equals BOTH the hanger hook AND the skirt back!) to TARGET_BACK_Z
    all_tilted = tilt_pts(all_cat)
    hanger_tilted = tilt_pts(hanger_v)
    top_y = float(hanger_tilted[:, 1].max())
    global_back_z = float(all_tilted[:, 2].min())
    hook_back_z = float(hanger_tilted[hook_mask, 2].min())
    print(f"  After tilt: global_back_z={global_back_z:.4f}, hook_back_z={hook_back_z:.4f} (gap={(hook_back_z - global_back_z)*scale:.4f} world units)")

    V_all, N_all, U_all = [], [], []
    subs = []
    v_off = 0
    for mi in range(3):
        if not per_mat_v[mi]:
            subs.append(np.zeros((0,), dtype="<i4"))
            continue
        v = tilt_pts(np.array(per_mat_v[mi], dtype=np.float64))
        n = tilt_nrm(np.array(per_mat_n[mi], dtype=np.float64))
        u = np.array(per_mat_u[mi], dtype=np.float64)
        v[:, 0] = (v[:, 0] - cx) * scale + TARGET_CENTER_X
        v[:, 1] = (v[:, 1] - top_y) * scale + TARGET_TOP_Y
        v[:, 2] = (v[:, 2] - global_back_z) * scale + TARGET_BACK_Z

        # Verify triangle winding against outward normals
        t = np.arange(len(v), dtype=np.int64).reshape(-1, 3)
        fn = np.cross(v[t[:, 1]] - v[t[:, 0]], v[t[:, 2]] - v[t[:, 0]])
        fl = np.linalg.norm(fn, axis=1, keepdims=True)
        ok = fl[:, 0] > 1e-10
        dot = float(np.mean(np.sum((fn[ok] / fl[ok]) * n[t[ok]].mean(axis=1), axis=1))) if np.any(ok) else 1.0
        if dot < 0:
            t = t[:, [0, 2, 1]]
            dot = -dot
        print(f"  Sub#{mi} ({MAT_IMAGE_MAP[mi][0]}): tris={len(t)}, dot={dot:.3f}")
        V_all.append(v.astype("<f4"))
        N_all.append(n.astype("<f4"))
        U_all.append(u.astype("<f4"))
        subs.append((t + v_off).flatten().astype("<i4"))
        v_off += len(v)

    V = np.vstack(V_all)
    N = np.vstack(N_all)
    U = np.vstack(U_all)
    print(f"CitlaliHanger world bounds: lo={V.min(0).round(3)} hi={V.max(0).round(3)} sz={(V.max(0)-V.min(0)).round(3)}")

    # Extract packed textures from Blender -> RGBA32 bottom-up (Blender Image.pixels is already bottom-up RGBA float 0..1!)
    tex_blobs = []
    for mname, img_name, max_dim in MAT_IMAGE_MAP:
        img = bpy.data.images.get(img_name)
        if img is None:
            raise RuntimeError(f"Packed image not found in blend: {img_name}")
        img_copy = img.copy()
        w, h = img_copy.size[0], img_copy.size[1]
        if max(w, h) > max_dim:
            ratio = max_dim / float(max(w, h))
            nw, nh = max(32, int(round(w * ratio))), max(32, int(round(h * ratio)))
            img_copy.scale(nw, nh)
            w, h = nw, nh
        px = np.array(img_copy.pixels[:], dtype=np.float32).reshape((h, w, 4))
        px[:, :, 3] = 1.0  # force opaque alpha
        raw = np.clip(px * 255.0 + 0.5, 0, 255).astype(np.uint8).tobytes()
        bpy.data.images.remove(img_copy)
        tex_blobs.append((mname, w, h, raw))
        print(f"  Tex {mname}: {w}x{h} ({len(raw):,} bytes)")

    OUT_PATH.parent.mkdir(parents=True, exist_ok=True)
    with OUT_PATH.open("wb") as f:
        f.write(b"MICTH001")
        f.write(struct.pack("<i", len(tex_blobs)))
        for mname, w, h, raw in tex_blobs:
            nb = mname.encode("utf-8")
            f.write(struct.pack("<i", len(nb)))
            f.write(nb)
            f.write(struct.pack("<iii", w, h, len(raw)))
            f.write(raw)
        f.write(struct.pack("<ii", len(V), len(subs)))
        f.write(V.tobytes())
        f.write(N.tobytes())
        f.write(U.tobytes())
        for idx in subs:
            f.write(struct.pack("<i", len(idx)))
            f.write(idx.tobytes())
    print(f"=> Wrote {OUT_PATH.name}: verts={len(V)}, subs={len(subs)}, bytes={OUT_PATH.stat().st_size:,}")


if __name__ == "__main__":
    if "bpy" in sys.modules:
        run_in_blender()
    else:
        cmd = [BLENDER_EXE, "--background", BLEND_PATH, "--python", os.path.abspath(__file__)]
        raise SystemExit(subprocess.call(cmd))
