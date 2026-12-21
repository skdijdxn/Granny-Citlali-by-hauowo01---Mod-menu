using System;
using System.Collections.Generic;
using HarmonyLib;
using Il2CppInterop.Runtime;
using UnityEngine;
using UnityEngine.SceneManagement;

// Permanently locks Granny PC to the Default (Normal) theme across ALL devices, dates, and Registry states.
// Blocks automatic December/Christmas activation, Halloween, and Nightmare themes — preventing any
// seasonal meshes, enemies, snow, props, skyboxes, music, or texture swaps from ever appearing.
internal static class MiSideThemeLock
{
    internal static Action<string> Log;

    private static Harmony themeHarmony;
    private static bool patchesInstalled;
    private static readonly Dictionary<int, GameObject> blockedObjects = new Dictionary<int, GameObject>();
    private static int scannedSceneHandle = int.MinValue;
    private static int sceneScanPasses;

    internal static void ForceDefaultThemePrefs()
    {
        bool dirty = false;
        if (PlayerPrefs.GetInt("ChristmasOnOff", 0) != 0) { PlayerPrefs.SetInt("ChristmasOnOff", 0); dirty = true; }
        if (PlayerPrefs.GetInt("HalloweenOnOff", 0) != 0) { PlayerPrefs.SetInt("HalloweenOnOff", 0); dirty = true; }
        if (PlayerPrefs.GetInt("NightMareOnOff", 0) != 0) { PlayerPrefs.SetInt("NightMareOnOff", 0); dirty = true; }
        if (PlayerPrefs.GetInt("LightsourceOptions", 0) != 1) { PlayerPrefs.SetInt("LightsourceOptions", 1); dirty = true; }
        if (dirty) PlayerPrefs.Save();
    }

