"""Export native MiSide level21 assets for:
1. Bathroom Toilet (rid=7997, mat 'Toilet') + tight BoxColliders -> build/miside-bathroom-toilet.bin (MIBTOL01)
2. Bathroom Mirrors (rid=8114 'BathroomSink' + rid=8079 'MonitorGlass 3', pair over both sinks) -> build/miside-bathroom-mirror.bin (MIBMIR01)
3. Backyard-Door Dining Table (scaled Mila kitchen table) + 4 Mila Dining Chairs (rid=8127, mat 'Kitchen TableChairs') + tight BoxColliders -> build/miside-backyard-dining.bin (MIBDIN01)
"""
import struct
import sys
from pathlib import Path
import numpy as np

sys.path.insert(0, str(Path(__file__).resolve().parent))
from mslib import Scene

BUILD = Path(r"F:\Granny\ModFixes\MiSide\build")
LEVEL21 = r"F:\SteamLibrary\steamapps\common\MiSide\MiSideFull_Data\level21"


def avg_dot(verts, nrm, tris):
    a, b, c = verts[tris[:, 0]], verts[tris[:, 1]], verts[tris[:, 2]]
    fn = np.cross(b - a, c - a)
    fn_len = np.linalg.norm(fn, axis=1, keepdims=True)
    valid = fn_len[:, 0] > 1e-10
    fn = fn[valid] / fn_len[valid]
    vn = nrm[tris[valid]].mean(axis=1)
    vn = vn / (np.linalg.norm(vn, axis=1, keepdims=True) + 1e-10)
    return float(np.mean(np.sum(fn * vn, axis=1)))


def pack_parts(parts):
    verts, nrms, uvs, sub_indices = [], [], [], []
    offset = 0
    for p, n, u, idx in parts:
        verts.append(p)
        nrms.append(n)
        uvs.append(u)
        sub_indices.append((idx + offset).flatten().astype("<i4"))
        offset += len(p)
    return (
        np.concatenate(verts, axis=0).astype("<f4"),
        np.concatenate(nrms, axis=0).astype("<f4"),
        np.concatenate(uvs, axis=0).astype("<f4"),
        sub_indices,
    )


def merge_same_material(parts):
    verts, nrms, uvs, tris = [], [], [], []
    offset = 0
    for p, n, u, idx in parts:
        verts.append(p)
        nrms.append(n)
        uvs.append(u)
        tris.append(idx + offset)
        offset += len(p)
    return (
        np.concatenate(verts, axis=0).astype("<f4"),
        np.concatenate(nrms, axis=0).astype("<f4"),
        np.concatenate(uvs, axis=0).astype("<f4"),
        np.concatenate(tris, axis=0).astype("<i4"),
    )


def write_bin_with_colliders(out_path: Path, magic: bytes, entry, colliders):
    all_v, all_n, all_uv, subs = entry
    with out_path.open("wb") as f:
        f.write(magic)
        f.write(struct.pack("<ii", len(all_v), len(subs)))
        f.write(all_v.tobytes())
        f.write(all_n.tobytes())
        f.write(all_uv.tobytes())
        for s in subs:
            f.write(struct.pack("<i", len(s)))
            f.write(s.tobytes())
        if colliders is not None:
            f.write(struct.pack("<i", len(colliders)))
            for center, size in colliders:
                f.write(struct.pack("<6f", float(center[0]), float(center[1]), float(center[2]),
                                           float(size[0]), float(size[1]), float(size[2])))
    print(f"Wrote {out_path.name}: verts={len(all_v)} sub_tris={[len(s)//3 for s in subs]} colliders={0 if colliders is None else len(colliders)}")


