import pathlib
import UnityPy

root = pathlib.Path(r"F:\Granny\Granny_Data")
needle = "tileable marble floor tile texture"
for path in root.glob("*.assets"):
    if not path.name.startswith(("sharedassets", "resources")):
        continue
    env = UnityPy.load(str(path))
    for obj in env.objects:
        if obj.type.name != "Material":
            continue
        material = obj.read()
        name = getattr(material, "m_Name", "")
        if needle not in name.lower():
            continue
        if name != "Tileable marble floor tile texture (8)":
            continue
        print(path.name, obj.path_id, name, obj.read_typetree())
        if name == "Tileable marble floor tile texture (8)":
            texture = next((candidate for candidate in env.objects if candidate.path_id == 517 and candidate.type.name == "Texture2D"), None)
            if texture is not None:
                image = texture.read().image
                image.save(root.parent / "ModFixes" / "MiSide" / "build" / "vas-texture.png")
                print("Texture", texture.read().m_Name, image.size, image.mode)
