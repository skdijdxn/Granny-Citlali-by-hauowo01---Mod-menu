import UnityPy,json
p=r'F:\SteamLibrary\steamapps\common\MiSide\MiSideFull_Data\level21';e=UnityPy.load(p);objs={o.path_id:o for o in e.objects}
def ptr(x):return int(x.get('m_PathID',0)) if isinstance(x,dict) else 0
def nm(i):
 o=objs.get(i)
 try:return getattr(o.read(),'m_Name','') if o else ''
 except:return ''
def row(i):
 o=objs.get(i);r={'id':i,'type':o.type.name if o else '?'}
 try:r['tree']=o.read_typetree()
 except Exception as ex:r['err']=str(ex);r['rawBytes']=o.byte_size
 return r
for gid in [990,3571,4362]:
 go=objs[gid].read_typetree(); comps=[]
 for pptr in go.get('m_Component',[]):
  cid=ptr(pptr['component']); obj=objs.get(cid); comp={'id':cid,'type':obj.type.name if obj else '?'}
  try:
   t=obj.read_typetree();
   if comp['type']=='Transform':comp.update(pos=t.get('m_LocalPosition'),rot=t.get('m_LocalRotation'),scale=t.get('m_LocalScale'),mesh=ptr(t.get('m_GameObject',{})),father=ptr(t.get('m_Father',{})),children=[ptr(x) for x in t.get('m_Children',[])])
   if comp['type']=='MeshFilter':comp['mesh']=ptr(t.get('m_Mesh',{}))
   if comp['type']=='MeshRenderer':comp.update(materials=[(ptr(x),nm(ptr(x))) for x in t.get('m_Materials',[])],mesh=ptr(t.get('m_Mesh',{})),enabled=t.get('m_Enabled'),static=t.get('m_StaticBatchInfo'))
   comp['treeKeys']=list(t.keys())
  except Exception as ex:comp['err']=str(ex);comp['bytes']=obj.byte_size
  comps.append(comp)
 print(json.dumps({'go':gid,'name':nm(gid),'components':comps},ensure_ascii=False))
