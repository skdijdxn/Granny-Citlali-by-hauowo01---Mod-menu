using System;
using System.Collections.Generic;
using System.IO;
using BepInEx;
using Il2CppInterop.Runtime;
using UnityEngine;
using UnityEngine.SceneManagement;

// Replaces Granny's Main Menu & Gameplay background music, plays LA PEACE intro audio,
// and manages 3 independent volume channels alongside Granny's Master Volume slider:
//   - MusicVolume  (PlayerPrefs "MiSide_Vol_Music")   -> Menu Musik, BG_Musik*, LA PEACE intro
//   - SfxVolume    (PlayerPrefs "MiSide_Vol_Sfx")     -> Gameplay SFX (doors, footsteps, items, ambient)
//   - CitlaliVolume(PlayerPrefs "MiSide_Vol_Citlali") -> All AudioSources on Citlali / Granny
internal static class MiSideMusic
{
    internal const string PrefMusicVol = "MiSide_Vol_Music";
    internal const string PrefSfxVol = "MiSide_Vol_Sfx";
    internal const string PrefCitlaliVol = "MiSide_Vol_Citlali";

    private static readonly HashSet<string> GameplayMusicObjects = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "BG_Musik", "BG_Musik_Nightmare", "BG_Musik_Halloween", "BG_Musik_Christmas", "BG_Musik_SpiderCellar"
    };

    private static UnityEngine.Object bundle;
    private static AudioClip menuClip, gameplayClip, laPeaceClip;
    private static GameObject laPeacePlayerGo;
    private static AudioSource laPeaceSource;
    private static bool laPeacePlayedInScene;
    private static bool laPeacePausedByMenu;
    private static bool loaded;
    private static int sceneHandle = int.MinValue;
    private static int replacedCount;

    private struct SourceVolState
    {
        internal float NativeVol;
        internal float AppliedVol;
        internal bool WasMutedByUs;
    }

    private static bool prefsLoaded;
    private static float musicVolume = 1.0f;
    private static float sfxVolume = 1.0f;
    private static float citlaliVolume = 1.0f;
    private static float nextMixTick;
    private static readonly Dictionary<int, SourceVolState> VolStates = new Dictionary<int, SourceVolState>();

    internal static Action<string> Log;

    private static void EnsurePrefsLoaded()
    {
        if (prefsLoaded) return;
        prefsLoaded = true;
        musicVolume = Mathf.Clamp01(PlayerPrefs.GetFloat(PrefMusicVol, 1.0f));
        sfxVolume = Mathf.Clamp01(PlayerPrefs.GetFloat(PrefSfxVol, 1.0f));
        citlaliVolume = Mathf.Clamp01(PlayerPrefs.GetFloat(PrefCitlaliVol, 1.0f));
        // Music is now controlled continuously by the Music Volume slider instead of the old on/off toggle.
        if (PlayerPrefs.GetInt("musikOnOff", 0) != 0)
            PlayerPrefs.SetInt("musikOnOff", 0);
    }

    internal static float MusicVolume
    {
        get { EnsurePrefsLoaded(); return musicVolume; }
        set
        {
            EnsurePrefsLoaded();
            float clamped = Mathf.Clamp01(value);
            if (Mathf.Abs(clamped - musicVolume) < 0.001f) return;
            musicVolume = clamped;
            PlayerPrefs.SetFloat(PrefMusicVol, musicVolume);
            PlayerPrefs.SetInt("musikOnOff", 0);
            PlayerPrefs.Save();
            ApplyChannelVolumesNow();
        }
    }

    internal static float SfxVolume
    {
        get { EnsurePrefsLoaded(); return sfxVolume; }
        set
        {
            EnsurePrefsLoaded();
            float clamped = Mathf.Clamp01(value);
            if (Mathf.Abs(clamped - sfxVolume) < 0.001f) return;
            sfxVolume = clamped;
            PlayerPrefs.SetFloat(PrefSfxVol, sfxVolume);
            PlayerPrefs.Save();
            ApplyChannelVolumesNow();
        }
    }

    internal static float CitlaliVolume
    {
        get { EnsurePrefsLoaded(); return citlaliVolume; }
        set
        {
            EnsurePrefsLoaded();
            float clamped = Mathf.Clamp01(value);
            if (Mathf.Abs(clamped - citlaliVolume) < 0.001f) return;
            citlaliVolume = clamped;
            PlayerPrefs.SetFloat(PrefCitlaliVol, citlaliVolume);
            PlayerPrefs.Save();
            ApplyChannelVolumesNow();
        }
    }

    private static bool EnsureLoaded()
    {
        EnsurePrefsLoaded();
        if (loaded) return menuClip != null || gameplayClip != null || laPeaceClip != null;
        string path = Path.Combine(Paths.PluginPath, "CitlaliMod", "miside-music.bundle");
        if (!File.Exists(path))
        {
            Log?.Invoke("Missing music bundle: " + path);
            loaded = true;
            return false;
        }
        bundle = NativeAssets.Load(path);
        foreach (var obj in NativeAssets.All<AudioClip>(bundle))
        {
            var clip = obj.TryCast<AudioClip>();
            if (clip == null) continue;
            clip.hideFlags = HideFlags.HideAndDontSave;
            string nm = clip.name;
            if (string.Equals(nm, "MenuMusic", StringComparison.OrdinalIgnoreCase) ||
                nm.IndexOf("Lobby", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                menuClip = clip;
            }
            else if (string.Equals(nm, "GameplayMusic", StringComparison.OrdinalIgnoreCase) ||
                     nm.IndexOf("Mila", StringComparison.OrdinalIgnoreCase) >= 0 ||
                     nm.IndexOf("Ambient", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                gameplayClip = clip;
            }
            else if (string.Equals(nm, "LaPeaceIntro", StringComparison.OrdinalIgnoreCase) ||
                     nm.IndexOf("LaPeace", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                laPeaceClip = clip;
            }
        }
        loaded = true;
        Log?.Invoke("Loaded custom music bundle: menu=" +
            (menuClip != null ? menuClip.name + "(" + menuClip.length.ToString("F1") + "s)" : "missing") +
            " gameplay=" +
            (gameplayClip != null ? gameplayClip.name + "(" + gameplayClip.length.ToString("F1") + "s)" : "missing") +
            " laPeace=" +
            (laPeaceClip != null ? laPeaceClip.name + "(" + laPeaceClip.length.ToString("F1") + "s)" : "missing"));
        return menuClip != null || gameplayClip != null || laPeaceClip != null;
    }

    private static bool IsExemptSource(AudioSource src)
    {
        if (src == null || src.gameObject == null) return true;
        string nm = src.gameObject.name;
        return nm.StartsWith("MiSide_Dejavu", StringComparison.Ordinal) ||
               nm.StartsWith("MiSide_BadEnding", StringComparison.Ordinal) ||
               nm.StartsWith("MiSide_GoodEnding", StringComparison.Ordinal) ||
               nm.StartsWith("MiSide_Achievement", StringComparison.Ordinal);
    }

    private static bool IsMusicSource(AudioSource src)
    {
        if (src == null) return false;
        string nm = src.name;
        if (string.Equals(nm, "Musik", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(nm, "MiSide_LaPeaceIntroPlayer", StringComparison.OrdinalIgnoreCase) ||
            GameplayMusicObjects.Contains(nm) ||
            nm.IndexOf("HuntMusic", StringComparison.OrdinalIgnoreCase) >= 0 ||
            nm.IndexOf("TeddyMusic", StringComparison.OrdinalIgnoreCase) >= 0 ||
            nm.IndexOf("MomSpiderHuntSound", StringComparison.OrdinalIgnoreCase) >= 0 ||
            nm.IndexOf("EscapeMusic", StringComparison.OrdinalIgnoreCase) >= 0 ||
            nm.IndexOf("EndSceneMusic", StringComparison.OrdinalIgnoreCase) >= 0 ||
            nm.IndexOf("Musik", StringComparison.OrdinalIgnoreCase) >= 0 ||
            string.Equals(nm, "Music", StringComparison.OrdinalIgnoreCase))
            return true;
        return false;
    }

    private static bool IsCitlaliSource(AudioSource src)
    {
        if (src == null) return false;
        if (src.GetComponent<GrannySounds>() != null) return true;
        Transform cur = src.transform;
        for (int depth = 0; cur != null && depth < 12; depth++)
        {
            string nm = cur.name;
            if (nm.IndexOf("HelaHuset", StringComparison.OrdinalIgnoreCase) >= 0 ||
                nm.IndexOf("MusicHolder", StringComparison.OrdinalIgnoreCase) >= 0 ||
                nm.IndexOf("BackgroundNoise", StringComparison.OrdinalIgnoreCase) >= 0)
                return false;
            if (string.Equals(nm, "Granny", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(nm, "GrannyParent", StringComparison.OrdinalIgnoreCase) ||
                nm.StartsWith("Citlali", StringComparison.OrdinalIgnoreCase) ||
                nm.IndexOf("GrannySound", StringComparison.OrdinalIgnoreCase) >= 0 ||
                nm.IndexOf("GrannyVoice", StringComparison.OrdinalIgnoreCase) >= 0 ||
                nm.IndexOf("GrannyLaugh", StringComparison.OrdinalIgnoreCase) >= 0 ||
                nm.IndexOf("GrannyFoot", StringComparison.OrdinalIgnoreCase) >= 0 ||
                nm.IndexOf("GrannyStep", StringComparison.OrdinalIgnoreCase) >= 0 ||
                nm.IndexOf("GrannyAttack", StringComparison.OrdinalIgnoreCase) >= 0)
                return true;
            cur = cur.parent;
        }
        return false;
    }

    private static void ApplyChannelVolumesNow()
    {
        EnsurePrefsLoaded();
        Scene scene = SceneManager.GetActiveScene();
        if (!scene.IsValid() || !scene.isLoaded || scene.name == "SplashScreen") return;

        // Fast no-op when all 3 channel sliders are at 100% AND nothing was previously scaled/muted!
        // Never touch fadeMusic or invent non-zero volumes for silent looping sources (e.g. MomSpiderHuntSound, FallSound, VindSound).
        bool anyChannelScaled = musicVolume < 0.999f || sfxVolume < 0.999f || citlaliVolume < 0.999f;
        if (!anyChannelScaled && VolStates.Count == 0) return;

        foreach (var src in UnityEngine.Object.FindObjectsOfType<AudioSource>())
        {
            if (src == null || IsExemptSource(src)) continue;
            if (src == laPeaceSource) continue; // handled with end fade-out in TickLaPeaceIntro

            int id = src.GetInstanceID();
            bool isMus = IsMusicSource(src);
            bool isCit = !isMus && IsCitlaliSource(src);
            float mult = isMus ? musicVolume : (isCit ? citlaliVolume : sfxVolume);

            bool hasState = VolStates.TryGetValue(id, out SourceVolState st);

            // Channel at 100%: restore only if we previously scaled/muted this source, then stop tracking it.
            if (mult >= 0.999f)
            {
                if (!hasState) continue;
                if (st.WasMutedByUs)
                    src.mute = false;
                else if (Mathf.Abs(src.volume - st.AppliedVol) <= 0.004f)
                    src.volume = st.NativeVol;
                VolStates.Remove(id);
                continue;
            }

            // Channel muted (0%): use src.mute = true so Granny's native fade scripts keep tracking true volume underneath.
            if (mult <= 0.001f)
            {
                if (hasState && !st.WasMutedByUs && Mathf.Abs(src.volume - st.AppliedVol) <= 0.004f)
                    src.volume = st.NativeVol;
                src.mute = true;
                st.NativeVol = src.volume;
                st.AppliedVol = src.volume;
                st.WasMutedByUs = true;
                VolStates[id] = st;
                continue;
            }

            // Channel partially scaled (0% < mult < 100%): preserve exact native volume (including 0.0f!).
            if (!hasState)
            {
                st = new SourceVolState
                {
                    NativeVol = src.volume,
                    AppliedVol = src.volume,
                    WasMutedByUs = false
                };
            }
            else if (st.WasMutedByUs)
            {
                src.mute = false;
                st.WasMutedByUs = false;
                st.NativeVol = src.volume;
            }
            else if (Mathf.Abs(src.volume - st.AppliedVol) > 0.004f)
            {
                // Granny's own script dynamically faded or updated src.volume -> adopt as the new native volume!
                st.NativeVol = src.volume;
            }

            float desired = Mathf.Clamp01(st.NativeVol * mult);
            if (Mathf.Abs(src.volume - desired) > 0.002f)
                src.volume = desired;
            st.AppliedVol = desired;
            VolStates[id] = st;
        }
    }

    private static bool ApplyClip(AudioSource src, AudioClip targetClip, bool ensurePlayIfMusicOn)
    {
        if (src == null || targetClip == null) return false;
        if (src.clip == targetClip)
        {
            if (Mathf.Abs(src.pitch - 1f) > 0.001f) src.pitch = 1f;
            return false;
        }
        bool wasPlaying = src.isPlaying;
        src.Stop();
        src.clip = targetClip;
        src.pitch = 1f;
        src.loop = true;
        if (wasPlaying || (ensurePlayIfMusicOn && musicVolume > 0.001f && src.enabled && src.gameObject.activeInHierarchy))
            src.Play();
        return true;
    }

    private static void CleanupLaPeacePlayer()
    {
        if (laPeacePlayerGo != null) UnityEngine.Object.Destroy(laPeacePlayerGo);
        laPeacePlayerGo = null;
        laPeaceSource = null;
        laPeacePlayedInScene = false;
        laPeacePausedByMenu = false;
    }

    private static void TryStartLaPeaceIntro(Scene scene)
    {
        if (laPeacePlayedInScene || laPeaceClip == null) return;
        if (!string.Equals(scene.name, "Scene", StringComparison.OrdinalIgnoreCase)) return;
        if (PlayerPrefs.GetInt("DiffData", 0) != 4) return; // 4 = La peace mode

        laPeacePlayedInScene = true;
        laPeacePlayerGo = new GameObject("MiSide_LaPeaceIntroPlayer");
        laPeaceSource = laPeacePlayerGo.AddComponent<AudioSource>();
        laPeaceSource.clip = laPeaceClip;
        laPeaceSource.loop = false;
        laPeaceSource.playOnAwake = false;
        laPeaceSource.spatialBlend = 0f;
        laPeaceSource.volume = 0.85f * musicVolume;
        laPeaceSource.Play();
        Log?.Invoke("Started LA PEACE intro audio (" + laPeaceClip.length.ToString("F2") + "s, 0.5s end fade-out).");
    }

    private static void TickLaPeaceIntro()
    {
        if (laPeaceSource == null) return;
        if (Time.timeScale <= 0.01f)
        {
            if (laPeaceSource.isPlaying) { laPeaceSource.Pause(); laPeacePausedByMenu = true; }
            return;
        }
        if (laPeacePausedByMenu)
        {
            laPeaceSource.UnPause();
            laPeacePausedByMenu = false;
        }
        if (!laPeaceSource.isPlaying)
        {
            if (laPeacePlayerGo != null) UnityEngine.Object.Destroy(laPeacePlayerGo);
            laPeacePlayerGo = null;
            laPeaceSource = null;
            return;
        }
        float remaining = laPeaceClip != null ? (laPeaceClip.length - laPeaceSource.time) : 0f;
        float baseVol = 0.85f * musicVolume;
        if (remaining <= 0.5f)
            laPeaceSource.volume = Mathf.Clamp01(remaining / 0.5f) * baseVol;
        else
            laPeaceSource.volume = baseVol;
    }

    internal static void Update()
    {
        if (!EnsureLoaded()) return;
        Scene scene = SceneManager.GetActiveScene();
        if (!scene.IsValid() || !scene.isLoaded || scene.name == "SplashScreen") return;
        if (scene.handle != sceneHandle)
        {
            CleanupLaPeacePlayer();
            VolStates.Clear();
            sceneHandle = scene.handle;
            replacedCount = 0;
            ApplyActiveScene(scene);
            TryStartLaPeaceIntro(scene);
            ApplyChannelVolumesNow();
        }
        TickLaPeaceIntro();
        if (Time.unscaledTime >= nextMixTick)
        {
            nextMixTick = Time.unscaledTime + 0.5f;
            ApplyChannelVolumesNow();
        }
    }

    internal static void Scan()
    {
        if (!EnsureLoaded()) return;
        Scene scene = SceneManager.GetActiveScene();
        if (!scene.IsValid() || !scene.isLoaded || scene.name == "SplashScreen") return;
        if (scene.handle != sceneHandle)
        {
            CleanupLaPeacePlayer();
            VolStates.Clear();
            sceneHandle = scene.handle;
            replacedCount = 0;
        }
        ApplyActiveScene(scene);
        TryStartLaPeaceIntro(scene);
        ApplyChannelVolumesNow();
    }

    private static void ApplyActiveScene(Scene scene)
    {
        if (string.Equals(scene.name, "Menu", StringComparison.OrdinalIgnoreCase))
        {
            if (menuClip == null) return;
            foreach (var src in UnityEngine.Object.FindObjectsOfType<AudioSource>())
            {
                if (src == null || !string.Equals(src.name, "Musik", StringComparison.OrdinalIgnoreCase)) continue;
                var pm = src.GetComponent<PlayMusic>();
                if (pm != null && pm.screenSound != menuClip) pm.screenSound = menuClip;
                if (ApplyClip(src, menuClip, true))
                {
                    replacedCount++;
                    Log?.Invoke("Replaced Main Menu music on '" + src.name + "' with 070. Lobby wait.mp3");
                }
            }
            return;
        }

        if (gameplayClip == null) return;
        int now = 0;
        foreach (var src in UnityEngine.Object.FindObjectsOfType<AudioSource>())
        {
            if (src == null || !GameplayMusicObjects.Contains(src.name)) continue;
            bool isMainBg = string.Equals(src.name, "BG_Musik", StringComparison.OrdinalIgnoreCase);
            if (ApplyClip(src, gameplayClip, isMainBg && musicVolume > 0.001f))
            {
                replacedCount++;
                now++;
            }
        }
        if (now > 0)
            Log?.Invoke("Replaced " + now + " gameplay background music track(s) with 08. Ambient - Mila.mp3");
    }

    internal static void EnsureGameplayMusicPlaying()
    {
        if (!EnsureLoaded() || gameplayClip == null) return;
        if (musicVolume <= 0.001f) return;
        Scene scene = SceneManager.GetActiveScene();
        if (!scene.IsValid() || !string.Equals(scene.name, "Scene", StringComparison.OrdinalIgnoreCase)) return;

        PlayerPrefs.SetInt("musikOnOff", 0);
        AudioListener.pause = false;

        var starter = Fast.Find<startNewDay>();
        if (starter != null && starter.musicHolder != null && !starter.musicHolder.activeSelf)
            starter.musicHolder.SetActive(true);

        // Locate ONLY main BG_Musik (NEVER touch BG_Musik_SpiderCellar or chase/hunt fadeMusic controllers!)
        AudioSource mainBg = null;
        var allSources = Resources.FindObjectsOfTypeAll(Il2CppType.Of<AudioSource>());
        if (allSources != null)
        {
            for (int i = 0; i < allSources.Length; i++)
            {
                var src = allSources[i]?.TryCast<AudioSource>();
                if (src == null || src.gameObject == null || src.gameObject.scene.handle != scene.handle) continue;
                if (string.Equals(src.name, "BG_Musik", StringComparison.OrdinalIgnoreCase))
                {
                    mainBg = src;
                    break;
                }
            }
        }
        if (mainBg != null)
        {
            Transform cur = mainBg.transform;
            while (cur != null)
            {
                if (!cur.gameObject.activeSelf) cur.gameObject.SetActive(true);
                cur = cur.parent;
            }
            // Reset fadeMusic ONLY on BG_Musik itself so it never holds BG_Musik at 0 after Dejavu!
            var fm = mainBg.GetComponent<fadeMusic>();
            if (fm != null)
            {
                fm.musicOn = true;
                fm.playMusic = true;
                fm.fading = false;
                fm.stopFade = false;
                fm.volume = 0.30f;
            }
            mainBg.enabled = true;
            mainBg.mute = false;
            if (mainBg.clip != gameplayClip) mainBg.clip = gameplayClip;
            mainBg.loop = true;
            mainBg.pitch = 1f;
            float nativeVol = 0.30f;
            float targetVol = nativeVol * musicVolume;
            mainBg.volume = targetVol;
            if (musicVolume < 0.999f)
            {
                VolStates[mainBg.GetInstanceID()] = new SourceVolState
                {
                    NativeVol = nativeVol,
                    AppliedVol = targetVol,
                    WasMutedByUs = false
                };
            }
            else
            {
                VolStates.Remove(mainBg.GetInstanceID());
            }
            if (!mainBg.isPlaying)
            {
                mainBg.Play();
                Log?.Invoke("Restored gameplay background music on BG_Musik after Dejavu (vol=" + targetVol.ToString("F2") + ").");
            }
        }
    }

    internal static string Report()
    {
        return "customMusic=" + replacedCount + "(menu=" + (menuClip != null) + ",game=" + (gameplayClip != null) + ",laPeace=" + (laPeaceClip != null) + ")";
    }

    internal static void Release()
    {
        CleanupLaPeacePlayer();
        VolStates.Clear();
        menuClip = null;
        gameplayClip = null;
        laPeaceClip = null;
        loaded = false;
        sceneHandle = int.MinValue;
        replacedCount = 0;
        if (bundle != null)
        {
            AssetBundle.Unload_Injected(bundle.m_CachedPtr, false);
            bundle = null;
        }
    }
}
