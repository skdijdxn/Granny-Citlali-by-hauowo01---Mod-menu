using System;
using System.Collections.Generic;
using System.IO;
using BepInEx;
using Il2CppInterop.Runtime;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;

// Applies a true luminous WHITE holographic shader (MiSide/WhiteHologram) to Ororon's character meshes
// (HouseUpdateVind4/Slendrina -> Slendrina3 & Hair ONLY; never ParticleSystemRenderer DustStorm/SteamMobile!).
// Also hosts the compiled MiSide/SignCutout shader template for alpha-cutout DepthNormals-writing signs.
internal static class MiSideOroronHologram
{
    internal static Action<string> Log;

    private static UnityEngine.Object bundle;
    private static Material templateMat;
    private static Material signCutoutTemplate;
    private static bool loadAttempted;
    private static int sceneHandle = int.MinValue;
    private static readonly HashSet<int> AppliedRenderers = new HashSet<int>();
    private static readonly List<Material> CreatedMaterials = new List<Material>();

    internal static bool EnsureLoaded()
    {
        if (templateMat != null && signCutoutTemplate != null) return true;
        if (loadAttempted) return templateMat != null || signCutoutTemplate != null;
        loadAttempted = true;

        string path = Path.Combine(Paths.PluginPath, "CitlaliMod", "miside-ororon-hologram.bundle");
        if (!File.Exists(path))
        {
            Log?.Invoke("[OroronHologram] Missing bundle: " + path);
            return false;
        }
        try
        {
            bundle = NativeAssets.Load(path);
            if (bundle == null)
            {
                Log?.Invoke("[OroronHologram] Failed to load AssetBundle: " + path);
                return false;
            }
            foreach (var obj in NativeAssets.All<Material>(bundle))
            {
                var mat = obj?.TryCast<Material>();
                if (mat == null || mat.shader == null || !mat.shader.isSupported) continue;
                mat.hideFlags = HideFlags.HideAndDontSave;
                mat.shader.hideFlags = HideFlags.HideAndDontSave;
                if (mat.shader.name == "MiSide/WhiteHologram" && templateMat == null)
                {
                    templateMat = mat;
                    Log?.Invoke("[OroronHologram] Loaded shader=" + mat.shader.name + " passes=" + mat.passCount);
                }
                else if (mat.shader.name == "MiSide/SignCutout" && signCutoutTemplate == null)
                {
                    signCutoutTemplate = mat;
                    Log?.Invoke("[OroronHologram] Loaded shader=" + mat.shader.name + " passes=" + mat.passCount);
                }
            }
            foreach (var obj in NativeAssets.All<Shader>(bundle))
            {
                var sh = obj?.TryCast<Shader>();
                if (sh == null || !sh.isSupported) continue;
                sh.hideFlags = HideFlags.HideAndDontSave;
                if (sh.name == "MiSide/WhiteHologram" && templateMat == null)
                    templateMat = new Material(sh) { name = "MiSide_WhiteHologram_Template", hideFlags = HideFlags.HideAndDontSave };
                else if (sh.name == "MiSide/SignCutout" && signCutoutTemplate == null)
                    signCutoutTemplate = new Material(sh) { name = "MiSide_SignCutout_Template", hideFlags = HideFlags.HideAndDontSave };
            }
            return templateMat != null || signCutoutTemplate != null;
        }
        catch (Exception ex)
        {
            Log?.Invoke("[OroronHologram] Load error: " + ex.Message);
            return false;
        }
    }

    internal static Material CreateSignCutoutMaterial(Texture2D signTex, string matName)
    {
        EnsureLoaded();
        if (signCutoutTemplate == null) return null;
        var m = new Material(signCutoutTemplate)
        {
            name = matName,
            hideFlags = HideFlags.HideAndDontSave
        };
        if (m.HasProperty("_MainTex")) m.SetTexture("_MainTex", signTex);
        if (m.HasProperty("_Color")) m.SetColor("_Color", Color.white);
        if (m.HasProperty("_Cutoff")) m.SetFloat("_Cutoff", 0.5f);
        m.renderQueue = 2450;
        return m;
    }

    internal static bool IsOroronTransform(Transform t)
    {
        for (var cur = t; cur != null; cur = cur.parent)
        {
            if (cur.name == "Slendrina" && cur.parent != null && cur.parent.name == "HouseUpdateVind4")
                return true;
            if (cur.name == "Slendrina3" && cur.parent != null && cur.parent.name == "Slendrina")
                return true;
        }
        return false;
    }

