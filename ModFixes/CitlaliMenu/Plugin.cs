using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using BepInEx;
using BepInEx.Logging;
using BepInEx.Unity.IL2CPP;
using HarmonyLib;
using UnityEngine;
using UnityEngine.AI;
using UnityEngine.SceneManagement;
using UnityStandardAssets.Characters.FirstPerson;

namespace CitlaliMenu
{
    [BepInPlugin("com.citlali.menu", "Citlali Menu", "4.0.0")]
    [BepInDependency("com.citlali.misidevisuals", BepInDependency.DependencyFlags.SoftDependency)]
    [BepInDependency("com.citlali.grannymod", BepInDependency.DependencyFlags.SoftDependency)]
    public sealed class MenuPlugin : BasePlugin
    {
        internal static ManualLogSource L;
        public override void Load()
        {
            L = Log;
            Notes.Start();
            Hooks.Install(new Harmony("com.citlali.menu"));
            AddComponent<MenuBehaviour>();
            Log.LogInfo("Citlali Menu ready. Press J to open it.");
        }
    }

    // Small diary written straight to disk, so it survives a freeze or crash that BepInEx's own log would miss.
    internal static class Notes
    {
        private static string path;
        internal static void Start()
        {
            try { path = Path.Combine(Paths.PluginPath, "CitlaliMenu", "menu-log.txt"); File.WriteAllText(path, "Citlali Menu 4.0.0 " + DateTime.Now + "\n"); }
            catch { path = null; }
        }
        internal static void Add(string s)
        {
            if (path == null) return;
            try { File.AppendAllText(path, DateTime.Now.ToString("HH:mm:ss") + "  " + s + "\n"); } catch { }
        }
    }

    // ---------------------------------------------------------------- drawing
    internal sealed class ImGuiGfx : IGfx
    {
        private readonly Dictionary<int, GUIStyle> fills = new Dictionary<int, GUIStyle>();
        private readonly Dictionary<int, GUIStyle> rings = new Dictionary<int, GUIStyle>();
        private readonly Dictionary<int, GUIStyle> texts = new Dictionary<int, GUIStyle>();
        private Texture2D[] emojis;
        private float nextEmojiTry;
        private Font font;
        public float S = 1f;

        public float Width { get { return Screen.width / S; } }
        public float Height { get { return Screen.height / S; } }

        public void Begin()
        {
            float s = Mathf.Clamp(Mathf.Min(Screen.height / 1080f, Screen.width / 1100f), 0.5f, 4f);
            if (Mathf.Abs(s - S) > 0.001f) { S = s; texts.Clear(); }
            if (font == null)
            {
                font = Access.UiFont();
                if (font != null) texts.Clear();
            }
        }

        private static unsafe Texture2D MakeTexture(int w, int h, byte[] rgba, string name)
        {
            var tex = new Texture2D(w, h, TextureFormat.RGBA32, false);
            tex.name = name;
            tex.wrapMode = TextureWrapMode.Clamp;
            tex.filterMode = FilterMode.Bilinear;
            tex.hideFlags = HideFlags.HideAndDontSave;
            fixed (byte* p = rgba) tex.LoadRawTextureData((IntPtr)p, rgba.Length);
            tex.Apply(false, false);
            return tex;
        }

        // White antialiased rounded square (or outline) used as a 9-slice; GUI.color tints it.
        private static GUIStyle Slice(int r, float line)
        {
            int n = r * 2 + 2;
            var px = new byte[n * n * 4];
            for (int y = 0; y < n; y++)
                for (int x = 0; x < n; x++)
                {
                    float fx = Mathf.Max(0f, Mathf.Abs(x + 0.5f - n * 0.5f) - 1f), fy = Mathf.Max(0f, Mathf.Abs(y + 0.5f - n * 0.5f) - 1f);
                    float d = r - Mathf.Sqrt(fx * fx + fy * fy);
                    float a = Mathf.Clamp01(d + 0.5f);
                    if (line > 0f) a *= Mathf.Clamp01(line - d + 0.5f);
                    int o = (y * n + x) * 4;
                    px[o] = px[o + 1] = px[o + 2] = 255;
                    px[o + 3] = (byte)(a * 255f);
                }
            var st = new GUIStyle();
            st.normal.background = MakeTexture(n, n, px, "CitlaliMenu_Slice");
            st.border = new RectOffset(r, r, r, r);
            return st;
        }

        private void Slab(Dictionary<int, GUIStyle> cache, float x, float y, float w, float h, float radius, Col c, bool ring)
        {
            if (c.A <= 0.004f || w <= 0f || h <= 0f) return;
            GUI.color = new Color(c.R, c.G, c.B, c.A);
            var rect = new Rect(Mathf.Round(x * S), Mathf.Round(y * S), Mathf.Round(w * S), Mathf.Round(h * S));
            if (radius <= 0f) { GUI.DrawTexture(rect, Texture2D.whiteTexture); return; }
            int r = Mathf.Max(1, Mathf.RoundToInt(Mathf.Min(radius * S, Mathf.Min(rect.width, rect.height) * 0.5f)));
            GUIStyle st;
            if (!cache.TryGetValue(r, out st)) cache[r] = st = Slice(r, ring ? Mathf.Max(1.5f, 2.2f * S) : 0f);
            GUI.Label(rect, "", st);
        }

        public void Fill(float x, float y, float w, float h, float radius, Col c) { Slab(fills, x, y, w, h, radius, c, false); }
        public void Ring(float x, float y, float w, float h, float radius, Col c) { Slab(rings, x, y, w, h, radius, c, true); }

        public void Text(float x, float y, float w, float h, string s, int size, Col c, int align)
        {
            if (c.A <= 0.004f) return;
            int key = size * 4 + align;
            GUIStyle st;
            if (!texts.TryGetValue(key, out st))
            {
                st = new GUIStyle();
                st.fontSize = Mathf.Max(8, Mathf.RoundToInt(size * S));
                st.alignment = align == 0 ? TextAnchor.MiddleLeft : align == 1 ? TextAnchor.MiddleCenter : TextAnchor.MiddleRight;
                st.normal.textColor = Color.white;
                if (font != null) st.font = font;
                texts[key] = st;
            }
            GUI.color = new Color(c.R, c.G, c.B, c.A);
            GUI.Label(new Rect(x * S, y * S, w * S, h * S), s, st);
        }

        public void Emoji(int index, float x, float y, float size, float alpha)
        {
            if (emojis == null)
            {
                if (Time.unscaledTime < nextEmojiTry) return;
                nextEmojiTry = Time.unscaledTime + 3f;
                int n; var raw = Access.Emojis(out n);
                if (raw == null) return;
                emojis = new Texture2D[raw.Length];
                for (int i = 0; i < raw.Length; i++)
                {
                    var flip = new byte[n * n * 4]; // pack is top-down, Unity wants bottom-up
                    for (int r = 0; r < n; r++) Array.Copy(raw[i], (n - 1 - r) * n * 4, flip, r * n * 4, n * 4);
                    emojis[i] = MakeTexture(n, n, flip, "CitlaliMenu_Emoji" + i);
                }
            }
            if (index >= emojis.Length || emojis[index] == null) return;
            GUI.color = new Color(1f, 1f, 1f, alpha);
            GUI.DrawTexture(new Rect(x * S, y * S, size * S, size * S), emojis[index]);
        }
    }

