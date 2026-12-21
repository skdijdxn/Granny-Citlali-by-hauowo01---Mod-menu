using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using BepInEx;
using HarmonyLib;
using Il2CppInterop.Runtime;
using UnityEngine;
using UnityEngine.Events;
using UnityEngine.SceneManagement;
using UnityEngine.UI;
using UnityStandardAssets.Characters.FirstPerson;

// Handles UI & Gameplay extensions:
//  1. Yandere mode (DiffData == 3) Citlali speed matching "Granny The fastest Granny ever existed".
//  2. Interactive (E) prompt + "Check out my channel.png" on the player-room PC monitor -> opens YouTube.
//  3. Replaces Options/Menu Toggle Checkmarks with Checkmark.png (full color).
//  4. Replaces Options TipText (Image 1 blue box) with 4 cleanly arranged Checkmarks:
//       - Freaky Hu Tao (Granny 3 Slendrina)
//       - you have only one day (1-day instant Game Over)
//       - Citlali jump (placeholder toggle for future feature)
//       - Citlali can use her skill (subtitle: "she knows where you are")
//  5. Citlali tracking skill (random 50-90s cooldown, 10s duration) + Pillow tracking VFX:
//       - Uses Granny's built-in playerHaveTeddy tracking & HeartBeatLoop audio
//       - Bottom caption (20261121_160922_817.png) at item-caption Y (-90.6), pulsing with heartbeat, 0.5s fade-out
//       - Top-right Itzpapa (Itzpapa.png, Image 2 blue box), 1.0s ease-in slide from off-screen right, 0.5s fade-out.
internal static class MiSideUIExtras
{
    private const string ChannelUrl = "https://www.youtube.com/@hauowo01";
    private const float MonitorInteractMaxDist = 6.5f;
    private const float OpenUrlCooldown = 0.8f;

    internal const string PrefOneDay = "MiSide_OneDayMode";
    internal const string PrefCitlaliJump = "MiSide_CitlaliJump";
    internal const string PrefCitlaliSkill = "MiSide_CitlaliSkill";
    internal const string PrefExtraLocksCached = "MiSide_ExtraLocksCached";
    private static Toggle nativeExtraLocksToggle;

    private static bool loaded;
    private static int sceneHandle = int.MinValue;
    private static Texture2D channelTextTex;
    private static Texture2D checkmarkTex;
    private static Texture2D skillCaptionTex;
    private static Texture2D itzpapaTex;
    private static Sprite checkmarkSprite;
    private static float heartbeatDur = 23.171f;
    private static float heartbeatFps = 20f;
    private static float[] heartbeatEnv;

    private static readonly HashSet<int> ReplacedCheckmarkIds = new HashSet<int>();

    // Options menu custom 5-checkbox panel (replaces TipText; includes Extra locks + 4 mod options)
    private static GameObject extraOptionsPanel;
    private static GameObject leftOptionLabelsRoot;
    private static Toggle togExtraLocks, togFreakyHuTao, togOneDay, togCitlaliJump, togCitlaliSkill;
    private static CanvasGroup citlaliJumpGroup;
    private static CanvasGroup citlaliSkillGroup;
    private static bool lastValExtraLocks, lastValFreaky, lastValOneDay, lastValJump, lastValSkill;
    private static bool menuBearTrapHidden;
    private static bool leftOptionsSynced;

    // PC Monitor (E) prompt UI
    private static GameObject nativeObjectRing;
    private static GameObject promptRingGo;
    private static GameObject promptTextGo;
    private static float lastOpenUrlAt = -10f;
    private static bool monitorPromptVisible;

    // Citlali skill + Pillow HUD VFX state
    private static GameObject skillCaptionGo;
    private static RawImage skillCaptionImg;
    private static RectTransform skillCaptionRt;
    private static GameObject itzpapaGo;
    private static RawImage itzpapaImg;
    private static RectTransform itzpapaRt;

    // Book-unlock bottom notification (5.0s display)
    private static GameObject bookUnlockNotifyGo;
    private static CanvasGroup bookUnlockNotifyGroup;
    private static float bookUnlockNotifyTimer;
    private const float BookUnlockNotifyDuration = 5.0f;

    // Enlarged Pause Menu with 4 volume sliders (Volume, Music, Sounds, Citlali) & uniform typography
    private static bool pauseMenuBuilt;
    private static bool bottomCaptionsSynced;
    private static int checkmarkScanPasses;
    private static Slider pauseMusicSlider;
    private static Slider pauseSfxSlider;
    private static Slider pauseCitlaliSlider;
    private static readonly HashSet<int> ResizedBottomCaptionIds = new HashSet<int>();
    private static readonly List<RectTransform> TrackedBottomCaptions = new List<RectTransform>();
    private static readonly HashSet<int> TrackedBottomCaptionIds = new HashSet<int>();
    private static readonly List<RectTransform> ActiveStackScratch = new List<RectTransform>();
    private static RectTransform spaceToDropRt;
    private static float spaceToDropDefaultY;
    private static bool spaceToDropCaptured;
    private static float customCaptionRescanTimer;
    private static readonly HashSet<string> CustomBottomCaptionNames = new HashSet<string>(StringComparer.Ordinal)
    {
        "MiSide_MonitorPromptText",
        "MiSide_BookUnlockNotification",
        "MiSide_EvilBowlPromptEat",
        "MiSide_TempBottomPrompt",
        "MiSide_GiveSweetMadamePrompt",
        "MiSide_OvenCleanPrompt",
        "MiSide_CitlaliKnowsCaption",
        "MiSide_HeldItemCaption",
        "MiSide_WineCupCaption",
        "MiSide_WineCupActionPrompt",
        "MiSide_TVRemoteCaption",
        "MiSide_WoodenStickPrompt"
    };

    // Fallback bottom caption for HandHoldObjects items that Granny lacks a native Objects Texts caption for
    // (e.g. Vase, TextMessage note, or any pickup where Granny didn't trigger Objects Texts)
    private static Transform handHoldRoot;
    private static Transform objectsTextsRoot;
    private static GameObject heldItemCaptionGo;
    private static Text heldItemCaptionText;
    private static CanvasGroup heldItemCaptionGroup;
    private static string lastHeldHandName;
    private static string pendingHeldDisplayName;
    private static float heldCaptionWaitTimer;
    private static float heldCaptionShowTimer;
    private const float HeldCaptionDuration = 2.6f;

    private static readonly Dictionary<string, string> HandItemDisplayNames = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    {
        { "VasHand", "Wine bottle" },
        { "Vas2Hand", "Vase" },
        { "TextMessageHand", "A note" },
        { "ChristmasBallHand", "Ornament" },
        { "ChristmasBombHand", "Bomb" },
        { "ArmborstHand", "Crossbow" },
        { "AvbitareHand", "Cutting pliers" },
        { "BatteryHand", "Battery" },
        { "BensindunkHand", "Gasoline can" },
        { "BirdSeedBoxHand", "Bird seed" },
        { "BookHand", "Book" },
        { "BrunnsVevHand", "Safe administrator card" },
        { "CarBatteryHand", "Car battery" },
        { "CarkeyHand", "Car key" },
        { "ChainCutterHand", "A chain cutter" },
        { "CodePlattaHand", "Padlock code" },
        { "DeadRatHand", "Dead rat" },
        { "FreezeTrapHand", "Freeze trap" },
        { "HammerHand", "Hammer" },
        { "HanglockKeyHand", "Padlock key" },
        { "HouseKeyHand", "Master key" },
        { "IronDoorSpinlockStickHand", "A wooden stick" },
        { "Kugg1Hand", "Cogwheel" },
        { "Kugg2Hand", "Cogwheel" },
        { "LanternLightHand", "A lantern" },
        { "MeatHand", "Meat" },
        { "MelonHand", "Melon" },
        { "OldShotgunHand", "Shotgun" },
        { "PadlockKeySpiderCellarHand", "A rusty padlock key" },
        { "PepperSprayHand", "Pepper spray" },
        { "PlankaHand", "Plank" },
        { "RemoteControlHand", "Remote control" },
        { "SafeKeyHand", "Safe key" },
        { "ScrewdriverHand", "Screwdriver" },
        { "ShotgunHandP1", "A part of a shotgun" },
        { "ShotgunHandP2", "A part of a shotgun" },
        { "ShotgunHandP3", "A part of a shotgun" },
        { "SparkPlugHand", "Spark plug" },
        { "SpecialKeyHand", "Special key" },
        { "SpiderMomKeyHand", "Spider key" },
        { "TB1Hand", "Piece of a painting" },
        { "TB2Hand", "Piece of a painting" },
        { "TB3Hand", "Piece of a painting" },
        { "TB4Hand", "Piece of a painting" },
        { "TeddyHand", "pillow" },
        { "TopplockHand", "Engine part" },
        { "VapennyckelHand", "Weapon key" },
        { "Wheel_SpiderCellarHand", "A wheel crank" },
        { "WrenchHand", "Wrench" },
        { "playHouseKey", "Playhouse key" },
    };

