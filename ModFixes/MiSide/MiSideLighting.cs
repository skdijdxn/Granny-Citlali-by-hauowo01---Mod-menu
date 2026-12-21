using System;
using System.Collections.Generic;
using System.IO;
using BepInEx;
using Il2CppInterop.Runtime;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;

// Source: MiSideFull_Data/level21, Scene 19 - Glasses (Mila 1.0F).
// Keep the source light types, colors, intensities, direction and shadow modes;
// only the room anchor and radius follow the target game's world-unit scale.
// Also converts eligible opaque Granny world MeshRenderer materials to MiSide's Aihasto/DrawWorld shading.
internal static class MiSideLighting
{
    private static readonly Color MilaAmbient = new Color(.5035905242f, .4078431427f, .6784313917f, 1);
    private static readonly Color MilaSun = new Color(1, .5117959380f, 0, 1);
    internal static readonly Color MilaBedroomFill = new Color(1, .7612346411f, .0801886916f, 1);
    private static readonly Quaternion MilaSunRotation = new Quaternion(.3368240595f, .1631759107f, -.0593911596f, .9254166484f);
    private static readonly string[] ExcludedKeywords = {
        "glass", "mirror", "water", "window", "blood", "spider_web", "spiderweb",
        "overlay", "flare", "laser", "shadow", "font", "sprite", "citlali",
        "blackscreen", "stoplight", "bulbglow", "lightbeam", "larmlampa",
        "helptext", "fivedaystext", "leavehousetext", "textmessage"
    };

    private sealed class RoomFill
    {
        internal Light Light;
        internal Vector3 Target, Position;
        internal bool Anchored;
    }

    private static Light sun, menuHallFill;
    private static readonly RoomFill CameraFill = new RoomFill(), CharacterFill = new RoomFill();
    private static readonly Dictionary<int, Light> OriginalLights = new Dictionary<int, Light>();
    private static readonly Dictionary<int, bool> OriginalLightEnabled = new Dictionary<int, bool>();
    private static readonly Dictionary<int, Material> WorldConverted = new Dictionary<int, Material>();
    private static readonly Dictionary<int, MeshRenderer> ConvertedRenderers = new Dictionary<int, MeshRenderer>();
    private static readonly Dictionary<int, Material[]> RendererOriginals = new Dictionary<int, Material[]>();
    private static readonly HashSet<int> CheckedRendererIds = new HashSet<int>();
    private static bool prefabsConverted;
    private static float nextPosition;
    private static int sceneHandle = int.MinValue;
    private static int sceneScanPasses;
    private static float scale = 1;

