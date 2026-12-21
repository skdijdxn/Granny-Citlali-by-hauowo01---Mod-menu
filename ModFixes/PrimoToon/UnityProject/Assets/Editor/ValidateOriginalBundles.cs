using System;
using System.IO;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEditor;

public static class ValidateOriginalBundles
{
    static readonly string Root = "F:/Granny/ModFixes/MiSide";
    public static void Run()
    {
        var lines = new List<string>();
        lines.Add("Unity="+Application.unityVersion+" graphics="+SystemInfo.graphicsDeviceType+" color="+QualitySettings.activeColorSpace);
        foreach(string name in new[]{"miside-original-shader.bundle","miside-original-postprocessing.bundle"})
        {
            var bundle=AssetBundle.LoadFromFile(Root+"/build/"+name);
            if(bundle==null)throw new Exception("Bundle load failed: "+name);
            lines.Add("PASS loaded "+name);
            foreach(var shader in bundle.LoadAllAssets<Shader>())
            {
                if(!shader.isSupported)throw new Exception("Unsupported shader "+shader.name);
                var material=new Material(shader);
                lines.Add("PASS shader "+shader.name+" passes="+material.passCount+" names="+string.Join(",",PassNames(material)));
                UnityEngine.Object.DestroyImmediate(material);
            }
            if(name=="miside-original-shader.bundle")
            {
                foreach(string label in new[]{"body","cloth","face","hair"})
                {
                    var source=bundle.LoadAsset<Material>("assets/miside/"+label+".mat");
                    if(source==null)throw new Exception("Native template missing "+label);
                    if(source.shader.name!="RealToon/Version 5/Default/Default")throw new Exception("Template shader incorrect");
                    lines.Add("PASS material "+label+" shader="+source.shader.name+" queue="+source.renderQueue+" keywords="+string.Join(",",source.shaderKeywords));
                }
                RenderCharacterShader(bundle,lines);
            }
            bundle.Unload(true);
        }
        File.WriteAllLines(Root+"/build/port-unity-validation.txt",lines);
        Debug.Log(string.Join("\n",lines));
    }
    static List<string> PassNames(Material m)
    {
        var result=new List<string>();for(int i=0;i<m.passCount;i++)result.Add(i+":"+m.GetPassName(i));return result;
    }
    static void RenderCharacterShader(AssetBundle bundle,List<string> lines)
    {
        var cameraObject=new GameObject("MiSideShaderValidationCamera");
        var camera=cameraObject.AddComponent<Camera>();camera.transform.position=new Vector3(0,0,-4);camera.clearFlags=CameraClearFlags.SolidColor;camera.backgroundColor=Color.black;camera.orthographic=true;camera.orthographicSize=1.4f;
        camera.renderingPath=RenderingPath.Forward;
        var target=new RenderTexture(128,128,24,RenderTextureFormat.ARGB32);target.Create();camera.targetTexture=target;
        var primitive=GameObject.CreatePrimitive(PrimitiveType.Sphere);primitive.transform.localScale=Vector3.one*2;
        var material=new Material(bundle.LoadAsset<Material>("assets/miside/body.mat"));material.mainTexture=Texture2D.whiteTexture;
        primitive.GetComponent<Renderer>().sharedMaterial=material;
        var lightObject=new GameObject("MiSideValidationKey");var light=lightObject.AddComponent<Light>();light.type=LightType.Directional;light.intensity=1;light.transform.rotation=Quaternion.Euler(40,-30,0);
        RenderSettings.ambientMode=AmbientMode.Flat;RenderSettings.ambientLight=new Color(.3f,.3f,.3f);
        camera.Render();RenderTexture.active=target;var image=new Texture2D(128,128,TextureFormat.RGBA32,false);image.ReadPixels(new Rect(0,0,128,128),0,0);image.Apply();
        var pixels=image.GetPixels();int lit=0,magenta=0;float min=1,max=0;
        for(int y=15;y<113;y++)for(int x=15;x<113;x++)
        {var c=pixels[y*128+x];if(c.maxColorComponent>.02f){lit++;min=Mathf.Min(min,c.grayscale);max=Mathf.Max(max,c.grayscale);}if(c.r>.8f&&c.b>.8f&&c.g<.1f)magenta++;}
        if(lit<1000||magenta>0||max-min<.02f)throw new Exception("Native shader GPU render failed lit="+lit+" magenta="+magenta+" range="+min+".."+max);
        File.WriteAllBytes(Root+"/build/port-realtoon-sphere.png",image.EncodeToPNG());
        lines.Add("PASS GPU RealToon forward sphere lit="+lit+" magenta="+magenta+" luminance="+min+".."+max);
        UnityEngine.Object.DestroyImmediate(image);RenderTexture.active=null;camera.targetTexture=null;target.Release();UnityEngine.Object.DestroyImmediate(target);UnityEngine.Object.DestroyImmediate(material);UnityEngine.Object.DestroyImmediate(primitive);UnityEngine.Object.DestroyImmediate(lightObject);UnityEngine.Object.DestroyImmediate(cameraObject);
    }
}
