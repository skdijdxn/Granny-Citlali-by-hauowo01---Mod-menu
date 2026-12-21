"""Export exact MiSide kitchen window mesh arrays for Granny's stripped player."""
from pathlib import Path
import struct
import numpy as np
import UnityPy
from UnityPy.helpers.MeshHelper import MeshHandler

source=Path(r"F:\SteamLibrary\steamapps\common\MiSide\MiSideFull_Data\sharedassets4.assets")
output=Path(__file__).resolve().parents[1]/"build"/"miside-kitchen-window.bin"
env=UnityPy.load(str(source))
obj=next(o for o in env.objects if o.path_id==659 and o.type.name=="Mesh")
mesh=MeshHandler(obj.read());mesh.process()
vertices=np.asarray(mesh.m_Vertices,dtype="<f4")[:,:3]
normals=np.asarray(mesh.m_Normals,dtype="<f4")[:,:3]
uv=np.asarray(mesh.m_UV0,dtype="<f4")[:,:2]
triangles=[np.asarray(t,dtype="<i4").flatten() for t in mesh.get_triangles()]
with output.open("wb") as stream:
    stream.write(b"MIWIN001")
    stream.write(struct.pack("<ii",len(vertices),len(triangles)))
    stream.write(vertices.tobytes());stream.write(normals.tobytes());stream.write(uv.tobytes())
    for indices in triangles:
        stream.write(struct.pack("<i",len(indices)));stream.write(indices.tobytes())
print(output)
