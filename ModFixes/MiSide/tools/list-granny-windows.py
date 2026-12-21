import UnityPy,json
from pathlib import Path
root=Path(r'F:\Granny\Granny_Data')
for fn in ['level3']:
 e=UnityPy.load(str(root/fn));objs={o.path_id:o for o in e.objects};trans={};filters={};
 def ptr(x):return int(x.get('m_PathID',0)) if isinstance(x,dict) else 0
 def nm(i):
  o=objs.get(i)
  if not o:return ''
  try:return getattr(o.read(),'m_Name','')
  except:return ''
 for o in e.objects:
  if o.type.name=='Transform':
   t=o.read_typetree();trans[ptr(t['m_GameObject'])]=t
 for o in e.objects:
  if o.type.name!='MeshRenderer':continue
  r=o.read_typetree();go=ptr(r['m_GameObject']);n=nm(go)
  if 'window' not in n.lower() and 'curtain' not in n.lower():continue
  t=trans.get(go,{});pos=t.get('m_LocalPosition',{});scale=t.get('m_LocalScale',{});rot=t.get('m_LocalRotation',{})
  mats=[nm(ptr(x)) for x in r.get('m_Materials',[])]
  print(json.dumps({'renderer':o.path_id,'go':go,'name':n,'pos':pos,'scale':scale,'rot':rot,'mesh':ptr(next((x.read_typetree().get('m_Mesh',{}) for x in e.objects if x.type.name=='MeshFilter' and ptr(x.read_typetree()['m_GameObject'])==go),{})),'mats':mats},ensure_ascii=False))
