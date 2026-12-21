r"""Export Good Ending animation from good ending.blend + getout.wav audio into:
  1. build/citlali_good_ending.anim.bin  (gzip CTLA v2 — exact Citlali bone clip format for ModelData.LoadClip!)
  2. build/miside-good-ending.bin        (raw MIGE0001 — camera timeline, Face shape key timeline, door alignment, getout.wav audio)

Run via:
  "F:\blender 5.1\blender.exe" -b "F:\animation\Granny\New animation\good ending.blend" --python "F:\Granny\ModFixes\MiSide\tools\Export-GoodEnding.py"
"""
import bpy, sys, os, struct, gzip, json, math, time
import numpy as np
from mathutils import Matrix, Vector

MAGIC_ANIM = b"CTLA"
VERSION = 2
C3 = Matrix(((-1, 0, 0), (0, 0, 1), (0, -1, 0)))
C4 = C3.to_4x4()
C4_INV = C4.inverted()

BUILD_DIR = r"F:\Granny\ModFixes\MiSide\build"
META_PATH = r"F:\Granny\BepInEx\plugins\CitlaliMod\export_meta.json"
GETOUT_WAV = r"F:\animation\Granny\New animation\getout.wav"


def to_unity_trs(m4, s):
    mu = C4 @ m4 @ C4_INV
    loc, rot, scl = mu.decompose()
    return (loc.x * s, loc.y * s, loc.z * s), (rot.x, rot.y, rot.z, rot.w), (scl.x, scl.y, scl.z)


def vec_b2u(v):
    u = C3 @ Vector(v)
    return (float(u.x), float(u.y), float(u.z))


def unity_look_quat(fwd_u, up_u):
    """Exact Unity Quaternion.LookRotation(fwd_u, up_u) in left-handed Unity space -> (qx, qy, qz, qw)."""
    f = np.array(fwd_u, dtype=np.float64)
    f /= np.linalg.norm(f)
    u = np.array(up_u, dtype=np.float64)
    # In Unity LH: right = cross(up, forward), ortho_up = cross(forward, right)
    r = np.cross(u, f)
    rn = np.linalg.norm(r)
    if rn < 1e-6:
        r = np.array([1.0, 0.0, 0.0])
    else:
        r /= rn
    u = np.cross(f, r)
    # Rotation matrix columns = [r, u, f]
    m00, m01, m02 = r[0], u[0], f[0]
    m10, m11, m12 = r[1], u[1], f[1]
    m20, m21, m22 = r[2], u[2], f[2]
    tr = m00 + m11 + m22
    if tr > 0.0:
        s = math.sqrt(tr + 1.0) * 2.0
        qw = 0.25 * s
        qx = (m21 - m12) / s
        qy = (m02 - m20) / s
        qz = (m10 - m01) / s
    elif m00 > m11 and m00 > m22:
        s = math.sqrt(1.0 + m00 - m11 - m22) * 2.0
        qw = (m21 - m12) / s
        qx = 0.25 * s
        qy = (m01 + m10) / s
        qz = (m02 + m20) / s
    elif m11 > m22:
        s = math.sqrt(1.0 + m11 - m00 - m22) * 2.0
        qw = (m02 - m20) / s
        qx = (m01 + m10) / s
        qy = 0.25 * s
        qz = (m12 + m21) / s
    else:
        s = math.sqrt(1.0 + m22 - m00 - m11) * 2.0
        qw = (m10 - m01) / s
        qx = (m02 + m20) / s
        qy = (m12 + m21) / s
        qz = 0.25 * s
    n = math.sqrt(qx*qx + qy*qy + qz*qz + qw*qw)
    return (float(qx/n), float(qy/n), float(qz/n), float(qw/n))


def compute_vertical_fov_deg(cam_data, aspect=16.0/9.0):
    lens = float(cam_data.lens)
    sw = float(cam_data.sensor_width)
    sh = float(cam_data.sensor_height)
    fit = cam_data.sensor_fit
    if fit == 'VERTICAL':
        fov_rad = 2.0 * math.atan(sh / (2.0 * lens))
    elif fit == 'HORIZONTAL' or (fit == 'AUTO' and aspect >= 1.0):
        # Horizontal sensor spans width; vertical sensor height = sw / aspect
        fov_rad = 2.0 * math.atan((sw / aspect) / (2.0 * lens))
    else:
        fov_rad = 2.0 * math.atan(sw / (2.0 * lens))
    return float(math.degrees(fov_rad))


