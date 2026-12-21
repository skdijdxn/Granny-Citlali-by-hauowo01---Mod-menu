r"""Export Mila's full Kitchen from MiSide level21 into Granny's Kitchen (Floor 1 NE).
Outputs:
  - F:\Granny\ModFixes\MiSide\build\miside-kitchen-decor.bin (magic MIKDEC01) — static furniture w/ hollow cabinets & solid hitboxes
  - F:\Granny\ModFixes\MiSide\build\miside-kitchen-doors.bin (magic MIKDR001) — 15 interactive hinged cabinet/fridge/oven doors
  - F:\Granny\ModFixes\MiSide\build\miside-kitchen-books.bin (magic MIKBOK01) — 7 knockable books on West Kitchen Tumb
  - F:\Granny\ModFixes\MiSide\build\miside-kitchen-knife.bin (magic MIKKNF01) — removable kitchen knife + cutting board/knife block bounds
  - Verification top-down blueprint PNG
"""
import math
import struct
import sys
from collections import deque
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
S = 2.08  # Uniform MiSide->Granny kitchen scale (counter top Y=15.22, upper cabinets Y<=19.0)
WOOD_UV = (0.9377, 0.3564)   # Warm wood interior sample on KitchenFurniture texture
OVEN_UV = (0.12, 0.12)       # Dark interior sample on Stove texture


def rot_y(pts: np.ndarray, deg: float) -> np.ndarray:
    r = math.radians(deg)
    c, s = math.cos(r), math.sin(r)
    out = pts.copy()
    out[:, 0] = pts[:, 0] * c + pts[:, 2] * s
    out[:, 2] = -pts[:, 0] * s + pts[:, 2] * c
    return out


def avg_dot(verts: np.ndarray, nrm: np.ndarray, tris: np.ndarray) -> float:
    a, b, c = verts[tris[:, 0]], verts[tris[:, 1]], verts[tris[:, 2]]
    fn = np.cross(b - a, c - a)
    fl = np.linalg.norm(fn, axis=1, keepdims=True)
    ok = fl[:, 0] > 1e-10
    if not np.any(ok):
        return 1.0
    fn = fn[ok] / fl[ok]
    vn = nrm[tris[ok]].mean(axis=1)
    vn = vn / (np.linalg.norm(vn, axis=1, keepdims=True) + 1e-10)
    return float(np.mean(np.sum(fn * vn, axis=1)))


def _quad(p0, p1, p2, p3, nrm_vec, uv_val):
    v = np.array([p0, p1, p2, p3], dtype=np.float64)
    n = np.tile(np.asarray(nrm_vec, dtype=np.float64), (4, 1))
    uv = np.tile(np.asarray(uv_val, dtype=np.float64), (4, 1))
    t = np.array([[0, 1, 2], [0, 2, 3]], dtype=np.int64)
    if avg_dot(v, n, t) < 0:
        t = t[:, [0, 2, 1]]
    return v, n, uv, t


def _box_mesh(x0, y0, z0, x1, y1, z1, uv_val):
    """6-face solid closed box mesh (outward normals) for thick dividers, aprons & side panels."""
    return [
        _quad([x0, y0, z1], [x1, y0, z1], [x1, y1, z1], [x0, y1, z1], [0, 0, 1], uv_val),   # +Z
        _quad([x1, y0, z0], [x0, y0, z0], [x0, y1, z0], [x1, y1, z0], [0, 0, -1], uv_val),  # -Z
        _quad([x0, y0, z0], [x0, y0, z1], [x0, y1, z1], [x0, y1, z0], [-1, 0, 0], uv_val),  # -X
        _quad([x1, y0, z1], [x1, y0, z0], [x1, y1, z0], [x1, y1, z1], [1, 0, 0], uv_val),   # +X
        _quad([x0, y1, z0], [x0, y1, z1], [x1, y1, z1], [x1, y1, z0], [0, 1, 0], uv_val),   # +Y
        _quad([x0, y0, z1], [x0, y0, z0], [x1, y0, z0], [x1, y0, z1], [0, -1, 0], uv_val),  # -Y
    ]


def _recess_cavity(x0, y0, z0, x1, y1, z1, uv_val, open_side="+Z", shelf_ys=()):
    """Create inward-facing walls of a hollow rectangular cabinet cavity + optional solid shelves."""
    parts = []
    # Bottom floor (normal +Y)
    parts.append(_quad([x0, y0, z0], [x1, y0, z0], [x1, y0, z1], [x0, y0, z1], [0, 1, 0], uv_val))
    # Top ceiling (normal -Y)
    parts.append(_quad([x0, y1, z1], [x1, y1, z1], [x1, y1, z0], [x0, y1, z0], [0, -1, 0], uv_val))
    # Left wall x0 (normal +X)
    parts.append(_quad([x0, y0, z0], [x0, y0, z1], [x0, y1, z1], [x0, y1, z0], [1, 0, 0], uv_val))
    # Right wall x1 (normal -X)
    parts.append(_quad([x1, y0, z1], [x1, y0, z0], [x1, y1, z0], [x1, y1, z1], [-1, 0, 0], uv_val))
    if open_side == "+Z":
        parts.append(_quad([x0, y0, z0], [x0, y1, z0], [x1, y1, z0], [x1, y0, z0], [0, 0, 1], uv_val))
    elif open_side == "-Z":
        parts.append(_quad([x1, y0, z1], [x1, y1, z1], [x0, y1, z1], [x0, y0, z1], [0, 0, -1], uv_val))
    for sy in shelf_ys:
        st = 0.024
        parts.append(_quad([x0, sy, z0], [x1, sy, z0], [x1, sy, z1], [x0, sy, z1], [0, 1, 0], uv_val))
        parts.append(_quad([x0, sy - st, z1], [x1, sy - st, z1], [x1, sy - st, z0], [x0, sy - st, z0], [0, -1, 0], uv_val))
        if open_side == "+Z":
            parts.append(_quad([x0, sy - st, z1], [x1, sy - st, z1], [x1, sy, z1], [x0, sy, z1], [0, 0, 1], uv_val))
    return parts


def connected_components(verts: np.ndarray, tris: np.ndarray, decimals: int = 4):
    q = np.round(verts, decimals)
    _, inv = np.unique(q, axis=0, return_inverse=True)
    tri_u = inv[tris]
    adj = {}
    for ti, (a, b, c) in enumerate(tri_u):
        for u in (a, b, c):
            adj.setdefault(int(u), []).append(ti)
    vis = np.zeros(len(tris), dtype=bool)
    comps = []
    for i in range(len(tris)):
        if vis[i]:
            continue
        comp = []
        dq = deque([i])
        vis[i] = True
        while dq:
            cur = dq.popleft()
            comp.append(cur)
            for u in tri_u[cur]:
                for nb in adj[int(u)]:
                    if not vis[nb]:
                        vis[nb] = True
                        dq.append(nb)
        comps.append(np.array(comp, dtype=np.int64))
    return comps


def xform_pts(pts, asrc, sc, rot_deg, adst):
    return rot_y((pts - asrc) * sc, rot_deg) + adst


def xform_nrm(nrm, sc, rot_deg):
    n = rot_y(nrm / np.maximum(sc, 1e-6), rot_deg)
    return n / np.maximum(np.linalg.norm(n, axis=1, keepdims=True), 1e-8)


class KitchenBuilder:
    def __init__(self):
        self.per_mat: dict[str, list] = {}
        self.mat_order: list[str] = []
        self.colliders: list[tuple[str, np.ndarray, np.ndarray]] = []
        self.footprints: list[tuple[str, np.ndarray, np.ndarray, tuple]] = []

    def add_chunk(self, mname: str, pos: np.ndarray, nrm: np.ndarray, uv: np.ndarray, t: np.ndarray):
        if len(t) == 0:
            return
        if avg_dot(pos, nrm, t) < 0:
            t = t[:, [0, 2, 1]]
        if mname not in self.per_mat:
            self.per_mat[mname] = []
            self.mat_order.append(mname)
        self.per_mat[mname].append((pos.astype("<f4"), nrm.astype("<f4"), uv.astype("<f4"), t.astype("<i4")))

    def add_raw_parts(self, mname: str, parts: list, rot_deg: float, scale, anchor_src, anchor_dst):
        asrc = np.asarray(anchor_src, dtype=np.float64)
        adst = np.asarray(anchor_dst, dtype=np.float64)
        sc = np.asarray(scale if isinstance(scale, (tuple, list, np.ndarray)) else [scale, scale, scale], dtype=np.float64)
        for v, n, uv, t in parts:
            pos = xform_pts(v, asrc, sc, rot_deg, adst)
            nrm = xform_nrm(n, sc, rot_deg)
            self.add_chunk(mname, pos, nrm, uv, t.copy())

    def add_box_col(self, label: str, p0, p1):
        """ALWAYS normalize lo=min(p0,p1), hi=max(p0,p1) so rotated coords never produce negative sizes!"""
        a = np.asarray(p0, dtype=np.float64)
        b = np.asarray(p1, dtype=np.float64)
        lo = np.minimum(a, b)
        hi = np.maximum(a, b)
        self.colliders.append((label, 0.5 * (lo + hi), np.maximum(hi - lo, 0.04)))

    def add_group(self, scene: Scene, label: str, rids: list[int], rot_deg: float, scale,
                  anchor_src, anchor_dst, add_collider: bool = True, custom_colliders=None,
                  plan_color=(160, 220, 255), tri_filter=None, src_offset=(0.0, 0.0, 0.0)):
        asrc = np.asarray(anchor_src, dtype=np.float64)
        adst = np.asarray(anchor_dst, dtype=np.float64)
        soff = np.asarray(src_offset, dtype=np.float64)
        sc = np.asarray(scale if isinstance(scale, (tuple, list, np.ndarray)) else [scale, scale, scale], dtype=np.float64)
        all_lo, all_hi = [], []
        for rid in rids:
            m = scene.mesh(rid)
            if m is None:
                continue
            for si, tris in enumerate(m["subs"]):
                if len(tris) == 0:
                    continue
                if tri_filter is not None:
                    tc = m["verts"][tris].mean(axis=1)
                    keep = tri_filter(tc, m["verts"][tris], m["mats"][si], m["uv"][tris])
                    tris = tris[keep]
                    if len(tris) == 0:
                        continue
                mname = m["mats"][si]
                used = np.unique(tris.flatten())
                remap = np.full(len(m["verts"]), -1, dtype=np.int64)
                remap[used] = np.arange(len(used), dtype=np.int64)
                pos = xform_pts(m["verts"][used] + soff, asrc, sc, rot_deg, adst)
                nrm = xform_nrm(m["nrm"][used], sc, rot_deg)
                uv = m["uv"][used].copy()
                t = remap[tris]
                self.add_chunk(mname, pos, nrm, uv, t)
                all_lo.append(pos.min(0))
                all_hi.append(pos.max(0))
        if not all_lo:
            print(f"  [WARN] {label}: 0 triangles after filter!")
            return None, None
        lo = np.min(all_lo, axis=0)
        hi = np.max(all_hi, axis=0)
        print(f"  {label:30s}: lo=({lo[0]:6.2f},{lo[1]:5.2f},{lo[2]:6.2f}) hi=({hi[0]:6.2f},{hi[1]:5.2f},{hi[2]:6.2f})")
        self.footprints.append((label, lo, hi, plan_color))
        if custom_colliders is not None:
            for clbl, clo, chi in custom_colliders(lo, hi):
                self.add_box_col(clbl, clo, chi)
        elif add_collider:
            self.add_box_col(label, lo, hi)
        return lo, hi

    def write(self, out_path: Path, magic: bytes = b"MIKDEC01"):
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
        print(f"=> Wrote {out_path.name}: verts={len(out_v)}, mats={len(self.mat_order)}, colliders={len(self.colliders)}")


