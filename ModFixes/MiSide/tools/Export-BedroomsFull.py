r"""Export complete cohesive MiSide bedroom interiors for all 3 Granny Floor-2 bedrooms:
  - Player's Bedroom (SE): FIXED Mila's Bedroom (level21)
  - Middle-South Bedroom (SW): 4 distinct randomizable MiSide themes (cappie, longhair, sleepy, kind)
  - West-North Hallway-End Bedroom (NW): 4 distinct randomizable MiSide themes (cappie, longhair, sleepy, kind)

Preserves all previously ported bedroom fixtures:
  - 3 MiSide Beds (MiSideBeds.cs)
  - 3 MiSide Bedroom Windows (MiSide_BedroomWindow_1..3)
  - Mila's Player Gaming Desk + PC + Monitor (MiSide_PlayerGamingDesk)
  - Secret movingBookshelf & Tavelspak painting lever in West-North Bedroom

Every carpet gets a thin walkable BoxCollider (height ~0.040u < Player stepOffset 0.09u) so the player
glides over it while dropped thin items (e.g. Piece of a painting) rest visibly ON TOP of the carpet!

Writes 9 MIBDR001 payloads into F:\Granny\ModFixes\MiSide\build\ and renders a full 3-bedroom
top-down verification blueprint PNG.
"""
import struct
import sys
from pathlib import Path
import numpy as np
from PIL import Image, ImageDraw

sys.path.insert(0, str(Path(__file__).resolve().parent))
from mslib import Scene
from desk_drawers import split_computer_table, make_wire_tube, get_split_furniture, FURNITURE_DRAWER_SPECS

BUILD = Path(r"F:\Granny\ModFixes\MiSide\build")
MISIDE = Path(r"F:\SteamLibrary\steamapps\common\MiSide\MiSideFull_Data")
PLAN_PNG = Path(r"C:\Users\hauxn\.gemini\antigravity\brain\db992fd1-358f-43f3-b76e-90ef3652c3fd\scratch\verify_bedrooms_plan.png")

Y_FLOOR = 20.10


def avg_dot(verts, nrm, tris):
    a, b, c = verts[tris[:, 0]], verts[tris[:, 1]], verts[tris[:, 2]]
    fn = np.cross(b - a, c - a)
    fn_len = np.linalg.norm(fn, axis=1, keepdims=True)
    valid = fn_len[:, 0] > 1e-10
    if not np.any(valid):
        return 1.0
    fn = fn[valid] / fn_len[valid]
    vn = nrm[tris[valid]].mean(axis=1)
    vn = vn / (np.linalg.norm(vn, axis=1, keepdims=True) + 1e-10)
    return float(np.mean(np.sum(fn * vn, axis=1)))


def rot_y(v, deg):
    """Proper Y rotation in Unity left-handed coords (det = +1):
    deg=0:   ( x, y,  z)  [+X->+X, +Z->+Z]
    deg=90:  (+z, y, -x)  [+Z->+X, +X->-Z, -X->+Z, -Z->-X]
    deg=180: (-x, y, -z)  [+X->-X, +Z->-Z]
    deg=270: (-z, y, +x)  [+Z->-X, +X->+Z, -X->-Z, -Z->+X]
    """
    d = deg % 360
    if d == 0:
        return v.copy()
    if d == 90:
        return np.stack([v[:, 2], v[:, 1], -v[:, 0]], axis=1)
    if d == 180:
        return np.stack([-v[:, 0], v[:, 1], -v[:, 2]], axis=1)
    if d == 270:
        return np.stack([-v[:, 2], v[:, 1], v[:, 0]], axis=1)
    raise ValueError(f"Unsupported rotation {deg}")


class RoomBuilder:
    def __init__(self, room_name: str):
        self.room_name = room_name
        self.per_mat = {}
        self.mat_order = []
        self.colliders = []
        self.footprints = []

    def add_group(self, scene: Scene, label, rids, rot_deg, scale, anchor_src, anchor_dst,
                  add_collider=False, col_pad=0.04, plan_color=(120, 200, 255),
                  custom_colliders=None, mat_override=None):
        anchor_src = np.asarray(anchor_src, dtype=np.float64)
        anchor_dst = np.asarray(anchor_dst, dtype=np.float64)
        all_pts = []
        for rid in rids:
            go, r, tree, mats = scene.info(rid)
            m = scene.mesh(rid)
            if m is None or not m["subs"]:
                continue
            non_empty = [t for t in m["subs"] if len(t) > 0]
            if not non_empty:
                continue
            used = np.unique(np.concatenate([t.flatten() for t in non_empty]))
            remap = np.full(len(m["verts"]), -1, dtype=np.int64)
            remap[used] = np.arange(len(used), dtype=np.int64)
            v_rel = (m["verts"][used] - anchor_src) * scale
            pos = rot_y(v_rel, rot_deg) + anchor_dst
            nrm = rot_y(m["nrm"][used], rot_deg)
            nrm = nrm / np.maximum(np.linalg.norm(nrm, axis=1, keepdims=True), 1e-8)
            uv = m["uv"][used]
            all_pts.append(pos)
            for si, tris in enumerate(m["subs"]):
                if len(tris) == 0:
                    continue
                t = remap[tris]
                if avg_dot(pos, nrm, t) < 0:
                    t = t[:, [0, 2, 1]]
                mname = mats[si] if si < len(mats) else mats[0]
                if mat_override and mname in mat_override:
                    mname = mat_override[mname]
                if mname not in self.per_mat:
                    self.per_mat[mname] = []
                    self.mat_order.append(mname)
                self.per_mat[mname].append((pos.astype("<f4"), nrm.astype("<f4"), uv.astype("<f4"), t.astype("<i4")))
        pts = np.concatenate(all_pts, axis=0)
        lo, hi = pts.min(0), pts.max(0)
        print(f"    {label:28s}: lo=({lo[0]:6.2f},{lo[1]:5.2f},{lo[2]:6.2f}) hi=({hi[0]:6.2f},{hi[1]:5.2f},{hi[2]:6.2f})")
        self.footprints.append((label, lo, hi, plan_color))
        if custom_colliders is not None:
            for clbl, clo, chi in custom_colliders(lo, hi):
                self.colliders.append((clbl, 0.5 * (clo + chi), np.maximum(chi - clo, 0.02)))
        elif add_collider:
            clo = lo + np.array([col_pad, 0.0, col_pad])
            chi = hi - np.array([col_pad, 0.0, col_pad])
            self.colliders.append((label, 0.5 * (clo + chi), np.maximum(chi - clo, 0.12)))
        return lo, hi

    def add_raw_mesh(self, m, tris, mname, rot_deg, scale, anchor_src, anchor_dst):
        """Append a pre-built or filtered mesh directly into this RoomBuilder under `mname`."""
        if len(tris) == 0:
            return None, None
        anchor_src = np.asarray(anchor_src, dtype=np.float64)
        anchor_dst = np.asarray(anchor_dst, dtype=np.float64)
        used = np.unique(tris.flatten())
        remap = np.full(len(m["verts"]), -1, dtype=np.int64)
        remap[used] = np.arange(len(used), dtype=np.int64)
        v_rel = (m["verts"][used] - anchor_src) * scale
        pos = rot_y(v_rel, rot_deg) + anchor_dst
        nrm = rot_y(m["nrm"][used], rot_deg)
        nrm = nrm / np.maximum(np.linalg.norm(nrm, axis=1, keepdims=True), 1e-8)
        uv = m["uv"][used]
        t = remap[tris]
        if avg_dot(pos, nrm, t) < 0:
            t = t[:, [0, 2, 1]]
        if mname not in self.per_mat:
            self.per_mat[mname] = []
            self.mat_order.append(mname)
        self.per_mat[mname].append((pos.astype("<f4"), nrm.astype("<f4"), uv.astype("<f4"), t.astype("<i4")))
        return pos.min(0), pos.max(0)

    def write(self, out_path: Path, magic: bytes = b"MIBDR001"):
        all_v, all_n, all_uv = [], [], []
        sub_indices = []
        v_offset = 0
        for mname in self.mat_order:
            s_tris = []
            for pos, nrm, uv, t in self.per_mat[mname]:
                all_v.append(pos)
                all_n.append(nrm)
                all_uv.append(uv)
                s_tris.append(t + v_offset)
                v_offset += len(pos)
            sub_indices.append(np.concatenate(s_tris, axis=0).flatten().astype("<i4"))
        out_v = np.concatenate(all_v, axis=0).astype("<f4")
        out_n = np.concatenate(all_n, axis=0).astype("<f4")
        out_uv = np.concatenate(all_uv, axis=0).astype("<f4")
        with out_path.open("wb") as f:
            f.write(magic)
            f.write(struct.pack("<i", len(self.mat_order)))
            for mname in self.mat_order:
                nb = mname.encode("utf-8")
                f.write(struct.pack("<i", len(nb)))
                f.write(nb)
            f.write(struct.pack("<ii", len(out_v), len(sub_indices)))
            f.write(out_v.tobytes())
            f.write(out_n.tobytes())
            f.write(out_uv.tobytes())
            for si in sub_indices:
                f.write(struct.pack("<i", len(si)))
                f.write(si.tobytes())
            f.write(struct.pack("<i", len(self.colliders)))
            for lbl, c, sz in self.colliders:
                f.write(struct.pack("<6f", float(c[0]), float(c[1]), float(c[2]),
                                           float(sz[0]), float(sz[1]), float(sz[2])))
        print(f"  => Wrote {out_path.name}: verts={len(out_v)}, mats={len(self.mat_order)}, colliders={len(self.colliders)}")


