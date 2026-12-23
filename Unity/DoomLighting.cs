using System;
using System.Collections.Generic;
using BepInEx.Logging;
using DoomLoader.Doom;
using DoomLoader.Game;
using UnityEngine;
using UnityEngine.Rendering;

namespace DoomLoader.Unity
{
    /// <summary>
    /// Lighting for H3VR2's lit things (your hands, guns, magazines) while you're in a Doom level. The level itself is
    /// unlit (the WAD's sector light is baked into its textures), but it's built kilometers from the host scene's rooms,
    /// outside its baked light probes and reflection probes, so lit objects there came out nearly black.
    /// While a level is up this:
    /// - adds a realtime directional light (no shadows) and makes it the scene's sun;
    /// - replaces the ambient light with a flat one;
    /// - has the player's and items' renderers use that ambient light instead of the scene's far-away light probes;
    /// - sets both from the light level of the Doom sector you stand in, so you're dark in a dark room and lit in a bright one.
    /// Everything is put back when the level goes.
    /// </summary>
    public sealed class DoomLighting : MonoBehaviour
    {
        public ManualLogSource Log;
        /// <summary>Overall strength (config Visuals.ItemLight). 1 = a sector at full light lights a gun like daylight indoors.</summary>
        public float Strength = 1f;
        /// <summary>Colormap steps the level is brightened by (Visuals.BrightnessBoost): items get the same boost.</summary>
        public int Boost;

        private Light _sun;
        private bool _active;
        private DoomMap _map;
        private LevelGeometryBuilder _builder;
        private Transform _root;
        private float _s;
        private float _level = -1f, _nextScan;

        // What the scene had, to put back.
        private Light _oldSun;
        private AmbientMode _oldMode;
        private Color _oldAmbient;
        private float _oldAmbientIntensity;
        private SphericalHarmonicsL2 _oldProbe;
        private DefaultReflectionMode _oldReflMode;
        private readonly Dictionary<Renderer, LightProbeUsage> _probeUsage = new Dictionary<Renderer, LightProbeUsage>();

        public void Begin(DoomMap map, LevelGeometryBuilder builder, Transform root, float s)
        {
            _map = map; _builder = builder; _root = root; _s = s;
            if (!_active)
            {
                _oldSun = RenderSettings.sun;
                _oldMode = RenderSettings.ambientMode;
                _oldAmbient = RenderSettings.ambientLight;
                _oldAmbientIntensity = RenderSettings.ambientIntensity;
                _oldProbe = RenderSettings.ambientProbe;
                _oldReflMode = RenderSettings.defaultReflectionMode;
                _active = true;
            }
            if (_sun == null)
            {
                var go = new GameObject("DoomLight");
                DontDestroyOnLoad(go);
                _sun = go.AddComponent<Light>();
                _sun.type = LightType.Directional;
                _sun.shadows = LightShadows.None;
                _sun.color = new Color(1f, 0.97f, 0.92f);
                _sun.renderMode = LightRenderMode.ForcePixel;
                _sun.cullingMask = ~0;
            }
            _sun.enabled = true;
            RenderSettings.sun = _sun;
            RenderSettings.ambientMode = AmbientMode.Flat;
            _level = -1f;
            Apply(SectorLevel(), true);
            Log.LogInfo("Doom lighting on: sun + flat ambient from the sector light (scene lighting restored when the level goes).");
        }

        public void End()
        {
            if (!_active) return;
            _active = false;
            if (_sun != null) _sun.enabled = false;
            RenderSettings.sun = _oldSun;
            RenderSettings.ambientMode = _oldMode;
            RenderSettings.ambientLight = _oldAmbient;
            RenderSettings.ambientIntensity = _oldAmbientIntensity;
            RenderSettings.ambientProbe = _oldProbe;
            RenderSettings.defaultReflectionMode = _oldReflMode;
            foreach (var kv in _probeUsage) if (kv.Key != null) kv.Key.lightProbeUsage = kv.Value;
            _probeUsage.Clear();
            _map = null; _builder = null; _root = null;
        }

        /// <summary>The scene changed: its lighting is gone with it; forget what to restore.</summary>
        public void SceneChanged()
        {
            _active = false;
            _probeUsage.Clear();
            if (_sun != null) _sun.enabled = false;
            _map = null; _builder = null; _root = null;
        }

        /// <summary>0..1: the light of the sector under the player's head (plus the brightness boost).</summary>
        private float SectorLevel()
        {
            var head = Rig.Head;
            if (head == null || _root == null || _map == null || _builder == null) return 0.75f;
            var local = _root.InverseTransformPoint(head.position) / _s;
            int sec = _builder.SectorAt(local.x, local.z);
            if (sec < 0 || sec >= _map.Sectors.Count) return _level >= 0f ? _level : 0.75f;
            float light = _map.Sectors[sec].Light + Boost * 8f; // a colormap step is 8 light levels
            return Mathf.Clamp01(light / 255f);
        }

        private void Apply(float level, bool snap)
        {
            _level = snap || _level < 0f ? level : Mathf.MoveTowards(_level, level, Time.deltaTime * 2f);
            float k = Mathf.Max(0.08f, _level) * Strength;
            if (_sun != null)
            {
                _sun.intensity = 1.1f * k;
                var head = Rig.Head;
                // From above and a little behind / beside the view, so what you hold in front of you is lit.
                var fwd = head != null ? head.forward : Vector3.forward; fwd.y = 0f;
                if (fwd.sqrMagnitude < 1e-4f) fwd = Vector3.forward;
                _sun.transform.rotation = Quaternion.LookRotation(fwd.normalized) * Quaternion.Euler(55f, 25f, 0f);
            }
            var amb = new Color(0.55f, 0.55f, 0.58f) * k;
            RenderSettings.ambientLight = amb;
            RenderSettings.ambientIntensity = 1f;
            var sh = new SphericalHarmonicsL2();
            sh.AddAmbientLight(amb);
            RenderSettings.ambientProbe = sh;
        }

        private void Update()
        {
            if (!_active) return;
            Apply(SectorLevel(), false);
            if (Time.time >= _nextScan) { _nextScan = Time.time + 0.5f; UseAmbient(); }
        }

        /// <summary>The player's body / hands and every item near the player: ambient light instead of the scene's
        /// light probes (out here those are extrapolated from rooms kilometers away: black).</summary>
        private void UseAmbient()
        {
            var p = Rig.Player;
            if (p != null) Mark(p.transform);
            var head = Rig.Head;
            if (head == null) return;
            foreach (var it in FindObjectsByType<Footlong.Interactable>(FindObjectsSortMode.None))
            {
                if (it == null) continue;
                if ((it.transform.position - head.position).sqrMagnitude > 60f * 60f) continue;
                var root = it.GetComponentInParent<Footlong.Serialization.SerializableObjectRoot>();
                Mark(root != null ? root.transform : it.transform);
            }
        }

        private void Mark(Transform t)
        {
            foreach (var r in t.GetComponentsInChildren<Renderer>(true))
            {
                if (r == null || r.lightProbeUsage == LightProbeUsage.Off || _probeUsage.ContainsKey(r)) continue;
                if (!(r is MeshRenderer) && !(r is SkinnedMeshRenderer)) continue; // not particles, lines or trails
                _probeUsage[r] = r.lightProbeUsage;
                r.lightProbeUsage = LightProbeUsage.Off;
            }
        }
    }
}
