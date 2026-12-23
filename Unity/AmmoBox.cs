using System;
using System.Collections.Generic;
using BepInEx.Logging;
using DoomLoader.Doom;
using DoomLoader.Game;
using Footlong;
using Footlong.Content;
using Footlong.Serialization;
using UnityEngine;

namespace DoomLoader.Unity
{
    /// <summary>
    /// DLH3VR's ammo box (its chest pouch), ported to H3VR2. Doom's four ammo counters (<see cref="AmmoPool"/>) live in a
    /// box that floats in front of your belly, with the counts on its lid. Doom's ammo things on the map are their WAD
    /// sprites again: walk over them to fill the counters (health and armor pickups work the same way). Reach into the
    /// box and squeeze grip with an empty hand: you get a magazine for the gun in your other hand, filled from the
    /// counter (or one loose round, for guns without a detachable magazine). Let go of a magazine or round inside the
    /// box and its rounds go back on the counter.
    /// </summary>
    public sealed class AmmoBox : MonoBehaviour
    {
        public ManualLogSource Log;
        public Weapons Weapons;
        public AmmoSystem Sprites;
        public readonly AmmoPool Pool = new AmmoPool();
        /// <summary>Keys held on this level (doors and switches ask <see cref="DoorController.Player"/>, which is this).</summary>
        public readonly DoomPlayerStatus Status = new DoomPlayerStatus();
        /// <summary>Doom armor points and class (1 green: absorbs 1/3, 2 blue: 1/2).</summary>
        public static int Armor, ArmorClass;
        public static AmmoBox Current;

        private GameObject _box;
        private TextMesh _text;
        private float _flashUntil, _messageUntil;
        private string _message;
        private bool _dirty = true;

        private sealed class Pickup { public GameObject Go; public AmmoPickupDef Ammo; public ItemPickupDef Item; public KeyDef Key; public int Thing; }
        private readonly List<Pickup> _pickups = new List<Pickup>();
        private readonly HashSet<int> _taken = new HashSet<int>();
        private string _takenMap;
        private float _s = 1f / 32f;

        private readonly Interactable[] _lastHeld = new Interactable[2];
        private readonly bool[] _lastGrip = new bool[2];
        private readonly Dictionary<GameObject, DoomAmmo> _issued = new Dictionary<GameObject, DoomAmmo>();
        private readonly Dictionary<ItemDef, ItemDef> _magByGun = new Dictionary<ItemDef, ItemDef>();

        private void Awake()
        {
            Current = this;
            Hud.Shown = ShowMessage;
            DoorController.Player = Status;
            Pool.ResetToStart();
            Pool.Changed += () => _dirty = true;
        }

        /// <summary>Pistol start: 50 bullets, no backpack, no armor.</summary>
        public void NewGame() { Pool.ResetToStart(); Armor = 0; ArmorClass = 0; Array.Clear(_arms, 0, _arms.Length); _taken.Clear(); _takenMap = null; _dirty = true; }

        // ------------------------------------------------------------------ map pickups

        public void SpawnPickups(DoomMap map, LevelGeometryBuilder builder, Transform root, float s)
        {
            ClearPickups();
            _s = s;
            if (_takenMap != map.Name) { _taken.Clear(); _takenMap = map.Name; }
            Status.ClearKeys(); // Doom: keys are per level, and gone when you restart it
            _dirty = true;
            int n = 0, keys = 0;
            for (int i = 0; i < map.Things.Count; i++)
            {
                var t = map.Things[i];
                if (_taken.Contains(i) || !ThingFlags.Present(t.Flags)) continue;
                AmmoPickupDef ad; ItemPickupDef id; KeyDef kd;
                AmmoPickupDef.ByType.TryGetValue(t.Type, out ad);
                ItemPickupDef.ByType.TryGetValue(t.Type, out id);
                KeyDef.ByType.TryGetValue(t.Type, out kd);
                if (kd != null) _taken.Remove(i); // keys come back with the level
                if (ad == null && id == null && kd == null) continue;
                int sec = builder.SectorAt(t.X, t.Y);
                if (sec < 0) continue;
                var local = new Vector3(t.X * s, map.Sectors[sec].Floor * s, t.Y * s);
                if (kd != null) { if (MakeKey(kd, local, map.Sectors[sec].Light, i)) keys++; continue; }
                if (MakePickup(ad, id, local, map.Sectors[sec].Light, i)) n++;
            }
            Log.LogInfo("Ammo box: " + n + " ammo / health / armor pickups and " + keys + " keys placed; counters " + Counts() + ".");
        }