def carpet_col(label):
    """Thin walkable BoxCollider (height 0.040u < Player stepOffset 0.09u) so dropped thin items sit ON TOP."""
    return lambda lo, hi: [
        (label, np.array([lo[0], Y_FLOOR, lo[2]]), np.array([hi[0], max(hi[1] + 0.008, Y_FLOOR + 0.040), hi[2]]))
    ]


def flat_top_col(label, top_h=None):
    def fn(lo, hi):
        yhi = (Y_FLOOR + top_h) if top_h is not None else hi[1]
        return [(label, np.array([lo[0] + 0.03, Y_FLOOR, lo[2] + 0.03]), np.array([hi[0] - 0.03, yhi, hi[2] - 0.03]))]
    return fn


def add_split_drawer_furniture(B: RoomBuilder, s21: Scene, label: str, rid: int, extra_rids: list,
                               rot_deg: int, scale: float, anchor_src, anchor_dst,
                               plan_color=(255, 190, 120), col_label=None):
    """Place a drawer-equipped furniture piece using its split static body (drawer openings + inner recesses)
    plus any static accessory rids, and add tabletop + recessed-body BoxColliders so drawer fronts are 100% raycastable!"""
    mat_name, static_m, _ = get_split_furniture(s21, rid)
    lo, hi = B.add_raw_mesh(static_m, static_m["subs"][0], mat_name, rot_deg, scale, anchor_src, anchor_dst)
    B.footprints.append((label, lo, hi, plan_color))
    if extra_rids:
        B.add_group(s21, label + "_Acc", extra_rids, rot_deg=rot_deg, scale=scale,
                    anchor_src=anchor_src, anchor_dst=anchor_dst, add_collider=False, plan_color=plan_color)

    # Build 2-part static collider: full-footprint tabletop slab + recessed body cleanly behind closed drawer fronts
    spec = FURNITURE_DRAWER_SPECS[rid]
    f_ax = 2 if spec["front_dir"][1] == "Z" else 0
    f_sgn = 1.0 if spec["front_dir"][0] == "+" else -1.0
    m_orig = s21.mesh(rid)
    pts_src = m_orig["verts"][m_orig["subs"][0].flatten()]
    slo, shi = pts_src.min(0).copy(), pts_src.max(0).copy()
    asrc_arr = np.asarray(anchor_src, dtype=np.float64)
    adst_arr = np.asarray(anchor_dst, dtype=np.float64)
    cl = col_label or label

    def add_src_box(sub_lbl, c0, c1):
        corners = np.array([
            [c0[0], c0[1], c0[2]], [c1[0], c0[1], c0[2]], [c0[0], c1[1], c0[2]], [c1[0], c1[1], c0[2]],
            [c0[0], c0[1], c1[2]], [c1[0], c0[1], c1[2]], [c0[0], c1[1], c1[2]], [c1[0], c1[1], c1[2]],
        ], dtype=np.float64)
        pw = rot_y((corners - asrc_arr) * scale, rot_deg) + adst_arr
        wlo, whi = pw.min(0), pw.max(0)
        B.colliders.append((sub_lbl, 0.5 * (wlo + whi), np.maximum(whi - wlo, 0.04)))

    # 1. Full tabletop slab (so items on top never overhang off the collider!)
    top_lo = slo.copy()
    top_lo[1] = max(slo[1], shi[1] - 0.035)
    add_src_box(cl + "_Top", top_lo, shi)

    # 2. Recessed lower body strictly behind closed drawer fronts (inset 0.055 in source units behind w_cut)
    body_lo, body_hi = slo.copy(), shi.copy()
    body_hi[1] = top_lo[1]
    recess_lim = spec["w_cut"] - f_sgn * 0.055
    if f_sgn > 0:
        body_hi[f_ax] = min(body_hi[f_ax], recess_lim)
    else:
        body_lo[f_ax] = max(body_lo[f_ax], recess_lim)
    add_src_box(cl + "_Body", body_lo, body_hi)
    return lo, hi


# Shared canonical source groups from level21 (all in clean unified coordinate frame:
#   Wardrobe/MUTable back at X=-11.00 facing +X;
#   Bed/Mirror/Bedtumb/ComputerTable back at Z=-4.00 facing +Z;
#   LongTumb/Pictures2,4 back at Z=+3.00 facing -Z;
#   TumbBedroom/CubeShelves back at X=-4.31 facing -X;
#   LivingRoomBookScaff corner at (-3.95, -3.98) facing (+X,+Z))
RIDS_WARDROBE = [8248, 7490, 7905, 8243]                       # Wardrobe + DoorL + DoorR + SchoolForm
RIDS_MUTABLE  = [8022, 8241, 8321, 8309, 8303, 8329]           # Vanity + Mirror + Stool + Cosmetics + Lamp + Flower
RIDS_BEDTUMB  = [8273, 8315, 7894, 7491, 7892, 8275, 8311]     # Nightstand + Lamp + AlarmClock(+hands) + Box
RIDS_PCDESK_ACCESSORIES = [8300, 8020, 8025, 8288, 7401, 8057, 8306, 7474, 7978, 8245, 8183]
RIDS_PCDESK_SOCKETS     = [7485, 8267]  # Socket 1 + Socket 2 flush on wall Z=-3.990

_DESK_CACHE = {}


def get_split_desk(s21: Scene):
    if "split" not in _DESK_CACHE:
        _DESK_CACHE["split"] = split_computer_table(s21.mesh(8034))
        _DESK_CACHE["lamp"] = s21.mesh(8180)
        _DESK_CACHE["ps"] = s21.mesh(8124)
        _DESK_CACHE["lamp_cord"] = make_wire_tube([
            [-6.355, 0.918, -3.665],
            [-6.430, 0.905, -3.820],
            [-6.500, 0.720, -3.930],
            [-6.615, 0.340, -3.930],
            [-6.715, 0.380, -3.920],
            [-6.725, 0.476, -3.920],
        ], radius=0.007)
    return _DESK_CACHE


def add_pc_gaming_desk(B: RoomBuilder, s21: Scene, rot_deg: int, scale: float, anchor_dst, col_name: str, include_chibi: bool = True):
    """Add complete PC Gaming Desk with:
      - Split ComputerTable (interactive Top & Bottom drawers cut out + recessed cabinet interiors!)
      - Trimmed TableLamp (no stray unattached dangling wire!)
      - Wall Sockets (Socket 1 + Socket 2) + Wall Plug + Clean PC/Desk Wires + Smooth Lamp Power Cord!
      - Static BoxCollider inset slightly on the drawer front so (E) raycasts always hit the drawers cleanly!
    """
    anchor_src = (-5.40, 0.0, -3.990)
    cache = get_split_desk(s21)
    static_desk_m, _, _ = cache["split"]
    lamp_m = cache["lamp"]
    ps_m = cache["ps"]
    lamp_cord_m = cache["lamp_cord"]

    # 1. Static desk body (with drawers cut out + inner recesses)
    d_lo, d_hi = B.add_raw_mesh(static_desk_m, static_desk_m["subs"][0], "ComputerTable",
                                rot_deg, scale, anchor_src, anchor_dst)

    # 2. Desk PC, Monitor, Keyboard, Mouse, Chair, Trash, Carpet, Books, Diskette (optional ChibiAnita shelf & clock 7474,7978,8245)
    acc_rids = RIDS_PCDESK_ACCESSORIES if include_chibi else [r for r in RIDS_PCDESK_ACCESSORIES if r not in (7474, 7978, 8245)]
    acc_lo, acc_hi = B.add_group(s21, "PC_GamingDesk", acc_rids,
                                 rot_deg=rot_deg, scale=scale, anchor_src=anchor_src, anchor_dst=anchor_dst,
                                 add_collider=False, plan_color=(120, 200, 255))

    # 3. Trimmed TableLamp (strip stray unattached cord tail)
    lamp_tris = lamp_m["subs"][0]
    lamp_cen = lamp_m["verts"][lamp_tris].mean(axis=1)
    lamp_keep = lamp_tris[(lamp_cen[:, 0] >= -6.375) & (lamp_cen[:, 1] >= 0.905)]
    B.add_raw_mesh(lamp_m, lamp_keep, "Bedroom TableLamp", rot_deg, scale, anchor_src, anchor_dst)

    # 4. Wall Sockets (Socket 1 + Socket 2) flush on the wall behind the desk!
    B.add_group(s21, "PC_WallSockets", RIDS_PCDESK_SOCKETS,
                rot_deg=rot_deg, scale=scale, anchor_src=anchor_src, anchor_dst=anchor_dst,
                add_collider=False, plan_color=(255, 230, 120))

    # 5. Wall Plug inside Socket 1 + PC/Desk cables + Smooth Lamp Cord plugged into Socket 1!
    ps0_tris = ps_m["subs"][0]
    ps0_cen = ps_m["verts"][ps0_tris].mean(axis=1)
    ps0_wall_plug = ps0_tris[ps0_cen[:, 1] < 0.55]
    B.add_raw_mesh(ps_m, ps0_wall_plug, "PlugsSockets", rot_deg, scale, anchor_src, anchor_dst)

    ps1_tris = ps_m["subs"][1]
    ps1_cen = ps_m["verts"][ps1_tris].mean(axis=1)
    ps1_desk_wires = ps1_tris[(ps1_cen[:, 0] > -6.65) & (ps1_cen[:, 1] < 1.35)]
    B.add_raw_mesh(ps_m, ps1_desk_wires, "Wires", rot_deg, scale, anchor_src, anchor_dst)
    B.add_raw_mesh(lamp_cord_m, lamp_cord_m["subs"][0], "Wires", rot_deg, scale, anchor_src, anchor_dst)

    # 6. Accurate 3-part desk BoxColliders mapped directly from MiSide coords so NO invisible overhang blocks the drawers!
    #    - Tabletop slab (Y=0.84..0.91)
    #    - Left leg + PC tower (X=-4.95..-4.36)
    #    - Right drawer pedestal BACK (Z=-3.67..-3.05, cleanly behind the interactive drawer fronts at Z=-2.974!)
    asrc_arr = np.asarray(anchor_src, dtype=np.float64)
    adst_arr = np.asarray(anchor_dst, dtype=np.float64)
    desk_sub_boxes = [
        (f"{col_name}_Top",      [[-6.46, 0.84, -3.96], [-4.36, 0.92, -2.79]]),
        (f"{col_name}_LeftPC",   [[-4.95, 0.00, -3.95], [-4.36, 0.88, -2.92]]),
        (f"{col_name}_PedBack",  [[-6.42, 0.00, -3.67], [-5.91, 0.88, -3.05]]),
    ]
    for sub_lbl, corners in desk_sub_boxes:
        pts_w = rot_y((np.asarray(corners, dtype=np.float64) - asrc_arr) * scale, rot_deg) + adst_arr
        clo, chi = pts_w.min(0), pts_w.max(0)
        B.colliders.append((sub_lbl, 0.5 * (clo + chi), np.maximum(chi - clo, 0.10)))
    return np.minimum(d_lo, acc_lo), np.maximum(d_hi, acc_hi)
