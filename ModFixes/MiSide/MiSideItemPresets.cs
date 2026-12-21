using System;
using System.Collections.Generic;
using Il2CppInterop.Runtime;
using UnityEngine;

internal static class MiSideItemPresets
{
    internal static Action<string> Log;

    private struct SlotDef
    {
        public Vector3 Pos;
        public float SurfaceY;
        public float Yaw;
        public int DoorAxis;
        public float DoorPlane;
        public float InteriorSign;
        public string ParentTag; // null => RandomPlace{p}, "Car", "AtticDrawer2", "AtticDrawer3"

        public SlotDef(float x, float y, float z, float surfaceY, float yaw,
            int doorAxis = -1, float doorPlane = 0f, float interiorSign = 0f, string parentTag = null)
        {
            Pos = new Vector3(x, y, z);
            SurfaceY = surfaceY;
            Yaw = yaw;
            DoorAxis = doorAxis;
            DoorPlane = doorPlane;
            InteriorSign = interiorSign;
            ParentTag = parentTag;
        }
    }

    private struct PresetEntry
    {
        public string ItemKey;
        public string SlotKey;

        public PresetEntry(string itemKey, string slotKey)
        {
            ItemKey = itemKey;
            SlotKey = slotKey;
        }
    }

    private sealed class AtticDrawerFollower
    {
        public Transform Item;
        public Transform Drawer;
        public Vector3 LastDrawerPos;
        public Vector3 LastItemPos;
        public bool Detached;
    }

    private sealed class PlacedGuardRecord
    {
        public Transform Item;
        public Transform ExpectedParent;
        public string SlotKey;
        public Vector3 ExpectedPos;
        public Quaternion ExpectedRot;
        public bool IsCardItem;
        public bool IsDrawerItem;
        public bool IsMelonSecret;
    }

