r"""Shared helper for MiSide Bedroom ComputerTable (rid=8034) interactive drawers & clean desk wiring.

Splits ComputerTable into:
  1. Static desk body (with Top & Bottom drawer fronts + knobs removed, and recessed white interior
     cabinet cavities synthesized behind each opening so opened drawers reveal a clean recess).
  2. Two independent 3D sliding drawers (Top Drawer & Bottom Drawer), each combining its authentic
     extracted beveled pink front face + 3D knob with a solid 5-sided open-top white wooden tray!
"""
import numpy as np

# Clean flat white wood UV sampled from ComputerTable desktop top
WHITE_UV = (0.734, 0.615)
# Slightly shaded interior white wood UV (clean light-grey/white cabinet interior)
INNER_UV = (0.690, 0.439)


def _fix_winding(v, n, tris):
    a, b, c = v[tris[:, 0]], v[tris[:, 1]], v[tris[:, 2]]
    fn = np.cross(b - a, c - a)
    fl = np.linalg.norm(fn, axis=1, keepdims=True)
    ok = fl[:, 0] > 1e-10
    if not np.any(ok):
        return tris
    fn = fn[ok] / fl[ok]
    vn = n[tris[ok]].mean(axis=1)
    vn = vn / (np.linalg.norm(vn, axis=1, keepdims=True) + 1e-10)
    if float(np.mean(np.sum(fn * vn, axis=1))) < 0:
        return tris[:, [0, 2, 1]].copy()
    return tris


def _quad(p0, p1, p2, p3, normal, uv_pt):
    v = np.array([p0, p1, p2, p3], dtype=np.float64)
    nv = np.asarray(normal, dtype=np.float64)
    nv = nv / max(np.linalg.norm(nv), 1e-8)
    n = np.tile(nv, (4, 1))
    uv = np.tile(np.asarray(uv_pt, dtype=np.float64), (4, 1))
    t = _fix_winding(v, n, np.array([[0, 1, 2], [0, 2, 3]], dtype=np.int64))
    return v, n, uv, t


def _box_quads(x0, y0, z0, x1, y1, z1, uv_pt, skip_faces=()):
    """Axis-aligned solid box with outward normals (faces: -x,+x,-y,+y,-z,+z)."""
    out = []
    if "-x" not in skip_faces:
        out.append(_quad([x0, y0, z0], [x0, y0, z1], [x0, y1, z1], [x0, y1, z0], [-1, 0, 0], uv_pt))
    if "+x" not in skip_faces:
        out.append(_quad([x1, y0, z1], [x1, y0, z0], [x1, y1, z0], [x1, y1, z1], [1, 0, 0], uv_pt))
    if "-y" not in skip_faces:
        out.append(_quad([x0, y0, z0], [x1, y0, z0], [x1, y0, z1], [x0, y0, z1], [0, -1, 0], uv_pt))
    if "+y" not in skip_faces:
        out.append(_quad([x0, y1, z1], [x1, y1, z1], [x1, y1, z0], [x0, y1, z0], [0, 1, 0], uv_pt))
    if "-z" not in skip_faces:
        out.append(_quad([x1, y0, z0], [x0, y0, z0], [x0, y1, z0], [x1, y1, z0], [0, 0, -1], uv_pt))
    if "+z" not in skip_faces:
        out.append(_quad([x0, y0, z1], [x1, y0, z1], [x1, y1, z1], [x0, y1, z1], [0, 0, 1], uv_pt))
    return out


def _recess_cavity_quads(x0, y0, z_back, x1, y1, z_front, uv_pt):
    """5-sided inward-facing compartment recess (left, right, bottom, top, back) open at +Z."""
    return [
        _quad([x0, y0, z_back], [x0, y0, z_front], [x0, y1, z_front], [x0, y1, z_back], [1, 0, 0], uv_pt),
        _quad([x1, y0, z_front], [x1, y0, z_back], [x1, y1, z_back], [x1, y1, z_front], [-1, 0, 0], uv_pt),
        _quad([x0, y0, z_front], [x1, y0, z_front], [x1, y0, z_back], [x0, y0, z_back], [0, 1, 0], uv_pt),
        _quad([x0, y1, z_back], [x1, y1, z_back], [x1, y1, z_front], [x0, y1, z_front], [0, -1, 0], uv_pt),
        _quad([x0, y0, z_back], [x1, y0, z_back], [x1, y1, z_back], [x0, y1, z_back], [0, 0, 1], uv_pt),
    ]


