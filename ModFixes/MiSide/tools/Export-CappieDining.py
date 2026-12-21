r"""Export ONLY Cappie's LIVING ROOM furniture & decor from MiSide level9 (Z in [-4.2..+3.2])
into Granny's Floor 1 SE Dining Room (F1_Dining_SE, the former Backyard-Door room, after sealing
Backdoor into a solid East wall at X = 19.5809).

Strictly uses ONLY objects from Cappie's Living Room in level9 (NO bedroom/bathroom items, NO static BigLamp!):
  - LivingTable + GamepadBlue + GamepadPink + PenBucket (SW wall, holds Book_PL1 & Shotgun3_PL3)
  - PlantTumb1 + Plant5 (SW & SE walls)
  - HallRoomPictures 1 (LIvingRoomPictures Cap) & HallRoomPictures 6 (LIvingRoomPictures)
  - LivingRoomBigTumb + Plant 2 (NW wall)
  - SofaTumb 1 + Box 1 (NW wall, holds Book_PL5)
  - TVTumb + TV + Loudspeakers + TVConsole + GameConsole + Books1 + Folders3 (NE wall)
  - SofaOttoman (NE & SE)
  - SofaTumb 2 + Plant 3 + BedroomTableLamp + RemoteTV + Books3 (East sealed wall)
  - BookChair + RotangBox + Plant 1 (East sealed wall)
  - LivingRoomBookScaff + Books4 + Folders1 (SE corner)
  - HallCarpet + Cappie's Iconic DDR Dance Pad (Dance + 3 Buttons + 3 Lights, flat & walkable!)

Preserves strictly:
  - Scaled Mila Dining Table + 4 Chairs (MiSide_BackyardDiningSet)
  - Evil Bowl (MiSide_EvilBowl) & Puzzle piece TB2
  - South Window (MiSide_HallWindow_2) + Dejavu JumpOutWindow / CanJumpOutTrigger
  - North Kitchen Doorway & West Open Archway (and TavlaVR beyond)
  - Relocated Extra-Lock Screwdriver Box + Conduit on East Wall
  - Citlali Waypoint Nav8 at (17.58, 13.90, -7.37)

Outputs:
  - F:\Granny\ModFixes\MiSide\build\miside-cappie-dining.bin (magic MICAP001)
  - Verification top-down blueprint PNG in scratch/verify_cappie_dining_plan.png
"""
import math
import re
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
PACK_ENV = Path(r"F:\Granny\ModFixes\MiSide\tools\Pack-Environment.py")
PLAN_PNG = Path(r"C:\Users\hauxn\.gemini\antigravity\brain\94509d17-66dd-43e6-9564-00733976299f\scratch\verify_cappie_dining_plan.png")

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


class CappieLivingBuilder:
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
                  anchor_src, anchor_dst, add_collider: bool = True,
                  custom_colliders=None, plan_color=(255, 130, 210), record_plan: bool = True,
                  tri_filter=None):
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
                if tri_filter is not None:
                    mask = tri_filter(rid, v, tris)
                    tris = tris[mask]
                    if len(tris) == 0:
                        continue
                mname = m["mats"][si]
                used = np.unique(tris.flatten())
                remap = np.full(len(v), -1, dtype=np.int64)
                remap[used] = np.arange(len(used), dtype=np.int64)
                pos = xform_pts(v[used], asrc, sc, rot_deg, adst)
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
        print(f"  {label:28s}: tris={total_tris:5d} lo={lo.round(3)} hi={hi.round(3)}")
        return lo, hi

    def verify_materials(self):
        pe = PACK_ENV.read_text(encoding="utf-8")
        packed = set(re.findall(r'assets/miside/environment/([^"/]+)\.mat', pe))
        missing = [m for m in sorted(self.mat_chunks.keys()) if m not in packed]
        if missing:
            raise RuntimeError(f"Unpacked materials referenced by CappieDining: {missing}")
        print(f"  Material check PASSED: all {len(self.mat_chunks)} materials exist in Pack-Environment.py!")

    def write(self, path: Path):
        self.verify_materials()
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
            f.write(b"MICAP001")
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
            for _, c, sz in self.colliders:
                f.write(struct.pack("<6f", float(c[0]), float(c[1]), float(c[2]),
                                           float(sz[0]), float(sz[1]), float(sz[2])))
        print(f"=> Wrote {path.name}: mats={len(mat_names)}, verts={len(verts)}, tris={sum(len(s)//3 for s in sub_indices)}, cols={len(self.colliders)}, size={path.stat().st_size} bytes")


