r"""Export unified Main Door + Locks + Knockable Flower Pots + Cellar Main Room renovation payload:
  F:\Granny\ModFixes\MiSide\build\miside-maindoor-overhaul.bin (magic MIMDR001)

Contains:
  1. 19 MiSide-harmonized UV-preserving replacement textures (Main Front Door, ALL Front Door locks/planks/bell/keypad,
     plus Cellar Main Room Safe, Workbench/Wallboard, Breaker Box, Barrels, Wooden Crates, and MetalCan).
  2. HallFurniture2_Clean: Granny's HallFurniture2 (rid=7728) with ONLY the 2 old dark candle wall shelves removed.
  3. MainDoorWallShelves: 2 clean MiSide floating wooden shelves + satin brackets at exact topY=16.88 under both candles.
  4. KnockableFlowerPot: MiSide Plant 2 (rid=8313, DecorRedFlower + DecorRedFlower Cutout) in exact Granny Ljusstake
     local space (SX=0.226, SY=0.226, SZ=0.345, rot=-90 X) so native tipping-forward physics & noise work 100%!
  5. CellarMainDecor: Cozy MiSide decorations for the room below the Main Front Door (Image 5) — strictly clear of
     Safe door swing, Floor Grate, Workbench painting frame/item spawns, Breaker Box, Stairs, and all walkways.
"""
import io
import json
import struct
import sys
from pathlib import Path
import numpy as np
from PIL import Image, ImageEnhance, ImageFilter
import UnityPy

sys.path.insert(0, str(Path(__file__).resolve().parent))
from mslib import Scene

GRANNY_LEVEL3 = r"F:\Granny\Granny_Data\level3"
GRANNY_SA3 = r"F:\Granny\Granny_Data\sharedassets3.assets"
MISIDE_LEVEL21 = r"F:\SteamLibrary\steamapps\common\MiSide\MiSideFull_Data\level21"
MISIDE_ENV_BUNDLE = r"F:\Granny\ModFixes\MiSide\build\miside-original-environment.bundle"
WESTERN_BARREL_GLB = Path(r"F:\blender file 3.6\obj\western_barrel.glb")
OUT_PATH = Path(r"F:\Granny\ModFixes\MiSide\build\miside-maindoor-overhaul.bin")
PREVIEW_PATH = Path(r"C:\Users\hauxn\.gemini\antigravity\brain\94509d17-66dd-43e6-9564-00733976299f\scratch\maindoor_cellar_tex_preview.png")


def avg_dot(v, n, t):
    a, b, c = v[t[:, 0]], v[t[:, 1]], v[t[:, 2]]
    fn = np.cross(b - a, c - a)
    fl = np.linalg.norm(fn, axis=1, keepdims=True)
    ok = fl[:, 0] > 1e-10
    fn = fn[ok] / fl[ok]
    vn = n[t[ok]].mean(axis=1)
    vn = vn / np.maximum(np.linalg.norm(vn, axis=1, keepdims=True), 1e-10)
    return float(np.mean(np.sum(fn * vn, axis=1)))


def tile_fill(src: Image.Image, target_w: int, target_h: int) -> Image.Image:
    out = Image.new("RGBA", (target_w, target_h))
    sw, sh = src.size
    for y in range(0, target_h, sh):
        for x in range(0, target_w, sw):
            out.paste(src, (x, y))
    return out


def make_brushed_metal(w: int, h: int, base_rgb, streak_amp=10, horiz=True) -> Image.Image:
    rng = np.random.default_rng(42 + w + h + base_rgb[0])
    arr = np.zeros((h, w, 4), dtype=np.float32)
    arr[:, :, 0] = base_rgb[0]
    arr[:, :, 1] = base_rgb[1]
    arr[:, :, 2] = base_rgb[2]
    arr[:, :, 3] = 255.0
    if horiz:
        lines = rng.normal(0.0, streak_amp, size=(h, 1, 1))
        grad = np.linspace(-8, 10, w).reshape(1, w, 1)
    else:
        lines = rng.normal(0.0, streak_amp, size=(1, w, 1))
        grad = np.linspace(-8, 10, h).reshape(h, 1, 1)
    fine = rng.normal(0.0, streak_amp * 0.35, size=(h, w, 1))
    arr[:, :, :3] = np.clip(arr[:, :, :3] + lines + grad + fine, 0, 255)
    im = Image.fromarray(arr.astype(np.uint8), "RGBA")
    return im.filter(ImageFilter.GaussianBlur(radius=0.6))


def tint_image(im: Image.Image, rgb_mult=(1.0, 1.0, 1.0), bright=1.0, sat=1.0) -> Image.Image:
    out = ImageEnhance.Color(im.convert("RGBA")).enhance(sat)
    out = ImageEnhance.Brightness(out).enhance(bright)
    arr = np.array(out, dtype=np.float32)
    arr[:, :, 0] = np.clip(arr[:, :, 0] * rgb_mult[0], 0, 255)
    arr[:, :, 1] = np.clip(arr[:, :, 1] * rgb_mult[1], 0, 255)
    arr[:, :, 2] = np.clip(arr[:, :, 2] * rgb_mult[2], 0, 255)
    return Image.fromarray(arr.astype(np.uint8), "RGBA")


