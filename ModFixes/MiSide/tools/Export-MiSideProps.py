"""Export native MiSide level21 meshes for:
1. Bathroom window (Mila's tall kitchen window with windowsill, pink curtains+lace, glass, sunset glow)
2. Living room CornerSofa + Plant 6 (potted tree on right side)
3. Living room KitchenTv (white retro CRT TV with V-antenna)
4. CardboardBox1 (kitchen cardboard box mapped to Granny Kartong's exact local bounds)
"""
import struct
import sys
from pathlib import Path

import numpy as np
import UnityPy
from PIL import Image

sys.path.insert(0, str(Path(__file__).resolve().parent))
from mslib import Scene, world_mat

BUILD = Path(r"F:\Granny\ModFixes\MiSide\build")
LEVEL21 = r"F:\SteamLibrary\steamapps\common\MiSide\MiSideFull_Data\level21"


def avg_dot(verts, nrm, tris):
    a, b, c = verts[tris[:, 0]], verts[tris[:, 1]], verts[tris[:, 2]]
    fn = np.cross(b - a, c - a)
    fn_len = np.linalg.norm(fn, axis=1, keepdims=True)
    valid = fn_len[:, 0] > 1e-10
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
    print(f"Wrote {out_path.name}: verts={len(all_v)} sub_tris={[len(s)//3 for s in subs]}")


def export_bathroom_window(scene: Scene):
    """Mila's tall kitchen window (Image 2): Windows Kitchen win1 + QuadStreet 3 + Kitchen Curtains 1."""
    w = scene.mesh(8200)
    q = scene.mesh(8196)
    c = scene.mesh(8209)

    # Select win1 (east kitchen window, x > 9.5 & z > 1.5)
    t0 = w["subs"][0]
    t1 = w["subs"][1]
    t0 = t0[(w["verts"][t0].mean(axis=1)[:, 0] > 9.5) & (w["verts"][t0].mean(axis=1)[:, 2] > 1.5)]
    t1 = t1[(w["verts"][t1].mean(axis=1)[:, 0] > 9.5) & (w["verts"][t1].mean(axis=1)[:, 2] > 1.5)]
    assert len(t0) == 84 and len(t1) == 2

    # Clip emission backdrop quad cleanly to the glass opening so zero emission bleeds outside the frame
    q_copy = {
        "verts": q["verts"].copy(),
        "nrm": q["nrm"].copy(),
        "uv": q["uv"].copy(),
        "subs": q["subs"],
    }
    q_copy["verts"][:, 0] = 10.485
    q_copy["verts"][:, 1] = np.clip(q_copy["verts"][:, 1], 1.155, 2.400)
    q_copy["verts"][:, 2] = np.clip(q_copy["verts"][:, 2], 2.540, 3.380)

    # Pivot on wall face (x0=10.268, y0=1.789, z0=2.961)
    # Local +X -> World +Z (wall horizontal), Local +Y -> World +Y (up), Local +Z -> World -X (into bathroom)
    # Determinant = +sx*sy*sz > 0 (proper orientation, preserves triangle winding)
    x0, y0, z0 = 10.268, 1.789, 2.961
    sx = 3.56 / 1.038   # matches Granny bathroom window inner width (~3.37) + trim (~3.90)
    sy = 2.74 / 1.478   # matches Granny bathroom window height (~2.55..3.08); curtains drape cleanly above floor
    sz_recess = 2.4     # depth into wall recess
    sz_front = 2.0      # curtains protruding cleanly into bathroom

    def map_part(m, tris, label, allow_flip=False):
        used = np.unique(tris)
        remap = -np.ones(len(m["verts"]), dtype=np.int32)
        remap[used] = np.arange(len(used), dtype=np.int32)
        v = m["verts"][used]
        n = m["nrm"][used]
        recess = v[:, 0] > x0
        sz = np.where(recess, sz_recess, sz_front)
        pos = np.stack([
            (v[:, 2] - z0) * sx,
            (v[:, 1] - y0) * sy,
            -(v[:, 0] - x0) * sz,
        ], axis=1)
        nrm = np.stack([
            n[:, 2] / sx,
            n[:, 1] / sy,
            -n[:, 0] / sz,
        ], axis=1)
        nrm = nrm / np.maximum(np.linalg.norm(nrm, axis=1, keepdims=True), 1e-8)
        out_t = remap[tris]
        dot = avg_dot(pos, nrm, out_t)
        if allow_flip and dot < 0:
            out_t = out_t[:, [0, 2, 1]]
            dot = avg_dot(pos, nrm, out_t)
        assert dot > 0.75, f"Bathroom window {label} dot={dot:.3f}"
        print(f"  bathroom window {label:14s}: tris={len(out_t):4d} dot={dot:.3f} lo={np.round(pos.min(0),3)} hi={np.round(pos.max(0),3)}")
        return pos, nrm, m["uv"][used], out_t

    entry = pack_parts([
        map_part(w, t0, "frame_sill"),
        map_part(w, t1, "glass"),
        map_part(q_copy, q_copy["subs"][0], "sunset_glow", allow_flip=True),
        map_part(c, c["subs"][0], "curtains"),
        map_part(c, c["subs"][1], "curtains_lace"),
    ])
    write_single_mesh_bin(BUILD / "miside-bathroom-window.bin", b"MIBATW01", entry)


