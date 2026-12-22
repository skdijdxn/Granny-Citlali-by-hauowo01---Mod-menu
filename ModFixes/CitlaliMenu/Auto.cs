using System;
using System.Collections.Generic;
using System.Reflection;
using UnityEngine;
using UnityEngine.AI;

namespace CitlaliMenu
{
    // Everything on the Speedrun tab: the frozen timer, both auto finishes and "unlock everything".
    // Locks are opened by the game's own PickUp script: we point its "what am I looking at" ray at the lock and
    // press its button, so the animations, sounds and achievements are the real ones.
    internal sealed partial class Core
    {
        private sealed class Target
        {
            public string Tag, Label; public int Times = 1; public Func<CheckExitDoor, bool> Done; public bool Front;
            public Target(string tag, string label, bool front = false, Func<CheckExitDoor, bool> done = null, int times = 1) { Tag = tag; Label = label; Front = front; Done = done; Times = times; }
        }
        private sealed class Job
        {
            public string Key, Tag; public Target[] Targets;
            public Job(string key, string tag, params Target[] targets) { Key = key; Tag = tag; Targets = targets; }
        }

        // Key = the item in Data.Items, Tag = how the game marks that pickup in the house.
        private static readonly Job[] Jobs =
        {
            new Job("specialkey", "specialkey", new Target("vind2lock", "attic lock")),
            new Job("weaponKey", "weaponkey", new Target("vapenskopdoor", "weapon cabinet")),
            new Job("safeKey", "safekey", new Target("safedoor", "cellar safe")),
            new Job("playhouseKey", "playhousekey", new Target("phpadlock", "playhouse padlock")),
            new Job("screwdriver", "screwdriver",
                new Target("screw1", "tunnel screw"), new Target("screw2", "tunnel screw"),
                new Target("screwout1", "lock box screw", true, e => e.extremeLockOk), new Target("screwout2", "lock box screw", true, e => e.extremeLockOk),
                new Target("screwout3", "lock box screw", true, e => e.extremeLockOk), new Target("screwout4", "lock box screw", true, e => e.extremeLockOk),
                new Target("spak", "lock box lever", true, e => e.extremeLockOk)),
            new Job("Avbitare", "avbitare",
                new Target("bluekabelvind", "attic fan wire"),
                new Target("bluekabelcellar", "cellar alarm wire", true, e => e.lampa2ok),
                new Target("bluekabel", "door alarm wire", true, e => e.lampa1ok)),
            new Job("Hammare", "hammer",
                new Target("planka", "front door plank", true, e => e.planka1Bort && e.planka2Bort, 2)),
            new Job("hanglockKey", "hanglockkey",
                new Target("hanglockgarage", "garage padlock"),
                new Target("hanglock", "front door padlock", true, e => e.hangLockBort)),
            new Job("battery", "battery", new Target("batteryholder", "battery lock", true, e => e.batteryLockOk)),
            new Job("padlockCode", "dpadlockCode", new Target("dpadlock", "digital padlock", true, e => e.DpadlockBort)),
        };

        // Extra locks only "unlock everything" bothers with: item flag, tag or object name.
        private static readonly string[][] ExtraLocks =
        {
            new[] { "Hammare", "plankavind", null }, new[] { "kugg1", "stortkugg", null }, new[] { "kugg2", "stortkugg", null },
            new[] { "screwdriver", "screwspidercellar", null }, new[] { "rustyPadlockKey", "irondoors", "PadlockSpiderCellar" },
            new[] { "spiderKey", "irondoors", "ironDoorLock" }, new[] { "chainCutter", "irondoors", "ChainCutCollider" },
            new[] { "wheelCrank", "irondoors", "WheelCrankCollider" }
        };

        // ------------------------------------------------------------ running a routine
        private IEnumerator<float> routine; private float routineWait; private bool routineMoves;
        private string autoTitle, autoSub, loggedSub; private float autoPart;
        private bool autoDone; private float awakeFor, nextBedSkip;
        private CheckExitDoor exit;
        private GameObject proxy;
        private Vector3 holdAt, aimAt; private bool holding3, aiming; private float yaw, pitch;

        private CheckExitDoor Exit() { if (exit == null) exit = UnityEngine.Object.FindObjectOfType<CheckExitDoor>(); return exit; }

