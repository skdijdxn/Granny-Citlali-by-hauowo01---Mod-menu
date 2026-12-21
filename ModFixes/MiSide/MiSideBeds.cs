using System;
using System.Collections.Generic;
using System.IO;
using BepInEx;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;

// Replaces each Granny bed (baked into FurnitureSovrum1 / FurnitureBedroom2) with a
// randomly chosen MiSide bed version plus everything lying on it (pillows, cushions...).
// The furniture meshes are rebuilt offline without the old bed triangles.
internal static class MiSideBeds
{
    private sealed class Layout { internal string Renderer; internal Vector3 Origin, L; internal float Width, Length; }
    private sealed class Part { internal string Material; internal bool IsBed; internal Vector3[] V, N; internal Vector2[] UV; internal int[] I; }
    private sealed class Version { internal int Level; internal float Width, Length; internal List<Part> Parts = new List<Part>(); }
    private sealed class Spawn { internal GameObject Object; internal Mesh Mesh; internal Renderer Original; internal Collider OriginalCollider; }

    private static readonly List<Layout> Layouts = new List<Layout>();
    private static readonly List<Version> Versions = new List<Version>();
    private static readonly Dictionary<string, Material> Materials = new Dictionary<string, Material>();
    private static readonly Dictionary<string, Mesh> FurnitureMeshCache = new Dictionary<string, Mesh>(StringComparer.Ordinal);
    private static readonly Dictionary<string, Mesh> CollisionMeshCache = new Dictionary<string, Mesh>(StringComparer.Ordinal);
    private static readonly List<Spawn> Spawns = new List<Spawn>();
    private static readonly System.Random Rng = new System.Random();
    private static UnityEngine.Object bundle;
    private static int sceneHandle = int.MinValue;
    private static bool loaded, built;
    private static bool wardrobeDoorRemoved, wardrobeTriggerRemoved;
    private static bool bathroomClosetDoorRemoved, bathroomClosetTriggerRemoved;
    private static bool foyerClosetDoorRemoved, foyerClosetTriggerRemoved;
    private static bool playerTableColliderRemoved, kitchenTableColliderRemoved, diningTableColliderRemoved;
    internal static Action<string> Log;
    private static string chosen = "";

    private static string Dir { get { return Path.Combine(Paths.PluginPath, "CitlaliMod"); } }

    private static Vector3 ReadV3(BinaryReader r) { return new Vector3(r.ReadSingle(), r.ReadSingle(), r.ReadSingle()); }

    private static void Load()
    {
        if (loaded) return;
        Layouts.Clear();
        Versions.Clear();
        using (var r = new BinaryReader(File.OpenRead(Path.Combine(Dir, "granny-beds.bin"))))
        {
            int n = r.ReadInt32();
            for (int i = 0; i < n; i++)
                Layouts.Add(new Layout { Renderer = r.ReadString(), Origin = ReadV3(r), L = ReadV3(r), Width = r.ReadSingle(), Length = r.ReadSingle() });
        }
        using (var r = CitlaliAnimExtras.OpenPayloadReader(Path.Combine(Dir, "miside-beds.bin")))
        {
            if (System.Text.Encoding.ASCII.GetString(r.ReadBytes(8)) != "MIBED001") throw new InvalidDataException("miside-beds.bin");
            int n = r.ReadInt32();
            for (int i = 0; i < n; i++)
            {
                var ver = new Version { Level = r.ReadInt32(), Width = r.ReadSingle(), Length = r.ReadSingle() };
                int parts = r.ReadInt32();
                for (int p = 0; p < parts; p++)
                {
                    var part = new Part { Material = r.ReadString(), IsBed = r.ReadByte() != 0 };
                    int vc = r.ReadInt32();
                    part.V = new Vector3[vc]; part.N = new Vector3[vc]; part.UV = new Vector2[vc];
                    for (int k = 0; k < vc; k++) part.V[k] = ReadV3(r);
                    for (int k = 0; k < vc; k++) part.N[k] = ReadV3(r);
                    for (int k = 0; k < vc; k++) part.UV[k] = new Vector2(r.ReadSingle(), r.ReadSingle());
                    int ic = r.ReadInt32(); part.I = new int[ic];
                    for (int k = 0; k < ic; k++) part.I[k] = r.ReadInt32();
                    ver.Parts.Add(part);
                }
                Versions.Add(ver);
            }
        }
        if (bundle == null) bundle = NativeAssets.Load(Path.Combine(Dir, "miside-original-beds.bundle"));
        foreach (var item in NativeAssets.All<Material>(bundle))
        {
            var mat = item.TryCast<Material>(); if (mat == null) continue;
            mat.hideFlags = HideFlags.HideAndDontSave;
            if (mat.shader != null) mat.shader.hideFlags = HideFlags.HideAndDontSave;
            foreach (var property in new[] { "_MainTex", "_EmissionMap", "_BumpMap" })
                if (mat.HasProperty(property)) { var t = mat.GetTexture(property); if (t != null) t.hideFlags = HideFlags.HideAndDontSave; }
            Materials[mat.name] = mat;
        }
        loaded = true;
        Log?.Invoke("MiSide beds ready: layouts=" + Layouts.Count + " versions=" + Versions.Count + " materials=" + Materials.Count);
    }

