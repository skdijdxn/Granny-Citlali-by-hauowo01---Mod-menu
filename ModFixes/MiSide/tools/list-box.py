import UnityPy, sys
sys.stdout.reconfigure(encoding="utf-8")
root=r"F:\SteamLibrary\steamapps\common\MiSide\MiSideFull_Data"
lv=sys.argv[1]; x0,x1,z0,z1=map(float,sys.argv[2:6])
e=UnityPy.load(root+"\\"+lv)
objs={o.path_id:o for o in e.objects}
def world(t):
    # accumulate position only (ignore rotation) approximate
    x=y=z=0
    while t:
        p=t.m_LocalPosition; x+=p.x*1; y+=p.y; z+=p.z
        f=t.m_Father
        t=f.read() if f.path_id else None
    return x,y,z
for p,o in objs.items():
    if o.type.name!="Transform": continue
    t=o.read(); 
    pass
    go=t.m_GameObject.read()
    x,y,z=world(t)
    if x0<=x<=x1 and z0<=z<=z1:
        mesh=None;mats=None
        for c in go.m_Component:
            try: co=c.component.read()
            except: continue
            tn=c.component.type.name
            if tn=="MeshFilter":
                try: mesh=co.m_Mesh.read().m_Name
                except: mesh='?'
            if tn=="MeshRenderer":
                try: mats=[m.read().m_Name for m in co.m_Materials if m.path_id]
                except: mats='?'
        print(f"{go.m_Name} pos=({x:.2f},{y:.2f},{z:.2f}) mesh={mesh} mats={mats} id={go.object_reader.path_id if hasattr(go,'object_reader') else ''}")
