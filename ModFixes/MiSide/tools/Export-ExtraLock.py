r"""Export relocated Extra-Lock LockMotor mesh (miside-extralock-motor.bin, MIELOK01) from Granny level3:
  - Keeps Main Door motor + ceiling conduit + Dining Room NE corner horizontal & vertical drop (comp 2, 4, 5)
  - Removes backyard exterior pass-through pipe & backyard vertical drop (X > 19.65, Y > 16.30)
  - Rigidly relocates the recessed metal screwdriver box housing + inner lever slot from Backyard
    (src_origin = [25.519, 15.671, -2.310], facing -Z) onto the East Dining Room wall directly beneath
    the black ceiling conduit next to the Kitchen doorway & Backyard Door
    (dst_origin = [19.580, 15.850, -2.380], rotated +90 deg around Y -> facing -X into Dining Room!)
  - Extends the Dining Room vertical black conduit (X=19.46..19.58, Z=-2.44..-2.32) smoothly downward
    from Y=19.09 to Y=16.34 directly into the top of the relocated metal box!
  - Stores exact (src_origin, dst_origin, rot_y_deg) in the binary header so MiSideEnvironment.cs
    relocates SpakBoxLock, SkruvParent1..4, Spak, and the 4 box frame colliders by the EXACT same
    rigid transform!
"""
import struct
import sys
from pathlib import Path
import numpy as np

sys.path.insert(0, str(Path(__file__).resolve().parent))
from mslib import Scene, world_mat

GRANNY_LEVEL3 = r"F:\Granny\Granny_Data\level3"
OUT_PATH = Path(r"F:\Granny\ModFixes\MiSide\build\miside-extralock-motor.bin")

SRC_ORIGIN = np.array([25.519, 15.671, -2.310], dtype=np.float64)
# Moved UP (+0.55 -> 16.40) and RIGHT (-Z by -0.97 -> -3.35) away from the North corner wall (Image 5)!
DST_ORIGIN = np.array([19.580, 16.400, -3.350], dtype=np.float64)
ROT_Y_DEG = 90.0  # Unity Quaternion.Euler(0, +90, 0): (x, y, z) -> (+z, y, -x), maps -Z front -> -X front!


def rot_y_90(v: np.ndarray) -> np.ndarray:
    """Unity Quaternion.Euler(0, +90, 0) in left-handed coordinates: (x, y, z) -> (+z, y, -x)."""
    return np.stack([v[:, 2], v[:, 1], -v[:, 0]], axis=1)


def avg_dot(v, n, tris):
    a, b, c = v[tris[:, 0]], v[tris[:, 1]], v[tris[:, 2]]
    fn = np.cross(b - a, c - a)
    fl = np.linalg.norm(fn, axis=1, keepdims=True)
    ok = fl[:, 0] > 1e-10
    if not np.any(ok):
        return 1.0
    fn = fn[ok] / fl[ok]
    vn = n[tris[ok]].mean(axis=1)
    vn = vn / (np.linalg.norm(vn, axis=1, keepdims=True) + 1e-10)
    return float(np.mean(np.sum(fn * vn, axis=1)))


def split_components(tris: np.ndarray, num_verts: int):
    parent = list(range(num_verts))

    def find(x):
        while parent[x] != x:
            parent[x] = parent[parent[x]]
            x = parent[x]
        return x

    def union(a, b):
        ra, rb = find(a), find(b)
        if ra != rb:
            parent[ra] = rb

    for a, b, c in tris:
        union(int(a), int(b))
        union(int(b), int(c))

    comps = {}
    for ti, (a, b, c) in enumerate(tris):
        r = find(int(a))
        comps.setdefault(r, []).append(ti)
    return comps


