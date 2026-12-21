r"""Export two specialized MiSide Wardrobe payloads from level21 (rid 8248, 7490, 7905):
  1) miside-walkthrough-wardrobe.bin (MIWWRD01):
     Interactive walkthrough wardrobe covering Mid-South Bedroom's West doorway (X=-15.52..-15.19, Z=-12.01..-8.78):
       - Frame mesh (back panel & lower/mid internal shelves removed -> clean open tunnel Y=20.10..24.85)
       - Left door mesh centered at its South hinge pivot (rotates +100 deg outward into bedroom)
       - Right door mesh centered at its North hinge pivot (rotates -100 deg outward into bedroom)
       - Tight BoxColliders for frame side walls + top header, plus local BoxColliders for each door leaf
  2) miside-secret-wardrobe.bin (MISWRD01):
     Solid MiSide Wardrobe (frame + both closed doors) mapped directly into Granny's `movingBookshelf`
     local coordinate space so pulling the secret painting lever slides the MiSide Wardrobe natively!
"""
import struct
import sys
from pathlib import Path
import numpy as np

sys.path.insert(0, str(Path(__file__).resolve().parent))
from mslib import Scene

BUILD = Path(r"F:\Granny\ModFixes\MiSide\build")
LEVEL21 = r"F:\SteamLibrary\steamapps\common\MiSide\MiSideFull_Data\level21"
Y_FLOOR = 20.10


def compact_mesh(m):
    subs = [t for t in m["subs"] if len(t) > 0]
    tris = np.concatenate(subs, axis=0)
    used = np.unique(tris.flatten())
    remap = np.full(len(m["verts"]), -1, dtype=np.int64)
    remap[used] = np.arange(len(used), dtype=np.int64)
    return m["verts"][used].copy(), m["nrm"][used].copy(), m["uv"][used].copy(), remap[tris].astype(np.int64)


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


def fix_winding(v, n, tris):
    if avg_dot(v, n, tris) < 0:
        return tris[:, [0, 2, 1]].copy()
    return tris


def write_single_mesh(f, v, n, uv, tris):
    v = v.astype("<f4")
    n = n.astype("<f4")
    uv = uv.astype("<f4")
    idx = tris.flatten().astype("<i4")
    f.write(struct.pack("<ii", len(v), 1))
    f.write(v.tobytes())
    f.write(n.tobytes())
    f.write(uv.tobytes())
    f.write(struct.pack("<i", len(idx)))
    f.write(idx.tobytes())


def make_quad(p0, p1, p2, p3, normal, uv_pt):
    """Build a 2-triangle quad with outward normal `normal` and uniform UV `uv_pt`."""
    v = np.array([p0, p1, p2, p3], dtype=np.float64)
    n_vec = np.asarray(normal, dtype=np.float64)
    n_vec = n_vec / max(np.linalg.norm(n_vec), 1e-8)
    n = np.tile(n_vec, (4, 1))
    uv = np.tile(np.asarray(uv_pt, dtype=np.float64), (4, 1))
    t = np.array([[0, 1, 2], [0, 2, 3]], dtype=np.int64)
    t = fix_winding(v, n, t)
    return v, n, uv, t