RIDS_CUBESHLF = [8317, 8337, 8314]                             # Wall Cube Shelves + Boxes + Cactus
RIDS_BOOKCASE = [8141, 8151, 8173]                             # Corner Bookcase + Books4 + Folders1
RIDS_LONGTUMB = [8014]                                         # Wide low dresser (flat top Y_FLOOR + 1.54 = 21.64!)
RIDS_MIRROR   = [8008]                                         # Full-length standing mirror
RIDS_BEDSEAT  = [8129, 7993]                                   # Padded bench + shoes
RIDS_TUMB_BED = [8323]                                         # Tall bedside cabinet
RIDS_CARPET   = [8134]                                         # Square cozy bedroom carpet
RIDS_BIGCARP  = [8299]                                         # Rectangular cozy rug
RIDS_CHAIR    = [8304]                                         # Cozy round bedroom chair
RIDS_MINITBL  = [8333]                                         # Small round side table
RIDS_BIGLAMP  = [8112]                                         # Tall floor lamp
RIDS_BASKET   = [8316]                                         # Bedroom wicker basket
RIDS_MOONLAMP = [8320]                                         # Wall moon lamp
RIDS_PIC2     = [7984]                                         # Poster 1 (back +Z, faces -Z)
RIDS_PIC4     = [7907]                                         # Poster 2 (back +Z, faces -Z)
RIDS_PIC6     = [7913]                                         # Small framed picture (back +X, faces -X)


def theme_poster_mat(theme: str):
    return {
        "mila":     {"BedroomPictures Mila": "BedroomPictures Mila"},
        "cappie":   {"BedroomPictures Mila": "BedroomPictures Cap"},
        "longhair": {"BedroomPictures Mila": "BedroomPictures"},
        "sleepy":   {"BedroomPictures Mila": "BedroomPictures Dream"},
        "kind":     {"BedroomPictures Mila": "BedroomPictures NoMita"},
    }[theme]


def build_player_bedroom_mila(s21: Scene):
    """PLAYER BEDROOM (SE): X in [-0.30 .. 19.58], Z in [-12.71 .. -1.82]. FIXED = MILA (level21)!
    Preserved:
      - Bed (BedSovrum3): X=[16.00..19.54], Z=[-9.43..-1.95] (PlayerOutsideBed3 at 15.07,-7.23)
      - PlayerGamingDesk: X=[7.00..12.30],  Z=[-4.88..-1.85]
      - Window 3:         X=[7.50..11.40],  Z=-12.71
      - Doorway (NW):     X=[0.80..4.30],   Z=[-4.60..-1.82]
      - PlayerStart/Nav6: X=[12.40..14.40], Z=[-7.60..-6.40]
    """
    print("\n=== Building PLAYER BEDROOM (FIXED: Mila) ===")
    B = RoomBuilder("Player_Mila")
    pm = theme_poster_mat("mila")

    # 1. Standardized BedRoom LongTumb replacing old Granny dresser on South wall (X=11.80..15.48, Z=-12.66..-11.42, top Y=21.64!)
    #    Holds Book_PL3 & LeaveHouseText cleanly on top! (Drawers split & exported as LOCKED by default!)
    add_split_drawer_furniture(B, s21, "LongTumb_Dresser", 8014, [], rot_deg=180, scale=2.30,
                               anchor_src=(-7.635, 0.0, 2.95), anchor_dst=(13.64, Y_FLOOR, -12.66),
                               plan_color=(255, 190, 120), col_label="Player_LongTumb")
    # Mila poster 1 above LongTumb on South wall (faces +Z -> rot_deg=180)
    B.add_group(s21, "MilaPoster_South", RIDS_PIC2, rot_deg=180, scale=2.15,
                anchor_src=(-9.77, 1.45, 3.00), anchor_dst=(13.64, 23.15, -12.68),
                add_collider=False, plan_color=(255, 220, 140), mat_override=pm)

    # 2. SE Corner (X=15.6..19.52, Z=-12.66..-10.15): Mila's Bedside Nightstand (openable drawer!) + Corner Bookcase + MoonLamp!
    add_split_drawer_furniture(B, s21, "Mila_Bedtumb_Clock", 8273, RIDS_BEDTUMB[1:], rot_deg=0, scale=2.20,
                               anchor_src=(-8.75, 0.0, -3.86), anchor_dst=(16.26, Y_FLOOR, -12.66),
                               plan_color=(160, 220, 255), col_label="Player_Bedtumb")
    B.add_group(s21, "Mila_CornerBookcase", RIDS_BOOKCASE, rot_deg=270, scale=2.20,
                anchor_src=(-3.95, 0.0, -3.98), anchor_dst=(19.52, Y_FLOOR, -12.66),
                add_collider=True, plan_color=(140, 230, 160))
    B.add_group(s21, "Mila_MoonLamp", RIDS_MOONLAMP, rot_deg=270, scale=2.20,
                anchor_src=(-7.70, 3.27, -4.00), anchor_dst=(19.52, 24.65, -10.55),
                add_collider=False, plan_color=(255, 245, 160))

    # 3. NE space between Gaming Desk (X<=12.3) and Bed (X>=16.0), North wall Z=-1.86:
    #    Wall Cube Shelves + Cactus! (Standing Mirror moved to West wall replacing the removed Makeup Vanity!)
    B.add_group(s21, "Mila_CubeShelves_Cactus", RIDS_CUBESHLF, rot_deg=270, scale=2.10,
                anchor_src=(-4.31, 1.25, -3.31), anchor_dst=(14.35, 23.65, -1.86),
                add_collider=False, plan_color=(120, 240, 150))

    # 4. West Wall (X=-0.26, Z=-12.65..-5.80) — Wardrobe + Basket + Standing Mirror (replaces removed Makeup Vanity,
    #    100% clear of the opening Player Bedroom Door at Z>=-5.10!)
    #    Omit rid=8243 (SchoolForm) here because Player Bedroom replaces the hanging uniform + hanger with Citlali clothes hanger!
    B.add_group(s21, "Mila_Wardrobe", [8248, 7490, 7905], rot_deg=0, scale=2.10,
                anchor_src=(-11.00, 0.0, -2.95), anchor_dst=(-0.26, Y_FLOOR, -10.90),
                add_collider=True, plan_color=(230, 160, 255))
    B.add_group(s21, "Mila_Basket", RIDS_BASKET, rot_deg=0, scale=2.10,
                anchor_src=(-10.81, 0.0, -1.885), anchor_dst=(-0.20, Y_FLOOR, -8.52),
                add_collider=True, plan_color=(200, 180, 255))
    B.add_group(s21, "Mila_StandingMirror", RIDS_MIRROR, rot_deg=90, scale=2.18,
                anchor_src=(-9.635, 0.0, -3.99), anchor_dst=(-0.26, Y_FLOOR, -6.65),
                add_collider=True, plan_color=(140, 245, 255))
    B.add_group(s21, "MilaPoster_West", RIDS_PIC4, rot_deg=270, scale=2.10,
                anchor_src=(-5.55, 1.44, 3.00), anchor_dst=(-0.26, 23.55, -8.52),
                add_collider=False, plan_color=(255, 220, 140), mat_override=pm)

    # 5. South Wall West of Window (X=1.70..7.20, Z=-12.66): Mila's Reading Nook + TumbBedroom (4 openable drawers!)
    add_split_drawer_furniture(B, s21, "Mila_TumbBedroom", 8323, [], rot_deg=90, scale=2.25,
                               anchor_src=(-4.31, 0.0, -0.88), anchor_dst=(6.25, Y_FLOOR, -12.66),
                               plan_color=(180, 210, 255), col_label="Player_TumbBedroom")
    # Mila's Glasses & Tetris neatly on top of TumbBedroom (Y = 22.37) — each anchored individually!
    B.add_group(s21, "Mila_Glasses", [7912], rot_deg=0, scale=2.25,
                anchor_src=(-5.875, 1.57, -2.385), anchor_dst=(6.05, Y_FLOOR + 2.275, -12.00),
                add_collider=False, plan_color=(160, 255, 240))
    B.add_group(s21, "Mila_Tetris", [7483], rot_deg=0, scale=2.25,
                anchor_src=(-6.175, -0.01, -1.64), anchor_dst=(6.55, Y_FLOOR + 2.275, -12.00),
                add_collider=False, plan_color=(160, 255, 240))
    B.add_group(s21, "Mila_ReadingChair", RIDS_CHAIR, rot_deg=180, scale=2.05,
                anchor_src=(-5.31, 0.0, 2.22), anchor_dst=(4.15, Y_FLOOR, -11.35),
                add_collider=True, plan_color=(255, 175, 150))
    B.add_group(s21, "Mila_BigFloorLamp", RIDS_BIGLAMP, rot_deg=0, scale=2.15,
                anchor_src=(-3.58, 0.0, 1.475), anchor_dst=(2.30, Y_FLOOR, -11.88),
                add_collider=True, plan_color=(255, 240, 130))

    # 6. Cozy Center Carpet (with thin walkable BoxCollider!)
    B.add_group(s21, "Mila_CenterCarpet", RIDS_CARPET, rot_deg=0, scale=2.30,
                anchor_src=(-7.535, 0.0, 0.805), anchor_dst=(5.40, Y_FLOOR + 0.004, -7.60),
                custom_colliders=carpet_col("Player_Carpet_Surface"), plan_color=(255, 120, 200))

    B.write(BUILD / "miside-bedroom-player-mila.bin")
    return B


