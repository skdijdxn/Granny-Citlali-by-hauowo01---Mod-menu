using System;
using System.Collections.Generic;
using System.IO;
using BepInEx;
using BepInEx.Unity.IL2CPP;
using Il2CppInterop.Runtime;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.PostProcessing;

[BepInPlugin("com.citlali.renderdiagnostics", "Citlali Render Diagnostics", "1.4.0")]
public sealed class RenderDiagnosticPlugin : BasePlugin
{
    public override void Load()
    {
        RenderDiagnostic.Logger=Log;
        Log.LogInfo("[RenderCheck v1.4.0] source=2026-11-17-baked-preview-ao-freeze command="+RenderDiagnostic.CommandPath);
        var component=AddComponent<RenderDiagnostic>();
        Log.LogInfo("[RenderCheck v1.4.0] diagnostic behaviour attached id="+component.GetInstanceID());
    }
}

public sealed class RenderDiagnostic : MonoBehaviour
{
    internal static BepInEx.Logging.ManualLogSource Logger;
    internal static string CommandPath => System.IO.Path.Combine(BepInEx.Paths.PluginPath,"CitlaliMod","render-diagnostic-command.txt");
    private float nextDump,nextCommand;
    private bool started;
    private string scene="";
    private readonly HashSet<int> seen=new HashSet<int>();
    private readonly Dictionary<int,RenderingPath> originalPaths=new Dictionary<int,RenderingPath>();
    private readonly Dictionary<int,Behaviour> disabledEffects=new Dictionary<int,Behaviour>();
    private readonly Dictionary<int,Material> debugMaterials=new Dictionary<int,Material>();
    private readonly Dictionary<int,float> debugValues=new Dictionary<int,float>();
    private GameObject preview;
    private Vector3 previewScale;
    private float previewAngle;
    private float previewHorizontalOffset;
    private float previewDistance=4;
    private bool frozen;
    private bool inspectionView;
    private Vector3 inspectionPosition;
    private Quaternion inspectionRotation;
    private float originalTimeScale;
    private readonly List<Mesh> previewMeshes=new List<Mesh>();
    private readonly Dictionary<int,PostProcessingProfile> aoProfiles=new Dictionary<int,PostProcessingProfile>();
    private readonly Dictionary<int,bool> aoOriginalEnabled=new Dictionary<int,bool>();
    private readonly Dictionary<int,bool> aoOriginalForward=new Dictionary<int,bool>();
    public RenderDiagnostic(IntPtr p):base(p){}
    private static string ObjectPath(Transform t){var s=t.name;while(t.parent!=null){t=t.parent;s=t.name+"/"+s;}return s;}
    private static Camera ActiveCamera()
    {
        Camera best=null;
        foreach(var c in Camera.allCameras)
        {
            if(c==null||!c.enabled||!c.gameObject.activeInHierarchy||c.cameraType!=CameraType.Game||c.targetTexture!=null)continue;
            if(best==null||c.pixelRect.width*c.pixelRect.height>best.pixelRect.width*best.pixelRect.height||
                c.pixelRect.width*c.pixelRect.height==best.pixelRect.width*best.pixelRect.height&&c.depth>best.depth)best=c;
        }
        return best;
    }
    private static bool BoundsOf(GameObject root,out Bounds bounds)
    {
        bounds=new Bounds();bool found=false;
        foreach(var r in root.GetComponentsInChildren<Renderer>())
        {
            if(!r.enabled||!r.gameObject.activeInHierarchy)continue;
            if(!found){bounds=r.bounds;found=true;}else bounds.Encapsulate(r.bounds);
        }
        return found;
    }
    private void ClearPreview()
    {
        if(preview!=null)UnityEngine.Object.Destroy(preview);
        foreach(var mesh in previewMeshes)if(mesh!=null)UnityEngine.Object.Destroy(mesh);
        previewMeshes.Clear();previewAngle=0;previewHorizontalOffset=0;previewDistance=4;
        preview=null;
    }
    private void CreatePreview()
    {
        ClearPreview();var camera=ActiveCamera();
        if(camera==null)throw new InvalidOperationException("No active Game camera without target texture.");
        SkinnedMeshRenderer source=null;
        foreach(var r in UnityEngine.Object.FindObjectsOfType<SkinnedMeshRenderer>())
            if(r.enabled&&r.gameObject.activeInHierarchy&&r.name=="Body"&&r.transform.parent!=null&&r.transform.parent.name.StartsWith("Citlali_")){source=r;break;}
        if(source==null)throw new InvalidOperationException("No active Citlali Body renderer found.");
        // Copy actual deformed vertices. Instantiating the skinned hierarchy
        // leaves external Granny bones attached and produces invalid bounds.
        var sourceRoot=source.transform.parent;
        preview=new GameObject("CitlaliRenderPreview");
        preview.transform.position=sourceRoot.position;
        preview.transform.rotation=sourceRoot.rotation;
        var copied=0;
        foreach(var renderer in sourceRoot.GetComponentsInChildren<SkinnedMeshRenderer>())
        {
            if(!renderer.enabled||!renderer.gameObject.activeInHierarchy||renderer.sharedMesh==null)continue;
            var mesh=new Mesh();mesh.name="RenderPreview_"+renderer.name;
            renderer.BakeMesh(mesh,false);mesh.RecalculateBounds();previewMeshes.Add(mesh);
            var part=new GameObject(renderer.name);part.layer=renderer.gameObject.layer;
            part.transform.SetParent(preview.transform,false);
            part.transform.position=renderer.transform.position;
            part.transform.rotation=renderer.transform.rotation;
            // BakeMesh(false) excludes transform scale, which this static copy
            // retains exactly once.
            part.transform.localScale=renderer.transform.lossyScale;
            var filter=part.AddComponent<MeshFilter>();filter.sharedMesh=mesh;
            var copy=part.AddComponent<MeshRenderer>();copy.sharedMaterials=renderer.sharedMaterials;
            copy.shadowCastingMode=renderer.shadowCastingMode;copy.receiveShadows=renderer.receiveShadows;
            copied++;
        }
        if(!BoundsOf(preview,out var bounds)||bounds.size.y<0.01f)throw new InvalidOperationException("Preview renderer bounds are empty.");
        var viewHeight=camera.orthographic?camera.orthographicSize*2:8*Mathf.Tan(camera.fieldOfView*Mathf.Deg2Rad*0.5f);
        var desiredHeight=Mathf.Min(viewHeight*0.72f,3.0f);
        preview.transform.localScale*=desiredHeight/bounds.size.y;previewScale=preview.transform.localScale;
        FollowPreview();
        Logger.LogInfo("[RenderCheck] baked preview created camera="+ObjectPath(camera.transform)+" renderers="+copied+" originalHeight="+bounds.size.y+" displayHeight="+desiredHeight+" distance=4 orientation="+preview.transform.rotation);
    }
    private void FollowPreview()
    {
        if(preview==null)return;
        var camera=ActiveCamera();if(camera==null)return;
        preview.transform.localScale=previewScale*(camera.orthographic?1:previewDistance/4);
        var towardCamera=-camera.transform.forward;towardCamera.y=0;
        if(towardCamera.sqrMagnitude>0.001f)
            preview.transform.rotation=Quaternion.LookRotation(towardCamera.normalized,Vector3.up)*Quaternion.Euler(0,previewAngle,0);
        if(BoundsOf(preview,out var bounds))preview.transform.position+=camera.transform.position+camera.transform.forward*previewDistance+camera.transform.right*previewHorizontalOffset*(camera.orthographic?1:previewDistance/4)-bounds.center;
    }
    public void LateUpdate()
    {
        if(inspectionView){var camera=ActiveCamera();if(camera!=null){camera.transform.position=inspectionPosition;camera.transform.rotation=inspectionRotation;}}
        try{FollowPreview();}catch(Exception e){Logger.LogWarning("[RenderCheck] preview follow: "+e.Message);ClearPreview();}
    }
    private void CameraPath(RenderingPath path)
    {
        foreach(var c in Camera.allCameras)
        {
            if(c.cameraType!=CameraType.Game)continue;
            if(!originalPaths.ContainsKey(c.GetInstanceID()))originalPaths[c.GetInstanceID()]=c.renderingPath;
            c.renderingPath=path;Logger.LogInfo("[RenderCheck] camera path "+ObjectPath(c.transform)+" requested="+path+" actual="+c.actualRenderingPath);
        }
    }
    private void Freeze(bool enabled)
    {
        if(enabled&&!frozen){originalTimeScale=Time.timeScale;frozen=true;Time.timeScale=0;}
        if(!enabled&&frozen){frozen=false;Time.timeScale=originalTimeScale;}
        Logger.LogInfo("[RenderCheck] frozen="+frozen+" timeScale="+Time.timeScale+" originalTimeScale="+originalTimeScale);
    }
    private void PreviewDistance(float distance)
    {
        previewDistance=distance;FollowPreview();
        Logger.LogInfo("[RenderCheck] preview distance="+previewDistance+" framingScale="+previewDistance/4);
    }
    private static bool RelevantEffect(string name)
    {
        return name=="UnityEngine.Rendering.PostProcessing.PostProcessLayer"||name.StartsWith("UnityStandardAssets.ImageEffects.")||
            name.EndsWith(".PostProcessLayer")||name.EndsWith(".PostProcessingBehaviour")||name.EndsWith(".ScreenSpaceAmbientOcclusion")||
            name.EndsWith(".ScreenSpaceReflection")||name.EndsWith(".MotionBlur")||name.EndsWith(".TemporalAntialiasing")||name.EndsWith(".GlobalFog");
    }
    private void EffectsOff()
    {
        foreach(var c in Camera.allCameras)
            foreach(var component in c.gameObject.GetComponents(Il2CppType.Of<Component>()))
            {
                if(component==null)continue;
                var name=component.GetIl2CppType().FullName;var behaviour=component.TryCast<Behaviour>();
                if(behaviour==null||!behaviour.enabled||!RelevantEffect(name))continue;
                disabledEffects[behaviour.GetInstanceID()]=behaviour;behaviour.enabled=false;
                Logger.LogInfo("[RenderCheck] disabled camera effect "+name+" on "+ObjectPath(c.transform));
            }
        Logger.LogInfo("[RenderCheck] effects-off count="+disabledEffects.Count);
    }
    private void EffectsOn()
    {
        foreach(var pair in disabledEffects)if(pair.Value!=null)pair.Value.enabled=true;
        Logger.LogInfo("[RenderCheck] restored camera effects count="+disabledEffects.Count);disabledEffects.Clear();
    }
    private void AmbientOcclusionCommand(string command)
    {
        if(command=="ao-restore")
        {
            foreach(var pair in aoProfiles)
            {
                if(pair.Value==null)continue;
                var model=pair.Value.ambientOcclusion;
                model.enabled=aoOriginalEnabled[pair.Key];
                var settings=model.settings;settings.forceForwardCompatibility=aoOriginalForward[pair.Key];model.settings=settings;
                Logger.LogInfo("[RenderCheck] restored AO profile="+pair.Value.name+" enabled="+model.enabled+" forward="+settings.forceForwardCompatibility);
            }
            aoProfiles.Clear();aoOriginalEnabled.Clear();aoOriginalForward.Clear();return;
        }
        foreach(var c in Camera.allCameras)
            foreach(var component in c.gameObject.GetComponents(Il2CppType.Of<Component>()))
            {
                var effect=component.TryCast<PostProcessingBehaviour>();
                if(effect==null||effect.profile==null)continue;
                var profile=effect.profile;var model=profile.ambientOcclusion;var settings=model.settings;var id=profile.GetInstanceID();
                if(!aoProfiles.ContainsKey(id)){aoProfiles[id]=profile;aoOriginalEnabled[id]=model.enabled;aoOriginalForward[id]=settings.forceForwardCompatibility;}
                if(command=="ao-off")model.enabled=false;
                if(command=="ao-on")model.enabled=true;
                if(command=="ao-forward")settings.forceForwardCompatibility=true;
                if(command=="ao-deferred")settings.forceForwardCompatibility=false;
                model.settings=settings;
                Logger.LogInfo("[RenderCheck] AO command="+command+" camera="+ObjectPath(c.transform)+" profile="+profile.name+" enabled="+model.enabled+" intensity="+settings.intensity+" radius="+settings.radius+" forceForwardCompatibility="+settings.forceForwardCompatibility+" ambientOnly="+settings.ambientOnly+" highPrecision="+settings.highPrecision);
            }
    }
    private void DumpProfile(Component component,Camera camera)
    {
        var effect=component.TryCast<PostProcessingBehaviour>();if(effect==null||effect.profile==null)return;
        var p=effect.profile;var ao=p.ambientOcclusion;var s=ao.settings;
        Logger.LogInfo("[RenderCheck] post profile="+p.name+" camera="+ObjectPath(camera.transform)+" AO="+ao.enabled+" intensity="+s.intensity+" radius="+s.radius+" samples="+s.sampleCount+" forceForwardCompatibility="+s.forceForwardCompatibility+" ambientOnly="+s.ambientOnly+" highPrecision="+s.highPrecision+" AA="+p.antialiasing.enabled+" method="+p.antialiasing.settings.method+" SSR="+p.screenSpaceReflection.enabled+" motionBlur="+p.motionBlur.enabled);
    }
    private void DebugDiffuse(bool enabled)
    {
        foreach(var r in UnityEngine.Object.FindObjectsOfType<Renderer>())foreach(var m in r.sharedMaterials)
        {
            if(m==null||!m.name.StartsWith("Citlali_")||!m.HasProperty("_ReturnDiffuseRGB"))continue;
            var id=m.GetInstanceID();
            if(enabled&&!debugMaterials.ContainsKey(id)){debugMaterials[id]=m;debugValues[id]=m.GetFloat("_ReturnDiffuseRGB");}
            if(enabled)m.SetFloat("_ReturnDiffuseRGB",1);
        }
        if(!enabled){foreach(var pair in debugMaterials)if(pair.Value!=null)pair.Value.SetFloat("_ReturnDiffuseRGB",debugValues[pair.Key]);debugMaterials.Clear();debugValues.Clear();}
        Logger.LogInfo("[RenderCheck] diffuse debug="+enabled);
    }
    private void Command(string command)
    {
        Logger.LogInfo("[RenderCheck] consuming command="+command+" file="+CommandPath);
        switch(command)
        {
            case "renderers":DumpVisibleRenderers();break;
            case "kitchen":Freeze(true);inspectionView=true;inspectionPosition=new Vector3(13.8f,17.1f,5.775f);inspectionRotation=Quaternion.LookRotation(Vector3.right,Vector3.up);break;
            case "bedroom":Freeze(true);inspectionView=true;inspectionPosition=new Vector3(13.75f,23.82f,-7.16f);inspectionRotation=Quaternion.LookRotation(Vector3.left,Vector3.up);break;
            case "view-clear":inspectionView=false;Freeze(false);break;
            case "vas-matte":
                foreach(var r in UnityEngine.Object.FindObjectsOfType<Renderer>())
                    if(r.name=="Vas")
                    {
                        var original=r.sharedMaterial;
                        var shader=Shader.Find("Legacy Shaders/Diffuse");
                        if(shader==null)shader=Shader.Find("Standard");
                        var m=new Material(shader);m.mainTexture=original.mainTexture;m.color=Color.white;
                        m.mainTextureScale=original.mainTextureScale;m.mainTextureOffset=original.mainTextureOffset;
                        if(m.HasProperty("_Glossiness"))m.SetFloat("_Glossiness",0);
                        if(m.HasProperty("_Metallic"))m.SetFloat("_Metallic",0);
                        r.sharedMaterial=m;r.SetPropertyBlock(null);
                        Logger.LogInfo("[RenderCheck] matte bottle shader="+shader.name);
                    }
                break;
            case "vas-off":SetWineBottleVisible(false);break;
            case "vas-on":SetWineBottleVisible(true);break;
            case "preview":CreatePreview();break;
            case "preview-turn":if(preview!=null){previewAngle+=90;FollowPreview();Logger.LogInfo("[RenderCheck] preview angle="+previewAngle);}break;
            case "preview-left":previewHorizontalOffset=-1;FollowPreview();break;
            case "preview-right":previewHorizontalOffset=1;FollowPreview();break;
            case "preview-center":previewHorizontalOffset=0;FollowPreview();break;
            case "preview-near":PreviewDistance(1.5f);break;
            case "preview-far":PreviewDistance(4);break;
            case "freeze":Freeze(true);break;
            case "thaw":Freeze(false);break;
            case "clear":ClearPreview();break;
            case "dump":seen.Clear();nextDump=0;break;
            case "forward":CameraPath(RenderingPath.Forward);break;
            case "deferred":CameraPath(RenderingPath.DeferredShading);break;
            case "path-restore":foreach(var c in Camera.allCameras)if(originalPaths.TryGetValue(c.GetInstanceID(),out var path))c.renderingPath=path;originalPaths.Clear();break;
            case "effects-off":EffectsOff();break;
            case "effects-on":EffectsOn();break;
            case "ao-off":case "ao-on":case "ao-forward":case "ao-deferred":case "ao-restore":AmbientOcclusionCommand(command);break;
            case "debug-diffuse":DebugDiffuse(true);break;
            case "debug-off":DebugDiffuse(false);break;
            default:Logger.LogWarning("[RenderCheck] unknown command: "+command);break;
        }
    }
    private void DumpVisibleRenderers()
    {
        var camera=ActiveCamera();if(camera==null)return;
        var lines=new List<string>();
        lines.Add("Camera "+ObjectPath(camera.transform)+" pos="+camera.transform.position+" forward="+camera.transform.forward);
        var renderers=new List<Renderer>();
        foreach(var r in UnityEngine.Object.FindObjectsOfType<Renderer>())
            if(r.enabled&&r.gameObject.activeInHierarchy&&(camera.cullingMask&(1<<r.gameObject.layer))!=0)renderers.Add(r);
        renderers.Sort((a,b)=>Vector3.Distance(camera.transform.position,a.bounds.center).CompareTo(Vector3.Distance(camera.transform.position,b.bounds.center)));
        foreach(var r in renderers)
        {
            var b=r.bounds;var v=camera.WorldToViewportPoint(b.center);
            if(v.z < -b.extents.magnitude)continue;
            var s="id="+r.GetInstanceID()+" path="+ObjectPath(r.transform)+" type="+r.GetIl2CppType().FullName+" center="+b.center+" size="+b.size+" viewport="+v+" layer="+r.gameObject.layer;
            foreach(var m in r.sharedMaterials)
            {
                if(m==null)continue;s+=" | mat="+m.name+" shader="+m.shader.name+" queue="+m.renderQueue;
                foreach(var p in new[]{"_Color","_EmissionColor","_TintColor"})if(m.HasProperty(p))s+=" "+p+"="+m.GetColor(p);
                if(m.mainTexture!=null)s+=" tex="+m.mainTexture.name;
            }
            lines.Add(s);
        }
        File.WriteAllLines(System.IO.Path.Combine(BepInEx.Paths.GameRootPath,"ModFixes","MiSide","build","runtime-renderers.txt"),lines);
        Logger.LogInfo("[RenderCheck] wrote visible renderer candidates="+lines.Count);
    }
    private void SetWineBottleVisible(bool visible)
    {
        var found=0;
        foreach(var renderer in UnityEngine.Object.FindObjectsOfType<Renderer>())
        {
            if(renderer.name!="Vas")continue;
            var useful=false;
            for(var t=renderer.transform.parent;t!=null;t=t.parent)if(t.name=="UsefulObjects"){useful=true;break;}
            if(!useful)continue;
            renderer.enabled=visible;found++;
        }
        Logger.LogInfo("[RenderCheck] wine bottle visible="+visible+" renderers="+found);
    }
    public void Update()
    {
        if(!started){started=true;Logger.LogInfo("[RenderCheck v1.4.0] first Update command="+CommandPath);}
        if(frozen)Time.timeScale=0;
        try
        {
            if(Time.unscaledTime>=nextCommand)
            {
                nextCommand=Time.unscaledTime+0.25f;
                if(File.Exists(CommandPath)){var command=File.ReadAllText(CommandPath).Trim();File.Delete(CommandPath);Command(command);}
            }
            var active=SceneManager.GetActiveScene().name;
            if(active!=scene){scene=active;seen.Clear();ClearPreview();}
            if(Time.unscaledTime<nextDump)return;nextDump=Time.unscaledTime+3;
            foreach(var r in UnityEngine.Object.FindObjectsOfType<Renderer>())
            {
                if(!r.enabled)continue;
                foreach(var m in r.sharedMaterials)
                {
                    if(m==null||!m.name.StartsWith("Citlali_")||!seen.Add(m.GetInstanceID()))continue;
                    var props="";foreach(var p in new[]{"_ZWrite","_ZTest","_SrcBlend","_DstBlend","_MainTexAlphaUse","_Cull"})if(m.HasProperty(p))props+=" "+p+"="+m.GetFloat(p);
                    Logger.LogInfo("[RenderCheck] "+scene+" "+ObjectPath(r.transform)+" mat="+m.name+" shader="+m.shader.name+" queue="+m.renderQueue+props+" cast="+r.shadowCastingMode+" receive="+r.receiveShadows+" layer="+r.gameObject.layer);
                }
            }
            if(seen.Count==0||seen.Contains(-1))return;seen.Add(-1);
            foreach(var c in Camera.allCameras)
            {
                Logger.LogInfo("[RenderCheck] camera "+ObjectPath(c.transform)+" enabled="+c.enabled+" path="+c.renderingPath+" actual="+c.actualRenderingPath+" depth="+c.depthTextureMode+" mask="+c.cullingMask);
                foreach(var component in c.gameObject.GetComponents(Il2CppType.Of<Component>()))
                {
                    if(component==null)continue;var behaviour=component.TryCast<Behaviour>();
                    Logger.LogInfo("[RenderCheck] native camera component "+component.GetIl2CppType().FullName+" enabled="+(behaviour==null?"n/a":behaviour.enabled.ToString()));
                    DumpProfile(component,c);
                }
            }
            foreach(var l in UnityEngine.Object.FindObjectsOfType<Light>())if(l.enabled&&l.gameObject.activeInHierarchy)
                Logger.LogInfo("[RenderCheck] light "+ObjectPath(l.transform)+" type="+l.type+" mode="+l.renderMode+" intensity="+l.intensity+" shadows="+l.shadows+" range="+l.range+" pos="+l.transform.position);
            Logger.LogInfo("[RenderCheck] quality shadows="+QualitySettings.shadows+" shadowDistance="+QualitySettings.shadowDistance+" pixelLights="+QualitySettings.pixelLightCount);
        }
        catch(Exception e){Logger.LogWarning("[RenderCheck] "+e);}
    }
}
