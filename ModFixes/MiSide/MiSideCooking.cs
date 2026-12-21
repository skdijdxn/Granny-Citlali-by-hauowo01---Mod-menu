using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using BepInEx;
using Il2CppInterop.Runtime;
using UnityEngine;
using UnityEngine.Bindings;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;
using UnityEngine.UI;

// La Peace mode (DiffData == 4) Sweet Madame Cooking System & "Yummy" Achievement:
//  - Replaces the 2 kitchen potted plants (floor pot SW_BigPlant2_Pot & stool pot West_Stool2_Pot)
//    with 2 pickable Sweet Flowers (Sweet Flower.blend).
//  - Spawns 2 pickable Fowl (thit gia cam.blend) at randomized positions inside the upper fridge compartment.
//  - Places the empty plate (plate mesh from ga nau hoa ngot.blend) on the kitchen counter left of the sink.
//  - Player picks up 2 Fowl + 2 Sweet Flowers and places them onto the plate (no item-name captions on pickup).
//  - Once 2 Fowl + 2 Sweet Flowers are on the plate, the plate becomes pickable (dropping via Space returns
//    any cooking item cleanly to its origin, and dropping the plate/Sweet Madame returns it to the counter).
//  - Open oven door (Stove_OvenDoor) -> place assembled plate inside -> close oven door ->
//    oven glass glows bright yellow + ticking sound for 60 seconds -> glass restores + "TING!" bell ->
//    dish transforms into full cooked Sweet Madame (ga nau hoa ngot.blend).
//  - Pick up cooked Sweet Madame and give to Citlali with bottom caption "Give Sweet Madame to Citlali" ->
//    unlocks "Yummy" achievement and triggers Citlali's 3s Standby happy expression + permanent smile!
internal static class MiSideCooking
{
    internal enum CookingAction
    {
        None,
        PickFlower0,
        PickFlower1,
        PickFowl0,
        PickFowl1,
        PlaceIngredientOnPlate,
        PickAssembledPlate,
        PlacePlateInOven,
        PickCookedDish,
        GiveToCitlali
    }

    private enum HeldKind
    {
        None,
        Flower0,
        Flower1,
        Fowl0,
        Fowl1,
        RawPlate,
        CookedDish
    }

    private enum DishStage
    {
        OnCounterAssembling,
        HeldRaw,
        InOvenRawOrBaking,
        InOvenCooked,
        HeldCooked,
        OnCounterCooked,
        GivenToCitlali
    }

    private sealed class CookAsset
    {
        internal Texture2D FlowerTex;
        internal Texture2D FowlTex;
        internal Texture2D DishTex;
        internal Texture2D GivePromptTex;
        internal Texture2D OvenCleanPromptTex;
        internal Mesh FlowerMesh;
        internal Mesh FowlMesh;
        internal Mesh PlateMesh;
        internal Mesh SweetMadameMesh;
        internal AudioClip OvenTickClip;
        internal AudioClip OvenTingClip;
    }

    // Exact kitchen coordinates (aligned with Export-KitchenFull.py)
    private static readonly Vector3 FloorPotPos = new Vector3(6.936f, 13.62f, -0.928f);
    private static readonly Vector3 StoolPotPos = new Vector3(7.020f, 14.96f, 7.661f);
    private static readonly Vector3 CounterPlatePos = new Vector3(18.45f, 15.226f, 7.88f);
    private static readonly Vector3 OvenRackPos = new Vector3(18.364f, 13.805f, -0.370f);
    private static readonly Vector3 OvenLightPos = new Vector3(18.18f, 14.16f, -0.370f);

    private const float BakeDurationSec = 60.0f;
    private const float MaxInteractDist = 5.2f;
    private const float GiveCitlaliMaxDist = 4.4f;

    internal static Action<string> Log;

    private static CookAsset asset;
    private static bool loadAttempted;
    private static int activeSceneHandle = int.MinValue;
    private static bool spawnedForScene;

    private static GameObject rootGo;
    private static readonly List<Material> OwnedMats = new List<Material>();
    private static bool usedFallbackMats;
    private static Material flowerMat, fowlMat, dishMat;
    private static Material ovenGlowMat;

    // World objects & colliders
    private static readonly GameObject[] FlowerGos = new GameObject[2];
    private static readonly Collider[] FlowerCols = new Collider[2];
    private static readonly Vector3[] FlowerHomePos = new Vector3[2];
    private static readonly Quaternion[] FlowerHomeRot = new Quaternion[2];
    private static readonly bool[] FlowerPlaced = new bool[2];

    private static readonly GameObject[] FowlGos = new GameObject[2];
    private static readonly Collider[] FowlCols = new Collider[2];
    private static readonly Vector3[] FowlHomePos = new Vector3[2];
    private static readonly Quaternion[] FowlHomeRot = new Quaternion[2];
    private static readonly bool[] FowlPlaced = new bool[2];

    private static GameObject plateGo;
    private static Collider plateCol;
    private static GameObject sweetMadameChildGo;
    private static GameObject ovenInteractGo;
    private static Collider ovenInteractCol;

    // Oven glow & audio
    private static MeshRenderer ovenDoorRenderer;
    private static Material[] ovenDoorOrigMats;
    private static bool ovenGlowActive;
    private static Light ovenGlowLight;
    private static AudioSource ovenTickSource;
    private static AudioSource ovenTingSource;
    private static bool ovenTickPausedByMenu;

    // Runtime state
    private static HeldKind held = HeldKind.None;
    private static DishStage stage = DishStage.OnCounterAssembling;
    private static int placedFowlCount;
    private static int placedFlowerCount;
    private static float bakeElapsed;
    private static bool ovenDoorLockedForBake;
    private static PickUp cachedPickUp;
    private static Camera lastGameplayCam;

    // Bottom-center "Give Sweet Madame to Citlali" prompt UI
    private static GameObject givePromptGo;
    private static bool givePromptVisible;

    // Temporary bottom-center "I need to clean out what's in the oven first" prompt UI
    private static GameObject ovenCleanPromptGo;
    private static CanvasGroup ovenCleanPromptGroup;
    private static float ovenCleanPromptTimer;
    private const float OvenCleanPromptDuration = 2.4f;

    internal static bool IsHoldingAnyItem => held != HeldKind.None;
    internal static bool IsOvenDoorLocked => ovenDoorLockedForBake;

    internal static bool IsLaPeaceActive()
    {
        var sc = SceneManager.GetActiveScene();
        return sc.IsValid() && sc.name == "Scene" && PlayerPrefs.GetInt("DiffData", 0) == 4;
    }

    private static unsafe AudioClip CreateMonoClipNoSpan(string clipName, float[] pcm, int sampleRate)
    {
        var clip = AudioClip.Construct_Internal();
        if (clip == null) return null;
        clip.hideFlags = HideFlags.HideAndDontSave;
        fixed (char* nptr = clipName)
        {
            var nspan = new ManagedSpanWrapper(nptr, clipName.Length);
            AudioClip.CreateUserSound_Injected(clip.m_CachedPtr, ref nspan, pcm.Length, 1, sampleRate, false);
        }
        fixed (float* pptr = pcm)
        {
            var dspan = new ManagedSpanWrapper(pptr, pcm.Length);
            AudioClip.SetData_Injected(clip.m_CachedPtr, ref dspan, 0);
        }
        return clip;
    }

