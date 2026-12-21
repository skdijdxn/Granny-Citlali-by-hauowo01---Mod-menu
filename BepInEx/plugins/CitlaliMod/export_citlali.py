"""
Citlali / Granny exporter for Goo Engine (Blender 4.1) -> Unity runtime loader (CitlaliMod).

Usage:
  "F:\\goo-engine-main\\blender.exe" -b "<input.blend>" --python export_citlali.py -- "<output_dir>" [options]

Options:
  --model              also export the character model (mesh/skeleton/materials/textures) -> citlali_model.bin
  --no-anim            do not export the animation clip
  --clip NAME          clip name (default: .blend file stem, e.g. Granny_Walk_start)
  --height 1.65        target character height in metres (Unity units) used for normalisation
  --inplace            remove horizontal (XZ) root motion from the clip
  --no-bake            skip the in-memory visual-keying bake (not recommended)
  --glb                additionally write a reference .glb via bpy.ops.export_scene.gltf

The .blend file is NEVER saved: everything (bake, modifier toggles) happens only in memory.

Coordinate conversion Blender (RH, Z-up, -Y forward) -> Unity (LH, Y-up, +Z forward):
  p_unity = s * (-x, z, -y)            i.e. C = [[-1,0,0],[0,0,1],[0,-1,0]]  (det = -1)
  M_unity = C * M_blender * C^-1  for every transform (rotation stays proper).
Reverse triangle winding after the reflection so front faces agree with authored normals.
"""
import bpy, sys, os, struct, gzip, json, math, time
from mathutils import Matrix, Vector

MAGIC_MODEL = b"CTLM"
MAGIC_ANIM = b"CTLA"
VERSION = 2

PRIMOTOON_TEXTURES = (
    "Avatar_Girl_Catalyst_CitlaliCostumeXia_Body_Diffuse.png",
    "Avatar_Girl_Catalyst_CitlaliCostumeXia_Body_Lightmap.png",
    "Avatar_Girl_Catalyst_CitlaliCostumeXia_Body_Normalmap.png",
    "Avatar_Girl_Catalyst_CitlaliCostumeXia_Body_Shadow_Ramp.png",
    "Avatar_Girl_Catalyst_CitlaliCostumeXia_Hair_Diffuse.png",
    "Avatar_Girl_Catalyst_CitlaliCostumeXia_Hair_Lightmap.png",
    "Avatar_Girl_Catalyst_CitlaliCostumeXia_Hair_Normalmap.png",
    "Avatar_Girl_Catalyst_CitlaliCostumeXia_Hair_Shadow_Ramp.png",
    "Avatar_Girl_Catalyst_CitlaliCostumeXia_Face_Diffuse.png",
    "Avatar_Girl_Tex_FaceLightmap.png",
    "Avatar_Tex_Face_Shadow.png",
    "Avatar_Tex_Leather_Reflectmap.png",
    "Avatar_Tex_Specular_Ramp.png",
    "WineBottle_lambert1_BaseColor.png",
)

C3 = Matrix(((-1, 0, 0), (0, 0, 1), (0, -1, 0)))
C4 = C3.to_4x4()
C4_INV = C4.inverted()


def log(*a):
    print("[CitlaliExport]", *a, flush=True)


# ----------------------------------------------------------------------------- args
def parse_args():
    argv = sys.argv[sys.argv.index("--") + 1:] if "--" in sys.argv else []
    opts = {"out": None, "model": False, "anim": True, "clip": None, "height": 1.65,
            "inplace": False, "bake": True, "glb": False}
    i = 0
    while i < len(argv):
        a = argv[i]
        if a == "--model": opts["model"] = True
        elif a == "--no-anim": opts["anim"] = False
        elif a == "--clip": i += 1; opts["clip"] = argv[i]
        elif a == "--height": i += 1; opts["height"] = float(argv[i])
        elif a == "--inplace": opts["inplace"] = True
        elif a == "--no-bake": opts["bake"] = False
        elif a == "--glb": opts["glb"] = True
        elif opts["out"] is None: opts["out"] = a
        else: raise SystemExit("Unknown argument: " + a)
        i += 1
    if not opts["out"]:
        raise SystemExit("Output directory required: -- <output_dir>")
    if not opts["clip"]:
        opts["clip"] = os.path.splitext(os.path.basename(bpy.data.filepath))[0]
    os.makedirs(opts["out"], exist_ok=True)
    return opts


