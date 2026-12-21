"""Run inside Blender 4.1 (--factory-startup --background "freaky hu tao.blend" --python ...):
Evaluates all 6 visible Freaky Hu Tao meshes (Eye, EyeStar, Hat, Face+Body, Hair, Tongue)
across 25 looping animation frames (0..96 of the 100-frame 60fps loop), disables Blender's
duplicate outline modifiers (since Unity PrimoToonShader renders Citlali-style outlines),
converts to Unity coordinates (Y-up, facing +Z, scaled to Granny player eye height),
and saves raw geometry + 25 quantized vertex-animation frames to intermediate .npz."""
import os
import sys
import struct
import bpy
import numpy as np

OUT_PATH = r"C:\Users\hauxn\.gemini\antigravity\brain\db992fd1-358f-43f3-b76e-90ef3652c3fd\scratch\freaky_hutao_geo.npz"
SCALE = 2.55  # 1.56m * 2.55 = 3.98u total, eyes at 3.43u (dead-level with Granny player eyes!)
NUM_FRAMES = 25
FRAME_START = 0
FRAME_END = 100
FPS = 60.0

MESH_SPECS = [
    ("HoYoverse - Hutao Face", {"HoYoverse - Hutao Face": 0, "HoYoverse - Hutao Body": 1}),
    ("EyeStar", {"HoYoverse - Hutao Face": 0}),
    ("HoYoverse - Hutao Hair", {"HoYoverse - Hutao Hair": 2}),
    ("Hat", {"HoYoverse - Hutao Hair": 2, "HoYoverse - Hutao Body": 1, "HoYoverse - Hutao Face": 0}),
    ("Eye", {"HoYoverse - Hutao Hair": 3}),
    ("Tongue", {"Tongue-Normal": 4, "line02": 4}),
]

sc = bpy.context.scene

# Disable Blender duplicate outline / solidify outline modifiers so Citlali's PrimoToonShader handles outlines cleanly
for nm, _ in MESH_SPECS:
    obj = bpy.data.objects.get(nm)
    if obj is None:
        raise RuntimeError(f"Missing expected mesh object: {nm}")
    for mod in obj.modifiers:
        if "outline" in mod.name.lower() or mod.type == "SOLIDIFY":
            mod.show_viewport = False

# Pass 1: At frame 0, triangulate and build the unified indexed vertex layout (preserving exact per-corner UV0 & vertex Color!)
sc.frame_set(FRAME_START)
deps = bpy.context.evaluated_depsgraph_get()

# For each source mesh, record: (obj_name, src_vert_idx_per_out_vert) so frames 1..N update positions with 100% consistent topology!
out_uvs = []
out_cols = []
out_norms = []
submesh_tris = [[] for _ in range(5)]
mesh_vert_maps = []  # list of (obj_name, np.array of src_vert_indices, start_out_idx)

total_out_verts = 0

for obj_name, mat_to_sub in MESH_SPECS:
    obj = bpy.data.objects[obj_name]
    ev = obj.evaluated_get(deps)
    me = ev.to_mesh()
    me.calc_loop_triangles()

    uv_layer = me.uv_layers.get("UV0") or (me.uv_layers[0] if len(me.uv_layers) > 0 else None)
    col_attr = me.color_attributes.get("Col") or (me.color_attributes[0] if len(me.color_attributes) > 0 else None)

    mat_names = [m.name if m else "" for m in me.materials]
    nmat = ev.matrix_world.to_3x3().inverted_safe().transposed()

    # Deduplicate corners by (vert_idx, quantized_uv, quantized_col, quantized_norm)
    corner_cache = {}
    local_src_vidx = []
    start_out = total_out_verts

    for tri in me.loop_triangles:
        mname = mat_names[tri.material_index] if tri.material_index < len(mat_names) else ""
        sub_id = mat_to_sub.get(mname, list(mat_to_sub.values())[0])
        tri_idx = []
        for li in tri.loops:
            loop = me.loops[li]
            vi = loop.vertex_index
            if uv_layer is not None:
                uv = uv_layer.data[li].uv
                u, v = float(uv[0]), float(uv[1])
            else:
                u, v = 0.5, 0.5
            if col_attr is not None:
                if col_attr.domain == "CORNER":
                    c = col_attr.data[li].color
                else:
                    c = col_attr.data[vi].color
                cr, cg, cb, ca = float(c[0]), float(c[1]), float(c[2]), float(c[3])
            else:
                cr, cg, cb, ca = 1.0, 1.0, 1.0, 1.0

            wn = (nmat @ me.vertices[vi].normal).normalized()
            # Blender (-bx, bz, -by) -> Unity
            nx, ny, nz = float(-wn.x), float(wn.z), float(-wn.y)

            key = (vi, round(u * 2048), round(v * 2048), round(cr * 64), round(cg * 64), round(cb * 64), round(ca * 64))
            oid = corner_cache.get(key)
            if oid is None:
                oid = total_out_verts
                corner_cache[key] = oid
                local_src_vidx.append(vi)
                out_uvs.append((u, v))
                out_cols.append((cr, cg, cb, ca))
                out_norms.append((nx, ny, nz))
                total_out_verts += 1
            tri_idx.append(oid)

        # Flip winding (0, 2, 1) because (-bx, bz, -by) is a reflection (det = -1)
        submesh_tris[sub_id].extend((tri_idx[0], tri_idx[2], tri_idx[1]))

    mesh_vert_maps.append((obj_name, np.array(local_src_vidx, dtype=np.int32), start_out))
    ev.to_mesh_clear()

