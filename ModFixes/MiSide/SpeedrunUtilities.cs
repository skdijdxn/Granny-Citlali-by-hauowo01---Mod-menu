using System;
using HarmonyLib;
using UnityEngine;
using UnityEngine.AI;
using UnityEngine.SceneManagement;
using UnityStandardAssets.Characters.FirstPerson;

// Ports the speedrun HUD & utilities from "Granny The fastest Granny ever existed"
// (ModSystem__0 + startNewDay bed skip) plus Minecraft-style Hold-Z smooth zoom
// (scroll wheel up to 300%, 0.4s cubic ease-in-out on both zoom-in and zoom-out).
internal static class SpeedrunUtilities
{
    private const float ZoomDuration = 0.4f;
    private const float MinZoomFactor = 1.25f;
    private const float MaxZoomFactor = 3.0f;
    private const float DefaultZoomFactor = 2.0f;
    private const float ScrollStep = 0.25f;

    private static bool initialized;
    private static bool hudUnlocked; // becomes true once the player enters gameplay ("Scene")
    private static int sceneHandle = int.MinValue;
    private static bool inGameplay;

    private static bool showTimer = true;
    private static bool showHelp = true;
    private static bool showSettings;

    private static bool autoOpenTimer = true;
    private static bool autoOpenHelp = true;
    private static bool autoRestart;

    private static float gameTimer;
    private static bool timerStopped = true;
    private static bool pendingBedSkip;
    private static bool autoRestartTriggered;
    private static float nextDeathCheck;
    private static float nextLightBoxCheck;
    private static startNewDay cachedStarter;
    private static endDay cachedEndDay;
    internal static bool BlockStartCoroutine;
    internal static bool BlockNewDayCoroutine;

    internal static void ClearPendingBedSkip()
    {
        pendingBedSkip = false;
        BlockStartCoroutine = false;
        BlockNewDayCoroutine = false;
    }

    // Hold-Z Zoom state
    private static float zoomProgress;
    private static float targetZoomFactor = DefaultZoomFactor;
    private static float currentZoomFactor = DefaultZoomFactor;
    private static float baseFov = 65f;
    private static bool zoomApplied;
    private static Camera zoomCamera;
    internal static float DefaultFov { get { return baseFov; } }

    // Cached IMGUI styles
    private static GUIStyle timerStyle;
    private static GUIStyle helpStyle;
    private static GUIStyle headerStyle;
    private static GUIStyle sectionStyle;
    private static GUIStyle toggleStyle;
    private static GUIStyle boxStyle;
    private static Texture2D darkBg;

    internal static Action<string> Log;

    private static void LoadPrefs()
    {
        if (initialized) return;
        initialized = true;
        autoOpenTimer = PlayerPrefs.GetInt("ModAutoTimer", 1) == 1;
        autoOpenHelp = PlayerPrefs.GetInt("ModAutoHelp", 1) == 1;
        autoRestart = PlayerPrefs.GetInt("ModAutoRestart", 0) == 1;
        showTimer = autoOpenTimer;
        showHelp = autoOpenHelp;
    }

    private static void OnSceneChanged(Scene scene)
    {
        LoadPrefs();
        RestoreZoomImmediate();
        showSettings = false;
        pendingBedSkip = false;
        autoRestartTriggered = false;
        nextDeathCheck = 0f;
        nextLightBoxCheck = 0f;
        cachedStarter = null;
        cachedEndDay = null;
        BlockStartCoroutine = false;
        BlockNewDayCoroutine = false;

        inGameplay = scene.IsValid() && scene.name == "Scene";
        if (inGameplay)
        {
            hudUnlocked = true;
            gameTimer = 0f;
            timerStopped = false;
            showTimer = autoOpenTimer;
            showHelp = autoOpenHelp;
        }
        else if (hudUnlocked)
        {
            // Leaving gameplay stops the timer (turns RED) so final run time stays visible.
            timerStopped = true;
        }
    }

    internal static float CurrentGameTimer => gameTimer;

    internal static void PrepareForRestart()
    {
        RestoreZoomImmediate();
        BlockStartCoroutine = false;
        BlockNewDayCoroutine = false;
        pendingBedSkip = false;
        autoRestartTriggered = false;
        showSettings = false;
        cachedStarter = null;
        cachedEndDay = null;
    }

