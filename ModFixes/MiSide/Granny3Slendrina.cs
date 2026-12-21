using System;
using System.IO;
using System.Text;
using BepInEx;
using Il2CppInterop.Runtime;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.UI;
using UnityStandardAssets.Characters.FirstPerson;

// Replaces Slendrina with animated "Freaky Hu Tao" (freaky hu tao.blend + tongue + 25-frame loop)
// rendered with Citlali's exact Mila RealToon v5 shading, controlled by the "Freaky Hu Tao" Options checkmark:
//  - Spawns at ~half-body distance (~1.95u) in front of the player for close-up jumpscare
//  - Looking at her progressively zooms the camera in and intensifies camera shake (pure upright yaw+pitch, zero Z-roll)
//  - Looking away makes her vanish immediately (no ambient/crib music — jumpscare SFX only)
//  - Failing to look away triggers jumpscare death: surges to 350% max zoom & +50% stronger shake, then kills the player
//    cleanly via Granny's native death sequence while easing zoom back to default over 0.5s (Cubic Ease-Out).
internal static class Granny3Slendrina
{
    internal const string PrefKey = "MiSide_FreakyHuTao";

    private const float HalfBodyDist = 1.95f;
    private const float EyeHeightLocal = 3.42f;
    private const float MaxDeathZoom = 3.5f;         // 350% max optical zoom on death
    private const float PeakStareZoom = 2.60f;       // progressive zoom up to 260% right before death surge
    private const float PeakStareShakePos = 0.055f;  // progressive local camera shake amplitude during stare
    private const float PeakStareShakeDeg = 1.45f;   // progressive angular tremor during stare
    private const float DeathShakeMult = 1.50f;      // +50% stronger shake upon death jumpscare
    private const float ZoomEaseOutDuration = 0.50f; // 0.5s ease-out back to default FOV

    private static bool assetsLoaded;
    private static bool materialsBuilt;
    private static UnityEngine.Object audioBundle;
    private static Mesh hutaoMesh;
    private static int meshVertCount;
    private static int animFrameCount;
    private static float animDuration = 1.6667f;
    private static Vector3[][] animFrames;
    private static Vector3[] workVerts;
    private static float animTime;

    private static Texture2D texFaceDiff, texBodyDiff, texHairDiff, texTongue, texBlood;
    private static Material[] hutaoMaterials;
    private static AudioClip clipSeeNear, clipScream;

    private static int sceneHandle = int.MinValue;
    private static GameObject slendrinaGo;
    private static MeshRenderer slendrinaRenderer;
    private static AudioSource mainAudio;
    private static RawImage bloodOverlay;
    private static GameObject bloodOverlayGo;

    private static bool active;
    private static bool killing;
    private static bool playerSawHer;
    private static float nextSpawnTimer;
    private static float activeTimer;
    private static float stareTimer;
    private static float forcedLookTimer;
    private const float ForcedSpawnLookDuration = 0.50f;
    private static FirstPersonController_Egen forcedLockFps;
    private static Vector3 forcedLockPos;
    private static bool hasForcedLockPos;
    private static float killTimer;
    private static float deathWatchdogTimer;
    private static float baseY;
    private static bool playedNearSfx;
    private static bool cribBanishDone;
    private static float lastKnownDays = -1f;
    private static Vector3 killSlendrinaPos;

    // Camera zoom & shake state (applied cleanly in LateUpdate so it never fights FirstPersonController or Z-zoom)
    private static float baseFov = 60f;
    private static float currentAppliedFov = 60f;
    private static float targetZoomFactor = 1f;
    private static float currentShakeStrength;
    private static bool zoomOverrideActive;
    private static bool zoomEaseActive;
    private static float zoomEaseStartFov = 60f;
    private static float zoomEaseElapsed;
    private static Camera shakeCam;
    private static Vector3 shakeCamBaseLocalPos;
    private static bool shakeCamHasBasePos;

    internal static Action<string> Log;

    internal static bool IsEnabled
    {
        get { return PlayerPrefs.GetInt(PrefKey, 0) == 1; }
    }

    internal static bool IsZoomOverrideActive
    {
        get { return zoomOverrideActive || zoomEaseActive; }
    }

    private static unsafe Texture2D ReadTexture(BinaryReader reader, string name)
    {
        int w = reader.ReadInt32();
        int h = reader.ReadInt32();
        int bc = reader.ReadInt32();
        byte[] raw = reader.ReadBytes(bc);
        if (raw.Length != bc) throw new EndOfStreamException("Truncated Freaky Hu Tao texture " + name);
        var tex = new Texture2D(w, h, TextureFormat.RGBA32, false)
        {
            name = name,
            wrapMode = TextureWrapMode.Clamp,
            filterMode = FilterMode.Bilinear,
            hideFlags = HideFlags.HideAndDontSave
        };
        fixed (byte* ptr = raw)
            tex.LoadRawTextureData((IntPtr)ptr, raw.Length);
        tex.Apply(false, false);
        return tex;
    }

    private static void SkipTexture(BinaryReader reader)
    {
        reader.ReadInt32();
        reader.ReadInt32();
        int bc = reader.ReadInt32();
        reader.BaseStream.Seek(bc, SeekOrigin.Current);
    }