def export_living_sofa_and_plant(scene: Scene):
    """Mila's living room CornerSofa (sub0: CornerSofa, sub1: CornerSofaCover) +
    Plant 6 on the right (sub2: BigPlant1, sub3: BigPlant1 Leafs) in Granny living room world space."""
    sofa = scene.mesh(7909)
    plant = scene.mesh(8175)

    # Uniform scale S = 2.55 matches MiSide_SofaChair (~2.6x) and fits cleanly between
    # right wall (x=-20.79) and living room SofaChair (x=-13.23) with back against z=-12.60.
    # Proper 90 deg Y rotation: MiSide -X (forward) -> Granny +Z; MiSide +Z (left) -> Granny +X; +Y -> +Y
    S = 2.55
    x_back_src = 4.995
    z_right_src = -3.924
    gx_right_dst = -20.62
    gy_floor_dst = 13.25
    gz_back_dst = -12.60

    def map_world(m, tris, label):
        used = np.unique(tris)
        remap = -np.ones(len(m["verts"]), dtype=np.int32)
        remap[used] = np.arange(len(used), dtype=np.int32)
        v = m["verts"][used]
        n = m["nrm"][used]
        pos = np.stack([
            gx_right_dst + (v[:, 2] - z_right_src) * S,
            gy_floor_dst + v[:, 1] * S,
            gz_back_dst + (x_back_src - v[:, 0]) * S,
        ], axis=1)
        nrm = np.stack([n[:, 2], n[:, 1], -n[:, 0]], axis=1)
        nrm = nrm / np.maximum(np.linalg.norm(nrm, axis=1, keepdims=True), 1e-8)
        out_t = remap[tris]
        dot = avg_dot(pos, nrm, out_t)
        assert dot > 0.70, f"Living sofa {label} dot={dot:.3f}"
        print(f"  living {label:16s}: tris={len(out_t):4d} dot={dot:.3f} lo={np.round(pos.min(0),3)} hi={np.round(pos.max(0),3)}")
        return pos, nrm, m["uv"][used], out_t

    entry = pack_parts([
        map_world(sofa, sofa["subs"][0], "CornerSofa"),
        map_world(sofa, sofa["subs"][1], "CornerSofaCover"),
        map_world(plant, plant["subs"][0], "BigPlant1"),
        map_world(plant, plant["subs"][1], "BigPlant1_Leafs"),
    ])
    write_single_mesh_bin(BUILD / "miside-living-sofa.bin", b"MISOF001", entry)


