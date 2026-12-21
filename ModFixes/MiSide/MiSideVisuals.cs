using System;
using System.Collections.Generic;
using System.IO;
using BepInEx;
using BepInEx.Unity.IL2CPP;
using HarmonyLib;
using Il2CppInterop.Runtime;
using UnityEngine;
using UnityEngine.PostProcessing;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;

[BepInPlugin("com.citlali.misidevisuals", "MiSide Mila Visuals", "1.0.0")]
public sealed class MiSideVisualsPlugin : BasePlugin
{
    private static Harmony hitLookHarmony;
    private static Camera.CameraCallback cameraPreCull;
    private static Camera.CameraCallback cameraPostRender;

    public override void Load()
    {
        MiSideVisuals.Logger = Log;
        // Wire all static Log callbacks ONCE here (zero per-frame lambda allocations!)
        Action<string> sharedLog = message => Log.LogInfo("[MiSide] " + message);
        CitlaliAnimExtras.Log = sharedLog;
        SpeedrunUtilities.Log = sharedLog;
        MiSideMusic.Log = sharedLog;
        MiSideUIExtras.Log = sharedLog;
        Granny3Slendrina.Log = sharedLog;
        MiSideAchievements.Log = sharedLog;
        MiSideBadEnding.Log = sharedLog;
        MiSideGoodEnding.Log = sharedLog;
        MiSideCooking.Log = sharedLog;
        MiSideWineCup.Log = sharedLog;
        MiSideLivingRoomTV.Log = sharedLog;
        MiSideArcheryTarget.Log = sharedLog;
        MiSideFemboyTrap.Log = sharedLog;
        MiSideDoorBarricade.Log = sharedLog;
        MiSideSparklePlush.Log = sharedLog;
        MiSideMenuHuTao.Log = sharedLog;
        MiSideOroronHologram.Log = sharedLog;
        MiSideIdleCircle.Log = sharedLog;
        MiSideEnvironment.Log = sharedLog;
        MiSideItemPresets.Log = sharedLog;
        MiSideDoorAndCellar.Log = sharedLog;
        MiSideBeds.Log = sharedLog;
        MiSidePictureFrames.Log = sharedLog;
        MiSideFonts.Log = sharedLog;
        MiSidePostProcessing.Log = sharedLog;
        MiSideAmbientOcclusion.Log = sharedLog;
        MiSideThemeLock.Log = sharedLog;
        MiSideThemeLock.ForceDefaultThemePrefs();
        MiSideThemeLock.InstallPatches();
        CitlaliModTuning.Install(sharedLog);
        try
        {
            cameraPreCull = DelegateSupport.ConvertDelegate<Camera.CameraCallback>(new Action<Camera>(BeforeCameraRender));
            cameraPostRender = DelegateSupport.ConvertDelegate<Camera.CameraCallback>(new Action<Camera>(AfterCameraRender));
            Camera.onPostRender += cameraPostRender;
            Camera.onPreCull += cameraPreCull;
            hitLookHarmony = new Harmony("com.citlali.misidevisuals.hitlook");
            hitLookHarmony.PatchAll();
            Log.LogInfo("[MiSide] Installed shorter hit retreat and 0.6-second ragdoll handoff using native RaycastAll.");
        }
        catch (Exception exception)
        {
            hitLookHarmony?.UnpatchSelf();
            if (cameraPreCull != null) Camera.onPreCull -= cameraPreCull;
            if (cameraPostRender != null) Camera.onPostRender -= cameraPostRender;
            Log.LogWarning("[MiSide] Could not install temporary hit-camera look: " + exception.Message);
        }
        AddComponent<MiSideVisuals>();
    }

    private static void BeforeCameraRender(Camera camera)
    {
        try
        {
            // Guarantee EVERY gameplay/menu camera has MiSide Sobel outlines, Bloom/grading, and MSVO
            // attached BEFORE its very first rendered frame (zero delay when waking up or switching to Yandere)!
            if (MiSideVisuals.Instance != null)
                MiSideVisuals.Instance.EnsureSceneReadyBeforeRender(camera);
            CitlaliAnimExtras.BeforeCameraRender(camera);
        }
        catch (Exception exception)
        {
            CitlaliAnimExtras.AfterCameraRender(camera);
            MiSideVisuals.Logger?.LogWarning("[MiSide] Temporary camera look failed: " + exception.Message);
        }
    }