    private static bool EnsureAssetsLoaded()
    {
        if (assetsLoaded) return true;
        string dir = Path.Combine(Paths.PluginPath, "CitlaliMod");
        string binPath = Path.Combine(dir, "miside-freaky-hutao.bin");
        string bundlePath = Path.Combine(dir, "miside-slendrina.bundle");
        if (!File.Exists(binPath) || !File.Exists(bundlePath))
        {
            Log?.Invoke("Freaky Hu Tao assets missing (" + binPath + " / " + bundlePath + ")");
            return false;
        }

        using (var reader = CitlaliAnimExtras.OpenPayloadReader(binPath))
        {
            if (Encoding.ASCII.GetString(reader.ReadBytes(8)) != "MIFHT001")
                throw new InvalidDataException("miside-freaky-hutao.bin header mismatch");

            meshVertCount = reader.ReadInt32();
            animFrameCount = reader.ReadInt32();
            animDuration = Mathf.Max(0.1f, reader.ReadSingle());

            float minX = reader.ReadSingle(), minY = reader.ReadSingle(), minZ = reader.ReadSingle();
            float extX = reader.ReadSingle(), extY = reader.ReadSingle(), extZ = reader.ReadSingle();

            var uvs = new Vector2[meshVertCount];
            for (int i = 0; i < meshVertCount; i++)
                uvs[i] = new Vector2(reader.ReadSingle(), reader.ReadSingle());

            var norms = new Vector3[meshVertCount];
            for (int i = 0; i < meshVertCount; i++)
                norms[i] = new Vector3(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle());

            var cols = new Color32[meshVertCount];
            byte[] colBytes = reader.ReadBytes(meshVertCount * 4);
            for (int i = 0; i < meshVertCount; i++)
            {
                int o = i * 4;
                cols[i] = new Color32(colBytes[o], colBytes[o + 1], colBytes[o + 2], colBytes[o + 3]);
            }

            int subCount = reader.ReadInt32();
            var subs = new int[subCount][];
            for (int s = 0; s < subCount; s++)
            {
                int idxCount = reader.ReadInt32();
                var arr = new int[idxCount];
                for (int k = 0; k < idxCount; k++) arr[k] = reader.ReadInt32();
                subs[s] = arr;
            }

            animFrames = new Vector3[animFrameCount][];
            const float inv65535 = 1f / 65535f;
            for (int f = 0; f < animFrameCount; f++)
            {
                var frameVerts = new Vector3[meshVertCount];
                for (int i = 0; i < meshVertCount; i++)
                {
                    float qx = (reader.ReadInt16() + 32768f) * inv65535;
                    float qy = (reader.ReadInt16() + 32768f) * inv65535;
                    float qz = (reader.ReadInt16() + 32768f) * inv65535;
                    frameVerts[i] = new Vector3(minX + qx * extX, minY + qy * extY, minZ + qz * extZ);
                }
                animFrames[f] = frameVerts;
            }

            workVerts = new Vector3[meshVertCount];
            Array.Copy(animFrames[0], workVerts, meshVertCount);

            hutaoMesh = new Mesh
            {
                name = "MiSide_FreakyHuTao_Mesh",
                indexFormat = UnityEngine.Rendering.IndexFormat.UInt32,
                hideFlags = HideFlags.HideAndDontSave
            };
            hutaoMesh.MarkDynamic();
            hutaoMesh.vertices = workVerts;
            hutaoMesh.normals = norms;
            hutaoMesh.uv = uvs;
            hutaoMesh.colors32 = cols;
            hutaoMesh.subMeshCount = subCount;
            for (int s = 0; s < subCount; s++)
                hutaoMesh.SetTriangles(subs[s], s, false);
            hutaoMesh.RecalculateBounds();

            // 12 textures in fixed order:
            // 0:FaceDiff, 1:FaceLM, 2:FaceShadow, 3:BodyDiff, 4:BodyLM, 5:BodyRamp,
            // 6:HairDiff, 7:HairLM, 8:HairRamp, 9:Metal, 10:Tongue, 11:BloodScreen
            texFaceDiff = ReadTexture(reader, "FreakyHuTao_Face_Diff");
            SkipTexture(reader); // FaceLM
            SkipTexture(reader); // FaceShadow
            texBodyDiff = ReadTexture(reader, "FreakyHuTao_Body_Diff");
            SkipTexture(reader); // BodyLM
            SkipTexture(reader); // BodyRamp
            texHairDiff = ReadTexture(reader, "FreakyHuTao_Hair_Diff");
            SkipTexture(reader); // HairLM
            SkipTexture(reader); // HairRamp
            SkipTexture(reader); // Metal
            texTongue = ReadTexture(reader, "FreakyHuTao_Tongue_Diff");
            texBlood = ReadTexture(reader, "FreakyHuTao_BloodScreen");
        }

        audioBundle = NativeAssets.Load(bundlePath);
        foreach (var obj in NativeAssets.All<AudioClip>(audioBundle))
        {
            var clip = obj.TryCast<AudioClip>();
            if (clip == null) continue;
            clip.hideFlags = HideFlags.HideAndDontSave;
            string nm = clip.name;
            if (nm.IndexOf("SeeNear", StringComparison.OrdinalIgnoreCase) >= 0) clipSeeNear = clip;
            else if (nm.IndexOf("Scream", StringComparison.OrdinalIgnoreCase) >= 0) clipScream = clip;
        }

        assetsLoaded = true;
        Log?.Invoke("Loaded Freaky Hu Tao (with Tongue + " + animFrameCount + "-frame anim, verts=" + meshVertCount +
            ", jumpscareClips=" + (clipSeeNear != null) + "/" + (clipScream != null) + ").");
        return true;
    }

    private static Material BuildFallbackMat(Texture2D tex, string name)
    {
        var sh = Shader.Find("Standard") ?? Shader.Find("Unlit/Texture");
        var m = new Material(sh) { name = name, hideFlags = HideFlags.HideAndDontSave };
        if (tex != null && m.HasProperty("_MainTex")) m.SetTexture("_MainTex", tex);
        if (m.HasProperty("_Color")) m.SetColor("_Color", Color.white);
        if (m.HasProperty("_Glossiness")) m.SetFloat("_Glossiness", 0.12f);
        if (m.HasProperty("_Metallic")) m.SetFloat("_Metallic", 0f);
        return m;
    }

    private static void EnsureMaterialsBuilt()
    {
        if (materialsBuilt) return;
        // Wait for MiSideVisuals to load Mila's RealToon v5 templates so Freaky Hu Tao uses Citlali's exact shading!
        if (!MiSideVisuals.HasCitlaliShadingTemplates) return;

        hutaoMaterials = new Material[5];
        hutaoMaterials[0] = MiSideVisuals.CloneCitlaliShadingMaterial("face", texFaceDiff, "MiSide_FreakyHuTao_Face", 0.5f)
            ?? BuildFallbackMat(texFaceDiff, "MiSide_FreakyHuTao_Face");
        hutaoMaterials[1] = MiSideVisuals.CloneCitlaliShadingMaterial("body", texBodyDiff, "MiSide_FreakyHuTao_Body", 0.5f)
            ?? BuildFallbackMat(texBodyDiff, "MiSide_FreakyHuTao_Body");
        hutaoMaterials[2] = MiSideVisuals.CloneCitlaliShadingMaterial("hair", texHairDiff, "MiSide_FreakyHuTao_Hair", 0.5f)
            ?? BuildFallbackMat(texHairDiff, "MiSide_FreakyHuTao_Hair");
        hutaoMaterials[3] = MiSideVisuals.CloneCitlaliShadingMaterial("face", texHairDiff, "MiSide_FreakyHuTao_Eye", 0.0f)
            ?? BuildFallbackMat(texHairDiff, "MiSide_FreakyHuTao_Eye");
        hutaoMaterials[4] = MiSideVisuals.CloneCitlaliShadingMaterial("face", texTongue, "MiSide_FreakyHuTao_Tongue", 0.35f)
            ?? BuildFallbackMat(texTongue, "MiSide_FreakyHuTao_Tongue");

        materialsBuilt = true;
        if (slendrinaRenderer != null)
            slendrinaRenderer.sharedMaterials = hutaoMaterials;
        Log?.Invoke("Applied Citlali's exact RealToon v5 shading to Freaky Hu Tao (Face, Body, Hair+Hat, Eye, Tongue).");
    }