class DoorCollector:
    """Collect multi-submesh hinged doors -> miside-kitchen-doors.bin (magic MIKDR001)."""
    def __init__(self):
        self.records = []

    def add_door(self, name: str, mat_chunks: dict[str, list], hinge_world: np.ndarray,
                 hinge_axis, open_deg: float):
        mat_names = list(mat_chunks.keys())
        all_v, all_n, all_uv, subs = [], [], [], []
        v_off = 0
        for mn in mat_names:
            st = []
            for pos, nrm, uv, t in mat_chunks[mn]:
                if len(t) == 0:
                    continue
                if avg_dot(pos, nrm, t) < 0:
                    t = t[:, [0, 2, 1]]
                all_v.append(pos - hinge_world)
                all_n.append(nrm)
                all_uv.append(uv)
                st.append(t + v_off)
                v_off += len(pos)
            subs.append(np.concatenate(st, axis=0).flatten().astype("<i4"))
        v_loc = np.concatenate(all_v, axis=0).astype("<f4")
        n_loc = np.concatenate(all_n, axis=0).astype("<f4")
        uv_loc = np.concatenate(all_uv, axis=0).astype("<f4")
        lo, hi = v_loc.min(0), v_loc.max(0)
        cc = 0.5 * (lo + hi)
        cs = np.maximum(hi - lo, 0.14)
        axis = np.asarray(hinge_axis, dtype=np.float64)
        axis = axis / np.linalg.norm(axis)
        print(f"  Door {name:16s}: verts={len(v_loc):4d} mats={mat_names} hinge={hinge_world.round(2)} axis={axis.round(1)} open={open_deg:+.0f}deg sz={cs.round(2)}")
        self.records.append((name, mat_names, hinge_world, axis, open_deg, cc, cs, v_loc, n_loc, uv_loc, subs))

    def write(self, out_path: Path):
        with out_path.open("wb") as f:
            f.write(b"MIKDR001")
            f.write(struct.pack("<i", len(self.records)))
            for name, mat_names, hinge, axis, open_deg, cc, cs, v_loc, n_loc, uv_loc, subs in self.records:
                nb = name.encode("utf-8")
                f.write(struct.pack("<i", len(nb)))
                f.write(nb)
                f.write(struct.pack("<i", len(mat_names)))
                for mn in mat_names:
                    mb = mn.encode("utf-8")
                    f.write(struct.pack("<i", len(mb)))
                    f.write(mb)
                f.write(struct.pack("<13f", *hinge, *axis, open_deg, *cc, *cs))
                f.write(struct.pack("<ii", len(v_loc), len(subs)))
                f.write(v_loc.tobytes())
                f.write(n_loc.tobytes())
                f.write(uv_loc.tobytes())
                for s in subs:
                    f.write(struct.pack("<i", len(s)))
                    f.write(s.tobytes())
        print(f"=> Wrote {out_path.name}: {len(self.records)} interactive doors ({out_path.stat().st_size} bytes)")


def extract_mesh_tris(m, si, mask_or_idx, asrc, sc, rot_deg, adst):
    tris = m["subs"][si][mask_or_idx]
    if len(tris) == 0:
        return None
    used = np.unique(tris.flatten())
    remap = np.full(len(m["verts"]), -1, dtype=np.int64)
    remap[used] = np.arange(len(used), dtype=np.int64)
    pos = xform_pts(m["verts"][used], asrc, sc, rot_deg, adst)
    nrm = xform_nrm(m["nrm"][used], sc, rot_deg)
    uv = m["uv"][used].copy()
    t = remap[tris]
    return pos, nrm, uv, t


def flat_counter_col(label, top_y=15.22):
    return lambda lo, hi: [
        (label, np.array([lo[0] + 0.02, Y_FLOOR, lo[2] + 0.02]), np.array([hi[0] - 0.02, top_y, hi[2] - 0.02]))
    ]


def carpet_col(label):
    return lambda lo, hi: [
        (label, np.array([lo[0], Y_FLOOR, lo[2]]), np.array([hi[0], max(hi[1] + 0.008, Y_FLOOR + 0.040), hi[2]]))
    ]


def draw_blueprint(B: KitchenBuilder):
    W, H = 900, 1020
    img = Image.new("RGB", (W, H), (22, 24, 30))
    draw = ImageDraw.Draw(img)

    def px(x, z):
        return int((x - 5.5) / 15.2 * W), int((14.8 - z) / 17.2 * H)

    def rect(x0, z0, x1, z1, outline, fill=None, width=2, label=None):
        p0, p1 = px(x0, z1), px(x1, z0)
        draw.rectangle([p0[0], p0[1], p1[0], p1[1]], fill=fill, outline=outline, width=width)
        if label:
            draw.text((p0[0] + 4, p0[1] + 3), label, fill=outline)

    rect(6.43, -1.45, 19.57, 13.95, (230, 230, 230), width=3)
    rect(6.10, 10.00, 7.60, 13.00, (80, 255, 120), fill=(30, 70, 40), width=3, label="WEST DOOR")
    rect(7.50, -1.80, 10.50, -0.30, (80, 255, 120), fill=(30, 70, 40), width=3, label="SOUTH DOOR")
    rect(10.58, 5.05, 13.68, 9.96, (255, 220, 80), fill=(70, 60, 25), width=3, label="PRESERVED KitchenTable")
    rect(19.35, 3.17, 19.85, 8.37, (100, 230, 255), fill=(30, 70, 90), width=3, label="WINDOW+Curtains")
    rect(10.47, 13.65, 13.51, 14.10, (255, 140, 80), fill=(80, 40, 20), width=3, label="TavlaKitchen")
    rect(19.25, 12.40, 19.65, 13.05, (255, 80, 255), fill=(80, 20, 80), width=2, label="Siffer1")
    nx, ny = px(15.26, 3.02)
    draw.ellipse([nx - 7, ny - 7, nx + 7, ny + 7], fill=(0, 255, 255), outline=(255, 255, 255))
    draw.text((nx + 10, ny - 6), "Nav1", fill=(0, 255, 255))

    for lbl, lo, hi, col in B.footprints:
        rect(lo[0], lo[2], hi[0], hi[2], col, width=2, label=lbl[:18])

    out = SCRATCH / "verify_kitchen_plan.png"
    img.save(out)
    print(f"Saved kitchen blueprint -> {out}")


def export_kitchen_books(s21: Scene):
    """Export the 7 standing books on West_KitchenTumb individually -> miside-kitchen-books.bin (MIKBOK01)."""
    print("\n=== Exporting 7 Knockable Kitchen Books ===")
    asrc = np.array([5.30, 0.0, 3.105], dtype=np.float64)
    adst = np.array([6.43, Y_FLOOR, 5.40], dtype=np.float64)
    sc = np.array([S, S, S], dtype=np.float64)
    book_rids = [7918, 7917, 7943, 7945, 7938, 7920, 7968]
    records = []
    for idx, rid in enumerate(book_rids):
        m = s21.mesh(rid)
        tris = m["subs"][0]
        used = np.unique(tris.flatten())
        remap = np.full(len(m["verts"]), -1, dtype=np.int64)
        remap[used] = np.arange(len(used), dtype=np.int64)
        pos = xform_pts(m["verts"][used], asrc, sc, 0.0, adst)
        nrm = xform_nrm(m["nrm"][used], sc, 0.0)
        uv = m["uv"][used].copy()
        t = remap[tris]
        if avg_dot(pos, nrm, t) < 0:
            t = t[:, [0, 2, 1]]
        lo, hi = pos.min(0), pos.max(0)
        mid = 0.5 * (lo + hi)
        v_loc = pos - mid
        sz = np.maximum(hi - lo, 0.08)
        mname = m["mats"][0]
        lbl = f"KitchenBook_{idx + 1}"
        records.append((lbl, mname, mid, sz, v_loc, nrm, uv, t))

    out_path = BUILD / "miside-kitchen-books.bin"
    with out_path.open("wb") as f:
        f.write(b"MIKBOK01")
        f.write(struct.pack("<i", len(records)))
        for lbl, mname, mid, sz, v_loc, nrm, uv, t in records:
            for s in (lbl, mname):
                b = s.encode("utf-8")
                f.write(struct.pack("<i", len(b)))
                f.write(b)
            f.write(struct.pack("<6f", *mid, *sz))
            f.write(struct.pack("<ii", len(v_loc), 1))
            f.write(v_loc.astype("<f4").tobytes())
            f.write(nrm.astype("<f4").tobytes())
            f.write(uv.astype("<f4").tobytes())
            idx_arr = t.flatten().astype("<i4")
            f.write(struct.pack("<i", len(idx_arr)))
            f.write(idx_arr.tobytes())
    print(f"=> Wrote {out_path.name}: {len(records)} knockable books ({out_path.stat().st_size} bytes)")