    internal static void Update()
    {
        Scene scene = SceneManager.GetActiveScene();
        if (scene.handle != sceneHandle)
        {
            sceneHandle = scene.handle;
            OnSceneChanged(scene);
        }
        if (MiSideBadEnding.IsActive || MiSideGoodEnding.IsActive)
        {
            timerStopped = true;
            showSettings = false;
            return;
        }
        if (!hudUnlocked) return;

        if (!timerStopped)
            gameTimer += Time.deltaTime;

        // L: Timer (Press when RED to reset; otherwise toggle visibility)
        if (Input.GetKeyDown(KeyCode.L))
        {
            if (timerStopped)
            {
                timerStopped = false;
                gameTimer = 0f;
                showTimer = true;
            }
            else
            {
                showTimer = !showTimer;
            }
        }

        // H: Hide/Open Keys note (only active in gameplay; always hidden in Main Menu)
        if (inGameplay && Input.GetKeyDown(KeyCode.H))
            showHelp = !showHelp;

        // K: Advanced Settings
        if (Input.GetKeyDown(KeyCode.K))
        {
            showSettings = !showSettings;
            if (inGameplay)
            {
                Cursor.visible = showSettings;
                Cursor.lockState = showSettings ? CursorLockMode.None : CursorLockMode.Locked;
            }
        }

        // M: Restart Run (only in gameplay)
        if (inGameplay && Input.GetKeyDown(KeyCode.M))
        {
            RestoreZoomImmediate();
            // CRITICAL: Clear bed-skip flags BEFORE LoadScene so startNewDay.Start() on frame 0
            // of the reloaded scene is NOT killed (which previously left a black screen until a 2nd M press!).
            BlockStartCoroutine = false;
            BlockNewDayCoroutine = false;
            pendingBedSkip = false;
            autoRestartTriggered = false;
            cachedStarter = null;
            cachedEndDay = null;
            Time.timeScale = 1f;
            AudioListener.pause = false;
            Cursor.visible = false;
            Cursor.lockState = CursorLockMode.Locked;
            SceneManager.LoadScene(scene.name);
            return;
        }

        // When endDay begins a new day transition, allow the new day's coroutine to run until B is pressed again.
        // Also enforce "you have only one day" BEFORE endDay/newDay runs so dying on Day 1 always triggers Game Over!
        if (inGameplay)
        {
            var edCheck = GetEndDay();
            var stCheck = GetStarter();
            if (edCheck != null && edCheck.enDayStart)
                BlockNewDayCoroutine = false;
            if (MiSideUIExtras.IsOneDayMode && !MiSideAchievements.IsResettingSameDay && stCheck != null && stCheck.daysCounter >= 0.5f && stCheck.daysCounter < 5f)
            {
                bool dying = (edCheck != null && edCheck.enDayStart) || CitlaliAnimExtras.IsHitCameraActive;
                if (!dying && stCheck.Player != null)
                {
                    var fpsCheck = stCheck.Player.GetComponent<FirstPersonController_Egen>();
                    if (fpsCheck != null && (fpsCheck.playerCaught || fpsCheck.ragdollIsHere))
                        dying = true;
                }
                if (dying)
                {
                    if (stCheck.playerGetExtraDay != null && stCheck.playerGetExtraDay.activeSelf)
                        stCheck.playerGetExtraDay.SetActive(false);
                    stCheck.daysCounter = 5f;
                    Log?.Invoke("One-day mode: set daysCounter=5 (last day, no bonus day) on death -> Game Over.");
                }
            }
        }

        // B: Skip bed animation (J opens the Citlali Menu) (waits until startNewDay.Start() and endDay.EndDay() finish setup)
        if (inGameplay && Input.GetKeyDown(KeyCode.B))
            pendingBedSkip = true;

        if (inGameplay && pendingBedSkip)
        {
            var starter = GetStarter();
            var ed = GetEndDay();
            if (starter == null)
            {
                pendingBedSkip = false;
            }
            else if (ed != null && ed.enDayStart)
            {
                // Keep pending until endDay.EndDay() finishes resetting doors/beartraps and invoking newDay().
            }
            else if (starter.playerInBed == null || !starter.playerInBed.activeInHierarchy)
            {
                pendingBedSkip = false;
            }
            else if (starter.daysCounter >= 0.5f)
            {
                pendingBedSkip = false;
                TrySkipBedAnimation(starter, ed);
            }
        }

        // Safety guard: never allow Granny to remain trapped inside Granny_LightBox once Player is awake
        if (inGameplay && Time.unscaledTime >= nextLightBoxCheck)
        {
            nextLightBoxCheck = Time.unscaledTime + 0.5f;
            EnsureGrannyNotTrappedInLightBox();
        }

        // Auto Restart on Death (when enabled in Advanced Settings)
        if (inGameplay && autoRestart && !autoRestartTriggered && Time.unscaledTime >= nextDeathCheck)
        {
            nextDeathCheck = Time.unscaledTime + 0.25f;
            CheckAutoRestartOnDeath(scene);
        }

        // Z: Hold to Zoom input & scroll wheel adjustment (max 300%)
        UpdateZoomInput();
    }