        private void ResetAuto()
        {
            routine = null; routineWait = 0f; routineMoves = false; Cheats.AutoRunning = false;
            autoDone = false; awakeFor = 0f; nextBedSkip = Time.unscaledTime + 1f; exit = null; proxy = null; holding3 = aiming = false;
            doorQueue.Clear(); locks.Clear(); nextLocks = 0f;
        }

        private void Begin(IEnumerator<float> r, bool moves)
        {
            routine = r; routineWait = 0f; routineMoves = moves; autoPart = 0f; autoTitle = null; autoSub = null;
            Cheats.AutoRunning = moves;
            if (!moves) return;
            Cheats.HoldAll = false;
            var e = fps.transform.eulerAngles; yaw = e.y; pitch = 0f;
        }

        private void StopRoutine(bool restorePlayer)
        {
            bool moved = routineMoves;
            routine = null; routineMoves = false; holding3 = aiming = false; Cheats.AutoRunning = false; autoTitle = null;
            if (!moved || !restorePlayer || !PlayerReady || cc == null) return;
            cc.enabled = true; ccOff = false;
            Vector3 p = fps.transform.position; NavMeshHit hit;
            if (NavMesh.SamplePosition(p, out hit, 12f, -1)) MovePlayer(hit.position, true);
            if (fps.m_MouseLook != null && fps.m_Camera != null) fps.m_MouseLook.Init(fps.transform, fps.m_Camera.transform);
        }

        private void TickAuto()
        {
            if (Access.EndingPlaying())
            {
                if (routine != null) { Notes.Add("auto: ending started"); StopRoutine(false); }
                autoDone = true; return;
            }
            TickBedSkip();
            awakeFor = PlayerReady ? awakeFor + Time.deltaTime : 0f;

            if (routine != null && routineMoves && !Cheats.AutoSatisfying) { StopRoutine(true); menu.Toast("Auto finish stopped. You're back in control"); return; }
            if (!Cheats.AutoInstant && !Cheats.AutoSatisfying) autoDone = false;

            // both wait for you to be awake and for the menu to be closed
            if (menu.Open && (routine == null || routineMoves)) { HoldStill(); return; }
            if (!menu.Open && !autoDone && awakeFor > 0.4f && (routine == null || !routineMoves))
            {
                if (Cheats.AutoInstant) { autoDone = true; FinishNow(); return; }
                if (Cheats.AutoSatisfying) { autoDone = true; Notes.Add("auto: satisfying run"); Begin(Satisfying(), true); }
            }
            if (routine == null) return;
            if (routineMoves && !PlayerReady) return;
            HoldStill();
            routineWait -= Time.deltaTime * (routineMoves ? Cheats.AutoSpeed : 1f);
            if (routineWait > 0f || Time.timeScale <= 0.01f) return;
            bool more;
            try { more = routine.MoveNext(); }
            catch { StopRoutine(true); menu.Toast("Something went wrong there, so I stopped"); throw; }
            if (routine == null) return; // it ended itself
            if (autoSub != loggedSub) { loggedSub = autoSub; if (autoSub != null) Notes.Add("auto: " + autoSub + " at " + fps.transform.position); }
            if (more) routineWait = routine.Current; else StopRoutine(true);
        }

        private void TickBedSkip()
        {
            if (!Cheats.SkipBed || PlayerReady || starter == null || Time.unscaledTime < nextBedSkip) return;
            nextBedSkip = Time.unscaledTime + 0.5f;
            if (starter.playerInBed != null && starter.playerInBed.activeInHierarchy) Access.Set("SpeedrunUtilities", "pendingBedSkip", true);
        }

        private void HoldStill()
        {
            if (!routineMoves || !PlayerReady || cc == null) return;
            cc.enabled = false; ccOff = false;
            fps.m_MoveDir = Vector3.zero; fps.timeInAir = 0f;
            if (holding3) fps.transform.position = holdAt;
            if (!aiming || fps.m_Camera == null) return;
            Vector3 d = aimAt - Eye();
            if (d.sqrMagnitude < 0.0001f) return;
            float wantYaw = Mathf.Atan2(d.x, d.z) * Mathf.Rad2Deg, wantPitch = -Mathf.Atan2(d.y, new Vector2(d.x, d.z).magnitude) * Mathf.Rad2Deg;
            float k = 1f - Mathf.Exp(-Time.deltaTime * 16f * Cheats.AutoSpeed);
            yaw = Mathf.LerpAngle(yaw, wantYaw, k); pitch = Mathf.LerpAngle(pitch, wantPitch, k);
            fps.transform.rotation = Quaternion.Euler(0f, yaw, 0f);
            fps.m_Camera.transform.localRotation = Quaternion.Euler(pitch, 0f, 0f);
        }

