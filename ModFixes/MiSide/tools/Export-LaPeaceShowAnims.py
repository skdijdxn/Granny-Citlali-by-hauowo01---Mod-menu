"""Safe & fast exporter for Citlali_Idle_Show_01 & Citlali_Idle_Show_02 (handles zero-scaled prop bones
via inverted_safe() without crashing on Matrix.inverted(), and samples evaluated pose directly per frame)."""
import bpy, sys, os, struct, gzip, json, time
from mathutils import Matrix, Vector

MAGIC_ANIM = b"CTLA"
VERSION = 2
C3 = Matrix(((-1, 0, 0), (0, 0, 1), (0, -1, 0)))
C4 = C3.to_4x4()
C4_INV = C4.inverted()


def to_unity(m4, s):
    mu = C4 @ m4 @ C4_INV
    loc, rot, scl = mu.decompose()
    return (loc.x * s, loc.y * s, loc.z * s), (rot.x, rot.y, rot.z, rot.w), (scl.x, scl.y, scl.z)


def find_armature():
    arms = [o for o in bpy.context.scene.objects if o.type == 'ARMATURE']
    def score(a):
        users = sum(1 for o in bpy.context.scene.objects if o.type == 'MESH' and any(
            m.type == 'ARMATURE' and m.object == a for m in o.modifiers))
        return (users, sum(1 for b in a.data.bones if b.use_deform))
    arms.sort(key=score, reverse=True)
    return arms[0]


def bone_set(arm):
    keep = set()
    for b in arm.data.bones:
        if b.use_deform:
            p = b
            while p:
                keep.add(p.name)
                p = p.parent
    ordered = []
    def visit(b):
        if b.name in keep:
            ordered.append(b.name)
        for c in b.children:
            visit(c)
    for b in arm.data.bones:
        if b.parent is None:
            visit(b)
    return ordered


def main():
    argv = sys.argv[sys.argv.index("--") + 1:]
    out_dir = argv[0]
    clip = argv[1]

    sc = bpy.context.scene
    arm = find_armature()
    bones = bone_set(arm)
    start, end = sc.frame_start, sc.frame_end
    fps = int(round(sc.render.fps / sc.render.fps_base))

    meta_path = os.path.join(out_dir, "export_meta.json")
    meta = json.load(open(meta_path))
    s = float(meta["scale"])

    # Use ONLY the model's bones that exist in this armature (keeping exact parent order)
    model_bones = [b for b in meta.get("bones", bones) if b in arm.data.bones]
    bset = set(model_bones)
    # Build direct exported parent lookup so zero-scaled non-exported helper bones never break chains
    exp_parent = {}
    for bn in model_bones:
        p = arm.data.bones[bn].parent
        while p is not None and p.name not in bset:
            p = p.parent
        exp_parent[bn] = p.name if p is not None else None

    t0 = time.time()
    pbs = [arm.pose.bones[n] for n in model_bones]
    frames = []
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
            fr.append(to_unity(m, s))
        frames.append(fr)

    # Check variation
    moving = 0
    for bi in range(len(model_bones)):
        a = frames[0][bi]
        for fr in frames[1:]:
            b = fr[bi]
            if max(abs(a[0][k] - b[0][k]) for k in range(3)) > 1e-4 or \
               max(abs(a[1][k] - b[1][k]) for k in range(4)) > 1e-4:
                moving += 1
                break

    print(f"[LaPeaceExport] {clip}: {len(frames)} frames @ {fps} fps ({(len(frames)-1)/fps:.2f}s), "
          f"{moving}/{len(model_bones)} bones animated in {time.time()-t0:.1f}s", flush=True)
    assert moving > 0, f"{clip} has 0 animated bones!"

    parts = [
        MAGIC_ANIM,
        struct.pack("<i", VERSION),
        struct.pack("<i", len(clip.encode("utf-8"))), clip.encode("utf-8"),
        struct.pack("<fii", float(fps), len(frames), len(model_bones)),
    ]
    for n in model_bones:
        nb = n.encode("utf-8")
        parts.append(struct.pack("<i", len(nb)))
        parts.append(nb)
    for fr in frames:
        parts.append(struct.pack("<%df" % (10 * len(fr)), *[c for (p, q, scl) in fr for c in (*p, *q, *scl)]))

    data = b"".join(parts)
    out_path = os.path.join(out_dir, clip + ".anim.bin")
    with gzip.open(out_path, "wb", compresslevel=6) as f:
        f.write(data)
    print(f"[LaPeaceExport] wrote {out_path} ({len(data)/1e6:.2f} MB raw, {os.path.getsize(out_path)/1e6:.2f} MB gz)", flush=True)

    meta["clips"][clip] = {
        "frames": len(frames),
        "fps": fps,
        "animated_bones": moving,
        "source": bpy.data.filepath,
        "frame_start": start,
        "frame_end": end,
        "inplace": False,
    }
    json.dump(meta, open(meta_path, "w"), indent=1)


if __name__ == "__main__":
    main()