    private static startNewDay GetStarter()
    {
        if (cachedStarter == null)
            cachedStarter = Fast.Find<startNewDay>();
        return cachedStarter;
    }

    private static endDay GetEndDay()
    {
        if (cachedEndDay == null)
            cachedEndDay = Fast.Find<endDay>();
        return cachedEndDay;
    }

    private static Transform PickGrannyStartPos(startNewDay starter)
    {
        Transform[] candidates = new Transform[4];
        int count = 0;
        if (starter.GrannyStartPos1 != null) candidates[count++] = starter.GrannyStartPos1;
        if (starter.GrannyStartPos2 != null) candidates[count++] = starter.GrannyStartPos2;
        if (starter.GrannyStartPos3 != null) candidates[count++] = starter.GrannyStartPos3;
        if (starter.GrannyStartPos4 != null) candidates[count++] = starter.GrannyStartPos4;
        if (count == 0) return null;
        return candidates[UnityEngine.Random.Range(0, count)];
    }

    private static bool PlaceGrannyAndSpider(startNewDay starter, bool isPractice, bool forceRespawnGranny)
    {
        bool movedGranny = false;
        if (starter.Granny != null)
        {
            var gTransform = starter.Granny.transform;
            var nav = starter.Granny.GetComponent<NavMeshAgent>();
            bool inLightBox = gTransform.position.x < -30f;

            if (inLightBox || (forceRespawnGranny && !isPractice))
            {
                Transform startPos = PickGrannyStartPos(starter);
                if (startPos != null)
                {
                    if (nav != null && nav.enabled)
                        nav.enabled = false;
                    gTransform.position = startPos.position;
                    gTransform.rotation = startPos.rotation;
                    movedGranny = true;
                }
            }

            if (!isPractice && nav != null)
            {
                if (!nav.enabled)
                    nav.enabled = true;
                if (!nav.isOnNavMesh)
                    nav.Warp(gTransform.position);
                if (movedGranny && nav.isOnNavMesh)
                    nav.ResetPath();
            }
        }

        if (starter.SpiderMom != null && starter.SpiderMom.activeInHierarchy && starter.SpiderMomStartPos != null)
        {
            var sTransform = starter.SpiderMom.transform;
            if (sTransform.position.x < -30f)
            {
                var sNav = starter.SpiderMom.GetComponent<NavMeshAgent>();
                if (sNav != null && sNav.enabled)
                {
                    sNav.Warp(starter.SpiderMomStartPos.position);
                }
                else
                {
                    sTransform.position = starter.SpiderMomStartPos.position;
                    sTransform.rotation = starter.SpiderMomStartPos.rotation;
                }
            }
        }

        return movedGranny;
    }

    private static void EnsureGrannyNotTrappedInLightBox()
    {
        if (PlayerPrefs.GetInt("DiffData", 0) == 4) return;
        var starter = GetStarter();
        if (starter == null || starter.Player == null || !starter.Player.activeInHierarchy) return;
        if (starter.Granny == null || !starter.Granny.activeInHierarchy) return;
        if (starter.Granny.transform.position.x >= -30f) return;

        if (PlaceGrannyAndSpider(starter, false, false))
        {
            var ai = starter.Granny.GetComponent<EnemyAIGranny>();
            if (ai != null && !ai.enabled) ai.enabled = true;
            Log?.Invoke("Recovered Granny from Granny_LightBox -> " + starter.Granny.transform.position);
        }
    }

