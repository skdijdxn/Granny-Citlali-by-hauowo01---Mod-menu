import sys, json, struct; sys.path.insert(0,'.')
from mslib import *
from scipy.sparse import coo_matrix
from scipy.sparse.csgraph import connected_components
from UnityPy.helpers.MeshHelper import MeshHandler
B=r"F:\Granny\ModFixes\MiSide\build"
S=Scene(r"F:\Granny\Granny_Data\level3")
gos={p:o.read() for p,o in S.objs.items() if o.type.name=="GameObject"}
heads={g.m_Name:world_mat(S.tf[p])[:3,3] for p,g in gos.items() if g.m_Name.startswith("bedHead")}
targets={}
for rid,o in S.renderers():
    go,r,tree,mats=S.info(rid)
    if go.m_Name in("FurnitureSovrum1","FurnitureBedroom2"): targets[go.m_Name]=rid
beds=[]; PAD=0.12
for name,rid in targets.items():
    go,r,tree,mats=S.info(rid)
    m=S.mesh(rid); v=m["verts"]
    # material properties of furniture
    mat=r.m_Materials[0].read(); 
    print(name,"material",mat.m_Name,"tris",[len(x) for x in m["subs"]])
    h=MeshHandler(S.filters[r.m_GameObject.path_id].m_Mesh.deref().read()); h.process()
    tang=np.array(h.m_Tangents,dtype=np.float64) if h.m_Tangents is not None and len(h.m_Tangents) else None
    print("  has tangents:",tang is not None, "uv1:",h.m_UV1 is not None and len(h.m_UV1)>0)
    bedtri=[]
    for si,tris in enumerate(m["subs"]):
        key=np.round(v,3); _,inv=np.unique(key,axis=0,return_inverse=True); inv=inv.reshape(-1)
        n=inv.max()+1; a=inv[tris[:,0]];b=inv[tris[:,1]];c=inv[tris[:,2]]
        G=coo_matrix((np.ones(len(a)*2),(np.r_[a,b],np.r_[b,c])),shape=(n,n))
        nc,lab=connected_components(G,directed=False); tl=lab[a]
        groups={}
        for comp in np.unique(tl):
            sel=tris[tl==comp]
            if len(sel) not in (32,84): continue
            pts=v[np.unique(sel)]; sz=pts.max(0)-pts.min(0)
            if 3.0<min(sz[0],sz[2])<4.0 and 7.0<max(sz[0],sz[2])<8.0:
                c0=(pts.min(0)+pts.max(0))/2; key=(round(c0[0],0),round(c0[2],0)); groups.setdefault(key,[]).append(pts)
        # grow each bed AABB to include sibling comps (legs) within the footprint
        for key,plist in groups.items():
            lo=np.min([p.min(0) for p in plist],axis=0); hi=np.max([p.max(0) for p in plist],axis=0)
            c0=(lo+hi)/2
            beds.append(dict(renderer=name,lo=lo,hi=hi))
    # use bed AABBs for this renderer (plus bathroom hiding closet on FurnitureBedroom2)
    mine=[b for b in beds if b["renderer"]==name]
    keep=[];removed=0
    newsubs=[]
    for si,tris in enumerate(m["subs"]):
        cen=v[tris].mean(axis=1); drop=np.zeros(len(tris),bool)
        for b in mine:
            lo,hi=b["lo"],b["hi"]
            inside=(cen[:,0]>lo[0]-PAD)&(cen[:,0]<hi[0]+PAD)&(cen[:,2]>lo[2]-PAD)&(cen[:,2]<hi[2]+PAD)&(cen[:,1]>lo[1]-0.95)&(cen[:,1]<hi[1]+.9)
            drop|=inside
        if name == "FurnitureBedroom2":
            # Also remove player-room wardrobe, old player-room table, old player-room dresser,
            # AND ALL old Granny bathroom furniture (replaced by full Mila bedroom & bathroom!)
            player_wardrobe = (cen[:,0]>=2.00)&(cen[:,0]<=3.80)&(cen[:,1]>=20.00)&(cen[:,1]<=25.30)&(cen[:,2]>=-12.80)&(cen[:,2]<=-11.10)
            player_table = (cen[:,0]>=6.80)&(cen[:,0]<=12.50)&(cen[:,1]>=20.00)&(cen[:,1]<=22.55)&(cen[:,2]>=-4.55)&(cen[:,2]<=-1.88)
            player_dresser = (cen[:,0]>=11.70)&(cen[:,0]<=14.70)&(cen[:,1]>=20.00)&(cen[:,1]<=23.70)&(cen[:,2]>=-12.70)&(cen[:,2]<=-11.35)
            all_old_bathroom = (cen[:,0]>=6.25)&(cen[:,0]<=19.70)&(cen[:,1]>=19.90)&(cen[:,1]<=26.50)&(cen[:,2]>=-1.50)&(cen[:,2]<=13.95)
            drop |= player_wardrobe | player_table | player_dresser | all_old_bathroom
        elif name == "FurnitureSovrum1":
            # Remove old Granny dressers in Mid-South & West-North bedrooms, old East table in West-North bedroom,
            # and old floating brown wall shelf above Mid-South PC desk (X=-15.19..-14.20, Y=23.91..24.34, Z=-8.07..-3.75)
            mid_dresser = (cen[:,0]>=-11.00)&(cen[:,0]<=-8.00)&(cen[:,1]>=20.00)&(cen[:,1]<=23.70)&(cen[:,2]>=-3.15)&(cen[:,2]<=-1.80)
            mid_shelf = (cen[:,0]>=-15.25)&(cen[:,0]<=-14.10)&(cen[:,1]>=23.80)&(cen[:,1]<=24.45)&(cen[:,2]>=-8.20)&(cen[:,2]<=-3.65)
            west_dresser = (cen[:,0]>=-15.30)&(cen[:,0]<=-12.25)&(cen[:,1]>=20.00)&(cen[:,1]<=23.70)&(cen[:,2]>=-1.45)&(cen[:,2]<=-0.10)
            west_table = (cen[:,0]>=-10.35)&(cen[:,0]<=-7.60)&(cen[:,1]>=20.00)&(cen[:,1]<=22.60)&(cen[:,2]>=2.35)&(cen[:,2]<=8.10)
            drop |= mid_dresser | mid_shelf | west_dresser | west_table
        removed+=drop.sum(); newsubs.append(tris[~drop])
    print("  removed",removed,"of",sum(len(x) for x in m['subs']))
    used=np.unique(np.concatenate([x.flatten() for x in newsubs])); remap=-np.ones(len(v),np.int64); remap[used]=np.arange(len(used))
    with open(f"{B}\\granny-furniture-{name}.bin","wb") as f:
        f.write(b"MIFUR001"); f.write(struct.pack("<iii",len(used),len(newsubs),1 if tang is not None else 0))
        f.write(v[used].astype("<f4").tobytes()); f.write(m["nrm"][used].astype("<f4").tobytes()); f.write(m["uv"][used].astype("<f4").tobytes())
        if tang is not None: f.write(tang[used][:,:4].astype("<f4").tobytes())
        for t in newsubs:
            idx=remap[t].flatten(); f.write(struct.pack("<i",len(idx))); f.write(idx.astype("<i4").tobytes())