def export_kitchen_tv(scene: Scene):
    """Mila's KitchenTv (rid=8202) sitting flush on Granny's TV stand (y=15.035), facing -Z toward sofa."""
    go, r, tree, mats = scene.info(8202)
    M = world_mat(scene.tf[r.m_GameObject.path_id])
    m = scene.mesh(8202)

    # Undo MiSide world transform back to KitchenTv's clean axis-aligned local frame:
    # In KitchenTv local space:
    #   +Z = UP (world +Y)
    #   +Y = BACK (world (0.626, 0, 0.780)) -> -Y = FRONT SCREEN
    #   +X = world (-0.780, 0, 0.626) -> right when viewing from front!
    R_inv = np.linalg.inv(M[:3, :3])
    v_loc = ((m["verts"] - M[:3, 3]) @ R_inv.T)
    n_loc = (m["nrm"] @ M[:3, :3])  # R is orthogonal -> inverse transpose = R -> v @ R
    n_loc = n_loc / np.maximum(np.linalg.norm(n_loc, axis=1, keepdims=True), 1e-8)

    # Verify body vs antenna local bounds
    lo, hi = v_loc.min(0), v_loc.max(0)
    sz = hi - lo
    print(f"  KitchenTv clean local bounds: lo={np.round(lo,3)} hi={np.round(hi,3)} sz={np.round(sz,3)}")

    # Map KitchenTv clean local -> Granny living room world space (facing -Z toward sofa at z=-11):
    #   local -Y (front) -> Granny -Z  ==>  gz = center_z + y_loc * S
    #   local +Z (up)    -> Granny +Y  ==>  gy = 15.035 + (z_loc - lo[2]) * S
    #   local +X (right when viewing from front = Granny +X when looking +Z!) -> Granny +X
    # Check Jacobian: det([[S,0,0],[0,0,S],[0,S,0]]) = -S^3 < 0!
    # Wait: let's check cross(+X_world, +Y_world) = +Z_world in left-handed Unity:
    # Actually local_x = (-0.78, 0, 0.626), local_y = (0.626, 0, 0.78), local_z = (0, 1, 0):
    # det(M[:3,:3]) = +1 (check!). So mapping (x_loc, y_loc, z_loc) -> (-x_loc, z_loc, y_loc):
    # det([[-1,0,0],[0,0,1],[0,1,0]]) = +1 (POSITIVE! Proper rotation!)
    # Check screen: local -Y -> Granny -Z (faces sofa at z=-11!).
    # Check horizontal center: Granny old TV was x=[-18.30..-16.47] (center -17.385), z=[-4.16..-2.42] (center -3.29), bottom y=15.035
    S = 2.65
    cx = (lo[0] + hi[0]) * 0.5
    cy = (lo[1] + hi[1]) * 0.5
    pos = np.stack([
        -17.385 - (v_loc[:, 0] - cx) * S,
        15.035 + (v_loc[:, 2] - lo[2]) * S,
        -3.290 + (v_loc[:, 1] - cy) * S,
    ], axis=1)
    nrm = np.stack([-n_loc[:, 0], n_loc[:, 2], n_loc[:, 1]], axis=1)
    nrm = nrm / np.maximum(np.linalg.norm(nrm, axis=1, keepdims=True), 1e-8)
    tris = m["subs"][0].copy()
    dot = avg_dot(pos, nrm, tris)
    if dot < 0:
        tris = tris[:, [0, 2, 1]]
        dot = avg_dot(pos, nrm, tris)
    assert dot > 0.85, f"KitchenTv dot={dot:.3f}"
    print(f"  KitchenTv world: tris={len(tris)} dot={dot:.3f} lo={np.round(pos.min(0),3)} hi={np.round(pos.max(0),3)}")
    entry = pack_parts([(pos, nrm, m["uv"], tris)])
    write_single_mesh_bin(BUILD / "miside-kitchen-tv.bin", b"MIKTV001", entry)