    private static void TrySkipBedAnimation(startNewDay starter, endDay ed)
    {
        if (starter == null) return;
        if (MiSideUIExtras.IsOneDayMode && starter.daysCounter >= 5.5f) return;
        if (starter.playerInBed == null || !starter.playerInBed.activeInHierarchy) return;

        bool isPractice = PlayerPrefs.GetInt("DiffData", 0) == 4;
        bool isDay1 = starter.daysCounter <= 1.5f;

        // Permanently block the skipped day's Start()/newDay() coroutine AND stop coroutines on BOTH
        // startNewDay and endDay (endDay owns the StartCoroutine(starter.newDay()) call!).
        if (isDay1) BlockStartCoroutine = true;
        else BlockNewDayCoroutine = true;
        starter.StopAllCoroutines();
        if (ed != null) ed.StopAllCoroutines();

        // Cancel any lingering grannyRestart timer so Granny never teleports unexpectedly mid-run.
        var gr = Fast.Find<grannyRestart>();
        if (gr != null)
        {
            gr.startTimer = false;
            gr.startTimer2 = false;
        }

        if (starter.blackScreenTexture != null)
        {
            starter.blackScreenTexture.CrossFadeAlpha(0f, 0f, false);
            if (starter.blackScreenTexture.canvasRenderer != null)
                starter.blackScreenTexture.canvasRenderer.SetAlpha(0f);
        }

        if (starter.soundHolder2 != null)
        {
            var bg = starter.soundHolder2.GetComponent<backgroundSound>();
            if (bg != null) bg.fadeUp = true;
        }

        if (starter.playerInBed != null) starter.playerInBed.SetActive(false);
        if (starter.day1Text != null) starter.day1Text.SetActive(false);
        if (starter.day2Text != null) starter.day2Text.SetActive(false);
        if (starter.day3Text != null) starter.day3Text.SetActive(false);
        if (starter.day4Text != null) starter.day4Text.SetActive(false);
        if (starter.day5Text != null) starter.day5Text.SetActive(false);
        if (starter.day5LastDayText != null) starter.day5LastDayText.SetActive(false);
        if (starter.day6Text != null) starter.day6Text.SetActive(false);
        if (starter.kliverUrBedLjud != null) starter.kliverUrBedLjud.SetActive(false);

        if (isDay1)
        {
            bool nightmare = PlayerPrefs.GetInt("NightMareOnOff", 0) == 1;
            if (starter.bloodHanging != null) starter.bloodHanging.SetActive(nightmare);
            if (starter.rats != null) starter.rats.SetActive(nightmare);

            if (PlayerPrefs.GetInt("musikOnOff", 0) == 0)
            {
                bool anyMusicActive =
                    (starter.musicHolder != null && starter.musicHolder.activeInHierarchy) ||
                    (starter.musicHolderNightmare != null && starter.musicHolderNightmare.activeInHierarchy) ||
                    (starter.musicHolderHalloween != null && starter.musicHolderHalloween.activeInHierarchy) ||
                    (starter.musicHolderChristmas != null && starter.musicHolderChristmas.activeInHierarchy);
                if (!anyMusicActive)
                {
                    if (nightmare && starter.musicHolderNightmare != null)
                        starter.musicHolderNightmare.SetActive(true);
                    else if (starter.musicHolder != null)
                        starter.musicHolder.SetActive(true);
                }
            }
        }
        else
        {
            if (starter.allBedButtons != null) starter.allBedButtons.SetActive(true);
            if (starter.daysCounter < 2.5f && starter.haveToLeaveText != null)
                starter.haveToLeaveText.SetActive(true);
            if (starter.Player != null)
            {
                var fps = starter.Player.GetComponent<FirstPersonController_Egen>();
                if (fps != null)
                {
                    fps.playerCaught = false;
                    fps.playerInFreezetrap = false;
                }
                starter.Player.transform.localEulerAngles = new Vector3(0f, -90f, 0f);
            }
            if (starter.playerCam != null)
                starter.playerCam.localEulerAngles = Vector3.zero;
        }

        if (starter.Player != null) starter.Player.SetActive(true);
        if (starter.crouchButton != null) starter.crouchButton.SetActive(true);
        if (starter.optionButton != null) starter.optionButton.SetActive(true);
        if (starter.mittPrick != null) starter.mittPrick.SetActive(true);

        // Day 1: move Granny & SpiderMom out of LightBoxes if still there.
        // Day 2+ (after getting hit): ALWAYS respawn Granny at a random GrannyStartPos1..4!
        bool movedGranny = PlaceGrannyAndSpider(starter, isPractice, !isDay1);

        // Preserve Practice mode (DiffData == 4): never enable EnemyAIGranny in Practice mode.
        if (!isPractice && starter.Granny != null && starter.Granny.activeInHierarchy)
        {
            var ai = starter.Granny.GetComponent<EnemyAIGranny>();
            if (ai != null)
            {
                if (!isDay1)
                {
                    ai.playerGetCaught = false;
                    ai.attackingPlayer = false;
                    ai.huntPlayer = false;
                    ai.seePlayer = false;
                    ai.grannyIsFollow = false;
                    ai.GrannyGonnaSmack = false;
                    ai.startAttack = false;
                    ai.grannyLookUnderBed = false;
                    ai.timerBed = 0f;
                    ai.playerNearGranny = false;
                    ai.playerHaveTeddy = false;
                    ai.playerHiding = false;
                    ai.grannyInBastu = false;
                    ai.bastuTimer = 15f;
                    ai.bastuDoorTimer = 20f;
                    ai.bastuTimeOff = false;
                }
                ai.enabled = true;
                if (movedGranny) ai.newNav();
            }
        }

        Cursor.visible = false;
        Cursor.lockState = CursorLockMode.Locked;
        Log?.Invoke("Skipped bed animation (B). day=" + starter.daysCounter.ToString("F0") +
            " movedGranny=" + movedGranny +
            (starter.Granny != null ? " pos=" + starter.Granny.transform.position : ""));
    }

