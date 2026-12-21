import sys; sys.path.insert(0,'.')
from mslib import *
S=Scene(r"F:\Granny\Granny_Data\level3")
gos={p:o.read() for p,o in S.objs.items() if o.type.name=="GameObject"}
rend={}
for p,o in S.objs.items():
    if o.type.name in("MeshRenderer","SkinnedMeshRenderer"): rend[o.read().m_GameObject.path_id]=p
def dump(gid,d=0):
    g=gos[gid]; t=S.tf[gid]
    M=world_mat(t); line="  "*d+f"{g.m_Name} world=({M[0,3]:.2f},{M[1,3]:.2f},{M[2,3]:.2f}) scl={np.round(np.linalg.norm(M[:3,:3],axis=0),2)}"
    if gid in rend:
        try:
            m=S.mesh(rend[gid]); lo,hi=S.bounds(m); line+=f" mats={m['mats']} {'world' if m['world'] else 'local'} min={np.round(lo,2)} max={np.round(hi,2)}"
        except Exception as ex: line+=f" ERR {ex}"
    print(line)
    for ch in t.m_Children: dump(ch.read().m_GameObject.path_id,d+1)
for gid in (1321,1309,1458,748): dump(gid)