def read_wav_float32(path):
    """Reads PCM (tag=1) or IEEE Float (tag=3) WAV -> (sample_rate, channels, float32_1d_array)."""
    data = open(path, "rb").read()
    assert data[:4] == b"RIFF" and data[8:12] == b"WAVE", "Not a WAV file"
    pos = 12
    fmt_tag = channels = sample_rate = bits = 0
    pcm_bytes = None
    while pos + 8 <= len(data):
        cid = data[pos:pos+4]
        csz = struct.unpack_from("<I", data, pos+4)[0]
        body = data[pos+8:pos+8+csz]
        if cid == b"fmt ":
            fmt_tag, channels, sample_rate, _, _, bits = struct.unpack_from("<HHIIHH", body, 0)
        elif cid == b"data":
            pcm_bytes = body
        pos += 8 + csz + (csz & 1)
    assert pcm_bytes is not None, "Missing WAV data chunk"
    if fmt_tag == 3 and bits == 32:
        samples = np.frombuffer(pcm_bytes, dtype="<f4").copy()
    elif fmt_tag == 1 and bits == 16:
        samples = np.frombuffer(pcm_bytes, dtype="<i2").astype("<f4") / 32768.0
    elif fmt_tag == 1 and bits == 24:
        raw = np.frombuffer(pcm_bytes, dtype=np.uint8).reshape(-1, 3)
        vals = (raw[:,0].astype(np.int32) | (raw[:,1].astype(np.int32) << 8) | (raw[:,2].astype(np.int32) << 16))
        vals = np.where(vals >= 0x800000, vals - 0x1000000, vals)
        samples = vals.astype("<f4") / 8388608.0
    else:
        raise ValueError(f"Unsupported WAV format tag={fmt_tag} bits={bits}")
    return int(sample_rate), int(channels), samples


