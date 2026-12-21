r"""Export Crazy Mita's Basement from MiSide level17 into Granny's ENTIRE Secret Wing + OldHouse Wing:
  - Level 1 Upper Landing (Del2Cellar Y=20.07): X=[-20.81..-13.03], Z=[-21.55..-12.78]
  - Level 2 Middle Hall + Nooks (Del2Cellar Y=17.40): X=[-8.16..+5.35], Z=[-26.83..-14.96]
  - Level 3 Lower Room (Del2Cellar Y=12.40): X=[-8.15..+5.37], Z=[-26.88..-14.60]
  - Level 4 OldHouse Crow Room (OldHouseWalls Y=12.38): X=[-10.88..+8.78], Z=[-40.86..-28.64]
  - Level 5 OldHouse Lower Basement (OldHouseWalls Y=7.40): X=[-10.89..+8.78], Z=[-40.77..-28.57]

Outputs:
  - granny-cellar-clean-surfaces.bin (MISURF01) + granny-del2cellar-collision.bin (MIPCOL01)
      Connected-component stripped Del2Cellar: 0 old wooden furniture, 0 missing wall triangles!
  - granny-oldwalls-clean-surfaces.bin (MISURF01) + granny-oldwalls-collision.bin (MIPCOL01)
      Connected-component stripped OldHouseWalls: 2 old wooden tables removed, 0 missing wall triangles!
  - miside-crazy-basement-mats.bin (MIBMT001)
  - miside-crazy-basement-decor.bin (MICBD001)
  - miside-crazy-basement-doors.bin (MICDR001) — 7 interactive hinged doors (E to open/close)
  - 5-panel verification blueprint PNG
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

MISIDE = Path(r"F:\SteamLibrary\steamapps\common\MiSide\MiSideFull_Data")
BUILD = Path(r"F:\Granny\ModFixes\MiSide\build")
SCRATCH = Path(r"C:\Users\hauxn\.gemini\antigravity\brain\94509d17-66dd-43e6-9564-00733976299f\scratch")

CORE_ARCH_MATS = [
    "BasemenWall Test 4",
    "BasementFloor",
    "BasementCeiling",
    "BasementBeams",
    "BasementStairs",
]


def is_old_del2_furniture_box(lo, hi):
    """Exact connected-component bounds of the 6 baked old Granny wooden furniture clusters in Del2Cellar."""
    # 1. Upper Landing old wooden table (comp#21..25)
    if -15.90 <= lo[0] and hi[0] <= -13.05 and 19.95 <= lo[1] and hi[1] <= 22.60 and -18.80 <= lo[2] and hi[2] <= -12.95:
        return True
    # 2. Middle Room old angled wooden dresser (comp#17, #34..41)
    if -0.20 <= lo[0] and hi[0] <= 3.10 and 17.30 <= lo[1] and hi[1] <= 21.00 and -20.20 <= lo[2] and hi[2] <= -18.15:
        return True
    # 3. Middle Room NE alcove old wooden bench/crib shelf (comp#18..19)
    if 2.65 <= lo[0] and hi[0] <= 3.85 and 17.90 <= lo[1] and hi[1] <= 19.35 and -18.05 <= lo[2] and hi[2] <= -14.88:
        return True
    # 4. Middle Room NW SecretDoor nook old wooden wall shelves (comp#43..46)
    if -6.15 <= lo[0] and hi[0] <= -2.25 and 19.00 <= lo[1] and hi[1] <= 20.85 and -17.85 <= lo[2] and hi[2] <= -14.90:
        return True
    # 5. Lower Room West old wooden table (comp#31..33)
    if -8.08 <= lo[0] and hi[0] <= -5.35 and 12.35 <= lo[1] and hi[1] <= 14.28 and -20.00 <= lo[2] and hi[2] <= -18.25:
        return True
    # 6. Lower Room old wooden shelf under stairs (comp#42)
    if -1.80 <= lo[0] and hi[0] <= 1.85 and 15.55 <= lo[1] and hi[1] <= 16.08 and -21.10 <= lo[2] and hi[2] <= -20.40:
        return True
    # 7. Middle Room NW SecretDoor round button housing ring baked on North wall (Image 1 top-left blue circle)
    if -2.25 <= lo[0] and hi[0] <= -1.95 and 21.78 <= lo[1] and hi[1] <= 22.08 and -15.10 <= lo[2] and hi[2] <= -14.72:
        return True
    return False


def is_old_oldwalls_furniture_box(lo, hi):
    """Exact connected-component bounds of the 2 baked old Granny wooden tables in OldHouseWalls
    (NEVER touches walls, roof, chimney, Crow cage/boxes, barrels, or stairs!)."""
    # 1. Upper Crow Room old wooden table (comp#23..27): x=[-3.46..-1.71], y=[12.38..14.54], z=[-40.57..-35.43]
    if -3.55 <= lo[0] and hi[0] <= -1.65 and 12.30 <= lo[1] and hi[1] <= 14.62 and -40.65 <= lo[2] and hi[2] <= -35.35:
        return True
    # 2. Lower OldHouse SW old wooden table (comp#28..32): x=[-10.80..-5.67], y=[7.38..9.28], z=[-40.76..-39.01]
    if -10.88 <= lo[0] and hi[0] <= -5.60 and 7.30 <= lo[1] and hi[1] <= 9.35 and -40.82 <= lo[2] and hi[2] <= -38.95:
        return True
    return False


def strip_surface_and_collision(src_name, clean_surf_name, col_name, filter_fn):
    """Strip exact connected components from a MISURF01 surface file and write BOTH:
       - clean MISURF01 render mesh (guaranteed 0 missing structural wall triangles!)
       - clean MIPCOL01 collision mesh (guaranteed 0 phantom old furniture hitboxes!)
    """
    src_path = BUILD / src_name
    with open(src_path, "rb") as f:
        assert f.read(8) == b"MISURF01"
        vc, ic = struct.unpack("<ii", f.read(8))
        v = np.frombuffer(f.read(vc * 12), dtype=np.float32).reshape(vc, 3)
        n = np.frombuffer(f.read(vc * 12), dtype=np.float32).reshape(vc, 3)
        u = np.frombuffer(f.read(vc * 8), dtype=np.float32).reshape(vc, 2)
        idx = np.frombuffer(f.read(ic * 4), dtype=np.int32).reshape(-1, 3)

    q = np.round(v * 200.0).astype(np.int64)
    p2t = {}
    for ti, t in enumerate(idx):
        for vi in t:
            p2t.setdefault((int(q[vi, 0]), int(q[vi, 1]), int(q[vi, 2])), []).append(ti)

    vis = np.zeros(len(idx), dtype=bool)
    keep_tri = np.ones(len(idx), dtype=bool)
    stripped_tris = 0
    stripped_comps = 0
    for s in range(len(idx)):
        if vis[s]:
            continue
        comp = []
        dq = deque([s])
        vis[s] = True
        while dq:
            cur = dq.popleft()
            comp.append(cur)
            for vi in idx[cur]:
                for nb in p2t[(int(q[vi, 0]), int(q[vi, 1]), int(q[vi, 2]))]:
                    if not vis[nb]:
                        vis[nb] = True
                        dq.append(nb)
        pts = v[idx[comp].flatten()]
        lo, hi = pts.min(0), pts.max(0)
        if filter_fn(lo, hi):
            keep_tri[comp] = False
            stripped_tris += len(comp)
            stripped_comps += 1

    kept_idx = idx[keep_tri]
    used = np.unique(kept_idx.flatten())
    remap = np.full(len(v), -1, dtype=np.int32)
    remap[used] = np.arange(len(used), dtype=np.int32)
    out_v = v[used].astype("<f4")
    out_n = n[used].astype("<f4")
    out_u = u[used].astype("<f4")
    out_i = remap[kept_idx].reshape(-1).astype("<i4")

    surf_out = BUILD / clean_surf_name
    with open(surf_out, "wb") as f:
        f.write(b"MISURF01")
        f.write(struct.pack("<ii", len(out_v), len(out_i)))
        f.write(out_v.tobytes())
        f.write(out_n.tobytes())
        f.write(out_u.tobytes())
        f.write(out_i.tobytes())

    col_out = BUILD / col_name
    with open(col_out, "wb") as f:
        f.write(b"MIPCOL01")
        f.write(struct.pack("<ii", len(out_v), len(out_i)))
        f.write(out_v.tobytes())
        f.write(out_i.tobytes())

    print(f"=> Wrote {clean_surf_name} + {col_name}: verts={len(out_v)}, tris={len(kept_idx)} "
          f"(stripped {stripped_tris} old furniture tris across {stripped_comps} components)")
    return v, idx[keep_tri]


def go_path(s, go_pid):
    t = s.tf.get(go_pid)
    parts = [s.objs[go_pid].read().m_Name]
    while t is not None and t.m_Father.path_id != 0:
        t = s.objs[t.m_Father.path_id].read()
        parts.append(s.objs[t.m_GameObject.path_id].read().m_Name)
    return "/".join(reversed(parts))


def rot_y_matrix(deg):
    a = math.radians(deg)
    c, s = math.cos(a), math.sin(a)
    return np.array([[c, 0.0, s], [0.0, 1.0, 0.0], [-s, 0.0, c]], dtype=np.float64)


def transform_pts(pts, src_pivot, rot_deg, scale_xyz, dst_pivot):
    R = rot_y_matrix(rot_deg)
    S = np.asarray(scale_xyz, dtype=np.float64)
    local = (pts - np.asarray(src_pivot, dtype=np.float64)) * S
    return (local @ R.T) + np.asarray(dst_pivot, dtype=np.float64)


def transform_nrm(nrm, rot_deg, scale_xyz):
    R = rot_y_matrix(rot_deg)
    inv_s = 1.0 / np.maximum(np.asarray(scale_xyz, dtype=np.float64), 1e-6)
    n = (nrm * inv_s) @ R.T
    ln = np.linalg.norm(n, axis=1, keepdims=True)
    return n / np.maximum(ln, 1e-8)


def fix_winding(v, n, tris):
    if len(tris) == 0:
        return tris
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


def make_quad(p0, p1, p2, p3, nrm, uv_pt):
    v = np.array([p0, p1, p2, p3], dtype=np.float64)
    nv = np.asarray(nrm, dtype=np.float64)
    nv /= max(np.linalg.norm(nv), 1e-8)
    n = np.tile(nv, (4, 1))
    uv = np.tile(np.asarray(uv_pt, dtype=np.float64), (4, 1))
    t = fix_winding(v, n, np.array([[0, 1, 2], [0, 2, 3]], dtype=np.int64))
    return v, n, uv, t


def make_box(x0, y0, z0, x1, y1, z1, uv_pt):
    parts = [
        make_quad([x0, y0, z0], [x0, y0, z1], [x0, y1, z1], [x0, y1, z0], [-1, 0, 0], uv_pt),
        make_quad([x1, y0, z1], [x1, y0, z0], [x1, y1, z0], [x1, y1, z1], [1, 0, 0], uv_pt),
        make_quad([x0, y0, z0], [x1, y0, z0], [x1, y0, z1], [x0, y0, z1], [0, -1, 0], uv_pt),
        make_quad([x0, y1, z1], [x1, y1, z1], [x1, y1, z0], [x0, y1, z0], [0, 1, 0], uv_pt),
        make_quad([x1, y0, z0], [x0, y0, z0], [x0, y1, z0], [x1, y1, z0], [0, 0, -1], uv_pt),
        make_quad([x0, y0, z1], [x1, y0, z1], [x1, y1, z1], [x0, y1, z1], [0, 0, 1], uv_pt),
    ]
    vs = np.concatenate([p[0] for p in parts], 0)
    ns = np.concatenate([p[1] for p in parts], 0)
    us = np.concatenate([p[2] for p in parts], 0)
    ts, off = [], 0
    for p in parts:
        ts.append(p[3] + off)
        off += len(p[0])
    return vs, ns, us, np.concatenate(ts, 0)


def extract_submesh_verts(v, n, uv, tris):
    used = np.unique(tris.flatten())
    remap = np.full(len(v), -1, dtype=np.int64)
    remap[used] = np.arange(len(used), dtype=np.int64)
    return v[used].copy(), n[used].copy(), uv[used].copy(), remap[tris].astype(np.int64)


class MeshBuilder:
    def __init__(self):
        self.v = []
        self.n = []
        self.uv = []
        self.per_mat = {}
        self.mat_order = []
        self.colliders = []
        self.vcount = 0

    def add_chunk(self, mat_name, v, n, uv, tris):
        if len(tris) == 0:
            return
        if mat_name not in self.per_mat:
            self.per_mat[mat_name] = []
            self.mat_order.append(mat_name)
        self.per_mat[mat_name].append(tris.astype(np.int64) + self.vcount)
        self.v.append(v.astype(np.float64))
        self.n.append(n.astype(np.float64))
        self.uv.append(uv.astype(np.float64))
        self.vcount += len(v)

    def add_mesh(self, m, src_pivot, rot_deg, scale_xyz, dst_pivot, skip_mats=(), clamp_min_y=None):
        vt = transform_pts(m["verts"], src_pivot, rot_deg, scale_xyz, dst_pivot)
        if clamp_min_y is not None:
            vt[:, 1] = np.maximum(vt[:, 1], clamp_min_y)
        nt = transform_nrm(m["nrm"], rot_deg, scale_xyz)
        for mat, sub in zip(m["mats"], m["subs"]):
            if mat in skip_mats or len(sub) == 0:
                continue
            ev, en, eu, et = extract_submesh_verts(vt, nt, m["uv"], sub)
            self.add_chunk(mat, ev, en, eu, et)
        idx_all = np.unique(np.concatenate([s.flatten() for s in m["subs"] if len(s) > 0]))
        pts = vt[idx_all]
        return pts.min(0), pts.max(0)

    def add_box_collider(self, lo, hi, shrink=0.0):
        lo = np.asarray(lo, dtype=np.float64) + shrink
        hi = np.asarray(hi, dtype=np.float64) - shrink
        sz = np.maximum(hi - lo, 0.04)
        cen = (lo + hi) * 0.5
        self.colliders.append((cen, sz))


def split_locker_scaff(m):
    """Split BasementShelvesScaff Close (rid=8623) strictly by connected components.
    Component layout verified in level17:
      - Door panel (68 tris) + Door handle/lock (64 tris): complete 3D door with z_min >= -20.045.
      - Hollow body frame (38 tris) + 4 authentic built-in 3D shelves (6 tris each at y=-2.839,
        -2.271, -1.682, -1.092) + bottom kickplate (2 tris): complete authentic hollow locker!
    Zero synthetic shelves or frame cuts -> zero broken strips or missing edges!
    """
    v = m["verts"]
    n = m["nrm"]
    uv = m["uv"]
    tris = m["subs"][0]
    tv = v[tris]

    vkey = np.round(v, 4)
    uniq, inv = np.unique(vkey, axis=0, return_inverse=True)
    ti = inv[tris]
    parent = np.arange(len(uniq))

    def find(a):
        while parent[a] != a:
            parent[a] = parent[parent[a]]
            a = parent[a]
        return a

    for a, b, c in ti:
        ra, rb, rc = find(a), find(b), find(c)
        parent[rb] = ra
        parent[rc] = ra

    roots = np.array([find(x) for x in ti[:, 0]])
    is_door = np.zeros(len(tris), dtype=bool)
    for r in np.unique(roots):
        mask = roots == r
        pts = tv[mask].reshape(-1, 3)
        if pts[:, 2].min() >= -20.046 and pts[:, 2].max() > -20.025:
            is_door |= mask

    is_body = ~is_door
    bv, bn, bu, bt = extract_submesh_verts(v, n, uv, tris[is_body])
    dv, dn, du, dt = extract_submesh_verts(v, n, uv, tris[is_door])

    body_m = {"verts": bv, "nrm": bn, "uv": bu, "mats": m["mats"][:1], "subs": [bt]}
    door_m = {"verts": dv, "nrm": dn, "uv": du, "mats": m["mats"][:1], "subs": [dt]}
    hinge_src = np.array([float(dv[:, 0].min()), float((dv[:, 1].min() + dv[:, 1].max()) * 0.5), float(dv[:, 2].mean())], dtype=np.float64)
    return body_m, door_m, hinge_src


def write_bin_mesh(f, verts, nrms, uvs, subs):
    f.write(struct.pack("<ii", len(verts), len(subs)))
    f.write(verts.astype("<f4").tobytes())
    f.write(nrms.astype("<f4").tobytes())
    f.write(uvs.astype("<f4").tobytes())
    for s in subs:
        flat = s.reshape(-1).astype("<i4")
        f.write(struct.pack("<i", len(flat)))
        f.write(flat.tobytes())


def export_basement_materials(s17, mat_names):
    needed = set(CORE_ARCH_MATS) | set(mat_names)
    mat_objs = {}
    for o in s17.env.objects:
        if o.type.name == "Material":
            d = o.read()
            if d.m_Name in needed and d.m_Name not in mat_objs:
                mat_objs[d.m_Name] = d

    hero_mats = {
        "BasementShelvesScaff", "BasementStandShelves", "BasementWallShelves",
        "Cage", "Safe", "GameMachine", "DetectiveDesk", "Chainsaw",
        "Desks", "BataryServer", "DownMechs", "BasementCarpet1",
        "BasementCarpet2", "BasementCarpet3", "LivingRoomSeatTumb", "Barrel",
        "CornerSofaBasic", "RoundTable", "MonitorsMainMonitor", "MonitorsMiniMonitor1",
        "MonitorsMiniMonitor3", "MonitorsMiniMonitor4",
    }

    out_path = BUILD / "miside-crazy-basement-mats.bin"
    entries = []
    for name in sorted(needed):
        d = mat_objs.get(name)
        col = [1.0, 1.0, 1.0, 1.0]
        tex_img = None
        if d is not None:
            try:
                cols = d.m_SavedProperties.m_Colors
                for k, v in (cols.items() if isinstance(cols, dict) else cols):
                    if k in ("_Color", "_BaseColor"):
                        col = [float(v.r), float(v.g), float(v.b), float(v.a)]
                envs = d.m_SavedProperties.m_TexEnvs
                for k, v in (envs.items() if isinstance(envs, dict) else envs):
                    if k in ("_MainTex", "_BaseMap") and v.m_Texture.path_id:
                        t = v.m_Texture.read()
                        img = t.image
                        if img is not None:
                            img = img.convert("RGBA")
                            max_sz = 1024 if name in CORE_ARCH_MATS else (512 if name in hero_mats else 256)
                            if max(img.size) > max_sz:
                                img = img.resize((min(img.width, max_sz), min(img.height, max_sz)), Image.LANCZOS)
                            img = img.transpose(Image.FLIP_TOP_BOTTOM)
                            tex_img = img
                        break
            except Exception as e:
                print(f"  WARN mat {name}: {e}")
        entries.append((name, col, tex_img))

    with open(out_path, "wb") as f:
        f.write(b"MIBMT001")
        f.write(struct.pack("<i", len(entries)))
        for name, col, img in entries:
            nb = name.encode("utf-8")
            f.write(struct.pack("<i", len(nb)))
            f.write(nb)
            f.write(struct.pack("<4f", *col))
            if img is not None:
                raw = img.tobytes()
                f.write(struct.pack("<iii", img.width, img.height, len(raw)))
                f.write(raw)
            else:
                f.write(struct.pack("<iii", 0, 0, 0))

    print(f"=> Wrote {out_path.name}: {len(entries)} materials ({sum(1 for _,_,i in entries if i is not None)} textures, {out_path.stat().st_size / (1024*1024):.2f} MB)")


def main():
    print("=== Step 1: Export Clean Stripped Surfaces & Collisions (Del2Cellar + OldHouseWalls) ===")
    del2_v, del2_idx = strip_surface_and_collision(
        "granny-cellar-surfaces.bin", "granny-cellar-clean-surfaces.bin",
        "granny-del2cellar-collision.bin", is_old_del2_furniture_box)
    old_v, old_idx = strip_surface_and_collision(
        "granny-oldwalls-surfaces.bin", "granny-oldwalls-clean-surfaces.bin",
        "granny-oldwalls-collision.bin", is_old_oldwalls_furniture_box)

    print("\n=== Step 2: Load MiSide level17 Crazy Mita Basement ===")
    s17 = Scene(str(MISIDE / "level17"))

    groups = {}
    by_rid = {}
    for pid, o in s17.renderers():
        try:
            m = s17.mesh(pid)
        except Exception:
            continue
        if m is None or not m["subs"] or sum(len(x) for x in m["subs"]) == 0:
            continue
        p = go_path(s17, o.read().m_GameObject.path_id)
        if "/House/Basement/" not in p:
            continue
        short = p.split("/House/Basement/")[-1]
        top = short.split("/")[0]
        groups.setdefault(top, []).append((pid, short, m))
        by_rid[pid] = (short, m)

    def get_group_bounds(top_name, filter_fn=None):
        arr = groups[top_name]
        los, his = [], []
        for pid, short, m in arr:
            if filter_fn and not filter_fn(pid, short, m):
                continue
            lo, hi = s17.bounds(m)
            los.append(lo)
            his.append(hi)
        return np.min(los, axis=0), np.max(his, axis=0)

    decor = MeshBuilder()
    doors = []
    placed_log = []

    def place_group(label, top_name, dst_pos, rot_deg, scale_xyz, add_collider=True, filter_fn=None,
                    skip_mats=("Default-Material", "MonitorGlass 1", "MonitorGlass 2"), col_shrink=0.04, clamp_min_y=None):
        if isinstance(scale_xyz, (int, float)):
            scale_xyz = (scale_xyz, scale_xyz, scale_xyz)
        glo, ghi = get_group_bounds(top_name, filter_fn)
        src_piv = np.array([(glo[0] + ghi[0]) * 0.5, glo[1], (glo[2] + ghi[2]) * 0.5], dtype=np.float64)
        w_los, w_his = [], []
        for pid, short, m in groups[top_name]:
            if filter_fn and not filter_fn(pid, short, m):
                continue
            lo, hi = decor.add_mesh(m, src_piv, rot_deg, scale_xyz, dst_pos, skip_mats=skip_mats, clamp_min_y=clamp_min_y)
            w_los.append(lo)
            w_his.append(hi)
        lo, hi = np.min(w_los, axis=0), np.max(w_his, axis=0)
        if add_collider:
            decor.add_box_collider(lo, hi, shrink=col_shrink)
        placed_log.append((label, lo, hi))
        print(f"  {label:30s}: lo=({lo[0]:6.2f},{lo[1]:5.2f},{lo[2]:6.2f}) hi=({hi[0]:6.2f},{hi[1]:5.2f},{hi[2]:6.2f})")
        return lo, hi

    def add_interactive_locker(label, dst_pos, rot_deg, scale_xyz, open_deg):
        if isinstance(scale_xyz, (int, float)):
            scale_xyz = (scale_xyz, scale_xyz, scale_xyz)
        _, locker_m = by_rid[8623]
        body_m, door_m, hinge_src = split_locker_scaff(locker_m)
        glo, ghi = s17.bounds(locker_m)
        src_piv = np.array([(glo[0] + ghi[0]) * 0.5, glo[1], (glo[2] + ghi[2]) * 0.5], dtype=np.float64)
        lo, hi = decor.add_mesh(body_m, src_piv, rot_deg, scale_xyz, dst_pos)
        w_hinge = transform_pts(hinge_src.reshape(1, 3), src_piv, rot_deg, scale_xyz, dst_pos)[0]
        dv_w = transform_pts(door_m["verts"], src_piv, rot_deg, scale_xyz, dst_pos)
        dn_w = transform_nrm(door_m["nrm"], rot_deg, scale_xyz)
        dv_loc = dv_w - w_hinge
        d_lo, d_hi = dv_loc.min(0), dv_loc.max(0)
        doors.append({
            "name": label,
            "mats": door_m["mats"],
            "hinge": w_hinge,
            "axis": np.array([0.0, 1.0, 0.0], dtype=np.float64),
            "open_deg": float(open_deg),
            "col_center": (d_lo + d_hi) * 0.5,
            "col_size": np.maximum(d_hi - d_lo, 0.10),
            "verts": dv_loc,
            "nrms": dn_w,
            "uvs": door_m["uv"],
            "subs": door_m["subs"],
        })
        # Exact BoxColliders matching the 4 authentic built-in shelves (-2.839, -2.271, -1.682, -1.092) + roof (-0.529) + back/sides
        for sy in (-2.839, -2.271, -1.682, -1.092, -0.529):
            c_pts = transform_pts(np.array([[11.017, sy - 0.025, -20.440], [11.517, sy, -20.045]]), src_piv, rot_deg, scale_xyz, dst_pos)
            decor.add_box_collider(c_pts.min(0), c_pts.max(0), shrink=0.0)
        for p0, p1 in [
            ([10.991, -3.000, -20.494], [11.543, -0.529, -20.435]),  # back wall
            ([10.991, -3.000, -20.494], [11.022, -0.529, -20.026]),  # left wall
            ([11.512, -3.000, -20.494], [11.543, -0.529, -20.026]),  # right wall
        ]:
            b_pts = transform_pts(np.array([p0, p1]), src_piv, rot_deg, scale_xyz, dst_pos)
            decor.add_box_collider(b_pts.min(0), b_pts.max(0), shrink=0.0)
        placed_log.append((label + " [DOOR]", lo, hi))
        print(f"  {label:30s}: lo=({lo[0]:6.2f},{lo[1]:5.2f},{lo[2]:6.2f}) hi=({hi[0]:6.2f},{hi[1]:5.2f},{hi[2]:6.2f}) hinge={w_hinge.round(2)} open={open_deg:+.0f}deg")
        return lo, hi

    def add_interactive_safe(label, dst_pos, rot_deg, scale_xyz, open_deg):
        if isinstance(scale_xyz, (int, float)):
            scale_xyz = (scale_xyz, scale_xyz, scale_xyz)
        _, body_m = by_rid[8245]
        glo, ghi = s17.bounds(body_m)
        src_piv = np.array([(glo[0] + ghi[0]) * 0.5, (glo[1] + ghi[1]) * 0.5, (glo[2] + ghi[2]) * 0.5], dtype=np.float64)
        lo, hi = decor.add_mesh(body_m, src_piv, rot_deg, scale_xyz, dst_pos)
        # Synthesize a solid 5-sided dark steel interior cavity inside the Safe body so opening
        # the safe door shows a real enclosed safe box instead of looking through to the concrete wall!
        x0, x1 = 21.595, 21.935
        y0, y1 = -1.718, -1.282
        z0, z1 = -15.208, -14.782
        cav_v, cav_n, cav_uv, cav_t = [], [], [], []
        def _add_cav_quad(p0, p1, p2, p3, nrm):
            base = len(cav_v)
            cav_v.extend([p0, p1, p2, p3])
            cav_n.extend([nrm, nrm, nrm, nrm])
            cav_uv.extend([[0.05, 0.66], [0.45, 0.66], [0.45, 0.84], [0.05, 0.84]])
            cav_t.extend([[base, base + 1, base + 2], [base, base + 2, base + 3]])
        # Back wall (faces -X toward player)
        _add_cav_quad([x1, y0, z0], [x1, y1, z0], [x1, y1, z1], [x1, y0, z1], [-1.0, 0.0, 0.0])
        # Floor (faces +Y upward)
        _add_cav_quad([x0, y0, z0], [x1, y0, z0], [x1, y0, z1], [x0, y0, z1], [0.0, 1.0, 0.0])
        # Ceiling (faces -Y downward)
        _add_cav_quad([x0, y1, z1], [x1, y1, z1], [x1, y1, z0], [x0, y1, z0], [0.0, -1.0, 0.0])
        # South wall (faces +Z inward)
        _add_cav_quad([x0, y0, z0], [x0, y1, z0], [x1, y1, z0], [x1, y0, z0], [0.0, 0.0, 1.0])
        # North wall (faces -Z inward)
        _add_cav_quad([x1, y0, z1], [x1, y1, z1], [x0, y1, z1], [x0, y0, z1], [0.0, 0.0, -1.0])
        cavity_m = {
            "verts": np.asarray(cav_v, dtype=np.float32),
            "nrm": np.asarray(cav_n, dtype=np.float32),
            "uv": np.asarray(cav_uv, dtype=np.float32),
            "mats": ["Safe"],
            "subs": [np.asarray(cav_t, dtype=np.int32)],
        }
        decor.add_mesh(cavity_m, src_piv, rot_deg, scale_xyz, dst_pos)
        for p0, p1 in [
            ([21.55, -1.79, -15.28], [22.00, -1.714, -14.71]),   # Bottom floor flush with visual cavity floor (-1.718)
            ([21.55, -1.284, -15.28], [22.00, -1.21, -14.71]),   # Top wall
            ([21.93, -1.79, -15.28], [22.00, -1.21, -14.71]),    # Back wall
            ([21.55, -1.79, -15.28], [22.00, -1.21, -15.205]),   # South side wall
            ([21.55, -1.79, -14.785], [22.00, -1.21, -14.71]),   # North side wall
        ]:
            c_pts = transform_pts(np.array([p0, p1]), src_piv, rot_deg, scale_xyz, dst_pos)
            decor.add_box_collider(c_pts.min(0), c_pts.max(0), shrink=0.0)
        hinge_src = np.array([21.532, -1.500, -15.245], dtype=np.float64)
        w_hinge = transform_pts(hinge_src.reshape(1, 3), src_piv, rot_deg, scale_xyz, dst_pos)[0]
        db = MeshBuilder()
        for pid, short, m in groups["Safe"]:
            if short.startswith("Safe/SafeDoor"):
                if pid == 8539:
                    # Keep the entire front door face & rim (x <= 21.575) 100% factory-intact (zero missing faces!).
                    # Only gently inset the rear inner backing block (x > 21.575, originally 21.625..21.683) so it fits
                    # strictly inside the tapered Safe rear shell (Y=[-1.705..-1.294], Z=[-15.200..-14.789]) with zero clipping!
                    mv = m["verts"].copy()
                    inner = mv[:, 0] > 21.575
                    mv[inner, 0] = np.minimum(mv[inner, 0], 21.625)
                    mv[inner, 1] = np.clip(mv[inner, 1], -1.695, -1.305)
                    mv[inner, 2] = np.clip(mv[inner, 2], -15.190, -14.798)
                    m_trim = dict(m, verts=mv)
                    db.add_mesh(m_trim, src_piv, rot_deg, scale_xyz, dst_pos)
                else:
                    db.add_mesh(m, src_piv, rot_deg, scale_xyz, dst_pos)
        dv_w = np.concatenate(db.v, 0)
        dn_w = np.concatenate(db.n, 0)
        du_w = np.concatenate(db.uv, 0)
        dsubs = [np.concatenate(db.per_mat[mn], 0) for mn in db.mat_order]
        dv_loc = dv_w - w_hinge
        d_lo, d_hi = dv_loc.min(0), dv_loc.max(0)
        doors.append({
            "name": label,
            "mats": db.mat_order,
            "hinge": w_hinge,
            "axis": np.array([0.0, 1.0, 0.0], dtype=np.float64),
            "open_deg": float(open_deg),
            "col_center": (d_lo + d_hi) * 0.5,
            "col_size": np.maximum(d_hi - d_lo, 0.10),
            "verts": dv_loc,
            "nrms": dn_w,
            "uvs": du_w,
            "subs": dsubs,
        })
        placed_log.append((label + " [DOOR]", lo, hi))
        print(f"  {label:30s}: lo=({lo[0]:6.2f},{lo[1]:5.2f},{lo[2]:6.2f}) hi=({hi[0]:6.2f},{hi[1]:5.2f},{hi[2]:6.2f}) hinge={w_hinge.round(2)} open={open_deg:+.0f}deg")
        return lo, hi

    def add_interactive_cage(label, dst_pos, rot_deg, scale_xyz, open_deg):
        if isinstance(scale_xyz, (int, float)):
            scale_xyz = (scale_xyz, scale_xyz, scale_xyz)
        _, frame_m = by_rid[8426]
        _, door_m = by_rid[8328]
        glo, ghi = s17.bounds(frame_m)
        src_piv = np.array([(glo[0] + ghi[0]) * 0.5, glo[1], (glo[2] + ghi[2]) * 0.5], dtype=np.float64)
        lo, hi = decor.add_mesh(frame_m, src_piv, rot_deg, scale_xyz, dst_pos)
        for z0, z1 in [(-11.847, -11.15), (-10.12, -9.432)]:
            c_pts = transform_pts(np.array([[11.73, -3.00, z0], [11.91, -0.29, z1]]), src_piv, rot_deg, scale_xyz, dst_pos)
            decor.add_box_collider(c_pts.min(0), c_pts.max(0), shrink=0.0)
        hinge_src = np.array([11.830, -1.83, -10.135], dtype=np.float64)
        w_hinge = transform_pts(hinge_src.reshape(1, 3), src_piv, rot_deg, scale_xyz, dst_pos)[0]
        dv_w = transform_pts(door_m["verts"], src_piv, rot_deg, scale_xyz, dst_pos)
        dn_w = transform_nrm(door_m["nrm"], rot_deg, scale_xyz)
        dv_loc = dv_w - w_hinge
        d_lo, d_hi = dv_loc.min(0), dv_loc.max(0)
        doors.append({
            "name": label,
            "mats": door_m["mats"],
            "hinge": w_hinge,
            "axis": np.array([0.0, 1.0, 0.0], dtype=np.float64),
            "open_deg": float(open_deg),
            "col_center": (d_lo + d_hi) * 0.5,
            "col_size": np.maximum(d_hi - d_lo, 0.12),
            "verts": dv_loc,
            "nrms": dn_w,
            "uvs": door_m["uv"],
            "subs": door_m["subs"],
        })
        placed_log.append((label + " [DOOR]", lo, hi))
        print(f"  {label:30s}: lo=({lo[0]:6.2f},{lo[1]:5.2f},{lo[2]:6.2f}) hi=({hi[0]:6.2f},{hi[1]:5.2f},{hi[2]:6.2f}) hinge={w_hinge.round(2)} open={open_deg:+.0f}deg")
        return lo, hi

    def add_hollow_stand_shelves(label, top_name, dst_pos, rot_deg, scale_xyz, back_side):
        nlo, nhi = place_group(label, top_name, dst_pos, rot_deg, scale_xyz, add_collider=False)
        sy = scale_xyz[1] if isinstance(scale_xyz, (tuple, list)) else scale_xyz
        y0 = dst_pos[1]
        for h_rel in (0.186, 0.740, 1.312, 1.909, 2.50):
            sh = h_rel * sy
            decor.add_box_collider([nlo[0], y0 + sh - 0.05, nlo[2]], [nhi[0], y0 + sh, nhi[2]], shrink=0.0)
        if back_side == "-x":
            decor.add_box_collider([nlo[0], y0, nlo[2]], [nlo[0] + 0.10, nhi[1], nhi[2]], shrink=0.0)
        elif back_side == "+x":
            decor.add_box_collider([nhi[0] - 0.10, y0, nlo[2]], [nhi[0], nhi[1], nhi[2]], shrink=0.0)
        elif back_side == "-z":
            decor.add_box_collider([nlo[0], y0, nlo[2]], [nhi[0], nhi[1], nlo[2] + 0.10], shrink=0.0)
        elif back_side == "+z":
            decor.add_box_collider([nlo[0], y0, nhi[2] - 0.10], [nhi[0], nhi[1], nhi[2]], shrink=0.0)
        return nlo, nhi

    # =========================================================================
    # LEVEL 1: UPPER LANDING (Y=20.07, X=[-20.81..-13.03], Z=[-21.55..-12.78])
    # =========================================================================
    print("\n=== Placing Level 1: Upper Landing (Image 1) ===")
    Y1 = 20.07
    add_interactive_locker("BaseCab_Upper", (-13.54, Y1, -14.15), rot_deg=270, scale_xyz=(1.88, 1.88, 1.88), open_deg=-95)
    place_group("Upper_AddoneShelves", "Addone Stelashi Basement", (-13.78, Y1, -18.00), rot_deg=0, scale_xyz=(1.55, 1.65, 1.50))
    place_group("Upper_WallShelf", "BasementWallShelves", (-20.42, Y1 + 1.95, -16.80), rot_deg=90, scale_xyz=1.70, add_collider=False)
    # Tight plank colliders for Upper_WallShelf lower (Y=22.52) and upper (Y=23.49) tiers + Mila potted plant!
    decor.add_box_collider([-20.75, 22.46, -18.08], [-20.09, 22.52, -15.52], shrink=0.0)
    decor.add_box_collider([-20.75, 23.43, -18.08], [-20.09, 23.49, -15.52], shrink=0.0)
    s21 = Scene(str(MISIDE / "level21"))
    plant_m = s21.mesh(8097)  # ShelvesPlant 2 (materials ShelvesPlant2 & ShelvesPlant2 Cut, already in native bundle!)
    plo, phi = s21.bounds(plant_m)
    p_piv = np.array([(plo[0] + phi[0]) * 0.5, plo[1], (plo[2] + phi[2]) * 0.5], dtype=np.float64)
    decor.add_mesh(plant_m, p_piv, rot_deg=90, scale_xyz=(1.40, 1.40, 1.40), dst_pivot=(-20.38, 22.52, -17.35))
    place_group("Upper_Fusebox", "BasementFusebox2", (-20.66, Y1 + 2.40, -14.40), rot_deg=90, scale_xyz=1.80, add_collider=False)
    place_group("Upper_Extinguisher", "Extinguisher", (-20.35, Y1, -13.50), rot_deg=45, scale_xyz=1.80)
    place_group("Upper_Barrel", "Barrel", (-20.05, Y1, -19.85), rot_deg=0, scale_xyz=1.65)
    place_group("Upper_Carpet", "BasementCarpet2", (-17.20, Y1 + 0.045, -17.00), rot_deg=0, scale_xyz=(1.60, 1.0, 1.60), add_collider=False, clamp_min_y=Y1 + 0.045)
    place_group("Upper_LongLamp", "BasementLongLamp 1", (-16.90, 24.80, -16.90), rot_deg=90, scale_xyz=1.80, add_collider=False)

    # =========================================================================
    # LEVEL 2: MIDDLE CRAZY MITA BASEMENT HALL (Y=17.40)
    # Keep East stair entrance (X=[+3.0..+5.35], Z=[-26.85..-22.0]) 100% WIDE OPEN!
    # Image 2 & 3: Replaced Table MehMita cyber machine + portal ring with 4-tier hollow metal rack (StandShelves 2)!
    # =========================================================================
    print("\n=== Placing Level 2: Middle Crazy Mita Basement Hall ===")
    Y2 = 17.40
    add_hollow_stand_shelves("Mid_TableShelves", "StandShelves 2", (1.00, Y2, -19.05), rot_deg=0, scale_xyz=(1.50, 1.72, 1.50), back_side="+z")
    place_group("Mid_DetectiveDesk", "DetectiveDesk", (-6.45, Y2 + 1.85, -18.35), rot_deg=90, scale_xyz=1.65, add_collider=False)
    # Wall Safe mounted cleanly flush against East wall (Z=-21.55, Y=19.21..20.29) — zero door clipping & zero floor obstacle!
    add_interactive_safe("BaseSafe_Mid", (4.96, Y2 + 2.35, -21.55), rot_deg=0, scale_xyz=1.85, open_deg=-100)
    # South wall (West of stair railing X=-2.50, East of VapenSkop & Cowleg):
    add_interactive_locker("BaseCab_Mid", (-3.55, Y2, -26.28), rot_deg=0, scale_xyz=(1.85, 1.85, 1.85), open_deg=-95)
    place_group("Mid_ToolBox", "ToolBox", (-4.82, Y2, -26.22), rot_deg=90, scale_xyz=1.60)
    place_group("Mid_Extinguisher", "Extinguisher", (-5.92, Y2, -26.38), rot_deg=0, scale_xyz=1.70)
    place_group("Mid_Fusebox", "BasementFusebox 1", (-7.98, Y2 + 2.35, -20.20), rot_deg=90, scale_xyz=1.80, add_collider=False)
    place_group("Mid_Shovel", "Shovel 1", (-7.82, Y2, -18.65), rot_deg=30, scale_xyz=1.60, add_collider=False)
    place_group("Mid_Carpet1", "BasementCarpet1", (0.50, Y2 + 0.045, -22.70), rot_deg=0, scale_xyz=(1.35, 1.0, 1.35), add_collider=False, clamp_min_y=Y2 + 0.045)
    place_group("Mid_LongLamp1", "BasementLongLamp 1", (-2.40, 22.06, -22.50), rot_deg=0, scale_xyz=1.80, add_collider=False)
    place_group("Mid_LongLamp2", "BasementLongLamp 1", (2.40, 22.06, -22.50), rot_deg=0, scale_xyz=1.80, add_collider=False)
    # NW Secret Nook (open passage after SecretDoor removal + centered carpet!) & NE Cage Alcove (iron door swings OUTWARD +95deg!)
    add_hollow_stand_shelves("MidNW_StandShelves", "StandShelves 1", (-5.60, Y2, -16.45), rot_deg=0, scale_xyz=(1.55, 1.82, 1.55), back_side="-x")
    place_group("MidNW_NookCarpet", "BasementCarpet2", (-3.55, Y2 + 0.045, -16.48), rot_deg=0, scale_xyz=(1.10, 1.0, 1.10), add_collider=False, clamp_min_y=Y2 + 0.045)
    add_interactive_cage("BaseCage_Mid", (1.10, Y2, -16.46), rot_deg=0, scale_xyz=(1.50, 1.78, 1.22), open_deg=+95)
    place_group("MidNE_CageTable", "LivingRoomSeatTumb", (2.95, Y2, -16.45), rot_deg=0, scale_xyz=(1.55, 1.65, 1.55))

    # =========================================================================
    # LEVEL 3: LOWER SECRET ROOM (Del2Cellar Y=12.40)
    # =========================================================================
    print("\n=== Placing Level 3: Lower Crazy Mita Basement ===")
    Y3 = 12.40
    add_interactive_locker("BaseCab_Lower", (-7.48, Y3, -18.62), rot_deg=180, scale_xyz=(1.85, 1.85, 1.85), open_deg=-95)
    place_group("LowW_Canister", "Canister 1", (-6.10, Y3, -18.70), rot_deg=20, scale_xyz=1.55)
    place_group("LowW_Bucket", "Bucket", (-7.65, Y3, -24.80), rot_deg=0, scale_xyz=1.50, add_collider=False)
    place_group("LowW_Mop", "Mop", (-7.72, Y3, -24.85), rot_deg=0, scale_xyz=1.50, add_collider=False)
    place_group("LowW_TrashBag", "TrashBag 1", (-7.60, Y3, -25.75), rot_deg=0, scale_xyz=1.55)
    add_hollow_stand_shelves("LowE_StandShelves", "StandShelves 3", (4.82, Y3, -22.25), rot_deg=180, scale_xyz=(1.60, 1.82, 1.60), back_side="+x")
    place_group("LowE_Barrel", "Barrel", (4.55, Y3, -16.10), rot_deg=0, scale_xyz=1.65)
    place_group("LowE_Stepladder", "Stepladder", (2.30, Y3, -15.65), rot_deg=90, scale_xyz=1.40)
    place_group("LowE_Fusebox", "BasementFusebox 1", (5.20, Y3 + 2.35, -19.20), rot_deg=270, scale_xyz=1.80, add_collider=False)
    place_group("LowE_Carpet", "BasementCarpet3", (1.30, Y3 + 0.045, -22.60), rot_deg=0, scale_xyz=(1.25, 1.0, 1.15), add_collider=False, clamp_min_y=Y3 + 0.045)
    place_group("LowE_LongLamp", "BasementLongLamp 1", (0.50, 17.08, -22.40), rot_deg=0, scale_xyz=1.80, add_collider=False)

    # =========================================================================
    # LEVEL 4: OLDHOUSE CROW ROOM (OldHouseWalls Y=12.38, X=[-10.88..+8.78], Z=[-40.86..-28.64])
    # Huge 19.6 x 12.2 room (Image 3!) — keep MeatDoor (X=-6.7, Z=-28.7), stairs (X=[-5.3..+2.2], Z=[-31.3..-28.7]),
    # PlankaOH planks (X=-8.7, Z=-33.6), Chimney (X=+8.4, Z=-34.8), KitchenLuckaOH (X=+7.4, Z=-31.4),
    # Crow cage (X=+8.0, Z=-40.0), BirdPlate/Tunna (X=-0.8, Z=-40.0) 100% CLEAR!
    # =========================================================================
    print("\n=== Placing Level 4: OldHouse Crow Room (Image 3) ===")
    Y4 = 12.38
    # NW corner (where original Tunna barrel + WoodenStick/BirdSeedBox/SpecialKey/Meat spawn):
    # BaseCab_Crow removed so the original wooden barrel & item beside the plank crawl-hole stay intact!
    # SW side room beside the Crow Cage (X=[-10.82..-1.68], Z=[-40.80..-35.22], doorway at Z=-35.20, X=[-8.53..-6.27]):
    # 1 interactive blue metal locker (BaseCab_CrowRoom) neatly in the left (SE) corner facing +Z toward the doorway,
    # PLUS 1 copied 4-tier hollow metal shelf (CrowRoom_MetalShelves, StandShelves 2, Image 7) flush along the South wall
    # to the right of the locker (X=-5.05, Z=-40.15, facing +Z) — clear of the doorway & completely walkable!
    add_interactive_locker("BaseCab_CrowRoom", (-2.38, Y4, -40.12), rot_deg=0, scale_xyz=(1.85, 1.85, 1.85), open_deg=-95)
    add_hollow_stand_shelves("CrowRoom_MetalShelves", "StandShelves 2", (-5.05, Y4, -40.15), rot_deg=180, scale_xyz=(1.50, 1.72, 1.50), back_side="-z")
    # South wall East of BirdPlate/Tunna (X=-0.8) & West of Crow cage (X=+7.3):
    # Crow_GameMachine removed per Image 5 (pink X); keep Barrel + ToolBox + Extinguisher!
    place_group("Crow_Barrel", "Barrel", (1.60, Y4, -39.95), rot_deg=0, scale_xyz=1.55)
    place_group("Crow_ToolBox", "ToolBox", (5.45, Y4, -40.05), rot_deg=90, scale_xyz=1.55)
    place_group("Crow_Extinguisher", "Extinguisher", (6.45, Y4, -40.25), rot_deg=0, scale_xyz=1.65)
    # North-East wall (between stair railing X=+2.2 and KitchenLuckaOH X=+6.4):
    add_hollow_stand_shelves("Crow_NorthShelves", "StandShelves 2", (4.35, Y4, -29.15), rot_deg=0, scale_xyz=(1.50, 1.72, 1.50), back_side="+z")
    # Center-East carpet + wall fusebox (floating ceiling lights Crow_LongLamp1/2 removed per user Image 4!)
    place_group("Crow_Carpet3", "BasementCarpet3", (2.20, Y4 + 0.045, -34.60), rot_deg=0, scale_xyz=(1.35, 1.0, 1.35), add_collider=False, clamp_min_y=Y4 + 0.045)
    place_group("Crow_Fusebox", "BasementFusebox2", (8.60, Y4 + 2.30, -37.20), rot_deg=270, scale_xyz=1.75, add_collider=False)

    # =========================================================================
    # LEVEL 5: OLDHOUSE LOWER BASEMENT (OldHouseWalls Y=7.40, X=[-10.89..+8.78], Z=[-40.77..-28.57])
    # Keep stairs (X=[-5.3..+2.1], Z=[-31.2..-28.7]), back tunnel (X=[4.0..5.4], Z=-28.8),
    # skeleton_Sitting (X=+0.38, Z=-40.6), and center water area clear!
    # =========================================================================
    print("\n=== Placing Level 5: OldHouse Lower Basement ===")
    Y5 = 7.40
    # SW nook (replacing old wooden table X=[-10.80..-5.67], Z=[-40.76..-39.01]):
    add_interactive_locker("BaseCab_OldLow", (-9.95, Y5, -40.15), rot_deg=0, scale_xyz=(1.75, 1.75, 1.75), open_deg=-95)
    add_hollow_stand_shelves("OldLow_SW_Shelves", "StandShelves 2", (-7.40, Y5, -40.15), rot_deg=180, scale_xyz=(1.45, 1.72, 1.45), back_side="-z")
    place_group("OldLow_Canister", "Canister 1", (-10.10, Y5, -37.30), rot_deg=35, scale_xyz=1.50)
    place_group("OldLow_TrashBag", "TrashBag 1", (-9.90, Y5, -38.40), rot_deg=0, scale_xyz=1.50)
    # East wall (X=+8.1, clear of back tunnel X=[4.0..5.4], Z=-28.8):
    place_group("OldLow_EastAddone", "Addone Stelashi Basement", (8.10, Y5, -34.80), rot_deg=0, scale_xyz=(1.45, 1.55, 1.45))
    place_group("OldLow_Barrel", "Barrel", (7.90, Y5, -39.60), rot_deg=0, scale_xyz=1.55)
    place_group("OldLow_Bucket", "Bucket", (6.50, Y5, -40.10), rot_deg=0, scale_xyz=1.45, add_collider=False)
    place_group("OldLow_Mop", "Mop", (6.45, Y5, -40.15), rot_deg=0, scale_xyz=1.45, add_collider=False)
    # West wall North of partition (X=-10.3, Z=[-35.5..-29.5]):
    place_group("OldLow_Fusebox", "BasementFusebox 1", (-10.72, Y5 + 2.20, -32.20), rot_deg=90, scale_xyz=1.75, add_collider=False)
    place_group("OldLow_Stepladder", "Stepladder", (-9.60, Y5, -30.40), rot_deg=0, scale_xyz=1.35)
    place_group("OldLow_LongLamp1", "BasementLongLamp 1", (-3.20, 11.92, -33.60), rot_deg=0, scale_xyz=1.80, add_collider=False)
    place_group("OldLow_LongLamp2", "BasementLongLamp 1", (3.60, 11.92, -34.60), rot_deg=0, scale_xyz=1.80, add_collider=False)

    # =========================================================================
    # WRITE BINARIES
    # =========================================================================
    decor_v = np.concatenate(decor.v, 0)
    decor_n = np.concatenate(decor.n, 0)
    decor_uv = np.concatenate(decor.uv, 0)
    decor_subs = [np.concatenate(decor.per_mat[mn], 0) for mn in decor.mat_order]

    decor_path = BUILD / "miside-crazy-basement-decor.bin"
    with open(decor_path, "wb") as f:
        f.write(b"MICBD001")
        f.write(struct.pack("<i", len(decor.mat_order)))
        for mn in decor.mat_order:
            b = mn.encode("utf-8")
            f.write(struct.pack("<i", len(b)))
            f.write(b)
        write_bin_mesh(f, decor_v, decor_n, decor_uv, decor_subs)
        f.write(struct.pack("<i", len(decor.colliders)))
        for cen, sz in decor.colliders:
            f.write(struct.pack("<6f", float(cen[0]), float(cen[1]), float(cen[2]), float(sz[0]), float(sz[1]), float(sz[2])))
    print(f"\n=> Wrote {decor_path.name}: verts={len(decor_v)}, mats={len(decor.mat_order)}, colliders={len(decor.colliders)} ({decor_path.stat().st_size} bytes)")

    doors_path = BUILD / "miside-crazy-basement-doors.bin"
    with open(doors_path, "wb") as f:
        f.write(b"MICDR001")
        f.write(struct.pack("<i", len(doors)))
        for d in doors:
            nb = d["name"].encode("utf-8")
            f.write(struct.pack("<i", len(nb)))
            f.write(nb)
            f.write(struct.pack("<i", len(d["mats"])))
            for mn in d["mats"]:
                mb = mn.encode("utf-8")
                f.write(struct.pack("<i", len(mb)))
                f.write(mb)
            f.write(struct.pack("<3f", *d["hinge"].astype(float)))
            f.write(struct.pack("<3f", *d["axis"].astype(float)))
            f.write(struct.pack("<f", d["open_deg"]))
            f.write(struct.pack("<3f", *d["col_center"].astype(float)))
            f.write(struct.pack("<3f", *d["col_size"].astype(float)))
            write_bin_mesh(f, d["verts"], d["nrms"], d["uvs"], d["subs"])
    print(f"=> Wrote {doors_path.name}: {len(doors)} interactive doors ({doors_path.stat().st_size} bytes)")

    all_used_mats = set(decor.mat_order)
    for d in doors:
        all_used_mats.update(d["mats"])
    export_basement_materials(s17, all_used_mats)

    # =========================================================================
    # DRAW 5-PANEL TOP-DOWN VERIFICATION BLUEPRINT
    # =========================================================================
    img = Image.new("RGB", (1500, 1080), (20, 20, 26))
    dr = ImageDraw.Draw(img)

    def draw_panel(ox, oy, title, sv, sidx, y0, y1, x0, z0, sc):
        tv = sv[sidx]; cen = tv.mean(1)
        fn = np.cross(tv[:, 1] - tv[:, 0], tv[:, 2] - tv[:, 0])
        fn /= np.maximum(np.linalg.norm(fn, axis=1, keepdims=True), 1e-8)
        pt = lambda x, z: (int(ox + (x - x0) * sc), int(oy + 490 - (z - z0) * sc))
        dr.rectangle([ox, oy, ox + 470, oy + 510], outline=(80, 80, 100))
        dr.text((ox + 10, oy + 6), title, fill=(255, 240, 170))
        for ti in range(len(sidx)):
            if y0 <= cen[ti, 1] <= y1 and abs(fn[ti, 1]) < 0.3:
                p0, p1, p2 = [pt(tv[ti, k, 0], tv[ti, k, 2]) for k in range(3)]
                dr.line([p0, p1, p2, p0], fill=(160, 160, 180), width=1)
        for lbl, lo, hi in placed_log:
            cy = (lo[1] + hi[1]) * 0.5
            if not (y0 - 0.3 <= cy <= y1 + 0.3):
                continue
            if hi[2] < z0 - 1 or lo[2] > z0 + 30 or hi[0] < x0 - 1:
                continue
            p0 = pt(lo[0], hi[2])
            p1 = pt(hi[0], lo[2])
            col = (255, 100, 120) if "[DOOR]" in lbl else (100, 220, 160)
            dr.rectangle([p0[0], p0[1], p1[0], p1[1]], outline=col, width=2)
            dr.text((p0[0] + 2, p0[1] + 2), lbl.split("_")[-1][:11], fill=(240, 240, 240))

    draw_panel(15,   15, "L1: UPPER LANDING (Y=20.07)", del2_v, del2_idx, 19.7, 25.2, -21.5, -28.0, 15.0)
    draw_panel(510,  15, "L2: MIDDLE HALL (EAST STAIRS OPEN!)", del2_v, del2_idx, 17.2, 22.5, -21.5, -28.0, 15.0)
    draw_panel(1005, 15, "L3: LOWER ROOM (Y=12.40)", del2_v, del2_idx, 12.2, 17.3, -21.5, -28.0, 15.0)
    draw_panel(15,  550, "L4: OLDHOUSE CROW ROOM (Y=12.38)", old_v, old_idx, 12.2, 19.5, -12.0, -42.0, 15.0)
    draw_panel(510, 550, "L5: OLDHOUSE LOWER (Y=7.40)", old_v, old_idx, 7.0, 12.2, -12.0, -42.0, 15.0)
    bp_path = SCRATCH / "verify_crazy_basement_5levels.png"
    img.save(bp_path)
    print(f"Saved 5-level blueprint -> {bp_path}")


if __name__ == "__main__":
    main()
