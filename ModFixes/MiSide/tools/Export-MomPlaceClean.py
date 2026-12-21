r"""Export a clean chain-free & shackle-free mesh for Granny's secret MomPlace room
(sharedassets3.assets pid=1312) into F:\Granny\ModFixes\MiSide\build\miside-momplace-clean.bin
using the standard ReadBinMesh format (magic MIMOM001).

Drops ONLY the 5 wall chain / shackle / anchor-plate connected components on the back wall
(local x < -0.315 and z > 0.015), preserving the room walls/floor/ceiling, Book pedestal,
wall lever box, and Sucrose/Klee wall paintings 100% intact with all original submeshes!
"""
import struct
from collections import deque
from pathlib import Path
import numpy as np
import UnityPy

GRANNY_ASSETS = Path(r"F:\Granny\Granny_Data\sharedassets3.assets")
OUT_PATH = Path(r"F:\Granny\ModFixes\MiSide\build\miside-momplace-clean.bin")
MOMPLACE_PID = 1312


def extract_mesh_arrays(mesh_obj):
    m = mesh_obj.read()
    # Read vertex attributes using UnityPy's mesh handler
    # UnityPy Mesh.export or m.m_VertexData via MeshHandler
    from UnityPy.export.MeshRenderer import MeshHandler
    mh = MeshHandler(m)
    mh.process()
    verts = np.array(mh.m_Vertices, dtype=np.float32).reshape(-1, 3)
    # UnityPy MeshHandler negates X for OBJ export in some versions — verify!
    # Wait: let's read directly from raw m_VertexData stream or verify against UnityPy's get_triangles!
    return m, mh


