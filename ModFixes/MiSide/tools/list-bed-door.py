import UnityPy, sys, re, glob, os
sys.stdout.reconfigure(encoding="utf-8")
root=r"F:\SteamLibrary\steamapps\common\MiSide\MiSideFull_Data"
pat=re.compile(r"bed|bear|pillow|kudde|teddy|door|ceiling|tak|skirt|baseboard|molding|list",re.I)
for f in sorted(glob.glob(root+"\\level*"), key=lambda p:int(re.findall(r"level(\d+)$",p)[0]) if re.findall(r"level(\d+)$",p) else 0):
    if f.endswith(".resS") or "." in os.path.basename(f): continue
    try: e=UnityPy.load(f)
    except Exception as ex: print(f,"ERR",ex); continue
    names={}
    for o in e.objects:
        if o.type.name=="GameObject":
            try: n=o.read().m_Name
            except: continue
            if pat.search(n): names[n]=names.get(n,0)+1
    print("==",os.path.basename(f),len(e.objects)); 
    print(", ".join(f"{k}x{v}" for k,v in sorted(names.items()))[:1500])
