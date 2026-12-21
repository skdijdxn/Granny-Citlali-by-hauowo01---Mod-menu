import sys; sys.path.insert(0,'.')
from mslib import *
S=Scene(r"F:\Granny\Granny_Data\level3")
want={"PlayerBed","BedSovrum1","BedSovrum2","BedSovrum3","bedHead1","bedHead2","bedHead3","Sovrum1Furniture","Sovrum2Furniture","FurnitureSovrum1","FurnitureBedroom2","KliverUrBed"}
gos={p:o.read() for p,o in S.objs.items() if o.type.name=="GameObject"}
for p,g in gos.items():
    if g.m_Name in want:
        t=S.tf.get(p)
        comps=[]
        for c in g.m_Component:
            comps.append(c.component.deref().type.name)
        print(p,g.m_Name,comps, "pos",None if not t else (round(t.m_LocalPosition.x,2),round(t.m_LocalPosition.y,2),round(t.m_LocalPosition.z,2)), "children",0 if not t else len(t.m_Children), "parent", S.tf[0].m_Father.path_id if False else (t.m_Father.read().m_GameObject.read().m_Name if t and t.m_Father.path_id else None))
