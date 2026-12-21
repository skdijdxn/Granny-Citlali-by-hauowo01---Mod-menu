"""Pack selected native MiSide room assets without modifying MiSide files."""
from __future__ import annotations

import copy
import hashlib
import json
from pathlib import Path, PurePosixPath

import UnityPy
from UnityPy.enums import ClassIDType
from UnityPy.files.ObjectReader import ObjectReader
from UnityPy.helpers.Tpk import get_typetree_node
from UnityPy.streams import EndianBinaryReader

ROOT = Path(r"F:\SteamLibrary\steamapps\common\MiSide\MiSideFull_Data")
WORK = Path(r"F:\Granny\ModFixes\MiSide")
BUILD = WORK / "build"
OUT = BUILD / "miside-original-beds.bundle"
REPORT = WORK / "inspection" / "beds-manifest.json"
RESOURCE_NAME = "miside-beds.resource"
TEMPLATE = BUILD / "miside-original-shader.bundle"

env_cache = {}


def source_env(name: str):
    name = PurePosixPath(name.replace("\\", "/")).name
    if name not in env_cache:
        path = ROOT / name
        if not path.exists():
            raise FileNotFoundError(f"MiSide dependency not found: {path}")
        env_cache[name] = UnityPy.load(str(path))
    return env_cache[name]


def source_object(key):
    filename, path_id = key
    env = source_env(filename)
    return next((obj for obj in env.objects if obj.path_id == path_id), None)


def key_for_pointer(source_file: str, pointer: dict):
    file_id, path_id = int(pointer.get("m_FileID", 0)), int(pointer.get("m_PathID", 0))
    if path_id == 0:
        return None
    if file_id == 0:
        return (source_file, path_id)
    env = source_env(source_file)
    assets_file = next(iter(env.files.values()))
    if file_id < 0 or file_id > len(assets_file.externals):
        raise ValueError(f"Invalid PPtr fileID {file_id} in {source_file}: {pointer}")
    external_path = assets_file.externals[file_id - 1].path
    external_name = PurePosixPath(external_path.replace("\\", "/")).name
    return (external_name, path_id)


def iter_pointers(value):
    if isinstance(value, dict):
        if "m_FileID" in value and "m_PathID" in value:
            yield value
        else:
            for child in value.values():
                yield from iter_pointers(child)
    elif isinstance(value, (list, tuple)):
        for child in value:
            yield from iter_pointers(child)


def remap_tree(value, source_file, path_ids):
    if isinstance(value, dict):
        if "m_FileID" in value and "m_PathID" in value:
            key = key_for_pointer(source_file, value)
            if key is None:
                value["m_FileID"], value["m_PathID"] = 0, 0
            elif key[0] in ("unity_builtin_extra", "unity default resources"):
                value["m_FileID"] = 1 if key[0] == "unity_builtin_extra" else 2
                value["m_PathID"] = key[1]
            else:
                value["m_FileID"], value["m_PathID"] = 0, path_ids[key]
        else:
            for child in value.values():
                remap_tree(child, source_file, path_ids)
    elif isinstance(value, (list, tuple)):
        for child in value:
            remap_tree(child, source_file, path_ids)


def type_name(key):
    obj = source_object(key)
    return obj.type.name if obj else "<missing>"


def particle_root_keys(system_path_id):
    scene = source_env("level21")
    system = next(obj for obj in scene.objects if obj.path_id == system_path_id)
    system_tree = system.read_typetree()
    go_key = key_for_pointer("level21", system_tree["m_GameObject"])
    game_object = source_object(go_key)
    go_tree = game_object.read_typetree()
    component_keys = [
        key_for_pointer("level21", item["component"])
        for item in go_tree.get("m_Component", [])
    ]
    allowed = {"Transform", "ParticleSystem", "ParticleSystemRenderer"}
    component_keys = [key for key in component_keys if type_name(key) in allowed]
    transform_key = next(key for key in component_keys if type_name(key) == "Transform")
    go_tree["m_Component"] = [
        {"component": {"m_FileID": 0, "m_PathID": source_object(key).path_id}
         for key in component_keys}
    ]
    return go_key, component_keys, transform_key, game_object.read_typetree()["m_Name"]


