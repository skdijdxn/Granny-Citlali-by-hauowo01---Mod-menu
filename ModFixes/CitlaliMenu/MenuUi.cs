using System;
using System.Collections.Generic;

// Pure layout + state for the Citlali Menu. Knows nothing about Unity: everything is drawn through IGfx in
// "virtual" 1080p-tall coordinates, so the menu scales cleanly to any resolution.
namespace CitlaliMenu
{
    public struct Col
    {
        public float R, G, B, A;
        public Col(float r, float g, float b, float a = 1f) { R = r; G = g; B = b; A = a; }
        public Col Fade(float k) { return new Col(R, G, B, A * k); }
    }

    public interface IGfx
    {
        float Width { get; }
        float Height { get; }
        void Fill(float x, float y, float w, float h, float radius, Col c);
        void Ring(float x, float y, float w, float h, float radius, Col c);
        void Text(float x, float y, float w, float h, string s, int size, Col c, int align); // 0 left, 1 centre, 2 right
        void Emoji(int index, float x, float y, float size, float alpha);
    }

    public interface IHost
    {
        bool InGame { get; }
        bool ItemAvailable(int item);
        int ItemCount(int item);
        void SpawnItem(int item);
        void GiveItem(int item);
        void GoToItem(int item);
        void SpawnAll();
        void EmptyHands();
        void CleanUp();
        void KnockOut();
        void SendAway();
        void BringHer();
        void GoToHer();
        void ResetDay();
        void Unstick();
        void RemoveTraps();
        void Restart();
        void SaveSpot();
        void LoadSpot();
        bool HasSpot { get; }
        void Teleport(int room);
        void FinishNow();
        void UnlockAll();
        void UnlockFront();
        void ResetTimer();
        void Doors(bool open);
        void Toss();
    }

    public sealed class ItemDef
    {
        public readonly string Key, Name, Prefix; public readonly int Cat;
        public ItemDef(int cat, string key, string name, string prefix = null) { Cat = cat; Key = key; Name = name; Prefix = prefix; }
    }

    public struct EspEntry
    {
        public string Label; public Col Color; public float X, Y, Dist; public bool Box; public float BoxH;
    }

    public struct Blip { public float X, Z; public Col Color; public float Size; }

    public static class Cheats
    {
        public static bool God, Fly, NoClip, LockDay, Ammo;
        public static bool Freeze, Unseen, Deaf, Space, Spin, FreezeSpiders, NoHuTao;
        public static bool HoldAll;
        public static bool NightLight, Disco, NoFog;
        public static bool EspItems, EspCitlali, EspTraps, EspLines, Radar, EspDistance = true;
        public static bool Reach, Info, Float, UpsideDown, KeepOut, EspLocks, Mute;
        public static bool FreezeTimer, AutoInstant, AutoSatisfying, AutoSide = true, SkipBed;
        public static float TimerSpeed = 1f, AutoSpeed = 1f, HerSpeed = 1f, Gravity = 1f;

        // True while the satisfying auto finish is moving you around. You can't be hit, seen or heard during it.
        public static bool AutoRunning;
        public static bool Safe { get { return God || AutoRunning; } }
        public static bool NoSee { get { return Unseen || AutoRunning; } }
        public static bool NoHear { get { return Deaf || AutoRunning; } }

        public static float FlySpeed = 12f, WalkMult = 1f, Fov = 65f, HerSize = 1f, Bright = 1.2f, GameSpeed = 1f, EspRange = 80f;

        public static void AllOff()
        {
            God = Fly = NoClip = LockDay = Ammo = Freeze = Unseen = Deaf = Space = Spin = FreezeSpiders = NoHuTao = HoldAll = false;
            NightLight = Disco = NoFog = EspItems = EspCitlali = EspTraps = EspLines = Radar = false;
            Reach = Info = Float = UpsideDown = KeepOut = EspLocks = Mute = FreezeTimer = AutoInstant = AutoSatisfying = SkipBed = false;
            WalkMult = HerSize = GameSpeed = TimerSpeed = HerSpeed = Gravity = 1f; Fov = 65f;
        }