    private static void CheckAutoRestartOnDeath(Scene scene)
    {
        var dead = Fast.Find<playerDead>();
        if (dead != null && dead.gameObject.activeInHierarchy &&
            ((dead.gameOverText != null && dead.gameOverText.activeInHierarchy) ||
             (dead.gameOverTexture != null && dead.gameOverTexture.gameObject.activeInHierarchy) ||
             (dead.cam1 != null && dead.cam1.activeInHierarchy) ||
             (dead.cam2 != null && dead.cam2.activeInHierarchy)))
        {
            autoRestartTriggered = true;
            RestoreZoomImmediate();
            Time.timeScale = 1f;
            AudioListener.pause = false;
            Cursor.visible = false;
            Cursor.lockState = CursorLockMode.Locked;
            SceneManager.LoadScene(scene.name);
        }
    }

    private static float EaseInOutCubic(float t)
    {
        t = Mathf.Clamp01(t);
        return t < 0.5f
            ? 4f * t * t * t
            : 1f - Mathf.Pow(-2f * t + 2f, 3f) * 0.5f;
    }

    private static void UpdateZoomInput()
    {
        bool canZoom = inGameplay && !showSettings && !CitlaliAnimExtras.IsHitCameraActive && !MiSideGoodEnding.IsActive && !MiSideBadEnding.IsActive;
        bool holdingZ = canZoom && Input.GetKey(KeyCode.Z);

        if (holdingZ)
        {
            float scroll = Input.mouseScrollDelta.y;
            if (Mathf.Abs(scroll) > 0.001f)
                targetZoomFactor = Mathf.Clamp(targetZoomFactor + scroll * ScrollStep, MinZoomFactor, MaxZoomFactor);
        }

        float step = Time.unscaledDeltaTime / ZoomDuration;
        zoomProgress = Mathf.MoveTowards(zoomProgress, holdingZ ? 1f : 0f, step);

        float smooth = 1f - Mathf.Exp(-14f * Time.unscaledDeltaTime);
        currentZoomFactor = Mathf.Lerp(currentZoomFactor, targetZoomFactor, smooth);
    }

