using System;
using System.Collections.Generic;
using System.IO;
using BepInEx;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;

// Installs MiSide's native three-blade ceiling fan/lamp (level21 RoomFloorLamp +
// RoomFloorLampVent) at the center of the kitchen and all three upstairs bedrooms,
// spinning smoothly at MiSide's authored 45 deg/sec (8s/turn) with stationary
// Mila warm point lights centered beneath each glowing lamp dome.
internal static class MiSideCeilingFans
{
    private sealed class Fixture
    {
        internal GameObject Mount;
        internal GameObject Rotor;
        internal Light Light;
    }

    private const float FanScale = 2.2f;
    private const float DegreesPerSecond = 45f; // MiSide AnimationClip 'RoomFloorLamp': 360 deg / 8.0s around local Z
    private const float LightDropFactor = 0.95f;
    private const float MenuMapScale = 0.241f;
    private static readonly Vector3 MenuMapOffset = new Vector3(-0.392934315f, -3.518865018f, -2.905671780f);

    // Exact ceiling centers verified against Granny wall/ceiling geometry:
    //   1. Bedroom 1 (-X, +Z)   : X[-20.82..-7.54], Z[-1.52..13.95], ceiling Y=26.77
    //   2. Bedroom 2 (-X, -Z)   : X[-15.22..-0.70], Z[-12.71..-1.82], ceiling Y=26.77
    //   3. Bedroom 3 (Player's) : X[-0.30..19.58],  Z[-12.71..-1.82], ceiling Y=26.77
    //   4. Kitchen   (Floor 1)  : X[6.38..19.66],   Z[-1.52..13.95],  ceiling Y=19.87
    private static readonly Vector3[] Mounts = {
        new Vector3(-14.18f, 26.77f,  6.22f),
        new Vector3( -7.96f, 26.77f, -7.26f),
        new Vector3(  9.64f, 26.77f, -7.26f),
        new Vector3( 13.02f, 19.87f,  6.22f)
    };

    private static readonly List<Fixture> Fixtures = new List<Fixture>(4);
    private static Mesh bodyMesh, rotorMesh;
    private static Material lampMaterial;
    private static int sceneHandle = int.MinValue;
    internal static Action<string> Log;

    internal static bool OwnsLight(Light light)
    {
        return light != null && light.gameObject.name.StartsWith("MiSide_CeilingFanLight_", StringComparison.Ordinal);
    }

    private static bool EnsureAssets()
    {
        if (bodyMesh == null || rotorMesh == null)
        {
            string path = Path.Combine(Paths.PluginPath, "CitlaliMod", "miside-ceiling-fan.bin");
            if (!File.Exists(path))
            {
                Log?.Invoke("Missing MiSide ceiling fan payload: " + path);
                return false;
            }
            using (var reader = new BinaryReader(File.OpenRead(path)))
            {
                if (System.Text.Encoding.ASCII.GetString(reader.ReadBytes(8)) != "MIFAN002")
                    throw new InvalidDataException("miside-ceiling-fan.bin header mismatch");
                int count = reader.ReadInt32();
                if (count != 2) throw new InvalidDataException("miside-ceiling-fan.bin count=" + count);
                bodyMesh = MiSideEnvironment.ReadBinMesh(reader, "MiSide_RoomFloorLamp");
                rotorMesh = MiSideEnvironment.ReadBinMesh(reader, "MiSide_RoomFloorLampVent");
            }
        }
        if (lampMaterial == null)
        {
            var template = MiSideEnvironment.RoomFloorLampMaterial;
            if (template == null) return false;
            lampMaterial = new Material(template)
            {
                name = "MiSide_RoomFloorLamp_Lit",
                hideFlags = HideFlags.HideAndDontSave
            };
            // Masked by MiSide's native RoomFloorLamp Emission texture so only the glass dome glows.
            if (lampMaterial.HasProperty("_EmissionColor"))
                lampMaterial.SetColor("_EmissionColor", new Color(1.15f, 0.98f, 0.56f, 1f));
        }
        return true;
    }

    internal static void Ensure(float worldScale)
    {
        Scene scene = SceneManager.GetActiveScene();
        if (sceneHandle != scene.handle)
        {
            Clear();
            sceneHandle = scene.handle;
        }
        if (!scene.IsValid() || !scene.isLoaded || scene.name == "SplashScreen")
        {
            Clear();
            return;
        }
        if (Fixtures.Count == Mounts.Length) return;
        if (!EnsureAssets()) return;

        bool isMenu = string.Equals(scene.name, "Menu", StringComparison.OrdinalIgnoreCase);
        int first = Fixtures.Count;
        for (int i = first; i < Mounts.Length; i++)
        {
            var fixture = CreateFixture(i, Mounts[i], scene, isMenu);
            if (fixture != null) Fixtures.Add(fixture);
        }
        if (Fixtures.Count == Mounts.Length)
            Log?.Invoke("Installed 4 MiSide RoomFloorLamp ceiling fans with 45 deg/s spin and stationary Mila lamps at kitchen and 3 bedroom centers (menu=" + isMenu + ").");
    }

