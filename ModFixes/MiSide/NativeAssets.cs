using System;
using System.Runtime.InteropServices;
using Il2CppInterop.Runtime;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using UnityEngine;

// The generated Unity6 string/span wrappers reference an IL2CPP method stripped
// from Granny. Match the same injected ABI used by its existing Citlali loader.
internal static class NativeAssets
{
    [StructLayout(LayoutKind.Sequential)]
    private struct RawSpan { public IntPtr Begin; public int Length; }
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate IntPtr LoadFile(ref RawSpan path, uint crc, ulong offset);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate IntPtr LoadObjects(IntPtr bundle, ref RawSpan name, IntPtr type);
    internal static unsafe UnityEngine.Object Load(string path)
    {
        var call = IL2CPP.ResolveICall<LoadFile>("UnityEngine.AssetBundle::LoadFromFile_Internal_Injected");
        fixed (char* chars = path)
        {
            var span = new RawSpan { Begin = (IntPtr)chars, Length = path.Length };
            IntPtr handle = call(ref span, 0, 0);
            if (handle == IntPtr.Zero) throw new InvalidOperationException("Cannot load native asset bundle: " + path);
            IntPtr target = IL2CPP.il2cpp_gchandle_get_target(handle);
            if (target == IntPtr.Zero) throw new InvalidOperationException("Empty bundle handle: " + path);
            return new UnityEngine.Object(target);
        }
    }
    internal static Il2CppReferenceArray<UnityEngine.Object> All<T>(UnityEngine.Object bundle) where T : UnityEngine.Object
    {
        var call = IL2CPP.ResolveICall<LoadObjects>("UnityEngine.AssetBundle::LoadAssetWithSubAssets_Internal_Injected");
        var name = new RawSpan();
        IntPtr array = call(bundle.m_CachedPtr, ref name, IL2CPP.Il2CppObjectBaseToPtr(Il2CppType.Of<T>()));
        return array == IntPtr.Zero ? new Il2CppReferenceArray<UnityEngine.Object>(0) : new Il2CppReferenceArray<UnityEngine.Object>(array);
    }
}
