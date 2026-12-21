using System;
using System.IO;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;

public static class PrimoToonDepthRegression
{
    public static void Run()
    {
        var output = Path.GetFullPath(Path.Combine(Application.dataPath, "../../build"));
        Directory.CreateDirectory(output);
        const string overlayPath = "Assets/Editor/RegressionTransparent.shader";
        File.WriteAllText(overlayPath, @"Shader ""Hidden/PrimoToon/RegressionTransparent""
{
 SubShader { Tags { ""Queue""=""Transparent"" } Pass {
  Cull Off ZWrite Off ZTest LEqual Blend SrcAlpha OneMinusSrcAlpha
  HLSLPROGRAM
  #pragma vertex vert
  #pragma fragment frag
  #include ""UnityCG.cginc""
  float4 vert(float4 vertex:POSITION):SV_POSITION { return UnityObjectToClipPos(vertex); }
  float4 frag():SV_Target { return float4(0,1,0,0.5); }
  ENDHLSL
 } }
}");
        AssetDatabase.ImportAsset(overlayPath, ImportAssetOptions.ForceSynchronousImport | ImportAssetOptions.ForceUpdate);
        var shader = AssetDatabase.LoadAssetAtPath<Shader>("Assets/PrimoToon/PrimoToon.shader");
        var material = new Material(shader);
        var control = new Material(Shader.Find("Unlit/Color"));
        control.SetColor("_Color",Color.red);
        var overlay = new Material(AssetDatabase.LoadAssetAtPath<Shader>(overlayPath));
        var texture = new Texture2D(1, 1, TextureFormat.RGBA32, false, true);
        texture.SetPixel(0, 0, Color.red);
        texture.Apply();
        material.SetTexture("_MainTex", texture);
        material.SetFloat("_ReturnDiffuseRGB", 1);
        material.SetFloat("_Cull", 0);
        material.SetFloat("_SrcBlend", 1);
        material.SetFloat("_DstBlend", 0);
        material.SetFloat("_ZTest", 4);
        var mesh = new Mesh { vertices = new[] {
            new Vector3(-1,-1,0), new Vector3(1,-1,0), new Vector3(1,1,0), new Vector3(-1,1,0) },
            triangles = new[] { 0,2,1,0,3,2 }, uv = new[] { Vector2.zero,Vector2.right,Vector2.one,Vector2.up },
            normals = new[] { Vector3.back,Vector3.back,Vector3.back,Vector3.back },
            colors = new[] { Color.white,Color.white,Color.white,Color.white } };
        var target = new RenderTexture(16,16,24,RenderTextureFormat.ARGBFloat,RenderTextureReadWrite.Linear);
        target.Create();
        var readback = new Texture2D(1,1,TextureFormat.RGBAFloat,false,true);
        var previous = RenderTexture.active;
        try
        {
            Color Draw(float zwrite, bool shadow=false, bool useControl=false)
            {
                material.SetFloat("_ZWrite",zwrite);
                using (var buffer = new CommandBuffer())
                {
                    buffer.SetRenderTarget(target);
                    buffer.ClearRenderTarget(true,true,Color.black);
                    buffer.SetViewProjectionMatrices(Matrix4x4.identity,Matrix4x4.Ortho(-2,2,-2,2,0.1f,10));
                    buffer.DrawMesh(mesh,Matrix4x4.Translate(new Vector3(0,0,-1)),useControl?control:material,0,useControl?0:material.FindPass(shadow?"ShadowCaster":"ForwardBase"));
                    // Deliberately draw the transparent object after Citlali, but behind it.
                    buffer.DrawMesh(mesh,Matrix4x4.Translate(new Vector3(0,0,-2)),overlay,0,0);
                    Graphics.ExecuteCommandBuffer(buffer);
                }
                RenderTexture.active=target;
                readback.ReadPixels(new Rect(8,8,1,1),0,0);
                readback.Apply();
                return readback.GetPixel(0,0);
            }
            var disabled=Draw(0);
            var enabled=Draw(1);
            var shadowNoDepth=Draw(0,true);
            var opaqueControl=Draw(1,false,true);
            var reversed=SystemInfo.usesReversedZBuffer;
            var report="Actual PrimoToon ForwardBase occlusion: transparent green quad behind red opaque model, rendered afterward.\n"+
                $"ZWrite=0: {disabled:F6}\nZWrite=1: {enabled:F6}\nShadowCaster while material ZWrite=0: {shadowNoDepth:F6}\nUnity Unlit/Color control: {opaqueControl:F6}\nReversedZ={reversed}\n";
            if(disabled.g<0.4f || disabled.r<0.4f || enabled.r<0.95f || enabled.g>0.01f || opaqueControl.r<0.95f || opaqueControl.g>0.01f)
                throw new Exception("Unexpected depth regression result: "+report);
            report+="PASS RED reproduction with ZWrite=0; PASS opaque occlusion with ZWrite=1.\n";
            var fixedCaster=File.ReadAllText("Assets/PrimoToon/PrimoToon-shadows.hlsl").Contains("SHADOW_CASTER_FRAGMENT(i)");
            if(fixedCaster && shadowNoDepth.g>0.01f) throw new Exception("Fixed ShadowCaster failed writing depth: "+shadowNoDepth);
            report+=fixedCaster?"PASS ShadowCaster always writes depth independently of material ForwardBase setting.\n":"RED ShadowCaster inherited disabled material depth writing.\n";
            File.WriteAllText(Path.Combine(output,"regression-depth.txt"),report);
            File.WriteAllText(Path.Combine(output,fixedCaster?"regression-depth-green.txt":"regression-depth-red.txt"),report);
            Debug.Log(report);
        }
        finally
        {
            RenderTexture.active=previous;
            UnityEngine.Object.DestroyImmediate(material);
            UnityEngine.Object.DestroyImmediate(control);
            UnityEngine.Object.DestroyImmediate(overlay);
            UnityEngine.Object.DestroyImmediate(texture);
            UnityEngine.Object.DestroyImmediate(mesh);
            UnityEngine.Object.DestroyImmediate(readback);
            target.Release();
            UnityEngine.Object.DestroyImmediate(target);
        }
    }
}
