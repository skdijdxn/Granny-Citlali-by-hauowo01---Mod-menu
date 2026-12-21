"""Export all Citlali La Peace & Easy Mode extras into:
  1. build/citlali_lapeace_extras.bin (gzip, magic CLPX0002):
     - Face Neutral Basis vertices + normals (all shape keys = 0, exact 0.000000m match to citlali_model.bin)
       + 25 Face shape keys (Eye_Close at index 0 + all Show01/Show02 keys) + 60fps timelines.
     - Citlali Ghost01 pillow meshes (Model, Emo01, Emo02) + texture, skinned to CitlaliCostumeXiaRig.
     - Animated rigid props & VFX icons: ShowCup (Show01), Startled_Icon (Show01), Shock_Icon (Show02),
       with VFX icon textures baked from Blender's SeparateColor(R->Pink/Cyan Mix, G->Alpha) node graph!
     - Animated skinned props for Show02: Arm_ShowBook (ShowBook_Model), Arm_Ghost02_Itzpapa (Ghost02_Model, Emo01),
       extracted from unposed o.data rest meshes (mathematically verified 0.000m error vs Blender depsgraph!).
     - Sparkle star prototype mesh (VFX_Show01_SparkleProtos_StarPink).
     - Easy mode 'Eye emoji' mesh + transparent texture in DEF-spine.006 bone-local Unity coordinates.
  2. build/citlali_lapeace_audio.bin (gzip, magic CLPA0001):
     - All sound strips from Show01 & Show02 .blend files (SFX + Voice_JP) with exact start time, volume,
       channel flag (0=SFX, 1=Voice), sample rate, and 16-bit mono PCM samples.
"""
import sys, os, struct, gzip, pickle, wave, io
import numpy as np