# ----------------------------------------------------------------------------- binary writer
class W:
    def __init__(self): self.parts = []
    def i32(self, v): self.parts.append(struct.pack("<i", v))
    def f32(self, *v): self.parts.append(struct.pack("<%df" % len(v), *v))
    def raw(self, b): self.parts.append(b)
    def s(self, txt):
        b = txt.encode("utf-8"); self.i32(len(b)); self.parts.append(b)
    def save(self, path):
        data = b"".join(self.parts)
        with gzip.open(path, "wb", compresslevel=6) as f:
            f.write(data)
        log("wrote", path, "%.2f MB raw, %.2f MB gz" % (len(data) / 1e6, os.path.getsize(path) / 1e6))


def to_unity(m4, s):
    """Blender 4x4 (local->parent) -> (pos, quat xyzw, scale) in Unity space."""
    mu = C4 @ m4 @ C4_INV
    loc, rot, scl = mu.decompose()
    return (loc.x * s, loc.y * s, loc.z * s), (rot.x, rot.y, rot.z, rot.w), (scl.x, scl.y, scl.z)


# ----------------------------------------------------------------------------- scene discovery
def find_armature():
    arms = [o for o in bpy.context.scene.objects if o.type == 'ARMATURE']
    if not arms:
        raise SystemExit("No armature in file")
    # the armature with the most deform bones that is actually used by meshes
    def score(a):
        users = sum(1 for o in bpy.context.scene.objects if o.type == 'MESH' and any(
            m.type == 'ARMATURE' and m.object == a for m in o.modifiers))
        return (users, sum(1 for b in a.data.bones if b.use_deform))
    arms.sort(key=score, reverse=True)
    return arms[0]


def character_meshes(arm):
    vl = bpy.context.view_layer
    res = []
    for o in bpy.context.scene.objects:
        if o.type != 'MESH' or len(o.data.polygons) == 0 or o.hide_render:
            continue
        if o.name not in vl.objects or o.hide_get():
            continue
        if any(m.type == 'ARMATURE' and m.object == arm for m in o.modifiers) or o.parent == arm:
            res.append(o)
    return res


def bone_set(arm):
    """Deform bones + all their ancestors, ordered parents-first."""
    keep = set()
    for b in arm.data.bones:
        if b.use_deform:
            p = b
            while p:
                keep.add(p.name); p = p.parent
    ordered = []
    def visit(b):
        if b.name in keep: ordered.append(b.name)
        for c in b.children: visit(c)
    for b in arm.data.bones:
        if b.parent is None: visit(b)
    return ordered


# ----------------------------------------------------------------------------- bake
def visual_bake(arm, start, end):
    vl = bpy.context.view_layer
    for o in bpy.context.selected_objects:
        o.select_set(False)
    arm.hide_set(False); arm.hide_viewport = False
    arm.select_set(True)
    vl.objects.active = arm
    if bpy.context.mode != 'POSE':
        bpy.ops.object.mode_set(mode='POSE')
    for b in arm.data.bones:
        b.hide = False
        b.select = True
    ncons = sum(len(p.constraints) for p in arm.pose.bones)
    ad = arm.animation_data
    log("bake %s frames %d..%d (constraints=%d, action=%s, nla=%d, drivers=%d)" % (
        arm.name, start, end, ncons, ad.action.name if ad and ad.action else None,
        len(ad.nla_tracks) if ad else 0, len(ad.drivers) if ad else 0))
    t = time.time()
    bpy.ops.nla.bake(frame_start=start, frame_end=end, only_selected=False, visual_keying=True,
                     clear_constraints=True, use_current_action=True, bake_types={'POSE'})
    # Drivers on bone transforms would be re-applied on top of the baked keys -> remove them (memory only)
    ad = arm.animation_data
    if ad:
        removed = 0
        for d in list(ad.drivers):
            if d.data_path.startswith("pose.bones") and d.data_path.split(".")[-1] in (
                    "location", "rotation_quaternion", "rotation_euler", "rotation_axis_angle", "scale"):
                ad.drivers.remove(d); removed += 1
        # NLA tracks were folded into the baked action -> mute them so they are not added twice
        for tr in ad.nla_tracks:
            tr.mute = True
        log("bake done in %.1fs, removed %d bone drivers, action=%s" % (
            time.time() - t, removed, ad.action.name if ad.action else None))
    bpy.ops.object.mode_set(mode='OBJECT')