    internal static void ApplyScene()
    {
        var scene = SceneManager.GetActiveScene();
        if (sceneHandle != scene.handle)
        {
            RestoreMaterials();
            ClearDynamicFills();
            if (menuHallFill != null) { UnityEngine.Object.Destroy(menuHallFill.gameObject); menuHallFill = null; }
            CheckedRendererIds.Clear();
            sceneHandle = scene.handle;
            sceneScanPasses = 0;
            scale = scene.name == "Menu" || scene.name == "SplashScreen" ? 1 : 4;
            CameraFill.Anchored = CharacterFill.Anchored = false;
            nextPosition = 0;
            PruneLights();
        }
        ApplyAmbient();
        EnsureSun();

        // Pass 1 (scene load): convert ALL active AND inactive MeshRenderers (including HandHoldObjects,
        // MomPlace, Tavelspak, and hidden item spawns) in ONE sweep so nothing ever turns black!
        // Pass 2 & subsequent 5s maintenance passes: O(1) active-only check using CheckedRendererIds!
        var drawWorldTemplate = MiSideEnvironment.DrawWorldTemplate;
        if (sceneScanPasses == 0)
        {
            sceneScanPasses++;
            var allLights = Resources.FindObjectsOfTypeAll(Il2CppType.Of<Light>());
            if (allLights != null)
            {
                for (int i = 0; i < allLights.Length; i++)
                {
                    var light = allLights[i]?.TryCast<Light>();
                    if (light == null || light.gameObject == null || light.gameObject.scene.handle != sceneHandle || Owned(light)) continue;
                    int id = light.GetInstanceID();
                    if (!OriginalLights.ContainsKey(id))
                    {
                        OriginalLights[id] = light;
                        OriginalLightEnabled[id] = light.enabled;
                    }
                    light.enabled = false;
                }
            }

            var allRends = Resources.FindObjectsOfTypeAll(Il2CppType.Of<MeshRenderer>());
            if (allRends != null)
            {
                bool doPrefabs = !prefabsConverted && drawWorldTemplate != null;
                for (int i = 0; i < allRends.Length; i++)
                {
                    var renderer = allRends[i]?.TryCast<MeshRenderer>();
                    if (renderer == null || renderer.gameObject == null) continue;
                    int rHandle = renderer.gameObject.scene.handle;
                    if (rHandle == sceneHandle)
                    {
                        int rid = renderer.GetInstanceID();
                        if (!CheckedRendererIds.Add(rid)) continue;
                        if (drawWorldTemplate == null || !RendererEligible(renderer)) continue;
                        ConvertRendererMaterials(renderer, drawWorldTemplate);
                    }
                    else if (doPrefabs && !renderer.gameObject.scene.IsValid())
                    {
                        // Pre-convert pickup/drop PREFAB assets ONCE so Unity Instantiate() on Space (drop)
                        // spawns already using Aihasto/DrawWorld with ZERO black flash on frame 0!
                        if (RendererEligible(renderer))
                            ConvertPrefabMaterials(renderer, drawWorldTemplate);
                    }
                }
                if (doPrefabs) prefabsConverted = true;
            }
            MiSideCeilingFans.Log = message => UnityEngine.Debug.Log("[MiSide] " + message);
            MiSideCeilingFans.Ensure(scale);
        }
        else
        {
            if (sceneScanPasses < 3)
            {
                sceneScanPasses++;
                foreach (var light in UnityEngine.Object.FindObjectsOfType<Light>())
                {
                    if (Owned(light)) continue;
                    int id = light.GetInstanceID();
                    if (!OriginalLights.ContainsKey(id))
                    {
                        OriginalLights[id] = light;
                        OriginalLightEnabled[id] = light.enabled;
                    }
                    light.enabled = false;
                }
                MiSideCeilingFans.Ensure(scale);
            }
            else
            {
                foreach (var light in OriginalLights.Values)
                    if (light != null && light.enabled) light.enabled = false;
            }
            ConvertNewActiveRenderers();
        }
        Tick();
    }

    internal static void ConvertNewActiveRenderers()
    {
        var drawWorldTemplate = MiSideEnvironment.DrawWorldTemplate;
        if (drawWorldTemplate == null) return;
        foreach (var renderer in UnityEngine.Object.FindObjectsOfType<MeshRenderer>())
        {
            if (renderer == null) continue;
            int rid = renderer.GetInstanceID();
            if (!CheckedRendererIds.Add(rid)) continue;
            if (!RendererEligible(renderer)) continue;
            ConvertRendererMaterials(renderer, drawWorldTemplate);
        }
    }

    private static bool ContainsExcluded(string lowerName)
    {
        for (int i = 0; i < ExcludedKeywords.Length; i++)
            if (lowerName.Contains(ExcludedKeywords[i])) return true;
        return false;
    }

    private static bool RendererEligible(MeshRenderer renderer)
    {
        string rname = renderer.name;
        // Fast O(1) skip for MiSide-authored DrawWorld/RealToon renderers,
        // while ALLOWING MiSide_Furniture_* and MiSide_MomPlace* which still use Granny's Standard materials!
        if (rname.StartsWith("MiSide_", StringComparison.Ordinal) &&
            !rname.StartsWith("MiSide_Furniture_", StringComparison.Ordinal) &&
            !rname.StartsWith("MiSide_MomPlace", StringComparison.Ordinal) &&
            !rname.StartsWith("MiSide_BackYardClean", StringComparison.Ordinal))
            return false;
        if (MiSideOroronHologram.IsOroronTransform(renderer.transform)) return false;
        for (var t = renderer.transform; t != null; t = t.parent)
            if (t.name.StartsWith("Citlali_", StringComparison.Ordinal)) return false;
        if (ContainsExcluded(rname.ToLowerInvariant())) return false;
        return true;
    }

    private static bool MaterialEligible(Material material)
    {
        if (material == null) return false;
        if (material.name.StartsWith("MiSide_", StringComparison.Ordinal)) return false;
        var shader = material.shader;
        if (shader == null) return false;
        string sname = shader.name;
        if (sname == "Aihasto/DrawWorld" ||
            sname.StartsWith("MiSide/", StringComparison.Ordinal) ||
            sname.StartsWith("RealToon", StringComparison.Ordinal) ||
            sname.StartsWith("UI/", StringComparison.Ordinal) ||
            sname.StartsWith("Sprites/", StringComparison.Ordinal) ||
            sname.StartsWith("Particles/", StringComparison.Ordinal) ||
            sname.StartsWith("Unlit/", StringComparison.Ordinal) ||
            sname.StartsWith("Hidden/", StringComparison.Ordinal) ||
            sname.StartsWith("Legacy Shaders/Particles", StringComparison.Ordinal))
            return false;
        if (material.renderQueue >= 2450) return false;
        if (material.HasProperty("_Mode") && material.GetFloat("_Mode") >= 1f) return false;
        if (ContainsExcluded(material.name.ToLowerInvariant())) return false;
        return true;
    }