def build_mid_south_bedroom(theme: str, s21: Scene, s9: Scene, s5: Scene, s19: Scene):
    """MIDDLE-SOUTH BEDROOM (SW): X in [-15.22 .. -0.70], Z in [-12.71 .. -1.82].
    Preserved:
      - Bed (BedSovrum2): X=[-8.33..-0.85], Z=[-12.61..-9.07] (PlayerOutsideBed2 at -6.01,-8.14)
      - Window 2:         X=[-10.40..-6.50], Z=-12.71
      - Doorway (North):  X=[-6.60..-2.50], Z=[-4.60..-1.82]
      - Waypoint Nav7:    (-10.82, -5.32)
    Standardized Dresser spot (North wall, replaces old Granny dresser):
      - LongTumb at X=[-11.40..-7.72], Z=[-3.12..-1.88], flat top Y=21.64!
        (Holds Kugg1ObjectPL3, CarBattery_PL1, Shotgun3_PL4, AmmoSovrum cleanly in ALL 4 themes!)
    """
    print(f"\n=== Building MID-SOUTH BEDROOM (theme={theme}) ===")
    B = RoomBuilder(f"Mid_{theme}")
    pm = theme_poster_mat(theme)

    # 1. Standardized BedRoom LongTumb on North wall (4 openable drawers! Holds items inside drawers / CarBattery on top!)
    add_split_drawer_furniture(B, s21, "LongTumb_Dresser", 8014, [], rot_deg=0, scale=2.30,
                               anchor_src=(-7.635, 0.0, 2.95), anchor_dst=(-9.56, Y_FLOOR, -1.86),
                               plan_color=(255, 190, 120), col_label="Mid_LongTumb")
    # Character Poster 1 right above LongTumb on North wall (back +Z, faces -Z -> rot_deg=0)
    B.add_group(s21, f"Poster1_{theme}", RIDS_PIC2, rot_deg=0, scale=2.15,
                anchor_src=(-9.77, 1.45, 3.00), anchor_dst=(-9.56, 23.25, -1.84),
                add_collider=False, plan_color=(255, 220, 140), mat_override=pm)

    # 2. West Wall (X=-15.19):
    #    Note: West doorway Z=[-12.01..-8.78] is now covered by our interactive walkthrough wardrobe
    #    (miside-walkthrough-wardrobe.bin, X=-15.22..-13.48, Z=-12.09..-8.70, doors swing +92/-92 deg into room!).
    #    PC Gaming Desk sits cleanly North of the swinging wardrobe door (Z=-7.85..-2.85) with flush wall sockets & sliding drawers!
    add_pc_gaming_desk(B, s21, rot_deg=90, scale=2.02, anchor_dst=(-15.19, Y_FLOOR, -5.65), col_name="Mid_PCDesk")
    # Bathroom Wall Shelf (rid=7990) right under TBplace1/TB1 (-15.096, 24.372, -7.864) in ALL 4 Mid-South themes!
    # When no item spawns here, MiSideEnvironment.cs spawns the potted trailing ivy (miside-mid-shelf-plant.bin) on top!
    B.add_group(s21, "Mid_WallShelf_PaintingSpot", [7990], rot_deg=0, scale=2.05,
                anchor_src=(-14.901, 2.170, 1.825), anchor_dst=(-15.19, 24.20, -7.864),
                add_collider=True, plan_color=(210, 175, 130))
    # Standing Mirror in NW corner between PC Desk and LongTumb (X=-12.95..-11.65, Z=-2.98..-1.86)
    B.add_group(s21, "StandingMirror", RIDS_MIRROR, rot_deg=180, scale=2.08,
                anchor_src=(-9.635, 0.0, -3.99), anchor_dst=(-12.30, Y_FLOOR, -1.86),
                add_collider=True, plan_color=(140, 245, 255))

    # 3. East Wall (X=-0.74, Z=-8.20..-4.70, cleanly North of Bed 2 & South of NE corner!) — 3 openable vanity drawers!
    add_split_drawer_furniture(B, s21, "MakeupVanity", 8022, RIDS_MUTABLE[1:], rot_deg=180, scale=2.12,
                               anchor_src=(-11.00, 0.0, -0.975), anchor_dst=(-0.74, Y_FLOOR, -6.25),
                               plan_color=(255, 160, 220), col_label="Mid_Vanity")
    B.add_group(s21, f"Poster2_{theme}", RIDS_PIC4, rot_deg=90, scale=2.10,
                anchor_src=(-5.55, 1.44, 3.00), anchor_dst=(-0.74, 23.45, -3.10),
                add_collider=False, plan_color=(255, 220, 140), mat_override=pm)
    # Bedside Nightstand + Alarm Clock + Lamp on South wall (1 openable drawer!)
    add_split_drawer_furniture(B, s21, "Bedtumb_Clock", 8273, RIDS_BEDTUMB[1:], rot_deg=0, scale=2.15,
                               anchor_src=(-8.75, 0.0, -3.86), anchor_dst=(-11.00, Y_FLOOR, -12.66),
                               plan_color=(160, 220, 255), col_label="Mid_Bedtumb")

    # 4. SIGNATURE CHARACTER AREA (NE corner & NW corner — keeping SW walkthrough wardrobe door swing 100% clear!)
    if theme == "cappie":
        B.add_group(s9, "Cappie_Guitar_Stand", [9400, 8812], rot_deg=180, scale=2.25,
                    anchor_src=(-25.80, 0.0, 7.85), anchor_dst=(-1.65, Y_FLOOR, -2.65),
                    add_collider=True, plan_color=(255, 100, 180))
        B.add_group(s9, "Cappie_HammerToy", [9582], rot_deg=90, scale=1.90,
                    anchor_src=(-24.45, 0.68, 7.85), anchor_dst=(-1.35, Y_FLOOR + 2.15, -5.60),
                    add_collider=False, plan_color=(255, 120, 200))
        # Place Cappie's BathDucks neatly on open front-South corner of PC_GamingDesk (Y_top=21.93), clear of Bedtumb_Clock!
        B.add_group(s9, "Cappie_BathDucks", [8702, 8743, 8701], rot_deg=90, scale=1.90,
                    anchor_src=(-24.10, 0.13, 10.81), anchor_dst=(-13.95, Y_FLOOR + 1.83, -6.95),
                    add_collider=False, plan_color=(255, 240, 80))
        B.add_group(s21, "Cappie_BigLamp", RIDS_BIGLAMP, rot_deg=0, scale=2.10,
                    anchor_src=(-3.58, 0.0, 1.475), anchor_dst=(-14.30, Y_FLOOR, -2.55),
                    add_collider=True, plan_color=(255, 240, 130))
    elif theme == "longhair":
        B.add_group(s5, "Classic_TableGame", [6025], rot_deg=0, scale=1.65,
                    anchor_src=(-7.46, 0.0, 0.78), anchor_dst=(-5.80, Y_FLOOR, -6.20),
                    add_collider=True, plan_color=(130, 230, 255))
        B.add_group(s5, "Classic_Console", [6009], rot_deg=0, scale=1.80,
                    anchor_src=(0.475, 0.14, -3.38), anchor_dst=(-5.80, Y_FLOOR + 0.78, -6.20),
                    add_collider=False, plan_color=(100, 180, 255))
        B.add_group(s5, "Classic_PadBlue", [5859], rot_deg=0, scale=1.80,
                    anchor_src=(0.74, 0.69, -1.255), anchor_dst=(-5.05, Y_FLOOR + 0.78, -6.10),
                    add_collider=False, plan_color=(100, 180, 255))
        B.add_group(s5, "Classic_PadPink", [6085], rot_deg=0, scale=1.80,
                    anchor_src=(-0.19, 0.69, -1.405), anchor_dst=(-6.55, Y_FLOOR + 0.78, -6.10),
                    add_collider=False, plan_color=(255, 130, 200))
        B.add_group(s21, "Classic_CubeShelves", RIDS_CUBESHLF, rot_deg=0, scale=2.10,
                    anchor_src=(-4.31, 1.25, -3.31), anchor_dst=(-0.74, 23.60, -3.10),
                    add_collider=False, plan_color=(120, 240, 150))
        B.add_group(s21, "Classic_BedSeat", RIDS_BEDSEAT, rot_deg=90, scale=1.95,
                    anchor_src=(-7.65, 0.0, -0.90), anchor_dst=(-1.85, Y_FLOOR, -3.15),
                    add_collider=True, plan_color=(240, 180, 220))
    elif theme == "sleepy":
        # Note: Sleepy_CozyPillows are now spawned individually as pushable physics cushions (miside-sleepy-pillows.bin)!
        # (Sleepy_MoonLamp above Mid-South bedroom door removed per user request)
        B.add_group(s21, "Sleepy_BigLamp", RIDS_BIGLAMP, rot_deg=0, scale=2.15,
                    anchor_src=(-3.58, 0.0, 1.475), anchor_dst=(-1.55, Y_FLOOR, -2.55),
                    add_collider=True, plan_color=(255, 240, 130))
        # Place Teddy cleanly on floor beside Sleepy_BigLamp & Tetris on open PC desk corner (zero clipping with Bedtumb_Clock!)
        B.add_group(s21, "Sleepy_Teddy", [8332], rot_deg=270, scale=2.00,
                    anchor_src=(-8.40, 0.86, -4.22), anchor_dst=(-2.15, Y_FLOOR + 0.02, -3.25),
                    add_collider=False, plan_color=(255, 200, 150))
        B.add_group(s21, "Sleepy_Tetris", [7483], rot_deg=90, scale=2.10,
                    anchor_src=(-6.175, -0.01, -1.64), anchor_dst=(-13.85, Y_FLOOR + 1.83, -6.95),
                    add_collider=False, plan_color=(160, 255, 240))
    else:  # kind
        # (Kind_CornerBookcase beside entrance door removed per user request)
        # Place Kind_Plant1 cleanly on open front-South corner of PC_GamingDesk (zero clipping with Bedtumb_Clock!)
        B.add_group(s21, "Kind_Plant1", [8144], rot_deg=0, scale=1.95,
                    anchor_src=(-3.43, 0.74, -2.51), anchor_dst=(-14.10, Y_FLOOR + 1.83, -6.95),
                    add_collider=False, plan_color=(100, 240, 120))
        B.add_group(s21, "Kind_Basket", RIDS_BASKET, rot_deg=0, scale=2.10,
                    anchor_src=(-10.81, 0.0, -1.885), anchor_dst=(-14.35, Y_FLOOR, -2.45),
                    add_collider=True, plan_color=(200, 180, 255))

    # 5. Center Cozy Carpet (with thin walkable BoxCollider!)
    B.add_group(s21, "Mid_CenterCarpet", RIDS_CARPET, rot_deg=0, scale=2.25,
                anchor_src=(-7.535, 0.0, 0.805), anchor_dst=(-6.00, Y_FLOOR + 0.004, -6.20),
                custom_colliders=carpet_col("Mid_Carpet_Surface"), plan_color=(255, 120, 200))

    B.write(BUILD / f"miside-bedroom-mid-{theme}.bin")
    return B


