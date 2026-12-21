using System;
using System.Collections.Generic;
using System.IO;
#if !UNITY_EDITOR
using BepInEx;
using Il2CppInterop.Runtime;
#endif
using UnityEngine;
using UnityEngine.Rendering;
#if !UNITY_EDITOR
using UnityEngine.PostProcessing;
#endif

// Direct execution of MiSide's compiled PPv2 shaders, using the effective Mila
// 1.0F profile values. No replacement bloom/tonemap shader is generated.
internal static class MiSidePostProcessing
{
    private sealed class PassState { internal Camera Camera; internal CommandBuffer Buffer; internal int Width, Height; internal RenderingPath OriginalPath; internal bool OriginalHDR; internal DepthTextureMode OriginalDepth; }
    private static readonly Dictionary<int, PassState> Cameras = new Dictionary<int, PassState>();
    private static readonly Dictionary<string, Material> Materials = new Dictionary<string, Material>();
    private static readonly Dictionary<string, ComputeShader> Computes = new Dictionary<string, ComputeShader>();
    private static UnityEngine.Object bundle;
    private static Mesh triangle;
    private static Texture2D curves;
    private static RenderTexture lut;
    internal static Action<string> Log;
    private static readonly int Frame = Shader.PropertyToID("_MiSideFrame"), Composite = Shader.PropertyToID("_MiSideComposite");
    private static readonly int[] Down = new int[16], Up = new int[16];

    private static void Initialize()
    {
        if (Materials.Count != 0) return;
        string path;
#if UNITY_EDITOR
        path = "F:/Granny/ModFixes/MiSide/build/miside-original-postprocessing.bundle";
        var loaded = AssetBundle.LoadFromFile(path); bundle = loaded;
        var shaders = loaded.LoadAllAssets<Shader>();
        foreach (var shader in shaders)
#else
        path = Path.Combine(Paths.PluginPath, "CitlaliMod", "miside-original-postprocessing.bundle");
        bundle = NativeAssets.Load(path);
        foreach (var item in NativeAssets.All<Shader>(bundle))
#endif
        {
#if !UNITY_EDITOR
            var shader = item.TryCast<Shader>();
#endif
            if (shader == null) continue;
            shader.hideFlags = HideFlags.HideAndDontSave;
            if (!shader.isSupported) throw new InvalidOperationException("MiSide original post shader unsupported: " + shader.name);
            var material = new Material(shader) { hideFlags = HideFlags.HideAndDontSave };
            Materials[shader.name] = material;
        }
        foreach (var name in new[] { "Hidden/PostProcessing/Bloom", "Hidden/PostProcessing/Uber", "Hidden/PostProcessing/Lut2DBaker", "Aihasto/SobelOutlineCg" })
            if (!Materials.ContainsKey(name)) throw new InvalidOperationException("Missing native MiSide post shader " + name);
#if UNITY_EDITOR
        foreach (var compute in loaded.LoadAllAssets<ComputeShader>())
#else
        foreach (var item in NativeAssets.All<ComputeShader>(bundle))
#endif
        {
#if !UNITY_EDITOR
            var compute = item.TryCast<ComputeShader>();
#endif
            if (compute == null) continue;
            compute.hideFlags = HideFlags.HideAndDontSave;
            Computes[compute.name] = compute;
        }
        triangle = new Mesh { name = "MiSide PPv2 fullscreen triangle", hideFlags = HideFlags.HideAndDontSave };
        triangle.vertices = new[] { new Vector3(-1, -1, 0), new Vector3(-1, 3, 0), new Vector3(3, -1, 0) };
        triangle.triangles = new[] { 0, 1, 2 };
        triangle.UploadMeshData(false);
        curves = new Texture2D(128, 2, TextureFormat.RGBAHalf, false, true) { name = "MiSide neutral grading curves", hideFlags = HideFlags.HideAndDontSave, filterMode = FilterMode.Bilinear, wrapMode = TextureWrapMode.Clamp, anisoLevel = 0 };
        var colors = new Color[256];
        for (int i = 0; i < 128; ++i)
        {
            colors[i] = new Color(.5f, .5f, .5f, .5f);
            float t = i / 128f; colors[128 + i] = new Color(t, t, t, t);
        }
        curves.SetPixels(colors); curves.Apply(false, false);
        lut = new RenderTexture(1024, 32, 0, RenderTextureFormat.ARGBHalf, RenderTextureReadWrite.Linear) { name = "MiSide Mila LDR LUT", hideFlags = HideFlags.HideAndDontSave, filterMode = FilterMode.Bilinear, wrapMode = TextureWrapMode.Clamp, anisoLevel = 0 };
        lut.Create();
        for (int i = 0; i < 16; ++i) { Down[i] = Shader.PropertyToID("_MiSideBloomDown" + i); Up[i] = Shader.PropertyToID("_MiSideBloomUp" + i); }
        var init = new CommandBuffer { name = "MiSide Mila native LUT" };
        BakeLut(init); Graphics.ExecuteCommandBuffer(init); init.Release();
        Log?.Invoke("Original MiSide PPv2 Bloom/Uber/Lut2DBaker/Sobel loaded; Mila Bloom=5 threshold=1.2 knee=.4 diffusion=7; CG only lift; Gamma host/source.");
    }