def _merge_mesh(parts):
    vs, ns, uvs, ts = [], [], [], []
    off = 0
    for v, n, uv, t in parts:
        vs.append(v)
        ns.append(n)
        uvs.append(uv)
        ts.append(t + off)
        off += len(v)
    return {
        "verts": np.concatenate(vs, axis=0),
        "nrm": np.concatenate(ns, axis=0),
        "uv": np.concatenate(uvs, axis=0),
        "subs": [np.concatenate(ts, axis=0)],
    }


def _extract_tris(desk_m, tris):
    used = np.unique(tris.flatten())
    remap = np.full(len(desk_m["verts"]), -1, dtype=np.int64)
    remap[used] = np.arange(len(used), dtype=np.int64)
    v = desk_m["verts"][used].copy()
    n = desk_m["nrm"][used].copy()
    uv = desk_m["uv"][used].copy()
    t = remap[tris].astype(np.int64)
    return v, n, uv, t


def split_computer_table(desk_m):
    """Return (static_desk_mesh, top_drawer_mesh, bottom_drawer_mesh) in MiSide level21 coordinates."""
    v = desk_m["verts"]
    tris = desk_m["subs"][0]
    tv = v[tris]
    cen = tv.mean(axis=1)
    vmin = tv.min(axis=1)
    vmax = tv.max(axis=1)

    in_x = (vmin[:, 0] >= -6.385) & (vmax[:, 0] <= -5.942)
    in_front_z = cen[:, 2] > -2.9735

    is_bot = in_front_z & in_x & (vmin[:, 1] >= 0.190) & (vmax[:, 1] <= 0.408)
    is_top = in_front_z & in_x & (vmin[:, 1] >= 0.455) & (vmax[:, 1] <= 0.674)
    is_static = ~(is_bot | is_top)

    assert int(is_top.sum()) > 100 and int(is_bot.sum()) > 100, (
        f"Unexpected drawer tri counts: top={is_top.sum()}, bot={is_bot.sum()}"
    )

    # 1. Static desk body + recessed interior cabinet compartments behind both drawer openings
    static_parts = [_extract_tris(desk_m, tris[is_static])]
    static_parts.extend(_recess_cavity_quads(-6.380, 0.460, -3.620, -5.947, 0.669, -2.974, INNER_UV))
    static_parts.extend(_recess_cavity_quads(-6.380, 0.195, -3.620, -5.947, 0.404, -2.974, INNER_UV))
    static_desk_m = _merge_mesh(static_parts)

    # 2. Build each 3D sliding drawer: authentic beveled front + knob + solid open-top white tray!
    def build_drawer(mask, y0, y1):
        parts = [_extract_tris(desk_m, tris[mask])]
        # Hollow open-top wooden drawer box tucked cleanly inside opening (clear of walls by 0.008)
        xl, xr = -6.370, -5.957
        zb, zf = -3.550, -2.974
        yb = y0 + 0.006
        yt = y1 - 0.016
        th = 0.014  # wall thickness
        # Back-side cap of front panel (so looking into pulled-out drawer sees clean white back of front panel!)
        parts.append(_quad([xl, yb, zf], [xr, yb, zf], [xr, yt, zf], [xl, yt, zf], [0, 0, -1], WHITE_UV))
        # Bottom floor slab
        parts.extend(_box_quads(xl, yb, zb, xr, yb + th, zf, WHITE_UV, skip_faces=("+z",)))
        # Left side wall
        parts.extend(_box_quads(xl, yb + th, zb, xl + th, yt, zf, WHITE_UV, skip_faces=("-y", "+z")))
        # Right side wall
        parts.extend(_box_quads(xr - th, yb + th, zb, xr, yt, zf, WHITE_UV, skip_faces=("-y", "+z")))
        # Back wall
        parts.extend(_box_quads(xl + th, yb + th, zb, xr - th, yt, zb + th, WHITE_UV, skip_faces=("-y", "-x", "+x")))
        return _merge_mesh(parts)

    top_drawer_m = build_drawer(is_top, 0.460, 0.669)
    bot_drawer_m = build_drawer(is_bot, 0.195, 0.404)
    return static_desk_m, top_drawer_m, bot_drawer_m


