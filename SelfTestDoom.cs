using System.Collections;
using System.Linq;
using DoomLoader.Doom;
using DoomLoader.Game;
using DoomLoader.Unity;
using TubeKit;
using UnityEngine;

namespace DoomLoader
{
    /// <summary>Desktop self-test (Debug builds only): tubekit.py test --mod DoomTubed.dll --config a cfg naming a WAD.</summary>
    public partial class Plugin
    {
        private void AddSelfTests()
        {
            _mod.SelfTest.Suite("main", MainTest, new SelfTestOptions { TimeLimitSeconds = 900 });
            _mod.SelfTest.Suite("shotguns", ShotgunTest, new SelfTestOptions { TimeLimitSeconds = 150 });
            _mod.SelfTest.Suite("keepguns", KeepGunsTest, new SelfTestOptions { TimeLimitSeconds = 120 });
            _mod.SelfTest.Suite("keys", KeysTest, new SelfTestOptions { TimeLimitSeconds = 60 });
            _mod.SelfTest.Suite("slots", SlotsTest, new SelfTestOptions { TimeLimitSeconds = 120 });
        }

        /// <summary>The desktop keys: only F5 works without a map, and F8 is left to other mods.</summary>
        private IEnumerator KeysTest(SelfTestRun run)
        {
            run.Stage("keys", 50);
            System.Func<UnityEngine.InputSystem.Key, IEnumerator> press = k => Press(run, k);
            yield return press(UnityEngine.InputSystem.Key.F6);
            yield return press(UnityEngine.InputSystem.Key.F7);
            run.Check("F6 and F7 do nothing without a map", _level == null);
            yield return press(UnityEngine.InputSystem.Key.F5);
            if (!run.Check("F5 loads the map", _level != null)) yield break;
            string first = _mapName.Value;
            var start = Rig.Feet;
            foreach (var k in new[] { UnityEngine.InputSystem.Key.F8, UnityEngine.InputSystem.Key.F10 })
            {
                Rig.Teleport(start + Vector3.up * 0.1f + _level.transform.forward * 1.5f, Vector3.forward);
                yield return run.WaitGame(0.2f);
                float away = Vector3.Distance(Rig.Feet, start);
                yield return press(k);
                float now = Vector3.Distance(Rig.Feet, start);
                bool back = k == UnityEngine.InputSystem.Key.F10;
                run.Check(k + (back ? " goes back to the start" : " does nothing"), away > 1f && (back ? now < 0.5f : now > 1f), away.ToString("F2") + " m, then " + now.ToString("F2") + " m");
            }
            yield return press(UnityEngine.InputSystem.Key.F6);
            run.Check("F6 goes to the next map", _level != null && _mapName.Value != first, first + " -> " + _mapName.Value);
            yield return press(UnityEngine.InputSystem.Key.F9);
            run.Check("F9 takes the map away", _level == null);
            run.Check("the thumbstick shortcut is off unless chosen", !(bool)_stickShortcut.DefaultValue);
        }

        private static IEnumerator Press(SelfTestRun run, UnityEngine.InputSystem.Key key)
        {
            var kb = UnityEngine.InputSystem.Keyboard.current ?? UnityEngine.InputSystem.InputSystem.AddDevice<UnityEngine.InputSystem.Keyboard>();
            UnityEngine.InputSystem.InputSystem.QueueStateEvent(kb, new UnityEngine.InputSystem.LowLevel.KeyboardState(key));
            yield return null; yield return null;
            UnityEngine.InputSystem.InputSystem.QueueStateEvent(kb, new UnityEngine.InputSystem.LowLevel.KeyboardState());
            yield return run.WaitGame(0.5f);
        }