    internal static void InstallPatches()
    {
        if (patchesInstalled) return;
        patchesInstalled = true;
        ForceDefaultThemePrefs();

        themeHarmony = new Harmony("com.citlali.misidevisuals.themelock");
        int ok = 0, total = 0;

        // 1. Seasonal auto-triggers & Menu theme selectors
        PatchPrefix(typeof(ItsTimeForChristmas), "Awake", nameof(BlockItsTimeForChristmas), ref ok, ref total);
        PatchPrefix(typeof(ChristmasScript), "Start", nameof(BlockChristmasScript), ref ok, ref total);
        PatchPrefix(typeof(gameThemeOptions), "Start", nameof(BlockGameThemeOptions), ref ok, ref total);
        PatchPrefix(typeof(gameThemeOptions), "SetThemePlayerPrefs", nameof(BlockGameThemeOptions), ref ok, ref total);
        PatchPrefix(typeof(nightmareOnOff), "Start", nameof(BlockNightmareOnOff), ref ok, ref total);
        PatchPrefix(typeof(nightmareOnOff), "Update", nameof(BlockSkip), ref ok, ref total);
        PatchPrefix(typeof(nightmareOnOff), "ToggleValueChanged", nameof(BlockNightmareOnOff), ref ok, ref total);
        PatchPrefix(typeof(SkyboxSwitcher), "Start", nameof(BlockSkyboxSwitcher), ref ok, ref total);

        // 2. All 8 base-game Christmas / Halloween / Nightmare texture-swapping scripts
        PatchPrefix(typeof(changeTextureChristmas), "Start", nameof(BlockTextureSwap), ref ok, ref total);
        PatchPrefix(typeof(changeTextureNightmare), "Start", nameof(BlockTextureSwap), ref ok, ref total);
        PatchPrefix(typeof(changeTextureNightmareGranny), "Start", nameof(BlockGrannyThemeSwap), ref ok, ref total);
        PatchPrefix(typeof(changeTextureNightmareMenu), "Start", nameof(BlockTextureSwap), ref ok, ref total);
        PatchPrefix(typeof(changeTextureNightmareMenu), "changeToNormalNightmare", nameof(BlockTextureSwap), ref ok, ref total);
        PatchPrefix(typeof(changeTextureNightmareNotWet), "Start", nameof(BlockTextureSwap), ref ok, ref total);
        PatchPrefix(typeof(changeTextureNightmareNotWetSecond), "Start", nameof(BlockTextureSwap), ref ok, ref total);
        PatchPrefix(typeof(changeTextureNightmareSecond), "Start", nameof(BlockTextureSwap), ref ok, ref total);
        PatchPrefix(typeof(changeTextureNightmareWet), "Start", nameof(BlockTextureSwap), ref ok, ref total);

        // 3. Seasonal AI / prop scripts
        PatchPrefix(typeof(LittleSantaController), "Awake", nameof(BlockAndHideSelf), ref ok, ref total);
        PatchPrefix(typeof(LittleSantaController), "Start", nameof(BlockAndHideSelf), ref ok, ref total);
        PatchPrefix(typeof(SkeletonWanderer), "Awake", nameof(BlockAndHideSelf), ref ok, ref total);
        PatchPrefix(typeof(SkeletonWanderer), "Start", nameof(BlockAndHideSelf), ref ok, ref total);
        PatchPrefix(typeof(PumpkinRotator), "Awake", nameof(BlockAndHideSelf), ref ok, ref total);
        PatchPrefix(typeof(PumpkinRotator), "Start", nameof(BlockAndHideSelf), ref ok, ref total);
        PatchPrefix(typeof(RandomBatFlight), "Awake", nameof(BlockAndHideSelf), ref ok, ref total);
        PatchPrefix(typeof(RandomBatFlight), "Start", nameof(BlockAndHideSelf), ref ok, ref total);
        PatchPrefix(typeof(GhostFlight), "Awake", nameof(BlockAndHideSelf), ref ok, ref total);
        PatchPrefix(typeof(GhostFlight), "Start", nameof(BlockAndHideSelf), ref ok, ref total);

        // 3b. Spider Mom & Spider Cellar scripts (Attic pet Spider is NOT touched!)
        PatchPrefix(typeof(MomSpiderHead), "Start", nameof(BlockAndHideSelf), ref ok, ref total);
        PatchPrefix(typeof(MomSpiderHead), "Update", nameof(BlockSkip), ref ok, ref total);
        PatchPrefix(typeof(MomSpiderHead), "OnTriggerStay", nameof(BlockSkip), ref ok, ref total);
        PatchPrefix(typeof(MomSpiderHead), "momSpiderEatPlayer", nameof(BlockSkip), ref ok, ref total);
        PatchPrefix(typeof(MomSpiderHead), "newNav", nameof(BlockSkip), ref ok, ref total);
        PatchPrefix(typeof(MomSpiderEyes), "Start", nameof(BlockAndHideSelf), ref ok, ref total);
        PatchPrefix(typeof(MomSpiderEyes), "Update", nameof(BlockSkip), ref ok, ref total);
        PatchPrefix(typeof(MomSpiderHeadTilt), "Start", nameof(BlockSkip), ref ok, ref total);
        PatchPrefix(typeof(MomSpiderHeadTilt), "FixedUpdate", nameof(BlockSkip), ref ok, ref total);
        PatchPrefix(typeof(momSpiderSounds), "Update", nameof(BlockSkip), ref ok, ref total);
        PatchPrefix(typeof(momSpiderFootsteps), "step", nameof(BlockSkip), ref ok, ref total);
        PatchPrefix(typeof(spiderWallControll), "Start", nameof(BlockAndHideSelf), ref ok, ref total);
        PatchPrefix(typeof(spiderWallControll), "FixedUpdate", nameof(BlockSkip), ref ok, ref total);
        PatchPrefix(typeof(startMomSpiderTrigger), "OnTriggerEnter", nameof(BlockSkip), ref ok, ref total);
        PatchPrefix(typeof(startMomSpiderTrigger2), "OnTriggerEnter", nameof(BlockSkip), ref ok, ref total);
        PatchPrefix(typeof(changeMusicFromSpidercellar), "OnTriggerEnter", nameof(BlockSkip), ref ok, ref total);
        PatchPrefix(typeof(changeMusicSpidercellar), "OnTriggerEnter", nameof(BlockSkip), ref ok, ref total);
        PatchPrefix(typeof(screwsSpiderCellar), "checkScrews", nameof(BlockSkip), ref ok, ref total);
        PatchPrefix(typeof(screwsSpiderCellar), "destroyLucka", nameof(BlockSkip), ref ok, ref total);
        PatchPrefix(typeof(plaskTriggerSpiderCellar), "OnTriggerEnter", nameof(BlockSkip), ref ok, ref total);

        // 4. Scene bootstrap guards (non-skipping so SpeedrunUtilities / MiSideGoodEnding still compose cleanly)
        PatchPrefix(typeof(startNewDay), "Start", nameof(GuardStartNewDay), ref ok, ref total);
        PatchPrefix(typeof(startNewDay), "newDay", nameof(GuardStartNewDay), ref ok, ref total);
        PatchPostfix(typeof(startNewDay._Start_d__140), "MoveNext", nameof(GuardStartNewDayCoroutine), ref ok, ref total);
        PatchPrefix(typeof(startEndScene), "Start", nameof(GuardStartEndScene), ref ok, ref total);
        PatchPostfix(typeof(startEndScene), "Start", nameof(GuardStartEndScene), ref ok, ref total);

        Log?.Invoke("ThemeLock installed (" + ok + "/" + total + " hooks); Christmas/Halloween/Nightmare locked OFF.");
    }