out=[]
for b in beds:
    lo,hi=b["lo"],b["hi"]; ext=hi-lo
    along_x=ext[0]>ext[2]
    c=(lo+hi)/2
    head=min(heads.values(),key=lambda p:np.linalg.norm(p[[0,2]]-c[[0,2]]))
    if along_x:
        L=np.array([1,0,0.]) if abs(head[0]-lo[0])<abs(head[0]-hi[0]) else np.array([-1,0,0.])
    else:
        L=np.array([0,0,1.]) if abs(head[2]-lo[2])<abs(head[2]-hi[2]) else np.array([0,0,-1.])
    if b["renderer"] == "FurnitureBedroom2":
        L = -L
    length=ext[0] if along_x else ext[2]; width=ext[2] if along_x else ext[0]
    headpos=c-L*length/2; headpos[1]=lo[1]-0.8886
    out.append(dict(renderer=b["renderer"],origin=headpos.tolist(),L=L.tolist(),width=float(width),length=float(length),height=float(ext[1]+0.8886),lo=lo.tolist(),hi=hi.tolist()))
    print(out[-1])
json.dump(out,open(B+r"\granny-beds.json","w"),indent=1)


with open(B+r"\granny-beds.bin","wb") as f:
    f.write(struct.pack("<i",len(out)))
    for b in out:
        nm=b["renderer"].encode("utf-8"); f.write(bytes([len(nm)])+nm)
        f.write(struct.pack("<3f",*b["origin"])); f.write(struct.pack("<3f",*b["L"])); f.write(struct.pack("<2f",b["width"],b["length"]))