        /// <summary>Guns in the hands and on the body, with and without a magazine in, come along to the next map; loose ones go.</summary>
        private IEnumerator KeepGunsTest(SelfTestRun run)
        {
            run.Stage("keeping guns", 110);
            _longSlotCount.Value = LongGunSlots.Max;
            LoadMap("E1M1");
            yield return run.WaitGame(1.5f);
            var player = Rig.Player;
            var arms = run.Arms;
            var spawned = (System.Collections.Generic.List<GameObject>)HarmonyLib.AccessTools.Field(typeof(Weapons), "_spawned").GetValue(_weapons);
            // where, gun, with a magazine
            var plan = new[] { "left hand|G17Gen3|1", "right hand|M4A1|1", "sling|AK74|1", "slot 1|SCARH|1", "slot 2|Model37_Extended|0", "floor|M4A1|1", "floor|AKM|0" };
            var guns = new GameObject[plan.Length];
            for (int i = 0; i < plan.Length; i++)
            {
                var w = plan[i].Split('|');
                GameObject gun = null, mag = null;
                var at = Rig.Feet + new Vector3(0.4f * i - 1f, 0.7f, 0.8f);
                yield return run.Spawn(w[1], at, g => gun = g);
                if (!run.Check("a " + w[1], gun != null)) yield break;
                guns[i] = gun;
                spawned.Add(gun); // as if the map had it
                if (w[2] == "1")
                {
                    arms.Steady(gun);
                    yield return run.Spawn(arms.MagazineFor(w[1]), at + Vector3.up * 0.4f, m => mag = m);
                    bool seated = false;
                    yield return arms.Insert(gun, mag, ok => seated = ok);
                    run.Check("magazine in the " + w[1], seated);
                    spawned.Add(mag);
                }
                var root = gun.GetComponentInChildren<Footlong.Interactable>().Root;
                if (root == null) root = gun.GetComponentInChildren<Footlong.Interactable>();
                var st = root.GetComponent<Footlong.Storable>();
                if (w[0].EndsWith("hand"))
                {
                    var hand = w[0][0] == 'l' ? player.LeftInteractionHand : player.RightInteractionHand;
                    for (var t = hand.velocityEstimator.transform; t != null; t = t.parent) t.gameObject.SetActive(true); // off without a headset
                    hand.velocityEstimator.enabled = true;
                    yield return run.WaitGame(0.1f);
                }
                else if (w[0] == "sling") player.pockets.rifleSling.Store(st, false, false, true);
                else if (w[0].StartsWith("slot")) _longSlots.Slots[w[0][5] - '1'].Store(st, false, false, true);
                yield return run.WaitGame(0.2f);
                run.Log(plan[i] + ": root " + root.name + (root.gameObject == gun ? " (the gun)" : " (joined)") + ", held " + root.IsBeingHeldCompound + ", stored " + st.IsInStorage);
            }
            foreach (string next in new[] { "E1M2", "E1M3" })
            {
                for (int i = 0; i < 2; i++) // without a headset the hands let go in the next frame: grab, then change the map at once
                {
                    var it = guns[i] != null ? guns[i].GetComponentInChildren<Footlong.Interactable>().Root : null;
                    if (!run.Check(next + ": still there to hold: " + plan[i], it != null)) yield break;
                    (i == 0 ? player.LeftInteractionHand : player.RightInteractionHand).ForceGrab(it, it.GetComponent<Footlong.Storable>().GetPreferredGrabPoint());
                    run.Check("held: " + plan[i], it.IsBeingHeld, it.name);
                    if (!spawned.Contains(guns[i])) spawned.Add(guns[i]);
                }
                foreach (var g in guns) if (g != null && !spawned.Contains(g)) spawned.Add(g); // kept ones are no longer the map's
                LoadMap(next);
                yield return run.WaitGame(1f);
                for (int i = 0; i < plan.Length; i++)
                {
                    bool floor = plan[i].StartsWith("floor");
                    run.Check(next + ": " + plan[i] + (floor ? " is cleared" : " came along"), (guns[i] != null) != floor);
                }
            }
            RemoveLevel();
        }

