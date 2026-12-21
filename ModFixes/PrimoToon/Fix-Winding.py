from pathlib import Path
import gzip
import struct
import numpy as np

root = Path(__file__).resolve().parents[2]
path = root / 'BepInEx/plugins/CitlaliMod/citlali_model.bin'
data = bytearray(gzip.decompress(path.read_bytes()))
offset = 12

def read(fmt='i'):
    global offset
    values = struct.unpack_from('<' + fmt, data, offset)
    offset += struct.calcsize('<' + fmt)
    return values[0] if len(values) == 1 else values

def skip_string():
    global offset
    length = read()
    offset += length

for _ in range(read()):
    skip_string()
    offset += 44
for _ in range(read()):
    skip_string()
    *_, length = read('6i')
    offset += length
for _ in range(read()):
    skip_string()
    offset += 20
changed = 0
for _ in range(read()):
    skip_string()
    count = read()
    positions = np.frombuffer(data, '<f4', count * 3, offset).reshape(-1, 3)
    normals = np.frombuffer(data, '<f4', count * 3, offset + count * 12).reshape(-1, 3)
    offset += count * (3 + 3 + 2 + 2 + 4 + 4 + 4) * 4
    for _ in range(read()):
        read()
        size = read()
        indices = np.frombuffer(data, '<i4', size, offset).reshape(-1, 3)
        tri = positions[indices]
        dot = (np.cross(tri[:, 1] - tri[:, 0], tri[:, 2] - tri[:, 0]) * normals[indices].mean(axis=1)).sum(axis=1)
        # Make this repair idempotent; retain deliberately authored normal quirks.
        if (dot < -1e-10).sum() > (dot > 1e-10).sum():
            indices[:, [1, 2]] = indices[:, [2, 1]]
            changed += size // 3
        offset += size * 4
assert offset == len(data), 'Unexpected binary layout'
if changed:
    path.write_bytes(gzip.compress(data, compresslevel=6, mtime=0))
print(f'Corrected {changed} triangle windings; all other model bytes preserved.')
