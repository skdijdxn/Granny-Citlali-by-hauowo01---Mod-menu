using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using BepInEx;
using HarmonyLib;
using Il2CppInterop.Runtime;
using UnityEngine;
using UnityEngine.Bindings;
using UnityEngine.SceneManagement;
using UnityEngine.UI;
using UnityEngine.Video;

// Replaces ALL vanilla Granny Bad Endings (GameOverScene1..4 & gameOverNoGranny) with two custom full-screen MP4 videos:
//  - Bad Ending 1 (bad-ending-1.mp4): plays fullscreen with audio -> automatically returns to Main Menu ("Menu").
//  - Bad Ending 2 (bad-ending-2.mp4): plays fullscreen with audio -> at frame 197 displays the alpha-transparent
//    Minecraft "You Died!" overlay (miside-bad-ending-youdied.bin) with two clickable buttons:
//      * "Respawn"      -> starts a fresh gameplay run ("Scene") keeping all current difficulty/settings
//      * "Title Screen" -> returns to Main Menu ("Menu")
//    Buttons are ONLY clickable after frame 197; if the video finishes without a click, it stays frozen on its last frame!
internal static class MiSideBadEnding
{
    internal static Action<string> Log;

    private const int BadEnding2OverlayFrame = 197;
    private const double BadEnding2OverlaySeconds = 197.0 / 30.0;
    private const string FallbackBadEnding1 = @"F:\animation\Granny\New animation\bad ending 1.mp4";
    private const string FallbackBadEnding2 = @"F:\animation\Granny\New animation\bad ending 2.mp4";

    // Exact normalized button rects measured from you werekilled.jpg (2732 x 1536, Unity bottom-up Y):
    //   Respawn:      x=[0.2646..0.7328], y_top=[0.5501..0.6328] -> y_bottom=[0.3672..0.4499]
    //   Title Screen: x=[0.2646..0.7328], y_top=[0.6510..0.7331] -> y_bottom=[0.2669..0.3490]
    private static readonly Rect RespawnNormRect = new Rect(0.2646f, 0.3672f, 0.7328f - 0.2646f, 0.4499f - 0.3672f);
    private static readonly Rect TitleNormRect   = new Rect(0.2646f, 0.2669f, 0.7328f - 0.2646f, 0.3490f - 0.2669f);

    private enum Phase
    {
        None,
        Preparing,
        Playing,
        FrozenOnLastFrame
    }

    private static int activeSceneHandle = int.MinValue;
    private static bool vanillaPreSilenced;
    private static playerDead cachedPlayerDead;
    private static readonly List<GameObject> VanillaGameOverRoots = new List<GameObject>();

    private static Phase phase = Phase.None;
    private static int selectedEnding; // 1 or 2
    private static float phaseTimer;
    private static bool videoStarted;
    private static bool overlayVisible;
    private static bool actionTriggered;

    // Persistent RGBA32 overlay texture (loaded once from miside-bad-ending-youdied.bin)
    private static Texture2D youDiedTex;
    private static bool youDiedLoadAttempted;

    // Fullscreen Canvas / VideoPlayer / Overlay objects
    private static GameObject rootGo;
    private static RectTransform videoFrameRect;
    private static RawImage videoSurfaceRaw;
    private static RawImage youDiedOverlayRaw;
    private static Image respawnHoverImg;
    private static Image titleHoverImg;
    private static RenderTexture videoRT;
    private static VideoPlayer videoPlayer;
    private static AudioSource videoAudio;

    internal static bool IsActive => phase != Phase.None;

    private static unsafe void SetVideoUrlNoSpan(VideoPlayer vp, string url)
    {
        fixed (char* ptr = url)
        {
            var span = new ManagedSpanWrapper(ptr, url.Length);
            VideoPlayer.set_url_Injected(vp.m_CachedPtr, ref span);
        }
    }