        // ------------------------------------------------------------ aiming the game's own hand
        private Vector3 Eye() { return pick != null && pick.SeeRay != null && proxy != pick.SeeRay ? pick.SeeRay.transform.position : fps.transform.position + Vector3.up * 2.8f; }

        private static Vector3 Middle(GameObject go)
        {
            var c = go.GetComponent<Collider>();
            return c != null && c.enabled ? c.bounds.center : go.transform.position;
        }

        private bool Hits(Vector3 from, Vector3 at, GameObject go, float max)
        {
            Vector3 d = at - from; float len = d.magnitude;
            if (len < 0.01f || len > max) return false;
            RaycastHit hit;
            return Physics.Raycast(from, d / len, out hit, 5f, pick.layerMask.value) && hit.collider != null && hit.collider.gameObject == go;
        }

        private static readonly Vector3[] Around = MakeAround();
        private static Vector3[] MakeAround()
        {
            var l = new List<Vector3>();
            foreach (float up in new[] { 0f, 0.5f, -0.5f, 1.2f, -1.2f })
                for (int i = 0; i < 12; i++) { float a = i * Mathf.PI / 6f; l.Add(new Vector3(Mathf.Cos(a), up, Mathf.Sin(a)).normalized); }
            l.Add(Vector3.up); l.Add(Vector3.down);
            return l.ToArray();
        }

        // Somewhere the game's 5 unit reach can see it from.
        private bool FindRay(GameObject go, out Vector3 from, out Vector3 at)
        {
            at = Middle(go);
            if (PlayerReady) { from = Eye(); if (Hits(from, at, go, 4.9f)) return true; }
            foreach (float r in new[] { 1.4f, 0.8f, 0.4f, 2.4f, 0.15f })
                foreach (var d in Around) { from = at + d * r; if (Hits(from, at, go, 4.9f)) return true; }
            from = at; return false;
        }

        // Points the hand at something and presses E once.
        private bool Press(GameObject go)
        {
            if (go == null || pick == null || !go.activeInHierarchy) return false;
            Vector3 from, at;
            if (!FindRay(go, out from, out at)) { Notes.Add("can't reach " + go.name + " (" + go.tag + ")"); return false; }
            if (proxy == null) proxy = new GameObject("CitlaliMenu_Hand");
            proxy.transform.position = from;
            proxy.transform.rotation = Quaternion.LookRotation((at - from).normalized);
            var real = pick.SeeRay; bool open = MenuOpen;
            try
            {
                MenuOpen = false; Direct = true;
                pick.SeeRay = proxy; pick.playSound = false; pick.readyPickUp = true; pick.pickUp = true;
                pick.Update();
                // look away again, so the "Hammer" / "Need a key" text doesn't stay on screen
                pick.pickUp = false; proxy.transform.position = new Vector3(0f, 5000f, 0f); proxy.transform.rotation = Quaternion.LookRotation(Vector3.up);
                pick.Update();
            }
            finally { pick.pickUp = false; pick.SeeRay = real; MenuOpen = open; Direct = false; }
            return true;
        }
        internal static bool Direct;

        private static int ItemIndex(string key) { for (int i = 0; i < Data.Items.Length; i++) if (Data.Items[i].Key == key) return i; return -1; }

        private bool PressWith(string key, GameObject go)
        {
            MapHands();
            int i = ItemIndex(key); var have = i >= 0 ? hands[i].Have : null;
            bool had = have != null && (bool)have.GetValue(inv);
            if (have != null) have.SetValue(inv, true);
            try { return Press(go); }
            finally { if (had) { SetHand(i, true); DropButton(true); } else if (have != null) have.SetValue(inv, false); }
        }

        private static List<GameObject> Tagged(string tag)
        {
            var l = new List<GameObject>();
            try { foreach (var g in GameObject.FindGameObjectsWithTag(tag)) if (g != null) l.Add(g); } catch { }
            return l;
        }