def build_textures():
    # Load authentic MiSide textures from miside-original-environment.bundle
    ms_env = UnityPy.load(MISIDE_ENV_BUNDLE)
    ms_tex = {}
    want_ms = {"Door Wooden 1", "PlinthHall", "KitchenFurniture", "HallFloor", "BedroomFloor", "Fridge", "BathroomSink", "Stove", "LivingTableAndPlantTable"}
    for o in ms_env.objects:
        if o.type.name == "Texture2D" and o.peek_name() in want_ms:
            ms_tex[o.peek_name()] = o.read().image.convert("RGBA")

    # Load Granny originals from sharedassets3 so we preserve exact UV islands (keypad numbers, keyholes, etc.)
    sa3 = UnityPy.load(GRANNY_SA3)
    gr_tex = {}
    want_gr = {"ExitDoor", "Dpadlock", "SafeDoor2", "Klocka", "Dbom", "Tunna", "Proppskop", "CellarFurniture", "LockMotor2", "Garage4", "Vardagsrum", "OldWood3"}
    for o in sa3.objects:
        if o.type.name == "Texture2D" and o.peek_name() in want_gr and o.peek_name() not in gr_tex:
            gr_tex[o.peek_name()] = o.read().image.convert("RGBA")

    # Clean wood patches cropped from authentic MiSide textures:
    # Door Wooden 1 has the full panel door + trim wood; PlinthHall is clean warm MiSide oak/maple!
    ms_door = ms_tex["Door Wooden 1"]  # 1024x1024
    ms_plinth = ms_tex["PlinthHall"]   # 1024x512
    ms_floor = ms_tex["HallFloor"]     # 1024x1024
    ms_fridge = ms_tex["Fridge"]       # 1024x1024

    # Extract clean warm honey wood strip from PlinthHall (strictly inside clean wood band y=8..216, zero border notches!)
    clean_wood_warm = tint_image(ms_plinth.crop((8, 8, 1016, 216)), (1.03, 0.99, 0.94), bright=1.08, sat=1.04)
    clean_wood_light = tint_image(ms_plinth.crop((8, 8, 1016, 216)), (1.06, 1.04, 1.00), bright=1.18, sat=0.92)
    clean_wood_oak = tint_image(ms_floor.crop((0, 0, 512, 512)), (1.04, 0.98, 0.92), bright=1.12, sat=1.05)

    # Exact warm pine wood texture with knots from the Small TV Stand (Image 6, Vardagsrum crop (1, 1175)..(510, 1514))
    # Applied to ALL Attic planks (OldWood2 / OldWood3 / Planka_Hole) AND Main Front Door blocking planks (Planka / Planka2)!
    if "Vardagsrum" in gr_tex:
        tv_stand_wood = gr_tex["Vardagsrum"].crop((1, 1175, 510, 1514)).resize((512, 512), Image.Resampling.LANCZOS)
    else:
        tv_stand_wood = clean_wood_warm.resize((512, 512), Image.Resampling.LANCZOS)

    # Extract clean MiSide panel door face from Door Wooden 1 (left half of Door Wooden 1 is the clean framed panel door)
    # Also check alpha/content bounds of Door Wooden 1 panel
    ms_door_panel = tint_image(ms_door.crop((0, 0, 512, 1024)), (1.04, 1.00, 0.96), bright=1.08, sat=1.05)

    out = {}

    # 1. ExitDoor (1024x1024, exact 1:1 UV island alignment — ZERO offset or double-panel artifacts!):
    #    In Granny's 2048x2048 ExitDoor texture (half-res 1024x1024):
    #      - Top-left (0..600, 0..425): clean brushed satin silver metal frame / door hardware
    #      - Top-right (575..894, 0..200): crisp preserved keyhole on clean brushed satin silver
    #      - Bottom-left (0..450, 400..976): EXACT 6-panel wooden front door! Keep 100% original panel
    #        alignment & molding geometry, and remap cleanly onto MiSide's warm honey wood tone!
    ed = Image.new("RGBA", (1024, 1024), (222, 218, 230, 255))
    ed.paste(make_brushed_metal(600, 428, (226, 224, 234), streak_amp=5), (0, 0))
    if "ExitDoor" in gr_tex:
        orig_ed = gr_tex["ExitDoor"].resize((1024, 1024), Image.Resampling.LANCZOS)
        # Preserve crisp keyhole silhouette on top-right (575..894, 0..200)
        kh_orig = orig_ed.crop((575, 0, 894, 200))
        kh_arr = np.array(kh_orig, dtype=np.float32)
        kh_lum = kh_arr[:, :, :3].mean(axis=2)
        kh_bg = np.array(make_brushed_metal(319, 200, (224, 222, 234), streak_amp=4), dtype=np.float32)
        dark_mask = np.clip((92.0 - kh_lum) / 68.0, 0.0, 1.0)[:, :, None]
        kh_res = kh_bg * (1.0 - dark_mask * 0.85) + np.array([36, 30, 44, 255]) * (dark_mask * 0.85)
        kh_res[:, :, 3] = 255
        ed.paste(Image.fromarray(kh_res.astype(np.uint8), "RGBA"), (575, 0))

        # Exact wooden door panel island (0..450, 400..976): preserve 100% pixel-exact 6-panel molding
        # while upgrading dirty dark reddish Granny wood -> bright, clean MiSide warm honey wood!
        orig_panel = orig_ed.crop((0, 400, 450, 976))
        op_arr = np.array(orig_panel, dtype=np.float32)
        # Clean tonal shading normalized to [0.58..1.18] so dark mud/grime stains vanish but crisp bevel grooves remain!
        op_lum = (0.299 * op_arr[:, :, 0] + 0.587 * op_arr[:, :, 1] + 0.114 * op_arr[:, :, 2])
        p_med = max(1.0, float(np.percentile(op_lum[op_lum > 10], 65)))
        rel = np.clip(op_lum / p_med, 0.28, 1.30)
        shade = (0.52 + 0.56 * np.power(rel, 0.72))[:, :, None]
        # Subtle warm MiSide honey-wood grain from clean_wood_warm (seamless, no mismatched panel lines!)
        grain = np.array(clean_wood_warm.resize((450, 576), Image.Resampling.LANCZOS), dtype=np.float32)[:, :, :3]
        grain_norm = grain / np.maximum(1.0, grain.mean(axis=(0, 1), keepdims=True))
        base_honey = np.array([216.0, 152.0, 108.0], dtype=np.float32).reshape(1, 1, 3)
        wood_rgb = np.clip(base_honey * (0.68 + 0.32 * grain_norm) * shade, 0, 255)
        # Keep non-door black padding outside exact wood mask clean
        wood_rgba = np.dstack([wood_rgb, np.full((576, 450, 1), 255.0, dtype=np.float32)]).astype(np.uint8)
        ed.paste(Image.fromarray(wood_rgba, "RGBA"), (0, 400))
    else:
        ed.paste(clean_wood_warm.resize((450, 576), Image.Resampling.LANCZOS), (0, 400))
    out["ExitDoor"] = ed

    # 2. Planka / Planka2 (1024x1024): Top (0..780, 0..460) exact Small TV Stand warm pine wood (Image 6) + Bottom (0..520, 460..780) clean brushed steel
    pl = Image.new("RGBA", (1024, 1024), (225, 222, 230, 255))
    pl.paste(tv_stand_wood.resize((780, 460), Image.Resampling.LANCZOS), (0, 0))
    pl.paste(make_brushed_metal(540, 340, (220, 222, 232), streak_amp=5), (0, 460))
    out["Planka2"] = pl
    out["Planka"] = pl

    # 2b. Attic wooden planks (PlankaVind, PlankaVind2, PlankaVind3, PlankaOverHole, PlankaHand, Planka_Hole, PlankaFast, PlankaOH1..3):
    #     Use exact Small TV Stand warm pine wood texture (Image 6)!
    out["OldWood2"] = tv_stand_wood
    out["OldWood3"] = tv_stand_wood
    out["TexturesCom_PlywoodPainted0055_1_seamless_S"] = tv_stand_wood
    out["TexturesCom_PlywoodPainted0055_1_seamless_S2"] = tv_stand_wood

    # 3. Bom (512x1024): Clean smooth satin brushed steel bar + clean champagne-silver bracket (no wood streaks!)
    bom = Image.new("RGBA", (512, 1024), (220, 224, 234, 255))
    bom.paste(make_brushed_metal(512, 410, (224, 228, 238), streak_amp=4), (0, 0))
    bom.paste(make_brushed_metal(260, 220, (210, 214, 226), streak_amp=4), (0, 410))
    out["Bom"] = bom

    # 4. HangLock (512x1024): Polished chrome shackle (top) + clean smooth metallic champagne-gold/brass padlock body (NO pink wood streaks!)
    hl = Image.new("RGBA", (512, 1024), (224, 228, 236, 255))
    hl.paste(make_brushed_metal(512, 395, (232, 235, 244), streak_amp=3), (0, 0))
    hl.paste(make_brushed_metal(512, 629, (232, 194, 118), streak_amp=3, horiz=False), (0, 395))
    out["HangLock"] = hl

    # 5. Dbom (512x1024): Clean smooth brushed satin steel latch bar (top bar of DigitalPadlock)
    dbom = Image.new("RGBA", (512, 1024), (222, 226, 236, 255))
    dbom.paste(make_brushed_metal(512, 512, (224, 228, 238), streak_amp=4), (0, 0))
    dbom.paste(make_brushed_metal(512, 512, (206, 210, 222), streak_amp=4), (0, 512))
    out["Dbom"] = dbom

    # 5b. DoorLock (512x1024) & TexturesCom_BronzeCopper0097_1_S (512x256): Clean satin steel mounting plates behind HangLock & L1!
    dl = make_brushed_metal(512, 1024, (214, 218, 230), streak_amp=4)
    out["DoorLock"] = dl
    out["TexturesCom_BronzeCopper0097_1_S"] = make_brushed_metal(512, 256, (210, 214, 226), streak_amp=4)

    # 6. Dpadlock (512x1024): Clean chrome shackle + sleek matte dark-plum casing + PRESERVED crisp keypad buttons (bottom-left)!
    dp = Image.new("RGBA", (512, 1024), (56, 48, 68, 255))
    dp.paste(make_brushed_metal(512, 395, (234, 236, 244), streak_amp=5), (0, 0))
    dp.paste(make_brushed_metal(512, 385, (64, 54, 78), streak_amp=4), (0, 395))
    if "Dpadlock" in gr_tex:
        orig_dp = gr_tex["Dpadlock"].resize((512, 1024), Image.Resampling.LANCZOS)
        # Preserve exact keypad numbers in bottom-left (0..135, 760..1024) brightened slightly
        kp = ImageEnhance.Contrast(ImageEnhance.Brightness(orig_dp.crop((0, 760, 135, 1024))).enhance(1.18)).enhance(1.15)
        dp.paste(kp, (0, 760))
    out["Dpadlock"] = dp

    # 7. Klocka (512x1024): Bright polished champagne-gold bell!
    kl = Image.new("RGBA", (512, 1024), (235, 198, 122, 255))
    kl.paste(make_brushed_metal(512, 512, (242, 204, 126), streak_amp=7), (0, 0))
    kl.paste(make_brushed_metal(512, 512, (88, 78, 96), streak_amp=4), (0, 512))
    out["Klocka"] = kl

    # 8. BatteryHolder3 / BatteryHolder2 (512x1024): Clean satin titanium + warm brass contact plate
    bh = Image.new("RGBA", (512, 1024), (222, 224, 232, 255))
    bh.paste(make_brushed_metal(512, 300, (218, 220, 230), streak_amp=6), (0, 0))
    bh.paste(make_brushed_metal(512, 350, (236, 206, 152), streak_amp=6), (0, 300))
    out["BatteryHolder3"] = bh
    out["BatteryHolder2"] = bh

    # 9. BatterySpak (512x1024)
    bs = Image.new("RGBA", (512, 1024), (226, 228, 236, 255))
    bs.paste(make_brushed_metal(512, 400, (232, 234, 242), streak_amp=5), (0, 0))
    bs.paste(make_brushed_metal(420, 260, (172, 176, 190), streak_amp=6), (0, 400))
    out["BatterySpak"] = bs

    # 10. MetalScratches0026_M (1024x256): Clean satin brushed silver bars (BatteryBom1, BatteryBom2)
    ms_bar = make_brushed_metal(1024, 256, (224, 226, 236), streak_amp=6)
    out["MetalScratches0026_M"] = ms_bar
    out["MetalScratches0026_M2"] = ms_bar

    # 11. LockMotor2 (512x1024): Clean satin white enamel + brushed silver + soft rose accent (no rust!)
    lm = Image.new("RGBA", (512, 1024), (242, 238, 248, 255))
    lm.paste(make_brushed_metal(512, 340, (246, 242, 252), streak_amp=4), (0, 0))
    lm.paste(make_brushed_metal(260, 260, (216, 218, 228), streak_amp=6), (0, 340))
    lm.paste(make_brushed_metal(252, 260, (234, 184, 198), streak_amp=5), (260, 340))
    lm.paste(make_brushed_metal(260, 200, (194, 196, 210), streak_amp=6), (0, 600))
    out["LockMotor2"] = lm

    # 12. TexturesCom_MetalBare0154_2_S (512x256): Clean bright satin steel bolt (LockActive / LockDeActive)
    mb = make_brushed_metal(512, 256, (226, 228, 238), streak_amp=6)
    out["TexturesCom_MetalBare0154_2_S"] = mb
    out["TexturesCom_MetalBare0154_2_S2"] = mb

    # 13. Iron3 (512x512): Clean bright brushed satin silver alarm box (Larmdosa)
    out["Iron3"] = make_brushed_metal(512, 512, (232, 234, 244), streak_amp=5)

    # ---- IMAGE 5 (Room Below Main Front Door) Clean MiSide Textures ----
    # 14. SafeDoor2 / SafeDoor (512x1024): Clean MiSide satin pearl-ivory/lavender safe + slate trim + preserved keyhole!
    sd = Image.new("RGBA", (512, 1024), (236, 228, 244, 255))
    sd.paste(make_brushed_metal(512, 560, (238, 230, 246), streak_amp=5), (0, 0))
    sd.paste(make_brushed_metal(512, 280, (176, 168, 192), streak_amp=6), (0, 560))
    sd.paste(make_brushed_metal(512, 184, (220, 216, 230), streak_amp=5), (0, 840))
    if "SafeDoor2" in gr_tex:
        orig_sd = gr_tex["SafeDoor2"].resize((512, 1024), Image.Resampling.LANCZOS)
        # Preserve small keyhole & dial detail at bottom (100..260, 855..1024)
        kh = orig_sd.crop((100, 855, 260, 1024))
        ka = np.array(kh, dtype=np.float32)
        klum = ka[:, :, :3].mean(axis=2)
        bg = np.array(make_brushed_metal(160, 169, (224, 218, 234), streak_amp=4), dtype=np.float32)
        dm = np.clip((90.0 - klum) / 65.0, 0.0, 1.0)[:, :, None]
        res = bg * (1.0 - dm * 0.85) + np.array([38, 30, 48, 255]) * (dm * 0.85)
        res[:, :, 3] = 255
        sd.paste(Image.fromarray(res.astype(np.uint8), "RGBA"), (100, 855))
    out["SafeDoor2"] = sd
    out["SafeDoor"] = sd

    # 15. CellarFurniture (512x1024): Top (0..512, 0..512) matching pearl-ivory Safe body, Bottom (0..512, 512..1024) authentic MiSide warm honey wood Workbench & Wallboard!
    cf = Image.new("RGBA", (512, 1024), (238, 230, 246, 255))
    cf.paste(make_brushed_metal(512, 512, (238, 230, 246), streak_amp=5), (0, 0))
    cf.paste(clean_wood_warm.resize((512, 512), Image.Resampling.LANCZOS), (0, 512))
    out["CellarFurniture"] = cf

    # 16. Proppskop (512x1024) & RustLeak0031_2_S (512x512, PSdoor EJ STATIC front door!): Clean MiSide white/silver electrical breaker box!
    pr = Image.new("RGBA", (512, 1024), (236, 234, 244, 255))
    pr.paste(make_brushed_metal(512, 420, (222, 224, 234), streak_amp=5), (0, 0))
    pr.paste(make_brushed_metal(260, 320, (242, 238, 248), streak_amp=4), (0, 420))
    pr.paste(make_brushed_metal(252, 320, (68, 60, 82), streak_amp=4), (260, 420))
    out["Proppskop"] = pr
    ps_door = make_brushed_metal(512, 512, (238, 236, 246), streak_amp=4)
    from PIL import ImageDraw as _ID
    _d = _ID.Draw(ps_door)
    _d.rectangle((14, 14, 497, 497), outline=(188, 184, 202, 255), width=6)
    _d.rectangle((32, 32, 479, 479), outline=(212, 208, 224, 255), width=3)
    out["RustLeak0031_2_S"] = ps_door

    # 17. old wood2 (512x256): Authentic MiSide warm honey wood for WoodenBox / WoodenBox (1) / WoodenBox (2)
    out["old wood2"] = clean_wood_warm.resize((512, 256), Image.Resampling.LANCZOS)

    # 18. Tunna (512x512): Clean MiSide warm oak barrel planks + polished satin silver hoops
    tn = clean_wood_oak.resize((512, 512), Image.Resampling.LANCZOS)
    if "Tunna" in gr_tex:
        # Preserve hoop band layout (dark metallic strips -> bright satin silver!)
        orig_tn = gr_tex["Tunna"].resize((512, 512), Image.Resampling.LANCZOS)
        oa = np.array(orig_tn, dtype=np.float32)
        sat_orig = oa[:, :, :3].max(axis=2) - oa[:, :, :3].min(axis=2)
        lum_orig = oa[:, :, :3].mean(axis=2)
        hoop = ((sat_orig < 18.0) & (lum_orig < 82.0)).astype(np.float32)[:, :, None]
        w_arr = np.array(tn, dtype=np.float32)
        m_arr = np.array(make_brushed_metal(512, 512, (212, 214, 226), streak_amp=5), dtype=np.float32)
        comb = w_arr * (1.0 - hoop) + m_arr * hoop
        comb[:, :, 3] = 255
        tn = Image.fromarray(comb.astype(np.uint8), "RGBA")
    out["Tunna"] = tn

    # 19. Junk_Truck_Rust_Texture_by_FoxStox (512x256): Clean pastel-coral satin paint for MetalCan on workbench
    out["Junk_Truck_Rust_Texture_by_FoxStox"] = make_brushed_metal(512, 256, (236, 168, 192), streak_amp=6)

    # 19b. SpakBoxLock lid (Image 2, RustPaint0221_30_S / S2): Match SafeDoor2 pearl-ivory/lavender satin enamel cleanly (4 screws stay intact!)
    spak_lid = make_brushed_metal(512, 512, (238, 230, 246), streak_amp=5)
    from PIL import ImageDraw as _ID2
    _d2 = _ID2.Draw(spak_lid)
    _d2.rectangle((10, 10, 501, 501), outline=(176, 168, 192, 255), width=8)
    _d2.rectangle((24, 24, 487, 487), outline=(218, 212, 230, 255), width=3)
    out["RustPaint0221_30_S"] = spak_lid
    out["RustPaint0221_30_S2"] = spak_lid

    # 19c. Burk (Image 9 Screwdriver Cup on high shelf, MetalPainted0064_2_S): Clean pastel lavender-pink satin ceramic cup!
    burk_tex = make_brushed_metal(512, 512, (242, 206, 232), streak_amp=4)
    _d3 = _ID2.Draw(burk_tex)
    _d3.rectangle((0, 0, 511, 58), fill=(250, 244, 252, 255))
    _d3.rectangle((0, 58, 511, 70), fill=(214, 158, 208, 255))
    out["MetalPainted0064_2_S"] = burk_tex

    # 19d. GrannyOldPlankWood (Images 7 & 8): Granny's ORIGINAL dark weathered wooden plank texture (OldWood3)
    #      for boarding up the 2 sealed concrete doorways in the Garage!
    if "OldWood3" in gr_tex:
        out["GrannyOldPlankWood"] = gr_tex["OldWood3"].resize((512, 512), Image.Resampling.LANCZOS)
    else:
        out["GrannyOldPlankWood"] = tint_image(clean_wood_warm.resize((512, 512), Image.Resampling.LANCZOS), (0.65, 0.52, 0.42), bright=0.65, sat=0.7)

    # 20. GarageConcreteWall (512x512): Exact concrete wall crop directly from Granny's Garage4 beside BastuDoor
    #     Used on MiSide DrawWorld shader for sealed Sauna doorway & Spider Cellar vent so they light dynamically (ZERO pitch black!)
    if "Garage4" in gr_tex:
        g4 = gr_tex["Garage4"]
        gw, gh = g4.size
        gx0, gx1 = int(0.875 * gw), int(0.968 * gw)
        gy0, gy1 = int((1.0 - 0.340) * gh), int((1.0 - 0.115) * gh)
        gcrop = g4.crop((gx0, gy0, gx1, gy1)).resize((512, 512), Image.Resampling.LANCZOS)
        # Match surrounding concrete basement luminance cleanly under MiSide DrawWorld lighting
        gcrop = tint_image(gcrop, (0.94, 0.92, 0.96), bright=0.84, sat=0.95)
        out["GarageConcreteWall"] = gcrop
    else:
        out["GarageConcreteWall"] = make_brushed_metal(512, 512, (132, 126, 136), streak_amp=14)

    # Save visual preview sheet of all refreshed textures
    PREVIEW_PATH.parent.mkdir(parents=True, exist_ok=True)
    keys = sorted(out.keys())
    cols, cw, ch = 5, 220, 220
    rows = (len(keys) + cols - 1) // cols
    sheet = Image.new("RGB", (cols * cw, rows * ch), (25, 20, 32))
    from PIL import ImageDraw
    dr = ImageDraw.Draw(sheet)
    for i, k in enumerate(keys):
        r, c = divmod(i, cols)
        t = out[k].copy()
        t.thumbnail((cw - 8, ch - 24))
        sheet.paste(t, (c * cw + 4, r * ch + 20))
        dr.text((c * cw + 4, r * ch + 3), k, fill=(255, 255, 0))
    sheet.save(PREVIEW_PATH)
    print(f"Saved texture preview ({len(out)} textures) -> {PREVIEW_PATH}")
    return out