    private static Fixture CreateFixture(int index, Vector3 ceilingCenter, Scene scene, bool isMenu)
    {
        float s = isMenu ? MenuMapScale : 1f;
        Vector3 pos = isMenu ? (MenuMapOffset + ceilingCenter * MenuMapScale) : ceilingCenter;

        var mount = new GameObject("MiSide_CeilingFan_Mount_" + (index + 1));
        if (scene.IsValid() && scene.isLoaded) SceneManager.MoveGameObjectToScene(mount, scene);
        mount.transform.position = pos;
        // Exact level21 RoomFloorLamp rotation: local +Z points world +Y, canopy sits flush at y=0.
        mount.transform.rotation = Quaternion.Euler(-90f, 0f, 0f);
        mount.transform.localScale = Vector3.one * (FanScale * s);

        mount.AddComponent<MeshFilter>().sharedMesh = bodyMesh;
        var bodyRenderer = mount.AddComponent<MeshRenderer>();
        bodyRenderer.sharedMaterial = lampMaterial;
        bodyRenderer.shadowCastingMode = ShadowCastingMode.On;
        bodyRenderer.receiveShadows = true;

        var rotor = new GameObject("MiSide_CeilingFan_Rotor_" + (index + 1));
        rotor.transform.SetParent(mount.transform, false);
        rotor.transform.localPosition = Vector3.zero;
        rotor.transform.localRotation = Quaternion.Euler(0f, 0f, index * 37f);
        rotor.transform.localScale = Vector3.one;
        rotor.AddComponent<MeshFilter>().sharedMesh = rotorMesh;
        var rotorRenderer = rotor.AddComponent<MeshRenderer>();
        rotorRenderer.sharedMaterial = lampMaterial;
        rotorRenderer.shadowCastingMode = ShadowCastingMode.On;
        rotorRenderer.receiveShadows = true;

        var lightObj = new GameObject("MiSide_CeilingFanLight_" + (index + 1));
        if (scene.IsValid() && scene.isLoaded) SceneManager.MoveGameObjectToScene(lightObj, scene);
        var light = lightObj.AddComponent<Light>();
        light.type = LightType.Point;
        light.color = MiSideLighting.MilaBedroomFill;
        light.intensity = 0.30f;
        light.range = 16f * s;
        light.shadows = LightShadows.Soft;
        light.shadowBias = 0.05f * s;
        light.shadowNormalBias = 0f;
        light.renderMode = LightRenderMode.ForcePixel;
        light.cullingMask = -1;
        light.transform.position = pos + Vector3.down * (LightDropFactor * FanScale * s);
        light.enabled = true;

        return new Fixture { Mount = mount, Rotor = rotor, Light = light };
    }

    internal static void Tick()
    {
        if (Fixtures.Count == 0) return;
        float dt = Time.deltaTime;
        if (dt <= 0f) return;
        float angle = DegreesPerSecond * dt;
        var delta = Quaternion.AngleAxis(angle, Vector3.forward);
        for (int i = 0; i < Fixtures.Count; i++)
        {
            var rotor = Fixtures[i].Rotor;
            if (rotor != null) rotor.transform.localRotation *= delta;
        }
    }

    private static void Clear()
    {
        foreach (var f in Fixtures)
        {
            if (f.Light != null) UnityEngine.Object.Destroy(f.Light.gameObject);
            if (f.Mount != null) UnityEngine.Object.Destroy(f.Mount);
        }
        Fixtures.Clear();
    }

    internal static string Report()
    {
        return "ceilingFans=" + Fixtures.Count +
            "; spinning=" + Fixtures.FindAll(f => f.Rotor != null).Count +
            "; bulbLights=" + Fixtures.FindAll(f => f.Light != null && f.Light.enabled).Count;
    }

    internal static void Release()
    {
        Clear();
        if (lampMaterial != null) { UnityEngine.Object.Destroy(lampMaterial); lampMaterial = null; }
        if (bodyMesh != null) { UnityEngine.Object.Destroy(bodyMesh); bodyMesh = null; }
        if (rotorMesh != null) { UnityEngine.Object.Destroy(rotorMesh); rotorMesh = null; }
        sceneHandle = int.MinValue;
    }
}