def write_furniture_without_box(name, rid, drop_fn):
    go,r,tree,mats=S.info(rid)
    m=S.mesh(rid); v=m["verts"]
    h=MeshHandler(S.filters[r.m_GameObject.path_id].m_Mesh.deref().read()); h.process()
    tang=np.array(h.m_Tangents,dtype=np.float64) if h.m_Tangents is not None and len(h.m_Tangents) else None
    newsubs=[]; removed=0
    for tris in m["subs"]:
        drop=drop_fn(v[tris].mean(axis=1))
        removed+=int(drop.sum()); newsubs.append(tris[~drop])
    print(" ", name, "removed", removed, "of", sum(len(x) for x in m["subs"]))
    used=np.unique(np.concatenate([x.flatten() for x in newsubs])); remap=-np.ones(len(v),np.int64); remap[used]=np.arange(len(used))
    with open(f"{B}\\granny-furniture-{name}.bin","wb") as f:
        f.write(b"MIFUR001"); f.write(struct.pack("<iii",len(used),len(newsubs),1 if tang is not None else 0))
        f.write(v[used].astype("<f4").tobytes()); f.write(m["nrm"][used].astype("<f4").tobytes()); f.write(m["uv"][used].astype("<f4").tobytes())
        if tang is not None: f.write(tang[used][:,:4].astype("<f4").tobytes())
        for t in newsubs:
            idx=remap[t].flatten(); f.write(struct.pack("<i",len(idx))); f.write(idx.astype("<i4").tobytes())

write_furniture_without_box(
    "KitchenFurniture", 7681,
    lambda cen: (cen[:,0]>=10.50)&(cen[:,0]<=13.75)&(cen[:,1]>=13.25)&(cen[:,1]<=16.05)&(cen[:,2]>=4.45)&(cen[:,2]<=10.55)
)
write_furniture_without_box(
    "HallFurniture2", 7728,
    lambda cen: (
        # Remove ALL old Granny furniture inside Floor 1 NW Living Room (RumBV: X<-7.50, Z in [-1.50..14.0])
        # AND remove the hiding wardrobe in the Main Front Door foyer (X=[-4.46..-2.96], Y=[13.31..18.06], Z=[3.48..4.95])
        # AND remove the 2 old dark wooden candle wall shelves flanking the Main Front Door (replaced by MiSide shelves)!
        ((cen[:,0]>=-20.80)&(cen[:,0]<=-7.50)&(cen[:,1]>=13.15)&(cen[:,1]<=19.30)&(cen[:,2]>=-1.50)&(cen[:,2]<=14.05)) |
        ((cen[:,0]>=-4.60)&(cen[:,0]<=-2.85)&(cen[:,1]>=13.15)&(cen[:,1]<=18.30)&(cen[:,2]>=3.35)&(cen[:,2]<=5.10)) |
        ((cen[:,0]>=-4.85)&(cen[:,0]<=-3.90)&(cen[:,1]>=16.50)&(cen[:,1]<=16.95)&(cen[:,2]>=13.20)&(cen[:,2]<=14.02)) |
        ((cen[:,0]>=2.86)&(cen[:,0]<=3.82)&(cen[:,1]>=16.50)&(cen[:,1]<=16.95)&(cen[:,2]>=13.20)&(cen[:,2]<=14.02))
    )
)
write_furniture_without_box(
    "Furniture", 7778,
    lambda cen: (
        # Living room armchair (replaced by MiSide_SofaChair)
        ((cen[:,0]>=-13.35)&(cen[:,0]<=-9.75)&(cen[:,1]>=13.20)&(cen[:,1]<=15.50)&(cen[:,2]>=-10.50)&(cen[:,2]<=-6.95)) |
        # Living room old sofa (replaced by Mila CornerSofa + Plant 6)
        ((cen[:,0]>=-20.70)&(cen[:,0]<=-14.30)&(cen[:,1]>=13.10)&(cen[:,1]<=15.90)&(cen[:,2]>=-12.70)&(cen[:,2]<=-9.00)) |
        # Living room old CRT TV on top of TV stand (replaced by Mila KitchenTv; keeps TV stand & VCR)
        ((cen[:,0]>=-18.40)&(cen[:,0]<=-16.40)&(cen[:,1]>=15.035)&(cen[:,1]<=16.60)&(cen[:,2]>=-4.30)&(cen[:,2]<=-2.30)) |
        # Backyard-door oval dining table + 4 wooden chairs (replaced by scaled Mila kitchen table + 4 Mila dining chairs)
        ((cen[:,0]>=7.45)&(cen[:,0]<=16.10)&(cen[:,1]>=13.15)&(cen[:,1]<=16.50)&(cen[:,2]>=-10.80)&(cen[:,2]<=-4.70)) |
        # F1_Dining_SE old tall black Vitrin cabinet on South wall (replaced by Cappie vanity + guitar)
        ((cen[:,0]>=1.55)&(cen[:,0]<=5.35)&(cen[:,1]>=13.20)&(cen[:,1]<=19.20)&(cen[:,2]>=-12.75)&(cen[:,2]<=-11.55)) |
        # F1_Dining_SE old black wall shelf on North wall (replaced by Cappie TumbBedroom + CubeShelves)
        ((cen[:,0]>=0.85)&(cen[:,0]<=5.85)&(cen[:,1]>=17.30)&(cen[:,1]<=17.85)&(cen[:,2]>=-2.55)&(cen[:,2]<=-1.75))
    )
)