def build_hall_furniture_clean():
    sg = Scene(GRANNY_LEVEL3)
    m = sg.mesh(7728)
    assert m["name"] == "HallFurniture2", f"Expected HallFurniture2, got {m['name']}"
    v, n, uv = m["verts"], m["nrm"], m["uv"]

    cleaned_subs = []
    dropped = 0
    for tris in m["subs"]:
        tv = v[tris]
        # Drop ONLY the 2 old dark candle wall shelves under LjusstakeHall & LjusstakeHall2!
        in_left = (
            (tv[:, :, 0] >= -4.85) & (tv[:, :, 0] <= -3.90) &
            (tv[:, :, 1] >= 16.50) & (tv[:, :, 1] <= 16.95) &
            (tv[:, :, 2] >= 13.20) & (tv[:, :, 2] <= 14.02)
        ).all(axis=1)
        in_right = (
            (tv[:, :, 0] >= 2.86) & (tv[:, :, 0] <= 3.82) &
            (tv[:, :, 1] >= 16.50) & (tv[:, :, 1] <= 16.95) &
            (tv[:, :, 2] >= 13.20) & (tv[:, :, 2] <= 14.02)
        ).all(axis=1)
        drop = in_left | in_right
        dropped += int(drop.sum())
        cleaned_subs.append(tris[~drop])

    used = np.unique(np.concatenate([s.flatten() for s in cleaned_subs if len(s) > 0]))
    remap = np.full(len(v), -1, dtype=np.int32)
    remap[used] = np.arange(len(used), dtype=np.int32)
    cv = v[used].astype("<f4")
    cn = n[used].astype("<f4")
    cuv = uv[used].astype("<f4")
    csubs = [remap[s].flatten().astype("<i4") for s in cleaned_subs]
    print(f"HallFurniture2_Clean: dropped={dropped} old candle-shelf tris, kept verts={len(cv)}")
    return cv, cn, cuv, csubs