def export_cardboard_box(scene: Scene):
    """Mila's kitchen CardboardBox1 (rid=8226) mapped into Granny Kartong's exact local bounds:
    Kartong local: X=[-4.389..4.389], Y=[-4.389..4.389], Z=[0..5.906] (where local +Z is UP!)."""
    m = scene.mesh(8226)
    v = m["verts"]
    n = m["nrm"]
    lo, hi = v.min(0), v.max(0)
    sz = hi - lo
    print(f"  CardboardBox1 MiSide bounds: lo={np.round(lo,3)} hi={np.round(hi,3)} sz={np.round(sz,3)}")

    # Kartong local space: X in [-4.389..4.389] (width 8.777), Y in [-4.389..4.389] (depth 8.777), Z in [0..5.906] (height)
    # In MiSide CardboardBox1: X (0.461) & Z (0.642) are horizontal, Y (0.453) is vertical (flaps on top +Y).
    # Map MiSide (x, y, z) -> Kartong local (kx, ky, kz) with proper rotation (det > 0):
    #   kx = (z - z_mid) / sz[2] * 8.777   (long side along Kartong's X, which has scale=1.0 -> 2.0 world width!)
    #   ky = (x - x_mid) / sz[0] * 8.777   (short side along Kartong's Y, which has scale=0.32 -> 0.65 world depth!)
    #   kz = (y - lo[1]) / sz[1] * 5.906   (box height along Kartong's +Z, which is world UP!)
    # Check Jacobian: det([[0,0,+],[+,0,0],[0,+,0]]) = +1 > 0!
    xm = (lo[0] + hi[0]) * 0.5
    zm = (lo[2] + hi[2]) * 0.5
    sx = 8.777 / sz[2]
    sy = 8.777 / sz[0]
    sz_k = 5.906 / sz[1]
    pos = np.stack([
        (v[:, 2] - zm) * sx,
        (v[:, 0] - xm) * sy,
        (v[:, 1] - lo[1]) * sz_k,
    ], axis=1)
    nrm = np.stack([n[:, 2] / sx, n[:, 0] / sy, n[:, 1] / sz_k], axis=1)
    nrm = nrm / np.maximum(np.linalg.norm(nrm, axis=1, keepdims=True), 1e-8)
    tris = m["subs"][0].copy()
    dot = avg_dot(pos, nrm, tris)
    if dot < 0:
        tris = tris[:, [0, 2, 1]]
        dot = avg_dot(pos, nrm, tris)
    assert dot > 0.85, f"CardboardBox1 dot={dot:.3f}"
    print(f"  CardboardBox1 Kartong-local: tris={len(tris)} dot={dot:.3f} lo={np.round(pos.min(0),3)} hi={np.round(pos.max(0),3)}")
    entry = pack_parts([(pos, nrm, m["uv"], tris)])
    write_single_mesh_bin(BUILD / "miside-cardboard-box.bin", b"MIBOX001", entry)


def make_wire_tube(ctrl_pts, radius=0.0075, segs=8):
    """Smooth black power-cord tube in MiSide world space with outward normals & UV=(0.5, 0.5)."""
    pts = np.asarray(ctrl_pts, dtype=np.float64)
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


def build_monitor_screen_rgba():
    """Load the user's YouTube channel screenshot and letterbox-fit it cleanly onto the
    monitor screen aspect ratio (0.866 / 0.523 = 1.656) with zero cropping or stretching."""
    src_path = Path(r"C:\Users\hauxn\OneDrive\Pictures\youtube channel.png")
    src = Image.open(src_path).convert("RGBA")
    sw, sh = src.size
    # Screen quad aspect is 0.866 / 0.523 = 1.6558; 1290 x 757 is aspect 1.704 -> pad ~11px top/bottom with YouTube dark #0F0F0F
    target_aspect = 0.866 / 0.523
    if sw / sh >= target_aspect:
        cw = sw
        ch = int(round(sw / target_aspect))
    else:
        ch = sh
        cw = int(round(sh * target_aspect))
    canvas = Image.new("RGBA", (cw, ch), (15, 15, 15, 255))
    ox = (cw - sw) // 2
    oy = (ch - sh) // 2
    canvas.paste(src, (ox, oy))
    # Unity Texture2D.LoadRawTextureData expects bottom-to-top rows!
    flipped = canvas.transpose(Image.Transpose.FLIP_TOP_BOTTOM)
    return cw, ch, flipped.tobytes("raw", "RGBA")


