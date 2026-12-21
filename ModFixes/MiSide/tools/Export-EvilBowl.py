r"""Export Evil Bowl (f:\blender file 3.6\obj\evil bowl.blend) with separate 'bowl'
and 'soup' meshes + embedded RGBA32 textures into build/miside-evil-bowl.bin (MIEBWL01).

Placed on Granny's backyard-side dining table at (X=9.85, Y=15.642, Z=-6.65)
(exact blue-circled spot in user's Image 2), flush on the pink tablecloth (Y_top=15.65).
"""
import struct
import subprocess
import tempfile
from pathlib import Path
import numpy as np
from PIL import Image

BLENDER_EXE = r"F:\blender 5.1\blender.exe"
BLEND_FILE = r"f:\blender file 3.6\obj\evil bowl.blend"
OUT_BIN = Path(r"F:\Granny\ModFixes\MiSide\build\miside-evil-bowl.bin")

# Target placement on backyard dining table (tabletop Y=15.650, X=[7.98..15.50], Z=[-10.56..-4.88])
TARGET_POS = np.array([9.85, 15.642, -6.65], dtype=np.float32)
# Scale bowl outer diameter (~13.63 Blender units) -> ~1.18 Granny units (total width w/ handles ~1.50)
SCALE = 1.18 / 13.6328

TEX_PATHS = {
    "Material": Path(r"C:\Users\hauxn\OneDrive\Pictures\11111111.png"),
    "Material.001": Path(r"C:\Users\hauxn\OneDrive\Pictures\images.jpg"),
}

BLENDER_DUMP_SCRIPT = r"""
import sys, bpy, numpy as np

out_npz = sys.argv[sys.argv.index("--") + 1]
deps = bpy.context.evaluated_depsgraph_get()
data = {}

for obj_name in ("bowl", "soup"):
    obj = bpy.data.objects[obj_name]
    ev = obj.evaluated_get(deps)
    me = ev.to_mesh()
    me.calc_loop_triangles()
    uv_layer = me.uv_layers[0] if len(me.uv_layers) > 0 else None
    mw = obj.matrix_world
    nm_mat = mw.to_3x3().inverted().transposed()
    mat_names = [m.name if m else "" for m in me.materials]

    # Collect per-material-slot vertex arrays
    verts_by_mat = {}
    for tri in me.loop_triangles:
        mname = mat_names[tri.material_index] if tri.material_index < len(mat_names) else ""
        bucket = verts_by_mat.setdefault(mname, ([], [], []))
        poly = me.polygons[tri.polygon_index]
        for li in tri.loops:
            lp = me.loops[li]
            v = me.vertices[lp.vertex_index]
            co = mw @ v.co
            no = (nm_mat @ (v.normal if poly.use_smooth else poly.normal)).normalized()
            uv = uv_layer.data[li].uv if uv_layer is not None else (0.5, 0.5)
            bucket[0].append((co.x, co.y, co.z))
            bucket[1].append((no.x, no.y, no.z))
            bucket[2].append((uv[0], uv[1]))

    data[f"{obj_name}_mats"] = np.array(list(verts_by_mat.keys()), dtype=object)
    for mi, (mname, (ps, ns, us)) in enumerate(verts_by_mat.items()):
        data[f"{obj_name}_p_{mi}"] = np.asarray(ps, dtype=np.float32)
        data[f"{obj_name}_n_{mi}"] = np.asarray(ns, dtype=np.float32)
        data[f"{obj_name}_u_{mi}"] = np.asarray(us, dtype=np.float32)

    ev.to_mesh_clear()

np.savez(out_npz, **data)
"""


def blender_to_unity(pts, nrms):
    """Chirality-preserving right-handed Blender (X right, Y forward, Z up) ->
    left-handed Unity (X right, Y up, Z forward): (bx, by, bz) -> (bx, bz, by),
    reversing triangle winding (0, 2, 1) so outward normals match winding!"""
    up = np.stack([pts[:, 0], pts[:, 2], pts[:, 1]], axis=1).astype(np.float32)
    un = np.stack([nrms[:, 0], nrms[:, 2], nrms[:, 1]], axis=1).astype(np.float32)
    un = un / np.maximum(np.linalg.norm(un, axis=1, keepdims=True), 1e-8)
    # Reverse triangle winding (every 3 verts: swap idx 1 and 2)
    up = up.reshape(-1, 3, 3)[:, [0, 2, 1], :].reshape(-1, 3)
    un = un.reshape(-1, 3, 3)[:, [0, 2, 1], :].reshape(-1, 3)
    return up, un


def load_rgba_for_material(mname: str):
    if mname in TEX_PATHS and TEX_PATHS[mname].is_file():
        im = Image.open(TEX_PATHS[mname]).convert("RGBA")
        # Resize very large textures reasonably (keep crisp <= 1024)
        if max(im.size) > 1024:
            im.thumbnail((1024, 1024), Image.Resampling.LANCZOS)
        flipped = im.transpose(Image.Transpose.FLIP_TOP_BOTTOM)
        return im.width, im.height, flipped.tobytes("raw", "RGBA")
    # Solid warm porcelain white ceramic for Material.002
    im = Image.new("RGBA", (16, 16), (235, 230, 238, 255))
    return 16, 16, im.tobytes("raw", "RGBA")