        /// <summary>Doom's damage from both shotguns: the odds, then real shells at 1.5 m with and without the instant hit.</summary>
        private IEnumerator ShotgunTest(SelfTestRun run)
        {
            run.Stage("shotguns", 140);
            LoadMap("E1M1");
            yield return run.WaitGame(1.5f);
            var blast = HarmonyLib.AccessTools.Method(typeof(ShotCheck), "ShotgunDamage");
            foreach (bool super in new[] { false, true })
            {
                float sum = 0f;
                for (int i = 0; i < 2000; i++) sum += (int)blast.Invoke(null, new object[] { 20f, 56f, 0.5f, super });
                run.Check((super ? "super shotgun, one barrel" : "shotgun") + ": average damage", Mathf.Abs(sum / 2000f - (super ? 100f : 70f)) < 3f, (sum / 2000f).ToString("0.0"));
            }
            var health = HarmonyLib.AccessTools.Field(typeof(ClassicMonster), "_health");
            var monsters = _level.GetComponentsInChildren<ClassicMonster>();
            var target = monsters.First(m => m.Def.Sprite == "TROO");
            foreach (var m in monsters) m.enabled = false;
            var agent = target.GetComponent<UnityEngine.AI.NavMeshAgent>();
            if (agent != null) agent.enabled = false;
            var head = Rig.Head;
            var ahead = Vector3.ProjectOnPlane(head.forward, Vector3.up).normalized;
            var spot = head.position + ahead * 0.6f + Vector3.up * 0.3f;
            var arms = run.Arms;
            foreach (string id in new[] { "CoachGun12g", "Model37_Extended" })
            {
                bool coach = id == "CoachGun12g";
                string round = arms.RoundFor(id);
                foreach (bool instant in new[] { true, false })
                {
                    GameObject gun = null;
                    yield return run.Spawn(id, spot, g => gun = g);
                    if (!run.Check("a " + id, gun != null)) yield break;
                    gun.transform.rotation = Quaternion.LookRotation(ahead, Vector3.up);
                    arms.Steady(gun);
                    ShotCheck.Instance.Enabled = instant;
                    if (coach) yield return arms.OpenAction(gun);
                    int loaded = 0;
                    yield return arms.LoadRounds(gun, round, 2, n => loaded = n);
                    if (coach) yield return arms.CloseAction(gun);
                    else { yield return arms.OpenAction(gun); yield return arms.CloseAction(gun); }
                    yield return arms.Selector(gun, SelfTestFireMode.Semi); // safety off
                    if (coach) yield return arms.Cock(gun);
                    var muzzle = gun.GetComponentInChildren<Footlong.FirearmBase>().GetBarrels()[0].MuzzleTransform;
                    target.transform.position += muzzle.position + muzzle.forward * 1.5f - target.Center;
                    Physics.SyncTransforms();
                    yield return run.WaitGame(0.6f);
                    health.SetValue(target, 100000);
                    ClassicMonster.HitsToLog = 40;
                    ShotReport shots = null;
                    yield return arms.Fire(gun, coach ? 2 : 1, x => shots = x);
                    yield return run.WaitGame(0.5f);
                    int dealt = 100000 - (int)health.GetValue(target);
                    float each = shots.ShotsFired > 0 ? dealt / (float)shots.ShotsFired : 0f;
                    run.Check(id + (instant ? ", instant hit" : ", the game's pellets") + ": Doom's damage per shell", shots.ShotsFired > 0 && each >= (coach ? 60f : 35f) && each <= (coach ? 145f : 105f), dealt + " from " + shots.ShotsFired + " shells (" + loaded + " loaded, " + shots + ")");
                    Destroy(gun);
                    yield return run.WaitGame(0.3f);
                }
            }
            ShotCheck.Instance.Enabled = true;
            RemoveLevel();
        }

        private static Footlong.IStorage StorageAt(Footlong.Storable item, Vector3 at)
        {
            item.transform.position = at;
            Physics.SyncTransforms();
            Footlong.IStorage hit, wrong;
            Footlong.IStorage.CheckForHoveringOverStorage(at, item, 1 << 7, new Collider[64], true, out hit, out wrong);
            return hit;
        }