    private static unsafe Texture2D ReadTexture(BinaryReader r, string name, bool clamp)
    {
        int w = r.ReadInt32();
        int h = r.ReadInt32();
        int len = r.ReadInt32();
        byte[] raw = r.ReadBytes(len);
        if (raw.Length != len) throw new EndOfStreamException("Truncated cooking texture " + name);
        var tex = new Texture2D(w, h, TextureFormat.RGBA32, false)
        {
            name = "MiSide_CookTex_" + name,
            wrapMode = clamp ? TextureWrapMode.Clamp : TextureWrapMode.Repeat,
            filterMode = FilterMode.Bilinear,
            hideFlags = HideFlags.HideAndDontSave
        };
        fixed (byte* ptr = raw)
            tex.LoadRawTextureData((IntPtr)ptr, raw.Length);
        tex.Apply(false, false);
        return tex;
    }

    private static Mesh ReadDoubleSidedMesh(BinaryReader r, string name)
    {
        int vc = r.ReadInt32();
        var vp = new Vector3[vc];
        var vn = new Vector3[vc];
        var vu = new Vector2[vc];
        for (int i = 0; i < vc; i++) vp[i] = new Vector3(r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
        for (int i = 0; i < vc; i++) vn[i] = new Vector3(r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
        for (int i = 0; i < vc; i++) vu[i] = new Vector2(r.ReadSingle(), r.ReadSingle());

        // Double-sided so thin petals/plate rims never disappear from any viewing angle
        var p2 = new Vector3[vc * 2];
        var n2 = new Vector3[vc * 2];
        var u2 = new Vector2[vc * 2];
        var t2 = new int[vc * 2];
        for (int i = 0; i < vc; i++)
        {
            p2[i] = vp[i];
            n2[i] = vn[i];
            u2[i] = vu[i];
            p2[vc + i] = vp[i];
            n2[vc + i] = -vn[i];
            u2[vc + i] = vu[i];
        }
        for (int i = 0; i < vc; i += 3)
        {
            t2[i] = i;
            t2[i + 1] = i + 1;
            t2[i + 2] = i + 2;
            t2[vc + i] = vc + i;
            t2[vc + i + 1] = vc + i + 2;
            t2[vc + i + 2] = vc + i + 1;
        }

        var m = new Mesh { name = "MiSide_CookMesh_" + name, hideFlags = HideFlags.HideAndDontSave };
        m.vertices = p2;
        m.normals = n2;
        m.uv = u2;
        m.triangles = t2;
        m.RecalculateBounds();
        return m;
    }

    private static string ReadStr(BinaryReader r)
    {
        int n = r.ReadInt32();
        return Encoding.UTF8.GetString(r.ReadBytes(n));
    }

    private static bool EnsureAssetLoaded()
    {
        if (asset != null) return true;
        if (loadAttempted) return false;
        loadAttempted = true;

        string path = Path.Combine(Paths.PluginPath, "CitlaliMod", "miside-cooking-items.bin");
        if (!File.Exists(path))
        {
            Log?.Invoke("[Cooking] Missing payload: " + path);
            return false;
        }

        try
        {
            var a = new CookAsset();
            using (var r = CitlaliAnimExtras.OpenPayloadReader(path))
            {
                string magic = Encoding.ASCII.GetString(r.ReadBytes(8));
                if (magic != "MICKOK01")
                    throw new InvalidDataException("Bad MICKOK01 magic: " + magic);

                int texCount = r.ReadInt32();
                for (int i = 0; i < texCount; i++)
                {
                    string nm = ReadStr(r);
                    var tex = ReadTexture(r, nm, nm == "GivePrompt" || nm == "OvenCleanPrompt");
                    if (nm == "SweetFlower") a.FlowerTex = tex;
                    else if (nm == "Fowl") a.FowlTex = tex;
                    else if (nm == "FoodPlate") a.DishTex = tex;
                    else if (nm == "GivePrompt") a.GivePromptTex = tex;
                    else if (nm == "OvenCleanPrompt") a.OvenCleanPromptTex = tex;
                }

                int meshCount = r.ReadInt32();
                for (int i = 0; i < meshCount; i++)
                {
                    string nm = ReadStr(r);
                    int _texIdx = r.ReadInt32();
                    var m = ReadDoubleSidedMesh(r, nm);
                    if (nm == "SweetFlower") a.FlowerMesh = m;
                    else if (nm == "Fowl") a.FowlMesh = m;
                    else if (nm == "EmptyPlate") a.PlateMesh = m;
                    else if (nm == "SweetMadame") a.SweetMadameMesh = m;
                }

                int audCount = r.ReadInt32();
                for (int i = 0; i < audCount; i++)
                {
                    string nm = ReadStr(r);
                    int sr = r.ReadInt32();
                    int samples = r.ReadInt32();
                    var pcm = new float[samples];
                    byte[] raw = r.ReadBytes(samples * 4);
                    Buffer.BlockCopy(raw, 0, pcm, 0, raw.Length);
                    var clip = CreateMonoClipNoSpan("MiSide_" + nm, pcm, sr);
                    if (nm == "OvenTickLoop") a.OvenTickClip = clip;
                    else if (nm == "OvenTing") a.OvenTingClip = clip;
                }
            }
            asset = a;
            Log?.Invoke("[Cooking] Loaded miside-cooking-items.bin (MICKOK01) cleanly.");
            return true;
        }
        catch (Exception ex)
        {
            Log?.Invoke("[Cooking] Failed loading miside-cooking-items.bin: " + ex);
            return false;
        }
    }

    private static Material CreateCutoutFlowerMaterial(Texture2D tex, string name)
    {
        // Sweet Flower uses alpha-masked petal/leaf cards -> MUST use an AlphaTest/Cutout shader so transparent pixels are discarded!
        Material cutoutTpl = null;
        if (MiSideEnvironment.Materials != null)
        {
            if (!MiSideEnvironment.Materials.TryGetValue("DecorRedFlower Cutout", out cutoutTpl) || cutoutTpl == null)
                MiSideEnvironment.Materials.TryGetValue("DecorVasePlant Cutout", out cutoutTpl);
        }
        Material mat;
        if (cutoutTpl != null)
        {
            mat = new Material(cutoutTpl) { name = "MiSide_CookCutout_" + name, hideFlags = HideFlags.HideAndDontSave };
            if (tex != null)
            {
                if (mat.HasProperty("_MainTex")) { mat.SetTexture("_MainTex", tex); mat.SetTextureScale("_MainTex", Vector2.one); mat.SetTextureOffset("_MainTex", Vector2.zero); }
                if (mat.HasProperty("_BaseMap")) mat.SetTexture("_BaseMap", tex);
            }
            if (mat.HasProperty("_Color")) mat.SetColor("_Color", Color.white);
            if (mat.HasProperty("_BaseColor")) mat.SetColor("_BaseColor", Color.white);
            if (mat.HasProperty("_Cutoff")) mat.SetFloat("_Cutoff", 0.45f);
            if (mat.HasProperty("_Cull")) mat.SetFloat("_Cull", 0f);
            OwnedMats.Add(mat);
            return mat;
        }
        var sh = Shader.Find("Standard") ?? Shader.Find("Unlit/Transparent Cutout");
        mat = new Material(sh) { name = "MiSide_CookCutoutFallback_" + name, hideFlags = HideFlags.HideAndDontSave };
        if (tex != null && mat.HasProperty("_MainTex")) mat.SetTexture("_MainTex", tex);
        if (mat.HasProperty("_Mode")) mat.SetFloat("_Mode", 1f);
        if (mat.HasProperty("_Cutoff")) mat.SetFloat("_Cutoff", 0.45f);
        if (mat.HasProperty("_Glossiness")) mat.SetFloat("_Glossiness", 0.10f);
        if (mat.HasProperty("_Metallic")) mat.SetFloat("_Metallic", 0f);
        mat.SetOverrideTag("RenderType", "TransparentCutout");
        mat.EnableKeyword("_ALPHATEST_ON");
        mat.DisableKeyword("_ALPHABLEND_ON");
        mat.DisableKeyword("_ALPHAPREMULTIPLY_ON");
        mat.renderQueue = 2450;
        OwnedMats.Add(mat);
        return mat;
    }

    private static Material CreateItemMaterial(Texture2D tex, string name, out bool fallback)
    {
        var mat = MiSideVisuals.CloneCitlaliShadingMaterial("cloth", tex, "MiSide_CookMat_" + name, 0.25f);
        if (mat != null)
        {
            fallback = false;
            OwnedMats.Add(mat);
            return mat;
        }
        fallback = true;
        var sh = Shader.Find("Standard") ?? Shader.Find("Unlit/Texture");
        mat = new Material(sh) { name = "MiSide_CookFallback_" + name, hideFlags = HideFlags.HideAndDontSave };
        if (tex != null && mat.HasProperty("_MainTex")) mat.SetTexture("_MainTex", tex);
        if (mat.HasProperty("_Glossiness")) mat.SetFloat("_Glossiness", 0.15f);
        if (mat.HasProperty("_Metallic")) mat.SetFloat("_Metallic", 0f);
        OwnedMats.Add(mat);
        return mat;
    }

    private static Material GetOvenGlowMaterial()
    {
        if (ovenGlowMat != null) return ovenGlowMat;
        var sh = Shader.Find("Unlit/Color") ?? Shader.Find("Sprites/Default") ?? Shader.Find("Standard");
        ovenGlowMat = new Material(sh) { name = "MiSide_OvenBakeYellowGlow", hideFlags = HideFlags.HideAndDontSave };
        Color brightYellow = new Color(1.00f, 0.86f, 0.22f, 0.96f);
        if (ovenGlowMat.HasProperty("_Color")) ovenGlowMat.SetColor("_Color", brightYellow);
        if (ovenGlowMat.HasProperty("_EmissionColor"))
        {
            ovenGlowMat.EnableKeyword("_EMISSION");
            ovenGlowMat.SetColor("_EmissionColor", brightYellow * 1.4f);
        }
        OwnedMats.Add(ovenGlowMat);
        return ovenGlowMat;
    }

    private static void TryUpgradeFallbackMaterials()
    {
        if (!usedFallbackMats || !MiSideVisuals.HasCitlaliShadingTemplates || asset == null) return;
        usedFallbackMats = false;
        flowerMat = CreateCutoutFlowerMaterial(asset.FlowerTex, "SweetFlower");
        fowlMat = CreateItemMaterial(asset.FowlTex, "Fowl", out _);
        dishMat = CreateItemMaterial(asset.DishTex, "FoodPlate", out _);

        for (int i = 0; i < 2; i++)
        {
            if (FlowerGos[i] != null)
            {
                var mr = FlowerGos[i].GetComponent<MeshRenderer>();
                if (mr != null) mr.sharedMaterial = flowerMat;
            }
            if (FowlGos[i] != null)
            {
                var mr = FowlGos[i].GetComponent<MeshRenderer>();
                if (mr != null) mr.sharedMaterial = fowlMat;
            }
        }
        if (plateGo != null)
        {
            var mr = plateGo.GetComponent<MeshRenderer>();
            if (mr != null) mr.sharedMaterial = dishMat;
        }
        if (sweetMadameChildGo != null)
        {
            var mr = sweetMadameChildGo.GetComponent<MeshRenderer>();
            if (mr != null) mr.sharedMaterial = dishMat;
        }
    }

    private static GameObject BuildPropGo(string name, Mesh mesh, Material mat, Transform parent, Vector3 worldPos, Quaternion worldRot, Vector3 colCenter, Vector3 colSize, out BoxCollider col)
    {
        var go = new GameObject(name);
        go.transform.SetParent(parent, false);
        go.transform.position = worldPos;
        go.transform.rotation = worldRot;
        go.transform.localScale = Vector3.one;
        go.AddComponent<MeshFilter>().sharedMesh = mesh;
        var mr = go.AddComponent<MeshRenderer>();
        mr.sharedMaterial = mat;
        mr.shadowCastingMode = ShadowCastingMode.On;
        mr.receiveShadows = true;
        col = go.AddComponent<BoxCollider>();
        col.center = colCenter;
        col.size = colSize;
        col.isTrigger = true; // Trigger so it never pushes player/Citlali while still hit by raycasts with QueryTriggerInteraction.Collide!
        return go;
    }

    private static void EnsureSpawned()
    {
        var scene = SceneManager.GetActiveScene();
        if (scene.handle != activeSceneHandle)
        {
            ResetScene();
            activeSceneHandle = scene.handle;
        }
        if (!IsLaPeaceActive()) return;
        if (spawnedForScene && rootGo != null) return;
        if (!EnsureAssetLoaded()) return;

        spawnedForScene = true;
        held = HeldKind.None;
        stage = DishStage.OnCounterAssembling;
        placedFowlCount = 0;
        placedFlowerCount = 0;
        bakeElapsed = 0f;
        ovenDoorLockedForBake = false;
        ovenGlowActive = false;
        ovenDoorRenderer = null;
        ovenDoorOrigMats = null;

        rootGo = new GameObject("MiSide_LaPeaceCooking");
        rootGo.transform.position = Vector3.zero;
        rootGo.transform.rotation = Quaternion.identity;

        flowerMat = CreateCutoutFlowerMaterial(asset.FlowerTex, "SweetFlower");
        bool fb1 = false;
        fowlMat = CreateItemMaterial(asset.FowlTex, "Fowl", out bool fb2);
        dishMat = CreateItemMaterial(asset.DishTex, "FoodPlate", out bool fb3);
        usedFallbackMats = fb1 || fb2 || fb3;

        // 1. Two Sweet Flowers replacing the 2 kitchen potted plants (floor pot + stool pot)
        FlowerHomePos[0] = FloorPotPos;
        FlowerHomePos[1] = StoolPotPos;
        FlowerHomeRot[0] = Quaternion.Euler(0f, 35f, 0f);
        FlowerHomeRot[1] = Quaternion.Euler(0f, 145f, 0f);
        for (int i = 0; i < 2; i++)
        {
            FlowerPlaced[i] = false;
            FlowerGos[i] = BuildPropGo(
                "MiSide_SweetFlower_" + (i + 1),
                asset.FlowerMesh, flowerMat, rootGo.transform,
                FlowerHomePos[i], FlowerHomeRot[i],
                new Vector3(0f, 0.52f, 0f), new Vector3(0.70f, 1.05f, 0.70f),
                out BoxCollider bc);
            FlowerCols[i] = bc;
        }

        // 2. Two Fowl spawned at RANDOMIZED non-overlapping positions inside the upper fridge compartment
        float[] shelfYs = { 16.185f, 16.608f };
        for (int i = 0; i < 2; i++)
        {
            FowlPlaced[i] = false;
            Vector3 chosen = new Vector3(17.35f, shelfYs[i], 13.25f);
            for (int attempt = 0; attempt < 16; attempt++)
            {
                float sy = shelfYs[UnityEngine.Random.Range(0, shelfYs.Length)];
                float rx = UnityEngine.Random.Range(17.02f, 17.68f);
                float rz = UnityEngine.Random.Range(13.04f, 13.46f);
                var cand = new Vector3(rx, sy, rz);
                if (i == 0 || Mathf.Abs(cand.y - FowlHomePos[0].y) > 0.2f ||
                    Vector2.Distance(new Vector2(cand.x, cand.z), new Vector2(FowlHomePos[0].x, FowlHomePos[0].z)) >= 0.36f)
                {
                    chosen = cand;
                    break;
                }
            }
            FowlHomePos[i] = chosen;
            FowlHomeRot[i] = Quaternion.Euler(0f, UnityEngine.Random.Range(0f, 360f), 0f);
            FowlGos[i] = BuildPropGo(
                "MiSide_Fowl_" + (i + 1),
                asset.FowlMesh, fowlMat, rootGo.transform,
                FowlHomePos[i], FowlHomeRot[i],
                new Vector3(0f, 0.16f, 0f), new Vector3(0.42f, 0.36f, 0.64f),
                out BoxCollider bc);
            FowlCols[i] = bc;
        }

        // 3. Empty Plate on the kitchen counter (blue-circled spot left of sink) + hidden cooked SweetMadame child
        plateGo = BuildPropGo(
            "MiSide_CookingPlate",
            asset.PlateMesh, dishMat, rootGo.transform,
            CounterPlatePos, Quaternion.identity,
            new Vector3(0f, 0.14f, 0f), new Vector3(1.12f, 0.30f, 1.12f),
            out BoxCollider pCol);
        plateCol = pCol;

        sweetMadameChildGo = new GameObject("MiSide_SweetMadameFood");
        sweetMadameChildGo.transform.SetParent(plateGo.transform, false);
        sweetMadameChildGo.transform.localPosition = Vector3.zero;
        sweetMadameChildGo.transform.localRotation = Quaternion.identity;
        sweetMadameChildGo.transform.localScale = Vector3.one;
        sweetMadameChildGo.AddComponent<MeshFilter>().sharedMesh = asset.SweetMadameMesh;
        var smr = sweetMadameChildGo.AddComponent<MeshRenderer>();
        smr.sharedMaterial = dishMat;
        smr.shadowCastingMode = ShadowCastingMode.On;
        smr.receiveShadows = true;
        sweetMadameChildGo.SetActive(false);

        // 4. Oven rack interact collider + oven glow light + oven tick & ting 3D audio sources
        ovenInteractGo = new GameObject("MiSide_OvenRackInteract");
        ovenInteractGo.transform.SetParent(rootGo.transform, false);
        ovenInteractGo.transform.position = OvenRackPos;
        var obc = ovenInteractGo.AddComponent<BoxCollider>();
        obc.center = new Vector3(0f, 0.25f, 0f);
        obc.size = new Vector3(1.45f, 0.85f, 1.45f);
        obc.isTrigger = true;
        ovenInteractCol = obc;

        var lightGo = new GameObject("MiSide_OvenBakeLight");
        lightGo.transform.SetParent(rootGo.transform, false);
        lightGo.transform.position = OvenLightPos;
        ovenGlowLight = lightGo.AddComponent<Light>();
        ovenGlowLight.type = LightType.Point;
        ovenGlowLight.color = new Color(1.00f, 0.82f, 0.24f);
        ovenGlowLight.intensity = 1.9f;
        ovenGlowLight.range = 4.6f;
        ovenGlowLight.shadows = LightShadows.None;
        ovenGlowLight.enabled = false;

        ovenTickSource = CreateOvenAudioSource(rootGo.transform, "MiSide_OvenTickAudio", asset.OvenTickClip, true, 0.55f);
        ovenTingSource = CreateOvenAudioSource(rootGo.transform, "MiSide_OvenTingAudio", asset.OvenTingClip, false, 0.92f);

        Log?.Invoke("[Cooking] Spawned La Peace cooking items: 2 Sweet Flowers in kitchen pots, 2 randomized Fowls in upper fridge (" +
            FowlHomePos[0].ToString("F2") + ", " + FowlHomePos[1].ToString("F2") + "), Empty Plate at " + CounterPlatePos.ToString("F2") + ".");
    }

    private static AudioSource CreateOvenAudioSource(Transform parent, string name, AudioClip clip, bool loop, float vol)
    {
        var go = new GameObject(name);
        go.transform.SetParent(parent, false);
        go.transform.position = OvenRackPos;
        var src = go.AddComponent<AudioSource>();
        src.clip = clip;
        src.playOnAwake = false;
        src.loop = loop;
        src.spatialBlend = 0.85f;
        src.rolloffMode = AudioRolloffMode.Linear;
        src.minDistance = 2.5f;
        src.maxDistance = 20.0f;
        src.volume = vol;
        return src;
    }

    private static PickUp GetPickUp()
    {
        if (cachedPickUp == null) cachedPickUp = Fast.Find<PickUp>();
        return cachedPickUp;
    }

    private static bool IsPlayerHoldingGrannyOrKnife()
    {
        if (MiSideEnvironment.IsHoldingKitchenKnife || MiSideLivingRoomTV.IsHoldingRemote) return true;
        var p = GetPickUp();
        if (p == null) return false;
        if (p.melon != null && p.melon.activeInHierarchy) return true;
        if (p.dropObjectButton != null && p.dropObjectButton.activeInHierarchy) return true;
        return p.dropObject;
    }

    private static void PlayPickupSfx(Vector3 atPos)
    {
        var p = GetPickUp();
        if (p != null && p.plockaUppObject != null)
            AudioSource.PlayClipAtPoint(p.plockaUppObject, atPos, 0.80f);
    }

    private static void ReturnHeldItemToOrigin()
    {
        if (held == HeldKind.None || rootGo == null) return;
        switch (held)
        {
            case HeldKind.Flower0:
            case HeldKind.Flower1:
            {
                int i = held == HeldKind.Flower0 ? 0 : 1;
                var go = FlowerGos[i];
                if (go != null)
                {
                    go.transform.SetParent(rootGo.transform, false);
                    go.transform.position = FlowerHomePos[i];
                    go.transform.rotation = FlowerHomeRot[i];
                    go.transform.localScale = Vector3.one;
                }
                if (FlowerCols[i] != null) FlowerCols[i].enabled = true;
                break;
            }
            case HeldKind.Fowl0:
            case HeldKind.Fowl1:
            {
                int i = held == HeldKind.Fowl0 ? 0 : 1;
                var go = FowlGos[i];
                if (go != null)
                {
                    go.transform.SetParent(rootGo.transform, false);
                    go.transform.position = FowlHomePos[i];
                    go.transform.rotation = FowlHomeRot[i];
                    go.transform.localScale = Vector3.one;
                }
                if (FowlCols[i] != null) FowlCols[i].enabled = true;
                break;
            }
            case HeldKind.RawPlate:
            {
                if (plateGo != null)
                {
                    plateGo.transform.SetParent(rootGo.transform, false);
                    plateGo.transform.position = CounterPlatePos;
                    plateGo.transform.rotation = Quaternion.identity;
                    plateGo.transform.localScale = Vector3.one;
                }
                if (plateCol != null) plateCol.enabled = true;
                stage = DishStage.OnCounterAssembling;
                break;
            }
            case HeldKind.CookedDish:
            {
                // User spec: dropping cooked Sweet Madame snaps it back to the kitchen counter spot!
                if (plateGo != null)
                {
                    plateGo.transform.SetParent(rootGo.transform, false);
                    plateGo.transform.position = CounterPlatePos;
                    plateGo.transform.rotation = Quaternion.identity;
                    plateGo.transform.localScale = Vector3.one;
                }
                if (plateCol != null) plateCol.enabled = true;
                stage = DishStage.OnCounterCooked;
                break;
            }
        }
        held = HeldKind.None;
        SetGivePromptVisible(false);
    }

    private static void SetOvenGlowVisual(bool glowing)
    {
        if (ovenGlowActive == glowing) return;
        if (ovenDoorRenderer == null)
        {
            ovenDoorRenderer = MiSideEnvironment.GetKitchenDoorRenderer("Stove_OvenDoor");
            if (ovenDoorRenderer != null)
            {
                var sm = ovenDoorRenderer.sharedMaterials;
                ovenDoorOrigMats = new Material[sm.Length];
                for (int i = 0; i < sm.Length; i++) ovenDoorOrigMats[i] = sm[i];
            }
        }
        if (ovenDoorRenderer != null && ovenDoorOrigMats != null && ovenDoorOrigMats.Length >= 2)
        {
            if (glowing)
            {
                var mats = new Material[ovenDoorOrigMats.Length];
                var glow = GetOvenGlowMaterial();
                for (int i = 0; i < mats.Length; i++)
                    mats[i] = (i >= 1) ? glow : ovenDoorOrigMats[i]; // submesh 1 = Stove Glass, submesh 2 = MonitorGlass 1
                ovenDoorRenderer.sharedMaterials = mats;
            }
            else
            {
                ovenDoorRenderer.sharedMaterials = ovenDoorOrigMats;
            }
        }
        if (ovenGlowLight != null) ovenGlowLight.enabled = false;
        ovenGlowActive = glowing;
    }

    private static void EnsureGivePromptUI()
    {
        if (givePromptGo != null) return;
        if (asset == null || asset.GivePromptTex == null) return;

        Transform canvasParent = null;
        var p = GetPickUp();
        if (p != null && p.mittenRing != null && p.mittenRing.transform.parent != null)
            canvasParent = p.mittenRing.transform.parent;
        if (canvasParent == null)
        {
            var rts = Resources.FindObjectsOfTypeAll(Il2CppType.Of<RectTransform>());
            if (rts != null)
            {
                for (int i = 0; i < rts.Length; i++)
                {
                    var rt = rts[i]?.TryCast<RectTransform>();
                    if (rt != null && rt.gameObject != null && rt.gameObject.scene.handle == activeSceneHandle &&
                        string.Equals(rt.name, "See_ObjectRing", StringComparison.Ordinal) && rt.parent != null)
                    {
                        canvasParent = rt.parent;
                        break;
                    }
                }
            }
        }
        if (canvasParent == null) return;

        givePromptGo = new GameObject("MiSide_GiveSweetMadamePrompt");
        givePromptGo.layer = canvasParent.gameObject.layer;
        givePromptGo.transform.SetParent(canvasParent, false);
        var grt = givePromptGo.AddComponent<RectTransform>();
        grt.anchorMin = new Vector2(0.5f, 0.5f);
        grt.anchorMax = new Vector2(0.5f, 0.5f);
        grt.pivot = new Vector2(0.5f, 0.5f);
        grt.anchoredPosition = new Vector2(0f, -152f); // Identical to "eat" & temporary prompts
        grt.localScale = Vector3.one;

        const float h = 34.0f;
        float w = h * ((float)asset.GivePromptTex.width / Mathf.Max(1f, (float)asset.GivePromptTex.height));
        grt.sizeDelta = new Vector2(w, h);
        var raw = givePromptGo.AddComponent<RawImage>();
        raw.texture = asset.GivePromptTex;
        raw.color = Color.white;
        raw.raycastTarget = false;
        givePromptGo.SetActive(false);
        givePromptVisible = false;
    }

    private static void SetGivePromptVisible(bool visible)
    {
        if (visible) EnsureGivePromptUI();
        if (givePromptGo == null) return;
        if (givePromptVisible != visible)
        {
            givePromptVisible = visible;
            givePromptGo.SetActive(visible);
        }
    }

    private static void ShowOvenCleanPrompt()
    {
        if (asset == null || asset.OvenCleanPromptTex == null) return;
        if (ovenCleanPromptGo == null)
        {
            Transform canvasParent = null;
            var p = GetPickUp();
            if (p != null && p.mittenRing != null && p.mittenRing.transform.parent != null)
                canvasParent = p.mittenRing.transform.parent;
            if (canvasParent == null)
            {
                var rts = Resources.FindObjectsOfTypeAll(Il2CppType.Of<RectTransform>());
                if (rts != null)
                {
                    for (int i = 0; i < rts.Length; i++)
                    {
                        var rt = rts[i]?.TryCast<RectTransform>();
                        if (rt != null && rt.gameObject != null && rt.gameObject.scene.handle == activeSceneHandle &&
                            string.Equals(rt.name, "See_ObjectRing", StringComparison.Ordinal) && rt.parent != null)
                        {
                            canvasParent = rt.parent;
                            break;
                        }
                    }
                }
            }
            if (canvasParent == null) return;

            ovenCleanPromptGo = new GameObject("MiSide_OvenCleanPrompt");
            ovenCleanPromptGo.layer = canvasParent.gameObject.layer;
            ovenCleanPromptGo.transform.SetParent(canvasParent, false);
            var rt2 = ovenCleanPromptGo.AddComponent<RectTransform>();
            rt2.anchorMin = new Vector2(0.5f, 0.5f);
            rt2.anchorMax = new Vector2(0.5f, 0.5f);
            rt2.pivot = new Vector2(0.5f, 0.5f);
            rt2.anchoredPosition = new Vector2(0f, -152f); // Identical size & Y position to all other bottom prompts
            rt2.localScale = Vector3.one;

            const float h = 34.0f;
            float w = h * ((float)asset.OvenCleanPromptTex.width / Mathf.Max(1f, (float)asset.OvenCleanPromptTex.height));
            rt2.sizeDelta = new Vector2(w, h);
            var raw = ovenCleanPromptGo.AddComponent<RawImage>();
            raw.texture = asset.OvenCleanPromptTex;
            raw.color = Color.white;
            raw.raycastTarget = false;

            ovenCleanPromptGroup = ovenCleanPromptGo.AddComponent<CanvasGroup>();
            ovenCleanPromptGroup.interactable = false;
            ovenCleanPromptGroup.blocksRaycasts = false;
        }
        ovenCleanPromptGroup.alpha = 1f;
        ovenCleanPromptGo.SetActive(true);
        ovenCleanPromptTimer = OvenCleanPromptDuration;
    }

    private static void TickOvenCleanPrompt()
    {
        if (ovenCleanPromptTimer <= 0f || ovenCleanPromptGo == null || ovenCleanPromptGroup == null) return;
        ovenCleanPromptTimer -= Time.unscaledDeltaTime;
        if (ovenCleanPromptTimer <= 0f)
        {
            ovenCleanPromptTimer = 0f;
            ovenCleanPromptGroup.alpha = 0f;
            ovenCleanPromptGo.SetActive(false);
        }
        else if (ovenCleanPromptTimer < 0.35f)
        {
            ovenCleanPromptGroup.alpha = Mathf.Clamp01(ovenCleanPromptTimer / 0.35f);
        }
        else
        {
            ovenCleanPromptGroup.alpha = 1f;
        }
    }

    private static bool HasForeignObjectInOven()
    {
        // Oven cavity interior bounds: X=[17.45..19.22], Y=[13.52..14.74], Z=[-1.20..+0.46]
        var cols = Physics.OverlapBox(
            new Vector3(18.34f, 14.13f, -0.37f),
            new Vector3(0.84f, 0.56f, 0.78f),
            Quaternion.identity, -1, QueryTriggerInteraction.Collide);
        if (cols == null || cols.Length == 0) return false;

        CitlaliLaPeace.TryGetPocketRig(out _, out Collider citCol);
        for (int i = 0; i < cols.Length; i++)
        {
            var c = cols[i];
            if (c == null || !c.enabled || !c.gameObject.activeInHierarchy) continue;
            if (rootGo != null && c.transform.IsChildOf(rootGo.transform)) continue;
            if (citCol != null && c == citCol) continue;

            string nm = c.gameObject.name;
            if (nm == "Player" || nm.StartsWith("MiSide_KitchenDecor", StringComparison.Ordinal) ||
                nm.StartsWith("MiSide_KitchenDoor", StringComparison.Ordinal) ||
                nm.StartsWith("MiSide_KitchenKnife", StringComparison.Ordinal) ||
                nm.StartsWith("MiSide_KitchenCutBoard", StringComparison.Ordinal) ||
                nm.StartsWith("MiSide_KitchenPlant", StringComparison.Ordinal))
                continue;
            if (c.transform.root != null && c.transform.root.name == "Player") continue;
            if (c.transform.root != null && c.transform.root.name.StartsWith("Citlali", StringComparison.Ordinal)) continue;

            // Any Granny pickup or dropped item inside the oven has a Rigidbody (or belongs to a Granny item prefab)
            bool hasRb = c.attachedRigidbody != null || c.GetComponentInParent<Rigidbody>() != null;
            if (hasRb)
            {
                Log?.Invoke("[Cooking] Oven occupied by '" + nm + "' -> blocking raw plate placement.");
                return true;
            }
            if (!c.isTrigger &&
                (nm.Contains("PL1") || nm.Contains("PL2") || nm.Contains("PL3") || nm.Contains("PL4") || nm.Contains("PL5") ||
                 nm.Contains("Wrench") || nm.Contains("WheelCrank") || nm.Contains("Key") || nm.Contains("Melon") ||
                 nm.Contains("Shotgun") || nm.Contains("Battery") || nm.Contains("Meat") || nm.Contains("Hammer") ||
                 nm.Contains("Pliers") || nm.Contains("Teddy") || nm.Contains("Padlock") || nm.Contains("SparkPlug") ||
                 nm.Contains("BirdSeed") || nm.Contains("Remote") || nm.Contains("CodePlatta") || nm.Contains("Book")))
            {
                Log?.Invoke("[Cooking] Oven occupied by pickup '" + nm + "' -> blocking raw plate placement.");
                return true;
            }
        }
        return false;
    }

    private static bool IsAimingAtCitlali(Camera cam)
    {
        if (cam == null) return false;
        // User spec: cannot give Sweet Madame to Citlali during Citlali_Idle_Show_01 or Citlali_Idle_Show_02!
        if (CitlaliLaPeace.IsInIdleShow) return false;
        if (!CitlaliLaPeace.TryGetPosition(out Vector3 citPos)) return false;

        Vector3 aimCenter = citPos + new Vector3(0f, 2.75f, 0f);
        Vector3 toCit = aimCenter - cam.transform.position;
        float dist = toCit.magnitude;
        if (dist > GiveCitlaliMaxDist || dist < 0.35f) return false;

        // Accept either direct ray hit on Citlali's BodyCollider OR close center-screen aim cone (< 24 deg)
        CitlaliLaPeace.TryGetPocketRig(out _, out Collider citCol);
        float angle = Vector3.Angle(cam.transform.forward, toCit);
        bool hitCitCol = false;
        var hits = Physics.RaycastAll(cam.transform.position, cam.transform.forward, GiveCitlaliMaxDist, -1, QueryTriggerInteraction.Collide);
        float blockerDist = float.MaxValue;
        if (hits != null)
        {
            for (int i = 0; i < hits.Length; i++)
            {
                var c = hits[i].collider;
                if (c == null) continue;
                if (citCol != null && c == citCol) { hitCitCol = true; continue; }
                if (c.isTrigger) continue;
                if (c.name == "Player" || c.transform.IsChildOf(cam.transform.root)) continue;
                if (hits[i].distance < blockerDist) blockerDist = hits[i].distance;
            }
        }
        return (hitCitCol || angle <= 24.0f) && dist < blockerDist + 0.55f;
    }

    internal static CookingAction FindLookedAction(Camera cam)
    {
        if (!spawnedForScene || rootGo == null || cam == null || !IsLaPeaceActive())
        {
            SetGivePromptVisible(false);
            return CookingAction.None;
        }
        if (Time.timeScale <= 0.01f || Cursor.visible || CitlaliAnimExtras.IsHitCameraActive)
        {
            SetGivePromptVisible(false);
            return CookingAction.None;
        }

        // Priority 1: Giving cooked Sweet Madame to Citlali
        if (held == HeldKind.CookedDish && IsAimingAtCitlali(cam))
        {
            SetGivePromptVisible(true);
            return CookingAction.GiveToCitlali;
        }
        SetGivePromptVisible(false);

        var hits = Physics.RaycastAll(cam.transform.position, cam.transform.forward, MaxInteractDist, -1, QueryTriggerInteraction.Collide);
        if (hits == null || hits.Length == 0) return CookingAction.None;

        CookingAction best = CookingAction.None;
        float bestDist = float.MaxValue;
        float blockerDist = float.MaxValue;
        bool holdingOther = IsPlayerHoldingGrannyOrKnife();
        bool holdingIngredient = held == HeldKind.Flower0 || held == HeldKind.Flower1 || held == HeldKind.Fowl0 || held == HeldKind.Fowl1;

        for (int i = 0; i < hits.Length; i++)
        {
            var col = hits[i].collider;
            if (col == null) continue;
            float d = hits[i].distance;

            CookingAction cand = CookingAction.None;
            if (col == FlowerCols[0] && !FlowerPlaced[0] && held == HeldKind.None && !holdingOther)
                cand = CookingAction.PickFlower0;
            else if (col == FlowerCols[1] && !FlowerPlaced[1] && held == HeldKind.None && !holdingOther)
                cand = CookingAction.PickFlower1;
            else if (col == FowlCols[0] && !FowlPlaced[0] && held == HeldKind.None && !holdingOther && MiSideEnvironment.IsKitchenDoorOpen("Fridge_DoorUp"))
                cand = CookingAction.PickFowl0;
            else if (col == FowlCols[1] && !FowlPlaced[1] && held == HeldKind.None && !holdingOther && MiSideEnvironment.IsKitchenDoorOpen("Fridge_DoorUp"))
                cand = CookingAction.PickFowl1;
            else if (col == plateCol)
            {
                if (stage == DishStage.OnCounterAssembling)
                {
                    if (holdingIngredient)
                        cand = CookingAction.PlaceIngredientOnPlate;
                    else if (held == HeldKind.None && !holdingOther && placedFowlCount >= 2 && placedFlowerCount >= 2)
                        cand = CookingAction.PickAssembledPlate;
                }
                else if (stage == DishStage.InOvenCooked && held == HeldKind.None && !holdingOther && MiSideEnvironment.IsKitchenDoorOpen("Stove_OvenDoor"))
                {
                    cand = CookingAction.PickCookedDish;
                }
                else if (stage == DishStage.OnCounterCooked && held == HeldKind.None && !holdingOther)
                {
                    cand = CookingAction.PickCookedDish;
                }
            }
            else if (col == ovenInteractCol)
            {
                if (held == HeldKind.RawPlate && MiSideEnvironment.IsKitchenDoorOpen("Stove_OvenDoor"))
                    cand = CookingAction.PlacePlateInOven;
                else if (stage == DishStage.InOvenCooked && held == HeldKind.None && !holdingOther && MiSideEnvironment.IsKitchenDoorOpen("Stove_OvenDoor"))
                    cand = CookingAction.PickCookedDish;
            }

            if (cand != CookingAction.None)
            {
                if (d < bestDist)
                {
                    bestDist = d;
                    best = cand;
                }
                continue;
            }

            if (col.isTrigger) continue;
            if (col.name == "Player" || col.transform.IsChildOf(cam.transform.root)) continue;
            if (d < blockerDist) blockerDist = d;
        }

        return (best != CookingAction.None && bestDist <= MaxInteractDist && bestDist < blockerDist + 0.14f)
            ? best : CookingAction.None;
    }

    internal static void ExecuteAction(CookingAction action, Camera cam)
    {
        if (action == CookingAction.None || rootGo == null) return;

        switch (action)
        {
            case CookingAction.PickFlower0:
            case CookingAction.PickFlower1:
            {
                int i = action == CookingAction.PickFlower0 ? 0 : 1;
                if (FlowerGos[i] == null || cam == null) return;
                held = i == 0 ? HeldKind.Flower0 : HeldKind.Flower1;
                if (FlowerCols[i] != null) FlowerCols[i].enabled = false;
                FlowerGos[i].transform.SetParent(cam.transform, false);
                PlayPickupSfx(FlowerHomePos[i]);
                break;
            }
            case CookingAction.PickFowl0:
            case CookingAction.PickFowl1:
            {
                int i = action == CookingAction.PickFowl0 ? 0 : 1;
                if (FowlGos[i] == null || cam == null) return;
                held = i == 0 ? HeldKind.Fowl0 : HeldKind.Fowl1;
                if (FowlCols[i] != null) FowlCols[i].enabled = false;
                FowlGos[i].transform.SetParent(cam.transform, false);
                PlayPickupSfx(FowlHomePos[i]);
                break;
            }
            case CookingAction.PlaceIngredientOnPlate:
            {
                if (plateGo == null) return;
                if (held == HeldKind.Fowl0 || held == HeldKind.Fowl1)
                {
                    int i = held == HeldKind.Fowl0 ? 0 : 1;
                    int slot = placedFowlCount;
                    FowlPlaced[i] = true;
                    placedFowlCount++;
                    var go = FowlGos[i];
                    if (go != null)
                    {
                        go.transform.SetParent(plateGo.transform, false);
                        go.transform.localPosition = slot == 0
                            ? new Vector3(-0.15f, 0.055f, -0.04f)
                            : new Vector3(+0.15f, 0.055f, +0.05f);
                        go.transform.localRotation = Quaternion.Euler(0f, slot == 0 ? 22f : -158f, 0f);
                        go.transform.localScale = Vector3.one * 0.78f;
                    }
                    if (FowlCols[i] != null) FowlCols[i].enabled = false;
                    held = HeldKind.None;
                    PlayPickupSfx(CounterPlatePos);
                    Log?.Invoke("[Cooking] Placed Fowl onto plate (" + placedFowlCount + "/2 fowl, " + placedFlowerCount + "/2 flowers).");
                }
                else if (held == HeldKind.Flower0 || held == HeldKind.Flower1)
                {
                    int i = held == HeldKind.Flower0 ? 0 : 1;
                    int slot = placedFlowerCount;
                    FlowerPlaced[i] = true;
                    placedFlowerCount++;
                    var go = FlowerGos[i];
                    if (go != null)
                    {
                        go.transform.SetParent(plateGo.transform, false);
                        go.transform.localPosition = slot == 0
                            ? new Vector3(-0.16f, 0.06f, +0.20f)
                            : new Vector3(+0.16f, 0.06f, -0.18f);
                        go.transform.localRotation = Quaternion.Euler(35f, slot == 0 ? 35f : 215f, 18f);
                        go.transform.localScale = Vector3.one * 0.42f;
                    }
                    if (FlowerCols[i] != null) FlowerCols[i].enabled = false;
                    held = HeldKind.None;
                    PlayPickupSfx(CounterPlatePos);
                    Log?.Invoke("[Cooking] Placed Sweet Flower onto plate (" + placedFowlCount + "/2 fowl, " + placedFlowerCount + "/2 flowers).");
                }
                break;
            }
            case CookingAction.PickAssembledPlate:
            {
                if (plateGo == null || cam == null) return;
                held = HeldKind.RawPlate;
                stage = DishStage.HeldRaw;
                if (plateCol != null) plateCol.enabled = false;
                plateGo.transform.SetParent(cam.transform, false);
                PlayPickupSfx(CounterPlatePos);
                Log?.Invoke("[Cooking] Picked up assembled raw Sweet Madame plate.");
                break;
            }
            case CookingAction.PlacePlateInOven:
            {
                if (plateGo == null) return;
                if (HasForeignObjectInOven())
                {
                    ShowOvenCleanPrompt();
                    return;
                }
                held = HeldKind.None;
                stage = DishStage.InOvenRawOrBaking;
                bakeElapsed = 0f;
                ovenDoorLockedForBake = false;
                plateGo.transform.SetParent(rootGo.transform, false);
                plateGo.transform.position = OvenRackPos;
                plateGo.transform.rotation = Quaternion.identity;
                plateGo.transform.localScale = Vector3.one;
                if (plateCol != null) plateCol.enabled = false;
                PlayPickupSfx(OvenRackPos);
                Log?.Invoke("[Cooking] Placed assembled plate into oven — close oven door to bake for 60s!");
                break;
            }
            case CookingAction.PickCookedDish:
            {
                if (plateGo == null || cam == null) return;
                held = HeldKind.CookedDish;
                stage = DishStage.HeldCooked;
                if (plateCol != null) plateCol.enabled = false;
                plateGo.transform.SetParent(cam.transform, false);
                PlayPickupSfx(plateGo.transform.position);
                Log?.Invoke("[Cooking] Picked up cooked Sweet Madame!");
                break;
            }
            case CookingAction.GiveToCitlali:
            {
                held = HeldKind.None;
                stage = DishStage.GivenToCitlali;
                SetGivePromptVisible(false);
                if (plateGo != null) plateGo.SetActive(false);
                if (CitlaliLaPeace.TryGetPosition(out Vector3 citPos))
                {
                    PlayPickupSfx(citPos + Vector3.up * 2.5f);
                    MiSideAchievements.PlayEatSound(citPos + Vector3.up * 2.5f);
                }
                else
                {
                    MiSideAchievements.PlayEatSound(cam != null ? cam.transform.position : Vector3.zero);
                }
                MiSideAchievements.UnlockYummy();
                CitlaliLaPeace.TriggerYummyReaction();
                Log?.Invoke("[Cooking] Gave Sweet Madame to Citlali -> Yummy + eat.wav!");
                break;
            }
        }
    }

    internal static void ForceDropOnPlayerKo()
    {
        if (held != HeldKind.None)
            ReturnHeldItemToOrigin();
        SetGivePromptVisible(false);
    }

    internal static void LateUpdateHeldPlate()
    {
        if ((held != HeldKind.RawPlate && held != HeldKind.CookedDish) || plateGo == null) return;
        var cam = lastGameplayCam ?? Camera.main;
        if (cam == null) return;
        // Always keep plate bottom parallel to ground (world +Y up), rotating ONLY around vertical world Y axis!
        plateGo.transform.rotation = Quaternion.Euler(0f, cam.transform.eulerAngles.y, 0f);
    }

    internal static void Tick(Camera cam)
    {
        EnsureSpawned();
        TickOvenCleanPrompt();
        if (!spawnedForScene || rootGo == null || !IsLaPeaceActive()) return;
        if (cam != null) lastGameplayCam = cam;

        TryUpgradeFallbackMaterials();

        // Pause oven ticking cleanly when Pause menu is open
        if (Time.timeScale <= 0.01f)
        {
            if (ovenTickSource != null && ovenTickSource.isPlaying)
            {
                ovenTickSource.Pause();
                ovenTickPausedByMenu = true;
            }
            return;
        }
        if (ovenTickPausedByMenu)
        {
            ovenTickPausedByMenu = false;
            if (ovenTickSource != null && ovenGlowActive)
                ovenTickSource.UnPause();
        }

        float dt = Mathf.Min(Time.deltaTime, 0.05f);

        // 1. Update held item transform & auto-return on Space or if player grabs a Granny item / knife
        if (held != HeldKind.None)
        {
            if (Input.GetKeyDown(KeyCode.Space) || IsPlayerHoldingGrannyOrKnife())
            {
                ReturnHeldItemToOrigin();
            }
            else if (cam != null)
            {
                float bob = Mathf.Sin(Time.time * 2.2f) * 0.008f;
                GameObject heldGo = null;
                Vector3 localPos = Vector3.zero;
                Quaternion localRot = Quaternion.identity;
                Vector3 localScale = Vector3.one;
                bool keepUprightPlate = false;

                switch (held)
                {
                    case HeldKind.Flower0:
                    case HeldKind.Flower1:
                        heldGo = FlowerGos[held == HeldKind.Flower0 ? 0 : 1];
                        localPos = new Vector3(0.36f, -0.34f + bob, 0.62f);
                        localRot = Quaternion.Euler(14f, -25f, 8f);
                        localScale = Vector3.one * 0.42f;
                        break;
                    case HeldKind.Fowl0:
                    case HeldKind.Fowl1:
                        heldGo = FowlGos[held == HeldKind.Fowl0 ? 0 : 1];
                        localPos = new Vector3(0.34f, -0.25f + bob, 0.58f);
                        localRot = Quaternion.Euler(10f, -32f, 6f);
                        localScale = Vector3.one * 0.62f;
                        break;
                    case HeldKind.RawPlate:
                    case HeldKind.CookedDish:
                        // Centered horizontally & slightly lowered (two-handed hold), bottom ALWAYS facing straight down!
                        heldGo = plateGo;
                        localPos = new Vector3(0f, -0.34f + bob, 0.72f);
                        localScale = Vector3.one * 0.44f;
                        keepUprightPlate = true;
                        break;
                }

                if (heldGo != null)
                {
                    if (heldGo.transform.parent != cam.transform)
                        heldGo.transform.SetParent(cam.transform, false);
                    heldGo.transform.localPosition = localPos;
                    heldGo.transform.localScale = localScale;
                    if (keepUprightPlate)
                        heldGo.transform.rotation = Quaternion.Euler(0f, cam.transform.eulerAngles.y, 0f);
                    else
                        heldGo.transform.localRotation = localRot;
                }
            }
        }

        // 2. Oven Baking State Machine (60 seconds; oven door LOCKS the moment it is closed until baking completes!)
        if (stage == DishStage.InOvenRawOrBaking)
        {
            if (!ovenDoorLockedForBake && MiSideEnvironment.IsKitchenDoorCommandedClosed("Stove_OvenDoor"))
                ovenDoorLockedForBake = true;

            bool ovenClosed = MiSideEnvironment.IsKitchenDoorClosed("Stove_OvenDoor");
            if (ovenClosed)
            {
                ovenDoorLockedForBake = true;
                SetOvenGlowVisual(true);
                if (ovenTickSource != null && !ovenTickSource.isPlaying)
                    ovenTickSource.Play();

                bakeElapsed += dt;
                if (bakeElapsed >= BakeDurationSec)
                {
                    stage = DishStage.InOvenCooked;
                    ovenDoorLockedForBake = false;
                    SetOvenGlowVisual(false);
                    if (ovenTickSource != null && ovenTickSource.isPlaying)
                        ovenTickSource.Stop();
                    if (ovenTingSource != null && asset != null && asset.OvenTingClip != null)
                        ovenTingSource.Play();

                    // Swap raw ingredients on plate -> full cooked Sweet Madame mesh!
                    for (int i = 0; i < 2; i++)
                    {
                        if (FlowerGos[i] != null) FlowerGos[i].SetActive(false);
                        if (FowlGos[i] != null) FowlGos[i].SetActive(false);
                    }
                    if (sweetMadameChildGo != null) sweetMadameChildGo.SetActive(true);
                    if (plateCol != null) plateCol.enabled = true;
                    Log?.Invoke("[Cooking] Oven baking complete (60s) -> TING! Oven door unlocked, Sweet Madame is ready!");
                }
            }
            else
            {
                SetOvenGlowVisual(false);
                if (ovenTickSource != null && ovenTickSource.isPlaying)
                    ovenTickSource.Pause();
            }
        }
        else if (ovenGlowActive || ovenDoorLockedForBake)
        {
            ovenDoorLockedForBake = false;
            SetOvenGlowVisual(false);
            if (ovenTickSource != null && ovenTickSource.isPlaying)
                ovenTickSource.Stop();
        }
    }

    internal static void ResetScene()
    {
        SetOvenGlowVisual(false);
        SetGivePromptVisible(false);
        if (givePromptGo != null) UnityEngine.Object.Destroy(givePromptGo);
        givePromptGo = null;
        givePromptVisible = false;
        if (ovenCleanPromptGo != null) UnityEngine.Object.Destroy(ovenCleanPromptGo);
        ovenCleanPromptGo = null;
        ovenCleanPromptGroup = null;
        ovenCleanPromptTimer = 0f;
        ovenDoorLockedForBake = false;
        lastGameplayCam = null;

        if (rootGo != null) UnityEngine.Object.Destroy(rootGo);
        rootGo = null;
        for (int i = 0; i < 2; i++)
        {
            FlowerGos[i] = null; FlowerCols[i] = null; FlowerPlaced[i] = false;
            FowlGos[i] = null; FowlCols[i] = null; FowlPlaced[i] = false;
        }
        plateGo = null;
        plateCol = null;
        sweetMadameChildGo = null;
        ovenInteractGo = null;
        ovenInteractCol = null;
        ovenDoorRenderer = null;
        ovenDoorOrigMats = null;
        ovenGlowLight = null;
        ovenTickSource = null;
        ovenTingSource = null;
        ovenTickPausedByMenu = false;
        cachedPickUp = null;
        held = HeldKind.None;
        stage = DishStage.OnCounterAssembling;
        placedFowlCount = 0;
        placedFlowerCount = 0;
        bakeElapsed = 0f;
        spawnedForScene = false;
        activeSceneHandle = int.MinValue;

        foreach (var m in OwnedMats)
            if (m != null) UnityEngine.Object.Destroy(m);
        OwnedMats.Clear();
        flowerMat = fowlMat = dishMat = ovenGlowMat = null;
        usedFallbackMats = false;
    }

    internal static void Dispose()
    {
        ResetScene();
        if (asset != null)
        {
            if (asset.FlowerTex != null) UnityEngine.Object.Destroy(asset.FlowerTex);
            if (asset.FowlTex != null) UnityEngine.Object.Destroy(asset.FowlTex);
            if (asset.DishTex != null) UnityEngine.Object.Destroy(asset.DishTex);
            if (asset.GivePromptTex != null) UnityEngine.Object.Destroy(asset.GivePromptTex);
            if (asset.OvenCleanPromptTex != null) UnityEngine.Object.Destroy(asset.OvenCleanPromptTex);
            if (asset.FlowerMesh != null) UnityEngine.Object.Destroy(asset.FlowerMesh);
            if (asset.FowlMesh != null) UnityEngine.Object.Destroy(asset.FowlMesh);
            if (asset.PlateMesh != null) UnityEngine.Object.Destroy(asset.PlateMesh);
            if (asset.SweetMadameMesh != null) UnityEngine.Object.Destroy(asset.SweetMadameMesh);
            if (asset.OvenTickClip != null) UnityEngine.Object.Destroy(asset.OvenTickClip);
            if (asset.OvenTingClip != null) UnityEngine.Object.Destroy(asset.OvenTingClip);
            asset = null;
        }
        loadAttempted = false;
    }
}
