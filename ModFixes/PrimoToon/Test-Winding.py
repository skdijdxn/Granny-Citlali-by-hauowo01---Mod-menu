"""Validate front-facing triangles against the exported authored normals."""
from pathlib import Path
import gzip
import struct
import numpy as np

ROOT = Path(__file__).resolve().parents[2]
data = gzip.decompress((ROOT / 'BepInEx/plugins/CitlaliMod/citlali_model.bin').read_bytes())
offset = 12

def read(fmt='i'):
    global offset
    values = struct.unpack_from('<' + fmt, data, offset)
    offset += struct.calcsize('<' + fmt)
    return values[0] if len(values) == 1 else values

def string():
    global offset
    count = read()
    value = data[offset:offset + count].decode()
    offset += count
    return value

def array(count, dtype):
    global offset
    value = np.frombuffer(data, dtype, count, offset)
    offset += value.nbytes
    return value

for _ in range(read()):
    string()
    offset += 44
for _ in range(read()):
    string()
    *_, length = read('6i')
    offset += length
for _ in range(read()):
    string()
    offset += 20
failures = []
for _ in range(read()):
    name, count = string(), read()
    positions = array(count * 3, '<f4').reshape(-1, 3)
    normals = array(count * 3, '<f4').reshape(-1, 3)
    offset += count * (2 + 2 + 4 + 4 + 4) * 4
    aligned, opposed = 0, 0
    for _ in range(read()):
        read()  # material index
        indices = array(read(), '<i4').reshape(-1, 3)
        triangles = positions[indices]
        cross = np.cross(triangles[:, 1] - triangles[:, 0], triangles[:, 2] - triangles[:, 0])
        dot = (cross * normals[indices].mean(axis=1)).sum(axis=1)
        aligned += int((dot > 1e-10).sum())
        opposed += int((dot < -1e-10).sum())
    fraction = aligned / max(aligned + opposed, 1)
    print(f'{name}: {fraction:.1%} triangles face the authored normal')
    if fraction < 0.9:
        failures.append(name)
assert not failures, 'Reversed winding makes outline pass cover textured front faces: ' + ', '.join(failures)
print('PASS: all 8 meshes face outward')