    private static void AfterCameraRender(Camera camera)
    {
        try { CitlaliAnimExtras.AfterCameraRender(camera); }
        catch (Exception exception) { MiSideVisuals.Logger?.LogWarning("[MiSide] Camera pose restoration failed: " + exception.Message); }
    }
}

public sealed class MiSideVisuals : MonoBehaviour
{
    internal static BepInEx.Logging.ManualLogSource Logger;
    internal static MiSideVisuals Instance;
    private static readonly Dictionary<string, Material> SharedTemplates = new Dictionary<string, Material>(StringComparer.OrdinalIgnoreCase);
    private UnityEngine.Object shaderBundle;
    private readonly Dictionary<string, Material> templates = SharedTemplates;
    private readonly Dictionary<int, Material> converted = new Dictionary<int, Material>();
    private readonly Dictionary<int, Material> sleeperBodyMaterials = new Dictionary<int, Material>();
    private readonly Dictionary<int, Material[]> convertedRenderers = new Dictionary<int, Material[]>();
    private float nextScan, nextLoad;
    private int sceneHandle = int.MinValue;
    private int sceneScanCount;
    private bool sceneReported;
    private bool warned;
    public MiSideVisuals(IntPtr pointer) : base(pointer) { }

    private void LoadAssets()
    {
        string path = Path.Combine(Paths.PluginPath, "CitlaliMod", "miside-original-shader.bundle");
        shaderBundle = NativeAssets.Load(path);
        foreach (var obj in NativeAssets.All<Material>(shaderBundle))
        {
            var mat = obj.TryCast<Material>();
            if (mat == null || mat.shader == null || !mat.shader.isSupported) continue;
            mat.hideFlags = HideFlags.HideAndDontSave;
            mat.shader.hideFlags = HideFlags.HideAndDontSave;
            string name = mat.name.ToLowerInvariant();
            if (name == "body" || name == "cloth" || name == "face" || name == "hairs" || name == "hair") templates[name == "hairs" ? "hair" : name] = mat;
            Logger.LogInfo("[MiSide] Native material=" + mat.name + "; shader=" + mat.shader.name + "; passes=" + mat.passCount + "; supported=" + mat.shader.isSupported);
        }
        foreach (var key in new[] { "body", "cloth", "face", "hair" })
            if (!templates.ContainsKey(key)) throw new InvalidOperationException("Missing native Mila template " + key);
        Logger.LogInfo("[MiSide] Loaded four original Mila material presets; source Unity2021.3.35f1, RealToon v5.");
    }

    internal static bool HasCitlaliShadingTemplates { get { return SharedTemplates.Count == 4; } }

    internal static Material CloneCitlaliShadingMaterial(string kind, Texture2D mainTex, string matName, float outlineMult = 0.5f)
    {
        if (!SharedTemplates.TryGetValue(kind, out var tpl) || tpl == null)
            return null;
        var mat = new Material(tpl);
        mat.name = matName;
        if (mat.HasProperty("_OutlineWidth"))
            mat.SetFloat("_OutlineWidth", mat.GetFloat("_OutlineWidth") * outlineMult);
        if (mainTex != null && mat.HasProperty("_MainTex"))
            mat.SetTexture("_MainTex", mainTex);
        mat.hideFlags = HideFlags.HideAndDontSave;
        return mat;
    }

