using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using BepInEx;
using Il2CppInterop.Runtime;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.UI;

// Applies MiSide's native Rounded Mplus 1c font (FontRu.ttf) across all UI:
//  1. Runtime UnityEngine.UI.Text components (Options, Dropdowns, Pause, custom checkmarks)
//  2. SpeedrunUtilities OnGUI HUD (Timer, Keys, Advanced Settings) via UiFont
//  3. Granny's baked UI text PNGs (Menu buttons, Options labels, Difficulty boxes, Days,
//     Pause menu, Game Over, and item/status captions) via miside-font-textures.bin.
internal static class MiSideFonts
{
    private static UnityEngine.Object fontBundle;
    internal static Font UiFont;
    private static readonly Dictionary<string, Texture2D> Textures = new Dictionary<string, Texture2D>(StringComparer.OrdinalIgnoreCase);
    private static readonly Dictionary<string, Sprite> Sprites = new Dictionary<string, Sprite>(StringComparer.OrdinalIgnoreCase);
    private static readonly HashSet<int> AppliedTextIds = new HashSet<int>();
    private static readonly HashSet<int> AppliedGraphicIds = new HashSet<int>();
    private static bool loaded;
    private static int sceneHandle = int.MinValue;
    private static int sceneScanPasses;
    internal static Action<string> Log;

    private static unsafe Texture2D ReadTexture(BinaryReader reader, string name)
    {
        int width = reader.ReadInt32();
        int height = reader.ReadInt32();
        int byteCount = reader.ReadInt32();
        byte[] raw = reader.ReadBytes(byteCount);
        if (raw.Length != byteCount) throw new EndOfStreamException("Truncated MiSide font texture " + name);
        var tex = new Texture2D(width, height, TextureFormat.RGBA32, false)
        {
            name = "MiSideFont_" + name,
            wrapMode = TextureWrapMode.Clamp,
            filterMode = FilterMode.Bilinear,
            hideFlags = HideFlags.HideAndDontSave
        };
        fixed (byte* ptr = raw)
            tex.LoadRawTextureData((IntPtr)ptr, raw.Length);
        tex.Apply(false, false);
        return tex;
    }

    internal static bool EnsureLoaded()
    {
        if (loaded) return true;
        string dir = Path.Combine(Paths.PluginPath, "CitlaliMod");

        string bundlePath = Path.Combine(dir, "miside-ui-font.bundle");
        if (File.Exists(bundlePath))
        {
            fontBundle = NativeAssets.Load(bundlePath);
            foreach (var obj in NativeAssets.All<Font>(fontBundle))
            {
                var f = obj.TryCast<Font>();
                if (f != null)
                {
                    f.hideFlags = HideFlags.HideAndDontSave;
                    UiFont = f;
                    break;
                }
            }
        }

        string binPath = Path.Combine(dir, "miside-font-textures.bin");
        if (File.Exists(binPath))
        {
            using (var reader = CitlaliAnimExtras.OpenPayloadReader(binPath))
            {
                if (Encoding.ASCII.GetString(reader.ReadBytes(8)) != "MIFNT001")
                    throw new InvalidDataException("miside-font-textures.bin header mismatch");
                int count = reader.ReadInt32();
                for (int i = 0; i < count; i++)
                {
                    int nlen = reader.ReadInt32();
                    string key = Encoding.UTF8.GetString(reader.ReadBytes(nlen));
                    Textures[key] = ReadTexture(reader, key);
                }
            }
        }

        loaded = true;
        Log?.Invoke("MiSide fonts ready: runtimeFont=" + (UiFont != null ? UiFont.name : "null") + " uiTextures=" + Textures.Count);
        return true;
    }

    private static Sprite GetOrCreateSprite(string key)
    {
        if (Sprites.TryGetValue(key, out var sp) && sp != null) return sp;
        if (!Textures.TryGetValue(key, out var tex) || tex == null) return null;
        sp = Sprite.Create(tex, new Rect(0f, 0f, tex.width, tex.height), new Vector2(0.5f, 0.5f), 100f);
        sp.name = "MiSideFontSprite_" + key;
        sp.hideFlags = HideFlags.HideAndDontSave;
        Sprites[key] = sp;
        return sp;
    }

