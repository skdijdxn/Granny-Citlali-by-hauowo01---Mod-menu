using System;
using System.IO;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

public static class ValidateMiSideCompositor
{
    static readonly string Root="F:/Granny/ModFixes/MiSide/build/";
    static readonly List<string> Results=new List<string>();
    static void Check(bool condition,string message){if(!condition)throw new Exception(message);Results.Add("PASS "+message);}
    public static void Run()
    {
        MiSidePostProcessing.Log=Debug.Log;
        const int w=128,h=96;
        var input=new Texture2D(w,h,TextureFormat.RGBAHalf,false,true);
        var colors=new Color[w*h];for(int i=0;i<colors.Length;i++)colors[i]=new Color(.5f,.5f,.5f,1);
        input.SetPixels(colors);input.Apply();
        var output=Render(input,false);
        Color center=output.GetPixel(w/2,h/2);
        Check(Mathf.Abs(center.r-.49895f)<.015f&&Mathf.Abs(center.g-.49905f)<.015f&&Mathf.Abs(center.b-.5125f)<.015f,"native LUT/Uber effective lift preserves neutral brightness and blue shadow tint; actual="+center);
        float variation=0;foreach(var c in output.GetPixels())variation=Mathf.Max(variation,Mathf.Abs(c.r-center.r)+Mathf.Abs(c.g-center.g)+Mathf.Abs(c.b-center.b));
        Check(variation<.015f,"uniform source remains uniform; no black border/triangle seam");UnityEngine.Object.DestroyImmediate(output);
        for(int y=0;y<h;y++)for(int x=0;x<w;x++)colors[y*w+x]=y<h/2?(x<w/2?new Color(.6f,.15f,.1f,1):new Color(.1f,.6f,.15f,1)):(x<w/2?new Color(.15f,.1f,.6f,1):new Color(.6f,.6f,.15f,1));
        input.SetPixels(colors);input.Apply();output=Render(input,false);
        Color bl=output.GetPixel(16,16),br=output.GetPixel(w-16,16),tl=output.GetPixel(16,h-16),tr=output.GetPixel(w-16,h-16);
        Check(bl.r>bl.b*2&&br.g>br.r*2&&tl.b>tl.r*2&&tr.r>tr.b*2&&tr.g>tr.b*2,"asymmetric quadrants retain orientation through fullscreen triangle+Uber");
        File.WriteAllBytes(Root+"port-pp-orientation.png",output.EncodeToPNG());UnityEngine.Object.DestroyImmediate(output);
        for(int y=0;y<h;y++)for(int x=0;x<w;x++)colors[y*w+x]=(Mathf.Abs(x-w/2)<4&&Mathf.Abs(y-h/2)<4)?new Color(4,4,4,1):new Color(.05f,.05f,.05f,1);
        input.SetPixels(colors);input.Apply();output=Render(input,false);
        Color halo=output.GetPixel(w/2+14,h/2),background=output.GetPixel(8,8),core=output.GetPixel(w/2,h/2);
        Check(halo.grayscale>background.grayscale+.01f&&core.grayscale>.8f,"original Bloom pyramid produces HDR highlight halo; halo="+halo+" background="+background);
        File.WriteAllBytes(Root+"port-pp-bloom.png",output.EncodeToPNG());UnityEngine.Object.DestroyImmediate(output);
        for(int i=0;i<colors.Length;i++)colors[i]=new Color(.5f,.5f,.5f,1);input.SetPixels(colors);input.Apply();
        var depth=new Texture2D(w,h,TextureFormat.RFloat,false,true);var dp=new Color[w*h];for(int y=0;y<h;y++)for(int x=0;x<w;x++)dp[y*w+x]=new Color(x<w/2?.8f:.2f,0,0,1);depth.SetPixels(dp);depth.Apply();
        Shader.SetGlobalTexture("_CameraDepthTexture",depth);Shader.SetGlobalTexture("_CameraGBufferTexture2",Texture2D.normalTexture);
        Shader.SetGlobalVector("_ZBufferParams",new Vector4(1,5,10,0));
        output=Render(input,true);float min=1,max=0;for(int x=w/2-3;x<w/2+3;x++){float l=output.GetPixel(x,h/2).grayscale;min=Mathf.Min(min,l);max=Mathf.Max(max,l);}
        Check(output.GetPixel(10,10).grayscale>.2f,"native Sobel preserves flat areas");
        Check(min<output.GetPixel(10,10).grayscale-.1f,"native Sobel darkens synthetic depth discontinuity; edge="+min+".."+max);
        File.WriteAllBytes(Root+"port-pp-sobel.png",output.EncodeToPNG());UnityEngine.Object.DestroyImmediate(output);UnityEngine.Object.DestroyImmediate(depth);UnityEngine.Object.DestroyImmediate(input);
        File.WriteAllLines(Root+"port-pp-gpu-validation.txt",Results);Debug.Log(string.Join("\n",Results));MiSidePostProcessing.Release();
    }
    static Texture2D Render(Texture2D input,bool outlines)
    {
        int w=input.width,h=input.height;var source=new RenderTexture(w,h,0,RenderTextureFormat.ARGBHalf,RenderTextureReadWrite.Linear);source.Create();var target=new RenderTexture(w,h,0,RenderTextureFormat.ARGBHalf,RenderTextureReadWrite.Linear);target.Create();Graphics.Blit(input,source);
        var cb=new CommandBuffer();cb.SetGlobalVector("_ScreenParams",new Vector4(w,h,1+1f/w,1+1f/h));
        MiSidePostProcessing.Build(cb,new RenderTargetIdentifier(source),new RenderTargetIdentifier(target),w,h,outlines);Graphics.ExecuteCommandBuffer(cb);cb.Release();
        RenderTexture.active=target;var output=new Texture2D(w,h,TextureFormat.RGBAHalf,false,true);output.ReadPixels(new Rect(0,0,w,h),0,0);output.Apply();RenderTexture.active=null;source.Release();target.Release();UnityEngine.Object.DestroyImmediate(source);UnityEngine.Object.DestroyImmediate(target);return output;
    }
}
