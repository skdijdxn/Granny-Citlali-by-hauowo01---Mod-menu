r"""Export HSR Remembrance Book (f:\blender file 3.6\obj\hsr book.blend) into
F:\Granny\ModFixes\MiSide\build\miside-hsr-book.bin (magic MIHBK002).

Exports:
  1) Closed book mesh aligned to Granny's Book local space (Book_PL1..5, BookHand, dropped):
     - Chirality-preserving right-handed Blender -> left-handed Unity mapping:
         ux = -by (TOP +by -> -X, points UP in BookHand and UP lectern slope)
         uy = -bz (SPINE bz=0 -> +Y, FORE-EDGE bz=2.83 -> -Y)
         uz = -bx (FRONT COVER -bx -> +Z, faces PLAYER in BookHand and outward on lectern)
     - Centered on Granny Book local center (0.0, 0.685, 8.120), scale 22.6.
  2) 3 hinged lectern meshes pivoted at the spine (bx=0, by=0, bz=0 -> Unity 0,0,0):
     - Spine (Cover_M_01_JNT)
     - BackHalf (Cover_L + Page*_L + BeltAssA/B/C: rests flat on right half of lectern)
     - FrontHalf (Cover_R + PartA..D + Page*_R + BeltAssD/E/F + Cloth*: swings open -174 deg around +X!)
"""
import struct
import subprocess
import tempfile
from pathlib import Path

import numpy as np
from PIL import Image

BLENDER_EXE = r"F:\blender 5.1\blender.exe"
BLEND_FILE = r"f:\blender file 3.6\obj\hsr book.blend"
TEX_DIR = Path(r"F:\blender file 3.6\obj\hsr book\tex")
OUT_BIN = Path(r"F:\Granny\ModFixes\MiSide\build\miside-hsr-book.bin")

BLENDER_DUMP_SCRIPT = r"""
import sys, bpy, numpy as np
out_npz = sys.argv[sys.argv.index("--") + 1]
obj = bpy.data.objects["如我所书_mesh"]
deps = bpy.context.evaluated_depsgraph_get()
ev = obj.evaluated_get(deps)
me = ev.to_mesh()
me.calc_loop_triangles()

uv_layer = me.uv_layers[0] if len(me.uv_layers) > 0 else None
mat_names = [m.name if m else "" for m in me.materials]
mat_to_sub = {
    "书": 0,
    "特效": 0,
    "书页": 1,
    "书背": 1,
    "星星": 2,
}

# Classify each vertex into part: 0 = Spine, 1 = BackHalf (right on lectern), 2 = FrontHalf (swings open left!)
vg_names = [g.name for g in obj.vertex_groups]
vert_part = []
for v in obj.data.vertices:
    best_name = ""
    best_w = 0.0
    for g in v.groups:
        nm = vg_names[g.group]
        if nm in ("mmd_edge_scale", "mmd_vertex_order"):
            continue
        if g.weight > best_w:
            best_w = g.weight
            best_name = nm
    if best_name == "Cover_M_01_JNT":
        part = 0
    elif best_name.startswith("Cover_L") or best_name.startswith("PageA_L") or best_name.startswith("PageB_L") or \
         best_name.startswith("BeltAssA") or best_name.startswith("BeltAssB") or best_name.startswith("BeltAssC"):
        part = 1
    elif best_name.startswith("Cover_R") or best_name.startswith("Part") or \
         best_name.startswith("PageA_R") or best_name.startswith("PageB_R") or \
         best_name.startswith("BeltAssD") or best_name.startswith("BeltAssE") or best_name.startswith("BeltAssF") or \
         best_name.startswith("Cloth"):
        part = 2
    else:
        # Fallback by x sign: bx > +0.01 -> BackHalf (1), bx < -0.01 -> FrontHalf (2), else BackHalf (1)
        part = 2 if v.co.x < -0.005 else 1
    vert_part.append(part)

verts, norms, uvs = [], [], []
subs_all = [[], [], []]
subs_part = [[[], [], []], [[], [], []], [[], [], []]]
cache = {}
wmat = ev.matrix_world
nmat = wmat.to_3x3().inverted_safe().transposed()

for tri in me.loop_triangles:
    mname = mat_names[tri.material_index] if tri.material_index < len(mat_names) else ""
    sid = mat_to_sub.get(mname, 0)
    t_idx = []
    t_parts = []
    for li in tri.loops:
        loop = me.loops[li]
        vi = loop.vertex_index
        t_parts.append(vert_part[vi])
        wp = wmat @ me.vertices[vi].co
        wn = (nmat @ me.vertices[vi].normal).normalized()
        if uv_layer is not None:
            u0 = uv_layer.data[li].uv
            u, v = float(u0[0]), float(u0[1])
        else:
            u, v = 0.5, 0.5
        key = (vi, round(u * 4096), round(v * 4096), round(wn.x * 256), round(wn.y * 256), round(wn.z * 256))
        oid = cache.get(key)
        if oid is None:
            oid = len(verts)
            cache[key] = oid
            verts.append((float(wp.x), float(wp.y), float(wp.z)))
            norms.append((float(wn.x), float(wn.y), float(wn.z)))
            uvs.append((u, v))
        t_idx.append(oid)
    subs_all[sid].append(t_idx)
    # Majority vote for part (preferring Front/Back over Spine for boundary tris)
    if t_parts.count(0) == 3:
        p_id = 0
    elif t_parts.count(2) >= t_parts.count(1):
        p_id = 2
    else:
        p_id = 1
    subs_part[p_id][sid].append(t_idx)

ev.to_mesh_clear()
save_dict = dict(
    verts=np.array(verts, dtype=np.float64),
    norms=np.array(norms, dtype=np.float64),
    uvs=np.array(uvs, dtype=np.float64),
)
for si in range(3):
    save_dict[f"all_s{si}"] = np.array(subs_all[si], dtype=np.int32).reshape(-1, 3)
for pi in range(3):
    for si in range(3):
        save_dict[f"p{pi}_s{si}"] = np.array(subs_part[pi][si], dtype=np.int32).reshape(-1, 3)
np.savez(out_npz, **save_dict)
print(f"Dumped HSR book: verts={len(verts)}, all={[len(s) for s in subs_all]}, "
      f"spine={[len(s) for s in subs_part[0]]}, back={[len(s) for s in subs_part[1]]}, front={[len(s) for s in subs_part[2]]}")
"""