def export_walkthrough_wardrobe(scene: Scene):
    """Mid-South Bedroom West Doorway Walkthrough Wardrobe:
    Doorway frame: X in [-15.52..-15.19], Z in [-12.01..-8.78] (center Z=-10.395), Y in [20.05..25.64].
    Source Wardrobe (rid=8248): X=[-11.00..-10.209], Y=[0..2.857], Z=[-3.716..-2.172] (mid Z=-2.944, width=1.543).
    Scale S=2.20 -> width=3.395 (Z=-12.09..-8.70 -> completely covers doorway!), height=6.285 (Y=20.10..26.38), depth=1.740 (X=-15.22..-13.48).
    """
    S = 2.20
    src_anchor = np.array([-11.00, 0.0, -2.944], dtype=np.float64)
    dst_anchor = np.array([-15.22, Y_FLOOR, -10.395], dtype=np.float64)

    # Compute Doors FIRST so our clean archway tunnel & jambs match door edges to the millimeter!
    # Left Door (rid=7490): South side, Z=[-3.607..-2.946], panel X=[-10.246..-10.209], handle X up to -10.169
    vl, nl, uvl, tl = compact_mesh(scene.mesh(7490))
    vl_w = (vl - src_anchor) * S + dst_anchor
    llo, lhi = vl_w.min(0), vl_w.max(0)
    # Sample front X strictly along the hinge edge (NOT the protruding center handle!)
    l_hinge_edge = vl_w[vl_w[:, 2] < llo[2] + 0.15]
    l_panel_front_x = float(l_hinge_edge[:, 0].max())
    l_panel_back_x = float(l_hinge_edge[:, 0].min())
    # Exact outer-front hinge pin corner so door swings +92 deg cleanly with ZERO gap!
    hinge_l = np.array([l_panel_front_x - 0.008, Y_FLOOR, llo[2]], dtype=np.float64)
    vl_loc = vl_w - hinge_l
    tl = fix_winding(vl_loc, nl, tl)
    l_loc_lo, l_loc_hi = vl_loc.min(0), vl_loc.max(0)
    print(f"Walkthrough DoorL: world lo={llo.round(3)} hi={lhi.round(3)} panelX=[{l_panel_back_x:.3f}..{l_panel_front_x:.3f}] hinge={hinge_l.round(3)}")

    # Right Door (rid=7905): North side, Z=[-2.943..-2.281]
    vr, nr, uvr, tr = compact_mesh(scene.mesh(7905))
    vr_w = (vr - src_anchor) * S + dst_anchor
    rlo, rhi = vr_w.min(0), vr_w.max(0)
    r_hinge_edge = vr_w[vr_w[:, 2] > rhi[2] - 0.15]
    r_panel_front_x = float(r_hinge_edge[:, 0].max())
    r_panel_back_x = float(r_hinge_edge[:, 0].min())
    hinge_r = np.array([r_panel_front_x - 0.008, Y_FLOOR, rhi[2]], dtype=np.float64)
    vr_loc = vr_w - hinge_r
    tr = fix_winding(vr_loc, nr, tr)
    r_loc_lo, r_loc_hi = vr_loc.min(0), vr_loc.max(0)
    print(f"Walkthrough DoorR: world lo={rlo.round(3)} hi={rhi.round(3)} panelX=[{r_panel_back_x:.3f}..{r_panel_front_x:.3f}] hinge={hinge_r.round(3)}")

    vf, nf, uvf, tf = compact_mesh(scene.mesh(8248))
    # Drop ALL interior cavity, back panel, inner shelves, bottom lip, AND jagged inner side wall faces!
    # Keep ONLY the clean exterior shell: outer South wall, outer North wall, top crown/roof, and front outer trim!
    tv = vf[tf]
    cen = tv.mean(axis=1)
    vmax_x = tv[:, :, 0].max(axis=1)
    vmin_x = tv[:, :, 0].min(axis=1)
    vmin_y = tv[:, :, 1].min(axis=1)
    vmax_y = tv[:, :, 1].max(axis=1)
    vmin_z = tv[:, :, 2].min(axis=1)
    vmax_z = tv[:, :, 2].max(axis=1)
    tn = np.cross(tv[:, 1] - tv[:, 0], tv[:, 2] - tv[:, 0])
    tn = tn / np.maximum(np.linalg.norm(tn, axis=1, keepdims=True), 1e-8)

    # Outer shell preservation criteria (in MiSide source space):
    #   Outer South face: Z <= -3.65, Outer North face: Z >= -2.23
    #   Top crown/header: vmin_y >= 2.55 (strictly above archway ceiling y_top=25.50 -> ZERO hanging top triangles!)
    #   Front outer pillar trim (facing +X on outer jambs): X >= -10.27 & (Z <= -3.59 or Z >= -2.30)
    in_tunnel_y = (cen[:, 1] < 2.48) | (vmin_y < 2.55)
    in_tunnel_z = (cen[:, 2] > -3.62) & (cen[:, 2] < -2.27)
    is_outer_side_s = (vmax_z <= -3.63) & (tn[:, 2] < -0.5)
    is_outer_side_n = (vmin_z >= -2.25) & (tn[:, 2] > 0.5)
    is_front_jamb_trim = (vmin_x >= -10.28) & ((vmax_z <= -3.59) | (vmin_z >= -2.29))
    is_back_panel = (vmin_x < -10.88) & (~is_outer_side_s) & (~is_outer_side_n) & in_tunnel_y
    is_interior_cavity = in_tunnel_y & in_tunnel_z & (~is_front_jamb_trim) & (vmax_y < 2.84)
    # Also drop any inner-facing side wall triangles (jagged wedges from shared back-panel verts)
    is_inner_side_wedge = in_tunnel_y & (
        ((cen[:, 2] <= -3.55) & (cen[:, 2] >= -3.65) & (tn[:, 2] > 0.3)) |
        ((cen[:, 2] >= -2.34) & (cen[:, 2] <= -2.24) & (tn[:, 2] < -0.3)) |
        ((vmin_x < -10.88) & (~is_outer_side_s) & (~is_outer_side_n))
    )
    drop = is_back_panel | is_interior_cavity | is_inner_side_wedge
    kept_tf = tf[~drop]

    used = np.unique(kept_tf.flatten())
    remap = np.full(len(vf), -1, dtype=np.int64)
    remap[used] = np.arange(len(used), dtype=np.int64)
    vf_w = (vf[used] - src_anchor) * S + dst_anchor
    nf_w = nf[used]
    uvf_w = uvf[used]
    tf_w = fix_winding(vf_w, nf_w, remap[kept_tf])
    flo, fhi = vf_w.min(0), vf_w.max(0)

    # Synthesize 100% smooth, watertight rectangular white archway interior lining!
    # White painted wardrobe wood UV sampled from outer side panel of rid=8248: (0.22, 0.41)
    WHITE_UV = (0.22, 0.41)
    x_back = float(flo[0])               # -15.22 (flush with Granny corridor doorway wall)
    x_front = float(l_panel_front_x)     # -13.48 (flush with front door jambs -> zero gap!)
    x_valance = float(l_panel_back_x) - 0.015  # recessed cleanly behind closed doors -> ZERO Z-fighting!
    z_in_s = float(llo[2])               # South inner archway wall (matches DoorL hinge Z!)
    z_in_n = float(rhi[2])               # North inner archway wall (matches DoorR hinge Z!)
    z_out_s = float(flo[2])              # South outer wardrobe skin
    z_out_n = float(fhi[2])              # North outer wardrobe skin
    y_bot = float(Y_FLOOR)               # 20.10
    y_top = float(Y_FLOOR + 5.40)        # 25.50 (matches Granny doorway height, clean tall rectangular archway!)
    y_crown = float(fhi[1])              # 26.38 (top of wardrobe)

    quads = [
        # 1. Smooth South inner archway wall (facing +Z into tunnel)
        make_quad([x_back, y_bot, z_in_s], [x_front, y_bot, z_in_s], [x_front, y_top, z_in_s], [x_back, y_top, z_in_s], [0, 0, 1], WHITE_UV),
        # 2. Smooth North inner archway wall (facing -Z into tunnel)
        make_quad([x_front, y_bot, z_in_n], [x_back, y_bot, z_in_n], [x_back, y_top, z_in_n], [x_front, y_top, z_in_n], [0, 0, -1], WHITE_UV),
        # 3. Smooth Top archway soffit ceiling (facing -Y downward into tunnel)
        make_quad([x_back, y_top, z_in_s], [x_valance, y_top, z_in_s], [x_valance, y_top, z_in_n], [x_back, y_top, z_in_n], [0, -1, 0], WHITE_UV),
        # 4. Front South jamb return strip (facing +X, seals outer-to-inner wall thickness tightly behind DoorL hinge!)
        make_quad([x_front, y_bot, z_out_s], [x_front, y_bot, z_in_s], [x_front, y_crown, z_in_s], [x_front, y_crown, z_out_s], [1, 0, 0], WHITE_UV),
        # 5. Front North jamb return strip (facing +X, seals outer-to-inner wall thickness tightly behind DoorR hinge!)
        make_quad([x_front, y_bot, z_in_n], [x_front, y_bot, z_out_n], [x_front, y_crown, z_out_n], [x_front, y_crown, z_in_n], [1, 0, 0], WHITE_UV),
        # 6. Recessed front header valance above archway (facing +X, recessed behind doors so ZERO Z-fighting!)
        make_quad([x_valance, y_top, z_in_s], [x_valance, y_top, z_in_n], [x_valance, y_crown, z_in_n], [x_valance, y_crown, z_in_s], [1, 0, 0], WHITE_UV),
        # 7. Back South jamb return strip (facing -X toward hallway doorway)
        make_quad([x_back, y_bot, z_in_s], [x_back, y_bot, z_out_s], [x_back, y_crown, z_out_s], [x_back, y_crown, z_in_s], [-1, 0, 0], WHITE_UV),
        # 8. Back North jamb return strip (facing -X toward hallway doorway)
        make_quad([x_back, y_bot, z_out_n], [x_back, y_bot, z_in_n], [x_back, y_crown, z_in_n], [x_back, y_crown, z_out_n], [-1, 0, 0], WHITE_UV),
        # 9. Back top header panel (facing -X toward hallway doorway, seals upper back above archway)
        make_quad([x_back, y_top, z_in_n], [x_back, y_top, z_in_s], [x_back, y_crown, z_in_s], [x_back, y_crown, z_in_n], [-1, 0, 0], WHITE_UV),
    ]

    v_parts = [vf_w]
    n_parts = [nf_w]
    uv_parts = [uvf_w]
    t_parts = [tf_w]
    v_off = len(vf_w)
    for qv, qn, quv, qt in quads:
        v_parts.append(qv)
        n_parts.append(qn)
        uv_parts.append(quv)
        t_parts.append(qt + v_off)
        v_off += len(qv)

    vf_w = np.concatenate(v_parts, axis=0)
    nf_w = np.concatenate(n_parts, axis=0)
    uvf_w = np.concatenate(uv_parts, axis=0)
    tf_w = np.concatenate(t_parts, axis=0)
    flo, fhi = vf_w.min(0), vf_w.max(0)
    print(f"Walkthrough Frame: kept {len(kept_tf)}/{len(tf)} src tris + {len(quads)*2} smooth archway tris = {len(tf_w)}, lo={flo.round(3)}, hi={fhi.round(3)}")

    # Frame colliders: ONLY Left wall, Right wall, Top crown -> center tunnel Z=[z_in_s..z_in_n], Y=[20.10..24.90] is 100% OPEN!
    frame_cols = [
        # Left (South) thin side panel
        (np.array([flo[0], Y_FLOOR, flo[2]]), np.array([x_front, fhi[1], z_in_s])),
        # Right (North) thin side panel
        (np.array([flo[0], Y_FLOOR, z_in_n]), np.array([x_front, fhi[1], fhi[2]])),
        # Top crown above head height (Y >= 24.90)
        (np.array([flo[0], y_top, flo[2]]), np.array([x_front, fhi[1], fhi[2]])),
    ]

    out_path = BUILD / "miside-walkthrough-wardrobe.bin"
    with out_path.open("wb") as f:
        f.write(b"MIWWRD01")
        # 1. Frame mesh + frame BoxColliders
        write_single_mesh(f, vf_w, nf_w, uvf_w, tf_w)
        f.write(struct.pack("<i", len(frame_cols)))
        for clo, chi in frame_cols:
            c = 0.5 * (clo + chi)
            sz = np.maximum(chi - clo, 0.05)
            f.write(struct.pack("<6f", *c, *sz))
        # 2. DoorL hinge pos + local mesh + local BoxCollider
        f.write(struct.pack("<3f", *hinge_l))
        write_single_mesh(f, vl_loc, nl, uvl, tl)
        lc = 0.5 * (l_loc_lo + l_loc_hi)
        lsz = np.maximum(l_loc_hi - l_loc_lo, 0.14)
        f.write(struct.pack("<6f", *lc, *lsz))
        # 3. DoorR hinge pos + local mesh + local BoxCollider
        f.write(struct.pack("<3f", *hinge_r))
        write_single_mesh(f, vr_loc, nr, uvr, tr)
        rc = 0.5 * (r_loc_lo + r_loc_hi)
        rsz = np.maximum(r_loc_hi - r_loc_lo, 0.14)
        f.write(struct.pack("<6f", *rc, *rsz))
    print(f"  => Wrote {out_path.name} (frameCols={len(frame_cols)}, openTunnelZ=[{llo[2]:.2f}..{rhi[2]:.2f}] width={rhi[2]-llo[2]:.2f}u)")


