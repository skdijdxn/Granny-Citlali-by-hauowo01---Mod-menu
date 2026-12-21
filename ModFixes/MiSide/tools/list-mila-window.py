import UnityPy, json
from pathlib import Path
env=UnityPy.load(r'F:\SteamLibrary\steamapps\common\MiSide\MiSideFull_Data\level21')
rows=[]
for o in env.objects:
 try:
  if o.type.name in ('GameObject','MeshRenderer','MeshFilter','SkinnedMeshRenderer','Transform','Material'):
   r=o.read(); name=getattr(r,'m_Name','')
   if any(k in str(name).lower() for k in ('window','curtain','drape','bedroom','bed room','glass')):
    rows.append({'id':o.path_id,'type':o.type.name,'name':name})
 except Exception as e: pass
print(json.dumps(rows,ensure_ascii=False,indent=2))