        public static string Describe()
        {
            string s = "";
            if (God) s += "God "; if (Fly) s += "Fly "; if (NoClip) s += "NoClip "; if (LockDay) s += "LockDay "; if (Ammo) s += "Ammo ";
            if (Freeze) s += "Freeze "; if (Unseen) s += "Unseen "; if (Deaf) s += "Deaf "; if (Space) s += "Space "; if (Spin) s += "Spin ";
            if (FreezeSpiders) s += "FreezeSpiders "; if (HoldAll) s += "HoldAll "; if (NoHuTao) s += "NoHuTao "; if (NightLight) s += "NightLight "; if (Disco) s += "Disco ";
            if (NoFog) s += "NoFog "; if (EspItems) s += "EspItems "; if (EspCitlali) s += "EspCitlali "; if (EspTraps) s += "EspTraps ";
            if (EspLines) s += "EspLines "; if (Radar) s += "Radar ";
            if (WalkMult != 1f) s += "Walk=" + WalkMult.ToString("0.0") + " "; if (HerSize != 1f) s += "Size=" + HerSize.ToString("0.0") + " ";
            if (GameSpeed != 1f) s += "Speed=" + GameSpeed.ToString("0.0") + " "; if (Fov != 65f) s += "Fov=" + Fov.ToString("0") + " ";
            if (Reach) s += "Reach "; if (Info) s += "Info "; if (Float) s += "Float "; if (UpsideDown) s += "UpsideDown "; if (KeepOut) s += "KeepOut ";
            if (EspLocks) s += "EspLocks "; if (Mute) s += "Mute "; if (FreezeTimer) s += "FreezeTimer "; if (AutoInstant) s += "AutoInstant ";
            if (AutoSatisfying) s += "AutoSatisfying "; if (SkipBed) s += "SkipBed ";
            if (TimerSpeed != 1f) s += "Timer=" + TimerSpeed.ToString("0.0") + " "; if (HerSpeed != 1f) s += "HerSpeed=" + HerSpeed.ToString("0.0") + " ";
            if (Gravity != 1f) s += "Gravity=" + Gravity.ToString("0.0") + " ";
            return s.Length == 0 ? "nothing on" : s;
        }
    }

    // Look of the menu itself. Remembered between sessions.
    public static class Look
    {
        public static int Theme; public static float Solid = 0.96f, X, Y; public static bool ShowActive = true;
        public static readonly Col[] Themes =
        {
            new Col(0.90f, 0.44f, 1f), new Col(1f, 0.52f, 0.72f), new Col(0.47f, 0.72f, 1f),
            new Col(0.45f, 0.92f, 0.76f), new Col(1f, 0.80f, 0.40f), new Col(1f, 0.45f, 0.45f)
        };
    }

    public static class Data
    {
        // Key = the suffix of InventoryController/PickUp's "new<Key>" drop prefab.
        // Prefix = name of the copies already hidden around the house.
        public static readonly ItemDef[] Items =
        {
            new ItemDef(0, "exitKey", "Master key", "HouseKey"),
            new ItemDef(0, "hanglockKey", "Padlock key", "HanglockKey"),
            new ItemDef(0, "padlockCode", "Padlock code", "CodePlatta"),
            new ItemDef(0, "safeKey", "Safe key", "SafeKey"),
            new ItemDef(0, "brunnsvev", "Safe card", "BrunnsVev"),
            new ItemDef(0, "weaponKey", "Weapon key", "Vapennyckel"),
            new ItemDef(0, "carKey", "Car key", "Carkey"),
            new ItemDef(0, "specialkey", "Special key", "SpecialKey"),
            new ItemDef(0, "playhouseKey", "Playhouse key"),
            new ItemDef(0, "spiderKey", "Spider key"),
            new ItemDef(0, "rustyPadlockKey", "Rusty padlock key"),
            new ItemDef(1, "Hammare", "Hammer", "Hammer"),
            new ItemDef(1, "Avbitare", "Cutting pliers", "Avbitare"),
            new ItemDef(1, "chainCutter", "Chain cutter", "ChainCutter"),
            new ItemDef(1, "screwdriver", "Screwdriver"),
            new ItemDef(1, "wrench", "Wrench"),
            new ItemDef(1, "battery", "Battery", "Battery"),
            new ItemDef(1, "remote", "Remote control", "RemoteControl"),
            new ItemDef(1, "planka", "Plank"),
            new ItemDef(1, "woodenStick", "Wooden stick", "WoodenStick"),
            new ItemDef(1, "wheelCrank", "Wheel crank"),
            new ItemDef(2, "oldShotgun", "Shotgun"),
            new ItemDef(2, "gunDel1", "Shotgun part 1", "Shotgun1"),
            new ItemDef(2, "gunDel2", "Shotgun part 2", "Shotgun2"),
            new ItemDef(2, "gunDel3", "Shotgun part 3", "Shotgun3"),
            new ItemDef(2, "armborst", "Crossbow"),
            new ItemDef(2, "Arrow", "Tranquilizer dart"),
            new ItemDef(2, "pepperspray", "Pepper spray"),
            new ItemDef(2, "freezeTrap", "Freeze trap"),
            new ItemDef(3, "gascan", "Gasoline can", "Bensindunk"),
            new ItemDef(3, "carbattery", "Car battery"),
            new ItemDef(3, "sparkplug", "Spark plug"),
            new ItemDef(3, "topplock", "Engine part"),
            new ItemDef(3, "kugg1", "Cogwheel 1"),
            new ItemDef(3, "kugg2", "Cogwheel 2"),
            new ItemDef(3, "tb1", "Painting piece 1"),
            new ItemDef(3, "tb2", "Painting piece 2"),
            new ItemDef(3, "tb3", "Painting piece 3"),
            new ItemDef(3, "tb4", "Painting piece 4"),
            new ItemDef(4, "melon", "Melon", "MelonPickUp"),
            new ItemDef(4, "meat", "Meat", "Meat_"),
            new ItemDef(4, "birdSeed", "Bird seed", "BirdSeedBox"),
            new ItemDef(4, "book", "Book", "Book_PL"),
            new ItemDef(4, "teddy", "Pillow"),
            new ItemDef(4, "vas", "Wine bottle"),
            new ItemDef(4, "vas2", "Vase"),
            new ItemDef(4, "message", "Note"),
            new ItemDef(4, "deadRat", "Dead rat"),
        };

