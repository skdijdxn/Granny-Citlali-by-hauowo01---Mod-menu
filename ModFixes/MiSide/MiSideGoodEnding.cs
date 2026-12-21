using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using BepInEx;
using CitlaliMod;
using HarmonyLib;
using UnityEngine;
using UnityEngine.Bindings;
using UnityEngine.SceneManagement;
using UnityEngine.UI;

// Replaces ALL vanilla Granny Good Endings (Main Front Door -> EndScene, Spider Cellar escape, Car escape) with:
//  1. Custom animated cutscene from good ending.blend aligned to Granny's Main Front Door ("exitdoor" <-> "Door" mesh),
//     driving both the Cutscene Camera (position, rotation, vertical FOV) AND live Citlali (364-bone rig + Face expressions).
//  2. Immediately after the animation ends: 3.0s solid black screen + plays "getout.wav" simultaneously.
//  3. After 3.0s: displays a custom MiSide-designed "You have escaped!" victory screen (using MiSide's Rounded Mplus 1c font)
//     for 4.0s, then smoothly fades out over 1.0s and automatically returns to Main Menu ("Menu").
internal static class MiSideGoodEnding
{
    internal static Action<string> Log;

    private const float BlackHoldDuration = 3.0f;
    private const float VictoryHoldDuration = 4.0f;
    private const float VictoryFadeDuration = 1.0f;

    // Fallback Main Front Door base center & height in Scene (exact measurements from level3 exitdoor BoxCollider)
    private static readonly Vector3 DefaultDoorBaseUnity = new Vector3(-0.528f, 13.270f, 13.954f);
    private const float DefaultDoorHeightUnity = 5.295f;

    private sealed class GoodEndingData
    {
        internal float Fps;
        internal int FrameCount;
        internal float DoorHeightBlender;
        internal float MetaScale;
        internal Vector3 CitlaliOriginUnity;
        internal Vector3[] CamPos;
        internal Quaternion[] CamRot;
        internal float[] CamFov;
        internal string[] SkNames;
        internal float[][] SkWeights; // [skIdx][frame]
        internal AudioClip GetoutClip;
    }

    private enum Phase
    {
        None,
        PlayingAnimation,
        BlackScreenGetOut,
        VictoryHold,
        VictoryFadeOut
    }

    private static bool loadAttempted;
    private static GoodEndingData data;
    private static int activeSceneHandle = int.MinValue;

    private static Phase phase = Phase.None;
    private static float phaseTimer;
    private static float animDuration;
    private static Vector3 doorBaseUnity;
    private static float doorScale = 2.244f;

    // Cutscene actor & camera
    private static GameObject cutsceneCamGo;
    private static Camera cutsceneCam;
    private static GameObject citlaliActorGo;
    private static Transform[] citlaliBones;
    private static ClipData citlaliClip;
    private static SkinnedMeshRenderer citlaliFaceSmr;
    private static Vector3[] citlaliFaceWorkVerts;
    private static readonly Dictionary<string, float> FaceWeightMap = new Dictionary<string, float>(StringComparer.Ordinal);

    // Fullscreen overlay (black screen + MiSide "You have escaped!" victory UI + getout.wav audio)
    private static GameObject uiRootGo;
    private static Image blackBackdropImg;
    private static CanvasGroup victoryGroup;
    private static AudioSource getoutAudio;
    private static bool audioPlayed;
    private static float capturedRunTimeSec;
    private static string capturedDiffLabel;
    private static GameObject blockedDoorTextGo;
    private static float blockedDoorTextTimer;

    internal static bool IsActive => phase != Phase.None;

    internal static bool AreRequiredFrontDoorLocksUnlocked(CheckExitDoor exit, out string missingSummary)
    {
        missingSummary = "";
        if (exit == null) return false;

        var missing = new List<string>(6);
        if (!exit.planka1Bort) missing.Add("Plank(Hammer)");
        if (!exit.hangLockBort) missing.Add("Padlock(Key)");
        if (!exit.DpadlockBort) missing.Add("DigitalPadlock(WestPC)");
        if (!exit.lampa1ok || !exit.lampa2ok)
            missing.Add("AlarmWires(lampa1=" + exit.lampa1ok + ",lampa2=" + exit.lampa2ok + ")");

        if (MiSideEnvironment.IsExtraLocksActivePublic())
        {
            var battLocker = GameObject.Find("HardBatteryDoorLocker");
            if (battLocker != null && battLocker.activeInHierarchy && !exit.batteryLockOk)
                missing.Add("BatteryLock");

            bool chainLockActive =
                (exit.extraLock != null && exit.extraLock.activeInHierarchy) ||
                (exit.extraLockHard != null && exit.extraLockHard.activeInHierarchy) ||
                (exit.extraLockExtreme != null && exit.extraLockExtreme.activeInHierarchy);
            if (chainLockActive && exit.extraLockPlaced && !exit.extraLockOK && !exit.extremeLockOk)
                missing.Add("ExtraLock");
        }

        if (missing.Count > 0)
        {
            missingSummary = string.Join(", ", missing);
            return false;
        }
        return true;
    }