    private static void ReleaseForcedLock()
    {
        forcedLookTimer = 0f;
        hasForcedLockPos = false;
        if (forcedLockFps != null)
        {
            forcedLockFps.enabled = true;
            forcedLockFps = null;
        }
    }

    private static void ResetScene()
    {
        ReleaseForcedLock();
        RestoreCameraShakeImmediate();
        if (slendrinaGo != null) UnityEngine.Object.Destroy(slendrinaGo);
        if (bloodOverlayGo != null) UnityEngine.Object.Destroy(bloodOverlayGo);
        slendrinaGo = null;
        slendrinaRenderer = null;
        mainAudio = null;
        bloodOverlay = null;
        bloodOverlayGo = null;
        active = false;
        killing = false;
        playerSawHer = false;
        stareTimer = 0f;
        forcedLookTimer = 0f;
        activeTimer = 0f;
        killTimer = 0f;
        deathWatchdogTimer = 0f;
        playedNearSfx = false;
        cribBanishDone = false;
        teddyHiddenDone = false;
        lastKnownDays = -1f;
        animTime = 0f;
        targetZoomFactor = 1f;
        currentShakeStrength = 0f;
        zoomOverrideActive = false;
        zoomEaseActive = false;
        zoomEaseElapsed = 0f;
        currentAppliedFov = baseFov;
        nextSpawnTimer = UnityEngine.Random.Range(10f, 18f);
    }

    private static float PickNextSpawnDelay()
    {
        int diff = PlayerPrefs.GetInt("DiffData", 0);
        if (diff == 3) return UnityEngine.Random.Range(15f, 28f);
        if (diff == 2) return UnityEngine.Random.Range(18f, 34f);
        return UnityEngine.Random.Range(22f, 38f);
    }

    private static float GetStareKillThreshold()
    {
        int diff = PlayerPrefs.GetInt("DiffData", 0);
        if (diff == 1) return 3.0f; // Easy
        if (diff == 2) return 1.9f; // Hard
        if (diff == 3) return 1.5f; // Yandere
        return 2.4f;                // Normal / Practice
    }

    private static float ComputeZoomFov(float zoomFactor)
    {
        float defFov = SpeedrunUtilities.DefaultFov;
        float halfRad = defFov * 0.5f * Mathf.Deg2Rad;
        return 2f * Mathf.Atan(Mathf.Tan(halfRad) / Mathf.Clamp(zoomFactor, 1f, MaxDeathZoom)) * Mathf.Rad2Deg;
    }

    private static void BeginZoomEaseOut()
    {
        zoomOverrideActive = false;
        targetZoomFactor = 1f;
        currentShakeStrength = 0f;
        RestoreCameraShakeImmediate();
        float defFov = SpeedrunUtilities.DefaultFov;
        if (Mathf.Abs(currentAppliedFov - defFov) > 0.2f)
        {
            zoomEaseStartFov = currentAppliedFov;
            zoomEaseElapsed = 0f;
            zoomEaseActive = true;
        }
        else
        {
            zoomEaseActive = false;
        }
    }

    private static void RestoreCameraShakeImmediate()
    {
        if (shakeCam != null && shakeCamHasBasePos)
            shakeCam.transform.localPosition = shakeCamBaseLocalPos;
        shakeCam = null;
        shakeCamHasBasePos = false;
    }

    private static void EnsureSceneObjects(int activeHandle)
    {
        EnsureMaterialsBuilt();
        if (!materialsBuilt) return;

        if (slendrinaGo == null)
        {
            slendrinaGo = new GameObject("Granny3_Slendrina_FreakyHuTao") { layer = 0 };
            slendrinaGo.AddComponent<MeshFilter>().sharedMesh = hutaoMesh;
            slendrinaRenderer = slendrinaGo.AddComponent<MeshRenderer>();
            slendrinaRenderer.sharedMaterials = hutaoMaterials;
            slendrinaRenderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            slendrinaRenderer.receiveShadows = false;

            var cap = slendrinaGo.AddComponent<CapsuleCollider>();
            cap.center = new Vector3(0f, 2.0f, 0f);
            cap.radius = 0.55f;
            cap.height = 4.0f;
            cap.isTrigger = true;

            mainAudio = slendrinaGo.AddComponent<AudioSource>();
            mainAudio.spatialBlend = 0.25f;
            mainAudio.minDistance = 3f;
            mainAudio.maxDistance = 30f;
            mainAudio.playOnAwake = false;

            slendrinaGo.SetActive(false);
        }

        if (bloodOverlayGo == null && texBlood != null)
        {
            Transform canvasParent = null;
            var rts = Resources.FindObjectsOfTypeAll(Il2CppType.Of<RectTransform>());
            if (rts != null)
            {
                for (int i = 0; i < rts.Length; i++)
                {
                    var rt = rts[i]?.TryCast<RectTransform>();
                    if (rt == null || rt.gameObject == null || rt.gameObject.scene.handle != activeHandle) continue;
                    if (rt.name == "See_ObjectRing" && rt.parent != null) { canvasParent = rt.parent; break; }
                }
            }
            if (canvasParent != null)
            {
                bloodOverlayGo = new GameObject("Granny3_BloodScreenSlendrina");
                bloodOverlayGo.layer = canvasParent.gameObject.layer;
                bloodOverlayGo.transform.SetParent(canvasParent, false);
                var rt = bloodOverlayGo.AddComponent<RectTransform>();
                rt.anchorMin = Vector2.zero;
                rt.anchorMax = Vector2.one;
                rt.offsetMin = Vector2.zero;
                rt.offsetMax = Vector2.zero;
                bloodOverlay = bloodOverlayGo.AddComponent<RawImage>();
                bloodOverlay.texture = texBlood;
                bloodOverlay.color = new Color(1f, 0.15f, 0.15f, 0f);
                bloodOverlay.raycastTarget = false;
                bloodOverlayGo.SetActive(false);
            }
        }
    }

