using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using BepInEx;
using HarmonyLib;
using Il2CppInterop.Runtime;
using UnityEngine;
using UnityEngine.AI;
using UnityEngine.Bindings;
using UnityEngine.Events;
using UnityEngine.SceneManagement;
using UnityEngine.UI;
using UnityEngine.Video;
using UnityStandardAssets.Characters.FirstPerson;

// Achievements system + Menu Back button + "Dejavu" + "Food poisoning" (Evil Bowl):
//  1. Main Menu "ACHIEVEMENTS" button centered cleanly between PLAY and QUIT,
//     rendered with identical MiSide uppercase typography/stroke/shadow.
//  2. Top-left "BACK" button on the post-PLAY Options screen that reverses the
//     native Menu Camera animation ("132") back up to the Main Menu.
//  3. Achievement #1 "Dejavu":
//     - 0.7s after pressing E to climb through the backyard-side window (JumpOutWindow),
//       cancels the climb and plays fullscreen "dejavu.mp4" via ManagedSpanWrapper
//       set_url_Injected (zero ReadOnlySpan calls in Unity 6 IL2CPP!).
//     - One-time per gameplay run; disables window climb E interaction until restart.
//     - After video ends, resets the exact current day (e.g. Day 3 -> Day 3) and wakes
//       the player up in bed, unlocking "Dejavu" with the 6.5s bottom-left toast.
//  4. Achievement #2 "Food poisoning" (evil bowl.blend on backyard dining table):
//     - Aiming close to the bowl shows native (E) ring + "eat" caption underneath.
//     - Pressing E hides the "Soup" mesh; 3.0s later knocks the player down with Granny's
//       hit fall-down camera effect (playerCaught.playerFallDead = true) and shows the
//       6.5s bottom-left "Food poisoning" toast.
//     - Soup automatically refills whenever a day resets or a new day begins.
internal static class MiSideAchievements
{
    internal sealed class AchievementDef
    {
        internal readonly string Id;
        internal readonly string Title;

        internal AchievementDef(string id, string title)
        {
            Id = id;
            Title = title;
        }
    }

    // Add future achievements here; Main Menu UI & persistence automatically pick them up.
    internal static readonly AchievementDef[] AllAchievements = new[]
    {
        new AchievementDef("dejavu", "Dejavu"),
        new AchievementDef("food_poisoning", "Food poisoning"),
        new AchievementDef("go_find_a_job", "Go find a job"),
        new AchievementDef("yummy", "Yummy"),
        new AchievementDef("please_close_the_fridge", "Please close the fridge"),
        new AchievementDef("what_are_you_looking_at", "WHAT ARE YOU LOOKING AT!?"),
        new AchievementDef("drunk", "Drunk"),
        new AchievementDef("highscore", "Highscore"),
        new AchievementDef("boooooom", "BOOOOOOM"),
        new AchievementDef("sparkle_plush", "Sparkle?"),
        new AchievementDef("no_more_freaky", "no more freaky"),
        new AchievementDef("are_you_here", "are you here?"),
    };

    private const string PrefPrefix = "MiSide_Ach_";
    private const string DefaultVideoPath = @"F:\animation\Granny\New animation\dejavu.mp4";
    private const float DejavuDelaySeconds = 0.7f;
    private const float VideoMaxSafetySeconds = 16.0f;
    private const float BowlInteractMaxDist = 3.15f;
    private const float FoodPoisonDelaySeconds = 3.0f;

    // White (uncompleted) -> Pink-purple ("màu hồng tím", completed)
    private static readonly Color UncompletedColor = Color.white;
    private static readonly Color CompletedColor = new Color(0.90f, 0.44f, 1.00f, 1.00f);
    private static readonly Color OutlineColor = new Color(0.14f, 0.06f, 0.20f, 0.92f);

    internal static Action<string> Log;

    // Set true during Dejavu same-day reset so SpeedrunUtilities' One-Day Mode never converts it to Game Over.
    internal static bool IsResettingSameDay { get; private set; }

    // Media payload (MIACH003): orb.mp3 PCM + 120Hz RMS envelope + crisp MiSide button/prompt/card textures
    private static bool mediaLoaded;
    private static AudioClip orbClip;
    private static AudioClip eatClip;
    private static bool eatClipLoadAttempted;
    private static AudioClip boomClip;
    private static bool boomClipLoadAttempted;

    internal static void PlayBoomSound(Vector3 worldPos)
    {
        if (!boomClipLoadAttempted)
        {
            boomClipLoadAttempted = true;
            string path = Path.Combine(Paths.PluginPath, "CitlaliMod", "miside-boom-sound.bin");
            if (File.Exists(path))
            {
                try
                {
                    using (var r = new BinaryReader(File.OpenRead(path)))
                    {
                        if (Encoding.ASCII.GetString(r.ReadBytes(8)) == "MIBOM001")
                        {
                            int sr = r.ReadInt32();
                            int count = r.ReadInt32();
                            byte[] raw = r.ReadBytes(count * 2);
                            var pcm = new float[count];
                            for (int i = 0; i < count; i++)
                            {
                                short s = (short)(raw[i * 2] | (raw[i * 2 + 1] << 8));
                                pcm[i] = s * (1f / 32768f);
                            }
                            boomClip = CreateAudioClipNoSpan("MiSide_GasExplosion", pcm, 1, sr);
                        }
                    }
                }
                catch (Exception ex) { Log?.Invoke("[BoomSound] Failed loading miside-boom-sound.bin: " + ex.Message); }
            }
        }
        if (boomClip != null)
            AudioSource.PlayClipAtPoint(boomClip, worldPos, Mathf.Clamp01(1.0f * MiSideMusic.SfxVolume));
    }

    internal static void PlayEatSound(Vector3 worldPos)
    {
        if (!eatClipLoadAttempted)
        {
            eatClipLoadAttempted = true;
            string path = Path.Combine(Paths.PluginPath, "CitlaliMod", "miside-eat-sound.bin");
            if (File.Exists(path))
            {
                try
                {
                    using (var r = new BinaryReader(File.OpenRead(path)))
                    {
                        if (Encoding.ASCII.GetString(r.ReadBytes(8)) == "MIEAT001")
                        {
                            int sr = r.ReadInt32();
                            int count = r.ReadInt32();
                            byte[] raw = r.ReadBytes(count * 2);
                            var pcm = new float[count];
                            for (int i = 0; i < count; i++)
                            {
                                short s = (short)(raw[i * 2] | (raw[i * 2 + 1] << 8));
                                pcm[i] = s * (1f / 32768f);
                            }
                            eatClip = CreateAudioClipNoSpan("MiSide_MinecraftEat", pcm, 1, sr);
                        }
                    }
                }
                catch (Exception ex) { Log?.Invoke("[EatSound] Failed loading miside-eat-sound.bin: " + ex.Message); }
            }
        }
        if (eatClip != null)
            AudioSource.PlayClipAtPoint(eatClip, worldPos, Mathf.Clamp01(0.95f * MiSideMusic.SfxVolume));
    }
    private static float orbEnvDur = 0.75f;
    private static float orbEnvFps = 120f;
    private static float[] orbEnv;
    private static Texture2D achBtnTex;
    private static Texture2D backBtnTex;
    private static Texture2D eatPromptTex;
    private static Texture2D bookLockedPromptTex;
    private static Texture2D needSafeCardPromptTex;
    private static Texture2D safeCardTex;
    private static int padlockBaseW, padlockBaseH;
    private static byte[] padlockBaseRgba;
    private static int digitGlyphW, digitGlyphH;
    private static byte[][] digitGlyphRgba;

    // Shared custom card mesh + per-run dynamic 4-digit Padlock Code + Safe administrator card
    private static Mesh sharedCardMesh;
    private static Texture2D runPadlockCardTex;
    private static Material runPadlockCardMat;
    private static Material safeCardMat;
    private static string runPadlockCodeDigits = "";
    private static string runPadlockCodeRaw = "";
    private static readonly HashSet<int> AppliedCardRendererIds = new HashSet<int>();
    private static readonly HashSet<int> AppliedShotgunColliderIds = new HashSet<int>();
    private static bool cardPrefabsPatched;
    private static bool shotgunPrefabsPatched;
    private static bool digitalPadlockLockedToPc;
    private static int itemOverrideScanPasses;
    private static float pendingDropPatchTime = -1f;
    private static startNewDay cachedStarter;
    private static bool rewardExtraDaySearched;

    // Temporary bottom-center prompt ("I should do something to unlock it" / "Need Safe administrator card" / "Need chain cutter")
    private static GameObject tempPromptGo;
    private static RawImage tempPromptImg;
    private static RectTransform tempPromptImgRt;
    private static Text tempPromptText;
    private static RectTransform tempPromptRt;
    private static CanvasGroup tempPromptGroup;
    private static float tempPromptTimer;
    private const float TempPromptDuration = 2.4f;

    // Gasoline Can on Kitchen Stove -> Explosion + Player KO + "BOOOOOOM" achievement
    private static bool gasStoveExplosionTriggeredThisDay;
    private static float gasStoveFuseTimer = -1f;
    private static Vector3 gasStoveExplosionPos;
    private static GameObject gasStovePendingCan;
    private static float gasStoveWatchdog = -1f;
    private static float gasStoveNextScanTime;
    private static float gasStoveCloseLookUntil;
    private static float nextDropPatchAllowed;
    private static float gasStoveLastKnownDay = -1f;
    private static bool gasStoveWasInBed;
    private static GameObject gasVfxRootGo;
    private static float gasVfxElapsed = -1f;
    private static Light gasVfxLight;
    private static Transform gasVfxCoreTf;
    private static Transform gasVfxShellTf;
    private static readonly List<Transform> gasVfxSmokeTfs = new List<Transform>();
    private static readonly List<Material> gasVfxMats = new List<Material>();

    // Evil Bowl binary payload (MIEBWL01)
    private sealed class BowlSubPart
    {
        internal int MatIdx;
        internal int[] Indices;
    }
    private sealed class BowlMeshPart
    {
        internal string Name;
        internal Vector3[] Verts;
        internal Vector3[] Normals;
        internal Vector2[] Uvs;
        internal BowlSubPart[] Subs;
    }
    private static bool bowlDataLoaded;
    private static Vector3 bowlWorldPos;
    private static Texture2D[] bowlTextures;
    private static BowlMeshPart[] bowlParts;

    // Scene tracking
    private static int sceneHandle = int.MinValue;
    private static int gameplaySceneHandle = int.MinValue;

    // Main Menu UI + Play/Quit/Achievements/Back unified hover + Play->Back reverse camera animation
    private static GameObject menuButtonGo;
    private static RectTransform menuButtonRt;
    private static Canvas menuButtonCanvas;
    private static RectTransform playButtonRt;
    private static Vector3 playButtonBaseScale = Vector3.one;
    private static RectTransform quitButtonRt;
    private static Vector3 quitButtonBaseScale = Vector3.one;
    private static GameObject menuPanelGo;
    internal static bool IsMenuPanelOpen => menuPanelGo != null && menuPanelGo.activeInHierarchy;
    private static GameObject resetConfirmGo;
    private static readonly List<Text> menuRowTexts = new List<Text>();
    private static GameObject backButtonGo;
    private static RectTransform backButtonRt;
    private static Canvas backButtonCanvas;
    private static ClickPlayButton cachedClickPlay;
    private static bool backAnimActive;
    private static float backAnimTimer;
    private static Animation backAnimComp;
    private static string backAnimClipName;

    // Job application puzzle -> "Go find a job" achievement (and disables original bonus day!)
    private static bool jobAchTriggeredThisRun;
    private static tavelbitTrigger cachedJobTrigger;
    private static GameObject cachedRewardExtraDayGo;

    // Dejavu run state (resets ONLY when a new gameplay Scene loads)
    internal static bool DejavuTriggeredThisRun;
    private static bool windowTriggersLocked;

    private enum DejavuPhase
    {
        None,
        DelayBeforeVideo,
        PreparingVideo,
        PlayingVideo,
    }

    private static DejavuPhase dejavuPhase = DejavuPhase.None;
    private static float dejavuTimer;
    private static PlayerWindowController activeWindowCtrl;
    private static float savedDayBeforeVideo = 1f;

    // Fullscreen VideoPlayer overlay (sRGB RenderTexture on ScreenSpaceOverlay RawImage -> 100% visible, 1:1 native color!)
    private static GameObject videoRootGo;
    private static RawImage videoSurfaceRaw;
    private static RenderTexture videoRT;
    private static VideoPlayer videoPlayer;
    private static AudioSource videoAudio;
    private static bool videoHasStarted;
    private static float restoreBgmTimer;

    // Day-1 manual same-day wake-up sequence (Day 2-6 uses native startNewDay.newDay())
    private static bool day1ResetActive;
    private static float day1ResetTimer;
    private static startNewDay day1ResetStarter;
    private static Animation day1BedAnim;
    private static bool day1FadeStarted;
    private static float sameDayGuardTimer;

    // Evil Bowl gameplay runtime state
    private static GameObject evilBowlRootGo;
    private static GameObject evilSoupGo;
    private static BoxCollider evilBowlCollider;
    private static readonly List<Mesh> spawnedBowlMeshes = new List<Mesh>();
    private static readonly List<Material> spawnedBowlMats = new List<Material>();
    private static GameObject bowlPromptRingGo;
    private static GameObject bowlPromptTextGo;
    private static bool bowlPromptVisible;
    private static bool bowlEatenThisDay;
    private static float foodPoisonTimer = -1f;
    private static float foodPoisonWatchdog = -1f;
    private static float lastKnownBowlDay = -1f;
    private static bool bowlWasInBed;

    // Top-left Achievement Toast state (exact 6.5s timeline with 0.5s left slide-in ease-out)
    private static GameObject toastRootGo;
    private static RectTransform toastCardRt;
    private static float toastStartX;
    private static float toastTargetX = 22f;
    private static CanvasGroup toastGroup;
    private static Text toastTitleText;
    private static RectTransform toastTitleRt;
    private static Image toastBorderImg;
    private static Image toastAccentImg;
    private static AudioSource toastAudio;
    private static bool toastActive;
    private static float toastElapsed;
    private static bool toastOrbPlayed;

    // ---- Persistence API ----
    internal static bool IsCompleted(string id)
    {
        return PlayerPrefs.GetInt(PrefPrefix + id, 0) == 1;
    }

    internal static bool MarkCompleted(string id)
    {
        if (IsCompleted(id)) return false;
        PlayerPrefs.SetInt(PrefPrefix + id, 1);
        PlayerPrefs.Save();
        RefreshMenuListColors();
        return true;
    }

    internal static bool UnlockYummy()
    {
        if (MarkCompleted("yummy"))
        {
            ShowAchievementToast("Yummy");
            Log?.Invoke("Gave Sweet Madame to Citlali -> unlocked 'Yummy' achievement!");
            return true;
        }
        return false;
    }

    internal static bool UnlockHighscore()
    {
        if (MarkCompleted("highscore"))
        {
            ShowAchievementToast("Highscore");
            Log?.Invoke("Hit Hilichurl Archery Target bullseye with Crossbow -> unlocked 'Highscore' achievement!");
            return true;
        }
        return false;
    }

    internal static bool UnlockPleaseCloseTheFridge()
    {
        if (MarkCompleted("please_close_the_fridge"))
        {
            ShowAchievementToast("Please close the fridge");
            Log?.Invoke("Citlali closed the open fridge -> unlocked 'Please close the fridge' achievement!");
            return true;
        }
        return false;
    }

    internal static bool UnlockWhatAreYouLookingAt()
    {
        if (MarkCompleted("what_are_you_looking_at"))
        {
            ShowAchievementToast("WHAT ARE YOU LOOKING AT!?");
            Log?.Invoke("Stared at Sandrone painting for 15s -> unlocked 'WHAT ARE YOU LOOKING AT!?' achievement!");
            return true;
        }
        return false;
    }

    internal static bool UnlockDrunk()
    {
        if (MarkCompleted("drunk"))
        {
            ShowAchievementToast("Drunk");
            Log?.Invoke("Citlali drank the wine cup -> unlocked 'Drunk' achievement!");
            return true;
        }
        return false;
    }

    internal static bool UnlockBoooooom()
    {
        if (MarkCompleted("boooooom"))
        {
            ShowAchievementToast("BOOOOOOM");
            Log?.Invoke("Gasoline Can exploded on Kitchen Stove -> unlocked 'BOOOOOOM' achievement!");
            return true;
        }
        return false;
    }

    internal static bool UnlockSparkle()
    {
        if (MarkCompleted("sparkle_plush"))
        {
            ShowAchievementToast("Sparkle?");
            Log?.Invoke("Spotted Giant Sparkle Plush in the alcove -> unlocked 'Sparkle?' achievement!");
            return true;
        }
        return false;
    }

    internal static bool UnlockNoMoreFreaky()
    {
        if (MarkCompleted("no_more_freaky"))
        {
            ShowAchievementToast("no more freaky");
            Log?.Invoke("Banished Freaky Hu Tao with Pillow in crib -> unlocked 'no more freaky' achievement!");
            return true;
        }
        return false;
    }

    internal static bool UnlockAreYouHere()
    {
        if (MarkCompleted("are_you_here"))
        {
            ShowAchievementToast("are you here?");
            Log?.Invoke("Citlali circled idle player 3 times -> unlocked 'are you here?' achievement!");
            return true;
        }
        return false;
    }

    internal static void ResetAll()
    {
        for (int i = 0; i < AllAchievements.Length; i++)
            PlayerPrefs.SetInt(PrefPrefix + AllAchievements[i].Id, 0);
        PlayerPrefs.Save();
        RefreshMenuListColors();
        Log?.Invoke("Reset all achievements to uncompleted.");
    }