# ----------------------------------------------------------------------------- rest mesh helpers
def set_rest(arm, meshes, rest):
    arm.data.pose_position = 'REST' if rest else 'POSE'
    for o in meshes:
        for m in o.modifiers:
            if m.type == 'NODES':      # outlines / light-vector GN modifiers are Goo-only effects
                m.show_viewport = False; m.show_render = False
    bpy.context.view_layer.update()


def rest_height(arm, meshes):
    set_rest(arm, meshes, True)
    dg = bpy.context.evaluated_depsgraph_get()
    zmin, zmax = 1e9, -1e9
    for o in meshes:
        oe = o.evaluated_get(dg)
        me = oe.to_mesh()
        mw = o.matrix_world
        for v in me.vertices:
            z = (mw @ v.co).z
            zmin = min(zmin, z); zmax = max(zmax, z)
        oe.to_mesh_clear()
    set_rest(arm, meshes, False)
    return zmin, zmax


# ----------------------------------------------------------------------------- materials / textures
def diffuse_image(mat):
    if not mat or not mat.use_nodes:
        return None
    nodes = [n for n in mat.node_tree.nodes if n.type == 'TEX_IMAGE' and n.image]
    def pick(pred):
        for n in nodes:
            if pred(n): return n.image
        return None
    img = (pick(lambda n: n.name.lower().endswith("diffuse_uv0")) or
           pick(lambda n: "diffuse" in n.name.lower() and "outline" not in n.name.lower()) or
           pick(lambda n: "diffuse" in n.image.name.lower()))
    if img: return img
    for n in mat.node_tree.nodes:
        if n.type == 'BSDF_PRINCIPLED':
            l = n.inputs['Base Color'].links
            if l and l[0].from_node.type == 'TEX_IMAGE' and l[0].from_node.image:
                return l[0].from_node.image
    return nodes[0].image if nodes else None


def image_rgba_bytes(img):
    import numpy as np
    w, h = img.size
    px = np.empty(w * h * 4, dtype=np.float32)
    img.pixels.foreach_get(px)
    return w, h, (np.clip(px, 0, 1) * 255.0 + 0.5).astype(np.uint8).tobytes()


