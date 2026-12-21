using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using BepInEx;
using UnityEngine;
using UnityEngine.AI;
using UnityEngine.SceneManagement;

/// <summary>
/// Image 5: Level 5 Basement-to-Backyard Crawl-Tunnel shooting gallery:
///   1. Raises the tunnel entrance sill (Y=7.22..8.38) so the player can no longer walk/crawl through,
///      while keeping an open shooting window (Y=8.38..9.51) looking straight down the tunnel.
///   2. Spawns Hilichurl Archery Target (miside-archery-target.bin, magic MIARC001) inside the tunnel.
///   3. Shooting it with the Crossbow sticks the arrow right onto the target board; hitting the bullseye
///      immediately unlocks the "Highscore" achievement!
/// </summary>
internal static class MiSideArcheryTarget
{
    internal static Action<string> Log;

    // Placement inside Level 5 Back Tunnel (X=[4.00..5.40], Y=[7.20..9.51], Z=[-28.6..-20.0])
    private static readonly Vector3 TargetWorldPos = new Vector3(4.70f, 7.22f, -22.20f);
    private const float TargetScale = 0.78f;

    // Persistent loaded payload (MIARC001)
    private static bool loadAttempted;
    private static bool loaded;
    private static Vector3 boardLocalCenter;
    private static float boardLocalRad = 0.514f;
    private static float bullseyeLocalRad = 0.175f;
    private static Texture2D[] targetTextures;
    private static Mesh targetMesh;

    // Per-scene runtime state
    private static int activeSceneHandle = int.MinValue;
    private static bool spawnedForScene;
    private static GameObject rootGo;
    private static GameObject targetGo;
    private static BoxCollider targetBoardCol;
    private static readonly List<Material> OwnedMats = new List<Material>();
    private static readonly List<Mesh> OwnedMeshes = new List<Mesh>();
    private static readonly HashSet<int> StuckArrowIds = new HashSet<int>();

    // Crossbow shot raycast fallback state
    private static InventoryController cachedInv;
    private static bool lastHadLoadedArrow;
    private static bool pendingShotCheck;
    private static float pendingShotTimer;
    private static Vector3 pendingShotHitPt;
    private static Vector3 pendingShotDir;
    private static bool pendingShotBullseye;
    private static bool shotHandledByRealArrow;

    private static Vector3 BullseyeWorldCenter =>
        TargetWorldPos + new Vector3(boardLocalCenter.x * TargetScale, boardLocalCenter.y * TargetScale, boardLocalCenter.z * TargetScale);
    private static float BoardWorldRad => boardLocalRad * TargetScale;
    private static float BullseyeWorldRad => bullseyeLocalRad * TargetScale;

    private static unsafe Texture2D ReadTexture(BinaryReader r, string name)
    {
        int w = r.ReadInt32();
        int h = r.ReadInt32();
        int len = r.ReadInt32();
        byte[] raw = r.ReadBytes(len);
        if (raw.Length != len) throw new EndOfStreamException("Truncated MIARC001 texture " + name);
        var tex = new Texture2D(w, h, TextureFormat.RGBA32, false)
        {
            name = name,
            wrapMode = TextureWrapMode.Repeat,
            filterMode = FilterMode.Bilinear,
            anisoLevel = 8,
            hideFlags = HideFlags.HideAndDontSave
        };
        fixed (byte* ptr = raw)
            tex.LoadRawTextureData((IntPtr)ptr, raw.Length);
        tex.Apply(false, false);
        return tex;
    }