        public static readonly string[] Cats = { "All", "Keys", "Tools", "Weapons", "Parts", "Other" };
        public static readonly Col[] CatColors =
        {
            new Col(1f, 0.83f, 0.42f), new Col(0.49f, 0.83f, 1f), new Col(1f, 0.49f, 0.62f),
            new Col(0.60f, 0.93f, 0.68f), new Col(0.86f, 0.74f, 1f)
        };

        public static readonly string[] Rooms =
        {
            "Your bedroom", "Kitchen", "Living room", "Dining room", "Bathroom", "Upstairs bedroom",
            "Attic", "Cellar", "Garage", "Secret basement",
            "Front door", "Backyard", "Playhouse", "Spider attic", "Old house", "Weapon room"
        };
    }

    public sealed class Menu
    {
        private static readonly Col Border = new Col(0.95f, 0.85f, 1.00f, 0.95f);
        private static Col Accent { get { return Look.Themes[Math.Max(0, Math.Min(Look.Themes.Length - 1, Look.Theme))]; } }
        private static readonly Col White = new Col(1f, 0.97f, 1f, 1f);
        private static readonly Col Soft = new Col(0.78f, 0.69f, 0.88f, 1f);
        private static readonly Col Ink = new Col(0.14f, 0.06f, 0.20f, 1f);
        private static readonly Col Btn = new Col(0.18f, 0.12f, 0.28f, 1f);
        private static readonly Col BtnHover = new Col(0.30f, 0.20f, 0.46f, 1f);
        private static Col Panel { get { return new Col(0.09f, 0.05f, 0.14f, Look.Solid); } }

        private static readonly string[] Tabs = { "Player", "Citlali", "Speedrun", "Items", "ESP", "World", "Teleport", "Menu" };

        public const float W = 960f, H = 660f;
        public const int ItemsPage = 3;
        public int Tab;
        public bool Quiet;          // the ending is playing: draw nothing over it unless the menu is opened
        public bool Open;
        public float Anim;          // 0 closed .. 1 open
        public float PixelScale = 1f;
        public float Mx, My, Wheel; // virtual mouse
        public bool Pressed, RightPressed, Held;

        private IGfx g; private IHost host;
        private float k;            // current alpha
        private int cat, scroll, dragging = -1;
        private bool toHand;
        private float tabY;
        private readonly Dictionary<int, float> knob = new Dictionary<int, float>();
        private float dt;

        // dragging: the panel eases towards where the mouse wants it
        private bool moving, placed; private float grabX, grabY, posX, posY;

        private string toast; private float toastTime;
        public void Toast(string s, float seconds = 2.6f) { toast = s; toastTime = seconds; }

        private float hintTime;
        public void DrawTitleHint(IGfx gfx)
        {
            g = gfx; hintTime += 0.016f;
            float pulse = 0.5f + 0.5f * (float)Math.Sin(hintTime * 2.4f), w = 430, x = (g.Width - w) * 0.5f, y = g.Height - 86;
            g.Fill(x, y, w, 54, 24, Panel);
            g.Ring(x, y, w, 54, 24, Accent.Fade(0.45f + 0.55f * pulse));
            g.Text(x + 84, y, w - 90, 54, "opens the Citlali Menu", 20, White, 0);
            g.Fill(x + 30, y + 9, 40, 36, 10, Accent);
            g.Text(x + 30, y + 9, 40, 36, "J", 22, Ink, 1);
        }

        private bool Over(float x, float y, float w, float h)
        { return Open && !moving && Mx >= x && Mx < x + w && My >= y && My < y + h; }

        public void Draw(IGfx gfx, IHost h, float delta)
        {
            g = gfx; host = h; dt = Math.Min(delta, 0.1f);
            Anim = Math.Max(0f, Math.Min(1f, Anim + (Open ? dt : -dt) * 7f));
            if (Anim > 0f) DrawPanel();
            else { dragging = -1; moving = false; if (h.InGame && Look.ShowActive && !Quiet) DrawActiveList(); }
            DrawToast();
        }

        private void Move()
        {
            float limX = Math.Max(0f, (g.Width - 260f) * 0.5f + 60f), limY = Math.Max(0f, (g.Height - H) * 0.5f + H - 110f);
            float top = -(g.Height - H) * 0.5f + 6f;
            float cx = (g.Width - W) * 0.5f + posX, cy = (g.Height - H) * 0.5f + posY;
            if (!Held || !Open) moving = false;
            else if (!moving && Pressed && Over(cx, cy, W, 98)) { moving = true; grabX = Mx - Look.X; grabY = My - Look.Y; Pressed = false; }
            if (moving) { Look.X = Mx - grabX; Look.Y = My - grabY; }
            Look.X = Math.Max(-limX, Math.Min(limX, Look.X));
            Look.Y = Math.Max(top, Math.Min(limY, Look.Y));
            if (!placed) { placed = true; posX = Look.X; posY = Look.Y; }
            float e = 1f - (float)Math.Exp(-dt * 16f);
            posX += (Look.X - posX) * e; posY += (Look.Y - posY) * e;
        }

