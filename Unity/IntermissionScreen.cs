using System;
using System.Collections.Generic;
using DoomLoader.Doom;
using DoomLoader.Game;
using UnityEngine;

namespace DoomLoader.Unity
{
    /// <summary>
    /// Shows Doom's intermission in VR (ported from DLH3VR): the level is hidden, you stand in the dark facing a big 4:3 screen (about
    /// 3.2 x 2.4 m, 2.5 m away) that shows the 320x200 intermission frame at Doom's 35 tics a second. Pulling either
    /// trigger is Doom's "press fire": it finishes the count, then moves on to "ENTERING", which ends the screen.
    /// </summary>
    public sealed class IntermissionScreen : MonoBehaviour
    {
        private IntermissionView _view;
        private Action _onDone;
        private GameObject _root;
        private Texture2D _tex;
        private float _acc, _shownAt;
        private readonly List<Renderer> _hidden = new List<Renderer>();

        public bool Showing { get { return _view != null; } }

        public void Show(IntermissionView view, Transform hideLevel, Action onDone)
        {
            Close(false);
            _view = view; _onDone = onDone; _acc = 0f; _shownAt = Time.time;

            // Hide the level (Doom's intermission is the whole screen); its colliders stay, so you don't fall.
            _hidden.Clear();
            if (hideLevel != null)
                foreach (var r in hideLevel.GetComponentsInChildren<Renderer>())
                    if (r.enabled) { r.enabled = false; _hidden.Add(r); }

            var head = Rig.Head;
            var eye = head != null ? head.position : Vector3.zero;
            var fwd = head != null ? Vector3.ProjectOnPlane(head.forward, Vector3.up) : Vector3.forward;
            if (fwd.sqrMagnitude < 1e-4f) fwd = Vector3.forward;
            fwd.Normalize();

            _root = new GameObject("DoomIntermission");
            _root.transform.position = eye;
            _root.transform.rotation = Quaternion.LookRotation(fwd, Vector3.up);

            // A dark surround so the skybox and the host scene don't show.
            var curtain = new GameObject("Curtain");
            curtain.transform.SetParent(_root.transform, false);
            curtain.AddComponent<MeshFilter>().sharedMesh = InsideOutSphere(6f);
            var cr = curtain.AddComponent<MeshRenderer>();
            cr.sharedMaterial = AmmoBox.ColorMaterial(Color.black);
            cr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;

            // The screen: Doom's 320x200 shown at 4:3 (its pixels are 1.2 tall), facing you.
            _tex = new Texture2D(IntermissionView.W, IntermissionView.H, UnityEngine.TextureFormat.RGBA32, false) { filterMode = UnityEngine.FilterMode.Point, wrapMode = UnityEngine.TextureWrapMode.Clamp };
            var screen = new GameObject("Screen");
            screen.transform.SetParent(_root.transform, false);
            screen.transform.localPosition = new Vector3(0f, 0f, 2.5f);
            screen.transform.localScale = new Vector3(3.2f, 2.4f, 1f);
            var quad = new Mesh { name = "DoomIntermissionQuad" };
            quad.vertices = new[] { new Vector3(-0.5f, -0.5f, 0), new Vector3(-0.5f, 0.5f, 0), new Vector3(0.5f, 0.5f, 0), new Vector3(0.5f, -0.5f, 0) };
            quad.uv = new[] { new Vector2(0, 0), new Vector2(0, 1), new Vector2(1, 1), new Vector2(1, 0) };
            quad.triangles = new[] { 0, 1, 2, 0, 2, 3 }; // front faces -Z: toward you
            quad.RecalculateBounds();
            screen.AddComponent<MeshFilter>().sharedMesh = quad;
            var sr = screen.AddComponent<MeshRenderer>();
            sr.sharedMaterial = AmmoBox.TexMaterial(_tex);
            sr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;

            Present();
        }

        private void Update()
        {
            if (_view == null) return;
            // Doom's fire: either trigger (ignoring the first moment, so the shot that ended the level doesn't skip it).
            if (Time.time - _shownAt > 0.5f && TriggerPressed()) Play(_view.Accelerate());

            _acc += Time.deltaTime;
            int ticks = 0;
            while (_acc >= 1f / 35f && ticks < 8) { _acc -= 1f / 35f; ticks++; Play(_view.Tick()); }
            if (ticks > 0) Present();
            if (_view.Done) Close(true);
        }

        private static bool _triggerWas = true;
        private static bool TriggerPressed()
        {
            bool down = false;
            try
            {
                var input = Footlong.Singleton<Footlong.Input>.I;
                down = input != null && (input.GetButtonRaw(Footlong.Input.XRKeyCode.Trigger, Footlong.Input.XRHand.Left) ||
                                         input.GetButtonRaw(Footlong.Input.XRKeyCode.Trigger, Footlong.Input.XRHand.Right));
            }
            catch (Exception) { }
            bool pressed = down && !_triggerWas; // rising edge: Doom's "press fire"
            _triggerWas = down;
            return pressed;
        }

        private static void Play(List<string> sounds)
        {
            var head = Rig.Head;
            if (head == null) return;
            foreach (var s in sounds) DoomSfx.Play(s, head.position, 1f);
        }

        private void Present()
        {
            var top = _view.Render();
            // Unity's rows go bottom-up.
            var px = new Color32[IntermissionView.W * IntermissionView.H];
            for (int y = 0; y < IntermissionView.H; y++)
            {
                int src = y * IntermissionView.W * 4, dst = (IntermissionView.H - 1 - y) * IntermissionView.W;
                for (int x = 0; x < IntermissionView.W; x++, src += 4)
                    px[dst + x] = new Color32(top[src], top[src + 1], top[src + 2], 255);
            }
            _tex.SetPixels32(px);
            _tex.Apply(false, false);
        }

        /// <summary>Ends the screen. <paramref name="done"/>: it ran its course (calls back); otherwise it was cut short.</summary>
        public void Close(bool done)
        {
            foreach (var r in _hidden) if (r != null) r.enabled = true;
            _hidden.Clear();
            if (_root != null) Destroy(_root);
            if (_tex != null) Destroy(_tex);
            _root = null; _tex = null;
            var cb = _onDone;
            _view = null; _onDone = null;
            if (done && cb != null) cb();
        }

        private static Mesh InsideOutSphere(float radius)
        {
            var src = GameObject.CreatePrimitive(PrimitiveType.Sphere);
            var m = UnityEngine.Object.Instantiate(src.GetComponent<MeshFilter>().sharedMesh);
            Destroy(src);
            var v = m.vertices;
            for (int i = 0; i < v.Length; i++) v[i] *= radius * 2f; // the primitive is 1 m across
            m.vertices = v;
            var t = m.triangles;
            for (int i = 0; i < t.Length; i += 3) { int k = t[i]; t[i] = t[i + 1]; t[i + 1] = k; }
            m.triangles = t;
            m.RecalculateNormals(); m.RecalculateBounds();
            return m;
        }
    }
}
