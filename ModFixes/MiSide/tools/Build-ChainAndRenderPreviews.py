"""Build:
  1. build/miside-cage-chain.bin (gzip, MICHA001):
     - Genuine 3D interlocking oval-torus steel chain wrapped around BaseCage_Mid + 3D padlock (body + U-shackle).
     - Includes brushed-steel 256x256 RGBA texture so it looks bright, metallic & crisp in MiSide DrawWorld shader!
  2. build/miside-boom-sound.bin (MIBOM001):
     - Punchy 1.8s @ 48kHz explosion sound effect for Gasoline Can on Kitchen Stove ("BOOOOOOM" achievement).
  3. Visual verification renders (Blender Workbench/EEVEE -> PNG) into scratch/mesh_renders/:
     - chain_on_cage.png
     - femboy_open_close.png
     - wine_bottle.png
     - stick_on_door.png
"""
import sys, os, math, struct, gzip
import numpy as np

BLENDER_EXE = r"F:\blender 5.1\blender.exe"
BUILD_DIR   = r"F:\Granny\ModFixes\MiSide\build"
RENDER_DIR  = r"C:\Users\hauxn\.gemini\antigravity\brain\94509d17-66dd-43e6-9564-00733976299f\scratch\mesh_renders"


def build_boom_sound(out_path):
    sr = 48000
    dur = 1.85
    n = int(sr * dur)
    t = np.linspace(0.0, dur, n, dtype=np.float64)
    rng = np.random.default_rng(42)

    # 1. Sub-bass shockwave punch (pitch drops 115Hz -> 24Hz)
    freq = 24.0 + 91.0 * np.exp(-t * 8.5)
    phase = 2.0 * np.pi * np.cumsum(freq) / sr
    sub = np.sin(phase) * np.exp(-t * 2.8) * np.minimum(1.0, t / 0.004)

    # 2. Mid-range blast crack
    mid = np.sin(2.0 * np.pi * (180.0 * np.exp(-t * 14.0) + 55.0) * t) * np.exp(-t * 9.0)

    # 3. Low-pass filtered broadband explosion roar
    white = rng.standard_normal(n)
    # Simple moving-average multi-pass low-pass for deep rumble
    roar = white.copy()
    for w in (15, 25, 35):
        k = np.ones(w) / w
        roar = np.convolve(roar, k, mode="same")
    roar = roar / (np.max(np.abs(roar)) + 1e-9) * np.exp(-t * 1.9) * np.minimum(1.0, t / 0.008)

    # 4. High-frequency initial crack & fiery crackle tail
    crack = white * np.exp(-t * 22.0) * 0.45
    crackle_env = (rng.random(n) > 0.996).astype(np.float64) * np.exp(-t * 1.5)
    crackle = np.convolve(crackle_env * rng.standard_normal(n), np.exp(-np.arange(120)/22.0), mode="same") * 0.35

    mix = 0.72 * sub + 0.35 * mid + 0.85 * roar + crack + crackle
    mix = np.tanh(mix * 1.65)  # warm saturation
    mix = mix / (np.max(np.abs(mix)) + 1e-9) * 0.96
    i16 = (np.clip(mix, -1.0, 1.0) * 32767.0).astype("<i2")
    with open(out_path, "wb") as f:
        f.write(b"MIBOM001")
        f.write(struct.pack("<ii", sr, len(i16)))
        f.write(i16.tobytes())
    print(f"[BoomSfx] Wrote {out_path}: sr={sr}, samples={len(i16)} ({dur:.2f}s)")