def export_secret_wardrobe(scene: Scene):
    """Map Mila Wardrobe (8248 + 7490 + 7905) directly into Granny's `movingBookshelf` LOCAL space!
    In Granny level3, `movingBookshelf` has:
      worldAxes: local +X -> (0, 0, -0.2257), local +Y -> (0, +0.2257, 0), local +Z -> (+0.1555, 0, 0)
      localMesh: X in [-5.131..+5.131] (world Z width = 2.316u), Y in [-11.644..+11.644] (world Y=20.137..25.392), Z in [0..3.881] (world X depth = 0.603u)
    So in `movingBookshelf` local coords:
      - Mila X (depth back->front, [-11.00..-10.169], sz=0.831) -> local +Z [0.0 .. +7.00] (world depth = 1.09u into bedroom +X!)
      - Mila Y (height [0..2.857], sz=2.857)                    -> local +Y [-11.80 .. +12.40] (world Y = 20.10 .. 25.56!)
      - Mila Z (width [-3.716..-2.172], sz=1.543)               -> local -X [+5.25 .. -5.25] (world Z width = 2.37u, exact doorway cover & clears Window 1 when slid!)
    Wait: check handedness!
      Mila (+X, +Y, +Z) -> Local (+Z, +Y, -X):
      det([[0,0,-1],[0,1,0],[1,0,0]]) = +1! Proper right-handed rotation (rot_y(-90 deg)), ZERO mirror flip!
    """
    all_v, all_n, all_uv, all_t = [], [], [], []
    voff = 0
    for rid in (8248, 7490, 7905):
        v, n, uv, t = compact_mesh(scene.mesh(rid))
        all_v.append(v)
        all_n.append(n)
        all_uv.append(uv)
        all_t.append(t + voff)
        voff += len(v)
    v = np.concatenate(all_v, axis=0)
    n = np.concatenate(all_n, axis=0)
    uv = np.concatenate(all_uv, axis=0)
    tris = np.concatenate(all_t, axis=0)

    lo, hi = v.min(0), v.max(0)
    sz = hi - lo
    # Normalize to [0..1] along each Mila axis
    nx = (v[:, 0] - lo[0]) / sz[0]  # 0 at back wall, 1 at front doors
    ny = (v[:, 1] - lo[1]) / sz[1]  # 0 at floor, 1 at top crown
    nz = (v[:, 2] - lo[2]) / sz[2]  # 0 at South side, 1 at North side

    # Map into movingBookshelf local space (+X_mila -> +Z_loc, +Y_mila -> +Y_loc, +Z_mila -> -X_loc)
    loc_x = (0.5 - nz) * 10.50       # [-5.25 .. +5.25] -> world Z width = 2.37u (slides +2.106u to Z=3.63 < Window 3.80!)
    loc_y = -11.80 + ny * 24.20      # [-11.80 .. +12.40] -> world Y = [20.10 .. 25.56]
    loc_z = nx * 7.00                # [0.00 .. +7.00] -> world X = [-20.71 .. -19.62] (depth 1.09u)
    loc_v = np.stack([loc_x, loc_y, loc_z], axis=1)

    # Rotate normals with same proper rotation: (+X -> +Z, +Y -> +Y, +Z -> -X)
    loc_n = np.stack([-n[:, 2], n[:, 1], n[:, 0]], axis=1)
    loc_n = loc_n / np.maximum(np.linalg.norm(loc_n, axis=1, keepdims=True), 1e-8)
    tris = fix_winding(loc_v, loc_n, tris)

    out_path = BUILD / "miside-secret-wardrobe.bin"
    with out_path.open("wb") as f:
        f.write(b"MISWRD01")
        write_single_mesh(f, loc_v, loc_n, uv, tris)
        # Local BoxCollider matching the new wardrobe in movingBookshelf local space
        c = 0.5 * (loc_v.min(0) + loc_v.max(0))
        bsz = loc_v.max(0) - loc_v.min(0)
        f.write(struct.pack("<6f", *c, *bsz))
    print(f"  => Wrote {out_path.name}: verts={len(loc_v)}, tris={len(tris)}, localLo={loc_v.min(0).round(2)}, localHi={loc_v.max(0).round(2)}")


def main():
    scene = Scene(LEVEL21)
    export_walkthrough_wardrobe(scene)
    export_secret_wardrobe(scene)


if __name__ == "__main__":
    main()