def build_west_north_bedroom(theme: str, s21: Scene, s9: Scene, s5: Scene, s19: Scene):
    """WEST-NORTH HALLWAY-END BEDROOM (NW): X in [-20.79 .. -7.54], Z in [-1.52 .. 13.95].
    Preserved & MUST KEEP CLEAR:
      - Bed (BedSovrum1):    X=[-20.70..-17.16], Z=[6.36..13.84] (PlayerOutsideBed1 at -16.18, 8.91)
      - Window 1 (West):     X=-20.79, Z=[3.80..7.80]
      - Doorway (NE):        X=[-10.50..-7.54], Z=[9.50..13.95]
      - SECRET movingBookshelf (West-South): X=[-20.79..-18.00], Z=[-1.52..2.80] (KEEP 100% CLEAR!)
      - SECRET Lever TavlaSR1/Tavelspak (North): X=[-14.20..-10.80], Z=[13.00..13.95] (KEEP 100% CLEAR!)
      - GrannyStartPos2:     (-10.25, 0.60) & Nav5: (-15.14, 2.73)
    Standardized Dresser spot (South wall, replaces old Granny dresser):
      - LongTumb at X=[-15.60..-11.92], Z=[-1.48..-0.24], flat top Y=21.64!
        (Holds VapennyckelPl5, AvbitarePL1, Wrench_PL2, Topplock_PL4 cleanly in ALL 4 themes!)
    """
    print(f"\n=== Building WEST-NORTH BEDROOM (theme={theme}) ===")
    B = RoomBuilder(f"West_{theme}")
    pm = theme_poster_mat(theme)

    # 1. Standardized BedRoom LongTumb on South wall (4 openable drawers!)
    add_split_drawer_furniture(B, s21, "LongTumb_Dresser", 8014, [], rot_deg=180, scale=2.30,
                               anchor_src=(-7.635, 0.0, 2.95), anchor_dst=(-13.76, Y_FLOOR, -1.48),
                               plan_color=(255, 190, 120), col_label="West_LongTumb")
    B.add_group(s21, f"Poster1_{theme}", RIDS_PIC2, rot_deg=180, scale=2.15,
                anchor_src=(-9.77, 1.45, 3.00), anchor_dst=(-13.76, 23.25, -1.49),
                add_collider=False, plan_color=(255, 220, 140), mat_override=pm)

    # 2. East Wall (X=-7.58, Z=-1.45..9.50):
    #    Note: The room's MiSide Wardrobe now replaces the sliding `movingBookshelf` on the West wall!
    #    SE corner now has a cozy Reading Chair + Side Table (100% clear of GrannyStartPos2 -10.25, 0.60!)
    B.add_group(s21, "SE_ReadingChair", RIDS_CHAIR, rot_deg=0, scale=1.95,
                anchor_src=(-5.31, 0.0, 2.22), anchor_dst=(-8.65, Y_FLOOR, -0.45),
                add_collider=True, plan_color=(255, 175, 150))
    B.add_group(s21, "SE_MiniTable", RIDS_MINITBL, rot_deg=0, scale=1.95,
                anchor_src=(-6.295, 0.0, 2.495), anchor_dst=(-8.25, Y_FLOOR, 1.05),
                add_collider=True, plan_color=(190, 210, 255))
    add_pc_gaming_desk(B, s21, rot_deg=270, scale=1.94, anchor_dst=(-7.57, Y_FLOOR, 4.50), col_name="West_PCDesk", include_chibi=False)
    add_split_drawer_furniture(B, s21, "MakeupVanity", 8022, RIDS_MUTABLE[1:], rot_deg=180, scale=1.98,
                               anchor_src=(-11.00, 0.0, -0.975), anchor_dst=(-7.58, Y_FLOOR, 8.10),
                               plan_color=(255, 160, 220), col_label="West_Vanity")
    # East wall above MakeupVanity & PC Gaming Desk (per user Image 1 markings):
    #   - Left (above Vanity): Small framed Citlali picture (RIDS_PIC6 rid=7913)
    #   - Center (above PC Monitor): Kitchen hallway small bookshelf (West_WallShelf1: 8197 KitchenTumbs + 8189 Books, rot=180 facing -X!)
    #   - Right (Z=0.2..2.7): 2-3 random small framed Citlali pictures spawned dynamically each run by MiSidePictureFrames!
    B.add_group(s21, f"EastWall_SmallCitlaliPic_{theme}", RIDS_PIC6, rot_deg=0, scale=2.05,
                anchor_src=(-4.294, 1.807, -1.833), anchor_dst=(-7.58, 24.55, 8.10),
                add_collider=False, plan_color=(255, 220, 140), mat_override=pm)
    B.add_group(s21, "EastWall_KitchenHallBookShelf", [8197, 8189], rot_deg=180, scale=(2.05, 2.05, 2.35),
                anchor_src=(5.302, 1.94, 5.20), anchor_dst=(-7.58, 24.45, 5.05),
                add_collider=False, plan_color=(160, 210, 255))

    # 3. North Wall between Bed (X<=-17.16) and Secret Painting Lever (X>=-14.20):
    add_split_drawer_furniture(B, s21, "Bedtumb_Clock", 8273, RIDS_BEDTUMB[1:], rot_deg=180, scale=2.15,
                               anchor_src=(-8.75, 0.0, -3.86), anchor_dst=(-16.25, Y_FLOOR, 13.90),
                               plan_color=(160, 220, 255), col_label="West_Bedtumb")
    B.add_group(s21, "StandingMirror", RIDS_MIRROR, rot_deg=180, scale=2.05,
                anchor_src=(-9.635, 0.0, -3.99), anchor_dst=(-14.85, Y_FLOOR, 13.90),
                add_collider=True, plan_color=(140, 245, 255))

    # 4. SIGNATURE CHARACTER AREA (SW gap X=-17.6..-15.8 clear of Secret Bookshelf & LongTumb + Center-Floor rug zone X=-13.8, Z=6.4)!
    if theme == "cappie":
        B.add_group(s9, "Cappie_Guitar_Stand", [9400, 8812], rot_deg=0, scale=2.25,
                    anchor_src=(-25.80, 0.0, 7.85), anchor_dst=(-16.70, Y_FLOOR, -0.80),
                    add_collider=True, plan_color=(255, 100, 180))
        # Place Cappie_HammerToy cleanly on empty SE_MiniTable (Y_top=21.33), zero clipping with Bedtumb_Clock!
        B.add_group(s9, "Cappie_HammerToy", [9582], rot_deg=0, scale=1.80,
                    anchor_src=(-24.45, 0.68, 7.85), anchor_dst=(-8.25, Y_FLOOR + 1.24, 1.05),
                    add_collider=False, plan_color=(255, 120, 200))
        B.add_group(s9, "Cappie_BathDucks", [8702, 8743, 8701], rot_deg=0, scale=2.10,
                    anchor_src=(-24.10, 0.13, 10.81), anchor_dst=(-8.30, Y_FLOOR + 2.02, 7.60),
                    add_collider=False, plan_color=(255, 240, 80))
        B.add_group(s21, "Cappie_BigLamp", RIDS_BIGLAMP, rot_deg=0, scale=2.10,
                    anchor_src=(-3.58, 0.0, 1.475), anchor_dst=(-10.85, Y_FLOOR, -0.82),
                    add_collider=True, plan_color=(255, 240, 130))
    elif theme == "longhair":
        B.add_group(s5, "Classic_TableGame", [6025], rot_deg=90, scale=1.65,
                    anchor_src=(-7.46, 0.0, 0.78), anchor_dst=(-13.80, Y_FLOOR, 6.40),
                    add_collider=True, plan_color=(130, 230, 255))
        B.add_group(s5, "Classic_Console", [6009], rot_deg=90, scale=1.80,
                    anchor_src=(0.475, 0.14, -3.38), anchor_dst=(-13.80, Y_FLOOR + 0.78, 6.40),
                    add_collider=False, plan_color=(100, 180, 255))
        B.add_group(s5, "Classic_PadBlue", [5859], rot_deg=90, scale=1.80,
                    anchor_src=(0.74, 0.69, -1.255), anchor_dst=(-13.70, Y_FLOOR + 0.78, 5.65),
                    add_collider=False, plan_color=(100, 180, 255))
        B.add_group(s5, "Classic_PadPink", [6085], rot_deg=90, scale=1.80,
                    anchor_src=(-0.19, 0.69, -1.405), anchor_dst=(-13.70, Y_FLOOR + 0.78, 7.15),
                    add_collider=False, plan_color=(255, 130, 200))
        B.add_group(s21, "Classic_BedSeat", RIDS_BEDSEAT, rot_deg=0, scale=2.05,
                    anchor_src=(-7.65, 0.0, -0.90), anchor_dst=(-18.80, Y_FLOOR, 4.90),
                    add_collider=True, plan_color=(240, 180, 220))
    elif theme == "sleepy":
        # Note: Sleepy_CozyPillows are now spawned individually as pushable physics cushions (miside-sleepy-pillows.bin)!
        B.add_group(s21, "Sleepy_MoonLamp", RIDS_MOONLAMP, rot_deg=0, scale=2.20,
                    anchor_src=(-7.70, 3.27, -4.00), anchor_dst=(-16.25, 24.60, 13.88),
                    add_collider=False, plan_color=(255, 245, 160))
        B.add_group(s21, "Sleepy_BigLamp", RIDS_BIGLAMP, rot_deg=0, scale=2.10,
                    anchor_src=(-3.58, 0.0, 1.475), anchor_dst=(-10.85, Y_FLOOR, -0.82),
                    add_collider=True, plan_color=(255, 240, 130))
        # Place Teddy cleanly on empty SE_MiniTable (Y_top=21.33) & Tetris on open PC desk corner (zero clipping with Bedtumb_Clock!)
        B.add_group(s21, "Sleepy_Teddy", [8332], rot_deg=270, scale=1.95,
                    anchor_src=(-8.40, 0.86, -4.22), anchor_dst=(-8.25, Y_FLOOR + 1.24, 1.05),
                    add_collider=False, plan_color=(255, 200, 150))
        B.add_group(s21, "Sleepy_Tetris", [7483], rot_deg=270, scale=2.10,
                    anchor_src=(-6.175, -0.01, -1.64), anchor_dst=(-8.75, Y_FLOOR + 1.76, 5.75),
                    add_collider=False, plan_color=(160, 255, 240))
    else:  # kind
        add_split_drawer_furniture(B, s21, "Kind_TumbBedroom", 8323, [], rot_deg=90, scale=2.10,
                                   anchor_src=(-4.31, 0.0, -0.88), anchor_dst=(-10.95, Y_FLOOR, -1.48),
                                   plan_color=(140, 230, 160), col_label="West_Kind_TumbBedroom")
        B.add_group(s21, "Kind_Plant1", [8144], rot_deg=0, scale=2.00,
                    anchor_src=(-3.43, 0.74, -2.51), anchor_dst=(-10.95, Y_FLOOR + 2.13, -0.85),
                    add_collider=False, plan_color=(100, 240, 120))
        B.add_group(s21, "Kind_Basket", RIDS_BASKET, rot_deg=0, scale=2.10,
                    anchor_src=(-10.81, 0.0, -1.885), anchor_dst=(-16.70, Y_FLOOR, -0.80),
                    add_collider=True, plan_color=(200, 180, 255))

    # 6. Center Cozy Carpet (with thin walkable BoxCollider!)
    B.add_group(s21, "West_CenterCarpet", RIDS_CARPET, rot_deg=0, scale=2.25,
                anchor_src=(-7.535, 0.0, 0.805), anchor_dst=(-13.80, Y_FLOOR + 0.004, 6.40),
                custom_colliders=carpet_col("West_Carpet_Surface"), plan_color=(255, 120, 200))

    B.write(BUILD / f"miside-bedroom-west-{theme}.bin")
    return B