        /// <summary>A monster's drop (zombieman: a clip, shotgun guy: 4 shells...) as a pickup sprite at a world floor point.</summary>
        public void DropPickup(int doomType, int amount, Vector3 worldFloor)
        {
            AmmoPickupDef ad;
            if (Sprites == null || Sprites.LevelRoot == null || !AmmoPickupDef.ByType.TryGetValue(doomType, out ad)) return;
            var def = new AmmoPickupDef { DoomType = ad.DoomType, Sprite = ad.Sprite, Ammo = ad.Ammo, Amount = amount > 0 ? amount : ad.Amount, Name = ad.Name };
            MakePickup(def, null, Sprites.LevelRoot.InverseTransformPoint(worldFloor), -1, -1);
        }

        private bool MakePickup(AmmoPickupDef ad, ItemPickupDef id, Vector3 local, int light, int thing)
        {
            if (Sprites == null) return false;
            string sprite = ad != null ? ad.Sprite : id.Sprite;
            var go = Sprites.MakeSprite(sprite + "A0", local, light < 0 ? 160 : light);
            if (go == null) return false;
            go.name = "Pickup_" + sprite;
            _pickups.Add(new Pickup { Go = go, Ammo = ad, Item = id, Thing = thing });
            return true;
        }

        private bool MakeKey(KeyDef kd, Vector3 local, int light, int thing)
        {
            if (Sprites == null) return false;
            var go = Sprites.MakeSprite(kd.Sprite + "A0", local, -1); // keys are fullbright and blink, as in Doom
            if (go == null) return false;
            go.name = "Key_" + kd.Sprite;
            _pickups.Add(new Pickup { Go = go, Key = kd, Thing = thing });
            return true;
        }

        public void ClearPickups()
        {
            foreach (var p in _pickups) if (p.Go != null) Destroy(p.Go);
            _pickups.Clear();
        }

        private void UpdatePickups(Vector3 eye, Vector3 feet)
        {
            float reach = 36f * _s; // Doom: player radius 16 + item radius 20
            for (int i = _pickups.Count - 1; i >= 0; i--)
            {
                var p = _pickups[i];
                if (p.Go == null) { _pickups.RemoveAt(i); continue; }
                AmmoSystem.Billboard(p.Go.transform, eye);
                if (p.Key != null) Sprites.SetSpriteFrame(p.Go, p.Key.Sprite + (((int)(Time.time * 35f / 10f) & 1) == 0 ? "A0" : "B0"), -1);
                var d = p.Go.transform.position - feet;
                float dy = d.y; d.y = 0f;
                if (d.magnitude > reach || dy > 1.2f || dy < -0.75f) continue;
                if (!Apply(p)) continue;
                if (p.Thing >= 0) _taken.Add(p.Thing);
                DoomSfx.Play(p.Item != null ? p.Item.Sound : "DSITEMUP", p.Go.transform.position);
                Destroy(p.Go);
                _pickups.RemoveAt(i);
            }
        }

        private bool Apply(Pickup p)
        {
            if (p.Key != null)
            {
                if (!p.Key.Apply(Status)) return false;
                _dirty = true;
                Message("Picked up a " + p.Key.Name + ".");
                Flash();
                return true;
            }
            if (p.Ammo != null)
            {
                if (p.Ammo.IsBackpack)
                {
                    Pool.GiveBackpack();
                    foreach (DoomAmmo t in Enum.GetValues(typeof(DoomAmmo))) Pool.Add(t, BackpackAmount(t));
                    Message("Picked up a backpack full of ammo!");
                    return true;
                }
                int amount = p.Ammo.Amount * (ThingFlags.Skill == 1 || ThingFlags.Skill == 5 ? 2 : 1);
                if (Pool.Add(p.Ammo.Ammo, amount) <= 0) return false;
                Message("Picked up " + Article(p.Ammo.Name) + ".");
                Flash();
                return true;
            }
            var it = p.Item;
            switch (it.Kind)
            {
                case ItemKind.Health:
                    {
                        float before = Rig.HealthPercent;
                        if (before >= it.Cap && !it.Always) return false;
                        Rig.SetHealthPercent(Mathf.Min(it.Cap, before + it.Amount));
                        break;
                    }
                case ItemKind.Armor:
                    if (Armor >= it.Amount) return false;
                    Armor = it.Amount; ArmorClass = it.ArmorClass;
                    break;
                case ItemKind.ArmorBonus:
                    Armor = Mathf.Min(it.Cap, Armor + it.Amount); if (ArmorClass == 0) ArmorClass = 1;
                    break;
                case ItemKind.Megasphere:
                    Rig.SetHealthPercent(200f); Armor = 200; ArmorClass = 2;
                    break;
            }
            _dirty = true;
            Message("Picked up " + Article(it.Name) + ".");
            return true;
        }

        private static int BackpackAmount(DoomAmmo t)
        {
            switch (t) { case DoomAmmo.Bullets: return 10; case DoomAmmo.Shells: return 4; case DoomAmmo.Rockets: return 1; default: return 20; }
        }

