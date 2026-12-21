from pathlib import Path
import UnityPy
import numpy as np
from UnityPy.helpers.MeshHelper import MeshHandler
from PIL import Image, ImageDraw

env = UnityPy.load("F:/SteamLibrary/steamapps/common/MiSide/MiSideFull_Data/sharedassets4.assets")
mesh = next(obj for obj in env.objects if obj.path_id == 659).read()
h = MeshHandler(mesh); h.process()
v = np.asarray(h.m_Vertices)
print("Vertices", len(v), "percentiles", np.percentile(v, [0, 10, 50, 90, 100], axis=0))
for axis in range(3):
    u, counts = np.unique(np.round(v[:, axis], 2), return_counts=True)
    print("Axis", axis, "rows", [(float(a), int(b)) for a,b in zip(u,counts) if b >= 6])
canvas=Image.new("RGB",(1200,500),(45,45,45)); draw=ImageDraw.Draw(canvas)
for panel, (a,b) in enumerate(((0,2),(1,2),(0,1))):
    p=v[:,[a,b]]
    p=(p-p.min(axis=0))/(p.max(axis=0)-p.min(axis=0)+1e-6)
    for x,y in p:
        px=int(panel*400+20+x*360); py=int(470-y*440)
        draw.ellipse((px-2,py-2,px+2,py+2),fill="white")
    draw.text((panel*400+20,5),str((a,b)),fill="yellow")
canvas.save("F:/Granny/ModFixes/MiSide/build/native-window-vertices.png")
print("Submeshes", [(len(t)//3) for t in h.get_triangles()])
