using System;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;

public static class BuildOroronHologram
{
    private const string ShaderPath = "Assets/OroronHologram/WhiteHologram.shader";
    private const string MatPath = "Assets/OroronHologram/WhiteHologram.mat";
    private const string SignShaderPath = "Assets/OroronHologram/SignCutout.shader";
    private const string SignMatPath = "Assets/OroronHologram/SignCutout.mat";
    private const string BundleName = "miside-ororon-hologram.bundle";

    public static void Build()
    {
        string outDir = Path.GetFullPath(Path.Combine(Application.dataPath, "../../build"));
        Directory.CreateDirectory(outDir);

        PlayerSettings.SetUseDefaultGraphicsAPIs(BuildTarget.StandaloneWindows64, false);
        PlayerSettings.SetGraphicsAPIs(BuildTarget.StandaloneWindows64, new[] { GraphicsDeviceType.Direct3D11 });
        PlayerSettings.colorSpace = ColorSpace.Gamma;

        AssetDatabase.Refresh(ImportAssetOptions.ForceSynchronousImport);
        var shader = AssetDatabase.LoadAssetAtPath<Shader>(ShaderPath);
        if (shader == null || shader.name != "MiSide/WhiteHologram")
            throw new Exception("Failed to load WhiteHologram.shader");
        var signShader = AssetDatabase.LoadAssetAtPath<Shader>(SignShaderPath);
        if (signShader == null || signShader.name != "MiSide/SignCutout")
            throw new Exception("Failed to load SignCutout.shader");

        var errors = ShaderUtil.GetShaderMessages(shader)
            .Concat(ShaderUtil.GetShaderMessages(signShader))
            .Where(m => m.severity.ToString() == "Error").ToArray();
        if (errors.Length != 0)
            throw new Exception("Shader errors: " + string.Join("; ", errors.Select(e => e.message)));

        AssetDatabase.DeleteAsset(MatPath);
        AssetDatabase.DeleteAsset(SignMatPath);
        AssetDatabase.CreateAsset(new Material(shader), MatPath);
        AssetDatabase.CreateAsset(new Material(signShader), SignMatPath);
        AssetDatabase.SaveAssets();

        var manifest = BuildPipeline.BuildAssetBundles(
            outDir,
            new[] {
                new AssetBundleBuild {
                    assetBundleName = BundleName,
                    assetNames = new[] { ShaderPath, MatPath, SignShaderPath, SignMatPath }
                }
            },
            BuildAssetBundleOptions.ChunkBasedCompression | BuildAssetBundleOptions.ForceRebuildAssetBundle | BuildAssetBundleOptions.StrictMode,
            BuildTarget.StandaloneWindows64);

        if (manifest == null)
            throw new Exception("BuildAssetBundles failed for " + BundleName);

        string srcBundle = Path.Combine(outDir, BundleName);
        string dstBundle = @"F:\Granny\BepInEx\plugins\CitlaliMod\" + BundleName;
        File.Copy(srcBundle, dstBundle, true);
        Debug.Log("ORORON_HOLOGRAM_BUILD_OK " + dstBundle + " bytes=" + new FileInfo(dstBundle).Length);
    }
}
