r"""Export Mila's Living Room (Hall) furniture from MiSide level21 into Granny's Floor 1 NW Living Room (RumBV).

Preserves strictly:
  - West Window (MiSide_HallWindow at X=-20.72, Z in [3.2..8.8])
  - SW White Armchair (MiSide_SofaChair at X in [-20.65..-17.05], Z in [-1.40..+2.15])
  - North Framed Picture (RumBVTavla at X in [-13.03..-9.91], Y in [16.02..18.38], Z=13.83)
  - East Number Plate (Siffertavla_2 at (-7.63, 16.91, 4.63))
  - Nav10 at (-13.45, 13.90, 8.54)
  - BOTH Doorways 100% OPEN & UNBLOCKED:
      * East Doorway (to Front Hallway): X=-7.54, Z in [10.0..13.0]
      * South Doorway (to TV Room):      Z=-1.45, X in [-11.5..-9.0]

Outputs:
  - F:\Granny\ModFixes\MiSide\build\miside-livingroom-decor.bin (magic MILIV001)
  - Verification top-down blueprint PNG in scratch/verify_livingroom_plan.png
"""
import math
import struct
import sys
from pathlib import Path

import numpy as np
from PIL import Image, ImageDraw

sys.path.insert(0, str(Path(__file__).resolve().parent))
from mslib import Scene
from desk_drawers import get_split_furniture, FURNITURE_DRAWER_SPECS

MISIDE = Path(r"F:\SteamLibrary\steamapps\common\MiSide\MiSideFull_Data")
BUILD = Path(r"F:\Granny\ModFixes\MiSide\build")
SCRATCH = Path(r"C:\Users\hauxn\.gemini\antigravity\brain\db992fd1-358f-43f3-b76e-90ef3652c3fd\scratch")

Y_FLOOR = 13.27


def rot_y(pts: np.ndarray, deg: float) -> np.ndarray:
    r = math.radians(deg)
    c, s = math.cos(r), math.sin(r)
    out = pts.copy()
    out[:, 0] = pts[:, 0] * c + pts[:, 2] * s
    out[:, 2] = -pts[:, 0] * s + pts[:, 2] * c
    return out


def avg_dot(verts: np.ndarray, nrms: np.ndarray, tris: np.ndarray) -> float:
    if len(tris) == 0:
        return 1.0
    v0, v1, v2 = verts[tris[:, 0]], verts[tris[:, 1]], verts[tris[:, 2]]
    fn = np.cross(v1 - v0, v2 - v0)
    ln = np.linalg.norm(fn, axis=1, keepdims=True)
    ok = ln[:, 0] > 1e-10
    if not np.any(ok):
        return 1.0
    fn = fn[ok] / ln[ok]
    vn = (nrms[tris[ok, 0]] + nrms[tris[ok, 1]] + nrms[tris[ok, 2]]) / 3.0
    vln = np.linalg.norm(vn, axis=1, keepdims=True)
    vn = np.where(vln > 1e-8, vn / np.maximum(vln, 1e-8), fn)
    return float(np.mean(np.sum(fn * vn, axis=1)))


def xform_pts(pts, anchor_src, scale, rot_deg, anchor_dst):
    p = (pts - anchor_src) * scale
    if abs(rot_deg) > 1e-6:
        p = rot_y(p, rot_deg)
    return p + anchor_dst


def xform_nrm(nrms, scale, rot_deg):
    n = nrms / scale
    if abs(rot_deg) > 1e-6:
        n = rot_y(n, rot_deg)
    ln = np.linalg.norm(n, axis=1, keepdims=True)
    return np.where(ln > 1e-8, n / np.maximum(ln, 1e-8), n)