    internal static void ShowBlockedDoorMessage(CheckExitDoor exit)
    {
        GameObject msgGo = exit != null ? exit.CantopenDoorYetText : null;
        var pickUp = Fast.Find<PickUp>();
        if (msgGo == null && pickUp != null) msgGo = pickUp.CantopenDoorYetText;
        if (msgGo != null)
        {
            msgGo.SetActive(true);
            blockedDoorTextGo = msgGo;
            blockedDoorTextTimer = 2.5f;
        }
        if (pickUp != null && pickUp.doorLocked != null)
        {
            var doorGo = GameObject.Find("exitdoor");
            Vector3 pos = doorGo != null ? doorGo.transform.position : DefaultDoorBaseUnity;
            AudioSource.PlayClipAtPoint(pickUp.doorLocked, pos, Mathf.Clamp01(0.90f * MiSideMusic.SfxVolume));
        }
    }

    private static string ReadStr(BinaryReader r)
    {
        int n = r.ReadInt32();
        return Encoding.UTF8.GetString(r.ReadBytes(n));
    }

    private static unsafe AudioClip CreateAudioClipNoSpan(string clipName, float[] pcm, int channels, int sampleRate)
    {
        if (pcm == null || pcm.Length == 0 || channels <= 0 || sampleRate <= 0) return null;
        int lengthSamples = pcm.Length / channels;
        var clip = AudioClip.Construct_Internal();
        clip.hideFlags = HideFlags.HideAndDontSave;
        fixed (char* nptr = clipName)
        {
            var nameSpan = new ManagedSpanWrapper(nptr, clipName.Length);
            AudioClip.CreateUserSound_Injected(clip.m_CachedPtr, ref nameSpan, lengthSamples, channels, sampleRate, false);
        }
        fixed (float* pptr = pcm)
        {
            var dataSpan = new ManagedSpanWrapper(pptr, pcm.Length);
            AudioClip.SetData_Injected(clip.m_CachedPtr, ref dataSpan, 0);
        }
        return clip;
    }

