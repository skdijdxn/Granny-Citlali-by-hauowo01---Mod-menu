using System;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;

public static class PrimoToonBuild
{
    private const string ShaderPath = "Assets/PrimoToon/PrimoToon.shader";
    private static string Output => Path.GetFullPath(Path.Combine(Application.dataPath, "../../build"));

    public static void TestOriginal()
    {
        Directory.CreateDirectory(Output);
        using (var probe = new LightProbe())
        {
            var a = probe.Direction(new Vector4(1, 2, 3, 1), Vector3.zero);
            var b = probe.Direction(new Vector4(21, 12, -27, 1), new Vector3(20, 10, -30));
            var difference = Vector3.Distance(a, b);
            var report = $"Original GPU light direction: A={a:F6}, translated B={b:F6}, difference={difference:F6}\n";
            report += "Both cases place the point light at the same offset (1,2,3) from the surface.\n";
            if (difference < 0.01f) throw new Exception("Expected original translation regression was not reproduced.");
            report += "RED reproduced: translating the model and point light changes shading direction.\n";
            File.WriteAllText(Path.Combine(Output, "regression-red.txt"), report);
            Debug.Log(report);
        }
    }

    public static void Build()
    {
        Directory.CreateDirectory(Output);
        PlayerSettings.SetUseDefaultGraphicsAPIs(BuildTarget.StandaloneWindows64, false);
        PlayerSettings.SetGraphicsAPIs(BuildTarget.StandaloneWindows64, new[] { GraphicsDeviceType.Direct3D11 });
        // Match Granny's Gamma host. The shader locally restores Linear math.
        PlayerSettings.colorSpace = ColorSpace.Gamma;
        AssetDatabase.Refresh(ImportAssetOptions.ForceSynchronousImport);
        RunColorRegression();
        PrimoToonDepthRegression.Run();
        PrimoToonDeferredRegression.Run();
        PrimoToonLightingRegression.Run();

        using (var probe = new LightProbe())
        {
            var report = "GPU regression checks on " + SystemInfo.graphicsDeviceName + " / " + SystemInfo.graphicsDeviceType + "\n";
            void Check(string name, Vector4 light, Vector3 vertex, Vector3 expected)
            {
                var actual = probe.Direction(light, vertex);
                if (!float.IsFinite(actual.x) || !float.IsFinite(actual.y) || !float.IsFinite(actual.z) ||
                    Vector3.Distance(actual, expected) > 0.002f)
                    throw new Exception($"{name}: actual {actual:F6}, expected {expected:F6}");
                report += $"PASS {name}: {actual:F6}\n";
            }
            var direction = new Vector3(1, 2, 3).normalized;
            Check("point at origin", new Vector4(1, 2, 3, 1), Vector3.zero, direction);
            Check("translated point", new Vector4(21, 12, -27, 1), new Vector3(20, 10, -30), direction);
            Check("directional unaffected by translation", new Vector4(1, 2, 3, 0), new Vector3(20, 10, -30), direction);
            Check("light coincident with vertex", new Vector4(3, 4, 5, 1), new Vector3(3, 4, 5), new Vector3(1, 1, 0).normalized);
            Check("no active light", Vector4.zero, new Vector3(20, 10, -30), new Vector3(1, 1, 0).normalized);
            File.WriteAllText(Path.Combine(Output, "regression-green.txt"), report);
            Debug.Log(report);
        }

        var shader = AssetDatabase.LoadAssetAtPath<Shader>(ShaderPath);
        if (shader == null || shader.name != ".festivity/PrimoToon") throw new Exception("PrimoToon shader import failed.");
        var variants = new ShaderVariantCollection();
        foreach (var fog in new[] { "", "FOG_LINEAR", "FOG_EXP", "FOG_EXP2" })
        foreach (var lighting in new[] { "DIRECTIONAL", "POINT", "SPOT" })
        foreach (var vertexLight in new[] { "", "VERTEXLIGHT_ON" })
        {
            var keys = new[] { fog, lighting, vertexLight }.Where(s => s.Length > 0).ToArray();
            try { variants.Add(new ShaderVariantCollection.ShaderVariant(shader, PassType.ForwardBase, keys)); }
            catch (ArgumentException) { /* fwdbase may omit point/spot-only variants; the regular build still includes valid variants. */ }
        }
        foreach (var fog in new[] { "", "FOG_LINEAR", "FOG_EXP", "FOG_EXP2" })
        foreach (var light in new[] { "DIRECTIONAL", "POINT", "SPOT" })
        foreach (var shadow in new[] { "", "SHADOWS_DEPTH", "SHADOWS_CUBE" })
        {
            if (shadow == "SHADOWS_DEPTH" && light != "SPOT" || shadow == "SHADOWS_CUBE" && light != "POINT") continue;
            var keys = new[] { fog, light, shadow }.Where(s => s.Length > 0).ToArray();
            variants.Add(new ShaderVariantCollection.ShaderVariant(shader, PassType.ForwardAdd, keys));
        }
        foreach (var shadow in new[] { "SHADOWS_DEPTH", "SHADOWS_CUBE" })
            variants.Add(new ShaderVariantCollection.ShaderVariant(shader, PassType.ShadowCaster, new[] { shadow }));
        foreach (var fog in new[] { "", "FOG_LINEAR", "FOG_EXP", "FOG_EXP2" })
        {
            var keys = new[] { fog, "DIRECTIONAL", "SHADOWS_SCREEN" }.Where(s => s.Length > 0).ToArray();
            variants.Add(new ShaderVariantCollection.ShaderVariant(shader, PassType.ForwardBase, keys));
        }
        const string variantsPath = "Assets/PrimoToon/PrimoToonVariants.shadervariants";
        AssetDatabase.DeleteAsset(variantsPath);
        AssetDatabase.CreateAsset(variants, variantsPath);
        AssetDatabase.SaveAssets();
        var manifest = BuildPipeline.BuildAssetBundles(Output, new[] {
            new AssetBundleBuild { assetBundleName = "primotoon.bundle", assetNames = new[] { ShaderPath, variantsPath } }
        }, BuildAssetBundleOptions.ChunkBasedCompression | BuildAssetBundleOptions.ForceRebuildAssetBundle | BuildAssetBundleOptions.StrictMode,
            BuildTarget.StandaloneWindows64);
        if (manifest == null) throw new Exception("AssetBundle build failed.");
        var errors = ShaderUtil.GetShaderMessages(shader).Where(m => m.severity.ToString() == "Error").ToArray();
        File.WriteAllText(Path.Combine(Output, "shader-diagnostics.txt"), string.Join("\n", ShaderUtil.GetShaderMessages(shader).Select(m => m.severity + " " + m.message)));
        if (errors.Length != 0) throw new Exception("Shader compiler errors: " + string.Join("; ", errors.Select(e => e.message)));
        var bundlePath = Path.Combine(Output, "primotoon.bundle");
        var builtBundle = AssetBundle.LoadFromFile(bundlePath);
        if (builtBundle == null) throw new Exception("Built bundle cannot be loaded by Unity.");
        try
        {
            var names = builtBundle.GetAllAssetNames();
            var bundledShader = builtBundle.LoadAsset<Shader>(ShaderPath.ToLowerInvariant());
            var bundledVariants = builtBundle.LoadAsset<ShaderVariantCollection>(variantsPath.ToLowerInvariant());
            if (names.Length < 2 || bundledShader == null || bundledShader.name != ".festivity/PrimoToon" || bundledVariants == null)
                throw new Exception("Built bundle is missing its named shader or variants container.");
            File.WriteAllText(Path.Combine(Output, "bundle-validation.txt"), "PASS Unity reloaded built AssetBundle\n" +
                "Shader=" + bundledShader.name + "\n" + string.Join("\n", names) + "\n");
        }
        finally { builtBundle.Unload(true); }
        Debug.Log("PRIMOTOON_BUILD_OK bundle=" + Path.Combine(Output, "primotoon.bundle") + " variants=" + variants.variantCount);
    }

