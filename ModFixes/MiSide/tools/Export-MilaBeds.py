import hashlib
import json
import struct
import sys
from pathlib import Path, PurePosixPath

import numpy as np

sys.path.insert(0, ".")
from mslib import Scene, world_mat

ROOT = Path(r"F:\SteamLibrary\steamapps\common\MiSide\MiSideFull_Data")
BUILD = Path(r"F:\Granny\ModFixes\MiSide\build")
LEVELS = [4, 5, 6, 7, 8, 9, 12, 13, 14, 16, 17, 19, 21]

# Match Granny bed footprint dimensions so MiSideBeds.cs spawns at sw=1, sl=1
TARGET_W = 3.540
TARGET_L = 7.478
SURFACE_CLEARANCE = 0.008
MAX_TILT_DEG = 8.0


def rodrigues(n_from: np.ndarray, n_to: np.ndarray) -> np.ndarray:
    """Return 3x3 rotation matrix rotating unit vector n_from toward n_to."""
    a = n_from / (np.linalg.norm(n_from) + 1e-12)
    b = n_to / (np.linalg.norm(n_to) + 1e-12)
    v = np.cross(a, b)
    c = float(np.clip(np.dot(a, b), -1.0, 1.0))
    s = float(np.linalg.norm(v))
    if s < 1e-8:
        return np.eye(3)
    vx = np.array([[0.0, -v[2], v[1]], [v[2], 0.0, -v[0]], [-v[1], v[0], 0.0]])
    return np.eye(3) + vx + (vx @ vx) * ((1.0 - c) / (s * s))


def clamp_tilt(normal: np.ndarray, max_deg: float) -> np.ndarray:
    """Clamp surface normal tilt relative to world +Y."""
    n = normal / (np.linalg.norm(normal) + 1e-12)
    if n[1] < 0.0:
        n = -n
    up = np.array([0.0, 1.0, 0.0])
    cos_ang = float(np.clip(n[1], -1.0, 1.0))
    max_rad = np.deg2rad(max_deg)
    ang = float(np.arccos(cos_ang))
    if ang <= max_rad or ang < 1e-6:
        return n
    horiz = np.array([n[0], 0.0, n[2]])
    horiz_len = float(np.linalg.norm(horiz))
    if horiz_len < 1e-8:
        return up
    return up * np.cos(max_rad) + (horiz / horiz_len) * np.sin(max_rad)


def build_upward_tris(v_bed: np.ndarray, bed_subs):
    """Extract upward-facing scaled bed surface triangles (excluding vertical headboard)."""
    btris = np.concatenate(bed_subs, axis=0)
    bpts = v_bed[btris]
    fn = np.cross(bpts[:, 1] - bpts[:, 0], bpts[:, 2] - bpts[:, 0])
    fn_len = np.linalg.norm(fn, axis=1, keepdims=True)
    area = 0.5 * fn_len[:, 0]
    unit_fn = fn / np.maximum(fn_len, 1e-9)
    cen = bpts.mean(axis=1)
    mask = (unit_fn[:, 1] > 0.35) & (cen[:, 2] > 0.35) & (cen[:, 1] > 0.72) & (area > 1e-8)
    up_tris = bpts[mask]
    return up_tris, unit_fn[mask], area[mask], up_tris.min(axis=1), up_tris.max(axis=1)