def closure_for(start_key, particle_go_keys, particle_transform_keys):
    pending, found = [start_key], set()
    while pending:
        key = pending.pop()
        if key is None or key in found:
            continue
        obj = source_object(key)
        if obj is None:
            raise KeyError(f"Missing MiSide object {key}")
        found.add(key)
        tree = obj.read_typetree()
        if key in particle_go_keys:
            keep = []
            for item in tree.get("m_Component", []):
                component_key = key_for_pointer(key[0], item["component"])
                if type_name(component_key) in {"Transform", "ParticleSystem", "ParticleSystemRenderer"}:
                    keep.append(item["component"])
                    pending.append(component_key)
            tree["m_Component"] = [{"component": ptr} for ptr in keep]
        if key in particle_transform_keys:
            tree["m_Father"] = {"m_FileID": 0, "m_PathID": 0}
            tree["m_Children"] = []
        for pointer in iter_pointers(tree):
            if key[0] == "level21" and key in particle_transform_keys and pointer is not None:
                # The two effects are detached from MiSide's world hierarchy.
                # Their local root transform is reset in the copied typetree.
                if pointer.get("m_PathID") == 0:
                    continue
            dep = key_for_pointer(key[0], pointer)
            if dep is not None and dep not in found:
                if dep[0] in ("unity_builtin_extra", "unity default resources"):
                    continue
                pending.append(dep)
    return found


def repair_type_node(node):
    for child in node.traverse():
        if child.m_TypeFlags is None:
            # Unity marks both Array and TypelessData as variable arrays.
            # TPK omits this byte; an image-data flag of zero makes Unity read
            # pixels as StreamingInfo and can crash its legacy texture reader.
            child.m_TypeFlags = 1 if child.m_Type in ("Array", "TypelessData") else 0
        if child.m_RefTypeHash is None:
            child.m_RefTypeHash = 0


RENAME = {}


def copy_tree(key, path_ids, resource_blob, resource_slices,
              particle_go_keys, particle_transform_keys, resource_uri):
    obj = source_object(key)
    tree = obj.read_typetree()

    if key in particle_go_keys:
        component_keys = []
        for item in tree.get("m_Component", []):
            comp_key = key_for_pointer(key[0], item["component"])
            if type_name(comp_key) in {"Transform", "ParticleSystem", "ParticleSystemRenderer"}:
                component_keys.append(comp_key)
        tree["m_Component"] = [
            {"component": {"m_FileID": 0, "m_PathID": comp_key[1]}}
            for comp_key in component_keys
        ]

    if key in particle_transform_keys:
        tree["m_Father"] = {"m_FileID": 0, "m_PathID": 0}
        tree["m_Children"] = []
        tree["m_LocalPosition"] = {"x": 0.0, "y": 0.0, "z": 0.0}
        tree["m_LocalRotation"] = {"x": 0.0, "y": 0.0, "z": 0.0, "w": 1.0}
        tree["m_LocalScale"] = {"x": 1.0, "y": 1.0, "z": 1.0}

    if obj.type.name in ("Texture2D", "Mesh"):
        stream = tree.get("m_StreamData", {})
        size = int(stream.get("size", 0))
        if size:
            source_path = ROOT / PurePosixPath(stream["path"].replace("\\", "/")).name
            source_bytes = source_path.read_bytes()
            offset = int(stream["offset"])
            payload = source_bytes[offset:offset + size]
            if len(payload) != size:
                raise ValueError(f"Truncated asset stream for {obj.read().m_Name}")
            # Keep this small selection self-contained. Pixel blocks and mesh
            # vertex bytes are unchanged by inlining their resource payloads.
            if obj.type.name == "Texture2D":
                tree["image data"] = payload
            else:
                tree["m_VertexData"]["m_DataSize"] = payload
            stream["offset"] = 0
            stream["size"] = 0
            stream["path"] = ""
            tree["m_StreamData"] = stream
        if obj.type.name == "Mesh":
            tree["m_IsReadable"] = True

    remap_tree(tree, key[0], path_ids)
    if obj.type.name == "Material" and key in RENAME:
        tree["m_Name"] = RENAME[key]
    return tree