    private static Camera FindGameplayCamera()
    {
        Camera best = null;
        foreach (var cam in Camera.allCameras)
        {
            if (cam == null || !cam.enabled || !cam.gameObject.activeInHierarchy) continue;
            if (cam.cameraType != CameraType.Game || cam.targetTexture != null) continue;
            if (cam.name == "PlayerCamInBed" || cam.name == "MiSide_GoodEnding_Camera") continue;
            if (cam.clearFlags != CameraClearFlags.SolidColor && cam.clearFlags != CameraClearFlags.Skybox) continue;
            if (cam.name == "Main Camera" || cam.name == "Camera") return cam;
            if (best == null) best = cam;
        }
        return best;
    }

    internal static void LateUpdate()
    {
        if (Granny3Slendrina.IsZoomOverrideActive || CitlaliAnimExtras.IsHitCameraActive || MiSideGoodEnding.IsActive || MiSideBadEnding.IsActive)
        {
            zoomApplied = false;
            zoomProgress = 0f;
            return;
        }
        if (!inGameplay)
        {
            RestoreZoomImmediate();
            return;
        }

        Camera cam = FindGameplayCamera();
        if (cam == null)
        {
            if (zoomApplied && zoomCamera != null) zoomCamera.fieldOfView = baseFov;
            zoomApplied = false;
            zoomCamera = null;
            return;
        }

        if (zoomCamera != null && zoomCamera != cam && zoomApplied)
        {
            zoomCamera.fieldOfView = baseFov;
            zoomApplied = false;
        }

        if (zoomProgress <= 0.0001f)
        {
            if (zoomApplied || Mathf.Abs(cam.fieldOfView - baseFov) > 0.1f)
            {
                cam.fieldOfView = baseFov;
                zoomApplied = false;
            }
            else if (cam.fieldOfView >= 55f && cam.fieldOfView <= 75f)
            {
                baseFov = cam.fieldOfView;
            }
            zoomCamera = cam;
            return;
        }

        float eased = EaseInOutCubic(zoomProgress);
        float halfRad = baseFov * 0.5f * Mathf.Deg2Rad;
        float zoomedFov = 2f * Mathf.Atan(Mathf.Tan(halfRad) / Mathf.Clamp(currentZoomFactor, 1f, MaxZoomFactor)) * Mathf.Rad2Deg;
        cam.fieldOfView = Mathf.Lerp(baseFov, zoomedFov, eased);
        zoomApplied = true;
        zoomCamera = cam;
    }

    private static void RestoreZoomImmediate()
    {
        if (zoomApplied && zoomCamera != null)
            zoomCamera.fieldOfView = baseFov;
        zoomApplied = false;
        zoomCamera = null;
        zoomProgress = 0f;
    }

    private static void EnsureStyles()
    {
        if (timerStyle == null)
        {
            timerStyle = new GUIStyle();
            timerStyle.fontSize = 25;
            timerStyle.fontStyle = FontStyle.Normal;
        }
        if (helpStyle == null)
        {
            helpStyle = new GUIStyle();
            helpStyle.fontSize = 18;
            helpStyle.fontStyle = FontStyle.Normal;
            helpStyle.normal.textColor = Color.white;
            helpStyle.alignment = TextAnchor.UpperRight;
        }
        if (headerStyle == null)
        {
            headerStyle = new GUIStyle();
            headerStyle.fontSize = 15;
            headerStyle.fontStyle = FontStyle.Bold;
            headerStyle.normal.textColor = new Color(0.92f, 0.88f, 1.0f, 0.95f);
            headerStyle.alignment = TextAnchor.MiddleCenter;
        }
        if (sectionStyle == null)
        {
            sectionStyle = new GUIStyle();
            sectionStyle.fontSize = 14;
            sectionStyle.fontStyle = FontStyle.Bold;
            sectionStyle.normal.textColor = new Color(0.95f, 0.72f, 0.95f, 1f);
            sectionStyle.alignment = TextAnchor.MiddleCenter;
        }
        if (toggleStyle == null)
        {
            toggleStyle = new GUIStyle();
            toggleStyle.fontSize = 16;
            toggleStyle.fontStyle = FontStyle.Normal;
            toggleStyle.normal.textColor = Color.white;
            toggleStyle.hover.textColor = new Color(1f, 0.90f, 1f, 1f);
            toggleStyle.alignment = TextAnchor.MiddleLeft;
            toggleStyle.wordWrap = false;
            toggleStyle.clipping = TextClipping.Overflow;
        }
        if (darkBg == null)
        {
            darkBg = new Texture2D(1, 1, TextureFormat.RGBA32, false) { hideFlags = HideFlags.HideAndDontSave };
            darkBg.SetPixel(0, 0, new Color(0.09f, 0.08f, 0.13f, 0.93f));
            darkBg.Apply();
        }
        if (boxStyle == null)
        {
            boxStyle = new GUIStyle();
            boxStyle.normal.background = darkBg;
            boxStyle.normal.textColor = Color.white;
            boxStyle.fontSize = 19;
            boxStyle.fontStyle = FontStyle.Bold;
            boxStyle.alignment = TextAnchor.UpperCenter;
            boxStyle.padding = new RectOffset(0, 0, 14, 0);
        }
        var mf = MiSideFonts.UiFont;
        if (mf != null)
        {
            if (timerStyle.font != mf) timerStyle.font = mf;
            if (helpStyle.font != mf) helpStyle.font = mf;
            if (headerStyle.font != mf) headerStyle.font = mf;
            if (sectionStyle.font != mf) sectionStyle.font = mf;
            if (toggleStyle != null && toggleStyle.font != mf) toggleStyle.font = mf;
            if (boxStyle.font != mf) boxStyle.font = mf;
        }
    }