def eval_bed_y(xz_pts: np.ndarray, up_tris, t_min, t_max) -> np.ndarray:
    """Evaluate exact barycentric bed surface height y(x, z) across upward bed triangles."""
    res = np.full(len(xz_pts), 1.04, dtype=np.float64)
    for i, (px, pz) in enumerate(xz_pts):
        cand = (
            (t_min[:, 0] - 0.05 <= px)
            & (t_max[:, 0] + 0.05 >= px)
            & (t_min[:, 2] - 0.05 <= pz)
            & (t_max[:, 2] + 0.05 >= pz)
        )
        if not np.any(cand):
            continue
        sub = up_tris[cand]
        a = sub[:, 0, [0, 2]]
        b = sub[:, 1, [0, 2]]
        c = sub[:, 2, [0, 2]]
        v0 = b - a
        v1 = c - a
        v2 = np.array([px, pz]) - a
        d00 = np.sum(v0 * v0, axis=1)
        d01 = np.sum(v0 * v1, axis=1)
        d11 = np.sum(v1 * v1, axis=1)
        d20 = np.sum(v2 * v0, axis=1)
        d21 = np.sum(v2 * v1, axis=1)
        denom = d00 * d11 - d01 * d01
        valid = np.abs(denom) > 1e-10
        u = np.zeros(len(sub))
        v = np.zeros(len(sub))
        u[valid] = (d11[valid] * d20[valid] - d01[valid] * d21[valid]) / denom[valid]
        v[valid] = (d00[valid] * d21[valid] - d01[valid] * d20[valid]) / denom[valid]
        w = 1.0 - u - v
        inside = valid & (u >= -0.05) & (v >= -0.05) & (w >= -0.05)
        if np.any(inside):
            res[i] = float(
                (w[inside] * sub[inside, 0, 1] + u[inside] * sub[inside, 1, 1] + v[inside] * sub[inside, 2, 1]).max()
            )
        else:
            res[i] = float(sub[:, :, 1].max())
    return res


def separate_props_xz(props: list[dict], pad: float = 0.08):
    """Keep all props inside their valid zone and eliminate horizontal XZ AABB overlaps."""
    def clamp_prop(p):
        lo = p["v"].min(axis=0)
        hi = p["v"].max(axis=0)
        dx, dz = 0.0, 0.0
        x_lo = -TARGET_W * 0.5 + (0.28 if p["is_head"] else 0.22)
        x_hi = TARGET_W * 0.5 - (0.28 if p["is_head"] else 0.22)
        z_lo = 0.42 if p["is_head"] else 1.96
        z_hi = 1.58 if p["is_head"] else (TARGET_L - 0.22)
        if lo[0] < x_lo:
            dx = x_lo - lo[0]
        elif hi[0] > x_hi:
            dx = x_hi - hi[0]
        if lo[2] < z_lo:
            dz = z_lo - lo[2]
        elif hi[2] > z_hi:
            dz = z_hi - hi[2]
        if dx != 0.0 or dz != 0.0:
            p["v"][:, 0] += dx
            p["v"][:, 2] += dz

    for p in props:
        clamp_prop(p)

    for _ in range(25):
        moved = False
        for i in range(len(props)):
            for j in range(i + 1, len(props)):
                a, b = props[i], props[j]
                alo, ahi = a["v"].min(axis=0), a["v"].max(axis=0)
                blo, bhi = b["v"].min(axis=0), b["v"].max(axis=0)
                ox = min(ahi[0] - blo[0], bhi[0] - alo[0]) + pad
                oz = min(ahi[2] - blo[2], bhi[2] - alo[2]) + pad
                if ox <= 0.0 or oz <= 0.0:
                    continue
                ac = 0.5 * (alo + ahi)
                bc = 0.5 * (blo + bhi)
                if ox < oz:
                    sign = -1.0 if ac[0] <= bc[0] else 1.0
                    shift = 0.5 * ox * sign
                    a["v"][:, 0] += shift
                    b["v"][:, 0] -= shift
                else:
                    sign = -1.0 if ac[2] <= bc[2] else 1.0
                    shift = 0.5 * oz * sign
                    a["v"][:, 2] += shift
                    b["v"][:, 2] -= shift
                clamp_prop(a)
                clamp_prop(b)
                moved = True
        if not moved:
            break