        private GameObject Nearest(string tag, bool item)
        {
            GameObject best = null; float near = float.MaxValue; Vector3 me = fps.transform.position;
            foreach (var g in Tagged(tag))
            {
                if (item && Held(g.transform)) continue;
                float d = (g.transform.position - me).sqrMagnitude;
                if (d < near) { near = d; best = g; }
            }
            return best;
        }

        // ------------------------------------------------------------ getting there
        // Prefers real floor with a clear view. If there is none, hovers right in front of it.
        private void GoLookAt(GameObject go) { GoLookAt(Middle(go), go, null); }
        private void GoLookAt(Vector3 at, GameObject go, Vector3? side)
        {
            float eye = Mathf.Clamp(Eye().y - fps.transform.position.y, 0.5f, 5f);
            float feet = 0.12f - (cc.center.y - cc.height * 0.5f) * fps.transform.lossyScale.y;
            bool found = false; Vector3 stand = Vector3.zero; float best = float.MaxValue;
            foreach (float r in new[] { 2.6f, 1.8f, 3.4f })
                for (int i = 0; i < 16; i++)
                {
                    float a = i * Mathf.PI / 8f; var d = new Vector3(Mathf.Cos(a), 0f, Mathf.Sin(a));
                    if (side.HasValue && Vector3.Dot(d, side.Value) < 0.6f) continue;
                    NavMeshHit hit; Vector3 want = at + d * r - Vector3.up * eye;
                    if (!NavMesh.SamplePosition(want, out hit, 2.4f, -1)) continue;
                    Vector3 p = hit.position + Vector3.up * feet, from = p + Vector3.up * eye;
                    float drift = new Vector2(hit.position.x - want.x, hit.position.z - want.z).magnitude, dist = (at - from).magnitude;
                    if (drift > 1.5f || dist > 4.8f || dist < 0.7f) continue;
                    if (go != null && !Hits(from, at, go, 4.9f)) continue;
                    float score = Mathf.Abs(dist - 2.8f) + drift + Mathf.Abs(from.y - at.y) * 0.4f;
                    if (score < best) { best = score; stand = p; found = true; }
                }
            if (!found)
            {
                Vector3 from = at + (side ?? Vector3.forward) * 1.8f, dummy;
                if (go != null) FindRay(go, out from, out dummy);
                stand = from - Vector3.up * eye;
            }
            holdAt = stand; holding3 = true; fps.transform.position = stand;
            aimAt = at; aiming = true;
        }

        // ------------------------------------------------------------ the satisfying run
        private bool Left(Target t)
        {
            var e = Exit();
            if (t.Done != null && e != null && t.Done(e)) return false;
            if (t.Tag == "dpadlock") return e != null && !e.DpadlockBort;
            return Tagged(t.Tag).Count > 0;
        }

        private static string Nice(string key) { int i = ItemIndex(key); return i < 0 ? key : Data.Items[i].Name.ToLowerInvariant(); }

        private IEnumerator<float> Satisfying()
        {
            autoTitle = "Auto finish"; autoSub = "Getting ready"; autoPart = 0f;
            for (float t = 0f; t < 5f && !Access.HouseReady(); t += 0.25f) yield return 0.25f;
            MapHands(); if (prefabs == null) LoadPrefabs();
            Drop(); yield return 0.2f;

            var todo = new List<Job>();
            foreach (var j in Jobs)
            {
                bool any = false, front = false;
                foreach (var t in j.Targets) if ((t.Front || Cheats.AutoSide) && Left(t)) { any = true; front |= t.Front; }
                if (any && (front || Nearest(j.Tag, true) != null)) todo.Add(j); // no point chasing a side lock whose key isn't in this house
            }

            int done = 0;
            foreach (var job in todo)
            {
                autoPart = done++ / (todo.Count + 1f);
                foreach (var w in Fetch(job.Key, job.Tag)) yield return w;

                foreach (var t in job.Targets)
                {
                    if (!(t.Front || Cheats.AutoSide)) continue;
                    if (t.Tag == "dpadlock") { foreach (var w in TypeCode()) yield return w; continue; }
                    for (int n = 0; n < t.Times && Left(t); n++)
                    {
                        var go = Nearest(t.Tag, false);
                        if (go == null) break;
                        autoSub = "Opening the " + t.Label;
                        if (n == 0) { GoLookAt(go); yield return 0.42f; }
                        if (go != null) { if (Has(ItemIndex(job.Key))) Press(go); else PressWith(job.Key, go); }
                        yield return 0.4f;
                    }
                }
                autoSub = "Dropping the " + Nice(job.Key);
                Drop(); yield return 0.18f;
            }

            foreach (var w in Fetch("exitKey", "exitkey")) yield return w;
            autoPart = 1f; autoSub = "Out the front door";
            ForceFrontDoor();
            var door = Nearest("exitdoor", false);
            if (door != null) { GoLookAt(door); yield return 0.7f; if (door != null) { if (Has(ItemIndex("exitKey"))) Press(door); else PressWith("exitKey", door); } yield return 1.2f; }
            if (!Access.EndingPlaying()) FinishNow(); // the door didn't take it, so end the run the direct way
        }

