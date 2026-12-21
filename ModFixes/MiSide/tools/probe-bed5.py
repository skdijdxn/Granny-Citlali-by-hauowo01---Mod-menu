import sys; sys.path.insert(0,'.')
from mslib import *
from scipy.sparse import coo_matrix
from scipy.sparse.csgraph import connected_components
S=Scene(r"F:\Granny\Granny_Data\level3")
gos={p:o.read() for p,o in S.objs.items() if o.type.name=="GameObject"}
rend={}
for p,o in S.objs.items():
    if o.type.name=="MeshRenderer": rend[o.read().m_GameObject.path_id]=p
anchors={}
for gid,g in gos.items():
    if g.m_Name in("bedHead1","bedHead2","bedHead3","PlayerBed"):
        M=world_mat(S.tf[gid]); anchors[g.m_Name]=M[:3,3]
print(anchors)
for gid,g in gos.items():
    if g.m_Name.startswith("FurnitureSovrum") or g.m_Name.startswith("FurnitureBedroom") or g.m_Name.startswith("Furniture"):
        if gid not in rend: continue
        m=S.mesh(rend[gid]); 
        print("##",g.m_Name,m["mats"],"world",m["world"],[len(x) for x in m["subs"]])
        for si,tris in enumerate(m["subs"]):
            if not len(tris): continue
            v=m["verts"]
            key=np.round(v,3); _,inv=np.unique(key,axis=0,return_inverse=True); inv=inv.reshape(-1)
            n=inv.max()+1
            a=inv[tris[:,0]];b=inv[tris[:,1]];c=inv[tris[:,2]]
            G=coo_matrix((np.ones(len(a)*2),(np.r_[a,b],np.r_[b,c])),shape=(n,n))
            nc,lab=connected_components(G,directed=False)
            tl=lab[a]
            for comp in np.unique(tl):
                sel=tris[tl==comp]; pts=v[np.unique(sel)]
                lo,hi=pts.min(0),pts.max(0); ctr=(lo+hi)/2
                near=[k for k,pos in anchors.items() if np.linalg.norm((ctr-pos)[[0,2]])<4]
                if near: print(f"  sub{si} comp tris={len(sel)} min={np.round(lo,2)} max={np.round(hi,2)} near={near}")
