using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using BepInEx;
using CitlaliMod;
using HarmonyLib;
using Il2CppInterop.Runtime;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using UnityEngine;
using UnityEngine.AI;
using UnityEngine.SceneManagement;
using UnityStandardAssets.Characters.FirstPerson;

// Companion for CitlaliMod (drives missing animations & Practice mode by reflection in LateUpdate):
//  * Granny_Hit: while Granny attacks / plays "Hit", Citlali plays Granny_Hit cleanly without being overwritten by Fallback->Granny_idle.
//  * Granny_idle: while Granny is standing still in "idle"/"Look", keeps Citlali cleanly in Granny_idle instead of cycling WalkEnd A-pose.
//  * Granny_Sleep: in Practice mode, plays Granny_Sleep 1 in the clear corner of the player's bedroom.
internal static class CitlaliAnimExtras
{
    private const BindingFlags BF = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;

    private sealed class HitState
    {
        internal bool Active;
        internal float Elapsed;
    }

    private sealed class IdleHoldState
    {
        internal bool Active;
        internal float Time;
        internal bool WasWalking;
        internal float LastWalkTime;
        internal bool FinishingWalkCycle;
        internal float WalkTime;
        internal float WalkTargetEnd;
        // Smooth stair root Y (matches La Peace NavMesh ramp glide instead of CitlaliMod's discrete step-riser snap!)
        internal float StairHoldTimer;
        internal float StairBlend;
        internal float SmoothRootY;
        internal bool HasSmoothRootY;
    }

    private static readonly FieldInfo FClip = typeof(CitlaliInstance).GetField("clip", BF);
    private static readonly FieldInfo FClipTime = typeof(CitlaliInstance).GetField("clipTime", BF);
    private static readonly FieldInfo FClipLoop = typeof(CitlaliInstance).GetField("clipLoop", BF);
    private static readonly FieldInfo FFadeTime = typeof(CitlaliInstance).GetField("fadeTime", BF);
    private static readonly FieldInfo FFadeDur = typeof(CitlaliInstance).GetField("fadeDur", BF);
    private static readonly FieldInfo FGName = typeof(CitlaliInstance).GetField("gClipName", BF);
    private static readonly FieldInfo FGRaw = typeof(CitlaliInstance).GetField("gRaw", BF);
    private static readonly FieldInfo FGStable = typeof(CitlaliInstance).GetField("gStable", BF);
    private static readonly FieldInfo FGRawTime = typeof(CitlaliInstance).GetField("gRawTime", BF);
    private static readonly FieldInfo FState = typeof(CitlaliInstance).GetField("state", BF);
    private static readonly FieldInfo FSpeed = typeof(CitlaliInstance).GetField("speed", BF);
    internal static readonly FieldInfo FWorldScale = typeof(CitlaliInstance).GetField("worldScale", BF);
    internal static readonly FieldInfo FRoot = typeof(CitlaliInstance).GetField("root", BF);
    private static readonly FieldInfo FAnchor = typeof(CitlaliInstance).GetField("anchor", BF);
    internal static readonly FieldInfo FBones = typeof(CitlaliInstance).GetField("bones", BF);
    private static readonly FieldInfo FLegacyAnim = typeof(CitlaliInstance).GetField("legacyAnim", BF);
    private static readonly FieldInfo FAiGranny = typeof(CitlaliInstance).GetField("aiGranny", BF);
    private static readonly FieldInfo[] FCur = {
        typeof(CitlaliInstance).GetField("curP", BF),
        typeof(CitlaliInstance).GetField("curR", BF),
        typeof(CitlaliInstance).GetField("curS", BF)
    };
    private static readonly FieldInfo[] FFrom = {
        typeof(CitlaliInstance).GetField("fromP", BF),
        typeof(CitlaliInstance).GetField("fromR", BF),
        typeof(CitlaliInstance).GetField("fromS", BF)
    };
    private static readonly FieldInfo[] FTgt = {
        typeof(CitlaliInstance).GetField("tgtP", BF),
        typeof(CitlaliInstance).GetField("tgtR", BF),
        typeof(CitlaliInstance).GetField("tgtS", BF)
    };
    private static readonly MethodInfo MEnter = typeof(CitlaliInstance).GetMethod("Enter", BF);
    internal static readonly MethodInfo MBuildMesh = typeof(CitlaliInstance).GetMethod("BuildMesh", BF);
    internal static readonly MethodInfo MModelOpen = typeof(ModelData).GetMethod("Open", BF);

    internal static BinaryReader OpenPayloadReader(string path)
    {
        bool isGzip = false;
        using (var probe = File.OpenRead(path))
            isGzip = probe.ReadByte() == 0x1F && probe.ReadByte() == 0x8B;
        if (isGzip && MModelOpen != null)
            return (BinaryReader)MModelOpen.Invoke(null, new object[] { path });
        return new BinaryReader(File.OpenRead(path), System.Text.Encoding.UTF8, false);
    }

    private static readonly FieldInfo FInstances = typeof(CitlaliManager).GetField("instances", BF);
    internal static readonly FieldInfo FModel = typeof(CitlaliManager).GetField("model", BF);
    internal static readonly FieldInfo FClips = typeof(CitlaliManager).GetField("clips", BF);
    internal static readonly FieldInfo FTextures = typeof(CitlaliManager).GetField("textures", BF);
    private static readonly MethodInfo MLoadClip = typeof(ModelData).GetMethod("LoadClip", BF);
    private static readonly FieldInfo FScaleMult = typeof(Plugin).GetField("ScaleMultiplier", BF);

    private sealed class SleeperRig
    {
        internal CitlaliInstance Instance;
        internal GameObject Anchor;
        internal Collider BodyCollider;
        internal Rigidbody Rigidbody;
        internal Vector3 FixedPos;
        internal Quaternion FixedRot;
        internal float Scale;
        internal float Time;
        internal Vector3[] CurP, TgtP;
        internal Quaternion[] CurR, TgtR;
        internal Vector3[] CurS, TgtS;
        internal Transform PocketBone;
    }

    // Exact left-pocket placement relative to Bone_DressA03_L extracted from Granny_Sleep 1.blend,
    // rotated 180 deg around local Y so the card's front (+Z) face points OUTWARD toward the player!
    private static readonly Vector3 PocketLocalPos = new Vector3(-0.01683f, -0.00243f, -0.00768f);
    private static readonly Quaternion PocketLocalRot = new Quaternion(-0.21026f, 0.63620f, 0.13457f, 0.73002f) * Quaternion.Euler(0f, 180f, 0f);

    private static readonly Dictionary<CitlaliInstance, HitState> Hits = new Dictionary<CitlaliInstance, HitState>();
    private static readonly Dictionary<CitlaliInstance, IdleHoldState> IdleHolds = new Dictionary<CitlaliInstance, IdleHoldState>();
    private static readonly Dictionary<CitlaliInstance, Transform> CachedPocketBones = new Dictionary<CitlaliInstance, Transform>();
    private static readonly HashSet<CitlaliInstance> ScaleChecked = new HashSet<CitlaliInstance>();
    private static readonly List<CitlaliInstance> HiddenForPractise = new List<CitlaliInstance>();
    private static readonly List<CitlaliInstance> HiddenForKo = new List<CitlaliInstance>();
    private static readonly HashSet<int> HiddenRagdollIds = new HashSet<int>();

    private static CitlaliManager manager;
    private static SleeperRig practiceRig;
    private static SleeperRig koRig;
    private static bool koActive;
    private static EnemyAIGranny cachedAi;
    private static grannyRestart cachedRestart;
    private static InventoryController cachedInv;

    // Normal/Hard pickpocket counter-hit: smoothly pulls player out (even from under beds/tables) over 0.5s then triggers immediate hit!
    private const float PickpocketPullDuration = 0.5f;
    private static bool pickpocketPullActive;
    private static float pickpocketPullElapsed;
    private static EnemyAIGranny pickpocketAi;
    private static FirstPersonController_Egen pickpocketFpc;
    private static CharacterController pickpocketCc;
    private static playerCaught pickpocketCaught;
    private static Transform pickpocketPlayerTf;
    private static Camera pickpocketCam;
    private static Vector3 pickpocketStartPos;
    private static Vector3 pickpocketTargetPos;
    private static Quaternion pickpocketStartPlayerRot;
    private static Quaternion pickpocketStartCamLocalRot;
    private static bool pickpocketWasDrinkingAnim;

    internal static bool IsKnockedOut => koActive;
    internal static bool IsPickpocketPullActive => pickpocketPullActive;

    internal static float GetShow01ClipLength()
    {
        var clip = CitlaliManager.Clip("Citlali_Idle_Show_01");
        return (clip != null && clip.Length > 0.5f) ? clip.Length : 12.0f;
    }
    private static Vector3 lastLiveAiPos;
    private static float lastLiveAiYaw;
    private static bool hasLiveAiPose;
    private static Vector3 pendingWakePos;
    private static Quaternion pendingWakeRot;
    private static int pendingWakeFrames;

    // Left-pocket card tucked into Citlali's dress (Bone_DressA03_L): randomly 50/50 either
    // Padlock Code (CodePlattaPL1..5) OR Safe administrator card (BrunnsVevPickupPL1..5) each run!
    private static readonly List<GameObject> AllPocketCandidates = new List<GameObject>();
    private static bool codePlattasCollected;
    private static int pocketChoiceSceneHandle = int.MinValue;
    private static bool pocketHoldsSafeCard;
    private static float sceneEnteredAt;
    private static GameObject heldPadlockCode;
    private static BoxCollider heldPadlockCol;
    private static bool padlockCodeClaimedByPlayer;
    private static readonly HashSet<int> IgnoredPadlockCols = new HashSet<int>();

    internal static bool IsSafeCardInCitlaliPocket(int activeSceneHandle)
    {
        if (pocketChoiceSceneHandle != activeSceneHandle)
        {
            pocketChoiceSceneHandle = activeSceneHandle;
            pocketHoldsSafeCard = UnityEngine.Random.Range(0, 2) == 1;
            Log?.Invoke("Citlali left-pocket item for this run: " + (pocketHoldsSafeCard ? "Safe administrator card" : "Padlock Code"));
        }
        return pocketHoldsSafeCard;
    }

    private static Vector3[] sleepFacePos, sleepFaceNor;
    private static bool sleepFaceTried;
    private static bool clipsReloaded;
    private static bool sleepLayoutLoaded;
    private static Vector3 sleepLayoutMin, sleepLayoutMax;

    private static int sceneHandle = int.MinValue;
    private static float nextSlow;
    private static float nextPracticeCheck;
    private static bool cachedPracticeInScene;
    private static float cachedSceneGameplayScale;
    private static string lastPractiseLog = "";
    internal static Action<string> Log;

    private static IList Instances { get { return manager == null ? null : FInstances.GetValue(manager) as IList; } }

    private static string Dir { get { return Path.Combine(Paths.PluginPath, "CitlaliMod"); } }

    private static void SnapshotToFrom(CitlaliInstance inst)
    {
        for (int i = 0; i < 3; i++)
        {
            var src = (Array)FCur[i].GetValue(inst);
            var dst = (Array)FFrom[i].GetValue(inst);
            if (src != null && dst != null) Array.Copy(src, dst, Math.Min(src.Length, dst.Length));
        }
    }

    private static void Reset()
    {
        Hits.Clear();
        IdleHolds.Clear();
        CachedPocketBones.Clear();
        ScaleChecked.Clear();
        HiddenForPractise.Clear();
        HiddenForKo.Clear();
        HiddenRagdollIds.Clear();
        DestroySleeperRig(ref practiceRig);
        DestroySleeperRig(ref koRig);
        CitlaliLaPeace.DestroyRig();
        CitlaliLaPeace.ClearGameplayFaceCache();
        koActive = false;
        cachedAi = null;
        cachedRestart = null;
        cachedInv = null;
        hasLiveAiPose = false;
        pendingWakeFrames = 0;
        AllPocketCandidates.Clear();
        codePlattasCollected = false;
        sceneEnteredAt = Time.unscaledTime;
        heldPadlockCode = null;
        heldPadlockCol = null;
        padlockCodeClaimedByPlayer = false;
        IgnoredPadlockCols.Clear();
        lastPractiseLog = "";
        cachedPracticeInScene = false;
        cachedSceneGameplayScale = 0f;
        ReleaseHitCameraLook();
        CancelPickpocketPull(true);
        pickpocketWasDrinkingAnim = false;
        nextSlow = 0f;
        nextPracticeCheck = 0f;
    }

    private static void DestroySleeperRig(ref SleeperRig rig)
    {
        if (rig == null) return;
        if (rig.Instance != null)
        {
            var r = (GameObject)FRoot.GetValue(rig.Instance);
            if (r != null) UnityEngine.Object.Destroy(r);
        }
        if (rig.Anchor != null) UnityEngine.Object.Destroy(rig.Anchor);
        rig = null;
    }

    private static Mesh BuildSleepCylinderMesh(Vector3 center, float radius, float height, int segments = 20)
    {
        float halfH = height * 0.5f;
        float yBot = center.y - halfH;
        float yTop = center.y + halfH;
        var verts = new Vector3[2 + segments * 2];
        verts[0] = new Vector3(center.x, yBot, center.z);
        verts[1] = new Vector3(center.x, yTop, center.z);
        for (int i = 0; i < segments; i++)
        {
            float ang = (2f * Mathf.PI * i) / segments;
            float x = center.x + Mathf.Cos(ang) * radius;
            float z = center.z + Mathf.Sin(ang) * radius;
            verts[2 + i] = new Vector3(x, yBot, z);
            verts[2 + segments + i] = new Vector3(x, yTop, z);
        }

        var tris = new int[segments * 12];
        int ti = 0;
        for (int i = 0; i < segments; i++)
        {
            int next = (i + 1) % segments;
            int b0 = 2 + i;
            int b1 = 2 + next;
            int t0 = 2 + segments + i;
            int t1 = 2 + segments + next;
            // Side quad (outward winding)
            tris[ti++] = b0; tris[ti++] = t0; tris[ti++] = b1;
            tris[ti++] = t0; tris[ti++] = t1; tris[ti++] = b1;
            // Top cap (+Y)
            tris[ti++] = 1; tris[ti++] = t1; tris[ti++] = t0;
            // Bottom cap (-Y)
            tris[ti++] = 0; tris[ti++] = b0; tris[ti++] = b1;
        }

        var mesh = new Mesh { name = "GrannySleepCylinderHitboxMesh", hideFlags = HideFlags.HideAndDontSave };
        mesh.vertices = verts;
        mesh.triangles = tris;
        mesh.RecalculateNormals();
        mesh.RecalculateBounds();
        return mesh;
    }