        /// <summary>The extra long gun slots and the ammo box, with a map in the Hub (shorter than the whole way round).</summary>
        private IEnumerator SlotsTest(SelfTestRun run)
        {
            run.Stage("long gun slots", 100);
            var player = Rig.Player;
            var sling = player.pockets.rifleSling;
            var sizes = Footlong.Content.ContentLoadManager.GetAssetsOfType<Footlong.Content.ItemDef>().Where(d => d != null && d.HasProperty<Footlong.Content.ItemFirearmDef>() && d.HasProperty<Footlong.Content.ItemStorableDef>())
                .GroupBy(d => d.GetProperty<Footlong.Content.ItemStorableDef>().PocketSize);
            foreach (var g in sizes) run.Log("firearms of pocket size " + g.Key + ": " + string.Join(", ", g.Select(d => d.name).ToArray()));
            var gunFor = HarmonyLib.AccessTools.Method(typeof(Weapons), "GunFor");
            _randomGuns.Value = false;
            run.Check("settings hold the default guns", _gunIds[2001].Value == "Model37_Extended" && _gunIds[2002].Value == "M4A1" && _gunIds[2004].Value == "SCARH" && _gunIds[82].Value == "CoachGun12g", _gunIds[2001].Value + " / " + _gunIds[2002].Value);
            LoadMap("E1M2"); // has a shotgun and a chaingun
            yield return run.WaitGame(1f);
            var picked = new[] { 0, 2001, 2002, 2004, 82 }.Select(n => (Footlong.Content.ItemDef)gunFor.Invoke(_weapons, new object[] { n })).ToArray();
            run.Check("default pistol, shotgun, chaingun and plasma rifle", picked[0].name == "G17Gen3" && picked[1].name == "Model37_Extended" && picked[2].name == "M4A1" && picked[3].name == "SCARH" && picked[4].name == "CoachGun12g", string.Join(", ", picked.Select(d => d.name).ToArray()));
            run.Check("their ammo", _weapons.AmmoTypeOf(picked[1]) == DoomAmmo.Shells && _weapons.AmmoTypeOf(picked[2]) == DoomAmmo.Bullets && _weapons.AmmoTypeOf(picked[3]) == DoomAmmo.Cells, _weapons.AmmoTypeOf(picked[1]) + ", " + _weapons.AmmoTypeOf(picked[2]));
            _weapons.Overrides.Remove(2004); // a random one
            bool clash = false;
            for (int i = 0; i < 40; i++) { _weapons.NewGame(); clash |= gunFor.Invoke(_weapons, new object[] { 2004 }) == (object)picked[2]; }
            run.Check("a random plasma rifle is never the chaingun's M4", !clash);
            _weapons.NewGame();
            RemoveLevel();
            yield return run.WaitGame(0.3f);
            run.Check("only the sling without a Doom map", _longSlots.Slots.Count == 0 && player.pockets.AllPockets().Count() == 1);
            _longSlotCount.Value = LongGunSlots.Max;
            LoadMap("E1M1");
            yield return run.WaitGame(1f);
            var slots = _longSlots.Slots.ToArray();
            run.Check("four more slots with one", slots.Length == LongGunSlots.Max && player.pockets.AllPockets().Count() == 1 + LongGunSlots.Max, slots.Length + " slots");
            foreach (var p in slots) run.Log(p.name + " at " + p.transform.localPosition.ToString("F2") + " box " + p.GetComponent<BoxCollider>().size);

            var guns = new Footlong.Storable[5];
            var ids = new[] { "Model37", "AK74", "M4A1", "SCARL", "AKM" };
            for (int i = 0; i < ids.Length; i++)
            {
                GameObject go = null;
                yield return run.Spawn(ids[i], Rig.Head.position + Vector3.up * (1f + i * 0.3f), g => go = g);
                if (!run.Check("a " + ids[i], go != null)) yield break;
                guns[i] = go.GetComponentInChildren<Footlong.Storable>();
                foreach (var rb in go.GetComponentsInChildren<Rigidbody>()) rb.isKinematic = true;
            }
            GameObject pistol = null;
            yield return run.Spawn("G17Gen3", Rig.Head.position + Vector3.up * 0.8f, g => pistol = g);
            foreach (var rb in pistol.GetComponentsInChildren<Rigidbody>()) rb.isKinematic = true;
            var small = pistol.GetComponentInChildren<Footlong.Storable>();
            for (int i = 0; i < slots.Length; i++)
            {
                run.Check(slots[i].name + " takes no pistol", StorageAt(small, slots[i].transform.position) != (Footlong.IStorage)slots[i], "pistol size " + small.GetPocketSize());
                small.transform.position = Rig.Head.position + Vector3.up * 0.8f;
                var hit = StorageAt(guns[i], slots[i].transform.position);
                run.Check("a " + ids[i] + " let go there goes into " + slots[i].name, hit == (Footlong.IStorage)slots[i], hit != null ? ((Component)hit).name : "nothing");
                guns[i].transform.rotation = Quaternion.LookRotation(player.Torso.forward, Vector3.up) * Quaternion.Euler(i * 70f, i * 100f, 0f); // let go any way round
                slots[i].Store(guns[i], false, false, true);
                run.Check(slots[i].name + " holds it", slots[i].Occupied && slots[i].GetMainStored() == guns[i], "weight " + slots[i].StoredMassGrams + " g");
            }
            var back = StorageAt(guns[4], sling.transform.position);
            run.Check("the shoulder is still the sling", back == (Footlong.IStorage)sling, back != null ? ((Component)back).name : "nothing");
            sling.Store(guns[4], false, false, true);
            run.Check("the game saves all five", player.SavePockets().Count(p => p != null && p.state != null && p.state.contents != null) == 5);
            yield return run.WaitGame(0.5f);
            var head = Rig.Head;
            player.Torso.parent.localPosition += Vector3.up * 1.4f; // the desktop's head is 0.2 m off the floor: stand up
            yield return run.WaitGame(0.7f);
            foreach (var p in slots.Concat(new[] { sling }))
                run.Log(p.name + " draws: " + string.Join("; ", p.GetComponentsInChildren<Renderer>(true).Take(4).Select(r => r.name + " active " + r.gameObject.activeInHierarchy + " enabled " + r.enabled + " layer " + r.gameObject.layer + " size " + r.bounds.size.ToString("F2") + " at " + (r.bounds.center - head.position).ToString("F2")).ToArray()) + " (" + p.GetComponentsInChildren<Renderer>(true).Length + ")");
            var ahead = Vector3.ProjectOnPlane(player.Torso.forward, Vector3.up).normalized;
            run.Log("head camera mask " + Camera.main.cullingMask.ToString("x") + ", showContents " + HarmonyLib.AccessTools.Field(typeof(Footlong.Pocket), "showContents").GetValue(sling));
            run.Log("ammo box " + (head.position.y - GameObject.Find("DoomAmmoBox")?.transform.position.y) + " m under the head");
            yield return run.Picture("slots", head.position + ahead * 1.6f + Vector3.down * 0.3f, head.position + Vector3.down * 0.45f);
            foreach (var sl in slots) for (int j = 0; j < slots.Length; j++) if (sl != slots[j]) run.Check(sl.name + " and " + slots[j].name + " apart", !sl.GetComponent<Collider>().bounds.Intersects(slots[j].GetComponent<Collider>().bounds));
            run.Check("stored guns are drawn", slots.All(p => p.GetComponentsInChildren<Renderer>().Any(r => r.bounds.size.magnitude > 0.3f)));
            yield return run.Picture("side", head.position + Vector3.Cross(Vector3.up, ahead) * 1.6f + Vector3.down * 0.4f, head.position + Vector3.down * 0.5f);
            var map = _level.GetComponentsInChildren<MeshRenderer>().Where(r => r.enabled).ToArray();
            foreach (var r in map) r.enabled = false;
            yield return run.Picture("look_down", head.position, head.position + ahead * 0.45f + Vector3.down * 0.55f, 90);

            foreach (var r in map) if (r != null) r.enabled = true;

            slots[1].Remove(guns[1]);
            run.Check("a gun comes out again", !slots[1].Occupied && guns[1].gameObject.activeInHierarchy);
            _longSlotCount.Value = 2;
            yield return run.WaitGame(0.3f);
            run.Check("the setting takes slots away and drops their guns", _longSlots.Slots.Count == 2 && guns[2] != null && guns[2].gameObject.activeInHierarchy && guns[3].gameObject.activeInHierarchy, _longSlots.Slots.Count + " left");
            RemoveLevel();
            yield return run.WaitGame(0.3f);
            run.Check("gone with the map, guns dropped", _longSlots.Slots.Count == 0 && player.pockets.AllPockets().Count() == 1 && guns[0].gameObject.activeInHierarchy);
            run.Check("the sling keeps its gun", sling.GetMainStored() == guns[4]);
        }

