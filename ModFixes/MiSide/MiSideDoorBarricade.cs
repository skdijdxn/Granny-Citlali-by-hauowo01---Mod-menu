using System;
using System.Collections.Generic;
using Il2CppInterop.Runtime;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;
using UnityEngine.UI;

// Wooden Stick Door Barricade System (Non-Clipping Real-World Handle Wedge):
//  - Holding Wooden Stick and aiming at any closed interior door (Innerdoor / InnerdoorVind, tag == "innerdoorClosed")
//    shows "(E) Wedge door with wooden stick".
//  - Pressing E wedges the Wooden Stick precisely underneath the door lever handle on the player's side,
//    angling smoothly down (~30 deg) to rest cleanly on the floor with ZERO mesh clipping against the door panel,
//    handle, floor, or opposite wall!
//  - While wedged, the door cannot be opened by Citlali for 6.5 seconds (she bangs against the door with wood
//    creak/thud SFX and visible stick vibration until the stick snaps into 2 tumbling halves!).
//  - Player can also reclaim/pick up an intact wedged Wooden Stick by aiming at it and pressing E with free hands.
internal static class MiSideDoorBarricade
{
    internal static Action<string> Log;

    private sealed class BarricadeEntry
    {
        internal GameObject DoorGo;
        internal Transform DoorTf;
        internal Quaternion ClosedLocalRot;
        internal Vector3 ClosedLocalPos;
        internal Animation DoorAnim;
        internal GameObject StickGo;
        internal BoxCollider StickCol;
        internal Vector3 BasePos;
        internal Quaternion BaseRot;
        internal Vector3 OutwardDir;
        internal float Length;
        internal float BreakProgress;
        internal float NextBangAt;
        internal float ShakeTimer;
    }

    private sealed class BrokenHalf
    {
        internal GameObject Go;
        internal float LifeRemaining;
    }

    private const float MaxInteractDist = 4.2f;
    private const float CitlaliBreakDuration = 6.5f;
    private const float StickRadius = 0.055f;

    private static int sceneHandle = int.MinValue;
    private static readonly Dictionary<int, BarricadeEntry> Barricades = new Dictionary<int, BarricadeEntry>();
    private static readonly List<int> RemoveKeys = new List<int>();
    private static readonly List<BrokenHalf> Debris = new List<BrokenHalf>();

    private static Mesh unitCylinderMesh;
    private static Material stickMat;
    private static GameObject promptGo;
    private static Text promptText;
    private static string lastPrompt = "";
    private static InventoryController cachedInv;
    private static PickUp cachedPickUp;
    private static EnemyAIGranny cachedAi;
    private static openDoors cachedOpenDoors;

    internal enum BarricadeAction
    {
        None,
        PlaceStickOnDoor,
        ReclaimStick,
    }

    private static GameObject lookedDoorGo;
    private static int lookedReclaimDoorId = -1;

    private static InventoryController GetInv()
    {
        if (cachedInv != null && cachedInv.gameObject != null) return cachedInv;
        cachedInv = Fast.Find<InventoryController>();
        return cachedInv;
    }

    private static PickUp GetPickUp()
    {
        if (cachedPickUp != null && cachedPickUp.gameObject != null) return cachedPickUp;
        cachedPickUp = Fast.Find<PickUp>();
        return cachedPickUp;
    }