    // Read-only peeks at internals of the visuals mod (its font, emoji pack and La Peace rig).
    internal static partial class Access
    {
        private const BindingFlags Any = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
        private static readonly Dictionary<string, Type> types = new Dictionary<string, Type>();
        internal static Type Find(string name)
        {
            Type t;
            if (types.TryGetValue(name, out t)) return t;
            foreach (var a in AppDomain.CurrentDomain.GetAssemblies())
                if (a.GetName().Name == "MiSideVisuals") { t = a.GetType(name, false); break; }
            if (t != null) types[name] = t;
            return t;
        }
        internal static Font UiFont()
        {
            try { return Find("MiSideFonts")?.GetField("UiFont", Any)?.GetValue(null) as Font; } catch { return null; }
        }
        internal static byte[][] Emojis(out int size)
        {
            size = 0;
            try
            {
                var t = Find("MiSidePictureFrames");
                if (t == null) return null;
                t.GetMethod("EnsureEmojiPackLoaded", Any)?.Invoke(null, null);
                size = (int)t.GetField("emojiSize", Any).GetValue(null);
                var raw = t.GetField("emojiImages", Any).GetValue(null) as byte[][];
                return size > 0 ? raw : null;
            }
            catch { return null; }
        }
        private static FieldInfo guard, noHuTao; private static int sent = -1;
        internal static bool Shield(bool god, bool banHuTao)
        {
            int now = (god ? 1 : 0) + (banHuTao ? 2 : 0);
            if (now == sent) return true;
            try
            {
                if (guard == null)
                {
                    var t = Find("MiSideProtection");
                    if (t == null) return false;
                    guard = t.GetField("Active", Any); noHuTao = t.GetField("NoHuTao", Any);
                }
                guard.SetValue(null, god); noHuTao.SetValue(null, banHuTao);
                sent = now; return true;
            }
            catch { return false; }
        }
        private static FieldInfo fov;
        internal static bool SetFov(float v)
        {
            try
            {
                if (fov == null) fov = Find("SpeedrunUtilities")?.GetField("baseFov", Any);
                if (fov == null) return false;
                fov.SetValue(null, v); return true;
            }
            catch { return false; }
        }
        internal static void PrepareRestart()
        {
            try { Find("SpeedrunUtilities")?.GetMethod("PrepareForRestart", Any)?.Invoke(null, null); } catch { }
        }
        internal static bool LaPeacePosition(out Vector3 pos)
        {
            pos = Vector3.zero;
            try
            {
                var args = new object[] { pos };
                var m = Find("CitlaliLaPeace")?.GetMethod("TryGetPosition", Any);
                if (m == null || !(bool)m.Invoke(null, args)) return false;
                pos = (Vector3)args[0];
                return true;
            }
            catch { return false; }
        }
    }

    // ---------------------------------------------------------------- behaviour
    public sealed class MenuBehaviour : MonoBehaviour
    {
        public MenuBehaviour(IntPtr p) : base(p) { }

        private Core core;
        public void Awake() { useGUILayout = false; }
        public void Update() { if (core == null) core = new Core(); core.Safe("update", core.Update); }
        public void LateUpdate() { if (core != null) core.Safe("late", core.LateUpdate); }
        public void OnGUI() { if (core != null) core.Safe("gui", core.OnGUI); }
    }

    internal sealed partial class Core : IHost
    {
        internal static bool MenuOpen;
        private readonly Menu menu = new Menu();
        private readonly ImGuiGfx gfx = new ImGuiGfx();
        private readonly HashSet<string> reported = new HashSet<string>();

        private int sceneHandle = int.MinValue;
        private bool inGame, onTitle;
        private startNewDay starter; private endDay ender; private InventoryController inv; private PickUp pick; private EnemyAIGranny ai;
        private FirstPersonController_Egen fps; private CharacterController cc;
        private float nextRefs;
        private bool pressed, rightPressed; private float wheel;
        private CursorLockMode oldLock; private bool oldVisible;
        private bool flying, ccOff, wasFrozen, wasGod, wasSpiders;
        private readonly List<NavMeshAgent> stopped = new List<NavMeshAgent>();
        private float nextSpiders;
        private Light lamp;
        private float knockCheck = -1f;
        private Vector3 spot; private bool hasSpot;

        private float walkBase, runBase, walkSet = -1f, runSet = -1f;

        internal void Safe(string step, Action a)
        {
            try { a(); }
            catch (Exception e) { if (reported.Add(step + e.GetType().Name + e.Message)) { MenuPlugin.L.LogError("[" + step + "] " + e); Notes.Add("ERROR in " + step + ": " + e.Message); } }
        }

        public bool InGame { get { return inGame && starter != null; } }
        public bool HasSpot { get { return hasSpot; } }

        private bool PlayerReady { get { return fps != null && fps.gameObject.activeInHierarchy; } }

        // ------------------------------------------------------------ per frame
        internal void Update()
        {
            var scene = SceneManager.GetActiveScene();
            if (scene.handle != sceneHandle) OnScene(scene);

            if (Input.GetKeyDown(KeyCode.J)) SetOpen(!menu.Open);
            pressed |= Input.GetMouseButtonDown(0);
            rightPressed |= Input.GetMouseButtonDown(1);
            wheel += Input.mouseScrollDelta.y;

            Safe("mute", TickMute);
            if (!inGame) return;
            if (Time.unscaledTime >= nextRefs) { nextRefs = Time.unscaledTime + 0.5f; Safe("refs", FindRefs); }
            Safe("god", TickGod);
            Safe("fly", TickFly);
            Safe("walk", TickWalk);
            Safe("freeze", TickFreeze);
            Safe("spiders", TickSpiders);
            Safe("knock", TickKnock);
            Safe("space", TickSpace);
            Safe("hands", TickHands);
            Safe("queue", TickQueue);
            Safe("world", TickWorld);
            Safe("auto", TickAuto);
            Safe("doors", TickDoors);
            Safe("keepout", TickKeepOut);
            Safe("misc", TickMisc);
            Safe("scan", ScanItems);
            Safe("notes", TickNotes);
        }

        private string lastState = "", pendingState = ""; private float nextBeat, stateAt;
        private int frames; private float worst, framesFrom;
        private void TickNotes()
        {
            frames++; worst = Mathf.Max(worst, Time.unscaledDeltaTime);
            string s = Cheats.Describe();
            if (s != pendingState) { pendingState = s; stateAt = Time.unscaledTime + 1f; }
            else if (s != lastState && Time.unscaledTime >= stateAt) { lastState = s; Notes.Add("on: " + s); }
            if (Time.unscaledTime < nextBeat) return;
            nextBeat = Time.unscaledTime + 15f;
            Notes.Add("alive  speed=" + Time.timeScale.ToString("0.00") + " player=" + PlayerReady +
                (fps != null ? " caught=" + fps.playerCaught + " ragdoll=" + fps.ragdollIsHere + " pos=" + fps.transform.position : "") +
                (starter != null ? " day=" + starter.daysCounter : "") + " menu=" + menu.Open + " fps=" + Mathf.RoundToInt(frames / Mathf.Max(0.01f, Time.unscaledTime - framesFrom)) + " slowest=" + Mathf.RoundToInt(worst * 1000f) + "ms");
            frames = 0; worst = 0f; framesFrom = Time.unscaledTime;
        }

        internal void LateUpdate()
        {
            if (menu.Open) { Cursor.lockState = CursorLockMode.None; Cursor.visible = true; }
            Safe("lamp", TickLamp);
            if (inGame) Safe("fov", TickFov);
        }

        internal void OnGUI()
        {
            if (Event.current == null || Event.current.type != EventType.Repaint) return;
            if (!inGame && !onTitle && !menu.Open && menu.Anim <= 0f) { pressed = rightPressed = false; wheel = 0f; return; }
            var old = GUI.color;
            gfx.Begin();
            var m = Input.mousePosition;
            menu.PixelScale = gfx.S;
            menu.Mx = m.x / gfx.S; menu.My = (Screen.height - m.y) / gfx.S;
            menu.Pressed = pressed; menu.RightPressed = rightPressed; menu.Wheel = wheel; menu.Held = Input.GetMouseButton(0);
            pressed = rightPressed = false; wheel = 0f;
            try
            {
                bool ending = inGame && Access.EndingPlaying();
                menu.Quiet = ending;
                if (inGame && !ending)
                {
                    Safe("esp", DrawEsp); Safe("radar", DrawRadar); Safe("info", DrawInfo);
                    if (routine != null && routineMoves && autoTitle != null && !menu.Open) Menu.DrawAuto(gfx, autoTitle, autoSub, autoPart);
                }
                if (onTitle && !menu.Open) menu.DrawTitleHint(gfx);
                menu.Draw(gfx, this, Time.unscaledDeltaTime);
            }
            finally { GUI.color = old; }
        }

        private void SetOpen(bool open)
        {
            if (menu.Open == open) return;
            menu.Open = MenuOpen = open;
            if (open) { oldLock = Cursor.lockState; oldVisible = Cursor.visible; }
            else
            {
                if (inGame) { Cursor.lockState = oldLock; Cursor.visible = oldVisible; }
                Safe("save", SaveLook);
            }
        }

