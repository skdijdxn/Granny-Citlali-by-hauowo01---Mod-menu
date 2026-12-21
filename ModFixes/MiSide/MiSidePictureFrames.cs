using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using BepInEx;
using UnityEngine;
using UnityEngine.SceneManagement;

// Replaces ONLY the picture frame border texture on Granny's wall paintings using
// MiSide's native frame styles while restoring full mip-0 crispness to every inner painting
// (immune to Unity Low/Medium QualitySettings.globalTextureMipmapLimit):
//   - Upstairs bedrooms (3 bedrooms): MiSide BedroomPictures Mila frame (Image 4)
//   - All other rooms (hall, kitchen, TV room, stairs, old house, puzzle frame): MiSide LIvingRoomPictures Mila wood frame (Image 3)
internal static class MiSidePictureFrames
{
    private struct AtlasSlotDef
    {
        internal int X, Y, W, H, RotDeg;
        internal byte R, G, B;
    }

    private sealed class EmojiAtlasDef
    {
        internal string MatName;
        internal byte[] BaseRgba; // Top-down RGBA (AtlasSize x AtlasSize)
        internal AtlasSlotDef[] Slots;
    }

    private static readonly Dictionary<string, Mesh> SplitMeshes = new Dictionary<string, Mesh>(StringComparer.Ordinal);
    private static readonly Dictionary<string, Texture2D> InnerTextures = new Dictionary<string, Texture2D>(StringComparer.Ordinal);
    private static readonly Dictionary<string, Material> InnerMaterials = new Dictionary<string, Material>(StringComparer.Ordinal);
    private static readonly HashSet<int> AppliedIds = new HashSet<int>();
    private static Texture2D bedroomTex, woodTex, featherTex, grannyPaintingTex;
    private static Material bedroomMat, woodMat, featherInnerMat, grannyPaintingInnerMat;
    private static bool loaded;
    private static int sceneHandle = int.MinValue;
    private static int sceneScanPasses;
    internal static Action<string> Log;

    // Offline Citlali Genshin emoji pack (MICEMO01) for randomizing ALL small picture frames each run
    private static bool emojiPackAttempted;
    private static int emojiSize;
    private static byte[][] emojiImages; // Top-down RGBA (emojiSize x emojiSize)
    private static int emojiAtlasSize;
    private static EmojiAtlasDef[] emojiAtlases;
    private static int emojiRandomizedSceneHandle = int.MinValue;
    private static readonly List<Texture2D> DynamicEmojiTextures = new List<Texture2D>();

    private static unsafe Texture2D ReadTexture(BinaryReader reader, string name, TextureWrapMode wrapMode)
    {
        int width = reader.ReadInt32();
        int height = reader.ReadInt32();
        int byteCount = reader.ReadInt32();
        byte[] raw = reader.ReadBytes(byteCount);
        if (raw.Length != byteCount) throw new EndOfStreamException("Truncated picture frame texture " + name);
        var tex = new Texture2D(width, height, TextureFormat.RGBA32, false)
        {
            name = name,
            wrapMode = wrapMode,
            filterMode = FilterMode.Bilinear,
            anisoLevel = 8,
            hideFlags = HideFlags.HideAndDontSave
        };
        fixed (byte* ptr = raw)
            tex.LoadRawTextureData((IntPtr)ptr, raw.Length);
        tex.Apply(false, false);
        return tex;
    }

    private static Material CreateDrawWorldMaterial(Material template, Texture2D tex, string name)
    {
        var mat = new Material(template)
        {
            name = name,
            hideFlags = HideFlags.HideAndDontSave
        };
        mat.SetTexture("_MainTex", tex);
        mat.SetTextureScale("_MainTex", Vector2.one);
        mat.SetTextureOffset("_MainTex", Vector2.zero);
        mat.SetColor("_Color", Color.white);
        if (mat.HasProperty("_EmissionMap")) mat.SetTexture("_EmissionMap", null);
        if (mat.HasProperty("_EmissionColor")) mat.SetColor("_EmissionColor", Color.black);
        if (mat.HasProperty("_Emission")) mat.SetFloat("_Emission", 0f);
        mat.DisableKeyword("_EMISSION");
        if (mat.HasProperty("_Metallic")) mat.SetFloat("_Metallic", 0f);
        if (mat.HasProperty("_Glossiness")) mat.SetFloat("_Glossiness", 0f);
        return mat;
    }