def load_tex_rgba(path: Path, max_dim: int = 1024) -> tuple[int, int, bytes]:
    im = Image.open(path).convert("RGBA")
    if max(im.size) > max_dim:
        sc = max_dim / max(im.size)
        nw = max(1, int(round(im.width * sc)))
        nh = max(1, int(round(im.height * sc)))
        rgb = im.convert("RGB").resize((nw, nh), Image.LANCZOS)
        a = im.getchannel("A").resize((nw, nh), Image.LANCZOS)
        im = Image.merge("RGBA", (*rgb.split(), a))
    im = im.transpose(Image.FLIP_TOP_BOTTOM)
    return im.width, im.height, im.tobytes()


def avg_dot(v: np.ndarray, n: np.ndarray, tris: np.ndarray) -> float:
    if len(tris) == 0:
        return 1.0
    v0, v1, v2 = v[tris[:, 0]], v[tris[:, 1]], v[tris[:, 2]]
    fn = np.cross(v1 - v0, v2 - v0)
    ln = np.linalg.norm(fn, axis=1, keepdims=True)
    ok = ln[:, 0] > 1e-10
    if not np.any(ok):
        return 1.0
    fn = fn[ok] / ln[ok]
    vn = (n[tris[ok, 0]] + n[tris[ok, 1]] + n[tris[ok, 2]]) / 3.0
    vln = np.linalg.norm(vn, axis=1, keepdims=True)
    vn = np.where(vln > 1e-8, vn / np.maximum(vln, 1e-8), fn)
    return float(np.mean(np.sum(fn * vn, axis=1)))


def compact_mesh(v_all: np.ndarray, n_all: np.ndarray, uv_all: np.ndarray, subs: list[np.ndarray]):
    used_list = [s.reshape(-1) for s in subs if len(s) > 0]
    if not used_list:
        return np.zeros((0, 3)), np.zeros((0, 3)), np.zeros((0, 2)), [np.zeros((0, 3), dtype=np.int32) for _ in subs]
    used = np.unique(np.concatenate(used_list))
    remap = np.full(len(v_all), -1, dtype=np.int32)
    remap[used] = np.arange(len(used), dtype=np.int32)
    v_c = v_all[used]
    n_c = n_all[used]
    uv_c = uv_all[used]
    s_c = []
    for s in subs:
        if len(s) == 0:
            s_c.append(np.zeros((0, 3), dtype=np.int32))
        else:
            t = remap[s]
            if avg_dot(v_c, n_c, t) < 0:
                t = t[:, [0, 2, 1]]
            s_c.append(t)
    return v_c, n_c, uv_c, s_c


def write_bin_mesh(f, v: np.ndarray, n: np.ndarray, uv: np.ndarray, subs: list[np.ndarray]):
    f.write(struct.pack("<ii", len(v), len(subs)))
    f.write(v.astype("<f4").tobytes())
    f.write(n.astype("<f4").tobytes())
    f.write(uv.astype("<f4").tobytes())
    for s in subs:
        flat = s.reshape(-1).astype("<i4")
        f.write(struct.pack("<i", len(flat)))
        f.write(flat.tobytes())