        internal Core() { Safe("look", LoadLook); }
        private static void LoadLook()
        {
            Look.Theme = PlayerPrefs.GetInt("CitlaliMenuTheme", 0);
            Look.Solid = PlayerPrefs.GetInt("CitlaliMenuSolid", 96) / 100f;
            Look.X = PlayerPrefs.GetInt("CitlaliMenuX", 0); Look.Y = PlayerPrefs.GetInt("CitlaliMenuY", 0);
            Look.ShowActive = PlayerPrefs.GetInt("CitlaliMenuList", 1) == 1;
        }
        private static void SaveLook()
        {
            PlayerPrefs.SetInt("CitlaliMenuTheme", Look.Theme);
            PlayerPrefs.SetInt("CitlaliMenuSolid", Mathf.RoundToInt(Look.Solid * 100f));
            PlayerPrefs.SetInt("CitlaliMenuX", Mathf.RoundToInt(Look.X)); PlayerPrefs.SetInt("CitlaliMenuY", Mathf.RoundToInt(Look.Y));
            PlayerPrefs.SetInt("CitlaliMenuList", Look.ShowActive ? 1 : 0);
            PlayerPrefs.Save();
        }

        private void OnScene(Scene scene)
        {
            Notes.Add("scene " + scene.name);
            if (speedSet) { Time.timeScale = 1f; speedSet = false; }
            invs.Clear(); picks.Clear(); guns.Clear(); bows.Clear(); nextArms = 0f; shotsNoted = 0;
            spawned.Clear(); queue.Clear(); handHome.Clear(); holding = false; Cheats.HoldAll = false; dayLock = -1f; downSince = -1f; reach = -1f; fogOff = false; fovSet = false;
            sceneHandle = scene.handle;
            ResetAuto();
            menu.Open = MenuOpen = false;
            inGame = scene.IsValid() && scene.name == "Scene";
            onTitle = scene.IsValid() && scene.name == "Menu";
            starter = null; ender = null; inv = null; pick = null; ai = null; fps = null; cc = null; lamp = null;
            flying = ccOff = wasFrozen = wasGod = wasSpiders = false;
            stopped.Clear(); world.Clear(); prefabs = null; tags.Clear(); 
            walkSet = runSet = -1f; hasSpot = false; nextRefs = 0f; nextTagScan = 0f; knockCheck = -1f;
            if (inGame) { menu.Toast("Press J to open the Citlali Menu", 8f); }
        }

        private void FindRefs()
        {
            if (starter == null) starter = UnityEngine.Object.FindObjectOfType<startNewDay>();
            if (ender == null) ender = UnityEngine.Object.FindObjectOfType<endDay>();
            if (inv == null) inv = UnityEngine.Object.FindObjectOfType<InventoryController>();
            if (pick == null) pick = UnityEngine.Object.FindObjectOfType<PickUp>();
            if (ai == null && starter != null && starter.Granny != null) ai = starter.Granny.GetComponent<EnemyAIGranny>();
            if (fps == null && starter != null && starter.Player != null)
            {
                fps = starter.Player.GetComponent<FirstPersonController_Egen>();
                cc = starter.Player.GetComponent<CharacterController>();
            }
        }

        private float reach = -1f, dayLock = -1f, downSince = -1f;
        private void TickGod()
        {
            Access.Shield(Cheats.Safe, Cheats.NoHuTao || Cheats.AutoRunning);
            if (Cheats.Safe)
            {
                if (PlayerReady)
                {
                    fps.timeInAir = 0f;
                    if (fps.playerCaught && !fps.ragdollIsHere) fps.playerCaught = false;
                }
                if (ai != null)
                {
                    if (reach < 0f && ai.attackDistance > 0f) reach = ai.attackDistance;
                    if (reach > 0f) ai.attackDistance = 0f; // she never gets "close enough" to start a swing
                }
            }
            else if (wasGod && ai != null)
            {
                ai.dontHitPlayer = false;
                if (reach > 0f) ai.attackDistance = reach;
                reach = -1f;
            }
            wasGod = Cheats.Safe;

            // Knocked down and the day never moves on = stuck for good. Start the run over instead of leaving you there.
            bool down = Cheats.Safe && starter != null && starter.daysCounter < 5f && fps != null && fps.gameObject.activeInHierarchy && fps.ragdollIsHere;
            if (!down) downSince = -1f;
            else if (downSince < 0f) downSince = Time.time;
            else if (Time.time - downSince > 12f && !menu.Open)
            {
                downSince = -1f;
                Notes.Add("stuck knocked down -> restarting the run");
                Restart(); return;
            }

            // Safety net: if something still knocks you down, you wake up on the same day.
            if (starter == null) return;
            if (!Cheats.Safe && !Cheats.LockDay) { dayLock = -1f; return; }
            float day = starter.daysCounter;
            if (dayLock < 0.5f) dayLock = day;
            else if (day > dayLock + 0.4f) { starter.daysCounter = dayLock; Notes.Add("day " + day + " put back to " + dayLock); }
            else if (day < dayLock) dayLock = day;
        }

        private void TickFly()
        {
            if (Cheats.AutoRunning) return;
            bool want = Cheats.Fly && PlayerReady && cc != null;
            if (!want)
            {
                if (ccOff && cc != null) cc.enabled = true;
                ccOff = false;
                if (flying && fps != null) { fps.m_MoveDir = Vector3.zero; fps.timeInAir = 0f; }
                flying = false;
                return;
            }
            flying = true;
            fps.m_MoveDir = Vector3.zero;
            fps.timeInAir = 0f;
            if (Cheats.NoClip != ccOff) { cc.enabled = !Cheats.NoClip; ccOff = Cheats.NoClip; }

            var cam = GameCamera();
            if (cam == null) return;
            var ct = cam.transform;
            Vector3 d = Vector3.zero;
            if (Input.GetKey(KeyCode.W)) d += ct.forward;
            if (Input.GetKey(KeyCode.S)) d -= ct.forward;
            if (Input.GetKey(KeyCode.D)) d += ct.right;
            if (Input.GetKey(KeyCode.A)) d -= ct.right;
            if (Input.GetKey(KeyCode.X)) d += Vector3.up;
            if (Input.GetKey(KeyCode.LeftControl)) d -= Vector3.up;
            if (d.sqrMagnitude < 0.001f) return;
            d = d.normalized * (Cheats.FlySpeed * (Input.GetKey(KeyCode.LeftShift) ? 2.5f : 1f) * Time.deltaTime);
            if (ccOff) fps.transform.position += d; else cc.Move(d);
        }

        // The game may rewrite its own speeds (crouching etc.), so whatever it last wrote is treated as the base.
        private void TickWalk()
        {
            if (fps == null || (walkSet < 0f && Mathf.Abs(Cheats.WalkMult - 1f) < 0.01f)) return;
            if (Mathf.Abs(fps.m_WalkSpeed - walkSet) > 0.001f) walkBase = fps.m_WalkSpeed;
            if (Mathf.Abs(fps.m_RunSpeed - runSet) > 0.001f) runBase = fps.m_RunSpeed;
            float mult = Mathf.Abs(Cheats.WalkMult - 1f) < 0.05f ? 1f : Cheats.WalkMult;
            fps.m_WalkSpeed = walkSet = walkBase * mult;
            fps.m_RunSpeed = runSet = runBase * mult;
        }

        private void TickFreeze()
        {
            if (ai == null) return;
            var nav = ai.navComponent;
            if (Cheats.Freeze)
            {
                if (nav != null && nav.enabled && nav.isOnNavMesh) { nav.isStopped = true; nav.velocity = Vector3.zero; }
            }
            else if (wasFrozen && nav != null && nav.enabled && nav.isOnNavMesh)
            {
                nav.isStopped = false;
                if (!Cheats.Safe) ai.dontHitPlayer = false;
            }
            wasFrozen = Cheats.Freeze;
        }

        private void TickSpiders()
        {
            if (Cheats.FreezeSpiders)
            {
                if (Time.unscaledTime >= nextSpiders)
                {
                    nextSpiders = Time.unscaledTime + 2f;
                    var mine = ai != null ? ai.navComponent : null;
                    foreach (var a in UnityEngine.Object.FindObjectsOfType<NavMeshAgent>())
                        if (a != null && a != mine && !stopped.Contains(a)) stopped.Add(a);
                }
                foreach (var a in stopped)
                    if (a != null && a.enabled && a.gameObject.activeInHierarchy && a.isOnNavMesh) { a.isStopped = true; a.velocity = Vector3.zero; }
            }
            else if (wasSpiders)
            {
                foreach (var a in stopped)
                    if (a != null && a.enabled && a.gameObject.activeInHierarchy && a.isOnNavMesh) a.isStopped = false;
                stopped.Clear(); nextSpiders = 0f;
            }
            wasSpiders = Cheats.FreezeSpiders;
        }

