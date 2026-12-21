"""Export self-contained MiSide payloads:
  1. build/miside-femboy-trap.bin (gzip, MIFBT001):
     - Animated open (f1..f31) & close (f1..f15) baked vertex meshes from:
         F:/animation/Granny/New animation/femboy note open.blend
         F:/animation/Granny/New animation/femboy note close.blend
     - Includes crisp Femboy note.jpg texture + Base color, normalized flat on Y=0 (~1.65u wide open).
  2. build/miside-wine-vase.bin (gzip, MIWVS001):
     - Wine bottle mesh from F:/blender file 3.6/obj/3D Wine Bottle Model/wine.blend
     - 3 submeshes (Glass, Cap, Label) + diluc.png label texture, Y-up, bottom at Y=0, height=0.86u.
  3. build/miside-eat-sound.bin (MIEAT001):
     - Minecraft eat.wav (C:/Users/hauxn/Music/effect/minecraft/eat.wav) -> 16-bit mono PCM @ 48kHz.
"""
import sys, os, struct, gzip, pickle
import numpy as np

BLENDER_EXE = r"F:\blender 5.1\blender.exe"
OPEN_BLEND  = r"F:\animation\Granny\New animation\femboy note open.blend"
CLOSE_BLEND = r"F:\animation\Granny\New animation\femboy note close.blend"
WINE_BLEND  = r"F:\blender file 3.6\obj\3D Wine Bottle Model\wine.blend"
EAT_WAV     = r"C:\Users\hauxn\Music\effect\minecraft\eat.wav"
BUILD_DIR   = r"F:\Granny\ModFixes\MiSide\build"


def pack_eat_wav(out_path):
    with open(EAT_WAV, "rb") as f:
        raw = f.read()
    pos = 12
    fmt = ch = sr = bps = 0
    pcm_bytes = None
    while pos + 8 <= len(raw):
        cid = raw[pos:pos+4]
        csz = struct.unpack_from("<I", raw, pos+4)[0]
        cdata = raw[pos+8:pos+8+csz]
        if cid == b"fmt ":
            fmt, ch, sr, _, _, bps = struct.unpack_from("<HHIIHH", cdata, 0)
        elif cid == b"data":
            pcm_bytes = cdata
        pos += 8 + csz + (csz & 1)
    assert pcm_bytes is not None and sr > 0
    if fmt == 3 and bps == 32:
        arr = np.frombuffer(pcm_bytes, dtype="<f4")
    elif fmt == 1 and bps == 16:
        arr = np.frombuffer(pcm_bytes, dtype="<i2").astype(np.float32) / 32768.0
    else:
        raise RuntimeError(f"Unsupported WAV fmt={fmt} bps={bps}")
    if ch > 1:
        arr = arr.reshape(-1, ch).mean(axis=1)
    arr = np.clip(arr, -1.0, 1.0)
    i16 = (arr * 32767.0).astype("<i2")
    os.makedirs(os.path.dirname(out_path), exist_ok=True)
    with open(out_path, "wb") as f:
        f.write(b"MIEAT001")
        f.write(struct.pack("<ii", int(sr), len(i16)))
        f.write(i16.tobytes())
    print(f"[EatWav] Wrote {out_path}: sr={sr}, samples={len(i16)} ({len(i16)/sr:.3f}s)")