    private static Mesh GetUnitStickMesh()
    {
        if (unitCylinderMesh != null) return unitCylinderMesh;
        // Build a clean 12-sided beveled wooden pole along local Y in [-0.5 .. +0.5], radius = 1.0
        const int segs = 12;
        var verts = new List<Vector3>();
        var norms = new List<Vector3>();
        var uvs = new List<Vector2>();
        var tris = new List<int>();

        // Side vertices (2 rings: bottom y=-0.5, top y=+0.5)
        for (int r = 0; r <= 1; r++)
        {
            float y = r == 0 ? -0.5f : 0.5f;
            for (int s = 0; s <= segs; s++)
            {
                float a = (2f * Mathf.PI * s) / segs;
                float cx = Mathf.Cos(a), cz = Mathf.Sin(a);
                verts.Add(new Vector3(cx, y, cz));
                norms.Add(new Vector3(cx, 0f, cz));
                uvs.Add(new Vector2((float)s / segs, r));
            }
        }
        int stride = segs + 1;
        for (int s = 0; s < segs; s++)
        {
            int b0 = s, b1 = s + 1;
            int t0 = stride + s, t1 = stride + s + 1;
            tris.Add(b0); tris.Add(t0); tris.Add(b1);
            tris.Add(t0); tris.Add(t1); tris.Add(b1);
        }
        // Bottom & top flat caps
        int botCenter = verts.Count;
        verts.Add(new Vector3(0f, -0.5f, 0f)); norms.Add(Vector3.down); uvs.Add(new Vector2(0.5f, 0.5f));
        for (int s = 0; s < segs; s++)
        {
            float a = (2f * Mathf.PI * s) / segs;
            verts.Add(new Vector3(Mathf.Cos(a), -0.5f, Mathf.Sin(a)));
            norms.Add(Vector3.down);
            uvs.Add(new Vector2(0.5f + 0.5f * Mathf.Cos(a), 0.5f + 0.5f * Mathf.Sin(a)));
        }
        for (int s = 0; s < segs; s++)
        {
            tris.Add(botCenter);
            tris.Add(botCenter + 1 + s);
            tris.Add(botCenter + 1 + ((s + 1) % segs));
        }

        int topCenter = verts.Count;
        verts.Add(new Vector3(0f, 0.5f, 0f)); norms.Add(Vector3.up); uvs.Add(new Vector2(0.5f, 0.5f));
        for (int s = 0; s < segs; s++)
        {
            float a = (2f * Mathf.PI * s) / segs;
            verts.Add(new Vector3(Mathf.Cos(a), 0.5f, Mathf.Sin(a)));
            norms.Add(Vector3.up);
            uvs.Add(new Vector2(0.5f + 0.5f * Mathf.Cos(a), 0.5f + 0.5f * Mathf.Sin(a)));
        }
        for (int s = 0; s < segs; s++)
        {
            tris.Add(topCenter);
            tris.Add(topCenter + 1 + ((s + 1) % segs));
            tris.Add(topCenter + 1 + s);
        }

        unitCylinderMesh = new Mesh { name = "MiSide_WoodenStickWedgeMesh", hideFlags = HideFlags.HideAndDontSave };
        unitCylinderMesh.vertices = verts.ToArray();
        unitCylinderMesh.normals = norms.ToArray();
        unitCylinderMesh.uv = uvs.ToArray();
        unitCylinderMesh.triangles = tris.ToArray();
        unitCylinderMesh.RecalculateBounds();
        return unitCylinderMesh;
    }

    private static Material GetStickMaterial()
    {
        if (stickMat != null) return stickMat;
        Material tpl = null;
        MiSideEnvironment.Materials.TryGetValue("Door Wooden 1", out tpl);
        stickMat = tpl != null ? new Material(tpl) : new Material(Shader.Find("Standard"));
        stickMat.name = "MiSide_WoodenStickWedgeMat";
        stickMat.hideFlags = HideFlags.HideAndDontSave;
        if (stickMat.HasProperty("_Color")) stickMat.SetColor("_Color", new Color(0.76f, 0.56f, 0.36f, 1f));
        if (stickMat.HasProperty("_BaseColor")) stickMat.SetColor("_BaseColor", new Color(0.76f, 0.56f, 0.36f, 1f));
        return stickMat;
    }