print(f"Unified Freaky Hu Tao topology: verts={total_out_verts}, submesh_tris={[len(t)//3 for t in submesh_tris]}")

# Pass 2: Sample 25 evenly spaced frames across 0..96 (100-frame seamless loop -> frame 100 == frame 0!)
frame_indices = [int(round(FRAME_START + i * (FRAME_END - FRAME_START) / NUM_FRAMES)) for i in range(NUM_FRAMES)]
anim_pos = np.zeros((NUM_FRAMES, total_out_verts, 3), dtype=np.float32)

for fi, fnum in enumerate(frame_indices):
    sc.frame_set(fnum)
    deps = bpy.context.evaluated_depsgraph_get()
    for obj_name, src_vidx, start_out in mesh_vert_maps:
        obj = bpy.data.objects[obj_name]
        ev = obj.evaluated_get(deps)
        me = ev.to_mesh()
        mw = ev.matrix_world
        nv = len(me.vertices)
        # Extract all vertex coords into numpy array fast
        raw_co = np.empty(nv * 3, dtype=np.float32)
        me.vertices.foreach_get("co", raw_co)
        raw_co = raw_co.reshape(nv, 3)
        # Apply matrix_world (4x4)
        m4 = np.array(mw, dtype=np.float32)
        wco = raw_co @ m4[:3, :3].T + m4[:3, 3]
        # Gather by src_vidx and convert Blender (bx, by, bz) -> Unity (-bx, bz, -by) * SCALE
        sel = wco[src_vidx]
        u_pos = np.empty_like(sel)
        u_pos[:, 0] = -sel[:, 0] * SCALE
        u_pos[:, 1] =  sel[:, 2] * SCALE
        u_pos[:, 2] = -sel[:, 1] * SCALE
        anim_pos[fi, start_out:start_out + len(src_vidx), :] = u_pos
        ev.to_mesh_clear()

# Center XZ slightly around base frame's torso/foot center so local origin (0,0,0) is right at Hu Tao's feet!
base = anim_pos[0]
cx = 0.5 * (base[:, 0].min() + base[:, 0].max())
cz = 0.5 * (base[:, 2].min() + base[:, 2].max())
min_y = base[:, 1].min()
anim_pos[:, :, 0] -= cx
anim_pos[:, :, 1] -= min_y
anim_pos[:, :, 2] -= cz

# Log exact Eye & Tongue Unity Y/Z coordinates so gameplay positioning is exact!
for obj_name, src_vidx, start_out in mesh_vert_maps:
    sl = anim_pos[0, start_out:start_out + len(src_vidx), :]
    print(f"UNITY_BOUNDS {obj_name:24s}: X=[{sl[:,0].min():.3f},{sl[:,0].max():.3f}] Y=[{sl[:,1].min():.3f},{sl[:,1].max():.3f}] Z=[{sl[:,2].min():.3f},{sl[:,2].max():.3f}]")

np.savez_compressed(
    OUT_PATH,
    anim_pos=anim_pos,
    uvs=np.array(out_uvs, dtype=np.float32),
    norms=np.array(out_norms, dtype=np.float32),
    cols=np.array(out_cols, dtype=np.float32),
    sub0=np.array(submesh_tris[0], dtype=np.int32),
    sub1=np.array(submesh_tris[1], dtype=np.int32),
    sub2=np.array(submesh_tris[2], dtype=np.int32),
    sub3=np.array(submesh_tris[3], dtype=np.int32),
    sub4=np.array(submesh_tris[4], dtype=np.int32),
    duration=np.array([(FRAME_END - FRAME_START) / FPS], dtype=np.float32),
)
print(f"Wrote intermediate geometry -> {OUT_PATH} ({os.path.getsize(OUT_PATH)} bytes)")
