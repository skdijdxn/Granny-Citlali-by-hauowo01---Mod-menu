import sys; sys.path.insert(0,'.')
from mslib import *
root=r"F:\SteamLibrary\steamapps\common\MiSide\MiSideFull_Data"
for lv in range(4,23):
    try: S=Scene(f"{root}\\level{lv}")
    except Exception as ex: print(lv,"ERR",ex); continue
    gos={p:o.read() for p,o in S.objs.items() if o.type.name=="GameObject"}
    for p,g in gos.items():
        if g.m_Name in("Bed","Bedroom Bed") :
            comps=[c.component.deref().type.name for c in g.m_Component]
            t=S.tf[p]; M=world_mat(t)
            rid=None
            for c in g.m_Component:
                d=c.component.deref()
                if d.type.name=="MeshRenderer": rid=d.path_id
            info=""
            if rid:
                try:
                    m=S.mesh(rid); lo,hi=S.bounds(m); info=f"{m['mats']} {np.round(lo,2)} {np.round(hi,2)} tris={sum(len(x) for x in m['subs'])}"
                except Exception as ex: info="ERR "+str(ex)
            par=t.m_Father.read().m_GameObject.read().m_Name if t.m_Father.path_id else None
            print(lv,p,g.m_Name,"parent",par,comps,info)
