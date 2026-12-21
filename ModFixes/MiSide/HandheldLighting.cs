using System;
using System.Collections.Generic;
using Il2CppInterop.Runtime;
using UnityEngine;
using UnityEngine.SceneManagement;

internal static class HandheldLighting
{
    private static readonly Dictionary<int, GameObject> objects = new Dictionary<int, GameObject>();
    private static readonly Dictionary<int, Behaviour> controllers = new Dictionary<int, Behaviour>();
    private static readonly HashSet<int> options = new HashSet<int>();
    private static int scannedSceneHandle = int.MinValue;
    private static int sceneScanPasses;
    private static bool Under(Transform t, string ancestor)
    {
        for (; t != null; t = t.parent) if (t.name.Trim() == ancestor) return true;
        return false;
    }
    private static bool Numbered(string name, string stem)
    {
        if (name == stem) return true;
        string prefix = stem + " (";
        if (!name.StartsWith(prefix, StringComparison.Ordinal) || !name.EndsWith(")", StringComparison.Ordinal)) return false;
        for (int i = prefix.Length; i < name.Length - 1; i++) if (!char.IsDigit(name[i])) return false;
        return true;
    }
    private static bool Hidden(Transform t)
    {
        string n = t.name.Trim();
        switch (n)
        {
            case "LanternLightHand": case "LanternLight_Car": case "LanternLight_CoffinBackyard": case "LanternLight_CoffinVind":
            case "LanternLight_StartBed": case "LanternLightInsideWindow": case "LanternLightOutsideWindow           Disabled":
            case "HoldingLightSourcesAnimation": case "LanternHand": case "FlashlightHand": case "FicklampaHand": case "FicklampaTable":
            case "LyktaTable": case "LyktaBed_1": case "LyktaBed_2": case "LyktaBed_3": case "PickUpLightHolder":
            case "PickUpFlashlight": case "PickupLantern": case "LightOnplayerDarkerEndScene":
            case "All Lights": case "All Wall Lamps": case "WallLamp_Broken": return true;
            case "FlashlightController": case "LanternController": return Under(t, "GameController");
            case "ALanternText": case "AFlashlightText": case "FlashlightText": return Under(t, "AllaTexter");
            case "See_FlashlightRing": return Under(t, "Canvas");
        }
        if (Numbered(n, "FlashlightSpotLight") || Numbered(n, "LyktaNyHand") || Numbered(n, "LyktaLight") || Numbered(n, "LightOnHandObject") || Numbered(n, "WallLamp") || Numbered(n, "StopLightLeaks")) return true;
        if (n == "LightOnplayerDarker (1)" && Under(t, "HandHoldObjects")) return true;
        return n == "FlashlightSpotLight_Car" || n == "FlashlightSpotLight_CoffinBackyard" || n == "FlashlightSpotLight_CoffinVind" ||
            n == "FlashlightSpotLight_Bed1" || n == "FlashlightSpotLight_Bed2" || n == "FlashlightSpotLight_Bed3";
    }
    internal static void Scan()
    {
        if (PlayerPrefs.GetInt("LightsourceOptions", 0) != 1)
        {
            PlayerPrefs.SetInt("LightsourceOptions", 1);
            PlayerPrefs.Save();
        }
        Scene scene = SceneManager.GetActiveScene();
        if (!scene.IsValid() || !scene.isLoaded || scene.name == "SplashScreen") return;
        if (scene.handle != scannedSceneHandle)
        {
            scannedSceneHandle = scene.handle;
            sceneScanPasses = 0;
            objects.Clear();
            controllers.Clear();
            options.Clear();
        }
        // Only run the expensive full-engine Transform + MonoBehaviour discovery on initial load + 1 catch-up pass!
        // Previously this marshaled ~18,000 IL2CPP objects EVERY 1.0 SECOND!
        if (sceneScanPasses < 2)
        {
            sceneScanPasses++;
            var remove = new List<int>();
            foreach (var p in objects) if (p.Value == null) remove.Add(p.Key);
            foreach (int id in remove) { objects.Remove(id); options.Remove(id); }
            remove.Clear();
            foreach (var p in controllers) if (p.Value == null) remove.Add(p.Key);
            foreach (int id in remove) controllers.Remove(id);
            foreach (var obj in Resources.FindObjectsOfTypeAll(Il2CppType.Of<Transform>()))
            {
                var t = obj.TryCast<Transform>();
                if (t == null || t.gameObject == null || t.gameObject.scene.handle != scannedSceneHandle) continue;
                string n = t.name.Trim();
                bool option = Under(t, "OptionMenuParent") && (n == "Lantern/FlashlightText" || n == "Lantern/FlashlightDropdown" || n == "FlashlightDropdown" || n == "FlashlightText" && t.parent != null && t.parent.name.Trim() == "Lantern");
                if (!option && !Hidden(t)) continue;
                int id = t.gameObject.GetInstanceID(); objects[id] = t.gameObject;
                if (option) options.Add(id);
            }
            foreach (var obj in Resources.FindObjectsOfTypeAll(Il2CppType.Of<MonoBehaviour>()))
            {
                var b = obj.TryCast<Behaviour>();
                if (b == null || b.gameObject == null || b.gameObject.scene.handle != scannedSceneHandle) continue;
                string type = b.GetIl2CppType().FullName;
                if (type == "ChangeLightsource" || type == "LightsourceOption" || type == "flashlightController" || type == "lanternController" || type == "pickupFlashlight" || type == "pickupLantern" || type == "FlashlightButton" || type == "LightCullerWithFade_CustomCamera" || type == "LightFlickerEffect") controllers[b.GetInstanceID()] = b;
            }
        }
        Tick();
    }
    internal static void Tick()
    {
        foreach (var b in controllers.Values)
        {
            if (b == null) continue;
            b.enabled = false;
            var f = b.TryCast<flashlightController>(); if (f != null) f.playerHaveFlashlight = false;
            var l = b.TryCast<lanternController>(); if (l != null) l.playerHaveLantern = false;
        }
        foreach (var obj in objects.Values) if (obj != null && obj.activeSelf) obj.SetActive(false);
    }
    internal static string Report()
    {
        int active = 0, enabled = 0;
        foreach (var obj in objects.Values) if (obj != null && obj.activeSelf) active++;
        foreach (var obj in controllers.Values) if (obj != null && obj.enabled) enabled++;
        return "hiddenObjects=" + objects.Count + "; active=" + active + "; hiddenOptionControls=" + options.Count + "; controllersEnabled=" + enabled;
    }
}