def snap_prop_to_surface(prop: dict, up_tris, up_fn, up_area, t_min, t_max):
    """Align cushion/book to local bed plane and snap bottom above bed heightfield."""
    v = prop["v"]
    n = prop["n"]
    lo, hi = v.min(axis=0), v.max(axis=0)

    if prop["align_plane"]:
        cand = (
            (t_max[:, 0] >= lo[0] - 0.05)
            & (t_min[:, 0] <= hi[0] + 0.05)
            & (t_max[:, 2] >= lo[2] - 0.05)
            & (t_min[:, 2] <= hi[2] + 0.05)
        )
        if np.any(cand):
            avg_n = np.sum(up_fn[cand] * up_area[cand, None], axis=0)
            target_n = clamp_tilt(avg_n, MAX_TILT_DEG)

            y_cut = np.percentile(v[:, 1], 20.0)
            bot_mask = v[:, 1] <= y_cut
            bot_n = -n[bot_mask].mean(axis=0)
            if np.linalg.norm(bot_n) < 1e-4 or bot_n[1] < 0.3:
                bot_n = np.array([0.0, 1.0, 0.0])
            else:
                bot_n = clamp_tilt(bot_n, 18.0)

            R = rodrigues(bot_n, target_n)
            center = v.mean(axis=0)
            v[:] = ((R @ (v - center).T).T) + center
            n[:] = (R @ n.T).T
            n[:] = n / np.maximum(np.linalg.norm(n, axis=1, keepdims=True), 1e-8)

    bed_y = eval_bed_y(v[:, [0, 2]], up_tris, t_min, t_max)
    dy = float(np.max(bed_y - v[:, 1])) + SURFACE_CLEARANCE
    v[:, 1] += dy
    return float(np.min(v[:, 1] - bed_y))


