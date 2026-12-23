using System;
using System.Collections.Generic;
using System.Linq;
using BepInEx.Logging;
using DoomLoader.Doom;
using UnityEngine;

namespace DoomLoader.Unity
{
    /// <summary>Turns LevelGeometry into GameObjects, meshes, textures and colliders.</summary>
    public sealed class LevelBuilder
    {
        private readonly ManualLogSource _log;
        private readonly DoomTextures _textures;
        private readonly DoomPalette _palette;
        private readonly int _brightnessBoost;
        private readonly Dictionary<string, Material> _materials = new Dictionary<string, Material>();
        private static Shader _opaque, _cutout;
        private static bool _shadersLogged, _layerLogged;

        public int Layer { get; private set; }
        /// <summary>Layer for Doom's impassable-but-open lines (cage bars, fences): blocks you, not bullets. Set by
        /// <see cref="PickBlockLayer"/>; -1 = use the level's own layer.</summary>
        public static int BlockLayer = -1;
        public static Shader OpaqueShader { get { return _opaque; } }
        public static Shader CutoutShader { get { return _cutout != null ? _cutout : _opaque; } }

        public LevelBuilder(ManualLogSource log, DoomTextures textures, DoomPalette palette, int brightnessBoost)
        {
            _log = log; _textures = textures; _palette = palette; _brightnessBoost = brightnessBoost;
            PickShaders();
            string why;
            Layer = DoomLoader.Game.Rig.PickWalkLayer(out why);
            if (!_layerLogged) { _layerLogged = true; _log.LogInfo("Level layer: " + LayerMask.LayerToName(Layer) + " (" + Layer + "), " + why + "."); }
        }

        public GameObject Build(LevelGeometry geo, string name, Vector3 origin, float metersPerUnit)
        {
            var root = new GameObject("DoomLevel_" + name);
            root.transform.position = origin;

            foreach (var g in geo.Groups)
            {
                var go = new GameObject(g.Name);
                go.layer = Layer;
                go.transform.SetParent(root.transform, false);

                for (int i = 0; i < g.Surfaces.Count; i++)
                {
                    var s = g.Surfaces[i];
                    var mat = GetMaterial(s);
                    if (mat == null || s.Tris.Count == 0) continue;
                    var child = new GameObject(s.Line >= 0 ? "Switch_" + s.Line + "|" + s.Texture + "|" + s.Light : s.Texture);
                    child.layer = Layer;
                    child.transform.SetParent(go.transform, false);
                    var mesh = new Mesh { name = s.Texture };
                    mesh.vertices = s.Verts.Select(v => new Vector3(v.X, v.Y, v.Z)).ToArray();
                    mesh.uv = s.Uvs.Select(u => new Vector2(u.U, u.V)).ToArray();
                    mesh.triangles = s.Tris.ToArray();
                    if (s.Masked) mesh.colors32 = Enumerable.Repeat(new Color32(255, 255, 255, 255), s.Verts.Count).ToArray(); // UI/Default multiplies by vertex colour
                    mesh.RecalculateNormals();
                    mesh.RecalculateBounds();
                    child.AddComponent<MeshFilter>().sharedMesh = mesh;
                    var mr = child.AddComponent<MeshRenderer>();
                    mr.sharedMaterial = mat;
                    mr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                    mr.receiveShadows = false;
                }

                for (int i = 0; i < g.Collision.Count; i++)
                {
                    var c = g.Collision[i];
                    if (c.Tris.Count == 0) continue;
                    var col = new GameObject(c.BlockOnly ? "BlockOnly" + i : "Collision" + i);
                    col.layer = c.BlockOnly && BlockLayer >= 0 ? BlockLayer : Layer;
                    col.transform.SetParent(go.transform, false);
                    var mesh = new Mesh { name = "DoomCollision" };
                    mesh.vertices = c.Verts.Select(v => new Vector3(v.X, v.Y, v.Z)).ToArray();
                    mesh.triangles = c.Tris.ToArray();
                    mesh.RecalculateBounds();
                    col.AddComponent<MeshCollider>().sharedMesh = mesh;
                    if (!c.BlockOnly) col.AddComponent<LevelSurface>();
                }

                if (g.OwnerSector >= 0)
                {
                    var rb = go.AddComponent<Rigidbody>();
                    go.AddComponent<LevelSurface>(); // hits on a moving sector's colliders find its rigidbody
                    rb.isKinematic = true;
                    rb.useGravity = false;
                }
            }
            root.AddComponent<TextureAnimator>().Builder = this;
            return root;
        }

