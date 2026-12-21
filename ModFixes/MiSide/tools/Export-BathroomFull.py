r"""Export the full cohesive Mila bathroom interior from MiSide level21 into Granny's bathroom
(preserving our already-placed MiSide_BathroomWindow, MiSide_BathroomToilet, and MiSide_BathroomMirrors!).
Writes F:\Granny\ModFixes\MiSide\build\miside-bathroom-decor.bin (MIBDEC01):
  - Multi-submesh static geometry with embedded material names
  - Tight accurate BoxColliders for every solid fixture (2 sinks, shower cabin, wash machine,
    shelves, cabinet, laundry basket)
  - Generates a 2D top-down verification blueprint PNG so we visually confirm ZERO overlap with
    door, window, toilet, mirrors, Nav3, and relocated item spawn points!
"""
import struct
import sys
from pathlib import Path
import numpy as np
from PIL import Image, ImageDraw

sys.path.insert(0, str(Path(__file__).resolve().parent))
from mslib import Scene

BUILD = Path(r"F:\Granny\ModFixes\MiSide\build")
LEVEL21 = r"F:\SteamLibrary\steamapps\common\MiSide\MiSideFull_Data\level21"
PLAN_PNG = Path(r"C:\Users\hauxn\.gemini\antigravity\brain\db992fd1-358f-43f3-b76e-90ef3652c3fd\scratch\verify_bathroom_plan.png")

Y_FLOOR = 20.10
Y_CEIL = 26.82


def avg_dot(verts, nrm, tris):
    a, b, c = verts[tris[:, 0]], verts[tris[:, 1]], verts[tris[:, 2]]
    fn = np.cross(b - a, c - a)
    fn_len = np.linalg.norm(fn, axis=1, keepdims=True)
    valid = fn_len[:, 0] > 1e-10
    fn = fn[valid] / fn_len[valid]
    vn = nrm[tris[valid]].mean(axis=1)
    vn = vn / (np.linalg.norm(vn, axis=1, keepdims=True) + 1e-10)
    return float(np.mean(np.sum(fn * vn, axis=1)))


def rot_y(v, deg):
    """Proper Y rotation in Unity left-handed coords (det = +1):
    deg=0: (x, y, z)
    deg=90: (+z, y, -x)  -> +Z maps to +X, +X maps to -Z
    deg=180: (-x, y, -z) -> +Z maps to -Z, +X maps to -X
    deg=270: (-z, y, +x) -> +Z maps to -X, +X maps to +Z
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


class BathroomBuilder:
    def __init__(self, scene: Scene):
        self.scene = scene
        self.per_mat = {}   # mat_name -> list of (pos, nrm, uv, tris)
        self.mat_order = []
        self.colliders = [] # list of (label, center, size)
        self.footprints = [] # for 2D floorplan verification: (label, lo, hi, color)

    def add_group(self, label, rids, rot_deg, scale, anchor_src, anchor_dst, add_collider=False, col_pad=0.04, plan_color=(120, 200, 255), custom_colliders=None):
        """Place a cohesive group of MiSide renderers (keeping their exact relative positions!) into Granny's bathroom."""
        anchor_src = np.asarray(anchor_src, dtype=np.float64)
        anchor_dst = np.asarray(anchor_dst, dtype=np.float64)
        all_pts = []
        for rid in rids:
            go, r, tree, mats = self.scene.info(rid)
            m = self.scene.mesh(rid)
            v_rel = (m["verts"] - anchor_src) * scale
            pos = rot_y(v_rel, rot_deg) + anchor_dst
            nrm = rot_y(m["nrm"], rot_deg)
            nrm = nrm / np.maximum(np.linalg.norm(nrm, axis=1, keepdims=True), 1e-8)
            all_pts.append(pos)
            for si, tris in enumerate(m["subs"]):
                if len(tris) == 0:
                    continue
                t = tris.copy()
                dot = avg_dot(pos, nrm, t)
                if dot < 0:
                    t = t[:, [0, 2, 1]]
                mname = mats[si] if si < len(mats) else mats[0]
                if mname not in self.per_mat:
                    self.per_mat[mname] = []
                    self.mat_order.append(mname)
                self.per_mat[mname].append((pos.astype("<f4"), nrm.astype("<f4"), m["uv"].astype("<f4"), t.astype("<i4")))
        pts = np.concatenate(all_pts, axis=0)
        lo, hi = pts.min(0), pts.max(0)
        print(f"  {label:28s}: lo=({lo[0]:6.2f},{lo[1]:5.2f},{lo[2]:6.2f}) hi=({hi[0]:6.2f},{hi[1]:5.2f},{hi[2]:6.2f}) sz=({hi[0]-lo[0]:.2f},{hi[1]-lo[1]:.2f},{hi[2]-lo[2]:.2f})")
        self.footprints.append((label, lo, hi, plan_color))
        if custom_colliders is not None:
            for clbl, clo, chi in custom_colliders(lo, hi):
                self.colliders.append((clbl, 0.5 * (clo + chi), chi - clo))
        elif add_collider:
            clo = lo + np.array([col_pad, 0.0, col_pad])
            chi = hi - np.array([col_pad, 0.0, col_pad])
            self.colliders.append((label, 0.5 * (clo + chi), np.maximum(chi - clo, 0.12)))
        return lo, hi

    def add_raw_mesh(self, m, tris, mname, rot_deg, scale, anchor_src, anchor_dst):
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