def make_box_mesh(x0, x1, y0, y1, z0, z1, u0=0.0, u1=1.0, v0=0.0, v1=1.0):
    # Clean outward-facing UV-mapped box (24 verts, 12 tris) with customizable spotless UV sub-rect!
    quv = [(u0, v0), (u0, v1), (u1, v1), (u1, v0)]
    faces = [
        # +Y top
        ([(x0,y1,z0),(x0,y1,z1),(x1,y1,z1),(x1,y1,z0)], (0,1,0), quv),
        # -Y bottom
        ([(x0,y0,z1),(x0,y0,z0),(x1,y0,z0),(x1,y0,z1)], (0,-1,0), quv),
        # -Z front (facing into foyer!)
        ([(x0,y0,z0),(x0,y1,z0),(x1,y1,z0),(x1,y0,z0)], (0,0,-1), quv),
        # +Z back
        ([(x1,y0,z1),(x1,y1,z1),(x0,y1,z1),(x0,y0,z1)], (0,0,1), quv),
        # -X left
        ([(x0,y0,z1),(x0,y1,z1),(x0,y1,z0),(x0,y0,z0)], (-1,0,0), quv),
        # +X right
        ([(x1,y0,z0),(x1,y1,z0),(x1,y1,z1),(x1,y0,z1)], (1,0,0), quv),
    ]
    vs, ns, uvs, ts = [], [], [], []
    for quad, nrm, q_uv in faces:
        base = len(vs)
        for p, u in zip(quad, q_uv):
            vs.append(p); ns.append(nrm); uvs.append(u)
        ts.extend([[base, base+1, base+2], [base, base+2, base+3]])
    return np.array(vs, dtype=np.float32), np.array(ns, dtype=np.float32), np.array(uvs, dtype=np.float32), np.array(ts, dtype=np.int32)


