using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.SceneManagement;

// Reuses the original Mila bedroom dust and sun particle prefabs across ALL exterior windows.
internal static class MiSideRoomParticles
{
    private static GameObject dustTemplate, sunTemplate;
    private static GameObject dustInstance;
    private static readonly Dictionary<string, GameObject> WindowSunInstances = new Dictionary<string, GameObject>(StringComparer.Ordinal);
    private static readonly string[] AllWindowNames = {
        "MiSide_KitchenWindow",
        "MiSide_BathroomWindow",
        "MiSide_BedroomWindow_1",
        "MiSide_BedroomWindow_2",
        "MiSide_BedroomWindow_3",
        "MiSide_HallWindow_1",
        "MiSide_HallWindow_2",
        "MiSide_HallWindow_3"
    };
    private static Vector3 dustAnchor, lastCameraPosition;
    private static float dustFloorY, nextScan;
    private static int sceneHandle = int.MinValue;
    private static bool hasDustAnchor;
    private static float scale = 1;

    internal static Material GetSunAdditiveTemplateMaterial()
    {
        if (sunTemplate == null) return null;
        var rend = sunTemplate.GetComponentInChildren<Renderer>(true);
        return rend != null ? rend.sharedMaterial : null;
    }

    internal static void Initialize(GameObject dust, GameObject sun)
    {
        dustTemplate = dust;
        sunTemplate = sun;
        if (dustTemplate != null) dustTemplate.hideFlags = HideFlags.HideAndDontSave;
        if (sunTemplate != null) sunTemplate.hideFlags = HideFlags.HideAndDontSave;
    }

    private static bool IsGameplay(Scene scene)
    {
        if (!scene.IsValid() || !scene.isLoaded ||
            string.Equals(scene.name, "SplashScreen", StringComparison.OrdinalIgnoreCase))
            return false;
        bool isMenu = string.Equals(scene.name, "Menu", StringComparison.OrdinalIgnoreCase);
        if (!isMenu && PlayerPrefs.GetInt("DiffData", 0) == 3)
            return false;
        return true;
    }

    private static Camera ActiveCamera()
    {
        Camera best = null;
        foreach (var camera in Camera.allCameras)
        {
            if (camera == null || !camera.enabled || !camera.gameObject.activeInHierarchy ||
                camera.cameraType != CameraType.Game || camera.targetTexture != null ||
                camera.cullingMask == 0 ||
                (camera.clearFlags != CameraClearFlags.SolidColor && camera.clearFlags != CameraClearFlags.Skybox)) continue;
            if (best == null || camera.pixelWidth * camera.pixelHeight > best.pixelWidth * best.pixelHeight ||
                camera.pixelWidth * camera.pixelHeight == best.pixelWidth * best.pixelHeight && camera.depth > best.depth)
                best = camera;
        }
        return best;
    }

    private static bool IgnoreCollider(Transform transform)
    {
        for (var t = transform; t != null; t = t.parent)
        {
            string name = t.name;
            if (name == "Player" || name == "GrannyParent" || name == "GrannyTest6" ||
                name.StartsWith("Citlali_", StringComparison.Ordinal)) return true;
        }
        return false;
    }

    private static bool FindFloorAndCeiling(Vector3 origin, out float floor, out float ceiling)
    {
        floor = float.NaN;
        ceiling = float.NaN;
        float downRange = 8 * scale, upRange = 8 * scale;
        foreach (var hit in Physics.RaycastAll(origin, Vector3.down, downRange, -1, QueryTriggerInteraction.Ignore))
        {
            if (hit.collider == null || hit.normal.y < .55f || IgnoreCollider(hit.collider.transform)) continue;
            float y = hit.point.y;
            if (float.IsNaN(floor) || y > floor) floor = y;
        }
        foreach (var hit in Physics.RaycastAll(origin, Vector3.up, upRange, -1, QueryTriggerInteraction.Ignore))
        {
            if (hit.collider == null || hit.normal.y > -.45f || IgnoreCollider(hit.collider.transform)) continue;
            float y = hit.point.y;
            if (float.IsNaN(ceiling) || y < ceiling) ceiling = y;
        }
        return !float.IsNaN(floor);
    }

    private static bool NearestWall(Vector3 origin, Vector3 direction, float range, out float distance)
    {
        distance = range;
        bool found = false;
        foreach (var hit in Physics.RaycastAll(origin, direction, range, -1, QueryTriggerInteraction.Ignore))
        {
            if (hit.collider == null || hit.distance < .05f ||
                Vector3.Dot(hit.normal, direction) > -.55f ||
                Mathf.Abs(hit.normal.y) > .45f || IgnoreCollider(hit.collider.transform)) continue;
            if (!found || hit.distance < distance) { distance = hit.distance; found = true; }
        }
        return found;
    }

    private static void HorizontalRoomAxis(Vector3 origin, Vector3 direction, float sourceHalfExtent,
        out float centerOffset, out float width)
    {
        float inset = .08f * scale;
        bool positiveHit = NearestWall(origin, direction, sourceHalfExtent, out float positive);
        bool negativeHit = NearestWall(origin, -direction, sourceHalfExtent, out float negative);
        if (positiveHit) positive = Mathf.Max(.02f, positive - inset);
        if (negativeHit) negative = Mathf.Max(.02f, negative - inset);
        centerOffset = (positive - negative) * .5f;
        width = Mathf.Max(.04f, positive + negative);
    }

