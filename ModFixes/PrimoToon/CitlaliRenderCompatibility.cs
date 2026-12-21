using System;
using System.Collections.Generic;
using BepInEx;
using BepInEx.Unity.IL2CPP;
using Il2CppInterop.Runtime;
using UnityEngine;
using UnityEngine.PostProcessing;

[BepInPlugin("com.citlali.rendercompatibility", "Citlali Render Compatibility", "1.0.0")]
public sealed class CitlaliRenderCompatibilityPlugin : BasePlugin
{
    public override void Load()
    {
        CitlaliRenderCompatibility.Logger = Log;
        AddComponent<CitlaliRenderCompatibility>();
    }
}

public sealed class CitlaliRenderCompatibility : MonoBehaviour
{
    internal static BepInEx.Logging.ManualLogSource Logger;
    private readonly Dictionary<int, PostProcessingProfile> ownedProfiles = new Dictionary<int, PostProcessingProfile>();
    private float nextCheck;
    private bool warned;

    public CitlaliRenderCompatibility(IntPtr pointer) : base(pointer) { }

    private static string ObjectPath(Transform transform)
    {
        string path = transform.name;
        while (transform.parent != null)
        {
            transform = transform.parent;
            path = transform.name + "/" + path;
        }
        return path;
    }

    private static int ActiveCitlaliLayers()
    {
        int layers = 0;
        foreach (var renderer in UnityEngine.Object.FindObjectsOfType<SkinnedMeshRenderer>())
        {
            if (!renderer.enabled || !renderer.gameObject.activeInHierarchy) continue;
            foreach (var material in renderer.sharedMaterials)
            {
                if (material == null ||
                    !(material.name.StartsWith("Citlali_", StringComparison.Ordinal) || material.name.StartsWith("MiSide_Citlali_", StringComparison.Ordinal)) ||
                    material.shader == null ||
                    !(material.shader.name == ".festivity/PrimoToon" || material.shader.name == "RealToon/Version 5/Default/Default")) continue;
                layers |= 1 << renderer.gameObject.layer;
                break;
            }
        }
        return layers;
    }

    public void Update()
    {
        if (Time.unscaledTime < nextCheck) return;
        nextCheck = Time.unscaledTime + 1.0f;
        try
        {
            var requiredProfiles = new HashSet<int>();
            int citlaliLayers = ActiveCitlaliLayers();
            if (citlaliLayers != 0)
            {
                foreach (var camera in Camera.allCameras)
                {
                    if (!camera.enabled || !camera.gameObject.activeInHierarchy || camera.cameraType != CameraType.Game ||
                        camera.actualRenderingPath != RenderingPath.DeferredShading ||
                        (camera.cullingMask & citlaliLayers) == 0) continue;

                    // Native enumeration avoids IL2CPP's generic Component[] wrapper issue.
                    foreach (var component in camera.gameObject.GetComponents(Il2CppType.Of<PostProcessingBehaviour>()))
                    {
                        var postProcessing = component.TryCast<PostProcessingBehaviour>();
                        if (postProcessing == null || !postProcessing.enabled || postProcessing.profile == null) continue;
                        var profile = postProcessing.profile;
                        var ambientOcclusion = profile.ambientOcclusion;
                        if (ambientOcclusion == null || !ambientOcclusion.enabled) continue;
                        var settings = ambientOcclusion.settings;
                        if (settings.intensity <= 0) continue;
                        int id = profile.GetInstanceID();
                        requiredProfiles.Add(id);
                        if (settings.forceForwardCompatibility) continue;

                        // Own only this boolean on the existing runtime profile. Keeping the
                        // profile preserves the game's animated DOF, grading and other effects.
                        // Forward cameras already use the same depth/normals path regardless.
                        ownedProfiles[id] = profile;
                        settings.forceForwardCompatibility = true;
                        ambientOcclusion.settings = settings;
                        Logger.LogInfo("[CitlaliRender] AO forward compatibility False -> True; camera=" +
                            ObjectPath(camera.transform) + "; profile=" + profile.name +
                            "; intensity=" + settings.intensity + "; radius=" + settings.radius);
                    }
                }
            }
            var released = new List<int>();
            foreach (var pair in ownedProfiles)
                if (!requiredProfiles.Contains(pair.Key)) { Restore(pair.Value); released.Add(pair.Key); }
            foreach (int id in released) ownedProfiles.Remove(id);
            warned = false;
        }
        catch (Exception exception)
        {
            if (!warned) Logger.LogWarning("[CitlaliRender] AO compatibility check: " + exception);
            warned = true;
        }
    }

    private static void Restore(PostProcessingProfile profile)
    {
        if (profile == null || profile.ambientOcclusion == null) return;
        var settings = profile.ambientOcclusion.settings;
        if (!settings.forceForwardCompatibility) return;
        settings.forceForwardCompatibility = false;
        profile.ambientOcclusion.settings = settings;
    }

    private void Release()
    {
        foreach (var profile in ownedProfiles.Values)
        {
            try { Restore(profile); }
            catch (Exception exception) { Logger.LogWarning("[CitlaliRender] Restore AO compatibility: " + exception.Message); }
        }
        ownedProfiles.Clear();
    }

    public void OnDisable() { Release(); }
    public void OnDestroy() { Release(); }
}