        private float Snap(float v) { return (float)Math.Round(v * PixelScale) / PixelScale; }

        private void DrawPanel()
        {
            float e = 1f - (1f - Anim) * (1f - Anim) * (1f - Anim);
            k = e;
            Move();
            float x = Snap((g.Width - W) * 0.5f + posX), y = Snap((g.Height - H) * 0.5f + posY + (1f - e) * 26f);
            if (!Held) dragging = -1;

            g.Fill(0, 0, g.Width, g.Height, 0, new Col(0.05f, 0.02f, 0.09f, 0.30f * k));
            g.Fill(x, y, W, H, 26, Panel.Fade(k));
            g.Fill(x + 14, y + 100, 196, H - 114, 18, new Col(1, 1, 1, 0.045f * k));

            // Citlali peeks over the top edge and reacts to the open tab
            int[] faces = { 3, Cheats.Freeze ? 10 : 1, 7, 6, 8, 2, 9, 0 };
            g.Ring(x, y, W, H, 26, (moving ? Accent : Border).Fade(k));
            g.Emoji(faces[Tab], x + W - 206, y - 88, 176, k);

            g.Text(x + 34, y + 20, 500, 44, "Citlali Menu", 34, White.Fade(k), 0);
            g.Text(x + 36, y + 62, 560, 24, host.InGame ? "Granny never stood a chance" : "Start a run first, then cause some chaos", 17, Soft.Fade(k), 0);

            float want = Tab * 54f; tabY += (want - tabY) * Math.Min(1f, dt * 18f);
            g.Fill(x + 24, y + 114 + tabY, 176, 46, 16, Accent.Fade(k));
            for (int i = 0; i < Tabs.Length; i++)
            {
                float ty = y + 114 + i * 54;
                bool over = Over(x + 24, ty, 176, 46);
                if (over && i != Tab) g.Fill(x + 24, ty, 176, 46, 16, BtnHover.Fade(k * 0.8f));
                g.Text(x + 44, ty, 150, 46, Tabs[i], 21, (i == Tab ? Ink : White).Fade(k), 0);
                if (over && Pressed) { Tab = i; Pressed = false; dragging = -1; }
            }
            g.Text(x + 36, y + H - 74, 170, 22, "J opens and closes", 14, Soft.Fade(k), 0);
            g.Text(x + 36, y + H - 52, 170, 22, "Drag the top to move", 14, Soft.Fade(k), 0);

            ox = x + 228; oy = y + 104; ow = W - 252; col = 0;
            switch (Tab)
            {
                case 0: PlayerTab(); break;
                case 1: CitlaliTab(); break;
                case 2: SpeedrunTab(); break;
                case ItemsPage: ItemsTab(ox, oy, ow); break;
                case 4: EspTab(); break;
                case 5: WorldTab(); break;
                case 6: TeleportTab(ox, oy, ow); break;
                default: MenuTab(); break;
            }
        }

        // ------- two-column grid
        private float ox, oy, ow; private int col;
        private const float Gap = 10f;
        private void Cell(float h, out float x, out float y, out float w)
        {
            w = (ow - Gap) / 2f; x = ox + col * (w + Gap); y = oy;
            if (++col == 2) { col = 0; oy += h + 8f; }
        }
        private void Row(float extra, float h) { if (col != 0) { col = 0; oy += h + 8f; } oy += extra; }

        private void PlayerTab()
        {
            Toggle(1, "God mode", "Hits, traps and falls don't count", ref Cheats.God);
            Toggle(2, "Fly", "X up, Left Ctrl down, Shift fast", ref Cheats.Fly);
            Toggle(3, "Fly through walls", "Only while flying", ref Cheats.NoClip);
            Toggle(4, "Infinite ammo", "Shotgun and crossbow", ref Cheats.Ammo);
            Toggle(5, "Lock the day", "The day count never goes up", ref Cheats.LockDay);
            Toggle(9, "Long reach", "Grab and open from across the room", ref Cheats.Reach);
            Toggle(10, "Show position and speed", "Small box, bottom right", ref Cheats.Info);
            Slider(6, "Walk speed", ref Cheats.WalkMult, 0.5f, 4f, 1);
            Slider(7, "Fly speed", ref Cheats.FlySpeed, 3f, 40f, 0);
            Slider(8, "Field of view", ref Cheats.Fov, 40f, 110f, 0);
            Row(8, 60);
            if (Button("Get me unstuck", true)) host.Unstick();
            if (Button("Back to day 1", true)) host.ResetDay();
        }