    private static unsafe Texture2D EnsureYouDiedTexture()
    {
        if (youDiedTex != null || youDiedLoadAttempted) return youDiedTex;
        youDiedLoadAttempted = true;
        string path = Path.Combine(Paths.PluginPath, "CitlaliMod", "miside-bad-ending-youdied.bin");
        if (!File.Exists(path))
        {
            Log?.Invoke("[BadEnding] Missing overlay texture: " + path);
            return null;
        }
        try
        {
            using (var r = CitlaliAnimExtras.OpenPayloadReader(path))
            {
                if (Encoding.ASCII.GetString(r.ReadBytes(8)) != "MIYDK001")
                    throw new InvalidDataException("Bad MIYDK001 header");
                int w = r.ReadInt32();
                int h = r.ReadInt32();
                int len = r.ReadInt32();
                byte[] rgba = r.ReadBytes(len);
                if (rgba.Length != len)
                    throw new EndOfStreamException("Truncated MIYDK001 RGBA payload");

                youDiedTex = new Texture2D(w, h, TextureFormat.RGBA32, false)
                {
                    name = "MiSide_BadEnding_YouDiedTex",
                    wrapMode = TextureWrapMode.Clamp,
                    filterMode = FilterMode.Bilinear,
                    hideFlags = HideFlags.HideAndDontSave
                };
                fixed (byte* ptr = rgba)
                    youDiedTex.LoadRawTextureData((IntPtr)ptr, rgba.Length);
                youDiedTex.Apply(false, false);
                Log?.Invoke("[BadEnding] Loaded You Died alpha overlay (" + w + "x" + h + ").");
            }
        }
        catch (Exception ex)
        {
            Log?.Invoke("[BadEnding] Failed loading You Died overlay: " + ex);
            youDiedTex = null;
        }
        return youDiedTex;
    }

    private static string ResolveVideoPath(int endingIndex)
    {
        string file = endingIndex == 1 ? "bad-ending-1.mp4" : "bad-ending-2.mp4";
        string bundled = Path.Combine(Paths.PluginPath, "CitlaliMod", file);
        if (File.Exists(bundled)) return bundled;
        string fallback = endingIndex == 1 ? FallbackBadEnding1 : FallbackBadEnding2;
        if (File.Exists(fallback)) return fallback;
        return null;
    }