    private static void LoadSleepLayout()
    {
        if (sleepLayoutLoaded) return;
        string path = Path.Combine(Dir, "citlali_sleep_layout.bin");
        using (var r = new BinaryReader(File.OpenRead(path)))
        {
            if (System.Text.Encoding.ASCII.GetString(r.ReadBytes(4)) != "CSLP" || r.ReadInt32() != 1)
                throw new InvalidDataException("Invalid Granny_Sleep 1 placement bounds.");
            sleepLayoutMin = new Vector3(r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
            sleepLayoutMax = new Vector3(r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
        }
        if (sleepLayoutMax.x <= sleepLayoutMin.x || sleepLayoutMax.y <= sleepLayoutMin.y || sleepLayoutMax.z <= sleepLayoutMin.z)
            throw new InvalidDataException("Empty Granny_Sleep 1 placement bounds.");
        sleepLayoutLoaded = true;
    }

    private static void LoadSleepFace()
    {
        if (sleepFaceTried) return;
        sleepFaceTried = true;
        string path = Path.Combine(Dir, "citlali_sleep_face.bin");
        if (!File.Exists(path)) return;
        try
        {
            using (var r = new BinaryReader(File.OpenRead(path)))
            {
                if (System.Text.Encoding.ASCII.GetString(r.ReadBytes(4)) != "CFAC") return;
                int count = r.ReadInt32();
                var pos = new Vector3[count];
                var nor = new Vector3[count];
                for (int i = 0; i < count; i++) pos[i] = new Vector3(r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
                for (int i = 0; i < count; i++) nor[i] = new Vector3(r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
                sleepFacePos = pos;
                sleepFaceNor = nor;
            }
            Log?.Invoke("Loaded sleeping face expression (" + sleepFacePos.Length + " verts)");
        }
        catch (Exception ex)
        {
            Log?.Invoke("Failed loading citlali_sleep_face.bin: " + ex.Message);
        }
    }

    private static void EnsureFreshClips()
    {
        if (clipsReloaded) return;
        var model = FModel.GetValue(null) as ModelData;
        var clips = FClips.GetValue(null) as Dictionary<string, ClipData>;
        if (model == null || clips == null || MLoadClip == null) return;
        clipsReloaded = true;
        foreach (var name in new[] {
            "Granny_idle", "Granny_Hit", "Granny_Sleep",
            "Citlali_Standby", "Citlali_Idle_Show_01", "Citlali_Idle_Show_02",
            "Citlali_Idle_To_Walk", "Citlali_Walk", "Citlali_Walk_To_Idle",
            "Citlali_Akimbo_start", "Citlali_Akimbo_Loop", "Citlali_Akimbo_end",
            "Citlali_Think_start", "Citlali_Think_Loop", "Citlali_Think_end"
        })
        {
            string p = Path.Combine(Dir, name + ".anim.bin");
            if (!File.Exists(p)) continue;
            var cd = MLoadClip.Invoke(null, new object[] { p, model }) as ClipData;
            if (cd != null)
            {
                clips[cd.Name] = cd;
                Log?.Invoke("[CitlaliExtras] Loaded clip '" + cd.Name + "' (" + cd.Frames + " frames @ " + cd.Fps + " fps)");
            }
        }
    }

    private static CitlaliManager FindManager()
    {
        // CitlaliManager is attached to BepInEx_Manager (HideFlags.HideAndDontSave), which Object.FindObjectsOfType skips.
        var arr = Resources.FindObjectsOfTypeAll(Il2CppType.Of<CitlaliManager>());
        if (arr == null) return null;
        for (int i = 0; i < arr.Length; i++)
        {
            var m = arr[i]?.TryCast<CitlaliManager>();
            if (m != null)
            {
                var ilist = FInstances.GetValue(m) as IList;
                Log?.Invoke("[CitlaliExtras] Connected to CitlaliManager (instances=" + (ilist == null ? -1 : ilist.Count) + ")");
                return m;
            }
        }
        return null;
    }

    private static float ReadScaleMultiplier()
    {
        try
        {
            var entry = FScaleMult?.GetValue(null);
            if (entry != null)
            {
                var prop = entry.GetType().GetProperty("Value", BF);
                if (prop != null) return (float)prop.GetValue(entry);
            }
        }
        catch { }
        return 0.82f;
    }

    private static float GetGameplayWorldScale(IList list)
    {
        if (cachedSceneGameplayScale > 1.0f) return cachedSceneGameplayScale;
        float mult = ReadScaleMultiplier();
        float measuredHeight = 0f;

        if (list != null)
        {
            foreach (var item in list)
            {
                var inst = item as CitlaliInstance;
                if (inst == null || IsOwnedSleeper(inst)) continue;
                var anchor = FAnchor.GetValue(inst) as Transform;
                if (anchor == null) continue;
                var grannyObj = anchor.Find("Granny");
                if (grannyObj != null)
                {
                    var smr = grannyObj.GetComponent<SkinnedMeshRenderer>();
                    if (smr != null)
                    {
                        float h = smr.bounds.size.y;
                        if (h > 2.5f && h < 20f) { measuredHeight = h; break; }
                    }
                }
            }
        }

        if (measuredHeight <= 0f)
        {
            var go = GameObject.Find("GrannyParent/GrannyTest6/Granny");
            var smr = go == null ? null : go.GetComponent<SkinnedMeshRenderer>();
            if (smr != null)
            {
                float h = smr.bounds.size.y;
                if (h > 2.5f && h < 20f) measuredHeight = h;
            }
        }

        if (measuredHeight <= 0f) measuredHeight = 4.842f; // Measured Scene height of GrannyParent/GrannyTest6/Granny
        cachedSceneGameplayScale = (measuredHeight / 1.65f) * mult;
        return cachedSceneGameplayScale;
    }

    private static bool DetectPracticeMode(IList list)
    {
        if (cachedPracticeInScene) return true;
        bool practise = false;
        string dbg = "";

        // 1 & 2. Rate-limit Resources.FindObjectsOfTypeAll to 1 Hz to avoid per-frame CPU/GC overhead.
        if (Time.unscaledTime >= nextPracticeCheck)
        {
            nextPracticeCheck = Time.unscaledTime + 1.0f;

            var checks = Resources.FindObjectsOfTypeAll(Il2CppType.Of<DiffEasyTextCheck>());
            if (checks != null)
            {
                foreach (var c in checks)
                {
                    var d = c?.TryCast<DiffEasyTextCheck>();
                    if (d == null || d.gameObject == null || !d.gameObject.scene.IsValid()) continue;
                    dbg += "[easy=" + Act(d.diffEasyText) + " normal=" + Act(d.diffNormalText) +
                           " hard=" + Act(d.diffHardText) + " extreme=" + Act(d.diffExtremeText) +
                           " practise=" + Act(d.diffPractiseText) + "]";
                    if (d.diffPractiseText != null)
                    {
                        if (d.diffPractiseText.activeInHierarchy)
                            practise = true;
                        else if (d.diffPractiseText.activeSelf &&
                                 (d.diffEasyText == null || !d.diffEasyText.activeSelf) &&
                                 (d.diffNormalText == null || !d.diffNormalText.activeSelf) &&
                                 (d.diffHardText == null || !d.diffHardText.activeSelf) &&
                                 (d.diffExtremeText == null || !d.diffExtremeText.activeSelf))
                            practise = true;
                    }
                }
            }

            var opts = Resources.FindObjectsOfTypeAll(Il2CppType.Of<dropDownOptions>());
            if (opts != null)
            {
                foreach (var o in opts)
                {
                    var dd = o?.TryCast<dropDownOptions>();
                    if (dd == null || dd.gameObject == null || !dd.gameObject.scene.IsValid()) continue;
                    dbg += "[ddPractise=" + dd.practiseModeOn + "]";
                    if (dd.practiseModeOn) practise = true;
                }
            }
        }

        // 3. Failsafe from CitlaliInstance..ctor: in Scene, CitlaliInstance gets scale < 1.0 (~0.636)
        //    if and only if Granny SMR started enabled==false, which only happens in Practice Mode.
        if (list != null)
        {
            foreach (var item in list)
            {
                var inst = item as CitlaliInstance;
                if (inst == null || IsOwnedSleeper(inst) || !inst.Alive) continue;
                if (!ScaleChecked.Contains(inst))
                {
                    float s = (float)FWorldScale.GetValue(inst);
                    ScaleChecked.Add(inst);
                    dbg += "[initScale=" + s.ToString("F3") + "]";
                    if (s > 0.01f && s < 1.0f) practise = true;
                }
            }
        }

        if (practise) cachedPracticeInScene = true;
        if (dbg.Length > 0 && dbg != lastPractiseLog)
        {
            lastPractiseLog = dbg;
            Log?.Invoke("Practice check " + dbg + " -> practise=" + practise);
        }
        return practise;
    }

    private static string Act(GameObject g)
    {
        return g == null ? "null" : (g.activeInHierarchy ? "on" : (g.activeSelf ? "selfOn" : "off"));
    }

    private static void SampleAndApplyToArrays(
        ClipData clip, float time, bool loop, float dt,
        Transform[] bones,
        Vector3[] curP, Quaternion[] curR, Vector3[] curS,
        Vector3[] tgtP, Quaternion[] tgtR, Vector3[] tgtS,
        Vector3[] fromP = null, Quaternion[] fromR = null, Vector3[] fromS = null,
        CitlaliInstance instForFade = null)
    {
        clip.Sample(time, loop, tgtP, tgtR, tgtS);

        bool fading = false;
        float smooth = 1f;
        if (instForFade != null && fromP != null && fromR != null && fromS != null)
        {
            float fd = (float)FFadeDur.GetValue(instForFade);
            if (fd > 0f)
            {
                float ft = (float)FFadeTime.GetValue(instForFade);
                if (ft < fd)
                {
                    ft += dt;
                    FFadeTime.SetValue(instForFade, ft);
                    float k = Mathf.Clamp01(ft / fd);
                    smooth = k * k * (3f - 2f * k);
                    fading = k < 1f;
                }
            }
        }

        if (fading)
        {
            int n = curP.Length;
            for (int i = 0; i < n; i++)
            {
                curP[i] = Vector3.LerpUnclamped(fromP[i], tgtP[i], smooth);
                curR[i] = Quaternion.SlerpUnclamped(fromR[i], tgtR[i], smooth);
                curS[i] = Vector3.LerpUnclamped(fromS[i], tgtS[i], smooth);
            }
        }
        else
        {
            Array.Copy(tgtP, curP, curP.Length);
            Array.Copy(tgtR, curR, curR.Length);
            Array.Copy(tgtS, curS, curS.Length);
        }

        int bLen = bones.Length;
        for (int i = 0; i < bLen; i++)
        {
            var b = bones[i];
            if (b == null) continue;
            b.localPosition = curP[i];
            b.localRotation = curR[i];
            b.localScale = curS[i];
        }
    }

    private static void SampleAndApplyInstance(CitlaliInstance inst, ClipData clip, float time, bool loop, float dt)
    {
        var bones = (Transform[])FBones.GetValue(inst);
        var curP = (Vector3[])FCur[0].GetValue(inst);
        var curR = (Quaternion[])FCur[1].GetValue(inst);
        var curS = (Vector3[])FCur[2].GetValue(inst);
        var tgtP = (Vector3[])FTgt[0].GetValue(inst);
        var tgtR = (Quaternion[])FTgt[1].GetValue(inst);
        var tgtS = (Vector3[])FTgt[2].GetValue(inst);
        var fromP = (Vector3[])FFrom[0].GetValue(inst);
        var fromR = (Quaternion[])FFrom[1].GetValue(inst);
        var fromS = (Vector3[])FFrom[2].GetValue(inst);
        if (bones == null || curP == null || tgtP == null) return;

        SampleAndApplyToArrays(clip, time, loop, dt, bones, curP, curR, curS, tgtP, tgtR, tgtS, fromP, fromR, fromS, inst);
    }

    internal static void Update()
    {
        RestorePendingCameraPoses();
        TickPickpocketCounterHit(Time.deltaTime);
        if (hitOriginPending && Time.time - hitLookStartedAt > HitLookDuration + 1f)
        {
            Log?.Invoke("[Camera] Hit camera released because the native ragdoll spawn did not arrive.");
            FinishHitCameraHold();
        }
        if (hitSessionActive && !hitOriginPending && hitController != null &&
            !hitController.playerCaught && !hitController.ragdollIsHere &&
            hitOwner != null && !hitOwner.grannyTakePlayer && FindHitGameplayCamera() != null)
        {
            hitSessionActive = false;
            hitOwner = null;
            hitController = null;
            Log?.Invoke("[Camera] Gameplay control returned; camera is ready for the next hit.");
        }
    }

    // ---- Camera: retreat from the pre-hit eye pose for 0.6s, then continue into the native physical fall. ----
    internal const float HitLookDuration = 0.6f;
    private const float HitRetreatBodyFraction = 0.3f;
    private static float hitLookStartedAt = -100f;
    private static bool hitOriginPending;
    private static bool hitSessionActive;
    private static bool hitRetreatRenderLogged;
    private static playerCaught hitOwner;
    private static FirstPersonController_Egen hitController;
    private static GameObject hitPlayer;
    private static Vector3 hitStartPosition;
    private static Vector3 hitRetreatOffset;
    private static Vector3 hitEyePosition;
    private static Quaternion hitEyeRotation;
    private static Vector3 lastGameplayPosition;
    private static Quaternion lastGameplayRotation;
    private static int lastGameplayFrame = -100;
    private static int lastGameplayScene = int.MinValue;
    private static GameObject hitCitlaliRoot;
    private static float nextFaceResolveAt;
    private sealed class RenderCameraPose
    {
        internal Camera Camera;
        internal Vector3 LocalPosition;
        internal Quaternion LocalRotation;
        internal float FieldOfView;
    }
    private static readonly Dictionary<int, RenderCameraPose> PendingCameraPoses = new Dictionary<int, RenderCameraPose>();

    internal static void BeginHitCameraLook(playerCaught owner)
    {
        if (SceneManager.GetActiveScene().name != "Scene") return;
        if (hitSessionActive || owner == null || owner.player == null) return;
        var controller = owner.player.GetComponent<FirstPersonController_Egen>();
        if (controller == null || controller.playerCaught || controller.ragdollIsHere) return;
        RestorePendingCameraPoses();
        Camera camera = FindHitGameplayCamera();
        if (camera == null) return;

        hitPlayer = owner.player;
        hitOwner = owner;
        hitController = controller;
        bool haveRecentGameplayPose = lastGameplayScene == SceneManager.GetActiveScene().handle && Time.frameCount - lastGameplayFrame <= 2;
        hitStartPosition = haveRecentGameplayPose ? lastGameplayPosition : camera.transform.position;
        hitEyeRotation = haveRecentGameplayPose ? lastGameplayRotation : camera.transform.rotation;
        hitEyePosition = hitStartPosition;
        hitLookStartedAt = Time.time;
        hitFaceTarget = null;
        hitFaceRenderer = null;
        nextFaceResolveAt = 0f;
        FindCitlaliFaceTarget();
        Vector3 away = hitStartPosition - GetCitlaliFacePosition();
        away.y = 0f;
        if (away.sqrMagnitude < 0.001f) away = -(hitEyeRotation * Vector3.forward);
        away.y = 0f;
        float distance = GetCitlaliBodyHeight() * HitRetreatBodyFraction;
        // Granny's IL2CPP build stripped SphereCastAll. RaycastAll has a native body.
        // Include a small clearance so the retreat stops in front of a wall.
        foreach (var obstruction in Physics.RaycastAll(hitStartPosition, away.normalized, distance + 0.12f, -1, QueryTriggerInteraction.Ignore))
        {
            Transform obstacle = obstruction.collider == null ? null : obstruction.collider.transform;
            if (obstacle == null || obstacle.IsChildOf(hitPlayer.transform)) continue;
            if (hitCitlaliRoot != null && obstacle.IsChildOf(hitCitlaliRoot.transform)) continue;
            distance = Mathf.Min(distance, Mathf.Max(0f, obstruction.distance - 0.22f));
        }
        hitRetreatOffset = away.normalized * distance;
        UpdateHitCameraPose();
        // Commit only after all pose and obstruction queries have succeeded.
        hitSessionActive = true;
        hitOriginPending = true;
        hitRetreatRenderLogged = false;
        // Drop any custom held items (wine cup, TV remote, kitchen knife, cooking item) right when knocked out!
        MiSideWineCup.ForceDropOnPlayerKo();
        MiSideLivingRoomTV.ForceDropOnPlayerKo();
        MiSideCooking.ForceDropOnPlayerKo();
        MiSideEnvironment.ForceDropKitchenKnifeOnKo();
        Log?.Invoke("[Camera] Started one hit session at pre-hit eye " + hitStartPosition + "; crouched=" + controller.playerCrouch + "; retreat=" + distance.ToString("F2") + " over " + HitLookDuration.ToString("F1") + "s.");
    }

    private static Camera FindHitGameplayCamera()
    {
        var main = Camera.main;
        if (IsHitGameplayCamera(main)) return main;
        Camera best = null;
        foreach (var camera in Camera.allCameras)
        {
            if (!IsHitGameplayCamera(camera)) continue;
            if (best == null || camera.depth > best.depth) best = camera;
        }
        return best;
    }

    private static bool IsHitGameplayCamera(Camera cam)
    {
        return cam != null && cam.enabled && cam.gameObject.activeInHierarchy &&
            cam.name.Equals("Camera", StringComparison.Ordinal);
    }

    private static Transform hitFaceTarget;
    private static SkinnedMeshRenderer hitFaceRenderer;

    private static void FindCitlaliFaceTarget()
    {
        if (manager == null) manager = FindManager();
        var list = Instances;
        if (list == null) return;

        for (int i = 0; i < list.Count; i++)
        {
            var inst = list[i] as CitlaliInstance;
            if (inst == null) continue;
            var root = FRoot.GetValue(inst) as GameObject;
            if (root == null || !root.activeInHierarchy) continue;
            hitCitlaliRoot = root;

            try
            {
                var pending = new List<Transform> { root.transform };
                Transform bestHead = null;
                int bestScore = 0;
                for (int p = 0; p < pending.Count; p++)
                {
                    var t = pending[p];
                    if (t == null) continue;
                    string name = t.name.ToLowerInvariant();
                    if (name.Contains("head") && !name.Contains("hair") && !name.Contains("headwear") && !name.Contains("headset"))
                    {
                        int score = name == "head" ? 100 : (name.EndsWith(":head") || name.EndsWith("_head") || name.EndsWith(" head") ? 90 : 50);
                        if (score > bestScore) { bestHead = t; bestScore = score; }
                    }
                    for (int child = 0; child < t.childCount; child++) pending.Add(t.GetChild(child));
                }
                if (bestHead != null) { hitFaceTarget = bestHead; return; }

                var renderers = root.GetComponentsInChildren<SkinnedMeshRenderer>(true);
                if (renderers != null)
                {
                    for (int r = 0; r < renderers.Length; r++)
                    {
                        var renderer = renderers[r];
                        if (renderer == null) continue;
                        string name = renderer.name.ToLowerInvariant();
                        if (name.Contains("face")) { hitFaceRenderer = renderer; return; }
                    }
                    if (renderers.Length > 0) hitFaceRenderer = renderers[0];
                }
            }
            catch (Exception exception)
            {
                Log?.Invoke("[Camera] Could not resolve Citlali face target: " + exception.Message);
            }
            if (hitFaceRenderer != null) return;
        }
    }

    private static Vector3 GetCitlaliFacePosition()
    {
        if (hitFaceTarget != null) return hitFaceTarget.position;
        if (hitFaceRenderer != null) return hitFaceRenderer.bounds.center;
        return Vector3.zero;
    }

    private static float GetCitlaliBodyHeight()
    {
        if (hitCitlaliRoot != null)
        {
            foreach (var renderer in hitCitlaliRoot.GetComponentsInChildren<SkinnedMeshRenderer>(true))
            {
                if (renderer != null && renderer.name.Equals("Body", StringComparison.OrdinalIgnoreCase) && renderer.bounds.size.y > 0.1f)
                    return renderer.bounds.size.y;
            }
        }
        return Mathf.Max(1f, cachedSceneGameplayScale * 1.5f);
    }

    internal static Vector3 CalculateHitRetreatPosition(Vector3 start, Vector3 offset, float elapsed)
    {
        float progress = Mathf.Clamp01(elapsed / HitLookDuration);
        float eased = progress * progress * (3f - 2f * progress);
        return start + offset * eased;
    }

    // Citlali hit camera zoom curve (Ease-In-Out):
    //   0.0s -> 0.3s: smooth zoom 100% -> 150%
    //   0.3s -> 0.5s: hold at 150%
    //   0.5s -> 0.6s: smooth zoom 150% -> 100%
    internal static float CalculateHitZoomFactor(float elapsed)
    {
        if (elapsed <= 0f || elapsed >= HitLookDuration) return 1.0f;
        if (elapsed < 0.3f)
        {
            float u = Mathf.Clamp01(elapsed / 0.3f);
            float ease = 0.5f - 0.5f * Mathf.Cos(u * Mathf.PI);
            return Mathf.Lerp(1.0f, 1.5f, ease);
        }
        if (elapsed <= 0.5f)
            return 1.5f;
        float uOut = Mathf.Clamp01((elapsed - 0.5f) / 0.1f);
        float easeOut = 0.5f - 0.5f * Mathf.Cos(uOut * Mathf.PI);
        return Mathf.Lerp(1.5f, 1.0f, easeOut);
    }

    private static void UpdateHitCameraPose()
    {
        hitEyePosition = CalculateHitRetreatPosition(hitStartPosition, hitRetreatOffset, Time.time - hitLookStartedAt);
        if (hitFaceTarget == null && hitFaceRenderer == null) return;
        Vector3 direction = GetCitlaliFacePosition() - hitEyePosition;
        if (direction.sqrMagnitude > 0.01f && Mathf.Abs(Vector3.Dot(direction.normalized, Vector3.up)) < 0.999f)
            hitEyeRotation = Quaternion.LookRotation(direction.normalized, Vector3.up);
    }

    internal static bool IsHitCameraActive { get { return hitOriginPending; } }

    internal static void BeforeCameraRender(Camera cam)
    {
        if (!hitOriginPending) return;
        if (SceneManager.GetActiveScene().name != "Scene")
        {
            ReleaseHitCameraLook();
            return;
        }
        if (!IsHitGameplayCamera(cam)) return;
        if (hitFaceTarget == null && hitFaceRenderer == null && Time.time >= nextFaceResolveAt)
        {
            nextFaceResolveAt = Time.time + 0.1f;
            FindCitlaliFaceTarget();
        }
        int id = cam.GetInstanceID();
        if (!PendingCameraPoses.ContainsKey(id))
        {
            PendingCameraPoses[id] = new RenderCameraPose
            {
                Camera = cam,
                LocalPosition = cam.transform.localPosition,
                LocalRotation = cam.transform.localRotation,
                FieldOfView = SpeedrunUtilities.DefaultFov
            };
        }

        float elapsed = Time.time - hitLookStartedAt;
        if (elapsed <= HitLookDuration) UpdateHitCameraPose();
        // Keep the last held pose until the coroutine resumes and spawns its ragdoll.
        // WaitForSeconds resumes on a frame boundary, which can be just after the hold duration.
        cam.transform.position = hitEyePosition;
        cam.transform.rotation = hitEyeRotation;
        float hitZoom = CalculateHitZoomFactor(elapsed);
        float defFov = SpeedrunUtilities.DefaultFov;
        cam.fieldOfView = 2f * Mathf.Atan(Mathf.Tan(defFov * 0.5f * Mathf.Deg2Rad) / hitZoom) * Mathf.Rad2Deg;
        if (!hitRetreatRenderLogged && elapsed >= HitLookDuration * 0.5f)
        {
            hitRetreatRenderLogged = true;
            Log?.Invoke("[Camera] Rendering retreat from " + hitStartPosition + " to " + cam.transform.position + "; travelled=" + Vector3.Distance(hitStartPosition, cam.transform.position).ToString("F2") + "; eyeY=" + cam.transform.position.y.ToString("F2") + "; zoom=" + (hitZoom * 100f).ToString("F0") + "%.");
        }
    }

    internal static void AfterCameraRender(Camera cam)
    {
        if (cam == null) return;
        if (!hitSessionActive && IsHitGameplayCamera(cam) && SceneManager.GetActiveScene().name == "Scene")
        {
            lastGameplayPosition = cam.transform.position;
            lastGameplayRotation = cam.transform.rotation;
            lastGameplayFrame = Time.frameCount;
            lastGameplayScene = SceneManager.GetActiveScene().handle;
        }
        int id = cam.GetInstanceID();
        if (!PendingCameraPoses.TryGetValue(id, out var saved)) return;
        cam.transform.localPosition = saved.LocalPosition;
        cam.transform.localRotation = saved.LocalRotation;
        cam.fieldOfView = saved.FieldOfView;
        PendingCameraPoses.Remove(id);
    }

    private static void RestorePendingCameraPoses()
    {
        foreach (var saved in PendingCameraPoses.Values)
        {
            if (saved.Camera == null) continue;
            saved.Camera.transform.localPosition = saved.LocalPosition;
            saved.Camera.transform.localRotation = saved.LocalRotation;
            saved.Camera.fieldOfView = saved.FieldOfView;
        }
        PendingCameraPoses.Clear();
    }

    internal sealed class RagdollSpawnState
    {
        internal Transform SpawnPoint;
        internal Vector3 LocalPosition;
        internal Quaternion LocalRotation;
        internal Vector3 EyePosition;
        internal Quaternion EyeRotation;
        internal readonly HashSet<int> ExistingCameras = new HashSet<int>();
        internal bool Restored;
    }

    internal static void CalculateRagdollSpawnPose(Transform prefabRoot, Transform prefabEye, Vector3 eyePosition, Quaternion eyeRotation, out Vector3 spawnPosition, out Quaternion spawnRotation)
    {
        Quaternion inverseRootRotation = Quaternion.Inverse(prefabRoot.rotation);
        Vector3 eyeOffset = inverseRootRotation * (prefabEye.position - prefabRoot.position);
        Quaternion eyeRotationInRoot = inverseRootRotation * prefabEye.rotation;
        Vector3 nativeForward = eyeRotationInRoot * Vector3.forward;
        Vector3 desiredForward = eyeRotation * Vector3.forward;
        nativeForward.y = desiredForward.y = 0f;
        if (nativeForward.sqrMagnitude < 0.001f) nativeForward = Vector3.forward;
        if (desiredForward.sqrMagnitude < 0.001f) desiredForward = Vector3.forward;
        // Keep physics colliders upright. The cloned eye receives the held pitch/roll separately.
        spawnRotation = Quaternion.LookRotation(desiredForward.normalized, Vector3.up) * Quaternion.Inverse(Quaternion.LookRotation(nativeForward.normalized, Vector3.up));
        spawnPosition = eyePosition - spawnRotation * eyeOffset;
    }

    internal static RagdollSpawnState PrepareRagdollSpawn(FirstPersonController_Egen controller)
    {
        if (!hitOriginPending || controller == null || controller.gameObject != hitPlayer) return null;
        if (controller.ragdollIsHere || controller.playerRagdoll == null || controller.playerRagdollSP == null)
        {
            FinishHitCameraHold();
            return null;
        }

        Transform prefabRoot = controller.playerRagdoll;
        Camera prefabCamera = null;
        foreach (var camera in prefabRoot.GetComponentsInChildren<Camera>(true))
        {
            if (prefabCamera == null || camera.name == "PlayerEyes") prefabCamera = camera;
            if (camera.name == "PlayerEyes") break;
        }
        if (prefabCamera == null)
        {
            Log?.Invoke("[Camera] Native ragdoll camera was not found; returning camera control to the game.");
            FinishHitCameraHold();
            return null;
        }

        Transform spawnPoint = controller.playerRagdollSP.transform;
        var saved = new RagdollSpawnState
        {
            SpawnPoint = spawnPoint,
            LocalPosition = spawnPoint.localPosition,
            LocalRotation = spawnPoint.localRotation
        };
        UpdateHitCameraPose();
        saved.EyePosition = hitEyePosition;
        saved.EyeRotation = hitEyeRotation;
        foreach (var camera in Camera.allCameras) saved.ExistingCameras.Add(camera.GetInstanceID());
        CalculateRagdollSpawnPose(prefabRoot, prefabCamera.transform, hitEyePosition, hitEyeRotation, out Vector3 position, out Quaternion rotation);
        try
        {
            spawnPoint.position = position;
            spawnPoint.rotation = rotation;
            Log?.Invoke("[Camera] Upright falling rig starts at retreat endpoint " + hitEyePosition + ".");
            return saved;
        }
        catch
        {
            RestoreRagdollSpawn(saved);
            throw;
        }
    }

    internal static void CompleteRagdollSpawn(RagdollSpawnState saved)
    {
        if (saved == null) return;
        try
        {
            foreach (var camera in Camera.allCameras)
            {
                if (camera.name != "PlayerEyes" || saved.ExistingCameras.Contains(camera.GetInstanceID())) continue;
                camera.transform.rotation = saved.EyeRotation;
                Log?.Invoke("[Camera] New PlayerEyes starts from final tracked rotation; eye position error=" + Vector3.Distance(camera.transform.position, saved.EyePosition).ToString("F4") + ".");
                break;
            }
        }
        finally { RestoreRagdollSpawn(saved); }
    }

    internal static void RestoreRagdollSpawn(RagdollSpawnState saved)
    {
        if (saved == null || saved.Restored) return;
        saved.Restored = true;
        if (saved.SpawnPoint != null)
        {
            saved.SpawnPoint.localPosition = saved.LocalPosition;
            saved.SpawnPoint.localRotation = saved.LocalRotation;
        }
        FinishHitCameraHold();
    }

    private static void FinishHitCameraHold()
    {
        RestorePendingCameraPoses();
        hitOriginPending = false;
        hitLookStartedAt = -100f;
        hitFaceTarget = null;
        hitFaceRenderer = null;
        hitCitlaliRoot = null;
    }

    internal static void ReleaseHitCameraLook()
    {
        FinishHitCameraHold();
        hitSessionActive = false;
        hitPlayer = null;
        hitOwner = null;
        hitController = null;
        lastGameplayFrame = -100;
        lastGameplayScene = int.MinValue;
    }

    internal static GameObject SpawnGoodEndingCitlali(
        Vector3 worldPos, Quaternion worldRot, float actorWorldScale, string clipFileName,
        out Transform[] outBones, out ClipData outClip, out SkinnedMeshRenderer outFaceSmr)
    {
        outBones = null;
        outClip = null;
        outFaceSmr = null;

        if (manager == null) manager = FindManager();
        if (manager == null) return null;
        var model = FModel.GetValue(manager) as ModelData;
        var textures = FTextures.GetValue(manager) as Texture2D[];
        if (model == null || textures == null) return null;

        string clipPath = Path.Combine(Dir, clipFileName);
        if (File.Exists(clipPath) && MLoadClip != null)
        {
            try { outClip = MLoadClip.Invoke(null, new object[] { clipPath, model }) as ClipData; }
            catch (Exception ex) { Log?.Invoke("[GoodEnding] Failed loading clip " + clipPath + ": " + ex.Message); }
        }

        var anchor = new GameObject("MiSide_GoodEnding_CitlaliAnchor");
        anchor.transform.position = worldPos;
        anchor.transform.rotation = worldRot;
        anchor.transform.localScale = Vector3.one;

        var inst = new CitlaliInstance(anchor.transform, model, textures);
        FWorldScale.SetValue(inst, actorWorldScale);

        var root = (GameObject)FRoot.GetValue(inst);
        if (root != null)
        {
            root.transform.SetParent(anchor.transform, false);
            root.transform.localPosition = Vector3.zero;
            root.transform.localRotation = Quaternion.identity;
            root.transform.localScale = Vector3.one * actorWorldScale;

            // Hide bat/wine-bottle weapon & unused EyeStar overlay on Good Ending actor, keep Pupil crisp!
            var wep = root.transform.Find("Weapon");
            if (wep != null) wep.gameObject.SetActive(false);
            var eyeStar = root.transform.Find("EyeStar");
            if (eyeStar != null) eyeStar.gameObject.SetActive(false);

            if (QualitySettings.skinWeights != SkinWeights.FourBones)
                QualitySettings.skinWeights = SkinWeights.FourBones;
            foreach (var smr in root.GetComponentsInChildren<SkinnedMeshRenderer>(true))
                if (smr != null) smr.quality = SkinQuality.Bone4;

            var faceT = root.transform.Find("Face");
            if (faceT != null)
                outFaceSmr = faceT.GetComponent<SkinnedMeshRenderer>();
        }

        outBones = (Transform[])FBones.GetValue(inst);
        if (outBones != null)
        {
            // Reparent ORG-eye.L / ORG-eye.R directly onto DEF-spine.006 (Face bone!) so non-uniform
            // Rigify ORG-spine.005 vs DEF-spine.005 squash/stretch NEVER drifts Citlali's Pupil
            // inward behind her Face mesh during the Good Ending animation!
            Transform defHead = null, orgEyeL = null, orgEyeR = null;
            for (int bi = 0; bi < outBones.Length; bi++)
            {
                var b = outBones[bi];
                if (b == null) continue;
                if (b.name == "DEF-spine.006") defHead = b;
                else if (b.name == "ORG-eye.L") orgEyeL = b;
                else if (b.name == "ORG-eye.R") orgEyeR = b;
            }
            if (defHead != null)
            {
                if (orgEyeL != null) orgEyeL.SetParent(defHead, false);
                if (orgEyeR != null) orgEyeR.SetParent(defHead, false);
            }
        }
        if (outBones != null && outClip != null)
            ApplyGoodEndingCitlaliPose(outClip, outBones, 0f);

        return anchor;
    }

    internal static void ApplyGoodEndingCitlaliPose(ClipData clip, Transform[] bones, float timeSec)
    {
        if (clip == null || bones == null || bones.Length == 0) return;
        int n = bones.Length;
        var curP = new Vector3[n];
        var curR = new Quaternion[n];
        var curS = new Vector3[n];
        var tgtP = new Vector3[n];
        var tgtR = new Quaternion[n];
        var tgtS = new Vector3[n];
        for (int i = 0; i < n; i++) curS[i] = tgtS[i] = Vector3.one;
        SampleAndApplyToArrays(clip, timeSec, false, 0f, bones, curP, curR, curS, tgtP, tgtR, tgtS);

        // Give +EyeBoneA02.L / +EyeBoneA02.R a tiny +1.7mm outward radial clearance along the eyeball axis
        // (combined with ORG-eye.L/R reparented onto DEF-spine.006) so Citlali's pupils stay crisp and
        // never recess behind her Face sclera during Good Ending facial expressions.
        for (int i = 0; i < n; i++)
        {
            var b = bones[i];
            if (b != null && (b.name == "+EyeBoneA02.L" || b.name == "+EyeBoneA02.R"))
                b.localPosition = curP[i] * 1.05f;
        }
    }

    internal static void SetGameplayCitlaliVisibleForCutscene(bool visible)
    {
        if (manager == null) manager = FindManager();
        var list = Instances;
        if (list == null) return;
        for (int i = 0; i < list.Count; i++)
        {
            var inst = list[i] as CitlaliInstance;
            if (inst == null) continue;
            var root = (GameObject)FRoot.GetValue(inst);
            if (root != null) root.SetActive(visible);
        }
        if (!visible)
            CitlaliLaPeace.DestroyRig();
    }

    internal static void LateUpdate()
    {
        LateUpdateCore();
    }

    private static void LateUpdateCore()
    {
        var scene = SceneManager.GetActiveScene();
        if (scene.handle != sceneHandle)
        {
            Reset();
            sceneHandle = scene.handle;
        }
        if (scene.name != "Scene" && scene.name != "Menu") return;

        EnsureFreshClips();

        if (manager == null)
        {
            if (Time.unscaledTime < nextSlow) return;
            nextSlow = Time.unscaledTime + 0.5f;
            manager = FindManager();
            if (manager == null) return;
        }

        var list = Instances;
        if (list == null) return;

        float dt = Time.deltaTime;
        var hitClip = CitlaliManager.Clip("Granny_Hit");
        var idleClip = CitlaliManager.Clip("Granny_idle");
        var walkClip = CitlaliManager.Clip("Granny_Walk");
        var sleepClip = CitlaliManager.Clip("Granny_Sleep");

        if (scene.name == "Menu")
        {
            // Keep Menu Citlali cleanly refreshed with any updated Granny_idle + natural periodic blinking!
            if (idleClip != null)
            {
                foreach (var item in list)
                {
                    var inst = item as CitlaliInstance;
                    if (inst == null || !inst.Alive) continue;
                    if ((int)FState.GetValue(inst) == 0 && !ReferenceEquals(FClip.GetValue(inst), idleClip))
                        FClip.SetValue(inst, idleClip);
                }
            }
            CitlaliLaPeace.UpdateGameplayCitlaliFaceAndBlink(list, false, dt);
            return;
        }

        float gameplayScale = GetGameplayWorldScale(list);
        bool practise = DetectPracticeMode(list);

        if (practise)
        {
            if (koRig != null) DestroySleeperRig(ref koRig);
            if (practiceRig != null) DestroySleeperRig(ref practiceRig);
            koActive = false;
            HideGameplayCitlaliForPractice(list);
            CitlaliLaPeace.Tick(gameplayScale, dt);
            UpdateCitlaliPadlockCode(true, list);
            return;
        }

        // Not Practice mode: ensure La Peace companion & practice sleeper are destroyed and normal Citlali is active (unless knocked out).
        if (practiceRig != null) DestroySleeperRig(ref practiceRig);
        CitlaliLaPeace.DestroyRig();
        foreach (var h in HiddenForPractise)
        {
            if (h == null) continue;
            var r = (GameObject)FRoot.GetValue(h);
            if (r != null && !r.activeSelf) r.SetActive(true);
        }
        HiddenForPractise.Clear();

        UpdateKnockoutSleep(list, gameplayScale, sleepClip, dt);
        if (!koActive)
        {
            DriveGameplayClips(list, gameplayScale, hitClip, idleClip, walkClip, dt);
            bool isEasyMode = PlayerPrefs.GetInt("DiffData", 0) == 1;
            CitlaliLaPeace.UpdateGameplayCitlaliFaceAndBlink(list, isEasyMode, dt);
        }
        UpdateCitlaliPadlockCode(false, list);
    }

    private static bool IsOwnedSleeper(CitlaliInstance inst)
    {
        return (practiceRig != null && ReferenceEquals(inst, practiceRig.Instance)) ||
               (koRig != null && ReferenceEquals(inst, koRig.Instance)) ||
               CitlaliLaPeace.IsOwned(inst);
    }

    private static void HideGameplayCitlaliForPractice(IList list)
    {
        foreach (var item in list)
        {
            var inst = item as CitlaliInstance;
            if (inst == null || IsOwnedSleeper(inst) || !inst.Alive) continue;

            var r = (GameObject)FRoot.GetValue(inst);
            if (r != null && r.activeSelf)
            {
                r.SetActive(false);
                if (!HiddenForPractise.Contains(inst)) HiddenForPractise.Add(inst);
            }

            // Ensure Granny's own mesh stays disabled and deactivate wandering AI Granny in Practice mode.
            var ai = FAiGranny.GetValue(inst) as EnemyAIGranny;
            if (ai != null)
            {
                var grannyObj = ai.transform.Find("GrannyTest6/Granny");
                var smr = grannyObj == null ? null : grannyObj.GetComponent<SkinnedMeshRenderer>();
                if (smr != null && smr.enabled) smr.enabled = false;
                if (ai.gameObject != null && ai.gameObject.activeSelf)
                {
                    ai.gameObject.SetActive(false);
                    Log?.Invoke("Practice mode: deactivated wandering AI Granny (" + ai.gameObject.name + ")");
                }
            }
        }
    }

    internal static string ReadStr(BinaryReader r) { int n = r.ReadInt32(); return System.Text.Encoding.UTF8.GetString(r.ReadBytes(n)); }

    private static void BuildGhostPillow(CitlaliInstance inst, Transform root, ModelData model)
    {
        try
        {
            string path = Path.Combine(Dir, "citlali_ghost.bin");
            if (!File.Exists(path)) { Log?.Invoke("citlali_ghost.bin missing - no pillow"); return; }
            var open = typeof(ModelData).GetMethod("Open", BF);
            var build = typeof(CitlaliInstance).GetMethod("BuildMesh", BF);
            if (open == null || build == null) { Log?.Invoke("pillow: ModelData.Open/BuildMesh not found"); return; }
            var meshes = new List<MeshData>();
            Texture2D tex;
            using (var r = (BinaryReader)open.Invoke(null, new object[] { path }))
            {
                if (System.Text.Encoding.ASCII.GetString(r.ReadBytes(4)) != "CGHO") { Log?.Invoke("pillow: bad magic"); return; }
                int count = r.ReadInt32();
                for (int m = 0; m < count; m++)
                {
                    var md = new MeshData { Name = ReadStr(r) };
                    int vc = r.ReadInt32();
                    md.Pos = new Vector3[vc]; md.Nor = new Vector3[vc]; md.Uv = new Vector2[vc];
                    for (int i = 0; i < vc; i++) md.Pos[i] = new Vector3(r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
                    for (int i = 0; i < vc; i++) md.Nor[i] = new Vector3(r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
                    for (int i = 0; i < vc; i++) md.Uv[i] = new Vector2(r.ReadSingle(), r.ReadSingle());
                    int nb = r.ReadInt32();
                    var map = new int[nb];
                    for (int i = 0; i < nb; i++)
                    {
                        string bn = ReadStr(r);
                        if (!model.BoneIndex.TryGetValue(bn, out map[i])) { Log?.Invoke("pillow: bone missing in model: " + bn); map[i] = 0; }
                    }
                    md.BoneIdx = new int[vc * 4]; md.Weights = new float[vc * 4];
                    for (int i = 0; i < vc * 4; i++) md.BoneIdx[i] = map[r.ReadInt32()];
                    for (int i = 0; i < vc * 4; i++) md.Weights[i] = r.ReadSingle();
                    md.Subs = new List<SubMeshData>();
                    int sc = r.ReadInt32();
                    for (int s = 0; s < sc; s++)
                    {
                        int ic = r.ReadInt32(); var idx = new int[ic];
                        for (int i = 0; i < ic; i++) idx[i] = r.ReadInt32();
                        md.Subs.Add(new SubMeshData { Mat = 0, Indices = idx });
                    }
                    meshes.Add(md);
                }
                int tw = r.ReadInt32(), th = r.ReadInt32();
                var rgba = r.ReadBytes(tw * th * 4);
                tex = new Texture2D(tw, th, TextureFormat.RGBA32, false);
                tex.LoadRawTextureData((Il2CppStructArray<byte>)rgba);
                tex.Apply(false, false);
                tex.name = "Citlali_GhostPillowTex";
            }
            var shader = Shader.Find("Standard") ?? Shader.Find("Unlit/Texture");
            var mat = new Material(shader) { name = "Citlali_GhostCloth" };
            mat.SetTexture("_MainTex", tex);
            var bones = (Transform[])FBones.GetValue(inst);
            var boneArr = new Il2CppReferenceArray<Transform>(bones);
            foreach (var md in meshes)
                build.Invoke(inst, new object[] { md, root, boneArr, new Material[] { mat } });
            Log?.Invoke("Practice mode: pillow built (" + meshes.Count + " meshes)");
        }
        catch (Exception ex)
        {
            Log?.Invoke("pillow build failed: " + ex);
        }
    }

    private static void ApplySleeperKneeGeometry(Transform root)
    {
        var body = root.Find("Body");
        var renderer = body == null ? null : body.GetComponent<SkinnedMeshRenderer>();
        if (renderer == null || renderer.sharedMesh == null)
            throw new InvalidOperationException("Sleeper body mesh was not found for knee geometry correction.");
        var mesh = renderer.sharedMesh;
        var vertices = mesh.vertices;
        var normals = mesh.normals;
        string path = Path.Combine(Dir, "citlali_sleep_body.bin");
        using (var reader = new BinaryReader(File.OpenRead(path)))
        {
            if (System.Text.Encoding.ASCII.GetString(reader.ReadBytes(4)) != "CSPV" || reader.ReadInt32() != 1)
                throw new InvalidDataException("Invalid sleeper knee geometry patch.");
            int vertexCount = reader.ReadInt32(), patchCount = reader.ReadInt32();
            if (vertexCount != mesh.vertexCount || patchCount < 0 || patchCount > vertexCount || normals.Length != vertexCount)
                throw new InvalidDataException("Sleeper knee geometry patch does not match the body mesh.");
            for (int i = 0; i < patchCount; i++)
            {
                int vertex = reader.ReadInt32();
                if (vertex < 0 || vertex >= vertexCount) throw new InvalidDataException("Sleeper knee vertex out of range.");
                vertices[vertex] = new Vector3(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle());
                normals[vertex] = new Vector3(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle());
            }
            mesh.vertices = vertices;
            mesh.normals = normals;
            mesh.RecalculateBounds();
            Log?.Invoke("Practice sleeper: smoothed knee contour geometry on " + patchCount + " body vertices.");
        }
    }

    private static void ApplySleeperKneeOutline(Transform root)
    {
        var body = root.Find("Body");
        var renderer = body == null ? null : body.GetComponent<SkinnedMeshRenderer>();
        if (renderer == null || renderer.sharedMesh == null)
            throw new InvalidOperationException("Sleeper body mesh was not found for knee outline correction.");
        var mesh = renderer.sharedMesh;
        var colors = mesh.colors;
        string path = Path.Combine(Dir, "citlali_sleep_knees.bin");
        using (var reader = new BinaryReader(File.OpenRead(path)))
        {
            if (System.Text.Encoding.ASCII.GetString(reader.ReadBytes(4)) != "CSKO" || reader.ReadInt32() != 1)
                throw new InvalidDataException("Invalid sleeper knee outline patch.");
            int vertexCount = reader.ReadInt32(), patchCount = reader.ReadInt32();
            if (vertexCount != mesh.vertexCount || patchCount < 0 || patchCount > vertexCount || colors.Length != vertexCount)
                throw new InvalidDataException("Sleeper knee patch does not match the body mesh.");
            for (int i = 0; i < vertexCount; i++)
            {
                Color color = colors[i];
                color.b = 0f;
                colors[i] = color;
            }
            for (int i = 0; i < patchCount; i++)
            {
                int vertex = reader.ReadInt32();
                if (vertex < 0 || vertex >= vertexCount) throw new InvalidDataException("Sleeper knee vertex out of range.");
                float width = reader.ReadSingle();
                if (float.IsNaN(width) || width < 0f || width > 1f) throw new InvalidDataException("Invalid knee outline width.");
                Color color = colors[vertex];
                // Native RealToon uses blue as the amount of outline suppression.
                color.b = 1f - width;
                colors[vertex] = color;
            }
            mesh.colors = colors;
            Log?.Invoke("Practice sleeper: softened knee outline on " + patchCount + " body vertices.");
        }
    }

    internal static Transform FindPocketBone(Transform[] bones, ModelData model)
    {
        if (bones == null) return null;
        if (model != null && model.BoneIndex != null &&
            model.BoneIndex.TryGetValue("Bone_DressA03_L", out int idx) && idx >= 0 && idx < bones.Length)
            return bones[idx];
        for (int i = 0; i < bones.Length; i++)
            if (bones[i] != null && bones[i].name == "Bone_DressA03_L") return bones[i];
        return null;
    }

    private static SleeperRig BuildSleeperRig(Vector3 pos, Quaternion rot, float ws, ClipData sleepClip, bool pushable, string anchorName)
    {
        LoadSleepLayout();
        LoadSleepFace();
        var model = FModel.GetValue(null) as ModelData;
        var textures = FTextures.GetValue(null) as Texture2D[];
        if (model == null || textures == null) return null;

        var rig = new SleeperRig
        {
            FixedPos = pos,
            FixedRot = rot,
            Scale = ws,
            Time = 0f
        };

        rig.Anchor = new GameObject(anchorName);
        rig.Anchor.transform.position = pos;
        rig.Anchor.transform.rotation = rot;

        // Compact upright CapsuleCollider on Layer 8 (Player):
        //  - Verified in Unity PhysicsManager: Layer 8 collides physically with Player (Layer 8), Default (Layer 0),
        //    doors, walls, floors & stairs -> Player still collides with & pushes knocked-out Citlali normally!
        //  - Verified in PickUp (layerMask = 0x100): PickUp's raycast IGNORES Layer 8, so it NEVER blocks grabbing
        //    the Padlock Code tucked into Citlali's left pocket!
        //  - Compact radius (0.72u knocked-out / 0.78u practice) + hemispherical bottom glides smoothly down stairs
        //    and through doorways without ever wedging!
        Vector3 loLocal = sleepLayoutMin * ws;
        Vector3 hiLocal = sleepLayoutMax * ws;
        float capRadius = pushable ? 0.72f : 0.78f;
        float capYBot = loLocal.y;
        float capHeight = Mathf.Max(capRadius * 2f + 0.2f, pushable ? 2.05f : 2.15f);
        Vector3 capCenter = new Vector3((loLocal.x + hiLocal.x) * 0.5f, capYBot + capHeight * 0.5f, (loLocal.z + hiLocal.z) * 0.5f);

        var hitboxGo = new GameObject("GrannySleepCapsuleHitbox") { layer = 8 };
        hitboxGo.transform.SetParent(rig.Anchor.transform, false);
        hitboxGo.transform.localPosition = Vector3.zero;
        hitboxGo.transform.localRotation = Quaternion.identity;
        hitboxGo.transform.localScale = Vector3.one;
        var cc = hitboxGo.AddComponent<CapsuleCollider>();
        cc.direction = 1; // Y-axis upright capsule
        cc.center = capCenter;
        cc.radius = capRadius;
        cc.height = capHeight;
        cc.isTrigger = false;

        if (pushable)
        {
            var rb = rig.Anchor.AddComponent<Rigidbody>();
            rb.mass = 1.6f;
            rb.drag = 2.8f;
            rb.angularDrag = 3.5f;
            rb.useGravity = true;
            rb.isKinematic = false;
            rb.constraints = RigidbodyConstraints.FreezeRotationX | RigidbodyConstraints.FreezeRotationZ;
            rb.interpolation = RigidbodyInterpolation.Interpolate;
            rb.collisionDetectionMode = CollisionDetectionMode.ContinuousDynamic;
            rig.Rigidbody = rb;
        }
        rig.BodyCollider = cc;

        // Construct CitlaliInstance WITHOUT adding it to CitlaliManager.instances so Tick()/ApplyPlacement()
        // never overwrite Granny_Sleep or snap her to the floor.
        rig.Instance = new CitlaliInstance(rig.Anchor.transform, model, textures);
        FWorldScale.SetValue(rig.Instance, ws);

        var sleeperRoot = (GameObject)FRoot.GetValue(rig.Instance);
        if (sleeperRoot != null)
        {
            sleeperRoot.transform.SetParent(rig.Anchor.transform, false);
            sleeperRoot.transform.localPosition = Vector3.zero;
            sleeperRoot.transform.localRotation = Quaternion.identity;

            // Hide the wine bottle and open-eye pupils/eyestar while sleeping.
            foreach (var childName in new[] { "Weapon", "Pupil", "EyeStar" })
            {
                var child = sleeperRoot.transform.Find(childName);
                if (child != null) child.gameObject.SetActive(false);
            }

            if (QualitySettings.skinWeights != SkinWeights.FourBones)
                QualitySettings.skinWeights = SkinWeights.FourBones;
            sleeperRoot.transform.localScale = Vector3.one;
            BuildGhostPillow(rig.Instance, sleeperRoot.transform, model);
            sleeperRoot.transform.localScale = Vector3.one * ws;
            foreach (var smr in sleeperRoot.GetComponentsInChildren<SkinnedMeshRenderer>(true))
                if (smr != null) smr.quality = SkinQuality.Bone4;
            ApplySleeperKneeGeometry(sleeperRoot.transform);
            ApplySleeperKneeOutline(sleeperRoot.transform);

            if (sleepFacePos != null)
            {
                var faceT = sleeperRoot.transform.Find("Face");
                var faceSmr = faceT == null ? null : faceT.GetComponent<SkinnedMeshRenderer>();
                if (faceSmr != null && faceSmr.sharedMesh != null && faceSmr.sharedMesh.vertexCount == sleepFacePos.Length)
                {
                    faceSmr.sharedMesh.vertices = sleepFacePos;
                    if (sleepFaceNor != null && sleepFaceNor.Length == sleepFacePos.Length)
                        faceSmr.sharedMesh.normals = sleepFaceNor;
                    faceSmr.sharedMesh.RecalculateBounds();
                }
            }
        }

        var bones = (Transform[])FBones.GetValue(rig.Instance);
        if (bones != null)
        {
            int n = bones.Length;
            rig.CurP = new Vector3[n]; rig.TgtP = new Vector3[n];
            rig.CurR = new Quaternion[n]; rig.TgtR = new Quaternion[n];
            rig.CurS = new Vector3[n]; rig.TgtS = new Vector3[n];
            for (int i = 0; i < n; i++) rig.TgtS[i] = rig.CurS[i] = Vector3.one;
            rig.PocketBone = FindPocketBone(bones, model);
            if (sleepClip != null)
                SampleAndApplyToArrays(sleepClip, 0f, true, 0f, bones, rig.CurP, rig.CurR, rig.CurS, rig.TgtP, rig.TgtR, rig.TgtS);
        }
        // Apply MiSide RealToon v5 shading synchronously on frame 0 so knocked-out / sleeping Citlali
        // never shows raw un-converted materials for up to 5 seconds waiting for the periodic scene scan.
        MiSideVisuals.Instance?.ApplyMaterials();
        return rig;
    }

    private static void TickSleeperRig(SleeperRig rig, ClipData sleepClip, float dt, bool lockTransform)
    {
        if (rig == null || rig.Instance == null || !rig.Instance.Alive || sleepClip == null) return;
        rig.Time += dt;

        if (rig.Anchor != null)
        {
            if (lockTransform)
            {
                rig.Anchor.transform.position = rig.FixedPos;
                rig.Anchor.transform.rotation = rig.FixedRot;
            }
            else
            {
                // Keep pushable sleeping Citlali strictly upright (vertical Y rotation only).
                Vector3 e = rig.Anchor.transform.eulerAngles;
                if (Mathf.Abs(Mathf.DeltaAngle(e.x, 0f)) > 0.15f || Mathf.Abs(Mathf.DeltaAngle(e.z, 0f)) > 0.15f)
                    rig.Anchor.transform.rotation = Quaternion.Euler(0f, e.y, 0f);
            }
        }

        var sr = (GameObject)FRoot.GetValue(rig.Instance);
        if (sr != null)
        {
            if (!sr.activeSelf) sr.SetActive(true);
            sr.transform.localPosition = Vector3.zero;
            sr.transform.localRotation = Quaternion.identity;
            sr.transform.localScale = Vector3.one * rig.Scale;
        }

        var sleeperBones = (Transform[])FBones.GetValue(rig.Instance);
        if (sleeperBones != null && rig.CurP != null)
            SampleAndApplyToArrays(sleepClip, rig.Time, true, dt, sleeperBones, rig.CurP, rig.CurR, rig.CurS, rig.TgtP, rig.TgtR, rig.TgtS);
    }

    private static void UpdatePracticeSleeper(float ws, ClipData sleepClip, float dt)
    {
        if (sleepClip == null || ws <= 0f) return;
        if (practiceRig == null)
        {
            LoadSleepLayout();
            const float targetCenterX = 13.95f, targetCenterZ = -9.95f, floorY = 20.09448f;
            const float floorGap = 0.02f;
            const float sleepFacingYaw = -15.0f;
            Quaternion rot = Quaternion.Euler(0f, sleepFacingYaw, 0f);
            Vector3 layoutMidLocal = new Vector3((sleepLayoutMin.x + sleepLayoutMax.x) * 0.5f * ws, 0f, (sleepLayoutMin.z + sleepLayoutMax.z) * 0.5f * ws);
            Vector3 layoutMidWorld = rot * layoutMidLocal;
            Vector3 pos = new Vector3(targetCenterX - layoutMidWorld.x,
                floorY + floorGap - sleepLayoutMin.y * ws,
                targetCenterZ - layoutMidWorld.z);
            practiceRig = BuildSleeperRig(pos, rot, ws, sleepClip, false, "GrannySleepAnchor");
            if (practiceRig != null)
                Log?.Invoke("Practice mode: spawned static (unpushable) sleeping Citlali at " + pos + " scale=" + ws.ToString("F3"));
            return;
        }
        TickSleeperRig(practiceRig, sleepClip, dt, true);
    }

    private static float FindFloorBelow(Vector3 pos, Transform ignoreRoot)
    {
        Vector3 origin = pos + Vector3.up * 1.5f;
        var hits = Physics.RaycastAll(origin, Vector3.down, 8.0f, -1, QueryTriggerInteraction.Ignore);
        float bestY = float.MinValue;
        if (hits != null)
        {
            for (int i = 0; i < hits.Length; i++)
            {
                var col = hits[i].collider;
                if (col == null || col.isTrigger) continue;
                if (col.gameObject.layer == 2 || col.gameObject.layer == 8) continue;
                if (col.name == "Player" || col.name.StartsWith("CodePlatta", StringComparison.Ordinal) || col.name.StartsWith("BrunnsVev", StringComparison.Ordinal)) continue;
                if (ignoreRoot != null && col.transform.IsChildOf(ignoreRoot)) continue;
                float y = hits[i].point.y;
                if (y <= pos.y + 0.6f && y > bestY) bestY = y;
            }
        }
        return bestY > float.MinValue + 10f ? bestY : pos.y;
    }

    internal static void HideRagdollObject(GameObject ragdollGo)
    {
        if (ragdollGo == null) return;
        Transform root = ragdollGo.transform.root;
        if (root == null) root = ragdollGo.transform;
        int id = root.GetInstanceID();
        HiddenRagdollIds.Add(id);
        foreach (var r in root.GetComponentsInChildren<Renderer>(true))
            if (r != null && r.enabled) r.enabled = false;
        foreach (var c in root.GetComponentsInChildren<Collider>(true))
            if (c != null && c.enabled) c.enabled = false;
        foreach (var rb in root.GetComponentsInChildren<Rigidbody>(true))
            if (rb != null) { rb.isKinematic = true; rb.detectCollisions = false; }
    }

    private static void SuppressActiveNativeRagdolls()
    {
        foreach (var rf in UnityEngine.Object.FindObjectsOfType<RagdollFade>())
            if (rf != null) HideRagdollObject(rf.gameObject);
        foreach (var rsf in UnityEngine.Object.FindObjectsOfType<RagdollShotFade>())
            if (rsf != null) HideRagdollObject(rsf.gameObject);
    }

    private static void ComputeWakePoseFromKoRig(out Vector3 wakePos, out Quaternion wakeRot)
    {
        wakePos = lastLiveAiPos;
        wakeRot = Quaternion.Euler(0f, lastLiveAiYaw, 0f);
        if (koRig == null || koRig.Anchor == null) return;

        float ws = koRig.Scale;
        Vector3 footCenterLocal = new Vector3(
            (sleepLayoutMin.x + sleepLayoutMax.x) * 0.5f * ws,
            sleepLayoutMin.y * ws,
            (sleepLayoutMin.z + sleepLayoutMax.z) * 0.5f * ws);
        Vector3 rawPos = koRig.Anchor.transform.TransformPoint(footCenterLocal);
        wakeRot = Quaternion.Euler(0f, koRig.Anchor.transform.eulerAngles.y, 0f);
        if (NavMesh.SamplePosition(rawPos, out NavMeshHit hit, 4.5f, NavMesh.AllAreas))
            wakePos = hit.position;
        else
            wakePos = rawPos;
    }

    private static void WarpAiTo(EnemyAIGranny ai, Vector3 pos, Quaternion rot)
    {
        if (ai == null) return;
        Transform t = ai.transform;
        t.position = pos;
        t.rotation = rot;
        var nav = ai.navComponent;
        if (nav != null && nav.enabled && nav.gameObject.activeInHierarchy)
        {
            if (NavMesh.SamplePosition(pos, out NavMeshHit hit, 4.5f, NavMesh.AllAreas))
                nav.Warp(hit.position);
            else
                nav.Warp(pos);
        }
    }

    private static void RestoreGameplayCitlaliFromKo()
    {
        foreach (var h in HiddenForKo)
        {
            if (h == null) continue;
            var r = (GameObject)FRoot.GetValue(h);
            if (r != null && !r.activeSelf) r.SetActive(true);
        }
        HiddenForKo.Clear();
    }

    private static void UpdateKnockoutSleep(IList list, float ws, ClipData sleepClip, float dt)
    {
        if (cachedAi == null)
        {
            var arr = Resources.FindObjectsOfTypeAll(Il2CppType.Of<EnemyAIGranny>());
            if (arr != null)
            {
                for (int i = 0; i < arr.Length; i++)
                {
                    var a = arr[i]?.TryCast<EnemyAIGranny>();
                    if (a != null && a.gameObject != null && a.gameObject.scene.handle == sceneHandle && a.gameObject.name == "GrannyParent")
                    {
                        cachedAi = a;
                        break;
                    }
                }
            }
        }
        if (cachedRestart == null)
        {
            var arr = Resources.FindObjectsOfTypeAll(Il2CppType.Of<grannyRestart>());
            if (arr != null)
            {
                for (int i = 0; i < arr.Length; i++)
                {
                    var gr = arr[i]?.TryCast<grannyRestart>();
                    if (gr != null && gr.gameObject != null && gr.gameObject.scene.handle == sceneHandle)
                    {
                        cachedRestart = gr;
                        break;
                    }
                }
            }
        }
        if (cachedAi == null) return;

        bool isFrozen = cachedAi.freeze;
        bool isKnockedOut = !isFrozen && (
            cachedAi.ragdollSpawn || cachedAi.hitByGun || cachedAi.hitByArrow || cachedAi.hitByCar || cachedAi.bastuKilled ||
            (cachedRestart != null && (cachedRestart.startTimer || cachedRestart.startTimer2)));

        if (!isKnockedOut)
        {
            if (koActive)
            {
                FinishKnockoutWakeInPlace(cachedAi);
            }
            if (cachedAi.gameObject.activeInHierarchy)
            {
                if (pendingWakeFrames > 0)
                {
                    WarpAiTo(cachedAi, pendingWakePos, pendingWakeRot);
                    pendingWakeFrames--;
                }
                lastLiveAiPos = cachedAi.transform.position;
                lastLiveAiYaw = cachedAi.transform.eulerAngles.y;
                hasLiveAiPose = true;
            }
            return;
        }

        // Citlali is knocked out: hide native Granny ragdoll & hide normal Citlali, keep pushable sleeping Citlali in place!
        SuppressActiveNativeRagdolls();
        foreach (var item in list)
        {
            var inst = item as CitlaliInstance;
            if (inst == null || IsOwnedSleeper(inst) || !inst.Alive) continue;
            var r = (GameObject)FRoot.GetValue(inst);
            if (r != null && r.activeSelf)
            {
                r.SetActive(false);
                if (!HiddenForKo.Contains(inst)) HiddenForKo.Add(inst);
            }
        }

        if (!koActive && sleepClip != null && ws > 0f)
        {
            LoadSleepLayout();
            Vector3 dropPos = hasLiveAiPose ? lastLiveAiPos : cachedAi.transform.position;
            float dropYaw = hasLiveAiPose ? lastLiveAiYaw : cachedAi.transform.eulerAngles.y;
            float floorY = FindFloorBelow(dropPos, cachedAi.transform);
            Quaternion rot = Quaternion.Euler(0f, dropYaw, 0f);
            Vector3 layoutMidLocal = new Vector3((sleepLayoutMin.x + sleepLayoutMax.x) * 0.5f * ws, 0f, (sleepLayoutMin.z + sleepLayoutMax.z) * 0.5f * ws);
            Vector3 layoutMidWorld = rot * layoutMidLocal;
            Vector3 spawnPos = new Vector3(
                dropPos.x - layoutMidWorld.x,
                floorY + 0.03f - sleepLayoutMin.y * ws,
                dropPos.z - layoutMidWorld.z);

            koRig = BuildSleeperRig(spawnPos, rot, ws, sleepClip, true, "CitlaliKnockoutSleepAnchor");
            if (koRig != null)
            {
                koActive = true;
                pendingWakeFrames = 0;
                Log?.Invoke("Citlali knocked out -> transitioned to pushable in-place sleep at " + dropPos + " (floorY=" + floorY.ToString("F2") + ").");
            }
        }

        if (koActive && koRig != null)
            TickSleeperRig(koRig, sleepClip, dt, false);
    }

    internal static void PrepareKnockoutWakePose()
    {
        if (!koActive || koRig == null) return;
        ComputeWakePoseFromKoRig(out pendingWakePos, out pendingWakeRot);
    }

    internal static void FinishKnockoutWakeInPlace(EnemyAIGranny ai)
    {
        if (!koActive) return;
        if (koRig != null)
            ComputeWakePoseFromKoRig(out pendingWakePos, out pendingWakeRot);
        DestroySleeperRig(ref koRig);
        RestoreGameplayCitlaliFromKo();
        koActive = false;

        var targetAi = ai ?? cachedAi;
        if (targetAi != null)
        {
            WarpAiTo(targetAi, pendingWakePos, pendingWakeRot);
            pendingWakeFrames = 4;
            lastLiveAiPos = pendingWakePos;
            lastLiveAiYaw = pendingWakeRot.eulerAngles.y;
            hasLiveAiPose = true;
            Log?.Invoke("Citlali woke up in-place at " + pendingWakePos + " (no spawn-point respawn).");
        }
    }

    internal static void OnNewDayStarted()
    {
        if (koRig != null) DestroySleeperRig(ref koRig);
        CitlaliLaPeace.OnNewDayStarted();
        MiSideWineCup.OnNewDayStarted();
        MiSideLivingRoomTV.ForceDropOnPlayerKo();
        MiSideCooking.ForceDropOnPlayerKo();
        MiSideEnvironment.ForceDropKitchenKnifeOnKo();
        CancelPickpocketPull(true);
        RestoreGameplayCitlaliFromKo();
        koActive = false;
        pendingWakeFrames = 0;
        GrannyRestartInPlaceWakePatch.ResetYandereTimer();
    }

    private static void CancelPickpocketPull(bool restoreControl)
    {
        if (restoreControl)
        {
            if (pickpocketCc != null) pickpocketCc.enabled = true;
            if (pickpocketFpc != null) pickpocketFpc.enabled = true;
            if (pickpocketAi != null && pickpocketAi.navComponent != null && pickpocketAi.navComponent.isOnNavMesh)
                pickpocketAi.navComponent.isStopped = false;
        }
        pickpocketPullActive = false;
        pickpocketPullElapsed = 0f;
        pickpocketAi = null;
        pickpocketFpc = null;
        pickpocketCc = null;
        pickpocketCaught = null;
        pickpocketPlayerTf = null;
        pickpocketCam = null;
    }

    private static Vector3 ComputeOpenPullDestination(EnemyAIGranny ai, Transform playerTf, CharacterController cc)
    {
        Vector3 aiPos = ai.transform.position;
        Vector3 pPos = playerTf.position;
        Vector3 dir = pPos - aiPos;
        dir.y = 0f;
        if (dir.sqrMagnitude < 0.04f) dir = ai.transform.forward;
        dir.y = 0f;
        if (dir.sqrMagnitude < 0.01f) dir = Vector3.forward;
        dir.Normalize();

        float pivotAboveFeet = cc != null ? Mathf.Clamp(pPos.y - cc.bounds.min.y, 0.0f, 2.6f) : 1.75f;
        // If player was crouching low under a table/bed, lift cleanly to standing height once out!
        float standingPivotH = Mathf.Max(pivotAboveFeet, 1.85f);

        float[] dists = { 2.35f, 2.05f, 2.70f, 1.80f };
        float[] angles = { 0f, 35f, -35f, 75f, -75f, 120f, -120f, 180f };

        for (int di = 0; di < dists.Length; di++)
        {
            for (int aiIdx = 0; aiIdx < angles.Length; aiIdx++)
            {
                Vector3 testDir = Quaternion.Euler(0f, angles[aiIdx], 0f) * dir;
                Vector3 candidate = aiPos + testDir * dists[di];
                if (!NavMesh.SamplePosition(candidate, out NavMeshHit hit, 1.6f, NavMesh.AllAreas)) continue;
                if (Mathf.Abs(hit.position.y - aiPos.y) > 2.2f) continue;

                // Ensure open standing clearance (not stuck under a table/bed)
                Vector3 capBot = hit.position + Vector3.up * 0.55f;
                Vector3 capTop = hit.position + Vector3.up * 3.10f;
                if (!Physics.CheckCapsule(capBot, capTop, 0.35f, ~((1 << 2) | (1 << 8)), QueryTriggerInteraction.Ignore))
                    return new Vector3(hit.position.x, hit.position.y + standingPivotH, hit.position.z);
            }
        }

        // Fallback: open NavMesh spot immediately beside Citlali
        if (NavMesh.SamplePosition(aiPos + dir * 2.15f, out NavMeshHit fb, 3.5f, NavMesh.AllAreas))
            return new Vector3(fb.position.x, fb.position.y + standingPivotH, fb.position.z);
        return new Vector3(aiPos.x + dir.x * 2.15f, Mathf.Max(pPos.y, aiPos.y + standingPivotH), aiPos.z + dir.z * 2.15f);
    }

    private static bool IsAwakePickpocketBlocked(bool practise)
    {
        if (practise || koActive || MiSideWineCup.IsCitlaliDrinking || MiSideProtection.Active) return false;
        int diff = PlayerPrefs.GetInt("DiffData", 0);
        if (diff != 0 && diff != 2 && diff != 3) return false; // Normal (0), Hard (2), and Yandere (3)
        var ai = cachedAi;
        if (ai == null || !ai.gameObject.activeInHierarchy || ai.freeze) return false;
        if (ai.ragdollSpawn || ai.hitByGun || ai.hitByArrow || ai.hitByCar || ai.bastuKilled) return false;
        if (cachedRestart != null && (cachedRestart.startTimer || cachedRestart.startTimer2)) return false;
        return true;
    }

    internal static bool TryInterceptAwakePickpocket(PickUp pu)
    {
        if (padlockCodeClaimedByPlayer || heldPadlockCode == null || heldPadlockCol == null || !heldPadlockCode.activeInHierarchy)
            return false;
        bool practise = PlayerPrefs.GetInt("DiffData", 0) == 4;
        if (!IsAwakePickpocketBlocked(practise))
            return false;
        if (pickpocketPullActive)
            return true;

        bool tryingGrab = Input.GetKeyDown(KeyCode.E) || (pu != null && pu.pickUp);
        if (!tryingGrab)
            return false;

        Camera cam = FindHitGameplayCamera() ?? Camera.main;
        if (cam == null) return false;

        Ray ray = new Ray(cam.transform.position, cam.transform.forward);
        bool aimedAtPocket = false;
        if (heldPadlockCol.Raycast(ray, out RaycastHit directHit, 4.4f))
            aimedAtPocket = true;
        else
        {
            var hits = Physics.RaycastAll(ray, 4.4f, -1, QueryTriggerInteraction.Collide);
            if (hits != null)
            {
                for (int i = 0; i < hits.Length; i++)
                {
                    var hc = hits[i].collider;
                    if (hc == null) continue;
                    if (hc == heldPadlockCol || hc.transform.IsChildOf(heldPadlockCode.transform))
                    {
                        aimedAtPocket = true;
                        break;
                    }
                }
            }
        }
        if (!aimedAtPocket)
        {
            // Also check narrow angular aim to pocket card center (matches Granny's SphereCast rayThick)
            Vector3 toCard = heldPadlockCode.transform.position - cam.transform.position;
            float dist = toCard.magnitude;
            if (dist <= 4.1f && dist > 0.05f && Vector3.Dot(cam.transform.forward, toCard / dist) >= 0.965f)
                aimedAtPocket = true;
        }
        if (!aimedAtPocket) return false;

        if (pu != null)
        {
            pu.pickUp = false;
            pu.readyPickUp = false;
        }
        bool useSafeCard = IsSafeCardInCitlaliPocket(sceneHandle);
        Log?.Invoke("[Pickpocket] Blocked awake snatch of " + (useSafeCard ? "Safe administrator card" : "Padlock Code") +
            " -> item stays in Citlali's pocket!");
        TryTriggerPickpocketCounterHit(practise, useSafeCard);
        return true;
    }

    private static void RevertAwakePocketSnatch(bool useSafeCard)
    {
        if (cachedInv != null)
        {
            if (useSafeCard)
            {
                cachedInv.havebrunnsvev = false;
                if (cachedInv.brunnsvev != null) cachedInv.brunnsvev.SetActive(false);
            }
            else
            {
                cachedInv.havepadlockCode = false;
                if (cachedInv.padlockCode != null) cachedInv.padlockCode.SetActive(false);
                if (cachedInv.padlockCodeText != null) cachedInv.padlockCodeText.SetActive(false);
            }
            if (cachedInv.dropObjectButton != null) cachedInv.dropObjectButton.SetActive(false);
        }
        var pu = Fast.Find<PickUp>();
        if (pu != null)
        {
            if (useSafeCard)
            {
                if (pu.brunnsvev != null) pu.brunnsvev.SetActive(false);
            }
            else
            {
                if (pu.padlockCode != null) pu.padlockCode.SetActive(false);
                if (pu.padlockCodeText != null) pu.padlockCodeText.SetActive(false);
            }
            try { pu.closeObjTexts(); } catch { }
            pu.pickUp = false;
            pu.readyPickUp = false;
            pu.dropObject = false;
            if (pu.dropObjectButton != null) pu.dropObjectButton.SetActive(false);
        }
        if (heldPadlockCode != null && !heldPadlockCode.activeSelf)
            heldPadlockCode.SetActive(true);
    }

    private static void TryTriggerPickpocketCounterHit(bool practise, bool isSafeCard)
    {
        if (!IsAwakePickpocketBlocked(practise) || pickpocketPullActive) return;
        int diff = PlayerPrefs.GetInt("DiffData", 0);
        var ai = cachedAi;

        var fpc = Fast.Find<FirstPersonController_Egen>();
        if (fpc == null || fpc.playerCaught || fpc.ragdollIsHere) return;
        var cc = fpc.GetComponent<CharacterController>();
        var pc = Fast.Find<playerCaught>();
        var cam = FindHitGameplayCamera() ?? Camera.main;

        pickpocketAi = ai;
        pickpocketFpc = fpc;
        pickpocketCc = cc;
        pickpocketCaught = pc;
        pickpocketPlayerTf = fpc.transform;
        pickpocketCam = cam;
        pickpocketStartPos = fpc.transform.position;
        pickpocketTargetPos = ComputeOpenPullDestination(ai, fpc.transform, cc);
        pickpocketStartPlayerRot = fpc.transform.rotation;
        pickpocketStartCamLocalRot = cam != null ? cam.transform.localRotation : Quaternion.identity;
        pickpocketPullElapsed = 0f;
        pickpocketPullActive = true;

        // Immediately lock player controls and disable CharacterController so player is pulled smoothly out from under beds/tables!
        fpc.enabled = false;
        if (cc != null) cc.enabled = false;
        ai.playerHiding = false;
        if (ai.navComponent != null && ai.navComponent.isOnNavMesh)
        {
            ai.navComponent.isStopped = true;
            ai.navComponent.ResetPath();
            ai.navComponent.velocity = Vector3.zero;
        }
        Log?.Invoke("[Pickpocket] Player tried to steal " + (isSafeCard ? "Safe administrator card" : "Padlock Code") +
            " while Citlali was awake (DiffData=" + diff + ") -> pulling player out over " +
            PickpocketPullDuration.ToString("F1") + "s to " + pickpocketTargetPos.ToString("F2") + " then hitting (item kept in pocket)!");
    }

    private static void TickPickpocketCounterHit(float dt)
    {
        if (!pickpocketPullActive) return;
        if (Time.timeScale <= 0.01f) return;

        if (pickpocketAi == null || !pickpocketAi.gameObject.activeInHierarchy || pickpocketPlayerTf == null || koActive)
        {
            CancelPickpocketPull(true);
            return;
        }

        pickpocketPullElapsed += Mathf.Min(dt, 0.05f);
        float t = Mathf.Clamp01(pickpocketPullElapsed / PickpocketPullDuration);
        float ease = t * t * (3f - 2f * t);

        // Smoothly pull player out to open standing spot in front of Citlali
        pickpocketPlayerTf.position = Vector3.Lerp(pickpocketStartPos, pickpocketTargetPos, ease);

        // Turn Citlali to face the player & turn player to face Citlali
        Vector3 aiToPlayer = pickpocketPlayerTf.position - pickpocketAi.transform.position;
        aiToPlayer.y = 0f;
        if (aiToPlayer.sqrMagnitude > 0.01f)
        {
            Quaternion aiGoalRot = Quaternion.LookRotation(aiToPlayer.normalized, Vector3.up);
            pickpocketAi.transform.rotation = Quaternion.Slerp(pickpocketAi.transform.rotation, aiGoalRot, Mathf.Clamp01(dt * 10f));
        }

        Vector3 playerToAi = pickpocketAi.transform.position - pickpocketPlayerTf.position;
        playerToAi.y = 0f;
        if (playerToAi.sqrMagnitude > 0.01f)
        {
            Quaternion pGoalRot = Quaternion.LookRotation(playerToAi.normalized, Vector3.up);
            pickpocketPlayerTf.rotation = Quaternion.Slerp(pickpocketStartPlayerRot, pGoalRot, ease);
        }

        if (pickpocketCam != null)
        {
            Vector3 eyePos = pickpocketCam.transform.position;
            Vector3 citlaliFace = pickpocketAi.transform.position + Vector3.up * 3.55f;
            Vector3 lookDir = citlaliFace - eyePos;
            if (lookDir.sqrMagnitude > 0.04f)
            {
                Quaternion targetWorld = Quaternion.LookRotation(lookDir.normalized, Vector3.up);
                Quaternion targetLocal = pickpocketCam.transform.parent != null
                    ? Quaternion.Inverse(pickpocketCam.transform.parent.rotation) * targetWorld
                    : targetWorld;
                pickpocketCam.transform.localRotation = Quaternion.Slerp(pickpocketStartCamLocalRot, targetLocal, ease);
            }
        }

        if (pickpocketPullElapsed >= PickpocketPullDuration)
        {
            var ai = pickpocketAi;
            var pc = pickpocketCaught;
            var fpc = pickpocketFpc;
            var cc = pickpocketCc;

            CancelPickpocketPull(false);

            if (cc != null) cc.enabled = true;
            if (fpc != null) fpc.enabled = true;

            if (ai != null)
            {
                if (ai.navComponent != null && ai.navComponent.isOnNavMesh)
                    ai.navComponent.isStopped = false;
                ai.playerHiding = false;
                ai.seePlayer = true;
                ai.huntPlayer = true;
                ai.playerNearGranny = true;
                ai.startAttack = true;
                ai.attackingPlayer = true;
                ai.GrannyGonnaSmack = true;
                ai.playerGetCaught = true;
            }
            if (pc != null)
                pc.grannyTakePlayer = true;

            Log?.Invoke("[Pickpocket] " + PickpocketPullDuration.ToString("F1") + "s pull complete -> triggered immediate Citlali hit!");
        }
    }

    internal static void ApplyKnockoutPushSpin(ControllerColliderHit hit, float pushPower)
    {
        if (!koActive || koRig == null || koRig.Rigidbody == null || hit == null || hit.collider == null) return;
        var rb = hit.collider.attachedRigidbody;
        if (rb == null || rb != koRig.Rigidbody) return;
        if (hit.moveDirection.y < -0.3f) return;

        Vector3 pushDir = new Vector3(hit.moveDirection.x, 0f, hit.moveDirection.z);
        if (pushDir.sqrMagnitude < 0.0001f) return;
        pushDir.Normalize();

        float spd = Mathf.Clamp(pushPower > 0.1f ? pushPower * 1.45f : 3.4f, 2.8f, 5.2f);
        rb.velocity = new Vector3(pushDir.x * spd, rb.velocity.y, pushDir.z * spd);

        // Off-center push induces smooth vertical (Y-axis only) rotation while keeping her strictly upright!
        Vector3 r = hit.point - rb.worldCenterOfMass;
        r.y = 0f;
        float torqueY = r.z * pushDir.x - r.x * pushDir.z;
        float nextAngY = Mathf.Clamp(rb.angularVelocity.y + torqueY * 2.8f, -5.5f, 5.5f);
        rb.angularVelocity = new Vector3(0f, nextAngY, 0f);
    }

    private static void IgnorePadlockCollisionWith(Collider other)
    {
        if (heldPadlockCol == null || other == null) return;
        int id = other.GetInstanceID();
        if (IgnoredPadlockCols.Add(id))
            Physics.IgnoreCollision(heldPadlockCol, other, true);
    }

    private static void CollectPocketCandidates(bool wantSafeCard)
    {
        if (codePlattasCollected) return;
        AllPocketCandidates.Clear();
        string prefix = wantSafeCard ? "BrunnsVevPickupPL" : "CodePlattaPL";
        var allTf = Resources.FindObjectsOfTypeAll(Il2CppType.Of<Transform>());
        if (allTf != null)
        {
            for (int i = 0; i < allTf.Length; i++)
            {
                var tf = allTf[i]?.TryCast<Transform>();
                if (tf == null || tf.gameObject == null || tf.gameObject.scene.handle != sceneHandle) continue;
                if (tf.name.StartsWith(prefix, StringComparison.Ordinal))
                    AllPocketCandidates.Add(tf.gameObject);
            }
        }
        if (AllPocketCandidates.Count > 0) codePlattasCollected = true;
    }

    private static void SuppressOtherPocketCandidates(GameObject keep)
    {
        for (int i = 0; i < AllPocketCandidates.Count; i++)
        {
            var go = AllPocketCandidates[i];
            if (go != null && go != keep && go.activeSelf)
                go.SetActive(false);
        }
    }

    private static void ClaimCardForPocket(GameObject target, bool practise, bool isSafeCard)
    {
        heldPadlockCode = target;
        var tf = target.transform;
        tf.SetParent(null, true);
        target.SetActive(true);
        target.layer = 0;
        tf.localScale = Vector3.one * 0.0046f;

        heldPadlockCol = target.GetComponent<BoxCollider>();
        if (heldPadlockCol == null)
            heldPadlockCol = target.AddComponent<BoxCollider>();
        if (heldPadlockCol != null)
        {
            heldPadlockCol.enabled = true;
            heldPadlockCol.isTrigger = false;
            heldPadlockCol.center = new Vector3(0f, 0f, 0.464f);
            // Generous grab volume around the pocket card so PickUp raycast catches it cleanly from any angle!
            heldPadlockCol.size = new Vector3(56f, 40f, 32f);
        }

        IgnoredPadlockCols.Clear();
        var playerCc = Fast.Find<CharacterController>();
        if (playerCc != null) IgnorePadlockCollisionWith(playerCc);
        SuppressOtherPocketCandidates(target);
        Log?.Invoke("Attached " + (isSafeCard ? "Safe administrator card" : "Padlock Code") +
            " (" + target.name + ") to Citlali's left pocket Bone_DressA03_L facing outward (practice=" + practise + ").");
    }

    private static void UpdateCitlaliPadlockCode(bool practise, IList list)
    {
        bool useSafeCard = IsSafeCardInCitlaliPocket(sceneHandle);
        CollectPocketCandidates(useSafeCard);
        if (padlockCodeClaimedByPlayer)
        {
            SuppressOtherPocketCandidates(null);
            return;
        }

        if (cachedInv == null)
            cachedInv = Fast.Find<InventoryController>();
        bool invHasCard = cachedInv != null && (useSafeCard ? cachedInv.havebrunnsvev : cachedInv.havepadlockCode);
        if (invHasCard)
        {
            if (IsAwakePickpocketBlocked(practise))
            {
                RevertAwakePocketSnatch(useSafeCard);
                TryTriggerPickpocketCounterHit(practise, useSafeCard);
                // Fall through so heldPadlockCode remains pinned in Citlali's pocket!
            }
            else
            {
                padlockCodeClaimedByPlayer = true;
                SuppressOtherPocketCandidates(null);
                heldPadlockCode = null;
                heldPadlockCol = null;
                Log?.Invoke("Player snatched " + (useSafeCard ? "Safe administrator card" : "Padlock Code") + " from Citlali's left pocket!");
                return;
            }
        }

        if (heldPadlockCode != null && !heldPadlockCode.activeInHierarchy)
        {
            if (IsAwakePickpocketBlocked(practise))
            {
                RevertAwakePocketSnatch(useSafeCard);
                TryTriggerPickpocketCounterHit(practise, useSafeCard);
            }
            else
            {
                padlockCodeClaimedByPlayer = true;
                SuppressOtherPocketCandidates(null);
                heldPadlockCode = null;
                heldPadlockCol = null;
                Log?.Invoke("Pocket card picked up by player (object deactivated).");
                return;
            }
        }

        if (heldPadlockCode == null && AllPocketCandidates.Count > 0)
        {
            // 1. Prefer whichever PL1..5 Granny's preset already activated!
            GameObject chosen = null;
            GameObject fallbackPl3 = null;
            string fallbackName = useSafeCard ? "BrunnsVevPickupPL3" : "CodePlattaPL3";
            for (int i = 0; i < AllPocketCandidates.Count; i++)
            {
                var go = AllPocketCandidates[i];
                if (go == null) continue;
                if (go.activeInHierarchy && chosen == null) chosen = go;
                if (go.name == fallbackName) fallbackPl3 = go;
            }
            if (chosen == null && Time.unscaledTime - sceneEnteredAt >= 0.35f)
                chosen = fallbackPl3 ?? AllPocketCandidates[0];

            if (chosen != null)
                ClaimCardForPocket(chosen, practise, useSafeCard);
        }

        if (heldPadlockCode == null) return;
        SuppressOtherPocketCandidates(heldPadlockCode);

        Transform pocketBone = null;
        if (practise && CitlaliLaPeace.TryGetPocketRig(out Transform lpPocket, out Collider lpCol))
        {
            pocketBone = lpPocket;
            IgnorePadlockCollisionWith(lpCol);
        }
        else if (practise && practiceRig != null)
        {
            pocketBone = practiceRig.PocketBone;
            IgnorePadlockCollisionWith(practiceRig.BodyCollider);
        }
        else if (koActive && koRig != null)
        {
            pocketBone = koRig.PocketBone;
            IgnorePadlockCollisionWith(koRig.BodyCollider);
        }
        else if (list != null)
        {
            var model = FModel.GetValue(null) as ModelData;
            for (int i = 0; i < list.Count; i++)
            {
                var inst = list[i] as CitlaliInstance;
                if (inst == null || IsOwnedSleeper(inst) || !inst.Alive) continue;
                var r = (GameObject)FRoot.GetValue(inst);
                if (r == null || !r.activeInHierarchy) continue;
                if (!CachedPocketBones.TryGetValue(inst, out pocketBone))
                {
                    var bones = (Transform[])FBones.GetValue(inst);
                    pocketBone = FindPocketBone(bones, model);
                    CachedPocketBones[inst] = pocketBone;
                }
                if (pocketBone != null) break;
            }
        }

        if (pocketBone != null)
        {
            heldPadlockCode.transform.position = pocketBone.TransformPoint(PocketLocalPos);
            heldPadlockCode.transform.rotation = pocketBone.rotation * PocketLocalRot;
        }
    }

    private static void ApplySmoothStairRoot(CitlaliInstance inst, EnemyAIGranny ai, IdleHoldState ih, float dt)
    {
        var root = FRoot.GetValue(inst) as GameObject;
        if (root == null || !root.activeInHierarchy) return;
        var nav = ai != null ? ai.navComponent : null;
        if (nav == null || !nav.isOnNavMesh)
        {
            ih.HasSmoothRootY = false;
            ih.StairBlend = 0f;
            ih.StairHoldTimer = 0f;
            return;
        }

        Vector3 rp = root.transform.position;
        Vector3 navPos = nav.transform.position;
        float clampedDt = Mathf.Clamp(dt, 0f, 0.05f);

        // Detect stairs via NavMesh ramp vertical motion or steep steering target
        bool onStairsNow = nav.isOnOffMeshLink ||
                           Mathf.Abs(nav.velocity.y) > 0.16f ||
                           Mathf.Abs(nav.desiredVelocity.y) > 0.16f;
        if (!onStairsNow && nav.hasPath)
        {
            float stDy = Mathf.Abs(nav.steeringTarget.y - navPos.y);
            float stHoriz = new Vector2(nav.steeringTarget.x - navPos.x, nav.steeringTarget.z - navPos.z).magnitude;
            if (stDy > 0.35f && stHoriz < 6.5f) onStairsNow = true;
        }
        if (onStairsNow) ih.StairHoldTimer = 0.35f;
        else if (ih.StairHoldTimer > 0f) ih.StairHoldTimer = Mathf.Max(0f, ih.StairHoldTimer - clampedDt);

        float targetBlend = ih.StairHoldTimer > 0f ? 1f : 0f;
        ih.StairBlend = Mathf.MoveTowards(ih.StairBlend, targetBlend, clampedDt / 0.16f);

        // Sample the exact smooth inclined NavMesh surface at Citlali's XZ (identical to La Peace NavMeshAgent Y!)
        float navRampY = navPos.y - nav.baseOffset;
        if (NavMesh.SamplePosition(new Vector3(rp.x, navRampY, rp.z), out NavMeshHit nmHit, 2.5f, NavMesh.AllAreas))
            navRampY = nmHit.position.y;

        float desiredY = Mathf.Lerp(rp.y, navRampY, ih.StairBlend);
        if (!ih.HasSmoothRootY || Mathf.Abs(desiredY - ih.SmoothRootY) > 3.2f)
        {
            ih.SmoothRootY = desiredY;
            ih.HasSmoothRootY = true;
        }
        else if (ih.StairBlend > 0.01f)
        {
            // Fast critically-damped glide onto the inclined NavMesh ramp: zero stair-riser step snapping, zero lag!
            float k = 1f - Mathf.Exp(-22f * clampedDt);
            ih.SmoothRootY = Mathf.Lerp(ih.SmoothRootY, desiredY, k);
            root.transform.position = new Vector3(rp.x, ih.SmoothRootY, rp.z);
        }
        else
        {
            ih.SmoothRootY = rp.y;
        }
    }

    private static void DriveGameplayClips(IList list, float gameplayScale, ClipData hitClip, ClipData idleClip, ClipData walkClip, float dt)
    {
        foreach (var item in list)
        {
            var inst = item as CitlaliInstance;
            if (inst == null || IsOwnedSleeper(inst) || !inst.Alive) continue;

            // Ensure Scene gameplay Citlali has proper gameplay scale (~2.406) rather than menu fallback.
            float ws = (float)FWorldScale.GetValue(inst);
            if (gameplayScale > 1.5f && ws < 1.5f)
                FWorldScale.SetValue(inst, gameplayScale);

            var anim = FLegacyAnim.GetValue(inst) as Animation;
            var ai = FAiGranny.GetValue(inst) as EnemyAIGranny;
            string gn = FGName.GetValue(inst) as string ?? "";
            float spd = (float)FSpeed.GetValue(inst);

            bool hitAnim = (anim != null && anim.IsPlaying("Hit")) || gn.Equals("Hit", StringComparison.OrdinalIgnoreCase);
            bool aiAttack = ai != null && ai.gameObject.activeInHierarchy && (ai.startAttack || ai.attackingPlayer || ai.GrannyGonnaSmack);
            bool hitTrigger = hitAnim || aiAttack || (ai != null && ai.gameObject.activeInHierarchy && ai.playerGetCaught);
            if (!Hits.TryGetValue(inst, out var hs)) Hits[inst] = hs = new HitState();
            if (!IdleHolds.TryGetValue(inst, out var ih)) IdleHolds[inst] = ih = new IdleHoldState();

            // 0. Smooth stair root Y for ALL non-La-Peace difficulties (Easy/Normal/Hard/Yandere):
            //    Replaces CitlaliMod's discrete stair-riser SnapToFloor with the smooth inclined NavMesh ramp used in La Peace!
            ApplySmoothStairRoot(inst, ai, ih, dt);

            // 0.5 Normal/Hard Wine Drinking override: play Granny_Walk while approaching cup & Citlali_Idle_Show_01 while drinking!
            bool approachingCup = MiSideWineCup.IsCitlaliApproaching &&
                                  (MiSideWineCup.DrinkingAi == null || ai == MiSideWineCup.DrinkingAi);
            bool drinkingNow = MiSideWineCup.IsCitlaliDrinking &&
                               (MiSideWineCup.DrinkingAi == null || ai == MiSideWineCup.DrinkingAi);
            var rootGo = FRoot.GetValue(inst) as GameObject;
            if (approachingCup && walkClip != null)
            {
                hs.Active = false;
                ih.Active = false;
                ih.FinishingWalkCycle = false;
                ih.WasWalking = true;
                FState.SetValue(inst, Enum.ToObject(typeof(CState), 2)); // CState.Walk
                FGRaw.SetValue(inst, Enum.ToObject(typeof(GState), 1));  // GState.Walk
                FGStable.SetValue(inst, Enum.ToObject(typeof(GState), 1));
                FGRawTime.SetValue(inst, 0f);
                FClip.SetValue(inst, walkClip);
                FClipLoop.SetValue(inst, true);
                FClipTime.SetValue(inst, MiSideWineCup.ApproachingWalkTime);
                SampleAndApplyInstance(inst, walkClip, MiSideWineCup.ApproachingWalkTime, true, dt);
                continue;
            }
            if (drinkingNow)
            {
                var show01Clip = CitlaliManager.Clip("Citlali_Idle_Show_01");
                if (show01Clip != null)
                {
                    if (!pickpocketWasDrinkingAnim)
                    {
                        pickpocketWasDrinkingAnim = true;
                        hs.Active = false;
                        ih.Active = false;
                        ih.FinishingWalkCycle = false;
                        ih.WasWalking = false;
                        SnapshotToFrom(inst);
                        FFadeDur.SetValue(inst, 0.22f);
                        FFadeTime.SetValue(inst, 0f);
                    }
                    if (rootGo != null)
                    {
                        var weaponT = rootGo.transform.Find("Weapon");
                        if (weaponT != null && weaponT.gameObject.activeSelf)
                            weaponT.gameObject.SetActive(false);
                    }
                    float sampleT = Mathf.Clamp(MiSideWineCup.DrinkingElapsed, 0f, show01Clip.Length);
                    FState.SetValue(inst, Enum.ToObject(typeof(CState), 4)); // CState.Fallback
                    FGRaw.SetValue(inst, Enum.ToObject(typeof(GState), 3));  // GState.Other
                    FGStable.SetValue(inst, Enum.ToObject(typeof(GState), 3));
                    FGRawTime.SetValue(inst, 0f);
                    FClip.SetValue(inst, show01Clip);
                    FClipLoop.SetValue(inst, false);
                    FClipTime.SetValue(inst, sampleT);
                    SampleAndApplyInstance(inst, show01Clip, sampleT, false, dt);
                    continue;
                }
            }
            else if (pickpocketWasDrinkingAnim)
            {
                pickpocketWasDrinkingAnim = false;
                if (rootGo != null)
                {
                    var weaponT = rootGo.transform.Find("Weapon");
                    if (weaponT != null && !weaponT.gameObject.activeSelf)
                        weaponT.gameObject.SetActive(true);
                }
                SnapshotToFrom(inst);
                FFadeDur.SetValue(inst, 0.22f);
                FFadeTime.SetValue(inst, 0f);
                MEnter.Invoke(inst, new object[] { Enum.ToObject(typeof(CState), 0), 0.22f });
            }

            // 1. Granny_Hit priority override (never delayed by walk-cycle finish)
            if (hitClip != null && (hitTrigger || hs.Active))
            {
                if (!hs.Active)
                {
                    hs.Active = true;
                    hs.Elapsed = 0f;
                    ih.Active = false;
                    ih.FinishingWalkCycle = false;
                    ih.WasWalking = false;
                    SnapshotToFrom(inst);
                    FFadeDur.SetValue(inst, 0.08f);
                    FFadeTime.SetValue(inst, 0f);
                    Log?.Invoke("Granny_Hit started");
                }
                else
                {
                    hs.Elapsed += dt;
                }

                if (hs.Elapsed >= hitClip.Length && !hitTrigger)
                {
                    hs.Active = false;
                    MEnter.Invoke(inst, new object[] { Enum.ToObject(typeof(CState), 0), 0.18f });
                    Log?.Invoke("Granny_Hit finished");
                }
                else
                {
                    float sampleT = Mathf.Min(hs.Elapsed, hitClip.Length);
                    FState.SetValue(inst, Enum.ToObject(typeof(CState), 4)); // CState.Fallback
                    FGRaw.SetValue(inst, Enum.ToObject(typeof(GState), 3));  // GState.Other
                    FGStable.SetValue(inst, Enum.ToObject(typeof(GState), 3));
                    FGRawTime.SetValue(inst, 0f);
                    FClip.SetValue(inst, hitClip);
                    FClipLoop.SetValue(inst, false);
                    FClipTime.SetValue(inst, sampleT);
                    SampleAndApplyInstance(inst, hitClip, sampleT, false, dt);
                    continue;
                }
            }

            // 2. Full Walk-Cycle Completion + Granny_idle stabilization (ALL non-La-Peace difficulties)
            if (idleClip != null)
            {
                bool legWalk = anim != null && anim.IsPlaying("Walk");
                bool legIdleOrLook = (anim != null && (anim.IsPlaying("idle") || anim.IsPlaying("Look"))) ||
                                     gn.Equals("idle", StringComparison.OrdinalIgnoreCase) ||
                                     gn.Equals("Look", StringComparison.OrdinalIgnoreCase);

                int curState = (int)FState.GetValue(inst);
                var curClip = FClip.GetValue(inst) as ClipData;
                float curT = (float)FClipTime.GetValue(inst);

                if (legWalk)
                {
                    ih.Active = false;
                    ih.FinishingWalkCycle = false;
                    ih.WasWalking = true;
                    if (walkClip != null && ReferenceEquals(curClip, walkClip))
                        ih.LastWalkTime = curT;
                    continue;
                }

                // If Citlali is mid-walk cycle when Granny stops to idle/Look, finish the current Granny_Walk cycle first!
                if (ih.FinishingWalkCycle && walkClip != null)
                {
                    ih.WalkTime += dt;
                    if (ih.WalkTime >= ih.WalkTargetEnd)
                    {
                        ih.FinishingWalkCycle = false;
                        ih.WasWalking = false;
                        ih.Active = true;
                        ih.Time = 0f;
                        SnapshotToFrom(inst);
                        FFadeDur.SetValue(inst, 0.18f);
                        FFadeTime.SetValue(inst, 0f);
                        FState.SetValue(inst, Enum.ToObject(typeof(CState), 0));
                        FGRaw.SetValue(inst, Enum.ToObject(typeof(GState), 0));
                        FGStable.SetValue(inst, Enum.ToObject(typeof(GState), 0));
                        FGRawTime.SetValue(inst, 0f);
                        FClip.SetValue(inst, idleClip);
                        FClipLoop.SetValue(inst, true);
                        FClipTime.SetValue(inst, 0f);
                        SampleAndApplyInstance(inst, idleClip, 0f, true, dt);
                    }
                    else
                    {
                        FState.SetValue(inst, Enum.ToObject(typeof(CState), 2)); // CState.Walk
                        FGRaw.SetValue(inst, Enum.ToObject(typeof(GState), 1));  // GState.Walk
                        FGStable.SetValue(inst, Enum.ToObject(typeof(GState), 1));
                        FGRawTime.SetValue(inst, 0f);
                        FClip.SetValue(inst, walkClip);
                        FClipLoop.SetValue(inst, true);
                        FClipTime.SetValue(inst, ih.WalkTime);
                        SampleAndApplyInstance(inst, walkClip, ih.WalkTime, true, dt);
                    }
                    continue;
                }

                if (ih.Active)
                {
                    if (!legIdleOrLook)
                    {
                        ih.Active = false;
                    }
                    else
                    {
                        ih.Time += dt;
                        FState.SetValue(inst, Enum.ToObject(typeof(CState), 0)); // CState.Idle
                        FGRaw.SetValue(inst, Enum.ToObject(typeof(GState), 0));  // GState.Idle
                        FGStable.SetValue(inst, Enum.ToObject(typeof(GState), 0));
                        FGRawTime.SetValue(inst, 0f);
                        FClip.SetValue(inst, idleClip);
                        FClipLoop.SetValue(inst, true);
                        FClipTime.SetValue(inst, ih.Time);
                        SampleAndApplyInstance(inst, idleClip, ih.Time, true, dt);
                    }
                }
                else if (legIdleOrLook)
                {
                    bool cameFromWalk = ih.WasWalking || curState == 2 || (walkClip != null && ReferenceEquals(curClip, walkClip));
                    if (cameFromWalk && walkClip != null && walkClip.Length > 0.05f)
                    {
                        float cycleLen = walkClip.Length;
                        float startT = (ReferenceEquals(curClip, walkClip)) ? curT : ih.LastWalkTime;
                        float phase = Mathf.Repeat(startT, cycleLen);
                        float rem = cycleLen - phase;
                        if (rem > 0.03f && phase > 0.02f)
                        {
                            ih.FinishingWalkCycle = true;
                            ih.WalkTime = startT + dt;
                            ih.WalkTargetEnd = startT + rem;
                            FState.SetValue(inst, Enum.ToObject(typeof(CState), 2));
                            FGRaw.SetValue(inst, Enum.ToObject(typeof(GState), 1));
                            FGStable.SetValue(inst, Enum.ToObject(typeof(GState), 1));
                            FGRawTime.SetValue(inst, 0f);
                            FClip.SetValue(inst, walkClip);
                            FClipLoop.SetValue(inst, true);
                            FClipTime.SetValue(inst, ih.WalkTime);
                            SampleAndApplyInstance(inst, walkClip, ih.WalkTime, true, dt);
                            continue;
                        }
                    }

                    // Already at cycle boundary or was not walking -> hold Granny_idle cleanly.
                    ih.WasWalking = false;
                    ih.Active = true;
                    ih.Time = curState == 0 ? curT : 0f;
                    if (curState != 0)
                    {
                        SnapshotToFrom(inst);
                        FFadeDur.SetValue(inst, 0.22f);
                        FFadeTime.SetValue(inst, 0f);
                    }
                    FState.SetValue(inst, Enum.ToObject(typeof(CState), 0));
                    FGRaw.SetValue(inst, Enum.ToObject(typeof(GState), 0));
                    FGStable.SetValue(inst, Enum.ToObject(typeof(GState), 0));
                    FGRawTime.SetValue(inst, 0f);
                    FClip.SetValue(inst, idleClip);
                    FClipLoop.SetValue(inst, true);
                    FClipTime.SetValue(inst, ih.Time);
                    SampleAndApplyInstance(inst, idleClip, ih.Time, true, dt);
                }
            }
        }
    }
}

[HarmonyPatch(typeof(playerCaught), "Update")]
internal static class PlayerCaughtHitCapturePatch
{
    [HarmonyPrefix]
    private static bool Prefix(playerCaught __instance)
    {
        if (__instance == null || !__instance.grannyTakePlayer) return true;
        // Suppress hits while Citlali is circling an idle player for the "are you here?" achievement
        if (MiSideIdleCircle.IsCirclingActive)
        {
            __instance.grannyTakePlayer = false;
            var idleAi = __instance.granny != null ? __instance.granny.GetComponentInParent<EnemyAIGranny>() : null;
            if (idleAi != null)
            {
                idleAi.dontHitPlayer = true;
                idleAi.startAttack = false;
                idleAi.attackingPlayer = false;
                idleAi.GrannyGonnaSmack = false;
                idleAi.playerGetCaught = false;
            }
            return false;
        }
        // STRICTLY Yandere mode (DiffData == 3) ONLY: block hits through walls & closed doors!
        if (PlayerPrefs.GetInt("DiffData", 0) == 3 && !CitlaliAnimExtras.IsPickpocketPullActive &&
            __instance.granny != null && __instance.player != null &&
            !MiSideUIExtras.IsYandereLineOfSightClear(__instance.granny, __instance.player.transform))
        {
            __instance.grannyTakePlayer = false;
            var ai = __instance.granny.GetComponentInParent<EnemyAIGranny>() ?? Fast.Find<EnemyAIGranny>();
            if (ai != null)
            {
                ai.dontHitPlayer = true;
                ai.startAttack = false;
                ai.attackingPlayer = false;
                ai.GrannyGonnaSmack = false;
                ai.playerGetCaught = false;
            }
            return false;
        }
        try { CitlaliAnimExtras.BeginHitCameraLook(__instance); }
        catch (Exception exception)
        {
            CitlaliAnimExtras.ReleaseHitCameraLook();
            MiSideVisuals.Logger?.LogWarning("[MiSide] Could not capture pre-hit eye pose: " + exception);
        }
        return true;
    }
}

[HarmonyPatch(typeof(playerCaught._faceGranny_d__35), "MoveNext")]
internal static class PlayerCaughtHitCameraPatch
{
    [HarmonyPrefix]
    private static void Prefix(playerCaught._faceGranny_d__35 __instance)
    {
        if (__instance == null || __instance.__1__state != 0) return;
        try { CitlaliAnimExtras.BeginHitCameraLook(__instance.__4__this); }
        catch (Exception exception)
        {
            CitlaliAnimExtras.ReleaseHitCameraLook();
            MiSideVisuals.Logger?.LogWarning("[MiSide] Hit-camera look could not start: " + exception);
        }
    }

    [HarmonyPostfix]
    private static void Postfix(playerCaught._faceGranny_d__35 __instance, bool __result)
    {
        // The native first yield waits 0.75s before spawning the physical falling rig.
        // Match that handoff to the requested hold duration. Later yields remain native.
        if (__result && __instance != null && __instance.__1__state == 1)
            __instance.__2__current = new WaitForSeconds(CitlaliAnimExtras.HitLookDuration);
    }
}

[HarmonyPatch(typeof(FirstPersonController_Egen), "PlayerGetsCaught")]
internal static class PlayerCaughtRagdollSpawnPatch
{
    [HarmonyPrefix]
    private static void Prefix(FirstPersonController_Egen __instance, out CitlaliAnimExtras.RagdollSpawnState __state)
    {
        __state = null;
        try { __state = CitlaliAnimExtras.PrepareRagdollSpawn(__instance); }
        catch (Exception exception)
        {
            MiSideVisuals.Logger?.LogWarning("[MiSide] Could not align the falling camera spawn: " + exception.Message);
        }
    }

    [HarmonyPostfix]
    private static void Postfix(CitlaliAnimExtras.RagdollSpawnState __state)
    {
        CitlaliAnimExtras.CompleteRagdollSpawn(__state);
    }

    [HarmonyFinalizer]
    private static void Finalizer(CitlaliAnimExtras.RagdollSpawnState __state)
    {
        CitlaliAnimExtras.RestoreRagdollSpawn(__state);
    }
}

[HarmonyPatch(typeof(grannyRestart), "Update")]
internal static class GrannyRestartInPlaceWakePatch
{
    private const float YandereKnockoutSeconds = 5.0f;
    private static bool yandereKoWasActive;
    private static bool yandereKoCountDownMode;
    private static float yandereKoElapsed;

    internal static void ResetYandereTimer()
    {
        yandereKoWasActive = false;
        yandereKoCountDownMode = false;
        yandereKoElapsed = 0f;
    }

    [HarmonyPrefix]
    private static void Prefix(grannyRestart __instance, out bool __state)
    {
        bool active = __instance != null && (__instance.startTimer || __instance.startTimer2);
        __state = active;
        if (active)
        {
            CitlaliAnimExtras.PrepareKnockoutWakePose();
            if (PlayerPrefs.GetInt("DiffData", 0) == 3)
            {
                if (!yandereKoWasActive)
                {
                    yandereKoWasActive = true;
                    yandereKoElapsed = 0f;
                    if (__instance.timerCount > YandereKnockoutSeconds + 0.05f)
                    {
                        yandereKoCountDownMode = true;
                        __instance.timerCount = YandereKnockoutSeconds;
                        MiSideVisuals.Logger?.LogInfo("[MiSide] Yandere mode knockout -> clamped countdown timerCount to 5.0s.");
                    }
                    else
                    {
                        yandereKoCountDownMode = false;
                    }
                }
                else
                {
                    yandereKoElapsed += Time.deltaTime;
                    if (yandereKoCountDownMode)
                    {
                        if (__instance.timerCount > YandereKnockoutSeconds)
                            __instance.timerCount = YandereKnockoutSeconds;
                    }
                    else if (yandereKoElapsed >= YandereKnockoutSeconds && __instance.timerCount < 180f)
                    {
                        __instance.timerCount = 180f;
                        MiSideVisuals.Logger?.LogInfo("[MiSide] Yandere mode knockout -> 5.0s elapsed, waking Citlali.");
                    }
                }
            }
        }
        else if (yandereKoWasActive)
        {
            ResetYandereTimer();
        }
    }

    [HarmonyPostfix]
    private static void Postfix(grannyRestart __instance, bool __state)
    {
        if (__state && __instance != null && !__instance.startTimer && !__instance.startTimer2)
        {
            ResetYandereTimer();
            var ai = __instance.Granny != null ? __instance.Granny.GetComponent<EnemyAIGranny>() : null;
            CitlaliAnimExtras.FinishKnockoutWakeInPlace(ai);
        }
    }
}

[HarmonyPatch(typeof(startNewDay), "newDay")]
internal static class StartNewDayClearKoSleepPatch
{
    [HarmonyPrefix]
    private static void Prefix()
    {
        CitlaliAnimExtras.OnNewDayStarted();
    }
}

[HarmonyPatch(typeof(RagdollFade), "Start")]
internal static class HideNativeRagdollFadePatch
{
    [HarmonyPostfix]
    private static void Postfix(RagdollFade __instance)
    {
        if (__instance != null) CitlaliAnimExtras.HideRagdollObject(__instance.gameObject);
    }
}

[HarmonyPatch(typeof(RagdollShotFade), "Start")]
internal static class HideNativeRagdollShotFadePatch
{
    [HarmonyPostfix]
    private static void Postfix(RagdollShotFade __instance)
    {
        if (__instance != null) CitlaliAnimExtras.HideRagdollObject(__instance.gameObject);
    }
}

[HarmonyPatch(typeof(pushRigidbody), "OnControllerColliderHit")]
internal static class PushKnockedOutCitlaliPatch
{
    [HarmonyPostfix]
    private static void Postfix(pushRigidbody __instance, ControllerColliderHit hit)
    {
        if (__instance != null && hit != null)
            CitlaliAnimExtras.ApplyKnockoutPushSpin(hit, __instance.pushPower);
    }
}

[HarmonyPatch(typeof(PickUp), "Update")]
internal static class BlockAwakePickpocketPatch
{
    [HarmonyPrefix]
    private static bool Prefix(PickUp __instance)
    {
        return !CitlaliAnimExtras.TryInterceptAwakePickpocket(__instance);
    }
}
