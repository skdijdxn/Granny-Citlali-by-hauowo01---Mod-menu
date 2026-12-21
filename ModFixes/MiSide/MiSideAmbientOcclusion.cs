using System;
using System.Collections.Generic;
#if !UNITY_EDITOR
using System.Runtime.InteropServices;
using Il2CppInterop.Runtime;
using UnityEngine.PostProcessing;
#endif
using UnityEngine;
using UnityEngine.Rendering;

// Native MiSide PPv2 MultiScaleVO execution. The compute programs and composition
// shader are copied unchanged from MiSide; this is the original non-XR, non-MSAA
// controller path with the effective Mila profile values, including its AO tint.
internal static class MiSideAmbientOcclusion
{
    private sealed class State
    {
        internal Camera Camera;
        internal CommandBuffer Buffer;
        internal int Width, Height;
        internal float Projection, Near, Far, BuiltAt;

        // The buffer bakes in the field of view. Rebuilding it on every frame of a zoom is very expensive and
        // the difference is invisible, so while the view is changing refresh it only a few times a second.
        internal bool UsableFor(Camera camera, int width, int height, float projection)
        {
            if (Width != width || Height != height || Near != camera.nearClipPlane || Far != camera.farClipPlane) return false;
            return Mathf.Abs(Projection - projection) < .0001f || Time.unscaledTime - BuiltAt < .35f;
        }
    }
    private static readonly Dictionary<int, State> Cameras = new Dictionary<int, State>();
    private static readonly int DepthCopy = Shader.PropertyToID("_MilaMSVODepthCopy"), LinearDepth = Shader.PropertyToID("_MilaMSVOLinearDepth"), Result = Shader.PropertyToID("_MilaMSVOResult");
    private static readonly int[] Low = Ids("_MilaMSVOLow", 4), Tiled = Ids("_MilaMSVOTiled", 4), AO = Ids("_MilaMSVOAO", 4), Combined = Ids("_MilaMSVOCombined", 3);
    private static readonly float[] Thickness = {
        Mathf.Sqrt(1-.2f*.2f), Mathf.Sqrt(1-.4f*.4f), Mathf.Sqrt(1-.6f*.6f), Mathf.Sqrt(1-.8f*.8f),
        Mathf.Sqrt(1-.2f*.2f-.2f*.2f), Mathf.Sqrt(1-.2f*.2f-.4f*.4f), Mathf.Sqrt(1-.2f*.2f-.6f*.6f), Mathf.Sqrt(1-.2f*.2f-.8f*.8f),
        Mathf.Sqrt(1-.4f*.4f-.4f*.4f), Mathf.Sqrt(1-.4f*.4f-.6f*.6f), Mathf.Sqrt(1-.4f*.4f-.8f*.8f), Mathf.Sqrt(1-.6f*.6f-.6f*.6f)
    };
    private static readonly float[] InvThickness = new float[12], Weights = new float[12];
    private static Mesh triangle;
    internal static Action<string> Log;

    private static int[] Ids(string stem, int count)
    { var ids = new int[count]; for (int i = 0; i < count; ++i) ids[i] = Shader.PropertyToID(stem + i); return ids; }

    private static void Allocate(CommandBuffer cb, int id, int width, int height, RenderTextureFormat format, bool array = false, bool uav = true)
    {
        var descriptor = new RenderTextureDescriptor {
            width = width, height = height, colorFormat = format, depthBufferBits = 0,
            volumeDepth = array ? 16 : 1, autoGenerateMips = false, msaaSamples = 1,
            mipCount = 1, enableRandomWrite = uav,
            dimension = array ? TextureDimension.Tex2DArray : TextureDimension.Tex2D, sRGB = false
        };
        cb.GetTemporaryRT(id, descriptor, FilterMode.Point);
    }

    private static void Draw(CommandBuffer cb, RenderTargetIdentifier target, Material material, int pass, int width, int height)
    {
        if (triangle == null)
        {
            triangle = new Mesh { name = "MiSide MSVO fullscreen triangle", hideFlags = HideFlags.HideAndDontSave };
            triangle.vertices = new[] { new Vector3(-1,-1,0), new Vector3(-1,3,0), new Vector3(3,-1,0) };
            triangle.triangles = new[] { 0,1,2 }; triangle.UploadMeshData(false);
        }
        cb.SetRenderTarget(target); cb.SetViewport(new Rect(0,0,width,height));
        cb.DrawMesh(triangle, Matrix4x4.identity, material, 0, pass);
    }