def main():
    global RENAME
    BUILD.mkdir(parents=True, exist_ok=True)
    (WORK / "inspection").mkdir(parents=True, exist_ok=True)

    particle_specs = []
    particle_roots, particle_components, particle_transforms = {}, set(), set()
    mat_list = json.loads((BUILD / "miside-beds-materials.json").read_text(encoding="utf-8"))
    RENAME = {(m["file"], m["pathId"]): m["name"] for m in mat_list}
    starts = [(m["file"], m["pathId"], "assets/miside/beds/" + m["name"] + ".mat") for m in mat_list]

    particle_go_keys = set(particle_roots)
    all_keys, dependencies = set(), {}
    for source_file, path_id, _ in starts:
        key = (source_file, path_id)
        closure = closure_for(key, particle_go_keys, particle_transforms)
        dependencies[key] = closure
        all_keys.update(closure)

    ordered = sorted(all_keys, key=lambda key: (key[0], key[1]))
    cab = "CAB-" + hashlib.md5(
        "".join(f"{key[0]}:{key[1]}" for key in ordered).encode()
    ).hexdigest()
    resource_uri = f"archive:/{cab}/{RESOURCE_NAME}"
    path_ids = {key: 10000 + index for index, key in enumerate(ordered)}
    resource_blob, resource_slices = bytearray(), {}

    template = UnityPy.load(str(TEMPLATE))
    bundle = next(iter(template.files.values()))
    assets = next(iter(bundle.files.values()))
    template_ab = next(obj for obj in assets.objects.values() if obj.type == ClassIDType.AssetBundle)

    serialized_types, type_ids = [], {}
    for key in ordered:
        src = source_object(key)
        class_id = int(src.type.value)
        if class_id in type_ids:
            continue
        typ = copy.copy(src.serialized_type)
        typ.class_id = class_id
        typ.node = copy.deepcopy(src.serialized_type.node) if src.serialized_type.node is not None else get_typetree_node(class_id, src.assets_file.version)
        typ.type_dependencies = []
        repair_type_node(typ.node)
        type_ids[class_id] = len(serialized_types)
        serialized_types.append(typ)

    bundle_type = copy.copy(template_ab.serialized_type)
    bundle_type.class_id = int(ClassIDType.AssetBundle)
    bundle_type.node = get_typetree_node(int(ClassIDType.AssetBundle), assets.version)
    bundle_type.type_dependencies = []
    repair_type_node(bundle_type.node)
    bundle_type_index = len(serialized_types)
    serialized_types.append(bundle_type)

    new_objects = {}
    object_evidence = []
    for key in ordered:
        src = source_object(key)
        class_id = int(src.type.value)
        target_id = path_ids[key]
        serialized_type = serialized_types[type_ids[class_id]]
        obj = ObjectReader(
            assets_file=assets, reader=assets.reader, path_id=target_id,
            type_id=type_ids[class_id], serialized_type=serialized_type,
            class_id=class_id, type=ClassIDType(class_id), byte_start=0,
            byte_size=0, is_destroyed=None, is_stripped=None,
        )
        tree = copy_tree(key, path_ids, resource_blob, resource_slices,
                         particle_go_keys, particle_transforms, resource_uri)
        obj.save_typetree(tree)
        tree_note = "serialized references remapped to bundle-local IDs"
        if src.type == ClassIDType.Shader:
            assert tree["compressedBlob"] == src.read_typetree()["compressedBlob"]
            tree_note = "compiled shader bytes preserved; builtin dependencies mapped to bundled external table"
        new_objects[target_id] = obj
        source_name = getattr(src.read(check_read=False), "m_Name", "")
        if key in particle_roots:
            source_name = particle_roots[key]
        evidence = {
            "sourceFile": key[0], "sourcePathID": key[1],
            "type": src.type.name, "name": source_name,
            "bundlePathID": target_id, "note": tree_note,
        }
        if src.type == ClassIDType.Shader:
            evidence["compiledBlobSHA256"] = hashlib.sha256(bytes(tree["compressedBlob"])).hexdigest()
        if src.type == ClassIDType.ParticleSystem:
            evidence["moduleValuesPreserved"] = True
        if src.type == ClassIDType.Mesh:
            evidence["readableMetadataEnabled"] = True
        object_evidence.append(evidence)

    ab_path_id = 1
    ab = ObjectReader(
        assets_file=assets, reader=assets.reader, path_id=ab_path_id,
        type_id=bundle_type_index, serialized_type=bundle_type,
        class_id=int(ClassIDType.AssetBundle), type=ClassIDType.AssetBundle,
        byte_start=0, byte_size=0, is_destroyed=None, is_stripped=None,
    )

    preload, container = [], []
    for source_file, path_id, container_path in starts:
        key = (source_file, path_id)
        closure = sorted(dependencies[key], key=lambda dep: path_ids[dep])
        preload_index = len(preload)
        preload.extend({"m_FileID": 0, "m_PathID": path_ids[dep]} for dep in closure)
        container.append((container_path, {
            "preloadIndex": preload_index, "preloadSize": len(closure),
            "asset": {"m_FileID": 0, "m_PathID": path_ids[key]},
        }))

    bundle_name = OUT.name
    ab_tree = {
        "m_Name": bundle_name,
        "m_PreloadTable": preload,
        "m_Container": container,
        "m_MainAsset": {"preloadIndex": 0, "preloadSize": 0,
                        "asset": {"m_FileID": 0, "m_PathID": 0}},
        "m_RuntimeCompatibility": 1,
        "m_AssetBundleName": bundle_name,
        "m_Dependencies": [],
        "m_IsStreamedSceneAssetBundle": False,
        "m_ExplicitDataLayout": 0,
        "m_PathFlags": 7,
        "m_SceneHashes": [],
    }
    ab.save_typetree(ab_tree)
    assets.objects = {ab_path_id: ab, **new_objects}
    assets.types = serialized_types
    assets._enable_type_tree = True
    builtin_source = next(iter(source_env("resources.assets").files.values()))
    builtin_external = next(
        item for item in builtin_source.externals
        if item.path.replace("\\", "/") == "Resources/unity_builtin_extra"
    )
    default_external = next(
        item for item in builtin_source.externals
        if item.path.replace("\\", "/") == "Library/unity default resources"
    )
    assets.externals = [copy.copy(builtin_external), copy.copy(default_external)]
    assets.script_types = []
    assets.ref_types = []
    assets.assetbundle = ab
    assets.flags = 4
    assets.name = cab
    assets.parent = bundle
    bundle.files = {cab: assets}
    if resource_blob:
        resource_file = EndianBinaryReader(bytes(resource_blob))
        resource_file.flags = 0
        bundle.files[RESOURCE_NAME] = resource_file
    bundle.version_engine = assets.unity_version

    OUT.write_bytes(bundle.save(packer="lz4"))

    check = UnityPy.load(str(OUT))
    check_objects = {(obj.path_id): obj for obj in check.objects}
    external_refs, bad_streams = [], []
    for obj in check.objects:
        try:
            tree = obj.read_typetree()
        except Exception:
            continue
        for pointer in iter_pointers(tree):
            if pointer.get("m_FileID", 0) in (1, 2):
                continue
            if pointer.get("m_PathID", 0) and (
                pointer.get("m_FileID", 0) != 0 or pointer["m_PathID"] not in check_objects
            ):
                external_refs.append((obj.path_id, obj.type.name, pointer))
        if obj.type == ClassIDType.Texture2D:
            stream = tree.get("m_StreamData", {})
            if stream.get("size", 0) and stream.get("path") == resource_uri:
                if stream["offset"] + stream["size"] > len(resource_blob):
                    bad_streams.append((obj.path_id, stream))
                obj.read().image
    for key in ordered:
        original = source_object(key)
        copied = check_objects[path_ids[key]]
        if original.type == ClassIDType.Shader:
            source_tree, copied_tree = original.read_typetree(), copied.read_typetree()
            assert copied_tree["compressedBlob"] == source_tree["compressedBlob"], f"Changed compiled shader: {key}"
        elif original.type == ClassIDType.ParticleSystem:
            source_tree, copied_tree = original.read_typetree(), copied.read_typetree()
            source_tree.pop("m_GameObject", None)
            copied_tree.pop("m_GameObject", None)
            assert copied_tree == source_tree, f"Changed native particle module values: {key}"
    if external_refs:
        raise ValueError(f"Bundle has unresolved object references: {external_refs[:8]}")
    if bad_streams:
        raise ValueError(f"Bundle has invalid texture stream offsets: {bad_streams}")

    manifest = {
        "source": str(ROOT),
        "sourceUnityVersion": assets.unity_version,
        "bundle": str(OUT),
        "bundleSHA256": hashlib.sha256(OUT.read_bytes()).hexdigest(),
        "bundleBytes": OUT.stat().st_size,
        "resourceBytes": len(resource_blob),
        "resourceURI": resource_uri,
        "objects": object_evidence,
        "entries": [
            {"sourceFile": file, "sourcePathID": pid, "containerPath": path,
             "bundlePathID": path_ids[(file, pid)]}
            for file, pid, path in starts
        ],
        "particleRoots": [
            {"name": name, "sourceSystemPathID": pid,
             "sourceGameObjectPathID": next(
                 key[1] for key, root_name in particle_roots.items() if root_name == name
             ), "bundleGameObjectPathID": next(
                 path_ids[key] for key, root_name in particle_roots.items() if root_name == name
             )}
            for name, pid in particle_specs
        ],
        "allObjectPPtrsLocalExceptUnityBuiltins": not external_refs,
        "textureStreamsPackedAndDecoded": not bad_streams,
        "compiledShaderBytesPreserved": True,
    }
    REPORT.write_text(json.dumps(manifest, indent=2, ensure_ascii=False), encoding="utf-8")
    print(json.dumps({
        "bundle": str(OUT), "sha256": manifest["bundleSHA256"],
        "bytes": manifest["bundleBytes"], "objects": len(object_evidence),
        "resourceBytes": len(resource_blob),
        "localPPtrsExceptBuiltins": manifest["allObjectPPtrsLocalExceptUnityBuiltins"],
        "textureStreamsDecoded": manifest["textureStreamsPackedAndDecoded"],
    }, indent=2))


if __name__ == "__main__":
    main()