    internal void ApplyMaterials()
    {
        // Granny defaults to 2-bone skinning across all quality levels, which drops the 3rd
        // bone influence on Citlali's bent right knee (v=806) and causes a protruding spike.
        if (QualitySettings.skinWeights != SkinWeights.FourBones)
            QualitySettings.skinWeights = SkinWeights.FourBones;
        // Granny's Low quality preset sets globalTextureMipmapLimit=2 (1/4 texture resolution)
        // and disables anisotropic filtering. Use Enable (NEVER ForceEnable, which forces
        // anisotropic filtering onto MiSidePostProcessing's 1024x32 2D LUT and causes red/cyan banding!).
        if (QualitySettings.globalTextureMipmapLimit != 0)
            QualitySettings.globalTextureMipmapLimit = 0;
        if (QualitySettings.anisotropicFiltering != AnisotropicFiltering.Enable)
            QualitySettings.anisotropicFiltering = AnisotropicFiltering.Enable;

        int count = 0;
        foreach (var renderer in UnityEngine.Object.FindObjectsOfType<SkinnedMeshRenderer>())
        {
            if (renderer.transform.parent == null || !renderer.transform.parent.name.StartsWith("Citlali_", StringComparison.Ordinal)) continue;
            if (renderer.quality != SkinQuality.Bone4) renderer.quality = SkinQuality.Bone4;
            var anchor = renderer.transform.parent.parent;
            bool sleepingBody = renderer.name == "Body" && anchor != null &&
                (anchor.name == "GrannySleepAnchor" || anchor.name == "CitlaliKnockoutSleepAnchor");
            var materialCache = sleepingBody ? sleeperBodyMaterials : converted;
            var materials = renderer.sharedMaterials;
            bool changed = false;
            var originals = new Material[materials.Length];
            for (int i = 0; i < materials.Length; ++i)
            {
                var source = materials[i];
                if (source == null || source.name.StartsWith("MiSide_Citlali_", StringComparison.Ordinal) || !source.name.StartsWith("Citlali_", StringComparison.Ordinal)) continue;
                if (!materialCache.TryGetValue(source.GetInstanceID(), out var material))
                {
                    string name = source.name.ToLowerInvariant();
                    string kind = name.Contains("face") || name.Contains("eye") || name.Contains("brow") ? "face" : name.Contains("hair") ? "hair" : name.Contains("body") ? "body" : "cloth";
                    material = new Material(templates[kind]);
                    material.name = "MiSide_" + source.name;
                    // User request: outline is too thick; halve the native RealToon outline width.
                    if (material.HasProperty("_OutlineWidth")) material.SetFloat("_OutlineWidth", material.GetFloat("_OutlineWidth") * .5f);
                    // Render both faces ONLY on Citlali's single-sided character outfit/hair/body meshes
                    // (never touch GhostCloth pillow or external props!) so inner coat/skirt tails are never black.
                    if (kind != "face" && !name.Contains("ghost") && material.HasProperty("_DoubleSided"))
                        material.SetFloat("_DoubleSided", 0f);
                    if (sleepingBody && material.HasProperty("_VertexColorBlueAffectOutlineWitdh"))
                        material.SetFloat("_VertexColorBlueAffectOutlineWitdh", 1f);
                    material.hideFlags = HideFlags.HideAndDontSave;
                    material.SetTexture("_MainTex", source.GetTexture("_MainTex"));
                    material.SetTextureScale("_MainTex", source.GetTextureScale("_MainTex"));
                    material.SetTextureOffset("_MainTex", source.GetTextureOffset("_MainTex"));
                    materialCache[source.GetInstanceID()] = material;
                    Logger.LogInfo("[MiSide] " + source.name + " -> Mila " + kind + "; texture=" + (material.mainTexture == null ? "missing" : material.mainTexture.name) + "; queue=" + material.renderQueue + "; native opaque depth-writing pass");
                }
                originals[i] = source;
                materials[i] = material; changed = true; count++;
            }
            if (changed)
            {
                convertedRenderers[renderer.GetInstanceID()] = originals;
                renderer.sharedMaterials = materials;
            }
        }
        if (count != 0) Logger.LogInfo("[MiSide] Applied original shading; renderer material slots=" + count);
    }

    private static void KeepForwardAO()
    {
        // RealToon, like the previous shader, renders Forward passes only. The
        // game's deferred AO must read depth/normals to respect the character.
        foreach (var camera in Camera.allCameras)
            foreach (var obj in camera.gameObject.GetComponents(Il2CppType.Of<PostProcessingBehaviour>()))
            {
                var effect = obj.TryCast<PostProcessingBehaviour>();
                if (effect == null || effect.profile == null || effect.profile.ambientOcclusion == null) continue;
                var model = effect.profile.ambientOcclusion;
                var settings = model.settings;
                if (!settings.forceForwardCompatibility) { settings.forceForwardCompatibility = true; model.settings = settings; }
            }
    }

    private readonly HashSet<string> stepErrors = new HashSet<string>();

    private void RunStep(string name, Action action)
    {
        try
        {
            action();
            stepErrors.Remove(name);
        }
        catch (Exception exception)
        {
            if (stepErrors.Add(name)) Logger.LogError("[MiSide] [" + name + "] " + exception);
        }
    }

