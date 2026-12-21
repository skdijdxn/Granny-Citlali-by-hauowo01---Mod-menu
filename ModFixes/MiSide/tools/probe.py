import UnityPy
p=r'F:/SteamLibrary/steamapps/common/MiSide/MiSideFull_Data/level21';e=UnityPy.load(p);print(len(e.objects));print([o.type.name for o in e.objects[:20]])