    private static void EnsurePromptUi()
    {
        if (promptGo != null) return;
        Transform canvasParent = null;
        var p = GetPickUp();
        if (p != null && p.mittenRing != null && p.mittenRing.transform.parent != null)
            canvasParent = p.mittenRing.transform.parent;
        if (canvasParent == null) return;

        Font f = MiSideFonts.UiFont ?? Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf") ?? Resources.GetBuiltinResource<Font>("Arial.ttf");
        promptGo = new GameObject("MiSide_WoodenStickPrompt");
        promptGo.layer = canvasParent.gameObject.layer;
        promptGo.transform.SetParent(canvasParent, false);
        var rt = promptGo.AddComponent<RectTransform>();
        rt.anchorMin = new Vector2(0.5f, 0.5f);
        rt.anchorMax = new Vector2(0.5f, 0.5f);
        rt.pivot = new Vector2(0.5f, 0.5f);
        rt.anchoredPosition = new Vector2(0f, -186f);
        rt.sizeDelta = new Vector2(480f, 38f);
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

    private static void SetPrompt(string txt, bool visible)
    {
        EnsurePromptUi();
        if (promptGo == null || promptText == null) return;
        if (visible && !string.IsNullOrEmpty(txt))
        {
            if (lastPrompt != txt) { promptText.text = txt; lastPrompt = txt; }
            if (!promptGo.activeSelf) promptGo.SetActive(true);
        }
        else if (promptGo.activeSelf)
        {
            promptGo.SetActive(false);
        }
    }

    private static bool IsInteriorDoorCandidate(GameObject go)
    {
        if (go == null) return false;
        if (!string.Equals(go.tag, "innerdoorClosed", StringComparison.Ordinal)) return false;
        string nm = go.name;
        return nm.StartsWith("Innerdoor", StringComparison.Ordinal);
    }

    private static bool IsPlayerHandsFree()
    {
        if (MiSideEnvironment.IsHoldingKitchenKnife || MiSideCooking.IsHoldingAnyItem ||
            MiSideWineCup.IsHoldingCup || MiSideLivingRoomTV.IsHoldingRemote)
            return false;
        var inv = GetInv();
        if (inv != null && inv.dropObjectButton != null && inv.dropObjectButton.activeInHierarchy) return false;
        var p = GetPickUp();
        if (p != null && p.dropObjectButton != null && p.dropObjectButton.activeInHierarchy) return false;
        return true;
    }

    internal static BarricadeAction FindLookedAction(Camera cam)
    {
        lookedDoorGo = null;
        lookedReclaimDoorId = -1;
        if (cam == null || Time.timeScale <= 0.01f || Cursor.visible ||
            CitlaliAnimExtras.IsHitCameraActive || CitlaliAnimExtras.IsPickpocketPullActive)
        {
            SetPrompt("", false);
            return BarricadeAction.None;
        }

        var inv = GetInv();
        bool holdingStick = inv != null && inv.havewoodenStick;

        // 1. Holding Wooden Stick -> aim at a closed, unbarricaded interior door to wedge it!
        if (holdingStick)
        {
            var hits = Physics.RaycastAll(cam.transform.position, cam.transform.forward, MaxInteractDist, -1, QueryTriggerInteraction.Ignore);
            if (hits != null && hits.Length > 0)
            {
                float bestDist = float.MaxValue;
                Collider closestCol = null;
                for (int i = 0; i < hits.Length; i++)
                {
                    var c = hits[i].collider;
                    if (c == null || c.name == "Player" || c.transform.IsChildOf(cam.transform.root)) continue;
                    if (hits[i].distance < bestDist) { bestDist = hits[i].distance; closestCol = c; }
                }
                if (closestCol != null && IsInteriorDoorCandidate(closestCol.gameObject) && !Barricades.ContainsKey(closestCol.gameObject.GetInstanceID()))
                {
                    lookedDoorGo = closestCol.gameObject;
                    SetPrompt("(F) Wedge door with wooden stick", true);
                    return BarricadeAction.PlaceStickOnDoor;
                }
            }
            SetPrompt("", false);
            return BarricadeAction.None;
        }

        // 2. Empty hands -> aim at a wedged stick on a door to remove & reclaim it!
        if (Barricades.Count > 0 && IsPlayerHandsFree())
        {
            var hits = Physics.RaycastAll(cam.transform.position, cam.transform.forward, MaxInteractDist, -1, QueryTriggerInteraction.Collide);
            if (hits != null && hits.Length > 0)
            {
                float bestDist = float.MaxValue;
                int bestId = -1;
                for (int i = 0; i < hits.Length; i++)
                {
                    var c = hits[i].collider;
                    if (c == null) continue;
                    foreach (var kv in Barricades)
                    {
                        if (kv.Value.StickCol == c && hits[i].distance < bestDist)
                        {
                            bestDist = hits[i].distance;
                            bestId = kv.Key;
                        }
                    }
                }
                if (bestId != -1)
                {
                    lookedReclaimDoorId = bestId;
                    SetPrompt("(F) Remove wooden stick", true);
                    return BarricadeAction.ReclaimStick;
                }
            }
        }

        SetPrompt("", false);
        return BarricadeAction.None;
    }

    internal static void ExecuteAction(BarricadeAction action, Camera cam)
    {
        if (cam == null) return;
        if (action == BarricadeAction.PlaceStickOnDoor && lookedDoorGo != null)
            PlaceStickOnDoor(lookedDoorGo, cam);
        else if (action == BarricadeAction.ReclaimStick && lookedReclaimDoorId != -1)
            ReclaimStick(lookedReclaimDoorId);
    }

    private static void PlaceStickOnDoor(GameObject doorGo, Camera cam)
    {
        var inv = GetInv();
        if (inv == null || !inv.havewoodenStick) return;
        int doorId = doorGo.GetInstanceID();
        if (Barricades.ContainsKey(doorId)) return;

        Transform doorTf = doorGo.transform;
        var mf = doorGo.GetComponent<MeshFilter>();
        Bounds b = (mf != null && mf.sharedMesh != null) ? mf.sharedMesh.bounds : new Bounds(new Vector3(7.36f, 11.50f, 0.19f), new Vector3(14.74f, 23.02f, 0.88f));
        Vector3 lo = b.min, hi = b.max;
        bool positiveX = Mathf.Abs(lo.x) < Mathf.Abs(hi.x);

        Vector3 doorCenterWorld = doorTf.TransformPoint(b.center);
        Vector3 doorPlusZ = (doorTf.TransformPoint(b.center + Vector3.forward) - doorCenterWorld).normalized;
        float side = Vector3.Dot(cam.transform.position - doorCenterWorld, doorPlusZ) >= 0f ? 1f : -1f;
        Vector3 outwardDir = doorPlusZ * side;
        outwardDir.y = 0f;
        if (outwardDir.sqrMagnitude < 1e-4f) outwardDir = Vector3.forward;
        outwardDir.Normalize();

        // Exact normalized door lever handle coordinates from miside-door.bin:
        //   lever spans x=[0.741..0.898], y=[0.471..0.483], z=[+1.057..+1.320] / [-0.320..-0.057]!
        // Place stick top tip snugly UNDERNEATH the lever (y=0.460) and clearly outside the panel slab (z=1.16 / -0.16)
        // plus +0.035u outward safety clearance so ZERO vertices ever clip into the door panel or handle!
        float lx = positiveX ? Mathf.Lerp(lo.x, hi.x, 0.82f) : Mathf.Lerp(hi.x, lo.x, 0.82f);
        float ly = Mathf.Lerp(lo.y, hi.y, 0.460f);
        float lz = side > 0f ? Mathf.Lerp(lo.z, hi.z, 1.16f) : Mathf.Lerp(lo.z, hi.z, -0.16f);
        Vector3 topWorld = doorTf.TransformPoint(new Vector3(lx, ly, lz)) + outwardDir * 0.035f;

        // Exact floor height right below the angled wedge footing via downward raycast
        float floorY = doorTf.TransformPoint(new Vector3(lx, lo.y, lz)).y;
        Vector3 floorProbe = topWorld + outwardDir * 1.10f + Vector3.up * 0.6f;
        var fhits = Physics.RaycastAll(floorProbe, Vector3.down, 6.0f, ~((1 << 2) | (1 << 8) | (1 << 10)), QueryTriggerInteraction.Ignore);
        if (fhits != null && fhits.Length > 0)
        {
            float bestD = float.MaxValue;
            for (int i = 0; i < fhits.Length; i++)
            {
                var h = fhits[i];
                if (h.collider == null || h.collider.isTrigger || h.normal.y < 0.75f) continue;
                if (h.collider.transform.IsChildOf(doorTf)) continue;
                if (h.distance < bestD) { bestD = h.distance; floorY = h.point.y; }
            }
        }

        // Compute ~30 deg horizontal run away from door, clamped if an opposite wall/furniture is close!
        float height = Mathf.Max(0.85f, topWorld.y - floorY);
        float runDist = Mathf.Clamp(height * 0.56f, 0.85f, 1.42f);
        Vector3 wallProbeStart = new Vector3(topWorld.x, floorY + 0.35f, topWorld.z) + outwardDir * 0.14f;
        if (Physics.Raycast(wallProbeStart, outwardDir, out RaycastHit whit, runDist + 0.16f, ~((1 << 2) | (1 << 8) | (1 << 10)), QueryTriggerInteraction.Ignore))
        {
            if (whit.collider != null && !whit.collider.transform.IsChildOf(doorTf))
                runDist = Mathf.Max(0.45f, whit.distance - 0.10f);
        }

        Vector3 botWorld = new Vector3(topWorld.x + outwardDir.x * runDist, floorY + StickRadius, topWorld.z + outwardDir.z * runDist);
        Vector3 dir = topWorld - botWorld;
        float len = dir.magnitude;
        if (len < 0.4f) return;

        // Consume Wooden Stick from player hand cleanly
        inv.havewoodenStick = false;
        if (inv.woodenStick != null) inv.woodenStick.SetActive(false);
        if (inv.woodenStickText != null) inv.woodenStickText.SetActive(false);
        if (inv.dropObjectButton != null) inv.dropObjectButton.SetActive(false);
        var p = GetPickUp();
        if (p != null)
        {
            if (p.woodenStick != null) p.woodenStick.SetActive(false);
            if (p.dropObjectButton != null) p.dropObjectButton.SetActive(false);
            if (p.plockaUppObject != null)
                AudioSource.PlayClipAtPoint(p.plockaUppObject, topWorld, Mathf.Clamp01(0.90f * MiSideMusic.SfxVolume));
        }

        var stickGo = new GameObject("MiSide_BarricadeWoodenStick_" + doorId);
        stickGo.transform.position = 0.5f * (botWorld + topWorld);
        stickGo.transform.rotation = Quaternion.FromToRotation(Vector3.up, dir / len);
        stickGo.transform.localScale = new Vector3(StickRadius, len, StickRadius);
        stickGo.AddComponent<MeshFilter>().sharedMesh = GetUnitStickMesh();
        var mr = stickGo.AddComponent<MeshRenderer>();
        mr.sharedMaterial = GetStickMaterial();
        mr.shadowCastingMode = ShadowCastingMode.On;
        mr.receiveShadows = true;

        var col = stickGo.AddComponent<BoxCollider>();
        col.center = Vector3.zero;
        col.size = new Vector3(3.2f, 1.0f, 3.2f);
        col.isTrigger = true; // Never snags player movement while easily raycastable to reclaim!

        Barricades[doorId] = new BarricadeEntry
        {
            DoorGo = doorGo,
            DoorTf = doorTf,
            ClosedLocalRot = doorTf.localRotation,
            ClosedLocalPos = doorTf.localPosition,
            DoorAnim = doorGo.GetComponent<Animation>(),
            StickGo = stickGo,
            StickCol = col,
            BasePos = stickGo.transform.position,
            BaseRot = stickGo.transform.rotation,
            OutwardDir = outwardDir,
            Length = len,
            BreakProgress = 0f,
            NextBangAt = 0f,
            ShakeTimer = 0f
        };
        SetPrompt("", false);
        Log?.Invoke("[DoorBarricade] Wedged Wooden Stick under handle of '" + doorGo.name + "' (len=" + len.ToString("F2") + ", run=" + runDist.ToString("F2") + ", floorY=" + floorY.ToString("F2") + ").");
    }

    private static void ReclaimStick(int doorId)
    {
        if (!Barricades.TryGetValue(doorId, out var be)) return;
        var inv = GetInv();
        var p = GetPickUp();
        if (inv != null)
        {
            inv.havewoodenStick = true;
            if (inv.woodenStick != null) inv.woodenStick.SetActive(true);
            if (inv.dropObjectButton != null) inv.dropObjectButton.SetActive(true);
        }
        if (p != null)
        {
            if (p.woodenStick != null) p.woodenStick.SetActive(true);
            if (p.dropObjectButton != null) p.dropObjectButton.SetActive(true);
            if (p.plockaUppObject != null && be.StickGo != null)
                AudioSource.PlayClipAtPoint(p.plockaUppObject, be.StickGo.transform.position, Mathf.Clamp01(0.85f * MiSideMusic.SfxVolume));
        }
        if (be.StickGo != null) UnityEngine.Object.Destroy(be.StickGo);
        Barricades.Remove(doorId);
        SetPrompt("", false);
        Log?.Invoke("[DoorBarricade] Player reclaimed Wooden Stick from door.");
    }

    private static void SnapBarricadeStick(BarricadeEntry be)
    {
        if (be.StickGo == null) return;
        Vector3 center = be.BasePos;
        Quaternion rot = be.BaseRot;
        Vector3 up = rot * Vector3.up;
        float halfLen = be.Length * 0.48f;

        // Play loud wood snap/break sound
        var p = GetPickUp();
        if (cachedOpenDoors == null) cachedOpenDoors = Fast.Find<openDoors>();
        AudioClip snapClip = (cachedOpenDoors != null && cachedOpenDoors.doorLockedLjud != null)
            ? cachedOpenDoors.doorLockedLjud
            : (p != null ? p.doorLocked : null);
        if (snapClip != null)
            AudioSource.PlayClipAtPoint(snapClip, center, Mathf.Clamp01(1.0f * MiSideMusic.SfxVolume));

        // Spawn 2 tumbling broken wooden halves flying inward away from the door!
        for (int h = 0; h < 2; h++)
        {
            float sign = h == 0 ? -1f : 1f;
            var go = new GameObject("MiSide_BrokenStickHalf_" + h);
            go.transform.position = center + up * (sign * halfLen * 0.52f);
            go.transform.rotation = rot;
            go.transform.localScale = new Vector3(StickRadius, halfLen, StickRadius);
            go.AddComponent<MeshFilter>().sharedMesh = GetUnitStickMesh();
            var mr = go.AddComponent<MeshRenderer>();
            mr.sharedMaterial = GetStickMaterial();
            var bc = go.AddComponent<BoxCollider>();
            bc.size = new Vector3(1.8f, 0.95f, 1.8f);
            var rb = go.AddComponent<Rigidbody>();
            rb.mass = 0.4f;
            rb.velocity = be.OutwardDir * UnityEngine.Random.Range(2.4f, 3.8f) + Vector3.up * UnityEngine.Random.Range(1.2f, 2.4f) + UnityEngine.Random.insideUnitSphere * 0.9f;
            rb.angularVelocity = UnityEngine.Random.insideUnitSphere * 12f;
            Debris.Add(new BrokenHalf { Go = go, LifeRemaining = 4.5f });
        }

        UnityEngine.Object.Destroy(be.StickGo);
        be.StickGo = null;
        Log?.Invoke("[DoorBarricade] Citlali broke through the Wooden Stick barricade on '" + (be.DoorGo != null ? be.DoorGo.name : "?") + "'!");
    }

    internal static void Tick()
    {
        Scene sc = SceneManager.GetActiveScene();
        if (!sc.IsValid() || !sc.isLoaded || sc.name != "Scene")
        {
            if (sceneHandle != int.MinValue) ResetScene();
            return;
        }
        if (sc.handle != sceneHandle)
        {
            ResetScene();
            sceneHandle = sc.handle;
        }
        if (Time.timeScale <= 0.01f) return;

        float dt = Mathf.Min(Time.deltaTime, 0.05f);

        // Clean up snapped debris halves after 4.5s
        for (int i = Debris.Count - 1; i >= 0; i--)
        {
            Debris[i].LifeRemaining -= dt;
            if (Debris[i].LifeRemaining <= 0f || Debris[i].Go == null)
            {
                if (Debris[i].Go != null) UnityEngine.Object.Destroy(Debris[i].Go);
                Debris.RemoveAt(i);
            }
        }

        if (Barricades.Count == 0) return;

        if (cachedAi == null || cachedAi.gameObject == null)
            cachedAi = Fast.Find<EnemyAIGranny>();
        bool aiActive = cachedAi != null && cachedAi.gameObject.activeInHierarchy && cachedAi.enabled &&
                        !CitlaliAnimExtras.IsKnockedOut && !MiSideWineCup.IsCitlaliDrinking &&
                        PlayerPrefs.GetInt("DiffData", 0) != 4;
        Vector3 aiPos = aiActive ? cachedAi.transform.position : Vector3.zero;

        RemoveKeys.Clear();
        foreach (var kv in Barricades)
        {
            var be = kv.Value;
            if (be.DoorGo == null || be.DoorTf == null || be.StickGo == null)
            {
                RemoveKeys.Add(kv.Key);
                continue;
            }

            // Lock the barricaded door firmly closed (zero swing / animation bypass!)
            if (be.DoorAnim != null && be.DoorAnim.isPlaying)
                be.DoorAnim.Stop();
            be.DoorTf.localRotation = be.ClosedLocalRot;
            be.DoorTf.localPosition = be.ClosedLocalPos;
            if (!string.Equals(be.DoorGo.tag, "innerdoorClosed", StringComparison.Ordinal))
                be.DoorGo.tag = "innerdoorClosed";

            // Check if Citlali is pushing/trying to open this barricaded door
            if (aiActive)
            {
                Vector3 d = aiPos - be.BasePos;
                float horiz = new Vector2(d.x, d.z).magnitude;
                if (horiz <= 3.85f && Mathf.Abs(d.y) < 3.5f)
                {
                    // Hold Citlali right outside the door while she pushes & bangs against the barricade!
                    be.BreakProgress += dt;
                    if (cachedAi.navComponent != null && cachedAi.navComponent.isOnNavMesh)
                        cachedAi.navComponent.velocity *= 0.25f;

                    if (Time.time >= be.NextBangAt)
                    {
                        be.NextBangAt = Time.time + 1.35f;
                        be.ShakeTimer = 0.22f;
                        if (cachedOpenDoors == null) cachedOpenDoors = Fast.Find<openDoors>();
                        AudioClip bang = (cachedOpenDoors != null && cachedOpenDoors.doorLockedLjud != null)
                            ? cachedOpenDoors.doorLockedLjud
                            : (GetPickUp() != null ? GetPickUp().doorLocked : null);
                        if (bang != null)
                            AudioSource.PlayClipAtPoint(bang, be.BasePos, Mathf.Clamp01(0.85f * MiSideMusic.SfxVolume));
                    }

                    if (be.BreakProgress >= CitlaliBreakDuration)
                    {
                        SnapBarricadeStick(be);
                        RemoveKeys.Add(kv.Key);
                        continue;
                    }
                }
            }

            // Visible tremble when Citlali bangs against the door
            if (be.ShakeTimer > 0f)
            {
                be.ShakeTimer -= dt;
                float amp = Mathf.Clamp01(be.ShakeTimer / 0.22f) * 0.032f;
                be.StickGo.transform.position = be.BasePos + be.OutwardDir * (Mathf.Sin(Time.time * 58f) * amp);
            }
            else
            {
                be.StickGo.transform.position = be.BasePos;
            }
        }
        for (int i = 0; i < RemoveKeys.Count; i++)
            Barricades.Remove(RemoveKeys[i]);
    }

    internal static void ResetScene()
    {
        foreach (var kv in Barricades)
            if (kv.Value.StickGo != null) UnityEngine.Object.Destroy(kv.Value.StickGo);
        Barricades.Clear();
        RemoveKeys.Clear();
        for (int i = 0; i < Debris.Count; i++)
            if (Debris[i].Go != null) UnityEngine.Object.Destroy(Debris[i].Go);
        Debris.Clear();
        if (promptGo != null) UnityEngine.Object.Destroy(promptGo);
        promptGo = null; promptText = null; lastPrompt = "";
        lookedDoorGo = null; lookedReclaimDoorId = -1;
        cachedInv = null; cachedPickUp = null; cachedAi = null; cachedOpenDoors = null;
        sceneHandle = int.MinValue;
    }

    internal static void Dispose()
    {
        ResetScene();
        if (unitCylinderMesh != null) UnityEngine.Object.Destroy(unitCylinderMesh);
        if (stickMat != null) UnityEngine.Object.Destroy(stickMat);
        unitCylinderMesh = null; stickMat = null;
    }
}