    internal static void Scan()
    {
        Load();
        var scene = SceneManager.GetActiveScene();
        if (scene.handle != sceneHandle) { ClearScene(); sceneHandle = scene.handle; }
        if (scene.name == "Menu" || scene.name == "SplashScreen") return;
        RemovePlayerWardrobeControls();
        if (built) { foreach (var s in Spawns) if (s.Original != null && s.Original.enabled) s.Original.enabled = false; return; }
        var furniture = new Dictionary<string, Renderer>();
        foreach (var renderer in UnityEngine.Object.FindObjectsOfType<MeshRenderer>())
            if (renderer.name == "FurnitureSovrum1" || renderer.name == "FurnitureBedroom2" ||
                renderer.name == "KitchenFurniture" || renderer.name == "HallFurniture2" || renderer.name == "Furniture")
                furniture[renderer.name] = renderer;
        if (furniture.Count < 5) return; // level geometry not loaded yet
        foreach (var pair in furniture) RebuildFurniture(pair.Key, pair.Value);
        foreach (var layout in Layouts)
        {
            var ver = Versions[Rng.Next(Versions.Count)];
            SpawnBed(layout, ver);
            chosen += (chosen.Length > 0 ? "," : "") + "L" + ver.Level;
        }
        built = true;
        Log?.Invoke("MiSide beds placed: " + chosen);
    }

