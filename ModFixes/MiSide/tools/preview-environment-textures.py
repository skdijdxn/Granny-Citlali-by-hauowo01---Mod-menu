from pathlib import Path
import UnityPy
from PIL import Image, ImageDraw

root = Path("F:/SteamLibrary/steamapps/common/MiSide/MiSideFull_Data")
out = Path("F:/Granny/ModFixes/MiSide/build")
tiles = []
for filename, ids in (("sharedassets4.assets", [305, 252, 312, 225]), ("sharedassets21.assets", [40, 43]), ("resources.assets", [151, 110])):
    env = UnityPy.load(str(root / filename))
    objects = {obj.path_id: obj for obj in env.objects}
    for pid in ids:
        obj = objects[pid]
        tex = obj.read()
        image = tex.image
        image.save(out / ("environment-" + filename.split(".")[0] + "-" + str(pid) + ".png"))
        image.thumbnail((256, 256))
        tile = Image.new("RGB", (270, 290), (65, 65, 65))
        tile.paste(image, (7, 7))
        ImageDraw.Draw(tile).text((7, 264), str(pid) + " " + tex.m_Name, fill="white")
        tiles.append(tile)
canvas = Image.new("RGB", (270 * 4, 290 * 2))
for i, tile in enumerate(tiles):
    canvas.paste(tile, ((i % 4)*270, (i // 4)*290))
canvas.save(out / "environment-textures-contact-sheet.png")
print("Saved source texture previews", len(tiles))
