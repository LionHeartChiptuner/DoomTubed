using System.Collections.Generic;
using DoomLoader.Doom;
using UnityEngine;

namespace DoomLoader.Unity
{
    /// <summary>
    /// The Doom-sprite half of DLH3VR's AmmoSystem, for the classic monsters, barrels and decorations copied from DLH3VR
    /// (they call it as <c>Ammo.SpriteParts</c> / <c>AmmoSystem.Billboard</c>..., so the name is kept). The ammo-counter,
    /// pickup and HUD halves aren't ported: guns and magazines are real H3VR2 items (see <see cref="Weapons"/>).
    /// H3VR2 is URP: sprite materials use the level's unlit shader, alpha-clipped (<see cref="LevelBuilder.SetupMaterial"/>).
    /// </summary>
    public sealed class AmmoSystem
    {
        private DoomTextures _ptex; private DoomPalette _ppal; private int _pboost; private Transform _proot; private float _ps; private Shader _pcutout;
        private LevelGeometryBuilder _pbuilder; private DoomMap _pmap;
        private readonly Dictionary<string, Material> _pmats = new Dictionary<string, Material>();
        private readonly Dictionary<string, Mesh> _pmeshes = new Dictionary<string, Mesh>();
        private readonly Dictionary<byte[], int> _remapIds = new Dictionary<byte[], int>();

        /// <summary>The level's sprites (set at each map load).</summary>
        public static AmmoSystem Current;

        public void Begin(DoomMap map, LevelGeometryBuilder builder, DoomTextures textures, DoomPalette palette, int brightnessBoost, Transform levelRoot, float s, Shader cutout)
        {
            _ptex = textures; _ppal = palette; _pboost = brightnessBoost; _proot = levelRoot; _ps = s; _pcutout = cutout;
            _pbuilder = builder; _pmap = map;
            _pmats.Clear(); _pmeshes.Clear();
            Current = this;
        }

        public void Clear() { _proot = null; }

        public int LightBoost { get { return _pboost; } }
        public Shader CutoutShader { get { return _pcutout; } }
        public Transform LevelRoot { get { return _proot; } }

        public void Message(string text, float seconds = 3f) { Hud.Message(text); }

        public GameObject MakeSprite(string lump, Vector3 localPos, int light)
        {
            Material mat; Mesh mesh;
            if (_proot == null || !SpriteParts(lump, light, out mat, out mesh)) return null;
            var go = new GameObject("Sprite_" + lump);
            go.transform.SetParent(_proot, false);
            go.transform.localPosition = localPos;
            go.AddComponent<MeshFilter>().sharedMesh = mesh;
            var mr = go.AddComponent<MeshRenderer>();
            mr.sharedMaterial = mat;
            mr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            return go;
        }

        public void SetSpriteFrame(GameObject go, string lump, int light)
        {
            Material mat; Mesh mesh;
            if (go == null || !SpriteParts(lump, light, out mat, out mesh)) return;
            go.GetComponent<MeshFilter>().sharedMesh = mesh;
            go.GetComponent<MeshRenderer>().sharedMaterial = mat;
        }