    // Public to the editor GPU harness: run against a real camera depth or a
    // supplied synthetic hardware-depth texture; source shader copies it first.
    internal static void Build(CommandBuffer cb, Camera camera, RenderTargetIdentifier target, int width, int height)
    {
        int[] widths = new int[7], heights = new int[7];
        for (int i = 0; i < 7; ++i) { int div = 1 << i; widths[i] = (width + div-1)/div; heights[i] = (height + div-1)/div; }
        var material = MiSidePostProcessing.MaterialByName("Hidden/PostProcessing/MultiScaleVO");
        material.DisableKeyword("APPLY_FORWARD_FOG");
        if (camera.actualRenderingPath == RenderingPath.Forward && RenderSettings.fog)
        {
            material.EnableKeyword("APPLY_FORWARD_FOG");
            cb.SetGlobalVector("_FogParams", new Vector4(RenderSettings.fogDensity, RenderSettings.fogStartDistance, RenderSettings.fogEndDistance, 0));
        }
        cb.SetGlobalFloat("_RenderViewportScaleFactor", 1);
        cb.SetGlobalVector("_AOColor", new Vector4(1-.1965206f,1,1-.3301887f,0));
        Allocate(cb, LinearDepth, width, height, RenderTextureFormat.RHalf);
        Allocate(cb, Result, width, height, RenderTextureFormat.R8);
        for (int i = 0; i < 4; ++i)
        {
            Allocate(cb, Low[i], widths[i+1], heights[i+1], RenderTextureFormat.RFloat);
            Allocate(cb, Tiled[i], widths[i+3], heights[i+3], RenderTextureFormat.RHalf, true);
            Allocate(cb, AO[i], widths[i+1], heights[i+1], RenderTextureFormat.R8);
            if (i < 3) Allocate(cb, Combined[i], widths[i+1], heights[i+1], RenderTextureFormat.R8);
        }
        Allocate(cb, DepthCopy, width, height, RenderTextureFormat.RFloat, false, false);
        Draw(cb, new RenderTargetIdentifier(DepthCopy), material, 0, width, height);

        var cs = MiSidePostProcessing.Compute("MultiScaleVODownsample1"); int kernel = Kernel(cs,"MultiScaleVODownsample1");
        Texture(cb,cs,kernel,"LinearZ",LinearDepth); Texture(cb,cs,kernel,"DS2x",Low[0]); Texture(cb,cs,kernel,"DS4x",Low[1]);
        Texture(cb,cs,kernel,"DS2xAtlas",Tiled[0]); Texture(cb,cs,kernel,"DS4xAtlas",Tiled[1]); Texture(cb,cs,kernel,"Depth",DepthCopy);
        float fpn = camera.farClipPlane / camera.nearClipPlane;
        cb.SetComputeVectorParam(cs,"ZBufferParams",SystemInfo.usesReversedZBuffer ? new Vector4(fpn-1,1,0,0) : new Vector4(1-fpn,fpn,0,0));
        cb.DispatchCompute(cs,kernel,widths[4],heights[4],1); cb.ReleaseTemporaryRT(DepthCopy);
        cs = MiSidePostProcessing.Compute("MultiScaleVODownsample2"); kernel = Kernel(cs,"MultiScaleVODownsample2");
        Texture(cb,cs,kernel,"DS4x",Low[1]); Texture(cb,cs,kernel,"DS8x",Low[2]); Texture(cb,cs,kernel,"DS16x",Low[3]);
        Texture(cb,cs,kernel,"DS8xAtlas",Tiled[2]); Texture(cb,cs,kernel,"DS16xAtlas",Tiled[3]);
        cb.DispatchCompute(cs,kernel,widths[6],heights[6],1);
        float tanHalfFov = 1 / camera.projectionMatrix.m00;
        for (int i=0;i<4;++i) Render(cb,Tiled[i],AO[i],widths[i+3],heights[i+3],tanHalfFov);
        Upsample(cb,Low[3],AO[3],Low[2],AO[2],Combined[2],widths[4],heights[4],widths[3],heights[3]);
        Upsample(cb,Low[2],Combined[2],Low[1],AO[1],Combined[1],widths[3],heights[3],widths[2],heights[2]);
        Upsample(cb,Low[1],Combined[1],Low[0],AO[0],Combined[0],widths[2],heights[2],widths[1],heights[1]);
        Upsample(cb,Low[0],Combined[0],LinearDepth,null,Result,widths[1],heights[1],width,height);
        cb.SetGlobalTexture("_MSVOcclusionTexture",new RenderTargetIdentifier(Result));
        // Native forward composition multiplies the already rendered color. It
        // never reads a G-buffer, so forward-only Citlali participates correctly.
        Draw(cb,target,material,2,width,height);
        cb.ReleaseTemporaryRT(Result); cb.ReleaseTemporaryRT(LinearDepth);
        foreach(int id in Low)cb.ReleaseTemporaryRT(id); foreach(int id in Tiled)cb.ReleaseTemporaryRT(id);
        foreach(int id in AO)cb.ReleaseTemporaryRT(id); foreach(int id in Combined)cb.ReleaseTemporaryRT(id);
    }