        private static string Article(string name)
        {
            if (string.IsNullOrEmpty(name)) return "something";
            if (char.IsDigit(name[0])) return name;
            return ("aeiou".IndexOf(char.ToLowerInvariant(name[0])) >= 0 ? "an " : "a ") + name.ToLowerInvariant();
        }

        /// <summary>Doom armor in front of H3VR2's health: green takes 1/3 of each hit, blue 1/2, until it runs out.</summary>
        public static int AbsorbArmor(int damage)
        {
            if (Armor <= 0 || ArmorClass <= 0) return damage;
            int saved = ArmorClass == 1 ? damage / 3 : damage / 2;
            if (Armor <= saved) { saved = Armor; ArmorClass = 0; }
            Armor -= saved;
            if (Current != null) Current._dirty = true;
            return damage - saved;
        }

        /// <summary>A Doom weapon picked up for the first time gives its ammo (shotgun: 8 shells, chaingun: 20 bullets...).</summary>
        public void GunTaken(int slot)
        {
            int arm = ArmIndex(slot);
            if (arm >= 0) _arms[arm] = true;
            _grinUntil = Time.time + 2f;
            switch (slot)
            {
                case 2001: case 82: Pool.Add(DoomAmmo.Shells, 8); break;
                case 2002: Pool.Add(DoomAmmo.Bullets, 20); break;
                case 2003: Pool.Add(DoomAmmo.Rockets, 2); break;
                case 2004: case 2006: Pool.Add(DoomAmmo.Cells, 40); break;
                default: return;
            }
            Flash();
        }

        // ------------------------------------------------------------------ the box

        private const float BoxW = 0.30f, BoxH = 0.06f, BoxD = 0.13f;
        private const float BarWidth = 0.29f, BarHeight = BarWidth * StatusBar.H * 1.2f / StatusBar.W; // Doom's pixels are 1.2 tall
        private const float BarCenter = -BoxD / 2f + BarHeight / 2f + 0.004f;                        // along the near edge
        private const float TextCenter = (BarCenter + BarHeight / 2f + BoxD / 2f) / 2f;              // the rest of the lid

        private MeshRenderer _boxRenderer;
        private BitmapFontData _font;  // Doom's HUD font from the WAD
        private BitmapText _bmp;       // the lid's text in that font (the TextMesh is the fallback)
        private string _bmpShown;
        private Material[] _skin, _skinFlash, _plain, _plainFlash;
        private bool _flashShown;
        private StatusBar _bar;
        private Texture2D _barTex;
        private GameObject _barGo;
        private string _barKey;
        private readonly byte[] _barBuf = new byte[StatusBar.W * StatusBar.H * 4];
        private readonly StatusBarState _barState = new StatusBarState();
        private readonly bool[] _arms = new bool[6]; // weapon slots 2..7 owned, for the ARMS panel
        private float _ouchUntil, _grinUntil, _nextLook, _faceHp = 100f;
        private int _lookDir = 1;
        private readonly System.Random _faceRng = new System.Random();

        /// <summary>Skins the box from the WAD: the flat Doom fills its screen border with (FLOOR7_2 in DOOM, GRNROCK in
        /// DOOM II), darker on the lid, and Doom's status bar (STBAR, the big digits, Doomguy's face) on the lid.</summary>
        public void SetWad(DoomTextures tex, DoomPalette pal, bool doom2)
        {
            _skin = _skinFlash = null;
            _bar = null; _barKey = null;
            string flatName = null;
            try
            {
                foreach (var n in doom2 ? new[] { "GRNROCK", "FLOOR7_2" } : new[] { "FLOOR7_2", "GRNROCK" })
                    if (tex.GetFlat(n) != null) { flatName = n; break; }
                var flat = flatName != null ? tex.GetFlat(flatName) : null;
                if (flat != null)
                {
                    _skin = new[] { FlatMaterial(flat, pal, 14, false), FlatMaterial(flat, pal, 4, false) };
                    _skinFlash = new[] { FlatMaterial(flat, pal, 14, true), FlatMaterial(flat, pal, 4, true) };
                }
                var b = new StatusBar(tex, pal);
                if (b.Usable) _bar = b;
                _font = WadFont.Build(tex, pal);
            }
            catch (Exception ex) { Log.LogWarning("Ammo box skin: " + ex.Message); }
            if (_bmp != null) _bmp.Font = _font;
            Log.LogInfo("Ammo box text: " + (_font != null ? "Doom's HUD font (STCFN, " + _font.Glyphs.Count + " glyphs)." : "no HUD font in the WAD, keeping the TTF."));
            Log.LogInfo("Ammo box: " + (flatName != null ? flatName + " box" : "plain box") + ", " + (_bar != null ? "Doom's status bar (STBAR) on the lid." : "text counters (the WAD has no STBAR)."));
            _flashShown = !_flashShown; // force the materials to be applied
            if (_barGo != null) _barGo.SetActive(_bar != null);
            _dirty = true;
        }