        /// <summary>Material + quad for a sprite lump. <paramref name="light"/> &lt; 0 = fullbright; <paramref name="flip"/> mirrors it;
        /// <paramref name="shadow"/> = the Spectre's dark look (H3VR2: no blended sprite shader is known, so it's a dark cutout).</summary>
        public bool SpriteParts(string lump, int light, out Material mat, out Mesh mesh, bool flip = false, bool shadow = false, bool raw = false, byte[] remap = null)
        {
            mat = null; mesh = null;
            if (_ptex == null || _pcutout == null) return false;
            var img = _ptex.GetPatch(lump);
            if (img == null) return false;
            int cm = light < 0 ? 0 : DoomPalette.LightToColormap(light, _pboost);
            if (shadow) cm = 28; // near-black, as close as an opaque cutout gets to the fuzz effect
            string key = lump + cm + (shadow ? "s" : "");
            if (remap != null)
            {
                int id;
                if (!_remapIds.TryGetValue(remap, out id)) _remapIds[remap] = id = _remapIds.Count + 1;
                key += "|t" + id;
                if (!_pmats.ContainsKey(key))
                {
                    var t = new IndexedImage(img.Width, img.Height) { LeftOffset = img.LeftOffset, TopOffset = img.TopOffset, HasTransparency = img.HasTransparency };
                    for (int i = 0; i < t.Pixels.Length; i++) { int px = img.Pixels[i]; t.Pixels[i] = px < 0 ? (short)-1 : remap[px]; }
                    img = t;
                }
            }
            if (!_pmats.TryGetValue(key, out mat))
            {
                var tex = new Texture2D(img.Width, img.Height, TextureFormat.RGBA32, false) { filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Clamp };
                tex.LoadRawTextureData(img.ToRgbaBottomUp(_ppal, cm));
                tex.Apply(false, true);
                mat = new Material(_pcutout) { name = "Sprite_" + key };
                LevelBuilder.SetupMaterial(mat, true);
                LevelBuilder.SetTex(mat, tex);
                _pmats[key] = mat;
            }
            string mkey = lump + (flip ? "|f" : "") + (raw ? "|r" : "");
            if (!_pmeshes.TryGetValue(mkey, out mesh)) _pmeshes[mkey] = mesh = SpriteQuad(img, _ps, flip, !raw);
            return true;
        }

        public static void Billboard(Transform t, Vector3 eye)
        {
            var to = t.position - eye; to.y = 0;
            if (to.sqrMagnitude > 1e-4f) t.rotation = Quaternion.LookRotation(to);
        }

        /// <summary>Something standing on a lift / moving floor rides it (parented to its "Floor_N" group).</summary>
        public void AttachToFloor(Transform t)
        {
            if (t == null || _proot == null || _pbuilder == null || _pmap == null) return;
            var local = _proot.InverseTransformPoint(t.position) / _ps;
            int sec = _pbuilder.SectorAt(local.x, local.z);
            if (sec < 0) return;
            var floor = _proot.Find("Floor_" + sec);
            if (floor == null) return;
            var mover = floor.GetComponent<FloorMover>();
            float top = _proot.TransformPoint(new Vector3(0f, (mover != null ? mover.CurrentHeight : _pmap.Sectors[sec].Floor) * _ps, 0f)).y;
            if (Mathf.Abs(t.position.y - top) > 0.6f) return;
            t.SetParent(floor, true);
        }

        private static Mesh SpriteQuad(IndexedImage img, float s, bool flip = false, bool clampToFloor = true)
        {
            float x0 = -img.LeftOffset * s, x1 = (img.Width - img.LeftOffset) * s;
            if (flip) { float t = x0; x0 = -x1; x1 = -t; }
            float y1 = img.TopOffset * s, y0 = (img.TopOffset - img.Height) * s;
            if (clampToFloor && y0 < 0) { y1 -= y0; y0 = 0; }
            var m = new Mesh { name = "DoomSprite" };
            m.vertices = new[] { new Vector3(x0, y0, 0), new Vector3(x0, y1, 0), new Vector3(x1, y1, 0), new Vector3(x1, y0, 0) };
            float u0 = flip ? 1 : 0, u1 = flip ? 0 : 1;
            m.uv = new[] { new Vector2(u0, 0), new Vector2(u0, 1), new Vector2(u1, 1), new Vector2(u1, 0) };
            m.triangles = new[] { 0, 1, 2, 0, 2, 3 };
            var white = new Color32(255, 255, 255, 255);
            m.colors32 = new[] { white, white, white, white }; // UI/Default multiplies by vertex colour
            m.RecalculateNormals();
            m.RecalculateBounds();
            return m;
        }
    }

    /// <summary>DLH3VR's partial invisibility (monsters' aim spreads). Powerups aren't ported: always off.</summary>
    public static class InvisibilityPatch
    {
        public static bool Invisible;
    }

    /// <summary>DLH3VR's berserk melee boost. Berserk isn't ported (no powerups yet): always off.</summary>
    public static class BerserkPatch
    {
        public static bool Berserk;
        public const float Multiplier = 10f;
    }
}
