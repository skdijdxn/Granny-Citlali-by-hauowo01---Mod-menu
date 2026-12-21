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

// Handles:
//  1. Main Front Door & ALL Locks clean MiSide texture refresh (preserving all colliders, triggers & animations).
//  2. Replacing the 2 old dark wall shelves flanking the Main Front Door with sleek MiSide floating shelves,
//     and swapping both knockable candles (LjusstakeHall / LjusstakeHall2) into MiSide potted flowers
//     while keeping 100% of Granny's native forward-tipping physics & crash-noise mechanic!
//  3. Sealing the Sauna/Bastu doorway at the bottom of the garage stairs (removing door, plank, ON/OFF lever + box,
//     filling flush with concrete wall + solid BoxCollider + carving NavMeshObstacle) and relocating ALL Bastu items
//     cleanly onto the 3-tier Garage storage shelves (Image 4).
//  4. Sealing the Spider Cellar crawl-hole vent (1_VentilationsLucka (1)) on the right wall of the Garage storage
//     corner flush with concrete wall + solid BoxCollider while keeping the hiding locker (MetalLockerDoorParent (1))
//     100% intact!
//  5. Renovating & decorating the room below the Main Front Door (Image 5) with clean MiSide textures on the Safe,
//     Workbench/Wallboard, Breaker Box, Barrels, Wooden Crates, and MetalCan, plus cozy MiSide rugs, lamps, plants,
//     wall clock, framed art, and storage baskets — preserving 100% of native gameplay functions!
internal static class MiSideDoorAndCellar
{
    internal static Action<string> Log;

    private static bool loaded;
    private static bool appliedForScene;

    // Persistent assets loaded once from miside-maindoor-overhaul.bin (MIMDR002)
    private static readonly Dictionary<string, Texture2D> Textures = new Dictionary<string, Texture2D>(StringComparer.OrdinalIgnoreCase);
    private static Mesh hallFurniture2CleanMesh;
    private static Mesh mainDoorShelvesMesh;
    private static string[] mainDoorShelvesMatNames;
    private static Mesh knockableFlowerPotMesh;
    private static string[] knockableFlowerPotMatNames;
    private static Mesh cellarMainDecorMesh;
    private static string[] cellarMainDecorMatNames;
    private static Vector3[] cellarMainDecorColCenters;
    private static Vector3[] cellarMainDecorColSizes;
    private static Mesh westernBarrelMesh;
    private static Mesh citlaliHangerMesh;
    private static Texture2D[] citlaliHangerTextures;
    private static Texture2D kitchenTeyvatMapTex;

    // Scene-scoped spawned objects & owned material clones
    private static readonly List<Material> OwnedMaterials = new List<Material>();
    private static Material cachedCrateWoodMat;
    private static Material cachedPlankWoodMat;
    private static bool plankPrefabsPatched;
    private static readonly List<Material> WestSmallFrameArtMats = new List<Material>();
    private static readonly List<GameObject> SpawnedObjects = new List<GameObject>();
    private static readonly List<Mesh> RuntimeMeshes = new List<Mesh>();
    private static readonly List<MeshRenderer> HiddenCellarBarrels = new List<MeshRenderer>();
    private static MeshRenderer hallFurniture2OrigRenderer;

    // Main Front Door wire-alarm indicator lamps (Larmlampa1 / Larmlampa2): bright self-illuminated Red -> Green
    private static Material alarmLampRedMat;
    private static Material alarmLampGreenMat;
    private static int alarmLampSceneHandle = int.MinValue;
    private static CheckExitDoor cachedAlarmExitDoor;
    private static MeshRenderer cachedAlarmLamp1Mr;
    private static MeshRenderer cachedAlarmLamp2Mr;
    private static float nextAlarmLampPoll;