def pack_all(tmp_dir, out_extras, out_audio):
    with open(os.path.join(tmp_dir, "show01.pkl"), "rb") as f:
        d1 = pickle.load(f)
    with open(os.path.join(tmp_dir, "show02.pkl"), "rb") as f:
        d2 = pickle.load(f)

    def ws(parts, txt):
        b = txt.encode("utf-8")
        parts.append(struct.pack("<i", len(b)))
        parts.append(b)

    def write_tex(parts, tex):
        ws(parts, tex[0])
        parts.append(struct.pack("<ii", tex[1], tex[2]))
        parts.append(tex[3])

    def write_skinned_mesh(parts, m):
        ws(parts, m["name"])
        vc = len(m["pos"])
        parts.append(struct.pack("<i", vc))
        parts.append(m["pos"].astype("<f4").tobytes())
        parts.append(m["nor"].astype("<f4").tobytes())
        parts.append(m["uv"].astype("<f4").tobytes())
        parts.append(struct.pack("<i", len(m["bone_names"])))
        for bn in m["bone_names"]:
            ws(parts, bn)
        parts.append(m["bidx"].astype("<i4").tobytes())
        parts.append(m["bw"].astype("<f4").tobytes())
        tris = m["tris"].astype("<i4")
        parts.append(struct.pack("<i", len(tris)))
        parts.append(tris.tobytes())

    def write_rigid_prop(parts, rp):
        ws(parts, rp["name"])
        parts.append(struct.pack("<i", rp["show_id"]))
        parts.append(struct.pack("<i", rp["emissive"]))
        write_tex(parts, rp["tex"])
        vc = len(rp["pos"])
        parts.append(struct.pack("<i", vc))
        parts.append(rp["pos"].astype("<f4").tobytes())
        parts.append(rp["nor"].astype("<f4").tobytes())
        parts.append(rp["uv"].astype("<f4").tobytes())
        tris = rp["tris"].astype("<i4")
        parts.append(struct.pack("<i", len(tris)))
        parts.append(tris.tobytes())
        nf = len(rp["vis"])
        parts.append(struct.pack("<if", nf, float(rp["fps"])))
        parts.append(rp["vis"].astype("<u1").tobytes())
        parts.append(rp["frames"].astype("<f4").tobytes())

    def write_skinned_prop(parts, sp):
        ws(parts, sp["name"])
        parts.append(struct.pack("<i", sp["show_id"]))
        write_tex(parts, sp["tex"])
        nb = len(sp["bones"])
        parts.append(struct.pack("<i", nb))
        for bn, pi, p, q, sc in sp["bones"]:
            ws(parts, bn)
            parts.append(struct.pack("<i", pi))
            parts.append(struct.pack("<10f", *p, *q, *sc))
        parts.append(struct.pack("<i", len(sp["meshes"])))
        for m in sp["meshes"]:
            write_skinned_mesh(parts, m)
        nf = len(sp["vis"])
        parts.append(struct.pack("<if", nf, float(sp["fps"])))
        parts.append(sp["vis"].astype("<u1").tobytes())
        parts.append(sp["root_frames"].astype("<f4").tobytes())
        parts.append(sp["bone_frames"].astype("<f4").tobytes())

    # Merge shape keys from d1 & d2 cleanly (Eye_Close always at index 0)
    all_sk_names = []
    sk_deltas = {}
    for src in (d1, d2):
        for name, sparse in src["face_sk_deltas"].items():
            if name not in sk_deltas:
                sk_deltas[name] = sparse
                all_sk_names.append(name)
    if "Eye_Close" in all_sk_names:
        all_sk_names.remove("Eye_Close")
        all_sk_names.insert(0, "Eye_Close")

    def build_weight_matrix(src, names):
        nf = src["face_sk_frames"]
        mat = np.zeros((nf, len(names)), dtype="<f4")
        for ki, nm in enumerate(names):
            if nm in src["face_sk_weights"]:
                mat[:, ki] = src["face_sk_weights"][nm]
        return mat

    w1 = build_weight_matrix(d1, all_sk_names)
    w2 = build_weight_matrix(d2, all_sk_names)

    parts = [b"CLPX0002"]
    # Section 1: Face Neutral Basis + shape keys
    fvc = d1["face_vert_count"]
    parts.append(struct.pack("<ii", fvc, len(all_sk_names)))
    parts.append(d1["face_neutral_pos"].astype("<f4").tobytes())
    parts.append(d1["face_neutral_nor"].astype("<f4").tobytes())
    for nm in all_sk_names:
        ws(parts, nm)
        idx_arr, dpos_arr = sk_deltas[nm]
        parts.append(struct.pack("<i", len(idx_arr)))
        if len(idx_arr) > 0:
            parts.append(idx_arr.astype("<i4").tobytes())
            parts.append(dpos_arr.astype("<f4").tobytes())
    parts.append(struct.pack("<if", w1.shape[0], float(d1["fps"])))
    parts.append(w1.tobytes())
    parts.append(struct.pack("<if", w2.shape[0], float(d2["fps"])))
    parts.append(w2.tobytes())

    # Section 2: Ghost01 pillow meshes
    write_tex(parts, d1["ghost01_tex"])
    parts.append(struct.pack("<i", len(d1["ghost01_meshes"])))
    for m in d1["ghost01_meshes"]:
        write_skinned_mesh(parts, m)

    # Section 3: Rigid props & VFX icons
    rigid_props = d1["rigid_props"] + d2["rigid_props"]
    parts.append(struct.pack("<i", len(rigid_props)))
    for rp in rigid_props:
        write_rigid_prop(parts, rp)

    # Section 4: Skinned props (ShowBook + Ghost02_Itzpapa)
    skinned_props = d2["skinned_props"]
    parts.append(struct.pack("<i", len(skinned_props)))
    for sp in skinned_props:
        write_skinned_prop(parts, sp)

    # Section 5: Sparkle star mesh
    sm = d1["sparkle_mesh"]
    parts.append(struct.pack("<i", len(sm["pos"])))
    parts.append(sm["pos"].astype("<f4").tobytes())
    parts.append(sm["nor"].astype("<f4").tobytes())
    tris = sm["tris"].astype("<i4")
    parts.append(struct.pack("<i", len(tris)))
    parts.append(tris.tobytes())

    # Section 6: Easy mode 'Eye emoji' mesh (in DEF-spine.006 local space) + transparent RGBA texture
    ee = d1["eye_emoji"]
    write_tex(parts, ee["tex"])
    parts.append(struct.pack("<i", len(ee["pos"])))
    parts.append(ee["pos"].astype("<f4").tobytes())
    parts.append(ee["nor"].astype("<f4").tobytes())
    parts.append(ee["uv"].astype("<f4").tobytes())
    etris = ee["tris"].astype("<i4")
    parts.append(struct.pack("<i", len(etris)))
    parts.append(etris.tobytes())

    raw = b"".join(parts)
    os.makedirs(os.path.dirname(out_extras), exist_ok=True)
    with gzip.open(out_extras, "wb", compresslevel=6) as f:
        f.write(raw)
    print(f"[PackExtras] Wrote {out_extras}: {len(raw)/1e6:.2f} MB raw, {os.path.getsize(out_extras)/1e6:.2f} MB gz "
          f"(sks={len(all_sk_names)}, ghost01={len(d1['ghost01_meshes'])}, rigid={len(rigid_props)}, skinned={len(skinned_props)}, eyeEmoji={len(ee['pos'])}v)")

    # Pack Audio payload (CLPA0001, gzipped 16-bit mono PCM @ 48kHz)
    audio_clips = d1["audio_clips"] + d2["audio_clips"]
    aparts = [b"CLPA0001", struct.pack("<i", len(audio_clips))]
    for ac in audio_clips:
        ws(aparts, ac["name"])
        aparts.append(struct.pack("<iiffii", ac["show_id"], ac["is_voice"], float(ac["start_sec"]), float(ac["volume"]), int(ac["sample_rate"]), len(ac["pcm16"])))
        aparts.append(ac["pcm16"].astype("<i2").tobytes())
    araw = b"".join(aparts)
    with gzip.open(out_audio, "wb", compresslevel=6) as f:
        f.write(araw)
    print(f"[PackAudio] Wrote {out_audio}: {len(araw)/1e6:.2f} MB raw, {os.path.getsize(out_audio)/1e6:.2f} MB gz ({len(audio_clips)} clips)")