def main():
    scene = Scene(GRANNY_LEVEL3)
    lock_rid = None
    for rid, _ in scene.renderers():
        go, _, _, _ = scene.info(rid)
        if go.m_Name == "LockMotor":
            lock_rid = rid
            break
    if lock_rid is None:
        raise RuntimeError("LockMotor not found in Granny level3")

    go, r, tree, mats = scene.info(lock_rid)
    m = scene.mesh(lock_rid)
    M = world_mat(scene.tf[r.m_GameObject.path_id])
    M_inv = np.linalg.inv(M)
    N_to_local = M[:3, :3].T  # inverse-transpose of M_inv[:3,:3] = M[:3,:3].T

    verts_w = m["verts"].copy()
    nrm_w = m["nrm"].copy()
    nrm_w = nrm_w / np.maximum(np.linalg.norm(nrm_w, axis=1, keepdims=True), 1e-8)
    uv = m["uv"].copy()
    tris = m["subs"][0].copy()

    comps = split_components(tris, len(verts_w))
    print(f"LockMotor: verts={len(verts_w)}, tris={len(tris)}, components={len(comps)}, mats={mats}")

    out_v, out_n, out_uv, out_t = [], [], [], []
    v_off = 0

    for cid, tis in sorted(comps.items(), key=lambda kv: -len(kv[1])):
        ctris = tris[tis]
        used = np.unique(ctris.flatten())
        remap = np.full(len(verts_w), -1, dtype=np.int64)
        remap[used] = np.arange(len(used), dtype=np.int64)
        cv = verts_w[used].copy()
        cn = nrm_w[used].copy()
        cuv = uv[used].copy()
        ct = remap[ctris]
        lo, hi = cv.min(0), cv.max(0)

        # Classify component in Granny world space:
        # 1. Backyard exterior pipes (pass-through X=19.46..25.59 at Y~19.03 & backyard drop X=25.47..25.59 at Y=16.14..18.97)
        #    Plus the -X end-cap of the dropped horizontal pass-through pipe at X=19.459, Y=18.97..19.09 -> DROP
        if (hi[0] > 20.5 and hi[1] > 16.5) or (lo[0] > 19.35 and hi[0] < 19.50 and lo[1] > 18.90 and hi[1] < 19.12):
            print(f"  DROP     comp={cid:3d} tris={len(ct):3d} lo={lo.round(3)} hi={hi.round(3)}")
            continue

        # 2. Recessed metal box & inner lever slot (Backyard X > 24.5, Y < 16.4) -> RELOCATE onto East Dining Room wall!
        if lo[0] > 24.5 and hi[1] < 16.4:
            cv = rot_y_90(cv - SRC_ORIGIN) + DST_ORIGIN
            cn = rot_y_90(cn)
            cn = cn / np.maximum(np.linalg.norm(cn, axis=1, keepdims=True), 1e-8)
            print(f"  RELOCATE comp={cid:3d} tris={len(ct):3d} old=[{lo.round(2)}..{hi.round(2)}] -> new=[{cv.min(0).round(2)}..{cv.max(0).round(2)}]")

        # 3. Dining Room NE corner vertical pipe drop (X=19.46..19.58, Z=-2.44..-2.32, Y=19.09..19.52) ->
        #    SHIFT in Z to DST_ORIGIN[2] (-3.35), lift TOP flush into the ceiling pipe (Y=19.521),
        #    and EXTEND bottom down into relocated box top (Y=DST_ORIGIN[1]+0.49 = 16.89)!
        elif lo[0] > 19.35 and hi[0] < 19.70 and lo[1] >= 19.08 and hi[1] < 19.58 and lo[2] < -2.25 and hi[2] > -2.50:
            dz_shift = DST_ORIGIN[2] - (-2.380)
            cv[:, 2] += dz_shift
            bot_mask = cv[:, 1] < 19.25
            cv[bot_mask, 1] = DST_ORIGIN[1] + 0.49  # flush into top of relocated metal box!
            top_mask = cv[:, 1] > 19.40
            cv[top_mask, 1] = 19.521  # flush underside of single-height horizontal ceiling conduit!
            print(f"  EXTEND   comp={cid:3d} tris={len(ct):3d} oldY=[{lo[1]:.2f}..{hi[1]:.2f}] -> newY=[{cv[:,1].min():.2f}..{cv[:,1].max():.2f}] newZ=[{cv[:,2].min():.2f}..{cv[:,2].max():.2f}]")

        # 3b. Horizontal ceiling pipe running along East wall at Z=-2.38 (Y=19.521..19.641):
        #     Keep original ceiling pipe and extend ONE razor-straight same-height horizontal conduit
        #     at the EXACT same Y=19.521..19.641 from corner (Z=-1.803) to directly above lever box (Z=DST_ORIGIN[2]-0.06=-3.41)
        #     so there is ZERO stair-step kink (Image 1 clean 90-degree L-path)!
        elif lo[0] > 17.50 and hi[0] < 19.70 and lo[1] > 19.30 and hi[2] < -2.10 and lo[2] > -2.70:
            out_v.append(cv); out_n.append(cn); out_uv.append(cuv); out_t.append(ct + v_off); v_off += len(cv)
            x0, x1, y0, y1, z0, z1 = 19.459, 19.580, 19.521, 19.641, DST_ORIGIN[2] - 0.06, -1.803
            bv, bn, bu, bt = [], [], [], []
            faces = [
                ([(x0,y0,z0),(x0,y1,z0),(x0,y1,z1),(x0,y0,z1)], (-1,0,0)),
                ([(x1,y0,z1),(x1,y1,z1),(x1,y1,z0),(x1,y0,z0)], (1,0,0)),
                ([(x0,y0,z1),(x1,y0,z1),(x1,y0,z0),(x0,y0,z0)], (0,-1,0)),
                ([(x0,y1,z0),(x1,y1,z0),(x1,y1,z1),(x0,y1,z1)], (0,1,0)),
                ([(x1,y0,z0),(x0,y0,z0),(x0,y1,z0),(x1,y1,z0)], (0,0,-1)),
                ([(x0,y0,z1),(x1,y0,z1),(x1,y1,z1),(x0,y1,z1)], (0,0,1)),
            ]
            sample_uv = cuv[0]
            for fquad, fnrm in faces:
                b = len(bv)
                for p in fquad:
                    bv.append(p); bn.append(fnrm); bu.append(sample_uv)
                bt.extend([[b, b+1, b+2], [b, b+2, b+3]])
            bv = np.array(bv, dtype=np.float64); bn = np.array(bn, dtype=np.float64); bu = np.array(bu, dtype=np.float64); bt = np.array(bt, dtype=np.int64)
            if avg_dot(bv, bn, bt) < 0:
                bt = bt[:, [0, 2, 1]]
            out_v.append(bv); out_n.append(bn); out_uv.append(bu); out_t.append(bt + v_off); v_off += len(bv)
            print(f"  BRIDGE   comp={cid:3d} extended East ceiling pipe flush at Y={y0:.3f}..{y1:.3f}, Z={z0:.3f}..{z1:.3f}")
            continue

        else:
            print(f"  KEEP     comp={cid:3d} tris={len(ct):3d} lo={lo.round(3)} hi={hi.round(3)}")

        out_v.append(cv)
        out_n.append(cn)
        out_uv.append(cuv)
        out_t.append(ct + v_off)
        v_off += len(cv)

    w_v = np.concatenate(out_v, axis=0)
    w_n = np.concatenate(out_n, axis=0)
    w_uv = np.concatenate(out_uv, axis=0)
    w_t = np.concatenate(out_t, axis=0)

    # Convert world vertices & normals back into LockMotor's exact LOCAL coordinate space!
    loc_v = (M_inv[:3, :3] @ w_v.T).T + M_inv[:3, 3]
    loc_n = (N_to_local @ w_n.T).T
    loc_n = loc_n / np.maximum(np.linalg.norm(loc_n, axis=1, keepdims=True), 1e-8)

    dot = avg_dot(loc_v, loc_n, w_t)
    if dot < 0:
        w_t = w_t[:, [0, 2, 1]]
        dot = avg_dot(loc_v, loc_n, w_t)
    print(f"Final LockMotor local mesh: verts={len(loc_v)}, tris={len(w_t)}, winding_dot={dot:.3f}")

    # Verify world roundtrip bounds
    rt_w = (M[:3, :3] @ loc_v.T).T + M[:3, 3]
    print(f"World roundtrip bounds: lo={rt_w.min(0).round(3)}, hi={rt_w.max(0).round(3)} (maxX <= 19.65? {rt_w[:,0].max() <= 19.65})")
    assert rt_w[:, 0].max() <= 19.65, f"Backyard leak! maxX={rt_w[:,0].max()}"

    OUT_PATH.parent.mkdir(parents=True, exist_ok=True)
    with OUT_PATH.open("wb") as f:
        f.write(b"MIELOK01")
        f.write(struct.pack("<7f", *SRC_ORIGIN, *DST_ORIGIN, ROT_Y_DEG))
        f.write(struct.pack("<ii", len(loc_v), 1))
        f.write(loc_v.astype("<f4").tobytes())
        f.write(loc_n.astype("<f4").tobytes())
        f.write(w_uv.astype("<f4").tobytes())
        idx = w_t.flatten().astype("<i4")
        f.write(struct.pack("<i", len(idx)))
        f.write(idx.tobytes())
    print(f"  => Wrote {OUT_PATH.name} ({OUT_PATH.stat().st_size} bytes)")


if __name__ == "__main__":
    main()