def _from_uyw(u, y, w, f_ax, f_sgn):
    """Map (u, y, w) -> (x, y, z) where w increases outward along f_sgn * f_ax."""
    coord = f_sgn * w
    if f_ax == 2:
        return [u, y, coord]
    return [coord, y, u]


def _nrm_uyw(nu, ny, nw, f_ax, f_sgn):
    nc = f_sgn * nw
    if f_ax == 2:
        return [nu, ny, nc]
    return [nc, ny, nu]


def _box_uyw(u0, y0, w0, u1, y1, w1, f_ax, f_sgn, uv_pt, skip_faces=()):
    """Axis-aligned solid box in (u, y, w) with outward normals (faces: -u,+u,-y,+y,-w,+w)."""
    p = lambda u, y, w: _from_uyw(u, y, w, f_ax, f_sgn)
    n = lambda nu, ny, nw: _nrm_uyw(nu, ny, nw, f_ax, f_sgn)
    out = []
    if "-u" not in skip_faces:
        out.append(_quad(p(u0, y0, w0), p(u0, y0, w1), p(u0, y1, w1), p(u0, y1, w0), n(-1, 0, 0), uv_pt))
    if "+u" not in skip_faces:
        out.append(_quad(p(u1, y0, w1), p(u1, y0, w0), p(u1, y1, w0), p(u1, y1, w1), n(1, 0, 0), uv_pt))
    if "-y" not in skip_faces:
        out.append(_quad(p(u0, y0, w0), p(u1, y0, w0), p(u1, y0, w1), p(u0, y0, w1), n(0, -1, 0), uv_pt))
    if "+y" not in skip_faces:
        out.append(_quad(p(u0, y1, w1), p(u1, y1, w1), p(u1, y1, w0), p(u0, y1, w0), n(0, 1, 0), uv_pt))
    if "-w" not in skip_faces:
        out.append(_quad(p(u1, y0, w0), p(u0, y0, w0), p(u0, y1, w0), p(u1, y1, w0), n(0, 0, -1), uv_pt))
    if "+w" not in skip_faces:
        out.append(_quad(p(u0, y0, w1), p(u1, y0, w1), p(u1, y1, w1), p(u0, y1, w1), n(0, 0, 1), uv_pt))
    return out


def _recess_uyw(u0, y0, w_back, u1, y1, w_front, f_ax, f_sgn, uv_pt):
    """5-sided inward-facing recess cavity in (u, y, w) open at +w (front)."""
    p = lambda u, y, w: _from_uyw(u, y, w, f_ax, f_sgn)
    n = lambda nu, ny, nw: _nrm_uyw(nu, ny, nw, f_ax, f_sgn)
    return [
        _quad(p(u0, y0, w_back), p(u0, y0, w_front), p(u0, y1, w_front), p(u0, y1, w_back), n(1, 0, 0), uv_pt),
        _quad(p(u1, y0, w_front), p(u1, y0, w_back), p(u1, y1, w_back), p(u1, y1, w_front), n(-1, 0, 0), uv_pt),
        _quad(p(u0, y0, w_front), p(u1, y0, w_front), p(u1, y0, w_back), p(u0, y0, w_back), n(0, 1, 0), uv_pt),
        _quad(p(u0, y1, w_back), p(u1, y1, w_back), p(u1, y1, w_front), p(u0, y1, w_front), n(0, -1, 0), uv_pt),
        _quad(p(u0, y0, w_back), p(u1, y0, w_back), p(u1, y1, w_back), p(u0, y1, w_back), n(0, 0, 1), uv_pt),
    ]