def _quad(p0, p1, p2, p3, normal, uv_pt):
    v = np.array([p0, p1, p2, p3], dtype=np.float64)
    nv = np.asarray(normal, dtype=np.float64)
    nv = nv / max(np.linalg.norm(nv), 1e-8)
    n = np.tile(nv, (4, 1))
    uv = np.tile(np.asarray(uv_pt, dtype=np.float64), (4, 1))
    t = np.array([[0, 1, 2], [0, 2, 3]], dtype=np.int64)
    if avg_dot(v, n, t) < 0:
        t = t[:, [0, 2, 1]]
    return v, n, uv, t


def _merge_mesh(parts):
    vs, ns, uvs, ts = [], [], [], []
    off = 0
    for v, n, uv, t in parts:
        vs.append(v); ns.append(n); uvs.append(uv); ts.append(t + off)
        off += len(v)
    return {"verts": np.concatenate(vs, 0), "nrm": np.concatenate(ns, 0), "uv": np.concatenate(uvs, 0), "subs": [np.concatenate(ts, 0)]}


def _recess_cavity(x0, y0, z_back, x1, y1, z_front, uv_pt):
    return [
        _quad([x0, y0, z_back], [x0, y0, z_front], [x0, y1, z_front], [x0, y1, z_back], [1, 0, 0], uv_pt),
        _quad([x1, y0, z_front], [x1, y0, z_back], [x1, y1, z_back], [x1, y1, z_front], [-1, 0, 0], uv_pt),
        _quad([x0, y0, z_front], [x1, y0, z_front], [x1, y0, z_back], [x0, y0, z_back], [0, 1, 0], uv_pt),
        _quad([x0, y1, z_back], [x1, y1, z_back], [x1, y1, z_front], [x0, y1, z_front], [0, -1, 0], uv_pt),
        _quad([x0, y0, z_back], [x1, y0, z_back], [x1, y1, z_back], [x0, y1, z_back], [0, 0, 1], uv_pt),
    ]


