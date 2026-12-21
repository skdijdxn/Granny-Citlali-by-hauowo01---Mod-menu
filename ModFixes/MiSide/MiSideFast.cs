using System;
using CitlaliMod;
using HarmonyLib;
using UnityEngine;
using UnityEngine.SceneManagement;

// Set by the Citlali Menu. While Active, nothing in this mod may knock the player down.
public static class MiSideProtection
{
    public static bool Active;
    public static bool NoHuTao;
}

// FindObjectOfType walks every loaded object. This mod asks for the same handful of one-per-scene scripts
// many times per frame, so remember the answer until that object goes away or gets switched off.
internal static class Fast
{
    private static class Slot<T> where T : Component
    {
        internal static T Value;
        internal static int MissFrame = -1, Misses, Scene = int.MinValue;
    }

    internal static T Find<T>() where T : Component
    {
        var hit = Slot<T>.Value;
        if (hit != null && hit.gameObject.activeInHierarchy) return hit;

        int frame = Time.frameCount, scene = SceneManager.GetActiveScene().handle;
        if (scene != Slot<T>.Scene) { Slot<T>.Scene = scene; Slot<T>.Misses = 0; Slot<T>.MissFrame = -1; }
        // Not there: look at most once per frame, easing off to every 5th frame if it stays missing.
        if (Slot<T>.MissFrame >= 0 && frame - Slot<T>.MissFrame < (Slot<T>.Misses > 30 ? 5 : 1)) return null;
        hit = UnityEngine.Object.FindObjectOfType<T>();
        Slot<T>.Value = hit;
        if (hit == null) { Slot<T>.MissFrame = frame; Slot<T>.Misses++; }
        else { Slot<T>.MissFrame = -1; Slot<T>.Misses = 0; }
        return hit;
    }
}

// CitlaliMod.dll ships with developer diagnostics left on. These quiet them without editing that DLL.
internal static class CitlaliModTuning
{
    private static AccessTools.FieldRef<CitlaliInstance, float> rendDiag;
    private static int scanScene = int.MinValue;
    private static float sceneSince, nextScan;

    internal static void Install(Action<string> log)
    {
        var harmony = new Harmony("com.citlali.misidevisuals.tuning");
        try
        {
            rendDiag = AccessTools.FieldRefAccess<CitlaliInstance, float>("rendDiag");
            harmony.Patch(AccessTools.Method(typeof(CitlaliInstance), "Tick"), new HarmonyMethod(typeof(CitlaliModTuning), nameof(NoRendererDump)));
            harmony.Patch(AccessTools.Method(typeof(CitlaliManager), "Scan"), new HarmonyMethod(typeof(CitlaliModTuning), nameof(CalmScan)));
            log("Turned off CitlaliMod's every-3s renderer dump and slowed its scene scan.");
        }
        catch (Exception exception) { log("CitlaliMod tuning skipped: " + exception.Message); }
    }

    // Counts down to a dump of every renderer in the house, purely for the log. Never let it reach zero.
    private static void NoRendererDump(CitlaliInstance __instance) { rendDiag(__instance) = 1e9f; }

    // Looks for new characters every 1.5s forever. Keep that pace just after loading and while she is knocked out.
    private static bool CalmScan()
    {
        int scene = SceneManager.GetActiveScene().handle;
        float now = Time.unscaledTime;
        if (scene != scanScene) { scanScene = scene; sceneSince = now; nextScan = 0f; }
        if (now - sceneSince > 20f && now < nextScan && !CitlaliAnimExtras.IsKnockedOut) return false;
        nextScan = now + 6f;
        return true;
    }
}