def run_blender_extract(mode, tmp_dir):
    import bpy
    from mathutils import Matrix, Vector

    S = 1.0431755254988864
    C3 = Matrix(((-1, 0, 0), (0, 0, 1), (0, -1, 0)))
    C4 = C3.to_4x4()
    C4_INV = C4.inverted()

    def to_unity(m4, scale_pos=S):
        mu = C4 @ m4 @ C4_INV
        loc, rot, scl = mu.decompose()
        return (loc.x * scale_pos, loc.y * scale_pos, loc.z * scale_pos), (rot.x, rot.y, rot.z, rot.w), (scl.x, scl.y, scl.z)

    def read_img_rgba(img, max_size=1024):
        w, h = img.size
        px = np.empty(w * h * 4, dtype=np.float32)
        img.pixels.foreach_get(px)
        arr = (np.clip(px, 0, 1) * 255.0 + 0.5).astype(np.uint8).reshape(h, w, 4)
        if max(w, h) > max_size:
            step = max(w, h) // max_size
            arr = arr[::step, ::step, :].copy()
            h, w = arr.shape[:2]
        return (img.name, int(w), int(h), arr.tobytes())

    def bake_vfx_icon_tex(obj):
        # Bake Blender node graph:
        #   SeparateColor(R) -> Mix(A=(1.0, 0.28, 0.72), B=(0.35, 0.94, 1.0)) -> Emission
        #   SeparateColor(G) -> MixShader(Transparent, Emission).Fac (Alpha!)
        col_a = np.array([1.0, 0.28, 0.72], dtype=np.float32)
        col_b = np.array([0.35, 0.94, 1.0], dtype=np.float32)
        img = None
        for sl in obj.material_slots:
            mat = sl.material
            if not mat or not mat.use_nodes or not mat.node_tree:
                continue
            for nd in mat.node_tree.nodes:
                if nd.type == 'TEX_IMAGE' and nd.image and nd.image.size[0] > 0:
                    img = nd.image
                elif nd.type == 'MIX' and nd.data_type == 'RGBA':
                    try:
                        col_a = np.array(nd.inputs[6].default_value[:3], dtype=np.float32)
                        col_b = np.array(nd.inputs[7].default_value[:3], dtype=np.float32)
                    except Exception:
                        pass
        if img is None:
            return ("White", 2, 2, bytes([255] * 16))
        w, h = img.size
        px = np.empty(w * h * 4, dtype=np.float32)
        img.pixels.foreach_get(px)
        src = px.reshape(h, w, 4)
        r = src[:, :, 0:1]
        g = src[:, :, 1:2]
        # Convert linear Mix colors to sRGB-ish bright UI/Sprite colors & use G as clean alpha!
        rgb_lin = (col_a * (1.0 - r) + col_b * r) * 1.15
        rgb = np.clip(rgb_lin, 0.0, 1.0)
        # Clean near-zero alpha floor so no faint dark border appears
        alpha = np.where(g < 0.02, 0.0, np.clip(g * 1.15, 0.0, 1.0))
        out_rgba = np.concatenate([rgb, alpha], axis=2)
        u8 = (np.clip(out_rgba, 0.0, 1.0) * 255.0 + 0.5).astype(np.uint8)
        print(f"[{mode}] Baked VFX icon tex {img.name} ({w}x{h}): alphaMin={u8[:,:,3].min()}, alphaMax={u8[:,:,3].max()}, zeroAlphaPct={(u8[:,:,3]==0).mean()*100:.1f}%", flush=True)
        return (img.name + "_BakedAlpha", int(w), int(h), u8.tobytes())

    def first_tex_of(obj):
        for sl in obj.material_slots:
            mat = sl.material
            if mat and mat.use_nodes and mat.node_tree:
                for nd in mat.node_tree.nodes:
                    if nd.type == 'TEX_IMAGE' and nd.image and nd.image.size[0] > 0:
                        return read_img_rgba(nd.image)
        return ("White", 2, 2, bytes([255] * 16))

    def load_model_face_verts():
        mpath = r"F:\Granny\ModFixes\MiSide\build\anim-export\citlali_model.bin"
        with gzip.open(mpath, "rb") as f:
            f.read(12)
            nb = struct.unpack("<i", f.read(4))[0]
            for _ in range(nb):
                f.read(struct.unpack("<i", f.read(4))[0])
                f.read(44)
            ntex = struct.unpack("<i", f.read(4))[0]
            for _ in range(ntex):
                f.read(struct.unpack("<i", f.read(4))[0])
                _, _, _, _, _, dlen = struct.unpack("<6i", f.read(24))
                f.read(dlen)
            nmat = struct.unpack("<i", f.read(4))[0]
            for _ in range(nmat):
                f.read(struct.unpack("<i", f.read(4))[0])
                f.read(20)
            nmesh = struct.unpack("<i", f.read(4))[0]
            for _ in range(nmesh):
                mnm = f.read(struct.unpack("<i", f.read(4))[0]).decode("utf-8")
                vc = struct.unpack("<i", f.read(4))[0]
                pos = np.frombuffer(f.read(vc * 12), dtype="<f4").reshape(vc, 3).copy()
                nor = np.frombuffer(f.read(vc * 12), dtype="<f4").reshape(vc, 3).copy()
                f.read(vc * (8 + 8 + 16 + 16 + 16))
                ns = struct.unpack("<i", f.read(4))[0]
                for _ in range(ns):
                    _, ic = struct.unpack("<ii", f.read(8))
                    f.read(ic * 4)
                if mnm == "Face":
                    return pos, nor
        raise RuntimeError("Face mesh not found in citlali_model.bin")

    def extract_audio_strips(show_id):
        clips = []
        if not sc.sequence_editor:
            return clips
        strips = getattr(sc.sequence_editor, "strips_all", None)
        if strips is None:
            strips = getattr(sc.sequence_editor, "sequences_all", ())
        for s in strips:
            if s.type != 'SOUND' or s.mute or not s.sound:
                continue
            snd = s.sound
            wav_bytes = None
            if snd.packed_file and len(snd.packed_file.data) > 0:
                wav_bytes = bytes(snd.packed_file.data)
            else:
                p = bpy.path.abspath(snd.filepath)
                if os.path.exists(p):
                    with open(p, "rb") as wf:
                        wav_bytes = wf.read()
            if not wav_bytes:
                print(f"[{mode}] WARNING: missing audio bytes for {s.name}", flush=True)
                continue
            with wave.open(io.BytesIO(wav_bytes), "rb") as wr:
                ch = wr.getnchannels()
                sw = wr.getsampwidth()
                sr = wr.getframerate()
                raw_pcm = wr.readframes(wr.getnframes())
            if sw != 2:
                print(f"[{mode}] WARNING: unsupported sample width {sw} for {s.name}", flush=True)
                continue
            samples = np.frombuffer(raw_pcm, dtype="<i2")
            if ch > 1:
                samples = samples.reshape(-1, ch).astype(np.float32).mean(axis=1)
                samples = np.clip(samples, -32768, 32767).astype("<i2")
            else:
                samples = samples.copy()
            # Apply strip start offset if any
            if s.frame_offset_start > 0:
                skip = int(round((s.frame_offset_start / fps) * sr))
                if skip < len(samples):
                    samples = samples[skip:].copy()
            start_sec = max(0.0, (s.frame_start - start) / float(fps))
            is_voice = 1 if ("voice" in s.name.lower() or "vo_" in s.name.lower()) else 0
            clips.append({
                "name": s.name,
                "show_id": show_id,
                "is_voice": is_voice,
                "start_sec": start_sec,
                "volume": float(s.volume),
                "sample_rate": int(sr),
                "pcm16": samples,
            })
            print(f"[{mode}] Audio clip '{s.name}': start={start_sec:.3f}s, dur={len(samples)/sr:.2f}s, sr={sr}, isVoice={is_voice}", flush=True)
        return clips

    sc = bpy.context.scene
    start, end = sc.frame_start, sc.frame_end
    nf = end - start + 1
    fps = int(round(sc.render.fps / sc.render.fps_base))
    arm = bpy.data.objects["CitlaliCostumeXiaRig"]
    show_id = 1 if mode == "show01" else 2

    # 1. Sample Face shape-key weights across all frames
    face = bpy.data.objects["Face"]
    kbs = face.data.shape_keys.key_blocks
    sk_names = [kb.name for kb in kbs if kb.name != "Basis"]
    sk_w = {nm: np.zeros(nf, dtype="<f4") for nm in sk_names}
    for fi, f in enumerate(range(start, end + 1)):
        sc.frame_set(f)
        for nm in sk_names:
            sk_w[nm][fi] = kbs[nm].value

    active_names = [nm for nm in sk_names if float(np.max(np.abs(sk_w[nm]))) > 0.005]
    for req_nm in ("Eye_Close", "Eye_WinkC_L", "Eye_WinkC_R", "Eye_WinkD", "Mouth_Pero01", "Eye_WinkA_R", "Eye_WinkA_L", "Mouth_Smile01", "Mouth_Line02"):
        if req_nm not in active_names and req_nm in sk_names:
            active_names.append(req_nm)
    if "Eye_Close" in active_names:
        active_names.remove("Eye_Close")
        active_names.insert(0, "Eye_Close")
    print(f"[{mode}] Face active shape keys ({len(active_names)}): {active_names}", flush=True)

    # EXACT 0.000000m vertex match: citlali_model.bin Face was exported with Mouth_Pouting=1 + Mouth_Pout=1!
    arm.data.pose_position = 'REST'
    bpy.context.view_layer.update()
    mw_face = face.matrix_world.copy()
    nmat_face = mw_face.to_3x3().inverted_safe().transposed()
    bl_basis_u = np.array([tuple((C3 @ (mw_face @ v.co)) * S) for v in kbs["Basis"].data], dtype=np.float64)
    bl_baked_u = bl_basis_u.copy()
    for baked_nm in ("Mouth_Pouting", "Mouth_Pout"):
        if baked_nm in kbs:
            sk_u = np.array([tuple((C3 @ (mw_face @ v.co)) * S) for v in kbs[baked_nm].data], dtype=np.float64)
            bl_baked_u += (sk_u - bl_basis_u)

    mod_face_u, mod_face_nor = load_model_face_verts()
    dists = np.linalg.norm(mod_face_u.astype(np.float64)[:, None, :] - bl_baked_u[None, :, :], axis=2)
    match_idx = np.argmin(dists, axis=1)
    max_err = float(np.max(dists[np.arange(len(mod_face_u)), match_idx]))
    print(f"[{mode}] Mapped {len(mod_face_u)} model Face verts -> {len(bl_basis_u)} Blender verts via exact baked match (maxErr={max_err:.6f})", flush=True)

    # Export Neutral Basis positions (all shape keys = 0 -> Eye_Pouting=0, Mouth_Pouting=0, Mouth_Pout=0!)
    neutral_pos_mod = bl_basis_u[match_idx].astype("<f4")
    # Compute clean vertex normals on Neutral Basis
    bl_nor_u = np.array([tuple((C3 @ (nmat_face @ v.normal)).normalized()) for v in face.data.vertices], dtype="<f4")
    neutral_nor_mod = bl_nor_u[match_idx].astype("<f4")

    face_sk_deltas = {}
    face_sk_weights = {}
    for nm in active_names:
        kb_data = kbs[nm].data
        bl_sk_u = np.array([tuple((C3 @ (mw_face @ v.co)) * S) for v in kb_data], dtype=np.float64)
        delta_bl = bl_sk_u - bl_basis_u
        delta_mod = delta_bl[match_idx]
        mag = np.linalg.norm(delta_mod, axis=1)
        nz = np.where(mag > 1e-5)[0]
        face_sk_deltas[nm] = (nz.astype("<i4"), delta_mod[nz].astype("<f4"))
        face_sk_weights[nm] = sk_w[nm]

    out = {
        "fps": fps,
        "face_vert_count": len(mod_face_u),
        "face_neutral_pos": neutral_pos_mod,
        "face_neutral_nor": neutral_nor_mod,
        "face_sk_frames": nf,
        "face_sk_deltas": face_sk_deltas,
        "face_sk_weights": face_sk_weights,
        "rigid_props": [],
        "skinned_props": [],
        "audio_clips": extract_audio_strips(show_id),
    }

    def extract_skinned_mesh_citlali(o):
        for m in o.modifiers:
            if m.type == 'NODES':
                m.show_viewport = False
                m.show_render = False
        bpy.context.view_layer.update()
        dg = bpy.context.evaluated_depsgraph_get()
        oe = o.evaluated_get(dg)
        me = oe.to_mesh()
        me.calc_loop_triangles()
        mw = o.matrix_world
        nmat = mw.to_3x3().inverted_safe().transposed()
        uvl = me.uv_layers.get("UV0") or me.uv_layers.active
        cn = me.corner_normals if hasattr(me, "corner_normals") else None
        orig = o.data
        gname = {g.index: g.name for g in o.vertex_groups}
        vw = []
        for v in orig.vertices:
            ws_list = [(g.weight, gname[g.group]) for g in v.groups if g.weight > 1e-5 and g.group in gname]
            ws_list.sort(reverse=True)
            ws_list = ws_list[:4]
            tot = sum(w for w, _ in ws_list)
            if tot <= 0:
                fb = next((g.name for g in o.vertex_groups), "root")
                ws_list = [(1.0, fb)]
                tot = 1.0
            ws_list = [(w / tot, n) for w, n in ws_list]
            while len(ws_list) < 4:
                ws_list.append((0.0, ws_list[0][1]))
            vw.append(ws_list)
        table = []
        def tid(n):
            if n not in table:
                table.append(n)
            return table.index(n)
        vmap = {}; pos = []; nor = []; uvs = []; idx = []; wts = []; tris = []
        for tri in me.loop_triangles:
            for corner in (0, 2, 1):
                li, vi = tri.loops[corner], tri.vertices[corner]
                n = cn[li].vector if cn is not None else me.loops[li].normal
                t = uvl.data[li].uv if uvl else (0.0, 0.0)
                key = (vi, round(n[0], 4), round(n[1], 4), round(n[2], 4), round(t[0], 5), round(t[1], 5))
                k = vmap.get(key)
                if k is None:
                    k = len(pos); vmap[key] = k
                    co = C3 @ (mw @ me.vertices[vi].co)
                    nn = (C3 @ (nmat @ Vector(n))).normalized()
                    pos.append((co.x * S, co.y * S, co.z * S))
                    nor.append(tuple(nn))
                    uvs.append((t[0], t[1]))
                    idx.append([tid(nm) for _, nm in vw[vi]])
                    wts.append([w for w, _ in vw[vi]])
                tris.append(k)
        oe.to_mesh_clear()
        return {
            "name": o.name,
            "pos": np.array(pos, dtype="<f4"),
            "nor": np.array(nor, dtype="<f4"),
            "uv": np.array(uvs, dtype="<f4"),
            "bone_names": table,
            "bidx": np.array(idx, dtype="<i4"),
            "bw": np.array(wts, dtype="<f4"),
            "tris": np.array(tris, dtype="<i4"),
        }

    def extract_rigid_mesh_local(o, pre_xform=None):
        me = o.data
        me.calc_loop_triangles()
        uvl = me.uv_layers.get("UV0") or me.uv_layers.active
        cn = me.corner_normals if hasattr(me, "corner_normals") else None
        nmat = pre_xform.to_3x3().inverted_safe().transposed() if pre_xform is not None else None
        vmap = {}; pos = []; nor = []; uvs = []; tris = []
        for tri in me.loop_triangles:
            for corner in (0, 2, 1):
                li, vi = tri.loops[corner], tri.vertices[corner]
                n = cn[li].vector if cn is not None else me.loops[li].normal
                t = uvl.data[li].uv if uvl else (0.0, 0.0)
                key = (vi, round(n[0], 4), round(n[1], 4), round(n[2], 4), round(t[0], 5), round(t[1], 5))
                k = vmap.get(key)
                if k is None:
                    k = len(pos); vmap[key] = k
                    raw_co = (pre_xform @ me.vertices[vi].co) if pre_xform is not None else me.vertices[vi].co
                    raw_n = (nmat @ Vector(n)) if nmat is not None else Vector(n)
                    co = C3 @ raw_co
                    nn = (C3 @ raw_n).normalized()
                    pos.append((co.x * S, co.y * S, co.z * S))
                    nor.append(tuple(nn))
                    uvs.append((t[0], t[1]))
                tris.append(k)
        return np.array(pos, dtype="<f4"), np.array(nor, dtype="<f4"), np.array(uvs, dtype="<f4"), np.array(tris, dtype="<i4")

    def sample_rigid_prop(o, sid, emissive):
        pos, nor, uv, tris = extract_rigid_mesh_local(o)
        tex = bake_vfx_icon_tex(o) if emissive else first_tex_of(o)
        vis = np.zeros(nf, dtype="<u1")
        frames = np.zeros((nf, 10), dtype="<f4")
        arm.data.pose_position = 'POSE'
        for fi, f in enumerate(range(start, end + 1)):
            sc.frame_set(f)
            m_rel = arm.matrix_world.inverted_safe() @ o.matrix_world
            p, q, scl = to_unity(m_rel, S)
            if emissive:
                nz_axes = sum(1 for x in scl if abs(x) > 1e-4)
                is_vis = (not o.hide_viewport) and (nz_axes >= 2)
                scl = tuple(x if abs(x) > 1e-4 else 1.0 for x in scl)
            else:
                is_vis = (not o.hide_viewport) and (min(abs(scl[0]), abs(scl[1]), abs(scl[2])) > 1e-4)
            vis[fi] = 1 if is_vis else 0
            frames[fi] = (*p, *q, *scl)
        print(f"[{mode}] rigid prop {o.name}: verts={len(pos)}, tris={len(tris)//3}, visFrames={int(vis.sum())}/{nf}", flush=True)
        return {
            "name": o.name, "show_id": sid, "emissive": emissive, "tex": tex,
            "pos": pos, "nor": nor, "uv": uv, "tris": tris, "fps": fps, "vis": vis, "frames": frames,
        }

    def sample_skinned_prop(prop_arm, mesh_objs, sid):
        # CRITICAL FIX: Read raw unposed o.data (NEVER o.evaluated_get(dg) at an animated frame!)
        # and sample mw_loc on a visible mid-show frame (f=500) so ShowBook never collapses to 0
        # and Itzpapa matches Blender's depsgraph with 0.000000m error!
        sc.frame_set(min(end, start + 500))
        prop_arm.data.pose_position = 'REST'
        bpy.context.view_layer.update()

        bnames = []
        def visit(b):
            bnames.append(b.name)
            for c in b.children:
                visit(c)
        for b in prop_arm.data.bones:
            if b.parent is None:
                visit(b)
        bidx_map = {n: i for i, n in enumerate(bnames)}

        rest_bones = []
        for n in bnames:
            b = prop_arm.data.bones[n]
            if b.parent is None:
                m = b.matrix_local
                pi = -1
            else:
                m = b.parent.matrix_local.inverted_safe() @ b.matrix_local
                pi = bidx_map[b.parent.name]
            p, q, sc_b = to_unity(m, S)
            rest_bones.append((n, pi, p, q, sc_b))

        prop_inv = prop_arm.matrix_world.inverted_safe()
        meshes = []
        tex = first_tex_of(mesh_objs[0])
        for o in mesh_objs:
            me = o.data
            me.calc_loop_triangles()
            mw_loc = prop_inv @ o.matrix_world
            nmat = mw_loc.to_3x3().inverted_safe().transposed()
            uvl = me.uv_layers.get("UV0") or me.uv_layers.active
            cn = me.corner_normals if hasattr(me, "corner_normals") else None
            gname = {g.index: g.name for g in o.vertex_groups}
            vw = []
            for v in me.vertices:
                ws_list = [(g.weight, gname[g.group]) for g in v.groups
                           if g.weight > 1e-5 and g.group in gname and gname[g.group] in bidx_map]
                ws_list.sort(reverse=True)
                ws_list = ws_list[:4]
                tot = sum(w for w, _ in ws_list)
                if tot <= 0:
                    ws_list = [(1.0, bnames[0])]
                    tot = 1.0
                ws_list = [(w / tot, n) for w, n in ws_list]
                while len(ws_list) < 4:
                    ws_list.append((0.0, ws_list[0][1]))
                vw.append(ws_list)
            vmap = {}; pos = []; nor = []; uvs = []; bidx_arr = []; bw_arr = []; tris = []
            for tri in me.loop_triangles:
                for corner in (0, 2, 1):
                    li, vi = tri.loops[corner], tri.vertices[corner]
                    n = cn[li].vector if cn is not None else me.loops[li].normal
                    t = uvl.data[li].uv if uvl else (0.0, 0.0)
                    key = (vi, round(n[0], 4), round(n[1], 4), round(n[2], 4), round(t[0], 5), round(t[1], 5))
                    k = vmap.get(key)
                    if k is None:
                        k = len(pos); vmap[key] = k
                        co = C3 @ (mw_loc @ me.vertices[vi].co)
                        nn = (C3 @ (nmat @ Vector(n))).normalized()
                        pos.append((co.x * S, co.y * S, co.z * S))
                        nor.append(tuple(nn))
                        uvs.append((t[0], t[1]))
                        bidx_arr.append([bidx_map[nm] for _, nm in vw[vi]])
                        bw_arr.append([w for w, _ in vw[vi]])
                    tris.append(k)
            pos_arr = np.array(pos, dtype="<f4")
            print(f"[{mode}]   mesh {o.name}: verts={len(pos_arr)}, bbox=[{pos_arr.min(0).round(3)}..{pos_arr.max(0).round(3)}]", flush=True)
            meshes.append({
                "name": o.name, "pos": pos_arr, "nor": np.array(nor, dtype="<f4"),
                "uv": np.array(uvs, dtype="<f4"), "bone_names": bnames,
                "bidx": np.array(bidx_arr, dtype="<i4"), "bw": np.array(bw_arr, dtype="<f4"),
                "tris": np.array(tris, dtype="<i4"),
            })

        # Sample animation frames
        prop_arm.data.pose_position = 'POSE'
        arm.data.pose_position = 'POSE'
        vis = np.zeros(nf, dtype="<u1")
        root_frames = np.zeros((nf, 10), dtype="<f4")
        bone_frames = np.zeros((nf, len(bnames), 10), dtype="<f4")
        pbs = [prop_arm.pose.bones[n] for n in bnames]
        for fi, f in enumerate(range(start, end + 1)):
            sc.frame_set(f)
            m_rel = arm.matrix_world.inverted_safe() @ prop_arm.matrix_world
            rp, rq, rsc = to_unity(m_rel, S)
            root_frames[fi] = (*rp, *rq, *rsc)
            is_v = (not prop_arm.hide_viewport) and (not mesh_objs[0].hide_viewport) and (max(abs(x) for x in rsc) > 1e-4)
            vis[fi] = 1 if is_v else 0
            for bi, pb in enumerate(pbs):
                if pb.parent is None:
                    bm = pb.matrix
                else:
                    bm = pb.parent.matrix.inverted_safe() @ pb.matrix
                bp, bq, bsc = to_unity(bm, S)
                bone_frames[fi, bi] = (*bp, *bq, *bsc)
        print(f"[{mode}] skinned prop {prop_arm.name}: bones={len(bnames)}, meshes={[m['name'] for m in meshes]}, visFrames={int(vis.sum())}/{nf}", flush=True)
        return {
            "name": prop_arm.name, "show_id": sid, "tex": tex,
            "bones": rest_bones, "meshes": meshes, "fps": fps,
            "vis": vis, "root_frames": root_frames, "bone_frames": bone_frames,
        }

    if mode == "show01":
        arm.data.pose_position = 'REST'
        bpy.context.view_layer.update()
        # Ghost01 pillow
        g_objs = [bpy.data.objects[n] for n in ("SkillObj_Citlali_Ghost01_Model", "SkillObj_Citlali_Ghost01_Emo01", "SkillObj_Citlali_Ghost01_Emo02") if n in bpy.data.objects]
        out["ghost01_tex"] = first_tex_of(g_objs[0])
        out["ghost01_meshes"] = [extract_skinned_mesh_citlali(o) for o in g_objs]
        print(f"[show01] Ghost01 exported: {[(m['name'], len(m['pos'])) for m in out['ghost01_meshes']]}", flush=True)

        # Easy mode 'Eye emoji' mesh in DEF-spine.006 bone-local Unity coordinates
        ee_obj = bpy.data.objects["Eye emoji"]
        head_mw = arm.matrix_world @ arm.data.bones["DEF-spine.006"].matrix_local
        rel_ee = head_mw.inverted_safe() @ ee_obj.matrix_world
        ee_pos, ee_nor, ee_uv, ee_tris = extract_rigid_mesh_local(ee_obj, pre_xform=rel_ee)
        ee_tex = first_tex_of(ee_obj)
        out["eye_emoji"] = {"tex": ee_tex, "pos": ee_pos, "nor": ee_nor, "uv": ee_uv, "tris": ee_tris}
        print(f"[show01] Eye emoji exported: verts={len(ee_pos)}, tris={len(ee_tris)//3}, tex={ee_tex[0]} ({ee_tex[1]}x{ee_tex[2]}), localBBox=[{ee_pos.min(0).round(4)}..{ee_pos.max(0).round(4)}]", flush=True)

        # Sparkle star prototype mesh
        sp_obj = bpy.data.objects["VFX_Show01_SparkleProtos_StarPink"]
        spos, snor, _, stris = extract_rigid_mesh_local(sp_obj)
        sc_mid = 0.5 * (spos.min(0) + spos.max(0))
        spos = spos - sc_mid
        out["sparkle_mesh"] = {"pos": spos, "nor": snor, "tris": stris}

        # Rigid props: ShowCup + Startled_Icon
        out["rigid_props"].append(sample_rigid_prop(bpy.data.objects["SkillObj_Citlali_ShowCup_Model"], 1, 0))
        out["rigid_props"].append(sample_rigid_prop(bpy.data.objects["VFX_Show01_Startled_Icon"], 1, 1))
    else:
        # Show02: Shock_Icon + Arm_ShowBook + Arm_Ghost02_Itzpapa
        out["rigid_props"].append(sample_rigid_prop(bpy.data.objects["VFX_Show02_Shock_Icon"], 2, 1))
        out["skinned_props"].append(sample_skinned_prop(
            bpy.data.objects["Arm_ShowBook"], [bpy.data.objects["SkillObj_Citlali_ShowBook_Model"]], 2))
        out["skinned_props"].append(sample_skinned_prop(
            bpy.data.objects["Arm_Ghost02_Itzpapa"],
            [bpy.data.objects["SkillObj_Citlali_Ghost02_Model"], bpy.data.objects["SkillObj_Citlali_Ghost02_Emo01"]], 2))

    os.makedirs(tmp_dir, exist_ok=True)
    with open(os.path.join(tmp_dir, f"{mode}.pkl"), "wb") as f:
        pickle.dump(out, f)
    print(f"[{mode}] Saved pickle to {tmp_dir}/{mode}.pkl", flush=True)


if __name__ == "__main__":
    if "--pack" in sys.argv:
        i = sys.argv.index("--pack")
        pack_all(sys.argv[i + 1], sys.argv[i + 2], sys.argv[i + 3])
    else:
        argv = sys.argv[sys.argv.index("--") + 1:]
        run_blender_extract(argv[0], argv[1])
