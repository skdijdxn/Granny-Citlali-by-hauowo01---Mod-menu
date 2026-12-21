r"""Export re-textured collapsible ceiling/floor trapdoor pieces (BrokenP1..BrokenP4) above Granny's Main Front Door.
Each piece preserves its exact Granny local vertices/pivot so its Rigidbody, Collider, and collapse script work 100% identically,
while splitting triangles into 3 MiSide DrawWorld submeshes with world-aligned UVs:
  - Submesh 0 (Bottom faces, world_ny < -0.5): Main Door Foyer Ceiling ('RoomWall', UV = world (x, z) / 4.0)
  - Submesh 1 (Top faces,    world_ny > +0.5): Attic Floor ('HallFloor', UV = world (x, z) / 2.5)
  - Submesh 2 (Crack edges,  |world_ny| <= 0.5): Wood crack edge ('PlinthHall', UV = ((x+z)/2.5, y/2.5))
Because BrokenP1..P4 are 4 jagged meshes rendered with Aihasto/DrawWorld, the crack outline remains sharp and clearly visible!

Output: F:\Granny\ModFixes\MiSide\build\miside-broken-floor.bin (magic MIBRK001)
"""
import struct
import sys
from pathlib import Path
import numpy as np
from UnityPy.helpers.MeshHelper import MeshHandler

sys.path.insert(0, str(Path(__file__).resolve().parent))
from mslib import Scene, world_mat

GRANNY_LEVEL3 = r"F:\Granny\Granny_Data\level3"
OUT_PATH = Path(r"F:\Granny\ModFixes\MiSide\build\miside-broken-floor.bin")
TARGET_RIDS = [7633, 7632, 7631, 7630]  # BrokenP1, BrokenP2, BrokenP3, BrokenP4


def main():
    S = Scene(GRANNY_LEVEL3)
    records = []
    for rid in TARGET_RIDS:
        go, r, tree, mats = S.info(rid)
        gp = r.m_GameObject.path_id
        M = world_mat(S.tf[gp])
        mf = S.filters[gp]
        mesh = mf.m_Mesh.deref().read()
        h = MeshHandler(mesh)
        h.process()

        lv = np.array(h.m_Vertices, dtype=np.float64)
        ln = np.array(h.m_Normals, dtype=np.float64) if h.m_Normals is not None and len(h.m_Normals) else np.zeros_like(lv)
        tris = np.concatenate([np.array(t, dtype=np.int32).reshape(-1, 3) for t in h.get_triangles()], axis=0)

        # World vertices & face normals for exact face classification and world-aligned UV tiling
        wv = (M[:3, :3] @ lv.T).T + M[:3, 3]
        a, b, c = wv[tris[:, 0]], wv[tris[:, 1]], wv[tris[:, 2]]
        fn = np.cross(b - a, c - a)
        fn = fn / np.maximum(np.linalg.norm(fn, axis=1, keepdims=True), 1e-8)

        # Duplicate per-triangle vertices so top, bottom, and crack edges have clean sharp normals (preserving DrawWorld crack outline!)
        out_v, out_n, out_uv = [], [], []
        subs = [[], [], []]
        v_off = 0
        for ti, (i0, i1, i2) in enumerate(tris):
            ny = float(fn[ti, 1])
            if ny < -0.5:
                sub_id = 0  # Bottom -> Main Door Foyer Ceiling (RoomWall, /4.0)
            elif ny > 0.5:
                sub_id = 1  # Top -> Attic Floor (HallFloor, /2.5)
            else:
                sub_id = 2  # Jagged crack edge -> PlinthHall

            # Local flat face normal so every crack edge gets crisp DrawWorld edge shading
            la, lb, lc = lv[i0], lv[i1], lv[i2]
            lfn = np.cross(lb - la, lc - la)
            lfl = np.linalg.norm(lfn)
            lfn = lfn / lfl if lfl > 1e-10 else ln[i0]

            for vi in (i0, i1, i2):
                out_v.append(lv[vi])
                out_n.append(lfn)
                wp = wv[vi]
                if sub_id == 0:
                    out_uv.append([wp[0] / 4.0, wp[2] / 4.0])
                elif sub_id == 1:
                    out_uv.append([wp[0] / 2.5, wp[2] / 2.5])
                else:
                    out_uv.append([(wp[0] + wp[2]) / 2.5, wp[1] / 2.5])
            subs[sub_id].extend([v_off, v_off + 1, v_off + 2])
            v_off += 3

        v_arr = np.array(out_v, dtype="<f4")
        n_arr = np.array(out_n, dtype="<f4")
        uv_arr = np.array(out_uv, dtype="<f4")
        sub_arrs = [np.array(s, dtype="<i4") for s in subs]
        print(f"  {go.m_Name:10s}: verts={len(v_arr):3d} sub_tris={[len(s)//3 for s in sub_arrs]} (bot=RoomWall, top=HallFloor, edge=PlinthHall)")
        records.append((go.m_Name, v_arr, n_arr, uv_arr, sub_arrs))

    OUT_PATH.parent.mkdir(parents=True, exist_ok=True)
    with OUT_PATH.open("wb") as f:
        f.write(b"MIBRK001")
        f.write(struct.pack("<i", len(records)))
        for nm, v_arr, n_arr, uv_arr, sub_arrs in records:
            nb = nm.encode("utf-8")
            f.write(struct.pack("<i", len(nb)))
            f.write(nb)
            f.write(struct.pack("<ii", len(v_arr), len(sub_arrs)))
            f.write(v_arr.tobytes())
            f.write(n_arr.tobytes())
            f.write(uv_arr.tobytes())
            for s in sub_arrs:
                f.write(struct.pack("<i", len(s)))
                f.write(s.tobytes())
    print(f"=> Wrote {OUT_PATH.name} ({len(records)} pieces, {OUT_PATH.stat().st_size} bytes)")


if __name__ == "__main__":
    main()