    internal static void Scan()
    {
        var scene = SceneManager.GetActiveScene();
        if (!scene.IsValid() || !scene.isLoaded) return;
        if (scene.name == "Menu" || scene.name == "SplashScreen") return;

        if (sceneHandle != scene.handle)
        {
            ClearSceneMaterials();
            sceneHandle = scene.handle;
        }
        if (!EnsureLoaded() || templateMat == null) return;

        Transform ororonRoot = null;
        var allTransforms = Resources.FindObjectsOfTypeAll(Il2CppType.Of<Transform>());
        if (allTransforms != null)
        {
            for (int i = 0; i < allTransforms.Length; i++)
            {
                var t = allTransforms[i]?.TryCast<Transform>();
                if (t == null || t.gameObject == null || t.gameObject.scene.handle != sceneHandle) continue;
                if (t.name == "Slendrina" && t.parent != null && t.parent.name == "HouseUpdateVind4")
                {
                    ororonRoot = t;
                    break;
                }
            }
        }
        if (ororonRoot == null) return;

        // Collect ONLY character MeshRenderer & SkinnedMeshRenderer; disable non-mesh particle fog (DustStorm/SteamMobile)
        // so smoke billboards NEVER obscure Ororon's clean white hologram!
        var charRenderers = new List<Renderer>(4);
        var allRends = ororonRoot.GetComponentsInChildren<Renderer>(true);
        if (allRends != null)
        {
            for (int i = 0; i < allRends.Count; i++)
            {
                var r = allRends[i];
                if (r == null) continue;
                if (r.TryCast<MeshRenderer>() != null || r.TryCast<SkinnedMeshRenderer>() != null)
                    charRenderers.Add(r);
                else if (r.enabled)
                    r.enabled = false;
            }
        }

        int appliedSlots = 0;
        for (int i = 0; i < charRenderers.Count; i++)
        {
            var r = charRenderers[i];
            int rid = r.GetInstanceID();
            var mats = r.sharedMaterials;
            if (mats == null || mats.Length == 0) continue;

            bool needsApply = !AppliedRenderers.Contains(rid);
            if (!needsApply)
            {
                for (int m = 0; m < mats.Length; m++)
                {
                    if (mats[m] == null || mats[m].shader == null || mats[m].shader.name != "MiSide/WhiteHologram")
                    {
                        needsApply = true;
                        break;
                    }
                }
            }
            if (!needsApply) continue;

            var updated = new Material[mats.Length];
            for (int m = 0; m < mats.Length; m++)
            {
                var src = mats[m];
                var holo = new Material(templateMat)
                {
                    name = "MiSide_OroronHologram_" + r.name + "_" + m,
                    hideFlags = HideFlags.HideAndDontSave
                };
                if (src != null && src.HasProperty("_MainTex"))
                {
                    var tex = src.GetTexture("_MainTex");
                    if (tex != null)
                    {
                        holo.SetTexture("_MainTex", tex);
                        holo.SetTextureScale("_MainTex", src.GetTextureScale("_MainTex"));
                        holo.SetTextureOffset("_MainTex", src.GetTextureOffset("_MainTex"));
                    }
                }
                // Crisp pure-white holographic shading with clear facial/outfit detail
                if (holo.HasProperty("_Color")) holo.SetColor("_Color", new Color(0.98f, 0.99f, 1.0f, 0.86f));
                if (holo.HasProperty("_RimColor")) holo.SetColor("_RimColor", Color.white);
                if (holo.HasProperty("_RimPower")) holo.SetFloat("_RimPower", 2.0f);
                if (holo.HasProperty("_RimStrength")) holo.SetFloat("_RimStrength", 1.70f);
                if (holo.HasProperty("_BaseAlpha")) holo.SetFloat("_BaseAlpha", 0.34f);
                if (holo.HasProperty("_ScanFreq")) holo.SetFloat("_ScanFreq", 36.0f);
                if (holo.HasProperty("_ScanSpeed")) holo.SetFloat("_ScanSpeed", 2.4f);
                if (holo.HasProperty("_ScanStrength")) holo.SetFloat("_ScanStrength", 0.22f);
                if (holo.HasProperty("_DetailBlend")) holo.SetFloat("_DetailBlend", 0.62f);
                holo.renderQueue = 3000;
                CreatedMaterials.Add(holo);
                updated[m] = holo;
                appliedSlots++;
            }
            r.sharedMaterials = updated;
            r.shadowCastingMode = ShadowCastingMode.Off;
            r.receiveShadows = false;
            AppliedRenderers.Add(rid);
        }

        if (appliedSlots > 0)
            Log?.Invoke("[OroronHologram] Applied MiSide/WhiteHologram to Ororon character meshes (slots=" + appliedSlots + ", particle fog disabled).");
    }

    private static void ClearSceneMaterials()
    {
        for (int i = 0; i < CreatedMaterials.Count; i++)
            if (CreatedMaterials[i] != null) UnityEngine.Object.Destroy(CreatedMaterials[i]);
        CreatedMaterials.Clear();
        AppliedRenderers.Clear();
    }

    internal static void Release()
    {
        ClearSceneMaterials();
        if (templateMat != null) { UnityEngine.Object.Destroy(templateMat); templateMat = null; }
        if (signCutoutTemplate != null) { UnityEngine.Object.Destroy(signCutoutTemplate); signCutoutTemplate = null; }
        if (bundle != null) { AssetBundle.Unload_Injected(bundle.m_CachedPtr, false); bundle = null; }
        loadAttempted = false;
        sceneHandle = int.MinValue;
    }
}