    private static bool skillActive;
    private static bool skillHeartbeatFading;
    private static float skillCooldown = -1f;
    private static float skillRemaining;
    private static bool trackingWasActive;
    private static float captionAlpha;
    private static float itzpapaAlpha;
    private static float itzpapaSlideElapsed;
    private static float itzpapaWidth = 105f;
    private static float lastSkillDays = -1f;
    private static bool dayStartedAwake;
    private static AudioSource cachedTeddyAudio;
    private static bool windowIconApplied;

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr LoadImageW(IntPtr hInst, string name, uint type, int cx, int cy, uint fuLoad);
    [DllImport("user32.dll")]
    private static extern IntPtr GetActiveWindow();
    [DllImport("user32.dll")]
    private static extern IntPtr SendMessageW(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    private static void ApplyGameWindowIconOnce()
    {
        if (windowIconApplied) return;
        IntPtr hwnd = GetActiveWindow();
        if (hwnd == IntPtr.Zero) return;
        string icoPath = Path.Combine(Paths.PluginPath, "CitlaliMod", "game-icon.ico");
        if (!File.Exists(icoPath)) { windowIconApplied = true; return; }
        const uint IMAGE_ICON = 1;
        const uint LR_LOADFROMFILE = 0x0010;
        const uint WM_SETICON = 0x0080;
        IntPtr hBig = LoadImageW(IntPtr.Zero, icoPath, IMAGE_ICON, 256, 256, LR_LOADFROMFILE);
        IntPtr hSmall = LoadImageW(IntPtr.Zero, icoPath, IMAGE_ICON, 32, 32, LR_LOADFROMFILE);
        if (hBig != IntPtr.Zero) SendMessageW(hwnd, WM_SETICON, (IntPtr)1, hBig);
        if (hSmall != IntPtr.Zero) SendMessageW(hwnd, WM_SETICON, IntPtr.Zero, hSmall);
        windowIconApplied = true;
        Log?.Invoke("Applied custom game window icon from game-icon.ico.");
    }

    internal static Action<string> Log;

    internal static bool IsOneDayMode { get { return PlayerPrefs.GetInt(PrefOneDay, 0) == 1; } }
    internal static bool IsCitlaliJumpEnabled { get { return PlayerPrefs.GetInt(PrefCitlaliJump, 0) == 1; } }
    internal static bool IsCitlaliSkillEnabled { get { return PlayerPrefs.GetInt(PrefCitlaliSkill, 0) == 1; } }

    private static unsafe Texture2D ReadTexture(BinaryReader reader, string name)
    {
        int width = reader.ReadInt32();
        int height = reader.ReadInt32();
        int byteCount = reader.ReadInt32();
        byte[] raw = reader.ReadBytes(byteCount);
        if (raw.Length != byteCount) throw new EndOfStreamException("Truncated UI texture " + name);
        var tex = new Texture2D(width, height, TextureFormat.RGBA32, false)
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

    private static bool EnsureLoaded()
    {
        if (loaded) return true;
        string path = Path.Combine(Paths.PluginPath, "CitlaliMod", "miside-ui-extras.bin");
        if (!File.Exists(path))
        {
            Log?.Invoke("Missing UI extras payload: " + path);
            return false;
        }
        using (var reader = CitlaliAnimExtras.OpenPayloadReader(path))
        {
            if (Encoding.ASCII.GetString(reader.ReadBytes(8)) != "MIUIEX02")
                throw new InvalidDataException("miside-ui-extras.bin header mismatch");
            channelTextTex = ReadTexture(reader, "MiSide_CheckOutMyChannelTex");
            checkmarkTex = ReadTexture(reader, "MiSide_CheckmarkTex");
            skillCaptionTex = ReadTexture(reader, "MiSide_CitlaliKnowsTex");
            itzpapaTex = ReadTexture(reader, "MiSide_ItzpapaTex");
            heartbeatDur = reader.ReadSingle();
            heartbeatFps = reader.ReadSingle();
            int hbLen = reader.ReadInt32();
            heartbeatEnv = new float[hbLen];
            for (int i = 0; i < hbLen; i++) heartbeatEnv[i] = reader.ReadSingle();
        }
        checkmarkSprite = Sprite.Create(
            checkmarkTex,
            new Rect(0f, 0f, checkmarkTex.width, checkmarkTex.height),
            new Vector2(0.5f, 0.5f),
            100f);
        checkmarkSprite.name = "MiSide_CheckmarkSprite";
        checkmarkSprite.hideFlags = HideFlags.HideAndDontSave;
        loaded = true;
        Log?.Invoke("Loaded UI extras (channel=" + channelTextTex.width + "x" + channelTextTex.height +
            ", checkmark=" + checkmarkTex.width + "x" + checkmarkTex.height +
            ", skillCaption=" + skillCaptionTex.width + "x" + skillCaptionTex.height +
            ", itzpapa=" + itzpapaTex.width + "x" + itzpapaTex.height +
            ", hbEnv=" + heartbeatEnv.Length + ").");
        return true;
    }

    private static void ResetScene()
    {
        ReplacedCheckmarkIds.Clear();
        extraOptionsPanel = null;
        leftOptionLabelsRoot = null;
        togExtraLocks = togFreakyHuTao = togOneDay = togCitlaliJump = togCitlaliSkill = null;
        nativeExtraLocksToggle = null;
        citlaliJumpGroup = null;
        citlaliSkillGroup = null;
        menuBearTrapHidden = false;
        leftOptionsSynced = false;
        nativeObjectRing = null;
        if (promptRingGo != null) UnityEngine.Object.Destroy(promptRingGo);
        if (promptTextGo != null) UnityEngine.Object.Destroy(promptTextGo);
        if (skillCaptionGo != null) UnityEngine.Object.Destroy(skillCaptionGo);
        if (itzpapaGo != null) UnityEngine.Object.Destroy(itzpapaGo);
        if (bookUnlockNotifyGo != null) UnityEngine.Object.Destroy(bookUnlockNotifyGo);
        if (heldItemCaptionGo != null) UnityEngine.Object.Destroy(heldItemCaptionGo);
        promptRingGo = promptTextGo = skillCaptionGo = itzpapaGo = bookUnlockNotifyGo = heldItemCaptionGo = null;
        heldItemCaptionText = null;
        heldItemCaptionGroup = null;
        handHoldRoot = null;
        objectsTextsRoot = null;
        lastHeldHandName = null;
        pendingHeldDisplayName = null;
        heldCaptionWaitTimer = 0f;
        heldCaptionShowTimer = 0f;
        bookUnlockNotifyGroup = null;
        bookUnlockNotifyTimer = 0f;
        pauseMenuBuilt = false;
        bottomCaptionsSynced = false;
        checkmarkScanPasses = 0;
        pauseMusicSlider = pauseSfxSlider = pauseCitlaliSlider = null;
        ResizedBottomCaptionIds.Clear();
        TrackedBottomCaptions.Clear();
        TrackedBottomCaptionIds.Clear();
        ActiveStackScratch.Clear();
        spaceToDropRt = null;
        spaceToDropDefaultY = 0f;
        spaceToDropCaptured = false;
        customCaptionRescanTimer = 0f;
        skillCaptionImg = itzpapaImg = null;
        skillCaptionRt = itzpapaRt = null;
        monitorPromptVisible = false;
        skillActive = false;
        skillHeartbeatFading = false;
        skillCooldown = -1f;
        skillRemaining = 0f;
        trackingWasActive = false;
        captionAlpha = 0f;
        itzpapaAlpha = 0f;
        itzpapaSlideElapsed = 0f;
        lastSkillDays = -1f;
        dayStartedAwake = false;
        cachedTeddyAudio = null;
        ResetCrossbowDartConsumeState();
    }

    internal static void EnsureImageEffectsAlwaysEnabled()
    {
        if (PlayerPrefs.GetInt("EffectsOnOff", 0) != 1)
        {
            PlayerPrefs.SetInt("EffectsOnOff", 1);
            PlayerPrefs.Save();
        }
    }

    internal static void Scan()
    {
        EnsureImageEffectsAlwaysEnabled();
        ApplyGameWindowIconOnce();
        Scene scene = SceneManager.GetActiveScene();
        if (scene.handle != sceneHandle)
        {
            ResetScene();
            sceneHandle = scene.handle;
        }
        if (!scene.IsValid() || !scene.isLoaded || scene.name == "SplashScreen") return;
        if (!EnsureLoaded()) return;

        if (scene.name == "Menu")
        {
            HideMenuBearTrap(scene.handle);
            SetupOptionsExtraCheckmarks(scene.handle);
        }
        else if (scene.name == "Scene")
        {
            SetupPauseMenu(scene.handle);
            if (!bottomCaptionsSynced)
            {
                SyncBottomCaptionSizes(scene.handle);
                bottomCaptionsSynced = true;
            }
        }

        if (checkmarkScanPasses < 2)
        {
            ApplyCheckmarkSprites(scene.handle);
            checkmarkScanPasses++;
        }
    }

    private static void HideMenuBearTrap(int activeHandle)
    {
        if (menuBearTrapHidden) return;
        int hidden = 0;
        var allTransforms = Resources.FindObjectsOfTypeAll(Il2CppType.Of<Transform>());
        if (allTransforms != null)
        {
            for (int i = 0; i < allTransforms.Length; i++)
            {
                var tr = allTransforms[i]?.TryCast<Transform>();
                if (tr == null || tr.gameObject == null || tr.gameObject.scene.handle != activeHandle) continue;
                string nm = tr.name;
                if (string.Equals(nm, "BearTrap", StringComparison.Ordinal) ||
                    string.Equals(nm, "BearTrapOrganic", StringComparison.Ordinal))
                {
                    if (tr.gameObject.activeSelf)
                    {
                        tr.gameObject.SetActive(false);
                        hidden++;
                    }
                    foreach (var mr in tr.GetComponentsInChildren<MeshRenderer>(true))
                        if (mr != null) mr.enabled = false;
                }
            }
        }
        if (hidden > 0)
        {
            menuBearTrapHidden = true;
            Log?.Invoke("Removed " + hidden + " Main Menu BearTrap object(s).");
        }
    }

    // ---- 4 Custom Options Checkmarks replacing TipText (Image 1 blue box) ----
    private static void SetupOptionsExtraCheckmarks(int activeHandle)
    {
        if (extraOptionsPanel != null) return;

        RectTransform tipRt = null;
        Toggle templateToggle = null;

        var rts = Resources.FindObjectsOfTypeAll(Il2CppType.Of<RectTransform>());
        if (rts != null)
        {
            for (int i = 0; i < rts.Length; i++)
            {
                var rt = rts[i]?.TryCast<RectTransform>();
                if (rt == null || rt.gameObject == null || rt.gameObject.scene.handle != activeHandle) continue;
                if (string.Equals(rt.name, "TipText", StringComparison.Ordinal))
                {
                    tipRt = rt;
                    break;
                }
            }
        }
        var toggles = Resources.FindObjectsOfTypeAll(Il2CppType.Of<Toggle>());
        if (toggles != null)
        {
            for (int i = 0; i < toggles.Length; i++)
            {
                var tog = toggles[i]?.TryCast<Toggle>();
                if (tog == null || tog.gameObject == null || tog.gameObject.scene.handle != activeHandle) continue;
                if (string.Equals(tog.name, "ToggleExtraLocks", StringComparison.Ordinal))
                {
                    templateToggle = tog;
                    break;
                }
            }
        }

        if (tipRt == null || tipRt.parent == null || templateToggle == null) return;
        nativeExtraLocksToggle = templateToggle;
        lastValExtraLocks = nativeExtraLocksToggle.isOn;
        PlayerPrefs.SetInt(PrefExtraLocksCached, lastValExtraLocks ? 1 : 0);

        // Hide the entire right-hand Tip box + Citlali OK image (Image 1 blue box).
        tipRt.gameObject.SetActive(false);

        // Comfortable, bold uniform checkmark size across BOTH left-side and right-side Options checkmarks!
        const float boxSize = 20f;
        const int titleFontSize = 18;

        // Create a cleanly positioned container in the right-hand area of the Options screen (5 evenly spaced rows).
        extraOptionsPanel = new GameObject("MiSide_ExtraOptionsPanel");
        extraOptionsPanel.layer = tipRt.gameObject.layer;
        extraOptionsPanel.transform.SetParent(tipRt.parent, false);
        var panelRt = extraOptionsPanel.AddComponent<RectTransform>();
        panelRt.anchorMin = new Vector2(1f, 1f);
        panelRt.anchorMax = new Vector2(1f, 1f);
        panelRt.pivot = new Vector2(1f, 1f);
        panelRt.anchoredPosition = new Vector2(-24f, -66f);
        panelRt.sizeDelta = new Vector2(380f, 320f);
        panelRt.localScale = Vector3.one;

        lastValFreaky = PlayerPrefs.GetInt(Granny3Slendrina.PrefKey, 0) == 1;
        lastValOneDay = PlayerPrefs.GetInt(PrefOneDay, 0) == 1;
        bool isPracticeInit = PlayerPrefs.GetInt("DiffData", 0) == 4;
        if (isPracticeInit)
        {
            lastValJump = false;
            lastValSkill = false;
            PlayerPrefs.SetInt(PrefCitlaliJump, 0);
            PlayerPrefs.SetInt(PrefCitlaliSkill, 0);
        }
        else
        {
            lastValJump = PlayerPrefs.GetInt(PrefCitlaliJump, 0) == 1;
            lastValSkill = PlayerPrefs.GetInt(PrefCitlaliSkill, 0) == 1;
        }

        togExtraLocks = CreateOptionCheckboxRow(extraOptionsPanel.transform, templateToggle,
            "Toggle_ExtraLocksCustom", "Extra locks", null, -8f, boxSize, titleFontSize, lastValExtraLocks);
        togFreakyHuTao = CreateOptionCheckboxRow(extraOptionsPanel.transform, templateToggle,
            "Toggle_FreakyHuTao", "Freaky Hu Tao", null, -62f, boxSize, titleFontSize, lastValFreaky);
        togOneDay = CreateOptionCheckboxRow(extraOptionsPanel.transform, templateToggle,
            "Toggle_OneDayMode", "You have only one day", null, -116f, boxSize, titleFontSize, lastValOneDay);
        togCitlaliJump = CreateOptionCheckboxRow(extraOptionsPanel.transform, templateToggle,
            "Toggle_CitlaliJump", "More Femboy Note", null, -170f, boxSize, titleFontSize, lastValJump);
        togCitlaliSkill = CreateOptionCheckboxRow(extraOptionsPanel.transform, templateToggle,
            "Toggle_CitlaliSkill", "Citlali can use her skill", "she knows where you are", -224f, boxSize, titleFontSize, lastValSkill);
        citlaliJumpGroup = togCitlaliJump.gameObject.AddComponent<CanvasGroup>();
        citlaliSkillGroup = togCitlaliSkill.gameObject.AddComponent<CanvasGroup>();
        UpdatePracticeSkillLock();

        Log?.Invoke("Replaced Options TipText with 5 uniform-size MiSide Checkmarks including Extra locks (boxSize=" + boxSize.ToString("F1") + ", fontSize=" + titleFontSize + ").");
    }

    private static Toggle CreateOptionCheckboxRow(
        Transform parent, Toggle templateToggle,
        string objName, string title, string subtitle, float yPos, float boxSize, int titleFontSize, bool initialOn)
    {
        var rowGo = new GameObject(objName);
        rowGo.layer = parent.gameObject.layer;
        rowGo.transform.SetParent(parent, false);
        var rowRt = rowGo.AddComponent<RectTransform>();
        rowRt.anchorMin = new Vector2(0f, 1f);
        rowRt.anchorMax = new Vector2(1f, 1f);
        rowRt.pivot = new Vector2(0f, 1f);
        rowRt.anchoredPosition = new Vector2(0f, yPos);
        rowRt.sizeDelta = new Vector2(0f, subtitle != null ? 52f : 38f);
        rowRt.localScale = Vector3.one;

        // Transparent row hitbox so clicking either the box or text toggles smoothly
        var hitImg = rowGo.AddComponent<Image>();
        hitImg.color = new Color(1f, 1f, 1f, 0f);
        hitImg.raycastTarget = true;

        var tog = rowGo.AddComponent<Toggle>();
        tog.transition = Selectable.Transition.None;
        tog.isOn = initialOn;

        // White checkbox background cloned cleanly from Granny's native ToggleExtraLocks/Background
        GameObject bgGo;
        var srcBg = templateToggle.transform.Find("Background");
        if (srcBg != null)
        {
            bgGo = UnityEngine.Object.Instantiate(srcBg.gameObject, rowGo.transform, false);
            bgGo.name = "Background";
        }
        else
        {
            bgGo = new GameObject("Background");
            bgGo.layer = rowGo.layer;
            bgGo.transform.SetParent(rowGo.transform, false);
            var bImg = bgGo.AddComponent<Image>();
            bImg.color = Color.white;
        }
        var bgRt = bgGo.GetComponent<RectTransform>() ?? bgGo.AddComponent<RectTransform>();
        bgRt.anchorMin = new Vector2(0f, 1f);
        bgRt.anchorMax = new Vector2(0f, 1f);
        bgRt.pivot = new Vector2(0.5f, 0.5f);
        bgRt.anchoredPosition = new Vector2(20f, -17f);
        bgRt.sizeDelta = new Vector2(boxSize, boxSize);
        bgRt.localScale = Vector3.one;

        // Wire Checkmark child graphic to our Toggle & apply Checkmark.png
        Transform cmT = bgGo.transform.Find("Checkmark");
        Graphic cmGraphic = cmT != null ? cmT.GetComponent<Graphic>() : null;
        if (cmGraphic == null)
        {
            var cmGo = new GameObject("Checkmark");
            cmGo.layer = rowGo.layer;
            cmGo.transform.SetParent(bgGo.transform, false);
            var cmRt = cmGo.AddComponent<RectTransform>();
            cmRt.anchorMin = Vector2.zero;
            cmRt.anchorMax = Vector2.one;
            cmRt.offsetMin = Vector2.zero;
            cmRt.offsetMax = Vector2.zero;
            cmGraphic = cmGo.AddComponent<Image>();
        }
        else
        {
            var cmRt = cmGraphic.rectTransform;
            cmRt.anchorMin = Vector2.zero;
            cmRt.anchorMax = Vector2.one;
            cmRt.offsetMin = Vector2.zero;
            cmRt.offsetMax = Vector2.zero;
            cmRt.localScale = Vector3.one;
        }
        ApplyCheckmarkGraphic(cmGraphic);
        tog.targetGraphic = bgGo.GetComponent<Graphic>();
        tog.graphic = cmGraphic;

        // Title label in MiSide font, synchronized identically across all Options checkmarks
        Font f = MiSideFonts.UiFont ?? Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf") ?? Resources.GetBuiltinResource<Font>("Arial.ttf");
        var lblGo = new GameObject("Label");
        lblGo.layer = rowGo.layer;
        lblGo.transform.SetParent(rowGo.transform, false);
        var lblRt = lblGo.AddComponent<RectTransform>();
        lblRt.anchorMin = new Vector2(0f, 1f);
        lblRt.anchorMax = new Vector2(1f, 1f);
        lblRt.pivot = new Vector2(0f, 1f);
        lblRt.anchoredPosition = new Vector2(42f, -3f);
        lblRt.sizeDelta = new Vector2(-46f, 28f);
        lblRt.localScale = Vector3.one;
        var lbl = lblGo.AddComponent<Text>();
        lbl.text = title;
        if (f != null) lbl.font = f;
        lbl.fontSize = titleFontSize;
        lbl.alignment = TextAnchor.MiddleLeft;
        lbl.horizontalOverflow = HorizontalWrapMode.Overflow;
        lbl.verticalOverflow = VerticalWrapMode.Overflow;
        lbl.color = Color.white;
        lbl.raycastTarget = false;
        var outline = lblGo.AddComponent<Outline>();
        outline.effectColor = new Color(0.14f, 0.06f, 0.20f, 0.90f);
        outline.effectDistance = new Vector2(1.4f, -1.4f);

        if (!string.IsNullOrEmpty(subtitle))
        {
            var subGo = new GameObject("Subtitle");
            subGo.layer = rowGo.layer;
            subGo.transform.SetParent(rowGo.transform, false);
            var subRt = subGo.AddComponent<RectTransform>();
            subRt.anchorMin = new Vector2(0f, 1f);
            subRt.anchorMax = new Vector2(1f, 1f);
            subRt.pivot = new Vector2(0f, 1f);
            subRt.anchoredPosition = new Vector2(42f, -30f);
            subRt.sizeDelta = new Vector2(-46f, 20f);
            subRt.localScale = Vector3.one;
            var sub = subGo.AddComponent<Text>();
            sub.text = subtitle;
            if (f != null) sub.font = f;
            sub.fontSize = 13;
            sub.alignment = TextAnchor.UpperLeft;
            sub.horizontalOverflow = HorizontalWrapMode.Overflow;
            sub.verticalOverflow = VerticalWrapMode.Overflow;
            sub.color = new Color(1f, 0.72f, 0.90f, 0.98f);
            sub.raycastTarget = false;
            var subOut = subGo.AddComponent<Outline>();
            subOut.effectColor = new Color(0.14f, 0.06f, 0.20f, 0.90f);
            subOut.effectDistance = new Vector2(1.1f, -1.1f);
        }

        cmGraphic.canvasRenderer.SetAlpha(initialOn ? 1f : 0f);
        return tog;
    }

    private static void CreateLiveOptionLabel(Transform parent, RectTransform rootRt, RectTransform srcRt, Font f,
        string name, string text, int fontSize, float yOffset, bool underline, float underlineWidth)
    {
        if (srcRt == null) return;
        var srcImg = srcRt.GetComponent<Image>();
        if (srcImg != null) srcImg.enabled = false;
        var srcRaw = srcRt.GetComponent<RawImage>();
        if (srcRaw != null) srcRaw.enabled = false;

        Vector3 worldCenter = srcRt.TransformPoint(srcRt.rect.center);
        Vector3 localPos = rootRt.InverseTransformPoint(worldCenter);

        var lblGo = new GameObject("MiSide_Label_" + name);
        lblGo.layer = parent.gameObject.layer;
        lblGo.transform.SetParent(parent, false);
        var lblRt = lblGo.AddComponent<RectTransform>();
        lblRt.anchorMin = new Vector2(0.5f, 0.5f);
        lblRt.anchorMax = new Vector2(0.5f, 0.5f);
        lblRt.pivot = new Vector2(0.5f, 0.5f);
        lblRt.anchoredPosition = new Vector2(localPos.x, localPos.y + yOffset);
        lblRt.sizeDelta = new Vector2(220f, fontSize + 14f);
        lblRt.localScale = Vector3.one;

        var txt = lblGo.AddComponent<Text>();
        txt.text = text;
        if (f != null) txt.font = f;
        txt.fontSize = fontSize;
        txt.alignment = TextAnchor.MiddleCenter;
        txt.horizontalOverflow = HorizontalWrapMode.Overflow;
        txt.verticalOverflow = VerticalWrapMode.Overflow;
        txt.color = Color.white;
        txt.raycastTarget = false;
        var outline = lblGo.AddComponent<Outline>();
        outline.effectColor = new Color(0.14f, 0.06f, 0.20f, 0.90f);
        outline.effectDistance = new Vector2(1.4f, -1.4f);

        if (underline)
        {
            var ulGo = new GameObject("Underline");
            ulGo.layer = parent.gameObject.layer;
            ulGo.transform.SetParent(lblGo.transform, false);
            var ulRt = ulGo.AddComponent<RectTransform>();
            ulRt.anchorMin = new Vector2(0.5f, 0.5f);
            ulRt.anchorMax = new Vector2(0.5f, 0.5f);
            ulRt.pivot = new Vector2(0.5f, 0.5f);
            ulRt.anchoredPosition = new Vector2(0f, -(fontSize * 0.58f));
            ulRt.sizeDelta = new Vector2(underlineWidth, 2.2f);
            ulRt.localScale = Vector3.one;
            var ulImg = ulGo.AddComponent<Image>();
            ulImg.color = Color.white;
            ulImg.raycastTarget = false;
        }
    }

    // Re-layouts the Options left panel cleanly, synchronizes all 5 native checkboxes (20x20) +
    // labels (18pt MiSide font) + Options (25pt) + Graphics (21pt) + Quality (18pt),
    // and replaces the native Mittlinje dividers with crisp T-junction dividers (Image 3).
    private static void SyncLeftOptionCheckmarks(int activeHandle)
    {
        if (leftOptionsSynced || extraOptionsPanel == null || !extraOptionsPanel.activeInHierarchy) return;
        Transform canvasTr = extraOptionsPanel.transform.parent;
        var canvasRt = canvasTr != null ? canvasTr.GetComponent<RectTransform>() : null;
        if (canvasRt == null) return;
        float canvasSy = Mathf.Abs(canvasRt.lossyScale.y);
        if (canvasSy < 1e-5f) return;

        const float targetBoxCanvas = 20f;
        const int targetFontSize = 18;
        float targetWorldSize = targetBoxCanvas * canvasSy;

        var wantedRts = new HashSet<string>(StringComparer.Ordinal)
        {
            "OptionsText", "GraphicsText", "DifficultyText", "QualityText", "VolumeText",
            "ExtraLocksText", "LimpingOnOffText", "MusicText", "Image Effects", "VSync",
            "DiffEasyText", "DiffNormalText", "DiffHardText", "DiffExtremeText", "DiffPracticeText"
        };
        var toggleNames = new HashSet<string>(StringComparer.Ordinal)
        {
            "ToggleLimping", "ToggleMusicOnOff", "ToggleVSync"
        };

        var rts = Resources.FindObjectsOfTypeAll(Il2CppType.Of<RectTransform>());
        var foundRts = new Dictionary<string, RectTransform>(StringComparer.Ordinal);
        var dividerRts = new List<RectTransform>();
        if (rts != null)
        {
            for (int i = 0; i < rts.Length; i++)
            {
                var rt = rts[i]?.TryCast<RectTransform>();
                if (rt == null || rt.gameObject == null || rt.gameObject.scene.handle != activeHandle) continue;
                if (wantedRts.Contains(rt.name) && !foundRts.ContainsKey(rt.name))
                    foundRts[rt.name] = rt;
                else if (string.Equals(rt.name, "Mittlinje", StringComparison.Ordinal))
                    dividerRts.Add(rt);
            }
        }
        if (foundRts.Count == 0) return;

        // 1. Cleanly re-arrange the upper-left Options quadrant now that Extra locks lives in the right column:
        //    Row 1: Difficulty dropdown (left) + Difficulty description box (right)
        //    Row 2: Music (left, aligned under Difficulty) + Limping On/Off (right, aligned under Difficulty box)
        //    Row 3: Volume slider (centered horizontally between Music & Limping, cleanly above horizontal divider)
        if (foundRts.TryGetValue("DifficultyText", out var diffRt))
            diffRt.anchoredPosition = new Vector2(42f, 85f);

        string[] diffBoxNames = { "DiffEasyText", "DiffNormalText", "DiffHardText", "DiffExtremeText", "DiffPracticeText" };
        for (int i = 0; i < diffBoxNames.Length; i++)
        {
            if (foundRts.TryGetValue(diffBoxNames[i], out var dbRt))
                dbRt.anchoredPosition = new Vector2(440f, -65f);
        }

        // Keep ExtraLocksText GameObject active (MusicText & VolumeText are its children!),
        // hide only its visual image and its native ToggleExtraLocks hitbox.
        if (foundRts.TryGetValue("ExtraLocksText", out var extraRt))
        {
            extraRt.anchoredPosition = new Vector2(85f, -210f);
            var exImg = extraRt.GetComponent<Image>();
            if (exImg != null) exImg.enabled = false;
            var exRaw = extraRt.GetComponent<RawImage>();
            if (exRaw != null) exRaw.enabled = false;
        }
        if (nativeExtraLocksToggle != null)
        {
            var hideCg = nativeExtraLocksToggle.gameObject.GetComponent<CanvasGroup>()
                ?? nativeExtraLocksToggle.gameObject.AddComponent<CanvasGroup>();
            hideCg.alpha = 0f;
            hideCg.interactable = false;
            hideCg.blocksRaycasts = false;
        }
        if (foundRts.TryGetValue("MusicText", out var musicRt))
            musicRt.anchoredPosition = new Vector2(0f, 23.7f);
        if (foundRts.TryGetValue("LimpingOnOffText", out var limpRt))
            limpRt.anchoredPosition = new Vector2(405f, -210f);
        if (foundRts.TryGetValue("VolumeText", out var volRt))
            volRt.anchoredPosition = new Vector2(227.8f, -168.5f);
        // Hide "Image Effects" graphic while keeping its GameObject active (VSync is its child!)
        // and force Image Effects always enabled.
        if (foundRts.TryGetValue("Image Effects", out var ieHideRt))
        {
            var ieImg = ieHideRt.GetComponent<Image>();
            if (ieImg != null) ieImg.enabled = false;
            var ieRaw = ieHideRt.GetComponent<RawImage>();
            if (ieRaw != null) ieRaw.enabled = false;
        }
        if (foundRts.TryGetValue("VSync", out var vsyncRt))
            vsyncRt.anchoredPosition = new Vector2(85f, -0.2f);

        Canvas.ForceUpdateCanvases();

        // 2. Resize left-side Toggle Background boxes + Checkmark icons to exact 20x20 Canvas-space squares,
        //    and force ToggleImageEffects ON + hidden so Image Effects can never be disabled.
        int boxesSynced = 0;
        var toggles = Resources.FindObjectsOfTypeAll(Il2CppType.Of<Toggle>());
        if (toggles != null)
        {
            for (int i = 0; i < toggles.Length; i++)
            {
                var tog = toggles[i]?.TryCast<Toggle>();
                if (tog == null || tog.gameObject == null || tog.gameObject.scene.handle != activeHandle) continue;
                if (string.Equals(tog.name, "ToggleImageEffects", StringComparison.Ordinal))
                {
                    if (!tog.isOn) tog.isOn = true;
                    EnsureImageEffectsAlwaysEnabled();
                    var hideIeCg = tog.gameObject.GetComponent<CanvasGroup>()
                        ?? tog.gameObject.AddComponent<CanvasGroup>();
                    hideIeCg.alpha = 0f;
                    hideIeCg.interactable = false;
                    hideIeCg.blocksRaycasts = false;
                    continue;
                }
                if (!toggleNames.Contains(tog.name)) continue;
                var bgT = tog.transform.Find("Background");
                var bgRt = bgT != null ? bgT.GetComponent<RectTransform>() : null;
                if (bgRt == null) continue;
                float sx = Mathf.Abs(bgRt.lossyScale.x);
                float sy = Mathf.Abs(bgRt.lossyScale.y);
                if (sx < 1e-5f || sy < 1e-5f) continue;

                Vector3 worldCenter = bgRt.TransformPoint(bgRt.rect.center);
                bgRt.pivot = new Vector2(0.5f, 0.5f);
                bgRt.sizeDelta = new Vector2(targetWorldSize / sx, targetWorldSize / sy);
                bgRt.position = worldCenter + new Vector3(0f, -2.5f * canvasSy, 0f);

                var cmT = bgT.Find("Checkmark");
                var cmRt = cmT != null ? cmT.GetComponent<RectTransform>() : null;
                if (cmRt != null)
                {
                    cmRt.anchorMin = Vector2.zero;
                    cmRt.anchorMax = Vector2.one;
                    cmRt.offsetMin = Vector2.zero;
                    cmRt.offsetMax = Vector2.zero;
                    cmRt.localScale = Vector3.one;
                }
                boxesSynced++;
            }
        }

        // 3. Create overlay container behind dropdown menus (SetAsFirstSibling) for live labels + clean dividers.
        leftOptionLabelsRoot = new GameObject("MiSide_LeftOptionLabels");
        leftOptionLabelsRoot.layer = canvasTr.gameObject.layer;
        leftOptionLabelsRoot.transform.SetParent(canvasTr, false);
        leftOptionLabelsRoot.transform.SetAsFirstSibling();
        var rootRt = leftOptionLabelsRoot.AddComponent<RectTransform>();
        rootRt.anchorMin = Vector2.zero;
        rootRt.anchorMax = Vector2.one;
        rootRt.offsetMin = Vector2.zero;
        rootRt.offsetMax = Vector2.zero;
        rootRt.localScale = Vector3.one;

        // 4. Replace native Mittlinje dividers (leaving their transforms untouched so Graphics/Quality children stay put!)
        //    Vertical line: stretches tall from just below "Options" down near bottom (0.08..0.89).
        //    Horizontal line: spans left edge (0.02) and terminates flush at vertical line (0.50) -> clean T-junction!
        for (int i = 0; i < dividerRts.Count; i++)
        {
            var img = dividerRts[i].GetComponent<Image>();
            if (img != null) img.enabled = false;
            var raw = dividerRts[i].GetComponent<RawImage>();
            if (raw != null) raw.enabled = false;
        }
        var vLineGo = new GameObject("MiSide_DividerVertical");
        vLineGo.layer = canvasTr.gameObject.layer;
        vLineGo.transform.SetParent(leftOptionLabelsRoot.transform, false);
        var vRt = vLineGo.AddComponent<RectTransform>();
        vRt.anchorMin = new Vector2(0.50f, 0.08f);
        vRt.anchorMax = new Vector2(0.50f, 0.89f);
        vRt.pivot = new Vector2(0.5f, 0.5f);
        vRt.anchoredPosition = Vector2.zero;
        vRt.sizeDelta = new Vector2(2.0f, 0f);
        vRt.localScale = Vector3.one;
        var vImg = vLineGo.AddComponent<Image>();
        vImg.color = Color.white;
        vImg.raycastTarget = false;

        var hLineGo = new GameObject("MiSide_DividerHorizontal");
        hLineGo.layer = canvasTr.gameObject.layer;
        hLineGo.transform.SetParent(leftOptionLabelsRoot.transform, false);
        var hRt = hLineGo.AddComponent<RectTransform>();
        hRt.anchorMin = new Vector2(0.02f, 0.44f);
        hRt.anchorMax = new Vector2(0.50f, 0.44f);
        hRt.pivot = new Vector2(0.5f, 0.5f);
        hRt.anchoredPosition = Vector2.zero;
        hRt.sizeDelta = new Vector2(0f, 2.0f);
        hRt.localScale = Vector3.one;
        var hImg = hLineGo.AddComponent<Image>();
        hImg.color = Color.white;
        hImg.raycastTarget = false;

        // 5. Render crisp live MiSide Text labels at requested sizes:
        //    Options = 25pt (underlined), Graphics = 21pt (underlined), all Options captions = 18pt!
        Font f = MiSideFonts.UiFont ?? Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf") ?? Resources.GetBuiltinResource<Font>("Arial.ttf");
        if (foundRts.TryGetValue("OptionsText", out var optRt))
            CreateLiveOptionLabel(leftOptionLabelsRoot.transform, rootRt, optRt, f, "OptionsText", "Options", 25, 2f, true, 108f);
        if (foundRts.TryGetValue("GraphicsText", out var gfxRt))
            CreateLiveOptionLabel(leftOptionLabelsRoot.transform, rootRt, gfxRt, f, "GraphicsText", "Graphics", 21, 2f, true, 98f);
        if (foundRts.TryGetValue("DifficultyText", out var diffLblRt))
            CreateLiveOptionLabel(leftOptionLabelsRoot.transform, rootRt, diffLblRt, f, "DifficultyText", "Difficulty", targetFontSize, 4f, false, 0f);
        if (foundRts.TryGetValue("QualityText", out var qualLblRt))
            CreateLiveOptionLabel(leftOptionLabelsRoot.transform, rootRt, qualLblRt, f, "QualityText", "Quality", targetFontSize, 6f, false, 0f);
        if (foundRts.TryGetValue("VolumeText", out var volLblRt))
            CreateLiveOptionLabel(leftOptionLabelsRoot.transform, rootRt, volLblRt, f, "VolumeText", "Volume", targetFontSize, 4f, false, 0f);
        if (foundRts.TryGetValue("LimpingOnOffText", out var lpLblRt))
            CreateLiveOptionLabel(leftOptionLabelsRoot.transform, rootRt, lpLblRt, f, "LimpingOnOffText", "Limping On/Off", targetFontSize, 5f, false, 0f);
        if (foundRts.TryGetValue("MusicText", out var musLblRt))
            CreateLiveOptionLabel(leftOptionLabelsRoot.transform, rootRt, musLblRt, f, "MusicText", "Music", targetFontSize, 5f, false, 0f);
        if (foundRts.TryGetValue("VSync", out var vsLblRt))
            CreateLiveOptionLabel(leftOptionLabelsRoot.transform, rootRt, vsLblRt, f, "VSync", "VSync", targetFontSize, 5f, false, 0f);

        leftOptionsSynced = true;
        Log?.Invoke("Re-arranged Options layout, synced " + boxesSynced + " checkboxes (20x20), Options=25pt, Graphics=21pt, labels=18pt, and T-junction dividers.");
    }

    private static void ApplyPracticeToggleLock(Toggle tog, CanvasGroup group, string prefKey, ref bool lastVal, bool isPractice)
    {
        if (tog == null || group == null) return;
        if (isPractice)
        {
            if (tog.isOn)
            {
                tog.isOn = false;
                lastVal = false;
                PlayerPrefs.SetInt(prefKey, 0);
                PlayerPrefs.Save();
            }
            if (tog.interactable) tog.interactable = false;
            group.alpha = 0.70f;
            group.blocksRaycasts = false;
        }
        else
        {
            if (!tog.interactable) tog.interactable = true;
            group.alpha = 1.0f;
            group.blocksRaycasts = true;
        }
    }

    private static void UpdatePracticeSkillLock()
    {
        bool isPractice = PlayerPrefs.GetInt("DiffData", 0) == 4;
        ApplyPracticeToggleLock(togCitlaliSkill, citlaliSkillGroup, PrefCitlaliSkill, ref lastValSkill, isPractice);
        ApplyPracticeToggleLock(togCitlaliJump, citlaliJumpGroup, PrefCitlaliJump, ref lastValJump, isPractice);
    }

    private static void PollOptionsCheckmarks(int activeHandle)
    {
        if (extraOptionsPanel == null) return;
        SyncLeftOptionCheckmarks(activeHandle);
        UpdatePracticeSkillLock();
        bool changed = false;
        if (togFreakyHuTao != null && togFreakyHuTao.isOn != lastValFreaky)
        {
            lastValFreaky = togFreakyHuTao.isOn;
            PlayerPrefs.SetInt(Granny3Slendrina.PrefKey, lastValFreaky ? 1 : 0);
            Log?.Invoke("Option Freaky Hu Tao (Slendrina) = " + lastValFreaky);
            changed = true;
        }
        if (togOneDay != null && togOneDay.isOn != lastValOneDay)
        {
            lastValOneDay = togOneDay.isOn;
            PlayerPrefs.SetInt(PrefOneDay, lastValOneDay ? 1 : 0);
            Log?.Invoke("Option you have only one day = " + lastValOneDay);
            changed = true;
        }
        if (togCitlaliJump != null && togCitlaliJump.isOn != lastValJump)
        {
            lastValJump = togCitlaliJump.isOn;
            PlayerPrefs.SetInt(PrefCitlaliJump, lastValJump ? 1 : 0);
            Log?.Invoke("Option More Femboy Note = " + lastValJump);
            changed = true;
        }
        if (togExtraLocks != null && togExtraLocks.isOn != lastValExtraLocks)
        {
            lastValExtraLocks = togExtraLocks.isOn;
            if (nativeExtraLocksToggle != null && nativeExtraLocksToggle.isOn != lastValExtraLocks)
                nativeExtraLocksToggle.isOn = lastValExtraLocks;
            PlayerPrefs.SetInt(PrefExtraLocksCached, lastValExtraLocks ? 1 : 0);
            Log?.Invoke("Option Extra locks = " + lastValExtraLocks);
            changed = true;
        }
        else if (nativeExtraLocksToggle != null && nativeExtraLocksToggle.isOn != lastValExtraLocks)
        {
            lastValExtraLocks = nativeExtraLocksToggle.isOn;
            if (togExtraLocks != null && togExtraLocks.isOn != lastValExtraLocks)
                togExtraLocks.isOn = lastValExtraLocks;
            PlayerPrefs.SetInt(PrefExtraLocksCached, lastValExtraLocks ? 1 : 0);
            changed = true;
        }
        if (nativeExtraLocksToggle != null)
        {
            int curEx = nativeExtraLocksToggle.isOn ? 1 : 0;
            if (PlayerPrefs.GetInt(PrefExtraLocksCached, -1) != curEx)
            {
                PlayerPrefs.SetInt(PrefExtraLocksCached, curEx);
                changed = true;
            }
        }
        if (togCitlaliSkill != null && togCitlaliSkill.isOn != lastValSkill)
        {
            lastValSkill = togCitlaliSkill.isOn;
            PlayerPrefs.SetInt(PrefCitlaliSkill, lastValSkill ? 1 : 0);
            Log?.Invoke("Option Citlali can use her skill = " + lastValSkill);
            changed = true;
        }
        if (changed) PlayerPrefs.Save();
    }

    // ---- Checkmark.png replacement across Options/Menu ----
    private static void ApplyCheckmarkSprites(int activeHandle)
    {
        if (checkmarkSprite == null || checkmarkTex == null) return;
        int replaced = 0;

        var toggles = Resources.FindObjectsOfTypeAll(Il2CppType.Of<Toggle>());
        if (toggles != null)
        {
            for (int i = 0; i < toggles.Length; i++)
            {
                var tog = toggles[i]?.TryCast<Toggle>();
                if (tog == null || tog.gameObject == null || tog.gameObject.scene.handle != activeHandle) continue;
                var g = tog.graphic;
                if (g == null || !string.Equals(g.name, "Checkmark", StringComparison.Ordinal)) continue;
                if (ApplyCheckmarkGraphic(g)) replaced++;
            }
        }

        var images = Resources.FindObjectsOfTypeAll(Il2CppType.Of<Image>());
        if (images != null)
        {
            for (int i = 0; i < images.Length; i++)
            {
                var img = images[i]?.TryCast<Image>();
                if (img == null || img.gameObject == null || img.gameObject.scene.handle != activeHandle) continue;
                if (!string.Equals(img.name, "Checkmark", StringComparison.Ordinal)) continue;
                if (ApplyCheckmarkGraphic(img)) replaced++;
            }
        }

        var rawImages = Resources.FindObjectsOfTypeAll(Il2CppType.Of<RawImage>());
        if (rawImages != null)
        {
            for (int i = 0; i < rawImages.Length; i++)
            {
                var raw = rawImages[i]?.TryCast<RawImage>();
                if (raw == null || raw.gameObject == null || raw.gameObject.scene.handle != activeHandle) continue;
                if (!string.Equals(raw.name, "Checkmark", StringComparison.Ordinal)) continue;
                if (ApplyCheckmarkGraphic(raw)) replaced++;
            }
        }

        if (replaced > 0)
            Log?.Invoke("Replaced " + replaced + " Options/Menu Checkmark icons with Checkmark.png.");
    }

    private static bool ApplyCheckmarkGraphic(Graphic graphic)
    {
        int id = graphic.GetInstanceID();
        bool firstTime = ReplacedCheckmarkIds.Add(id);
        var img = graphic.TryCast<Image>();
        if (img != null)
        {
            if (img.sprite != checkmarkSprite) img.sprite = checkmarkSprite;
            img.preserveAspect = true;
        }
        else
        {
            var raw = graphic.TryCast<RawImage>();
            if (raw != null && raw.texture != checkmarkTex) raw.texture = checkmarkTex;
        }
        if (graphic.color != Color.white) graphic.color = Color.white;
        return firstTime;
    }

    // ---- Shared gameplay Canvas discovery & UI construction ----
    private static Transform FindGameplayCanvasParent(int activeHandle)
    {
        if (nativeObjectRing == null)
        {
            var pickup = Fast.Find<PickUp>();
            if (pickup != null && pickup.mittenRing != null)
                nativeObjectRing = pickup.mittenRing;
        }
        if (nativeObjectRing == null)
        {
            var rts = Resources.FindObjectsOfTypeAll(Il2CppType.Of<RectTransform>());
            if (rts != null)
            {
                for (int i = 0; i < rts.Length; i++)
                {
                    var rt = rts[i]?.TryCast<RectTransform>();
                    if (rt == null || rt.gameObject == null || rt.gameObject.scene.handle != activeHandle) continue;
                    if (string.Equals(rt.name, "See_ObjectRing", StringComparison.Ordinal))
                    {
                        nativeObjectRing = rt.gameObject;
                        break;
                    }
                }
            }
        }
        return nativeObjectRing != null ? nativeObjectRing.transform.parent : null;
    }

    private static void EnsureGameplayOverlayUI(int activeHandle)
    {
        if (!EnsureLoaded()) return;
        Transform canvasParent = FindGameplayCanvasParent(activeHandle);
        if (canvasParent == null) return;

        // 1. PC Monitor (E) + "Check out my channel.png"
        if (promptRingGo == null && nativeObjectRing != null)
        {
            promptRingGo = UnityEngine.Object.Instantiate(nativeObjectRing, canvasParent, false);
            promptRingGo.name = "MiSide_MonitorPromptRing";
            foreach (var g in promptRingGo.GetComponentsInChildren<Graphic>(true))
                if (g != null) g.raycastTarget = false;
            promptRingGo.SetActive(false);
        }
        if (promptTextGo == null && channelTextTex != null)
        {
            promptTextGo = new GameObject("MiSide_MonitorPromptText");
            promptTextGo.layer = canvasParent.gameObject.layer;
            promptTextGo.transform.SetParent(canvasParent, false);
            var textRt = promptTextGo.AddComponent<RectTransform>();
            textRt.anchorMin = new Vector2(0.5f, 0.5f);
            textRt.anchorMax = new Vector2(0.5f, 0.5f);
            textRt.pivot = new Vector2(0.5f, 0.5f);
            textRt.anchoredPosition = new Vector2(0f, -152f);
            float h = 34.0f;
            float w = h * ((float)channelTextTex.width / Mathf.Max(1f, (float)channelTextTex.height));
            textRt.sizeDelta = new Vector2(w, h);
            textRt.localScale = Vector3.one;
            var rawImg = promptTextGo.AddComponent<RawImage>();
            rawImg.texture = channelTextTex;
            rawImg.color = Color.white;
            rawImg.raycastTarget = false;
            promptTextGo.SetActive(false);
        }

        // 2. Citlali skill / Pillow bottom caption ("Citlali knows where you are") aligned with bottom caption stack
        if (skillCaptionGo == null && skillCaptionTex != null)
        {
            skillCaptionGo = new GameObject("MiSide_CitlaliKnowsCaption");
            skillCaptionGo.layer = canvasParent.gameObject.layer;
            skillCaptionGo.transform.SetParent(canvasParent, false);
            skillCaptionRt = skillCaptionGo.AddComponent<RectTransform>();
            skillCaptionRt.anchorMin = new Vector2(0.5f, 0.5f);
            skillCaptionRt.anchorMax = new Vector2(0.5f, 0.5f);
            skillCaptionRt.pivot = new Vector2(0.5f, 0.5f);
            skillCaptionRt.anchoredPosition = new Vector2(0f, -152f);
            float h = 30f;
            float w = h * ((float)skillCaptionTex.width / Mathf.Max(1f, (float)skillCaptionTex.height));
            skillCaptionRt.sizeDelta = new Vector2(w, h);
            skillCaptionRt.localScale = Vector3.one;
            skillCaptionImg = skillCaptionGo.AddComponent<RawImage>();
            skillCaptionImg.texture = skillCaptionTex;
            skillCaptionImg.color = new Color(1f, 1f, 1f, 0f);
            skillCaptionImg.raycastTarget = false;
            skillCaptionGo.SetActive(false);
        }

        // 3. Top-right Itzpapa icon (Image 2 blue box): uses anchoredPosition from top-right corner
        // so the 1.0s ease-in slide from outside the right edge is 100% smooth and unmistakable.
        if (itzpapaGo == null && itzpapaTex != null)
        {
            itzpapaGo = new GameObject("MiSide_ItzpapaIndicator");
            itzpapaGo.layer = canvasParent.gameObject.layer;
            itzpapaGo.transform.SetParent(canvasParent, false);
            itzpapaRt = itzpapaGo.AddComponent<RectTransform>();
            itzpapaRt.anchorMin = new Vector2(1f, 1f);
            itzpapaRt.anchorMax = new Vector2(1f, 1f);
            itzpapaRt.pivot = new Vector2(1f, 1f);
            var canvasRt = canvasParent.GetComponent<RectTransform>();
            float canvasH = (canvasRt != null && canvasRt.rect.height > 100f) ? canvasRt.rect.height : 450f;
            float itzH = canvasH * 0.28f;
            itzpapaWidth = itzH * ((float)itzpapaTex.width / Mathf.Max(1f, (float)itzpapaTex.height));
            itzpapaRt.sizeDelta = new Vector2(itzpapaWidth, itzH);
            itzpapaRt.anchoredPosition = new Vector2(itzpapaWidth + 8f, -canvasH * 0.18f);
            itzpapaRt.localScale = Vector3.one;
            itzpapaImg = itzpapaGo.AddComponent<RawImage>();
            itzpapaImg.texture = itzpapaTex;
            itzpapaImg.color = new Color(1f, 1f, 1f, 0f);
            itzpapaImg.raycastTarget = false;
            itzpapaGo.SetActive(false);
        }

        // 4. Bottom-center Book unlock notification (5 seconds):
        //    "It seems like some cabinets or drawers have been unlocked"
        if (bookUnlockNotifyGo == null)
        {
            bookUnlockNotifyGo = new GameObject("MiSide_BookUnlockNotification");
            bookUnlockNotifyGo.layer = canvasParent.gameObject.layer;
            bookUnlockNotifyGo.transform.SetParent(canvasParent, false);
            var nRt = bookUnlockNotifyGo.AddComponent<RectTransform>();
            nRt.anchorMin = new Vector2(0.5f, 0.5f);
            nRt.anchorMax = new Vector2(0.5f, 0.5f);
            nRt.pivot = new Vector2(0.5f, 0.5f);
            nRt.anchoredPosition = new Vector2(0f, -152f);
            nRt.sizeDelta = new Vector2(720f, 34f);
            nRt.localScale = Vector3.one;

            Font f = MiSideFonts.UiFont ?? Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf") ?? Resources.GetBuiltinResource<Font>("Arial.ttf");
            var txt = bookUnlockNotifyGo.AddComponent<Text>();
            txt.font = f;
            txt.fontSize = 21;
            txt.alignment = TextAnchor.MiddleCenter;
            txt.horizontalOverflow = HorizontalWrapMode.Overflow;
            txt.verticalOverflow = VerticalWrapMode.Overflow;
            txt.color = Color.white;
            txt.text = "It seems like some cabinets or drawers have been unlocked";
            txt.raycastTarget = false;

            var outline = bookUnlockNotifyGo.AddComponent<Outline>();
            outline.effectColor = new Color(0.16f, 0.05f, 0.24f, 0.92f);
            outline.effectDistance = new Vector2(1.4f, -1.4f);

            bookUnlockNotifyGroup = bookUnlockNotifyGo.AddComponent<CanvasGroup>();
            bookUnlockNotifyGroup.alpha = 0f;
            bookUnlockNotifyGroup.blocksRaycasts = false;
            bookUnlockNotifyGroup.interactable = false;
            bookUnlockNotifyGo.SetActive(false);
        }

        // 5. Fallback bottom-center held-item name caption (for items Granny has no native caption for, e.g. Vase / Note)
        if (heldItemCaptionGo == null)
        {
            heldItemCaptionGo = new GameObject("MiSide_HeldItemCaption");
            heldItemCaptionGo.layer = canvasParent.gameObject.layer;
            heldItemCaptionGo.transform.SetParent(canvasParent, false);
            var hRt = heldItemCaptionGo.AddComponent<RectTransform>();
            hRt.anchorMin = new Vector2(0.5f, 0.5f);
            hRt.anchorMax = new Vector2(0.5f, 0.5f);
            hRt.pivot = new Vector2(0.5f, 0.5f);
            hRt.anchoredPosition = new Vector2(0f, BottomCaptionBaseY);
            hRt.sizeDelta = new Vector2(640f, BottomCaptionTargetH);
            hRt.localScale = Vector3.one;

            Font f = MiSideFonts.UiFont ?? Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf") ?? Resources.GetBuiltinResource<Font>("Arial.ttf");
            heldItemCaptionText = heldItemCaptionGo.AddComponent<Text>();
            heldItemCaptionText.font = f;
            heldItemCaptionText.fontSize = 22;
            heldItemCaptionText.alignment = TextAnchor.MiddleCenter;
            heldItemCaptionText.horizontalOverflow = HorizontalWrapMode.Overflow;
            heldItemCaptionText.verticalOverflow = VerticalWrapMode.Overflow;
            heldItemCaptionText.color = Color.white;
            heldItemCaptionText.text = "";
            heldItemCaptionText.raycastTarget = false;

            var hOut = heldItemCaptionGo.AddComponent<Outline>();
            hOut.effectColor = new Color(0.14f, 0.06f, 0.20f, 0.92f);
            hOut.effectDistance = new Vector2(1.4f, -1.4f);

            heldItemCaptionGroup = heldItemCaptionGo.AddComponent<CanvasGroup>();
            heldItemCaptionGroup.alpha = 0f;
            heldItemCaptionGroup.blocksRaycasts = false;
            heldItemCaptionGroup.interactable = false;
            heldItemCaptionGo.SetActive(false);
            RegisterTrackedBottomCaption(hRt);
        }
    }

    private static bool IsAnyNativeObjectTextVisible()
    {
        if (objectsTextsRoot == null)
        {
            var go = GameObject.Find("AllaTexter/Objects Texts");
            if (go != null) objectsTextsRoot = go.transform;
        }
        if (objectsTextsRoot == null) return false;
        for (int i = 0; i < objectsTextsRoot.childCount; i++)
        {
            var ch = objectsTextsRoot.GetChild(i);
            if (ch != null && ch.gameObject.activeInHierarchy) return true;
        }
        return false;
    }

    private static void UpdateHeldItemFallbackCaption()
    {
        if (heldItemCaptionGo == null || heldItemCaptionText == null || heldItemCaptionGroup == null) return;
        if (handHoldRoot == null)
        {
            var go = GameObject.Find("HandHoldObjects");
            if (go != null) handHoldRoot = go.transform;
        }

        string activeHand = null;
        string displayName = null;
        if (handHoldRoot != null)
        {
            for (int i = 0; i < handHoldRoot.childCount; i++)
            {
                var ch = handHoldRoot.GetChild(i);
                if (ch == null || !ch.gameObject.activeInHierarchy) continue;
                if (HandItemDisplayNames.TryGetValue(ch.name, out var label))
                {
                    activeHand = ch.name;
                    displayName = label;
                    break;
                }
            }
        }

        if (!string.Equals(activeHand, lastHeldHandName, StringComparison.Ordinal))
        {
            lastHeldHandName = activeHand;
            if (!string.IsNullOrEmpty(displayName))
            {
                pendingHeldDisplayName = displayName;
                heldCaptionWaitTimer = 0.09f; // Wait 90ms to see if Granny's own Objects Texts caption appears
            }
            else
            {
                pendingHeldDisplayName = null;
                heldCaptionWaitTimer = 0f;
                heldCaptionShowTimer = Mathf.Min(heldCaptionShowTimer, 0.20f);
            }
        }

        float dt = Time.timeScale > 0.01f ? Time.deltaTime : 0f;
        if (heldCaptionWaitTimer > 0f)
        {
            if (IsAnyNativeObjectTextVisible())
            {
                // Granny already displayed a native item caption -> cancel fallback so zero duplicate!
                pendingHeldDisplayName = null;
                heldCaptionWaitTimer = 0f;
            }
            else
            {
                heldCaptionWaitTimer -= dt;
                if (heldCaptionWaitTimer <= 0f && !string.IsNullOrEmpty(pendingHeldDisplayName))
                {
                    heldItemCaptionText.text = pendingHeldDisplayName;
                    heldCaptionShowTimer = HeldCaptionDuration;
                    pendingHeldDisplayName = null;
                }
            }
        }

        if (heldCaptionShowTimer > 0f)
        {
            if (IsAnyNativeObjectTextVisible())
            {
                heldCaptionShowTimer = 0f;
            }
            else
            {
                heldCaptionShowTimer = Mathf.Max(0f, heldCaptionShowTimer - dt);
                float elapsed = HeldCaptionDuration - heldCaptionShowTimer;
                float a = elapsed < 0.18f ? Mathf.Clamp01(elapsed / 0.18f)
                    : (heldCaptionShowTimer < 0.40f ? Mathf.Clamp01(heldCaptionShowTimer / 0.40f) : 1f);
                a = a * a * (3f - 2f * a);
                if (!heldItemCaptionGo.activeSelf) heldItemCaptionGo.SetActive(true);
                heldItemCaptionGroup.alpha = a;
            }
        }

        if (heldCaptionShowTimer <= 0f && heldItemCaptionGo.activeSelf)
        {
            heldItemCaptionGroup.alpha = 0f;
            heldItemCaptionGo.SetActive(false);
        }
    }

    internal static void ShowBookUnlockNotification()
    {
        bookUnlockNotifyTimer = BookUnlockNotifyDuration;
        Log?.Invoke("Showing 5s Book unlock notification.");
    }

    private static void UpdateBookUnlockNotification()
    {
        if (bookUnlockNotifyGo == null || bookUnlockNotifyGroup == null) return;
        if (bookUnlockNotifyTimer <= 0f)
        {
            if (bookUnlockNotifyGo.activeSelf) bookUnlockNotifyGo.SetActive(false);
            return;
        }
        if (Time.timeScale > 0.01f)
            bookUnlockNotifyTimer = Mathf.Max(0f, bookUnlockNotifyTimer - Time.deltaTime);

        float elapsed = BookUnlockNotifyDuration - bookUnlockNotifyTimer;
        float alpha;
        if (elapsed < 0.30f)
            alpha = Mathf.Clamp01(elapsed / 0.30f);
        else if (bookUnlockNotifyTimer < 0.55f)
            alpha = Mathf.Clamp01(bookUnlockNotifyTimer / 0.55f);
        else
            alpha = 1f;

        alpha = alpha * alpha * (3f - 2f * alpha);
        if (alpha > 0.004f)
        {
            if (!bookUnlockNotifyGo.activeSelf) bookUnlockNotifyGo.SetActive(true);
            bookUnlockNotifyGroup.alpha = alpha;
        }
        else if (bookUnlockNotifyGo.activeSelf)
        {
            bookUnlockNotifyGroup.alpha = 0f;
            bookUnlockNotifyGo.SetActive(false);
        }
    }

    private static void SetInteractPromptActive(bool showRing, bool showChannelText)
    {
        monitorPromptVisible = showRing && showChannelText;
        if (promptRingGo != null && promptRingGo.activeSelf != showRing) promptRingGo.SetActive(showRing);
        if (promptTextGo != null && promptTextGo.activeSelf != showChannelText) promptTextGo.SetActive(showChannelText);
    }

    private static void SetMonitorPromptActive(bool active)
    {
        SetInteractPromptActive(active, active);
    }

    private static Camera FindGameplayCamera()
    {
        var main = Camera.main;
        if (main != null && main.enabled && main.gameObject.activeInHierarchy) return main;
        foreach (var cam in Camera.allCameras)
            if (cam != null && cam.enabled && cam.gameObject.activeInHierarchy && cam.name == "Camera")
                return cam;
        return null;
    }

    private static bool IsLookingAtPlayerMonitor()
    {
        var monCol = MiSideEnvironment.PlayerMonitorInteractCollider;
        if (monCol == null || !monCol.enabled || !monCol.gameObject.activeInHierarchy) return false;
        if (Time.timeScale <= 0.01f || Cursor.visible || CitlaliAnimExtras.IsHitCameraActive) return false;
        if (nativeObjectRing != null && nativeObjectRing.activeInHierarchy) return false;

        var cam = FindGameplayCamera();
        if (cam == null) return false;

        Vector3 origin = cam.transform.position;
        Vector3 dir = cam.transform.forward;
        var hits = Physics.RaycastAll(origin, dir, MonitorInteractMaxDist, -1, QueryTriggerInteraction.Collide);
        if (hits == null || hits.Length == 0) return false;

        float monDist = float.MaxValue;
        float blockerDist = float.MaxValue;
        for (int i = 0; i < hits.Length; i++)
        {
            var col = hits[i].collider;
            if (col == null) continue;
            float d = hits[i].distance;
            if (col == monCol)
            {
                if (d < monDist) monDist = d;
                continue;
            }
            if (col.isTrigger) continue;
            string nm = col.name;
            if (nm == "Player" || nm == "MiSide_PlayerGamingDesk_Col_4" || col.transform.IsChildOf(cam.transform.root))
                continue;
            if (d < blockerDist) blockerDist = d;
        }
        return monDist <= MonitorInteractMaxDist && monDist < blockerDist + 0.15f;
    }

    private static bool IsLookingAtWalkthroughWardrobe()
    {
        var colL = MiSideEnvironment.MidWardrobeDoorLCollider;
        var colR = MiSideEnvironment.MidWardrobeDoorRCollider;
        if (colL == null && colR == null) return false;
        if (Time.timeScale <= 0.01f || Cursor.visible || CitlaliAnimExtras.IsHitCameraActive) return false;
        if (nativeObjectRing != null && nativeObjectRing.activeInHierarchy) return false;

        var cam = FindGameplayCamera();
        if (cam == null) return false;

        const float maxDist = 5.5f;
        var hits = Physics.RaycastAll(cam.transform.position, cam.transform.forward, maxDist, -1, QueryTriggerInteraction.Ignore);
        if (hits == null || hits.Length == 0) return false;

        float doorDist = float.MaxValue;
        float blockerDist = float.MaxValue;
        for (int i = 0; i < hits.Length; i++)
        {
            var col = hits[i].collider;
            if (col == null) continue;
            float d = hits[i].distance;
            if (col == colL || col == colR)
            {
                if (d < doorDist) doorDist = d;
                continue;
            }
            if (col.isTrigger) continue;
            if (col.name == "Player" || col.transform.IsChildOf(cam.transform.root)) continue;
            if (d < blockerDist) blockerDist = d;
        }
        return doorDist <= maxDist && doorDist < blockerDist + 0.08f;
    }

    private static int FindLookedDeskDrawer()
    {
        if (Time.timeScale <= 0.01f || Cursor.visible || CitlaliAnimExtras.IsHitCameraActive) return -1;
        if (nativeObjectRing != null && nativeObjectRing.activeInHierarchy) return -1;

        var cam = FindGameplayCamera();
        if (cam == null) return -1;

        const float maxDist = 5.5f;
        var hits = Physics.RaycastAll(cam.transform.position, cam.transform.forward, maxDist, -1, QueryTriggerInteraction.Ignore);
        if (hits == null || hits.Length == 0) return -1;

        int bestDrawer = -1;
        float drawerDist = float.MaxValue;
        float blockerDist = float.MaxValue;
        for (int i = 0; i < hits.Length; i++)
        {
            var col = hits[i].collider;
            if (col == null) continue;
            float d = hits[i].distance;
            int idx = MiSideEnvironment.FindDeskDrawerIndex(col);
            if (idx >= 0)
            {
                if (d < drawerDist) { drawerDist = d; bestDrawer = idx; }
                continue;
            }
            if (col.isTrigger) continue;
            if (col.name == "Player" || col.transform.IsChildOf(cam.transform.root)) continue;
            if (d < blockerDist) blockerDist = d;
        }
        return (bestDrawer >= 0 && drawerDist <= maxDist && drawerDist < blockerDist + 0.08f) ? bestDrawer : -1;
    }

    private static int FindLookedBathCabinetDoor()
    {
        if (Time.timeScale <= 0.01f || Cursor.visible || CitlaliAnimExtras.IsHitCameraActive) return -1;
        if (nativeObjectRing != null && nativeObjectRing.activeInHierarchy) return -1;

        var cam = FindGameplayCamera();
        if (cam == null) return -1;

        const float maxDist = 5.2f;
        var hits = Physics.RaycastAll(cam.transform.position, cam.transform.forward, maxDist, -1, QueryTriggerInteraction.Ignore);
        if (hits == null || hits.Length == 0) return -1;

        int bestDoor = -1;
        float doorDist = float.MaxValue;
        float blockerDist = float.MaxValue;
        for (int i = 0; i < hits.Length; i++)
        {
            var col = hits[i].collider;
            if (col == null) continue;
            float d = hits[i].distance;
            int idx = MiSideEnvironment.FindBathCabinetDoorIndex(col);
            if (idx >= 0)
            {
                if (d < doorDist) { doorDist = d; bestDoor = idx; }
                continue;
            }
            if (col.isTrigger) continue;
            if (col.name == "Player" || col.transform.IsChildOf(cam.transform.root)) continue;
            if (d < blockerDist) blockerDist = d;
        }
        return (bestDoor >= 0 && doorDist <= maxDist && doorDist < blockerDist + 0.08f) ? bestDoor : -1;
    }

    private static int FindLookedKitchenDoor()
    {
        if (Time.timeScale <= 0.01f || Cursor.visible || CitlaliAnimExtras.IsHitCameraActive) return -1;
        if (nativeObjectRing != null && nativeObjectRing.activeInHierarchy) return -1;

        var cam = FindGameplayCamera();
        if (cam == null) return -1;

        const float maxDist = 5.4f;
        var hits = Physics.RaycastAll(cam.transform.position, cam.transform.forward, maxDist, -1, QueryTriggerInteraction.Ignore);
        if (hits == null || hits.Length == 0) return -1;

        int bestDoor = -1;
        float doorDist = float.MaxValue;
        float blockerDist = float.MaxValue;
        for (int i = 0; i < hits.Length; i++)
        {
            var col = hits[i].collider;
            if (col == null) continue;
            float d = hits[i].distance;
            int idx = MiSideEnvironment.FindKitchenDoorIndex(col);
            if (idx >= 0)
            {
                if (d < doorDist) { doorDist = d; bestDoor = idx; }
                continue;
            }
            if (col.isTrigger) continue;
            if (col.name == "Player" || col.transform.IsChildOf(cam.transform.root)) continue;
            if (d < blockerDist) blockerDist = d;
        }
        return (bestDoor >= 0 && doorDist <= maxDist && doorDist < blockerDist + 0.08f) ? bestDoor : -1;
    }

    private static int FindLookedCrazyBasementDoor()
    {
        if (Time.timeScale <= 0.01f || Cursor.visible || CitlaliAnimExtras.IsHitCameraActive) return -1;
        if (nativeObjectRing != null && nativeObjectRing.activeInHierarchy) return -1;

        var cam = FindGameplayCamera();
        if (cam == null) return -1;

        const float maxDist = 5.4f;
        var hits = Physics.RaycastAll(cam.transform.position, cam.transform.forward, maxDist, -1, QueryTriggerInteraction.Ignore);
        if (hits == null || hits.Length == 0) return -1;

        int bestDoor = -1;
        float doorDist = float.MaxValue;
        float blockerDist = float.MaxValue;
        for (int i = 0; i < hits.Length; i++)
        {
            var col = hits[i].collider;
            if (col == null) continue;
            float d = hits[i].distance;
            int idx = MiSideEnvironment.FindCrazyBasementDoorIndex(col);
            if (idx >= 0)
            {
                if (d < doorDist) { doorDist = d; bestDoor = idx; }
                continue;
            }
            if (col.isTrigger) continue;
            if (col.name == "Player" || col.transform.IsChildOf(cam.transform.root)) continue;
            if (d < blockerDist) blockerDist = d;
        }
        return (bestDoor >= 0 && doorDist <= maxDist && doorDist < blockerDist + 0.08f) ? bestDoor : -1;
    }

    private static MiSideEnvironment.KitchenCutAction FindLookedKitchenCutAction()
    {
        if (Time.timeScale <= 0.01f || Cursor.visible || CitlaliAnimExtras.IsHitCameraActive) return MiSideEnvironment.KitchenCutAction.None;
        if (nativeObjectRing != null && nativeObjectRing.activeInHierarchy) return MiSideEnvironment.KitchenCutAction.None;

        var cam = FindGameplayCamera();
        if (cam == null) return MiSideEnvironment.KitchenCutAction.None;

        const float maxDist = 5.2f;
        var hits = Physics.RaycastAll(cam.transform.position, cam.transform.forward, maxDist, -1, QueryTriggerInteraction.Ignore);
        if (hits == null || hits.Length == 0) return MiSideEnvironment.KitchenCutAction.None;

        var bestAction = MiSideEnvironment.KitchenCutAction.None;
        float actDist = float.MaxValue;
        float blockerDist = float.MaxValue;
        for (int i = 0; i < hits.Length; i++)
        {
            var col = hits[i].collider;
            if (col == null) continue;
            float d = hits[i].distance;
            var act = MiSideEnvironment.EvaluateKitchenCutCollider(col);
            if (act != MiSideEnvironment.KitchenCutAction.None)
            {
                if (d < actDist) { actDist = d; bestAction = act; }
                continue;
            }
            if (col.isTrigger) continue;
            if (col.name == "Player" || col.transform.IsChildOf(cam.transform.root)) continue;
            if (d < blockerDist) blockerDist = d;
        }
        return (bestAction != MiSideEnvironment.KitchenCutAction.None && actDist <= maxDist && actDist < blockerDist + 0.12f)
            ? bestAction : MiSideEnvironment.KitchenCutAction.None;
    }

    // ---- Citlali Tracking Skill (50-90s random interval, 10s duration) + Heartbeat-Synced HUD ----
    private static float SampleHeartbeatBeat(EnemyAIGranny ai)
    {
        float sampleTime = Time.time;
        if (ai != null && ai.teddyMusicHolder != null)
        {
            if (cachedTeddyAudio == null)
                cachedTeddyAudio = ai.teddyMusicHolder.GetComponent<AudioSource>();
            if (cachedTeddyAudio != null && cachedTeddyAudio.isPlaying)
                sampleTime = cachedTeddyAudio.time;
        }
        if (heartbeatEnv != null && heartbeatEnv.Length > 0 && heartbeatDur > 0.1f)
        {
            float wrapped = Mathf.Repeat(sampleTime, heartbeatDur);
            float fIdx = wrapped * heartbeatFps;
            int i0 = Mathf.Clamp((int)fIdx, 0, heartbeatEnv.Length - 1);
            int i1 = (i0 + 1) % heartbeatEnv.Length;
            float frac = fIdx - i0;
            return Mathf.Lerp(heartbeatEnv[i0], heartbeatEnv[i1], frac);
        }
        // Fallback lub-dub cadence
        float phase = Mathf.Repeat(sampleTime, 1.05f);
        float p1 = Mathf.Exp(-Mathf.Pow((phase - 0.10f) / 0.06f, 2f));
        float p2 = Mathf.Exp(-Mathf.Pow((phase - 0.44f) / 0.06f, 2f));
        return Mathf.Clamp01(Mathf.Max(p1 * 0.9f, p2));
    }

    private static void UpdateCitlaliSkillAndHUD()
    {
        bool isPractice = PlayerPrefs.GetInt("DiffData", 0) == 4;
        var starter = Fast.Find<startNewDay>();
        var ai = Fast.Find<EnemyAIGranny>();
        var inv = Fast.Find<InventoryController>();
        var ed = Fast.Find<endDay>();

        if (starter != null && Mathf.Abs(starter.daysCounter - lastSkillDays) > 0.1f)
        {
            lastSkillDays = starter.daysCounter;
            dayStartedAwake = false;
            skillActive = false;
            skillHeartbeatFading = false;
            skillRemaining = 0f;
            skillCooldown = UnityEngine.Random.Range(50f, 90f);
        }

        // Pause cleanly when game is paused (Time.timeScale == 0) WITHOUT cancelling the 10s skill or hiding HUD!
        if (Time.timeScale <= 0.01f) return;

        bool inBedCutscene = starter == null || (starter.playerInBed != null && starter.playerInBed.activeInHierarchy);
        if (!inBedCutscene && starter.Player != null && starter.Player.activeInHierarchy)
            dayStartedAwake = true;

        // Note: when hiding under a bed or in a closet, Granny deactivates starter.Player while keeping
        // the player alive & in-game! Keep skill & HUD active during hiding; stop on caught/death/bed-intro
        // OR whenever Citlali is knocked out (shotgun, tranquilizer dart, car, sauna, freeze), resetting & pausing
        // the skill cooldown from scratch until she wakes up!
        var fps = (starter != null && starter.Player != null) ? starter.Player.GetComponent<FirstPersonController_Egen>() : null;
        bool caughtOrEnding = (fps != null && (fps.playerCaught || fps.ragdollIsHere)) ||
            (ed != null && ed.enDayStart) || CitlaliAnimExtras.IsHitCameraActive;
        bool citlaliKnockedOut = ai == null || !ai.enabled || !ai.gameObject.activeInHierarchy ||
            ai.ragdollSpawn || ai.hitByGun || ai.hitByArrow || ai.hitByCar || ai.bastuKilled || ai.freeze;
        bool inNormalPlay = !isPractice && dayStartedAwake && !inBedCutscene && !caughtOrEnding && !citlaliKnockedOut;

        bool realHasTeddy = inv != null && inv.haveteddy;

        // Manage Citlali's 10s skill timer (random 50..90s cooldown) when checkmark is ON
        if (!inNormalPlay || !IsCitlaliSkillEnabled)
        {
            if (skillActive)
            {
                skillActive = false;
                skillRemaining = 0f;
                if (ai != null) ai.playerHaveTeddy = realHasTeddy;
                if (!realHasTeddy) skillHeartbeatFading = true;
            }
            if (!inNormalPlay) skillCooldown = -1f;
        }
        else
        {
            float dt = Time.deltaTime;
            if (skillCooldown < 0f)
                skillCooldown = UnityEngine.Random.Range(50f, 90f);

            if (skillActive)
            {
                skillRemaining -= dt;
                if (ai != null && !ai.playerHaveTeddy) ai.playerHaveTeddy = true;
                if (skillRemaining <= 0f)
                {
                    skillActive = false;
                    skillRemaining = 0f;
                    skillCooldown = UnityEngine.Random.Range(50f, 90f);
                    if (ai != null) ai.playerHaveTeddy = realHasTeddy;
                    if (!realHasTeddy) skillHeartbeatFading = true;
                    Log?.Invoke("Citlali skill ended after full 10s; next activation in " + skillCooldown.ToString("F1") + "s.");
                }
            }
            else
            {
                skillCooldown -= dt;
                if (skillCooldown <= 0f)
                {
                    skillActive = true;
                    skillHeartbeatFading = false;
                    skillRemaining = 10f;
                    if (ai != null) ai.playerHaveTeddy = true;
                    Log?.Invoke("Citlali activated her skill (she knows where you are) for 10s!");
                }
            }
        }

        // Visual indicators activate BOTH during Citlali's 10s skill AND while holding Pillow (realHasTeddy)!
        bool trackingNow = inNormalPlay && (realHasTeddy || skillActive);
        float udt = Time.deltaTime;

        // Clean 0.5s heartbeat fade-out when Citlali's 10s skill ends (so it never lingers 7 extra seconds!)
        if (realHasTeddy || skillActive)
        {
            skillHeartbeatFading = false;
        }
        else if (skillHeartbeatFading)
        {
            if (ai != null && ai.teddyMusicHolder != null)
            {
                if (cachedTeddyAudio == null)
                    cachedTeddyAudio = ai.teddyMusicHolder.GetComponent<AudioSource>();
                var fade = ai.teddyMusicHolder.GetComponent<fadeUpDownTeddyMusic>();
                if (fade != null)
                {
                    fade.startFade = false;
                    fade.musicOn = false;
                    fade.startMusic = false;
                    fade.stopMusic = false;
                    fade.volume = Mathf.MoveTowards(fade.volume, 0f, udt * 1.6f);
                }
                if (cachedTeddyAudio != null && cachedTeddyAudio.isPlaying)
                {
                    float nextVol = Mathf.MoveTowards(cachedTeddyAudio.volume, 0f, udt * 1.6f);
                    cachedTeddyAudio.volume = nextVol;
                    if (fade != null && fade.volume > nextVol) fade.volume = nextVol;
                    if (nextVol <= 0.005f)
                    {
                        cachedTeddyAudio.volume = 0f;
                        if (fade != null) fade.volume = 0f;
                        cachedTeddyAudio.Stop();
                        skillHeartbeatFading = false;
                    }
                }
                else
                {
                    if (fade != null) fade.volume = 0f;
                    skillHeartbeatFading = false;
                }
            }
            else
            {
                skillHeartbeatFading = false;
            }
        }

        if (trackingNow && !trackingWasActive)
        {
            // Fresh trigger -> restart Itzpapa's 1.0s cubic ease-in slide from outside right edge
            itzpapaSlideElapsed = 0f;
        }
        trackingWasActive = trackingNow;

        // 1. Bottom "Citlali knows where you are" caption (pulses with HeartBeatLoop, stays full 10s, smooth 0.5s fade-out)
        if (skillCaptionGo != null && skillCaptionImg != null && skillCaptionRt != null)
        {
            float beat = SampleHeartbeatBeat(ai);
            if (trackingNow)
                captionAlpha = Mathf.MoveTowards(captionAlpha, 1f, udt * 4f);
            else
                captionAlpha = Mathf.MoveTowards(captionAlpha, 0f, udt / 0.5f); // 0.5s fade-out

            if (captionAlpha > 0.004f)
            {
                if (!skillCaptionGo.activeSelf) skillCaptionGo.SetActive(true);
                float smoothCap = captionAlpha * captionAlpha * (3f - 2f * captionAlpha);
                float pulseScale = 1f + beat * 0.14f;
                float pulseAlpha = smoothCap * (0.78f + beat * 0.22f);
                skillCaptionRt.localScale = new Vector3(pulseScale, pulseScale, 1f);
                skillCaptionImg.color = new Color(1f, 1f, 1f, pulseAlpha);
            }
            else if (skillCaptionGo.activeSelf)
            {
                skillCaptionGo.SetActive(false);
            }
        }

        // 2. Top-right Itzpapa icon: silky 1.0s Ease-In-Out cubic slide from outside right edge,
        //    and smooth 0.5s Ease-In-Out fade + subtle glide on exit.
        if (itzpapaGo != null && itzpapaImg != null && itzpapaRt != null)
        {
            var canvasRt = itzpapaRt.parent != null ? itzpapaRt.parent.GetComponent<RectTransform>() : null;
            float canvasH = (canvasRt != null && canvasRt.rect.height > 100f) ? canvasRt.rect.height : 450f;
            float targetY = -canvasH * 0.18f;
            float targetX = -14f;
            float startX = itzpapaWidth + 8f; // completely off-screen right

            if (trackingNow)
            {
                itzpapaSlideElapsed = Mathf.Min(1f, itzpapaSlideElapsed + udt);
                float t = Mathf.Clamp01(itzpapaSlideElapsed / 1.0f);
                // Smooth cubic Ease-In-Out S-curve: gentle acceleration in, velvety zero-velocity settle at targetX
                float easeInOut = t < 0.5f
                    ? 4f * t * t * t
                    : 1f - Mathf.Pow(-2f * t + 2f, 3f) * 0.5f;
                float curX = Mathf.Lerp(startX, targetX, easeInOut);
                float fadeInT = Mathf.Clamp01(itzpapaSlideElapsed / 0.28f);
                itzpapaAlpha = fadeInT * fadeInT * (3f - 2f * fadeInT);
                itzpapaRt.anchoredPosition = new Vector2(curX, targetY);
                if (!itzpapaGo.activeSelf) itzpapaGo.SetActive(true);
                itzpapaImg.color = new Color(1f, 1f, 1f, itzpapaAlpha);
            }
            else
            {
                itzpapaAlpha = Mathf.MoveTowards(itzpapaAlpha, 0f, udt / 0.5f); // 0.5s fade-out
                if (itzpapaAlpha > 0.004f)
                {
                    float aSmooth = itzpapaAlpha * itzpapaAlpha * (3f - 2f * itzpapaAlpha);
                    float exitX = Mathf.Lerp(targetX + 36f, targetX, aSmooth);
                    itzpapaRt.anchoredPosition = new Vector2(exitX, targetY);
                    if (!itzpapaGo.activeSelf) itzpapaGo.SetActive(true);
                    itzpapaImg.color = new Color(1f, 1f, 1f, aSmooth);
                }
                else
                {
                    if (itzpapaGo.activeSelf) itzpapaGo.SetActive(false);
                    itzpapaSlideElapsed = 0f;
                    itzpapaRt.anchoredPosition = new Vector2(startX, targetY);
                }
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
        if (!scene.IsValid() || !scene.isLoaded) return;

        if (scene.name == "Menu")
        {
            PollOptionsCheckmarks(scene.handle);
            SetMonitorPromptActive(false);
            return;
        }
        if (scene.name != "Scene")
        {
            SetMonitorPromptActive(false);
            return;
        }

        TickPauseMenuSliders();
        EnsureGameplayOverlayUI(scene.handle);
        UpdateCitlaliSkillAndHUD();
        MiSideEnvironment.TickMomAndBookUnlock();
        UpdateBookUnlockNotification();
        UpdateHeldItemFallbackCaption();
        MiSideEnvironment.TickWalkthroughWardrobe();
        MiSideEnvironment.TickDeskDrawers();
        MiSideEnvironment.TickBathCabinetDoors();
        MiSideEnvironment.TickKitchenDoors();
        MiSideEnvironment.TickCrazyBasementDoors();
        MiSideEnvironment.TickKitchenBooks();
        MiSideEnvironment.TickLampStartupStability();
        var gameplayCam = FindGameplayCamera();
        MiSideEnvironment.TickKitchenKnifeSystem(gameplayCam);
        MiSideCooking.Tick(gameplayCam);
        MiSideWineCup.Tick(gameplayCam);
        MiSideLivingRoomTV.Tick(gameplayCam);
        MiSideArcheryTarget.Tick(gameplayCam);
        MiSideFemboyTrap.Tick();
        MiSideDoorBarricade.Tick();
        TickConsumedCrossbowDarts();

        bool lookingMonitor = IsLookingAtPlayerMonitor();
        bool lookingWardrobe = !lookingMonitor && IsLookingAtWalkthroughWardrobe();
        var lookedCooking = (!lookingMonitor && !lookingWardrobe) ? MiSideCooking.FindLookedAction(gameplayCam) : MiSideCooking.CookingAction.None;
        var lookedWine = (!lookingMonitor && !lookingWardrobe && lookedCooking == MiSideCooking.CookingAction.None) ? MiSideWineCup.FindLookedAction(gameplayCam) : MiSideWineCup.WineAction.None;
        bool lookedTvRemote = !lookingMonitor && !lookingWardrobe && lookedCooking == MiSideCooking.CookingAction.None && lookedWine == MiSideWineCup.WineAction.None && MiSideLivingRoomTV.FindLookedAction(gameplayCam);
        var lookedBarricade = (!lookingMonitor && !lookingWardrobe && lookedCooking == MiSideCooking.CookingAction.None && lookedWine == MiSideWineCup.WineAction.None && !lookedTvRemote) ? MiSideDoorBarricade.FindLookedAction(gameplayCam) : MiSideDoorBarricade.BarricadeAction.None;
        var lookedCutAction = (!lookingMonitor && !lookingWardrobe && lookedCooking == MiSideCooking.CookingAction.None && lookedWine == MiSideWineCup.WineAction.None && !lookedTvRemote) ? FindLookedKitchenCutAction() : MiSideEnvironment.KitchenCutAction.None;
        int lookedDrawer = (!lookingMonitor && !lookingWardrobe && lookedCooking == MiSideCooking.CookingAction.None && lookedWine == MiSideWineCup.WineAction.None && !lookedTvRemote && lookedCutAction == MiSideEnvironment.KitchenCutAction.None) ? FindLookedDeskDrawer() : -1;
        int lookedBathDoor = (!lookingMonitor && !lookingWardrobe && lookedCooking == MiSideCooking.CookingAction.None && lookedWine == MiSideWineCup.WineAction.None && !lookedTvRemote && lookedCutAction == MiSideEnvironment.KitchenCutAction.None && lookedDrawer < 0) ? FindLookedBathCabinetDoor() : -1;
        int lookedKitchenDoor = (!lookingMonitor && !lookingWardrobe && lookedCooking == MiSideCooking.CookingAction.None && lookedWine == MiSideWineCup.WineAction.None && !lookedTvRemote && lookedCutAction == MiSideEnvironment.KitchenCutAction.None && lookedDrawer < 0 && lookedBathDoor < 0) ? FindLookedKitchenDoor() : -1;
        int lookedBasementDoor = (!lookingMonitor && !lookingWardrobe && lookedCooking == MiSideCooking.CookingAction.None && lookedWine == MiSideWineCup.WineAction.None && !lookedTvRemote && lookedCutAction == MiSideEnvironment.KitchenCutAction.None && lookedDrawer < 0 && lookedBathDoor < 0 && lookedKitchenDoor < 0) ? FindLookedCrazyBasementDoor() : -1;
        SetInteractPromptActive(lookingMonitor || lookingWardrobe || lookedCooking != MiSideCooking.CookingAction.None || lookedWine != MiSideWineCup.WineAction.None || lookedTvRemote || lookedCutAction != MiSideEnvironment.KitchenCutAction.None || lookedDrawer >= 0 || lookedBathDoor >= 0 || lookedKitchenDoor >= 0 || lookedBasementDoor >= 0, lookingMonitor);

        // Wooden Stick door barricade uses F so E remains 100% free for opening/closing doors!
        if (lookedBarricade != MiSideDoorBarricade.BarricadeAction.None && Input.GetKeyDown(KeyCode.F))
        {
            MiSideDoorBarricade.ExecuteAction(lookedBarricade, gameplayCam);
        }

        if (lookingMonitor && Input.GetKeyDown(KeyCode.E) && Time.unscaledTime - lastOpenUrlAt >= OpenUrlCooldown)
        {
            lastOpenUrlAt = Time.unscaledTime;
            Application.OpenURL(ChannelUrl);
            Log?.Invoke("Opened YouTube channel URL via PC monitor (E): " + ChannelUrl);
        }
        else if (lookingWardrobe && Input.GetKeyDown(KeyCode.E))
        {
            MiSideEnvironment.ToggleMidWalkthroughWardrobe();
        }
        else if (lookedCooking != MiSideCooking.CookingAction.None && Input.GetKeyDown(KeyCode.E))
        {
            MiSideCooking.ExecuteAction(lookedCooking, gameplayCam);
        }
        else if (lookedWine != MiSideWineCup.WineAction.None && Input.GetKeyDown(KeyCode.E))
        {
            MiSideWineCup.ExecuteAction(lookedWine, gameplayCam);
        }
        else if (lookedTvRemote && Input.GetKeyDown(KeyCode.E))
        {
            MiSideLivingRoomTV.ExecutePickup(gameplayCam);
        }
        else if (lookedCutAction != MiSideEnvironment.KitchenCutAction.None && Input.GetKeyDown(KeyCode.E))
        {
            MiSideEnvironment.ExecuteKitchenCutAction(lookedCutAction, gameplayCam);
        }
        else if (lookedDrawer >= 0 && Input.GetKeyDown(KeyCode.E))
        {
            MiSideEnvironment.ToggleDeskDrawer(lookedDrawer);
        }
        else if (lookedBathDoor >= 0 && Input.GetKeyDown(KeyCode.E))
        {
            MiSideEnvironment.ToggleBathCabinetDoor(lookedBathDoor);
        }
        else if (lookedKitchenDoor >= 0 && Input.GetKeyDown(KeyCode.E))
        {
            MiSideEnvironment.ToggleKitchenDoor(lookedKitchenDoor);
        }
        else if (lookedBasementDoor >= 0 && Input.GetKeyDown(KeyCode.E))
        {
            MiSideEnvironment.ToggleCrazyBasementDoor(lookedBasementDoor);
        }
    }

    // ---- Enlarged Pause Menu (4 volume sliders: Volume, Music, Sounds, Citlali + uniform font sizes) ----
    private static Text CreatePauseLabel(Transform parent, Font f, string name, string text, int fontSize, float yTop, TextAnchor align, float xLeft = 0f, bool underline = false)
    {
        var go = new GameObject(name);
        go.layer = parent.gameObject.layer;
        go.transform.SetParent(parent, false);
        var rt = go.AddComponent<RectTransform>();
        rt.anchorMin = new Vector2(0f, 1f);
        rt.anchorMax = new Vector2(1f, 1f);
        rt.pivot = new Vector2(0.5f, 1f);
        rt.anchoredPosition = new Vector2(xLeft, yTop);
        rt.sizeDelta = new Vector2(xLeft != 0f ? -Mathf.Abs(xLeft) * 2f : 0f, fontSize + 8f);
        rt.localScale = Vector3.one;

        var txt = go.AddComponent<Text>();
        txt.text = text;
        if (f != null) txt.font = f;
        txt.fontSize = fontSize;
        txt.alignment = align;
        txt.horizontalOverflow = HorizontalWrapMode.Overflow;
        txt.verticalOverflow = VerticalWrapMode.Overflow;
        txt.color = Color.white;
        txt.raycastTarget = false;

        var outl = go.AddComponent<Outline>();
        outl.effectColor = new Color(0.14f, 0.06f, 0.20f, 0.92f);
        outl.effectDistance = new Vector2(1.2f, -1.2f);

        if (underline)
        {
            var ul = new GameObject("Underline");
            ul.layer = go.layer;
            ul.transform.SetParent(go.transform, false);
            var urt = ul.AddComponent<RectTransform>();
            urt.anchorMin = new Vector2(0.5f, 0f);
            urt.anchorMax = new Vector2(0.5f, 0f);
            urt.pivot = new Vector2(0.5f, 0.5f);
            urt.anchoredPosition = new Vector2(0f, 2f);
            urt.sizeDelta = new Vector2(text.Length * (fontSize * 0.58f), 1.6f);
            urt.localScale = Vector3.one;
            var uimg = ul.AddComponent<Image>();
            uimg.color = Color.white;
            uimg.raycastTarget = false;
        }
        return txt;
    }

    // Safe IL2CPP recursive helpers (avoids Unity 6 VerificationException on generic Component.GetComponentInChildren<T>(bool))
    private static T FindComponentInTree<T>(Transform root) where T : UnityEngine.Object
    {
        if (root == null) return null;
        var comp = root.GetComponent(Il2CppType.Of<T>());
        if (comp != null)
        {
            var cast = comp.TryCast<T>();
            if (cast != null) return cast;
        }
        for (int i = 0; i < root.childCount; i++)
        {
            var found = FindComponentInTree<T>(root.GetChild(i));
            if (found != null) return found;
        }
        return null;
    }

    private static void DestroyComponentsInTree<T>(Transform root) where T : UnityEngine.Object
    {
        if (root == null) return;
        var comps = root.GetComponents(Il2CppType.Of<T>());
        if (comps != null)
        {
            for (int i = 0; i < comps.Length; i++)
                if (comps[i] != null) UnityEngine.Object.Destroy(comps[i]);
        }
        for (int i = 0; i < root.childCount; i++)
            DestroyComponentsInTree<T>(root.GetChild(i));
    }

    private static void HideChildGraphics(Transform root)
    {
        if (root == null) return;
        for (int i = 0; i < root.childCount; i++)
        {
            var ch = root.GetChild(i);
            if (ch == null) continue;
            var raw = ch.GetComponent(Il2CppType.Of<RawImage>())?.TryCast<RawImage>();
            if (raw != null) raw.enabled = false;
            var img = ch.GetComponent(Il2CppType.Of<Image>())?.TryCast<Image>();
            if (img != null) img.enabled = false;
            var txt = ch.GetComponent(Il2CppType.Of<Text>())?.TryCast<Text>();
            if (txt != null) txt.enabled = false;
            ch.gameObject.SetActive(false);
        }
    }

    private static void HideNativePauseButton(RectTransform btnRt)
    {
        if (btnRt == null) return;
        HideChildGraphics(btnRt);
        var raw = btnRt.GetComponent(Il2CppType.Of<RawImage>())?.TryCast<RawImage>();
        if (raw != null) { raw.enabled = false; raw.raycastTarget = false; }
        var img = btnRt.GetComponent(Il2CppType.Of<Image>())?.TryCast<Image>();
        if (img != null) { img.enabled = false; img.raycastTarget = false; }
        btnRt.anchorMin = new Vector2(0.5f, 0f);
        btnRt.anchorMax = new Vector2(0.5f, 0f);
        btnRt.anchoredPosition = new Vector2(0f, -9999f);
        btnRt.sizeDelta = Vector2.zero;
        btnRt.localScale = Vector3.zero;
    }

    private static void CreateAchievementsStylePauseButton(Transform parent, Font f, string name, string label, Vector2 pos, Vector2 size, Color normalCol, Color hoverCol, int fontSize, Button nativeTargetBtn)
    {
        var btnGo = new GameObject(name);
        btnGo.layer = parent.gameObject.layer;
        btnGo.transform.SetParent(parent, false);
        var btnRt = btnGo.AddComponent<RectTransform>();
        btnRt.anchorMin = new Vector2(0.5f, 0f);
        btnRt.anchorMax = new Vector2(0.5f, 0f);
        btnRt.pivot = new Vector2(0.5f, 0.5f);
        btnRt.anchoredPosition = pos;
        btnRt.sizeDelta = size;
        btnRt.localScale = Vector3.one;

        var borderImg = btnGo.AddComponent<Image>();
        borderImg.color = new Color(0.95f, 0.85f, 1.00f, 0.88f);
        borderImg.raycastTarget = false;

        var fillGo = new GameObject("Fill");
        fillGo.layer = btnGo.layer;
        fillGo.transform.SetParent(btnGo.transform, false);
        var frt = fillGo.AddComponent<RectTransform>();
        frt.anchorMin = Vector2.zero;
        frt.anchorMax = Vector2.one;
        frt.offsetMin = new Vector2(1.5f, 1.5f);
        frt.offsetMax = new Vector2(-1.5f, -1.5f);
        frt.localScale = Vector3.one;
        var fimg = fillGo.AddComponent<Image>();
        fimg.color = Color.white;
        fimg.raycastTarget = true;

        var lblGo = new GameObject("Label");
        lblGo.layer = btnGo.layer;
        lblGo.transform.SetParent(fillGo.transform, false);
        var lrt = lblGo.AddComponent<RectTransform>();
        lrt.anchorMin = Vector2.zero;
        lrt.anchorMax = Vector2.one;
        lrt.offsetMin = Vector2.zero;
        lrt.offsetMax = Vector2.zero;
        lrt.localScale = Vector3.one;
        var txt = lblGo.AddComponent<Text>();
        txt.text = label;
        if (f != null) txt.font = f;
        txt.fontSize = fontSize;
        txt.alignment = TextAnchor.MiddleCenter;
        txt.horizontalOverflow = HorizontalWrapMode.Overflow;
        txt.verticalOverflow = VerticalWrapMode.Overflow;
        txt.color = Color.white;
        txt.raycastTarget = false;
        var outl = lblGo.AddComponent<Outline>();
        outl.effectColor = new Color(0.14f, 0.06f, 0.20f, 0.92f);
        outl.effectDistance = new Vector2(1.1f, -1.1f);

        var btn = btnGo.AddComponent<Button>();
        btn.transition = Selectable.Transition.ColorTint;
        btn.targetGraphic = fimg;
        var cb = btn.colors;
        cb.normalColor = normalCol;
        cb.highlightedColor = hoverCol;
        cb.pressedColor = new Color(0.90f, 0.44f, 1.00f, 1.00f);
        cb.selectedColor = normalCol;
        btn.colors = cb;

        if (nativeTargetBtn != null)
        {
            btn.onClick.AddListener(DelegateSupport.ConvertDelegate<UnityAction>(new Action(() =>
            {
                if (nativeTargetBtn != null && nativeTargetBtn.onClick != null)
                    nativeTargetBtn.onClick.Invoke();
            })));
        }
    }

    private static Slider ClonePauseSlider(Slider template, Transform parent, string name, float yCenter, float initialVal)
    {
        var go = UnityEngine.Object.Instantiate(template.gameObject, parent, false);
        go.name = name;
        DestroyComponentsInTree<InGameVolume>(go.transform);
        var rt = go.GetComponent<RectTransform>();
        if (rt != null)
        {
            rt.anchorMin = new Vector2(0.5f, 1f);
            rt.anchorMax = new Vector2(0.5f, 1f);
            rt.pivot = new Vector2(0.5f, 0.5f);
            rt.anchoredPosition = new Vector2(0f, yCenter);
            rt.sizeDelta = new Vector2(204f, 16f);
            rt.localScale = new Vector3(1.0f, 0.72f, 1f);
        }
        var sl = go.GetComponent(Il2CppType.Of<Slider>())?.TryCast<Slider>();
        if (sl != null)
        {
            sl.minValue = 0f;
            sl.maxValue = 1f;
            sl.wholeNumbers = false;
            sl.value = Mathf.Clamp01(initialVal);
        }
        go.SetActive(true);
        return sl;
    }

    private static void SetupPauseMenu(int activeHandle)
    {
        if (pauseMenuBuilt) return;
        RectTransform pauseRt = null;
        var allRts = Resources.FindObjectsOfTypeAll(Il2CppType.Of<RectTransform>());
        if (allRts != null)
        {
            for (int i = 0; i < allRts.Length; i++)
            {
                var rt = allRts[i]?.TryCast<RectTransform>();
                if (rt == null || rt.gameObject == null || rt.gameObject.scene.handle != activeHandle) continue;
                if (string.Equals(rt.name, "InGameOptionMenu", StringComparison.Ordinal))
                {
                    pauseRt = rt;
                    break;
                }
            }
        }
        if (pauseRt == null) return;

        // Locate native interactive widgets BEFORE hiding old uneven baked labels
        Slider volSlider = null;
        Slider mouseSlider = null;
        RectTransform mainMenuBtnRt = null;
        RectTransform resumeBtnRt = null;
        var toHide = new List<GameObject>();

        for (int i = 0; i < pauseRt.childCount; i++)
        {
            var ch = pauseRt.GetChild(i);
            if (ch == null) continue;
            string nm = ch.name;
            if (nm == "VolumeText")
            {
                volSlider = FindComponentInTree<Slider>(ch);
                toHide.Add(ch.gameObject);
            }
            else if (nm == "MouseSensitivityText")
            {
                mouseSlider = FindComponentInTree<Slider>(ch);
                toHide.Add(ch.gameObject);
            }
            else if (nm == "OptionsText" || nm == "ControlsText" || nm == "MusicText" || nm == "ToggleMusicOnOff")
            {
                toHide.Add(ch.gameObject);
            }
            else if (nm == "MainMenuButton")
            {
                mainMenuBtnRt = ch.GetComponent<RectTransform>();
            }
            else if (nm == "ResumeButton")
            {
                resumeBtnRt = ch.GetComponent<RectTransform>();
            }
        }
        if (volSlider == null) return;

        // Hide Granny's blurry stretched black background on InGameOptionMenu and reset to clean 1:1 scale!
        var origBgRaw = pauseRt.GetComponent(Il2CppType.Of<RawImage>())?.TryCast<RawImage>();
        if (origBgRaw != null) origBgRaw.enabled = false;
        var origBgImg = pauseRt.GetComponent(Il2CppType.Of<Image>())?.TryCast<Image>();
        if (origBgImg != null) origBgImg.enabled = false;

        pauseRt.anchoredPosition = Vector2.zero;
        pauseRt.sizeDelta = new Vector2(280f, 412f);
        pauseRt.localScale = Vector3.one;

        // Exact same card background & lavender border style as MiSide_AchievementsPanel!
        var cardGo = new GameObject("MiSide_PauseCard");
        cardGo.layer = pauseRt.gameObject.layer;
        cardGo.transform.SetParent(pauseRt, false);
        var cardRt = cardGo.AddComponent<RectTransform>();
        cardRt.anchorMin = Vector2.zero;
        cardRt.anchorMax = Vector2.one;
        cardRt.offsetMin = Vector2.zero;
        cardRt.offsetMax = Vector2.zero;
        cardRt.localScale = Vector3.one;
        var borderImg = cardGo.AddComponent<Image>();
        borderImg.color = new Color(0.95f, 0.85f, 1.00f, 0.95f);
        borderImg.raycastTarget = true;

        var innerGo = new GameObject("MiSide_PauseInner");
        innerGo.layer = pauseRt.gameObject.layer;
        innerGo.transform.SetParent(cardGo.transform, false);
        var innerRt = innerGo.AddComponent<RectTransform>();
        innerRt.anchorMin = Vector2.zero;
        innerRt.anchorMax = Vector2.one;
        innerRt.offsetMin = new Vector2(2.5f, 2.5f);
        innerRt.offsetMax = new Vector2(-2.5f, -2.5f);
        innerRt.localScale = Vector3.one;
        var innerImg = innerGo.AddComponent<Image>();
        innerImg.color = new Color(0.09f, 0.05f, 0.14f, 0.95f);
        innerImg.raycastTarget = false;

        // Reparent real native sliders into our clean 1:1 card BEFORE hiding old parents
        volSlider.transform.SetParent(innerRt, false);
        var volRt = volSlider.GetComponent<RectTransform>();
        if (volRt != null)
        {
            volRt.anchorMin = new Vector2(0.5f, 1f);
            volRt.anchorMax = new Vector2(0.5f, 1f);
            volRt.pivot = new Vector2(0.5f, 0.5f);
            volRt.anchoredPosition = new Vector2(0f, -64f);
            volRt.sizeDelta = new Vector2(204f, 16f);
            volRt.localScale = new Vector3(1.0f, 0.72f, 1f);
        }

        if (mouseSlider != null)
        {
            mouseSlider.transform.SetParent(innerRt, false);
            var mRt = mouseSlider.GetComponent<RectTransform>();
            if (mRt != null)
            {
                mRt.anchorMin = new Vector2(0.5f, 1f);
                mRt.anchorMax = new Vector2(0.5f, 1f);
                mRt.pivot = new Vector2(0.5f, 0.5f);
                mRt.anchoredPosition = new Vector2(0f, -208f);
                mRt.sizeDelta = new Vector2(204f, 16f);
                mRt.localScale = new Vector3(1.0f, 0.72f, 1f);
            }
        }

        // Hide old baked uneven labels + remove Music checkbox completely
        for (int i = 0; i < toHide.Count; i++)
            if (toHide[i] != null) toHide[i].SetActive(false);

        // Build 3 new independent volume sliders (Music, Sounds, Citlali) with generous label clearance!
        pauseMusicSlider = ClonePauseSlider(volSlider, innerRt, "MiSide_MusicSlider", -100f, MiSideMusic.MusicVolume);
        pauseSfxSlider = ClonePauseSlider(volSlider, innerRt, "MiSide_SfxSlider", -136f, MiSideMusic.SfxVolume);
        pauseCitlaliSlider = ClonePauseSlider(volSlider, innerRt, "MiSide_CitlaliSlider", -172f, MiSideMusic.CitlaliVolume);

        // Uniform crisp typography: Options & Controls = 18pt (larger headers); ALL other text = 11pt!
        Font f = MiSideFonts.UiFont ?? Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf") ?? Resources.GetBuiltinResource<Font>("Arial.ttf");
        const int headerSize = 18;
        const int bodySize = 11;

        CreatePauseLabel(innerRt, f, "MiSide_Hdr_Options", "Options", headerSize, -10f, TextAnchor.MiddleCenter, 0f, true);
        CreatePauseLabel(innerRt, f, "MiSide_Lbl_Volume", "Volume", bodySize, -42f, TextAnchor.MiddleCenter);
        CreatePauseLabel(innerRt, f, "MiSide_Lbl_Music", "Music", bodySize, -78f, TextAnchor.MiddleCenter);
        CreatePauseLabel(innerRt, f, "MiSide_Lbl_Sounds", "Sounds", bodySize, -114f, TextAnchor.MiddleCenter);
        CreatePauseLabel(innerRt, f, "MiSide_Lbl_Citlali", "Citlali", bodySize, -150f, TextAnchor.MiddleCenter);
        CreatePauseLabel(innerRt, f, "MiSide_Lbl_MouseSens", "Mouse sensitivity", bodySize, -186f, TextAnchor.MiddleCenter);

        // Achievements-style subtle lavender divider between Options & Controls
        var divGo = new GameObject("MiSide_PauseDivider");
        divGo.layer = pauseRt.gameObject.layer;
        divGo.transform.SetParent(innerRt, false);
        var divRt = divGo.AddComponent<RectTransform>();
        divRt.anchorMin = new Vector2(0f, 1f);
        divRt.anchorMax = new Vector2(1f, 1f);
        divRt.pivot = new Vector2(0.5f, 1f);
        divRt.anchoredPosition = new Vector2(0f, -224f);
        divRt.sizeDelta = new Vector2(-32f, 1.5f);
        divRt.localScale = Vector3.one;
        var divImg = divGo.AddComponent<Image>();
        divImg.color = new Color(0.90f, 0.60f, 1.00f, 0.55f);
        divImg.raycastTarget = false;

        CreatePauseLabel(innerRt, f, "MiSide_Hdr_Controls", "Controls", headerSize, -232f, TextAnchor.MiddleCenter, 0f, true);
        string[] ctrlLines =
        {
            "(W, A, S, D) = Move",
            "(E) = Pick up / Interact",
            "(Space) = Drop",
            "(F) = Remove beartraps / Use",
            "(C or Ctrl) = Crouch",
            "(Left Mouse button) = Shoot"
        };
        for (int i = 0; i < ctrlLines.Length; i++)
            CreatePauseLabel(innerRt, f, "MiSide_Lbl_Ctrl_" + i, ctrlLines[i], bodySize, -262f - i * 16.5f, TextAnchor.MiddleLeft, 22f);

        // Hide native MainMenuButton / ResumeButton visuals (whose Granny hover scripts stretched them outside the card)
        // and replace with clean Achievements-style buttons that forward directly to native Button.onClick!
        Button nativeMainMenuBtn = mainMenuBtnRt != null ? mainMenuBtnRt.GetComponent(Il2CppType.Of<Button>())?.TryCast<Button>() : null;
        Button nativeResumeBtn = resumeBtnRt != null ? resumeBtnRt.GetComponent(Il2CppType.Of<Button>())?.TryCast<Button>() : null;
        HideNativePauseButton(mainMenuBtnRt);
        HideNativePauseButton(resumeBtnRt);

        CreateAchievementsStylePauseButton(innerRt, f, "MiSide_PauseMainMenuBtn", "MAIN MENU",
            new Vector2(-65f, 24f), new Vector2(116f, 28f),
            new Color(0.28f, 0.10f, 0.24f, 0.95f),
            new Color(0.45f, 0.16f, 0.36f, 1.00f),
            bodySize, nativeMainMenuBtn);

        CreateAchievementsStylePauseButton(innerRt, f, "MiSide_PauseResumeBtn", "RESUME",
            new Vector2(65f, 24f), new Vector2(116f, 28f),
            new Color(0.18f, 0.12f, 0.28f, 0.95f),
            new Color(0.30f, 0.20f, 0.46f, 1.00f),
            bodySize, nativeResumeBtn);

        pauseMenuBuilt = true;
        Log?.Invoke("Rebuilt Achievements-styled Pause Menu (280x412) with 4 volume sliders, clear Mouse sensitivity gap, and clean bottom buttons.");
    }

    private static void TickPauseMenuSliders()
    {
        if (!pauseMenuBuilt) return;
        if (pauseMusicSlider != null && pauseMusicSlider.gameObject.activeInHierarchy)
            MiSideMusic.MusicVolume = pauseMusicSlider.value;
        if (pauseSfxSlider != null && pauseSfxSlider.gameObject.activeInHierarchy)
            MiSideMusic.SfxVolume = pauseSfxSlider.value;
        if (pauseCitlaliSlider != null && pauseCitlaliSlider.gameObject.activeInHierarchy)
            MiSideMusic.CitlaliVolume = pauseCitlaliSlider.value;
    }

    private static bool IsUnderAncestor(Transform tf, string ancestorName)
    {
        Transform cur = tf;
        for (int d = 0; cur != null && d < 12; d++)
        {
            if (string.Equals(cur.name, ancestorName, StringComparison.Ordinal))
                return true;
            cur = cur.parent;
        }
        return false;
    }

    // ---- Unify ALL bottom/status HUD captions in Scene to MiSide font, uniform size (h = 34), and base y = -152,
    //      plus automatic downward vertical stacking whenever 2 or more captions are displayed simultaneously ----
    private const float BottomCaptionTargetH = 34.0f;
    private const float BottomCaptionBaseY = -152.0f;
    private const float BottomCaptionStepY = 36.0f;

    private static bool IsExcludedNativeHudCaption(string nm)
    {
        if (string.IsNullOrEmpty(nm)) return true;
        if (nm.IndexOf("Ring", StringComparison.OrdinalIgnoreCase) >= 0 ||
            nm.IndexOf("Prick", StringComparison.OrdinalIgnoreCase) >= 0 ||
            nm.IndexOf("Button", StringComparison.OrdinalIgnoreCase) >= 0 ||
            nm.IndexOf("Fuel", StringComparison.OrdinalIgnoreCase) >= 0) return true;
        if (nm.IndexOf("SpaceToDrop", StringComparison.OrdinalIgnoreCase) >= 0 ||
            nm.IndexOf("DropText", StringComparison.OrdinalIgnoreCase) >= 0) return true;
        if (nm.IndexOf("Fade", StringComparison.OrdinalIgnoreCase) >= 0 ||
            nm.IndexOf("Blood", StringComparison.OrdinalIgnoreCase) >= 0 ||
            nm.IndexOf("Day", StringComparison.OrdinalIgnoreCase) >= 0 ||
            nm.IndexOf("GameOver", StringComparison.OrdinalIgnoreCase) >= 0 ||
            nm.IndexOf("TheEnd", StringComparison.OrdinalIgnoreCase) >= 0 ||
            nm.IndexOf("RemoveBeartrap", StringComparison.OrdinalIgnoreCase) >= 0 ||
            nm.IndexOf("ShootText", StringComparison.OrdinalIgnoreCase) >= 0 ||
            nm.IndexOf("Placeplanka", StringComparison.OrdinalIgnoreCase) >= 0 ||
            nm.IndexOf("VevaBrunn", StringComparison.OrdinalIgnoreCase) >= 0 ||
            nm.IndexOf("UseText", StringComparison.OrdinalIgnoreCase) >= 0 ||
            nm.IndexOf("SprayText", StringComparison.OrdinalIgnoreCase) >= 0 ||
            nm.IndexOf("HideInCar", StringComparison.OrdinalIgnoreCase) >= 0 ||
            nm.IndexOf("HideOutCar", StringComparison.OrdinalIgnoreCase) >= 0 ||
            nm.IndexOf("DriveForward", StringComparison.OrdinalIgnoreCase) >= 0 ||
            nm.IndexOf("DriveBackward", StringComparison.OrdinalIgnoreCase) >= 0 ||
            nm.IndexOf("FillFuel", StringComparison.OrdinalIgnoreCase) >= 0 ||
            nm.IndexOf("StartCar", StringComparison.OrdinalIgnoreCase) >= 0 ||
            nm.IndexOf("GrannyPlacedExtraLock", StringComparison.OrdinalIgnoreCase) >= 0 ||
            nm.IndexOf("GrannyRewardedExtraDay", StringComparison.OrdinalIgnoreCase) >= 0)
            return true;
        return false;
    }

    private static void RegisterTrackedBottomCaption(RectTransform rt)
    {
        if (rt == null) return;
        int id = rt.GetInstanceID();
        if (TrackedBottomCaptionIds.Add(id))
            TrackedBottomCaptions.Add(rt);
    }

    private static void SyncBottomCaptionSizes(int activeHandle)
    {
        // Ensure MiSideFonts has already swapped all baked UI textures BEFORE computing exact 1:1 natural aspect widths!
        MiSideFonts.Scan();
        int resized = 0;
        var allRts = Resources.FindObjectsOfTypeAll(Il2CppType.Of<RectTransform>());
        if (allRts == null) return;
        for (int i = 0; i < allRts.Length; i++)
        {
            var rt = allRts[i]?.TryCast<RectTransform>();
            if (rt == null || rt.gameObject == null || rt.gameObject.scene.handle != activeHandle) continue;

            string nm = rt.name;
            if (CustomBottomCaptionNames.Contains(nm))
            {
                RegisterTrackedBottomCaption(rt);
                continue;
            }
            if (!spaceToDropCaptured &&
                (nm.IndexOf("SpaceToDrop", StringComparison.OrdinalIgnoreCase) >= 0 ||
                 nm.IndexOf("DropText", StringComparison.OrdinalIgnoreCase) >= 0) &&
                (IsUnderAncestor(rt, "AllaTexter") || IsUnderAncestor(rt, "Canvas")))
            {
                spaceToDropRt = rt;
                spaceToDropDefaultY = rt.anchoredPosition.y;
                spaceToDropCaptured = true;
                continue;
            }

            int id = rt.GetInstanceID();
            if (ResizedBottomCaptionIds.Contains(id)) continue;
            if (nm.StartsWith("MiSide_", StringComparison.Ordinal)) continue;
            if (IsExcludedNativeHudCaption(nm)) continue;

            // STRICTLY restrict to Granny's AllaTexter caption hierarchy (NEVER Canvas center interact rings like See_Door_Ring / See_ObjectRing / See_FlashlightRing!)
            if (IsUnderAncestor(rt, "InGameOptionMenuHolder") ||
                IsUnderAncestor(rt, "InGameOptionMenu") ||
                IsUnderAncestor(rt, "Granny Gone Texter"))
                continue;
            if (!IsUnderAncestor(rt, "AllaTexter"))
                continue;

            // Granny's native item/need/status captions sit centered at |x| <= 18, y in [-175..-35]
            // (Item captions at y≈-90.6, Need Texter & Blandade Texter at y≈-51.1; plus ProbablyOpenGarageDoorFirstText at y=+41)
            Vector2 ap = rt.anchoredPosition;
            bool isGarageDoorFirst = string.Equals(nm, "ProbablyOpenGarageDoorFirstText", StringComparison.Ordinal);
            bool isHaveToLeave = string.Equals(nm, "HaveToLeaveThisHouseText", StringComparison.Ordinal);
            if (!isHaveToLeave && Mathf.Abs(ap.x) > 18f) continue;
            if (!isGarageDoorFirst && !isHaveToLeave && (ap.y > -35f || ap.y < -175f)) continue;

            var raw = rt.GetComponent(Il2CppType.Of<RawImage>())?.TryCast<RawImage>();
            var img = rt.GetComponent(Il2CppType.Of<Image>())?.TryCast<Image>();
            var txt = rt.GetComponent(Il2CppType.Of<Text>())?.TryCast<Text>();
            if (raw == null && img == null && txt == null) continue;

            if (img != null) img.preserveAspect = false;
            Texture tex = raw != null ? raw.texture : (img != null && img.sprite != null ? img.sprite.texture : null);
            if (tex != null && tex.width > 0 && tex.height > 0)
            {
                // Exact 1:1 natural texture aspect ratio at uniform height h=34 -> ZERO squashing & IDENTICAL font height across ALL captions!
                float aspect = (float)tex.width / (float)tex.height;
                rt.localScale = Vector3.one;
                rt.sizeDelta = new Vector2(BottomCaptionTargetH * aspect, BottomCaptionTargetH);
                rt.anchoredPosition = new Vector2(0f, BottomCaptionBaseY);
            }
            else
            {
                float curH = Mathf.Abs(rt.sizeDelta.y * rt.localScale.y);
                if (curH < 4f || curH > 62f) continue;
                float ratio = BottomCaptionTargetH / curH;
                rt.localScale = new Vector3(rt.localScale.x * ratio, rt.localScale.y * ratio, rt.localScale.z);
                rt.anchoredPosition = new Vector2(0f, BottomCaptionBaseY);
            }

            ResizedBottomCaptionIds.Add(id);
            RegisterTrackedBottomCaption(rt);
            resized++;
        }
        if (resized > 0)
            Log?.Invoke("Synchronized " + resized + " bottom HUD caption(s) to 1:1 natural aspect ratio & uniform h=34, y=-152 with auto-stacking.");
    }

    private static bool IsCaptionVisibleNow(RectTransform rt)
    {
        if (rt == null || rt.gameObject == null || !rt.gameObject.activeInHierarchy) return false;
        var cg = rt.GetComponent(Il2CppType.Of<CanvasGroup>())?.TryCast<CanvasGroup>();
        if (cg != null && cg.alpha <= 0.01f) return false;
        var raw = rt.GetComponent(Il2CppType.Of<RawImage>())?.TryCast<RawImage>();
        if (raw != null) return raw.enabled && raw.color.a > 0.01f;
        var img = rt.GetComponent(Il2CppType.Of<Image>())?.TryCast<Image>();
        if (img != null) return img.enabled && img.color.a > 0.01f;
        var txt = rt.GetComponent(Il2CppType.Of<Text>())?.TryCast<Text>();
        if (txt != null) return txt.enabled && txt.color.a > 0.01f;
        return true;
    }

    private static int GetCaptionStackPriority(RectTransform rt)
    {
        string nm = rt.name;
        if (!nm.StartsWith("MiSide_", StringComparison.Ordinal)) return 0; // Native item/need captions on top
        if (nm == "MiSide_CitlaliKnowsCaption") return 1;
        if (nm == "MiSide_MonitorPromptText" || nm == "MiSide_EvilBowlPromptEat" || nm == "MiSide_GiveSweetMadamePrompt") return 2;
        return 3; // Temporary status notifications pushed cleanly underneath
    }

    internal static void StackActiveBottomCaptions()
    {
        Scene sc = SceneManager.GetActiveScene();
        if (!sc.IsValid() || !sc.isLoaded || sc.name != "Scene") return;

        // Periodically catch lazily created custom MiSide_* bottom prompts (e.g. from MiSideAchievements / MiSideCooking)
        customCaptionRescanTimer -= Time.unscaledDeltaTime;
        if (customCaptionRescanTimer <= 0f)
        {
            customCaptionRescanTimer = 4f;
            int activeHandle = sc.handle;
            var allRts = Resources.FindObjectsOfTypeAll(Il2CppType.Of<RectTransform>());
            if (allRts != null)
            {
                for (int i = 0; i < allRts.Length; i++)
                {
                    var rt = allRts[i]?.TryCast<RectTransform>();
                    if (rt == null || rt.gameObject == null || rt.gameObject.scene.handle != activeHandle) continue;
                    if (CustomBottomCaptionNames.Contains(rt.name) ||
                        string.Equals(rt.name, "HaveToLeaveThisHouseText", StringComparison.Ordinal))
                        RegisterTrackedBottomCaption(rt);
                }
            }
        }

        ActiveStackScratch.Clear();
        for (int i = TrackedBottomCaptions.Count - 1; i >= 0; i--)
        {
            var rt = TrackedBottomCaptions[i];
            if (rt == null)
            {
                TrackedBottomCaptions.RemoveAt(i);
                continue;
            }
            if (IsCaptionVisibleNow(rt))
            {
                // Re-sync 1:1 natural texture aspect ratio dynamically in case MiSideFonts swapped an inactive caption's texture on Day 2+
                if (!rt.name.StartsWith("MiSide_", StringComparison.Ordinal))
                {
                    var raw = rt.GetComponent(Il2CppType.Of<RawImage>())?.TryCast<RawImage>();
                    var img = rt.GetComponent(Il2CppType.Of<Image>())?.TryCast<Image>();
                    if (img != null && img.preserveAspect) img.preserveAspect = false;
                    Texture tex = raw != null ? raw.texture : (img != null && img.sprite != null ? img.sprite.texture : null);
                    if (tex != null && tex.width > 0 && tex.height > 0)
                    {
                        float wantW = BottomCaptionTargetH * ((float)tex.width / (float)tex.height);
                        if (Mathf.Abs(rt.sizeDelta.x - wantW) > 0.5f || Mathf.Abs(rt.sizeDelta.y - BottomCaptionTargetH) > 0.5f ||
                            Mathf.Abs(rt.localScale.x - 1f) > 0.01f || Mathf.Abs(rt.localScale.y - 1f) > 0.01f)
                        {
                            rt.localScale = Vector3.one;
                            rt.sizeDelta = new Vector2(wantW, BottomCaptionTargetH);
                        }
                    }
                }
                ActiveStackScratch.Add(rt);
            }
        }

        if (ActiveStackScratch.Count == 0)
        {
            if (spaceToDropRt != null && spaceToDropCaptured && Mathf.Abs(spaceToDropRt.anchoredPosition.y - spaceToDropDefaultY) > 0.5f)
                spaceToDropRt.anchoredPosition = new Vector2(spaceToDropRt.anchoredPosition.x, spaceToDropDefaultY);
            return;
        }

        // Stable sort by priority then instance ID so lines never jitter/swap order frame-to-frame
        if (ActiveStackScratch.Count > 1)
        {
            ActiveStackScratch.Sort((a, b) =>
            {
                int pa = GetCaptionStackPriority(a);
                int pb = GetCaptionStackPriority(b);
                if (pa != pb) return pa.CompareTo(pb);
                return a.GetInstanceID().CompareTo(b.GetInstanceID());
            });
        }

        // Determine safe bottom floor so 3+ stacked lines never clip off the bottom edge of the Canvas
        float startY = BottomCaptionBaseY;
        float lowestY = startY - (ActiveStackScratch.Count - 1) * BottomCaptionStepY;
        var parentRt = ActiveStackScratch[0].parent != null ? ActiveStackScratch[0].parent.GetComponent<RectTransform>() : null;
        float minSafeY = (parentRt != null && parentRt.rect.height > 120f) ? (-parentRt.rect.height * 0.5f + 24f) : -206f;
        if (lowestY < minSafeY)
            startY += (minSafeY - lowestY);

        float lastY = startY;
        for (int i = 0; i < ActiveStackScratch.Count; i++)
        {
            var rt = ActiveStackScratch[i];
            float y = startY - i * BottomCaptionStepY;
            lastY = y;
            if (Mathf.Abs(rt.anchoredPosition.y - y) > 0.25f)
                rt.anchoredPosition = new Vector2(0f, y);
        }

        // Keep Granny's "(Space) to drop" cleanly clear of any stacked bottom captions
        if (spaceToDropRt != null && spaceToDropCaptured && spaceToDropRt.gameObject.activeInHierarchy)
        {
            float targetDropY = spaceToDropDefaultY;
            if (targetDropY > lastY - 32f && targetDropY < startY + 32f)
                targetDropY = Mathf.Max(minSafeY - 6f, lastY - 34f);
            if (Mathf.Abs(spaceToDropRt.anchoredPosition.y - targetDropY) > 0.25f)
                spaceToDropRt.anchoredPosition = new Vector2(spaceToDropRt.anchoredPosition.x, targetDropY);
        }
    }

    private static bool grannyStairSlowActive;
    private static float grannyPreStairSpeed;
    private static float grannyStairHoldTimer;
    private const float GrannyStairSpeedMult = 0.74f; // Slightly slower on stairs in Easy/Normal/Hard (NEVER Yandere!)
    private const float HardModePlayerSpeed = 6.0f;   // Matches FirstPersonController_Egen standing m_WalkSpeed (6.0f)

    // Crossbow tranquilizer dart consumption on Citlali hit (all modes EXCEPT La Peace / DiffData == 4)
    private static readonly HashSet<int> knownSyringeCloneIds = new HashSet<int>();
    private static readonly List<GameObject> pendingDestroyDarts = new List<GameObject>();
    private static arrowHit activeGrannyArrowHit;
    private static string cachedDartTag;
    private static float consumeDartUntil;
    private static Vector3 consumeDartCenter;

    internal static void ResetCrossbowDartConsumeState()
    {
        knownSyringeCloneIds.Clear();
        pendingDestroyDarts.Clear();
        activeGrannyArrowHit = null;
        cachedDartTag = null;
        consumeDartUntil = 0f;
        consumeDartCenter = Vector3.zero;
    }

    private static bool IsGrannyHitCollider(Collider other)
    {
        if (other == null) return false;
        if (other.GetComponentInParent<EnemyAIGranny>() != null) return true;
        string tag = other.tag;
        if (string.Equals(tag, "Granny", StringComparison.OrdinalIgnoreCase)) return true;
        string rootNm = other.transform.root != null ? other.transform.root.name : other.name;
        return rootNm.IndexOf("Granny", StringComparison.OrdinalIgnoreCase) >= 0;
    }

    private static void SnapshotExistingSyringeClones(string dartTag)
    {
        knownSyringeCloneIds.Clear();
        if (string.IsNullOrEmpty(dartTag)) return;
        GameObject[] tagged = null;
        try { tagged = GameObject.FindGameObjectsWithTag(dartTag); } catch { return; }
        if (tagged == null) return;
        for (int i = 0; i < tagged.Length; i++)
        {
            var go = tagged[i];
            if (go != null && go.name.IndexOf("(Clone)", StringComparison.Ordinal) >= 0 &&
                go.name.StartsWith("StunnSyringe", StringComparison.Ordinal))
            {
                knownSyringeCloneIds.Add(go.GetInstanceID());
            }
        }
    }

    internal static void OnCrossbowArrowTriggerEnter(arrowHit hit, Collider other)
    {
        if (hit == null || PlayerPrefs.GetInt("DiffData", 0) == 4) return;
        string dartTag = hit.gameObject != null ? hit.gameObject.tag : null;
        if (!string.IsNullOrEmpty(dartTag) && !string.Equals(dartTag, "Untagged", StringComparison.Ordinal))
            cachedDartTag = dartTag;
        if (IsGrannyHitCollider(other))
        {
            activeGrannyArrowHit = hit;
            SnapshotExistingSyringeClones(cachedDartTag);
        }
    }

    internal static void OnCitlaliHitByCrossbowArrow(EnemyAIGranny ai)
    {
        if (ai == null || PlayerPrefs.GetInt("DiffData", 0) == 4) return;
        Vector3 hitCenter = ai.transform.position;
        consumeDartCenter = hitCenter;
        consumeDartUntil = Time.unscaledTime + 2.5f;

        // Destroy the fired ShootArrowParent(Clone) that struck Citlali so it cannot stick or drop a dart
        if (activeGrannyArrowHit != null && activeGrannyArrowHit.gameObject != null)
        {
            string dt = activeGrannyArrowHit.gameObject.tag;
            if (!string.IsNullOrEmpty(dt) && !string.Equals(dt, "Untagged", StringComparison.Ordinal))
                cachedDartTag = dt;
            DestroyFiredArrowObject(activeGrannyArrowHit.gameObject);
            activeGrannyArrowHit = null;
        }
        else
        {
            var hits = UnityEngine.Object.FindObjectsOfType<arrowHit>();
            if (hits != null)
            {
                arrowHit closest = null;
                float bestSq = 6.5f * 6.5f;
                for (int i = 0; i < hits.Length; i++)
                {
                    var h = hits[i];
                    if (h == null || h.gameObject == null) continue;
                    float sq = (h.transform.position - hitCenter).sqrMagnitude;
                    if (sq <= bestSq)
                    {
                        bestSq = sq;
                        closest = h;
                    }
                }
                if (closest != null)
                {
                    string dt = closest.gameObject.tag;
                    if (!string.IsNullOrEmpty(dt) && !string.Equals(dt, "Untagged", StringComparison.Ordinal))
                        cachedDartTag = dt;
                    DestroyFiredArrowObject(closest.gameObject);
                }
            }
        }

        DestroyNewlySpawnedSyringeClonesNear(hitCenter, 5.5f);
    }

    private static void DestroyFiredArrowObject(GameObject arrowGo)
    {
        if (arrowGo == null) return;
        foreach (var af in arrowGo.GetComponentsInChildren<arrowFalls>(true))
            if (af != null) af.enabled = false;
        foreach (var col in arrowGo.GetComponentsInChildren<Collider>(true))
            if (col != null) col.enabled = false;
        foreach (var r in arrowGo.GetComponentsInChildren<Renderer>(true))
            if (r != null) r.enabled = false;
        var rb = arrowGo.GetComponent<Rigidbody>();
        if (rb != null)
        {
            rb.velocity = Vector3.zero;
            rb.angularVelocity = Vector3.zero;
            rb.isKinematic = true;
        }
        // Defer actual Destroy() by 1 frame so arrowHit's current MoveNext() step finishes handing
        // Granny's grannyHitByArrow() coroutine cleanly before the arrow GameObject is destroyed.
        if (!pendingDestroyDarts.Contains(arrowGo))
            pendingDestroyDarts.Add(arrowGo);
    }

    private static void DestroyNewlySpawnedSyringeClonesNear(Vector3 center, float maxDist)
    {
        float maxSq = maxDist * maxDist;
        if (!string.IsNullOrEmpty(cachedDartTag))
        {
            GameObject[] tagged = null;
            try { tagged = GameObject.FindGameObjectsWithTag(cachedDartTag); } catch { tagged = null; }
            if (tagged != null)
            {
                for (int i = 0; i < tagged.Length; i++)
                {
                    var go = tagged[i];
                    if (go == null) continue;
                    string nm = go.name;
                    if (nm.IndexOf("(Clone)", StringComparison.Ordinal) < 0) continue;
                    bool isSyringe = nm.StartsWith("StunnSyringe", StringComparison.Ordinal);
                    bool isFiredArrow = nm.StartsWith("ShootArrowParent", StringComparison.Ordinal);
                    if (!isSyringe && !isFiredArrow) continue;
                    if (isSyringe && knownSyringeCloneIds.Contains(go.GetInstanceID())) continue;
                    if ((go.transform.position - center).sqrMagnitude <= maxSq)
                    {
                        DestroyFiredArrowObject(go);
                    }
                }
                return;
            }
        }

        // Fallback if cachedDartTag was not captured yet
        var rbs = UnityEngine.Object.FindObjectsOfType<Rigidbody>();
        if (rbs == null) return;
        for (int i = 0; i < rbs.Length; i++)
        {
            var rb = rbs[i];
            if (rb == null || rb.gameObject == null) continue;
            string nm = rb.gameObject.name;
            if (nm.IndexOf("(Clone)", StringComparison.Ordinal) < 0) continue;
            bool isSyringe = nm.StartsWith("StunnSyringe", StringComparison.Ordinal);
            bool isFiredArrow = nm.StartsWith("ShootArrowParent", StringComparison.Ordinal);
            if (!isSyringe && !isFiredArrow) continue;
            if (isSyringe && knownSyringeCloneIds.Contains(rb.gameObject.GetInstanceID())) continue;
            if ((rb.transform.position - center).sqrMagnitude <= maxSq)
            {
                DestroyFiredArrowObject(rb.gameObject);
            }
        }
    }

    private static void TickConsumedCrossbowDarts()
    {
        if (pendingDestroyDarts.Count > 0)
        {
            for (int i = 0; i < pendingDestroyDarts.Count; i++)
            {
                var go = pendingDestroyDarts[i];
                if (go != null) UnityEngine.Object.Destroy(go);
            }
            pendingDestroyDarts.Clear();
        }
        if (consumeDartUntil <= 0f) return;
        if (PlayerPrefs.GetInt("DiffData", 0) == 4 || Time.unscaledTime > consumeDartUntil)
        {
            consumeDartUntil = 0f;
            activeGrannyArrowHit = null;
            return;
        }
        DestroyNewlySpawnedSyringeClonesNear(consumeDartCenter, 5.5f);
    }

    private static bool yandereBlockedAttack;
    private static GameObject cachedYanderePlayer;

    // STRICTLY for Yandere mode (DiffData == 3) ONLY: checks whether any solid wall or closed door blocks
    // line-of-sight between Citlali and the player so Citlali cannot hit through walls or closed doors.
    // All other difficulty modes return true immediately (100% unchanged).
    internal static bool IsYandereLineOfSightClear(Transform grannyTf, Transform playerTf)
    {
        if (PlayerPrefs.GetInt("DiffData", 0) != 3) return true;
        if (grannyTf == null || playerTf == null) return true;
        if (CitlaliAnimExtras.IsPickpocketPullActive) return true;

        Vector3 gBase = grannyTf.position;
        Vector3 pBase = playerTf.position;
        bool upperClear = IsSegmentClearOfWallsAndDoors(gBase + Vector3.up * 2.35f, pBase + Vector3.up * 1.45f, grannyTf.root, playerTf.root);
        if (upperClear) return true;
        bool midClear = IsSegmentClearOfWallsAndDoors(gBase + Vector3.up * 1.35f, pBase + Vector3.up * 0.85f, grannyTf.root, playerTf.root);
        return midClear;
    }

    private static bool IsSegmentClearOfWallsAndDoors(Vector3 a, Vector3 b, Transform grannyRoot, Transform playerRoot)
    {
        Vector3 delta = b - a;
        float dist = delta.magnitude;
        if (dist < 0.18f) return true;
        Vector3 dir = delta / dist;
        var hits = Physics.RaycastAll(a, dir, dist - 0.08f, ~((1 << 2) | (1 << 8) | (1 << 10)), QueryTriggerInteraction.Ignore);
        if (hits == null || hits.Length == 0) return true;

        for (int i = 0; i < hits.Length; i++)
        {
            var col = hits[i].collider;
            if (col == null || col.isTrigger) continue;
            Transform tf = col.transform;
            if (playerRoot != null && (tf == playerRoot || tf.IsChildOf(playerRoot))) continue;
            if (grannyRoot != null && (tf == grannyRoot || tf.IsChildOf(grannyRoot))) continue;
            string nm = col.gameObject.name;
            if (nm == "Player" || nm.IndexOf("Citlali", StringComparison.OrdinalIgnoreCase) >= 0 ||
                nm.IndexOf("Granny", StringComparison.OrdinalIgnoreCase) >= 0)
                continue;
            // Ignore tiny dynamic pickup items (keys, cups, books) so they never act as a shield
            var rb = col.attachedRigidbody;
            if (rb != null && !rb.isKinematic && col.bounds.size.magnitude < 1.35f)
                continue;
            return false;
        }
        return true;
    }

    internal static void EnforceYandereWallBlock(EnemyAIGranny ai)
    {
        if (ai == null || PlayerPrefs.GetInt("DiffData", 0) != 3) return;
        if (CitlaliAnimExtras.IsPickpocketPullActive) return;

        if (cachedYanderePlayer == null || !cachedYanderePlayer.activeInHierarchy)
            cachedYanderePlayer = GameObject.Find("Player");
        if (cachedYanderePlayer == null) return;

        bool clear = IsYandereLineOfSightClear(ai.transform, cachedYanderePlayer.transform);
        if (!clear)
        {
            ai.dontHitPlayer = true;
            ai.startAttack = false;
            ai.attackingPlayer = false;
            ai.GrannyGonnaSmack = false;
            ai.playerGetCaught = false;
            yandereBlockedAttack = true;
        }
        else if (yandereBlockedAttack)
        {
            ai.dontHitPlayer = false;
            yandereBlockedAttack = false;
        }
    }

    internal static void ApplyFastestYandereSpeed(EnemyAIGranny ai)
    {
        if (ai == null) return;
        int diff = PlayerPrefs.GetInt("DiffData", 0);
        if (diff == 3) // 3 = Extreme / Yandere mode ONLY — never slowed on stairs!
        {
            ai.grannysVarSpeed = 50f;
            ai.walkSpeed = 50f;
            ai.grannysFollowSpeed = 50f;
            ai.grannysAnimSpeed = 29f;
            ai.walkAnimSpeed = 29f;
            ai.grannysAnimFollowSpeed = 29f;

            var navY = ai.navComponent;
            if (navY != null)
            {
                navY.acceleration = 100000f;
                navY.angularSpeed = 120000f;
                if (navY.speed > 0.05f)
                    navY.speed = 50f;
            }
            return;
        }

        // Easy / Normal / Hard (diff != 3 && diff != 4): reduce Citlali's speed slightly while on stairs!
        if (diff == 4) return;
        if (diff == 2) // 2 = Hard mode: Citlali moves at the exact same speed as Player (6.0f)
        {
            ai.grannysVarSpeed = HardModePlayerSpeed;
            ai.walkSpeed = HardModePlayerSpeed;
            ai.grannysFollowSpeed = HardModePlayerSpeed;
        }
        var nav = ai.navComponent;
        if (nav == null || !nav.isOnNavMesh)
        {
            grannyStairSlowActive = false;
            grannyStairHoldTimer = 0f;
            return;
        }
        if (diff == 2 && grannyStairHoldTimer <= 0f && nav.speed > 0.05f)
            nav.speed = HardModePlayerSpeed;

        bool onStairs = nav.isOnOffMeshLink ||
                        Mathf.Abs(nav.velocity.y) > 0.18f ||
                        Mathf.Abs(nav.desiredVelocity.y) > 0.18f;
        if (!onStairs && nav.hasPath)
        {
            Vector3 p = nav.transform.position;
            float stDy = Mathf.Abs(nav.steeringTarget.y - p.y);
            float stHoriz = new Vector2(nav.steeringTarget.x - p.x, nav.steeringTarget.z - p.z).magnitude;
            if (stDy > 0.40f && stHoriz < 6.0f) onStairs = true;
        }

        float fdt = Mathf.Min(Time.fixedDeltaTime, 0.05f);
        if (onStairs) grannyStairHoldTimer = 0.28f;
        else if (grannyStairHoldTimer > 0f) grannyStairHoldTimer = Mathf.Max(0f, grannyStairHoldTimer - fdt);

        if (grannyStairHoldTimer > 0f)
        {
            if (!grannyStairSlowActive && nav.speed > 0.2f)
            {
                grannyPreStairSpeed = (diff == 2) ? HardModePlayerSpeed : nav.speed;
                grannyStairSlowActive = true;
            }
            if (grannyStairSlowActive)
            {
                // If Granny AI changed speed (e.g., spotted player -> chase speed), track the new base speed first!
                if (diff == 2)
                    grannyPreStairSpeed = HardModePlayerSpeed;
                else if (nav.speed > grannyPreStairSpeed * (GrannyStairSpeedMult + 0.04f))
                    grannyPreStairSpeed = nav.speed;
                if (nav.speed > 0.2f)
                    nav.speed = grannyPreStairSpeed * GrannyStairSpeedMult;
            }
        }
        else if (grannyStairSlowActive)
        {
            if (diff == 2 && nav.speed > 0.05f)
                nav.speed = HardModePlayerSpeed;
            else if (Mathf.Abs(nav.speed - grannyPreStairSpeed * GrannyStairSpeedMult) < 0.30f)
                nav.speed = grannyPreStairSpeed;
            grannyStairSlowActive = false;
        }
    }

    internal static void Release()
    {
        ResetScene();
        if (checkmarkSprite != null) UnityEngine.Object.Destroy(checkmarkSprite);
        if (checkmarkTex != null) UnityEngine.Object.Destroy(checkmarkTex);
        if (channelTextTex != null) UnityEngine.Object.Destroy(channelTextTex);
        if (skillCaptionTex != null) UnityEngine.Object.Destroy(skillCaptionTex);
        if (itzpapaTex != null) UnityEngine.Object.Destroy(itzpapaTex);
        checkmarkSprite = null;
        checkmarkTex = channelTextTex = skillCaptionTex = itzpapaTex = null;
        heartbeatEnv = null;
        loaded = false;
        sceneHandle = int.MinValue;
    }
}

[HarmonyPatch(typeof(EnemyAIGranny), "Start")]
internal static class YandereSpeedStartPatch
{
    [HarmonyPostfix]
    private static void Postfix(EnemyAIGranny __instance)
    {
        MiSideUIExtras.ApplyFastestYandereSpeed(__instance);
    }
}

[HarmonyPatch(typeof(EnemyAIGranny), "FixedUpdate")]
internal static class YandereSpeedFixedUpdatePatch
{
    [HarmonyPrefix]
    private static void Prefix(EnemyAIGranny __instance)
    {
        MiSideUIExtras.EnforceYandereWallBlock(__instance);
    }

    [HarmonyPostfix]
    private static void Postfix(EnemyAIGranny __instance)
    {
        MiSideUIExtras.ApplyFastestYandereSpeed(__instance);
        MiSideUIExtras.EnforceYandereWallBlock(__instance);
    }
}

[HarmonyPatch(typeof(furnitureControlls), "cleanUp")]
internal static class KitchenBooksDayCleanupPatch
{
    [HarmonyPostfix]
    private static void Postfix()
    {
        MiSideEnvironment.ResetAllKitchenBooks();
        MiSideEnvironment.ResetTavlaSR1();
    }
}

[HarmonyPatch(typeof(arrowHit), "OnTriggerEnter")]
internal static class CrossbowDartHitCitlaliPatch
{
    [HarmonyPrefix]
    private static void Prefix(arrowHit __instance, Collider other)
    {
        MiSideUIExtras.OnCrossbowArrowTriggerEnter(__instance, other);
    }
}

[HarmonyPatch(typeof(EnemyAIGranny), "grannyHitByArrow")]
internal static class GrannyHitByArrowConsumePatch
{
    [HarmonyPrefix]
    private static void Prefix(EnemyAIGranny __instance)
    {
        MiSideUIExtras.OnCitlaliHitByCrossbowArrow(__instance);
    }
}