    private static void SetBloodAlpha(float a)
    {
        a = Mathf.Clamp01(a);
        if (bloodOverlay == null || bloodOverlayGo == null) return;
        if (a <= 0.005f)
        {
            if (bloodOverlayGo.activeSelf) bloodOverlayGo.SetActive(false);
            return;
        }
        if (!bloodOverlayGo.activeSelf) bloodOverlayGo.SetActive(true);
        bloodOverlay.color = new Color(1f, 0.15f, 0.15f, a);
    }

    private static void DespawnImmediate(bool easeOutZoom)
    {
        ReleaseForcedLock();
        active = false;
        killing = false;
        playerSawHer = false;
        stareTimer = 0f;
        forcedLookTimer = 0f;
        playedNearSfx = false;
        SetBloodAlpha(0f);
        if (mainAudio != null && mainAudio.isPlaying) mainAudio.Stop();
        if (slendrinaGo != null && slendrinaGo.activeSelf) slendrinaGo.SetActive(false);
        if (easeOutZoom)
        {
            BeginZoomEaseOut();
        }
        else
        {
            zoomOverrideActive = false;
            targetZoomFactor = 1f;
            currentShakeStrength = 0f;
            RestoreCameraShakeImmediate();
        }
    }

    private static void UpdateHuTaoAnimation(float dt)
    {
        if (hutaoMesh == null || animFrames == null || animFrameCount < 2) return;
        animTime = Mathf.Repeat(animTime + dt, animDuration);
        float fPos = (animTime / animDuration) * animFrameCount;
        int f0 = Mathf.FloorToInt(fPos) % animFrameCount;
        int f1 = (f0 + 1) % animFrameCount;
        float frac = fPos - Mathf.Floor(fPos);
        var a = animFrames[f0];
        var b = animFrames[f1];
        for (int i = 0; i < meshVertCount; i++)
        {
            Vector3 va = a[i];
            Vector3 vb = b[i];
            workVerts[i] = new Vector3(
                va.x + (vb.x - va.x) * frac,
                va.y + (vb.y - va.y) * frac,
                va.z + (vb.z - va.z) * frac);
        }
        hutaoMesh.vertices = workVerts;
    }

    private static Vector3 GetFaceTargetWorldPos()
    {
        if (slendrinaGo == null) return Vector3.zero;
        // Exact center between Freaky Hu Tao's eyes (Y=3.43) and sticking-out tongue (Y=3.26, Z=+0.48)
        return slendrinaGo.transform.TransformPoint(new Vector3(0.13f, 3.36f, 0.46f));
    }

    private static bool IsDirectionClear(Vector3 origin, Vector3 dir, float dist, Transform playerRoot)
    {
        var hits = Physics.RaycastAll(origin, dir, dist, -1, QueryTriggerInteraction.Ignore);
        if (hits == null) return true;
        for (int i = 0; i < hits.Length; i++)
        {
            var c = hits[i].collider;
            if (c == null) continue;
            if (c.gameObject == slendrinaGo) continue;
            if (playerRoot != null && (c.transform == playerRoot || c.transform.IsChildOf(playerRoot))) continue;
            if (c.name == "Player") continue;
            return false;
        }
        return true;
    }

    // Spawns Freaky Hu Tao 360° around the player at ~half-body distance (~2.05u), always facing the player,
    // and immediately forces the player's camera toward her face for 0.5s before releasing control!
    private static bool TrySpawnHalfBodyFront(Transform playerT, Camera cam)
    {
        Vector3 fwd = cam.transform.forward;
        fwd.y = 0f;
        if (fwd.sqrMagnitude < 0.001f) fwd = playerT.forward;
        fwd.Normalize();

        Vector3 eyeOrigin = cam.transform.position;
        // Full 360° randomized starting angle around the player (12 evenly spaced candidates)
        float baseYaw = UnityEngine.Random.Range(0f, 360f);
        for (int i = 0; i < 12; i++)
        {
            float yaw = baseYaw + i * 30f;
            Vector3 dir = Quaternion.Euler(0f, yaw, 0f) * fwd;
            if (IsDirectionClear(eyeOrigin, dir, HalfBodyDist + 0.35f, playerT.root))
            {
                Vector3 pos = new Vector3(
                    eyeOrigin.x + dir.x * HalfBodyDist,
                    eyeOrigin.y - EyeHeightLocal,
                    eyeOrigin.z + dir.z * HalfBodyDist);
                SpawnAt(pos, playerT, eyeOrigin);
                return true;
            }
        }

        // Tight hallway fallback: pick the direction around 360° with the most clearance (clamped clear of walls)
        Vector3 bestDir = Quaternion.Euler(0f, baseYaw, 0f) * fwd;
        float bestDist = 0f;
        for (int i = 0; i < 12; i++)
        {
            Vector3 dir = Quaternion.Euler(0f, baseYaw + i * 30f, 0f) * fwd;
            float d = HalfBodyDist;
            var hits = Physics.RaycastAll(eyeOrigin, dir, HalfBodyDist + 0.35f, -1, QueryTriggerInteraction.Ignore);
            if (hits != null)
            {
                for (int h = 0; h < hits.Length; h++)
                {
                    var c = hits[h].collider;
                    if (c == null || c.gameObject == slendrinaGo || c.name == "Player" || c.transform.IsChildOf(playerT.root)) continue;
                    if (hits[h].distance - 0.55f < d)
                        d = hits[h].distance - 0.55f;
                }
            }
            if (d > bestDist)
            {
                bestDist = d;
                bestDir = dir;
            }
        }
        float clampedDist = Mathf.Max(1.25f, bestDist);
        Vector3 fallbackPos = new Vector3(
            eyeOrigin.x + bestDir.x * clampedDist,
            eyeOrigin.y - EyeHeightLocal,
            eyeOrigin.z + bestDir.z * clampedDist);
        SpawnAt(fallbackPos, playerT, eyeOrigin);
        return true;
    }

    private static void SpawnAt(Vector3 pos, Transform playerT, Vector3 eyeOrigin)
    {
        baseY = pos.y;
        slendrinaGo.transform.position = pos;
        Vector3 toPlayer = eyeOrigin - pos;
        toPlayer.y = 0f;
        if (toPlayer.sqrMagnitude > 0.001f)
            slendrinaGo.transform.rotation = Quaternion.LookRotation(toPlayer.normalized, Vector3.up);
        slendrinaGo.SetActive(true);
        animTime = 0f;
        UpdateHuTaoAnimation(0f);

        active = true;
        playerSawHer = true;
        playedNearSfx = false;
        stareTimer = 0f;
        forcedLookTimer = ForcedSpawnLookDuration;
        if (playerT != null)
        {
            forcedLockPos = playerT.position;
            hasForcedLockPos = true;
            forcedLockFps = playerT.GetComponent<FirstPersonController_Egen>();
            if (forcedLockFps != null)
                forcedLockFps.enabled = false;
        }
        activeTimer = UnityEngine.Random.Range(14f, 20f);
        if (mainAudio != null && clipSeeNear != null)
        {
            playedNearSfx = true;
            mainAudio.PlayOneShot(clipSeeNear, 0.9f);
        }
        Log?.Invoke("Freaky Hu Tao appeared around player (dist=" + Vector3.Distance(
            new Vector3(pos.x, 0f, pos.z), new Vector3(eyeOrigin.x, 0f, eyeOrigin.z)).ToString("F2") + "u) -> locking camera to face for 0.5s.");
    }