        private IEnumerable<float> Fetch(string key, string tag)
        {
            int i = ItemIndex(key);
            if (i < 0) yield break;
            if (Has(i)) yield break;
            autoSub = "Getting the " + Nice(key);
            var go = Nearest(tag, true);
            if (go != null)
            {
                GoLookAt(go); yield return 0.42f;
                if (go != null) Press(go);
                yield return 0.12f;
                if (!Has(i) && go != null) { UnityEngine.Object.Destroy(go); } // boxed in somewhere: take it anyway
            }
            if (!Has(i)) { ClearHands(); SetHand(i, true); DropButton(true); ActionButtons(i, true); }
            yield return 0.22f;
        }

        // Uses the game's own "drop what I'm holding".
        private void Drop() { if (inv != null) inv.CheckInventory(); }

        private IEnumerable<float> TypeCode()
        {
            var e = Exit();
            if (e == null || e.DpadlockBort) yield break;
            autoSub = "Typing in the padlock code";
            const string T = "MiSideAchievements";
            object at = Access.Get(T, "westPcQuadCenter"), code = Access.Get(T, "runPadlockCodeRaw");
            if (at is Vector3 && ((Vector3)at).sqrMagnitude > 1f)
            {
                object n = Access.Get(T, "WestPcScreenNormal");
                Vector3? side = null;
                if (n is Vector3) { var s = (Vector3)n; s.y = 0f; if (s.sqrMagnitude > 0.01f) side = s.normalized; }
                GoLookAt((Vector3)at, null, side); yield return 0.5f;
                string c = code as string;
                if (c != null)
                    for (int n2 = 1; n2 <= c.Length; n2++)
                    {
                        Access.Set(T, "westEnteredDigits", c.Substring(0, n2));
                        Access.Call(T, "RedrawWestKeypadTexture"); Access.Call(T, "PlayWestKeypadTone", 1.9f, 0.45f);
                        yield return 0.16f;
                    }
            }
            OpenPadlock(); yield return 0.45f;
        }

        private void OpenPadlock()
        {
            Access.Set("MiSideAchievements", "westKeypadUnlockedThisRun", true);
            Access.Call("MiSideAchievements", "UnlockFrontDoorDigitalPadlock");
            Access.Call("MiSideAchievements", "RedrawWestKeypadTexture");
            var e = Exit(); if (e != null) e.DpadlockBort = true;
        }

        // Every flag the front door checks. Used after the real unlocking, so nothing can be left over.
        private void ForceFrontDoor()
        {
            var e = Exit();
            if (e == null) return;
            e.lampa1ok = e.lampa2ok = e.planka1Bort = e.planka2Bort = e.hangLockBort = e.DpadlockBort = true;
            e.batteryLockOk = e.extremeLockOk = e.extraLockOK = e.extraLockPlaced = true;
        }

        // ------------------------------------------------------------ instant
        public void FinishNow()
        {
            if (!InGame) { menu.Toast("Start a run first"); return; }
            if (!PlayerReady) { menu.Toast("Wake up or come out of hiding first"); return; }
            if (Access.EndingPlaying()) return;
            Notes.Add("auto: finish now");
            SetOpen(false); StopRoutine(false); autoDone = true;
            ForceFrontDoor();
            if (Access.Call("MiSideGoodEnding", "BeginFrontDoorEnding", Exit()) && Access.EndingPlaying()) return;
            var e = Exit();
            if (e != null) e.StartCoroutine(e.openExitdoor());
        }

        // ------------------------------------------------------------ unlock everything
        public void UnlockAll()
        {
            if (!CanSpawn() || inv == null || pick == null) { return; }
            if (Cheats.AutoRunning) { menu.Toast("Auto finish is already on it"); return; }
            Notes.Add("unlock everything");
            menu.Toast("Unlocking everything...", 4f);
            Begin(Unlocking(true), false);
        }

