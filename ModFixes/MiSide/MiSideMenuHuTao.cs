using System;
using System.IO;
using System.Text;
using BepInEx;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;

// 3D animated Hu Tao holding the transparent clickable YouTube sign in the Main Menu 3D environment ONLY.
// Fixed in world space of the Main Menu foyer (not parented to Camera).
// On PLAY click -> smoothly glides right over 1.0s (Ease-In-Out); on BACK click -> glides back over 1.0s (Ease-In-Out).
// Sign uses MiSide/SignCutout (with ShadowCaster pass + ShadowCastingMode.On) so it writes cutout depth into
// _CameraDepthTexture and completely blocks background staircase Sobel outlines without black corners.
internal static class MiSideMenuHuTao
{
    private const string YoutubeUrl = "https://www.youtube.com/watch?v=n3XWxgOmqcc";
    private const float ReferenceScaleDepth = 0.160f;
    private const float PlaceForwardDepth = 0.146f;
    private const float PlaceOffsetRight = 0.008f;
    private const float PlaceOffsetDown = -0.009f;
    private const float SlideDistanceRight = 0.24f;
    private const float SlideDuration = 1.0f;

    // Exact initial Main Menu foyer camera pose in level1
    private static readonly Vector3 MenuFoyerCamPos = new Vector3(-0.4310f, 0.0420f, -0.1980f);
    private static readonly Quaternion MenuFoyerCamRot = new Quaternion(-0.03690f, 0.70614f, 0.03690f, 0.70614f);
    private const float MenuFoyerCamFov = 60.0f;

    internal static Action<string> Log;

    private sealed class MenuHuTaoAsset
    {
        internal int VertCount;
        internal int FrameCount;
        internal float AnimDuration;
        internal float BlFovY;
        internal float RefDepthBl;
        internal Vector3 PosMin;
        internal Vector3 PosExt;
        internal Vector2[] Uv;
        internal Vector3[] Normals;
        internal int[][] Submeshes; // 0:Face, 1:Body, 2:Hair+Hat, 3:Eye, 4:Sign11
        internal Vector3 SignCenter;
        internal Vector3 SignSize;
        internal Vector3[][] Frames;
        internal Texture2D TexFace;
        internal Texture2D TexBody;
        internal Texture2D TexHair;
        internal Texture2D TexSign;
    }

    private static bool loadAttempted;
    private static MenuHuTaoAsset asset;

    private static int activeSceneHandle = int.MinValue;
    private static GameObject rootGo;
    private static Mesh liveMesh;
    private static Vector3[] workVerts;
    private static MeshRenderer meshRenderer;
    private static Material[] activeMaterials;
    private static bool usingFallbackMats;
    private static BoxCollider signCollider;

    private static Vector3 baseWorldPos;
    private static float animTime;
    private static float lastClickTime = -10f;

    // 1.0s Ease-In-Out right-shift transition for PLAY / BACK
    private static float slideCurrent;
    private static float slideStart;
    private static float slideTarget;
    private static float slideElapsed = SlideDuration;

    internal static void OnPlayClicked()
    {
        if (Mathf.Approximately(slideTarget, 1f)) return;
        slideStart = slideCurrent;
        slideTarget = 1f;
        slideElapsed = 0f;
    }

    internal static void OnBackClicked()
    {
        if (Mathf.Approximately(slideTarget, 0f)) return;
        slideStart = slideCurrent;
        slideTarget = 0f;
        slideElapsed = 0f;
    }

    private static float CubicEaseInOut(float t)
    {
        t = Mathf.Clamp01(t);
        return t < 0.5f ? (4f * t * t * t) : (1f - Mathf.Pow(-2f * t + 2f, 3f) * 0.5f);
    }