    private static void RebuildFurniture(string name, Renderer original)
    {
        if (name == "KitchenFurniture" || name == "FurnitureSovrum1")
        {
            // KitchenFurniture is replaced by Mila's Kitchen; FurnitureSovrum1's remaining closet shelves/coat-rod
            // inside the secret walkthrough-wardrobe passage are removed completely (keeping the 3 cardboard boxes).
            original.enabled = false;
            var origCol = original.GetComponent<MeshCollider>();
            if (origCol != null) origCol.enabled = false;
            Spawns.Add(new Spawn { Original = original, OriginalCollider = origCol });
            Log?.Invoke("Disabled original " + name + " renderer & MeshCollider.");
            return;
        }
        if (!FurnitureMeshCache.TryGetValue(name, out var mesh) || mesh == null)
        {
            string path = Path.Combine(Dir, "granny-furniture-" + name + ".bin");
            Vector3[] v, n; Vector2[] uv; int[][] subs;
            using (var r = new BinaryReader(File.OpenRead(path)))
            {
                if (System.Text.Encoding.ASCII.GetString(r.ReadBytes(8)) != "MIFUR001") throw new InvalidDataException(path);
                int count = r.ReadInt32(), subCount = r.ReadInt32(), hasTan = r.ReadInt32();
                v = MiSideEnvironment.ReadVector3Array(r, count);
                n = MiSideEnvironment.ReadVector3Array(r, count);
                uv = MiSideEnvironment.ReadVector2Array(r, count);
                if (hasTan != 0) r.BaseStream.Seek((long)count * 16L, SeekOrigin.Current);
                subs = new int[subCount][];
                for (int s = 0; s < subCount; s++) { int c = r.ReadInt32(); subs[s] = MiSideEnvironment.ReadIntArray(r, c); }
            }
            mesh = new Mesh { name = "MiSide furniture without bed " + name, indexFormat = IndexFormat.UInt32, hideFlags = HideFlags.HideAndDontSave };
            mesh.vertices = v; mesh.normals = n; mesh.uv = uv;
            mesh.subMeshCount = subs.Length;
            for (int s = 0; s < subs.Length; s++) mesh.SetTriangles(subs[s], s);
            mesh.RecalculateBounds();
            FurnitureMeshCache[name] = mesh;
        }
        var go = new GameObject("MiSide_Furniture_" + name) { layer = original.gameObject.layer };
        go.AddComponent<MeshFilter>().sharedMesh = mesh;
        var mr = go.AddComponent<MeshRenderer>();
        mr.sharedMaterials = original.sharedMaterials;
        mr.shadowCastingMode = original.shadowCastingMode; mr.receiveShadows = original.receiveShadows;
        original.enabled = false;
        // Cached mesh lives in FurnitureMeshCache until Release(); do NOT destroy in ClearScene()!
        Spawns.Add(new Spawn { Object = go, Mesh = null, Original = original });
        if (name == "FurnitureBedroom2")
            ReplaceFurnitureCollision(original, "granny-player-bedroom-collision.bin", "MiSide_PlayerBedroomCollision");
        else if (name == "FurnitureSovrum1")
            ReplaceFurnitureCollision(original, "granny-sovrum1-collision.bin", "MiSide_Sovrum1Collision");
        else if (name == "KitchenFurniture")
            ReplaceFurnitureCollision(original, "granny-kitchen-collision.bin", "MiSide_KitchenCollision");
        else if (name == "Furniture")
            ReplaceFurnitureCollision(original, "granny-living-dining-collision.bin", "MiSide_LivingDiningCollision");
        else if (name == "HallFurniture2")
            ReplaceFurnitureCollision(original, "granny-hallfurniture2-collision.bin", "MiSide_HallFurniture2Collision");
    }

