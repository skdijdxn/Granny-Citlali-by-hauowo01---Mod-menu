"""Package unchanged MiSide D3D11 shader into a standalone UnityFS bundle.

No source game or existing Granny bundle is changed. UnityPy writes the
serialized file and AssetBundle container; Shader object bytes stay identical.
"""
import copy
import hashlib
import json
from pathlib import Path

import UnityPy
from UnityPy.enums import ClassIDType
from UnityPy.files.ObjectReader import ObjectReader
from UnityPy.helpers.Tpk import get_typetree_node

ROOT = Path(r"F:\Granny\ModFixes\MiSide")
SOURCE = Path(r"F:\SteamLibrary\steamapps\common\MiSide\MiSideFull_Data\resources.assets")
TEMPLATE = Path(r"F:\Granny\BepInEx\plugins\CitlaliMod\primotoon.bundle")
OUT = ROOT / "build" / "miside-original-shader.bundle"

env = UnityPy.load(str(SOURCE))
assets = next(iter(env.files.values()))
shader = assets.objects[563]
assert shader.type == ClassIDType.Shader
shader_tree = shader.read_typetree()
assert shader_tree["m_ParsedForm"]["m_Name"] == "RealToon/Version 5/Default/Default"
assert shader_tree["m_Dependencies"] == []
assert shader_tree["m_NonModifiableTextures"] == []
shader_bytes = shader.get_raw_data()

template_env = UnityPy.load(str(TEMPLATE))
bundle = next(iter(template_env.files.values()))
template_assets = next(iter(bundle.files.values()))
template_ab = next(x for x in template_assets.objects.values() if x.type == ClassIDType.AssetBundle)

# Reuse only the UnityFS writer/container framing from a real bundle. The
# serialized file and shader version remain the source game's actual version.
shader_type = copy.copy(shader.serialized_type)
shader_type.node = get_typetree_node(48, assets.version)
bundle_type = copy.copy(template_ab.serialized_type)
bundle_type.class_id = 142
bundle_type.node = get_typetree_node(142, assets.version)
bundle_type.type_dependencies = []
for tree in (shader_type.node, bundle_type.node):
    for node in tree.traverse():
        if node.m_TypeFlags is None:
            node.m_TypeFlags = 1 if node.m_Type == "Array" else 0
        if node.m_RefTypeHash is None:
            node.m_RefTypeHash = 0
shader_type.type_dependencies = []
material_type = copy.copy(assets.objects[88].serialized_type)
material_type.node = get_typetree_node(21, assets.version)
material_type.type_dependencies = []
for node in material_type.node.traverse():
    if node.m_TypeFlags is None: node.m_TypeFlags = 1 if node.m_Type == "Array" else 0
    if node.m_RefTypeHash is None: node.m_RefTypeHash = 0
assets.types = [shader_type, bundle_type, material_type]
assets._enable_type_tree = True
assets.externals = []
assets.script_types = []
assets.ref_types = []
shader.type_id = 0
shader.serialized_type = shader_type

ab = ObjectReader(
    assets_file=assets, reader=assets.reader, path_id=1, type_id=1,
    serialized_type=bundle_type, class_id=142, type=ClassIDType.AssetBundle,
    byte_start=0, byte_size=0, is_destroyed=None, is_stripped=None,
)
materials = {}
material_evidence = []
for path_id, slot in ((88, "body"), (89, "cloth"), (90, "face"), (93, "hair")):
    obj = assets.objects[path_id]
    original = obj.read_typetree()
    tree = copy.deepcopy(original)
    # All source-material textures are _MainTex only. Citlali must retain its
    # own diffuse maps; leave that slot empty for the runtime override.
    for key, value in tree["m_SavedProperties"]["m_TexEnvs"]:
        value["m_Texture"] = {"m_FileID": 0, "m_PathID": 0}
    obj.type_id = 2
    obj.serialized_type = material_type
    obj.save_typetree(tree)
    materials[path_id] = obj
    material_evidence.append({"slot": slot, "pathID": path_id, "sourceName": original["m_Name"], "changedProperties": ["m_SavedProperties.m_TexEnvs[*].m_Texture -> null for Citlali override"], "validKeywords": original["m_ValidKeywords"]})

ab_tree = {
    "m_Name": OUT.name,
    "m_PreloadTable": [{"m_FileID": 0, "m_PathID": 563}],
    "m_Container": [("assets/miside/realtoon.shader", {
        "preloadIndex": 0, "preloadSize": 1,
        "asset": {"m_FileID": 0, "m_PathID": 563},
    })],
    "m_MainAsset": {"preloadIndex": 0, "preloadSize": 0, "asset": {"m_FileID": 0, "m_PathID": 0}},
    "m_RuntimeCompatibility": 1,
    "m_AssetBundleName": OUT.name,
    "m_Dependencies": [], "m_IsStreamedSceneAssetBundle": False,
    "m_ExplicitDataLayout": 0, "m_PathFlags": 7, "m_SceneHashes": [],
}
for path_id, slot in ((88, "body"), (89, "cloth"), (90, "face"), (93, "hair")):
    index = len(ab_tree["m_PreloadTable"])
    ab_tree["m_PreloadTable"].extend([{"m_FileID": 0, "m_PathID": 563}, {"m_FileID": 0, "m_PathID": path_id}])
    ab_tree["m_Container"].append(("assets/miside/" + slot + ".mat", {"preloadIndex": index, "preloadSize": 2, "asset": {"m_FileID": 0, "m_PathID": path_id}}))
ab.save_typetree(ab_tree)
assets.objects = {1: ab, 563: shader, **materials}
assets.assetbundle = ab
assets.flags = 4
cab = "CAB-" + hashlib.md5(shader_bytes).hexdigest()
assets.name = cab
assets.parent = bundle
bundle.files = {cab: assets}
bundle.version_engine = assets.unity_version
bundle.version_player = "5.x.x"
OUT.parent.mkdir(parents=True, exist_ok=True)
OUT.write_bytes(bundle.save(packer="lz4"))

check = UnityPy.load(str(OUT))
copied = next(o for o in check.objects if o.type == ClassIDType.Shader)
assert copied.get_raw_data() == shader_bytes, "Shader object was altered"
assert copied.read_typetree()["m_ParsedForm"] == shader_tree["m_ParsedForm"]
report = {
    "source": str(SOURCE), "pathID": 563,
    "sourceUnityVersion": assets.unity_version,
    "shader": shader_tree["m_ParsedForm"]["m_Name"], "shaderBytes": len(shader_bytes),
    "shaderSHA256": hashlib.sha256(shader_bytes).hexdigest(),
    "shaderBytesUnchanged": True, "compiledPlatforms": shader_tree["platforms"],
    "nativeMaterials": material_evidence,
    "bundle": str(OUT), "bundleBytes": OUT.stat().st_size,
    "bundleSHA256": hashlib.sha256(OUT.read_bytes()).hexdigest(),
    "runtimeValidation": "Pending Unity editor/game load and GPU render",
}
(ROOT / "inspection" / "port-original-shader.json").write_text(json.dumps(report, indent=2), encoding="utf-8")
print(json.dumps(report, indent=2))
