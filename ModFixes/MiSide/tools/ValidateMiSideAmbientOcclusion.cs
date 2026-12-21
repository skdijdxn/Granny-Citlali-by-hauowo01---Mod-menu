using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEditor.SceneManagement;

public static class ValidateMiSideAmbientOcclusion
{
    static readonly string Root="F:/Granny/ModFixes/MiSide/build/";
    static readonly List<string> Results=new List<string>();
    static void Check(bool condition,string message){if(!condition)throw new Exception(message);Results.Add("PASS "+message);}
    public static void Run()
    {
        EditorSceneManager.NewScene(NewSceneSetup.EmptyScene,NewSceneMode.Single);
        QualitySettings.antiAliasing=0; RenderSettings.fog=false;
        RenderSettings.ambientMode=AmbientMode.Flat;RenderSettings.ambientLight=Color.white;RenderSettings.ambientIntensity=1;
        const int w=512,h=384;
        var go=new GameObject("MSVO real depth camera");var camera=go.AddComponent<Camera>();
        camera.renderingPath=RenderingPath.Forward;camera.allowHDR=true;camera.allowMSAA=false;
        camera.nearClipPlane=.1f;camera.farClipPlane=100;camera.fieldOfView=60;camera.clearFlags=CameraClearFlags.SolidColor;camera.backgroundColor=new Color(.5f,.5f,.5f,1);
        camera.depthTextureMode=DepthTextureMode.Depth;
        var target=new RenderTexture(w,h,24,RenderTextureFormat.ARGBHalf,RenderTextureReadWrite.Linear);target.Create();camera.targetTexture=target;
        var material=new Material(Shader.Find("Standard"));material.color=new Color(.55f,.55f,.55f,1);material.SetFloat("_Glossiness",0);
        var wall=GameObject.CreatePrimitive(PrimitiveType.Cube);wall.transform.position=new Vector3(0,0,5);wall.transform.localScale=new Vector3(100,100,.1f);wall.GetComponent<Renderer>().sharedMaterial=material;
        camera.transform.position=Vector3.zero;camera.transform.rotation=Quaternion.identity;
        var flatBase=Render(camera,target);var cb=new CommandBuffer{name="Native MSVO GPU regression"};
        MiSideAmbientOcclusion.Build(cb,camera,new RenderTargetIdentifier(target),w,h);
        camera.AddCommandBuffer(CameraEvent.BeforeImageEffectsOpaque,cb);
        var flatAO=Render(camera,target);
        float flatDifference=0,flatMinimum=1;
        for(int y=32;y<h-32;y++)for(int x=32;x<w-32;x++)
        {var a=flatBase.GetPixel(x,y);var b=flatAO.GetPixel(x,y);flatDifference=Mathf.Max(flatDifference,Mathf.Abs(a.r-b.r)+Mathf.Abs(a.g-b.g)+Mathf.Abs(a.b-b.b));flatMinimum=Mathf.Min(flatMinimum,b.grayscale);}
        Check(flatMinimum>.1f&&flatDifference<.015f,"native MSVO leaves flat real depth bright and neutral; max RGB delta="+flatDifference+" minimum="+flatMinimum);
        camera.RemoveCommandBuffer(CameraEvent.BeforeImageEffectsOpaque,cb);cb.Release();UnityEngine.Object.DestroyImmediate(flatBase);UnityEngine.Object.DestroyImmediate(flatAO);UnityEngine.Object.DestroyImmediate(wall);
        var ground=GameObject.CreatePrimitive(PrimitiveType.Cube);ground.transform.position=new Vector3(0,-.1f,0);ground.transform.localScale=new Vector3(20,.2f,20);ground.GetComponent<Renderer>().sharedMaterial=material;
        var block=GameObject.CreatePrimitive(PrimitiveType.Cube);block.transform.position=new Vector3(0,.75f,1);block.transform.localScale=new Vector3(1.5f,1.5f,1.5f);block.GetComponent<Renderer>().sharedMaterial=material;
        camera.transform.position=new Vector3(3,2,-4);camera.transform.LookAt(new Vector3(0,.5f,1));
        var cornerBase=Render(camera,target);cb=new CommandBuffer{name="Native MSVO concavity GPU regression"};
        MiSideAmbientOcclusion.Build(cb,camera,new RenderTargetIdentifier(target),w,h);camera.AddCommandBuffer(CameraEvent.BeforeImageEffectsOpaque,cb);
        var cornerAO=Render(camera,target);var delta=new Texture2D(w,h,TextureFormat.RGBA32,false,true);
        float maxDarkening=0,maxRedReduction=0,maxGreenReduction=0,maxBlueReduction=0;int changed=0,unchanged=0;var pixels=new Color[w*h];
        for(int y=16;y<h-16;y++)for(int x=16;x<w-16;x++)
        {
            Color a=cornerBase.GetPixel(x,y),b=cornerAO.GetPixel(x,y);float d=a.grayscale-b.grayscale;
            if(a.grayscale>.1f){maxDarkening=Mathf.Max(maxDarkening,d);if(d>.003f)changed++;if(Mathf.Abs(d)<.001f)unchanged++;}
            maxRedReduction=Mathf.Max(maxRedReduction,a.r-b.r);maxGreenReduction=Mathf.Max(maxGreenReduction,a.g-b.g);maxBlueReduction=Mathf.Max(maxBlueReduction,a.b-b.b);
            pixels[y*w+x]=new Color(d*10,d*10,d*10,1);
        }
        delta.SetPixels(pixels);delta.Apply();
        Check(maxDarkening>.008f&&changed>100,"native compute MSVO darkens real block/ground contact; max="+maxDarkening+" affected="+changed);
        Check(unchanged>1000&&changed<(w-32)*(h-32)*.6f,"native MSVO remains local instead of darkening entire frame; neutral="+unchanged);
        Check(maxGreenReduction>maxRedReduction&&maxRedReduction>maxBlueReduction,"native source purple tint retained in AO composition; reductions="+maxRedReduction+","+maxGreenReduction+","+maxBlueReduction);
        File.WriteAllBytes(Root+"shader-ao-before.png",cornerBase.EncodeToPNG());File.WriteAllBytes(Root+"shader-ao-after.png",cornerAO.EncodeToPNG());File.WriteAllBytes(Root+"shader-ao-delta.png",delta.EncodeToPNG());
        var nativeBundle=AssetBundle.LoadFromFile(Root+"miside-original-shader.bundle");
        var sphere=GameObject.CreatePrimitive(PrimitiveType.Sphere);sphere.transform.position=new Vector3(1,.6f,-.5f);sphere.transform.localScale=Vector3.one*1.2f;
        var nativeMaterial=new Material(nativeBundle.LoadAsset<Material>("assets/miside/body.mat"));nativeMaterial.mainTexture=Texture2D.whiteTexture;sphere.GetComponent<Renderer>().sharedMaterial=nativeMaterial;
        RenderSettings.ambientLight=new Color(.5035905f,.4078431f,.6784314f);
        var pp=new CommandBuffer{name="MiSide full-chain GPU regression"};MiSidePostProcessing.Build(pp,new RenderTargetIdentifier(target),new RenderTargetIdentifier(target),w,h,true);camera.AddCommandBuffer(CameraEvent.BeforeImageEffects,pp);
        camera.RemoveCommandBuffer(CameraEvent.BeforeImageEffectsOpaque,cb);var fullBase=Render(camera,target);camera.AddCommandBuffer(CameraEvent.BeforeImageEffectsOpaque,cb);var fullAO=Render(camera,target);
        float fullMaxDarkening=0;int fullDark=0,fullNeutral=0,magenta=0;
        for(int y=16;y<h-16;y++)for(int x=16;x<w-16;x++)
        {
            Color a=fullBase.GetPixel(x,y),b=fullAO.GetPixel(x,y);float d=a.grayscale-b.grayscale;fullMaxDarkening=Mathf.Max(fullMaxDarkening,d);if(d>.003f)fullDark++;if(Mathf.Abs(d)<.001f)fullNeutral++;if(b.r>.8f&&b.b>.8f&&b.g<.1f)magenta++;
        }
        Check(fullMaxDarkening>.003f&&fullDark>100&&fullNeutral>1000&&magenta==0,"native RealToon+MSVO+Sobel+Bloom+grading render together; max AO delta="+fullMaxDarkening+" affected="+fullDark+" neutral="+fullNeutral);
        File.WriteAllBytes(Root+"shader-ao-fullchain.png",fullAO.EncodeToPNG());camera.RemoveCommandBuffer(CameraEvent.BeforeImageEffects,pp);pp.Release();UnityEngine.Object.DestroyImmediate(fullBase);UnityEngine.Object.DestroyImmediate(fullAO);UnityEngine.Object.DestroyImmediate(nativeMaterial);nativeBundle.Unload(true);
        File.WriteAllLines(Root+"shader-ao-gpu-validation.txt",Results);Debug.Log(string.Join("\n",Results));
        camera.RemoveCommandBuffer(CameraEvent.BeforeImageEffectsOpaque,cb);cb.Release();MiSideAmbientOcclusion.Release();MiSidePostProcessing.Release();
        UnityEngine.Object.DestroyImmediate(cornerBase);UnityEngine.Object.DestroyImmediate(cornerAO);UnityEngine.Object.DestroyImmediate(delta);UnityEngine.Object.DestroyImmediate(material);camera.targetTexture=null;target.Release();UnityEngine.Object.DestroyImmediate(target);
    }
    static Texture2D Render(Camera camera,RenderTexture target)
    {
        camera.Render();RenderTexture.active=target;var result=new Texture2D(target.width,target.height,TextureFormat.RGBAHalf,false,true);result.ReadPixels(new Rect(0,0,target.width,target.height),0,0);result.Apply();RenderTexture.active=null;return result;
    }
}