    private static readonly Dictionary<string, SlotDef> Slots = new Dictionary<string, SlotDef>(StringComparer.Ordinal)
    {
        // Kitchen (FloorY=13.28; all waist-to-eye reachable, verified against visual mesh tops!)
        { "K_FridgeMid",    new SlotDef( 17.35f, 15.07f,  13.10f, 15.025f,  0f, 2,  12.65f, +1f) },
        { "K_FridgeTop",    new SlotDef( 17.35f, 15.56f,  13.02f, 15.515f,  0f, 2,  12.65f, +1f) },
        { "K_Freezer",      new SlotDef( 17.35f, 16.66f,  12.96f, 16.615f,  0f, 2,  12.65f, +1f) },
        { "K_Oven",         new SlotDef( 17.68f, 13.84f,  -0.37f, 13.795f, 90f, 0,  17.37f, +1f) },
        { "K_LowCab2Mid",   new SlotDef( 17.85f, 14.38f,   3.55f, 14.331f, 90f, 0,  17.38f, +1f) },
        { "K_Peninsula",    new SlotDef( 12.40f, 14.25f,  -0.58f, 14.200f,  0f, 2,  -0.24f, -1f) },
        { "K_PeninsulaTop", new SlotDef( 13.45f, 15.27f,  -0.68f, 15.210f,  0f) },

        // Living Room (FloorY=13.28)
        { "L_TvLeft",       new SlotDef(-14.45f, 14.13f,  12.72f, 14.075f,  0f) },
        { "L_SofaSeat",     new SlotDef(-14.85f, 14.36f,   5.38f, 14.310f,  0f) },
        { "L_Ottoman",      new SlotDef( -8.37f, 14.29f,   1.55f, 14.230f, 90f) },
        { "L_NightW",       new SlotDef(-17.85f, 14.13f,  12.72f, 14.075f,  0f) },
        { "L_NightS",       new SlotDef(-15.00f, 14.53f,   8.55f, 14.480f,  0f) },

        // Back Hallway / Cappie Dining (FloorY=13.28)
        { "D_SideTable",    new SlotDef( 16.55f, 14.31f, -11.90f, 14.259f,  0f) },
        { "D_NorthStand",   new SlotDef( 12.30f, 14.28f,  -2.54f, 14.231f,  0f) },

        // Bathroom & Washroom (FloorY=20.10; front-lip positioned for effortless pickup once door opens)
        { "B_CabTop",       new SlotDef( 16.15f, 23.45f,  -0.58f, 23.425f,  0f, 2,  -0.316f, -1f) },
        { "B_CabBot",       new SlotDef( 16.55f, 22.46f,  -0.58f, 22.425f,  0f, 2,  -0.316f, -1f) },
        { "B_WashShelf",    new SlotDef( 14.70f, 23.12f,  12.48f, 23.080f,  0f) },

        // Bedrooms (FloorY=20.10)
        { "M_DresserTop",   new SlotDef( -9.56f, 21.70f,  -2.45f, 21.655f,  0f) },
        { "W_DresserTop",   new SlotDef(-13.80f, 21.70f,  -0.82f, 21.655f,  0f) },

        // Cellar & Garage (Cellar FloorY=7.20, Garage FloorY=1.25)
        { "C_SmallTable",   new SlotDef( -2.35f,  8.76f,  -7.67f,  8.707f,  0f) },
        { "G_ShelfT2_L",    new SlotDef( -3.40f,  4.33f,  -6.05f,  4.270f,  0f) },
        { "G_ShelfT2_M",    new SlotDef( -1.85f,  4.33f,  -6.05f,  4.270f,  0f) },
        { "G_ShelfT2_R",    new SlotDef(  3.42f,  4.33f,  -5.98f,  4.270f,  0f) },

        // Secret Wing (S1 FloorY=20.10, S2 FloorY=17.05, S3/O4 FloorY=12.15)
        { "S1_GreenCab",    new SlotDef(-13.52f, 21.50f, -14.15f, 21.445f, 90f, 0, -13.96f, +1f) },
        // Lowered from high 23.49 tier to chest-height 22.525 tier (Z=-16.75 clear of plant at -17.35 & TB4 at -16.25!)
        { "S1_WallShelf",   new SlotDef(-20.38f, 22.58f, -16.75f, 22.525f, 90f) },
        { "S2_TableRack2",  new SlotDef(  0.65f, 18.74f, -19.12f, 18.673f,  0f) },
        { "S2_MidCab",      new SlotDef( -3.55f, 19.90f, -26.20f, 19.845f,  0f, 2, -25.86f, -1f) },
        // Lowered from above-eye 20.874 tier (Tier 4) to waist-high 18.747 tier (Tier 2) & chest-high 19.788 (Tier 3)
        { "S2_NWShelf2",    new SlotDef( -5.60f, 18.80f, -16.45f, 18.747f, 90f) },
        { "S2_NWShelf3",    new SlotDef( -5.60f, 19.86f, -16.45f, 19.788f, 90f) },
        { "S3_LowCab2",     new SlotDef( -7.48f, 13.81f, -18.68f, 13.755f,  0f, 2, -19.04f, +1f) },
        { "S3_EastShelf2",  new SlotDef(  4.82f, 13.82f, -22.25f, 13.747f, 90f) },
        { "O4_CrowCab3",    new SlotDef( -9.95f, 14.76f, -29.53f, 14.680f,  0f) },
        { "O4_NorthShelf2", new SlotDef(  4.35f, 13.72f, -29.15f, 13.653f,  0f) },

        // Attic (FloorY=26.85; A_WestTableTop replaces floor-level A_EastFloor inside Cube (8)/Galler!)
        { "A_WestTableTop", new SlotDef(-10.60f, 29.22f,  -5.24f, 29.150f,  0f) },
        { "A_WestDrawer2",  new SlotDef( -9.84f, 28.80f,  -5.23f, 28.750f,  0f, -1, 0f, 0f, "AtticDrawer2") },
        { "A_WestDrawer3",  new SlotDef(-11.31f, 28.80f,  -5.23f, 28.750f,  0f, -1, 0f, 0f, "AtticDrawer3") },

        // Gated Containers / Progression Rooms (SurfaceY verified above visual cushion/shelf mesh tops!)
        { "CellarSafe",      new SlotDef(  6.85f,  7.83f,   0.80f,  7.775f,  0f) },
        { "CrazyWallSafe",   new SlotDef(  4.84f, 19.44f, -21.55f, 19.380f,  0f, 0,   4.54f, +1f) },
        { "CarTrunk",        new SlotDef( -0.92f,  2.32f,   0.00f,  2.260f,  0f, -1, 0f, 0f, "Car") },
        { "RemoteCloset",    new SlotDef(  4.35f, 15.76f,   3.20f, 15.702f,  0f) },
        { "PillowCage",      new SlotDef(  2.95f, 18.36f, -16.55f, 18.295f,  0f) },
        { "PillowCageBonus", new SlotDef(  2.95f, 18.36f, -17.08f, 18.295f, 90f) },
        { "CrowCage",        new SlotDef(  7.97f, 15.04f, -40.01f, 14.985f,  0f) },
        { "CrowPlankCab",    new SlotDef( -2.38f, 13.80f, -40.06f, 13.729f,  0f, 2, -39.70f, -1f) },
        { "CrowPlankRack",   new SlotDef( -5.05f, 14.70f, -40.15f, 14.637f,  0f) },
        { "StealDoorRack2",  new SlotDef( -7.40f,  8.74f, -40.05f,  8.673f,  0f) },
        { "StealDoorRack3",  new SlotDef( -7.40f,  9.72f, -40.05f,  9.657f,  0f) },
        { "StealDoorCab",    new SlotDef( -9.95f,  8.74f, -40.06f,  8.676f,  0f, 2, -39.78f, -1f) },
        { "AtticPrison",     new SlotDef(-16.05f, 30.34f,   7.50f, 30.285f,  0f) },
        { "SpiderAttic",     new SlotDef(  5.56f, 35.54f,   9.05f, 35.485f,  0f) },
    };