        private void CitlaliTab()
        {
            Toggle(11, "Freeze her", "Stops mid-pose, can't hit you", ref Cheats.Freeze);
            Toggle(12, "She can't see you", "Walk right past her", ref Cheats.Unseen);
            Toggle(13, "She can't hear you", "Slam all the doors you like", ref Cheats.Deaf);
            Toggle(14, "Personal space", "Too close? She gets sent away", ref Cheats.Space);
            Toggle(15, "Make her spin", "Round and round", ref Cheats.Spin);
            Toggle(16, "Freeze the spiders", "And whatever else walks", ref Cheats.FreezeSpiders);
            Toggle(18, "No Freaky Hu Tao", "She never shows up", ref Cheats.NoHuTao);
            Toggle(19, "Keep her knocked out", "Gets up, goes right back down", ref Cheats.KeepOut);
            Toggle(20, "Make her float", "Up and down, like a balloon", ref Cheats.Float);
            Toggle(28, "Upside down", "She walks on her head", ref Cheats.UpsideDown);
            Slider(17, "Her size", ref Cheats.HerSize, 0.2f, 3f, 1);
            Slider(29, "Her speed", ref Cheats.HerSpeed, 0.1f, 5f, 1);
            Row(8, 60);
            if (Button("Knock her out", true)) host.KnockOut();
            if (Button("Send her far away", true)) host.SendAway();
            if (Button("Bring her here", true)) host.BringHer();
            if (Button("Go to her", true)) host.GoToHer();
        }

        private void SpeedrunTab()
        {
            bool instant = Cheats.AutoInstant, satisfying = Cheats.AutoSatisfying;
            Toggle(61, "Auto finish: instant", "You wake up, the run is over", ref Cheats.AutoInstant);
            Toggle(62, "Auto finish: satisfying", "Does every step for you", ref Cheats.AutoSatisfying);
            if (Cheats.AutoInstant && !instant) Cheats.AutoSatisfying = false;
            if (Cheats.AutoSatisfying && !satisfying) Cheats.AutoInstant = false;
            Slider(63, "Satisfying speed", ref Cheats.AutoSpeed, 0.3f, 4f, 1);
            Toggle(64, "Open the side locks too", "Safe, garage, weapons and so on", ref Cheats.AutoSide);
            Toggle(65, "Freeze the timer", "The clock stops where it is", ref Cheats.FreezeTimer);
            Slider(66, "Timer speed", ref Cheats.TimerSpeed, 0.1f, 3f, 1);
            Toggle(67, "Skip the bed by itself", "No need to press B", ref Cheats.SkipBed);
            Row(8, 60);
            if (Button("Unlock everything", true)) host.UnlockAll();
            if (Button("Unlock just the front door", true)) host.UnlockFront();
            if (Button("Finish the run now", true)) host.FinishNow();
            if (Button("Timer back to zero", true)) host.ResetTimer();
            Row(4, 48);
            g.Text(ox + 4, oy, ow, 22, "Both unlock buttons put the master key in your hand.", 14, Soft.Fade(k), 0);
            g.Text(ox + 4, oy + 22, ow, 22, "Auto finish starts when you're awake and this menu is closed.", 14, Soft.Fade(k), 0);
        }

        private void EspTab()
        {
            Toggle(21, "Item ESP", "Pickups through walls", ref Cheats.EspItems);
            Toggle(22, "Citlali ESP", "Always know where she is", ref Cheats.EspCitlali);
            Toggle(23, "Trap ESP", "Marks traps on the floor", ref Cheats.EspTraps);
            Toggle(24, "Line to her", "Points at Citlali", ref Cheats.EspLines);
            Toggle(25, "Radar", "Little map, bottom left", ref Cheats.Radar);
            Toggle(26, "Show distance", "How far away it is", ref Cheats.EspDistance);
            Toggle(30, "Lock ESP", "What's still locked, and its key", ref Cheats.EspLocks);
            Slider(27, "Range", ref Cheats.EspRange, 10f, 120f, 0);
            Row(6, 60);
            for (int i = 0; i < 5; i++)
            {
                float lx = ox + 6 + i * 128;
                g.Fill(lx, oy + 9, 12, 12, 6, Data.CatColors[i].Fade(k));
                g.Text(lx + 20, oy, 100, 30, Data.Cats[i + 1], 16, Soft.Fade(k), 0);
            }
        }

        private void WorldTab()
        {
            Toggle(31, "Night light", "Lights up the dark around you", ref Cheats.NightLight);
            Toggle(32, "Disco light", "The night light changes color", ref Cheats.Disco);
            if (Cheats.Disco && !lastDisco) Cheats.NightLight = true;
            lastDisco = Cheats.Disco;
            Toggle(33, "No fog", "See right across the yard", ref Cheats.NoFog);
            Slider(34, "Light brightness", ref Cheats.Bright, 0.3f, 4f, 1);
            Slider(35, "Game speed", ref Cheats.GameSpeed, 0.2f, 3f, 1);
            Slider(36, "Gravity", ref Cheats.Gravity, 0f, 3f, 1);
            Toggle(37, "Mute the game", "Every sound off", ref Cheats.Mute);
            Row(8, 60);
            if (Button("Open every door and drawer", true)) host.Doors(true);
            if (Button("Close every door and drawer", true)) host.Doors(false);
            if (Button("Throw everything around", true)) host.Toss();
            if (Button("Remove all traps", true)) host.RemoveTraps();
            if (Button("Delete items I spawned", true)) host.CleanUp();
            if (Button("Restart the run", true)) host.Restart();
        }
        private bool lastDisco;