def split_furniture_drawers(m, front_dir: str, w_cut_coord: float, back_coord: float,
                            drawer_specs: list, tray_uv, inner_uv, front_uv=None):
    """Generic drawer splitter for MiSide furniture meshes.

    Parameters
    ----------
    m : dict with verts, nrm, uv, subs
    front_dir : one of '+X', '-X', '+Z', '-Z' (outward direction drawers slide open)
    w_cut_coord : source-space coordinate along front axis just BEHIND drawer front panels
    back_coord : source-space coordinate near interior back wall of furniture
    drawer_specs : list of (suffix, u0, u1, y0, y1) in source coords (u=X if front Z, u=Z if front X)
    tray_uv : (u, v) UV coordinate for wooden drawer tray
    inner_uv : (u, v) UV coordinate for cabinet interior recess walls
    front_uv : optional fallback UV if a drawer front face is synthesized

    Returns
    -------
    static_m : mesh dict (static furniture body with drawer openings + inner recesses)
    drawers : list of dicts {suffix, mesh, inner_lo, inner_hi, front_lo, front_hi, slide_dir_src}
    """
    f_ax = 2 if front_dir[1] == "Z" else 0
    u_ax = 0 if f_ax == 2 else 2
    f_sgn = 1.0 if front_dir[0] == "+" else -1.0

    v = m["verts"]
    tris = m["subs"][0]
    tv = v[tris]
    cen = tv.mean(axis=1)
    vmin = tv.min(axis=1)
    vmax = tv.max(axis=1)

    # Convert front-axis coordinates to outward w = f_sgn * coord
    w_cen = f_sgn * cen[:, f_ax]
    w_min = np.minimum(f_sgn * vmin[:, f_ax], f_sgn * vmax[:, f_ax])
    w_max = np.maximum(f_sgn * vmin[:, f_ax], f_sgn * vmax[:, f_ax])
    w_cut = f_sgn * w_cut_coord
    w_back = f_sgn * back_coord

    u_cen = cen[:, u_ax]
    u_lo = vmin[:, u_ax]
    u_hi = vmax[:, u_ax]
    y_cen = cen[:, 1]
    y_lo = vmin[:, 1]
    y_hi = vmax[:, 1]

    used_drawer_mask = np.zeros(len(tris), dtype=bool)
    static_recesses = []
    out_drawers = []

    for suffix, u0, u1, y0, y1 in drawer_specs:
        uw = u1 - u0
        yh = y1 - y0
        # Grab all drawer front panel + bevel + knob triangles strictly inside this drawer opening
        eps_u = 0.008
        eps_y = 0.008
        in_u = (u_lo >= u0 - eps_u) & (u_hi <= u1 + eps_u) & ((u_hi - u_lo) <= uw + 0.020)
        in_y = (y_lo >= y0 - eps_y) & (y_hi <= y1 + eps_y) & ((y_hi - y_lo) <= yh + 0.020)
        in_w = (w_cen >= w_cut - 0.004) & (w_min >= w_cut - 0.025)
        dmask = in_u & in_y & in_w & (~used_drawer_mask)
        used_drawer_mask |= dmask

        # Recess cavity inside static body (slightly inset so never Z-fights outer side walls)
        w_cav_front = w_cut + 0.002
        w_cav_back = w_back + 0.025
        static_recesses.extend(_recess_uyw(u0 + 0.003, y0 + 0.003, w_cav_back, u1 - 0.003, y1 - 0.003, w_cav_front, f_ax, f_sgn, inner_uv))

        # Drawer 3D mesh: extracted front + knobs + solid open-top 5-sided tray
        d_parts = []
        if np.any(dmask):
            d_parts.append(_extract_tris(m, tris[dmask]))
            front_pts = v[tris[dmask].flatten()]
            w_front_max = float((f_sgn * front_pts[:, f_ax]).max())
        else:
            w_front_max = w_cut + 0.020
            if front_uv is not None:
                p = lambda u, y, w: _from_uyw(u, y, w, f_ax, f_sgn)
                n = lambda nu, ny, nw: _nrm_uyw(nu, ny, nw, f_ax, f_sgn)
                d_parts.append(_quad(p(u0, y0, w_front_max), p(u1, y0, w_front_max), p(u1, y1, w_front_max), p(u0, y1, w_front_max), n(0, 0, 1), front_uv))

        # Open-top wooden tray tucked cleanly inside the recess (0.009 clearance from cavity walls)
        pad = 0.009
        th = 0.012
        tu0, tu1 = u0 + pad, u1 - pad
        ty0, ty1 = y0 + pad, y1 - 0.014
        tw_front = w_cut + 0.001
        # Tray depth = ~78% of cabinet depth (capped nicely)
        depth = max(0.18, (w_cav_front - w_cav_back) * 0.84)
        tw_back = tw_front - depth
        p = lambda u, y, w: _from_uyw(u, y, w, f_ax, f_sgn)
        n = lambda nu, ny, nw: _nrm_uyw(nu, ny, nw, f_ax, f_sgn)

        # Back face of drawer front panel (facing -w inside tray)
        d_parts.append(_quad(p(tu1, ty0, tw_front), p(tu0, ty0, tw_front), p(tu0, ty1, tw_front), p(tu1, ty1, tw_front), n(0, 0, -1), tray_uv))
        # Bottom slab
        d_parts.extend(_box_uyw(tu0, ty0, tw_back, tu1, ty0 + th, tw_front, f_ax, f_sgn, tray_uv, skip_faces=("+w",)))
        # Left wall (-u)
        d_parts.extend(_box_uyw(tu0, ty0 + th, tw_back, tu0 + th, ty1, tw_front, f_ax, f_sgn, tray_uv, skip_faces=("-y", "+w")))
        # Right wall (+u)
        d_parts.extend(_box_uyw(tu1 - th, ty0 + th, tw_back, tu1, ty1, tw_front, f_ax, f_sgn, tray_uv, skip_faces=("-y", "+w")))
        # Back wall (-w)
        d_parts.extend(_box_uyw(tu0 + th, ty0 + th, tw_back, tu1 - th, ty1, tw_back + th, f_ax, f_sgn, tray_uv, skip_faces=("-y", "-u", "+u")))

        dm = _merge_mesh(d_parts)

        # Compute exact interior floor & usable interior volume in source coords
        i_pts = np.array([
            _from_uyw(tu0 + th, ty0 + th, tw_back + th, f_ax, f_sgn),
            _from_uyw(tu1 - th, ty1, tw_front, f_ax, f_sgn),
        ], dtype=np.float64)
        inner_lo = i_pts.min(axis=0)
        inner_hi = i_pts.max(axis=0)

        # Front panel interaction box (thin front face + handle so open drawer NEVER blocks pickup raycasts inside!)
        f_pts = np.array([
            _from_uyw(u0, y0, tw_front - 0.015, f_ax, f_sgn),
            _from_uyw(u1, y1, w_front_max + 0.010, f_ax, f_sgn),
        ], dtype=np.float64)
        front_lo = f_pts.min(axis=0)
        front_hi = f_pts.max(axis=0)

        # Bottom floor collider box (thin slab supporting items inside tray)
        b_pts = np.array([
            _from_uyw(tu0, ty0, tw_back, f_ax, f_sgn),
            _from_uyw(tu1, ty0 + th, tw_front, f_ax, f_sgn),
        ], dtype=np.float64)
        floor_lo = b_pts.min(axis=0)
        floor_hi = b_pts.max(axis=0)

        slide_dir = np.zeros(3, dtype=np.float64)
        slide_dir[f_ax] = f_sgn * (depth * 0.78)

        out_drawers.append({
            "suffix": suffix,
            "mesh": dm,
            "extracted_tris": int(dmask.sum()),
            "inner_lo": inner_lo,
            "inner_hi": inner_hi,
            "front_lo": front_lo,
            "front_hi": front_hi,
            "floor_lo": floor_lo,
            "floor_hi": floor_hi,
            "slide_delta_src": slide_dir,
        })

    static_parts = [_extract_tris(m, tris[~used_drawer_mask])]
    static_parts.extend(static_recesses)
    static_m = _merge_mesh(static_parts)
    return static_m, out_drawers