    private static readonly Dictionary<string, string> DrawerRoomBySlot = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        { "P_Drawer1", "Player" },
        { "P_Drawer2", "Player" },
        { "M_Drawer1", "Mid-South" },
        { "M_Drawer2", "Mid-South" },
        { "W_Drawer1", "West-North" },
        { "W_Drawer2", "West-North" },
        { "L_Drawer1", "LivingRoom" },
        { "D_Drawer1", "BackHallway" },
        { "D_Drawer2", "BackHallway" },
    };

    private static PresetEntry[][] BuildPresets(bool extraLocksOn) => new PresetEntry[][]
    {
        // Index 0 unused (1-based presets)
        Array.Empty<PresetEntry>(),
        // Preset 1
        new[]
        {
            new PresetEntry("MelonPickUp",     "K_FridgeMid"),
            new PresetEntry("SafeKey",         "MelonSecret"),
            new PresetEntry("Vapennyckel",     "CellarSafe"),
            new PresetEntry("Book",            "D_NorthStand"),
            new PresetEntry("Carkey",          "M_Drawer1"),
            new PresetEntry("Hammer",          "CarTrunk"),
            new PresetEntry("Avbitare",        "CrowPlankCab"),
            new PresetEntry("SpecialKey",      "StealDoorRack3"),
            new PresetEntry("Meat",            "K_Freezer"),
            new PresetEntry("HanglockKey",     "SpiderAttic"),
            new PresetEntry("BirdSeedBox",     "B_WashShelf"),
            new PresetEntry("RemoteControl",   "S2_NWShelf3"),
            new PresetEntry("Battery",         "CrowCage"),
            new PresetEntry("HouseKey",        "CrazyWallSafe"),
            new PresetEntry("BrunnsVevPickup", "S1_GreenCab"),
            new PresetEntry("CodePlatta",      "P_Drawer2"),
            new PresetEntry("ChainCutter",     "G_ShelfT2_L"),
            new PresetEntry("Shotgun1",        "PillowCage"),
            new PresetEntry("Shotgun2",        extraLocksOn ? "PillowCageBonus" : "L_Ottoman"),
            new PresetEntry("Shotgun3",        "O4_NorthShelf2"),
            new PresetEntry("WoodenStick",     "A_WestTableTop"),
            new PresetEntry("Bensindunk",      "RemoteCloset"),
        },
        // Preset 2
        new[]
        {
            new PresetEntry("MelonPickUp",     "K_FridgeMid"),
            new PresetEntry("Vapennyckel",     "MelonSecret"),
            new PresetEntry("Hammer",          "StealDoorCab"),
            new PresetEntry("Shotgun2",        "StealDoorRack2"),
            new PresetEntry("Meat",            "D_SideTable"),
            new PresetEntry("Book",            "B_CabTop"),
            new PresetEntry("SafeKey",         "W_Drawer1"),
            new PresetEntry("Avbitare",        "CellarSafe"),
            new PresetEntry("Carkey",          "AtticPrison"),
            new PresetEntry("SpecialKey",      "CarTrunk"),
            new PresetEntry("HouseKey",        "SpiderAttic"),
            new PresetEntry("BirdSeedBox",     "K_Peninsula"),
            new PresetEntry("HanglockKey",     "CrowCage"),
            new PresetEntry("RemoteControl",   "CrazyWallSafe"),
            new PresetEntry("Battery",         "CrowPlankRack"),
            new PresetEntry("BrunnsVevPickup", "A_WestDrawer3"),
            new PresetEntry("CodePlatta",      extraLocksOn ? "PillowCageBonus" : "L_TvLeft"),
            new PresetEntry("ChainCutter",     "S2_NWShelf2"),
            new PresetEntry("Bensindunk",      "PillowCage"),
            new PresetEntry("Shotgun1",        "RemoteCloset"),
            new PresetEntry("Shotgun3",        "G_ShelfT2_R"),
            new PresetEntry("WoodenStick",     "M_DresserTop"),
        },
        // Preset 3
        new[]
        {
            new PresetEntry("MelonPickUp",     "D_SideTable"),
            new PresetEntry("Carkey",          "MelonSecret"),
            new PresetEntry("Avbitare",        "CarTrunk"),
            new PresetEntry("Book",            "B_CabBot"),
            new PresetEntry("SafeKey",         "M_Drawer2"),
            new PresetEntry("Hammer",          "CellarSafe"),
            new PresetEntry("Vapennyckel",     "AtticPrison"),
            new PresetEntry("BirdSeedBox",     "CrowPlankCab"),
            new PresetEntry("SpecialKey",      "CrowCage"),
            new PresetEntry("Meat",            "K_FridgeTop"),
            new PresetEntry("HouseKey",        "StealDoorRack3"),
            new PresetEntry("HanglockKey",     "CrazyWallSafe"),
            new PresetEntry("RemoteControl",   "L_Drawer1"),
            new PresetEntry("Battery",         "SpiderAttic"),
            new PresetEntry("BrunnsVevPickup", "P_Drawer1"),
            new PresetEntry("CodePlatta",      "S2_NWShelf2"),
            new PresetEntry("ChainCutter",     "RemoteCloset"),
            new PresetEntry("Shotgun1",        "PillowCage"),
            new PresetEntry("Shotgun2",        extraLocksOn ? "PillowCageBonus" : "S3_EastShelf2"),
            new PresetEntry("Shotgun3",        "W_DresserTop"),
            new PresetEntry("WoodenStick",     "K_PeninsulaTop"),
            new PresetEntry("Bensindunk",      "G_ShelfT2_M"),
        },
        // Preset 4
        new[]
        {
            new PresetEntry("MelonPickUp",     "K_FridgeMid"),
            new PresetEntry("HanglockKey",     "MelonSecret"),
            new PresetEntry("Book",            "M_DresserTop"),
            new PresetEntry("RemoteControl",   "W_Drawer2"),
            new PresetEntry("SafeKey",         "RemoteCloset"),
            new PresetEntry("Hammer",          "G_ShelfT2_R"),
            new PresetEntry("Vapennyckel",     "CrowPlankRack"),
            new PresetEntry("Avbitare",        "StealDoorRack2"),
            new PresetEntry("Carkey",          "AtticPrison"),
            new PresetEntry("Bensindunk",      "CarTrunk"),
            new PresetEntry("SpecialKey",      "CellarSafe"),
            new PresetEntry("Meat",            "K_Oven"),
            new PresetEntry("HouseKey",        "SpiderAttic"),
            new PresetEntry("BirdSeedBox",     "PillowCage"),
            new PresetEntry("Battery",         "CrazyWallSafe"),
            new PresetEntry("BrunnsVevPickup", "D_Drawer1"),
            new PresetEntry("CodePlatta",      "L_NightW"),
            new PresetEntry("ChainCutter",     "S3_EastShelf2"),
            new PresetEntry("Shotgun1",        "CrowPlankCab"),
            new PresetEntry("Shotgun2",        extraLocksOn ? "PillowCageBonus" : "K_LowCab2Mid"),
            new PresetEntry("Shotgun3",        "S2_NWShelf2"),
            new PresetEntry("WoodenStick",     "L_SofaSeat"),
        },
        // Preset 5 (Fixed hard softlock: Melon -> Vapennyckel -> Crossbow -> StealDoor -> Hammer -> Attic/Crow/Spider!)
        new[]
        {
            new PresetEntry("MelonPickUp",     "S2_TableRack2"),
            new PresetEntry("Vapennyckel",     "MelonSecret"),
            new PresetEntry("Meat",            "K_FridgeMid"),
            new PresetEntry("SpecialKey",      "SpiderAttic"),
            new PresetEntry("Hammer",          "StealDoorRack2"),
            new PresetEntry("Book",            "A_WestTableTop"),
            new PresetEntry("SafeKey",         "M_Drawer1"),
            new PresetEntry("Avbitare",        "CellarSafe"),
            new PresetEntry("HouseKey",        "AtticPrison"),
            new PresetEntry("Carkey",          "CrazyWallSafe"),
            new PresetEntry("BirdSeedBox",     "O4_CrowCab3"),
            new PresetEntry("HanglockKey",     "CrowCage"),
            new PresetEntry("Shotgun3",        "CarTrunk"),
            new PresetEntry("RemoteControl",   "CrowPlankCab"),
            new PresetEntry("Battery",         "K_PeninsulaTop"),
            new PresetEntry("BrunnsVevPickup", "B_WashShelf"),
            new PresetEntry("CodePlatta",      "D_Drawer2"),
            new PresetEntry("ChainCutter",     "L_NightS"),
            new PresetEntry("Bensindunk",      "PillowCage"),
            new PresetEntry("Shotgun1",        "RemoteCloset"),
            new PresetEntry("Shotgun2",        extraLocksOn ? "PillowCageBonus" : "S3_LowCab2"),
            new PresetEntry("WoodenStick",     "O4_NorthShelf2"),
        },
    };

    private static string ResolveGoName(string itemKey, int preset)
    {
        switch (itemKey)
        {
            case "MelonPickUp":     return "MelonPickUpPL" + preset;
            case "SafeKey":         return "SafeKeyPL" + preset;
            case "Vapennyckel":     return (preset >= 4 ? "VapennyckelPl" : "VapennyckelPL") + preset;
            case "Book":            return "Book_PL" + preset;
            case "Carkey":          return "CarkeyPL" + preset;
            case "Hammer":          return "HammerPL" + preset;
            case "Avbitare":        return "AvbitarePL" + preset;
            case "SpecialKey":      return "SpecialKey_PL" + preset;
            case "Meat":            return "Meat_PL" + preset;
            case "HanglockKey":     return "HanglockKeyPL" + preset;
            case "BirdSeedBox":     return "BirdSeedBoxPL" + preset;
            case "RemoteControl":   return "RemoteControl_PL" + preset;
            case "Battery":         return "BatteryPL" + preset;
            case "HouseKey":        return "HouseKeyPL" + preset;
            case "BrunnsVevPickup": return "BrunnsVevPickupPL" + preset;
            case "CodePlatta":      return "CodePlattaPL" + preset;
            case "ChainCutter":     return "ChainCutter_PL" + preset;
            case "Shotgun1":        return "Shotgun1_PL" + preset;
            case "Shotgun2":        return "Shotgun2_PL" + preset;
            case "Shotgun3":        return "Shotgun3_PL" + preset;
            case "WoodenStick":     return "WoodenStick_PL" + preset;
            case "Bensindunk":      return "Bensindunk_PL" + preset;
            default:                return itemKey;
        }
    }

    private static int appliedSceneHandle = int.MinValue;
    private static int appliedPresetNumber = 0;
    private static float appliedAtUnscaledTime = -1f;
    private static bool earlyGuardChecked = false;
    private static bool finalGuardVerified = false;
    private static readonly List<AtticDrawerFollower> AtticFollowers = new List<AtticDrawerFollower>();
    private static readonly List<PlacedGuardRecord> PlacedRecords = new List<PlacedGuardRecord>();

    internal static void ResetScene()
    {
        appliedSceneHandle = int.MinValue;
        appliedPresetNumber = 0;
        appliedAtUnscaledTime = -1f;
        earlyGuardChecked = false;
        finalGuardVerified = false;
        AtticFollowers.Clear();
        PlacedRecords.Clear();
    }

    private static string GetTransformPath(Transform tf)
    {
        if (tf == null) return "";
        string path = tf.name;
        var cur = tf.parent;
        while (cur != null)
        {
            path = cur.name + "/" + path;
            cur = cur.parent;
        }
        return path;
    }

    private static bool IsExcludedHolder(Transform tf)
    {
        for (var cur = tf; cur != null; cur = cur.parent)
        {
            string n = cur.name;
            if (n == "HandHoldObjects" || n == "ShootGunButtonParent" || n == "LekhusToyLock")
                return true;
        }
        return false;
    }

    private static bool IsKnownPresetItemName(string nm)
    {
        if (string.IsNullOrEmpty(nm)) return false;
        return nm.StartsWith("MelonPickUpPL", StringComparison.Ordinal) ||
               nm.StartsWith("SafeKeyPL", StringComparison.Ordinal) ||
               nm.StartsWith("Vapennyckel", StringComparison.Ordinal) ||
               nm.StartsWith("Book_PL", StringComparison.Ordinal) ||
               nm.StartsWith("CarkeyPL", StringComparison.Ordinal) ||
               nm.StartsWith("HammerPL", StringComparison.Ordinal) ||
               nm.StartsWith("AvbitarePL", StringComparison.Ordinal) ||
               nm.StartsWith("SpecialKey_PL", StringComparison.Ordinal) ||
               nm.StartsWith("Meat_PL", StringComparison.Ordinal) ||
               nm.StartsWith("HanglockKeyPL", StringComparison.Ordinal) ||
               nm.StartsWith("BirdSeedBoxPL", StringComparison.Ordinal) ||
               nm.StartsWith("RemoteControl_PL", StringComparison.Ordinal) ||
               nm.StartsWith("BatteryPL", StringComparison.Ordinal) ||
               nm.StartsWith("HouseKeyPL", StringComparison.Ordinal) ||
               nm.StartsWith("BrunnsVevPickupPL", StringComparison.Ordinal) ||
               nm.StartsWith("CodePlattaPL", StringComparison.Ordinal) ||
               nm.StartsWith("ChainCutter_PL", StringComparison.Ordinal) ||
               nm.StartsWith("Shotgun1_PL", StringComparison.Ordinal) ||
               nm.StartsWith("Shotgun2_PL", StringComparison.Ordinal) ||
               nm.StartsWith("Shotgun3_PL", StringComparison.Ordinal) ||
               nm.StartsWith("WoodenStick_PL", StringComparison.Ordinal) ||
               nm.StartsWith("Bensindunk_PL", StringComparison.Ordinal);
    }

    private static void EnsurePickupEnabled(Transform tf, bool makeKinematic = false)
    {
        if (tf == null) return;
        if (!tf.gameObject.activeSelf)
            tf.gameObject.SetActive(true);
        foreach (var r in tf.GetComponentsInChildren<Renderer>(true))
            if (r != null && !r.enabled) r.enabled = true;
        foreach (var c in tf.GetComponentsInChildren<Collider>(true))
            if (c != null && !c.enabled) c.enabled = true;
        var rb = tf.GetComponent<Rigidbody>();
        if (rb != null)
        {
            if (!rb.isKinematic)
            {
                rb.velocity = Vector3.zero;
                rb.angularVelocity = Vector3.zero;
            }
            if (makeKinematic)
            {
                rb.isKinematic = true;
                rb.useGravity = false;
            }
        }
    }

    internal static void TryApply(int activeSceneHandle)
    {
        if (appliedSceneHandle == activeSceneHandle) return;

        var byName = new Dictionary<string, Transform>(StringComparer.Ordinal);
        var randomPlaceRoots = new Transform[6];
        int activePreset = 0;
        Transform keyDropRoot = null;
        Transform carRoot = null;
        Transform atticDrawer2Root = null;
        Transform atticDrawer3Root = null;
        Transform tbPlace2Tb1 = null;
        Transform tbPlace3Tb1 = null;
        Transform tbPlace3Tb3 = null;

        foreach (var obj in Resources.FindObjectsOfTypeAll(Il2CppType.Of<Transform>()))
        {
            var tf = obj?.TryCast<Transform>();
            if (tf == null || tf.gameObject == null || tf.gameObject.scene.handle != activeSceneHandle) continue;

            string nm = tf.name;
            if (nm.StartsWith("RandomPlace", StringComparison.Ordinal) && nm.Length == 12 &&
                tf.parent != null && tf.parent.name == "UsefulObjects")
            {
                int idx = nm[11] - '0';
                if (idx >= 1 && idx <= 5)
                {
                    randomPlaceRoots[idx] = tf;
                    if (tf.gameObject.activeInHierarchy)
                        activePreset = idx;
                }
                continue;
            }

            if (nm == "KeyDropPoint1" && tf.parent != null && tf.parent.name == "GiljotinParent2")
            {
                keyDropRoot = tf;
                continue;
            }
            if (nm == "Car" && tf.parent != null && tf.parent.name == "HouseUpdate4Test11Garage")
            {
                carRoot = tf;
                continue;
            }
            if (nm == "Loda" && tf.parent != null)
            {
                string full = GetTransformPath(tf);
                if (full.EndsWith("Vind2_2/LodaParent (2)/Loda", StringComparison.Ordinal))
                    atticDrawer2Root = tf;
                else if (full.EndsWith("Vind2_2/LodaParent (3)/Loda", StringComparison.Ordinal))
                    atticDrawer3Root = tf;
                continue;
            }
            if (nm == "TB1" && tf.parent != null)
            {
                if (tf.parent.name == "TBplace2") tbPlace2Tb1 = tf;
                else if (tf.parent.name == "TBplace3") tbPlace3Tb1 = tf;
                continue;
            }
            if (nm == "TB3" && tf.parent != null && tf.parent.name == "TBplace3")
            {
                tbPlace3Tb3 = tf;
                continue;
            }

            if (IsKnownPresetItemName(nm) && !IsExcludedHolder(tf) && !byName.ContainsKey(nm))
                byName[nm] = tf;
        }

        // Wait for Granny's startup preset selection before applying or finalizing room drawers.
        if (activePreset == 0) return;

        AtticFollowers.Clear();
        PlacedRecords.Clear();

        Transform activeRandomPlaceRoot = randomPlaceRoots[activePreset];
        if (tbPlace2Tb1 != null)
            MiSideEnvironment.SnapCabinetPickup(tbPlace2Tb1, new Vector3(-2.72f, 8.75f, -7.67f), 8.707f, 0f);
        if (tbPlace3Tb1 != null)
            MiSideEnvironment.SnapCabinetPickup(tbPlace3Tb1, new Vector3(5.45f, 15.75f, 3.18f), 15.702f, 0f);
        if (tbPlace3Tb3 != null)
            MiSideEnvironment.SnapCabinetPickup(tbPlace3Tb3, new Vector3(12.35f, 26.99f, 4.94f), 26.945f, 0f);

        bool extraLocksOn = MiSideEnvironment.IsExtraLocksActivePublic();
        bool safeCardInPocket = CitlaliAnimExtras.IsSafeCardInCitlaliPocket(activeSceneHandle);

        PresetEntry[] entries = BuildPresets(extraLocksOn)[activePreset];
        Transform melonSecretTf = null;
        int movedCount = 0;

        for (int i = 0; i < entries.Length; i++)
        {
            PresetEntry e = entries[i];
            string goName = ResolveGoName(e.ItemKey, activePreset);

            if (MiSideEnvironment.IsRemovedUnusedItemNamePublic(goName, extraLocksOn))
                continue;

            // Leave Citlali's pocket card completely untouched so CitlaliAnimExtras retains sole ownership.
            if ((safeCardInPocket && e.ItemKey == "BrunnsVevPickup") ||
                (!safeCardInPocket && e.ItemKey == "CodePlatta"))
                continue;

            if (!byName.TryGetValue(goName, out var tf) || tf == null)
            {
                Log?.Invoke("[ItemPresets] Missing object for preset " + activePreset + ": " + goName);
                continue;
            }

            if (e.SlotKey == "MelonSecret")
            {
                if (keyDropRoot != null)
                {
                    // Preserve 100% native Granny world scale! Never pass worldPositionStays=false
                    // because KeyDropPoint1 sits under GiljotinParent2 (lossyScale ~ 0.03x), which
                    // shrunk preset keys 33x and broke their colliders.
                    tf.SetParent(keyDropRoot, true);
                    tf.position = keyDropRoot.position;
                    EnsurePickupEnabled(tf);
                    melonSecretTf = tf;
                    PlacedRecords.Add(new PlacedGuardRecord
                    {
                        Item = tf,
                        ExpectedParent = keyDropRoot,
                        SlotKey = e.SlotKey,
                        ExpectedPos = tf.position,
                        ExpectedRot = tf.rotation,
                        IsMelonSecret = true
                    });
                    movedCount++;
                }
                continue;
            }

            bool isCardItem = e.ItemKey == "BrunnsVevPickup" || e.ItemKey == "CodePlatta";

            if (DrawerRoomBySlot.TryGetValue(e.SlotKey, out string roomKey))
            {
                tf.SetParent(null, true);
                if (isCardItem)
                    tf.localScale = new Vector3(0.0056f, 0.0056f, 0.0056f);
                if (activeRandomPlaceRoot != null)
                    tf.SetParent(activeRandomPlaceRoot, true);
                EnsurePickupEnabled(tf, true);
                MiSideEnvironment.QueueDrawerItem(roomKey, tf);
                PlacedRecords.Add(new PlacedGuardRecord
                {
                    Item = tf,
                    ExpectedParent = activeRandomPlaceRoot,
                    SlotKey = e.SlotKey,
                    IsCardItem = isCardItem,
                    IsDrawerItem = true
                });
                movedCount++;
                continue;
            }

            if (!Slots.TryGetValue(e.SlotKey, out SlotDef slot))
            {
                Log?.Invoke("[ItemPresets] Unknown slot " + e.SlotKey + " for " + goName);
                continue;
            }

            Transform atticDrawerToFollow = null;
            Transform targetParent = activeRandomPlaceRoot;
            if (slot.ParentTag == "Car" && carRoot != null)
                targetParent = carRoot;
            else if (slot.ParentTag == "AtticDrawer2" && atticDrawer2Root != null)
                atticDrawerToFollow = atticDrawer2Root; // Keep parent=activeRandomPlaceRoot (uniform scale!) & follow drawer!
            else if (slot.ParentTag == "AtticDrawer3" && atticDrawer3Root != null)
                atticDrawerToFollow = atticDrawer3Root;

            // ALWAYS orient & snap in clean world space (scale 1,1,1) FIRST so non-uniform or tiny parents
            // (Car, AtticDrawer Loda, ByroLoda, KeyDropPoint1) NEVER shear or corrupt item bounds/colliders!
            tf.SetParent(null, true);
            if (isCardItem)
                tf.localScale = new Vector3(0.0056f, 0.0056f, 0.0056f);
            EnsurePickupEnabled(tf, true);
            MiSideEnvironment.SnapCabinetPickup(tf, slot.Pos, slot.SurfaceY, slot.Yaw,
                slot.DoorAxis, slot.DoorPlane, slot.InteriorSign);
            if (targetParent != null)
                tf.SetParent(targetParent, true);

            if (atticDrawerToFollow != null)
            {
                AtticFollowers.Add(new AtticDrawerFollower
                {
                    Item = tf,
                    Drawer = atticDrawerToFollow,
                    LastDrawerPos = atticDrawerToFollow.position,
                    LastItemPos = tf.position,
                    Detached = false
                });
            }

            PlacedRecords.Add(new PlacedGuardRecord
            {
                Item = tf,
                ExpectedParent = targetParent,
                SlotKey = e.SlotKey,
                ExpectedPos = tf.position,
                ExpectedRot = tf.rotation,
                IsCardItem = isCardItem,
                IsDrawerItem = atticDrawerToFollow != null
            });
            movedCount++;
        }

        // Suppress stale non-active items inside KeyDropPoint1 so cutting the melon reveals only the active preset secret.
        if (keyDropRoot != null)
        {
            for (int ci = 0; ci < keyDropRoot.childCount; ci++)
            {
                var ch = keyDropRoot.GetChild(ci);
                if (ch == null || ch == melonSecretTf) continue;
                if (ch.gameObject.activeSelf)
                    ch.gameObject.SetActive(false);
            }
        }

        MiSideEnvironment.FinalizeAllRoomDrawers();
        // Capture final drawer positions for drawer-placed guard records
        for (int i = 0; i < PlacedRecords.Count; i++)
        {
            var rec = PlacedRecords[i];
            if (rec.IsDrawerItem && rec.Item != null)
            {
                rec.ExpectedPos = rec.Item.position;
                rec.ExpectedRot = rec.Item.rotation;
            }
        }

        appliedSceneHandle = activeSceneHandle;
        appliedPresetNumber = activePreset;
        appliedAtUnscaledTime = Time.unscaledTime;
        earlyGuardChecked = false;
        finalGuardVerified = false;

        Log?.Invoke("[ItemPresets] Applied preset=" + activePreset +
            " (extraLocks=" + extraLocksOn + ", safeCardInPocket=" + safeCardInPocket +
            ", moved=" + movedCount + ", melonSecret=" + (melonSecretTf != null ? melonSecretTf.name : "none") + ").");
    }

    internal static void Tick(int activeSceneHandle)
    {
        if (appliedSceneHandle != activeSceneHandle) return;

        // 1. Uniform-scale Attic drawer followers (slides item cleanly with Loda without 3.4x non-uniform shear!)
        for (int i = 0; i < AtticFollowers.Count; i++)
        {
            var f = AtticFollowers[i];
            if (f.Detached || f.Item == null || f.Drawer == null) continue;
            if (!f.Item.gameObject.activeInHierarchy)
            {
                f.Detached = true;
                continue;
            }
            Vector3 dPos = f.Drawer.position;
            Vector3 delta = dPos - f.LastDrawerPos;
            f.LastDrawerPos = dPos;
            if (delta.sqrMagnitude > 1e-10f)
            {
                if ((f.Item.position - f.LastItemPos).sqrMagnitude > 0.16f)
                {
                    f.Detached = true;
                    continue;
                }
                f.Item.position += delta;
                f.LastItemPos = f.Item.position;
            }
        }

        // 2. Post-init self-healing guard during startup wake-up window (+0.4s and +1.5s)
        //    Catches any late vanilla Granny Start()/Coroutine that deactivates or displaces an active preset item!
        if (finalGuardVerified || appliedAtUnscaledTime < 0f) return;
        float elapsed = Time.unscaledTime - appliedAtUnscaledTime;
        if (!earlyGuardChecked && elapsed >= 0.40f)
        {
            earlyGuardChecked = true;
            RunPostInitGuard(false);
        }
        else if (elapsed >= 1.50f)
        {
            finalGuardVerified = true;
            RunPostInitGuard(true);
        }
    }

    private static void RunPostInitGuard(bool logSummary)
    {
        int totalChecked = 0, activeOk = 0, colOk = 0, restored = 0;
        for (int i = 0; i < PlacedRecords.Count; i++)
        {
            var rec = PlacedRecords[i];
            if (rec == null || rec.Item == null) continue;
            if (rec.IsMelonSecret) continue; // Lives under inactive KeyDropPoint1 until Melon is sliced
            totalChecked++;

            bool needsRestore = false;
            if (rec.ExpectedParent != null && rec.Item.parent != rec.ExpectedParent)
                needsRestore = true;
            if (!rec.Item.gameObject.activeInHierarchy)
                needsRestore = true;
            if (!rec.IsDrawerItem && (rec.Item.position - rec.ExpectedPos).sqrMagnitude > 0.12f)
                needsRestore = true;

            if (needsRestore)
            {
                if (rec.ExpectedParent != null && rec.Item.parent != rec.ExpectedParent)
                    rec.Item.SetParent(rec.ExpectedParent, true);
                if (!rec.IsDrawerItem)
                {
                    rec.Item.position = rec.ExpectedPos;
                    rec.Item.rotation = rec.ExpectedRot;
                }
                EnsurePickupEnabled(rec.Item, true);
                restored++;
                Log?.Invoke("[ItemPresets] Post-init guard restored " + rec.Item.name +
                    " at slot=" + rec.SlotKey + " pos=" + rec.Item.position.ToString("F2"));
            }

            if (rec.Item.gameObject.activeInHierarchy) activeOk++;
            bool hasEnabledCol = false;
            foreach (var c in rec.Item.GetComponentsInChildren<Collider>(true))
                if (c != null && c.enabled) { hasEnabledCol = true; break; }
            if (hasEnabledCol) colOk++;
        }

        if (logSummary)
        {
            Log?.Invoke("[ItemPresets] Verified preset=" + appliedPresetNumber +
                ": checked=" + totalChecked + ", active=" + activeOk +
                ", colliders=" + colOk + ", restored=" + restored + ".");
        }
    }
}