def build_main_door_wall_shelves():
    """2 sleek MiSide floating wooden shelves + spotless brushed satin brackets at exact topY=16.88.
    Uses ONLY the 100% spotless wood band of PlinthHall (V=0.66..0.95, minRGB=107, ZERO black bars!)
    and spotless custom brushed silver material ('MiSide_SpotlessSilver') for the brackets!"""
    vs, ns, uvs = [], [], []
    wood_tris, metal_tris = [], []

    def add_box(x0, x1, y0, y1, z0, z1, is_metal=False):
        if is_metal:
            bv, bn, bu, bt = make_box_mesh(x0, x1, y0, y1, z0, z1, 0.05, 0.95, 0.05, 0.95)
        else:
            bv, bn, bu, bt = make_box_mesh(x0, x1, y0, y1, z0, z1, 0.05, 0.95, 0.66, 0.95)
        off = sum(len(a) for a in vs)
        vs.append(bv); ns.append(bn); uvs.append(bu)
        if is_metal:
            metal_tris.append(bt + off)
        else:
            wood_tris.append(bt + off)

    for cx in (-4.35, 3.28):
        # Main clean MiSide floating wood plank (top flush at Y=16.88, backed flush to wall Z=13.95)
        add_box(cx - 0.50, cx + 0.50, 16.78, 16.88, 13.24, 13.95, is_metal=False)
        # Subtle decorative lip trim underneath
        add_box(cx - 0.44, cx + 0.44, 16.73, 16.78, 13.34, 13.95, is_metal=False)
        # 2 sleek spotless satin metallic L-brackets underneath
        for bx in (cx - 0.34, cx + 0.34):
            add_box(bx - 0.035, bx + 0.035, 16.44, 16.78, 13.86, 13.95, is_metal=True)
            add_box(bx - 0.035, bx + 0.035, 16.70, 16.77, 13.42, 13.88, is_metal=True)

    # 3rd shelf (Image 9): High Screwdriver-cup shelf replacing old dark HyllaHall
    # Exact HyllaHall bounds: X=[5.619..6.078], Y=[22.828..22.976], Z=[9.679..12.012] (backed flush to East wall X=6.08!)
    add_box(5.60, 6.08, 22.86, 22.976, 9.67, 12.02, is_metal=False)
    add_box(5.68, 6.08, 22.81, 22.86, 9.75, 11.94, is_metal=False)
    for bz in (10.12, 11.57):
        add_box(5.99, 6.08, 22.46, 22.86, bz - 0.04, bz + 0.04, is_metal=True)
        add_box(5.68, 6.02, 22.78, 22.85, bz - 0.04, bz + 0.04, is_metal=True)

    V = np.vstack(vs).astype("<f4")
    N = np.vstack(ns).astype("<f4")
    U = np.vstack(uvs).astype("<f4")
    sub0 = np.vstack(wood_tris).flatten().astype("<i4")
    sub1 = np.vstack(metal_tris).flatten().astype("<i4")
    print(f"MainDoorWallShelves: verts={len(V)}, woodTris={len(sub0)//3}, metalTris={len(sub1)//3}")
    return V, N, U, [sub0, sub1], ["PlinthHall", "MiSide_SpotlessSilver"]