        private void MenuTab()
        {
            g.Text(ox + 4, oy, 200, 26, "Color", 19, White.Fade(k), 0);
            oy += 34;
            for (int i = 0; i < Look.Themes.Length; i++)
            {
                float bx = ox + 4 + i * 64;
                bool over = Over(bx, oy, 48, 48);
                g.Fill(bx, oy, 48, 48, 24, Look.Themes[i].Fade(k * (over || i == Look.Theme ? 1f : 0.75f)));
                if (i == Look.Theme) g.Ring(bx - 5, oy - 5, 58, 58, 29, White.Fade(k));
                if (over && Pressed) Look.Theme = i;
            }
            oy += 68;
            Slider(41, "Menu background", ref Look.Solid, 0.4f, 1f, 2);
            Toggle(42, "Show what's on", "Little list while you play", ref Look.ShowActive);
            Row(8, 60);
            if (Button("Move menu back to center", true)) { Look.X = 0; Look.Y = 0; }
            if (Button("Turn everything off", true)) { Cheats.AllOff(); Toast("Everything's off"); }
        }

        private void ItemsTab(float x, float y, float w)
        {
            float px = x;
            for (int i = 0; i < Data.Cats.Length; i++)
            {
                float pw = i == 0 ? 60 : 88;
                if (Pill(px, y, pw, Data.Cats[i], i == cat)) { cat = i; scroll = 0; }
                px += pw + 6;
            }
            // where a clicked item goes
            if (Pill(x + w - 156, y, 74, "Floor", !toHand)) toHand = false;
            if (Pill(x + w - 76, y, 76, "Hand", toHand)) toHand = true;
            y += 46;

            var list = new List<int>();
            for (int i = 0; i < Data.Items.Length; i++) if (cat == 0 || Data.Items[i].Cat == cat - 1) list.Add(i);
            const int cols = 3, rows = 7;
            const float rh = 50f;
            int maxScroll = Math.Max(0, (list.Count + cols - 1) / cols - rows);
            if (Over(x, y, w, rows * rh) && Math.Abs(Wheel) > 0.01f) scroll -= Math.Sign(Wheel);
            scroll = Math.Max(0, Math.Min(maxScroll, scroll));

            float gw = w - (maxScroll > 0 ? 16 : 0), cwid = (gw - (cols - 1) * 8) / cols;
            for (int n = scroll * cols; n < list.Count && n < (scroll + rows) * cols; n++)
            {
                int id = list[n], c = n % cols, r = n / cols - scroll;
                float bx = x + c * (cwid + 8), by = y + r * rh;
                bool ok = !host.InGame || host.ItemAvailable(id), over = ok && Over(bx, by, cwid, 43);
                g.Fill(bx, by, cwid, 43, 14, (over ? BtnHover : Btn).Fade(k * (ok ? 1f : 0.45f)));
                g.Fill(bx + 14, by + 17, 10, 10, 5, Data.CatColors[Data.Items[id].Cat].Fade(k * (ok ? 1f : 0.4f)));
                g.Text(bx + 34, by, cwid - 64, 43, Data.Items[id].Name, 17, White.Fade(k * (ok ? 1f : 0.45f)), 0);
                int count = host.ItemCount(id);
                if (count > 0) g.Text(bx + cwid - 40, by, 28, 43, count.ToString(), 15, Soft.Fade(k), 2);
                if (over && Pressed) { if (toHand) host.GiveItem(id); else host.SpawnItem(id); }
                if (over && RightPressed) host.GoToItem(id);
            }
            if (maxScroll > 0)
            {
                float th = rows * rh - 7, bh = th * rows / (rows + maxScroll);
                g.Fill(x + w - 6, y, 6, th, 3, new Col(1, 1, 1, 0.08f * k));
                g.Fill(x + w - 6, y + (th - bh) * scroll / maxScroll, 6, bh, 3, Accent.Fade(k));
            }
            y += rows * rh;
            g.Text(x, y - 2, w, 24, "Right-click goes to the nearest one. Number = how many are out in the house.", 14, Soft.Fade(k), 0);
            oy = y + 28; col = 0;
            Toggle(51, "Hold everything at once", "All of them except the pillow", ref Cheats.HoldAll);
            if (Button("Empty my hands", true, 60)) host.EmptyHands();
            if (Button("Spawn every item on the floor", true, 44)) host.SpawnAll();
            if (Button("Delete items I spawned", true, 44)) host.CleanUp();
        }

