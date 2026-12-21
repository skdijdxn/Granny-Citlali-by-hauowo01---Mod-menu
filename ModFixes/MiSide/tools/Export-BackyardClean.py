r"""Export a clean doorframe-free mesh for Granny's BackYard (level3 rid=8579)
into F:\Granny\ModFixes\MiSide\build\miside-backyard-clean.bin (magic MIBYD001, LoadMeshOnly format).

Drops ONLY the 28 interior/exterior Backdoor wooden doorframe triangles
(all 3 vertices strictly inside X=[19.50..19.82], Y=[13.30..18.96], Z=[-9.10..-5.34]),
preserving all 1,311 remaining backyard walls/ground/fence triangles in exact world coordinates.
"""
import struct
import sys
from pathlib import Path
import numpy as np

sys.path.insert(0, str(Path(__file__).resolve().parent))
from mslib import Scene

GRANNY_LEVEL3 = r"F:\Granny\Granny_Data\level3"
OUT_PATH = Path(r"F:\Granny\ModFixes\MiSide\build\miside-backyard-clean.bin")
BACKYARD_RID = 8579


def main():
    sg = Scene(GRANNY_LEVEL3)
    m = sg.mesh(BACKYARD_RID)
    assert m["name"] == "BackYard", f"Expected BackYard, got {m['name']}"
    v = m["verts"]
    n = m["nrm"]
    uv = m["uv"]

    cleaned_subs = []
    dropped_total = 0
    kept_total = 0
    for tris in m["subs"]:
        tv = v[tris]  # (N, 3, 3)
        in_frame = (
            (tv[:, :, 0] >= 19.50) & (tv[:, :, 0] <= 19.82) &
            (tv[:, :, 1] >= 13.30) & (tv[:, :, 1] <= 18.96) &
            (tv[:, :, 2] >= -9.10) & (tv[:, :, 2] <= -5.34)
        ).all(axis=1)
        dropped_total += int(in_frame.sum())
        kept = tris[~in_frame]
        kept_total += len(kept)
        cleaned_subs.append(kept)

    # Compact to only used vertices
    used = np.unique(np.concatenate([s.flatten() for s in cleaned_subs if len(s) > 0]))
    remap = np.full(len(v), -1, dtype=np.int32)
    remap[used] = np.arange(len(used), dtype=np.int32)
    cv = v[used].astype("<f4")
    cn = n[used].astype("<f4")
    cuv = uv[used].astype("<f4")
    csubs = [remap[s].flatten().astype("<i4") for s in cleaned_subs]

    OUT_PATH.parent.mkdir(parents=True, exist_ok=True)
    with OUT_PATH.open("wb") as f:
        f.write(b"MIBYD001")
        f.write(struct.pack("<ii", len(cv), len(csubs)))
        f.write(cv.tobytes())
        f.write(cn.tobytes())
        f.write(cuv.tobytes())
        for idx in csubs:
            f.write(struct.pack("<i", len(idx)))
            f.write(idx.tobytes())

    print(f"Wrote {OUT_PATH.name}: dropped={dropped_total} doorframe tris, kept={kept_total} tris, verts={len(cv)}, size={OUT_PATH.stat().st_size} bytes")


if __name__ == "__main__":
    main()