def run_blender_extract(mode, out_pkl):
    import bpy
    from mathutils import Matrix, Vector

    # Blender Z-up right-handed -> Unity Y-up left-handed: (x, y, z)_bl -> (-x, z, -y)_u
    C3 = Matrix(((-1, 0, 0), (0, 0, 1), (0, -1, 0)))

    def load_image_rgba(img, max_dim=1024):
        if img is None:
            return (2, 2, bytes([255] * 16))
        if img.size[0] == 0:
            fp = bpy.path.abspath(img.filepath)
            if os.path.exists(fp):
                img.reload()
        w, h = img.size[0], img.size[1]
        if w == 0 or h == 0:
            return (2, 2, bytes([255] * 16))
        if max(w, h) > max_dim:
            scale = max_dim / float(max(w, h))
            nw, nh = max(1, int(round(w * scale))), max(1, int(round(h * scale)))
            img.scale(nw, nh)
            w, h = img.size[0], img.size[1]
        px = np.empty(w * h * 4, dtype=np.float32)
        img.pixels.foreach_get(px)
        arr = (np.clip(px, 0.0, 1.0) * 255.0 + 0.5).astype(np.uint8).reshape(h, w, 4)
        return (int(w), int(h), arr.tobytes())

    if mode in ("femboy_open", "femboy_close"):
        sc = bpy.context.scene
        dg = bpy.context.evaluated_depsgraph_get()
        obj = bpy.data.objects["Book"]
        start, end = sc.frame_start, sc.frame_end
        fps = float(sc.render.fps / sc.render.fps_base)

        # Build canonical split-vertex topology at frame_end (for open) or frame_start (for close)
        # Wait: to share ONE identical mesh topology between open & close, extract canonical topology from frame_start
        # using exact (poly_idx, corner_idx) ordering -> identical vertex count and UVs in BOTH files!
        sc.frame_set(start)
        bpy.context.view_layer.update()
        oe0 = obj.evaluated_get(dg)
        me0 = oe0.to_mesh()
        me0.calc_loop_triangles()
        uvl0 = me0.uv_layers.active
        # One unique vertex per (vert_idx, mat_idx, round(uv)) so shared verts stay welded per UV island while
        # maintaining exact determinism between open.blend and close.blend!
        vmap = {}
        canon_vidx = []
        uvs = []
        sub_tris = [[], []]  # 0 = Base, 1 = Material (Femboy note.jpg)
        for tri in me0.loop_triangles:
            mi = 1 if tri.material_index == 1 else 0
            for c in (0, 2, 1):
                li = tri.loops[c]
                vi = tri.vertices[c]
                uv = uvl0.data[li].uv if uvl0 else (0.0, 0.0)
                key = (vi, mi, round(uv[0], 4), round(uv[1], 4))
                k = vmap.get(key)
                if k is None:
                    k = len(canon_vidx)
                    vmap[key] = k
                    canon_vidx.append(vi)
                    uvs.append((float(uv[0]), float(uv[1])))
                sub_tris[mi].append(k)
        oe0.to_mesh_clear()

        nf = end - start + 1
        vc = len(canon_vidx)
        frames_pos = np.zeros((nf, vc, 3), dtype="<f4")
        frames_nor = np.zeros((nf, vc, 3), dtype="<f4")
        for fi, f in enumerate(range(start, end + 1)):
            sc.frame_set(f)
            bpy.context.view_layer.update()
            oe = obj.evaluated_get(dg)
            me = oe.to_mesh()
            mw = obj.matrix_world
            nmat = mw.to_3x3().inverted_safe().transposed()
            for k, vi in enumerate(canon_vidx):
                co = C3 @ (mw @ me.vertices[vi].co)
                no = (C3 @ (nmat @ me.vertices[vi].normal)).normalized()
                frames_pos[fi, k] = (co.x, co.y, co.z)
                frames_nor[fi, k] = (no.x, no.y, no.z)
            oe.to_mesh_clear()

        # Extract Base diffuse color and Femboy note.jpg texture
        base_col = (0.12, 0.12, 0.14, 1.0)
        note_tex = None
        for m in obj.data.materials:
            if m and m.name == "Base" and m.use_nodes:
                for nd in m.node_tree.nodes:
                    if nd.type in ("BSDF_PRINCIPLED", "BSDF_DIFFUSE"):
                        inp = nd.inputs.get("Base Color") or nd.inputs.get("Color")
                        if inp is not None:
                            base_col = tuple(float(x) for x in inp.default_value)
            elif m and m.name == "Material" and m.use_nodes:
                for nd in m.node_tree.nodes:
                    if nd.type == "TEX_IMAGE" and nd.image:
                        note_tex = load_image_rgba(nd.image, max_dim=1024)

        data = {
            "fps": fps,
            "uv": np.array(uvs, dtype="<f4"),
            "sub0": np.array(sub_tris[0], dtype="<i4"),
            "sub1": np.array(sub_tris[1], dtype="<i4"),
            "pos": frames_pos,
            "nor": frames_nor,
            "base_col": base_col,
            "tex": note_tex,
        }
        with open(out_pkl, "wb") as f:
            pickle.dump(data, f)
        print(f"[{mode}] verts={vc}, frames={nf}@{fps:.1f}fps, tris=({len(sub_tris[0])//3},{len(sub_tris[1])//3}), tex={note_tex[:2] if note_tex else None}", flush=True)

    elif mode == "wine_vase":
        obj = bpy.data.objects["wine bottle"]
        dg = bpy.context.evaluated_depsgraph_get()
        oe = obj.evaluated_get(dg)
        me = oe.to_mesh()
        me.calc_loop_triangles()
        uvl = me.uv_layers.active
        cn = me.corner_normals if hasattr(me, "corner_normals") else None
        mw = obj.matrix_world
        nmat = mw.to_3x3().inverted_safe().transposed()

        # Collect vertices in Unity coords
        vmap = {}
        pos, nor, uv = [], [], []
        sub_tris = [[], [], []]  # 0=Glass, 1=Cap, 2=Label
        for tri in me.loop_triangles:
            mi = min(max(tri.material_index, 0), 2)
            for c in (0, 2, 1):
                li = tri.loops[c]
                vi = tri.vertices[c]
                n = cn[li].vector if cn is not None else me.loops[li].normal
                t = uvl.data[li].uv if uvl else (0.0, 0.0)
                key = (vi, mi, round(n[0], 4), round(n[1], 4), round(n[2], 4), round(t[0], 5), round(t[1], 5))
                k = vmap.get(key)
                if k is None:
                    k = len(pos)
                    vmap[key] = k
                    co = C3 @ (mw @ me.vertices[vi].co)
                    nn = (C3 @ (nmat @ Vector(n))).normalized()
                    pos.append((co.x, co.y, co.z))
                    nor.append((nn.x, nn.y, nn.z))
                    uv.append((float(t[0]), float(t[1])))
                sub_tris[mi].append(k)
        oe.to_mesh_clear()

        pos_arr = np.array(pos, dtype=np.float64)
        # Normalize: center X/Z = 0, bottom Y = 0, total height = 0.90u (matches Vas height ~0.86u nicely!)
        cx = 0.5 * (pos_arr[:, 0].min() + pos_arr[:, 0].max())
        cz = 0.5 * (pos_arr[:, 2].min() + pos_arr[:, 2].max())
        ymin = pos_arr[:, 1].min()
        h = pos_arr[:, 1].max() - ymin
        target_h = 0.92
        scl = target_h / max(h, 1e-5)
        pos_arr[:, 0] = (pos_arr[:, 0] - cx) * scl
        pos_arr[:, 1] = (pos_arr[:, 1] - ymin) * scl
        pos_arr[:, 2] = (pos_arr[:, 2] - cz) * scl

        # Extract diluc.png label texture
        label_tex = None
        for m in obj.data.materials:
            if m and m.name == "Label" and m.use_nodes:
                for nd in m.node_tree.nodes:
                    if nd.type == "TEX_IMAGE" and nd.image:
                        label_tex = load_image_rgba(nd.image, max_dim=512)

        out_path = os.path.join(BUILD_DIR, "miside-wine-vase.bin")
        parts = [b"MIWVS001"]
        w, hh, raw_rgba = label_tex if label_tex else (2, 2, bytes([255] * 16))
        parts.append(struct.pack("<iii", w, hh, len(raw_rgba)))
        parts.append(raw_rgba)
        vc = len(pos_arr)
        parts.append(struct.pack("<i", vc))
        parts.append(pos_arr.astype("<f4").tobytes())
        parts.append(np.array(nor, dtype="<f4").tobytes())
        parts.append(np.array(uv, dtype="<f4").tobytes())
        parts.append(struct.pack("<i", 3))
        for st in sub_tris:
            arr_t = np.array(st, dtype="<i4")
            parts.append(struct.pack("<i", len(arr_t)))
            parts.append(arr_t.tobytes())
        raw = b"".join(parts)
        with gzip.open(out_path, "wb", compresslevel=6) as f:
            f.write(raw)
        print(f"[wine_vase] Wrote {out_path}: verts={vc}, tris={[len(s)//3 for s in sub_tris]}, tex={w}x{hh}, bbox=[{pos_arr.min(0).round(3)}..{pos_arr.max(0).round(3)}]", flush=True)