def build_knockable_flower_pot():
    """MiSide Plant 2 (rid=8313, DecorRedFlower + DecorRedFlower Cutout) in exact Granny Ljusstake local space!"""
    s21 = Scene(MISIDE_LEVEL21)
    m = s21.mesh(8313)
    assert m["name"] == "Plant 2", f"Expected Plant 2, got {m['name']}"
    v, n, uv, subs = m["verts"], m["nrm"], m["uv"], [s.copy() for s in m["subs"]]

    used = np.unique(np.concatenate([s.flatten() for s in subs]))
    remap = np.full(len(v), -1, dtype=np.int32)
    remap[used] = np.arange(len(used), dtype=np.int32)
    v, n, uv = v[used], n[used], uv[used]
    subs = [remap[s] for s in subs]

    lo, hi = v.min(0), v.max(0)
    # Center around the pot base (bottom 20% of height) so the pot sits squarely centered on the shelf!
    base_mask = v[:, 1] <= lo[1] + (hi[1] - lo[1]) * 0.20
    cx = float(0.5 * (v[base_mask, 0].min() + v[base_mask, 0].max()))
    cz = float(0.5 * (v[base_mask, 2].min() + v[base_mask, 2].max()))
    cy0 = float(lo[1])

    # Target world height ~0.95m (original candle is 0.98m tall!)
    h_native = float(hi[1] - lo[1])
    wscale = 0.95 / max(1e-5, h_native)

    # Granny LjusstakeHall & LjusstakeHall2 transform:
    #   rot = -90 deg around X, scale = (0.226, 0.226, 0.345)
    #   world (+X, +Y_up, +Z) = (lx*SX, lz*SZ, -ly*SY)
    #   => lx = wx / SX, ly = -wz / SY, lz = wy / SZ
    SX, SY, SZ = 0.226, 0.226, 0.345
    lx = (v[:, 0] - cx) * wscale / SX
    ly = -(v[:, 2] - cz) * wscale / SY
    lz = (v[:, 1] - cy0) * wscale / SZ
    lv = np.stack([lx, ly, lz], axis=1)

    lnx = n[:, 0] * SX
    lny = -n[:, 2] * SY
    lnz = n[:, 1] * SZ
    ln = np.stack([lnx, lny, lnz], axis=1)
    ln = ln / np.maximum(np.linalg.norm(ln, axis=1, keepdims=True), 1e-8)

    # Ensure outward winding matches normals per submesh
    for i in range(len(subs)):
        d = avg_dot(lv, ln, subs[i])
        if d < 0:
            subs[i] = subs[i][:, [0, 2, 1]]
            d = avg_dot(lv, ln, subs[i])
        print(f"  FlowerPot sub#{i} ({m['mats'][i]}): tris={len(subs[i])}, dot={d:.3f}")

    wx = (lv[:, 0].max() - lv[:, 0].min()) * SX
    wy = (lv[:, 2].max() - lv[:, 2].min()) * SZ
    wz = (lv[:, 1].max() - lv[:, 1].min()) * SY
    print(f"KnockableFlowerPot: verts={len(lv)}, worldSize=({wx:.2f}, {wy:.2f}, {wz:.2f}), mats={m['mats']}")
    return lv.astype("<f4"), ln.astype("<f4"), uv.astype("<f4"), [s.flatten().astype("<i4") for s in subs], m["mats"]


def build_cellar_main_decor():
    """Cozy MiSide decorations for Image 5 (Room Below Main Front Door, Y=7.47..13.25).
    Strictly preserves 100% of Safe swing, Floor Grate, Workbench painting/spawns, Breaker Box, Stairs, and walkways!"""
    s21 = Scene(MISIDE_LEVEL21)
    by_mat = {}
    col_centers, col_sizes = [], []

    def place_prop(rid, target_xyz, yaw_deg=0.0, scale=2.20, align_bottom=True, add_collider=False, pad_col=0.0):
        m = s21.mesh(rid)
        assert m is not None and m["subs"], f"Missing MiSide rid={rid}"
        v, n, uv = m["verts"], m["nrm"], m["uv"]
        used = np.unique(np.concatenate([s.flatten() for s in m["subs"]]))
        lo, hi = v[used].min(0), v[used].max(0)
        c = 0.5 * (lo + hi)
        if align_bottom:
            c[1] = lo[1]
        rad = np.deg2rad(yaw_deg)
        co, si = np.cos(rad), np.sin(rad)
        R = np.array([[co, 0, si], [0, 1, 0], [-si, 0, co]], dtype=np.float64)

        wpts_all = []
        for mat_name, tris in zip(m["mats"], m["subs"]):
            u_idx = np.unique(tris.flatten())
            rmap = np.full(len(v), -1, dtype=np.int32)
            rmap[u_idx] = np.arange(len(u_idx), dtype=np.int32)
            pv = ((v[u_idx] - c) * scale) @ R.T + np.array(target_xyz, dtype=np.float64)
            pn = n[u_idx] @ R.T
            pn = pn / np.maximum(np.linalg.norm(pn, axis=1, keepdims=True), 1e-8)
            pu = uv[u_idx]
            pt = rmap[tris]
            wpts_all.append(pv)
            if mat_name not in by_mat:
                by_mat[mat_name] = ([], [], [], [])
            lv_l, ln_l, lu_l, lt_l = by_mat[mat_name]
            off = sum(len(a) for a in lv_l)
            lv_l.append(pv.astype("<f4"))
            ln_l.append(pn.astype("<f4"))
            lu_l.append(pu.astype("<f4"))
            lt_l.append((pt + off).astype("<i4"))
        all_p = np.vstack(wpts_all)
        mn, mx = all_p.min(0), all_p.max(0)
        if add_collider:
            cc = 0.5 * (mn + mx)
            cs = (mx - mn) + pad_col
            col_centers.append(cc.astype("<f4"))
            col_sizes.append(cs.astype("<f4"))
        print(f"  CellarProp rid={rid} ({m['name']}) -> box=({mn[0]:.2f}..{mx[0]:.2f}, {mn[1]:.2f}..{mx[1]:.2f}, {mn[2]:.2f}..{mx[2]:.2f})")

    FLOOR_Y = 7.472
    BENCH_Y = 9.495

    # Clean, grounded, ZERO-obstruction MiSide decor for Room Below Main Front Door:
    # - North hallway (X=4.61..8.34, Z=4.5..7.5) left 100% WIDE OPEN!
    # - South-East crawl-hole & WoodenBox (1)/(2) zone (X>4.0, Z<-3.5) left 100% WIDE OPEN!
    # - Center WoodenBox stack (X=1.7..3.9, Z=-5.5..-2.0) & Floor Grate (X=1.0..4.5, Z=-1.5..1.5) left 100% CLEAR!

    # 1. Flat rug neatly centered in front of the Workbench (strictly clear of Floor Grate, Barrels & Stairs)
    place_prop(8306, (-0.35, FLOOR_Y + 0.008, 2.95), yaw_deg=0.0, scale=2.70, align_bottom=True, add_collider=False)

    # 2. Workbench tasteful small props — 100% flush on bench top Y=9.495
    #    (strictly clear of Tavelram X=-1.22..-0.09, MetalCan X=-3.0..-2.4, and item spawns X=2.2..3.15!)
    place_prop(8314, (0.95, BENCH_Y, 5.75), yaw_deg=15.0, scale=1.60, align_bottom=True, add_collider=False)    # Cactus
    place_prop(8245, (1.58, BENCH_Y, 5.82), yaw_deg=180.0, scale=1.60, align_bottom=True, add_collider=False)   # DigitalClock
    place_prop(8329, (-3.75, BENCH_Y, 5.62), yaw_deg=25.0, scale=1.50, align_bottom=True, add_collider=False)   # TableFlower
    place_prop(8318, (-1.80, BENCH_Y, 5.85), yaw_deg=0.0, scale=1.20, align_bottom=True, add_collider=False)    # Tidy books row

    # 3. East Wall wall-mounted decor (flush on solid wall X=8.30, zero floor footprint!)
    place_prop(7477, (8.24, 11.45, 0.81), yaw_deg=-90.0, scale=2.25, align_bottom=False, add_collider=False)    # HallWallClocks above Safe
    place_prop(7478, (8.26, 10.65, 3.20), yaw_deg=0.0, scale=2.40, align_bottom=False, add_collider=False)      # Framed picture left of Safe

    # 4. Solid South Wall (Z=-8.27): strictly clear of Breaker Box (X=-1.07..0.04), Planka_Hole (X=-5.28),
    #    and SE crawl-hole / WoodenBox (1)/(2) (X>4.0) — ALL props 100% flush on floor Y=7.472 or wall!
    #    (Removed upside-down hanging lamp BedroomFloorLamp 1; South wall painting is now the interactive Sandrone
    #     framed painting spawned by MiSideAchievements for the 'WHAT ARE YOU LOOKING AT!?' achievement!)
    place_prop(8313, (-2.55, FLOOR_Y, -7.65), yaw_deg=15.0, scale=2.20, align_bottom=True, add_collider=True)   # Potted Plant 2 flush on floor left of Breaker Box

    # Merge into one multi-submesh buffer
    mat_names = sorted(by_mat.keys())
    all_v, all_n, all_u, subs = [], [], [], []
    v_off = 0
    for mn in mat_names:
        lv_l, ln_l, lu_l, lt_l = by_mat[mn]
        mv = np.vstack(lv_l)
        m_n = np.vstack(ln_l)
        mu = np.vstack(lu_l)
        mt = np.vstack(lt_l) + v_off
        all_v.append(mv); all_n.append(m_n); all_u.append(mu)
        subs.append(mt.flatten().astype("<i4"))
        v_off += len(mv)

    V = np.vstack(all_v).astype("<f4")
    N = np.vstack(all_n).astype("<f4")
    U = np.vstack(all_u).astype("<f4")
    print(f"CellarMainDecor: verts={len(V)}, mats={len(mat_names)}, cols={len(col_centers)}")
    return V, N, U, subs, mat_names, col_centers, col_sizes


