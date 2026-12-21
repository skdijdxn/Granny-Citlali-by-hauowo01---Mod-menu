using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using BepInEx;
using Il2CppInterop.Runtime;
using UnityEngine;
using UnityEngine.AI;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;
using UnityEngine.UI;

// Normal (DiffData == 0) & Hard (DiffData == 2) Angel's Share Wine Cup Gameplay + "Drunk" Achievement:
//  1. Empty wine cup (AngelShare_WineCup_Empty) spawns randomly inside one of the openable Kitchen cabinets.
//  2. Player can pick it up (E) and drop it normally (Space) like any standard item.
//     Captions: "Empty wine cup" (empty) / "Full wine cup" (full) at standard bottom HUD caption position.
//  3. While holding the empty cup near either of the 2 barrels in the Room Below Main Front Door,
//     pressing E fills it -> swaps mesh to full wine cup (AngelShare_WineCup_Foam).
//  4. Full wine cup is held with BOTH hands strictly upright (rotating ONLY around vertical Y-axis,
//     identical to the Sweet Madame plate!). Dropping it (Space) spills the wine and turns it back
//     into the empty wine cup so the player must refill it at the barrels.
//  5. Pressing E while aiming at the center Kitchen Table places the FULL wine cup upright on the table.
//  6. Citlali does NOT know beforehand that wine was placed: ONLY when she naturally enters the Kitchen
//     while NOT chasing the player and spots the full cup, she walks up, takes it (cup disappears
//     completely), unlocks the "Drunk" achievement, and plays Citlali_Idle_Show_01 (during which she
//     will NOT hit the player and the player can safely pickpocket her pocket card!).
internal static class MiSideWineCup
{
    internal static Action<string> Log;

    internal enum WineAction
    {
        None,
        PickCup,
        FillFromBarrel,
        PlaceOnKitchenTable,
    }

    private enum CupState
    {
        None,
        InWorld,
        Held,
        OnKitchenTableFull,
        Consumed,
    }

    private enum DrinkPhase
    {
        None,
        Approaching,
        PlayingShow01,
    }

    private const float MaxInteractDist = 4.2f;
    private const float BarrelInteractDist = 4.1f;
    private const float TablePlaceMaxDist = 4.0f;

    // 5 openable hinged Kitchen cabinet shelves for random Empty Wine Cup spawn
    private static readonly Vector3[] KitchenCabinetSpawnSlots = new[]
    {
        new Vector3(17.92f, 14.36f,  1.85f), // East Lower Cabinet 1 Middle Shelf
        new Vector3(17.92f, 14.36f,  3.45f), // East Lower Cabinet 2 Middle Shelf
        new Vector3(17.92f, 13.48f,  5.20f), // East Under-Sink Cabinet
        new Vector3(13.10f, 14.21f, -0.78f), // South Peninsula Cabinet Left Shelf
        new Vector3(15.20f, 14.21f, -0.78f), // South Peninsula Cabinet Right Shelf
    };

    // Persistent loaded payload (MIWINE01)
    private static bool loadAttempted;
    private static bool loaded;
    private static Texture2D cupTex;
    private static Mesh emptyCupMesh;
    private static Mesh fullCupMesh;

    // Per-scene state
    private static int activeSceneHandle = int.MinValue;
    private static bool spawnedForScene;
    private static Material cupMat;
    private static GameObject cupGo;
    private static MeshFilter cupMf;
    private static MeshRenderer cupMr;
    private static BoxCollider cupCol;
    private static Rigidbody cupRb;
    private static CupState state = CupState.None;
    private static bool isFull;
    private static Camera lastGameplayCam;
    private static Vector3 placedTablePos;
    private static Vector3 lastAimTableHitPos;

    // Bottom HUD caption & action prompt (using MiSide Rounded Mplus 1c font via MiSideFonts.UiFont!)
    private static GameObject captionGo;
    private static Text captionText;
    private static GameObject promptGo;
    private static Text promptText;
    private static string lastCaptionStr = "";
    private static string lastPromptStr = "";
    private static bool showCaptionNow;
    private static float holdCaptionTimer;

    // Citlali discovery & Idle_Show_01 drinking state
    private static DrinkPhase drinkPhase = DrinkPhase.None;
    private static EnemyAIGranny drinkingAi;
    private static float drinkElapsed;
    private static float drinkDuration = 12.0f;
    private static float approachTimer;
    private static float approachWalkTime;
    private static Vector3 approachGoalPos;
    private static bool hasApproachGoal;
    private static AudioSource drinkAudioSrc;
    private static bool drinkSfxPlayed;
    private static bool drinkVoicePlayed;

    // Drop noise tracking so Citlali hears the Wine Cup whenever it impacts a surface!
    private static bool dropNoisePending;
    private static float dropNoiseTimer;
    private static float dropPrevVelY;
    private static bool dropSeenFalling;

    // Cached references
    private static PickUp cachedPickUp;
    private static InventoryController cachedInv;

    internal static bool IsHoldingCup => spawnedForScene && state == CupState.Held;
    internal static bool IsHoldingFullCup => spawnedForScene && state == CupState.Held && isFull;
    internal static bool IsCitlaliApproaching => drinkPhase == DrinkPhase.Approaching;
    internal static float ApproachingWalkTime => approachWalkTime;
    internal static bool IsCitlaliDrinking => drinkPhase == DrinkPhase.PlayingShow01;
    internal static float DrinkingElapsed => drinkElapsed;
    internal static EnemyAIGranny DrinkingAi => drinkingAi;