        private void TickLamp()
        {
            bool want = Cheats.NightLight && inGame;
            if (!want) { if (lamp != null) lamp.enabled = false; return; }
            var cam = GameCamera();
            if (cam == null) return;
            if (lamp == null)
            {
                var go = new GameObject("CitlaliMenu_Lamp");
                lamp = go.AddComponent<Light>();
                lamp.type = LightType.Point;
                lamp.color = new Color(1f, 0.95f, 1f);
                lamp.range = 45f;
                lamp.intensity = 1.2f;
            }
            lamp.enabled = true;
            lamp.intensity = Cheats.Bright;
            lamp.color = Cheats.Disco ? Rainbow(Time.unscaledTime * 0.35f) : new Color(1f, 0.95f, 1f);
            lamp.transform.position = cam.transform.position;
        }

        private static Color Rainbow(float t)
        {
            return new Color(0.6f + 0.4f * Mathf.Sin(t * 6.283f), 0.6f + 0.4f * Mathf.Sin(t * 6.283f + 2.1f), 0.6f + 0.4f * Mathf.Sin(t * 6.283f + 4.2f));
        }

        private bool fovSet;
        private void TickFov()
        {
            bool custom = Mathf.Abs(Cheats.Fov - 65f) > 0.5f;
            if (!custom && !fovSet) return;
            Access.SetFov(custom ? Cheats.Fov : 65f);
            fovSet = custom;
        }

        private bool speedSet, fogOff;
        private void TickWorld()
        {
            // never fight the pause menu, which sets the speed to 0
            if (Time.timeScale > 0.01f)
            {
                if (Mathf.Abs(Cheats.GameSpeed - 1f) > 0.04f) { Time.timeScale = Cheats.GameSpeed; speedSet = true; }
                else if (speedSet) { Time.timeScale = 1f; speedSet = false; }
            }
            if (Cheats.NoFog) { if (RenderSettings.fog) { RenderSettings.fog = false; fogOff = true; } }
            else if (fogOff) { RenderSettings.fog = true; fogOff = false; }

            TickAmmo();
        }

        // Being "loaded" isn't one switch. The game keeps the flag on two scripts, only fires while the shoot
        // button object is on, and turns both off again after every shot.
        private readonly List<InventoryController> invs = new List<InventoryController>();
        private readonly List<PickUp> picks = new List<PickUp>();
        private readonly List<shootGun> guns = new List<shootGun>();
        private readonly List<ShootArrow> bows = new List<ShootArrow>();
        private float nextArms; private int shotsNoted;

        private static void On(GameObject o) { if (o != null && !o.activeSelf) o.SetActive(true); }
        private static void Off(GameObject o) { if (o != null && o.activeSelf) o.SetActive(false); }

        private void FindArms()
        {
            if (Time.unscaledTime < nextArms) return;
            nextArms = Time.unscaledTime + 3f;
            invs.Clear(); picks.Clear(); guns.Clear(); bows.Clear();
            foreach (var o in UnityEngine.Object.FindObjectsOfType<InventoryController>()) if (o != null) invs.Add(o);
            foreach (var o in UnityEngine.Object.FindObjectsOfType<PickUp>()) if (o != null) picks.Add(o);
            foreach (var o in Resources.FindObjectsOfTypeAll(Il2CppInterop.Runtime.Il2CppType.Of<shootGun>()))
            {
                var s = o != null ? o.TryCast<shootGun>() : null;
                if (s != null && s.gameObject.scene.handle == sceneHandle) guns.Add(s);
            }
            foreach (var o in Resources.FindObjectsOfTypeAll(Il2CppInterop.Runtime.Il2CppType.Of<ShootArrow>()))
            {
                var s = o != null ? o.TryCast<ShootArrow>() : null;
                if (s != null && s.gameObject.scene.handle == sceneHandle) bows.Add(s);
            }
        }

        private void TickAmmo()
        {
            if (!Cheats.Ammo || !PlayerReady) return;
            FindArms();
            bool gun = false, bow = false;
            foreach (var i in invs) if (i != null) { gun |= i.haveoldShotgun; bow |= i.havearmborst; }
            foreach (var k in picks) if (k != null) { gun |= k.oldShotgun != null && k.oldShotgun.activeInHierarchy; bow |= k.armborst != null && k.armborst.activeInHierarchy; }

            if ((gun || bow) && !menu.Open && Input.GetMouseButtonDown(0) && shotsNoted < 12)
            {
                shotsNoted++;
                string s = "shot: gun=" + gun + " bow=" + bow;
                foreach (var i in invs) if (i != null) s += " inv(loaded=" + i.oldShotgunLoaded + ",have=" + i.haveoldShotgun + ",btn=" + (i.shootButton != null && i.shootButton.activeInHierarchy) + ")";
                foreach (var k in picks) if (k != null) s += " pick(loaded=" + k.oldShotgunLoaded + ",btn=" + (k.shootButton != null && k.shootButton.activeInHierarchy) + ")";
                foreach (var g in guns) if (g != null) s += " gun(shooting=" + g.shooting + ",on=" + g.isActiveAndEnabled + ",btn=" + (g.shootButton != null && g.shootButton.activeInHierarchy) + ")";
                Notes.Add(s);
            }

            if (gun)
            {
                foreach (var i in invs) if (i != null) { if (!i.oldShotgunLoaded) i.oldShotgunLoaded = true; On(i.shootButton); }
                foreach (var k in picks) if (k != null) { if (!k.oldShotgunLoaded) k.oldShotgunLoaded = true; On(k.shootButton); }
                foreach (var g in guns) if (g != null) On(g.shootButton);
            }
            if (bow)
            {
                foreach (var i in invs) if (i != null) { if (!i.armborstArrowOK) i.armborstArrowOK = true; On(i.arrowButton); }
                foreach (var k in picks) if (k != null) { On(k.arrowButton); On(k.Armborstladdad); Off(k.ArmborstOladdad); }
                foreach (var a in bows) if (a != null) { On(a.shootButton); On(a.laddad); Off(a.Oladdad); }
            }
        }

        private float nextSpace;
        private void TickSpace()
        {
            if (!Cheats.Space || Time.time < nextSpace || !PlayerReady || ai == null || !ai.gameObject.activeInHierarchy || ai.ragdollSpawn) return;
            if (PlayerPrefs.GetInt("DiffData", 0) == 4) return;
            Vector3 d = ai.transform.position - fps.transform.position;
            if (Mathf.Abs(d.y) > 5f || new Vector2(d.x, d.z).magnitude > 7f) return;
            nextSpace = Time.time + 2f;
            SendAway();
        }

        private static Camera frameCam; private static int camFrame = -1;
        private static Camera GameCamera()
        {
            if (camFrame == Time.frameCount && frameCam != null) return frameCam;
            camFrame = Time.frameCount;
            return frameCam = FindCamera();
        }

        private static Camera FindCamera()
        {
            Camera best = null;
            foreach (var c in Camera.allCameras)
            {
                if (c == null || !c.enabled || c.cameraType != CameraType.Game || c.targetTexture != null) continue;
                if (c.clearFlags != CameraClearFlags.SolidColor && c.clearFlags != CameraClearFlags.Skybox) continue;
                if (c.name == "Main Camera" || c.name == "Camera") return c;
                if (best == null) best = c;
            }
            return best;
        }

        // ------------------------------------------------------------ Citlali actions
        private bool NeedHer()
        {
            if (ai != null && ai.gameObject.activeInHierarchy && PlayerPrefs.GetInt("DiffData", 0) != 4) return true;
            menu.Toast("She isn't up right now"); return false;
        }

        public void KnockOut()
        {
            if (!NeedHer()) return;
            if (ai.ragdollSpawn) { menu.Toast("She's already out cold"); return; }
            Cheats.Freeze = false;      // her AI has to run to fall over
            ai.hitByGun = true;
            knockCheck = Time.time + 0.3f;
            menu.Toast("Night night, Citlali");
        }

        private void TickKnock()
        {
            if (knockCheck < 0f || Time.time < knockCheck) return;
            knockCheck = -1f;
            if (ai != null && ai.gameObject.activeInHierarchy && !ai.ragdollSpawn) ai.grannyHitByGun();
        }

