"""Export the Citlali ghost 'pillow' meshes from Granny_Sleep.blend -> citlali_ghost.bin (gzip).
Run: blender.exe -b Granny_Sleep.blend --python export_ghost.py -- <out.bin>
Layout (little endian, inside gzip):
  "CGHO" | i32 meshCount | meshes... | i32 texW | i32 texH | rgba bytes
mesh: i32 nameLen,name | i32 vcount | pos f32*3*v | nor f32*3*v | uv f32*2*v
      | i32 boneNameCount, (i32 len,name)* | idx i32*4*v | w f32*4*v | i32 subCount, (i32 count, i32*count)*
Coordinates: Blender -> Unity as in export_citlali.py (p = s*(-x, z, -y), reversed winding).
"""
import bpy, sys, struct, gzip
from mathutils import Matrix, Vector
import numpy as np

S = 1.0431755254988864  # model export scale (export_meta.json)
C3 = Matrix(((-1, 0, 0), (0, 0, 1), (0, -1, 0)))
NAMES = ("SkillObj_Citlali_Ghost01_Model", "SkillObj_Citlali_Ghost01_Emo02")
out = sys.argv[sys.argv.index("--") + 1]

arm = [o for o in bpy.context.scene.objects if o.type == 'ARMATURE'][0]
arm.data.pose_position = 'REST'
meshes = [bpy.data.objects[n] for n in NAMES]
for o in meshes:
    for m in o.modifiers:
        if m.type == 'NODES':
            m.show_viewport = False
            m.show_render = False
bpy.context.view_layer.update()
dg = bpy.context.evaluated_depsgraph_get()

def s(txt):
    b = txt.encode("utf-8"); return struct.pack("<i", len(b)) + b

parts = [b"CGHO", struct.pack("<i", len(meshes))]
image = None
for o in meshes:
    oe = o.evaluated_get(dg)
    me = oe.to_mesh()
    me.calc_loop_triangles()
    mw = o.matrix_world
    nmat = mw.to_3x3().inverted().transposed()
    uvl = me.uv_layers.get("UV0") or me.uv_layers.active
    cn = me.corner_normals
    orig = o.data
    gname = {g.index: g.name for g in o.vertex_groups}
    vw = []
    for v in orig.vertices:
        ws = sorted([(g.weight, gname[g.group]) for g in v.groups if g.weight > 1e-5 and g.group in gname], reverse=True)[:4]
        tot = sum(w for w, _ in ws)
        if tot <= 0:
            ws = [(1.0, o.vertex_groups[0].name)]; tot = 1.0
        ws = [(w / tot, n) for w, n in ws]
        while len(ws) < 4: ws.append((0.0, ws[0][1]))
        vw.append(ws)
    table = []
    def tid(n):
        if n not in table: table.append(n)
        return table.index(n)
    vmap = {}; pos = []; nor = []; uvs = []; idx = []; wts = []; tris = []
    for tri in me.loop_triangles:
        for corner in (0, 2, 1):
            li, vi = tri.loops[corner], tri.vertices[corner]
            n = cn[li].vector; t = uvl.data[li].uv
            key = (vi, round(n[0], 4), round(n[1], 4), round(n[2], 4), round(t[0], 5), round(t[1], 5))
            k = vmap.get(key)
            if k is None:
                k = len(pos); vmap[key] = k
                co = C3 @ (mw @ me.vertices[vi].co)
                nn = (C3 @ (nmat @ Vector(n))).normalized()
                pos.append((co.x * S, co.y * S, co.z * S)); nor.append(tuple(nn)); uvs.append((t[0], t[1]))
                idx.append([tid(nm) for _, nm in vw[vi]]); wts.append([w for w, _ in vw[vi]])
            tris.append(k)
    oe.to_mesh_clear()
    if image is None:
        for nd in o.material_slots[0].material.node_tree.nodes:
            if nd.type == 'TEX_IMAGE' and nd.image:
                image = nd.image; break
    parts.append(s(o.name)); parts.append(struct.pack("<i", len(pos)))
    parts.append(np.array(pos, dtype="<f4").tobytes()); parts.append(np.array(nor, dtype="<f4").tobytes())
    parts.append(np.array(uvs, dtype="<f4").tobytes())
    parts.append(struct.pack("<i", len(table)))
    for n in table: parts.append(s(n))
    parts.append(np.array(idx, dtype="<i4").tobytes()); parts.append(np.array(wts, dtype="<f4").tobytes())
    parts.append(struct.pack("<i", 1)); parts.append(struct.pack("<i", len(tris))); parts.append(np.array(tris, dtype="<i4").tobytes())
    print("[GhostExport]", o.name, "verts", len(pos), "tris", len(tris) // 3, "bones", table)

w, h = image.size
px = np.empty(w * h * 4, dtype=np.float32)
image.pixels.foreach_get(px)
rgba = (np.clip(px, 0, 1) * 255.0 + 0.5).astype(np.uint8).tobytes()
parts.append(struct.pack("<ii", w, h)); parts.append(rgba)
with gzip.open(out, "wb", compresslevel=6) as f:
    f.write(b"".join(parts))
print("[GhostExport] wrote", out, image.name, w, h)