    private static readonly HashSet<string> FrontDoorAndLockObjects = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "exitdoor", "planka", "Bom", "HangLock", "DoorLock", "L1", "L2", "DigitalPadlock", "klocka",
        "BatteryHolder", "BatteryBom1", "BatteryBom2", "BatterySpak",
        "LockActive", "LockDeActive", "LockMotor", "Larmdosa", "SpakBoxLock", "Spak"
    };

    private static readonly HashSet<string> AtticPlankObjects = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "PlankaVind", "PlankaVind2", "PlankaVind3", "PlankaOverHole", "PlankaHand",
        "Planka_Hole", "PlankaFast", "PlankaOH1", "PlankaOH2", "PlankaOH3"
    };

    private static readonly HashSet<string> CellarMainTextureObjects = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "CellarFurniture", "SafeDoor", "ProppSkop", "PSdoor EJ STATIC", "MetalCan", "Burk", "SpakBoxLock"
    };

    private static string ReadStr(BinaryReader r)
    {
        int n = r.ReadInt32();
        return Encoding.UTF8.GetString(r.ReadBytes(n));
    }

    private static unsafe Texture2D ReadTexture(BinaryReader r, string key)
    {
        int w = r.ReadInt32();
        int h = r.ReadInt32();
        int len = r.ReadInt32();
        byte[] raw = r.ReadBytes(len);
        if (raw.Length != len) throw new EndOfStreamException("Truncated MIMDR001 texture " + key);
        // CRITICAL: mipChain MUST be false when loading single-mip raw RGBA32 bytes in Unity 6 IL2CPP
        // (mipChain=true expects full mip chain buffer and leaves the texture uninitialized solid grey!).
        var tex = new Texture2D(w, h, TextureFormat.RGBA32, false)
        {
            name = "MiSide_DoorCellar_" + key,
            wrapMode = TextureWrapMode.Repeat,
            filterMode = FilterMode.Bilinear,
            anisoLevel = 4,
            hideFlags = HideFlags.HideAndDontSave
        };
        fixed (byte* ptr = raw)
            tex.LoadRawTextureData((IntPtr)ptr, raw.Length);
        tex.Apply(false, false);
        return tex;
    }

    private static Mesh ReadMeshBlock(BinaryReader r, string meshName, bool hasMats, out string[] matNames)
    {
        int vc = r.ReadInt32();
        int sc = r.ReadInt32();
        var v = new Vector3[vc];
        var n = new Vector3[vc];
        var u = new Vector2[vc];
        for (int i = 0; i < vc; i++) v[i] = new Vector3(r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
        for (int i = 0; i < vc; i++) n[i] = new Vector3(r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
        for (int i = 0; i < vc; i++) u[i] = new Vector2(r.ReadSingle(), r.ReadSingle());

        var m = new Mesh { name = meshName, hideFlags = HideFlags.HideAndDontSave };
        if (vc > 65000) m.indexFormat = IndexFormat.UInt32;
        m.vertices = v;
        m.normals = n;
        m.uv = u;
        m.subMeshCount = sc;
        for (int s = 0; s < sc; s++)
        {
            int ic = r.ReadInt32();
            var idx = new int[ic];
            for (int k = 0; k < ic; k++) idx[k] = r.ReadInt32();
            m.SetTriangles(idx, s, false);
        }
        m.RecalculateBounds();

        if (hasMats)
        {
            int mc = r.ReadInt32();
            matNames = new string[mc];
            for (int i = 0; i < mc; i++) matNames[i] = ReadStr(r);
        }
        else
        {
            matNames = null;
        }
        return m;
    }

    private static bool EnsureLoaded()
    {
        if (loaded) return true;
        string path = Path.Combine(Paths.PluginPath, "CitlaliMod", "miside-maindoor-overhaul.bin");
        if (!File.Exists(path))
        {
            Log?.Invoke("[DoorCellar] Missing payload: " + path);
            return false;
        }

        try
        {
            using (var r = CitlaliAnimExtras.OpenPayloadReader(path))
            {
                if (Encoding.ASCII.GetString(r.ReadBytes(8)) != "MIMDR002")
                    throw new InvalidDataException("miside-maindoor-overhaul.bin header mismatch");

                int texCount = r.ReadInt32();
                for (int i = 0; i < texCount; i++)
                {
                    string key = ReadStr(r);
                    Textures[key] = ReadTexture(r, key);
                }

                hallFurniture2CleanMesh = ReadMeshBlock(r, "MiSide_HallFurniture2Clean", false, out _);
                mainDoorShelvesMesh = ReadMeshBlock(r, "MiSide_MainDoorWallShelvesMesh", true, out mainDoorShelvesMatNames);
                knockableFlowerPotMesh = ReadMeshBlock(r, "MiSide_KnockableFlowerPotMesh", true, out knockableFlowerPotMatNames);
                cellarMainDecorMesh = ReadMeshBlock(r, "MiSide_CellarMainDecorMesh", true, out cellarMainDecorMatNames);

                int colCount = r.ReadInt32();
                cellarMainDecorColCenters = new Vector3[colCount];
                cellarMainDecorColSizes = new Vector3[colCount];
                for (int i = 0; i < colCount; i++)
                {
                    cellarMainDecorColCenters[i] = new Vector3(r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
                    cellarMainDecorColSizes[i] = new Vector3(r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
                }

                westernBarrelMesh = ReadMeshBlock(r, "MiSide_WesternBarrelMesh", false, out _);
            }
            LoadCitlaliHanger();
            LoadKitchenTeyvatMap();
            loaded = true;
            Log?.Invoke("[DoorCellar] Loaded MIMDR002: textures=" + Textures.Count +
                ", flowerVerts=" + knockableFlowerPotMesh.vertexCount +
                ", cellarDecorVerts=" + cellarMainDecorMesh.vertexCount +
                ", barrelVerts=" + westernBarrelMesh.vertexCount +
                ", cellarCols=" + cellarMainDecorColCenters.Length);
            return true;
        }
        catch (Exception ex)
        {
            Log?.Invoke("[DoorCellar] Load error: " + ex);
            return false;
        }
    }

    internal static Material GetCrateWoodMaterial()
    {
        if (cachedCrateWoodMat != null) return cachedCrateWoodMat;
        if (!EnsureLoaded()) return null;
        if (!Textures.TryGetValue("OldWood2", out var woodTex) || woodTex == null) return null;
        cachedCrateWoodMat = CreateDynamicMiSideMaterial("MiSide_World_CrowCrateWood", woodTex);
        return cachedCrateWoodMat;
    }

    private static Material CreateDynamicMiSideMaterial(string matName, Texture2D tex)
    {
        Material baseTemplate = null;
        MiSideEnvironment.Materials.TryGetValue("Door Wooden 1", out baseTemplate);
        var mat = baseTemplate != null
            ? new Material(baseTemplate)
            : new Material(Shader.Find("Standard"));
        mat.name = matName;
        mat.hideFlags = HideFlags.HideAndDontSave;
        if (tex != null)
        {
            if (mat.HasProperty("_MainTex"))
            {
                mat.SetTexture("_MainTex", tex);
                mat.SetTextureScale("_MainTex", Vector2.one);
                mat.SetTextureOffset("_MainTex", Vector2.zero);
            }
            if (mat.HasProperty("_BaseMap")) mat.SetTexture("_BaseMap", tex);
        }
        if (mat.HasProperty("_BumpMap")) mat.SetTexture("_BumpMap", null);
        if (mat.HasProperty("_BumpScale")) mat.SetFloat("_BumpScale", 0f);
        if (mat.HasProperty("_EmissionMap")) mat.SetTexture("_EmissionMap", null);
        if (mat.HasProperty("_EmissionColor")) mat.SetColor("_EmissionColor", Color.black);
        if (mat.HasProperty("_Color")) mat.SetColor("_Color", Color.white);
        if (mat.HasProperty("_BaseColor")) mat.SetColor("_BaseColor", Color.white);
        OwnedMaterials.Add(mat);
        return mat;
    }

    private static Material[] ResolveMiSideMaterials(string[] names)
    {
        var mats = new Material[names.Length];
        for (int i = 0; i < names.Length; i++)
        {
            if (string.Equals(names[i], "MiSide_SpotlessSilver", StringComparison.Ordinal) &&
                Textures.TryGetValue("Iron3", out var silverTex) && silverTex != null)
            {
                mats[i] = CreateDynamicMiSideMaterial("MiSide_World_SpotlessSilver", silverTex);
                continue;
            }
            if (MiSideEnvironment.Materials.TryGetValue(names[i], out var m) && m != null)
                mats[i] = m;
            else
            {
                Log?.Invoke("[DoorCellar] Missing MiSide material: " + names[i]);
                MiSideEnvironment.Materials.TryGetValue("RoomWall", out mats[i]);
            }
        }
        return mats;
    }

    private static bool IsUnderAncestor(Transform tf, string ancestorName)
    {
        for (Transform cur = tf; cur != null; cur = cur.parent)
            if (string.Equals(cur.name, ancestorName, StringComparison.Ordinal))
                return true;
        return false;
    }

    private static string CleanMatKey(string s)
    {
        if (string.IsNullOrEmpty(s)) return "";
        return s.Replace(" (Instance)", "").Replace("MiSide_World_", "").Trim();
    }

    private static bool ShouldRefreshRendererTextures(MeshRenderer mr)
    {
        string nm = mr.name;
        Vector3 p = mr.transform.position;

        // 1. Main Front Door & ALL locks/planks/bars/bell/keypad on it (strictly in front-door area or lock parents)
        if (FrontDoorAndLockObjects.Contains(nm))
        {
            if (nm.Equals("exitdoor", StringComparison.OrdinalIgnoreCase)) return true;
            if (nm.Equals("planka", StringComparison.OrdinalIgnoreCase))
                return IsUnderAncestor(mr.transform, "DoorLocks");
            if (IsUnderAncestor(mr.transform, "DoorLocks") ||
                IsUnderAncestor(mr.transform, "DoorLock") ||
                IsUnderAncestor(mr.transform, "DdoorLock") ||
                IsUnderAncestor(mr.transform, "HardBatteryDoorLocker") ||
                IsUnderAncestor(mr.transform, "SpakDoorLock"))
                return true;
        }

        // 2. Image 5 Room Below Main Front Door rusty furniture/props (the 2 stair-side Tunna barrels are swapped to western_barrel.glb)
        if (CellarMainTextureObjects.Contains(nm)) return true;
        if ((nm.Equals("WoodenBox", StringComparison.OrdinalIgnoreCase) ||
             nm.Equals("WoodenBox (1)", StringComparison.OrdinalIgnoreCase) ||
             nm.Equals("WoodenBox (2)", StringComparison.OrdinalIgnoreCase)) &&
            p.y >= 6.8f && p.y <= 11.6f && p.z >= -7.0f && p.z <= 2.0f)
            return true;

        // 3. All Attic wooden planks (use Small TV Stand warm pine wood texture, Image 6!)
        if (AtticPlankObjects.Contains(nm) ||
            nm.StartsWith("Planka_Hole", StringComparison.OrdinalIgnoreCase) ||
            nm.StartsWith("PlankaDrop", StringComparison.OrdinalIgnoreCase))
            return true;

        return false;
    }

    private static void ApplyTextureRefreshes(int activeHandle)
    {
        if (Textures.Count == 0) return;
        var clonedByOrigId = new Dictionary<int, Material>();
        int refreshedRenderers = 0;

        var allRenderers = Resources.FindObjectsOfTypeAll(Il2CppType.Of<MeshRenderer>());
        if (allRenderers == null) return;
        for (int i = 0; i < allRenderers.Length; i++)
        {
            var mr = allRenderers[i]?.TryCast<MeshRenderer>();
            if (mr == null || mr.gameObject == null || mr.gameObject.scene.handle != activeHandle) continue;
            if (!ShouldRefreshRendererTextures(mr)) continue;

            var mats = mr.sharedMaterials;
            if (mats == null || mats.Length == 0) continue;
            bool changed = false;
            var newMats = new Material[mats.Length];

            for (int mIdx = 0; mIdx < mats.Length; mIdx++)
            {
                var orig = mats[mIdx];
                newMats[mIdx] = orig;
                if (orig == null) continue;

                Texture2D rep = null;
                string mKey = CleanMatKey(orig.name);
                if (!Textures.TryGetValue(mKey, out rep))
                {
                    var mainTex = orig.HasProperty("_MainTex") ? orig.GetTexture("_MainTex") : null;
                    if (mainTex != null)
                        Textures.TryGetValue(CleanMatKey(mainTex.name), out rep);
                }
                if (rep == null) continue;

                int origId = orig.GetInstanceID();
                if (!clonedByOrigId.TryGetValue(origId, out var freshMat))
                {
                    // Prefer cloning MiSide's authentic DrawWorld material template so door, locks & cellar props
                    // get clean vibrant MiSide shading (no rusty Granny normal/detail maps and never overwritten to grey)!
                    Material baseTemplate = null;
                    MiSideEnvironment.Materials.TryGetValue("Door Wooden 1", out baseTemplate);
                    freshMat = new Material(baseTemplate != null ? baseTemplate : orig)
                    {
                        name = "MiSide_World_Refreshed_" + mKey,
                        hideFlags = HideFlags.HideAndDontSave
                    };
                    if (freshMat.HasProperty("_MainTex"))
                    {
                        freshMat.SetTexture("_MainTex", rep);
                        if (orig.HasProperty("_MainTex"))
                        {
                            freshMat.SetTextureScale("_MainTex", orig.GetTextureScale("_MainTex"));
                            freshMat.SetTextureOffset("_MainTex", orig.GetTextureOffset("_MainTex"));
                        }
                    }
                    if (freshMat.HasProperty("_BaseMap")) freshMat.SetTexture("_BaseMap", rep);
                    if (freshMat.HasProperty("_BumpMap")) freshMat.SetTexture("_BumpMap", null);
                    if (freshMat.HasProperty("_BumpScale")) freshMat.SetFloat("_BumpScale", 0f);
                    if (freshMat.HasProperty("_DetailAlbedoMap")) freshMat.SetTexture("_DetailAlbedoMap", null);
                    if (freshMat.HasProperty("_DetailNormalMap")) freshMat.SetTexture("_DetailNormalMap", null);
                    if (freshMat.HasProperty("_EmissionMap")) freshMat.SetTexture("_EmissionMap", null);
                    if (freshMat.HasProperty("_EmissionColor")) freshMat.SetColor("_EmissionColor", Color.black);
                    if (freshMat.HasProperty("_Color")) freshMat.SetColor("_Color", Color.white);
                    if (freshMat.HasProperty("_BaseColor")) freshMat.SetColor("_BaseColor", Color.white);
                    clonedByOrigId[origId] = freshMat;
                    OwnedMaterials.Add(freshMat);
                }
                newMats[mIdx] = freshMat;
                changed = true;
            }

            if (changed)
            {
                mr.sharedMaterials = newMats;
                refreshedRenderers++;
            }
        }

        Log?.Invoke("[DoorCellar] Refreshed Main Door, Locks & Cellar Main props (" + refreshedRenderers + " renderers, " + clonedByOrigId.Count + " clean materials).");
    }

    private static void ReplaceCandleShelvesAndPots(int activeHandle)
    {
        // Note: The 2 old dark wooden candle shelves on HallFurniture2 are already stripped cleanly inside
        // granny-furniture-HallFurniture2.bin (built by Export-GrannyBeds.py & applied by MiSideBeds.cs),
        // so NEVER respawn raw level3 HallFurniture2 here!

        // 1. Spawn 2 brand-new clean MiSide floating wall shelves at exact topY=16.88
        if (mainDoorShelvesMesh != null && mainDoorShelvesMatNames != null)
        {
            var shelvesGo = new GameObject("MiSide_MainDoorWallShelves");
            shelvesGo.transform.position = Vector3.zero;
            shelvesGo.transform.rotation = Quaternion.identity;
            shelvesGo.AddComponent<MeshFilter>().sharedMesh = mainDoorShelvesMesh;
            var smr = shelvesGo.AddComponent<MeshRenderer>();
            smr.sharedMaterials = ResolveMiSideMaterials(mainDoorShelvesMatNames);
            smr.shadowCastingMode = ShadowCastingMode.On;
            smr.receiveShadows = true;
            SpawnedObjects.Add(shelvesGo);
        }

        // 2. Swap BOTH knockable hall candles (LjusstakeHall & LjusstakeHall2) directly to MiSide Plant 2 potted flowers
        //    (preserving 100% of native Rigidbody, BoxCollider, Trigger, forward-tipping physics & crash noise!)
        if (knockableFlowerPotMesh != null && knockableFlowerPotMatNames != null)
        {
            var potMats = ResolveMiSideMaterials(knockableFlowerPotMatNames);
            int swappedPots = 0;
            var allTfs = Resources.FindObjectsOfTypeAll(Il2CppType.Of<Transform>());
            if (allTfs != null)
            {
                for (int i = 0; i < allTfs.Length; i++)
                {
                    var tf = allTfs[i]?.TryCast<Transform>();
                    if (tf == null || tf.gameObject == null || tf.gameObject.scene.handle != activeHandle) continue;

                    // Hide old dark high Screwdriver shelf MeshRenderer (HyllaHall, Image 9) while keeping its BoxCollider
                    // intact so Burk + Screwdriver + Bensindunk_PL3 rest cleanly on our new MiSide shelf!
                    if (string.Equals(tf.name, "HyllaHall", StringComparison.Ordinal))
                    {
                        var hmr = tf.GetComponent<MeshRenderer>();
                        if (hmr != null && hmr.enabled)
                        {
                            hmr.enabled = false;
                            HiddenCellarBarrels.Add(hmr);
                        }
                        continue;
                    }

                    if (!string.Equals(tf.name, "LjusstakeHall", StringComparison.Ordinal) &&
                        !string.Equals(tf.name, "LjusstakeHall2", StringComparison.Ordinal))
                        continue;

                    var mf = tf.GetComponent<MeshFilter>();
                    var mr = tf.GetComponent<MeshRenderer>();
                    if (mf != null && mr != null)
                    {
                        mf.sharedMesh = knockableFlowerPotMesh;
                        mr.sharedMaterials = potMats;
                        swappedPots++;
                    }
                }
            }
            Log?.Invoke("[DoorCellar] Installed 2 clean MiSide Main Door wall shelves & swapped " + swappedPots + " knockable candle(s) to MiSide flower pots.");
        }
    }

    private static Mesh BuildConcretePatchBox(string name, Vector3 mn, Vector3 mx, float u0, float u1, float v0, float v1)
    {
        float x0 = mn.x, y0 = mn.y, z0 = mn.z;
        float x1 = mx.x, y1 = mx.y, z1 = mx.z;
        var verts = new Vector3[]
        {
            // -Z front (facing Garage from Bastu doorway)
            new Vector3(x0,y0,z0), new Vector3(x0,y1,z0), new Vector3(x1,y1,z0), new Vector3(x1,y0,z0),
            // +Z back
            new Vector3(x1,y0,z1), new Vector3(x1,y1,z1), new Vector3(x0,y1,z1), new Vector3(x0,y0,z1),
            // +X right (facing Garage from SpiderVent)
            new Vector3(x1,y0,z0), new Vector3(x1,y1,z0), new Vector3(x1,y1,z1), new Vector3(x1,y0,z1),
            // -X left (facing Spider Cellar from SpiderVent)
            new Vector3(x0,y0,z1), new Vector3(x0,y1,z1), new Vector3(x0,y1,z0), new Vector3(x0,y0,z0),
            // +Y top
            new Vector3(x0,y1,z0), new Vector3(x0,y1,z1), new Vector3(x1,y1,z1), new Vector3(x1,y1,z0),
            // -Y bottom
            new Vector3(x0,y0,z1), new Vector3(x0,y0,z0), new Vector3(x1,y0,z0), new Vector3(x1,y0,z1)
        };
        var norms = new Vector3[]
        {
            Vector3.back, Vector3.back, Vector3.back, Vector3.back,
            Vector3.forward, Vector3.forward, Vector3.forward, Vector3.forward,
            Vector3.right, Vector3.right, Vector3.right, Vector3.right,
            Vector3.left, Vector3.left, Vector3.left, Vector3.left,
            Vector3.up, Vector3.up, Vector3.up, Vector3.up,
            Vector3.down, Vector3.down, Vector3.down, Vector3.down
        };
        var uvs = new Vector2[24];
        for (int f = 0; f < 6; f++)
        {
            uvs[f * 4 + 0] = new Vector2(u0, v0);
            uvs[f * 4 + 1] = new Vector2(u0, v1);
            uvs[f * 4 + 2] = new Vector2(u1, v1);
            uvs[f * 4 + 3] = new Vector2(u1, v0);
        }
        var tris = new int[36];
        for (int f = 0; f < 6; f++)
        {
            int b = f * 4;
            tris[f * 6 + 0] = b + 0;
            tris[f * 6 + 1] = b + 1;
            tris[f * 6 + 2] = b + 2;
            tris[f * 6 + 3] = b + 0;
            tris[f * 6 + 4] = b + 2;
            tris[f * 6 + 5] = b + 3;
        }
        var m = new Mesh { name = name, hideFlags = HideFlags.HideAndDontSave };
        m.vertices = verts;
        m.normals = norms;
        m.uv = uvs;
        m.triangles = tris;
        m.RecalculateBounds();
        RuntimeMeshes.Add(m);
        return m;
    }

    private static void SealBastuAndSpiderVent(int activeHandle)
    {
        Material garageConcreteMat = null;
        int disabledBastu = 0;
        int disabledVent = 0;
        int relocatedItems = 0;

        // 3-tier Garage storage shelves in Image 4: X in [-5.5..+1.3], Z = -6.05, Tier 2 top Y = 4.27, Tier 3 top Y = 5.81
        Vector4[] shelfSlots = new[]
        {
            new Vector4(-3.40f, 4.30f, -6.05f, 4.27f),
            new Vector4(-1.85f, 4.30f, -6.05f, 4.27f),
            new Vector4(-0.35f, 4.30f, -6.05f, 4.27f),
            new Vector4(-3.40f, 5.84f, -6.05f, 5.81f),
            new Vector4(-1.85f, 5.84f, -6.05f, 5.81f),
            new Vector4(-0.35f, 5.84f, -6.05f, 5.81f),
        };
        int nextShelfSlot = 0;
        var relocatedIds = new HashSet<int>();

        var allTfs = Resources.FindObjectsOfTypeAll(Il2CppType.Of<Transform>());
        if (allTfs != null)
        {
            for (int i = 0; i < allTfs.Length; i++)
            {
                var tf = allTfs[i]?.TryCast<Transform>();
                if (tf == null || tf.gameObject == null || tf.gameObject.scene.handle != activeHandle) continue;
                string nm = tf.name;

                if (garageConcreteMat == null && string.Equals(nm, "Garage", StringComparison.Ordinal))
                {
                    var gmr = tf.GetComponent<MeshRenderer>();
                    if (gmr != null && gmr.sharedMaterial != null)
                        garageConcreteMat = gmr.sharedMaterial;
                }

                // A. Image 3: Remove Sauna/Bastu Door, leaning wooden plank (BastuBom), ON/OFF lever + box (BastuSpak, BastuSwitch),
                //    and all Sauna steam/hide triggers!
                if (string.Equals(nm, "BastudoorParent (1)", StringComparison.Ordinal) ||
                    string.Equals(nm, "BastuDoor", StringComparison.Ordinal) ||
                    string.Equals(nm, "BastuBom", StringComparison.Ordinal) ||
                    string.Equals(nm, "BastuSpak", StringComparison.Ordinal) ||
                    string.Equals(nm, "BastuSwitch", StringComparison.Ordinal) ||
                    string.Equals(nm, "BastuTrigger", StringComparison.Ordinal) ||
                    string.Equals(nm, "BastuSteamOnTrigger (1)", StringComparison.Ordinal) ||
                    string.Equals(nm, "BastuSteamOffTrigger (1)", StringComparison.Ordinal) ||
                    string.Equals(nm, "NoiceObjectBastu (1)", StringComparison.Ordinal))
                {
                    if (tf.gameObject.activeSelf)
                    {
                        tf.gameObject.SetActive(false);
                        disabledBastu++;
                    }
                    continue;
                }

                // B. Image 4: Remove ONLY the Spider Cellar barred crawl-hole vent (1_VentilationsLucka (1))!
                //    NEVER touch MetalLockerDoorParent (1) or HideTrigger (33) — hiding locker stays 100% intact!
                if (string.Equals(nm, "1_VentilationsLucka (1)", StringComparison.Ordinal))
                {
                    if (tf.gameObject.activeSelf)
                    {
                        tf.gameObject.SetActive(false);
                        disabledVent++;
                    }
                    continue;
                }

                // C. Relocate ANY gameplay item spawning inside the sealed Bastu/Sauna room (X -6.5..4.5, Y 1.0..7.3, Z 6.8..13.5)
                //    onto the 3-tier Garage storage shelves in Image 4!
                Vector3 p = tf.position;
                if (p.x >= -6.5f && p.x <= 4.5f && p.y >= 1.0f && p.y <= 7.3f && p.z >= 6.8f && p.z <= 13.5f)
                {
                    bool isItem = IsUnderAncestor(tf, "UsefulObjects") || IsUnderAncestor(tf, "Alla tavelbitar");
                    if (!isItem) continue;
                    // Move the item root (which has MeshRenderer / Rigidbody / Trigger children, not child FX/Trigger nodes)
                    if (tf.GetComponent<MeshRenderer>() == null) continue;
                    if (!relocatedIds.Add(tf.GetInstanceID())) continue;

                    Vector4 slot = shelfSlots[nextShelfSlot % shelfSlots.Length];
                    nextShelfSlot++;
                    MiSideEnvironment.LayPickupFlatOnSurface(tf, new Vector3(slot.x, slot.y, slot.z), slot.w, 0f);
                    relocatedItems++;
                    Log?.Invoke("[DoorCellar] Relocated sealed-Sauna item " + nm + " from " + p + " -> Garage shelf " + tf.position);
                }
            }
        }

        // Build dynamically-lit concrete wall material from Garage4 concrete crop (NEVER raw lightmapped Garage4
        // which renders pitch black on runtime meshes without baked UV2 lightmaps!)
        Material concreteWallMat = null;
        if (Textures.TryGetValue("GarageConcreteWall", out var concreteTex) && concreteTex != null)
            concreteWallMat = CreateDynamicMiSideMaterial("MiSide_World_GarageConcretePatch", concreteTex);
        else
            concreteWallMat = garageConcreteMat;

        // Build flush concrete sealing wall over Image 3 Bastu doorway (X=-3.82..-1.70, Y=1.59..6.65, Z=6.62..6.96)
        var bastuWallGo = new GameObject("MiSide_SealedBastuWall");
        bastuWallGo.transform.position = Vector3.zero;
        bastuWallGo.transform.rotation = Quaternion.identity;
        var bastuMesh = BuildConcretePatchBox(
            "MiSide_SealedBastuWallMesh",
            new Vector3(-3.82f, 1.59f, 6.62f),
            new Vector3(-1.70f, 6.66f, 6.96f),
            0.0f, 1.0f, 0.0f, 1.0f);
        bastuWallGo.AddComponent<MeshFilter>().sharedMesh = bastuMesh;
        var bmr = bastuWallGo.AddComponent<MeshRenderer>();
        if (concreteWallMat != null) bmr.sharedMaterial = concreteWallMat;
        bmr.shadowCastingMode = ShadowCastingMode.On;
        bmr.receiveShadows = true;

        var bastuCol = bastuWallGo.AddComponent<BoxCollider>();
        bastuCol.center = new Vector3(-2.76f, 4.15f, 6.79f);
        bastuCol.size = new Vector3(2.34f, 5.30f, 0.54f);

        var bastuNav = bastuWallGo.AddComponent<NavMeshObstacle>();
        bastuNav.shape = NavMeshObstacleShape.Box;
        bastuNav.center = new Vector3(-2.76f, 4.15f, 6.79f);
        bastuNav.size = new Vector3(2.50f, 5.40f, 0.84f);
        bastuNav.carving = true;
        bastuNav.carveOnlyStationary = false;
        SpawnedObjects.Add(bastuWallGo);

        // Build flush concrete sealing wall over Image 4 Spider Cellar crawl-hole vent (X=-7.34..-7.11, Y=5.06..7.22, Z=-3.88..-2.80)
        var ventWallGo = new GameObject("MiSide_SealedSpiderVentWall");
        ventWallGo.transform.position = Vector3.zero;
        ventWallGo.transform.rotation = Quaternion.identity;
        var ventMesh = BuildConcretePatchBox(
            "MiSide_SealedSpiderVentWallMesh",
            new Vector3(-7.34f, 5.06f, -3.88f),
            new Vector3(-7.11f, 7.22f, -2.80f),
            0.15f, 0.75f, 0.20f, 0.80f);
        ventWallGo.AddComponent<MeshFilter>().sharedMesh = ventMesh;
        var vmr = ventWallGo.AddComponent<MeshRenderer>();
        if (concreteWallMat != null) vmr.sharedMaterial = concreteWallMat;
        vmr.shadowCastingMode = ShadowCastingMode.On;
        vmr.receiveShadows = true;

        var ventCol = ventWallGo.AddComponent<BoxCollider>();
        ventCol.center = new Vector3(-7.23f, 6.14f, -3.34f);
        ventCol.size = new Vector3(0.46f, 2.28f, 1.22f);
        SpawnedObjects.Add(ventWallGo);

        // Board up BOTH sealed Garage doorways (Images 7 & 8) with Granny's original old weathered wooden plank texture!
        if (Textures.TryGetValue("GrannyOldPlankWood", out var oldPlankTex) && oldPlankTex != null)
        {
            var oldPlankMat = CreateDynamicMiSideMaterial("MiSide_World_GrannyOldPlankWood", oldPlankTex);

            // Image 8 (Big Sauna doorway X=-3.82..-1.70, Y=1.59..6.66, Z=6.62, facing -Z):
            // 4 cleanly separated non-overlapping horizontal/slightly-tilted planks!
            float[] bastuY = { 2.40f, 3.55f, 4.70f, 5.85f };
            float[] bastuTilt = { 2.2f, -1.8f, 1.5f, -2.4f };
            var bastuPlankMesh = BuildConcretePatchBox("MiSide_BastuBoardPlankMesh",
                new Vector3(-1.22f, -0.17f, -0.045f), new Vector3(1.22f, 0.17f, 0.045f),
                0.0f, 1.0f, 0.0f, 0.35f);
            for (int pIdx = 0; pIdx < bastuY.Length; pIdx++)
            {
                var pGo = new GameObject("MiSide_SealedBastuPlank_" + (pIdx + 1));
                pGo.transform.position = new Vector3(-2.76f, bastuY[pIdx], 6.575f);
                pGo.transform.rotation = Quaternion.Euler(0f, 0f, bastuTilt[pIdx]);
                pGo.AddComponent<MeshFilter>().sharedMesh = bastuPlankMesh;
                var pmr = pGo.AddComponent<MeshRenderer>();
                pmr.sharedMaterial = oldPlankMat;
                pmr.shadowCastingMode = ShadowCastingMode.On;
                pmr.receiveShadows = true;
                SpawnedObjects.Add(pGo);
            }

            // Image 7 (Spider Mom vent doorway X=-7.11, Y=5.06..7.22, Z=-3.88..-2.80, facing +X):
            // 1 diagonal old weathered wooden plank nailed cleanly corner-to-corner across the opening!
            var ventPlankMesh = BuildConcretePatchBox("MiSide_VentDiagPlankMesh",
                new Vector3(-0.045f, -0.15f, -1.16f), new Vector3(0.045f, 0.15f, 1.16f),
                0.0f, 1.0f, 0.0f, 0.35f);
            var vpGo = new GameObject("MiSide_SealedSpiderVentDiagPlank");
            vpGo.transform.position = new Vector3(-7.065f, 6.14f, -3.34f);
            vpGo.transform.rotation = Quaternion.Euler(52f, 0f, 0f);
            vpGo.AddComponent<MeshFilter>().sharedMesh = ventPlankMesh;
            var vpmr = vpGo.AddComponent<MeshRenderer>();
            vpmr.sharedMaterial = oldPlankMat;
            vpmr.shadowCastingMode = ShadowCastingMode.On;
            vpmr.receiveShadows = true;
            SpawnedObjects.Add(vpGo);
        }

        Log?.Invoke("[DoorCellar] Sealed Sauna doorway (disabled=" + disabledBastu + ", relocatedItems=" + relocatedItems +
            ") & sealed Spider Cellar crawl-vent (disabled=" + disabledVent + ", hiding locker preserved, old-wood planks installed).");

        // Image 3: Seal Room Below Main Front Door -> Backyard crawl-hole (X=8.34..8.50, Y=7.43..9.66, Z=-5.72..-4.17)
        // with a solid BoxCollider + carving NavMeshObstacle, and remove the useless cardboard/note (TextMessage) inside it!
        var crawlColGo = new GameObject("MiSide_SealedCellarBackyardCrawlCol");
        crawlColGo.transform.position = Vector3.zero;
        crawlColGo.transform.rotation = Quaternion.identity;
        var cbc = crawlColGo.AddComponent<BoxCollider>();
        cbc.center = new Vector3(8.44f, 8.56f, -4.95f);
        cbc.size = new Vector3(0.55f, 2.60f, 1.95f);
        var cnav = crawlColGo.AddComponent<NavMeshObstacle>();
        cnav.shape = NavMeshObstacleShape.Box;
        cnav.center = new Vector3(8.44f, 8.56f, -4.95f);
        cnav.size = new Vector3(0.75f, 2.70f, 2.10f);
        cnav.carving = true;
        cnav.carveOnlyStationary = false;
        SpawnedObjects.Add(crawlColGo);

        int removedNotes = 0;
        int removedGrates = 0;
        if (allTfs != null)
        {
            for (int i = 0; i < allTfs.Length; i++)
            {
                var tf = allTfs[i]?.TryCast<Transform>();
                if (tf == null || tf.gameObject == null || tf.gameObject.scene.handle != activeHandle) continue;
                if (string.Equals(tf.name, "HoleGaller", StringComparison.Ordinal) ||
                    string.Equals(tf.name, "GallerDoor", StringComparison.Ordinal))
                {
                    // Image 1 & 6: Remove ALL iron barred grates (HoleGaller + leaning GallerDoor) in Room Below Main Front Door!
                    foreach (var r in tf.GetComponentsInChildren<Renderer>(true))
                        if (r != null) r.enabled = false;
                    foreach (var c in tf.GetComponentsInChildren<Collider>(true))
                        if (c != null) c.enabled = false;
                    var grb = tf.GetComponent<Rigidbody>();
                    if (grb != null) grb.isKinematic = true;
                    if (tf.gameObject.activeSelf)
                    {
                        tf.gameObject.SetActive(false);
                        removedGrates++;
                    }
                    continue;
                }
                if (string.Equals(tf.name, "TextMessage", StringComparison.Ordinal))
                {
                    Vector3 p = tf.position;
                    if (p.x >= 8.2f && p.x <= 16.5f && p.y >= 7.0f && p.y <= 12.0f && p.z >= -7.5f && p.z <= -1.5f)
                    {
                        if (tf.gameObject.activeSelf)
                        {
                            tf.gameObject.SetActive(false);
                            removedNotes++;
                        }
                    }
                }
            }
        }
        Log?.Invoke("[DoorCellar] Sealed Cellar->Backyard crawl-hole collider/NavMeshObstacle, removed HoleGaller=" + removedGrates + " & useless TextMessage=" + removedNotes + ".");
    }

    private static void InstallCellarMainDecor()
    {
        if (cellarMainDecorMesh == null || cellarMainDecorMatNames == null) return;
        var decorGo = new GameObject("MiSide_CellarMainDecor");
        decorGo.transform.position = Vector3.zero;
        decorGo.transform.rotation = Quaternion.identity;
        decorGo.AddComponent<MeshFilter>().sharedMesh = cellarMainDecorMesh;
        var mr = decorGo.AddComponent<MeshRenderer>();
        mr.sharedMaterials = ResolveMiSideMaterials(cellarMainDecorMatNames);
        mr.shadowCastingMode = ShadowCastingMode.On;
        mr.receiveShadows = true;

        if (cellarMainDecorColCenters != null && cellarMainDecorColSizes != null)
        {
            for (int i = 0; i < cellarMainDecorColCenters.Length; i++)
            {
                var cGo = new GameObject("MiSide_CellarMainDecor_Col_" + (i + 1));
                cGo.transform.SetParent(decorGo.transform, false);
                var bc = cGo.AddComponent<BoxCollider>();
                bc.center = cellarMainDecorColCenters[i];
                bc.size = cellarMainDecorColSizes[i];
                MiSideEnvironment.TryAddFurnitureNavObstacle(cGo, cellarMainDecorColCenters[i], cellarMainDecorColSizes[i]);
            }
        }

        // Soft warm ceiling accent light in Room Below Main Front Door (hanging floor lamp removed)
        var lightGo = new GameObject("MiSide_CellarMainCozyLight");
        lightGo.transform.SetParent(decorGo.transform, false);
        lightGo.transform.position = new Vector3(0.80f, 11.45f, -4.00f);
        var lt = lightGo.AddComponent<Light>();
        lt.type = LightType.Point;
        lt.color = new Color(1.00f, 0.90f, 0.95f, 1f);
        lt.intensity = 1.05f;
        lt.range = 11.5f;
        lt.shadows = LightShadows.None;

        SpawnedObjects.Add(decorGo);
        Log?.Invoke("[DoorCellar] Installed cozy MiSide decor in Room Below Main Front Door (mats=" + cellarMainDecorMatNames.Length +
            ", cols=" + (cellarMainDecorColCenters != null ? cellarMainDecorColCenters.Length : 0) + ").");
    }

    private static void ReplaceCellarBarrels(int activeHandle)
    {
        if (westernBarrelMesh == null) return;
        Textures.TryGetValue("WesternBarrelTex", out var barrelTex);
        Material barrelMat = CreateDynamicMiSideMaterial("MiSide_World_WesternBarrel", barrelTex);

        int replaced = 0;
        var allRenderers = Resources.FindObjectsOfTypeAll(Il2CppType.Of<MeshRenderer>());
        if (allRenderers == null) return;
        for (int i = 0; i < allRenderers.Length; i++)
        {
            var mr = allRenderers[i]?.TryCast<MeshRenderer>();
            if (mr == null || mr.gameObject == null || mr.gameObject.scene.handle != activeHandle) continue;
            if (!mr.name.Equals("Tunna", StringComparison.OrdinalIgnoreCase)) continue;
            Vector3 p = mr.transform.position;
            // Strictly the 2 barrels beside the cellar stairs: (-3.60, 7.47, 1.83) and (-3.33, 7.47, 3.63)
            if (p.y < 6.8f || p.y > 10.6f || p.z < -2.0f) continue;

            // Hide ONLY the old low-poly MeshRenderer so native BoxCollider stays 100% intact!
            if (mr.enabled)
            {
                mr.enabled = false;
                HiddenCellarBarrels.Add(mr);
            }

            replaced++;
            var bGo = new GameObject("MiSide_WesternBarrel_" + replaced);
            bGo.transform.position = new Vector3(p.x, 7.47f, p.z);
            bGo.transform.rotation = Quaternion.Euler(0f, replaced == 1 ? 18f : -34f, 0f);
            bGo.AddComponent<MeshFilter>().sharedMesh = westernBarrelMesh;
            var bmr = bGo.AddComponent<MeshRenderer>();
            bmr.sharedMaterial = barrelMat;
            bmr.shadowCastingMode = ShadowCastingMode.On;
            bmr.receiveShadows = true;
            SpawnedObjects.Add(bGo);
        }
        Log?.Invoke("[DoorCellar] Replaced " + replaced + " cellar stair barrel(s) with warm-oak western_barrel.glb.");
    }

    private static void LoadCitlaliHanger()
    {
        string path = Path.Combine(Paths.PluginPath, "CitlaliMod", "miside-citlali-hanger.bin");
        if (!File.Exists(path)) return;
        try
        {
            using (var r = CitlaliAnimExtras.OpenPayloadReader(path))
            {
                if (Encoding.ASCII.GetString(r.ReadBytes(8)) != "MICTH001")
                    throw new InvalidDataException("miside-citlali-hanger.bin header mismatch");
                int tc = r.ReadInt32();
                citlaliHangerTextures = new Texture2D[tc];
                for (int i = 0; i < tc; i++)
                {
                    string key = ReadStr(r);
                    citlaliHangerTextures[i] = ReadTexture(r, "CitlaliHanger_" + key);
                }
                citlaliHangerMesh = ReadMeshBlock(r, "MiSide_CitlaliClothesHangerMesh", false, out _);
            }
            Log?.Invoke("[DoorCellar] Loaded MICTH001 Citlali clothes hanger (verts=" + citlaliHangerMesh.vertexCount + ", tex=" + citlaliHangerTextures.Length + ").");
        }
        catch (Exception ex)
        {
            Log?.Invoke("[DoorCellar] Citlali hanger load error: " + ex);
        }
    }

    private static void LoadKitchenTeyvatMap()
    {
        string path = Path.Combine(Paths.PluginPath, "CitlaliMod", "miside-kitchen-teyvat-map.bin");
        if (!File.Exists(path)) return;
        try
        {
            using (var r = CitlaliAnimExtras.OpenPayloadReader(path))
            {
                if (Encoding.ASCII.GetString(r.ReadBytes(8)) != "MIKMAP01")
                    throw new InvalidDataException("miside-kitchen-teyvat-map.bin header mismatch");
                kitchenTeyvatMapTex = ReadTexture(r, "KitchenTeyvatMap");
                kitchenTeyvatMapTex.wrapMode = TextureWrapMode.Clamp;
            }
            Log?.Invoke("[DoorCellar] Loaded MIKMAP01 Kitchen Teyvat Map texture (" + kitchenTeyvatMapTex.width + "x" + kitchenTeyvatMapTex.height + ").");
        }
        catch (Exception ex)
        {
            Log?.Invoke("[DoorCellar] Kitchen Teyvat Map load error: " + ex);
        }
    }

    // Image 8: Overlay Teyvat_Map_1.0.jpg cleanly onto the white canvas inside the Kitchen West-wall pinboard
    // (X=6.4680, Y=16.7029..18.1177, Z=5.4536..6.8280) strictly inside the wooden frame (6.4867) and behind all 7 thumbtacks (6.4554..6.5143)!
    private static void SpawnKitchenTeyvatMap()
    {
        if (kitchenTeyvatMapTex == null) return;
        var go = new GameObject("MiSide_KitchenTeyvatMap");
        go.transform.position = Vector3.zero;
        go.transform.rotation = Quaternion.identity;

        const float x = 6.4680f;
        const float y0 = 16.7029f, y1 = 18.1177f;
        const float z0 = 5.4536f, z1 = 6.8280f;
        var mesh = new Mesh { name = "MiSide_KitchenTeyvatMapMesh", hideFlags = HideFlags.HideAndDontSave };
        mesh.vertices = new[]
        {
            new Vector3(x, y0, z0),
            new Vector3(x, y1, z0),
            new Vector3(x, y1, z1),
            new Vector3(x, y0, z1),
        };
        mesh.normals = new[] { Vector3.right, Vector3.right, Vector3.right, Vector3.right };
        mesh.uv = new[] { new Vector2(0f, 0f), new Vector2(0f, 1f), new Vector2(1f, 1f), new Vector2(1f, 0f) };
        mesh.triangles = new[] { 0, 1, 2, 0, 2, 3 };
        mesh.RecalculateBounds();
        RuntimeMeshes.Add(mesh);

        go.AddComponent<MeshFilter>().sharedMesh = mesh;
        var mr = go.AddComponent<MeshRenderer>();
        mr.sharedMaterial = CreateDynamicMiSideMaterial("MiSide_World_KitchenTeyvatMap", kitchenTeyvatMapTex);
        mr.shadowCastingMode = ShadowCastingMode.Off;
        mr.receiveShadows = true;
        SpawnedObjects.Add(go);
        Log?.Invoke("[DoorCellar] Installed Teyvat_Map_1.0.jpg onto Kitchen West-wall pinboard behind pins.");
    }

    // Image 8 & 9: Replace Attic VentilLucka with the exact slatted WoodenBox crate from Room Below Main Front Door!
    private static void ReplaceAtticVentCoverWithCrate(int activeHandle)
    {
        Mesh slattedCrateMesh = null;
        Material[] slattedCrateMats = null;
        Vector3 slattedScale = new Vector3(0.019f, 0.019f, 0.019f);
        var allTfs = Resources.FindObjectsOfTypeAll(Il2CppType.Of<Transform>());
        if (allTfs == null) return;

        // Grab the exact slatted crate mesh + material + scale from WoodenBox in Room Below Main Front Door (Image 9)
        for (int i = 0; i < allTfs.Length; i++)
        {
            var tf = allTfs[i]?.TryCast<Transform>();
            if (tf == null || tf.gameObject == null || tf.gameObject.scene.handle != activeHandle) continue;
            if (!tf.name.StartsWith("WoodenBox", StringComparison.Ordinal)) continue;
            if (tf.position.y < 7.0f || tf.position.y > 11.5f) continue;
            var wmf = tf.GetComponent<MeshFilter>();
            var wmr = tf.GetComponent<MeshRenderer>();
            if (wmf != null && wmf.sharedMesh != null && wmr != null && wmr.sharedMaterials != null && wmr.sharedMaterials.Length > 0)
            {
                slattedCrateMesh = wmf.sharedMesh;
                slattedCrateMats = wmr.sharedMaterials;
                slattedScale = tf.lossyScale;
                break;
            }
        }

        int replaced = 0;
        for (int i = 0; i < allTfs.Length; i++)
        {
            var tf = allTfs[i]?.TryCast<Transform>();
            if (tf == null || tf.gameObject == null || tf.gameObject.scene.handle != activeHandle) continue;
            if (!string.Equals(tf.name, "VentilLucka", StringComparison.Ordinal)) continue;
            if (tf.position.y < 26.0f || tf.position.y > 31.5f) continue;

            var mf = tf.GetComponent<MeshFilter>();
            var mr = tf.GetComponent<MeshRenderer>();
            tf.SetParent(null, true);

            if (slattedCrateMesh != null && slattedCrateMats != null)
            {
                if (mf != null) mf.sharedMesh = slattedCrateMesh;
                if (mr != null) mr.sharedMaterials = slattedCrateMats;
                var b = slattedCrateMesh.bounds;
                // Scale crate larger so it 100% covers the Attic crawl-hole (Z=3.479..5.183 width 1.70u, Y=26.934..29.129 height 2.20u)
                // and sits flush right against the wall (X=10.683), forcing the player to push it aside before crawling through!
                Vector3 crateScale = new Vector3(
                    b.size.x > 1e-4f ? (2.20f / b.size.x) : Mathf.Abs(slattedScale.x) * 1.35f,
                    b.size.y > 1e-4f ? (2.50f / b.size.y) : Mathf.Abs(slattedScale.y) * 1.55f,
                    b.size.z > 1e-4f ? (2.35f / b.size.z) : Mathf.Abs(slattedScale.z) * 2.00f);
                tf.localScale = crateScale;
                tf.rotation = Quaternion.identity;
                float worldSizeX = b.size.x * crateScale.x;
                float worldHalfY = b.extents.y * crateScale.y;
                float worldCenterX = 10.683f - worldSizeX * 0.5f - 0.06f;
                float posX = worldCenterX - b.center.x * crateScale.x;
                float posY = 26.94f - b.min.y * crateScale.y;
                float posZ = 4.331f - b.center.z * crateScale.z;
                tf.position = new Vector3(posX, posY, posZ);

                var bc = tf.GetComponent<BoxCollider>() ?? tf.gameObject.AddComponent<BoxCollider>();
                bc.center = b.center;
                bc.size = b.size;
                Log?.Invoke("[DoorCellar] Cloned enlarged slatted WoodenBox crate onto Attic VentilLucka (scale=" + crateScale.ToString("F4") + ", pos=" + tf.position.ToString("F2") + ", halfY=" + worldHalfY.ToString("F2") + ").");
            }
            else
            {
                const float half = 1.20f;
                var crateMat = GetCrateWoodMaterial();
                var crateMesh = BuildConcretePatchBox("MiSide_AtticPhysicsWoodenCrateMesh",
                    new Vector3(-half, -half, -half), new Vector3(half, half, half), 0f, 1f, 0f, 1f);
                if (mf != null) mf.sharedMesh = crateMesh;
                if (mr != null && crateMat != null) mr.sharedMaterials = new[] { crateMat };
                tf.position = new Vector3(10.683f - half - 0.06f, 26.94f + half, 4.331f);
                tf.rotation = Quaternion.identity;
                tf.localScale = Vector3.one;
                var bc = tf.GetComponent<BoxCollider>() ?? tf.gameObject.AddComponent<BoxCollider>();
                bc.center = Vector3.zero;
                bc.size = new Vector3(half * 2f, half * 2f, half * 2f);
            }

            var rb = tf.GetComponent<Rigidbody>() ?? tf.gameObject.AddComponent<Rigidbody>();
            rb.isKinematic = false;
            rb.useGravity = true;
            rb.mass = 2.5f;
            rb.drag = 0.8f;
            rb.angularDrag = 1.2f;
            rb.velocity = Vector3.zero;
            rb.angularVelocity = Vector3.zero;
            rb.position = tf.position;
            rb.rotation = tf.rotation;
            rb.Sleep();
            replaced++;
        }
        Log?.Invoke("[DoorCellar] Replaced Attic VentilLucka cover with slatted WoodenBox physics crate (count=" + replaced + ").");
    }

    // Image 2: Replace the old dark Granny plank shelf (HyllaCollider: X=3.195..6.010, Y=15.614..15.702, Z=2.746..3.628)
    // inside the under-stairs Remote-Control closet near the Main Front Door with a clean MiSide floating shelf
    // (warm maple plank + 2 white brackets, keeping native BoxCollider 100% intact for items sitting at Y=15.702)!
    private static void ReplaceUnderStairsClosetShelf(int activeHandle)
    {
        int replaced = 0;
        var allTfs = Resources.FindObjectsOfTypeAll(Il2CppType.Of<Transform>());
        if (allTfs == null) return;
        for (int i = 0; i < allTfs.Length; i++)
        {
            var tf = allTfs[i]?.TryCast<Transform>();
            if (tf == null || tf.gameObject == null || tf.gameObject.scene.handle != activeHandle) continue;
            if (!string.Equals(tf.name, "HyllaCollider", StringComparison.Ordinal)) continue;
            Vector3 p = tf.position;
            if (p.x < 2.5f || p.x > 6.5f || p.y < 14.8f || p.y > 16.5f || p.z < 2.0f || p.z > 4.5f) continue;

            var mr = tf.GetComponent<MeshRenderer>();
            if (mr != null && mr.enabled)
                mr.enabled = false;

            Material woodMat = null;
            MiSideEnvironment.Materials.TryGetValue("BedroomPlinth", out woodMat);
            if (woodMat == null) MiSideEnvironment.Materials.TryGetValue("PlinthHall", out woodMat);
            if (woodMat == null) MiSideEnvironment.Materials.TryGetValue("Kitchen TableChairs", out woodMat);
            Material bracketMat = null;
            MiSideEnvironment.Materials.TryGetValue("RoomWall", out bracketMat);
            if (bracketMat == null) bracketMat = woodMat;

            var root = new GameObject("MiSide_UnderStairsClosetShelf");
            root.transform.position = Vector3.zero;
            root.transform.rotation = Quaternion.identity;

            // Main clean MiSide maple shelf slab flush at exact top Y = 15.702 (items sit zero-gap right on top!)
            var plankGo = new GameObject("Plank");
            plankGo.transform.SetParent(root.transform, false);
            plankGo.AddComponent<MeshFilter>().sharedMesh = BuildConcretePatchBox("MiSide_UnderStairsShelfPlankMesh",
                new Vector3(3.195f, 15.585f, 2.746f), new Vector3(6.010f, 15.702f, 3.628f), 0.05f, 0.95f, 0.05f, 0.95f);
            var pmr = plankGo.AddComponent<MeshRenderer>();
            if (woodMat != null) pmr.sharedMaterial = woodMat;
            pmr.shadowCastingMode = ShadowCastingMode.On;
            pmr.receiveShadows = true;

            // 2 clean white L-brackets tucked underneath against the North wall (Z=3.628)
            float[] bxCenters = new[] { 3.75f, 5.45f };
            for (int b = 0; b < bxCenters.Length; b++)
            {
                float bx = bxCenters[b];
                var bArm = new GameObject("BracketArm_" + b);
                bArm.transform.SetParent(root.transform, false);
                bArm.AddComponent<MeshFilter>().sharedMesh = BuildConcretePatchBox("MiSide_UnderStairsBrkArm_" + b,
                    new Vector3(bx - 0.055f, 15.495f, 2.86f), new Vector3(bx + 0.055f, 15.585f, 3.625f), 0f, 1f, 0f, 1f);
                var amr = bArm.AddComponent<MeshRenderer>();
                if (bracketMat != null) amr.sharedMaterial = bracketMat;
                amr.shadowCastingMode = ShadowCastingMode.On;
                amr.receiveShadows = true;

                var bBack = new GameObject("BracketWall_" + b);
                bBack.transform.SetParent(root.transform, false);
                bBack.AddComponent<MeshFilter>().sharedMesh = BuildConcretePatchBox("MiSide_UnderStairsBrkWall_" + b,
                    new Vector3(bx - 0.055f, 15.22f, 3.535f), new Vector3(bx + 0.055f, 15.585f, 3.625f), 0f, 1f, 0f, 1f);
                var wmr = bBack.AddComponent<MeshRenderer>();
                if (bracketMat != null) wmr.sharedMaterial = bracketMat;
                wmr.shadowCastingMode = ShadowCastingMode.On;
                wmr.receiveShadows = true;
            }

            SpawnedObjects.Add(root);
            replaced++;
            break;
        }
        Log?.Invoke("[DoorCellar] Replaced under-stairs RemoteControl closet shelf HyllaCollider (count=" + replaced + ").");
    }

    private static void SpawnCitlaliClothesHanger()
    {
        if (citlaliHangerMesh == null || citlaliHangerTextures == null || citlaliHangerTextures.Length == 0) return;
        var go = new GameObject("MiSide_CitlaliClothesHanger");
        go.transform.position = Vector3.zero;
        go.transform.rotation = Quaternion.identity;
        go.AddComponent<MeshFilter>().sharedMesh = citlaliHangerMesh;
        var mr = go.AddComponent<MeshRenderer>();
        var mats = new Material[citlaliHangerTextures.Length];
        for (int i = 0; i < mats.Length; i++)
            mats[i] = CreateDynamicMiSideMaterial("MiSide_World_CitlaliHanger_" + i, citlaliHangerTextures[i]);
        mr.sharedMaterials = mats;
        mr.shadowCastingMode = ShadowCastingMode.On;
        mr.receiveShadows = true;
        SpawnedObjects.Add(go);
    }

    // Spawns random 2-3 small framed Citlali pictures in the Blue Circle area on the West-North Bedroom East wall
    // (X = -7.58, Z in [0.3..2.5], Y in [23.5..25.3], facing -X into the room) each gameplay run!
    private static void SpawnWestWallRandomSmallFrames()
    {
        // 3 balanced gallery-wall candidate slots in the empty East wall zone South of the PC desk (Image 1 Blue Circle)
        Vector3[] slotPositions = new[]
        {
            new Vector3(-7.58f, 24.82f, 2.08f),
            new Vector3(-7.58f, 23.78f, 1.32f),
            new Vector3(-7.58f, 24.76f, 0.56f),
        };
        float[] slotSizes = new[] { 0.88f, 0.84f, 0.88f };

        int count = UnityEngine.Random.Range(2, 4); // 2 or 3 frames randomly each run!
        int[] order = new[] { 0, 1, 2 };
        // Fisher-Yates shuffle so when count==2, any random pair of the 3 slots is chosen cleanly
        for (int i = order.Length - 1; i > 0; i--)
        {
            int j = UnityEngine.Random.Range(0, i + 1);
            int tmp = order[i]; order[i] = order[j]; order[j] = tmp;
        }

        // Cream-white frame material shared across the 2-3 small frames
        var whiteTex = new Texture2D(4, 4, TextureFormat.RGBA32, false) { name = "MiSide_SmallFrameWhite", hideFlags = HideFlags.HideAndDontSave };
        var wpx = new Color[16];
        for (int i = 0; i < 16; i++) wpx[i] = new Color(0.96f, 0.93f, 0.97f, 1f);
        whiteTex.SetPixels(wpx);
        whiteTex.Apply(false, false);
        Material frameMat = CreateDynamicMiSideMaterial("MiSide_World_WestSmallFrame", whiteTex);
        // Track whiteTex inside Textures? No, destroy via temporary texture list or reuse cached texture!
        Textures["__WestSmallFrameWhite"] = whiteTex;

        var usedEmojiIdx = new HashSet<int>();
        for (int k = 0; k < count; k++)
        {
            int sIdx = order[k];
            Vector3 pos = slotPositions[sIdx];
            float artSz = slotSizes[sIdx];
            float hx = artSz * 0.5f; // half Z width
            float hy = artSz * 0.5f; // half Y height
            float bw = 0.09f;
            float ox = hx + bw;
            float oy = hy + bw;
            float depth = 0.045f;

            var root = new GameObject("MiSide_WestWallSmallCitlaliPic_" + (k + 1));
            root.transform.position = pos;
            root.transform.rotation = Quaternion.identity;

            // Build solid 5-box frame protruding -X (local X in [-depth .. 0]) facing -X
            var frameMesh = BuildConcretePatchBox("MiSide_WestSmallFrameBack_" + k,
                new Vector3(-0.020f, -oy, -ox), new Vector3(0.0f, oy, ox), 0f, 1f, 0f, 1f);
            var backGo = new GameObject("Back");
            backGo.transform.SetParent(root.transform, false);
            backGo.AddComponent<MeshFilter>().sharedMesh = frameMesh;
            var bmr = backGo.AddComponent<MeshRenderer>();
            bmr.sharedMaterial = frameMat;
            bmr.shadowCastingMode = ShadowCastingMode.On;
            bmr.receiveShadows = true;

            // 4 raised border rails around the art opening
            Vector3[] railMins = new[]
            {
                new Vector3(-depth,  hy, -ox), // top
                new Vector3(-depth, -oy, -ox), // bottom
                new Vector3(-depth, -hy,  hx), // left (+Z)
                new Vector3(-depth, -hy, -ox), // right (-Z)
            };
            Vector3[] railMaxs = new[]
            {
                new Vector3(-0.020f,  oy,  ox),
                new Vector3(-0.020f, -hy,  ox),
                new Vector3(-0.020f,  hy,  ox),
                new Vector3(-0.020f,  hy, -hx),
            };
            for (int rIdx = 0; rIdx < 4; rIdx++)
            {
                var rGo = new GameObject("Rail_" + rIdx);
                rGo.transform.SetParent(root.transform, false);
                rGo.AddComponent<MeshFilter>().sharedMesh = BuildConcretePatchBox("MiSide_WestSmallRail_" + k + "_" + rIdx,
                    railMins[rIdx], railMaxs[rIdx], 0f, 1f, 0f, 1f);
                var rmr = rGo.AddComponent<MeshRenderer>();
                rmr.sharedMaterial = frameMat;
                rmr.shadowCastingMode = ShadowCastingMode.On;
                rmr.receiveShadows = true;
            }

            // Inner art quad facing -X (looking +X from room: viewer's LEFT is +Z, viewer's RIGHT is -Z -> u=0 at +hx, u=1 at -hx!)
            var emojiTex = MiSidePictureFrames.CreateRandomCitlaliEmojiTexture("MiSide_WestWallEmoji_" + k, usedEmojiIdx);
            var artMesh = new Mesh { name = "MiSide_WestSmallArt_" + k, hideFlags = HideFlags.HideAndDontSave };
            float ax = -0.028f;
            artMesh.vertices = new[]
            {
                new Vector3(ax, -hy, +hx),
                new Vector3(ax, +hy, +hx),
                new Vector3(ax, +hy, -hx),
                new Vector3(ax, -hy, -hx),
            };
            artMesh.normals = new[] { Vector3.left, Vector3.left, Vector3.left, Vector3.left };
            artMesh.uv = new[] { new Vector2(0f, 0f), new Vector2(0f, 1f), new Vector2(1f, 1f), new Vector2(1f, 0f) };
            artMesh.triangles = new[] { 0, 1, 2, 0, 2, 3 };
            artMesh.RecalculateBounds();
            RuntimeMeshes.Add(artMesh);

            var artGo = new GameObject("Art");
            artGo.transform.SetParent(root.transform, false);
            artGo.AddComponent<MeshFilter>().sharedMesh = artMesh;
            var amr = artGo.AddComponent<MeshRenderer>();
            var artMat = CreateDynamicMiSideMaterial("MiSide_World_WestSmallArt_" + k, emojiTex);
            amr.sharedMaterial = artMat;
            amr.shadowCastingMode = ShadowCastingMode.Off;
            amr.receiveShadows = true;
            WestSmallFrameArtMats.Add(artMat);

            SpawnedObjects.Add(root);
        }
        Log?.Invoke("[DoorCellar] Spawned " + count + " random small Citlali frame(s) on West-North Bedroom East wall.");
    }

    internal static void RefreshWestWallSmallFrameEmojis()
    {
        if (WestSmallFrameArtMats.Count == 0) return;
        var used = new HashSet<int>();
        int updated = 0;
        for (int i = 0; i < WestSmallFrameArtMats.Count; i++)
        {
            var mat = WestSmallFrameArtMats[i];
            if (mat == null) continue;
            var tex = MiSidePictureFrames.CreateRandomCitlaliEmojiTexture("MiSide_WestWallEmoji_" + i, used);
            if (tex == null) continue;
            if (mat.HasProperty("_MainTex")) { mat.SetTexture("_MainTex", tex); mat.SetTextureScale("_MainTex", Vector2.one); mat.SetTextureOffset("_MainTex", Vector2.zero); }
            if (mat.HasProperty("_BaseMap")) mat.SetTexture("_BaseMap", tex);
            updated++;
        }
        if (updated > 0)
            Log?.Invoke("[DoorCellar] Assigned " + updated + " random HD Citlali emoji texture(s) to West-North Bedroom small wall frames.");
    }

    // Removes the Attic hiding chest (CoffinVind, CoffinLock, and any HideTrigger/collider inside its footprint)
    private static void DisableAtticHidingChest(int activeHandle)
    {
        int disabled = 0;
        var allTfs = Resources.FindObjectsOfTypeAll(Il2CppType.Of<Transform>());
        if (allTfs != null)
        {
            for (int i = 0; i < allTfs.Length; i++)
            {
                var tf = allTfs[i]?.TryCast<Transform>();
                if (tf == null || tf.gameObject == null || tf.gameObject.scene.handle != activeHandle) continue;
                string nm = tf.name;
                if (string.Equals(nm, "CoffinVind", StringComparison.Ordinal) ||
                    string.Equals(nm, "CoffinLock", StringComparison.Ordinal))
                {
                    if (tf.gameObject.activeSelf)
                    {
                        tf.gameObject.SetActive(false);
                        disabled++;
                    }
                    continue;
                }
                // Also disable any HideTrigger / chest collider sitting inside the Attic hiding chest footprint (X=4.2..8.7, Y=26.8..29.4, Z=-5.8..-3.1)
                if (nm.IndexOf("Hide", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    nm.IndexOf("Coffin", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    Vector3 p = tf.position;
                    if (p.x >= 4.0f && p.x <= 8.8f && p.y >= 26.6f && p.y <= 29.6f && p.z >= -6.0f && p.z <= -3.0f)
                    {
                        if (tf.gameObject.activeSelf)
                        {
                            tf.gameObject.SetActive(false);
                            disabled++;
                        }
                    }
                }
            }
        }
        Log?.Invoke("[DoorCellar] Removed Attic hiding chest (disabled=" + disabled + " objects).");
    }

    private static Material EnsurePlankWoodMaterial()
    {
        if (cachedPlankWoodMat != null) return cachedPlankWoodMat;
        if (!loaded || !Textures.TryGetValue("OldWood2", out var woodTex) || woodTex == null) return null;
        cachedPlankWoodMat = CreateDynamicMiSideMaterial("MiSide_World_Refreshed_Plank", woodTex);
        return cachedPlankWoodMat;
    }

    private static void ApplyPlankWoodToHierarchy(GameObject root, Material plankMat)
    {
        if (root == null || plankMat == null) return;
        foreach (var mr in root.GetComponentsInChildren<MeshRenderer>(true))
        {
            if (mr == null) continue;
            if (mr.sharedMaterial != plankMat)
                mr.sharedMaterial = plankMat;
        }
    }

    private static void PatchPlankDropPrefabs(Material plankMat)
    {
        if (plankPrefabsPatched || plankMat == null) return;
        var inv = Fast.Find<InventoryController>();
        var pu = Fast.Find<PickUp>();
        if (inv != null && inv.newplanka != null)
            ApplyPlankWoodToHierarchy(inv.newplanka.gameObject, plankMat);
        if (pu != null && pu.newplanka != null)
            ApplyPlankWoodToHierarchy(pu.newplanka.gameObject, plankMat);
        if (inv != null || pu != null)
            plankPrefabsPatched = true;
    }

    internal static void RefreshDroppedPlankTextures(int activeHandle)
    {
        var plankMat = EnsurePlankWoodMaterial();
        if (plankMat == null) return;
        PatchPlankDropPrefabs(plankMat);
        var allRends = Resources.FindObjectsOfTypeAll(Il2CppType.Of<MeshRenderer>());
        if (allRends == null) return;
        for (int i = 0; i < allRends.Length; i++)
        {
            var mr = allRends[i]?.TryCast<MeshRenderer>();
            if (mr == null || mr.gameObject == null || mr.gameObject.scene.handle != activeHandle) continue;
            string nm = mr.name;
            if (nm.StartsWith("MiSide_", StringComparison.Ordinal)) continue;
            string parentNm = mr.transform.parent != null ? mr.transform.parent.name : string.Empty;
            bool isPlank = nm.StartsWith("Plank", StringComparison.OrdinalIgnoreCase) ||
                           parentNm.StartsWith("Plank", StringComparison.OrdinalIgnoreCase);
            if (!isPlank) continue;
            if (mr.sharedMaterial == plankMat) continue;
            mr.sharedMaterial = plankMat;
        }
    }

    // Applies:
    //  1) La Peace mode (DiffData == 4): removes Main Front Door alarm wire & bell (Klockdel, klocka).
    //  2) La Peace (4) & Easy (1) mode: disables ALL creaky floor boards (AllNoisePoints, AllNoisePointsExtreme).
    //  3) Always removes the TV Room Spider Mom floor hatch (1_Lucka_TV_Room_Parent) & adds solid floor collider!
    private static void ApplyDifficultyAndTvHatchRules(int activeHandle)
    {
        int diff = PlayerPrefs.GetInt("DiffData", 0);
        bool isLaPeace = diff == 4;
        bool disableCreaks = (diff == 4 || diff == 1);
        int disabledBell = 0, disabledCreakRoots = 0, disabledHatch = 0;

        var allTfs = Resources.FindObjectsOfTypeAll(Il2CppType.Of<Transform>());
        if (allTfs != null)
        {
            for (int i = 0; i < allTfs.Length; i++)
            {
                var tf = allTfs[i]?.TryCast<Transform>();
                if (tf == null || tf.gameObject == null || tf.gameObject.scene.handle != activeHandle) continue;
                string nm = tf.name;

                if (isLaPeace &&
                    (string.Equals(nm, "Klockdel", StringComparison.Ordinal) ||
                     string.Equals(nm, "klocka", StringComparison.Ordinal)))
                {
                    if (tf.gameObject.activeSelf)
                    {
                        tf.gameObject.SetActive(false);
                        disabledBell++;
                    }
                    continue;
                }

                if (disableCreaks &&
                    (string.Equals(nm, "AllNoisePoints", StringComparison.Ordinal) ||
                     string.Equals(nm, "AllNoisePointsExtreme", StringComparison.Ordinal) ||
                     nm.StartsWith("KnarrPoints", StringComparison.Ordinal)))
                {
                    if (tf.gameObject.activeSelf)
                    {
                        tf.gameObject.SetActive(false);
                        disabledCreakRoots++;
                    }
                    continue;
                }

                // Image 3: Remove Spider Mom floor hatch in TV Room (1_Lucka_TV_Room_Parent / LuckaVRclosed)
                // and its music/entry trigger right below it!
                if (string.Equals(nm, "1_Lucka_TV_Room_Parent", StringComparison.Ordinal) ||
                    string.Equals(nm, "LuckaVRclosed", StringComparison.Ordinal) ||
                    (string.Equals(nm, "ChangeMusicTrigger_Spider", StringComparison.Ordinal) &&
                     Vector3.Distance(tf.position, new Vector3(-16.45f, 7.41f, -7.32f)) < 2.5f))
                {
                    if (tf.gameObject.activeSelf)
                    {
                        tf.gameObject.SetActive(false);
                        disabledHatch++;
                    }
                    continue;
                }

                // Image 7: Remove Garage roller door padlock & padlock bar + disable Garage car escape door trigger!
                if (string.Equals(nm, "GarageDoorLockWall", StringComparison.Ordinal) ||
                    string.Equals(nm, "HangLockGarage", StringComparison.Ordinal) ||
                    string.Equals(nm, "GarageportOpen (1)", StringComparison.Ordinal))
                {
                    if (tf.gameObject.activeSelf)
                    {
                        tf.gameObject.SetActive(false);
                        disabledHatch++;
                    }
                    continue;
                }
            }
        }

        // Spawn solid walkable BoxCollider sealing the removed TV Room Spider Mom floor hatch (X=-17.17..-15.77, Z=-7.87..-6.47)
        var hatchFloorColGo = new GameObject("MiSide_SealedTvRoomHatchFloorCol");
        hatchFloorColGo.transform.position = Vector3.zero;
        hatchFloorColGo.transform.rotation = Quaternion.identity;
        var hbc = hatchFloorColGo.AddComponent<BoxCollider>();
        hbc.center = new Vector3(-16.47f, 13.185f, -7.17f);
        hbc.size = new Vector3(1.65f, 0.27f, 1.65f);
        SpawnedObjects.Add(hatchFloorColGo);

        Log?.Invoke("[DoorCellar] Difficulty/TV-Hatch rules (diff=" + diff + "): disabledBell=" + disabledBell +
            ", disabledCreaks=" + disabledCreakRoots + ", disabledTvHatch=" + disabledHatch + ".");
    }

    private static Material GetAlarmLampMaterial(bool isGreen)
    {
        if (isGreen && alarmLampGreenMat != null) return alarmLampGreenMat;
        if (!isGreen && alarmLampRedMat != null) return alarmLampRedMat;

        var sh = Shader.Find("Unlit/Color") ?? Shader.Find("Sprites/Default") ?? Shader.Find("Standard");
        var mat = new Material(sh)
        {
            name = isGreen ? "MiSide_AlarmLampGreen" : "MiSide_AlarmLampRed",
            hideFlags = HideFlags.HideAndDontSave
        };
        Color col = isGreen
            ? new Color(0.10f, 1.40f, 0.22f, 1f)
            : new Color(1.45f, 0.10f, 0.08f, 1f);
        if (mat.HasProperty("_Color")) mat.SetColor("_Color", col);
        if (mat.HasProperty("_BaseColor")) mat.SetColor("_BaseColor", col);
        if (mat.HasProperty("_EmissionColor"))
        {
            mat.EnableKeyword("_EMISSION");
            mat.SetColor("_EmissionColor", col * 1.4f);
        }
        if (isGreen) alarmLampGreenMat = mat;
        else alarmLampRedMat = mat;
        return mat;
    }

    internal static void TickAlarmLamps()
    {
        Scene sc = SceneManager.GetActiveScene();
        if (!sc.IsValid() || !sc.isLoaded || sc.name != "Scene") return;

        if (alarmLampSceneHandle != sc.handle)
        {
            alarmLampSceneHandle = sc.handle;
            cachedAlarmExitDoor = null;
            cachedAlarmLamp1Mr = null;
            cachedAlarmLamp2Mr = null;
            nextAlarmLampPoll = 0f;
        }

        float now = Time.unscaledTime;
        if (now < nextAlarmLampPoll) return;
        nextAlarmLampPoll = now + 0.12f;

        if (cachedAlarmExitDoor == null)
            cachedAlarmExitDoor = Fast.Find<CheckExitDoor>();

        if (cachedAlarmLamp1Mr == null || cachedAlarmLamp2Mr == null)
        {
            var pu = Fast.Find<PickUp>();
            GameObject go1 = (pu != null && pu.LampaDoor1 != null) ? pu.LampaDoor1 : GameObject.Find("Larmlampa1");
            GameObject go2 = (pu != null && pu.LampaDoor2 != null) ? pu.LampaDoor2 : GameObject.Find("Larmlampa2");
            if (cachedAlarmLamp1Mr == null && go1 != null) cachedAlarmLamp1Mr = go1.GetComponent<MeshRenderer>();
            if (cachedAlarmLamp2Mr == null && go2 != null) cachedAlarmLamp2Mr = go2.GetComponent<MeshRenderer>();
        }

        bool ok1 = cachedAlarmExitDoor != null && cachedAlarmExitDoor.lampa1ok;
        bool ok2 = cachedAlarmExitDoor != null && cachedAlarmExitDoor.lampa2ok;
        Material mat1 = GetAlarmLampMaterial(ok1);
        Material mat2 = GetAlarmLampMaterial(ok2);

        if (cachedAlarmLamp1Mr != null && cachedAlarmLamp1Mr.sharedMaterial != mat1)
            cachedAlarmLamp1Mr.sharedMaterial = mat1;
        if (cachedAlarmLamp2Mr != null && cachedAlarmLamp2Mr.sharedMaterial != mat2)
            cachedAlarmLamp2Mr.sharedMaterial = mat2;
    }

    internal static void ApplyScene()
    {
        if (appliedForScene) return;
        Scene sc = SceneManager.GetActiveScene();
        if (!sc.IsValid() || !sc.isLoaded || sc.name != "Scene") return;
        if (!EnsureLoaded()) return;

        int activeHandle = sc.handle;
        ApplyTextureRefreshes(activeHandle);
        ReplaceCandleShelvesAndPots(activeHandle);
        SealBastuAndSpiderVent(activeHandle);
        DisableAtticHidingChest(activeHandle);
        ApplyDifficultyAndTvHatchRules(activeHandle);
        InstallCellarMainDecor();
        ReplaceCellarBarrels(activeHandle);
        SpawnCitlaliClothesHanger();
        SpawnWestWallRandomSmallFrames();
        SpawnKitchenTeyvatMap();
        ReplaceAtticVentCoverWithCrate(activeHandle);
        ReplaceUnderStairsClosetShelf(activeHandle);
        RefreshDroppedPlankTextures(activeHandle);

        appliedForScene = true;
    }

    internal static void ClearScene()
    {
        appliedForScene = false;
        WestSmallFrameArtMats.Clear();
        if (hallFurniture2OrigRenderer != null)
        {
            hallFurniture2OrigRenderer.enabled = true;
            hallFurniture2OrigRenderer = null;
        }
        for (int i = 0; i < HiddenCellarBarrels.Count; i++)
            if (HiddenCellarBarrels[i] != null) HiddenCellarBarrels[i].enabled = true;
        HiddenCellarBarrels.Clear();
        for (int i = 0; i < SpawnedObjects.Count; i++)
            if (SpawnedObjects[i] != null) UnityEngine.Object.Destroy(SpawnedObjects[i]);
        SpawnedObjects.Clear();
        for (int i = 0; i < RuntimeMeshes.Count; i++)
            if (RuntimeMeshes[i] != null) UnityEngine.Object.Destroy(RuntimeMeshes[i]);
        RuntimeMeshes.Clear();
        for (int i = 0; i < OwnedMaterials.Count; i++)
            if (OwnedMaterials[i] != null) UnityEngine.Object.Destroy(OwnedMaterials[i]);
        OwnedMaterials.Clear();
        cachedCrateWoodMat = null;
        cachedPlankWoodMat = null;
        plankPrefabsPatched = false;
        alarmLampSceneHandle = int.MinValue;
        cachedAlarmExitDoor = null;
        cachedAlarmLamp1Mr = null;
        cachedAlarmLamp2Mr = null;
        nextAlarmLampPoll = 0f;
    }

    internal static void Release()
    {
        ClearScene();
        if (alarmLampRedMat != null) { UnityEngine.Object.Destroy(alarmLampRedMat); alarmLampRedMat = null; }
        if (alarmLampGreenMat != null) { UnityEngine.Object.Destroy(alarmLampGreenMat); alarmLampGreenMat = null; }
        foreach (var t in Textures.Values)
            if (t != null) UnityEngine.Object.Destroy(t);
        Textures.Clear();
        if (hallFurniture2CleanMesh != null) UnityEngine.Object.Destroy(hallFurniture2CleanMesh);
        if (mainDoorShelvesMesh != null) UnityEngine.Object.Destroy(mainDoorShelvesMesh);
        if (knockableFlowerPotMesh != null) UnityEngine.Object.Destroy(knockableFlowerPotMesh);
        if (cellarMainDecorMesh != null) UnityEngine.Object.Destroy(cellarMainDecorMesh);
        if (westernBarrelMesh != null) UnityEngine.Object.Destroy(westernBarrelMesh);
        if (citlaliHangerMesh != null) UnityEngine.Object.Destroy(citlaliHangerMesh);
        if (kitchenTeyvatMapTex != null) UnityEngine.Object.Destroy(kitchenTeyvatMapTex);
        if (citlaliHangerTextures != null)
        {
            for (int i = 0; i < citlaliHangerTextures.Length; i++)
                if (citlaliHangerTextures[i] != null) UnityEngine.Object.Destroy(citlaliHangerTextures[i]);
            citlaliHangerTextures = null;
        }
        hallFurniture2CleanMesh = mainDoorShelvesMesh = knockableFlowerPotMesh = cellarMainDecorMesh = westernBarrelMesh = citlaliHangerMesh = null;
        kitchenTeyvatMapTex = null;
        mainDoorShelvesMatNames = knockableFlowerPotMatNames = cellarMainDecorMatNames = null;
        cellarMainDecorColCenters = cellarMainDecorColSizes = null;
        loaded = false;
    }
}