def main():
    with tempfile.TemporaryDirectory() as td:
        script_path = Path(td) / "dump_bowl.py"
        npz_path = Path(td) / "bowl.npz"
        script_path.write_text(BLENDER_DUMP_SCRIPT, encoding="utf-8")
        subprocess.run(
            [BLENDER_EXE, "--factory-startup", "-b", BLEND_FILE, "--python", str(script_path), "--", str(npz_path)],
            check=True,
            stdout=subprocess.PIPE,
            stderr=subprocess.STDOUT,
        )
        with np.load(npz_path, allow_pickle=True) as npz:
            raw = {k: npz[k].copy() for k in npz.files}

        # Compute bowl reference center (X, Z) and bottom Y in Unity space before shifting to local origin
        bowl_mats = list(raw["bowl_mats"])
        all_bowl_p = []
        for mi in range(len(bowl_mats)):
            up, _ = blender_to_unity(raw[f"bowl_p_{mi}"], raw[f"bowl_n_{mi}"])
            all_bowl_p.append(up)
        all_bowl_p = np.concatenate(all_bowl_p, axis=0)
        lo = all_bowl_p.min(0)
        hi = all_bowl_p.max(0)
        ref_cx = 0.5 * (lo[0] + hi[0])
        ref_cy = lo[1]
        ref_cz = 0.5 * (lo[2] + hi[2])

        # Build material texture table
        all_mat_names = []
        for obj_name in ("bowl", "soup"):
            for m in list(raw[f"{obj_name}_mats"]):
                if m not in all_mat_names:
                    all_mat_names.append(m)

        tex_entries = []
        for m in all_mat_names:
            w, h, rgba = load_rgba_for_material(m)
            tex_entries.append((m, w, h, rgba))

        parts_out = []
        for obj_name in ("bowl", "soup"):
            mats = list(raw[f"{obj_name}_mats"])
            sub_verts = []
            sub_nrms = []
            sub_uvs = []
            sub_mat_ids = []
            sub_tris = []
            v_off = 0
            for mi, mname in enumerate(mats):
                p_b = raw[f"bowl_p_{mi}" if obj_name == "bowl" else f"soup_p_{mi}"]
                n_b = raw[f"bowl_n_{mi}" if obj_name == "bowl" else f"soup_n_{mi}"]
                u_b = raw[f"bowl_u_{mi}" if obj_name == "bowl" else f"soup_u_{mi}"]
                up, un = blender_to_unity(p_b, n_b)
                uu = u_b.reshape(-1, 3, 2)[:, [0, 2, 1], :].reshape(-1, 2).astype(np.float32)

                # Local coordinates relative to bowl bottom-center, scaled to Granny world units
                lp = np.stack([
                    (up[:, 0] - ref_cx) * SCALE,
                    (up[:, 1] - ref_cy) * SCALE,
                    (up[:, 2] - ref_cz) * SCALE,
                ], axis=1).astype(np.float32)

                nv = len(lp)
                idx = np.arange(v_off, v_off + nv, dtype=np.int32)
                sub_verts.append(lp)
                sub_nrms.append(un)
                sub_uvs.append(uu)
                sub_mat_ids.append(all_mat_names.index(mname))
                sub_tris.append(idx)
                v_off += nv

            pv = np.concatenate(sub_verts, axis=0)
            pn = np.concatenate(sub_nrms, axis=0)
            pu = np.concatenate(sub_uvs, axis=0)
            parts_out.append((obj_name, pv, pn, pu, sub_mat_ids, sub_tris))
            print(
                f"  Part '{obj_name}': verts={len(pv)} tris={len(pv)//3} "
                f"local_lo={pv.min(0).round(3)} local_hi={pv.max(0).round(3)} mats={[all_mat_names[i] for i in sub_mat_ids]}"
            )

    OUT_BIN.parent.mkdir(parents=True, exist_ok=True)
    with OUT_BIN.open("wb") as f:
        f.write(b"MIEBWL01")
        f.write(struct.pack("<3f", float(TARGET_POS[0]), float(TARGET_POS[1]), float(TARGET_POS[2])))
        f.write(struct.pack("<i", len(tex_entries)))
        for mname, w, h, rgba in tex_entries:
            nb = mname.encode("utf-8")
            f.write(struct.pack("<i", len(nb)))
            f.write(nb)
            f.write(struct.pack("<iii", w, h, len(rgba)))
            f.write(rgba)
        f.write(struct.pack("<i", len(parts_out)))
        for obj_name, pv, pn, pu, sub_mat_ids, sub_tris in parts_out:
            nb = obj_name.encode("utf-8")
            f.write(struct.pack("<i", len(nb)))
            f.write(nb)
            f.write(struct.pack("<ii", len(pv), len(sub_tris)))
            f.write(pv.tobytes())
            f.write(pn.tobytes())
            f.write(pu.tobytes())
            for mid, idx in zip(sub_mat_ids, sub_tris):
                f.write(struct.pack("<ii", mid, len(idx)))
                f.write(idx.tobytes())

    print(f"Wrote {OUT_BIN.name}: {OUT_BIN.stat().st_size:,} bytes @ world={TARGET_POS.tolist()}")


if __name__ == "__main__":
    main()