        /// <summary>Material for a wall texture at a sector light level (used to flip switch textures).</summary>
        public Material WallMaterial(string tex, int light)
        {
            return GetMaterial(new Surface { Texture = tex, IsFlat = false, Light = light, Masked = false });
        }

        private Material GetMaterial(Surface s)
        {
            int cm = DoomPalette.LightToColormap(s.Light, _brightnessBoost);
            string key = s.Texture + "|" + s.IsFlat + "|" + cm + "|" + s.Masked;
            Material m;
            if (_materials.TryGetValue(key, out m)) return m;

            var img = s.IsFlat ? _textures.GetFlat(s.Texture) : _textures.GetWall(s.Texture);
            if (img == null) { _materials[key] = null; return null; }

            var info = new MatInfo { Images = new[] { img }, BaseCm = cm, Name = s.Texture };
            var cycle = _textures.Animations.For(s.Texture, s.IsFlat);
            if (cycle != null)
            {
                var frames = new IndexedImage[cycle.Frames.Length];
                bool ok = true;
                for (int i = 0; i < frames.Length && ok; i++)
                {
                    frames[i] = s.IsFlat ? _textures.GetFlat(cycle.Frames[i]) : _textures.GetWall(cycle.Frames[i]);
                    ok = frames[i] != null;
                }
                if (ok) { info.Images = frames; info.Names = cycle.Frames; info.Tics = cycle.Tics; }
            }

            var shader = s.Masked && _cutout != null ? _cutout : _opaque;
            m = new Material(shader) { name = key };
            SetupMaterial(m, s.Masked);
            if (m.HasProperty("_Glossiness")) m.SetFloat("_Glossiness", 0f);
            if (m.HasProperty("_Metallic")) m.SetFloat("_Metallic", 0f);
            _materials[key] = m;
            _info[m] = info;
            if (info.Images.Length > 1) _animated.Add(m);
            info.Frame = info.Images.Length > 1 ? FrameAt(info, _animTime) : 0;
            SetTex(m, FrameTexture(info, info.Frame, _override));
            return m;
        }

        // ------------------------------------------------------------------ animation + whole-level colormap (powerups)

        private sealed class MatInfo
        {
            public string Name;
            public IndexedImage[] Images;          // one, or an animation's frames starting at this surface's texture
            public string[] Names;
            public int Tics;
            public int BaseCm;                     // the sector-light colormap
            public int Frame;
            public readonly Dictionary<long, Texture2D> Textures = new Dictionary<long, Texture2D>(); // (frame, colormap)
        }
        private readonly Dictionary<Material, MatInfo> _info = new Dictionary<Material, MatInfo>();
        private readonly List<Material> _animated = new List<Material>();
        private int _override = -1;
        private float _animTime;

        /// <summary>Number of materials that animate (Doom's flowing nukage, water, lava, blood falls, fire walls...).</summary>
        public int AnimatedCount { get { return _animated.Count; } }

        /// <summary>Repaints the whole level with one Doom colormap: 0 = fullbright (light amp visor),
        /// 32 = Doom's inverted greyscale (invulnerability), -1 = back to the sector lighting.</summary>
        public void SetColormapOverride(int colormap)
        {
            if (colormap == _override) return;
            _override = colormap;
            foreach (var kv in _info)
                if (kv.Key != null) SetTex(kv.Key, FrameTexture(kv.Value, kv.Value.Frame, colormap));
        }

        /// <summary>Steps animated textures to <paramref name="seconds"/> of level time (Doom: one step per Tics/35 s).</summary>
        public void Animate(float seconds)
        {
            _animTime = seconds;
            for (int i = 0; i < _animated.Count; i++)
            {
                var m = _animated[i];
                if (m == null) continue;
                var info = _info[m];
                int f = FrameAt(info, seconds);
                if (f == info.Frame) continue;
                info.Frame = f;
                SetTex(m, FrameTexture(info, f, _override));
            }
        }

        private static int FrameAt(MatInfo info, float seconds)
        {
            long step = (long)(seconds * 35f) / Math.Max(1, info.Tics);
            return (int)(step % info.Images.Length);
        }