    private static void Render(CommandBuffer cb,int source,int destination,int width,int height,float tanHalfFov)
    {
        float inverseRange = width / (2*tanHalfFov*10);
        float total=0;
        for(int i=0;i<12;++i)
        {
            InvThickness[i]=inverseRange/Thickness[i];
            Weights[i]=(i<5||i==8||i==11?4:8)*Thickness[i];
            if(i==0||i==2||i==5||i==7||i==9)Weights[i]=0;
            total+=Weights[i];
        }
        for(int i=0;i<12;++i)Weights[i]/=total;
        var cs=MiSidePostProcessing.Compute("MultiScaleVORender");int kernel=Kernel(cs,"MultiScaleVORender_interleaved");
        Floats(cb,cs,"gInvThicknessTable",InvThickness);Floats(cb,cs,"gSampleWeightTable",Weights);
        cb.SetComputeVectorParam(cs,"gInvSliceDimension",new Vector4(1f/width,1f/height,0,0));
        cb.SetComputeVectorParam(cs,"AdditionalParams",new Vector4(-1f/10,.15f,0,0));
        Texture(cb,cs,kernel,"DepthTex",source);Texture(cb,cs,kernel,"Occlusion",destination);
        cs.GetKernelThreadGroupSizes(kernel,out uint x,out uint y,out uint z);
        cb.DispatchCompute(cs,kernel,(width+(int)x-1)/(int)x,(height+(int)y-1)/(int)y,(16+(int)z-1)/(int)z);
    }

    private static void Upsample(CommandBuffer cb,int lowDepth,int lowAO,int highDepth,int? highAO,int destination,int lowWidth,int lowHeight,int highWidth,int highHeight)
    {
        var cs=MiSidePostProcessing.Compute("MultiScaleVOUpsample");
        int kernel=Kernel(cs,highAO.HasValue?"MultiScaleVOUpSample_blendout":"MultiScaleVOUpSample");
        float step=1920f/lowWidth,blur=1-Mathf.Pow(10,-4.6f)*step,up=Mathf.Pow(10,-12);
        cb.SetComputeVectorParam(cs,"InvLowResolution",new Vector4(1f/lowWidth,1f/lowHeight,0,0));
        cb.SetComputeVectorParam(cs,"InvHighResolution",new Vector4(1f/highWidth,1f/highHeight,0,0));
        cb.SetComputeVectorParam(cs,"AdditionalParams",new Vector4(1/(Mathf.Pow(10,0)+up),step,blur*blur,up));
        Texture(cb,cs,kernel,"LoResDB",lowDepth);Texture(cb,cs,kernel,"HiResDB",highDepth);Texture(cb,cs,kernel,"LoResAO1",lowAO);
        if(highAO.HasValue)Texture(cb,cs,kernel,"HiResAO",highAO.Value);
        Texture(cb,cs,kernel,"AoResult",destination);
        cb.DispatchCompute(cs,kernel,(highWidth+17)/16,(highHeight+17)/16,1);
    }

    private static void Texture(CommandBuffer cb,ComputeShader shader,int kernel,string name,int rt)
    { cb.SetComputeTextureParam(shader,kernel,Shader.PropertyToID(name),new RenderTargetIdentifier(rt)); }

    internal static void EnsureCameraAttached(Camera camera)
    {
        if (camera == null || !camera.enabled || !camera.gameObject.activeInHierarchy ||
            camera.cameraType != CameraType.Game || camera.targetTexture != null || camera.cullingMask == 0 ||
            (camera.clearFlags != CameraClearFlags.Skybox && camera.clearFlags != CameraClearFlags.SolidColor))
            return;
        int id = camera.GetInstanceID();
        int width = Mathf.Max(4, camera.pixelWidth), height = Mathf.Max(4, camera.pixelHeight);
        float projection = camera.projectionMatrix.m00;
        if (Cameras.TryGetValue(id, out var old) && old.UsableFor(camera, width, height, projection))
            return;
        Scan();
    }