    private static void RemovePlayerWardrobeControls()
    {
        if (!wardrobeDoorRemoved)
        {
            var doorParent = GameObject.Find("All doors/GarderobDoorParent");
            if (doorParent != null)
            {
                doorParent.SetActive(false);
                wardrobeDoorRemoved = true;
                Log?.Invoke("Removed player-room wardrobe door, door collider, opening controls and navigation obstacle.");
            }
        }
        if (!bathroomClosetDoorRemoved)
        {
            var bathDoor = GameObject.Find("All doors/GarderobDoorParent (1)");
            if (bathDoor != null)
            {
                bathDoor.SetActive(false);
                bathroomClosetDoorRemoved = true;
                Log?.Invoke("Removed bathroom hiding closet door, collider, opening controls and navigation obstacle.");
            }
        }
        if (!foyerClosetDoorRemoved)
        {
            var foyerDoor = GameObject.Find("All doors/GarderobDoorParent (2)");
            if (foyerDoor != null)
            {
                foyerDoor.SetActive(false);
                foyerClosetDoorRemoved = true;
                Log?.Invoke("Removed Main Front Door foyer hiding wardrobe door, collider, opening controls and navigation obstacle.");
            }
        }
        if (wardrobeTriggerRemoved && bathroomClosetTriggerRemoved && foyerClosetTriggerRemoved &&
            playerTableColliderRemoved && kitchenTableColliderRemoved && diningTableColliderRemoved) return;
        Vector3 triggerPosition = new Vector3(2.91f, 20.696f, -12.059f);
        Vector3 bathTriggerPosition = new Vector3(18.83f, 20.70f, 1.65f);
        Vector3 foyerTriggerPosition = new Vector3(-3.80f, 13.81f, 2.69f);
        Vector3 tableColliderPosition = new Vector3(9.66f, 22.38f, -3.19f);
        foreach (var collider in UnityEngine.Object.FindObjectsOfType<Collider>())
        {
            if (!playerTableColliderRemoved && !collider.isTrigger && collider.name == "TableCollider" &&
                Vector3.Distance(collider.transform.position, tableColliderPosition) <= 0.35f)
            {
                collider.enabled = false;
                playerTableColliderRemoved = true;
                Log?.Invoke("Disabled old player-bedroom TableCollider hitbox.");
                continue;
            }
            if (!kitchenTableColliderRemoved && !collider.isTrigger && collider.name == "TableCollider (2)")
            {
                collider.enabled = false;
                kitchenTableColliderRemoved = true;
                Log?.Invoke("Disabled old kitchen TableCollider (2) hitbox (replaced by tight MiSide kitchen table colliders).");
                continue;
            }
            if (!diningTableColliderRemoved && !collider.isTrigger && collider.name == "TableCollider (3)")
            {
                collider.enabled = false;
                diningTableColliderRemoved = true;
                Log?.Invoke("Disabled old backyard dining TableCollider (3) hitbox (replaced by tight MiSide dining table colliders).");
                continue;
            }
            if (!collider.isTrigger || collider.name != "HideTrigger") continue;
            if (!wardrobeTriggerRemoved && Vector3.Distance(collider.transform.position, triggerPosition) <= 0.15f)
            {
                collider.gameObject.SetActive(false);
                wardrobeTriggerRemoved = true;
                Log?.Invoke("Removed hiding trigger from the deleted player-room wardrobe.");
            }
            else if (!bathroomClosetTriggerRemoved && Vector3.Distance(collider.transform.position, bathTriggerPosition) <= 0.20f)
            {
                collider.gameObject.SetActive(false);
                bathroomClosetTriggerRemoved = true;
                Log?.Invoke("Removed hiding trigger from the deleted bathroom closet.");
            }
            else if (!foyerClosetTriggerRemoved && Vector3.Distance(collider.transform.position, foyerTriggerPosition) <= 0.35f)
            {
                collider.gameObject.SetActive(false);
                foyerClosetTriggerRemoved = true;
                Log?.Invoke("Removed hiding trigger from the deleted Main Front Door foyer wardrobe.");
            }
        }
    }

    private static void ReplaceFurnitureCollision(Renderer original, string fileName, string goName)
    {
        var originalCollider = original.GetComponent<MeshCollider>();
        if (originalCollider == null) return;
        Mesh mesh;
        if (!CollisionMeshCache.TryGetValue(fileName, out mesh))
        {
            string path = Path.Combine(Dir, fileName);
            if (!File.Exists(path)) return;
            Vector3[] vertices;
            int[] indices;
            using (var r = new BinaryReader(File.OpenRead(path)))
            {
                if (System.Text.Encoding.ASCII.GetString(r.ReadBytes(8)) != "MIPCOL01") throw new InvalidDataException(path);
                int vertexCount = r.ReadInt32(), indexCount = r.ReadInt32();
                vertices = MiSideEnvironment.ReadVector3Array(r, vertexCount);
                indices = MiSideEnvironment.ReadIntArray(r, indexCount);
            }
            if (indices.Length == 0)
            {
                CollisionMeshCache[fileName] = null;
                mesh = null;
            }
            else
            {
                mesh = new Mesh { name = goName + "_Mesh", indexFormat = IndexFormat.UInt32, hideFlags = HideFlags.HideAndDontSave };
                mesh.vertices = vertices;
                mesh.triangles = indices;
                mesh.RecalculateBounds();
                CollisionMeshCache[fileName] = mesh;
            }
        }
        if (mesh == null)
        {
            originalCollider.enabled = false;
            Spawns.Add(new Spawn { OriginalCollider = originalCollider });
            Log?.Invoke("Disabled original MeshCollider on " + original.name + " (all old furniture removed).");
            return;
        }
        var collisionObject = new GameObject(goName) { layer = original.gameObject.layer };
        var collider = collisionObject.AddComponent<MeshCollider>();
        collider.sharedMesh = mesh;
        originalCollider.enabled = false;
        // Cached collision mesh lives in CollisionMeshCache until Release(); do NOT destroy in ClearScene()!
        Spawns.Add(new Spawn { Object = collisionObject, Mesh = null, OriginalCollider = originalCollider });
        Log?.Invoke("Replaced MeshCollider on " + original.name + " -> " + fileName + " (cached).");
    }

