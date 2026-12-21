"""Generate crisp multi-resolution game-icon.ico from 0001-photoretrica.png and update
Granny.exe's embedded RT_GROUP_ICON / RT_ICON Win32 resources (keeping a one-time backup)."""
import ctypes
from ctypes import wintypes
import io
import shutil
import struct
from pathlib import Path
from PIL import Image

SRC_PNG = Path(r"C:\Users\hauxn\Downloads\0001-photoretrica.png")
OUT_ICO = Path(r"F:\Granny\ModFixes\MiSide\build\game-icon.ico")
DST_ICO = Path(r"F:\Granny\BepInEx\plugins\CitlaliMod\game-icon.ico")
GRANNY_EXE = Path(r"F:\Granny\Granny.exe")
GRANNY_BAK = Path(r"F:\Granny\Granny.exe.iconbak")

RT_ICON = 3
RT_GROUP_ICON = 14

kernel32 = ctypes.WinDLL("kernel32", use_last_error=True)
LOAD_LIBRARY_AS_DATAFILE = 0x00000002

ENUMRESNAMEPROC = ctypes.WINFUNCTYPE(wintypes.BOOL, wintypes.HMODULE, wintypes.LPCWSTR, wintypes.LPCWSTR, wintypes.LPARAM)
ENUMRESLANGPROC = ctypes.WINFUNCTYPE(wintypes.BOOL, wintypes.HMODULE, wintypes.LPCWSTR, wintypes.LPCWSTR, wintypes.WORD, wintypes.LPARAM)

kernel32.LoadLibraryExW.argtypes = [wintypes.LPCWSTR, wintypes.HANDLE, wintypes.DWORD]
kernel32.LoadLibraryExW.restype = wintypes.HMODULE
kernel32.FreeLibrary.argtypes = [wintypes.HMODULE]
kernel32.FreeLibrary.restype = wintypes.BOOL
kernel32.EnumResourceNamesW.argtypes = [wintypes.HMODULE, wintypes.LPCWSTR, ENUMRESNAMEPROC, wintypes.LPARAM]
kernel32.EnumResourceNamesW.restype = wintypes.BOOL
kernel32.EnumResourceLanguagesW.argtypes = [wintypes.HMODULE, wintypes.LPCWSTR, wintypes.LPCWSTR, ENUMRESLANGPROC, wintypes.LPARAM]
kernel32.EnumResourceLanguagesW.restype = wintypes.BOOL
kernel32.BeginUpdateResourceW.argtypes = [wintypes.LPCWSTR, wintypes.BOOL]
kernel32.BeginUpdateResourceW.restype = wintypes.HANDLE
kernel32.UpdateResourceW.argtypes = [wintypes.HANDLE, wintypes.LPCWSTR, wintypes.LPCWSTR, wintypes.WORD, wintypes.LPVOID, wintypes.DWORD]
kernel32.UpdateResourceW.restype = wintypes.BOOL
kernel32.EndUpdateResourceW.argtypes = [wintypes.HANDLE, wintypes.BOOL]
kernel32.EndUpdateResourceW.restype = wintypes.BOOL


def make_int_resource(i: int):
    return ctypes.cast(ctypes.c_void_p(i), wintypes.LPCWSTR)


