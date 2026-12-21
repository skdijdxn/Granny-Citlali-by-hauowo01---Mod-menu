import UnityPy,json
from pathlib import Path
p=Path(r'F:\SteamLibrary\steamapps\common\MiSide\MiSideFull_Data\level21');e=UnityPy.load(str(p));objs={o.path_id:o for o in e.objects}
def ptr(x):return int(x.get('m_PathID',0)) if isinstance(x,dict) else 0
def name(i):
 o=objs.get(i)
 if not o:return ''
 try:return getattr(o.read(),'m_Name','')
 except:return ''
parents={}
for o in e.objects:
 if o.type.name=='Transform':
  t=o.read_typetree();parents[ptr(t['m_GameObject'])]=(ptr(t['m_Father']),t)
def path(go):
 out=[name(go)];tr=parents.get(go,(0,{}))[0]
 while tr:
  par=parents.get(tr,(0,{}))[0];out.append(name(par));tr=par
 return '/'.join(reversed(out))
for o in e.objects:
 if o.type.name!='GameObject':continue
 n=name(o.path_id)
 if any(k in n.lower() for k in ('window','curtain')):
  t=o.read_typetree();comps=[]
  for x in t.get('m_Component',[]):
   cid=ptr(x['component']);co=objs.get(cid)
   if not co:continue
   ct=co.read_typetree();row={'id':cid,'type':co.type.name}
   if co.type.name in ('Transform','RectTransform'):
    row.update(pos=ct.get('m_LocalPosition'),rot=ct.get('m_LocalRotation'),scale=ct.get('m_LocalScale'),children=[ptr(v) for v in ct.get('m_Children',[])])
   if co.type.name in ('MeshRenderer','MeshFilter','SkinnedMeshRenderer'):
    row.update(mesh=ptr(ct.get('m_Mesh',{})),materials=[(ptr(m),name(ptr(m))) for m in ct.get('m_Materials',[])],enabled=ct.get('m_Enabled'))
   comps.append(row)
  print(json.dumps({'go':o.path_id,'name':n,'active':t.get('m_IsActive'),'path':path(o.path_id),'components':comps},ensure_ascii=False))