    private static void BakeLut(CommandBuffer cb)
    {
        cb.SetGlobalVector("_Lut2D_Params", new Vector4(32, .5f / 1024, .5f / 32, 32f / 31));
        cb.SetGlobalVector("_ColorBalance", Vector4.one);
        cb.SetGlobalColor("_ColorFilter", Color.white);
        cb.SetGlobalVector("_HueSatCon", new Vector4(0, 1, 1, 0));
        cb.SetGlobalVector("_ChannelMixerRed", new Vector4(1, 0, 0, 0));
        cb.SetGlobalVector("_ChannelMixerGreen", new Vector4(0, 1, 0, 0));
        cb.SetGlobalVector("_ChannelMixerBlue", new Vector4(0, 0, 1, 0));
        var lift = new Vector3(.9729065895f, .9730942249f, 1);
        float lum = lift.x * .2126f + lift.y * .7152f + lift.z * .0722f;
        cb.SetGlobalVector("_Lift", new Vector4(lift.x - lum, lift.y - lum, lift.z - lum, 0));
        cb.SetGlobalVector("_InvGamma", Vector4.one); cb.SetGlobalVector("_Gain", Vector4.one);
        cb.SetGlobalFloat("_Brightness", 1); cb.SetGlobalTexture("_Curves", curves);
        Draw(cb, new RenderTargetIdentifier(BuiltinRenderTextureType.None), new RenderTargetIdentifier(lut), Materials["Hidden/PostProcessing/Lut2DBaker"], 0, 1024, 32);
    }

    private static void Draw(CommandBuffer cb, RenderTargetIdentifier source, RenderTargetIdentifier destination, Material material, int pass, int width, int height)
    {
        cb.SetGlobalFloat("_RenderViewportScaleFactor", 1);
        cb.SetGlobalTexture("_MainTex", source);
        cb.SetGlobalVector("_MainTex_TexelSize", new Vector4(1f / width, 1f / height, width, height));
        cb.SetRenderTarget(destination);
        cb.DrawMesh(triangle, Matrix4x4.identity, material, 0, pass);
    }