def export_bathroom_toilet(scene: Scene):
    """Mila's Toilet (rid=7997) in Granny's bathroom at north wall z=13.78, center x=9.58, floor y=20.10, facing -Z."""
    m = scene.mesh(7997)
    v, n, uv, tris = m["verts"], m["nrm"], m["uv"], m["subs"][0].copy()
    lo, hi = v.min(0), v.max(0)
    S = 2.65
    cx = 0.5 * (lo[0] + hi[0])
    pos = np.stack([
        9.58 + (v[:, 0] - cx) * S,
        20.10 + (v[:, 1] - lo[1]) * S,
        13.78 + (v[:, 2] - hi[2]) * S,
    ], axis=1)
    nrm = n / np.maximum(np.linalg.norm(n, axis=1, keepdims=True), 1e-8)
    dot = avg_dot(pos, nrm, tris)
    assert dot > 0.80, f"Toilet dot={dot:.3f}"
    plo, phi = pos.min(0), pos.max(0)
    psz = phi - plo
    print(f"  Toilet world: tris={len(tris)} dot={dot:.3f} lo={plo.round(3)} hi={phi.round(3)} sz={psz.round(3)}")

    # Tight 2-box hitbox: bowl/pedestal lower body + rear cistern tank
    bowl_lo = np.array([plo[0] + 0.04, plo[1], plo[2] + 0.05])
    bowl_hi = np.array([phi[0] - 0.04, plo[1] + psz[1] * 0.44, phi[2] - 0.02])
    tank_lo = np.array([plo[0] + 0.02, plo[1] + psz[1] * 0.38, phi[2] - psz[2] * 0.34])
    tank_hi = np.array([phi[0] - 0.02, phi[1], phi[2]])
    colliders = [
        (0.5 * (bowl_lo + bowl_hi), bowl_hi - bowl_lo),
        (0.5 * (tank_lo + tank_hi), tank_hi - tank_lo),
    ]
    write_bin_with_colliders(BUILD / "miside-bathroom-toilet.bin", b"MIBTOL01", pack_parts([(pos, nrm, uv, tris)]), colliders)


def export_bathroom_mirrors(scene: Scene):
    """Pair of Mila Bathroom SinkMirrors (rid=8114 BathroomSink + rid=8079 MonitorGlass 3) mounted on
    Granny's west bathroom wall (x=6.43, facing +X) centered neatly over both sinks (z=4.84 and z=7.51)."""
    mf = scene.mesh(8114)
    mg = scene.mesh(8079)
    lo = mf["verts"].min(0)
    hi = mf["verts"].max(0)
    cx = 0.5 * (lo[0] + hi[0])
    S = 2.45  # height 0.851 * 2.45 = 2.085 (matches Granny mirror 2.03!), width 0.671 * 2.45 = 1.644 each

    # Proper 90 deg Y rotation: MiSide +Z (front) -> Granny +X; MiSide +X (width) -> Granny -Z; +Y -> +Y (det = +1)
    def map_mirror(m, tris, z_center, label):
        v, n, uv = m["verts"], m["nrm"], m["uv"]
        pos = np.stack([
            6.43 + (v[:, 2] - lo[2]) * S,
            23.30 + (v[:, 1] - lo[1]) * S,
            z_center - (v[:, 0] - cx) * S,
        ], axis=1)
        nrm = np.stack([n[:, 2], n[:, 1], -n[:, 0]], axis=1)
        nrm = nrm / np.maximum(np.linalg.norm(nrm, axis=1, keepdims=True), 1e-8)
        t = tris.copy()
        dot = avg_dot(pos, nrm, t)
        if dot < 0:
            t = t[:, [0, 2, 1]]
            dot = avg_dot(pos, nrm, t)
        assert dot > 0.75, f"Mirror {label} dot={dot:.3f}"
        return pos, nrm, uv, t

    frames, glasses = [], []
    for idx, zc in enumerate((4.84, 7.51), start=1):
        frames.append(map_mirror(mf, mf["subs"][0], zc, f"frame{idx}"))
        glasses.append(map_mirror(mg, mg["subs"][0], zc, f"glass{idx}"))

    f_merged = merge_same_material(frames)
    g_merged = merge_same_material(glasses)
    print(f"  Mirrors world: frame lo={f_merged[0].min(0).round(3)} hi={f_merged[0].max(0).round(3)}")
    write_bin_with_colliders(BUILD / "miside-bathroom-mirror.bin", b"MIBMIR01", pack_parts([f_merged, g_merged]), None)