def build_south_cabinet_and_doors(B: BathroomBuilder, scene: Scene):
    """Split SouthCabinet_Scarf (rid=8249) + Top Door (rid=7471) into:
      - Hollow cabinet body with 2 clean white open shelves (Top Y=23.41, Bottom Y=22.42) & hollow BoxColliders
      - miside-bath-cabinet-doors.bin (MIBCDR01): 2 hinged cabinet doors (hinge on LEFT +X edge, swing -95 deg outward!)
    """
    S = 2.45
    asrc = np.array([-11.77, 0.0, -1.50], dtype=np.float64)
    adst = np.array([16.55, Y_FLOOR, -1.58], dtype=np.float64)
    WHITE_UV = (0.476, 0.743)  # BathroomScaff clean white wood panel UV

    m_body = scene.mesh(8249)
    v, n, uv, t = m_body["verts"], m_body["nrm"], m_body["uv"], m_body["subs"][0]
    tv = v[t]
    cen = tv.mean(1)
    vmin = tv.min(1)
    vmax = tv.max(1)

    # Drop bottom door protruding triangles + front wall panels blocking the 2 cabinet compartments (Y in [0.94..1.73])!
    in_x = (vmin[:, 0] >= -12.155) & (vmax[:, 0] <= -11.380)
    is_bot_door_protruding = (cen[:, 2] > -0.9835) & in_x & (vmin[:, 1] >= 0.935) & (vmax[:, 1] <= 1.350)
    is_opening_blocker = (cen[:, 2] >= -0.986) & (cen[:, 2] <= -0.982) & in_x & (
        ((vmin[:, 1] >= 0.935) & (vmax[:, 1] <= 1.356)) |
        ((vmin[:, 1] >= 1.350) & (vmax[:, 1] <= 1.735))
    )
    keep_t = t[~(is_bot_door_protruding | is_opening_blocker)]
    used = np.unique(keep_t.flatten())
    remap = np.full(len(v), -1, dtype=np.int64)
    remap[used] = np.arange(len(used), dtype=np.int64)
    parts = [(v[used].copy(), n[used].copy(), uv[used].copy(), remap[keep_t].astype(np.int64))]
    # Synthesize clean hollow white interior compartments for Top & Bottom doors!
    parts.extend(_recess_cavity(-12.144, 1.354, -1.460, -11.390, 1.728, -0.984, WHITE_UV))
    parts.extend(_recess_cavity(-12.144, 0.947, -1.460, -11.390, 1.321, -0.984, WHITE_UV))
    # Middle horizontal divider front strip facing +Z (Y=1.321..1.354)
    parts.append(_quad([-12.144, 1.321, -0.984], [-11.390, 1.321, -0.984], [-11.390, 1.354, -0.984], [-12.144, 1.354, -0.984], [0, 0, 1], WHITE_UV))
    hollow_body = _merge_mesh(parts)

    blo, bhi = B.add_raw_mesh(hollow_body, hollow_body["subs"][0], "BathroomScaff", 0, S, asrc, adst)
    # Add cabinet decor props (top plant, bath duck, lower basket)
    B.add_group("SouthCabinet_Decor", [8096, 8087, 8082], rot_deg=0, scale=S,
                anchor_src=asrc, anchor_dst=adst, add_collider=False, plan_color=(230, 150, 255))
    B.footprints.append(("SouthCabinet_Scarf", blo, bhi, (230, 150, 255)))

    # Hollow BoxColliders leaving both Top & Bottom compartment fronts 100% open for doors + picking up items inside!
    def to_w(pt):
        return (np.asarray(pt, dtype=np.float64) - asrc) * S + adst
    hollow_cols = [
        ("SouthCab_Base",     to_w([-12.21, 0.000, -1.50]), to_w([-11.32, 0.947, -0.98])),
        ("SouthCab_Back",     to_w([-12.21, 0.940, -1.50]), to_w([-11.32, 1.790, -1.45])),
        ("SouthCab_Left",     to_w([-11.39, 0.940, -1.50]), to_w([-11.32, 1.790, -0.98])),
        ("SouthCab_Right",    to_w([-12.21, 0.940, -1.50]), to_w([-12.14, 1.790, -0.98])),
        ("SouthCab_MidShelf", to_w([-12.15, 1.320, -1.46]), to_w([-11.38, 1.355, -0.985])),
        ("SouthCab_Top",      to_w([-12.21, 1.728, -1.50]), to_w([-11.32, 1.790, -0.98])),
    ]
    for clbl, clo, chi in hollow_cols:
        B.colliders.append((clbl, 0.5 * (clo + chi), np.maximum(chi - clo, 0.05)))

    # Build the 2 hinged cabinet doors (TopDoor from rid=7471, BotDoor = rid=7471 shifted dy=-0.4069)
    m_door = scene.mesh(7471)
    dv, dn, duv, dt = m_door["verts"], m_door["nrm"], m_door["uv"], m_door["subs"][0]
    used_d = np.unique(dt.flatten())
    remap_d = np.full(len(dv), -1, dtype=np.int64)
    remap_d[used_d] = np.arange(len(used_d), dtype=np.int64)
    base_parts = [
        (dv[used_d].copy(), dn[used_d].copy(), duv[used_d].copy(), remap_d[dt].astype(np.int64)),
        # Solid white back face + 4 rim edges of door so opened door is 100% solid from every angle!
        _quad([-11.3901, 1.3543, -0.984], [-12.1439, 1.3543, -0.984], [-12.1439, 1.7278, -0.984], [-11.3901, 1.7278, -0.984], [0, 0, -1], WHITE_UV),
        _quad([-12.1439, 1.3543, -0.984], [-12.1439, 1.3543, -0.961], [-12.1439, 1.7278, -0.961], [-12.1439, 1.7278, -0.984], [-1, 0, 0], WHITE_UV),
        _quad([-11.3901, 1.3543, -0.961], [-11.3901, 1.3543, -0.984], [-11.3901, 1.7278, -0.984], [-11.3901, 1.7278, -0.961], [1, 0, 0], WHITE_UV),
        _quad([-12.1439, 1.7278, -0.984], [-12.1439, 1.7278, -0.961], [-11.3901, 1.7278, -0.961], [-11.3901, 1.7278, -0.984], [0, 1, 0], WHITE_UV),
        _quad([-12.1439, 1.3543, -0.961], [-12.1439, 1.3543, -0.984], [-11.3901, 1.3543, -0.984], [-11.3901, 1.3543, -0.961], [0, -1, 0], WHITE_UV),
    ]
    top_door_m = _merge_mesh(base_parts)

    door_records = []
    for name, dy in (("TopDoor", 0.0), ("BotDoor", -0.4069)):
        vw = (top_door_m["verts"] + np.array([0.0, dy, 0.0]) - asrc) * S + adst
        nw = top_door_m["nrm"].copy()
        uvw = top_door_m["uv"].copy()
        tw = top_door_m["subs"][0].copy()
        if avg_dot(vw, nw, tw) < 0:
            tw = tw[:, [0, 2, 1]]
        # Hinge on LEFT (+X) front outer edge so door swings +95 deg outward (+Z) into bathroom with ZERO gap!
        hinge = to_w([-11.3901, 1.3543 + dy, -0.961])
        v_loc = vw - hinge
        llo, lhi = v_loc.min(0), v_loc.max(0)
        cc = 0.5 * (llo + lhi)
        cs = np.maximum(lhi - llo, 0.14)
        print(f"  BathCabinet {name:8s}: verts={len(v_loc)} tris={len(tw)} hinge={hinge.round(3)} localSz={cs.round(3)}")
        door_records.append((name, hinge, 95.0, cc, cs, v_loc, nw, uvw, tw))

    out_doors = BUILD / "miside-bath-cabinet-doors.bin"
    with out_doors.open("wb") as f:
        f.write(b"MIBCDR01")
        f.write(struct.pack("<i", len(door_records)))
        for name, hinge, open_deg, cc, cs, v_loc, nw, uvw, tw in door_records:
            nb = name.encode("utf-8")
            f.write(struct.pack("<i", len(nb)))
            f.write(nb)
            f.write(struct.pack("<10f", *hinge, open_deg, *cc, *cs))
            f.write(struct.pack("<ii", len(v_loc), 1))
            f.write(v_loc.astype("<f4").tobytes())
            f.write(nw.astype("<f4").tobytes())
            f.write(uvw.astype("<f4").tobytes())
            idx = tw.flatten().astype("<i4")
            f.write(struct.pack("<i", len(idx)))
            f.write(idx.tobytes())
    print(f"  => Wrote {out_doors.name} ({len(door_records)} hinged doors, {out_doors.stat().st_size} bytes)")