    // ---- Binary Helpers ----
    private static unsafe Texture2D ReadTexture(BinaryReader reader, string name)
    {
        int width = reader.ReadInt32();
        int height = reader.ReadInt32();
        int byteCount = reader.ReadInt32();
        byte[] raw = reader.ReadBytes(byteCount);
        if (raw.Length != byteCount) throw new EndOfStreamException("Truncated texture " + name);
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

    private static unsafe AudioClip CreateAudioClipNoSpan(string clipName, float[] pcm, int channels, int sampleRate)
    {
        var clip = AudioClip.Construct_Internal();
        if (clip == null) return null;
        clip.hideFlags = HideFlags.HideAndDontSave;
        int lengthSamples = pcm.Length / Math.Max(1, channels);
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

    private static unsafe void SetVideoUrlNoSpan(VideoPlayer vp, string url)
    {
        fixed (char* ptr = url)
        {
            var span = new ManagedSpanWrapper(ptr, url.Length);
            VideoPlayer.set_url_Injected(vp.m_CachedPtr, ref span);
        }
    }

    // ---- Media Loading (MIACH003) ----
    private static byte[] ReadRawRgba(BinaryReader reader, out int w, out int h, string name)
    {
        w = reader.ReadInt32();
        h = reader.ReadInt32();
        int byteCount = reader.ReadInt32();
        byte[] raw = reader.ReadBytes(byteCount);
        if (raw.Length != byteCount) throw new EndOfStreamException("Truncated RGBA " + name);
        return raw;
    }

    private static void EnsureMediaLoaded()
    {
        if (mediaLoaded) return;
        mediaLoaded = true;
        string path = Path.Combine(Paths.PluginPath, "CitlaliMod", "miside-achievement-audio.bin");
        if (!File.Exists(path))
        {
            Log?.Invoke("Missing achievement media payload: " + path);
            return;
        }
        try
        {
            using (var reader = CitlaliAnimExtras.OpenPayloadReader(path))
            {
                string magic = Encoding.ASCII.GetString(reader.ReadBytes(8));
                if (magic != "MIACH003")
                    throw new InvalidDataException("miside-achievement-audio.bin header mismatch: " + magic);
                int sr = reader.ReadInt32();
                int ch = reader.ReadInt32();
                int sampleCount = reader.ReadInt32();
                var pcm = new float[sampleCount];
                for (int i = 0; i < sampleCount; i++) pcm[i] = reader.ReadSingle();
                orbEnvDur = reader.ReadSingle();
                orbEnvFps = reader.ReadSingle();
                int envLen = reader.ReadInt32();
                orbEnv = new float[envLen];
                for (int i = 0; i < envLen; i++) orbEnv[i] = reader.ReadSingle();

                achBtnTex = ReadTexture(reader, "MiSide_AchievementsBtnTex");
                backBtnTex = ReadTexture(reader, "MiSide_BackBtnTex");
                eatPromptTex = ReadTexture(reader, "MiSide_EatPromptTex");
                bookLockedPromptTex = ReadTexture(reader, "MiSide_BookLockedPromptTex");
                needSafeCardPromptTex = ReadTexture(reader, "MiSide_NeedSafeCardPromptTex");
                safeCardTex = ReadTexture(reader, "MiSide_SafeAdminCardTex");
                padlockBaseRgba = ReadRawRgba(reader, out padlockBaseW, out padlockBaseH, "PadlockBase");

                int dCount = reader.ReadInt32();
                digitGlyphRgba = new byte[dCount][];
                for (int d = 0; d < dCount; d++)
                    digitGlyphRgba[d] = ReadRawRgba(reader, out digitGlyphW, out digitGlyphH, "Digit_" + d);

                orbClip = CreateAudioClipNoSpan("MiSide_AchievementOrb", pcm, ch, sr);
                Log?.Invoke("Loaded achievement media (MIACH003): orb=" + sampleCount + "@" + sr + "Hz, " +
                    "safeCard=" + safeCardTex.width + "x" + safeCardTex.height +
                    ", padlockBase=" + padlockBaseW + "x" + padlockBaseH +
                    ", digits=" + dCount);
            }
        }
        catch (Exception ex)
        {
            Log?.Invoke("Failed to load achievement media: " + ex);
        }
    }

    private static bool EnsureBowlDataLoaded()
    {
        if (bowlDataLoaded) return bowlParts != null && bowlParts.Length > 0;
        bowlDataLoaded = true;
        string path = Path.Combine(Paths.PluginPath, "CitlaliMod", "miside-evil-bowl.bin");
        if (!File.Exists(path))
        {
            Log?.Invoke("Missing evil bowl payload: " + path);
            return false;
        }
        try
        {
            using (var reader = CitlaliAnimExtras.OpenPayloadReader(path))
            {
                if (Encoding.ASCII.GetString(reader.ReadBytes(8)) != "MIEBWL01")
                    throw new InvalidDataException("miside-evil-bowl.bin header mismatch");
                bowlWorldPos = new Vector3(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle());
                int texCount = reader.ReadInt32();
                bowlTextures = new Texture2D[texCount];
                for (int i = 0; i < texCount; i++)
                {
                    int nlen = reader.ReadInt32();
                    string mname = Encoding.UTF8.GetString(reader.ReadBytes(nlen));
                    bowlTextures[i] = ReadTexture(reader, "MiSide_EvilBowlTex_" + mname);
                    bowlTextures[i].wrapMode = TextureWrapMode.Repeat;
                }
                int partCount = reader.ReadInt32();
                bowlParts = new BowlMeshPart[partCount];
                for (int p = 0; p < partCount; p++)
                {
                    int nlen = reader.ReadInt32();
                    string pname = Encoding.UTF8.GetString(reader.ReadBytes(nlen));
                    int vc = reader.ReadInt32();
                    int sc = reader.ReadInt32();
                    var verts = new Vector3[vc];
                    for (int i = 0; i < vc; i++) verts[i] = new Vector3(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle());
                    var norms = new Vector3[vc];
                    for (int i = 0; i < vc; i++) norms[i] = new Vector3(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle());
                    var uvs = new Vector2[vc];
                    for (int i = 0; i < vc; i++) uvs[i] = new Vector2(reader.ReadSingle(), reader.ReadSingle());
                    var subs = new BowlSubPart[sc];
                    for (int s = 0; s < sc; s++)
                    {
                        int mid = reader.ReadInt32();
                        int ic = reader.ReadInt32();
                        var idx = new int[ic];
                        for (int k = 0; k < ic; k++) idx[k] = reader.ReadInt32();
                        subs[s] = new BowlSubPart { MatIdx = mid, Indices = idx };
                    }
                    bowlParts[p] = new BowlMeshPart
                    {
                        Name = pname,
                        Verts = verts,
                        Normals = norms,
                        Uvs = uvs,
                        Subs = subs
                    };
                }
                Log?.Invoke("Loaded evil bowl payload (MIEBWL01): parts=" + partCount + " tex=" + texCount + " pos=" + bowlWorldPos);
                return true;
            }
        }
        catch (Exception ex)
        {
            Log?.Invoke("Failed to load evil bowl payload: " + ex);
            bowlParts = null;
            return false;
        }
    }

    private static float SampleOrbBeatEnvelope(float secSinceOrbStart)
    {
        if (orbEnv == null || orbEnv.Length == 0 || secSinceOrbStart < 0f) return 0f;
        float pos = secSinceOrbStart * orbEnvFps;
        int i0 = Mathf.FloorToInt(pos);
        if (i0 >= orbEnv.Length) return 0f;
        int i1 = Mathf.Min(i0 + 1, orbEnv.Length - 1);
        float frac = pos - i0;
        return Mathf.Lerp(orbEnv[i0], orbEnv[i1], frac);
    }

    private static Font GetUiFont()
    {
        return MiSideFonts.UiFont
            ?? Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf")
            ?? Resources.GetBuiltinResource<Font>("Arial.ttf");
    }

    private static void CleanupEvilBowlScene()
    {
        if (evilBowlRootGo != null) UnityEngine.Object.Destroy(evilBowlRootGo);
        if (bowlPromptRingGo != null) UnityEngine.Object.Destroy(bowlPromptRingGo);
        if (bowlPromptTextGo != null) UnityEngine.Object.Destroy(bowlPromptTextGo);
        evilBowlRootGo = null;
        evilSoupGo = null;
        evilBowlCollider = null;
        bowlPromptRingGo = null;
        bowlPromptTextGo = null;
        bowlPromptVisible = false;
        bowlEatenThisDay = false;
        foodPoisonTimer = -1f;
        foodPoisonWatchdog = -1f;
        lastKnownBowlDay = -1f;
        bowlWasInBed = false;
        for (int i = 0; i < spawnedBowlMeshes.Count; i++)
            if (spawnedBowlMeshes[i] != null) UnityEngine.Object.Destroy(spawnedBowlMeshes[i]);
        spawnedBowlMeshes.Clear();
        for (int i = 0; i < spawnedBowlMats.Count; i++)
            if (spawnedBowlMats[i] != null) UnityEngine.Object.Destroy(spawnedBowlMats[i]);
        spawnedBowlMats.Clear();
    }

    private static void ResetSceneObjects()
    {
        menuButtonGo = null;
        menuButtonRt = null;
        menuButtonCanvas = null;
        playButtonRt = null;
        quitButtonRt = null;
        menuPanelGo = null;
        resetConfirmGo = null;
        menuRowTexts.Clear();
        backButtonGo = null;
        backButtonRt = null;
        backButtonCanvas = null;
        cachedClickPlay = null;
        backAnimActive = false;
        backAnimTimer = 0f;
        backAnimComp = null;
        backAnimClipName = null;
        cachedJobTrigger = null;
        cachedRewardExtraDayGo = null;
        cachedStarter = null;
        rewardExtraDaySearched = false;
        CleanupVideoOverlay(false);
        CleanupToast();
        CleanupEvilBowlScene();
        CleanupSandronePaintingScene();
        CleanupWestPcKeypadScene();
        CleanupTempPrompt();
        CleanupGasStoveExplosionScene();
        AppliedCardRendererIds.Clear();
        AppliedShotgunColliderIds.Clear();
        cardPrefabsPatched = false;
        shotgunPrefabsPatched = false;
        digitalPadlockLockedToPc = false;
        itemOverrideScanPasses = 0;
        pendingDropPatchTime = -1f;
        restoreBgmTimer = 0f;
        dejavuPhase = DejavuPhase.None;
        dejavuTimer = 0f;
        activeWindowCtrl = null;
        day1ResetActive = false;
        day1ResetTimer = 0f;
        day1ResetStarter = null;
        day1BedAnim = null;
        day1FadeStarted = false;
        IsResettingSameDay = false;
        sameDayGuardTimer = 0f;
        windowTriggersLocked = false;
    }

    // ---- Lifecycle Hooks (called from MiSideVisuals) ----
    internal static void Scan()
    {
        Scene scene = SceneManager.GetActiveScene();
        if (!scene.IsValid() || !scene.isLoaded || scene.name == "SplashScreen") return;
        EnsureMediaLoaded();

        if (scene.handle != sceneHandle)
        {
            ResetSceneObjects();
            sceneHandle = scene.handle;
            if (string.Equals(scene.name, "Scene", StringComparison.OrdinalIgnoreCase))
            {
                if (scene.handle != gameplaySceneHandle)
                {
                    gameplaySceneHandle = scene.handle;
                    DejavuTriggeredThisRun = false;
                    windowTriggersLocked = false;
                    jobAchTriggeredThisRun = false;
                    sandroneDoneThisRun = false;
                    westKeypadUnlockedThisRun = false;
                    RegenerateRunPadlockCodeTexture();
                }
            }
            else
            {
                gameplaySceneHandle = int.MinValue;
                DejavuTriggeredThisRun = false;
                windowTriggersLocked = false;
                jobAchTriggeredThisRun = false;
                sandroneDoneThisRun = false;
                westKeypadUnlockedThisRun = false;
            }
        }

        if (string.Equals(scene.name, "Menu", StringComparison.OrdinalIgnoreCase))
        {
            EnsureMainMenuAchievementsUI(scene.handle);
            EnsureMenuBackButton(scene.handle);
        }
        else if (string.Equals(scene.name, "Scene", StringComparison.OrdinalIgnoreCase))
        {
            if (DejavuTriggeredThisRun && !windowTriggersLocked)
                DisableBackyardWindowTriggers();
            // Run card overrides & lock DigitalPadlock to PC-only FIRST so world CodePlattaPL1..5 never shows old texture!
            if (itemOverrideScanPasses < 2 || !cardPrefabsPatched)
            {
                ApplyCardItemOverrides(scene.handle);
                ApplyShotgunHitboxFixes(scene.handle);
                if (cardPrefabsPatched) itemOverrideScanPasses++;
            }
            if (!digitalPadlockLockedToPc)
                LockFrontDoorDigitalPadlockToPcOnly(scene.handle);
            EnsureEvilBowlSpawned(scene.handle);
            EnsureSandronePaintingSpawned();
            EnsureWestPcKeypadSpawned();
        }
    }

    private static startNewDay GetCachedStarter()
    {
        if (cachedStarter == null)
            cachedStarter = Fast.Find<startNewDay>();
        return cachedStarter;
    }

    internal static void Update()
    {
        Scene scene = SceneManager.GetActiveScene();
        if (!scene.IsValid() || !scene.isLoaded || scene.name == "SplashScreen") return;

        if (scene.handle != sceneHandle)
            Scan();

        // Allow Escape to close the reset confirmation modal first, then the Main Menu Achievements panel.
        if (menuPanelGo != null && menuPanelGo.activeSelf && Input.GetKeyDown(KeyCode.Escape))
        {
            if (resetConfirmGo != null && resetConfirmGo.activeSelf)
                resetConfirmGo.SetActive(false);
            else
                menuPanelGo.SetActive(false);
        }

        if (string.Equals(scene.name, "Menu", StringComparison.OrdinalIgnoreCase))
            TickMenuButtonHoverScales();

        TickMenuBackAnimation();

        if (sameDayGuardTimer > 0f)
        {
            sameDayGuardTimer -= Time.unscaledDeltaTime;
            if (sameDayGuardTimer <= 0f)
                IsResettingSameDay = false;
        }

        if (restoreBgmTimer > 0f)
        {
            restoreBgmTimer -= Time.unscaledDeltaTime;
            if (dejavuPhase == DejavuPhase.None)
                MiSideMusic.EnsureGameplayMusicPlaying();
        }

        TickDejavuSequence();
        TickDay1SameDayReset();
        if (string.Equals(scene.name, "Scene", StringComparison.OrdinalIgnoreCase))
        {
            TickSafeCardDropNoise();
            // Catch up immediately once Citlali shading templates finish loading so world CodePlattaPL1..5
            // ALWAYS displays the new 4-digit card texture before the player ever picks it up!
            if (!cardPrefabsPatched && MiSideVisuals.HasCitlaliShadingTemplates)
                ApplyCardItemOverrides(scene.handle);
            if (!digitalPadlockLockedToPc)
                LockFrontDoorDigitalPadlockToPcOnly(scene.handle);
            if (westKeypadRootGo == null)
                EnsureWestPcKeypadSpawned();

            TickEvilBowl(scene.handle);
            TickGasolineStoveExplosion(scene.handle);
            TickSandronePainting();
            TickWestPcKeypad();
            TickJobPuzzleAndDisableBonusDay(scene.handle);
            TickTempPrompt();
            // On-demand patch for freshly dropped/activated items right after pressing Space or E (ZERO idle polling!)
            // Six whole-scene sweeps used to run on EVERY press of E or Space (doors, drawers, anything), which
            // caused a visible stutter each time. Do one pass shortly after, and don't stack them up.
            if (pendingDropPatchTime <= 0f && (Input.GetKeyDown(KeyCode.Space) || Input.GetKeyDown(KeyCode.E)))
            {
                bool dropped = Input.GetKeyDown(KeyCode.Space);
                if (dropped) MiSideLighting.ConvertNewActiveRenderers();
                pendingDropPatchTime = Mathf.Max(Time.unscaledTime + 0.05f, dropped ? 0f : nextDropPatchAllowed);
            }
            if (pendingDropPatchTime > 0f && Time.unscaledTime >= pendingDropPatchTime)
            {
                pendingDropPatchTime = -1f;
                nextDropPatchAllowed = Time.unscaledTime + 2f;
                ApplyCardItemOverrides(scene.handle);
                ApplyShotgunHitboxFixes(scene.handle);
                MiSideDoorAndCellar.RefreshDroppedPlankTextures(scene.handle);
                MiSideEnvironment.ReplaceDroppedHsrBooks();
                MiSideLighting.ConvertNewActiveRenderers();
            }
        }
        TickToast();
    }

    internal static void Release()
    {
        ResetSceneObjects();
        ReleaseSandroneAssets();
        if (orbClip != null) { UnityEngine.Object.Destroy(orbClip); orbClip = null; }
        if (boomClip != null) { UnityEngine.Object.Destroy(boomClip); boomClip = null; boomClipLoadAttempted = false; }
        if (achBtnTex != null) { UnityEngine.Object.Destroy(achBtnTex); achBtnTex = null; }
        if (backBtnTex != null) { UnityEngine.Object.Destroy(backBtnTex); backBtnTex = null; }
        if (eatPromptTex != null) { UnityEngine.Object.Destroy(eatPromptTex); eatPromptTex = null; }
        if (bookLockedPromptTex != null) { UnityEngine.Object.Destroy(bookLockedPromptTex); bookLockedPromptTex = null; }
        if (needSafeCardPromptTex != null) { UnityEngine.Object.Destroy(needSafeCardPromptTex); needSafeCardPromptTex = null; }
        if (safeCardTex != null) { UnityEngine.Object.Destroy(safeCardTex); safeCardTex = null; }
        if (runPadlockCardTex != null) { UnityEngine.Object.Destroy(runPadlockCardTex); runPadlockCardTex = null; }
        if (runPadlockCardMat != null) { UnityEngine.Object.Destroy(runPadlockCardMat); runPadlockCardMat = null; }
        if (safeCardMat != null) { UnityEngine.Object.Destroy(safeCardMat); safeCardMat = null; }
        if (sharedCardMesh != null) { UnityEngine.Object.Destroy(sharedCardMesh); sharedCardMesh = null; }
        padlockBaseRgba = null;
        digitGlyphRgba = null;
        if (bowlTextures != null)
        {
            for (int i = 0; i < bowlTextures.Length; i++)
                if (bowlTextures[i] != null) UnityEngine.Object.Destroy(bowlTextures[i]);
            bowlTextures = null;
        }
        bowlParts = null;
        bowlDataLoaded = false;
        orbEnv = null;
        mediaLoaded = false;
        sceneHandle = int.MinValue;
        gameplaySceneHandle = int.MinValue;
        DejavuTriggeredThisRun = false;
    }

    // =========================================================================
    //  1. MAIN MENU "ACHIEVEMENTS" BUTTON (EXACT PLAY/QUIT TYPOGRAPHY PARITY)
    // =========================================================================
    private static void EnsureMainMenuAchievementsUI(int activeHandle)
    {
        if (menuButtonGo != null) return;
        EnsureMediaLoaded();

        RectTransform playRt = null;
        RectTransform quitRt = null;
        var allRts = Resources.FindObjectsOfTypeAll(Il2CppType.Of<RectTransform>());
        if (allRts != null)
        {
            for (int i = 0; i < allRts.Length; i++)
            {
                var rt = allRts[i]?.TryCast<RectTransform>();
                if (rt == null || rt.gameObject == null || rt.gameObject.scene.handle != activeHandle) continue;
                if (string.Equals(rt.name, "PlayButton", StringComparison.Ordinal)) playRt = rt;
                else if (string.Equals(rt.name, "ExitGameButton", StringComparison.Ordinal)) quitRt = rt;
                if (playRt != null && quitRt != null) break;
            }
        }
        if (playRt == null || playRt.parent == null) return;

        Transform holder = playRt.parent;
        Font uiFont = GetUiFont();

        float midX = quitRt != null ? (playRt.anchoredPosition.x + quitRt.anchoredPosition.x) * 0.5f : playRt.anchoredPosition.x;
        float midY = quitRt != null ? (playRt.anchoredPosition.y + quitRt.anchoredPosition.y) * 0.5f : (playRt.anchoredPosition.y - 189f);

        menuButtonGo = new GameObject("AchievementsButton");
        menuButtonGo.layer = holder.gameObject.layer;
        menuButtonGo.transform.SetParent(holder, false);
        var btnRt = menuButtonGo.AddComponent<RectTransform>();
        btnRt.anchorMin = new Vector2(0.5f, 0.5f);
        btnRt.anchorMax = new Vector2(0.5f, 0.5f);
        btnRt.pivot = new Vector2(0.5f, 0.5f);
        btnRt.anchoredPosition = new Vector2(midX, midY);
        btnRt.localScale = Vector3.one;

        Graphic targetGraphic;
        if (achBtnTex != null)
        {
            // Exact cap-height parity with QuitText (height = 89px @ 600px tex) & PlayButton!
            const float h = 89f;
            float w = h * ((float)achBtnTex.width / Mathf.Max(1f, (float)achBtnTex.height));
            btnRt.sizeDelta = new Vector2(w, h);
            var raw = menuButtonGo.AddComponent<RawImage>();
            raw.texture = achBtnTex;
            raw.color = Color.white;
            raw.raycastTarget = true;
            targetGraphic = raw;
        }
        else
        {
            btnRt.sizeDelta = new Vector2(460f, 89f);
            var lbl = menuButtonGo.AddComponent<Text>();
            lbl.text = "ACHIEVEMENTS";
            if (uiFont != null) lbl.font = uiFont;
            lbl.fontSize = 54;
            lbl.alignment = TextAnchor.MiddleCenter;
            lbl.color = Color.white;
            lbl.raycastTarget = true;
            targetGraphic = lbl;
        }

        var btn = menuButtonGo.AddComponent<Button>();
        btn.targetGraphic = targetGraphic;
        var colors = btn.colors;
        colors.normalColor = Color.white;
        colors.highlightedColor = new Color(0.95f, 0.72f, 1.00f, 1.00f);
        colors.pressedColor = CompletedColor;
        colors.selectedColor = Color.white;
        btn.colors = colors;
        btn.onClick.AddListener(DelegateSupport.ConvertDelegate<UnityAction>(new Action(ToggleMenuAchievementsPanel)));

        Canvas rootCanvas = holder.GetComponentInParent<Canvas>();
        menuButtonRt = btnRt;
        menuButtonCanvas = rootCanvas;

        // Synchronize PLAY and QUIT hover effect (color tint + smooth 1.10x scale lerp) identically to ACHIEVEMENTS!
        playButtonRt = playRt;
        playButtonBaseScale = playRt.localScale;
        SyncNativeMenuButtonHoverColors(playRt.gameObject);
        if (quitRt != null)
        {
            quitButtonRt = quitRt;
            quitButtonBaseScale = quitRt.localScale;
            SyncNativeMenuButtonHoverColors(quitRt.gameObject);
        }

        Transform panelParent = rootCanvas != null ? rootCanvas.transform : holder.parent;
        if (panelParent != null)
            BuildAchievementsPanel(panelParent, uiFont);

        Log?.Invoke("Added Main Menu ACHIEVEMENTS button (baked MiSide texture) at (" + midX.ToString("F1") + ", " + midY.ToString("F1") + ").");
    }

    private static void SyncNativeMenuButtonHoverColors(GameObject btnGo)
    {
        if (btnGo == null) return;
        // Disable any built-in Animator on Play/Quit so its scale animation doesn't fight our unified smooth hover!
        var animtr = btnGo.GetComponent<Animator>();
        if (animtr != null) animtr.enabled = false;
        var b = btnGo.GetComponent<Button>();
        if (b != null)
        {
            b.transition = Selectable.Transition.ColorTint;
            var cb = b.colors;
            cb.normalColor = Color.white;
            cb.highlightedColor = new Color(0.95f, 0.72f, 1.00f, 1.00f);
            cb.pressedColor = CompletedColor;
            cb.selectedColor = Color.white;
            b.colors = cb;
        }
    }

    private static void LerpButtonHoverScale(RectTransform rt, Vector3 baseScale, Canvas canvas, bool blocked, float dt)
    {
        if (rt == null || rt.gameObject == null || !rt.gameObject.activeInHierarchy) return;
        bool hovered = false;
        if (!blocked)
        {
            Camera cam = (canvas != null && canvas.renderMode != RenderMode.ScreenSpaceOverlay)
                ? canvas.worldCamera : null;
            hovered = RectTransformUtility.RectangleContainsScreenPoint(rt, new Vector2(Input.mousePosition.x, Input.mousePosition.y), cam);
        }
        Vector3 target = hovered ? (baseScale * 1.10f) : baseScale;
        rt.localScale = Vector3.Lerp(rt.localScale, target, 14f * dt);
    }

    private static void TickMenuButtonHoverScales()
    {
        bool panelOpen = menuPanelGo != null && menuPanelGo.activeSelf;
        float dt = Mathf.Min(0.05f, Time.unscaledDeltaTime);

        LerpButtonHoverScale(menuButtonRt, Vector3.one, menuButtonCanvas, panelOpen, dt);
        LerpButtonHoverScale(playButtonRt, playButtonBaseScale, menuButtonCanvas, panelOpen, dt);
        LerpButtonHoverScale(quitButtonRt, quitButtonBaseScale, menuButtonCanvas, panelOpen, dt);
        LerpButtonHoverScale(backButtonRt, Vector3.one, backButtonCanvas, false, dt);
    }

    private static void BuildAchievementsPanel(Transform canvasRoot, Font uiFont)
    {
        if (menuPanelGo != null) UnityEngine.Object.Destroy(menuPanelGo);
        menuRowTexts.Clear();

        menuPanelGo = new GameObject("MiSide_AchievementsPanel");
        menuPanelGo.layer = canvasRoot.gameObject.layer;
        menuPanelGo.transform.SetParent(canvasRoot, false);
        menuPanelGo.transform.SetAsLastSibling();

        var scrimRt = menuPanelGo.AddComponent<RectTransform>();
        scrimRt.anchorMin = Vector2.zero;
        scrimRt.anchorMax = Vector2.one;
        scrimRt.offsetMin = Vector2.zero;
        scrimRt.offsetMax = Vector2.zero;
        scrimRt.localScale = Vector3.one;

        var scrimImg = menuPanelGo.AddComponent<Image>();
        scrimImg.color = new Color(0.05f, 0.02f, 0.09f, 0.72f);
        scrimImg.raycastTarget = true;

        var cardGo = new GameObject("Card");
        cardGo.layer = menuPanelGo.layer;
        cardGo.transform.SetParent(menuPanelGo.transform, false);
        var cardRt = cardGo.AddComponent<RectTransform>();
        cardRt.anchorMin = new Vector2(0.5f, 0.5f);
        cardRt.anchorMax = new Vector2(0.5f, 0.5f);
        cardRt.pivot = new Vector2(0.5f, 0.5f);
        cardRt.anchoredPosition = Vector2.zero;
        cardRt.sizeDelta = new Vector2(780f, 520f);
        cardRt.localScale = Vector3.one;

        var borderImg = cardGo.AddComponent<Image>();
        borderImg.color = new Color(0.95f, 0.85f, 1.00f, 0.95f);

        var innerGo = new GameObject("Inner");
        innerGo.layer = menuPanelGo.layer;
        innerGo.transform.SetParent(cardGo.transform, false);
        var innerRt = innerGo.AddComponent<RectTransform>();
        innerRt.anchorMin = Vector2.zero;
        innerRt.anchorMax = Vector2.one;
        innerRt.offsetMin = new Vector2(3f, 3f);
        innerRt.offsetMax = new Vector2(-3f, -3f);
        innerRt.localScale = Vector3.one;

        var innerImg = innerGo.AddComponent<Image>();
        innerImg.color = new Color(0.09f, 0.05f, 0.14f, 0.95f);

        var titleGo = new GameObject("Title");
        titleGo.layer = menuPanelGo.layer;
        titleGo.transform.SetParent(innerGo.transform, false);
        var titleRt = titleGo.AddComponent<RectTransform>();
        titleRt.anchorMin = new Vector2(0f, 1f);
        titleRt.anchorMax = new Vector2(1f, 1f);
        titleRt.pivot = new Vector2(0.5f, 1f);
        titleRt.anchoredPosition = new Vector2(0f, -14f);
        titleRt.sizeDelta = new Vector2(0f, 48f);
        titleRt.localScale = Vector3.one;

        var titleTxt = titleGo.AddComponent<Text>();
        titleTxt.text = "ACHIEVEMENTS";
        if (uiFont != null) titleTxt.font = uiFont;
        titleTxt.fontSize = 34;
        titleTxt.alignment = TextAnchor.MiddleCenter;
        titleTxt.color = Color.white;
        titleTxt.raycastTarget = false;
        var titleOut = titleGo.AddComponent<Outline>();
        titleOut.effectColor = OutlineColor;
        titleOut.effectDistance = new Vector2(1.6f, -1.6f);

        var divGo = new GameObject("Divider");
        divGo.layer = menuPanelGo.layer;
        divGo.transform.SetParent(innerGo.transform, false);
        var divRt = divGo.AddComponent<RectTransform>();
        divRt.anchorMin = new Vector2(0f, 1f);
        divRt.anchorMax = new Vector2(1f, 1f);
        divRt.pivot = new Vector2(0.5f, 1f);
        divRt.anchoredPosition = new Vector2(0f, -68f);
        divRt.sizeDelta = new Vector2(-48f, 2f);
        divRt.localScale = Vector3.one;
        var divImg = divGo.AddComponent<Image>();
        divImg.color = new Color(0.90f, 0.60f, 1.00f, 0.55f);
        divImg.raycastTarget = false;

        var listGo = new GameObject("ListContainer");
        listGo.layer = menuPanelGo.layer;
        listGo.transform.SetParent(innerGo.transform, false);
        var listRt = listGo.AddComponent<RectTransform>();
        listRt.anchorMin = new Vector2(0f, 0f);
        listRt.anchorMax = new Vector2(1f, 1f);
        listRt.offsetMin = new Vector2(28f, 84f);
        listRt.offsetMax = new Vector2(-28f, -84f);
        listRt.localScale = Vector3.one;

        // 2-column grid (718px inner width -> 351px per col, 16px col gap; 5 rows x 54px = 270px <= 286px height)
        const int cols = 2;
        const float colWidth = 351f;
        const float colGap = 16f;
        const float rowHeight = 44f;
        const float rowGap = 10f;
        for (int i = 0; i < AllAchievements.Length; i++)
        {
            var ach = AllAchievements[i];
            int col = i % cols;
            int row = i / cols;

            var rowGo = new GameObject("AchRow_" + ach.Id);
            rowGo.layer = menuPanelGo.layer;
            rowGo.transform.SetParent(listGo.transform, false);
            var rowRt = rowGo.AddComponent<RectTransform>();
            rowRt.anchorMin = new Vector2(0f, 1f);
            rowRt.anchorMax = new Vector2(0f, 1f);
            rowRt.pivot = new Vector2(0f, 1f);
            rowRt.anchoredPosition = new Vector2(col * (colWidth + colGap), -row * (rowHeight + rowGap));
            rowRt.sizeDelta = new Vector2(colWidth, rowHeight);
            rowRt.localScale = Vector3.one;

            var rowBg = rowGo.AddComponent<Image>();
            rowBg.color = new Color(1f, 1f, 1f, 0.06f);
            rowBg.raycastTarget = false;

            var txtGo = new GameObject("Text");
            txtGo.layer = menuPanelGo.layer;
            txtGo.transform.SetParent(rowGo.transform, false);
            var txtRt = txtGo.AddComponent<RectTransform>();
            txtRt.anchorMin = Vector2.zero;
            txtRt.anchorMax = Vector2.one;
            txtRt.offsetMin = new Vector2(14f, 2f);
            txtRt.offsetMax = new Vector2(-14f, -2f);
            txtRt.localScale = Vector3.one;

            var txt = txtGo.AddComponent<Text>();
            txt.text = ach.Title;
            if (uiFont != null) txt.font = uiFont;
            txt.fontSize = 20;
            txt.resizeTextForBestFit = true;
            txt.resizeTextMinSize = 13;
            txt.resizeTextMaxSize = 20;
            txt.alignment = TextAnchor.MiddleLeft;
            txt.horizontalOverflow = HorizontalWrapMode.Wrap;
            txt.verticalOverflow = VerticalWrapMode.Truncate;
            txt.color = IsCompleted(ach.Id) ? CompletedColor : UncompletedColor;
            txt.raycastTarget = false;

            var outl = txtGo.AddComponent<Outline>();
            outl.effectColor = OutlineColor;
            outl.effectDistance = new Vector2(1.2f, -1.2f);

            menuRowTexts.Add(txt);
        }

        CreatePanelButton(innerGo.transform, uiFont, "ResetButton", "Reset",
            new Vector2(-115f, 38f), new Vector2(180f, 46f),
            new Color(0.28f, 0.10f, 0.24f, 0.95f),
            new Color(0.45f, 0.16f, 0.36f, 1.00f),
            () =>
            {
                if (resetConfirmGo != null)
                {
                    resetConfirmGo.SetActive(true);
                    resetConfirmGo.transform.SetAsLastSibling();
                }
            });

        CreatePanelButton(innerGo.transform, uiFont, "CloseButton", "Close",
            new Vector2(115f, 38f), new Vector2(180f, 46f),
            new Color(0.18f, 0.12f, 0.28f, 0.95f),
            new Color(0.30f, 0.20f, 0.46f, 1.00f),
            () =>
            {
                if (resetConfirmGo != null) resetConfirmGo.SetActive(false);
                if (menuPanelGo != null) menuPanelGo.SetActive(false);
            });

        // Centered Reset Confirmation Dialog modal
        resetConfirmGo = new GameObject("ResetConfirmOverlay");
        resetConfirmGo.layer = menuPanelGo.layer;
        resetConfirmGo.transform.SetParent(menuPanelGo.transform, false);
        var confOverlayRt = resetConfirmGo.AddComponent<RectTransform>();
        confOverlayRt.anchorMin = Vector2.zero;
        confOverlayRt.anchorMax = Vector2.one;
        confOverlayRt.offsetMin = Vector2.zero;
        confOverlayRt.offsetMax = Vector2.zero;
        confOverlayRt.localScale = Vector3.one;
        var confOverlayImg = resetConfirmGo.AddComponent<Image>();
        confOverlayImg.color = new Color(0.03f, 0.01f, 0.06f, 0.65f);
        confOverlayImg.raycastTarget = true;

        var confCardGo = new GameObject("ConfirmCard");
        confCardGo.layer = menuPanelGo.layer;
        confCardGo.transform.SetParent(resetConfirmGo.transform, false);
        var confCardRt = confCardGo.AddComponent<RectTransform>();
        confCardRt.anchorMin = new Vector2(0.5f, 0.5f);
        confCardRt.anchorMax = new Vector2(0.5f, 0.5f);
        confCardRt.pivot = new Vector2(0.5f, 0.5f);
        confCardRt.anchoredPosition = Vector2.zero;
        confCardRt.sizeDelta = new Vector2(440f, 190f);
        confCardRt.localScale = Vector3.one;
        var confBorderImg = confCardGo.AddComponent<Image>();
        confBorderImg.color = new Color(0.95f, 0.85f, 1.00f, 0.98f);

        var confInnerGo = new GameObject("Inner");
        confInnerGo.layer = menuPanelGo.layer;
        confInnerGo.transform.SetParent(confCardGo.transform, false);
        var confInnerRt = confInnerGo.AddComponent<RectTransform>();
        confInnerRt.anchorMin = Vector2.zero;
        confInnerRt.anchorMax = Vector2.one;
        confInnerRt.offsetMin = new Vector2(3f, 3f);
        confInnerRt.offsetMax = new Vector2(-3f, -3f);
        confInnerRt.localScale = Vector3.one;
        var confInnerImg = confInnerGo.AddComponent<Image>();
        confInnerImg.color = new Color(0.11f, 0.06f, 0.17f, 0.98f);

        var confMsgGo = new GameObject("Message");
        confMsgGo.layer = menuPanelGo.layer;
        confMsgGo.transform.SetParent(confInnerGo.transform, false);
        var confMsgRt = confMsgGo.AddComponent<RectTransform>();
        confMsgRt.anchorMin = new Vector2(0f, 1f);
        confMsgRt.anchorMax = new Vector2(1f, 1f);
        confMsgRt.pivot = new Vector2(0.5f, 1f);
        confMsgRt.anchoredPosition = new Vector2(0f, -24f);
        confMsgRt.sizeDelta = new Vector2(-36f, 68f);
        confMsgRt.localScale = Vector3.one;
        var confMsgTxt = confMsgGo.AddComponent<Text>();
        confMsgTxt.text = "Reset all achievements?";
        if (uiFont != null) confMsgTxt.font = uiFont;
        confMsgTxt.fontSize = 26;
        confMsgTxt.alignment = TextAnchor.MiddleCenter;
        confMsgTxt.color = Color.white;
        confMsgTxt.raycastTarget = false;
        var confMsgOut = confMsgGo.AddComponent<Outline>();
        confMsgOut.effectColor = OutlineColor;
        confMsgOut.effectDistance = new Vector2(1.4f, -1.4f);

        CreatePanelButton(confInnerGo.transform, uiFont, "ConfirmYesButton", "Yes",
            new Vector2(-92f, 40f), new Vector2(146f, 44f),
            new Color(0.42f, 0.12f, 0.28f, 0.98f),
            new Color(0.62f, 0.18f, 0.42f, 1.00f),
            () =>
            {
                ResetAll();
                if (resetConfirmGo != null) resetConfirmGo.SetActive(false);
            });

        CreatePanelButton(confInnerGo.transform, uiFont, "ConfirmNoButton", "No",
            new Vector2(92f, 40f), new Vector2(146f, 44f),
            new Color(0.18f, 0.12f, 0.28f, 0.98f),
            new Color(0.30f, 0.20f, 0.46f, 1.00f),
            () =>
            {
                if (resetConfirmGo != null) resetConfirmGo.SetActive(false);
            });

        resetConfirmGo.SetActive(false);
        menuPanelGo.SetActive(false);
    }

    private static void CreatePanelButton(
        Transform parent, Font uiFont, string name, string label,
        Vector2 anchoredPos, Vector2 size, Color normalBg, Color hoverBg, Action onClick)
    {
        var go = new GameObject(name);
        go.layer = parent.gameObject.layer;
        go.transform.SetParent(parent, false);
        var rt = go.AddComponent<RectTransform>();
        rt.anchorMin = new Vector2(0.5f, 0f);
        rt.anchorMax = new Vector2(0.5f, 0f);
        rt.pivot = new Vector2(0.5f, 0.5f);
        rt.anchoredPosition = anchoredPos;
        rt.sizeDelta = size;
        rt.localScale = Vector3.one;

        var img = go.AddComponent<Image>();
        img.color = Color.white;
        img.raycastTarget = true;

        var btn = go.AddComponent<Button>();
        btn.targetGraphic = img;
        var cb = btn.colors;
        cb.normalColor = normalBg;
        cb.highlightedColor = hoverBg;
        cb.pressedColor = CompletedColor;
        cb.selectedColor = normalBg;
        btn.colors = cb;
        btn.onClick.AddListener(DelegateSupport.ConvertDelegate<UnityAction>(onClick));

        var txtGo = new GameObject("Text");
        txtGo.layer = go.layer;
        txtGo.transform.SetParent(go.transform, false);
        var txtRt = txtGo.AddComponent<RectTransform>();
        txtRt.anchorMin = Vector2.zero;
        txtRt.anchorMax = Vector2.one;
        txtRt.offsetMin = Vector2.zero;
        txtRt.offsetMax = Vector2.zero;
        txtRt.localScale = Vector3.one;

        var txt = txtGo.AddComponent<Text>();
        txt.text = label;
        if (uiFont != null) txt.font = uiFont;
        txt.fontSize = 24;
        txt.alignment = TextAnchor.MiddleCenter;
        txt.color = Color.white;
        txt.raycastTarget = false;
        var outl = txtGo.AddComponent<Outline>();
        outl.effectColor = OutlineColor;
        outl.effectDistance = new Vector2(1.2f, -1.2f);
    }

    private static void ToggleMenuAchievementsPanel()
    {
        if (menuPanelGo == null) return;
        bool next = !menuPanelGo.activeSelf;
        if (resetConfirmGo != null) resetConfirmGo.SetActive(false);
        if (next)
        {
            RefreshMenuListColors();
            menuPanelGo.transform.SetAsLastSibling();
        }
        menuPanelGo.SetActive(next);
    }

    private static void RefreshMenuListColors()
    {
        for (int i = 0; i < menuRowTexts.Count && i < AllAchievements.Length; i++)
        {
            var txt = menuRowTexts[i];
            if (txt == null) continue;
            txt.color = IsCompleted(AllAchievements[i].Id) ? CompletedColor : UncompletedColor;
        }
    }

    // =========================================================================
    //  2. BOTTOM-LEFT "BACK" BUTTON ON POST-PLAY SCREEN (MIRRORS "CONTINUE")
    // =========================================================================
    private static void EnsureMenuBackButton(int activeHandle)
    {
        if (backButtonGo != null) return;
        EnsureMediaLoaded();

        if (cachedClickPlay == null)
        {
            var allPlays = Resources.FindObjectsOfTypeAll(Il2CppType.Of<ClickPlayButton>());
            if (allPlays != null)
            {
                for (int i = 0; i < allPlays.Length; i++)
                {
                    var cp = allPlays[i]?.TryCast<ClickPlayButton>();
                    if (cp != null && cp.gameObject != null && cp.gameObject.scene.handle == activeHandle)
                    {
                        cachedClickPlay = cp;
                        break;
                    }
                }
            }
        }
        if (cachedClickPlay == null || cachedClickPlay.OptionButtons == null) return;

        // Find ContinueButton (bottom-right of Options screen) so BACK shares its exact stretched Canvas
        // and sits symmetrically at the bottom-left corner!
        RectTransform continueRt = null;
        var allRts = Resources.FindObjectsOfTypeAll(Il2CppType.Of<RectTransform>());
        if (allRts != null)
        {
            for (int i = 0; i < allRts.Length; i++)
            {
                var r = allRts[i]?.TryCast<RectTransform>();
                if (r == null || r.gameObject == null || r.gameObject.scene.handle != activeHandle) continue;
                if (string.Equals(r.name, "ContinueButton", StringComparison.Ordinal))
                {
                    continueRt = r;
                    break;
                }
            }
        }

        Transform optParent = (continueRt != null && continueRt.parent != null)
            ? continueRt.parent
            : cachedClickPlay.OptionButtons.transform;

        backButtonGo = new GameObject("MiSide_PlayBackButton");
        backButtonGo.layer = optParent.gameObject.layer;
        backButtonGo.transform.SetParent(optParent, false);
        backButtonGo.transform.SetAsLastSibling();

        var rt = backButtonGo.AddComponent<RectTransform>();
        rt.anchorMin = new Vector2(0f, 0f);
        rt.anchorMax = new Vector2(0f, 0f);
        rt.pivot = new Vector2(0.5f, 0.5f);
        float bx = continueRt != null ? Mathf.Abs(continueRt.anchoredPosition.x) : 118f;
        float by = continueRt != null ? continueRt.anchoredPosition.y : 61.8f;
        rt.anchoredPosition = new Vector2(bx, by);
        rt.localScale = Vector3.one;

        Graphic targetG;
        if (backBtnTex != null)
        {
            const float h = 44f;
            float w = h * ((float)backBtnTex.width / Mathf.Max(1f, (float)backBtnTex.height));
            rt.sizeDelta = new Vector2(w, h);
            var raw = backButtonGo.AddComponent<RawImage>();
            raw.texture = backBtnTex;
            raw.color = Color.white;
            raw.raycastTarget = true;
            targetG = raw;
        }
        else
        {
            rt.sizeDelta = new Vector2(120f, 44f);
            var txt = backButtonGo.AddComponent<Text>();
            txt.text = "BACK";
            Font f = GetUiFont();
            if (f != null) txt.font = f;
            txt.fontSize = 30;
            txt.alignment = TextAnchor.MiddleCenter;
            txt.color = Color.white;
            txt.raycastTarget = true;
            targetG = txt;
        }

        var btn = backButtonGo.AddComponent<Button>();
        btn.targetGraphic = targetG;
        var cb = btn.colors;
        cb.normalColor = Color.white;
        cb.highlightedColor = new Color(0.95f, 0.72f, 1.00f, 1.00f);
        cb.pressedColor = CompletedColor;
        cb.selectedColor = Color.white;
        btn.colors = cb;
        btn.onClick.AddListener(DelegateSupport.ConvertDelegate<UnityAction>(new Action(OnClickMenuBack)));

        backButtonRt = rt;
        backButtonCanvas = optParent.GetComponentInParent<Canvas>();
        Log?.Invoke("Added bottom-left BACK button to '" + optParent.name + "' at (" + bx.ToString("F1") + ", " + by.ToString("F1") + ").");
    }

    private static Animation FindMenuCameraAnimation(ClickPlayButton cp, out string clipName)
    {
        clipName = "132";
        Animation anim = null;
        if (cp != null && cp.animHolder != null)
            anim = cp.animHolder.GetComponent<Animation>() ?? cp.animHolder.GetComponentInChildren<Animation>(true);
        if (anim == null)
        {
            var cam = Camera.main;
            if (cam != null) anim = cam.GetComponent<Animation>();
        }
        if (anim == null) return null;

        if (anim.GetClip("132") != null)
        {
            clipName = "132";
            return anim;
        }
        if (anim.clip != null && !string.IsNullOrEmpty(anim.clip.name))
        {
            clipName = anim.clip.name;
            return anim;
        }
        return anim;
    }

    internal static void OnBeforeClickPlay(ClickPlayButton cp)
    {
        if (cp != null) cachedClickPlay = cp;
        backAnimActive = false;
        backAnimTimer = 0f;
        if (menuPanelGo != null && menuPanelGo.activeSelf) menuPanelGo.SetActive(false);
        MiSideMenuHuTao.OnPlayClicked();

        string cname;
        var anim = FindMenuCameraAnimation(cp, out cname);
        if (anim != null && !string.IsNullOrEmpty(cname))
        {
            var st = anim[cname];
            if (st != null)
            {
                st.speed = 1f;
                st.time = 0f;
            }
        }
    }

    private static void OnClickMenuBack()
    {
        if (backAnimActive || cachedClickPlay == null) return;
        MiSideMenuHuTao.OnBackClicked();

        // Play Menu click sound if available
        if (cachedClickPlay.ljudHolder != null)
        {
            var src = cachedClickPlay.ljudHolder.GetComponent<AudioSource>();
            if (src != null) src.Play();
        }

        // Hide the Options / Play screen immediately
        if (cachedClickPlay.OptionButtons != null)
            cachedClickPlay.OptionButtons.SetActive(false);

        string cname;
        var anim = FindMenuCameraAnimation(cachedClickPlay, out cname);
        float duration = 0.8f;
        if (anim != null && !string.IsNullOrEmpty(cname))
        {
            var st = anim[cname];
            if (st != null)
            {
                float len = st.length > 0.05f ? st.length : 1.0f;
                st.speed = -1f;
                st.time = len;
                anim.Play(cname);
                duration = len;
                backAnimComp = anim;
                backAnimClipName = cname;
                Log?.Invoke("Reversing Menu Camera animation '" + cname + "' (" + len.ToString("F2") + "s) back to Main Menu.");
            }
        }
        backAnimActive = true;
        backAnimTimer = duration;
    }

    private static void TickMenuBackAnimation()
    {
        if (!backAnimActive) return;
        backAnimTimer -= Time.unscaledDeltaTime;
        if (backAnimTimer > 0f) return;

        backAnimActive = false;
        if (backAnimComp != null && !string.IsNullOrEmpty(backAnimClipName))
        {
            var st = backAnimComp[backAnimClipName];
            if (st != null)
            {
                st.time = 0f;
                st.speed = 1f;
            }
            backAnimComp.Sample();
            backAnimComp.Stop();
        }
        if (cachedClickPlay != null)
        {
            cachedClickPlay.StopAllCoroutines();
            cachedClickPlay.buttonPressed = false;
            if (cachedClickPlay.allButtons != null)
                cachedClickPlay.allButtons.SetActive(true);
            if (cachedClickPlay.btn1 != null)
                cachedClickPlay.btn1.interactable = true;
        }
        Log?.Invoke("Returned to Main Menu after reversing Play camera animation.");
    }

    // =========================================================================
    //  3. "DEJAVU" ACHIEVEMENT: WINDOW TRIGGER -> 0.7s -> VIDEO -> SAME-DAY RESET
    // =========================================================================
    internal static bool OnWindowJumpOutAttempt(PlayerWindowController ctrl)
    {
        if (DejavuTriggeredThisRun)
        {
            DisableBackyardWindowTriggers();
            return false;
        }

        DejavuTriggeredThisRun = true;
        activeWindowCtrl = ctrl;
        dejavuPhase = DejavuPhase.DelayBeforeVideo;
        dejavuTimer = 0f;

        var starter = Fast.Find<startNewDay>();
        savedDayBeforeVideo = starter != null ? Mathf.Max(1f, Mathf.Round(starter.daysCounter)) : 1f;

        Log?.Invoke("Dejavu triggered on Day " + savedDayBeforeVideo.ToString("F0") +
            " -> waiting " + DejavuDelaySeconds.ToString("F2") + "s before playing dejavu.mp4.");
        return true;
    }

    private static void DisableBackyardWindowTriggers()
    {
        windowTriggersLocked = true;
        int disabled = 0;
        var allJumpOut = Resources.FindObjectsOfTypeAll(Il2CppType.Of<CanJumpOut>());
        if (allJumpOut != null)
        {
            for (int i = 0; i < allJumpOut.Length; i++)
            {
                var c = allJumpOut[i]?.TryCast<CanJumpOut>();
                if (c == null || c.gameObject == null || c.gameObject.scene.handle != sceneHandle) continue;
                c.enabled = false;
                var col = c.GetComponent<Collider>();
                if (col != null) col.enabled = false;
                c.gameObject.SetActive(false);
                disabled++;
            }
        }
        var allJumpIn = Resources.FindObjectsOfTypeAll(Il2CppType.Of<CanJumpIn>());
        if (allJumpIn != null)
        {
            for (int i = 0; i < allJumpIn.Length; i++)
            {
                var c = allJumpIn[i]?.TryCast<CanJumpIn>();
                if (c == null || c.gameObject == null || c.gameObject.scene.handle != sceneHandle) continue;
                c.enabled = false;
                var col = c.GetComponent<Collider>();
                if (col != null) col.enabled = false;
                c.gameObject.SetActive(false);
                disabled++;
            }
        }
        foreach (var od in UnityEngine.Object.FindObjectsOfType<openDoors>())
        {
            if (od == null) continue;
            od.canJumpOut = false;
            od.canJumpIn = false;
        }
        if (activeWindowCtrl != null && activeWindowCtrl.holeCollider != null)
            activeWindowCtrl.holeCollider.SetActive(true);
        if (disabled > 0)
            Log?.Invoke("Locked backyard window climb triggers (" + disabled + ") for the remainder of this gameplay run.");
    }

    private static string ResolveVideoPath()
    {
        if (File.Exists(DefaultVideoPath)) return DefaultVideoPath;
        string fallback = Path.Combine(Paths.PluginPath, "CitlaliMod", "dejavu.mp4");
        if (File.Exists(fallback)) return fallback;
        return null;
    }

    private static void TickDejavuSequence()
    {
        if (dejavuPhase == DejavuPhase.None) return;

        dejavuTimer += Time.unscaledDeltaTime;

        if (dejavuPhase == DejavuPhase.DelayBeforeVideo)
        {
            if (dejavuTimer >= DejavuDelaySeconds)
                BeginDejavuVideo();
            return;
        }

        if (dejavuPhase == DejavuPhase.PreparingVideo)
        {
            if (videoPlayer == null)
            {
                FinishDejavuVideoAndResetDay();
                return;
            }
            if (videoPlayer.isPrepared)
            {
                if (videoSurfaceRaw != null) videoSurfaceRaw.color = Color.white;
                videoPlayer.Play();
                videoHasStarted = true;
                dejavuPhase = DejavuPhase.PlayingVideo;
                dejavuTimer = 0f;
                Log?.Invoke("Playing dejavu.mp4 (sRGB RenderTexture on Overlay RawImage, len=" + videoPlayer.length.ToString("F2") + "s).");
            }
            else if (dejavuTimer >= 4.0f)
            {
                Log?.Invoke("dejavu.mp4 preparation timed out after 4s; proceeding directly to same-day reset.");
                FinishDejavuVideoAndResetDay();
            }
            return;
        }

        if (dejavuPhase == DejavuPhase.PlayingVideo)
        {
            if (videoPlayer == null)
            {
                FinishDejavuVideoAndResetDay();
                return;
            }
            // Detect video completion reliably in Unity 6 IL2CPP (isPlaying, time>=length, frame>=frameCount-2, or safety cap)
            bool finished = false;
            if (videoHasStarted && dejavuTimer > 1.2f && !videoPlayer.isPlaying)
                finished = true;
            if (!finished && videoHasStarted && videoPlayer.length > 1.0 && videoPlayer.time >= videoPlayer.length - 0.08)
                finished = true;
            if (!finished && videoHasStarted && videoPlayer.frameCount > 30 && videoPlayer.frame >= (long)videoPlayer.frameCount - 2)
                finished = true;
            if (dejavuTimer >= 13.0f || dejavuTimer >= VideoMaxSafetySeconds)
                finished = true;

            if (finished)
                FinishDejavuVideoAndResetDay();
        }
    }

    private static void BeginDejavuVideo()
    {
        Time.timeScale = 1f;
        if (activeWindowCtrl != null)
        {
            activeWindowCtrl.StopAllCoroutines();
            activeWindowCtrl.CancelInvoke();
            if (activeWindowCtrl.camIndoor != null) activeWindowCtrl.camIndoor.SetActive(false);
            if (activeWindowCtrl.camOutdoor != null) activeWindowCtrl.camOutdoor.SetActive(false);
            if (activeWindowCtrl.SoundOut != null) activeWindowCtrl.SoundOut.SetActive(false);
            if (activeWindowCtrl.SoundIn != null) activeWindowCtrl.SoundIn.SetActive(false);
            if (activeWindowCtrl.holeCollider != null) activeWindowCtrl.holeCollider.SetActive(true);
        }
        DisableBackyardWindowTriggers();
        HideBowlPrompt();

        var starter = Fast.Find<startNewDay>();
        if (starter != null)
        {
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

        string vidPath = ResolveVideoPath();
        if (string.IsNullOrEmpty(vidPath))
        {
            Log?.Invoke("dejavu.mp4 not found at " + DefaultVideoPath + "; skipping straight to same-day reset.");
            FinishDejavuVideoAndResetDay();
            return;
        }

        try
        {
            CleanupVideoOverlay(false);

            // Explicit RenderTextureReadWrite.sRGB ensures exact 1:1 sRGB -> Linear -> sRGB hardware color
            // conversion on ScreenSpaceOverlay RawImage (100% visible fullscreen + ZERO grey shadow washout!).
            videoRT = new RenderTexture(1920, 1080, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB);
            videoRT.name = "MiSide_DejavuVideoRT_sRGB";
            videoRT.Create();
            RenderTexture prevActive = RenderTexture.active;
            RenderTexture.active = videoRT;
            GL.Clear(true, true, Color.black);
            RenderTexture.active = prevActive;

            videoRootGo = new GameObject("MiSide_DejavuVideoOverlay");
            var canvas = videoRootGo.AddComponent<Canvas>();
            canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            canvas.sortingOrder = 32700;
            var scaler = videoRootGo.AddComponent<CanvasScaler>();
            scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            scaler.referenceResolution = new Vector2(1920f, 1080f);
            scaler.matchWidthOrHeight = 0.5f;

            var bgGo = new GameObject("Backdrop");
            bgGo.transform.SetParent(videoRootGo.transform, false);
            var bgRt = bgGo.AddComponent<RectTransform>();
            bgRt.anchorMin = Vector2.zero;
            bgRt.anchorMax = Vector2.one;
            bgRt.offsetMin = Vector2.zero;
            bgRt.offsetMax = Vector2.zero;
            var bgImg = bgGo.AddComponent<Image>();
            bgImg.color = Color.black;
            bgImg.raycastTarget = true;

            var rawGo = new GameObject("VideoSurface");
            rawGo.transform.SetParent(videoRootGo.transform, false);
            var rawRt = rawGo.AddComponent<RectTransform>();
            rawRt.anchorMin = Vector2.zero;
            rawRt.anchorMax = Vector2.one;
            rawRt.offsetMin = Vector2.zero;
            rawRt.offsetMax = Vector2.zero;
            videoSurfaceRaw = rawGo.AddComponent<RawImage>();
            videoSurfaceRaw.texture = videoRT;
            videoSurfaceRaw.color = Color.black; // Turns pure Color.white on Prepare completion
            videoSurfaceRaw.raycastTarget = false;

            videoAudio = videoRootGo.AddComponent<AudioSource>();
            videoAudio.playOnAwake = false;
            videoAudio.loop = false;
            videoAudio.spatialBlend = 0f;
            videoAudio.volume = 1.0f;
            videoAudio.ignoreListenerPause = true;

            videoPlayer = videoRootGo.AddComponent<VideoPlayer>();
            videoPlayer.playOnAwake = false;
            videoPlayer.isLooping = false;
            videoPlayer.skipOnDrop = false;
            videoPlayer.source = VideoSource.Url;
            // Bypass stripped ReadOnlySpan<char>.GetPinnableReference() in Unity 6 IL2CPP!
            SetVideoUrlNoSpan(videoPlayer, vidPath);
            videoPlayer.renderMode = VideoRenderMode.RenderTexture;
            videoPlayer.targetTexture = videoRT;
            videoPlayer.aspectRatio = VideoAspectRatio.FitInside;
            videoPlayer.audioOutputMode = VideoAudioOutputMode.AudioSource;
            videoPlayer.controlledAudioTrackCount = 1;
            videoPlayer.EnableAudioTrack(0, true);
            videoPlayer.SetTargetAudioSource(0, videoAudio);
            if (videoPlayer.canSetTimeUpdateMode)
                videoPlayer.timeUpdateMode = VideoTimeUpdateMode.UnscaledGameTime;

            videoHasStarted = false;
            dejavuPhase = DejavuPhase.PreparingVideo;
            dejavuTimer = 0f;
            videoPlayer.Prepare();
            Log?.Invoke("Preparing dejavu.mp4 via set_url_Injected (sRGB RenderTexture): " + vidPath);
        }
        catch (Exception ex)
        {
            Log?.Invoke("Failed to start dejavu.mp4 overlay (" + ex.Message + "); recovering via same-day reset.");
            FinishDejavuVideoAndResetDay();
        }
    }

    private static void CleanupVideoOverlay(bool restoreAudio)
    {
        if (videoPlayer != null)
        {
            try { videoPlayer.Stop(); } catch { }
            videoPlayer = null;
        }
        videoAudio = null;
        videoSurfaceRaw = null;
        if (videoRootGo != null)
        {
            UnityEngine.Object.Destroy(videoRootGo);
            videoRootGo = null;
        }
        if (videoRT != null)
        {
            try { videoRT.Release(); } catch { }
            UnityEngine.Object.Destroy(videoRT);
            videoRT = null;
        }
        videoHasStarted = false;
        if (restoreAudio)
            AudioListener.pause = false;
    }

    private static GameObject activeResetDayTextGo;
    private static Image activeResetDayImg;

    private static void FinishDejavuVideoAndResetDay()
    {
        dejavuPhase = DejavuPhase.None;
        dejavuTimer = 0f;
        Time.timeScale = 1f;
        try
        {
            if (activeWindowCtrl != null)
            {
                activeWindowCtrl.StopAllCoroutines();
                activeWindowCtrl.CancelInvoke();
                if (activeWindowCtrl.camIndoor != null) activeWindowCtrl.camIndoor.SetActive(false);
                if (activeWindowCtrl.camOutdoor != null) activeWindowCtrl.camOutdoor.SetActive(false);
            }
            CleanupVideoOverlay(true);
            DisableBackyardWindowTriggers();
            RefillEvilBowlSoup("Dejavu same-day reset");

            TriggerSameDayReset(savedDayBeforeVideo);

            // Guarantee gameplay background music resumes cleanly after Dejavu!
            restoreBgmTimer = 6.5f;
            MiSideMusic.EnsureGameplayMusicPlaying();

            if (MarkCompleted("dejavu"))
                ShowAchievementToast("Dejavu");
        }
        catch (Exception ex)
        {
            Log?.Invoke("[Dejavu] Error during post-video same-day reset (recovering Player): " + ex);
            CleanupVideoOverlay(true);
            var st = Fast.Find<startNewDay>();
            if (st != null)
            {
                if (st.playerInBed != null) st.playerInBed.SetActive(false);
                if (st.blackScreenTexture != null)
                {
                    st.blackScreenTexture.CrossFadeAlpha(0f, 0f, true);
                    if (st.blackScreenTexture.canvasRenderer != null) st.blackScreenTexture.canvasRenderer.SetAlpha(0f);
                }
                if (st.Player != null) st.Player.SetActive(true);
                if (st.crouchButton != null) st.crouchButton.SetActive(true);
                if (st.optionButton != null) st.optionButton.SetActive(true);
                if (st.mittPrick != null) st.mittPrick.SetActive(true);
            }
        }
    }

    private static void ResetPlayerAndGrannyForBedWakeup(startNewDay starter, endDay ed, bool isPractice)
    {
        if (starter == null) return;

        Vector3 startPos = (ed != null && ed.PlayerStartPos != null)
            ? ed.PlayerStartPos.position
            : new Vector3(13.75f, 20.41f, -7.16f);

        if (starter.Player != null)
        {
            var cc = starter.Player.GetComponent<CharacterController>();
            if (cc != null) cc.enabled = false;
            starter.Player.transform.position = startPos;
            starter.Player.transform.localEulerAngles = new Vector3(0f, -90f, 0f);
            if (cc != null) cc.enabled = true;

            var fps = starter.Player.GetComponent<FirstPersonController_Egen>();
            if (fps != null)
            {
                fps.playerCaught = false;
                fps.playerInFreezetrap = false;
                fps.ragdollIsHere = false;
            }
            starter.Player.SetActive(false);
        }
        if (starter.playerCam != null)
            starter.playerCam.localEulerAngles = Vector3.zero;

        if (starter.crouchButton != null) starter.crouchButton.SetActive(false);
        if (starter.optionButton != null) starter.optionButton.SetActive(false);
        if (starter.mittPrick != null) starter.mittPrick.SetActive(false);

        if (!isPractice && starter.Granny != null)
        {
            Transform[] starts = { starter.GrannyStartPos1, starter.GrannyStartPos2, starter.GrannyStartPos3, starter.GrannyStartPos4 };
            var valid = new List<Transform>(4);
            for (int i = 0; i < starts.Length; i++)
                if (starts[i] != null) valid.Add(starts[i]);
            if (valid.Count > 0)
            {
                Transform pick = valid[UnityEngine.Random.Range(0, valid.Count)];
                var nav = starter.Granny.GetComponent<NavMeshAgent>();
                if (nav != null && nav.isActiveAndEnabled && nav.isOnNavMesh)
                    nav.Warp(pick.position);
                else
                    starter.Granny.transform.position = pick.position;
                starter.Granny.transform.rotation = pick.rotation;
            }

            var ai = starter.Granny.GetComponent<EnemyAIGranny>();
            if (ai != null)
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
                ai.enabled = false;
            }
        }

        if (starter.day1Text != null) starter.day1Text.SetActive(false);
        if (starter.day2Text != null) starter.day2Text.SetActive(false);
        if (starter.day3Text != null) starter.day3Text.SetActive(false);
        if (starter.day4Text != null) starter.day4Text.SetActive(false);
        if (starter.day5Text != null) starter.day5Text.SetActive(false);
        if (starter.day5LastDayText != null) starter.day5LastDayText.SetActive(false);
        if (starter.day6Text != null) starter.day6Text.SetActive(false);
    }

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

    private static Animation StartBedWakeupClip(startNewDay starter, string clipName)
    {
        if (starter == null) return null;
        if (starter.animationHolder != null)
        {
            starter.animationHolder.SetActive(false);
            starter.animationHolder.SetActive(true);
        }
        if (starter.playerInBed != null)
        {
            starter.playerInBed.SetActive(false);
            starter.playerInBed.SetActive(true);
        }
        Animation bedAnim = starter.playerInBed != null ? FindComponentInTree<Animation>(starter.playerInBed.transform) : null;
        if (bedAnim == null && starter.animationHolder != null)
            bedAnim = FindComponentInTree<Animation>(starter.animationHolder.transform);
        if (bedAnim != null)
        {
            bedAnim.Stop();
            bedAnim.Rewind();
            if (!string.IsNullOrEmpty(clipName) && bedAnim.GetClip(clipName) != null)
            {
                var st = bedAnim[clipName];
                if (st != null)
                {
                    st.time = 0f;
                    st.speed = 1f;
                }
                bedAnim.Play(clipName);
            }
            else
            {
                bedAnim.Play();
            }
            bedAnim.Sample();
        }
        return bedAnim;
    }

    private static void TriggerSameDayReset(float targetDay)
    {
        var starter = Fast.Find<startNewDay>();
        var ed = Fast.Find<endDay>();
        if (starter == null)
        {
            Log?.Invoke("Same-day reset skipped: startNewDay not found.");
            return;
        }

        bool isPractice = PlayerPrefs.GetInt("DiffData", 0) == 4;
        starter.StopAllCoroutines();
        if (ed != null)
        {
            ed.StopAllCoroutines();
            ed.enDayStart = false;
        }
        SpeedrunUtilities.ClearPendingBedSkip();

        IsResettingSameDay = true;
        sameDayGuardTimer = 15.0f;

        ResetPlayerAndGrannyForBedWakeup(starter, ed, isPractice);

        if (starter.blackScreenTexture != null)
        {
            starter.blackScreenTexture.gameObject.SetActive(true);
            starter.blackScreenTexture.CrossFadeAlpha(1f, 0f, true);
            if (starter.blackScreenTexture.canvasRenderer != null)
                starter.blackScreenTexture.canvasRenderer.SetAlpha(1f);
        }

        // Unified deterministic same-day wake-up reset for ALL days (Day 1..5):
        // Immune to IL2CPP StartCoroutine(starter.newDay()) stalls / frozen black screen after dejavu.mp4!
        int dayNum = Mathf.Clamp(Mathf.RoundToInt(targetDay), 1, 5);
        starter.daysCounter = dayNum;
        day1BedAnim = StartBedWakeupClip(starter, "PlayerInBed");

        activeResetDayTextGo = null;
        activeResetDayImg = null;
        if (dayNum == 1) { activeResetDayTextGo = starter.day1Text; activeResetDayImg = starter.day1; }
        else if (dayNum == 2) { activeResetDayTextGo = starter.day2Text; activeResetDayImg = starter.day2; }
        else if (dayNum == 3) { activeResetDayTextGo = starter.day3Text; activeResetDayImg = starter.day3; }
        else if (dayNum == 4) { activeResetDayTextGo = starter.day4Text; activeResetDayImg = starter.day4; }
        else { activeResetDayTextGo = starter.day5LastDayText != null ? starter.day5LastDayText : starter.day5Text; activeResetDayImg = starter.day5LastDay != null ? starter.day5LastDay : starter.day5; }

        if (activeResetDayTextGo != null) activeResetDayTextGo.SetActive(true);
        if (activeResetDayImg != null)
        {
            activeResetDayImg.gameObject.SetActive(true);
            activeResetDayImg.CrossFadeAlpha(0f, 0f, true);
            if (activeResetDayImg.canvasRenderer != null) activeResetDayImg.canvasRenderer.SetAlpha(0f);
            activeResetDayImg.CrossFadeAlpha(1f, 0.9f, true);
        }
        if (starter.kliverUrBedLjud != null)
        {
            starter.kliverUrBedLjud.SetActive(false);
            starter.kliverUrBedLjud.SetActive(true);
        }
        day1ResetStarter = starter;
        day1ResetActive = true;
        day1ResetTimer = 0f;
        day1FadeStarted = false;
        Log?.Invoke("Dejavu same-day reset -> replaying deterministic Day " + dayNum + " wake-up (anim=" + (day1BedAnim != null) + ").");
    }

    private static void TickDay1SameDayReset()
    {
        if (!day1ResetActive) return;
        if (day1ResetStarter == null)
        {
            day1ResetActive = false;
            day1BedAnim = null;
            return;
        }
        // If user manually skipped bed animation with B, Player is now active -> stop cleanly.
        if (day1ResetStarter.Player != null && day1ResetStarter.Player.activeInHierarchy &&
            (day1ResetStarter.playerInBed == null || !day1ResetStarter.playerInBed.activeInHierarchy))
        {
            day1ResetActive = false;
            day1BedAnim = null;
            return;
        }

        // Use unscaledDeltaTime so nothing can ever stall or freeze the post-video wake-up!
        day1ResetTimer += Time.unscaledDeltaTime;

        // Smooth manual alpha fade of black screen from 1.2s -> 2.8s (immune to CrossFadeAlpha stalls)
        if (day1ResetStarter.blackScreenTexture != null && day1ResetStarter.blackScreenTexture.canvasRenderer != null)
        {
            float blkAlpha = day1ResetTimer < 1.2f ? 1f : Mathf.Clamp01(1f - (day1ResetTimer - 1.2f) / 1.6f);
            day1ResetStarter.blackScreenTexture.canvasRenderer.SetAlpha(blkAlpha);
        }

        if (!day1FadeStarted && day1ResetTimer >= 1.6f)
        {
            day1FadeStarted = true;
            if (activeResetDayImg != null)
                activeResetDayImg.CrossFadeAlpha(0f, 1.4f, true);
        }

        bool animFinished = day1BedAnim != null
            ? (day1ResetTimer >= 3.5f && !day1BedAnim.isPlaying)
            : (day1ResetTimer >= 11.5f);

        if (animFinished || day1ResetTimer >= 12.6f)
        {
            day1ResetActive = false;
            var s = day1ResetStarter;
            day1ResetStarter = null;
            day1BedAnim = null;

            if (activeResetDayTextGo != null) activeResetDayTextGo.SetActive(false);
            activeResetDayTextGo = null;
            activeResetDayImg = null;
            if (s.day1Text != null) s.day1Text.SetActive(false);
            if (s.day2Text != null) s.day2Text.SetActive(false);
            if (s.day3Text != null) s.day3Text.SetActive(false);
            if (s.day4Text != null) s.day4Text.SetActive(false);
            if (s.day5Text != null) s.day5Text.SetActive(false);
            if (s.day5LastDayText != null) s.day5LastDayText.SetActive(false);
            if (s.playerInBed != null) s.playerInBed.SetActive(false);
            if (s.blackScreenTexture != null)
            {
                s.blackScreenTexture.CrossFadeAlpha(0f, 0f, true);
                if (s.blackScreenTexture.canvasRenderer != null)
                    s.blackScreenTexture.canvasRenderer.SetAlpha(0f);
            }
            Time.timeScale = 1f;
            AudioListener.pause = false;
            if (s.Player != null) s.Player.SetActive(true);
            if (s.crouchButton != null) s.crouchButton.SetActive(true);
            if (s.optionButton != null) s.optionButton.SetActive(true);
            if (s.mittPrick != null) s.mittPrick.SetActive(true);
            if (s.allBedButtons != null) s.allBedButtons.SetActive(true);

            bool isPractice = PlayerPrefs.GetInt("DiffData", 0) == 4;
            if (!isPractice && s.Granny != null && s.Granny.activeInHierarchy)
            {
                var ai = s.Granny.GetComponent<EnemyAIGranny>();
                if (ai != null)
                {
                    ai.enabled = true;
                    ai.newNav();
                }
            }
            Cursor.visible = false;
            Cursor.lockState = CursorLockMode.Locked;
            Log?.Invoke("Completed deterministic same-day Dejavu bed wake-up (elapsed=" + day1ResetTimer.ToString("F2") + "s).");
        }
    }

    // =========================================================================
    //  4. EVIL BOWL ("evil bowl.blend") + "FOOD POISONING" ACHIEVEMENT
    // =========================================================================
    private static Mesh BuildDoubleSidedPartMesh(BowlMeshPart part)
    {
        int n = part.Verts.Length;
        var v2 = new Vector3[n * 2];
        var n2 = new Vector3[n * 2];
        var u2 = new Vector2[n * 2];
        for (int i = 0; i < n; i++)
        {
            v2[i] = part.Verts[i];
            n2[i] = part.Normals[i];
            u2[i] = part.Uvs[i];
            v2[n + i] = part.Verts[i];
            n2[n + i] = -part.Normals[i];
            u2[n + i] = part.Uvs[i];
        }
        var mesh = new Mesh
        {
            name = "MiSide_EvilBowlMesh_" + part.Name,
            indexFormat = v2.Length > 65535 ? UnityEngine.Rendering.IndexFormat.UInt32 : UnityEngine.Rendering.IndexFormat.UInt16
        };
        mesh.vertices = v2;
        mesh.normals = n2;
        mesh.uv = u2;
        mesh.subMeshCount = part.Subs.Length;
        for (int s = 0; s < part.Subs.Length; s++)
        {
            int[] src = part.Subs[s].Indices;
            var dst = new int[src.Length * 2];
            Array.Copy(src, 0, dst, 0, src.Length);
            for (int t = 0; t + 2 < src.Length; t += 3)
            {
                dst[src.Length + t] = n + src[t];
                dst[src.Length + t + 1] = n + src[t + 2];
                dst[src.Length + t + 2] = n + src[t + 1];
            }
            mesh.SetTriangles(dst, s);
        }
        mesh.RecalculateBounds();
        return mesh;
    }

    private static Material CreateBowlMaterial(int matIdx)
    {
        Texture2D tex = (bowlTextures != null && matIdx >= 0 && matIdx < bowlTextures.Length) ? bowlTextures[matIdx] : null;
        Material mat = MiSideVisuals.CloneCitlaliShadingMaterial("cloth", tex, "MiSide_EvilBowlMat_" + matIdx, 0.35f);
        if (mat == null)
        {
            var shader = Shader.Find("Standard") ?? Shader.Find("Unlit/Texture");
            mat = new Material(shader);
            mat.name = "MiSide_EvilBowlMat_" + matIdx;
            if (tex != null && mat.HasProperty("_MainTex")) mat.SetTexture("_MainTex", tex);
            mat.hideFlags = HideFlags.HideAndDontSave;
        }
        spawnedBowlMats.Add(mat);
        return mat;
    }

    private static void EnsureEvilBowlSpawned(int activeHandle)
    {
        if (evilBowlRootGo != null) return;
        if (!MiSideVisuals.HasCitlaliShadingTemplates) return;
        if (!EnsureBowlDataLoaded()) return;

        evilBowlRootGo = new GameObject("MiSide_EvilBowl");
        evilBowlRootGo.transform.position = bowlWorldPos;
        evilBowlRootGo.transform.rotation = Quaternion.identity;
        evilBowlRootGo.transform.localScale = Vector3.one;

        var matCache = new Dictionary<int, Material>();
        for (int p = 0; p < bowlParts.Length; p++)
        {
            var part = bowlParts[p];
            var childGo = new GameObject(string.Equals(part.Name, "soup", StringComparison.OrdinalIgnoreCase) ? "Soup" : "Bowl");
            childGo.transform.SetParent(evilBowlRootGo.transform, false);
            var mf = childGo.AddComponent<MeshFilter>();
            var mesh = BuildDoubleSidedPartMesh(part);
            spawnedBowlMeshes.Add(mesh);
            mf.sharedMesh = mesh;

            var mr = childGo.AddComponent<MeshRenderer>();
            var mats = new Material[part.Subs.Length];
            for (int s = 0; s < part.Subs.Length; s++)
            {
                int mid = part.Subs[s].MatIdx;
                if (!matCache.TryGetValue(mid, out var mat))
                {
                    mat = CreateBowlMaterial(mid);
                    matCache[mid] = mat;
                }
                mats[s] = mat;
            }
            mr.sharedMaterials = mats;

            if (string.Equals(part.Name, "soup", StringComparison.OrdinalIgnoreCase))
                evilSoupGo = childGo;
        }

        // Tight collider matching exact bowl bounds for close-up crosshair raycast
        evilBowlCollider = evilBowlRootGo.AddComponent<BoxCollider>();
        evilBowlCollider.center = new Vector3(0f, 0.36f, 0f);
        evilBowlCollider.size = new Vector3(1.18f, 0.72f, 1.02f);

        bowlEatenThisDay = false;
        var starter = Fast.Find<startNewDay>();
        lastKnownBowlDay = starter != null ? starter.daysCounter : 1f;
        bowlWasInBed = starter != null && starter.playerInBed != null && starter.playerInBed.activeInHierarchy;

        Log?.Invoke("Spawned MiSide_EvilBowl at " + bowlWorldPos + " (Soup=" + (evilSoupGo != null) + ").");
    }

    private static void RefillEvilBowlSoup(string reason)
    {
        bowlEatenThisDay = false;
        foodPoisonTimer = -1f;
        foodPoisonWatchdog = -1f;
        if (evilSoupGo != null && !evilSoupGo.activeSelf)
        {
            evilSoupGo.SetActive(true);
            Log?.Invoke("Restored Evil Bowl Soup (" + reason + ").");
        }
    }

    private static void EnsureBowlPromptUI(int activeHandle)
    {
        if (bowlPromptRingGo != null && bowlPromptTextGo != null) return;
        GameObject nativeRing = null;
        var pickup = Fast.Find<PickUp>();
        if (pickup != null && pickup.mittenRing != null)
            nativeRing = pickup.mittenRing;
        if (nativeRing == null)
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
                        nativeRing = rt.gameObject;
                        break;
                    }
                }
            }
        }
        if (nativeRing == null || nativeRing.transform.parent == null) return;
        Transform canvasParent = nativeRing.transform.parent;

        if (bowlPromptRingGo == null)
        {
            bowlPromptRingGo = UnityEngine.Object.Instantiate(nativeRing, canvasParent, false);
            bowlPromptRingGo.name = "MiSide_EvilBowlPromptRing";
            foreach (var g in bowlPromptRingGo.GetComponentsInChildren<Graphic>(true))
                if (g != null) g.raycastTarget = false;
            bowlPromptRingGo.SetActive(false);
        }

        if (bowlPromptTextGo == null)
        {
            bowlPromptTextGo = new GameObject("MiSide_EvilBowlPromptEat");
            bowlPromptTextGo.layer = canvasParent.gameObject.layer;
            bowlPromptTextGo.transform.SetParent(canvasParent, false);
            var textRt = bowlPromptTextGo.AddComponent<RectTransform>();
            textRt.anchorMin = new Vector2(0.5f, 0.5f);
            textRt.anchorMax = new Vector2(0.5f, 0.5f);
            textRt.pivot = new Vector2(0.5f, 0.5f);
            textRt.anchoredPosition = new Vector2(0f, -152f);
            textRt.localScale = Vector3.one;

            if (eatPromptTex != null)
            {
                const float h = 34.0f;
                float w = h * ((float)eatPromptTex.width / Mathf.Max(1f, (float)eatPromptTex.height));
                textRt.sizeDelta = new Vector2(w, h);
                var raw = bowlPromptTextGo.AddComponent<RawImage>();
                raw.texture = eatPromptTex;
                raw.color = Color.white;
                raw.raycastTarget = false;
            }
            else
            {
                textRt.sizeDelta = new Vector2(180f, 40f);
                var txt = bowlPromptTextGo.AddComponent<Text>();
                txt.text = "eat";
                Font f = GetUiFont();
                if (f != null) txt.font = f;
                txt.fontSize = 32;
                txt.alignment = TextAnchor.MiddleCenter;
                txt.color = Color.white;
                txt.raycastTarget = false;
            }
            bowlPromptTextGo.SetActive(false);
        }
    }

    private static void HideBowlPrompt()
    {
        if (!bowlPromptVisible) return;
        bowlPromptVisible = false;
        if (bowlPromptRingGo != null) bowlPromptRingGo.SetActive(false);
        if (bowlPromptTextGo != null) bowlPromptTextGo.SetActive(false);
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

    private static void TickEvilBowl(int activeHandle)
    {
        if (evilBowlRootGo == null) return;

        var starter = GetCachedStarter();
        bool inBed = starter == null || (starter.playerInBed != null && starter.playerInBed.activeInHierarchy);
        if (starter != null)
        {
            // Automatically refill Soup whenever a new day starts OR player resets/wakes up in bed!
            if (Mathf.Abs(starter.daysCounter - lastKnownBowlDay) > 0.1f)
            {
                lastKnownBowlDay = starter.daysCounter;
                RefillEvilBowlSoup("day changed to " + starter.daysCounter.ToString("F0"));
            }
            else if (inBed && !bowlWasInBed && bowlEatenThisDay)
            {
                RefillEvilBowlSoup("day reset / bed wake-up");
            }
            bowlWasInBed = inBed;
        }

        // Countdown after eating soup -> 3.0s later trigger Citlali-hit fall-down & Food poisoning achievement!
        if (foodPoisonTimer > 0f)
        {
            foodPoisonTimer -= Time.deltaTime;
            if (foodPoisonTimer <= 0f)
            {
                foodPoisonTimer = -1f;
                TriggerFoodPoisoningKnockdown();
            }
        }

        // Watchdog in case playerCaught.playerFallDead didn't trigger endDay (e.g. LA PEACE mode)
        if (foodPoisonWatchdog > 0f)
        {
            foodPoisonWatchdog -= Time.deltaTime;
            if (foodPoisonWatchdog <= 0f)
            {
                foodPoisonWatchdog = -1f;
                var ed = Fast.Find<endDay>();
                var fps = (starter != null && starter.Player != null) ? starter.Player.GetComponent<FirstPersonController_Egen>() : null;
                bool alreadyDying = (ed != null && ed.enDayStart) || (fps != null && fps.ragdollIsHere);
                if (!alreadyDying && ed != null)
                {
                    if (fps != null) fps.playerCaught = true;
                    ed.enDayStart = true;
                    ed.StartCoroutine(ed.EndDay());
                    Log?.Invoke("Food poisoning watchdog invoked endDay.EndDay() directly.");
                }
            }
        }

        if (bowlEatenThisDay || evilSoupGo == null || !evilSoupGo.activeSelf || inBed || dejavuPhase != DejavuPhase.None || Time.timeScale <= 0.01f)
        {
            HideBowlPrompt();
            return;
        }

        var cam = FindGameplayCamera();
        if (cam == null)
        {
            HideBowlPrompt();
            return;
        }

        Vector3 bowlCenter = evilBowlRootGo.transform.position + new Vector3(0f, 0.36f, 0f);
        float dist = Vector3.Distance(cam.transform.position, bowlCenter);
        bool aimingAtBowl = false;
        if (dist <= BowlInteractMaxDist && evilBowlCollider != null)
        {
            Ray ray = new Ray(cam.transform.position, cam.transform.forward);
            RaycastHit hit;
            if (evilBowlCollider.Raycast(ray, out hit, BowlInteractMaxDist))
                aimingAtBowl = true;
        }

        if (!aimingAtBowl)
        {
            HideBowlPrompt();
            return;
        }

        EnsureBowlPromptUI(activeHandle);
        if (!bowlPromptVisible)
        {
            bowlPromptVisible = true;
            if (bowlPromptRingGo != null) bowlPromptRingGo.SetActive(true);
            if (bowlPromptTextGo != null) bowlPromptTextGo.SetActive(true);
        }

        if (Input.GetKeyDown(KeyCode.E))
        {
            bowlEatenThisDay = true;
            if (evilSoupGo != null) evilSoupGo.SetActive(false);
            HideBowlPrompt();
            PlayEatSound(bowlCenter);
            foodPoisonTimer = FoodPoisonDelaySeconds;
            Log?.Invoke("Player ate Evil Bowl soup -> eat.wav played, Soup hidden, knocking player down in " + FoodPoisonDelaySeconds.ToString("F1") + "s.");
        }
    }

    private static void TriggerFoodPoisoningKnockdown()
    {
        if (MiSideProtection.Active)
        {
            if (MarkCompleted("food_poisoning")) ShowAchievementToast("Food poisoning");
            return;
        }
        var starter = Fast.Find<startNewDay>();
        var fps = (starter != null && starter.Player != null) ? starter.Player.GetComponent<FirstPersonController_Egen>() : null;

        if (MiSideUIExtras.IsOneDayMode && starter != null)
        {
            if (starter.playerGetExtraDay != null && starter.playerGetExtraDay.activeSelf)
                starter.playerGetExtraDay.SetActive(false);
            if (starter.daysCounter < 5f)
                starter.daysCounter = 5f;
        }

        // Find playerCaught (even if inactive in LA PEACE mode!) and trigger native hit camera-collapse!
        playerCaught pc = Fast.Find<playerCaught>();
        if (pc == null)
        {
            var allPc = Resources.FindObjectsOfTypeAll(Il2CppType.Of<playerCaught>());
            if (allPc != null)
            {
                for (int i = 0; i < allPc.Length; i++)
                {
                    var cand = allPc[i]?.TryCast<playerCaught>();
                    if (cand != null && cand.gameObject != null && cand.gameObject.scene.handle == sceneHandle)
                    {
                        pc = cand;
                        break;
                    }
                }
            }
        }

        if (fps != null) fps.playerCaught = false;
        if (pc != null)
        {
            if (!pc.gameObject.activeSelf) pc.gameObject.SetActive(true);
            if (!pc.enabled) pc.enabled = true;
            pc.playerFallDead = true;
            foodPoisonWatchdog = 0.55f;
            Log?.Invoke("Food poisoning triggered native playerCaught.playerFallDead = true.");
        }
        else
        {
            var ed = Fast.Find<endDay>();
            if (fps != null) fps.playerCaught = true;
            if (ed != null)
            {
                ed.enDayStart = true;
                ed.StartCoroutine(ed.EndDay());
            }
            Log?.Invoke("Food poisoning fallback triggered endDay.EndDay().");
        }

        if (MarkCompleted("food_poisoning"))
            ShowAchievementToast("Food poisoning");
    }

    // =========================================================================
    //  4B. GASOLINE CAN ON KITCHEN STOVE -> EXPLOSION + KO + "BOOOOOOM"
    // =========================================================================
    private static bool IsUnderHandHoldOrPlayer(Transform t)
    {
        while (t != null)
        {
            string n = t.name;
            if (string.Equals(n, "HandHoldObjects", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(n, "Player", StringComparison.OrdinalIgnoreCase))
                return true;
            t = t.parent;
        }
        return false;
    }

    private static void TickGasolineStoveExplosion(int activeHandle)
    {
        TickGasExplosionVfx();

        var starter = GetCachedStarter();
        bool inBed = starter != null && starter.playerInBed != null && starter.playerInBed.activeInHierarchy;
        if (starter != null)
        {
            float d = starter.daysCounter;
            if (gasStoveLastKnownDay < 0f) gasStoveLastKnownDay = d;
            else if (Mathf.Abs(d - gasStoveLastKnownDay) > 0.1f)
            {
                gasStoveLastKnownDay = d;
                gasStoveExplosionTriggeredThisDay = false;
                gasStoveFuseTimer = -1f;
                gasStovePendingCan = null;
            }
        }
        if (inBed && !gasStoveWasInBed)
        {
            gasStoveExplosionTriggeredThisDay = false;
            gasStoveFuseTimer = -1f;
            gasStovePendingCan = null;
        }
        gasStoveWasInBed = inBed;

        if (gasStoveWatchdog > 0f)
        {
            gasStoveWatchdog -= Time.deltaTime;
            if (gasStoveWatchdog <= 0f)
            {
                gasStoveWatchdog = -1f;
                var ed = Fast.Find<endDay>();
                var fps = (starter != null && starter.Player != null) ? starter.Player.GetComponent<FirstPersonController_Egen>() : null;
                bool alreadyDying = (ed != null && ed.enDayStart) || (fps != null && fps.ragdollIsHere);
                if (!alreadyDying && ed != null)
                {
                    if (fps != null) fps.playerCaught = true;
                    ed.enDayStart = true;
                    ed.StartCoroutine(ed.EndDay());
                    Log?.Invoke("[BOOOOOOM] Watchdog invoked endDay.EndDay() directly.");
                }
            }
        }

        if (gasStoveFuseTimer > 0f)
        {
            gasStoveFuseTimer -= Time.deltaTime;
            if (gasStoveFuseTimer <= 0f)
            {
                gasStoveFuseTimer = -1f;
                ExecuteGasolineStoveExplosion();
            }
            return;
        }

        if (gasStoveExplosionTriggeredThisDay || inBed || dejavuPhase != DejavuPhase.None || Time.timeScale <= 0.01f)
            return;

        // Only a can that was just dropped can land on the stove, so look closely for a few seconds after a drop
        // and otherwise barely at all. (Each look checks every physics object in the house.)
        if (Input.GetKeyDown(KeyCode.Space) || Input.GetKeyDown(KeyCode.E))
        {
            gasStoveNextScanTime = 0f;
            gasStoveCloseLookUntil = Time.time + 4f;
        }

        if (Time.time < gasStoveNextScanTime)
            return;
        gasStoveNextScanTime = Time.time + (Time.time < gasStoveCloseLookUntil ? 0.22f : 2.5f);

        // Scan world Gasoline Can objects (Bensindunk_PL1..5 or any active world Bensindunk*)
        // Kitchen Stove bounds (OvenRackPos=(18.364, 13.805, -0.370), stovetop Y~15.23)
        GameObject hitCan = null;
        Vector3 hitPos = Vector3.zero;
        for (int idx = 1; idx <= 5; idx++)
        {
            var go = GameObject.Find("Bensindunk_PL" + idx);
            if (go == null || !go.activeInHierarchy || IsUnderHandHoldOrPlayer(go.transform)) continue;
            Vector3 p = go.transform.position;
            if (p.x >= 17.10f && p.x <= 19.65f && p.y >= 13.20f && p.y <= 16.75f && p.z >= -1.65f && p.z <= 0.95f)
            {
                hitCan = go;
                hitPos = p;
                break;
            }
        }
        if (hitCan == null)
        {
            var allRbs = UnityEngine.Object.FindObjectsOfType<Rigidbody>();
            if (allRbs != null)
            {
                for (int i = 0; i < allRbs.Length; i++)
                {
                    var rb = allRbs[i];
                    if (rb == null || rb.gameObject == null || !rb.gameObject.activeInHierarchy) continue;
                    string n = rb.gameObject.name;
                    if (!n.StartsWith("Bensindunk", StringComparison.OrdinalIgnoreCase) &&
                        !n.StartsWith("Gasoline", StringComparison.OrdinalIgnoreCase))
                        continue;
                    if (IsUnderHandHoldOrPlayer(rb.transform)) continue;
                    Vector3 p = rb.transform.position;
                    if (p.x >= 17.10f && p.x <= 19.65f && p.y >= 13.20f && p.y <= 16.75f && p.z >= -1.65f && p.z <= 0.95f)
                    {
                        hitCan = rb.gameObject;
                        hitPos = p;
                        break;
                    }
                }
            }
        }

        if (hitCan != null)
        {
            gasStoveExplosionTriggeredThisDay = true;
            gasStovePendingCan = hitCan;
            gasStoveExplosionPos = hitPos + Vector3.up * 0.25f;
            gasStoveFuseTimer = 0.28f;
            Log?.Invoke("[BOOOOOOM] Gasoline Can (" + hitCan.name + ") dropped on Kitchen Stove at " + hitPos.ToString("F2") + " -> detonating!");
        }
    }

    private static void ExecuteGasolineStoveExplosion()
    {
        if (gasStovePendingCan != null)
            gasStovePendingCan.SetActive(false);
        gasStovePendingCan = null;

        PlayBoomSound(gasStoveExplosionPos);
        SpawnGasExplosionVfx(gasStoveExplosionPos);

        // Ensure custom held items are dropped cleanly on KO
        MiSideWineCup.ForceDropOnPlayerKo();
        MiSideLivingRoomTV.ForceDropOnPlayerKo();
        MiSideCooking.ForceDropOnPlayerKo();
        MiSideEnvironment.ForceDropKitchenKnifeOnKo();

        TriggerGasolineExplosionKnockdown();
        UnlockBoooooom();
    }

    private static void SpawnGasExplosionVfx(Vector3 center)
    {
        CleanupGasExplosionVfxOnly();

        gasVfxRootGo = new GameObject("MiSide_GasStoveExplosionVfx");
        gasVfxRootGo.transform.position = center;
        gasVfxElapsed = 0f;

        Shader sh = Shader.Find("Sprites/Default") ?? Shader.Find("Unlit/Color") ?? Shader.Find("Standard");

        GameObject MakeBlob(string name, Vector3 offset, Color col, float scale)
        {
            var g = GameObject.CreatePrimitive(PrimitiveType.Sphere);
            g.name = name;
            g.transform.SetParent(gasVfxRootGo.transform, false);
            g.transform.localPosition = offset;
            g.transform.localScale = Vector3.one * scale;
            var c = g.GetComponent<Collider>();
            if (c != null) UnityEngine.Object.Destroy(c);
            var mr = g.GetComponent<MeshRenderer>();
            if (mr != null)
            {
                var m = new Material(sh) { name = "MiSide_Boom_" + name, hideFlags = HideFlags.HideAndDontSave };
                if (m.HasProperty("_Color")) m.SetColor("_Color", col);
                if (m.HasProperty("_BaseColor")) m.SetColor("_BaseColor", col);
                m.renderQueue = 3100;
                mr.sharedMaterial = m;
                mr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                mr.receiveShadows = false;
                gasVfxMats.Add(m);
            }
            return g;
        }

        gasVfxCoreTf = MakeBlob("Core", Vector3.zero, new Color(1.0f, 0.96f, 0.72f, 0.98f), 0.45f).transform;
        gasVfxShellTf = MakeBlob("Fireball", Vector3.zero, new Color(1.0f, 0.36f, 0.05f, 0.85f), 0.75f).transform;

        Vector3[] smokeDirs =
        {
            new Vector3(0.45f, 0.35f, 0.25f),
            new Vector3(-0.42f, 0.40f, 0.30f),
            new Vector3(0.28f, 0.45f, -0.40f),
            new Vector3(-0.35f, 0.30f, -0.35f),
            new Vector3(0.0f, 0.65f, 0.0f),
        };
        for (int i = 0; i < smokeDirs.Length; i++)
        {
            var sg = MakeBlob("Smoke_" + i, smokeDirs[i] * 0.3f, new Color(0.18f, 0.14f, 0.12f, 0.72f), 0.55f);
            gasVfxSmokeTfs.Add(sg.transform);
        }

        var lGo = new GameObject("ExplosionLight");
        lGo.transform.SetParent(gasVfxRootGo.transform, false);
        lGo.transform.localPosition = new Vector3(0f, 0.35f, 0f);
        gasVfxLight = lGo.AddComponent<Light>();
        gasVfxLight.type = LightType.Point;
        gasVfxLight.color = new Color(1.0f, 0.52f, 0.14f);
        gasVfxLight.intensity = 9.0f;
        gasVfxLight.range = 18.0f;
    }

    private static void TickGasExplosionVfx()
    {
        if (gasVfxRootGo == null || gasVfxElapsed < 0f) return;
        gasVfxElapsed += Time.deltaTime;
        const float dur = 1.45f;
        float t = Mathf.Clamp01(gasVfxElapsed / dur);
        if (t >= 1f)
        {
            CleanupGasExplosionVfxOnly();
            return;
        }

        if (gasVfxCoreTf != null)
            gasVfxCoreTf.localScale = Vector3.one * Mathf.Lerp(0.55f, 3.4f, Mathf.Pow(t, 0.45f));
        if (gasVfxShellTf != null)
            gasVfxShellTf.localScale = Vector3.one * Mathf.Lerp(0.85f, 5.2f, Mathf.Pow(t, 0.55f));
        for (int i = 0; i < gasVfxSmokeTfs.Count; i++)
        {
            var tf = gasVfxSmokeTfs[i];
            if (tf == null) continue;
            tf.localPosition += new Vector3(0f, 1.35f * Time.deltaTime, 0f);
            tf.localScale = Vector3.one * Mathf.Lerp(0.6f, 2.8f, t);
        }
        if (gasVfxLight != null)
            gasVfxLight.intensity = Mathf.Lerp(9.5f, 0f, Mathf.Pow(t, 0.6f));

        for (int i = 0; i < gasVfxMats.Count; i++)
        {
            var m = gasVfxMats[i];
            if (m == null || !m.HasProperty("_Color")) continue;
            Color c = m.GetColor("_Color");
            c.a = Mathf.Clamp01((1f - t) * (i < 2 ? 1.15f : 0.78f));
            m.SetColor("_Color", c);
        }
    }

    private static void CleanupGasExplosionVfxOnly()
    {
        gasVfxElapsed = -1f;
        gasVfxLight = null;
        gasVfxCoreTf = null;
        gasVfxShellTf = null;
        gasVfxSmokeTfs.Clear();
        if (gasVfxRootGo != null) { UnityEngine.Object.Destroy(gasVfxRootGo); gasVfxRootGo = null; }
        for (int i = 0; i < gasVfxMats.Count; i++)
            if (gasVfxMats[i] != null) UnityEngine.Object.Destroy(gasVfxMats[i]);
        gasVfxMats.Clear();
    }

    private static void CleanupGasStoveExplosionScene()
    {
        gasStoveExplosionTriggeredThisDay = false;
        gasStoveFuseTimer = -1f;
        gasStovePendingCan = null;
        gasStoveWatchdog = -1f;
        gasStoveNextScanTime = 0f;
        gasStoveCloseLookUntil = 0f;
        gasStoveLastKnownDay = -1f;
        gasStoveWasInBed = false;
        CleanupGasExplosionVfxOnly();
    }

    private static void TriggerGasolineExplosionKnockdown()
    {
        if (MiSideProtection.Active) return;
        var starter = Fast.Find<startNewDay>();
        var fps = (starter != null && starter.Player != null) ? starter.Player.GetComponent<FirstPersonController_Egen>() : null;

        if (MiSideUIExtras.IsOneDayMode && starter != null)
        {
            if (starter.playerGetExtraDay != null && starter.playerGetExtraDay.activeSelf)
                starter.playerGetExtraDay.SetActive(false);
            if (starter.daysCounter < 5f)
                starter.daysCounter = 5f;
        }

        playerCaught pc = Fast.Find<playerCaught>();
        if (pc == null)
        {
            var allPc = Resources.FindObjectsOfTypeAll(Il2CppType.Of<playerCaught>());
            if (allPc != null)
            {
                for (int i = 0; i < allPc.Length; i++)
                {
                    var cand = allPc[i]?.TryCast<playerCaught>();
                    if (cand != null && cand.gameObject != null && cand.gameObject.scene.handle == sceneHandle)
                    {
                        pc = cand;
                        break;
                    }
                }
            }
        }

        if (fps != null) fps.playerCaught = false;
        if (pc != null)
        {
            if (!pc.gameObject.activeSelf) pc.gameObject.SetActive(true);
            if (!pc.enabled) pc.enabled = true;
            pc.playerFallDead = true;
            gasStoveWatchdog = 0.55f;
            Log?.Invoke("[BOOOOOOM] Triggered native playerCaught.playerFallDead = true.");
        }
        else
        {
            var ed = Fast.Find<endDay>();
            if (fps != null) fps.playerCaught = true;
            if (ed != null)
            {
                ed.enDayStart = true;
                ed.StartCoroutine(ed.EndDay());
            }
            Log?.Invoke("[BOOOOOOM] Fallback triggered endDay.EndDay().");
        }
    }

    // =========================================================================
    //  4B. JOB APPLICATION PUZZLE -> "GO FIND A JOB" ACHIEVEMENT & NO BONUS DAY
    // =========================================================================
    private static void TickJobPuzzleAndDisableBonusDay(int activeHandle)
    {
        // Permanently disable Granny's original bonus-day reward when completing the picture!
        // NOTE: starter.playerGetExtraDay / GrannyRewardedExtraDay can have activeSelf == true at scene start
        // (under an inactive parent), so NEVER treat it as a trigger for the achievement!
        var starter = GetCachedStarter();
        if (starter != null && starter.playerGetExtraDay != null && starter.playerGetExtraDay.activeSelf)
            starter.playerGetExtraDay.SetActive(false);
        if (!rewardExtraDaySearched && cachedRewardExtraDayGo == null)
        {
            rewardExtraDaySearched = true;
            cachedRewardExtraDayGo = GameObject.Find("GrannyRewardedExtraDay");
        }
        if (cachedRewardExtraDayGo != null && cachedRewardExtraDayGo.activeSelf)
            cachedRewardExtraDayGo.SetActive(false);

        if (jobAchTriggeredThisRun) return;

        if (cachedJobTrigger == null)
            cachedJobTrigger = Fast.Find<tavelbitTrigger>();

        // Strictly require all 4 actual placed puzzle pieces (TB1OnPlace..TB4OnPlace, all inactive at start)
        if (cachedJobTrigger != null &&
            cachedJobTrigger.tb1Ram != null && cachedJobTrigger.tb1Ram.activeInHierarchy &&
            cachedJobTrigger.tb2Ram != null && cachedJobTrigger.tb2Ram.activeInHierarchy &&
            cachedJobTrigger.tb3Ram != null && cachedJobTrigger.tb3Ram.activeInHierarchy &&
            cachedJobTrigger.tb4Ram != null && cachedJobTrigger.tb4Ram.activeInHierarchy)
        {
            jobAchTriggeredThisRun = true;
            if (MarkCompleted("go_find_a_job"))
                ShowAchievementToast("Go find a job");
            Log?.Invoke("All 4 Job Application pieces assembled (TB1OnPlace..TB4OnPlace) -> unlocked 'Go find a job' (bonus day disabled).");
        }
    }

    // =========================================================================
    //  5. BOTTOM-LEFT ACHIEVEMENT TOAST (EXACT 6.5s ANIMATION TIMELINE)
    //     0.0 - 0.5s: opacity 0 -> 1 (white)
    //     0.5 - 1.0s: hold (no keyframes)
    //     1.0 - 1.5s: beat to orb.mp3 + color white -> pink-purple
    //     1.5 - 6.0s: hold (no keyframes)
    //     6.0 - 6.5s: fade out 1 -> 0 and disappear
    // =========================================================================
    internal static void ShowAchievementToast(string title)
    {
        EnsureMediaLoaded();
        CleanupToast();

        Font uiFont = GetUiFont();

        toastRootGo = new GameObject("MiSide_AchievementToast");
        var canvas = toastRootGo.AddComponent<Canvas>();
        canvas.renderMode = RenderMode.ScreenSpaceOverlay;
        canvas.sortingOrder = 32600;
        var scaler = toastRootGo.AddComponent<CanvasScaler>();
        scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
        scaler.referenceResolution = new Vector2(1920f, 1080f);
        scaler.matchWidthOrHeight = 0.5f;

        float cardWidth = title != null && title.Length > 10 ? 530f : 440f;

        // Top-left anchored card positioned cleanly below the "TIME:" counter!
        var cardGo = new GameObject("Card");
        cardGo.transform.SetParent(toastRootGo.transform, false);
        var cardRt = cardGo.AddComponent<RectTransform>();
        cardRt.anchorMin = new Vector2(0f, 1f);
        cardRt.anchorMax = new Vector2(0f, 1f);
        cardRt.pivot = new Vector2(0f, 1f);
        cardRt.anchoredPosition = new Vector2(22f, -76f);
        cardRt.sizeDelta = new Vector2(cardWidth, 114f);
        cardRt.localScale = Vector3.one;

        toastGroup = cardGo.AddComponent<CanvasGroup>();
        toastGroup.alpha = 0f;
        toastGroup.interactable = false;
        toastGroup.blocksRaycasts = false;

        toastBorderImg = cardGo.AddComponent<Image>();
        toastBorderImg.color = new Color(1f, 1f, 1f, 0.85f);
        toastBorderImg.raycastTarget = false;

        var innerGo = new GameObject("Inner");
        innerGo.transform.SetParent(cardGo.transform, false);
        var innerRt = innerGo.AddComponent<RectTransform>();
        innerRt.anchorMin = Vector2.zero;
        innerRt.anchorMax = Vector2.one;
        innerRt.offsetMin = new Vector2(3f, 3f);
        innerRt.offsetMax = new Vector2(-3f, -3f);
        innerRt.localScale = Vector3.one;
        var innerImg = innerGo.AddComponent<Image>();
        innerImg.color = new Color(0.08f, 0.04f, 0.13f, 0.92f);
        innerImg.raycastTarget = false;

        var accentGo = new GameObject("AccentBar");
        accentGo.transform.SetParent(innerGo.transform, false);
        var accentRt = accentGo.AddComponent<RectTransform>();
        accentRt.anchorMin = new Vector2(0f, 0f);
        accentRt.anchorMax = new Vector2(0f, 1f);
        accentRt.pivot = new Vector2(0f, 0.5f);
        accentRt.anchoredPosition = Vector2.zero;
        accentRt.sizeDelta = new Vector2(9f, 0f);
        accentRt.localScale = Vector3.one;
        toastAccentImg = accentGo.AddComponent<Image>();
        toastAccentImg.color = Color.white;
        toastAccentImg.raycastTarget = false;

        var headerGo = new GameObject("Header");
        headerGo.transform.SetParent(innerGo.transform, false);
        var headerRt = headerGo.AddComponent<RectTransform>();
        headerRt.anchorMin = new Vector2(0f, 1f);
        headerRt.anchorMax = new Vector2(1f, 1f);
        headerRt.pivot = new Vector2(0f, 1f);
        headerRt.anchoredPosition = new Vector2(24f, -10f);
        headerRt.sizeDelta = new Vector2(-34f, 26f);
        headerRt.localScale = Vector3.one;
        var headerTxt = headerGo.AddComponent<Text>();
        headerTxt.text = "ACHIEVEMENT";
        if (uiFont != null) headerTxt.font = uiFont;
        headerTxt.fontSize = 18;
        headerTxt.alignment = TextAnchor.MiddleLeft;
        headerTxt.color = new Color(0.92f, 0.85f, 1.00f, 0.88f);
        headerTxt.raycastTarget = false;

        var titleGo = new GameObject("Title");
        titleGo.transform.SetParent(innerGo.transform, false);
        toastTitleRt = titleGo.AddComponent<RectTransform>();
        toastTitleRt.anchorMin = new Vector2(0f, 0f);
        toastTitleRt.anchorMax = new Vector2(1f, 1f);
        toastTitleRt.pivot = new Vector2(0.22f, 0.5f);
        toastTitleRt.offsetMin = new Vector2(24f, 8f);
        toastTitleRt.offsetMax = new Vector2(-16f, -32f);
        toastTitleRt.localScale = Vector3.one;

        toastTitleText = titleGo.AddComponent<Text>();
        toastTitleText.text = title;
        if (uiFont != null) toastTitleText.font = uiFont;
        toastTitleText.fontSize = 46;
        toastTitleText.alignment = TextAnchor.MiddleLeft;
        toastTitleText.horizontalOverflow = HorizontalWrapMode.Overflow;
        toastTitleText.verticalOverflow = VerticalWrapMode.Overflow;
        toastTitleText.color = UncompletedColor;
        toastTitleText.raycastTarget = false;

        // Dynamically size card width to measured title preferredWidth (+ generous right padding) so long/uppercase titles NEVER overflow!
        float measuredW = Mathf.Max(toastTitleText.preferredWidth, (title != null ? title.Length : 0) * 29.5f);
        float finalCardWidth = Mathf.Max(440f, measuredW + 104f);
        cardRt.sizeDelta = new Vector2(finalCardWidth, 114f);
        toastCardRt = cardRt;
        toastTargetX = 22f;
        toastStartX = -(finalCardWidth + 48f);
        cardRt.anchoredPosition = new Vector2(toastStartX, -76f);

        var titleOut = titleGo.AddComponent<Outline>();
        titleOut.effectColor = OutlineColor;
        titleOut.effectDistance = new Vector2(2.2f, -2.2f);

        toastAudio = toastRootGo.AddComponent<AudioSource>();
        toastAudio.playOnAwake = false;
        toastAudio.loop = false;
        toastAudio.spatialBlend = 0f;
        toastAudio.volume = 1.0f;
        toastAudio.ignoreListenerPause = true;

        toastActive = true;
        toastElapsed = 0f;
        toastOrbPlayed = false;
        Log?.Invoke("Showing bottom-left achievement toast: " + title);
    }

    private static void TickToast()
    {
        if (!toastActive || toastGroup == null || toastTitleText == null || toastTitleRt == null) return;

        toastElapsed += Time.unscaledDeltaTime;
        float t = toastElapsed;

        if (t < 0.5f)
        {
            float u = Mathf.Clamp01(t / 0.5f);
            float easeOut = 1f - (1f - u) * (1f - u) * (1f - u);
            if (toastCardRt != null)
                toastCardRt.anchoredPosition = new Vector2(Mathf.Lerp(toastStartX, toastTargetX, easeOut), -76f);
            toastGroup.alpha = Mathf.Clamp01(u * 2.5f);
            toastTitleText.color = UncompletedColor;
            toastTitleRt.localScale = Vector3.one;
            if (toastAccentImg != null) toastAccentImg.color = UncompletedColor;
            if (toastBorderImg != null) toastBorderImg.color = new Color(1f, 1f, 1f, 0.85f);
        }
        else if (t < 1.0f)
        {
            if (toastCardRt != null)
                toastCardRt.anchoredPosition = new Vector2(toastTargetX, -76f);
            toastGroup.alpha = 1f;
            toastTitleText.color = UncompletedColor;
            toastTitleRt.localScale = Vector3.one;
        }
        else if (t < 1.5f)
        {
            if (!toastOrbPlayed)
            {
                toastOrbPlayed = true;
                if (toastAudio != null && orbClip != null)
                {
                    toastAudio.clip = orbClip;
                    toastAudio.Play();
                }
            }
            toastGroup.alpha = 1f;
            float u = Mathf.Clamp01((t - 1.0f) / 0.5f);
            Color curCol = Color.Lerp(UncompletedColor, CompletedColor, u);
            toastTitleText.color = curCol;
            if (toastAccentImg != null) toastAccentImg.color = curCol;
            if (toastBorderImg != null) toastBorderImg.color = new Color(curCol.r, curCol.g, curCol.b, 0.90f);

            float env = SampleOrbBeatEnvelope(t - 1.0f);
            float taper = 1f - Mathf.SmoothStep(0.80f, 1.0f, u);
            float scale = 1f + 0.30f * env * taper;
            toastTitleRt.localScale = new Vector3(scale, scale, 1f);
        }
        else if (t < 6.0f)
        {
            toastGroup.alpha = 1f;
            toastTitleText.color = CompletedColor;
            toastTitleRt.localScale = Vector3.one;
            if (toastAccentImg != null) toastAccentImg.color = CompletedColor;
            if (toastBorderImg != null) toastBorderImg.color = new Color(CompletedColor.r, CompletedColor.g, CompletedColor.b, 0.90f);
        }
        else if (t < 6.5f)
        {
            toastGroup.alpha = 1f - Mathf.Clamp01((t - 6.0f) / 0.5f);
            toastTitleText.color = CompletedColor;
            toastTitleRt.localScale = Vector3.one;
        }
        else
        {
            CleanupToast();
        }
    }

    private static void CleanupToast()
    {
        toastActive = false;
        toastElapsed = 0f;
        toastOrbPlayed = false;
        toastGroup = null;
        toastCardRt = null;
        toastTitleText = null;
        toastTitleRt = null;
        toastBorderImg = null;
        toastAccentImg = null;
        toastAudio = null;
        if (toastRootGo != null)
        {
            UnityEngine.Object.Destroy(toastRootGo);
            toastRootGo = null;
        }
    }

    // =========================================================================
    //  6. INTERACTIVE SANDRONE PAINTING + "WHAT ARE YOU LOOKING AT!?" ACHIEVEMENT
    //     Room Below Main Front Door South Wall (2.60, 11.35 eye-level, -8.24, facing +Z)
    // =========================================================================
    private const float SandroneStareSeconds = 15.0f;
    private const float SandroneMaxDistance = 6.8f;
    private static readonly Vector3 SandroneWallPos = new Vector3(2.60f, 11.35f, -8.24f);
    private const float SandroneArtW = 1.35f;   // Exact 3:4 aspect ratio (1.35 / 1.80 = 0.75) matching 1080x1440 & 400x533!
    private const float SandroneArtH = 1.80f;

    private static bool sandroneAssetsLoaded;
    private static Texture2D sandrone1Tex;
    private static Texture2D sandrone2Tex;
    private static Texture2D[] sandroneGifFrames;
    private static float[] sandroneGifDurs;
    private static Texture2D sandroneFrameWhiteTex;

    private static GameObject sandroneRootGo;
    private static Material sandroneArtMat;
    private static Material sandroneFrameMat;
    private static Mesh sandroneArtMesh;
    private static Mesh sandroneFrameMesh;
    private static bool sandroneDoneThisRun;
    private static bool sandronePlayingGif;
    private static float sandroneStareTimer;
    private static float sandroneLookAwayGrace;
    private static int sandroneGifIdx;
    private static float sandroneGifFrameTimer;

    private static unsafe Texture2D ReadSandroneTex(BinaryReader r, string name, int w, int h, int byteCount)
    {
        byte[] raw = r.ReadBytes(byteCount);
        if (raw.Length != byteCount) throw new EndOfStreamException("Truncated MISND001 texture " + name);
        var tex = new Texture2D(w, h, TextureFormat.RGBA32, false)
        {
            name = name,
            wrapMode = TextureWrapMode.Clamp,
            filterMode = FilterMode.Bilinear,
            anisoLevel = 4,
            hideFlags = HideFlags.HideAndDontSave
        };
        fixed (byte* ptr = raw)
            tex.LoadRawTextureData((IntPtr)ptr, raw.Length);
        tex.Apply(false, false);
        return tex;
    }

    private static bool EnsureSandroneLoaded()
    {
        if (sandroneAssetsLoaded) return sandrone1Tex != null && sandrone2Tex != null;
        sandroneAssetsLoaded = true;
        string path = Path.Combine(Paths.PluginPath, "CitlaliMod", "miside-sandrone.bin");
        if (!File.Exists(path))
        {
            Log?.Invoke("[Sandrone] Missing payload: " + path);
            return false;
        }
        try
        {
            // MISND002 is gzip-compressed (opened via CitlaliAnimExtras.MModelOpen which auto-detects gzip vs raw!)
            BinaryReader r = CitlaliAnimExtras.MModelOpen != null
                ? (BinaryReader)CitlaliAnimExtras.MModelOpen.Invoke(null, new object[] { path })
                : new BinaryReader(File.OpenRead(path), Encoding.UTF8, false);
            using (r)
            {
                string mg = Encoding.ASCII.GetString(r.ReadBytes(8));
                if (mg != "MISND002" && mg != "MISND001")
                    throw new InvalidDataException("miside-sandrone.bin header mismatch: " + mg);
                int w1 = r.ReadInt32(), h1 = r.ReadInt32(), l1 = r.ReadInt32();
                sandrone1Tex = ReadSandroneTex(r, "MiSide_Sandrone1", w1, h1, l1);
                int w2 = r.ReadInt32(), h2 = r.ReadInt32(), l2 = r.ReadInt32();
                sandrone2Tex = ReadSandroneTex(r, "MiSide_Sandrone2", w2, h2, l2);
                int fc = r.ReadInt32(), gw = r.ReadInt32(), gh = r.ReadInt32();
                sandroneGifFrames = new Texture2D[fc];
                sandroneGifDurs = new float[fc];
                for (int i = 0; i < fc; i++)
                {
                    sandroneGifDurs[i] = Mathf.Max(0.02f, r.ReadSingle());
                    int fl = r.ReadInt32();
                    sandroneGifFrames[i] = ReadSandroneTex(r, "MiSide_SandroneGif_" + i, gw, gh, fl);
                }
            }
            Log?.Invoke("[Sandrone] Loaded full-res MISND002: still=" + sandrone1Tex.width + "x" + sandrone1Tex.height +
                ", gif=" + (sandroneGifFrames != null ? sandroneGifFrames.Length : 0) + "x" +
                (sandroneGifFrames != null && sandroneGifFrames.Length > 0 ? (sandroneGifFrames[0].width + "x" + sandroneGifFrames[0].height) : "0"));
            return true;
        }
        catch (Exception ex)
        {
            Log?.Invoke("[Sandrone] Load error: " + ex);
            return false;
        }
    }

    private static void AddBoxToLists(List<Vector3> verts, List<Vector3> norms, List<Vector2> uvs, List<int> tris,
        float x0, float y0, float z0, float x1, float y1, float z1)
    {
        Vector3[] fVerts = new[]
        {
            // +Z front
            new Vector3(x1,y0,z1), new Vector3(x1,y1,z1), new Vector3(x0,y1,z1), new Vector3(x0,y0,z1),
            // -Z back
            new Vector3(x0,y0,z0), new Vector3(x0,y1,z0), new Vector3(x1,y1,z0), new Vector3(x1,y0,z0),
            // +X left (from viewer)
            new Vector3(x1,y0,z0), new Vector3(x1,y1,z0), new Vector3(x1,y1,z1), new Vector3(x1,y0,z1),
            // -X right (from viewer)
            new Vector3(x0,y0,z1), new Vector3(x0,y1,z1), new Vector3(x0,y1,z0), new Vector3(x0,y0,z0),
            // +Y top
            new Vector3(x0,y1,z0), new Vector3(x0,y1,z1), new Vector3(x1,y1,z1), new Vector3(x1,y1,z0),
            // -Y bottom
            new Vector3(x0,y0,z1), new Vector3(x0,y0,z0), new Vector3(x1,y0,z0), new Vector3(x1,y0,z1),
        };
        Vector3[] fNorms = new[]
        {
            Vector3.forward, Vector3.back, Vector3.right, Vector3.left, Vector3.up, Vector3.down
        };
        for (int f = 0; f < 6; f++)
        {
            int b = verts.Count;
            for (int k = 0; k < 4; k++)
            {
                verts.Add(fVerts[f * 4 + k]);
                norms.Add(fNorms[f]);
            }
            uvs.Add(new Vector2(0f, 0f)); uvs.Add(new Vector2(0f, 1f));
            uvs.Add(new Vector2(1f, 1f)); uvs.Add(new Vector2(1f, 0f));
            tris.Add(b + 0); tris.Add(b + 1); tris.Add(b + 2);
            tris.Add(b + 0); tris.Add(b + 2); tris.Add(b + 3);
        }
    }

    private static Material CreateSandroneMaterial(string matName, Texture2D tex, Color tint)
    {
        Material tpl = null;
        if (MiSideEnvironment.Materials != null)
            MiSideEnvironment.Materials.TryGetValue("Door Wooden 1", out tpl);
        var mat = tpl != null
            ? new Material(tpl)
            : new Material(Shader.Find("Standard") ?? Shader.Find("Unlit/Texture"));
        mat.name = matName;
        mat.hideFlags = HideFlags.HideAndDontSave;
        if (tex != null)
        {
            if (mat.HasProperty("_MainTex")) { mat.SetTexture("_MainTex", tex); mat.SetTextureScale("_MainTex", Vector2.one); mat.SetTextureOffset("_MainTex", Vector2.zero); }
            if (mat.HasProperty("_BaseMap")) mat.SetTexture("_BaseMap", tex);
        }
        if (mat.HasProperty("_BumpMap")) mat.SetTexture("_BumpMap", null);
        if (mat.HasProperty("_BumpScale")) mat.SetFloat("_BumpScale", 0f);
        if (mat.HasProperty("_EmissionMap")) mat.SetTexture("_EmissionMap", null);
        if (mat.HasProperty("_EmissionColor")) mat.SetColor("_EmissionColor", Color.black);
        if (mat.HasProperty("_Color")) mat.SetColor("_Color", tint);
        if (mat.HasProperty("_BaseColor")) mat.SetColor("_BaseColor", tint);
        return mat;
    }

    private static void SetSandroneArtTexture(Texture2D tex)
    {
        if (sandroneArtMat == null || tex == null) return;
        if (sandroneArtMat.HasProperty("_MainTex")) sandroneArtMat.SetTexture("_MainTex", tex);
        if (sandroneArtMat.HasProperty("_BaseMap")) sandroneArtMat.SetTexture("_BaseMap", tex);
    }

    private static void EnsureSandronePaintingSpawned()
    {
        if (sandroneRootGo != null) return;
        if (!EnsureSandroneLoaded()) return;

        sandroneRootGo = new GameObject("MiSide_SandronePainting");
        sandroneRootGo.transform.position = SandroneWallPos;
        sandroneRootGo.transform.rotation = Quaternion.identity;

        // 1. Clean MiSide cream-white picture frame scaled to exact 3:4 art opening (1.35 x 1.80, border 0.14)
        float hx = SandroneArtW * 0.5f;
        float hy = SandroneArtH * 0.5f;
        float bw = 0.14f;
        float ox = hx + bw;
        float oy = hy + bw;
        float depth = 0.06f;

        var fv = new List<Vector3>();
        var fn = new List<Vector3>();
        var fu = new List<Vector2>();
        var ft = new List<int>();
        // Backing plate
        AddBoxToLists(fv, fn, fu, ft, -ox, -oy, 0f, ox, oy, 0.025f);
        // Top, bottom, left, right raised frame rails
        AddBoxToLists(fv, fn, fu, ft, -ox, hy, 0.025f, ox, oy, depth);
        AddBoxToLists(fv, fn, fu, ft, -ox, -oy, 0.025f, ox, -hy, depth);
        AddBoxToLists(fv, fn, fu, ft, -ox, -hy, 0.025f, -hx, hy, depth);
        AddBoxToLists(fv, fn, fu, ft, hx, -hy, 0.025f, ox, hy, depth);

        sandroneFrameMesh = new Mesh { name = "MiSide_SandroneFrameMesh", hideFlags = HideFlags.HideAndDontSave };
        sandroneFrameMesh.vertices = fv.ToArray();
        sandroneFrameMesh.normals = fn.ToArray();
        sandroneFrameMesh.uv = fu.ToArray();
        sandroneFrameMesh.triangles = ft.ToArray();
        sandroneFrameMesh.RecalculateBounds();

        if (sandroneFrameWhiteTex == null)
        {
            sandroneFrameWhiteTex = new Texture2D(4, 4, TextureFormat.RGBA32, false)
            {
                name = "MiSide_SandroneFrameWhite",
                hideFlags = HideFlags.HideAndDontSave
            };
            var px = new Color[16];
            for (int i = 0; i < 16; i++) px[i] = new Color(0.95f, 0.92f, 0.96f, 1f);
            sandroneFrameWhiteTex.SetPixels(px);
            sandroneFrameWhiteTex.Apply(false, false);
        }
        sandroneFrameMat = CreateSandroneMaterial("MiSide_SandroneFrameMat", sandroneFrameWhiteTex, Color.white);

        var frameGo = new GameObject("Frame");
        frameGo.transform.SetParent(sandroneRootGo.transform, false);
        frameGo.AddComponent<MeshFilter>().sharedMesh = sandroneFrameMesh;
        var fmr = frameGo.AddComponent<MeshRenderer>();
        fmr.sharedMaterial = sandroneFrameMat;
        fmr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.On;
        fmr.receiveShadows = true;

        // 2. Art quad facing +Z (looking from +Z toward -Z: viewer's LEFT is +X, viewer's RIGHT is -X -> u=0 at +hx, u=1 at -hx!)
        float az = 0.036f;
        sandroneArtMesh = new Mesh { name = "MiSide_SandroneArtMesh", hideFlags = HideFlags.HideAndDontSave };
        sandroneArtMesh.vertices = new[]
        {
            new Vector3(+hx, -hy, az),
            new Vector3(+hx, +hy, az),
            new Vector3(-hx, +hy, az),
            new Vector3(-hx, -hy, az),
        };
        sandroneArtMesh.normals = new[] { Vector3.forward, Vector3.forward, Vector3.forward, Vector3.forward };
        sandroneArtMesh.uv = new[] { new Vector2(0f, 0f), new Vector2(0f, 1f), new Vector2(1f, 1f), new Vector2(1f, 0f) };
        sandroneArtMesh.triangles = new[] { 0, 1, 2, 0, 2, 3 };
        sandroneArtMesh.RecalculateBounds();

        sandroneArtMat = CreateSandroneMaterial("MiSide_SandroneArtMat", sandroneDoneThisRun ? sandrone2Tex : sandrone1Tex, Color.white);
        var artGo = new GameObject("Art");
        artGo.transform.SetParent(sandroneRootGo.transform, false);
        artGo.AddComponent<MeshFilter>().sharedMesh = sandroneArtMesh;
        var amr = artGo.AddComponent<MeshRenderer>();
        amr.sharedMaterial = sandroneArtMat;
        amr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        amr.receiveShadows = true;

        sandronePlayingGif = false;
        sandroneStareTimer = 0f;
        sandroneLookAwayGrace = 0f;
        sandroneGifIdx = 0;
        sandroneGifFrameTimer = 0f;
    }

    private static bool sandroneStareLogged;

    private static bool IsSandroneOccluded(Vector3 camPos, Vector3 fwd, float distToPlane)
    {
        // Start 0.42m ahead of camera so the player's own CharacterController / head / hand colliders NEVER self-occlude!
        float startOff = 0.42f;
        float checkLen = distToPlane - startOff - 0.18f;
        if (checkLen <= 0.05f) return false;
        var hits = Physics.RaycastAll(camPos + fwd * startOff, fwd, checkLen, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore);
        if (hits == null || hits.Length == 0) return false;
        for (int i = 0; i < hits.Length; i++)
        {
            var col = hits[i].collider;
            if (col == null) continue;
            string nm = col.name ?? "";
            string rootNm = col.transform != null && col.transform.root != null ? (col.transform.root.name ?? "") : "";
            // Ignore player capsule/camera/hands, Sandrone painting itself, and invisible trigger volumes
            if (nm.IndexOf("Player", StringComparison.OrdinalIgnoreCase) >= 0 ||
                rootNm.IndexOf("Player", StringComparison.OrdinalIgnoreCase) >= 0 ||
                nm.IndexOf("Cam", StringComparison.OrdinalIgnoreCase) >= 0 ||
                nm.IndexOf("Hand", StringComparison.OrdinalIgnoreCase) >= 0 ||
                nm.IndexOf("Sandrone", StringComparison.OrdinalIgnoreCase) >= 0 ||
                rootNm.IndexOf("Sandrone", StringComparison.OrdinalIgnoreCase) >= 0 ||
                nm.IndexOf("Trigger", StringComparison.OrdinalIgnoreCase) >= 0)
                continue;
            return true;
        }
        return false;
    }

    private static void TickSandronePainting()
    {
        if (sandroneRootGo == null || sandroneArtMat == null) return;
        if (Time.timeScale <= 0.01f) return;

        if (sandronePlayingGif)
        {
            if (sandroneGifFrames == null || sandroneGifFrames.Length == 0)
            {
                sandronePlayingGif = false;
                sandroneDoneThisRun = true;
                SetSandroneArtTexture(sandrone2Tex);
                UnlockWhatAreYouLookingAt();
                return;
            }
            sandroneGifFrameTimer += Time.deltaTime;
            while (sandroneGifIdx < sandroneGifFrames.Length && sandroneGifFrameTimer >= sandroneGifDurs[sandroneGifIdx])
            {
                sandroneGifFrameTimer -= sandroneGifDurs[sandroneGifIdx];
                sandroneGifIdx++;
                if (sandroneGifIdx < sandroneGifFrames.Length)
                    SetSandroneArtTexture(sandroneGifFrames[sandroneGifIdx]);
            }
            if (sandroneGifIdx >= sandroneGifFrames.Length)
            {
                sandronePlayingGif = false;
                sandroneDoneThisRun = true;
                SetSandroneArtTexture(sandrone2Tex);
                UnlockWhatAreYouLookingAt();
            }
            return;
        }

        if (sandroneDoneThisRun) return;

        Camera cam = FindGameplayCamera();
        if (cam == null) return;
        Vector3 camPos = cam.transform.position;
        Vector3 fwd = cam.transform.forward;
        Vector3 artCenter = new Vector3(SandroneWallPos.x, SandroneWallPos.y, SandroneWallPos.z + 0.036f);

        bool looking = false;
        float dist = Vector3.Distance(camPos, artCenter);
        if (dist <= SandroneMaxDistance && camPos.y >= 7.0f && camPos.y <= 13.0f && camPos.z > artCenter.z && fwd.z < -0.25f)
        {
            // Ray-plane intersection with the painting plane Z = artCenter.z
            float t = (artCenter.z - camPos.z) / fwd.z;
            if (t > 0.15f && t <= SandroneMaxDistance + 0.8f)
            {
                Vector3 hit = camPos + fwd * t;
                float halfW = SandroneArtW * 0.5f + 0.18f;
                float halfH = SandroneArtH * 0.5f + 0.18f;
                if (Mathf.Abs(hit.x - artCenter.x) <= halfW && Mathf.Abs(hit.y - artCenter.y) <= halfH)
                {
                    if (!IsSandroneOccluded(camPos, fwd, t))
                        looking = true;
                }
            }
        }

        if (looking)
        {
            sandroneLookAwayGrace = 0f;
            if (!sandroneStareLogged)
            {
                sandroneStareLogged = true;
                Log?.Invoke("[Sandrone] Stare started (dist=" + dist.ToString("F2") + "m, cam=" + cam.name + ").");
            }
            sandroneStareTimer += Time.deltaTime;
            if (sandroneStareTimer >= SandroneStareSeconds)
            {
                sandroneStareTimer = 0f;
                sandroneStareLogged = false;
                sandronePlayingGif = true;
                sandroneGifIdx = 0;
                sandroneGifFrameTimer = 0f;
                if (sandroneGifFrames != null && sandroneGifFrames.Length > 0)
                    SetSandroneArtTexture(sandroneGifFrames[0]);
                Log?.Invoke("[Sandrone] 15s stare complete -> playing sandrone picture.gif!");
            }
        }
        else if (sandroneStareTimer > 0f)
        {
            sandroneLookAwayGrace += Time.deltaTime;
            if (sandroneLookAwayGrace > 0.35f)
            {
                sandroneStareTimer = 0f;
                sandroneLookAwayGrace = 0f;
                sandroneStareLogged = false;
            }
        }
    }

    private static void CleanupSandronePaintingScene()
    {
        sandronePlayingGif = false;
        sandroneStareTimer = 0f;
        sandroneLookAwayGrace = 0f;
        sandroneGifIdx = 0;
        sandroneGifFrameTimer = 0f;
        if (sandroneRootGo != null) { UnityEngine.Object.Destroy(sandroneRootGo); sandroneRootGo = null; }
        if (sandroneArtMat != null) { UnityEngine.Object.Destroy(sandroneArtMat); sandroneArtMat = null; }
        if (sandroneFrameMat != null) { UnityEngine.Object.Destroy(sandroneFrameMat); sandroneFrameMat = null; }
        if (sandroneArtMesh != null) { UnityEngine.Object.Destroy(sandroneArtMesh); sandroneArtMesh = null; }
        if (sandroneFrameMesh != null) { UnityEngine.Object.Destroy(sandroneFrameMesh); sandroneFrameMesh = null; }
    }

    private static void ReleaseSandroneAssets()
    {
        CleanupSandronePaintingScene();
        if (sandrone1Tex != null) { UnityEngine.Object.Destroy(sandrone1Tex); sandrone1Tex = null; }
        if (sandrone2Tex != null) { UnityEngine.Object.Destroy(sandrone2Tex); sandrone2Tex = null; }
        if (sandroneFrameWhiteTex != null) { UnityEngine.Object.Destroy(sandroneFrameWhiteTex); sandroneFrameWhiteTex = null; }
        if (sandroneGifFrames != null)
        {
            for (int i = 0; i < sandroneGifFrames.Length; i++)
                if (sandroneGifFrames[i] != null) UnityEngine.Object.Destroy(sandroneGifFrames[i]);
            sandroneGifFrames = null;
        }
        sandroneGifDurs = null;
        sandroneAssetsLoaded = false;
    }

    // =========================================================================
    //  6. TEMPORARY PROMPTS ("I should do something to unlock it" / Safe Card)
    //     Exact same screen size (h=34) and Y position (-152) as "eat"!
    // =========================================================================
    internal static void ShowBookLockedDrawerPrompt()
    {
        EnsureMediaLoaded();
        ShowTemporaryPrompt(bookLockedPromptTex, "I should do something to unlock it");
    }

    internal static void ShowNeedSafeCardPrompt()
    {
        EnsureMediaLoaded();
        ShowTemporaryPrompt(needSafeCardPromptTex, "Need Safe administrator card");
    }

    internal static void ShowTemporaryBottomPrompt(string text)
    {
        ShowTemporaryPrompt(null, text);
    }

    private static void ShowTemporaryPrompt(Texture2D tex, string fallbackText)
    {
        if (tex == null && string.IsNullOrEmpty(fallbackText)) return;
        if (tempPromptGo == null)
        {
            Transform canvasParent = null;
            var pickup = Fast.Find<PickUp>();
            if (pickup != null && pickup.mittenRing != null && pickup.mittenRing.transform.parent != null)
                canvasParent = pickup.mittenRing.transform.parent;
            if (canvasParent == null)
            {
                var rts = Resources.FindObjectsOfTypeAll(Il2CppType.Of<RectTransform>());
                if (rts != null)
                {
                    for (int i = 0; i < rts.Length; i++)
                    {
                        var rt = rts[i]?.TryCast<RectTransform>();
                        if (rt != null && rt.gameObject != null && rt.gameObject.scene.handle == sceneHandle &&
                            string.Equals(rt.name, "See_ObjectRing", StringComparison.Ordinal) && rt.parent != null)
                        {
                            canvasParent = rt.parent;
                            break;
                        }
                    }
                }
            }
            if (canvasParent == null) return;

            tempPromptGo = new GameObject("MiSide_TempBottomPrompt");
            tempPromptGo.layer = canvasParent.gameObject.layer;
            tempPromptGo.transform.SetParent(canvasParent, false);
            tempPromptRt = tempPromptGo.AddComponent<RectTransform>();
            tempPromptRt.anchorMin = new Vector2(0.5f, 0.5f);
            tempPromptRt.anchorMax = new Vector2(0.5f, 0.5f);
            tempPromptRt.pivot = new Vector2(0.5f, 0.5f);
            tempPromptRt.anchoredPosition = new Vector2(0f, -152f);
            tempPromptRt.sizeDelta = new Vector2(560f, 44f);
            tempPromptRt.localScale = Vector3.one;

            tempPromptGroup = tempPromptGo.AddComponent<CanvasGroup>();
            tempPromptGroup.interactable = false;
            tempPromptGroup.blocksRaycasts = false;

            var imgGo = new GameObject("Image");
            imgGo.layer = tempPromptGo.layer;
            imgGo.transform.SetParent(tempPromptGo.transform, false);
            tempPromptImgRt = imgGo.AddComponent<RectTransform>();
            tempPromptImgRt.anchorMin = new Vector2(0.5f, 0.5f);
            tempPromptImgRt.anchorMax = new Vector2(0.5f, 0.5f);
            tempPromptImgRt.pivot = new Vector2(0.5f, 0.5f);
            tempPromptImgRt.anchoredPosition = Vector2.zero;
            tempPromptImgRt.localScale = Vector3.one;
            tempPromptImg = imgGo.AddComponent<RawImage>();
            tempPromptImg.color = Color.white;
            tempPromptImg.raycastTarget = false;

            var txtGo = new GameObject("Text");
            txtGo.layer = tempPromptGo.layer;
            txtGo.transform.SetParent(tempPromptGo.transform, false);
            var txtRt = txtGo.AddComponent<RectTransform>();
            txtRt.anchorMin = Vector2.zero;
            txtRt.anchorMax = Vector2.one;
            txtRt.offsetMin = Vector2.zero;
            txtRt.offsetMax = Vector2.zero;
            txtRt.localScale = Vector3.one;
            tempPromptText = txtGo.AddComponent<Text>();
            Font f = MiSideFonts.UiFont ?? Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf") ?? Resources.GetBuiltinResource<Font>("Arial.ttf");
            if (f != null) tempPromptText.font = f;
            tempPromptText.fontSize = 24;
            tempPromptText.alignment = TextAnchor.MiddleCenter;
            tempPromptText.horizontalOverflow = HorizontalWrapMode.Overflow;
            tempPromptText.verticalOverflow = VerticalWrapMode.Overflow;
            tempPromptText.color = Color.white;
            tempPromptText.raycastTarget = false;
            var outl = txtGo.AddComponent<Outline>();
            outl.effectColor = OutlineColor;
            outl.effectDistance = new Vector2(1.4f, -1.4f);
        }

        if (tex != null)
        {
            const float h = 34.0f;
            float w = h * ((float)tex.width / Mathf.Max(1f, (float)tex.height));
            tempPromptImgRt.sizeDelta = new Vector2(w, h);
            tempPromptImg.texture = tex;
            tempPromptImg.gameObject.SetActive(true);
            if (tempPromptText != null) tempPromptText.gameObject.SetActive(false);
        }
        else
        {
            if (tempPromptImg != null) tempPromptImg.gameObject.SetActive(false);
            if (tempPromptText != null)
            {
                tempPromptText.text = fallbackText;
                tempPromptText.gameObject.SetActive(true);
            }
        }

        tempPromptGroup.alpha = 1f;
        tempPromptGo.SetActive(true);
        tempPromptTimer = TempPromptDuration;
    }

    private static void TickTempPrompt()
    {
        if (tempPromptTimer <= 0f || tempPromptGo == null || tempPromptGroup == null) return;
        tempPromptTimer -= Time.unscaledDeltaTime;
        if (tempPromptTimer <= 0f)
        {
            tempPromptTimer = 0f;
            tempPromptGroup.alpha = 0f;
            tempPromptGo.SetActive(false);
        }
        else if (tempPromptTimer < 0.35f)
        {
            tempPromptGroup.alpha = Mathf.Clamp01(tempPromptTimer / 0.35f);
        }
        else
        {
            tempPromptGroup.alpha = 1f;
        }
    }

    private static void CleanupTempPrompt()
    {
        tempPromptTimer = 0f;
        if (tempPromptGo != null) UnityEngine.Object.Destroy(tempPromptGo);
        tempPromptGo = null;
        tempPromptImg = null;
        tempPromptImgRt = null;
        tempPromptText = null;
        tempPromptRt = null;
        tempPromptGroup = null;
    }

    // =========================================================================
    //  7. CARD ITEMS: SAFE ADMINISTRATOR CARD (WINCH HANDLE) & 4-DIGIT PADLOCK CODE
    //     Exact Box01 dimensions [-20.65..+20.65, -12.761..+12.761, 0..0.928]
    //     Front (+Z): UV u=[0..0.5], upright unmirrored! Back (-Z): UV u=[0.5..1.0].
    // =========================================================================
    private static Mesh EnsureSharedCardMesh()
    {
        if (sharedCardMesh != null) return sharedCardMesh;

        const float hx = 20.65f;
        const float hy = 12.761f;
        const float z0 = 0.0f;
        const float z1 = 0.928f;

        var verts = new Vector3[24];
        var norms = new Vector3[24];
        var uvs = new Vector2[24];
        var tris = new int[36];
        int vi = 0, ti = 0;

        void AddQuad(Vector3 a, Vector3 b, Vector3 c, Vector3 d, Vector3 n, Vector2 ua, Vector2 ub, Vector2 uc, Vector2 ud)
        {
            int s = vi;
            verts[vi] = a; norms[vi] = n; uvs[vi] = ua; vi++;
            verts[vi] = b; norms[vi] = n; uvs[vi] = ub; vi++;
            verts[vi] = c; norms[vi] = n; uvs[vi] = uc; vi++;
            verts[vi] = d; norms[vi] = n; uvs[vi] = ud; vi++;
            tris[ti++] = s; tris[ti++] = s + 1; tris[ti++] = s + 2;
            tris[ti++] = s; tris[ti++] = s + 2; tris[ti++] = s + 3;
        }

        // Front face (+Z): viewer looks along -Z, so +X is viewer's LEFT (u=0.0) and -X is viewer's RIGHT (u=0.5)
        AddQuad(
            new Vector3(+hx, +hy, z1), new Vector3(-hx, +hy, z1),
            new Vector3(-hx, -hy, z1), new Vector3(+hx, -hy, z1),
            Vector3.forward,
            new Vector2(0.0f, 1.0f), new Vector2(0.5f, 1.0f),
            new Vector2(0.5f, 0.0f), new Vector2(0.0f, 0.0f));

        // Back face (-Z): viewer looks along +Z, blank back UV [0.5..1.0]
        AddQuad(
            new Vector3(-hx, +hy, z0), new Vector3(+hx, +hy, z0),
            new Vector3(+hx, -hy, z0), new Vector3(-hx, -hy, z0),
            Vector3.back,
            new Vector2(0.5f, 1.0f), new Vector2(1.0f, 1.0f),
            new Vector2(1.0f, 0.0f), new Vector2(0.5f, 0.0f));

        // 4 thin card edges sampled from border color region (u=0.01, v=0.5)
        Vector2 eb = new Vector2(0.01f, 0.5f);
        AddQuad(new Vector3(-hx, +hy, z1), new Vector3(+hx, +hy, z1), new Vector3(+hx, +hy, z0), new Vector3(-hx, +hy, z0), Vector3.up, eb, eb, eb, eb);
        AddQuad(new Vector3(-hx, -hy, z0), new Vector3(+hx, -hy, z0), new Vector3(+hx, -hy, z1), new Vector3(-hx, -hy, z1), Vector3.down, eb, eb, eb, eb);
        AddQuad(new Vector3(+hx, +hy, z0), new Vector3(+hx, +hy, z1), new Vector3(+hx, -hy, z1), new Vector3(+hx, -hy, z0), Vector3.right, eb, eb, eb, eb);
        AddQuad(new Vector3(-hx, +hy, z1), new Vector3(-hx, +hy, z0), new Vector3(-hx, -hy, z0), new Vector3(-hx, -hy, z1), Vector3.left, eb, eb, eb, eb);

        sharedCardMesh = new Mesh { name = "MiSide_SharedCardMesh" };
        sharedCardMesh.vertices = verts;
        sharedCardMesh.normals = norms;
        sharedCardMesh.uv = uvs;
        sharedCardMesh.triangles = tris;
        sharedCardMesh.RecalculateBounds();
        sharedCardMesh.hideFlags = HideFlags.HideAndDontSave;
        return sharedCardMesh;
    }

    private static unsafe void RegenerateRunPadlockCodeTexture()
    {
        EnsureMediaLoaded();
        if (padlockBaseRgba == null || digitGlyphRgba == null || digitGlyphRgba.Length < 10) return;

        byte[] buf = new byte[padlockBaseRgba.Length];
        Buffer.BlockCopy(padlockBaseRgba, 0, buf, 0, buf.Length);

        // Pick 4 random digits for this gameplay run and space them cleanly across the front half [0..512]
        int[] digits = new int[4];
        for (int i = 0; i < 4; i++)
            digits[i] = UnityEngine.Random.Range(0, 10);
        runPadlockCodeRaw = "" + digits[0] + digits[1] + digits[2] + digits[3];
        runPadlockCodeDigits = digits[0] + " " + digits[1] + " " + digits[2] + " " + digits[3];

        // X centers inside front half [0..halfW] with generous clear spacing between all 4 digits
        int halfW = padlockBaseW / 2;
        int[] xCenters = { (int)(halfW * 0.19f), (int)(halfW * 0.397f), (int)(halfW * 0.603f), (int)(halfW * 0.81f) };
        int yBase = (padlockBaseH - digitGlyphH) / 2;

        for (int d = 0; d < 4; d++)
        {
            byte[] glyph = digitGlyphRgba[digits[d]];
            if (glyph == null) continue;
            int x0 = xCenters[d] - digitGlyphW / 2;
            for (int gy = 0; gy < digitGlyphH; gy++)
            {
                int dy = yBase + gy;
                if (dy < 0 || dy >= padlockBaseH) continue;
                for (int gx = 0; gx < digitGlyphW; gx++)
                {
                    int dx = x0 + gx;
                    if (dx < 0 || dx >= halfW) continue;
                    int sIdx = (gy * digitGlyphW + gx) * 4;
                    int a = glyph[sIdx + 3];
                    if (a == 0) continue;
                    int dIdx = (dy * padlockBaseW + dx) * 4;
                    if (a == 255)
                    {
                        buf[dIdx] = glyph[sIdx];
                        buf[dIdx + 1] = glyph[sIdx + 1];
                        buf[dIdx + 2] = glyph[sIdx + 2];
                        buf[dIdx + 3] = 255;
                    }
                    else
                    {
                        int inv = 255 - a;
                        buf[dIdx] = (byte)((glyph[sIdx] * a + buf[dIdx] * inv) / 255);
                        buf[dIdx + 1] = (byte)((glyph[sIdx + 1] * a + buf[dIdx + 1] * inv) / 255);
                        buf[dIdx + 2] = (byte)((glyph[sIdx + 2] * a + buf[dIdx + 2] * inv) / 255);
                        buf[dIdx + 3] = 255;
                    }
                }
            }
        }

        if (runPadlockCardTex != null) UnityEngine.Object.Destroy(runPadlockCardTex);
        runPadlockCardTex = new Texture2D(padlockBaseW, padlockBaseH, TextureFormat.RGBA32, false)
        {
            name = "MiSide_PadlockCodeRunTex",
            wrapMode = TextureWrapMode.Clamp,
            filterMode = FilterMode.Bilinear,
            hideFlags = HideFlags.HideAndDontSave
        };
        fixed (byte* ptr = buf)
            runPadlockCardTex.LoadRawTextureData((IntPtr)ptr, buf.Length);
        runPadlockCardTex.Apply(false, false);

        if (runPadlockCardMat != null)
        {
            if (runPadlockCardMat.HasProperty("_MainTex"))
                runPadlockCardMat.SetTexture("_MainTex", runPadlockCardTex);
        }
        Log?.Invoke("Generated random 4-digit Padlock Code texture for this run: '" + runPadlockCodeDigits + "'.");
    }

    private static bool EnsureCardMaterials()
    {
        if (!MiSideVisuals.HasCitlaliShadingTemplates) return false;
        if (runPadlockCardTex == null) RegenerateRunPadlockCodeTexture();
        if (runPadlockCardMat == null && runPadlockCardTex != null)
            runPadlockCardMat = MiSideVisuals.CloneCitlaliShadingMaterial("cloth", runPadlockCardTex, "MiSide_PadlockCodeCardMat", 0.35f);
        if (safeCardMat == null && safeCardTex != null)
            safeCardMat = MiSideVisuals.CloneCitlaliShadingMaterial("cloth", safeCardTex, "MiSide_SafeAdminCardMat", 0.35f);
        return runPadlockCardMat != null && safeCardMat != null;
    }

    private static void ConvertSingleCardObject(GameObject go, bool isSafeCard, bool isHand, bool isPrefab)
    {
        if (go == null) return;
        var mf = go.GetComponent<MeshFilter>();
        var mr = go.GetComponent<MeshRenderer>();
        if (mf == null || mr == null) return;

        int id = mr.GetInstanceID();
        if (AppliedCardRendererIds.Contains(id)) return;

        Mesh cardMesh = EnsureSharedCardMesh();
        Material cardMat = isSafeCard ? safeCardMat : runPadlockCardMat;
        if (cardMesh == null || cardMat == null) return;

        mf.sharedMesh = cardMesh;
        mr.sharedMaterials = new[] { cardMat };
        AppliedCardRendererIds.Add(id);

        // Scale world/dropped Padlock Code & Safe administrator card slightly smaller (0.0056 vs old 0.008),
        // while keeping handheld (CodePlattaHand / BrunnsVevHand) at normal size (0.0024) and preserving Citlali's pocket scale (0.0046)!
        var tf = go.transform;
        if (isHand)
        {
            if (isSafeCard)
            {
                // Match CodePlattaHand exact position, orientation (front +Z facing player!), and normal hand scale
                tf.localPosition = new Vector3(0.109f, -0.170f, 0.221f);
                tf.localRotation = new Quaternion(0.1493f, 0.8933f, -0.0261f, -0.4232f);
                tf.localScale = new Vector3(0.0024f, 0.0024f, 0.0024f);
            }
            return;
        }

        const float worldCardScale = 0.0056f;
        if (isPrefab)
        {
            tf.localScale = new Vector3(worldCardScale, worldCardScale, worldCardScale);
        }
        else
        {
            // Preserve Citlali's pocket scale (0.0046) if CitlaliAnimExtras already claimed this card!
            var existingBoxCheck = go.GetComponent<BoxCollider>();
            bool isPocketCard = (existingBoxCheck != null && existingBoxCheck.size.z > 10f) ||
                                (Mathf.Abs(tf.localScale.x - 0.0046f) < 0.0003f && tf.parent == null);
            if (!isPocketCard)
            {
                // Project parent lossyScale along each of the card's rotated local axes so cards placed flat inside
                // non-uniformly scaled drawers NEVER get squished or stretched!
                Vector3 pLossy = tf.parent != null ? tf.parent.lossyScale : Vector3.one;
                Quaternion lRot = tf.localRotation;
                Vector3 axX = lRot * Vector3.right;
                Vector3 axY = lRot * Vector3.up;
                Vector3 axZ = lRot * Vector3.forward;
                float px = new Vector3(axX.x * pLossy.x, axX.y * pLossy.y, axX.z * pLossy.z).magnitude;
                float py = new Vector3(axY.x * pLossy.x, axY.y * pLossy.y, axY.z * pLossy.z).magnitude;
                float pz = new Vector3(axZ.x * pLossy.x, axZ.y * pLossy.y, axZ.z * pLossy.z).magnitude;
                float sx = px > 1e-4f ? worldCardScale / px : worldCardScale;
                float sy = py > 1e-4f ? worldCardScale / py : worldCardScale;
                float sz = pz > 1e-4f ? worldCardScale / pz : worldCardScale;
                tf.localScale = new Vector3(sx, sy, sz);
            }
        }

        if (!isSafeCard) return;

        // Rebuild collider to exact flat card hitbox matching CodePlatta (unless already enlarged for Citlali pocket)
        {
            foreach (var col in go.GetComponents<Collider>())
            {
                if (col == null) continue;
                var existingBox = col.TryCast<BoxCollider>();
                if (existingBox == null) col.enabled = false;
            }
            var bc = go.GetComponent<BoxCollider>();
            if (bc == null) bc = go.AddComponent<BoxCollider>();
            bool isPocketEnlarged = bc.size.z > 10f;
            if (!isPocketEnlarged)
            {
                bc.enabled = true;
                bc.center = new Vector3(0f, 0f, 0.464f);
                bc.size = new Vector3(41.30f, 25.52f, 2.41f);
            }
        }
    }

    // Safe administrator card (BrunnsVev) & Padlock Code (CodePlatta) drop noise tracker so dropping them
    // ALWAYS plays a crisp audible drop clatter AND alerts Citlali at the true drop position (never (0,0,0)!)
    private static InventoryController cachedSafeCardInv;
    private static bool lastHadSafeCard;
    private static bool lastHadPadlockCard;
    private static bool safeCardDropPending;
    private static bool safeCardDropIsSafe;
    private static float safeCardDropTimer;
    private static Rigidbody safeCardTrackedRb;
    private static float safeCardPrevVelY;
    private static bool safeCardSeenFalling;
    private static Vector3 safeCardDropFallbackPos;

    private static Vector3 ResolveRealPlayerDropPos()
    {
        var cam = FindGameplayCamera();
        if (cam != null)
            return cam.transform.position + cam.transform.forward * 0.85f - Vector3.up * 0.75f;
        var player = GameObject.Find("Player");
        if (player != null)
            return player.transform.position + player.transform.forward * 0.85f + Vector3.up * 0.5f;
        var starter = GetCachedStarter();
        if (starter != null && starter.Player != null)
            return starter.Player.transform.position + starter.Player.transform.forward * 0.85f + Vector3.up * 0.5f;
        return Vector3.zero;
    }

    private static Rigidbody FindNearestCardRb(string needle, Vector3 refPos)
    {
        var allRbs = UnityEngine.Object.FindObjectsOfType<Rigidbody>();
        if (allRbs == null) return null;
        float bestDist = 10.0f;
        Rigidbody bestRb = null;
        for (int i = 0; i < allRbs.Length; i++)
        {
            var rb = allRbs[i];
            if (rb == null || !rb.gameObject.activeInHierarchy) continue;
            string nm = rb.gameObject.name;
            if (nm.IndexOf(needle, StringComparison.OrdinalIgnoreCase) < 0) continue;
            float d = Vector3.Distance(rb.transform.position, refPos);
            if (d < bestDist)
            {
                bestDist = d;
                bestRb = rb;
            }
        }
        return bestRb;
    }

    private static void TickSafeCardDropNoise()
    {
        if (Time.timeScale <= 0.01f) return;
        if (cachedSafeCardInv == null)
            cachedSafeCardInv = Fast.Find<InventoryController>();
        if (cachedSafeCardInv == null)
        {
            lastHadSafeCard = false;
            lastHadPadlockCard = false;
            safeCardDropPending = false;
            safeCardTrackedRb = null;
            return;
        }

        bool hasSafeNow = cachedSafeCardInv.havebrunnsvev;
        bool hasPadlockNow = cachedSafeCardInv.havepadlockCode;
        if (lastHadSafeCard && !hasSafeNow && !MiSideEnvironment.WasSafeUnlockedRecently && !CitlaliAnimExtras.IsPickpocketPullActive)
        {
            safeCardDropFallbackPos = ResolveRealPlayerDropPos();
            safeCardDropIsSafe = true;
            safeCardDropPending = true;
            safeCardDropTimer = 0f;
            safeCardTrackedRb = null;
            safeCardPrevVelY = 0f;
            safeCardSeenFalling = false;
        }
        else if (lastHadPadlockCard && !hasPadlockNow && !CitlaliAnimExtras.IsPickpocketPullActive)
        {
            safeCardDropFallbackPos = ResolveRealPlayerDropPos();
            safeCardDropIsSafe = false;
            safeCardDropPending = true;
            safeCardDropTimer = 0f;
            safeCardTrackedRb = null;
            safeCardPrevVelY = 0f;
            safeCardSeenFalling = false;
        }
        lastHadSafeCard = hasSafeNow;
        lastHadPadlockCard = hasPadlockNow;

        if (!safeCardDropPending) return;
        float dt = Mathf.Min(Time.deltaTime, 0.05f);
        string needle = safeCardDropIsSafe ? "BrunnsVev" : "CodePlatta";

        if (safeCardTrackedRb == null)
        {
            Vector3 refPos = safeCardDropFallbackPos.sqrMagnitude > 0.01f ? safeCardDropFallbackPos : ResolveRealPlayerDropPos();
            safeCardTrackedRb = FindNearestCardRb(needle, refPos);
            if (safeCardTrackedRb != null)
            {
                safeCardPrevVelY = safeCardTrackedRb.velocity.y;
            }
            else
            {
                safeCardDropTimer += dt;
                if (safeCardDropTimer > 1.0f) safeCardDropPending = false;
                return;
            }
        }

        int status = MiSideEnvironment.TickDroppedBodyImpact(safeCardTrackedRb, ref safeCardDropTimer, ref safeCardPrevVelY, ref safeCardSeenFalling, dt);
        if (status == 0) return;

        safeCardDropPending = false;
        if (status > 0 && safeCardTrackedRb != null)
        {
            Vector3 emitPos = safeCardTrackedRb.transform.position;
            MiSideEnvironment.EmitNoiseAlertForCitlali(emitPos, true, 0.95f);
            Log?.Invoke("[CardDrop] " + (safeCardDropIsSafe ? "Safe administrator card" : "Padlock Code card") +
                " impacted surface -> played drop clatter & alerted Citlali at " + emitPos.ToString("F2"));
        }
        safeCardTrackedRb = null;
    }

    private static void ApplyCardItemOverrides(int activeHandle)
    {
        if (!EnsureCardMaterials()) return;

        // 1. Patch InventoryController & PickUp dropped-item prefabs once per scene
        if (!cardPrefabsPatched)
        {
            var inv = Fast.Find<InventoryController>();
            var pu = Fast.Find<PickUp>();
            if (inv != null)
            {
                if (inv.newpadlockCode != null) ConvertSingleCardObject(inv.newpadlockCode.gameObject, false, false, true);
                if (inv.newbrunnsvev != null) ConvertSingleCardObject(inv.newbrunnsvev.gameObject, true, false, true);
                if (inv.padlockCode != null) ConvertSingleCardObject(inv.padlockCode, false, true, false);
                if (inv.brunnsvev != null) ConvertSingleCardObject(inv.brunnsvev, true, true, false);
            }
            if (pu != null)
            {
                if (pu.newpadlockCode != null) ConvertSingleCardObject(pu.newpadlockCode.gameObject, false, false, true);
                if (pu.newbrunnsvev != null) ConvertSingleCardObject(pu.newbrunnsvev.gameObject, true, false, true);
                if (pu.padlockCode != null) ConvertSingleCardObject(pu.padlockCode, false, true, false);
                if (pu.brunnsvev != null) ConvertSingleCardObject(pu.brunnsvev, true, true, false);
            }
            if (inv != null || pu != null)
                cardPrefabsPatched = true;
        }

        // 2. Patch all world & handheld Padlock Code and Safe administrator card instances (including dropped clones)
        var allRends = Resources.FindObjectsOfTypeAll(Il2CppType.Of<MeshRenderer>());
        if (allRends == null) return;
        for (int i = 0; i < allRends.Length; i++)
        {
            var mr = allRends[i]?.TryCast<MeshRenderer>();
            if (mr == null || mr.gameObject == null || mr.gameObject.scene.handle != activeHandle) continue;
            if (AppliedCardRendererIds.Contains(mr.GetInstanceID())) continue;
            string nm = mr.name;
            if (nm.StartsWith("CodePlatta", StringComparison.Ordinal))
            {
                bool isHand = string.Equals(nm, "CodePlattaHand", StringComparison.Ordinal);
                ConvertSingleCardObject(mr.gameObject, false, isHand, false);
            }
            else if (nm.StartsWith("BrunnsVevPickup", StringComparison.Ordinal) ||
                     string.Equals(nm, "BrunnsVevHand", StringComparison.Ordinal) ||
                     nm.StartsWith("BrunnsVevPickup", StringComparison.OrdinalIgnoreCase) ||
                     (nm.StartsWith("BrunnsVev", StringComparison.Ordinal) && nm.IndexOf("Clone", StringComparison.OrdinalIgnoreCase) >= 0))
            {
                bool isHand = string.Equals(nm, "BrunnsVevHand", StringComparison.Ordinal);
                ConvertSingleCardObject(mr.gameObject, true, isHand, false);
            }
        }
    }

    // =========================================================================
    //  8. SHOTGUN & SHOTGUN PARTS ("a part of shotgun") HITBOX REBUILD
    //     Fits BoxCollider tightly to each replaced mesh's exact local bounds
    //     (world pickups, assembled ShotgunBord, drop prefabs & dropped clones).
    // =========================================================================
    private static bool IsShotgunOrPartName(string nm)
    {
        if (string.IsNullOrEmpty(nm)) return false;
        if (nm.IndexOf("Text", StringComparison.OrdinalIgnoreCase) >= 0 ||
            nm.IndexOf("Hand", StringComparison.OrdinalIgnoreCase) >= 0 ||
            nm.IndexOf("Bluprint", StringComparison.OrdinalIgnoreCase) >= 0 ||
            nm.IndexOf("Blueprint", StringComparison.OrdinalIgnoreCase) >= 0 ||
            nm.IndexOf("Deliver", StringComparison.OrdinalIgnoreCase) >= 0)
            return false;
        return nm.StartsWith("Shotgun1_PL", StringComparison.OrdinalIgnoreCase) ||
               nm.StartsWith("Shotgun2_PL", StringComparison.OrdinalIgnoreCase) ||
               nm.StartsWith("Shotgun3_PL", StringComparison.OrdinalIgnoreCase) ||
               nm.StartsWith("ShotgunP1", StringComparison.OrdinalIgnoreCase) ||
               nm.StartsWith("ShotgunP2", StringComparison.OrdinalIgnoreCase) ||
               nm.StartsWith("ShotgunP3", StringComparison.OrdinalIgnoreCase) ||
               nm.StartsWith("ShotgunBord", StringComparison.OrdinalIgnoreCase) ||
               nm.StartsWith("ShotgunDrop", StringComparison.OrdinalIgnoreCase);
    }

    private static bool FitShotgunBoxCollider(GameObject go)
    {
        if (go == null) return false;
        var mf = go.GetComponent(Il2CppType.Of<MeshFilter>())?.TryCast<MeshFilter>();
        var bc = go.GetComponent(Il2CppType.Of<BoxCollider>())?.TryCast<BoxCollider>();
        if (mf == null || mf.sharedMesh == null || bc == null) return false;

        int id = bc.GetInstanceID();
        if (AppliedShotgunColliderIds.Contains(id)) return false;

        Bounds b = mf.sharedMesh.bounds;
        Vector3 sz = b.size;
        if (sz.x < 1e-4f && sz.y < 1e-4f && sz.z < 1e-4f) return false;

        // Ensure at least ~2cm thickness in world space (4.0 local units @ 0.005 scale) so dropped items never tunnel through floors
        const float minLocal = 4.0f;
        bc.center = b.center;
        bc.size = new Vector3(
            Mathf.Max(Mathf.Abs(sz.x), minLocal),
            Mathf.Max(Mathf.Abs(sz.y), minLocal),
            Mathf.Max(Mathf.Abs(sz.z), minLocal));
        AppliedShotgunColliderIds.Add(id);
        return true;
    }

    private static void ApplyShotgunHitboxFixes(int activeHandle)
    {
        int fixedCount = 0;

        // 1. Patch Shotgun drop prefab on InventoryController & PickUp once per scene
        //    (ShotgunP1..3 prefabs + all world & dropped Clone instances are caught by step 2 below!)
        if (!shotgunPrefabsPatched)
        {
            var inv = Fast.Find<InventoryController>();
            var pu = Fast.Find<PickUp>();
            if (inv != null && inv.newoldShotgun != null && FitShotgunBoxCollider(inv.newoldShotgun.gameObject)) fixedCount++;
            if (pu != null && pu.newoldShotgun != null && FitShotgunBoxCollider(pu.newoldShotgun.gameObject)) fixedCount++;
            if (inv != null || pu != null)
                shotgunPrefabsPatched = true;
        }

        // 2. Patch all world instances, inactive prefabs, and dynamically dropped (Clone) instances
        var allCols = Resources.FindObjectsOfTypeAll(Il2CppType.Of<BoxCollider>());
        if (allCols != null)
        {
            for (int i = 0; i < allCols.Length; i++)
            {
                var bc = allCols[i]?.TryCast<BoxCollider>();
                if (bc == null || bc.gameObject == null) continue;
                int h = bc.gameObject.scene.handle;
                if (h != activeHandle && h != -1 && h != 0) continue;
                if (AppliedShotgunColliderIds.Contains(bc.GetInstanceID())) continue;
                if (!IsShotgunOrPartName(bc.gameObject.name)) continue;
                if (FitShotgunBoxCollider(bc.gameObject)) fixedCount++;
            }
        }

        if (fixedCount > 0)
            Log?.Invoke("Rebuilt tight mesh-fitted BoxCollider hitbox(es) on " + fixedCount + " Shotgun / Shotgun-part object(s).");
    }

    // =========================================================================
    //  7. WEST-NORTH BEDROOM PC MONITOR INTERACTIVE 4-DIGIT PADLOCK KEYPAD
    //     Snapped 100% flush inside the tilted/angled pink PC monitor bezel
    //     (exact 4 LCD corners from miside-bedroom-west-cappie.bin, +5mm along
    //     screen normal so it sits cleanly inside the monitor with zero floating!).
    //     Unlocks Front Door DigitalPadlock (CheckExitDoor.DpadlockBort) ONLY
    //     when the player enters the run's 4-digit Padlock Code on this PC!
    // =========================================================================
    private static readonly Vector3 WestPcLcdTL = new Vector3(-8.0937f, 23.2484f, 5.3282f);
    private static readonly Vector3 WestPcLcdTR = new Vector3(-7.9655f, 23.2484f, 3.6705f);
    private static readonly Vector3 WestPcLcdBL = new Vector3(-8.2495f, 22.2529f, 5.3162f);
    private static readonly Vector3 WestPcLcdBR = new Vector3(-8.1214f, 22.2529f, 3.6585f);
    private static readonly Vector3 WestPcScreenNormal = new Vector3(-0.98496f, 0.15513f, -0.07614f).normalized;
    private static Vector3 westPcQuadTL, westPcQuadTR, westPcQuadBL, westPcQuadBR, westPcQuadCenter;
    private static Vector3 westPcRightVec, westPcDownVec;
    private static float westPcRightLenSq, westPcDownLenSq;
    private const int WestPcTexW = 640;
    private const int WestPcTexH = 380;
    private const float WestPcInteractMaxDist = 4.6f;

    private struct KeypadBtnDef
    {
        internal string Label;
        internal int X, Y, W, H; // Top-down pixel rect inside [0..640, 0..380]
    }

    private static GameObject westKeypadRootGo;
    private static Mesh westKeypadMesh;
    private static Material westKeypadMat;
    private static Texture2D westKeypadTex;
    private static byte[] westKeypadPixels;
    private static KeypadBtnDef[] westKeypadBtns;
    private static string westEnteredDigits = "";
    private static bool westKeypadUnlockedThisRun;
    private static float westWrongFlashTimer;
    private static int westHoveredBtn = -1;
    private static AudioSource westKeypadAudio;

    // Crisp 5x7 pixel-bitmap font (each row is a 5-bit mask, bit 4 = left .. bit 0 = right)
    private static readonly Dictionary<char, byte[]> PixelFont5x7 = new Dictionary<char, byte[]>
    {
        ['0'] = new byte[] { 0x0E, 0x11, 0x13, 0x15, 0x19, 0x11, 0x0E },
        ['1'] = new byte[] { 0x04, 0x0C, 0x04, 0x04, 0x04, 0x04, 0x0E },
        ['2'] = new byte[] { 0x0E, 0x11, 0x01, 0x02, 0x04, 0x08, 0x1F },
        ['3'] = new byte[] { 0x1F, 0x02, 0x04, 0x02, 0x01, 0x11, 0x0E },
        ['4'] = new byte[] { 0x02, 0x06, 0x0A, 0x12, 0x1F, 0x02, 0x02 },
        ['5'] = new byte[] { 0x1F, 0x10, 0x1E, 0x01, 0x01, 0x11, 0x0E },
        ['6'] = new byte[] { 0x06, 0x08, 0x10, 0x1E, 0x11, 0x11, 0x0E },
        ['7'] = new byte[] { 0x1F, 0x01, 0x02, 0x04, 0x08, 0x08, 0x08 },
        ['8'] = new byte[] { 0x0E, 0x11, 0x11, 0x0E, 0x11, 0x11, 0x0E },
        ['9'] = new byte[] { 0x0E, 0x11, 0x11, 0x0F, 0x01, 0x02, 0x0C },
        ['A'] = new byte[] { 0x0E, 0x11, 0x11, 0x1F, 0x11, 0x11, 0x11 },
        ['C'] = new byte[] { 0x0E, 0x11, 0x10, 0x10, 0x10, 0x11, 0x0E },
        ['D'] = new byte[] { 0x1C, 0x12, 0x11, 0x11, 0x11, 0x12, 0x1C },
        ['E'] = new byte[] { 0x1F, 0x10, 0x10, 0x1E, 0x10, 0x10, 0x1F },
        ['G'] = new byte[] { 0x0E, 0x11, 0x10, 0x17, 0x11, 0x11, 0x0E },
        ['K'] = new byte[] { 0x11, 0x12, 0x14, 0x18, 0x14, 0x12, 0x11 },
        ['L'] = new byte[] { 0x10, 0x10, 0x10, 0x10, 0x10, 0x10, 0x1F },
        ['N'] = new byte[] { 0x11, 0x19, 0x15, 0x13, 0x11, 0x11, 0x11 },
        ['O'] = new byte[] { 0x0E, 0x11, 0x11, 0x11, 0x11, 0x11, 0x0E },
        ['P'] = new byte[] { 0x1E, 0x11, 0x11, 0x1E, 0x10, 0x10, 0x10 },
        ['R'] = new byte[] { 0x1E, 0x11, 0x11, 0x1E, 0x14, 0x12, 0x11 },
        ['T'] = new byte[] { 0x1F, 0x04, 0x04, 0x04, 0x04, 0x04, 0x04 },
        ['U'] = new byte[] { 0x11, 0x11, 0x11, 0x11, 0x11, 0x11, 0x0E },
        ['W'] = new byte[] { 0x11, 0x11, 0x11, 0x15, 0x15, 0x15, 0x0A },
        ['_'] = new byte[] { 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x1F },
        ['<'] = new byte[] { 0x02, 0x04, 0x08, 0x10, 0x08, 0x04, 0x02 },
        [' '] = new byte[] { 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00 },
    };

    private static void KeypadFillRect(int x0, int yTop0, int w, int h, byte r, byte g, byte b)
    {
        if (westKeypadPixels == null) return;
        int x1 = Mathf.Min(WestPcTexW, x0 + w);
        int y1 = Mathf.Min(WestPcTexH, yTop0 + h);
        x0 = Mathf.Max(0, x0);
        yTop0 = Mathf.Max(0, yTop0);
        for (int yTop = yTop0; yTop < y1; yTop++)
        {
            int py = WestPcTexH - 1 - yTop;
            int rowBase = py * WestPcTexW * 4;
            for (int x = x0; x < x1; x++)
            {
                int idx = rowBase + x * 4;
                westKeypadPixels[idx] = r;
                westKeypadPixels[idx + 1] = g;
                westKeypadPixels[idx + 2] = b;
                westKeypadPixels[idx + 3] = 255;
            }
        }
    }

    private static void KeypadDrawBorder(int x, int yTop, int w, int h, int t, byte r, byte g, byte b)
    {
        KeypadFillRect(x, yTop, w, t, r, g, b);
        KeypadFillRect(x, yTop + h - t, w, t, r, g, b);
        KeypadFillRect(x, yTop, t, h, r, g, b);
        KeypadFillRect(x + w - t, yTop, t, h, r, g, b);
    }

    private static void KeypadDrawTextCentered(string text, int cx, int cyTop, int scale, byte r, byte g, byte b)
    {
        if (string.IsNullOrEmpty(text)) return;
        int charW = 5 * scale;
        int gap = scale;
        int totalW = text.Length * charW + (text.Length - 1) * gap;
        int totalH = 7 * scale;
        int startX = cx - totalW / 2;
        int startY = cyTop - totalH / 2;

        for (int ci = 0; ci < text.Length; ci++)
        {
            char ch = char.ToUpperInvariant(text[ci]);
            if (!PixelFont5x7.TryGetValue(ch, out var rows)) continue;
            int gx0 = startX + ci * (charW + gap);
            for (int ry = 0; ry < 7; ry++)
            {
                byte mask = rows[ry];
                if (mask == 0) continue;
                for (int rx = 0; rx < 5; rx++)
                {
                    if ((mask & (1 << (4 - rx))) != 0)
                        KeypadFillRect(gx0 + rx * scale, startY + ry * scale, scale, scale, r, g, b);
                }
            }
        }
    }

    private static unsafe void RedrawWestKeypadTexture()
    {
        if (westKeypadTex == null || westKeypadPixels == null || westKeypadBtns == null) return;

        // 1. Deep cyber-plum monitor backdrop + subtle glowing inner bezel frame
        KeypadFillRect(0, 0, WestPcTexW, WestPcTexH, 18, 13, 34);
        KeypadDrawBorder(6, 6, WestPcTexW - 12, WestPcTexH - 12, 3, 130, 88, 175);

        // 2. Determine state text & colors (White = normal, Red = wrong, Green = correct!)
        byte txtR = 255, txtG = 255, txtB = 255;
        byte hdrR = 236, hdrG = 198, hdrB = 255;
        string header = "ENTER PADLOCK CODE";
        if (westKeypadUnlockedThisRun)
        {
            txtR = 65; txtG = 255; txtB = 120;
            hdrR = 65; hdrG = 255; hdrB = 120;
            header = "PADLOCK UNLOCKED";
        }
        else if (westWrongFlashTimer > 0f)
        {
            txtR = 255; txtG = 60; txtB = 72;
            hdrR = 255; hdrG = 60; hdrB = 72;
            header = "WRONG CODE";
        }
        KeypadDrawTextCentered(header, WestPcTexW / 2, 30, 3, hdrR, hdrG, hdrB);

        // 3. Four digit display slots across the top (yTop = 54..122)
        int slotW = 94, slotH = 68, slotGap = 20;
        int slotsStartX = (WestPcTexW - (4 * slotW + 3 * slotGap)) / 2;
        for (int i = 0; i < 4; i++)
        {
            int sx = slotsStartX + i * (slotW + slotGap);
            KeypadFillRect(sx, 54, slotW, slotH, 34, 26, 56);
            byte br = westKeypadUnlockedThisRun ? (byte)65 : (westWrongFlashTimer > 0f ? (byte)240 : (byte)150);
            byte bg = westKeypadUnlockedThisRun ? (byte)230 : (westWrongFlashTimer > 0f ? (byte)60 : (byte)115);
            byte bb = westKeypadUnlockedThisRun ? (byte)110 : (westWrongFlashTimer > 0f ? (byte)72 : (byte)195);
            KeypadDrawBorder(sx, 54, slotW, slotH, 3, br, bg, bb);

            string glyph = i < westEnteredDigits.Length ? westEnteredDigits[i].ToString() : "_";
            KeypadDrawTextCentered(glyph, sx + slotW / 2, 54 + slotH / 2, 6, txtR, txtG, txtB);
        }

        // 4. 3x4 Numeric Keypad buttons (1..9, C, 0, <)
        for (int i = 0; i < westKeypadBtns.Length; i++)
        {
            var b = westKeypadBtns[i];
            bool hovered = (!westKeypadUnlockedThisRun && i == westHoveredBtn);
            byte fr, fg, fb, or_, og, ob;
            if (westKeypadUnlockedThisRun)
            {
                fr = 28; fg = 54; fb = 40;
                or_ = 65; og = 165; ob = 98;
            }
            else if (hovered)
            {
                fr = 132; fg = 74; fb = 178;
                or_ = 250; og = 205; ob = 255;
            }
            else
            {
                fr = 48; fg = 38; fb = 78;
                or_ = 128; og = 98; ob = 172;
            }
            KeypadFillRect(b.X, b.Y, b.W, b.H, fr, fg, fb);
            KeypadDrawBorder(b.X, b.Y, b.W, b.H, hovered ? 3 : 2, or_, og, ob);
            KeypadDrawTextCentered(b.Label, b.X + b.W / 2, b.Y + b.H / 2, 4, 255, 255, 255);
        }

        fixed (byte* ptr = westKeypadPixels)
            westKeypadTex.LoadRawTextureData((IntPtr)ptr, westKeypadPixels.Length);
        westKeypadTex.Apply(false, false);
    }

    private static void PlayWestKeypadTone(float pitch, float vol)
    {
        if (westKeypadAudio == null || orbClip == null) return;
        westKeypadAudio.Stop();
        westKeypadAudio.pitch = pitch;
        westKeypadAudio.volume = vol;
        westKeypadAudio.clip = orbClip;
        westKeypadAudio.Play();
    }

    private static void LockFrontDoorDigitalPadlockToPcOnly(int activeHandle)
    {
        int locked = 0;
        var allTfs = Resources.FindObjectsOfTypeAll(Il2CppType.Of<Transform>());
        if (allTfs != null)
        {
            for (int i = 0; i < allTfs.Length; i++)
            {
                var tf = allTfs[i]?.TryCast<Transform>();
                if (tf == null || tf.gameObject == null || tf.gameObject.scene.handle != activeHandle) continue;
                if (!string.Equals(tf.name, "DigitalPadlock", StringComparison.OrdinalIgnoreCase)) continue;

                // Untag & disable collider so aiming at DigitalPadlock NEVER shows (E) prompt and holding the
                // Padlock code card cannot unlock it directly (MeshRenderer stays visible until unlocked via PC!).
                tf.tag = "Untagged";
                tf.gameObject.layer = 0;
                foreach (var c in tf.GetComponents<Collider>())
                    if (c != null) c.enabled = false;
                locked++;
            }
        }
        if (locked > 0)
        {
            digitalPadlockLockedToPc = true;
            Log?.Invoke("[WestPcKeypad] Disabled direct (E) interaction on DigitalPadlock (locked=" + locked + ") -> PC monitor keypad ONLY.");
        }
    }

    private static void EnsureWestPcKeypadSpawned()
    {
        if (westKeypadRootGo != null) return;
        if (string.IsNullOrEmpty(runPadlockCodeRaw))
            RegenerateRunPadlockCodeTexture();

        // Build 3x4 keypad button layout in top-down pixel coordinates [0..640, 0..380]
        string[] labels = { "1", "2", "3", "4", "5", "6", "7", "8", "9", "C", "0", "<" };
        westKeypadBtns = new KeypadBtnDef[12];
        int btnW = 136, btnH = 48, gx = 18, gy = 10;
        int gridStartX = (WestPcTexW - (3 * btnW + 2 * gx)) / 2;
        int gridStartY = 140;
        for (int idx = 0; idx < 12; idx++)
        {
            int r = idx / 3;
            int c = idx % 3;
            westKeypadBtns[idx] = new KeypadBtnDef
            {
                Label = labels[idx],
                X = gridStartX + c * (btnW + gx),
                Y = gridStartY + r * (btnH + gy),
                W = btnW,
                H = btnH
            };
        }

        westKeypadPixels = new byte[WestPcTexW * WestPcTexH * 4];
        westKeypadTex = new Texture2D(WestPcTexW, WestPcTexH, TextureFormat.RGBA32, false)
        {
            name = "MiSide_WestPcKeypadTex",
            wrapMode = TextureWrapMode.Clamp,
            filterMode = FilterMode.Bilinear,
            anisoLevel = 4,
            hideFlags = HideFlags.HideAndDontSave
        };

        // Compute exact 4 LCD corners inset 1.2% inside the pink monitor bezel and nudged +5mm along exact screen normal
        const float inset = 0.012f;
        const float nOff = 0.005f;
        Vector3 nShift = WestPcScreenNormal * nOff;
        Vector3 Bilinear(float u, float vTop)
        {
            Vector3 top = Vector3.Lerp(WestPcLcdTL, WestPcLcdTR, u);
            Vector3 bot = Vector3.Lerp(WestPcLcdBL, WestPcLcdBR, u);
            return Vector3.Lerp(top, bot, vTop) + nShift;
        }
        westPcQuadTL = Bilinear(inset, inset);
        westPcQuadTR = Bilinear(1f - inset, inset);
        westPcQuadBL = Bilinear(inset, 1f - inset);
        westPcQuadBR = Bilinear(1f - inset, 1f - inset);
        westPcQuadCenter = 0.25f * (westPcQuadTL + westPcQuadTR + westPcQuadBL + westPcQuadBR);
        westPcRightVec = westPcQuadTR - westPcQuadTL;
        westPcDownVec = westPcQuadBL - westPcQuadTL;
        westPcRightLenSq = Mathf.Max(1e-5f, westPcRightVec.sqrMagnitude);
        westPcDownLenSq = Mathf.Max(1e-5f, westPcDownVec.sqrMagnitude);

        // 3D quad in exact monitor plane (vertices stored local to westPcQuadCenter)
        westKeypadMesh = new Mesh { name = "MiSide_WestPcKeypadQuad", hideFlags = HideFlags.HideAndDontSave };
        westKeypadMesh.vertices = new[]
        {
            westPcQuadBL - westPcQuadCenter,
            westPcQuadTL - westPcQuadCenter,
            westPcQuadTR - westPcQuadCenter,
            westPcQuadBR - westPcQuadCenter,
        };
        westKeypadMesh.normals = new[] { WestPcScreenNormal, WestPcScreenNormal, WestPcScreenNormal, WestPcScreenNormal };
        westKeypadMesh.uv = new[] { new Vector2(0f, 0f), new Vector2(0f, 1f), new Vector2(1f, 1f), new Vector2(1f, 0f) };
        westKeypadMesh.triangles = new[] { 0, 1, 2, 0, 2, 3 };
        westKeypadMesh.RecalculateBounds();

        Shader unlitShader = Shader.Find("Unlit/Texture");
        if (unlitShader != null)
        {
            westKeypadMat = new Material(unlitShader)
            {
                name = "MiSide_WestPcKeypadMat",
                hideFlags = HideFlags.HideAndDontSave
            };
            westKeypadMat.SetTexture("_MainTex", westKeypadTex);
        }
        else
        {
            westKeypadMat = CreateSandroneMaterial("MiSide_WestPcKeypadMat", westKeypadTex, Color.white);
        }

        westKeypadRootGo = new GameObject("MiSide_WestPcPadlockKeypad");
        westKeypadRootGo.transform.position = westPcQuadCenter;
        westKeypadRootGo.transform.rotation = Quaternion.identity;
        westKeypadRootGo.AddComponent<MeshFilter>().sharedMesh = westKeypadMesh;
        var mr = westKeypadRootGo.AddComponent<MeshRenderer>();
        mr.sharedMaterial = westKeypadMat;
        mr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        mr.receiveShadows = false;

        westKeypadAudio = westKeypadRootGo.AddComponent<AudioSource>();
        westKeypadAudio.playOnAwake = false;
        westKeypadAudio.loop = false;
        westKeypadAudio.spatialBlend = 0.65f;
        westKeypadAudio.minDistance = 1.5f;
        westKeypadAudio.maxDistance = 12f;

        westWrongFlashTimer = 0f;
        westHoveredBtn = -1;
        westEnteredDigits = westKeypadUnlockedThisRun ? runPadlockCodeRaw : "";
        RedrawWestKeypadTexture();
        Log?.Invoke("[WestPcKeypad] Spawned flush monitor keypad inside tilted PC bezel at " + westPcQuadCenter + " (runCode=" + runPadlockCodeRaw + ").");
    }

    private static void UnlockFrontDoorDigitalPadlock()
    {
        int unlockedObjects = 0;
        bool playedBoltAnim = false;
        Vector3 padlockSoundPos = new Vector3(-0.5f, 16.5f, 13.5f);

        var exitCheck = Fast.Find<CheckExitDoor>();
        if (exitCheck != null)
        {
            exitCheck.DpadlockBort = true;
            unlockedObjects++;
        }

        var allTfs = Resources.FindObjectsOfTypeAll(Il2CppType.Of<Transform>());
        if (allTfs != null)
        {
            for (int i = 0; i < allTfs.Length; i++)
            {
                var tf = allTfs[i]?.TryCast<Transform>();
                if (tf == null || tf.gameObject == null || tf.gameObject.scene.handle != sceneHandle) continue;

                if (string.Equals(tf.name, "DigitalPadlock", StringComparison.OrdinalIgnoreCase))
                {
                    padlockSoundPos = tf.position;
                    // Drop the digital padlock naturally off the latch just like vanilla Granny
                    // while keeping it untagged so it never shows an (E) prompt again.
                    tf.tag = "Untagged";
                    tf.gameObject.layer = 0;
                    var rb = tf.GetComponent<Rigidbody>();
                    if (rb != null)
                    {
                        foreach (var c in tf.GetComponents<Collider>())
                            if (c != null) c.enabled = true;
                        rb.isKinematic = false;
                        rb.useGravity = true;
                        rb.WakeUp();
                        rb.AddForce(new Vector3(0f, -0.35f, -1.1f), ForceMode.Impulse);
                    }
                    else
                    {
                        foreach (var c in tf.GetComponents<Collider>())
                            if (c != null) c.enabled = false;
                        tf.gameObject.SetActive(false);
                    }
                    unlockedObjects++;
                }
                else if (string.Equals(tf.name, "DdoorLock", StringComparison.OrdinalIgnoreCase))
                {
                    foreach (var c in tf.GetComponents<Collider>())
                        if (c != null) c.enabled = false;

                    // Play Granny's native sliding bolt bar animation ("DlockAnim") on child L1!
                    var boltTf = tf.Find("L1");
                    if (boltTf != null)
                    {
                        var l1Anim = boltTf.GetComponent<Animation>();
                        if (l1Anim != null)
                        {
                            l1Anim.enabled = true;
                            l1Anim.wrapMode = WrapMode.ClampForever;
                            if (l1Anim.GetClip("DlockAnim") != null)
                                l1Anim.Play("DlockAnim");
                            else
                                l1Anim.Play();
                            playedBoltAnim = true;
                            unlockedObjects++;
                        }
                    }
                }
            }
        }

        // Play vanilla lock unlock sound at the front door padlock
        var pickUp = Fast.Find<PickUp>();
        if (pickUp != null)
        {
            AudioClip unlockClip = pickUp.vind2Lockopen ?? pickUp.safeDoorOpen ?? pickUp.openSpinLock;
            if (unlockClip != null)
                AudioSource.PlayClipAtPoint(unlockClip, padlockSoundPos, Mathf.Clamp01(0.95f * MiSideMusic.SfxVolume));
        }

        var inv = Fast.Find<InventoryController>();
        if (inv != null && inv.NeedpadlockCodeText != null)
            inv.NeedpadlockCodeText.SetActive(false);

        Log?.Invoke("[WestPcKeypad] Correct code (" + runPadlockCodeRaw + ") entered -> unlocked Main Front Door DigitalPadlock (DpadlockBort=true, boltAnim=" + playedBoltAnim + ", objs=" + unlockedObjects + ")!");
    }

    private static void TickWestPcKeypad()
    {
        if (westKeypadRootGo == null || westKeypadBtns == null) return;
        if (Time.timeScale <= 0.01f) return;

        bool dirty = false;

        if (westWrongFlashTimer > 0f)
        {
            westWrongFlashTimer -= Time.deltaTime;
            if (westWrongFlashTimer <= 0f)
            {
                westWrongFlashTimer = 0f;
                westEnteredDigits = "";
                dirty = true;
            }
        }

        int newHover = -1;
        if (!westKeypadUnlockedThisRun && !Cursor.visible)
        {
            Camera cam = FindGameplayCamera();
            if (cam != null)
            {
                Vector3 camPos = cam.transform.position;
                Vector3 fwd = cam.transform.forward;
                float dist = Vector3.Distance(camPos, westPcQuadCenter);
                float denom = Vector3.Dot(fwd, WestPcScreenNormal);
                float side = Vector3.Dot(camPos - westPcQuadCenter, WestPcScreenNormal);
                if (dist <= WestPcInteractMaxDist && side > 0.05f && denom < -0.20f)
                {
                    float t = Vector3.Dot(westPcQuadCenter - camPos, WestPcScreenNormal) / denom;
                    if (t > 0.10f && t <= WestPcInteractMaxDist + 0.6f)
                    {
                        Vector3 hit = camPos + fwd * t;
                        Vector3 rel = hit - westPcQuadTL;
                        float u = Vector3.Dot(rel, westPcRightVec) / westPcRightLenSq;
                        float vTop = Vector3.Dot(rel, westPcDownVec) / westPcDownLenSq;
                        if (u >= 0f && u <= 1f && vTop >= 0f && vTop <= 1f)
                        {
                            float px = u * WestPcTexW;
                            float py = vTop * WestPcTexH;
                            for (int i = 0; i < westKeypadBtns.Length; i++)
                            {
                                var b = westKeypadBtns[i];
                                if (px >= b.X && px <= b.X + b.W && py >= b.Y && py <= b.Y + b.H)
                                {
                                    newHover = i;
                                    break;
                                }
                            }
                        }
                    }
                }
            }
        }

        if (newHover != westHoveredBtn)
        {
            westHoveredBtn = newHover;
            dirty = true;
        }

        if (!westKeypadUnlockedThisRun && westWrongFlashTimer <= 0f && westHoveredBtn >= 0 && Input.GetMouseButtonDown(0))
        {
            string lbl = westKeypadBtns[westHoveredBtn].Label;
            if (lbl == "C")
            {
                westEnteredDigits = "";
                dirty = true;
                PlayWestKeypadTone(1.65f, 0.45f);
            }
            else if (lbl == "<")
            {
                if (westEnteredDigits.Length > 0)
                    westEnteredDigits = westEnteredDigits.Substring(0, westEnteredDigits.Length - 1);
                dirty = true;
                PlayWestKeypadTone(1.65f, 0.45f);
            }
            else if (westEnteredDigits.Length < 4)
            {
                westEnteredDigits += lbl;
                dirty = true;
                if (westEnteredDigits.Length < 4)
                {
                    PlayWestKeypadTone(1.90f, 0.45f);
                }
                else if (string.Equals(westEnteredDigits, runPadlockCodeRaw, StringComparison.Ordinal))
                {
                    westKeypadUnlockedThisRun = true;
                    westHoveredBtn = -1;
                    PlayWestKeypadTone(1.25f, 0.85f);
                    UnlockFrontDoorDigitalPadlock();
                }
                else
                {
                    westWrongFlashTimer = 1.05f;
                    PlayWestKeypadTone(0.55f, 0.75f);
                }
            }
        }

        if (dirty)
            RedrawWestKeypadTexture();
    }

    private static void CleanupWestPcKeypadScene()
    {
        westHoveredBtn = -1;
        westWrongFlashTimer = 0f;
        westKeypadBtns = null;
        westKeypadAudio = null;
        westKeypadPixels = null;
        if (westKeypadRootGo != null) { UnityEngine.Object.Destroy(westKeypadRootGo); westKeypadRootGo = null; }
        if (westKeypadMesh != null) { UnityEngine.Object.Destroy(westKeypadMesh); westKeypadMesh = null; }
        if (westKeypadMat != null) { UnityEngine.Object.Destroy(westKeypadMat); westKeypadMat = null; }
        if (westKeypadTex != null) { UnityEngine.Object.Destroy(westKeypadTex); westKeypadTex = null; }
    }
}

[HarmonyPatch(typeof(ClickPlayButton), "TaskOnClick")]
internal static class MenuClickPlayResetAnimPatch
{
    [HarmonyPrefix]
    private static void Prefix(ClickPlayButton __instance)
    {
        MiSideAchievements.OnBeforeClickPlay(__instance);
    }
}

[HarmonyPatch(typeof(PlayerWindowController), "jumpOut")]
internal static class DejavuWindowJumpOutPatch
{
    [HarmonyPrefix]
    private static bool Prefix(PlayerWindowController __instance)
    {
        return MiSideAchievements.OnWindowJumpOutAttempt(__instance);
    }
}

[HarmonyPatch(typeof(PlayerWindowController), "jumpIn")]
internal static class DejavuWindowJumpInPatch
{
    [HarmonyPrefix]
    private static bool Prefix()
    {
        return !MiSideAchievements.DejavuTriggeredThisRun;
    }
}

[HarmonyPatch(typeof(CanJumpOut), "OnTriggerEnter")]
internal static class DejavuCanJumpOutTriggerPatch
{
    [HarmonyPrefix]
    private static bool Prefix()
    {
        return !MiSideAchievements.DejavuTriggeredThisRun;
    }
}

[HarmonyPatch(typeof(CanJumpIn), "OnTriggerEnter")]
internal static class DejavuCanJumpInTriggerPatch
{
    [HarmonyPrefix]
    private static bool Prefix()
    {
        return !MiSideAchievements.DejavuTriggeredThisRun;
    }
}