        private void MoveHer(Vector3 p)
        {
            var nav = ai.navComponent;
            if (nav != null && nav.enabled) { nav.Warp(p); if (nav.isOnNavMesh) nav.ResetPath(); }
            else ai.transform.position = p;
        }

        public void SendAway()
        {
            if (!NeedHer()) return;
            if (!PlayerReady) { menu.Toast("Come out of hiding first"); return; }
            Vector3 me = fps.transform.position; Transform best = null; float far = -1f;
            foreach (var t in new[] { ai.nav1, ai.nav2, ai.nav3, ai.nav4, ai.nav5, ai.nav6, ai.nav7, ai.nav8, ai.nav9, ai.nav10, ai.nav11, ai.nav12, ai.nav13, ai.nav14, ai.nav15, ai.nav16 })
            {
                if (t == null) continue;
                float d = (t.position - me).sqrMagnitude;
                if (d > far) { far = d; best = t; }
            }
            if (best == null) { menu.Toast("Nowhere to send her"); return; }
            MoveHer(best.position);
            menu.Toast("Sent her to the far side of the house");
        }

        public void BringHer()
        {
            if (!NeedHer()) return;
            if (!PlayerReady) { menu.Toast("Come out of hiding first"); return; }
            Vector3 f = fps.transform.forward; f.y = 0f;
            NavMeshHit hit;
            if (NavMesh.SamplePosition(fps.transform.position + f.normalized * 4f, out hit, 5f, -1)) { MoveHer(hit.position); menu.Toast("She's right here"); }
            else menu.Toast("She can't stand here");
        }

        public void GoToHer()
        {
            Vector3 p;
            if (!HerPosition(out p)) { menu.Toast("She isn't up right now"); return; }
            MovePlayer(p + Vector3.back * 2.5f, true);
        }

        private bool HerPosition(out Vector3 p)
        {
            if (PlayerPrefs.GetInt("DiffData", 0) == 4) return Access.LaPeacePosition(out p);
            p = Vector3.zero;
            if (ai == null || !ai.gameObject.activeInHierarchy) return false;
            p = ai.transform.position; return true;
        }

        public void Unstick()
        {
            if (!InGame) { menu.Toast("Start a run first"); return; }
            Time.timeScale = 1f; AudioListener.pause = false;
            if (!PlayerReady) { menu.Toast("You're hiding or waking up. Get up first"); return; }
            if (fps.ragdollIsHere) { menu.Toast("You're already down. Restarting the run"); Restart(); return; }
            fps.enabled = true;
            fps.playerCaught = false; fps.playerInFreezetrap = false;
            if (cc != null) cc.enabled = !(Cheats.Fly && Cheats.NoClip);
            Vector3 p = fps.transform.position; NavMeshHit hit;
            if (NavMesh.SamplePosition(p, out hit, 12f, -1)) MovePlayer(hit.position, true);
            Notes.Add("unstick"); menu.Toast("You're free");
        }

        public void RemoveTraps()
        {
            if (!InGame) { menu.Toast("Start a run first"); return; }
            int n = 0;
            foreach (var t in UnityEngine.Object.FindObjectsOfType<BearTrap>())
                if (t != null && !t.playerStuck) { UnityEngine.Object.Destroy(t.gameObject); n++; }
            traps.Clear(); nextTraps = 0f;
            menu.Toast(n == 0 ? "No traps out right now" : n == 1 ? "Removed 1 trap" : "Removed " + n + " traps");
        }

        public void Restart()
        {
            if (!InGame) { menu.Toast("Start a run first"); return; }
            Notes.Add("restart");
            SetOpen(false); Access.PrepareRestart();
            Time.timeScale = 1f; AudioListener.pause = false;
            Cursor.visible = false; Cursor.lockState = CursorLockMode.Locked;
            SceneManager.LoadScene(SceneManager.GetActiveScene().name);
        }

        public void ResetDay()
        {
            if (!InGame) { menu.Toast("Start a run first"); return; }
            starter.daysCounter = 1f; dayLock = -1f; menu.Toast("Days reset. You're on day 1 again");
        }

        // ------------------------------------------------------------ teleport
        private bool MovePlayer(Vector3 p, bool snap)
        {
            if (Cheats.AutoRunning) { menu.Toast("Auto finish is driving. Turn it off first"); return false; }
            if (!PlayerReady || cc == null) { menu.Toast(InGame ? "Get up or come out of hiding first" : "Start a run first"); return false; }
            var t = fps.transform;
            if (snap)
            {
                NavMeshHit hit;
                if (NavMesh.SamplePosition(p, out hit, 7f, -1) && Mathf.Abs(hit.position.y - p.y) < 2.5f) p = hit.position;
                p.y += 0.12f - (cc.center.y - cc.height * 0.5f) * t.lossyScale.y; // stand on the floor, not in it
            }
            bool on = cc.enabled;
            cc.enabled = false;
            t.position = p;
            cc.enabled = on;
            fps.m_MoveDir = Vector3.zero; fps.timeInAir = 0f;
            return true;
        }

        private static readonly Vector3[] RoomPos =
        {
            Vector3.zero, new Vector3(13f, 13.28f, 6f), new Vector3(-12f, 13.28f, 6f), new Vector3(13.5f, 13.28f, -8f),
            new Vector3(15f, 20.10f, 4f), new Vector3(-9.5f, 20.10f, -4.5f), new Vector3(-8.5f, 26.85f, -2.5f),
            new Vector3(-2.3f, 7.20f, -5.5f), new Vector3(1f, 1.25f, -4.5f), new Vector3(-1f, 17.05f, -21.5f),
            new Vector3(-0.5f, 13.28f, 11f), new Vector3(20f, 11.8f, -14.6f), new Vector3(12.5f, 12f, -19.5f),
            new Vector3(4f, 33.6f, 2f), new Vector3(-5f, 12.4f, -34f), new Vector3(-7f, 20.1f, -23.5f)
        };

        public void Teleport(int room)
        {
            bool ok;
            if (room == 0)
            {
                if (ender == null || ender.PlayerStartPos == null) { menu.Toast("Start a run first"); return; }
                ok = MovePlayer(ender.PlayerStartPos.position, false);
            }
            else
            {
                NavMeshHit near;
                if (room > 9 && !NavMesh.SamplePosition(RoomPos[room], out near, 7f, -1)) { menu.Toast("Can't find a safe spot there"); return; }
                ok = MovePlayer(room > 9 && NavMesh.SamplePosition(RoomPos[room], out near, 7f, -1) ? near.position : RoomPos[room], true);
            }
            if (ok) menu.Toast(Data.Rooms[room]);
        }

        public void SaveSpot()
        {
            if (!PlayerReady) { menu.Toast(InGame ? "Come out of hiding first" : "Start a run first"); return; }
            spot = fps.transform.position; hasSpot = true; menu.Toast("Spot saved");
        }
        public void LoadSpot() { if (hasSpot && MovePlayer(spot, false)) menu.Toast("Back at your spot"); }

        // ------------------------------------------------------------ items
        private struct Found { public int Item; public Transform T; }
        private readonly List<Found> world = new List<Found>();
        private readonly int[] counts = new int[Data.Items.Length];
        private Transform[] prefabs;
        private readonly Dictionary<string, int> tags = new Dictionary<string, int>(StringComparer.Ordinal);
        private float nextTagScan;

        private static Transform ReadPrefab(object src, string key)
        {
            if (src == null) return null;
            try { return src.GetType().GetProperty("new" + key)?.GetValue(src) as Transform; } catch { return null; }
        }

        private void LoadPrefabs()
        {
            if (inv == null && pick == null) return;
            prefabs = new Transform[Data.Items.Length];
            tags.Clear();
            int ok = 0;
            for (int i = 0; i < prefabs.Length; i++)
            {
                var p = ReadPrefab(inv, Data.Items[i].Key);
                if (p == null) p = ReadPrefab(pick, Data.Items[i].Key);
                if (p == null) continue;
                prefabs[i] = p; ok++;
                string tag = p.gameObject.tag;
                if (string.IsNullOrEmpty(tag) || tag == "Untagged")
                    foreach (var c in p.GetComponentsInChildren<Collider>(true))
                        if (c != null && c.gameObject.tag != "Untagged") { tag = c.gameObject.tag; break; }
                if (string.IsNullOrEmpty(tag) || tag == "Untagged") continue;
                tags[tag] = tags.ContainsKey(tag) ? -1 : i; // a tag shared by two items can't identify either
            }
            MenuPlugin.L.LogInfo("Items ready: " + ok + "/" + prefabs.Length + " prefabs, " + tags.Count + " tags.");
        }