def main():
    print("Loading MiSide level21 for Mila's Kitchen (v3: Fixed Hitboxes, 70deg Doors, Missing Faces, Cutting Board + Knife)...")
    s21 = Scene(str(MISIDE / "level21"))
    B = KitchenBuilder()
    D = DoorCollector()

    m8053 = s21.mesh(8053)
    m7898 = s21.mesh(7898)
    m8187 = s21.mesh(8187)
    m8104 = s21.mesh(8104)
    m8021 = s21.mesh(8021)

    asrc_east = np.array([8.83, 0.0, -3.00], dtype=np.float64)
    adst_east = np.array([19.57, Y_FLOOR, 5.87], dtype=np.float64)
    sc_uni = np.array([S, S, S], dtype=np.float64)

    def to_east(pt):
        return xform_pts(np.asarray([pt], dtype=np.float64), asrc_east, sc_uni, -90.0, adst_east)[0]

    # =========================================================================
    # 1. EAST STOVE + HOOD + HOLLOW OVEN CAVITY + SOLID OVEN RACK HITBOX + INTERACTIVE OVEN DOOR
    # =========================================================================
    B.add_group(s21, "East_Stove_Body_Hood", [7902, 8062, 8235, 7896, 8204],
                rot_deg=-90, scale=S, anchor_src=asrc_east, anchor_dst=adst_east,
                tri_filter=lambda tc, tv, mn, tuv: ~((tc[:, 2] > -2.015) & (tc[:, 1] > 0.10) & (tc[:, 1] < 0.72) & (tc[:, 0] > 5.40) & (tc[:, 0] < 6.26)),
                add_collider=False, plan_color=(255, 110, 90))
    B.add_raw_parts("Stove", _recess_cavity(5.42, 0.11, -2.85, 6.24, 0.72, -1.97, OVEN_UV, open_side="+Z", shelf_ys=(0.25,)),
                    rot_deg=-90, scale=S, anchor_src=asrc_east, anchor_dst=adst_east)
    # SOLID full-width hollow Stove BoxColliders (now normalized lo=min/hi=max so Melon/Wrench sit solidly on Stove_Rack!)
    B.add_box_col("Stove_Top",    to_east([5.33, 0.74, -2.99]), to_east([6.33, 0.94, -1.90]))
    B.add_box_col("Stove_Bottom", to_east([5.33, 0.00, -2.99]), to_east([6.33, 0.12, -1.94]))
    B.add_box_col("Stove_Back",   to_east([5.33, 0.10, -2.99]), to_east([6.33, 0.76, -2.84]))
    B.add_box_col("Stove_Rack",   to_east([5.40, 0.19, -2.86]), to_east([6.26, 0.255, -1.97]))
    B.add_box_col("Stove_SideS",  to_east([5.33, 0.10, -2.99]), to_east([5.43, 0.76, -1.94]))
    B.add_box_col("Stove_SideN",  to_east([6.23, 0.10, -2.99]), to_east([6.33, 0.76, -1.94]))

    # Interactive Stove Oven Door (8256 + 7897): bottom-hinged at Y_src=0.086, swings DOWN/OUTWARD (-X) +75 deg
    oven_chunks = {}
    for rid_d in (8256, 7897):
        md = s21.mesh(rid_d)
        for si, tris in enumerate(md["subs"]):
            if len(tris) == 0:
                continue
            ch = extract_mesh_tris(md, si, np.arange(len(tris)), asrc_east, sc_uni, -90.0, adst_east)
            oven_chunks.setdefault(md["mats"][si], []).append(ch)
    D.add_door("Stove_OvenDoor", oven_chunks, to_east([5.83, 0.086, -1.94]), (0.0, 0.0, 1.0), +75.0)

    # =========================================================================
    # 2. EAST LOWER COUNTER (ALL MESH FIXES APPLIED!)
    #    - Image 5 fix: Preserve/seal solid wooden fascia above Under-Sink doors (Y_src=0.712..0.902)!
    #    - Image 6 fix: Add solid wooden North end side panel (X_src=10.265)!
    #    - Image 7 fix: Remove dark/gray original Bay 1 interior so ALL 3 bays use identical warm WOOD_UV!
    #    - Image 3 fix: All 6 lower doors open ±70 deg (zero door-to-door clipping!)
    #    - Hitbox fix: Full solid normalized BoxColliders on countertop, shelves, plinth & dividers!
    # =========================================================================
    def east_lower_body_filter(tc, tv, mn, tuv):
        in_east = tc[:, 2] < -1.85
        not_broken_corner = ~((tc[:, 0] > 9.48) & (tc[:, 1] > 0.95))
        in_sink = (tc[:, 0] >= 8.10) & (tc[:, 0] <= 9.48)
        under_y = np.where(in_sink, tc[:, 1] < 1.55, tc[:, 1] < 1.35)
        vmax_y = tv[:, :, 1].max(axis=1)
        vmin_y = tv[:, :, 1].min(axis=1)
        # Image 5 fix: under-sink doors ONLY go up to Y=0.720 so front sink apron (0.72..0.90) is preserved!
        in_sink_doors = (tc[:, 0] >= 8.32) & (tc[:, 0] <= 9.33)
        door_top_y = np.where(in_sink_doors, 0.722, 0.905)
        is_door_zone = (tc[:, 2] > -1.972) & (tc[:, 0] >= 6.33) & (tc[:, 0] <= 9.33) & (vmin_y >= 0.050) & (vmax_y <= door_top_y)
        # Image 7 fix: remove dark gray/black original interior triangles inside Bay 1 (X in [6.33..7.33], Y in [0.04..0.902], Z in [-2.99..-1.945])
        # (their UV is in dark region uv_y > 0.58, whereas clean wood is uv_y ~ 0.35; also removes Y=0.8918 black strip clipping top of stove-side doors!)
        uv_mean_y = tuv[:, :, 1].mean(axis=1)
        is_bay1_dark = (tc[:, 0] >= 6.33) & (tc[:, 0] <= 7.33) & (tc[:, 1] >= 0.04) & (tc[:, 1] <= 0.902) & (tc[:, 2] >= -2.99) & (tc[:, 2] <= -1.945) & (uv_mean_y > 0.58)
        return in_east & not_broken_corner & under_y & (~is_door_zone) & (~is_bay1_dark)

    B.add_group(s21, "East_LowerCounter_Sink", [8053],
                rot_deg=-90, scale=S, anchor_src=asrc_east, anchor_dst=adst_east,
                tri_filter=east_lower_body_filter, add_collider=False, plan_color=(90, 210, 140))

    # Synthesize 3 clean identical warm-wood hollow cabinet bays + SOLID bottom floor slabs (Image 4 fix!)
    # + Top Rail (Image 3 fix) + Sink Apron (Image 5 fix) + Flush North End Panel & Countertop Cap (Image 2 fix!)
    bay_parts = []
    bay_parts.extend(_recess_cavity(6.35, 0.072, -2.90, 7.31, 0.90, -1.972, WOOD_UV, open_side="+Z", shelf_ys=(0.50,)))
    bay_parts.extend(_recess_cavity(7.34, 0.072, -2.90, 8.31, 0.90, -1.972, WOOD_UV, open_side="+Z", shelf_ys=(0.50,)))
    bay_parts.extend(_recess_cavity(8.34, 0.072, -2.90, 9.31, 0.71, -1.972, WOOD_UV, open_side="+Z", shelf_ys=()))
    # Image 4 fix: SOLID 6-face wooden bottom floor slab spanning full depth Z=-2.95..-1.955 (ZERO see-through bottom gap!)
    bay_parts.extend(_box_mesh(6.330, 0.000, -2.950, 9.335, 0.074, -1.955, WOOD_UV))
    # Solid wooden top front rail sealing thin slit between countertop & EastLow_Door1..4 (Y=0.880..0.916)
    bay_parts.extend(_box_mesh(6.330, 0.880, -2.020, 8.335, 0.916, -1.964, WOOD_UV))
    # Solid wooden front apron box sealing above the under-sink doors (X=8.32..9.33, Y=0.710..0.905)
    bay_parts.extend(_box_mesh(8.315, 0.710, -2.015, 9.335, 0.905, -1.964, WOOD_UV))
    # Flush North end side panel stopping cleanly BELOW m8053's native countertop (Y=0.8957..0.9408) + single flush +X end cap quad!
    # Zero coplanar faces with m8053's countertop top/front/back -> completely eliminates left counter corner Z-fighting!
    bay_parts.extend(_box_mesh(10.220, 0.000, -2.998, 10.264, 0.894, -1.954, WOOD_UV))
    bay_parts.append(_quad([10.2646, 0.894, -1.9531], [10.2646, 0.894, -3.000], [10.2646, 0.9408, -3.000], [10.2646, 0.9408, -1.9531], [1, 0, 0], WOOD_UV))
    B.add_raw_parts("KitchenFurniture", bay_parts, rot_deg=-90, scale=S, anchor_src=asrc_east, anchor_dst=adst_east)

    # SOLID Hollow BoxColliders for East Lower Counter (player CANNOT walk inside & thrown items sit solidly on countertop & shelves!)
    B.add_box_col("EastLow_CounterTop", to_east([6.33, 0.885, -3.00]), to_east([10.28, 0.942, -1.94]))
    B.add_box_col("EastLow_Back",       to_east([6.33, 0.00,  -3.00]), to_east([10.28, 0.90,  -2.88]))
    B.add_box_col("EastLow_Plinth",     to_east([6.33, 0.00,  -2.90]), to_east([10.28, 0.08,  -1.97]))
    B.add_box_col("EastLow_Bay12Shelf", to_east([6.35, 0.47,  -2.90]), to_east([8.31,  0.51,  -1.98]))
    B.add_box_col("EastLow_Div12",      to_east([7.29, 0.07,  -2.90]), to_east([7.36,  0.90,  -1.97]))
    B.add_box_col("EastLow_Div23",      to_east([8.29, 0.07,  -2.90]), to_east([8.36,  0.90,  -1.97]))
    B.add_box_col("EastLow_SinkApron",  to_east([8.32, 0.71,  -2.04]), to_east([9.33,  0.90,  -1.96]))
    B.add_box_col("EastLow_NorthBlock", to_east([9.31, 0.07,  -2.95]), to_east([10.28, 0.90,  -1.95]))

    # 6 East Lower Hinged Doors — ±70 deg open angle (ZERO door-to-door clipping, Image 3 fix!)
    v8053, t8053_0 = m8053["verts"], m8053["subs"][0]
    tv0 = v8053[t8053_0]
    tc0 = tv0.mean(1)
    vmin0_x, vmax0_x = tv0[:, :, 0].min(1), tv0[:, :, 0].max(1)
    vmin0_y, vmax0_y = tv0[:, :, 1].min(1), tv0[:, :, 1].max(1)
    is_e_door_base = (tc0[:, 2] > -1.972) & (tc0[:, 2] < -1.85) & (vmin0_y >= 0.050) & (vmax0_y <= 0.905)

    east_low_specs = [
        ("EastLow_Door1", 6.340, 6.835, 0.058, 0.892, 6.343, -70.0, False),
        ("EastLow_Door2", 6.830, 7.325, 0.058, 0.892, 7.320, +70.0, True),
        ("EastLow_Door3", 7.332, 7.832, 0.058, 0.892, 7.341, -70.0, False),
        ("EastLow_Door4", 7.826, 8.325, 0.058, 0.892, 8.319, +70.0, False),
        ("EastLow_Door5", 8.332, 8.831, 0.058, 0.712, 8.342, -70.0, False),
        ("EastLow_Door6", 8.831, 9.328, 0.058, 0.712, 9.320, +70.0, False),
    ]
    for dname, x0, x1, y0, y1, hx, odeg, use_7898 in east_low_specs:
        chunks = {}
        if use_7898:
            ch = extract_mesh_tris(m7898, 0, np.arange(len(m7898["subs"][0])), asrc_east, sc_uni, -90.0, adst_east)
            chunks.setdefault("KitchenFurniture", []).append(ch)
        else:
            dmask = is_e_door_base & (vmin0_x >= x0 - 0.015) & (vmax0_x <= x1 + 0.015) & (vmax0_y <= y1 + 0.015)
            ch = extract_mesh_tris(m8053, 0, dmask, asrc_east, sc_uni, -90.0, adst_east)
            if ch is not None:
                chunks.setdefault("KitchenFurniture", []).append(ch)
            if ch is None or len(ch[3]) < 150:
                v7 = m7898["verts"].copy()
                t7 = m7898["subs"][0]
                c7 = v7[t7].mean(1)
                p7 = t7[c7[:, 2] < -1.946]
                u7 = np.unique(p7.flatten())
                rm7 = np.full(len(v7), -1, dtype=np.int64)
                rm7[u7] = np.arange(len(u7), dtype=np.int64)
                vp = v7[u7].copy()
                vp[:, 0] = x0 + (vp[:, 0] - vp[:, 0].min()) / max(vp[:, 0].ptp(), 1e-6) * (x1 - x0)
                vp[:, 1] = y0 + (vp[:, 1] - vp[:, 1].min()) / max(vp[:, 1].ptp(), 1e-6) * (y1 - y0)
                chunks.setdefault("KitchenFurniture", []).append((
                    xform_pts(vp, asrc_east, sc_uni, -90.0, adst_east),
                    xform_nrm(m7898["nrm"][u7], sc_uni, -90.0),
                    m7898["uv"][u7].copy(), rm7[p7]
                ))
            # Solid watertight 5-sided backing box (back -Z + left/right/top/bottom edges) closing the entire
            # door panel from front frame z=-1.948 to back z=-1.972 so EVERY door is solid from ALL angles!
            solid_back = [
                _quad([x1, y0, -1.972], [x0, y0, -1.972], [x0, y1, -1.972], [x1, y1, -1.972], [0, 0, -1], WOOD_UV),  # -Z back
                _quad([x0, y0, -1.972], [x0, y0, -1.948], [x0, y1, -1.948], [x0, y1, -1.972], [-1, 0, 0], WOOD_UV),  # -X side
                _quad([x1, y0, -1.948], [x1, y0, -1.972], [x1, y1, -1.972], [x1, y1, -1.948], [1, 0, 0], WOOD_UV),   # +X side
                _quad([x0, y1, -1.972], [x0, y1, -1.948], [x1, y1, -1.948], [x1, y1, -1.972], [0, 1, 0], WOOD_UV),   # +Y top
                _quad([x0, y0, -1.948], [x0, y0, -1.972], [x1, y0, -1.972], [x1, y0, -1.948], [0, -1, 0], WOOD_UV),  # -Y bottom
            ]
            for bv, bn, buv, bt in solid_back:
                chunks.setdefault("KitchenFurniture", []).append((
                    xform_pts(bv, asrc_east, sc_uni, -90.0, adst_east),
                    xform_nrm(bn, sc_uni, -90.0), buv, bt
                ))
        D.add_door(dname, chunks, to_east([hx, y0, -1.948]), (0.0, 1.0, 0.0), odeg)

    # Sink accessories & wall socket/flower (CutBoard 8104 is placed straightened below!)
    B.add_group(s21, "East_Sink_Counter_Props", [8131, 8111, 8214, 7893, 8269],
                rot_deg=-90, scale=S, anchor_src=asrc_east, anchor_dst=adst_east,
                add_collider=False, plan_color=(120, 235, 170))

    # =========================================================================
    # 3. IMAGE 8: STRAIGHTENED CUTTING BOARD (8104) + STRAIGHTENED KNIFE BLOCK
    #    + SEPARATE INTERACTIVE REMOVABLE KITCHEN KNIFE (miside-kitchen-knife.bin)!
    # =========================================================================
    # 3a. Straighten Cutting Board (8104, originally tilted 51.67 deg) -> align square along Z on East counter!
    #     World center: (18.25, 15.22, 3.35), flat on counter top Y=15.225!
    vc_b = m8104["verts"]
    cb_cen_src = np.array([0.5 * (vc_b[:, 0].min() + vc_b[:, 0].max()), vc_b[:, 1].min(), 0.5 * (vc_b[:, 2].min() + vc_b[:, 2].max())])
    # Rotate by +51.67 deg in src so major axis aligns along +X_src -> after -90 deg becomes +Z_world (parallel to counter edge!)
    cb_v_local = rot_y((vc_b - cb_cen_src), 51.67)
    cb_n_local = rot_y(m8187["nrm"][:len(vc_b)] * 0 + m8104["nrm"], 51.67)
    cb_n_local = cb_n_local / np.maximum(np.linalg.norm(cb_n_local, axis=1, keepdims=True), 1e-8)
    cb_world_center = np.array([18.24, 15.225, 3.32], dtype=np.float64)
    cb_pos = rot_y(cb_v_local * S, -90.0) + cb_world_center
    cb_nrm = rot_y(cb_n_local, -90.0)
    B.add_chunk("Kitchen CutBoard", cb_pos, cb_nrm, m8104["uv"].copy(), m8104["subs"][0].copy())
    cb_lo, cb_hi = cb_pos.min(0), cb_pos.max(0)
    print(f"  Straightened CutBoard         : lo={cb_lo.round(3)} hi={cb_hi.round(3)} sz={(cb_hi - cb_lo).round(3)}")

    # 3b. Process Kitchen Decorate (8187) components:
    #     - Straighten Knife Block (comp 14) + 2 static knives (comp 16, 17) neatly behind Cutting Board!
    #     - Extract 3rd knife (comp 15) into miside-kitchen-knife.bin (MIKKNF01) so player grabs it with E to slice Melon!
    v8187 = m8187["verts"]
    t8187_0 = m8187["subs"][0]
    comps_8187 = connected_components(v8187, t8187_0)
    keep_static_tris = []
    towel_tris = []
    juice_tris = []
    knifeblock_static_tris = []
    removable_knife_tris = None
    kb_all_pts = []
    knife_comps = []

    for ci, cidx in enumerate(comps_8187):
        pts = v8187[t8187_0[cidx].flatten()]
        lo, hi = pts.min(0), pts.max(0)
        cx, cy, cz = 0.5 * (lo + hi)
        if cx < 6.0 or cx > 9.55 or cz > -1.85:
            continue
        if cy > 1.85 and cx > 6.95:
            continue
        if cy > 1.85:
            juice_tris.append(cidx)
            continue
        if 7.59 <= cx <= 7.84 and 1.20 <= cy <= 1.58 and cz < -2.85:
            continue
        if 7.35 <= cx <= 7.66 and 1.18 <= cy <= 1.58 and cz < -2.85:
            towel_tris.append(cidx)
            continue
        if cx > 7.42 and 1.54 <= cy <= 1.70 and cz < -2.88:
            continue
        # Knife block + 3 knives (X in [7.99..8.30], Y in [0.92..1.45], Z in [-2.98..-2.65])
        if 7.98 <= cx <= 8.31 and 0.92 <= cy <= 1.45 and -2.99 <= cz <= -2.64:
            kb_all_pts.append(pts)
            if len(cidx) >= 200:  # one of the 3 knives (294 tris each!)
                knife_comps.append((cx, cidx))
            else:
                knifeblock_static_tris.append(cidx)
            continue
        if 6.85 <= lo[0] <= 6.90 and hi[0] > 7.70 and 1.60 <= lo[1] <= 1.64:
            tc_r = v8187[t8187_0[cidx]].mean(1)
            cidx = cidx[tc_r[:, 0] <= 7.42]
            if len(cidx) == 0:
                continue
        keep_static_tris.append(cidx)

    # Pick the largest/highest-X knife as removable interactive knife, keep the other 2 static in block
    knife_comps.sort(key=lambda x: x[0])
    for ki, (_, kcidx) in enumerate(knife_comps):
        if ki == len(knife_comps) - 1:
            removable_knife_tris = kcidx
        else:
            knifeblock_static_tris.append(kcidx)

    # Straighten Knife Block + knives (+19.53 deg in src so square to counter, placed cleanly at X=19.16, Z=4.08!)
    kb_pts_cat = np.concatenate(kb_all_pts, axis=0)
    kb_pivot = np.array([0.5 * (kb_pts_cat[:, 0].min() + kb_pts_cat[:, 0].max()), kb_pts_cat[:, 1].min(), 0.5 * (kb_pts_cat[:, 2].min() + kb_pts_cat[:, 2].max())])
    kb_dst = np.array([19.16, 15.225, 4.10], dtype=np.float64)
    kb_rot_src = 19.53

    def xform_kb(v_sub, n_sub):
        v1 = rot_y(v_sub - kb_pivot, kb_rot_src) * S
        pos = rot_y(v1, -90.0) + kb_dst
        n1 = rot_y(n_sub, kb_rot_src)
        nrm = rot_y(n1, -90.0)
        nrm = nrm / np.maximum(np.linalg.norm(nrm, axis=1, keepdims=True), 1e-8)
        return pos, nrm

    kb_s_idx = np.concatenate(knifeblock_static_tris)
    kb_s_tris = t8187_0[kb_s_idx]
    u_kb = np.unique(kb_s_tris.flatten())
    rm_kb = np.full(len(v8187), -1, dtype=np.int64)
    rm_kb[u_kb] = np.arange(len(u_kb), dtype=np.int64)
    kb_pos, kb_nrm = xform_kb(v8187[u_kb], m8187["nrm"][u_kb])
    B.add_chunk("KitchenSmallStaff", kb_pos, kb_nrm, m8187["uv"][u_kb].copy(), rm_kb[kb_s_tris])
    kb_lo, kb_hi = kb_pos.min(0), kb_pos.max(0)
    print(f"  Straightened KnifeBlock       : lo={kb_lo.round(3)} hi={kb_hi.round(3)}")

    # Export removable knife + FULL STAINLESS STEEL CHEF'S BLADE (fits cleanly inside block when stowed!)
    # + CutBoard & KnifeBlock interact bounds -> miside-kitchen-knife.bin (MIKKNF01)
    assert removable_knife_tris is not None, "Failed to find removable knife in KnifeBlock!"
    rk_tris = t8187_0[removable_knife_tris]
    u_rk = np.unique(rk_tris.flatten())
    rm_rk = np.full(len(v8187), -1, dtype=np.int64)
    rm_rk[u_rk] = np.arange(len(u_rk), dtype=np.int64)
    rk_v_src = v8187[u_rk]
    rk_n_src = m8187["nrm"][u_rk]
    rk_uv_src = m8187["uv"][u_rk].copy()
    rk_t_src = rm_rk[rk_tris]

    # Image 1 fix: Extrude a SEAMLESS brushed-steel chef's knife blade DIRECTLY from the bolster's exact
    # tilted cut-edge vertices along the exact cut-plane normal ax_blade = [0.08902, -0.96229, -0.25706]!
    # Zero gap, zero angle kink, exact bolster steel UV gradient, and 100% hidden inside KnifeBlock when stowed!
    p_spL  = np.array([8.2181, 1.2184, -2.7824], dtype=np.float64)
    p_spC  = np.array([8.2194, 1.2184, -2.7819], dtype=np.float64)
    p_spR  = np.array([8.2207, 1.2184, -2.7815], dtype=np.float64)
    p_edge = np.array([8.1996, 1.2016, -2.7259], dtype=np.float64)
    ax_blade = np.array([0.08902, -0.96229, -0.25706], dtype=np.float64)
    ax_blade /= np.linalg.norm(ax_blade)
    v_width = p_edge - p_spC               # vector from spine center -> sharp heel edge (length ~0.0618m)
    v_half_t = 0.5 * (p_spL - p_spR)       # half-thickness vector pointing LEFT (-X_local, ~0.0014m)
    n_left = v_half_t / np.linalg.norm(v_half_t)
    n_right = -n_left
    n_spine = -v_width / np.linalg.norm(v_width)

    # 5 cross-section stations along blade length (t=0 at exact bolster cut edge -> t=1 at sharp tip, L=0.215m)
    # (frac_len, frac_width, frac_thick)
    L_BLADE = 0.215
    stations = [
        (0.00, 1.00, 1.00),  # exact bolster seam (zero gap!)
        (0.38, 0.96, 0.92),  # straight chef's heel
        (0.68, 0.78, 0.76),  # belly begins curving up
        (0.88, 0.40, 0.50),  # sweeping tip curve
        (1.00, 0.00, 0.15),  # sharp point aligned with spine
    ]
    UV_SPINE = np.array([0.3013, 0.0478], dtype=np.float64)
    UV_EDGE  = np.array([0.3298, 0.0476], dtype=np.float64)

    # Build 3 vertices per station (spL, spR, edge) and stitch clean flat-shaded faces with verified outward normals
    ring_spL, ring_spR, ring_edg = [], [], []
    for fl, fw, ft in stations:
        base_sp = p_spC + (fl * L_BLADE) * ax_blade
        ring_spL.append(base_sp + ft * v_half_t)
        ring_spR.append(base_sp - ft * v_half_t)
        ring_edg.append(base_sp + fw * v_width)

    b_v, b_n, b_uv, b_t = [], [], [], []
    def add_b_tri(pa, pb, pc, ua, ub, uc, target_n):
        fn = np.cross(pb - pa, pc - pa)
        ln = np.linalg.norm(fn)
        if ln < 1e-11:
            return
        fn = fn / ln
        if np.dot(fn, target_n) < 0:
            pb, pc = pc, pb
            ub, uc = uc, ub
            fn = -fn
        idx0 = len(b_v)
        b_v.extend([pa, pb, pc])
        b_n.extend([fn, fn, fn])
        b_uv.extend([ua, ub, uc])
        b_t.append([idx0, idx0 + 1, idx0 + 2])

    for i in range(len(stations) - 1):
        sl0, sr0, e0 = ring_spL[i], ring_spR[i], ring_edg[i]
        sl1, sr1, e1 = ring_spL[i + 1], ring_spR[i + 1], ring_edg[i + 1]
        is_tip = (i == len(stations) - 2)
        if is_tip:
            # Left flat face -> tip
            add_b_tri(sl0, e0, e1, UV_SPINE, UV_EDGE, UV_SPINE, n_left)
            # Right flat face -> tip
            add_b_tri(sr0, e1, e0, UV_SPINE, UV_SPINE, UV_EDGE, n_right)
            # Spine strip -> tip
            add_b_tri(sl0, e1, sr0, UV_SPINE, UV_SPINE, UV_SPINE, n_spine)
        else:
            # Left flat face
            add_b_tri(sl0, e0, e1, UV_SPINE, UV_EDGE, UV_EDGE, n_left)
            add_b_tri(sl0, e1, sl1, UV_SPINE, UV_EDGE, UV_SPINE, n_left)
            # Right flat face
            add_b_tri(sr0, e1, e0, UV_SPINE, UV_EDGE, UV_EDGE, n_right)
            add_b_tri(sr0, sr1, e1, UV_SPINE, UV_SPINE, UV_EDGE, n_right)
            # Spine narrow strip
            add_b_tri(sl0, sl1, sr1, UV_SPINE, UV_SPINE, UV_SPINE, n_spine)
            add_b_tri(sl0, sr1, sr0, UV_SPINE, UV_SPINE, UV_SPINE, n_spine)

    b_v = np.array(b_v, dtype=np.float64)
    b_n = np.array(b_n, dtype=np.float64)
    b_uv = np.array(b_uv, dtype=np.float64)
    b_t = np.array(b_t, dtype=np.int64)

    # Merge handle + steel blade in source coords, then transform together!
    comb_v_src = np.concatenate([rk_v_src, b_v], axis=0)
    comb_n_src = np.concatenate([rk_n_src, b_n], axis=0)
    comb_uv = np.concatenate([rk_uv_src, b_uv], axis=0)

    rk_pos, rk_nrm = xform_kb(comb_v_src, comb_n_src)
    # Ensure handle & blade winding matches outward normals cleanly
    if avg_dot(rk_pos[:len(rk_v_src)], rk_nrm[:len(rk_v_src)], rk_t_src) < 0:
        rk_t_src = rk_t_src[:, [0, 2, 1]]
    if avg_dot(rk_pos[len(rk_v_src):], rk_nrm[len(rk_v_src):], b_t) < 0:
        b_t = b_t[:, [0, 2, 1]]
    comb_t = np.concatenate([rk_t_src, b_t + len(rk_v_src)], axis=0)

    # Anchor pivot at the bolster/grip center so SlotPos sits seamlessly in the KnifeBlock AND held rotation pivots naturally in hand!
    rk_pivot = 0.5 * (rk_pos[:len(rk_v_src)].min(0) + rk_pos[:len(rk_v_src)].max(0))
    rk_loc = rk_pos - rk_pivot
    cb_c = 0.5 * (cb_lo + cb_hi)
    cb_sz = np.maximum(cb_hi - cb_lo, np.array([0.85, 0.14, 1.05]))
    kb_c = 0.5 * (kb_lo + kb_hi)
    kb_sz = np.maximum(kb_hi - kb_lo, np.array([0.55, 0.90, 0.55]))
    out_knife = BUILD / "miside-kitchen-knife.bin"
    with out_knife.open("wb") as f:
        f.write(b"MIKKNF01")
        f.write(struct.pack("<15f", *rk_pivot, *cb_c, *cb_sz, *kb_c, *kb_sz))
        f.write(struct.pack("<ii", len(rk_loc), 1))
        f.write(rk_loc.astype("<f4").tobytes())
        f.write(rk_nrm.astype("<f4").tobytes())
        f.write(comb_uv.astype("<f4").tobytes())
        idx_rk = comb_t.flatten().astype("<i4")
        f.write(struct.pack("<i", len(idx_rk)))
        f.write(idx_rk.tobytes())
    print(f"=> Wrote {out_knife.name}: FULL chef knife (handle+steel blade) verts={len(rk_loc)} tris={len(comb_t)} slot={rk_pivot.round(3)} ({out_knife.stat().st_size} bytes)")

    if keep_static_tris:
        k_idx = np.concatenate(keep_static_tris)
        ch = extract_mesh_tris(m8187, 0, k_idx, asrc_east, sc_uni, -90.0, adst_east)
        B.add_chunk("KitchenSmallStaff", *ch)
    for si in (2, 3):
        ch = extract_mesh_tris(m8187, si, np.arange(len(m8187["subs"][si])), asrc_east, sc_uni, -90.0, adst_east)
        B.add_chunk(m8187["mats"][si], *ch)
    if towel_tris:
        t_idx = np.concatenate(towel_tris)
        t_tris = t8187_0[t_idx]
        used = np.unique(t_tris.flatten())
        remap = np.full(len(v8187), -1, dtype=np.int64)
        remap[used] = np.arange(len(used), dtype=np.int64)
        v_tow = v8187[used].copy()
        v_tow[:, 0] += (6.966 - 7.515)
        v_tow[:, 1] += (1.592 - 1.572)
        pos = xform_pts(v_tow, asrc_east, sc_uni, -90.0, adst_east)
        nrm = xform_nrm(m8187["nrm"][used], sc_uni, -90.0)
        B.add_chunk("KitchenSmallStaff", pos, nrm, m8187["uv"][used].copy(), remap[t_tris])

    # =========================================================================
    # 4. EAST SOUTH UPPER GLASS CABINET (IMAGE 4 FIX: THICK CENTER DIVIDER + CLEAN MESH!)
    #    + 2 INTERACTIVE GLASS DOORS (±95 deg kept per user request!)
    # =========================================================================
    asrc_up = np.array([6.33, 0.0, -3.00], dtype=np.float64)
    adst_up = np.array([19.57, Y_FLOOR, 0.68], dtype=np.float64)
    sc_up = np.array([1.39, S, S], dtype=np.float64)

    def to_up(pt):
        return xform_pts(np.asarray([pt], dtype=np.float64), asrc_up, sc_up, -90.0, adst_up)[0]

    def east_up_body_filter(tc, tv, mn, tuv):
        if mn == "KitchenFurniture Glass":
            return np.zeros(len(tc), dtype=bool)
        in_up = (tc[:, 2] < -1.85) & (tc[:, 1] >= 1.85) & (tc[:, 0] < 7.60)
        # Remove front doors/handles at Z > -2.356
        is_front_door = (tc[:, 2] > -2.356) & (tc[:, 1] >= 1.90) & (tc[:, 1] <= 2.71) & (tc[:, 0] >= 6.395) & (tc[:, 0] <= 7.545)
        # Image 4 fix: remove the paper-thin center divider plane & bottom black glitch around X in [6.93..7.01]!
        is_thin_mid = (tc[:, 0] >= 6.92) & (tc[:, 0] <= 7.02) & (tc[:, 1] >= 1.88) & (tc[:, 1] <= 2.71) & (tc[:, 2] >= -2.99) & (tc[:, 2] <= -2.34)
        return in_up & (~is_front_door) & (~is_thin_mid)

    B.add_group(s21, "East_SouthUpperCab_Body", [8053],
                rot_deg=-90, scale=sc_up, anchor_src=asrc_up, anchor_dst=adst_up,
                tri_filter=east_up_body_filter, add_collider=False, plan_color=(90, 200, 245))
    # Image 4 & 5 fix: Synthesize a clean, solid, THICK wooden vertical divider box + full-depth bottom & top slabs
    # reaching flush to Z=-2.338 so opening either glass door NEVER exposes any missing bottom edge!
    up_parts = []
    up_parts.extend(_box_mesh(6.948, 1.905, -2.975, 6.992, 2.695, -2.355, WOOD_UV))
    up_parts.extend(_box_mesh(6.368, 1.884, -2.995, 7.572, 1.918, -2.338, WOOD_UV))
    up_parts.extend(_box_mesh(6.368, 2.686, -2.995, 7.572, 2.715, -2.338, WOOD_UV))
    B.add_raw_parts("KitchenFurniture", up_parts, rot_deg=-90, scale=sc_up, anchor_src=asrc_up, anchor_dst=adst_up)

    if juice_tris:
        j_idx = np.concatenate(juice_tris)
        ch = extract_mesh_tris(m8187, 0, j_idx, asrc_up, sc_up, -90.0, adst_up)
        B.add_chunk("KitchenSmallStaff", *ch)

    # SOLID Hollow BoxColliders for East South Upper Cabinet
    B.add_box_col("EastUp_Bottom", to_up([6.37, 1.88, -3.00]), to_up([7.57, 1.92, -2.34]))
    B.add_box_col("EastUp_Mid",    to_up([6.39, 2.28, -2.95]), to_up([7.55, 2.315, -2.40]))
    B.add_box_col("EastUp_Div",    to_up([6.94, 1.90, -2.98]), to_up([7.00, 2.70, -2.37]))
    B.add_box_col("EastUp_Top",    to_up([6.37, 2.68, -3.00]), to_up([7.57, 2.72, -2.34]))
    B.add_box_col("EastUp_Back",   to_up([6.37, 1.88, -3.00]), to_up([7.57, 2.72, -2.93]))

    # 2 Interactive Upper Glass Doors (±95 deg kept! Strictly vmin0_y >= 1.912 so doors never steal cabinet bottom lip!)
    t8053_1 = m8053["subs"][1]
    tc1 = v8053[t8053_1].mean(1)
    is_up_front = (tc0[:, 2] > -2.356) & (tc0[:, 2] < -2.25) & (vmin0_y >= 1.910) & (vmax0_y <= 2.708)
    for dname, x0, x1, hx, odeg in (
        ("EastUp_DoorS", 6.395, 6.968, 6.399, -95.0),
        ("EastUp_DoorN", 6.969, 7.545, 7.540, +95.0),
    ):
        chunks = {}
        fm = is_up_front & (vmin0_x >= x0 - 0.015) & (vmax0_x <= x1 + 0.015)
        ch_f = extract_mesh_tris(m8053, 0, fm, asrc_up, sc_up, -90.0, adst_up)
        if ch_f is not None:
            chunks.setdefault("KitchenFurniture", []).append(ch_f)
        # Solid wooden back-frame + 4 outer edges around the glass cutout so upper cabinet doors are solid from inside too!
        y0u, y1u = 1.912, 2.704
        z_bk, z_fr = -2.354, -2.330
        bw, bh = 0.072, 0.072
        up_frame_parts = [
            # Back frame stiles & rails (-Z facing inside cabinet)
            _quad([x0 + bw, y0u, z_bk], [x0, y0u, z_bk], [x0, y1u, z_bk], [x0 + bw, y1u, z_bk], [0, 0, -1], WOOD_UV),
            _quad([x1, y0u, z_bk], [x1 - bw, y0u, z_bk], [x1 - bw, y1u, z_bk], [x1, y1u, z_bk], [0, 0, -1], WOOD_UV),
            _quad([x1 - bw, y0u, z_bk], [x0 + bw, y0u, z_bk], [x0 + bw, y0u + bh, z_bk], [x1 - bw, y0u + bh, z_bk], [0, 0, -1], WOOD_UV),
            _quad([x1 - bw, y1u - bh, z_bk], [x0 + bw, y1u - bh, z_bk], [x0 + bw, y1u, z_bk], [x1 - bw, y1u, z_bk], [0, 0, -1], WOOD_UV),
            # 4 outer rim edges
            _quad([x0, y0u, z_bk], [x0, y0u, z_fr], [x0, y1u, z_fr], [x0, y1u, z_bk], [-1, 0, 0], WOOD_UV),
            _quad([x1, y0u, z_fr], [x1, y0u, z_bk], [x1, y1u, z_bk], [x1, y1u, z_fr], [1, 0, 0], WOOD_UV),
            _quad([x0, y1u, z_bk], [x0, y1u, z_fr], [x1, y1u, z_fr], [x1, y1u, z_bk], [0, 1, 0], WOOD_UV),
            _quad([x0, y0u, z_fr], [x0, y0u, z_bk], [x1, y0u, z_bk], [x1, y0u, z_fr], [0, -1, 0], WOOD_UV),
        ]
        for bv, bn, buv, bt in up_frame_parts:
            chunks.setdefault("KitchenFurniture", []).append((
                xform_pts(bv, asrc_up, sc_up, -90.0, adst_up),
                xform_nrm(bn, sc_up, -90.0), buv, bt
            ))
        gm = (tc1[:, 2] < -2.0) & (tc1[:, 0] >= x0) & (tc1[:, 0] <= x1)
        ch_g = extract_mesh_tris(m8053, 1, gm, asrc_up, sc_up, -90.0, adst_up)
        if ch_g is not None:
            chunks.setdefault("KitchenFurniture Glass", []).append(ch_g)
            # Add reversed back-side glass face so glass is visible from inside the door too
            gp, gn, guv, gt = ch_g
            chunks["KitchenFurniture Glass"].append((gp.copy(), -gn.copy(), guv.copy(), gt[:, [0, 2, 1]].copy()))
        D.add_door(dname, chunks, to_up([hx, 1.912, -2.33]), (0.0, 1.0, 0.0), odeg)

    # East-North floor items below Siffertavla_1
    B.add_group(s21, "East_VegTumb", [8228],
                rot_deg=0, scale=S, anchor_src=(10.11, 0.0, -0.25), anchor_dst=(19.57, Y_FLOOR, 9.65),
                custom_colliders=flat_counter_col("East_VegTumb", 15.18), plan_color=(160, 240, 120))
    # Image 3 fix: Move blue basket box onto top of East_VegTumb so Fridge_DoorDown NEVER clips it!
    B.add_group(s21, "East_BasketBox", [8229],
                rot_deg=0, scale=1.45, anchor_src=(9.95, 0.0, -0.78), anchor_dst=(18.96, 15.19, 9.65),
                add_collider=True, plan_color=(240, 200, 120))

    # =========================================================================
    # 5. NORTH WALL: INTERACTIVE HOLLOW MILA FRIDGE (SOLID SHELVES + BLOCKS PLAYER ENTRY!)
    #    + TUMBWINDOW + WALLCLOCK
    # =========================================================================
    asrc_fr = np.array([10.29, 0.0, -1.40], dtype=np.float64)
    adst_fr = np.array([17.35, Y_FLOOR, 13.90], dtype=np.float64)

    def to_fr(pt):
        return xform_pts(np.asarray([pt], dtype=np.float64), asrc_fr, sc_uni, -90.0, adst_fr)[0]

    B.add_group(s21, "North_Fridge_Body", [8002],
                rot_deg=-90, scale=S, anchor_src=asrc_fr, anchor_dst=adst_fr,
                add_collider=False, plan_color=(120, 175, 255))
    # SOLID Normalized Hollow Fridge BoxColliders (items sit firmly on shelves; player CANNOT enter!)
    B.add_box_col("Fridge_Back",    to_fr([10.22, 0.00, -1.80]), to_fr([10.29, 2.05, -1.00]))
    B.add_box_col("Fridge_East",    to_fr([9.70,  0.00, -1.80]), to_fr([10.29, 2.05, -1.73]))
    B.add_box_col("Fridge_West",    to_fr([9.70,  0.00, -1.06]), to_fr([10.29, 2.05, -1.00]))
    B.add_box_col("Fridge_Top",     to_fr([9.70,  1.99, -1.80]), to_fr([10.29, 2.05, -1.00]))
    B.add_box_col("Fridge_MidDiv",  to_fr([9.70,  1.33, -1.80]), to_fr([10.29, 1.40, -1.00]))
    B.add_box_col("Fridge_Bottom",  to_fr([9.70,  0.00, -1.80]), to_fr([10.29, 0.56, -1.00]))
    B.add_box_col("Fridge_Shelf1",  to_fr([9.75,  0.80, -1.75]), to_fr([10.26, 0.845, -1.05]))
    B.add_box_col("Fridge_Shelf2",  to_fr([9.75,  1.04, -1.75]), to_fr([10.26, 1.078, -1.05]))
    B.add_box_col("Fridge_Freezer", to_fr([9.73,  1.56, -1.75]), to_fr([10.26, 1.604, -1.05]))

    fr_up_chunks = {}
    for rid_m in (7979, 8195, 8105, 8185, 8261, 8003, 8106, 8236):
        mm = s21.mesh(rid_m)
        for si, tris in enumerate(mm["subs"]):
            ch = extract_mesh_tris(mm, si, np.arange(len(tris)), asrc_fr, sc_uni, -90.0, adst_fr)
            fr_up_chunks.setdefault(mm["mats"][si], []).append(ch)
    D.add_door("Fridge_DoorUp", fr_up_chunks, to_fr([9.687, 1.372, -1.770]), (0.0, 1.0, 0.0), -100.0)

    fr_dn_chunks = {"Fridge": [extract_mesh_tris(m8021, 0, np.arange(len(m8021["subs"][0])), asrc_fr, sc_uni, -90.0, adst_fr)]}
    D.add_door("Fridge_DoorDown", fr_dn_chunks, to_fr([9.687, 0.020, -1.770]), (0.0, 1.0, 0.0), -100.0)

    def add_split_kitchen_tumb(label, rid, extra_rids, rot_deg, anchor_src, anchor_dst, top_y, plan_color):
        mat_name, static_m, _ = get_split_furniture(s21, rid)
        asrc = np.asarray(anchor_src, dtype=np.float64)
        adst = np.asarray(anchor_dst, dtype=np.float64)
        tris = static_m["subs"][0]
        used = np.unique(tris.flatten())
        remap = np.full(len(static_m["verts"]), -1, dtype=np.int64)
        remap[used] = np.arange(len(used), dtype=np.int64)
        pos = xform_pts(static_m["verts"][used], asrc, sc_uni, rot_deg, adst)
        nrm = xform_nrm(static_m["nrm"][used], sc_uni, rot_deg)
        B.add_chunk(mat_name, pos, nrm, static_m["uv"][used].copy(), remap[tris])
        lo, hi = pos.min(0), pos.max(0)
        B.footprints.append((label, lo, hi, plan_color))
        if extra_rids:
            B.add_group(s21, label + "_Decor", extra_rids, rot_deg=rot_deg, scale=S,
                        anchor_src=anchor_src, anchor_dst=anchor_dst, add_collider=False, plan_color=plan_color)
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
            pw = xform_pts(corners, asrc, sc_uni, rot_deg, adst)
            return pw.min(0), pw.max(0)

        top_lo = slo.copy()
        top_lo[1] = max(slo[1], shi[1] - 0.04)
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

    add_split_kitchen_tumb("North_TumbWindow", 8217, [7899, 8198, 8257, 8254],
                           rot_deg=-90, anchor_src=(10.26, 0.0, 3.05), anchor_dst=(15.15, Y_FLOOR, 13.90),
                           top_y=15.20, plan_color=(255, 165, 230))
    B.add_group(s21, "North_WallClock", [8206, 8191, 8212, 8220],
                rot_deg=-90, scale=S, anchor_src=(10.30, 2.51, 1.46), anchor_dst=(15.15, 17.85, 13.92),
                add_collider=False, plan_color=(255, 230, 120))

    # =========================================================================
    # 6. SOUTH PENINSULA COUNTER — SHIFTED WEST (-0.55u to X=13.45) SO OVEN DOOR NEVER CLIPS!
    #    4 INTERACTIVE DOORS AT ±70 DEG + SOLID HOLLOW COLLIDERS
    # =========================================================================
    asrc_sp = np.array([8.42, 0.0, -0.63], dtype=np.float64)
    adst_sp = np.array([13.45, Y_FLOOR, -1.45], dtype=np.float64)  # East end = 15.63 -> 0.26u clear of open Oven Door (15.89)!

    def to_sp(pt):
        return xform_pts(np.asarray([pt], dtype=np.float64), asrc_sp, sc_uni, 0.0, adst_sp)[0]

    def south_pen_body_filter(tc, tv, mn, tuv):
        in_sp = tc[:, 2] > -0.90
        vmin_y, vmax_y = tv[:, :, 1].min(1), tv[:, :, 1].max(1)
        is_door_zone = (tc[:, 2] > -0.080) & (tc[:, 0] >= 7.42) & (tc[:, 0] <= 9.42) & (vmin_y >= 0.065) & (vmax_y <= 0.725)
        return in_sp & (~is_door_zone)

    B.add_group(s21, "South_PeninsulaCounter", [8053],
                rot_deg=0, scale=S, anchor_src=asrc_sp, anchor_dst=adst_sp,
                tri_filter=south_pen_body_filter, add_collider=False, plan_color=(100, 225, 165))
    sp_cav = []
    sp_cav.extend(_recess_cavity(7.43, 0.08, -0.58, 8.41, 0.71, -0.072, WOOD_UV, open_side="+Z", shelf_ys=(0.42,)))
    sp_cav.extend(_recess_cavity(8.43, 0.08, -0.58, 9.41, 0.71, -0.072, WOOD_UV, open_side="+Z", shelf_ys=(0.42,)))
    # Image 4 fix: SOLID 6-face wooden bottom floor slab down to Y=0.00 (ZERO see-through bottom slit!)
    sp_cav.extend(_box_mesh(7.420, 0.000, -0.600, 9.420, 0.082, -0.055, WOOD_UV))
    B.add_raw_parts("KitchenFurniture", sp_cav, rot_deg=0, scale=S, anchor_src=asrc_sp, anchor_dst=adst_sp)

    # SOLID Hollow BoxColliders for South Peninsula (countertop + shelves solid, front +Z open!)
    B.add_box_col("SouthPen_Top",    to_sp([7.37, 0.71, -0.63]), to_sp([9.47, 0.93,  0.05]))
    B.add_box_col("SouthPen_Back",   to_sp([7.37, 0.00, -0.63]), to_sp([9.47, 0.72, -0.56]))
    B.add_box_col("SouthPen_Bottom", to_sp([7.37, 0.00, -0.60]), to_sp([9.47, 0.09, -0.06]))
    B.add_box_col("SouthPen_Shelf",  to_sp([7.43, 0.39, -0.58]), to_sp([9.41, 0.43, -0.08]))
    B.add_box_col("SouthPen_West",   to_sp([7.37, 0.08, -0.60]), to_sp([7.44, 0.72, -0.06]))
    B.add_box_col("SouthPen_Mid",    to_sp([8.40, 0.08, -0.60]), to_sp([8.44, 0.72, -0.06]))
    B.add_box_col("SouthPen_East",   to_sp([9.40, 0.08, -0.60]), to_sp([9.47, 0.72, -0.06]))

    # 4 Interactive South Peninsula Doors at ±70 deg (Image 3 fix!)
    is_sp_door_base = (tc0[:, 2] > -0.075) & (tc0[:, 2] < 0.01) & (vmin0_y >= 0.070) & (vmax0_y <= 0.720)
    for dname, x0, x1, hx, odeg in (
        ("South_Door1", 7.434, 7.922, 7.434, -70.0),
        ("South_Door2", 7.924, 8.411, 8.411, +70.0),
        ("South_Door3", 8.429, 8.917, 8.429, -70.0),
        ("South_Door4", 8.919, 9.407, 9.407, +70.0),
    ):
        dmask = is_sp_door_base & (vmin0_x >= x0 - 0.010) & (vmax0_x <= x1 + 0.010)
        ch = extract_mesh_tris(m8053, 0, dmask, asrc_sp, sc_uni, 0.0, adst_sp)
        y0s, y1s = 0.079, 0.712
        z_bk, z_fr = -0.070, -0.048
        sp_back_parts = [
            _quad([x1, y0s, z_bk], [x0, y0s, z_bk], [x0, y1s, z_bk], [x1, y1s, z_bk], [0, 0, -1], WOOD_UV),
            _quad([x0, y0s, z_bk], [x0, y0s, z_fr], [x0, y1s, z_fr], [x0, y1s, z_bk], [-1, 0, 0], WOOD_UV),
            _quad([x1, y0s, z_fr], [x1, y0s, z_bk], [x1, y1s, z_bk], [x1, y1s, z_fr], [1, 0, 0], WOOD_UV),
            _quad([x0, y1s, z_bk], [x0, y1s, z_fr], [x1, y1s, z_fr], [x1, y1s, z_bk], [0, 1, 0], WOOD_UV),
            _quad([x0, y0s, z_fr], [x0, y0s, z_bk], [x1, y0s, z_bk], [x1, y0s, z_fr], [0, -1, 0], WOOD_UV),
        ]
        klist = [ch]
        for bv, bn, buv, bt in sp_back_parts:
            klist.append((xform_pts(bv, asrc_sp, sc_uni, 0.0, adst_sp), xform_nrm(bn, sc_uni, 0.0), buv, bt))
        chunks = {"KitchenFurniture": klist}
        D.add_door(dname, chunks, to_sp([hx, 0.079, -0.048]), (0.0, 1.0, 0.0), odeg)

    B.add_group(s21, "South_Counter_AppleBooks", [8210, 7956, 7947, 7937, 7959],
                rot_deg=0, scale=S, anchor_src=asrc_sp, anchor_dst=adst_sp,
                add_collider=False, plan_color=(255, 140, 140))
    B.add_group(s21, "South_TrashBox", [8221, 8225],
                rot_deg=-90, scale=S, anchor_src=(7.205, 0.0, -0.53), anchor_dst=(19.55, Y_FLOOR, 11.95),
                add_collider=True, plan_color=(210, 210, 110))
    B.add_group(s21, "South_WallShelf_Ivy", [8224, 8232, 8201],
                rot_deg=180, scale=S, anchor_src=(6.26, 1.94, 6.02), anchor_dst=(13.45, 17.80, -1.43),
                add_collider=False, plan_color=(120, 240, 140))
    # Split SW_BigPlant2 (rid 8205): keep ONLY ceramic pot (sub0 largest bottom comp) in static decor,
    # export plant foliage into miside-kitchen-plant-foliage.bin so La Peace mode can swap it cleanly for Sweet Flower!
    P = KitchenBuilder()
    m8205 = s21.mesh(8205)
    t8205_0 = m8205["subs"][0]
    comps8205 = connected_components(m8205["verts"], t8205_0)
    # Identify pot component by lowest min-Y (rests on floor Y~0) and largest triangle count near base
    pot8205_ci = min(range(len(comps8205)), key=lambda ci: (round(float(m8205["verts"][t8205_0[comps8205[ci]]][:, :, 1].min()), 3), -len(comps8205[ci])))
    pot8205_idx = comps8205[pot8205_ci]
    stem8205_idx = np.concatenate([comps8205[ci] for ci in range(len(comps8205)) if ci != pot8205_ci]) if len(comps8205) > 1 else np.array([], dtype=np.int64)
    asrc_p1 = np.array([9.76, 0.0, 3.52], dtype=np.float64)
    adst_p1 = np.array([6.46, Y_FLOOR, -1.42], dtype=np.float64)
    sc_p1 = np.array([1.65, 1.65, 1.65], dtype=np.float64)
    ch_pot1 = extract_mesh_tris(m8205, 0, pot8205_idx, asrc_p1, sc_p1, 0.0, adst_p1)
    B.add_chunk(m8205["mats"][0], *ch_pot1)
    p1_lo, p1_hi = ch_pot1[0].min(0), ch_pot1[0].max(0)
    B.footprints.append(("SW_BigPlant2_Pot", p1_lo, p1_hi, (80, 220, 100)))
    B.add_box_col("SW_BigPlant2_Pot", p1_lo, p1_hi)
    print(f"  SW_BigPlant2_Pot (comp {pot8205_ci}, {len(pot8205_idx)} tris): lo={p1_lo.round(3)} hi={p1_hi.round(3)}")
    if len(stem8205_idx) > 0:
        P.add_chunk(m8205["mats"][0], *extract_mesh_tris(m8205, 0, stem8205_idx, asrc_p1, sc_p1, 0.0, adst_p1))
    for si in range(1, len(m8205["subs"])):
        ch_l = extract_mesh_tris(m8205, si, np.arange(len(m8205["subs"][si])), asrc_p1, sc_p1, 0.0, adst_p1)
        if ch_l is not None:
            P.add_chunk(m8205["mats"][si], *ch_l)

    # =========================================================================
    # 7. WEST WALL (CLEAN SPACING + 7 KNOCKABLE BOOKS)
    # =========================================================================
    add_split_kitchen_tumb("West_KitchenTumb", 8193, [8192, 7926, 7929],
                           rot_deg=0, anchor_src=(5.30, 0.0, 3.105), anchor_dst=(6.43, Y_FLOOR, 5.40),
                           top_y=15.35, plan_color=(255, 160, 200))
    # Stool 8213 stays static in decor; Plant 8223 splits ceramic pot (static) vs foliage (swappable in La Peace)!
    B.add_group(s21, "West_Stool2", [8213],
                rot_deg=0, scale=S, anchor_src=(5.51, 0.0, 5.51), anchor_dst=(6.46, Y_FLOOR, 7.65),
                add_collider=True, plan_color=(140, 230, 150))
    m8223 = s21.mesh(8223)
    t8223_0 = m8223["subs"][0]
    comps8223 = connected_components(m8223["verts"], t8223_0)
    pot8223_ci = min(range(len(comps8223)), key=lambda ci: (round(float(m8223["verts"][t8223_0[comps8223[ci]]][:, :, 1].min()), 3), -len(comps8223[ci])))
    pot8223_idx = comps8223[pot8223_ci]
    stem8223_idx = np.concatenate([comps8223[ci] for ci in range(len(comps8223)) if ci != pot8223_ci]) if len(comps8223) > 1 else np.array([], dtype=np.int64)
    asrc_p2 = np.array([5.51, 0.0, 5.51], dtype=np.float64)
    adst_p2 = np.array([6.46, Y_FLOOR, 7.65], dtype=np.float64)
    ch_pot2 = extract_mesh_tris(m8223, 0, pot8223_idx, asrc_p2, sc_uni, 0.0, adst_p2)
    B.add_chunk(m8223["mats"][0], *ch_pot2)
    p2_lo, p2_hi = ch_pot2[0].min(0), ch_pot2[0].max(0)
    B.add_box_col("West_Stool2_Pot", p2_lo, p2_hi)
    print(f"  West_Stool2_Pot (comp {pot8223_ci}, {len(pot8223_idx)} tris): lo={p2_lo.round(3)} hi={p2_hi.round(3)}")
    if len(stem8223_idx) > 0:
        P.add_chunk(m8223["mats"][0], *extract_mesh_tris(m8223, 0, stem8223_idx, asrc_p2, sc_uni, 0.0, adst_p2))
    for si in range(1, len(m8223["subs"])):
        ch_l = extract_mesh_tris(m8223, si, np.arange(len(m8223["subs"][si])), asrc_p2, sc_uni, 0.0, adst_p2)
        if ch_l is not None:
            P.add_chunk(m8223["mats"][si], *ch_l)
    B.add_group(s21, "West_Stool1", [8186],
                rot_deg=0, scale=S, anchor_src=(9.74, 0.0, 0.335), anchor_dst=(6.46, Y_FLOOR, 2.55),
                add_collider=True, plan_color=(230, 190, 150))
    B.add_group(s21, "West_WallShelf1", [8197, 8189],
                rot_deg=0, scale=S, anchor_src=(5.30, 1.94, 5.20), anchor_dst=(6.43, 17.55, 2.35),
                add_collider=False, plan_color=(210, 180, 140))
    B.add_group(s21, "West_KitchenPictures", [8208, 8060, 8289],
                rot_deg=0, scale=1.70, anchor_src=(5.30, 1.85, 3.05), anchor_dst=(6.43, 17.55, 6.05),
                tri_filter=lambda tc, tv, mn, tuv: tc[:, 2] > 1.2,
                add_collider=False, plan_color=(255, 220, 160))

    # =========================================================================
    # 8. COZY KITCHEN RUGS (Walkable thin 0.04u BoxColliders)
    # =========================================================================
    B.add_group(s21, "Rug_EastSink", [8207],
                rot_deg=-90, scale=2.05, anchor_src=(6.36, 0.0, -1.345), anchor_dst=(16.10, Y_FLOOR + 0.004, 5.80),
                custom_colliders=carpet_col("Kitchen_Rug_East"), plan_color=(255, 130, 190))
    B.add_group(s21, "Rug_WestSideboard", [8230],
                rot_deg=0, scale=1.95, anchor_src=(6.265, 0.0, 3.00), anchor_dst=(8.45, Y_FLOOR + 0.004, 5.40),
                custom_colliders=carpet_col("Kitchen_Rug_West"), plan_color=(255, 130, 190))

    B.write(BUILD / "miside-kitchen-decor.bin", magic=b"MIKDEC01")
    P.write(BUILD / "miside-kitchen-plant-foliage.bin", magic=b"MIKPLT01")
    D.write(BUILD / "miside-kitchen-doors.bin")
    export_kitchen_books(s21)
    draw_blueprint(B)


if __name__ == "__main__":
    main()