def read_raw_unity_mesh(mesh_obj):
    """Read exact unmodified Unity local-space vertices, normals, UVs, and per-submesh triangles."""
    m = mesh_obj.read()
    vd = m.m_VertexData
    vcount = vd.m_VertexCount
    raw = bytes(vd.m_DataSize)
    if not raw and m.m_StreamData and m.m_StreamData.size > 0:
        # Read from external .resS file
        res_path = GRANNY_ASSETS.parent / Path(m.m_StreamData.path).name
        with open(res_path, "rb") as rf:
            rf.seek(m.m_StreamData.offset)
            raw = rf.read(m.m_StreamData.size)

    # Parse channel offsets and strides
    channels = vd.m_Channels
    # Compute stream strides
    stream_sizes = {}
    fmt_sizes = {0: 4, 1: 2, 2: 1, 3: 1, 4: 2, 5: 2, 6: 1, 7: 1, 8: 2, 9: 2, 10: 4, 11: 4}
    for ch in channels:
        dim = ch.dimension & 0xF
        if dim == 0:
            continue
        end = ch.offset + dim * fmt_sizes.get(ch.format, 4)
        stream_sizes[ch.stream] = max(stream_sizes.get(ch.stream, 0), end)

    stream_offsets = {}
    cur = 0
    for s in sorted(stream_sizes.keys()):
        # 16-byte aligned in Unity 2019+
        stream_offsets[s] = cur
        cur += ((stream_sizes[s] * vcount + 15) // 16) * 16

    def read_channel(ch_idx, comp):
        ch = channels[ch_idx]
        dim = ch.dimension & 0xF
        if dim == 0:
            return None
        s_off = stream_offsets[ch.stream]
        stride = stream_sizes[ch.stream]
        c_off = ch.offset
        out = np.zeros((vcount, comp), dtype=np.float32)
        if ch.format == 0:  # float32
            for i in range(vcount):
                base = s_off + i * stride + c_off
                out[i] = struct.unpack_from(f"<{comp}f", raw, base)
        elif ch.format == 1:  # float16
            for i in range(vcount):
                base = s_off + i * stride + c_off
                out[i] = np.frombuffer(raw, dtype=np.float16, count=comp, offset=base).astype(np.float32)
        else:
            raise ValueError(f"Unsupported channel {ch_idx} format {ch.format}")
        return out

    verts = read_channel(0, 3)
    nrms = read_channel(1, 3)
    if nrms is None:
        nrms = np.tile(np.array([0.0, 1.0, 0.0], dtype=np.float32), (vcount, 1))
    # UV0 is channel 4 in Unity 2018+
    uvs = read_channel(4, 2)
    if uvs is None:
        uvs = np.zeros((vcount, 2), dtype=np.float32)

    ib = bytes(m.m_IndexBuffer)
    idx_dtype = np.uint16 if m.m_IndexFormat == 0 else np.uint32
    all_idx = np.frombuffer(ib, dtype=idx_dtype).astype(np.int32)

    subs = []
    for sm in m.m_SubMeshes:
        first = sm.firstByte // (2 if m.m_IndexFormat == 0 else 4)
        cnt = sm.indexCount
        subs.append(all_idx[first:first + cnt].reshape(-1, 3).copy())
    return verts, nrms, uvs, subs


def main():
    env = UnityPy.load(str(GRANNY_ASSETS))
    target = None
    for o in env.objects:
        if o.path_id == MOMPLACE_PID and o.type.name == "Mesh":
            target = o
            break
    assert target is not None, f"Mesh pid={MOMPLACE_PID} not found in {GRANNY_ASSETS}"

    verts, nrms, uvs, subs = read_raw_unity_mesh(target)
    total_tris_before = sum(len(s) for s in subs)
    print(f"Loaded MomPlace pid={MOMPLACE_PID}: verts={len(verts)}, submeshes={len(subs)}, tris={total_tris_before}")

    # Build triangle list across all submeshes and find spatial connected components
    all_tris = []
    sub_ids = []
    for si, sm in enumerate(subs):
        for t in sm:
            all_tris.append(t)
            sub_ids.append(si)
    all_tris = np.array(all_tris, dtype=np.int32)
    sub_ids = np.array(sub_ids, dtype=np.int32)

    # Quantize vertex positions to 1e-4 so welded/split-UV triangles of the same physical piece connect
    q = np.round(verts * 10000.0).astype(np.int64)
    pos_to_tris = {}
    for ti, t in enumerate(all_tris):
        for vi in t:
            key = (int(q[vi, 0]), int(q[vi, 1]), int(q[vi, 2]))
            pos_to_tris.setdefault(key, []).append(ti)

    visited = np.zeros(len(all_tris), dtype=bool)
    drop_tri = np.zeros(len(all_tris), dtype=bool)
    comp_id = 0
    dropped_comps = 0
    for start in range(len(all_tris)):
        if visited[start]:
            continue
        comp = []
        dq = deque([start])
        visited[start] = True
        while dq:
            cur = dq.popleft()
            comp.append(cur)
            for vi in all_tris[cur]:
                key = (int(q[vi, 0]), int(q[vi, 1]), int(q[vi, 2]))
                for nb in pos_to_tris[key]:
                    if not visited[nb]:
                        visited[nb] = True
                        dq.append(nb)
        c_pts = verts[all_tris[comp].flatten()]
        lo = c_pts.min(axis=0)
        hi = c_pts.max(axis=0)
        # Chains, shackles, and wall anchor plates all live strictly in local x < -0.315 and z > 0.015
        is_chain = bool(hi[0] < -0.315 and lo[2] > 0.015)
        if is_chain:
            drop_tri[comp] = True
            dropped_comps += 1
        print(f"  comp#{comp_id:2d}: tris={len(comp):4d} sub={sorted(set(int(sub_ids[i]) for i in comp))} "
              f"x=[{lo[0]:+.4f}..{hi[0]:+.4f}] y=[{lo[1]:+.4f}..{hi[1]:+.4f}] z=[{lo[2]:+.4f}..{hi[2]:+.4f}] "
              f"{'-> DROP (chain/shackle)' if is_chain else '-> KEEP'}")
        comp_id += 1

    assert int(drop_tri.sum()) == 2496 and total_tris_before - int(drop_tri.sum()) == 212, (
        f"Expected 2496 dropped chain tris and 212 kept tris, got drop={int(drop_tri.sum())}"
    )

    # Rebuild clean submeshes & compact vertex array (preserving submesh indices 0..N-1!)
    keep_subs = []
    used_verts = set()
    for si in range(len(subs)):
        mask = (sub_ids == si) & (~drop_tri)
        sm_tris = all_tris[mask]
        keep_subs.append(sm_tris)
        if len(sm_tris) > 0:
            used_verts.update(sm_tris.flatten().tolist())

    used_sorted = np.array(sorted(used_verts), dtype=np.int32)
    remap = np.full(len(verts), -1, dtype=np.int32)
    remap[used_sorted] = np.arange(len(used_sorted), dtype=np.int32)

    out_v = verts[used_sorted]
    out_n = nrms[used_sorted]
    out_u = uvs[used_sorted]
    out_subs = [remap[sm].astype(np.int32) if len(sm) > 0 else np.zeros((0, 3), dtype=np.int32) for sm in keep_subs]

    OUT_PATH.parent.mkdir(parents=True, exist_ok=True)
    with open(OUT_PATH, "wb") as f:
        f.write(b"MIMOM001")
        f.write(struct.pack("<ii", len(out_v), len(out_subs)))
        f.write(out_v.astype("<f4").tobytes())
        f.write(out_n.astype("<f4").tobytes())
        f.write(out_u.astype("<f4").tobytes())
        for sm in out_subs:
            flat = sm.reshape(-1).astype("<i4")
            f.write(struct.pack("<i", len(flat)))
            f.write(flat.tobytes())

    total_tris_after = sum(len(s) for s in out_subs)
    print(f"=> Wrote {OUT_PATH}: verts={len(out_v)}, submeshes={len(out_subs)}, tris={total_tris_after} "
          f"(dropped {total_tris_before - total_tris_after} chain/shackle tris, {OUT_PATH.stat().st_size} bytes)")


if __name__ == "__main__":
    main()