    private static void SpawnBed(Layout layout, Version ver)
    {
        Vector3 up = Vector3.up, z = layout.L.normalized, x = Vector3.Cross(up, z);
        float sw = layout.Width / ver.Width, sl = layout.Length / ver.Length;
        var go = new GameObject("MiSide_Bed_L" + ver.Level);
        var allV = new List<Vector3>(); var allN = new List<Vector3>(); var allUV = new List<Vector2>();
        var perMat = new Dictionary<string, List<int>>(); var order = new List<string>();
        bool isPracticeSleepBed = layout.Origin.x > -12f && layout.Origin.x < -4f && layout.Origin.z < -5f;
        // Every bed: length x0.7, width x1.1, height x1.5 (bed frame only; props keep their size).
        float fw = PracticeBedWidthScale, fh = PracticeBedHeightScale, fl = PracticeBedLengthScale;
        // Wall planes (headboard wall, side wall) of each bedroom corner.
        Vector3 headWall, sideWall;
        if (isPracticeSleepBed) { z = -z; x = Vector3.Cross(up, z); headWall = new Vector3(-0.843f, 0, 0); sideWall = new Vector3(0, 0, -12.632f); }
        else if (layout.Origin.x < -12f) { headWall = new Vector3(0, 0, 6.363f); sideWall = new Vector3(-20.722f, 0, 0); }
        else { headWall = new Vector3(0, 0, -1.818f); sideWall = new Vector3(19.581f, 0, 0); }
        const float gap = 0.44f; // about half a wine bottle
        float halfW = layout.Width * fw * 0.5f;
        Vector3 origin = z * (Vector3.Dot(headWall, z) + gap) + x * (Vector3.Dot(sideWall, x) + gap + halfW) + up * layout.Origin.y;
        if (isPracticeSleepBed)
        {
            PracticeBedCenter = origin + z * (layout.Length * fl * 0.5f);
            PracticeBedV.Clear(); PracticeBedI.Clear();
        }
        foreach (var part in ver.Parts)
        {
            if (isPracticeSleepBed && !part.IsBed &&
                (part.Material.IndexOf("Pillow", StringComparison.OrdinalIgnoreCase) >= 0 ||
                 part.Material.IndexOf("Books", StringComparison.OrdinalIgnoreCase) >= 0))
                continue;
            int baseIndex = allV.Count;
            Vector3 centroid = Vector3.zero; float minY = float.MaxValue;
            foreach (var p in part.V) { centroid += p; if (p.y < minY) minY = p.y; }
            centroid /= Mathf.Max(1, part.V.Length);
            for (int i = 0; i < part.V.Length; i++)
            {
                Vector3 p = part.V[i], q;
                if (part.IsBed) q = new Vector3(p.x * sw * fw, p.y * sw * fh, p.z * sl * fl);
                else
                {
                    // Props keep their own shape; only their anchor rides on the scaled bed surface.
                    float cz = Mathf.Min(centroid.z * sl * fl, layout.Length * fl - .15f);
                    q = new Vector3(centroid.x * sw * fw, minY * sw * fh + (centroid.y - minY) * sw, cz) + (p - centroid) * sw;
                }
                allV.Add(origin + x * q.x + up * q.y + z * q.z);
                Vector3 nn = part.N[i];
                if (part.IsBed) nn = new Vector3(nn.x / fw, nn.y / fh, nn.z / fl).normalized;
                allN.Add((x * nn.x + up * nn.y + z * nn.z).normalized);
                allUV.Add(part.UV[i]);
            }
            if (!perMat.TryGetValue(part.Material, out var list)) { list = new List<int>(); perMat[part.Material] = list; order.Add(part.Material); }
            foreach (int idx in part.I) list.Add(baseIndex + idx);
            if (isPracticeSleepBed && part.IsBed)
            {
                int pb = PracticeBedV.Count;
                for (int i = 0; i < part.V.Length; i++) PracticeBedV.Add(allV[baseIndex + i]);
                foreach (int idx in part.I) PracticeBedI.Add(pb + idx);
            }
        }
        var mats = new Material[order.Count];
        var subTris = new int[order.Count][];
        for (int s = 0; s < order.Count; s++)
        {
            subTris[s] = perMat[order[s]].ToArray();
            Materials.TryGetValue(order[s], out mats[s]);
        }
        var mesh = MiSideEnvironment.BuildDoubleSidedMesh("MiSide bed L" + ver.Level, allV.ToArray(), allN.ToArray(), allUV.ToArray(), subTris);
        go.AddComponent<MeshFilter>().sharedMesh = mesh;
        var mr = go.AddComponent<MeshRenderer>();
        mr.sharedMaterials = mats; mr.shadowCastingMode = ShadowCastingMode.On; mr.receiveShadows = true;

        // Add tight, accurate BoxColliders matching this MiSide bed's exact spawned mattress+frame & headboard!
        Vector3 bMin = new Vector3(float.MaxValue, float.MaxValue, float.MaxValue);
        Vector3 bMax = new Vector3(float.MinValue, float.MinValue, float.MinValue);
        float bedLen = layout.Length * fl;
        float mattressTopY = float.MinValue;
        bool hasBedVerts = false;
        int cursor = 0;
        foreach (var part in ver.Parts)
        {
            if (isPracticeSleepBed && !part.IsBed &&
                (part.Material.IndexOf("Pillow", StringComparison.OrdinalIgnoreCase) >= 0 ||
                 part.Material.IndexOf("Books", StringComparison.OrdinalIgnoreCase) >= 0))
                continue;
            int pc = part.V.Length;
            if (part.IsBed)
            {
                for (int i = 0; i < pc; i++)
                {
                    Vector3 wp = allV[cursor + i];
                    if (wp.x < bMin.x) bMin.x = wp.x; if (wp.x > bMax.x) bMax.x = wp.x;
                    if (wp.y < bMin.y) bMin.y = wp.y; if (wp.y > bMax.y) bMax.y = wp.y;
                    if (wp.z < bMin.z) bMin.z = wp.z; if (wp.z > bMax.z) bMax.z = wp.z;
                    float alongBed = Vector3.Dot(wp - origin, z);
                    if (alongBed > bedLen * 0.30f && wp.y > mattressTopY)
                        mattressTopY = wp.y;
                    hasBedVerts = true;
                }
            }
            cursor += pc;
        }
        if (hasBedVerts)
        {
            if (mattressTopY <= bMin.y + 0.1f) mattressTopY = bMin.y + (bMax.y - bMin.y) * 0.55f;
            // 1. Mattress + bedframe collider (exact full footprint from floor to mattress surface)
            var frameColGo = new GameObject("BedFrameCollider");
            frameColGo.transform.SetParent(go.transform, false);
            var fbc = frameColGo.AddComponent<BoxCollider>();
            Vector3 fMin = new Vector3(bMin.x, bMin.y, bMin.z);
            Vector3 fMax = new Vector3(bMax.x, mattressTopY, bMax.z);
            fbc.center = (fMin + fMax) * 0.5f;
            fbc.size = new Vector3(Mathf.Max(0.2f, fMax.x - fMin.x), Mathf.Max(0.2f, fMax.y - fMin.y), Mathf.Max(0.2f, fMax.z - fMin.z));
            MiSideEnvironment.TryAddFurnitureNavObstacle(frameColGo, fbc.center, fbc.size, extendToFloor: true);

            // 2. Headboard collider (only the upper headboard slab above mattressTopY)
            if (bMax.y > mattressTopY + 0.15f)
            {
                Vector3 hbCenter = origin + z * 0.22f + x * 0f;
                float hbMinX = bMin.x, hbMaxX = bMax.x, hbMinZ = bMin.z, hbMaxZ = bMax.z;
                if (Mathf.Abs(z.x) > 0.5f)
                {
                    if (z.x > 0f) hbMaxX = bMin.x + 0.45f;
                    else hbMinX = bMax.x - 0.45f;
                }
                else
                {
                    if (z.z > 0f) hbMaxZ = bMin.z + 0.45f;
                    else hbMinZ = bMax.z - 0.45f;
                }
                var hbColGo = new GameObject("BedHeadboardCollider");
                hbColGo.transform.SetParent(go.transform, false);
                var hbc = hbColGo.AddComponent<BoxCollider>();
                Vector3 hMin = new Vector3(hbMinX, mattressTopY, hbMinZ);
                Vector3 hMax = new Vector3(hbMaxX, bMax.y, hbMaxZ);
                hbc.center = (hMin + hMax) * 0.5f;
                hbc.size = new Vector3(Mathf.Max(0.15f, hMax.x - hMin.x), Mathf.Max(0.15f, hMax.y - hMin.y), Mathf.Max(0.15f, hMax.z - hMin.z));
            }
        }
        Spawns.Add(new Spawn { Object = go, Mesh = mesh });
    }