# Canonical per-furniture drawer specifications for MiSide level21 meshes
FURNITURE_DRAWER_SPECS = {
    # LongTumb (rid=8014, BedRoom LongTumb, 4 drawers, front -Z at 2.441, body back 2.930)
    8014: {
        "front_dir": "-Z", "w_cut": 2.456, "back": 2.925,
        "tray_uv": (0.331, 0.758), "inner_uv": (0.741, 0.410),
        "drawers": [
            ("TL", -8.344, -7.650, 0.404, 0.596),
            ("TR", -7.621, -6.927, 0.404, 0.596),
            ("BL", -8.344, -7.650, 0.184, 0.375),
            ("BR", -7.621, -6.927, 0.184, 0.375),
        ],
    },
    # MakeupVanity (rid=8022, Bedroom MUTable, 3 drawers, front +X at -10.224, body back -10.885)
    8022: {
        "front_dir": "+X", "w_cut": -10.231, "back": -10.875,
        "tray_uv": (0.749, 0.337), "inner_uv": (0.070, 0.186),
        "drawers": [
            ("L", -1.664, -1.220, 0.835, 0.971),
            ("M", -1.201, -0.750, 0.835, 0.971),
            ("R", -0.731, -0.287, 0.835, 0.971),
        ],
    },
    # Bedtumb (rid=8273, BedroomBedtumb, 1 top drawer, front +Z at -3.307, body back -3.805)
    8273: {
        "front_dir": "+Z", "w_cut": -3.322, "back": -3.795,
        "tray_uv": (0.653, 0.377), "inner_uv": (0.530, 0.371),
        "drawers": [
            ("Top", -8.956, -8.548, 0.525, 0.627),
        ],
    },
    # TumbBedroom (rid=8323, TumbBedroom, 4 stacked drawers, front -X at -4.863, body back -4.312)
    8323: {
        "front_dir": "-X", "w_cut": -4.847, "back": -4.320,
        "tray_uv": (0.739, 0.659), "inner_uv": (0.537, 0.398),
        "drawers": [
            ("D1", -1.106, -0.656, 0.802, 0.958),
            ("D2", -1.106, -0.656, 0.596, 0.752),
            ("D3", -1.106, -0.656, 0.391, 0.546),
            ("D4", -1.106, -0.656, 0.185, 0.340),
        ],
    },
    # SofaTumb1 (rid=8181, SofaTumb, 1 drawer, front -X at -1.541, body back -1.102)
    8181: {
        "front_dir": "-X", "w_cut": -1.535, "back": -1.115,
        "tray_uv": (0.372, 0.707), "inner_uv": (0.536, 0.392),
        "drawers": [
            ("Top", 0.440, 0.948, 0.698, 0.852),
        ],
    },
    # SofaTumb2 (rid=7400, SofaTumb, 1 drawer, front -Z at 2.560, body back 3.002)
    7400: {
        "front_dir": "-Z", "w_cut": 2.566, "back": 2.988,
        "tray_uv": (0.372, 0.707), "inner_uv": (0.536, 0.392),
        "drawers": [
            ("Top", -2.070, -1.562, 0.698, 0.852),
        ],
    },
    # CornerTumb (rid=8148, CornerTumb, 2 stacked drawers, front -X at 4.440, body back 4.927)
    8148: {
        "front_dir": "-X", "w_cut": 4.446, "back": 4.915,
        "tray_uv": (0.400, 0.725), "inner_uv": (0.739, 0.219),
        "drawers": [
            ("Top", -0.832, -0.498, 0.596, 0.724),
            ("Bot", -0.832, -0.498, 0.238, 0.562),
        ],
    },
    # West_KitchenTumb (rid=8193, KitchenTumbs2, 3 wide drawers, front +X at 5.822, body back 5.340)
    8193: {
        "front_dir": "+X", "w_cut": 5.816, "back": 5.352,
        "tray_uv": (0.453, 0.857), "inner_uv": (0.177, 0.898),
        "drawers": [
            ("Top", 2.526, 3.680, 0.684, 0.916),
            ("Mid", 2.526, 3.680, 0.419, 0.651),
            ("Bot", 2.526, 3.680, 0.155, 0.386),
        ],
    },
    # North_TumbWindow (rid=8217, KitchenTumbs, 2 wide drawers, front -X at 9.791, recessed blue glass at 9.8117, body back 10.259)
    8217: {
        "front_dir": "-X", "w_cut": 9.818, "back": 10.246,
        "tray_uv": (0.117, 0.329), "inner_uv": (0.426, 0.398),
        "drawers": [
            ("Top", 2.656, 3.448, 0.520, 0.853),
            ("Bot", 2.656, 3.448, 0.151, 0.485),
        ],
    },
    # Cappie LivingRoomBigTumb (level9 rid=8519, 3 FULL-WIDTH drawers with 2 knobs each, front -Z at 2.469..2.527, body back 3.070)
    # Exact drawer front outer bezel spans X=[-24.7746..-23.4408] (cabinet side pillars sit outside at <=-24.7800 and >=-23.4353,
    # horizontal divider bars sit flush at Z=2.5273 strictly between drawer Y bands). Use w_cut=2.526 so all front faces,
    # outer bevel strips (Z=2.5053..2.5273), and knobs detach cleanly as 1 intact piece while keeping cabinet dividers static!
    8519: {
        "front_dir": "-Z", "w_cut": 2.526, "back": 3.055,
        "tray_uv": (0.443, 0.152), "inner_uv": (0.423, 0.243),
        "drawers": [
            ("Top", -24.775, -23.441, 0.781, 1.088),
            ("Mid", -24.775, -23.441, 0.456, 0.763),
            ("Bot", -24.775, -23.441, 0.129, 0.436),
        ],
    },
    # Cappie SofaTumb 1 (level9 rid=9497, 1 top drawer, front -Z at 0.172..0.217, body back 0.647)
    9497: {
        "front_dir": "-Z", "w_cut": 0.222, "back": 0.635,
        "tray_uv": (0.372, 0.707), "inner_uv": (0.536, 0.392),
        "drawers": [
            ("Top", -22.340, -21.792, 0.682, 0.865),
        ],
    },
}