def pack_femboy_trap(open_pkl, close_pkl, out_path):
    with open(open_pkl, "rb") as f:
        d_open = pickle.load(f)
    with open(close_pkl, "rb") as f:
        d_close = pickle.load(f)

    assert d_open["pos"].shape[1] == d_close["pos"].shape[1], "Open/Close vertex count mismatch!"
    # Normalize BOTH clips with ONE shared scale & floor offset based on open's final flat frame (f31)!
    flat = d_open["pos"][-1].astype(np.float64)
    cx = 0.5 * (flat[:, 0].min() + flat[:, 0].max())
    cz = 0.5 * (flat[:, 2].min() + flat[:, 2].max())
    ymin = float(min(d_open["pos"][:, :, 1].min(), d_close["pos"][:, :, 1].min()))
    span_x = float(flat[:, 0].max() - flat[:, 0].min())
    target_width = 1.68  # crisp open note width matching Granny BearTrap floor footprint!
    scl = target_width / max(span_x, 1e-5)

    def norm_pos(p):
        out = p.astype(np.float64).copy()
        out[:, :, 0] = (out[:, :, 0] - cx) * scl
        out[:, :, 1] = (out[:, :, 1] - ymin) * scl
        out[:, :, 2] = (out[:, :, 2] - cz) * scl
        return out.astype("<f4")

    open_pos = norm_pos(d_open["pos"])
    close_pos = norm_pos(d_close["pos"])
    w, h, rgba = d_open["tex"] if d_open["tex"] else (2, 2, bytes([255] * 16))
    bc = d_open["base_col"]

    parts = [b"MIFBT001"]
    parts.append(struct.pack("<4f", bc[0], bc[1], bc[2], bc[3]))
    parts.append(struct.pack("<iii", w, h, len(rgba)))
    parts.append(rgba)
    vc = open_pos.shape[1]
    parts.append(struct.pack("<i", vc))
    parts.append(d_open["uv"].astype("<f4").tobytes())
    parts.append(struct.pack("<ii", len(d_open["sub0"]), len(d_open["sub1"])))
    parts.append(d_open["sub0"].astype("<i4").tobytes())
    parts.append(d_open["sub1"].astype("<i4").tobytes())
    # Open clip frames
    parts.append(struct.pack("<if", open_pos.shape[0], float(d_open["fps"])))
    parts.append(open_pos.tobytes())
    parts.append(d_open["nor"].astype("<f4").tobytes())
    # Close clip frames
    parts.append(struct.pack("<if", close_pos.shape[0], float(d_close["fps"])))
    parts.append(close_pos.tobytes())
    parts.append(d_close["nor"].astype("<f4").tobytes())

    raw = b"".join(parts)
    with gzip.open(out_path, "wb", compresslevel=6) as f:
        f.write(raw)
    print(f"[FemboyTrap] Wrote {out_path}: {len(raw)/1e3:.1f}KB raw, {os.path.getsize(out_path)/1e3:.1f}KB gz | "
          f"verts={vc}, open={open_pos.shape[0]}f, close={close_pos.shape[0]}f, "
          f"flatBBox=[{open_pos[-1].min(0).round(3)}..{open_pos[-1].max(0).round(3)}], "
          f"closedBBox=[{close_pos[-1].min(0).round(3)}..{close_pos[-1].max(0).round(3)}]")


if __name__ == "__main__":
    if "--" in sys.argv:
        argv = sys.argv[sys.argv.index("--") + 1:]
        run_blender_extract(argv[0], argv[1] if len(argv) > 1 else "")
    else:
        import subprocess
        tmp = os.path.join(BUILD_DIR, "femboy_tmp")
        os.makedirs(tmp, exist_ok=True)
        script = os.path.abspath(__file__)
        open_pkl = os.path.join(tmp, "open.pkl")
        close_pkl = os.path.join(tmp, "close.pkl")
        subprocess.run([BLENDER_EXE, "--factory-startup", "-b", OPEN_BLEND, "--python", script, "--", "femboy_open", open_pkl], check=True)
        subprocess.run([BLENDER_EXE, "--factory-startup", "-b", CLOSE_BLEND, "--python", script, "--", "femboy_close", close_pkl], check=True)
        subprocess.run([BLENDER_EXE, "--factory-startup", "-b", WINE_BLEND, "--python", script, "--", "wine_vase"], check=True)
        pack_femboy_trap(open_pkl, close_pkl, os.path.join(BUILD_DIR, "miside-femboy-trap.bin"))
        pack_eat_wav(os.path.join(BUILD_DIR, "miside-eat-sound.bin"))