        public void UnlockFront()
        {
            if (!CanSpawn() || inv == null || pick == null) { return; }
            if (Cheats.AutoRunning) { menu.Toast("Auto finish is already on it"); return; }
            Notes.Add("unlock front door");
            menu.Toast("Unlocking the front door...", 4f);
            Begin(Unlocking(false), false);
        }

        private IEnumerator<float> Unlocking(bool all)
        {
            MapHands();
            foreach (var j in Jobs)
                foreach (var t in j.Targets)
                {
                    if (!all && !t.Front) continue;
                    if (t.Tag == "dpadlock") { var e = Exit(); if (e != null && !e.DpadlockBort) { OpenPadlock(); yield return 0.1f; } continue; }
                    for (int n = 0; n < t.Times; n++)
                        foreach (var go in Tagged(t.Tag))
                        {
                            if (go == null || !PressWith(j.Key, go)) continue;
                            yield return 0.08f;
                        }
                }
            if (all)
            {
                foreach (var x in ExtraLocks)
                    foreach (var go in Tagged(x[1]))
                    {
                        if (go == null || (x[2] != null && go.name != x[2]) || !PressWith(x[0], go)) continue;
                        yield return 0.08f;
                    }
                RemoteDoor();
                BasementDoors();
                // doors that are only locked by their tag
                Retag("innerdoorLocked", "innerdoorClosed"); Retag("steeldoorLocked", "innerdoorClosed");
                Retag("smalldoorLocked", "smalldoorClosed"); Retag("bakluckaLocked", "bakluckaClosed");
                foreach (var d in UnityEngine.Object.FindObjectsOfType<openDoors>()) if (d != null) d.garageportLock = true;
                yield return 0.1f;
            }
            ForceFrontDoor();
            if (!PlayerReady) yield break;
            int key = ItemIndex("exitKey");
            if (!Has(key)) GiveItem(key);
            menu.Toast(all ? "Everything's unlocked. The master key is in your hand" : "Front door's unlocked. The master key is in your hand", 5f);
        }

        private static void Retag(string from, string to) { foreach (var g in Tagged(from)) try { g.tag = to; } catch { } }

        private void RemoteDoor()
        {
            foreach (var o in Resources.FindObjectsOfTypeAll(Il2CppInterop.Runtime.Il2CppType.Of<UseRemote>()))
            {
                var r = o != null ? o.TryCast<UseRemote>() : null;
                if (r == null || r.gameObject.scene.handle != sceneHandle || r.doorUnlocked) continue;
                r.doorUnlocked = true;
                On(r.doorLockOpen); Off(r.doorLockClosed); Off(r.doorLockCollider); On(r.lockSound);
                if (r.lamp != null) r.lamp.material.color = Color.green;
            }
        }

        // The basement safe and the chained cage belong to HauOwO's mod, so ask it to open them.
        private void BasementDoors()
        {
            const string T = "MiSideEnvironment";
            OpenBasement(T, "crazySafeDoorIndex", "crazySafeUnlocked", false, "brunnsvev");
            OpenBasement(T, "crazyCageDoorIndex", "crazyCageChained", true, "chainCutter");
        }
        private void OpenBasement(string type, string index, string flag, bool lockedWhen, string key)
        {
            object at = Access.Get(type, index), f = Access.Get(type, flag);
            if (!(at is int) || (int)at < 0 || !(f is bool) || (bool)f != lockedWhen) return;
            int i = ItemIndex(key); var have = i >= 0 ? hands[i].Have : null;
            if (have == null) return;
            bool had = (bool)have.GetValue(inv);
            have.SetValue(inv, true);
            try { Access.Call(type, "ToggleCrazyBasementDoor", at); } finally { have.SetValue(inv, had); }
            if (had) SetHand(i, true);
        }

