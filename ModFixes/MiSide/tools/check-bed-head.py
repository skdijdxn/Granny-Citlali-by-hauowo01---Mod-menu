import sys
sys.path.insert(0, ".")
from mslib import *

ROOT = r"F:\SteamLibrary\steamapps\common\MiSide\MiSideFull_Data"
for lv in [4, 6, 8, 9, 12, 13, 14, 19, 21]:
    S = Scene(f"{ROOT}\\level{lv}")
    for rid, _ in S.renderers():
        go, r, tree, mats = S.info(rid)
        if go.m_Name != "Bed":
            continue
        m = S.mesh(rid)
        lo, hi = S.bounds(m)
        ext = hi - lo
        ax = 0 if ext[0] > ext[2] else 2
        idx = np.unique(np.concatenate([s.flatten() for s in m["subs"]]))
        v = m["verts"][idx]
        # Headboard vertices are high (y > lo[1] + 0.65)
        tall = v[v[:, 1] > lo[1] + 0.65]
        mid = (lo[ax] + hi[ax]) * 0.5
        near_min = (tall[:, ax] < mid).sum()
        near_max = (tall[:, ax] > mid).sum()
        max_y_min = v[v[:, ax] < lo[ax] + 0.4, 1].max()
        max_y_max = v[v[:, ax] > hi[ax] - 0.4, 1].max()
        print(f"L{lv} ax={'x' if ax==0 else 'z'} lo={lo[ax]:.2f} hi={hi[ax]:.2f} tall_min={near_min} tall_max={near_max} ymax_min={max_y_min:.2f} ymax_max={max_y_max:.2f}")