    private static bool EnsureLoaded()
    {
        if (loaded) return true;
        var template = MiSideEnvironment.DrawWorldTemplate;
        if (template == null) return false;
        string path = Path.Combine(Paths.PluginPath, "CitlaliMod", "miside-picture-frames.bin");
        if (!File.Exists(path))
        {
            Log?.Invoke("Missing picture frame payload: " + path);
            return false;
        }
        using (var reader = CitlaliAnimExtras.OpenPayloadReader(path))
        {
            if (Encoding.ASCII.GetString(reader.ReadBytes(8)) != "MIFRM002")
                throw new InvalidDataException("miside-picture-frames.bin header mismatch");
            bedroomTex = ReadTexture(reader, "MiSide_PictureFrame_BedroomTex", TextureWrapMode.Repeat);
            woodTex = ReadTexture(reader, "MiSide_PictureFrame_WoodTex", TextureWrapMode.Repeat);
            featherTex = ReadTexture(reader, "MiSide_PictureInner_FeatherTex", TextureWrapMode.Clamp);
            grannyPaintingTex = ReadTexture(reader, "MiSide_PictureInner_GrannyPaintingTex", TextureWrapMode.Clamp);
            int meshCount = reader.ReadInt32();
            for (int i = 0; i < meshCount; i++)
            {
                int nameLen = reader.ReadInt32();
                string objName = Encoding.UTF8.GetString(reader.ReadBytes(nameLen));
                Texture2D innerTex = ReadTexture(reader, "MiSide_PictureInnerTex_" + objName, TextureWrapMode.Clamp);
                InnerTextures[objName] = innerTex;
                InnerMaterials[objName] = CreateDrawWorldMaterial(template, innerTex, "MiSide_PictureInner_" + objName);
                SplitMeshes[objName] = MiSideEnvironment.ReadBinMesh(reader, "MiSide_SplitFrame_" + objName);
            }
        }
        bedroomMat = CreateDrawWorldMaterial(template, bedroomTex, "MiSide_PictureFrame_Bedroom");
        woodMat = CreateDrawWorldMaterial(template, woodTex, "MiSide_PictureFrame_Wood");
        featherInnerMat = CreateDrawWorldMaterial(template, featherTex, "MiSide_PictureInner_TavlaSR3");
        grannyPaintingInnerMat = CreateDrawWorldMaterial(template, grannyPaintingTex, "MiSide_PictureInner_GrannyPainting");
        loaded = true;
        Log?.Invoke("Loaded MiSide picture frames + " + (InnerMaterials.Count + 2) + " full-res mip0 inner painting textures.");
        return true;
    }

    private static bool IsInBedroom(Vector3 pos)
    {
        return pos.y >= 19.8f && pos.y < 27.2f && (pos.x < -7.36f || pos.z < -1.67f) && pos.z >= -12.90f;
    }