    private static bool IsNormalOrHardMode()
    {
        int diff = PlayerPrefs.GetInt("DiffData", 0);
        return diff == 0 || diff == 2 || diff == 3; // 0 = Normal, 2 = Hard, 3 = Yandere (Extreme)
    }

    private static unsafe Texture2D ReadTexture(BinaryReader r)
    {
        int w = r.ReadInt32();
        int h = r.ReadInt32();
        int len = r.ReadInt32();
        byte[] raw = r.ReadBytes(len);
        if (raw.Length != len) throw new EndOfStreamException("Truncated MIWINE01 texture");
        var tex = new Texture2D(w, h, TextureFormat.RGBA32, false)
        {
            name = "MiSide_WineCupDiffuse",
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

    private static Mesh ReadMesh(BinaryReader r, string name)
    {
        int vc = r.ReadInt32();
        int ic = r.ReadInt32();
        var v = new Vector3[vc];
        var n = new Vector3[vc];
        var u = new Vector2[vc];
        for (int i = 0; i < vc; i++) v[i] = new Vector3(r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
        for (int i = 0; i < vc; i++) n[i] = new Vector3(r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
        for (int i = 0; i < vc; i++) u[i] = new Vector2(r.ReadSingle(), r.ReadSingle());
        var idx = new int[ic];
        for (int i = 0; i < ic; i++) idx[i] = r.ReadInt32();
        var m = new Mesh { name = name, hideFlags = HideFlags.HideAndDontSave };
        m.vertices = v;
        m.normals = n;
        m.uv = u;
        m.triangles = idx;
        m.RecalculateBounds();
        return m;
    }

    private static bool EnsureLoaded()
    {
        if (loadAttempted) return loaded;
        loadAttempted = true;
        string path = Path.Combine(Paths.PluginPath, "CitlaliMod", "miside-wine-cup.bin");
        if (!File.Exists(path))
        {
            Log?.Invoke("[WineCup] Missing payload: " + path);
            return false;
        }
        try
        {
            using (var r = CitlaliAnimExtras.OpenPayloadReader(path))
            {
                if (Encoding.ASCII.GetString(r.ReadBytes(8)) != "MIWINE01")
                    throw new InvalidDataException("miside-wine-cup.bin magic mismatch");
                cupTex = ReadTexture(r);
                emptyCupMesh = ReadMesh(r, "MiSide_AngelShare_WineCup_Empty");
                fullCupMesh = ReadMesh(r, "MiSide_AngelShare_WineCup_Full");
            }
            loaded = true;
            Log?.Invoke("[WineCup] Loaded MIWINE01: emptyVerts=" + emptyCupMesh.vertexCount + ", fullVerts=" + fullCupMesh.vertexCount);
        }
        catch (Exception ex)
        {
            Log?.Invoke("[WineCup] Load error: " + ex);
        }
        return loaded;
    }

    private static Material CreateCupMaterial()
    {
        Material tpl = null;
        MiSideEnvironment.Materials.TryGetValue("Door Wooden 1", out tpl);
        var mat = tpl != null ? new Material(tpl) : new Material(Shader.Find("Standard"));
        mat.name = "MiSide_World_WineCup";
        mat.hideFlags = HideFlags.HideAndDontSave;
        if (cupTex != null)
        {
            if (mat.HasProperty("_MainTex")) { mat.SetTexture("_MainTex", cupTex); mat.SetTextureScale("_MainTex", Vector2.one); mat.SetTextureOffset("_MainTex", Vector2.zero); }
            if (mat.HasProperty("_BaseMap")) mat.SetTexture("_BaseMap", cupTex);
        }
        if (mat.HasProperty("_BumpMap")) mat.SetTexture("_BumpMap", null);
        if (mat.HasProperty("_BumpScale")) mat.SetFloat("_BumpScale", 0f);
        if (mat.HasProperty("_Color")) mat.SetColor("_Color", Color.white);
        if (mat.HasProperty("_BaseColor")) mat.SetColor("_BaseColor", Color.white);
        return mat;
    }

    private static PickUp GetPickUp()
    {
        if (cachedPickUp != null && cachedPickUp.gameObject != null) return cachedPickUp;
        cachedPickUp = Fast.Find<PickUp>();
        return cachedPickUp;
    }

    private static InventoryController GetInv()
    {
        if (cachedInv != null && cachedInv.gameObject != null) return cachedInv;
        cachedInv = Fast.Find<InventoryController>();
        return cachedInv;
    }

    private static bool IsPlayerHoldingGrannyOrKnife()
    {
        if (MiSideEnvironment.IsHoldingKitchenKnife) return true;
        if (MiSideCooking.IsHoldingAnyItem) return true;
        var inv = GetInv();
        if (inv != null && inv.dropObjectButton != null && inv.dropObjectButton.activeInHierarchy)
            return true;
        var p = GetPickUp();
        if (p != null && p.dropObjectButton != null && p.dropObjectButton.activeInHierarchy)
            return true;
        return false;
    }

    private static void PlaySfx(Vector3 pos, float vol = 0.85f)
    {
        var p = GetPickUp();
        if (p != null && p.plockaUppObject != null)
            AudioSource.PlayClipAtPoint(p.plockaUppObject, pos, Mathf.Clamp01(vol * MiSideMusic.SfxVolume));
    }

    private static void SetCupFullVisual(bool full)
    {
        isFull = full;
        if (cupMf != null)
            cupMf.sharedMesh = full ? fullCupMesh : emptyCupMesh;
    }

    private static void EnsureHudTexts()
    {
        if (captionGo != null && promptGo != null) return;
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

        Font f = MiSideFonts.UiFont ?? Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf") ?? Resources.GetBuiltinResource<Font>("Arial.ttf");

        if (captionGo == null)
        {
            captionGo = new GameObject("MiSide_WineCupCaption");
            captionGo.layer = canvasParent.gameObject.layer;
            captionGo.transform.SetParent(canvasParent, false);
            var rt = captionGo.AddComponent<RectTransform>();
            rt.anchorMin = new Vector2(0.5f, 0.5f);
            rt.anchorMax = new Vector2(0.5f, 0.5f);
            rt.pivot = new Vector2(0.5f, 0.5f);
            rt.anchoredPosition = new Vector2(0f, -152f);
            rt.sizeDelta = new Vector2(420f, 40f);
            captionText = captionGo.AddComponent<Text>();
            if (f != null) captionText.font = f;
            captionText.fontSize = 22;
            captionText.alignment = TextAnchor.MiddleCenter;
            captionText.horizontalOverflow = HorizontalWrapMode.Overflow;
            captionText.verticalOverflow = VerticalWrapMode.Overflow;
            captionText.color = Color.white;
            captionText.raycastTarget = false;
            var ol = captionGo.AddComponent<Outline>();
            ol.effectColor = new Color(0.10f, 0.05f, 0.16f, 0.95f);
            ol.effectDistance = new Vector2(1.4f, -1.4f);
            captionGo.SetActive(false);
        }

        if (promptGo == null)
        {
            promptGo = new GameObject("MiSide_WineCupActionPrompt");
            promptGo.layer = canvasParent.gameObject.layer;
            promptGo.transform.SetParent(canvasParent, false);
            var rt = promptGo.AddComponent<RectTransform>();
            rt.anchorMin = new Vector2(0.5f, 0.5f);
            rt.anchorMax = new Vector2(0.5f, 0.5f);
            rt.pivot = new Vector2(0.5f, 0.5f);
            rt.anchoredPosition = new Vector2(0f, -186f);
            rt.sizeDelta = new Vector2(420f, 36f);
            promptText = promptGo.AddComponent<Text>();
            if (f != null) promptText.font = f;
            promptText.fontSize = 19;
            promptText.alignment = TextAnchor.MiddleCenter;
            promptText.horizontalOverflow = HorizontalWrapMode.Overflow;
            promptText.verticalOverflow = VerticalWrapMode.Overflow;
            promptText.color = new Color(1.0f, 0.94f, 0.78f, 1f);
            promptText.raycastTarget = false;
            var ol = promptGo.AddComponent<Outline>();
            ol.effectColor = new Color(0.10f, 0.05f, 0.16f, 0.95f);
            ol.effectDistance = new Vector2(1.2f, -1.2f);
            promptGo.SetActive(false);
        }
    }

    private static void SetCaption(string txt, bool visible)
    {
        EnsureHudTexts();
        if (captionGo == null || captionText == null) return;
        if (visible && !string.IsNullOrEmpty(txt))
        {
            if (lastCaptionStr != txt) { captionText.text = txt; lastCaptionStr = txt; }
            if (!captionGo.activeSelf) captionGo.SetActive(true);
        }
        else if (captionGo.activeSelf)
        {
            captionGo.SetActive(false);
        }
    }

    private static void SetActionPrompt(string txt, bool visible)
    {
        EnsureHudTexts();
        if (promptGo == null || promptText == null) return;
        if (visible && !string.IsNullOrEmpty(txt))
        {
            if (lastPromptStr != txt) { promptText.text = txt; lastPromptStr = txt; }
            if (!promptGo.activeSelf) promptGo.SetActive(true);
        }
        else if (promptGo.activeSelf)
        {
            promptGo.SetActive(false);
        }
    }

    private static void EnsureSpawned()
    {
        Scene sc = SceneManager.GetActiveScene();
        if (!sc.IsValid() || !sc.isLoaded || sc.name != "Scene") return;
        if (sc.handle != activeSceneHandle)
        {
            ResetScene();
            activeSceneHandle = sc.handle;
        }
        if (spawnedForScene) return;
        if (!IsNormalOrHardMode()) return;
        if (!EnsureLoaded()) return;

        int slotIdx = UnityEngine.Random.Range(0, KitchenCabinetSpawnSlots.Length);
        Vector3 spawnPos = KitchenCabinetSpawnSlots[slotIdx];

        cupMat = CreateCupMaterial();
        cupGo = new GameObject("MiSide_AngelShareWineCup");
        cupGo.transform.position = spawnPos;
        cupGo.transform.rotation = Quaternion.Euler(0f, UnityEngine.Random.Range(0f, 360f), 0f);
        cupGo.transform.localScale = Vector3.one;

        cupMf = cupGo.AddComponent<MeshFilter>();
        cupMf.sharedMesh = emptyCupMesh;
        cupMr = cupGo.AddComponent<MeshRenderer>();
        cupMr.sharedMaterial = cupMat;
        cupMr.shadowCastingMode = ShadowCastingMode.On;
        cupMr.receiveShadows = true;

        cupCol = cupGo.AddComponent<BoxCollider>();
        cupCol.center = new Vector3(0f, 0.31f, 0f);
        cupCol.size = new Vector3(0.68f, 0.64f, 0.56f);

        cupRb = cupGo.AddComponent<Rigidbody>();
        cupRb.isKinematic = true; // Sits neatly inside the cabinet until picked up & dropped!
        cupRb.useGravity = true;
        cupRb.mass = 0.65f;
        cupRb.drag = 0.5f;
        cupRb.angularDrag = 1.0f;

        state = CupState.InWorld;
        isFull = false;
        spawnedForScene = true;
        Log?.Invoke("[WineCup] Spawned Empty wine cup in Kitchen cabinet slot #" + slotIdx + " at " + spawnPos + " (Normal/Hard mode).");
    }

    private static bool IsAimingAtCellarBarrel(Camera cam)
    {
        if (cam == null) return false;
        // Cellar barrels sit in Room Below Main Front Door (Y ~ 7.47..9.8)
        if (cam.transform.position.y > 13.0f || cam.transform.position.y < 6.0f) return false;

        var hits = Physics.RaycastAll(cam.transform.position, cam.transform.forward, BarrelInteractDist, -1, QueryTriggerInteraction.Collide);
        if (hits != null)
        {
            for (int i = 0; i < hits.Length; i++)
            {
                var c = hits[i].collider;
                if (c == null) continue;
                string nm = c.gameObject.name;
                if (nm.StartsWith("Tunna", StringComparison.OrdinalIgnoreCase) ||
                    nm.StartsWith("MiSide_WesternBarrel", StringComparison.OrdinalIgnoreCase))
                    return true;
            }
        }
        // Fallback cone check against MiSide_WesternBarrel_1 / _2 transforms
        for (int b = 1; b <= 2; b++)
        {
            var bGo = GameObject.Find("MiSide_WesternBarrel_" + b);
            if (bGo == null || !bGo.activeInHierarchy) continue;
            Vector3 center = bGo.transform.position + Vector3.up * 0.95f;
            Vector3 toB = center - cam.transform.position;
            float dist = toB.magnitude;
            if (dist <= BarrelInteractDist && Vector3.Angle(cam.transform.forward, toB) <= 28f)
                return true;
        }
        return false;
    }

    private static bool IsAimingAtKitchenTableTop(Camera cam, out Vector3 hitPoint)
    {
        hitPoint = new Vector3(12.10f, 15.475f, 7.45f);
        if (cam == null) return false;
        var hits = Physics.RaycastAll(cam.transform.position, cam.transform.forward, TablePlaceMaxDist, -1, QueryTriggerInteraction.Collide);
        if (hits == null || hits.Length == 0) return false;
        float bestD = float.MaxValue;
        bool found = false;
        for (int i = 0; i < hits.Length; i++)
        {
            var c = hits[i].collider;
            if (c == null) continue;
            if (string.Equals(c.gameObject.name, "MiSide_KitchenTable_TopCol", StringComparison.Ordinal) && hits[i].distance < bestD)
            {
                bestD = hits[i].distance;
                Vector3 hp = hits[i].point;
                hitPoint = new Vector3(
                    Mathf.Clamp(hp.x, 10.95f, 13.30f),
                    15.475f,
                    Mathf.Clamp(hp.z, 5.45f, 9.55f));
                found = true;
            }
        }
        return found;
    }

    internal static WineAction FindLookedAction(Camera cam)
    {
        showCaptionNow = false;
        if (!spawnedForScene || cupGo == null || cam == null || !IsNormalOrHardMode())
        {
            SetActionPrompt("", false);
            return WineAction.None;
        }
        if (Time.timeScale <= 0.01f || Cursor.visible || CitlaliAnimExtras.IsHitCameraActive || CitlaliAnimExtras.IsPickpocketPullActive)
        {
            SetActionPrompt("", false);
            return WineAction.None;
        }

        // 1. Holding Empty Wine Cup -> aim at cellar barrels to fill
        if (state == CupState.Held && !isFull)
        {
            if (IsAimingAtCellarBarrel(cam))
            {
                SetActionPrompt("(E) Fill wine", true);
                return WineAction.FillFromBarrel;
            }
            SetActionPrompt("", false);
            return WineAction.None;
        }

        // 2. Holding Full Wine Cup -> aim at center Kitchen Table to place upright
        if (state == CupState.Held && isFull)
        {
            if (IsAimingAtKitchenTableTop(cam, out Vector3 tablePt))
            {
                lastAimTableHitPos = tablePt;
                SetActionPrompt("(E) Place wine cup", true);
                return WineAction.PlaceOnKitchenTable;
            }
            SetActionPrompt("", false);
            return WineAction.None;
        }

        SetActionPrompt("", false);

        // 3. Cup sitting in world or on Kitchen Table -> aim to pick up (if hands are free)
        if ((state == CupState.InWorld || state == CupState.OnKitchenTableFull) && cupGo.activeInHierarchy && cupCol != null && cupCol.enabled)
        {
            if (IsPlayerHoldingGrannyOrKnife()) return WineAction.None;
            var hits = Physics.RaycastAll(cam.transform.position, cam.transform.forward, MaxInteractDist, -1, QueryTriggerInteraction.Collide);
            if (hits != null && hits.Length > 0)
            {
                float cupDist = float.MaxValue;
                float blockerDist = float.MaxValue;
                for (int i = 0; i < hits.Length; i++)
                {
                    var c = hits[i].collider;
                    if (c == null) continue;
                    if (c == cupCol) { if (hits[i].distance < cupDist) cupDist = hits[i].distance; continue; }
                    if (c.isTrigger) continue;
                    if (c.name == "Player" || c.transform.IsChildOf(cam.transform.root)) continue;
                    if (hits[i].distance < blockerDist) blockerDist = hits[i].distance;
                }
                if (cupDist < float.MaxValue && cupDist <= blockerDist + 0.08f)
                {
                    showCaptionNow = true;
                    return WineAction.PickCup;
                }
            }
        }
        return WineAction.None;
    }

    internal static void ExecuteAction(WineAction action, Camera cam)
    {
        if (!spawnedForScene || cupGo == null || cam == null) return;
        switch (action)
        {
            case WineAction.PickCup:
            {
                if (IsPlayerHoldingGrannyOrKnife()) return;
                if (drinkPhase == DrinkPhase.Approaching)
                    drinkPhase = DrinkPhase.None;
                state = CupState.Held;
                if (cupRb != null) cupRb.isKinematic = true;
                if (cupCol != null) cupCol.enabled = false;
                cupGo.transform.SetParent(cam.transform, false);
                holdCaptionTimer = 2.4f;
                PlaySfx(cupGo.transform.position);
                Log?.Invoke("[WineCup] Player picked up " + (isFull ? "Full wine cup" : "Empty wine cup") + ".");
                break;
            }
            case WineAction.FillFromBarrel:
            {
                if (state != CupState.Held || isFull) return;
                SetCupFullVisual(true);
                holdCaptionTimer = 2.6f;
                PlaySfx(cam.transform.position + cam.transform.forward * 1.0f, 1.0f);
                Log?.Invoke("[WineCup] Filled Empty wine cup -> Full wine cup at cellar barrel!");
                break;
            }
            case WineAction.PlaceOnKitchenTable:
            {
                if (state != CupState.Held || !isFull) return;
                state = CupState.OnKitchenTableFull;
                placedTablePos = lastAimTableHitPos;
                cupGo.transform.SetParent(null, false);
                cupGo.transform.position = placedTablePos;
                cupGo.transform.rotation = Quaternion.identity;
                cupGo.transform.localScale = Vector3.one;
                if (cupRb != null)
                {
                    cupRb.isKinematic = true;
                    cupRb.velocity = Vector3.zero;
                    cupRb.angularVelocity = Vector3.zero;
                }
                if (cupCol != null) cupCol.enabled = true;
                SetActionPrompt("", false);
                holdCaptionTimer = 0f;
                PlaySfx(placedTablePos);
                Log?.Invoke("[WineCup] Placed Full wine cup on center Kitchen Table at " + placedTablePos + ".");
                break;
            }
        }
    }

    private static void DropHeldCup(Camera cam)
    {
        if (state != CupState.Held || cupGo == null) return;
        bool wasFull = isFull;
        // User spec: dropping the Full wine cup spills the wine and turns it back into an Empty wine cup!
        if (wasFull)
            SetCupFullVisual(false);

        state = CupState.InWorld;
        cupGo.transform.SetParent(null, true);
        Vector3 dropPos = cam != null ? (cam.transform.position + cam.transform.forward * 1.05f - Vector3.up * 0.22f) : cupGo.transform.position;
        cupGo.transform.position = dropPos;
        cupGo.transform.localScale = Vector3.one;
        if (cupCol != null) cupCol.enabled = true;
        if (cupRb != null)
        {
            cupRb.isKinematic = false;
            cupRb.useGravity = true;
            cupRb.velocity = cam != null ? (cam.transform.forward * 1.65f + Vector3.up * 0.45f) : Vector3.zero;
            cupRb.angularVelocity = new Vector3(UnityEngine.Random.Range(-1.5f, 1.5f), UnityEngine.Random.Range(-1.5f, 1.5f), UnityEngine.Random.Range(-1.5f, 1.5f));
        }
        holdCaptionTimer = 0f;
        SetActionPrompt("", false);
        dropNoisePending = true;
        dropNoiseTimer = 0f;
        dropPrevVelY = cupRb != null ? cupRb.velocity.y : 0f;
        dropSeenFalling = false;
        Log?.Invoke("[WineCup] Dropped wine cup" + (wasFull ? " (Full cup spilled -> Empty wine cup!)" : "."));
    }

    internal static void LateUpdateHeldCup()
    {
        if (state != CupState.Held || !isFull || cupGo == null) return;
        var cam = lastGameplayCam ?? Camera.main;
        if (cam == null) return;
        // Identical to Sweet Madame plate: bottom strictly horizontal, rotating ONLY around vertical Y-axis!
        cupGo.transform.rotation = Quaternion.Euler(0f, cam.transform.eulerAngles.y, 0f);
    }

    private static bool IsAiAwakeAndNotChasing(EnemyAIGranny ai)
    {
        if (ai == null || ai.gameObject == null || !ai.gameObject.activeInHierarchy || !ai.enabled) return false;
        if (CitlaliAnimExtras.IsKnockedOut || CitlaliAnimExtras.IsPickpocketPullActive) return false;
        if (ai.hitByArrow || ai.hitByGun || ai.hitByCar || ai.bastuKilled || ai.freeze || ai.ragdollSpawn) return false;
        if (ai.seePlayer || ai.huntPlayer || ai.grannyIsFollow || ai.startAttack || ai.attackingPlayer || ai.GrannyGonnaSmack || ai.playerGetCaught)
            return false;
        return true;
    }

    private static void TickCitlaliWineDiscoveryAndDrinking(float dt)
    {
        if (drinkPhase == DrinkPhase.PlayingShow01)
        {
            drinkElapsed += dt;
            if (drinkingAi != null)
            {
                if (drinkingAi.enabled) drinkingAi.enabled = false;
                var nav = drinkingAi.navComponent;
                if (nav != null && nav.isOnNavMesh)
                {
                    nav.isStopped = true;
                    nav.velocity = Vector3.zero;
                }
                drinkingAi.seePlayer = false;
                drinkingAi.huntPlayer = false;
                drinkingAi.grannyIsFollow = false;
                drinkingAi.startAttack = false;
                drinkingAi.attackingPlayer = false;
                drinkingAi.GrannyGonnaSmack = false;
                drinkingAi.playerGetCaught = false;

                // Play Show01 audio cues cleanly via CitlaliLaPeace's loaded CLPA0001 clips
                CitlaliLaPeace.TickExternalShow01Audio(drinkingAi.transform.position, drinkElapsed, ref drinkAudioSrc, ref drinkSfxPlayed, ref drinkVoicePlayed);
            }

            // Abort early if player shoots/knocks out Citlali during Show01
            if (CitlaliAnimExtras.IsKnockedOut || drinkingAi == null || !drinkingAi.gameObject.activeInHierarchy || drinkElapsed >= drinkDuration)
            {
                FinishDrinkingShow01();
            }
            return;
        }

        if (state != CupState.OnKitchenTableFull || cupGo == null || !cupGo.activeInHierarchy)
        {
            drinkPhase = DrinkPhase.None;
            return;
        }

        var ai = drinkingAi != null ? drinkingAi : Fast.Find<EnemyAIGranny>();
        if (drinkPhase == DrinkPhase.None)
        {
            if (!IsAiAwakeAndNotChasing(ai)) return;
        }
        else if (drinkPhase == DrinkPhase.Approaching)
        {
            // During Approaching we temporarily disable ai.enabled so EnemyAIGranny.Update() doesn't overwrite nav.SetDestination!
            if (ai == null || !ai.gameObject.activeInHierarchy || CitlaliAnimExtras.IsKnockedOut || CitlaliAnimExtras.IsPickpocketPullActive ||
                ai.hitByArrow || ai.hitByGun || ai.hitByCar || ai.bastuKilled || ai.freeze || ai.ragdollSpawn)
            {
                if (ai != null && ai.gameObject.activeInHierarchy && !CitlaliAnimExtras.IsKnockedOut)
                    ai.enabled = true;
                drinkPhase = DrinkPhase.None;
                drinkingAi = null;
                return;
            }
        }

        Vector3 aiPos = ai.transform.position;
        Vector3 toCup = placedTablePos - aiPos;
        float horiz = new Vector2(toCup.x, toCup.z).magnitude;
        // BUGFIX: toCup.y is ALREADY (placedTablePos.y - aiPos.y) — do NOT subtract aiPos.y twice!
        float dy = Mathf.Abs(toCup.y);

        if (drinkPhase == DrinkPhase.None)
        {
            // Citlali does NOT know beforehand! She ONLY discovers the full cup if she naturally enters the Kitchen
            // (X in [5.5..20.2], Y in [12.4..16.5], Z in [-2.2..14.2]) within 11.5u & unobstructed sightline!
            bool inKitchen = aiPos.y >= 12.4f && aiPos.y <= 16.5f &&
                             aiPos.x >= 5.5f && aiPos.x <= 20.2f &&
                             aiPos.z >= -2.2f && aiPos.z <= 14.2f;
            if (!inKitchen || horiz > 11.5f || dy > 3.8f) return;

            Vector3 eyePos = aiPos + Vector3.up * 3.6f;
            Vector3 cupVis = placedTablePos + Vector3.up * 0.42f;
            bool blocked = false;
            var lhits = Physics.Linecast(eyePos, cupVis, out RaycastHit lhit, ~((1 << 2) | (1 << 8)), QueryTriggerInteraction.Ignore);
            if (lhits && lhit.collider != null)
            {
                string cnm = lhit.collider.gameObject.name;
                bool ignorable = lhit.collider == cupCol ||
                                 lhit.collider.transform.IsChildOf(ai.transform) ||
                                 cnm.StartsWith("MiSide_KitchenTable", StringComparison.Ordinal) ||
                                 cnm.StartsWith("MiSide_KitchenDecor", StringComparison.Ordinal);
                if (!ignorable)
                    blocked = true;
            }
            if (blocked) return;

            drinkingAi = ai;
            drinkPhase = DrinkPhase.Approaching;
            approachTimer = 10.0f;
            approachWalkTime = 0f;
            // Pick the closest valid walkable NavMesh point beside the Kitchen Table perimeter once (so Citlali
            // walks right up to the table edge instead of oscillating or stalling behind a chair collider!).
            Vector3 initDir = aiPos - placedTablePos;
            initDir.y = 0f;
            if (initDir.sqrMagnitude < 0.01f) initDir = Vector3.left;
            initDir.Normalize();
            Vector3[] candidates = new[]
            {
                placedTablePos + initDir * 2.30f,
                new Vector3(9.45f, 13.32f, Mathf.Clamp(placedTablePos.z, 5.4f, 9.6f)),
                new Vector3(14.85f, 13.32f, Mathf.Clamp(placedTablePos.z, 5.4f, 9.6f)),
                new Vector3(Mathf.Clamp(placedTablePos.x, 10.6f, 13.6f), 13.32f, 3.65f),
                new Vector3(Mathf.Clamp(placedTablePos.x, 10.6f, 13.6f), 13.32f, 11.35f)
            };
            approachGoalPos = placedTablePos + initDir * 2.30f;
            approachGoalPos.y = 13.32f;
            hasApproachGoal = false;
            float bestGoalDist = float.MaxValue;
            for (int ci = 0; ci < candidates.Length; ci++)
            {
                Vector3 c = candidates[ci];
                c.y = 13.32f;
                if (NavMesh.SamplePosition(c, out NavMeshHit hit, 2.2f, NavMesh.AllAreas))
                {
                    float dToAi = Vector3.Distance(aiPos, hit.position);
                    float dToCup = new Vector2(hit.position.x - placedTablePos.x, hit.position.z - placedTablePos.z).magnitude;
                    if (dToCup <= 4.4f && dToAi < bestGoalDist)
                    {
                        bestGoalDist = dToAi;
                        approachGoalPos = hit.position;
                        hasApproachGoal = true;
                    }
                }
            }
            // Temporarily pause EnemyAIGranny patrol updates while Citlali walks straight to the Kitchen Table!
            ai.enabled = false;
            var navStart = ai.navComponent;
            if (navStart != null && navStart.isOnNavMesh)
            {
                navStart.isStopped = false;
                navStart.stoppingDistance = 0.25f;
                navStart.acceleration = Mathf.Max(navStart.acceleration, 12f);
                if (navStart.speed < 3.4f) navStart.speed = 3.8f;
                navStart.SetDestination(approachGoalPos);
            }
            Log?.Invoke("[WineCup] Citlali naturally spotted the Full wine cup on the Kitchen Table (horiz=" + horiz.ToString("F2") + ", goal=" + approachGoalPos.ToString("F2") + ") -> walking over to drink!");
        }
        else if (drinkPhase == DrinkPhase.Approaching)
        {
            approachTimer -= dt;
            approachWalkTime += dt;
            if (approachTimer <= 0f)
            {
                if (ai != null && ai.gameObject.activeInHierarchy && !CitlaliAnimExtras.IsKnockedOut)
                    ai.enabled = true;
                drinkPhase = DrinkPhase.None;
                drinkingAi = null;
                hasApproachGoal = false;
                return;
            }
            var nav = ai.navComponent;
            float navSpeedSq = 99f;
            if (nav != null && nav.isOnNavMesh)
            {
                nav.isStopped = false;
                if (!nav.hasPath || (!nav.pathPending && nav.remainingDistance > 0.45f && nav.velocity.sqrMagnitude < 0.01f))
                    nav.SetDestination(approachGoalPos);
                navSpeedSq = nav.velocity.sqrMagnitude;

                Vector3 vel = nav.desiredVelocity;
                vel.y = 0f;
                if (vel.sqrMagnitude > 0.04f)
                {
                    Quaternion tgtRot = Quaternion.LookRotation(vel.normalized, Vector3.up);
                    ai.transform.rotation = Quaternion.Slerp(ai.transform.rotation, tgtRot, Mathf.Clamp01(dt * 8.0f));
                }
            }

            float distToGoal = hasApproachGoal
                ? new Vector2(aiPos.x - approachGoalPos.x, aiPos.z - approachGoalPos.z).magnitude
                : horiz;
            bool reachedTable = dy < 3.6f && (
                horiz <= 4.35f ||
                (distToGoal <= 0.85f && horiz <= 5.5f) ||
                (horiz <= 5.5f && approachWalkTime >= 1.1f && navSpeedSq < 0.05f));
            if (reachedTable)
            {
                hasApproachGoal = false;
                // Cup disappears completely — no cup left behind!
                state = CupState.Consumed;
                cupGo.SetActive(false);
                if (cupCol != null) cupCol.enabled = false;

                // Face the Kitchen Table cleanly before starting Citlali_Idle_Show_01
                Vector3 faceDir = placedTablePos - aiPos;
                faceDir.y = 0f;
                if (faceDir.sqrMagnitude > 0.01f)
                    ai.transform.rotation = Quaternion.LookRotation(faceDir.normalized, Vector3.up);

                // Stop Citlali & disable Granny AI chase/hit during Citlali_Idle_Show_01!
                if (nav != null && nav.isOnNavMesh)
                {
                    nav.isStopped = true;
                    nav.ResetPath();
                    nav.velocity = Vector3.zero;
                }
                ai.seePlayer = false;
                ai.huntPlayer = false;
                ai.grannyIsFollow = false;
                ai.startAttack = false;
                ai.attackingPlayer = false;
                ai.GrannyGonnaSmack = false;
                ai.playerGetCaught = false;
                ai.enabled = false;

                drinkPhase = DrinkPhase.PlayingShow01;
                drinkElapsed = 0f;
                drinkDuration = CitlaliAnimExtras.GetShow01ClipLength();
                drinkSfxPlayed = false;
                drinkVoicePlayed = false;

                // Immediately unlock "Drunk" achievement when Citlali_Idle_Show_01 begins!
                MiSideAchievements.UnlockDrunk();
                Log?.Invoke("[WineCup] Citlali drank the Full wine cup -> cup removed, starting Citlali_Idle_Show_01 (" + drinkDuration.ToString("F2") + "s) & unlocking 'Drunk'!");
            }
        }
    }

    private static void FinishDrinkingShow01()
    {
        drinkPhase = DrinkPhase.None;
        drinkElapsed = 0f;
        if (drinkAudioSrc != null)
        {
            if (drinkAudioSrc.isPlaying) drinkAudioSrc.Stop();
            UnityEngine.Object.Destroy(drinkAudioSrc.gameObject);
            drinkAudioSrc = null;
        }
        if (drinkingAi != null && drinkingAi.gameObject != null && drinkingAi.gameObject.activeInHierarchy && !CitlaliAnimExtras.IsKnockedOut)
        {
            drinkingAi.enabled = true;
            var nav = drinkingAi.navComponent;
            if (nav != null && nav.isOnNavMesh)
                nav.isStopped = false;
        }
        drinkingAi = null;
        Log?.Invoke("[WineCup] Citlali finished Citlali_Idle_Show_01 drinking -> resumed normal AI.");
    }

    internal static void Tick(Camera cam)
    {
        EnsureSpawned();
        if (!spawnedForScene || !IsNormalOrHardMode())
        {
            SetCaption("", false);
            SetActionPrompt("", false);
            return;
        }
        if (cam != null) lastGameplayCam = cam;
        if (Time.timeScale <= 0.01f) return;

        float dt = Mathf.Min(Time.deltaTime, 0.05f);

        // Emit loud drop noise alert for Citlali strictly on REAL surface impact (never in mid-air!)
        if (dropNoisePending && state == CupState.InWorld && cupGo != null && cupRb != null)
        {
            int status = MiSideEnvironment.TickDroppedBodyImpact(cupRb, ref dropNoiseTimer, ref dropPrevVelY, ref dropSeenFalling, dt);
            if (status != 0)
            {
                dropNoisePending = false;
                if (status > 0)
                {
                    MiSideEnvironment.EmitNoiseAlertForCitlali(cupGo.transform.position, true, 0.92f);
                    Log?.Invoke("[WineCup] Dropped wine cup impacted surface -> alerted Citlali at " + cupGo.transform.position.ToString("F2"));
                }
            }
        }

        // Held wine cup positioning + Space drop + caption display
        if (state == CupState.Held && cupGo != null)
        {
            if (Input.GetKeyDown(KeyCode.Space) || IsPlayerHoldingGrannyOrKnife() || MiSideLivingRoomTV.IsHoldingRemote)
            {
                DropHeldCup(cam);
            }
            else if (cam != null)
            {
                if (cupGo.transform.parent != cam.transform)
                    cupGo.transform.SetParent(cam.transform, false);
                float bob = Mathf.Sin(Time.time * 2.2f) * 0.008f;
                if (isFull)
                {
                    // Identical to Sweet Madame plate two-handed level hold!
                    cupGo.transform.localPosition = new Vector3(0f, -0.34f + bob, 0.72f);
                    cupGo.transform.localScale = Vector3.one * 0.58f;
                    cupGo.transform.rotation = Quaternion.Euler(0f, cam.transform.eulerAngles.y, 0f);
                }
                else
                {
                    // Natural one-handed empty cup hold
                    cupGo.transform.localPosition = new Vector3(0.34f, -0.30f + bob, 0.60f);
                    cupGo.transform.localRotation = Quaternion.Euler(8f, -25f, 4f);
                    cupGo.transform.localScale = Vector3.one * 0.52f;
                }
            }
        }

        if (holdCaptionTimer > 0f) holdCaptionTimer -= dt;
        bool wantCaption = showCaptionNow || (state == CupState.Held && holdCaptionTimer > 0f);
        SetCaption(isFull ? "Full wine cup" : "Empty wine cup", wantCaption);

        TickCitlaliWineDiscoveryAndDrinking(dt);
    }

    internal static void ForceDropOnPlayerKo()
    {
        if (state == CupState.Held && cupGo != null)
        {
            DropHeldCup(lastGameplayCam ?? Camera.main);
            dropNoisePending = false;
        }
        SetCaption("", false);
        SetActionPrompt("", false);
    }

    internal static void OnNewDayStarted()
    {
        ForceDropOnPlayerKo();
        if (drinkPhase != DrinkPhase.None)
            FinishDrinkingShow01();
    }

    internal static void ResetScene()
    {
        if (drinkPhase != DrinkPhase.None)
            FinishDrinkingShow01();
        if (cupGo != null) UnityEngine.Object.Destroy(cupGo);
        if (cupMat != null) UnityEngine.Object.Destroy(cupMat);
        if (captionGo != null) UnityEngine.Object.Destroy(captionGo);
        if (promptGo != null) UnityEngine.Object.Destroy(promptGo);
        cupGo = null; cupMf = null; cupMr = null; cupCol = null; cupRb = null; cupMat = null;
        captionGo = null; captionText = null; promptGo = null; promptText = null;
        lastCaptionStr = ""; lastPromptStr = "";
        state = CupState.None;
        isFull = false;
        spawnedForScene = false;
        showCaptionNow = false;
        holdCaptionTimer = 0f;
        cachedPickUp = null;
        cachedInv = null;
        activeSceneHandle = int.MinValue;
    }

    internal static void Dispose()
    {
        ResetScene();
        if (cupTex != null) UnityEngine.Object.Destroy(cupTex);
        if (emptyCupMesh != null) UnityEngine.Object.Destroy(emptyCupMesh);
        if (fullCupMesh != null) UnityEngine.Object.Destroy(fullCupMesh);
        cupTex = null; emptyCupMesh = null; fullCupMesh = null;
        loadAttempted = false;
        loaded = false;
    }
}