    private static bool IsPlayerStaringAtSlendrina(Camera cam)
    {
        Vector3 facePos = GetFaceTargetWorldPos();
        Vector3 toFace = facePos - cam.transform.position;
        float dist = toFace.magnitude;
        if (dist > 14f || dist < 0.25f) return false;
        float dot = Vector3.Dot(cam.transform.forward, toFace / dist);
        if (dot < 0.72f) return false; // ~44 deg cone suitable for half-body close-up

        var hits = Physics.RaycastAll(cam.transform.position, toFace / dist, Mathf.Max(0.1f, dist - 0.55f), -1, QueryTriggerInteraction.Ignore);
        if (hits != null)
        {
            for (int i = 0; i < hits.Length; i++)
            {
                var c = hits[i].collider;
                if (c == null) continue;
                if (c.gameObject == slendrinaGo || c.transform.IsChildOf(cam.transform.root) || c.name == "Player") continue;
                return false;
            }
        }
        return true;
    }

    // She gives up and leaves. Hands the camera and controls straight back so the player is never left stuck.
    private static void CallOffKill(startNewDay starter)
    {
        deathWatchdogTimer = 0f;
        var fps = (starter != null && starter.Player != null) ? starter.Player.GetComponent<FirstPersonController_Egen>() : null;
        if (fps != null && !fps.ragdollIsHere) fps.playerCaught = false;
        DespawnImmediate(true);
        EnsureCameraUpright(FindGameplayCamera(), fps);
        nextSpawnTimer = PickNextSpawnDelay();
        Log?.Invoke("Freaky Hu Tao kill called off (player is protected).");
    }

    private static void TriggerSlendrinaKill(Camera cam, Transform playerT)
    {
        killing = true;
        killTimer = 0f;
        if (mainAudio != null) mainAudio.Stop();
        // Play jumpscare scream at camera world position so it echoes cleanly as player dies
        if (clipScream != null && cam != null)
            AudioSource.PlayClipAtPoint(clipScream, cam.transform.position, 1.0f);

        // Lock Freaky Hu Tao right at half-body jumpscare distance (~1.95u) dead-level with camera eyes
        Vector3 fwd = cam.transform.forward;
        fwd.y = 0f;
        if (fwd.sqrMagnitude < 0.001f) fwd = playerT.forward;
        fwd.Normalize();
        killSlendrinaPos = new Vector3(
            cam.transform.position.x + fwd.x * HalfBodyDist,
            cam.transform.position.y - EyeHeightLocal,
            cam.transform.position.z + fwd.z * HalfBodyDist);
        slendrinaGo.transform.position = killSlendrinaPos;
        slendrinaGo.transform.rotation = Quaternion.LookRotation(-fwd, Vector3.up);
        SetBloodAlpha(0.90f);

        // Hold player briefly during the 0.65s 350%-zoom jumpscare before triggering native death
        var fps = playerT.GetComponent<FirstPersonController_Egen>();
        if (fps != null) fps.playerCaught = true;

        Log?.Invoke("Freaky Hu Tao jumpscare kill triggered -> surging to 350% zoom + 50% extra shake!");
    }

    private static float NormalizePitch(float angleDeg)
    {
        float a = angleDeg % 360f;
        if (a > 180f) a -= 360f;
        if (a < -180f) a += 360f;
        return Mathf.Clamp(a, -80f, 80f);
    }

    // Pure FPS yaw (Player root Y) + pure pitch (fps.m_Camera / Main Camera local X), synced to FirstPersonController_Egen.m_MouseLook
    // so the camera aims directly at Hu Tao's FACE from ANY starting camera pitch and NEVER accumulates sideways Z-roll!
    private static void ApplyUprightAim(Transform playerT, Camera cam, FirstPersonController_Egen fps,
        Vector3 worldTarget, float yawSpeedDeg, float pitchSpeedDeg, float jitterDeg, float dt)
    {
        if (playerT == null || cam == null) return;
        Transform pitchT = (fps != null && fps.m_Camera != null) ? fps.m_Camera : cam.transform;
        Vector3 delta = worldTarget - cam.transform.position;
        float horiz = Mathf.Sqrt(delta.x * delta.x + delta.z * delta.z);
        if (horiz < 0.01f) return;

        float targetYaw = Mathf.Atan2(delta.x, delta.z) * Mathf.Rad2Deg;
        float targetPitch = Mathf.Clamp(-Mathf.Atan2(delta.y, horiz) * Mathf.Rad2Deg, -60f, 60f);

        float curYaw = playerT.eulerAngles.y;
        float curPitch = NormalizePitch(pitchT.localEulerAngles.x);

        float nextYaw = Mathf.MoveTowardsAngle(curYaw, targetYaw, yawSpeedDeg * dt);
        float nextPitch = Mathf.MoveTowardsAngle(curPitch, targetPitch, pitchSpeedDeg * dt);

        if (jitterDeg > 0.001f)
        {
            nextYaw += UnityEngine.Random.Range(-jitterDeg, jitterDeg);
            nextPitch = Mathf.Clamp(nextPitch + UnityEngine.Random.Range(-jitterDeg, jitterDeg), -65f, 65f);
        }

        Quaternion charRot = Quaternion.Euler(0f, nextYaw, 0f);
        Quaternion camRot = Quaternion.Euler(nextPitch, 0f, 0f);
        playerT.localRotation = charRot;
        pitchT.localRotation = camRot;
        if (pitchT != cam.transform)
            cam.transform.localRotation = Quaternion.identity;
        if (fps != null && fps.m_MouseLook != null)
        {
            fps.m_MouseLook.m_CharacterTargetRot = charRot;
            fps.m_MouseLook.m_CameraTargetRot = camRot;
        }
    }

