import ctypes
from pathlib import Path
lib=ctypes.WinDLL('d3dcompiler_47.dll')
lib.D3DDisassemble.argtypes=[ctypes.c_void_p,ctypes.c_size_t,ctypes.c_uint,ctypes.c_char_p,ctypes.POINTER(ctypes.c_void_p)]
lib.D3DDisassemble.restype=ctypes.c_long
for path in Path(r'F:\Granny\ModFixes\MiSide\inspection').glob('port-sobel-*.dxbc'):
    data=path.read_bytes(); buf=ctypes.create_string_buffer(data); blob=ctypes.c_void_p()
    hr=lib.D3DDisassemble(buf,len(data),0,None,ctypes.byref(blob));assert hr==0,hr
    table=ctypes.cast(blob,ctypes.POINTER(ctypes.POINTER(ctypes.c_void_p))).contents
    getptr=ctypes.WINFUNCTYPE(ctypes.c_void_p,ctypes.c_void_p)(table[3]);getsize=ctypes.WINFUNCTYPE(ctypes.c_size_t,ctypes.c_void_p)(table[4]);release=ctypes.WINFUNCTYPE(ctypes.c_ulong,ctypes.c_void_p)(table[2])
    text=ctypes.string_at(getptr(blob),getsize(blob)).decode(errors='replace');path.with_suffix('.asm.txt').write_text(text,encoding='utf-8');release(blob);print(path,text[:100])
