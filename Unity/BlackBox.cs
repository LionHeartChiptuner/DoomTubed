using UnityEngine;

namespace DoomLoader.Unity
{
    /// <summary>The scene the Doom level stands in: a plain black room and nothing outside it. The VendO stays, in the
    /// middle of one wall. You are here only while no map is loaded.</summary>
    public sealed class BlackBox
    {
        private const float Width = 12f, Height = 5f, Thick = 0.5f;

        /// <summary>Where the player stands in the box, and the way they face (the VendO).</summary>
        public readonly Vector3 Stand, Facing;

        private Camera _camera;
        private CameraClearFlags _clearWas;
        private Color _backgroundWas;

        public BlackBox(Transform parent, UnityEngine.SceneManagement.Scene scene, Camera head, int layer)
        {
            // What the base scene keeps besides the player and its managers: only the VendO stays.
            Transform vendo = null;
            foreach (var root in scene.GetRootGameObjects())
            {
                if (root.name != "Functional Items") continue;
                foreach (Transform t in root.transform)
                    if (t.name == "VendoMK1") vendo = t; else t.gameObject.SetActive(false);
            }

            // The VendO's front is its +z.
            var front = vendo != null ? Vector3.ProjectOnPlane(vendo.forward, Vector3.up).normalized : Vector3.forward;
            var foot = vendo != null ? vendo.position : Vector3.zero;
            var turn = Quaternion.LookRotation(front);
            Stand = foot + front * 2f;
            Facing = -front;

            var go = new GameObject("DoomBlackBox") { layer = layer };
            go.transform.SetParent(parent, false);
            go.transform.SetPositionAndRotation(foot + front * (Width * 0.5f - 1.5f) + Vector3.up * Height * 0.5f, turn);
            var half = new Vector3(Width, Height, Width) * 0.5f;
            var verts = new Vector3[24]; var tris = new int[36];
            int f = 0;
            foreach (var n in new[] { Vector3.up, Vector3.down, Vector3.left, Vector3.right, Vector3.forward, Vector3.back })
            {
                var u = Mathf.Abs(n.y) > 0.5f ? Vector3.right : Vector3.up;
                var v = Vector3.Cross(n, u);
                for (int i = 0; i < 4; i++) verts[f * 4 + i] = Vector3.Scale(n + u * (i == 1 || i == 2 ? 1 : -1) + v * (i >= 2 ? 1 : -1), half);
                // seen from inside
                int b = f * 4, o = f * 6;
                tris[o] = b; tris[o + 1] = b + 2; tris[o + 2] = b + 1; tris[o + 3] = b; tris[o + 4] = b + 3; tris[o + 5] = b + 2;
                var wall = go.AddComponent<BoxCollider>();
                wall.center = Vector3.Scale(n, half + Vector3.one * Thick * 0.5f);
                wall.size = new Vector3(Mathf.Abs(n.x) > 0.5f ? Thick : Width + Thick * 2f, Mathf.Abs(n.y) > 0.5f ? Thick : Height + Thick * 2f, Mathf.Abs(n.z) > 0.5f ? Thick : Width + Thick * 2f);
                f++;
            }
            var mesh = new Mesh { name = "DoomBlackBox", vertices = verts, triangles = tris };
            mesh.RecalculateNormals(); mesh.RecalculateBounds();
            go.AddComponent<MeshFilter>().sharedMesh = mesh;
            var mr = go.AddComponent<MeshRenderer>();
            mr.sharedMaterial = AmmoBox.ColorMaterial(Color.black);
            mr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            mr.receiveShadows = false;

            // Black outside too, and enough even light to see your hands and the VendO. TubeKit puts the lighting back.
            RenderSettings.skybox = null;
            RenderSettings.fog = false;
            RenderSettings.ambientMode = UnityEngine.Rendering.AmbientMode.Flat;
            RenderSettings.ambientLight = new Color(0.5f, 0.5f, 0.5f);
            _camera = head;
            if (head != null)
            {
                _clearWas = head.clearFlags; _backgroundWas = head.backgroundColor;
                head.clearFlags = CameraClearFlags.SolidColor;
                head.backgroundColor = Color.black;
            }
        }

        /// <summary>The head camera goes on to the next scene: its own background again.</summary>
        public void Leave()
        {
            if (_camera != null) { _camera.clearFlags = _clearWas; _camera.backgroundColor = _backgroundWas; }
            _camera = null;
        }
    }
}