    private static void RunColorRegression()
    {
        var helpers = File.ReadAllText("Assets/PrimoToon/PrimoToon-helpers.hlsl");
        var sampling = helpers.Substring(helpers.IndexOf("// apache license", StringComparison.Ordinal));
        var environmentStart = helpers.IndexOf("// environment lighting function", StringComparison.Ordinal);
        var environment = helpers.Substring(environmentStart, helpers.IndexOf("// rim light function", StringComparison.Ordinal) - environmentStart);
        environment = environment.Replace("unity_4LightPosX0", "_ProbeLightPosX").Replace("unity_4LightPosY0", "_ProbeLightPosY")
            .Replace("unity_4LightPosZ0", "_ProbeLightPosZ").Replace("unity_4LightAtten0", "_ProbeAttenuation")
            .Replace("unity_LightColor", "_ProbeLightColors").Replace("_LightColor0", "_ProbeMainLight");
        foreach (var sh in new[] { "unity_SHAr", "unity_SHAg", "unity_SHAb", "unity_SHBr", "unity_SHBg", "unity_SHBb" })
            environment = environment.Replace(sh, "_ProbeZeroSH");
        var code = "Shader \"Hidden/PrimoToon/RegressionColor\" { Properties { _ProbeTex(\"Probe\", 2D)=\"white\"{} } SubShader { Pass { ZTest Always ZWrite Off Cull Off HLSLPROGRAM\n" +
            "#pragma vertex vert_img\n#pragma fragment frag\n#pragma target 4.0\n#include \"UnityCG.cginc\"\n" +
            File.ReadAllText("Assets/PrimoToon/PrimoToon-color.hlsl") + "\n" +
            "Texture2D _ProbeTex; SamplerState sampler_ProbeTex; float4 _ProbeColor;\n" +
            "float4 _ProbeLightPosX, _ProbeLightPosY, _ProbeLightPosZ, _ProbeAttenuation, _ProbeLightColors[4], _ProbeMainLight, _ProbeZeroSH;\n" +
            sampling + environment +
            "float4 frag(v2f_img i):SV_Target {\n" +
            "float4 color = PrimoSampleColorBicubic(_ProbeTex,sampler_ProbeTex,float2(0.5,0.5),float4(1,1,1,1));\n" +
            "#if PRIMO_PROBE_MODE==1\n return PrimoColorToOutput(color);\n" +
            "#elif PRIMO_PROBE_MODE==2\n return PrimoColorToOutput(float4(color.rgb*0.5,color.a));\n" +
            "#elif PRIMO_PROBE_MODE==3\n return SampleTexture2DBicubicFilter(_ProbeTex,sampler_ProbeTex,float2(0.5,0.5),float4(1,1,1,1));\n" +
            "#elif PRIMO_PROBE_MODE==4\n return PrimoColorToLinear(_ProbeColor);\n" +
            "#elif PRIMO_PROBE_MODE==5\n return calculateEnvLighting(float3(0,0,0));\n" +
            "#else\n return color;\n#endif\n }\nENDHLSL } } }";
        const string path = "Assets/Editor/RegressionColor.shader";
        // Separate passes avoid FXC internal-abort when bicubic color sampling,
        // conversions and environment evaluation share a runtime branch tree.
        var hlslStart = code.IndexOf("HLSLPROGRAM\n", StringComparison.Ordinal) + "HLSLPROGRAM\n".Length;
        var hlslEnd = code.IndexOf("ENDHLSL", StringComparison.Ordinal);
        File.WriteAllText("Assets/Editor/RegressionColorBody.hlsl", code.Substring(hlslStart, hlslEnd - hlslStart));
        var wrapper = "Shader \"Hidden/PrimoToon/RegressionColor\"\n{\n Properties { _ProbeTex(\"Probe\",2D)=\"white\"{} }\n SubShader\n {\n";
        for (var mode = 0; mode <= 5; mode++)
            wrapper += " Pass\n {\n ZTest Always\n ZWrite Off\n Cull Off\n HLSLPROGRAM\n #define PRIMO_PROBE_MODE " + mode + "\n #include_with_pragmas \"RegressionColorBody.hlsl\"\n ENDHLSL\n }\n";
        File.WriteAllText(path, wrapper + " }\n}\n");
        AssetDatabase.ImportAsset("Assets/Editor/RegressionColorBody.hlsl", ImportAssetOptions.ForceSynchronousImport | ImportAssetOptions.ForceUpdate);
        AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceSynchronousImport | ImportAssetOptions.ForceUpdate);
        var shader = AssetDatabase.LoadAssetAtPath<Shader>(path);
        var errors = ShaderUtil.GetShaderMessages(shader).Where(m => m.severity.ToString() == "Error").ToArray();
        if (errors.Length != 0) throw new Exception("Color probe compile failed: " + string.Join("; ", errors.Select(e => e.message)));
        var material = new Material(shader);
        var sample = new Texture2D(1, 1, TextureFormat.RGBAFloat, false, true) { wrapMode = TextureWrapMode.Clamp };
        var input = new Color(0.5f, 0.25f, 0.75f, 0.37f);
        sample.SetPixel(0, 0, input);
        sample.Apply();
        var target = new RenderTexture(1, 1, 0, RenderTextureFormat.ARGBFloat, RenderTextureReadWrite.Linear);
        target.Create();
        var readback = new Texture2D(1, 1, TextureFormat.RGBAFloat, false, true);
        var previous = RenderTexture.active;
        try
        {
            material.SetTexture("_ProbeTex", sample);
            material.SetColor("_ProbeColor", input);
            material.SetFloat("_GrannyGammaWorkflow", 1);
            material.SetFloat("_GrannyBoundEnvironment", 1);
            var report = "GPU Gamma color regression using actual color/bicubic/environment helper source\n";
            Color Draw(int mode)
            {
                Graphics.Blit(Texture2D.whiteTexture, target, material, mode);
                RenderTexture.active = target;
                readback.ReadPixels(new Rect(0, 0, 1, 1), 0, 0);
                readback.Apply();
                return readback.GetPixel(0, 0);
            }
            void Check(string name, int mode, Color expected)
            {
                var actual = Draw(mode);
                for (var channel = 0; channel < 4; channel++)
                    if (!float.IsFinite(actual[channel]) || Mathf.Abs(actual[channel] - expected[channel]) > 0.002f)
                        throw new Exception($"{name}: actual {actual:F6}, expected {expected:F6}");
                report += $"PASS {name}: {actual:F6}\n";
            }
            // Independent IEC sRGB reference values for 0.5, 0.25, 0.75.
            var linear = new Color(0.21404114f, 0.05087609f, 0.52252155f, input.a);
            Check("sRGB texture decoded, alpha retained", 0, linear);
            Check("color texture roundtrip", 1, input);
            Check("half linear lighting encoded once", 2, new Color(0.36078021f, 0.17349183f, 0.54806860f, input.a));
            Check("data texture RGBA unchanged", 3, input);
            Check("material color RGB decoded, alpha retained", 4, linear);
            material.SetVector("_ProbeLightPosX", new Vector4(100, 100, 100, 0));
            material.SetVector("_ProbeLightPosY", Vector4.zero);
            material.SetVector("_ProbeLightPosZ", Vector4.zero);
            material.SetVector("_ProbeAttenuation", Vector4.one);
            material.SetVectorArray("_ProbeLightColors", new[] { Vector4.zero, Vector4.zero, Vector4.zero, (Vector4)input });
            Check("fourth light uses own position and linear color", 5, new Color(linear.r, linear.g, linear.b, 1));
            material.SetVectorArray("_ProbeLightColors", new[] { Vector4.zero, Vector4.zero, Vector4.zero, Vector4.zero });
            material.SetVector("_ProbeAttenuation", Vector4.zero);
            Check("no lights with zero attenuation stays finite", 5, new Color(0, 0, 0, 1));
            material.SetVector("_ProbeMainLight", new Vector4(4, 2, 1, 1));
            var hdr = Draw(5);
            if (hdr.r > 1.002f || hdr.g > 1.002f || hdr.b > 1.002f || Mathf.Abs(hdr.r - 1) > 0.002f || hdr.g <= hdr.b)
                throw new Exception("HDR tint is not finite, bounded or hue-preserving: " + hdr);
            report += $"PASS HDR environment tint bounded to max RGB=1: {hdr:F6}\n";
            material.SetVector("_ProbeMainLight", Vector4.zero);
            // Same constructor/format/linear flag as runtime diffuse imports.
            var srgb8 = new Texture2D(1, 1, TextureFormat.RGBA32, false, false) { wrapMode = TextureWrapMode.Clamp };
            try
            {
                srgb8.SetPixels32(new[] { new Color32(128, 64, 192, 94) });
                srgb8.Apply();
                material.SetTexture("_ProbeTex", srgb8);
                Check("RGBA32 sRGB runtime sample decodes once", 0, new Color(0.21586050f, 0.05126946f, 0.52711513f, 94f / 255f));
                Check("RGBA32 sRGB runtime color roundtrip", 1, new Color(128f / 255f, 64f / 255f, 192f / 255f, 94f / 255f));
            }
            finally { UnityEngine.Object.DestroyImmediate(srgb8); material.SetTexture("_ProbeTex", sample); }
            material.SetFloat("_GrannyGammaWorkflow", 0);
            Check("Linear host bypass", 0, input);
            File.WriteAllText(Path.Combine(Output, "regression-color.txt"), report);
            Debug.Log(report);
        }
        finally
        {
            RenderTexture.active = previous;
            UnityEngine.Object.DestroyImmediate(material);
            UnityEngine.Object.DestroyImmediate(sample);
            UnityEngine.Object.DestroyImmediate(readback);
            target.Release();
            UnityEngine.Object.DestroyImmediate(target);
        }
    }

    private sealed class LightProbe : IDisposable
    {
        private readonly Material material;
        private readonly RenderTexture target;
        private readonly Texture2D readback;
        public LightProbe()
        {
            if (SystemInfo.graphicsDeviceType != GraphicsDeviceType.Direct3D11)
                throw new Exception("GPU probes require Direct3D11; got " + SystemInfo.graphicsDeviceType);
            var text = File.ReadAllText("Assets/PrimoToon/PrimoToon-helpers.hlsl");
            var helper = text.Substring(0, text.IndexOf("// map range function", StringComparison.Ordinal));
            helper = helper.Replace("_WorldSpaceLightPos0", "_ProbeLight");
            var invocation = helper.Contains("getlightDir(float3") ? "getlightDir(_ProbeVertex.xyz)" : "normalize(getlightDir().xyz)";
            var code = "Shader \"Hidden/PrimoToon/RegressionLight\" { SubShader { Pass { ZTest Always ZWrite Off Cull Off HLSLPROGRAM\n" +
                "#pragma vertex vert_img\n#pragma fragment frag\n#pragma target 4.0\n#include \"UnityCG.cginc\"\n" +
                "float4 _ProbeLight; float4 _ProbeVertex;\n" + helper +
                "float4 frag(v2f_img i):SV_Target { return float4(" + invocation + ",1); }\nENDHLSL } } }";
            File.WriteAllText("Assets/Editor/RegressionLight.shader", code);
            AssetDatabase.ImportAsset("Assets/Editor/RegressionLight.shader", ImportAssetOptions.ForceSynchronousImport | ImportAssetOptions.ForceUpdate);
            var shader = AssetDatabase.LoadAssetAtPath<Shader>("Assets/Editor/RegressionLight.shader");
            var errors = ShaderUtil.GetShaderMessages(shader).Where(m => m.severity.ToString() == "Error").ToArray();
            if (errors.Length != 0) throw new Exception("Probe compile failed: " + string.Join("; ", errors.Select(e => e.message)));
            material = new Material(shader);
            target = new RenderTexture(1, 1, 0, RenderTextureFormat.ARGBFloat, RenderTextureReadWrite.Linear);
            target.Create();
            readback = new Texture2D(1, 1, TextureFormat.RGBAFloat, false, true);
        }
        public Vector3 Direction(Vector4 light, Vector3 vertex)
        {
            material.SetVector("_ProbeLight", light);
            material.SetVector("_ProbeVertex", vertex);
            Graphics.Blit(Texture2D.whiteTexture, target, material);
            var previous = RenderTexture.active;
            RenderTexture.active = target;
            readback.ReadPixels(new Rect(0, 0, 1, 1), 0, 0);
            readback.Apply();
            RenderTexture.active = previous;
            var color = readback.GetPixel(0, 0);
            return new Vector3(color.r, color.g, color.b);
        }
        public void Dispose()
        {
            UnityEngine.Object.DestroyImmediate(material);
            UnityEngine.Object.DestroyImmediate(readback);
            if (RenderTexture.active == target) RenderTexture.active = null;
            target.Release();
            UnityEngine.Object.DestroyImmediate(target);
        }
    }
}