    internal static void Scan()
    {
        Scene scene = SceneManager.GetActiveScene();
        if (scene.handle != sceneHandle)
        {
            AppliedTextIds.Clear();
            AppliedGraphicIds.Clear();
            sceneHandle = scene.handle;
            sceneScanPasses = 0;
        }
        if (!scene.IsValid() || !scene.isLoaded || scene.name == "SplashScreen") return;
        if (!EnsureLoaded()) return;
        // All native & custom UI objects exist by pass 2; skip heavy Resources.FindObjectsOfTypeAll afterwards!
        if (sceneScanPasses >= 2) return;
        sceneScanPasses++;

        int textsUpdated = 0;
        int texturesUpdated = 0;
        int activeHandle = scene.handle;

        // 1. Apply real MiSide Font to every UnityEngine.UI.Text (including inactive Options/Dropdown/Pause panels),
        //    and rename Practice -> LA PEACE across Menu Dropdown options & text labels.
        if (scene.name == "Menu")
        {
            var allDropdowns = Resources.FindObjectsOfTypeAll(Il2CppType.Of<Dropdown>());
            if (allDropdowns != null)
            {
                for (int i = 0; i < allDropdowns.Length; i++)
                {
                    var dd = allDropdowns[i]?.TryCast<Dropdown>();
                    if (dd == null || dd.gameObject == null || dd.gameObject.scene.handle != activeHandle) continue;
                    var opts = dd.options;
                    if (opts == null) continue;
                    bool ddChanged = false;
                    for (int k = 0; k < opts.Count; k++)
                    {
                        var opt = opts[k];
                        if (opt != null && !string.IsNullOrEmpty(opt.text) &&
                            (string.Equals(opt.text.Trim(), "Practice", StringComparison.OrdinalIgnoreCase) ||
                             string.Equals(opt.text.Trim(), "Practise", StringComparison.OrdinalIgnoreCase)))
                        {
                            opt.text = "LA PEACE";
                            ddChanged = true;
                        }
                    }
                    if (ddChanged) dd.RefreshShownValue();
                }
            }
        }
        if (UiFont != null)
        {
            var allTexts = Resources.FindObjectsOfTypeAll(Il2CppType.Of<Text>());
            if (allTexts != null)
            {
                for (int i = 0; i < allTexts.Length; i++)
                {
                    var txt = allTexts[i]?.TryCast<Text>();
                    if (txt == null || txt.gameObject == null || txt.gameObject.scene.handle != activeHandle) continue;
                    if (scene.name == "Menu" && !string.IsNullOrEmpty(txt.text) &&
                        (string.Equals(txt.text.Trim(), "Practice", StringComparison.OrdinalIgnoreCase) ||
                         string.Equals(txt.text.Trim(), "Practise", StringComparison.OrdinalIgnoreCase)))
                    {
                        txt.text = "LA PEACE";
                    }
                    int id = txt.GetInstanceID();
                    bool isFirst = AppliedTextIds.Add(id);
                    if (txt.font != UiFont)
                        txt.font = UiFont;

                    // Fix Unity Dropdown closed-box labels (e.g. DifficultyDropdown/Label, QualityDropdown/Label):
                    // Rounded Mplus 1c has taller line metrics than Arial, which caused VerticalWrapMode.Truncate
                    // on Granny's 10.9px-tall Dropdown Label rects to clip the selected text completely invisible!
                    // IMPORTANT: anchorMin == anchorMax == (0.5, 0.5), so NEVER set offsetMin/offsetMax (that collapses sizeDelta to negative!).
                    var parent = txt.transform.parent;
                    var parentDd = parent != null ? parent.GetComponent<Dropdown>() : null;
                    bool isDropdownCaption = parentDd != null;
                    if (isDropdownCaption || string.Equals(txt.name, "Label", StringComparison.Ordinal))
                    {
                        txt.verticalOverflow = VerticalWrapMode.Overflow;
                        txt.horizontalOverflow = HorizontalWrapMode.Overflow;
                        if (isDropdownCaption)
                        {
                            txt.resizeTextForBestFit = false;
                            txt.fontSize = 9;
                            txt.alignment = TextAnchor.MiddleCenter;
                            txt.color = new Color(0.12f, 0.12f, 0.12f, 1f);
                            var rt = txt.rectTransform;
                            if (rt != null)
                            {
                                rt.anchorMin = new Vector2(0.5f, 0.5f);
                                rt.anchorMax = new Vector2(0.5f, 0.5f);
                                rt.pivot = new Vector2(0.5f, 0.5f);
                                rt.anchoredPosition = new Vector2(-4f, 0f);
                                rt.sizeDelta = new Vector2(56f, 22f);
                            }
                            if (isFirst) parentDd.RefreshShownValue();
                        }
                    }
                    if (isFirst) textsUpdated++;
                }
            }
        }

        // 2. Replace Granny's baked UI text PNGs on RawImage & Image components with MiSide-font versions.
        if (Textures.Count > 0)
        {
            var raws = Resources.FindObjectsOfTypeAll(Il2CppType.Of<RawImage>());
            if (raws != null)
            {
                for (int i = 0; i < raws.Length; i++)
                {
                    var raw = raws[i]?.TryCast<RawImage>();
                    if (raw == null || raw.gameObject == null || raw.gameObject.scene.handle != activeHandle) continue;
                    int id = raw.GetInstanceID();
                    if (AppliedGraphicIds.Contains(id)) continue;
                    var cur = raw.texture;
                    if (cur == null || string.IsNullOrEmpty(cur.name)) continue;
                    if (Textures.TryGetValue(cur.name, out var replacement) && replacement != null)
                    {
                        raw.texture = replacement;
                        AppliedGraphicIds.Add(id);
                        texturesUpdated++;
                    }
                }
            }

            var imgs = Resources.FindObjectsOfTypeAll(Il2CppType.Of<Image>());
            if (imgs != null)
            {
                for (int i = 0; i < imgs.Length; i++)
                {
                    var img = imgs[i]?.TryCast<Image>();
                    if (img == null || img.gameObject == null || img.gameObject.scene.handle != activeHandle) continue;
                    int id = img.GetInstanceID();
                    if (AppliedGraphicIds.Contains(id)) continue;
                    var sp = img.sprite;
                    if (sp == null) continue;
                    string key = sp.texture != null && !string.IsNullOrEmpty(sp.texture.name) ? sp.texture.name : sp.name;
                    if (string.Equals(img.gameObject.name, "GrannyIsGone_Extreme_ShotText", StringComparison.OrdinalIgnoreCase))
                        key = "GrannyIsGoneText4";
                    if (string.IsNullOrEmpty(key)) continue;
                    if (Textures.ContainsKey(key))
                    {
                        var rep = GetOrCreateSprite(key);
                        if (rep != null)
                        {
                            img.sprite = rep;
                            if (string.Equals(key, "iHaveToLeaveThisHouseText", StringComparison.OrdinalIgnoreCase))
                            {
                                img.preserveAspect = false;
                                var rt = img.rectTransform;
                                if (rt != null && rep.texture != null && rep.texture.height > 0)
                                {
                                    float aspect = (float)rep.texture.width / (float)rep.texture.height;
                                    rt.localScale = Vector3.one;
                                    rt.sizeDelta = new Vector2(34f * aspect, 34f);
                                    rt.anchoredPosition = new Vector2(0f, -152f);
                                }
                            }
                            AppliedGraphicIds.Add(id);
                            texturesUpdated++;
                        }
                    }
                }
            }
        }

        if (textsUpdated > 0 || texturesUpdated > 0)
            Log?.Invoke("Applied MiSide font style: Text=" + textsUpdated + " bakedUITextures=" + texturesUpdated);
    }

    internal static void Release()
    {
        AppliedTextIds.Clear();
        AppliedGraphicIds.Clear();
        foreach (var sp in Sprites.Values) if (sp != null) UnityEngine.Object.Destroy(sp);
        Sprites.Clear();
        foreach (var tex in Textures.Values) if (tex != null) UnityEngine.Object.Destroy(tex);
        Textures.Clear();
        UiFont = null;
        if (fontBundle != null) AssetBundle.Unload_Injected(fontBundle.m_CachedPtr, false);
        fontBundle = null;
        loaded = false;
        sceneHandle = int.MinValue;
    }
}
