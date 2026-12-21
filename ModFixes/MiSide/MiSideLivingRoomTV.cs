using System;
using System.IO;
using System.Text;
using BepInEx;
using UnityEngine;
using UnityEngine.Bindings;
using UnityEngine.SceneManagement;
using UnityEngine.UI;
using UnityEngine.Video;

/// <summary>
/// Interactive Living Room TV Remote (picked up from Center_Sofa, dropped with Space with noise alert,
/// Left Click while holding toggles the Large Living Room TV ON/OFF playing bundled klee-walking.mp4).
/// Strictly targets ONLY the Large Living Room TV in RumBV (NOT the small TV in the back hallway!).
/// </summary>
internal static class MiSideLivingRoomTV
{
    internal static Action<string> Log;

    private enum RemoteState
    {
        None,
        InWorld,
        Held
    }

    // Large Living Room TV screen plane (exact world bounds of Blink rid=8128 in RumBV, facing -Z)
    private static readonly Vector3 TvScreenCenter = new Vector3(-16.1085f, 15.7585f, 12.898f);
    private const float TvScreenWidth = 2.447f;
    private const float TvScreenHeight = 1.427f;

    // Persistent loaded remote mesh payload (MIRMT001)
    private static bool loadAttempted;
    private static bool loaded;
    private static Mesh remoteMesh;
    private static Vector3 restWorldCenter = new Vector3(-17.353f, 14.314f, 4.751f);

    // Per-scene runtime objects
    private static int activeSceneHandle = int.MinValue;
    private static bool spawnedForScene;
    private static GameObject remoteGo;
    private static BoxCollider remoteCol;
    private static Rigidbody remoteRb;
    private static RemoteState state = RemoteState.None;

    // Drop noise tracking (so Citlali hears the TV remote when it impacts a surface!)
    private static bool dropNoisePending;
    private static float dropNoiseTimer;
    private static float dropPrevVelY;
    private static bool dropSeenFalling;

    // Bottom HUD caption ("TV remote") & action prompt
    private static GameObject captionGo;
    private static Text captionText;
    private static string lastCaptionStr = "";
    private static bool showCaptionNow;
    private static float holdCaptionTimer;

    // Large Living Room TV VideoPlayer + sRGB RenderTexture + 3D AudioSource
    private static bool tvPowerOn;
    private static GameObject tvScreenGo;
    private static MeshRenderer tvScreenMr;
    private static Material tvScreenMat;
    private static RenderTexture tvRT;
    private static VideoPlayer tvVideoPlayer;
    private static AudioSource tvAudio;
    private static bool tvPrepared;
    private static float tvStartTimeout;

    // Cached references
    private static PickUp cachedPickUp;

    internal static bool IsHoldingRemote => spawnedForScene && state == RemoteState.Held;

    private static unsafe void SetVideoUrlNoSpan(VideoPlayer vp, string url)
    {
        fixed (char* ptr = url)
        {
            var span = new ManagedSpanWrapper(ptr, url.Length);
            VideoPlayer.set_url_Injected(vp.m_CachedPtr, ref span);
        }
    }