    private static void PatchPrefix(Type targetType, string methodName, string hookName, ref int ok, ref int total)
    {
        total++;
        try
        {
            var target = AccessTools.Method(targetType, methodName);
            var hook = AccessTools.Method(typeof(MiSideThemeLock), hookName);
            if (target != null && hook != null)
            {
                themeHarmony.Patch(target, prefix: new HarmonyMethod(hook));
                ok++;
            }
        }
        catch (Exception ex)
        {
            Log?.Invoke("ThemeLock skip prefix " + targetType.Name + "." + methodName + ": " + ex.Message);
        }
    }

    private static void PatchPostfix(Type targetType, string methodName, string hookName, ref int ok, ref int total)
    {
        total++;
        try
        {
            var target = AccessTools.Method(targetType, methodName);
            var hook = AccessTools.Method(typeof(MiSideThemeLock), hookName);
            if (target != null && hook != null)
            {
                themeHarmony.Patch(target, postfix: new HarmonyMethod(hook));
                ok++;
            }
        }
        catch (Exception ex)
        {
            Log?.Invoke("ThemeLock skip postfix " + targetType.Name + "." + methodName + ": " + ex.Message);
        }
    }

    private static bool BlockSkip()
    {
        return false;
    }

    private static bool BlockTextureSwap()
    {
        ForceDefaultThemePrefs();
        return false;
    }

    private static bool BlockItsTimeForChristmas(ItsTimeForChristmas __instance)
    {
        ForceDefaultThemePrefs();
        if (__instance != null) __instance.itIsChristmas = false;
        return false;
    }

    private static bool BlockChristmasScript(ChristmasScript __instance)
    {
        ForceDefaultThemePrefs();
        if (__instance != null)
        {
            __instance.itsChristmas = false;
            if (__instance.ChristmasHolder != null) __instance.ChristmasHolder.SetActive(false);
            var stuff = __instance.christmasStuff;
            if (stuff != null)
            {
                for (int i = 0; i < stuff.Length; i++)
                    if (stuff[i] != null) stuff[i].SetActive(false);
            }
        }
        return false;
    }

    private static bool BlockGameThemeOptions(gameThemeOptions __instance)
    {
        ForceDefaultThemePrefs();
        if (__instance != null)
        {
            if (__instance.dropdownOptions != null)
            {
                __instance.dropdownOptions.SetValueWithoutNotify(0);
                __instance.dropdownOptions.gameObject.SetActive(false);
            }
            if (__instance.bearTrapNightmare != null) __instance.bearTrapNightmare.SetActive(false);
            if (__instance.Pumpkin != null) __instance.Pumpkin.SetActive(false);
            if (__instance.Santa != null) __instance.Santa.SetActive(false);
        }
        return false;
    }