    private static Material GetOrCreateWorldMaterial(Material source, Material template)
    {
        int id = source.GetInstanceID();
        if (WorldConverted.TryGetValue(id, out var existing) && existing != null) return existing;

        var mat = new Material(template)
        {
            name = "MiSide_World_" + source.name.Replace(" (Instance)", ""),
            hideFlags = HideFlags.HideAndDontSave
        };
        Texture mainTex = source.HasProperty("_MainTex") ? source.GetTexture("_MainTex") : null;
        mat.SetTexture("_MainTex", mainTex);
        if (source.HasProperty("_MainTex"))
        {
            mat.SetTextureScale("_MainTex", source.GetTextureScale("_MainTex"));
            mat.SetTextureOffset("_MainTex", source.GetTextureOffset("_MainTex"));
        }
        Color c = source.HasProperty("_Color") ? source.GetColor("_Color") : Color.white;
        float max = Mathf.Max(c.r, Mathf.Max(c.g, c.b));
        if (mainTex != null)
        {
            if (max < 0.05f) c = Color.white;
            else if (max < 0.92f)
            {
                float boost = 0.95f / max;
                c = new Color(Mathf.Clamp01(c.r * boost), Mathf.Clamp01(c.g * boost), Mathf.Clamp01(c.b * boost), 1f);
            }
            else c.a = 1f;
        }
        else
        {
            if (max < 0.35f)
                c = new Color(Mathf.Clamp01(c.r + 0.35f), Mathf.Clamp01(c.g + 0.35f), Mathf.Clamp01(c.b + 0.35f), 1f);
            else c.a = 1f;
        }
        mat.SetColor("_Color", c);
        if (mat.HasProperty("_EmissionMap")) mat.SetTexture("_EmissionMap", null);
        if (mat.HasProperty("_EmissionColor")) mat.SetColor("_EmissionColor", Color.black);
        if (mat.HasProperty("_Emission")) mat.SetFloat("_Emission", 0f);
        mat.DisableKeyword("_EMISSION");
        if (mat.HasProperty("_Metallic")) mat.SetFloat("_Metallic", 0f);
        if (mat.HasProperty("_Glossiness")) mat.SetFloat("_Glossiness", 0f);

        WorldConverted[id] = mat;
        return mat;
    }

    private static void ConvertRendererMaterials(MeshRenderer renderer, Material template)
    {
        var current = renderer.sharedMaterials;
        if (current == null || current.Length == 0) return;
        bool changed = false;
        for (int i = 0; i < current.Length; i++)
            if (MaterialEligible(current[i])) { changed = true; break; }
        if (!changed) return;

        int rid = renderer.GetInstanceID();
        if (!RendererOriginals.ContainsKey(rid))
        {
            var snapshot = new Material[current.Length];
            Array.Copy(current, snapshot, current.Length);
            RendererOriginals[rid] = snapshot;
            ConvertedRenderers[rid] = renderer;
        }
        var updated = new Material[current.Length];
        for (int i = 0; i < current.Length; i++)
            updated[i] = MaterialEligible(current[i]) ? GetOrCreateWorldMaterial(current[i], template) : current[i];
        renderer.sharedMaterials = updated;
    }

    private static void ConvertPrefabMaterials(MeshRenderer renderer, Material template)
    {
        var current = renderer.sharedMaterials;
        if (current == null || current.Length == 0) return;
        bool changed = false;
        for (int i = 0; i < current.Length; i++)
            if (MaterialEligible(current[i])) { changed = true; break; }
        if (!changed) return;
        var updated = new Material[current.Length];
        for (int i = 0; i < current.Length; i++)
            updated[i] = MaterialEligible(current[i]) ? GetOrCreateWorldMaterial(current[i], template) : current[i];
        renderer.sharedMaterials = updated;
    }

