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
using UnityStandardAssets.Characters.FirstPerson;

// Replaces Granny's native BearTrap visuals with animated Femboy Note (femboy note open.blend & femboy note close.blend)
// AND implements the "More Femboy Note" pre-game option:
//   - Pre-places 3 Femboy Note traps along key main walkways at the start of the run.
//   - Increases Citlali's patrol trap-drop frequency to 3x normal (~24-34s while walking, >= 12u spacing, max 9 traps)
//     so she drops them gradually along her patrol path instead of spamming them!
//   - Plays the full 31-frame OPEN animation when Citlali drops a trap, and snaps SHUT (15-frame CLOSE animation)
//     the instant the player steps on it, drops an item onto it, or shoots it!
internal static class MiSideFemboyTrap
{
    internal static Action<string> Log;

    private sealed class TrapAsset
    {
        internal Color BaseColor;
        internal Texture2D NoteTex;
        internal int VertCount;
        internal Vector2[] Uv;
        internal int[] Sub0;
        internal int[] Sub1;
        internal int OpenFrames;
        internal float OpenFps;
        internal Vector3[][] OpenPos;
        internal Vector3[][] OpenNor;
        internal int CloseFrames;
        internal float CloseFps;
        internal Vector3[][] ClosePos;
        internal Vector3[][] CloseNor;
        internal Material BaseMat;
        internal Material NoteMat;
        internal bool UsesFallbackMat;
    }

    private sealed class TrackedTrap
    {
        internal BearTrap NativeTrap;
        internal Rigidbody NativeRb;
        internal Transform NativeJawHsida;
        internal Transform NativeJawVsida;
        internal Quaternion InitHsidaRot;
        internal Quaternion InitVsidaRot;
        internal GameObject VisualGo;
        internal Mesh RuntimeMesh;
        internal Vector3[] WorkPos;
        internal Vector3[] WorkNor;
        internal bool ClosedStarted;
        internal bool StuckColliderExpanded;
        internal bool HasCachedFloorY;
        internal float CachedFloorY;
        internal Vector3 LastFloorProbePos;
        internal float Age;
        internal float AnimTime;
        internal bool AnimFinished;
    }

    private static bool loadAttempted;
    private static TrapAsset asset;
    private static int sceneHandle = int.MinValue;
    private static readonly Dictionary<int, TrackedTrap> Tracked = new Dictionary<int, TrackedTrap>();
    private static readonly List<int> DeadKeys = new List<int>();
    private static float nextScanAt;
    private static seeBearTrap cachedSeeBearTrap;
    private static float fHoldProgress;
    private static bool forcedTrapUiVisible;

    // "More Femboy Note" mode state (true 3x normal frequency, wide spacing, max 9 traps!)
    private static bool preplacedDone;
    private static float sceneElapsed;
    private static float patrolDropTimer;
    private static EnemyAIGranny cachedAi;

    private const int MaxActiveTraps = 9;
    private const float MinTrapSpacing = 12.0f;
    private static readonly Vector3 PlayerBedPos = new Vector3(14.5f, 20.1f, -6.5f);

    // 3 key walkways for pre-placed Femboy Note traps when "More Femboy Note" is enabled
    private static readonly Vector3[] PreplaceWaypoints = new[]
    {
        new Vector3( 4.10f, 14.8f, -3.40f), // Foyer main walkway near front door & stairs
        new Vector3( 9.60f, 14.8f,  2.60f), // Kitchen doorway entrance
        new Vector3(-2.40f, 21.8f,  2.30f), // Upstairs main corridor outside bedrooms
    };

    private static bool IsMoreFemboyNoteActive()
    {
        return MiSideUIExtras.IsCitlaliJumpEnabled && PlayerPrefs.GetInt("DiffData", 0) != 4;
    }