    public void Awake()
    {
        Instance = this;
        useGUILayout = false; // only GUI.* is used, so skip IMGUI's extra layout pass
        try
        {
            if (templates.Count != 4) LoadAssets();
        }
        catch (Exception ex) { Logger?.LogWarning("[MiSide] Awake LoadAssets deferred: " + ex.Message); }
    }

    internal void EnsureSceneReadyBeforeRender(Camera camera)
    {
        if (camera == null || camera.cameraType != CameraType.Game || camera.targetTexture != null) return;
        var scene = SceneManager.GetActiveScene();
        if (!scene.IsValid() || !scene.isLoaded || scene.name == "SplashScreen") return;

        // If a brand-new scene just loaded and Update() hasn't even fired frame 0 yet,
        // run the full lighting, environment, materials, and outline setup synchronously BEFORE the first frame renders!
        if (scene.handle != sceneHandle)
        {
            RunFullScenePass(scene);
        }
        else
        {
            // O(1) zero-cost check: if a new camera just activated (e.g. PlayerEyes -> gameplay Camera after bed animation),
            // attach Sobel outlines, PPv2, MSVO, and verify lighting BEFORE that camera renders its very first frame!
            RunStep("PreCullPost", () => MiSidePostProcessing.EnsureCameraAttached(camera));
            RunStep("PreCullAO", () => MiSideAmbientOcclusion.EnsureCameraAttached(camera));
        }
    }

    private void RunFullScenePass(Scene scene)
    {
        if (templates.Count != 4)
        {
            LoadAssets();
        }
        if (scene.handle != sceneHandle)
        {
            ReleaseConvertedMaterials();
            sceneHandle = scene.handle;
            sceneScanCount = 0;
            sceneReported = false;
            Logger.LogInfo("[MiSide] Scene=" + scene.name);
        }
        sceneScanCount++;
        nextScan = Time.unscaledTime + (sceneScanCount == 1 ? 0.5f : sceneScanCount == 2 ? 1.5f : 5.0f);

        RunStep("CitlaliMaterials", ApplyMaterials);
        RunStep("ForwardAO", KeepForwardAO);
        RunStep("ThemeLock", MiSideThemeLock.Scan);
        RunStep("HandheldLighting", HandheldLighting.Scan);
        RunStep("Achievements", MiSideAchievements.Scan);
        RunStep("Environment", MiSideEnvironment.Scan);
        RunStep("OroronHologram", MiSideOroronHologram.Scan);
        RunStep("SparklePlush", MiSideSparklePlush.Scan);
        RunStep("Beds", MiSideBeds.Scan);
        RunStep("Lighting", MiSideLighting.ApplyScene);
        RunStep("DoorAlarmLamps", MiSideDoorAndCellar.TickAlarmLamps);
        RunStep("PictureFrames", MiSidePictureFrames.Scan);
        RunStep("Music", MiSideMusic.Scan);
        RunStep("UIExtras", MiSideUIExtras.Scan);
        RunStep("MiSideFonts", MiSideFonts.Scan);
        RunStep("PostProcessing", MiSidePostProcessing.Scan);
        RunStep("AmbientOcclusion", MiSideAmbientOcclusion.Scan);

        if (!sceneReported && sceneScanCount >= 2)
        {
            sceneReported = true;
            Logger.LogInfo("[MiSide] Native material instances=" + converted.Count + "; " + MiSideThemeLock.Report() + "; " + HandheldLighting.Report() + "; " + MiSideLighting.Report() + "; " + MiSidePictureFrames.Report() + "; " + MiSideMusic.Report() + "; " + MiSidePostProcessing.Report() + "; " + MiSideAmbientOcclusion.Report() + "; " + MiSideEnvironment.Report() + "; " + MiSideBeds.Report());
        }
    }

