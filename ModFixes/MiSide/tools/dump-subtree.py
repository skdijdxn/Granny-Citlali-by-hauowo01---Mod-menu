import UnityPy, sys, re
sys.stdout.reconfigure(encoding="utf-8")
root=r"F:\SteamLibrary\steamapps\common\MiSide\MiSideFull_Data"
def load(lv):
    e=UnityPy.load(root+"\\"+lv)
    objs={o.path_id:o for o in e.objects}
    return e,objs
def info(lv, names):
    e,objs=load(lv)
    gos={p:o.read() for p,o in objs.items() if o.type.name=="GameObject"}
    tf={}
    for p,o in objs.items():
        if o.type.name=="Transform":
            t=o.read(); tf[t.m_GameObject.path_id]=t
    def comps(go):
        r={}
        for c in go.m_Component:
            try:
                o=c.component.read()
            except: continue
            r[c.component.type.name if hasattr(c.component,'type') else '?']=o
        return r
    def dump(gid,depth=0,maxd=3):
        go=gos[gid]; t=tf.get(gid)
        line="  "*depth+go.m_Name
        mesh=mats=None
        for c in go.m_Component:
            try: o=c.component.read()
            except: continue
            tn=c.component.type.name
            if tn=="MeshFilter":
                try: mesh=o.m_Mesh.read().m_Name if o.m_Mesh.path_id else None
                except: mesh="?"
            if tn in("MeshRenderer","SkinnedMeshRenderer"):
                try: mats=[m.read().m_Name for m in o.m_Materials if m.path_id]
                except: mats="?"
        if t: line+=f" pos=({t.m_LocalPosition.x:.2f},{t.m_LocalPosition.y:.2f},{t.m_LocalPosition.z:.2f}) scl=({t.m_LocalScale.x:.2f},{t.m_LocalScale.y:.2f},{t.m_LocalScale.z:.2f})"
        if mesh: line+=f" mesh={mesh}"
        if mats: line+=f" mats={mats}"
        print(line)
        if t and depth<maxd:
            for ch in t.m_Children:
                try: dump(ch.read().m_GameObject.path_id,depth+1,maxd)
                except Exception as ex: pass
    for pid,go in gos.items():
        if go.m_Name in names:
            print("###",lv,pid,go.m_Name)
            dump(pid)
import sys
info(sys.argv[1], sys.argv[2:])