        // ------------------------------------------------------------ all doors at once
        private static readonly string[][] DoorClips =
        {
            new[] { "innerdoor", "Innerdoor", "BackDoor" }, new[] { "smalldoor", "SmallDoor", null }, new[] { "vitrindoorR", "VitrindoorHall", null },
            new[] { "vitrindoorL", "VitrindoorHallL", null }, new[] { "vitrindoorVRL", "VitrindoorVRL", null }, new[] { "vitrindoorVRR", "VitrindoorVRR", null },
            new[] { "kyl", "Kyl", null }, new[] { "kitchenDoor1", "KitchenDoor1", null }, new[] { "kitchenDoor2", "KitchenDoor2", null },
            new[] { "loda1", "Loda1", null }, new[] { "loda2", "Loda2", null }, new[] { "garde1", "Garde1", null }
        };
        private readonly Queue<KeyValuePair<Animation, string>> doorQueue = new Queue<KeyValuePair<Animation, string>>();

        public void Doors(bool open)
        {
            if (!InGame) { menu.Toast("Start a run first"); return; }
            doorQueue.Clear();
            foreach (var d in DoorClips)
                foreach (var g in Tagged(d[0] + (open ? "Closed" : "Open")))
                {
                    var a = g.GetComponent<Animation>();
                    if (a == null) continue;
                    string end = open ? "Open" : "Close", clip = d[1] + end;
                    if (a.GetClip(clip) == null) { if (d[2] == null) continue; clip = d[2] + end; if (a.GetClip(clip) == null) continue; }
                    doorQueue.Enqueue(new KeyValuePair<Animation, string>(a, clip));
                }
            Notes.Add((open ? "open doors " : "close doors ") + doorQueue.Count);
            menu.Toast(doorQueue.Count == 0 ? (open ? "Nothing left to open" : "Nothing left to close") : (open ? "Opening " : "Closing ") + doorQueue.Count + " doors and drawers");
        }

        private void TickDoors()
        {
            if (doorQueue.Count == 0 || Time.timeScale <= 0.01f || Time.frameCount % 3 != 0) return;
            var d = doorQueue.Dequeue();
            if (d.Key != null) d.Key.Play(d.Value);
        }

        // ------------------------------------------------------------ speedrun timer
        public void ResetTimer()
        {
            if (!Access.Set("SpeedrunUtilities", "gameTimer", 0f)) { menu.Toast("Can't find the timer"); return; }
            Access.Set("SpeedrunUtilities", "timerStopped", false);
            menu.Toast("Timer's back to zero");
        }

        // ------------------------------------------------------------ long reach
        private static GameObject farHand; private static GameObject realHand;
        internal static void ReachOn(GameObject ray, LayerMask mask, Action<GameObject> set)
        {
            realHand = null;
            if (!Cheats.Reach || ray == null || Cheats.AutoRunning || Direct) return;
            var t = ray.transform; RaycastHit hit;
            if (!Physics.Raycast(t.position, t.forward, out hit, 45f, mask.value) || hit.distance < 4.5f) return;
            if (farHand == null) farHand = new GameObject("CitlaliMenu_FarHand");
            farHand.transform.position = hit.point - t.forward * 1f;
            farHand.transform.rotation = t.rotation;
            realHand = ray; set(farHand);
        }
        internal static void ReachOff(Action<GameObject> set) { if (realHand != null) { set(realHand); realHand = null; } }

        // ------------------------------------------------------------ small extras
        private float nextKeepOut;
        private void TickKeepOut()
        {
            if (!Cheats.KeepOut || !PlayerReady || Time.time < nextKeepOut) return;
            nextKeepOut = Time.time + 1.5f;
            if (ai == null || !ai.gameObject.activeInHierarchy || ai.ragdollSpawn || PlayerPrefs.GetInt("DiffData", 0) == 4) return;
            Cheats.Freeze = false; ai.hitByGun = true; knockCheck = Time.time + 0.3f;
        }

        private static bool gravityRead; private static Vector3 gravityBase; private bool gravitySet, muted; private float volumeWas = 1f;
        private void TickMisc()
        {
            if (!gravityRead) { gravityRead = true; gravityBase = Physics.gravity; }
            bool custom = Mathf.Abs(Cheats.Gravity - 1f) > 0.04f;
            if (custom) { Physics.gravity = gravityBase * Cheats.Gravity; gravitySet = true; }
            else if (gravitySet) { Physics.gravity = gravityBase; gravitySet = false; }
        }

        private void TickMute()
        {
            if (Cheats.Mute) { if (!muted) { volumeWas = AudioListener.volume; muted = true; } AudioListener.volume = 0f; }
            else if (muted) { AudioListener.volume = volumeWas; muted = false; }
        }