    private static void ApplyAmbient()
    {
        RenderSettings.ambientMode = AmbientMode.Flat;
        RenderSettings.ambientLight = MilaAmbient;
        RenderSettings.ambientSkyColor = MilaAmbient;
        RenderSettings.ambientEquatorColor = new Color(.7924528122f, .5960784554f, .6156862974f, 1);
        RenderSettings.ambientGroundColor = new Color(.5889999866f, .5849056244f, .5725490451f, 1);
        RenderSettings.ambientIntensity = 1;
        RenderSettings.fog = false;
        RenderSettings.reflectionIntensity = 1;
        RenderSettings.subtractiveShadowColor = Color.black;
    }

    private static bool Owned(Light light)
    {
        return light == sun || light == menuHallFill || light == CameraFill.Light || light == CharacterFill.Light ||
            MiSideCeilingFans.OwnsLight(light) ||
            (light != null && (light.name == "MiSide_BathroomWindowLight" || light.name == "MiSide_WindowSunSpot"));
    }

    private static void EnsureSun()
    {
        if (sun == null)
        {
            var go = new GameObject("MiSide_Mila_Sun");
            sun = go.AddComponent<Light>();
        }
        var activeScene = SceneManager.GetActiveScene();
        bool isMenu = string.Equals(activeScene.name, "Menu", StringComparison.OrdinalIgnoreCase);
        bool isYandere = !isMenu && PlayerPrefs.GetInt("DiffData", 0) == 3;

        sun.type = LightType.Directional;
        sun.color = MilaSun;
        sun.renderMode = LightRenderMode.ForcePixel;
        sun.cullingMask = -1;

        if (isYandere)
        {
            // Yandere mode: keep exact original ambient & ceiling-fan lighting, with ALL sunlight removed!
            sun.intensity = 0f;
            sun.shadows = LightShadows.None;
            sun.shadowStrength = 0f;
            sun.enabled = false;
            RenderSettings.sun = null;
        }
        else
        {
            // Main Menu & Gameplay (La Peace / Easy / Normal / Hard): identical gentle shadowless warm fill
            // so Menu matches Gameplay lighting without roof-shadow darkening; window Spot lights add soft
            // directional warmth strictly inward from each exterior window.
            sun.intensity = .14f;
            sun.transform.rotation = Quaternion.Euler(55f, 20f, 0f);
            sun.shadows = LightShadows.None;
            sun.shadowStrength = 0f;
            sun.enabled = true;
            RenderSettings.sun = sun;
        }

        if (isMenu)
        {
            if (menuHallFill == null)
            {
                var hgo = new GameObject("MiSide_MenuHallFill");
                menuHallFill = hgo.AddComponent<Light>();
                menuHallFill.type = LightType.Point;
                menuHallFill.color = MilaBedroomFill;
                menuHallFill.shadows = LightShadows.None;
                menuHallFill.renderMode = LightRenderMode.ForcePixel;
                menuHallFill.cullingMask = -1;
            }
            menuHallFill.intensity = 0.24f;
            menuHallFill.range = 3.25f;
            menuHallFill.transform.position = new Vector3(0.35f, 1.05f, -0.20f);
            menuHallFill.enabled = true;
        }
        else if (menuHallFill != null)
        {
            UnityEngine.Object.Destroy(menuHallFill.gameObject);
            menuHallFill = null;
        }

        QualitySettings.shadows = ShadowQuality.All;
        QualitySettings.shadowDistance = Mathf.Max(QualitySettings.shadowDistance, 30 * scale);
        QualitySettings.pixelLightCount = Mathf.Max(QualitySettings.pixelLightCount, 10);
    }

    private static bool CharacterCollider(Transform transform)
    {
        for (var t = transform; t != null; t = t.parent)
            if (t.name == "Player" || t.name == "GrannyParent" || t.name == "GrannyTest6" || t.name.StartsWith("Citlali_", StringComparison.Ordinal)) return true;
        return false;
    }

    private static Vector3 UnderCeiling(Vector3 target)
    {
        float nearest = float.MaxValue;
        // MiSide's fill is .566m left and .473m forward of Mila's origin.
        // The world anchor deliberately never rotates with the player's view.
        var position = target + new Vector3(-.566f, 1, .473f) * scale;
        var origin = target + new Vector3(-.566f, 0, .473f) * scale;
        if (Physics.Linecast(target, origin, out var wall, -1, QueryTriggerInteraction.Ignore) && wall.collider != null && !CharacterCollider(wall.collider.transform))
            origin = target;
        foreach (var hit in Physics.RaycastAll(origin, Vector3.up, 6 * scale, -1, QueryTriggerInteraction.Ignore))
        {
            if (hit.collider == null || hit.distance < .15f * scale || hit.distance >= nearest || hit.normal.y > -.25f || CharacterCollider(hit.collider.transform)) continue;
            nearest = hit.distance;
            // Stay under the ceiling even when the target's eye is close to it.
            float inset = Mathf.Min(.3f * scale, hit.distance * .35f);
            position = hit.point - Vector3.up * inset;
        }
        return position;
    }