    private static Vector3[][] ReadFrameVec3s(BinaryReader r, int frames, int vc)
    {
        var arr = new Vector3[frames][];
        for (int f = 0; f < frames; f++)
        {
            var v = new Vector3[vc];
            for (int i = 0; i < vc; i++)
                v[i] = new Vector3(r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
            arr[f] = v;
        }
        return arr;
    }

    private static unsafe Texture2D CreateTexture(int w, int h, byte[] rgba, string name)
    {
        var tex = new Texture2D(w, h, TextureFormat.RGBA32, false)
        {
            name = name,
            wrapMode = TextureWrapMode.Clamp,
            filterMode = FilterMode.Bilinear,
            anisoLevel = 4,
            hideFlags = HideFlags.HideAndDontSave
        };
        fixed (byte* ptr = rgba)
            tex.LoadRawTextureData((IntPtr)ptr, rgba.Length);
        tex.Apply(false, false);
        return tex;
    }

    private static Material CreateLitMaterial(Texture2D tex, Color tint, string name, out bool fallback)
    {
        var dw = MiSideEnvironment.DrawWorldTemplate;
        if (dw != null)
        {
            var m = new Material(dw) { name = name, hideFlags = HideFlags.HideAndDontSave };
            if (m.HasProperty("_MainTex")) { m.SetTexture("_MainTex", tex != null ? tex : Texture2D.whiteTexture); m.SetTextureScale("_MainTex", Vector2.one); m.SetTextureOffset("_MainTex", Vector2.zero); }
            if (m.HasProperty("_BaseMap")) m.SetTexture("_BaseMap", tex != null ? tex : Texture2D.whiteTexture);
            if (m.HasProperty("_BumpMap")) m.SetTexture("_BumpMap", null);
            if (m.HasProperty("_Color")) m.SetColor("_Color", tint);
            if (m.HasProperty("_BaseColor")) m.SetColor("_BaseColor", tint);
            fallback = false;
            return m;
        }
        var sh = Shader.Find("Standard") ?? Shader.Find("Unlit/Texture");
        var fb = new Material(sh) { name = name, hideFlags = HideFlags.HideAndDontSave };
        if (fb.HasProperty("_MainTex")) fb.SetTexture("_MainTex", tex != null ? tex : Texture2D.whiteTexture);
        if (fb.HasProperty("_Color")) fb.SetColor("_Color", tint);
        fallback = true;
        return fb;
    }

    private static bool EnsureLoaded()
    {
        if (loadAttempted) return asset != null;
        loadAttempted = true;
        string path = Path.Combine(Paths.PluginPath, "CitlaliMod", "miside-femboy-trap.bin");
        if (!File.Exists(path) || CitlaliAnimExtras.MModelOpen == null)
        {
            Log?.Invoke("[FemboyTrap] Missing payload: " + path);
            return false;
        }
        try
        {
            var a = new TrapAsset();
            using (var r = (BinaryReader)CitlaliAnimExtras.MModelOpen.Invoke(null, new object[] { path }))
            {
                string magic = Encoding.ASCII.GetString(r.ReadBytes(8));
                if (magic != "MIFBT001")
                    throw new InvalidDataException("Bad MIFBT001 magic: " + magic);
                a.BaseColor = new Color(r.ReadSingle(), r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
                int tw = r.ReadInt32();
                int th = r.ReadInt32();
                int tlen = r.ReadInt32();
                byte[] rgba = r.ReadBytes(tlen);
                a.NoteTex = CreateTexture(tw, th, rgba, "MiSide_FemboyNoteTex");

                a.VertCount = r.ReadInt32();
                a.Uv = new Vector2[a.VertCount];
                for (int i = 0; i < a.VertCount; i++)
                    a.Uv[i] = new Vector2(r.ReadSingle(), r.ReadSingle());
                int i0 = r.ReadInt32();
                int i1 = r.ReadInt32();
                a.Sub0 = new int[i0];
                for (int i = 0; i < i0; i++) a.Sub0[i] = r.ReadInt32();
                a.Sub1 = new int[i1];
                for (int i = 0; i < i1; i++) a.Sub1[i] = r.ReadInt32();

                a.OpenFrames = r.ReadInt32();
                a.OpenFps = r.ReadSingle();
                a.OpenPos = ReadFrameVec3s(r, a.OpenFrames, a.VertCount);
                a.OpenNor = ReadFrameVec3s(r, a.OpenFrames, a.VertCount);

                a.CloseFrames = r.ReadInt32();
                a.CloseFps = r.ReadSingle();
                a.ClosePos = ReadFrameVec3s(r, a.CloseFrames, a.VertCount);
                a.CloseNor = ReadFrameVec3s(r, a.CloseFrames, a.VertCount);
            }
            a.BaseMat = CreateLitMaterial(null, a.BaseColor, "MiSide_FemboyNote_Base", out bool fb1);
            a.NoteMat = CreateLitMaterial(a.NoteTex, Color.white, "MiSide_FemboyNote_Page", out bool fb2);
            a.UsesFallbackMat = fb1 || fb2;
            asset = a;
            Log?.Invoke("[FemboyTrap] Loaded MIFBT001: verts=" + a.VertCount + ", open=" + a.OpenFrames + "f, close=" + a.CloseFrames + "f, tex=" + a.NoteTex.width + "x" + a.NoteTex.height);
            return true;
        }
        catch (Exception ex)
        {
            Log?.Invoke("[FemboyTrap] Load failed: " + ex);
            return false;
        }
    }

    private static void TryUpgradeFallbackMaterials()
    {
        if (asset == null || !asset.UsesFallbackMat || MiSideEnvironment.DrawWorldTemplate == null) return;
        if (asset.BaseMat != null) UnityEngine.Object.Destroy(asset.BaseMat);
        if (asset.NoteMat != null) UnityEngine.Object.Destroy(asset.NoteMat);
        asset.BaseMat = CreateLitMaterial(null, asset.BaseColor, "MiSide_FemboyNote_Base", out bool fb1);
        asset.NoteMat = CreateLitMaterial(asset.NoteTex, Color.white, "MiSide_FemboyNote_Page", out bool fb2);
        asset.UsesFallbackMat = fb1 || fb2;
        var mats = new[] { asset.BaseMat, asset.NoteMat };
        foreach (var kv in Tracked)
        {
            if (kv.Value.VisualGo != null)
            {
                var mr = kv.Value.VisualGo.GetComponent<MeshRenderer>();
                if (mr != null) mr.sharedMaterials = mats;
            }
        }
    }

    private static bool IsUnderGameOver(Transform tf)
    {
        for (Transform cur = tf; cur != null; cur = cur.parent)
            if (cur.name.StartsWith("GameOver", StringComparison.OrdinalIgnoreCase))
                return true;
        return false;
    }

    private static void ApplyFrame(TrackedTrap tt, Vector3[][] posFrames, Vector3[][] norFrames, float fPos)
    {
        int nf = posFrames.Length;
        float clamped = Mathf.Clamp(fPos, 0f, nf - 1);
        int f0 = (int)clamped;
        int f1 = Mathf.Min(f0 + 1, nf - 1);
        float t = clamped - f0;
        var p0 = posFrames[f0];
        var p1 = posFrames[f1];
        var n0 = norFrames[f0];
        var n1 = norFrames[f1];
        int vc = tt.WorkPos.Length;
        if (t <= 0.001f || f0 == f1)
        {
            Array.Copy(p0, tt.WorkPos, vc);
            Array.Copy(n0, tt.WorkNor, vc);
        }
        else
        {
            for (int i = 0; i < vc; i++)
            {
                tt.WorkPos[i] = Vector3.LerpUnclamped(p0[i], p1[i], t);
                tt.WorkNor[i] = Vector3.LerpUnclamped(n0[i], n1[i], t).normalized;
            }
        }
        tt.RuntimeMesh.vertices = tt.WorkPos;
        tt.RuntimeMesh.normals = tt.WorkNor;
        tt.RuntimeMesh.RecalculateBounds();
    }

    private static void AttachVisualToTrap(BearTrap bt, bool startAlreadyOpen)
    {
        if (bt == null || bt.gameObject == null || asset == null) return;
        int id = bt.GetInstanceID();
        if (Tracked.ContainsKey(id)) return;
        if (IsUnderGameOver(bt.transform)) return;

        // Clean up any stale visual if ever re-scanned
        var existingVis = bt.transform.Find("MiSide_FemboyNoteVisual");
        if (existingVis != null)
            UnityEngine.Object.Destroy(existingVis.gameObject);

        // Hide all native BearTrap renderers via IL2CPP-safe non-generic GetComponentsInChildren (ZERO Cast<T> VerificationException!)
        var mrs = bt.GetComponentsInChildren(Il2CppType.Of<MeshRenderer>(), true);
        if (mrs != null)
        {
            for (int i = 0; i < mrs.Length; i++)
            {
                var mr = mrs[i]?.TryCast<MeshRenderer>();
                if (mr != null && !mr.name.StartsWith("MiSide_FemboyNote", StringComparison.Ordinal))
                    mr.enabled = false;
            }
        }
        var smrs = bt.GetComponentsInChildren(Il2CppType.Of<SkinnedMeshRenderer>(), true);
        if (smrs != null)
        {
            for (int i = 0; i < smrs.Length; i++)
            {
                var smr = smrs[i]?.TryCast<SkinnedMeshRenderer>();
                if (smr != null) smr.enabled = false;
            }
        }

        // Locate native BearTrap jaws (Hsida & Vsida). Granny's single "Beartrap" snap clip rotates
        // both jaws ~80 deg the instant ANY trigger snaps the trap shut (player step, dropped item, or gunshot),
        // while staying at 0.0 deg on every armed trap resting on the floor!
        Transform jawH = bt.transform.Find("Hsida");
        Transform jawV = bt.transform.Find("Vsida");

        var mesh = new Mesh
        {
            name = "MiSide_FemboyNoteMesh_" + id,
            hideFlags = HideFlags.HideAndDontSave
        };
        int vc = asset.VertCount;
        var workP = new Vector3[vc];
        var workN = new Vector3[vc];
        int initFrame = startAlreadyOpen ? (asset.OpenFrames - 1) : 0;
        Array.Copy(asset.OpenPos[initFrame], workP, vc);
        Array.Copy(asset.OpenNor[initFrame], workN, vc);
        mesh.vertices = workP;
        mesh.normals = workN;
        mesh.uv = asset.Uv;
        mesh.subMeshCount = 2;
        mesh.SetTriangles(asset.Sub0, 0);
        mesh.SetTriangles(asset.Sub1, 1);
        mesh.RecalculateBounds();

        var visGo = new GameObject("MiSide_FemboyNoteVisual");
        visGo.transform.SetParent(bt.transform, false);
        visGo.transform.localPosition = Vector3.zero;
        visGo.transform.localRotation = Quaternion.identity;
        Vector3 ps = bt.transform.lossyScale;
        visGo.transform.localScale = new Vector3(
            Mathf.Abs(ps.x) > 1e-4f ? 1f / ps.x : 1f,
            Mathf.Abs(ps.y) > 1e-4f ? 1f / ps.y : 1f,
            Mathf.Abs(ps.z) > 1e-4f ? 1f / ps.z : 1f);
        visGo.transform.rotation = Quaternion.Euler(0f, bt.transform.eulerAngles.y, 0f);

        visGo.AddComponent<MeshFilter>().sharedMesh = mesh;
        var vmr = visGo.AddComponent<MeshRenderer>();
        vmr.sharedMaterials = new[] { asset.BaseMat, asset.NoteMat };
        vmr.shadowCastingMode = ShadowCastingMode.On;
        vmr.receiveShadows = true;

        var tt = new TrackedTrap
        {
            NativeTrap = bt,
            NativeRb = bt.GetComponent<Rigidbody>(),
            NativeJawHsida = jawH,
            NativeJawVsida = jawV,
            InitHsidaRot = jawH != null ? jawH.localRotation : Quaternion.identity,
            InitVsidaRot = jawV != null ? jawV.localRotation : Quaternion.identity,
            VisualGo = visGo,
            RuntimeMesh = mesh,
            WorkPos = workP,
            WorkNor = workN,
            ClosedStarted = false,
            HasCachedFloorY = false,
            CachedFloorY = bt.transform.position.y,
            LastFloorProbePos = bt.transform.position,
            Age = 0f,
            AnimTime = 0f,
            AnimFinished = startAlreadyOpen
        };
        SyncVisualOnFloor(tt);
        Tracked[id] = tt;
    }

    // Keeps the Femboy Note level and strictly ON TOP of the floor (never sunken below the floor
    // when Citlali drops BearTrap from mid-air and its Rigidbody later falls onto the ground!).
    private static void SyncVisualOnFloor(TrackedTrap tt)
    {
        if (tt == null || tt.NativeTrap == null || tt.VisualGo == null) return;
        Transform btTf = tt.NativeTrap.transform;
        Vector3 btPos = btTf.position;

        // Keep book upright/flat on floor plane matching BearTrap yaw
        tt.VisualGo.transform.rotation = Quaternion.Euler(0f, btTf.eulerAngles.y, 0f);

        bool settled = tt.NativeRb == null || tt.NativeRb.isKinematic || tt.NativeRb.velocity.sqrMagnitude < 0.04f;
        bool movedFar = (btPos - tt.LastFloorProbePos).sqrMagnitude > 0.01f;
        if (!tt.HasCachedFloorY || !settled || movedFar)
        {
            var hits = Physics.RaycastAll(btPos + Vector3.up * 0.85f, Vector3.down, 3.0f, ~((1 << 2) | (1 << 8) | (1 << 10)), QueryTriggerInteraction.Ignore);
            float bestY = float.MinValue;
            bool found = false;
            if (hits != null)
            {
                for (int i = 0; i < hits.Length; i++)
                {
                    var h = hits[i];
                    if (h.collider == null || h.collider.isTrigger) continue;
                    if (h.collider.transform == btTf || h.collider.transform.IsChildOf(btTf)) continue;
                    if (h.normal.y < 0.70f) continue;
                    if (h.point.y > btPos.y + 0.35f) continue;
                    if (h.point.y > bestY)
                    {
                        bestY = h.point.y;
                        found = true;
                    }
                }
            }
            if (found)
            {
                tt.CachedFloorY = bestY;
                tt.HasCachedFloorY = true;
                tt.LastFloorProbePos = btPos;
            }
        }

        Vector3 wp = btPos;
        if (tt.HasCachedFloorY)
        {
            float targetY = tt.CachedFloorY + 0.008f;
            if (settled && Mathf.Abs(btPos.y - tt.CachedFloorY) < 0.65f)
                wp.y = targetY;
            else
                wp.y = Mathf.Max(btPos.y, targetY);
        }
        tt.VisualGo.transform.position = wp;
    }

    private static bool TryFindFloorAt(Vector3 probe, out Vector3 floorPos)
    {
        floorPos = probe;
        var hits = Physics.RaycastAll(probe + Vector3.up * 0.6f, Vector3.down, 4.5f, ~((1 << 2) | (1 << 8) | (1 << 10)), QueryTriggerInteraction.Ignore);
        if (hits == null || hits.Length == 0) return false;
        float bestDist = float.MaxValue;
        bool found = false;
        for (int i = 0; i < hits.Length; i++)
        {
            var h = hits[i];
            if (h.collider == null || h.collider.isTrigger) continue;
            if (h.normal.y < 0.75f) continue;
            if (h.distance < bestDist)
            {
                bestDist = h.distance;
                floorPos = h.point + Vector3.up * 0.02f;
                found = true;
            }
        }
        return found;
    }

    private static bool IsTooCloseToExistingTrap(Vector3 pos)
    {
        foreach (var kv in Tracked)
        {
            var bt = kv.Value.NativeTrap;
            if (bt == null || bt.gameObject == null || !bt.gameObject.activeInHierarchy) continue;
            Vector3 tp = bt.transform.position;
            if (Mathf.Abs(tp.y - pos.y) > 3.2f) continue;
            if (new Vector2(tp.x - pos.x, tp.z - pos.z).magnitude < MinTrapSpacing)
                return true;
        }
        return false;
    }

    private static int CountLiveTraps()
    {
        int cnt = 0;
        foreach (var kv in Tracked)
            if (kv.Value.NativeTrap != null && kv.Value.NativeTrap.gameObject != null && kv.Value.NativeTrap.gameObject.activeInHierarchy)
                cnt++;
        return cnt;
    }

    private static bool SpawnTrapAt(EnemyAIGranny ai, Vector3 worldPos, float yawDeg, bool startAlreadyOpen, bool playDropSound)
    {
        if (ai == null || ai.bearTrap == null) return false;
        if (!TryFindFloorAt(worldPos, out Vector3 floorPos)) return false;

        var trapGo = UnityEngine.Object.Instantiate(ai.bearTrap, floorPos, Quaternion.Euler(0f, yawDeg, 0f));
        if (trapGo == null) return false;
        trapGo.SetActive(true);

        // IL2CPP-safe lookup of BearTrap component on instantiated prefab
        BearTrap bt = null;
        var bts = trapGo.GetComponentsInChildren(Il2CppType.Of<BearTrap>(), true);
        if (bts != null)
        {
            for (int i = 0; i < bts.Length; i++)
            {
                var cand = bts[i]?.TryCast<BearTrap>();
                if (cand != null) { bt = cand; break; }
            }
        }
        if (bt != null)
        {
            AttachVisualToTrap(bt, startAlreadyOpen);
            if (playDropSound && bt.BeartrapOnFloor != null)
                AudioSource.PlayClipAtPoint(bt.BeartrapOnFloor, floorPos, Mathf.Clamp01(0.85f * MiSideMusic.SfxVolume));
        }
        return true;
    }

    private static void TickMoreFemboyNoteSpawning(float dt)
    {
        if (!IsMoreFemboyNoteActive()) return;
        sceneElapsed += dt;

        if (cachedAi == null || cachedAi.gameObject == null)
            cachedAi = Fast.Find<EnemyAIGranny>();
        if (cachedAi == null || cachedAi.bearTrap == null) return;

        // 1. Pre-place 3 Femboy Note traps along main house walkways at run start
        if (!preplacedDone && sceneElapsed >= 1.5f)
        {
            preplacedDone = true;
            int placed = 0;
            for (int i = 0; i < PreplaceWaypoints.Length; i++)
            {
                if (SpawnTrapAt(cachedAi, PreplaceWaypoints[i], UnityEngine.Random.Range(0f, 360f), true, false))
                    placed++;
            }
            patrolDropTimer = UnityEngine.Random.Range(22.0f, 30.0f);
            Log?.Invoke("[FemboyTrap] More Femboy Note enabled -> pre-placed " + placed + " Femboy Note traps on walkways.");
        }

        // 2. True 3x patrol trap drop frequency (~24-34s while walking, >= 12u spacing, max 9 active traps!)
        if (!preplacedDone) return;
        if (!cachedAi.gameObject.activeInHierarchy || !cachedAi.enabled) return;
        if (CitlaliAnimExtras.IsKnockedOut || CitlaliAnimExtras.IsPickpocketPullActive || MiSideWineCup.IsCitlaliDrinking) return;
        if (cachedAi.droppingBeartrap || cachedAi.playerGetCaught || cachedAi.startAttack || cachedAi.attackingPlayer) return;

        var nav = cachedAi.navComponent;
        if (nav == null || !nav.isOnNavMesh || nav.isStopped) return;
        Vector3 vel = nav.velocity;
        float horizSpeed = new Vector2(vel.x, vel.z).magnitude;
        if (horizSpeed < 0.70f || Mathf.Abs(vel.y) > 0.22f) return;

        patrolDropTimer -= dt;
        if (patrolDropTimer > 0f) return;

        if (CountLiveTraps() >= MaxActiveTraps)
        {
            patrolDropTimer = 10.0f;
            return;
        }

        Vector3 aiPos = cachedAi.transform.position;
        if (Vector3.Distance(aiPos, PlayerBedPos) < 7.0f || IsTooCloseToExistingTrap(aiPos))
        {
            patrolDropTimer = 4.0f;
            return;
        }

        Vector3 dropProbe = aiPos - cachedAi.transform.forward * 0.55f + Vector3.up * 0.8f;
        if (SpawnTrapAt(cachedAi, dropProbe, cachedAi.transform.eulerAngles.y + UnityEngine.Random.Range(-35f, 35f), false, true))
        {
            patrolDropTimer = UnityEngine.Random.Range(24.0f, 34.0f);
            Log?.Invoke("[FemboyTrap] More Femboy Note patrol drop by Citlali at " + aiPos.ToString("F2") + " (live=" + CountLiveTraps() + ").");
        }
        else
        {
            patrolDropTimer = 5.0f;
        }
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
        if (!EnsureLoaded()) return;
        TryUpgradeFallbackMaterials();
        if (Time.timeScale <= 0.01f) return;

        float dt = Mathf.Min(Time.deltaTime, 0.05f);

        // Discover any newly spawned native BearTrap instances rapidly (plays full 31-frame OPEN animation!)
        if (Time.unscaledTime >= nextScanAt)
        {
            nextScanAt = Time.unscaledTime + 0.15f;
            var traps = UnityEngine.Object.FindObjectsOfType<BearTrap>();
            if (traps != null)
            {
                for (int i = 0; i < traps.Length; i++)
                {
                    var bt = traps[i];
                    if (bt != null && bt.gameObject != null && bt.gameObject.activeInHierarchy)
                        AttachVisualToTrap(bt, false);
                }
            }
        }

        // Advance open (f0->f30) & snap-close (f0->f14) Femboy Note animations on every tracked BearTrap
        DeadKeys.Clear();
        foreach (var kv in Tracked)
        {
            var tt = kv.Value;
            if (tt.NativeTrap == null || tt.NativeTrap.gameObject == null || tt.VisualGo == null || tt.RuntimeMesh == null)
            {
                if (tt.RuntimeMesh != null) UnityEngine.Object.Destroy(tt.RuntimeMesh);
                DeadKeys.Add(kv.Key);
                continue;
            }

            var bt = tt.NativeTrap;
            tt.Age += dt;

            // Keep Femboy Note flush on top of the floor every frame (never sunk underground!)
            SyncVisualOnFloor(tt);

            // Detect genuine trap snap-shut ONLY:
            //  - bt.playerStuck (player stepped in trap)
            //  - bt.beartrapShot (player shot trap)
            //  - tag == "BearTrapActivated" (set natively on snap; prefab starts as "beartrap")
            //  - native Hsida/Vsida jaw rotation > 8 deg (Granny's "Beartrap" clip snaps jaws ~80 deg
            //    on player step, item drop, OR gunshot, and stays 0 deg on every armed trap!)
            // NEVER check bt.timerStart — BearTrap.Start() sets timerStart=true on spawn for lifetime countdown!
            bool nativeTagActivated = string.Equals(bt.gameObject.tag, "BearTrapActivated", StringComparison.Ordinal);
            float jawDegH = tt.NativeJawHsida != null ? Quaternion.Angle(tt.NativeJawHsida.localRotation, tt.InitHsidaRot) : 0f;
            float jawDegV = tt.NativeJawVsida != null ? Quaternion.Angle(tt.NativeJawVsida.localRotation, tt.InitVsidaRot) : 0f;
            bool jawSnapped = jawDegH > 8.0f || jawDegV > 8.0f;
            bool isTriggered = bt.playerStuck || bt.beartrapShot || nativeTagActivated || jawSnapped;

            if (isTriggered && !tt.ClosedStarted)
            {
                tt.ClosedStarted = true;
                tt.AnimTime = 0f;
                tt.AnimFinished = false;
                Log?.Invoke("[FemboyTrap] Snapping shut (stuck=" + bt.playerStuck + ", shot=" + bt.beartrapShot +
                    ", tag=" + bt.gameObject.tag + ", jawDeg=" + Mathf.Max(jawDegH, jawDegV).ToString("F1") + ").");
            }

            // Ensure trapped player's BearTrap collider is tall & reliably raycastable by seeBearTrap!
            if (bt.playerStuck && !tt.StuckColliderExpanded)
            {
                tt.StuckColliderExpanded = true;
                try { bt.gameObject.tag = "BearTrapActivated"; } catch { }
                var bcs = bt.GetComponentsInChildren(Il2CppType.Of<BoxCollider>(), true);
                if (bcs != null)
                {
                    for (int bi = 0; bi < bcs.Length; bi++)
                    {
                        var bc = bcs[bi]?.TryCast<BoxCollider>();
                        if (bc != null && !bc.isTrigger)
                        {
                            bc.enabled = true;
                            bc.center = new Vector3(0f, 0.55f, 0f);
                            bc.size = new Vector3(3.20f, 1.50f, 3.20f);
                        }
                    }
                }
            }

            if (!tt.AnimFinished)
            {
                tt.AnimTime += dt;
                if (tt.ClosedStarted)
                {
                    float fPos = tt.AnimTime * asset.CloseFps;
                    ApplyFrame(tt, asset.ClosePos, asset.CloseNor, fPos);
                    if (fPos >= asset.CloseFrames - 1) tt.AnimFinished = true;
                }
                else
                {
                    // Play crisp unfolding open animation (~0.75s) so opening is always clearly visible when Citlali drops a trap!
                    float openSpeed = Mathf.Min(asset.OpenFps, 40f);
                    float fPos = tt.AnimTime * openSpeed;
                    ApplyFrame(tt, asset.OpenPos, asset.OpenNor, fPos);
                    if (fPos >= asset.OpenFrames - 1) tt.AnimFinished = true;
                }
            }
        }
        for (int i = 0; i < DeadKeys.Count; i++)
            Tracked.Remove(DeadKeys[i]);

        TickTrappedPlayerFEscape(dt);
        TickMoreFemboyNoteSpawning(dt);
    }

    private static void TickTrappedPlayerFEscape(float dt)
    {
        BearTrap stuckTrap = null;
        foreach (var kv in Tracked)
        {
            var bt = kv.Value.NativeTrap;
            if (bt != null && bt.gameObject != null && bt.gameObject.activeInHierarchy && bt.playerStuck)
            {
                stuckTrap = bt;
                break;
            }
        }

        if (cachedSeeBearTrap == null)
            cachedSeeBearTrap = Fast.Find<seeBearTrap>();

        if (stuckTrap == null)
        {
            if (forcedTrapUiVisible && cachedSeeBearTrap != null)
            {
                if (cachedSeeBearTrap.button != null) cachedSeeBearTrap.button.enabled = false;
                if (cachedSeeBearTrap.removeBar != null)
                {
                    cachedSeeBearTrap.removeBar.fillAmount = 0f;
                    cachedSeeBearTrap.removeBar.enabled = false;
                }
                forcedTrapUiVisible = false;
            }
            fHoldProgress = 0f;
            return;
        }

        // Ensure the native "(F) Remove beartrap" prompt & progress bar appear when trapped in Femboy Note!
        if (cachedSeeBearTrap != null)
        {
            if (cachedSeeBearTrap.button != null)
            {
                if (!cachedSeeBearTrap.button.gameObject.activeSelf)
                    cachedSeeBearTrap.button.gameObject.SetActive(true);
                if (!cachedSeeBearTrap.button.enabled)
                    cachedSeeBearTrap.button.enabled = true;
            }
            if (cachedSeeBearTrap.removeBar != null)
            {
                if (!cachedSeeBearTrap.removeBar.gameObject.activeSelf)
                    cachedSeeBearTrap.removeBar.gameObject.SetActive(true);
                if (!cachedSeeBearTrap.removeBar.enabled)
                    cachedSeeBearTrap.removeBar.enabled = true;
            }
            forcedTrapUiVisible = true;
        }

        if (Input.GetKey(KeyCode.F))
        {
            fHoldProgress = Mathf.Clamp01(fHoldProgress + dt / 1.45f);
            float barVal = fHoldProgress;
            if (cachedSeeBearTrap != null && cachedSeeBearTrap.removeBar != null)
            {
                if (cachedSeeBearTrap.removeBar.fillAmount > barVal)
                    barVal = cachedSeeBearTrap.removeBar.fillAmount;
                else
                    cachedSeeBearTrap.removeBar.fillAmount = barVal;
            }
            if (barVal >= 0.99f)
            {
                fHoldProgress = 0f;
                Vector3 trapPos = stuckTrap.transform.position;

                // Mirror vanilla seeBearTrap.Update() release sequence 1:1 (NEVER call BearTrap.beartrapDestroyed(),
                // which is for item/gunshot triggers and does NOT reset playerCrawl.playerIsStuck!):
                // 1. Disable colliders & clear stuck state on trap
                var cols = stuckTrap.GetComponentsInChildren(Il2CppType.Of<Collider>(), true);
                if (cols != null)
                {
                    for (int ci = 0; ci < cols.Length; ci++)
                    {
                        var col = cols[ci]?.TryCast<Collider>();
                        if (col != null) col.enabled = false;
                    }
                }
                stuckTrap.playerStuck = false;

                // 2. Play native trap-removal sound & clear native BearTrap UI + removeBeartrap.seeTrap
                if (cachedSeeBearTrap != null)
                {
                    if (cachedSeeBearTrap.removeBeartrapSound != null)
                        AudioSource.PlayClipAtPoint(cachedSeeBearTrap.removeBeartrapSound, trapPos, Mathf.Clamp01(0.95f * MiSideMusic.SfxVolume));
                    if (cachedSeeBearTrap.button != null) cachedSeeBearTrap.button.enabled = false;
                    if (cachedSeeBearTrap.removeBar != null)
                    {
                        cachedSeeBearTrap.removeBar.fillAmount = 0f;
                        cachedSeeBearTrap.removeBar.enabled = false;
                    }
                    cachedSeeBearTrap.destroyTrap = false;
                    if (cachedSeeBearTrap.allBedButtons != null)
                        cachedSeeBearTrap.allBedButtons.SetActive(true);
                }
                var remBt = Fast.Find<removeBeartrap>();
                if (remBt != null) remBt.seeTrap = false;
                forcedTrapUiVisible = false;

                // 3. Re-enable UI controls & restore exact vanilla playerCrawl + FirstPersonController_Egen state!
                //    CRITICAL: playerCrawl.playerIsStuck MUST be reset to false — otherwise playerCrawl.crouching()
                //    skips updating BOTH fpc.m_WalkSpeed (2.5f crouch speed) AND fpc.playerCrouch (breaking Ctrl hold-to-crouch!).
                if (stuckTrap.joystick != null) stuckTrap.joystick.SetActive(true);
                if (stuckTrap.optionButton != null) stuckTrap.optionButton.SetActive(true);
                if (stuckTrap.allBedButtons != null) stuckTrap.allBedButtons.SetActive(true);
                if (stuckTrap.footstepScriptHolder != null) stuckTrap.footstepScriptHolder.SetActive(true);

                playerCrawl crawl = null;
                if (cachedSeeBearTrap != null && cachedSeeBearTrap.crawlButton != null)
                    crawl = cachedSeeBearTrap.crawlButton.GetComponent<playerCrawl>();
                if (crawl == null)
                    crawl = Fast.Find<playerCrawl>();
                if (crawl != null)
                    crawl.playerIsStuck = false;

                var fpc = (cachedSeeBearTrap != null && cachedSeeBearTrap.player != null)
                    ? cachedSeeBearTrap.player.GetComponent<FirstPersonController_Egen>()
                    : (stuckTrap.player != null
                        ? stuckTrap.player.GetComponent<FirstPersonController_Egen>()
                        : Fast.Find<FirstPersonController_Egen>());
                if (fpc != null)
                {
                    fpc.enabled = true;
                    fpc.playerCaught = false;
                    fpc.playerInFreezetrap = false;
                    fpc.m_WalkSpeed = (crawl != null && crawl.PlayerHukarSig) ? 2.5f : 6.0f;
                    try { fpc.resetPlayerMovement(); } catch { }
                    var cc = fpc.GetComponent<CharacterController>();
                    if (cc != null) cc.enabled = true;
                }

                // 4. Destroy the released BearTrap object (exact vanilla seeBearTrap.Update behavior)
                UnityEngine.Object.Destroy(stuckTrap.gameObject);
                Log?.Invoke("[FemboyTrap] Player held F -> released trap & restored playerCrawl.playerIsStuck=false (crouched=" +
                    (crawl != null && crawl.PlayerHukarSig) + ")!");
            }
        }
        else
        {
            fHoldProgress = Mathf.Max(0f, fHoldProgress - dt * 2.5f);
            if (cachedSeeBearTrap != null && cachedSeeBearTrap.removeBar != null && forcedTrapUiVisible && cachedSeeBearTrap.removeBar.fillAmount > fHoldProgress)
                cachedSeeBearTrap.removeBar.fillAmount = fHoldProgress;
        }
    }

    internal static void ResetScene()
    {
        foreach (var kv in Tracked)
        {
            if (kv.Value.RuntimeMesh != null) UnityEngine.Object.Destroy(kv.Value.RuntimeMesh);
            if (kv.Value.VisualGo != null) UnityEngine.Object.Destroy(kv.Value.VisualGo);
        }
        Tracked.Clear();
        DeadKeys.Clear();
        preplacedDone = false;
        sceneElapsed = 0f;
        patrolDropTimer = 24.0f;
        cachedAi = null;
        cachedSeeBearTrap = null;
        fHoldProgress = 0f;
        forcedTrapUiVisible = false;
        nextScanAt = 0f;
        sceneHandle = int.MinValue;
    }

    internal static void Dispose()
    {
        ResetScene();
        if (asset != null)
        {
            if (asset.NoteTex != null) UnityEngine.Object.Destroy(asset.NoteTex);
            if (asset.BaseMat != null) UnityEngine.Object.Destroy(asset.BaseMat);
            if (asset.NoteMat != null) UnityEngine.Object.Destroy(asset.NoteMat);
        }
        asset = null;
        loadAttempted = false;
    }
}
