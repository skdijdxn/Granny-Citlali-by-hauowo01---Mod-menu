using System;
using System.IO;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;

public static class ValidateMiSideEnvironment
{
    public static void Run()
    {
        string root="F:/Granny/ModFixes/MiSide";
        var lines=new List<string>();
        var bundle=AssetBundle.LoadFromFile(root+"/build/miside-original-environment.bundle");
        if(bundle==null)throw new Exception("Native environment bundle load failed.");
        lines.Add("PASS native environment bundle loaded");
        var materials=bundle.LoadAllAssets<Material>();
        var byName=new Dictionary<string,Material>();
        foreach(var material in materials)
        {
            if(material.shader==null||!material.shader.isSupported)throw new Exception("Unsupported native material "+material.name);
            byName[material.name]=material;
            lines.Add("PASS native material "+material.name+" shader="+material.shader.name+" supported passes="+material.passCount);
            if(material.HasProperty("_MainTex")&&material.GetTexture("_MainTex")==null)throw new Exception("Missing texture "+material.name);
        }
        var mesh=bundle.LoadAllAssets<Mesh>()[0];
        if(mesh.vertices.Length!=468||mesh.subMeshCount!=2)throw new Exception("Native kitchen window topology invalid.");
        lines.Add("PASS native window 468 readable vertices, two material submeshes, six glass triangles="+mesh.GetTriangles(1).Length/3);
        foreach(var prefab in bundle.LoadAllAssets<GameObject>())
        {
            var go=UnityEngine.Object.Instantiate(prefab);
            var ps=go.GetComponent<ParticleSystem>();
            if(ps==null)throw new Exception("Native particle prefab lacks ParticleSystem "+prefab.name);
            ps.Simulate(4,true,true,true);
            if(ps.particleCount==0)throw new Exception("No native particles simulated "+prefab.name);
            lines.Add("PASS native particle prefab "+prefab.name+" particles="+ps.particleCount+" material="+go.GetComponent<Renderer>().sharedMaterial.name);
            UnityEngine.Object.DestroyImmediate(go);
        }
        var cameraGO=new GameObject("NativeMaterialCamera");
        var camera=cameraGO.AddComponent<Camera>();camera.transform.position=new Vector3(0,0,-4);
        camera.backgroundColor=new Color(.1f,.1f,.1f);camera.clearFlags=CameraClearFlags.SolidColor;camera.renderingPath=RenderingPath.Forward;
        camera.orthographic=true;camera.orthographicSize=1.3f;
        RenderSettings.ambientMode=AmbientMode.Flat;RenderSettings.ambientLight=new Color(.5035905f,.4078431f,.6784314f);
        var rt=new RenderTexture(384,384,24,RenderTextureFormat.ARGBHalf);rt.Create();camera.targetTexture=rt;
        var plane=GameObject.CreatePrimitive(PrimitiveType.Quad);
        plane.GetComponent<Renderer>().sharedMaterial=byName["BedroomWall Mila"];
        camera.Render();RenderTexture.active=rt;
        var image=new Texture2D(384,384,TextureFormat.RGB24,false);image.ReadPixels(new Rect(0,0,384,384),0,0);image.Apply();
        int magenta=0,nonBackground=0;
        foreach(var pixel in image.GetPixels())
        {
            if(pixel.r>.8f&&pixel.b>.8f&&pixel.g<.1f)magenta++;
            if(pixel.r>.15f)nonBackground++;
        }
        if(magenta>0||nonBackground<1000)throw new Exception("Environment shader GPU render failed: magenta="+magenta+" visible="+nonBackground);
        File.WriteAllBytes(root+"/build/environment-native-wall.png",image.EncodeToPNG());
        lines.Add("PASS native DrawWorld wall GPU render; magenta="+magenta+" visible="+nonBackground);
        File.WriteAllLines(root+"/build/environment-gpu-validation.txt",lines);
        Debug.Log(string.Join("\n",lines));
        camera.targetTexture=null;RenderTexture.active=null;
        UnityEngine.Object.DestroyImmediate(plane);UnityEngine.Object.DestroyImmediate(cameraGO);UnityEngine.Object.DestroyImmediate(image);rt.Release();UnityEngine.Object.DestroyImmediate(rt);
        bundle.Unload(true);
    }
}