def main():
    versions = []
    mats = {}
    sigs = {}

    s21 = Scene(str(ROOT / "level21"))
    _, teddy_r, _, _ = s21.info(8332)
    teddy_m = s21.mesh(8332)
    teddy_mat_obj = teddy_r.m_Materials[0].deref()
    teddy_mat_key = (
        PurePosixPath(teddy_mat_obj.assets_file.name.replace("\\", "/")).name,
        teddy_mat_obj.path_id,
    )
    mats[teddy_mat_key] = (
        f"BED_{teddy_mat_key[0].replace('.assets', '')}_{teddy_mat_key[1]}_{teddy_mat_obj.read().m_Name}"
    )
    teddy_mat_name = mats[teddy_mat_key]

    for lv in LEVELS:
        S = Scene(str(ROOT / f"level{lv}"))
        rends = []
        for rid, _ in S.renderers():
            try:
                go, r, tree, _ = S.info(rid)
                m = S.mesh(rid)
            except Exception:
                continue
            if m is None or not m["subs"]:
                continue
            rends.append((rid, r, m))

        for rid, r, bm in [x for x in rends if x[2]["name"] == "Bed"]:
            tf = S.tf[r.m_GameObject.path_id]
            M = world_mat(tf)
            ax_x = np.array([M[0, 0], 0.0, M[2, 0]], dtype=np.float64)
            ax_x /= np.linalg.norm(ax_x)
            up = np.array([0.0, 1.0, 0.0])
            L = np.cross(ax_x, up)

            bm_idx = np.unique(np.concatenate([s.flatten() for s in bm["subs"]]))
            bm_v = bm["verts"][bm_idx]
            y0 = float(bm_v[:, 1].min())
            proj_l = bm_v @ L
            l_mid = 0.5 * (float(proj_l.min()) + float(proj_l.max()))
            tall = proj_l[bm_v[:, 1] > y0 + 0.65]
            if len(tall) and (tall > l_mid).sum() > (tall < l_mid).sum():
                L = -L
                proj_l = bm_v @ L
            X = np.cross(up, L)
            proj_x = bm_v @ X
            width = float(proj_x.max() - proj_x.min())
            length = float(proj_l.max() - proj_l.min())
            origin = X * (0.5 * (float(proj_x.min()) + float(proj_x.max()))) + up * y0 + L * float(proj_l.min())

            sw = TARGET_W / width
            sl = TARGET_L / length

            # Extract bed geometry into scaled Granny space
            bed_used = np.unique(np.concatenate([s.flatten() for s in bm["subs"]]))
            bed_remap = -np.ones(len(bm["verts"]), np.int64)
            bed_remap[bed_used] = np.arange(len(bed_used))
            d_bed = bm["verts"][bed_used] - origin
            v_bed = np.stack([(d_bed @ X) * sw, d_bed[:, 1] * sw, (d_bed @ L) * sl], axis=1)
            n_bed = np.stack([
                (bm["nrm"][bed_used] @ X) / sw,
                bm["nrm"][bed_used][:, 1] / sw,
                (bm["nrm"][bed_used] @ L) / sl,
            ], axis=1)
            n_bed /= np.maximum(np.linalg.norm(n_bed, axis=1, keepdims=True), 1e-8)

            bed_subs = []
            bed_parts = []
            part_mat_keys = []
            for si, tris in enumerate(bm["subs"]):
                if not len(tris):
                    continue
                pp = r.m_Materials[si]
                mo = pp.deref()
                fname = PurePosixPath(mo.assets_file.name.replace("\\", "/")).name
                key = (fname, mo.path_id)
                mn = mo.read().m_Name
                mats.setdefault(key, f"BED_{fname.replace('.assets', '')}_{mo.path_id}_{mn}")
                part_mat_keys.append(mats[key])
                mapped_t = bed_remap[tris]
                bed_subs.append(mapped_t)
                bed_parts.append(dict(
                    mat=mats[key],
                    isbed=True,
                    v=v_bed,
                    n=n_bed,
                    uv=bm["uv"][bed_used],
                    i=mapped_t.flatten(),
                ))

            # Collect native CozyPillows and Books on top of the bed
            desc = [f"Bed[{bm['mats'][0]}]"]
            raw_props = []
            for rid2, r2, m2 in rends:
                if rid2 == rid:
                    continue
                name2 = m2["name"]
                if not (name2.startswith("CozyPillows") or name2.startswith("Book")):
                    continue
                if any(("unload" in mn.lower() or "holo" in mn.lower()) for mn in m2["mats"]):
                    continue
                used2 = np.unique(np.concatenate([s.flatten() for s in m2["subs"]]))
                d2 = m2["verts"][used2] - origin
                loc2 = np.stack([d2 @ X, d2[:, 1], d2 @ L], axis=1)
                nrm2 = np.stack([m2["nrm"][used2] @ X, m2["nrm"][used2][:, 1], m2["nrm"][used2] @ L], axis=1)
                nrm2 /= np.maximum(np.linalg.norm(nrm2, axis=1, keepdims=True), 1e-8)
                if not (
                    loc2[:, 0].min() >= -width * 0.5 - 0.02
                    and loc2[:, 0].max() <= width * 0.5 + 0.02
                    and loc2[:, 2].min() >= 0.10
                    and loc2[:, 2].max() <= length - 0.02
                    and loc2[:, 1].min() >= 0.48
                    and loc2[:, 1].max() <= 1.20
                ):
                    continue

                c2 = loc2.mean(axis=0)
                center = np.array([c2[0] * sw, c2[1] * sw, c2[2] * sl])
                v_prop = (loc2 - c2) * sw + center
                remap2 = -np.ones(len(m2["verts"]), np.int64)
                remap2[used2] = np.arange(len(used2))

                subs2 = []
                for si, tris in enumerate(m2["subs"]):
                    if not len(tris):
                        continue
                    pp = r2.m_Materials[si]
                    mo = pp.deref()
                    fname = PurePosixPath(mo.assets_file.name.replace("\\", "/")).name
                    key = (fname, mo.path_id)
                    mn = mo.read().m_Name
                    mats.setdefault(key, f"BED_{fname.replace('.assets', '')}_{mo.path_id}_{mn}")
                    part_mat_keys.append(mats[key])
                    subs2.append((mats[key], remap2[tris].flatten()))

                raw_props.append(dict(
                    label=name2,
                    is_head=(center[2] < 1.75),
                    align_plane=True,
                    v=v_prop,
                    n=nrm2,
                    uv=m2["uv"][used2],
                    subs=subs2,
                ))
                desc.append(f"{name2}[{m2['mats'][0]}]")

            # Add canonical Teddy on head pillow for every non-bare bed
            if raw_props:
                t_tris = teddy_m["subs"][0]
                t_used = np.unique(t_tris)
                t_remap = -np.ones(len(teddy_m["verts"]), np.int64)
                t_remap[t_used] = np.arange(len(t_used))
                tv = teddy_m["verts"][t_used]
                tn = teddy_m["nrm"][t_used]
                tl, th = tv.min(axis=0), tv.max(axis=0)
                tc = np.array([0.5 * (tl[0] + th[0]), tl[1], 0.5 * (tl[2] + th[2])])
                v_teddy = (tv - tc) * sw + np.array([-0.42 * sw, 0.72 * sw, 0.36 * sl])
                raw_props.append(dict(
                    label="Teddy(head)",
                    is_head=True,
                    align_plane=False,
                    v=v_teddy,
                    n=tn.copy(),
                    uv=teddy_m["uv"][t_used],
                    subs=[(teddy_mat_name, t_remap[t_tris].flatten())],
                ))
                desc.append(f"Teddy(head)[{teddy_mat_name}]")

            # Deduplicate before geometry cleanup so identical MiSide layouts share 1 slot
            sig_parts = [f"{p['label']}:{round(float(p['v'][:,0].mean()),2)},{round(float(p['v'][:,2].mean()),2)}" for p in raw_props]
            sig = hashlib.md5(("|".join(sorted(desc + sig_parts)) + "|" + "|".join(sorted(part_mat_keys))).encode()).hexdigest()
            dup = sig in sigs
            if dup:
                print(f"level{lv} bed rid={rid}: DUP of level{sigs[sig]}")
                continue
            sigs[sig] = lv

            # De-clip and snap every prop to the bed mesh heightfield
            up_tris, up_fn, up_area, t_min, t_max = build_upward_tris(v_bed, bed_subs)
            separate_props_xz(raw_props, pad=0.08)

            outparts = list(bed_parts)
            prop_logs = []
            for p in raw_props:
                min_clear = snap_prop_to_surface(p, up_tris, up_fn, up_area, t_min, t_max)
                assert min_clear >= 0.0, f"Prop {p['label']} in level{lv} clips bed: clear={min_clear}"
                lo_p, hi_p = p["v"].min(axis=0), p["v"].max(axis=0)
                prop_logs.append(f"{p['label']}(xz=[{lo_p[0]:.2f}..{hi_p[0]:.2f},{lo_p[2]:.2f}..{hi_p[2]:.2f}], clr={min_clear:.3f})")
                for mat_name, idx_flat in p["subs"]:
                    outparts.append(dict(
                        mat=mat_name,
                        isbed=False,
                        v=p["v"],
                        n=p["n"],
                        uv=p["uv"],
                        i=idx_flat,
                    ))

            # Verify pairwise 2D separation after final snap
            for i in range(len(raw_props)):
                for j in range(i + 1, len(raw_props)):
                    alo, ahi = raw_props[i]["v"].min(axis=0), raw_props[i]["v"].max(axis=0)
                    blo, bhi = raw_props[j]["v"].min(axis=0), raw_props[j]["v"].max(axis=0)
                    ox = min(ahi[0] - blo[0], bhi[0] - alo[0])
                    oz = min(ahi[2] - blo[2], bhi[2] - alo[2])
                    assert ox <= 0.0 or oz <= 0.0, f"level{lv} prop overlap {raw_props[i]['label']} vs {raw_props[j]['label']}: ox={ox:.3f} oz={oz:.3f}"

            print(f"level{lv} bed rid={rid}: W={width:.3f}->3.540 L={length:.3f}->7.478 props={prop_logs}")
            versions.append(dict(level=lv, width=float(TARGET_W), length=float(TARGET_L), parts=outparts))

    with (BUILD / "miside-beds.bin").open("wb") as f:
        f.write(b"MIBED001")
        f.write(struct.pack("<i", len(versions)))
        for ver in versions:
            f.write(struct.pack("<iffi", ver["level"], ver["width"], ver["length"], len(ver["parts"])))
            for p in ver["parts"]:
                nm = p["mat"].encode("utf-8")
                assert len(nm) < 128
                f.write(bytes([len(nm)]) + nm + bytes([1 if p["isbed"] else 0]))
                f.write(struct.pack("<i", len(p["v"])))
                f.write(p["v"].astype("<f4").tobytes())
                f.write(p["n"].astype("<f4").tobytes())
                f.write(p["uv"].astype("<f4").tobytes())
                f.write(struct.pack("<i", len(p["i"])))
                f.write(p["i"].astype("<i4").tobytes())

    with (BUILD / "miside-beds-materials.json").open("w", encoding="utf-8") as f:
        json.dump([dict(file=k[0], pathId=k[1], name=v) for k, v in mats.items()], f, indent=1)
    print("versions", len(versions), "materials", len(mats))


if __name__ == "__main__":
    main()