        private static Material FlatMaterial(IndexedImage flat, DoomPalette pal, int colormap, bool flash)
        {
            var bytes = flat.ToRgbaBottomUp(pal, colormap);
            if (flash)
                for (int i = 0; i < bytes.Length; i += 4)
                {
                    bytes[i] = (byte)Mathf.Min(255, bytes[i] * 0.6f + 110);
                    bytes[i + 1] = (byte)(bytes[i + 1] * 0.35f);
                    bytes[i + 2] = (byte)(bytes[i + 2] * 0.35f);
                }
            var t = new Texture2D(flat.Width, flat.Height, UnityEngine.TextureFormat.RGBA32, false) { filterMode = UnityEngine.FilterMode.Point, wrapMode = UnityEngine.TextureWrapMode.Repeat };
            t.LoadRawTextureData(bytes);
            t.Apply(false, true);
            return TexMaterial(t);
        }

        internal static Material TexMaterial(Texture t)
        {
            var sh = LevelBuilder.OpaqueShader;
            if (sh == null) return null;
            var m = new Material(sh);
            LevelBuilder.SetupMaterial(m, false);
            if (m.HasProperty("_Cull")) m.SetFloat("_Cull", 0f);
            if (t != null) LevelBuilder.SetTex(m, t);
            return m;
        }

        internal static Material ColorMaterial(Color c)
        {
            var m = TexMaterial(null);
            if (m == null) return null;
            if (m.HasProperty("_BaseColor")) m.SetColor("_BaseColor", c);
            if (m.HasProperty("_Color")) m.SetColor("_Color", c);
            return m;
        }

        /// <summary>A box centred on the origin; sub-mesh 0 is the lid (top), 1 the other five faces. UVs tile in meters.</summary>
        private static Mesh BoxMesh(Vector3 size, float uvPerMeter)
        {
            var verts = new List<Vector3>(); var uvs = new List<Vector2>(); var lid = new List<int>(); var rest = new List<int>();
            var h = size * 0.5f;
            foreach (var n in new[] { Vector3.up, Vector3.down, Vector3.left, Vector3.right, Vector3.forward, Vector3.back })
            {
                var up = Mathf.Abs(n.y) > 0.5f ? Vector3.forward : Vector3.up;
                var right = Vector3.Cross(n, up);
                float rw = Mathf.Abs(Vector3.Dot(right, size)), uh = Mathf.Abs(Vector3.Dot(up, size));
                var c = Vector3.Scale(n, h);
                int b = verts.Count;
                foreach (var uv in new[] { new Vector2(-1, -1), new Vector2(-1, 1), new Vector2(1, 1), new Vector2(1, -1) })
                {
                    verts.Add(c + right * (uv.x * rw * 0.5f) + up * (uv.y * uh * 0.5f));
                    uvs.Add(new Vector2((uv.x + 1) * 0.5f * rw, (uv.y + 1) * 0.5f * uh) * uvPerMeter);
                }
                var list = n == Vector3.up ? lid : rest;
                list.Add(b); list.Add(b + 1); list.Add(b + 2); list.Add(b); list.Add(b + 2); list.Add(b + 3);
            }
            var m = new Mesh { name = "DoomAmmoBox" };
            m.SetVertices(verts); m.SetUVs(0, uvs);
            m.subMeshCount = 2;
            m.SetTriangles(lid, 0); m.SetTriangles(rest, 1);
            m.RecalculateNormals(); m.RecalculateBounds();
            return m;
        }

        private static Mesh Quad(string name)
        {
            var m = new Mesh { name = name };
            m.vertices = new[] { new Vector3(-0.5f, -0.5f, 0), new Vector3(-0.5f, 0.5f, 0), new Vector3(0.5f, 0.5f, 0), new Vector3(0.5f, -0.5f, 0) };
            m.uv = new[] { new Vector2(0, 0), new Vector2(0, 1), new Vector2(1, 1), new Vector2(1, 0) };
            m.triangles = new[] { 0, 1, 2, 0, 2, 3 };
            m.RecalculateNormals(); m.RecalculateBounds();
            return m;
        }

