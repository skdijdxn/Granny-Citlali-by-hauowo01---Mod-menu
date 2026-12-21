import sys; sys.path.insert(0,'.')
from mslib import *
import matplotlib; matplotlib.use("Agg")
import matplotlib.pyplot as plt
root=r"F:\SteamLibrary\steamapps\common\MiSide\MiSideFull_Data"
S=Scene(root+r"\level21")
names=("Bed","Bedroom BedSeat","CozyPillows 1","CozyPillows 2","CozyPillows 3","CozyPillows 4","Bedroom Bedtumb")
sel=[]
for rid,o in S.renderers():
    go,r,tree,mats=S.info(rid)
    if go.m_Name in names:
        m=S.mesh(rid); lo,hi=S.bounds(m)
        print(go.m_Name,mats,[len(x) for x in m["subs"]],np.round(lo,2),np.round(hi,2),"world" if m["world"] else "local",tree["m_StaticBatchInfo"])
        sel.append(m)
fig,ax=plt.subplots(1,2,figsize=(14,7))
cols=["r","g","b","m","c","y"]
for i,m in enumerate(sel):
    idx=np.unique(np.concatenate([x.flatten() for x in m["subs"]])); v=m["verts"][idx]
    ax[0].scatter(v[:,0],v[:,2],s=1,c=cols[i%6],label=m["name"]); ax[1].scatter(v[:,0],v[:,1],s=1,c=cols[i%6])
ax[0].legend(markerscale=8); ax[0].set_aspect("equal"); ax[1].set_aspect("equal")
plt.savefig(r"F:\Granny\ModFixes\MiSide\build\bed-level21.png",dpi=70)
