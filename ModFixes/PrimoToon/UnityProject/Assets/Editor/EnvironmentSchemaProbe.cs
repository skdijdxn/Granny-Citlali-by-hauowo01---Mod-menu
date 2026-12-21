using System.IO;
using UnityEditor;
using UnityEngine;

public static class EnvironmentSchemaProbe
{
    public static void Run()
    {
        const string path="Assets/EnvironmentSchema";
        if(!AssetDatabase.IsValidFolder(path))AssetDatabase.CreateFolder("Assets","EnvironmentSchema");
        var texture=new Texture2D(4,4,TextureFormat.RGBA32,false);
        texture.name="SchemaTexture";
        AssetDatabase.CreateAsset(texture,path+"/Texture.asset");
        var mesh=new Mesh{name="SchemaMesh"};
        mesh.vertices=new[]{Vector3.zero,Vector3.right,Vector3.up};
        mesh.triangles=new[]{0,1,2};
        AssetDatabase.CreateAsset(mesh,path+"/Mesh.asset");
        var go=new GameObject("SchemaParticles");go.AddComponent<ParticleSystem>();
        PrefabUtility.SaveAsPrefabAsset(go,path+"/Particles.prefab");
        Object.DestroyImmediate(go);
        AssetDatabase.SaveAssets();
        var build=new AssetBundleBuild{assetBundleName="schema.bundle",assetNames=new[]{path+"/Texture.asset",path+"/Mesh.asset",path+"/Particles.prefab"}};
        string output="F:/Granny/ModFixes/MiSide/build/schema";Directory.CreateDirectory(output);
        BuildPipeline.BuildAssetBundles(output,new[]{build},BuildAssetBundleOptions.ChunkBasedCompression,BuildTarget.StandaloneWindows64);
    }
}
