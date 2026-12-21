"""Export only the rendered static-batch ranges, preserving other Granny meshes."""
import json
import struct
from pathlib import Path
import numpy as np
import UnityPy
from UnityPy.helpers.MeshHelper import MeshHandler

ROOT = Path("F:/Granny/ModFixes/MiSide")
env = UnityPy.load("F:/Granny/Granny_Data/level3")
objects = {obj.path_id: obj for obj in env.objects}
filters = {obj.read().m_GameObject.path_id: obj.read() for obj in env.objects if obj.type.name == "MeshFilter"}
records = []
for renderer_id, label in ((8527, "floor"), (8528, "walls"), (8529, "oldfloor"), (8533, "oldwalls"), (8542, "cellar"), (8584, "attic")):
    renderer = objects[renderer_id].read()
    mesh_object = filters[renderer.m_GameObject.path_id].m_Mesh.deref()
    source = mesh_object.read()
    handler = MeshHandler(source)
    handler.process()
    tree = objects[renderer_id].read_typetree()
    batch = tree["m_StaticBatchInfo"]
    submesh = batch["firstSubMesh"]
    triangles = np.array(handler.get_triangles()[submesh], dtype=np.int32)
    positions = np.array(handler.m_Vertices, dtype=np.float32)
    normals = np.array(handler.m_Normals, dtype=np.float32)
    uv = np.array(handler.m_UV0, dtype=np.float32)
    unique, remapped = np.unique(triangles.flatten(), return_inverse=True)
    positions, normals, uv = positions[unique], normals[unique], uv[unique]
    assert positions.shape[1] == 3 and uv.shape[1] >= 2
    output = ROOT / "build" / ("granny-" + label + "-surfaces.bin")
    with output.open("wb") as stream:
        stream.write(b"MISURF01")
        stream.write(struct.pack("<ii", len(positions), len(remapped)))
        stream.write(np.asarray(positions, dtype="<f4").tobytes())
        stream.write(np.asarray(normals, dtype="<f4").tobytes())
        stream.write(np.asarray(uv[:, :2], dtype="<f4").tobytes())
        stream.write(np.asarray(remapped, dtype="<i4").tobytes())
    records.append({"source": "level3", "renderer": renderer_id, "label": label, "meshPathID": mesh_object.path_id,
                    "gameObjectName": renderer.m_GameObject.read().m_Name,
                    "sourceMaterial": renderer.m_Materials[0].read().m_Name,
                    "batch": batch, "vertices": len(positions), "triangles": len(remapped)//3,
                    "worldBoundsMin": positions.min(axis=0).tolist(), "worldBoundsMax": positions.max(axis=0).tolist(),
                    "file": output.name})
(ROOT / "inspection" / "target-surface-export.json").write_text(json.dumps(records, indent=2))
print(json.dumps(records, indent=2))