    // Shared by runtime and GPU validation. Original PPv2 materials have no
    // Properties block; command-buffer globals bind uniforms deterministically.
    internal static void Build(CommandBuffer cb, RenderTargetIdentifier source, RenderTargetIdentifier target, int width, int height, bool outlines)
    {
        Initialize();
        cb.GetTemporaryRT(Frame, width, height, 0, FilterMode.Bilinear, RenderTextureFormat.ARGBHalf, RenderTextureReadWrite.Linear);
        cb.Blit(source, new RenderTargetIdentifier(Frame));
        int working = Frame;
        if (outlines)
        {
            // Native Sobel is BeforeStack in MiSide: outlines feed Bloom and
            // grading, so their black edges receive the same color treatment.
            cb.GetTemporaryRT(Composite, width, height, 0, FilterMode.Bilinear, RenderTextureFormat.ARGBHalf, RenderTextureReadWrite.Linear);
            cb.SetGlobalFloat("_OutlineThickness", .5f);
            cb.SetGlobalFloat("_OutlineDepthMultiplier", 1); cb.SetGlobalFloat("_OutlineDepthBias", .6f);
            cb.SetGlobalFloat("_OutlineNormalMultiplier", 1); cb.SetGlobalFloat("_OutlineNormalBias", 10);
            cb.SetGlobalColor("_OutlineColor", Color.black);
            cb.SetGlobalFloat("_OutlineDensity", 0);
            cb.SetGlobalTexture("_OcclusionDepthMap", Texture2D.whiteTexture);
            Draw(cb, new RenderTargetIdentifier(Frame), new RenderTargetIdentifier(Composite), Materials["Aihasto/SobelOutlineCg"], 0, width, height);
            working = Composite;
        }
        cb.SetGlobalTexture("_AutoExposureTex", Texture2D.whiteTexture);
        float threshold = Mathf.GammaToLinearSpace(1.2f), knee = threshold * .4f + 1e-5f;
        cb.SetGlobalVector("_Threshold", new Vector4(threshold, threshold - knee, knee * 2, .25f / knee));
        cb.SetGlobalVector("_Params", new Vector4(65472, 0, 0, 0));
        int tw = Mathf.Max(1, width / 2), th = Mathf.Max(1, height / 2);
        float logs = Mathf.Log(Mathf.Max(tw, th), 2) - 3;
        int logi = Mathf.FloorToInt(logs), iterations = Mathf.Clamp(logi, 1, 16);
        float sampleScale = .5f + logs - logi;
        cb.SetGlobalFloat("_SampleScale", sampleScale);
        int last = working, sw = width, sh = height;
        var widths = new int[iterations]; var heights = new int[iterations];
        var bloom = Materials["Hidden/PostProcessing/Bloom"];
        for (int i = 0; i < iterations; ++i)
        {
            widths[i] = tw; heights[i] = th;
            cb.GetTemporaryRT(Down[i], tw, th, 0, FilterMode.Bilinear, RenderTextureFormat.ARGBHalf, RenderTextureReadWrite.Linear);
            cb.GetTemporaryRT(Up[i], tw, th, 0, FilterMode.Bilinear, RenderTextureFormat.ARGBHalf, RenderTextureReadWrite.Linear);
            Draw(cb, new RenderTargetIdentifier(last), new RenderTargetIdentifier(Down[i]), bloom, i == 0 ? 0 : 2, sw, sh);
            last = Down[i]; sw = tw; sh = th; tw = Mathf.Max(1, tw / 2); th = Mathf.Max(1, th / 2);
        }
        for (int i = iterations - 2; i >= 0; --i)
        {
            cb.SetGlobalTexture("_BloomTex", new RenderTargetIdentifier(Down[i]));
            Draw(cb, new RenderTargetIdentifier(last), new RenderTargetIdentifier(Up[i]), bloom, 4, sw, sh);
            last = Up[i]; sw = widths[i]; sh = heights[i];
        }
        cb.SetGlobalTexture("_BloomTex", new RenderTargetIdentifier(last));
        cb.SetGlobalVector("_BloomTex_TexelSize", new Vector4(1f / sw, 1f / sh, sw, sh));
        cb.SetGlobalVector("_Bloom_Settings", new Vector4(sampleScale, Mathf.Pow(2, .5f) - 1, 0, iterations));
        cb.SetGlobalColor("_Bloom_Color", Color.white);
        cb.SetGlobalTexture("_Bloom_DirtTex", Texture2D.blackTexture);
        cb.SetGlobalVector("_Bloom_DirtTileOffset", new Vector4(1, 1, 0, 0));
        cb.SetGlobalTexture("_Lut2D", lut);
        cb.SetGlobalVector("_Lut2D_Params", new Vector4(1f / 1024, 1f / 32, 31, 0));
        cb.SetGlobalVector("_UVTransform", new Vector4(1, -1, 0, 1));
        cb.SetGlobalFloat("_LumaInAlpha", 0);
        var uber = Materials["Hidden/PostProcessing/Uber"];
        uber.EnableKeyword("BLOOM"); uber.EnableKeyword("COLOR_GRADING_LDR_2D");
        Draw(cb, new RenderTargetIdentifier(working), target, uber, 0, width, height);
        if (outlines) cb.ReleaseTemporaryRT(Composite);
        for (int i = 0; i < iterations; ++i) { cb.ReleaseTemporaryRT(Down[i]); cb.ReleaseTemporaryRT(Up[i]); }
        cb.ReleaseTemporaryRT(Frame);
    }

    internal static void EnsureCameraAttached(Camera camera)
    {
        if (camera == null || !camera.enabled || !camera.gameObject.activeInHierarchy ||
            camera.cameraType != CameraType.Game || camera.targetTexture != null || camera.cullingMask == 0 ||
            (camera.clearFlags != CameraClearFlags.Skybox && camera.clearFlags != CameraClearFlags.SolidColor))
            return;
        int id = camera.GetInstanceID();
        int width = Mathf.Max(4, camera.pixelWidth), height = Mathf.Max(4, camera.pixelHeight);
        if (Cameras.TryGetValue(id, out var old) && old.Width == width && old.Height == height)
            return;
        Scan();
    }