        private static bool Held(Transform t)
        {
            for (; t != null; t = t.parent) if (t.name == "HandHoldObjects") return true;
            return false;
        }

        private void ScanItems()
        {
            if (prefabs == null) { LoadPrefabs(); if (prefabs == null) return; }
            if (!(menu.Open && menu.Tab == Menu.ItemsPage) && !Cheats.EspItems && !Cheats.Radar) return;
            float now = Time.unscaledTime;
            if (now < nextTagScan) return;
            nextTagScan = now + 1f;

            world.Clear(); Array.Clear(counts, 0, counts.Length);
            foreach (var kv in tags)
            {
                if (kv.Value < 0) continue;
                try { foreach (var go in GameObject.FindGameObjectsWithTag(kv.Key)) if (go != null) AddFound(kv.Value, go.transform); } catch { }
            }
        }

        private void AddFound(int item, Transform t)
        {
            var p = t.position;
            foreach (var w in world) if (w.Item == item && (w.T.position - p).sqrMagnitude < 0.5f) return;
            if (Held(t)) return;
            world.Add(new Found { Item = item, T = t }); counts[item]++;
        }

        public bool ItemAvailable(int i) { return prefabs != null && prefabs[i] != null; }
        public int ItemCount(int i) { return counts[i]; }

        private readonly List<GameObject> spawned = new List<GameObject>();
        private readonly Queue<int> queue = new Queue<int>();
        private int queueTotal;

        private bool CanSpawn()
        {
            if (!InGame) { menu.Toast("Start a run first"); return false; }
            if (!PlayerReady) { menu.Toast("Get up or come out of hiding first"); return false; }
            return prefabs != null;
        }

        private void Drop(int i, Vector3 pos)
        {
            var t = UnityEngine.Object.Instantiate(prefabs[i], pos, Quaternion.identity);
            if (!t.gameObject.activeSelf) t.gameObject.SetActive(true);
            // Dropped items call Citlali over when they land. Spawned ones shouldn't.
            foreach (var n in t.GetComponentsInChildren<HandObjectFalls>(true)) if (n != null) UnityEngine.Object.Destroy(n);
            spawned.Add(t.gameObject);
            nextTagScan = 0f;
        }

        private Vector3 DropPoint()
        {
            if (inv != null && inv.dropPoint != null) return inv.dropPoint.transform.position;
            var cam = GameCamera();
            return cam != null ? cam.transform.position + cam.transform.forward * 0.85f - Vector3.up * 0.5f : fps.transform.position;
        }

        public void SpawnItem(int i)
        {
            if (!CanSpawn() || !ItemAvailable(i)) return;
            Notes.Add("spawn " + Data.Items[i].Name);
            Drop(i, DropPoint());
            menu.Toast(Data.Items[i].Name + " spawned at your feet");
        }

        // One item every couple of frames, laid out in rings, so physics doesn't choke on a pile.
        public void SpawnAll()
        {
            if (!CanSpawn() || queue.Count > 0) return;
            Notes.Add("spawn all");
            for (int i = 0; i < Data.Items.Length; i++) if (ItemAvailable(i)) queue.Enqueue(i);
            queueTotal = queue.Count;
            menu.Toast("Raining " + queueTotal + " items");
        }

        private void TickQueue()
        {
            if (queue.Count == 0 || (Time.frameCount & 1) != 0) return;
            if (!PlayerReady || prefabs == null) { queue.Clear(); return; }
            int n = queueTotal - queue.Count, id = queue.Dequeue();
            if (!ItemAvailable(id)) return;
            float ring = n < 14 ? 1.6f : n < 30 ? 2.5f : 3.4f, ang = n * 2.399f;
            Vector3 from = DropPoint(), dir = new Vector3(Mathf.Cos(ang), 0f, Mathf.Sin(ang));
            RaycastHit hit; float dist = ring;
            if (Physics.Raycast(from, dir, out hit, ring, -1, QueryTriggerInteraction.Ignore)) dist = Mathf.Max(0f, hit.distance - 0.4f); // stay this side of walls
            Drop(id, from + dir * dist);
        }

        public void CleanUp()
        {
            int n = 0;
            foreach (var o in spawned) if (o != null) { UnityEngine.Object.Destroy(o); n++; }
            spawned.Clear(); queue.Clear(); world.Clear(); nextTagScan = 0f;
            menu.Toast(n == 0 ? "Nothing to clean up" : n == 1 ? "Deleted 1 item" : "Deleted " + n + " items");
        }

        // ------------------------------------------------------------ hands
        // Holding an item = InventoryController.have<Key> plus its model under the camera being switched on.
        private sealed class Hand { public PropertyInfo Have; public PropertyInfo Model; }
        private static Hand[] hands;
        private readonly Dictionary<int, Vector3> handHome = new Dictionary<int, Vector3>();
        private bool holding; private float nextHands;

        private static void MapHands()
        {
            if (hands != null) return;
            hands = new Hand[Data.Items.Length];
            var props = typeof(InventoryController).GetProperties();
            for (int i = 0; i < hands.Length; i++)
            {
                var h = hands[i] = new Hand(); string key = Data.Items[i].Key;
                foreach (var q in props)
                {
                    if (q.PropertyType == typeof(bool) && q.Name == "have" + key) h.Have = q;
                    if (q.PropertyType == typeof(GameObject) && string.Equals(q.Name, key, StringComparison.OrdinalIgnoreCase)) h.Model = q;
                }
            }
        }

        private bool Has(int i) { return hands[i].Have != null && (bool)hands[i].Have.GetValue(inv); }

        private void SetHand(int i, bool on)
        {
            var h = hands[i];
            if (h.Have != null && (bool)h.Have.GetValue(inv) != on) h.Have.SetValue(inv, on);
            var m = h.Model != null ? h.Model.GetValue(inv) as GameObject : null;
            if (m == null) return;
            if (m.activeSelf != on) m.SetActive(on);
            Vector3 home;
            if (!on && handHome.TryGetValue(i, out home)) { m.transform.localPosition = home; handHome.Remove(i); }
        }

        private void DropButton(bool on)
        {
            if (inv.dropObjectButton != null) inv.dropObjectButton.SetActive(on);
            if (pick != null && pick.dropObjectButton != null) pick.dropObjectButton.SetActive(on);
        }

        private void ActionButtons(int i, bool on)
        {
            string key = i >= 0 ? Data.Items[i].Key : null;
            if (inv.shootButton != null) inv.shootButton.SetActive(on && key == "oldShotgun");
            if (inv.arrowButton != null) inv.arrowButton.SetActive(on && key == "armborst");
            if (inv.sprayButton != null) inv.sprayButton.SetActive(on && key == "pepperspray");
            if (inv.useRemoteButton != null) inv.useRemoteButton.SetActive(on && key == "remote");
        }

        private void ClearHands()
        {
            for (int i = 0; i < hands.Length; i++) SetHand(i, false);
            DropButton(false); ActionButtons(-1, false);
        }

        public void EmptyHands()
        {
            if (!InGame || inv == null) { menu.Toast("Start a run first"); return; }
            MapHands(); Cheats.HoldAll = false; holding = false; ClearHands();
            menu.Toast("Hands are empty");
        }

        public void GiveItem(int i)
        {
            if (!CanSpawn() || inv == null) return;
            MapHands();
            if (hands[i].Have == null) { menu.Toast("You can't hold that one"); return; }
            Notes.Add("give " + Data.Items[i].Name);
            if (Cheats.HoldAll) { Cheats.HoldAll = false; holding = false; }
            else for (int j = 0; j < hands.Length; j++) if (j != i && Has(j) && ItemAvailable(j)) Drop(j, DropPoint()); // don't lose what you had
            ClearHands();
            SetHand(i, true); DropButton(true); ActionButtons(i, true);
            menu.Toast(Data.Items[i].Name + " is in your hand");
        }