def make_brushed_steel_tex(size=256):
    # Procedural bright brushed steel texture (left half: forged light-silver steel for chain,
    # right half: warm gunmetal/brass-steel for padlock body)
    rng = np.random.default_rng(7)
    img = np.zeros((size, size, 4), dtype=np.uint8)
    y = np.linspace(0, 1, size)[:, None]
    x = np.linspace(0, 1, size)[None, :]
    # Horizontal brushed streaks + subtle specular band
    streaks = rng.normal(0.0, 0.04, (size, 1)) + rng.normal(0.0, 0.02, (size, size))
    band = 0.14 * np.sin(y * np.pi * 2.0) + 0.08 * np.cos(x * np.pi * 4.0)
    # Base steel color: bright cool silver-grey (~0.68..0.82 so DrawWorld never renders dark!)
    r = np.clip(0.70 + band + streaks, 0.42, 0.92)
    g = np.clip(0.73 + band + streaks, 0.44, 0.94)
    b = np.clip(0.78 + band + streaks, 0.48, 0.97)
    # Right half (U > 0.5): warm satin brass-gold for padlock body!
    brass_mask = x > 0.5
    r = np.where(brass_mask, np.clip(0.84 + band + streaks, 0.55, 0.98), r)
    g = np.where(brass_mask, np.clip(0.68 + band + streaks, 0.42, 0.86), g)
    b = np.where(brass_mask, np.clip(0.34 + band + streaks, 0.20, 0.52), b)
    img[:, :, 0] = (r * 255).astype(np.uint8)
    img[:, :, 1] = (g * 255).astype(np.uint8)
    img[:, :, 2] = (b * 255).astype(np.uint8)
    img[:, :, 3] = 255
    return size, size, img


def append_oval_link(verts, norms, uvs, tris, center, tangent, normal, major_r=0.052, minor_r=0.0145, elong=1.60, n_maj=16, n_min=8, u_range=(0.05, 0.45)):
    # Build an elongated hollow torus ring in world/local space around `center`,
    # with ring elongated along `tangent`, lying in the plane spanned by (tangent, binormal)!
    t = tangent / (np.linalg.norm(tangent) + 1e-9)
    n = normal - np.dot(normal, t) * t
    n = n / (np.linalg.norm(n) + 1e-9)
    b = np.cross(t, n)

    base_v = len(verts)
    for i in range(n_maj):
        th = 2.0 * math.pi * i / n_maj
        ct, st = math.cos(th), math.sin(th)
        # Stadium/oval centerline point
        px = major_r * elong * ct
        py = major_r * st
        # Outward radial direction in the ring plane
        dx = ct / elong
        dy = st
        dlen = math.hypot(dx, dy) + 1e-9
        rx, ry = dx / dlen, dy / dlen
        ring_c = center + t * px + b * py
        rad_v = t * rx + b * ry
        for j in range(n_min):
            ph = 2.0 * math.pi * j / n_min
            cp, sp = math.cos(ph), math.sin(ph)
            nv = rad_v * cp + n * sp
            pv = ring_c + nv * minor_r
            verts.append(tuple(pv))
            norms.append(tuple(nv))
            u = u_range[0] + (u_range[1] - u_range[0]) * (i / float(n_maj))
            v = j / float(n_min)
            uvs.append((u, v))

    for i in range(n_maj):
        inext = (i + 1) % n_maj
        for j in range(n_min):
            jnext = (j + 1) % n_min
            v00 = base_v + i * n_min + j
            v10 = base_v + inext * n_min + j
            v11 = base_v + inext * n_min + jnext
            v01 = base_v + i * n_min + jnext
            tris.extend([v00, v10, v11, v00, v11, v01])


def append_box(verts, norms, uvs, tris, center, size, u_range=(0.55, 0.95)):
    hx, hy, hz = size[0]*0.5, size[1]*0.5, size[2]*0.5
    cx, cy, cz = center
    faces = [
        ((-1,0,0), [(-hx,-hy,-hz), (-hx,-hy, hz), (-hx, hy, hz), (-hx, hy,-hz)]),
        (( 1,0,0), [( hx,-hy, hz), ( hx,-hy,-hz), ( hx, hy,-hz), ( hx, hy, hz)]),
        ((0,-1,0), [(-hx,-hy,-hz), ( hx,-hy,-hz), ( hx,-hy, hz), (-hx,-hy, hz)]),
        ((0, 1,0), [(-hx, hy, hz), ( hx, hy, hz), ( hx, hy,-hz), (-hx, hy,-hz)]),
        ((0,0,-1), [( hx,-hy,-hz), (-hx,-hy,-hz), (-hx, hy,-hz), ( hx, hy,-hz)]),
        ((0,0, 1), [(-hx,-hy, hz), ( hx,-hy, hz), ( hx, hy, hz), (-hx, hy, hz)]),
    ]
    for nm, pts in faces:
        b = len(verts)
        for idx_p, (px, py, pz) in enumerate(pts):
            verts.append((cx+px, cy+py, cz+pz))
            norms.append(nm)
            uvs.append((u_range[0] if idx_p in (0,3) else u_range[1], 0.1 if idx_p < 2 else 0.9))
        tris.extend([b, b+1, b+2, b, b+2, b+3])