def verify_no_overlap(B: CappieLivingBuilder):
    forbidden = [
        ("DiningTable+Chairs", (7.10, -10.85, 16.35, -4.55)),
        ("SouthWindow+Dejavu", (7.25, -12.80, 11.75, -10.80)),
        ("KitchenDoorway",     (6.75, -4.45,  11.25, -1.75)),
        ("ExtraLockBox",       (18.45, -3.55, 19.65, -1.75)),
        ("Nav8_Waypoint",      (16.95, -8.00, 18.20, -6.75)),
        ("WestArchway",        (-0.50, -12.05, 0.70, -2.40)),
    ]
    for lbl, c, sz in B.colliders:
        if sz[1] < 0.15:
            continue  # flat rug / dance pad walkable surface
        lo = c - 0.5 * sz
        hi = c + 0.5 * sz
        if lo[0] < -0.25 or hi[0] > 19.60 or lo[2] < -12.73 or hi[2] > -1.80:
            raise RuntimeError(f"Collider {lbl} pokes outside room bounds! lo={lo.round(2)} hi={hi.round(2)}")
        for flbl, (fx0, fz0, fx1, fz1) in forbidden:
            if hi[0] > fx0 and lo[0] < fx1 and hi[2] > fz0 and lo[2] < fz1:
                raise RuntimeError(f"Collider {lbl} overlaps forbidden zone {flbl}! col=[{lo[0]:.2f}..{hi[0]:.2f}]x[{lo[2]:.2f}..{hi[2]:.2f}] vs [{fx0}..{fx1}]x[{fz0}..{fz1}]")
    print("  Overlap & room-bounds verification PASSED (0 overlaps, 0 intrusions)!")


