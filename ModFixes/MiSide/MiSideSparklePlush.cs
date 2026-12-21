using System;
using System.IO;
using System.Text;
using BepInEx;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;

// Image 5: Sparkle Plush (SparklePlush_4_1.blend) placed in the empty pink alcove between
// the Mid-South Bedroom walkthrough wardrobe and the Upper Basement landing:
//   - Alcove exact interior bounds: X=[-20.87..-15.48] (center -18.18, width 5.39),
//     Y=[20.095..26.77] (height 6.67), Z=[-8.70..-1.82] (back wall -1.82).
//   - Normal scale: 1.15u tall (~pillow size) at (-18.18, 20.095, -3.40), facing -Z toward player.
//   - 5% Giant Easter Egg (STRICTLY while out of player's line of sight / frustum!):
//     Expands cleanly to scale 3.35u (width 4.86u, height 3.35u, depth 2.57u) at (-18.18, 20.095, -3.80)
//     filling the alcove with >=0.26u margin on every wall and ZERO clipping!
//   - When the player looks directly at Giant Sparkle Plush, unlocks Achievement "Sparkle?".
internal static class MiSideSparklePlush
{
    private const float NormalScale = 1.15f;
    private const float GiantScale = 3.35f;
    private static readonly Vector3 NormalPos = new Vector3(-18.18f, 20.095f, -3.40f);
    private static readonly Vector3 GiantPos = new Vector3(-18.18f, 20.095f, -3.80f);
    private static readonly Quaternion FacingRot = Quaternion.Euler(0f, 180f, 0f);
    private const float GiantChance = 0.05f;
    private const float RollIntervalSec = 10.0f;
    private const float UnseenMinDist = 4.6f;

    internal static Action<string> Log;

    private static bool loadAttempted;
    private static Mesh plushMesh;
    private static Texture2D plushTex;

    private static int activeSceneHandle = int.MinValue;
    private static GameObject plushGo;
    private static MeshRenderer plushMr;
    private static Material plushMat;
    private static bool usesFallbackMat;

    private static bool isGiant;
    private static bool giantSeenByPlayer;
    private static float unseenDuration;
    private static float nextRollAt;

