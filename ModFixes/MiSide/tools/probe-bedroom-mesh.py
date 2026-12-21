import UnityPy,json
from UnityPy.helpers.MeshHelper import MeshHandler
import numpy as np
p=r'F:\SteamLibrary\steamapps\common\MiSide\MiSideFull_Data\level21';e=UnityPy.load(p);objs={o.path_id:o for o in e.objects}
for mid in [1,2]:
 o=objs[mid]; r=o.read(); h=MeshHandler(r);h.process();v=np.asarray(h.m_Vertices);print(json.dumps({'id':mid,'name':r.m_Name,'vertices':len(v),'min':v.min(axis=0).tolist(),'max':v.max(axis=0).tolist(),'submeshes':[len(t)//3 for t in h.get_triangles()]},ensure_ascii=False))