    public void Update()
    {
        Instance = this;
        RunStep("CitlaliExtrasUpdate", CitlaliAnimExtras.Update);
        RunStep("BadEndingUpdate", MiSideBadEnding.Update);
        RunStep("GoodEndingUpdate", MiSideGoodEnding.Update);
        RunStep("SpeedrunUtilitiesUpdate", SpeedrunUtilities.Update);
        RunStep("MusicUpdate", MiSideMusic.Update);
        RunStep("UIExtrasUpdate", MiSideUIExtras.Update);
        RunStep("Granny3SlendrinaUpdate", Granny3Slendrina.Update);
        RunStep("AchievementsUpdate", MiSideAchievements.Update);
        RunStep("MenuHuTaoUpdate", MiSideMenuHuTao.Update);
        RunStep("IdleCircleUpdate", MiSideIdleCircle.Update);
        RunStep("SparklePlushUpdate", MiSideSparklePlush.Update);
        RunStep("BottomCaptionStack", MiSideUIExtras.StackActiveBottomCaptions);
        RunStep("WineBottleDropUpdate", MiSideEnvironment.TickWineBottleDropNoise);
        RunStep("UniversalItemDropUpdate", MiSideEnvironment.TickUniversalDroppedItemNoise);
        RunStep("DoorAlarmLamps", MiSideDoorAndCellar.TickAlarmLamps);
        RunStep("ItemPresetsCatchup", () =>
        {
            if (MiSideEnvironment.IsPresetsReady)
                MiSideItemPresets.TryApply(SceneManager.GetActiveScene().handle);
            MiSideItemPresets.Tick(SceneManager.GetActiveScene().handle);
        });
        try
        {
            if (templates.Count != 4)
            {
                if (Time.unscaledTime < nextLoad) return;
                nextLoad = Time.unscaledTime + 5;
                LoadAssets();
            }
            var scene = SceneManager.GetActiveScene();
            if (scene.handle != sceneHandle || Time.unscaledTime >= nextScan)
            {
                RunFullScenePass(scene);
            }
            warned = false;
        }
        catch (Exception exception)
        {
            if (!warned) Logger.LogError("[MiSide] " + exception);
            warned = true;
        }
    }

    private void ReleaseConvertedMaterials()
    {
        foreach (var renderer in UnityEngine.Object.FindObjectsOfType<Renderer>())
        {
            if (renderer == null || !convertedRenderers.TryGetValue(renderer.GetInstanceID(), out var originals)) continue;
            var current = renderer.sharedMaterials;
            if (current.Length != originals.Length) continue;
            bool changed = false;
            for (int i = 0; i < current.Length; i++)
                if (current[i] != null && current[i].name.StartsWith("MiSide_Citlali_", StringComparison.Ordinal))
                { current[i] = originals[i]; changed = true; }
            if (changed) renderer.sharedMaterials = current;
        }
        convertedRenderers.Clear();
        foreach (var material in converted.Values)
            if (material != null) UnityEngine.Object.Destroy(material);
        converted.Clear();
        foreach (var material in sleeperBodyMaterials.Values)
            if (material != null) UnityEngine.Object.Destroy(material);
        sleeperBodyMaterials.Clear();
    }

    public void LateUpdate()
    {
        RunStep("CitlaliExtras", () =>
        {
            CitlaliAnimExtras.Log = message => Logger.LogInfo("[MiSide] " + message);
            CitlaliAnimExtras.LateUpdate();
        });
        MiSideThemeLock.Tick();
        HandheldLighting.Tick();
        MiSideLighting.Tick();
        MiSideCooking.LateUpdateHeldPlate();
        MiSideWineCup.LateUpdateHeldCup();
        SpeedrunUtilities.LateUpdate();
        RunStep("Granny3SlendrinaLateUpdate", Granny3Slendrina.LateUpdate);
    }

    public void OnGUI()
    {
        RunStep("SpeedrunUtilitiesGUI", SpeedrunUtilities.OnGUI);
    }

    public void OnDestroy()
    {
        SpeedrunUtilities.Release();
        MiSideBadEnding.Release();
        MiSideGoodEnding.Release();
        Granny3Slendrina.Release();
        MiSideAchievements.Release();
        MiSideUIExtras.Release();
        MiSideFonts.Release();
        MiSideMusic.Release();
        MiSidePictureFrames.Release();
        CitlaliAnimExtras.ReleaseHitCameraLook();
        ReleaseConvertedMaterials();
        MiSideLighting.Release();
        MiSideMenuHuTao.Release();
        MiSideOroronHologram.Release();
        MiSideIdleCircle.Release();
        MiSideSparklePlush.Release();
        MiSideEnvironment.Release();
        MiSideBeds.Release();
        MiSideAmbientOcclusion.Release();
        MiSidePostProcessing.Release();
        MiSideThemeLock.Release();
        if (shaderBundle != null) AssetBundle.Unload_Injected(shaderBundle.m_CachedPtr, false);
    }
}