    private static void EnsureCameraUpright(Camera cam, FirstPersonController_Egen fps)
    {
        if (cam == null) return;
        Transform pitchT = (fps != null && fps.m_Camera != null) ? fps.m_Camera : cam.transform;
        Vector3 le = pitchT.localEulerAngles;
        if (Mathf.Abs(Mathf.DeltaAngle(0f, le.z)) > 0.01f || Mathf.Abs(Mathf.DeltaAngle(0f, le.y)) > 0.01f)
        {
            Quaternion purePitch = Quaternion.Euler(NormalizePitch(le.x), 0f, 0f);
            pitchT.localRotation = purePitch;
            if (fps != null && fps.m_MouseLook != null)
                fps.m_MouseLook.m_CameraTargetRot = purePitch;
        }
        if (pitchT != cam.transform)
            cam.transform.localRotation = Quaternion.identity;
    }

    private static void ForceDirectPlayerDeath(startNewDay starter, FirstPersonController_Egen fps)
    {
        if (MiSideProtection.Active) { CallOffKill(starter); return; }
        var ed = Fast.Find<endDay>();
        if (MiSideUIExtras.IsOneDayMode && starter != null)
        {
            if (starter.playerGetExtraDay != null && starter.playerGetExtraDay.activeSelf)
                starter.playerGetExtraDay.SetActive(false);
            if (starter.daysCounter < 5f)
                starter.daysCounter = 5f;
        }
        if (fps != null && !fps.ragdollIsHere)
        {
            fps.playerCaught = true;
            fps.PlayerGetsCaught();
        }
        if (ed != null)
        {
            ed.enDayStart = true;
            ed.StartCoroutine(ed.EndDay());
            Log?.Invoke("Freaky Hu Tao kill fallback: directly invoked PlayerGetsCaught + endDay.EndDay().");
        }
    }

    private static void FinishSlendrinaKill()
    {
        var starter = Fast.Find<startNewDay>();
        var cam = FindGameplayCamera();
        var fps = (starter != null && starter.Player != null) ? starter.Player.GetComponent<FirstPersonController_Egen>() : null;
        EnsureCameraUpright(cam, fps);

        // Despawn model & start 0.5s Cubic Ease-Out zoom return from 350% -> default FOV right as death begins!
        DespawnImmediate(true);

        if (MiSideUIExtras.IsOneDayMode && starter != null)
        {
            if (starter.playerGetExtraDay != null && starter.playerGetExtraDay.activeSelf)
                starter.playerGetExtraDay.SetActive(false);
            if (starter.daysCounter < 5f)
                starter.daysCounter = 5f;
        }

        if (fps != null) fps.playerCaught = false;
        var pc = Fast.Find<playerCaught>();
        if (pc != null && pc.gameObject.activeInHierarchy)
        {
            pc.playerFallDead = true;
            deathWatchdogTimer = 0.35f;
            Log?.Invoke("Freaky Hu Tao kill triggered native playerCaught.playerFallDead = true (+ 0.5s ease-out zoom).");
        }
        else
        {
            ForceDirectPlayerDeath(starter, fps);
        }
    }

    private static Camera FindGameplayCamera()
    {
        Camera best = null;
        foreach (var cam in Camera.allCameras)
        {
            if (cam == null || !cam.enabled || !cam.gameObject.activeInHierarchy) continue;
            if (cam.name == "Camera") return cam;
            if (best == null || cam.depth > best.depth) best = cam;
        }
        return best ?? Camera.main;
    }

    private static bool teddyHiddenDone;

    // Pillow (UsefulObjects/Teddy) ONLY exists in gameplay when Freaky Hu Tao mode is enabled.
    private static void EnsureTeddyHiddenWhenDisabled(int scHandle)
    {
        if (teddyHiddenDone) return;
        var allTfs = Resources.FindObjectsOfTypeAll(Il2CppType.Of<Transform>());
        if (allTfs == null) return;
        for (int i = 0; i < allTfs.Length; i++)
        {
            var tf = allTfs[i]?.TryCast<Transform>();
            if (tf == null || tf.gameObject == null || tf.gameObject.scene.handle != scHandle) continue;
            if (tf.name == "Teddy" && tf.parent != null && tf.parent.name == "UsefulObjects")
            {
                foreach (var r in tf.GetComponentsInChildren<Renderer>(true))
                    if (r != null) r.enabled = false;
                foreach (var c in tf.GetComponentsInChildren<Collider>(true))
                    if (c != null) c.enabled = false;
                tf.gameObject.SetActive(false);
                teddyHiddenDone = true;
                Log?.Invoke("Freaky Hu Tao is OFF -> hid Pillow (UsefulObjects/Teddy) for this run.");
                return;
            }
        }
    }