def draw_blueprint(B: CappieLivingBuilder):
    W, H = 1280, 760
    im = Image.new("RGB", (W, H), (22, 18, 30))
    dr = ImageDraw.Draw(im)

    def to_px(x, z):
        px = int((x + 1.5) / 22.5 * W)
        py = int((-0.8 - z) / 13.0 * H)
        return px, py

    a, b = to_px(-0.30, -1.82)
    c, d = to_px(19.58, -12.71)
    dr.rectangle((a, b, c, d), fill=(44, 34, 58), outline=(255, 255, 255), width=3)
    dr.text((a + 10, b - 20), "F1_Dining_SE (PURE Cappie LIVING ROOM ONLY + Sealed Backdoor East Wall X=19.58)", fill=(255, 255, 255))

    sa, sb = to_px(19.48, -5.64)
    sc, sd = to_px(19.72, -8.85)
    dr.rectangle((sa, sb, sc, sd), fill=(255, 90, 140), outline=(255, 255, 255), width=2)
    dr.text((sa - 125, (sb + sd) // 2 - 8), "SEALED BACKDOOR", fill=(255, 160, 200))

    fixed = [
        ("DINING TABLE (KEEP)", (7.54, -9.94), (15.94, -5.50), (190, 120, 180)),
        ("CHAIRS S", (9.50, -10.70), (14.10, -9.50), (160, 100, 150)),
        ("CHAIRS N", (9.50, -5.90), (14.10, -4.70), (160, 100, 150)),
        ("EVIL BOWL", (9.40, -7.10), (10.30, -6.20), (110, 230, 140)),
        ("TB2", (14.40, -6.90), (15.05, -6.20), (255, 240, 100)),
        ("WIN + DEJAVU (CLEAR)", (7.40, -12.75), (11.60, -10.85), (255, 210, 90)),
        ("KITCHEN DOOR (CLEAR)", (6.90, -3.50), (11.10, -1.82), (220, 90, 90)),
        ("EXTRALOCK (CLEAR)", (18.80, -3.30), (19.58, -1.82), (255, 140, 70)),
        ("NAV8", (17.20, -7.75), (17.95, -7.00), (255, 255, 110)),
        ("ARCHWAY (OPEN)", (-0.35, -12.00), (0.30, -2.40), (110, 190, 255)),
    ]
    for lbl, (lx, lz), (hx, hz), col in fixed:
        p0, p1 = to_px(lx, hz)
        p2, p3 = to_px(hx, lz)
        dr.rectangle((p0, p1, p2, p3), fill=col, outline=(255, 255, 255), width=2)
        dr.text((p0 + 4, p1 + 4), lbl, fill=(10, 10, 15))

    items = [
        ("Book_PL1", 2.15, -11.75),
        ("Shotgun3_PL3", 3.30, -11.75),
        ("Book_PL5", 5.35, -2.35),
    ]
    for ilbl, ix, iz in items:
        px, py = to_px(ix, iz)
        dr.ellipse((px - 6, py - 6, px + 6, py + 6), fill=(255, 255, 0), outline=(0, 0, 0), width=2)
        dr.text((px + 8, py - 6), ilbl, fill=(255, 255, 120))

    for lbl, lo, hi, col in B.footprints:
        p0, p1 = to_px(lo[0], hi[2])
        p2, p3 = to_px(hi[0], lo[2])
        dr.rectangle((p0, p1, p2, p3), outline=col, width=3)
        dr.text((p0 + 4, p1 + 4), lbl, fill=col)

    PLAN_PNG.parent.mkdir(parents=True, exist_ok=True)
    im.save(PLAN_PNG)
    print(f"Saved blueprint -> {PLAN_PNG}")


def main():
    print("Loading MiSide level9 (Cappie's LIVING ROOM ONLY)...")
    s9 = Scene(str(MISIDE / "level9"))
    B = CappieLivingBuilder()

    # =========================================================================
    # 1. SOUTH-WEST WALL (X=[1.0..6.6], Z=-12.71, facing +Z)
    #    Replaces old Vitrin cabinet!
    #    Cappie LivingTable + PenBucket + Gamepads (holds Book_PL1 & Shotgun3_PL3!)
    #    + Cappie Living Room Picture (LIvingRoomPictures Cap) + PlantTumb1 + Plant5
    # =========================================================================
    # LivingTable (9655): X=[-23.07..-21.31] (center -22.19), Y=[0..0.688], Z=[-3.96..-3.08] (back Z=-3.96 -> rot=0 faces +Z!)
    # Scale 1.95 -> W=3.43, H=1.342 (top Y=14.612), D=1.716 -> X=[1.48..4.91], Z=[-12.69..-10.97]
    B.add_group(s9, "SW_LivingTable", [9655, 8769], rot_deg=0, scale=1.95,
                anchor_src=(-22.19, 0.0, -3.96), anchor_dst=(3.20, Y_FLOOR, -12.69),
                custom_colliders=lambda lo, hi: [
                    ("SW_LivingTable_Col", [lo[0], Y_FLOOR, lo[2]], [hi[0], Y_FLOOR + 1.345, hi[2]])
                ],
                plan_color=(255, 165, 220))
    # 3 small framed pictures (HallRoomPictures 1, rid=9503, mat 'LIvingRoomPictures Cap')
    # Previously floating high on the SW wall — now placed cleanly right ON TOP of SW_LivingTable (top Y=14.612),
    # facing +Z into the room, completely clear of Book_PL1 (2.15,-11.75), Shotgun3_PL3 (3.30,-11.75) & PenBucket (3.54..3.82)!
    # Frame A (bottom-left in level9: Y=[1.491..1.754], X=[-24.858..-24.529], Z=[2.682..2.970])
    B.add_group(s9, "SW_TablePicA", [9503], rot_deg=180, scale=1.55,
                anchor_src=(-24.693, 1.491, 2.826), anchor_dst=(1.90, Y_FLOOR + 1.342, -12.38),
                add_collider=False, plan_color=(255, 220, 120),
                tri_filter=lambda rid, v, t: v[t][:, :, 1].mean(axis=1) < 1.90)
    # Frame B (top-left in level9: Y=[2.164..2.513], X=[-24.974..-24.678], Z=[2.924..3.067])
    B.add_group(s9, "SW_TablePicB", [9503], rot_deg=180, scale=1.55,
                anchor_src=(-24.826, 2.164, 2.995), anchor_dst=(2.85, Y_FLOOR + 1.342, -12.45),
                add_collider=False, plan_color=(255, 220, 120),
                tri_filter=lambda rid, v, t: (v[t][:, :, 1].mean(axis=1) >= 1.90) & (v[t][:, :, 0].mean(axis=1) < -24.30))
    # Frame C (top-right in level9: Y=[2.164..2.513], X=[-23.939..-23.642], Z=[2.924..3.067])
    B.add_group(s9, "SW_TablePicC", [9503], rot_deg=180, scale=1.55,
                anchor_src=(-23.790, 2.164, 2.995), anchor_dst=(4.35, Y_FLOOR + 1.342, -12.22),
                add_collider=False, plan_color=(255, 220, 120),
                tri_filter=lambda rid, v, t: (v[t][:, :, 1].mean(axis=1) >= 1.90) & (v[t][:, :, 0].mean(axis=1) >= -24.30))

    # PlantTumb1 + Plant5 (9560, 8337) between LivingTable (X<=4.91) and South Window (X>=7.40)
    B.add_group(s9, "SW_PlantStand", [9560, 8337], rot_deg=180, scale=1.85,
                anchor_src=(-26.215, 0.0, 1.16), anchor_dst=(5.95, Y_FLOOR, -12.69),
                custom_colliders=lambda lo, hi: [
                    ("SW_PlantStand_Col", [lo[0], Y_FLOOR, lo[2]], [hi[0], Y_FLOOR + 2.55, hi[2]])
                ],
                plan_color=(110, 240, 130))

    # =========================================================================
    # 2. NORTH-WEST WALL (X=[0.9..6.2], Z=-1.82, facing -Z)
    #    Replaces old black wall shelf & LitetBordVR (NO static BigLamp!).
    #    Cappie LivingRoomBigTumb (6 openable drawers!) + Plant2 + SofaTumb1 (1 openable drawer, holds Book_PL5!)
    # =========================================================================
    def add_split_cappie_cabinet(label, rid, extra_rids, rot_deg, scale, anchor_src, anchor_dst, top_y, plan_color):
        mat_name, static_m, _ = get_split_furniture(s9, rid)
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
            B.add_group(s9, label + "_Acc", extra_rids, rot_deg=rot_deg, scale=scale,
                        anchor_src=anchor_src, anchor_dst=anchor_dst, add_collider=False, record_plan=False)
        spec = FURNITURE_DRAWER_SPECS[rid]
        f_ax = 2 if spec["front_dir"][1] == "Z" else 0
        f_sgn = 1.0 if spec["front_dir"][0] == "+" else -1.0
        m_orig = s9.mesh(rid)
        pts_src = m_orig["verts"][m_orig["subs"][0].flatten()]
        slo, shi = pts_src.min(0).copy(), pts_src.max(0).copy()
        def src_box_w(c0, c1):
            corners = np.array([
                [c0[0], c0[1], c0[2]], [c1[0], c0[1], c0[2]], [c0[0], c1[1], c0[2]], [c1[0], c1[1], c0[2]],
                [c0[0], c0[1], c1[2]], [c1[0], c0[1], c1[2]], [c0[0], c1[1], c1[2]], [c1[0], c1[1], c1[2]],
            ], dtype=np.float64)
            pw = xform_pts(corners, asrc, sc, rot_deg, adst)
            return pw.min(0), pw.max(0)
        # Tabletop collider (above drawers) + recessed back body collider so all drawers stay 100% raycastable!
        top_lo = slo.copy()
        top_lo[1] = max(slo[1], shi[1] - 0.04)
        tlo, thi = src_box_w(top_lo, shi)
        thi[1] = top_y
        B.add_box_col(label + "_Top", tlo, thi)
        body_lo, body_hi = slo.copy(), shi.copy()
        body_hi[1] = top_lo[1]
        recess_lim = spec["w_cut"] - f_sgn * 0.06
        if f_sgn > 0:
            body_hi[f_ax] = min(body_hi[f_ax], recess_lim)
        else:
            body_lo[f_ax] = max(body_lo[f_ax], recess_lim)
        blo, bhi = src_box_w(body_lo, body_hi)
        B.add_box_col(label + "_Body", blo, bhi)
        print(f"  {label:28s}: split drawer body lo={lo.round(3)} hi={hi.round(3)}")

    # LivingRoomBigTumb (8519, 3 wide openable drawers!) + Plant2 on top (8734): back Z=3.13 -> faces -Z (rot=0!)
    add_split_cappie_cabinet("NW_LivingBigTumb", 8519, [8734], rot_deg=0, scale=1.85,
                             anchor_src=(-24.24, 0.0, 3.13), anchor_dst=(2.75, Y_FLOOR, -1.84),
                             top_y=Y_FLOOR + 4.00, plan_color=(255, 180, 120))

    # SofaTumb 1 (9497) + Box 1 inside (8787): static 4-legged side table (NO fake drawer per user Image 3!)
    B.add_group(s9, "NW_SofaTumb1", [9497, 8787], rot_deg=0, scale=2.00,
                anchor_src=(-22.07, 0.0, 0.65), anchor_dst=(5.35, Y_FLOOR, -1.84),
                custom_colliders=lambda lo, hi: [
                    ("NW_SofaTumb1_Col", [lo[0], Y_FLOOR, lo[2]], [hi[0], Y_FLOOR + 1.80, hi[2]])
                ],
                plan_color=(160, 220, 255))

    # =========================================================================
    # 3. NORTH-EAST WALL (X=[11.7..18.0], Z=-1.82, facing -Z)
    #    Keep ONLY the upper wall-mounted speaker/books shelf (TV + lower TV stand removed per user request!)
    #    Add clean thin shelf-ledge collider so back-hallway items can sit solidly on top!
    # =========================================================================
    # Upper shelf portion of TVTumb (9669, Y > 1.50) + Loudspeakers (8392) + Books1 (8757) + Folders3 (8388)
    B.add_group(s9, "NE_UpperWallShelf", [9669, 8392, 8757, 8388], rot_deg=90, scale=1.70,
                anchor_src=(-27.01, 0.0, -1.43), anchor_dst=(15.60, Y_FLOOR, -1.84),
                custom_colliders=lambda lo, hi: [
                    ("NE_UpperWallShelf_Ledge", [14.04, 16.32, -2.34], [17.16, 16.41, -1.84])
                ],
                plan_color=(130, 200, 255),
                tri_filter=lambda rid, v, t: (v[t][:, :, 1].min(axis=1) > 1.50) if rid == 9669 else np.ones(len(t), dtype=bool))

    # Cappie Living Room SofaOttoman (8795) tucked next to NE wall
    B.add_group(s9, "NE_SofaOttoman", [8795], rot_deg=90, scale=1.70,
                anchor_src=(-26.69, 0.0, -3.51), anchor_dst=(12.30, Y_FLOOR, -1.90),
                add_collider=True, plan_color=(255, 160, 200))

    # =========================================================================
    # 4. NEWLY SEALED EAST WALL (X=19.58, Z=[-10.1..-4.4], facing -X)
    #    Removed both small tables (lamp table & flower-pot table) per user request!
    #    Keep only wall picture & small floor plant stool beside SE bookcase.
    # =========================================================================
    # Cappie Living Room Picture (HallRoomPictures 6, 8802, mat 'LIvingRoomPictures'):
    B.add_group(s9, "E_LivingPic6", [8802], rot_deg=0, scale=2.20,
                anchor_src=(-19.76, 1.82, 1.48), anchor_dst=(19.55, 17.65, -7.40),
                add_collider=False, plan_color=(255, 220, 120))

    # Cappie Living Room BookChair + RotangBox + Plant 1 (9476, 8492, 8536) South of center
    B.add_group(s9, "E_BookStoolPlant", [9476, 8492, 8536], rot_deg=0, scale=1.80,
                anchor_src=(-25.01, 0.0, 2.52), anchor_dst=(19.56, Y_FLOOR, -9.25),
                add_collider=True, plan_color=(140, 240, 170))

    # =========================================================================
    # 5. SOUTH-EAST CORNER & WALL (X=[13.8..19.55], Z=-12.71)
    #    Cappie's Living Room Corner Bookcase (BookScaff + Books4 + Folders1)
    #    + SofaOttoman + PlantTumb1 + Plant5!
    # =========================================================================
    # BookScaff (8567) + Books4 (8327) + Folders1 (8736): in level9 sits at NW corner X=-26.74, Z=+3.02
    # rot=180 maps (-X, +Z) corner cleanly into (+X, -Z) = our SE corner (19.55, -12.68)!
    B.add_group(s9, "SE_BookScaffCorner", [8567, 8327, 8736], rot_deg=180, scale=1.80,
                anchor_src=(-26.74, 0.0, 3.02), anchor_dst=(19.55, Y_FLOOR, -12.68),
                add_collider=True, plan_color=(255, 190, 130))

    # SofaOttoman (8795) along South wall beside bookcase
    B.add_group(s9, "SE_SofaOttoman", [8795], rot_deg=0, scale=1.75,
                anchor_src=(-26.315, 0.0, -3.94), anchor_dst=(16.55, Y_FLOOR, -12.65),
                add_collider=True, plan_color=(255, 155, 200))

    # PlantTumb1 + Plant5 (9560, 8337) between South Window (X<=11.6) and SE Ottoman
    B.add_group(s9, "SE_PlantStand", [9560, 8337], rot_deg=180, scale=1.80,
                anchor_src=(-26.215, 0.0, 1.16), anchor_dst=(14.65, Y_FLOOR, -12.68),
                custom_colliders=lambda lo, hi: [
                    ("SE_PlantStand_Col", [lo[0], Y_FLOOR, lo[2]], [hi[0], Y_FLOOR + 2.50, hi[2]])
                ],
                plan_color=(110, 240, 130))

    # =========================================================================
    # 6. WEST LOUNGE FLOOR: Cappie's Living Room HallCarpet (glowing DDR pad removed per user request!)
    # =========================================================================
    B.add_group(s9, "W_HallCarpet", [8770], rot_deg=0, scale=1.35,
                anchor_src=(-24.14, 0.0, -1.39), anchor_dst=(3.85, Y_FLOOR + 0.005, -7.25),
                custom_colliders=lambda lo, hi: [
                    ("W_HallCarpet_Col", [lo[0] + 0.15, Y_FLOOR - 0.01, lo[2] + 0.15],
                                         [hi[0] - 0.15, Y_FLOOR + 0.012, hi[2] - 0.15])
                ],
                plan_color=(255, 110, 210))

    verify_no_overlap(B)
    B.write(BUILD / "miside-cappie-dining.bin")
    draw_blueprint(B)


if __name__ == "__main__":
    main()