    internal static void OnGUI()
    {
        if (!hudUnlocked || MiSideBadEnding.IsActive || MiSideGoodEnding.IsActive) return;
        EnsureStyles();

        timerStyle.normal.textColor = timerStopped ? Color.red : Color.white;

        if (showTimer)
        {
            TimeSpan ts = TimeSpan.FromSeconds(gameTimer);
            string text = string.Format("TIME: {0:D2}:{1:D2}.{2:D3}", ts.Minutes, ts.Seconds, ts.Milliseconds);
            GUI.Label(new Rect(20f, 20f, 400f, 50f), text, timerStyle);
        }

        if (inGameplay && showHelp)
        {
            const string note =
                "Keys:\n" +
                "K: Advanced Settings\n" +
                "J: Citlali Menu\n" +
                "B: Skip bed animation\n" +
                "L: Timer (Press when RED to reset)\n" +
                "M: Restart Run\n" +
                "Z: Hold to Zoom (Scroll, max 300%)\n" +
                "H: Hide/Open this note";
            GUI.Label(new Rect(Screen.width - 520f, 20f, 500f, 300f), note, helpStyle);
        }

        if (showSettings)
            DrawSettingsPanel();
    }

    private static bool DrawSettingsToggleRow(float x, float y, float w, bool value, string label)
    {
        bool next = GUI.Toggle(new Rect(x, y + 6f, 22f, 22f), value, "");
        if (GUI.Button(new Rect(x + 26f, y, w - 26f, 28f), label, toggleStyle))
            next = !next;
        return next;
    }

    private static void DrawSettingsPanel()
    {
        float w = 390f, h = 304f;
        float x = Screen.width * 0.5f - w * 0.5f;
        float y = Screen.height * 0.5f - h * 0.5f;

        GUI.Box(new Rect(x, y, w, h), "Advanced Settings", boxStyle);

        float cx = x + 26f;
        float cw = w - 52f;
        float cy = y + 54f;

        GUI.Label(new Rect(cx, cy, cw, 26f), "--- AUTO OPEN ---", sectionStyle);
        cy += 32f;

        bool nextTimer = DrawSettingsToggleRow(cx, cy, cw, autoOpenTimer, "Auto Open Timer");
        cy += 34f;
        bool nextHelp = DrawSettingsToggleRow(cx, cy, cw, autoOpenHelp, "Auto Open Help");
        cy += 42f;

        if (nextTimer != autoOpenTimer)
        {
            autoOpenTimer = nextTimer;
            PlayerPrefs.SetInt("ModAutoTimer", autoOpenTimer ? 1 : 0);
            PlayerPrefs.Save();
        }
        if (nextHelp != autoOpenHelp)
        {
            autoOpenHelp = nextHelp;
            PlayerPrefs.SetInt("ModAutoHelp", autoOpenHelp ? 1 : 0);
            PlayerPrefs.Save();
        }

        GUI.Label(new Rect(cx, cy, cw, 26f), "--- GAMEPLAY ---", sectionStyle);
        cy += 32f;

        bool nextRestart = DrawSettingsToggleRow(cx, cy, cw, autoRestart, "Auto Restart on Death");
        cy += 46f;
        if (nextRestart != autoRestart)
        {
            autoRestart = nextRestart;
            PlayerPrefs.SetInt("ModAutoRestart", autoRestart ? 1 : 0);
            PlayerPrefs.Save();
        }

        GUI.Label(new Rect(cx, cy, cw, 26f), "Press K to close", headerStyle);
    }