        private void TickHands()
        {
            if (Cheats.HoldAll && inv != null && PlayerReady)
            {
                if (holding && Time.unscaledTime < nextHands) return;
                nextHands = Time.unscaledTime + 0.25f; // topped up, so using a key doesn't take it away
                MapHands();
                var cam = GameCamera();
                if (cam == null) return;
                if (!holding)
                {
                    for (int j = 0; j < hands.Length; j++) if (Has(j) && ItemAvailable(j)) Drop(j, DropPoint());
                    Notes.Add("hold everything");
                }
                holding = true;
                int n = 0;
                for (int i = 0; i < hands.Length; i++)
                {
                    // Holding the pillow is what makes her track you, so that one stays out.
                    if (Data.Items[i].Key == "teddy" || hands[i].Have == null) continue;
                    SetHand(i, true);
                    var m = hands[i].Model != null ? hands[i].Model.GetValue(inv) as GameObject : null;
                    if (m == null) continue;
                    if (!handHome.ContainsKey(i) && m.transform.parent != null)
                    {
                        handHome[i] = m.transform.localPosition;
                        float r = 0.075f * Mathf.Sqrt(n + 0.5f), a = n * 2.399f; // fan them out like a sunflower
                        Vector3 off = cam.transform.right * (Mathf.Cos(a) * r - 0.15f) + cam.transform.up * (Mathf.Sin(a) * r * 0.7f + 0.10f);
                        m.transform.position += off;
                    }
                    n++;
                }
                DropButton(false); // one press would throw all of them at once, over and over
            }
            else if (!Cheats.HoldAll && holding)
            {
                holding = false;
                if (inv != null && hands != null) ClearHands();
            }
        }

        public void GoToItem(int i)
        {
            if (!PlayerReady) { menu.Toast(InGame ? "Get up or come out of hiding first" : "Start a run first"); return; }
            Transform best = null; float near = float.MaxValue; var me = fps.transform.position;
            foreach (var w in world)
            {
                if (w.Item != i || w.T == null) continue;
                float d = (w.T.position - me).sqrMagnitude;
                if (d < near) { near = d; best = w.T; }
            }
            if (best == null) { menu.Toast("None out in the house right now"); return; }
            // items sit on furniture, so look for floor a little below them
            if (MovePlayer(best.position - Vector3.up * 1.2f, true)) menu.Toast("Went to the " + Data.Items[i].Name.ToLowerInvariant());
        }

        // ------------------------------------------------------------ ESP
        private readonly List<EspEntry> esp = new List<EspEntry>();
        private readonly List<Transform> traps = new List<Transform>();
        private float nextTraps;

        private bool Project(Camera cam, Vector3 p, out float x, out float y, out float dist)
        {
            dist = Vector3.Distance(cam.transform.position, p);
            var s = cam.WorldToScreenPoint(p);
            x = s.x / gfx.S; y = (Screen.height - s.y) / gfx.S;
            return s.z > 0.1f && dist <= Cheats.EspRange && x > -60 && y > -60 && x < gfx.Width + 60 && y < gfx.Height + 60;
        }

        private void DrawEsp()
        {
            esp.Clear();
            if (!Cheats.EspItems && !Cheats.EspCitlali && !Cheats.EspTraps && !Cheats.EspLines && !Cheats.EspLocks) return;
            var cam = GameCamera();
            if (cam == null) return;
            float x, y, d;
            if (Cheats.EspItems)
                foreach (var w in world)
                    if (w.T != null && w.T.gameObject.activeInHierarchy && Project(cam, w.T.position, out x, out y, out d))
                        esp.Add(new EspEntry { Label = Data.Items[w.Item].Name, Color = Data.CatColors[Data.Items[w.Item].Cat], X = x, Y = y, Dist = d });
            if (Cheats.EspTraps)
            {
                FindTraps();
                foreach (var t in traps)
                    if (t != null && Project(cam, t.position, out x, out y, out d))
                        esp.Add(new EspEntry { Label = "Trap", Color = new Col(1f, 0.62f, 0.35f), X = x, Y = y, Dist = d });
            }
            if (Cheats.EspLocks)
            {
                FindLocks();
                foreach (var l in locks)
                    if (l.Value != null && Project(cam, l.Value.position, out x, out y, out d))
                        esp.Add(new EspEntry { Label = l.Key, Color = new Col(0.55f, 1f, 0.55f), X = x, Y = y, Dist = d });
            }
            Vector3 her;
            if (Cheats.EspLines && HerPosition(out her) && Project(cam, her + Vector3.up * 2f, out x, out y, out d))
                Menu.DrawLine(gfx, gfx.Width * 0.5f, gfx.Height, x, y, Look.Themes[Mathf.Clamp(Look.Theme, 0, Look.Themes.Length - 1)]);
            if (Cheats.EspCitlali && HerPosition(out her) && Project(cam, her + Vector3.up * 4f, out x, out y, out d))
            {
                float x2, y2, d2;
                Project(cam, her, out x2, out y2, out d2);
                esp.Add(new EspEntry { Label = Cheats.Freeze ? "Citlali (frozen)" : "Citlali", Color = new Col(0.90f, 0.44f, 1f), X = x, Y = y, Dist = d, Box = true, BoxH = Mathf.Abs(y2 - y) });
            }
            Menu.DrawEsp(gfx, esp);
        }

        private void FindTraps()
        {
            if (Time.unscaledTime < nextTraps) return;
            nextTraps = Time.unscaledTime + 1f; traps.Clear();
            foreach (var b in UnityEngine.Object.FindObjectsOfType<BearTrap>()) if (b != null) traps.Add(b.transform);
        }

        private readonly List<Blip> blips = new List<Blip>();
        private void DrawRadar()
        {
            if (!Cheats.Radar || !PlayerReady) return;
            var cam = GameCamera();
            if (cam == null) return;
            blips.Clear();
            Vector3 me = cam.transform.position, f = cam.transform.forward; f.y = 0f;
            if (f.sqrMagnitude < 0.0001f) f = Vector3.forward;
            f = f.normalized;
            foreach (var w in world)
                if (w.T != null) AddBlip(w.T.position, me, f, Data.CatColors[Data.Items[w.Item].Cat], 6f, true);
            FindTraps();
            foreach (var t in traps) if (t != null) AddBlip(t.position, me, f, new Col(1f, 0.62f, 0.35f), 7f, true);
            Vector3 her;
            if (HerPosition(out her)) AddBlip(her, me, f, new Col(1f, 0.30f, 0.45f), 13f, false);
            Menu.DrawRadar(gfx, blips);
        }

        private void AddBlip(Vector3 p, Vector3 me, Vector3 f, Col c, float size, bool sameFloor)
        {
            const float range = 26f;
            Vector3 d = p - me;
            float x = d.x * f.z - d.z * f.x, z = d.x * f.x + d.z * f.z;
            if (sameFloor && (Mathf.Abs(d.y) > 5.5f || x * x + z * z > range * range)) return;
            blips.Add(new Blip { X = x / range, Z = z / range, Color = Mathf.Abs(d.y) > 5.5f ? c.Fade(0.45f) : c, Size = size });
        }
    }

    // ---------------------------------------------------------------- game hooks
    internal static class Hooks
    {
        private static int done, total;
        private static Harmony h;

        private static HarmonyMethod Local(string name, int priority)
        {
            return name == null ? null : new HarmonyMethod(typeof(Hooks).GetMethod(name, BindingFlags.Static | BindingFlags.NonPublic)) { priority = priority };
        }

        private static void Patch(Type type, string method, string prefix, string postfix = null)
        {
            total++;
            try
            {
                if (type == null) throw new Exception("type not found");
                var target = AccessTools.Method(type, method);
                if (target == null) throw new Exception("method not found");
                h.Patch(target, Local(prefix, Priority.First), Local(postfix, Priority.Last));
                done++;
            }
            catch (Exception e) { MenuPlugin.L.LogWarning("Hook " + (type != null ? type.Name : "?") + "." + method + " skipped: " + e.Message); }
        }