# Rebuild clean world-space MeshCollider payloads (MIPCOL01) directly from level3 MeshColliders
# so old beds, old kitchen table, old backyard dining table+chairs, old bathroom toilet/mirror/closet,
# and old player desk/wardrobe never leave ghost hitboxes behind!
def write_collision_without_box(obj_name, out_filename, drop_fn):
    for p, o in S.objs.items():
        if o.type.name != "MeshCollider":
            continue
        d = o.read()
        gp = d.m_GameObject.path_id
        if gp not in gos or gos[gp].m_Name != obj_name:
            continue
        mesh = d.m_Mesh.deref().read()
        h = MeshHandler(mesh); h.process()
        v = np.array(h.m_Vertices, dtype=np.float64)
        M = world_mat(S.tf[gp])
        wv = (M[:3,:3] @ v.T).T + M[:3,3]
        tris = np.concatenate([np.array(x, dtype=np.int32).reshape(-1, 3) for x in h.get_triangles()], axis=0)
        cen = wv[tris].mean(axis=1)
        drop = drop_fn(cen)
        kept = tris[~drop]
        used, remap = np.unique(kept.flatten(), return_inverse=True)
        out_v = wv[used].astype("<f4")
        out_i = remap.astype("<i4")
        out_p = B + "\\" + out_filename
        with open(out_p, "wb") as f:
            f.write(b"MIPCOL01")
            f.write(struct.pack("<ii", len(out_v), len(out_i)))
            f.write(out_v.tobytes())
            f.write(out_i.tobytes())
        print(f"  {out_filename}: removed {int(drop.sum())} of {len(tris)} collider tris -> kept {len(kept)}")
        return
    raise RuntimeError(f"MeshCollider not found for {obj_name}")

def beds_drop_mask(renderer_name, cen):
    drop = np.zeros(len(cen), bool)
    for b in beds:
        if b["renderer"] != renderer_name:
            continue
        lo, hi = b["lo"], b["hi"]
        drop |= (cen[:,0]>lo[0]-PAD)&(cen[:,0]<hi[0]+PAD)&(cen[:,2]>lo[2]-PAD)&(cen[:,2]<hi[2]+PAD)&(cen[:,1]>lo[1]-0.95)&(cen[:,1]<hi[1]+0.90)
    return drop