    internal static void Release()
    {
        RestoreZoomImmediate();
        if (darkBg != null) { UnityEngine.Object.Destroy(darkBg); darkBg = null; }
        boxStyle = null;
        timerStyle = helpStyle = headerStyle = sectionStyle = toggleStyle = null;
        cachedStarter = null;
        cachedEndDay = null;
        pendingBedSkip = false;
        BlockStartCoroutine = false;
        BlockNewDayCoroutine = false;
        sceneHandle = int.MinValue;
    }
}

[HarmonyPatch(typeof(startNewDay._Start_d__140), "MoveNext")]
internal static class StartNewDayStartSkipPatch
{
    [HarmonyPrefix]
    private static bool Prefix(ref bool __result)
    {
        if (!SpeedrunUtilities.BlockStartCoroutine) return true;
        __result = false;
        return false;
    }
}

[HarmonyPatch(typeof(endDay._EndDay_d__85), "MoveNext")]
internal static class EndDayOneDayModePatch
{
    [HarmonyPrefix]
    private static void Prefix(endDay._EndDay_d__85 __instance)
    {
        if (__instance == null || __instance.__1__state != 0 || !MiSideUIExtras.IsOneDayMode) return;
        var ed = __instance.__4__this;
        startNewDay starter = null;
        if (ed != null && ed.daysCountHolder != null)
            starter = ed.daysCountHolder.GetComponent<startNewDay>();
        if (starter == null)
            starter = Fast.Find<startNewDay>();
        if (starter != null)
        {
            if (starter.playerGetExtraDay != null && starter.playerGetExtraDay.activeSelf)
                starter.playerGetExtraDay.SetActive(false);
            if (starter.daysCounter < 5f)
            {
                starter.daysCounter = 5f;
                SpeedrunUtilities.Log?.Invoke("One-day mode (_EndDay_d__85 state=0): set daysCounter=5 (last day) -> Game Over.");
            }
        }
    }
}

[HarmonyPatch(typeof(startNewDay), "newDay")]
internal static class StartNewDayNewDayEntryPatch
{
    [HarmonyPrefix]
    private static void Prefix(startNewDay __instance)
    {
        SpeedrunUtilities.BlockNewDayCoroutine = false;
        if (__instance != null && MiSideUIExtras.IsOneDayMode && !MiSideAchievements.IsResettingSameDay)
        {
            if (__instance.playerGetExtraDay != null && __instance.playerGetExtraDay.activeSelf)
                __instance.playerGetExtraDay.SetActive(false);
            if (__instance.daysCounter < 5f)
            {
                __instance.daysCounter = 5f;
                SpeedrunUtilities.Log?.Invoke("One-day mode (newDay entry): set daysCounter=5 -> Game Over.");
            }
        }
    }
}

[HarmonyPatch(typeof(startNewDay._newDay_d__149), "MoveNext")]
internal static class StartNewDayNewDaySkipPatch
{
    [HarmonyPrefix]
    private static bool Prefix(startNewDay._newDay_d__149 __instance, ref bool __result)
    {
        if (__instance != null && __instance.__1__state == 0 && MiSideUIExtras.IsOneDayMode && !MiSideAchievements.IsResettingSameDay)
        {
            var owner = __instance.__4__this;
            if (owner != null)
            {
                if (owner.playerGetExtraDay != null && owner.playerGetExtraDay.activeSelf)
                    owner.playerGetExtraDay.SetActive(false);
                if (owner.daysCounter < 5f)
                {
                    owner.daysCounter = 5f;
                    SpeedrunUtilities.Log?.Invoke("One-day mode (_newDay_d__149 state=0): set daysCounter=5 -> Game Over.");
                }
            }
        }
        if (!SpeedrunUtilities.BlockNewDayCoroutine) return true;
        __result = false;
        return false;
    }
}