    private static bool BlockNightmareOnOff(nightmareOnOff __instance)
    {
        ForceDefaultThemePrefs();
        if (__instance != null)
        {
            __instance.NightmareOnOff = false;
            if (__instance.m_Toggle != null) __instance.m_Toggle.gameObject.SetActive(false);
        }
        return false;
    }

    private static bool BlockSkyboxSwitcher(SkyboxSwitcher __instance)
    {
        ForceDefaultThemePrefs();
        if (__instance != null && __instance.defaultSkybox != null)
            RenderSettings.skybox = __instance.defaultSkybox;
        return false;
    }

    private static bool BlockGrannyThemeSwap(changeTextureNightmareGranny __instance)
    {
        ForceDefaultThemePrefs();
        if (__instance != null)
        {
            if (__instance.WitchHat != null) __instance.WitchHat.SetActive(false);
            if (__instance.WitchBroom != null) __instance.WitchBroom.SetActive(false);
            if (__instance.WitchNose != null) __instance.WitchNose.SetActive(false);
            if (__instance.GrannyBat != null) __instance.GrannyBat.SetActive(false);
            if (__instance.SantaMask != null) __instance.SantaMask.SetActive(false);
        }
        return false;
    }

    private static bool BlockAndHideSelf(MonoBehaviour __instance)
    {
        ForceDefaultThemePrefs();
        if (__instance != null && __instance.gameObject != null)
            __instance.gameObject.SetActive(false);
        return false;
    }

    private static void GuardStartNewDay(startNewDay __instance)
    {
        ForceDefaultThemePrefs();
        SuppressStartNewDayObjects(__instance);
    }

    private static void GuardStartNewDayCoroutine(startNewDay._Start_d__140 __instance)
    {
        ForceDefaultThemePrefs();
        if (__instance != null) SuppressStartNewDayObjects(__instance.__4__this);
    }

    private static void SuppressStartNewDayObjects(startNewDay s)
    {
        if (s == null) return;
        DisableGo(s.Christmas);
        DisableGo(s.Halloween);
        DisableGo(s.Skeleton);
        DisableGo(s.bloodHanging);
        DisableGo(s.rats);
        DisableGo(s.MoonLightNightmare);
        DisableGo(s.allLights);
        DisableGo(s.musicHolderChristmas);
        DisableGo(s.musicHolderHalloween);
        DisableGo(s.musicHolderNightmare);
        DisableGo(s.grannyHuntMusicHolderChristmas);
        DisableGo(s.grannyHuntMusicHolderHalloween);
        DisableGo(s.grannyHuntMusicHolderNightmare);
        DisableGo(s.SpiderMom);
        DisableGo(s.SpiderMomEyes);
        DisableGo(s.MomCrawl);
    }

    private static void GuardStartEndScene(startEndScene __instance)
    {
        ForceDefaultThemePrefs();
        if (__instance == null) return;
        DisableGo(__instance.Christmas);
        DisableGo(__instance.Halloween);
        DisableGo(__instance.lightsInsideChristmas);
        DisableGo(__instance.lightsInsideHalloween);
        DisableGo(__instance.MerryChristmasText);
        DisableGo(__instance.MerryChristmasTextNoGranny);
    }

    private static void DisableGo(GameObject go)
    {
        if (go != null && go.activeSelf) go.SetActive(false);
    }

