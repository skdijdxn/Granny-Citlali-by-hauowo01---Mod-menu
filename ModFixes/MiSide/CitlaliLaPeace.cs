using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using BepInEx;
using CitlaliMod;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using UnityEngine;
using UnityEngine.AI;
using UnityEngine.Bindings;
using UnityEngine.Rendering;

// La Peace mode (DiffData == 4) friendly walking Citlali companion + shared Face expressions / Easy mode Eye emoji / all-mode blinking:
//  - Replaces sleeping Citlali in La Peace mode (koRig knock-out sleep in Easy/Normal/Hard/Yandere is untouched).
//  - Uses all 6 La Peace animations + embedded Show01/Show02 SFX & Voice_JP audio strips.
//  - Neutral Basis Face in La Peace (Eye_Pouting = 0, Mouth_Pouting = 0, Mouth_Pout = 0).
//  - Non-interruptible Idle_Show_01 & Idle_Show_02 (must finish -> Standby even when follow/orbit triggers).
//  - Walks at Normal mode speed (4.6f), always knows player location, solid hitbox + door opener + pocket card.
//  - Immediately follows when farther than 4 person heights (~19.37u) or on another floor.
//  - Close orbit around player (~1.15u = 1/4 previous distance) after 15s of player stillness until player moves.
//  - Smooth 1.0s ease-in-out gentle head turn (max 30 deg) + pupils aiming straight at player (+/-24H, +/-15V).
//  - Full Show01/Show02 props (Ghost01 pillow, ShowCup, Startled_Icon, ShowBook, Ghost02 Itzpapa, Shock_Icon)
//    with clean baked alpha (no black background) + glowing sparkle star VFX.
//  - Easy mode (DiffData == 1): shows transparent 'Eye emoji' on Citlali's face + sets Eye_Close = 1.
//  - All modes EXCEPT Easy (Normal, Hard, Yandere, La Peace, Menu): natural periodic Eye_Close blinking!
internal static class CitlaliLaPeace
{
    private enum AnimState
    {
        Standby,
        IdleShow01,
        IdleShow02,
        AkimboStart,
        AkimboLoop,
        AkimboEnd,
        ThinkStart,
        ThinkLoop,
        ThinkEnd,
        IdleToWalk,
        Walk,
        WalkToIdle
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RawBoneWeight1
    {
        internal float weight;
        internal int boneIndex;
    }

    private sealed class FaceShapeKey
    {
        internal string Name;
        internal int[] Indices;
        internal Vector3[] Deltas;
    }

    private sealed class SkinnedMeshDef
    {
        internal string Name;
        internal Vector3[] Pos, Nor;
        internal Vector2[] Uv;
        internal string[] BoneNames;
        internal int[] BoneIdx;
        internal float[] Weights;
        internal int[] Tris;
    }

    private sealed class RigidPropDef
    {
        internal string Name;
        internal int ShowId; // 1 = Show01, 2 = Show02
        internal bool Emissive;
        internal Texture2D Tex;
        internal Vector3[] Pos, Nor;
        internal Vector2[] Uv;
        internal int[] Tris;
        internal int Frames;
        internal float Fps;
        internal byte[] Vis;
        internal float[] FrameTrs; // Frames * 10
    }

    private sealed class SkinnedPropBoneDef
    {
        internal string Name;
        internal int ParentIdx;
        internal Vector3 RestPos, RestScale;
        internal Quaternion RestRot;
    }

    private sealed class SkinnedPropDef
    {
        internal string Name;
        internal int ShowId; // 2 = Show02
        internal Texture2D Tex;
        internal SkinnedPropBoneDef[] Bones;
        internal SkinnedMeshDef[] Meshes;
        internal int Frames;
        internal float Fps;
        internal byte[] Vis;
        internal float[] RootFrames; // Frames * 10
        internal float[] BoneFrames; // Frames * Bones.Length * 10
    }

    private sealed class EyeEmojiDef
    {
        internal Texture2D Tex;
        internal Mesh Mesh;
        internal Material Mat;
    }

    private sealed class ShowAudioClipDef
    {
        internal string Name;
        internal int ShowId; // 1 = Show01, 2 = Show02
        internal bool IsVoice;
        internal float StartSec;
        internal float Volume;
        internal AudioClip Clip;
    }

    private sealed class ExtrasAsset
    {
        internal int FaceVertCount;
        internal Vector3[] FaceNeutralPos;
        internal Vector3[] FaceNeutralNor;
        internal FaceShapeKey[] ShapeKeys;
        internal int Show01Frames, Show02Frames;
        internal float Show01Fps, Show02Fps;
        internal float[] Show01Weights, Show02Weights; // frames * skCount
        internal int EyeCloseIdx = -1;
        internal int EyeWinkCLIdx = -1;
        internal int EyeWinkCRIdx = -1;
        internal int EyeWinkDIdx = -1;
        internal int MouthPero01Idx = -1;
        internal int EyeWinkARIdx = -1;
        internal int EyeWinkALIdx = -1;
        internal int MouthSmile01Idx = -1;
        internal int MouthLine02Idx = -1;
        internal int[] LeftEyeCloseIndices = Array.Empty<int>();
        internal int[] RightEyeCloseIndices = Array.Empty<int>();

        internal Texture2D Ghost01Tex;
        internal SkinnedMeshDef[] Ghost01Meshes;
        internal RigidPropDef[] RigidProps;
        internal SkinnedPropDef[] SkinnedProps;
        internal Mesh SparkleMesh;
        internal EyeEmojiDef EyeEmoji;
    }

    private sealed class RigidPropRuntime
    {
        internal RigidPropDef Def;
        internal GameObject Go;
        internal MeshRenderer Renderer;
        internal Material Mat;
        internal bool UsesFallbackMat;
    }

    private sealed class SkinnedPropRuntime
    {
        internal SkinnedPropDef Def;
        internal GameObject RootGo;
        internal Transform[] Bones;
        internal SkinnedMeshRenderer[] Renderers;
        internal Material Mat;
        internal bool UsesFallbackMat;
    }

    private sealed class SparkleParticle
    {
        internal Transform Tf;
        internal MeshRenderer Renderer;
        internal Material Mat;
        internal Color BaseColor;
        internal float PhaseOffset;
        internal float Speed;
        internal float Radius;
        internal float HeightBase;
        internal float HeightRise;
        internal float BaseScale;
        internal float SpinSpeed;
        internal float OrbitSpeed;
    }

    private sealed class GameplayFaceState
    {
        internal SkinnedMeshRenderer FaceSmr;
        internal Vector3[] BaseVerts;
        internal Vector3[] WorkVerts;
        internal Transform DefHeadBone;
        internal Transform PupilLBone;
        internal Transform PupilRBone;
        internal GameObject EyeEmojiGo;
        internal float BlinkCooldown;
        internal float BlinkPhase;
        internal bool BlinkDoublePending;
        internal float LastEyeCloseWeight;
        internal bool PupilsZeroed;
    }

    private sealed class Rig
    {
        internal CitlaliInstance Instance;
        internal GameObject Anchor;
        internal GameObject CitlaliRoot;
        internal NavMeshAgent Agent;
        internal Collider BodyCollider;
        internal CharacterController IgnoredOrbitPlayerCc;
        internal Transform PocketBone;
        internal Transform[] Bones;
        internal float Scale;

        // 3D AudioSources for Show01 & Show02 SFX + Voice_JP
        internal AudioSource ShowSfxSource;
        internal AudioSource ShowVoiceSource;
        internal bool ShowSfxPlayed;
        internal bool ShowVoicePlayed;
        internal bool ShowAudioPausedByMenu;

        // Head & pupil look-at bones (parallel DEF + ORG head chains share exact pivot!)
        internal Transform DefHeadBone;
        internal Transform OrgHeadBone;
        internal Transform EyeLBone;
        internal Transform EyeRBone;
        internal Transform PupilLBone;
        internal Transform PupilRBone;

        // Animation blending arrays
        internal Vector3[] CurP, TgtP, FromP;
        internal Quaternion[] CurR, TgtR, FromR;
        internal Vector3[] CurS, TgtS, FromS;
        internal float FadeTime, FadeDur;

        // FSM state
        internal AnimState State;
        internal float StateTime;
        internal bool PendingFollowAfterShow;
        internal bool PendingStopAfterWalkCycle;
        internal int IdleLoopTargetCycles;
        internal float StandbyMinUntil;
        internal float NextShowRollAt;
        internal float NextWalkPauseRollAt;
        internal float NextRepathAt;
        internal float StuckTimer;

        // Yummy achievement (Sweet Madame gift) expression & 3s standby lock state
        internal bool YummyReactActive;
        internal float YummyReactElapsed;
        internal bool YummyHappyPermanent;
        internal float YummyHappyBlend;

        // "Please close the fridge" achievement state (triggers after any fridge door stays open >= 10s)
        internal float FridgeOpenTimer;
        internal bool GoingToCloseFridge;

        // Companion behaviors (Image 7 Attic Spider Room button, local fallen-object tidying, idle Akimbo/Think painting gaze)
        internal float SceneElapsed;
        internal bool CompanionWorldScanned;
        internal bool GoingToSpiderButton;
        internal bool SpiderLuckaClosed;
        internal float SpiderButtonTimeout;
        internal float SpiderButtonRetryAt;
        internal readonly List<TidyProp> TidyProps = new List<TidyProp>();
        internal TidyProp ActiveTidyProp;
        internal float TidyTimeout;
        internal readonly List<PaintingSpot> PaintingSpots = new List<PaintingSpot>();
        internal bool GazingAtPainting;
        internal Vector3 GazePaintingPos;

        // Smooth stair speed reduction hysteresis
        internal float OnStairsHoldTimer;

        // 60s player stillness close-orbit state & "are you here?" 3-lap tracking
        internal Vector3 LastPlayerStillPos;
        internal bool HasLastPlayerPos;
        internal float PlayerStillTimer;
        internal bool IsCircling;
        internal float OrbitAngle;
        internal float OrbitDir;
        internal float OrbitRadius;
        internal Vector3 CurrentOrbitGoal;
        internal bool HasOrbitGoal;
        internal bool HasOrbitTrackAngle;
        internal float OrbitPrevTrackDeg;
        internal float OrbitAccumulatedDeg;
        internal bool AreYouHereUnlockedThisRun;

        // Smooth 1.0s ease-in-out Head (gentle, max 30 deg) + Pupil (aim straight at player) look-at for 5-10s
        internal bool LookingAtPlayer;
        internal float LookTimer;
        internal float HeadBlendRaw; // 0..1 over 1.0s
        internal float EyeBlendRaw;  // 0..1 over 0.35s
        internal float TrackedHeadYaw, TrackedHeadPitch;
        internal float TrackedEyeYaw, TrackedEyePitch;

        // Face shape keys & natural eye blinking
        internal SkinnedMeshRenderer FaceSmr;
        internal Vector3[] FaceBaseVerts;
        internal Vector3[] FaceWorkVerts;
        internal bool FaceLastHadDeform;
        internal float BlinkCooldown;
        internal float BlinkPhase; // >= 0 while blinking
        internal bool BlinkDoublePending;

        // Ghost01 pillow + Show01/Show02 props + Sparkle VFX
        internal readonly List<GameObject> Ghost01Objects = new List<GameObject>();
        internal Material Ghost01Mat;
        internal bool Ghost01UsesFallbackMat;
        internal readonly List<RigidPropRuntime> RigidProps = new List<RigidPropRuntime>();
        internal readonly List<SkinnedPropRuntime> SkinnedProps = new List<SkinnedPropRuntime>();
        internal GameObject SparkleRoot;
        internal float SparkleFadeAlpha;
        internal float SparkleElapsed;
        internal bool SparkleWasShow2;
        internal readonly List<SparkleParticle> Sparkles = new List<SparkleParticle>();
        internal readonly List<Material> OwnedMaterials = new List<Material>();
        internal readonly List<Mesh> OwnedMeshes = new List<Mesh>();
    }

    private sealed class TidyProp
    {
        internal Transform Tf;
        internal Rigidbody Rb;
        internal Vector3 HomePos;
        internal Quaternion HomeRot;
        internal bool HomeIsKinematic;
        internal float FallenSec;
        internal float CooldownUntil;
    }

    private sealed class PaintingSpot
    {
        internal string Name;
        internal Vector3 WorldPos;
        internal Vector3 StandPos;
        internal float CooldownUntil;
    }

    private const float PersonHeight = 4.842f;
    private const float FourPersonDist = PersonHeight * 4.0f; // ~19.37u
    private const float FloorDiffThreshold = 4.2f;
    private const float NormalWalkSpeed = 4.6f;
    private const float StairSpeedMultiplier = 0.74f; // Slightly slower when walking up/down stairs
    private const float FollowStopDist = 5.4f;
    private const float FollowResumeDist = 11.4f; // Leaves room for 1 full walk cycle + transition without crowding player!
    private const float FridgeOpenTriggerSec = 10.0f;
    private static readonly Vector3 FridgeStandPos = new Vector3(17.0f, 13.27f, 10.6f);
    private static readonly Vector3 FridgeDoorWorldPos = new Vector3(17.35f, 13.27f, 12.65f);
    private static readonly Vector3 SpiderButtonStandPos = new Vector3(5.15f, 33.85f, 2.71f);
    private static readonly Vector3 SpiderButtonWorldPos = new Vector3(6.74f, 36.30f, 2.71f);
    private const float TidyFallenTriggerSec = 5.0f;
    private const float TidyPlayerRadius = 13.5f;
    private const float TidyCancelPlayerRadius = 16.5f;
    private const float PaintingAdmireTargetSec = 5.0f;
    private const float PlayerStillTriggerSec = 60.0f; // 1 minute stillness -> orbit player
    private const float PlayerMoveResetDist = 0.25f;
    private const float CloseOrbitRadius = 2.30f; // 2x previous 1.15u close orbit radius
    private const float HeadTurnDurationSec = 1.0f;
    private const float EyeTurnDurationSec = 0.35f;
    private const float HeadMaxAngleDeg = 30.0f;
    private const float HeadGentleYawCapDeg = 24.0f;
    private const float HeadGentlePitchCapDeg = 12.0f;
    private const float PupilMaxYawDeg = 24.0f;
    private const float PupilMaxUpPitchDeg = 6.0f;
    private const float PupilMaxDownPitchDeg = 13.0f;
    private const float SparkleFadeOutSec = 0.5f;

    private static ExtrasAsset cachedExtras;
    private static bool extrasLoadAttempted;
    private static List<ShowAudioClipDef> cachedAudioClips;
    private static bool audioLoadAttempted;
    private static Rig activeRig;
    private static Transform cachedPlayerTf;
    private static CharacterController cachedPlayerCc;
    private static readonly Dictionary<CitlaliInstance, GameplayFaceState> GameplayFaces = new Dictionary<CitlaliInstance, GameplayFaceState>();
    private static readonly Dictionary<CitlaliInstance, Rig> GameplayShow01Rigs = new Dictionary<CitlaliInstance, Rig>();

    private static string Dir { get { return Path.Combine(Paths.PluginPath, "CitlaliMod"); } }

    internal static bool IsOwned(CitlaliInstance inst)
    {
        return activeRig != null && ReferenceEquals(inst, activeRig.Instance);
    }

    internal static bool IsInIdleShow
    {
        get
        {
            return activeRig != null &&
                   (activeRig.State == AnimState.IdleShow01 || activeRig.State == AnimState.IdleShow02);
        }
    }

    internal static bool TryGetPosition(out Vector3 pos)
    {
        if (activeRig != null && activeRig.Anchor != null)
        {
            pos = activeRig.Anchor.transform.position;
            return true;
        }
        pos = Vector3.zero;
        return false;
    }

    internal static bool TryGetPocketRig(out Transform pocketBone, out Collider bodyCollider)
    {
        if (activeRig != null && activeRig.PocketBone != null)
        {
            pocketBone = activeRig.PocketBone;
            bodyCollider = activeRig.BodyCollider;
            return true;
        }
        pocketBone = null;
        bodyCollider = null;
        return false;
    }

    internal static void TriggerYummyReaction()
    {
        if (activeRig == null) return;
        activeRig.YummyReactActive = true;
        activeRig.YummyReactElapsed = 0f;
        activeRig.YummyHappyPermanent = true;
        activeRig.YummyHappyBlend = 1f;
        activeRig.PendingStopAfterWalkCycle = false;
        activeRig.PendingFollowAfterShow = false;
        activeRig.IsCircling = false;
        activeRig.HasOrbitGoal = false;
        activeRig.HasOrbitTrackAngle = false;
        activeRig.OrbitAccumulatedDeg = 0f;
        SetOrbitIgnorePlayerCollision(activeRig, false);
        if (activeRig.Agent != null && activeRig.Agent.isOnNavMesh)
        {
            activeRig.Agent.isStopped = true;
            activeRig.Agent.ResetPath();
            activeRig.Agent.velocity = Vector3.zero;
        }
        TransitionTo(activeRig, AnimState.Standby, 0.16f);
        activeRig.StandbyMinUntil = Time.time + 3.0f;
        activeRig.NextShowRollAt = Time.time + 6.0f;
        CitlaliAnimExtras.Log?.Invoke("[LaPeace] Triggered Yummy happy expression (3s Standby lock + 1s fade -> permanent Mouth_Smile01 & Mouth_Line02).");
    }

    internal static void ClearGameplayFaceCache()
    {
        foreach (var kv in GameplayFaces)
        {
            if (kv.Value != null && kv.Value.EyeEmojiGo != null)
                UnityEngine.Object.Destroy(kv.Value.EyeEmojiGo);
        }
        GameplayFaces.Clear();

        foreach (var kv in GameplayShow01Rigs)
        {
            var gr = kv.Value;
            if (gr == null) continue;
            foreach (var g in gr.Ghost01Objects) if (g != null) UnityEngine.Object.Destroy(g);
            foreach (var rp in gr.RigidProps) if (rp.Go != null) UnityEngine.Object.Destroy(rp.Go);
            foreach (var sp in gr.SkinnedProps) if (sp.RootGo != null) UnityEngine.Object.Destroy(sp.RootGo);
            if (gr.SparkleRoot != null) UnityEngine.Object.Destroy(gr.SparkleRoot);
            foreach (var m in gr.OwnedMaterials) if (m != null) UnityEngine.Object.Destroy(m);
            foreach (var mesh in gr.OwnedMeshes) if (mesh != null) UnityEngine.Object.Destroy(mesh);
        }
        GameplayShow01Rigs.Clear();
    }

    internal static void OnNewDayStarted()
    {
        DestroyRig();
    }

    internal static void DestroyRig()
    {
        cachedPlayerTf = null;
        cachedPlayerCc = null;
        if (activeRig == null) return;
        try
        {
            SetOrbitIgnorePlayerCollision(activeRig, false);
            if (activeRig.Instance != null)
            {
                var r = (GameObject)CitlaliAnimExtras.FRoot.GetValue(activeRig.Instance);
                if (r != null) UnityEngine.Object.Destroy(r);
            }
            if (activeRig.Anchor != null) UnityEngine.Object.Destroy(activeRig.Anchor);
            foreach (var m in activeRig.OwnedMaterials)
                if (m != null) UnityEngine.Object.Destroy(m);
            foreach (var mesh in activeRig.OwnedMeshes)
                if (mesh != null) UnityEngine.Object.Destroy(mesh);
        }
        catch { }
        activeRig = null;
    }