    internal static void Update()
    {
        Scene scene = SceneManager.GetActiveScene();
        if (scene.handle != sceneHandle)
        {
            ResetScene();
            sceneHandle = scene.handle;
        }
        if (!scene.IsValid() || !scene.isLoaded || scene.name != "Scene") return;

        if (!IsEnabled || MiSideBadEnding.IsActive || MiSideGoodEnding.IsActive)
        {
            if (active || killing) DespawnImmediate(false);
            if (!IsEnabled)
                EnsureTeddyHiddenWhenDisabled(scene.handle);
            return;
        }
        if (!EnsureAssetsLoaded()) return;
        EnsureSceneObjects(scene.handle);
        if (slendrinaGo == null) return;

        var starter = Fast.Find<startNewDay>();
        if (starter == null) return;

        // Reset haunt state cleanly when a new day starts
        if (Mathf.Abs(starter.daysCounter - lastKnownDays) > 0.1f)
        {
            bool firstDay = lastKnownDays < 0f;
            lastKnownDays = starter.daysCounter;
            if (!killing)
            {
                DespawnImmediate(false);
                nextSpawnTimer = firstDay ? UnityEngine.Random.Range(10f, 18f) : PickNextSpawnDelay();
            }
        }

        // Placing Pillow (Teddy) into the baby crib permanently banishes Freaky Hu Tao for the entire run
        // and unlocks the "no more freaky" achievement!
        if (starter.slendrinaAppeard && !cribBanishDone)
        {
            cribBanishDone = true;
            if (active || killing)
                DespawnImmediate(true);
            MiSideAchievements.UnlockNoMoreFreaky();
            Log?.Invoke("Pillow placed in baby crib -> Freaky Hu Tao permanently banished for this run!");
            return;
        }
        if (cribBanishDone)
        {
            if (active && !killing) DespawnImmediate(false);
            return;
        }

        if (Time.timeScale <= 0.01f) return;

        // Citlali Menu: god mode calls off a kill that is already under way; "No Hu Tao" keeps her out entirely.
        if (MiSideProtection.Active || MiSideProtection.NoHuTao)
        {
            if (killing || deathWatchdogTimer > 0f)
            {
                CallOffKill(starter);
                return;
            }
            if (MiSideProtection.NoHuTao)
            {
                if (active) DespawnImmediate(true);
                return;
            }
        }

        // Safety watchdog: ensure native death never hangs
        if (deathWatchdogTimer > 0f)
        {
            deathWatchdogTimer -= Time.deltaTime;
            var wdFps = (starter.Player != null) ? starter.Player.GetComponent<FirstPersonController_Egen>() : null;
            var wdEd = Fast.Find<endDay>();
            if ((wdFps != null && wdFps.ragdollIsHere) || (wdEd != null && wdEd.enDayStart))
                deathWatchdogTimer = 0f;
            else if (deathWatchdogTimer <= 0f)
                ForceDirectPlayerDeath(starter, wdFps);
            return;
        }

        float dt = Time.deltaTime;

        // Handle active jumpscare kill sequence: surges zoom to 350% max & shake +50% stronger!
        if (killing)
        {
            killTimer += dt;
            UpdateHuTaoAnimation(dt * 1.4f);
            var killCam = FindGameplayCamera();
            var killFps = (starter.Player != null) ? starter.Player.GetComponent<FirstPersonController_Egen>() : null;
            float killT = Mathf.Clamp01(killTimer / 0.45f);
            float surge = 1f - Mathf.Pow(1f - killT, 3f);
            zoomOverrideActive = true;
            zoomEaseActive = false;
            targetZoomFactor = Mathf.Lerp(PeakStareZoom, MaxDeathZoom, surge); // climbs right up to 350% max!
            currentShakeStrength = DeathShakeMult; // +50% stronger shake than peak stare!

            if (killCam != null && slendrinaGo != null && starter.Player != null)
            {
                Vector3 face = GetFaceTargetWorldPos();
                ApplyUprightAim(starter.Player.transform, killCam, killFps, face, 720f, 720f,
                    PeakStareShakeDeg * DeathShakeMult, dt);
                slendrinaGo.transform.position = killSlendrinaPos + new Vector3(
                    UnityEngine.Random.Range(-0.045f, 0.045f),
                    Mathf.Sin(killTimer * 42f) * 0.035f,
                    UnityEngine.Random.Range(-0.045f, 0.045f));
            }
            SetBloodAlpha(0.75f + 0.25f * Mathf.Sin(killTimer * 28f));
            if (killTimer >= 0.65f)
                FinishSlendrinaKill();
            return;
        }

        // Wait while player is in bed, caught by Citlali, or inactive
        bool playerAwake = starter.Player != null && starter.Player.activeInHierarchy &&
            (starter.playerInBed == null || !starter.playerInBed.activeInHierarchy);
        var fps = playerAwake ? starter.Player.GetComponent<FirstPersonController_Egen>() : null;
        if (!playerAwake || (fps != null && (fps.playerCaught || fps.ragdollIsHere)) || CitlaliAnimExtras.IsHitCameraActive)
        {
            if (active) DespawnImmediate(true);
            return;
        }

        var cam = FindGameplayCamera();
        if (cam == null) return;
        EnsureCameraUpright(cam, fps);

        // Track actual live FOV while idle so starting zoom from an active Z-zoom transitions smoothly
        // WITHOUT ever overwriting SpeedrunUtilities.DefaultFov (60 deg)!
        if (!zoomOverrideActive && !zoomEaseActive)
            currentAppliedFov = cam.fieldOfView;

        if (!active)
        {
            nextSpawnTimer -= dt;
            if (nextSpawnTimer <= 0f)
            {
                if (!TrySpawnHalfBodyFront(starter.Player.transform, cam))
                    nextSpawnTimer = 3f;
            }
            return;
        }

        // Live 25-frame Freaky Hu Tao + Tongue animation & ALWAYS turn her face straight toward the player
        UpdateHuTaoAnimation(dt);
        Vector3 p = slendrinaGo.transform.position;
        Vector3 toP = cam.transform.position - p;
        toP.y = 0f;
        if (toP.sqrMagnitude > 0.001f)
            slendrinaGo.transform.rotation = Quaternion.LookRotation(toP.normalized, Vector3.up);

        // First 0.5s after spawning: lock BOTH player movement and mouse-look, forcing ONLY the camera straight onto Hu Tao's face!
        if (forcedLookTimer > 0f)
        {
            forcedLookTimer = Mathf.Max(0f, forcedLookTimer - dt);
            if (forcedLockFps != null && forcedLockFps.enabled)
                forcedLockFps.enabled = false;
            if (hasForcedLockPos && starter.Player != null)
                starter.Player.transform.position = forcedLockPos;
            Vector3 facePos = GetFaceTargetWorldPos();
            ApplyUprightAim(starter.Player.transform, cam, fps, facePos, 1800f, 1440f, 0.18f, dt);
            zoomOverrideActive = true;
            zoomEaseActive = false;
            targetZoomFactor = Mathf.Max(targetZoomFactor, 1.22f);
            currentShakeStrength = Mathf.Max(currentShakeStrength, 0.22f);
            SetBloodAlpha(0.18f);
            if (forcedLookTimer <= 0f)
                ReleaseForcedLock();
            return;
        }
        else if (forcedLockFps != null)
        {
            ReleaseForcedLock();
        }

        // Weapon banish check
        if (Input.GetMouseButtonDown(0) && IsPlayerStaringAtSlendrina(cam))
        {
            var inv = Fast.Find<InventoryController>();
            bool armed = inv != null && (inv.haveoldShotgun || inv.havearmborst || inv.havepepperspray);
            if (armed)
            {
                DespawnImmediate(true);
                nextSpawnTimer = 45f;
                Log?.Invoke("Player banished Freaky Hu Tao with weapon!");
                return;
            }
        }

        // Progressive zoom + progressive screen shake while staring; instant vanish on look-away!
        bool staring = IsPlayerStaringAtSlendrina(cam);
        float killThresh = GetStareKillThreshold();
        if (staring)
        {
            playerSawHer = true;
            stareTimer += dt;
            if (!playedNearSfx)
            {
                playedNearSfx = true;
                if (mainAudio != null && clipSeeNear != null) mainAudio.PlayOneShot(clipSeeNear, 0.9f);
            }

            float ratio = Mathf.Clamp01(stareTimer / killThresh);
            float smoothR = ratio * ratio * (3f - 2f * ratio);
            SetBloodAlpha(ratio * 0.85f);

            // Progressive zoom (100% -> 260%, surging to 350% upon death) & progressive shake (0.1 -> 1.0, +50% on death)
            zoomOverrideActive = true;
            zoomEaseActive = false;
            targetZoomFactor = Mathf.Lerp(1.05f, PeakStareZoom, smoothR);
            currentShakeStrength = Mathf.Lerp(0.12f, 1.0f, ratio);

            // Keep Freaky Hu Tao framed cleanly at half-body distance & pull gaze upright toward her face + tongue
            Vector3 facePos = GetFaceTargetWorldPos();
            float yawPullDeg = Mathf.Lerp(55f, 135f, ratio);
            float pitchPullDeg = Mathf.Lerp(45f, 105f, ratio);
            ApplyUprightAim(starter.Player.transform, cam, fps, facePos, yawPullDeg, pitchPullDeg,
                PeakStareShakeDeg * currentShakeStrength, dt);

            if (stareTimer >= killThresh)
            {
                if (MiSideProtection.Active)
                {
                    CallOffKill(starter);
                    return;
                }
                TriggerSlendrinaKill(cam, starter.Player.transform);
                return;
            }
        }
        else
        {
            if (playerSawHer)
            {
                DespawnImmediate(true);
                EnsureCameraUpright(cam, fps);
                nextSpawnTimer = PickNextSpawnDelay();
                Log?.Invoke("Player looked away from Freaky Hu Tao -> vanished immediately.");
                return;
            }
            stareTimer = Mathf.Max(0f, stareTimer - dt * 1.4f);
            SetBloodAlpha(Mathf.Clamp01(stareTimer / killThresh) * 0.85f);
        }

        activeTimer -= dt;
        if (activeTimer <= 0f && !staring)
        {
            DespawnImmediate(true);
            nextSpawnTimer = PickNextSpawnDelay();
        }
    }