        private Texture2D FrameTexture(MatInfo info, int frame, int overrideCm)
        {
            int cm = overrideCm < 0 ? info.BaseCm : overrideCm;
            long k = ((long)frame << 8) | (uint)cm;
            Texture2D t;
            if (info.Textures.TryGetValue(k, out t)) return t;
            var img = info.Images[frame];
            t = new Texture2D(img.Width, img.Height, TextureFormat.RGBA32, false)
            {
                name = (info.Names != null ? info.Names[frame] : info.Name) + "_cm" + cm,
                filterMode = FilterMode.Point,
                wrapMode = TextureWrapMode.Repeat,
                anisoLevel = 4
            };
            t.LoadRawTextureData(img.ToRgbaBottomUp(_palette, cm));
            t.Apply(false, true);
            info.Textures[k] = t;
            return t;
        }

        private void PickShaders()
        {
            if (_opaque != null) return;
            // H3VR2 is URP (Unity 6). Its player ships only URP's post-processing shaders; the surface shaders come in
            // with the game's content bundles, so they're searched among everything loaded. Unlit first, so the WAD's
            // own sector light shows instead of the scene's lighting; the game's own lit shader graph as a fallback.
            _opaque = FindShader("Universal Render Pipeline/Unlit", "Shader Graphs/Footlong Unlit", "Universal Render Pipeline/Simple Lit",
                                 "Shader Graphs/Footlong Standard", "Universal Render Pipeline/Lit", "Unlit/Texture", "Standard");
            if (_opaque == null) _opaque = FindShaderLike("unlit");
            // Masked textures and sprites. URP Unlit's alpha-clip variant (_ALPHATEST_ON, a shader_feature) isn't in
            // RETUBED's player build, so clipping there draws the transparent pixels black. UI/Default is always in a build
            // and its alpha clip is a multi_compile (UNITY_UI_ALPHACLIP), so its variant exists: it's the default.
            switch ((MaskedShader ?? "ui").Trim().ToLowerInvariant())
            {
                case "clip": _cutout = _opaque; break;
                case "blend": _cutout = FindShader("Universal Render Pipeline/Unlit") ?? _opaque; break;
                default: _cutout = FindShader("UI/Default", "Sprites/Default") ?? _opaque; break;
            }
            _log.LogInfo("Shaders: opaque=" + (_opaque ? _opaque.name : "NONE") + ", cutout=" + (_cutout ? _cutout.name : "NONE"));

            if (!_shadersLogged)
            {
                _shadersLogged = true;
                var names = Resources.FindObjectsOfTypeAll<Shader>().Select(sh => sh.name).Distinct().OrderBy(n => n).ToArray();
                _log.LogInfo("Shaders loaded in game (" + names.Length + "): " + string.Join(", ", names));
            }
            if (_opaque == null) throw new InvalidOperationException("No usable shader found; see BepInEx log for the available list.");
        }

        /// <summary>Texture onto both the URP (_BaseMap) and legacy (_MainTex) slots.</summary>
        public static void SetTex(Material m, Texture t)
        {
            if (m.HasProperty("_BaseMap")) m.SetTexture("_BaseMap", t);
            if (m.HasProperty("_MainTex")) m.SetTexture("_MainTex", t);
            if (!m.HasProperty("_BaseMap") && !m.HasProperty("_MainTex")) m.mainTexture = t;
        }

        /// <summary>White, matte, and (for masked textures) alpha-tested, in URP's and the legacy property names.</summary>
        /// <summary>How masked textures and sprites are drawn: "ui" (UI/Default, alpha-clipped; default), "blend" (URP Unlit
        /// as a transparent surface), "clip" (URP Unlit alpha clip; black backgrounds where its variant is stripped).</summary>
        public static string MaskedShader = "ui";