    // Pre-silences ALL vanilla Granny GameOver cutscenes (GameOverScene1..4 & GrannyEndParent1) on Scene load
    // WITHOUT destroying their GameObjects, so when Granny triggers Game Over they signal us cleanly with ZERO flicker or sound!
    private static void PreSilenceVanillaGameOverObjects(int sceneHandle)
    {
        if (vanillaPreSilenced) return;
        VanillaGameOverRoots.Clear();
        cachedPlayerDead = null;

        var allDead = Resources.FindObjectsOfTypeAll(Il2CppType.Of<playerDead>());
        if (allDead != null)
        {
            for (int i = 0; i < allDead.Length; i++)
            {
                var d = allDead[i]?.TryCast<playerDead>();
                if (d != null && d.gameObject != null && d.gameObject.scene.handle == sceneHandle)
                {
                    cachedPlayerDead = d;
                    break;
                }
            }
        }

        var allTfs = Resources.FindObjectsOfTypeAll(Il2CppType.Of<Transform>());
        if (allTfs != null)
        {
            for (int i = 0; i < allTfs.Length; i++)
            {
                var tf = allTfs[i]?.TryCast<Transform>();
                if (tf == null || tf.gameObject == null || tf.gameObject.scene.handle != sceneHandle) continue;
                string nm = tf.name;
                if (nm.StartsWith("GameOverScene1", StringComparison.OrdinalIgnoreCase) ||
                    nm.StartsWith("GameOverScene2", StringComparison.OrdinalIgnoreCase) ||
                    nm.StartsWith("GameOverScene3", StringComparison.OrdinalIgnoreCase) ||
                    nm.StartsWith("GameOverScene4", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(nm, "GrannyEndParent1", StringComparison.OrdinalIgnoreCase))
                {
                    var go = tf.gameObject;
                    VanillaGameOverRoots.Add(go);
                    foreach (var src in go.GetComponentsInChildren<AudioSource>(true))
                    {
                        if (src == null) continue;
                        src.playOnAwake = false;
                        src.mute = true;
                        src.volume = 0f;
                    }
                    foreach (var cam in go.GetComponentsInChildren<Camera>(true))
                    {
                        if (cam != null) cam.enabled = false;
                    }
                    foreach (var r in go.GetComponentsInChildren<Renderer>(true))
                    {
                        if (r != null) r.enabled = false;
                    }
                }
            }
        }
        vanillaPreSilenced = true;
    }

    private static bool DetectVanillaGameOverTriggered()
    {
        for (int i = 0; i < VanillaGameOverRoots.Count; i++)
        {
            var go = VanillaGameOverRoots[i];
            if (go != null && go.activeInHierarchy)
                return true;
        }
        if (cachedPlayerDead == null)
            cachedPlayerDead = Fast.Find<playerDead>();
        if (cachedPlayerDead != null)
        {
            if (cachedPlayerDead.gameOverText != null && cachedPlayerDead.gameOverText.activeInHierarchy) return true;
            if (cachedPlayerDead.gameOverTexture != null && cachedPlayerDead.gameOverTexture.gameObject.activeInHierarchy) return true;
            if (cachedPlayerDead.cam1 != null && cachedPlayerDead.cam1.activeInHierarchy) return true;
            if (cachedPlayerDead.cam2 != null && cachedPlayerDead.cam2.activeInHierarchy) return true;
        }
        return false;
    }

    internal static void TriggerFromNativeGameOver(string reason)
    {
        if (phase != Phase.None) return;
        Scene sc = SceneManager.GetActiveScene();
        if (!sc.IsValid() || !sc.isLoaded || sc.name != "Scene") return;

        Log?.Invoke("[BadEnding] Intercepted vanilla Game Over (" + reason + ") -> launching custom Bad Ending!");

        // Stop & hide ALL vanilla Game Over routines, cameras, UI texts, and gameplay entities!
        Time.timeScale = 1f;
        if (cachedPlayerDead == null)
            cachedPlayerDead = Fast.Find<playerDead>();
        if (cachedPlayerDead != null)
        {
            try { cachedPlayerDead.StopAllCoroutines(); } catch { }
            try { cachedPlayerDead.CancelInvoke(); } catch { }
            if (cachedPlayerDead.gameOverText != null) cachedPlayerDead.gameOverText.SetActive(false);
            if (cachedPlayerDead.gameOverTexture != null) cachedPlayerDead.gameOverTexture.gameObject.SetActive(false);
            if (cachedPlayerDead.cam1 != null) cachedPlayerDead.cam1.SetActive(false);
            if (cachedPlayerDead.cam2 != null) cachedPlayerDead.cam2.SetActive(false);
            cachedPlayerDead.enabled = false;
        }
        for (int i = 0; i < VanillaGameOverRoots.Count; i++)
        {
            var go = VanillaGameOverRoots[i];
            if (go != null && go.activeSelf) go.SetActive(false);
        }
        var ed = Fast.Find<endDay>();
        if (ed != null)
        {
            try { ed.StopAllCoroutines(); } catch { }
            try { ed.CancelInvoke(); } catch { }
        }
        var starter = Fast.Find<startNewDay>();
        if (starter != null)
        {
            try { starter.StopAllCoroutines(); } catch { }
            if (starter.Player != null) starter.Player.SetActive(false);
            if (starter.crouchButton != null) starter.crouchButton.SetActive(false);
            if (starter.optionButton != null) starter.optionButton.SetActive(false);
            if (starter.mittPrick != null) starter.mittPrick.SetActive(false);
            if (starter.Granny != null)
            {
                var ai = starter.Granny.GetComponent<EnemyAIGranny>();
                if (ai != null) ai.enabled = false;
            }
        }
        AudioListener.pause = true;
        Cursor.visible = false;
        Cursor.lockState = CursorLockMode.Locked;

        // Pick 50/50 between Bad Ending 1 and Bad Ending 2 (fallback to whichever file exists)
        int pick = UnityEngine.Random.Range(0, 2) == 0 ? 1 : 2;
        string vidPath = ResolveVideoPath(pick);
        if (string.IsNullOrEmpty(vidPath))
        {
            pick = pick == 1 ? 2 : 1;
            vidPath = ResolveVideoPath(pick);
        }
        if (string.IsNullOrEmpty(vidPath))
        {
            Log?.Invoke("[BadEnding] Neither bad-ending-1.mp4 nor bad-ending-2.mp4 was found -> returning to Menu.");
            ReturnToMainMenu();
            return;
        }

        selectedEnding = pick;
        overlayVisible = false;
        actionTriggered = false;
        videoStarted = false;
        phaseTimer = 0f;

        if (selectedEnding == 2)
            EnsureYouDiedTexture();

        try
        {
            CleanupOverlay(false);

            videoRT = new RenderTexture(1920, 1080, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB);
            videoRT.name = "MiSide_BadEndingRT_sRGB";
            videoRT.Create();
            RenderTexture prevActive = RenderTexture.active;
            RenderTexture.active = videoRT;
            GL.Clear(true, true, Color.black);
            RenderTexture.active = prevActive;

            rootGo = new GameObject("MiSide_BadEndingVideoOverlay");
            var canvas = rootGo.AddComponent<Canvas>();
            canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            canvas.sortingOrder = 32750;
            var scaler = rootGo.AddComponent<CanvasScaler>();
            scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            scaler.referenceResolution = new Vector2(1920f, 1080f);
            scaler.matchWidthOrHeight = 0.5f;

            // Black opaque backdrop covering the entire viewport
            var bgGo = new GameObject("Backdrop");
            bgGo.transform.SetParent(rootGo.transform, false);
            var bgRt = bgGo.AddComponent<RectTransform>();
            bgRt.anchorMin = Vector2.zero;
            bgRt.anchorMax = Vector2.one;
            bgRt.offsetMin = Vector2.zero;
            bgRt.offsetMax = Vector2.zero;
            var bgImg = bgGo.AddComponent<Image>();
            bgImg.color = Color.black;
            bgImg.raycastTarget = true;

            // Full-screen 16:9 container for both video surface & exact-aligned You Died overlay + button rects
            var frameGo = new GameObject("VideoFrame");
            frameGo.transform.SetParent(rootGo.transform, false);
            videoFrameRect = frameGo.AddComponent<RectTransform>();
            videoFrameRect.anchorMin = Vector2.zero;
            videoFrameRect.anchorMax = Vector2.one;
            videoFrameRect.offsetMin = Vector2.zero;
            videoFrameRect.offsetMax = Vector2.zero;

            var rawGo = new GameObject("VideoSurface");
            rawGo.transform.SetParent(frameGo.transform, false);
            var rawRt = rawGo.AddComponent<RectTransform>();
            rawRt.anchorMin = Vector2.zero;
            rawRt.anchorMax = Vector2.one;
            rawRt.offsetMin = Vector2.zero;
            rawRt.offsetMax = Vector2.zero;
            videoSurfaceRaw = rawGo.AddComponent<RawImage>();
            videoSurfaceRaw.texture = videoRT;
            videoSurfaceRaw.color = Color.black;
            videoSurfaceRaw.raycastTarget = false;

            if (selectedEnding == 2)
            {
                var ovGo = new GameObject("YouDiedOverlay");
                ovGo.transform.SetParent(frameGo.transform, false);
                var ovRt = ovGo.AddComponent<RectTransform>();
                ovRt.anchorMin = Vector2.zero;
                ovRt.anchorMax = Vector2.one;
                ovRt.offsetMin = Vector2.zero;
                ovRt.offsetMax = Vector2.zero;
                youDiedOverlayRaw = ovGo.AddComponent<RawImage>();
                youDiedOverlayRaw.texture = EnsureYouDiedTexture();
                youDiedOverlayRaw.color = Color.white; // Preserves alpha transparency of MIYDK001 RGBA texture!
                youDiedOverlayRaw.raycastTarget = false;

                respawnHoverImg = CreateHoverHighlight(ovGo.transform, "RespawnHover", RespawnNormRect);
                titleHoverImg = CreateHoverHighlight(ovGo.transform, "TitleScreenHover", TitleNormRect);
                ovGo.SetActive(false);
            }

            videoAudio = rootGo.AddComponent<AudioSource>();
            videoAudio.playOnAwake = false;
            videoAudio.loop = false;
            videoAudio.spatialBlend = 0f;
            videoAudio.volume = 1.0f;
            videoAudio.ignoreListenerPause = true;

            videoPlayer = rootGo.AddComponent<VideoPlayer>();
            videoPlayer.playOnAwake = false;
            videoPlayer.isLooping = false;
            videoPlayer.skipOnDrop = false;
            videoPlayer.source = VideoSource.Url;
            SetVideoUrlNoSpan(videoPlayer, vidPath);
            videoPlayer.renderMode = VideoRenderMode.RenderTexture;
            videoPlayer.targetTexture = videoRT;
            videoPlayer.aspectRatio = VideoAspectRatio.Stretch;
            videoPlayer.audioOutputMode = VideoAudioOutputMode.AudioSource;
            videoPlayer.controlledAudioTrackCount = 1;
            videoPlayer.EnableAudioTrack(0, true);
            videoPlayer.SetTargetAudioSource(0, videoAudio);
            if (videoPlayer.canSetTimeUpdateMode)
                videoPlayer.timeUpdateMode = VideoTimeUpdateMode.UnscaledGameTime;

            phase = Phase.Preparing;
            videoPlayer.Prepare();
            Log?.Invoke("[BadEnding] Preparing Bad Ending #" + selectedEnding + ": " + vidPath);
        }
        catch (Exception ex)
        {
            Log?.Invoke("[BadEnding] Error initializing Bad Ending video (" + ex + ") -> returning to Menu.");
            ReturnToMainMenu();
        }
    }

    private static Image CreateHoverHighlight(Transform parent, string name, Rect normRect)
    {
        var go = new GameObject(name);
        go.transform.SetParent(parent, false);
        var rt = go.AddComponent<RectTransform>();
        rt.anchorMin = new Vector2(normRect.xMin, normRect.yMin);
        rt.anchorMax = new Vector2(normRect.xMax, normRect.yMax);
        rt.offsetMin = Vector2.zero;
        rt.offsetMax = Vector2.zero;
        var img = go.AddComponent<Image>();
        img.color = new Color(1f, 1f, 1f, 0f);
        img.raycastTarget = false;
        return img;
    }

    private static void ShowBadEnding2Overlay()
    {
        if (overlayVisible) return;
        overlayVisible = true;
        if (youDiedOverlayRaw != null && youDiedOverlayRaw.gameObject != null)
            youDiedOverlayRaw.gameObject.SetActive(true);
        Cursor.visible = true;
        Cursor.lockState = CursorLockMode.None;
        Log?.Invoke("[BadEnding] Bad Ending #2 reached frame " + BadEnding2OverlayFrame + " -> displayed You Died overlay & enabled Respawn / Title Screen buttons.");
    }

    private static void TickBadEnding2Buttons()
    {
        if (!overlayVisible || actionTriggered) return;

        // Keep cursor visible and unlocked while waiting for button choice
        if (!Cursor.visible) Cursor.visible = true;
        if (Cursor.lockState != CursorLockMode.None) Cursor.lockState = CursorLockMode.None;

        float sw = Screen.width;
        float sh = Screen.height;
        if (sw < 1f || sh < 1f) return;

        Vector2 mp = Input.mousePosition;
        Vector2 norm = new Vector2(mp.x / sw, mp.y / sh);
        bool overRespawn = RespawnNormRect.Contains(norm);
        bool overTitle = TitleNormRect.Contains(norm);

        if (respawnHoverImg != null)
            respawnHoverImg.color = overRespawn ? new Color(0.65f, 0.78f, 1f, 0.22f) : new Color(1f, 1f, 1f, 0f);
        if (titleHoverImg != null)
            titleHoverImg.color = overTitle ? new Color(0.65f, 0.78f, 1f, 0.22f) : new Color(1f, 1f, 1f, 0f);

        if (Input.GetMouseButtonDown(0))
        {
            if (overRespawn)
            {
                actionTriggered = true;
                Log?.Invoke("[BadEnding] Clicked 'Respawn' -> starting a fresh gameplay run with current difficulty & settings.");
                RespawnNewRun();
            }
            else if (overTitle)
            {
                actionTriggered = true;
                Log?.Invoke("[BadEnding] Clicked 'Title Screen' -> returning to Main Menu.");
                ReturnToMainMenu();
            }
        }
    }

    private static void RespawnNewRun()
    {
        CleanupOverlay(true);
        phase = Phase.None;
        Time.timeScale = 1f;
        AudioListener.pause = false;
        SpeedrunUtilities.PrepareForRestart();
        Cursor.visible = false;
        Cursor.lockState = CursorLockMode.Locked;
        SceneManager.LoadScene("Scene");
    }

    private static void ReturnToMainMenu()
    {
        CleanupOverlay(true);
        phase = Phase.None;
        Time.timeScale = 1f;
        AudioListener.pause = false;
        SpeedrunUtilities.PrepareForRestart();
        Cursor.visible = true;
        Cursor.lockState = CursorLockMode.None;
        SceneManager.LoadScene("Menu");
    }

    private static void CleanupOverlay(bool restoreAudio)
    {
        if (videoPlayer != null)
        {
            try { videoPlayer.Stop(); } catch { }
            videoPlayer = null;
        }
        videoAudio = null;
        videoSurfaceRaw = null;
        youDiedOverlayRaw = null;
        respawnHoverImg = null;
        titleHoverImg = null;
        videoFrameRect = null;
        if (rootGo != null)
        {
            UnityEngine.Object.Destroy(rootGo);
            rootGo = null;
        }
        if (videoRT != null)
        {
            try { videoRT.Release(); } catch { }
            UnityEngine.Object.Destroy(videoRT);
            videoRT = null;
        }
        videoStarted = false;
        overlayVisible = false;
        if (restoreAudio)
            AudioListener.pause = false;
    }

    private static void ResetSceneState()
    {
        CleanupOverlay(true);
        phase = Phase.None;
        selectedEnding = 0;
        phaseTimer = 0f;
        actionTriggered = false;
        vanillaPreSilenced = false;
        cachedPlayerDead = null;
        VanillaGameOverRoots.Clear();
    }

    internal static void Update()
    {
        Scene sc = SceneManager.GetActiveScene();
        if (sc.handle != activeSceneHandle)
        {
            ResetSceneState();
            activeSceneHandle = sc.handle;
        }
        if (!sc.IsValid() || !sc.isLoaded || sc.name != "Scene")
            return;

        if (!vanillaPreSilenced)
            PreSilenceVanillaGameOverObjects(sc.handle);

        if (phase == Phase.None)
        {
            if (DetectVanillaGameOverTriggered())
                TriggerFromNativeGameOver("vanilla GameOver activation");
            return;
        }

        // Continuously keep any stray vanilla GameOver objects suppressed during playback
        for (int i = 0; i < VanillaGameOverRoots.Count; i++)
        {
            var go = VanillaGameOverRoots[i];
            if (go != null && go.activeSelf) go.SetActive(false);
        }
        if (cachedPlayerDead != null)
        {
            if (cachedPlayerDead.gameOverText != null && cachedPlayerDead.gameOverText.activeSelf)
                cachedPlayerDead.gameOverText.SetActive(false);
            if (cachedPlayerDead.gameOverTexture != null && cachedPlayerDead.gameOverTexture.gameObject.activeSelf)
                cachedPlayerDead.gameOverTexture.gameObject.SetActive(false);
        }

        float dt = Mathf.Min(Time.unscaledDeltaTime, 0.1f);
        phaseTimer += dt;

        if (phase == Phase.Preparing)
        {
            if (videoPlayer == null)
            {
                ReturnToMainMenu();
                return;
            }
            if (videoPlayer.isPrepared)
            {
                if (videoSurfaceRaw != null) videoSurfaceRaw.color = Color.white;
                videoPlayer.Play();
                videoStarted = true;
                phase = Phase.Playing;
                phaseTimer = 0f;
                Log?.Invoke("[BadEnding] Playing Bad Ending #" + selectedEnding + " (len=" + videoPlayer.length.ToString("F2") + "s, frames=" + videoPlayer.frameCount + ").");
            }
            else if (phaseTimer >= 5.0f)
            {
                Log?.Invoke("[BadEnding] Video preparation timed out -> returning to Menu.");
                ReturnToMainMenu();
            }
            return;
        }

        if (phase == Phase.Playing)
        {
            if (videoPlayer == null)
            {
                ReturnToMainMenu();
                return;
            }

            if (selectedEnding == 2 && !overlayVisible)
            {
                if (videoPlayer.frame >= BadEnding2OverlayFrame || videoPlayer.time >= BadEnding2OverlaySeconds)
                    ShowBadEnding2Overlay();
            }

            if (selectedEnding == 2 && overlayVisible)
                TickBadEnding2Buttons();

            bool reachedEnd = false;
            if (videoStarted && phaseTimer > 1.2f && !videoPlayer.isPlaying)
                reachedEnd = true;
            if (!reachedEnd && videoStarted && videoPlayer.length > 1.0 && videoPlayer.time >= videoPlayer.length - 0.05)
                reachedEnd = true;
            if (!reachedEnd && videoStarted && videoPlayer.frameCount > 30 && videoPlayer.frame >= (long)videoPlayer.frameCount - 2)
                reachedEnd = true;

            if (reachedEnd)
            {
                if (selectedEnding == 1)
                {
                    Log?.Invoke("[BadEnding] Bad Ending #1 finished -> returning to Main Menu.");
                    ReturnToMainMenu();
                }
                else
                {
                    // Bad Ending #2: freeze cleanly on the last frame forever (DO NOT loop, DO NOT auto-exit!)
                    if (!overlayVisible) ShowBadEnding2Overlay();
                    try { videoPlayer.Pause(); } catch { }
                    if (videoAudio != null && videoAudio.isPlaying) videoAudio.Stop();
                    phase = Phase.FrozenOnLastFrame;
                    Log?.Invoke("[BadEnding] Bad Ending #2 reached final frame -> frozen on last frame waiting for Respawn / Title Screen.");
                }
            }
            return;
        }

        if (phase == Phase.FrozenOnLastFrame)
        {
            // Keep paused strictly on the last frame & keep Respawn / Title Screen buttons active!
            if (videoPlayer != null && videoPlayer.isPlaying)
            {
                try { videoPlayer.Pause(); } catch { }
            }
            TickBadEnding2Buttons();
        }
    }

    internal static void Release()
    {
        ResetSceneState();
        if (youDiedTex != null)
        {
            UnityEngine.Object.Destroy(youDiedTex);
            youDiedTex = null;
        }
        youDiedLoadAttempted = false;
    }
}

// Intercept Practice / La Peace gameOverNoGranny immediately so zero vanilla Game Over runs!
[HarmonyPatch(typeof(playerDead), "gameOverNoGranny")]
internal static class PlayerDeadNoGrannyPatch
{
    [HarmonyPrefix]
    private static bool Prefix(playerDead __instance)
    {
        MiSideBadEnding.TriggerFromNativeGameOver("playerDead.gameOverNoGranny");
        return false;
    }
}