def draw_plan(builder: BathroomBuilder):
    # Top-down map: X in [6.0..20.0] -> px X; Z in [-2.0..14.2] -> px Y (north Z=13.8 at top!)
    W, H = 760, 840
    im = Image.new("RGB", (W, H), (28, 22, 36))
    dr = ImageDraw.Draw(im)

    def to_px(x, z):
        px = int((x - 5.8) / 14.4 * W)
        py = int((14.4 - z) / 16.6 * H)
        return px, py

    # Bathroom room walls
    x0, y0 = to_px(6.35, 13.80)
    x1, y1 = to_px(19.60, -1.65)
    dr.rectangle((x0, y0, x1, y1), fill=(46, 36, 56), outline=(255, 255, 255), width=3)

    # Existing preserved fixtures
    fixed = [
        ("DOOR (CLEAR)", (6.30, -1.37), (8.20, 2.00), (220, 90, 90)),
        ("WINDOW (KEEP)", (19.25, 3.80), (19.70, 7.80), (255, 220, 100)),
        ("TOILET (KEEP)", (8.95, 11.35), (10.21, 13.78), (110, 220, 140)),
        ("MIRRORS (KEEP)", (6.38, 4.02), (6.72, 8.33), (120, 240, 240)),
        ("Nav3 (OPEN)", (13.10, 6.90), (13.85, 7.65), (255, 255, 120)),
        ("Galler Drop", (13.95, 3.90), (14.95, 4.90), (190, 190, 220)),
        ("ITEM: Carkey", (9.33, 13.13), (9.83, 13.63), (255, 100, 255)),
        ("ITEM: TB4", (14.58, 12.58), (15.18, 13.18), (255, 140, 60)),
    ]
    for lbl, (lx, lz), (hx, hz), col in fixed:
        a, b = to_px(lx, hz)
        c, d = to_px(hx, lz)
        dr.rectangle((a, b, c, d), fill=col, outline=(255, 255, 255), width=2)
        dr.text((a + 4, b + 4), lbl, fill=(10, 10, 15))

    for lbl, lo, hi, col in builder.footprints:
        a, b = to_px(lo[0], hi[2])
        c, d = to_px(hi[0], lo[2])
        dr.rectangle((a, b, c, d), outline=col, width=3)
        dr.text((a + 4, b + 4), lbl, fill=col)

    im.save(PLAN_PNG)
    print(f"Saved bathroom top-down blueprint -> {PLAN_PNG}")