    private static bool EnsureLoaded()
    {
        if (loadAttempted) return loaded;
        loadAttempted = true;
        string path = Path.Combine(Paths.PluginPath, "CitlaliMod", "miside-archery-target.bin");
        if (!File.Exists(path))
        {
            Log?.Invoke("[Archery] Missing miside-archery-target.bin at " + path);
            return false;
        }
        try
        {
            using (var r = CitlaliAnimExtras.OpenPayloadReader(path))
            {
                if (Encoding.ASCII.GetString(r.ReadBytes(8)) != "MIARC001")
                    throw new InvalidDataException("miside-archery-target.bin magic mismatch");
                boardLocalCenter = new Vector3(r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
                boardLocalRad = r.ReadSingle();
                bullseyeLocalRad = r.ReadSingle();
                int tc = r.ReadInt32();
                targetTextures = new Texture2D[tc];
                for (int i = 0; i < tc; i++)
                    targetTextures[i] = ReadTexture(r, "MiSide_ArcheryTex_" + i);

                int vc = r.ReadInt32();
                int sc = r.ReadInt32();
                var v = new Vector3[vc];
                var n = new Vector3[vc];
                var u = new Vector2[vc];
                for (int i = 0; i < vc; i++) v[i] = new Vector3(r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
                for (int i = 0; i < vc; i++) n[i] = new Vector3(r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
                for (int i = 0; i < vc; i++) u[i] = new Vector2(r.ReadSingle(), r.ReadSingle());

                targetMesh = new Mesh
                {
                    name = "MiSide_HilichurlArcheryTarget_Mesh",
                    hideFlags = HideFlags.HideAndDontSave,
                    subMeshCount = sc
                };
                targetMesh.vertices = v;
                targetMesh.normals = n;
                targetMesh.uv = u;
                for (int s = 0; s < sc; s++)
                {
                    int ic = r.ReadInt32();
                    var idx = new int[ic];
                    for (int i = 0; i < ic; i++) idx[i] = r.ReadInt32();
                    targetMesh.SetTriangles(idx, s);
                }
                targetMesh.RecalculateBounds();
                loaded = true;
                Log?.Invoke("[Archery] Loaded MIARC001 Hilichurl Archery Target (verts=" + vc +
                    ", bullseyeWorld=" + BullseyeWorldCenter.ToString("F2") + ", r=" + BullseyeWorldRad.ToString("F3") + ").");
            }
        }
        catch (Exception ex)
        {
            Log?.Invoke("[Archery] Failed loading miside-archery-target.bin: " + ex);
            loaded = false;
        }
        return loaded;
    }

    private static Material CreateLitMaterial(Texture2D tex, string name)
    {
        var dw = MiSideEnvironment.DrawWorldTemplate;
        Material m;
        if (dw != null)
            m = new Material(dw) { name = name, hideFlags = HideFlags.HideAndDontSave };
        else
            m = new Material(Shader.Find("Standard") ?? Shader.Find("Unlit/Texture")) { name = name, hideFlags = HideFlags.HideAndDontSave };
        if (tex != null && m.HasProperty("_MainTex")) m.SetTexture("_MainTex", tex);
        if (m.HasProperty("_Color")) m.SetColor("_Color", Color.white);
        if (m.HasProperty("_Cull")) m.SetInt("_Cull", 0);
        if (m.HasProperty("_Metallic")) m.SetFloat("_Metallic", 0f);
        if (m.HasProperty("_Glossiness")) m.SetFloat("_Glossiness", 0f);
        if (m.HasProperty("_EmissionMap")) m.SetTexture("_EmissionMap", null);
        if (m.HasProperty("_EmissionColor")) m.SetColor("_EmissionColor", Color.black);
        if (m.HasProperty("_Emission")) m.SetFloat("_Emission", 0f);
        m.DisableKeyword("_EMISSION");
        OwnedMats.Add(m);
        return m;
    }

    private static Mesh BuildBoxMesh(string name, Vector3 lo, Vector3 hi)
    {
        float x0 = lo.x, y0 = lo.y, z0 = lo.z, x1 = hi.x, y1 = hi.y, z1 = hi.z;
        var v = new Vector3[]
        {
            // -Z (South, facing player in basement!)
            new Vector3(x0,y0,z0), new Vector3(x0,y1,z0), new Vector3(x1,y1,z0), new Vector3(x1,y0,z0),
            // +Z (North)
            new Vector3(x1,y0,z1), new Vector3(x1,y1,z1), new Vector3(x0,y1,z1), new Vector3(x0,y0,z1),
            // +Y (Top sill ledge)
            new Vector3(x0,y1,z0), new Vector3(x0,y1,z1), new Vector3(x1,y1,z1), new Vector3(x1,y1,z0),
            // -X
            new Vector3(x0,y0,z1), new Vector3(x0,y1,z1), new Vector3(x0,y1,z0), new Vector3(x0,y0,z0),
            // +X
            new Vector3(x1,y0,z0), new Vector3(x1,y1,z0), new Vector3(x1,y1,z1), new Vector3(x1,y0,z1),
        };
        var n = new Vector3[]
        {
            Vector3.back,Vector3.back,Vector3.back,Vector3.back,
            Vector3.forward,Vector3.forward,Vector3.forward,Vector3.forward,
            Vector3.up,Vector3.up,Vector3.up,Vector3.up,
            Vector3.left,Vector3.left,Vector3.left,Vector3.left,
            Vector3.right,Vector3.right,Vector3.right,Vector3.right,
        };
        float uW = (x1 - x0) / 4.0f, uH = (y1 - y0) / 4.0f, uD = (z1 - z0) / 4.0f;
        var u = new Vector2[]
        {
            new Vector2(0,0), new Vector2(0,uH), new Vector2(uW,uH), new Vector2(uW,0),
            new Vector2(0,0), new Vector2(0,uH), new Vector2(uW,uH), new Vector2(uW,0),
            new Vector2(0,0), new Vector2(0,uD), new Vector2(uW,uD), new Vector2(uW,0),
            new Vector2(0,0), new Vector2(0,uH), new Vector2(uD,uH), new Vector2(uD,0),
            new Vector2(0,0), new Vector2(0,uH), new Vector2(uD,uH), new Vector2(uD,0),
        };
        var t = new List<int>(30);
        for (int f = 0; f < 5; f++)
        {
            int b = f * 4;
            t.Add(b); t.Add(b + 1); t.Add(b + 2);
            t.Add(b); t.Add(b + 2); t.Add(b + 3);
        }
        var m = new Mesh { name = name, hideFlags = HideFlags.HideAndDontSave };
        m.vertices = v;
        m.normals = n;
        m.uv = u;
        m.triangles = t.ToArray();
        m.RecalculateBounds();
        OwnedMeshes.Add(m);
        return m;
    }

    private static void EnsureSpawned()
    {
        var scene = SceneManager.GetActiveScene();
        if (!scene.IsValid() || !scene.isLoaded || scene.name != "Scene") return;
        if (scene.handle != activeSceneHandle)
        {
            ResetScene();
            activeSceneHandle = scene.handle;
        }
        if (spawnedForScene) return;
        if (!EnsureLoaded() || targetMesh == null) return;
        if (MiSideEnvironment.DrawWorldTemplate == null) return;

        rootGo = new GameObject("MiSide_BasementArcheryGallery");
        rootGo.transform.position = Vector3.zero;
        rootGo.transform.rotation = Quaternion.identity;

        // 1. Raise the Level 5 Back Tunnel entrance sill (X=3.92..5.48, Y=7.22..8.38, Z=-28.72..-27.92)
        //    leaving an open shooting window at Y=8.38..9.51 so player CANNOT walk/crawl through,
        //    while Crossbow arrows fly cleanly straight down the tunnel!
        var sillGo = new GameObject("MiSide_RaisedTunnelSill");
        sillGo.transform.SetParent(rootGo.transform, false);
        var sillLo = new Vector3(3.92f, 7.22f, -28.72f);
        var sillHi = new Vector3(5.48f, 8.38f, -27.92f);
        sillGo.AddComponent<MeshFilter>().sharedMesh = BuildBoxMesh("MiSide_RaisedTunnelSill_Mesh", sillLo, sillHi);
        var sillMr = sillGo.AddComponent<MeshRenderer>();
        Material wallMat = null;
        if (!MiSideEnvironment.TryGetMaterial("BasementWall", out wallMat) || wallMat == null)
            MiSideEnvironment.TryGetMaterial("BasementConcrete", out wallMat);
        if (wallMat == null)
            MiSideEnvironment.TryGetMaterial("RoomWall", out wallMat);
        if (wallMat != null) sillMr.sharedMaterial = wallMat;
        sillMr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.On;
        sillMr.receiveShadows = true;

        var sillCol = sillGo.AddComponent<BoxCollider>();
        sillCol.center = (sillLo + sillHi) * 0.5f;
        sillCol.size = sillHi - sillLo;

        var sillNav = sillGo.AddComponent<NavMeshObstacle>();
        sillNav.shape = NavMeshObstacleShape.Box;
        sillNav.center = new Vector3(4.70f, 8.35f, -28.32f);
        sillNav.size = new Vector3(1.65f, 2.40f, 1.00f);
        sillNav.carving = true;
        sillNav.carveOnlyStationary = false;

        // 2. Spawn Hilichurl Archery Target inside the tunnel facing straight South (-Z) toward the window!
        targetGo = new GameObject("MiSide_HilichurlArcheryTarget");
        targetGo.transform.SetParent(rootGo.transform, false);
        targetGo.transform.position = TargetWorldPos;
        targetGo.transform.rotation = Quaternion.identity;
        targetGo.transform.localScale = Vector3.one * TargetScale;
        targetGo.AddComponent<MeshFilter>().sharedMesh = targetMesh;
        var tmr = targetGo.AddComponent<MeshRenderer>();
        var mats = new Material[targetTextures.Length];
        for (int i = 0; i < targetTextures.Length; i++)
            mats[i] = CreateLitMaterial(targetTextures[i], "MiSide_ArcheryMat_" + i);
        tmr.sharedMaterials = mats;
        tmr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.On;
        tmr.receiveShadows = true;

        // Board front hitbox (in targetGo local space) so Crossbow arrows & raycasts hit cleanly!
        targetBoardCol = targetGo.AddComponent<BoxCollider>();
        targetBoardCol.center = new Vector3(boardLocalCenter.x, boardLocalCenter.y, boardLocalCenter.z + 0.12f);
        targetBoardCol.size = new Vector3(boardLocalRad * 2.15f, boardLocalRad * 2.15f, 0.28f);

        // 3. Soft warm spotlight inside the tunnel so the Hilichurl target & red bullseye are clearly visible!
        var lightGo = new GameObject("MiSide_ArcheryTunnelLight");
        lightGo.transform.SetParent(rootGo.transform, false);
        lightGo.transform.position = new Vector3(4.70f, 9.10f, -23.85f);
        var lt = lightGo.AddComponent<Light>();
        lt.type = LightType.Point;
        lt.color = new Color(1.00f, 0.92f, 0.78f, 1f);
        lt.intensity = 1.55f;
        lt.range = 8.5f;
        lt.shadows = LightShadows.None;

        spawnedForScene = true;
        Log?.Invoke("[Archery] Raised Level 5 Back Tunnel sill (Y=8.38) & spawned Hilichurl Archery Target at " +
            TargetWorldPos.ToString("F2") + " (bullseye=" + BullseyeWorldCenter.ToString("F2") + ", r=" + BullseyeWorldRad.ToString("F3") + ").");
    }

    private static void SpawnStuckArrowVisual(Vector3 hitPos, Vector3 dir)
    {
        if (rootGo == null) return;
        Vector3 nDir = dir.sqrMagnitude > 1e-4f ? dir.normalized : Vector3.forward;
        // Place arrow pinned squarely into the front board face (Z = BullseyeWorldCenter.z)
        Vector3 pinPos = new Vector3(hitPos.x, hitPos.y, BullseyeWorldCenter.z - 0.02f);

        var arrowGo = new GameObject("MiSide_StuckCrossbowArrow");
        arrowGo.transform.SetParent(rootGo.transform, false);
        arrowGo.transform.position = pinPos;
        arrowGo.transform.rotation = Quaternion.LookRotation(nDir, Vector3.up);

        // Sleek dart shaft + metallic tip + bright fletching tail protruding out of the target board
        var shaft = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
        shaft.name = "Shaft";
        var sc = shaft.GetComponent<Collider>();
        if (sc != null) UnityEngine.Object.Destroy(sc);
        shaft.transform.SetParent(arrowGo.transform, false);
        shaft.transform.localPosition = new Vector3(0f, 0f, -0.20f);
        shaft.transform.localRotation = Quaternion.Euler(90f, 0f, 0f);
        shaft.transform.localScale = new Vector3(0.028f, 0.24f, 0.028f);
        var shaftMat = CreateLitMaterial(null, "MiSide_StuckArrowShaft");
        if (shaftMat.HasProperty("_Color")) shaftMat.SetColor("_Color", new Color(0.76f, 0.78f, 0.84f, 1f));
        shaft.GetComponent<MeshRenderer>().sharedMaterial = shaftMat;

        var fletch = GameObject.CreatePrimitive(PrimitiveType.Cube);
        fletch.name = "Fletching";
        var fc = fletch.GetComponent<Collider>();
        if (fc != null) UnityEngine.Object.Destroy(fc);
        fletch.transform.SetParent(arrowGo.transform, false);
        fletch.transform.localPosition = new Vector3(0f, 0f, -0.40f);
        fletch.transform.localRotation = Quaternion.Euler(0f, 0f, 45f);
        fletch.transform.localScale = new Vector3(0.095f, 0.095f, 0.11f);
        var fletchMat = CreateLitMaterial(null, "MiSide_StuckArrowFletch");
        if (fletchMat.HasProperty("_Color")) fletchMat.SetColor("_Color", new Color(0.95f, 0.30f, 0.42f, 1f));
        fletch.GetComponent<MeshRenderer>().sharedMaterial = fletchMat;

        StuckArrowIds.Add(arrowGo.GetInstanceID());
    }

    private static void RegisterTargetHit(Vector3 hitPos, Vector3 flightDir, GameObject realArrowGo)
    {
        Vector3 bc = BullseyeWorldCenter;
        Vector2 delta = new Vector2(hitPos.x - bc.x, hitPos.y - bc.y);
        float dist = delta.magnitude;
        bool isBullseye = dist <= BullseyeWorldRad;

        if (realArrowGo != null)
        {
            // Pin the actual fired Crossbow arrow directly onto the target board!
            StuckArrowIds.Add(realArrowGo.GetInstanceID());
            var rb = realArrowGo.GetComponent<Rigidbody>();
            if (rb != null)
            {
                rb.velocity = Vector3.zero;
                rb.angularVelocity = Vector3.zero;
                rb.isKinematic = true;
                rb.useGravity = false;
            }
            foreach (var col in realArrowGo.GetComponentsInChildren<Collider>(true))
                if (col != null) col.enabled = false;
            foreach (var mb in realArrowGo.GetComponents<MonoBehaviour>())
                if (mb != null) mb.enabled = false;
            Vector3 pinPos = new Vector3(hitPos.x, hitPos.y, bc.z - 0.03f);
            realArrowGo.transform.position = pinPos;
            if (flightDir.sqrMagnitude > 1e-4f)
                realArrowGo.transform.rotation = Quaternion.LookRotation(flightDir.normalized, Vector3.up);
            shotHandledByRealArrow = true;
        }
        else
        {
            SpawnStuckArrowVisual(hitPos, flightDir);
        }

        // Crisp impact sound on target hit
        var p = Fast.Find<PickUp>();
        if (p != null && p.plockaUppObject != null)
            AudioSource.PlayClipAtPoint(p.plockaUppObject, hitPos, Mathf.Clamp01(0.85f * MiSideMusic.SfxVolume));

        Log?.Invoke("[Archery] Crossbow arrow struck target at " + hitPos.ToString("F2") +
            " (distFromBullseye=" + dist.ToString("F3") + ", bullseyeRad=" + BullseyeWorldRad.ToString("F3") + ", BULLSEYE=" + isBullseye + ")!");

        if (isBullseye)
            MiSideAchievements.UnlockHighscore();
    }

    private static float arrowInAirUntil;
    private static void ScanFlyingArrows()
    {
        Vector3 bc = BullseyeWorldCenter;
        float maxBoardR = BoardWorldRad + 0.14f;
        var allRbs = UnityEngine.Object.FindObjectsOfType<Rigidbody>();
        if (allRbs == null) return;
        for (int i = 0; i < allRbs.Length; i++)
        {
            var rb = allRbs[i];
            if (rb == null || !rb.gameObject.activeInHierarchy) continue;
            int id = rb.gameObject.GetInstanceID();
            if (StuckArrowIds.Contains(id)) continue;
            string nm = rb.gameObject.name;
            if (nm.IndexOf("Arrow", StringComparison.OrdinalIgnoreCase) < 0 &&
                nm.IndexOf("Pil", StringComparison.OrdinalIgnoreCase) < 0 &&
                nm.IndexOf("Dart", StringComparison.OrdinalIgnoreCase) < 0)
                continue;
            if (nm.Equals("SParrow", StringComparison.OrdinalIgnoreCase) ||
                nm.Equals("ArrowRay", StringComparison.OrdinalIgnoreCase))
                continue;

            Vector3 p = rb.transform.position;
            if (Mathf.Abs(p.z - bc.z) <= 0.55f &&
                Vector2.Distance(new Vector2(p.x, p.y), new Vector2(bc.x, bc.y)) <= maxBoardR)
            {
                Vector3 dir = rb.velocity.sqrMagnitude > 0.25f ? rb.velocity.normalized : rb.transform.forward;
                RegisterTargetHit(p, dir, rb.gameObject);
            }
        }
    }

    internal static void Tick(Camera cam)
    {
        EnsureSpawned();
        if (!spawnedForScene || Time.timeScale <= 0.01f) return;

        // Path A: Catch any real flying Crossbow arrow hitting the target board and pin it right on the board!
        // This looks at every physics object in the house, so only do it while an arrow could be in the air.
        if (Input.GetMouseButtonDown(0))
        {
            var shooter = Fast.Find<InventoryController>();
            if (shooter != null && shooter.havearmborst) arrowInAirUntil = Time.time + 5f;
        }
        if (Time.time < arrowInAirUntil) ScanFlyingArrows();

        // Path B: Also watch Crossbow fire (havearmborst + loaded arrow fired) with direct raycast fallback
        // so even instant-hit raycast arrows stick cleanly onto the target and award "Highscore" on bullseye!
        if (cachedInv == null)
            cachedInv = Fast.Find<InventoryController>();

        bool hasLoadedArrow = cachedInv != null && cachedInv.havearmborst && cachedInv.haveArrow;
        bool firedNow = (lastHadLoadedArrow && !hasLoadedArrow) ||
                        (hasLoadedArrow && cam != null && !Cursor.visible && Input.GetMouseButtonDown(0));
        lastHadLoadedArrow = hasLoadedArrow;

        if (firedNow && cam != null && targetBoardCol != null)
        {
            var hits = Physics.RaycastAll(cam.transform.position, cam.transform.forward, 26.0f, -1, QueryTriggerInteraction.Ignore);
            if (hits != null && hits.Length > 0)
            {
                float targetDist = float.MaxValue;
                float blockerDist = float.MaxValue;
                Vector3 hitPt = Vector3.zero;
                for (int i = 0; i < hits.Length; i++)
                {
                    var col = hits[i].collider;
                    if (col == null) continue;
                    float d = hits[i].distance;
                    if (col == targetBoardCol)
                    {
                        if (d < targetDist) { targetDist = d; hitPt = hits[i].point; }
                        continue;
                    }
                    if (col.isTrigger || col.name == "Player" || col.transform.IsChildOf(cam.transform.root)) continue;
                    if (d < blockerDist) blockerDist = d;
                }
                if (targetDist < 25.0f && targetDist < blockerDist + 0.05f)
                {
                    Vector3 bc = BullseyeWorldCenter;
                    float r = Vector2.Distance(new Vector2(hitPt.x, hitPt.y), new Vector2(bc.x, bc.y));
                    if (r <= BoardWorldRad + 0.06f)
                    {
                        pendingShotCheck = true;
                        pendingShotTimer = 0f;
                        pendingShotHitPt = hitPt;
                        pendingShotDir = cam.transform.forward;
                        pendingShotBullseye = r <= BullseyeWorldRad;
                        shotHandledByRealArrow = false;
                    }
                }
            }
        }

        if (pendingShotCheck)
        {
            pendingShotTimer += Mathf.Min(Time.deltaTime, 0.05f);
            if (shotHandledByRealArrow)
            {
                pendingShotCheck = false;
            }
            else if (pendingShotTimer >= 0.14f)
            {
                pendingShotCheck = false;
                RegisterTargetHit(pendingShotHitPt, pendingShotDir, null);
            }
        }
    }

    internal static void ResetScene()
    {
        if (rootGo != null) UnityEngine.Object.Destroy(rootGo);
        for (int i = 0; i < OwnedMats.Count; i++)
            if (OwnedMats[i] != null) UnityEngine.Object.Destroy(OwnedMats[i]);
        for (int i = 0; i < OwnedMeshes.Count; i++)
            if (OwnedMeshes[i] != null) UnityEngine.Object.Destroy(OwnedMeshes[i]);
        OwnedMats.Clear();
        OwnedMeshes.Clear();
        StuckArrowIds.Clear();
        rootGo = null;
        targetGo = null;
        targetBoardCol = null;
        cachedInv = null;
        lastHadLoadedArrow = false;
        pendingShotCheck = false;
        pendingShotTimer = 0f;
        shotHandledByRealArrow = false;
        spawnedForScene = false;
        activeSceneHandle = int.MinValue;
    }

    internal static void Dispose()
    {
        ResetScene();
        if (targetMesh != null) UnityEngine.Object.Destroy(targetMesh);
        if (targetTextures != null)
        {
            for (int i = 0; i < targetTextures.Length; i++)
                if (targetTextures[i] != null) UnityEngine.Object.Destroy(targetTextures[i]);
        }
        targetMesh = null;
        targetTextures = null;
        loadAttempted = false;
        loaded = false;
    }
}