    // Applies smooth optical zoom (up to 350% at death), progressive camera shake (+50% at death),
    // and 0.5s Cubic Ease-Out zoom return after death (even across death/ragdoll cameras!).
    internal static void LateUpdate()
    {
        if (Time.timeScale <= 0.01f) return;

        // Re-enforce upright face lock + position lock in LateUpdate during the 0.5s forced spawn look!
        if (active && !killing && forcedLookTimer > 0f && slendrinaGo != null)
        {
            var camLock = FindGameplayCamera();
            var starterLock = Fast.Find<startNewDay>();
            if (camLock != null && starterLock != null && starterLock.Player != null)
            {
                if (forcedLockFps != null && forcedLockFps.enabled)
                    forcedLockFps.enabled = false;
                if (hasForcedLockPos)
                    starterLock.Player.transform.position = forcedLockPos;
                var fpsLock = starterLock.Player.GetComponent<FirstPersonController_Egen>();
                ApplyUprightAim(starterLock.Player.transform, camLock, fpsLock, GetFaceTargetWorldPos(), 1800f, 1440f, 0.12f, Time.deltaTime);
            }
        }

        if (zoomOverrideActive)
        {
            var cam = FindGameplayCamera();
            if (cam == null) return;
            float desiredFov = ComputeZoomFov(targetZoomFactor);
            float lerpSpeed = killing ? 16f : 9f;
            currentAppliedFov = Mathf.Lerp(currentAppliedFov, desiredFov, Mathf.Clamp01(Time.deltaTime * lerpSpeed));
            cam.fieldOfView = currentAppliedFov;

            if (currentShakeStrength > 0.005f)
            {
                if (shakeCam != cam)
                {
                    RestoreCameraShakeImmediate();
                    shakeCam = cam;
                    shakeCamBaseLocalPos = cam.transform.localPosition;
                    shakeCamHasBasePos = true;
                }
                float amp = PeakStareShakePos * currentShakeStrength;
                cam.transform.localPosition = shakeCamBaseLocalPos + new Vector3(
                    UnityEngine.Random.Range(-amp, amp),
                    UnityEngine.Random.Range(-amp, amp),
                    0f);
            }
            else
            {
                RestoreCameraShakeImmediate();
            }
            return;
        }

        if (zoomEaseActive)
        {
            RestoreCameraShakeImmediate();
            zoomEaseElapsed += Time.unscaledDeltaTime;
            float t = Mathf.Clamp01(zoomEaseElapsed / ZoomEaseOutDuration);
            // Smooth Cubic Ease-Out over 0.5s back to canonical DefaultFov (100% scale, never poisoned by Z-zoom!)
            float easeOut = 1f - Mathf.Pow(1f - t, 3f);
            float defFov = SpeedrunUtilities.DefaultFov;
            float fov = Mathf.Lerp(zoomEaseStartFov, defFov, easeOut);
            currentAppliedFov = fov;

            // Apply across active game/death cameras so the 0.5s ease-out is seamlessly visible right after death!
            foreach (var cam in Camera.allCameras)
            {
                if (cam == null || !cam.enabled || !cam.gameObject.activeInHierarchy) continue;
                if (cam.cameraType != CameraType.Game || cam.targetTexture != null) continue;
                cam.fieldOfView = fov;
            }

            if (t >= 1f)
            {
                zoomEaseActive = false;
                currentAppliedFov = defFov;
            }
        }
    }

    internal static void Release()
    {
        ResetScene();
        if (hutaoMesh != null) UnityEngine.Object.Destroy(hutaoMesh);
        if (hutaoMaterials != null)
        {
            for (int i = 0; i < hutaoMaterials.Length; i++)
                if (hutaoMaterials[i] != null) UnityEngine.Object.Destroy(hutaoMaterials[i]);
        }
        if (texFaceDiff != null) UnityEngine.Object.Destroy(texFaceDiff);
        if (texBodyDiff != null) UnityEngine.Object.Destroy(texBodyDiff);
        if (texHairDiff != null) UnityEngine.Object.Destroy(texHairDiff);
        if (texTongue != null) UnityEngine.Object.Destroy(texTongue);
        if (texBlood != null) UnityEngine.Object.Destroy(texBlood);
        hutaoMesh = null;
        hutaoMaterials = null;
        animFrames = null;
        workVerts = null;
        texFaceDiff = texBodyDiff = texHairDiff = texTongue = texBlood = null;
        clipSeeNear = clipScream = null;
        if (audioBundle != null) AssetBundle.Unload_Injected(audioBundle.m_CachedPtr, false);
        audioBundle = null;
        assetsLoaded = false;
        materialsBuilt = false;
        sceneHandle = int.MinValue;
    }
}
