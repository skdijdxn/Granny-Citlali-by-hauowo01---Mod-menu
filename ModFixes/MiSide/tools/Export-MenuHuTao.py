"""
Export 'f:\\animation\\Granny\\New animation\\Hu Tao main menu.blend' to a self-contained
portable binary 'F:\\Granny\\BepInEx\\plugins\\CitlaliMod\\miside-hutao-menu.bin' (gzipped MIHTM001).

Run via Blender 4.2+:
  "F:\\blender 41\\data\\blender.exe" -b "f:\\animation\\Granny\\New animation\\Hu Tao main menu.blend" \
      --python "F:\\Granny\\ModFixes\\MiSide\\tools\\Export-MenuHuTao.py"
"""
import bpy, bmesh, mathutils, struct, gzip, os, math
import numpy as np

OUT_PATH = r"F:\Granny\BepInEx\plugins\CitlaliMod\miside-hutao-menu.bin"

scene = bpy.context.scene
cam = bpy.data.objects.get("Camera")
if cam is None:
    raise RuntimeError("Missing Camera in blend!")

cam_inv = cam.matrix_world.inverted()
cam_fov_y = math.degrees(cam.data.angle_y)
print(f"Blender Camera: fov_y={cam_fov_y:.4f} deg, loc={tuple(round(x,4) for x in cam.location)}")

# Blender camera space: X=right, Y=up, Z=-forward (forward is -Z)
# Unity camera space:   X=right, Y=up, Z=+forward (forward is +Z)
# Since Z flips sign, triangle winding reverses (v0, v2, v1) and normal Z flips sign!
def bl_cam_to_unity_cam(v):
    return (v.x, v.y, -v.z)

def bl_cam_norm_to_unity_cam(n):
    return (n.x, n.y, -n.z)

# Target meshes: visible Hu Tao meshes + Sign '11'
# Check EyeStar / Plane.001 visibility first!
hutao_mesh_names = ["HoYoverse - Hutao Face", "HoYoverse - Hutao Hair", "Hat", "Eye", "EyeStar"]
sign_name = "11"

# Classify material slots into 5 buckets:
#   0 = Face, 1 = Body, 2 = Hair, 3 = Eye, 4 = Sign11 (alpha-blended cutout!)
def classify_mat(obj_name, mat_name):
    if obj_name == sign_name or mat_name == "11":
        return 4
    if obj_name == "Eye":
        return 3
    ml = (mat_name or "").lower()
    if "face" in ml:
        return 0
    if "hair" in ml:
        return 2
    return 1

# Collect active visible objects
active_objs = []
for nm in hutao_mesh_names + [sign_name]:
    o = bpy.data.objects.get(nm)
    if o is None or o.type != 'MESH' or len(o.data.polygons) == 0:
        continue
    if not o.visible_get() or o.hide_render:
        print(f"  Skipping hidden mesh: {nm}")
        continue
    # Disable Blender 4.1 Geometry Nodes modifiers (Outlines Body / Light Vectors) that break in 4.2
    # and collapse Hat & Eye to 0 polygons; keep only ARMATURE / deformation modifiers!
    for m in o.modifiers:
        if m.type == 'NODES':
            m.show_viewport = False
    active_objs.append(o)
    print(f"  Including mesh: {nm} (verts={len(o.data.vertices)}, polys={len(o.data.polygons)})")

# Sample frames 0..60 at step 2 -> 31 frames (0, 2, 4, ..., 60) = 2.0s seamless loop at 15fps with linear interp!
sample_frames = list(range(0, 61, 2))
anim_duration = 60.0 / float(scene.render.fps)
deps = bpy.context.evaluated_depsgraph_get()

# Pass 1 (frame 0): build unified topology (UVs, normals, triangle indices per submesh 0..4)
# We split vertices per loop (corner) only where UV/normal/submesh differs so UVs are 100% exact!
scene.frame_set(sample_frames[0])
deps.update()

# Track per-object evaluated vertex index mapping so frames 1..N reuse EXACT same topology!
vert_sources = []  # list of (obj_idx, src_vert_idx)
uvs = []
norms = []
subs = [[] for _ in range(5)]  # 0:Face, 1:Body, 2:Hair, 3:Eye, 4:Sign11