def draw_floor2_blueprint(b_player: RoomBuilder, b_mid: RoomBuilder, b_west: RoomBuilder):
    """Full Floor-2 3-Bedroom Top-Down Verification Blueprint (X in [-21.5..20.5], Z in [-13.5..14.8])."""
    W, H = 1400, 960
    im = Image.new("RGB", (W, H), (22, 18, 30))
    dr = ImageDraw.Draw(im)

    def to_px(x, z):
        px = int((x + 21.5) / 42.0 * W)
        py = int((14.8 - z) / 28.3 * H)
        return px, py

    # Draw 3 Bedroom wall rectangles
    rooms = [
        ("WEST-NORTH BEDROOM (Random: Cappie preview)", (-20.79, -1.52), (-7.54, 13.95)),
        ("MID-SOUTH BEDROOM (Random: LongHair preview)", (-15.22, -12.71), (-0.70, -1.82)),
        ("PLAYER BEDROOM (FIXED: Mila)", (-0.30, -12.71), (19.58, -1.82)),
    ]
    for title, (x0, z0), (x1, z1) in rooms:
        a, b = to_px(x0, z1)
        c, d = to_px(x1, z0)
        dr.rectangle((a, b, c, d), fill=(42, 34, 54), outline=(255, 255, 255), width=3)
        dr.text((a + 8, b - 16), title, fill=(255, 255, 255))

    # Preserved fixtures & clear zones
    fixed = [
        # Player Bed
        ("BED 3 (KEEP)", (16.00, -9.43), (19.54, -1.95), (100, 200, 120)),
        ("PLAYER DESK (KEEP)", (7.00, -4.88), (12.30, -1.85), (100, 170, 230)),
        ("WIN 3", (7.50, -12.80), (11.40, -12.40), (255, 220, 90)),
        ("DOOR P (CLEAR)", (0.80, -4.40), (4.20, -1.82), (220, 80, 80)),
        ("Start/Nav6", (12.20, -7.60), (15.20, -6.30), (255, 255, 110)),
        ("ITEMS:Book+Note", (12.40, -12.30), (14.60, -11.65), (255, 120, 255)),
        # Mid-South Bed
        ("BED 2 (KEEP)", (-8.33, -12.61), (-0.85, -9.07), (100, 200, 120)),
        ("WIN 2", (-10.40, -12.80), (-6.50, -12.40), (255, 220, 90)),
        ("DOOR M (CLEAR)", (-6.40, -4.40), (-2.60, -1.82), (220, 80, 80)),
        ("Nav7", (-11.20, -5.70), (-10.40, -4.90), (255, 255, 110)),
        ("ITEMS:Cog/Bat/SG/Ammo", (-11.10, -2.80), (-8.00, -2.10), (255, 120, 255)),
        # West-North Bed
        ("BED 1 (KEEP)", (-20.70, 6.36), (-17.16, 13.84), (100, 200, 120)),
        ("WIN 1", (-20.90, 3.80), (-20.50, 7.80), (255, 220, 90)),
        ("DOOR W (CLEAR)", (-10.40, 9.60), (-7.54, 13.80), (220, 80, 80)),
        ("SECRET BOOKSHELF", (-20.79, -1.45), (-18.10, 2.75), (255, 150, 60)),
        ("SECRET LEVER", (-14.10, 13.10), (-10.90, 13.95), (255, 150, 60)),
        ("Nav5", (-15.50, 2.35), (-14.75, 3.10), (255, 255, 110)),
        ("GrannyPos2", (-10.60, 0.25), (-9.90, 0.95), (255, 255, 110)),
        ("ITEMS:Key/Pliers/Wr/Eng", (-15.20, -1.15), (-12.30, -0.50), (255, 120, 255)),
    ]
    for lbl, (lx, lz), (hx, hz), col in fixed:
        a, b = to_px(lx, hz)
        c, d = to_px(hx, lz)
        dr.rectangle((a, b, c, d), fill=col, outline=(255, 255, 255), width=2)
        dr.text((a + 3, b + 3), lbl, fill=(10, 10, 15))

    for builder in (b_player, b_mid, b_west):
        for lbl, lo, hi, col in builder.footprints:
            a, b = to_px(lo[0], hi[2])
            c, d = to_px(hi[0], lo[2])
            dr.rectangle((a, b, c, d), outline=col, width=3)
            dr.text((a + 3, b + 3), lbl, fill=col)

    im.save(PLAN_PNG)
    print(f"\nSaved 3-bedroom verification blueprint -> {PLAN_PNG}")