write_collision_without_box(
    "FurnitureBedroom2", "granny-player-bedroom-collision.bin",
    lambda cen: (
        beds_drop_mask("FurnitureBedroom2", cen) |
        ((cen[:,0]>=2.00)&(cen[:,0]<=3.80)&(cen[:,1]>=20.00)&(cen[:,1]<=25.30)&(cen[:,2]>=-12.80)&(cen[:,2]<=-11.10)) |
        ((cen[:,0]>=6.80)&(cen[:,0]<=12.50)&(cen[:,1]>=20.00)&(cen[:,1]<=22.55)&(cen[:,2]>=-4.55)&(cen[:,2]<=-1.88)) |
        ((cen[:,0]>=11.70)&(cen[:,0]<=14.70)&(cen[:,1]>=20.00)&(cen[:,1]<=23.70)&(cen[:,2]>=-12.70)&(cen[:,2]<=-11.35)) |
        ((cen[:,0]>=6.25)&(cen[:,0]<=19.70)&(cen[:,1]>=19.90)&(cen[:,1]<=26.50)&(cen[:,2]>=-1.50)&(cen[:,2]<=13.95))
    )
)
write_collision_without_box(
    "FurnitureSovrum1", "granny-sovrum1-collision.bin",
    lambda cen: (
        beds_drop_mask("FurnitureSovrum1", cen) |
        ((cen[:,0]>=-11.00)&(cen[:,0]<=-8.00)&(cen[:,1]>=20.00)&(cen[:,1]<=23.70)&(cen[:,2]>=-3.15)&(cen[:,2]<=-1.80)) |
        ((cen[:,0]>=-15.25)&(cen[:,0]<=-14.10)&(cen[:,1]>=23.80)&(cen[:,1]<=24.45)&(cen[:,2]>=-8.20)&(cen[:,2]<=-3.65)) |
        ((cen[:,0]>=-15.30)&(cen[:,0]<=-12.25)&(cen[:,1]>=20.00)&(cen[:,1]<=23.70)&(cen[:,2]>=-1.45)&(cen[:,2]<=-0.10)) |
        ((cen[:,0]>=-10.35)&(cen[:,0]<=-7.60)&(cen[:,1]>=20.00)&(cen[:,1]<=22.60)&(cen[:,2]>=2.35)&(cen[:,2]<=8.10))
    )
)
write_collision_without_box(
    "KitchenFurniture", "granny-kitchen-collision.bin",
    lambda cen: (cen[:,0]>=10.50)&(cen[:,0]<=13.75)&(cen[:,1]>=13.25)&(cen[:,1]<=16.05)&(cen[:,2]>=4.45)&(cen[:,2]<=10.55)
)
write_collision_without_box(
    "Furniture", "granny-living-dining-collision.bin",
    lambda cen: (
        ((cen[:,0]>=7.45)&(cen[:,0]<=16.10)&(cen[:,1]>=13.15)&(cen[:,1]<=16.50)&(cen[:,2]>=-10.80)&(cen[:,2]<=-4.70)) |
        ((cen[:,0]>=1.55)&(cen[:,0]<=5.35)&(cen[:,1]>=13.20)&(cen[:,1]<=19.20)&(cen[:,2]>=-12.75)&(cen[:,2]<=-11.55)) |
        ((cen[:,0]>=0.85)&(cen[:,0]<=5.85)&(cen[:,1]>=17.30)&(cen[:,1]<=17.85)&(cen[:,2]>=-2.55)&(cen[:,2]<=-1.75))
    )
)
write_collision_without_box(
    "HallFurniture2", "granny-hallfurniture2-collision.bin",
    lambda cen: (
        ((cen[:,0]>=-20.80)&(cen[:,0]<=-7.50)&(cen[:,1]>=13.15)&(cen[:,1]<=19.30)&(cen[:,2]>=-1.50)&(cen[:,2]<=14.05)) |
        ((cen[:,0]>=-4.60)&(cen[:,0]<=-2.85)&(cen[:,1]>=13.15)&(cen[:,1]<=18.30)&(cen[:,2]>=3.35)&(cen[:,2]<=5.10))
    )
)