    internal static void Scan()
    {
        var active=new HashSet<int>();
        foreach(var camera in Camera.allCameras)
        {
            if(camera==null||!camera.enabled||!camera.gameObject.activeInHierarchy||camera.cameraType!=CameraType.Game||camera.targetTexture!=null||camera.cullingMask==0||
                (camera.clearFlags!=CameraClearFlags.Skybox&&camera.clearFlags!=CameraClearFlags.SolidColor))continue;
            int id=camera.GetInstanceID();active.Add(id);
#if !UNITY_EDITOR
            foreach(var item in camera.gameObject.GetComponents(Il2CppType.Of<PostProcessingBehaviour>()))
            {var native=item.TryCast<PostProcessingBehaviour>();if(native!=null&&native.profile!=null)native.profile.ambientOcclusion.enabled=false;}
#endif
            camera.depthTextureMode|=DepthTextureMode.Depth;
            int width=Mathf.Max(4,camera.pixelWidth),height=Mathf.Max(4,camera.pixelHeight);float projection=camera.projectionMatrix.m00;
            if(Cameras.TryGetValue(id,out var old))
            {
                if(old.UsableFor(camera,width,height,projection))continue;
                Detach(old);Cameras.Remove(id);
            }
            var cb=new CommandBuffer{name="MiSide Mila original MultiScaleVO"};
            Build(cb,camera,new RenderTargetIdentifier(BuiltinRenderTextureType.CameraTarget),width,height);
            camera.AddCommandBuffer(CameraEvent.BeforeImageEffectsOpaque,cb);
            Cameras[id]=new State{Camera=camera,Buffer=cb,Width=width,Height=height,Projection=projection,Near=camera.nearClipPlane,Far=camera.farClipPlane,BuiltAt=Time.unscaledTime};
            if(old==null)Log?.Invoke("Original MiSide MSVO attached camera="+camera.name+" intensity=.15 thickness=10 tint=(.1965206,0,.3301887); depth-only full-color composition");
        }
        var removed=new List<int>();foreach(var pair in Cameras)if(!active.Contains(pair.Key)){Detach(pair.Value);removed.Add(pair.Key);}
        foreach(int id in removed)Cameras.Remove(id);
    }

    private static void Detach(State state)
    {if(state.Camera!=null)state.Camera.RemoveCommandBuffer(CameraEvent.BeforeImageEffectsOpaque,state.Buffer);state.Buffer.Release();}
    internal static string Report(){return "originalMiSideMSVOCameras="+Cameras.Count;}
    internal static void Release()
    {
        foreach(var state in Cameras.Values)Detach(state);Cameras.Clear();
        if(triangle!=null)
        {
#if UNITY_EDITOR
            UnityEngine.Object.DestroyImmediate(triangle);
#else
            UnityEngine.Object.Destroy(triangle);
#endif
        }
        triangle=null;
    }

#if UNITY_EDITOR
    private static int Kernel(ComputeShader shader,string name){return shader.FindKernel(name);}
    private static void Floats(CommandBuffer cb,ComputeShader shader,string name,float[] values){cb.SetComputeFloatParams(shader,name,values);}
#else
    [StructLayout(LayoutKind.Sequential)]private struct RawSpan{public IntPtr Begin;public int Length;}
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]private delegate int FindKernelCall(IntPtr shader,ref RawSpan name);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]private delegate void SetFloatsCall(IntPtr buffer,IntPtr shader,int property,ref RawSpan values);
    private static unsafe int Kernel(ComputeShader shader,string name)
    {
        var call=IL2CPP.ResolveICall<FindKernelCall>("UnityEngine.ComputeShader::FindKernel_Injected");
        fixed(char* chars=name){var span=new RawSpan{Begin=(IntPtr)chars,Length=name.Length};return call(shader.m_CachedPtr,ref span);}
    }
    private static unsafe void Floats(CommandBuffer cb,ComputeShader shader,string name,float[] values)
    {
        var call=IL2CPP.ResolveICall<SetFloatsCall>("UnityEngine.Rendering.CommandBuffer::Internal_SetComputeFloats_Injected");
        fixed(float* data=values){var span=new RawSpan{Begin=(IntPtr)data,Length=values.Length};call(cb.m_Ptr,shader.m_CachedPtr,Shader.PropertyToID(name),ref span);}
    }
#endif
}