def append_curved_tube(verts, norms, uvs, tris, pts, radius=0.018, n_min=10, u_range=(0.05, 0.45)):
    base_v = len(verts)
    n_pts = len(pts)
    for i, p in enumerate(pts):
        if i == 0: t = pts[1] - pts[0]
        elif i == n_pts - 1: t = pts[-1] - pts[-2]
        else: t = pts[i+1] - pts[i-1]
        t = t / (np.linalg.norm(t) + 1e-9)
        up = np.array([1.0, 0.0, 0.0]) if abs(t[0]) < 0.8 else np.array([0.0, 1.0, 0.0])
        b1 = np.cross(t, up); b1 /= (np.linalg.norm(b1) + 1e-9)
        b2 = np.cross(t, b1)
        for j in range(n_min):
            ph = 2.0 * math.pi * j / n_min
            nv = b1 * math.cos(ph) + b2 * math.sin(ph)
            pv = p + nv * radius
            verts.append(tuple(pv))
            norms.append(tuple(nv))
            uvs.append((u_range[0] + (u_range[1]-u_range[0])*(i/float(n_pts-1)), j/float(n_min)))
    for i in range(n_pts - 1):
        for j in range(n_min):
            jn = (j + 1) % n_min
            v00 = base_v + i*n_min + j
            v10 = base_v + (i+1)*n_min + j
            v11 = base_v + (i+1)*n_min + jn
            v01 = base_v + i*n_min + jn
            tris.extend([v00, v10, v11, v00, v11, v01])