for oi, obj in enumerate(active_objs):
    eo = obj.evaluated_get(deps)
    me = eo.to_mesh()
    bm = bmesh.new()
    bm.from_mesh(me)
    bmesh.ops.triangulate(bm, faces=bm.faces[:])
    # Wait: bmesh triangulate preserves original vertex indices!
    # Store original vert index in a custom int layer before converting back?
    # Better: use me.calc_loop_triangles() directly on evaluated mesh (preserves exact me.vertices indices!)
    bm.free()
    me.calc_loop_triangles()
    uv_layer = me.uv_layers.active.data if me.uv_layers.active else None
    M = cam_inv @ eo.matrix_world
    N_mat = M.to_3x3().inverted().transposed()

    key_to_out = {}
    for lt in me.loop_triangles:
        m_idx = lt.material_index
        mat = obj.data.materials[m_idx] if m_idx < len(obj.data.materials) else None
        bucket = classify_mat(obj.name, mat.name if mat else "")
        tri_out = []
        for li in lt.loops:
            vi = me.loops[li].vertex_index
            uv = uv_layer[li].uv if uv_layer else mathutils.Vector((0.0, 0.0))
            n_b = (N_mat @ me.loops[li].normal).normalized()
            n_u = bl_cam_norm_to_unity_cam(n_b)
            key = (vi, round(uv.x, 5), round(uv.y, 5), round(n_u[0], 3), round(n_u[1], 3), round(n_u[2], 3))
            out_i = key_to_out.get(key)
            if out_i is None:
                out_i = len(vert_sources)
                key_to_out[key] = out_i
                vert_sources.append((oi, vi))
                uvs.append((float(uv.x), float(uv.y)))
                norms.append((float(n_u[0]), float(n_u[1]), float(n_u[2])))
            tri_out.append(out_i)
        # Flip winding (0, 2, 1) because Z flips from Blender camera (-Z fwd) to Unity camera (+Z fwd)!
        subs[bucket].extend((tri_out[0], tri_out[2], tri_out[1]))
    eo.to_mesh_clear()

total_verts = len(vert_sources)
print(f"Unified topology: total_verts={total_verts}, submesh tris={[len(s)//3 for s in subs]}")

# Pass 2: sample all 31 frames in Blender Camera -> Unity Camera space
frames_pos = np.zeros((len(sample_frames), total_verts, 3), dtype=np.float32)
for fi, fr in enumerate(sample_frames):
    scene.frame_set(fr)
    deps.update()
    # Evaluate each object's vertex array once per frame
    obj_verts_u = []
    for obj in active_objs:
        eo = obj.evaluated_get(deps)
        me = eo.to_mesh()
        M = cam_inv @ eo.matrix_world
        # Transform vertices to Unity camera space
        arr = np.empty((len(me.vertices), 3), dtype=np.float32)
        for vi, v in enumerate(me.vertices):
            p = M @ v.co
            arr[vi, 0] = p.x
            arr[vi, 1] = p.y
            arr[vi, 2] = -p.z
        obj_verts_u.append(arr)
        eo.to_mesh_clear()
    for out_i, (oi, vi) in enumerate(vert_sources):
        frames_pos[fi, out_i] = obj_verts_u[oi][vi]

# Compute exact reference depth d_b0 (center Z of Sign11 at frame 0) and Sign11 bbox at frame 0
sign_idxs = sorted(set(subs[4]))
sign_pts0 = frames_pos[0, sign_idxs]
d_b0 = float(sign_pts0[:, 2].mean())
# Verify Sign11 winding faces Unity camera (-Z in Unity camera space!)
s_p0, s_p1, s_p2 = frames_pos[0, subs[4][0]], frames_pos[0, subs[4][1]], frames_pos[0, subs[4][2]]
s_cross = np.cross(s_p1 - s_p0, s_p2 - s_p0)
print(f"Sign11 front-face cross in UnityCam={tuple(round(float(x),4) for x in s_cross)} (Unity LH CW front normal points -Z when cross.z > 0)")
print(f"Reference depth d_b0={d_b0:.4f}, Sign11 UnityCam X=[{sign_pts0[:,0].min():.4f},{sign_pts0[:,0].max():.4f}] Y=[{sign_pts0[:,1].min():.4f},{sign_pts0[:,1].max():.4f}] Z=[{sign_pts0[:,2].min():.4f},{sign_pts0[:,2].max():.4f}]")