    internal static void Scan()
    {
        Initialize();
        var active = new HashSet<int>();
        foreach (var camera in Camera.allCameras)
        {
            if (camera == null || !camera.enabled || !camera.gameObject.activeInHierarchy || camera.cameraType != CameraType.Game || camera.targetTexture != null || camera.cullingMask == 0 || (camera.clearFlags != CameraClearFlags.Skybox && camera.clearFlags != CameraClearFlags.SolidColor)) continue;
#if !UNITY_EDITOR
            foreach (var obj in camera.gameObject.GetComponents(Il2CppType.Of<PostProcessingBehaviour>()))
            {
                var native = obj.TryCast<PostProcessingBehaviour>();
                if (native == null || native.profile == null) continue;
                var profile = native.profile;
                profile.bloom.enabled = false; profile.colorGrading.enabled = false; profile.eyeAdaptation.enabled = false;
                profile.userLut.enabled = false; profile.vignette.enabled = false;
                profile.depthOfField.enabled = false; profile.motionBlur.enabled = false;
                profile.chromaticAberration.enabled = false; profile.grain.enabled = false;
                profile.fog.enabled = false;
            }
#endif
            int id = camera.GetInstanceID(); active.Add(id);
            int width = Mathf.Max(4, camera.pixelWidth), height = Mathf.Max(4, camera.pixelHeight);
            if (Cameras.TryGetValue(id, out var old))
            { if (old.Width == width && old.Height == height) continue; Detach(old); Cameras.Remove(id); }
            var originalPath = camera.renderingPath; bool originalHDR = camera.allowHDR; var originalDepth = camera.depthTextureMode;
            camera.renderingPath = RenderingPath.Forward; camera.allowHDR = true;
            // MiSide's Sobel samples deferred normals; on a Forward camera only
            // its depth edges are valid. Supplying Depth guarantees depth edges.
            camera.depthTextureMode |= DepthTextureMode.Depth;
            var cb = new CommandBuffer { name = "MiSide Mila original postprocessing" };
            var frame = new RenderTargetIdentifier(BuiltinRenderTextureType.CameraTarget);
            Build(cb, frame, frame, width, height, true);
            camera.AddCommandBuffer(CameraEvent.BeforeImageEffects, cb);
            Cameras[id] = new PassState { Camera = camera, Buffer = cb, Width = width, Height = height, OriginalPath = originalPath, OriginalHDR = originalHDR, OriginalDepth = originalDepth };
            Log?.Invoke("Original MiSide post attached camera=" + camera.name + " " + width + "x" + height);
        }
        var removed = new List<int>();
        foreach (var pair in Cameras) if (!active.Contains(pair.Key)) { Detach(pair.Value); removed.Add(pair.Key); }
        foreach (int id in removed) Cameras.Remove(id);
    }

    private static void Detach(PassState state)
    {
        if (state.Camera != null)
        {
            state.Camera.RemoveCommandBuffer(CameraEvent.BeforeImageEffects, state.Buffer);
            state.Camera.renderingPath = state.OriginalPath; state.Camera.allowHDR = state.OriginalHDR; state.Camera.depthTextureMode = state.OriginalDepth;
        }
        state.Buffer.Release();
    }
    internal static string Report() { return "originalMiSideCompositorCameras=" + Cameras.Count; }
    internal static Material MaterialByName(string name) { Initialize(); return Materials[name]; }
    internal static ComputeShader Compute(string name) { Initialize(); return Computes[name]; }
    internal static ComputeShader ComputeByName(string name) { return Compute(name); }
    internal static void Release()
    {
        foreach (var state in Cameras.Values) Detach(state); Cameras.Clear();
        foreach (var material in Materials.Values) if (material != null) DestroyOwned(material); Materials.Clear(); Computes.Clear();
        if (triangle != null) DestroyOwned(triangle);
        if (curves != null) DestroyOwned(curves);
        if (lut != null) { lut.Release(); DestroyOwned(lut); }
#if UNITY_EDITOR
        if (bundle != null) ((AssetBundle)bundle).Unload(false);
#else
        if (bundle != null) AssetBundle.Unload_Injected(bundle.m_CachedPtr, false);
#endif
        bundle = null;
    }
    private static void DestroyOwned(UnityEngine.Object value)
    {
#if UNITY_EDITOR
        UnityEngine.Object.DestroyImmediate(value);
#else
        UnityEngine.Object.Destroy(value);
#endif
    }
}