    private static void SetFill(RoomFill fill, Vector3 target, string name)
    {
        if (fill.Light == null)
        {
            var go = new GameObject(name);
            fill.Light = go.AddComponent<Light>(); fill.Anchored = false;
            fill.Light.type = LightType.Point;
            fill.Light.color = MilaBedroomFill;
            fill.Light.intensity = .3f;
            fill.Light.shadows = LightShadows.None; // exact source Bedroom Realtime Sun
            fill.Light.renderMode = LightRenderMode.ForcePixel;
            fill.Light.cullingMask = -1;
        }
        bool reanchor = !fill.Anchored || (target - fill.Target).sqrMagnitude > 4 * scale * scale || Mathf.Abs(target.y - fill.Target.y) > .7f * scale;
        if (!reanchor && Physics.Linecast(fill.Position, target, out var hit, -1, QueryTriggerInteraction.Ignore))
            reanchor = hit.collider != null && !CharacterCollider(hit.collider.transform);
        if (reanchor)
        {
            fill.Target = target; fill.Position = UnderCeiling(target); fill.Anchored = true;
            fill.Light.transform.position = fill.Position;
        }
        fill.Light.range = 6 * scale;
        fill.Light.enabled = true;
    }

    private static bool WorldCamera(Camera camera)
    {
        return camera != null && camera.enabled && camera.gameObject.activeInHierarchy && camera.cameraType == CameraType.Game && camera.targetTexture == null &&
            (camera.clearFlags == CameraClearFlags.SolidColor || camera.clearFlags == CameraClearFlags.Skybox);
    }

    internal static void Tick()
    {
        foreach (var light in OriginalLights.Values) if (light != null && light.enabled) light.enabled = false;
        ClearDynamicFills();
        MiSideCeilingFans.Tick();
        if (Time.unscaledTime < nextPosition) return;
        nextPosition = Time.unscaledTime + .25f;
        EnsureSun();
    }

    private static void ClearDynamicFills()
    {
        if (CameraFill.Light != null)
        {
            UnityEngine.Object.Destroy(CameraFill.Light.gameObject);
            CameraFill.Light = null;
        }
        if (CharacterFill.Light != null)
        {
            UnityEngine.Object.Destroy(CharacterFill.Light.gameObject);
            CharacterFill.Light = null;
        }
        CameraFill.Anchored = CharacterFill.Anchored = false;
    }

    private static void PruneLights()
    {
        var removed = new List<int>();
        foreach (var pair in OriginalLights) if (pair.Value == null) removed.Add(pair.Key);
        foreach (int id in removed) { OriginalLights.Remove(id); OriginalLightEnabled.Remove(id); }
    }

    private static void RestoreMaterials()
    {
        foreach (var pair in RendererOriginals)
        {
            if (ConvertedRenderers.TryGetValue(pair.Key, out var renderer) && renderer != null && pair.Value != null)
                renderer.sharedMaterials = pair.Value;
        }
        RendererOriginals.Clear();
        ConvertedRenderers.Clear();
        foreach (var mat in WorldConverted.Values)
            if (mat != null) UnityEngine.Object.Destroy(mat);
        WorldConverted.Clear();
    }

    internal static string Report()
    {
        return "MilaScene=level21; ambient=(.5035905,.4078431,.6784314); Sun=.14 Euler(55,20,0); fill=.3 range=" + 6 * scale +
            "; originalLightsReplaced=" + OriginalLights.Count + "; worldDrawWorldMaterials=" + WorldConverted.Count +
            "; worldConvertedRenderers=" + ConvertedRenderers.Count +
            "; " + MiSideCeilingFans.Report();
    }

    internal static void Release()
    {
        RestoreMaterials();
        foreach (var pair in OriginalLights) if (pair.Value != null) pair.Value.enabled = OriginalLightEnabled[pair.Key];
        OriginalLights.Clear(); OriginalLightEnabled.Clear();
        if (sun != null) UnityEngine.Object.Destroy(sun.gameObject);
        if (menuHallFill != null) UnityEngine.Object.Destroy(menuHallFill.gameObject);
        ClearDynamicFills();
        MiSideCeilingFans.Release();
        sun = menuHallFill = null; CameraFill.Light = CharacterFill.Light = null;
        CameraFill.Anchored = CharacterFill.Anchored = false;
        sceneHandle = int.MinValue;
    }
}
