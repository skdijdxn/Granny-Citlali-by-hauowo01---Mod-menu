"""Check the actual DLL-selected head axis against the exported rig's rest pose."""
from pathlib import Path
import gzip
import math
import struct
import subprocess
import numpy as np

ROOT = Path(__file__).resolve().parents[2]
data = gzip.decompress((ROOT / 'BepInEx/plugins/CitlaliMod/citlali_model.bin').read_bytes())
offset = 12

def read(fmt):
    global offset
    value = struct.unpack_from('<' + fmt, data, offset)
    offset += struct.calcsize('<' + fmt)
    return value

count, = read('i')
world = []
names = []
for _ in range(count):
    length, = read('i')
    name = data[offset:offset + length].decode()
    offset += length
    parent, = read('i')
    px, py, pz, x, y, z, w, sx, sy, sz = read('10f')
    rotation = np.array([
        [1-2*(y*y+z*z), 2*(x*y-z*w), 2*(x*z+y*w)],
        [2*(x*y+z*w), 1-2*(x*x+z*z), 2*(y*z-x*w)],
        [2*(x*z-y*w), 2*(y*z+x*w), 1-2*(x*x+y*y)],
    ])
    world.append((world[parent] @ rotation) if parent >= 0 else rotation)
    names.append(name)

command = r"""
Add-Type -Path 'F:\Granny\BepInEx\core\Mono.Cecil.dll'
$m=[Mono.Cecil.ModuleDefinition]::ReadModule('F:\Granny\BepInEx\plugins\CitlaliMod\CitlaliMod.dll')
try {
 $method=($m.Types | Where-Object FullName -eq 'CitlaliMod.CitlaliInstance').Methods | Where-Object Name -eq 'UpdateHeadVectors'
 $method.Body.Instructions | Where-Object { $_.OpCode.Name -eq 'callvirt' -and $_.Operand.Name -in @('get_forward','get_up') } | ForEach-Object { $_.Operand.Name }
} finally {$m.Dispose()}
"""
result = subprocess.run(['pwsh', '-NoProfile', '-Command', command], capture_output=True, text=True, check=True)
selected = result.stdout.strip()
assert selected in ('get_up', 'get_forward'), result.stdout
axis = np.array([0, 1, 0] if selected == 'get_up' else [0, 0, 1])
front = world[names.index('DEF-spine.006')] @ axis
front /= np.linalg.norm(front)
print(f'DLL head axis {selected}: rest world direction {front.tolist()}')
assert abs(front[1]) < 0.1 and front[2] > 0.9, 'Face lighting direction must point toward the face, not along the vertical spine'
print('PASS: face lighting follows the exported head front')