    private static bool IsBlockedObject(Transform t)
    {
        string n = t.name.Trim();
        switch (n)
        {
            case "GameThemes":
            case "GameThemesText":
            case "Christmas            DISABLE INNAN LIVE":
            case "Halloween            DISABLE INNAN LIVE":
            case "Skeleton_Halloween            DISABLE INNAN LIVE":
            case "Christmas":
            case "Halloween":
            case "LittleSanta":
            case "SantaDoll":
            case "PREFAB_Hat_Santa":
            case "Hat_Santa":
            case "ChristmasKula":
            case "ChristmasKulaBomb":
            case "ChristmasBallHand":
            case "ChristmasBombHand":
            case "Christmas_Tree":
            case "Christmas_Tree (1)":
            case "ChristmasSock":
            case "Paket_Santa":
            case "Pepparkakshus":
            case "SnowMan":
            case "SnowManHead":
            case "BackYard_Snow":
            case "BackyardSnow":
            case "Backyard_Snow2":
            case "Backyard_Snow3":
            case "Backyard_Snow4":
            case "Ground_EscapeSpiderTunnel_Snow":
            case "Falling_Snow":
            case "Falling_Snow (1)":
            case "MerryChristmasText":
            case "MerryChristmasText (1)":
            case "MerryChristmasText_NoGranny":
            case "LightInsideChristmas":
            case "LightInsideHalloween":
            case "All Pumpkins":
            case "All Halloween Spiders":
            case "HalloweenSpider":
            case "Halloween_Pumpkin On Car":
            case "A Skull For Halloween":
            case "SpiderScareHolder":
            case "Nightmare_Rats":
            case "BloodHanging":
            case "MoonLightNightmare":
            case "BG_Musik_Christmas":
            case "BG_Musik_Halloween":
            case "BG_Musik_Nightmare":
            case "BG_Musik_SpiderCellar":
            case "GrannyHuntMusicChristmas":
            case "GrannyHuntMusicHalloween":
            case "GrannyHuntMusicNightmare":
            case "MomSpiderHeadParent":
            case "Grannyshouse_SpiderCellar":
            case "EscapeSpiderCellarScene":
            case "EscapeSpiderCellarTrigger":
            case "All Wall Spiders":
            case "Skruvar Spider Cellar":
            case "SpiderMom_LightBox":
            case "Waypoints_MomSpider":
            case "MomSpiderHuntSound":
            case "OldMom_Hang":
            case "OldMom_LightBox":
            case "AllBloodSlime":
                return true;
        }
        return n.StartsWith("SantaMask", StringComparison.Ordinal) ||
               n.StartsWith("DeerHorn", StringComparison.Ordinal) ||
               n.StartsWith("Witch_Hat", StringComparison.Ordinal) ||
               n.StartsWith("Witch_Nose", StringComparison.Ordinal) ||
               n.StartsWith("Witch_Broom", StringComparison.Ordinal) ||
               n.StartsWith("Halloween_Pumpkin", StringComparison.Ordinal) ||
               n.StartsWith("A Bat For Halloween", StringComparison.Ordinal) ||
               n.StartsWith("PumpkinEye", StringComparison.Ordinal);
    }

    internal static void Scan()
    {
        ForceDefaultThemePrefs();
        Scene scene = SceneManager.GetActiveScene();
        if (!scene.IsValid() || !scene.isLoaded || scene.name == "SplashScreen") return;
        if (scene.handle != scannedSceneHandle)
        {
            scannedSceneHandle = scene.handle;
            sceneScanPasses = 0;
            blockedObjects.Clear();
        }
        if (sceneScanPasses < 2)
        {
            sceneScanPasses++;
            var dead = new List<int>();
            foreach (var p in blockedObjects) if (p.Value == null) dead.Add(p.Key);
            foreach (int id in dead) blockedObjects.Remove(id);

            var allTfs = Resources.FindObjectsOfTypeAll(Il2CppType.Of<Transform>());
            if (allTfs != null)
            {
                for (int i = 0; i < allTfs.Length; i++)
                {
                    var tf = allTfs[i]?.TryCast<Transform>();
                    if (tf == null || tf.gameObject == null || tf.gameObject.scene.handle != scannedSceneHandle) continue;
                    if (!IsBlockedObject(tf)) continue;
                    blockedObjects[tf.gameObject.GetInstanceID()] = tf.gameObject;
                }
            }
        }
        Tick();
    }

    internal static void Tick()
    {
        foreach (var go in blockedObjects.Values)
            if (go != null && go.activeSelf) go.SetActive(false);
    }

    internal static string Report()
    {
        int active = 0;
        foreach (var go in blockedObjects.Values) if (go != null && go.activeSelf) active++;
        return "themeBlockedObjects=" + blockedObjects.Count + "; active=" + active;
    }

    internal static void Release()
    {
        blockedObjects.Clear();
        scannedSceneHandle = int.MinValue;
        sceneScanPasses = 0;
    }
}