        private void EnsureBox()
        {
            if (_box != null) return;
            _box = new GameObject("DoomAmmoBox"); // unscaled root: the lid's bar and text keep their proportions

            var body = new GameObject("Box");
            body.transform.SetParent(_box.transform, false);
            body.AddComponent<MeshFilter>().sharedMesh = BoxMesh(new Vector3(BoxW, BoxH, BoxD), 1f / 0.2f); // a 64px flat every 20 cm
            _boxRenderer = body.AddComponent<MeshRenderer>();
            _boxRenderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            var dark = ColorMaterial(new Color(0.16f, 0.15f, 0.13f)); var red = ColorMaterial(new Color(0.55f, 0.12f, 0.1f));
            _plain = new[] { dark, dark }; _plainFlash = new[] { red, red };
            _flashShown = true;

            // The lid: flat on the box, just above its top; local -Z faces up after the rotation.
            var lid = new GameObject("Lid");
            lid.transform.SetParent(_box.transform, false);
            lid.transform.localPosition = new Vector3(0f, BoxH / 2f + 0.0015f, 0f);
            lid.transform.localRotation = Quaternion.Euler(90f, 0f, 0f);

            _barTex = new Texture2D(StatusBar.W, StatusBar.H, UnityEngine.TextureFormat.RGBA32, false) { name = "DoomStatusBar", filterMode = UnityEngine.FilterMode.Point, wrapMode = UnityEngine.TextureWrapMode.Clamp };
            _barGo = new GameObject("StatusBar");
            _barGo.transform.SetParent(lid.transform, false);
            _barGo.transform.localPosition = new Vector3(0f, BarCenter, -0.0005f);
            _barGo.transform.localScale = new Vector3(BarWidth, BarHeight, 1f);
            _barGo.AddComponent<MeshFilter>().sharedMesh = Quad("DoomStatusBar");
            var bmr = _barGo.AddComponent<MeshRenderer>();
            bmr.sharedMaterial = TexMaterial(_barTex);
            bmr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            _barGo.SetActive(_bar != null);

            var t = new GameObject("Text");
            t.transform.SetParent(lid.transform, false);
            t.transform.localPosition = new Vector3(0f, TextCenter, -0.001f);
            _text = t.AddComponent<TextMesh>();
            _text.anchor = TextAnchor.MiddleCenter;
            _text.alignment = TextAlignment.Center;
            _text.characterSize = 0.0028f;
            _text.fontSize = 48;
            _text.color = new Color(0.95f, 0.2f, 0.12f);

            var bt = new GameObject("DoomText");
            bt.transform.SetParent(lid.transform, false);
            bt.transform.localPosition = new Vector3(0f, TextCenter, -0.0012f);
            _bmp = bt.AddComponent<BitmapText>();
            _bmp.Font = _font;
            _bmp.LineHeight = 0.011f;
            _bmp.MaxWidth = BoxW - 0.02f;
            _bmp.Color = Color.white; // the font's own red
            try
            {
                var font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
                if (font != null)
                {
                    _text.font = font;
                    var m = new Material(font.material);
                    m.SetFloat("unity_GUIZTestMode", 4f); // depth-tested like the world (a Canvas usually sets this)
                    t.GetComponent<MeshRenderer>().sharedMaterial = m;
                }
            }
            catch (Exception ex) { Log.LogWarning("Ammo box font: " + ex.Message); }
            _dirty = true;
        }

        private void PlaceBox(Transform head)
        {
            var fwd = Vector3.ProjectOnPlane(head.forward, Vector3.up);
            if (fwd.sqrMagnitude < 1e-4f) fwd = Vector3.ProjectOnPlane(head.up, Vector3.up);
            fwd.Normalize();
            var yaw = Quaternion.LookRotation(fwd, Vector3.up);
            // Smooth yaw so the box doesn't whip around when you glance sideways; tilted toward your eyes.
            var cur = _box.transform.rotation * Quaternion.Euler(20f, 0f, 0f);
            var rot = Quaternion.Slerp(cur, yaw, 1f - Mathf.Exp(-6f * Time.deltaTime));
            _box.transform.rotation = rot * Quaternion.Euler(-20f, 0f, 0f);
            _box.transform.position = head.position + rot * new Vector3(0f, -0.5f, 0.28f);
        }

        private bool InBox(Vector3 p, float slack)
        {
            if (_box == null || !_box.activeSelf) return false;
            var l = _box.transform.InverseTransformPoint(p);
            return Mathf.Abs(l.x) <= BoxW / 2f + slack && Mathf.Abs(l.z) <= BoxD / 2f + slack &&
                   l.y <= BoxH / 2f + slack + 0.08f && l.y >= -BoxH / 2f - slack;
        }

        private string Counts()
        {
            return "BULL " + Pool[DoomAmmo.Bullets] + "/" + Pool.Max(DoomAmmo.Bullets) + "  SHEL " + Pool[DoomAmmo.Shells] + "/" + Pool.Max(DoomAmmo.Shells) +
                   "  RCKT " + Pool[DoomAmmo.Rockets] + "/" + Pool.Max(DoomAmmo.Rockets) + "  CELL " + Pool[DoomAmmo.Cells] + "/" + Pool.Max(DoomAmmo.Cells);
        }

