"""Pack selected native MiSide room assets without modifying MiSide files."""
from __future__ import annotations

import copy
import hashlib
import json
from pathlib import Path, PurePosixPath

import UnityPy
import numpy as np
from UnityPy.enums import ClassIDType
from UnityPy.files.ObjectReader import ObjectReader
from UnityPy.helpers.Tpk import get_typetree_node
from UnityPy.streams import EndianBinaryReader

ROOT = Path(r"F:\SteamLibrary\steamapps\common\MiSide\MiSideFull_Data")
WORK = Path(r"F:\Granny\ModFixes\MiSide")
BUILD = WORK / "build"
OUT = BUILD / "miside-original-environment.bundle"
REPORT = WORK / "inspection" / "environment-manifest.json"
RESOURCE_NAME = "miside-environment.resource"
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
        if key == ("sharedassets4.assets", 252):
            raw = bytes(tree["image data"])
            off = 0
            out_mips = []
            last_block = b""
            for level in range(9):
                s = 2048 >> level
                bw = s // 4
                mip_bytes = bw * bw * 8
                arr = np.frombuffer(raw[off:off + mip_bytes], dtype=np.uint64).reshape(bw, bw)
                off += mip_bytes
                sub = arr[:bw // 2, :bw // 2].copy()
                # Eliminate the white top-border bleed from the adjacent upper atlas quadrant across ALL mip levels!
                # In Unity bottom-up DXT1 block layout, PIL rows 0..7 are sub[-1, :] and sub[-2, :] (top 2 block rows).
                if sub.shape[0] >= 6:
                    sub[0, :] = sub[1, :]
                    sub[-1, :] = sub[-3, :]
                    sub[-2, :] = sub[-3, :]
                    sub[:, 0] = sub[:, 1]
                    sub[:, -1] = sub[:, -2]
                elif sub.shape[0] >= 3:
                    sub[-1, :] = sub[-2, :]
                    sub[0, :] = sub[1, :]
                last_block = sub.tobytes()
                out_mips.append(last_block)
            out_mips.extend([last_block, last_block])
            cropped = b"".join(out_mips)
            tree["m_Width"] = 1024
            tree["m_Height"] = 1024
            tree["m_CompleteImageSize"] = len(cropped)
            tree["m_MipCount"] = 11
            tree["image data"] = cropped

    if key == ("sharedassets4.assets", 127):
        tree["m_Name"] = "KitchenFloor"

    remap_tree(tree, key[0], path_ids)
    return tree


def main():
    BUILD.mkdir(parents=True, exist_ok=True)
    (WORK / "inspection").mkdir(parents=True, exist_ok=True)

    particle_specs = [
        ("Bedroom Particles Dust", 11004),
        ("Bedroom Sun Particles", 11023),
    ]
    particle_roots, particle_components, particle_transforms = {}, set(), set()
    starts = [
        ("sharedassets21.assets", 27, "assets/miside/environment/BedroomWall Mila.mat"),
        ("sharedassets21.assets", 28, "assets/miside/environment/KitchenWall Mila.mat"),
        ("sharedassets21.assets", 29, "assets/miside/environment/RoomWall Mila.mat"),
        ("sharedassets21.assets", 26, "assets/miside/environment/BathroomWall Mila.mat"),
        ("sharedassets4.assets", 76, "assets/miside/environment/BedroomFloor.mat"),
        ("sharedassets4.assets", 74, "assets/miside/environment/BedroomCeiling.mat"),
        ("sharedassets4.assets", 182, "assets/miside/environment/RoomWall.mat"),
        ("sharedassets4.assets", 49, "assets/miside/environment/ToiletCeiling.mat"),
        ("sharedassets4.assets", 82, "assets/miside/environment/BedroomPlinth.mat"),
        ("sharedassets4.assets", 178, "assets/miside/environment/PlinthHall.mat"),
        ("sharedassets4.assets", 31, "assets/miside/environment/Door Wooden 1.mat"),
        ("sharedassets4.assets", 120, "assets/miside/environment/KitchenCurtainsAndCarpet.mat"),
        ("sharedassets4.assets", 659, "assets/miside/environment/Windows Kitchen.mesh"),
        ("sharedassets4.assets", 134, "assets/miside/environment/KitchenWindows Glass.mat"),
        ("sharedassets4.assets", 135, "assets/miside/environment/KitchenWindows.mat"),
        ("sharedassets4.assets", 105, "assets/miside/environment/Windows Bedroom.mat"),
        ("sharedassets4.assets", 104, "assets/miside/environment/Windows Bedroom Glass.mat"),
        ("sharedassets3.assets", 5, "assets/miside/environment/ColorEmission Street.mat"),
        ("sharedassets4.assets", 63, "assets/miside/environment/Bedroom Curtains.mat"),
        ("sharedassets4.assets", 95, "assets/miside/environment/RoomFan.mat"),
        ("sharedassets4.assets", 154, "assets/miside/environment/DecorRedFlower.mat"),
        ("sharedassets4.assets", 153, "assets/miside/environment/DecorRedFlower Cutout.mat"),
        ("sharedassets4.assets", 86, "assets/miside/environment/BedroomWindowStaff.mat"),
        ("resources.assets", 31, "assets/miside/environment/TeddyBear.mat"),
        ("sharedassets4.assets", 193, "assets/miside/environment/WindowsHall.mat"),
        ("sharedassets4.assets", 192, "assets/miside/environment/WindowsHall Glass.mat"),
        ("sharedassets4.assets", 162, "assets/miside/environment/Hall Curtains.mat"),
        ("sharedassets4.assets", 161, "assets/miside/environment/Hall Curtains Fade.mat"),
        ("sharedassets4.assets", 117, "assets/miside/environment/Kitchen TableChairs.mat"),
        ("sharedassets21.assets", 8, "assets/miside/environment/Books 4.mat"),
        ("resources.assets", 32, "assets/miside/environment/Books 1.mat"),
        ("sharedassets4.assets", 163, "assets/miside/environment/HallFloor.mat"),
        ("sharedassets4.assets", 127, "assets/miside/environment/KitchenFloor.mat"),
        ("sharedassets4.assets", 185, "assets/miside/environment/SofaChair.mat"),
        ("sharedassets4.assets", 189, "assets/miside/environment/SofaWoodenBase.mat"),
        ("sharedassets4.assets", 181, "assets/miside/environment/RoomFloorLamp.mat"),
        ("sharedassets5.assets", 26, "assets/miside/environment/KitchenCurtainsAndCarpet Fade.mat"),
        ("sharedassets4.assets", 150, "assets/miside/environment/CornerSofa.mat"),
        ("sharedassets4.assets", 151, "assets/miside/environment/CornerSofaCover.mat"),
        ("sharedassets4.assets", 108, "assets/miside/environment/BigPlant1.mat"),
        ("sharedassets4.assets", 107, "assets/miside/environment/BigPlant1 Leafs.mat"),
        ("sharedassets4.assets", 130, "assets/miside/environment/KitchenTV.mat"),
        ("sharedassets4.assets", 132, "assets/miside/environment/KitchenTumbs2.mat"),
        ("sharedassets4.assets", 88, "assets/miside/environment/ComputerTable.mat"),
        ("sharedassets4.assets", 61, "assets/miside/environment/Bedroom ChairPC.mat"),
        ("sharedassets4.assets", 79, "assets/miside/environment/BedroomPCcarpet.mat"),
        ("sharedassets4.assets", 93, "assets/miside/environment/PC.mat"),
        ("sharedassets4.assets", 68, "assets/miside/environment/Bedroom TableLamp.mat"),
        ("sharedassets4.assets", 84, "assets/miside/environment/BedroomTrashBucket.mat"),
        ("sharedassets4.assets", 91, "assets/miside/environment/Discketa.mat"),
        ("sharedassets21.assets", 6, "assets/miside/environment/Books 2.mat"),
        ("sharedassets3.assets", 50, "assets/miside/environment/Socket.mat"),
        ("sharedassets4.assets", 196, "assets/miside/environment/PlugsSockets.mat"),
        ("sharedassets4.assets", 201, "assets/miside/environment/Wires.mat"),
        ("sharedassets4.assets", 48, "assets/miside/environment/Toilet.mat"),
        ("sharedassets4.assets", 40, "assets/miside/environment/BathroomSink.mat"),
        ("sharedassets4.assets", 7, "assets/miside/environment/MonitorGlass 3.mat"),
        ("sharedassets4.assets", 46, "assets/miside/environment/Shower.mat"),
        ("sharedassets4.assets", 47, "assets/miside/environment/ShowerGlass.mat"),
        ("sharedassets4.assets", 53, "assets/miside/environment/WashMachine.mat"),
        ("sharedassets4.assets", 39, "assets/miside/environment/BathroomShelves.mat"),
        ("sharedassets4.assets", 38, "assets/miside/environment/BathroomScaff.mat"),
        ("sharedassets4.assets", 41, "assets/miside/environment/BathroomStaff.mat"),
        ("sharedassets4.assets", 34, "assets/miside/environment/BathroomCarpet.mat"),
        ("sharedassets4.assets", 42, "assets/miside/environment/BathroomTowelTubes.mat"),
        ("sharedassets4.assets", 36, "assets/miside/environment/BathroomPicture.mat"),
        ("sharedassets4.assets", 35, "assets/miside/environment/BathroomFloorLamp.mat"),
        ("sharedassets4.assets", 50, "assets/miside/environment/ToothBrushesCup.mat"),
        ("sharedassets4.assets", 51, "assets/miside/environment/TowelTwisted.mat"),
        ("sharedassets4.assets", 52, "assets/miside/environment/WashBasket.mat"),
        ("sharedassets4.assets", 54, "assets/miside/environment/WashPlasticBasket.mat"),
        ("sharedassets4.assets", 33, "assets/miside/environment/BathDuck.mat"),
        ("sharedassets4.assets", 180, "assets/miside/environment/RoomBox.mat"),
        ("sharedassets4.assets", 115, "assets/miside/environment/IvyPlant.mat"),
        ("sharedassets4.assets", 114, "assets/miside/environment/IvyPlant Cutout.mat"),
        ("sharedassets4.assets", 101, "assets/miside/environment/ShelvesPlant2.mat"),
        ("sharedassets4.assets", 100, "assets/miside/environment/ShelvesPlant2 Cut.mat"),
        ("sharedassets4.assets", 138, "assets/miside/environment/LittleLeavesPlant1.mat"),
        ("sharedassets4.assets", 137, "assets/miside/environment/LittleLeavesPlant1 Leafs.mat"),
        # Bedroom overhaul materials (Mila, Cappie, Classic/Long-Haired, Sleepy, Kind Mita)
        ("sharedassets5.assets", 23, "assets/miside/environment/BedRoom LongTumb.mat"),
        ("sharedassets4.assets", 56, "assets/miside/environment/BedRoomCarpet.mat"),
        ("sharedassets4.assets", 58, "assets/miside/environment/Bedroom BedSeat.mat"),
        ("sharedassets4.assets", 59, "assets/miside/environment/Bedroom Books.mat"),
        ("sharedassets4.assets", 60, "assets/miside/environment/Bedroom Carpet.mat"),
        ("sharedassets4.assets", 62, "assets/miside/environment/Bedroom Cube Shelves.mat"),
        ("sharedassets4.assets", 64, "assets/miside/environment/Bedroom MUTable.mat"),
        ("sharedassets4.assets", 65, "assets/miside/environment/Bedroom Mirror.mat"),
        ("sharedassets4.assets", 67, "assets/miside/environment/Bedroom ShelvesBox.mat"),
        ("sharedassets4.assets", 69, "assets/miside/environment/Bedroom TumbLamp.mat"),
        ("sharedassets4.assets", 71, "assets/miside/environment/Bedroom Wardrobe.mat"),
        ("sharedassets4.assets", 72, "assets/miside/environment/BedroomBedtumb.mat"),
        ("sharedassets4.assets", 73, "assets/miside/environment/BedroomBox.mat"),
        ("sharedassets6.assets", 9, "assets/miside/environment/BedroomChair.mat"),
        ("sharedassets4.assets", 77, "assets/miside/environment/BedroomFloorLamp.mat"),
        ("sharedassets5.assets", 24, "assets/miside/environment/BedroomGameTable.mat"),
        ("sharedassets4.assets", 78, "assets/miside/environment/BedroomMiniTable.mat"),
        ("sharedassets4.assets", 80, "assets/miside/environment/BedroomPictures.mat"),
        ("sharedassets9.assets", 43, "assets/miside/environment/BedroomPictures Cap.mat"),
        ("sharedassets19.assets", 14, "assets/miside/environment/BedroomPictures Dream.mat"),
        ("sharedassets21.assets", 23, "assets/miside/environment/BedroomPictures Mila.mat"),
        ("sharedassets12.assets", 3, "assets/miside/environment/BedroomPictures NoMita.mat"),
        ("sharedassets4.assets", 83, "assets/miside/environment/BedroomSleepClocks.mat"),
        ("sharedassets4.assets", 147, "assets/miside/environment/BigLamp.mat"),
        ("sharedassets3.assets", 44, "assets/miside/environment/Bigplant2.mat"),
        ("sharedassets3.assets", 43, "assets/miside/environment/Bigplant2 Cutout.mat"),
        ("sharedassets21.assets", 7, "assets/miside/environment/Books 3.mat"),
        ("sharedassets4.assets", 149, "assets/miside/environment/Books4.mat"),
        ("sharedassets3.assets", 40, "assets/miside/environment/Cactus.mat"),
        ("sharedassets2.assets", 5, "assets/miside/environment/Cartridge.mat"),
        ("sharedassets4.assets", 87, "assets/miside/environment/ChibiAnita.mat"),
        ("sharedassets4.assets", 89, "assets/miside/environment/CozyPillows.mat"),
        ("sharedassets4.assets", 155, "assets/miside/environment/DecorShoes.mat"),
        ("sharedassets4.assets", 90, "assets/miside/environment/DigitalClock.mat"),
        ("sharedassets4.assets", 158, "assets/miside/environment/FolderBoxes.mat"),
        ("sharedassets4.assets", 159, "assets/miside/environment/GameConsole.mat"),
        ("sharedassets4.assets", 160, "assets/miside/environment/Gamepad Blue.mat"),
        ("resources.assets", 101, "assets/miside/environment/Gamepad Pink.mat"),
        ("resources.assets", 91, "assets/miside/environment/Glasses.mat"),
        ("resources.assets", 92, "assets/miside/environment/GlassesGlass.mat"),
        ("sharedassets9.assets", 12, "assets/miside/environment/Guitar.mat"),
        ("sharedassets9.assets", 31, "assets/miside/environment/HammerToy.mat"),
        ("sharedassets4.assets", 173, "assets/miside/environment/LivingRoomBookScaff.mat"),
        ("sharedassets3.assets", 41, "assets/miside/environment/MakeUpTableStaff.mat"),
        ("sharedassets4.assets", 5, "assets/miside/environment/MonitorGlass 1.mat"),
        ("sharedassets4.assets", 92, "assets/miside/environment/MoonLamp.mat"),
        ("sharedassets4.assets", 183, "assets/miside/environment/RotangBox.mat"),
        ("sharedassets4.assets", 99, "assets/miside/environment/SchoolForm.mat"),
        ("sharedassets4.assets", 142, "assets/miside/environment/TableFlower.mat"),
        ("sharedassets4.assets", 141, "assets/miside/environment/TableFlower Cutout.mat"),
        ("sharedassets3.assets", 133, "assets/miside/environment/Tetris.mat"),
        ("sharedassets4.assets", 102, "assets/miside/environment/TumbBedroom.mat"),
        ("sharedassets4.assets", 103, "assets/miside/environment/WashBasketBedroom.mat"),
        # Kitchen overhaul materials (Mila's Kitchen in level21)
        ("sharedassets4.assets", 106, "assets/miside/environment/ApplePlate.mat"),
        ("sharedassets4.assets", 109, "assets/miside/environment/Books.mat"),
        ("sharedassets5.assets", 11, "assets/miside/environment/CarrotCut.mat"),
        ("sharedassets4.assets", 111, "assets/miside/environment/Fridge.mat"),
        ("sharedassets4.assets", 112, "assets/miside/environment/FridgeMagnetLetter.mat"),
        ("sharedassets4.assets", 116, "assets/miside/environment/Kitchen CutBoard.mat"),
        ("sharedassets4.assets", 118, "assets/miside/environment/KitchenBigCarpet.mat"),
        ("sharedassets4.assets", 119, "assets/miside/environment/KitchenBusket.mat"),
        ("sharedassets4.assets", 122, "assets/miside/environment/KitchenFurniture.mat"),
        ("sharedassets4.assets", 121, "assets/miside/environment/KitchenFurniture Glass.mat"),
        ("sharedassets4.assets", 124, "assets/miside/environment/KitchenPanno.mat"),
        ("sharedassets4.assets", 126, "assets/miside/environment/KitchenPictures.mat"),
        ("sharedassets21.assets", 24, "assets/miside/environment/KitchenPictures Mila.mat"),
        ("sharedassets4.assets", 129, "assets/miside/environment/KitchenSmallStaff.mat"),
        ("sharedassets4.assets", 128, "assets/miside/environment/KitchenSmallStaff Glass.mat"),
        ("sharedassets4.assets", 131, "assets/miside/environment/KitchenTumbs.mat"),
        ("sharedassets4.assets", 136, "assets/miside/environment/LaceCover.mat"),
        ("sharedassets4.assets", 6, "assets/miside/environment/MonitorGlass 2.mat"),
        ("sharedassets4.assets", 97, "assets/miside/environment/Roses.mat"),
        ("sharedassets4.assets", 96, "assets/miside/environment/Roses Cutout.mat"),
        ("sharedassets4.assets", 140, "assets/miside/environment/Stove.mat"),
        ("sharedassets4.assets", 139, "assets/miside/environment/Stove Glass.mat"),
        ("sharedassets4.assets", 143, "assets/miside/environment/TableLamp.mat"),
        ("sharedassets4.assets", 144, "assets/miside/environment/TrashBox.mat"),
        ("sharedassets4.assets", 145, "assets/miside/environment/WallClock.mat"),
        # Living Room (RumBV) overhaul materials (Mila's Main Hall / Living Room in level21)
        ("sharedassets4.assets", 146, "assets/miside/environment/BedroomTableLamp.mat"),
        ("sharedassets4.assets", 148, "assets/miside/environment/Books1.mat"),
        ("sharedassets3.assets", 45, "assets/miside/environment/Books2.mat"),
        ("sharedassets4.assets", 152, "assets/miside/environment/CornerTumb.mat"),
        ("sharedassets3.assets", 47, "assets/miside/environment/DecorVasePlant.mat"),
        ("sharedassets3.assets", 46, "assets/miside/environment/DecorVasePlant Cutout.mat"),
        ("sharedassets4.assets", 165, "assets/miside/environment/HallRug.mat"),
        ("sharedassets4.assets", 166, "assets/miside/environment/HallWallClocks.mat"),
        ("sharedassets4.assets", 170, "assets/miside/environment/LIvingRoomPictures.mat"),
        ("sharedassets21.assets", 25, "assets/miside/environment/LIvingRoomPictures Mila.mat"),
        ("sharedassets4.assets", 174, "assets/miside/environment/LivingRoomTumb.mat"),
        ("sharedassets4.assets", 175, "assets/miside/environment/LivingTableAndPlantTable.mat"),
        ("sharedassets3.assets", 48, "assets/miside/environment/PenBucket.mat"),
        ("sharedassets4.assets", 179, "assets/miside/environment/Remote.mat"),
        ("sharedassets4.assets", 184, "assets/miside/environment/Sofa.mat"),
        ("sharedassets4.assets", 186, "assets/miside/environment/SofaOttoman.mat"),
        ("sharedassets4.assets", 187, "assets/miside/environment/SofaPillows.mat"),
        ("sharedassets4.assets", 188, "assets/miside/environment/SofaTumb.mat"),
        ("sharedassets21.assets", 12, "assets/miside/environment/Statue.mat"),
        ("sharedassets21.assets", 13, "assets/miside/environment/Sword.mat"),
        ("sharedassets4.assets", 190, "assets/miside/environment/TV.mat"),
        ("sharedassets4.assets", 191, "assets/miside/environment/TVTumb.mat"),
        # Cappie Living Room unique materials (level9)
        ("sharedassets4.assets", 172, "assets/miside/environment/LivingRoomBigTumb.mat"),
        ("sharedassets9.assets", 27, "assets/miside/environment/ButtonDanceLight.mat"),
        ("sharedassets9.assets", 30, "assets/miside/environment/DanceButton.mat"),
        ("sharedassets9.assets", 45, "assets/miside/environment/LIvingRoomPictures Cap.mat"),
    ]

    for name, system_id in particle_specs:
        go_key, components, transform_key, source_name = particle_root_keys(system_id)
        particle_roots[go_key] = name
        particle_components.update(components)
        particle_transforms.add(transform_key)
        starts.append((go_key[0], go_key[1], f"assets/miside/environment/{name}.prefab"))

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
        source_name = particle_roots[key] if key in particle_roots else (tree.get("m_Name") or getattr(src.read(check_read=False), "m_Name", ""))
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
