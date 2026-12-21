"""Export Granny 3 Slendrina (mesh + hair + textures + blood overlay + 5 AudioClips)
into build/miside-slendrina.bin and scratch Unity project for miside-slendrina.bundle."""
import struct
from pathlib import Path
import UnityPy
from UnityPy.helpers.MeshHelper import MeshHandler
import numpy as np
from PIL import Image

G3_ROOT = Path(r"F:\Granny 3\Granny 3_Data")
OUT_BIN = Path(r"F:\Granny\ModFixes\MiSide\build\miside-slendrina.bin")
UNITY_AUDIO_DIR = Path(r"C:\Users\hauxn\.gemini\antigravity\brain\db992fd1-358f-43f3-b76e-90ef3652c3fd\scratch\AudioBundleProj\Assets\SlendrinaAudio")


def quat_to_mat(q):
    x, y, z, w = q.x, q.y, q.z, q.w
    return np.array([
        [1 - 2 * (y * y + z * z), 2 * (x * y - z * w), 2 * (x * z + y * w)],
        [2 * (x * y + z * w), 1 - 2 * (x * x + z * z), 2 * (y * z - x * w)],
        [2 * (x * z - y * w), 2 * (y * z + x * w), 1 - 2 * (x * x + y * y)],
    ], dtype=np.float64)


def trs_mat(t):
    M = np.eye(4, dtype=np.float64)
    R = quat_to_mat(t.m_LocalRotation)
    S = np.diag([t.m_LocalScale.x, t.m_LocalScale.y, t.m_LocalScale.z])
    M[:3, :3] = R @ S
    M[:3, 3] = [t.m_LocalPosition.x, t.m_LocalPosition.y, t.m_LocalPosition.z]
    return M


def extract_mesh_flat(m):
    h = MeshHandler(m)
    h.process()
    v = np.asarray(h.m_Vertices, dtype=np.float64)[:, :3]
    n = np.asarray(h.m_Normals, dtype=np.float64)[:, :3]
    uv = np.asarray(h.m_UV0, dtype=np.float64)[:, :2]
    # Flatten all submesh triangle indices reliably
    tris_raw = h.get_triangles()
    all_idx = []
    for sub in tris_raw:
        arr = np.asarray(sub, dtype=np.int32).reshape(-1)
        all_idx.append(arr)
    idx = np.concatenate(all_idx, axis=0).reshape(-1, 3)
    return v, n, uv, idx


def transform_mesh(v, n, idx, M, y_shift):
    vh = np.hstack([v, np.ones((len(v), 1), dtype=np.float64)])
    vp = (M @ vh.T).T[:, :3]
    vp[:, 1] += y_shift
    # Normal matrix = inv(M[:3,:3]).T
    Nmat = np.linalg.inv(M[:3, :3]).T
    np_out = (Nmat @ n.T).T
    np_out /= np.maximum(np.linalg.norm(np_out, axis=1, keepdims=True), 1e-8)
    # Ensure triangle winding agrees with transformed normals
    det = np.linalg.det(M[:3, :3])
    out_idx = idx[:, [0, 2, 1]] if det < 0 else idx.copy()
    e1 = vp[out_idx[:, 1]] - vp[out_idx[:, 0]]
    e2 = vp[out_idx[:, 2]] - vp[out_idx[:, 0]]
    fn = np.cross(e1, e2)
    fn /= np.maximum(np.linalg.norm(fn, axis=1, keepdims=True), 1e-8)
    an = np_out[out_idx].mean(axis=1)
    an /= np.maximum(np.linalg.norm(an, axis=1, keepdims=True), 1e-8)
    avg_d = float((fn * an).sum(axis=1).mean())
    if avg_d < 0:
        out_idx = out_idx[:, [0, 2, 1]]
        avg_d = -avg_d
    return vp.astype("<f4"), np_out.astype("<f4"), out_idx.reshape(-1).astype("<i4"), avg_d


def write_tex_rgba(f, im: Image.Image):
    im = im.convert("RGBA")
    flipped = im.transpose(Image.Transpose.FLIP_TOP_BOTTOM)
    raw = flipped.tobytes("raw", "RGBA")
    f.write(struct.pack("<iii", im.width, im.height, len(raw)))
    f.write(raw)