        private static int ArmIndex(int slot)
        {
            switch (slot) { case 0: return 0; case 2001: case 82: return 1; case 2002: return 2; case 2003: return 3; case 2004: return 4; case 2006: return 5; default: return -1; }
        }

        /// <summary>Doomguy: worse the lower your health, a wince on a big hit (20+), an evil grin on a new weapon,
        /// otherwise glancing around every half second.</summary>
        private string FaceLump()
        {
            float hp = Rig.HealthPercent;
            if (hp < _faceHp - 19.5f) _ouchUntil = Time.time + 1f;
            _faceHp = hp;
            if (Rig.IsDead || hp <= 0f) return "STFDEAD0";
            int pain = Mathf.Clamp((int)((100f - Mathf.Min(hp, 100f)) * 5f / 101f), 0, 4);
            if (Time.time < _ouchUntil) return "STFOUCH" + pain;
            if (Time.time < _grinUntil) return "STFEVL" + pain;
            if (Time.time >= _nextLook) { _lookDir = _faceRng.Next(3); _nextLook = Time.time + 0.5f; }
            return "STFST" + pain + _lookDir;
        }

        private void UpdateBar()
        {
            if (_bar == null || _barTex == null) return;
            var s = _barState;
            s.Health = Mathf.RoundToInt(Rig.HealthPercent);
            s.Armor = Armor;
            s.ReadyAmmo = -1;
            var p = Rig.Player;
            if (p != null && Weapons != null)
                foreach (var h in new[] { p.RightInteractionHand, p.LeftInteractionHand })
                {
                    ItemDef g = null;
                    try { g = HeldGunDef(h); } catch (Exception) { }
                    if (g != null) { s.ReadyAmmo = Pool[Weapons.AmmoTypeOf(g)]; break; }
                }
            for (int i = 0; i < 4; i++) { s.Ammo[i] = Pool[(DoomAmmo)i]; s.MaxAmmo[i] = Pool.Max((DoomAmmo)i); }
            _arms[0] = true; // the pistol
            for (int i = 0; i < 6; i++) s.Arms[i] = _arms[i];
            var keyOrder = new[] { DoorKey.Blue, DoorKey.Yellow, DoorKey.Red };
            for (int i = 0; i < 3; i++) { s.Cards[i] = Status.Keys.Contains(keyOrder[i]) && !Status.Skulls.Contains(keyOrder[i]); s.Skulls[i] = Status.Skulls.Contains(keyOrder[i]); }
            s.Face = FaceLump();
            string key = s.Key();
            if (key == _barKey) return;
            _barKey = key;
            _bar.Render(s);
            _barTex.LoadRawTextureData(_bar.BottomUp(_barBuf));
            _barTex.Apply(false, false);
        }

        private void UpdateText()
        {
            bool flash = Time.time < _flashUntil;
            if (_boxRenderer != null && flash != _flashShown)
            {
                _flashShown = flash;
                var mats = _skin != null ? (flash ? _skinFlash : _skin) : (flash ? _plainFlash : _plain);
                if (mats != null && mats[0] != null) _boxRenderer.sharedMaterials = mats;
            }
            if (Time.frameCount % 3 == 0) UpdateBar();
            if (_text == null) return;
            bool msg = Time.time < _messageUntil && !string.IsNullOrEmpty(_message);
            string s;
            if (_bar != null) s = msg ? _message : "";
            else
            {
                s = "BULL " + Pool[DoomAmmo.Bullets].ToString().PadLeft(3) + "/" + Pool.Max(DoomAmmo.Bullets) + "   SHEL " + Pool[DoomAmmo.Shells].ToString().PadLeft(3) + "/" + Pool.Max(DoomAmmo.Shells) + "\n" +
                    "RCKT " + Pool[DoomAmmo.Rockets].ToString().PadLeft(3) + "/" + Pool.Max(DoomAmmo.Rockets) + "   CELL " + Pool[DoomAmmo.Cells].ToString().PadLeft(3) + "/" + Pool.Max(DoomAmmo.Cells) + "\n" +
                    "HEALTH " + Mathf.RoundToInt(Rig.HealthPercent) + "%   ARMOR " + Armor + "%";
                if (msg) s = _message + "\n" + s;
            }
            bool doomFont = _bmp != null && _font != null;
            if (doomFont)
            {
                if (_text.text.Length > 0) _text.text = "";
                if (_bmp.Font != _font) _bmp.Font = _font;
                string w = Wrap(s, 40);
                if (w != _bmpShown) { _bmpShown = w; _bmp.Set(w); }
            }
            else if (_text.text != s) _text.text = Wrap(s, 44);
            _dirty = false;
        }

        private static string Wrap(string s, int width)
        {
            if (string.IsNullOrEmpty(s) || s.Length <= width || s.Contains("\n")) return s;
            var sb = new System.Text.StringBuilder(); int line = 0;
            foreach (var w in s.Split(' '))
            {
                if (line > 0 && line + 1 + w.Length > width) { sb.Append('\n'); line = 0; }
                else if (line > 0) { sb.Append(' '); line++; }
                sb.Append(w); line += w.Length;
            }
            return sb.ToString();
        }