    private static unsafe bool EnsureLoaded()
    {
        if (loadAttempted) return plushMesh != null;
        loadAttempted = true;
        string path = Path.Combine(Paths.PluginPath, "CitlaliMod", "miside-sparkle-plush.bin");
        if (!File.Exists(path))
        {
            Log?.Invoke("[SparklePlush] Missing payload: " + path);
            return false;
        }
        try
        {
            using (var r = CitlaliAnimExtras.OpenPayloadReader(path))
            {
                if (Encoding.ASCII.GetString(r.ReadBytes(8)) != "MISPK001")
                    throw new InvalidDataException("miside-sparkle-plush.bin magic mismatch");
                int tw = r.ReadInt32();
                int th = r.ReadInt32();
                int tlen = r.ReadInt32();
                byte[] rgba = r.ReadBytes(tlen);
                plushTex = new Texture2D(tw, th, TextureFormat.RGBA32, false)
                {
                    name = "MiSide_SparklePlushTex",
                    wrapMode = TextureWrapMode.Clamp,
                    filterMode = FilterMode.Bilinear,
                    hideFlags = HideFlags.HideAndDontSave
                };
                fixed (byte* p = rgba)
                    plushTex.LoadRawTextureData((IntPtr)p, rgba.Length);
                plushTex.Apply(false, false);

                int vc = r.ReadInt32();
                int ic = r.ReadInt32();
                var pos = new Vector3[vc];
                var nor = new Vector3[vc];
                var uv = new Vector2[vc];
                var idx = new int[ic];
                for (int i = 0; i < vc; i++) pos[i] = new Vector3(r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
                for (int i = 0; i < vc; i++) nor[i] = new Vector3(r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
                for (int i = 0; i < vc; i++) uv[i] = new Vector2(r.ReadSingle(), r.ReadSingle());
                for (int i = 0; i < ic; i++) idx[i] = r.ReadInt32();

                plushMesh = new Mesh
                {
                    name = "MiSide_SparklePlushMesh",
                    indexFormat = IndexFormat.UInt32,
                    hideFlags = HideFlags.HideAndDontSave
                };
                plushMesh.vertices = pos;
                plushMesh.normals = nor;
                plushMesh.uv = uv;
                plushMesh.triangles = idx;
                plushMesh.RecalculateBounds();
                Log?.Invoke("[SparklePlush] Loaded MISPK001 (" + vc + " verts, " + (ic / 3) + " tris, " + tw + "x" + th + ").");
                return true;
            }
        }
        catch (Exception ex)
        {
            Log?.Invoke("[SparklePlush] Failed loading miside-sparkle-plush.bin: " + ex);
            return false;
        }
    }

    private static Material CreatePlushMaterial(out bool isFallback)
    {
        if (MiSideVisuals.HasCitlaliShadingTemplates)
        {
            var rt = MiSideVisuals.CloneCitlaliShadingMaterial("cloth", plushTex, "MiSide_SparklePlush_RealToon", 0.45f);
            if (rt != null)
            {
                isFallback = false;
                return rt;
            }
        }
        Material tpl = MiSideEnvironment.DrawWorldTemplate;
        var mat = tpl != null ? new Material(tpl) : new Material(Shader.Find("Standard"));
        mat.name = "MiSide_SparklePlush_WorldMat";
        mat.hideFlags = HideFlags.HideAndDontSave;
        if (plushTex != null)
        {
            if (mat.HasProperty("_MainTex")) { mat.SetTexture("_MainTex", plushTex); mat.SetTextureScale("_MainTex", Vector2.one); mat.SetTextureOffset("_MainTex", Vector2.zero); }
            if (mat.HasProperty("_BaseMap")) mat.SetTexture("_BaseMap", plushTex);
        }
        if (mat.HasProperty("_Color")) mat.SetColor("_Color", Color.white);
        if (mat.HasProperty("_BaseColor")) mat.SetColor("_BaseColor", Color.white);
        if (mat.HasProperty("_Metallic")) mat.SetFloat("_Metallic", 0f);
        if (mat.HasProperty("_Glossiness")) mat.SetFloat("_Glossiness", 0.08f);
        isFallback = true;
        return mat;
    }

    private static void ClearSceneObjects()
    {
        if (plushGo != null) UnityEngine.Object.Destroy(plushGo);
        if (plushMat != null) UnityEngine.Object.Destroy(plushMat);
        plushGo = null;
        plushMr = null;
        plushMat = null;
        usesFallbackMat = false;
        isGiant = false;
        giantSeenByPlayer = false;
        unseenDuration = 0f;
        nextRollAt = 0f;
    }

    private static void ApplyScaleState(bool giant)
    {
        isGiant = giant;
        if (plushGo == null) return;
        plushGo.transform.position = giant ? GiantPos : NormalPos;
        plushGo.transform.rotation = FacingRot;
        plushGo.transform.localScale = Vector3.one * (giant ? GiantScale : NormalScale);
    }

    private static void SpawnPlush()
    {
        if (plushGo != null || !EnsureLoaded()) return;
        plushGo = new GameObject("MiSide_SparklePlush");
        plushGo.AddComponent<MeshFilter>().sharedMesh = plushMesh;
        plushMr = plushGo.AddComponent<MeshRenderer>();
        plushMat = CreatePlushMaterial(out usesFallbackMat);
        plushMr.sharedMaterial = plushMat;
        plushMr.shadowCastingMode = ShadowCastingMode.On;
        plushMr.receiveShadows = true;

        var bc = plushGo.AddComponent<BoxCollider>();
        bc.center = new Vector3(0f, 0.48f, 0f);
        bc.size = new Vector3(1.12f, 0.94f, 0.68f);

        // Initial 5% chance on run start (player spawns in bedroom far away, completely out of sight!)
        bool startGiant = UnityEngine.Random.value < GiantChance;
        giantSeenByPlayer = false;
        unseenDuration = 0f;
        nextRollAt = Time.time + RollIntervalSec;
        ApplyScaleState(startGiant);
        Log?.Invoke("[SparklePlush] Spawned in Mid-Basement alcove at " + plushGo.transform.position.ToString("F2") +
            " (initialGiant=" + startGiant + ").");
    }

    private static Camera FindGameplayCamera()
    {
        var main = Camera.main;
        if (main != null && main.enabled && main.gameObject.activeInHierarchy && main.name == "Camera")
            return main;
        Camera best = null;
        foreach (var cam in Camera.allCameras)
        {
            if (cam == null || !cam.enabled || !cam.gameObject.activeInHierarchy || cam.cameraType != CameraType.Game || cam.targetTexture != null)
                continue;
            if (cam.name == "Camera") return cam;
            if (best == null || cam.depth > best.depth) best = cam;
        }
        return best;
    }

    private static bool IsAlcoveVisibleToCamera(Camera cam, out float dist, out float aimDot)
    {
        dist = 999f;
        aimDot = -1f;
        if (cam == null || plushGo == null) return false;

        Vector3 eye = cam.transform.position;
        Vector3 fwd = cam.transform.forward;
        // Sample 3 vertical points covering the giant plush silhouette so she NEVER morphs while even partially visible!
        Vector3 basePos = isGiant ? GiantPos : NormalPos;
        float h = isGiant ? GiantScale : NormalScale;
        Vector3 center = basePos + Vector3.up * (h * 0.50f);
        Vector3 toCenter = center - eye;
        dist = toCenter.magnitude;
        if (dist < 0.05f) return true;
        aimDot = Vector3.Dot(fwd, toCenter / dist);

        // Never morph while player is right inside/next to the alcove
        if (dist < UnseenMinDist)
            return true;

        // Generous 150-deg forward cone check (cos 75 deg = 0.258)
        if (aimDot < 0.22f)
            return false;

        Vector3[] probes =
        {
            basePos + new Vector3(0f, h * 0.50f, -0.25f),
            basePos + new Vector3(0f, h * 0.85f, -0.20f),
            basePos + new Vector3(-0.45f * h, h * 0.45f, -0.20f),
            basePos + new Vector3( 0.45f * h, h * 0.45f, -0.20f)
        };
        for (int i = 0; i < probes.Length; i++)
        {
            Vector3 p = probes[i];
            Vector3 seg = p - eye;
            float segLen = seg.magnitude;
            if (segLen < 0.05f) return true;
            if (!Physics.Raycast(eye, seg / segLen, out RaycastHit hit, segLen - 0.15f, -1, QueryTriggerInteraction.Ignore))
                return true;
            if (hit.collider != null && hit.collider.transform.IsChildOf(plushGo.transform))
                return true;
        }
        return false;
    }

    internal static void Scan()
    {
        Scene scene = SceneManager.GetActiveScene();
        if (!scene.IsValid() || !scene.isLoaded) return;
        if (scene.handle != activeSceneHandle)
        {
            ClearSceneObjects();
            activeSceneHandle = scene.handle;
        }
        if (string.Equals(scene.name, "Scene", StringComparison.OrdinalIgnoreCase))
            SpawnPlush();
    }

    internal static void Update()
    {
        Scene scene = SceneManager.GetActiveScene();
        if (!scene.IsValid() || !scene.isLoaded || !string.Equals(scene.name, "Scene", StringComparison.OrdinalIgnoreCase))
            return;
        if (scene.handle != activeSceneHandle)
            Scan();
        if (plushGo == null) return;

        // Upgrade material to crisp RealToon as soon as Citlali shading templates load
        if (usesFallbackMat && MiSideVisuals.HasCitlaliShadingTemplates && plushMr != null)
        {
            var upgraded = CreatePlushMaterial(out bool fb);
            if (!fb && upgraded != null)
            {
                if (plushMat != null) UnityEngine.Object.Destroy(plushMat);
                plushMat = upgraded;
                usesFallbackMat = false;
                plushMr.sharedMaterial = plushMat;
            }
        }

        if (Time.timeScale <= 0.01f) return;
        var cam = FindGameplayCamera();
        if (cam == null) return;

        bool visible = IsAlcoveVisibleToCamera(cam, out float dist, out float aimDot);
        if (visible)
        {
            unseenDuration = 0f;
            // Unlock "Sparkle?" when player directly spots Giant Sparkle Plush!
            if (isGiant && !giantSeenByPlayer && dist <= 15.0f && aimDot >= 0.72f)
            {
                giantSeenByPlayer = true;
                MiSideAchievements.UnlockSparkle();
            }
            return;
        }

        // Strictly OUTSIDE player's view & distance >= 4.6m!
        unseenDuration += Mathf.Min(Time.deltaTime, 0.05f);
        if (unseenDuration < 2.0f || Time.time < nextRollAt) return;
        nextRollAt = Time.time + RollIntervalSec;

        if (!isGiant)
        {
            if (UnityEngine.Random.value < GiantChance)
            {
                giantSeenByPlayer = false;
                ApplyScaleState(true);
                Log?.Invoke("[SparklePlush] 5% out-of-sight roll hit -> expanded to Giant size (" + GiantScale.ToString("F2") + ")!");
            }
        }
        else if (giantSeenByPlayer && unseenDuration >= 5.0f)
        {
            // Once player has already discovered Giant Sparkle and left, quietly revert to normal size while unseen
            giantSeenByPlayer = false;
            ApplyScaleState(false);
            Log?.Invoke("[SparklePlush] Player left alcove after seeing Giant Sparkle -> reverted to normal size out of sight.");
        }
    }

    internal static void Release()
    {
        ClearSceneObjects();
        if (plushMesh != null) { UnityEngine.Object.Destroy(plushMesh); plushMesh = null; }
        if (plushTex != null) { UnityEngine.Object.Destroy(plushTex); plushTex = null; }
        loadAttempted = false;
        activeSceneHandle = int.MinValue;
    }
}