        private void TeleportTab(float x, float y, float w)
        {
            for (int i = 0; i < Data.Rooms.Length; i++) if (Button(Data.Rooms[i], true)) host.Teleport(i);
            Row(8, 48);
            g.Fill(x, oy, w, 2, 0, Accent.Fade(0.35f * k));
            oy += 16;
            if (Button("Save this spot", true)) host.SaveSpot();
            if (Button("Go to saved spot", host.HasSpot)) host.LoadSpot();
        }

        private bool Pill(float x, float y, float w, string s, bool on)
        {
            bool over = Over(x, y, w, 35);
            g.Fill(x, y, w, 35, 17, (on ? Accent : over ? BtnHover : Btn).Fade(k));
            g.Text(x, y, w, 35, s, 16, (on ? Ink : White).Fade(k), 1);
            return over && Pressed;
        }

        private void Toggle(int id, string title, string sub, ref bool v)
        {
            float x, y, w; Cell(60, out x, out y, out w);
            bool over = Over(x, y, w, 60);
            g.Fill(x, y, w, 60, 16, new Col(1, 1, 1, (over ? 0.11f : 0.06f) * k));
            g.Text(x + 16, y + 7, w - 90, 26, title, 18, White.Fade(k), 0);
            g.Text(x + 16, y + 32, w - 90, 20, sub, 14, Soft.Fade(k), 0);
            if (over && Pressed) v = !v;
            float t; if (!knob.TryGetValue(id, out t)) t = v ? 1f : 0f;
            t += ((v ? 1f : 0f) - t) * Math.Min(1f, dt * 16f);
            knob[id] = t;
            float sx = x + w - 64, sy = y + 16;
            g.Fill(sx, sy, 50, 28, 14, Btn.Fade(k));
            g.Fill(sx, sy, 50, 28, 14, Accent.Fade(k * t));
            g.Ring(sx, sy, 50, 28, 14, Border.Fade(k * 0.6f));
            g.Fill(sx + 5 + 22 * t, sy + 5, 18, 18, 9, White.Fade(k));
        }

        private void Slider(int id, string title, ref float v, float min, float max, int digits)
        {
            float x, y, w; Cell(60, out x, out y, out w);
            bool over = Over(x, y, w, 60);
            g.Fill(x, y, w, 60, 16, new Col(1, 1, 1, (over || dragging == id ? 0.11f : 0.06f) * k));
            g.Text(x + 16, y + 6, 220, 26, title, 18, White.Fade(k), 0);
            float tx = x + 18, tw = w - 36;
            if (over && Pressed) dragging = id;
            if (dragging == id && Held)
            {
                v = min + (max - min) * Math.Max(0f, Math.Min(1f, (Mx - tx) / tw));
                v = (float)Math.Round(v, digits);
            }
            float p = Math.Max(0f, Math.Min(1f, (v - min) / (max - min)));
            g.Fill(tx, y + 41, tw, 6, 3, Btn.Fade(k));
            if (tw * p > 6) g.Fill(tx, y + 41, tw * p, 6, 3, Accent.Fade(k));
            g.Fill(tx + tw * p - 9, y + 35, 18, 18, 9, White.Fade(k));
            string s = digits == 2 ? (v * 100f).ToString("0") + "%" : digits == 1 ? v.ToString("0.0") + "x" : v.ToString("0");
            g.Text(x + w - 116, y + 6, 100, 26, s, 16, Soft.Fade(k), 2);
        }

        private bool Button(string label, bool enabled, float h = 48)
        {
            float x, y, w; Cell(h, out x, out y, out w);
            bool over = enabled && Over(x, y, w, h);
            float a = k * (enabled ? 1f : 0.4f);
            g.Fill(x, y, w, h, 16, (over ? BtnHover : Btn).Fade(a));
            g.Ring(x, y, w, h, 16, (over ? Accent : Border).Fade(a * (over ? 1f : 0.35f)));
            g.Text(x, y, w, h, label, 18, White.Fade(a), 1);
            return over && Pressed;
        }

        private void DrawActiveList()
        {
            float y = 66;
            Chip(Cheats.God, "God mode", ref y);
            Chip(Cheats.Fly, Cheats.NoClip ? "Flying (no walls)" : "Flying", ref y);
            Chip(Cheats.Freeze, "Citlali frozen", ref y);
            Chip(Cheats.Unseen, "Unseen", ref y);
            Chip(Cheats.Deaf, "Unheard", ref y);
            Chip(Cheats.HoldAll, "Holding everything", ref y);
            Chip(Cheats.AutoInstant, "Auto finish: instant", ref y);
            Chip(Cheats.AutoSatisfying, "Auto finish: satisfying", ref y);
            Chip(Cheats.FreezeTimer, "Timer frozen", ref y);
            Chip(!Cheats.FreezeTimer && Cheats.TimerSpeed != 1f, "Timer " + Cheats.TimerSpeed.ToString("0.0") + "x", ref y);
            Chip(Cheats.KeepOut, "Citlali stays down", ref y);
            Chip(Cheats.Reach, "Long reach", ref y);
            Chip(Cheats.Mute, "Muted", ref y);
            Chip(Cheats.GameSpeed != 1f, "Speed " + Cheats.GameSpeed.ToString("0.0") + "x", ref y);
        }