# ----------------------------------------------------------------------------- model export
def export_model(arm, meshes, bones, s, out):
    set_rest(arm, meshes, True)
    dg = bpy.context.evaluated_depsgraph_get()
    bidx = {n: i for i, n in enumerate(bones)}
    root_name = bones[0]
    w = W()
    w.raw(MAGIC_MODEL); w.i32(VERSION); w.f32(s)

    # skeleton (rest, parent-relative, Unity space)
    w.i32(len(bones))
    aw = arm.matrix_world
    for n in bones:
        b = arm.data.bones[n]
        if b.parent is None:
            m = aw @ b.matrix_local; pi = -1
        else:
            m = b.parent.matrix_local.inverted() @ b.matrix_local; pi = bidx[b.parent.name]
        p, q, sc = to_unity(m, s)
        w.s(n); w.i32(pi); w.f32(*p); w.f32(*q); w.f32(*sc)

    # materials & textures
    mats, mat_index, images, img_index = [], {}, [], {}
    def add_image(img):
        if img and img.size[0] > 0 and img.name not in img_index:
            img_index[img.name] = len(images)
            images.append(img)

    def mat_id(m):
        key = m.name if m else "__none__"
        if key not in mat_index:
            img = diffuse_image(m)
            ti = -1
            if img:
                add_image(img)
                ti = img_index.get(img.name, -1)
            if m and m.use_nodes and m.node_tree:
                for n in m.node_tree.nodes:
                    if n.type == 'TEX_IMAGE' and n.image:
                        add_image(n.image)
            col = (1, 1, 1, 1)
            mat_index[key] = len(mats); mats.append((key, ti, col))
        return mat_index[key]

    mesh_blobs = []
    for o in meshes:
        oe = o.evaluated_get(dg)
        me = oe.to_mesh()
        orig = o.data
        if len(me.vertices) != len(orig.vertices):
            log("WARN vertex count differs for", o.name)
        me.calc_loop_triangles()
        mw = o.matrix_world
        nmat = mw.to_3x3().inverted().transposed()
        uv_layer0 = me.uv_layers.get("UV0") or next((l for l in me.uv_layers if l.active_render), None) or me.uv_layers.active
        uv_layer1 = me.uv_layers.get("UV1") or uv_layer0
        uvs0 = uv_layer0.data if uv_layer0 else None
        uvs1 = uv_layer1.data if uv_layer1 else uvs0
        ca = me.color_attributes.get("Col")
        ca_data = ca.data if ca else None
        ca_point = (ca is not None and ca.domain == 'POINT')
        cn = me.corner_normals if hasattr(me, "corner_normals") else None
        if cn is None:
            me.calc_normals_split()
        # weights per original vertex
        gname = {g.index: g.name for g in o.vertex_groups}
        fallback = bidx.get(o.parent_bone, 0) if o.parent_type == 'BONE' else 0
        vweights = []
        unweighted = 0
        for v in orig.vertices:
            ws = [(g.weight, bidx[gname[g.group]]) for g in v.groups
                  if g.weight > 1e-5 and gname.get(g.group) in bidx]
            ws.sort(reverse=True); ws = ws[:4]
            tot = sum(x[0] for x in ws)
            if tot <= 0:
                ws = [(1.0, fallback)]; tot = 1.0; unweighted += 1
            ws = [(a / tot, b) for a, b in ws] + [(0.0, 0)] * (4 - len(ws))
            vweights.append(ws)
        slot_mats = [mat_id(sl.material) for sl in o.material_slots] or [mat_id(None)]
        vmap = {}
        pos, nor, uv0, uv1, col_arr, bw = [], [], [], [], [], []
        subs = {}
        for tri in me.loop_triangles:
            mi = slot_mats[min(tri.material_index, len(slot_mats) - 1)]
            lst = subs.setdefault(mi, [])
            for corner in (0, 2, 1):
                li, vi = tri.loops[corner], tri.vertices[corner]
                n = cn[li].vector if cn is not None else me.loops[li].normal
                t0 = uvs0[li].uv if uvs0 else (0.0, 0.0)
                t1 = uvs1[li].uv if uvs1 else t0
                if ca_data is not None:
                    c_item = ca_data[vi if ca_point else li]
                    vc = tuple(c_item.color_srgb) if hasattr(c_item, "color_srgb") else tuple(c_item.color)
                else:
                    vc = (1.0, 0.5, 0.5, 0.0)
                key = (vi, round(n[0], 4), round(n[1], 4), round(n[2], 4),
                       round(t0[0], 5), round(t0[1], 5), round(t1[0], 5), round(t1[1], 5),
                       round(vc[0], 3), round(vc[1], 3), round(vc[2], 3), round(vc[3], 3))
                idx = vmap.get(key)
                if idx is None:
                    idx = len(pos); vmap[key] = idx
                    co = C3 @ (mw @ me.vertices[vi].co)
                    nn = (C3 @ (nmat @ Vector(n))).normalized()
                    pos.append((co.x * s, co.y * s, co.z * s)); nor.append(tuple(nn))
                    uv0.append((t0[0], t0[1])); uv1.append((t1[0], t1[1]))
                    col_arr.append((vc[0], vc[1], vc[2], vc[3])); bw.append(vweights[vi])
                lst.append(idx)
        oe.to_mesh_clear()
        log("mesh %-12s verts=%d tris=%d submeshes=%d unweighted=%d" % (
            o.name, len(pos), sum(len(x) for x in subs.values()) // 3, len(subs), unweighted))
        mesh_blobs.append((o.name, pos, nor, uv0, uv1, col_arr, bw, subs))
    set_rest(arm, meshes, False)

    for pname in PRIMOTOON_TEXTURES:
        im = bpy.data.images.get(pname)
        if im:
            add_image(im)

    w.i32(len(images))
    for img in images:
        iw, ih, data = image_rgba_bytes(img)
        ln = img.name.lower()
        is_linear = 1 if ("lightmap" in ln or "normalmap" in ln or "face_shadow" in ln or "reflectmap" in ln or "specular_ramp" in ln) else 0
        is_clamp = 1 if "ramp" in ln else 0
        has_mips = 0 if "ramp" in ln else 1
        w.s(img.name); w.i32(iw); w.i32(ih); w.i32(is_linear); w.i32(is_clamp); w.i32(has_mips); w.i32(len(data)); w.raw(data)
        log("texture", img.name, iw, ih, "lin=%d clamp=%d mip=%d" % (is_linear, is_clamp, has_mips))
    w.i32(len(mats))
    for name, ti, col in mats:
        w.s(name); w.i32(ti); w.f32(*col)
        log("material %-50s tex=%s" % (name, images[ti].name if ti >= 0 else None))
    w.i32(len(mesh_blobs))
    for name, pos, nor, uv0, uv1, col_arr, bw, subs in mesh_blobs:
        w.s(name); w.i32(len(pos))
        w.raw(struct.pack("<%df" % (3 * len(pos)), *[c for p in pos for c in p]))
        w.raw(struct.pack("<%df" % (3 * len(nor)), *[c for p in nor for c in p]))
        w.raw(struct.pack("<%df" % (2 * len(uv0)), *[c for p in uv0 for c in p]))
        w.raw(struct.pack("<%df" % (2 * len(uv1)), *[c for p in uv1 for c in p]))
        w.raw(struct.pack("<%df" % (4 * len(col_arr)), *[c for p in col_arr for c in p]))
        w.raw(struct.pack("<%di" % (4 * len(bw)), *[x[1] for ws in bw for x in ws]))
        w.raw(struct.pack("<%df" % (4 * len(bw)), *[x[0] for ws in bw for x in ws]))
        w.i32(len(subs))
        for mi, idx in subs.items():
            w.i32(mi); w.i32(len(idx)); w.raw(struct.pack("<%di" % len(idx), *idx))
    w.save(os.path.join(out, "citlali_model.bin"))


# ----------------------------------------------------------------------------- animation export
def export_anim(arm, bones, s, clip, start, end, fps, inplace, out):
    sc = bpy.context.scene
    pbs = [arm.pose.bones[n] for n in bones]
    frames = []
    for f in range(start, end + 1):
        sc.frame_set(f)
        aw = arm.matrix_world.copy()
        fr = []
        for pb in pbs:
            if pb.parent is None:
                m = aw @ pb.matrix
            else:
                m = pb.parent.matrix.inverted() @ pb.matrix
            fr.append(to_unity(m, s))
        frames.append(fr)

    # root-motion analysis on the top deform bone (hips/pelvis)
    root_i = 0
    first_def = next((i for i, n in enumerate(bones) if arm.data.bones[n].use_deform), 0)
    def world_pos(fi, bi):
        # cheap: chain the parent-relative transforms
        chain = []
        b = arm.data.bones[bones[bi]]
        names = []
        while b: names.append(b.name); b = b.parent
        M = Matrix.Identity(4)
        bmap = {n: i for i, n in enumerate(bones)}
        for n in reversed(names):
            p, q, scl = frames[fi][bmap[n]]
            from mathutils import Quaternion
            M = M @ Matrix.LocRotScale(Vector(p), Quaternion((q[3], q[0], q[1], q[2])), Vector(scl))
        return M.translation
    p0 = world_pos(0, first_def); p1 = world_pos(len(frames) - 1, first_def)
    disp = p1 - p0
    log("clip %s: hips(%s) displacement first->last frame = (%.3f, %.3f, %.3f) m" % (
        clip, bones[first_def], disp.x, disp.y, disp.z))

    if inplace:
        # remove the linear horizontal drift of the hips, applied on root-level bones
        n = len(frames)
        for fi in range(n):
            pf = world_pos(fi, first_def) - p0
            for bi, name in enumerate(bones):
                if arm.data.bones[name].parent is None:
                    p, q, scl = frames[fi][bi]
                    frames[fi][bi] = ((p[0] - pf.x, p[1], p[2] - pf.z), q, scl)
        log("clip %s: horizontal root motion removed (--inplace)" % clip)

    # variation check
    moving = 0
    for bi in range(len(bones)):
        a = frames[0][bi]
        for fr in frames[1:]:
            b = fr[bi]
            if max(abs(a[0][k] - b[0][k]) for k in range(3)) > 1e-4 or \
               max(abs(a[1][k] - b[1][k]) for k in range(4)) > 1e-4:
                moving += 1; break
    log("clip %s: %d frames @ %d fps (%.2fs), %d/%d bones animated" % (
        clip, len(frames), fps, (len(frames) - 1) / fps, moving, len(bones)))
    if moving == 0:
        raise SystemExit("ERROR: clip %s has no transform variation" % clip)

    w = W()
    w.raw(MAGIC_ANIM); w.i32(VERSION); w.s(clip); w.f32(float(fps)); w.i32(len(frames)); w.i32(len(bones))
    for n in bones: w.s(n)
    for fr in frames:
        w.raw(struct.pack("<%df" % (10 * len(fr)), *[c for (p, q, scl) in fr for c in (*p, *q, *scl)]))
    w.save(os.path.join(out, clip + ".anim.bin"))
    return {"frames": len(frames), "fps": fps, "animated_bones": moving,
            "hips_displacement": [disp.x, disp.y, disp.z]}


# ----------------------------------------------------------------------------- main
def main():
    o = parse_args()
    sc = bpy.context.scene
    log("file", bpy.data.filepath, "->", o["out"])
    if bpy.context.object and bpy.context.object.mode != 'OBJECT':
        bpy.ops.object.mode_set(mode='OBJECT')
    arm = find_armature()
    meshes = character_meshes(arm)
    bones = bone_set(arm)
    start, end, fps = sc.frame_start, sc.frame_end, int(round(sc.render.fps / sc.render.fps_base))
    log("armature", arm.name, "bones exported", len(bones), "meshes", [m.name for m in meshes])

    meta_path = os.path.join(o["out"], "export_meta.json")
    meta = json.load(open(meta_path)) if os.path.exists(meta_path) else {"clips": {}}
    zmin, zmax = rest_height(arm, meshes)
    h = zmax - zmin
    s = o["height"] / h
    if "scale" in meta and not o["model"]:
        if abs(meta["scale"] - s) > 1e-3:
            log("WARN scale from this file %.5f differs from model scale %.5f, using model scale" % (s, meta["scale"]))
        s = meta["scale"]
    log("rest height %.4f (z %.3f..%.3f) -> scale %.5f for target %.2f m" % (h, zmin, zmax, s, o["height"]))

    if o["bake"]:
        visual_bake(arm, start, end)

    if o["model"]:
        export_model(arm, meshes, bones, s, o["out"])
        meta.update({"scale": s, "height": o["height"], "rest_height_blender": h, "armature": arm.name,
                     "bones": bones, "source_model": bpy.data.filepath})

    if o["anim"]:
        missing = [b for b in meta.get("bones", bones) if b not in arm.data.bones]
        if missing:
            log("WARN %d model bones missing in this file: %s" % (len(missing), missing[:10]))
        info = export_anim(arm, bones, s, o["clip"], start, end, fps, o["inplace"], o["out"])
        info.update({"source": bpy.data.filepath, "frame_start": start, "frame_end": end,
                     "inplace": o["inplace"]})
        meta["clips"][o["clip"]] = info

    if o["glb"]:
        path = os.path.join(o["out"], o["clip"] + ".glb")
        for ob in bpy.context.selected_objects: ob.select_set(False)
        arm.select_set(True)
        for m in meshes: m.select_set(True)
        bpy.ops.export_scene.gltf(filepath=path, export_format='GLB', use_selection=True,
                                  export_animations=True, export_bake_animation=True,
                                  export_force_sampling=True, export_def_bones=True,
                                  export_yup=True, export_apply=False)
        log("wrote", path)

    json.dump(meta, open(meta_path, "w"), indent=1)
    log("DONE (the .blend file was not saved)")


try:
    main()
except SystemExit as e:
    if e.code not in (None, 0):
        log("FAILED:", e.code)
    raise
