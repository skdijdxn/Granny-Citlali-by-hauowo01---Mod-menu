import sys; sys.path.insert(0,'.')
from mslib import *
from scipy.sparse import coo_matrix
from scipy.sparse.csgraph import connected_components
S=Scene(r"F:\Granny\Granny_Data\level3")
for rid,o in S.renderers():
    go,r,tree,mats=S.info(rid)
    try: m=S.mesh(rid)
    except: continue
    if m is None or not m["world"]: continue
    v=m["verts"]
    for si,tris in enumerate(m["subs"]):
        if len(tris)<30: continue
        key=np.round(v,3); _,inv=np.unique(key,axis=0,return_inverse=True); inv=inv.reshape(-1)
        n=inv.max()+1; a=inv[tris[:,0]];b=inv[tris[:,1]];c=inv[tris[:,2]]
        G=coo_matrix((np.ones(len(a)*2),(np.r_[a,b],np.r_[b,c])),shape=(n,n))
        nc,lab=connected_components(G,directed=False); tl=lab[a]
        for comp in np.unique(tl):
            sel=tris[tl==comp]
            if len(sel) not in (32,84): continue
            pts=v[np.unique(sel)]; sz=pts.max(0)-pts.min(0)
            if 3.0<min(sz[0],sz[2])<4.0 and 7.0<max(sz[0],sz[2])<8.0: print(go.m_Name,mats[si:si+1],len(sel),np.round(pts.min(0),2),np.round(sz,2))