        private void Chip(bool on, string s, ref float y)
        {
            if (!on) return;
            g.Fill(20, y, 214, 30, 15, new Col(0.09f, 0.05f, 0.14f, 0.72f));
            g.Fill(32, y + 10, 10, 10, 5, Accent);
            g.Text(52, y, 176, 30, s, 16, White, 0);
            y += 36;
        }

        private void DrawToast()
        {
            if (toastTime <= 0f || toast == null) return;
            toastTime -= dt;
            float a = Math.Min(1f, toastTime * 3f), w = 90 + toast.Length * 11f, x = (g.Width - w) * 0.5f, y = 46;
            g.Fill(x, y, w, 46, 20, Panel.Fade(a));
            g.Ring(x, y, w, 46, 20, Border.Fade(a));
            g.Text(x, y, w, 46, toast, 19, White.Fade(a), 1);
        }

        // progress of the satisfying auto finish, bottom centre
        public static void DrawAuto(IGfx g, string title, string sub, float part)
        {
            const float w = 520f, h = 84f; float x = (g.Width - w) * 0.5f, y = g.Height - h - 40f;
            g.Fill(x, y, w, h, 22, Panel);
            g.Ring(x, y, w, h, 22, Accent);
            g.Text(x + 24, y + 10, 200, 24, title, 16, Soft, 0);
            g.Text(x + w - 224, y + 10, 200, 24, "J, Speedrun to stop", 14, Soft, 2);
            g.Text(x + 24, y + 32, w - 48, 28, sub ?? "", 20, White, 0);
            float bw = w - 48f, p = Math.Max(0f, Math.Min(1f, part));
            g.Fill(x + 24, y + 66, bw, 6, 3, Btn);
            if (bw * p > 6f) g.Fill(x + 24, y + 66, bw * p, 6, 3, Accent);
        }

        public static void DrawInfo(IGfx g, string top, string bottom)
        {
            const float w = 300f, h = 62f; float x = g.Width - w - 24f, y = g.Height - h - 24f;
            g.Fill(x, y, w, h, 16, new Col(0.09f, 0.05f, 0.14f, 0.72f));
            g.Text(x + 16, y + 8, w - 32, 22, top, 15, White, 0);
            g.Text(x + 16, y + 32, w - 32, 22, bottom, 15, Soft, 0);
        }

        public static void DrawLine(IGfx g, float x1, float y1, float x2, float y2, Col c)
        {
            float dx = x2 - x1, dy = y2 - y1, len = (float)Math.Sqrt(dx * dx + dy * dy);
            int n = Math.Min(60, (int)(len / 16f));
            for (int i = 1; i < n; i++) { float t = i / (float)n; g.Fill(x1 + dx * t - 2, y1 + dy * t - 2, 4, 4, 2, c.Fade(0.25f + 0.65f * t)); }
        }

        // blips are -1..1 around the player, +Z = straight ahead
        public static void DrawRadar(IGfx g, List<Blip> blips)
        {
            const float R = 96f; float cx = 24 + R, cy = g.Height - 24 - R;
            g.Fill(cx - R, cy - R, R * 2, R * 2, R, new Col(0.09f, 0.05f, 0.14f, 0.72f));
            g.Ring(cx - R / 2, cy - R / 2, R, R, R / 2, new Col(1, 1, 1, 0.10f));
            g.Ring(cx - R, cy - R, R * 2, R * 2, R, Border.Fade(0.8f));
            foreach (var b in blips)
            {
                float d = (float)Math.Sqrt(b.X * b.X + b.Z * b.Z), f = d > 0.92f ? 0.92f / d : 1f;
                g.Fill(cx + b.X * f * R - b.Size / 2, cy - b.Z * f * R - b.Size / 2, b.Size, b.Size, b.Size / 2, b.Color);
            }
            g.Fill(cx - 5, cy - 5, 10, 10, 5, White);
            g.Fill(cx - 2, cy - 15, 4, 9, 2, White);
        }

        public static void DrawEsp(IGfx g, List<EspEntry> list)
        {
            for (int i = 0; i < list.Count; i++)
            {
                var e = list[i];
                if (e.Box)
                {
                    float bw = Math.Max(24f, e.BoxH * 0.42f);
                    if (e.BoxH > 24f) g.Ring(e.X - bw / 2, e.Y, bw, e.BoxH, 10, e.Color);
                }
                else g.Fill(e.X - 5, e.Y - 5, 10, 10, 5, e.Color);
                string s = Cheats.EspDistance ? e.Label + "  " + e.Dist.ToString("0") : e.Label;
                float ty = e.Box ? e.Y - 28 : e.Y - 32;
                g.Text(e.X - 149, ty + 1.5f, 300, 24, s, 18, new Col(0.10f, 0.03f, 0.16f, 0.95f), 1);
                g.Text(e.X - 150, ty, 300, 24, s, 18, e.Color, 1);
            }
        }
    }
}