_SPLIT_CACHE = {}


def get_split_furniture(scene, rid: int):
    """Cached split of any registered drawer furniture mesh in MiSide level21/level9."""
    key = (id(scene), rid)
    if key not in _SPLIT_CACHE:
        spec = FURNITURE_DRAWER_SPECS[rid]
        m = scene.mesh(rid)
        static_m, drawers = split_furniture_drawers(
            m,
            front_dir=spec["front_dir"],
            w_cut_coord=spec["w_cut"],
            back_coord=spec["back"],
            drawer_specs=spec["drawers"],
            tray_uv=spec["tray_uv"],
            inner_uv=spec["inner_uv"],
            front_uv=spec["tray_uv"],
        )
        _SPLIT_CACHE[key] = (m["mats"][0], static_m, drawers)
    return _SPLIT_CACHE[key]


def make_wire_tube(points, radius=0.007, sides=6):
    """Build a smooth closed 3D cable tube along a polyline in MiSide coords (material: Wires)."""
    pts = np.array(points, dtype=np.float64)
    N = len(pts)
    verts, nrms, uvs, tris = [], [], [], []
    tangents = []
    for i in range(N):
        if i == 0:
            t = pts[1] - pts[0]
        elif i == N - 1:
            t = pts[-1] - pts[-2]
        else:
            t = pts[i + 1] - pts[i - 1]
        t = t / max(np.linalg.norm(t), 1e-8)
        tangents.append(t)
    up = np.array([0.0, 0.0, 1.0]) if abs(tangents[0][2]) < 0.8 else np.array([1.0, 0.0, 0.0])
    u_vec = np.cross(tangents[0], up)
    u_vec /= max(np.linalg.norm(u_vec), 1e-8)
    v_vec = np.cross(tangents[0], u_vec)
    rings = []
    for i in range(N):
        t = tangents[i]
        u_vec = u_vec - np.dot(u_vec, t) * t
        u_vec /= max(np.linalg.norm(u_vec), 1e-8)
        v_vec = np.cross(t, u_vec)
        ring = []
        for s in range(sides):
            ang = 2.0 * np.pi * s / sides
            n = np.cos(ang) * u_vec + np.sin(ang) * v_vec
            p = pts[i] + radius * n
            ring.append(len(verts))
            verts.append(p)
            nrms.append(n)
            uvs.append([0.5, 0.5])
        rings.append(ring)
    for i in range(N - 1):
        r0, r1 = rings[i], rings[i + 1]
        for s in range(sides):
            sn = (s + 1) % sides
            tris.append([r0[s], r0[sn], r1[sn]])
            tris.append([r0[s], r1[sn], r1[s]])
    v_arr = np.array(verts, dtype=np.float64)
    n_arr = np.array(nrms, dtype=np.float64)
    u_arr = np.array(uvs, dtype=np.float64)
    t_arr = _fix_winding(v_arr, n_arr, np.array(tris, dtype=np.int64))
    return {"verts": v_arr, "nrm": n_arr, "uv": u_arr, "subs": [t_arr]}
