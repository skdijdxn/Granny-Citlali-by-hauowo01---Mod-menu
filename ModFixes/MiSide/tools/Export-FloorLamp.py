r"""Export MiSide's BigLamp (rid=8816 from level9, mat 'BigLamp') in Granny Lampa's exact local coordinate space
so it drops 1:1 onto Granny's default knockable floor lamps (LampaVR, RumBVLampa, LampaSR2), keeping their
original Rigidbody, Colliders, and fall-noise MonoBehaviour 100% intact!

Granny Lampa local transform:
  scale = (0.440, 0.440, 0.285), rot = -90 deg around X -> (lx, ly, lz) -> world (lx*0.44, lz*0.285, -ly*0.44)
  original height = 17.166 * 0.285 = 4.892 world units.

Output: F:\Granny\ModFixes\MiSide\build\miside-floor-lamp.bin (magic MILMP001)
"""
import struct
import sys
from pathlib import Path
import numpy as np

sys.path.insert(0, str(Path(__file__).resolve().parent))
from mslib import Scene

LEVEL9 = r"F:\SteamLibrary\steamapps\common\MiSide\MiSideFull_Data\level9"
OUT_PATH = Path(r"F:\Granny\ModFixes\MiSide\build\miside-floor-lamp.bin")

SX, SY, SZ = 0.440, 0.440, 0.285
WORLD_SCALE = 2.45  # BigLamp native H=1.834 -> 4.49 world units (matches Granny Lampa 4.89 height & shade proportions!)


def avg_dot(v, n, t):
    a, b, c = v[t[:, 0]], v[t[:, 1]], v[t[:, 2]]
    fn = np.cross(b - a, c - a)
    fl = np.linalg.norm(fn, axis=1, keepdims=True)
    ok = fl[:, 0] > 1e-10
    fn = fn[ok] / fl[ok]
    vn = n[t[ok]].mean(axis=1)
    vn = vn / np.maximum(np.linalg.norm(vn, axis=1, keepdims=True), 1e-10)
    return float(np.mean(np.sum(fn * vn, axis=1)))


def main():
    s9 = Scene(LEVEL9)
    m = s9.mesh(8816)
    v, n, uv, tris = m["verts"], m["nrm"], m["uv"], m["subs"][0].copy()
    lo, hi = v.min(0), v.max(0)
    # Center around the circular floor base (vertices near bottom Y <= lo.y + 0.08) so lamp stands centered on pivot!
    base_mask = v[:, 1] <= lo[1] + 0.08
    cx = float(0.5 * (v[base_mask, 0].min() + v[base_mask, 0].max()))
    cz = float(0.5 * (v[base_mask, 2].min() + v[base_mask, 2].max()))
    cy0 = float(lo[1])

    # Transform to Granny Lampa local space:
    # world (+X, +Y_up, +Z) = (lx*SX, lz*SZ, -ly*SY)
    # => lx = wx / SX, ly = -wz / SY, lz = wy / SZ
    lx = (v[:, 0] - cx) * WORLD_SCALE / SX
    ly = -(v[:, 2] - cz) * WORLD_SCALE / SY
    lz = (v[:, 1] - cy0) * WORLD_SCALE / SZ
    lv = np.stack([lx, ly, lz], axis=1)

    # Normal inverse-transpose for non-uniform scale (1/SX, 1/SY, 1/SZ): multiply by (SX, SY, SZ)
    lnx = n[:, 0] * SX
    lny = -n[:, 2] * SY
    lnz = n[:, 1] * SZ
    ln = np.stack([lnx, lny, lnz], axis=1)
    ln = ln / np.maximum(np.linalg.norm(ln, axis=1, keepdims=True), 1e-8)

    dot = avg_dot(lv, ln, tris)
    if dot < 0:
        tris = tris[:, [0, 2, 1]]
        dot = avg_dot(lv, ln, tris)
    print(f"BigLamp -> Lampa local space: verts={len(lv)}, tris={len(tris)}, dot={dot:.3f}")
    print(f"  local lo={lv.min(0).round(3)}, hi={lv.max(0).round(3)}")
    print(f"  world size=({(lv[:,0].max()-lv[:,0].min())*SX:.2f}, {(lv[:,2].max()-lv[:,2].min())*SZ:.2f}, {(lv[:,1].max()-lv[:,1].min())*SY:.2f})")
    assert dot > 0.75

    idx = tris.flatten().astype("<i4")
    OUT_PATH.parent.mkdir(parents=True, exist_ok=True)
    with OUT_PATH.open("wb") as f:
        f.write(b"MILMP001")
        f.write(struct.pack("<ii", len(lv), 1))
        f.write(lv.astype("<f4").tobytes())
        f.write(ln.astype("<f4").tobytes())
        f.write(uv.astype("<f4").tobytes())
        f.write(struct.pack("<i", len(idx)))
        f.write(idx.tobytes())
    print(f"=> Wrote {OUT_PATH.name} ({OUT_PATH.stat().st_size} bytes)")


if __name__ == "__main__":
    main()