    internal const float PracticeBedLengthScale = 0.7f, PracticeBedWidthScale = 1.1f, PracticeBedHeightScale = 1.5f;
    internal static Vector3 PracticeBedCenter;
    private static readonly List<Vector3> PracticeBedV = new List<Vector3>();
    private static readonly List<int> PracticeBedI = new List<int>();

    // Highest mattress surface directly below/above (x,z) of the practice-mode bed (world space), or false if the bed is not built.
    internal static bool TryGetPracticeBedTop(float x, float zPos, out float y)
    {
        y = float.MinValue;
        bool hit = false;
        for (int t = 0; t + 2 < PracticeBedI.Count; t += 3)
        {
            Vector3 a = PracticeBedV[PracticeBedI[t]], b = PracticeBedV[PracticeBedI[t + 1]], c = PracticeBedV[PracticeBedI[t + 2]];
            float d = (b.z - c.z) * (a.x - c.x) + (c.x - b.x) * (a.z - c.z);
            if (Mathf.Abs(d) < 1e-9f) continue;
            float u = ((b.z - c.z) * (x - c.x) + (c.x - b.x) * (zPos - c.z)) / d;
            float v = ((c.z - a.z) * (x - c.x) + (a.x - c.x) * (zPos - c.z)) / d;
            float w = 1f - u - v;
            if (u < 0f || v < 0f || w < 0f) continue;
            float h = u * a.y + v * b.y + w * c.y;
            if (h > y) { y = h; hit = true; }
        }
        return hit;
    }