    private static bool UsesGrannyPainting(Material mat)
    {
        if (mat == null || mat == grannyPaintingInnerMat) return false;
        if (mat.name != null && mat.name.IndexOf("GrannyPainting", StringComparison.OrdinalIgnoreCase) >= 0) return true;
        if (mat.HasProperty("_MainTex"))
        {
            var tex = mat.GetTexture("_MainTex");
            if (tex != null && string.Equals(tex.name, "GrannyPainting", StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    private static void EnsureEmojiPackLoaded()
    {
        if (emojiPackAttempted) return;
        string path = Path.Combine(Paths.PluginPath, "CitlaliMod", "miside-citlali-emojis.bin");
        if (!File.Exists(path)) { emojiPackAttempted = true; return; }
        // Wait until CitlaliAnimExtras.MModelOpen is initialized before locking emojiPackAttempted!
        if (CitlaliAnimExtras.MModelOpen == null) return;
        emojiPackAttempted = true;
        try
        {
            using (var r = (BinaryReader)CitlaliAnimExtras.MModelOpen.Invoke(null, new object[] { path }))
            {
                if (Encoding.ASCII.GetString(r.ReadBytes(8)) != "MICEMO01")
                    throw new InvalidDataException("miside-citlali-emojis.bin magic mismatch");
                int ec = r.ReadInt32();
                emojiSize = r.ReadInt32();
                emojiImages = new byte[ec][];
                int eBytes = emojiSize * emojiSize * 4;
                for (int i = 0; i < ec; i++)
                {
                    int nLen = r.ReadInt32();
                    r.ReadBytes(nLen);
                    emojiImages[i] = r.ReadBytes(eBytes);
                }

                int ac = r.ReadInt32();
                emojiAtlasSize = r.ReadInt32();
                emojiAtlases = new EmojiAtlasDef[ac];
                int aBytes = emojiAtlasSize * emojiAtlasSize * 4;
                for (int i = 0; i < ac; i++)
                {
                    int nLen = r.ReadInt32();
                    string mName = Encoding.UTF8.GetString(r.ReadBytes(nLen));
                    byte[] baseRgba = r.ReadBytes(aBytes);
                    int sc = r.ReadInt32();
                    var slots = new AtlasSlotDef[sc];
                    for (int s = 0; s < sc; s++)
                    {
                        slots[s] = new AtlasSlotDef
                        {
                            X = r.ReadInt32(),
                            Y = r.ReadInt32(),
                            W = r.ReadInt32(),
                            H = r.ReadInt32(),
                            RotDeg = r.ReadInt32(),
                            R = (byte)r.ReadInt32(),
                            G = (byte)r.ReadInt32(),
                            B = (byte)r.ReadInt32()
                        };
                    }
                    emojiAtlases[i] = new EmojiAtlasDef { MatName = mName, BaseRgba = baseRgba, Slots = slots };
                }
            }
            Log?.Invoke("Loaded offline Citlali Genshin emoji pack (" + emojiImages.Length + " emojis, " + emojiAtlases.Length + " small-frame atlases).");
        }
        catch (Exception ex)
        {
            emojiImages = null;
            emojiAtlases = null;
            Log?.Invoke("Failed loading miside-citlali-emojis.bin: " + ex.Message);
        }
    }

    private static void DestroyDynamicEmojiTextures()
    {
        for (int i = 0; i < DynamicEmojiTextures.Count; i++)
            if (DynamicEmojiTextures[i] != null) UnityEngine.Object.Destroy(DynamicEmojiTextures[i]);
        DynamicEmojiTextures.Clear();
    }

    internal static unsafe Texture2D CreateRandomCitlaliEmojiTexture(string texName, HashSet<int> usedIndices)
    {
        EnsureEmojiPackLoaded();
        if (emojiImages == null || emojiImages.Length == 0 || emojiSize <= 0) return null;
        int n = emojiImages.Length;
        int pick = UnityEngine.Random.Range(0, n);
        if (usedIndices != null && usedIndices.Count < n)
        {
            for (int tries = 0; tries < 24 && usedIndices.Contains(pick); tries++)
                pick = UnityEngine.Random.Range(0, n);
            usedIndices.Add(pick);
        }
        byte[] src = emojiImages[pick]; // top-down RGBA (emojiSize x emojiSize)
        int sz = emojiSize;
        byte[] dst = new byte[sz * sz * 4]; // bottom-up RGBA on crisp pastel card background
        const byte bgR = 246, bgG = 234, bgB = 255;
        for (int y = 0; y < sz; y++)
        {
            int srcRow = (sz - 1 - y) * sz * 4;
            int dstRow = y * sz * 4;
            for (int x = 0; x < sz; x++)
            {
                int so = srcRow + x * 4;
                int d_o = dstRow + x * 4;
                float a = src[so + 3] * (1f / 255f);
                float ia = 1f - a;
                dst[d_o + 0] = (byte)Mathf.Clamp(src[so + 0] * a + bgR * ia, 0f, 255f);
                dst[d_o + 1] = (byte)Mathf.Clamp(src[so + 1] * a + bgG * ia, 0f, 255f);
                dst[d_o + 2] = (byte)Mathf.Clamp(src[so + 2] * a + bgB * ia, 0f, 255f);
                dst[d_o + 3] = 255;
            }
        }
        var tex = new Texture2D(sz, sz, TextureFormat.RGBA32, false)
        {
            name = texName,
            wrapMode = TextureWrapMode.Clamp,
            filterMode = FilterMode.Bilinear,
            anisoLevel = 8,
            hideFlags = HideFlags.HideAndDontSave
        };
        fixed (byte* ptr = dst)
            tex.LoadRawTextureData((IntPtr)ptr, dst.Length);
        tex.Apply(false, false);
        DynamicEmojiTextures.Add(tex);
        return tex;
    }

    private static void BlitRotatedEmojiTopDown(byte[] dst, int dstW, int dstH, AtlasSlotDef slot, byte[] emoji, int emSz)
    {
        int x0 = Mathf.Clamp(slot.X, 0, dstW - 1);
        int y0 = Mathf.Clamp(slot.Y, 0, dstH - 1);
        int x1 = Mathf.Clamp(slot.X + slot.W, x0 + 1, dstW);
        int y1 = Mathf.Clamp(slot.Y + slot.H, y0 + 1, dstH);
        int rw = x1 - x0;
        int rh = y1 - y0;

        // Fill clean soft pastel card backdrop inside slot
        for (int py = y0; py < y1; py++)
        {
            int rowOff = py * dstW * 4;
            for (int px = x0; px < x1; px++)
            {
                int o = rowOff + px * 4;
                dst[o] = slot.R;
                dst[o + 1] = slot.G;
                dst[o + 2] = slot.B;
                dst[o + 3] = 255;
            }
        }

        // Fit 1:1 square emoji centered inside slot with subtle 4% margin
        int side = Math.Max(4, (int)(Math.Min(rw, rh) * 0.94f));
        int ox = x0 + (rw - side) / 2;
        int oy = y0 + (rh - side) / 2;
        float invSide = 1.0f / Math.Max(1, side - 1);

        for (int dy = 0; dy < side; dy++)
        {
            int py = oy + dy;
            if (py < 0 || py >= dstH) continue;
            float ny = dy * invSide;
            int rowOff = py * dstW * 4;
            for (int dx = 0; dx < side; dx++)
            {
                int px = ox + dx;
                if (px < 0 || px >= dstW) continue;
                float nx = dx * invSide;

                float u, v;
                if (slot.RotDeg == 90) { u = 1.0f - ny; v = nx; }
                else if (slot.RotDeg == -90) { u = ny; v = 1.0f - nx; }
                else if (slot.RotDeg == 180) { u = 1.0f - nx; v = 1.0f - ny; }
                else if (slot.RotDeg == 360) { u = 1.0f - nx; v = ny; }
                else { u = nx; v = ny; }

                float fx = Mathf.Clamp(u * (emSz - 1), 0f, emSz - 1.001f);
                float fy = Mathf.Clamp(v * (emSz - 1), 0f, emSz - 1.001f);
                int ix0 = (int)fx, iy0 = (int)fy;
                int ix1 = Math.Min(ix0 + 1, emSz - 1), iy1 = Math.Min(iy0 + 1, emSz - 1);
                float tx = fx - ix0, ty = fy - iy0;

                int i00 = (iy0 * emSz + ix0) * 4;
                int i10 = (iy0 * emSz + ix1) * 4;
                int i01 = (iy1 * emSz + ix0) * 4;
                int i11 = (iy1 * emSz + ix1) * 4;

                float w00 = (1f - tx) * (1f - ty);
                float w10 = tx * (1f - ty);
                float w01 = (1f - tx) * ty;
                float w11 = tx * ty;

                float sa = (emoji[i00 + 3] * w00 + emoji[i10 + 3] * w10 + emoji[i01 + 3] * w01 + emoji[i11 + 3] * w11) * (1f / 255f);
                if (sa <= 0.01f) continue;

                float sr = emoji[i00] * w00 + emoji[i10] * w10 + emoji[i01] * w01 + emoji[i11] * w11;
                float sg = emoji[i00 + 1] * w00 + emoji[i10 + 1] * w10 + emoji[i01 + 1] * w01 + emoji[i11 + 1] * w11;
                float sb = emoji[i00 + 2] * w00 + emoji[i10 + 2] * w10 + emoji[i01 + 2] * w01 + emoji[i11 + 2] * w11;

                int o = rowOff + px * 4;
                float invA = 1f - sa;
                dst[o] = (byte)Mathf.Clamp(sr * sa + dst[o] * invA, 0f, 255f);
                dst[o + 1] = (byte)Mathf.Clamp(sg * sa + dst[o + 1] * invA, 0f, 255f);
                dst[o + 2] = (byte)Mathf.Clamp(sb * sa + dst[o + 2] * invA, 0f, 255f);
                dst[o + 3] = 255;
            }
        }
    }

    private static byte[] Upscale2xTopDown(byte[] src, int sw, int sh)
    {
        int dw = sw * 2;
        int dh = sh * 2;
        var dst = new byte[dw * dh * 4];
        int dwBytes = dw * 4;
        for (int sy = 0; sy < sh; sy++)
        {
            int srcRow = sy * sw * 4;
            int dstRow0 = (sy * 2) * dwBytes;
            int dstRow1 = dstRow0 + dwBytes;
            for (int sx = 0; sx < sw; sx++)
            {
                int so = srcRow + sx * 4;
                byte r = src[so], g = src[so + 1], b = src[so + 2], a = src[so + 3];
                int d0 = dstRow0 + sx * 8;
                dst[d0] = r; dst[d0 + 1] = g; dst[d0 + 2] = b; dst[d0 + 3] = a;
                dst[d0 + 4] = r; dst[d0 + 5] = g; dst[d0 + 6] = b; dst[d0 + 7] = a;
            }
            Buffer.BlockCopy(dst, dstRow0, dst, dstRow1, dwBytes);
        }
        return dst;
    }

    private static unsafe Texture2D UploadTopDownRgba(byte[] topDown, int w, int h, string name)
    {
        // Flip top-down -> Unity bottom-up RGBA32
        int rowBytes = w * 4;
        var bottomUp = new byte[topDown.Length];
        for (int y = 0; y < h; y++)
            Buffer.BlockCopy(topDown, y * rowBytes, bottomUp, (h - 1 - y) * rowBytes, rowBytes);

        var tex = new Texture2D(w, h, TextureFormat.RGBA32, false)
        {
            name = name,
            wrapMode = TextureWrapMode.Clamp,
            filterMode = FilterMode.Bilinear,
            anisoLevel = 8,
            hideFlags = HideFlags.HideAndDontSave
        };
        fixed (byte* ptr = bottomUp)
            tex.LoadRawTextureData((IntPtr)ptr, bottomUp.Length);
        tex.Apply(false, false);
        DynamicEmojiTextures.Add(tex);
        return tex;
    }

    private static void RandomizeAllSmallPictureFramesForScene(int handle)
    {
        if (emojiRandomizedSceneHandle == handle) return;
        EnsureEmojiPackLoaded();
        if (emojiImages == null || emojiImages.Length == 0) return;

        // Wait until MiSideEnvironment materials exist before stamping MiSide atlases
        if (!MiSideEnvironment.TryGetMaterial("LIvingRoomPictures", out _)) return;

        emojiRandomizedSceneHandle = handle;
        DestroyDynamicEmojiTextures();

        // Build shuffled deck of Citlali emoji indices so frames show max variety before repeating
        var deck = new int[emojiImages.Length];
        for (int i = 0; i < deck.Length; i++) deck[i] = i;
        int cursor = deck.Length;
        byte[] NextEmoji()
        {
            if (cursor >= deck.Length)
            {
                for (int i = deck.Length - 1; i > 0; i--)
                {
                    int j = UnityEngine.Random.Range(0, i + 1);
                    int tmp = deck[i]; deck[i] = deck[j]; deck[j] = tmp;
                }
                cursor = 0;
            }
            return emojiImages[deck[cursor++]];
        }

        // 1. Randomize ALL 11 MiSide small-frame atlases at crisp 2x HD (2048x2048 -> 16x pixel density vs 512px!)
        int atlasUpdated = 0;
        if (emojiAtlases != null)
        {
            const int hiScale = 2; // 1024 -> 2048 so even tiny frames get 256..450px crisp emojis!
            int hiSz = emojiAtlasSize * hiScale;
            for (int i = 0; i < emojiAtlases.Length; i++)
            {
                var ad = emojiAtlases[i];
                if (!MiSideEnvironment.TryGetMaterial(ad.MatName, out var mat)) continue;
                var buf = Upscale2xTopDown(ad.BaseRgba, emojiAtlasSize, emojiAtlasSize);
                for (int s = 0; s < ad.Slots.Length; s++)
                {
                    var sl = ad.Slots[s];
                    var hiSlot = new AtlasSlotDef
                    {
                        X = sl.X * hiScale,
                        Y = sl.Y * hiScale,
                        W = sl.W * hiScale,
                        H = sl.H * hiScale,
                        RotDeg = sl.RotDeg,
                        R = sl.R,
                        G = sl.G,
                        B = sl.B
                    };
                    BlitRotatedEmojiTopDown(buf, hiSz, hiSz, hiSlot, NextEmoji(), emojiSize);
                }
                var tex = UploadTopDownRgba(buf, hiSz, hiSz, "MiSide_EmojiAtlasHD_" + ad.MatName);
                mat.SetTexture("_MainTex", tex);
                atlasUpdated++;
            }
        }

        // Keep Granny's 3 staircase pictures (LitenTavla1..3) & Bathroom round picture unchanged per user spec!
        MiSideDoorAndCellar.RefreshWestWallSmallFrameEmojis();
        Log?.Invoke("Randomized MiSide small picture frames with HD offline Genshin Citlali emojis (atlases=" + atlasUpdated + ").");
    }

    internal static void Scan()
    {
        Scene scene = SceneManager.GetActiveScene();
        if (sceneHandle != scene.handle)
        {
            AppliedIds.Clear();
            sceneHandle = scene.handle;
            sceneScanPasses = 0;
        }
        if (!scene.IsValid() || !scene.isLoaded || scene.name == "SplashScreen") return;
        if (!EnsureLoaded()) return;

        // Randomize all MiSide small-frame atlases & LitenTavla1..3 on both Menu and Scene!
        RandomizeAllSmallPictureFramesForScene(scene.handle);

        if (scene.name == "Menu") return;
        if (sceneScanPasses >= 2) return;
        sceneScanPasses++;

        int updated = 0;
        foreach (var renderer in UnityEngine.Object.FindObjectsOfType<MeshRenderer>())
        {
            if (renderer == null) continue;
            int id = renderer.GetInstanceID();
            if (AppliedIds.Contains(id)) continue;

            string objName = renderer.name;
            Material targetFrame = IsInBedroom(renderer.bounds.center) ? bedroomMat : woodMat;

            // Case 1: TavlaSR3 (already 2 submeshes: [0]=frame, [1]=Feather full-res inner image)
            if (objName == "TavlaSR3")
            {
                var mats = renderer.sharedMaterials;
                if (mats != null && mats.Length >= 2)
                {
                    var next = new Material[mats.Length];
                    for (int i = 0; i < mats.Length; i++) next[i] = mats[i];
                    next[0] = targetFrame;
                    next[1] = featherInnerMat;
                    renderer.sharedMaterials = next;
                    AppliedIds.Add(id);
                    updated++;
                }
                continue;
            }

            // Case 2: Pre-split 2-submesh Tavla objects (sub0=frame, sub1=full-res mip0 inner image)
            if (SplitMeshes.TryGetValue(objName, out var splitMesh) && InnerMaterials.TryGetValue(objName, out var innerMat))
            {
                var filter = renderer.GetComponent<MeshFilter>();
                var mats = renderer.sharedMaterials;
                if (filter != null && mats != null && mats.Length >= 1 && mats[0] != null)
                {
                    filter.sharedMesh = splitMesh;
                    renderer.sharedMaterials = new Material[] { targetFrame, innerMat };
                    AppliedIds.Add(id);
                    updated++;
                }
                continue;
            }

            // Case 3: Basement puzzle picture frame (Tavelram - frame only, puzzle pieces are separate objects)
            if (objName == "Tavelram")
            {
                var mats = renderer.sharedMaterials;
                if (mats != null && mats.Length >= 1)
                {
                    var next = new Material[mats.Length];
                    for (int i = 0; i < mats.Length; i++) next[i] = targetFrame;
                    renderer.sharedMaterials = next;
                    AppliedIds.Add(id);
                    updated++;
                }
                continue;
            }

            // Case 4: Basement puzzle painting pieces (TB1..5) using GrannyPainting -> crisp mip0 texture
            var curMats = renderer.sharedMaterials;
            if (curMats != null && curMats.Length > 0)
            {
                bool matched = false;
                for (int i = 0; i < curMats.Length; i++)
                {
                    if (UsesGrannyPainting(curMats[i])) { matched = true; break; }
                }
                if (matched)
                {
                    var next = new Material[curMats.Length];
                    for (int i = 0; i < curMats.Length; i++)
                        next[i] = UsesGrannyPainting(curMats[i]) ? grannyPaintingInnerMat : curMats[i];
                    renderer.sharedMaterials = next;
                    AppliedIds.Add(id);
                    updated++;
                }
            }
        }
        if (updated > 0)
            Log?.Invoke("Updated " + updated + " picture frame/inner painting renderers with MiSide frames & crisp mip0 inner textures.");
    }

    internal static string Report()
    {
        return "pictureFrames=" + AppliedIds.Count;
    }

    internal static void Release()
    {
        AppliedIds.Clear();
        foreach (var mesh in SplitMeshes.Values)
            if (mesh != null) UnityEngine.Object.Destroy(mesh);
        SplitMeshes.Clear();
        foreach (var mat in InnerMaterials.Values)
            if (mat != null) UnityEngine.Object.Destroy(mat);
        InnerMaterials.Clear();
        foreach (var tex in InnerTextures.Values)
            if (tex != null) UnityEngine.Object.Destroy(tex);
        InnerTextures.Clear();
        if (bedroomMat != null) { UnityEngine.Object.Destroy(bedroomMat); bedroomMat = null; }
        if (woodMat != null) { UnityEngine.Object.Destroy(woodMat); woodMat = null; }
        if (featherInnerMat != null) { UnityEngine.Object.Destroy(featherInnerMat); featherInnerMat = null; }
        if (grannyPaintingInnerMat != null) { UnityEngine.Object.Destroy(grannyPaintingInnerMat); grannyPaintingInnerMat = null; }
        if (bedroomTex != null) { UnityEngine.Object.Destroy(bedroomTex); bedroomTex = null; }
        if (woodTex != null) { UnityEngine.Object.Destroy(woodTex); woodTex = null; }
        if (featherTex != null) { UnityEngine.Object.Destroy(featherTex); featherTex = null; }
        if (grannyPaintingTex != null) { UnityEngine.Object.Destroy(grannyPaintingTex); grannyPaintingTex = null; }
        DestroyDynamicEmojiTextures();
        emojiImages = null;
        emojiAtlases = null;
        emojiPackAttempted = false;
        emojiRandomizedSceneHandle = int.MinValue;
        loaded = false;
        sceneHandle = int.MinValue;
    }
}
