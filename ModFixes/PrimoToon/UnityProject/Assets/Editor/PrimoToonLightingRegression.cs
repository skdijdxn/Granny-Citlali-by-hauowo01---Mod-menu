using System;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;

// Uses the complete production material in Unity's native renderer. Unlike
// a synthetic direction probe this exercises light selection and shadow maps.
public static class PrimoToonLightingRegression
{
    public static void Run()
    {
        var output = Path.GetFullPath(Path.Combine(Application.dataPath, "../../build"));
        Directory.CreateDirectory(output);
        AssetDatabase.Refresh(ImportAssetOptions.ForceSynchronousImport);
        var shader = AssetDatabase.LoadAssetAtPath<Shader>("Assets/PrimoToon/PrimoToon.shader");
        if (shader == null) throw new Exception("Production shader missing");
        var root = new GameObject("PrimoToon lighting regression");
        const int layer = 30;
        GameObject Create(string name, PrimitiveType? primitive = null)
        {
            var obj = primitive.HasValue ? GameObject.CreatePrimitive(primitive.Value) : new GameObject(name);
            obj.name = name; obj.layer = layer; obj.transform.SetParent(root.transform);
            return obj;
        }
        var material = new Material(shader);
        var receiverMaterial = new Material(Shader.Find("Standard"));
        var texture = new Texture2D(1, 1, TextureFormat.RGBA32, false, true);
        texture.SetPixel(0, 0, new Color(0.65f, 0.45f, 0.75f, 1)); texture.Apply();
        material.SetTexture("_MainTex", texture);
        foreach (var setting in new[] { "_UseFaceMapNew", "_UseBumpMap", "_UseShadowRamp", "_UseLightMapColorAO", "_UseVertexColorAO",
            "_MetalMaterial", "_OutlineType", "_RimLightIntensity", "_UseFresnel", "_SpecMulti", "_SpecMulti2", "_EnvironmentLightingStrength",
            "_ToggleEyeGlow", "_UseMaterial2", "_UseMaterial3", "_UseMaterial4", "_UseMaterial5" })
            material.SetFloat(setting, 0);
        material.SetFloat("_GrannyGammaWorkflow", 1); material.SetFloat("_GrannyBoundEnvironment", 1);
        material.SetFloat("_LightArea", 0.55f); material.SetFloat("_ShadowTransitionRange", 0.2f);
        material.SetFloat("_ShadowTransitionSoftness", 1); material.SetFloat("_ZWrite", 1);
        material.SetFloat("_Cull", 2); material.SetFloat("_SrcBlend", 1); material.SetFloat("_DstBlend", 0);
        material.SetColor("_FirstShadowMultColor", new Color(0.3f, 0.3f, 0.3f, 1));
        material.SetColor("_CoolShadowMultColor", new Color(0.3f, 0.3f, 0.3f, 1));
        receiverMaterial.SetColor("_Color", new Color(0.6f, 0.6f, 0.6f, 1));
        receiverMaterial.SetFloat("_Metallic", 0); receiverMaterial.SetFloat("_Glossiness", 0);
        var sphere = Create("Character normals", PrimitiveType.Sphere);
        sphere.transform.localScale = Vector3.one * 2;
        var sphereRenderer = sphere.GetComponent<Renderer>(); sphereRenderer.sharedMaterial = material;
        sphereRenderer.shadowCastingMode = ShadowCastingMode.On; sphereRenderer.receiveShadows = true;
        var blocker = Create("Actual shadow blocker", PrimitiveType.Cube);
        blocker.transform.position = new Vector3(1.5f, 0, -1.5f);
        blocker.transform.localScale = new Vector3(0.7f, 3, 0.7f);
        blocker.GetComponent<Renderer>().sharedMaterial = receiverMaterial;
        blocker.GetComponent<Renderer>().shadowCastingMode = ShadowCastingMode.ShadowsOnly;
        blocker.SetActive(false);
        var receiver = Create("Game material shadow receiver", PrimitiveType.Quad);
        receiver.transform.position = new Vector3(0, 0, 1.5f);
        receiver.transform.localScale = Vector3.one * 6;
        receiver.GetComponent<Renderer>().sharedMaterial = receiverMaterial;
        receiver.SetActive(false);
        var camera = Create("Regression camera").AddComponent<Camera>();
        camera.transform.position = new Vector3(0, 0, -6);
        camera.transform.LookAt(Vector3.zero); camera.orthographic = true; camera.orthographicSize = 2.5f;
        camera.nearClipPlane = 0.1f; camera.farClipPlane = 30; camera.cullingMask = 1 << layer;
        camera.clearFlags = CameraClearFlags.SolidColor; camera.backgroundColor = Color.black;
        camera.renderingPath = RenderingPath.Forward; camera.allowHDR = true; camera.allowMSAA = false;
        var light = Create("Only real spotlight").AddComponent<Light>();
        light.type = LightType.Spot; light.range = 15; light.spotAngle = 90; light.intensity = 2;
        light.color = Color.white; light.cullingMask = 1 << layer; light.renderMode = LightRenderMode.ForcePixel;
        light.shadows = LightShadows.Hard; light.shadowStrength = 1; light.shadowBias = 0.01f; light.shadowNormalBias = 0.01f;
        var target = new RenderTexture(128, 128, 24, RenderTextureFormat.ARGBFloat, RenderTextureReadWrite.Linear);
        target.Create(); camera.targetTexture = target;
        var readback = new Texture2D(128, 128, TextureFormat.RGBAFloat, false, true);
        var ambientMode = RenderSettings.ambientMode; var ambientLight = RenderSettings.ambientLight;
        var fog = RenderSettings.fog; var shadows = QualitySettings.shadows; var distance = QualitySettings.shadowDistance;
        var pixelLights = QualitySettings.pixelLightCount; var previous = RenderTexture.active;
        try
        {
            RenderSettings.fog = false; RenderSettings.ambientMode = AmbientMode.Flat; RenderSettings.ambientLight = Color.black;
            QualitySettings.shadows = ShadowQuality.All; QualitySettings.shadowDistance = 30; QualitySettings.pixelLightCount = 8;
            Color[] Draw(string name)
            {
                camera.Render(); RenderTexture.active = target;
                readback.ReadPixels(new Rect(0, 0, 128, 128), 0, 0); readback.Apply();
                File.WriteAllBytes(Path.Combine(output, name + ".png"), readback.EncodeToPNG());
                var pixels = readback.GetPixels();
                if (pixels.Any(p => !float.IsFinite(p.r) || !float.IsFinite(p.g) || !float.IsFinite(p.b)))
                    throw new Exception("Nonfinite production lighting output");
                return pixels;
            }
            float Luma(Color c) => (c.r + c.g + c.b) / 3;
            float Half(Color[] pixels, bool left)
            {
                float sum = 0; int count = 0;
                for (int y = 46; y < 82; y++) for (int x = left ? 43 : 65; x < (left ? 63 : 85); x++)
                { sum += Luma(pixels[y * 128 + x]); count++; }
                return sum / count;
            }
            // RED control reproduces the original ForwardBase-only shader:
            // moving a ForcePixel spot never updates its toon shading direction.
            material.SetShaderPassEnabled("ForwardAdd", false);
            light.transform.position = new Vector3(-3, 0, -3); light.transform.LookAt(Vector3.zero);
            var missingPassLeft = Draw("lighting-red-missing-forwardadd-left");
            light.transform.position = new Vector3(3, 0, -3); light.transform.LookAt(Vector3.zero);
            var missingPassRight = Draw("lighting-red-missing-forwardadd-right");
            var missingPassDifference = Enumerable.Range(0, missingPassLeft.Length).Max(i => Mathf.Abs(Luma(missingPassLeft[i])-Luma(missingPassRight[i])));
            if (missingPassDifference > 0.002f) throw new Exception("Original missing-ForwardAdd regression not reproduced: " + missingPassDifference);
            material.SetShaderPassEnabled("ForwardAdd", true);
            light.transform.position = new Vector3(-3, 0, -3); light.transform.LookAt(Vector3.zero);
            var left = Draw("lighting-spot-left");
            light.transform.position = new Vector3(3, 0, -3); light.transform.LookAt(Vector3.zero);
            var right = Draw("lighting-spot-right");
            var leftDifference = Half(left, true) - Half(left, false);
            var rightDifference = Half(right, false) - Half(right, true);
            var report = $"Production sphere, native moving spotlight, no directional light\nRED control without ForwardAdd ignores spotlight movement, difference={missingPassDifference:F6}.\nLeft side advantage={leftDifference:F6}, right side advantage={rightDifference:F6}\n";
            if (leftDifference < 0.025f || rightDifference < 0.025f) throw new Exception("Spotlight direction did not move toon lit side: " + report);
            report += "PASS actual spotlight moves the lit side across surface normals.\n";
            blocker.SetActive(true); var blocked = Draw("lighting-received-shadow");
            var shadowLoss = Enumerable.Range(0, right.Length).Max(i => Luma(right[i]) - Luma(blocked[i]));
            if (shadowLoss < 0.04f) throw new Exception("PrimoToon did not receive spotlight blocker shadow: " + shadowLoss);
            report += $"PASS native blocker shadow received, maximum darkening={shadowLoss:F6}.\n";
            blocker.SetActive(false); receiver.SetActive(true);
            sphereRenderer.shadowCastingMode = ShadowCastingMode.Off; var noCast = Draw("lighting-cast-disabled");
            sphereRenderer.shadowCastingMode = ShadowCastingMode.On; var cast = Draw("lighting-cast-shadow");
            float castLoss = 0; int changed = 0;
            for (int y = 0; y < 128; y++) for (int x = 0; x < 128; x++)
            {
                // Exclude the foreground sphere, so only its shadow on the native receiver can pass.
                if ((x-64)*(x-64)+(y-64)*(y-64) < 29*29) continue;
                var loss = Luma(noCast[y*128+x])-Luma(cast[y*128+x]); castLoss = Mathf.Max(castLoss, loss);
                if (loss > 0.025f) changed++;
            }
            if (castLoss < 0.04f || changed < 10) throw new Exception($"PrimoToon shadow caster absent on Standard receiver: max={castLoss}, pixels={changed}");
            report += $"PASS PrimoToon casts native shadow onto Standard receiver, darkening={castLoss:F6}, changed pixels={changed}.\n";
            receiver.SetActive(false);
            foreach (var type in new[] { LightType.Point, LightType.Directional })
            {
                light.type = type;
                light.transform.position = new Vector3(-3, 0, -3); light.transform.LookAt(Vector3.zero);
                var localLeft = Draw("lighting-" + type + "-left");
                light.transform.position = new Vector3(3, 0, -3); light.transform.LookAt(Vector3.zero);
                var localRight = Draw("lighting-" + type + "-right");
                var leftGain = Half(localLeft, true) - Half(localLeft, false);
                var rightGain = Half(localRight, false) - Half(localRight, true);
                if (leftGain < 0.025f || rightGain < 0.025f)
                    throw new Exception($"Native {type} did not move lit side: {leftGain}, {rightGain}");
                report += $"PASS native {type} moves lit side, advantages={leftGain:F6}/{rightGain:F6}.\n";
            }
            File.WriteAllText(Path.Combine(output, "regression-lighting.txt"), report); Debug.Log(report);
        }
        finally
        {
            RenderTexture.active = previous; RenderSettings.ambientMode = ambientMode; RenderSettings.ambientLight = ambientLight;
            RenderSettings.fog = fog; QualitySettings.shadows = shadows; QualitySettings.shadowDistance = distance; QualitySettings.pixelLightCount = pixelLights;
            UnityEngine.Object.DestroyImmediate(root); UnityEngine.Object.DestroyImmediate(material); UnityEngine.Object.DestroyImmediate(receiverMaterial);
            UnityEngine.Object.DestroyImmediate(texture); UnityEngine.Object.DestroyImmediate(readback); target.Release(); UnityEngine.Object.DestroyImmediate(target);
        }
    }
}