        private IEnumerator MainTest(SelfTestRun run)
        {
            run.Stage("the Hub", 120);
            foreach (var f in new[] { TubeFeatures.Levels, TubeFeatures.Settings, TubeFeatures.WristMenu })
                run.Check("TubeKit: " + f.Name, f.IsAvailable, f.Reason);
            run.Check("the Hub lists the Doom level", _doomLevel.Status.IsAvailable, _doomLevel.Status.ToString());
            run.Check("the tile has the WAD's picture", _doomLevel.Definition.Thumbnail != null, _doomLevel.Definition.GridDescription);

            run.Check("the Facility panel lists Doom", OnFacilityPanel, _facility + "; " + _campaign?.Status + " " + string.Join(" ", _campaign?.Messages ?? new string[0]));
            var rows = FindObjectsByType<Footlong.CampaignItem>(FindObjectsInactive.Include, FindObjectsSortMode.None);
            run.Log("Facility rows: " + rows.Length);
            var tiles = FindObjectsByType<Footlong.SandboxGridItem>(FindObjectsInactive.Include, FindObjectsSortMode.None)
                .Where(t => t.GetComponentsInChildren<TMPro.TMP_Text>(true).Any(x => x.text == "Doom")).ToArray();
            run.Check("the sandbox panel doesn't list it too", tiles.All(t => !t.gameObject.activeSelf), tiles.Length + " tiles made");

            run.Stage("the settings page", 120);
            yield return run.OpenSettings(_page);
            var map = _page.Rows.First(r => r.Label == "Map");
            var maps = MapList();
            string was = _mapName.Value;
            _mapName.Value = maps[1];
            yield return null; yield return null;
            run.Check("the map row shows the chosen map", run.SettingShown(map) == maps[1], run.SettingShown(map));
            _mapName.Value = was;
            var skill = _page.Rows.First(r => r.Label == "Skill");
            int skillWas = _skill.Value;
            run.Check("Skill writes the setting", run.SetSetting(skill, "Nightmare") && _skill.Value == 5, "skill " + _skill.Value);
            _skill.Value = skillWas;
            foreach (var r in _page.Rows) run.Log(r.Label + " = " + (r.Entry != null ? run.SettingShown(r) : r.Kind.ToString()));

            run.Stage("the Doom level", 300);
            // the way the player goes: Doom's row on the Facility panel's campaign screen, then the lever
            var panels = FindObjectsByType<Footlong.FacilityPanel>(FindObjectsInactive.Include, FindObjectsSortMode.None);
            foreach (var x in panels)
            {
                string path = "";
                for (var t = x.transform; t != null; t = t.parent) path = t.name + (t.gameObject.activeSelf ? "" : " (off)") + "/" + path;
                run.Log("Facility panel: " + path);
            }
            var panel = panels.OrderByDescending(x => x.isActiveAndEnabled).FirstOrDefault();
            if (!run.Check("the Hub has a Facility panel", panel != null)) yield break;
            for (var t = panel.transform; t != null; t = t.parent) t.gameObject.SetActive(true);
            yield return run.WaitGame(1f);
            panel.GoToCampaignScreen();
            yield return run.WaitGame(1f);
            var row = panel.GetComponentsInChildren<Footlong.CampaignItem>(true).FirstOrDefault(x => x.GetComponentsInChildren<TMPro.TMP_Text>(true).Any(t => t.text == "Doom"));
            if (!run.Check("Doom has a row on the campaign screen", row != null)) yield break;
            row.OnClick();
            yield return run.WaitGame(1f);
            var pt = row.transform;
            foreach (var g in panel.GetComponentsInParent<CanvasGroup>(true)) g.alpha = 1f; // the Hub fades it in as you come near
            foreach (var t in panel.GetComponentsInChildren<Footlong.LoadoutGridItem>(true)) run.Log("loadout " + string.Join("|", t.GetComponentsInChildren<TMPro.TMP_Text>(true).Select(x => x.text).ToArray()));
            yield return run.Picture("facility", pt.position - pt.forward * 1.2f, pt.position);
            run.Check("the lever is out", panel.GetComponentInChildren<Footlong.FacilityCampaignScreen>(true).ReadyToGrind());
            panel.GoToFacility();
            float until = Time.realtimeSinceStartup + 120f;
            while (!_doomLevel.IsBuilt && _doomLevel.FailReason == null && Time.realtimeSinceStartup < until) yield return null;
            yield return run.WaitSettled();
            run.Check("no Facility run was started", Footlong.Facility.Run == null, "run " + (Footlong.Facility.Run != null));
            run.Check("the level was built", _doomLevel.IsBuilt && _level != null, _doomLevel.FailReason);
            if (_level == null) yield break;
            yield return run.WaitGame(3f);
            var p = _geo.PlayerStart;
            var start = _level.transform.TransformPoint(new Vector3(p.X, p.Y, p.Z));
            run.Check("the player stands at the Doom start", Vector3.Distance(Rig.Feet, start) < 1f, "feet " + Rig.Feet + ", start " + start);
            var head = Rig.Head;
            yield return run.Picture("start", head.position, head.position + head.forward);
            run.Check("the picture is not black", run.LastPictureBrightness > 10f, "brightness " + run.LastPictureBrightness);

            var monsters = FindObjectsByType<ClassicMonster>(FindObjectsSortMode.None);
            run.Check("monsters are up", monsters.Length > 0, monsters.Length + " monsters");
            var box = BulletArea.Current;
            run.Check("the bullet box holds the level", box.HasValue && box.Value.Contains(start), box.HasValue ? box.Value.ToString() : "none");

            run.Stage("the wrist menu", 90);
            // This RETUBED can't hold the wrist menu open on the desktop, so only the buttons' states and actions are checked.
            foreach (var x in _mod.WristMenu.Buttons) run.Check("wrist button " + x.Definition.Name, x.Status.IsAvailable == x.Definition.AvailableWhen(), x.Status + ", when " + x.Definition.AvailableWhen());
            float speed = _moveSpeed.Value;
            CycleSpeed();
            run.Check("Doom Speed changes the speed", !Mathf.Approximately(speed, _moveSpeed.Value), speed + " -> " + _moveSpeed.Value);
            _moveSpeed.Value = speed;

            // The game's own bullets, without the mod's hitscan, against a monster held still in front of the start.
            run.Stage("shooting", 180);
            ShotCheck.Instance.Enabled = false;
            var arms = run.Arms;
            GameObject gun = null, mag = null;
            string magId = arms.MagazineFor("G17Gen3"), roundId = arms.RoundFor("G17Gen3");
            var ahead = Vector3.ProjectOnPlane(head.forward, Vector3.up).normalized;
            var spot = head.position + ahead * 0.6f + Vector3.down * 0.3f;
            yield return run.Spawn("G17Gen3", spot, g => gun = g);
            yield return run.Spawn(magId, spot + Vector3.right * 0.25f, m => mag = m);
            if (!run.Check("a Glock and its magazine", gun != null && mag != null)) yield break;
            gun.transform.rotation = Quaternion.LookRotation(ahead, Vector3.up);
            arms.Steady(gun);
            arms.Fill(mag, roundId, 17);
            yield return arms.Insert(gun, mag);
            yield return arms.Chamber(gun);
            yield return arms.Selector(gun, SelfTestFireMode.Semi);
            var muzzle = gun.GetComponentInChildren<Footlong.FirearmBase>().GetBarrels()[0].MuzzleTransform;
            var target = monsters.Where(m => m != null && !m.IsDead).OrderByDescending(m => m.Def.Health).First();
            foreach (var m in monsters) if (m != null) m.enabled = false; // stand still
            var agent = target.GetComponent<UnityEngine.AI.NavMeshAgent>();
            if (agent != null) agent.enabled = false;
            RaycastHit wall;
            float room = Physics.Raycast(muzzle.position, muzzle.forward, out wall, 10f, 1 << LayerMask.NameToLayer("Environment")) ? wall.distance - 1f : 6f;
            target.transform.position += muzzle.position + muzzle.forward * Mathf.Min(4f, room) - target.Center;
            Physics.SyncTransforms();
            yield return run.WaitGame(0.5f);
            float before = target.LastHitTime;
            ClassicMonster.HitsToLog = 20;
            ShotReport shots = null;
            yield return arms.Fire(gun, 3, r => shots = r);
            yield return run.WaitGame(0.5f);
            run.Check("three shots fired", shots.ShotsFired == 3, shots.ToString());
            run.Check("the game's own bullets hit the monster", target == null || target.LastHitTime > before, target != null ? target.Def.Sprite + " at " + Vector3.Distance(target.Center, muzzle.position).ToString("0.0") + " m, last hit " + target.LastHitTime + " (before " + before + ")" : "gone");
            yield return run.Picture("monster", muzzle.position + Vector3.up * 0.3f - ahead * 0.5f, muzzle.position + ahead * 3f);
            foreach (var m in monsters) if (m != null) m.enabled = true;
            ShotCheck.Instance.Enabled = true;

            run.Stage("the next map", 120);
            string first = _map.Name;
            LoadMap(StepMap(1));
            yield return run.WaitGame(3f);
            p = _geo.PlayerStart;
            start = _level.transform.TransformPoint(new Vector3(p.X, p.Y, p.Z));
            run.Check("the next map is up", _map.Name != first, first + " -> " + _map.Name);
            run.Check("the player stands at its start", Vector3.Distance(Rig.Feet, start) < 1f, "feet " + Rig.Feet + ", start " + start);

            run.Stage("the black box", 60);
            RemoveLevel();
            yield return run.WaitGame(2f);
            run.Check("the player stands in the black box", _level == null && Vector3.Distance(Rig.Feet, _blackBox.Stand) < 1f, "feet " + Rig.Feet + ", box " + _blackBox.Stand);
            yield return run.Picture("box", Rig.Head.position, Rig.Head.position + _blackBox.Facing);
            yield return run.Picture("box_behind", Rig.Head.position, Rig.Head.position - _blackBox.Facing);
            LoadMap(_mapName.Value);
            yield return run.WaitGame(2f);
            run.Check("Load Map works from the box", _level != null && Rig.Feet.y > 50f, "feet " + Rig.Feet);

            run.Stage("back to the Hub", 180);
            ExitToHub();
            yield return run.WaitForHub();
            yield return run.WaitGame(2f);
            run.Check("the level is gone", _level == null && !InDoomLevel && FindObjectsByType<ClassicMonster>(FindObjectsSortMode.None).Length == 0);

            run.Stage("a map in another scene", 120);
            _mapName.Value = was;
            LoadMap(was);
            yield return run.WaitGame(3f);
            p = _geo != null ? _geo.PlayerStart : p;
            start = _level != null ? _level.transform.TransformPoint(new Vector3(p.X, p.Y, p.Z)) : Vector3.zero;
            run.Check("Load Map works in the Hub", _level != null && Vector3.Distance(Rig.Feet, start) < 1f, "feet " + Rig.Feet + ", start " + start);
            box = BulletArea.Current;
            run.Check("the bullet box holds it", box.HasValue && box.Value.Contains(start), box.HasValue ? box.Value.ToString() : "none");
            Unload();
            yield return run.WaitGame(1f);
            run.Check("Remove Level takes it away", _level == null);
        }
    }
}