        internal static void Install(Harmony harmony)
        {
            h = harmony;
            // god mode
            Patch(typeof(playerCaught), "Update", nameof(CaughtUpdate));
            Patch(typeof(FirstPersonController_Egen), "PlayerGetsCaught", nameof(NotKnockedDown));
            Patch(typeof(BearTrap), "OnTriggerEnter", nameof(TrapEnter));
            // Citlali
            Patch(typeof(EnemyAIGranny), "FixedUpdate", nameof(HerBrain), nameof(HerBrainAfter));
            Patch(typeof(EnemyEye), "Update", nameof(HerEyes));
            Patch(typeof(GrannyHear), "OnTriggerEnter", nameof(HerEars));
            Patch(AccessTools.TypeByName("CitlaliMod.CitlaliInstance"), "Tick", nameof(FrozenPose), nameof(HerShape));
            Patch(Access.Find("CitlaliLaPeace"), "Tick", nameof(FrozenLaPeace));
            // fly
            Patch(typeof(FirstPersonController_Egen), "FixedUpdate", nameof(PlayerPhysics));
            // keep the game's hands off the mouse while the menu is open
            Patch(typeof(FirstPersonController_Egen), "RotateView", nameof(FreeLook));
            Patch(typeof(MouseLook), "LookRotation", nameof(FreeLook));
            Patch(typeof(MouseLook), "UpdateCursorLock", nameof(NotInMenu));
            Patch(typeof(PickUp), "Update", nameof(HandBefore), nameof(HandAfter));
            Patch(typeof(openDoors), "Update", nameof(DoorBefore), nameof(DoorAfter));
            Patch(Access.Find("SpeedrunUtilities"), "Update", nameof(TimerBefore), nameof(TimerAfter));
            Patch(typeof(shootGun), "Update", nameof(NotInMenu));
            Patch(typeof(ShootArrow), "Update", nameof(NotInMenu));
            MenuPlugin.L.LogInfo("Hooks installed: " + done + "/" + total);
        }

        private static bool NotInMenu() { return !Core.MenuOpen; }
        private static bool FreeLook() { return !Core.MenuOpen && !Cheats.AutoRunning; }

        // While the auto run is driving, only its own presses reach the game.
        private static bool HandBefore(PickUp __instance)
        {
            if (Core.MenuOpen || (Cheats.AutoRunning && !Core.Direct)) return false;
            if (Cheats.Reach) try { Core.ReachOn(__instance.SeeRay, __instance.layerMask, g => __instance.SeeRay = g); } catch { }
            return true;
        }
        private static void HandAfter(PickUp __instance) { try { Core.ReachOff(g => __instance.SeeRay = g); } catch { } }
        private static bool DoorBefore(openDoors __instance)
        {
            if (Core.MenuOpen || Cheats.AutoRunning) return false;
            if (Cheats.Reach) try { Core.ReachOn(__instance.doorRay, __instance.layerMask, g => __instance.doorRay = g); } catch { }
            return true;
        }
        private static void DoorAfter(openDoors __instance) { try { Core.ReachOff(g => __instance.doorRay = g); } catch { } }

        // The timer belongs to HauOwO's mod. Let it tick, then take back however much shouldn't have counted.
        private static void TimerBefore(out float __state)
        {
            __state = -1f;
            if (!Cheats.FreezeTimer && Cheats.TimerSpeed > 0.95f && Cheats.TimerSpeed < 1.05f) return;
            var t = Access.Get("SpeedrunUtilities", "gameTimer");
            if (t is float) __state = (float)t;
        }
        private static void TimerAfter(float __state)
        {
            if (__state < 0f) return;
            var t = Access.Get("SpeedrunUtilities", "gameTimer");
            if (!(t is float)) return;
            float added = (float)t - __state;
            if (added > 0f) Access.Set("SpeedrunUtilities", "gameTimer", __state + (Cheats.FreezeTimer ? 0f : added * Cheats.TimerSpeed));
        }

        private static void CaughtUpdate(playerCaught __instance)
        {
            if (__instance == null) return;
            if (Cheats.Safe || Cheats.Freeze) __instance.grannyTakePlayer = false;
            if (!Cheats.Safe) return;
            __instance.spiderBitePlayer = false;
            __instance.explodingPlayer = false;
            __instance.playerFallDead = false;
            __instance.momSpiderEat = false;
        }

        // Everything that floors the player ends up here. Refusing it keeps the camera and controls with you.
        private static bool NotKnockedDown(FirstPersonController_Egen __instance)
        {
            if (!Cheats.Safe) return true;
            try { if (__instance != null) __instance.playerCaught = false; } catch { }
            return false;
        }

        private static bool TrapEnter(Collider other)
        {
            try { return !Cheats.Safe || other == null || (other.gameObject.name != "Player" && other.transform.root.name != "Player"); }
            catch { return true; }
        }

        private static void CalmHer(EnemyAIGranny her)
        {
            if (Cheats.Safe || Cheats.Freeze)
            {
                her.dontHitPlayer = true;
                her.startAttack = false;
                her.attackingPlayer = false;
                her.GrannyGonnaSmack = false;
                her.playerGetCaught = false;
            }
            if (Cheats.NoSee)
            {
                her.seePlayer = false;
                her.huntPlayer = false;
                her.grannyIsFollow = false;
                her.playerNearGranny = false;
            }
            if (Cheats.NoHear) { her.grannyHearPlayer = false; her.grannyHearObject = false; }
        }

        private static bool HerBrain(EnemyAIGranny __instance)
        {
            try { if (__instance != null) { CalmHer(__instance); SpeedBack(__instance); } } catch { }
            return !Cheats.Freeze;
        }
        private static void HerBrainAfter(EnemyAIGranny __instance)
        {
            try { if (__instance != null) { CalmHer(__instance); SpeedUp(__instance); } } catch { }
        }

        // Her brain should only ever see her normal speed, so the change is taken off before it runs and put back after.
        private static float paceBase, paceSet = -1f;
        private static void SpeedBack(EnemyAIGranny her)
        {
            var nav = her.navComponent;
            if (paceSet >= 0f && nav != null && Mathf.Abs(nav.speed - paceSet) < 0.001f) nav.speed = paceBase;
            paceSet = -1f;
        }
        private static void SpeedUp(EnemyAIGranny her)
        {
            var nav = her.navComponent;
            if (nav == null || Mathf.Abs(Cheats.HerSpeed - 1f) < 0.05f) return;
            paceBase = nav.speed; nav.speed = paceSet = paceBase * Cheats.HerSpeed;
        }

        // Size and spin only touch her visible model, after the mod has posed it.
        private static FieldInfo rootField, brainField;
        private static float sizeSet = -1f, sizeBase = 1f;
        private static float lift; private static Vector3 liftedTo;
        private static void HerShape(object __instance)
        {
            bool sized = Mathf.Abs(Cheats.HerSize - 1f) > 0.04f;
            if (!sized && !Cheats.Spin && !Cheats.Float && !Cheats.UpsideDown && sizeSet < 0f) return;
            try
            {
                var t = __instance.GetType();
                if (rootField == null)
                {
                    rootField = t.GetField("root", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
                    brainField = t.GetField("aiGranny", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
                }
                if (rootField == null || brainField == null || brainField.GetValue(__instance) as EnemyAIGranny == null) return;
                var root = rootField.GetValue(__instance) as GameObject;
                if (root == null) return;
                var tf = root.transform;
                float now = tf.localScale.x;
                if (sizeSet < 0f || Mathf.Abs(now - sizeSet) > 0.0005f) sizeBase = now; // the mod rewrote it, so that's her real size
                float want = sized ? sizeBase * Cheats.HerSize : sizeBase;
                if (Mathf.Abs(now - want) > 0.0005f) tf.localScale = new Vector3(want, want, want);
                sizeSet = sized ? want : -1f;
                if (Cheats.UpsideDown) tf.rotation = tf.rotation * Quaternion.Euler(0f, 0f, 180f);
                float up = (Cheats.UpsideDown ? 4f * (sized ? Cheats.HerSize : 1f) : 0f) + (Cheats.Float ? 1.1f + 0.45f * Mathf.Sin(Time.time * 2.2f) : 0f);
                if ((tf.position - liftedTo).sqrMagnitude < 0.000001f) tf.position -= Vector3.up * lift; // not moved since last time
                lift = up; if (up > 0f) tf.position += Vector3.up * up;
                liftedTo = tf.position;
                if (Cheats.Spin) tf.rotation = Quaternion.AngleAxis(Time.time * 420f % 360f, Vector3.up) * tf.rotation;
            }
            catch { }
        }

        private static bool HerEyes(EnemyEye __instance)
        {
            if (!Cheats.NoSee && !Cheats.Freeze) return true;
            if (__instance != null) { __instance.seePlayer = false; __instance.seePlayerL = false; __instance.seePlayerR = false; }
            return false;
        }

        private static bool HerEars() { return !Cheats.NoHear && !Cheats.Freeze; }
        private static void FrozenPose(ref float dt) { if (Cheats.Freeze) dt = 0.00001f; }
        private static void FrozenLaPeace(ref float dt) { if (Cheats.Freeze) dt = 0f; }
        private static bool PlayerPhysics() { return !Cheats.Fly && !Cheats.AutoRunning; }
    }
}