def main():
    scene = Scene(LEVEL21)
    B = BathroomBuilder(scene)

    # ---- 1. TWO MILA BATHROOM SINKS + ACCESSORIES directly under our 2 preserved Mila Mirrors (West wall x=6.38, facing +X) ----
    # Source Bathroom Sink (rid=8063): X=[-13.26..-12.24] (mid=-12.75, w=1.016), Y=[0..1.355], Z=[-1.515..-0.902] (back at -1.515, faces +Z)
    # rot_y=90 maps +Z -> +X, +X -> -Z! Scale S=2.35 -> width=2.39 each, counter top ~22.62, faucet ~23.28 (just under mirrors at 23.30!)
    sink_rids = [8063, 8086, 8081, 8005, 8004, 8085]  # Sink + cup + toothbrushes + soap dispenser + twisted towel underneath
    for idx, zc in enumerate((4.84, 7.51), start=1):
        # Put soap+toothbrushes on sink 1, cup+towel on sink 2 so the pair looks natural & varied
        rids = [8063, 8086, 8081, 8005, 8004, 8085] if idx == 1 else [8063, 8086, 8085]
        B.add_group(
            f"BathroomSink_{idx}", rids, rot_deg=90, scale=2.35,
            anchor_src=(-12.75, 0.0, -1.515), anchor_dst=(6.38, Y_FLOOR, zc),
            plan_color=(100, 210, 255),
            custom_colliders=lambda lo, hi, i=idx: [
                # Tight sink cabinet + basin box (y from floor up to counter top y=22.72 so dropped/placed items sit flush!)
                (f"Sink_{i}_Body", np.array([lo[0], Y_FLOOR, lo[2] + 0.04]), np.array([hi[0] - 0.02, Y_FLOOR + 2.65, hi[2] - 0.04]))
            ]
        )
    # Wall Lamp 3 cleanly centered above the two mirrors (x=6.38, z=6.18, y=25.65)
    B.add_group(
        "MirrorWallLamp", [7446], rot_deg=90, scale=2.30,
        anchor_src=(-12.74, 2.454, -1.50), anchor_dst=(6.38, 25.55, 6.18),
        add_collider=False, plan_color=(255, 240, 140)
    )

    # ---- 2. WEST WALL NORTH SIDE (between Sink 2 and Toilet: Towel rack, small floor caddy, Toilet paper, high shelf + ivy) ----
    # Source West wall at X=-14.90 faces +X -> rot_deg=0!
    B.add_group(
        "TowelTubes_And_Caddy", [7987, 8011], rot_deg=0, scale=2.45,
        anchor_src=(-14.90, 0.0, 0.80), anchor_dst=(6.38, Y_FLOOR, 10.05),
        plan_color=(160, 220, 180),
        custom_colliders=lambda lo, hi: [
            ("FloorCaddy", np.array([lo[0], Y_FLOOR, lo[2]]), np.array([hi[0], Y_FLOOR + 1.25, hi[2]]))
        ]
    )
    B.add_group(
        "ToiletPaper_And_TopShelf", [8259, 7990, 8092], rot_deg=0, scale=2.40,
        anchor_src=(-14.90, 0.0, 1.80), anchor_dst=(6.38, Y_FLOOR, 12.40),
        add_collider=False, plan_color=(140, 255, 160)
    )

    # ---- 3. TOILET ACCESSORIES around preserved MiSide_BathroomToilet (X=8.95..10.21, Z=11.35..13.78) ----
    # ToiletBrush (rid=8179) right beside left side of toilet + ToiletCarpet (rid=7908) in front + WashPlasticBasket 3 (rid=8090) on right
    B.add_group(
        "ToiletBrush", [8179], rot_deg=0, scale=2.55,
        anchor_src=(-14.665, 0.0, 2.29), anchor_dst=(8.35, Y_FLOOR, 13.35),
        add_collider=False, plan_color=(200, 255, 200)
    )
    B.add_group(
        "ToiletCarpet", [7908], rot_deg=0, scale=2.45,
        anchor_src=(-14.215, 0.0, 1.67), anchor_dst=(9.58, Y_FLOOR + 0.004, 11.40),
        plan_color=(255, 170, 220),
        custom_colliders=lambda lo, hi: [
            # Walkable thin carpet collider (0.042u < Player stepOffset 0.09u) so dropped thin items rest ON TOP!
            ("ToiletCarpet_Surface", np.array([lo[0], Y_FLOOR, lo[2]]), np.array([hi[0], max(hi[1] + 0.008, Y_FLOOR + 0.042), hi[2]]))
        ]
    )
    B.add_group(
        "ToiletSideBasket", [8090], rot_deg=0, scale=2.45,
        anchor_src=(-13.77, 0.0, 2.42), anchor_dst=(10.82, Y_FLOOR, 13.72),
        add_collider=True, plan_color=(180, 180, 255)
    )

    # ---- 4. NORTH WALL MID (where old Granny Bathtub was): Shelves 2 + Picture + Washing Machine! ----
    # Source BathroomShelves 2 (rid=7914) + SoapsBox 2 (7492) + TowelTwisted 2 (8094) + Box 1 (8084) + BathroomPicture (8083) + ShelvesPlant 2 (8097)
    # All sit against North wall Z=2.44..2.71 facing -Z -> rot_deg=0!
    B.add_group(
        "NorthShelves2_And_Decor", [7914, 7492, 8094, 8084], rot_deg=0, scale=2.55,
        anchor_src=(-13.225, 0.01, 2.44), anchor_dst=(12.30, Y_FLOOR, 13.76),
        plan_color=(255, 190, 120),
        custom_colliders=lambda lo, hi: [
            # Exact box collider stopping flush at 3rd tier surface Y=22.260 so bathroom items sit cleanly on tier 3!
            ("NorthShelves2_Tier3", np.array([lo[0] + 0.04, Y_FLOOR, lo[2] + 0.04]), np.array([hi[0] - 0.04, 22.260, hi[2] - 0.02]))
        ]
    )
    B.add_group(
        "BathroomPicture", [8083], rot_deg=0, scale=2.55,
        anchor_src=(-13.11, 1.99, 2.71), anchor_dst=(12.30, 24.30, 13.77),
        add_collider=False, plan_color=(255, 230, 160)
    )
    # Source WashMachine (rid=8042): X=[-12.03..-11.34] (back at -11.34, faces -X!), Y=[-0.02..1.19], Z=[1.39..2.28] (width 0.89)
    # Rotate rot_deg=270: -X (front) -> -Z (into bathroom!), +Z -> +X! Flush against North wall Z=13.76!
    B.add_group(
        "WashMachine", [8042], rot_deg=270, scale=2.45,
        anchor_src=(-11.34, -0.02, 1.835), anchor_dst=(14.55, Y_FLOOR, 13.76),
        plan_color=(130, 190, 255),
        custom_colliders=lambda lo, hi: [
            # Exact box collider up to flat top surface (Y ~ 23.06) so TB4 painting piece rests flush & pickable!
            ("WashMachine_Body", np.array([lo[0] + 0.03, Y_FLOOR, lo[2] + 0.03]), np.array([hi[0] - 0.03, hi[1], hi[2] - 0.02]))
        ]
    )
    # Cute small potted plant on top-left corner of WashMachine (leaving center & right top wide open for TB4!)
    B.add_group(
        "WashMachinePlant", [8097], rot_deg=0, scale=2.10,
        anchor_src=(-14.025, 1.42, 2.58), anchor_dst=(13.85, 23.05, 13.30),
        add_collider=False, plan_color=(100, 240, 120)
    )

    # ---- 5. NORTH-EAST CORNER: Mila's iconic glass-walled Shower Cabin (replaces old Granny Bathtub!) ----
    # Source Shower (rid=8242): SW corner X=[-14.87..-13.39], Y=[0..2.53], Z=[-1.47..+0.01] (back walls at -X and -Z, open glass faces +X & +Z)
    # rot_deg=180 maps back walls to +X and +Z -> sits FLUSH in Granny's NE corner (X=19.58, Z=13.78), glass facing -X & -Z!
    # Scale S=2.50 -> 3.70 x 6.32 x 3.70 (X=15.88..19.58, Z=10.08..13.78, Y=20.10..26.42 -> clears East window at Z=7.80 by 2.28u!)
    B.add_group(
        "MilaShowerCabin", [8242], rot_deg=180, scale=2.50,
        anchor_src=(-14.87, 0.0, -1.47), anchor_dst=(19.58, Y_FLOOR, 13.78),
        plan_color=(110, 245, 255),
        custom_colliders=lambda lo, hi: [
            # Solid cabin enclosure collider so neither player nor Citlali clips through the shower glass
            ("Shower_Cabin", np.array([lo[0] + 0.06, Y_FLOOR, lo[2] + 0.06]), np.array([hi[0], hi[1], hi[2]]))
        ]
    )

    # ---- 6. SOUTH-EAST CORNER (where old bathroom hiding closet was removed, Z=-1.60..+2.90, clear of window Z=3.80..7.80!) ----
    # Tall BathroomShelves (rid=8103) + SoapsBox 3 (7486) + SoapsBox 4 (8007) + TowelTwisted 3 (8088) + WashPlasticBasket 2 (8099) + ShelvesPlant 1 (8091)
    # Source sits against East wall X=-11.31 facing -X -> rot_deg=0!
    B.add_group(
        "EastTallShelves", [8103, 7486, 8007, 8088, 8099], rot_deg=0, scale=2.45,
        anchor_src=(-11.31, -0.02, 1.805), anchor_dst=(19.58, Y_FLOOR, 1.45),
        add_collider=True, plan_color=(255, 160, 140)
    )
    # Interactive South Bathroom Cabinet (Image 1) with 2 hinged doors (E to open/close) + hollow shelves!
    build_south_cabinet_and_doors(B, scene)
    # Laundry WashBasket (rid=8051) + WashPlasticBasket Cloth (8098) right beside the cabinet INSIDE South wall (Z=-1.56..-0.29!)
    # Source sits against East wall X=-11.32 facing -X -> rot_deg=90 maps -X -> +Z (into bathroom)!
    B.add_group(
        "LaundryBasket", [8051, 8098], rot_deg=90, scale=2.40,
        anchor_src=(-11.32, 0.0, -0.665), anchor_dst=(14.15, Y_FLOOR, -1.56),
        add_collider=True, plan_color=(200, 170, 255)
    )

    # ---- 7. CENTER FLOOR COZY RUG & CEILING LAMPS ----
    # BathroomCarpet (rid=8100): flat on floor centered in the middle of the bathroom (X=11.9, Z=5.8)
    # Thin walkable BoxCollider (height ~0.042u < Player stepOffset 0.09u) so player glides over it AND dropped thin items rest ON TOP!
    B.add_group(
        "CenterBathroomCarpet", [8100], rot_deg=0, scale=2.45,
        anchor_src=(-12.67, 0.0, 0.40), anchor_dst=(11.90, Y_FLOOR + 0.004, 5.80),
        plan_color=(255, 130, 200),
        custom_colliders=lambda lo, hi: [
            ("CenterCarpet_Surface", np.array([lo[0], Y_FLOOR, lo[2]]), np.array([hi[0], max(hi[1] + 0.008, Y_FLOOR + 0.042), hi[2]]))
        ]
    )
    # 2 Ceiling Lamps (rid=7414, 8069) mounted flush on ceiling Y=26.82
    B.add_group(
        "CeilingLamps", [7414, 8069], rot_deg=0, scale=2.40,
        anchor_src=(-13.105, 3.00, 0.50), anchor_dst=(12.80, Y_CEIL, 6.20),
        add_collider=False, plan_color=(255, 255, 160)
    )

    # Merge all submeshes grouped by material name
    all_v, all_n, all_uv = [], [], []
    sub_indices = []
    v_offset = 0
    for mname in B.mat_order:
        s_tris = []
        for pos, nrm, uv, t in B.per_mat[mname]:
            all_v.append(pos)
            all_n.append(nrm)
            all_uv.append(uv)
            s_tris.append(t + v_offset)
            v_offset += len(pos)
        sub_indices.append(np.concatenate(s_tris, axis=0).flatten().astype("<i4"))

    out_v = np.concatenate(all_v, axis=0).astype("<f4")
    out_n = np.concatenate(all_n, axis=0).astype("<f4")
    out_uv = np.concatenate(all_uv, axis=0).astype("<f4")

    out_path = BUILD / "miside-bathroom-decor.bin"
    with out_path.open("wb") as f:
        f.write(b"MIBDEC01")
        # Material name table (count == submesh count)
        f.write(struct.pack("<i", len(B.mat_order)))
        for mname in B.mat_order:
            nb = mname.encode("utf-8")
            f.write(struct.pack("<i", len(nb)))
            f.write(nb)
        # Standard ReadBinMesh layout (vertCount, subCount, v, n, uv, sub indices...)
        f.write(struct.pack("<ii", len(out_v), len(sub_indices)))
        f.write(out_v.tobytes())
        f.write(out_n.tobytes())
        f.write(out_uv.tobytes())
        for si in sub_indices:
            f.write(struct.pack("<i", len(si)))
            f.write(si.tobytes())
        # Tight BoxColliders
        f.write(struct.pack("<i", len(B.colliders)))
        for lbl, c, sz in B.colliders:
            f.write(struct.pack("<6f", float(c[0]), float(c[1]), float(c[2]),
                                       float(sz[0]), float(sz[1]), float(sz[2])))

    print(f"\nWrote {out_path.name}: verts={len(out_v)}, mats={len(B.mat_order)} {B.mat_order}, colliders={len(B.colliders)}")
    draw_plan(B)


if __name__ == "__main__":
    main()
