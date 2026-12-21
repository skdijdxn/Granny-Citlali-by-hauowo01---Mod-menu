import sys; sys.path.insert(0,'.')
from mslib import *
S=Scene(r"F:\Granny\Granny_Data\level3")
g=S.objs[748].read()
for c in g.m_Component:
    ob=c.component.deref()
    if ob.type.name=="MeshRenderer":
        rid=ob.path_id; go,r,tree,mats=S.info(rid); print(rid,mats,tree["m_StaticBatchInfo"])
        m=S.mesh(rid); lo,hi=S.bounds(m); print([len(x) for x in m["subs"]],np.round(lo,2),np.round(hi,2),m["world"])
        M=world_mat(S.tf[748]); print(np.round(M,2))
        idx=[np.unique(x) for x in m["subs"]]
        for i,x in enumerate(idx):
            v=m["verts"][x]; print("sub",i,np.round(v.min(0),2),np.round(v.max(0),2))
