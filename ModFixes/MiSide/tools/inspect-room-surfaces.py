import pathlib
import sys
import UnityPy

sys.stdout.reconfigure(encoding="utf-8")


def hierarchy(env):
    objects = {obj.path_id: obj for obj in env.objects}
    game_objects = {pid: obj.read() for pid, obj in objects.items() if obj.type.name == "GameObject"}
    transforms = {pid: obj.read() for pid, obj in objects.items() if obj.type.name in ("Transform", "RectTransform")}
    transform_by_game_object = {item.m_GameObject.path_id: pid for pid, item in transforms.items()}
    def path(game_object):
        if game_object not in game_objects:
            return str(game_object)
        transform = transforms.get(transform_by_game_object.get(game_object))
        name = game_objects[game_object].m_Name
        if transform and transform.m_Father.path_id:
            return path(transform.m_Father.read().m_GameObject.path_id) + "/" + name
        return name
    return objects, game_objects, transforms, path


def main():
    granny = pathlib.Path("F:/Granny/Granny_Data")
    miside = pathlib.Path("F:/SteamLibrary/steamapps/common/MiSide/MiSideFull_Data")
    for label, file in (("GRANNY", granny / "level3"), ("MISIDE", miside / "level21")):
        env = UnityPy.load(str(file))
        objects, gos, transforms, path = hierarchy(env)
        print("==", label, file)
        seen_materials = set()
        for obj in env.objects:
            if obj.type.name not in ("MeshRenderer", "MeshFilter", "Mesh", "ParticleSystem", "ParticleSystemRenderer"):
                continue
            item = obj.read()
            go_ref = getattr(item, "m_GameObject", None)
            if go_ref is None:
                continue
            object_path = path(go_ref.path_id)
            if label == "GRANNY":
                if obj.type.name != "MeshRenderer":
                    continue
                mats = []
                is_window = "window" in object_path.lower()
                for ref in item.m_Materials:
                    try:
                        material = ref.read()
                        name = material.m_Name
                        if name == "HouseWindow":
                            is_window = True
                        if name in seen_materials:
                            continue
                        seen_materials.add(name)
                        if not any(word in name.lower() for word in ("floor", "housebaked", "houseupdate", "wood", "window", "wall", "garage")):
                            continue
                        tex = material.m_SavedProperties.m_TexEnvs
                        tex_names = []
                        for env_name, env_map in tex:
                            target = env_map.m_Texture.read() if env_map.m_Texture.path_id else None
                            tex_names.append((env_name, target.m_Name if target else ""))
                        mats.append((name, tex_names))
                    except Exception:
                        mats.append(str(ref.path_id))
                if mats:
                    if is_window:
                        go_id = item.m_GameObject.path_id
                        transform = transforms.get(next((pid for pid, t in transforms.items() if t.m_GameObject.path_id == go_id), None))
                        mesh_ref = next((component for component in gos[go_id].m_Components if objects[component.path_id].type.name == "MeshFilter"), None)
                        mesh_info = None
                        if mesh_ref:
                            mesh_filter = objects[mesh_ref.path_id].read()
                            mesh = mesh_filter.m_Mesh.read()
                            mesh_info = (mesh.m_Name, mesh.m_LocalAABB.m_Center, mesh.m_LocalAABB.m_Extent)
                        print("WINDOW", obj.path_id, object_path, "transform=", (transform.m_LocalPosition, transform.m_LocalRotation, transform.m_LocalScale) if transform else None, "mesh=", mesh_info, "materials=", mats)
            else:
                if obj.type.name == "MeshRenderer" and ("windows kitchen" in object_path.lower() or "wall kitchen" in object_path.lower() or "floorbedroom" in object_path.lower()):
                    go_id = item.m_GameObject.path_id
                    transform = next((t for t in transforms.values() if t.m_GameObject.path_id == go_id), None)
                    mesh_ref = next((component for component in gos[go_id].m_Components if objects[component.path_id].type.name == "MeshFilter"), None)
                    mesh_info = None
                    if mesh_ref:
                        mesh_filter = objects[mesh_ref.path_id].read()
                        mesh = mesh_filter.m_Mesh.read()
                        mesh_info = (mesh.m_Name, mesh.m_LocalAABB.m_Center, mesh.m_LocalAABB.m_Extent)
                    mats = [ref.read().m_Name for ref in item.m_Materials]
                    print("WINDOW/SURFACE", obj.path_id, object_path, "transform=", (transform.m_LocalPosition, transform.m_LocalRotation, transform.m_LocalScale) if transform else None, "mesh=", mesh_info, "materials=", mats)


if __name__ == "__main__":
    main()