def export_desk_drawers(s21: Scene, s9: Scene = None):
    """Export ALL 51 interactive sliding drawers across the entire house into miside-desk-drawers.bin (MIDDRW02):
      - 6 PC Gaming Desk drawers (Player, Mid, West x 2)
      - 4 Player LongTumb drawers (LOCKED BY DEFAULT -> flags=1, plays DoorLocked audio!)
      - 1 Player Bedtumb + 4 Player TumbBedroom drawers
      - 4 Mid LongTumb + 3 Mid MakeupVanity + 1 Mid Bedtumb drawers
      - 4 West LongTumb + 3 West MakeupVanity + 1 West Bedtumb + 4 West Kind TumbBedroom (theme='west:kind')
      - 1 Living SofaTumb1 + 1 Living SofaTumb2 + 2 Living CornerTumb drawers
      - 3 Kitchen WestTumb + 2 Kitchen NorthTumbWindow drawers
      - 6 Backyard Hallway (Cappie Dining) LivingRoomBigTumb + 1 SofaTumb1 drawers
    """
    print("\n=== Exporting ALL 51 Interactive House-Wide Drawers (MIDDRW02) ===")
    cache = get_split_desk(s21)
    _, top_m, bot_m = cache["split"]

    records = []

    def append_drawer(lbl, mat_name, theme_filter, flags, dm, rot_deg, scale, asrc, adst,
                      slide_w, front_lo_src, front_hi_src, floor_lo_src, floor_hi_src,
                      inner_lo_src, inner_hi_src):
        asrc_a = np.asarray(asrc, dtype=np.float64)
        adst_a = np.asarray(adst, dtype=np.float64)
        tris = dm["subs"][0]
        used = np.unique(tris.flatten())
        remap = np.full(len(dm["verts"]), -1, dtype=np.int64)
        remap[used] = np.arange(len(used), dtype=np.int64)
        v_w = rot_y((dm["verts"][used] - asrc_a) * scale, rot_deg) + adst_a
        n_w = rot_y(dm["nrm"][used], rot_deg)
        n_w = n_w / np.maximum(np.linalg.norm(n_w, axis=1, keepdims=True), 1e-8)
        uv = dm["uv"][used].copy()
        t = remap[tris]
        if avg_dot(v_w, n_w, t) < 0:
            t = t[:, [0, 2, 1]]
        lo, hi = v_w.min(0), v_w.max(0)
        closed_pos = 0.5 * (lo + hi)
        v_loc = v_w - closed_pos

        def box_to_loc(c0, c1, min_sz=0.04):
            corners = np.array([
                [c0[0], c0[1], c0[2]], [c1[0], c0[1], c0[2]], [c0[0], c1[1], c0[2]], [c1[0], c1[1], c0[2]],
                [c0[0], c0[1], c1[2]], [c1[0], c0[1], c1[2]], [c0[0], c1[1], c1[2]], [c1[0], c1[1], c1[2]],
            ], dtype=np.float64)
            pw = rot_y((corners - asrc_a) * scale, rot_deg) + adst_a - closed_pos
            blo, bhi = pw.min(0), pw.max(0)
            return 0.5 * (blo + bhi), np.maximum(bhi - blo, min_sz)

        front_c, front_sz = box_to_loc(front_lo_src, front_hi_src, 0.12)
        floor_c, floor_sz = box_to_loc(floor_lo_src, floor_hi_src, 0.04)
        # Inner floor top center (local to drawer!) and usable interior (W, H, D)
        i_corners = np.array([
            [inner_lo_src[0], inner_lo_src[1], inner_lo_src[2]],
            [inner_hi_src[0], inner_lo_src[1], inner_lo_src[2]],
            [inner_lo_src[0], inner_hi_src[1], inner_lo_src[2]],
            [inner_hi_src[0], inner_hi_src[1], inner_lo_src[2]],
            [inner_lo_src[0], inner_lo_src[1], inner_hi_src[2]],
            [inner_hi_src[0], inner_lo_src[1], inner_hi_src[2]],
            [inner_lo_src[0], inner_hi_src[1], inner_hi_src[2]],
            [inner_hi_src[0], inner_hi_src[1], inner_hi_src[2]],
        ], dtype=np.float64)
        ipw = rot_y((i_corners - asrc_a) * scale, rot_deg) + adst_a - closed_pos
        ilo, ihi = ipw.min(0), ipw.max(0)
        inner_floor_c = np.array([0.5 * (ilo[0] + ihi[0]), ilo[1], 0.5 * (ilo[2] + ihi[2])], dtype=np.float64)
        inner_sz = np.maximum(ihi - ilo, 0.05)

        records.append((
            lbl, mat_name, theme_filter, int(flags),
            closed_pos, np.asarray(slide_w, dtype=np.float64),
            front_c, front_sz, floor_c, floor_sz, inner_floor_c, inner_sz,
            v_loc, n_w, uv, t
        ))
        print(f"  drawer {lbl:24s} [{mat_name:16s}] flg={flags} closed={closed_pos.round(2)} slide={np.round(slide_w, 2)} inSz={inner_sz.round(2)}")

    # 1. 6 PC Gaming Desk Drawers (existing ComputerTable split)
    desk_configs = [
        ("Player_PCDesk", 180, 2.65, (-5.409, 0.003, -3.990), (9.650, 20.105, -1.818), (0.0, 0.0, -0.92)),
        ("Mid_PCDesk",     90, 2.02, (-5.400, 0.000, -3.990), (-15.190, Y_FLOOR, -5.650), (0.72, 0.0, 0.0)),
        ("West_PCDesk",   270, 1.94, (-5.400, 0.000, -3.990), (-7.570, Y_FLOOR, 4.500), (-0.69, 0.0, 0.0)),
    ]
    for prefix, rot_deg, scale, asrc, adst, sdelta in desk_configs:
        for slot_name, dm, y0, y1 in (("Top", top_m, 0.460, 0.669), ("Bot", bot_m, 0.195, 0.404)):
            front_lo = np.array([-6.385, y0, -2.990])
            front_hi = np.array([-5.942, y1, -2.920])
            floor_lo = np.array([-6.370, y0 + 0.006, -3.550])
            floor_hi = np.array([-5.957, y0 + 0.020, -2.974])
            inner_lo = np.array([-6.356, y0 + 0.020, -3.536])
            inner_hi = np.array([-5.971, y1 - 0.016, -2.974])
            append_drawer(f"{prefix}_{slot_name}", "ComputerTable", "", 0, dm, rot_deg, scale, asrc, adst,
                          sdelta, front_lo, front_hi, floor_lo, floor_hi, inner_lo, inner_hi)

    # 2. All 38 Bedroom, Living Room & Kitchen Furniture Drawers
    Y_F1 = 13.27
    S_KIT = 2.08
    furn_placements = [
        # (prefix, rid, rot_deg, scale, anchor_src, anchor_dst, theme_filter, flags)
        # --- Player Bedroom ---
        # Player_LongTumb opposite bed (behind Citlali sleep pillow in LA PEACE mode) -> LOCKED BY DEFAULT (flags=1)!
        ("Player_LongTumb",    8014, 180, 2.30, (-7.635, 0.0,  2.95),  (13.64, Y_FLOOR, -12.66), "",          1),
        ("Player_Bedtumb",     8273,   0, 2.20, (-8.75,  0.0, -3.86),  (16.26, Y_FLOOR, -12.66), "",          0),
        ("Player_TumbBedroom", 8323,  90, 2.25, (-4.31,  0.0, -0.88),  ( 6.25, Y_FLOOR, -12.66), "",          0),
        # --- Mid-South Bedroom (next to Player's room, Image 2!) ---
        ("Mid_LongTumb",       8014,   0, 2.30, (-7.635, 0.0,  2.95),  (-9.56, Y_FLOOR,  -1.86), "",          0),
        ("Mid_Vanity",         8022, 180, 2.12, (-11.00, 0.0, -0.975), (-0.74, Y_FLOOR,  -6.25), "",          0),
        ("Mid_Bedtumb",        8273,   0, 2.15, (-8.75,  0.0, -3.86),  (-11.00, Y_FLOOR, -12.66), "",         0),
        # --- West-North Bedroom (end of hall) ---
        ("West_LongTumb",      8014, 180, 2.30, (-7.635, 0.0,  2.95),  (-13.76, Y_FLOOR,  -1.48), "",         0),
        ("West_Vanity",        8022, 180, 1.98, (-11.00, 0.0, -0.975), (-7.58,  Y_FLOOR,   8.10), "",         0),
        ("West_Bedtumb",       8273, 180, 2.15, (-8.75,  0.0, -3.86),  (-16.25, Y_FLOOR,  13.90), "",         0),
        ("West_Kind_Tumb",     8323,  90, 2.10, (-4.31,  0.0, -0.88),  (-10.95, Y_FLOOR,  -1.48), "west:kind", 0),
        # --- Living Room (Floor 1 NW RumBV) ---
        ("Living_SofaTumb2",   7400, 270, 1.80, (-1.813, 0.0,  3.002), (-20.70, Y_F1,    10.35), "",          0),
        ("Living_SofaTumb1",   8181, 180, 1.80, (-1.340, 0.0,  1.024), (-16.05, Y_F1,    -1.42), "",          0),
        ("Living_CornerTumb",  8148,   0, 1.85, ( 4.927, 0.0, -0.904), (-7.65,  Y_F1,    -1.42), "",          0),
        # --- Kitchen (Floor 1 NE) ---
        ("Kitchen_NorthTumb",  8217, 270, S_KIT, (10.26, 0.0,  3.05),  (15.15,  Y_F1,    13.90), "",          0),
        ("Kitchen_WestTumb",   8193,   0, S_KIT, ( 5.30, 0.0,  3.105), ( 6.43,  Y_F1,     5.40), "",          0),
    ]
    for prefix, rid, rot_deg, scale, asrc, adst, tfilter, flags in furn_placements:
        mat_name, _, drawers = get_split_furniture(s21, rid)
        for d in drawers:
            slide_w = rot_y(np.asarray([d["slide_delta_src"] * scale], dtype=np.float64), rot_deg)[0]
            append_drawer(
                f"{prefix}_{d['suffix']}", mat_name, tfilter, flags, d["mesh"],
                rot_deg, scale, asrc, adst, slide_w,
                d["front_lo"], d["front_hi"], d["floor_lo"], d["floor_hi"],
                d["inner_lo"], d["inner_hi"]
            )

    # 3. Backyard Hallway / Cappie Dining (Floor 1 SE, level9): LivingRoomBigTumb (3 wide drawers)
    #    (Cappie_SofaTumb1 removed per user Image 3: that side table has no drawer!)
    if s9 is not None:
        cappie_placements = [
            ("Cappie_LivingBigTumb", 8519, 0, 1.85, (-24.24, 0.0, 3.13), (2.75, Y_F1, -1.84), "", 0),
        ]
        for prefix, rid, rot_deg, scale, asrc, adst, tfilter, flags in cappie_placements:
            mat_name, _, drawers = get_split_furniture(s9, rid)
            for d in drawers:
                slide_w = rot_y(np.asarray([d["slide_delta_src"] * scale], dtype=np.float64), rot_deg)[0]
                append_drawer(
                    f"{prefix}_{d['suffix']}", mat_name, tfilter, flags, d["mesh"],
                    rot_deg, scale, asrc, adst, slide_w,
                    d["front_lo"], d["front_hi"], d["floor_lo"], d["floor_hi"],
                    d["inner_lo"], d["inner_hi"]
                )

    out_path = BUILD / "miside-desk-drawers.bin"
    with out_path.open("wb") as f:
        f.write(b"MIDDRW02")
        f.write(struct.pack("<i", len(records)))
        for (lbl, mat_name, theme_filter, flags,
             closed_pos, slide_w, front_c, front_sz, floor_c, floor_sz, inner_c, inner_sz,
             v_loc, n_w, uv, t) in records:
            for s in (lbl, mat_name, theme_filter):
                sb = s.encode("utf-8")
                f.write(struct.pack("<i", len(sb)))
                f.write(sb)
            f.write(struct.pack("<i", flags))
            f.write(struct.pack("<24f", *closed_pos, *slide_w, *front_c, *front_sz, *floor_c, *floor_sz, *inner_c, *inner_sz))
            f.write(struct.pack("<ii", len(v_loc), 1))
            f.write(v_loc.astype("<f4").tobytes())
            f.write(n_w.astype("<f4").tobytes())
            f.write(uv.astype("<f4").tobytes())
            idx = t.flatten().astype("<i4")
            f.write(struct.pack("<i", len(idx)))
            f.write(idx.tobytes())
    print(f"  => Wrote {out_path.name} ({len(records)} house-wide drawers, {out_path.stat().st_size} bytes)")