    private static bool EnsureLoaded()
    {
        if (loadAttempted) return data != null;
        loadAttempted = true;
        string path = Path.Combine(Paths.PluginPath, "CitlaliMod", "miside-good-ending.bin");
        if (!File.Exists(path))
        {
            Log?.Invoke("[GoodEnding] Missing payload: " + path);
            return false;
        }
        try
        {
            var d = new GoodEndingData();
            using (var r = CitlaliAnimExtras.OpenPayloadReader(path))
            {
                string magic = Encoding.ASCII.GetString(r.ReadBytes(8));
                if (magic != "MIGE0001")
                    throw new InvalidDataException("Bad MIGE0001 magic: " + magic);
                d.Fps = r.ReadSingle();
                d.FrameCount = r.ReadInt32();
                d.DoorHeightBlender = r.ReadSingle();
                d.MetaScale = r.ReadSingle();
                d.CitlaliOriginUnity = new Vector3(r.ReadSingle(), r.ReadSingle(), r.ReadSingle());

                int nf = d.FrameCount;
                d.CamPos = new Vector3[nf];
                d.CamRot = new Quaternion[nf];
                d.CamFov = new float[nf];
                for (int i = 0; i < nf; i++)
                {
                    d.CamPos[i] = new Vector3(r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
                    d.CamRot[i] = new Quaternion(r.ReadSingle(), r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
                    d.CamFov[i] = r.ReadSingle();
                }

                int skCount = r.ReadInt32();
                d.SkNames = new string[skCount];
                d.SkWeights = new float[skCount][];
                for (int k = 0; k < skCount; k++)
                {
                    d.SkNames[k] = ReadStr(r);
                    var arr = new float[nf];
                    for (int i = 0; i < nf; i++) arr[i] = r.ReadSingle();
                    d.SkWeights[k] = arr;
                }

                int sr = r.ReadInt32();
                int ch = r.ReadInt32();
                int totalSamples = r.ReadInt32();
                if (sr > 0 && ch > 0 && totalSamples > 0)
                {
                    var samples = new float[totalSamples];
                    for (int i = 0; i < totalSamples; i++) samples[i] = r.ReadSingle();
                    d.GetoutClip = CreateAudioClipNoSpan("MiSide_GoodEnding_GetOut", samples, ch, sr);
                }
            }
            data = d;
            Log?.Invoke("[GoodEnding] Loaded MIGE0001: " + d.FrameCount + "f @ " + d.Fps.ToString("F0") + "fps, faceSK=" +
                d.SkNames.Length + ", getoutClip=" + (d.GetoutClip != null ? d.GetoutClip.length.ToString("F2") + "s" : "null"));
            return true;
        }
        catch (Exception ex)
        {
            Log?.Invoke("[GoodEnding] Load failed: " + ex);
            data = null;
            return false;
        }
    }

    private static string GetDifficultyDisplayName()
    {
        switch (PlayerPrefs.GetInt("DiffData", 0))
        {
            case 1: return "Easy Mode";
            case 2: return "Hard Mode";
            case 3: return "Yandere Mode";
            case 4: return "La Peace Mode";
            default: return "Normal Mode";
        }
    }

    private static void ResolveDoorAlignment()
    {
        doorBaseUnity = DefaultDoorBaseUnity;
        float hUnity = DefaultDoorHeightUnity;

        var doorGo = GameObject.Find("exitdoor");
        if (doorGo != null)
        {
            var bc = doorGo.GetComponent<BoxCollider>();
            if (bc != null)
            {
                Bounds b = bc.bounds;
                if (b.size.y > 2.5f && b.size.y < 10.0f)
                {
                    doorBaseUnity = new Vector3(b.center.x, 13.270f, b.center.z);
                    hUnity = b.size.y;
                }
            }
            // Swing the Main Front Door open slightly/cleanly if needed or leave it visibly framed in front of the foyer!
            // Keep door visible in place so the animation plays right in front of the Main Front Door as designed.
        }

        float hBlender = (data != null && data.DoorHeightBlender > 0.5f) ? data.DoorHeightBlender : 2.360f;
        doorScale = Mathf.Clamp(hUnity / hBlender, 1.8f, 2.8f);
    }

    internal static void BeginFrontDoorEnding(CheckExitDoor exitDoor)
    {
        if (phase != Phase.None) return;
        Scene sc = SceneManager.GetActiveScene();
        if (!sc.IsValid() || !sc.isLoaded || sc.name != "Scene") return;

        Log?.Invoke("[GoodEnding] Intercepted vanilla Good Ending -> starting custom Good Ending cutscene!");
        Time.timeScale = 1f;
        capturedRunTimeSec = SpeedrunUtilities.CurrentGameTimer;
        capturedDiffLabel = GetDifficultyDisplayName();

        // Stop any vanilla escape coroutines & hide gameplay Player / HUD / wandering Granny
        if (exitDoor != null)
        {
            try { exitDoor.StopAllCoroutines(); } catch { }
            try { exitDoor.CancelInvoke(); } catch { }
            if (exitDoor.blackScreenTexture != null) exitDoor.blackScreenTexture.gameObject.SetActive(false);
            if (exitDoor.CantopenDoorYetText != null) exitDoor.CantopenDoorYetText.SetActive(false);
            if (exitDoor.crouchButton != null) exitDoor.crouchButton.SetActive(false);
            if (exitDoor.trapButton != null) exitDoor.trapButton.SetActive(false);
            if (exitDoor.trapBar != null) exitDoor.trapBar.SetActive(false);
            if (exitDoor.dooropener != null) exitDoor.dooropener.SetActive(false);
            if (exitDoor.seeHolder != null) exitDoor.seeHolder.SetActive(false);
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
                starter.Granny.SetActive(false);
            }
        }

        // Disable all existing scene cameras so our cutscene camera is the sole active camera
        foreach (var cam in Camera.allCameras)
        {
            if (cam != null && cam.gameObject != null)
                cam.enabled = false;
        }
        CitlaliAnimExtras.SetGameplayCitlaliVisibleForCutscene(false);
        Cursor.visible = false;
        Cursor.lockState = CursorLockMode.Locked;

        if (!EnsureLoaded() || data == null || data.FrameCount < 2)
        {
            Log?.Invoke("[GoodEnding] Good ending data unavailable -> jumping straight to Black Screen + Victory.");
            BuildOverlayUI();
            EnterBlackScreenPhase();
            return;
        }

        ResolveDoorAlignment();

        // Spawn dedicated cutscene Camera inheriting full MiSide outlines & Bloom
        cutsceneCamGo = new GameObject("MiSide_GoodEnding_Camera") { tag = "MainCamera" };
        cutsceneCam = cutsceneCamGo.AddComponent<Camera>();
        cutsceneCam.nearClipPlane = 0.08f;
        cutsceneCam.farClipPlane = 220f;
        cutsceneCam.depth = 60f;
        cutsceneCam.clearFlags = CameraClearFlags.Skybox;
        cutsceneCamGo.AddComponent<AudioListener>();

        // Spawn live Genshin Citlali Good Ending actor aligned cleanly to Main Front Door
        Vector3 actorPos = doorBaseUnity + data.CitlaliOriginUnity * doorScale;
        float actorScale = doorScale / Mathf.Max(0.1f, data.MetaScale);
        citlaliActorGo = CitlaliAnimExtras.SpawnGoodEndingCitlali(
            actorPos, Quaternion.identity, actorScale, "citlali_good_ending.anim.bin",
            out citlaliBones, out citlaliClip, out citlaliFaceSmr);

        // Apply frame 0 immediately & convert Citlali materials to MiSide RealToon v5 before frame 0 renders!
        ApplyAnimationAtTime(0f);
        if (MiSideVisuals.Instance != null)
        {
            MiSideVisuals.Instance.ApplyMaterials();
            MiSideVisuals.Instance.EnsureSceneReadyBeforeRender(cutsceneCam);
        }

        BuildOverlayUI();
        if (blackBackdropImg != null) blackBackdropImg.gameObject.SetActive(false);
        if (victoryGroup != null) victoryGroup.gameObject.SetActive(false);

        animDuration = (data.FrameCount - 1) / Mathf.Max(1f, data.Fps);
        phase = Phase.PlayingAnimation;
        phaseTimer = 0f;
        audioPlayed = false;
        Log?.Invoke("[GoodEnding] Playing Good Ending cutscene (" + animDuration.ToString("F2") + "s, doorBase=" +
            doorBaseUnity.ToString("F2") + ", doorScale=" + doorScale.ToString("F3") + ", actor=" + (citlaliActorGo != null) + ").");
    }

    private static void ApplyAnimationAtTime(float timeSec)
    {
        if (data == null || data.FrameCount < 2) return;
        float fPos = Mathf.Clamp(timeSec * data.Fps, 0f, data.FrameCount - 1);
        int f0 = (int)fPos;
        int f1 = Mathf.Min(f0 + 1, data.FrameCount - 1);
        float frac = fPos - f0;

        if (cutsceneCam != null)
        {
            Vector3 relPos = Vector3.LerpUnclamped(data.CamPos[f0], data.CamPos[f1], frac);
            Quaternion rot = Quaternion.SlerpUnclamped(data.CamRot[f0], data.CamRot[f1], frac);
            float baseFov = Mathf.Clamp(Mathf.Lerp(data.CamFov[f0], data.CamFov[f1], frac), 20f, 110f);
            // 125% optical zoom during the Good Ending animation (cutsceneCam is destroyed when animation ends,
            // restoring normal FOV/camera state cleanly).
            float zoomedFov = 2f * Mathf.Atan(Mathf.Tan(baseFov * 0.5f * Mathf.Deg2Rad) / 1.25f) * Mathf.Rad2Deg;

            cutsceneCam.transform.position = doorBaseUnity + relPos * doorScale;
            cutsceneCam.transform.rotation = rot;
            cutsceneCam.fieldOfView = Mathf.Clamp(zoomedFov, 10f, 110f);
        }

        if (citlaliClip != null && citlaliBones != null)
            CitlaliAnimExtras.ApplyGoodEndingCitlaliPose(citlaliClip, citlaliBones, timeSec);

        if (citlaliFaceSmr != null && data.SkNames != null && data.SkNames.Length > 0)
        {
            FaceWeightMap.Clear();
            for (int k = 0; k < data.SkNames.Length; k++)
            {
                float w = Mathf.Lerp(data.SkWeights[k][f0], data.SkWeights[k][f1], frac);
                if (w > 0.002f) FaceWeightMap[data.SkNames[k]] = w;
            }
            CitlaliLaPeace.ApplyCustomFaceShapeKeyWeights(citlaliFaceSmr, FaceWeightMap, ref citlaliFaceWorkVerts);
        }
    }

    private static Image AddSolidRect(Transform parent, string name, Vector2 anchorMin, Vector2 anchorMax, Vector2 offsetMin, Vector2 offsetMax, Color col)
    {
        var go = new GameObject(name);
        go.transform.SetParent(parent, false);
        var rt = go.AddComponent<RectTransform>();
        rt.anchorMin = anchorMin;
        rt.anchorMax = anchorMax;
        rt.offsetMin = offsetMin;
        rt.offsetMax = offsetMax;
        var img = go.AddComponent<Image>();
        img.color = col;
        img.raycastTarget = false;
        return img;
    }

    private static Text AddMiSideText(Transform parent, string name, string content, int fontSize, Color color,
        Vector2 anchorMin, Vector2 anchorMax, Vector2 offsetMin, Vector2 offsetMax, FontStyle style = FontStyle.Normal)
    {
        var go = new GameObject(name);
        go.transform.SetParent(parent, false);
        var rt = go.AddComponent<RectTransform>();
        rt.anchorMin = anchorMin;
        rt.anchorMax = anchorMax;
        rt.offsetMin = offsetMin;
        rt.offsetMax = offsetMax;
        var txt = go.AddComponent<Text>();
        txt.text = content;
        txt.fontSize = fontSize;
        txt.fontStyle = style;
        txt.alignment = TextAnchor.MiddleCenter;
        txt.horizontalOverflow = HorizontalWrapMode.Overflow;
        txt.verticalOverflow = VerticalWrapMode.Overflow;
        txt.color = color;
        txt.raycastTarget = false;
        MiSideFonts.EnsureLoaded();
        if (MiSideFonts.UiFont != null)
            txt.font = MiSideFonts.UiFont;
        return txt;
    }

    // Builds the solid black backdrop + custom MiSide-aesthetic "You have escaped!" Victory Screen (using MiSide's font!)
    private static void BuildOverlayUI()
    {
        CleanupOverlayUI();

        uiRootGo = new GameObject("MiSide_GoodEnding_Overlay");
        var canvas = uiRootGo.AddComponent<Canvas>();
        canvas.renderMode = RenderMode.ScreenSpaceOverlay;
        canvas.sortingOrder = 32750;
        var scaler = uiRootGo.AddComponent<CanvasScaler>();
        scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
        scaler.referenceResolution = new Vector2(1920f, 1080f);
        scaler.matchWidthOrHeight = 0.5f;

        // 1. Solid black backdrop (active during 3s getout.wav black screen AND underneath the fading victory screen)
        blackBackdropImg = AddSolidRect(uiRootGo.transform, "BlackBackdrop", Vector2.zero, Vector2.one, Vector2.zero, Vector2.zero, Color.black);
        blackBackdropImg.raycastTarget = true;

        // 2. AudioSource for getout.wav (exempt from MiSideMusic & AudioListener.pause!)
        getoutAudio = uiRootGo.AddComponent<AudioSource>();
        getoutAudio.playOnAwake = false;
        getoutAudio.loop = false;
        getoutAudio.spatialBlend = 0f;
        getoutAudio.volume = 1.0f;
        getoutAudio.ignoreListenerPause = true;

        // 3. MiSide-styled Victory Screen container (fades smoothly 1 -> 0 over 1.0s!)
        var vicGo = new GameObject("MiSide_VictoryScreen");
        vicGo.transform.SetParent(uiRootGo.transform, false);
        var vicRt = vicGo.AddComponent<RectTransform>();
        vicRt.anchorMin = Vector2.zero;
        vicRt.anchorMax = Vector2.one;
        vicRt.offsetMin = Vector2.zero;
        vicRt.offsetMax = Vector2.zero;
        victoryGroup = vicGo.AddComponent<CanvasGroup>();
        victoryGroup.alpha = 1f;

        // Soft deep plum-indigo MiSide backdrop + subtle centered luminous band
        AddSolidRect(vicGo.transform, "BgDeep", Vector2.zero, Vector2.one, Vector2.zero, Vector2.zero, new Color(0.075f, 0.055f, 0.125f, 1f));
        AddSolidRect(vicGo.transform, "BgInnerBand", new Vector2(0f, 0.24f), new Vector2(1f, 0.76f), Vector2.zero, Vector2.zero, new Color(0.135f, 0.092f, 0.215f, 0.72f));
        AddSolidRect(vicGo.transform, "BgGlowStripe", new Vector2(0.08f, 0.31f), new Vector2(0.92f, 0.69f), Vector2.zero, Vector2.zero, new Color(0.98f, 0.62f, 0.80f, 0.07f));

        // Sleek MiSide pastel sakura-pink / lavender border frame lines
        Color accentPink = new Color(0.98f, 0.62f, 0.80f, 0.92f);
        Color accentLav  = new Color(0.76f, 0.66f, 1.00f, 0.70f);
        AddSolidRect(vicGo.transform, "TopFrameLine", new Vector2(0.12f, 0.74f), new Vector2(0.88f, 0.74f), new Vector2(0f, -2f), new Vector2(0f, 2f), accentPink);
        AddSolidRect(vicGo.transform, "BotFrameLine", new Vector2(0.12f, 0.26f), new Vector2(0.88f, 0.26f), new Vector2(0f, -2f), new Vector2(0f, 2f), accentPink);
        AddSolidRect(vicGo.transform, "TopSubLine",   new Vector2(0.22f, 0.725f), new Vector2(0.78f, 0.725f), new Vector2(0f, -1f), new Vector2(0f, 1f), accentLav);
        AddSolidRect(vicGo.transform, "BotSubLine",   new Vector2(0.22f, 0.275f), new Vector2(0.78f, 0.275f), new Vector2(0f, -1f), new Vector2(0f, 1f), accentLav);

        // Minimalist corner L-brackets
        AddSolidRect(vicGo.transform, "CornerTL_H", new Vector2(0.07f, 0.86f), new Vector2(0.115f, 0.86f), new Vector2(0f, -2f), new Vector2(0f, 2f), accentPink);
        AddSolidRect(vicGo.transform, "CornerTL_V", new Vector2(0.07f, 0.79f), new Vector2(0.07f, 0.86f), new Vector2(-2f, 0f), new Vector2(2f, 0f), accentPink);
        AddSolidRect(vicGo.transform, "CornerTR_H", new Vector2(0.885f, 0.86f), new Vector2(0.93f, 0.86f), new Vector2(0f, -2f), new Vector2(0f, 2f), accentPink);
        AddSolidRect(vicGo.transform, "CornerTR_V", new Vector2(0.93f, 0.79f), new Vector2(0.93f, 0.86f), new Vector2(-2f, 0f), new Vector2(2f, 0f), accentPink);
        AddSolidRect(vicGo.transform, "CornerBL_H", new Vector2(0.07f, 0.14f), new Vector2(0.115f, 0.14f), new Vector2(0f, -2f), new Vector2(0f, 2f), accentPink);
        AddSolidRect(vicGo.transform, "CornerBL_V", new Vector2(0.07f, 0.14f), new Vector2(0.07f, 0.21f), new Vector2(-2f, 0f), new Vector2(2f, 0f), accentPink);
        AddSolidRect(vicGo.transform, "CornerBR_H", new Vector2(0.885f, 0.14f), new Vector2(0.93f, 0.14f), new Vector2(0f, -2f), new Vector2(0f, 2f), accentPink);
        AddSolidRect(vicGo.transform, "CornerBR_V", new Vector2(0.93f, 0.14f), new Vector2(0.93f, 0.21f), new Vector2(-2f, 0f), new Vector2(2f, 0f), accentPink);

        // Small MiSide tag header above title
        AddMiSideText(vicGo.transform, "TagHeader", "★   C O N G R A T U L A T I O N S   ★", 26, new Color(0.98f, 0.76f, 0.90f, 0.92f),
            new Vector2(0.1f, 0.62f), new Vector2(0.9f, 0.69f), Vector2.zero, Vector2.zero, FontStyle.Bold);

        // Main Title: "You have escaped!" with crisp layered shadow + warm glow (MiSide font!)
        var shTxt = AddMiSideText(vicGo.transform, "TitleShadow", "You have escaped!", 108, new Color(0.28f, 0.10f, 0.36f, 0.85f),
            new Vector2(0.05f, 0.45f), new Vector2(0.95f, 0.63f), new Vector2(5f, -6f), new Vector2(5f, -6f), FontStyle.Bold);
        var mainTxt = AddMiSideText(vicGo.transform, "TitleMain", "You have escaped!", 108, Color.white,
            new Vector2(0.05f, 0.45f), new Vector2(0.95f, 0.63f), Vector2.zero, Vector2.zero, FontStyle.Bold);
        var outline = mainTxt.gameObject.AddComponent<Outline>();
        outline.effectColor = new Color(0.96f, 0.56f, 0.80f, 0.55f);
        outline.effectDistance = new Vector2(3f, -3f);

        // Center divider bar
        AddSolidRect(vicGo.transform, "CenterDivider", new Vector2(0.36f, 0.435f), new Vector2(0.64f, 0.435f), new Vector2(0f, -2f), new Vector2(0f, 2f), accentPink);

        // Run stats subtitle (Difficulty + Clear Time)
        TimeSpan ts = TimeSpan.FromSeconds(Mathf.Max(0f, capturedRunTimeSec));
        string timeStr = string.Format("{0:D2}:{1:D2}.{2:D3}", ts.Minutes, ts.Seconds, ts.Milliseconds);
        AddMiSideText(vicGo.transform, "SubInfo", capturedDiffLabel + "   •   Clear Time: " + timeStr, 34, new Color(0.92f, 0.88f, 1.00f, 0.94f),
            new Vector2(0.1f, 0.32f), new Vector2(0.9f, 0.41f), Vector2.zero, Vector2.zero, FontStyle.Normal);

        vicGo.SetActive(false);
    }

    private static void EnterBlackScreenPhase()
    {
        // Destroy cutscene actor & camera cleanly behind the black screen
        if (citlaliActorGo != null)
        {
            UnityEngine.Object.Destroy(citlaliActorGo);
            citlaliActorGo = null;
            citlaliBones = null;
            citlaliClip = null;
            citlaliFaceSmr = null;
        }
        if (cutsceneCamGo != null)
        {
            UnityEngine.Object.Destroy(cutsceneCamGo);
            cutsceneCamGo = null;
            cutsceneCam = null;
        }

        // Mute all background game audio & play getout.wav cleanly!
        AudioListener.pause = true;
        if (blackBackdropImg != null) blackBackdropImg.gameObject.SetActive(true);
        if (victoryGroup != null) victoryGroup.gameObject.SetActive(false);

        if (!audioPlayed && getoutAudio != null && data != null && data.GetoutClip != null)
        {
            audioPlayed = true;
            getoutAudio.clip = data.GetoutClip;
            getoutAudio.volume = 1.0f;
            getoutAudio.Play();
            Log?.Invoke("[GoodEnding] Black screen (3.0s) started -> playing getout.wav (" + data.GetoutClip.length.ToString("F2") + "s).");
        }
        else
        {
            Log?.Invoke("[GoodEnding] Black screen (3.0s) started.");
        }

        phase = Phase.BlackScreenGetOut;
        phaseTimer = 0f;
    }

    private static void FinishAndReturnToMenu()
    {
        CleanupAll(true);
        phase = Phase.None;
        Time.timeScale = 1f;
        AudioListener.pause = false;
        SpeedrunUtilities.PrepareForRestart();
        Cursor.visible = true;
        Cursor.lockState = CursorLockMode.None;
        Log?.Invoke("[GoodEnding] Victory screen fade completed -> returning to Main Menu.");
        SceneManager.LoadScene("Menu");
    }

    private static void CleanupOverlayUI()
    {
        if (getoutAudio != null && getoutAudio.isPlaying) getoutAudio.Stop();
        getoutAudio = null;
        blackBackdropImg = null;
        victoryGroup = null;
        if (uiRootGo != null)
        {
            UnityEngine.Object.Destroy(uiRootGo);
            uiRootGo = null;
        }
    }

    private static void CleanupAll(bool restoreAudio)
    {
        CleanupOverlayUI();
        if (citlaliActorGo != null)
        {
            UnityEngine.Object.Destroy(citlaliActorGo);
            citlaliActorGo = null;
        }
        if (cutsceneCamGo != null)
        {
            UnityEngine.Object.Destroy(cutsceneCamGo);
            cutsceneCamGo = null;
            cutsceneCam = null;
        }
        citlaliBones = null;
        citlaliClip = null;
        citlaliFaceSmr = null;
        audioPlayed = false;
        if (restoreAudio)
            AudioListener.pause = false;
    }

    internal static void Update()
    {
        Scene sc = SceneManager.GetActiveScene();
        if (sc.handle != activeSceneHandle)
        {
            if (phase != Phase.None)
            {
                CleanupAll(true);
                phase = Phase.None;
            }
            blockedDoorTextGo = null;
            blockedDoorTextTimer = 0f;
            activeSceneHandle = sc.handle;
        }

        if (blockedDoorTextTimer > 0f)
        {
            blockedDoorTextTimer -= Mathf.Min(Time.unscaledDeltaTime, 0.05f);
            if (blockedDoorTextTimer <= 0f)
            {
                blockedDoorTextTimer = 0f;
                if (blockedDoorTextGo != null) blockedDoorTextGo.SetActive(false);
                blockedDoorTextGo = null;
            }
        }

        // Safety net: if vanilla EndScene ever loaded directly, immediately suppress it and return to Menu!
        if (sc.IsValid() && sc.isLoaded && string.Equals(sc.name, "EndScene", StringComparison.OrdinalIgnoreCase))
        {
            Time.timeScale = 1f;
            AudioListener.pause = false;
            Cursor.visible = true;
            Cursor.lockState = CursorLockMode.None;
            SceneManager.LoadScene("Menu");
            return;
        }

        if (phase == Phase.None) return;

        float dt = Mathf.Min(Time.unscaledDeltaTime, 0.05f);
        phaseTimer += dt;

        if (phase == Phase.PlayingAnimation)
        {
            ApplyAnimationAtTime(phaseTimer);
            if (phaseTimer >= animDuration)
                EnterBlackScreenPhase();
            return;
        }

        if (phase == Phase.BlackScreenGetOut)
        {
            if (phaseTimer >= BlackHoldDuration)
            {
                if (victoryGroup != null)
                {
                    victoryGroup.alpha = 1.0f;
                    victoryGroup.gameObject.SetActive(true);
                }
                phase = Phase.VictoryHold;
                phaseTimer = 0f;
                Log?.Invoke("[GoodEnding] Showing MiSide 'You have escaped!' Victory Screen (4.0s hold + 1.0s fade).");
            }
            return;
        }

        if (phase == Phase.VictoryHold)
        {
            if (victoryGroup != null) victoryGroup.alpha = 1.0f;
            if (phaseTimer >= VictoryHoldDuration)
            {
                phase = Phase.VictoryFadeOut;
                phaseTimer = 0f;
            }
            return;
        }

        if (phase == Phase.VictoryFadeOut)
        {
            float t = Mathf.Clamp01(phaseTimer / VictoryFadeDuration);
            // Smooth Ease-In-Out fade from 1.0 -> 0.0 over 1.0s
            float smooth = t * t * (3f - 2f * t);
            if (victoryGroup != null) victoryGroup.alpha = 1.0f - smooth;
            if (phaseTimer >= VictoryFadeDuration)
                FinishAndReturnToMenu();
        }
    }

    internal static void Release()
    {
        CleanupAll(true);
        phase = Phase.None;
        if (data != null && data.GetoutClip != null)
            UnityEngine.Object.Destroy(data.GetoutClip);
        data = null;
        loadAttempted = false;
    }
}

// Intercept Main Front Door escape ONLY after ALL Front Door locks are genuinely unlocked!
// Vanilla PickUp invokes CheckExitDoor.openExitdoor() whenever Master Key is used on exitdoor,
// so we must NEVER hijack state==0 while any Front Door lock is still closed!
[HarmonyPatch(typeof(CheckExitDoor._openExitdoor_d__47), "MoveNext")]
internal static class CheckExitDoorGoodEndingPatch
{
    [HarmonyPrefix]
    private static bool Prefix(CheckExitDoor._openExitdoor_d__47 __instance, ref bool __result, out bool __state)
    {
        __state = false;
        if (__instance == null) return true;
        if (MiSideGoodEnding.IsActive)
        {
            __result = false;
            return false;
        }

        var exit = __instance.__4__this;
        if (__instance.__1__state == 0 && exit != null)
        {
            if (!MiSideGoodEnding.AreRequiredFrontDoorLocksUnlocked(exit, out string missing))
            {
                MiSideGoodEnding.Log?.Invoke("[GoodEnding] Blocked front-door escape (Master Key alone cannot bypass locks) — missing: " + missing);
                MiSideGoodEnding.ShowBlockedDoorMessage(exit);
                __result = false;
                return false;
            }
            // All core Front Door locks are unlocked! Let vanilla state==0 verify any remaining
            // difficulty-specific condition first, then intercept in Postfix if vanilla accepts.
            __state = true;
        }
        return true;
    }

