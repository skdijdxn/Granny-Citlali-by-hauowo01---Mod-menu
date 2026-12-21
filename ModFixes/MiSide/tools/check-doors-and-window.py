import sys
sys.path.insert(0, ".")
from mslib import *
from UnityPy.helpers.MeshHelper import MeshHandler

S21 = Scene(r"F:\SteamLibrary\steamapps\common\MiSide\MiSideFull_Data\level21")
w = S21.mesh(8200)
c = S21.mesh(8216)
print("L21 Kitchen window sub0 tris:", len(w["subs"][0]), "sub1 tris:", len(w["subs"][1]))
d = S21.mesh(7480)
h = S21.mesh(8274)
print("L21 Door 7480 bounds:", S21.bounds(d), "Handler 8274 bounds:", S21.bounds(h))

SG = Scene(r"F:\Granny\Granny_Data\level3")
for rid, o in SG.renderers():
    go, r, tree, mats = SG.info(rid)
    if go.m_Name in ("Innerdoor", "InnerdoorVind", "SmallDoor", "OuthouseDoor", "BastuDoor", "LekhusDoor", "prisonDoor"):
        f = SG.filters[r.m_GameObject.path_id]
        hm = MeshHandler(f.m_Mesh.deref().read()); hm.process()
        v = np.array(hm.m_Vertices, dtype=np.float64)
        t = SG.tf[r.m_GameObject.path_id]
        M = world_mat(t)
        scl = (t.m_LocalScale.x, t.m_LocalScale.y, t.m_LocalScale.z)
        print(f"GRANNY {go.m_Name!r} rid={rid} mesh={f.m_Mesh.path_id} local_lo={np.round(v.min(0),2)} local_hi={np.round(v.max(0),2)} local_scl={np.round(scl,3)} det={np.linalg.det(M[:3,:3]):.4f} mats={mats}")