def export_sleepy_pillows(s19: Scene):
    """Export each of the 4 Sleepy Mita floor cushions individually (flush-grounded at local center with
    bottom at -0.5*height, ZERO floating!) into miside-sleepy-pillows.bin (MISPLW01) so MiSideEnvironment.cs
    spawns them as pushable physics Rigidbodies resting cleanly on top of the bedroom center carpet!"""
    print("\n=== Exporting 4 Pushable Sleepy Floor Cushions ===")
    S = 2.10
    rids = [3682, 4011, 3545, 3802]
    # Nicely spaced horizontal offsets (dx, dz) around the center of the bedroom carpet (no overlap!)
    carpet_offsets = [(-1.05, 0.72), (0.85, 0.82), (-0.82, -0.88), (0.98, -0.68)]
    records = []
    for (rid, (dx, dz)) in zip(rids, carpet_offsets):
        go, _, _, _ = s19.info(rid)
        m = s19.mesh(rid)
        tris = m["subs"][0]
        used = np.unique(tris.flatten())
        remap = np.full(len(m["verts"]), -1, dtype=np.int64)
        remap[used] = np.arange(len(used), dtype=np.int64)
        v = m["verts"][used] * S
        n = m["nrm"][used].copy()
        n = n / np.maximum(np.linalg.norm(n, axis=1, keepdims=True), 1e-8)
        uv = m["uv"][used].copy()
        t = remap[tris]
        if avg_dot(v, n, t) < 0:
            t = t[:, [0, 2, 1]]
        lo, hi = v.min(0), v.max(0)
        mid = 0.5 * (lo + hi)
        v_loc = v - mid
        sz = np.maximum(hi - lo, 0.10)
        print(f"  pillow {go.m_Name:18s}: verts={len(v_loc):4d} tris={len(t):4d} sz={sz.round(3)} carpetOff=({dx:+.2f},{dz:+.2f})")
        records.append((go.m_Name, dx, dz, sz, v_loc, n, uv, t))

    out_path = BUILD / "miside-sleepy-pillows.bin"
    with out_path.open("wb") as f:
        f.write(b"MISPLW01")
        f.write(struct.pack("<i", len(records)))
        for nm, dx, dz, sz, v_loc, n, uv, t in records:
            nb = nm.encode("utf-8")
            f.write(struct.pack("<i", len(nb)))
            f.write(nb)
            f.write(struct.pack("<5f", dx, dz, float(sz[0]), float(sz[1]), float(sz[2])))
            f.write(struct.pack("<ii", len(v_loc), 1))
            f.write(v_loc.astype("<f4").tobytes())
            f.write(n.astype("<f4").tobytes())
            f.write(uv.astype("<f4").tobytes())
            idx = t.flatten().astype("<i4")
            f.write(struct.pack("<i", len(idx)))
            f.write(idx.tobytes())
    print(f"  => Wrote {out_path.name} ({len(records)} pushable cushions, {out_path.stat().st_size} bytes)")


def export_mid_shelf_plant(s21: Scene):
    """Export Mila's trailing potted ivy (rid=8092, mats 'IvyPlant', 'IvyPlant Cutout') sitting cleanly
    on Mid_WallShelf_PaintingSpot (-15.19, 24.20, -7.864) -> miside-mid-shelf-plant.bin (MISPLT01).
    Shown only when NO pickup item spawns at TBplace1/TB1!"""
    print("\n=== Exporting Mid-South Conditional Shelf Ivy Plant ===")
    B = RoomBuilder("Mid_ShelfPlant")
    B.add_group(s21, "Mid_ShelfIvyPlant", [8092], rot_deg=0, scale=2.05,
                anchor_src=(-14.901, 2.170, 1.825), anchor_dst=(-15.19, 24.20, -7.864),
                add_collider=False, plan_color=(80, 220, 100))
    B.write(BUILD / "miside-mid-shelf-plant.bin", magic=b"MISPLT01")


def main():
    print("Loading MiSide scenes (level21 Mila, level9 Cappie, level5 Classic/LongHair, level19 Sleepy)...")
    s21 = Scene(str(MISIDE / "level21"))
    s9  = Scene(str(MISIDE / "level9"))
    s5  = Scene(str(MISIDE / "level5"))
    s19 = Scene(str(MISIDE / "level19"))

    b_player = build_player_bedroom_mila(s21)

    mids = {}
    wests = {}
    for theme in ("cappie", "longhair", "sleepy", "kind"):
        mids[theme] = build_mid_south_bedroom(theme, s21, s9, s5, s19)
        wests[theme] = build_west_north_bedroom(theme, s21, s9, s5, s19)

    export_desk_drawers(s21, s9)
    export_sleepy_pillows(s19)
    export_mid_shelf_plant(s21)
    draw_floor2_blueprint(b_player, mids["longhair"], wests["cappie"])


if __name__ == "__main__":
    main()