    [HarmonyPostfix]
    private static void Postfix(CheckExitDoor._openExitdoor_d__47 __instance, ref bool __result, bool __state)
    {
        if (__instance == null || !__state || MiSideGoodEnding.IsActive) return;
        var exit = __instance.__4__this;
        if (exit == null) return;

        bool cantOpenShown = exit.CantopenDoorYetText != null && exit.CantopenDoorYetText.activeSelf;
        if (cantOpenShown)
        {
            MiSideGoodEnding.Log?.Invoke("[GoodEnding] Vanilla CheckExitDoor kept door locked (CantopenDoorYetText active).");
            return;
        }

        MiSideGoodEnding.BeginFrontDoorEnding(exit);
        __result = false;
    }
}

// Safety net: suppress Spider Cellar vanilla escape cutscene as well
[HarmonyPatch(typeof(escapeSpiderCellarTrigger._escapeCam_d__22), "MoveNext")]
internal static class SpiderCellarGoodEndingPatch
{
    [HarmonyPrefix]
    private static bool Prefix(ref bool __result)
    {
        MiSideGoodEnding.BeginFrontDoorEnding(null);
        __result = false;
        return false;
    }
}

// Safety net: suppress any vanilla EndScene start if ever loaded directly
[HarmonyPatch(typeof(startEndScene), "Start")]
internal static class SuppressVanillaEndScenePatch
{
    [HarmonyPrefix]
    private static bool Prefix()
    {
        return false;
    }
}
