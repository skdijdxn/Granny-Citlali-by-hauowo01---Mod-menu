"""Export MiSide's native 3-blade ceiling fan+lamp (RoomFloorLamp + RoomFloorLampVent) from level21 assets."""
import hashlib
import json
import struct
from pathlib import Path
import numpy as np
import UnityPy
from UnityPy.helpers.MeshHelper import MeshHandler

ROOT = Path(r"F:\SteamLibrary\steamapps\common\MiSide\MiSideFull_Data")
OUT = Path(r"F:\Granny\ModFixes\MiSide\build\miside-ceiling-fan.bin")
REPORT = Path(r"F:\Granny\ModFixes\MiSide\inspection\ceiling-fan-export.json")


def read_mesh(asset_file: str, path_id: int, expected_name: str):
    env = UnityPy.load(str(ROOT / asset_file))
    obj = next(o for o in env.objects if o.path_id == path_id)
    mesh = obj.read()
    assert mesh.m_Name == expected_name, f"Expected {expected_name}, got {mesh.m_Name}"
    h = MeshHandler(mesh)
    h.process()
    verts = np.asarray(h.m_Vertices, dtype=np.float32)[:, :3]
    norms = np.asarray(h.m_Normals, dtype=np.float32)[:, :3]
    uvs = np.asarray(h.m_UV0, dtype=np.float32)[:, :2]
    assert verts.shape == (len(verts), 3), verts.shape
    assert norms.shape == (len(verts), 3), norms.shape
    assert uvs.shape == (len(verts), 2), uvs.shape
    all_tris = h.get_triangles()
    subs = [np.asarray(t, dtype=np.int32).reshape(-1) for t in all_tris]
    return verts, norms, uvs, subs


def write_mesh(f, verts, norms, uvs, subs):
    f.write(struct.pack("<ii", len(verts), len(subs)))
    f.write(verts.astype("<f4").tobytes())
    f.write(norms.astype("<f4").tobytes())
    f.write(uvs.astype("<f4").tobytes())
    for idx in subs:
        f.write(struct.pack("<i", idx.size))
        f.write(idx.astype("<i4").tobytes())


def main():
    body = read_mesh("sharedassets6.assets", 51, "RoomFloorLamp")
    rotor = read_mesh("sharedassets4.assets", 599, "RoomFloorLampVent")

    OUT.parent.mkdir(parents=True, exist_ok=True)
    with OUT.open("wb") as f:
        f.write(b"MIFAN002")
        f.write(struct.pack("<i", 2))
        write_mesh(f, *body)
        write_mesh(f, *rotor)

    report = {
        "format": "MIFAN002",
        "source": "MiSide level21 RoomFloorLamp + RoomFloorLampVent",
        "material": {"file": "sharedassets4.assets", "path_id": 181, "name": "RoomFloorLamp"},
        "animation": {"file": "sharedassets4.assets", "path_id": 716, "name": "RoomFloorLamp", "axis": "localZ", "degreesPerSecond": 45.0, "periodSeconds": 8.0},
        "body": {
            "file": "sharedassets6.assets",
            "path_id": 51,
            "vertices": int(len(body[0])),
            "triangles": [int(s.size // 3) for s in body[3]],
            "boundsLocal": [body[0].min(0).tolist(), body[0].max(0).tolist()],
        },
        "rotor": {
            "file": "sharedassets4.assets",
            "path_id": 599,
            "vertices": int(len(rotor[0])),
            "triangles": [int(s.size // 3) for s in rotor[3]],
            "boundsLocal": [rotor[0].min(0).tolist(), rotor[0].max(0).tolist()],
        },
        "payloadBytes": OUT.stat().st_size,
        "sha256": hashlib.sha256(OUT.read_bytes()).hexdigest(),
    }
    REPORT.parent.mkdir(parents=True, exist_ok=True)
    REPORT.write_text(json.dumps(report, indent=2), encoding="utf-8")
    print(json.dumps(report, indent=2))


if __name__ == "__main__":
    main()
