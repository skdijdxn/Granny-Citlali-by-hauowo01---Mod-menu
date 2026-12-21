"""Bundle MiSide's untouched compiled PPv2 shaders for direct runtime use."""
import copy
import hashlib
import json
from pathlib import Path
import UnityPy
from UnityPy.enums import ClassIDType
from UnityPy.files.ObjectReader import ObjectReader
from UnityPy.helpers.Tpk import get_typetree_node

ROOT = Path(r"F:\Granny\ModFixes\MiSide")
SOURCE = Path(r"F:\SteamLibrary\steamapps\common\MiSide\MiSideFull_Data\sharedassets0.assets")
OUT = ROOT / "build" / "miside-original-postprocessing.bundle"
env = UnityPy.load(str(SOURCE)); assets = next(iter(env.files.values()))
template = UnityPy.load(str(ROOT / "build" / "miside-original-shader.bundle"))
bundle = next(iter(template.files.values())); taf = next(iter(bundle.files.values()))
abtype = copy.copy(next(o for o in taf.objects.values() if o.type == ClassIDType.AssetBundle).serialized_type)
abtype.node = get_typetree_node(142, assets.version)
shader_type = copy.copy(assets.objects[98].serialized_type)
shader_type.node = get_typetree_node(48, assets.version)
compute_type = copy.copy(assets.objects[121].serialized_type)
compute_type.node = get_typetree_node(72, assets.version)
for typ in (abtype, shader_type, compute_type):
    typ.type_dependencies = []
    for node in typ.node.traverse():
        if node.m_TypeFlags is None: node.m_TypeFlags = 1 if node.m_Type == "Array" else 0
        if node.m_RefTypeHash is None: node.m_RefTypeHash = 0
assets.types = [abtype, shader_type, compute_type]; assets._enable_type_tree = True
assets.externals = []; assets.script_types = []; assets.ref_types = []
ab = ObjectReader(assets_file=assets, reader=assets.reader, path_id=1, type_id=0, serialized_type=abtype, class_id=142, type=ClassIDType.AssetBundle, byte_start=0, byte_size=0, is_destroyed=None, is_stripped=None)
tree = {"m_Name": OUT.name, "m_PreloadTable": [], "m_Container": [], "m_MainAsset": {"preloadIndex":0,"preloadSize":0,"asset":{"m_FileID":0,"m_PathID":0}}, "m_RuntimeCompatibility":1,"m_AssetBundleName":OUT.name,"m_Dependencies":[],"m_IsStreamedSceneAssetBundle":False,"m_ExplicitDataLayout":0,"m_PathFlags":7,"m_SceneHashes":[]}
objects = {1:ab}; report = []
selected = [(98,"uber"),(105,"lut2dbaker"),(110,"bloom"),(112,"scalableao"),(115,"finalpass"),(104,"multiscalevo")]
for pid,label in selected:
    obj=assets.objects[pid]; raw=obj.get_raw_data(); parsed=obj.read_typetree()
    assert parsed['m_Dependencies']==[] and parsed['m_NonModifiableTextures']==[]
    obj.type_id=1;obj.serialized_type=shader_type; objects[pid]=obj
    ix=len(tree['m_PreloadTable']);tree['m_PreloadTable'].append({'m_FileID':0,'m_PathID':pid})
    tree['m_Container'].append(('assets/miside/postprocessing/'+label+'.shader',{'preloadIndex':ix,'preloadSize':1,'asset':{'m_FileID':0,'m_PathID':pid}}))
    report.append({'sourceFile':SOURCE.name,'pathID':pid,'label':label,'shader':parsed['m_ParsedForm']['m_Name'],'sha256':hashlib.sha256(raw).hexdigest(),'bytes':len(raw),'unchanged':True})
ggm=next(iter(UnityPy.load(str(SOURCE.parent/'globalgamemanagers.assets')).files.values()))
obj=ggm.objects[4];raw=obj.get_raw_data();parsed=obj.read_typetree();pid=10004
obj.path_id=pid;obj.type_id=1;obj.serialized_type=shader_type;objects[pid]=obj
ix=len(tree['m_PreloadTable']);tree['m_PreloadTable'].append({'m_FileID':0,'m_PathID':pid})
tree['m_Container'].append(('assets/miside/postprocessing/sobeloutline.shader',{'preloadIndex':ix,'preloadSize':1,'asset':{'m_FileID':0,'m_PathID':pid}}))
report.append({'sourceFile':'globalgamemanagers.assets','sourcePathID':4,'pathID':pid,'label':'sobeloutline','shader':parsed['m_ParsedForm']['m_Name'],'sha256':hashlib.sha256(raw).hexdigest(),'bytes':len(raw),'unchanged':True})
for pid,label in [(121,'multiscalevorender'),(122,'lut3dbaker'),(123,'multiscalevodownsample1'),(124,'multiscalevoupsample'),(129,'multiscalevodownsample2')]:
    obj=assets.objects[pid];raw=obj.get_raw_data();parsed=obj.read_typetree()
    obj.type_id=2;obj.serialized_type=compute_type;objects[pid]=obj
    ix=len(tree['m_PreloadTable']);tree['m_PreloadTable'].append({'m_FileID':0,'m_PathID':pid})
    tree['m_Container'].append(('assets/miside/postprocessing/'+label+'.compute',{'preloadIndex':ix,'preloadSize':1,'asset':{'m_FileID':0,'m_PathID':pid}}))
    report.append({'sourceFile':SOURCE.name,'pathID':pid,'label':label,'computeShader':parsed['m_Name'],'sha256':hashlib.sha256(raw).hexdigest(),'bytes':len(raw),'unchanged':True})
ab.save_typetree(tree);assets.objects=objects;assets.assetbundle=ab;assets.flags=4
cab='CAB-'+hashlib.md5(''.join(x['sha256'] for x in report).encode()).hexdigest()
assets.name=cab;assets.parent=bundle;bundle.files={cab:assets};bundle.version_engine=assets.unity_version
OUT.write_bytes(bundle.save(packer='lz4'))
check=UnityPy.load(str(OUT)); hashes={o.path_id:hashlib.sha256(o.get_raw_data()).hexdigest() for o in check.objects if o.type in (ClassIDType.Shader, ClassIDType.ComputeShader)}
assert all(hashes[x['pathID']]==x['sha256'] for x in report)
result={'bundle':str(OUT),'bundleSHA256':hashlib.sha256(OUT.read_bytes()).hexdigest(),'sourceUnityVersion':assets.unity_version,'shaders':report}
(ROOT/'inspection'/'port-postprocessing.json').write_text(json.dumps(result,indent=2),encoding='utf-8')
print(json.dumps(result,indent=2))