        public void Message(string text, float seconds = 3f)
        {
            Hud.Message(text); // logs it and shows it here (ShowMessage)
        }

        /// <summary>Hud's messages (pickups, "you need a key", ...) on the lid.</summary>
        private void ShowMessage(string text) { _message = text; _messageUntil = Time.time + 3f; _dirty = true; }

        public bool IsTaken(int thing) { return _taken.Contains(thing); }

        private void Flash() { _flashUntil = Time.time + 0.25f; _dirty = true; }

        public void Show(bool on)
        {
            if (on) EnsureBox();
            if (_box != null) _box.SetActive(on);
        }

        // ------------------------------------------------------------------ hands

        private void Update()
        {
            var head = Rig.Head;
            if (head == null || _box == null || !_box.activeSelf) return;
            PlaceBox(head);
            UpdatePickups(head.position, Rig.Feet);
            var p = Rig.Player;
            if (p != null)
            {
                HandleHand(0, p.LeftInteractionHand);
                HandleHand(1, p.RightInteractionHand);
            }
            if (Time.frameCount % 10 == 0) _dirty = true; // health changes
            UpdateText();
        }

        private void HandleHand(int i, InteractionHand hand)
        {
            if (hand == null) return;
            var held = hand.HoldingInteractable;
            // Let go of something inside the box: its rounds go back on the counter.
            if (_lastHeld[i] != null && held == null && _lastHeld[i] != null && InBox(_lastHeld[i].transform.position, 0.06f)) TryDeposit(_lastHeld[i]);
            _lastHeld[i] = held;

            bool grip = false;
            try { var input = Singleton<Footlong.Input>.I; grip = input != null && input.GetButtonRaw(Footlong.Input.XRKeyCode.Grip, hand.xrHand); }
            catch (Exception) { }
            bool pressed = grip && !_lastGrip[i];
            _lastGrip[i] = grip;
            if (!pressed || hand.IsHoldingSomething) return;
            var palm = hand.transform.position;
            if (!InBox(palm, 0.04f)) return;
            Withdraw(hand, palm);
        }

        private static readonly System.Reflection.FieldInfo SpawnedList = typeof(Footlong.Items).GetField("_spawnedObjects", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);

        /// <summary>The ItemDef of the item a component belongs to: one this mod spawned, else the game's own record of
        /// spawned items (Items._spawnedObjects), else the item's SerializableObjectRoot.</summary>
        internal static ItemDef DefOf(Component c)
        {
            if (c == null) return null;
            for (var t = c.transform; t != null; t = t.parent)
            {
                ItemDef d;
                if (Weapons.Defs.TryGetValue(t.gameObject, out d) && d != null) return d;
            }
            try
            {
                var list = SpawnedList != null && Singleton<Footlong.Items>.I != null ? SpawnedList.GetValue(Singleton<Footlong.Items>.I) as List<SpawnedItem> : null;
                if (list != null)
                    foreach (var si in list)
                        if (si.Instance != null && si.ItemDef != null && (c.transform == si.Instance.transform || c.transform.IsChildOf(si.Instance.transform))) return si.ItemDef;
            }
            catch (Exception) { }
            var root = c.GetComponentInParent<SerializableObjectRoot>();
            if (root == null) return null;
            try { return root.ItemDef.GetAsset(); } catch (Exception) { return null; }
        }

        private void TryDeposit(Interactable it)
        {
            if (it == null || it.IsBeingHeld) return; // passed to the other hand
            var st = it.GetComponentInParent<Storable>();
            if (st != null && (st.IsInStorage || st.IsHarnessed)) return;
            var go = it.GetComponentInParent<SerializableObjectRoot>() != null ? it.GetComponentInParent<SerializableObjectRoot>().gameObject : it.gameObject;
            var def = DefOf(it);
            if (def == null) return;
            DoomAmmo type;
            bool known = _issued.TryGetValue(go, out type);
            int rounds;
            var mag = go.GetComponentInChildren<Magazine>();
            if (mag != null)
            {
                if (mag.IsInternal || mag.IsInserted) return; // just loaded into a gun over the box
                rounds = mag.RoundCount();
                if (!known) type = TypeForHeldGun();
            }
            else if (def.HasProperty<ItemRoundDef>())
            {
                rounds = 1;
                if (!known) type = TypeForHeldGun();
            }
            else return; // a gun or something else: not ammo
            _issued.Remove(go);
            int back = Pool.Add(type, rounds);
            Destroy(go);
            Flash();
            if (back < rounds) Message("Your " + type.ToString().ToLowerInvariant() + " are full.", 1.5f);
        }