# Re-center Z around d_b0 so runtime can uniformly scale by S = d_u * (tan(camFovY/2)/tan(blFovY/2)) / d_b0
# and place root at Unity Camera local (0, 0, d_u)!
# Wait: at vertex (x, y, z_rel = z - d_b0), after scaling by S and translating by (0, 0, d_u):
#   pos_u = (x * S, y * S, d_u + (z - d_b0) * S) -> EXACT perspective match at z == d_b0 with 100% uniform 3D scale!
frames_pos[:, :, 2] -= d_b0

pmin = frames_pos.min(axis=(0, 1))
pmax = frames_pos.max(axis=(0, 1))
pext = np.maximum(pmax - pmin, 1e-5)

# Load 4 PNG textures as RGBA32 via Blender (already bottom-to-top for Unity LoadRawTextureData!)
def load_tex_rgba(path, max_dim=1024):
    img = bpy.data.images.load(path, check_existing=False)
    w, h = int(img.size[0]), int(img.size[1])
    if max(w, h) > max_dim:
        scale_f = float(max_dim) / float(max(w, h))
        nw = max(1, int(round(w * scale_f)))
        nh = max(1, int(round(h * scale_f)))
        img.scale(nw, nh)
        w, h = nw, nh
    buf = np.empty(w * h * 4, dtype=np.float32)
    img.pixels.foreach_get(buf)
    rgba = np.clip(np.round(buf * 255.0), 0, 255).astype(np.uint8)
    bpy.data.images.remove(img)
    alpha_zero = int((rgba[3::4] < 10).sum())
    print(f"    alpha<10 pixels={alpha_zero}/{w*h}")
    return w, h, rgba.tobytes()

tex_paths = [
    (r"f:\genshit assets\character\Hu Tao\Avatar_Girl_Pole_Hutao_Tex_Face_Diffuse.png", 1024),
    (r"f:\genshit assets\character\Hu Tao\Avatar_Girl_Pole_Hutao_Tex_Body_Diffuse.png", 1024),
    (r"f:\genshit assets\character\Hu Tao\Avatar_Girl_Pole_Hutao_Tex_Hair_Diffuse.png", 1024),
    (r"C:\Users\hauxn\OneDrive\Pictures\11.png", 512),  # Keep full native 248x195 crisp RGBA with alpha!
]

with gzip.open(OUT_PATH, "wb", compresslevel=6) as gz:
    gz.write(b"MIHTM001")
    gz.write(struct.pack("<iifff", total_verts, len(sample_frames), anim_duration, cam_fov_y, d_b0))
    gz.write(struct.pack("<6f", float(pmin[0]), float(pmin[1]), float(pmin[2]), float(pext[0]), float(pext[1]), float(pext[2])))
    # UVs & normals
    uv_arr = np.array(uvs, dtype=np.float32)
    norm_arr = np.array(norms, dtype=np.float32)
    gz.write(uv_arr.tobytes())
    gz.write(norm_arr.tobytes())
    # 5 submeshes (0:Face, 1:Body, 2:Hair, 3:Eye, 4:Sign11)
    gz.write(struct.pack("<i", len(subs)))
    for s in subs:
        gz.write(struct.pack("<i", len(s)))
        gz.write(np.array(s, dtype=np.int32).tobytes())
    # Sign11 local bbox (at frame 0, after Z -= d_b0) for exact clickable BoxCollider
    s0 = frames_pos[0, sign_idxs]
    s_ctr = (s0.min(axis=0) + s0.max(axis=0)) * 0.5
    s_sz = np.maximum(s0.max(axis=0) - s0.min(axis=0), 0.04)
    gz.write(struct.pack("<6f", float(s_ctr[0]), float(s_ctr[1]), float(s_ctr[2]), float(s_sz[0]), float(s_sz[1]), float(s_sz[2])))
    # Quantized int16 frames
    q = np.clip(np.round(((frames_pos - pmin) / pext) * 65535.0) - 32768.0, -32768, 32767).astype(np.int16)
    gz.write(q.tobytes())
    # 4 RGBA32 textures (Face, Body, Hair, Sign11)
    for tp, md in tex_paths:
        w, h, raw = load_tex_rgba(tp, md)
        print(f"  Packed tex {os.path.basename(tp)}: {w}x{h} ({len(raw)} bytes)")
        gz.write(struct.pack("<iii", w, h, len(raw)))
        gz.write(raw)

print(f"Wrote {OUT_PATH} ({os.path.getsize(OUT_PATH):,} bytes)")
