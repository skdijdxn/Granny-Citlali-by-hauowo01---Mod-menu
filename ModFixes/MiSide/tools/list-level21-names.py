import UnityPy
p=r'F:\SteamLibrary\steamapps\common\MiSide\MiSideFull_Data\level21'
e=UnityPy.load(p)
print('files',list(e.files.keys()),'objs',len(e.objects))
for o in e.objects:
 try:
  r=o.read(); n=getattr(r,'m_Name','')
  if n and any(k in n.lower() for k in ('window','curtain','drape','glass')): print(o.path_id,o.type.name,n)
 except Exception as ex: pass
