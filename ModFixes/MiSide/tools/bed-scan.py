import sys; sys.path.insert(0,'.')
from mslib import *
root=r"F:\SteamLibrary\steamapps\common\MiSide\MiSideFull_Data"
levels=[int(x) for x in sys.argv[1:]]
for lv in levels:
    try: S=Scene(f"{root}\\level{lv}")
    except Exception as ex: print(lv,"ERR",ex); continue
    beds=[]
    allm=[]
    for rid,o in S.renderers():
        go,r,tree,mats=S.info(rid)
        try: m=S.mesh(rid)
        except Exception as ex: continue
        if m is None or not m["subs"]: continue
        lo,hi=S.bounds(m); allm.append((go.m_Name,mats,lo,hi,rid,m["world"]))
    bed=[a for a in allm if a[0]=="Bed"]
    print("== level",lv,"beds",[(b[1],np.round(b[2],2),np.round(b[3],2)) for b in bed])
    for b in bed[:1]:
        lo,hi=b[2],b[3]
        for n,mats,l,h,rid,w in allm:
            if n=="Bed": continue
            c=(l+h)/2
            if lo[0]-.1<=c[0]<=hi[0]+.1 and lo[2]-.1<=c[2]<=hi[2]+.1 and lo[1]-.2<=c[1]<=hi[1]+1.0 and (h-l).max()<2.5:
                print("   on-bed:",n,mats,np.round(l,2),np.round(h,2),"world" if w else "local")
