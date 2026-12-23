using System;
using System.Reflection;
using BepInEx.Logging;
using Footlong.Ballistics.Content;
using UnityEngine;

namespace DoomLoader.Unity
{
    /// <summary>
    /// H3VR2 freezes every bullet that leaves a box around the scene (GlobalProjectileDelete; 5000 m wide by default,
    /// a scene can have a smaller one). A Doom level outside that box stops bullets as they leave the muzzle, so the box
    /// grows to hold the level while it is up, and goes back after.
    /// </summary>
    public static class BulletArea
    {
        private const float Margin = 100f;
        private static readonly FieldInfo Settings = typeof(GlobalProjectileDelete).GetField("_freezeSetings", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);

        private static GlobalProjectileDelete _holder;
        private static Bounds _was;
        private static GameObject _own; // when the scene has no box of its own

        /// <summary>The box in use, or null when it can't be read.</summary>
        public static Bounds? Current { get { return _holder != null ? Read(_holder) : null; } }

        public static void Hold(Transform level, ManualLogSource log)
        {
            try
            {
                if (_holder == null)
                {
                    _holder = UnityEngine.Object.FindFirstObjectByType<GlobalProjectileDelete>();
                    if (_holder == null)
                    {
                        _own = new GameObject("DoomBulletArea");
                        _holder = _own.AddComponent<GlobalProjectileDelete>();
                    }
                    var b = Read(_holder);
                    if (b == null) { _holder = null; log.LogWarning("The box bullets fly in can't be read; shots may vanish in the Doom level."); return; }
                    _was = b.Value;
                }
                Physics.SyncTransforms();
                var wide = _was;
                bool outside = false;
                foreach (var c in level.GetComponentsInChildren<Collider>())
                {
                    if (!c.enabled) continue;
                    var cb = c.bounds;
                    cb.Expand(Margin * 2f);
                    if (!_was.Contains(cb.min) || !_was.Contains(cb.max)) outside = true;
                    wide.Encapsulate(cb);
                }
                _holder.SetBounds(wide);
                log.LogInfo("Bullets fly in a box of " + wide.size.ToString("0") + " m around " + wide.center.ToString("0") + (outside ? " (the scene's own, " + _was.size.ToString("0") + " m around " + _was.center.ToString("0") + ", didn't hold the level)." : "."));
            }
            catch (Exception ex) { log.LogWarning("Bullet area: " + ex.Message); }
        }

        /// <summary>The level is gone: the scene's own box again.</summary>
        public static void Release()
        {
            try { if (_holder != null) _holder.SetBounds(_was); } catch (Exception) { }
            Forget();
        }

        /// <summary>The scene is gone: the next one sets its own box.</summary>
        public static void Forget()
        {
            if (_own != null) UnityEngine.Object.Destroy(_own);
            _own = null;
            _holder = null;
        }

        private static Bounds? Read(GlobalProjectileDelete g)
        {
            var s = Settings != null ? Settings.GetValue(g) : null;
            var f = s != null ? s.GetType().GetField("Bounds") : null;
            return f != null ? (Bounds?)(Bounds)f.GetValue(s) : null;
        }
    }
}
