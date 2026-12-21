import UnityPy, numpy as np, sys
from UnityPy.helpers.MeshHelper import MeshHandler
sys.stdout.reconfigure(encoding="utf-8")

def quat_mat(q):
    x,y,z,w=q.x,q.y,q.z,q.w
    return np.array([[1-2*(y*y+z*z),2*(x*y-z*w),2*(x*z+y*w)],[2*(x*y+z*w),1-2*(x*x+z*z),2*(y*z-x*w)],[2*(x*z-y*w),2*(y*z+x*w),1-2*(x*x+y*y)]])
def local_mat(t):
    M=np.eye(4); R=quat_mat(t.m_LocalRotation)
    S=np.diag([t.m_LocalScale.x,t.m_LocalScale.y,t.m_LocalScale.z])
    M[:3,:3]=R@S; M[:3,3]=[t.m_LocalPosition.x,t.m_LocalPosition.y,t.m_LocalPosition.z]
    return M
def world_mat(t):
    M=np.eye(4)
    while t is not None:
        M=local_mat(t)@M
        f=t.m_Father
        t=f.read() if f.path_id else None
    return M

class Scene:
    def __init__(s,path):
        s.env=UnityPy.load(path); s.objs={o.path_id:o for o in s.env.objects}
        s.tf={}; s.filters={}
        for p,o in s.objs.items():
            if o.type.name=="Transform":
                t=o.read(); s.tf[t.m_GameObject.path_id]=t
            elif o.type.name=="MeshFilter":
                f=o.read(); s.filters[f.m_GameObject.path_id]=f
        s.meshcache={}
    def renderers(s):
        for p,o in s.objs.items():
            if o.type.name=="MeshRenderer": yield p,o
    def info(s,rid):
        o=s.objs[rid]; r=o.read(); go=r.m_GameObject.read(); tree=o.read_typetree()
        mats=[]
        for m in r.m_Materials:
            try: mats.append(m.read().m_Name)
            except: mats.append("?")
        return go,r,tree,mats
    def mesh(s,rid):
        go,r,tree,mats=s.info(rid)
        f=s.filters.get(r.m_GameObject.path_id)
        if f is None or not f.m_Mesh.path_id: return None
        mo=f.m_Mesh.deref(); key=(mo.assets_file.name, mo.path_id)
        if key not in s.meshcache:
            h=MeshHandler(mo.read()); h.process(); s.meshcache[key]=h
        h=s.meshcache[key]
        verts=np.array(h.m_Vertices,dtype=np.float64); 
        nrm=np.array(h.m_Normals,dtype=np.float64)[:,:3] if h.m_Normals is not None and len(h.m_Normals) else np.zeros_like(verts)
        uv=np.array(h.m_UV0,dtype=np.float64)[:,:2] if h.m_UV0 is not None and len(h.m_UV0) else np.zeros((len(verts),2))
        tris=h.get_triangles()
        batch=tree["m_StaticBatchInfo"]; first,count=batch["firstSubMesh"],batch["subMeshCount"]
        if count>0 or tree.get("m_StaticBatchRoot",{}).get("m_PathID",0)!=0:
            subs=[np.array(tris[first+i],dtype=np.int64).reshape(-1,3) for i in range(max(count,len(mats)))]
            world=True
        else:
            subs=[np.array(t,dtype=np.int64).reshape(-1,3) for t in tris]; world=False
            M=world_mat(s.tf[r.m_GameObject.path_id])
            verts=(M[:3,:3]@verts.T).T+M[:3,3]
            nrm=(np.linalg.inv(M[:3,:3]).T@nrm.T).T
        return dict(name=go.m_Name,mats=mats,verts=verts,nrm=nrm,uv=uv,subs=subs[:len(mats)],world=world,id=rid)
    def bounds(s,m):
        idx=np.unique(np.concatenate([x.flatten() for x in m["subs"]])) if m["subs"] else []
        v=m["verts"][idx]; return v.min(0),v.max(0)

