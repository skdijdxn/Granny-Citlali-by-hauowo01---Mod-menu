using System;
using System.Collections.Generic;
using System.IO;
using BepInEx;
using Il2CppInterop.Runtime;
using UnityEngine;
using UnityEngine.AI;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;

// Native Mila room materials, ceilings, wood trim, kitchen window+blinds, and interior doors.
// Target geometry is exported from only the rendered static-batch ranges; collision and gameplay objects stay intact.
internal static class MiSideEnvironment
{
    private sealed class Replacement
    {
        internal Renderer Original;
        internal GameObject Object;
        internal Mesh Mesh;
    }
    private sealed class DoorReplacement
    {
        internal MeshRenderer Renderer;
        internal MeshFilter Filter;
        internal Mesh OriginalMesh, ReplacedMesh;
        internal Material[] OriginalMaterials;
    }
    private sealed class Surface
    {
        internal string File, Object, Material;
        internal Surface(string file, string obj, string material) { File = file; Object = obj; Material = material; }
    }
    private static readonly Surface[] Surfaces = {
        new Surface("floor", "GolvHuset //FIXAD", "HouseFloorBaked2Test3"),
        new Surface("walls", "HouseNy", "HouseBakedTexture2Test6_2"),
        new Surface("oldfloor", "Golv1 //FIXAD", "HouseUpdateGolv"),
        new Surface("oldwalls", "OldHouseWalls", "TextureAtlas_OldHouse"),
        new Surface("cellar", "Del2Cellar", "HouseUpdateTest5_2"),
        new Surface("attic", "Vind", "HouseUpdateVind1_1")
    };
    private static readonly HashSet<string> DoorTargets = new HashSet<string>(StringComparer.Ordinal) {
        "Innerdoor", "InnerdoorVind", "SmallDoor", "OuthouseDoor", "BastuDoor", "LekhusDoor", "prisonDoor"
    };
    private static readonly float[] FloorLevels = { 7.42f, 12.10f, 13.27f, 20.10f, 26.90f };

    private static readonly List<Replacement> Replacements = new List<Replacement>();
    private static readonly Dictionary<string, Mesh> CachedSurfaceMeshes = new Dictionary<string, Mesh>(StringComparer.Ordinal);
    private static readonly List<Renderer> DuplicateFloors = new List<Renderer>();
    private static readonly List<DoorReplacement> DoorReplacements = new List<DoorReplacement>();
    private static readonly HashSet<int> ReplacedDoorIds = new HashSet<int>();
    private static int sceneScanPasses;
    private sealed class ShiftedProp
    {
        internal Transform Transform;
        internal Vector3 OriginalLocalPosition;
    }
    private static readonly List<ShiftedProp> ShiftedKitchenProps = new List<ShiftedProp>();
    private static readonly List<GameObject> BedroomWindows = new List<GameObject>();
    private static readonly List<GameObject> HallWindows = new List<GameObject>();
    internal static readonly Dictionary<string, Material> Materials = new Dictionary<string, Material>();
    private static UnityEngine.Object bundle;
    private static Vector3[] doorTemplateV, doorTemplateN;
    private static Vector2[] doorTemplateUV;
    private static int[] doorTemplateI;
    private static Mesh windowMesh, bathroomWindowMesh, bedroomWindowMesh, hallWindowMesh, kitchenTableMesh, sofaChairMesh, livingSofaMesh, livingTvMesh, cardboardBoxMesh, playerDeskMesh;
    private static Mesh hsrBookMesh, hsrBookSpineMesh, hsrBookBackMesh, hsrBookFrontMesh;
    private static Material[] hsrBookMats;
    private static readonly List<Texture2D> HsrBookTextures = new List<Texture2D>();
    private static readonly List<DoorReplacement> BookReplacements = new List<DoorReplacement>();
    private static readonly HashSet<int> ReplacedBookIds = new HashSet<int>();
    private static GameObject hsrAnimatedBookGo;
    private static Transform hsrAnimatedBookFrontPivot;
    private static Transform hsrAnimatedBookSpinePivot;
    private static float hsrBookOpenT;
    private static Mesh bathroomToiletMesh, bathroomMirrorMesh, bathroomDecorMesh, backyardDiningMesh;
    private static string[] bathroomDecorMatNames;
    private static Texture2D monitorScreenTex;
    private static Material monitorScreenMat;
    private static Vector3[] playerDeskColliderCenters, playerDeskColliderSizes;
    private static Vector3[] bathroomToiletColCenters, bathroomToiletColSizes;
    private static Vector3[] bathroomDecorColCenters, bathroomDecorColSizes;
    private static Vector3[] backyardDiningColCenters, backyardDiningColSizes;
    private static Mesh[] bedroomPropMeshes;
    private static GameObject window, bathroomWindow, kitchenTable, sofaChairs, livingSofa, livingTv, playerDesk;
    private static GameObject bathroomToilet, bathroomMirror, bathroomDecor, backyardDining;
    private static readonly string[] RandomBedroomThemes = { "cappie", "longhair", "sleepy", "kind" };
    private static readonly System.Random BedroomRng = new System.Random();
    private static GameObject bedroomPlayerMila, bedroomMidRandom, bedroomWestRandom;
    private static Mesh bedroomPlayerMilaMesh, bedroomMidRandomMesh, bedroomWestRandomMesh;
    private static string chosenMidTheme = "", chosenWestTheme = "";
    private static Mesh midWardrobeFrameMesh, midWardrobeDoorLMesh, midWardrobeDoorRMesh, secretWardrobeMesh;
    private static Vector3[] midWardrobeFrameColCenters, midWardrobeFrameColSizes;
    private static Vector3 midWardrobeHingeL, midWardrobeDoorLColCenter, midWardrobeDoorLColSize;
    private static Vector3 midWardrobeHingeR, midWardrobeDoorRColCenter, midWardrobeDoorRColSize;
    private static Vector3 secretWardrobeColCenter, secretWardrobeColSize;
    private static GameObject midWalkthroughWardrobe;
    private static Transform midWardrobeDoorLPivot, midWardrobeDoorRPivot;
    internal static BoxCollider MidWardrobeDoorLCollider, MidWardrobeDoorRCollider;
    private static bool midWardrobeOpen;
    private static float midWardrobeOpenT;
    private static float midWardrobeLastAiOpenAt = -10f;
    private static EnemyAIGranny cachedWardrobeAi;
    private static MeshFilter secretBookshelfFilter;
    private static MeshRenderer secretBookshelfRenderer;
    private static BoxCollider secretBookshelfCollider;
    private static Mesh secretBookshelfOrigMesh;
    private static Material[] secretBookshelfOrigMats;
    private static Vector3 secretBookshelfOrigColCenter, secretBookshelfOrigColSize;
    private static Mesh extraLockMotorMesh;
    private static Vector3 extraLockSrcOrigin, extraLockDstOrigin;
    private static float extraLockRotYDeg;
    private static bool extraLockRelocated;
    private static MeshFilter extraLockMotorFilter;
    private static Mesh extraLockMotorOrigMesh;
    private sealed class DeskDrawerDef
    {
        internal string Name, MatName, ThemeFilter;
        internal bool IsLocked;
        internal Vector3 ClosedPos, SlideDelta;
        internal Vector3 FrontColCenter, FrontColSize;
        internal Vector3 FloorColCenter, FloorColSize;
        internal Vector3 InnerFloorLocalPos, InnerSize;
        internal Mesh Mesh;
    }
    private sealed class DeskDrawerInstance
    {
        internal string Name;
        internal Transform Transform;
        internal BoxCollider Collider;
        internal Vector3 ClosedPos, OpenPos, SlideDir;
        internal Vector3 InnerFloorLocalPos, InnerSize;
        internal bool IsLocked;
        internal bool IsBookUnlockable;
        internal bool IsOpen;
        internal float OpenT;
        internal float RattleT;
    }
    private sealed class DrawerAttachedItem
    {
        internal Transform Item;
        internal DeskDrawerInstance Drawer;
        internal Vector3 LastPos;
        internal bool Detached;
    }
    private static DeskDrawerDef[] deskDrawerDefs;
    private static GameObject deskDrawersRoot;
    private static readonly List<DeskDrawerInstance> DeskDrawers = new List<DeskDrawerInstance>();
    private static readonly List<DrawerAttachedItem> DrawerAttachedItems = new List<DrawerAttachedItem>();
    private static readonly List<Transform> PendingPlayerDrawerItems = new List<Transform>();
    private static readonly List<Transform> PendingMidDrawerItems = new List<Transform>();
    private static readonly List<Transform> PendingWestDrawerItems = new List<Transform>();
    private static readonly List<Transform> PendingLivingDrawerItems = new List<Transform>();
    private static readonly List<Transform> PendingBackHallwayDrawerItems = new List<Transform>();
    private static float lastExternalNoiseAt = -10f;
    private static float crazySafeUnlockedAt = -100f;
    private sealed class LampUprightHold
    {
        internal Transform Tf;
        internal Rigidbody Rb;
        internal Vector3 Pos;
        internal Quaternion Rot;
        internal Vector3 CenterOfMass;
    }
    private static readonly List<LampUprightHold> SettlingLamps = new List<LampUprightHold>();
    private static int lampSettleFrames;
    internal static bool WasSafeUnlockedRecently => (Time.unscaledTime - crazySafeUnlockedAt) < 1.5f;
    private static string currentWestTheme = "";
    private static AudioClip cachedLockedDoorClip;
    private static float lastLockedSoundAt = -10f;
    private static GameObject sealedClosetWall;
    private static GameObject sealedBackdoorWall;
    private static Mesh backyardCleanMesh;
    private static GameObject backyardCleanGo;
    private static MeshRenderer backyardOrigRenderer;
    private static Mesh momPlaceCleanMesh;
    private static GameObject momPlaceCleanGo;
    private static MeshRenderer momPlaceOrigRenderer;
    private static bool momRoomCleaned;
    private static bool bookUnlockTriggered;
    private static GameObject cachedAnimatedBook;
    private static GameObject cachedOldMomHang;
    private static GameObject cachedOldMomCrawl;
    private static GameObject cachedMomChainedSkaBort;
    private static GameObject cachedSpiderKey;
    private static GameObject cachedSpiderKeyParent;
    private static bool tavlaSR1Fixed;
    private static GameObject cachedTavlaSR1;
    private static Transform cachedSPTavlaSR1;
    private static bool bedHidingDisabled;
    private static readonly List<GameObject> CachedBedPictures = new List<GameObject>();
    private sealed class BathCabDoorDef
    {
        internal string Name;
        internal Vector3 HingePos, ColCenter, ColSize;
        internal float OpenDeg;
        internal Mesh Mesh;
    }
    private sealed class BathCabDoorInstance
    {
        internal Transform Pivot;
        internal BoxCollider Collider;
        internal float OpenDeg;
        internal bool IsOpen;
        internal float OpenT;
    }
    private static BathCabDoorDef[] bathCabDoorDefs;
    private static GameObject bathCabDoorsRoot;
    private static readonly List<BathCabDoorInstance> BathCabDoors = new List<BathCabDoorInstance>();
    private sealed class SleepyPillowDef
    {
        internal string Name;
        internal float Dx, Dz;
        internal Vector3 Size;
        internal Mesh Mesh;
    }
    private static SleepyPillowDef[] sleepyPillowDefs;
    private static GameObject sleepyPillowsRoot;
    private static Mesh midShelfPlantMesh;
    private static string[] midShelfPlantMatNames;
    private static GameObject midShelfPlant;
    private static bool midShelfHasSpawnedItem;
    private static float midShelfRecheckTimer;
    private static Mesh kitchenDecorMesh;
    private static string[] kitchenDecorMatNames;
    private static Vector3[] kitchenDecorColCenters;
    private static Vector3[] kitchenDecorColSizes;
    private static GameObject kitchenDecor;
    private static Mesh kitchenPlantFoliageMesh;
    private static string[] kitchenPlantFoliageMatNames;
    private static GameObject kitchenPlantFoliage;
    private static Mesh livingRoomDecorMesh;
    private static string[] livingRoomDecorMatNames;
    private static Vector3[] livingRoomDecorColCenters;
    private static Vector3[] livingRoomDecorColSizes;
    private static GameObject livingRoomDecor;
    private static Mesh cappieDiningMesh;
    private static string[] cappieDiningMatNames;
    private static Vector3[] cappieDiningColCenters;
    private static Vector3[] cappieDiningColSizes;
    private static GameObject cappieDining;
    private static Mesh floorLampMesh;
    private static bool floorLampsReplaced;
    private static readonly Dictionary<string, Mesh> BrokenFloorMeshes = new Dictionary<string, Mesh>(StringComparer.Ordinal);
    private static bool brokenFloorReplaced;
    private sealed class KitchenDoorDef
    {
        internal string Name;
        internal string[] MatNames;
        internal Vector3 HingePos, HingeAxis, ColCenter, ColSize;
        internal float OpenDeg;
        internal Mesh Mesh;
    }
    private sealed class KitchenDoorInstance
    {
        internal string Name;
        internal Transform Pivot;
        internal BoxCollider Collider;
        internal MeshRenderer Renderer;
        internal Vector3 HingeAxis;
        internal float OpenDeg;
        internal bool IsOpen;
        internal float OpenT;
    }
    private static KitchenDoorDef[] kitchenDoorDefs;
    private static GameObject kitchenDoorsRoot;
    private static readonly List<KitchenDoorInstance> KitchenDoors = new List<KitchenDoorInstance>();

    // Crazy Mita's Basement (Secret Wing Del2Cellar / Golv1 //FIXAD)
    private static readonly List<Texture2D> CrazyBasementTextures = new List<Texture2D>();
    private static readonly List<Material> CrazyBasementMaterials = new List<Material>();
    private static Mesh crazyBasementDecorMesh;
    private static string[] crazyBasementDecorMatNames;
    private static Vector3[] crazyBasementDecorColCenters;
    private static Vector3[] crazyBasementDecorColSizes;
    private static GameObject crazyBasementDecor;
    private static KitchenDoorDef[] crazyBasementDoorDefs;
    private static GameObject crazyBasementDoorsRoot;
    private static readonly List<KitchenDoorInstance> CrazyBasementDoors = new List<KitchenDoorInstance>();
    private static int crazyCageDoorIndex = -1;
    private static bool crazyCageChained;
    private static GameObject crazyCageChainGo;
    private static Material crazyCageChainMat;
    private static int crazySafeDoorIndex = -1;
    private static bool crazySafeUnlocked;
    private static float crazyCageLastAiOpenAt = -10f;
    private static Mesh del2CleanCollisionMesh;
    private static GameObject del2CleanCollisionGo;
    private static MeshCollider del2OrigCollider;
    private static Mesh oldWallsCleanCollisionMesh;
    private static GameObject oldWallsCleanCollisionGo;
    private static MeshCollider oldWallsOrigCollider;
    private static readonly List<Collider> DisabledOldBasementColliders = new List<Collider>();
    private static readonly List<GameObject> HiddenOldBasementObjects = new List<GameObject>();
    private static readonly List<MeshRenderer> HiddenOldBasementRenderers = new List<MeshRenderer>();
    private static readonly List<ShiftedProp> ShiftedBasementItems = new List<ShiftedProp>();

    private sealed class KitchenBookDef
    {
        internal string Name, MatName;
        internal Vector3 RestPos, Size;
        internal Mesh Mesh;
    }
    private sealed class KitchenBookInstance
    {
        internal GameObject Go;
        internal Rigidbody Rb;
        internal Vector3 RestPos;
        internal bool Fallen;
        internal bool NoiseEmitted;
        internal float FallenAt;
        internal float CitlaliNearTime;
    }
    private static KitchenBookDef[] kitchenBookDefs;
    private static GameObject kitchenBooksRoot;
    private static readonly List<KitchenBookInstance> KitchenBooks = new List<KitchenBookInstance>();
    private static objectsFallFloorTavla cachedTavlaFall;
    private static Transform cachedNoiseSpawnPrefab;
    private static EnemyAIGranny cachedAlertAi;
    private static EnemyAIGranny cachedKitchenAi;
    private static float lastBookNoiseAt = -10f;

    // Universal dropped-item noise & Citlali alert tracker (covers all Granny HandObjectFalls items even on MiSide furniture/surfaces)
    private sealed class TrackedDroppedItem
    {
        internal HandObjectFalls Hof;
        internal Rigidbody Rb;
        internal float Elapsed;
        internal float PrevVelY;
        internal bool SeenFalling;
        internal bool Impacted;
        internal float PostImpactWait;
    }
    private static readonly HashSet<int> SeenHandFallIds = new HashSet<int>();
    private static readonly List<TrackedDroppedItem> TrackedDroppedItems = new List<TrackedDroppedItem>();
    private static bool universalDropSeeded;
    private static bool wasHoldingAnyGrannyItem;
    private static float universalDropScanWindow;
    private static float universalDropScanCooldown;
    private static Vector3 universalDropRefPos;

    // Interactive Kitchen Cutting Board + Knife Block + Melon Slicing (Image 8)
    internal enum KitchenCutAction { None = 0, PlaceMelon = 1, GrabKnife = 2, ReturnKnife = 3, CutMelon = 4 }
    private static Mesh kitchenKnifeMesh;
    private static Vector3 kitchenKnifeSlotPos;
    private static Vector3 cutBoardCenter, cutBoardSize;
    private static Vector3 knifeBlockCenter, knifeBlockSize;
    private static GameObject kitchenKnifeSystemRoot;
    private static GameObject kitchenKnifeGo;
    private static BoxCollider cutBoardInteractCol;
    private static BoxCollider knifeBlockInteractCol;
    private static GameObject boardWholeMelonGo;
    private static GameObject boardSplitMelonGo;
    private static bool holdingKitchenKnife;
    private static bool melonPlacedOnBoard;
    private static bool melonCutOnBoard;
    private static float knifeSlashTimer;
    private static bool knifeSlashTriggeredCut;
    private static PickUp cachedPickUp;
    private static giljotinTrigger cachedGuillotine;
    internal static BoxCollider PlayerMonitorInteractCollider;
    private static readonly List<ShiftedProp> ShiftedDeskProps = new List<ShiftedProp>();
    private static readonly List<ShiftedProp> ShiftedBathroomItems = new List<ShiftedProp>();
    private static readonly List<Collider> DisabledOldBathColliders = new List<Collider>();
    private static readonly List<GameObject> HiddenOldBathObjects = new List<GameObject>();
    private static readonly List<Renderer> HiddenOldBathRenderers = new List<Renderer>();
    private static readonly List<ShiftedProp> ShiftedBedroomItems = new List<ShiftedProp>();
    private static readonly List<Collider> DisabledOldBedroomColliders = new List<Collider>();
    private static readonly List<GameObject> HiddenOldBedroomObjects = new List<GameObject>();
    private static readonly List<Renderer> HiddenOldBedroomRenderers = new List<Renderer>();
    private static readonly List<ShiftedProp> ShiftedKitchenItems = new List<ShiftedProp>();
    private static readonly List<Collider> DisabledOldKitchenColliders = new List<Collider>();
    private static readonly List<GameObject> HiddenOldKitchenObjects = new List<GameObject>();
    private static readonly List<Renderer> HiddenOldKitchenRenderers = new List<Renderer>();
    private static readonly List<ShiftedProp> ShiftedLivingItems = new List<ShiftedProp>();
    private static readonly List<Collider> DisabledOldLivingColliders = new List<Collider>();
    private static readonly List<GameObject> HiddenOldLivingObjects = new List<GameObject>();
    private static readonly List<Renderer> HiddenOldLivingRenderers = new List<Renderer>();
    private static readonly List<GameObject> HiddenDeskWallLamp = new List<GameObject>();
    private static readonly List<DoorReplacement> BoxReplacements = new List<DoorReplacement>();
    private static readonly HashSet<int> ReplacedBoxIds = new HashSet<int>();
    private static GameObject menuMapRoot;
    private static int sceneHandle = int.MinValue;
    private static bool loaded;
    internal static Action<string> Log;

    internal static Material DrawWorldTemplate
    {
        get { return Materials.TryGetValue("BedroomFloor", out var m) ? m : null; }
    }

    internal static Material RoomFloorLampMaterial
    {
        get { return Materials.TryGetValue("RoomFloorLamp", out var m) ? m : null; }
    }

    private static void Load()
    {
        if (loaded) return;
        string dir = Path.Combine(Paths.PluginPath, "CitlaliMod");
        if (bundle == null) bundle = NativeAssets.Load(Path.Combine(dir, "miside-original-environment.bundle"));
        foreach (var item in NativeAssets.All<Material>(bundle))
        {
            var mat = item.TryCast<Material>(); if (mat == null) continue;
            mat.hideFlags = HideFlags.HideAndDontSave;
            if (mat.shader != null) mat.shader.hideFlags = HideFlags.HideAndDontSave;
            foreach (var property in new[] { "_MainTex", "_EmissionMap", "_BumpMap" })
                if (mat.HasProperty(property)) { var texture = mat.GetTexture(property); if (texture != null) texture.hideFlags = HideFlags.HideAndDontSave; }
            Materials[mat.name] = mat;
            Log?.Invoke("Environment material " + mat.name + " shader=" + (mat.shader != null ? mat.shader.name : "missing"));
        }
        foreach (var req in new[] {
            "BedroomFloor", "HallFloor", "KitchenFloor",
            "BedroomWall Mila", "KitchenWall Mila", "RoomWall Mila", "BathroomWall Mila",
            "BedroomCeiling", "BedroomPlinth", "RoomWall", "ToiletCeiling", "PlinthHall", "Door Wooden 1",
            "KitchenWindows", "KitchenWindows Glass", "KitchenCurtainsAndCarpet",
            "Windows Bedroom", "Windows Bedroom Glass", "ColorEmission Street", "Bedroom Curtains",
            "RoomFan", "DecorRedFlower", "DecorRedFlower Cutout", "BedroomWindowStaff", "TeddyBear",
            "WindowsHall", "WindowsHall Glass", "Hall Curtains", "Hall Curtains Fade",
            "Kitchen TableChairs", "Books 1", "Books 4", "SofaChair", "SofaWoodenBase", "RoomFloorLamp",
            "KitchenCurtainsAndCarpet Fade", "CornerSofa", "CornerSofaCover", "BigPlant1", "BigPlant1 Leafs",
            "KitchenTV", "KitchenTumbs2",
            "ComputerTable", "Bedroom ChairPC", "BedroomPCcarpet", "PC", "Bedroom TableLamp",
            "BedroomTrashBucket", "Discketa", "Books 2", "Socket", "PlugsSockets", "Wires",
            "Toilet", "BathroomSink", "MonitorGlass 3"
        })
            if (!Materials.ContainsKey(req))
                throw new InvalidOperationException("Native environment bundle missing required material: " + req);

        var kc = new Material(Materials["RoomWall"]) { name = "KitchenCeiling", hideFlags = HideFlags.HideAndDontSave };
        Materials["KitchenCeiling"] = kc;

        using (var reader = new BinaryReader(File.OpenRead(Path.Combine(dir, "miside-door.bin"))))
        {
            if (System.Text.Encoding.ASCII.GetString(reader.ReadBytes(8)) != "MIDOR001") throw new InvalidDataException("miside-door.bin");
            int count = reader.ReadInt32(), indexCount = reader.ReadInt32();
            doorTemplateV = new Vector3[count]; doorTemplateN = new Vector3[count]; doorTemplateUV = new Vector2[count];
            doorTemplateI = new int[indexCount];
            for (int i = 0; i < count; i++) doorTemplateV[i] = new Vector3(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle());
            for (int i = 0; i < count; i++) doorTemplateN[i] = new Vector3(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle());
            for (int i = 0; i < count; i++) doorTemplateUV[i] = new Vector2(reader.ReadSingle(), reader.ReadSingle());
            for (int i = 0; i < indexCount; i++) doorTemplateI[i] = reader.ReadInt32();
        }

        using (var reader = CitlaliAnimExtras.OpenPayloadReader(Path.Combine(dir, "miside-bedroom-window.bin")))
        {
            if (System.Text.Encoding.ASCII.GetString(reader.ReadBytes(8)) != "MIBWIN01") throw new InvalidDataException("miside-bedroom-window.bin");
            int entryCount = reader.ReadInt32();
            if (entryCount != 4) throw new InvalidDataException("miside-bedroom-window.bin entries=" + entryCount);
            bedroomWindowMesh = ReadBinMesh(reader, "MiSide native bedroom window");
            bedroomPropMeshes = new Mesh[3];
            string[] propNames = { "MiSide bedroom windowsill RoomFan", "MiSide bedroom windowsill PlantAndStand", "MiSide bedroom windowsill Teddy" };
            for (int i = 0; i < 3; i++) bedroomPropMeshes[i] = ReadBinMesh(reader, propNames[i]);
        }

        using (var reader = new BinaryReader(File.OpenRead(Path.Combine(dir, "miside-hall-window.bin"))))
        {
            if (System.Text.Encoding.ASCII.GetString(reader.ReadBytes(8)) != "MIHWIN01") throw new InvalidDataException("miside-hall-window.bin");
            hallWindowMesh = ReadBinMesh(reader, "MiSide native hall window");
        }

        using (var reader = new BinaryReader(File.OpenRead(Path.Combine(dir, "miside-kitchen-table.bin"))))
        {
            if (System.Text.Encoding.ASCII.GetString(reader.ReadBytes(8)) != "MIKTBL01") throw new InvalidDataException("miside-kitchen-table.bin");
            kitchenTableMesh = ReadBinMesh(reader, "MiSide native kitchen table+books");
        }

        using (var reader = new BinaryReader(File.OpenRead(Path.Combine(dir, "miside-sofa-chair.bin"))))
        {
            if (System.Text.Encoding.ASCII.GetString(reader.ReadBytes(8)) != "MISCHR01") throw new InvalidDataException("miside-sofa-chair.bin");
            sofaChairMesh = ReadBinMesh(reader, "MiSide native living room sofa chairs");
        }

        using (var reader = new BinaryReader(File.OpenRead(Path.Combine(dir, "miside-bathroom-window.bin"))))
        {
            if (System.Text.Encoding.ASCII.GetString(reader.ReadBytes(8)) != "MIBATW01") throw new InvalidDataException("miside-bathroom-window.bin");
            bathroomWindowMesh = ReadBinMesh(reader, "MiSide native bathroom kitchen-style window");
        }

        using (var reader = new BinaryReader(File.OpenRead(Path.Combine(dir, "miside-living-sofa.bin"))))
        {
            if (System.Text.Encoding.ASCII.GetString(reader.ReadBytes(8)) != "MISOF001") throw new InvalidDataException("miside-living-sofa.bin");
            livingSofaMesh = ReadBinMesh(reader, "MiSide native living room CornerSofa+BigPlant1");
        }

        using (var reader = new BinaryReader(File.OpenRead(Path.Combine(dir, "miside-kitchen-tv.bin"))))
        {
            if (System.Text.Encoding.ASCII.GetString(reader.ReadBytes(8)) != "MIKTV001") throw new InvalidDataException("miside-kitchen-tv.bin");
            livingTvMesh = ReadBinMesh(reader, "MiSide native kitchen CRT TV");
        }

        using (var reader = new BinaryReader(File.OpenRead(Path.Combine(dir, "miside-cardboard-box.bin"))))
        {
            if (System.Text.Encoding.ASCII.GetString(reader.ReadBytes(8)) != "MIBOX001") throw new InvalidDataException("miside-cardboard-box.bin");
            cardboardBoxMesh = ReadBinMesh(reader, "MiSide native kitchen cardboard box");
        }

        LoadPlayerDeskPayload(Path.Combine(dir, "miside-player-desk.bin"));
        LoadMeshWithColliders(Path.Combine(dir, "miside-bathroom-toilet.bin"), "MIBTOL01", "MiSide native bathroom toilet",
            out bathroomToiletMesh, out bathroomToiletColCenters, out bathroomToiletColSizes);
        LoadMeshOnly(Path.Combine(dir, "miside-bathroom-mirror.bin"), "MIBMIR01", "MiSide native bathroom mirrors", out bathroomMirrorMesh);
        LoadNamedMeshWithColliders(Path.Combine(dir, "miside-bathroom-decor.bin"), "MIBDEC01", "MiSide native Mila bathroom decor",
            out bathroomDecorMesh, out bathroomDecorMatNames, out bathroomDecorColCenters, out bathroomDecorColSizes);
        LoadMeshWithColliders(Path.Combine(dir, "miside-backyard-dining.bin"), "MIBDIN01", "MiSide native backyard dining table+4 chairs",
            out backyardDiningMesh, out backyardDiningColCenters, out backyardDiningColSizes);
        LoadWalkthroughWardrobe(Path.Combine(dir, "miside-walkthrough-wardrobe.bin"));
        LoadSecretWardrobe(Path.Combine(dir, "miside-secret-wardrobe.bin"));
        LoadExtraLockMotor(Path.Combine(dir, "miside-extralock-motor.bin"));
        LoadDeskDrawers(Path.Combine(dir, "miside-desk-drawers.bin"));
        LoadBathCabinetDoors(Path.Combine(dir, "miside-bath-cabinet-doors.bin"));
        LoadSleepyPillows(Path.Combine(dir, "miside-sleepy-pillows.bin"));
        Vector3[] plantColC, plantColS;
        LoadNamedMeshWithColliders(Path.Combine(dir, "miside-mid-shelf-plant.bin"), "MISPLT01", "MiSide Mid-South Shelf Ivy Plant",
            out midShelfPlantMesh, out midShelfPlantMatNames, out plantColC, out plantColS);
        LoadMeshOnly(Path.Combine(dir, "miside-momplace-clean.bin"), "MIMOM001", "MiSide chain-free MomPlace", out momPlaceCleanMesh);
        LoadMeshOnly(Path.Combine(dir, "miside-backyard-clean.bin"), "MIBYD001", "MiSide doorframe-free BackYard", out backyardCleanMesh);
        LoadHsrBook(Path.Combine(dir, "miside-hsr-book.bin"));
        LoadNamedMeshWithColliders(Path.Combine(dir, "miside-kitchen-decor.bin"), "MIKDEC01", "MiSide native Mila kitchen decor",
            out kitchenDecorMesh, out kitchenDecorMatNames, out kitchenDecorColCenters, out kitchenDecorColSizes);
        Vector3[] kpfColC, kpfColS;
        LoadNamedMeshWithColliders(Path.Combine(dir, "miside-kitchen-plant-foliage.bin"), "MIKPLT01", "MiSide kitchen plant foliage",
            out kitchenPlantFoliageMesh, out kitchenPlantFoliageMatNames, out kpfColC, out kpfColS);
        LoadNamedMeshWithColliders(Path.Combine(dir, "miside-livingroom-decor.bin"), "MILIV001", "MiSide native Mila living room decor",
            out livingRoomDecorMesh, out livingRoomDecorMatNames, out livingRoomDecorColCenters, out livingRoomDecorColSizes);
        LoadNamedMeshWithColliders(Path.Combine(dir, "miside-cappie-dining.bin"), "MICAP001", "MiSide native Cappie dining decor",
            out cappieDiningMesh, out cappieDiningMatNames, out cappieDiningColCenters, out cappieDiningColSizes);
        LoadMeshOnly(Path.Combine(dir, "miside-floor-lamp.bin"), "MILMP001", "MiSide knockable BigLamp", out floorLampMesh);
        LoadBrokenFloorPayloads(Path.Combine(dir, "miside-broken-floor.bin"));
        LoadKitchenDoors(Path.Combine(dir, "miside-kitchen-doors.bin"));
        LoadKitchenBooks(Path.Combine(dir, "miside-kitchen-books.bin"));
        LoadKitchenKnife(Path.Combine(dir, "miside-kitchen-knife.bin"));
        LoadCrazyBasementMaterials(Path.Combine(dir, "miside-crazy-basement-mats.bin"));
        LoadNamedMeshWithColliders(Path.Combine(dir, "miside-crazy-basement-decor.bin"), "MICBD001", "MiSide Crazy Mita Basement decor",
            out crazyBasementDecorMesh, out crazyBasementDecorMatNames, out crazyBasementDecorColCenters, out crazyBasementDecorColSizes);
        LoadCrazyBasementDoors(Path.Combine(dir, "miside-crazy-basement-doors.bin"));
        del2CleanCollisionMesh = LoadCleanCollisionMesh(Path.Combine(dir, "granny-del2cellar-collision.bin"), "MiSide_Del2Cellar_CleanCollisionMesh");
        oldWallsCleanCollisionMesh = LoadCleanCollisionMesh(Path.Combine(dir, "granny-oldwalls-collision.bin"), "MiSide_OldHouseWalls_CleanCollisionMesh");

        GameObject dust = null, sun = null;
        foreach (var item in NativeAssets.All<GameObject>(bundle))
        {
            var go = item.TryCast<GameObject>(); if (go == null) continue;
            go.hideFlags = HideFlags.HideAndDontSave;
            if (go.name.IndexOf("Dust", StringComparison.OrdinalIgnoreCase) >= 0) dust = go;
            if (go.name.IndexOf("Sun", StringComparison.OrdinalIgnoreCase) >= 0) sun = go;
        }
        MiSideRoomParticles.Initialize(dust, sun);
        loaded = true;
        Log?.Invoke("Native Mila environment ready; dust=" + (dust != null) + " sun=" + (sun != null) + " doorVerts=" + doorTemplateV.Length);
    }

    internal static void Scan()
    {
        Load();
        var scene = SceneManager.GetActiveScene();
        if (scene.handle != sceneHandle) { ClearScene(); sceneHandle = scene.handle; }
        if (scene.name == "SplashScreen") return;
        if (scene.name == "Menu") { ScanMenuMap(); return; }

        // Fast path once initial scene build + 1 catch-up pass are complete: ZERO FindObjectsOfType<MeshRenderer>()!
        if (sceneScanPasses >= 2 && Replacements.Count > 0)
        {
            foreach (var replacement in Replacements)
                if (replacement.Original != null && replacement.Original.enabled) replacement.Original.enabled = false;
            foreach (var renderer in DuplicateFloors)
                if (renderer != null && renderer.enabled) renderer.enabled = false;
            if (bedroomMidRandom != null && !midShelfHasSpawnedItem && midShelfRecheckTimer < 2.0f) TickMidShelfPlantCheck();
            MiSideRoomParticles.Scan();
            return;
        }

        var allMeshRenderers = UnityEngine.Object.FindObjectsOfType<MeshRenderer>();
        if (Replacements.Count == 0)
        {
            foreach (var surface in Surfaces)
                for (int i = 0; i < allMeshRenderers.Length; i++)
                {
                    var renderer = allMeshRenderers[i];
                    if (renderer == null || renderer.name != surface.Object || renderer.transform.parent == null || renderer.transform.parent.name != "GrannyHelaHuset") continue;
                    var material = renderer.sharedMaterial;
                    if (material == null || material.name.Replace(" (Instance)", "").Replace("MiSide_World_", "") != surface.Material) continue;
                    ReplaceSurface(renderer, surface);
                    break;
                }
        }
        foreach (var replacement in Replacements)
            if (replacement.Original != null && replacement.Original.enabled) replacement.Original.enabled = false;
        // Hide duplicate garage/house floor renderers, old F1_Dining_SE window/hand decals, and black light-blocker planes.
        for (int i = 0; i < allMeshRenderers.Length; i++)
        {
            var renderer = allMeshRenderers[i];
            if (renderer == null || !renderer.enabled) continue;
            string rname = renderer.name;
            bool hide = false;
            if (rname.StartsWith("StopLightLeaks", StringComparison.Ordinal) ||
                rname.StartsWith("RoofLight", StringComparison.Ordinal) ||
                rname.StartsWith("HideVindWalls", StringComparison.Ordinal) ||
                rname.StartsWith("FiveDays", StringComparison.Ordinal) ||
                rname.StartsWith("SpiderWeb", StringComparison.Ordinal) ||
                rname == "All Spiderwebs")
            {
                hide = true;
            }
            else if (rname == "Window" || rname == "BloodyHand")
            {
                var c = renderer.bounds.center;
                if (c.y >= 15.0f && c.y <= 19.0f && c.z < -12.4f && c.x >= 7.0f && c.x <= 12.0f)
                    hide = true;
            }
            else if (Replacements.Count > 0 &&
                     (rname.Contains("SKA BORT") || rname.Contains("__FIXAD")) &&
                     (rname.StartsWith("Golv", StringComparison.Ordinal) || rname.StartsWith("HouseNy", StringComparison.Ordinal)))
            {
                bool isOriginal = false;
                foreach (var replacement in Replacements)
                    if (replacement.Original == renderer) { isOriginal = true; break; }
                if (!isOriginal) hide = true;
            }
            else if (rname.StartsWith("Golv", StringComparison.Ordinal) && renderer.sharedMaterial != null)
            {
                foreach (var replacement in Replacements)
                {
                    if (replacement.Original == null || replacement.Original == renderer || replacement.Object == null) continue;
                    if (renderer.sharedMaterial.name != replacement.Original.sharedMaterial.name) continue;
                    var bounds = replacement.Object.GetComponent<Renderer>().bounds;
                    if ((renderer.bounds.center - bounds.center).sqrMagnitude > .04f || (renderer.bounds.size - bounds.size).sqrMagnitude > .04f) continue;
                    hide = true;
                    break;
                }
            }
            if (hide)
            {
                renderer.enabled = false;
                if (!DuplicateFloors.Contains(renderer)) DuplicateFloors.Add(renderer);
            }
        }
        foreach (var renderer in DuplicateFloors) if (renderer != null) renderer.enabled = false;
        if (window == null && Replacements.Count > 0) CreateKitchenWindow();
        if (bathroomWindow == null && Replacements.Count > 0) CreateBathroomWindow();
        if (BedroomWindows.Count == 0 && Replacements.Count > 0) CreateBedroomWindows();
        if (HallWindows.Count == 0 && Replacements.Count > 0) CreateHallWindows();
        if (kitchenTable == null && Replacements.Count > 0) CreateKitchenTable(true);
        if (kitchenDecor == null && Replacements.Count > 0) CreateKitchenDecor(true);
        if (livingRoomDecor == null && Replacements.Count > 0) CreateLivingRoomDecor(true);
        if (kitchenDoorsRoot == null && Replacements.Count > 0) CreateKitchenDoors(true);
        if (kitchenBooksRoot == null && Replacements.Count > 0) CreateKitchenBooks(true);
        if (kitchenKnifeSystemRoot == null && Replacements.Count > 0) CreateKitchenKnifeSystem(true);
        if (crazyBasementDecor == null && Replacements.Count > 0) CreateCrazyBasement(true);
        if (sofaChairs == null && Replacements.Count > 0) CreateSofaChairs(true);
        if (livingSofa == null && Replacements.Count > 0) CreateLivingSofaAndPlant(true);
        if (livingTv == null && Replacements.Count > 0) CreateLivingTv();
        if (playerDesk == null && Replacements.Count > 0) CreatePlayerGamingDesk(true);
        if (bathroomToilet == null && Replacements.Count > 0) CreateBathroomToilet(true);
        if (bathroomMirror == null && Replacements.Count > 0) CreateBathroomMirror();
        if (bathroomDecor == null && Replacements.Count > 0) CreateBathroomDecor(true);
        if (bathCabDoorsRoot == null && Replacements.Count > 0) CreateBathCabinetDoors(true);
        if (bedroomPlayerMila == null && Replacements.Count > 0) CreateBedrooms(true);
        if (bedroomMidRandom != null && !midShelfHasSpawnedItem && midShelfRecheckTimer < 2.0f) TickMidShelfPlantCheck();
        if (midWalkthroughWardrobe == null && Replacements.Count > 0) CreateMidWalkthroughWardrobe(true);
        if (deskDrawersRoot == null && Replacements.Count > 0) CreateDeskDrawers(true);
        if (sealedClosetWall == null && Replacements.Count > 0) CreateSealedClosetDoorway();
        if (sealedBackdoorWall == null && Replacements.Count > 0) CreateSealedBackdoorWall();
        if (!momRoomCleaned && Replacements.Count > 0) SetupMomPlaceAndRemoveMom();
        if (!unusedItemsRemoved && Replacements.Count > 0) SetupRemovedUnusedItems();
        if (!wineVaseApplied && Replacements.Count > 0) ReplacePlayerBedroomVaseWithWineBottle();
        if (!tavlaSR1Fixed && Replacements.Count > 0) SetupTavlaSR1();
        if (!bedHidingDisabled && Replacements.Count > 0) DisableAllBedHiding();
        if (secretBookshelfFilter == null && Replacements.Count > 0) ReplaceSecretBookshelfWithWardrobe();
        if (!extraLockRelocated && Replacements.Count > 0) RelocateExtraLockBox();
        if (backyardDining == null && Replacements.Count > 0) CreateBackyardDining(true);
        if (cappieDining == null && Replacements.Count > 0) CreateCappieDining(true);
        if (!floorLampsReplaced && Replacements.Count > 0) ReplaceKnockableFloorLamps();
        if (!brokenFloorReplaced && Replacements.Count > 0) ReplaceBrokenFloorPieces();
        if (Replacements.Count > 0) MiSideDoorAndCellar.ApplyScene();
        ReplaceInteriorDoors();
        ReplaceCardboardBoxes();
        ReplaceHsrBooks();
        if (Replacements.Count > 0 && deskDrawersRoot != null && crazyBasementDecor != null && cappieDining != null)
            MiSideItemPresets.TryApply(scene.handle);
        MiSideRoomParticles.Scan();
        if (Replacements.Count > 0) sceneScanPasses++;
    }

    // Menu's baked house is the same house at a smaller scale. Reuse the gameplay
    // surface files and remapping so texture and ceiling corrections stay in sync.
    private static void ScanMenuMap()
    {
        if (menuMapRoot == null)
        {
            MeshRenderer house = null, floor = null, furniture = null, kylDoor = null;
            int activeHandle = SceneManager.GetActiveScene().handle;
            foreach (var r in UnityEngine.Object.FindObjectsOfType<MeshRenderer>())
            {
                if (r == null || r.gameObject.scene.handle != activeHandle) continue;
                if (r.name == "HouseNy") house = r;
                else if (r.name == "GolvHuset (1)") floor = r;
                else if (r.name == "KitchenFurniture") furniture = r;
                else if (r.name == "KylDoor") kylDoor = r;
            }
            if (house == null || floor == null || furniture == null) return;

            menuMapRoot = new GameObject("MiSide_MenuGameplayMap");
            foreach (var surface in Surfaces)
                ReplaceSurface(surface.File == "floor" || surface.File == "oldfloor" ? floor : house, surface);
            // Hide old Granny menu KitchenFurniture AND KylDoor (old fridge cabinet sticking up behind blue fridge!)
            // and show full Mila Kitchen decor instead!
            furniture.enabled = false;
            HiddenOldKitchenRenderers.Add(furniture);
            if (kylDoor != null)
            {
                kylDoor.enabled = false;
                HiddenOldKitchenRenderers.Add(kylDoor);
            }
            CreateKitchenWindow();
            CreateBathroomWindow();
            CreateBedroomWindows();
            CreateHallWindows();
            CreateKitchenTable(false);
            CreateKitchenDecor(false);
            CreateLivingRoomDecor(false);
            CreateKitchenDoors(false);
            CreateKitchenBooks(false);
            CreateKitchenKnifeSystem(false);
            CreateSofaChairs(false);
            CreateLivingSofaAndPlant(false);
            CreateLivingTv();
            CreatePlayerGamingDesk(false);
            CreateBathroomToilet(false);
            CreateBathroomMirror();
            CreateBathroomDecor(false);
            CreateBathCabinetDoors(false);
            CreateBedrooms(false);
            CreateMidWalkthroughWardrobe(false);
            CreateDeskDrawers(false);
            CreateBackyardDining(false);
            CreateCappieDining(false);

            foreach (var replacement in Replacements)
                replacement.Object.transform.SetParent(menuMapRoot.transform, false);
            window.transform.SetParent(menuMapRoot.transform, false);
            if (bathroomWindow != null) bathroomWindow.transform.SetParent(menuMapRoot.transform, false);
            kitchenTable.transform.SetParent(menuMapRoot.transform, false);
            if (kitchenDecor != null) kitchenDecor.transform.SetParent(menuMapRoot.transform, false);
            if (kitchenPlantFoliage != null) kitchenPlantFoliage.transform.SetParent(menuMapRoot.transform, false);
            if (livingRoomDecor != null) livingRoomDecor.transform.SetParent(menuMapRoot.transform, false);
            if (kitchenDoorsRoot != null) kitchenDoorsRoot.transform.SetParent(menuMapRoot.transform, false);
            if (kitchenBooksRoot != null) kitchenBooksRoot.transform.SetParent(menuMapRoot.transform, false);
            if (kitchenKnifeSystemRoot != null) kitchenKnifeSystemRoot.transform.SetParent(menuMapRoot.transform, false);
            sofaChairs.transform.SetParent(menuMapRoot.transform, false);
            if (livingSofa != null) livingSofa.transform.SetParent(menuMapRoot.transform, false);
            if (livingTv != null) livingTv.transform.SetParent(menuMapRoot.transform, false);
            if (playerDesk != null) playerDesk.transform.SetParent(menuMapRoot.transform, false);
            if (bathroomToilet != null) bathroomToilet.transform.SetParent(menuMapRoot.transform, false);
            if (bathroomMirror != null) bathroomMirror.transform.SetParent(menuMapRoot.transform, false);
            if (bathroomDecor != null) bathroomDecor.transform.SetParent(menuMapRoot.transform, false);
            if (bathCabDoorsRoot != null) bathCabDoorsRoot.transform.SetParent(menuMapRoot.transform, false);
            if (sleepyPillowsRoot != null) sleepyPillowsRoot.transform.SetParent(menuMapRoot.transform, false);
            if (midShelfPlant != null) midShelfPlant.transform.SetParent(menuMapRoot.transform, false);
            if (bedroomPlayerMila != null) bedroomPlayerMila.transform.SetParent(menuMapRoot.transform, false);
            if (bedroomMidRandom != null) bedroomMidRandom.transform.SetParent(menuMapRoot.transform, false);
            if (bedroomWestRandom != null) bedroomWestRandom.transform.SetParent(menuMapRoot.transform, false);
            if (midWalkthroughWardrobe != null) midWalkthroughWardrobe.transform.SetParent(menuMapRoot.transform, false);
            if (deskDrawersRoot != null) deskDrawersRoot.transform.SetParent(menuMapRoot.transform, false);
            if (backyardDining != null) backyardDining.transform.SetParent(menuMapRoot.transform, false);
            if (cappieDining != null) cappieDining.transform.SetParent(menuMapRoot.transform, false);
            foreach (var go in BedroomWindows) go.transform.SetParent(menuMapRoot.transform, false);
            foreach (var go in HallWindows) go.transform.SetParent(menuMapRoot.transform, false);

            // Derived from the two serialized KitchenFurniture transforms in
            // level1 and level3; every shared kitchen vertex aligns within 2e-6.
            menuMapRoot.transform.localScale = Vector3.one * 0.241f;
            menuMapRoot.transform.position = new Vector3(-0.392934315f, -3.518865018f, -2.905671780f);
            Log?.Invoke("Menu now uses gameplay map surfaces, Mila windows and kitchen table; scale=0.241");
        }
        foreach (var replacement in Replacements)
            if (replacement.Original != null && replacement.Original.enabled) replacement.Original.enabled = false;
        foreach (var hiddenRenderer in HiddenOldKitchenRenderers)
            if (hiddenRenderer != null && hiddenRenderer.enabled) hiddenRenderer.enabled = false;
        MiSideRoomParticles.Scan();
    }

    private static void ReplaceMenuKitchenFurniture(Renderer original)
    {
        string path = Path.Combine(Paths.PluginPath, "CitlaliMod", "granny-furniture-KitchenFurniture.bin");
        Mesh mesh;
        using (var r = new BinaryReader(File.OpenRead(path)))
        {
            if (System.Text.Encoding.ASCII.GetString(r.ReadBytes(8)) != "MIFUR001") throw new InvalidDataException(path);
            int count = r.ReadInt32(), subCount = r.ReadInt32(), hasTangents = r.ReadInt32();
            var v = new Vector3[count]; var n = new Vector3[count]; var uv = new Vector2[count];
            for (int i = 0; i < count; i++) v[i] = new Vector3(r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
            for (int i = 0; i < count; i++) n[i] = new Vector3(r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
            for (int i = 0; i < count; i++) uv[i] = new Vector2(r.ReadSingle(), r.ReadSingle());
            if (hasTangents != 0)
                for (int i = 0; i < count * 4; i++) r.ReadSingle();
            mesh = new Mesh { name = "MiSide menu kitchen without old table", indexFormat = IndexFormat.UInt32, hideFlags = HideFlags.HideAndDontSave };
            mesh.vertices = v; mesh.normals = n; mesh.uv = uv; mesh.subMeshCount = subCount;
            for (int sub = 0; sub < subCount; sub++)
            {
                int countIndices = r.ReadInt32(); var indices = new int[countIndices];
                for (int i = 0; i < countIndices; i++) indices[i] = r.ReadInt32();
                mesh.SetTriangles(indices, sub);
            }
            mesh.RecalculateBounds();
        }
        var go = new GameObject("MiSide_MenuKitchenFurniture") { layer = original.gameObject.layer };
        go.AddComponent<MeshFilter>().sharedMesh = mesh;
        var renderer = go.AddComponent<MeshRenderer>();
        renderer.sharedMaterials = original.sharedMaterials;
        renderer.shadowCastingMode = original.shadowCastingMode; renderer.receiveShadows = original.receiveShadows;
        original.enabled = false;
        Replacements.Add(new Replacement { Original = original, Object = go, Mesh = mesh });
    }

    private static void LoadMeshOnly(string path, string magic, string meshName, out Mesh mesh)
    {
        mesh = null;
        if (!File.Exists(path)) return;
        using (var reader = CitlaliAnimExtras.OpenPayloadReader(path))
        {
            if (System.Text.Encoding.ASCII.GetString(reader.ReadBytes(8)) != magic)
                throw new InvalidDataException(path);
            mesh = ReadBinMesh(reader, meshName);
        }
    }

    private static void LoadMeshWithColliders(string path, string magic, string meshName,
        out Mesh mesh, out Vector3[] centers, out Vector3[] sizes)
    {
        mesh = null;
        centers = null;
        sizes = null;
        if (!File.Exists(path)) return;
        using (var reader = CitlaliAnimExtras.OpenPayloadReader(path))
        {
            if (System.Text.Encoding.ASCII.GetString(reader.ReadBytes(8)) != magic)
                throw new InvalidDataException(path);
            mesh = ReadBinMesh(reader, meshName);
            int colCount = reader.ReadInt32();
            centers = new Vector3[colCount];
            sizes = new Vector3[colCount];
            for (int i = 0; i < colCount; i++)
            {
                centers[i] = new Vector3(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle());
                sizes[i] = new Vector3(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle());
            }
        }
    }

    private static void LoadNamedMeshWithColliders(string path, string magic, string meshName,
        out Mesh mesh, out string[] matNames, out Vector3[] centers, out Vector3[] sizes)
    {
        mesh = null;
        matNames = null;
        centers = null;
        sizes = null;
        if (!File.Exists(path)) return;
        using (var reader = CitlaliAnimExtras.OpenPayloadReader(path))
        {
            if (System.Text.Encoding.ASCII.GetString(reader.ReadBytes(8)) != magic)
                throw new InvalidDataException(path);
            int matCount = reader.ReadInt32();
            matNames = new string[matCount];
            for (int i = 0; i < matCount; i++)
            {
                int len = reader.ReadInt32();
                matNames[i] = System.Text.Encoding.UTF8.GetString(reader.ReadBytes(len));
            }
            mesh = ReadBinMesh(reader, meshName);
            int colCount = reader.ReadInt32();
            centers = new Vector3[colCount];
            sizes = new Vector3[colCount];
            for (int i = 0; i < colCount; i++)
            {
                centers[i] = new Vector3(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle());
                sizes[i] = new Vector3(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle());
            }
        }
    }

    private static void LoadWalkthroughWardrobe(string path)
    {
        if (!File.Exists(path)) return;
        using (var reader = CitlaliAnimExtras.OpenPayloadReader(path))
        {
            if (System.Text.Encoding.ASCII.GetString(reader.ReadBytes(8)) != "MIWWRD01")
                throw new InvalidDataException(path);
            midWardrobeFrameMesh = ReadBinMesh(reader, "MiSide walkthrough wardrobe frame");
            int colCount = reader.ReadInt32();
            midWardrobeFrameColCenters = new Vector3[colCount];
            midWardrobeFrameColSizes = new Vector3[colCount];
            for (int i = 0; i < colCount; i++)
            {
                midWardrobeFrameColCenters[i] = new Vector3(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle());
                midWardrobeFrameColSizes[i] = new Vector3(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle());
            }
            midWardrobeHingeL = new Vector3(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle());
            midWardrobeDoorLMesh = ReadBinMesh(reader, "MiSide walkthrough wardrobe DoorL");
            midWardrobeDoorLColCenter = new Vector3(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle());
            midWardrobeDoorLColSize = new Vector3(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle());

            midWardrobeHingeR = new Vector3(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle());
            midWardrobeDoorRMesh = ReadBinMesh(reader, "MiSide walkthrough wardrobe DoorR");
            midWardrobeDoorRColCenter = new Vector3(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle());
            midWardrobeDoorRColSize = new Vector3(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle());
        }
    }

    private static void LoadSecretWardrobe(string path)
    {
        if (!File.Exists(path)) return;
        using (var reader = CitlaliAnimExtras.OpenPayloadReader(path))
        {
            if (System.Text.Encoding.ASCII.GetString(reader.ReadBytes(8)) != "MISWRD01")
                throw new InvalidDataException(path);
            secretWardrobeMesh = ReadBinMesh(reader, "MiSide secret sliding wardrobe");
            secretWardrobeColCenter = new Vector3(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle());
            secretWardrobeColSize = new Vector3(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle());
        }
    }

    private static void LoadExtraLockMotor(string path)
    {
        if (!File.Exists(path)) return;
        using (var reader = CitlaliAnimExtras.OpenPayloadReader(path))
        {
            if (System.Text.Encoding.ASCII.GetString(reader.ReadBytes(8)) != "MIELOK01")
                throw new InvalidDataException(path);
            extraLockSrcOrigin = new Vector3(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle());
            extraLockDstOrigin = new Vector3(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle());
            extraLockRotYDeg = reader.ReadSingle();
            extraLockMotorMesh = ReadBinMesh(reader, "MiSide relocated Extra-Lock LockMotor");
        }
    }

    private static void LoadDeskDrawers(string path)
    {
        if (!File.Exists(path)) return;
        using (var reader = CitlaliAnimExtras.OpenPayloadReader(path))
        {
            string magic = System.Text.Encoding.ASCII.GetString(reader.ReadBytes(8));
            if (magic != "MIDDRW02")
                throw new InvalidDataException(path + " expected MIDDRW02 got " + magic);
            int count = reader.ReadInt32();
            deskDrawerDefs = new DeskDrawerDef[count];
            for (int i = 0; i < count; i++)
            {
                string nm = System.Text.Encoding.UTF8.GetString(reader.ReadBytes(reader.ReadInt32()));
                string matName = System.Text.Encoding.UTF8.GetString(reader.ReadBytes(reader.ReadInt32()));
                string themeFilter = System.Text.Encoding.UTF8.GetString(reader.ReadBytes(reader.ReadInt32()));
                int flags = reader.ReadInt32();
                var closed = new Vector3(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle());
                var delta = new Vector3(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle());
                var fcc = new Vector3(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle());
                var fcs = new Vector3(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle());
                var flc = new Vector3(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle());
                var fls = new Vector3(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle());
                var inc = new Vector3(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle());
                var ins = new Vector3(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle());
                Mesh m = ReadBinMesh(reader, "MiSide_Drawer_" + nm);
                deskDrawerDefs[i] = new DeskDrawerDef
                {
                    Name = nm,
                    MatName = matName,
                    ThemeFilter = themeFilter,
                    IsLocked = (flags & 1) != 0,
                    ClosedPos = closed,
                    SlideDelta = delta,
                    FrontColCenter = fcc,
                    FrontColSize = fcs,
                    FloorColCenter = flc,
                    FloorColSize = fls,
                    InnerFloorLocalPos = inc,
                    InnerSize = ins,
                    Mesh = m
                };
            }
        }
    }

    private static void LoadBathCabinetDoors(string path)
    {
        if (!File.Exists(path)) return;
        using (var reader = CitlaliAnimExtras.OpenPayloadReader(path))
        {
            if (System.Text.Encoding.ASCII.GetString(reader.ReadBytes(8)) != "MIBCDR01")
                throw new InvalidDataException(path);
            int count = reader.ReadInt32();
            bathCabDoorDefs = new BathCabDoorDef[count];
            for (int i = 0; i < count; i++)
            {
                int nameLen = reader.ReadInt32();
                string nm = System.Text.Encoding.UTF8.GetString(reader.ReadBytes(nameLen));
                var hinge = new Vector3(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle());
                float openDeg = reader.ReadSingle();
                var cc = new Vector3(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle());
                var cs = new Vector3(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle());
                Mesh m = ReadBinMesh(reader, "MiSide_BathCabDoor_" + nm);
                bathCabDoorDefs[i] = new BathCabDoorDef
                {
                    Name = nm,
                    HingePos = hinge,
                    OpenDeg = openDeg,
                    ColCenter = cc,
                    ColSize = cs,
                    Mesh = m
                };
            }
        }
    }

    private static void LoadSleepyPillows(string path)
    {
        if (!File.Exists(path)) return;
        using (var reader = CitlaliAnimExtras.OpenPayloadReader(path))
        {
            if (System.Text.Encoding.ASCII.GetString(reader.ReadBytes(8)) != "MISPLW01")
                throw new InvalidDataException(path);
            int count = reader.ReadInt32();
            sleepyPillowDefs = new SleepyPillowDef[count];
            for (int i = 0; i < count; i++)
            {
                int nameLen = reader.ReadInt32();
                string nm = System.Text.Encoding.UTF8.GetString(reader.ReadBytes(nameLen));
                float dx = reader.ReadSingle();
                float dz = reader.ReadSingle();
                var sz = new Vector3(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle());
                Mesh m = ReadBinMesh(reader, "MiSide_SleepyPillow_" + nm);
                sleepyPillowDefs[i] = new SleepyPillowDef
                {
                    Name = nm,
                    Dx = dx,
                    Dz = dz,
                    Size = sz,
                    Mesh = m
                };
            }
        }
    }

    private static void LoadKitchenDoors(string path)
    {
        if (!File.Exists(path)) return;
        using (var reader = CitlaliAnimExtras.OpenPayloadReader(path))
        {
            if (System.Text.Encoding.ASCII.GetString(reader.ReadBytes(8)) != "MIKDR001")
                throw new InvalidDataException(path);
            int count = reader.ReadInt32();
            kitchenDoorDefs = new KitchenDoorDef[count];
            for (int i = 0; i < count; i++)
            {
                int nlen = reader.ReadInt32();
                string nm = System.Text.Encoding.UTF8.GetString(reader.ReadBytes(nlen));
                int mc = reader.ReadInt32();
                var mats = new string[mc];
                for (int m = 0; m < mc; m++)
                {
                    int mlen = reader.ReadInt32();
                    mats[m] = System.Text.Encoding.UTF8.GetString(reader.ReadBytes(mlen));
                }
                var hinge = new Vector3(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle());
                var axis = new Vector3(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle());
                float openDeg = reader.ReadSingle();
                var cc = new Vector3(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle());
                var cs = new Vector3(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle());
                Mesh mesh = ReadBinMesh(reader, "MiSide_KitchenDoor_" + nm);
                kitchenDoorDefs[i] = new KitchenDoorDef
                {
                    Name = nm,
                    MatNames = mats,
                    HingePos = hinge,
                    HingeAxis = axis.sqrMagnitude > 0.001f ? axis.normalized : Vector3.up,
                    OpenDeg = openDeg,
                    ColCenter = cc,
                    ColSize = cs,
                    Mesh = mesh
                };
            }
        }
    }

    private static unsafe void LoadCrazyBasementMaterials(string path)
    {
        if (!File.Exists(path) || DrawWorldTemplate == null) return;
        int added = 0;
        using (var reader = CitlaliAnimExtras.OpenPayloadReader(path))
        {
            if (System.Text.Encoding.ASCII.GetString(reader.ReadBytes(8)) != "MIBMT001")
                throw new InvalidDataException(path);
            int count = reader.ReadInt32();
            for (int i = 0; i < count; i++)
            {
                int nlen = reader.ReadInt32();
                string matName = System.Text.Encoding.UTF8.GetString(reader.ReadBytes(nlen));
                Color col = new Color(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle());
                int w = reader.ReadInt32();
                int h = reader.ReadInt32();
                int byteCount = reader.ReadInt32();
                byte[] raw = byteCount > 0 ? reader.ReadBytes(byteCount) : null;
                if (Materials.ContainsKey(matName)) continue;

                Material cutoutTpl = null;
                bool isCutoutMat = matName.IndexOf("Cut", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                   matName.IndexOf("Web", StringComparison.OrdinalIgnoreCase) >= 0;
                if (isCutoutMat)
                {
                    if (!Materials.TryGetValue("DecorVasePlant Cutout", out cutoutTpl) || cutoutTpl == null)
                        Materials.TryGetValue("DecorRedFlower Cutout", out cutoutTpl);
                }
                var mat = new Material(cutoutTpl ?? DrawWorldTemplate)
                {
                    name = "MiSide_BasementMat_" + matName,
                    hideFlags = HideFlags.HideAndDontSave
                };
                if (raw != null && w > 0 && h > 0)
                {
                    // CRITICAL: mipChain MUST be false when loading single-mip RGBA32 bytes via LoadRawTextureData!
                    var tex = new Texture2D(w, h, TextureFormat.RGBA32, false)
                    {
                        name = "MiSide_BasementTex_" + matName,
                        wrapMode = TextureWrapMode.Repeat,
                        filterMode = FilterMode.Bilinear,
                        anisoLevel = 8,
                        hideFlags = HideFlags.HideAndDontSave
                    };
                    fixed (byte* ptr = raw)
                        tex.LoadRawTextureData((IntPtr)ptr, raw.Length);
                    tex.Apply(false, false);
                    CrazyBasementTextures.Add(tex);
                    mat.SetTexture("_MainTex", tex);
                    mat.SetTextureScale("_MainTex", Vector2.one);
                    mat.SetTextureOffset("_MainTex", Vector2.zero);
                }
                else
                {
                    mat.SetTexture("_MainTex", null);
                }
                mat.SetColor("_Color", col);
                if (mat.HasProperty("_Cull")) mat.SetInt("_Cull", 0);
                if (mat.HasProperty("_Metallic")) mat.SetFloat("_Metallic", 0f);
                if (mat.HasProperty("_Glossiness")) mat.SetFloat("_Glossiness", 0f);
                if (matName == "BasementLongLamp")
                {
                    if (mat.HasProperty("_EmissionMap")) mat.SetTexture("_EmissionMap", null);
                    if (mat.HasProperty("_EmissionColor")) mat.SetColor("_EmissionColor", new Color(0.68f, 0.65f, 0.60f, 1f));
                    if (mat.HasProperty("_Emission")) mat.SetFloat("_Emission", 1f);
                    mat.EnableKeyword("_EMISSION");
                }
                else
                {
                    if (mat.HasProperty("_EmissionMap")) mat.SetTexture("_EmissionMap", null);
                    if (mat.HasProperty("_EmissionColor")) mat.SetColor("_EmissionColor", Color.black);
                    if (mat.HasProperty("_Emission")) mat.SetFloat("_Emission", 0f);
                    mat.DisableKeyword("_EMISSION");
                }
                CrazyBasementMaterials.Add(mat);
                Materials[matName] = mat;
                added++;
            }
        }
        Log?.Invoke("Loaded " + added + " Crazy Mita Basement materials (" + CrazyBasementTextures.Count + " crisp textures).");
    }

    private static unsafe void LoadHsrBook(string path)
    {
        if (!File.Exists(path) || DrawWorldTemplate == null) return;
        using (var reader = CitlaliAnimExtras.OpenPayloadReader(path))
        {
            string magic = System.Text.Encoding.ASCII.GetString(reader.ReadBytes(8));
            if (magic != "MIHBK002" && magic != "MIHBK001")
                throw new InvalidDataException(path);
            int texCount = reader.ReadInt32();
            hsrBookMats = new Material[texCount];
            Material cutoutTemplate = null;
            if (!Materials.TryGetValue("DecorVasePlant Cutout", out cutoutTemplate) || cutoutTemplate == null)
                Materials.TryGetValue("DecorRedFlower Cutout", out cutoutTemplate);
            if (cutoutTemplate == null) cutoutTemplate = DrawWorldTemplate;

            for (int i = 0; i < texCount; i++)
            {
                int w = reader.ReadInt32();
                int h = reader.ReadInt32();
                int isCutout = reader.ReadInt32();
                int byteCount = reader.ReadInt32();
                byte[] rawTex = byteCount > 0 ? reader.ReadBytes(byteCount) : null;

                var tpl = isCutout != 0 ? cutoutTemplate : DrawWorldTemplate;
                var mat = new Material(tpl)
                {
                    name = "MiSide_HSRBook_Mat_" + i,
                    hideFlags = HideFlags.HideAndDontSave
                };
                if (rawTex != null && w > 0 && h > 0)
                {
                    var tex = new Texture2D(w, h, TextureFormat.RGBA32, false)
                    {
                        name = "MiSide_HSRBook_Tex_" + i,
                        wrapMode = TextureWrapMode.Repeat,
                        filterMode = FilterMode.Bilinear,
                        anisoLevel = 8,
                        hideFlags = HideFlags.HideAndDontSave
                    };
                    fixed (byte* ptr = rawTex)
                        tex.LoadRawTextureData((IntPtr)ptr, rawTex.Length);
                    tex.Apply(false, false);
                    HsrBookTextures.Add(tex);
                    mat.SetTexture("_MainTex", tex);
                    mat.SetTextureScale("_MainTex", Vector2.one);
                    mat.SetTextureOffset("_MainTex", Vector2.zero);
                }
                mat.SetColor("_Color", Color.white);
                if (mat.HasProperty("_Cull")) mat.SetInt("_Cull", 0);
                if (mat.HasProperty("_Metallic")) mat.SetFloat("_Metallic", 0f);
                if (mat.HasProperty("_Glossiness")) mat.SetFloat("_Glossiness", 0f);
                if (mat.HasProperty("_EmissionMap")) mat.SetTexture("_EmissionMap", null);
                if (mat.HasProperty("_EmissionColor")) mat.SetColor("_EmissionColor", Color.black);
                if (mat.HasProperty("_Emission")) mat.SetFloat("_Emission", 0f);
                mat.DisableKeyword("_EMISSION");
                hsrBookMats[i] = mat;
            }
            hsrBookMesh = ReadBinMesh(reader, "MiSide_HSR_Book", true);
            if (magic == "MIHBK002")
            {
                hsrBookSpineMesh = ReadBinMesh(reader, "MiSide_HSR_Book_Spine", true);
                hsrBookBackMesh = ReadBinMesh(reader, "MiSide_HSR_Book_Back", true);
                hsrBookFrontMesh = ReadBinMesh(reader, "MiSide_HSR_Book_Front", true);
            }
        }
        Log?.Invoke("Loaded HSR Remembrance Book mesh (" + (hsrBookMesh != null ? hsrBookMesh.vertexCount : 0) +
            " verts, " + (hsrBookMats != null ? hsrBookMats.Length : 0) + " Aihasto/DrawWorld materials).");
    }

    private static void LoadCrazyBasementDoors(string path)
    {
        if (!File.Exists(path)) return;
        using (var reader = CitlaliAnimExtras.OpenPayloadReader(path))
        {
            if (System.Text.Encoding.ASCII.GetString(reader.ReadBytes(8)) != "MICDR001")
                throw new InvalidDataException(path);
            int count = reader.ReadInt32();
            crazyBasementDoorDefs = new KitchenDoorDef[count];
            for (int i = 0; i < count; i++)
            {
                int nlen = reader.ReadInt32();
                string nm = System.Text.Encoding.UTF8.GetString(reader.ReadBytes(nlen));
                int mc = reader.ReadInt32();
                var mats = new string[mc];
                for (int m = 0; m < mc; m++)
                {
                    int mlen = reader.ReadInt32();
                    mats[m] = System.Text.Encoding.UTF8.GetString(reader.ReadBytes(mlen));
                }
                var hinge = new Vector3(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle());
                var axis = new Vector3(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle());
                float openDeg = reader.ReadSingle();
                var cc = new Vector3(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle());
                var cs = new Vector3(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle());
                Mesh mesh = ReadBinMesh(reader, "MiSide_CrazyBasementDoor_" + nm);
                crazyBasementDoorDefs[i] = new KitchenDoorDef
                {
                    Name = nm,
                    MatNames = mats,
                    HingePos = hinge,
                    HingeAxis = axis.sqrMagnitude > 0.001f ? axis.normalized : Vector3.up,
                    OpenDeg = openDeg,
                    ColCenter = cc,
                    ColSize = cs,
                    Mesh = mesh
                };
            }
        }
    }

    private static Mesh LoadCleanCollisionMesh(string path, string meshName)
    {
        if (!File.Exists(path)) return null;
        using (var reader = CitlaliAnimExtras.OpenPayloadReader(path))
        {
            if (System.Text.Encoding.ASCII.GetString(reader.ReadBytes(8)) != "MIPCOL01")
                throw new InvalidDataException(path);
            int vc = reader.ReadInt32();
            int ic = reader.ReadInt32();
            var verts = new Vector3[vc];
            var indices = new int[ic];
            for (int i = 0; i < vc; i++) verts[i] = new Vector3(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle());
            for (int i = 0; i < ic; i++) indices[i] = reader.ReadInt32();
            var mesh = new Mesh
            {
                name = meshName,
                indexFormat = vc > 65535 ? IndexFormat.UInt32 : IndexFormat.UInt16,
                hideFlags = HideFlags.HideAndDontSave
            };
            mesh.vertices = verts;
            mesh.triangles = indices;
            mesh.RecalculateBounds();
            return mesh;
        }
    }

    private static void LoadKitchenBooks(string path)
    {
        if (!File.Exists(path)) return;
        using (var reader = CitlaliAnimExtras.OpenPayloadReader(path))
        {
            if (System.Text.Encoding.ASCII.GetString(reader.ReadBytes(8)) != "MIKBOK01")
                throw new InvalidDataException(path);
            int count = reader.ReadInt32();
            kitchenBookDefs = new KitchenBookDef[count];
            for (int i = 0; i < count; i++)
            {
                int nlen = reader.ReadInt32();
                string nm = System.Text.Encoding.UTF8.GetString(reader.ReadBytes(nlen));
                int mlen = reader.ReadInt32();
                string mn = System.Text.Encoding.UTF8.GetString(reader.ReadBytes(mlen));
                var pos = new Vector3(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle());
                var sz = new Vector3(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle());
                Mesh mesh = ReadBinMesh(reader, "MiSide_" + nm);
                kitchenBookDefs[i] = new KitchenBookDef
                {
                    Name = nm,
                    MatName = mn,
                    RestPos = pos,
                    Size = sz,
                    Mesh = mesh
                };
            }
        }
    }

    private static void LoadKitchenKnife(string path)
    {
        if (!File.Exists(path)) return;
        using (var reader = CitlaliAnimExtras.OpenPayloadReader(path))
        {
            if (System.Text.Encoding.ASCII.GetString(reader.ReadBytes(8)) != "MIKKNF01")
                throw new InvalidDataException(path);
            kitchenKnifeSlotPos = new Vector3(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle());
            cutBoardCenter = new Vector3(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle());
            cutBoardSize = new Vector3(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle());
            knifeBlockCenter = new Vector3(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle());
            knifeBlockSize = new Vector3(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle());
            kitchenKnifeMesh = ReadBinMesh(reader, "MiSide_KitchenKnife_Removable");
        }
    }

    private static unsafe void LoadPlayerDeskPayload(string path)
    {
        if (!File.Exists(path)) return;
        using (var reader = CitlaliAnimExtras.OpenPayloadReader(path))
        {
            if (System.Text.Encoding.ASCII.GetString(reader.ReadBytes(8)) != "MIPDSK01")
                throw new InvalidDataException("miside-player-desk.bin");
            playerDeskMesh = ReadBinMesh(reader, "MiSide native player bedroom gaming desk");
            int scrW = reader.ReadInt32();
            int scrH = reader.ReadInt32();
            int byteCount = reader.ReadInt32();
            byte[] raw = reader.ReadBytes(byteCount);
            monitorScreenTex = new Texture2D(scrW, scrH, TextureFormat.RGBA32, false, false)
            {
                name = "MiSide_MonitorScreenTex",
                wrapMode = TextureWrapMode.Clamp,
                filterMode = FilterMode.Bilinear,
                anisoLevel = 4,
                hideFlags = HideFlags.HideAndDontSave
            };
            fixed (byte* ptr = raw)
                monitorScreenTex.LoadRawTextureData((IntPtr)ptr, raw.Length);
            monitorScreenTex.Apply(false, false);

            monitorScreenMat = new Material(Materials["BedroomFloor"])
            {
                name = "MiSide_MonitorScreenMat",
                hideFlags = HideFlags.HideAndDontSave
            };
            monitorScreenMat.SetTexture("_MainTex", monitorScreenTex);
            monitorScreenMat.SetTextureScale("_MainTex", Vector2.one);
            monitorScreenMat.SetTextureOffset("_MainTex", Vector2.zero);
            monitorScreenMat.SetColor("_Color", Color.white);
            if (monitorScreenMat.HasProperty("_EmissionMap")) monitorScreenMat.SetTexture("_EmissionMap", monitorScreenTex);
            if (monitorScreenMat.HasProperty("_EmissionColor")) monitorScreenMat.SetColor("_EmissionColor", new Color(0.55f, 0.55f, 0.55f, 1f));
            monitorScreenMat.EnableKeyword("_EMISSION");

            int colCount = reader.ReadInt32();
            playerDeskColliderCenters = new Vector3[colCount];
            playerDeskColliderSizes = new Vector3[colCount];
            for (int i = 0; i < colCount; i++)
            {
                playerDeskColliderCenters[i] = new Vector3(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle());
                playerDeskColliderSizes[i] = new Vector3(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle());
            }
        }
    }

    private static FloorPoly ClipPolyByYPlane(FloorPoly poly, float yPlane, bool keepGreater)
    {
        var outPts = new List<Vector3>(poly.Pts.Count + 1);
        var outNrms = new List<Vector3>(poly.Pts.Count + 1);
        int count = poly.Pts.Count;
        for (int i = 0; i < count; i++)
        {
            Vector3 p1 = poly.Pts[i], n1 = poly.Nrms[i];
            Vector3 p2 = poly.Pts[(i + 1) % count], n2 = poly.Nrms[(i + 1) % count];
            float d1 = p1.y - yPlane;
            float d2 = p2.y - yPlane;
            bool in1 = keepGreater ? d1 >= 0f : d1 <= 0f;
            bool in2 = keepGreater ? d2 >= 0f : d2 <= 0f;
            if (in1) { outPts.Add(p1); outNrms.Add(n1); }
            if (in1 != in2 && ((d1 < 0f && d2 > 0f) || (d1 > 0f && d2 < 0f)))
            {
                float t = d1 / (d1 - d2);
                outPts.Add(Vector3.Lerp(p1, p2, t));
                outNrms.Add(Vector3.Lerp(n1, n2, t).normalized);
            }
        }
        return new FloorPoly { Pts = outPts, Nrms = outNrms };
    }

    private static void SplitPolysByY(List<FloorPoly> polys, float yPlane)
    {
        for (int idx = polys.Count - 1; idx >= 0; idx--)
        {
            var poly = polys[idx];
            float lo = float.MaxValue, hi = float.MinValue;
            for (int k = 0; k < poly.Pts.Count; k++)
            {
                float c = poly.Pts[k].y;
                if (c < lo) lo = c;
                if (c > hi) hi = c;
            }
            if (lo >= yPlane || hi <= yPlane) continue;
            polys.RemoveAt(idx);
            var loPoly = ClipPolyByYPlane(poly, yPlane, false);
            var hiPoly = ClipPolyByYPlane(poly, yPlane, true);
            if (loPoly.Pts.Count >= 3) polys.Add(loPoly);
            if (hiPoly.Pts.Count >= 3) polys.Add(hiPoly);
        }
    }

    // Matches Mila's level21 WallBedroom two-zone wall (Image 2):
    //   1) Baseboard [yFloor .. yFloor + 0.34] -> BedroomPlinth (V: 0.266..0.381)
    //   2) Lower vertical wainscoting paneling [yFloor + 0.34 .. yFloor + 1.81] -> BedroomCeiling rotated 90 deg
    //   3) Chair rail / dado trim [yFloor + 1.81 .. yFloor + 1.96] -> BedroomPlinth (V: 0.483..0.548)
    //   4) Upper wavy diamond wallpaper [yFloor + 1.96 .. ceiling] -> BedroomWall Mila
    private static void EmitBedroomWallTriangles(
        Vector3 va, Vector3 vb, Vector3 vc,
        Vector3 na, Vector3 nb, Vector3 nc,
        Vector3 faceNormal, float yFloor,
        List<Vector3> outV, List<Vector3> outN, List<Vector2> outU, List<int>[] groups)
    {
        float yBase = yFloor + 0.34f;
        float yPanel = yFloor + 1.81f;
        float yRail = yFloor + 1.96f;
        var polys = new List<FloorPoly>(4) {
            new FloorPoly { Pts = new List<Vector3>(3) { va, vb, vc }, Nrms = new List<Vector3>(3) { na, nb, nc } }
        };
        SplitPolysByY(polys, yBase);
        SplitPolysByY(polys, yPanel);
        SplitPolysByY(polys, yRail);

        bool alongZ = Mathf.Abs(faceNormal.x) > 0.5f;
        for (int p = 0; p < polys.Count; p++)
        {
            var pts = polys[p].Pts;
            var nrms = polys[p].Nrms;
            float avgY = 0f;
            for (int k = 0; k < pts.Count; k++) avgY += pts[k].y;
            avgY /= pts.Count;

            int band;
            int group;
            if (avgY < yBase) { band = 0; group = 13; }
            else if (avgY < yPanel) { band = 1; group = 6; }
            else if (avgY < yRail) { band = 2; group = 13; }
            else { band = 3; group = 2; }

            for (int k = 1; k + 1 < pts.Count; k++)
            {
                if (Vector3.Cross(pts[k] - pts[0], pts[k + 1] - pts[0]).sqrMagnitude < 1e-10f) continue;
                int[] tri = { 0, k, k + 1 };
                for (int t = 0; t < 3; t++)
                {
                    int idx = tri[t];
                    Vector3 pos = pts[idx];
                    float horiz = alongZ ? pos.z : pos.x;
                    Vector2 uv;
                    if (band == 0)
                        uv = new Vector2(0.5f, Mathf.Lerp(0.266f, 0.381f, Mathf.Clamp01((pos.y - yFloor) / 0.34f)));
                    else if (band == 1)
                        uv = new Vector2((pos.y - yBase) / 1.55f, horiz / 1.55f);
                    else if (band == 2)
                        uv = new Vector2(0.5f, Mathf.Lerp(0.483f, 0.548f, Mathf.Clamp01((pos.y - yPanel) / 0.15f)));
                    else
                        uv = new Vector2(horiz / 5.5f, (pos.y - yRail) / 5.5f);
                    groups[group].Add(outV.Count);
                    outV.Add(pos);
                    outN.Add(nrms[idx]);
                    outU.Add(uv);
                }
            }
        }
    }

    internal static Mesh BuildDoubleSidedMesh(string meshName, Vector3[] srcVerts, Vector3[] srcNormals, Vector2[] srcUv, int[][] srcTris, bool doubleSided = true)
    {
        int count = srcVerts != null ? srcVerts.Length : 0;
        int submeshes = srcTris != null ? srcTris.Length : 0;
        var mesh = new Mesh { name = meshName, hideFlags = HideFlags.HideAndDontSave };
        if (doubleSided && count > 0)
        {
            // Aihasto/DrawWorld hardcodes Cull Back in HLSL with no _Cull property.
            // Emitting a flipped-normal, reversed-winding backface copy disables backface culling
            // universally with zero Z-fighting and proper two-sided lighting on every MiSide prop/safe/locker!
            int totalVerts = count * 2;
            var verts = new Vector3[totalVerts];
            var normals = new Vector3[totalVerts];
            var uv = new Vector2[totalVerts];
            for (int i = 0; i < count; i++)
            {
                verts[i] = srcVerts[i];
                verts[count + i] = srcVerts[i];
                normals[i] = srcNormals[i];
                normals[count + i] = -srcNormals[i];
                uv[i] = srcUv[i];
                uv[count + i] = srcUv[i];
            }
            if (totalVerts > 65535) mesh.indexFormat = IndexFormat.UInt32;
            mesh.vertices = verts; mesh.normals = normals; mesh.uv = uv;
            mesh.subMeshCount = submeshes;
            for (int sub = 0; sub < submeshes; sub++)
            {
                var st = srcTris[sub];
                int tc = st.Length;
                var dt = new int[tc * 2];
                for (int k = 0; k < tc; k += 3)
                {
                    int a = st[k], b = st[k + 1], c = st[k + 2];
                    dt[k] = a; dt[k + 1] = b; dt[k + 2] = c;
                    dt[tc + k] = count + a; dt[tc + k + 1] = count + c; dt[tc + k + 2] = count + b;
                }
                mesh.SetTriangles(dt, sub);
            }
        }
        else
        {
            if (count > 65535) mesh.indexFormat = IndexFormat.UInt32;
            mesh.vertices = srcVerts; mesh.normals = srcNormals; mesh.uv = srcUv;
            mesh.subMeshCount = submeshes;
            for (int sub = 0; sub < submeshes; sub++) mesh.SetTriangles(srcTris[sub], sub);
        }
        mesh.RecalculateBounds();
        return mesh;
    }

    internal static unsafe Vector3[] ReadVector3Array(BinaryReader reader, int count)
    {
        var arr = new Vector3[count];
        if (count <= 0) return arr;
        int bytes = count * 12;
        byte[] raw = reader.ReadBytes(bytes);
        if (raw.Length != bytes) throw new EndOfStreamException("Truncated Vector3 array");
        fixed (byte* src = raw)
        fixed (Vector3* dst = arr)
            Buffer.MemoryCopy(src, dst, bytes, bytes);
        return arr;
    }

    internal static unsafe Vector2[] ReadVector2Array(BinaryReader reader, int count)
    {
        var arr = new Vector2[count];
        if (count <= 0) return arr;
        int bytes = count * 8;
        byte[] raw = reader.ReadBytes(bytes);
        if (raw.Length != bytes) throw new EndOfStreamException("Truncated Vector2 array");
        fixed (byte* src = raw)
        fixed (Vector2* dst = arr)
            Buffer.MemoryCopy(src, dst, bytes, bytes);
        return arr;
    }

    internal static unsafe int[] ReadIntArray(BinaryReader reader, int count)
    {
        var arr = new int[count];
        if (count <= 0) return arr;
        int bytes = count * 4;
        byte[] raw = reader.ReadBytes(bytes);
        if (raw.Length != bytes) throw new EndOfStreamException("Truncated int array");
        fixed (byte* src = raw)
        fixed (int* dst = arr)
            Buffer.MemoryCopy(src, dst, bytes, bytes);
        return arr;
    }

    internal static Mesh ReadBinMesh(BinaryReader reader, string meshName, bool doubleSided = true)
    {
        int count = reader.ReadInt32(), submeshes = reader.ReadInt32();
        var srcVerts = ReadVector3Array(reader, count);
        var srcNormals = ReadVector3Array(reader, count);
        var srcUv = ReadVector2Array(reader, count);
        var srcTris = new int[submeshes][];
        for (int sub = 0; sub < submeshes; sub++)
        {
            int idxCount = reader.ReadInt32();
            srcTris[sub] = ReadIntArray(reader, idxCount);
        }
        return BuildDoubleSidedMesh(meshName, srcVerts, srcNormals, srcUv, srcTris, doubleSided);
    }

    private static readonly float[][] WallWindowCutouts = {
        new[] { -21.05f, -20.68f, 22.30f, 25.55f, 3.78f, 7.78f },
        new[] { -10.50f, -6.40f, 22.30f, 25.55f, -12.95f, -12.55f },
        new[] { 7.45f, 11.50f, 22.30f, 25.55f, -12.95f, -12.55f },
        new[] { -12.95f, -8.85f, 15.55f, 18.80f, -12.95f, -12.55f },
        new[] { 7.45f, 11.55f, 15.55f, 18.80f, -12.95f, -12.55f },
        new[] { -21.05f, -20.65f, 15.55f, 18.80f, 3.75f, 7.80f },
        new[] { 19.50f, 19.90f, 15.55f, 18.80f, 3.75f, 7.80f },
        new[] { 19.50f, 19.90f, 22.30f, 25.55f, 3.75f, 7.80f }
    };

    private static bool PointInBox(Vector3 p, float[] box)
    {
        return p.x >= box[0] && p.x <= box[1] && p.y >= box[2] && p.y <= box[3] && p.z >= box[4] && p.z <= box[5];
    }

    private static bool IsWindowCutoutTriangle(Vector3 a, Vector3 b, Vector3 c)
    {
        for (int i = 0; i < WallWindowCutouts.Length; i++)
        {
            var box = WallWindowCutouts[i];
            if (PointInBox(a, box) && PointInBox(b, box) && PointInBox(c, box)) return true;
        }
        return false;
    }

    private static bool IsUpstairsBedroomRegion(Vector3 center)
    {
        return center.y >= 19.8f && center.y < 27.2f && (center.x < -7.36f || center.z < -1.67f) && center.z >= -12.90f;
    }

    private static bool IsKitchenRegion(Vector3 center)
    {
        return center.x > 6.22f && center.y >= 13.1f && center.y < 20.3f && center.z >= -1.67f && center.z < 14.5f;
    }

    private static bool IsBathroomRegion(Vector3 center)
    {
        return center.x > 6.22f && center.y >= 19.8f && center.y < 27.2f && center.z >= -1.67f;
    }

    private static bool IsBedroomInteriorWall(Vector3 center, Vector3 normal)
    {
        return IsUpstairsBedroomRegion(center) && !(center.x > -7.45f && center.z > -1.75f && (normal.x > 0.5f || normal.z > 0.5f));
    }

    private static bool IsKitchenInteriorWall(Vector3 center, Vector3 normal)
    {
        return IsKitchenRegion(center) && !(center.x < 6.35f && normal.x < -0.5f) && !(center.z < -1.35f && normal.z < -0.5f);
    }

    private static bool IsBathroomInteriorWall(Vector3 center, Vector3 normal)
    {
        return IsBathroomRegion(center) && !(center.x < 6.30f && normal.x < -0.5f) && !(center.z < -1.35f && normal.z < -0.5f);
    }

    private struct FloorPoly
    {
        internal List<Vector3> Pts;
        internal List<Vector3> Nrms;
    }

    private static FloorPoly ClipPolyByAxisPlane(FloorPoly poly, int axis, float plane, bool keepGreater)
    {
        var outPts = new List<Vector3>(poly.Pts.Count + 1);
        var outNrms = new List<Vector3>(poly.Pts.Count + 1);
        int count = poly.Pts.Count;
        for (int i = 0; i < count; i++)
        {
            Vector3 p1 = poly.Pts[i], n1 = poly.Nrms[i];
            Vector3 p2 = poly.Pts[(i + 1) % count], n2 = poly.Nrms[(i + 1) % count];
            float d1 = (axis == 0 ? p1.x : p1.z) - plane;
            float d2 = (axis == 0 ? p2.x : p2.z) - plane;
            bool in1 = keepGreater ? d1 >= 0f : d1 <= 0f;
            bool in2 = keepGreater ? d2 >= 0f : d2 <= 0f;
            if (in1) { outPts.Add(p1); outNrms.Add(n1); }
            if (in1 != in2 && ((d1 < 0f && d2 > 0f) || (d1 > 0f && d2 < 0f)))
            {
                float t = d1 / (d1 - d2);
                outPts.Add(Vector3.Lerp(p1, p2, t));
                outNrms.Add(Vector3.Lerp(n1, n2, t).normalized);
            }
        }
        return new FloorPoly { Pts = outPts, Nrms = outNrms };
    }

    private static void SplitFloorPolys(List<FloorPoly> polys, int axis, float plane)
    {
        for (int idx = polys.Count - 1; idx >= 0; idx--)
        {
            var poly = polys[idx];
            float lo = float.MaxValue, hi = float.MinValue;
            for (int k = 0; k < poly.Pts.Count; k++)
            {
                float c = axis == 0 ? poly.Pts[k].x : poly.Pts[k].z;
                if (c < lo) lo = c;
                if (c > hi) hi = c;
            }
            if (lo >= plane || hi <= plane) continue;
            polys.RemoveAt(idx);
            var loPoly = ClipPolyByAxisPlane(poly, axis, plane, false);
            var hiPoly = ClipPolyByAxisPlane(poly, axis, plane, true);
            if (loPoly.Pts.Count >= 3) polys.Add(loPoly);
            if (hiPoly.Pts.Count >= 3) polys.Add(hiPoly);
        }
    }

    private static void EmitFloorTriangles(
        Vector3 va, Vector3 vb, Vector3 vc,
        Vector3 na, Vector3 nb, Vector3 nc,
        List<Vector3> outV, List<Vector3> outN, List<Vector2> outU, List<int>[] groups)
    {
        var polys = new List<FloorPoly>(4) {
            new FloorPoly { Pts = new List<Vector3>(3) { va, vb, vc }, Nrms = new List<Vector3>(3) { na, nb, nc } }
        };
        float avgY = (va.y + vb.y + vc.y) / 3f;
        if (avgY >= 12.8f && avgY < 19.5f)
        {
            SplitFloorPolys(polys, 0, 6.22f);
            SplitFloorPolys(polys, 2, -1.67f);
        }
        else if (avgY >= 19.8f && avgY < 26.4f)
        {
            SplitFloorPolys(polys, 0, -7.36f);
            SplitFloorPolys(polys, 2, -1.67f);
            SplitFloorPolys(polys, 2, -12.90f);
        }
        for (int p = 0; p < polys.Count; p++)
        {
            var pts = polys[p].Pts;
            var nrms = polys[p].Nrms;
            Vector3 polyCenter = Vector3.zero;
            for (int k = 0; k < pts.Count; k++) polyCenter += pts[k];
            polyCenter /= pts.Count;

            int group;
            float uvScale;
            // Attic floor (Y >= 26.4) is ALWAYS uniform HallFloor (uvScale=2.5, matching BrokenP1..P4!) — never split into BedroomFloor!
            if (polyCenter.y < 26.4f && IsUpstairsBedroomRegion(polyCenter)) { group = 1; uvScale = 3.3f; }
            else if (polyCenter.y < 19.5f && IsKitchenRegion(polyCenter)) { group = 11; uvScale = 2.5f; }
            else { group = 12; uvScale = 2.5f; }

            for (int k = 1; k + 1 < pts.Count; k++)
            {
                if (Vector3.Cross(pts[k] - pts[0], pts[k + 1] - pts[0]).sqrMagnitude < 1e-10f) continue;
                int[] tri = { 0, k, k + 1 };
                for (int t = 0; t < 3; t++)
                {
                    Vector3 pos = pts[tri[t]];
                    groups[group].Add(outV.Count);
                    outV.Add(pos);
                    outN.Add(nrms[tri[t]]);
                    outU.Add(new Vector2(pos.x, pos.z) / uvScale);
                }
            }
        }
    }

    private static void EmitCeilingTriangles(
        Vector3 va, Vector3 vb, Vector3 vc,
        Vector3 na, Vector3 nb, Vector3 nc,
        List<Vector3> outV, List<Vector3> outN, List<Vector2> outU, List<int>[] groups)
    {
        var polys = new List<FloorPoly>(4) {
            new FloorPoly { Pts = new List<Vector3>(3) { va, vb, vc }, Nrms = new List<Vector3>(3) { na, nb, nc } }
        };
        // Static-batch triangles can span several rooms. Material selection by
        // their original center produces diagonal patches of another ceiling.
        // Clip at every boundary used by the room predicates before choosing.
        SplitFloorPolys(polys, 0, -7.36f);
        SplitFloorPolys(polys, 0, 6.22f);
        SplitFloorPolys(polys, 2, -12.90f);
        SplitFloorPolys(polys, 2, -1.67f);
        SplitFloorPolys(polys, 2, 14.5f);
        for (int p = 0; p < polys.Count; p++)
        {
            var pts = polys[p].Pts;
            var nrms = polys[p].Nrms;
            Vector3 center = Vector3.zero;
            for (int k = 0; k < pts.Count; k++) center += pts[k];
            center /= pts.Count;
            int group;
            float uvScale;
            if (IsUpstairsBedroomRegion(center)) { group = 6; uvScale = 3.5f; }
            else if (IsKitchenRegion(center)) { group = 7; uvScale = 3.5f; }
            else if (IsBathroomRegion(center)) { group = 8; uvScale = 2.5f; }
            else { group = 9; uvScale = 4f; }
            for (int k = 1; k + 1 < pts.Count; k++)
            {
                if (Vector3.Cross(pts[k] - pts[0], pts[k + 1] - pts[0]).sqrMagnitude < 1e-10f) continue;
                int[] tri = { 0, k, k + 1 };
                for (int t = 0; t < 3; t++)
                {
                    int index = tri[t];
                    Vector3 position = pts[index];
                    groups[group].Add(outV.Count);
                    outV.Add(position); outN.Add(nrms[index]);
                    outU.Add(new Vector2(position.x, position.z) / uvScale);
                }
            }
        }
    }

    private struct AxisWallTri
    {
        internal Vector3 A, B, C, N;
        internal bool Wide;
    }

    // Ceiling triangles collected across all 6 surface files before generating wall trim (attic is processed after walls).
    private static readonly List<Vector3> CeilingTris = new List<Vector3>();

    private static void EnsureCeilingTrisLoaded()
    {
        if (CeilingTris.Count > 0) return;
        string dir = Path.Combine(Paths.PluginPath, "CitlaliMod");
        for (int s = 0; s < Surfaces.Length; s++)
        {
            string path = Path.Combine(dir, "granny-" + Surfaces[s].File + "-surfaces.bin");
            if (!File.Exists(path)) continue;
            Vector3[] verts; Vector2[] uvs; int[] idx;
            using (var r = new BinaryReader(File.OpenRead(path)))
            {
                if (System.Text.Encoding.ASCII.GetString(r.ReadBytes(8)) != "MISURF01") continue;
                int c = r.ReadInt32(), ic = r.ReadInt32();
                verts = ReadVector3Array(r, c);
                r.BaseStream.Seek((long)c * 12L, SeekOrigin.Current); // skip normals
                uvs = ReadVector2Array(r, c);
                idx = ReadIntArray(r, ic);
            }
            for (int i = 0; i + 2 < idx.Length; i += 3)
            {
                Vector3 a = verts[idx[i]], b = verts[idx[i + 1]], c = verts[idx[i + 2]];
                Vector2 uv0 = uvs[idx[i]], uv1 = uvs[idx[i + 1]], uv2 = uvs[idx[i + 2]];
                float uMin = Mathf.Min(uv0.x, Mathf.Min(uv1.x, uv2.x));
                float uMax = Mathf.Max(uv0.x, Mathf.Max(uv1.x, uv2.x));
                float vMin = Mathf.Min(uv0.y, Mathf.Min(uv1.y, uv2.y));
                float vMax = Mathf.Max(uv0.y, Mathf.Max(uv1.y, uv2.y));
                if (uMin >= 0.745f && uMax <= 1.005f && vMin >= 0.285f && vMax <= 0.360f) continue;
                Vector3 nrm = Vector3.Cross(b - a, c - a).normalized;
                if (nrm.y < -0.7f)
                {
                    CeilingTris.Add(a);
                    CeilingTris.Add(b);
                    CeilingTris.Add(c);
                }
            }
        }
    }

    private static bool CeilingCovers(float x, float y, float z, out float ceilY)
    {
        for (int i = 0; i + 2 < CeilingTris.Count; i += 3)
        {
            Vector3 a = CeilingTris[i], b = CeilingTris[i + 1], c = CeilingTris[i + 2];
            float ty = (a.y + b.y + c.y) / 3f;
            if (Mathf.Abs(ty - y) > 0.22f) continue;
            float d1 = (x - b.x) * (a.z - b.z) - (a.x - b.x) * (z - b.z);
            float d2 = (x - c.x) * (b.z - c.z) - (b.x - c.x) * (z - c.z);
            float d3 = (x - a.x) * (c.z - a.z) - (c.x - a.x) * (z - a.z);
            bool neg = d1 < -1e-4f || d2 < -1e-4f || d3 < -1e-4f, pos = d1 > 1e-4f || d2 > 1e-4f || d3 > 1e-4f;
            if (!(neg && pos))
            {
                ceilY = ty;
                return true;
            }
        }
        ceilY = y;
        return false;
    }

    private sealed class CornerSpan
    {
        internal float X, Z, YMin, YMax;
        internal Vector3 N, PerpN, Inward;
    }

    private static bool NearTrim(List<Vector3> trimVertices, float x, float z, float yMin, float yMax, float radius)
    {
        float r2 = radius * radius;
        for (int i = 0; i < trimVertices.Count; i++)
        {
            Vector3 tv = trimVertices[i];
            if (tv.y < yMin - 0.15f || tv.y > yMax + 0.15f) continue;
            float dx = tv.x - x, dz = tv.z - z;
            if (dx * dx + dz * dz < r2) return true;
        }
        return false;
    }

    private static void EmitQuad(List<Vector3> v, List<Vector3> n, List<Vector2> u, List<int> tris,
        Vector3 q00, Vector3 q01, Vector3 q11, Vector3 q10, Vector3 normal,
        Vector2 uv00, Vector2 uv01, Vector2 uv11, Vector2 uv10)
    {
        int baseIdx = v.Count;
        v.Add(q00); v.Add(q01); v.Add(q11); v.Add(q10);
        n.Add(normal); n.Add(normal); n.Add(normal); n.Add(normal);
        u.Add(uv00); u.Add(uv01); u.Add(uv11); u.Add(uv10);
        bool forward = Vector3.Dot(Vector3.Cross(q01 - q00, q11 - q00), normal) >= 0f;
        if (forward)
        {
            tris.Add(baseIdx); tris.Add(baseIdx + 1); tris.Add(baseIdx + 2);
            tris.Add(baseIdx); tris.Add(baseIdx + 2); tris.Add(baseIdx + 3);
        }
        else
        {
            tris.Add(baseIdx); tris.Add(baseIdx + 2); tris.Add(baseIdx + 1);
            tris.Add(baseIdx); tris.Add(baseIdx + 3); tris.Add(baseIdx + 2);
        }
    }

    private static void EmitThresholdStrip(List<Vector3> v, List<Vector3> n, List<Vector2> u, List<int> trimTris,
        float x0, float x1, float z0, float z1, float yBot, float yTop, bool alongX)
    {
        float span = alongX ? (x1 - x0) : (z1 - z0);
        Vector2 uv00 = new Vector2(0f, 0.76f), uv01 = new Vector2(0f, 0.85f);
        Vector2 uv11 = new Vector2(span / 4f, 0.85f), uv10 = new Vector2(span / 4f, 0.76f);
        if (alongX)
        {
            EmitQuad(v, n, u, trimTris, new Vector3(x0, yTop, z0), new Vector3(x0, yTop, z1), new Vector3(x1, yTop, z1), new Vector3(x1, yTop, z0), Vector3.up, uv00, uv01, uv11, uv10);
            EmitQuad(v, n, u, trimTris, new Vector3(x0, yBot, z0), new Vector3(x0, yTop, z0), new Vector3(x1, yTop, z0), new Vector3(x1, yBot, z0), Vector3.back, uv00, uv01, uv11, uv10);
            EmitQuad(v, n, u, trimTris, new Vector3(x0, yBot, z1), new Vector3(x0, yTop, z1), new Vector3(x1, yTop, z1), new Vector3(x1, yBot, z1), Vector3.forward, uv00, uv01, uv11, uv10);
        }
        else
        {
            EmitQuad(v, n, u, trimTris, new Vector3(x0, yTop, z0), new Vector3(x1, yTop, z0), new Vector3(x1, yTop, z1), new Vector3(x0, yTop, z1), Vector3.up, uv00, uv01, uv11, uv10);
            EmitQuad(v, n, u, trimTris, new Vector3(x0, yBot, z0), new Vector3(x0, yTop, z0), new Vector3(x0, yTop, z1), new Vector3(x0, yBot, z1), Vector3.left, uv00, uv01, uv11, uv10);
            EmitQuad(v, n, u, trimTris, new Vector3(x1, yBot, z0), new Vector3(x1, yTop, z0), new Vector3(x1, yTop, z1), new Vector3(x1, yBot, z1), Vector3.right, uv00, uv01, uv11, uv10);
        }
    }

    private static void GenerateWoodTrim(List<AxisWallTri> axisWalls, List<Vector3> trimVertices,
        List<Vector3> v, List<Vector3> n, List<Vector2> u, List<int> trimTris, List<int> bedroomPlinthTris, bool addThresholds)
    {
        EnsureCeilingTrisLoaded();
        var seenBase = new HashSet<string>();
        var seenCrown = new HashSet<string>();
        var corners = new Dictionary<string, CornerSpan>();
        int crownCount = 0;
        for (int ti = 0; ti < axisWalls.Count; ti++)
        {
            var wt = axisWalls[ti];
            var pts = new[] { wt.A, wt.B, wt.C };
            for (int e = 0; e < 3; e++)
            {
                Vector3 p0 = pts[e];
                Vector3 p1 = pts[(e + 1) % 3];
                Vector3 pOther = pts[(e + 2) % 3];

                // 1) Baseboards along floor-level horizontal bottom edges (also short strips beside door frames)
                if (Mathf.Abs(p0.y - p1.y) < 0.05f && pOther.y > p0.y + 0.1f)
                {
                    float len = Vector2.Distance(new Vector2(p0.x, p0.z), new Vector2(p1.x, p1.z));
                    if (len > 0.08f)
                    {
                        float yAvg = (p0.y + p1.y) * 0.5f;
                        bool nearFloor = false;
                        for (int fi = 0; fi < FloorLevels.Length; fi++)
                            if (Mathf.Abs(yAvg - FloorLevels[fi]) <= 0.18f) { nearFloor = true; break; }
                        Vector3 midE = (p0 + p1) * 0.5f;
                        bool coveredByOriginal = NearTrim(trimVertices, p0.x, p0.z, yAvg, yAvg, 0.2f) &&
                                                 NearTrim(trimVertices, p1.x, p1.z, yAvg, yAvg, 0.2f) &&
                                                 NearTrim(trimVertices, midE.x, midE.z, yAvg, yAvg, 0.2f);
                        if (nearFloor && !coveredByOriginal && !IsBedroomInteriorWall(midE, wt.N))
                        {
                            Vector3 mid = (p0 + p1) * 0.5f;
                            string bkey = Mathf.RoundToInt(mid.x * 20f) + "_" + Mathf.RoundToInt(yAvg * 2f) + "_" + Mathf.RoundToInt(mid.z * 20f) + "_" + Mathf.RoundToInt(len * 20f) + "_" + Mathf.RoundToInt(wt.N.x) + "_" + Mathf.RoundToInt(wt.N.z);
                            if (seenBase.Add(bkey))
                            {
                                Vector3 off = wt.N * 0.025f;
                                Vector3 q00 = p0 + off;
                                Vector3 q10 = p1 + off;
                                // Never let Cellar baseboards poke below the Garage concrete ceiling (Y=7.45, Image 7)!
                                if (yAvg < 7.52f)
                                {
                                    q00.y = Mathf.Max(q00.y, 7.50f);
                                    q10.y = Mathf.Max(q10.y, 7.50f);
                                }
                                Vector3 q01 = q00 + Vector3.up * 0.36f;
                                Vector3 q11 = q10 + Vector3.up * 0.36f;
                                EmitQuad(v, n, u, trimTris, q00, q01, q11, q10, wt.N,
                                    new Vector2(0f, 0.76f), new Vector2(0f, 0.85f), new Vector2(len / 4f, 0.85f), new Vector2(len / 4f, 0.76f));
                            }
                        }
                    }
                }

                // 1b) Crown molding along wall/ceiling junctions (top edge of a wall with a ceiling right in front of it)
                if (Mathf.Abs(p0.y - p1.y) < 0.05f && pOther.y < p0.y - 0.02f)
                {
                    float len = Vector2.Distance(new Vector2(p0.x, p0.z), new Vector2(p1.x, p1.z));
                    float yTop = (p0.y + p1.y) * 0.5f;
                    Vector3 midE = (p0 + p1) * 0.5f;
                    Vector3 probe = midE + wt.N * 0.2f;
                    if (len > 0.08f && CeilingCovers(probe.x, yTop, probe.z, out float ceilY))
                    {
                        string ckey = Mathf.RoundToInt(midE.x * 20f) + "_" + Mathf.RoundToInt(yTop * 4f) + "_" + Mathf.RoundToInt(midE.z * 20f) + "_" + Mathf.RoundToInt(len * 20f) + "_" + Mathf.RoundToInt(wt.N.x) + "_" + Mathf.RoundToInt(wt.N.z);
                        if (seenCrown.Add(ckey))
                        {
                            Vector3 off = wt.N * 0.025f;
                            Vector3 q01 = new Vector3(p0.x, ceilY + 0.01f, p0.z) + off;
                            Vector3 q11 = new Vector3(p1.x, ceilY + 0.01f, p1.z) + off;
                            Vector3 q00 = q01 - Vector3.up * 0.35f;
                            Vector3 q10 = q11 - Vector3.up * 0.35f;
                            if (yTop >= 22.0f && IsBedroomInteriorWall(probe, wt.N))
                            {
                                EmitQuad(v, n, u, bedroomPlinthTris, q00, q01, q11, q10, wt.N,
                                    new Vector2(0.5f, 0.266f), new Vector2(0.5f, 0.381f), new Vector2(0.5f, 0.381f), new Vector2(0.5f, 0.266f));
                            }
                            else
                            {
                                EmitQuad(v, n, u, trimTris, q00, q01, q11, q10, wt.N,
                                    new Vector2(0f, 0.76f), new Vector2(0f, 0.85f), new Vector2(len / 4f, 0.85f), new Vector2(len / 4f, 0.76f));
                            }
                            crownCount++;
                        }
                    }
                }

                // 2) Vertical wood corner strips where perpendicular room walls meet (never on door/window frames)
                if (wt.Wide && Mathf.Abs(p0.x - p1.x) < 0.05f && Mathf.Abs(p0.z - p1.z) < 0.05f)
                {
                    float yMin = Mathf.Min(p0.y, p1.y);
                    float yMax = Mathf.Max(p0.y, p1.y);
                    if (yMax - yMin <= 3.2f) continue;

                    float cx = (p0.x + p1.x) * 0.5f;
                    float cz = (p0.z + p1.z) * 0.5f;
                    if (NearTrim(trimVertices, cx, cz, yMin, yMax, 0.65f)) continue;

                    bool hasPerp = false;
                    Vector3 perpN = Vector3.zero;
                    for (int oi = 0; oi < axisWalls.Count; oi++)
                    {
                        if (oi == ti) continue;
                        var ot = axisWalls[oi];
                        if (Mathf.Abs(Vector3.Dot(wt.N, ot.N)) >= 0.2f) continue;
                        float oMinY = Mathf.Min(ot.A.y, Mathf.Min(ot.B.y, ot.C.y));
                        float oMaxY = Mathf.Max(ot.A.y, Mathf.Max(ot.B.y, ot.C.y));
                        if (oMaxY < yMin + 0.5f || oMinY > yMax - 0.5f) continue;
                        if (Vector2.Distance(new Vector2(ot.A.x, ot.A.z), new Vector2(cx, cz)) < 0.06f ||
                            Vector2.Distance(new Vector2(ot.B.x, ot.B.z), new Vector2(cx, cz)) < 0.06f ||
                            Vector2.Distance(new Vector2(ot.C.x, ot.C.z), new Vector2(cx, cz)) < 0.06f)
                        {
                            hasPerp = true;
                            perpN = ot.N;
                            break;
                        }
                    }
                    if (!hasPerp) continue;

                    Vector3 inward = new Vector3(pOther.x - cx, 0f, pOther.z - cz);
                    inward -= wt.N * Vector3.Dot(inward, wt.N);
                    if (inward.sqrMagnitude <= 0.01f) continue;
                    inward.Normalize();

                    int story = yMin < 13.0f ? 0 : yMin < 19.95f ? 1 : yMin < 26.75f ? 2 : 3;
                    string ckey = story + "_" + Mathf.RoundToInt(cx * 2f) + "_" + Mathf.RoundToInt(cz * 2f) + "_" +
                        Mathf.RoundToInt(wt.N.x) + "_" + Mathf.RoundToInt(wt.N.z) + "_" +
                        Mathf.RoundToInt(inward.x) + "_" + Mathf.RoundToInt(inward.z);
                    if (!corners.TryGetValue(ckey, out var span))
                    {
                        corners[ckey] = new CornerSpan
                        {
                            X = cx, Z = cz, YMin = yMin, YMax = yMax,
                            N = wt.N, PerpN = perpN, Inward = inward
                        };
                    }
                    else
                    {
                        if (yMin < span.YMin) span.YMin = yMin;
                        if (yMax > span.YMax) span.YMax = yMax;
                    }
                }
            }
        }

        foreach (var span in corners.Values)
        {
            Vector3 cornerOff = (span.N + span.PerpN) * 0.022f;
            Vector3 innerOff = span.N * 0.022f + span.Inward * 0.20f;
            Vector3 bot = new Vector3(span.X, span.YMin, span.Z) + cornerOff;
            Vector3 top = new Vector3(span.X, span.YMax, span.Z) + cornerOff;
            Vector3 botIn = new Vector3(span.X, span.YMin, span.Z) + innerOff;
            Vector3 topIn = new Vector3(span.X, span.YMax, span.Z) + innerOff;
            float dy = span.YMax - span.YMin;
            Vector3 midCorner = new Vector3(span.X, (span.YMin + span.YMax) * 0.5f, span.Z) + (span.N + span.PerpN) * 0.2f;
            if (midCorner.y >= 20.5f && IsBedroomInteriorWall(midCorner, span.N))
            {
                EmitQuad(v, n, u, bedroomPlinthTris, bot, top, topIn, botIn, span.N,
                    new Vector2(0.5f, 0.266f), new Vector2(0.5f, 0.266f), new Vector2(0.5f, 0.381f), new Vector2(0.5f, 0.381f));
            }
            else
            {
                // Map Y along u so wood plank grain runs vertically along the post
                EmitQuad(v, n, u, trimTris, bot, top, topIn, botIn, span.N,
                    new Vector2(0f, 0.76f), new Vector2(dy / 4f, 0.76f), new Vector2(dy / 4f, 0.85f), new Vector2(0f, 0.85f));
            }
        }

        Log?.Invoke("Wood trim: baseboards=" + seenBase.Count + " crown=" + crownCount + " corners=" + corners.Count + " ceilingTris=" + CeilingTris.Count / 3);

        if (addThresholds)
        {
            // Floor 1 doorway threshold sills separating adjacent floor textures
            EmitThresholdStrip(v, n, u, trimTris, 6.00f, 6.43f, 9.64f, 13.05f, 13.305f, 13.334f, false);
            EmitThresholdStrip(v, n, u, trimTris, 7.29f, 10.71f, -1.87f, -1.45f, 13.305f, 13.334f, true);
            EmitThresholdStrip(v, n, u, trimTris, -11.99f, -8.57f, -1.87f, -1.45f, 13.305f, 13.334f, true);
            EmitThresholdStrip(v, n, u, trimTris, -7.57f, -7.15f, 9.64f, 13.05f, 13.305f, 13.334f, false);
            // Floor 2 doorway threshold sills
            EmitThresholdStrip(v, n, u, trimTris, -7.57f, -7.15f, 9.71f, 13.13f, 20.085f, 20.106f, false);
            EmitThresholdStrip(v, n, u, trimTris, -5.70f, -2.29f, -1.88f, -1.45f, 20.085f, 20.106f, true);
            EmitThresholdStrip(v, n, u, trimTris, 1.08f, 4.49f, -1.88f, -1.45f, 20.085f, 20.106f, true);
            EmitThresholdStrip(v, n, u, trimTris, 5.98f, 6.41f, -1.38f, 2.04f, 20.085f, 20.106f, false);
            // West-North bedroom closet doorway (-19.49..-16.82, Z=-1.86..-1.48) is now sealed into a solid wall -> no threshold sill!
            EmitThresholdStrip(v, n, u, trimTris, -15.52f, -15.19f, -11.72f, -9.06f, 20.085f, 20.106f, false);
        }
    }

    private static bool IsCrazyBasementZone(Surface surface, Vector3 c)
    {
        if (surface.File == "oldfloor" || surface.File == "oldwalls") return true;
        // Include ALL of Del2Cellar (upper Crazy Mita basement AND lower stairwell Y=7.36..12.15 going down from basement!)
        if (surface.File == "cellar") return true;
        return false;
    }

    private static Material cachedOldWallsCrowMat;

    private static Material[] BuildSurfaceMaterials(Material originalMat, string surfaceFile = null)
    {
        var crateWood = MiSideDoorAndCellar.GetCrateWoodMaterial();
        Material slot0 = originalMat;
        // Image 5: OldHouseWalls originalMat uses Granny's static-lightmapped Standard shader which renders pitch black
        // on runtime meshes without UV2 lightmaps! Clone our dynamically-lit MiSide shader with originalMat's _MainTex
        // so the Crow Cage displays Granny's 100% original texture brightly and cleanly!
        if (string.Equals(surfaceFile, "oldwalls", StringComparison.Ordinal) && originalMat != null)
        {
            if (cachedOldWallsCrowMat == null)
            {
                Texture origTex = originalMat.HasProperty("_MainTex") ? originalMat.GetTexture("_MainTex") : null;
                if (origTex != null && Materials.TryGetValue("Door Wooden 1", out var tpl) && tpl != null)
                {
                    var m = new Material(tpl)
                    {
                        name = "MiSide_OldWalls_CrowCageLit",
                        hideFlags = HideFlags.HideAndDontSave
                    };
                    if (m.HasProperty("_MainTex")) { m.SetTexture("_MainTex", origTex); m.SetTextureScale("_MainTex", Vector2.one); m.SetTextureOffset("_MainTex", Vector2.zero); }
                    if (m.HasProperty("_BaseMap")) m.SetTexture("_BaseMap", origTex);
                    if (m.HasProperty("_BumpMap")) m.SetTexture("_BumpMap", null);
                    if (m.HasProperty("_BumpScale")) m.SetFloat("_BumpScale", 0f);
                    if (m.HasProperty("_Color")) m.SetColor("_Color", Color.white);
                    if (m.HasProperty("_BaseColor")) m.SetColor("_BaseColor", Color.white);
                    cachedOldWallsCrowMat = m;
                }
            }
            if (cachedOldWallsCrowMat != null) slot0 = cachedOldWallsCrowMat;
        }
        return new[] {
            slot0,
            Materials["BedroomFloor"],
            Materials["BedroomWall Mila"],
            Materials["KitchenWall Mila"],
            Materials["BathroomWall Mila"],
            Materials["RoomWall Mila"],
            Materials["BedroomCeiling"],
            Materials["KitchenCeiling"],
            Materials["ToiletCeiling"],
            Materials["RoomWall"],
            Materials["PlinthHall"],
            Materials["KitchenFloor"],
            Materials["HallFloor"],
            Materials["BedroomPlinth"],
            Materials.TryGetValue("BasemenWall Test 4", out var cbWall) ? cbWall : Materials["RoomWall"],
            Materials.TryGetValue("BasementFloor", out var cbFloor) ? cbFloor : Materials["HallFloor"],
            Materials.TryGetValue("BasementCeiling", out var cbCeil) ? cbCeil : Materials["RoomWall"],
            Materials.TryGetValue("BasementStairs", out var cbStairs) ? cbStairs : Materials["PlinthHall"],
            crateWood != null ? crateWood : Materials["PlinthHall"],
        };
    }

    private static void ReplaceSurface(Renderer original, Surface surface)
    {
        // Fast path: reuse cached GPU surface mesh from RAM -> ZERO disk reads & ZERO mesh rebuild on reload!
        if (CachedSurfaceMeshes.TryGetValue(surface.File, out var cachedMesh) && cachedMesh != null)
        {
            var cachedGo = new GameObject("MiSide_Surface_" + surface.File) { layer = original.gameObject.layer };
            cachedGo.AddComponent<MeshFilter>().sharedMesh = cachedMesh;
            var cachedRend = cachedGo.AddComponent<MeshRenderer>();
            cachedRend.sharedMaterials = BuildSurfaceMaterials(original.sharedMaterial, surface.File);
            cachedRend.shadowCastingMode = original.shadowCastingMode;
            cachedRend.receiveShadows = original.receiveShadows;
            original.enabled = false;
            if (surface.File == "attic")
            {
                var origCol = original.GetComponent<MeshCollider>();
                if (origCol != null) origCol.enabled = false;
                var cleanAtticCol = cachedGo.AddComponent<MeshCollider>();
                cleanAtticCol.sharedMesh = cachedMesh;
            }
            Replacements.Add(new Replacement { Original = original, Object = cachedGo, Mesh = null });
            return;
        }

        string dir = Path.Combine(Paths.PluginPath, "CitlaliMod");
        string path = Path.Combine(dir, "granny-" + surface.File + "-surfaces.bin");
        if (surface.File == "cellar" || surface.File == "oldwalls")
        {
            string cleanPath = Path.Combine(dir, "granny-" + surface.File + "-clean-surfaces.bin");
            if (File.Exists(cleanPath)) path = cleanPath;
        }
        Vector3[] vertices, normals; Vector2[] uv; int[] indices;
        using (var reader = CitlaliAnimExtras.OpenPayloadReader(path))
        {
            if (System.Text.Encoding.ASCII.GetString(reader.ReadBytes(8)) != "MISURF01") throw new InvalidDataException(path);
            int count = reader.ReadInt32(), indexCount = reader.ReadInt32();
            vertices = ReadVector3Array(reader, count);
            normals = ReadVector3Array(reader, count);
            uv = ReadVector2Array(reader, count);
            indices = ReadIntArray(reader, indexCount);
        }
        var v = new List<Vector3>(); var n = new List<Vector3>(); var u = new List<Vector2>();
        var groups = new List<int>[19];
        for (int i = 0; i < groups.Length; i++) groups[i] = new List<int>();
        var axisWalls = new List<AxisWallTri>();
        var trimVertices = new List<Vector3>();

        for (int i = 0; i < indices.Length; i += 3)
        {
            Vector3 a = vertices[indices[i]], b = vertices[indices[i + 1]], c = vertices[indices[i + 2]];
            Vector2 uv0 = uv[indices[i]], uv1 = uv[indices[i + 1]], uv2 = uv[indices[i + 2]];
            float uMin = Mathf.Min(uv0.x, Mathf.Min(uv1.x, uv2.x));
            float uMax = Mathf.Max(uv0.x, Mathf.Max(uv1.x, uv2.x));
            float vMin = Mathf.Min(uv0.y, Mathf.Min(uv1.y, uv2.y));
            float vMax = Mathf.Max(uv0.y, Mathf.Max(uv1.y, uv2.y));
            // Attic (Vind) uses its own UV atlas (HouseUpdateVind1_1), NOT Walls trim UV!
            // Treating attic triangles as isTrim painted stray orange triangles above Vind2Door_** (Image 5).
            bool isTrim = surface.File != "attic" && uMin >= 0.745f && uMax <= 1.005f && vMin >= 0.285f && vMax <= 0.360f;
            if (surface.File == "walls" && IsWindowCutoutTriangle(a, b, c))
            {
                if (isTrim) { trimVertices.Add(a); trimVertices.Add(b); trimVertices.Add(c); }
                continue;
            }

            Vector3 normal = Vector3.Cross(b - a, c - a).normalized;
            Vector3 center = (a + b + c) / 3f;
            // Remove the Attic hiding chest box geometry (CoffinVind box: X=4.42..8.50, Y=26.93..28.75, Z=-5.52..-3.35)
            // while keeping the underlying flat floor intact (a clean floor quad is also emitted below)!
            if (surface.File == "attic")
            {
                float tMinX = Mathf.Min(a.x, Mathf.Min(b.x, c.x)), tMaxX = Mathf.Max(a.x, Mathf.Max(b.x, c.x));
                float tMinY = Mathf.Min(a.y, Mathf.Min(b.y, c.y)), tMaxY = Mathf.Max(a.y, Mathf.Max(b.y, c.y));
                float tMinZ = Mathf.Min(a.z, Mathf.Min(b.z, c.z)), tMaxZ = Mathf.Max(a.z, Mathf.Max(b.z, c.z));
                if (tMinX >= 4.35f && tMaxX <= 8.58f && tMaxY >= 27.05f && tMaxY <= 28.85f && tMinZ >= -5.58f && tMaxZ <= -3.30f)
                    continue;
            }
            // Remove doorframe trim AND the 12 fragmented doorway-surround wall triangles around the sealed
            // West-North bedroom -> closet doorway so both faces are emitted as ONE seamless unbroken wall quad!
            // Also skip the 10 hole-riddled East wall triangles of Room Below Main Front Door (X=8.3417, Y=7.42..13.13, Z=-8.27..-2.66)
            // so it is emitted below as ONE single seamless unbroken wall quad with ZERO outline seam (Image 7)!
            if (surface.File == "walls" &&
                Mathf.Abs(center.x - 8.3417f) < 0.06f &&
                normal.x < -0.75f &&
                center.y >= 7.35f && center.y <= 13.20f &&
                center.z >= -8.32f && center.z <= -2.60f)
                continue;
            if (surface.File == "walls" && isTrim &&
                center.x >= -19.85f && center.x <= -16.45f &&
                center.y >= 19.95f && center.y <= 25.75f &&
                center.z >= -1.92f && center.z <= -1.42f)
                continue;
            if (surface.File == "walls" && !isTrim &&
                center.x >= -20.90f && center.x <= -15.45f &&
                center.y >= 20.00f && center.y <= 26.90f &&
                ((Mathf.Abs(center.z + 1.518427f) < 0.01f && normal.z > 0.9f) ||
                 (Mathf.Abs(center.z + 1.817720f) < 0.01f && normal.z < -0.9f)))
                continue;
            // Remove the 11 fragmented East wall triangles around the removed F1_Dining_SE Backdoor
            // so the entire East wall (X=19.5809, Z=-12.7076..-1.8177) is emitted as ONE seamless unbroken wall quad!
            if (surface.File == "walls" && !isTrim &&
                center.y >= 13.20f && center.y <= 20.10f &&
                center.z >= -12.75f && center.z <= -1.80f &&
                Mathf.Abs(center.x - 19.5809f) < 0.02f && normal.x < -0.9f)
                continue;
            // Remove downward-facing Cellar pillar/wall bottom caps poking through the Garage ceiling (Y=7.41, Image 7)
            if (surface.File == "walls" && normal.y < -0.7f && center.y < 7.48f &&
                center.x > 1.0f && center.x < 6.0f && center.z > -6.0f && center.z < 7.0f)
                continue;
            // Clamp any Cellar wall bottom edges above the Garage ceiling (Y=7.41..7.48 -> 7.50) so nothing pokes down into Garage!
            if (surface.File == "walls" &&
                center.x > -6.0f && center.x < 9.0f && center.z > -7.0f && center.z < 7.0f)
            {
                if (a.y >= 7.35f && a.y < 7.50f) a.y = 7.50f;
                if (b.y >= 7.35f && b.y < 7.50f) b.y = 7.50f;
                if (c.y >= 7.35f && c.y < 7.50f) c.y = 7.50f;
            }

            // Remove the TV Room Spider Mom floor hatch rim wall triangles (X=-17.17..-15.77, Y=13.10..13.32, Z=-7.87..-6.47)
            // so the hole is cleanly filled flush with continuous wooden HallFloor below!
            if (surface.File == "floor" && Mathf.Abs(normal.y) < 0.25f &&
                center.x >= -17.20f && center.x <= -15.74f &&
                center.y >= 13.06f && center.y <= 13.36f &&
                center.z >= -7.90f && center.z <= -6.44f)
                continue;

            bool floor = normal.y > .7f;
            bool ceil = normal.y < -.7f;
            bool wall = Mathf.Abs(normal.y) < .25f;

            // Entire Secret Wing (Del2Cellar Y>=12.15, Z<=-12.65 + Golv1 //FIXAD + OldHouseWalls) -> Crazy Mita's Concrete Basement!
            if (IsCrazyBasementZone(surface, center))
            {
                float triMinY = Mathf.Min(a.y, Mathf.Min(b.y, c.y));
                float triMaxY = Mathf.Max(a.y, Mathf.Max(b.y, c.y));
                float triHeight = triMaxY - triMinY;
                float triSpanX = Mathf.Max(a.x, Mathf.Max(b.x, c.x)) - Mathf.Min(a.x, Mathf.Min(b.x, c.x));
                float triSpanZ = Mathf.Max(a.z, Mathf.Max(b.z, c.z)) - Mathf.Min(a.z, Mathf.Min(b.z, c.z));

                // Remove leftover SecretDoor pocket rim strips at X = -1.84 between NW Nook & NE Pillow/Cage corridor
                // (ti=1602..1611 ceiling step beam & North wall protruding lip, plus ti=1826/1828 South lip).
                if (surface.File == "cellar" &&
                    center.y >= 17.25f && center.y <= 22.25f &&
                    center.z >= -18.02f && center.z <= -14.85f &&
                    ((Mathf.Abs(center.x + 1.840f) < 0.015f && Mathf.Abs(normal.x) > 0.7f) ||
                     (center.x >= -1.85f && center.x <= -1.73f && Mathf.Abs(center.z + 17.987f) < 0.015f && normal.z < -0.7f)))
                    continue;

                // Strictly separate true wooden stair steps/risers/railings from concrete room & stairwell walls!
                bool isSouthRoomWall = surface.File == "cellar" && wall && Mathf.Abs(center.z + 26.84f) < 0.007f;
                bool isUpperStairStep =
                    surface.File == "cellar" &&
                    center.z >= -24.20f && center.z <= -21.48f &&
                    center.x >= -17.85f && center.x <= -8.50f &&
                    center.y >= 17.35f && center.y <= 20.15f &&
                    !(wall && (Mathf.Abs(normal.z) > 0.5f || triHeight > 0.45f));
                bool isMidStairOrRail =
                    surface.File == "cellar" && !isSouthRoomWall &&
                    center.z >= -26.88f && center.z <= -24.90f &&
                    center.x >= -2.60f && center.x <= 4.30f &&
                    center.y >= 12.35f && center.y <= 19.35f &&
                    (center.y <= 17.425f || (triSpanX < 0.30f || triSpanZ < 0.30f || triHeight < 0.35f));
                float triMinX = Mathf.Min(a.x, Mathf.Min(b.x, c.x));
                float triMaxX = Mathf.Max(a.x, Mathf.Max(b.x, c.x));
                float triMinZ = Mathf.Min(a.z, Mathf.Min(b.z, c.z));
                float triMaxZ = Mathf.Max(a.z, Mathf.Max(b.z, c.z));
                bool isCrowCage =
                    surface.File == "oldwalls" &&
                    triMinX >= 7.45f && triMaxX <= 8.65f &&
                    triMinZ >= -40.60f && triMaxZ <= -39.40f &&
                    triMinY >= 14.95f && triMaxY <= 16.75f;
                // Image 5: Strictly match ONLY the 2 stacked wooden crate boxes under Crow Cage (ALL 3 verts inside
                // [7.22..8.83] x [12.37..15.03] x [-40.79..-39.20] and small box spans <= 1.70u so room walls/floors NEVER bleed!)
                bool isCrowCageCrates =
                    surface.File == "oldwalls" && !isCrowCage &&
                    triMinX >= 7.22f && triMaxX <= 8.83f &&
                    triMinZ >= -40.79f && triMaxZ <= -39.20f &&
                    triMinY >= 12.37f && triMaxY <= 15.03f &&
                    triSpanX <= 1.70f && triSpanZ <= 1.70f && triHeight <= 1.45f;
                // Restore OldHouseWalls stairs (Crow Room -> lower old basement) to normal BasementStairs (bGroup=17)
                bool isOldHouseStairOrRail =
                    surface.File == "oldwalls" && (
                        (center.z >= -31.30f && center.z <= -28.65f && center.x >= -5.35f && center.x <= 2.25f && center.y >= 7.05f && center.y <= 14.10f &&
                         !(floor && center.y < 7.50f) &&
                         !(wall && Mathf.Abs(normal.z) > 0.7f && Mathf.Abs(center.z + 28.73f) < 0.10f && triHeight > 0.45f) &&
                         !(wall && triHeight > 1.85f)) ||
                        (center.y >= 18.28f && center.y <= 18.72f && triHeight <= 0.45f && center.x > -10.50f && center.x < 8.10f && center.z >= -38.0f && center.z <= -31.8f));
                // Image 6: Lower basement stairs next to tunnel from Room Below Main Front Door (Del2Cellar Y < 12.38, Z <= -17.40)
                // -> convert steps, risers & sloped side stringer to concrete wall texture (bGroup=14, BasemenWall Test 4)!
                bool isLowerCellarConcreteStair =
                    surface.File == "cellar" && center.y < 12.38f && center.z <= -17.40f &&
                    !(floor && center.y < 7.50f) &&
                    ((floor && center.y > 7.55f) ||
                     (wall && triHeight < 0.65f) ||
                     (Mathf.Abs(normal.y) >= 0.25f && Mathf.Abs(normal.y) <= 0.70f));
                bool isStairOrRail = isUpperStairStep || isMidStairOrRail || isOldHouseStairOrRail;

                int bGroup;
                if (isCrowCage) bGroup = 0; // Image 5: Original Granny Crow Cage texture (dynamically lit!)
                else if (isCrowCageCrates) bGroup = 18; // Image 5: 2 wooden crates under Crow Cage -> warm OldWood2 crate wood!
                else if (isLowerCellarConcreteStair) bGroup = 14; // Image 6: Lower cellar stairs next to crawl-hole -> concrete wall texture!
                else if (isStairOrRail) bGroup = 17;
                else if (floor || normal.y > 0.25f) bGroup = 15;
                else if (ceil || normal.y < -0.25f) bGroup = 16;
                else bGroup = 14;

                // Eliminate floor Z-fighting where Del2Cellar has duplicate floor triangles coplanar with oldfloor (Golv1 //FIXAD)!
                // Do NOT offset the NE cage corridor floor (ti=1592..1593: X > -1.90, Z > -18.00) because oldfloor does NOT cover it!
                float floorYOffset = 0f;
                if (surface.File == "cellar" && bGroup == 15)
                {
                    bool isNeCageCorridorFloor = Mathf.Abs(center.y - 17.384f) < 0.03f && center.x > -1.90f && center.z > -18.00f && center.z < -14.85f;
                    if (!isNeCageCorridorFloor &&
                        ((Mathf.Abs(center.y - 17.40f) < 0.10f && center.x >= -8.30f && center.z <= -14.85f) ||
                         (Mathf.Abs(center.y - 12.40f) < 0.10f && center.x >= -8.30f) ||
                         (Mathf.Abs(center.y - 20.07f) < 0.08f && center.x <= -12.95f && center.z >= -21.60f)))
                        floorYOffset = -0.08f;
                }

                // Consistent per-room vertical UV origin so wall quads NEVER split across a height threshold!
                float bYFloor;
                if (surface.File == "oldwalls")
                    bYFloor = center.y < 12.25f ? 7.40f : 12.38f;
                else if (center.y < 12.15f)
                    bYFloor = 7.40f;
                else if (center.x < -12.80f)
                    bYFloor = 20.07f;
                else if (center.y >= 17.30f)
                    bYFloor = 17.40f;
                else
                    bYFloor = 12.40f;

                bool isPillowCorridorCeil =
                    surface.File == "cellar" && bGroup == 16 &&
                    center.x >= -6.10f && center.x <= 3.75f &&
                    center.y >= 22.02f && center.y <= 22.26f &&
                    center.z >= -18.02f && center.z <= -14.92f;
                bool isPillowCorridorNorthWall =
                    surface.File == "cellar" && bGroup == 14 && normal.z < -0.7f &&
                    center.x >= -6.10f && center.x <= 3.75f &&
                    center.y >= 17.30f && center.y <= 22.26f &&
                    Mathf.Abs(center.z + 14.963f) < 0.03f;

                for (int j = 0; j < 3; j++)
                {
                    int index = indices[i + j];
                    Vector3 position = vertices[index];
                    Vector3 vNorm = normals[index];
                    if (floorYOffset != 0f) position.y += floorYOffset;
                    // Seamlessly unify NW Secret Nook & NE Pillow/Cage Corridor ceiling (flat Y=22.126, normal=down)
                    // and North wall (coplanar Z=-14.960, normal=back, top Y=22.126) across the old SecretDoor X=-1.84 seam.
                    if (isPillowCorridorCeil)
                    {
                        position.y = 22.126f;
                        if (Mathf.Abs(position.x + 1.840f) < 0.02f) position.x = -1.840f;
                        if (Mathf.Abs(position.z + 14.963f) < 0.03f) position.z = -14.955f;
                        if (Mathf.Abs(position.z + 17.984f) < 0.03f) position.z = -18.01f;
                        vNorm = Vector3.down;
                    }
                    else if (isPillowCorridorNorthWall)
                    {
                        position.z = -14.960f;
                        if (Mathf.Abs(position.x + 1.840f) < 0.02f) position.x = -1.840f;
                        if (position.y >= 22.04f && position.y <= 22.26f) position.y = 22.135f;
                        vNorm = Vector3.back;
                    }
                    // Seamlessly join NW Secret Nook floor (oldfloor ti=180..181) & NE Cage Corridor floor (cellar ti=1592..1593)
                    // at exact main-hall Y=17.425 and tuck all outer edges 4cm into the surrounding concrete walls (ZERO floor/wall cracks!).
                    if (bGroup == 15 &&
                        position.y >= 17.34f && position.y <= 17.44f &&
                        position.z >= -18.02f && position.z <= -14.92f)
                    {
                        if (surface.File == "oldfloor" && position.x >= -6.15f && position.x <= -1.75f)
                        {
                            position.y = 17.425f;
                            if (Mathf.Abs(position.z + 17.987f) < 0.03f) position.z = -18.06f;
                            if (Mathf.Abs(position.z + 14.960f) < 0.03f) position.z = -14.90f;
                            if (Mathf.Abs(position.x + 6.055f) < 0.03f) position.x = -6.10f;
                            if (Mathf.Abs(position.x + 1.840f) < 0.03f) position.x = -1.82f;
                        }
                        else if (surface.File == "cellar" && floorYOffset == 0f && position.x >= -1.90f && position.x <= 3.80f)
                        {
                            position.y = 17.425f;
                            if (Mathf.Abs(position.z + 17.981f) < 0.03f) position.z = -18.06f;
                            if (Mathf.Abs(position.z + 14.967f) < 0.03f) position.z = -14.90f;
                            if (Mathf.Abs(position.x + 1.839f) < 0.03f) position.x = -1.86f;
                            if (Mathf.Abs(position.x - 3.703f) < 0.03f) position.x = 3.76f;
                        }
                    }
                    groups[bGroup].Add(v.Count); v.Add(position); n.Add(vNorm);
                    if (bGroup == 0)
                    {
                        u.Add(uv[index]); // Original Granny UV for Crow Cage!
                    }
                    else if (bGroup == 18)
                    {
                        // Clean per-face planar UV for the 2 wooden crates under Crow Cage (matching WoodenBox warm crate wood)
                        if (Mathf.Abs(normal.y) > 0.5f)
                            u.Add(new Vector2((position.x - 7.26f) / 1.54f, (position.z + 40.76f) / 1.52f));
                        else if (Mathf.Abs(normal.x) > 0.5f)
                            u.Add(new Vector2((position.z + 40.76f) / 1.52f, (position.y - 12.39f) / 1.32f));
                        else
                            u.Add(new Vector2((position.x - 7.26f) / 1.54f, (position.y - 12.39f) / 1.32f));
                    }
                    else if (bGroup == 14)
                    {
                        float horiz = Mathf.Abs(normal.x) > .5f ? position.z : position.x;
                        u.Add(new Vector2(horiz / 5.0f, (position.y - bYFloor) / 5.0f));
                    }
                    else if (bGroup == 15 || bGroup == 16)
                    {
                        u.Add(new Vector2(position.x, position.z) / 3.8f);
                    }
                    else
                    {
                        u.Add(new Vector2((position.x + position.z) / 3.5f, position.y / 3.5f));
                    }
                }
                continue;
            }

            int group;
            if (isTrim)
            {
                group = 10;
                trimVertices.Add(a); trimVertices.Add(b); trimVertices.Add(c);
            }
            else if (floor)
            {
                EmitFloorTriangles(a, b, c, normals[indices[i]], normals[indices[i + 1]], normals[indices[i + 2]], v, n, u, groups);
                continue;
            }
            else if (wall)
            {
                // Attic walls (Y >= 26.5) ALWAYS use uniform RoomWall Mila (group 5) so Floor 2 Bathroom/Bedroom
                // tiles NEVER bleed onto corner triangles in the Attic (Image 4 stairs corner fix)!
                if (surface.File == "attic" || center.y >= 26.5f) group = 5;
                else if (IsBedroomInteriorWall(center, normal)) group = 2;
                else if (IsKitchenInteriorWall(center, normal)) group = 3;
                else if (IsBathroomInteriorWall(center, normal)) group = 4;
                else group = 5;
                if (Mathf.Abs(normal.y) < 0.15f && (Mathf.Abs(normal.x) > 0.9f || Mathf.Abs(normal.z) > 0.9f))
                {
                    float hSpan = Mathf.Max(
                        Mathf.Max(a.x, Mathf.Max(b.x, c.x)) - Mathf.Min(a.x, Mathf.Min(b.x, c.x)),
                        Mathf.Max(a.z, Mathf.Max(b.z, c.z)) - Mathf.Min(a.z, Mathf.Min(b.z, c.z)));
                    if (hSpan > 0.08f) axisWalls.Add(new AxisWallTri { A = a, B = b, C = c, N = normal, Wide = hSpan > 0.55f });
                }
            }
            else if (ceil)
            {
                EmitCeilingTriangles(a, b, c, normals[indices[i]], normals[indices[i + 1]], normals[indices[i + 2]], v, n, u, groups);
                continue;
            }
            else group = 0;

            float yFloor = center.y < 13.0f ? 7.42f : center.y < 19.95f ? 13.27f : center.y < 26.75f ? 20.10f : 26.90f;
            if (group == 2)
            {
                EmitBedroomWallTriangles(a, b, c, normals[indices[i]], normals[indices[i + 1]], normals[indices[i + 2]], normal, yFloor, v, n, u, groups);
                continue;
            }
            for (int j = 0; j < 3; j++)
            {
                int index = indices[i + j];
                Vector3 position = vertices[index];
                if (surface.File == "walls" && position.y >= 7.35f && position.y < 7.50f &&
                    position.x > -6.0f && position.x < 9.0f && position.z > -7.0f && position.z < 7.0f)
                    position.y = 7.50f;
                groups[group].Add(v.Count); v.Add(position); n.Add(normals[index]);
                if (group == 0) u.Add(uv[index]);
                else if (group >= 2 && group <= 5)
                {
                    float horiz = Mathf.Abs(normal.x) > .5f ? position.z : position.x;
                    u.Add(new Vector2(horiz / 5.5f, (position.y - yFloor) / 6.7f));
                }
                else if (group == 6 || group == 7) u.Add(new Vector2(position.x, position.z) / 3.5f);
                else if (group == 8) u.Add(new Vector2(position.x, position.z) / 2.5f);
                else if (group == 9) u.Add(new Vector2(position.x, position.z) / 4.0f);
                else u.Add(new Vector2((uv[index].x - 0.75f) * 4.0f, 0.76f + Mathf.Clamp01((uv[index].y - 0.29f) / 0.06f) * 0.09f));
            }
        }

        // Emit ONE single seamless unbroken North & South wall quad spanning the entire West-North bedroom -> closet
        // partition (zero internal edges or T-junctions, continuous wallpaper + wainscoting + baseboard + crown molding!).
        if (surface.File == "walls")
        {
            const float y0 = 20.078526f, y1 = 26.816338f, yFl = 20.10f;
            // North face (inside West-North bedroom, facing +Z at exact z = -1.518427)
            Vector3 nf = Vector3.forward;
            Vector3 n00 = new Vector3(-20.791891f, y0, -1.518427f), n01 = new Vector3(-20.791891f, y1, -1.518427f);
            Vector3 n11 = new Vector3(-16.038820f, y1, -1.518427f), n10 = new Vector3(-16.038820f, y0, -1.518427f);
            EmitBedroomWallTriangles(n00, n10, n11, nf, nf, nf, nf, yFl, v, n, u, groups);
            EmitBedroomWallTriangles(n00, n11, n01, nf, nf, nf, nf, yFl, v, n, u, groups);
            axisWalls.Add(new AxisWallTri { A = n00, B = n10, C = n11, N = nf, Wide = true });
            axisWalls.Add(new AxisWallTri { A = n00, B = n11, C = n01, N = nf, Wide = true });
            // South face (inside closet room, facing -Z at exact z = -1.817720)
            Vector3 sf = Vector3.back;
            Vector3 s00 = new Vector3(-15.483692f, y0, -1.817720f), s01 = new Vector3(-15.483692f, y1, -1.817720f);
            Vector3 s11 = new Vector3(-20.871437f, y1, -1.817720f), s10 = new Vector3(-20.871437f, y0, -1.817720f);
            EmitBedroomWallTriangles(s00, s10, s11, sf, sf, sf, sf, yFl, v, n, u, groups);
            EmitBedroomWallTriangles(s00, s11, s01, sf, sf, sf, sf, yFl, v, n, u, groups);
            axisWalls.Add(new AxisWallTri { A = s00, B = s10, C = s11, N = sf, Wide = true });
            axisWalls.Add(new AxisWallTri { A = s00, B = s11, C = s01, N = sf, Wide = true });

            // Emit ONE single seamless unbroken East interior wall quad sealing the removed F1_Dining_SE Backdoor
            // (X=19.5809, Y=13.265..20.002, Z=-12.7076..-1.8177, RoomWall Mila group=5 + continuous baseboard/crown!).
            const float bx = 19.5809f, by0 = 13.265f, by1 = 20.002f, bz0 = -12.7076f, bz1 = -1.8177f, byFl = 13.27f;
            Vector3 ef = Vector3.left;
            Vector3 e00 = new Vector3(bx, by0, bz0), e10 = new Vector3(bx, by0, bz1);
            Vector3 e11 = new Vector3(bx, by1, bz1), e01 = new Vector3(bx, by1, bz0);
            Vector2 eu00 = new Vector2(bz0 / 5.5f, (by0 - byFl) / 6.7f);
            Vector2 eu10 = new Vector2(bz1 / 5.5f, (by0 - byFl) / 6.7f);
            Vector2 eu11 = new Vector2(bz1 / 5.5f, (by1 - byFl) / 6.7f);
            Vector2 eu01 = new Vector2(bz0 / 5.5f, (by1 - byFl) / 6.7f);
            EmitQuad(v, n, u, groups[5], e00, e10, e11, e01, ef, eu00, eu10, eu11, eu01);
            axisWalls.Add(new AxisWallTri { A = e00, B = e10, C = e11, N = ef, Wide = true });
            axisWalls.Add(new AxisWallTri { A = e00, B = e11, C = e01, N = ef, Wide = true });
            // Exterior backing quad over the old Backdoor cutout (X=19.65, facing +X) so no light/gap leaks from outside
            const float ox = 19.65f, oz0 = -9.00f, oz1 = -5.50f, oy1 = 18.65f;
            EmitQuad(v, n, u, groups[5],
                new Vector3(ox, by0, oz1), new Vector3(ox, by0, oz0),
                new Vector3(ox, oy1, oz0), new Vector3(ox, oy1, oz1),
                Vector3.right,
                new Vector2(oz1 / 5.5f, (by0 - byFl) / 6.7f), new Vector2(oz0 / 5.5f, (by0 - byFl) / 6.7f),
                new Vector2(oz0 / 5.5f, (oy1 - byFl) / 6.7f), new Vector2(oz1 / 5.5f, (oy1 - byFl) / 6.7f));

            // Image 7: Emit ONE single seamless unbroken East interior wall quad spanning the ENTIRE Room Below Main Front Door
            // East wall segment (X = 8.3417, Y = 7.4258..13.1251, Z = -8.2740..-2.6565) with RoomWall Mila (group 5) + continuous baseboard!
            const float cx = 8.3417f, cy0 = 7.4258f, cy1 = 13.1251f, cz0 = -8.2740f, cz1 = -2.6565f, cyFl = 7.42f;
            Vector3 cf = Vector3.left;
            Vector3 c00 = new Vector3(cx, cy0, cz0), c10 = new Vector3(cx, cy0, cz1);
            Vector3 c11 = new Vector3(cx, cy1, cz1), c01 = new Vector3(cx, cy1, cz0);
            Vector2 cu00 = new Vector2(cz0 / 5.5f, (cy0 - cyFl) / 6.7f);
            Vector2 cu10 = new Vector2(cz1 / 5.5f, (cy0 - cyFl) / 6.7f);
            Vector2 cu11 = new Vector2(cz1 / 5.5f, (cy1 - cyFl) / 6.7f);
            Vector2 cu01 = new Vector2(cz0 / 5.5f, (cy1 - cyFl) / 6.7f);
            EmitQuad(v, n, u, groups[5], c00, c10, c11, c01, cf, cu00, cu10, cu11, cu01);
            axisWalls.Add(new AxisWallTri { A = c00, B = c10, C = c11, N = cf, Wide = true });
            axisWalls.Add(new AxisWallTri { A = c00, B = c11, C = c01, N = cf, Wide = true });
            const float cox = 8.5012f;
            EmitQuad(v, n, u, groups[5],
                new Vector3(cox, 7.42f, -4.10f), new Vector3(cox, 7.42f, -5.80f),
                new Vector3(cox, 9.72f, -5.80f), new Vector3(cox, 9.72f, -4.10f),
                Vector3.right, cu10, cu00, cu01, cu11);
        }

        // Emit seamless flush HallFloor (groups[12]!) patch covering the removed TV Room Spider Mom floor hatch (X=-17.17..-15.77, Z=-7.87..-6.47)!
        if (surface.File == "floor")
        {
            const float fy = 13.320f;
            Vector3 f00 = new Vector3(-17.20f, fy, -7.90f);
            Vector3 f10 = new Vector3(-15.74f, fy, -7.90f);
            Vector3 f11 = new Vector3(-15.74f, fy, -6.44f);
            Vector3 f01 = new Vector3(-17.20f, fy, -6.44f);
            EmitQuad(v, n, u, groups[12], f00, f01, f11, f10, Vector3.up,
                new Vector2(f00.x, f00.z) / 2.5f, new Vector2(f01.x, f01.z) / 2.5f,
                new Vector2(f11.x, f11.z) / 2.5f, new Vector2(f10.x, f10.z) / 2.5f);
        }

        // Emit flat HallFloor (groups[12]!) patch under the removed Attic hiding chest (CoffinVind) so no floor gap ever appears!
        if (surface.File == "attic")
        {
            const float fy = 26.925f;
            Vector3 f00 = new Vector3(4.38f, fy, -5.56f);
            Vector3 f10 = new Vector3(8.54f, fy, -5.56f);
            Vector3 f11 = new Vector3(8.54f, fy, -3.32f);
            Vector3 f01 = new Vector3(4.38f, fy, -3.32f);
            EmitQuad(v, n, u, groups[12], f00, f01, f11, f10, Vector3.up,
                new Vector2(f00.x, f00.z) / 2.5f, new Vector2(f01.x, f01.z) / 2.5f,
                new Vector2(f11.x, f11.z) / 2.5f, new Vector2(f10.x, f10.z) / 2.5f);
        }

        if (surface.File == "walls")
            GenerateWoodTrim(axisWalls, trimVertices, v, n, u, groups[10], groups[13], true);

        var mesh = new Mesh { name = "MiSide remapped " + surface.File, indexFormat = IndexFormat.UInt32, hideFlags = HideFlags.HideAndDontSave };
        mesh.vertices = v.ToArray(); mesh.normals = n.ToArray(); mesh.uv = u.ToArray(); mesh.subMeshCount = groups.Length;
        for (int i = 0; i < groups.Length; i++) mesh.SetTriangles(groups[i].ToArray(), i);
        mesh.RecalculateBounds();
        CachedSurfaceMeshes[surface.File] = mesh;
        var go = new GameObject("MiSide_Surface_" + surface.File) { layer = original.gameObject.layer };
        // Preserve original floor tag ("golv") so dropped items on Attic & replaced floors trigger native drop sound & Citlali alerts!
        try { if (!string.IsNullOrEmpty(original.gameObject.tag)) go.tag = original.gameObject.tag; } catch { }
        go.AddComponent<MeshFilter>().sharedMesh = mesh;
        var renderer = go.AddComponent<MeshRenderer>();
        renderer.sharedMaterials = BuildSurfaceMaterials(original.sharedMaterial, surface.File);
        renderer.shadowCastingMode = original.shadowCastingMode; renderer.receiveShadows = original.receiveShadows;
        original.enabled = false;
        // Image 1: Strip the removed Attic hiding chest (CoffinVind) from Vind's physics MeshCollider too so zero
        // invisible chest hitbox remains near the door to the Attic Special Room!
        if (surface.File == "attic")
        {
            var origCol = original.GetComponent<MeshCollider>();
            if (origCol != null) origCol.enabled = false;
            var cleanAtticCol = go.AddComponent<MeshCollider>();
            cleanAtticCol.sharedMesh = mesh;
        }
        Replacements.Add(new Replacement { Original = original, Object = go, Mesh = null });
        int floorTris = (groups[1].Count + groups[11].Count + groups[12].Count) / 3;
        int wallTris = (groups[2].Count + groups[3].Count + groups[4].Count + groups[5].Count) / 3;
        int ceilTris = (groups[6].Count + groups[7].Count + groups[8].Count + groups[9].Count) / 3;
        Log?.Invoke("Replaced & cached surface " + surface.File + " floors=" + floorTris + " walls=" + wallTris + " ceilings=" + ceilTris + " woodTrim=" + groups[10].Count / 3);
    }

    private static Mesh windowSunbeamMesh;
    private static Texture2D windowSunbeamTex;
    private static Material windowSunbeamMat;

    private static Texture2D EnsureWindowSunbeamTexture()
    {
        if (windowSunbeamTex != null) return windowSunbeamTex;
        const int W = 128, H = 128;
        var tex = new Texture2D(W, H, TextureFormat.RGBA32, false)
        {
            name = "MiSide_WindowSunbeamTex",
            wrapMode = TextureWrapMode.Clamp,
            filterMode = FilterMode.Bilinear,
            hideFlags = HideFlags.HideAndDontSave
        };
        var px = new Color32[W * H];
        for (int y = 0; y < H; y++)
        {
            // v=0 at window glass (brightest), v=1 at far room tip (fades smoothly to 0)
            float v = (float)y / (H - 1);
            float nearFade = Mathf.SmoothStep(0f, 1f, Mathf.Clamp01(v / 0.08f));
            float farFade = Mathf.Pow(1f - v, 1.85f);
            float along = nearFade * farFade;
            for (int x = 0; x < W; x++)
            {
                float u = (float)x / (W - 1);
                // Soft edge feathering + gentle 3-pane mullion ray bands (like Cappie's room window shafts!)
                float edge = Mathf.Sin(u * Mathf.PI);
                edge = Mathf.Pow(Mathf.Max(0f, edge), 0.75f);
                float rays = 0.72f + 0.28f * Mathf.Pow(0.5f + 0.5f * Mathf.Cos((u - 0.5f) * Mathf.PI * 6.0f), 1.6f);
                float a = Mathf.Clamp01(along * edge * rays);
                // Warm golden-peach sunlight color in RGB with smooth linear alpha (works cleanly for both SrcAlpha+One Additive & AlphaBlend!)
                byte ca = (byte)Mathf.RoundToInt(255f * a);
                px[y * W + x] = new Color32(255, 234, 192, ca);
            }
        }
        tex.SetPixels32(px);
        tex.Apply(false, false);
        windowSunbeamTex = tex;
        return tex;
    }

    private static Material EnsureWindowSunbeamMaterial()
    {
        if (windowSunbeamMat != null) return windowSunbeamMat;
        var tex = EnsureWindowSunbeamTexture();
        // Use non-HDR Sprites/Default alpha-blend so MiSide's HDR Bloom NEVER explodes window shafts into white glare!
        Shader sh = Shader.Find("Sprites/Default") ??
                    Shader.Find("UI/Default") ??
                    Shader.Find("Legacy Shaders/Particles/Alpha Blended");
        var mat = new Material(sh)
        {
            name = "MiSide_WindowSunbeam_Mat",
            hideFlags = HideFlags.HideAndDontSave
        };
        if (mat.HasProperty("_MainTex")) { mat.SetTexture("_MainTex", tex); mat.SetTextureScale("_MainTex", Vector2.one); mat.SetTextureOffset("_MainTex", Vector2.zero); }
        if (mat.HasProperty("_Color")) mat.SetColor("_Color", new Color(1.0f, 0.88f, 0.66f, 0.34f));
        if (mat.HasProperty("_ZWrite")) mat.SetFloat("_ZWrite", 0f);
        if (mat.HasProperty("_Cull")) mat.SetFloat("_Cull", 0f);
        mat.renderQueue = 3050;
        windowSunbeamMat = mat;
        return mat;
    }

    private static Mesh EnsureWindowSunbeamMesh()
    {
        if (windowSunbeamMesh != null) return windowSunbeamMesh;
        // Unit window volumetric sunbeam shaft extending along local +Z (inward from glass) and slanting downward.
        // Scaled per window via localScale = (winWidth, winHeight, 1f).
        var verts = new List<Vector3>();
        var uvs = new List<Vector2>();
        var cols = new List<Color32>();
        var tris = new List<int>();

        void AddDoubleQuad(Vector3 a0, Vector3 b0, Vector3 b1, Vector3 a1, byte nearAlpha)
        {
            int idx = verts.Count;
            var cNear = new Color32(255, 228, 178, nearAlpha);
            var cFar = new Color32(255, 206, 144, 0);
            verts.Add(a0); uvs.Add(new Vector2(0f, 0f)); cols.Add(cNear);
            verts.Add(b0); uvs.Add(new Vector2(1f, 0f)); cols.Add(cNear);
            verts.Add(b1); uvs.Add(new Vector2(1f, 1f)); cols.Add(cFar);
            verts.Add(a1); uvs.Add(new Vector2(0f, 1f)); cols.Add(cFar);
            // Front & back winding so visible from all angles regardless of shader Cull
            tris.Add(idx); tris.Add(idx + 1); tris.Add(idx + 2);
            tris.Add(idx); tris.Add(idx + 2); tris.Add(idx + 3);
            tris.Add(idx); tris.Add(idx + 2); tris.Add(idx + 1);
            tris.Add(idx); tris.Add(idx + 3); tris.Add(idx + 2);
        }

        const float z0 = 0.14f;
        const float z1 = 4.65f;
        const float dropY = -0.72f;
        const float expX = 1.18f;
        const float expY = 1.14f;

        // 1) Outer soft volumetric frustum (top, bottom, left, right)
        Vector3 nTL = new Vector3(-0.48f,  0.48f, z0);
        Vector3 nTR = new Vector3( 0.48f,  0.48f, z0);
        Vector3 nBL = new Vector3(-0.48f, -0.48f, z0);
        Vector3 nBR = new Vector3( 0.48f, -0.48f, z0);
        Vector3 fTL = new Vector3(-0.48f * expX,  0.48f * expY + dropY, z1);
        Vector3 fTR = new Vector3( 0.48f * expX,  0.48f * expY + dropY, z1);
        Vector3 fBL = new Vector3(-0.48f * expX, -0.48f * expY + dropY, z1);
        Vector3 fBR = new Vector3( 0.48f * expX, -0.48f * expY + dropY, z1);

        AddDoubleQuad(nTL, nTR, fTR, fTL, 44);
        AddDoubleQuad(nBL, nBR, fBR, fBL, 34);
        AddDoubleQuad(nBL, nTL, fTL, fBL, 46);
        AddDoubleQuad(nBR, nTR, fTR, fBR, 46);

        // 2) Internal layered slanted sun-shaft sheets (soft Cappie-room diagonal window rays, zero glare)
        float[] hYs = { -0.22f, 0.04f, 0.26f };
        for (int i = 0; i < hYs.Length; i++)
        {
            float y = hYs[i];
            AddDoubleQuad(
                new Vector3(-0.46f, y, z0),
                new Vector3( 0.46f, y, z0),
                new Vector3( 0.46f * expX, y * expY + dropY, z1),
                new Vector3(-0.46f * expX, y * expY + dropY, z1),
                52);
        }
        float[] vXs = { -0.22f, 0.0f, 0.22f };
        for (int i = 0; i < vXs.Length; i++)
        {
            float x = vXs[i];
            AddDoubleQuad(
                new Vector3(x, -0.45f, z0),
                new Vector3(x,  0.45f, z0),
                new Vector3(x * expX,  0.45f * expY + dropY, z1),
                new Vector3(x * expX, -0.45f * expY + dropY, z1),
                48);
        }

        var mesh = new Mesh { name = "MiSide_WindowSunbeam_Mesh", hideFlags = HideFlags.HideAndDontSave };
        mesh.vertices = verts.ToArray();
        mesh.uv = uvs.ToArray();
        mesh.colors32 = cols.ToArray();
        mesh.triangles = tris.ToArray();
        mesh.RecalculateNormals();
        mesh.RecalculateBounds();
        windowSunbeamMesh = mesh;
        return mesh;
    }

    private static void AttachWindowSunEffects(GameObject winGo, float beamW, float beamH, float spotIntensity = 0.85f, float spotRange = 17.5f)
    {
        if (winGo == null) return;
        string sceneName = SceneManager.GetActiveScene().name;
        bool isMenu = string.Equals(sceneName, "Menu", StringComparison.OrdinalIgnoreCase);
        bool isYandere = !isMenu && PlayerPrefs.GetInt("DiffData", 0) == 3;
        // Yandere mode removes ALL sunlight & window sunbeam glare completely!
        if (isYandere) return;

        // 1) Soft volumetric Cappie-style slanted golden sunbeam light shaft inside the window frame
        var beamGo = new GameObject("MiSide_WindowSunbeam_LightBeam");
        beamGo.transform.SetParent(winGo.transform, false);
        beamGo.transform.localPosition = Vector3.zero;
        beamGo.transform.localRotation = Quaternion.identity;
        beamGo.transform.localScale = new Vector3(beamW, beamH, 1f);
        beamGo.AddComponent<MeshFilter>().sharedMesh = EnsureWindowSunbeamMesh();
        var bmr = beamGo.AddComponent<MeshRenderer>();
        bmr.sharedMaterial = EnsureWindowSunbeamMaterial();
        bmr.shadowCastingMode = ShadowCastingMode.Off;
        bmr.receiveShadows = false;

        // 2) Gentle shadowless inward window sunlight (Spot Light strictly inside the window aiming into ONLY this room,
        //    zero Forward shadow-light popping when turning the camera; scaled by 0.241x in Main Menu!)
        var lightGo = new GameObject("MiSide_WindowSunSpot");
        lightGo.transform.SetParent(winGo.transform, false);
        lightGo.transform.localPosition = new Vector3(0f, 0.35f, 0.45f);
        lightGo.transform.localRotation = Quaternion.Euler(28f, 0f, 0f);
        var lt = lightGo.AddComponent<Light>();
        lt.type = LightType.Spot;
        lt.color = new Color(1.0f, 0.82f, 0.56f, 1.0f);
        lt.intensity = spotIntensity * 0.46f;
        lt.range = Mathf.Min(spotRange, 13.0f) * (isMenu ? 0.241f : 1.0f);
        lt.spotAngle = 92f;
        lt.innerSpotAngle = 42f;
        lt.shadows = LightShadows.None;
        lt.renderMode = LightRenderMode.ForcePixel;
        lt.cullingMask = -1;
    }

    private static void CreateKitchenWindow()
    {
        if (windowMesh == null)
        {
            using (var reader = new BinaryReader(File.OpenRead(Path.Combine(Paths.PluginPath, "CitlaliMod", "miside-kitchen-window.bin"))))
            {
                if (System.Text.Encoding.ASCII.GetString(reader.ReadBytes(8)) != "MIWIN003") throw new InvalidDataException("Native kitchen window mesh payload");
                windowMesh = ReadBinMesh(reader, "MiSide native kitchen sink window+blinds+sill");
            }
        }
        window = new GameObject("MiSide_KitchenWindow");
        window.transform.position = new Vector3(19.631f, 17.2085f, 5.773f);
        window.transform.rotation = Quaternion.LookRotation(new Vector3(-1f, 0f, 0f), Vector3.up);
        window.AddComponent<MeshFilter>().sharedMesh = windowMesh;
        var renderer = window.AddComponent<MeshRenderer>();
        renderer.sharedMaterials = new[] {
            Materials["KitchenWindows"],
            Materials["KitchenWindows Glass"],
            Materials["ColorEmission Street"],
            Materials["KitchenCurtainsAndCarpet"]
        };
        renderer.shadowCastingMode = ShadowCastingMode.On; renderer.receiveShadows = true;
        AttachWindowSunEffects(window, 3.25f, 2.55f, 0.85f, 17.5f);
        Log?.Invoke("Native kitchen sink window installed with recessed sill, volumetric sunbeam & directional window light");
    }

    private static void CreateHallWindows()
    {
        if (hallWindowMesh == null) return;
        var positions = new[] {
            new Vector3(-10.876f, 17.2085f, -12.708f),
            new Vector3(9.492f, 17.2085f, -12.708f),
            new Vector3(-20.792f, 17.2085f, 5.773f)
        };
        var rotations = new[] {
            Quaternion.identity,
            Quaternion.identity,
            Quaternion.LookRotation(new Vector3(1f, 0f, 0f), Vector3.up)
        };
        var mats = new[] {
            Materials["WindowsHall"],
            Materials["WindowsHall Glass"],
            Materials["ColorEmission Street"],
            Materials["Hall Curtains"],
            Materials["Hall Curtains Fade"]
        };
        for (int i = 0; i < positions.Length; i++)
        {
            var go = new GameObject("MiSide_HallWindow_" + (i + 1));
            go.transform.position = positions[i];
            go.transform.rotation = rotations[i];
            go.AddComponent<MeshFilter>().sharedMesh = hallWindowMesh;
            var r = go.AddComponent<MeshRenderer>();
            r.sharedMaterials = mats;
            r.shadowCastingMode = ShadowCastingMode.On;
            r.receiveShadows = true;
            AttachWindowSunEffects(go, 3.25f, 2.60f, 0.82f, 17.0f);
            HallWindows.Add(go);
        }
        Log?.Invoke("Installed " + HallWindows.Count + " Mila hall windows on Floor 1 with volumetric sunbeams");
    }

    private static readonly HashSet<string> KitchenTablePropNames = new HashSet<string>(StringComparer.Ordinal) {
        "TableCollider (2)", "Pepparkakshus", "Halloween_Pumpkin (1)"
    };

    private static void CreateKitchenTable(bool addColliders)
    {
        if (kitchenTableMesh == null) return;
        kitchenTable = new GameObject("MiSide_KitchenTable");
        kitchenTable.transform.position = Vector3.zero;
        kitchenTable.transform.rotation = Quaternion.identity;
        kitchenTable.AddComponent<MeshFilter>().sharedMesh = kitchenTableMesh;
        var r = kitchenTable.AddComponent<MeshRenderer>();
        r.sharedMaterials = new[] { Materials["Kitchen TableChairs"], Materials["Books 1"], Materials["Books 4"] };
        r.shadowCastingMode = ShadowCastingMode.On;
        r.receiveShadows = true;

        if (addColliders)
        {
            // Tight accurate BoxColliders matching Mila's kitchen table (X=[10.578..13.680], Y=[13.316..15.473], Z=[5.048..9.962]):
            // 1 tabletop+apron slab + 4 corner legs so dropped items rest flush on the tablecloth and collision matches exact bounds!
            var topGo = new GameObject("MiSide_KitchenTable_TopCol");
            topGo.transform.SetParent(kitchenTable.transform, false);
            var topBc = topGo.AddComponent<BoxCollider>();
            topBc.center = new Vector3(12.129f, 15.26f, 7.505f);
            topBc.size = new Vector3(3.08f, 0.42f, 4.90f);
            TryAddFurnitureNavObstacle(topGo, topBc.center, topBc.size, extendToFloor: true);

            float[] legX = { 10.82f, 13.44f };
            float[] legZ = { 5.30f, 9.72f };
            int li = 1;
            for (int ix = 0; ix < 2; ix++)
            {
                for (int iz = 0; iz < 2; iz++)
                {
                    var legGo = new GameObject("MiSide_KitchenTable_LegCol_" + (li++));
                    legGo.transform.SetParent(kitchenTable.transform, false);
                    var lbc = legGo.AddComponent<BoxCollider>();
                    lbc.center = new Vector3(legX[ix], 14.18f, legZ[iz]);
                    lbc.size = new Vector3(0.34f, 1.74f, 0.34f);
                }
            }
        }

        int activeHandle = SceneManager.GetActiveScene().handle;
        int shiftedCount = 0;
        foreach (var obj in Resources.FindObjectsOfTypeAll(Il2CppType.Of<Transform>()))
        {
            var tf = obj.TryCast<Transform>();
            if (tf == null || tf.gameObject.scene.handle != activeHandle) continue;
            if (!KitchenTablePropNames.Contains(tf.name)) continue;
            Vector3 p = tf.position;
            if (p.x < 10.0f || p.x > 14.5f || p.y < 15.0f || p.y > 17.5f || p.z < 4.0f || p.z > 11.0f) continue;
            bool already = false;
            foreach (var sp in ShiftedKitchenProps)
                if (sp.Transform == tf) { already = true; break; }
            if (already) continue;
            ShiftedKitchenProps.Add(new ShiftedProp { Transform = tf, OriginalLocalPosition = tf.localPosition });
            tf.position = new Vector3(p.x, p.y - 0.499f, p.z);
            shiftedCount++;
        }
        Log?.Invoke("Installed Mila kitchen table+tablecloth+books (tight colliders=" + addColliders + "); shiftedProps=" + shiftedCount);
    }

    private static bool ShouldKeepPickupUpright(string nm)
    {
        if (string.IsNullOrEmpty(nm)) return false;
        return nm.IndexOf("CarBattery", StringComparison.OrdinalIgnoreCase) >= 0 ||
               nm.IndexOf("Melon", StringComparison.OrdinalIgnoreCase) >= 0 ||
               nm.IndexOf("Pumpkin", StringComparison.OrdinalIgnoreCase) >= 0 ||
               nm.Equals("Vas", StringComparison.Ordinal) ||
               nm.Equals("LeaveHouseText", StringComparison.Ordinal);
    }

    private static bool TryGetPickupBounds(Transform tf, out Bounds combined)
    {
        combined = default;
        bool has = false;
        var rends = tf.GetComponentsInChildren<MeshRenderer>(false);
        if (rends != null)
        {
            for (int i = 0; i < rends.Length; i++)
            {
                var mr = rends[i];
                if (mr == null || !mr.enabled) continue;
                if (!has) { combined = mr.bounds; has = true; }
                else combined.Encapsulate(mr.bounds);
            }
        }
        return has && combined.size.sqrMagnitude > 1e-6f;
    }

    // Lays any pickup item flat horizontally on its widest/most-stable face (thinnest local axis -> +Y,
    // longest local axis -> yawDeg) and snaps its bottom flush onto surfaceY + 0.014f.
    internal static void LayPickupFlatOnSurface(Transform tf, Vector3 targetPos, float surfaceY, float yawDeg, bool forceUpright = false)
    {
        if (!forceUpright && !ShouldKeepPickupUpright(tf.name))
        {
            MeshFilter mf = tf.GetComponent<MeshFilter>();
            if (mf == null || mf.sharedMesh == null)
            {
                var mfs = tf.GetComponentsInChildren<MeshFilter>(true);
                if (mfs != null)
                {
                    for (int i = 0; i < mfs.Length; i++)
                        if (mfs[i] != null && mfs[i].sharedMesh != null) { mf = mfs[i]; break; }
                }
            }
            if (mf != null && mf.sharedMesh != null)
            {
                Vector3 ls = mf.transform.lossyScale;
                Vector3 msz = mf.sharedMesh.bounds.size;
                Vector3 sz = new Vector3(Mathf.Abs(msz.x * ls.x), Mathf.Abs(msz.y * ls.y), Mathf.Abs(msz.z * ls.z));
                float[] dims = { sz.x, sz.y, sz.z };
                int minAx = 0, maxAx = 0;
                for (int a = 1; a < 3; a++)
                {
                    if (dims[a] < dims[minAx]) minAx = a;
                    if (dims[a] > dims[maxAx]) maxAx = a;
                }
                if (maxAx == minAx) maxAx = (minAx + 1) % 3;
                Vector3[] basis = { Vector3.right, Vector3.up, Vector3.forward };
                Vector3 locUp = basis[minAx];
                Vector3 locLong = basis[maxAx];
                Vector3 locThird = Vector3.Cross(locUp, locLong);
                Vector3 worldUp = Vector3.up;
                Vector3 worldLong = Quaternion.Euler(0f, yawDeg, 0f) * Vector3.right;
                Vector3 worldThird = Vector3.Cross(worldUp, worldLong);
                if (Vector3.Dot(Vector3.Cross(locUp, locLong), locThird) < 0f)
                    worldThird = -worldThird;
                Quaternion qLocal = Quaternion.LookRotation(locThird, locUp);
                Quaternion qWorld = Quaternion.LookRotation(worldThird, worldUp);
                Quaternion desiredMeshRot = qWorld * Quaternion.Inverse(qLocal);
                Quaternion childRel = Quaternion.Inverse(tf.rotation) * mf.transform.rotation;
                tf.rotation = desiredMeshRot * Quaternion.Inverse(childRel);
            }
        }

        tf.position = targetPos;
        Physics.SyncTransforms();
        if (tf.gameObject.activeInHierarchy && TryGetPickupBounds(tf, out var b))
        {
            // Center visual XZ bounds on targetPos so items with off-center mesh pivots
            // (e.g. BirdSeedBox, Bensindunk, ChainCutter) never overhang shelf edges or clip walls.
            float dx = targetPos.x - b.center.x;
            float dy = (surfaceY + 0.018f) - b.min.y;
            float dz = targetPos.z - b.center.z;
            tf.position = new Vector3(
                Mathf.Abs(dx) < 3.5f ? targetPos.x + dx : targetPos.x,
                Mathf.Abs(dy) < 3.5f ? targetPos.y + dy : targetPos.y,
                Mathf.Abs(dz) < 3.5f ? targetPos.z + dz : targetPos.z);
            Physics.SyncTransforms();
        }
    }

    // Guarantees an enclosed cabinet/fridge/oven/locker pickup never pokes out through a closed door plane.
    // axis: 0=X, 2=Z; inwardSign: +1 if interior is > doorPlane, -1 if interior is < doorPlane.
    private static void ClampPickupBehindDoorPlane(Transform tf, int axis, float doorPlane, float inwardSign, float margin = 0.08f)
    {
        if (tf == null || !tf.gameObject.activeInHierarchy) return;
        if (!TryGetPickupBounds(tf, out var b)) return;
        float delta = 0f;
        if (inwardSign > 0f)
        {
            float minCoord = axis == 0 ? b.min.x : b.min.z;
            float limit = doorPlane + margin;
            if (minCoord < limit) delta = limit - minCoord;
        }
        else
        {
            float maxCoord = axis == 0 ? b.max.x : b.max.z;
            float limit = doorPlane - margin;
            if (maxCoord > limit) delta = limit - maxCoord;
        }
        if (Mathf.Abs(delta) > 0.001f && Mathf.Abs(delta) < 1.2f)
        {
            Vector3 pos = tf.position;
            if (axis == 0) pos.x += delta;
            else pos.z += delta;
            tf.position = pos;
        }
    }

    private static void SnapKitchenPickupOnSurface(Transform tf, Vector3 targetPos, float surfaceY, float yawDeg = 90f,
        int clampAxis = -1, float doorPlane = 0f, float inwardSign = 0f)
    {
        ShiftedKitchenItems.Add(new ShiftedProp { Transform = tf, OriginalLocalPosition = tf.localPosition });
        LayPickupFlatOnSurface(tf, targetPos, surfaceY, yawDeg);
        if (clampAxis >= 0)
            ClampPickupBehindDoorPlane(tf, clampAxis, doorPlane, inwardSign, 0.08f);
    }

    internal static void SnapCabinetPickup(Transform tf, Vector3 targetPos, float surfaceY, float yawDeg = 0f,
        int doorAxis = -1, float doorPlaneCoord = 0f, float interiorSign = 0f)
    {
        if (tf == null) return;
        LayPickupFlatOnSurface(tf, targetPos, surfaceY, yawDeg);
        if (doorAxis >= 0)
            ClampPickupBehindDoorPlane(tf, doorAxis, doorPlaneCoord, interiorSign, 0.08f);
    }

    internal static void QueueDrawerItem(string roomKey, Transform tf)
    {
        if (tf == null) return;
        if (string.Equals(roomKey, "Player", StringComparison.Ordinal)) PendingPlayerDrawerItems.Add(tf);
        else if (string.Equals(roomKey, "Mid-South", StringComparison.Ordinal)) PendingMidDrawerItems.Add(tf);
        else if (string.Equals(roomKey, "West-North", StringComparison.Ordinal)) PendingWestDrawerItems.Add(tf);
        else if (string.Equals(roomKey, "LivingRoom", StringComparison.Ordinal)) PendingLivingDrawerItems.Add(tf);
        else if (string.Equals(roomKey, "BackHallway", StringComparison.Ordinal)) PendingBackHallwayDrawerItems.Add(tf);
    }

    internal static void FinalizeAllRoomDrawers()
    {
        PlacePendingDrawerItemsForRoom("Player", PendingPlayerDrawerItems, "Player_", new Vector3(12.75f, 21.74f, -11.98f), 21.64f);
        PlacePendingDrawerItemsForRoom("Mid-South", PendingMidDrawerItems, "Mid_", new Vector3(-10.55f, 21.74f, -2.45f), 21.64f);
        PlacePendingDrawerItemsForRoom("West-North", PendingWestDrawerItems, "West_", new Vector3(-14.55f, 21.74f, -0.82f), 21.64f);
        PlacePendingDrawerItemsForRoom("LivingRoom", PendingLivingDrawerItems, "Living_", new Vector3(-16.10f, 14.13f, 12.72f), 14.070f);
        PlacePendingDrawerItemsForRoom("BackHallway", PendingBackHallwayDrawerItems, "Cappie_LivingBigTumb_", new Vector3(5.35f, 15.13f, -2.35f), 15.070f);
        LockRandomMidWestDrawers();
    }

    private static void TickMidShelfPlantCheck()
    {
        midShelfRecheckTimer += Time.unscaledDeltaTime;
        int activeHandle = SceneManager.GetActiveScene().handle;
        foreach (var obj in Resources.FindObjectsOfTypeAll(Il2CppType.Of<Transform>()))
        {
            var tf = obj.TryCast<Transform>();
            if (tf == null || tf.gameObject.scene.handle != activeHandle) continue;
            if (!tf.gameObject.activeInHierarchy) continue;
            if (!IsUnderAncestor(tf, "Alla tavelbitar") && !IsUnderAncestor(tf, "UsefulObjects")) continue;
            if (tf.GetComponent<MeshRenderer>() == null && tf.GetComponent<Collider>() == null) continue;
            Vector3 p = tf.position;
            if (p.x < -15.35f || p.x > -14.20f || p.y < 22.80f || p.y > 25.50f || p.z < -8.90f || p.z > -6.80f) continue;

            // Active item spawned on the Mid-South West wall shelf spot!
            // Snap it neatly onto the shelf top (Y_top=24.20, X=-14.96, Z=-7.864) and hide the potted ivy plant!
            midShelfHasSpawnedItem = true;
            SnapBedroomPickupOnSurface(tf, new Vector3(-14.96f, 24.30f, -7.864f), 24.20f);
            if (midShelfPlant != null && midShelfPlant.activeSelf)
                midShelfPlant.SetActive(false);
            Log?.Invoke("Mid-South shelf has active item '" + tf.name + "': snapped to shelf (Y=24.20) & hid potted ivy plant.");
            return;
        }
        // No item spawned here -> ensure potted ivy plant is visible on the shelf!
        if (midShelfPlant != null && !midShelfPlant.activeSelf)
            midShelfPlant.SetActive(true);
    }

    private static void CreateKitchenDecor(bool addColliders)
    {
        if (kitchenDecorMesh == null || kitchenDecorMatNames == null) return;
        kitchenDecor = new GameObject("MiSide_KitchenDecor");
        kitchenDecor.transform.position = Vector3.zero;
        kitchenDecor.transform.rotation = Quaternion.identity;
        kitchenDecor.AddComponent<MeshFilter>().sharedMesh = kitchenDecorMesh;
        var r = kitchenDecor.AddComponent<MeshRenderer>();
        var mats = new Material[kitchenDecorMatNames.Length];
        for (int i = 0; i < kitchenDecorMatNames.Length; i++)
        {
            if (Materials.TryGetValue(kitchenDecorMatNames[i], out var m))
                mats[i] = m;
            else
            {
                Log?.Invoke("KitchenDecor missing material: " + kitchenDecorMatNames[i]);
                mats[i] = Materials["RoomWall"];
            }
        }
        r.sharedMaterials = mats;
        r.shadowCastingMode = ShadowCastingMode.On;
        r.receiveShadows = true;

        // Spawn separate kitchen plant foliage (SW_BigPlant2 & West_Stool2_Plant leaves/stems):
        // active in Menu & all normal modes, hidden ONLY in La Peace mode (DiffData == 4) so Sweet Flowers replace them!
        if (kitchenPlantFoliageMesh != null && kitchenPlantFoliageMatNames != null)
        {
            kitchenPlantFoliage = new GameObject("MiSide_KitchenPlantFoliage");
            kitchenPlantFoliage.transform.position = Vector3.zero;
            kitchenPlantFoliage.transform.rotation = Quaternion.identity;
            kitchenPlantFoliage.AddComponent<MeshFilter>().sharedMesh = kitchenPlantFoliageMesh;
            var pr = kitchenPlantFoliage.AddComponent<MeshRenderer>();
            var pmats = new Material[kitchenPlantFoliageMatNames.Length];
            for (int i = 0; i < kitchenPlantFoliageMatNames.Length; i++)
                pmats[i] = Materials.TryGetValue(kitchenPlantFoliageMatNames[i], out var pm) ? pm : Materials["RoomWall"];
            pr.sharedMaterials = pmats;
            pr.shadowCastingMode = ShadowCastingMode.On;
            pr.receiveShadows = true;
            if (addColliders && PlayerPrefs.GetInt("DiffData", 0) == 4)
                kitchenPlantFoliage.SetActive(false);
        }
        if (!addColliders) return;

        AddBoxColliders(kitchenDecor, "MiSide_KitchenDecor_Col_", kitchenDecorColCenters, kitchenDecorColSizes);

        int activeHandle = SceneManager.GetActiveScene().handle;
        int disabledCols = 0, hiddenObjs = 0, hiddenRends = 0, relocated = 0;
        var movedIds = new HashSet<int>();
        foreach (var obj in Resources.FindObjectsOfTypeAll(Il2CppType.Of<Transform>()))
        {
            var tf = obj.TryCast<Transform>();
            if (tf == null || tf.gameObject.scene.handle != activeHandle) continue;
            string nm = tf.name;
            Vector3 p = tf.position;

            // Only touch Floor 1 Kitchen volume (X in [6.0..20.2], Y in [13.0..20.2], Z in [-2.2..14.3])
            if (p.x < 6.0f || p.x > 20.2f || p.y < 13.0f || p.y > 20.2f || p.z < -2.2f || p.z > 14.3f) continue;

            // PRESERVE: TavlaKitchen (+ Trigger + SPTavlaKitchen), MiSide_KitchenTable (+ table props), Ceiling Fan, Window, Siffertavla_1!
            if (nm == "TavlaKitchen" || nm == "SPTavlaKitchen" || nm == "Siffertavla_1" || nm == "Sifferplats_5" ||
                nm.StartsWith("MiSide_", StringComparison.Ordinal))
                continue;

            // 1) Old Granny Kitchen cabinet doors, fridge door, step-up colliders -> disable ONLY own renderer & colliders
            //    (NEVER SetActive(false) on KitchenDoor2Parent/KitchenDoor 2 so CodePlattaPL1 stays active for Citlali's pocket!)
            if (nm == "KitchenDoor" || nm == "KitchenDoor 2" || nm == "KylDoor" ||
                nm.StartsWith("KitchenDoor1Parent", StringComparison.Ordinal) ||
                nm.StartsWith("KitchenDoor2Parent", StringComparison.Ordinal) ||
                nm.StartsWith("StepUpColl", StringComparison.Ordinal))
            {
                var mr = tf.GetComponent<MeshRenderer>();
                if (mr != null && mr.enabled) { mr.enabled = false; HiddenOldKitchenRenderers.Add(mr); hiddenRends++; }
                foreach (var c in tf.GetComponents<Collider>())
                    if (c != null && c.enabled) { c.enabled = false; DisabledOldKitchenColliders.Add(c); disabledCols++; }
                continue;
            }

            // 2) Old Granny Kitchen Microwave + sparks/sound
            if (nm == "Microwave" || nm == "Micro" || nm == "MicroDoor" || nm == "SparksMicro" || nm == "NoiceObjectMicro")
            {
                if (nm == "SparksMicro" || nm == "NoiceObjectMicro")
                {
                    if (tf.gameObject.activeSelf) { tf.gameObject.SetActive(false); HiddenOldKitchenObjects.Add(tf.gameObject); hiddenObjs++; }
                }
                else
                {
                    var mr = tf.GetComponent<MeshRenderer>();
                    if (mr != null && mr.enabled) { mr.enabled = false; HiddenOldKitchenRenderers.Add(mr); hiddenRends++; }
                    foreach (var c in tf.GetComponents<Collider>())
                        if (c != null && c.enabled) { c.enabled = false; DisabledOldKitchenColliders.Add(c); disabledCols++; }
                }
                continue;
            }

            // 3) Old Granny Kitchen cabinet hiding triggers + 3 old West-wall knockable plates (Tallrik1..3, Image 4 blue circles)
            if (nm == "HideTrigger (12)" || nm == "HideTrigger (38)" || nm == "HideTrigger (39)" ||
                nm == "Tallrik1" || nm == "Tallrik2" || nm == "Tallrik3")
            {
                if (tf.gameObject.activeSelf) { tf.gameObject.SetActive(false); HiddenOldKitchenObjects.Add(tf.gameObject); hiddenObjs++; }
                continue;
            }

            // 4) Old rusted Granny kitchen wall lamps (hide meshes & colliders, keep BulbLight alive for warm light!)
            if ((nm == "WallLamp (21)" && p.x < 7.5f && p.z > 6.5f && p.z < 9.5f) ||
                (nm == "WallLamp (6)" && p.x > 14.5f && p.x < 17.0f && p.z > 10.0f && p.z < 13.0f))
            {
                foreach (var mr in tf.GetComponentsInChildren<MeshRenderer>(true))
                    if (mr != null && mr.enabled) { mr.enabled = false; HiddenOldKitchenRenderers.Add(mr); hiddenRends++; }
                foreach (var c in tf.GetComponentsInChildren<Collider>(true))
                    if (c != null && c.enabled) { c.enabled = false; DisabledOldKitchenColliders.Add(c); disabledCols++; }
                continue;
            }

            // 5) Relocate Kitchen Alla tavelbitar TB2 (preset UsefulObjects PL1..5 items are handled centrally by MiSideItemPresets)
            if (movedIds.Contains(tf.GetInstanceID())) continue;
            if (nm == "TB2" && IsUnderAncestor(tf, "TBplace1"))
            {
                movedIds.Add(tf.GetInstanceID());
                // Dedicated Kitchen East Low Cabinet South compartment (Z in [0.70..2.73], unused by any preset!)
                SnapKitchenPickupOnSurface(tf, new Vector3(17.92f, 13.52f, 1.72f), 13.47f, 90f, 0, 17.38f, +1f);
                relocated++;
            }
            else if (nm == "TB2" && IsUnderAncestor(tf, "TBplace2"))
            {
                movedIds.Add(tf.GetInstanceID());
                // Dedicated Kitchen South Peninsula RIGHT compartment (X in [13.49..15.49], clear of K_Peninsula on left!)
                SnapKitchenPickupOnSurface(tf, new Vector3(14.48f, 14.25f, -0.78f), 14.20f, 0f, 2, -0.24f, -1f);
                relocated++;
            }
        }
        Log?.Invoke("Installed full Mila Kitchen decor (mats=" + kitchenDecorMatNames.Length +
            ", cols=" + (kitchenDecorColCenters != null ? kitchenDecorColCenters.Length : 0) +
            ", disabledOldCols=" + disabledCols + ", hiddenObjs=" + hiddenObjs +
            ", hiddenRends=" + hiddenRends + ", relocatedItems=" + relocated + ").");
    }

    private static void SnapLivingPickupOnSurface(Transform tf, Vector3 targetPos, float surfaceY)
    {
        ShiftedLivingItems.Add(new ShiftedProp { Transform = tf, OriginalLocalPosition = tf.localPosition });
        LayPickupFlatOnSurface(tf, targetPos, surfaceY, 0f);
    }

    private static void CreateLivingRoomDecor(bool addColliders)
    {
        if (livingRoomDecorMesh == null || livingRoomDecorMatNames == null) return;
        livingRoomDecor = new GameObject("MiSide_LivingRoomDecor");
        livingRoomDecor.transform.position = Vector3.zero;
        livingRoomDecor.transform.rotation = Quaternion.identity;
        livingRoomDecor.AddComponent<MeshFilter>().sharedMesh = livingRoomDecorMesh;
        var r = livingRoomDecor.AddComponent<MeshRenderer>();
        var mats = new Material[livingRoomDecorMatNames.Length];
        for (int i = 0; i < livingRoomDecorMatNames.Length; i++)
        {
            if (Materials.TryGetValue(livingRoomDecorMatNames[i], out var m))
                mats[i] = m;
            else
            {
                Log?.Invoke("LivingRoomDecor missing material: " + livingRoomDecorMatNames[i]);
                mats[i] = Materials["RoomWall"];
            }
        }
        r.sharedMaterials = mats;
        r.shadowCastingMode = ShadowCastingMode.On;
        r.receiveShadows = true;
        if (!addColliders) return;

        AddBoxColliders(livingRoomDecor, "MiSide_LivingRoomDecor_Col_", livingRoomDecorColCenters, livingRoomDecorColSizes);

        int activeHandle = SceneManager.GetActiveScene().handle;
        int disabledCols = 0, hiddenObjs = 0, hiddenRends = 0, relocated = 0;
        var movedIds = new HashSet<int>();

        foreach (var obj in Resources.FindObjectsOfTypeAll(Il2CppType.Of<Transform>()))
        {
            var tf = obj.TryCast<Transform>();
            if (tf == null || tf.gameObject.scene.handle != activeHandle) continue;
            string nm = tf.name;
            Vector3 p = tf.position;

            // Strictly inside Floor 1 NW Living Room (RumBV): X in [-21.0..-7.3], Y in [12.8..19.8], Z in [-1.8..14.3]
            // Preserve strictly: MiSide_HallWindow, MiSide_SofaChair, RumBVTavla, Siffertavla_2, Nav10, BOTH doorways!
            if (p.x < -21.2f || p.x > -7.2f || p.y < 12.8f || p.y > 19.8f || p.z < -2.0f || p.z > 14.5f)
                continue;

            // 1) Keep default knockable floor lamp RumBVLampa active (its mesh is upgraded to MiSide BigLamp with full physics + sound!)

            // 2) Old East vitrine glass doors under HallFurniture ONLY (never touch VardagsrumFurniture!)
            if ((nm == "VitrinDoorL" || nm == "VitrinDoorR") && tf.parent != null && tf.parent.name == "HallFurniture")
            {
                if (tf.gameObject.activeSelf)
                {
                    tf.gameObject.SetActive(false);
                    HiddenOldLivingObjects.Add(tf.gameObject);
                    hiddenObjs++;
                }
                continue;
            }

            // 3) Old North desk drawers under HallFurniture/LodaParent & LodaParent (1):
            //    Disable ONLY renderer & collider (NEVER SetActive(false) so child items stay active!)
            if (nm == "Loda" && tf.parent != null &&
                (tf.parent.name == "LodaParent" || tf.parent.name == "LodaParent (1)") &&
                IsUnderAncestor(tf, "HallFurniture"))
            {
                var mr = tf.GetComponent<MeshRenderer>();
                if (mr != null && mr.enabled) { mr.enabled = false; HiddenOldLivingRenderers.Add(mr); hiddenRends++; }
                foreach (var c in tf.GetComponents<Collider>())
                    if (c != null && c.enabled) { c.enabled = false; DisabledOldLivingColliders.Add(c); disabledCols++; }
                continue;
            }

            // 4) Old rusted Granny WallLamp visual inside RumBV -> hide meshes & colliders, keep BulbLight alive!
            if (nm.StartsWith("WallLamp", StringComparison.Ordinal))
            {
                foreach (var mr in tf.GetComponentsInChildren<MeshRenderer>(true))
                    if (mr != null && mr.enabled) { mr.enabled = false; HiddenOldLivingRenderers.Add(mr); hiddenRends++; }
                foreach (var c in tf.GetComponentsInChildren<Collider>(true))
                    if (c != null && c.enabled) { c.enabled = false; DisabledOldLivingColliders.Add(c); disabledCols++; }
                continue;
            }

            // 5) Relocate Living Room (RumBV) Alla tavelbitar TB3 cleanly into TV stand left cubby or an open drawer
            //    (preset UsefulObjects PL1..5 items are handled centrally by MiSideItemPresets!)
            if (movedIds.Contains(tf.GetInstanceID())) continue;
            if (nm == "TB3" && (IsUnderAncestor(tf, "TBplace1") || IsUnderAncestor(tf, "TBplace2")))
            {
                movedIds.Add(tf.GetInstanceID());
                // Always place into its own dedicated unused Living Room drawer so it NEVER overlaps L_NightW or L_TvLeft!
                PendingLivingDrawerItems.Add(tf);
                relocated++;
            }
        }

        Log?.Invoke("Installed full Mila Living Room (RumBV) decor (mats=" + livingRoomDecorMatNames.Length +
            ", cols=" + (livingRoomDecorColCenters != null ? livingRoomDecorColCenters.Length : 0) +
            ", disabledOldCols=" + disabledCols + ", hiddenObjs=" + hiddenObjs +
            ", hiddenRends=" + hiddenRends + ", relocatedItems=" + relocated + ").");
    }

    private static readonly float[] NavFloorLevels = { 7.40f, 12.38f, 13.27f, 17.40f, 20.07f, 26.90f };

    // Adds a carving NavMeshObstacle so Citlali (NavMeshAgent) cannot walk through newly placed solid furniture,
    // while skipping thin floor mats, high overhead wall cabinets/shelves, and walkthrough doorway frames.
    internal static void TryAddFurnitureNavObstacle(GameObject go, Vector3 center, Vector3 size, bool extendToFloor = false)
    {
        if (go == null) return;
        if (size.y < 0.24f || (size.x < 0.24f && size.z < 0.24f)) return;
        float bottomY = center.y - size.y * 0.5f;
        float nearestFloor = 7.40f;
        for (int f = 0; f < NavFloorLevels.Length; f++)
        {
            if (NavFloorLevels[f] <= bottomY + 0.35f)
                nearestFloor = NavFloorLevels[f];
        }
        float relBottom = bottomY - nearestFloor;
        if (relBottom > 1.85f) return;

        float obsBottom = extendToFloor ? nearestFloor : Mathf.Min(bottomY, nearestFloor + 0.05f);
        float obsTop = center.y + size.y * 0.5f;
        float obsH = Mathf.Max(0.35f, obsTop - obsBottom);
        float obsX = size.x > 0.32f ? size.x - 0.12f : size.x;
        float obsZ = size.z > 0.32f ? size.z - 0.12f : size.z;

        var nav = go.AddComponent<NavMeshObstacle>();
        nav.shape = NavMeshObstacleShape.Box;
        nav.center = new Vector3(center.x, (obsBottom + obsTop) * 0.5f, center.z);
        nav.size = new Vector3(Mathf.Max(0.10f, obsX), obsH, Mathf.Max(0.10f, obsZ));
        nav.carving = true;
        nav.carveOnlyStationary = true;
    }

    private static void AddBoxColliders(GameObject parent, string prefix, Vector3[] centers, Vector3[] sizes, bool addNavObstacles = true)
    {
        if (parent == null || centers == null || sizes == null) return;
        // Never carve across the walkthrough wardrobe doorway so Citlali can pass through cleanly!
        bool allowCarve = addNavObstacles && !prefix.StartsWith("MiSide_MidWardrobe_", StringComparison.Ordinal);
        for (int i = 0; i < centers.Length; i++)
        {
            var cGo = new GameObject(prefix + (i + 1));
            cGo.transform.SetParent(parent.transform, false);
            var bc = cGo.AddComponent<BoxCollider>();
            bc.center = centers[i];
            bc.size = sizes[i];
            if (allowCarve)
                TryAddFurnitureNavObstacle(cGo, centers[i], sizes[i]);
        }
    }

    private static void CreateBathroomToilet(bool addColliders)
    {
        if (bathroomToiletMesh == null) return;
        bathroomToilet = new GameObject("MiSide_BathroomToilet");
        bathroomToilet.transform.position = Vector3.zero;
        bathroomToilet.transform.rotation = Quaternion.identity;
        bathroomToilet.AddComponent<MeshFilter>().sharedMesh = bathroomToiletMesh;
        var r = bathroomToilet.AddComponent<MeshRenderer>();
        r.sharedMaterials = new[] { Materials["Toilet"] };
        r.shadowCastingMode = ShadowCastingMode.On;
        r.receiveShadows = true;
        if (addColliders)
            AddBoxColliders(bathroomToilet, "MiSide_BathroomToilet_Col_", bathroomToiletColCenters, bathroomToiletColSizes);
        Log?.Invoke("Installed Mila bathroom toilet (colliders=" + (addColliders && bathroomToiletColCenters != null ? bathroomToiletColCenters.Length : 0) + ").");
    }

    private static void CreateBathroomMirror()
    {
        if (bathroomMirrorMesh == null) return;
        bathroomMirror = new GameObject("MiSide_BathroomMirrors");
        bathroomMirror.transform.position = Vector3.zero;
        bathroomMirror.transform.rotation = Quaternion.identity;
        bathroomMirror.AddComponent<MeshFilter>().sharedMesh = bathroomMirrorMesh;
        var r = bathroomMirror.AddComponent<MeshRenderer>();
        r.sharedMaterials = new[] { Materials["BathroomSink"], Materials["MonitorGlass 3"] };
        r.shadowCastingMode = ShadowCastingMode.On;
        r.receiveShadows = true;
        Log?.Invoke("Installed Mila bathroom mirrors over both bathroom sinks.");
    }

    private static bool IsUnderAncestor(Transform tf, string ancestorName)
    {
        for (Transform cur = tf.parent; cur != null; cur = cur.parent)
            if (cur.name == ancestorName) return true;
        return false;
    }

    private static void SnapPickupOnSurface(Transform tf, Vector3 targetPos, float surfaceY)
    {
        ShiftedBathroomItems.Add(new ShiftedProp { Transform = tf, OriginalLocalPosition = tf.localPosition });
        LayPickupFlatOnSurface(tf, targetPos, surfaceY, 0f);
        if (targetPos.z < 0f)
            ClampPickupBehindDoorPlane(tf, 2, -0.316f, -1f, 0.08f);
    }

    private static void CreateBathroomDecor(bool addColliders)
    {
        if (bathroomDecorMesh == null || bathroomDecorMatNames == null) return;
        bathroomDecor = new GameObject("MiSide_BathroomDecor");
        bathroomDecor.transform.position = Vector3.zero;
        bathroomDecor.transform.rotation = Quaternion.identity;
        bathroomDecor.AddComponent<MeshFilter>().sharedMesh = bathroomDecorMesh;
        var r = bathroomDecor.AddComponent<MeshRenderer>();
        var mats = new Material[bathroomDecorMatNames.Length];
        for (int i = 0; i < bathroomDecorMatNames.Length; i++)
        {
            if (Materials.TryGetValue(bathroomDecorMatNames[i], out var m))
                mats[i] = m;
            else
            {
                Log?.Invoke("BathroomDecor missing material: " + bathroomDecorMatNames[i]);
                mats[i] = Materials["RoomWall"];
            }
        }
        r.sharedMaterials = mats;
        r.shadowCastingMode = ShadowCastingMode.On;
        r.receiveShadows = true;
        if (!addColliders) return;

        AddBoxColliders(bathroomDecor, "MiSide_BathroomDecor_Col_", bathroomDecorColCenters, bathroomDecorColSizes);

        int activeHandle = SceneManager.GetActiveScene().handle;
        int disabledCols = 0, hiddenObjs = 0, hiddenLampRends = 0, relocatedItems = 0;
        var shiftedIds = new HashSet<int>();
        // Relocate ALL bathroom items to the FRONT LIP of the South Cabinet shelves (door Z=-0.316)
        // or the front lip of Tier 3 of NorthShelves2 beside the Washing Machine, laid flat horizontally!
        var bathItemSlots = new[] {
            new Vector4(16.85f, 23.45f, -0.54f, 23.410f), // Top cabinet compartment right side (clear of B_CabTop!)
            new Vector4(16.55f, 22.46f, -0.54f, 22.420f), // Bottom cabinet compartment front lip (behind BotDoor)
            new Vector4(12.78f, 22.30f, 12.88f, 22.260f), // 3rd tier front lip of shelf beside Washing Machine
        };
        int[] slotOrder = { 0, 1, 2 };
        for (int s = slotOrder.Length - 1; s > 0; s--)
        {
            int j = BedroomRng.Next(s + 1);
            int tmp = slotOrder[s]; slotOrder[s] = slotOrder[j]; slotOrder[j] = tmp;
        }
        int nextBathSlot = 0;
        foreach (var obj in Resources.FindObjectsOfTypeAll(Il2CppType.Of<Transform>()))
        {
            var tf = obj.TryCast<Transform>();
            if (tf == null || tf.gameObject.scene.handle != activeHandle) continue;
            string nm = tf.name;
            Vector3 p = tf.position;

            // 1) Remove old Granny bathroom closet door (GarderobDoorParent (1)) & its hiding trigger
            if (nm == "GarderobDoorParent (1)" &&
                p.x >= 17.0f && p.x <= 19.5f && p.y >= 20.0f && p.y <= 25.0f && p.z >= 0.0f && p.z <= 4.0f)
            {
                if (tf.gameObject.activeSelf)
                {
                    tf.gameObject.SetActive(false);
                    HiddenOldBathObjects.Add(tf.gameObject);
                    hiddenObjs++;
                }
                continue;
            }
            if (nm == "HideTrigger" &&
                p.x >= 18.0f && p.x <= 19.6f && p.y >= 20.0f && p.y <= 22.5f && p.z >= 0.5f && p.z <= 2.8f)
            {
                if (tf.gameObject.activeSelf)
                {
                    tf.gameObject.SetActive(false);
                    HiddenOldBathObjects.Add(tf.gameObject);
                    hiddenObjs++;
                }
                continue;
            }

            // 2) Disable the 2 old standalone Granny bathtub colliders under FurnitureBedroom2
            if (nm == "Collider" && tf.parent != null && tf.parent.name == "FurnitureBedroom2" &&
                p.x >= 14.5f && p.x <= 19.9f && p.y >= 20.0f && p.y <= 22.5f && p.z >= 11.5f && p.z <= 14.0f)
            {
                foreach (var col in tf.GetComponents<Collider>())
                {
                    if (col != null && col.enabled)
                    {
                        col.enabled = false;
                        DisabledOldBathColliders.Add(col);
                        disabledCols++;
                    }
                }
                continue;
            }

            // 3) Hide old rusted Granny bathroom wall lamp meshes & colliders while keeping its BulbLight alive
            if (nm == "WallLamp (10)" &&
                p.x >= 12.5f && p.x <= 14.5f && p.y >= 23.5f && p.y <= 26.0f && p.z >= 12.5f && p.z <= 14.0f)
            {
                foreach (var mr in tf.GetComponentsInChildren<MeshRenderer>(true))
                {
                    if (mr != null && mr.enabled)
                    {
                        mr.enabled = false;
                        HiddenOldBathRenderers.Add(mr);
                        hiddenLampRends++;
                    }
                }
                foreach (var col in tf.GetComponentsInChildren<Collider>(true))
                {
                    if (col != null && col.enabled)
                    {
                        col.enabled = false;
                        DisabledOldBathColliders.Add(col);
                        disabledCols++;
                    }
                }
                continue;
            }

            // 4) Relocate Bathroom Alla tavelbitar TB items onto the South Cabinet top shelf
            //    (preset UsefulObjects PL1..5 items are handled centrally by MiSideItemPresets)
            if (p.x < 6.3f || p.x > 19.7f || p.y < 20.0f || p.y > 26.5f || p.z < -1.6f || p.z > 13.9f)
                continue;

            bool isTB = IsUnderAncestor(tf, "Alla tavelbitar");
            if (!isTB) continue;
            if (tf.GetComponent<MeshRenderer>() == null) continue;
            if (!shiftedIds.Add(tf.GetInstanceID())) continue;

            // Use dedicated 3rd-tier Washroom shelf beside Washing Machine (never shares B_CabTop/B_CabBot/B_WashShelf!)
            Vector4 slot = bathItemSlots[2];
            nextBathSlot++;
            SnapPickupOnSurface(tf, new Vector3(slot.x, slot.y, slot.z), slot.w);
            relocatedItems++;
            Log?.Invoke("Relocated bathroom TB pickup " + nm + " from " + p + " to " + tf.position);
        }

        Log?.Invoke("Installed full Mila bathroom interior (colliders=" +
            (bathroomDecorColCenters != null ? bathroomDecorColCenters.Length : 0) +
            ", disabledOldCols=" + disabledCols + ", hiddenOldObjs=" + hiddenObjs +
            ", hiddenOldLampRends=" + hiddenLampRends + ", relocatedItems=" + relocatedItems + ").");
    }

    private static void SnapBedroomPickupOnSurface(Transform tf, Vector3 targetPos, float surfaceY)
    {
        ShiftedBedroomItems.Add(new ShiftedProp { Transform = tf, OriginalLocalPosition = tf.localPosition });
        LayPickupFlatOnSurface(tf, targetPos, surfaceY, 0f);
    }

    private static void SpawnBedroomPayload(string fileName, string goName, bool addColliders, out GameObject go, out Mesh mesh)
    {
        go = null;
        mesh = null;
        string path = Path.Combine(Paths.PluginPath, "CitlaliMod", fileName);
        LoadNamedMeshWithColliders(path, "MIBDR001", goName, out mesh, out var matNames, out var centers, out var sizes);
        if (mesh == null || matNames == null) return;
        go = new GameObject(goName);
        go.transform.position = Vector3.zero;
        go.transform.rotation = Quaternion.identity;
        go.AddComponent<MeshFilter>().sharedMesh = mesh;
        var r = go.AddComponent<MeshRenderer>();
        var mats = new Material[matNames.Length];
        for (int i = 0; i < matNames.Length; i++)
        {
            if (Materials.TryGetValue(matNames[i], out var m))
                mats[i] = m;
            else
            {
                Log?.Invoke(goName + " missing material: " + matNames[i]);
                mats[i] = Materials["RoomWall"];
            }
        }
        r.sharedMaterials = mats;
        r.shadowCastingMode = ShadowCastingMode.On;
        r.receiveShadows = true;
        if (addColliders)
            AddBoxColliders(go, goName + "_Col_", centers, sizes);
    }

    private static void CreateBedrooms(bool addColliders)
    {
        // 1) Player's Bedroom (SE): ALWAYS fixed to Mila's bedroom objects (level21).
        SpawnBedroomPayload("miside-bedroom-player-mila.bin", "MiSide_Bedroom_Player_Mila",
            addColliders, out bedroomPlayerMila, out bedroomPlayerMilaMesh);

        // 2) Mid-South Bedroom (SW) & West-North Hallway-End Bedroom (NW):
        //    Pick 2 DISTINCT random MiSide character bedrooms per run (Cappie, Long-Haired Mita, Sleepy Mita, Kind Mita).
        int i1 = BedroomRng.Next(RandomBedroomThemes.Length);
        int i2 = (i1 + 1 + BedroomRng.Next(RandomBedroomThemes.Length - 1)) % RandomBedroomThemes.Length;
        chosenMidTheme = RandomBedroomThemes[i1];
        chosenWestTheme = RandomBedroomThemes[i2];
        currentWestTheme = chosenWestTheme;
        PendingPlayerDrawerItems.Clear();
        PendingMidDrawerItems.Clear();
        PendingWestDrawerItems.Clear();
        PendingBackHallwayDrawerItems.Clear();
        SpawnBedroomPayload("miside-bedroom-mid-" + chosenMidTheme + ".bin", "MiSide_Bedroom_Mid_" + chosenMidTheme,
            addColliders, out bedroomMidRandom, out bedroomMidRandomMesh);
        SpawnBedroomPayload("miside-bedroom-west-" + chosenWestTheme + ".bin", "MiSide_Bedroom_West_" + chosenWestTheme,
            addColliders, out bedroomWestRandom, out bedroomWestRandomMesh);

        // Spawn flush-grounded, pushable physics cushions whenever Sleepy Mita's room is chosen!
        if (chosenMidTheme == "sleepy")
            SpawnSleepyPillowsAt(new Vector3(-6.00f, 20.145f, -6.20f), "Mid", addColliders);
        if (chosenWestTheme == "sleepy")
            SpawnSleepyPillowsAt(new Vector3(-13.80f, 20.145f, 6.40f), "West", addColliders);

        // Spawn conditional trailing potted ivy on the Mid-South West wall shelf (hidden if an item spawns on that shelf!)
        if (midShelfPlantMesh != null && midShelfPlantMatNames != null && midShelfPlant == null)
        {
            midShelfPlant = new GameObject("MiSide_MidShelfIvyPlant");
            midShelfPlant.transform.position = Vector3.zero;
            midShelfPlant.transform.rotation = Quaternion.identity;
            midShelfPlant.AddComponent<MeshFilter>().sharedMesh = midShelfPlantMesh;
            var pr = midShelfPlant.AddComponent<MeshRenderer>();
            var pmats = new Material[midShelfPlantMatNames.Length];
            for (int i = 0; i < midShelfPlantMatNames.Length; i++)
                pmats[i] = Materials.TryGetValue(midShelfPlantMatNames[i], out var mm) ? mm : Materials["RoomWall"];
            pr.sharedMaterials = pmats;
            pr.shadowCastingMode = ShadowCastingMode.On;
            pr.receiveShadows = true;
        }
        midShelfHasSpawnedItem = false;
        midShelfRecheckTimer = 0f;

        if (!addColliders) return;
        TickMidShelfPlantCheck();

        int activeHandle = SceneManager.GetActiveScene().handle;
        int disabledCols = 0, hiddenObjs = 0, hiddenRends = 0, relocated = 0;
        var movedIds = new HashSet<int>();
        foreach (var obj in Resources.FindObjectsOfTypeAll(Il2CppType.Of<Transform>()))
        {
            var tf = obj.TryCast<Transform>();
            if (tf == null || tf.gameObject.scene.handle != activeHandle) continue;
            string nm = tf.name;
            Vector3 p = tf.position;

            // Only process Floor 2 bedroom height band (never touch Floor 1 or Attic!)
            if (p.y < 19.8f || p.y > 26.8f) continue;

            // A) Disable old West-North bedroom table collider & hide trigger
            if (nm == "TableCollider (1)" && Vector3.Distance(p, new Vector3(-8.89f, 22.36f, 5.21f)) < 0.6f)
            {
                foreach (var c in tf.GetComponents<Collider>())
                    if (c != null && c.enabled) { c.enabled = false; DisabledOldBedroomColliders.Add(c); disabledCols++; }
                continue;
            }
            if (nm == "HideTrigger (11)" && Vector3.Distance(p, new Vector3(-8.70f, 20.53f, 5.21f)) < 0.6f)
            {
                if (tf.gameObject.activeSelf) { tf.gameObject.SetActive(false); HiddenOldBedroomObjects.Add(tf.gameObject); hiddenObjs++; }
                continue;
            }

            // B) Hide old movable Granny bedroom decor props & all secret closet passage props (coat hanger Galge,
            //    FiveDaysSymbols, keeping ONLY the 3 cardboard boxes Kartong/Kartong (1)/Kartong (2) and knockable LampaSR2!)
            if ((nm == "LitetBordSR3" && Vector3.Distance(p, new Vector3(7.89f, 20.10f, -9.94f)) < 0.8f) ||
                (nm == "ChairSR1" && Vector3.Distance(p, new Vector3(-11.08f, 20.29f, 5.67f)) < 0.8f) ||
                (nm == "TavlaSR3" && Vector3.Distance(p, new Vector3(-0.26f, 23.98f, -7.32f)) < 0.8f) ||
                (nm == "Galge" && p.x < -15.0f && p.z < -1.5f) ||
                (nm == "FiveDaysSymbols" && p.x < -15.0f && p.z < -1.5f))
            {
                if (tf.gameObject.activeSelf) { tf.gameObject.SetActive(false); HiddenOldBedroomObjects.Add(tf.gameObject); hiddenObjs++; }
                continue;
            }

            // C) Hide old rusted Granny bedroom & secret closet wall lamps (keep BulbLight active for warm room lighting!)
            if ((nm == "WallLamp (23)" && p.x < -10.0f && p.z < -10.0f) ||
                (nm == "WallLamp (11)" && p.x < -6.5f && p.z > 3.0f && p.z < 7.0f) ||
                (nm == "WallLamp (8)" && p.x < -16.0f && p.z > 11.0f) ||
                (nm == "WallLamp (2)" && p.x < -15.0f && p.z < -1.5f))
            {
                foreach (var mr in tf.GetComponentsInChildren<MeshRenderer>(true))
                    if (mr != null && mr.enabled) { mr.enabled = false; HiddenOldBedroomRenderers.Add(mr); hiddenRends++; }
                foreach (var c in tf.GetComponentsInChildren<Collider>(true))
                    if (c != null && c.enabled) { c.enabled = false; DisabledOldBedroomColliders.Add(c); disabledCols++; }
                continue;
            }

            // D) Hide the 6 old Granny bedroom wooden dresser drawers (ByroLoda under Loda2Parent..Loda2Parent (5))
            //    Disable ONLY the drawer's own MeshRenderer + Collider so child items stay active when spawned!
            if (nm == "ByroLoda" && tf.parent != null &&
                tf.parent.name.StartsWith("Loda2Parent", StringComparison.Ordinal) &&
                p.z > -13.0f && p.z < 1.0f && p.y > 22.0f && p.y < 24.5f)
            {
                var dmr = tf.GetComponent<MeshRenderer>();
                if (dmr != null && dmr.enabled) { dmr.enabled = false; HiddenOldBedroomRenderers.Add(dmr); hiddenRends++; }
                foreach (var dc in tf.GetComponents<Collider>())
                    if (dc != null && dc.enabled) { dc.enabled = false; DisabledOldBedroomColliders.Add(dc); disabledCols++; }
                continue;
            }

            // E) Relocate non-preset bedroom props cleanly onto the new MiSide dressers
            //    (PL1..PL5 items are placed by MiSideItemPresets, and Vas is placed upright on Player_LongTumb!)
            if (movedIds.Contains(tf.GetInstanceID())) continue;

            if (nm == "LeaveHouseText" && p.x > 11.0f && p.x < 15.5f && p.z < -10.5f)
            {
                movedIds.Add(tf.GetInstanceID());
                SnapBedroomPickupOnSurface(tf, new Vector3(14.35f, 21.68f, -11.98f), 21.64f);
                relocated++;
            }
            else if (nm == "AmmoSovrum" && p.x > -12.0f && p.x < -7.0f && p.z > -4.0f && p.z < -1.5f)
            {
                // MoreAmmo is INACTIVE at scene start until the player assembles the Shotgun!
                // Never gate on activeInHierarchy — relocate AmmoSovrum onto the Mid-South white MiSide
                // dresser top (Y=21.64) immediately, and seat its 3 child shells flush once MoreAmmo activates!
                movedIds.Add(tf.GetInstanceID());
                ShiftedBedroomItems.Add(new ShiftedProp { Transform = tf, OriginalLocalPosition = tf.localPosition });
                tf.position = new Vector3(-8.70f, 21.74f, -2.45f);
                cachedAmmoSovrumTf = tf;
                ammoSovrumSeated = false;
                relocated++;
            }
            else if (nm == "Halloween_Pumpkin (2)" && p.x > -12.0f && p.x < -7.0f && p.z > -4.0f && p.z < -1.5f)
            {
                movedIds.Add(tf.GetInstanceID());
                SnapBedroomPickupOnSurface(tf, new Vector3(-11.10f, 21.82f, -2.45f), 21.64f);
                relocated++;
            }
            else if (nm == "Halloween_Pumpkin (3)" && p.x > -16.0f && p.x < -11.5f && p.z > -2.0f && p.z < 0.5f)
            {
                movedIds.Add(tf.GetInstanceID());
                SnapBedroomPickupOnSurface(tf, new Vector3(-15.30f, 21.82f, -0.82f), 21.64f);
                relocated++;
            }
        }

        Log?.Invoke("Installed all 3 MiSide bedrooms: Player=mila, Mid=" + chosenMidTheme + ", West=" + chosenWestTheme +
            " (disabledOldCols=" + disabledCols + ", hiddenOldObjs=" + hiddenObjs +
            ", hiddenOldRends=" + hiddenRends + ", relocatedItems=" + relocated + ").");
    }

    private static void CreateMidWalkthroughWardrobe(bool addColliders)
    {
        if (midWardrobeFrameMesh == null || midWardrobeDoorLMesh == null || midWardrobeDoorRMesh == null) return;
        if (!Materials.TryGetValue("Bedroom Wardrobe", out var wardrobeMat)) return;

        midWalkthroughWardrobe = new GameObject("MiSide_MidWalkthroughWardrobe");
        midWalkthroughWardrobe.transform.position = Vector3.zero;
        midWalkthroughWardrobe.transform.rotation = Quaternion.identity;
        midWalkthroughWardrobe.AddComponent<MeshFilter>().sharedMesh = midWardrobeFrameMesh;
        var fr = midWalkthroughWardrobe.AddComponent<MeshRenderer>();
        fr.sharedMaterials = new[] { wardrobeMat };
        fr.shadowCastingMode = ShadowCastingMode.On;
        fr.receiveShadows = true;

        if (addColliders)
            AddBoxColliders(midWalkthroughWardrobe, "MiSide_MidWardrobe_FrameCol_", midWardrobeFrameColCenters, midWardrobeFrameColSizes);

        // Left Door (South hinge, rotates +100 deg outward into Mid-South Bedroom)
        var doorLGo = new GameObject("MiSide_MidWardrobe_DoorL");
        doorLGo.transform.SetParent(midWalkthroughWardrobe.transform, false);
        doorLGo.transform.localPosition = midWardrobeHingeL;
        doorLGo.transform.localRotation = Quaternion.identity;
        doorLGo.AddComponent<MeshFilter>().sharedMesh = midWardrobeDoorLMesh;
        var lr = doorLGo.AddComponent<MeshRenderer>();
        lr.sharedMaterials = new[] { wardrobeMat };
        lr.shadowCastingMode = ShadowCastingMode.On;
        lr.receiveShadows = true;

        // Right Door (North hinge, rotates -100 deg outward into Mid-South Bedroom)
        var doorRGo = new GameObject("MiSide_MidWardrobe_DoorR");
        doorRGo.transform.SetParent(midWalkthroughWardrobe.transform, false);
        doorRGo.transform.localPosition = midWardrobeHingeR;
        doorRGo.transform.localRotation = Quaternion.identity;
        doorRGo.AddComponent<MeshFilter>().sharedMesh = midWardrobeDoorRMesh;
        var rr = doorRGo.AddComponent<MeshRenderer>();
        rr.sharedMaterials = new[] { wardrobeMat };
        rr.shadowCastingMode = ShadowCastingMode.On;
        rr.receiveShadows = true;

        if (addColliders)
        {
            midWardrobeDoorLPivot = doorLGo.transform;
            midWardrobeDoorRPivot = doorRGo.transform;

            var bcL = doorLGo.AddComponent<BoxCollider>();
            bcL.center = midWardrobeDoorLColCenter;
            bcL.size = midWardrobeDoorLColSize;
            MidWardrobeDoorLCollider = bcL;

            var bcR = doorRGo.AddComponent<BoxCollider>();
            bcR.center = midWardrobeDoorRColCenter;
            bcR.size = midWardrobeDoorRColSize;
            MidWardrobeDoorRCollider = bcR;

            midWardrobeOpen = false;
            midWardrobeOpenT = 0f;
            cachedWardrobeAi = null;
        }
        Log?.Invoke("Installed interactive walkthrough MiSide Wardrobe over Mid-South West doorway (addColliders=" + addColliders + ").");
    }

    internal static void ToggleMidWalkthroughWardrobe()
    {
        if (midWardrobeDoorLPivot == null || midWardrobeDoorRPivot == null) return;
        midWardrobeOpen = !midWardrobeOpen;
    }

    internal static void TickWalkthroughWardrobe()
    {
        if (midWardrobeDoorLPivot == null || midWardrobeDoorRPivot == null) return;

        // Auto-open for Citlali (EnemyAIGranny or La Peace walking Citlali) when she approaches the walkthrough wardrobe from either side!
        if (!midWardrobeOpen)
        {
            Vector3 gp = Vector3.zero;
            bool hasCitlali = false;
            if (PlayerPrefs.GetInt("DiffData", 0) == 4)
            {
                hasCitlali = CitlaliLaPeace.TryGetPosition(out gp);
            }
            else
            {
                if (cachedWardrobeAi == null)
                    cachedWardrobeAi = Fast.Find<EnemyAIGranny>();
                if (cachedWardrobeAi != null && cachedWardrobeAi.gameObject.activeInHierarchy)
                {
                    gp = cachedWardrobeAi.transform.position;
                    hasCitlali = true;
                }
            }
            if (hasCitlali &&
                gp.y >= 19.5f && gp.y <= 25.0f &&
                gp.x >= -18.5f && gp.x <= -11.0f &&
                gp.z >= -13.2f && gp.z <= -7.6f)
            {
                if (Time.unscaledTime - midWardrobeLastAiOpenAt > 1.5f)
                {
                    midWardrobeOpen = true;
                    midWardrobeLastAiOpenAt = Time.unscaledTime;
                }
            }
        }

        float target = midWardrobeOpen ? 1f : 0f;
        float dt = Mathf.Min(Time.deltaTime, 0.05f);
        if (Mathf.Abs(midWardrobeOpenT - target) > 0.0005f)
        {
            midWardrobeOpenT = Mathf.MoveTowards(midWardrobeOpenT, target, dt / 0.36f);
            float s = midWardrobeOpenT * midWardrobeOpenT * (3f - 2f * midWardrobeOpenT);
            float angle = 92f * s;
            midWardrobeDoorLPivot.localRotation = Quaternion.Euler(0f, angle, 0f);
            midWardrobeDoorRPivot.localRotation = Quaternion.Euler(0f, -angle, 0f);
        }
    }

    private static void CreateSealedClosetDoorway()
    {
        if (sealedClosetWall != null) return;
        sealedClosetWall = new GameObject("MiSide_SealedClosetDoorway");
        sealedClosetWall.transform.position = Vector3.zero;
        sealedClosetWall.transform.rotation = Quaternion.identity;

        // Solid wall BoxCollider blocking Player & thrown objects completely across X=[-19.54..-16.77], Z=[-1.82..-1.52]
        var bc = sealedClosetWall.AddComponent<BoxCollider>();
        bc.center = new Vector3(-18.155f, 23.45f, -1.67f);
        bc.size = new Vector3(3.10f, 6.80f, 0.52f);

        // Carving NavMeshObstacle blocking Citlali's NavMeshAgent cleanly from pathing through the sealed wall!
        var navObs = sealedClosetWall.AddComponent<NavMeshObstacle>();
        navObs.shape = NavMeshObstacleShape.Box;
        navObs.center = new Vector3(-18.155f, 22.50f, -1.67f);
        navObs.size = new Vector3(3.25f, 5.40f, 0.96f);
        navObs.carving = true;
        navObs.carveOnlyStationary = false;

        Log?.Invoke("Sealed West-North bedroom closet doorway into a solid wall (BoxCollider + carving NavMeshObstacle).");
    }

    private static void CreateSealedBackdoorWall()
    {
        if (sealedBackdoorWall != null) return;
        sealedBackdoorWall = new GameObject("MiSide_SealedBackdoorWall");
        sealedBackdoorWall.transform.position = Vector3.zero;
        sealedBackdoorWall.transform.rotation = Quaternion.identity;

        // Solid wall BoxCollider blocking Player & thrown objects completely across old Backdoor Z=[-9.15..-5.35], X=[19.46..20.18]
        var bc = sealedBackdoorWall.AddComponent<BoxCollider>();
        bc.center = new Vector3(19.82f, 16.65f, -7.25f);
        bc.size = new Vector3(0.72f, 6.80f, 3.80f);

        // Carving NavMeshObstacle blocking Citlali's NavMeshAgent cleanly from pathing through the sealed East wall!
        var navObs = sealedBackdoorWall.AddComponent<NavMeshObstacle>();
        navObs.shape = NavMeshObstacleShape.Box;
        navObs.center = new Vector3(19.82f, 16.35f, -7.25f);
        navObs.size = new Vector3(0.92f, 6.20f, 4.00f);
        navObs.carving = true;
        navObs.carveOnlyStationary = false;

        // Replace Granny's BackYard renderer with doorframe-free mesh (drops the 28 wooden Backdoor frame triangles poking into X=19.525)
        if (backyardCleanMesh != null && backyardCleanGo == null)
        {
            int activeHandle = SceneManager.GetActiveScene().handle;
            foreach (var obj in Resources.FindObjectsOfTypeAll(Il2CppType.Of<MeshRenderer>()))
            {
                var mr = obj.TryCast<MeshRenderer>();
                if (mr == null || mr.gameObject == null || mr.gameObject.scene.handle != activeHandle) continue;
                if (!string.Equals(mr.gameObject.name, "BackYard", StringComparison.Ordinal)) continue;
                backyardOrigRenderer = mr;
                var origMats = mr.sharedMaterials;
                mr.enabled = false;
                backyardCleanGo = new GameObject("MiSide_BackYardClean") { layer = mr.gameObject.layer };
                backyardCleanGo.transform.position = Vector3.zero;
                backyardCleanGo.transform.rotation = Quaternion.identity;
                backyardCleanGo.transform.localScale = Vector3.one;
                backyardCleanGo.AddComponent<MeshFilter>().sharedMesh = backyardCleanMesh;
                var cleanMr = backyardCleanGo.AddComponent<MeshRenderer>();
                cleanMr.sharedMaterials = origMats;
                cleanMr.shadowCastingMode = mr.shadowCastingMode;
                cleanMr.receiveShadows = mr.receiveShadows;
                break;
            }
        }

        Log?.Invoke("Sealed F1_Dining_SE Backdoor doorway into a solid East wall (BoxCollider + carving NavMeshObstacle + doorframeRemoved=" + (backyardCleanGo != null) + ").");
    }

    private static void CreateCappieDining(bool addColliders)
    {
        if (cappieDiningMesh == null || cappieDiningMatNames == null) return;
        var mats = new Material[cappieDiningMatNames.Length];
        for (int i = 0; i < mats.Length; i++)
        {
            if (!Materials.TryGetValue(cappieDiningMatNames[i], out mats[i]) || mats[i] == null)
            {
                Log?.Invoke("WARNING: Missing Cappie dining material: " + cappieDiningMatNames[i]);
                mats[i] = Materials["RoomWall Mila"];
            }
        }
        cappieDining = new GameObject("MiSide_CappieDining");
        cappieDining.transform.position = Vector3.zero;
        cappieDining.transform.rotation = Quaternion.identity;
        cappieDining.AddComponent<MeshFilter>().sharedMesh = cappieDiningMesh;
        var r = cappieDining.AddComponent<MeshRenderer>();
        r.sharedMaterials = mats;
        r.shadowCastingMode = ShadowCastingMode.On;
        r.receiveShadows = true;
        if (!addColliders) return;

        AddBoxColliders(cappieDining, "MiSide_CappieDining_Col_", cappieDiningColCenters, cappieDiningColSizes);

        int activeHandle = SceneManager.GetActiveScene().handle;
        int disabledCols = 0, hiddenObjs = 0, hiddenRends = 0, relocated = 0;
        var movedIds = new HashSet<int>();
        foreach (var obj in Resources.FindObjectsOfTypeAll(Il2CppType.Of<Transform>()))
        {
            var tf = obj.TryCast<Transform>();
            if (tf == null || tf.gameObject.scene.handle != activeHandle) continue;
            string nm = tf.name;
            Vector3 p = tf.position;

            // Strictly inside Floor 1 SE Dining / Backyard-Door Room: X in [-0.5..21.5], Y in [12.5..20.2], Z in [-13.4..-1.0]
            if (p.x < -0.5f || p.x > 21.5f || p.y < 12.5f || p.y > 20.2f || p.z < -13.4f || p.z > -1.0f)
                continue;

            // 1) Completely remove Backdoor & outdoor sound fade triggers at the sealed East wall
            if (nm == "BackyardDoorParent" || nm == "TriggerSoundFadeInToOut2" || nm == "TriggerSoundFadeOutToIn2")
            {
                if (tf.gameObject.activeSelf)
                {
                    tf.gameObject.SetActive(false);
                    HiddenOldLivingObjects.Add(tf.gameObject);
                    hiddenObjs++;
                }
                continue;
            }

            // 2) Hide old Vitrin cabinet doors under VardagsrumFurniture + old small round table LitetBordVR
            if (((nm == "VitrinDoorL" || nm == "VitrinDoorR") && tf.parent != null && tf.parent.name == "VardagsrumFurniture") ||
                nm == "LitetBordVR" || nm == "SpawnPosBordVardR")
            {
                if (tf.gameObject.activeSelf)
                {
                    tf.gameObject.SetActive(false);
                    HiddenOldLivingObjects.Add(tf.gameObject);
                    hiddenObjs++;
                }
                continue;
            }

            // 3) Hide old rusty WallLamp (20) meshes & colliders on NE wall (keep BulbLight warm glow alive!)
            if (nm == "WallLamp (20)")
            {
                foreach (var mr in tf.GetComponentsInChildren<MeshRenderer>(true))
                    if (mr != null && mr.enabled) { mr.enabled = false; HiddenOldLivingRenderers.Add(mr); hiddenRends++; }
                foreach (var c in tf.GetComponentsInChildren<Collider>(true))
                    if (c != null && c.enabled) { c.enabled = false; DisabledOldLivingColliders.Add(c); disabledCols++; }
                continue;
            }

            // 4) Relocate Back Hallway TB2 Teddy piece onto NW dining table surface (PL1..5 items are placed by MiSideItemPresets)
            if (movedIds.Contains(tf.GetInstanceID())) continue;
            if (nm == "TB2" && IsUnderAncestor(tf, "TBplace3"))
            {
                movedIds.Add(tf.GetInstanceID());
                ShiftedLivingItems.Add(new ShiftedProp { Transform = tf, OriginalLocalPosition = tf.localPosition });
                SnapCabinetPickup(tf, new Vector3(3.20f, 14.66f, -11.83f), 14.615f, 0f);
                relocated++;
            }
        }

        Log?.Invoke("Installed Cappie's Living Room decor in F1_Dining_SE (mats=" + cappieDiningMatNames.Length +
            ", cols=" + (cappieDiningColCenters != null ? cappieDiningColCenters.Length : 0) +
            ", disabledCols=" + disabledCols + ", hiddenObjs=" + hiddenObjs +
            ", hiddenRends=" + hiddenRends + ", relocatedItems=" + relocated + ").");
    }

    private static void LoadBrokenFloorPayloads(string path)
    {
        if (!File.Exists(path)) return;
        using (var reader = CitlaliAnimExtras.OpenPayloadReader(path))
        {
            if (System.Text.Encoding.ASCII.GetString(reader.ReadBytes(8)) != "MIBRK001")
                throw new InvalidDataException("miside-broken-floor.bin header mismatch");
            int count = reader.ReadInt32();
            for (int i = 0; i < count; i++)
            {
                int nlen = reader.ReadInt32();
                string nm = System.Text.Encoding.UTF8.GetString(reader.ReadBytes(nlen));
                BrokenFloorMeshes[nm] = ReadBinMesh(reader, "MiSide_BrokenFloor_" + nm);
            }
        }
        Log?.Invoke("Loaded " + BrokenFloorMeshes.Count + " retextured collapsible ceiling/floor pieces.");
    }

    internal static void TickLampStartupStability()
    {
        if (lampSettleFrames <= 0) return;
        lampSettleFrames--;
        for (int i = 0; i < SettlingLamps.Count; i++)
        {
            var l = SettlingLamps[i];
            if (l == null || l.Tf == null) continue;
            l.Tf.position = l.Pos;
            l.Tf.rotation = l.Rot;
            if (l.Rb != null)
            {
                l.Rb.centerOfMass = l.CenterOfMass;
                if (!l.Rb.isKinematic)
                {
                    l.Rb.velocity = Vector3.zero;
                    l.Rb.angularVelocity = Vector3.zero;
                }
                l.Rb.position = l.Pos;
                l.Rb.rotation = l.Rot;
                l.Rb.Sleep();
            }
        }
    }

    private static void ReplaceKnockableFloorLamps()
    {
        floorLampsReplaced = true;
        if (floorLampMesh == null || !Materials.TryGetValue("BigLamp", out var lampMat) || lampMat == null) return;
        int activeHandle = SceneManager.GetActiveScene().handle;
        int swapped = 0;
        // Place RumBVLampa cleanly clear of the sofa corner (-11.80, 13.285, 1.35) and LampaSR2 near
        // the Mid Bedroom South window (-8.65, 20.135, -10.95) — flush on floor + 0.015 clearance!
        Vector3 posLampaSR2 = new Vector3(-8.65f, 20.135f, -10.95f);
        Vector3 posRumBVLampa = new Vector3(-11.80f, 13.285f, 1.35f);
        Vector3 posAtticLamp = new Vector3(5.81f, 26.948f, 8.195f);
        Quaternion uprightLampRot = Quaternion.Euler(-90f, 0f, 0f);

        foreach (var obj in Resources.FindObjectsOfTypeAll(Il2CppType.Of<Transform>()))
        {
            var tf = obj.TryCast<Transform>();
            if (tf == null || tf.gameObject.scene.handle != activeHandle) continue;
            string nm = tf.name;
            if (nm == "SPLampaSR2")
            {
                tf.position = posLampaSR2;
                tf.rotation = uprightLampRot;
                continue;
            }
            if (nm == "SPLampaRumBV")
            {
                tf.position = posRumBVLampa;
                tf.rotation = uprightLampRot;
                continue;
            }
            if (nm != "LampaVR" && nm != "RumBVLampa" && nm != "LampaSR2" && nm != "ManikinDoll") continue;

            if (nm == "LampaSR2")
            {
                tf.position = posLampaSR2;
                tf.rotation = uprightLampRot;
            }
            else if (nm == "RumBVLampa")
            {
                tf.position = posRumBVLampa;
                tf.rotation = uprightLampRot;
            }
            else if (nm == "LampaVR")
            {
                tf.rotation = uprightLampRot;
            }
            else if (nm == "ManikinDoll")
            {
                // Image 8: Completely remove the Attic floor lamp / mannequin!
                if (tf.gameObject.activeSelf) tf.gameObject.SetActive(false);
                continue;
            }

            // CRITICAL FIX (Images 1 & 2): In native Granny, the lamp's CapsuleCollider extended BELOW the flat
            // BoxCollider base (min.z = -0.05 vs BoxCol min.z = +0.16), balancing the tall lamp on a rounded marble!
            // Rebuild BOTH colliders on ALL 4 lamps so the wide flat BoxCollider sits strictly at z=0.0 while the
            // CapsuleCollider pole starts cleanly ABOVE z=2.0 (never touching the floor)!
            var baseCol = tf.GetComponent<BoxCollider>() ?? tf.gameObject.AddComponent<BoxCollider>();
            baseCol.enabled = true;
            baseCol.center = new Vector3(0f, 0f, 0.85f);
            baseCol.size = new Vector3(2.35f, 2.35f, 1.70f); // flat bottom strictly at z = 0.0!

            var poleCol = tf.GetComponent<CapsuleCollider>() ?? tf.gameObject.AddComponent<CapsuleCollider>();
            poleCol.enabled = true;
            poleCol.direction = 2;
            poleCol.radius = nm == "ManikinDoll" ? 0.58f : 0.65f;
            poleCol.height = nm == "ManikinDoll" ? 12.2f : 13.4f;
            poleCol.center = new Vector3(0f, 0f, nm == "ManikinDoll" ? 8.30f : 9.10f); // min.z >= +2.2 (NEVER touches floor!)

            var mf = tf.GetComponent<MeshFilter>();
            var mr = tf.GetComponent<MeshRenderer>();
            if (mf != null && mr != null)
            {
                mf.sharedMesh = floorLampMesh;
                mr.sharedMaterials = new[] { lampMat };
                if (tf.Find("MiSide_LampShadeCol") == null)
                {
                    var shadeColGo = new GameObject("MiSide_LampShadeCol");
                    shadeColGo.layer = tf.gameObject.layer;
                    shadeColGo.transform.SetParent(tf, false);
                    shadeColGo.transform.localPosition = Vector3.zero;
                    shadeColGo.transform.localRotation = Quaternion.identity;
                    shadeColGo.transform.localScale = Vector3.one;
                    var sbc = shadeColGo.AddComponent<BoxCollider>();
                    sbc.center = new Vector3(-1.12f, 0.55f, 13.75f);
                    sbc.size = new Vector3(2.65f, 2.45f, 3.85f);
                }
                var rb = tf.GetComponent<Rigidbody>();
                if (rb != null)
                {
                    rb.centerOfMass = new Vector3(0f, 0f, 1.2f);
                    rb.angularDrag = 0.35f;
                    if (!rb.isKinematic)
                    {
                        rb.velocity = Vector3.zero;
                        rb.angularVelocity = Vector3.zero;
                    }
                    rb.position = tf.position;
                    rb.rotation = tf.rotation;
                    rb.Sleep();
                    SettlingLamps.Add(new LampUprightHold { Tf = tf, Rb = rb, Pos = tf.position, Rot = tf.rotation, CenterOfMass = new Vector3(0f, 0f, 1.2f) });
                }
                swapped++;
            }
        }
        lampSettleFrames = Mathf.Max(lampSettleFrames, 8);
        Log?.Invoke("Replaced " + swapped + " knockable floor lamps (flat BoxCollider base at z=0, raised pole CapsuleCollider, low CoM, 8-frame upright settle).");
    }

    private static void ReplaceBrokenFloorPieces()
    {
        brokenFloorReplaced = true;
        if (BrokenFloorMeshes.Count == 0) return;
        if (!Materials.TryGetValue("RoomWall", out var ceilMat) ||
            !Materials.TryGetValue("HallFloor", out var atticMat) ||
            !Materials.TryGetValue("PlinthHall", out var edgeMat)) return;
        var mats = new[] { ceilMat, atticMat, edgeMat };
        int activeHandle = SceneManager.GetActiveScene().handle;
        int swapped = 0;
        foreach (var obj in Resources.FindObjectsOfTypeAll(Il2CppType.Of<MeshRenderer>()))
        {
            var mr = obj.TryCast<MeshRenderer>();
            if (mr == null || mr.gameObject.scene.handle != activeHandle) continue;
            if (!BrokenFloorMeshes.TryGetValue(mr.name, out var splitMesh) || splitMesh == null) continue;
            var mf = mr.GetComponent<MeshFilter>();
            if (mf == null) continue;
            mf.sharedMesh = splitMesh;
            mr.sharedMaterials = mats;
            swapped++;
        }
        Log?.Invoke("Retextured " + swapped + " collapsible foyer ceiling / attic floor pieces (BrokenP1..P4: bot=RoomWall, top=HallFloor, edge=PlinthHall).");
    }

    private static void PlayGrannyLockedDoorSound(Vector3 pos)
    {
        if (Time.unscaledTime - lastLockedSoundAt < 0.28f) return;
        lastLockedSoundAt = Time.unscaledTime;
        if (cachedLockedDoorClip == null)
        {
            var allClips = Resources.FindObjectsOfTypeAll(Il2CppType.Of<AudioClip>());
            if (allClips != null)
            {
                AudioClip fallback = null;
                for (int i = 0; i < allClips.Length; i++)
                {
                    var clip = allClips[i]?.TryCast<AudioClip>();
                    if (clip == null || string.IsNullOrEmpty(clip.name)) continue;
                    if (string.Equals(clip.name, "DoorLocked", StringComparison.OrdinalIgnoreCase))
                    {
                        cachedLockedDoorClip = clip;
                        break;
                    }
                    if (fallback == null && (string.Equals(clip.name, "DoorLocked 1", StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(clip.name, "DoorLocked2", StringComparison.OrdinalIgnoreCase)))
                    {
                        fallback = clip;
                    }
                }
                if (cachedLockedDoorClip == null) cachedLockedDoorClip = fallback;
            }
        }
        if (cachedLockedDoorClip != null)
            AudioSource.PlayClipAtPoint(cachedLockedDoorClip, pos, 1.0f);
    }

    private static void CreateDeskDrawers(bool addColliders)
    {
        if (deskDrawerDefs == null || deskDrawerDefs.Length == 0) return;

        deskDrawersRoot = new GameObject("MiSide_HouseDrawers");
        deskDrawersRoot.transform.position = Vector3.zero;
        deskDrawersRoot.transform.rotation = Quaternion.identity;
        DeskDrawers.Clear();
        DrawerAttachedItems.Clear();

        int spawned = 0;
        for (int i = 0; i < deskDrawerDefs.Length; i++)
        {
            var def = deskDrawerDefs[i];
            if (def == null || def.Mesh == null) continue;
            if (!string.IsNullOrEmpty(def.ThemeFilter))
            {
                if (def.ThemeFilter.StartsWith("west:", StringComparison.Ordinal))
                {
                    string req = def.ThemeFilter.Substring(5);
                    if (!string.Equals(currentWestTheme, req, StringComparison.OrdinalIgnoreCase))
                        continue;
                }
            }
            Material mat;
            if (!Materials.TryGetValue(def.MatName, out mat) || mat == null)
            {
                if (!Materials.TryGetValue("ComputerTable", out mat)) continue;
            }

            var go = new GameObject("MiSide_Drawer_" + def.Name);
            go.transform.SetParent(deskDrawersRoot.transform, false);
            go.transform.localPosition = def.ClosedPos;
            go.transform.localRotation = Quaternion.identity;
            go.AddComponent<MeshFilter>().sharedMesh = def.Mesh;
            var mr = go.AddComponent<MeshRenderer>();
            mr.sharedMaterials = new[] { mat };
            mr.shadowCastingMode = ShadowCastingMode.On;
            mr.receiveShadows = true;
            spawned++;

            if (addColliders)
            {
                // Front panel + handle collider for E-interaction (leaves open top unobstructed for picking up items inside!)
                var frontCol = go.AddComponent<BoxCollider>();
                frontCol.center = def.FrontColCenter;
                frontCol.size = def.FrontColSize;

                // Bottom tray floor slab collider so items rest solidly inside the open drawer
                var floorGo = new GameObject("FloorCol");
                floorGo.transform.SetParent(go.transform, false);
                var floorCol = floorGo.AddComponent<BoxCollider>();
                floorCol.center = def.FloorColCenter;
                floorCol.size = def.FloorColSize;

                DeskDrawers.Add(new DeskDrawerInstance
                {
                    Name = def.Name,
                    Transform = go.transform,
                    Collider = frontCol,
                    ClosedPos = def.ClosedPos,
                    OpenPos = def.ClosedPos + def.SlideDelta,
                    SlideDir = def.SlideDelta.sqrMagnitude > 1e-6f ? def.SlideDelta.normalized : Vector3.forward,
                    InnerFloorLocalPos = def.InnerFloorLocalPos,
                    InnerSize = def.InnerSize,
                    IsLocked = def.IsLocked,
                    IsOpen = false,
                    OpenT = 0f,
                    RattleT = 0f
                });
            }
        }
        Log?.Invoke("Installed " + spawned + " interactive house-wide drawers (addColliders=" + addColliders + ", locked=Player_LongTumb).");
    }

    private static void PlacePendingDrawerItemsForRoom(
        string roomLabel, List<Transform> pendingItems, string drawerPrefix,
        Vector3 fallbackBasePos, float fallbackSurfaceY)
    {
        if (pendingItems.Count == 0) return;

        // Collect all openable drawers in this bedroom (never locked Player_LongTumb_*), shuffled randomly!
        var roomDrawers = new List<DeskDrawerInstance>();
        for (int i = 0; i < DeskDrawers.Count; i++)
        {
            var d = DeskDrawers[i];
            if (!d.IsLocked && d.Name.StartsWith(drawerPrefix, StringComparison.Ordinal))
                roomDrawers.Add(d);
        }
        for (int i = roomDrawers.Count - 1; i > 0; i--)
        {
            int j = BedroomRng.Next(i + 1);
            var tmp = roomDrawers[i]; roomDrawers[i] = roomDrawers[j]; roomDrawers[j] = tmp;
        }

        // Place ACTIVE items first so active items always get first choice of clean, roomy drawers
        pendingItems.Sort((a, b) =>
        {
            int actA = (a != null && a.gameObject.activeInHierarchy) ? 0 : 1;
            int actB = (b != null && b.gameObject.activeInHierarchy) ? 0 : 1;
            return actA.CompareTo(actB);
        });

        var usedDrawers = new HashSet<DeskDrawerInstance>();
        int fallbackTopSlot = 0;
        int placedInDrawer = 0;

        for (int i = 0; i < pendingItems.Count; i++)
        {
            var tf = pendingItems[i];
            if (tf == null) continue;

            // Try to find an unused drawer in this room that comfortably fits this item laid flat!
            DeskDrawerInstance chosen = null;
            float chosenYaw = 0f;
            for (int di = 0; di < roomDrawers.Count; di++)
            {
                var cand = roomDrawers[di];
                if (usedDrawers.Contains(cand)) continue;
                // Align item's longest axis along drawer's wider horizontal axis (X if InnerSize.x >= InnerSize.z else Z)
                float yaw = cand.InnerSize.x >= cand.InnerSize.z ? 0f : 90f;
                Vector3 innerFloorW = cand.ClosedPos + cand.InnerFloorLocalPos;
                LayPickupFlatOnSurface(tf, innerFloorW + Vector3.up * 0.04f, innerFloorW.y, yaw);

                bool fits = true;
                if (tf.gameObject.activeInHierarchy && TryGetPickupBounds(tf, out var b))
                {
                    if (b.size.x > cand.InnerSize.x + 0.06f ||
                        b.size.z > cand.InnerSize.z + 0.06f ||
                        b.size.y > cand.InnerSize.y + 0.06f)
                        fits = false;
                }
                if (fits)
                {
                    chosen = cand;
                    chosenYaw = yaw;
                    break;
                }
            }

            if (chosen != null)
            {
                usedDrawers.Add(chosen);
                Vector3 innerFloorW = chosen.ClosedPos + chosen.InnerFloorLocalPos;
                LayPickupFlatOnSurface(tf, innerFloorW + Vector3.up * 0.04f, innerFloorW.y, chosenYaw);
                DrawerAttachedItems.Add(new DrawerAttachedItem
                {
                    Item = tf,
                    Drawer = chosen,
                    LastPos = tf.position,
                    Detached = false
                });
                placedInDrawer++;
                Log?.Invoke("Placed " + roomLabel + " item " + tf.name + " (active=" + tf.gameObject.activeInHierarchy + ") INSIDE drawer " + chosen.Name + " at " + tf.position);
            }
            else
            {
                // Oversized item -> rest cleanly on top of the room's LongTumb cabinet
                Vector3 fb = new Vector3(fallbackBasePos.x + (fallbackTopSlot++) * 0.85f, fallbackBasePos.y, fallbackBasePos.z);
                LayPickupFlatOnSurface(tf, fb, fallbackSurfaceY, 0f);
                Log?.Invoke(roomLabel + " item " + tf.name + " too large for drawers -> placed on top at " + tf.position);
            }
        }
        pendingItems.Clear();
        Log?.Invoke(roomLabel + " drawer placement complete: insideDrawers=" + placedInDrawer + ", onTopFallback=" + fallbackTopSlot);
    }

    private static void LockRandomMidWestDrawers()
    {
        // Lock 6 random drawers across Mid-South (next to Player) and West-North (end of hallway/stairs),
        // guaranteeing AT LEAST 1 of those 6 locked drawers holds an active item!
        var pool = new List<DeskDrawerInstance>();
        for (int i = 0; i < DeskDrawers.Count; i++)
        {
            var d = DeskDrawers[i];
            if (!d.IsLocked && (d.Name.StartsWith("Mid_", StringComparison.Ordinal) ||
                                d.Name.StartsWith("West_", StringComparison.Ordinal)))
                pool.Add(d);
        }
        if (pool.Count == 0) return;

        var activeItemDrawers = new List<DeskDrawerInstance>();
        var anyItemDrawers = new List<DeskDrawerInstance>();
        var seenActive = new HashSet<DeskDrawerInstance>();
        var seenAny = new HashSet<DeskDrawerInstance>();
        for (int i = 0; i < DrawerAttachedItems.Count; i++)
        {
            var att = DrawerAttachedItems[i];
            if (att == null || att.Drawer == null || att.Item == null) continue;
            if (!pool.Contains(att.Drawer)) continue;
            if (seenAny.Add(att.Drawer)) anyItemDrawers.Add(att.Drawer);
            if (att.Item.gameObject.activeInHierarchy && seenActive.Add(att.Drawer))
                activeItemDrawers.Add(att.Drawer);
        }

        var lockedSet = new HashSet<DeskDrawerInstance>();
        var guaranteedSource = activeItemDrawers.Count > 0 ? activeItemDrawers : anyItemDrawers;
        if (guaranteedSource.Count > 0)
        {
            var guaranteed = guaranteedSource[BedroomRng.Next(guaranteedSource.Count)];
            lockedSet.Add(guaranteed);
        }

        // Shuffle remaining pool and pick until 6 drawers are locked
        var remaining = new List<DeskDrawerInstance>();
        for (int i = 0; i < pool.Count; i++)
            if (!lockedSet.Contains(pool[i])) remaining.Add(pool[i]);
        for (int i = remaining.Count - 1; i > 0; i--)
        {
            int j = BedroomRng.Next(i + 1);
            var tmp = remaining[i]; remaining[i] = remaining[j]; remaining[j] = tmp;
        }
        for (int i = 0; i < remaining.Count && lockedSet.Count < 6; i++)
            lockedSet.Add(remaining[i]);

        var sb = new System.Text.StringBuilder();
        foreach (var d in lockedSet)
        {
            d.IsLocked = true;
            d.IsBookUnlockable = true;
            if (sb.Length > 0) sb.Append(", ");
            sb.Append(d.Name);
            if (seenActive.Contains(d)) sb.Append("[ITEM]");
        }
        Log?.Invoke("Locked " + lockedSet.Count + " random Mid/West bedroom drawers (unlockable by placing Book): " + sb);
    }

    private static void UnlockBookLockedDrawers()
    {
        int unlocked = 0;
        for (int i = 0; i < DeskDrawers.Count; i++)
        {
            var d = DeskDrawers[i];
            if (d.IsBookUnlockable)
            {
                d.IsLocked = false;
                d.IsBookUnlockable = false;
                unlocked++;
            }
        }
        Log?.Invoke("Book placed -> unlocked " + unlocked + " locked bedroom drawers.");
    }

    private static void SuppressMomHierarchy(GameObject root)
    {
        if (root == null) return;
        foreach (var r in root.GetComponentsInChildren<Renderer>(true))
            if (r != null && r.enabled) r.enabled = false;
        foreach (var c in root.GetComponentsInChildren<Collider>(true))
            if (c != null && c.enabled) c.enabled = false;
        foreach (var a in root.GetComponentsInChildren<AudioSource>(true))
        {
            if (a == null) continue;
            if (a.isPlaying) a.Stop();
            if (a.enabled) a.enabled = false;
        }
        foreach (var nav in root.GetComponentsInChildren<NavMeshObstacle>(true))
            if (nav != null && nav.enabled) nav.enabled = false;
    }

    private static readonly HashSet<string> RemovedUnusedItemNames = new HashSet<string>(StringComparer.Ordinal)
    {
        // 1. Engine part
        "Topplock_PL1", "Topplock_PL2", "Topplock_PL3", "Topplock_PL4", "Topplock_PL5",
        // 2. Freeze trap
        "FreezeTrap",
        // 3. Orange Cogwheel
        "Kugg1ObjectPL1", "Kugg1ObjectPL2", "Kugg1ObjectPL3", "Kugg1ObjectPL4", "Kugg1ObjectPL5",
        // 4. Pepper Spray
        "PepperSpray",
        // 5. Red Cogwheel
        "Kugg2ObjectPL1", "Kugg2ObjectPL2", "Kugg2ObjectPL3", "Kugg2ObjectPL4", "Kugg2ObjectPL5",
        // 6. Playhouse key
        "playHouseKeyPL1", "playHouseKeyPL2", "playHouseKeyPL3", "playHouseKeyPL4", "playHouseKeyPL5",
        // 7. Rusty Padlock Key
        "RustyPadlockKey_PL1", "RustyPadlockKey_PL2", "RustyPadlockKey_PL3", "RustyPadlockKey_PL4", "RustyPadlockKey_PL5",
        // 8. Spark Plug
        "SparkPlug_PL1", "SparkPlug_PL2", "SparkPlug_PL3", "SparkPlug_PL4", "SparkPlug_PL5",
        // 9. Spider Key
        "SpiderKey",
        // 10. Wheel Crank
        "WheelCrank_PL1", "WheelCrank_PL2", "WheelCrank_PL3", "WheelCrank_PL4", "WheelCrank_PL5",
        // 11. Car Battery
        "CarBattery_PL1", "CarBattery_PL2", "CarBattery_PL3", "CarBattery_PL4", "CarBattery_PL5",
        // 12. Wrench
        "Wrench_PL1", "Wrench_PL2", "Wrench_PL3", "Wrench_PL4", "Wrench_PL5",
        // 13. Buggy Attic Vase (HDR Bloom artifact)
        "Vas2"
    };
    private static readonly List<GameObject> CachedRemovedUnusedItems = new List<GameObject>();
    private static bool unusedItemsRemoved;
    private static Transform cachedAmmoSovrumTf;
    private static Transform cachedAmmoTvTf;
    private static Transform cachedAmmoVind2Tf;
    private static bool ammoSovrumSeated;
    private static bool ammoMoreScanned;
    private static bool ammoTvChecked;
    private static bool ammoVind2Checked;

    private static void SeatAmmoGroupOnSurface(Transform grp, float surfaceY)
    {
        if (grp == null || !grp.gameObject.activeInHierarchy) return;
        Renderer[] rends = grp.GetComponentsInChildren<Renderer>(true);
        bool hasB = false;
        Bounds b = default(Bounds);
        if (rends != null)
        {
            for (int i = 0; i < rends.Length; i++)
            {
                var r = rends[i];
                if (r == null || !r.enabled || !r.gameObject.activeInHierarchy) continue;
                if (!hasB) { b = r.bounds; hasB = true; }
                else b.Encapsulate(r.bounds);
            }
        }
        if (hasB && b.size.y > 0.005f)
            grp.position += new Vector3(0f, (surfaceY + 0.005f) - b.min.y, 0f);
    }

    private static void EnsureAmmoGroupNotFloating(Transform grp)
    {
        if (grp == null || !grp.gameObject.activeInHierarchy) return;
        Renderer[] rends = grp.GetComponentsInChildren<Renderer>(true);
        bool hasB = false;
        Bounds b = default(Bounds);
        if (rends != null)
        {
            for (int i = 0; i < rends.Length; i++)
            {
                var r = rends[i];
                if (r == null || !r.enabled || !r.gameObject.activeInHierarchy) continue;
                if (!hasB) { b = r.bounds; hasB = true; }
                else b.Encapsulate(r.bounds);
            }
        }
        if (!hasB || b.size.y <= 0.005f) return;

        // Raycast down from the group center; if there is >0.22u empty air beneath it, snap flush onto the solid surface below!
        Vector3 origin = new Vector3(b.center.x, b.min.y + 0.15f, b.center.z);
        var hits = Physics.RaycastAll(origin, Vector3.down, 4.0f, ~((1 << 2) | (1 << 8) | (1 << 10)), QueryTriggerInteraction.Ignore);
        float bestY = float.MinValue;
        bool found = false;
        if (hits != null)
        {
            for (int i = 0; i < hits.Length; i++)
            {
                var h = hits[i];
                if (h.collider == null || h.collider.isTrigger) continue;
                if (h.collider.transform == grp || h.collider.transform.IsChildOf(grp)) continue;
                if (h.normal.y < 0.70f) continue;
                if (h.point.y > b.min.y + 0.08f) continue;
                if (h.point.y > bestY) { bestY = h.point.y; found = true; }
            }
        }
        if (found && (b.min.y - bestY) > 0.22f)
        {
            grp.position += new Vector3(0f, (bestY + 0.005f) - b.min.y, 0f);
            Log?.Invoke("[ShotgunAmmo] Snapped floating " + grp.name + " down onto surface Y=" + bestY.ToString("F2") + ".");
        }
    }

    private static void TickShotgunAmmoPlacement()
    {
        if (!ammoMoreScanned)
        {
            ammoMoreScanned = true;
            int activeHandle = SceneManager.GetActiveScene().handle;
            foreach (var obj in Resources.FindObjectsOfTypeAll(Il2CppType.Of<Transform>()))
            {
                var tf = obj?.TryCast<Transform>();
                if (tf == null || tf.gameObject == null || tf.gameObject.scene.handle != activeHandle) continue;
                if (tf.name == "AmmoSovrum" && cachedAmmoSovrumTf == null)
                {
                    cachedAmmoSovrumTf = tf;
                    tf.position = new Vector3(-8.70f, 21.74f, -2.45f);
                }
                else if (tf.name == "Ammo_TV") cachedAmmoTvTf = tf;
                else if (tf.name == "AmmoVind2") cachedAmmoVind2Tf = tf;
            }
        }

        if (!ammoSovrumSeated && cachedAmmoSovrumTf != null && cachedAmmoSovrumTf.gameObject.activeInHierarchy)
        {
            ammoSovrumSeated = true;
            cachedAmmoSovrumTf.position = new Vector3(-8.70f, 21.74f, -2.45f);
            SeatAmmoGroupOnSurface(cachedAmmoSovrumTf, 21.64f);
            Log?.Invoke("[ShotgunAmmo] Seated AmmoSovrum flush on Mid-South white dresser top (Y=21.64).");
        }
        if (!ammoTvChecked && cachedAmmoTvTf != null && cachedAmmoTvTf.gameObject.activeInHierarchy)
        {
            ammoTvChecked = true;
            EnsureAmmoGroupNotFloating(cachedAmmoTvTf);
        }
        if (!ammoVind2Checked && cachedAmmoVind2Tf != null && cachedAmmoVind2Tf.gameObject.activeInHierarchy)
        {
            ammoVind2Checked = true;
            EnsureAmmoGroupNotFloating(cachedAmmoVind2Tf);
        }
    }

    private static void SuppressRemovedUnusedItems()
    {
        for (int i = 0; i < CachedRemovedUnusedItems.Count; i++)
        {
            var go = CachedRemovedUnusedItems[i];
            if (go == null) continue;
            if (go.activeSelf)
            {
                foreach (var r in go.GetComponentsInChildren<Renderer>(true))
                    if (r != null && r.enabled) r.enabled = false;
                foreach (var c in go.GetComponentsInChildren<Collider>(true))
                    if (c != null && c.enabled) c.enabled = false;
                var rb = go.GetComponent<Rigidbody>();
                if (rb != null && !rb.isKinematic) rb.isKinematic = true;
                go.SetActive(false);
            }
        }
    }

    private static bool IsExtraLocksActive()
    {
        if (PlayerPrefs.GetInt(MiSideUIExtras.PrefExtraLocksCached, 0) == 1) return true;
        var p = Fast.Find<PickUp>();
        if (p != null && p.extremeLockOn != null && p.extremeLockOn.activeInHierarchy) return true;
        return false;
    }

    internal static bool IsPresetsReady =>
        Replacements.Count > 0 && deskDrawersRoot != null && crazyBasementDecor != null && cappieDining != null;
    internal static bool IsCrazyCageChainedPublic => crazyCageChained;
    internal static bool IsExtraLocksActivePublic() => IsExtraLocksActive();
    internal static bool IsRemovedUnusedItemNamePublic(string nm, bool extraLocksActive) =>
        IsRemovedUnusedItemName(nm, extraLocksActive);

    private static bool IsRemovedUnusedItemName(string nm, bool extraLocksActive)
    {
        if (RemovedUnusedItemNames.Contains(nm)) return true;
        if (!extraLocksActive && (nm.StartsWith("ChainCutter_PL", StringComparison.Ordinal) ||
                                  nm.StartsWith("BatteryPL", StringComparison.Ordinal) ||
                                  nm.StartsWith("Battery_PL", StringComparison.Ordinal)))
            return true;
        return false;
    }

    private static void SetupRemovedUnusedItems()
    {
        if (unusedItemsRemoved) return;
        int activeHandle = SceneManager.GetActiveScene().handle;
        bool extraLocksOn = IsExtraLocksActive();
        CachedRemovedUnusedItems.Clear();
        var seenIds = new HashSet<int>();
        foreach (var obj in Resources.FindObjectsOfTypeAll(Il2CppType.Of<Transform>()))
        {
            var tf = obj?.TryCast<Transform>();
            if (tf == null || tf.gameObject == null || tf.gameObject.scene.handle != activeHandle) continue;
            // Disable Car Gas Tank (E) interaction inside the Garage car trunk
            // (keep Baklucka trunk lid, trunk pickups, and Bensindunk gasoline can pickup intact!).
            if (tf.name == "FuelTankCollider" || tf.name == "BensintankLock")
            {
                tf.gameObject.tag = "Untagged";
                foreach (var c in tf.GetComponentsInChildren<Collider>(true))
                    if (c != null && c.enabled) c.enabled = false;
                if (tf.name == "FuelTankCollider")
                    tf.gameObject.layer = 0;
                continue;
            }
            if (tf.name == "FuelTankRay" || tf.name == "FillFuelText" ||
                tf.name == "FillFuelTextHolder" || tf.name == "FuelMeter" || tf.name == "FuelMeterBG")
            {
                if (tf.gameObject.activeSelf) tf.gameObject.SetActive(false);
                continue;
            }
            if (!IsRemovedUnusedItemName(tf.name, extraLocksOn)) continue;
            // Never disable player hand-hold visual proxies or UI/car/playhouse fixed mechanisms!
            if (IsUnderAncestor(tf, "HandHoldObjects") || IsUnderAncestor(tf, "ShootGunButtonParent") ||
                IsUnderAncestor(tf, "Car") || IsUnderAncestor(tf, "LekhusToyLock"))
                continue;
            var go = tf.gameObject;
            if (!seenIds.Add(go.GetInstanceID())) continue;
            foreach (var r in go.GetComponentsInChildren<Renderer>(true))
                if (r != null && r.enabled) r.enabled = false;
            foreach (var c in go.GetComponentsInChildren<Collider>(true))
                if (c != null && c.enabled) c.enabled = false;
            var rb = go.GetComponent<Rigidbody>();
            if (rb != null && !rb.isKinematic) rb.isKinematic = true;
            if (go.activeSelf) go.SetActive(false);
            CachedRemovedUnusedItems.Add(go);
        }
        unusedItemsRemoved = true;
        Log?.Invoke("Removed " + CachedRemovedUnusedItems.Count + " unused item world pickups (extraLocks=" + extraLocksOn + ").");
    }

    // ---- Player Bedroom Vase (Vas & VasHand) -> Diluc Wine Bottle (wine.blend / miside-wine-vase.bin) ----
    private static bool wineVaseLoadAttempted;
    private static Mesh wineVaseMesh;
    private static Texture2D wineVaseLabelTex;
    private static Material[] wineVaseMats;
    private static bool wineVaseApplied;
    private static bool winePrefabsPatched;
    private static InventoryController cachedWineInv;
    private static bool lastHadWineVase;
    private static bool wineDropPending;
    private static float wineDropTimer;
    private static Rigidbody wineTrackedRb;
    private static float winePrevVelY;
    private static bool wineSeenFalling;
    private static Vector3 wineDropFallbackPos;
    private static AudioClip cachedVasOnFloorClip;
    private static bool vasOnFloorLookupDone;
    private static readonly HashSet<int> AppliedWineInstanceIds = new HashSet<int>();

    private static unsafe bool EnsureWineVaseLoaded()
    {
        if (wineVaseLoadAttempted) return wineVaseMesh != null;
        wineVaseLoadAttempted = true;
        string path = Path.Combine(Paths.PluginPath, "CitlaliMod", "miside-wine-vase.bin");
        if (!File.Exists(path) || CitlaliAnimExtras.MModelOpen == null)
        {
            Log?.Invoke("[WineVase] Missing payload: " + path);
            return false;
        }
        try
        {
            using (var r = (BinaryReader)CitlaliAnimExtras.MModelOpen.Invoke(null, new object[] { path }))
            {
                if (System.Text.Encoding.ASCII.GetString(r.ReadBytes(8)) != "MIWVS001")
                    throw new InvalidDataException("Bad MIWVS001 header");
                int tw = r.ReadInt32(), th = r.ReadInt32(), tlen = r.ReadInt32();
                byte[] rgba = r.ReadBytes(tlen);
                // Composite transparent label background over burgundy bottle glass color so DrawWorld never shows a white/black box!
                const float bgR = 0.28f * 255f, bgG = 0.045f * 255f, bgB = 0.065f * 255f;
                for (int p = 0; p + 3 < rgba.Length; p += 4)
                {
                    float a = rgba[p + 3] / 255f;
                    rgba[p]     = (byte)Mathf.Clamp(Mathf.RoundToInt(rgba[p] * a + bgR * (1f - a)), 0, 255);
                    rgba[p + 1] = (byte)Mathf.Clamp(Mathf.RoundToInt(rgba[p + 1] * a + bgG * (1f - a)), 0, 255);
                    rgba[p + 2] = (byte)Mathf.Clamp(Mathf.RoundToInt(rgba[p + 2] * a + bgB * (1f - a)), 0, 255);
                    rgba[p + 3] = 255;
                }
                wineVaseLabelTex = new Texture2D(tw, th, TextureFormat.RGBA32, false)
                {
                    name = "MiSide_WineVaseLabelTex",
                    wrapMode = TextureWrapMode.Clamp,
                    filterMode = FilterMode.Bilinear,
                    anisoLevel = 4,
                    hideFlags = HideFlags.HideAndDontSave
                };
                fixed (byte* ptr = rgba)
                    wineVaseLabelTex.LoadRawTextureData((IntPtr)ptr, rgba.Length);
                wineVaseLabelTex.Apply(false, false);

                int vc = r.ReadInt32();
                var pos = new Vector3[vc];
                var nor = new Vector3[vc];
                var uv = new Vector2[vc];
                for (int i = 0; i < vc; i++) pos[i] = new Vector3(r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
                for (int i = 0; i < vc; i++) nor[i] = new Vector3(r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
                for (int i = 0; i < vc; i++) uv[i] = new Vector2(r.ReadSingle(), r.ReadSingle());
                int smc = r.ReadInt32();
                wineVaseMesh = new Mesh { name = "MiSide_WineBottleVaseMesh", hideFlags = HideFlags.HideAndDontSave };
                wineVaseMesh.vertices = pos;
                wineVaseMesh.normals = nor;
                wineVaseMesh.uv = uv;
                wineVaseMesh.subMeshCount = smc;
                for (int s = 0; s < smc; s++)
                {
                    int ic = r.ReadInt32();
                    var idx = new int[ic];
                    for (int k = 0; k < ic; k++) idx[k] = r.ReadInt32();
                    wineVaseMesh.SetTriangles(idx, s);
                }
                wineVaseMesh.RecalculateBounds();
            }

            Material MakeWineMat(Texture2D tex, Color col, float gloss, bool doubleSided, string nm)
            {
                var sh = Shader.Find("Standard") ?? (DrawWorldTemplate != null ? DrawWorldTemplate.shader : Shader.Find("Unlit/Texture"));
                var m = DrawWorldTemplate != null ? new Material(DrawWorldTemplate) : new Material(sh);
                m.name = nm;
                m.hideFlags = HideFlags.HideAndDontSave;
                Texture2D useTex = tex != null ? tex : Texture2D.whiteTexture;
                if (m.HasProperty("_MainTex")) { m.SetTexture("_MainTex", useTex); m.SetTextureScale("_MainTex", Vector2.one); m.SetTextureOffset("_MainTex", Vector2.zero); }
                if (m.HasProperty("_BaseMap")) m.SetTexture("_BaseMap", useTex);
                if (m.HasProperty("_BumpMap")) m.SetTexture("_BumpMap", null);
                if (m.HasProperty("_EmissionMap")) m.SetTexture("_EmissionMap", null);
                if (m.HasProperty("_EmissionColor")) m.SetColor("_EmissionColor", Color.black);
                if (m.HasProperty("_Emission")) m.SetFloat("_Emission", 0f);
                m.DisableKeyword("_EMISSION");
                if (m.HasProperty("_Color")) m.SetColor("_Color", col);
                if (m.HasProperty("_BaseColor")) m.SetColor("_BaseColor", col);
                if (m.HasProperty("_Glossiness")) m.SetFloat("_Glossiness", gloss);
                if (m.HasProperty("_Metallic")) m.SetFloat("_Metallic", 0.08f);
                if (doubleSided && m.HasProperty("_Cull")) m.SetInt("_Cull", 0);
                return m;
            }
            wineVaseMats = new[]
            {
                MakeWineMat(null, new Color(0.48f, 0.085f, 0.135f, 1f), 0.72f, false, "MiSide_WineBottle_Glass"),
                MakeWineMat(null, new Color(0.08f, 0.08f, 0.10f, 1f), 0.35f, false, "MiSide_WineBottle_Cap"),
                MakeWineMat(wineVaseLabelTex, Color.white, 0.25f, true, "MiSide_WineBottle_Label")
            };
            Log?.Invoke("[WineVase] Loaded MIWVS001 wine bottle mesh (" + wineVaseMesh.vertexCount + " verts, 3 submeshes).");
            return true;
        }
        catch (Exception ex)
        {
            Log?.Invoke("[WineVase] Failed loading miside-wine-vase.bin: " + ex);
            return false;
        }
    }

    private static void ApplyWineBottleToVaseObject(GameObject go, float uniformScale = 1.12f, bool forceRotationIdentity = true)
    {
        if (go == null || wineVaseMesh == null || wineVaseMats == null) return;
        var mf = go.GetComponent<MeshFilter>() ?? go.GetComponentInChildren<MeshFilter>(true);
        var mr = go.GetComponent<MeshRenderer>() ?? go.GetComponentInChildren<MeshRenderer>(true);
        if (mf != null) mf.sharedMesh = wineVaseMesh;
        if (mr != null) mr.sharedMaterials = wineVaseMats;

        var tf = go.transform;
        if (forceRotationIdentity) tf.rotation = Quaternion.identity;
        tf.localScale = Vector3.one * uniformScale;

        foreach (var mc in go.GetComponentsInChildren<MeshCollider>(true))
            if (mc != null) mc.enabled = false;
        foreach (var cap in go.GetComponentsInChildren<CapsuleCollider>(true))
            if (cap != null) cap.enabled = false;

        var bc = go.GetComponent<BoxCollider>() ?? go.AddComponent<BoxCollider>();
        bc.enabled = true;
        bc.center = new Vector3(0f, 0.46f, 0f);
        bc.size = new Vector3(0.24f, 0.92f, 0.24f);

        AppliedWineInstanceIds.Add(go.GetInstanceID());
    }

    private static void PatchWineBottleDropPrefabs()
    {
        if (winePrefabsPatched || !EnsureWineVaseLoaded()) return;
        var inv = Fast.Find<InventoryController>();
        var pu = EnsurePickUp();
        if (inv != null)
        {
            if (inv.newvas != null) ApplyWineBottleToVaseObject(inv.newvas.gameObject, 1.12f, false);
        }
        if (pu != null)
        {
            if (pu.newvas != null) ApplyWineBottleToVaseObject(pu.newvas.gameObject, 1.12f, false);
        }
        if (inv != null || pu != null)
            winePrefabsPatched = true;
    }

    private static Vector3 ResolveRealWineDropPos()
    {
        var cam = Camera.main;
        if (cam == null || !cam.enabled || !cam.gameObject.activeInHierarchy)
        {
            var cams = UnityEngine.Object.FindObjectsOfType<Camera>();
            if (cams != null)
            {
                for (int i = 0; i < cams.Length; i++)
                {
                    if (cams[i] != null && cams[i].enabled && cams[i].gameObject.activeInHierarchy)
                    {
                        cam = cams[i];
                        break;
                    }
                }
            }
        }
        if (cam != null)
            return cam.transform.position + cam.transform.forward * 0.85f - Vector3.up * 0.75f;
        var player = GameObject.Find("Player");
        if (player != null)
            return player.transform.position + player.transform.forward * 0.85f + Vector3.up * 0.5f;
        return Vector3.zero;
    }

    private static AudioClip GetVasOnFloorClip(Rigidbody rb = null)
    {
        if (cachedVasOnFloorClip != null) return cachedVasOnFloorClip;

        // 1. Check AudioSources on the dropped vase/prefab itself first
        if (rb != null)
        {
            var srcs = rb.GetComponentsInChildren<AudioSource>(true);
            if (srcs != null)
            {
                for (int i = 0; i < srcs.Length; i++)
                {
                    if (srcs[i] != null && srcs[i].clip != null)
                    {
                        cachedVasOnFloorClip = srcs[i].clip;
                        return cachedVasOnFloorClip;
                    }
                }
            }
        }

        // 2. Scan loaded AudioClips for Granny's native "VasOnFloor" clip
        var clips = Resources.FindObjectsOfTypeAll(Il2CppType.Of<AudioClip>());
        if (clips != null)
        {
            for (int i = 0; i < clips.Length; i++)
            {
                var c = clips[i]?.TryCast<AudioClip>();
                if (c != null && string.Equals(c.name, "VasOnFloor", StringComparison.OrdinalIgnoreCase))
                {
                    cachedVasOnFloorClip = c;
                    return cachedVasOnFloorClip;
                }
            }
        }
        return null;
    }

    private static bool IsBodyNearSolidSurface(Rigidbody rb)
    {
        if (rb == null) return false;
        Vector3 origin = rb.transform.position;
        float checkDist = 0.28f;
        // CRITICAL: Never call generic GetComponentInChildren<Collider>(bool) in Unity 6 IL2CPP (throws VerificationException!).
        var cols = rb.GetComponentsInChildren<Collider>(false);
        if (cols != null)
        {
            for (int i = 0; i < cols.Length; i++)
            {
                var col = cols[i];
                if (col == null || !col.enabled) continue;
                Bounds b = col.bounds;
                if (b.size.y > 0.005f)
                {
                    origin = b.center;
                    checkDist = b.extents.y + 0.12f;
                    break;
                }
            }
        }
        var hits = Physics.RaycastAll(origin, Vector3.down, checkDist, ~((1 << 2) | (1 << 8)), QueryTriggerInteraction.Ignore);
        if (hits == null) return false;
        Transform selfRoot = rb.transform;
        for (int i = 0; i < hits.Length; i++)
        {
            var hc = hits[i].collider;
            if (hc == null) continue;
            if (hc.transform == selfRoot || hc.transform.IsChildOf(selfRoot)) continue;
            if (hc.name == "Player" || hc.transform.root.name == "Player") continue;
            return true;
        }
        return false;
    }

    // Detects REAL floor/surface impact for any dropped Rigidbody (NEVER fires on a fixed timer while falling in mid-air!).
    // Returns 1 on confirmed surface impact, -1 if expired/lost, 0 while still airborne.
    internal static int TickDroppedBodyImpact(Rigidbody rb, ref float elapsed, ref float prevVelY, ref bool seenFalling, float dt, float maxLifetime = 6.0f)
    {
        elapsed += dt;
        if (elapsed >= maxLifetime) return -1;
        if (rb == null || rb.gameObject == null || !rb.gameObject.activeInHierarchy) return -1;

        float velY = rb.velocity.y;
        float speedSq = rb.velocity.sqrMagnitude;
        if (velY < -0.35f)
            seenFalling = true;

        bool touching = IsBodyNearSolidSurface(rb);
        bool impacted = false;

        // 1. Classic impact: was falling downward and velocity suddenly bounced/arrested
        if (seenFalling && (velY - prevVelY > 0.55f || velY > -0.15f))
            impacted = true;
        // 2. Contact while descending into a floor/table
        else if (elapsed >= 0.04f && prevVelY < -0.18f && velY <= 0.10f && touching)
            impacted = true;
        // 3. Very short drop (e.g. crouched right above floor): settled motionless on surface
        else if (elapsed >= 0.14f && touching && Mathf.Abs(velY) < 0.08f && speedSq < 0.05f)
            impacted = true;

        prevVelY = velY;
        return impacted ? 1 : 0;
    }

    private static Rigidbody FindNearestActiveVaseRb(Vector3 refPos)
    {
        var allRbs = UnityEngine.Object.FindObjectsOfType<Rigidbody>();
        if (allRbs == null) return null;
        float bestDist = 10.0f;
        Rigidbody bestRb = null;
        for (int i = 0; i < allRbs.Length; i++)
        {
            var rb = allRbs[i];
            if (rb == null || !rb.gameObject.activeInHierarchy) continue;
            string nm = rb.gameObject.name;
            if (!string.Equals(nm, "Vas(Clone)", StringComparison.Ordinal) &&
                !string.Equals(nm, "Vas", StringComparison.Ordinal))
                continue;
            float d = Vector3.Distance(rb.transform.position, refPos);
            if (d < bestDist)
            {
                bestDist = d;
                bestRb = rb;
            }
        }
        return bestRb;
    }

    internal static void TickWineBottleDropNoise()
    {
        if (Time.timeScale <= 0.01f) return;
        if (!winePrefabsPatched) PatchWineBottleDropPrefabs();
        if (cachedWineInv == null)
            cachedWineInv = Fast.Find<InventoryController>();
        if (cachedWineInv == null)
        {
            lastHadWineVase = false;
            wineDropPending = false;
            wineTrackedRb = null;
            return;
        }

        bool hasNow = cachedWineInv.havevas;
        if (lastHadWineVase && !hasNow)
        {
            wineDropFallbackPos = ResolveRealWineDropPos();
            wineDropPending = true;
            wineDropTimer = 0f;
            wineTrackedRb = null;
            winePrevVelY = 0f;
            wineSeenFalling = false;
        }
        lastHadWineVase = hasNow;

        if (!wineDropPending) return;
        float dt = Mathf.Min(Time.deltaTime, 0.05f);

        if (wineTrackedRb == null)
        {
            wineTrackedRb = FindNearestActiveVaseRb(wineDropFallbackPos);
            if (wineTrackedRb != null)
            {
                var mf = wineTrackedRb.GetComponent<MeshFilter>();
                if (!AppliedWineInstanceIds.Contains(wineTrackedRb.gameObject.GetInstanceID()) ||
                    (mf != null && wineVaseMesh != null && mf.sharedMesh != wineVaseMesh))
                {
                    ApplyWineBottleToVaseObject(wineTrackedRb.gameObject, 1.12f, false);
                }
                winePrevVelY = wineTrackedRb.velocity.y;
            }
            else
            {
                wineDropTimer += dt;
                if (wineDropTimer > 1.0f) wineDropPending = false;
                return;
            }
        }

        int status = TickDroppedBodyImpact(wineTrackedRb, ref wineDropTimer, ref winePrevVelY, ref wineSeenFalling, dt);
        if (status == 0) return;

        wineDropPending = false;
        if (status > 0 && wineTrackedRb != null)
        {
            Vector3 emitPos = wineTrackedRb.transform.position;
            // Preserve the Wine Bottle's OWN native vase/glass drop sound (VasOnFloor)!
            // Only play VasOnFloor manually if Granny's own AudioSource on Vas(Clone) is not already playing it.
            bool nativeAlreadyPlaying = false;
            var vaseSrcs = wineTrackedRb.GetComponentsInChildren<AudioSource>(true);
            if (vaseSrcs != null)
            {
                for (int i = 0; i < vaseSrcs.Length; i++)
                {
                    var src = vaseSrcs[i];
                    if (src != null && src.isPlaying && src.volume > 0.05f) { nativeAlreadyPlaying = true; break; }
                }
            }
            AudioClip vasClip = null;
            if (!nativeAlreadyPlaying)
            {
                vasClip = GetVasOnFloorClip(wineTrackedRb);
                if (vasClip != null)
                    AudioSource.PlayClipAtPoint(vasClip, emitPos, Mathf.Clamp01(0.95f * MiSideMusic.SfxVolume));
            }
            // Silent Citlali noise trigger if VasOnFloor played (only fall back to default SFX if VasOnFloor was missing)
            bool needFallbackSfx = !nativeAlreadyPlaying && vasClip == null;
            EmitNoiseAlertForCitlali(emitPos, needFallbackSfx, 0.90f);
            Log?.Invoke("[WineVase] Wine bottle hit surface -> clip=" + (nativeAlreadyPlaying ? "nativeAudioSource" : (vasClip != null ? vasClip.name : "fallback")) + " at " + emitPos.ToString("F2"));
        }
        wineTrackedRb = null;
    }

    private static void ReplacePlayerBedroomVaseWithWineBottle()
    {
        if (wineVaseApplied || !EnsureWineVaseLoaded()) return;
        int activeHandle = SceneManager.GetActiveScene().handle;
        int swapped = 0;
        foreach (var obj in Resources.FindObjectsOfTypeAll(Il2CppType.Of<Transform>()))
        {
            var tf = obj?.TryCast<Transform>();
            if (tf == null || tf.gameObject == null || tf.gameObject.scene.handle != activeHandle) continue;
            if (tf.name == "Vas" && IsUnderAncestor(tf, "UsefulObjects"))
            {
                var mf = tf.GetComponent<MeshFilter>();
                var mr = tf.GetComponent<MeshRenderer>();
                if (mf != null && mr != null)
                {
                    Vector3 dresserPos = new Vector3(13.10f, 21.642f, -11.98f);
                    ApplyWineBottleToVaseObject(tf.gameObject, 1.12f, true);
                    tf.position = dresserPos;
                    var rb = tf.GetComponent<Rigidbody>();
                    if (rb != null)
                    {
                        rb.centerOfMass = new Vector3(0f, 0.25f, 0f);
                        rb.angularDrag = 0.35f;
                        if (!rb.isKinematic)
                        {
                            rb.velocity = Vector3.zero;
                            rb.angularVelocity = Vector3.zero;
                        }
                        rb.position = dresserPos;
                        rb.rotation = Quaternion.identity;
                        rb.Sleep();
                        SettlingLamps.Add(new LampUprightHold
                        {
                            Tf = tf,
                            Rb = rb,
                            Pos = dresserPos,
                            Rot = Quaternion.identity,
                            CenterOfMass = new Vector3(0f, 0.25f, 0f)
                        });
                        lampSettleFrames = Mathf.Max(lampSettleFrames, 8);
                    }
                    swapped++;
                }
            }
            else if (tf.name == "VasHand" && IsUnderAncestor(tf, "HandHoldObjects"))
            {
                var mf = tf.GetComponent<MeshFilter>();
                var mr = tf.GetComponent<MeshRenderer>();
                if (mf != null && mr != null)
                {
                    mf.sharedMesh = wineVaseMesh;
                    mr.sharedMaterials = wineVaseMats;
                    tf.localPosition = new Vector3(0.22f, -0.34f, 0.34f);
                    tf.localRotation = Quaternion.Euler(8f, -150f, 4f);
                    tf.localScale = Vector3.one * 0.34f;
                    swapped++;
                }
            }
            else if (tf.name == "Pedistal" && IsUnderAncestor(tf, "AllaMoveObject"))
            {
                var mf = tf.GetComponent<MeshFilter>();
                var mr = tf.GetComponent<MeshRenderer>();
                if (mf != null && mr != null)
                {
                    Vector3 worldPos = tf.position;
                    mf.sharedMesh = wineVaseMesh;
                    mr.sharedMaterials = wineVaseMats;
                    tf.rotation = Quaternion.identity;
                    tf.localScale = Vector3.one * 1.25f;
                    // Raycast exact corridor floor height at Pedistal (X=0.25, Z=8.88) and sit wine bottle flush on top!
                    float floorY = 7.455f;
                    if (Physics.Raycast(new Vector3(worldPos.x, worldPos.y + 1.5f, worldPos.z), Vector3.down, out RaycastHit fHit, 3.5f, -1, QueryTriggerInteraction.Ignore))
                        floorY = fHit.point.y + 0.01f;
                    tf.position = new Vector3(worldPos.x, floorY, worldPos.z);
                    var cap = tf.GetComponent<CapsuleCollider>();
                    if (cap != null)
                    {
                        cap.direction = 1; // Y-axis vertical! (Granny's original Pedistal used horizontal Z-axis, causing gravity to sink bottle into floor!)
                        cap.center = new Vector3(0f, 0.46f, 0f);
                        cap.radius = 0.14f;
                        cap.height = 0.92f;
                    }
                    var rb = tf.GetComponent<Rigidbody>();
                    if (rb != null)
                    {
                        rb.velocity = Vector3.zero;
                        rb.angularVelocity = Vector3.zero;
                    }
                    swapped++;
                }
            }
        }
        wineVaseApplied = true;
        PatchWineBottleDropPrefabs();
        Log?.Invoke("[WineVase] Replaced Player Bedroom Vas (on Player_LongTumb), VasHand, drop prefabs & Front-Door-Underroom Pedistal with wine.blend bottle (swapped=" + swapped + ").");
    }

    private static void SuppressSpiderKey()
    {
        if (cachedSpiderKey != null)
        {
            foreach (var r in cachedSpiderKey.GetComponentsInChildren<Renderer>(true))
                if (r != null && r.enabled) r.enabled = false;
            foreach (var c in cachedSpiderKey.GetComponentsInChildren<Collider>(true))
                if (c != null && c.enabled) c.enabled = false;
            var rb = cachedSpiderKey.GetComponent<Rigidbody>();
            if (rb != null && !rb.isKinematic) rb.isKinematic = true;
            if (cachedSpiderKey.activeSelf) cachedSpiderKey.SetActive(false);
        }
        if (cachedSpiderKeyParent != null && cachedSpiderKeyParent.activeSelf)
            cachedSpiderKeyParent.SetActive(false);
    }

    private static void SetupMomPlaceAndRemoveMom()
    {
        if (momRoomCleaned) return;
        int activeHandle = SceneManager.GetActiveScene().handle;
        GameObject momPlaceGo = null;
        int disabledTriggers = 0;

        foreach (var obj in Resources.FindObjectsOfTypeAll(Il2CppType.Of<Transform>()))
        {
            var tf = obj.TryCast<Transform>();
            if (tf == null || tf.gameObject.scene.handle != activeHandle) continue;
            string nm = tf.name;

            if (nm == "MomPlace" && tf.parent != null && tf.parent.name == "HouseUpdate5_Secrethole_MomPlace")
                momPlaceGo = tf.gameObject;
            else if (nm == "OldMom_Hang")
                cachedOldMomHang = tf.gameObject;
            else if (nm == "OldMom_Crawl")
                cachedOldMomCrawl = tf.gameObject;
            else if (nm == "MomIsChained   SKA BORT")
                cachedMomChainedSkaBort = tf.gameObject;
            else if (nm == "SpiderKey" && IsUnderAncestor(tf, "OldMom_Crawl"))
                cachedSpiderKey = tf.gameObject;
            else if (nm == "SpiderMomKeyParent" && IsUnderAncestor(tf, "OldMom_Crawl"))
                cachedSpiderKeyParent = tf.gameObject;
            else if (nm == "AnimatedBook" && tf.parent != null && tf.parent.name == "BookParent")
                cachedAnimatedBook = tf.gameObject;
            else if (nm == "MomCrawlTriggers" || nm.StartsWith("StartCrawlTrigger", StringComparison.Ordinal))
            {
                foreach (var c in tf.GetComponentsInChildren<Collider>(true))
                    if (c != null && c.enabled) c.enabled = false;
                foreach (var mb in tf.GetComponentsInChildren<momStartCrawl>(true))
                    if (mb != null && mb.enabled) mb.enabled = false;
                if (tf.gameObject.activeSelf) tf.gameObject.SetActive(false);
                disabledTriggers++;
            }
        }

        // Replace static-batched MomPlace renderer with chain-free & shackle-free mesh child (preserving BookPlace & paintings!)
        if (momPlaceGo != null && momPlaceCleanMesh != null)
        {
            var origMr = momPlaceGo.GetComponent<MeshRenderer>();
            if (origMr != null)
            {
                momPlaceOrigRenderer = origMr;
                var origMats = origMr.sharedMaterials;
                origMr.enabled = false;

                momPlaceCleanGo = new GameObject("MiSide_MomPlaceClean") { layer = momPlaceGo.layer };
                momPlaceCleanGo.transform.SetParent(momPlaceGo.transform, false);
                momPlaceCleanGo.transform.localPosition = Vector3.zero;
                momPlaceCleanGo.transform.localRotation = Quaternion.identity;
                momPlaceCleanGo.transform.localScale = Vector3.one;
                momPlaceCleanGo.AddComponent<MeshFilter>().sharedMesh = momPlaceCleanMesh;
                var cleanMr = momPlaceCleanGo.AddComponent<MeshRenderer>();
                cleanMr.sharedMaterials = origMats;
                cleanMr.shadowCastingMode = origMr.shadowCastingMode;
                cleanMr.receiveShadows = origMr.receiveShadows;
            }
        }

        SuppressMomHierarchy(cachedOldMomHang);
        SuppressMomHierarchy(cachedOldMomCrawl);
        SuppressMomHierarchy(cachedMomChainedSkaBort);
        SuppressSpiderKey();

        momRoomCleaned = true;
        bookUnlockTriggered = false;
        Log?.Invoke("Cleaned MomPlace (chainFreeMesh=" + (momPlaceCleanGo != null) +
            ", hang=" + (cachedOldMomHang != null) + ", crawl=" + (cachedOldMomCrawl != null) +
            ", spiderKey=" + (cachedSpiderKey != null) + ", animatedBook=" + (cachedAnimatedBook != null) +
            ", disabledTriggers=" + disabledTriggers + ").");
    }

    internal static void TickMomAndBookUnlock()
    {
        if (momRoomCleaned)
        {
            SuppressMomHierarchy(cachedOldMomHang);
            SuppressMomHierarchy(cachedOldMomCrawl);
            SuppressMomHierarchy(cachedMomChainedSkaBort);
            SuppressSpiderKey();
            SuppressRemovedUnusedItems();
            TickShotgunAmmoPlacement();

            if (cachedAnimatedBook != null && cachedAnimatedBook.activeInHierarchy)
            {
                if (!bookUnlockTriggered)
                {
                    bookUnlockTriggered = true;
                    hsrBookOpenT = 0f;
                    UnlockBookLockedDrawers();
                    MiSideUIExtras.ShowBookUnlockNotification();
                }
                if (hsrAnimatedBookFrontPivot != null && hsrBookOpenT < 1f)
                {
                    hsrBookOpenT = Mathf.MoveTowards(hsrBookOpenT, 1f, Mathf.Min(Time.deltaTime, 0.05f) / 1.4f);
                    float s = hsrBookOpenT * hsrBookOpenT * (3f - 2f * hsrBookOpenT);
                    hsrAnimatedBookFrontPivot.localRotation = Quaternion.AngleAxis(-176f * s, Vector3.right);
                    // Fold spine cleanly underneath the open pages so zero spine mesh pokes up through the crease!
                    if (hsrAnimatedBookSpinePivot != null)
                    {
                        hsrAnimatedBookSpinePivot.localRotation = Quaternion.AngleAxis(-88f * s, Vector3.right);
                        hsrAnimatedBookSpinePivot.localPosition = new Vector3(0f, 0f, -10f * s);
                        float zFlat = s > 0.30f ? Mathf.Lerp(1f, 0.05f, (s - 0.30f) / 0.70f) : 1f;
                        hsrAnimatedBookSpinePivot.localScale = new Vector3(1f, 1f, zFlat);
                    }
                }
            }
        }

        if (CachedBedPictures.Count > 0)
        {
            for (int i = 0; i < CachedBedPictures.Count; i++)
            {
                var bp = CachedBedPictures[i];
                if (bp != null && bp.activeSelf) bp.SetActive(false);
            }
        }
    }

    private static void SetupTavlaSR1()
    {
        if (tavlaSR1Fixed) return;
        int activeHandle = SceneManager.GetActiveScene().handle;
        GameObject tavla = null;
        Transform sp = null;

        foreach (var obj in Resources.FindObjectsOfTypeAll(Il2CppType.Of<Transform>()))
        {
            var tf = obj.TryCast<Transform>();
            if (tf == null || tf.gameObject.scene.handle != activeHandle) continue;
            if (tf.name == "TavlaSR1" && tf.parent != null && tf.parent.name == "AllaMoveObject")
                tavla = tf.gameObject;
            else if (tf.name == "SPTavlaSR1")
                sp = tf;
        }
        if (tavla == null || sp == null) return;

        cachedTavlaSR1 = tavla;
        cachedSPTavlaSR1 = sp;

        var rb = tavla.GetComponent<Rigidbody>();
        if (rb == null) rb = tavla.AddComponent<Rigidbody>();
        rb.mass = 1f;
        rb.drag = 0f;
        rb.useGravity = true;
        rb.isKinematic = true;

        // Add player-touch trigger BoxCollider matching TavlaKitchen/TavlaVR/RumBVTavla so it hangs over Tavelspak
        // until the player walks up and touches it!
        bool hasTrigger = false;
        foreach (var bc in tavla.GetComponents<BoxCollider>())
            if (bc != null && bc.isTrigger) { hasTrigger = true; break; }
        if (!hasTrigger)
        {
            var trig = tavla.AddComponent<BoxCollider>();
            trig.isTrigger = true;
            trig.size = new Vector3(16.241295f, 11.6f, 5.8f);
            trig.center = new Vector3(0f, -1.5f, -2.6f);
        }

        if (tavla.GetComponent<rivNerTavla>() == null)
            tavla.AddComponent<rivNerTavla>();

        ResetTavlaSR1();
        tavlaSR1Fixed = true;
        Log?.Invoke("Hung TavlaSR1 over Tavelspak at SPTavlaSR1=" + sp.position + " with kinematic Rigidbody + rivNerTavla touch trigger.");
    }

    internal static void ResetTavlaSR1()
    {
        if (cachedTavlaSR1 == null || cachedSPTavlaSR1 == null) return;
        var rb = cachedTavlaSR1.GetComponent<Rigidbody>();
        if (rb != null)
        {
            rb.isKinematic = true;
            rb.velocity = Vector3.zero;
            rb.angularVelocity = Vector3.zero;
        }
        cachedTavlaSR1.transform.position = cachedSPTavlaSR1.position;
        cachedTavlaSR1.transform.rotation = cachedSPTavlaSR1.rotation;
    }

    private static void DisableAllBedHiding()
    {
        if (bedHidingDisabled) return;
        int activeHandle = SceneManager.GetActiveScene().handle;
        int disabledTriggers = 0, disabledIcons = 0;
        CachedBedPictures.Clear();

        foreach (var obj in Resources.FindObjectsOfTypeAll(Il2CppType.Of<bedTrigger>()))
        {
            var bt = obj.TryCast<bedTrigger>();
            if (bt == null || bt.gameObject.scene.handle != activeHandle) continue;
            bt.enabled = false;
            foreach (var c in bt.GetComponents<Collider>())
                if (c != null) c.enabled = false;
            bt.gameObject.SetActive(false);
            disabledTriggers++;
        }

        foreach (var obj in Resources.FindObjectsOfTypeAll(Il2CppType.Of<Transform>()))
        {
            var tf = obj.TryCast<Transform>();
            if (tf == null || tf.gameObject.scene.handle != activeHandle) continue;
            string nm = tf.name;
            if (nm == "BedPictures1" || nm == "BedPictures2" || nm == "BedPictures3")
            {
                foreach (var b in tf.GetComponents<MonoBehaviour>())
                    if (b != null) b.enabled = false;
                tf.gameObject.SetActive(false);
                CachedBedPictures.Add(tf.gameObject);
                disabledIcons++;
            }
            else if (nm == "Trigger" && tf.parent != null &&
                     (tf.parent.name == "BedSovrum1" || tf.parent.name == "BedSovrum2" || tf.parent.name == "BedSovrum3"))
            {
                foreach (var c in tf.GetComponents<Collider>())
                    if (c != null) c.enabled = false;
                if (tf.gameObject.activeSelf)
                {
                    tf.gameObject.SetActive(false);
                    disabledTriggers++;
                }
            }
        }

        bedHidingDisabled = true;
        Log?.Invoke("Disabled all under-bed hiding triggers (" + disabledTriggers + ") and (R) bed hide icons (" + disabledIcons + ").");
    }

    internal static int FindDeskDrawerIndex(Collider col)
    {
        if (col == null) return -1;
        for (int i = 0; i < DeskDrawers.Count; i++)
            if (DeskDrawers[i].Collider == col) return i;
        return -1;
    }

    internal static void ToggleDeskDrawer(int index)
    {
        if (index < 0 || index >= DeskDrawers.Count) return;
        var d = DeskDrawers[index];
        if (d.IsLocked)
        {
            d.RattleT = 1f;
            if (d.Transform != null)
                PlayGrannyLockedDoorSound(d.Transform.position);
            if (d.IsBookUnlockable)
                MiSideAchievements.ShowBookLockedDrawerPrompt();
            return;
        }
        d.IsOpen = !d.IsOpen;
    }

    internal static void TickDeskDrawers()
    {
        if (DeskDrawers.Count == 0) return;
        float dt = Mathf.Min(Time.deltaTime, 0.05f);
        for (int i = 0; i < DeskDrawers.Count; i++)
        {
            var d = DeskDrawers[i];
            if (d.Transform == null) continue;
            if (d.IsLocked)
            {
                if (d.RattleT > 0f)
                {
                    d.RattleT = Mathf.MoveTowards(d.RattleT, 0f, dt / 0.22f);
                    float shake = Mathf.Sin(d.RattleT * Mathf.PI * 4f) * d.RattleT * 0.032f;
                    d.Transform.localPosition = d.ClosedPos + d.SlideDir * shake;
                }
                continue;
            }
            float target = d.IsOpen ? 1f : 0f;
            if (Mathf.Abs(d.OpenT - target) > 0.0005f)
            {
                Vector3 oldPos = d.Transform.position;
                d.OpenT = Mathf.MoveTowards(d.OpenT, target, dt / 0.26f);
                float s = d.OpenT * d.OpenT * (3f - 2f * d.OpenT);
                d.Transform.localPosition = Vector3.Lerp(d.ClosedPos, d.OpenPos, s);
                Vector3 delta = d.Transform.position - oldPos;
                if (delta.sqrMagnitude > 1e-10f && DrawerAttachedItems.Count > 0)
                {
                    for (int k = 0; k < DrawerAttachedItems.Count; k++)
                    {
                        var att = DrawerAttachedItems[k];
                        if (att.Detached || att.Drawer != d || att.Item == null) continue;
                        if (!att.Item.gameObject.activeInHierarchy) { att.Detached = true; continue; }
                        if ((att.Item.position - att.LastPos).sqrMagnitude > 0.16f)
                        {
                            // Player picked up or moved the item out of the drawer -> detach cleanly!
                            att.Detached = true;
                            continue;
                        }
                        att.Item.position += delta;
                        att.LastPos = att.Item.position;
                    }
                }
            }
        }
    }

    private static void CreateBathCabinetDoors(bool addColliders)
    {
        if (bathCabDoorDefs == null || bathCabDoorDefs.Length == 0) return;
        if (!Materials.TryGetValue("BathroomScaff", out var cabMat)) return;

        bathCabDoorsRoot = new GameObject("MiSide_BathCabinetDoors");
        bathCabDoorsRoot.transform.position = Vector3.zero;
        bathCabDoorsRoot.transform.rotation = Quaternion.identity;
        BathCabDoors.Clear();

        for (int i = 0; i < bathCabDoorDefs.Length; i++)
        {
            var def = bathCabDoorDefs[i];
            if (def == null || def.Mesh == null) continue;
            var go = new GameObject("MiSide_BathCabDoor_" + def.Name);
            go.transform.SetParent(bathCabDoorsRoot.transform, false);
            go.transform.localPosition = def.HingePos;
            go.transform.localRotation = Quaternion.identity;
            go.AddComponent<MeshFilter>().sharedMesh = def.Mesh;
            var mr = go.AddComponent<MeshRenderer>();
            mr.sharedMaterials = new[] { cabMat };
            mr.shadowCastingMode = ShadowCastingMode.On;
            mr.receiveShadows = true;

            if (addColliders)
            {
                var bc = go.AddComponent<BoxCollider>();
                bc.center = def.ColCenter;
                bc.size = def.ColSize;
                BathCabDoors.Add(new BathCabDoorInstance
                {
                    Pivot = go.transform,
                    Collider = bc,
                    OpenDeg = def.OpenDeg,
                    IsOpen = false,
                    OpenT = 0f
                });
            }
        }
        Log?.Invoke("Installed " + bathCabDoorDefs.Length + " interactive hinged bathroom cabinet doors (addColliders=" + addColliders + ").");
    }

    internal static int FindBathCabinetDoorIndex(Collider col)
    {
        if (col == null) return -1;
        for (int i = 0; i < BathCabDoors.Count; i++)
            if (BathCabDoors[i].Collider == col) return i;
        return -1;
    }

    internal static void ToggleBathCabinetDoor(int index)
    {
        if (index < 0 || index >= BathCabDoors.Count) return;
        BathCabDoors[index].IsOpen = !BathCabDoors[index].IsOpen;
    }

    internal static void TickBathCabinetDoors()
    {
        if (BathCabDoors.Count == 0) return;
        float dt = Mathf.Min(Time.deltaTime, 0.05f);
        for (int i = 0; i < BathCabDoors.Count; i++)
        {
            var d = BathCabDoors[i];
            if (d.Pivot == null) continue;
            float target = d.IsOpen ? 1f : 0f;
            if (Mathf.Abs(d.OpenT - target) > 0.0005f)
            {
                d.OpenT = Mathf.MoveTowards(d.OpenT, target, dt / 0.30f);
                float s = d.OpenT * d.OpenT * (3f - 2f * d.OpenT);
                d.Pivot.localRotation = Quaternion.Euler(0f, d.OpenDeg * s, 0f);
            }
        }
    }

    private static void CreateKitchenDoors(bool addColliders)
    {
        if (kitchenDoorDefs == null || kitchenDoorDefs.Length == 0) return;
        kitchenDoorsRoot = new GameObject("MiSide_KitchenDoors");
        kitchenDoorsRoot.transform.position = Vector3.zero;
        kitchenDoorsRoot.transform.rotation = Quaternion.identity;
        KitchenDoors.Clear();

        for (int i = 0; i < kitchenDoorDefs.Length; i++)
        {
            var def = kitchenDoorDefs[i];
            if (def == null || def.Mesh == null) continue;
            var go = new GameObject("MiSide_KitchenDoor_" + def.Name);
            go.transform.SetParent(kitchenDoorsRoot.transform, false);
            go.transform.localPosition = def.HingePos;
            go.transform.localRotation = Quaternion.identity;
            go.AddComponent<MeshFilter>().sharedMesh = def.Mesh;
            var mr = go.AddComponent<MeshRenderer>();
            var mats = new Material[def.MatNames.Length];
            for (int m = 0; m < def.MatNames.Length; m++)
                mats[m] = Materials.TryGetValue(def.MatNames[m], out var mat) ? mat : Materials["RoomWall"];
            mr.sharedMaterials = mats;
            mr.shadowCastingMode = ShadowCastingMode.On;
            mr.receiveShadows = true;

            if (addColliders)
            {
                var bc = go.AddComponent<BoxCollider>();
                bc.center = def.ColCenter;
                bc.size = def.ColSize;
                KitchenDoors.Add(new KitchenDoorInstance
                {
                    Name = def.Name,
                    Pivot = go.transform,
                    Collider = bc,
                    Renderer = mr,
                    HingeAxis = def.HingeAxis,
                    OpenDeg = def.OpenDeg,
                    IsOpen = false,
                    OpenT = 0f
                });
            }
        }
        Log?.Invoke("Installed " + kitchenDoorDefs.Length + " interactive kitchen/fridge/oven doors (addColliders=" + addColliders + ").");
    }

    internal static int FindKitchenDoorIndex(Collider col)
    {
        if (col == null) return -1;
        for (int i = 0; i < KitchenDoors.Count; i++)
        {
            if (KitchenDoors[i].Collider == col)
            {
                if (string.Equals(KitchenDoors[i].Name, "Stove_OvenDoor", StringComparison.Ordinal) && MiSideCooking.IsOvenDoorLocked)
                    return -1;
                return i;
            }
        }
        return -1;
    }

    internal static void ToggleKitchenDoor(int index)
    {
        if (index < 0 || index >= KitchenDoors.Count) return;
        if (string.Equals(KitchenDoors[index].Name, "Stove_OvenDoor", StringComparison.Ordinal) && MiSideCooking.IsOvenDoorLocked)
            return;
        KitchenDoors[index].IsOpen = !KitchenDoors[index].IsOpen;
    }

    internal static bool IsKitchenDoorCommandedClosed(string doorName)
    {
        for (int i = 0; i < KitchenDoors.Count; i++)
            if (string.Equals(KitchenDoors[i].Name, doorName, StringComparison.Ordinal))
                return !KitchenDoors[i].IsOpen;
        return false;
    }

    internal static bool IsAnyFridgeDoorOpen()
    {
        for (int i = 0; i < KitchenDoors.Count; i++)
        {
            var d = KitchenDoors[i];
            if ((string.Equals(d.Name, "Fridge_DoorUp", StringComparison.Ordinal) ||
                 string.Equals(d.Name, "Fridge_DoorDown", StringComparison.Ordinal)) && d.IsOpen)
                return true;
        }
        return false;
    }

    internal static void CloseAllFridgeDoors()
    {
        for (int i = 0; i < KitchenDoors.Count; i++)
        {
            var d = KitchenDoors[i];
            if (string.Equals(d.Name, "Fridge_DoorUp", StringComparison.Ordinal) ||
                string.Equals(d.Name, "Fridge_DoorDown", StringComparison.Ordinal))
                d.IsOpen = false;
        }
    }

    internal static bool TryGetMaterial(string name, out Material mat)
    {
        return Materials.TryGetValue(name, out mat) && mat != null;
    }

    internal static bool IsKitchenDoorOpen(string doorName)
    {
        for (int i = 0; i < KitchenDoors.Count; i++)
            if (string.Equals(KitchenDoors[i].Name, doorName, StringComparison.Ordinal))
                return KitchenDoors[i].IsOpen && KitchenDoors[i].OpenT > 0.35f;
        return false;
    }

    internal static bool IsKitchenDoorClosed(string doorName)
    {
        for (int i = 0; i < KitchenDoors.Count; i++)
            if (string.Equals(KitchenDoors[i].Name, doorName, StringComparison.Ordinal))
                return !KitchenDoors[i].IsOpen && KitchenDoors[i].OpenT < 0.15f;
        return false;
    }

    internal static MeshRenderer GetKitchenDoorRenderer(string doorName)
    {
        for (int i = 0; i < KitchenDoors.Count; i++)
            if (string.Equals(KitchenDoors[i].Name, doorName, StringComparison.Ordinal))
                return KitchenDoors[i].Renderer;
        return null;
    }

    internal static bool IsHoldingKitchenKnife => holdingKitchenKnife;

    internal static void TickKitchenDoors()
    {
        if (KitchenDoors.Count == 0) return;
        float dt = Mathf.Min(Time.deltaTime, 0.05f);
        for (int i = 0; i < KitchenDoors.Count; i++)
        {
            var d = KitchenDoors[i];
            if (d.Pivot == null) continue;
            float target = d.IsOpen ? 1f : 0f;
            if (Mathf.Abs(d.OpenT - target) > 0.0005f)
            {
                d.OpenT = Mathf.MoveTowards(d.OpenT, target, dt / 0.32f);
                float s = d.OpenT * d.OpenT * (3f - 2f * d.OpenT);
                d.Pivot.localRotation = Quaternion.AngleAxis(d.OpenDeg * s, d.HingeAxis);
            }
        }
    }

    private static void SnapBasementPickup(Transform tf, Vector3 targetPos, float surfaceY, float yawDeg = 0f,
        int clampAxis = -1, float doorPlane = 0f, float inwardSign = 0f)
    {
        ShiftedBasementItems.Add(new ShiftedProp { Transform = tf, OriginalLocalPosition = tf.localPosition });
        LayPickupFlatOnSurface(tf, targetPos, surfaceY, yawDeg);
        if (clampAxis >= 0)
            ClampPickupBehindDoorPlane(tf, clampAxis, doorPlane, inwardSign, 0.08f);
    }

    private static void CreateCrazyBasement(bool addColliders)
    {
        if (crazyBasementDecorMesh == null || crazyBasementDecorMatNames == null) return;
        crazyBasementDecor = new GameObject("MiSide_CrazyBasementDecor");
        crazyBasementDecor.transform.position = Vector3.zero;
        crazyBasementDecor.transform.rotation = Quaternion.identity;
        crazyBasementDecor.AddComponent<MeshFilter>().sharedMesh = crazyBasementDecorMesh;
        var r = crazyBasementDecor.AddComponent<MeshRenderer>();
        var mats = new Material[crazyBasementDecorMatNames.Length];
        for (int i = 0; i < crazyBasementDecorMatNames.Length; i++)
        {
            if (Materials.TryGetValue(crazyBasementDecorMatNames[i], out var m))
                mats[i] = m;
            else
                mats[i] = Materials["RoomWall"];
        }
        r.sharedMaterials = mats;
        r.shadowCastingMode = ShadowCastingMode.On;
        r.receiveShadows = true;

        // Spawn all 5 interactive hinged doors (BaseCab_Upper, BaseCab_Mid, BaseCab_Lower, BaseSafe_Mid, BaseCage_Mid)
        if (crazyBasementDoorDefs != null && crazyBasementDoorDefs.Length > 0)
        {
            crazyBasementDoorsRoot = new GameObject("MiSide_CrazyBasementDoors");
            crazyBasementDoorsRoot.transform.position = Vector3.zero;
            crazyBasementDoorsRoot.transform.rotation = Quaternion.identity;
            CrazyBasementDoors.Clear();
            crazyCageDoorIndex = -1;
            crazyCageChained = false;
            if (crazyCageChainGo != null) { UnityEngine.Object.Destroy(crazyCageChainGo); crazyCageChainGo = null; }
            crazySafeDoorIndex = -1;
            crazySafeUnlocked = false;

            for (int i = 0; i < crazyBasementDoorDefs.Length; i++)
            {
                var def = crazyBasementDoorDefs[i];
                if (def == null || def.Mesh == null) continue;
                var go = new GameObject("MiSide_CrazyBasementDoor_" + def.Name);
                go.transform.SetParent(crazyBasementDoorsRoot.transform, false);
                go.transform.localPosition = def.HingePos;
                go.transform.localRotation = Quaternion.identity;
                go.AddComponent<MeshFilter>().sharedMesh = def.Mesh;
                var mr = go.AddComponent<MeshRenderer>();
                var dmats = new Material[def.MatNames.Length];
                for (int m = 0; m < def.MatNames.Length; m++)
                    dmats[m] = Materials.TryGetValue(def.MatNames[m], out var mat) ? mat : Materials["RoomWall"];
                mr.sharedMaterials = dmats;
                mr.shadowCastingMode = ShadowCastingMode.On;
                mr.receiveShadows = true;

                if (addColliders)
                {
                    var bc = go.AddComponent<BoxCollider>();
                    bc.center = def.ColCenter;
                    bc.size = def.ColSize;
                    int idx = CrazyBasementDoors.Count;
                    if (def.Name == "BaseCage_Mid")
                    {
                        crazyCageDoorIndex = idx;
                        if (IsExtraLocksActive())
                        {
                            crazyCageChained = true;
                            BuildCrazyCageDoorChain(go.transform);
                        }
                    }
                    if (def.Name == "BaseSafe_Mid") crazySafeDoorIndex = idx;
                    CrazyBasementDoors.Add(new KitchenDoorInstance
                    {
                        Pivot = go.transform,
                        Collider = bc,
                        HingeAxis = def.HingeAxis,
                        OpenDeg = def.OpenDeg,
                        IsOpen = false,
                        OpenT = 0f
                    });
                }
            }
        }

        if (!addColliders) return;

        // 1) Add new solid BoxColliders for all Crazy Mita Basement furniture & hollow shelves
        AddBoxColliders(crazyBasementDecor, "MiSide_CrazyBasement_Col_", crazyBasementDecorColCenters, crazyBasementDecorColSizes);

        int activeHandle = SceneManager.GetActiveScene().handle;
        int disabledCols = 0, hiddenObjs = 0, hiddenRends = 0, relocated = 0;
        var movedIds = new HashSet<int>();

        foreach (var obj in Resources.FindObjectsOfTypeAll(Il2CppType.Of<Transform>()))
        {
            var tf = obj.TryCast<Transform>();
            if (tf == null || tf.gameObject.scene.handle != activeHandle) continue;
            string nm = tf.name;
            Vector3 p = tf.position;

            // 2) Replace Del2Cellar & OldHouseWalls MeshColliders with our stripped clean collision meshes (0 old furniture hitboxes!)
            if (nm == "Del2Cellar" && del2CleanCollisionMesh != null && del2CleanCollisionGo == null)
            {
                var origMc = tf.GetComponent<MeshCollider>();
                if (origMc != null)
                {
                    del2OrigCollider = origMc;
                    origMc.enabled = false;
                    del2CleanCollisionGo = new GameObject("MiSide_Del2Cellar_CleanCollision") { layer = tf.gameObject.layer };
                    del2CleanCollisionGo.transform.position = Vector3.zero;
                    del2CleanCollisionGo.transform.rotation = Quaternion.identity;
                    var cleanMc = del2CleanCollisionGo.AddComponent<MeshCollider>();
                    cleanMc.sharedMesh = del2CleanCollisionMesh;
                    disabledCols++;
                }
                continue;
            }
            if (nm == "OldHouseWalls" && oldWallsCleanCollisionMesh != null && oldWallsCleanCollisionGo == null)
            {
                var origMc = tf.GetComponent<MeshCollider>();
                if (origMc != null)
                {
                    oldWallsOrigCollider = origMc;
                    origMc.enabled = false;
                    oldWallsCleanCollisionGo = new GameObject("MiSide_OldHouseWalls_CleanCollision") { layer = tf.gameObject.layer };
                    oldWallsCleanCollisionGo.transform.position = Vector3.zero;
                    oldWallsCleanCollisionGo.transform.rotation = Quaternion.identity;
                    var cleanMc = oldWallsCleanCollisionGo.AddComponent<MeshCollider>();
                    cleanMc.sharedMesh = oldWallsCleanCollisionMesh;
                    disabledCols++;
                }
                continue;
            }

            // 3) Disable old Upper Landing table collider (BordCollider) & its under-table HideTrigger (37)
            if (nm == "BordCollider" && Vector3.Distance(p, new Vector3(-14.46f, 22.41f, -15.84f)) < 1.2f)
            {
                foreach (var c in tf.GetComponents<Collider>())
                    if (c != null && c.enabled) { c.enabled = false; DisabledOldBasementColliders.Add(c); disabledCols++; }
                continue;
            }
            if (nm == "HideTrigger (37)" && Vector3.Distance(p, new Vector3(-14.07f, 20.53f, -15.60f)) < 1.2f)
            {
                if (tf.gameObject.activeSelf) { tf.gameObject.SetActive(false); HiddenOldBasementObjects.Add(tf.gameObject); hiddenObjs++; }
                continue;
            }

            // 4) Hide old angled Granny dresser drawers (Loda2Parent (6)/(7)/ByroLoda) while keeping child items alive!
            if (nm == "ByroLoda" && tf.parent != null &&
                (tf.parent.name == "Loda2Parent (6)" || tf.parent.name == "Loda2Parent (7)"))
            {
                var dmr = tf.GetComponent<MeshRenderer>();
                if (dmr != null && dmr.enabled) { dmr.enabled = false; HiddenOldBasementRenderers.Add(dmr); hiddenRends++; }
                foreach (var dc in tf.GetComponents<Collider>())
                    if (dc != null && dc.enabled) { dc.enabled = false; DisabledOldBasementColliders.Add(dc); disabledCols++; }
                continue;
            }

            // 5) Hide old rusty wall lamps in Secret Wing, remove old SecretDoor wooden sliding panel + button + hide triggers,
            //    delete the sitting skeleton (skeleton_Sitting) AND floating basement candle (LjusstakeCellar / SPljusstakeCellar)!
            if (nm == "SecretDoorParent" || nm == "SecretDoor" || nm == "KnappSecretDoor" || nm == "SecretDoorButton" ||
                nm == "HideTrigger (28)" || nm == "HideTrigger (30)" || nm == "skeleton_Sitting" ||
                nm == "LjusstakeCellar" || nm == "SPljusstakeCellar")
            {
                if (tf.gameObject.activeSelf) { tf.gameObject.SetActive(false); HiddenOldBasementObjects.Add(tf.gameObject); hiddenObjs++; }
                continue;
            }
            if ((nm == "WallLamp (3)" && p.z < -25.0f && p.y > 20.0f) ||
                (nm == "WallLamp (13)" && p.z < -20.0f && p.y > 14.0f && p.y < 18.0f))
            {
                foreach (var mr in tf.GetComponentsInChildren<MeshRenderer>(true))
                    if (mr != null && mr.enabled) { mr.enabled = false; HiddenOldBasementRenderers.Add(mr); hiddenRends++; }
                foreach (var c in tf.GetComponentsInChildren<Collider>(true))
                    if (c != null && c.enabled) { c.enabled = false; DisabledOldBasementColliders.Add(c); disabledCols++; }
                continue;
            }

            // 6) Relocate non-preset Secret Wing props (TB4, Halloween_Pumpkin (4), Teddy) onto Crazy Mita Basement furniture!
            if (p.z > -12.70f || p.z < -41.50f || p.y < 7.0f || p.y > 26.0f) continue;
            if (movedIds.Contains(tf.GetInstanceID())) continue;

            // Level 1 Upper Landing: TB4 -> dedicated Upper_WallShelf lower plank (never shares S1_GreenCab!)
            if (nm == "TB4" && Vector3.Distance(p, new Vector3(-13.21f, 22.60f, -14.91f)) < 1.5f)
            {
                movedIds.Add(tf.GetInstanceID());
                SnapBasementPickup(tf, new Vector3(-20.38f, 22.58f, -16.25f), 22.52f, 90f);
                relocated++;
            }
            else if (nm == "Halloween_Pumpkin (4)" && p.z < -17.5f && p.y > 19.5f && p.y < 22.0f)
            {
                movedIds.Add(tf.GetInstanceID());
                SnapBasementPickup(tf, new Vector3(1.35f, 19.72f, -19.12f), 19.657f, 0f);
                relocated++;
            }
            // Level 2 NE Cage Alcove: Teddy -> cleanly on MidNE_CageTable inside Cage (Y=18.28)!
            else if (nm == "Teddy" && p.x > 1.5f && p.z > -18.5f && p.y > 17.5f && p.y < 21.5f)
            {
                movedIds.Add(tf.GetInstanceID());
                SnapBasementPickup(tf, new Vector3(2.95f, 18.42f, -15.95f), 18.28f, -90f);
                relocated++;
            }
            // Level 3 Lower East Room: TB4 -> centered on LowE_StandShelves tier 14.79 (separate tier above S3_EastShelf2!)
            else if (nm == "TB4" && Vector3.Distance(p, new Vector3(-1.17f, 15.98f, -20.59f)) < 1.5f)
            {
                movedIds.Add(tf.GetInstanceID());
                SnapBasementPickup(tf, new Vector3(4.82f, 14.85f, -22.25f), 14.79f, 90f);
                relocated++;
            }
        }

        Log?.Invoke("Installed Crazy Mita's Basement across all 3 secret levels (colliders=" +
            (crazyBasementDecorColCenters != null ? crazyBasementDecorColCenters.Length : 0) +
            ", interactiveDoors=" + CrazyBasementDoors.Count + ", cleanDel2Col=" + (del2CleanCollisionGo != null) +
            ", disabledOldCols=" + disabledCols + ", hiddenOldObjs=" + hiddenObjs +
            ", hiddenOldRends=" + hiddenRends + ", relocatedItems=" + relocated + ").");
    }

    internal static int FindCrazyBasementDoorIndex(Collider col)
    {
        if (col == null) return -1;
        for (int i = 0; i < CrazyBasementDoors.Count; i++)
            if (CrazyBasementDoors[i].Collider == col) return i;
        return -1;
    }

    private static bool cageChainLoadAttempted;
    private static Mesh cageChainMesh;
    private static Texture2D cageChainTex;

    private static unsafe bool EnsureCageChainLoaded()
    {
        if (cageChainLoadAttempted) return cageChainMesh != null;
        cageChainLoadAttempted = true;
        string path = Path.Combine(Paths.PluginPath, "CitlaliMod", "miside-cage-chain.bin");
        if (!File.Exists(path) || CitlaliAnimExtras.MModelOpen == null)
        {
            Log?.Invoke("[ExtraLocks] Missing miside-cage-chain.bin: " + path);
            return false;
        }
        try
        {
            using (var r = (BinaryReader)CitlaliAnimExtras.MModelOpen.Invoke(null, new object[] { path }))
            {
                if (System.Text.Encoding.ASCII.GetString(r.ReadBytes(8)) != "MICHA001")
                    throw new InvalidDataException("Bad MICHA001 header");
                int tw = r.ReadInt32(), th = r.ReadInt32(), tlen = r.ReadInt32();
                byte[] rgba = r.ReadBytes(tlen);
                cageChainTex = new Texture2D(tw, th, TextureFormat.RGBA32, false)
                {
                    name = "MiSide_CageChainSteelTex",
                    wrapMode = TextureWrapMode.Repeat,
                    filterMode = FilterMode.Bilinear,
                    anisoLevel = 4,
                    hideFlags = HideFlags.HideAndDontSave
                };
                fixed (byte* ptr = rgba)
                    cageChainTex.LoadRawTextureData((IntPtr)ptr, rgba.Length);
                cageChainTex.Apply(false, false);

                int vc = r.ReadInt32(), ic = r.ReadInt32();
                var v = new Vector3[vc];
                var n = new Vector3[vc];
                var uv = new Vector2[vc];
                for (int i = 0; i < vc; i++) v[i] = new Vector3(r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
                for (int i = 0; i < vc; i++) n[i] = new Vector3(r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
                for (int i = 0; i < vc; i++) uv[i] = new Vector2(r.ReadSingle(), r.ReadSingle());
                var idx = new int[ic];
                for (int i = 0; i < ic; i++) idx[i] = r.ReadInt32();
                cageChainMesh = new Mesh { name = "MiSide_InterlockingCageChainMesh", hideFlags = HideFlags.HideAndDontSave };
                cageChainMesh.vertices = v;
                cageChainMesh.normals = n;
                cageChainMesh.uv = uv;
                cageChainMesh.triangles = idx;
                cageChainMesh.RecalculateBounds();
            }
            Log?.Invoke("[ExtraLocks] Loaded MICHA001 3D interlocking steel chain + padlock (" + cageChainMesh.vertexCount + " verts).");
            return true;
        }
        catch (Exception ex)
        {
            Log?.Invoke("[ExtraLocks] Failed loading miside-cage-chain.bin: " + ex);
            return false;
        }
    }

    private static void BuildCrazyCageDoorChain(Transform cagePivot)
    {
        if (cagePivot == null) return;
        if (crazyCageChainGo != null) UnityEngine.Object.Destroy(crazyCageChainGo);
        if (!EnsureCageChainLoaded()) return;

        if (crazyCageChainMat == null)
        {
            // Use DrawWorldTemplate (NEVER Standard metallic which renders pitch-black without reflection probes!)
            crazyCageChainMat = DrawWorldTemplate != null
                ? new Material(DrawWorldTemplate)
                : new Material(Shader.Find("Standard") ?? Shader.Find("Unlit/Texture"));
            crazyCageChainMat.name = "MiSide_CageChainSteelMat";
            crazyCageChainMat.hideFlags = HideFlags.HideAndDontSave;
            if (cageChainTex != null)
            {
                if (crazyCageChainMat.HasProperty("_MainTex")) { crazyCageChainMat.SetTexture("_MainTex", cageChainTex); crazyCageChainMat.SetTextureScale("_MainTex", Vector2.one); crazyCageChainMat.SetTextureOffset("_MainTex", Vector2.zero); }
                if (crazyCageChainMat.HasProperty("_BaseMap")) crazyCageChainMat.SetTexture("_BaseMap", cageChainTex);
            }
            if (crazyCageChainMat.HasProperty("_BumpMap")) crazyCageChainMat.SetTexture("_BumpMap", null);
            if (crazyCageChainMat.HasProperty("_Color")) crazyCageChainMat.SetColor("_Color", Color.white);
            if (crazyCageChainMat.HasProperty("_BaseColor")) crazyCageChainMat.SetColor("_BaseColor", Color.white);
        }

        crazyCageChainGo = new GameObject("MiSide_CrazyCageDoorChain");
        crazyCageChainGo.transform.SetParent(cagePivot, false);
        crazyCageChainGo.transform.localPosition = Vector3.zero;
        crazyCageChainGo.transform.localRotation = Quaternion.identity;
        crazyCageChainGo.transform.localScale = Vector3.one;
        crazyCageChainGo.AddComponent<MeshFilter>().sharedMesh = cageChainMesh;
        var mr = crazyCageChainGo.AddComponent<MeshRenderer>();
        mr.sharedMaterial = crazyCageChainMat;
        mr.shadowCastingMode = ShadowCastingMode.On;
        mr.receiveShadows = true;
        Log?.Invoke("[ExtraLocks] Attached genuine 3D interlocking oval-link steel chain + brass padlock to Pillow cage door (BaseCage_Mid).");
    }

    internal static void ToggleCrazyBasementDoor(int index)
    {
        if (index < 0 || index >= CrazyBasementDoors.Count) return;
        if (index == crazyCageDoorIndex && crazyCageChained)
        {
            var inv = Fast.Find<InventoryController>();
            var p = Fast.Find<PickUp>();
            if (inv != null && inv.havechainCutter)
            {
                crazyCageChained = false;
                if (crazyCageChainGo != null)
                {
                    UnityEngine.Object.Destroy(crazyCageChainGo);
                    crazyCageChainGo = null;
                }
                Vector3 cutPos = CrazyBasementDoors[index].Pivot != null ? CrazyBasementDoors[index].Pivot.position : Vector3.zero;
                if (p != null && p.cutChain != null)
                    AudioSource.PlayClipAtPoint(p.cutChain, cutPos, Mathf.Clamp01(1.0f * MiSideMusic.SfxVolume));
                else
                    PlayGrannyLockedDoorSound(cutPos);
                EmitNoiseAlertForCitlali(cutPos, true, 1.0f);
                CrazyBasementDoors[index].IsOpen = true;
                Log?.Invoke("[ExtraLocks] Player cut chain on Pillow cage door (BaseCage_Mid) with Chain Cutter!");
                return;
            }
            if (CrazyBasementDoors[index].Pivot != null)
                PlayGrannyLockedDoorSound(CrazyBasementDoors[index].Pivot.position);
            MiSideAchievements.ShowTemporaryBottomPrompt("Need chain cutter");
            return;
        }
        if (index == crazySafeDoorIndex && !crazySafeUnlocked)
        {
            var inv = Fast.Find<InventoryController>();
            if (inv != null && inv.havebrunnsvev)
            {
                crazySafeUnlocked = true;
                crazySafeUnlockedAt = Time.unscaledTime;
                inv.havebrunnsvev = false;
                if (inv.brunnsvev != null) inv.brunnsvev.SetActive(false);
                if (inv.dropObjectButton != null) inv.dropObjectButton.SetActive(false);
                var p = Fast.Find<PickUp>();
                if (p != null)
                {
                    if (p.dropObjectButton != null) p.dropObjectButton.SetActive(false);
                    if (p.placebrunnsvev != null && CrazyBasementDoors[index].Pivot != null)
                        AudioSource.PlayClipAtPoint(p.placebrunnsvev, CrazyBasementDoors[index].Pivot.position, 1.0f);
                }
                CrazyBasementDoors[index].IsOpen = true;
                Log?.Invoke("Unlocked Crazy Mita Basement Wall Safe using Safe administrator card!");
                return;
            }
            if (CrazyBasementDoors[index].Pivot != null)
                PlayGrannyLockedDoorSound(CrazyBasementDoors[index].Pivot.position);
            MiSideAchievements.ShowNeedSafeCardPrompt();
            return;
        }
        CrazyBasementDoors[index].IsOpen = !CrazyBasementDoors[index].IsOpen;
    }

    internal static void TickCrazyBasementDoors()
    {
        if (CrazyBasementDoors.Count == 0) return;

        // Auto-open Crazy Mita's Prison Cage gate (BaseCage_Mid) if Citlali (normal or La Peace) walks into the NE alcove (only when unchained!)
        if (crazyCageDoorIndex >= 0 && crazyCageDoorIndex < CrazyBasementDoors.Count &&
            !crazyCageChained && !CrazyBasementDoors[crazyCageDoorIndex].IsOpen)
        {
            Vector3 gp = Vector3.zero;
            bool hasCitlali = false;
            if (PlayerPrefs.GetInt("DiffData", 0) == 4)
            {
                hasCitlali = CitlaliLaPeace.TryGetPosition(out gp);
            }
            else
            {
                if (cachedWardrobeAi == null)
                    cachedWardrobeAi = Fast.Find<EnemyAIGranny>();
                if (cachedWardrobeAi != null && cachedWardrobeAi.gameObject.activeInHierarchy)
                {
                    gp = cachedWardrobeAi.transform.position;
                    hasCitlali = true;
                }
            }
            if (hasCitlali &&
                gp.y >= 16.8f && gp.y <= 21.8f &&
                gp.x >= -1.6f && gp.x <= 3.8f &&
                gp.z >= -18.2f && gp.z <= -14.8f &&
                Time.unscaledTime - crazyCageLastAiOpenAt > 1.5f)
            {
                CrazyBasementDoors[crazyCageDoorIndex].IsOpen = true;
                crazyCageLastAiOpenAt = Time.unscaledTime;
            }
        }

        float dt = Mathf.Min(Time.deltaTime, 0.05f);
        for (int i = 0; i < CrazyBasementDoors.Count; i++)
        {
            var d = CrazyBasementDoors[i];
            if (d.Pivot == null) continue;
            float target = d.IsOpen ? 1f : 0f;
            if (Mathf.Abs(d.OpenT - target) > 0.0005f)
            {
                d.OpenT = Mathf.MoveTowards(d.OpenT, target, dt / 0.32f);
                float s = d.OpenT * d.OpenT * (3f - 2f * d.OpenT);
                d.Pivot.localRotation = Quaternion.AngleAxis(d.OpenDeg * s, d.HingeAxis);
            }
        }
    }

    private static void CreateKitchenBooks(bool addPhysics)
    {
        if (kitchenBookDefs == null || kitchenBookDefs.Length == 0) return;
        kitchenBooksRoot = new GameObject("MiSide_KitchenBooks");
        kitchenBooksRoot.transform.position = Vector3.zero;
        kitchenBooksRoot.transform.rotation = Quaternion.identity;
        KitchenBooks.Clear();
        cachedTavlaFall = null;
        cachedKitchenAi = null;
        lastBookNoiseAt = -10f;

        for (int i = 0; i < kitchenBookDefs.Length; i++)
        {
            var def = kitchenBookDefs[i];
            if (def == null || def.Mesh == null) continue;
            var go = new GameObject("MiSide_" + def.Name);
            go.transform.SetParent(kitchenBooksRoot.transform, false);
            go.transform.position = def.RestPos;
            go.transform.rotation = Quaternion.identity;
            go.AddComponent<MeshFilter>().sharedMesh = def.Mesh;
            var mr = go.AddComponent<MeshRenderer>();
            mr.sharedMaterials = new[] { Materials.TryGetValue(def.MatName, out var bm) ? bm : Materials["Books 1"] };
            mr.shadowCastingMode = ShadowCastingMode.On;
            mr.receiveShadows = true;

            if (addPhysics)
            {
                var bc = go.AddComponent<BoxCollider>();
                bc.center = Vector3.zero;
                bc.size = def.Size;
                var rb = go.AddComponent<Rigidbody>();
                rb.mass = 0.45f;
                rb.drag = 0.35f;
                rb.angularDrag = 0.6f;
                rb.useGravity = true;
                rb.isKinematic = true;
                rb.interpolation = RigidbodyInterpolation.Interpolate;
                rb.collisionDetectionMode = CollisionDetectionMode.ContinuousDynamic;
                KitchenBooks.Add(new KitchenBookInstance
                {
                    Go = go,
                    Rb = rb,
                    RestPos = def.RestPos,
                    Fallen = false,
                    NoiseEmitted = false,
                    FallenAt = 0f,
                    CitlaliNearTime = 0f
                });
            }
        }
        Log?.Invoke("Spawned " + kitchenBookDefs.Length + " knockable kitchen books on West_KitchenTumb (physics=" + addPhysics + ").");
    }

    private static AudioClip cachedDropFallbackClip;

    private static Transform EnsureNoiseSpawnPrefab()
    {
        if (cachedNoiseSpawnPrefab != null) return cachedNoiseSpawnPrefab;

        int activeH = SceneManager.GetActiveScene().handle;
        if (cachedTavlaFall == null)
        {
            var tavlaGo = GameObject.Find("AllaMoveObject/TavlaKitchen");
            if (tavlaGo != null)
                cachedTavlaFall = tavlaGo.GetComponentInChildren<objectsFallFloorTavla>(true);
            if (cachedTavlaFall == null)
            {
                var all = Resources.FindObjectsOfTypeAll(Il2CppType.Of<objectsFallFloorTavla>());
                if (all != null)
                {
                    for (int i = 0; i < all.Length; i++)
                    {
                        var cand = all[i]?.TryCast<objectsFallFloorTavla>();
                        if (cand != null && cand.gameObject != null && cand.gameObject.scene.handle == activeH &&
                            cand.spawnObject != null)
                        {
                            cachedTavlaFall = cand;
                            break;
                        }
                    }
                }
            }
        }
        if (cachedTavlaFall != null && cachedTavlaFall.spawnObject != null)
        {
            cachedNoiseSpawnPrefab = cachedTavlaFall.spawnObject;
            return cachedNoiseSpawnPrefab;
        }

        // Fallback 1: objectFallFloor (e.g. AllaMoveObject/TavlaKitchen/Trigger)
        var allObjFall = Resources.FindObjectsOfTypeAll(Il2CppType.Of<objectFallFloor>());
        if (allObjFall != null)
        {
            for (int i = 0; i < allObjFall.Length; i++)
            {
                var cand = allObjFall[i]?.TryCast<objectFallFloor>();
                if (cand != null && cand.gameObject != null && cand.gameObject.scene.handle == activeH &&
                    cand.spawnObject != null)
                {
                    cachedNoiseSpawnPrefab = cand.spawnObject;
                    return cachedNoiseSpawnPrefab;
                }
            }
        }

        // Fallback 2: noiceObjectFalls
        var allNoice = Resources.FindObjectsOfTypeAll(Il2CppType.Of<noiceObjectFalls>());
        if (allNoice != null)
        {
            for (int i = 0; i < allNoice.Length; i++)
            {
                var cand = allNoice[i]?.TryCast<noiceObjectFalls>();
                if (cand != null && cand.gameObject != null && cand.gameObject.scene.handle == activeH &&
                    cand.spawnObject != null)
                {
                    cachedNoiseSpawnPrefab = cand.spawnObject;
                    return cachedNoiseSpawnPrefab;
                }
            }
        }

        // Fallback 3: HandObjectFalls
        var allHand = Resources.FindObjectsOfTypeAll(Il2CppType.Of<HandObjectFalls>());
        if (allHand != null)
        {
            for (int i = 0; i < allHand.Length; i++)
            {
                var cand = allHand[i]?.TryCast<HandObjectFalls>();
                if (cand != null && cand.spawnObject != null)
                {
                    cachedNoiseSpawnPrefab = cand.spawnObject;
                    return cachedNoiseSpawnPrefab;
                }
            }
        }

        return null;
    }

    private static EnemyAIGranny FindActiveEnemyAIGranny()
    {
        if (cachedAlertAi != null && cachedAlertAi.gameObject != null)
            return cachedAlertAi;
        var starter = Fast.Find<startNewDay>();
        if (starter != null && starter.Granny != null)
            cachedAlertAi = starter.Granny.GetComponent<EnemyAIGranny>();
        if (cachedAlertAi == null)
            cachedAlertAi = Fast.Find<EnemyAIGranny>();
        return cachedAlertAi;
    }

    internal static void EmitNoiseAlertForCitlali(Vector3 pos, bool playImpactSfx = true, float sfxVol = 0.85f)
    {
        var spawnPrefab = EnsureNoiseSpawnPrefab();

        if (playImpactSfx)
        {
            AudioClip clip = null;
            if (cachedTavlaFall != null && cachedTavlaFall.ObjectLjud != null && cachedTavlaFall.ObjectLjud.Length > 0)
                clip = cachedTavlaFall.ObjectLjud[0];
            if (clip == null)
            {
                if (cachedDropFallbackClip == null)
                {
                    var pu = EnsurePickUp();
                    if (pu != null && pu.plockaUppObject != null)
                        cachedDropFallbackClip = pu.plockaUppObject;
                }
                clip = cachedDropFallbackClip;
            }
            if (clip != null)
                AudioSource.PlayClipAtPoint(clip, pos, Mathf.Clamp01(sfxVol * MiSideMusic.SfxVolume));
        }

        if (Time.time - lastExternalNoiseAt < 0.25f) return;
        lastExternalNoiseAt = Time.time;

        // Project noise marker onto the nearest walkable NavMesh point on the same floor so Citlali
        // can ALWAYS path straight to items dropped on tables, beds, cabinets, rugs, or walls!
        Vector3 navPos = pos;
        if (NavMesh.SamplePosition(pos, out NavMeshHit navHit, 4.0f, NavMesh.AllAreas) &&
            Mathf.Abs(navHit.position.y - pos.y) < 3.2f)
        {
            navPos = navHit.position;
        }

        // Rename & clean any previous TempNavObjects(Clone) first so EnemyAIGranny.FixedUpdate's
        // GameObject.Find("TempNavObjects(Clone)") ALWAYS resolves to our brand-new noise position!
        for (int guard = 0; guard < 16; guard++)
        {
            var oldNoise = GameObject.Find("TempNavObjects(Clone)");
            if (oldNoise == null) break;
            oldNoise.name = "TempNavObjects(Clone)Old";
            UnityEngine.Object.Destroy(oldNoise);
        }

        Transform spawnedTf;
        if (spawnPrefab != null)
        {
            spawnedTf = UnityEngine.Object.Instantiate(spawnPrefab, navPos, Quaternion.identity);
            spawnedTf.gameObject.name = "TempNavObjects(Clone)";
            try { spawnedTf.gameObject.tag = "noiseobject"; } catch { }
        }
        else
        {
            var marker = new GameObject("TempNavObjects(Clone)");
            marker.transform.position = navPos;
            try { marker.tag = "noiseobject"; } catch { }
            spawnedTf = marker.transform;
        }

        // Mirror Granny's exact native HandObjectFalls / objectFallFloor / objectsFallFloorTavla flags on EnemyAIGranny:
        // grannyHearObject = true; resetSafeTimer = false; startTimerSearch = false; GrannySearching = false;
        var ai = FindActiveEnemyAIGranny();
        if (ai != null && ai.enabled && ai.gameObject != null && ai.gameObject.activeInHierarchy &&
            !ai.ragdollSpawn && !ai.hitByGun && !ai.hitByArrow && !ai.hitByCar &&
            !ai.hitByPepper && !ai.freeze && !ai.bastuKilled &&
            !ai.playerGetCaught && !ai.PlayerEscaped && !ai.PlayerDead &&
            !CitlaliAnimExtras.IsKnockedOut && !CitlaliAnimExtras.IsPickpocketPullActive &&
            !MiSideIdleCircle.IsCirclingActive && !MiSideBadEnding.IsActive && !MiSideGoodEnding.IsActive &&
            !MiSideWineCup.IsCitlaliApproaching && !MiSideWineCup.IsCitlaliDrinking)
        {
            if (!ai.seePlayer && !ai.attackingPlayer && !ai.startAttack && !ai.GrannyGonnaSmack)
            {
                ai.grannyHearObject = true;
                ai.resetSafeTimer = false;
                ai.startTimerSearch = false;
                ai.GrannySearching = false;
                if (!ai.playerHiding && !ai.grannyIsFollow)
                {
                    ai.target = spawnedTf;
                    ai.waypointStop = false;
                    var nav = ai.navComponent;
                    if (nav != null && nav.enabled && nav.isOnNavMesh)
                    {
                        nav.isStopped = false;
                        nav.SetDestination(navPos);
                    }
                }
                Log?.Invoke("[NoiseAlert] Alerted Citlali to noise at " + navPos.ToString("F2") + " (raw=" + pos.ToString("F2") + ").");
            }
        }
    }

    internal static void TickUniversalDroppedItemNoise()
    {
        if (Time.timeScale <= 0.01f) return;
        var sc = SceneManager.GetActiveScene();
        if (!sc.IsValid() || !sc.isLoaded || sc.name != "Scene") return;

        // Seed any pre-existing HandObjectFalls once after scene settles so initial spawns never trigger noise
        if (!universalDropSeeded)
        {
            universalDropSeeded = true;
            var existing = UnityEngine.Object.FindObjectsOfType<HandObjectFalls>();
            if (existing != null)
            {
                for (int i = 0; i < existing.Length; i++)
                    if (existing[i] != null) SeenHandFallIds.Add(existing[i].GetInstanceID());
            }
        }

        float dt = Mathf.Min(Time.deltaTime, 0.05f);
        bool holdingNow = IsPlayerHoldingAnyGrannyItem();
        if (wasHoldingAnyGrannyItem && !holdingNow)
        {
            universalDropScanWindow = 0.50f;
            universalDropScanCooldown = 0f;
            universalDropRefPos = ResolveRealWineDropPos();
        }
        wasHoldingAnyGrannyItem = holdingNow;

        if (universalDropScanWindow > 0f)
        {
            universalDropScanWindow -= dt;
            universalDropScanCooldown -= dt;
            if (universalDropScanCooldown <= 0f)
            {
                universalDropScanCooldown = 0.05f;
                var allHof = UnityEngine.Object.FindObjectsOfType<HandObjectFalls>();
                if (allHof != null)
                {
                    for (int i = 0; i < allHof.Length; i++)
                    {
                        var hof = allHof[i];
                        if (hof == null || !hof.gameObject.activeInHierarchy) continue;
                        int id = hof.GetInstanceID();
                        if (!SeenHandFallIds.Add(id)) continue;

                        GameObject rootGo = hof.ParentObject != null ? hof.ParentObject : (hof.transform.parent != null ? hof.transform.parent.gameObject : hof.gameObject);
                        if (rootGo == null) continue;
                        string rName = rootGo.name;
                        // Vas & Safe/Padlock cards already have dedicated drop trackers calling EmitNoiseAlertForCitlali
                        if (string.Equals(rName, "Vas(Clone)", StringComparison.Ordinal) ||
                            string.Equals(rName, "Vas", StringComparison.Ordinal) ||
                            rName.IndexOf("BrunnsVev", StringComparison.OrdinalIgnoreCase) >= 0 ||
                            rName.IndexOf("CodePlatta", StringComparison.OrdinalIgnoreCase) >= 0)
                            continue;

                        var rb = rootGo.GetComponent<Rigidbody>();
                        if (rb == null) continue;
                        if (universalDropRefPos.sqrMagnitude > 0.01f &&
                            Vector3.Distance(rb.transform.position, universalDropRefPos) > 7.5f)
                            continue;

                        TrackedDroppedItems.Add(new TrackedDroppedItem
                        {
                            Hof = hof,
                            Rb = rb,
                            Elapsed = 0f,
                            PrevVelY = rb.velocity.y,
                            SeenFalling = false,
                            Impacted = false,
                            PostImpactWait = 0f
                        });
                    }
                }
            }
        }

        for (int i = TrackedDroppedItems.Count - 1; i >= 0; i--)
        {
            var item = TrackedDroppedItems[i];
            if (item.Rb == null || item.Rb.gameObject == null || !item.Rb.gameObject.activeInHierarchy)
            {
                TrackedDroppedItems.RemoveAt(i);
                continue;
            }

            if (!item.Impacted)
            {
                int status = TickDroppedBodyImpact(item.Rb, ref item.Elapsed, ref item.PrevVelY, ref item.SeenFalling, dt);
                if (status < 0)
                {
                    TrackedDroppedItems.RemoveAt(i);
                    continue;
                }
                if (status > 0)
                {
                    item.Impacted = true;
                    item.PostImpactWait = 0f;
                }
                continue;
            }

            // Wait 0.06s after surface contact so native HandObjectFalls.OnTriggerEnter runs first on "golv" floors
            item.PostImpactWait += dt;
            if (item.PostImpactWait < 0.06f) continue;

            Vector3 emitPos = item.Rb.transform.position;
            bool nativeAudioPlaying = false;
            var srcs = item.Rb.GetComponentsInChildren<AudioSource>(true);
            if (srcs != null)
            {
                for (int s = 0; s < srcs.Length; s++)
                {
                    if (srcs[s] != null && srcs[s].isPlaying && srcs[s].volume > 0.05f)
                    {
                        nativeAudioPlaying = true;
                        break;
                    }
                }
            }

            if (!nativeAudioPlaying && item.Hof != null && item.Hof.ObjectLjud != null)
                AudioSource.PlayClipAtPoint(item.Hof.ObjectLjud, emitPos, Mathf.Clamp01(0.95f * MiSideMusic.SfxVolume));

            bool nativeAlertActive = false;
            var ai = FindActiveEnemyAIGranny();
            if (ai != null && ai.grannyHearObject)
            {
                var existingMarker = GameObject.Find("TempNavObjects(Clone)");
                if (existingMarker != null && Vector3.Distance(existingMarker.transform.position, emitPos) < 4.5f)
                    nativeAlertActive = true;
            }

            if (!nativeAlertActive)
            {
                bool needFallbackSfx = !nativeAudioPlaying && (item.Hof == null || item.Hof.ObjectLjud == null);
                EmitNoiseAlertForCitlali(emitPos, needFallbackSfx, 0.90f);
                Log?.Invoke("[DropNoise] " + item.Rb.gameObject.name + " hit surface -> ensured sound & Citlali alert at " + emitPos.ToString("F2"));
            }

            TrackedDroppedItems.RemoveAt(i);
        }
    }

    private static void EmitKitchenBookNoise(Vector3 pos)
    {
        if (Time.time - lastBookNoiseAt < 1.5f) return;
        lastBookNoiseAt = Time.time;
        EmitNoiseAlertForCitlali(pos, true, 0.85f);
        Log?.Invoke("Kitchen book fell -> spawned native noise alert for Citlali at " + pos);
    }

    private static void RestoreKitchenBook(KitchenBookInstance b)
    {
        if (b == null || b.Go == null) return;
        if (b.Rb != null)
        {
            b.Rb.velocity = Vector3.zero;
            b.Rb.angularVelocity = Vector3.zero;
            b.Rb.isKinematic = true;
        }
        b.Go.transform.position = b.RestPos;
        b.Go.transform.rotation = Quaternion.identity;
        b.Fallen = false;
        b.NoiseEmitted = false;
        b.FallenAt = 0f;
        b.CitlaliNearTime = 0f;
    }

    internal static void ResetAllKitchenBooks()
    {
        for (int i = 0; i < KitchenBooks.Count; i++)
            RestoreKitchenBook(KitchenBooks[i]);
    }

    internal static void TickKitchenBooks()
    {
        if (KitchenBooks.Count == 0 || Time.timeScale <= 0.01f) return;
        var cam = Camera.main;
        Vector3 playerPos = cam != null ? cam.transform.position : Vector3.zero;
        bool hasPlayer = cam != null;

        if (cachedKitchenAi == null)
            cachedKitchenAi = Fast.Find<EnemyAIGranny>();
        bool citlaliActive = cachedKitchenAi != null && cachedKitchenAi.gameObject.activeInHierarchy &&
                             !cachedKitchenAi.hitByGun && !cachedKitchenAi.hitByArrow && !cachedKitchenAi.hitByCar;
        Vector3 citlaliPos = citlaliActive ? cachedKitchenAi.transform.position : Vector3.zero;

        bool citlaliTidyTriggered = false;
        float dt = Mathf.Min(Time.deltaTime, 0.05f);

        for (int i = 0; i < KitchenBooks.Count; i++)
        {
            var b = KitchenBooks[i];
            if (b == null || b.Go == null || b.Rb == null) continue;

            if (!b.Fallen)
            {
                // Player bumps up close against the sideboard/books -> book tumbles off with physics!
                if (hasPlayer && playerPos.y >= 13.0f && playerPos.y <= 18.8f && playerPos.x <= 8.55f)
                {
                    float dx = playerPos.x - b.RestPos.x;
                    float dz = playerPos.z - b.RestPos.z;
                    if (dx * dx + dz * dz < 1.30f * 1.30f)
                    {
                        b.Fallen = true;
                        b.NoiseEmitted = false;
                        b.FallenAt = Time.time;
                        b.CitlaliNearTime = 0f;
                        b.Rb.isKinematic = false;
                        // Push cleanly outward (+X) off West_KitchenTumb with natural spin
                        float zJitter = ((i % 3) - 1) * 0.45f;
                        b.Rb.AddForce(new Vector3(2.2f, 0.75f, zJitter), ForceMode.VelocityChange);
                        b.Rb.AddTorque(new Vector3(zJitter * 2.5f, 1.4f, -4.5f), ForceMode.VelocityChange);
                    }
                }
            }
            else
            {
                float age = Time.time - b.FallenAt;
                Vector3 curPos = b.Go.transform.position;
                // Emit impact sound + alert Citlali once book hits the floor (or 0.40s after knock)
                if (!b.NoiseEmitted && (curPos.y < 13.85f || age >= 0.42f))
                {
                    b.NoiseEmitted = true;
                    EmitKitchenBookNoise(curPos);
                }

                // Citlali walks over to inspect fallen book -> neatly puts books back upright!
                if (citlaliActive && age >= 2.5f)
                {
                    float cdx = citlaliPos.x - curPos.x;
                    float cdz = citlaliPos.z - curPos.z;
                    float cdy = Mathf.Abs(citlaliPos.y - 13.27f);
                    if (cdy < 2.2f && cdx * cdx + cdz * cdz < 3.8f * 3.8f)
                    {
                        b.CitlaliNearTime += dt;
                        if (b.CitlaliNearTime >= 1.0f) citlaliTidyTriggered = true;
                    }
                }

                // Fallback auto-reset timer (35s after falling, when player is not right against the sideboard)
                if (age >= 35.0f)
                {
                    bool playerTooClose = hasPlayer &&
                        (playerPos.x - b.RestPos.x) * (playerPos.x - b.RestPos.x) +
                        (playerPos.z - b.RestPos.z) * (playerPos.z - b.RestPos.z) < 1.8f * 1.8f;
                    if (!playerTooClose)
                        RestoreKitchenBook(b);
                }
            }
        }

        if (citlaliTidyTriggered)
        {
            ResetAllKitchenBooks();
            Log?.Invoke("Citlali tidied fallen kitchen books back onto West_KitchenTumb.");
        }
    }

    private static void CreateKitchenKnifeSystem(bool addInteract)
    {
        if (kitchenKnifeMesh == null) return;
        kitchenKnifeSystemRoot = new GameObject("MiSide_KitchenKnifeAndCutBoard");
        kitchenKnifeSystemRoot.transform.position = Vector3.zero;
        kitchenKnifeSystemRoot.transform.rotation = Quaternion.identity;

        kitchenKnifeGo = new GameObject("MiSide_KitchenKnife");
        kitchenKnifeGo.transform.SetParent(kitchenKnifeSystemRoot.transform, false);
        kitchenKnifeGo.transform.position = kitchenKnifeSlotPos;
        kitchenKnifeGo.transform.rotation = Quaternion.identity;
        kitchenKnifeGo.transform.localScale = Vector3.one;
        kitchenKnifeGo.AddComponent<MeshFilter>().sharedMesh = kitchenKnifeMesh;
        var kmr = kitchenKnifeGo.AddComponent<MeshRenderer>();
        kmr.sharedMaterials = new[] { Materials.TryGetValue("KitchenSmallStaff", out var km) ? km : Materials["RoomWall"] };
        kmr.shadowCastingMode = ShadowCastingMode.On;
        kmr.receiveShadows = true;

        holdingKitchenKnife = false;
        melonPlacedOnBoard = false;
        melonCutOnBoard = false;
        knifeSlashTimer = 0f;
        knifeSlashTriggeredCut = false;
        cachedPickUp = null;
        cachedGuillotine = null;
        boardWholeMelonGo = null;
        boardSplitMelonGo = null;
        cutBoardInteractCol = null;
        knifeBlockInteractCol = null;

        if (addInteract)
        {
            var cbGo = new GameObject("MiSide_KitchenCutBoardInteract");
            cbGo.transform.SetParent(kitchenKnifeSystemRoot.transform, false);
            cbGo.transform.position = cutBoardCenter;
            cutBoardInteractCol = cbGo.AddComponent<BoxCollider>();
            cutBoardInteractCol.center = new Vector3(0f, 0.08f, 0f);
            cutBoardInteractCol.size = new Vector3(Mathf.Max(cutBoardSize.x, 0.85f), 0.24f, Mathf.Max(cutBoardSize.z, 1.35f));

            var kbGo = new GameObject("MiSide_KitchenKnifeBlockInteract");
            kbGo.transform.SetParent(kitchenKnifeSystemRoot.transform, false);
            kbGo.transform.position = knifeBlockCenter;
            knifeBlockInteractCol = kbGo.AddComponent<BoxCollider>();
            knifeBlockInteractCol.center = Vector3.zero;
            knifeBlockInteractCol.size = new Vector3(Mathf.Max(knifeBlockSize.x, 0.65f), Mathf.Max(knifeBlockSize.y, 1.05f), Mathf.Max(knifeBlockSize.z, 0.65f));
        }
        Log?.Invoke("Installed Kitchen Cutting Board & Knife Block interactive melon-cutting station (interact=" + addInteract + ").");
    }

    private static PickUp EnsurePickUp()
    {
        if (cachedPickUp == null) cachedPickUp = Fast.Find<PickUp>();
        return cachedPickUp;
    }

    private static giljotinTrigger EnsureGuillotine()
    {
        if (cachedGuillotine == null)
        {
            foreach (var obj in Resources.FindObjectsOfTypeAll(Il2CppType.Of<giljotinTrigger>()))
            {
                var gt = obj.TryCast<giljotinTrigger>();
                if (gt != null && gt.gameObject.scene.handle == SceneManager.GetActiveScene().handle)
                {
                    cachedGuillotine = gt;
                    break;
                }
            }
        }
        return cachedGuillotine;
    }

    private static bool IsPlayerHoldingMelon()
    {
        var p = EnsurePickUp();
        return p != null && p.melon != null && p.melon.activeInHierarchy;
    }

    private static bool IsPlayerHoldingAnyGrannyItem()
    {
        var p = EnsurePickUp();
        if (p == null) return false;
        if (p.melon != null && p.melon.activeInHierarchy) return true;
        if (p.dropObjectButton != null && p.dropObjectButton.activeInHierarchy) return true;
        return p.dropObject;
    }

    private static void ReturnKitchenKnifeToBlock()
    {
        holdingKitchenKnife = false;
        knifeSlashTimer = 0f;
        knifeSlashTriggeredCut = false;
        if (kitchenKnifeGo != null && kitchenKnifeSystemRoot != null)
        {
            kitchenKnifeGo.transform.SetParent(kitchenKnifeSystemRoot.transform, false);
            kitchenKnifeGo.transform.position = kitchenKnifeSlotPos;
            kitchenKnifeGo.transform.rotation = Quaternion.identity;
            kitchenKnifeGo.transform.localScale = Vector3.one;
        }
    }

    internal static KitchenCutAction EvaluateKitchenCutCollider(Collider col)
    {
        if (col == null || kitchenKnifeSystemRoot == null || melonCutOnBoard) return KitchenCutAction.None;
        bool isCutBoard = (col == cutBoardInteractCol) ||
                          (boardWholeMelonGo != null && col.transform.IsChildOf(boardWholeMelonGo.transform));
        if (isCutBoard)
        {
            if (!melonPlacedOnBoard && !holdingKitchenKnife && IsPlayerHoldingMelon())
                return KitchenCutAction.PlaceMelon;
            if (melonPlacedOnBoard && holdingKitchenKnife && knifeSlashTimer <= 0f)
                return KitchenCutAction.CutMelon;
            return KitchenCutAction.None;
        }
        if (col == knifeBlockInteractCol)
        {
            if (holdingKitchenKnife) return KitchenCutAction.ReturnKnife;
            if (!IsPlayerHoldingAnyGrannyItem() && !MiSideCooking.IsHoldingAnyItem && !MiSideWineCup.IsHoldingCup && !MiSideLivingRoomTV.IsHoldingRemote) return KitchenCutAction.GrabKnife;
        }
        return KitchenCutAction.None;
    }

    internal static void ExecuteKitchenCutAction(KitchenCutAction action, Camera cam)
    {
        if (action == KitchenCutAction.None || melonCutOnBoard) return;
        var p = EnsurePickUp();
        var gt = EnsureGuillotine();

        if (action == KitchenCutAction.PlaceMelon)
        {
            if (p != null)
            {
                if (p.melon != null) p.melon.SetActive(false);
                if (p.dropObjectButton != null) p.dropObjectButton.SetActive(false);
                if (p.melonText != null) p.melonText.SetActive(false);
                if (p.somethingInsideMelonText != null) p.somethingInsideMelonText.SetActive(false);
                p.pickUp = false;
                p.readyPickUp = false;
                p.dropObject = false;
                p.placeObject = false;
                if (p.placeMelon != null) AudioSource.PlayClipAtPoint(p.placeMelon, cutBoardCenter, 0.9f);
            }
            // CRITICAL FIX: Also clear InventoryController.havemelon so picking up the revealed key NEVER spawns a duplicate melon!
            foreach (var inv in UnityEngine.Object.FindObjectsOfType<InventoryController>())
            {
                if (inv == null) continue;
                inv.havemelon = false;
                if (inv.melon != null) inv.melon.SetActive(false);
                if (inv.melonText != null) inv.melonText.SetActive(false);
                if (inv.somethingInsideMelonText != null) inv.somethingInsideMelonText.SetActive(false);
                if (inv.dropObjectButton != null) inv.dropObjectButton.SetActive(false);
            }
            if (boardWholeMelonGo != null) UnityEngine.Object.Destroy(boardWholeMelonGo);
            if (gt != null && gt.melon != null)
            {
                // Preserve exact native world scale (0.0307, 0.0307, 0.0502) and lay HORIZONTALLY along cutting board (+Z center = +0.16u away from handle)!
                Vector3 nativeScale = gt.melon.transform.lossyScale;
                if (nativeScale.sqrMagnitude < 1e-6f || nativeScale.x > 0.25f)
                    nativeScale = new Vector3(0.0307f, 0.0307f, 0.0502f);
                boardWholeMelonGo = UnityEngine.Object.Instantiate(gt.melon);
                boardWholeMelonGo.name = "MiSide_CutBoardMelon";
                boardWholeMelonGo.transform.SetParent(kitchenKnifeSystemRoot.transform, false);
                boardWholeMelonGo.transform.localScale = nativeScale;
                boardWholeMelonGo.transform.rotation = Quaternion.Euler(0f, 0f, 0f);
                boardWholeMelonGo.transform.position = cutBoardCenter + new Vector3(0f, 0.24f, 0.16f);
                boardWholeMelonGo.SetActive(true);
                foreach (var rb in boardWholeMelonGo.GetComponentsInChildren<Rigidbody>(true))
                    if (rb != null) UnityEngine.Object.Destroy(rb);
                foreach (var col in boardWholeMelonGo.GetComponentsInChildren<Collider>(true))
                    if (col != null) col.enabled = false;
                var mr = boardWholeMelonGo.GetComponentInChildren<MeshRenderer>(true);
                if (mr != null)
                {
                    mr.enabled = true;
                    if (mr.bounds.size.y > 0.01f)
                    {
                        float dy = (cutBoardCenter.y + 0.025f) - mr.bounds.min.y;
                        boardWholeMelonGo.transform.position += new Vector3(0f, dy, 0f);
                    }
                }
            }
            melonPlacedOnBoard = true;
            Log?.Invoke("Placed Melon HORIZONTALLY onto Mila's Kitchen Cutting Board & cleared InventoryController.havemelon!");
        }
        else if (action == KitchenCutAction.GrabKnife)
        {
            if (kitchenKnifeGo == null || cam == null) return;
            holdingKitchenKnife = true;
            knifeSlashTimer = 0f;
            knifeSlashTriggeredCut = false;
            kitchenKnifeGo.transform.SetParent(cam.transform, false);
            // Hold knife properly by the handle in right hand, steel blade pointing forward-left with cutting edge DOWN!
            kitchenKnifeGo.transform.localPosition = KnifeHeldLocalPos;
            kitchenKnifeGo.transform.localRotation = KnifeHeldLocalRot;
            kitchenKnifeGo.transform.localScale = KnifeHeldLocalScale;
            if (p != null && p.plockaUppObject != null)
                AudioSource.PlayClipAtPoint(p.plockaUppObject, knifeBlockCenter, 0.85f);
            Log?.Invoke("Grabbed full Chef's Knife from Knife Block.");
        }
        else if (action == KitchenCutAction.ReturnKnife)
        {
            ReturnKitchenKnifeToBlock();
            if (p != null && p.plockaUppObject != null)
                AudioSource.PlayClipAtPoint(p.plockaUppObject, knifeBlockCenter, 0.75f);
            Log?.Invoke("Returned Kitchen Knife to Knife Block.");
        }
        else if (action == KitchenCutAction.CutMelon)
        {
            knifeSlashTimer = 0.30f;
            knifeSlashTriggeredCut = false;
        }
    }

    internal static void ForceDropKitchenKnifeOnKo()
    {
        if (holdingKitchenKnife)
            ReturnKitchenKnifeToBlock();
    }

    private static readonly Vector3 KnifeHeldLocalPos = new Vector3(0.34f, -0.26f, 0.56f);
    private static readonly Quaternion KnifeHeldLocalRot = new Quaternion(0.54855f, 0.57421f, -0.37265f, -0.48011f);
    private static readonly Vector3 KnifeHeldLocalScale = Vector3.one * 0.62f;

    private static void CompleteKitchenMelonSlice()
    {
        melonCutOnBoard = true;
        var gt = EnsureGuillotine();
        if (gt != null && gt.ObjectLjud != null)
            AudioSource.PlayClipAtPoint(gt.ObjectLjud, cutBoardCenter, 0.95f);

        if (boardWholeMelonGo != null)
        {
            UnityEngine.Object.Destroy(boardWholeMelonGo);
            boardWholeMelonGo = null;
        }
        if (boardSplitMelonGo != null)
        {
            UnityEngine.Object.Destroy(boardSplitMelonGo);
            boardSplitMelonGo = null;
        }
        if (gt != null && gt.deladMelon != null)
        {
            boardSplitMelonGo = new GameObject("MiSide_CutBoardSplitMelon");
            boardSplitMelonGo.transform.SetParent(kitchenKnifeSystemRoot.transform, false);
            var src1 = gt.deladMelon.transform.Find("MelonDel1");
            var src2 = gt.deladMelon.transform.Find("MelonDel2");
            Vector3 nativeScale = new Vector3(0.0307f, 0.0307f, 0.0502f);
            if (src1 != null && src1.lossyScale.x > 0.005f && src1.lossyScale.x < 0.25f)
                nativeScale = src1.lossyScale;

            var srcs = new[] { src1, src2 };
            float[] zOffs = { 0.16f - 0.30f, 0.16f + 0.30f };
            float[] pitchDegs = { +18f, -18f };
            for (int hi = 0; hi < 2; hi++)
            {
                if (srcs[hi] == null) continue;
                var half = UnityEngine.Object.Instantiate(srcs[hi].gameObject);
                half.name = "MiSide_MelonHalf_" + (hi + 1);
                half.transform.SetParent(boardSplitMelonGo.transform, false);
                half.transform.localScale = nativeScale;
                half.transform.rotation = Quaternion.Euler(pitchDegs[hi], 0f, 0f) * srcs[hi].localRotation;
                half.transform.position = cutBoardCenter + new Vector3(0f, 0.22f, zOffs[hi]);
                half.SetActive(true);
                foreach (var rb in half.GetComponentsInChildren<Rigidbody>(true))
                    if (rb != null) UnityEngine.Object.Destroy(rb);
                foreach (var col in half.GetComponentsInChildren<Collider>(true))
                    if (col != null) col.enabled = false;
                var hmr = half.GetComponentInChildren<MeshRenderer>(true);
                if (hmr != null)
                {
                    hmr.enabled = true;
                    if (hmr.bounds.size.y > 0.01f)
                    {
                        float dy = (cutBoardCenter.y + 0.020f) - hmr.bounds.min.y;
                        half.transform.position += new Vector3(0f, dy, 0f);
                    }
                }
            }
        }
        // Disable the cutting-board interaction collider once the melon is sliced so its 0.24u-tall
        // BoxCollider NEVER blocks the player's (E) pickup raycast on small keys resting on the board!
        if (cutBoardInteractCol != null)
            cutBoardInteractCol.enabled = false;

        // Reveal the EXACT native secret key/item inside the Melon at its 100% original Granny world scale!
        if (gt != null && gt.keyShow != null)
        {
            var keyRoot = gt.keyShow;
            Vector3 dropPos = cutBoardCenter + new Vector3(0f, 0.14f, 0.16f);
            keyRoot.SetActive(true);

            var targets = new List<Transform>();
            if (keyRoot.GetComponent<MeshRenderer>() != null)
                targets.Add(keyRoot.transform);
            for (int ci = 0; ci < keyRoot.transform.childCount; ci++)
            {
                var ch = keyRoot.transform.GetChild(ci);
                if (ch != null && ch.gameObject.activeInHierarchy)
                    targets.Add(ch);
            }
            if (targets.Count == 0)
                targets.Add(keyRoot.transform);

            for (int ti = 0; ti < targets.Count; ti++)
            {
                var itemTf = targets[ti];
                // Detach back to world root keeping EXACT native Granny world scale (NO artificial rescaling!).
                itemTf.SetParent(null, true);
                itemTf.position = dropPos;

                Renderer[] rends = itemTf.GetComponentsInChildren<Renderer>(true);
                bool hasBounds = false;
                Bounds b = default(Bounds);
                if (rends != null)
                {
                    for (int ri = 0; ri < rends.Length; ri++)
                    {
                        var r = rends[ri];
                        if (r == null) continue;
                        r.enabled = true;
                        if (!hasBounds) { b = r.bounds; hasBounds = true; }
                        else b.Encapsulate(r.bounds);
                    }
                }
                if (hasBounds && b.size.y > 0.005f)
                {
                    float dy = (cutBoardCenter.y + 0.032f) - b.min.y;
                    itemTf.position += new Vector3(0f, dy, 0f);
                }

                foreach (var col in itemTf.GetComponentsInChildren<Collider>(true))
                    if (col != null) col.enabled = true;
                var krb = itemTf.GetComponent<Rigidbody>();
                if (krb != null) { krb.velocity = Vector3.zero; krb.angularVelocity = Vector3.zero; }
            }
            var rootRb = keyRoot.GetComponent<Rigidbody>();
            if (rootRb != null) { rootRb.velocity = Vector3.zero; rootRb.angularVelocity = Vector3.zero; }
            Log?.Invoke("Sliced Melon on Kitchen Cutting Board -> revealed native-scale pickable item under '" + keyRoot.name + "' (targets=" + targets.Count + ")!");
        }
    }

    internal static void TickKitchenKnifeSystem(Camera cam)
    {
        if (!holdingKitchenKnife || kitchenKnifeGo == null) return;
        // Auto-return knife to block if player walks ~1 Citlali height (> 4.6u) away, picks up another item, or presses Space!
        bool tooFar = cam != null && Vector3.Distance(cam.transform.position, knifeBlockCenter) > 4.6f;
        if (knifeSlashTimer <= 0f && (tooFar || IsPlayerHoldingAnyGrannyItem() || Input.GetKeyDown(KeyCode.Space)))
        {
            ReturnKitchenKnifeToBlock();
            return;
        }
        if (cam != null && kitchenKnifeGo.transform.parent != cam.transform)
        {
            kitchenKnifeGo.transform.SetParent(cam.transform, false);
            kitchenKnifeGo.transform.localScale = KnifeHeldLocalScale;
        }
        if (knifeSlashTimer > 0f)
        {
            knifeSlashTimer -= Mathf.Min(Time.deltaTime, 0.05f);
            float t = 1f - Mathf.Clamp01(knifeSlashTimer / 0.30f); // 0 -> 1
            float swing = Mathf.Sin(t * Mathf.PI);
            kitchenKnifeGo.transform.localPosition = KnifeHeldLocalPos + new Vector3(-0.14f * swing, -0.14f * swing, 0.14f * swing);
            kitchenKnifeGo.transform.localRotation = Quaternion.Euler(42f * swing, -14f * swing, 0f) * KnifeHeldLocalRot;
            if (!knifeSlashTriggeredCut && t >= 0.45f)
            {
                knifeSlashTriggeredCut = true;
                CompleteKitchenMelonSlice();
            }
            if (knifeSlashTimer <= 0f)
                ReturnKitchenKnifeToBlock();
        }
        else
        {
            float bob = Mathf.Sin(Time.time * 2.2f) * 0.008f;
            kitchenKnifeGo.transform.localPosition = KnifeHeldLocalPos + new Vector3(0f, bob, 0f);
            kitchenKnifeGo.transform.localRotation = KnifeHeldLocalRot;
        }
    }

    private static void SpawnSleepyPillowsAt(Vector3 carpetCenter, string roomTag, bool addPhysics)
    {
        if (sleepyPillowDefs == null || sleepyPillowDefs.Length == 0) return;
        if (!Materials.TryGetValue("CozyPillows", out var pillowMat)) return;

        if (sleepyPillowsRoot == null)
        {
            sleepyPillowsRoot = new GameObject("MiSide_SleepyFloorPillows");
            sleepyPillowsRoot.transform.position = Vector3.zero;
            sleepyPillowsRoot.transform.rotation = Quaternion.identity;
        }

        for (int i = 0; i < sleepyPillowDefs.Length; i++)
        {
            var def = sleepyPillowDefs[i];
            if (def == null || def.Mesh == null) continue;
            var go = new GameObject("MiSide_SleepyPillow_" + roomTag + "_" + (i + 1));
            go.transform.SetParent(sleepyPillowsRoot.transform, false);
            // Place flush ON TOP of the bedroom center carpet (zero floating!)
            go.transform.localPosition = new Vector3(
                carpetCenter.x + def.Dx,
                carpetCenter.y + def.Size.y * 0.5f + 0.01f,
                carpetCenter.z + def.Dz);
            go.transform.localRotation = Quaternion.Euler(0f, (i * 37f) % 360f, 0f);
            go.AddComponent<MeshFilter>().sharedMesh = def.Mesh;
            var mr = go.AddComponent<MeshRenderer>();
            mr.sharedMaterials = new[] { pillowMat };
            mr.shadowCastingMode = ShadowCastingMode.On;
            mr.receiveShadows = true;

            if (addPhysics)
            {
                var bc = go.AddComponent<BoxCollider>();
                bc.center = Vector3.zero;
                bc.size = new Vector3(def.Size.x * 0.88f, Mathf.Max(def.Size.y * 0.92f, 0.08f), def.Size.z * 0.88f);
                var rb = go.AddComponent<Rigidbody>();
                rb.mass = 0.6f;
                rb.drag = 2.8f;
                rb.angularDrag = 3.0f;
                rb.useGravity = true;
                rb.isKinematic = false;
                rb.interpolation = RigidbodyInterpolation.Interpolate;
                rb.collisionDetectionMode = CollisionDetectionMode.ContinuousDynamic;
            }
        }
        Log?.Invoke("Spawned " + sleepyPillowDefs.Length + " flush pushable Sleepy floor cushions in " + roomTag + " bedroom (physics=" + addPhysics + ").");
    }

    private static void RelocateExtraLockBox()
    {
        if (extraLockMotorMesh == null || extraLockRelocated) return;
        int activeHandle = SceneManager.GetActiveScene().handle;
        Transform spakRoot = null;
        foreach (var obj in Resources.FindObjectsOfTypeAll(Il2CppType.Of<Transform>()))
        {
            var tf = obj.TryCast<Transform>();
            if (tf == null || tf.gameObject.scene.handle != activeHandle || tf.name != "SpakDoorLock") continue;
            spakRoot = tf;
            break;
        }
        if (spakRoot == null) return;

        Transform lockMotor = spakRoot.Find("LockMotor");
        if (lockMotor != null)
        {
            var mf = lockMotor.GetComponent<MeshFilter>();
            if (mf != null)
            {
                extraLockMotorFilter = mf;
                extraLockMotorOrigMesh = mf.sharedMesh;
                mf.sharedMesh = extraLockMotorMesh;
            }
        }

        // Rigidly relocate SpakBoxLock, Spak (keeping Anim Spak local rotation intact!), SkruvParent1..4
        // (keeping SkruvSpakBox local unscrew animation intact!), and the 4 backyard box frame colliders
        // via a uniform-scale pivot under SpakDoorLock matching Export-ExtraLock.py's exact transform!
        var pivotGo = new GameObject("MiSide_ExtraLockRelocatePivot");
        pivotGo.transform.SetParent(spakRoot, false);
        pivotGo.transform.position = extraLockSrcOrigin;
        pivotGo.transform.rotation = Quaternion.identity;

        int moved = 0;
        string[] directChildren = { "SpakBoxLock", "Spak", "SkruvParent1", "SkruvParent2", "SkruvParent3", "SkruvParent4" };
        for (int i = 0; i < directChildren.Length; i++)
        {
            var ch = spakRoot.Find(directChildren[i]);
            if (ch != null)
            {
                ch.SetParent(pivotGo.transform, true);
                moved++;
            }
        }
        if (lockMotor != null)
        {
            string[] boxColliders = { "Collider", "Collider (1)", "Collider (2)", "Collider (3)" };
            for (int i = 0; i < boxColliders.Length; i++)
            {
                var bc = lockMotor.Find(boxColliders[i]);
                if (bc != null)
                {
                    bc.SetParent(pivotGo.transform, true);
                    moved++;
                }
            }
        }

        pivotGo.transform.position = extraLockDstOrigin;
        pivotGo.transform.rotation = Quaternion.Euler(0f, extraLockRotYDeg, 0f);
        extraLockRelocated = true;
        Log?.Invoke("Relocated Extra-Lock screwdriver box & conduit from Backyard to Dining Room East wall (" +
            extraLockDstOrigin + ", rotY=" + extraLockRotYDeg + ", parts=" + moved + ").");
    }

    private static void ReplaceSecretBookshelfWithWardrobe()
    {
        if (secretWardrobeMesh == null || !Materials.TryGetValue("Bedroom Wardrobe", out var wardrobeMat)) return;
        int activeHandle = SceneManager.GetActiveScene().handle;
        foreach (var obj in Resources.FindObjectsOfTypeAll(Il2CppType.Of<Transform>()))
        {
            var tf = obj.TryCast<Transform>();
            if (tf == null || tf.gameObject.scene.handle != activeHandle || tf.name != "movingBookshelf") continue;
            var mf = tf.GetComponent<MeshFilter>();
            var mr = tf.GetComponent<MeshRenderer>();
            if (mf == null || mr == null) continue;

            secretBookshelfFilter = mf;
            secretBookshelfRenderer = mr;
            secretBookshelfOrigMesh = mf.sharedMesh;
            secretBookshelfOrigMats = mr.sharedMaterials;
            mf.sharedMesh = secretWardrobeMesh;
            mr.sharedMaterials = new[] { wardrobeMat };

            var bc = tf.GetComponent<BoxCollider>();
            if (bc != null)
            {
                secretBookshelfCollider = bc;
                secretBookshelfOrigColCenter = bc.center;
                secretBookshelfOrigColSize = bc.size;
                bc.center = secretWardrobeColCenter;
                bc.size = secretWardrobeColSize;
            }
            Log?.Invoke("Replaced secret movingBookshelf (Slendrina's Mom room) with sliding MiSide Wardrobe.");
            return;
        }
    }

    private static void CreateBackyardDining(bool addColliders)
    {
        if (backyardDiningMesh == null) return;
        backyardDining = new GameObject("MiSide_BackyardDiningSet");
        backyardDining.transform.position = Vector3.zero;
        backyardDining.transform.rotation = Quaternion.identity;
        backyardDining.AddComponent<MeshFilter>().sharedMesh = backyardDiningMesh;
        var r = backyardDining.AddComponent<MeshRenderer>();
        r.sharedMaterials = new[] { Materials["Kitchen TableChairs"] };
        r.shadowCastingMode = ShadowCastingMode.On;
        r.receiveShadows = true;
        if (addColliders)
            AddBoxColliders(backyardDining, "MiSide_BackyardDining_Col_", backyardDiningColCenters, backyardDiningColSizes);
        Log?.Invoke("Installed scaled Mila kitchen table + 4 Mila dining chairs by backyard door (colliders=" +
            (addColliders && backyardDiningColCenters != null ? backyardDiningColCenters.Length : 0) + ").");
    }

    private static void CreateSofaChairs(bool addColliders)
    {
        if (sofaChairMesh == null) return;
        sofaChairs = new GameObject("MiSide_SofaChairs");
        sofaChairs.transform.position = Vector3.zero;
        sofaChairs.transform.rotation = Quaternion.identity;
        sofaChairs.AddComponent<MeshFilter>().sharedMesh = sofaChairMesh;
        var r = sofaChairs.AddComponent<MeshRenderer>();
        r.sharedMaterials = new[] { Materials["SofaChair"], Materials["SofaWoodenBase"] };
        r.shadowCastingMode = ShadowCastingMode.On;
        r.receiveShadows = true;
        if (addColliders)
        {
            // Exact tight BoxColliders matching both armchairs in miside-sofa-chair.bin:
            // 1) TV Room armchair (Image 3 left): lo=[-13.23, 13.25, -10.45], hi=[-9.813, 16.004, -7.028]
            // 2) Living Room SW armchair:         lo=[-20.65, 13.25,  -1.40], hi=[-17.131, 16.004,  2.121]
            AddBoxColliders(sofaChairs, "MiSide_SofaChair_Col_",
                new[] { new Vector3(-11.52f, 14.63f, -8.74f), new Vector3(-18.89f, 14.63f, 0.36f) },
                new[] { new Vector3(3.38f, 2.75f, 3.38f), new Vector3(3.48f, 2.75f, 3.48f) });
        }
        Log?.Invoke("Installed Mila living room sofa chairs (addColliders=" + addColliders + ")");
    }

    private static void CreateBathroomWindow()
    {
        if (bathroomWindowMesh == null) return;
        bathroomWindow = new GameObject("MiSide_BathroomWindow");
        bathroomWindow.transform.position = new Vector3(19.631f, 23.917f, 5.775f);
        bathroomWindow.transform.rotation = Quaternion.LookRotation(new Vector3(-1f, 0f, 0f), Vector3.up);
        bathroomWindow.AddComponent<MeshFilter>().sharedMesh = bathroomWindowMesh;
        var r = bathroomWindow.AddComponent<MeshRenderer>();
        r.sharedMaterials = new[] {
            Materials["KitchenWindows"],
            Materials["KitchenWindows Glass"],
            Materials["ColorEmission Street"],
            Materials["KitchenCurtainsAndCarpet"],
            Materials["KitchenCurtainsAndCarpet Fade"]
        };
        r.shadowCastingMode = ShadowCastingMode.On;
        r.receiveShadows = true;

        AttachWindowSunEffects(bathroomWindow, 3.15f, 2.55f, 0.85f, 16.5f);
        Log?.Invoke("Installed Mila kitchen-style window in bathroom with sill, curtains, glass, volumetric sunbeam & directional window light");
    }

    private static void CreateLivingSofaAndPlant(bool addColliders)
    {
        if (livingSofaMesh == null) return;
        livingSofa = new GameObject("MiSide_LivingRoomSofaAndPlant");
        livingSofa.transform.position = Vector3.zero;
        livingSofa.transform.rotation = Quaternion.identity;
        livingSofa.AddComponent<MeshFilter>().sharedMesh = livingSofaMesh;
        var r = livingSofa.AddComponent<MeshRenderer>();
        r.sharedMaterials = new[] {
            Materials["CornerSofa"],
            Materials["CornerSofaCover"],
            Materials["BigPlant1"],
            Materials["BigPlant1 Leafs"]
        };
        r.shadowCastingMode = ShadowCastingMode.On;
        r.receiveShadows = true;
        if (addColliders)
        {
            // Exact tight BoxColliders matching Image 3 right 2-seat CornerSofa + corner potted plant in miside-living-sofa.bin:
            // 1) 2-seat Sofa: lo=[-18.936, 13.243, -12.599], hi=[-13.576, 15.893, -9.863]
            // 2) Potted Plant pot/trunk: lo=[-20.253, 13.25, -11.461], hi=[-19.105, 18.147, -10.258]
            AddBoxColliders(livingSofa, "MiSide_LivingSofa_Col_",
                new[] { new Vector3(-16.26f, 14.57f, -11.23f), new Vector3(-19.68f, 15.65f, -10.86f) },
                new[] { new Vector3(5.32f, 2.65f, 2.70f), new Vector3(1.18f, 4.80f, 1.20f) });
        }
        Log?.Invoke("Installed Mila living room CornerSofa + right potted plant (addColliders=" + addColliders + ")");
    }

    private static void CreateLivingTv()
    {
        if (livingTvMesh == null) return;
        livingTv = new GameObject("MiSide_LivingRoomTV");
        livingTv.transform.position = Vector3.zero;
        livingTv.transform.rotation = Quaternion.identity;
        livingTv.AddComponent<MeshFilter>().sharedMesh = livingTvMesh;
        var r = livingTv.AddComponent<MeshRenderer>();
        r.sharedMaterials = new[] { Materials["KitchenTV"] };
        r.shadowCastingMode = ShadowCastingMode.On;
        r.receiveShadows = true;
        Log?.Invoke("Installed Mila kitchen CRT TV in living room");
    }

    private static void CreatePlayerGamingDesk(bool addColliders)
    {
        if (playerDeskMesh == null || monitorScreenMat == null) return;
        playerDesk = new GameObject("MiSide_PlayerGamingDesk");
        playerDesk.transform.position = Vector3.zero;
        playerDesk.transform.rotation = Quaternion.identity;
        playerDesk.AddComponent<MeshFilter>().sharedMesh = playerDeskMesh;
        var r = playerDesk.AddComponent<MeshRenderer>();
        r.sharedMaterials = new[] {
            Materials["ComputerTable"],
            Materials["Bedroom ChairPC"],
            Materials["BedroomPCcarpet"],
            Materials["PC"],
            monitorScreenMat,
            Materials["Books 2"],
            Materials["Discketa"],
            Materials["Bedroom TableLamp"],
            Materials["BedroomTrashBucket"],
            Materials["Socket"],
            Materials["PlugsSockets"],
            Materials["Wires"],
        };
        r.shadowCastingMode = ShadowCastingMode.On;
        r.receiveShadows = true;

        if (!addColliders) return;

        // Add tight BoxColliders + carving NavMeshObstacles matching the new gaming desk, PC, monitor, lamp, chair, and trash bin.
        if (playerDeskColliderCenters != null && playerDeskColliderSizes != null)
        {
            for (int i = 0; i < playerDeskColliderCenters.Length; i++)
            {
                var cGo = new GameObject("MiSide_PlayerGamingDesk_Col_" + (i + 1));
                cGo.transform.SetParent(playerDesk.transform, false);
                var bc = cGo.AddComponent<BoxCollider>();
                bc.center = playerDeskColliderCenters[i];
                bc.size = playerDeskColliderSizes[i];
                TryAddFurnitureNavObstacle(cGo, playerDeskColliderCenters[i], playerDeskColliderSizes[i]);
            }
        }

        // Dedicated trigger collider on the PC monitor screen for interactive (E) channel prompt.
        var monGo = new GameObject("MiSide_PlayerMonitorInteract") { layer = 0 };
        monGo.transform.SetParent(playerDesk.transform, false);
        var monCol = monGo.AddComponent<BoxCollider>();
        monCol.center = new Vector3(9.630f, 23.714f, -2.568f);
        monCol.size = new Vector3(2.35f, 1.45f, 0.55f);
        monCol.isTrigger = true;
        PlayerMonitorInteractCollider = monCol;

        // Thin walkable BoxCollider on BedroomPCcarpet (0.040u < Player stepOffset 0.09u) so dropped thin items rest ON TOP!
        var pcCarpGo = new GameObject("MiSide_PlayerPCcarpet_Col");
        pcCarpGo.transform.SetParent(playerDesk.transform, false);
        var pcCarpCol = pcCarpGo.AddComponent<BoxCollider>();
        pcCarpCol.center = new Vector3(9.518f, 20.120f, -4.011f);
        pcCarpCol.size = new Vector3(2.587f, 0.040f, 1.754f);

        // Shift Granny's desk note/flashlight/lantern cleanly onto the new desktop (Y=22.497) and
        // hide the old rusted wall-hanging lamp directly behind the monitor so it does not clip through the monitor.
        int activeHandle = SceneManager.GetActiveScene().handle;
        int shifted = 0, hiddenLampParts = 0;
        foreach (var obj in Resources.FindObjectsOfTypeAll(Il2CppType.Of<Transform>()))
        {
            var tf = obj.TryCast<Transform>();
            if (tf == null || tf.gameObject.scene.handle != activeHandle) continue;
            string nm = tf.name;
            Vector3 p = tf.position;
            if ((nm == "FicklampaTable" || nm == "LyktaTable" || nm == "Halloween_Pumpkin") &&
                p.x >= 6.5f && p.x <= 13.0f && p.y >= 22.0f && p.y <= 23.2f && p.z >= -5.0f && p.z <= -1.8f)
            {
                ShiftedDeskProps.Add(new ShiftedProp { Transform = tf, OriginalLocalPosition = tf.localPosition });
                tf.position = new Vector3(p.x, p.y + 0.048f, p.z);
                shifted++;
            }
            else if ((nm == "1LampHolder" || nm == "1LampBulb" ||
                      nm.StartsWith("1LampChain", StringComparison.Ordinal) ||
                      nm.StartsWith("1LampBulbGlow", StringComparison.Ordinal)) &&
                     Mathf.Abs(p.x - 9.77f) < 0.6f && p.y >= 23.3f && p.y <= 24.9f && Mathf.Abs(p.z + 2.25f) < 0.6f)
            {
                if (tf.gameObject.activeSelf)
                {
                    tf.gameObject.SetActive(false);
                    HiddenDeskWallLamp.Add(tf.gameObject);
                    hiddenLampParts++;
                }
            }
        }
        Log?.Invoke("Installed Mila player-bedroom gaming desk setup (uniform scale 2.65); colliders=" +
            (playerDeskColliderCenters != null ? playerDeskColliderCenters.Length : 0) +
            " shiftedProps=" + shifted + " hiddenWallLamp=" + hiddenLampParts);
    }

    private static void ReplaceCardboardBoxes()
    {
        if (cardboardBoxMesh == null || !Materials.TryGetValue("KitchenTumbs2", out var boxMat)) return;
        int replacedNow = 0;
        foreach (var renderer in UnityEngine.Object.FindObjectsOfType<MeshRenderer>())
        {
            if (renderer == null) continue;
            string nm = renderer.name;
            if (!nm.StartsWith("Kartong", StringComparison.OrdinalIgnoreCase)) continue;
            int id = renderer.GetInstanceID();
            if (ReplacedBoxIds.Contains(id)) continue;
            var filter = renderer.GetComponent<MeshFilter>();
            if (filter == null || filter.sharedMesh == null) continue;

            var origMesh = filter.sharedMesh;
            var origMats = renderer.sharedMaterials;
            filter.sharedMesh = cardboardBoxMesh;
            renderer.sharedMaterials = new[] { boxMat };
            ReplacedBoxIds.Add(id);
            BoxReplacements.Add(new DoorReplacement
            {
                Renderer = renderer,
                Filter = filter,
                OriginalMesh = origMesh,
                OriginalMaterials = origMats
            });
            replacedNow++;
        }
        if (replacedNow > 0) Log?.Invoke("Replaced cardboard boxes with Mila kitchen box: count=" + replacedNow + " total=" + BoxReplacements.Count);
    }

    internal static void ReplaceDroppedHsrBooks()
    {
        if (hsrBookMesh == null || hsrBookMats == null || hsrBookMats.Length == 0) return;
        foreach (var renderer in UnityEngine.Object.FindObjectsOfType<MeshRenderer>())
        {
            if (renderer == null) continue;
            int id = renderer.GetInstanceID();
            if (ReplacedBookIds.Contains(id)) continue;
            var filter = renderer.GetComponent<MeshFilter>();
            if (filter == null || filter.sharedMesh == null) continue;
            string nm = renderer.name;
            bool isTarget = nm.StartsWith("Book", StringComparison.OrdinalIgnoreCase) ||
                            filter.sharedMesh.name == "Book";
            if (!isTarget) continue;
            if (nm.Contains("Bookshelf", StringComparison.OrdinalIgnoreCase) ||
                nm.Contains("MiSide_", StringComparison.OrdinalIgnoreCase)) continue;
            var origMesh = filter.sharedMesh;
            var origMats = renderer.sharedMaterials;
            filter.sharedMesh = hsrBookMesh;
            renderer.sharedMaterials = hsrBookMats;
            ReplacedBookIds.Add(id);
            BookReplacements.Add(new DoorReplacement
            {
                Renderer = renderer,
                Filter = filter,
                OriginalMesh = origMesh,
                ReplacedMesh = hsrBookMesh,
                OriginalMaterials = origMats
            });
        }
    }

    private static void ReplaceHsrBooks()
    {
        if (hsrBookMesh == null || hsrBookMats == null || hsrBookMats.Length == 0) return;
        int activeHandle = SceneManager.GetActiveScene().handle;
        int replacedNow = 0;

        foreach (var obj in Resources.FindObjectsOfTypeAll(Il2CppType.Of<MeshRenderer>()))
        {
            var renderer = obj.TryCast<MeshRenderer>();
            if (renderer == null || renderer.gameObject.scene.handle != activeHandle) continue;
            string nm = renderer.name;
            var filter = renderer.GetComponent<MeshFilter>();
            if (filter == null || filter.sharedMesh == null) continue;
            bool isTarget = nm == "Book_PL1" || nm == "Book_PL2" || nm == "Book_PL3" ||
                            nm == "Book_PL4" || nm == "Book_PL5" || nm == "BookHand" ||
                            filter.sharedMesh.name == "Book";
            if (!isTarget) continue;

            int id = renderer.GetInstanceID();
            if (ReplacedBookIds.Contains(id)) continue;

            var origMesh = filter.sharedMesh;
            var origMats = renderer.sharedMaterials;
            filter.sharedMesh = hsrBookMesh;
            renderer.sharedMaterials = hsrBookMats;
            ReplacedBookIds.Add(id);
            BookReplacements.Add(new DoorReplacement
            {
                Renderer = renderer,
                Filter = filter,
                OriginalMesh = origMesh,
                OriginalMaterials = origMats
            });
            replacedNow++;
        }

        if (cachedAnimatedBook != null && hsrAnimatedBookGo == null)
        {
            foreach (var mr in cachedAnimatedBook.GetComponentsInChildren<MeshRenderer>(true))
            {
                if (mr == null) continue;
                string cnm = mr.name;
                if (cnm == "Baksida" || cnm == "Famsida" || cnm == "Mitten")
                    mr.enabled = false;
            }
            hsrAnimatedBookGo = new GameObject("MiSide_HSR_AnimatedBook") { layer = cachedAnimatedBook.layer };
            const float bookScale = 0.0082f;
            Vector3 lecternNormal = new Vector3(0.6548f, 0.7558f, 0f).normalized;
            // local +Z = lecternNormal (front cover faces player), local +Y = -Z (left half of lectern),
            // local -Y = +Z (right half of lectern), local -X = up lectern slope (book TOP upright!).
            Quaternion bookRot = Quaternion.LookRotation(lecternNormal, Vector3.back);
            // Center horizontally along Z (-0.085m left from 0.518 -> 0.433) without shifting up the lectern slope!
            Vector3 worldSpinePos = new Vector3(-26.180f, 22.469f, 0.433f) + lecternNormal * 0.032f;
            hsrAnimatedBookGo.transform.position = worldSpinePos;
            hsrAnimatedBookGo.transform.rotation = bookRot;
            hsrAnimatedBookGo.transform.localScale = Vector3.one * bookScale;
            hsrAnimatedBookGo.transform.SetParent(cachedAnimatedBook.transform, true);
            hsrBookOpenT = 0f;

            if (hsrBookSpineMesh != null && hsrBookBackMesh != null && hsrBookFrontMesh != null)
            {
                var spineGo = new GameObject("MiSide_HSR_BookSpine") { layer = cachedAnimatedBook.layer };
                spineGo.transform.SetParent(hsrAnimatedBookGo.transform, false);
                spineGo.AddComponent<MeshFilter>().sharedMesh = hsrBookSpineMesh;
                var smr = spineGo.AddComponent<MeshRenderer>();
                smr.sharedMaterials = hsrBookMats;
                smr.shadowCastingMode = ShadowCastingMode.On;
                smr.receiveShadows = true;
                hsrAnimatedBookSpinePivot = spineGo.transform;

                var backGo = new GameObject("MiSide_HSR_BookBack") { layer = cachedAnimatedBook.layer };
                backGo.transform.SetParent(hsrAnimatedBookGo.transform, false);
                backGo.AddComponent<MeshFilter>().sharedMesh = hsrBookBackMesh;
                var bmr = backGo.AddComponent<MeshRenderer>();
                bmr.sharedMaterials = hsrBookMats;
                bmr.shadowCastingMode = ShadowCastingMode.On;
                bmr.receiveShadows = true;

                var frontGo = new GameObject("MiSide_HSR_BookFrontPivot") { layer = cachedAnimatedBook.layer };
                frontGo.transform.SetParent(hsrAnimatedBookGo.transform, false);
                frontGo.transform.localPosition = Vector3.zero;
                frontGo.transform.localRotation = Quaternion.identity;
                frontGo.AddComponent<MeshFilter>().sharedMesh = hsrBookFrontMesh;
                var fmr = frontGo.AddComponent<MeshRenderer>();
                fmr.sharedMaterials = hsrBookMats;
                fmr.shadowCastingMode = ShadowCastingMode.On;
                fmr.receiveShadows = true;
                hsrAnimatedBookFrontPivot = frontGo.transform;
            }
            else
            {
                hsrAnimatedBookGo.AddComponent<MeshFilter>().sharedMesh = hsrBookMesh;
                var hmr = hsrAnimatedBookGo.AddComponent<MeshRenderer>();
                hmr.sharedMaterials = hsrBookMats;
                hmr.shadowCastingMode = ShadowCastingMode.On;
                hmr.receiveShadows = true;
            }
            replacedNow++;
        }

        if (replacedNow > 0)
            Log?.Invoke("Replaced Granny Secret-Room Book with HSR Book: count=" + replacedNow +
                " total=" + BookReplacements.Count + " animatedBook=" + (hsrAnimatedBookGo != null));
    }

    private static void CreateBedroomWindows()
    {
        if (bedroomWindowMesh == null || bedroomPropMeshes == null) return;
        var positions = new[] {
            new Vector3(-20.792f, 23.943f, 5.785f),
            new Vector3(-8.447f, 23.943f, -12.708f),
            new Vector3(9.474f, 23.943f, -12.708f)
        };
        var rotations = new[] {
            Quaternion.LookRotation(new Vector3(1f, 0f, 0f), Vector3.up),
            Quaternion.identity,
            Quaternion.identity
        };
        var baseMats = new[] {
            Materials["Windows Bedroom"],
            Materials["Windows Bedroom Glass"],
            Materials["ColorEmission Street"],
            Materials["Bedroom Curtains"]
        };
        var propMats = new[] {
            new[] { Materials["RoomFan"], Materials["PlugsSockets"], Materials["Wires"], Materials["Socket"] },
            new[] { Materials["DecorRedFlower"], Materials["DecorRedFlower Cutout"], Materials["BedroomWindowStaff"] },
            new[] { Materials["TeddyBear"] }
        };
        string[] propLabels = { "RoomFan", "PlantAndStand", "Teddy" };

        for (int i = 0; i < positions.Length; i++)
        {
            var winGo = new GameObject("MiSide_BedroomWindow_" + (i + 1));
            winGo.transform.position = positions[i];
            winGo.transform.rotation = rotations[i];
            winGo.AddComponent<MeshFilter>().sharedMesh = bedroomWindowMesh;
            var wr = winGo.AddComponent<MeshRenderer>();
            wr.sharedMaterials = baseMats;
            wr.shadowCastingMode = ShadowCastingMode.On;
            wr.receiveShadows = true;

            int propIdx = UnityEngine.Random.Range(0, 3);
            var propGo = new GameObject("MiSide_BedroomWindowProp_" + (i + 1));
            propGo.transform.SetParent(winGo.transform, false);
            propGo.transform.localPosition = Vector3.zero;
            propGo.transform.localRotation = Quaternion.identity;
            propGo.transform.localScale = Vector3.one;
            propGo.AddComponent<MeshFilter>().sharedMesh = bedroomPropMeshes[propIdx];
            var pr = propGo.AddComponent<MeshRenderer>();
            pr.sharedMaterials = propMats[propIdx];
            pr.shadowCastingMode = ShadowCastingMode.On;
            pr.receiveShadows = true;

            AttachWindowSunEffects(winGo, 3.25f, 2.60f, 0.86f, 17.5f);
            BedroomWindows.Add(winGo);
            Log?.Invoke("Installed Mila bedroom window #" + (i + 1) + " at " + positions[i] + " prop=" + propLabels[propIdx] + " with volumetric sunbeam");
        }
    }

    private static void ReplaceInteriorDoors()
    {
        if (doorTemplateV == null) return;
        int replacedNow = 0;
        foreach (var renderer in UnityEngine.Object.FindObjectsOfType<MeshRenderer>())
        {
            if (renderer == null || !DoorTargets.Contains(renderer.name)) continue;
            // Preserve original texture & mesh on ALL basement doors (e.g. SmallDoor at (-5.15, 12.45, -20.89), BastuDoor at Y=4.13)
            Vector3 doorWorldPos = renderer.transform.position;
            if (doorWorldPos.y < 12.8f || (doorWorldPos.y < 16.5f && doorWorldPos.z < -12.65f && doorWorldPos.x < 6.0f)) continue;
            int id = renderer.GetInstanceID();
            if (ReplacedDoorIds.Contains(id)) continue;
            var filter = renderer.GetComponent<MeshFilter>();
            if (filter == null || filter.sharedMesh == null) continue;

            Mesh originalMesh = filter.sharedMesh;
            Bounds b = originalMesh.bounds;
            Vector3 lo = b.min, hi = b.max;
            bool positiveX = Mathf.Abs(lo.x) < Mathf.Abs(hi.x);

            int vc = doorTemplateV.Length;
            var v = new Vector3[vc];
            var n = new Vector3[vc];
            var uv = new Vector2[vc];
            for (int i = 0; i < vc; i++)
            {
                Vector3 t = doorTemplateV[i];
                // CRITICAL: LerpUnclamped on Z preserves protruding 3D door lever handles (t.z in [-0.32..+1.32] outside door slab [0..1])!
                v[i] = new Vector3(
                    positiveX ? Mathf.LerpUnclamped(lo.x, hi.x, t.x) : Mathf.LerpUnclamped(hi.x, lo.x, t.x),
                    Mathf.LerpUnclamped(lo.y, hi.y, t.y),
                    Mathf.LerpUnclamped(lo.z, hi.z, t.z)
                );
                Vector3 tn = doorTemplateN[i];
                n[i] = new Vector3(positiveX ? tn.x : -tn.x, tn.y, tn.z).normalized;
                uv[i] = doorTemplateUV[i];
            }
            var idx = new int[doorTemplateI.Length];
            if (positiveX) Array.Copy(doorTemplateI, idx, idx.Length);
            else
            {
                for (int i = 0; i < idx.Length; i += 3)
                {
                    idx[i] = doorTemplateI[i];
                    idx[i + 1] = doorTemplateI[i + 2];
                    idx[i + 2] = doorTemplateI[i + 1];
                }
            }

            var mesh = BuildDoubleSidedMesh("MiSide_Door_" + renderer.name, v, n, uv, new[] { idx });

            var origMats = renderer.sharedMaterials;
            filter.sharedMesh = mesh;
            renderer.sharedMaterials = new[] { Materials["Door Wooden 1"] };
            ReplacedDoorIds.Add(id);
            DoorReplacements.Add(new DoorReplacement
            {
                Renderer = renderer,
                Filter = filter,
                OriginalMesh = originalMesh,
                ReplacedMesh = mesh,
                OriginalMaterials = origMats
            });
            replacedNow++;
        }
        if (replacedNow > 0) Log?.Invoke("Replaced interior doors with Mila door: count=" + replacedNow + " total=" + DoorReplacements.Count);
    }

    private static void ClearScene()
    {
        foreach (var replacement in Replacements)
        {
            if (replacement.Original != null) replacement.Original.enabled = true;
            if (replacement.Object != null) UnityEngine.Object.Destroy(replacement.Object);
            if (replacement.Mesh != null) UnityEngine.Object.Destroy(replacement.Mesh);
        }
        Replacements.Clear();
        sceneScanPasses = 0;
        foreach (var renderer in DuplicateFloors) if (renderer != null) renderer.enabled = true;
        DuplicateFloors.Clear();
        foreach (var d in DoorReplacements)
        {
            if (d.Filter != null && d.OriginalMesh != null) d.Filter.sharedMesh = d.OriginalMesh;
            if (d.Renderer != null && d.OriginalMaterials != null) d.Renderer.sharedMaterials = d.OriginalMaterials;
            if (d.ReplacedMesh != null) UnityEngine.Object.Destroy(d.ReplacedMesh);
        }
        DoorReplacements.Clear();
        ReplacedDoorIds.Clear();
        foreach (var b in BoxReplacements)
        {
            if (b.Filter != null && b.OriginalMesh != null) b.Filter.sharedMesh = b.OriginalMesh;
            if (b.Renderer != null && b.OriginalMaterials != null) b.Renderer.sharedMaterials = b.OriginalMaterials;
        }
        BoxReplacements.Clear();
        ReplacedBoxIds.Clear();
        foreach (var b in BookReplacements)
        {
            if (b.Filter != null && b.OriginalMesh != null) b.Filter.sharedMesh = b.OriginalMesh;
            if (b.Renderer != null && b.OriginalMaterials != null) b.Renderer.sharedMaterials = b.OriginalMaterials;
        }
        BookReplacements.Clear();
        ReplacedBookIds.Clear();
        if (hsrAnimatedBookGo != null) UnityEngine.Object.Destroy(hsrAnimatedBookGo);
        hsrAnimatedBookGo = null;
        hsrAnimatedBookFrontPivot = null;
        hsrAnimatedBookSpinePivot = null;
        hsrBookOpenT = 0f;
        if (window != null) UnityEngine.Object.Destroy(window);
        window = null; // Keep windowMesh cached in RAM across scene reloads; destroyed only in Release()!
        if (bathroomWindow != null) UnityEngine.Object.Destroy(bathroomWindow);
        bathroomWindow = null;
        if (kitchenTable != null) UnityEngine.Object.Destroy(kitchenTable);
        kitchenTable = null;
        if (sofaChairs != null) UnityEngine.Object.Destroy(sofaChairs);
        sofaChairs = null;
        if (livingSofa != null) UnityEngine.Object.Destroy(livingSofa);
        livingSofa = null;
        if (livingTv != null) UnityEngine.Object.Destroy(livingTv);
        livingTv = null;
        if (playerDesk != null) UnityEngine.Object.Destroy(playerDesk);
        playerDesk = null;
        if (bathroomToilet != null) UnityEngine.Object.Destroy(bathroomToilet);
        bathroomToilet = null;
        if (bathroomMirror != null) UnityEngine.Object.Destroy(bathroomMirror);
        bathroomMirror = null;
        if (bathroomDecor != null) UnityEngine.Object.Destroy(bathroomDecor);
        bathroomDecor = null;
        if (bedroomPlayerMila != null) UnityEngine.Object.Destroy(bedroomPlayerMila);
        if (bedroomPlayerMilaMesh != null) UnityEngine.Object.Destroy(bedroomPlayerMilaMesh);
        bedroomPlayerMila = null; bedroomPlayerMilaMesh = null;
        if (bedroomMidRandom != null) UnityEngine.Object.Destroy(bedroomMidRandom);
        if (bedroomMidRandomMesh != null) UnityEngine.Object.Destroy(bedroomMidRandomMesh);
        bedroomMidRandom = null; bedroomMidRandomMesh = null;
        if (bedroomWestRandom != null) UnityEngine.Object.Destroy(bedroomWestRandom);
        if (bedroomWestRandomMesh != null) UnityEngine.Object.Destroy(bedroomWestRandomMesh);
        bedroomWestRandom = null; bedroomWestRandomMesh = null;
        if (midWalkthroughWardrobe != null) UnityEngine.Object.Destroy(midWalkthroughWardrobe);
        midWalkthroughWardrobe = null;
        midWardrobeDoorLPivot = midWardrobeDoorRPivot = null;
        MidWardrobeDoorLCollider = MidWardrobeDoorRCollider = null;
        midWardrobeOpen = false; midWardrobeOpenT = 0f;
        cachedWardrobeAi = null;
        if (secretBookshelfFilter != null && secretBookshelfOrigMesh != null)
            secretBookshelfFilter.sharedMesh = secretBookshelfOrigMesh;
        if (secretBookshelfRenderer != null && secretBookshelfOrigMats != null)
            secretBookshelfRenderer.sharedMaterials = secretBookshelfOrigMats;
        if (secretBookshelfCollider != null)
        {
            secretBookshelfCollider.center = secretBookshelfOrigColCenter;
            secretBookshelfCollider.size = secretBookshelfOrigColSize;
        }
        secretBookshelfFilter = null; secretBookshelfRenderer = null; secretBookshelfCollider = null;
        secretBookshelfOrigMesh = null; secretBookshelfOrigMats = null;
        if (extraLockMotorFilter != null && extraLockMotorOrigMesh != null)
            extraLockMotorFilter.sharedMesh = extraLockMotorOrigMesh;
        extraLockMotorFilter = null; extraLockMotorOrigMesh = null;
        extraLockRelocated = false;
        if (deskDrawersRoot != null) UnityEngine.Object.Destroy(deskDrawersRoot);
        deskDrawersRoot = null;
        DeskDrawers.Clear();
        DrawerAttachedItems.Clear();
        PendingPlayerDrawerItems.Clear();
        PendingMidDrawerItems.Clear();
        PendingWestDrawerItems.Clear();
        PendingBackHallwayDrawerItems.Clear();
        cachedLockedDoorClip = null;
        if (sealedClosetWall != null) UnityEngine.Object.Destroy(sealedClosetWall);
        sealedClosetWall = null;
        if (sealedBackdoorWall != null) UnityEngine.Object.Destroy(sealedBackdoorWall);
        sealedBackdoorWall = null;
        if (backyardCleanGo != null) UnityEngine.Object.Destroy(backyardCleanGo);
        backyardCleanGo = null;
        if (backyardOrigRenderer != null) backyardOrigRenderer.enabled = true;
        backyardOrigRenderer = null;
        if (momPlaceCleanGo != null) UnityEngine.Object.Destroy(momPlaceCleanGo);
        momPlaceCleanGo = null;
        if (momPlaceOrigRenderer != null) momPlaceOrigRenderer.enabled = true;
        momPlaceOrigRenderer = null;
        momRoomCleaned = false;
        bookUnlockTriggered = false;
        cachedAnimatedBook = null;
        cachedOldMomHang = cachedOldMomCrawl = cachedMomChainedSkaBort = null;
        cachedSpiderKey = cachedSpiderKeyParent = null;
        CachedRemovedUnusedItems.Clear();
        unusedItemsRemoved = false;
        cachedAmmoSovrumTf = null;
        cachedAmmoTvTf = null;
        cachedAmmoVind2Tf = null;
        ammoSovrumSeated = false;
        ammoMoreScanned = false;
        ammoTvChecked = false;
        ammoVind2Checked = false;
        tavlaSR1Fixed = false;
        cachedTavlaSR1 = null;
        cachedSPTavlaSR1 = null;
        bedHidingDisabled = false;
        CachedBedPictures.Clear();
        if (bathCabDoorsRoot != null) UnityEngine.Object.Destroy(bathCabDoorsRoot);
        bathCabDoorsRoot = null;
        BathCabDoors.Clear();
        if (sleepyPillowsRoot != null) UnityEngine.Object.Destroy(sleepyPillowsRoot);
        sleepyPillowsRoot = null;
        if (midShelfPlant != null) UnityEngine.Object.Destroy(midShelfPlant);
        midShelfPlant = null;
        midShelfHasSpawnedItem = false;
        midShelfRecheckTimer = 0f;
        if (kitchenDecor != null) UnityEngine.Object.Destroy(kitchenDecor);
        kitchenDecor = null;
        if (kitchenPlantFoliage != null) UnityEngine.Object.Destroy(kitchenPlantFoliage);
        kitchenPlantFoliage = null;
        MiSideCooking.ResetScene();
        MiSideWineCup.ResetScene();
        MiSideLivingRoomTV.ResetScene();
        MiSideArcheryTarget.ResetScene();
        MiSideFemboyTrap.ResetScene();
        MiSideDoorBarricade.ResetScene();
        MiSideItemPresets.ResetScene();
        wineVaseApplied = false;
        winePrefabsPatched = false;
        cachedWineInv = null;
        lastHadWineVase = false;
        wineDropPending = false;
        wineDropTimer = 0f;
        wineDropFallbackPos = Vector3.zero;
        AppliedWineInstanceIds.Clear();
        crazyCageChained = false;
        if (crazyCageChainGo != null) UnityEngine.Object.Destroy(crazyCageChainGo);
        crazyCageChainGo = null;
        PendingLivingDrawerItems.Clear();
        SettlingLamps.Clear();
        lampSettleFrames = 0;
        if (livingRoomDecor != null) UnityEngine.Object.Destroy(livingRoomDecor);
        livingRoomDecor = null;
        if (cappieDining != null) UnityEngine.Object.Destroy(cappieDining);
        cappieDining = null;
        floorLampsReplaced = false;
        brokenFloorReplaced = false;
        if (kitchenDoorsRoot != null) UnityEngine.Object.Destroy(kitchenDoorsRoot);
        kitchenDoorsRoot = null;
        KitchenDoors.Clear();
        if (crazyBasementDecor != null) UnityEngine.Object.Destroy(crazyBasementDecor);
        crazyBasementDecor = null;
        if (crazyBasementDoorsRoot != null) UnityEngine.Object.Destroy(crazyBasementDoorsRoot);
        crazyBasementDoorsRoot = null;
        CrazyBasementDoors.Clear();
        crazyCageDoorIndex = -1;
        if (del2CleanCollisionGo != null) UnityEngine.Object.Destroy(del2CleanCollisionGo);
        del2CleanCollisionGo = null;
        if (del2OrigCollider != null) del2OrigCollider.enabled = true;
        del2OrigCollider = null;
        if (oldWallsCleanCollisionGo != null) UnityEngine.Object.Destroy(oldWallsCleanCollisionGo);
        oldWallsCleanCollisionGo = null;
        if (oldWallsOrigCollider != null) oldWallsOrigCollider.enabled = true;
        oldWallsOrigCollider = null;
        foreach (var sp in ShiftedBasementItems)
            if (sp.Transform != null) sp.Transform.localPosition = sp.OriginalLocalPosition;
        ShiftedBasementItems.Clear();
        foreach (var col in DisabledOldBasementColliders)
            if (col != null) col.enabled = true;
        DisabledOldBasementColliders.Clear();
        foreach (var go in HiddenOldBasementObjects)
            if (go != null) go.SetActive(true);
        HiddenOldBasementObjects.Clear();
        foreach (var mr in HiddenOldBasementRenderers)
            if (mr != null) mr.enabled = true;
        HiddenOldBasementRenderers.Clear();
        if (kitchenBooksRoot != null) UnityEngine.Object.Destroy(kitchenBooksRoot);
        kitchenBooksRoot = null;
        KitchenBooks.Clear();
        if (kitchenKnifeSystemRoot != null) UnityEngine.Object.Destroy(kitchenKnifeSystemRoot);
        kitchenKnifeSystemRoot = null;
        kitchenKnifeGo = null;
        boardWholeMelonGo = null;
        boardSplitMelonGo = null;
        cutBoardInteractCol = null;
        knifeBlockInteractCol = null;
        holdingKitchenKnife = false;
        melonPlacedOnBoard = false;
        melonCutOnBoard = false;
        knifeSlashTimer = 0f;
        knifeSlashTriggeredCut = false;
        cachedPickUp = null;
        cachedGuillotine = null;
        cachedTavlaFall = null;
        cachedNoiseSpawnPrefab = null;
        cachedAlertAi = null;
        cachedKitchenAi = null;
        SeenHandFallIds.Clear();
        TrackedDroppedItems.Clear();
        universalDropSeeded = false;
        wasHoldingAnyGrannyItem = false;
        universalDropScanWindow = 0f;
        universalDropScanCooldown = 0f;
        universalDropRefPos = Vector3.zero;
        if (backyardDining != null) UnityEngine.Object.Destroy(backyardDining);
        backyardDining = null;
        PlayerMonitorInteractCollider = null;
        foreach (var sp in ShiftedKitchenProps)
            if (sp.Transform != null) sp.Transform.localPosition = sp.OriginalLocalPosition;
        ShiftedKitchenProps.Clear();
        foreach (var sp in ShiftedDeskProps)
            if (sp.Transform != null) sp.Transform.localPosition = sp.OriginalLocalPosition;
        ShiftedDeskProps.Clear();
        foreach (var sp in ShiftedBathroomItems)
            if (sp.Transform != null) sp.Transform.localPosition = sp.OriginalLocalPosition;
        ShiftedBathroomItems.Clear();
        foreach (var col in DisabledOldBathColliders)
            if (col != null) col.enabled = true;
        DisabledOldBathColliders.Clear();
        foreach (var go in HiddenOldBathObjects)
            if (go != null) go.SetActive(true);
        HiddenOldBathObjects.Clear();
        foreach (var mr in HiddenOldBathRenderers)
            if (mr != null) mr.enabled = true;
        HiddenOldBathRenderers.Clear();
        foreach (var sp in ShiftedBedroomItems)
            if (sp.Transform != null) sp.Transform.localPosition = sp.OriginalLocalPosition;
        ShiftedBedroomItems.Clear();
        foreach (var col in DisabledOldBedroomColliders)
            if (col != null) col.enabled = true;
        DisabledOldBedroomColliders.Clear();
        foreach (var go in HiddenOldBedroomObjects)
            if (go != null) go.SetActive(true);
        HiddenOldBedroomObjects.Clear();
        foreach (var mr in HiddenOldBedroomRenderers)
            if (mr != null) mr.enabled = true;
        HiddenOldBedroomRenderers.Clear();
        foreach (var sp in ShiftedKitchenItems)
            if (sp.Transform != null) sp.Transform.localPosition = sp.OriginalLocalPosition;
        ShiftedKitchenItems.Clear();
        foreach (var col in DisabledOldKitchenColliders)
            if (col != null) col.enabled = true;
        DisabledOldKitchenColliders.Clear();
        foreach (var go in HiddenOldKitchenObjects)
            if (go != null) go.SetActive(true);
        HiddenOldKitchenObjects.Clear();
        foreach (var mr in HiddenOldKitchenRenderers)
            if (mr != null) mr.enabled = true;
        HiddenOldKitchenRenderers.Clear();
        foreach (var sp in ShiftedLivingItems)
            if (sp.Transform != null) sp.Transform.localPosition = sp.OriginalLocalPosition;
        ShiftedLivingItems.Clear();
        foreach (var col in DisabledOldLivingColliders)
            if (col != null) col.enabled = true;
        DisabledOldLivingColliders.Clear();
        foreach (var go in HiddenOldLivingObjects)
            if (go != null) go.SetActive(true);
        HiddenOldLivingObjects.Clear();
        foreach (var mr in HiddenOldLivingRenderers)
            if (mr != null) mr.enabled = true;
        HiddenOldLivingRenderers.Clear();
        foreach (var go in HiddenDeskWallLamp)
            if (go != null) go.SetActive(true);
        HiddenDeskWallLamp.Clear();
        foreach (var hw in HallWindows) if (hw != null) UnityEngine.Object.Destroy(hw);
        HallWindows.Clear();
        foreach (var bw in BedroomWindows) if (bw != null) UnityEngine.Object.Destroy(bw);
        BedroomWindows.Clear();
        if (menuMapRoot != null) UnityEngine.Object.Destroy(menuMapRoot);
        menuMapRoot = null;
        MiSideRoomParticles.Release();
        MiSideDoorAndCellar.ClearScene();
    }

    internal static string Report()
    {
        return "MiSideEnvironmentSurfaces=" + Replacements.Count +
            "; duplicateFloorRenderersHidden=" + DuplicateFloors.Count +
            "; kitchenWindow=" + (window != null) +
            "; bathroomWindow=" + (bathroomWindow != null) +
            "; hallWindows=" + HallWindows.Count +
            "; kitchenTable=" + (kitchenTable != null) +
            "; sofaChairs=" + (sofaChairs != null) +
            "; livingSofa=" + (livingSofa != null) +
            "; livingTv=" + (livingTv != null) +
            "; playerDesk=" + (playerDesk != null) +
            "; cardboardBoxes=" + BoxReplacements.Count +
            "; hsrBooks=" + BookReplacements.Count +
            "; bedroomWindows=" + BedroomWindows.Count +
            "; interiorDoors=" + DoorReplacements.Count +
            "; " + MiSideRoomParticles.Report();
    }

    internal static void Release()
    {
        ClearScene();
        MiSideDoorAndCellar.Release();
        if (bathroomWindowMesh != null) UnityEngine.Object.Destroy(bathroomWindowMesh);
        bathroomWindowMesh = null;
        if (livingSofaMesh != null) UnityEngine.Object.Destroy(livingSofaMesh);
        livingSofaMesh = null;
        if (livingTvMesh != null) UnityEngine.Object.Destroy(livingTvMesh);
        livingTvMesh = null;
        if (playerDeskMesh != null) UnityEngine.Object.Destroy(playerDeskMesh);
        playerDeskMesh = null;
        if (bathroomToiletMesh != null) UnityEngine.Object.Destroy(bathroomToiletMesh);
        bathroomToiletMesh = null;
        if (bathroomMirrorMesh != null) UnityEngine.Object.Destroy(bathroomMirrorMesh);
        bathroomMirrorMesh = null;
        if (bathroomDecorMesh != null) UnityEngine.Object.Destroy(bathroomDecorMesh);
        bathroomDecorMesh = null;
        bathroomDecorMatNames = null;
        if (midShelfPlantMesh != null) UnityEngine.Object.Destroy(midShelfPlantMesh);
        midShelfPlantMesh = null;
        midShelfPlantMatNames = null;
        if (momPlaceCleanMesh != null) UnityEngine.Object.Destroy(momPlaceCleanMesh);
        momPlaceCleanMesh = null;
        if (backyardCleanMesh != null) UnityEngine.Object.Destroy(backyardCleanMesh);
        backyardCleanMesh = null;
        if (hsrBookMesh != null) UnityEngine.Object.Destroy(hsrBookMesh);
        if (hsrBookSpineMesh != null) UnityEngine.Object.Destroy(hsrBookSpineMesh);
        if (hsrBookBackMesh != null) UnityEngine.Object.Destroy(hsrBookBackMesh);
        if (hsrBookFrontMesh != null) UnityEngine.Object.Destroy(hsrBookFrontMesh);
        hsrBookMesh = hsrBookSpineMesh = hsrBookBackMesh = hsrBookFrontMesh = null;
        if (hsrBookMats != null)
        {
            for (int i = 0; i < hsrBookMats.Length; i++)
                if (hsrBookMats[i] != null) UnityEngine.Object.Destroy(hsrBookMats[i]);
            hsrBookMats = null;
        }
        foreach (var t in HsrBookTextures) if (t != null) UnityEngine.Object.Destroy(t);
        HsrBookTextures.Clear();
        if (kitchenDecorMesh != null) UnityEngine.Object.Destroy(kitchenDecorMesh);
        kitchenDecorMesh = null;
        kitchenDecorMatNames = null;
        kitchenDecorColCenters = kitchenDecorColSizes = null;
        if (kitchenPlantFoliageMesh != null) UnityEngine.Object.Destroy(kitchenPlantFoliageMesh);
        kitchenPlantFoliageMesh = null;
        kitchenPlantFoliageMatNames = null;
        MiSideCooking.Dispose();
        MiSideWineCup.Dispose();
        MiSideLivingRoomTV.Dispose();
        MiSideArcheryTarget.Dispose();
        if (livingRoomDecorMesh != null) UnityEngine.Object.Destroy(livingRoomDecorMesh);
        livingRoomDecorMesh = null;
        livingRoomDecorMatNames = null;
        livingRoomDecorColCenters = livingRoomDecorColSizes = null;
        if (cappieDiningMesh != null) UnityEngine.Object.Destroy(cappieDiningMesh);
        cappieDiningMesh = null;
        cappieDiningMatNames = null;
        cappieDiningColCenters = cappieDiningColSizes = null;
        if (floorLampMesh != null) UnityEngine.Object.Destroy(floorLampMesh);
        floorLampMesh = null;
        foreach (var bm in BrokenFloorMeshes.Values) if (bm != null) UnityEngine.Object.Destroy(bm);
        BrokenFloorMeshes.Clear();
        if (kitchenDoorDefs != null)
        {
            for (int i = 0; i < kitchenDoorDefs.Length; i++)
                if (kitchenDoorDefs[i] != null && kitchenDoorDefs[i].Mesh != null)
                    UnityEngine.Object.Destroy(kitchenDoorDefs[i].Mesh);
            kitchenDoorDefs = null;
        }
        if (crazyBasementDecorMesh != null) UnityEngine.Object.Destroy(crazyBasementDecorMesh);
        crazyBasementDecorMesh = null;
        crazyBasementDecorMatNames = null;
        crazyBasementDecorColCenters = crazyBasementDecorColSizes = null;
        if (crazyBasementDoorDefs != null)
        {
            for (int i = 0; i < crazyBasementDoorDefs.Length; i++)
                if (crazyBasementDoorDefs[i] != null && crazyBasementDoorDefs[i].Mesh != null)
                    UnityEngine.Object.Destroy(crazyBasementDoorDefs[i].Mesh);
            crazyBasementDoorDefs = null;
        }
        if (del2CleanCollisionMesh != null) UnityEngine.Object.Destroy(del2CleanCollisionMesh);
        del2CleanCollisionMesh = null;
        if (oldWallsCleanCollisionMesh != null) UnityEngine.Object.Destroy(oldWallsCleanCollisionMesh);
        oldWallsCleanCollisionMesh = null;
        foreach (var m in CrazyBasementMaterials) if (m != null) UnityEngine.Object.Destroy(m);
        CrazyBasementMaterials.Clear();
        foreach (var t in CrazyBasementTextures) if (t != null) UnityEngine.Object.Destroy(t);
        CrazyBasementTextures.Clear();
        if (kitchenBookDefs != null)
        {
            for (int i = 0; i < kitchenBookDefs.Length; i++)
                if (kitchenBookDefs[i] != null && kitchenBookDefs[i].Mesh != null)
                    UnityEngine.Object.Destroy(kitchenBookDefs[i].Mesh);
            kitchenBookDefs = null;
        }
        if (kitchenKnifeMesh != null) UnityEngine.Object.Destroy(kitchenKnifeMesh);
        kitchenKnifeMesh = null;
        if (backyardDiningMesh != null) UnityEngine.Object.Destroy(backyardDiningMesh);
        backyardDiningMesh = null;
        if (midWardrobeFrameMesh != null) UnityEngine.Object.Destroy(midWardrobeFrameMesh);
        if (midWardrobeDoorLMesh != null) UnityEngine.Object.Destroy(midWardrobeDoorLMesh);
        if (midWardrobeDoorRMesh != null) UnityEngine.Object.Destroy(midWardrobeDoorRMesh);
        if (secretWardrobeMesh != null) UnityEngine.Object.Destroy(secretWardrobeMesh);
        if (extraLockMotorMesh != null) UnityEngine.Object.Destroy(extraLockMotorMesh);
        extraLockMotorMesh = null;
        if (deskDrawerDefs != null)
        {
            for (int i = 0; i < deskDrawerDefs.Length; i++)
                if (deskDrawerDefs[i] != null && deskDrawerDefs[i].Mesh != null)
                    UnityEngine.Object.Destroy(deskDrawerDefs[i].Mesh);
            deskDrawerDefs = null;
        }
        if (bathCabDoorDefs != null)
        {
            for (int i = 0; i < bathCabDoorDefs.Length; i++)
                if (bathCabDoorDefs[i] != null && bathCabDoorDefs[i].Mesh != null)
                    UnityEngine.Object.Destroy(bathCabDoorDefs[i].Mesh);
            bathCabDoorDefs = null;
        }
        if (sleepyPillowDefs != null)
        {
            for (int i = 0; i < sleepyPillowDefs.Length; i++)
                if (sleepyPillowDefs[i] != null && sleepyPillowDefs[i].Mesh != null)
                    UnityEngine.Object.Destroy(sleepyPillowDefs[i].Mesh);
            sleepyPillowDefs = null;
        }
        midWardrobeFrameMesh = midWardrobeDoorLMesh = midWardrobeDoorRMesh = secretWardrobeMesh = null;
        midWardrobeFrameColCenters = midWardrobeFrameColSizes = null;
        bathroomToiletColCenters = bathroomToiletColSizes = null;
        bathroomDecorColCenters = bathroomDecorColSizes = null;
        backyardDiningColCenters = backyardDiningColSizes = null;
        if (monitorScreenMat != null) UnityEngine.Object.Destroy(monitorScreenMat);
        monitorScreenMat = null;
        if (monitorScreenTex != null) UnityEngine.Object.Destroy(monitorScreenTex);
        monitorScreenTex = null;
        playerDeskColliderCenters = playerDeskColliderSizes = null;
        if (windowMesh != null) UnityEngine.Object.Destroy(windowMesh);
        windowMesh = null;
        foreach (var cm in CachedSurfaceMeshes.Values)
            if (cm != null) UnityEngine.Object.Destroy(cm);
        CachedSurfaceMeshes.Clear();
        if (cardboardBoxMesh != null) UnityEngine.Object.Destroy(cardboardBoxMesh);
        cardboardBoxMesh = null;
        if (bedroomWindowMesh != null) UnityEngine.Object.Destroy(bedroomWindowMesh);
        bedroomWindowMesh = null;
        if (hallWindowMesh != null) UnityEngine.Object.Destroy(hallWindowMesh);
        hallWindowMesh = null;
        if (kitchenTableMesh != null) UnityEngine.Object.Destroy(kitchenTableMesh);
        kitchenTableMesh = null;
        if (sofaChairMesh != null) UnityEngine.Object.Destroy(sofaChairMesh);
        sofaChairMesh = null;
        if (bedroomPropMeshes != null)
        {
            for (int i = 0; i < bedroomPropMeshes.Length; i++)
                if (bedroomPropMeshes[i] != null) UnityEngine.Object.Destroy(bedroomPropMeshes[i]);
            bedroomPropMeshes = null;
        }
        if (Materials.TryGetValue("KitchenCeiling", out var kc) && kc != null) UnityEngine.Object.Destroy(kc);
        Materials.Clear(); loaded = false; sceneHandle = int.MinValue;
        doorTemplateV = doorTemplateN = null; doorTemplateUV = null; doorTemplateI = null;
        if (bundle != null) AssetBundle.Unload_Injected(bundle.m_CachedPtr, false);
        bundle = null;
    }
}