def main():
    sa2 = UnityPy.load(str(G3_ROOT / "sharedassets2.assets"))
    blood_tex = None
    UNITY_AUDIO_DIR.mkdir(parents=True, exist_ok=True)
    want_audio = {"SlendrinaSeeFar", "SlendrinaSeeNear2", "SlendrinaSeeLoop", "Slendrina2", "MonsterScream"}
    exported_audio = set()
    for o in sa2.objects:
        if o.type.name == "Texture2D" and o.peek_name() == "BloodScreenNY3":
            blood_tex = o.read().image.convert("RGBA")
        elif o.type.name == "AudioClip" and o.peek_name() in want_audio and o.peek_name() not in exported_audio:
            nm = o.peek_name()
            out_wav = UNITY_AUDIO_DIR / f"{nm}.wav"
            if out_wav.is_file() and out_wav.stat().st_size > 1000:
                exported_audio.add(nm)
                continue
            clip = o.read()
            for fname, wav_bytes in clip.samples.items():
                out_wav.write_bytes(wav_bytes)
                exported_audio.add(clip.m_Name)
                print(f"Exported G3 audio: {out_wav.name} ({len(wav_bytes)} bytes)")
    audio_count = len(exported_audio)

    e2 = UnityPy.load(str(G3_ROOT / "level2"))
    obs2 = {o.path_id: o for o in e2.objects}
    t_by_go = {}
    for o in e2.objects:
        if o.type.name == "Transform":
            t = o.read()
            t_by_go[t.m_GameObject.path_id] = o.path_id

    def world_mat(t_pid):
        t = obs2[t_pid].read()
        M = trs_mat(t)
        if t.m_Father.path_id in obs2:
            return world_mat(t.m_Father.path_id) @ M
        return M

    slend_parent_M = slend_mesh_M = hair_mesh_M = None
    for o in e2.objects:
        if o.type.name == "GameObject":
            g = o.read()
            if g.m_Name == "SlendrinaParent":
                slend_parent_M = world_mat(t_by_go[o.path_id])
            elif g.m_Name == "SlendrinaMonster":
                slend_mesh_M = world_mat(t_by_go[o.path_id])
            elif g.m_Name == "Hair":
                comps = [obs2[c.component.path_id].type.name for c in g.m_Component if c.component.path_id in obs2]
                if "MeshRenderer" in comps:
                    hair_mesh_M = world_mat(t_by_go[o.path_id])

    assert slend_parent_M is not None and slend_mesh_M is not None and hair_mesh_M is not None
    invP = np.linalg.inv(slend_parent_M)
    P_scale = np.diag([1.0, 4.630, 1.0, 1.0])
    # Rotate 180 deg around Y if needed? Let's check face direction (+Z vs -Z) first!
    M_body = P_scale @ invP @ slend_mesh_M
    M_hair = P_scale @ invP @ hair_mesh_M

    sa1 = UnityPy.load(str(G3_ROOT / "sharedassets1.assets"))
    body_mesh = hair_mesh = body_tex = hair_tex = None
    for o in sa1.objects:
        if o.type.name == "Mesh":
            nm = o.peek_name()
            if nm == "SlendrinaMonster-POLY_REDUCED":
                body_mesh = o.read()
            elif nm == "Hair":
                m = o.read()
                if m.m_VertexData.m_VertexCount > 1000:
                    hair_mesh = m
        elif o.type.name == "Texture2D":
            nm = o.peek_name()
            if nm == "SlendrinaTextureMenu":
                body_tex = o.read().image.convert("RGBA")
            elif nm == "SlendrinaHairMenu":
                hair_tex = o.read().image.convert("RGBA")

    assert body_mesh and hair_mesh and body_tex and hair_tex and blood_tex and audio_count == 5

    bv, bn, buv, bidx = extract_mesh_flat(body_mesh)
    hv, hn, huv, hidx = extract_mesh_flat(hair_mesh)

    # Shift Y so feet rest cleanly at local Y = 0.0
    bvh = np.hstack([bv, np.ones((len(bv), 1))])
    b_raw_y_min = float((M_body @ bvh.T).T[:, 1].min())
    y_shift = -b_raw_y_min

    bv_out, bn_out, bidx_out, b_dot = transform_mesh(bv, bn, bidx, M_body, y_shift)
    hv_out, hn_out, hidx_out, h_dot = transform_mesh(hv, hn, hidx, M_hair, y_shift)

    # Check which Z direction Slendrina's face normals point (vertices near top head Y > 3.5)
    head_mask = bv_out[:, 1] > 3.5
    print(f"Body: verts={len(bv_out)} tris={len(bidx_out)//3} dot={b_dot:.3f} lo={np.round(bv_out.min(0),3)} hi={np.round(bv_out.max(0),3)}")
    print(f"Hair: verts={len(hv_out)} tris={len(hidx_out)//3} dot={h_dot:.3f} lo={np.round(hv_out.min(0),3)} hi={np.round(hv_out.max(0),3)}")
    print(f"Head center Z={bv_out[head_mask,2].mean():.3f} SlendrinaEyes Z in G3=+0.24 -> faces +Z!")

    # Pack single 2-submesh mesh: sub0 = Body (SlendrinaTextureMenu), sub1 = Hair (SlendrinaHairMenu)
    all_v = np.concatenate([bv_out, hv_out], axis=0).astype("<f4")
    all_n = np.concatenate([bn_out, hn_out], axis=0).astype("<f4")
    all_uv = np.concatenate([buv.astype("<f4"), huv.astype("<f4")], axis=0).astype("<f4")
    sub0 = bidx_out.astype("<i4")
    sub1 = (hidx_out + len(bv_out)).astype("<i4")

    OUT_BIN.parent.mkdir(parents=True, exist_ok=True)
    with OUT_BIN.open("wb") as f:
        f.write(b"MISLD001")
        f.write(struct.pack("<ii", len(all_v), 2))
        f.write(all_v.tobytes())
        f.write(all_n.tobytes())
        f.write(all_uv.tobytes())
        f.write(struct.pack("<i", len(sub0)))
        f.write(sub0.tobytes())
        f.write(struct.pack("<i", len(sub1)))
        f.write(sub1.tobytes())
        write_tex_rgba(f, body_tex)
        write_tex_rgba(f, hair_tex)
        write_tex_rgba(f, blood_tex)
    print(f"Wrote {OUT_BIN.name}: verts={len(all_v)} sub_tris={[len(sub0)//3, len(sub1)//3]} bytes={OUT_BIN.stat().st_size}")


if __name__ == "__main__":
    main()
