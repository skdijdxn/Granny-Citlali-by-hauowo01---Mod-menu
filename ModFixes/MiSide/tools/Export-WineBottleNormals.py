"""Export area-weighted normals for Granny's unchanged native Vas mesh.

The runtime patch can clone the readable mesh and assign this single channel.
No source asset, vertex position, UV, tangent, or index is modified here.
"""
import argparse
import hashlib
import json
import pathlib
import struct

import numpy as np
import UnityPy


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("--root", type=pathlib.Path, default=pathlib.Path(__file__).resolve().parents[3])
    args = parser.parse_args()
    project = args.root / "ModFixes" / "MiSide"
    source = args.root / "Granny_Data" / "sharedassets3.assets"
    env = UnityPy.load(str(source))
    obj = next(item for item in env.objects if item.path_id == 1114)
    mesh = obj.read_typetree()
    vertex_data = mesh["m_VertexData"]
    count = vertex_data["m_VertexCount"]
    raw = bytes(vertex_data["m_DataSize"])
    stride = len(raw) // count
    channels = vertex_data["m_Channels"]
    assert stride == 56 and channels[0]["offset"] == 0 and channels[1]["offset"] == 12
    assert all(channels[index]["format"] == 0 and channels[index]["dimension"] == 3 for index in [0, 1])
    vertices = np.ndarray((count, 3), dtype="<f4", buffer=raw, offset=0, strides=(stride, 4)).astype(np.float64)
    original_normals = np.ndarray((count, 3), dtype="<f4", buffer=raw, offset=12, strides=(stride, 4))
    assert np.isfinite(vertices).all()
    assert np.count_nonzero(original_normals) == 0, "Source normal channel changed; inspect before applying."
    assert mesh["m_IndexFormat"] == 0
    index_bytes = bytes(mesh["m_IndexBuffer"])
    normals = np.zeros((count, 3), dtype=np.float64)
    triangle_count = 0
    degenerate_count = 0
    for submesh in mesh["m_SubMeshes"]:
        assert submesh["topology"] == 0 and submesh["indexCount"] % 3 == 0
        indices = np.frombuffer(index_bytes, dtype="<u2", count=submesh["indexCount"], offset=submesh["firstByte"]).astype(np.int64)
        indices += submesh["baseVertex"]
        assert indices.min() >= 0 and indices.max() < count
        triangles = indices.reshape(-1, 3)
        faces = np.cross(vertices[triangles[:, 1]] - vertices[triangles[:, 0]], vertices[triangles[:, 2]] - vertices[triangles[:, 0]])
        degenerate_count += int(np.count_nonzero(np.linalg.norm(faces, axis=1) < 1e-12))
        for corner in range(3):
            np.add.at(normals, triangles[:, corner], faces)
        triangle_count += len(triangles)
    lengths = np.linalg.norm(normals, axis=1)
    assert np.all(lengths > 1e-12), "Unused or cancelling vertices need explicit review."
    normals /= lengths[:, None]
    exported = normals.astype("<f4")
    assert np.isfinite(exported).all()
    output = project / "build" / "granny-winebottle-normals.bin"
    output.parent.mkdir(parents=True, exist_ok=True)
    output.write_bytes(struct.pack("<i", count) + exported.tobytes())
    report = {
        "source": str(source), "path_id": obj.path_id, "mesh_name": mesh["m_Name"],
        "source_asset_sha256": hashlib.sha256(source.read_bytes()).hexdigest(),
        "is_readable": mesh["m_IsReadable"], "keep_vertices": mesh["m_KeepVertices"], "keep_indices": mesh["m_KeepIndices"],
        "vertex_count": count, "vertex_stride": stride, "submesh_count": len(mesh["m_SubMeshes"]),
        "triangle_count": triangle_count, "degenerate_triangle_count": degenerate_count,
        "original_normal_nonzero_components": int(np.count_nonzero(original_normals)),
        "original_normal_min": original_normals.min(axis=0).tolist(), "original_normal_max": original_normals.max(axis=0).tolist(),
        "normal_calculation": "Sum triangle cross products for each indexed vertex; normalize. Native topology and winding retained.",
        "exported_normal_length_min": float(np.linalg.norm(exported, axis=1).min()),
        "exported_normal_length_max": float(np.linalg.norm(exported, axis=1).max()),
        "output": str(output), "output_bytes": output.stat().st_size,
        "output_sha256": hashlib.sha256(output.read_bytes()).hexdigest(),
        "source_asset_modified": False,
    }
    report_path = project / "inspection" / "winebottle-normals.json"
    report_path.parent.mkdir(parents=True, exist_ok=True)
    report_path.write_text(json.dumps(report, indent=2) + "\n", encoding="utf-8")
    print(json.dumps(report, indent=2))


if __name__ == "__main__":
    main()
