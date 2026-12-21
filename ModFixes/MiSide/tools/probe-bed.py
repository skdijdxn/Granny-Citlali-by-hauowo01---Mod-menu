import sys; sys.path.insert(0,'.')
from mslib import *
S=Scene(r"F:\Granny\Granny_Data\level3")
go=S.objs[748].read()
for c in go.m_Component:
    o=c.component
    print(o.type.name if hasattr(o,'type') else '', o.path_id)
    try:
        ob=o.deref(); print("  ",ob.type.name)
    except Exception as ex: print(ex)
# find renderers with material named Bed
for p,o in S.objs.items():
    if o.type.name in("MeshRenderer","SkinnedMeshRenderer"):
        r=o.read()
        for m in r.m_Materials:
            try:
                if m.read().m_Name in("Bed","Teddy","Bedroom Bed","Pillow","Pillows"):
                    print(p,o.type.name,r.m_GameObject.read().m_Name,m.read().m_Name)
            except: pass