    private static Vector3 RoomDustAnchor(Camera camera, out float floorY, out Vector3 fittedScale)
    {
        Vector3 origin = camera.transform.position;
        Vector3 position = origin;
        fittedScale = Vector3.one * scale;
        // Source box is6.4 x2.5 x7, centered on the emitter. Fit only the
        // cloned transform; native rate, lifetime, gradients and modules stay
        // untouched.
        HorizontalRoomAxis(origin, Vector3.right, 3.2f * scale, out float xOffset, out float width);
        HorizontalRoomAxis(origin, Vector3.forward, 3.5f * scale, out float zOffset, out float depth);
        position.x += xOffset; position.z += zOffset;
        fittedScale.x = width / 6.4f;
        fittedScale.z = depth / 7;
        if (FindFloorAndCeiling(origin, out floorY, out float ceiling))
        {
            float bottom = floorY + .08f * scale;
            float available = float.IsNaN(ceiling) ? 2.5f * scale : ceiling - .08f * scale - bottom;
            float height = Mathf.Max(.04f, Mathf.Min(2.5f * scale, available));
            fittedScale.y = height / 2.5f;
            position.y = bottom + height * .5f;
        }
        else
        {
            floorY = position.y - 1.5f * scale;
            // Without usable floor/ceiling geometry, use a modest volume
            // around eye height instead of the source's10-unit tall box.
            fittedScale.y = Mathf.Min(scale, 1);
            position.y = camera.transform.position.y - .5f;
        }
        return position;
    }

    private static GameObject Instantiate(GameObject template, string name, Scene scene)
    {
        if (template == null) return null;
        var instance = UnityEngine.Object.Instantiate(template, Vector3.zero, Quaternion.identity);
        if (instance == null) return null;
        instance.hideFlags = HideFlags.None;
        instance.name = name;
        if (scene.IsValid() && scene.isLoaded) SceneManager.MoveGameObjectToScene(instance, scene);
        instance.SetActive(true);
        return instance;
    }

    private static void EnsureDust(Camera camera, Scene scene)
    {
        if (dustTemplate == null) return;
        Vector3 cameraPosition = camera.transform.position;
        FindFloorAndCeiling(cameraPosition, out float floorY, out float ceiling);
        if (float.IsNaN(floorY)) floorY = cameraPosition.y - 1.5f * scale;
        bool movedRoom = !hasDustAnchor ||
            (cameraPosition - lastCameraPosition).sqrMagnitude > 64 ||
            Mathf.Abs(floorY - dustFloorY) > 1.5f;
        if (dustInstance == null)
        {
            dustInstance = Instantiate(dustTemplate, "MiSide_Bedroom_Dust", scene);
            if (dustInstance == null) return;
            movedRoom = true;
        }
        if (movedRoom)
        {
            dustAnchor = RoomDustAnchor(camera, out dustFloorY, out Vector3 fittedScale);
            dustInstance.transform.localScale = fittedScale;
            dustInstance.transform.position = dustAnchor;
            lastCameraPosition = cameraPosition;
            hasDustAnchor = true;
        }
        if (!dustInstance.activeSelf) dustInstance.SetActive(true);
    }

    private static void EnsureAllWindowSuns(Scene scene)
    {
        // Do NOT spawn 4x-scaled MiSide HDR Sun Particles billboard orbs — they explode into blinding white spheres
        // when triggered by MiSide's Bloom! Window sunbeams are rendered cleanly by MiSideEnvironment's non-HDR shafts
        // (and fully hidden in Yandere mode and Main Menu).
        if (WindowSunInstances.Count > 0)
        {
            foreach (var kv in WindowSunInstances)
                if (kv.Value != null) UnityEngine.Object.Destroy(kv.Value);
            WindowSunInstances.Clear();
        }
    }

    private static void ClearInstances()
    {
        if (dustInstance != null) UnityEngine.Object.Destroy(dustInstance);
        foreach (var kv in WindowSunInstances)
            if (kv.Value != null) UnityEngine.Object.Destroy(kv.Value);
        WindowSunInstances.Clear();
        dustInstance = null;
        hasDustAnchor = false;
        nextScan = 0;
    }

    internal static void Scan()
    {
        var scene = SceneManager.GetActiveScene();
        if (sceneHandle != scene.handle)
        {
            ClearInstances();
            sceneHandle = scene.handle;
            scale = string.Equals(scene.name, "Menu", StringComparison.OrdinalIgnoreCase)
                ? (4f * 0.241f)
                : (string.Equals(scene.name, "SplashScreen", StringComparison.OrdinalIgnoreCase) ? 1f : 4f);
        }
        if (!IsGameplay(scene))
        {
            ClearInstances();
            return;
        }
        if (Time.unscaledTime < nextScan) return;
        nextScan = Time.unscaledTime + .5f;
        var camera = ActiveCamera();
        if (camera == null) return;
        EnsureDust(camera, scene);
        EnsureAllWindowSuns(scene);
    }

    internal static void Tick()
    {
        Scan();
    }

    internal static string Report()
    {
        return "roomDust=" + (dustInstance != null && dustInstance.activeInHierarchy) +
            (dustInstance != null ? " at=" + dustInstance.transform.position : "") +
            "; windowSunParticles=" + WindowSunInstances.Count +
            "; sourceScale=" + scale;
    }

    internal static void Release()
    {
        ClearInstances();
        sceneHandle = int.MinValue;
        // Native bundle templates are owned by the caller and survive scene
        // unloads; don't destroy them here.
    }
}