    private static void ClearScene()
    {
        PracticeBedV.Clear(); PracticeBedI.Clear(); PracticeBedCenter = Vector3.zero;
        foreach (var s in Spawns)
        {
            if (s.Original != null) s.Original.enabled = true;
            if (s.OriginalCollider != null) s.OriginalCollider.enabled = true;
            if (s.Object != null) UnityEngine.Object.Destroy(s.Object);
            if (s.Mesh != null) UnityEngine.Object.Destroy(s.Mesh);
        }
        Spawns.Clear(); built = false; chosen = "";
        wardrobeDoorRemoved = wardrobeTriggerRemoved = false;
        bathroomClosetDoorRemoved = bathroomClosetTriggerRemoved = false;
        foyerClosetDoorRemoved = foyerClosetTriggerRemoved = false;
        playerTableColliderRemoved = kitchenTableColliderRemoved = diningTableColliderRemoved = false;
    }

    internal static string Report() { return "MiSideBeds=" + Spawns.Count + "[" + chosen + "]"; }

    internal static void Release()
    {
        ClearScene(); Materials.Clear(); loaded = false; sceneHandle = int.MinValue;
        foreach (var m in FurnitureMeshCache.Values) if (m != null) UnityEngine.Object.Destroy(m);
        FurnitureMeshCache.Clear();
        foreach (var m in CollisionMeshCache.Values) if (m != null) UnityEngine.Object.Destroy(m);
        CollisionMeshCache.Clear();
        Layouts.Clear(); Versions.Clear();
        if (bundle != null) AssetBundle.Unload_Injected(bundle.m_CachedPtr, false);
        bundle = null;
    }
}