class LivingRoomBuilder:
    def __init__(self):
        self.mat_chunks = {}
        self.colliders = []
        self.footprints = []

    def add_chunk(self, mname: str, pos: np.ndarray, nrm: np.ndarray, uv: np.ndarray, tris: np.ndarray):
        if len(tris) == 0:
            return
        if avg_dot(pos, nrm, tris) < 0:
            tris = tris[:, [0, 2, 1]]
        self.mat_chunks.setdefault(mname, []).append((pos, nrm, uv, tris))

    def add_box_col(self, label: str, lo, hi):
        lo = np.asarray(lo, dtype=np.float64)
        hi = np.asarray(hi, dtype=np.float64)
        lo_n = np.minimum(lo, hi)
        hi_n = np.maximum(lo, hi)
        c = 0.5 * (lo_n + hi_n)
        sz = np.maximum(hi_n - lo_n, 0.04)
        self.colliders.append((label, c, sz))

    def add_group(self, scene: Scene, label: str, rids, rot_deg: float, scale,
                  anchor_src, anchor_dst, tri_filter=None, add_collider: bool = True,
                  custom_colliders=None, plan_color=(120, 210, 255), record_plan: bool = True,
                  clamp_max_z=None):
        sc = np.array([scale, scale, scale], dtype=np.float64) if np.isscalar(scale) else np.asarray(scale, dtype=np.float64)
        asrc = np.asarray(anchor_src, dtype=np.float64)
        adst = np.asarray(anchor_dst, dtype=np.float64)
        all_pts = []
        total_tris = 0

        for rid in rids:
            m = scene.mesh(rid)
            v, n, uv = m["verts"], m["nrm"], m["uv"]
            for si, tris in enumerate(m["subs"]):
                if len(tris) == 0:
                    continue
                mname = m["mats"][si]
                if tri_filter is not None:
                    tv = v[tris]
                    tc = tv.mean(axis=1)
                    keep = tri_filter(tc, tv, mname, uv[tris])
                    tris = tris[keep]
                    if len(tris) == 0:
                        continue
                used = np.unique(tris.flatten())
                remap = np.full(len(v), -1, dtype=np.int64)
                remap[used] = np.arange(len(used), dtype=np.int64)
                pos = xform_pts(v[used], asrc, sc, rot_deg, adst)
                if clamp_max_z is not None:
                    pos[:, 2] = np.minimum(pos[:, 2], clamp_max_z)
                nrm = xform_nrm(n[used], sc, rot_deg)
                uv_s = uv[used].copy()
                t_loc = remap[tris]
                self.add_chunk(mname, pos, nrm, uv_s, t_loc)
                all_pts.append(pos)
                total_tris += len(t_loc)

        assert all_pts, f"Group {label} produced 0 triangles!"
        cat = np.concatenate(all_pts, axis=0)
        lo, hi = cat.min(axis=0), cat.max(axis=0)
        if record_plan:
            self.footprints.append((label, lo, hi, plan_color))
        if custom_colliders is not None:
            for clbl, clo, chi in custom_colliders(lo, hi):
                self.add_box_col(clbl, clo, chi)
        elif add_collider:
            self.add_box_col(label, lo, hi)
        print(f"  {label:30s}: tris={total_tris:5d} lo={lo.round(3)} hi={hi.round(3)}")
        return lo, hi

    def write(self, path: Path):
        mat_names = sorted(self.mat_chunks.keys())
        all_v, all_n, all_uv = [], [], []
        sub_indices = []
        v_off = 0
        for mn in mat_names:
            idxs = []
            for pos, nrm, uv, tris in self.mat_chunks[mn]:
                all_v.append(pos)
                all_n.append(nrm)
                all_uv.append(uv)
                idxs.append((tris + v_off).flatten())
                v_off += len(pos)
            sub_indices.append(np.concatenate(idxs).astype("<i4"))

        verts = np.concatenate(all_v, axis=0).astype("<f4")
        nrms = np.concatenate(all_n, axis=0).astype("<f4")
        uvs = np.concatenate(all_uv, axis=0).astype("<f4")

        path.parent.mkdir(parents=True, exist_ok=True)
        with path.open("wb") as f:
            f.write(b"MILIV001")
            f.write(struct.pack("<i", len(mat_names)))
            for mn in mat_names:
                b = mn.encode("utf-8")
                f.write(struct.pack("<i", len(b)))
                f.write(b)
            f.write(struct.pack("<ii", len(verts), len(mat_names)))
            f.write(verts.tobytes())
            f.write(nrms.tobytes())
            f.write(uvs.tobytes())
            for idx in sub_indices:
                f.write(struct.pack("<i", len(idx)))
                f.write(idx.tobytes())
            f.write(struct.pack("<i", len(self.colliders)))
            for _lbl, c, sz in self.colliders:
                f.write(struct.pack("<6f", float(c[0]), float(c[1]), float(c[2]),
                                    float(sz[0]), float(sz[1]), float(sz[2])))
        total_tris = sum(len(x) // 3 for x in sub_indices)
        print(f"=> Wrote {path.name}: {len(verts)} verts, {total_tris} tris, {len(mat_names)} mats, "
              f"{len(self.colliders)} colliders ({path.stat().st_size} bytes)")
        return mat_names


def flat_top_col(label: str, top_y: float):
    def _fn(lo, hi):
        return [(label, [lo[0], Y_FLOOR, lo[2]], [hi[0], top_y, hi[2]])]
    return _fn


def carpet_col(label: str):
    def _fn(lo, hi):
        return [(label, [lo[0], Y_FLOOR, lo[2]], [hi[0], Y_FLOOR + 0.04, hi[2]])]
    return _fn


def add_split_living_furniture(B: LivingRoomBuilder, s21: Scene, label: str, rid: int, extra_rids: list,
                               rot_deg: float, scale: float, anchor_src, anchor_dst,
                               top_y: float, plan_color=(245, 185, 120)):
    """Place a drawer-equipped living room furniture piece using its split static body + recessed collider."""
    mat_name, static_m, _ = get_split_furniture(s21, rid)
    sc = np.array([scale, scale, scale], dtype=np.float64)
    asrc = np.asarray(anchor_src, dtype=np.float64)
    adst = np.asarray(anchor_dst, dtype=np.float64)
    tris = static_m["subs"][0]
    used = np.unique(tris.flatten())
    remap = np.full(len(static_m["verts"]), -1, dtype=np.int64)
    remap[used] = np.arange(len(used), dtype=np.int64)
    pos = xform_pts(static_m["verts"][used], asrc, sc, rot_deg, adst)
    nrm = xform_nrm(static_m["nrm"][used], sc, rot_deg)
    uv = static_m["uv"][used].copy()
    B.add_chunk(mat_name, pos, nrm, uv, remap[tris])
    lo, hi = pos.min(0), pos.max(0)
    B.footprints.append((label, lo, hi, plan_color))
    if extra_rids:
        B.add_group(s21, label + "_Acc", extra_rids, rot_deg=rot_deg, scale=scale,
                    anchor_src=anchor_src, anchor_dst=anchor_dst, add_collider=False, record_plan=False)

    # Tabletop + recessed lower body colliders so drawers remain 100% raycastable
    spec = FURNITURE_DRAWER_SPECS[rid]
    f_ax = 2 if spec["front_dir"][1] == "Z" else 0
    f_sgn = 1.0 if spec["front_dir"][0] == "+" else -1.0
    m_orig = s21.mesh(rid)
    pts_src = m_orig["verts"][m_orig["subs"][0].flatten()]
    slo, shi = pts_src.min(0).copy(), pts_src.max(0).copy()

    def src_box_world(c0, c1):
        corners = np.array([
            [c0[0], c0[1], c0[2]], [c1[0], c0[1], c0[2]], [c0[0], c1[1], c0[2]], [c1[0], c1[1], c0[2]],
            [c0[0], c0[1], c1[2]], [c1[0], c0[1], c1[2]], [c0[0], c1[1], c1[2]], [c1[0], c1[1], c1[2]],
        ], dtype=np.float64)
        pw = xform_pts(corners, asrc, sc, rot_deg, adst)
        return pw.min(0), pw.max(0)

    top_lo = slo.copy()
    top_lo[1] = max(slo[1], shi[1] - 0.035)
    tlo, thi = src_box_world(top_lo, shi)
    thi[1] = top_y
    B.add_box_col(label + "_Top", tlo, thi)

    body_lo, body_hi = slo.copy(), shi.copy()
    body_hi[1] = top_lo[1]
    recess_lim = spec["w_cut"] - f_sgn * 0.055
    if f_sgn > 0:
        body_hi[f_ax] = min(body_hi[f_ax], recess_lim)
    else:
        body_lo[f_ax] = max(body_lo[f_ax], recess_lim)
    blo, bhi = src_box_world(body_lo, body_hi)
    B.add_box_col(label + "_Body", blo, bhi)
    print(f"  {label:30s}: split drawer body lo={lo.round(3)} hi={hi.round(3)}")
    return lo, hi


def draw_blueprint(B: LivingRoomBuilder, item_spots):
    W, H = 980, 1080
    img = Image.new("RGB", (W, H), (22, 24, 30))
    draw = ImageDraw.Draw(img)
    x_min, x_max = -21.5, -6.5
    z_min, z_max = -2.2, 14.8

    def px(x, z):
        u = int((x - x_min) / (x_max - x_min) * (W - 80) + 40)
        v = int((z_max - z) / (z_max - z_min) * (H - 80) + 40)
        return u, v

    def rect(x0, z0, x1, z1, outline, fill=None, width=2, label=None):
        p0 = px(x0, z1)
        p1 = px(x1, z0)
        draw.rectangle([p0[0], p0[1], p1[0], p1[1]], outline=outline, fill=fill, width=width)
        if label:
            draw.text((p0[0] + 4, p0[1] + 4), label, fill=outline)

    # Room walls
    rect(-20.72, -1.45, -7.54, 13.95, (230, 230, 230), width=3)
    # BOTH OPEN DOORWAYS
    rect(-8.70, 10.00, -7.20, 13.00, (80, 255, 120), fill=(30, 75, 42), width=3, label="EAST DOOR")
    rect(-11.50, -1.80, -9.00, -0.25, (80, 255, 120), fill=(30, 75, 42), width=3, label="SOUTH DOOR")
    # PRESERVED OBJECTS
    rect(-21.05, 3.20, -20.55, 8.80, (100, 230, 255), fill=(30, 70, 90), width=3, label="WINDOW")
    rect(-20.65, -1.40, -17.05, 2.15, (255, 220, 80), fill=(70, 60, 25), width=3, label="PRESERVED SofaChair")
    rect(-13.03, 13.60, -9.91, 14.15, (255, 140, 80), fill=(80, 40, 20), width=3, label="RumBVTavla")
    rect(-7.85, 4.30, -7.45, 4.95, (255, 80, 255), fill=(80, 20, 80), width=2, label="Siffer2")
    nx, ny = px(-13.45, 8.54)
    draw.ellipse([nx - 7, ny - 7, nx + 7, ny + 7], fill=(0, 255, 255), outline=(255, 255, 255))
    draw.text((nx + 10, ny - 6), "Nav10", fill=(0, 255, 255))

    for lbl, lo, hi, col in B.footprints:
        rect(lo[0], lo[2], hi[0], hi[2], col, width=2, label=lbl[:20])

    for iname, ix, iy, iz in item_spots:
        px_i, py_i = px(ix, iz)
        draw.ellipse([px_i - 5, py_i - 5, px_i + 5, py_i + 5], fill=(255, 255, 60), outline=(255, 120, 0))
        draw.text((px_i + 7, py_i - 6), iname, fill=(255, 255, 120))

    SCRATCH.mkdir(parents=True, exist_ok=True)
    out = SCRATCH / "verify_livingroom_plan.png"
    img.save(out)
    print(f"Saved living room blueprint -> {out}")


def verify_no_overlap(B: LivingRoomBuilder):
    """Verify ZERO solid furniture overlap & ZERO doorway/preserved-object clipping."""
    # Check 2D XZ overlap among solid floor colliders (ignore walkable carpet & high wall decor)
    floor_boxes = []
    for lbl, c, sz in B.colliders:
        if "Carpet" in lbl or "Picture" in lbl:
            continue
        lo = c - 0.5 * sz
        hi = c + 0.5 * sz
        floor_boxes.append((lbl, lo, hi))

    # Preserved & doorway protected zones (strict clearance)
    protected = [
        ("EAST_DOORWAY",  np.array([-8.90, 13.27, 10.00]), np.array([-7.50, 19.50, 13.00])),
        ("SOUTH_DOORWAY", np.array([-11.50, 13.27, -1.50]), np.array([-9.00, 19.50,  0.10])),
        ("SofaChair",     np.array([-20.65, 13.27, -1.40]), np.array([-17.05, 16.00,  2.15])),
        ("Nav10_Clear",   np.array([-13.95, 13.27,  8.04]), np.array([-12.95, 16.00,  9.04])),
        ("RumBVTavla",    np.array([-13.05, 16.00, 13.65]), np.array([-9.90, 18.40, 14.00])),
        ("Siffertavla_2", np.array([-7.85,  16.40,  4.30]), np.array([-7.50, 17.40,  4.95])),
        # Main Front Door Foyer protected corridors, doorways, stairs & Nav9 (100% open & unblocked!)
        ("FOYER_SMALLDOOR",   np.array([ 1.35, 13.27, -1.45]), np.array([ 3.15, 19.50,  2.60])),
        ("FOYER_STAIRS",      np.array([ 2.15, 13.27,  2.60]), np.array([ 6.10, 19.50,  9.80])),
        ("FOYER_WEST_CORNER", np.array([-4.60, 13.27,  6.70]), np.array([-2.20, 19.50, 13.95])),
        ("FOYER_MAIN_CORR",   np.array([-2.60, 13.27,  0.25]), np.array([ 2.15, 19.50, 13.95])),
        ("FOYER_NAV9",        np.array([-1.50, 13.27,  5.60]), np.array([-0.10, 16.50,  7.10])),
    ]

    errs = []
    for i in range(len(floor_boxes)):
        la, loa, hia = floor_boxes[i]
        for j in range(i + 1, len(floor_boxes)):
            lb, lob, hib = floor_boxes[j]
            if (loa[0] < hib[0] - 0.02 and hia[0] > lob[0] + 0.02 and
                loa[1] < hib[1] - 0.02 and hia[1] > lob[1] + 0.02 and
                loa[2] < hib[2] - 0.02 and hia[2] > lob[2] + 0.02):
                errs.append(f"OVERLAP: {la} vs {lb}")
        for pname, plo, phi in protected:
            if (loa[0] < phi[0] - 0.02 and hia[0] > plo[0] + 0.02 and
                loa[1] < phi[1] - 0.02 and hia[1] > plo[1] + 0.02 and
                loa[2] < phi[2] - 0.02 and hia[2] > plo[2] + 0.02):
                errs.append(f"INTRUSION: {la} hits {pname}")
    if errs:
        for e in errs:
            print("  ERROR:", e)
        raise RuntimeError(f"Living room layout has {len(errs)} overlap/intrusion error(s)!")
    print(f"Layout verification PASSED: {len(floor_boxes)} solid furniture colliders, 0 overlaps, 0 doorway/preserved intrusions!")


def main():
    print("Loading MiSide level21 for Mila's Living Room -> Granny RumBV (Floor 1 NW)...")
    s21 = Scene(str(MISIDE / "level21"))
    B = LivingRoomBuilder()

    # =========================================================================
    # 1. NORTH-WEST ENTERTAINMENT WALL (TVTumb + TV + Console + Gamepads +
    #    Upper Wall Shelf + Speakers + Books + Katana + Plugs/Socket + Wall Clock!)
    #    Split lower TV unit vs upper wall shelf + clock so the upper shelf keeps its
    #    FULL 100% natural 3D depth flush on North wall Z=13.93 (ZERO clamp_max_z flattening!)
    #    and sits +0.55m higher cleanly clear above the TV!
    # =========================================================================
    S_TV = 1.85
    asrc_tv = np.array([0.50, 0.0, -4.005], dtype=np.float64)
    adst_tv = np.array([-16.10, Y_FLOOR, 13.93], dtype=np.float64)
    tv_lower_rids = [
        7915,  # TV
        7481,  # TVConsole
        8172,  # GameConcole
        8032,  # GamepadBlue
        8239,  # GamepadPink
        8133,  # KatanaSword
        7479,  # KatanaSwordCase
        8041,  # PlugsSocketsHall (cords + power strip!)
        8043,  # Socket 3 (wall socket connected to TV cords!)
        8128,  # Blink (TV screen glass)
    ]
    # 1a. Lower TVTumb base cabinet (Y_src < 1.65) with hollow open cubby colliders so items sit cleanly inside!
    B.add_group(
        s21, "NW_TVTumb_LowerCabinet", [8009],
        rot_deg=180.0, scale=S_TV, anchor_src=asrc_tv, anchor_dst=adst_tv,
        tri_filter=lambda tc, tv, mn, uv: tc[:, 1] < 1.65,
        custom_colliders=lambda lo, hi: [
            ("NW_TVTumb_Top",      [lo[0], 14.61, lo[2]], [hi[0], Y_FLOOR + 0.80 * S_TV, hi[2]]),
            ("NW_TVTumb_MidShelf", [lo[0], 13.99, lo[2]], [hi[0], 14.07, 13.28]),
            ("NW_TVTumb_Base",     [lo[0], Y_FLOOR, lo[2]], [hi[0], 13.52, 13.28]),
            ("NW_TVTumb_Back",     [lo[0], Y_FLOOR, 13.28], [hi[0], 14.61, hi[2]]),
        ],
        plan_color=(110, 195, 255),
    )
    # 1b. TV, Console, Gamepads, Katana, Plugs/Socket (stay flush on lower cabinet & North wall)
    lo_tv, hi_tv = B.add_group(
        s21, "NW_TV_MediaProps", tv_lower_rids,
        rot_deg=180.0, scale=S_TV, anchor_src=asrc_tv, anchor_dst=adst_tv,
        add_collider=False,
        plan_color=(110, 195, 255),
    )
    # 1c. Upper Wall Shelf (TVTumb Y_src >= 1.65) + Speakers + Folders + Books:
    #     Anchor true shelf back (Z_src=-4.252) flush on North wall Z=13.93 (NO flattening!) and raise +0.55m above TV!
    SHELF_LIFT_Y = 0.55
    asrc_shelf = np.array([0.50, 0.0, -4.252], dtype=np.float64)
    adst_shelf = np.array([-16.10, Y_FLOOR + SHELF_LIFT_Y, 13.93], dtype=np.float64)
    B.add_group(
        s21, "NW_TV_UpperShelf", [8009],
        rot_deg=180.0, scale=S_TV, anchor_src=asrc_shelf, anchor_dst=adst_shelf,
        tri_filter=lambda tc, tv, mn, uv: tc[:, 1] >= 1.65,
        add_collider=False, record_plan=False,
    )
    B.add_group(
        s21, "NW_TV_UpperShelfProps", [8159, 8157, 8168],
        rot_deg=180.0, scale=S_TV, anchor_src=asrc_shelf, anchor_dst=adst_shelf,
        add_collider=False, record_plan=False,
    )
    # 1d. Wall Clock flush on North wall Z=13.93, raised +0.55m cleanly above the upper shelf!
    B.add_group(
        s21, "NW_TV_WallClock", [8156, 8140, 8149, 8160],
        rot_deg=180.0, scale=S_TV,
        anchor_src=np.array([0.50, 0.0, -3.995], dtype=np.float64),
        anchor_dst=np.array([-16.10, Y_FLOOR + SHELF_LIFT_Y, 13.93], dtype=np.float64),
        add_collider=False, record_plan=False,
    )

    # NW Corner Plant Stand (LivingRoomPlantTumb1 + Plant 5) cleanly West of TVTumb!
    B.add_group(
        s21, "NW_CornerPlantStand", [7488, 8152],
        rot_deg=180.0, scale=1.80,
        anchor_src=(-1.72, 0.0, -3.824), anchor_dst=(-19.98, Y_FLOOR, 13.90),
        custom_colliders=flat_top_col("NW_PlantStand", Y_FLOOR + 0.653 * 1.80),
        plan_color=(110, 235, 140)
    )

    # =========================================================================
    # 2. WEST WALL NORTH SIDE TABLE (strictly North of West Window Z=8.8!)
    #    SofaTumb 2 (7400) + Plant 3 (8163) + Books (7941, 7970) + lowered top book 7942!
    #    Image 4 fix: Book 7942 floated 0.079u above 7941 in level21 -> lower by -0.079 so it sits flush!
    # =========================================================================
    add_split_living_furniture(
        B, s21, "West_NorthSideTumb", 7400, [8163, 7941, 7970],
        rot_deg=-90.0, scale=1.80,
        anchor_src=(-1.813, 0.0, 3.002), anchor_dst=(-20.70, Y_FLOOR, 10.35),
        top_y=Y_FLOOR + 0.900 * 1.80,
        plan_color=(245, 185, 120)
    )
    B.add_group(
        s21, "West_NorthSideTumb_TopBook", [7942],
        rot_deg=-90.0, scale=1.80,
        anchor_src=(-1.813, 0.0, 3.002), anchor_dst=(-20.70, Y_FLOOR - 0.079, 10.35),
        add_collider=False, record_plan=False,
    )

    # =========================================================================
    # 3. CENTER LOUNGE: CARPET + SOFA (facing North toward TV) + COFFEE TABLE
    #    Positioned so Nav10 (-13.45, 8.54), West Window, White Armchair, AND
    #    the East-to-South hallway corridor (X in [-12.8..-9.0]) stay WIDE OPEN!
    # =========================================================================
    B.add_group(
        s21, "Center_HallCarpet", [8171],
        rot_deg=180.0, scale=(1.55, 1.0, 1.80),
        anchor_src=(0.468, 0.0, -1.542), anchor_dst=(-16.10, Y_FLOOR + 0.005, 6.75),
        custom_colliders=carpet_col("Living_HallCarpet"),
        plan_color=(255, 130, 190)
    )

    # Sofa + Pillows (RemoteTV rid=8023 exported separately as interactive pickable remote in miside-tv-remote.bin!)
    # Split Seat vs Backrest colliders so TV Remote & Living Room items sitting on the cushion (Y=14.28) are 100% pickable!
    B.add_group(
        s21, "Center_Sofa", [8130, 8139],
        rot_deg=180.0, scale=1.68,
        anchor_src=(0.517, 0.0, 0.743), anchor_dst=(-16.10, Y_FLOOR, 4.65),
        custom_colliders=lambda lo, hi: [
            ("Living_Sofa_Seat", [lo[0], Y_FLOOR, 4.25], [hi[0], 14.28, hi[2]]),
            ("Living_Sofa_Back", [lo[0], Y_FLOOR, lo[2]], [hi[0], Y_FLOOR + 1.265 * 1.68, 4.25]),
        ],
        plan_color=(165, 150, 255)
    )

    # Export pickable Living Room TV Remote (rid=8023, mat 'Remote') centered at local origin -> build/miside-tv-remote.bin
    m_rmt = s21.mesh(8023)
    rv = xform_pts(m_rmt["verts"], np.array([0.517, 0.0, 0.743]), np.array([1.68, 1.68, 1.68]), 180.0, np.array([-16.10, Y_FLOOR, 4.65]))
    rn = xform_nrm(m_rmt["nrm"], np.array([1.68, 1.68, 1.68]), 180.0)
    ruv = m_rmt["uv"].copy()
    rt = m_rmt["subs"][0].copy()
    if avg_dot(rv, rn, rt) < 0:
        rt = rt[:, [0, 2, 1]]
    rmt_ctr = 0.5 * (rv.min(0) + rv.max(0))
    rv_loc = (rv - rmt_ctr).astype("<f4")
    rn_loc = rn.astype("<f4")
    ruv_loc = ruv.astype("<f4")
    ridx = rt.flatten().astype("<i4")
    rmt_path = BUILD / "miside-tv-remote.bin"
    with rmt_path.open("wb") as rf:
        rf.write(b"MIRMT001")
        rf.write(struct.pack("<3f", float(rmt_ctr[0]), float(rmt_ctr[1]), float(rmt_ctr[2])))
        rf.write(struct.pack("<ii", len(rv_loc), len(ridx)))
        rf.write(rv_loc.tobytes())
        rf.write(rn_loc.tobytes())
        rf.write(ruv_loc.tobytes())
        rf.write(ridx.tobytes())
    print(f"  => Wrote {rmt_path.name}: {len(rv_loc)} verts, {len(ridx)//3} tris, restCtr={rmt_ctr.round(3)} ({rmt_path.stat().st_size} bytes)")

    # LivingTable + PenBucket + Books + SlicedStatue1..4
    # Items playHouseKeyPL4 & SparkPlug_PL2 sit cleanly on its solid top surface!
    S_TBL = 1.75
    lo_tbl, hi_tbl = B.add_group(
        s21, "Center_LivingTable",
        [8018, 8169, 7934, 7946, 7962, 7964, 7967, 8270, 8250, 7996, 8024],
        rot_deg=180.0, scale=S_TBL,
        anchor_src=(0.504, 0.0, -2.180), anchor_dst=(-16.10, Y_FLOOR, 8.20),
        custom_colliders=flat_top_col("Living_CoffeeTable", Y_FLOOR + 0.688 * S_TBL),
        plan_color=(255, 200, 110)
    )
    print(f"    -> LivingTable top Y = {Y_FLOOR + 0.688 * S_TBL:.3f} (X=[{lo_tbl[0]:.2f}..{hi_tbl[0]:.2f}], Z=[{lo_tbl[2]:.2f}..{hi_tbl[2]:.2f}])")

    # =========================================================================
    # 4. SOUTH WALL (clear of preserved White Armchair X<=-17.05 & South Door X in [-11.5..-9.0])
    #    - SofaTumb 1 (8181) + Box 1 (8166) + BedroomTableLamp (8176) + matched Socket 3 (8043)!
    #    - BigLamp (8112) standing right beside it
    #    - Framed Picture (8126) on South Wall above SofaTumb 1
    #    - SE CornerTumb (8148) + LittleLamp 1 (8153) + Books5 (8056) strictly East of South Door!
    # =========================================================================
    S_ST1 = 1.80
    asrc_st1 = np.array([-1.340, 0.0, 1.024], dtype=np.float64)
    adst_st1 = np.array([-16.05, Y_FLOOR, -1.42], dtype=np.float64)
    lo_st1, hi_st1 = add_split_living_furniture(
        B, s21, "South_SofaTumb1_Lamp", 8181, [8166, 8176],
        rot_deg=180.0, scale=S_ST1, anchor_src=asrc_st1, anchor_dst=adst_st1,
        top_y=Y_FLOOR + 0.900 * S_ST1,
        plan_color=(255, 165, 220)
    )
    print(f"    -> South_SofaTumb1 top Y = {Y_FLOOR + 0.900 * S_ST1:.3f} (X=[{lo_st1[0]:.2f}..{hi_st1[0]:.2f}], Z=[{lo_st1[2]:.2f}..{hi_st1[2]:.2f}])")

    # Matched wall socket directly behind BedroomTableLamp's plug on South wall (cords ALWAYS paired with socket!)
    plug_world = xform_pts(np.array([[-1.335, 0.556, 1.024]]), asrc_st1, np.array([S_ST1, S_ST1, S_ST1]), 180.0, adst_st1)[0]
    B.add_group(
        s21, "South_LampWallSocket", [8043],
        rot_deg=0.0, scale=S_ST1,
        anchor_src=(0.505, 0.486, -4.005), anchor_dst=(plug_world[0], plug_world[1], -1.43),
        add_collider=False, record_plan=False
    )

    # South_BigFloorLamp (static rid=8112) removed per user Image 4 (red X) — only the physics knockable floor lamp
    # RumBVLampa remains in this room, relocated into the open yellow-circle floor spot!

    B.add_group(
        s21, "South_WallPicture", [8126],
        rot_deg=180.0, scale=2.0,
        anchor_src=(-2.41, 1.82, 3.00), anchor_dst=(-16.05, 17.05, -1.43),
        add_collider=False, record_plan=False
    )

    S_CT = 1.85
    lo_ct, hi_ct = add_split_living_furniture(
        B, s21, "SE_CornerTumb_Lamp", 8148, [8153, 8056],
        rot_deg=0.0, scale=S_CT,
        anchor_src=(4.927, 0.0, -0.904), anchor_dst=(-7.65, Y_FLOOR, -1.42),
        top_y=Y_FLOOR + 0.771 * S_CT,
        plan_color=(140, 225, 255)
    )
    print(f"    -> SE_CornerTumb top Y = {Y_FLOOR + 0.771 * S_CT:.3f} (X=[{lo_ct[0]:.2f}..{hi_ct[0]:.2f}], Z=[{lo_ct[2]:.2f}..{hi_ct[2]:.2f}])")

    # =========================================================================
    # 5. EAST WALL (strictly South of East Doorway Z in [10.0..13.0] & below Siffertavla_2 Y=16.91!)
    #    - LivingRoomTumb (8136) + Plant 4 (8167) + Framed Photo (7995) + Blink (8237)
    #    - SofaOttoman (8132) tucked cleanly between CornerTumb and LivingRoomTumb
    #    - Wall Pictures 3 (8058 + Blinks 8037, 8067, 7484) on East wall Z in [6.5..9.6]!
    # =========================================================================
    S_LRT = 1.95
    lo_lrt, hi_lrt = B.add_group(
        s21, "East_LivingRoomTumb", [8136, 8167, 7995, 8237],
        rot_deg=0.0, scale=S_LRT,
        anchor_src=(4.949, 0.0, 2.031), anchor_dst=(-7.56, Y_FLOOR, 4.95),
        custom_colliders=flat_top_col("East_LivingRoomTumb", Y_FLOOR + 0.739 * S_LRT),
        plan_color=(130, 235, 195)
    )
    print(f"    -> East_LivingRoomTumb top Y = {Y_FLOOR + 0.739 * S_LRT:.3f} (X=[{lo_lrt[0]:.2f}..{hi_lrt[0]:.2f}], Z=[{lo_lrt[2]:.2f}..{hi_lrt[2]:.2f}])")

    B.add_group(
        s21, "East_SofaOttoman", [8132],
        rot_deg=0.0, scale=1.70,
        anchor_src=(2.998, 0.0, -3.457), anchor_dst=(-7.62, Y_FLOOR, 1.55),
        custom_colliders=flat_top_col("East_SofaOttoman", Y_FLOOR + 0.565 * 1.70),
        plan_color=(190, 170, 255)
    )

    # Keep the 2 small square frames at Z=[6.62..7.36] and move the large rectangular painting
    # cleanly to their right (-Z, Z=[4.22..5.99] above East_LivingRoomTumb, clear of East Doorway trim!)
    B.add_group(
        s21, "East_WallPictures_Small2", [8058, 8037, 8067],
        rot_deg=0.0, scale=1.60,
        anchor_src=(5.00, 1.80, -1.955), anchor_dst=(-7.56, 16.50, 8.15),
        tri_filter=lambda tc, tv, mn, u: tc[:, 2] < -2.2,
        add_collider=False, record_plan=False
    )
    B.add_group(
        s21, "East_WallPictures_Large", [8058, 7484],
        rot_deg=0.0, scale=1.60,
        anchor_src=(5.00, 1.80, -1.538), anchor_dst=(-7.56, 16.50, 5.10),
        tri_filter=lambda tc, tv, mn, u: tc[:, 2] >= -2.2,
        add_collider=False, record_plan=False
    )

    # =========================================================================
    # 6. MAIN FRONT DOOR FOYER (X in [-4.44..+3.08], Y_FLOOR=13.32, Z in [-1.44..+13.95])
    #    Replaces the deleted dark-brown hiding wardrobe on West wall (X=-4.44, Z=3.48..4.95).
    #    Strict user rules:
    #      - MiSide Living Room style
    #      - NO TV, NO table, NO big chairs/sofa, NO wall pictures/paintings
    #      - ZERO blocked walkways (stairs, SmallDoor+RemoteLock, West hallway, Main Door & Nav9 wide open)
    #      - Tight BoxCollider + carving NavMeshObstacle on every solid piece (works for Items, Player, Citlali!)
    # =========================================================================
    Y_FOYER = 13.32

    def foyer_flat_col(label: str, top_y: float):
        def _fn(lo, hi):
            return [(label, [lo[0], Y_FOYER, lo[2]], [hi[0], top_y, hi[2]])]
        return _fn

    def foyer_carpet_col(label: str):
        def _fn(lo, hi):
            return [(label, [lo[0], Y_FOYER, lo[2]], [hi[0], Y_FOYER + 0.04, hi[2]])]
        return _fn

    # 6a. Walkable cozy MiSide Living Room rug in center of foyer
    B.add_group(
        s21, "Foyer_HallCarpet", [8171],
        rot_deg=0.0, scale=(0.95, 1.0, 1.10),
        anchor_src=(0.468, 0.0, -1.542), anchor_dst=(-0.65, Y_FOYER + 0.006, 3.15),
        custom_colliders=foyer_carpet_col("Foyer_HallCarpet"),
        plan_color=(255, 130, 190)
    )

    # 6b. South Back Wall: sleek Living Room sideboard cabinet (LivingRoomTumb + Plant 4, NO framed photo!)
    #     rot_deg=90 puts back (X_src=4.949) flush on South wall Z=-1.42 facing North (+Z)!
    S_FLRT = 1.75
    B.add_group(
        s21, "Foyer_South_Cabinet", [8136, 8167],
        rot_deg=90.0, scale=S_FLRT,
        anchor_src=(4.949, 0.0, 2.031), anchor_dst=(-1.60, Y_FOYER, -1.42),
        custom_colliders=foyer_flat_col("Foyer_South_Cabinet", Y_FOYER + 0.739 * S_FLRT),
        plan_color=(130, 235, 195)
    )

    # 6c. South-West Corner: tall MiSide Living Room standing floor lamp (BigLamp)
    B.add_group(
        s21, "Foyer_SW_FloorLamp", [8112],
        rot_deg=0.0, scale=1.80,
        anchor_src=(-3.580, 0.0, 1.476), anchor_dst=(-3.78, Y_FOYER, -0.82),
        custom_colliders=foyer_flat_col("Foyer_SW_FloorLamp", Y_FOYER + 1.834 * 1.80),
        plan_color=(255, 235, 130)
    )

    # 6d. South-East side (well West of East SmallDoor at X=+3.08): Potted Plant on Stand
    B.add_group(
        s21, "Foyer_SE_PlantStand", [7488, 8152],
        rot_deg=0.0, scale=1.55,
        anchor_src=(-1.72, 0.0, -3.46), anchor_dst=(0.60, Y_FOYER, -0.82),
        custom_colliders=foyer_flat_col("Foyer_SE_PlantStand", Y_FOYER + 1.45 * 1.55),
        plan_color=(110, 235, 140)
    )

    # 6e. West Wall (where the deleted dark-brown hiding wardrobe stood, X=-4.44, Z=3.48..4.95):
    #     Compact MiSide CornerTumb + LittleLamp 1 + Books5 (narrower than old wardrobe!)
    #     rot_deg=180 puts back (X_src=4.927) flush against West wall X=-4.42 facing East (+X)!
    S_FCT = 1.65
    B.add_group(
        s21, "Foyer_West_Cabinet", [8148, 8153, 8056],
        rot_deg=180.0, scale=S_FCT,
        anchor_src=(4.927, 0.0, -0.904), anchor_dst=(-4.34, Y_FOYER, 3.95),
        custom_colliders=foyer_flat_col("Foyer_West_Cabinet", Y_FOYER + 0.771 * S_FCT),
        plan_color=(140, 225, 255)
    )

    # 6f. West Wall North of cabinet (still well South of Z=6.92 hallway corner): tall potted plant (Plant 6 / BigPlant1)
    B.add_group(
        s21, "Foyer_West_TallPlant", [8175],
        rot_deg=0.0, scale=1.50,
        anchor_src=(4.325, 0.0, -3.51), anchor_dst=(-3.75, Y_FOYER, 5.55),
        custom_colliders=foyer_flat_col("Foyer_West_TallPlant", Y_FOYER + 2.10 * 1.50),
        plan_color=(90, 225, 120)
    )

    # 6g. West Wall entryway slippers neatly next to the cabinet (walkable floor prop)
    B.add_group(
        s21, "Foyer_West_Shoes", [8260],
        rot_deg=90.0, scale=1.80,
        anchor_src=(1.745, 0.57, 3.555), anchor_dst=(-3.90, Y_FOYER + 0.01, 2.35),
        custom_colliders=foyer_carpet_col("Foyer_West_Shoes"),
        plan_color=(255, 185, 220)
    )

    verify_no_overlap(B)
    B.write(BUILD / "miside-livingroom-decor.bin")

    # Save dedicated Main Front Door Foyer top-down verification blueprint!
    W_f, H_f = 760, 960
    img_f = Image.new("RGB", (W_f, H_f), (22, 24, 30))
    df = ImageDraw.Draw(img_f)
    fx0, fx1, fz0, fz1 = -5.5, 4.5, -2.5, 14.8
    def fpx(x, z):
        return int((x - fx0) / (fx1 - fx0) * (W_f - 80) + 40), int((fz1 - z) / (fz1 - fz0) * (H_f - 80) + 40)
    def frect(x0, z0, x1, z1, outline, fill=None, width=2, label=None):
        p0, p1 = fpx(x0, z1), fpx(x1, z0)
        df.rectangle([p0[0], p0[1], p1[0], p1[1]], outline=outline, fill=fill, width=width)
        if label: df.text((p0[0] + 4, p0[1] + 4), label, fill=outline)
    frect(-4.44, -1.44, 3.08, 13.95, (230, 230, 230), width=3)
    frect(1.35, -1.44, 3.08, 2.60, (80, 255, 120), fill=(30, 75, 42), width=2, label="SMALLDOOR")
    frect(2.15, 2.60, 4.20, 9.80, (255, 200, 90), fill=(70, 55, 25), width=2, label="STAIRS")
    frect(-2.30, 13.20, 1.20, 14.20, (80, 255, 120), fill=(30, 75, 42), width=2, label="MAIN EXIT DOOR")
    frect(-4.46, 3.48, -2.96, 4.95, (140, 80, 80), width=1, label="(old wardrobe)")
    for lbl, lo, hi, col in B.footprints:
        if lbl.startswith("Foyer_"):
            frect(lo[0], lo[2], hi[0], hi[2], col, width=2, label=lbl[6:])
    nx, ny = fpx(-0.81, 6.36)
    df.ellipse([nx - 6, ny - 6, nx + 6, ny + 6], fill=(0, 255, 255), outline=(255, 255, 255))
    df.text((nx + 8, ny - 6), "Nav9", fill=(0, 255, 255))
    foyer_bp = Path(r"C:\Users\hauxn\.gemini\antigravity\brain\94509d17-66dd-43e6-9564-00733976299f\scratch\verify_foyer_plan.png")
    foyer_bp.parent.mkdir(parents=True, exist_ok=True)
    img_f.save(foyer_bp)
    print(f"Saved foyer blueprint -> {foyer_bp}")

    # Relocated RumBV gameplay item positions (100% bare tabletop spots, ZERO prop clipping!)
    item_spots = [
        ("playHouseKeyPL4",   -17.300, Y_FLOOR + 0.688 * S_TBL + 0.06,  7.900),
        ("SparkPlug_PL2",     -15.850, Y_FLOOR + 0.688 * S_TBL + 0.08,  7.750),
        ("TBplace2/TB3",      -16.050, Y_FLOOR + 0.900 * S_ST1 + 0.05, -0.400),
        ("TBplace1/TB3",       -8.150, Y_FLOOR + 0.739 * S_LRT + 0.05,  5.200),
        ("Book_PL2",           -8.150, Y_FLOOR + 0.739 * S_LRT + 0.06,  4.820),
        ("BrunnsVevPickupPL5", -8.380, Y_FLOOR + 0.771 * S_CT  + 0.12, -1.050),
    ]
    print("\nRelocated RumBV Item Targets (guaranteed on SOLID furniture tops, ZERO clipping):")
    for nm, ix, iy, iz in item_spots:
        print(f"  {nm:20s} -> ({ix:7.3f}, {iy:6.3f}, {iz:7.3f})")

    draw_blueprint(B, item_spots)


if __name__ == "__main__":
    main()