    private static bool EnsureLoaded()
    {
        if (loadAttempted) return loaded;
        loadAttempted = true;
        string path = Path.Combine(Paths.PluginPath, "CitlaliMod", "miside-tv-remote.bin");
        if (!File.Exists(path))
        {
            Log?.Invoke("[LivingTV] Missing miside-tv-remote.bin at " + path);
            return false;
        }
        try
        {
            using (var r = new BinaryReader(File.OpenRead(path)))
            {
                if (Encoding.ASCII.GetString(r.ReadBytes(8)) != "MIRMT001")
                    throw new InvalidDataException("miside-tv-remote.bin magic mismatch");
                restWorldCenter = new Vector3(r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
                int vc = r.ReadInt32();
                int ic = r.ReadInt32();
                var v = new Vector3[vc];
                var n = new Vector3[vc];
                var u = new Vector2[vc];
                for (int i = 0; i < vc; i++) v[i] = new Vector3(r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
                for (int i = 0; i < vc; i++) n[i] = new Vector3(r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
                for (int i = 0; i < vc; i++) u[i] = new Vector2(r.ReadSingle(), r.ReadSingle());
                var idx = new int[ic];
                for (int i = 0; i < ic; i++) idx[i] = r.ReadInt32();

                remoteMesh = new Mesh { name = "MiSide_LivingRoom_TVRemote_Mesh", hideFlags = HideFlags.HideAndDontSave };
                remoteMesh.vertices = v;
                remoteMesh.normals = n;
                remoteMesh.uv = u;
                remoteMesh.triangles = idx;
                remoteMesh.RecalculateBounds();
                loaded = true;
                Log?.Invoke("[LivingTV] Loaded miside-tv-remote.bin (verts=" + vc + ", tris=" + (ic / 3) + ", rest=" + restWorldCenter.ToString("F3") + ").");
            }
        }
        catch (Exception ex)
        {
            Log?.Invoke("[LivingTV] Failed loading miside-tv-remote.bin: " + ex);
            loaded = false;
        }
        return loaded;
    }

    private static PickUp GetPickUp()
    {
        if (cachedPickUp == null) cachedPickUp = Fast.Find<PickUp>();
        return cachedPickUp;
    }

    private static bool IsPlayerHoldingOtherItem()
    {
        if (MiSideEnvironment.IsHoldingKitchenKnife || MiSideCooking.IsHoldingAnyItem || MiSideWineCup.IsHoldingCup)
            return true;
        var p = GetPickUp();
        if (p == null) return false;
        if (p.melon != null && p.melon.activeInHierarchy) return true;
        if (p.dropObjectButton != null && p.dropObjectButton.activeInHierarchy) return true;
        return p.dropObject;
    }

    private static void PlayClickSfx(Vector3 pos, float vol = 0.72f)
    {
        var p = GetPickUp();
        if (p != null && p.plockaUppObject != null)
            AudioSource.PlayClipAtPoint(p.plockaUppObject, pos, Mathf.Clamp01(vol * MiSideMusic.SfxVolume));
    }

    private static void EnsureSpawned()
    {
        var scene = SceneManager.GetActiveScene();
        if (!scene.IsValid() || !scene.isLoaded || scene.name != "Scene") return;
        if (scene.handle != activeSceneHandle)
        {
            ResetScene();
            activeSceneHandle = scene.handle;
        }
        if (spawnedForScene) return;
        if (!EnsureLoaded() || remoteMesh == null) return;
        if (!MiSideEnvironment.TryGetMaterial("Remote", out var mat) || mat == null) return;

        remoteGo = new GameObject("MiSide_LivingRoom_TVRemote");
        remoteGo.transform.position = restWorldCenter;
        remoteGo.transform.rotation = Quaternion.identity;
        remoteGo.transform.localScale = Vector3.one;
        remoteGo.AddComponent<MeshFilter>().sharedMesh = remoteMesh;
        var mr = remoteGo.AddComponent<MeshRenderer>();
        mr.sharedMaterials = new[] { mat };
        mr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.On;
        mr.receiveShadows = true;

        var b = remoteMesh.bounds;
        remoteCol = remoteGo.AddComponent<BoxCollider>();
        remoteCol.center = b.center;
        // Generous raycast hitbox on sofa cushion while keeping resting height accurate!
        remoteCol.size = new Vector3(
            Mathf.Max(b.size.x + 0.10f, 0.52f),
            Mathf.Max(b.size.y + 0.08f, 0.14f),
            Mathf.Max(b.size.z + 0.12f, 0.24f));

        remoteRb = remoteGo.AddComponent<Rigidbody>();
        remoteRb.mass = 0.25f;
        remoteRb.drag = 0.4f;
        remoteRb.angularDrag = 0.8f;
        remoteRb.useGravity = true;
        remoteRb.isKinematic = true; // Rests cleanly on sofa until picked up & dropped!

        state = RemoteState.InWorld;
        spawnedForScene = true;
        Log?.Invoke("[LivingTV] Spawned interactive Living Room TV Remote on Center_Sofa at " + restWorldCenter.ToString("F3") + ".");
    }

    private static void EnsureCaptionUI()
    {
        if (captionGo != null) return;
        Transform canvasT = null;
        var canvasGo = GameObject.Find("Canvas");
        if (canvasGo != null) canvasT = canvasGo.transform;
        if (canvasT == null)
        {
            var c = Fast.Find<Canvas>();
            if (c != null) canvasT = c.transform;
        }
        if (canvasT == null) return;

        Font font = MiSideFonts.UiFont ?? Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf") ?? Resources.GetBuiltinResource<Font>("Arial.ttf");
        captionGo = new GameObject("MiSide_TVRemoteCaption");
        captionGo.layer = canvasT.gameObject.layer;
        captionGo.transform.SetParent(canvasT, false);
        var rt = captionGo.AddComponent<RectTransform>();
        rt.anchorMin = new Vector2(0.5f, 0.5f);
        rt.anchorMax = new Vector2(0.5f, 0.5f);
        rt.pivot = new Vector2(0.5f, 0.5f);
        rt.anchoredPosition = new Vector2(0f, -152f);
        rt.sizeDelta = new Vector2(560f, 34f);
        rt.localScale = Vector3.one;

        captionText = captionGo.AddComponent<Text>();
        captionText.font = font;
        captionText.fontSize = 24;
        captionText.alignment = TextAnchor.MiddleCenter;
        captionText.horizontalOverflow = HorizontalWrapMode.Overflow;
        captionText.verticalOverflow = VerticalWrapMode.Overflow;
        captionText.color = Color.white;
        captionText.raycastTarget = false;
        var ol = captionGo.AddComponent<Outline>();
        ol.effectColor = new Color(0f, 0f, 0f, 0.90f);
        ol.effectDistance = new Vector2(1.4f, -1.4f);
        captionGo.SetActive(false);
    }

    private static void SetCaption(string msg, bool visible)
    {
        if (!visible)
        {
            if (captionGo != null && captionGo.activeSelf) captionGo.SetActive(false);
            return;
        }
        EnsureCaptionUI();
        if (captionGo == null || captionText == null) return;
        if (lastCaptionStr != msg)
        {
            captionText.text = msg;
            lastCaptionStr = msg;
        }
        if (!captionGo.activeSelf) captionGo.SetActive(true);
    }

    internal static bool FindLookedAction(Camera cam)
    {
        showCaptionNow = false;
        if (!spawnedForScene || state != RemoteState.InWorld || remoteGo == null || remoteCol == null || cam == null)
            return false;
        if (IsPlayerHoldingOtherItem()) return false;

        const float maxDist = 5.4f;
        var hits = Physics.RaycastAll(cam.transform.position, cam.transform.forward, maxDist, -1, QueryTriggerInteraction.Ignore);
        if (hits == null || hits.Length == 0) return false;

        float targetDist = float.MaxValue;
        float blockerDist = float.MaxValue;
        for (int i = 0; i < hits.Length; i++)
        {
            var col = hits[i].collider;
            if (col == null) continue;
            float d = hits[i].distance;
            if (col == remoteCol)
            {
                if (d < targetDist) targetDist = d;
                continue;
            }
            if (col.isTrigger) continue;
            if (col.name == "Player" || col.transform.IsChildOf(cam.transform.root)) continue;
            if (d < blockerDist) blockerDist = d;
        }

        if (targetDist <= maxDist && targetDist < blockerDist + 0.15f)
        {
            showCaptionNow = true;
            return true;
        }
        return false;
    }

    internal static void ExecutePickup(Camera cam)
    {
        if (!spawnedForScene || state != RemoteState.InWorld || remoteGo == null || IsPlayerHoldingOtherItem())
            return;

        state = RemoteState.Held;
        dropNoisePending = false;
        if (remoteCol != null) remoteCol.enabled = false;
        if (remoteRb != null)
        {
            remoteRb.isKinematic = true;
            remoteRb.velocity = Vector3.zero;
            remoteRb.angularVelocity = Vector3.zero;
        }
        if (cam != null)
            remoteGo.transform.SetParent(cam.transform, false);
        holdCaptionTimer = 2.6f;
        PlayClickSfx(remoteGo.transform.position, 0.80f);
        Log?.Invoke("[LivingTV] Player picked up Living Room TV Remote.");
    }

    private static void DropHeldRemote(Camera cam)
    {
        if (state != RemoteState.Held || remoteGo == null) return;
        state = RemoteState.InWorld;
        remoteGo.transform.SetParent(null, true);
        Vector3 dropPos = cam != null
            ? (cam.transform.position + cam.transform.forward * 0.95f - Vector3.up * 0.20f)
            : remoteGo.transform.position;
        remoteGo.transform.position = dropPos;
        remoteGo.transform.localScale = Vector3.one;
        if (remoteCol != null) remoteCol.enabled = true;
        if (remoteRb != null)
        {
            remoteRb.isKinematic = false;
            remoteRb.useGravity = true;
            remoteRb.velocity = cam != null ? (cam.transform.forward * 1.55f + Vector3.up * 0.35f) : Vector3.zero;
            remoteRb.angularVelocity = new Vector3(
                UnityEngine.Random.Range(-2.0f, 2.0f),
                UnityEngine.Random.Range(-2.0f, 2.0f),
                UnityEngine.Random.Range(-2.0f, 2.0f));
        }
        dropNoisePending = true;
        dropNoiseTimer = 0f;
        dropPrevVelY = remoteRb != null ? remoteRb.velocity.y : 0f;
        dropSeenFalling = false;
        holdCaptionTimer = 0f;
        Log?.Invoke("[LivingTV] Dropped Living Room TV Remote.");
    }

    private static string ResolveTvVideoPath()
    {
        string bundled = Path.Combine(Paths.PluginPath, "CitlaliMod", "klee-walking.mp4");
        if (File.Exists(bundled)) return bundled;
        return null;
    }

    private static void EnsureTvVideoRig()
    {
        if (tvScreenGo != null && tvVideoPlayer != null) return;

        tvRT = new RenderTexture(1920, 1080, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB);
        tvRT.name = "MiSide_LivingRoomTV_RT";
        tvRT.Create();
        RenderTexture prev = RenderTexture.active;
        RenderTexture.active = tvRT;
        GL.Clear(true, true, Color.black);
        RenderTexture.active = prev;

        tvScreenGo = GameObject.CreatePrimitive(PrimitiveType.Quad);
        tvScreenGo.name = "MiSide_LivingRoomTV_Screen";
        var col = tvScreenGo.GetComponent<Collider>();
        if (col != null) UnityEngine.Object.Destroy(col);
        // Unity Quad faces -Z by default when rotation = identity -> faces straight South toward the Living Room sofa!
        tvScreenGo.transform.position = TvScreenCenter;
        tvScreenGo.transform.rotation = Quaternion.identity;
        tvScreenGo.transform.localScale = new Vector3(TvScreenWidth, TvScreenHeight, 1f);

        var sh = Shader.Find("Unlit/Texture") ?? Shader.Find("Sprites/Default") ?? Shader.Find("Standard");
        tvScreenMat = new Material(sh) { name = "MiSide_LivingRoomTV_Mat", hideFlags = HideFlags.HideAndDontSave };
        if (tvScreenMat.HasProperty("_MainTex")) tvScreenMat.SetTexture("_MainTex", tvRT);
        if (tvScreenMat.HasProperty("_Color")) tvScreenMat.SetColor("_Color", Color.white);

        tvScreenMr = tvScreenGo.GetComponent<MeshRenderer>();
        tvScreenMr.sharedMaterial = tvScreenMat;
        tvScreenMr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        tvScreenMr.receiveShadows = false;

        tvAudio = tvScreenGo.AddComponent<AudioSource>();
        tvAudio.playOnAwake = false;
        tvAudio.loop = true;
        tvAudio.spatialBlend = 1.0f;
        tvAudio.rolloffMode = AudioRolloffMode.Linear;
        tvAudio.minDistance = 4.5f;
        tvAudio.maxDistance = 26.0f;
        tvAudio.volume = Mathf.Clamp01(0.82f * MiSideMusic.SfxVolume);

        tvVideoPlayer = tvScreenGo.AddComponent<VideoPlayer>();
        tvVideoPlayer.playOnAwake = false;
        tvVideoPlayer.isLooping = true;
        tvVideoPlayer.skipOnDrop = true;
        tvVideoPlayer.source = VideoSource.Url;
        tvVideoPlayer.renderMode = VideoRenderMode.RenderTexture;
        tvVideoPlayer.targetTexture = tvRT;
        tvVideoPlayer.aspectRatio = VideoAspectRatio.Stretch;
        tvVideoPlayer.audioOutputMode = VideoAudioOutputMode.AudioSource;
        tvVideoPlayer.controlledAudioTrackCount = 1;
        tvVideoPlayer.EnableAudioTrack(0, true);
        tvVideoPlayer.SetTargetAudioSource(0, tvAudio);

        string vidPath = ResolveTvVideoPath();
        if (!string.IsNullOrEmpty(vidPath))
        {
            SetVideoUrlNoSpan(tvVideoPlayer, vidPath);
            Log?.Invoke("[LivingTV] Configured Large Living Room TV VideoPlayer with " + vidPath);
        }
        else
        {
            Log?.Invoke("[LivingTV] WARNING: klee-walking.mp4 not found in CitlaliMod folder!");
        }

        tvScreenGo.SetActive(false);
    }

    private static void ToggleLivingRoomTv(Camera cam)
    {
        if (cam != null) PlayClickSfx(cam.transform.position, 0.78f);

        if (tvPowerOn)
        {
            tvPowerOn = false;
            tvPrepared = false;
            if (tvVideoPlayer != null) tvVideoPlayer.Stop();
            if (tvAudio != null) tvAudio.Stop();
            if (tvScreenGo != null) tvScreenGo.SetActive(false);
            Log?.Invoke("[LivingTV] Turned Large Living Room TV OFF.");
            return;
        }

        string vidPath = ResolveTvVideoPath();
        if (string.IsNullOrEmpty(vidPath))
        {
            Log?.Invoke("[LivingTV] Cannot turn TV ON: missing klee-walking.mp4.");
            return;
        }

        EnsureTvVideoRig();
        if (tvVideoPlayer == null || tvScreenGo == null) return;

        tvPowerOn = true;
        tvPrepared = false;
        tvStartTimeout = 0f;
        tvScreenGo.SetActive(true);
        if (tvAudio != null)
            tvAudio.volume = Mathf.Clamp01(0.82f * MiSideMusic.SfxVolume);
        tvVideoPlayer.Prepare();
        Log?.Invoke("[LivingTV] Turned Large Living Room TV ON -> preparing klee-walking.mp4...");
    }

    internal static void Tick(Camera cam)
    {
        EnsureSpawned();
        if (!spawnedForScene) return;

        // Keep TV audio volume in sync & pause/resume cleanly with Escape pause menu
        if (tvPowerOn && tvVideoPlayer != null)
        {
            if (Time.timeScale <= 0.01f)
            {
                if (tvVideoPlayer.isPlaying) tvVideoPlayer.Pause();
                if (tvAudio != null && tvAudio.isPlaying) tvAudio.Pause();
                return;
            }
            if (tvAudio != null)
                tvAudio.volume = Mathf.Clamp01(0.82f * MiSideMusic.SfxVolume);

            if (!tvPrepared)
            {
                tvStartTimeout += Time.deltaTime;
                if (tvVideoPlayer.isPrepared)
                {
                    tvPrepared = true;
                    tvVideoPlayer.Play();
                    Log?.Invoke("[LivingTV] Playing klee-walking.mp4 on Large Living Room TV (len=" + tvVideoPlayer.length.ToString("F2") + "s).");
                }
                else if (tvStartTimeout > 6.0f)
                {
                    tvPrepared = true;
                    tvVideoPlayer.Play();
                }
            }
            else if (!tvVideoPlayer.isPlaying)
            {
                tvVideoPlayer.Play();
            }
        }

        if (Time.timeScale <= 0.01f) return;
        float dt = Mathf.Min(Time.deltaTime, 0.05f);

        // Drop noise alert for Citlali strictly on REAL surface impact (never in mid-air!)
        if (dropNoisePending && state == RemoteState.InWorld && remoteGo != null && remoteRb != null)
        {
            int status = MiSideEnvironment.TickDroppedBodyImpact(remoteRb, ref dropNoiseTimer, ref dropPrevVelY, ref dropSeenFalling, dt);
            if (status != 0)
            {
                dropNoisePending = false;
                if (status > 0)
                    MiSideEnvironment.EmitNoiseAlertForCitlali(remoteGo.transform.position, true, 0.78f);
            }
        }

        if (state == RemoteState.Held && remoteGo != null)
        {
            if (Input.GetKeyDown(KeyCode.Space) || IsPlayerHoldingOtherItem())
            {
                DropHeldRemote(cam);
            }
            else
            {
                if (cam != null)
                {
                    if (remoteGo.transform.parent != cam.transform)
                        remoteGo.transform.SetParent(cam.transform, false);
                    float bob = Mathf.Sin(Time.time * 2.2f) * 0.006f;
                    // Hold TV remote naturally in right hand pointed forward like a real remote
                    remoteGo.transform.localPosition = new Vector3(0.32f, -0.28f + bob, 0.56f);
                    remoteGo.transform.localRotation = Quaternion.Euler(14f, -104f, -8f);
                    remoteGo.transform.localScale = Vector3.one * 0.72f;
                }

                // Left Mouse Button toggles the Large Living Room TV ON/OFF!
                if (!Cursor.visible && !CitlaliAnimExtras.IsHitCameraActive && Input.GetMouseButtonDown(0))
                {
                    ToggleLivingRoomTv(cam);
                }
            }
        }

        if (holdCaptionTimer > 0f) holdCaptionTimer -= dt;
        bool wantCap = showCaptionNow || (state == RemoteState.Held && holdCaptionTimer > 0f);
        SetCaption("TV remote", wantCap);
    }

    internal static void ForceDropOnPlayerKo()
    {
        if (state == RemoteState.Held && remoteGo != null)
        {
            DropHeldRemote(Camera.main);
            dropNoisePending = false;
        }
        SetCaption("", false);
    }

    internal static void ResetScene()
    {
        tvPowerOn = false;
        tvPrepared = false;
        if (tvVideoPlayer != null) tvVideoPlayer.Stop();
        if (tvScreenGo != null) UnityEngine.Object.Destroy(tvScreenGo);
        if (tvScreenMat != null) UnityEngine.Object.Destroy(tvScreenMat);
        if (tvRT != null) { tvRT.Release(); UnityEngine.Object.Destroy(tvRT); }
        if (remoteGo != null) UnityEngine.Object.Destroy(remoteGo);
        if (captionGo != null) UnityEngine.Object.Destroy(captionGo);
        tvScreenGo = null; tvScreenMr = null; tvScreenMat = null; tvRT = null; tvVideoPlayer = null; tvAudio = null;
        remoteGo = null; remoteCol = null; remoteRb = null;
        captionGo = null; captionText = null; lastCaptionStr = "";
        state = RemoteState.None;
        spawnedForScene = false;
        showCaptionNow = false;
        holdCaptionTimer = 0f;
        dropNoisePending = false;
        dropNoiseTimer = 0f;
        cachedPickUp = null;
        activeSceneHandle = int.MinValue;
    }

    internal static void Dispose()
    {
        ResetScene();
        if (remoteMesh != null) UnityEngine.Object.Destroy(remoteMesh);
        remoteMesh = null;
        loadAttempted = false;
        loaded = false;
    }
}