        private DoomAmmo TypeForHeldGun()
        {
            var p = Rig.Player;
            if (p == null || Weapons == null) return DoomAmmo.Bullets;
            foreach (var h in new[] { p.RightInteractionHand, p.LeftInteractionHand })
            {
                var g = HeldGunDef(h);
                if (g != null) return Weapons.AmmoTypeOf(g);
            }
            return DoomAmmo.Bullets;
        }

        private static ItemDef HeldGunDef(InteractionHand h)
        {
            if (h == null || !h.IsHoldingSomething) return null;
            var gunObj = HeldGun(h);
            if (gunObj == null) return null;
            var def = DefOf(gunObj);
            if (def == null && _defWarned++ < 3 && Current != null) Current.Log.LogInfo("Ammo box: couldn't tell which gun " + gunObj.name + " is.");
            return def != null && def.HasProperty<ItemFirearmDef>() ? def : null;
        }

        private async void Withdraw(InteractionHand hand, Vector3 palm)
        {
            ItemDef gun = HeldGunDef(hand.otherHand);
            if (gun == null)
            {
                var p = Rig.Player;
                gun = HeldGunDef(p != null ? (hand == p.LeftInteractionHand ? p.RightInteractionHand : p.LeftInteractionHand) : null);
            }
            if (gun == null || Weapons == null) { Message("Hold a gun in your other hand.", 1.5f); Buzz(hand); return; }
            var type = Weapons.AmmoTypeOf(gun);
            if (Pool[type] <= 0) { Message("No " + type.ToString().ToLowerInvariant() + " left!", 1.5f); Buzz(hand); return; }

            ItemDef item;
            if (!_magByGun.TryGetValue(gun, out item)) _magByGun[gun] = item = Weapons.MagazineFor(gun);
            if (item == null) { Message("No magazine or round found for " + gun.name + ".", 2f); Buzz(hand); return; }
            ItemDef round = Weapons.RoundFor(gun, item);
            bool isMag = item.HasProperty<ItemRoundContainerDef>();
            int want = isMag ? Mathf.Max(1, Mathf.RoundToInt(item.GetProperty<ItemRoundContainerDef>().Capacity)) : 1;
            int took = Pool.Take(type, want);
            if (took <= 0) return;
            try
            {
                var go = await Footlong.Items.SpawnItemAsync(item, palm, hand.transform.rotation);
                if (go == null) { Pool.Add(type, took); return; }
                var occ = go.GetComponent<Footlong.PROcclusion.PROccludable>();
                if (occ != null) Destroy(occ);
                if (isMag)
                {
                    bool ok = round != null && RoundContainerUtil.TryLoadRoundContainer(go, round, took);
                    if (!ok) ok = RoundContainerUtil.TryLoadRoundContainerWithDefaultRound(go, gun);
                    var mag = go.GetComponentInChildren<Magazine>();
                    if (mag != null) { int have = mag.RoundCount(); if (have < took) Pool.Add(type, took - have); }
                }
                _issued[go] = type;
                var it = go.GetComponentInChildren<Interactable>();
                if (it != null && !hand.IsHoldingSomething) hand.ForceGrab(it);
                Flash();
            }
            catch (Exception ex) { Pool.Add(type, took); Log.LogWarning("Ammo box: couldn't hand out " + item.name + ": " + ex.Message); }
        }

        private static int _defWarned;

        /// <summary>The gun a hand holds. With a magazine in it, what the hand holds may be the gun-and-magazine group
        /// rather than the gun's own grip, so: the held thing's gun if it has one, else the gun nearest the hand that
        /// is held.</summary>
        private static FirearmBase HeldGun(InteractionHand h)
        {
            var it = h.HoldingInteractable;
            var g = it != null ? it.GetComponentInParent<FirearmBase>() : null;
            if (g == null && it != null) g = it.GetComponentInChildren<FirearmBase>();
            if (g == null && it != null)
            {
                var mag = it.GetComponentInParent<Magazine>();
                if (mag != null && mag.transform.parent != null) g = mag.transform.parent.GetComponentInParent<FirearmBase>();
            }
            if (g != null) return g;
            float best = 0.4f;
            foreach (var f in UnityEngine.Object.FindObjectsByType<FirearmBase>(FindObjectsSortMode.None))
            {
                if (f == null) continue;
                bool held = false;
                foreach (var i in f.GetComponentsInChildren<Interactable>()) if (i.IsBeingHeld) { held = true; break; }
                if (!held) continue;
                float d = Vector3.Distance(f.transform.position, h.transform.position);
                if (d < best) { best = d; g = f; }
            }
            return g;
        }

        private static void Buzz(InteractionHand h)
        {
            try { h.PlayHapticBuzz(0.4f, 0.12f); } catch (Exception) { }
        }
    }
}