def build_cage_chain_mesh():
    # BaseCage_Mid local coordinates (relative to hinge at (1.117, 19.483, -15.844)):
    #   Gate spans Z in [-1.23 .. 0.0], X in [-0.118 .. +0.118], Y in [-2.08 .. +2.08].
    #   Player views from -X side (hallway)!
    verts, norms, uvs, tris = [], [], [], []

    # Build 2 realistic closed loops wrapping snugly around the gate & latch frame post (Z=-1.26..+0.02)
    # with natural slight catenary droop across the front & back bars!
    def build_wrapped_strand(y_left, y_right, sag, x_pad=0.145, z_min=-1.28, z_max=0.02):
        # Closed rounded-rectangle path in (X, Y, Z) going around the gate bars
        pts = []
        # Front span (-X face, going z_min -> z_max)
        for k in range(18):
            t = k / 17.0
            z = z_min + (z_max - z_min) * t
            y = y_left + (y_right - y_left) * t - sag * math.sin(t * math.pi)
            pts.append(np.array([-x_pad, y, z]))
        # Wrap around hinge post (z = z_max)
        for k in range(1, 5):
            a = -math.pi * 0.5 + math.pi * (k / 5.0)
            pts.append(np.array([x_pad * math.sin(a), y_right, z_max + 0.045 * math.cos(a)]))
        # Back span (+X face, going z_max -> z_min)
        for k in range(18):
            t = k / 17.0
            z = z_max + (z_min - z_max) * t
            y = y_right + (y_left - y_right) * t - sag * 0.7 * math.sin(t * math.pi)
            pts.append(np.array([x_pad, y, z]))
        # Wrap around latch post (z = z_min)
        for k in range(1, 5):
            a = math.pi * 0.5 + math.pi * (k / 5.0)
            pts.append(np.array([x_pad * math.sin(a), y_left, z_min + 0.045 * math.cos(a)]))

        # Resample path at uniform link pitch (~0.105u so links with major_r=0.045, elong=1.55 -> len 0.14u overlap & interlock cleanly!)
        pts.append(pts[0])
        seg_lens = [float(np.linalg.norm(pts[i+1] - pts[i])) for i in range(len(pts)-1)]
        cum = np.cumsum([0.0] + seg_lens)
        total_len = cum[-1]
        n_links = max(12, int(round(total_len / 0.095)))
        if n_links % 2 == 1:
            n_links += 1  # even count so alternating 0/90 deg links close cleanly!
        for li in range(n_links):
            s = (li / float(n_links)) * total_len
            idx = int(np.searchsorted(cum, s, side="right")) - 1
            idx = min(max(idx, 0), len(pts) - 2)
            frac = (s - cum[idx]) / max(seg_lens[idx], 1e-6)
            p = pts[idx] * (1.0 - frac) + pts[idx + 1] * frac
            tang = pts[idx + 1] - pts[idx]
            tang /= (np.linalg.norm(tang) + 1e-9)
            # Alternate link plane normal between outward horizontal and vertical (interlocking!)
            if li % 2 == 0:
                nrm = np.array([0.0, 1.0, 0.0])
            else:
                nrm = np.cross(tang, np.array([0.0, 1.0, 0.0]))
                if np.linalg.norm(nrm) < 0.2:
                    nrm = np.array([1.0, 0.0, 0.0])
            append_oval_link(verts, norms, uvs, tris, p, tang, nrm,
                             major_r=0.042, minor_r=0.0135, elong=1.60, n_maj=14, n_min=8, u_range=(0.05, 0.45))

    # Two crossing draped steel chain strands around chest height of BaseCage_Mid
    build_wrapped_strand(y_left= 0.22, y_right= 0.04, sag=0.08, x_pad=0.142)
    build_wrapped_strand(y_left=-0.10, y_right= 0.16, sag=0.09, x_pad=0.155)

    # Heavy brass/steel Padlock hanging cleanly on the player-facing (-X) latch side at Z = -1.08, Y = -0.10
    pad_x = -0.195
    pad_y = -0.14
    pad_z = -1.06
    # Padlock main body (warm satin brass U=[0.55..0.95])
    append_box(verts, norms, uvs, tris, (pad_x, pad_y, pad_z), (0.068, 0.185, 0.155), u_range=(0.55, 0.95))
    # Padlock decorative collar rim
    append_box(verts, norms, uvs, tris, (pad_x, pad_y + 0.085, pad_z), (0.074, 0.025, 0.162), u_range=(0.05, 0.45))
    # Padlock curved steel U-shackle hooked through the chain strands above the body!
    shackle_pts = []
    for k in range(17):
        t = k / 16.0
        if t < 0.25:
            u = t / 0.25
            shackle_pts.append(np.array([pad_x, pad_y + 0.08 + u * 0.11, pad_z - 0.046]))
        elif t <= 0.75:
            a = math.pi * ((t - 0.25) / 0.50)
            shackle_pts.append(np.array([pad_x, pad_y + 0.19 + 0.052 * math.sin(a), pad_z - 0.046 * math.cos(a)]))
        else:
            u = (t - 0.75) / 0.25
            shackle_pts.append(np.array([pad_x, pad_y + 0.19 - u * 0.11, pad_z + 0.046]))
    append_curved_tube(verts, norms, uvs, tris, shackle_pts, radius=0.0155, n_min=10, u_range=(0.05, 0.45))

    return (np.array(verts, dtype="<f4"),
            np.array(norms, dtype="<f4"),
            np.array(uvs, dtype="<f4"),
            np.array(tris, dtype="<i4"))


def pack_cage_chain(out_path):
    v, n, uv, tri = build_cage_chain_mesh()
    tw, th, rgba = make_brushed_steel_tex(256)
    raw_tex = rgba.tobytes()
    parts = [
        b"MICHA001",
        struct.pack("<iii", tw, th, len(raw_tex)),
        raw_tex,
        struct.pack("<ii", len(v), len(tri)),
        v.tobytes(),
        n.tobytes(),
        uv.tobytes(),
        tri.tobytes(),
    ]
    raw = b"".join(parts)
    with gzip.open(out_path, "wb", compresslevel=6) as f:
        f.write(raw)
    print(f"[CageChain] Wrote {out_path}: verts={len(v)}, tris={len(tri)//3}, gz={os.path.getsize(out_path)/1024:.1f}KB")