def load_western_barrel_glb():
    """Parse F:\\blender file 3.6\\obj\\western_barrel.glb (glTF 2.0 binary) -> Unity-space barrel mesh
    (centered in XZ, base flush at Y=0, height=2.31m matching Granny Tunna!) + color-harmonized warm oak texture."""
    data = WESTERN_BARREL_GLB.read_bytes()
    magic, ver, _ = struct.unpack_from("<4sII", data, 0)
    assert magic == b"glTF", f"Not a valid GLB: {WESTERN_BARREL_GLB}"
    c0_len, _ = struct.unpack_from("<I4s", data, 12)
    gltf = json.loads(data[20:20 + c0_len].decode("utf-8"))
    c1_off = 20 + c0_len
    c1_len, _ = struct.unpack_from("<I4s", data, c1_off)
    bin_buf = data[c1_off + 8:c1_off + 8 + c1_len]

    comp_dtype = {5120: np.int8, 5121: np.uint8, 5122: np.int16, 5123: np.uint16, 5125: np.uint32, 5126: np.float32}
    type_cnt = {"SCALAR": 1, "VEC2": 2, "VEC3": 3, "VEC4": 4, "MAT4": 16}

    def read_accessor(acc_idx):
        acc = gltf["accessors"][acc_idx]
        bv = gltf["bufferViews"][acc["bufferView"]]
        dt = comp_dtype[acc["componentType"]]
        nc = type_cnt[acc["type"]]
        off = bv.get("byteOffset", 0) + acc.get("byteOffset", 0)
        stride = bv.get("byteStride", 0)
        cnt = acc["count"]
        elem_sz = np.dtype(dt).itemsize * nc
        if stride and stride != elem_sz:
            out = np.empty((cnt, nc), dtype=dt)
            for i in range(cnt):
                out[i] = np.frombuffer(bin_buf, dtype=dt, count=nc, offset=off + i * stride)
            return out if nc > 1 else out.reshape(-1)
        arr = np.frombuffer(bin_buf, dtype=dt, count=cnt * nc, offset=off)
        return arr.reshape((cnt, nc)).copy() if nc > 1 else arr.copy()

    def node_local_mat(nd):
        if "matrix" in nd:
            return np.array(nd["matrix"], dtype=np.float64).reshape((4, 4)).T
        t = nd.get("translation", [0.0, 0.0, 0.0])
        r = nd.get("rotation", [0.0, 0.0, 0.0, 1.0])
        s = nd.get("scale", [1.0, 1.0, 1.0])
        x, y, z, w = r
        R = np.array([
            [1-2*(y*y+z*z), 2*(x*y-z*w), 2*(x*z+y*w), 0],
            [2*(x*y+z*w), 1-2*(x*x+z*z), 2*(y*z-x*w), 0],
            [2*(x*z-y*w), 2*(y*z+x*w), 1-2*(x*x+y*y), 0],
            [0, 0, 0, 1],
        ], dtype=np.float64)
        M = R @ np.diag([s[0], s[1], s[2], 1.0])
        M[0, 3], M[1, 3], M[2, 3] = t[0], t[1], t[2]
        return M

    nodes = gltf.get("nodes", [])
    parent = {}
    for pi, nd in enumerate(nodes):
        for ch in nd.get("children", []):
            parent[ch] = pi

    def node_world_mat(idx):
        M = node_local_mat(nodes[idx])
        cur = idx
        while cur in parent:
            cur = parent[cur]
            M = node_local_mat(nodes[cur]) @ M
        return M

    all_v, all_n, all_u, all_t = [], [], [], []
    v_off = 0
    for ni, nd in enumerate(nodes):
        if "mesh" not in nd:
            continue
        M = node_world_mat(ni)
        nm_mat = np.linalg.inv(M[:3, :3]).T
        mesh = gltf["meshes"][nd["mesh"]]
        for pr in mesh["primitives"]:
            vp = read_accessor(pr["attributes"]["POSITION"]).astype(np.float64)
            vn = read_accessor(pr["attributes"]["NORMAL"]).astype(np.float64) if "NORMAL" in pr["attributes"] else np.tile([0, 1, 0], (len(vp), 1))
            vu = read_accessor(pr["attributes"]["TEXCOORD_0"]).astype(np.float64) if "TEXCOORD_0" in pr["attributes"] else np.zeros((len(vp), 2))
            idx = read_accessor(pr["indices"]).astype(np.int64).reshape(-1, 3) if "indices" in pr else np.arange(len(vp), dtype=np.int64).reshape(-1, 3)
            # Apply node world transform in glTF space
            vp = vp @ M[:3, :3].T + M[:3, 3]
            vn = vn @ nm_mat.T
            # Convert glTF right-handed (+Y up, V top-down) -> Unity left-handed (+Y up, V bottom-up)
            vp[:, 0] = -vp[:, 0]
            vn[:, 0] = -vn[:, 0]
            vn = vn / np.maximum(np.linalg.norm(vn, axis=1, keepdims=True), 1e-8)
            vu[:, 1] = 1.0 - vu[:, 1]
            idx = idx[:, [0, 2, 1]]
            all_v.append(vp); all_n.append(vn); all_u.append(vu); all_t.append(idx + v_off)
            v_off += len(vp)

    V = np.vstack(all_v)
    N = np.vstack(all_n)
    U = np.vstack(all_u)
    T = np.vstack(all_t)

    # Normalize cleanly: center in XZ, base at Y=0, height=2.31m (matches Granny Tunna 7.47..9.78!)
    lo, hi = V.min(0), V.max(0)
    cx = 0.5 * (lo[0] + hi[0])
    cz = 0.5 * (lo[2] + hi[2])
    cy0 = lo[1]
    h_nat = max(1e-5, hi[1] - lo[1])
    d_nat = max(1e-5, max(hi[0] - lo[0], hi[2] - lo[2]))
    sy = 2.31 / h_nat
    sxz = min(1.70 / d_nat, sy * 1.08)
    V[:, 0] = (V[:, 0] - cx) * sxz
    V[:, 1] = (V[:, 1] - cy0) * sy
    V[:, 2] = (V[:, 2] - cz) * sxz
    N[:, 0] /= sxz; N[:, 1] /= sy; N[:, 2] /= sxz
    N = N / np.maximum(np.linalg.norm(N, axis=1, keepdims=True), 1e-8)

    d = avg_dot(V, N, T)
    if d < 0:
        T = T[:, [0, 2, 1]]
        d = avg_dot(V, N, T)
    sz = V.max(0) - V.min(0)
    print(f"WesternBarrel GLB: verts={len(V)}, tris={len(T)}, dot={d:.3f}, size=({sz[0]:.2f},{sz[1]:.2f},{sz[2]:.2f})")

    # Extract & color-harmonize embedded baseColor texture to match our warm honey-oak barrel tone in Image 4!
    bv = gltf["bufferViews"][gltf["images"][0]["bufferView"]]
    raw_img = bin_buf[bv.get("byteOffset", 0):bv.get("byteOffset", 0) + bv["byteLength"]]
    pil = Image.open(io.BytesIO(raw_img)).convert("RGBA").resize((512, 512), Image.Resampling.LANCZOS)
    arr = np.array(pil, dtype=np.float32)
    rgb = arr[:, :, :3]
    lum = (0.299 * rgb[:, :, 0] + 0.587 * rgb[:, :, 1] + 0.114 * rgb[:, :, 2])
    sat = rgb.max(axis=2) - rgb.min(axis=2)
    # Detect metallic iron bands (low saturation grey-blue or rust patches inside metal hoops) vs warm wood staves
    is_metal_grey = (sat < 16.0) & (lum > 40.0) & (lum < 155.0)
    # Warm honey-oak remap for wood staves (preserves dark stave seams & grain while matching warm Image 4 wood color!)
    rel = np.clip(lum / 88.0, 0.15, 1.65)
    wood_shade = np.power(rel, 0.78)[:, :, None]
    honey_base = np.array([214.0, 148.0, 108.0], dtype=np.float32).reshape(1, 1, 3)
    wood_col = np.clip(honey_base * wood_shade, 0, 255)
    # Clean satin gunmetal-silver hoops (smoothly lifts rusty dark metal bands into clean steel!)
    metal_shade = np.clip(lum / 100.0, 0.45, 1.35)[:, :, None]
    metal_col = np.clip(np.array([156.0, 152.0, 168.0], dtype=np.float32).reshape(1, 1, 3) * metal_shade, 0, 255)
    mm = is_metal_grey.astype(np.float32)[:, :, None]
    out_rgb = wood_col * (1.0 - mm) + metal_col * mm
    out_rgba = np.dstack([out_rgb, np.full((512, 512, 1), 255.0, dtype=np.float32)]).astype(np.uint8)
    barrel_tex = Image.fromarray(out_rgba, "RGBA")
    return V.astype("<f4"), N.astype("<f4"), U.astype("<f4"), [T.flatten().astype("<i4")], barrel_tex


