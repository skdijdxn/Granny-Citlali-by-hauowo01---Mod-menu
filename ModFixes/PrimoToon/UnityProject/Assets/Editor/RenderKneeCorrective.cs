using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEditor.SceneManagement;

public static class RenderKneeCorrective
{
    const string Root="F:/Granny/BepInEx/plugins/CitlaliMod/";
    static string S(BinaryReader r){return System.Text.Encoding.UTF8.GetString(r.ReadBytes(r.ReadInt32()));}
    static Vector3 V(BinaryReader r){return new Vector3(r.ReadSingle(),r.ReadSingle(),r.ReadSingle());}
    static Quaternion Q(BinaryReader r){return new Quaternion(r.ReadSingle(),r.ReadSingle(),r.ReadSingle(),r.ReadSingle());}
    static void Skip(BinaryReader r,int n){r.ReadBytes(n);}
    public static void Run()
    {
        EditorSceneManager.NewScene(NewSceneSetup.EmptyScene,NewSceneMode.Single);
        QualitySettings.antiAliasing=4;RenderSettings.ambientMode=AmbientMode.Flat;RenderSettings.ambientLight=new Color(.5f,.4f,.68f);
        var root=new GameObject("BodyRoot");
        var names=new List<string>();var bones=new List<Transform>();
        var materialNames=new List<string>();var matTex=new List<int>();var textures=new List<Texture2D>();Mesh body=null;
        using(var r=new BinaryReader(new GZipStream(File.OpenRead(Root+"citlali_model.bin"),CompressionMode.Decompress)))
        {
            Skip(r,4);r.ReadInt32();r.ReadSingle();int n=r.ReadInt32();
            for(int i=0;i<n;i++)
            {
                string name=S(r);int parent=r.ReadInt32();var go=new GameObject(name);go.transform.SetParent(parent<0?root.transform:bones[parent],false);
                go.transform.localPosition=V(r);go.transform.localRotation=Q(r);go.transform.localScale=V(r);names.Add(name);bones.Add(go.transform);
            }
            n=r.ReadInt32();for(int i=0;i<n;i++){S(r);int w=r.ReadInt32(),h=r.ReadInt32();r.ReadInt32();r.ReadInt32();r.ReadInt32();byte[] data=r.ReadBytes(r.ReadInt32());var texture=new Texture2D(w,h,TextureFormat.RGBA32,false);texture.LoadRawTextureData(data);texture.Apply();textures.Add(texture);}
            n=r.ReadInt32();for(int i=0;i<n;i++){materialNames.Add(S(r));matTex.Add(r.ReadInt32());Skip(r,16);}
            n=r.ReadInt32();
            for(int i=0;i<n;i++)
            {
                string name=S(r);int count=r.ReadInt32();var v=new Vector3[count];var nor=new Vector3[count];var uv=new Vector2[count];var colors=new Color[count];var idx=new int[count*4];var weights=new float[count*4];
                for(int k=0;k<count;k++)v[k]=V(r);for(int k=0;k<count;k++)nor[k]=V(r);for(int k=0;k<count;k++)uv[k]=new Vector2(r.ReadSingle(),r.ReadSingle());Skip(r,count*8);
                for(int k=0;k<count;k++)colors[k]=new Color(r.ReadSingle(),r.ReadSingle(),r.ReadSingle(),r.ReadSingle());
                for(int k=0;k<idx.Length;k++)idx[k]=r.ReadInt32();for(int k=0;k<weights.Length;k++)weights[k]=r.ReadSingle();
                int subs=r.ReadInt32();var triangles=new List<int[]>();var mids=new List<int>();
                for(int j=0;j<subs;j++){mids.Add(r.ReadInt32());int ic=r.ReadInt32();int[] tr=new int[ic];for(int k=0;k<ic;k++)tr[k]=r.ReadInt32();triangles.Add(tr);}
                if(name!="Body")continue;
                body=new Mesh{indexFormat=IndexFormat.UInt32};body.vertices=v;body.normals=nor;body.uv=uv;body.colors=colors;body.subMeshCount=subs;
                var bw=new BoneWeight[count];for(int k=0;k<count;k++)bw[k]=new BoneWeight{boneIndex0=idx[k*4],boneIndex1=idx[k*4+1],boneIndex2=idx[k*4+2],boneIndex3=idx[k*4+3],weight0=weights[k*4],weight1=weights[k*4+1],weight2=weights[k*4+2],weight3=weights[k*4+3]};body.boneWeights=bw;
                var bind=new Matrix4x4[bones.Count];for(int k=0;k<bind.Length;k++)bind[k]=bones[k].worldToLocalMatrix*root.transform.localToWorldMatrix;body.bindposes=bind;
                for(int j=0;j<subs;j++)body.SetTriangles(triangles[j],j);
                File.WriteAllLines("F:/Temp/knee-render-materials.txt",mids.ConvertAll(x=>materialNames[x]));File.WriteAllLines("F:/Temp/knee-render-mattex.txt",mids.ConvertAll(x=>matTex[x].ToString()));
            }
        }
        using(var r=new BinaryReader(new GZipStream(File.OpenRead(Root+"Granny_Sleep.anim.bin"),CompressionMode.Decompress)))
        {
            Skip(r,4);r.ReadInt32();S(r);r.ReadSingle();r.ReadInt32();int count=r.ReadInt32();var cn=new string[count];for(int i=0;i<count;i++)cn[i]=S(r);
            for(int i=0;i<count;i++){Vector3 p=V(r);Quaternion q=Q(r);Vector3 s=V(r);int j=names.IndexOf(cn[i]);if(j<0)continue;bones[j].localPosition=p;bones[j].localRotation=q;bones[j].localScale=s;}
        }
        var bodyGo=new GameObject("Body");bodyGo.transform.SetParent(root.transform,false);var smr=bodyGo.AddComponent<SkinnedMeshRenderer>();smr.sharedMesh=body;smr.bones=bones.ToArray();smr.rootBone=bones[0];smr.quality=SkinQuality.Bone4;smr.updateWhenOffscreen=true;smr.localBounds=new Bounds(new Vector3(0,1,0),Vector3.one*10);
        var bundle=AssetBundle.LoadFromFile("F:/Granny/ModFixes/MiSide/build/miside-original-shader.bundle");var templates=new Dictionary<string,Material>();foreach(var mat in bundle.LoadAllAssets<Material>())templates[mat.name.ToLowerInvariant()]=mat;
        var actualNames=File.ReadAllLines("F:/Temp/knee-render-materials.txt");var mats=new Material[actualNames.Length];
        for(int i=0;i<mats.Length;i++){string n=actualNames[i].ToLowerInvariant();string kind=n.Contains("hair")?"hair":n.Contains("body")?"body":"cloth";if(kind=="hair"&&!templates.ContainsKey(kind))kind="hairs";mats[i]=new Material(templates[kind]);mats[i].SetFloat("_OutlineWidth",mats[i].GetFloat("_OutlineWidth")*.5f);mats[i].SetTexture("_MainTex",textures[int.Parse(File.ReadAllLines("F:/Temp/knee-render-mattex.txt")[i])]);mats[i].SetColor("_MainColor",Color.white);}
        smr.sharedMaterials=mats;
        var light=new GameObject("Key").AddComponent<Light>();light.type=LightType.Directional;light.intensity=.6f;light.transform.rotation=Quaternion.Euler(40,20,0);
        var cam=new GameObject("Camera").AddComponent<Camera>();cam.clearFlags=CameraClearFlags.SolidColor;cam.backgroundColor=new Color(.92f,.90f,.94f);cam.orthographic=true;cam.orthographicSize=.28f;cam.nearClipPlane=.001f;cam.farClipPlane=10;cam.allowHDR=false;cam.renderingPath=RenderingPath.Forward;
        Vector3 target=new Vector3(.32f,1.18f,-.1f);
        cam.transform.position=target+new Vector3(.6f,.2f,.7f);cam.transform.LookAt(target);
        for(int mode=0;mode<3;mode++)
        {
            if(mode==2)
            {
                using(var r=new BinaryReader(File.OpenRead("F:/Granny/ModFixes/MiSide/build/citlali_sleep_knees.bin")))
                {
                    Skip(r,4);r.ReadInt32();if(r.ReadInt32()!=body.vertexCount)throw new Exception("Knee vertex count");int n=r.ReadInt32();var colors=body.colors;
                    for(int j=0;j<colors.Length;j++)colors[j].b=0f;
                    for(int j=0;j<n;j++){int id=r.ReadInt32();colors[id].b=1f-r.ReadSingle();}
                    var replacement=UnityEngine.Object.Instantiate(body);replacement.colors=colors;smr.enabled=false;
                    if(File.Exists("F:/Granny/ModFixes/MiSide/build/citlali_sleep_body.bin"))using(var g=new BinaryReader(File.OpenRead("F:/Granny/ModFixes/MiSide/build/citlali_sleep_body.bin"))){g.ReadBytes(4);g.ReadInt32();if(g.ReadInt32()!=replacement.vertexCount)throw new Exception("Geom vertex count");int c=g.ReadInt32();var verts=replacement.vertices;var norms=replacement.normals;for(int k=0;k<c;k++){int vi=g.ReadInt32();verts[vi]=V(g);norms[vi]=V(g);}replacement.vertices=verts;replacement.normals=norms;}
                    
                    foreach(var mat in mats)mat.SetFloat("_VertexColorBlueAffectOutlineWitdh",1f);
                    var fixedObject=new GameObject("BodyFixed");var fixedRenderer=fixedObject.AddComponent<SkinnedMeshRenderer>();fixedRenderer.sharedMesh=replacement;fixedRenderer.bones=bones.ToArray();fixedRenderer.rootBone=bones[0];fixedRenderer.quality=SkinQuality.Bone4;fixedRenderer.updateWhenOffscreen=true;fixedRenderer.localBounds=new Bounds(new Vector3(0,1,0),Vector3.one*10);fixedRenderer.sharedMaterials=mats;
                }
            }
            foreach(var mat in mats)mat.SetFloat("_OutlineWidth",mode==1?0f:.1f);
            var rt=new RenderTexture(1400,1400,24);rt.antiAliasing=4;cam.targetTexture=rt;cam.Render();RenderTexture.active=rt;var tex=new Texture2D(1400,1400,TextureFormat.RGB24,false);tex.ReadPixels(new Rect(0,0,1400,1400),0,0);tex.Apply();File.WriteAllBytes("F:/Temp/textured-knees-native-"+(mode==0?"outline":mode==1?"nooutline":"fixed")+".png",tex.EncodeToPNG());UnityEngine.Object.DestroyImmediate(tex);cam.targetTexture=null;RenderTexture.active=null;rt.Release();UnityEngine.Object.DestroyImmediate(rt);
            cam.transform.position=target+new Vector3(-.65f,.18f,.6f);cam.transform.LookAt(target);
            rt=new RenderTexture(1400,1400,24);rt.antiAliasing=4;cam.targetTexture=rt;cam.Render();RenderTexture.active=rt;tex=new Texture2D(1400,1400,TextureFormat.RGB24,false);tex.ReadPixels(new Rect(0,0,1400,1400),0,0);tex.Apply();File.WriteAllBytes("F:/Temp/textured-knees-native-alt-"+(mode==0?"outline":mode==1?"nooutline":"fixed")+".png",tex.EncodeToPNG());UnityEngine.Object.DestroyImmediate(tex);cam.targetTexture=null;RenderTexture.active=null;rt.Release();UnityEngine.Object.DestroyImmediate(rt);
            cam.transform.position=target+new Vector3(.6f,.2f,.7f);cam.transform.LookAt(target);
        }
        bundle.Unload(false);Debug.Log("KNEE_RENDER_PASS");
    }
}