        public void Toss()
        {
            if (!InGame) { menu.Toast("Start a run first"); return; }
            int n = 0;
            foreach (var b in UnityEngine.Object.FindObjectsOfType<Rigidbody>())
            {
                if (b == null || b.isKinematic || (fps != null && b.transform.root == fps.transform.root)) continue;
                b.WakeUp();
                b.AddForce(new Vector3(UnityEngine.Random.Range(-3f, 3f), UnityEngine.Random.Range(5f, 9f), UnityEngine.Random.Range(-3f, 3f)), ForceMode.VelocityChange);
                b.AddTorque(new Vector3(UnityEngine.Random.Range(-6f, 6f), UnityEngine.Random.Range(-6f, 6f), UnityEngine.Random.Range(-6f, 6f)), ForceMode.VelocityChange);
                n++;
            }
            menu.Toast(n == 0 ? "Nothing loose to throw" : "Wheee! Threw " + n + " things");
        }

        // locks still on the front door, for the ESP
        private readonly List<KeyValuePair<string, Transform>> locks = new List<KeyValuePair<string, Transform>>(); private float nextLocks;
        private void FindLocks()
        {
            if (Time.unscaledTime < nextLocks) return;
            nextLocks = Time.unscaledTime + 1f; locks.Clear();
            foreach (var j in Jobs)
                foreach (var t in j.Targets)
                {
                    var e = Exit();
                    if (t.Done != null && e != null && t.Done(e)) continue;
                    foreach (var g in Tagged(t.Tag)) locks.Add(new KeyValuePair<string, Transform>(Nice(j.Key) + " > " + t.Label, g.transform));
                }
        }

        private Vector3 lastSpot; private float moveSpeed, fpsNow;
        private void DrawInfo()
        {
            if (!Cheats.Info || !PlayerReady) return;
            float dt = Time.deltaTime; Vector3 p = fps.transform.position;
            if (dt > 0.0001f)
            {
                float s = (p - lastSpot).magnitude / dt;
                if (s < 200f) moveSpeed = Mathf.Lerp(moveSpeed, s, 0.15f);
                lastSpot = p;
            }
            if (Time.unscaledDeltaTime > 0.0001f) fpsNow = Mathf.Lerp(fpsNow, 1f / Time.unscaledDeltaTime, 0.08f);
            Menu.DrawInfo(gfx, "X " + p.x.ToString("0.0") + "   Y " + p.y.ToString("0.0") + "   Z " + p.z.ToString("0.0"),
                "Speed " + moveSpeed.ToString("0.0") + "   Day " + (starter != null ? starter.daysCounter.ToString("0") : "?") + "   " + fpsNow.ToString("0") + " fps");
        }
    }

    // More doors into HauOwO's mod. Everything in it is internal, so it goes by name and fails quietly.
    internal static partial class Access
    {
        private static readonly Dictionary<string, FieldInfo> fieldCache = new Dictionary<string, FieldInfo>();
        private static FieldInfo Field(string type, string name)
        {
            FieldInfo f; string k = type + "." + name;
            if (fieldCache.TryGetValue(k, out f)) return f;
            var t = Find(type);
            if (t == null) return null;
            return fieldCache[k] = t.GetField(name, Any);
        }
        internal static object Get(string type, string name) { try { var f = Field(type, name); return f != null ? f.GetValue(null) : null; } catch { return null; } }
        internal static bool Set(string type, string name, object v)
        {
            try { var f = Field(type, name); if (f == null) return false; f.SetValue(null, v); return true; } catch { return false; }
        }
        internal static bool Call(string type, string name, params object[] args)
        {
            try { var m = Find(type)?.GetMethod(name, Any); if (m == null) return false; m.Invoke(null, args); return true; }
            catch (Exception e) { Notes.Add("call " + type + "." + name + " failed: " + (e.InnerException ?? e).Message); return false; }
        }
        private static PropertyInfo ending, ready;
        internal static bool EndingPlaying()
        {
            try { if (ending == null) ending = Find("MiSideGoodEnding")?.GetProperty("IsActive", Any); return ending != null && (bool)ending.GetValue(null); } catch { return false; }
        }
        internal static bool HouseReady()
        {
            try { if (ready == null) ready = Find("MiSideEnvironment")?.GetProperty("IsPresetsReady", Any); return ready == null || (bool)ready.GetValue(null); } catch { return true; }
        }
    }
}