def main():
    t0 = time.time()
    os.makedirs(BUILD_DIR, exist_ok=True)
    sc = bpy.context.scene
    arm = bpy.data.objects["CitlaliCostumeXiaRig"]
    cam = sc.camera or bpy.data.objects["Camera"]
    door = bpy.data.objects["Door"]
    face = bpy.data.objects.get("Face")

    start = int(sc.frame_start)
    end = int(sc.frame_end)
    fps = float(round(sc.render.fps / sc.render.fps_base))

    # Measure Door reference mesh in world space
    door_bb = [door.matrix_world @ Vector(c) for c in door.bound_box]
    door_cx = 0.5 * (min(v.x for v in door_bb) + max(v.x for v in door_bb))
    door_cy = 0.5 * (min(v.y for v in door_bb) + max(v.y for v in door_bb))
    door_z0 = min(v.z for v in door_bb)
    door_z1 = max(v.z for v in door_bb)
    door_height_b = float(door_z1 - door_z0)
    door_base_b = Vector((door_cx, door_cy, door_z0))
    print(f"[GoodEnding] Door base={tuple(round(x,3) for x in door_base_b)}, height={door_height_b:.3f}m, frames={start}..{end} @ {fps}fps")

    meta = json.load(open(META_PATH))
    meta_scale = float(meta["scale"])
    model_bones = [b for b in meta["bones"] if b in arm.data.bones]
    bset = set(model_bones)
    exp_parent = {}
    for bn in model_bones:
        p = arm.data.bones[bn].parent
        while p is not None and p.name not in bset:
            p = p.parent
        exp_parent[bn] = p.name if p is not None else None

    pbs = [arm.pose.bones[n] for n in model_bones]

    # Collect all Face shape keys
    face_sk_names = []
    if face and face.data.shape_keys:
        face_sk_names = [kb.name for kb in face.data.shape_keys.key_blocks if kb.name != "Basis"]
    sk_tracks = {nm: [] for nm in face_sk_names}

    bone_frames = []
    cam_frames = []

    for f in range(start, end + 1):
        sc.frame_set(f)
        aw = arm.matrix_world.copy()
        fr = []
        for bn, pb in zip(model_bones, pbs):
            pn = exp_parent[bn]
            if pn is None:
                m = aw @ pb.matrix
            else:
                pm = arm.pose.bones[pn].matrix
                m = pm.inverted_safe() @ pb.matrix
            fr.append(to_unity_trs(m, meta_scale))
        bone_frames.append(fr)

        # Camera pose relative to Door base in Unity coordinates
        cmw = cam.matrix_world
        cpos_rel_b = cmw.translation - door_base_b
        cpos_u = vec_b2u(cpos_rel_b)
        cfwd_b = (cmw.to_3x3() @ Vector((0.0, 0.0, -1.0))).normalized()
        cup_b = (cmw.to_3x3() @ Vector((0.0, 1.0, 0.0))).normalized()
        cfwd_u = vec_b2u(cfwd_b)
        cup_u = vec_b2u(cup_b)
        crot_u = unity_look_quat(cfwd_u, cup_u)
        cfov = compute_vertical_fov_deg(cam.data, 16.0 / 9.0)
        cam_frames.append((*cpos_u, *crot_u, cfov))

        # Face shape key weights
        if face and face.data.shape_keys:
            kbs = face.data.shape_keys.key_blocks
            for nm in face_sk_names:
                sk_tracks[nm].append(float(kbs[nm].value))

    # 1. Write gzipped CTLA v2 bone clip (100% compatible with ModelData.LoadClip!)
    clip_name = "Citlali_GoodEnding"
    anim_parts = [
        MAGIC_ANIM,
        struct.pack("<i", VERSION),
        struct.pack("<i", len(clip_name)), clip_name.encode("utf-8"),
        struct.pack("<fii", fps, len(bone_frames), len(model_bones)),
    ]
    for n in model_bones:
        nb = n.encode("utf-8")
        anim_parts.append(struct.pack("<i", len(nb)))
        anim_parts.append(nb)
    for fr in bone_frames:
        anim_parts.append(struct.pack("<%df" % (10 * len(fr)), *[c for (p, q, scl) in fr for c in (*p, *q, *scl)]))
    anim_raw = b"".join(anim_parts)
    anim_out = os.path.join(BUILD_DIR, "citlali_good_ending.anim.bin")
    with gzip.open(anim_out, "wb", compresslevel=6) as f:
        f.write(anim_raw)
    print(f"[GoodEnding] Wrote {anim_out}: {len(bone_frames)}f, {len(model_bones)} bones ({os.path.getsize(anim_out)/1e6:.2f} MB gz)")

    # Keep only Face shape keys that are non-zero on at least 1 frame
    active_sks = [(nm, vals) for nm, vals in sk_tracks.items() if max(abs(v) for v in vals) > 0.005]
    print(f"[GoodEnding] Active Face shape keys ({len(active_sks)}): {[nm for nm, _ in active_sks]}")

    # Citlali armature origin offset relative to Door base in unscaled Unity meters
    citlali_origin_u = vec_b2u(arm.matrix_world.translation - door_base_b)
    print(f"[GoodEnding] Citlali origin relative to Door base (Unity unscaled m): {tuple(round(x,3) for x in citlali_origin_u)}")

    # Read getout.wav audio
    sr, ch, audio_f32 = read_wav_float32(GETOUT_WAV)
    print(f"[GoodEnding] Loaded getout.wav: {sr} Hz, {ch} ch, {len(audio_f32)} samples ({len(audio_f32)/(sr*ch):.2f}s)")

    # 2. Write MIGE0001 metadata + camera + face shape keys + getout.wav audio
    parts = [
        b"MIGE0001",
        struct.pack("<fif", fps, len(cam_frames), door_height_b),
        struct.pack("<f", meta_scale),
        struct.pack("<3f", *citlali_origin_u),
    ]
    cam_arr = np.array(cam_frames, dtype="<f4")
    parts.append(cam_arr.tobytes())

    parts.append(struct.pack("<i", len(active_sks)))
    for nm, vals in active_sks:
        nb = nm.encode("utf-8")
        parts.append(struct.pack("<i", len(nb)))
        parts.append(nb)
        parts.append(np.array(vals, dtype="<f4").tobytes())

    parts.append(struct.pack("<iii", sr, ch, len(audio_f32)))
    parts.append(audio_f32.astype("<f4").tobytes())

    meta_out = os.path.join(BUILD_DIR, "miside-good-ending.bin")
    with open(meta_out, "wb") as f:
        f.write(b"".join(parts))
    print(f"[GoodEnding] Wrote {meta_out} ({os.path.getsize(meta_out)/1e6:.2f} MB) in {time.time()-t0:.1f}s")


if __name__ == "__main__":
    main()