def export_player_gaming_desk(scene: Scene):
    """Export Mila's full gaming desk setup from level21 at STRICT UNIFORM SCALE (x = y = z = 2.65)
    into Granny's player bedroom against the north wall (Z=-1.818, floor Y=20.080),
    replacing the old player-bedroom table (X=[6.86..12.43], Y=[20.06..22.45], Z=[-4.49..-1.95])."""
    S = 2.65  # Uniform scale x = y = z: matches old table width (5.54 vs 5.57) & height (2.385 vs 2.39)
    x_src_c = -5.409
    y_src_f = 0.003
    z_src_w = -3.990
    x_dst_c = 9.650
    y_dst_f = 20.105
    z_dst_w = -1.818

    def to_granny(v_in, n_in):
        # Proper 180-deg Y rotation + uniform scale S (det = +S^3 > 0, preserves triangle winding)
        pos = np.stack([
            x_dst_c - (v_in[:, 0] - x_src_c) * S,
            y_dst_f + (v_in[:, 1] - y_src_f) * S,
            z_dst_w - (v_in[:, 2] - z_src_w) * S,
        ], axis=1)
        nrm = np.stack([-n_in[:, 0], n_in[:, 1], -n_in[:, 2]], axis=1)
        nrm = nrm / np.maximum(np.linalg.norm(nrm, axis=1, keepdims=True), 1e-8)
        return pos, nrm

    def map_mesh_tris(m, tris, label, xform=None, uv_override=None, allow_flip=False):
        used = np.unique(tris)
        remap = -np.ones(len(m["verts"]), dtype=np.int32)
        remap[used] = np.arange(len(used), dtype=np.int32)
        v = m["verts"][used].copy()
        n = m["nrm"][used].copy()
        if xform is not None:
            v, n = xform(v, n)
        pos, nrm = to_granny(v, n)
        uv = uv_override(v) if uv_override is not None else m["uv"][used]
        out_t = remap[tris]
        dot = avg_dot(pos, nrm, out_t)
        if allow_flip and dot < 0:
            out_t = out_t[:, [0, 2, 1]]
            dot = avg_dot(pos, nrm, out_t)
        assert dot > 0.70, f"Player desk {label} dot={dot:.3f}"
        print(f"  desk {label:20s}: tris={len(out_t):4d} dot={dot:.3f} lo={np.round(pos.min(0),3)} hi={np.round(pos.max(0),3)}")
        return pos, nrm, uv, out_t

    def merge_parts(plist):
        vs, ns, us, ts = [], [], [], []
        off = 0
        for p, n, u, t in plist:
            vs.append(p); ns.append(n); us.append(u); ts.append(t + off)
            off += len(p)
        return np.concatenate(vs, 0), np.concatenate(ns, 0), np.concatenate(us, 0), np.concatenate(ts, 0)

    desk_m_raw = scene.mesh(8034)
    from desk_drawers import split_computer_table
    desk_m, _, _ = split_computer_table(desk_m_raw)
    chair_m = scene.mesh(7401)
    carpet_m = scene.mesh(8306)
    pc_m = scene.mesh(8300)
    mon_m = scene.mesh(8020)
    blink_m = scene.mesh(8015)
    kb_m = scene.mesh(8025)
    mouse_m = scene.mesh(8288)
    book1_m = scene.mesh(7958)
    book2_m = scene.mesh(7974)
    disk_m = scene.mesh(8183)
    lamp_m = scene.mesh(8180)
    trash_m = scene.mesh(8057)
    sock1_m = scene.mesh(7485)
    sock2_m = scene.mesh(8267)
    ps_m = scene.mesh(8124)

    # Chair rigid rotation + offset matching Image 1 (placed on left side of desk, facing diagonally inward toward monitor)
    chair_pts = chair_m["verts"][np.unique(chair_m["subs"][0])]
    chair_pivot = np.array([chair_pts[:, 0].mean(), 0.0, chair_pts[:, 2].mean()])
    ang = np.radians(52.0)  # faces diagonally inward toward monitor just like Image 1
    ca, sa = np.cos(ang), np.sin(ang)
    rot_y = np.array([[ca, 0.0, sa], [0.0, 1.0, 0.0], [-sa, 0.0, ca]])
    chair_shift = np.array([0.80, 0.0, 0.12])  # +X in MiSide = left side in Granny; +Z = slightly pulled out from desk

    def chair_xform(v, n):
        v2 = ((v - chair_pivot) @ rot_y.T) + chair_pivot + chair_shift
        n2 = n @ rot_y.T
        return v2, n2

    # Monitor screen UV: viewer stands in front looking toward wall (+Z in Granny / -Z in MiSide).
    # In MiSide: higher X (-4.97) is viewer's LEFT (u=0), lower X (-5.83) is viewer's RIGHT (u=1);
    # lower Y (1.103) is BOTTOM (v=0), higher Y (1.626) is TOP (v=1).
    def screen_uv(v):
        x_lo, x_hi = v[:, 0].min(), v[:, 0].max()
        y_lo, y_hi = v[:, 1].min(), v[:, 1].max()
        u = (x_hi - v[:, 0]) / max(x_hi - x_lo, 1e-6)
        vv = (v[:, 1] - y_lo) / max(y_hi - y_lo, 1e-6)
        return np.stack([u, vv], axis=1)

    # Trim stray lamp cord tail that went into MiSide's window recess (keep lamp base/arm/shade cleanly)
    lamp_tris = lamp_m["subs"][0]
    lamp_cen = lamp_m["verts"][lamp_tris].mean(axis=1)
    lamp_keep = lamp_tris[(lamp_cen[:, 0] >= -6.375) & (lamp_cen[:, 1] >= 0.905)]

    # Keep Socket 1 wall plug (comp 151: y < 0.55) from PlugsSocketsBedroom sub0
    ps0_tris = ps_m["subs"][0]
    ps0_cen = ps_m["verts"][ps0_tris].mean(axis=1)
    ps0_wall_plug = ps0_tris[ps0_cen[:, 1] < 0.55]

    # Keep PC & desk cables (comp 230, 231, 232, 233: x > -6.65 and y < 1.35) from PlugsSocketsBedroom sub1
    ps1_tris = ps_m["subs"][1]
    ps1_cen = ps_m["verts"][ps1_tris].mean(axis=1)
    ps1_desk_wires = ps1_tris[(ps1_cen[:, 0] > -6.65) & (ps1_cen[:, 1] < 1.35)]

    # Smooth black lamp power cord from back of TableLamp base (-6.355, 0.918, -3.665) down behind desk into Socket 1 plug (-6.725, 0.476, -3.925)
    lamp_cord_m = make_wire_tube([
        [-6.355, 0.918, -3.665],
        [-6.430, 0.905, -3.820],
        [-6.500, 0.720, -3.930],
        [-6.615, 0.340, -3.930],
        [-6.715, 0.380, -3.920],
        [-6.725, 0.476, -3.920],
    ], radius=0.007)

    def carpet_xform(v, n):
        v2 = v.copy()
        v2[:, 1] += 0.008  # sit cleanly atop Granny's Y=20.10 floor with zero Z-fighting
        return v2, n

    p_desk = map_mesh_tris(desk_m, desk_m["subs"][0], "ComputerTable")
    p_chair = map_mesh_tris(chair_m, chair_m["subs"][0], "ChairPC", xform=chair_xform)
    p_carpet = map_mesh_tris(carpet_m, carpet_m["subs"][0], "BedroomPCcarpet", xform=carpet_xform)
    p_pc = merge_parts([
        map_mesh_tris(pc_m, pc_m["subs"][0], "PC_TowerRouterPlug"),
        map_mesh_tris(mon_m, mon_m["subs"][0], "PC_Monitor"),
        map_mesh_tris(kb_m, kb_m["subs"][0], "PC_Keyboard"),
        map_mesh_tris(mouse_m, mouse_m["subs"][0], "PC_Mouse"),
    ])
    p_screen = map_mesh_tris(blink_m, blink_m["subs"][0], "MonitorScreen", uv_override=screen_uv, allow_flip=True)
    p_books = merge_parts([
        map_mesh_tris(book1_m, book1_m["subs"][0], "Book1"),
        map_mesh_tris(book2_m, book2_m["subs"][0], "Book2"),
    ])
    p_disk = map_mesh_tris(disk_m, disk_m["subs"][0], "Discketa")
    p_lamp = map_mesh_tris(lamp_m, lamp_keep, "TableLamp")
    p_trash = map_mesh_tris(trash_m, trash_m["subs"][0], "TrashBucket")
    p_socks = merge_parts([
        map_mesh_tris(sock1_m, sock1_m["subs"][0], "Socket1"),
        map_mesh_tris(sock2_m, sock2_m["subs"][0], "Socket2"),
    ])
    p_plug = map_mesh_tris(ps_m, ps0_wall_plug, "WallPlug1")
    p_wires = merge_parts([
        map_mesh_tris(ps_m, ps1_desk_wires, "DeskWires"),
        map_mesh_tris(lamp_cord_m, lamp_cord_m["subs"][0], "LampCord"),
    ])

    # Build tight BoxCollider list directly from the mapped world bounds of each physical object:
    # Each entry = (center_x, center_y, center_z, size_x, size_y, size_z)
    def box_from_bounds(lo, hi):
        c = (lo + hi) * 0.5
        s = hi - lo
        return (float(c[0]), float(c[1]), float(c[2]), float(s[0]), float(s[1]), float(s[2]))

    desk_lo, desk_hi = p_desk[0].min(0), p_desk[0].max(0)
    # Compute pedestal back collider directly in MiSide coords (Z <= -3.05, cleanly behind interactive drawers at Z=-2.974!)
    ped_corners_ms = np.array([[-6.415, 0.005, -3.665], [-5.912, 0.876, -3.050]], dtype=np.float64)
    ped_corners_gr, _ = to_granny(ped_corners_ms, np.tile([0.0, 1.0, 0.0], (2, 1)))
    ped_lo, ped_hi = ped_corners_gr.min(0), ped_corners_gr.max(0)
    mon_p = map_mesh_tris(mon_m, mon_m["subs"][0], "MonitorBoundsCheck")[0]
    colliders = [
        # 1. Desk tabletop (strictly at tabletop Y height, well above Top Drawer!)
        box_from_bounds(np.array([desk_lo[0], desk_hi[1] - 0.16, desk_lo[2]]), desk_hi),
        # 2. Desk left side + PC tower under desk
        box_from_bounds(np.array([desk_lo[0], desk_lo[1], desk_lo[2]]), np.array([desk_lo[0] + 1.32, desk_hi[1], desk_hi[2]])),
        # 3. Desk right drawer pedestal back (ends cleanly behind drawer fronts so (E) raycast ALWAYS hits the drawers!)
        box_from_bounds(ped_lo, ped_hi),
        # 4. Monitor
        box_from_bounds(mon_p.min(0), mon_p.max(0)),
        # 5. Table lamp
        box_from_bounds(p_lamp[0].min(0), p_lamp[0].max(0)),
        # 6. Swivel chair (tight around seat/backrest/wheels)
        box_from_bounds(p_chair[0].min(0), p_chair[0].max(0)),
        # 7. Trash bin
        box_from_bounds(p_trash[0].min(0), p_trash[0].max(0)),
    ]

    entry = pack_parts([
        p_desk, p_chair, p_carpet, p_pc, p_screen, p_books,
        p_disk, p_lamp, p_trash, p_socks, p_plug, p_wires,
    ])
    scr_w, scr_h, scr_rgba = build_monitor_screen_rgba()

    out_path = BUILD / "miside-player-desk.bin"
    all_v, all_n, all_uv, subs = entry
    with out_path.open("wb") as f:
        f.write(b"MIPDSK01")
        f.write(struct.pack("<ii", len(all_v), len(subs)))
        f.write(all_v.tobytes())
        f.write(all_n.tobytes())
        f.write(all_uv.tobytes())
        for s in subs:
            f.write(struct.pack("<i", len(s)))
            f.write(s.tobytes())
        f.write(struct.pack("<iii", scr_w, scr_h, len(scr_rgba)))
        f.write(scr_rgba)
        f.write(struct.pack("<i", len(colliders)))
        for cx, cy, cz, sx, sy, sz in colliders:
            f.write(struct.pack("<6f", cx, cy, cz, sx, sy, sz))
    print(f"Wrote {out_path.name}: verts={len(all_v)} sub_tris={[len(s)//3 for s in subs]} screen={scr_w}x{scr_h} colliders={len(colliders)}")


def main():
    scene = Scene(LEVEL21)
    export_bathroom_window(scene)
    export_living_sofa_and_plant(scene)
    export_kitchen_tv(scene)
    export_cardboard_box(scene)
    export_player_gaming_desk(scene)


if __name__ == "__main__":
    main()