    private static unsafe Texture2D CreateTexture(int w, int h, byte[] rgba, string name, bool clamp)
    {
        var tex = new Texture2D(w, h, TextureFormat.RGBA32, false)
        {
            name = name,
            wrapMode = clamp ? TextureWrapMode.Clamp : TextureWrapMode.Repeat,
            filterMode = FilterMode.Bilinear,
            anisoLevel = 4,
            hideFlags = HideFlags.HideAndDontSave
        };
        fixed (byte* ptr = rgba)
            tex.LoadRawTextureData((IntPtr)ptr, rgba.Length);
        tex.Apply(false, false);
        return tex;
    }

    private static bool EnsureLoaded()
    {
        if (asset != null) return true;
        if (loadAttempted) return false;
        if (CitlaliAnimExtras.MModelOpen == null) return false;
        loadAttempted = true;

        string path = Path.Combine(Paths.PluginPath, "CitlaliMod", "miside-hutao-menu.bin");
        if (!File.Exists(path))
        {
            Log?.Invoke("[MenuHuTao] Missing asset: " + path);
            return false;
        }
        try
        {
            var a = new MenuHuTaoAsset();
            using (var r = (BinaryReader)CitlaliAnimExtras.MModelOpen.Invoke(null, new object[] { path }))
            {
                string magic = Encoding.ASCII.GetString(r.ReadBytes(8));
                if (magic != "MIHTM001")
                    throw new InvalidDataException("Bad MIHTM001 magic: " + magic);

                a.VertCount = r.ReadInt32();
                a.FrameCount = r.ReadInt32();
                a.AnimDuration = r.ReadSingle();
                a.BlFovY = r.ReadSingle();
                a.RefDepthBl = r.ReadSingle();
                a.PosMin = new Vector3(r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
                a.PosExt = new Vector3(r.ReadSingle(), r.ReadSingle(), r.ReadSingle());

                a.Uv = new Vector2[a.VertCount];
                for (int i = 0; i < a.VertCount; i++)
                    a.Uv[i] = new Vector2(r.ReadSingle(), r.ReadSingle());

                a.Normals = new Vector3[a.VertCount];
                for (int i = 0; i < a.VertCount; i++)
                    a.Normals[i] = new Vector3(r.ReadSingle(), r.ReadSingle(), r.ReadSingle());

                int subCount = r.ReadInt32();
                a.Submeshes = new int[subCount][];
                for (int s = 0; s < subCount; s++)
                {
                    int idxCount = r.ReadInt32();
                    var arr = new int[idxCount];
                    for (int k = 0; k < idxCount; k++)
                        arr[k] = r.ReadInt32();
                    a.Submeshes[s] = arr;
                }

                a.SignCenter = new Vector3(r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
                a.SignSize = new Vector3(r.ReadSingle(), r.ReadSingle(), r.ReadSingle());

                a.Frames = new Vector3[a.FrameCount][];
                for (int f = 0; f < a.FrameCount; f++)
                {
                    var verts = new Vector3[a.VertCount];
                    for (int v = 0; v < a.VertCount; v++)
                    {
                        float qx = (r.ReadInt16() + 32768f) / 65535f;
                        float qy = (r.ReadInt16() + 32768f) / 65535f;
                        float qz = (r.ReadInt16() + 32768f) / 65535f;
                        verts[v] = new Vector3(
                            a.PosMin.x + qx * a.PosExt.x,
                            a.PosMin.y + qy * a.PosExt.y,
                            a.PosMin.z + qz * a.PosExt.z);
                    }
                    a.Frames[f] = verts;
                }

                a.TexFace = ReadPackedTexture(r, "MiSide_MenuHuTao_Face", false);
                a.TexBody = ReadPackedTexture(r, "MiSide_MenuHuTao_Body", false);
                a.TexHair = ReadPackedTexture(r, "MiSide_MenuHuTao_Hair", false);
                a.TexSign = ReadPackedTexture(r, "MiSide_MenuHuTao_Sign11", true);
            }

            asset = a;
            Log?.Invoke("[MenuHuTao] Loaded MIHTM001 verts=" + a.VertCount + " frames=" + a.FrameCount);
            return true;
        }
        catch (Exception ex)
        {
            Log?.Invoke("[MenuHuTao] Failed to load asset: " + ex.Message);
            return false;
        }
    }

    private static Texture2D ReadPackedTexture(BinaryReader r, string name, bool clamp)
    {
        int w = r.ReadInt32();
        int h = r.ReadInt32();
        int len = r.ReadInt32();
        byte[] raw = r.ReadBytes(len);
        return CreateTexture(w, h, raw, name, clamp);
    }

    private static Material CreateToonMat(string kind, Texture2D tex, string name, float outlineMult, bool doubleSided, out bool fallback)
    {
        var m = MiSideVisuals.CloneCitlaliShadingMaterial(kind, tex, name, outlineMult);
        if (m != null)
        {
            if (doubleSided && m.HasProperty("_DoubleSided"))
                m.SetFloat("_DoubleSided", 0f);
            fallback = false;
            return m;
        }
        var sh = Shader.Find("Standard") ?? Shader.Find("Unlit/Texture");
        var fb = new Material(sh) { name = name, hideFlags = HideFlags.HideAndDontSave };
        if (fb.HasProperty("_MainTex")) fb.SetTexture("_MainTex", tex);
        fallback = true;
        return fb;
    }

    private static Material CreateCutoutSignMat(Texture2D signTex)
    {
        var cutout = MiSideOroronHologram.CreateSignCutoutMaterial(signTex, "MiSide_MenuHuTao_SignMat");
        if (cutout != null)
            return cutout;

        var sh = Shader.Find("Unlit/Transparent Cutout")
            ?? Shader.Find("Sprites/Default")
            ?? Shader.Find("UI/Default");
        var m = new Material(sh)
        {
            name = "MiSide_MenuHuTao_SignMat",
            hideFlags = HideFlags.HideAndDontSave
        };
        if (m.HasProperty("_MainTex")) m.SetTexture("_MainTex", signTex);
        if (m.HasProperty("_Color")) m.SetColor("_Color", Color.white);
        if (m.HasProperty("_Cutoff")) m.SetFloat("_Cutoff", 0.5f);
        m.renderQueue = 2450;
        return m;
    }

    private static void BuildMaterials()
    {
        DestroyMaterials();
        bool fb0, fb1, fb2, fb3;
        activeMaterials = new Material[5];
        activeMaterials[0] = CreateToonMat("face", asset.TexFace, "MiSide_MenuHuTao_FaceMat", 0.30f, false, out fb0);
        activeMaterials[1] = CreateToonMat("cloth", asset.TexBody, "MiSide_MenuHuTao_BodyMat", 0.30f, true, out fb1);
        activeMaterials[2] = CreateToonMat("hair", asset.TexHair, "MiSide_MenuHuTao_HairMat", 0.30f, true, out fb2);
        activeMaterials[3] = CreateToonMat("face", asset.TexHair, "MiSide_MenuHuTao_EyeMat", 0.0f, false, out fb3);
        activeMaterials[4] = CreateCutoutSignMat(asset.TexSign);
        usingFallbackMats = fb0 || fb1 || fb2 || fb3;
    }

    private static void DestroyMaterials()
    {
        if (activeMaterials != null)
        {
            for (int i = 0; i < activeMaterials.Length; i++)
                if (activeMaterials[i] != null) UnityEngine.Object.Destroy(activeMaterials[i]);
            activeMaterials = null;
        }
        usingFallbackMats = false;
    }

    private static Camera FindMainMenuCamera()
    {
        var main = Camera.main;
        if (main != null && main.enabled && main.gameObject.activeInHierarchy && main.targetTexture == null)
            return main;
        foreach (var c in Camera.allCameras)
        {
            if (c != null && c.enabled && c.gameObject.activeInHierarchy && c.cameraType == CameraType.Game && c.targetTexture == null)
                return c;
        }
        return null;
    }

    private static void SpawnInMenuWorld()
    {
        DestroyInstance();
        if (!EnsureLoaded()) return;

        BuildMaterials();

        float tanU = Mathf.Tan(MenuFoyerCamFov * 0.5f * Mathf.Deg2Rad);
        float tanB = Mathf.Tan(asset.BlFovY * 0.5f * Mathf.Deg2Rad);
        float scale = (ReferenceScaleDepth / Mathf.Max(0.1f, asset.RefDepthBl)) * (tanU / Mathf.Max(0.01f, tanB));

        baseWorldPos = MenuFoyerCamPos + MenuFoyerCamRot * new Vector3(PlaceOffsetRight, PlaceOffsetDown, PlaceForwardDepth);
        slideCurrent = 0f;
        slideStart = 0f;
        slideTarget = 0f;
        slideElapsed = SlideDuration;

        rootGo = new GameObject("MiSide_MenuHuTao3D") { layer = 0 };
        rootGo.transform.position = baseWorldPos;
        rootGo.transform.rotation = MenuFoyerCamRot;
        rootGo.transform.localScale = Vector3.one * scale;

        liveMesh = new Mesh
        {
            name = "MiSide_MenuHuTaoMesh",
            hideFlags = HideFlags.HideAndDontSave
        };
        if (asset.VertCount > 65535)
            liveMesh.indexFormat = IndexFormat.UInt32;

        workVerts = new Vector3[asset.VertCount];
        Array.Copy(asset.Frames[0], workVerts, asset.VertCount);
        liveMesh.vertices = workVerts;
        liveMesh.uv = asset.Uv;
        liveMesh.normals = asset.Normals;
        liveMesh.subMeshCount = asset.Submeshes.Length;
        for (int s = 0; s < asset.Submeshes.Length; s++)
            liveMesh.SetTriangles(asset.Submeshes[s], s);
        liveMesh.bounds = new Bounds(asset.PosMin + asset.PosExt * 0.5f, asset.PosExt + Vector3.one * 0.5f);

        var mf = rootGo.AddComponent<MeshFilter>();
        mf.sharedMesh = liveMesh;
        meshRenderer = rootGo.AddComponent<MeshRenderer>();
        meshRenderer.sharedMaterials = activeMaterials;
        // ShadowCastingMode.On is REQUIRED in Unity Forward rendering so SignCutout's ShadowCaster pass
        // writes alpha-cutout depth into _CameraDepthTexture and completely blocks staircase Sobel outlines!
        // (All Menu scene lights have LightShadows.None, so zero shadows are cast onto the walls.)
        meshRenderer.shadowCastingMode = ShadowCastingMode.On;
        meshRenderer.receiveShadows = false;

        var signGo = new GameObject("MiSide_MenuHuTaoSignCollider") { layer = 0 };
        signGo.transform.SetParent(rootGo.transform, false);
        signGo.transform.localPosition = asset.SignCenter;
        signGo.transform.localRotation = Quaternion.identity;
        signGo.transform.localScale = Vector3.one;
        signCollider = signGo.AddComponent<BoxCollider>();
        signCollider.center = Vector3.zero;
        signCollider.size = new Vector3(
            Mathf.Max(asset.SignSize.x, 0.08f),
            Mathf.Max(asset.SignSize.y, 0.08f),
            Mathf.Max(asset.SignSize.z, 0.10f));

        animTime = 0f;
        Log?.Invoke("[MenuHuTao] Spawned in 3D Main Menu foyer at world=" + baseWorldPos.ToString("F3") +
                    " scale=" + scale.ToString("F4") + " signShader=" + (activeMaterials[4]?.shader?.name ?? "null") + " shadowCast=On");
    }

    private static void DestroyInstance()
    {
        if (rootGo != null)
        {
            UnityEngine.Object.Destroy(rootGo);
            rootGo = null;
        }
        if (liveMesh != null)
        {
            UnityEngine.Object.Destroy(liveMesh);
            liveMesh = null;
        }
        DestroyMaterials();
        meshRenderer = null;
        signCollider = null;
        workVerts = null;
    }

    internal static void Update()
    {
        var scene = SceneManager.GetActiveScene();
        if (!scene.IsValid() || !scene.isLoaded) return;

        bool isMenu = string.Equals(scene.name, "Menu", StringComparison.OrdinalIgnoreCase);
        if (!isMenu)
        {
            if (rootGo != null || activeSceneHandle != int.MinValue)
            {
                DestroyInstance();
                activeSceneHandle = int.MinValue;
            }
            return;
        }

        if (activeSceneHandle != scene.handle || rootGo == null)
        {
            activeSceneHandle = scene.handle;
            SpawnInMenuWorld();
            if (rootGo == null) return;
        }

        if (usingFallbackMats && MiSideVisuals.HasCitlaliShadingTemplates && meshRenderer != null)
        {
            BuildMaterials();
            meshRenderer.sharedMaterials = activeMaterials;
        }

        float dt = Mathf.Min(0.05f, Time.unscaledDeltaTime);

        // Smooth 1.0s Ease-In-Out right slide on PLAY / return on BACK
        if (slideElapsed < SlideDuration)
        {
            slideElapsed = Mathf.Min(SlideDuration, slideElapsed + dt);
            float u = CubicEaseInOut(slideElapsed / SlideDuration);
            slideCurrent = Mathf.Lerp(slideStart, slideTarget, u);
        }
        else
        {
            slideCurrent = slideTarget;
        }
        Vector3 rightShift = (MenuFoyerCamRot * Vector3.right) * (SlideDistanceRight * slideCurrent);
        rootGo.transform.position = baseWorldPos + rightShift;

        // Advance seamless 2.0s breathing/sway animation loop
        if (asset != null && asset.FrameCount > 1 && liveMesh != null && workVerts != null)
        {
            float dur = Mathf.Max(0.05f, asset.AnimDuration);
            animTime = (animTime + dt) % dur;
            float fPos = (animTime / dur) * (asset.FrameCount - 1);
            int f0 = Mathf.Clamp((int)fPos, 0, asset.FrameCount - 1);
            int f1 = Mathf.Min(f0 + 1, asset.FrameCount - 1);
            float frac = fPos - f0;
            var a0 = asset.Frames[f0];
            var a1 = asset.Frames[f1];
            for (int i = 0; i < workVerts.Length; i++)
                workVerts[i] = Vector3.LerpUnclamped(a0[i], a1[i], frac);
            liveMesh.vertices = workVerts;
        }

        // Click sign -> open YouTube link (only while in Main Menu resting position and no modal open)
        if (slideCurrent < 0.10f && slideTarget < 0.5f && !MiSideAchievements.IsMenuPanelOpen &&
            signCollider != null && Input.GetMouseButtonDown(0) && Time.unscaledTime - lastClickTime > 0.8f)
        {
            bool overUi = EventSystem.current != null && EventSystem.current.IsPointerOverGameObject();
            var cam = FindMainMenuCamera();
            if (!overUi && cam != null)
            {
                Ray ray = cam.ScreenPointToRay(Input.mousePosition);
                if (signCollider.Raycast(ray, out _, 2.0f))
                {
                    lastClickTime = Time.unscaledTime;
                    Log?.Invoke("[MenuHuTao] Sign clicked -> opening " + YoutubeUrl);
                    Application.OpenURL(YoutubeUrl);
                }
            }
        }
    }

    internal static void Release()
    {
        DestroyInstance();
        if (asset != null)
        {
            if (asset.TexFace != null) UnityEngine.Object.Destroy(asset.TexFace);
            if (asset.TexBody != null) UnityEngine.Object.Destroy(asset.TexBody);
            if (asset.TexHair != null) UnityEngine.Object.Destroy(asset.TexHair);
            if (asset.TexSign != null) UnityEngine.Object.Destroy(asset.TexSign);
            asset = null;
        }
        loadAttempted = false;
        activeSceneHandle = int.MinValue;
    }
}
