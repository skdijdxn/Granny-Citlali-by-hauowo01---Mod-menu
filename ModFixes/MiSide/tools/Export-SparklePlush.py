"""Export f:\goo engine 4.1.1\model\SparklePlush_4_1.blend -> miside-sparkle-plush.bin (MISPK001)
and render a verification preview PNG.

Run with:
  & "F:\blender 41\data\blender.exe" --background "f:\goo engine 4.1.1\model\SparklePlush_4_1.blend" --python "F:\Granny\ModFixes\MiSide\tools\Export-SparklePlush.py"
"""
import bpy
import bmesh
import gzip
import math
import os
import struct
import numpy as np
from mathutils import Vector

OUT_BIN = r"F:\Granny\ModFixes\MiSide\build\miside-sparkle-plush.bin"
PREVIEW_DIR = r"C:\Users\hauxn\.gemini\antigravity\brain\94509d17-66dd-43e6-9564-00733976299f\scratch\mesh_renders"
os.makedirs(PREVIEW_DIR, exist_ok=True)


def extract_sparkle_plush():
    obj = bpy.data.objects.get("Sparkle Plush")
    if obj is None:
        raise RuntimeError("Mesh 'Sparkle Plush' not found in blend file")

    depsgraph = bpy.context.evaluated_depsgraph_get()
    eval_obj = obj.evaluated_get(depsgraph)
    mesh = eval_obj.to_mesh()

    # Keep ONLY non-Line material faces (skip inverted-hull outline 'Line' material!)
    line_mat_indices = set()
    for i, m in enumerate(mesh.materials):
        if m and "line" in m.name.lower():
            line_mat_indices.add(i)
    print("Materials:", [(i, m.name if m else None) for i, m in enumerate(mesh.materials)], "skipping:", line_mat_indices)

    bm = bmesh.new()
    bm.from_mesh(mesh)
    bmesh.ops.triangulate(bm, faces=bm.faces[:])
    uv_layer = bm.loops.layers.uv.active
    mat_world = eval_obj.matrix_world
    norm_mat = mat_world.to_3x3().inverted().transposed()

    # Collect per-loop vertices for clean UV seams & normals
    # Blender coords (X, Y_back, Z_up) -> Unity left-handed coords:
    # Check facing direction first in Blender space!
    raw_v = []
    raw_n = []
    raw_uv = []
    tris = []
    vmap = {}

    for f in bm.faces:
        if f.material_index in line_mat_indices:
            continue
        if len(f.loops) != 3:
            continue
        f_idx = []
        for loop in f.loops:
            co = mat_world @ loop.vert.co
            no = (norm_mat @ loop.vert.normal).normalized()
            uv = loop[uv_layer].uv if uv_layer else Vector((0.0, 0.0))
            key = (round(co.x, 5), round(co.y, 5), round(co.z, 5),
                   round(no.x, 4), round(no.y, 4), round(no.z, 4),
                   round(uv.x, 5), round(uv.y, 5))
            idx = vmap.get(key)
            if idx is None:
                idx = len(raw_v)
                vmap[key] = idx
                raw_v.append((co.x, co.y, co.z))
                raw_n.append((no.x, no.y, no.z))
                raw_uv.append((uv.x, uv.y))
            f_idx.append(idx)
        tris.append((f_idx[0], f_idx[1], f_idx[2]))

    bm.free()
    eval_obj.to_mesh_clear()

    v_bl = np.array(raw_v, dtype=np.float64)
    n_bl = np.array(raw_n, dtype=np.float64)
    uv = np.array(raw_uv, dtype=np.float32)
    tris = np.array(tris, dtype=np.int32)

    print("Blender bounds min:", np.round(v_bl.min(0), 4), "max:", np.round(v_bl.max(0), 4))

    # Convert Blender (X right, -Y front, +Z up) -> Unity (+X right, +Y up, +Z front):
    # (bx, by, bz) -> (-bx, bz, -by) so front (-Y in Blender) faces +Z in Unity (and determinant = +1, preserving winding? Wait:
    # det([[-1,0,0],[0,0,-1],[0,1,0]]) = -1 * (0 - (-1)) = -1! -> flip triangle winding (0, 2, 1)!)
    v_u = np.column_stack([-v_bl[:, 0], v_bl[:, 2], -v_bl[:, 1]])
    n_u = np.column_stack([-n_bl[:, 0], n_bl[:, 2], -n_bl[:, 1]])
    nl = np.linalg.norm(n_u, axis=1, keepdims=True)
    n_u = np.where(nl > 1e-6, n_u / np.maximum(nl, 1e-6), np.array([[0.0, 1.0, 0.0]]))
    tris_u = tris[:, [0, 2, 1]].copy()

    # Verify triangle winding matches vertex normals
    e1 = v_u[tris_u[:, 1]] - v_u[tris_u[:, 0]]
    e2 = v_u[tris_u[:, 2]] - v_u[tris_u[:, 0]]
    fn = np.cross(e1, e2)
    vn = (n_u[tris_u[:, 0]] + n_u[tris_u[:, 1]] + n_u[tris_u[:, 2]]) / 3.0
    dot_mean = float(np.mean(np.sum(fn * vn, axis=1)))
    print("Unity winding dot_mean:", round(dot_mean, 6))
    if dot_mean < 0:
        tris_u = tris_u[:, [0, 2, 1]].copy()
        print("Flipped winding to match outward normals.")

    # Normalize so bottom sits at Y=0, horizontally centered at X=0, Z=0, total height = 1.0 unit
    lo = v_u.min(0)
    hi = v_u.max(0)
    height = max(1e-4, hi[1] - lo[1])
    cx = 0.5 * (lo[0] + hi[0])
    cz = 0.5 * (lo[2] + hi[2])
    v_u[:, 0] = (v_u[:, 0] - cx) / height
    v_u[:, 1] = (v_u[:, 1] - lo[1]) / height
    v_u[:, 2] = (v_u[:, 2] - cz) / height

    lo2 = v_u.min(0)
    hi2 = v_u.max(0)
    print(f"Normalized Unity bounds: min={np.round(lo2, 4)} max={np.round(hi2, 4)} dims={np.round(hi2 - lo2, 4)}")
    print(f"Final verts={len(v_u)}, tris={len(tris_u)}")

    # Extract main color texture (Chap03_GameplayProp_SparkleBomb_01_Color.png), resize to 1024x1024 RGBA
    img = bpy.data.images.get("Chap03_GameplayProp_SparkleBomb_01_Color.png")
    if img is None:
        for im in bpy.data.images:
            if "sparkle" in im.name.lower() and "color" in im.name.lower():
                img = im
                break
    if img is None:
        raise RuntimeError("Sparkle color texture not found!")

    img_copy = img.copy()
    target_res = 1024
    if img_copy.size[0] != target_res or img_copy.size[1] != target_res:
        img_copy.scale(target_res, target_res)
    w, h = img_copy.size[0], img_copy.size[1]
    pix = np.array(img_copy.pixels[:], dtype=np.float32).reshape(h, w, 4)
    # Blender Image.pixels is bottom-to-top, matching Unity Texture2D.LoadRawTextureData!
    # Force opaque alpha=255 so DrawWorld never clips pixels.
    rgba = np.empty((h, w, 4), dtype=np.uint8)
    rgba[:, :, 0:3] = np.clip(np.round(pix[:, :, 0:3] * 255.0), 0, 255).astype(np.uint8)
    rgba[:, :, 3] = 255
    bpy.data.images.remove(img_copy)

    buf = bytearray()
    buf += b"MISPK001"
    buf += struct.pack("<3i", w, h, len(rgba.tobytes()))
    buf += rgba.tobytes()
    buf += struct.pack("<2i", len(v_u), len(tris_u) * 3)
    buf += v_u.astype("<f4").tobytes()
    buf += n_u.astype("<f4").tobytes()
    buf += uv.astype("<f4").tobytes()
    buf += tris_u.astype("<i4").tobytes()

    with open(OUT_BIN, "wb") as f:
        f.write(buf)
    print(f"Wrote {OUT_BIN}: {len(buf)/1024:.1f} KB")

    # Render front + 3/4 verification preview in Blender!
    scene = bpy.context.scene
    scene.render.engine = "BLENDER_EEVEE_NEXT" if hasattr(bpy.types, "RenderSettings") and "BLENDER_EEVEE_NEXT" in [e.identifier for e in scene.render.bl_rna.properties["engine"].enum_items] else "BLENDER_EEVEE"
    scene.render.resolution_x = 640
    scene.render.resolution_y = 640
    scene.render.film_transparent = False
    if scene.world and scene.world.use_nodes:
        bg = scene.world.node_tree.nodes.get("Background")
        if bg:
            bg.inputs[0].default_value = (0.18, 0.14, 0.24, 1.0)
            bg.inputs[1].default_value = 1.2

    # Build clean textured preview mesh from exported normalized geometry so we verify the EXACT exported mesh!
    for o in list(bpy.data.objects):
        o.hide_render = True
    me = bpy.data.meshes.new("PreviewSparkle")
    # Convert back to Blender Z-up for preview camera: (-ux, -uz, uy)
    pverts = [(-float(p[0]), -float(p[2]), float(p[1])) for p in v_u]
    pfaces = [(int(t[0]), int(t[2]), int(t[1])) for t in tris_u]
    me.from_pydata(pverts, [], pfaces)
    uv_l = me.uv_layers.new(name="UVMap")
    for poly in me.polygons:
        for li in poly.loop_indices:
            vi = me.loops[li].vertex_index
            uv_l.data[li].uv = (float(uv[vi, 0]), float(uv[vi, 1]))
    mat = bpy.data.materials.new("PreviewSparkleMat")
    mat.use_nodes = True
    nt = mat.node_tree
    bsdf = nt.nodes.get("Principled BSDF")
    tex_node = nt.nodes.new("ShaderNodeTexImage")
    tex_node.image = img
    nt.links.new(tex_node.outputs["Color"], bsdf.inputs["Base Color"])
    bsdf.inputs["Roughness"].default_value = 0.7
    me.materials.append(mat)
    pobj = bpy.data.objects.new("PreviewSparkleObj", me)
    scene.collection.objects.link(pobj)

    cam_data = bpy.data.cameras.new("PrevCam")
    cam_obj = bpy.data.objects.new("PrevCam", cam_data)
    scene.collection.objects.link(cam_obj)
    scene.camera = cam_obj
    # Front-3/4 view (front is -Y in Blender)
    cam_obj.location = Vector((0.85, -2.25, 0.72))
    direction = Vector((0.0, 0.0, 0.48)) - cam_obj.location
    cam_obj.rotation_euler = direction.to_track_quat("-Z", "Y").to_euler()

    key_data = bpy.data.lights.new("Key", type="AREA")
    key_data.energy = 120
    key_data.size = 2.0
    key_obj = bpy.data.objects.new("Key", key_data)
    scene.collection.objects.link(key_obj)
    key_obj.location = Vector((1.5, -2.2, 2.2))
    key_obj.rotation_euler = (Vector((0, 0, 0.5)) - key_obj.location).to_track_quat("-Z", "Y").to_euler()

    out_png = os.path.join(PREVIEW_DIR, "sparkle_plush_preview.png")
    scene.render.filepath = out_png
    bpy.ops.render.render(write_still=True)
    print("Rendered preview:", out_png)


extract_sparkle_plush()
