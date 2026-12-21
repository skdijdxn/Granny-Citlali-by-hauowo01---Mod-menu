import struct
import sys
from pathlib import Path

import numpy as np
from PIL import Image
from UnityPy.helpers.MeshHelper import MeshHandler

sys.path.insert(0, ".")
from mslib import Scene, world_mat

BUILD = Path(r"F:\Granny\ModFixes\MiSide\build")
LEVEL21 = r"F:\SteamLibrary\steamapps\common\MiSide\MiSideFull_Data\level21"


def avg_dot(verts, nrm, tris):
    a, b, c = verts[tris[:, 0]], verts[tris[:, 1]], verts[tris[:, 2]]
    fn = np.cross(b - a, c - a)
    fn_len = np.linalg.norm(fn, axis=1, keepdims=True)
    valid = (fn_len[:, 0] > 1e-10)
    fn = fn[valid] / fn_len[valid]
    vn = nrm[tris[valid]].mean(axis=1)
    vn_len = np.linalg.norm(vn, axis=1, keepdims=True)
    vn = vn / (vn_len + 1e-10)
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


def write_single_mesh_bin(out_path: Path, magic: bytes, entry):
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
    print("Wrote", out_path, "verts=", len(all_v), "sub tris=", [len(s) // 3 for s in subs])


def export_kitchen_window(scene):
    w = scene.mesh(8200)
    q = scene.mesh(8194)
    c = scene.mesh(8216)

    sub0_tris = w["subs"][0]
    sub1_tris = w["subs"][1]
    t0 = sub0_tris[w["verts"][sub0_tris].mean(axis=1)[:, 2] < -2.0]
    t1 = sub1_tris[w["verts"][sub1_tris].mean(axis=1)[:, 2] < -2.0]

    q_copy = {
        "verts": q["verts"].copy(),
        "nrm": q["nrm"].copy(),
        "uv": q["uv"].copy(),
        "subs": q["subs"],
    }
    q_copy["verts"][:, 0] = np.clip(q_copy["verts"][:, 0], 8.355, 9.300)
    q_copy["verts"][:, 1] = np.clip(q_copy["verts"][:, 1], 1.225, 2.585)
    q_copy["verts"][:, 2] = -3.180

    x0, y0, z0 = 8.82915, 1.9053, -3.0000
    sx = 3.534 / 0.9527
    sy = 2.737 / 1.3668
    sz_recess = 3.2
    sz_front = sy

    def map_part(m, tris, label):
        used = np.unique(tris)
        remap = -np.ones(len(m["verts"]), dtype=np.int32)
        remap[used] = np.arange(len(used), dtype=np.int32)
        v = m["verts"][used]
        n = m["nrm"][used]
        recess = v[:, 2] < z0
        sz = np.where(recess, sz_recess, sz_front)
        pos = np.stack([
            (v[:, 0] - x0) * sx,
            (v[:, 1] - y0) * sy,
            (v[:, 2] - z0) * sz,
        ], axis=1)
        nrm = np.stack([n[:, 0] / sx, n[:, 1] / sy, n[:, 2] / sz], axis=1)
        nrm = nrm / np.maximum(np.linalg.norm(nrm, axis=1, keepdims=True), 1e-8)
        out_t = remap[tris]
        dot = avg_dot(pos, nrm, out_t)
        assert dot > 0.85, f"Kitchen window {label} dot={dot:.3f} <= 0.85"
        print(f"  kitchen {label} dot(fn, vn) = {dot:.3f} tris = {len(out_t)}")
        return pos, nrm, m["uv"][used], out_t

    entry = pack_parts([
        map_part(w, t0, "frame"),
        map_part(w, t1, "glass"),
        map_part(q_copy, q_copy["subs"][0], "backdrop"),
        map_part(c, c["subs"][0], "blinds"),
    ])
    write_single_mesh_bin(BUILD / "miside-kitchen-window.bin", b"MIWIN003", entry)


def export_hall_window(scene):
    w = scene.mesh(8150)
    q = scene.mesh(8154)
    c = scene.mesh(8135)

    q_copy = {
        "verts": q["verts"].copy(),
        "nrm": q["nrm"].copy(),
        "uv": q["uv"].copy(),
        "subs": q["subs"],
    }
    q_copy["verts"][:, 0] = np.clip(q_copy["verts"][:, 0], -2.085, -1.060)
    q_copy["verts"][:, 1] = np.clip(q_copy["verts"][:, 1], 0.790, 2.610)
    q_copy["verts"][:, 2] = -4.370

    x0, y0, z0 = -1.57305, 1.7008, -4.0000
    hw = 0.51875
    sx = 3.534 / 1.0375
    sy = 2.737 / 1.8378
    sz_recess = 2.2
    sz_front = sy

    def map_part(m, tris, label, piecewise_x=False):
        used = np.unique(tris)
        remap = -np.ones(len(m["verts"]), dtype=np.int32)
        remap[used] = np.arange(len(used), dtype=np.int32)
        v = m["verts"][used]
        n = m["nrm"][used]
        dx = v[:, 0] - x0
        if piecewise_x:
            inside_x = np.abs(dx) <= hw
            px = np.where(inside_x, dx * sx, np.sign(dx) * (hw * sx + (np.abs(dx) - hw) * sy))
            sx_eff = np.where(inside_x, sx, sy)
        else:
            px = dx * sx
            sx_eff = sx
        recess = v[:, 2] < z0
        sz = np.where(recess, sz_recess, sz_front)
        pos = np.stack([px, (v[:, 1] - y0) * sy, (v[:, 2] - z0) * sz], axis=1)
        nrm = np.stack([n[:, 0] / sx_eff, n[:, 1] / sy, n[:, 2] / sz], axis=1)
        nrm = nrm / np.maximum(np.linalg.norm(nrm, axis=1, keepdims=True), 1e-8)
        out_t = remap[tris]
        dot = avg_dot(pos, nrm, out_t)
        assert dot > 0.85, f"Hall window {label} dot={dot:.3f} <= 0.85"
        print(f"  hall {label} dot(fn, vn) = {dot:.3f} tris = {len(out_t)}")
        return pos, nrm, m["uv"][used], out_t

    entry = pack_parts([
        map_part(w, w["subs"][0], "frame"),
        map_part(w, w["subs"][1], "glass"),
        map_part(q_copy, q_copy["subs"][0], "backdrop"),
        map_part(c, c["subs"][0], "curtains", piecewise_x=True),
        map_part(c, c["subs"][1], "tulle", piecewise_x=True),
    ])
    write_single_mesh_bin(BUILD / "miside-hall-window.bin", b"MIHWIN01", entry)


def export_kitchen_table(scene):
    pivot = np.array([7.7584, 0.0, 3.0431])
    dst_pivot = np.array([12.129, 13.316, 7.505])
    scales = np.array([2.0, 2.6, 2.0])
    book_origin = np.array([pivot[0], 0.8291, pivot[2]])
    book_dst = np.array([dst_pivot[0], 0.8291 * 2.6 + dst_pivot[1], dst_pivot[2]])
    book_scales = np.array([2.0, 2.0, 2.0])

    def map_submesh(verts, nrm, uv, tris, src_o, dst_o, sc, label):
        used = np.unique(tris)
        remap = -np.ones(len(verts), dtype=np.int32)
        remap[used] = np.arange(len(used), dtype=np.int32)
        pos = (verts[used] - src_o) * sc + dst_o
        vn = nrm[used] / sc
        vn = vn / np.maximum(np.linalg.norm(vn, axis=1, keepdims=True), 1e-8)
        out_t = remap[tris]
        dot = avg_dot(pos, vn, out_t)
        assert dot > 0.85, f"Kitchen {label} dot={dot:.3f} <= 0.85"
        print(f"  kitchen {label} dot={dot:.3f} bounds={np.round(pos.min(0), 3)}..{np.round(pos.max(0), 3)}")
        return pos, vn, uv[used], out_t

    def merge_group(parts, label):
        gv, gn, gu, gsubs = pack_parts(parts)
        gi = np.concatenate(gsubs).reshape(-1, 3)
        print(f"  kitchen {label} group verts={len(gv)} tris={len(gi)}")
        return gv, gn, gu, gi

    t = scene.mesh(8017)
    table_part = map_submesh(t["verts"], t["nrm"], t["uv"], t["subs"][0], pivot, dst_pivot, scales, "table")

    smr = scene.objs[10954].read()
    mo = smr.m_Mesh.deref()
    h = MeshHandler(mo.read())
    h.process()
    sv = np.array(h.m_Vertices, dtype=np.float64)
    sn = np.array(h.m_Normals, dtype=np.float64)[:, :3]
    su = np.array(h.m_UV0, dtype=np.float64)[:, :2]
    st = np.array(h.get_triangles()[0], dtype=np.int64).reshape(-1, 3)
    m_smr = world_mat(scene.tf[smr.m_GameObject.path_id])
    sv = (m_smr[:3, :3] @ sv.T).T + m_smr[:3, 3]
    sn = (np.linalg.inv(m_smr[:3, :3]).T @ sn.T).T
    cloth_part = map_submesh(sv, sn, su, st, pivot, dst_pivot, scales, "tablecloth")

    def map_books(rids, label):
        parts = []
        for rid in rids:
            bm = scene.mesh(rid)
            parts.append(map_submesh(bm["verts"], bm["nrm"], bm["uv"], bm["subs"][0], book_origin, book_dst, book_scales, f"Book {rid}"))
        return merge_group(parts, label)

    entry = pack_parts([
        merge_group([table_part, cloth_part], "table+cloth"),
        map_books([7927, 7932], "Books 1"),
        map_books([7919, 7939], "Books 4"),
    ])
    write_single_mesh_bin(BUILD / "miside-kitchen-table.bin", b"MIKTBL01", entry)


def export_sofa_chair(scene):
    _, r, _, _ = scene.info(7895)
    mo = scene.filters[r.m_GameObject.path_id].m_Mesh.deref()
    h = MeshHandler(mo.read())
    h.process()
    lv = np.array(h.m_Vertices, dtype=np.float64)
    ln = np.array(h.m_Normals, dtype=np.float64)[:, :3]
    lu = np.array(h.m_UV0, dtype=np.float64)[:, :2]
    lsubs = [np.array(t, dtype=np.int64).reshape(-1, 3) for t in h.get_triangles()]

    local_pivot = np.array([0.0, -0.01625, -0.0016])
    local_scale = np.array([2.25, 2.25, 2.18])
    placements = [
        ("SW_Corner", np.array([-18.866, 13.250, 0.379]), np.array([0.741207, 0.0, 0.671277])),
        ("Living_Room", np.array([-11.556, 13.250, -8.732]), np.array([-0.857017, 0.0, 0.515288])),
    ]

    sub_groups = [[], []]
    for label, center, fwd in placements:
        fwd = fwd / np.linalg.norm(fwd)
        rot = np.array([
            [-fwd[2], fwd[0], 0.0],
            [0.0, 0.0, 1.0],
            [fwd[0], fwd[2], 0.0],
        ])
        inv_rs_t = np.linalg.inv(rot @ np.diag(local_scale)).T
        for si in range(2):
            tris = lsubs[si]
            used = np.unique(tris)
            remap = -np.ones(len(lv), dtype=np.int32)
            remap[used] = np.arange(len(used), dtype=np.int32)
            v_scaled = (lv[used] - local_pivot) * local_scale
            pos = (rot @ v_scaled.T).T + center
            vn = (inv_rs_t @ ln[used].T).T
            vn = vn / np.maximum(np.linalg.norm(vn, axis=1, keepdims=True), 1e-8)
            out_t = remap[tris]
            dot = avg_dot(pos, vn, out_t)
            assert dot > 0.90, f"SofaChair {label} sub {si} dot={dot:.3f} <= 0.90"
            sub_groups[si].append((pos, vn, lu[used], out_t))

    merged_subs = []
    for si, parts in enumerate(sub_groups):
        gv, gn, gu, gsubs = pack_parts(parts)
        merged_subs.append((gv, gn, gu, np.concatenate(gsubs).reshape(-1, 3)))
        print(f"  sofa chair sub {si} verts={len(gv)} tris={len(merged_subs[-1][3])}")

    entry = pack_parts(merged_subs)
    write_single_mesh_bin(BUILD / "miside-sofa-chair.bin", b"MISCHR01", entry)


def export_door(scene):
    d = scene.mesh(7480)
    h = scene.mesh(8274)
    door_min, door_max = scene.bounds(d)
    door_size = door_max - door_min
    print("Mila door bounds:", np.round(door_min, 3), np.round(door_max, 3))

    def map_part(m, tris):
        used = np.unique(tris)
        remap = -np.ones(len(m["verts"]), dtype=np.int32)
        remap[used] = np.arange(len(used), dtype=np.int32)
        v = m["verts"][used]
        n = m["nrm"][used]
        pos = np.stack([
            (v[:, 2] - door_min[2]) / door_size[2],
            (v[:, 1] - door_min[1]) / door_size[1],
            (v[:, 0] - door_min[0]) / door_size[0],
        ], axis=1)
        nrm = np.stack([n[:, 2], n[:, 1], n[:, 0]], axis=1)
        nrm = nrm / np.maximum(np.linalg.norm(nrm, axis=1, keepdims=True), 1e-8)
        uv = m["uv"][used]
        out_t = remap[tris]
        dot = avg_dot(pos, nrm, out_t)
        if dot < 0:
            out_t = out_t[:, [0, 2, 1]]
            dot = avg_dot(pos, nrm, out_t)
        assert dot > 0.5, f"Unexpected negative door winding dot={dot}"
        print("  door part dot(fn, vn) =", round(dot, 3), "tris =", len(out_t))
        return pos, nrm, uv, out_t

    p0, n0, u0, idx0 = map_part(d, d["subs"][0])
    p1, n1, u1, idx1 = map_part(h, h["subs"][0])
    off1 = len(p0)
    all_v = np.concatenate([p0, p1], axis=0).astype("<f4")
    all_n = np.concatenate([n0, n1], axis=0).astype("<f4")
    all_uv = np.concatenate([u0, u1], axis=0).astype("<f4")
    all_i = np.concatenate([idx0.flatten(), (idx1 + off1).flatten()]).astype("<i4")

    out = BUILD / "miside-door.bin"
    with out.open("wb") as f:
        f.write(b"MIDOR001")
        f.write(struct.pack("<ii", len(all_v), len(all_i)))
        f.write(all_v.tobytes())
        f.write(all_n.tobytes())
        f.write(all_uv.tobytes())
        f.write(all_i.tobytes())
    print("Wrote", out, "verts=", len(all_v), "tris=", len(all_i) // 3)


def export_kitchen_ceiling_texture():
    src = BUILD / "environment-sharedassets4-252.png"
    im = Image.open(src)
    assert im.size == (2048, 2048), f"Unexpected texture size {im.size}"
    # Unity UV (u in [0.762, 0.988], v in [0.262, 0.488]) -> top-down image pixels
    crop = im.crop((1561, 1049, 2023, 1511)).resize((512, 512), Image.Resampling.LANCZOS)
    out = BUILD / "miside-kitchen-ceiling.png"
    crop.save(out)
    print("Wrote", out, crop.size)


def export_bedroom_window(scene):
    x0 = -7.6498
    y0 = 1.70945
    z0 = -4.0000
    sx = 3.534 / 1.9312
    sy = 2.736 / 1.6801
    sz = sy

    w = scene.mesh(7482)
    q = scene.mesh(8335)
    c = scene.mesh(8066)
    fan = scene.mesh(7981)
    ps = scene.mesh(8124)     # PlugsSocketsBedroom: sub0=PlugsSockets, sub1=Wires
    sock1 = scene.mesh(7485)  # Socket 1 mounted below windowsill
    plant = scene.mesh(8313)
    staff = scene.mesh(8305)
    teddy = scene.mesh(8332)

    def make_wire_tube(ctrl_pts, radius=0.0075, segs=8):
        """Smooth black power-cord tube in MiSide world space with outward normals & UV=(0.5, 0.5)."""
        pts = np.asarray(ctrl_pts, dtype=np.float64)
        # Subdivide Catmull-Rom / quadratic B-spline for smooth drape
        samples = []
        for i in range(len(pts) - 1):
            p0 = pts[max(0, i - 1)]
            p1 = pts[i]
            p2 = pts[i + 1]
            p3 = pts[min(len(pts) - 1, i + 2)]
            steps = 6
            for s in range(steps):
                t = s / steps
                t2, t3 = t * t, t * t * t
                pos = 0.5 * ((2 * p1) + (-p0 + p2) * t + (2 * p0 - 5 * p1 + 4 * p2 - p3) * t2 + (-p0 + 3 * p1 - 3 * p2 + p3) * t3)
                samples.append(pos)
        samples.append(pts[-1])
        samples = np.asarray(samples, dtype=np.float64)
        n_ring = len(samples)
        verts, nrms, uvs, tris = [], [], [], []
        prev_u = None
        for i in range(n_ring):
            if i == 0:
                tang = samples[1] - samples[0]
            elif i == n_ring - 1:
                tang = samples[-1] - samples[-2]
            else:
                tang = samples[i + 1] - samples[i - 1]
            tang = tang / max(np.linalg.norm(tang), 1e-9)
            if prev_u is None:
                ref = np.array([0.0, 1.0, 0.0]) if abs(tang[1]) < 0.9 else np.array([1.0, 0.0, 0.0])
                u_vec = np.cross(tang, ref)
                u_vec /= max(np.linalg.norm(u_vec), 1e-9)
            else:
                u_vec = prev_u - tang * np.dot(prev_u, tang)
                u_vec /= max(np.linalg.norm(u_vec), 1e-9)
            v_vec = np.cross(tang, u_vec)
            prev_u = u_vec
            for j in range(segs):
                ang = 2.0 * np.pi * j / segs
                radial = np.cos(ang) * u_vec + np.sin(ang) * v_vec
                verts.append(samples[i] + radial * radius)
                nrms.append(radial)
                uvs.append([0.5, 0.5])
        for i in range(n_ring - 1):
            r0 = i * segs
            r1 = (i + 1) * segs
            for j in range(segs):
                jn = (j + 1) % segs
                a, b, c0, d = r0 + j, r0 + jn, r1 + jn, r1 + j
                tris.append([a, d, c0])
                tris.append([a, c0, b])
        v_arr = np.asarray(verts, dtype=np.float64)
        n_arr = np.asarray(nrms, dtype=np.float64)
        u_arr = np.asarray(uvs, dtype=np.float64)
        t_arr = np.asarray(tris, dtype=np.int32)
        if avg_dot(v_arr, n_arr, t_arr) < 0:
            t_arr = t_arr[:, [0, 2, 1]]
        return {"verts": v_arr, "nrm": n_arr, "uv": u_arr, "subs": [t_arr]}

    # Select windowsill power strip + fan plug + wall plug in Socket 1 from PlugsSocketsBedroom sub0
    ps0_tris = ps["subs"][0]
    ps0_cen = ps["verts"][ps0_tris].mean(axis=1)
    # Keep power strip (y in [0.86,0.94]), fan plug #1 (z in [-4.26,-4.19]), and wall plug in Socket 1 (y < 0.55)
    keep_ps0 = (
        ((ps0_cen[:, 1] >= 0.86) & (ps0_cen[:, 1] <= 0.935)) |
        ((ps0_cen[:, 1] > 0.86) & (ps0_cen[:, 2] >= -4.26) & (ps0_cen[:, 2] <= -4.19)) |
        (ps0_cen[:, 1] < 0.55)
    )
    ps0_sel = ps0_tris[keep_ps0]

    # Select windowsill-to-Socket1 cord (comp 13: x in [-6.87,-6.70], y in [0.15,0.92]) from PlugsSocketsBedroom sub1
    ps1_tris = ps["subs"][1]
    ps1_cen = ps["verts"][ps1_tris].mean(axis=1)
    ps1_sel = ps1_tris[(ps1_cen[:, 0] >= -6.88) & (ps1_cen[:, 0] <= -6.70) & (ps1_cen[:, 1] >= 0.14) & (ps1_cen[:, 1] <= 0.92)]

    # Smooth cord from RoomFan back base (-7.04, 0.895, -4.29) across windowsill into fan plug (-6.812, 0.948, -4.224)
    fan_cord = make_wire_tube([
        [-7.040, 0.898, -4.295],
        [-6.965, 0.878, -4.315],
        [-6.890, 0.882, -4.285],
        [-6.835, 0.920, -4.245],
        [-6.812, 0.948, -4.224],
    ], radius=0.0065)

    q_copy = {
        "verts": q["verts"].copy(),
        "nrm": q["nrm"].copy(),
        "uv": q["uv"].copy(),
        "subs": q["subs"],
    }
    q_copy["verts"][:, 0] = np.clip(q_copy["verts"][:, 0], -8.610, -6.690)
    q_copy["verts"][:, 1] = np.clip(q_copy["verts"][:, 1], 0.875, 2.545)

    def map_submesh(m, tris, clamp_center=None):
        used = np.unique(tris)
        remap = -np.ones(len(m["verts"]), dtype=np.int32)
        remap[used] = np.arange(len(used), dtype=np.int32)
        v = m["verts"][used]
        n = m["nrm"][used]
        if clamp_center is None:
            pos = np.stack([
                (v[:, 0] - x0) * sx,
                (v[:, 1] - y0) * sy,
                (v[:, 2] - z0) * sz,
            ], axis=1)
            nrm = np.stack([n[:, 0] / sx, n[:, 1] / sy, n[:, 2] / sz], axis=1)
        else:
            cx = clamp_center
            pos = np.stack([
                (v[:, 0] - cx) * sy + (cx - x0) * sx,
                (v[:, 1] - y0) * sy,
                (v[:, 2] - z0) * sz,
            ], axis=1)
            nrm = n.copy()
        nrm = nrm / np.maximum(np.linalg.norm(nrm, axis=1, keepdims=True), 1e-8)
        uv = m["uv"][used]
        out_t = remap[tris]
        dot = avg_dot(pos, nrm, out_t)
        assert dot > 0.8, f"Bedroom window submesh dot={dot:.3f} <= 0.8"
        print("  bedroom part dot(fn, vn) =", round(dot, 3), "tris =", len(out_t))
        return pos, nrm, uv, out_t

    def pack_entry(parts):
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

    staff_tris = staff["subs"][0]
    stand_tris = staff_tris[staff_tris.max(axis=1) < 45100]

    # Merge windowsill power-strip cord (ps1_sel) + RoomFan-to-strip cord (fan_cord) into one Wires submesh
    p_w1, n_w1, u_w1, i_w1 = map_submesh(ps, ps1_sel, clamp_center=-7.1085)
    p_w2, n_w2, u_w2, i_w2 = map_submesh(fan_cord, fan_cord["subs"][0], clamp_center=-7.1085)
    w_all_v = np.concatenate([p_w1, p_w2], axis=0)
    w_all_n = np.concatenate([n_w1, n_w2], axis=0)
    w_all_u = np.concatenate([u_w1, u_w2], axis=0)
    w_all_i = np.concatenate([i_w1, i_w2 + len(p_w1)], axis=0)

    entries = [
        pack_entry([
            map_submesh(w, w["subs"][0]),
            map_submesh(w, w["subs"][1]),
            map_submesh(q_copy, q_copy["subs"][0]),
            map_submesh(c, c["subs"][0]),
        ]),
        pack_entry([
            map_submesh(fan, fan["subs"][0], clamp_center=-7.1085),
            map_submesh(ps, ps0_sel, clamp_center=-7.1085),
            (w_all_v, w_all_n, w_all_u, w_all_i),
            map_submesh(sock1, sock1["subs"][0], clamp_center=-7.1085),
        ]),
        pack_entry([
            map_submesh(plant, plant["subs"][0], clamp_center=-7.7700),
            map_submesh(plant, plant["subs"][1], clamp_center=-7.7700),
            map_submesh(staff, stand_tris, clamp_center=-7.7700),
        ]),
        pack_entry([
            map_submesh(teddy, teddy["subs"][0], clamp_center=-8.3970),
        ]),
    ]

    out = BUILD / "miside-bedroom-window.bin"
    with out.open("wb") as f:
        f.write(b"MIBWIN01")
        f.write(struct.pack("<i", len(entries)))
        for all_v, all_n, all_uv, subs in entries:
            f.write(struct.pack("<ii", len(all_v), len(subs)))
            f.write(all_v.tobytes())
            f.write(all_n.tobytes())
            f.write(all_uv.tobytes())
            for s in subs:
                f.write(struct.pack("<i", len(s)))
                f.write(s.tobytes())
    print("Wrote", out, [(len(e[0]), [len(s) // 3 for s in e[3]]) for e in entries])


def main():
    scene = Scene(LEVEL21)
    export_kitchen_window(scene)
    export_hall_window(scene)
    export_kitchen_table(scene)
    export_sofa_chair(scene)
    export_door(scene)
    export_kitchen_ceiling_texture()
    export_bedroom_window(scene)


if __name__ == "__main__":
    main()
