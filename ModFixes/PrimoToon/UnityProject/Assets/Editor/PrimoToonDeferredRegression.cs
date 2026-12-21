using System;
using System.IO;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;

public static class PrimoToonDeferredRegression
{
    public static void Run()
    {
        var output=Path.GetFullPath(Path.Combine(Application.dataPath,"../../build"));
        Directory.CreateDirectory(output);
        const string depthShaderPath="Assets/Editor/RegressionCameraDepth.shader";
        File.WriteAllText(depthShaderPath,@"Shader ""Hidden/PrimoToon/RegressionCameraDepth""
{
 SubShader { Pass { ZTest Always ZWrite Off Cull Off
 HLSLPROGRAM
 #pragma vertex vert_img
 #pragma fragment frag
 #include ""UnityCG.cginc""
 UNITY_DECLARE_DEPTH_TEXTURE(_CameraDepthTexture);
 float4 frag(v2f_img i):SV_Target { float d=LinearEyeDepth(SAMPLE_DEPTH_TEXTURE(_CameraDepthTexture,i.uv)); return float4(d,d,d,1); }
 ENDHLSL
 } }
}");
        AssetDatabase.ImportAsset(depthShaderPath,ImportAssetOptions.ForceSynchronousImport|ImportAssetOptions.ForceUpdate);
        var root=new GameObject("Deferred depth regression");
        const int layer=29;
        GameObject Make(string name,PrimitiveType? primitive=null)
        {
            var o=primitive.HasValue?GameObject.CreatePrimitive(primitive.Value):new GameObject(name);
            o.name=name; o.layer=layer; o.transform.SetParent(root.transform); return o;
        }
        var material=new Material(AssetDatabase.LoadAssetAtPath<Shader>("Assets/PrimoToon/PrimoToon.shader"));
        var standard=new Material(Shader.Find("Standard"));
        var transparent=new Material(Shader.Find("Hidden/PrimoToon/RegressionTransparent"));
        var depthMaterial=new Material(AssetDatabase.LoadAssetAtPath<Shader>(depthShaderPath));
        var main=new Texture2D(1,1,TextureFormat.RGBA32,false,true);
        main.SetPixel(0,0,Color.red); main.Apply();
        material.SetTexture("_MainTex",main); material.SetFloat("_ReturnDiffuseRGB",1);
        material.SetFloat("_ToggleEyeGlow",0); material.SetFloat("_RimLightIntensity",0); material.SetFloat("_UseFresnel",0);
        material.SetFloat("_ZWrite",1); material.SetFloat("_ZTest",4); material.SetFloat("_SrcBlend",1); material.SetFloat("_DstBlend",0);
        material.SetFloat("_Cull",0); material.SetFloat("_OutlineType",0);
        standard.SetColor("_Color",Color.blue); standard.SetFloat("_Glossiness",0); standard.EnableKeyword("_EMISSION"); standard.SetColor("_EmissionColor",Color.blue);
        var character=Make("Forward-only opaque character",PrimitiveType.Quad);
        character.transform.localScale=Vector3.one*2; character.GetComponent<Renderer>().sharedMaterial=material;
        var background=Make("Deferred cabinet behind character",PrimitiveType.Cube);
        background.transform.position=new Vector3(0,0,2); background.transform.localScale=new Vector3(4,4,.5f);
        background.GetComponent<Renderer>().sharedMaterial=standard;
        var translucent=Make("Transparent object behind character",PrimitiveType.Quad);
        translucent.transform.position=new Vector3(0,0,1); translucent.transform.localScale=Vector3.one*3;
        translucent.GetComponent<Renderer>().sharedMaterial=transparent;
        var camera=Make("Camera").AddComponent<Camera>();
        camera.transform.position=new Vector3(0,0,-5); camera.transform.LookAt(Vector3.zero);
        camera.orthographic=false; camera.fieldOfView=50; camera.nearClipPlane=.1f; camera.farClipPlane=30;
        camera.allowHDR=true; camera.allowMSAA=false; camera.cullingMask=1<<layer;
        camera.depthTextureMode=DepthTextureMode.Depth|DepthTextureMode.MotionVectors;
        camera.clearFlags=CameraClearFlags.SolidColor; camera.backgroundColor=Color.black;
        var target=new RenderTexture(64,64,24,RenderTextureFormat.ARGBFloat,RenderTextureReadWrite.Linear); target.Create(); camera.targetTexture=target;
        var depths=new RenderTexture(64,64,0,RenderTextureFormat.ARGBFloat,RenderTextureReadWrite.Linear); depths.Create();
        var captureDepth=new CommandBuffer { name="Read actual camera depth inside its render" };
        captureDepth.Blit(BuiltinRenderTextureType.CurrentActive,depths,depthMaterial);
        camera.AddCommandBuffer(CameraEvent.AfterEverything,captureDepth);
        var readback=new Texture2D(64,64,TextureFormat.RGBAFloat,false,true);
        var previous=RenderTexture.active;
        try
        {
            string report="Actual Camera Forward versus DeferredShading, forward-only PrimoToon quad at eye-depth5, deferred cabinet behind, transparent green behind.\n";
            Color Read(RenderTexture rt,string file)
            {
                RenderTexture.active=rt; readback.ReadPixels(new Rect(0,0,64,64),0,0); readback.Apply();
                if(file!=null)File.WriteAllBytes(Path.Combine(output,file+".png"),readback.EncodeToPNG());
                return readback.GetPixel(32,32);
            }
            foreach(var path in new[]{RenderingPath.Forward,RenderingPath.DeferredShading})
            {
                camera.renderingPath=path; camera.Render();
                var color=Read(target,"deferred-"+path);
                var depth=Read(depths,null).r;
                report+=$"{path} actual={camera.actualRenderingPath}, center RGBA={color:F6}, depth={depth:F6}\n";
                if(color.r<.95f||color.g>.02f||color.b>.02f)throw new Exception("Behind geometry leaked through: "+report);
                if(camera.actualRenderingPath!=path)throw new Exception("Camera path fallback invalidates test: "+report);
                if(!float.IsFinite(depth)||Mathf.Abs(depth-5)>0.15f)throw new Exception("Camera depth omits forward-only surface: "+report);
                report+="PASS native camera color/depth contains forward-only surface.\n";
            }
            File.WriteAllText(Path.Combine(output,"regression-deferred.txt"),report); Debug.Log(report);
        }
        finally
        {
            RenderTexture.active=previous; UnityEngine.Object.DestroyImmediate(root);
            captureDepth.Dispose();
            foreach(var o in new UnityEngine.Object[]{material,standard,transparent,depthMaterial,main,readback})UnityEngine.Object.DestroyImmediate(o);
            target.Release(); depths.Release(); UnityEngine.Object.DestroyImmediate(target); UnityEngine.Object.DestroyImmediate(depths);
        }
    }
}