def main():
    with tempfile.TemporaryDirectory() as td:
        script_path = Path(td) / "dump_hsr_book.py"
        npz_path = Path(td) / "hsr_book.npz"
        script_path.write_text(BLENDER_DUMP_SCRIPT, encoding="utf-8")

        res = subprocess.run(
            [BLENDER_EXE, "--factory-startup", "-b", BLEND_FILE, "--python", str(script_path), "--", str(npz_path)],
            capture_output=True, text=True, check=True,
        )
        for line in res.stdout.splitlines():
            if "Dumped" in line or "Error" in line:
                print(line)
        with np.load(npz_path) as data:
            bv = data["verts"].copy()
            bn = data["norms"].copy()
            uv = data["uvs"].copy()
            subs_all = [data[f"all_s{si}"].astype(np.int32).copy() for si in range(3)]
            subs_parts = [[data[f"p{pi}_s{si}"].astype(np.int32).copy() for si in range(3)] for pi in range(3)]

    # Chirality-preserving Blender (RH) -> Unity (LH) mapping (det = -1):
    #   ux = -by  (TOP +by -> -X, upright in BookHand & lectern)
    #   uy = -bz  (SPINE bz=0 -> +Y, FORE-EDGE bz=2.83 -> -Y)
    #   uz = -bx  (FRONT COVER -bx -> +Z, faces player in BookHand & outward on lectern)
    v_rot = np.stack([-bv[:, 1], -bv[:, 2], -bv[:, 0]], axis=1)
    n_rot = np.stack([-bn[:, 1], -bn[:, 2], -bn[:, 0]], axis=1)
    n_len = np.linalg.norm(n_rot, axis=1, keepdims=True)
    n_rot = np.where(n_len > 1e-8, n_rot / np.maximum(n_len, 1e-8), np.array([[0.0, 0.0, 1.0]]))

    scale = 22.6

    # 1) Closed book mesh centered on Granny's Book local space (0.0, 0.685, 8.120)
    lo, hi = v_rot.min(axis=0), v_rot.max(axis=0)
    cen = 0.5 * (lo + hi)
    target_cen = np.array([0.0, 0.685, 8.120], dtype=np.float64)
    v_closed = (v_rot - cen) * scale + target_cen
    v_c, n_c, uv_c, s_c = compact_mesh(v_closed, n_rot, uv, subs_all)

    # 2) Hinged lectern parts pivoted at the spine (bx=0, by=0, bz=0 -> v_rot = 0,0,0)!
    #    Keep exact scale = 22.6 so bookScale = 0.0082 gives identical world size!
    #    Spine sits at Y=0, Z=0; cover extends along -Y (0 .. -63.9); thickness Z in [-8.0 .. +8.2].
    v_hinged = v_rot * scale
    part_meshes = []
    for pi, pname in enumerate(["Spine", "BackHalf", "FrontHalf"]):
        pv, pn, puv, ps = compact_mesh(v_hinged, n_rot, uv, subs_parts[pi])
        part_meshes.append((pv, pn, puv, ps))
        print(f"  Part {pname:10s}: verts={len(pv):4d} tris={[len(x) for x in ps]} lo={pv.min(0).round(2)} hi={pv.max(0).round(2)}")

    tex_specs = [
        (TEX_DIR / "Avatar_PlayerBoy_30_Skill_Book_Color.png", 0),
        (TEX_DIR / "Eff_Avatar_PlayerBoy_30_Skill11_Book_02.png", 0),
        (TEX_DIR / "Avatar_PlayerBoy_30_Skill_Book_2_Color_A.png", 1),
    ]
    textures = []
    for p, is_cutout in tex_specs:
        w, h, raw = load_tex_rgba(p, max_dim=1024)
        textures.append((w, h, is_cutout, raw))
        print(f"  Loaded texture {p.name}: {w}x{h} cutout={is_cutout} ({len(raw)} bytes)")

    OUT_BIN.parent.mkdir(parents=True, exist_ok=True)
    with OUT_BIN.open("wb") as f:
        f.write(b"MIHBK002")
        f.write(struct.pack("<i", len(textures)))
        for w, h, is_cutout, raw in textures:
            f.write(struct.pack("<iiii", w, h, is_cutout, len(raw)))
            f.write(raw)
        # 4 meshes: Closed, Spine, BackHalf, FrontHalf
        write_bin_mesh(f, v_c, n_c, uv_c, s_c)
        for pv, pn, puv, ps in part_meshes:
            write_bin_mesh(f, pv, pn, puv, ps)

    print(f"=> Wrote {OUT_BIN.name}: closed verts={len(v_c)}, tris={[len(s) for s in s_c]}, "
          f"lo={v_c.min(0).round(2)}, hi={v_c.max(0).round(2)} ({OUT_BIN.stat().st_size / (1024*1024):.2f} MB)")


if __name__ == "__main__":
    main()