    // ---- Binary loaders: citlali_lapeace_extras.bin (CLPX0002) & citlali_lapeace_audio.bin (CLPA0001) ----
    private static Texture2D ReadTexture(BinaryReader r)
    {
        string name = CitlaliAnimExtras.ReadStr(r);
        int w = r.ReadInt32();
        int h = r.ReadInt32();
        byte[] rgba = r.ReadBytes(w * h * 4);
        var tex = new Texture2D(w, h, TextureFormat.RGBA32, false)
        {
            name = "LP_" + name,
            wrapMode = TextureWrapMode.Clamp,
            filterMode = FilterMode.Bilinear,
            hideFlags = HideFlags.HideAndDontSave
        };
        tex.LoadRawTextureData((Il2CppStructArray<byte>)rgba);
        tex.Apply(false, false);
        return tex;
    }

    private static Vector3[] ReadVec3Array(BinaryReader r, int count)
    {
        var arr = new Vector3[count];
        for (int i = 0; i < count; i++)
            arr[i] = new Vector3(r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
        return arr;
    }

    private static Vector2[] ReadVec2Array(BinaryReader r, int count)
    {
        var arr = new Vector2[count];
        for (int i = 0; i < count; i++)
            arr[i] = new Vector2(r.ReadSingle(), r.ReadSingle());
        return arr;
    }

    private static int[] ReadIntArray(BinaryReader r, int count)
    {
        var arr = new int[count];
        for (int i = 0; i < count; i++) arr[i] = r.ReadInt32();
        return arr;
    }

    private static float[] ReadFloatArray(BinaryReader r, int count)
    {
        var arr = new float[count];
        for (int i = 0; i < count; i++) arr[i] = r.ReadSingle();
        return arr;
    }

    private static SkinnedMeshDef ReadSkinnedMeshDef(BinaryReader r)
    {
        var d = new SkinnedMeshDef { Name = CitlaliAnimExtras.ReadStr(r) };
        int vc = r.ReadInt32();
        d.Pos = ReadVec3Array(r, vc);
        d.Nor = ReadVec3Array(r, vc);
        d.Uv = ReadVec2Array(r, vc);
        int nb = r.ReadInt32();
        d.BoneNames = new string[nb];
        for (int i = 0; i < nb; i++) d.BoneNames[i] = CitlaliAnimExtras.ReadStr(r);
        d.BoneIdx = ReadIntArray(r, vc * 4);
        d.Weights = ReadFloatArray(r, vc * 4);
        int ti = r.ReadInt32();
        d.Tris = ReadIntArray(r, ti);
        return d;
    }

    private static Material CreateTransparentUnlitMaterial(Texture2D tex, string name)
    {
        var sh = Shader.Find("Sprites/Default") ?? Shader.Find("UI/Default") ?? Shader.Find("Unlit/Transparent");
        if (sh != null)
        {
            var m = new Material(sh) { name = "MiSide_LP_Alpha_" + name, hideFlags = HideFlags.HideAndDontSave };
            if (tex != null && m.HasProperty("_MainTex")) m.SetTexture("_MainTex", tex);
            if (m.HasProperty("_Color")) m.SetColor("_Color", Color.white);
            m.renderQueue = 3000;
            return m;
        }
        // Fallback: Standard configured for full alpha transparency + self-illumination
        var std = Shader.Find("Standard") ?? Shader.Find("Unlit/Texture");
        var fb = new Material(std) { name = "MiSide_LP_Alpha_" + name, hideFlags = HideFlags.HideAndDontSave };
        if (tex != null && fb.HasProperty("_MainTex")) fb.SetTexture("_MainTex", tex);
        if (fb.HasProperty("_Color")) fb.SetColor("_Color", Color.white);
        if (fb.HasProperty("_Mode")) fb.SetFloat("_Mode", 3f);
        if (fb.HasProperty("_SrcBlend")) fb.SetInt("_SrcBlend", (int)BlendMode.SrcAlpha);
        if (fb.HasProperty("_DstBlend")) fb.SetInt("_DstBlend", (int)BlendMode.OneMinusSrcAlpha);
        if (fb.HasProperty("_ZWrite")) fb.SetInt("_ZWrite", 0);
        fb.DisableKeyword("_ALPHATEST_ON");
        fb.EnableKeyword("_ALPHABLEND_ON");
        fb.DisableKeyword("_ALPHAPREMULTIPLY_ON");
        if (fb.HasProperty("_EmissionColor"))
        {
            fb.EnableKeyword("_EMISSION");
            fb.SetColor("_EmissionColor", Color.white);
            if (tex != null && fb.HasProperty("_EmissionMap")) fb.SetTexture("_EmissionMap", tex);
        }
        fb.renderQueue = 3000;
        return fb;
    }

    private static void EnsureExtrasLoaded()
    {
        if (extrasLoadAttempted) return;
        extrasLoadAttempted = true;
        string path = Path.Combine(Dir, "citlali_lapeace_extras.bin");
        if (!File.Exists(path) || CitlaliAnimExtras.MModelOpen == null)
        {
            CitlaliAnimExtras.Log?.Invoke("[LaPeace] citlali_lapeace_extras.bin not found.");
            return;
        }
        try
        {
            var a = new ExtrasAsset();
            using (var r = (BinaryReader)CitlaliAnimExtras.MModelOpen.Invoke(null, new object[] { path }))
            {
                string magic = System.Text.Encoding.ASCII.GetString(r.ReadBytes(8));
                if (magic != "CLPX0002")
                    throw new InvalidDataException("Bad CLPX magic (expected CLPX0002): " + magic);

                // Section 1: Face Neutral Basis + shape keys
                a.FaceVertCount = r.ReadInt32();
                int skCount = r.ReadInt32();
                a.FaceNeutralPos = ReadVec3Array(r, a.FaceVertCount);
                a.FaceNeutralNor = ReadVec3Array(r, a.FaceVertCount);
                a.ShapeKeys = new FaceShapeKey[skCount];
                var leftClose = new List<int>();
                var rightClose = new List<int>();
                for (int k = 0; k < skCount; k++)
                {
                    string nm = CitlaliAnimExtras.ReadStr(r);
                    int nz = r.ReadInt32();
                    var sk = new FaceShapeKey
                    {
                        Name = nm,
                        Indices = nz > 0 ? ReadIntArray(r, nz) : Array.Empty<int>(),
                        Deltas = nz > 0 ? ReadVec3Array(r, nz) : Array.Empty<Vector3>()
                    };
                    a.ShapeKeys[k] = sk;
                    if (nm == "Eye_Close")
                    {
                        a.EyeCloseIdx = k;
                        leftClose.Add(k);
                        rightClose.Add(k);
                    }
                    else if (nm == "Eye_WinkC_L") { a.EyeWinkCLIdx = k; leftClose.Add(k); }
                    else if (nm == "Eye_WinkC_R") { a.EyeWinkCRIdx = k; rightClose.Add(k); }
                    else if (nm == "Eye_WinkD") { a.EyeWinkDIdx = k; leftClose.Add(k); rightClose.Add(k); }
                    else if (nm == "Mouth_Pero01") a.MouthPero01Idx = k;
                    else if (nm == "Eye_WinkA_R") { a.EyeWinkARIdx = k; rightClose.Add(k); }
                    else if (nm == "Eye_WinkA_L") { a.EyeWinkALIdx = k; leftClose.Add(k); }
                    else if (nm == "Mouth_Smile01") a.MouthSmile01Idx = k;
                    else if (nm == "Mouth_Line02") a.MouthLine02Idx = k;
                    else if (nm.StartsWith("Eye_Wink", StringComparison.Ordinal))
                    {
                        if (nm.EndsWith("_L", StringComparison.Ordinal)) leftClose.Add(k);
                        else if (nm.EndsWith("_R", StringComparison.Ordinal)) rightClose.Add(k);
                    }
                }
                a.LeftEyeCloseIndices = leftClose.ToArray();
                a.RightEyeCloseIndices = rightClose.ToArray();

                a.Show01Frames = r.ReadInt32();
                a.Show01Fps = r.ReadSingle();
                a.Show01Weights = ReadFloatArray(r, a.Show01Frames * skCount);

                a.Show02Frames = r.ReadInt32();
                a.Show02Fps = r.ReadSingle();
                a.Show02Weights = ReadFloatArray(r, a.Show02Frames * skCount);

                // Section 2: Ghost01 pillow meshes
                a.Ghost01Tex = ReadTexture(r);
                int gCount = r.ReadInt32();
                a.Ghost01Meshes = new SkinnedMeshDef[gCount];
                for (int i = 0; i < gCount; i++) a.Ghost01Meshes[i] = ReadSkinnedMeshDef(r);

                // Section 3: Rigid props & VFX icons
                int rpCount = r.ReadInt32();
                a.RigidProps = new RigidPropDef[rpCount];
                for (int i = 0; i < rpCount; i++)
                {
                    var rp = new RigidPropDef
                    {
                        Name = CitlaliAnimExtras.ReadStr(r),
                        ShowId = r.ReadInt32(),
                        Emissive = r.ReadInt32() != 0,
                        Tex = ReadTexture(r)
                    };
                    int vc = r.ReadInt32();
                    rp.Pos = ReadVec3Array(r, vc);
                    rp.Nor = ReadVec3Array(r, vc);
                    rp.Uv = ReadVec2Array(r, vc);
                    int ti = r.ReadInt32();
                    rp.Tris = ReadIntArray(r, ti);
                    rp.Frames = r.ReadInt32();
                    rp.Fps = r.ReadSingle();
                    rp.Vis = r.ReadBytes(rp.Frames);
                    rp.FrameTrs = ReadFloatArray(r, rp.Frames * 10);
                    a.RigidProps[i] = rp;
                }

                // Section 4: Skinned props (ShowBook, Ghost02_Itzpapa)
                int spCount = r.ReadInt32();
                a.SkinnedProps = new SkinnedPropDef[spCount];
                for (int i = 0; i < spCount; i++)
                {
                    var sp = new SkinnedPropDef
                    {
                        Name = CitlaliAnimExtras.ReadStr(r),
                        ShowId = r.ReadInt32(),
                        Tex = ReadTexture(r)
                    };
                    int nb = r.ReadInt32();
                    sp.Bones = new SkinnedPropBoneDef[nb];
                    for (int b = 0; b < nb; b++)
                    {
                        sp.Bones[b] = new SkinnedPropBoneDef
                        {
                            Name = CitlaliAnimExtras.ReadStr(r),
                            ParentIdx = r.ReadInt32(),
                            RestPos = new Vector3(r.ReadSingle(), r.ReadSingle(), r.ReadSingle()),
                            RestRot = new Quaternion(r.ReadSingle(), r.ReadSingle(), r.ReadSingle(), r.ReadSingle()),
                            RestScale = new Vector3(r.ReadSingle(), r.ReadSingle(), r.ReadSingle())
                        };
                    }
                    int mc = r.ReadInt32();
                    sp.Meshes = new SkinnedMeshDef[mc];
                    for (int m = 0; m < mc; m++) sp.Meshes[m] = ReadSkinnedMeshDef(r);
                    sp.Frames = r.ReadInt32();
                    sp.Fps = r.ReadSingle();
                    sp.Vis = r.ReadBytes(sp.Frames);
                    sp.RootFrames = ReadFloatArray(r, sp.Frames * 10);
                    sp.BoneFrames = ReadFloatArray(r, sp.Frames * nb * 10);
                    a.SkinnedProps[i] = sp;
                }

                // Section 5: Sparkle star prototype mesh
                int svc = r.ReadInt32();
                var spos = ReadVec3Array(r, svc);
                var snor = ReadVec3Array(r, svc);
                int sti = r.ReadInt32();
                var stris = ReadIntArray(r, sti);
                var sm = new Mesh { name = "CitlaliLaPeaceSparkleStar", hideFlags = HideFlags.HideAndDontSave };
                sm.vertices = spos;
                sm.normals = snor;
                sm.triangles = stris;
                sm.RecalculateBounds();
                a.SparkleMesh = sm;

                // Section 6: Easy mode 'Eye emoji' mesh & transparent texture
                var eeTex = ReadTexture(r);
                int evc = r.ReadInt32();
                var epos = ReadVec3Array(r, evc);
                var enor = ReadVec3Array(r, evc);
                var euv = ReadVec2Array(r, evc);
                int eti = r.ReadInt32();
                var etris = ReadIntArray(r, eti);
                var em = new Mesh { name = "CitlaliEasyEyeEmoji", hideFlags = HideFlags.HideAndDontSave };
                em.vertices = epos;
                em.normals = enor;
                em.uv = euv;
                em.triangles = etris;
                em.RecalculateBounds();
                var eeMat = CreateTransparentUnlitMaterial(eeTex, "EyeEmoji");
                // Match Mila shaded face ambient so Eye emoji looks natural instead of blooming neon bright!
                if (eeMat != null && eeMat.HasProperty("_Color"))
                    eeMat.SetColor("_Color", new Color(0.62f, 0.56f, 0.70f, 1.0f));
                a.EyeEmoji = new EyeEmojiDef
                {
                    Tex = eeTex,
                    Mesh = em,
                    Mat = eeMat
                };
            }
            cachedExtras = a;
            CitlaliAnimExtras.Log?.Invoke("[LaPeace] Loaded CLPX0002 extras: sks=" + a.ShapeKeys.Length +
                ", ghost01=" + a.Ghost01Meshes.Length + ", rigid=" + a.RigidProps.Length +
                ", skinned=" + a.SkinnedProps.Length + ", eyeEmoji=" + (a.EyeEmoji != null));
        }
        catch (Exception ex)
        {
            CitlaliAnimExtras.Log?.Invoke("[LaPeace] Failed loading citlali_lapeace_extras.bin: " + ex);
        }
    }

    private static unsafe AudioClip CreateMonoAudioClip(string clipName, float[] pcm, int sampleRate)
    {
        var clip = AudioClip.Construct_Internal();
        if (clip == null) return null;
        clip.hideFlags = HideFlags.HideAndDontSave;
        fixed (char* nptr = clipName)
        {
            var nameSpan = new ManagedSpanWrapper(nptr, clipName.Length);
            AudioClip.CreateUserSound_Injected(clip.m_CachedPtr, ref nameSpan, pcm.Length, 1, sampleRate, false);
        }
        fixed (float* pptr = pcm)
        {
            var dataSpan = new ManagedSpanWrapper(pptr, pcm.Length);
            AudioClip.SetData_Injected(clip.m_CachedPtr, ref dataSpan, 0);
        }
        return clip;
    }

    private static void EnsureAudioLoaded()
    {
        if (audioLoadAttempted) return;
        audioLoadAttempted = true;
        string path = Path.Combine(Dir, "citlali_lapeace_audio.bin");
        if (!File.Exists(path) || CitlaliAnimExtras.MModelOpen == null)
        {
            CitlaliAnimExtras.Log?.Invoke("[LaPeace] citlali_lapeace_audio.bin not found.");
            return;
        }
        try
        {
            var list = new List<ShowAudioClipDef>();
            using (var r = (BinaryReader)CitlaliAnimExtras.MModelOpen.Invoke(null, new object[] { path }))
            {
                string magic = System.Text.Encoding.ASCII.GetString(r.ReadBytes(8));
                if (magic != "CLPA0001")
                    throw new InvalidDataException("Bad CLPA magic: " + magic);
                int count = r.ReadInt32();
                for (int i = 0; i < count; i++)
                {
                    string name = CitlaliAnimExtras.ReadStr(r);
                    int showId = r.ReadInt32();
                    bool isVoice = r.ReadInt32() != 0;
                    float startSec = r.ReadSingle();
                    float vol = r.ReadSingle();
                    int sr = r.ReadInt32();
                    int sampleCount = r.ReadInt32();
                    byte[] rawBytes = r.ReadBytes(sampleCount * 2);
                    var pcm = new float[sampleCount];
                    for (int s = 0; s < sampleCount; s++)
                    {
                        short v = (short)(rawBytes[s * 2] | (rawBytes[s * 2 + 1] << 8));
                        pcm[s] = v * (1f / 32768f);
                    }
                    var clip = CreateMonoAudioClip("LP_" + name, pcm, sr);
                    if (clip != null)
                    {
                        list.Add(new ShowAudioClipDef
                        {
                            Name = name,
                            ShowId = showId,
                            IsVoice = isVoice,
                            StartSec = startSec,
                            Volume = vol,
                            Clip = clip
                        });
                    }
                }
            }
            cachedAudioClips = list;
            CitlaliAnimExtras.Log?.Invoke("[LaPeace] Loaded CLPA0001 audio: " + list.Count + " clips");
        }
        catch (Exception ex)
        {
            CitlaliAnimExtras.Log?.Invoke("[LaPeace] Failed loading citlali_lapeace_audio.bin: " + ex);
        }
    }

    private static Material CreateLitPropMaterial(Texture2D tex, string name, out bool isFallback)
    {
        var realToon = MiSideVisuals.CloneCitlaliShadingMaterial("cloth", tex, "MiSide_Citlali_" + name, 0.5f);
        if (realToon != null)
        {
            isFallback = false;
            return realToon;
        }
        var dw = MiSideEnvironment.DrawWorldTemplate;
        if (dw != null)
        {
            var m = new Material(dw) { name = "MiSide_LP_" + name, hideFlags = HideFlags.HideAndDontSave };
            if (tex != null && m.HasProperty("_MainTex")) m.SetTexture("_MainTex", tex);
            if (m.HasProperty("_Color")) m.SetColor("_Color", Color.white);
            isFallback = true;
            return m;
        }
        var sh = Shader.Find("Unlit/Texture") ?? Shader.Find("Standard");
        var fb = new Material(sh) { name = "MiSide_LP_" + name, hideFlags = HideFlags.HideAndDontSave };
        if (tex != null && fb.HasProperty("_MainTex")) fb.SetTexture("_MainTex", tex);
        isFallback = true;
        return fb;
    }

    private static Material CreateSparkleMaterial(Color tint, string name)
    {
        var sh = Shader.Find("Sprites/Default") ?? Shader.Find("UI/Default") ?? Shader.Find("Unlit/Color") ?? Shader.Find("Standard");
        var m = new Material(sh) { name = "MiSide_LP_Sparkle_" + name, hideFlags = HideFlags.HideAndDontSave };
        if (m.HasProperty("_MainTex")) m.SetTexture("_MainTex", Texture2D.whiteTexture);
        if (m.HasProperty("_Color")) m.SetColor("_Color", tint);
        m.renderQueue = 3000;
        return m;
    }

    private static Transform FindBone(Transform[] bones, ModelData model, string name)
    {
        if (bones == null) return null;
        if (model != null && model.BoneIndex != null && model.BoneIndex.TryGetValue(name, out int idx) && idx >= 0 && idx < bones.Length)
            return bones[idx];
        for (int i = 0; i < bones.Length; i++)
            if (bones[i] != null && bones[i].name == name) return bones[i];
        return null;
    }

    private static Transform FindPlayerTransform()
    {
        if (cachedPlayerTf != null && cachedPlayerTf.gameObject != null && cachedPlayerTf.gameObject.activeInHierarchy)
            return cachedPlayerTf;
        var go = GameObject.Find("Player");
        if (go != null)
        {
            cachedPlayerTf = go.transform;
            cachedPlayerCc = go.GetComponent<CharacterController>();
            return cachedPlayerTf;
        }
        var cc = Fast.Find<CharacterController>();
        if (cc != null)
        {
            cachedPlayerTf = cc.transform;
            cachedPlayerCc = cc;
            return cachedPlayerTf;
        }
        return null;
    }

    private static void SetOrbitIgnorePlayerCollision(Rig rig, bool ignore)
    {
        if (rig == null || rig.BodyCollider == null) return;
        if (ignore)
        {
            if (cachedPlayerCc == null) FindPlayerTransform();
            if (cachedPlayerCc != null && rig.IgnoredOrbitPlayerCc != cachedPlayerCc)
            {
                Physics.IgnoreCollision(rig.BodyCollider, cachedPlayerCc, true);
                rig.IgnoredOrbitPlayerCc = cachedPlayerCc;
            }
        }
        else if (rig.IgnoredOrbitPlayerCc != null)
        {
            Physics.IgnoreCollision(rig.BodyCollider, rig.IgnoredOrbitPlayerCc, false);
            rig.IgnoredOrbitPlayerCc = null;
        }
    }

    private static Vector3 ChooseSpawnPosition()
    {
        Vector3 preferred = new Vector3(-4.0f, 20.12f, 4.5f);
        if (NavMesh.SamplePosition(preferred, out NavMeshHit hit, 6.0f, NavMesh.AllAreas))
            return hit.position;
        var gsp = GameObject.Find("GrannyStartPos");
        if (gsp != null && NavMesh.SamplePosition(gsp.transform.position, out NavMeshHit hit2, 6.0f, NavMesh.AllAreas))
            return hit2.position;
        var player = FindPlayerTransform();
        if (player != null && NavMesh.SamplePosition(player.position + Vector3.forward * 4f, out NavMeshHit hit3, 8.0f, NavMesh.AllAreas))
            return hit3.position;
        return preferred;
    }

    private static void BuildGhost01(Rig rig, ModelData model)
    {
        if (cachedExtras == null || cachedExtras.Ghost01Meshes == null || cachedExtras.Ghost01Meshes.Length == 0) return;
        if (CitlaliAnimExtras.MBuildMesh == null) return;

        rig.Ghost01Mat = CreateLitPropMaterial(cachedExtras.Ghost01Tex, "Ghost01", out rig.Ghost01UsesFallbackMat);
        rig.OwnedMaterials.Add(rig.Ghost01Mat);

        var boneArr = new Il2CppReferenceArray<Transform>(rig.Bones);
        foreach (var def in cachedExtras.Ghost01Meshes)
        {
            var md = new MeshData
            {
                Name = def.Name,
                Pos = def.Pos,
                Nor = def.Nor,
                Uv = def.Uv,
                BoneIdx = new int[def.BoneIdx.Length],
                Weights = def.Weights,
                Subs = new List<SubMeshData> { new SubMeshData { Mat = 0, Indices = def.Tris } }
            };
            var map = new int[def.BoneNames.Length];
            for (int i = 0; i < def.BoneNames.Length; i++)
                if (!model.BoneIndex.TryGetValue(def.BoneNames[i], out map[i])) map[i] = 0;
            for (int i = 0; i < def.BoneIdx.Length; i++)
                md.BoneIdx[i] = map[def.BoneIdx[i]];

            CitlaliAnimExtras.MBuildMesh.Invoke(rig.Instance, new object[] { md, rig.CitlaliRoot.transform, boneArr, new Material[] { rig.Ghost01Mat } });
            var child = rig.CitlaliRoot.transform.Find(def.Name);
            if (child != null)
            {
                var smr = child.GetComponent<SkinnedMeshRenderer>();
                if (smr != null) { smr.quality = SkinQuality.Bone4; smr.updateWhenOffscreen = true; }
                child.gameObject.SetActive(false);
                rig.Ghost01Objects.Add(child.gameObject);
            }
        }
    }

    private static void BuildRigidProps(Rig rig)
    {
        if (cachedExtras == null || cachedExtras.RigidProps == null) return;
        foreach (var def in cachedExtras.RigidProps)
        {
            var go = new GameObject("LP_" + def.Name);
            go.transform.SetParent(rig.CitlaliRoot.transform, false);
            var mesh = new Mesh { name = "Mesh_" + def.Name, hideFlags = HideFlags.HideAndDontSave };
            mesh.vertices = def.Pos;
            mesh.normals = def.Nor;
            mesh.uv = def.Uv;
            mesh.triangles = def.Tris;
            mesh.RecalculateBounds();
            rig.OwnedMeshes.Add(mesh);

            go.AddComponent<MeshFilter>().sharedMesh = mesh;
            var mr = go.AddComponent<MeshRenderer>();
            bool fb = false;
            Material mat = def.Emissive
                ? CreateTransparentUnlitMaterial(def.Tex, def.Name)
                : CreateLitPropMaterial(def.Tex, def.Name, out fb);
            rig.OwnedMaterials.Add(mat);
            mr.sharedMaterial = mat;
            mr.shadowCastingMode = def.Emissive ? ShadowCastingMode.Off : ShadowCastingMode.On;
            mr.receiveShadows = !def.Emissive;
            go.SetActive(false);

            rig.RigidProps.Add(new RigidPropRuntime
            {
                Def = def,
                Go = go,
                Renderer = mr,
                Mat = mat,
                UsesFallbackMat = fb
            });
        }
    }

    private static unsafe void BuildSkinnedProps(Rig rig)
    {
        if (cachedExtras == null || cachedExtras.SkinnedProps == null) return;
        foreach (var def in cachedExtras.SkinnedProps)
        {
            var rootGo = new GameObject("LP_" + def.Name);
            rootGo.transform.SetParent(rig.CitlaliRoot.transform, false);
            rootGo.transform.localPosition = Vector3.zero;
            rootGo.transform.localRotation = Quaternion.identity;
            rootGo.transform.localScale = Vector3.one;

            int nb = def.Bones.Length;
            var bones = new Transform[nb];
            var bindposes = new Matrix4x4[nb];
            Matrix4x4 rootL2W = rootGo.transform.localToWorldMatrix;
            for (int b = 0; b < nb; b++)
            {
                var bd = def.Bones[b];
                var bgo = new GameObject(bd.Name);
                bgo.transform.SetParent(bd.ParentIdx < 0 ? rootGo.transform : bones[bd.ParentIdx], false);
                bgo.transform.localPosition = bd.RestPos;
                bgo.transform.localRotation = bd.RestRot;
                bgo.transform.localScale = bd.RestScale;
                bones[b] = bgo.transform;
                bindposes[b] = bgo.transform.worldToLocalMatrix * rootL2W;
            }

            var mat = CreateLitPropMaterial(def.Tex, def.Name, out bool fb);
            rig.OwnedMaterials.Add(mat);

            var boneArr = new Il2CppReferenceArray<Transform>(bones);
            var smrs = new List<SkinnedMeshRenderer>();
            foreach (var mdef in def.Meshes)
            {
                int vc = mdef.Pos.Length;
                var bonesPerVert = new byte[vc];
                var weightList = new List<RawBoneWeight1>(vc * 2);
                for (int v = 0; v < vc; v++)
                {
                    int o = v * 4;
                    byte cnt = 0;
                    for (int k = 0; k < 4; k++)
                    {
                        float w = mdef.Weights[o + k];
                        if (w > 1e-5f)
                        {
                            weightList.Add(new RawBoneWeight1 { weight = w, boneIndex = mdef.BoneIdx[o + k] });
                            cnt++;
                        }
                    }
                    if (cnt == 0)
                    {
                        weightList.Add(new RawBoneWeight1 { weight = 1f, boneIndex = 0 });
                        cnt = 1;
                    }
                    bonesPerVert[v] = cnt;
                }
                var weights = weightList.ToArray();

                var mesh = new Mesh { name = "Mesh_" + mdef.Name, hideFlags = HideFlags.HideAndDontSave };
                mesh.vertices = mdef.Pos;
                mesh.normals = mdef.Nor;
                mesh.uv = mdef.Uv;
                mesh.triangles = mdef.Tris;
                fixed (byte* pBpv = bonesPerVert)
                fixed (RawBoneWeight1* pBw = weights)
                {
                    mesh.InternalSetBoneWeights((IntPtr)pBpv, vc, (IntPtr)pBw, weights.Length);
                }
                fixed (Matrix4x4* pBp = bindposes)
                {
                    mesh.SetBindposesFromScript_NativeArray((IntPtr)pBp, nb);
                }
                mesh.RecalculateBounds();
                rig.OwnedMeshes.Add(mesh);

                var mgo = new GameObject(mdef.Name);
                mgo.transform.SetParent(rootGo.transform, false);
                var smr = mgo.AddComponent<SkinnedMeshRenderer>();
                smr.sharedMesh = mesh;
                smr.bones = boneArr;
                smr.rootBone = bones[0];
                smr.sharedMaterials = new Material[] { mat };
                smr.quality = SkinQuality.Bone4;
                smr.updateWhenOffscreen = true;
                smrs.Add(smr);
            }

            rootGo.SetActive(false);
            rig.SkinnedProps.Add(new SkinnedPropRuntime
            {
                Def = def,
                RootGo = rootGo,
                Bones = bones,
                Renderers = smrs.ToArray(),
                Mat = mat,
                UsesFallbackMat = fb
            });
        }
    }

    private static void BuildSparklePool(Rig rig)
    {
        if (cachedExtras == null || cachedExtras.SparkleMesh == null) return;
        rig.SparkleRoot = new GameObject("LP_SparkleVFX");
        rig.SparkleRoot.transform.SetParent(rig.CitlaliRoot.transform, false);
        rig.SparkleRoot.transform.localPosition = Vector3.zero;
        rig.SparkleRoot.transform.localRotation = Quaternion.identity;
        rig.SparkleRoot.transform.localScale = Vector3.one;

        Color[] palette = {
            new Color(1.00f, 0.36f, 0.78f, 1.0f),
            new Color(0.24f, 0.92f, 1.00f, 1.0f),
            new Color(0.64f, 0.38f, 1.00f, 1.0f)
        };
        const int count = 18;
        for (int i = 0; i < count; i++)
        {
            var go = new GameObject("Star_" + i);
            go.transform.SetParent(rig.SparkleRoot.transform, false);
            go.AddComponent<MeshFilter>().sharedMesh = cachedExtras.SparkleMesh;
            var mr = go.AddComponent<MeshRenderer>();
            Color baseCol = palette[i % palette.Length];
            var pMat = CreateSparkleMaterial(baseCol, "P" + i);
            rig.OwnedMaterials.Add(pMat);
            mr.sharedMaterial = pMat;
            mr.shadowCastingMode = ShadowCastingMode.Off;
            mr.receiveShadows = false;

            float frac = (float)i / count;
            rig.Sparkles.Add(new SparkleParticle
            {
                Tf = go.transform,
                Renderer = mr,
                Mat = pMat,
                BaseColor = baseCol,
                PhaseOffset = frac * 2.7f + (i % 5) * 0.19f,
                Speed = 0.55f + (i % 4) * 0.14f,
                Radius = 0.34f + (i % 6) * 0.085f,
                HeightBase = 0.80f + (i % 5) * 0.16f,
                HeightRise = 0.32f + (i % 3) * 0.12f,
                BaseScale = 0.65f + (i % 4) * 0.22f,
                SpinSpeed = ((i % 2 == 0) ? 1f : -1f) * (110f + (i % 5) * 32f),
                OrbitSpeed = ((i % 3 == 0) ? -1f : 1f) * (0.45f + (i % 4) * 0.18f)
            });
        }
        rig.SparkleRoot.SetActive(false);
    }

    private static void TryUpgradeFallbackMaterials(Rig rig)
    {
        if (!MiSideVisuals.HasCitlaliShadingTemplates || cachedExtras == null) return;
        if (rig.Ghost01UsesFallbackMat && cachedExtras.Ghost01Tex != null)
        {
            var upgraded = MiSideVisuals.CloneCitlaliShadingMaterial("cloth", cachedExtras.Ghost01Tex, "MiSide_Citlali_Ghost01", 0.5f);
            if (upgraded != null)
            {
                rig.Ghost01Mat = upgraded;
                rig.Ghost01UsesFallbackMat = false;
                rig.OwnedMaterials.Add(upgraded);
                foreach (var go in rig.Ghost01Objects)
                {
                    var smr = go == null ? null : go.GetComponent<SkinnedMeshRenderer>();
                    if (smr != null) smr.sharedMaterial = upgraded;
                }
            }
        }
        foreach (var rp in rig.RigidProps)
        {
            if (rp.UsesFallbackMat && !rp.Def.Emissive && rp.Renderer != null)
            {
                var upgraded = MiSideVisuals.CloneCitlaliShadingMaterial("cloth", rp.Def.Tex, "MiSide_Citlali_" + rp.Def.Name, 0.5f);
                if (upgraded != null)
                {
                    rp.Mat = upgraded;
                    rp.UsesFallbackMat = false;
                    rig.OwnedMaterials.Add(upgraded);
                    rp.Renderer.sharedMaterial = upgraded;
                }
            }
        }
        foreach (var sp in rig.SkinnedProps)
        {
            if (sp.UsesFallbackMat)
            {
                var upgraded = MiSideVisuals.CloneCitlaliShadingMaterial("cloth", sp.Def.Tex, "MiSide_Citlali_" + sp.Def.Name, 0.5f);
                if (upgraded != null)
                {
                    sp.Mat = upgraded;
                    sp.UsesFallbackMat = false;
                    rig.OwnedMaterials.Add(upgraded);
                    foreach (var smr in sp.Renderers)
                        if (smr != null) smr.sharedMaterial = upgraded;
                }
            }
        }
    }

    private static AudioSource CreateShowAudioSource(GameObject parent, string name)
    {
        var go = new GameObject(name);
        go.transform.SetParent(parent.transform, false);
        go.transform.localPosition = new Vector3(0f, 3.2f, 0f);
        var src = go.AddComponent<AudioSource>();
        src.playOnAwake = false;
        src.loop = false;
        src.spatialBlend = 1.0f;
        src.rolloffMode = AudioRolloffMode.Linear;
        src.minDistance = 4.0f;
        src.maxDistance = 32.0f;
        src.volume = 0.92f;
        return src;
    }

    private static Rig BuildRig(float ws)
    {
        EnsureExtrasLoaded();
        EnsureAudioLoaded();
        var model = CitlaliAnimExtras.FModel.GetValue(null) as ModelData;
        var textures = CitlaliAnimExtras.FTextures.GetValue(null) as Texture2D[];
        if (model == null || textures == null) return null;

        Vector3 spawnPos = ChooseSpawnPosition();
        var anchor = new GameObject("CitlaliLaPeaceAnchor");
        anchor.transform.position = spawnPos;
        anchor.transform.rotation = Quaternion.Euler(0f, 90f, 0f);

        var rb = anchor.AddComponent<Rigidbody>();
        rb.isKinematic = true;
        rb.useGravity = false;

        var agent = anchor.AddComponent<NavMeshAgent>();
        agent.speed = NormalWalkSpeed;
        agent.angularSpeed = 360f;
        agent.acceleration = 22f;
        agent.radius = 0.42f;
        agent.height = 4.6f;
        agent.stoppingDistance = 0.2f;
        agent.autoBraking = false;
        agent.updateRotation = false;
        agent.obstacleAvoidanceType = ObstacleAvoidanceType.LowQualityObstacleAvoidance;
        if (NavMesh.SamplePosition(spawnPos, out NavMeshHit hit, 5f, NavMesh.AllAreas))
            agent.Warp(hit.position);

        // Solid body hitbox on Layer 8 (Player): collides with Player & knocks over floor lamps, IGNORED by PickUp raycast.
        var bodyColGo = new GameObject("LaPeaceBodyHitbox") { layer = 8 };
        bodyColGo.transform.SetParent(anchor.transform, false);
        var cc = bodyColGo.AddComponent<CapsuleCollider>();
        cc.direction = 1;
        cc.radius = 0.50f;
        cc.height = 4.55f;
        cc.center = new Vector3(0f, 2.28f, 0f);
        cc.isTrigger = false;

        var doorOpenerGo = new GameObject("LaPeaceDoorOpener") { layer = 2 };
        try { doorOpenerGo.tag = "granny"; } catch { }
        doorOpenerGo.transform.SetParent(anchor.transform, false);
        var sc = doorOpenerGo.AddComponent<SphereCollider>();
        sc.radius = 2.6f;
        sc.center = new Vector3(0f, 2.2f, 0.9f);
        sc.isTrigger = true;

        var inst = new CitlaliInstance(anchor.transform, model, textures);
        CitlaliAnimExtras.FWorldScale.SetValue(inst, ws);
        var root = (GameObject)CitlaliAnimExtras.FRoot.GetValue(inst);
        var bones = (Transform[])CitlaliAnimExtras.FBones.GetValue(inst);
        if (root == null || bones == null)
        {
            UnityEngine.Object.Destroy(anchor);
            return null;
        }

        root.transform.SetParent(anchor.transform, false);
        root.transform.localPosition = Vector3.zero;
        root.transform.localRotation = Quaternion.identity;
        root.transform.localScale = Vector3.one;

        var weapon = root.transform.Find("Weapon");
        if (weapon != null) weapon.gameObject.SetActive(false);

        if (QualitySettings.skinWeights != SkinWeights.FourBones)
            QualitySettings.skinWeights = SkinWeights.FourBones;

        int n = bones.Length;
        var rig = new Rig
        {
            Instance = inst,
            Anchor = anchor,
            CitlaliRoot = root,
            Agent = agent,
            BodyCollider = cc,
            PocketBone = CitlaliAnimExtras.FindPocketBone(bones, model),
            Bones = bones,
            Scale = ws,
            ShowSfxSource = CreateShowAudioSource(anchor, "CitlaliLaPeaceShowSFX"),
            ShowVoiceSource = CreateShowAudioSource(anchor, "CitlaliLaPeaceShowVoice"),
            DefHeadBone = FindBone(bones, model, "DEF-spine.006"),
            OrgHeadBone = FindBone(bones, model, "ORG-spine.006"),
            EyeLBone = FindBone(bones, model, "+EyeBone L A01"),
            EyeRBone = FindBone(bones, model, "+EyeBone R A01"),
            PupilLBone = FindBone(bones, model, "+EyeBoneA02.L"),
            PupilRBone = FindBone(bones, model, "+EyeBoneA02.R"),
            CurP = new Vector3[n], TgtP = new Vector3[n], FromP = new Vector3[n],
            CurR = new Quaternion[n], TgtR = new Quaternion[n], FromR = new Quaternion[n],
            CurS = new Vector3[n], TgtS = new Vector3[n], FromS = new Vector3[n],
            State = AnimState.Standby,
            StateTime = 0f,
            StandbyMinUntil = Time.time + 1.5f,
            NextShowRollAt = Time.time + UnityEngine.Random.Range(4.0f, 8.0f),
            NextWalkPauseRollAt = Time.time + UnityEngine.Random.Range(8.0f, 15.0f),
            LookTimer = UnityEngine.Random.Range(2.5f, 5.0f),
            BlinkCooldown = UnityEngine.Random.Range(2.2f, 5.0f),
            BlinkPhase = -1f,
            OrbitDir = 1f,
            OrbitRadius = CloseOrbitRadius
        };
        for (int i = 0; i < n; i++)
        {
            rig.CurS[i] = rig.TgtS[i] = rig.FromS[i] = Vector3.one;
            rig.CurR[i] = rig.TgtR[i] = rig.FromR[i] = Quaternion.identity;
        }

        // Apply Neutral Basis Face (Eye_Pouting = 0, Mouth_Pouting = 0, Mouth_Pout = 0!) immediately in La Peace mode!
        var faceT = root.transform.Find("Face");
        var faceSmr = faceT == null ? null : faceT.GetComponent<SkinnedMeshRenderer>();
        if (faceSmr != null && faceSmr.sharedMesh != null)
        {
            rig.FaceSmr = faceSmr;
            if (cachedExtras != null && cachedExtras.FaceNeutralPos != null &&
                cachedExtras.FaceNeutralPos.Length == faceSmr.sharedMesh.vertexCount)
            {
                int vc = cachedExtras.FaceNeutralPos.Length;
                rig.FaceBaseVerts = new Vector3[vc];
                rig.FaceWorkVerts = new Vector3[vc];
                Array.Copy(cachedExtras.FaceNeutralPos, rig.FaceBaseVerts, vc);
                Array.Copy(cachedExtras.FaceNeutralPos, rig.FaceWorkVerts, vc);
                faceSmr.sharedMesh.vertices = rig.FaceBaseVerts;
                if (cachedExtras.FaceNeutralNor != null && cachedExtras.FaceNeutralNor.Length == vc)
                    faceSmr.sharedMesh.normals = cachedExtras.FaceNeutralNor;
                faceSmr.sharedMesh.RecalculateBounds();
            }
            else
            {
                var srcVerts = faceSmr.sharedMesh.vertices;
                rig.FaceBaseVerts = new Vector3[srcVerts.Length];
                rig.FaceWorkVerts = new Vector3[srcVerts.Length];
                for (int i = 0; i < srcVerts.Length; i++)
                    rig.FaceBaseVerts[i] = rig.FaceWorkVerts[i] = srcVerts[i];
            }
        }

        BuildGhost01(rig, model);
        BuildRigidProps(rig);
        BuildSkinnedProps(rig);
        BuildSparklePool(rig);

        root.transform.localScale = Vector3.one * ws;
        foreach (var smr in root.GetComponentsInChildren<SkinnedMeshRenderer>(true))
            if (smr != null) { smr.quality = SkinQuality.Bone4; smr.updateWhenOffscreen = true; }

        var standby = CitlaliManager.Clip("Citlali_Standby");
        if (standby != null)
        {
            standby.Sample(0f, true, rig.TgtP, rig.TgtR, rig.TgtS);
            Array.Copy(rig.TgtP, rig.CurP, n);
            Array.Copy(rig.TgtR, rig.CurR, n);
            Array.Copy(rig.TgtS, rig.CurS, n);
            for (int i = 0; i < n; i++)
            {
                if (bones[i] == null) continue;
                bones[i].localPosition = rig.CurP[i];
                bones[i].localRotation = rig.CurR[i];
                bones[i].localScale = rig.CurS[i];
            }
        }

        CitlaliAnimExtras.Log?.Invoke("[LaPeace] Spawned walking Citlali at " + spawnPos +
            " (scale=" + ws.ToString("F3") + ", neutralFace=" + (cachedExtras != null && cachedExtras.FaceNeutralPos != null) +
            ", audioClips=" + (cachedAudioClips == null ? 0 : cachedAudioClips.Count) + ")");
        MiSideVisuals.Instance?.ApplyMaterials();
        return rig;
    }

    private static ClipData ClipForState(AnimState st)
    {
        switch (st)
        {
            case AnimState.IdleShow01: return CitlaliManager.Clip("Citlali_Idle_Show_01") ?? CitlaliManager.Clip("Citlali_Standby");
            case AnimState.IdleShow02: return CitlaliManager.Clip("Citlali_Idle_Show_02") ?? CitlaliManager.Clip("Citlali_Standby");
            case AnimState.AkimboStart: return CitlaliManager.Clip("Citlali_Akimbo_start") ?? CitlaliManager.Clip("Citlali_Standby");
            case AnimState.AkimboLoop: return CitlaliManager.Clip("Citlali_Akimbo_Loop") ?? CitlaliManager.Clip("Citlali_Standby");
            case AnimState.AkimboEnd: return CitlaliManager.Clip("Citlali_Akimbo_end") ?? CitlaliManager.Clip("Citlali_Standby");
            case AnimState.ThinkStart: return CitlaliManager.Clip("Citlali_Think_start") ?? CitlaliManager.Clip("Citlali_Standby");
            case AnimState.ThinkLoop: return CitlaliManager.Clip("Citlali_Think_Loop") ?? CitlaliManager.Clip("Citlali_Standby");
            case AnimState.ThinkEnd: return CitlaliManager.Clip("Citlali_Think_end") ?? CitlaliManager.Clip("Citlali_Standby");
            case AnimState.IdleToWalk: return CitlaliManager.Clip("Citlali_Idle_To_Walk") ?? CitlaliManager.Clip("Citlali_Walk");
            case AnimState.Walk: return CitlaliManager.Clip("Citlali_Walk");
            case AnimState.WalkToIdle: return CitlaliManager.Clip("Citlali_Walk_To_Idle") ?? CitlaliManager.Clip("Citlali_Standby");
            default: return CitlaliManager.Clip("Citlali_Standby") ?? CitlaliManager.Clip("Granny_idle");
        }
    }

    private static bool IsLoopState(AnimState st)
    {
        return st == AnimState.Standby || st == AnimState.Walk ||
               st == AnimState.AkimboLoop || st == AnimState.ThinkLoop;
    }

    private static void StopShowAudio(Rig rig)
    {
        if (rig.ShowSfxSource != null && rig.ShowSfxSource.isPlaying) rig.ShowSfxSource.Stop();
        if (rig.ShowVoiceSource != null && rig.ShowVoiceSource.isPlaying) rig.ShowVoiceSource.Stop();
        rig.ShowSfxPlayed = false;
        rig.ShowVoicePlayed = false;
        rig.ShowAudioPausedByMenu = false;
    }

    private static void UpdateShowAudio(Rig rig)
    {
        if (cachedAudioClips == null || cachedAudioClips.Count == 0) return;
        int showId = rig.State == AnimState.IdleShow01 ? 1 : (rig.State == AnimState.IdleShow02 ? 2 : 0);
        if (showId == 0)
        {
            StopShowAudio(rig);
            return;
        }

        if (rig.ShowAudioPausedByMenu)
        {
            if (rig.ShowSfxSource != null) rig.ShowSfxSource.UnPause();
            if (rig.ShowVoiceSource != null) rig.ShowVoiceSource.UnPause();
            rig.ShowAudioPausedByMenu = false;
        }

        for (int i = 0; i < cachedAudioClips.Count; i++)
        {
            var ac = cachedAudioClips[i];
            if (ac.ShowId != showId || ac.Clip == null) continue;
            if (rig.StateTime < ac.StartSec) continue;

            if (ac.IsVoice)
            {
                if (!rig.ShowVoicePlayed && rig.ShowVoiceSource != null)
                {
                    rig.ShowVoicePlayed = true;
                    rig.ShowVoiceSource.clip = ac.Clip;
                    rig.ShowVoiceSource.volume = Mathf.Clamp01(ac.Volume * 0.95f);
                    rig.ShowVoiceSource.Play();
                }
            }
            else
            {
                if (!rig.ShowSfxPlayed && rig.ShowSfxSource != null)
                {
                    rig.ShowSfxPlayed = true;
                    rig.ShowSfxSource.clip = ac.Clip;
                    rig.ShowSfxSource.volume = Mathf.Clamp01(ac.Volume * 0.90f);
                    rig.ShowSfxSource.Play();
                }
            }
        }
    }

    private static void TransitionTo(Rig rig, AnimState next, float fadeDur = 0.18f)
    {
        if (rig.State == next) return;
        Array.Copy(rig.CurP, rig.FromP, rig.CurP.Length);
        Array.Copy(rig.CurR, rig.FromR, rig.CurR.Length);
        Array.Copy(rig.CurS, rig.FromS, rig.CurS.Length);
        rig.FadeTime = 0f;
        rig.FadeDur = fadeDur;
        rig.State = next;
        rig.StateTime = 0f;
        rig.PendingStopAfterWalkCycle = false;

        if (next != AnimState.IdleShow01 && next != AnimState.IdleShow02)
            StopShowAudio(rig);
        else
        {
            rig.ShowSfxPlayed = false;
            rig.ShowVoicePlayed = false;
            rig.ShowAudioPausedByMenu = false;
        }

        if (next == AnimState.Standby)
        {
            rig.StandbyMinUntil = Mathf.Max(rig.StandbyMinUntil, Time.time + 0.35f);
            rig.NextShowRollAt = Time.time + UnityEngine.Random.Range(3.5f, 7.5f);
            if (rig.Agent != null && rig.Agent.isOnNavMesh)
            {
                rig.Agent.isStopped = true;
                rig.Agent.ResetPath();
                rig.Agent.velocity = Vector3.zero;
            }
        }
        else if (next == AnimState.IdleShow01 || next == AnimState.IdleShow02)
        {
            if (rig.Agent != null && rig.Agent.isOnNavMesh)
            {
                rig.Agent.isStopped = true;
                rig.Agent.ResetPath();
                rig.Agent.velocity = Vector3.zero;
            }
        }
        else if (next == AnimState.Walk)
        {
            rig.NextWalkPauseRollAt = Time.time + UnityEngine.Random.Range(8.0f, 16.0f);
            rig.StuckTimer = 0f;
        }
    }

    private static void UpdatePlayerStillnessAndOrbit(Rig rig, Vector3 playerPos, float dt)
    {
        if (!rig.HasLastPlayerPos)
        {
            rig.LastPlayerStillPos = playerPos;
            rig.HasLastPlayerPos = true;
            rig.PlayerStillTimer = 0f;
            return;
        }

        float moved = Vector3.Distance(playerPos, rig.LastPlayerStillPos);
        if (moved > PlayerMoveResetDist)
        {
            rig.LastPlayerStillPos = playerPos;
            rig.PlayerStillTimer = 0f;
            if (rig.IsCircling)
            {
                rig.IsCircling = false;
                rig.HasOrbitGoal = false;
                rig.HasOrbitTrackAngle = false;
                rig.OrbitAccumulatedDeg = 0f;
                SetOrbitIgnorePlayerCollision(rig, false);
            }
        }
        else
        {
            rig.PlayerStillTimer += dt;
            if (!rig.IsCircling && rig.PlayerStillTimer >= PlayerStillTriggerSec)
            {
                rig.IsCircling = true;
                rig.HasOrbitGoal = false;
                rig.HasOrbitTrackAngle = false;
                rig.OrbitAccumulatedDeg = 0f;
                rig.OrbitDir = UnityEngine.Random.Range(0, 2) == 0 ? 1f : -1f;
                rig.OrbitRadius = CloseOrbitRadius;
                Vector3 fromP = rig.Anchor.transform.position - playerPos;
                rig.OrbitAngle = Mathf.Atan2(fromP.z, fromP.x);
                SetOrbitIgnorePlayerCollision(rig, true);
                CitlaliAnimExtras.Log?.Invoke("[LaPeace] Player idle 60s -> Citlali circling around player (tracking 3 laps for 'are you here?').");
            }

            if (rig.IsCircling && !rig.AreYouHereUnlockedThisRun && rig.Anchor != null)
            {
                Vector3 gPos = rig.Anchor.transform.position;
                Vector2 deltaXZ = new Vector2(gPos.x - playerPos.x, gPos.z - playerPos.z);
                float hDist = deltaXZ.magnitude;
                if (hDist >= 0.75f && hDist <= 7.5f && Mathf.Abs(gPos.y - playerPos.y) < 3.5f)
                {
                    float curDeg = Mathf.Atan2(deltaXZ.y, deltaXZ.x) * Mathf.Rad2Deg;
                    if (!rig.HasOrbitTrackAngle)
                    {
                        rig.OrbitPrevTrackDeg = curDeg;
                        rig.HasOrbitTrackAngle = true;
                    }
                    else
                    {
                        float dAng = Mathf.DeltaAngle(rig.OrbitPrevTrackDeg, curDeg);
                        if (Mathf.Abs(dAng) < 65f && rig.State == AnimState.Walk)
                            rig.OrbitAccumulatedDeg += Mathf.Abs(dAng);
                        rig.OrbitPrevTrackDeg = curDeg;

                        if (rig.OrbitAccumulatedDeg >= 1080.0f)
                        {
                            rig.AreYouHereUnlockedThisRun = true;
                            CitlaliAnimExtras.Log?.Invoke("[LaPeace] Citlali completed 3 full laps (" + rig.OrbitAccumulatedDeg.ToString("F0") + " deg) -> unlocking 'are you here?'!");
                            MiSideAchievements.UnlockAreYouHere();
                        }
                    }
                }
            }
        }
    }

    private static bool TryComputeOrbitDestination(Rig rig, Vector3 playerPos, out Vector3 dest)
    {
        // Orbit around player at 2.30u (2x previous 1.15u), adjusting smoothly around nearby walls!
        float[] radii = { CloseOrbitRadius, 2.75f, 1.75f };
        for (int attempt = 0; attempt < 4; attempt++)
        {
            float stepAng = rig.OrbitAngle + rig.OrbitDir * (0.65f + attempt * 0.40f);
            for (int ri = 0; ri < radii.Length; ri++)
            {
                Vector3 candidate = playerPos + new Vector3(Mathf.Cos(stepAng) * radii[ri], 0f, Mathf.Sin(stepAng) * radii[ri]);
                if (NavMesh.SamplePosition(candidate, out NavMeshHit hit, 1.4f, NavMesh.AllAreas) &&
                    Mathf.Abs(hit.position.y - playerPos.y) < 3.0f &&
                    Vector3.Distance(hit.position, rig.Anchor.transform.position) > 0.85f)
                {
                    rig.OrbitAngle = Mathf.Atan2(hit.position.z - playerPos.z, hit.position.x - playerPos.x);
                    dest = hit.position;
                    return true;
                }
            }
            if (attempt == 1) rig.OrbitDir = -rig.OrbitDir;
        }
        dest = playerPos;
        return false;
    }

    private static bool IsUnderAncestor(Transform tf, string ancestorName)
    {
        for (Transform cur = tf; cur != null; cur = cur.parent)
            if (string.Equals(cur.name, ancestorName, StringComparison.Ordinal))
                return true;
        return false;
    }

    private static bool IsExcludedTidyName(string nm)
    {
        if (string.IsNullOrEmpty(nm)) return true;
        return nm.IndexOf("Planka", StringComparison.OrdinalIgnoreCase) >= 0 ||
               nm.IndexOf("GallerDoor", StringComparison.OrdinalIgnoreCase) >= 0 ||
               nm.IndexOf("PSdoor", StringComparison.OrdinalIgnoreCase) >= 0 ||
               nm.IndexOf("TunnelLock", StringComparison.OrdinalIgnoreCase) >= 0 ||
               nm.IndexOf("Galge", StringComparison.OrdinalIgnoreCase) >= 0 ||
               nm.IndexOf("StairCollider", StringComparison.OrdinalIgnoreCase) >= 0 ||
               nm.IndexOf("prisonDoor", StringComparison.OrdinalIgnoreCase) >= 0 ||
               nm.IndexOf("ShootButton", StringComparison.OrdinalIgnoreCase) >= 0 ||
               nm.IndexOf("SpiderLucka", StringComparison.OrdinalIgnoreCase) >= 0 ||
               nm.IndexOf("Innerdoor", StringComparison.OrdinalIgnoreCase) >= 0 ||
               nm.IndexOf("Vind2Door", StringComparison.OrdinalIgnoreCase) >= 0 ||
               nm.IndexOf("SpakBox", StringComparison.OrdinalIgnoreCase) >= 0 ||
               nm.IndexOf("Fusebox", StringComparison.OrdinalIgnoreCase) >= 0 ||
               nm.IndexOf("BirdSeed", StringComparison.OrdinalIgnoreCase) >= 0 ||
               nm.IndexOf("MailBox", StringComparison.OrdinalIgnoreCase) >= 0 ||
               nm.IndexOf("LetterBox", StringComparison.OrdinalIgnoreCase) >= 0;
    }

    private static bool IsTidyCandidateName(string nm)
    {
        if (IsExcludedTidyName(nm)) return false;
        return nm.IndexOf("Lampa", StringComparison.OrdinalIgnoreCase) >= 0 ||
               nm.IndexOf("Ljusstake", StringComparison.OrdinalIgnoreCase) >= 0 ||
               nm.IndexOf("Tavla", StringComparison.OrdinalIgnoreCase) >= 0 ||
               nm.IndexOf("WoodenBox", StringComparison.OrdinalIgnoreCase) >= 0 ||
               nm.IndexOf("VentilLucka", StringComparison.OrdinalIgnoreCase) >= 0 ||
               nm.IndexOf("ManikinDoll", StringComparison.OrdinalIgnoreCase) >= 0 ||
               nm.IndexOf("MetalCan", StringComparison.OrdinalIgnoreCase) >= 0 ||
               nm.IndexOf("Burk", StringComparison.OrdinalIgnoreCase) >= 0 ||
               nm.IndexOf("Vas", StringComparison.OrdinalIgnoreCase) >= 0 ||
               nm.IndexOf("Tallrik", StringComparison.OrdinalIgnoreCase) >= 0 ||
               nm.IndexOf("LitetBord", StringComparison.OrdinalIgnoreCase) >= 0 ||
               nm.IndexOf("Chair", StringComparison.OrdinalIgnoreCase) >= 0 ||
               nm.IndexOf("Pedistal", StringComparison.OrdinalIgnoreCase) >= 0 ||
               nm.IndexOf("Hink", StringComparison.OrdinalIgnoreCase) >= 0 ||
               nm.IndexOf("Stol", StringComparison.OrdinalIgnoreCase) >= 0;
    }

    private static void TryAddPaintingSpot(Rig rig, string name, Vector3 worldPos, Vector3 outwardDir)
    {
        for (int i = 0; i < rig.PaintingSpots.Count; i++)
            if (Vector3.Distance(rig.PaintingSpots[i].WorldPos, worldPos) < 2.2f)
                return;

        outwardDir.y = 0f;
        if (outwardDir.sqrMagnitude < 0.01f) outwardDir = Vector3.forward;
        outwardDir.Normalize();

        Vector3[] dirs = new[] { outwardDir, -outwardDir, Vector3.forward, Vector3.back, Vector3.left, Vector3.right };
        for (int di = 0; di < dirs.Length; di++)
        {
            Vector3 probe = worldPos + dirs[di] * 2.55f - Vector3.up * 2.6f;
            if (!NavMesh.SamplePosition(probe, out NavMeshHit hit, 3.8f, NavMesh.AllAreas)) continue;
            float dy = Mathf.Abs(hit.position.y - worldPos.y);
            float dh = new Vector2(hit.position.x - worldPos.x, hit.position.z - worldPos.z).magnitude;
            if (dy <= 5.5f && dh >= 0.85f && dh <= 5.8f)
            {
                rig.PaintingSpots.Add(new PaintingSpot
                {
                    Name = name,
                    WorldPos = worldPos,
                    StandPos = hit.position,
                    CooldownUntil = 0f
                });
                return;
            }
        }
    }

    private static void ScanCompanionWorldOnce(Rig rig)
    {
        if (rig.CompanionWorldScanned) return;
        rig.CompanionWorldScanned = true;

        // 1. Register ALL knockable/tippable decor objects (INCLUDING kin=True wall paintings & shelf flower pots
        //    such as LjusstakeHall/LjusstakeHall2/LitenTavla1..3/RumBVTavla/TavlaVR/TavlaKitchen/TavlaSR3/OldHouseTavla!)
        var seenTfIds = new HashSet<int>();
        var allRbs = UnityEngine.Object.FindObjectsOfType<Rigidbody>();
        if (allRbs != null)
        {
            for (int i = 0; i < allRbs.Length; i++)
            {
                var rb = allRbs[i];
                if (rb == null || rb.gameObject == null || !rb.gameObject.activeInHierarchy) continue;
                var tf = rb.transform;
                if (tf == null || !seenTfIds.Add(tf.GetInstanceID())) continue;
                if (IsExcludedTidyName(tf.name)) continue;
                if (IsUnderAncestor(tf, "UsefulObjects") || IsUnderAncestor(tf, "Player") ||
                    IsUnderAncestor(tf, "Car") || IsUnderAncestor(tf, "Granny") ||
                    IsUnderAncestor(tf, "DoorLocks"))
                    continue;
                if (!IsTidyCandidateName(tf.name))
                    continue;
                Vector3 p = tf.position;
                if (p.y < 1.0f || p.y > 42.0f) continue;

                rig.TidyProps.Add(new TidyProp
                {
                    Tf = tf,
                    Rb = rb,
                    HomePos = p,
                    HomeRot = tf.rotation,
                    HomeIsKinematic = rb.isKinematic,
                    FallenSec = 0f,
                    CooldownUntil = 0f
                });
            }
        }

        // 2. Register wall paintings & framed pictures across EVERY floor for ~5s Akimbo/Think admiration!
        string[] namedPaintings = new[]
        {
            "RumBVTavla", "TavlaVR", "SovrumTavla", "TavlaKitchen", "TavlaSR3", "TavlaSR1",
            "LitenTavla1", "LitenTavla2", "LitenTavla3",
            "Siffertavla_2", "TavlaKällare", "OldHouseTavla",
            "MiSide_SandroneFrame", "MiSide_WestWallSmallCitlaliPic_1", "MiSide_WestWallSmallCitlaliPic_2", "MiSide_WestWallSmallCitlaliPic_3"
        };
        for (int i = 0; i < namedPaintings.Length; i++)
        {
            var go = GameObject.Find(namedPaintings[i]);
            if (go == null || !go.activeInHierarchy) continue;
            Vector3 wp = go.transform.position;
            Vector3 fwd = go.transform.forward;
            if (namedPaintings[i].StartsWith("MiSide_WestWallSmallCitlaliPic_", StringComparison.Ordinal))
                fwd = Vector3.left;
            TryAddPaintingSpot(rig, namedPaintings[i], wp, fwd);
        }
        // Key MiSide wall pictures & boards (Living Room, Kitchen Teyvat Map board, Dining Room, Player/Mid Bedrooms)
        TryAddPaintingSpot(rig, "LivingSouthPic", new Vector3(-16.05f, 17.05f, -1.43f), Vector3.forward);
        TryAddPaintingSpot(rig, "LivingEastPic", new Vector3(-7.58f, 16.50f, 5.10f), Vector3.left);
        TryAddPaintingSpot(rig, "KitchenTeyvatBoard", new Vector3(6.45f, 17.55f, 6.05f), Vector3.right);
        TryAddPaintingSpot(rig, "DiningEastPic", new Vector3(19.53f, 17.65f, -7.40f), Vector3.left);
        TryAddPaintingSpot(rig, "PlayerPosterSouth", new Vector3(13.64f, 24.22f, -12.65f), Vector3.forward);
        TryAddPaintingSpot(rig, "MidPosterNorth", new Vector3(-9.56f, 24.32f, -1.86f), Vector3.back);
        TryAddPaintingSpot(rig, "WestPosterSouth", new Vector3(-13.76f, 24.32f, -1.46f), Vector3.forward);

        CitlaliAnimExtras.Log?.Invoke("[LaPeace] Companion world scan complete: tidyProps=" + rig.TidyProps.Count + ", paintingSpots=" + rig.PaintingSpots.Count);
    }

    private static void TriggerCloseSpiderLucka(Rig rig)
    {
        bool closedAny = false;
        var luckaGo = GameObject.Find("SpiderLucka_**");
        if (luckaGo != null)
        {
            var anim = luckaGo.GetComponent<Animation>();
            if (anim != null)
            {
                anim.Play("SpiderLuckaClose");
                closedAny = true;
            }
            var audio = luckaGo.GetComponent<AudioSource>();
            if (audio != null) audio.Play();
        }
        var btnGo = GameObject.Find("ShootButton");
        if (btnGo != null)
        {
            btnGo.SendMessage("closeSpiderlucka", SendMessageOptions.DontRequireReceiver);
            var ba = btnGo.GetComponent<AudioSource>();
            if (ba != null) ba.Play();
        }
        rig.SpiderLuckaClosed = true;
        rig.GoingToSpiderButton = false;
        rig.PendingStopAfterWalkCycle = true;
        CitlaliAnimExtras.Log?.Invoke("[LaPeace] Citlali reached Attic Spider ShootButton and closed SpiderLucka_** (animPlayed=" + closedAny + ")!");
    }

    private static void UpdateCompanionWorldTasks(Rig rig, Vector3 myPos, Vector3 playerPos, bool hasPlayer, bool isTooFar, float dt)
    {
        rig.SceneElapsed += dt;
        if (!rig.CompanionWorldScanned && rig.SceneElapsed >= 2.5f)
            ScanCompanionWorldOnce(rig);

        // A. Attic Spider Room (Image 7): trigger IMMEDIATELY as soon as the player enters the Attic Spider stairs/ledge
        //    or room (Y >= 29.0, X in [-12.5..9.5], Z in [-9.5..12.5]) so Citlali walks straight to ShootButton and closes SpiderLucka_**!
        bool playerInSpiderRoom = hasPlayer &&
            playerPos.y >= 29.0f &&
            playerPos.x >= -12.5f && playerPos.x <= 9.5f &&
            playerPos.z >= -9.5f && playerPos.z <= 12.5f;
        if (playerInSpiderRoom)
        {
            if (!rig.SpiderLuckaClosed && !rig.GoingToSpiderButton && !rig.GoingToCloseFridge && Time.time >= rig.SpiderButtonRetryAt)
            {
                rig.GoingToSpiderButton = true;
                rig.SpiderButtonTimeout = 28.0f;
                rig.ActiveTidyProp = null;
                rig.GazingAtPainting = false;
                rig.PendingStopAfterWalkCycle = false;
                CitlaliAnimExtras.Log?.Invoke("[LaPeace] Player entered Attic Spider Room/ledge -> Citlali heading immediately to ShootButton!");
            }
        }
        else if (rig.GoingToSpiderButton)
        {
            rig.GoingToSpiderButton = false;
        }

        if (rig.GoingToSpiderButton)
        {
            rig.SpiderButtonTimeout -= dt;
            if (rig.SpiderButtonTimeout <= 0f)
            {
                rig.GoingToSpiderButton = false;
                rig.SpiderButtonRetryAt = Time.time + 6.0f;
            }
        }

        // B. Track knockable/fallen decor objects (>= 5s fallen & within player's local radius!)
        for (int i = 0; i < rig.TidyProps.Count; i++)
        {
            var tp = rig.TidyProps[i];
            if (tp.Tf == null || !tp.Tf.gameObject.activeInHierarchy)
            {
                tp.FallenSec = 0f;
                continue;
            }
            float posDelta = Vector3.Distance(tp.Tf.position, tp.HomePos);
            float rotDelta = Quaternion.Angle(tp.Tf.rotation, tp.HomeRot);
            bool detachedFromHome = tp.HomeIsKinematic && tp.Rb != null && !tp.Rb.isKinematic;
            if (detachedFromHome || posDelta > 0.30f || rotDelta > 20.0f)
                tp.FallenSec += dt;
            else
                tp.FallenSec = 0f;
        }

        if (rig.ActiveTidyProp != null)
        {
            var tp = rig.ActiveTidyProp;
            bool cancelTidy = tp.Tf == null || !tp.Tf.gameObject.activeInHierarchy || tp.FallenSec <= 0.1f ||
                              rig.GoingToCloseFridge || rig.GoingToSpiderButton;
            if (!cancelTidy && hasPlayer)
            {
                Vector3 pd = tp.Tf.position - playerPos;
                float pHoriz = new Vector2(pd.x, pd.z).magnitude;
                if (pHoriz > TidyCancelPlayerRadius || Mathf.Abs(pd.y) > 4.0f)
                    cancelTidy = true;
            }
            rig.TidyTimeout -= dt;
            if (rig.TidyTimeout <= 0f)
            {
                tp.CooldownUntil = Time.time + 10.0f;
                cancelTidy = true;
            }
            if (cancelTidy)
                rig.ActiveTidyProp = null;
        }
        else if (hasPlayer && !rig.GoingToCloseFridge && !rig.GoingToSpiderButton && !isTooFar)
        {
            TidyProp best = null;
            float bestDist = float.MaxValue;
            for (int i = 0; i < rig.TidyProps.Count; i++)
            {
                var tp = rig.TidyProps[i];
                if (tp.Tf == null || !tp.Tf.gameObject.activeInHierarchy) continue;
                if (tp.FallenSec < TidyFallenTriggerSec || Time.time < tp.CooldownUntil) continue;
                // Check proximity using the prop's CURRENT FALLEN position (NOT HomePos.y, because high stair/wall
                // paintings like LitenTavla1..3 have HomePos.y=19.5..22.7 while fallen on the Foyer floor Y=13.3!)
                Vector3 pd = tp.Tf.position - playerPos;
                float pHoriz = new Vector2(pd.x, pd.z).magnitude;
                Vector3 hd = tp.HomePos - playerPos;
                float hHoriz = new Vector2(hd.x, hd.z).magnitude;
                if (pHoriz > TidyPlayerRadius || Mathf.Abs(pd.y) > 3.8f) continue;
                if (hHoriz > TidyPlayerRadius + 4.5f) continue;
                float dMe = Vector3.Distance(myPos, tp.Tf.position);
                if (dMe < bestDist)
                {
                    bestDist = dMe;
                    best = tp;
                }
            }
            if (best != null)
            {
                rig.ActiveTidyProp = best;
                rig.TidyTimeout = 14.0f;
                rig.GazingAtPainting = false;
                rig.PendingStopAfterWalkCycle = false;
                CitlaliAnimExtras.Log?.Invoke("[LaPeace] Fallen prop '" + best.Tf.name + "' >= 5s near player -> Citlali going to tidy it up!");
            }
        }
    }

    private static bool TryPickNearbyPaintingForIdleGaze(Rig rig, Vector3 myPos, out Vector3 paintWorldPos)
    {
        paintWorldPos = Vector3.zero;
        if (rig.PaintingSpots.Count == 0) return false;
        Vector3 myFwd = rig.Anchor != null ? rig.Anchor.transform.forward : Vector3.forward;
        myFwd.y = 0f;
        if (myFwd.sqrMagnitude > 0.001f) myFwd.Normalize();

        PaintingSpot best = null;
        float bestDist = float.MaxValue;
        for (int i = 0; i < rig.PaintingSpots.Count; i++)
        {
            var sp = rig.PaintingSpots[i];
            Vector3 d = sp.WorldPos - myPos;
            float horiz = new Vector2(d.x, d.z).magnitude;
            if (horiz > 13.5f || horiz < 0.7f || Mathf.Abs(d.y) > 7.5f) continue;
            Vector3 dirH = new Vector3(d.x, 0f, d.z).normalized;
            // Must be roughly within her front/side visual field (<= ~115 deg from facing) so her head/eyes can turn naturally!
            if (Vector3.Dot(myFwd, dirH) < -0.42f) continue;
            if (horiz < bestDist) { bestDist = horiz; best = sp; }
        }
        if (best != null)
        {
            paintWorldPos = best.WorldPos;
            return true;
        }
        return false;
    }

    private static bool HasActiveCompanionWalkTask(Rig rig)
    {
        return rig.GoingToCloseFridge || rig.GoingToSpiderButton || rig.ActiveTidyProp != null;
    }

    private static Vector3 GetCompanionWalkDestination(Rig rig, out Vector3 lookTarget)
    {
        if (rig.GoingToCloseFridge)
        {
            lookTarget = FridgeDoorWorldPos;
            return FridgeStandPos;
        }
        if (rig.GoingToSpiderButton)
        {
            lookTarget = SpiderButtonWorldPos;
            return SpiderButtonStandPos;
        }
        if (rig.ActiveTidyProp != null && rig.ActiveTidyProp.Tf != null)
        {
            lookTarget = rig.ActiveTidyProp.Tf.position;
            return rig.ActiveTidyProp.Tf.position;
        }
        lookTarget = Vector3.zero;
        return Vector3.zero;
    }

    private static void SetAgentDestinationSafe(NavMeshAgent agent, Vector3 target)
    {
        if (agent == null || !agent.isOnNavMesh) return;
        if (NavMesh.SamplePosition(target, out NavMeshHit hit, 4.0f, NavMesh.AllAreas))
            agent.SetDestination(hit.position);
        else
            agent.SetDestination(target);
    }

    private static void TickAIAndFSM(Rig rig, Transform playerTf, float dt)
    {
        float prevStateTime = rig.StateTime;
        rig.StateTime += dt;
        var agent = rig.Agent;
        Vector3 myPos = rig.Anchor.transform.position;
        bool hasPlayer = playerTf != null;
        Vector3 playerPos = hasPlayer ? playerTf.position : myPos;

        // During the 3-second Sweet Madame Yummy celebration, Citlali MUST stay strictly in Standby!
        if (rig.YummyReactActive && rig.YummyReactElapsed < 3.0f)
        {
            if (rig.State != AnimState.Standby)
                TransitionTo(rig, AnimState.Standby, 0.14f);
            if (agent != null && agent.isOnNavMesh)
            {
                agent.isStopped = true;
                agent.velocity = Vector3.zero;
            }
            if (hasPlayer)
            {
                Vector3 toP = playerPos - myPos;
                toP.y = 0f;
                if (toP.sqrMagnitude > 0.04f)
                {
                    Quaternion tgt = Quaternion.LookRotation(toP.normalized, Vector3.up);
                    rig.Anchor.transform.rotation = Quaternion.Slerp(rig.Anchor.transform.rotation, tgt, Mathf.Clamp01(dt * 6.0f));
                }
            }
            return;
        }

        if (hasPlayer)
            UpdatePlayerStillnessAndOrbit(rig, playerPos, dt);

        // Detect ascending/descending stairs smoothly via NavMesh vertical velocity / ramp slope
        bool onStairsNow = false;
        if (agent != null && agent.isOnNavMesh)
        {
            if (agent.isOnOffMeshLink || Mathf.Abs(agent.velocity.y) > 0.18f || Mathf.Abs(agent.desiredVelocity.y) > 0.18f)
                onStairsNow = true;
            else if (agent.hasPath && Mathf.Abs(agent.steeringTarget.y - myPos.y) > 0.40f &&
                     new Vector2(agent.steeringTarget.x - myPos.x, agent.steeringTarget.z - myPos.z).magnitude < 6.0f)
                onStairsNow = true;
        }
        if (onStairsNow) rig.OnStairsHoldTimer = 0.28f;
        else if (rig.OnStairsHoldTimer > 0f) rig.OnStairsHoldTimer = Mathf.Max(0f, rig.OnStairsHoldTimer - dt);
        float targetWalkSpeed = rig.OnStairsHoldTimer > 0f ? (NormalWalkSpeed * StairSpeedMultiplier) : NormalWalkSpeed;

        // Track open fridge doors: if either Fridge_DoorUp or Fridge_DoorDown stays open >= 10s, Citlali walks over & closes them!
        if (MiSideEnvironment.IsAnyFridgeDoorOpen())
        {
            rig.FridgeOpenTimer += dt;
            if (!rig.GoingToCloseFridge && rig.FridgeOpenTimer >= FridgeOpenTriggerSec)
            {
                rig.GoingToCloseFridge = true;
                rig.PendingStopAfterWalkCycle = false;
                CitlaliAnimExtras.Log?.Invoke("[LaPeace] Fridge left open >= 10s -> Citlali heading to close fridge!");
            }
        }
        else
        {
            rig.FridgeOpenTimer = 0f;
            rig.GoingToCloseFridge = false;
        }

        Vector3 delta = playerPos - myPos;
        float dy = Mathf.Abs(delta.y);
        float horizDist = new Vector2(delta.x, delta.z).magnitude;
        float dist3D = delta.magnitude;
        bool isTooFar = hasPlayer && (dist3D > FourPersonDist || dy > FloorDiffThreshold);

        UpdateCompanionWorldTasks(rig, myPos, playerPos, hasPlayer, isTooFar, dt);

        bool hasCompanionTask = HasActiveCompanionWalkTask(rig);
        bool wantsFollow = hasCompanionTask || (hasPlayer && (isTooFar || rig.IsCircling || horizDist > FollowResumeDist));

        // 1. NON-INTERRUPTIBLE IdleShow01 & IdleShow02: MUST complete -> Standby!
        if (rig.State == AnimState.IdleShow01 || rig.State == AnimState.IdleShow02)
        {
            if (wantsFollow) rig.PendingFollowAfterShow = true;
            var clip = ClipForState(rig.State);
            float dur = clip != null ? clip.Length : 12.0f;
            if (rig.StateTime >= dur)
                TransitionTo(rig, AnimState.Standby, 0.22f);
            return;
        }

        // 1B. NON-INTERRUPTIBLE Akimbo & Think idle chains (ALWAYS exit loop ONLY at exact integer cycle boundaries 1,2,3,... -> *_end!)
        if (rig.State == AnimState.AkimboStart || rig.State == AnimState.AkimboLoop || rig.State == AnimState.AkimboEnd ||
            rig.State == AnimState.ThinkStart || rig.State == AnimState.ThinkLoop || rig.State == AnimState.ThinkEnd)
        {
            if (agent != null && agent.isOnNavMesh)
            {
                agent.isStopped = true;
                agent.velocity = Vector3.zero;
            }
            if (wantsFollow || isTooFar || rig.IsCircling)
                rig.PendingFollowAfterShow = true;

            var clip = ClipForState(rig.State);
            float dur = clip != null ? Mathf.Max(0.15f, clip.Length) : 1.7f;

            if (rig.State == AnimState.AkimboStart)
            {
                if (rig.StateTime >= dur)
                    TransitionTo(rig, AnimState.AkimboLoop, 0.14f);
            }
            else if (rig.State == AnimState.AkimboLoop)
            {
                int minCyc = rig.GazingAtPainting ? 2 : 3;
                int cycles = Mathf.Clamp(rig.IdleLoopTargetCycles, minCyc, 10);
                // Strictly exit ONLY at exact integer cycle boundaries (1, 2, 3, ...) — NEVER cut mid-cycle!
                int prevCyc = Mathf.FloorToInt(Mathf.Max(0f, prevStateTime) / dur);
                int curCyc = Mathf.FloorToInt(rig.StateTime / dur);
                float phase = Mathf.Repeat(rig.StateTime, dur);
                bool atCycleBoundary = curCyc > prevCyc || (dur - phase) <= dt * 0.6f;
                bool earlyInterrupt = isTooFar || rig.GoingToCloseFridge || rig.GoingToSpiderButton || rig.ActiveTidyProp != null;
                if ((earlyInterrupt && atCycleBoundary) || (curCyc >= cycles) || (rig.StateTime >= dur * cycles))
                    TransitionTo(rig, AnimState.AkimboEnd, 0.14f);
            }
            else if (rig.State == AnimState.AkimboEnd)
            {
                if (rig.StateTime >= dur)
                {
                    rig.GazingAtPainting = false;
                    if (hasCompanionTask || isTooFar || rig.IsCircling || rig.PendingFollowAfterShow || wantsFollow)
                    {
                        rig.PendingFollowAfterShow = false;
                        TransitionTo(rig, AnimState.IdleToWalk, 0.16f);
                    }
                    else
                    {
                        TransitionTo(rig, AnimState.Standby, 0.18f);
                    }
                }
            }
            else if (rig.State == AnimState.ThinkStart)
            {
                if (rig.StateTime >= dur)
                    TransitionTo(rig, AnimState.ThinkLoop, 0.14f);
            }
            else if (rig.State == AnimState.ThinkLoop)
            {
                int minCyc = rig.GazingAtPainting ? 2 : 3;
                int cycles = Mathf.Clamp(rig.IdleLoopTargetCycles, minCyc, 10);
                // Strictly exit ONLY at exact integer cycle boundaries (1, 2, 3, ...) — NEVER cut mid-cycle!
                int prevCyc = Mathf.FloorToInt(Mathf.Max(0f, prevStateTime) / dur);
                int curCyc = Mathf.FloorToInt(rig.StateTime / dur);
                float phase = Mathf.Repeat(rig.StateTime, dur);
                bool atCycleBoundary = curCyc > prevCyc || (dur - phase) <= dt * 0.6f;
                bool earlyInterrupt = isTooFar || rig.GoingToCloseFridge || rig.GoingToSpiderButton || rig.ActiveTidyProp != null;
                if ((earlyInterrupt && atCycleBoundary) || (curCyc >= cycles) || (rig.StateTime >= dur * cycles))
                    TransitionTo(rig, AnimState.ThinkEnd, 0.14f);
            }
            else if (rig.State == AnimState.ThinkEnd)
            {
                if (rig.StateTime >= dur)
                {
                    rig.GazingAtPainting = false;
                    if (hasCompanionTask || isTooFar || rig.IsCircling || rig.PendingFollowAfterShow || wantsFollow)
                    {
                        rig.PendingFollowAfterShow = false;
                        TransitionTo(rig, AnimState.IdleToWalk, 0.16f);
                    }
                    else
                    {
                        TransitionTo(rig, AnimState.Standby, 0.18f);
                    }
                }
            }
            return;
        }

        // 2. Standby (keep body naturally posed — DO NOT auto-spin body at player so head/pupil look-at shines!)
        if (rig.State == AnimState.Standby)
        {
            if (agent != null && agent.isOnNavMesh)
            {
                agent.isStopped = true;
                agent.velocity = Vector3.zero;
            }

            if ((hasCompanionTask || isTooFar || rig.IsCircling || rig.PendingFollowAfterShow || wantsFollow) &&
                (hasCompanionTask || isTooFar || rig.IsCircling || Time.time >= rig.StandbyMinUntil))
            {
                rig.PendingFollowAfterShow = false;
                TransitionTo(rig, AnimState.IdleToWalk, 0.16f);
                return;
            }

            if (Time.time >= rig.NextShowRollAt)
            {
                rig.NextShowRollAt = Time.time + UnityEngine.Random.Range(5.0f, 10.5f);
                if (UnityEngine.Random.value < 0.68f)
                {
                    rig.PendingFollowAfterShow = false;
                    int pick = UnityEngine.Random.Range(0, 4);
                    if (pick == 0)
                        TransitionTo(rig, AnimState.IdleShow01, 0.22f);
                    else if (pick == 1)
                        TransitionTo(rig, AnimState.IdleShow02, 0.22f);
                    else if (pick == 2)
                    {
                        // Natural chance to turn head & eyes toward a nearby wall painting while doing Akimbo!
                        if (TryPickNearbyPaintingForIdleGaze(rig, myPos, out Vector3 pPos) && UnityEngine.Random.value < 0.65f)
                        {
                            rig.GazingAtPainting = true;
                            rig.GazePaintingPos = pPos;
                            var lc = ClipForState(AnimState.AkimboLoop);
                            float ldur = (lc != null && lc.Length > 0.25f) ? lc.Length : 1.7f;
                            rig.IdleLoopTargetCycles = Mathf.Max(2, Mathf.RoundToInt(PaintingAdmireTargetSec / ldur));
                        }
                        else
                        {
                            rig.GazingAtPainting = false;
                            rig.IdleLoopTargetCycles = UnityEngine.Random.Range(4, 9);
                        }
                        TransitionTo(rig, AnimState.AkimboStart, 0.20f);
                    }
                    else
                    {
                        // Natural chance to turn head & eyes toward a nearby wall painting while doing Think!
                        if (TryPickNearbyPaintingForIdleGaze(rig, myPos, out Vector3 pPos) && UnityEngine.Random.value < 0.65f)
                        {
                            rig.GazingAtPainting = true;
                            rig.GazePaintingPos = pPos;
                            var lc = ClipForState(AnimState.ThinkLoop);
                            float ldur = (lc != null && lc.Length > 0.25f) ? lc.Length : 1.7f;
                            rig.IdleLoopTargetCycles = Mathf.Max(2, Mathf.RoundToInt(PaintingAdmireTargetSec / ldur));
                        }
                        else
                        {
                            rig.GazingAtPainting = false;
                            rig.IdleLoopTargetCycles = UnityEngine.Random.Range(4, 9);
                        }
                        TransitionTo(rig, AnimState.ThinkStart, 0.20f);
                    }
                    return;
                }
            }
            return;
        }

        // 3. IdleToWalk (Standby -> Idle_To_Walk -> Walk)
        if (rig.State == AnimState.IdleToWalk)
        {
            var clip = ClipForState(AnimState.IdleToWalk);
            float dur = clip != null ? Mathf.Max(0.15f, clip.Length) : 0.58f;
            float frac = Mathf.Clamp01(rig.StateTime / dur);
            Vector3 taskLookTarget = playerPos;
            Vector3 taskDest = hasCompanionTask ? GetCompanionWalkDestination(rig, out taskLookTarget) : playerPos;

            if (agent != null && agent.isOnNavMesh)
            {
                agent.isStopped = false;
                agent.speed = Mathf.Lerp(0.6f, targetWalkSpeed, frac);
                if (Time.time >= rig.NextRepathAt)
                {
                    rig.NextRepathAt = Time.time + 0.25f;
                    if (hasCompanionTask)
                    {
                        SetAgentDestinationSafe(agent, taskDest);
                    }
                    else if (rig.IsCircling)
                    {
                        if (!rig.HasOrbitGoal && TryComputeOrbitDestination(rig, playerPos, out rig.CurrentOrbitGoal))
                            rig.HasOrbitGoal = true;
                        SetAgentDestinationSafe(agent, rig.HasOrbitGoal ? rig.CurrentOrbitGoal : playerPos);
                    }
                    else
                    {
                        SetAgentDestinationSafe(agent, playerPos);
                    }
                }
            }
            RotateTowardMovement(rig, hasCompanionTask ? taskLookTarget : playerPos, dt);

            if (rig.StateTime >= dur)
                TransitionTo(rig, AnimState.Walk, 0.14f);
            return;
        }

        // 4. Walk
        if (rig.State == AnimState.Walk)
        {
            Vector3 taskLookTarget = playerPos;
            Vector3 taskDest = hasCompanionTask ? GetCompanionWalkDestination(rig, out taskLookTarget) : playerPos;

            if (agent != null && agent.isOnNavMesh)
            {
                agent.isStopped = false;
                agent.speed = targetWalkSpeed;

                if (hasCompanionTask)
                {
                    rig.HasOrbitGoal = false;
                    if (Time.time >= rig.NextRepathAt)
                    {
                        rig.NextRepathAt = Time.time + 0.25f;
                        SetAgentDestinationSafe(agent, taskDest);
                    }
                }
                else if (rig.IsCircling && !isTooFar)
                {
                    if (!rig.HasOrbitGoal || Vector3.Distance(myPos, rig.CurrentOrbitGoal) < 1.0f)
                    {
                        if (TryComputeOrbitDestination(rig, playerPos, out rig.CurrentOrbitGoal))
                        {
                            rig.HasOrbitGoal = true;
                            SetAgentDestinationSafe(agent, rig.CurrentOrbitGoal);
                        }
                    }
                    else if (Time.time >= rig.NextRepathAt)
                    {
                        rig.NextRepathAt = Time.time + 0.35f;
                        SetAgentDestinationSafe(agent, rig.CurrentOrbitGoal);
                    }
                }
                else
                {
                    rig.HasOrbitGoal = false;
                    if (Time.time >= rig.NextRepathAt)
                    {
                        rig.NextRepathAt = Time.time + 0.25f;
                        SetAgentDestinationSafe(agent, playerPos);
                    }
                }

                if (agent.velocity.sqrMagnitude < 0.05f && agent.hasPath && agent.remainingDistance > 1.5f)
                {
                    rig.StuckTimer += dt;
                    if (rig.StuckTimer > 1.4f)
                    {
                        rig.StuckTimer = 0f;
                        if (rig.IsCircling)
                        {
                            rig.OrbitDir = -rig.OrbitDir;
                            rig.HasOrbitGoal = false;
                        }
                        SetAgentDestinationSafe(agent, hasCompanionTask ? taskDest : playerPos);
                    }
                }
                else
                {
                    rig.StuckTimer = 0f;
                }
            }

            RotateTowardMovement(rig, hasCompanionTask ? taskLookTarget : playerPos, dt);

            var walkClip = ClipForState(AnimState.Walk);
            float cycleLen = (walkClip != null && walkClip.Length > 0.05f) ? walkClip.Length : 1.35f;
            float phase = Mathf.Repeat(rig.StateTime, cycleLen);
            float remCycleDist = (cycleLen - phase) * NormalWalkSpeed + 1.05f;

            // Check companion task arrivals (Fridge -> Attic Spider Button -> Fallen Prop Tidying -> Painting Gazing)!
            if (rig.GoingToCloseFridge)
            {
                Vector3 df = FridgeDoorWorldPos - myPos;
                float fridgeHoriz = new Vector2(df.x, df.z).magnitude;
                if (fridgeHoriz <= 3.85f && Mathf.Abs(df.y) < 3.0f)
                {
                    MiSideEnvironment.CloseAllFridgeDoors();
                    rig.GoingToCloseFridge = false;
                    rig.FridgeOpenTimer = 0f;
                    MiSideAchievements.UnlockPleaseCloseTheFridge();
                    rig.PendingStopAfterWalkCycle = true;
                    CitlaliAnimExtras.Log?.Invoke("[LaPeace] Citlali reached fridge and closed both fridge doors!");
                }
            }
            else if (rig.GoingToSpiderButton)
            {
                Vector3 ds = SpiderButtonWorldPos - myPos;
                float sHoriz = new Vector2(ds.x, ds.z).magnitude;
                if (sHoriz <= 3.35f && Mathf.Abs(myPos.y - SpiderButtonStandPos.y) < 3.4f)
                {
                    TriggerCloseSpiderLucka(rig);
                }
            }
            else if (rig.ActiveTidyProp != null && rig.ActiveTidyProp.Tf != null)
            {
                var tp = rig.ActiveTidyProp;
                Vector3 dp = tp.Tf.position - myPos;
                float pHoriz = new Vector2(dp.x, dp.z).magnitude;
                if (pHoriz <= 2.95f && Mathf.Abs(dp.y) < 3.6f)
                {
                    if (tp.Rb != null)
                    {
                        if (!tp.Rb.isKinematic)
                        {
                            tp.Rb.velocity = Vector3.zero;
                            tp.Rb.angularVelocity = Vector3.zero;
                        }
                        tp.Rb.isKinematic = tp.HomeIsKinematic;
                    }
                    tp.Tf.position = tp.HomePos;
                    tp.Tf.rotation = tp.HomeRot;
                    if (tp.Rb != null)
                    {
                        tp.Rb.position = tp.HomePos;
                        tp.Rb.rotation = tp.HomeRot;
                        if (!tp.HomeIsKinematic) tp.Rb.Sleep();
                    }
                    tp.FallenSec = 0f;
                    tp.CooldownUntil = Time.time + 12.0f;
                    CitlaliAnimExtras.Log?.Invoke("[LaPeace] Citlali tidied fallen prop '" + tp.Tf.name + "' back to upright home pose (kin=" + tp.HomeIsKinematic + ")!");
                    rig.ActiveTidyProp = null;
                    rig.PendingStopAfterWalkCycle = true;
                }
            }
            else if (isTooFar || rig.IsCircling)
            {
                rig.PendingStopAfterWalkCycle = false;
            }
            else if (!rig.PendingStopAfterWalkCycle)
            {
                // Subtract 1 walk cycle from approach distance so Citlali finishes her current cycle cleanly WITHOUT crowding player!
                if (hasPlayer && horizDist <= FollowStopDist + remCycleDist && dy < 3.2f)
                {
                    rig.PendingStopAfterWalkCycle = true;
                }
                else if (Time.time >= rig.NextWalkPauseRollAt)
                {
                    rig.NextWalkPauseRollAt = Time.time + UnityEngine.Random.Range(9.0f, 17.0f);
                    if (UnityEngine.Random.value < 0.35f)
                    {
                        rig.StandbyMinUntil = Time.time + UnityEngine.Random.Range(2.8f, 6.0f);
                        rig.PendingStopAfterWalkCycle = true;
                    }
                }
            }

            if (rig.PendingStopAfterWalkCycle)
            {
                if (agent != null && agent.isOnNavMesh && hasPlayer && !hasCompanionTask && horizDist <= FollowStopDist * 0.90f)
                {
                    // Avoid shoving into the player while finishing the final stride of the walk cycle
                    agent.speed = Mathf.Lerp(agent.speed, 0.35f, Mathf.Clamp01(dt * 8f));
                }
                int prevCycle = Mathf.FloorToInt(Mathf.Max(0f, prevStateTime) / cycleLen);
                int curCycle = Mathf.FloorToInt(rig.StateTime / cycleLen);
                if (curCycle > prevCycle || (cycleLen - phase) <= dt * 0.6f)
                {
                    rig.PendingStopAfterWalkCycle = false;
                    TransitionTo(rig, AnimState.WalkToIdle, 0.14f);
                    return;
                }
            }
            return;
        }

        // 5. WalkToIdle (Walk -> Walk_To_Idle -> Standby)
        if (rig.State == AnimState.WalkToIdle)
        {
            var clip = ClipForState(AnimState.WalkToIdle);
            float dur = clip != null ? Mathf.Max(0.25f, clip.Length) : 1.68f;

            if (agent != null && agent.isOnNavMesh)
            {
                if (rig.StateTime < 0.45f)
                {
                    agent.isStopped = false;
                    agent.speed = Mathf.Lerp(NormalWalkSpeed, 0f, rig.StateTime / 0.45f);
                }
                else
                {
                    agent.isStopped = true;
                    agent.ResetPath();
                    agent.velocity = Vector3.zero;
                }
            }
            RotateTowardMovement(rig, playerPos, dt);

            if ((hasCompanionTask || isTooFar || rig.IsCircling) && rig.StateTime > 0.25f)
            {
                TransitionTo(rig, AnimState.IdleToWalk, 0.16f);
                return;
            }

            if (rig.StateTime >= dur)
                TransitionTo(rig, AnimState.Standby, 0.18f);
        }
    }

    private static void RotateTowardMovement(Rig rig, Vector3 fallbackTarget, float dt)
    {
        Vector3 dir = Vector3.zero;
        if (rig.Agent != null && rig.Agent.isOnNavMesh)
        {
            dir = rig.Agent.desiredVelocity;
            if (dir.sqrMagnitude < 0.04f) dir = rig.Agent.velocity;
        }
        dir.y = 0f;
        if (dir.sqrMagnitude < 0.04f)
        {
            dir = fallbackTarget - rig.Anchor.transform.position;
            dir.y = 0f;
        }
        if (dir.sqrMagnitude > 0.01f)
        {
            Quaternion tgt = Quaternion.LookRotation(dir.normalized, Vector3.up);
            rig.Anchor.transform.rotation = Quaternion.Slerp(rig.Anchor.transform.rotation, tgt, Mathf.Clamp01(dt * 8.0f));
        }
    }

    private static void SampleAnimation(Rig rig, float dt)
    {
        var clip = ClipForState(rig.State);
        if (clip == null) return;
        bool loop = IsLoopState(rig.State);
        float t = loop ? rig.StateTime : Mathf.Min(rig.StateTime, clip.Length);

        clip.Sample(t, loop, rig.TgtP, rig.TgtR, rig.TgtS);

        bool fading = false;
        float smooth = 1f;
        if (rig.FadeDur > 0f && rig.FadeTime < rig.FadeDur)
        {
            rig.FadeTime += dt;
            float k = Mathf.Clamp01(rig.FadeTime / rig.FadeDur);
            smooth = k * k * (3f - 2f * k);
            fading = k < 1f;
        }

        int n = rig.Bones.Length;
        if (fading)
        {
            for (int i = 0; i < n; i++)
            {
                rig.CurP[i] = Vector3.LerpUnclamped(rig.FromP[i], rig.TgtP[i], smooth);
                rig.CurR[i] = Quaternion.SlerpUnclamped(rig.FromR[i], rig.TgtR[i], smooth);
                rig.CurS[i] = Vector3.LerpUnclamped(rig.FromS[i], rig.TgtS[i], smooth);
            }
        }
        else
        {
            Array.Copy(rig.TgtP, rig.CurP, n);
            Array.Copy(rig.TgtR, rig.CurR, n);
            Array.Copy(rig.TgtS, rig.CurS, n);
        }

        for (int i = 0; i < n; i++)
        {
            var b = rig.Bones[i];
            if (b == null) continue;
            b.localPosition = rig.CurP[i];
            b.localRotation = rig.CurR[i];
            b.localScale = rig.CurS[i];
        }
    }

    private static float QuinticEaseInOut(float t)
    {
        t = Mathf.Clamp01(t);
        return t * t * t * (t * (t * 6f - 15f) + 10f);
    }

    private static void ApplyHeadAndPupilLookAt(Rig rig, Transform playerTf, float dt)
    {
        if (rig.DefHeadBone == null || rig.OrgHeadBone == null ||
            rig.EyeLBone == null || rig.EyeRBone == null ||
            rig.PupilLBone == null || rig.PupilRBone == null)
            return;

        // Periodic 5-10s look-at-player windows every 6-12s (suspended cleanly during Show01/Show02)
        rig.LookTimer -= dt;
        if (rig.LookTimer <= 0f)
        {
            rig.LookingAtPlayer = !rig.LookingAtPlayer;
            rig.LookTimer = rig.LookingAtPlayer
                ? UnityEngine.Random.Range(5.0f, 10.0f)
                : UnityEngine.Random.Range(6.0f, 12.0f);
        }

        Vector3 eyeMid = 0.5f * (rig.EyeLBone.position + rig.EyeRBone.position);
        Vector3 pupilMid = 0.5f * (rig.PupilLBone.position + rig.PupilRBone.position);
        Vector3 faceFwd = pupilMid - eyeMid;
        Vector3 faceRight = rig.EyeRBone.position - rig.EyeLBone.position;
        if (faceFwd.sqrMagnitude < 1e-8f || faceRight.sqrMagnitude < 1e-8f) return;
        faceFwd.Normalize();
        faceRight.Normalize();
        Vector3 faceUp = Vector3.Cross(faceFwd, faceRight);
        if (faceUp.sqrMagnitude < 1e-8f) return;
        faceUp.Normalize();
        faceRight = Vector3.Cross(faceUp, faceFwd).normalized;

        bool inAkimboOrThink = rig.State == AnimState.AkimboStart || rig.State == AnimState.AkimboLoop || rig.State == AnimState.AkimboEnd ||
                               rig.State == AnimState.ThinkStart || rig.State == AnimState.ThinkLoop || rig.State == AnimState.ThinkEnd;
        bool lookAtPaintingNow = rig.GazingAtPainting && inAkimboOrThink;
        bool canLookNow = (lookAtPaintingNow || rig.LookingAtPlayer) &&
                          rig.State != AnimState.IdleShow01 &&
                          rig.State != AnimState.IdleShow02;

        bool targetInCone = false;
        float rawYaw = 0f, rawPitch = 0f;
        if (canLookNow)
        {
            Vector3 lookTargetPos = Vector3.zero;
            bool hasTarget = false;
            if (lookAtPaintingNow)
            {
                lookTargetPos = rig.GazePaintingPos;
                hasTarget = true;
            }
            else
            {
                var cam = Camera.main;
                // Slight downward offset (-0.38u) matches player face/eye center so Citlali's pupils look straight at the player instead of rolling high!
                if (cam != null && cam.gameObject.activeInHierarchy) { lookTargetPos = cam.transform.position - Vector3.up * 0.38f; hasTarget = true; }
                else if (playerTf != null) { lookTargetPos = playerTf.position + Vector3.up * 3.35f; hasTarget = true; }
            }

            if (hasTarget)
            {
                Vector3 toP = lookTargetPos - eyeMid;
                float distSq = toP.sqrMagnitude;
                if (distSq > 0.04f && distSq < 900f)
                {
                    toP.Normalize();
                    float f = Vector3.Dot(toP, faceFwd);
                    float r = Vector3.Dot(toP, faceRight);
                    float u = Vector3.Dot(toP, faceUp);
                    rawYaw = Mathf.Atan2(r, f) * Mathf.Rad2Deg;
                    rawPitch = Mathf.Atan2(u, Mathf.Sqrt(f * f + r * r)) * Mathf.Rad2Deg - (lookAtPaintingNow ? 0f : 4.0f);
                    if (Mathf.Abs(rawYaw) <= 115f)
                        targetInCone = true;
                }
            }
        }

        // Exact 1.0-second ease-in-out envelope for the head, quicker 0.35s ease-in-out for the pupils!
        float targetBlend = targetInCone ? 1f : 0f;
        rig.HeadBlendRaw = Mathf.MoveTowards(rig.HeadBlendRaw, targetBlend, dt / HeadTurnDurationSec);
        rig.EyeBlendRaw = Mathf.MoveTowards(rig.EyeBlendRaw, targetBlend, dt / EyeTurnDurationSec);

        float headEase = QuinticEaseInOut(rig.HeadBlendRaw);
        float eyeEase = QuinticEaseInOut(rig.EyeBlendRaw);

        if (targetInCone)
        {
            // Head turns GENTLY toward player (~38% of angle, clamped <= 30 deg total)
            float desiredHeadYaw = Mathf.Clamp(rawYaw * 0.38f, -HeadGentleYawCapDeg, HeadGentleYawCapDeg);
            float desiredHeadPitch = Mathf.Clamp(rawPitch * 0.30f, -HeadGentlePitchCapDeg, HeadGentlePitchCapDeg);
            float hMag = Mathf.Sqrt(desiredHeadYaw * desiredHeadYaw + desiredHeadPitch * desiredHeadPitch);
            if (hMag > HeadMaxAngleDeg)
            {
                float s = HeadMaxAngleDeg / hMag;
                desiredHeadYaw *= s;
                desiredHeadPitch *= s;
            }

            // Smoothly track target while player moves around Citlali (never snaps!)
            float headTrackK = rig.HeadBlendRaw < 0.05f ? 1f : (1f - Mathf.Exp(-5.5f * dt));
            rig.TrackedHeadYaw = Mathf.Lerp(rig.TrackedHeadYaw, desiredHeadYaw, headTrackK);
            rig.TrackedHeadPitch = Mathf.Lerp(rig.TrackedHeadPitch, desiredHeadPitch, headTrackK);

            // Pupils take the FULL remaining angle so they point STRAIGHT at the player's eyes (clamped lower upward so they never roll under upper lashes!)
            float currentAppliedHeadYaw = rig.TrackedHeadYaw * headEase;
            float currentAppliedHeadPitch = rig.TrackedHeadPitch * headEase;
            float desiredEyeYaw = Mathf.Clamp(rawYaw - currentAppliedHeadYaw, -PupilMaxYawDeg, PupilMaxYawDeg);
            float desiredEyePitch = Mathf.Clamp(rawPitch - currentAppliedHeadPitch, -PupilMaxDownPitchDeg, PupilMaxUpPitchDeg);

            float eyeTrackK = rig.EyeBlendRaw < 0.05f ? 1f : (1f - Mathf.Exp(-14.0f * dt));
            rig.TrackedEyeYaw = Mathf.Lerp(rig.TrackedEyeYaw, desiredEyeYaw, eyeTrackK);
            rig.TrackedEyePitch = Mathf.Lerp(rig.TrackedEyePitch, desiredEyePitch, eyeTrackK);
        }

        float applyHeadYaw = rig.TrackedHeadYaw * headEase;
        float applyHeadPitch = rig.TrackedHeadPitch * headEase;
        float applyEyeYaw = rig.TrackedEyeYaw * eyeEase;
        float applyEyePitch = rig.TrackedEyePitch * eyeEase;

        if (Mathf.Abs(applyHeadYaw) > 0.01f || Mathf.Abs(applyHeadPitch) > 0.01f)
        {
            Quaternion headDelta = Quaternion.AngleAxis(applyHeadYaw, faceUp) *
                                   Quaternion.AngleAxis(-applyHeadPitch, faceRight);
            rig.DefHeadBone.rotation = headDelta * rig.DefHeadBone.rotation;
            rig.OrgHeadBone.rotation = headDelta * rig.OrgHeadBone.rotation;
            faceUp = headDelta * faceUp;
            faceRight = headDelta * faceRight;
        }

        if (Mathf.Abs(applyEyeYaw) > 0.01f || Mathf.Abs(applyEyePitch) > 0.01f)
        {
            Quaternion eyeDelta = Quaternion.AngleAxis(applyEyeYaw, faceUp) *
                                  Quaternion.AngleAxis(-applyEyePitch, faceRight);
            rig.EyeLBone.rotation = eyeDelta * rig.EyeLBone.rotation;
            rig.EyeRBone.rotation = eyeDelta * rig.EyeRBone.rotation;
        }
    }

    private static float StepBlinkTimer(ref float cooldown, ref float phase, ref bool doublePending, float dt)
    {
        const float blinkCloseDur = 0.065f;
        const float blinkHoldDur = 0.045f;
        const float blinkOpenDur = 0.110f;
        const float blinkTotal = blinkCloseDur + blinkHoldDur + blinkOpenDur;

        if (phase >= 0f)
        {
            phase += dt;
            if (phase >= blinkTotal)
            {
                if (doublePending)
                {
                    doublePending = false;
                    phase = 0f;
                    return 0f;
                }
                phase = -1f;
                cooldown = UnityEngine.Random.Range(2.8f, 6.2f);
                return 0f;
            }
            if (phase < blinkCloseDur) return phase / blinkCloseDur;
            if (phase < blinkCloseDur + blinkHoldDur) return 1f;
            return 1f - (phase - blinkCloseDur - blinkHoldDur) / blinkOpenDur;
        }

        cooldown -= dt;
        if (cooldown <= 0f)
        {
            phase = 0f;
            doublePending = UnityEngine.Random.value < 0.20f;
        }
        return 0f;
    }

    internal static void ApplyCustomFaceShapeKeyWeights(SkinnedMeshRenderer faceSmr, Dictionary<string, float> weights, ref Vector3[] workVerts)
    {
        if (faceSmr == null || faceSmr.sharedMesh == null || weights == null) return;
        EnsureExtrasLoaded();
        if (cachedExtras == null || cachedExtras.FaceNeutralPos == null) return;
        var mesh = faceSmr.sharedMesh;
        if (mesh.vertexCount != cachedExtras.FaceVertCount) return;

        if (workVerts == null || workVerts.Length != cachedExtras.FaceVertCount)
            workVerts = new Vector3[cachedExtras.FaceVertCount];
        Array.Copy(cachedExtras.FaceNeutralPos, workVerts, cachedExtras.FaceVertCount);

        var sks = cachedExtras.ShapeKeys;
        if (sks != null)
        {
            for (int k = 0; k < sks.Length; k++)
            {
                var sk = sks[k];
                if (sk == null || sk.Indices == null || sk.Indices.Length == 0) continue;
                if (!weights.TryGetValue(sk.Name, out float w) || Mathf.Abs(w) < 0.002f) continue;
                var idxs = sk.Indices;
                var dpos = sk.Deltas;
                for (int i = 0; i < idxs.Length; i++)
                    workVerts[idxs[i]] += dpos[i] * w;
            }
        }
        mesh.vertices = workVerts;
        if (cachedExtras.FaceNeutralNor != null && cachedExtras.FaceNeutralNor.Length == cachedExtras.FaceVertCount)
            mesh.normals = cachedExtras.FaceNeutralNor;
    }

    private static void ApplyFaceExpressionsAndBlinking(Rig rig, float dt)
    {
        if (cachedExtras == null || rig.FaceSmr == null || rig.FaceBaseVerts == null || rig.FaceWorkVerts == null)
            return;
        if (cachedExtras.FaceVertCount != rig.FaceBaseVerts.Length) return;

        float blinkWeight = StepBlinkTimer(ref rig.BlinkCooldown, ref rig.BlinkPhase, ref rig.BlinkDoublePending, dt);

        int skCount = cachedExtras.ShapeKeys.Length;
        bool inShow1 = rig.State == AnimState.IdleShow01 && cachedExtras.Show01Frames > 0;
        bool inShow2 = rig.State == AnimState.IdleShow02 && cachedExtras.Show02Frames > 0;

        float[] wBuf = null;
        int f0 = 0, f1 = 0;
        float alpha = 0f;
        if (inShow1)
        {
            wBuf = cachedExtras.Show01Weights;
            float fPos = Mathf.Clamp(rig.StateTime * cachedExtras.Show01Fps, 0f, cachedExtras.Show01Frames - 1);
            f0 = (int)fPos;
            f1 = Mathf.Min(f0 + 1, cachedExtras.Show01Frames - 1);
            alpha = fPos - f0;
        }
        else if (inShow2)
        {
            wBuf = cachedExtras.Show02Weights;
            float fPos = Mathf.Clamp(rig.StateTime * cachedExtras.Show02Fps, 0f, cachedExtras.Show02Frames - 1);
            f0 = (int)fPos;
            f1 = Mathf.Min(f0 + 1, cachedExtras.Show02Frames - 1);
            alpha = fPos - f0;
        }

        // Yummy Sweet Madame expression timeline:
        //   0..3s: Mouth_Pero01, Eye_WinkA_R, Eye_WinkA_L, Mouth_Smile01, Mouth_Line02 = 1.0
        //   3..4s: Mouth_Pero01, Eye_WinkA_R, Eye_WinkA_L fade 1.0 -> 0.0; Mouth_Smile01 & Mouth_Line02 stay 1.0
        //   >= 4s: Mouth_Smile01 & Mouth_Line02 stay 1.0 in normal states, auto-0 during IdleShow01/IdleShow02, auto-1 after!
        float yummyPeroWink = 0f;
        float yummySmileLine = 0f;
        if (rig.YummyReactActive)
        {
            rig.YummyReactElapsed += dt;
            if (rig.YummyReactElapsed < 3.0f)
            {
                yummyPeroWink = 1.0f;
                yummySmileLine = 1.0f;
            }
            else if (rig.YummyReactElapsed < 4.0f)
            {
                float fadeT = Mathf.Clamp01((rig.YummyReactElapsed - 3.0f) / 1.0f);
                yummyPeroWink = 1.0f - fadeT;
                yummySmileLine = 1.0f;
            }
            else
            {
                rig.YummyReactActive = false;
                yummyPeroWink = 0f;
                yummySmileLine = 1.0f;
            }
            rig.YummyHappyBlend = 1.0f;
        }
        else if (rig.YummyHappyPermanent)
        {
            float targetHappy = (inShow1 || inShow2) ? 0f : 1f;
            rig.YummyHappyBlend = Mathf.MoveTowards(rig.YummyHappyBlend, targetHappy, dt / 0.22f);
            yummySmileLine = rig.YummyHappyBlend;
        }

        float showLeftClose = 0f, showRightClose = 0f;
        if (wBuf != null)
        {
            int o0 = f0 * skCount, o1 = f1 * skCount;
            foreach (int ki in cachedExtras.LeftEyeCloseIndices)
                showLeftClose += Mathf.Lerp(wBuf[o0 + ki], wBuf[o1 + ki], alpha);
            foreach (int ki in cachedExtras.RightEyeCloseIndices)
                showRightClose += Mathf.Lerp(wBuf[o0 + ki], wBuf[o1 + ki], alpha);
        }

        float effectiveBlink = (showLeftClose < 0.15f && showRightClose < 0.15f && yummyPeroWink < 0.15f) ? blinkWeight : 0f;
        // During Yummy 1s eye-opening fade (3..4s), restore pupils immediately as soon as eyelids begin opening (yummyPeroWink < 0.88f)
        // so her eyes never look blank/pupil-less while opening!
        bool hideLeftPupil = (showLeftClose + effectiveBlink) > 0.50f || yummyPeroWink > 0.88f;
        bool hideRightPupil = (showRightClose + effectiveBlink) > 0.50f || yummyPeroWink > 0.88f;

        if (rig.PupilLBone != null && hideLeftPupil)
            rig.PupilLBone.localScale = Vector3.zero;
        if (rig.PupilRBone != null && hideRightPupil)
            rig.PupilRBone.localScale = Vector3.zero;

        bool anyDeform = effectiveBlink > 0.002f || wBuf != null || yummyPeroWink > 0.002f || yummySmileLine > 0.002f;
        if (!anyDeform)
        {
            if (rig.FaceLastHadDeform)
            {
                Array.Copy(rig.FaceBaseVerts, rig.FaceWorkVerts, rig.FaceBaseVerts.Length);
                rig.FaceSmr.sharedMesh.vertices = rig.FaceWorkVerts;
                rig.FaceLastHadDeform = false;
            }
            return;
        }

        Array.Copy(rig.FaceBaseVerts, rig.FaceWorkVerts, rig.FaceBaseVerts.Length);
        bool applied = false;
        int off0 = f0 * skCount, off1 = f1 * skCount;
        bool useHappyWinkD = rig.YummyHappyPermanent && cachedExtras.EyeWinkDIdx >= 0;
        bool useWinkC = !useHappyWinkD && cachedExtras.EyeWinkCLIdx >= 0 && cachedExtras.EyeWinkCRIdx >= 0;
        for (int k = 0; k < skCount; k++)
        {
            float w = wBuf != null ? Mathf.Lerp(wBuf[off0 + k], wBuf[off1 + k], alpha) : 0f;
            if (effectiveBlink > 0.002f)
            {
                if (useHappyWinkD)
                {
                    if (k == cachedExtras.EyeWinkDIdx && effectiveBlink > w) w = effectiveBlink;
                }
                else if (useWinkC)
                {
                    if ((k == cachedExtras.EyeWinkCLIdx || k == cachedExtras.EyeWinkCRIdx) && effectiveBlink > w) w = effectiveBlink;
                }
                else if (k == cachedExtras.EyeCloseIdx && effectiveBlink > w)
                {
                    w = effectiveBlink;
                }
            }
            if ((k == cachedExtras.MouthPero01Idx || k == cachedExtras.EyeWinkARIdx || k == cachedExtras.EyeWinkALIdx) && yummyPeroWink > w)
                w = yummyPeroWink;
            if (k == cachedExtras.MouthSmile01Idx || k == cachedExtras.MouthLine02Idx)
            {
                if (rig.YummyReactActive)
                    w = Mathf.Max(w, yummySmileLine);
                else if (rig.YummyHappyPermanent)
                    w = (inShow1 || inShow2) ? 0f : Mathf.Max(w, yummySmileLine);
            }
            if (Mathf.Abs(w) < 0.002f) continue;

            var sk = cachedExtras.ShapeKeys[k];
            var idx = sk.Indices;
            var dlt = sk.Deltas;
            for (int i = 0; i < idx.Length; i++)
                rig.FaceWorkVerts[idx[i]] += dlt[i] * w;
            applied = true;
        }

        if (applied || rig.FaceLastHadDeform)
        {
            rig.FaceSmr.sharedMesh.vertices = rig.FaceWorkVerts;
            rig.FaceLastHadDeform = applied;
        }
    }

    private static void UpdatePropsAndVFX(Rig rig, float dt)
    {
        bool inShow1 = rig.State == AnimState.IdleShow01;
        bool inShow2 = rig.State == AnimState.IdleShow02;
        bool inAnyShow = inShow1 || inShow2;
        int showId = inShow1 ? 1 : (inShow2 ? 2 : 0);

        for (int i = 0; i < rig.Ghost01Objects.Count; i++)
        {
            var go = rig.Ghost01Objects[i];
            if (go != null && go.activeSelf != inAnyShow)
                go.SetActive(inAnyShow);
        }

        for (int i = 0; i < rig.RigidProps.Count; i++)
        {
            var rp = rig.RigidProps[i];
            if (rp.Go == null) continue;
            if (rp.Def.ShowId != showId || rp.Def.Frames <= 0)
            {
                if (rp.Go.activeSelf) rp.Go.SetActive(false);
                continue;
            }
            float fPos = Mathf.Clamp(rig.StateTime * rp.Def.Fps, 0f, rp.Def.Frames - 1);
            int f0 = (int)fPos;
            int f1 = Mathf.Min(f0 + 1, rp.Def.Frames - 1);
            float t = fPos - f0;

            bool vis = rp.Def.Vis[f0] != 0;
            if (rp.Go.activeSelf != vis) rp.Go.SetActive(vis);
            if (!vis) continue;

            int o0 = f0 * 10, o1 = f1 * 10;
            var d = rp.Def.FrameTrs;
            rp.Go.transform.localPosition = Vector3.LerpUnclamped(
                new Vector3(d[o0], d[o0 + 1], d[o0 + 2]),
                new Vector3(d[o1], d[o1 + 1], d[o1 + 2]), t);
            rp.Go.transform.localRotation = Quaternion.SlerpUnclamped(
                new Quaternion(d[o0 + 3], d[o0 + 4], d[o0 + 5], d[o0 + 6]),
                new Quaternion(d[o1 + 3], d[o1 + 4], d[o1 + 5], d[o1 + 6]), t);
            rp.Go.transform.localScale = Vector3.LerpUnclamped(
                new Vector3(d[o0 + 7], d[o0 + 8], d[o0 + 9]),
                new Vector3(d[o1 + 7], d[o1 + 8], d[o1 + 9]), t);
        }

        for (int i = 0; i < rig.SkinnedProps.Count; i++)
        {
            var sp = rig.SkinnedProps[i];
            if (sp.RootGo == null) continue;
            if (sp.Def.ShowId != showId || sp.Def.Frames <= 0)
            {
                if (sp.RootGo.activeSelf) sp.RootGo.SetActive(false);
                continue;
            }
            float fPos = Mathf.Clamp(rig.StateTime * sp.Def.Fps, 0f, sp.Def.Frames - 1);
            int f0 = (int)fPos;
            int f1 = Mathf.Min(f0 + 1, sp.Def.Frames - 1);
            float t = fPos - f0;

            bool vis = sp.Def.Vis[f0] != 0;
            if (sp.RootGo.activeSelf != vis) sp.RootGo.SetActive(vis);
            if (!vis) continue;

            int ro0 = f0 * 10, ro1 = f1 * 10;
            var rd = sp.Def.RootFrames;
            sp.RootGo.transform.localPosition = Vector3.LerpUnclamped(
                new Vector3(rd[ro0], rd[ro0 + 1], rd[ro0 + 2]),
                new Vector3(rd[ro1], rd[ro1 + 1], rd[ro1 + 2]), t);
            sp.RootGo.transform.localRotation = Quaternion.SlerpUnclamped(
                new Quaternion(rd[ro0 + 3], rd[ro0 + 4], rd[ro0 + 5], rd[ro0 + 6]),
                new Quaternion(rd[ro1 + 3], rd[ro1 + 4], rd[ro1 + 5], rd[ro1 + 6]), t);
            sp.RootGo.transform.localScale = Vector3.LerpUnclamped(
                new Vector3(rd[ro0 + 7], rd[ro0 + 8], rd[ro0 + 9]),
                new Vector3(rd[ro1 + 7], rd[ro1 + 8], rd[ro1 + 9]), t);

            int nb = sp.Bones.Length;
            var bd = sp.Def.BoneFrames;
            int bBase0 = f0 * nb * 10;
            int bBase1 = f1 * nb * 10;
            for (int b = 0; b < nb; b++)
            {
                int bo0 = bBase0 + b * 10;
                int bo1 = bBase1 + b * 10;
                sp.Bones[b].localPosition = Vector3.LerpUnclamped(
                    new Vector3(bd[bo0], bd[bo0 + 1], bd[bo0 + 2]),
                    new Vector3(bd[bo1], bd[bo1 + 1], bd[bo1 + 2]), t);
                sp.Bones[b].localRotation = Quaternion.SlerpUnclamped(
                    new Quaternion(bd[bo0 + 3], bd[bo0 + 4], bd[bo0 + 5], bd[bo0 + 6]),
                    new Quaternion(bd[bo1 + 3], bd[bo1 + 4], bd[bo1 + 5], bd[bo1 + 6]), t);
                sp.Bones[b].localScale = Vector3.LerpUnclamped(
                    new Vector3(bd[bo0 + 7], bd[bo0 + 8], bd[bo0 + 9]),
                    new Vector3(bd[bo1 + 7], bd[bo1 + 8], bd[bo1 + 9]), t);
            }
        }

        // Sparkle star particles: smooth alpha fade-in (0.25s) and smooth 0.5-second fade-out after Show ends!
        // (Startled_Icon & Shock_Icon exclamation VFX remain instant frame-accurate above!)
        if (rig.SparkleRoot != null)
        {
            if (inAnyShow)
            {
                rig.SparkleFadeAlpha = Mathf.MoveTowards(rig.SparkleFadeAlpha, 1f, dt / 0.25f);
                rig.SparkleElapsed = rig.StateTime;
                rig.SparkleWasShow2 = inShow2;
            }
            else if (rig.SparkleFadeAlpha > 0f)
            {
                rig.SparkleFadeAlpha = Mathf.MoveTowards(rig.SparkleFadeAlpha, 0f, dt / SparkleFadeOutSec);
                rig.SparkleElapsed += dt;
            }

            bool showSparkles = rig.SparkleFadeAlpha > 0.002f;
            if (rig.SparkleRoot.activeSelf != showSparkles)
                rig.SparkleRoot.SetActive(showSparkles);
            if (showSparkles)
            {
                float st = rig.SparkleElapsed;
                float globalFade = rig.SparkleFadeAlpha * rig.SparkleFadeAlpha * (3f - 2f * rig.SparkleFadeAlpha);
                for (int i = 0; i < rig.Sparkles.Count; i++)
                {
                    var p = rig.Sparkles[i];
                    float cyc = (st * p.Speed + p.PhaseOffset) % 1.0f;
                    float env = Mathf.Sin(cyc * Mathf.PI);
                    float twinkle = env * (0.78f + 0.22f * Mathf.Sin(st * 11.0f + i * 2.1f));
                    float ang = p.PhaseOffset * 6.283f + st * p.OrbitSpeed;
                    float rad = p.Radius * (rig.SparkleWasShow2 ? 1.12f : 1.0f);
                    float y = p.HeightBase + cyc * p.HeightRise;
                    p.Tf.localPosition = new Vector3(Mathf.Cos(ang) * rad, y, Mathf.Sin(ang) * rad);
                    p.Tf.localRotation = Quaternion.Euler(st * p.SpinSpeed * 0.4f, st * p.SpinSpeed, st * p.SpinSpeed * 0.6f);
                    float sc = Mathf.Max(0.0001f, p.BaseScale * (0.45f + 0.55f * twinkle));
                    p.Tf.localScale = new Vector3(sc, sc, sc);
                    if (p.Mat != null && p.Mat.HasProperty("_Color"))
                    {
                        Color c = p.BaseColor;
                        c.a = Mathf.Clamp01(env * 1.35f) * globalFade;
                        p.Mat.SetColor("_Color", c);
                    }
                }
            }
        }
    }

    // ---- Shared Face Blinking (ALL modes except Easy) & Easy Mode Eye Emoji + Eye_Close=1 ----
    internal static void TickExternalShow01Audio(Vector3 pos, float elapsed, ref AudioSource src, ref bool sfxPlayed, ref bool voicePlayed)
    {
        EnsureAudioLoaded();
        if (cachedAudioClips == null || cachedAudioClips.Count == 0) return;

        if (src == null)
        {
            var go = new GameObject("MiSide_WineDrinkShow01Audio");
            go.transform.position = pos + Vector3.up * 3.2f;
            src = go.AddComponent<AudioSource>();
            src.playOnAwake = false;
            src.loop = false;
            src.spatialBlend = 1.0f;
            src.rolloffMode = AudioRolloffMode.Linear;
            src.minDistance = 4.5f;
            src.maxDistance = 34.0f;
            src.volume = 1.0f;
        }
        else
        {
            src.transform.position = pos + Vector3.up * 3.2f;
        }

        for (int i = 0; i < cachedAudioClips.Count; i++)
        {
            var ac = cachedAudioClips[i];
            if (ac.ShowId != 1 || ac.Clip == null) continue;
            if (elapsed < ac.StartSec) continue;
            if (ac.IsVoice)
            {
                if (!voicePlayed)
                {
                    voicePlayed = true;
                    float vol = Mathf.Clamp01(ac.Volume * 0.95f * MiSideMusic.CitlaliVolume);
                    if (vol > 0.005f) src.PlayOneShot(ac.Clip, vol);
                }
            }
            else
            {
                if (!sfxPlayed)
                {
                    sfxPlayed = true;
                    float vol = Mathf.Clamp01(ac.Volume * 0.90f * MiSideMusic.SfxVolume);
                    if (vol > 0.005f) src.PlayOneShot(ac.Clip, vol);
                }
            }
        }
    }

    internal static void UpdateGameplayCitlaliFaceAndBlink(IList list, bool isEasyMode, float dt)
    {
        if (list == null || list.Count == 0) return;
        EnsureExtrasLoaded();
        if (cachedExtras == null) return;
        bool hasWinkC = cachedExtras.EyeWinkCLIdx >= 0 && cachedExtras.EyeWinkCRIdx >= 0;
        if (!hasWinkC && cachedExtras.EyeCloseIdx < 0) return;

        var eyeCloseSk = cachedExtras.EyeCloseIdx >= 0 ? cachedExtras.ShapeKeys[cachedExtras.EyeCloseIdx] : null;
        var eyeWinkCLSk = hasWinkC ? cachedExtras.ShapeKeys[cachedExtras.EyeWinkCLIdx] : null;
        var eyeWinkCRSk = hasWinkC ? cachedExtras.ShapeKeys[cachedExtras.EyeWinkCRIdx] : null;
        var model = CitlaliAnimExtras.FModel.GetValue(null) as ModelData;
        float clampedDt = Mathf.Clamp(dt, 0f, 0.05f);
        bool drinkingShow01 = MiSideWineCup.IsCitlaliDrinking &&
                              cachedExtras.Show01Weights != null &&
                              cachedExtras.Show01Frames > 0 &&
                              cachedExtras.ShapeKeys != null;

        for (int idx = 0; idx < list.Count; idx++)
        {
            var inst = list[idx] as CitlaliInstance;
            if (inst == null || !inst.Alive || IsOwned(inst)) continue;
            var root = CitlaliAnimExtras.FRoot.GetValue(inst) as GameObject;
            if (root == null || !root.activeInHierarchy) continue;

            if (!GameplayFaces.TryGetValue(inst, out var fs))
            {
                var faceT = root.transform.Find("Face");
                var faceSmr = faceT == null ? null : faceT.GetComponent<SkinnedMeshRenderer>();
                var bones = CitlaliAnimExtras.FBones.GetValue(inst) as Transform[];
                if (faceSmr == null || faceSmr.sharedMesh == null || faceSmr.sharedMesh.vertexCount != cachedExtras.FaceVertCount)
                    continue;
                var srcVerts = faceSmr.sharedMesh.vertices;
                var baseV = new Vector3[srcVerts.Length];
                var workV = new Vector3[srcVerts.Length];
                for (int i = 0; i < srcVerts.Length; i++) baseV[i] = workV[i] = srcVerts[i];
                fs = new GameplayFaceState
                {
                    FaceSmr = faceSmr,
                    BaseVerts = baseV,
                    WorkVerts = workV,
                    DefHeadBone = FindBone(bones, model, "DEF-spine.006"),
                    PupilLBone = FindBone(bones, model, "+EyeBoneA02.L"),
                    PupilRBone = FindBone(bones, model, "+EyeBoneA02.R"),
                    BlinkCooldown = UnityEngine.Random.Range(2.0f, 5.0f),
                    BlinkPhase = -1f,
                    LastEyeCloseWeight = -1f
                };
                GameplayFaces[inst] = fs;
            }

            if (fs.FaceSmr == null || fs.FaceSmr.sharedMesh == null) continue;

            // Image 10: Drive full Show01 Ghost Pillow + Rigid/Skinned Props + Sparkle VFX on gameplay Citlali
            // during wine drinking in Normal / Hard / Yandere modes (plus smooth 0.5s sparkle fade-out after)!
            if (drinkingShow01 || GameplayShow01Rigs.ContainsKey(inst))
            {
                if (!GameplayShow01Rigs.TryGetValue(inst, out var gRig))
                {
                    var bones = CitlaliAnimExtras.FBones.GetValue(inst) as Transform[];
                    if (bones != null && model != null)
                    {
                        // Temporarily reset root scale AND all skeleton bones to exact REST POSE from model.Bones
                        // before BuildGhost01 invokes MBuildMesh (which uses SetBindposesFromScript_NativeArray safely,
                        // avoiding Unity 6 IL2CPP Mesh.get_bindposes/set_bindposes crashes AND preventing Ghost01 pillow
                        // from baking a mid-walk/mid-drinking pose into its bindposes!).
                        int n = bones.Length;
                        var savedPos = new Vector3[n];
                        var savedRot = new Quaternion[n];
                        var savedScl = new Vector3[n];
                        for (int bi = 0; bi < n; bi++)
                        {
                            var b = bones[bi];
                            if (b == null) continue;
                            savedPos[bi] = b.localPosition;
                            savedRot[bi] = b.localRotation;
                            savedScl[bi] = b.localScale;
                        }

                        Vector3 savedScale = root.transform.localScale;
                        root.transform.localScale = Vector3.one;

                        int restCount = model.Bones != null ? Math.Min(n, model.Bones.Count) : 0;
                        for (int bi = 0; bi < restCount; bi++)
                        {
                            var b = bones[bi];
                            var bd = model.Bones[bi];
                            if (b == null || bd == null) continue;
                            b.localPosition = bd.Pos;
                            b.localRotation = bd.Rot;
                            b.localScale = bd.Scale;
                        }

                        gRig = new Rig
                        {
                            Instance = inst,
                            CitlaliRoot = root,
                            Bones = bones,
                            State = AnimState.Standby,
                            StateTime = 0f
                        };
                        BuildGhost01(gRig, model);
                        BuildRigidProps(gRig);
                        BuildSkinnedProps(gRig);
                        BuildSparklePool(gRig);

                        for (int bi = 0; bi < n; bi++)
                        {
                            var b = bones[bi];
                            if (b == null) continue;
                            b.localPosition = savedPos[bi];
                            b.localRotation = savedRot[bi];
                            b.localScale = savedScl[bi];
                        }
                        root.transform.localScale = savedScale;
                        GameplayShow01Rigs[inst] = gRig;
                        CitlaliAnimExtras.Log?.Invoke("[Drunk] Built Ghost01 & Show01 props from exact rest pose (" + restCount + " bones).");
                    }
                }
                if (gRig != null)
                {
                    TryUpgradeFallbackMaterials(gRig);
                    gRig.State = drinkingShow01 ? AnimState.IdleShow01 : AnimState.Standby;
                    gRig.StateTime = MiSideWineCup.DrinkingElapsed;
                    UpdatePropsAndVFX(gRig, clampedDt);
                }
            }

            if (drinkingShow01)
            {
                if (fs.EyeEmojiGo != null && fs.EyeEmojiGo.activeSelf)
                    fs.EyeEmojiGo.SetActive(false);

                int skCount = cachedExtras.ShapeKeys.Length;
                float fPos = Mathf.Clamp(MiSideWineCup.DrinkingElapsed * cachedExtras.Show01Fps, 0f, cachedExtras.Show01Frames - 1);
                int f0 = (int)fPos;
                int f1 = Mathf.Min(f0 + 1, cachedExtras.Show01Frames - 1);
                float alpha = fPos - f0;
                int o0 = f0 * skCount, o1 = f1 * skCount;
                var wBuf = cachedExtras.Show01Weights;

                float showLeftClose = 0f, showRightClose = 0f;
                foreach (int ki in cachedExtras.LeftEyeCloseIndices)
                    showLeftClose += Mathf.Lerp(wBuf[o0 + ki], wBuf[o1 + ki], alpha);
                foreach (int ki in cachedExtras.RightEyeCloseIndices)
                    showRightClose += Mathf.Lerp(wBuf[o0 + ki], wBuf[o1 + ki], alpha);

                bool hideL = showLeftClose > 0.50f;
                bool hideR = showRightClose > 0.50f;
                if (fs.PupilLBone != null) fs.PupilLBone.localScale = hideL ? Vector3.zero : Vector3.one;
                if (fs.PupilRBone != null) fs.PupilRBone.localScale = hideR ? Vector3.zero : Vector3.one;
                fs.PupilsZeroed = hideL || hideR;

                Array.Copy(fs.BaseVerts, fs.WorkVerts, fs.BaseVerts.Length);
                for (int k = 0; k < skCount; k++)
                {
                    float w = Mathf.Lerp(wBuf[o0 + k], wBuf[o1 + k], alpha);
                    if (Mathf.Abs(w) < 0.002f) continue;
                    var sk = cachedExtras.ShapeKeys[k];
                    var sIdx = sk.Indices;
                    var sDlt = sk.Deltas;
                    for (int i = 0; i < sIdx.Length; i++)
                        fs.WorkVerts[sIdx[i]] += sDlt[i] * w;
                }
                fs.FaceSmr.sharedMesh.vertices = fs.WorkVerts;
                fs.LastEyeCloseWeight = -2f; // Force clean restore to neutral/blink as soon as drinking ends
                continue;
            }

            float targetEyeClose;
            if (isEasyMode)
            {
                // Easy mode: show transparent 'Eye emoji' attached to DEF-spine.006 + set Eye_Close = 1.0!
                if (fs.EyeEmojiGo == null && fs.DefHeadBone != null && cachedExtras.EyeEmoji != null)
                {
                    var go = new GameObject("MiSide_Citlali_EasyEyeEmoji");
                    go.transform.SetParent(fs.DefHeadBone, false);
                    go.transform.localPosition = Vector3.zero;
                    go.transform.localRotation = Quaternion.identity;
                    go.transform.localScale = Vector3.one;
                    go.AddComponent<MeshFilter>().sharedMesh = cachedExtras.EyeEmoji.Mesh;
                    var mr = go.AddComponent<MeshRenderer>();
                    mr.sharedMaterial = cachedExtras.EyeEmoji.Mat;
                    mr.shadowCastingMode = ShadowCastingMode.Off;
                    mr.receiveShadows = false;
                    fs.EyeEmojiGo = go;
                }
                if (fs.EyeEmojiGo != null && !fs.EyeEmojiGo.activeSelf)
                    fs.EyeEmojiGo.SetActive(true);
                targetEyeClose = 1.0f;
            }
            else
            {
                if (fs.EyeEmojiGo != null && fs.EyeEmojiGo.activeSelf)
                    fs.EyeEmojiGo.SetActive(false);
                targetEyeClose = clampedDt > 0f
                    ? StepBlinkTimer(ref fs.BlinkCooldown, ref fs.BlinkPhase, ref fs.BlinkDoublePending, clampedDt)
                    : Mathf.Max(0f, fs.LastEyeCloseWeight);
            }

            // Hide pupils cleanly while eyelids are closed so they never clip through closed lids!
            if (targetEyeClose > 0.45f)
            {
                if (fs.PupilLBone != null) fs.PupilLBone.localScale = Vector3.zero;
                if (fs.PupilRBone != null) fs.PupilRBone.localScale = Vector3.zero;
                fs.PupilsZeroed = true;
            }
            else if (fs.PupilsZeroed)
            {
                if (fs.PupilLBone != null) fs.PupilLBone.localScale = Vector3.one;
                if (fs.PupilRBone != null) fs.PupilRBone.localScale = Vector3.one;
                fs.PupilsZeroed = false;
            }

            if (Mathf.Abs(targetEyeClose - fs.LastEyeCloseWeight) > 0.002f)
            {
                Array.Copy(fs.BaseVerts, fs.WorkVerts, fs.BaseVerts.Length);
                if (targetEyeClose > 0.002f)
                {
                    if (hasWinkC)
                    {
                        var idxL = eyeWinkCLSk.Indices;
                        var dltL = eyeWinkCLSk.Deltas;
                        for (int i = 0; i < idxL.Length; i++)
                            fs.WorkVerts[idxL[i]] += dltL[i] * targetEyeClose;
                        var idxR = eyeWinkCRSk.Indices;
                        var dltR = eyeWinkCRSk.Deltas;
                        for (int i = 0; i < idxR.Length; i++)
                            fs.WorkVerts[idxR[i]] += dltR[i] * targetEyeClose;
                    }
                    else if (eyeCloseSk != null)
                    {
                        var indices = eyeCloseSk.Indices;
                        var deltas = eyeCloseSk.Deltas;
                        for (int i = 0; i < indices.Length; i++)
                            fs.WorkVerts[indices[i]] += deltas[i] * targetEyeClose;
                    }
                }
                fs.FaceSmr.sharedMesh.vertices = fs.WorkVerts;
                fs.LastEyeCloseWeight = targetEyeClose;
            }
        }
    }

    internal static void Tick(float gameplayScale, float dt)
    {
        if (gameplayScale <= 0f) return;
        if (activeRig == null)
        {
            activeRig = BuildRig(gameplayScale);
            if (activeRig == null) return;
        }
        if (activeRig.Anchor == null || activeRig.CitlaliRoot == null)
        {
            DestroyRig();
            return;
        }

        TryUpgradeFallbackMaterials(activeRig);

        if (dt <= 0f || Time.timeScale <= 0.01f)
        {
            if (!activeRig.ShowAudioPausedByMenu)
            {
                if (activeRig.ShowSfxSource != null && activeRig.ShowSfxSource.isPlaying) { activeRig.ShowSfxSource.Pause(); activeRig.ShowAudioPausedByMenu = true; }
                if (activeRig.ShowVoiceSource != null && activeRig.ShowVoiceSource.isPlaying) { activeRig.ShowVoiceSource.Pause(); activeRig.ShowAudioPausedByMenu = true; }
            }
            return;
        }
        float clampedDt = Mathf.Min(dt, 0.05f);

        if (!activeRig.CitlaliRoot.activeSelf) activeRig.CitlaliRoot.SetActive(true);
        activeRig.CitlaliRoot.transform.localPosition = Vector3.zero;
        activeRig.CitlaliRoot.transform.localRotation = Quaternion.identity;
        activeRig.CitlaliRoot.transform.localScale = Vector3.one * activeRig.Scale;

        var playerTf = FindPlayerTransform();
        TickAIAndFSM(activeRig, playerTf, clampedDt);
        UpdateShowAudio(activeRig);
        SampleAnimation(activeRig, clampedDt);
        ApplyHeadAndPupilLookAt(activeRig, playerTf, clampedDt);
        ApplyFaceExpressionsAndBlinking(activeRig, clampedDt);
        UpdatePropsAndVFX(activeRig, clampedDt);
    }
}