        public static void SetupMaterial(Material m, bool masked)
        {
            if (m.HasProperty("_BaseColor")) m.SetColor("_BaseColor", Color.white);
            if (m.HasProperty("_Color")) m.SetColor("_Color", Color.white);
            if (m.HasProperty("_Smoothness")) m.SetFloat("_Smoothness", 0f);
            if (m.HasProperty("_Glossiness")) m.SetFloat("_Glossiness", 0f);
            if (m.HasProperty("_Metallic")) m.SetFloat("_Metallic", 0f);
            if (!masked) return;
            string sh = m.shader != null ? m.shader.name : "";
            if (sh == "UI/Default" || sh == "Sprites/Default")
            {
                m.EnableKeyword("UNITY_UI_ALPHACLIP");          // discard the transparent pixels (multi_compile: always built)
                m.SetFloat("unity_GUIZTestMode", 4f);          // LessEqual: hidden behind walls (a Canvas normally sets this)
                if (m.HasProperty("_ColorMask")) m.SetFloat("_ColorMask", 15f);
                if (m.HasProperty("_StencilComp")) m.SetFloat("_StencilComp", 8f);
                m.SetOverrideTag("RenderType", "Transparent");
                m.renderQueue = (int)UnityEngine.Rendering.RenderQueue.Transparent; // no depth write: sorted back to front
                return;
            }
            if (m.HasProperty("_Surface") && (MaskedShader ?? "").Trim().ToLowerInvariant() == "blend")
            {
                m.SetFloat("_Surface", 1f); m.SetFloat("_Blend", 0f);
                if (m.HasProperty("_SrcBlend")) m.SetFloat("_SrcBlend", (float)UnityEngine.Rendering.BlendMode.SrcAlpha);
                if (m.HasProperty("_DstBlend")) m.SetFloat("_DstBlend", (float)UnityEngine.Rendering.BlendMode.OneMinusSrcAlpha);
                if (m.HasProperty("_SrcBlendAlpha")) m.SetFloat("_SrcBlendAlpha", (float)UnityEngine.Rendering.BlendMode.One);
                if (m.HasProperty("_DstBlendAlpha")) m.SetFloat("_DstBlendAlpha", (float)UnityEngine.Rendering.BlendMode.OneMinusSrcAlpha);
                if (m.HasProperty("_ZWrite")) m.SetFloat("_ZWrite", 0f);
                if (m.HasProperty("_Cull")) m.SetFloat("_Cull", 0f);
                m.EnableKeyword("_SURFACE_TYPE_TRANSPARENT");
                m.SetOverrideTag("RenderType", "Transparent");
                m.renderQueue = (int)UnityEngine.Rendering.RenderQueue.Transparent;
                return;
            }
            if (m.HasProperty("_Cutoff")) m.SetFloat("_Cutoff", 0.5f);
            if (m.HasProperty("_AlphaClip")) m.SetFloat("_AlphaClip", 1f);
            if (m.HasProperty("_Cull")) m.SetFloat("_Cull", 0f); // two-sided, like Doom's mid textures and sprites
            m.EnableKeyword("_ALPHATEST_ON");
            m.SetOverrideTag("RenderType", "TransparentCutout");
            m.renderQueue = (int)UnityEngine.Rendering.RenderQueue.AlphaTest;
        }

        private static Shader FindShaderLike(string part)
        {
            foreach (var sh in Resources.FindObjectsOfTypeAll<Shader>())
                if (sh.isSupported && sh.name.ToLowerInvariant().Contains(part) && !sh.name.StartsWith("Hidden/")) return sh;
            return null;
        }

        /// <summary>Picks <see cref="BlockLayer"/> (H3VR2: see <see cref="DoomLoader.Game.Rig.PickBlockLayer"/>).</summary>
        public static void PickBlockLayer(ManualLogSource log)
        {
            BlockLayer = DoomLoader.Game.Rig.PickBlockLayer();
            if (log != null) log.LogInfo("Impassable open lines (cage bars, fences): " + (BlockLayer >= 0 ? "layer " + LayerMask.LayerToName(BlockLayer) : "the level layer (H3VR2's bullet mask isn't mapped yet; they'll block shots)") + ".");
        }

        private static string Names(int mask)
        {
            var n = new List<string>();
            for (int l = 0; l < 32; l++) if ((mask & (1 << l)) != 0) n.Add(LayerMask.LayerToName(l).Length > 0 ? LayerMask.LayerToName(l) : l.ToString());
            return string.Join(",", n.ToArray());
        }

        private static Shader FindShader(params string[] names)
        {
            foreach (var n in names)
            {
                var sh = Shader.Find(n);
                if (sh != null && sh.isSupported) return sh;
            }
            // Shader.Find only sees "always included" shaders; also search everything loaded.
            var all = Resources.FindObjectsOfTypeAll<Shader>();
            foreach (var n in names)
                foreach (var sh in all)
                    if (sh.name == n && sh.isSupported) return sh;
            return null;
        }
    }

    /// <summary>Drives <see cref="LevelBuilder.Animate"/> with the time since the level was built.</summary>
    public sealed class TextureAnimator : MonoBehaviour
    {
        public LevelBuilder Builder;
        private float _start = -1f;

        private void Update()
        {
            if (Builder == null) return;
            if (_start < 0f) _start = Time.time;
            Builder.Animate(Time.time - _start);
        }
    }
}
