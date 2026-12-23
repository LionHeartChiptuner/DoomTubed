using System.Collections.Generic;
using BepInEx.Logging;
using DoomLoader.Doom;
using DoomLoader.Game;
using UnityEngine;
using UnityEngine.AI;

namespace DoomLoader.Unity
{
    /// <summary>Marks a decoration's collider: it blocks movement and missiles, but not sight or bullets (as in Doom).</summary>
    public sealed class DoomDecoration : MonoBehaviour { }

    /// <summary>
    /// The map's scenery things as Doom sprites (pillars, lamps, torches, trees, corpses, hanging bodies), animated
    /// and turned to face you. Solid ones block like vanilla Doom (floor to ceiling) and monsters path around them.
    /// </summary>
    public sealed class Decorations : MonoBehaviour
    {
        private sealed class Item
        {
            public DecorationDef Def;
            public Transform Sprite;
            public MeshFilter Mf;
            public MeshRenderer Mr;
            public int Step = -1;
            public float Next;
            public int Light;
        }

        private readonly List<Item> _items = new List<Item>();
        private AmmoSystem _ammo;
        private SpriteIndex _sprites;
        private static readonly System.Random Rng = new System.Random();

        public static Decorations SpawnAll(DoomMap map, LevelGeometryBuilder builder, AmmoSystem ammo, SpriteIndex sprites,
                                           Transform root, float s, int layer, ManualLogSource log)
        {
            var host = new GameObject("Decorations");
            host.transform.SetParent(root, false);
            var mgr = host.AddComponent<Decorations>();
            mgr._ammo = ammo; mgr._sprites = sprites;
            int solid = 0, missingSprites = 0;

            for (int ti = 0; ti < map.Things.Count; ti++)
            {
                var t = map.Things[ti];
                DecorationDef def;
                if (!DecorationDef.ByType.TryGetValue(t.Type, out def) || !ThingFlags.Present(t.Flags)) continue;
                SpriteIndex.Entry probe;
                if (sprites == null || !sprites.TryGet(def.Sprite, def.Frames[0].Frame, 1, out probe)) { missingSprites++; continue; }
                int sec = builder.SectorAt(t.X, t.Y);
                if (sec < 0) continue;
                var S = map.Sectors[sec];
                float headroom = (S.Ceiling - S.Floor) * s;

                var go = new GameObject("Deco_" + def.Sprite + "_" + ti);
                go.layer = layer;
                go.transform.SetParent(host.transform, false);
                go.transform.localPosition = new Vector3(t.X * s, S.Floor * s, t.Y * s);

                var spr = new GameObject("Sprite");
                spr.transform.SetParent(go.transform, false);
                // Hanging things sit against the ceiling (Doom: z = ceiling - height).
                spr.transform.localPosition = new Vector3(0f, def.Hangs ? Mathf.Max(0f, headroom - def.Height * s) : 0f, 0f);
                var mf = spr.AddComponent<MeshFilter>();
                var mr = spr.AddComponent<MeshRenderer>();
                mr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                mr.receiveShadows = false;

                if (def.Solid && headroom > 0.05f)
                {
                    // Vanilla Doom things are infinitely tall: block from floor to ceiling.
                    var col = go.AddComponent<CapsuleCollider>();
                    col.radius = def.Radius * s;
                    col.height = headroom;
                    col.center = new Vector3(0f, headroom * 0.5f, 0f);
                    go.AddComponent<DoomDecoration>();
                    var obs = go.AddComponent<NavMeshObstacle>();
                    obs.shape = NavMeshObstacleShape.Capsule;
                    obs.radius = def.Radius * s;
                    obs.height = headroom;
                    obs.center = col.center;
                    obs.carving = true;
                    obs.carveOnlyStationary = true;
                    solid++;
                }

                if (!def.Hangs) ammo.AttachToFloor(go.transform); // standing scenery rides a lift; hanging things stay with the ceiling
                var item = new Item { Def = def, Sprite = spr.transform, Mf = mf, Mr = mr, Light = S.Light };
                mgr._items.Add(item);
                // Stagger animations so a row of torches doesn't flicker in lockstep.
                mgr.Advance(item, Time.time - (float)Rng.NextDouble() * 0.5f);
            }
            log.LogInfo("Placed " + mgr._items.Count + " decorations (" + solid + " solid)" + (missingSprites > 0 ? "; " + missingSprites + " skipped (sprites not in this WAD)" : "") + ".");
            return mgr;
        }

        private void Advance(Item it, float now)
        {
            it.Step = (it.Step + 1) % it.Def.Frames.Length;
            var st = it.Def.Frames[it.Step];
            it.Next = st.Tics < 0 ? float.MaxValue : now + st.Tics / 35f;
            SpriteIndex.Entry e;
            if (!_sprites.TryGet(it.Def.Sprite, st.Frame, 1, out e)) return;
            Material mat; Mesh mesh;
            if (_ammo.SpriteParts(e.Lump, st.Bright ? -1 : it.Light, out mat, out mesh, e.Flip, false, true))
            {
                it.Mf.sharedMesh = mesh;
                it.Mr.sharedMaterial = mat;
            }
        }

        private void Update()
        {
            var body = Rig.Body;
            if (body == null || body.Head == null) return;
            var eye = body.Head.position;
            float now = Time.time;
            for (int i = 0; i < _items.Count; i++)
            {
                var it = _items[i];
                if (now >= it.Next) Advance(it, now);
                AmmoSystem.Billboard(it.Sprite, eye);
            }
        }
    }
}