def build_ico(src_png: Path, out_ico: Path):
    im = Image.open(src_png).convert("RGBA")
    # Center-crop to square if not already square
    side = min(im.width, im.height)
    if im.width != im.height:
        l = (im.width - side) // 2
        t = (im.height - side) // 2
        im = im.crop((l, t, l + side, t + side))

    sizes = [16, 24, 32, 48, 64, 128, 256]
    # Build ICO with crisp PNG-compressed frames (supported since Windows Vista+; works in Explorer & Win32 LoadImage)
    # Use BMP/DIB for <=48px so legacy Win32 LoadImageW + Explorer both render 100% crisply, PNG for >=64px.
    entries = []
    for sz in sizes:
        resized = im.resize((sz, sz), Image.Resampling.LANCZOS)
        if sz >= 64:
            buf = io.BytesIO()
            resized.save(buf, format="PNG")
            data = buf.getvalue()
        else:
            # 32-bit BGRA DIB + 1-bit AND mask
            w, h = sz, sz
            px = resized.tobytes("raw", "BGRA")
            # Bottom-up rows
            rows = [px[y * w * 4:(y + 1) * w * 4] for y in range(h - 1, -1, -1)]
            xor_mask = b"".join(rows)
            and_stride = ((w + 31) // 32) * 4
            and_mask = b"\x00" * (and_stride * h)
            bih = struct.pack("<IiiHHIIiiII", 40, w, h * 2, 1, 32, 0, len(xor_mask) + len(and_mask), 0, 0, 0, 0)
            data = bih + xor_mask + and_mask
        entries.append((sz, data))

    out_ico.parent.mkdir(parents=True, exist_ok=True)
    header = struct.pack("<HHH", 0, 1, len(entries))
    offset = 6 + 16 * len(entries)
    dir_bytes = bytearray()
    img_bytes = bytearray()
    for sz, data in entries:
        b = 0 if sz >= 256 else sz
        dir_bytes += struct.pack("<BBBBHHII", b, b, 0, 0, 1, 32, len(data), offset)
        img_bytes += data
        offset += len(data)
    out_ico.write_bytes(header + bytes(dir_bytes) + bytes(img_bytes))
    print(f"Wrote {out_ico} ({out_ico.stat().st_size} bytes, {len(entries)} sizes)")
    return entries


def patch_exe_icon(exe_path: Path, entries):
    if not GRANNY_BAK.exists():
        shutil.copy2(exe_path, GRANNY_BAK)
        print(f"Backed up original EXE -> {GRANNY_BAK}")

    # Enumerate existing RT_GROUP_ICON & RT_ICON resources so we replace the exact Unity icon group ID cleanly
    hmod = kernel32.LoadLibraryExW(str(exe_path), None, LOAD_LIBRARY_AS_DATAFILE)
    if not hmod:
        raise OSError(f"LoadLibraryExW failed: {ctypes.get_last_error()}")
    group_ids = []
    icon_ids = []
    group_langs = {}
    icon_langs = {}

    def enum_res(rt, out_list, lang_map):
        @ENUMRESNAMEPROC
        def cb(hm, lptype, lpname, lparam):
            val = ctypes.cast(lpname, ctypes.c_void_p).value
            key = val if val < 0x10000 else ctypes.wstring_at(val)
            out_list.append(key)
            return True
        kernel32.EnumResourceNamesW(hmod, make_int_resource(rt), cb, 0)
        for key in out_list:
            langs = []
            @ENUMRESLANGPROC
            def lcb(hm2, t2, n2, lang, lp2):
                langs.append(lang)
                return True
            nptr = make_int_resource(key) if isinstance(key, int) else wintypes.LPCWSTR(key)
            kernel32.EnumResourceLanguagesW(hmod, make_int_resource(rt), nptr, lcb, 0)
            lang_map[key] = langs

    enum_res(RT_GROUP_ICON, group_ids, group_langs)
    enum_res(RT_ICON, icon_ids, icon_langs)
    kernel32.FreeLibrary(hmod)
    print(f"Existing EXE icon groups={group_ids} langs={group_langs} icons={len(icon_ids)}")

    hupd = kernel32.BeginUpdateResourceW(str(exe_path), False)
    if not hupd:
        raise OSError(f"BeginUpdateResourceW failed: {ctypes.get_last_error()}")

    try:
        # Remove old RT_ICON entries
        for iid in icon_ids:
            name_ptr = make_int_resource(iid) if isinstance(iid, int) else wintypes.LPCWSTR(iid)
            for lang in icon_langs.get(iid, [0]):
                kernel32.UpdateResourceW(hupd, make_int_resource(RT_ICON), name_ptr, lang, None, 0)

        target_group = group_ids[0] if group_ids else 101
        target_lang = (group_langs.get(target_group) or [1033])[0]
        # Remove any extra icon groups
        for gid in group_ids[1:]:
            gptr = make_int_resource(gid) if isinstance(gid, int) else wintypes.LPCWSTR(gid)
            for lang in group_langs.get(gid, [0]):
                kernel32.UpdateResourceW(hupd, make_int_resource(RT_GROUP_ICON), gptr, lang, None, 0)

        # Write new RT_ICON resources (IDs 1..N) + RT_GROUP_ICON header
        grp = bytearray(struct.pack("<HHH", 0, 1, len(entries)))
        for idx, (sz, data) in enumerate(entries, start=1):
            b = 0 if sz >= 256 else sz
            grp += struct.pack("<BBBBHHIH", b, b, 0, 0, 1, 32, len(data), idx)
            buf = ctypes.create_string_buffer(data, len(data))
            if not kernel32.UpdateResourceW(hupd, make_int_resource(RT_ICON), make_int_resource(idx), target_lang, buf, len(data)):
                raise OSError(f"UpdateResourceW RT_ICON {idx} failed: {ctypes.get_last_error()}")

        gptr = make_int_resource(target_group) if isinstance(target_group, int) else wintypes.LPCWSTR(target_group)
        gbuf = ctypes.create_string_buffer(bytes(grp), len(grp))
        if not kernel32.UpdateResourceW(hupd, make_int_resource(RT_GROUP_ICON), gptr, target_lang, gbuf, len(grp)):
            raise OSError(f"UpdateResourceW RT_GROUP_ICON failed: {ctypes.get_last_error()}")

        if not kernel32.EndUpdateResourceW(hupd, False):
            raise OSError(f"EndUpdateResourceW failed: {ctypes.get_last_error()}")
        print(f"Updated Granny.exe icon group {target_group} (lang={target_lang}) with {len(entries)} crisp sizes!")
    except Exception:
        kernel32.EndUpdateResourceW(hupd, True)
        raise


def main():
    entries = build_ico(SRC_PNG, OUT_ICO)
    DST_ICO.parent.mkdir(parents=True, exist_ok=True)
    shutil.copy2(OUT_ICO, DST_ICO)
    patch_exe_icon(GRANNY_EXE, entries)


if __name__ == "__main__":
    main()