def write_str(f, s: str):
    b = s.encode("utf-8")
    f.write(struct.pack("<i", len(b)))
    f.write(b)


def write_mesh_block(f, V, N, U, subs, mat_names=None):
    f.write(struct.pack("<ii", len(V), len(subs)))
    f.write(V.tobytes())
    f.write(N.tobytes())
    f.write(U.tobytes())
    for idx in subs:
        f.write(struct.pack("<i", len(idx)))
        f.write(idx.tobytes())
    if mat_names is not None:
        f.write(struct.pack("<i", len(mat_names)))
        for mn in mat_names:
            write_str(f, mn)


def main():
    textures = build_textures()
    hf_v, hf_n, hf_u, hf_subs = build_hall_furniture_clean()
    sh_v, sh_n, sh_u, sh_subs, sh_mats = build_main_door_wall_shelves()
    fp_v, fp_n, fp_u, fp_subs, fp_mats = build_knockable_flower_pot()
    cm_v, cm_n, cm_u, cm_subs, cm_mats, cm_cc, cm_cs = build_cellar_main_decor()
    wb_v, wb_n, wb_u, wb_subs, wb_tex = load_western_barrel_glb()
    textures["WesternBarrelTex"] = wb_tex

    OUT_PATH.parent.mkdir(parents=True, exist_ok=True)
    with OUT_PATH.open("wb") as f:
        f.write(b"MIMDR002")
        # 1. Refreshed UV-preserving textures (cap non-ExitDoor textures to max 512px for ultra-fast load & low VRAM!)
        f.write(struct.pack("<i", len(textures)))
        for k, im in sorted(textures.items()):
            write_str(f, k)
            max_dim = 1024 if k == "ExitDoor" else 512
            if max(im.width, im.height) > max_dim:
                ratio = max_dim / float(max(im.width, im.height))
                im = im.resize((max(32, int(round(im.width * ratio))), max(32, int(round(im.height * ratio)))), Image.Resampling.LANCZOS)
            flipped = im.transpose(Image.Transpose.FLIP_TOP_BOTTOM)
            raw = flipped.tobytes("raw", "RGBA")
            f.write(struct.pack("<iii", im.width, im.height, len(raw)))
            f.write(raw)
        # 2. HallFurniture2_Clean (kept for header compatibility; runtime uses Export-GrannyBeds HallFurniture2)
        write_mesh_block(f, hf_v, hf_n, hf_u, hf_subs, mat_names=None)
        # 3. MainDoorWallShelves
        write_mesh_block(f, sh_v, sh_n, sh_u, sh_subs, mat_names=sh_mats)
        # 4. KnockableFlowerPot
        write_mesh_block(f, fp_v, fp_n, fp_u, fp_subs, mat_names=fp_mats)
        # 5. CellarMainDecor + BoxColliders
        write_mesh_block(f, cm_v, cm_n, cm_u, cm_subs, mat_names=cm_mats)
        f.write(struct.pack("<i", len(cm_cc)))
        for cc, cs in zip(cm_cc, cm_cs):
            f.write(cc.tobytes())
            f.write(cs.tobytes())
        # 6. WesternBarrel (high-detail GLB barrel replacing the 2 Tunna barrels beside cellar stairs!)
        write_mesh_block(f, wb_v, wb_n, wb_u, wb_subs, mat_names=None)

    print(f"=> Wrote {OUT_PATH.name} ({OUT_PATH.stat().st_size:,} bytes)")


if __name__ == "__main__":
    main()