def render_all_previews_in_blender():
    import bpy
    from mathutils import Vector

    os.makedirs(RENDER_DIR, exist_ok=True)
    # Unity -> Blender coordinate map (inverse of C3: unity(x,y,z) -> bl(-x, -z, y))
    def u2b(arr):
        out = np.empty_like(arr)
        out[:, 0] = -arr[:, 0]
        out[:, 1] = -arr[:, 2]
        out[:, 2] =  arr[:, 1]
        return out

    def clear_scene():
        bpy.ops.wm.read_factory_settings(use_empty=True)
        sc = bpy.context.scene
        sc.render.engine = 'BLENDER_WORKBENCH'
        sc.display.shading.light = 'STUDIO'
        sc.display.shading.color_type = 'TEXTURE'
        sc.display.shading.show_cavity = True
        sc.display.shading.show_object_outline = True
        sc.render.resolution_x = 800
        sc.render.resolution_y = 600
        sc.render.image_settings.file_format = 'PNG'
        # Soft neutral backdrop
        sc.world = bpy.data.worlds.new("W")
        sc.world.color = (0.16, 0.14, 0.22)

    def make_cam(loc, target, lens=42):
        cam_data = bpy.data.cameras.new("Cam")
        cam_data.lens = lens
        cam = bpy.data.objects.new("Cam", cam_data)
        bpy.context.collection.objects.link(cam)
        cam.location = Vector(loc)
        direction = Vector(target) - cam.location
        cam.rotation_euler = direction.to_track_quat('-Z', 'Y').to_euler()
        bpy.context.scene.camera = cam

    def make_tex_mat(name, rgba_u8, w, h, color=(1,1,1,1)):
        mat = bpy.data.materials.new(name)
        mat.use_nodes = True
        nt = mat.node_tree
        bsdf = nt.nodes.get("Principled BSDF")
        if rgba_u8 is not None:
            img = bpy.data.images.new(name + "_img", width=w, height=h, alpha=True)
            img.pixels.foreach_set((rgba_u8.astype(np.float32) / 255.0).ravel())
            tex = nt.nodes.new("ShaderNodeTexImage")
            tex.image = img
            nt.links.new(tex.outputs["Color"], bsdf.inputs["Base Color"])
        else:
            bsdf.inputs["Base Color"].default_value = color
        mat.diffuse_color = color
        return mat

    def create_mesh_obj(name, verts_u, uvs, sub_tris_list, mats, offset_b=(0,0,0)):
        vb = u2b(verts_u)
        me = bpy.data.meshes.new(name)
        all_faces = []
        face_mats = []
        for mi, tris in enumerate(sub_tris_list):
            for k in range(0, len(tris), 3):
                # flip winding back from Unity LH -> Blender RH
                all_faces.append((int(tris[k]), int(tris[k+2]), int(tris[k+1])))
                face_mats.append(mi)
        me.from_pydata([tuple(p) for p in vb], [], all_faces)
        for p, mi in zip(me.polygons, face_mats):
            p.material_index = mi
            p.use_smooth = True
        if uvs is not None and len(uvs) == len(verts_u):
            uvl = me.uv_layers.new(name="UVMap")
            for loop in me.loops:
                uvl.data[loop.index].uv = tuple(uvs[loop.vertex_index])
        for m in mats:
            me.materials.append(m)
        obj = bpy.data.objects.new(name, me)
        obj.location = Vector(offset_b)
        bpy.context.collection.objects.link(obj)
        return obj

    # ---- RENDER 1: 3D Interlocking Steel Chain + Padlock on BaseCage_Mid mock bars ----
    clear_scene()
    with gzip.open(os.path.join(BUILD_DIR, "miside-cage-chain.bin"), "rb") as f:
        assert f.read(8) == b"MICHA001"
        tw, th, tlen = struct.unpack("<iii", f.read(12))
        rgba = np.frombuffer(f.read(tlen), dtype=np.uint8).reshape(th, tw, 4)
        vc, ic = struct.unpack("<ii", f.read(8))
        v = np.frombuffer(f.read(vc*12), dtype="<f4").reshape(vc, 3)
        f.read(vc*12)
        uv = np.frombuffer(f.read(vc*8), dtype="<f4").reshape(vc, 2)
        tri = np.frombuffer(f.read(ic*4), dtype="<i4")
    mat_chain = make_tex_mat("ChainSteel", rgba, tw, th, (0.75, 0.78, 0.84, 1))
    create_mesh_obj("CageChain", v, uv, [tri], [mat_chain])
    # Mock iron cage gate bars (Z in [-1.23..0] -> Blender Y in [0..1.23], X=0, Z in [-1.0..+1.0])
    mat_bar = make_tex_mat("CageBars", None, 0, 0, (0.35, 0.36, 0.44, 1))
    for bz in np.linspace(0.0, 1.23, 8):
        bpy.ops.mesh.primitive_cylinder_add(radius=0.028, depth=2.0, location=(0.0, float(bz), 0.0))
        bpy.context.active_object.data.materials.append(mat_bar)
    for bh in (-0.6, 0.6):
        bpy.ops.mesh.primitive_cube_add(size=1.0, location=(0.0, 0.615, bh))
        o = bpy.context.active_object
        o.scale = (0.06, 1.26, 0.06)
        o.data.materials.append(mat_bar)
    make_cam((1.65, 0.65, 0.25), (0.0, 0.62, -0.02), lens=45)
    bpy.context.scene.render.filepath = os.path.join(RENDER_DIR, "chain_on_cage.png")
    bpy.ops.render.render(write_still=True)

    # ---- RENDER 2: Femboy Note Open (f30 flat) vs Close (f14 snapped shut) ----
    clear_scene()
    with gzip.open(os.path.join(BUILD_DIR, "miside-femboy-trap.bin"), "rb") as f:
        assert f.read(8) == b"MIFBT001"
        bc = struct.unpack("<4f", f.read(16))
        tw, th, tlen = struct.unpack("<iii", f.read(12))
        rgba = np.frombuffer(f.read(tlen), dtype=np.uint8).reshape(th, tw, 4)
        vc = struct.unpack("<i", f.read(4))[0]
        uv = np.frombuffer(f.read(vc*8), dtype="<f4").reshape(vc, 2)
        i0, i1 = struct.unpack("<ii", f.read(8))
        s0 = np.frombuffer(f.read(i0*4), dtype="<i4")
        s1 = np.frombuffer(f.read(i1*4), dtype="<i4")
        onf, _ = struct.unpack("<if", f.read(8))
        opos = np.frombuffer(f.read(onf*vc*12), dtype="<f4").reshape(onf, vc, 3)
        f.read(onf*vc*12)
        cnf, _ = struct.unpack("<if", f.read(8))
        cpos = np.frombuffer(f.read(cnf*vc*12), dtype="<f4").reshape(cnf, vc, 3)
    m_base = make_tex_mat("NoteBase", None, 0, 0, bc)
    m_page = make_tex_mat("NotePage", rgba, tw, th, (1, 1, 1, 1))
    create_mesh_obj("FemboyOpen", opos[-1], uv, [s0, s1], [m_base, m_page], offset_b=(-0.70, 0.0, 0.0))
    create_mesh_obj("FemboyClose", cpos[-1], uv, [s0, s1], [m_base, m_page], offset_b=(0.95, 0.0, 0.0))
    # Floor reference plane
    bpy.ops.mesh.primitive_plane_add(size=4.5, location=(0.1, 0.0, -0.005))
    bpy.context.active_object.data.materials.append(make_tex_mat("Floor", None, 0, 0, (0.48, 0.34, 0.30, 1)))
    make_cam((0.15, -2.55, 2.05), (0.10, 0.0, 0.18), lens=42)
    bpy.context.scene.render.filepath = os.path.join(RENDER_DIR, "femboy_open_close.png")
    bpy.ops.render.render(write_still=True)

    # ---- RENDER 3: Diluc Wine Bottle Vase ----
    clear_scene()
    with gzip.open(os.path.join(BUILD_DIR, "miside-wine-vase.bin"), "rb") as f:
        assert f.read(8) == b"MIWVS001"
        tw, th, tlen = struct.unpack("<iii", f.read(12))
        rgba = np.frombuffer(f.read(tlen), dtype=np.uint8).reshape(th, tw, 4)
        vc = struct.unpack("<i", f.read(4))[0]
        v = np.frombuffer(f.read(vc*12), dtype="<f4").reshape(vc, 3)
        f.read(vc*12)
        uv = np.frombuffer(f.read(vc*8), dtype="<f4").reshape(vc, 2)
        smc = struct.unpack("<i", f.read(4))[0]
        subs = []
        for _ in range(smc):
            ic = struct.unpack("<i", f.read(4))[0]
            subs.append(np.frombuffer(f.read(ic*4), dtype="<i4"))
    m_glass = make_tex_mat("WineGlass", None, 0, 0, (0.28, 0.045, 0.065, 1))
    m_cap   = make_tex_mat("WineCap",   None, 0, 0, (0.05, 0.05, 0.06, 1))
    m_lbl   = make_tex_mat("WineLabel", rgba, tw, th, (1, 1, 1, 1))
    create_mesh_obj("WineBottle", v, uv, subs, [m_glass, m_cap, m_lbl])
    make_cam((0.0, -1.35, 0.50), (0.0, 0.0, 0.44), lens=48)
    bpy.context.scene.render.filepath = os.path.join(RENDER_DIR, "wine_bottle.png")
    bpy.ops.render.render(write_still=True)

    # ---- RENDER 4: Wooden Stick Wedge under actual miside-door.bin lever handle ----
    clear_scene()
    with open(os.path.join(BUILD_DIR, "miside-door.bin"), "rb") as f:
        f.read(8); vc, ic = struct.unpack("<ii", f.read(8))
        dv = np.frombuffer(f.read(vc*12), dtype="<f4").reshape(vc, 3).copy()
        f.read(vc*12); duv = np.frombuffer(f.read(vc*8), dtype="<f4").reshape(vc, 2)
        di = np.frombuffer(f.read(ic*4), dtype="<i4")
    # Scale normalized door to true Granny interior door world dimensions: width=3.36u, height=5.25u, thick=0.29u
    dv[:, 0] *= 3.36; dv[:, 1] *= 5.25; dv[:, 2] *= 0.29
    m_door = make_tex_mat("DoorWood", None, 0, 0, (0.78, 0.56, 0.42, 1))
    create_mesh_obj("MiSideDoor", dv, duv, [di], [m_door])
    # Exact stick placement from MiSideDoorBarricade.cs math!
    top_u = np.array([3.36 * 0.82, 5.25 * 0.460, 0.29 * 1.16 + 0.035])
    run_dist = min(1.42, max(0.85, top_u[1] * 0.56))
    bot_u = np.array([top_u[0], 0.055, top_u[2] + run_dist])
    top_b = Vector((-top_u[0], -top_u[2], top_u[1]))
    bot_b = Vector((-bot_u[0], -bot_u[2], bot_u[1]))
    mid_b = 0.5 * (top_b + bot_b)
    dir_b = top_b - bot_b
    bpy.ops.mesh.primitive_cylinder_add(vertices=12, radius=0.055, depth=dir_b.length, location=mid_b)
    stick = bpy.context.active_object
    stick.rotation_euler = dir_b.to_track_quat('Z', 'Y').to_euler()
    stick.data.materials.append(make_tex_mat("StickWood", None, 0, 0, (0.62, 0.42, 0.22, 1)))
    bpy.ops.mesh.primitive_plane_add(size=7.0, location=(-1.68, -1.0, -0.005))
    bpy.context.active_object.data.materials.append(make_tex_mat("Floor2", None, 0, 0, (0.48, 0.34, 0.30, 1)))
    make_cam((-5.4, -3.2, 2.3), (-2.3, -0.5, 1.5), lens=38)
    bpy.context.scene.render.filepath = os.path.join(RENDER_DIR, "stick_on_door.png")
    bpy.ops.render.render(write_still=True)
    print(f"[Renders] Saved 4 verification renders to {RENDER_DIR}")


if __name__ == "__main__":
    if "--render" in sys.argv:
        render_all_previews_in_blender()
    else:
        import subprocess
        pack_cage_chain(os.path.join(BUILD_DIR, "miside-cage-chain.bin"))
        build_boom_sound(os.path.join(BUILD_DIR, "miside-boom-sound.bin"))
        subprocess.run([BLENDER_EXE, "--factory-startup", "-b", "--python", os.path.abspath(__file__), "--", "--render"], check=True)