def export_backyard_dining(scene: Scene):
    """Backyard-door oval dining table replaced by Mila's kitchen table (sub0 of miside-kitchen-table.bin,
    rotated 90 deg and scaled to Granny's exact oval dining table bounds X=[7.54..15.94], Y=[13.27..15.65], Z=[-9.94..-5.50])
    + 4 Mila dining chairs (rid=8127 Kitchen Chair 1, uniform scale 2.95) + tight BoxColliders."""
    # 1. Load clean table+tablecloth submesh (sub0) from miside-kitchen-table.bin
    with (BUILD / "miside-kitchen-table.bin").open("rb") as f:
        assert f.read(8) == b"MIKTBL01"
        vc, sc = struct.unpack("<ii", f.read(8))
        kt_v = np.frombuffer(f.read(vc * 12), dtype="<f4").reshape(-1, 3).copy()
        kt_n = np.frombuffer(f.read(vc * 12), dtype="<f4").reshape(-1, 3).copy()
        kt_uv = np.frombuffer(f.read(vc * 8), dtype="<f4").reshape(-1, 2).copy()
        ic0 = struct.unpack("<i", f.read(4))[0]
        kt_t0 = np.frombuffer(f.read(ic0 * 4), dtype="<i4").reshape(-1, 3).copy()

    used = np.unique(kt_t0)
    remap = -np.ones(len(kt_v), dtype=np.int32)
    remap[used] = np.arange(len(used), dtype=np.int32)
    tv, tn, tuv = kt_v[used], kt_n[used], kt_uv[used]
    tt = remap[kt_t0]

    # Kitchen table currently spans X=[10.578..13.680] (3.102 short), Y=[13.316..15.473] (2.157), Z=[5.048..9.962] (4.914 long).
    # Rotate +90 deg around Y (proper rotation: +Z -> +X, +X -> -Z, +Y -> +Y, det = +1) so long axis aligns along X!
    tlo, thi = tv.min(0), tv.max(0)
    tcx, tcz = 0.5 * (tlo[0] + thi[0]), 0.5 * (tlo[2] + thi[2])
    sx = 8.40 / (thi[2] - tlo[2])   # exact match to Granny oval table X width (8.39)
    sy = 2.38 / (thi[1] - tlo[1])   # exact match to Granny oval table height (13.27 -> 15.65)
    sz = 4.44 / (thi[0] - tlo[0])   # exact match to Granny oval table Z depth (4.44)

    table_pos = np.stack([
        11.74 + (tv[:, 2] - tcz) * sx,
        13.27 + (tv[:, 1] - tlo[1]) * sy,
        -7.72 - (tv[:, 0] - tcx) * sz,
    ], axis=1)
    table_nrm = np.stack([tn[:, 2] / sx, tn[:, 1] / sy, -tn[:, 0] / sz], axis=1)
    table_nrm = table_nrm / np.maximum(np.linalg.norm(table_nrm, axis=1, keepdims=True), 1e-8)
    dot = avg_dot(table_pos, table_nrm, tt)
    assert dot > 0.75, f"Dining table dot={dot:.3f}"
    print(f"  Dining table world: tris={len(tt)} dot={dot:.3f} lo={table_pos.min(0).round(3)} hi={table_pos.max(0).round(3)}")

    parts = [(table_pos, table_nrm, tuv, tt)]
    colliders = []
    # Table colliders: full tabletop + apron slab + 4 corner legs (tight, accurate!)
    colliders.append((np.array([11.74, 15.44, -7.72]), np.array([8.34, 0.42, 4.38])))
    for lx in (7.86, 15.62):
        for lz in (-9.62, -5.82):
            colliders.append((np.array([lx, 14.32, lz]), np.array([0.38, 2.10, 0.38])))

    # 2. Four Mila dining chairs (rid=8127 Kitchen Chair 1, backrest at -X -> seat faces +X)
    cm = scene.mesh(8127)
    cv, cn, cuv, ct = cm["verts"], cm["nrm"], cm["uv"], cm["subs"][0].copy()
    clo, chi = cv.min(0), cv.max(0)
    ccx, ccz = 0.5 * (clo[0] + chi[0]), 0.5 * (clo[2] + chi[2])
    S_ch = 2.95

    # Chair placements: (world_x, world_z, face_plus_z)
    # Facing +Z: MiSide +X (front) -> Granny +Z, MiSide +Z -> Granny -X, +Y -> +Y (det = +1)
    # Facing -Z: MiSide +X (front) -> Granny -Z, MiSide +Z -> Granny +X, +Y -> +Y (det = +1)
    chair_slots = [
        (10.29, -9.90, True),
        (13.24, -9.90, True),
        (10.35, -5.54, False),
        (13.34, -5.54, False),
    ]
    for ci, (wx, wz, face_pos_z) in enumerate(chair_slots, start=1):
        dx = (cv[:, 0] - ccx) * S_ch
        dy = (cv[:, 1] - clo[1]) * S_ch
        dz = (cv[:, 2] - ccz) * S_ch
        if face_pos_z:
            cpos = np.stack([wx - dz, 13.27 + dy, wz + dx], axis=1)
            cnrm = np.stack([-cn[:, 2], cn[:, 1], cn[:, 0]], axis=1)
        else:
            cpos = np.stack([wx + dz, 13.27 + dy, wz - dx], axis=1)
            cnrm = np.stack([cn[:, 2], cn[:, 1], -cn[:, 0]], axis=1)
        cnrm = cnrm / np.maximum(np.linalg.norm(cnrm, axis=1, keepdims=True), 1e-8)
        cdot = avg_dot(cpos, cnrm, ct)
        assert cdot > 0.75, f"Chair {ci} dot={cdot:.3f}"
        parts.append((cpos, cnrm, cuv, ct))

        c_lo, c_hi = cpos.min(0), cpos.max(0)
        c_sz = c_hi - c_lo
        # Lower seat + legs box + upper backrest box
        seat_lo = np.array([c_lo[0] + 0.05, c_lo[1], c_lo[2] + 0.05])
        seat_hi = np.array([c_hi[0] - 0.05, c_lo[1] + c_sz[1] * 0.50, c_hi[2] - 0.05])
        if face_pos_z:
            back_lo = np.array([c_lo[0] + 0.05, c_lo[1] + c_sz[1] * 0.48, c_lo[2]])
            back_hi = np.array([c_hi[0] - 0.05, c_hi[1], c_lo[2] + 0.30])
        else:
            back_lo = np.array([c_lo[0] + 0.05, c_lo[1] + c_sz[1] * 0.48, c_hi[2] - 0.30])
            back_hi = np.array([c_hi[0] - 0.05, c_hi[1], c_hi[2]])
        colliders.append((0.5 * (seat_lo + seat_hi), seat_hi - seat_lo))
        colliders.append((0.5 * (back_lo + back_hi), back_hi - back_lo))
        print(f"  Chair {ci}: dot={cdot:.3f} lo={c_lo.round(2)} hi={c_hi.round(2)}")

    merged = merge_same_material(parts)
    write_bin_with_colliders(BUILD / "miside-backyard-dining.bin", b"MIBDIN01", pack_parts([merged]), colliders)


def main():
    scene = Scene(LEVEL21)
    export_bathroom_toilet(scene)
    export_bathroom_mirrors(scene)
    export_backyard_dining(scene)


if __name__ == "__main__":
    main()
