using System.Collections.Generic;
using UnityEngine;
using FPlayer = Footlong.Player;

namespace DoomLoader.Game
{
    /// <summary>
    /// The H3VR2 side of everything DLH3VR asked of FistVR's GM / FVRPlayerBody / FVRMovementManager.
    /// H3VR2 (the Footlong assemblies): one <see cref="Footlong.Player"/> singleton holds the head, hands, health and a
    /// kinematic character controller; <see cref="Footlong.Player.Teleport(Vector3, Vector3, bool)"/> places the body.
    /// </summary>
    public static class Rig
    {
        private static FPlayer _cached;

        /// <summary>The player, or null while a scene is loading. Footlong's Singleton&lt;T&gt;.I remembers a failed
        /// lookup, so a fresh search is made here when it says null.</summary>
        public static FPlayer Player
        {
            get
            {
                if (_cached != null) return _cached;
                var p = Footlong.Singleton<FPlayer>.I;
                if (p == null) p = Object.FindFirstObjectByType<FPlayer>();
                _cached = p;
                return p;
            }
        }

        /// <summary>Stand-in for FVRPlayerBody where copied DLH3VR code only reads <c>body.Head</c>.</summary>
        public sealed class BodyRef { public Transform Head; }
        private static readonly BodyRef _body = new BodyRef();
        /// <summary>The player as a <see cref="BodyRef"/>, or null when there's no player.</summary>
        public static BodyRef Body { get { var h = Head; if (h == null) return null; _body.Head = h; return _body; } }

        public static bool Ready { get { var p = Player; return p != null && p.Head != null; } }

        public static Transform Head { get { var p = Player; return p != null ? p.Head : null; } }

        /// <summary>The two hands (for "push the secret wall" and the like).</summary>
        public static IEnumerable<Transform> Hands
        {
            get
            {
                var p = Player;
                if (p == null) yield break;
                if (p.LeftHand != null) yield return p.LeftHand;
                if (p.RightHand != null) yield return p.RightHand;
            }
        }

        public static bool IsDead { get { var p = Player; return p != null && p.IsDead; } }

        /// <summary>Puts the player's feet at <paramref name="feet"/>, facing <paramref name="forward"/> (FVRMovementManager.TeleportToPoint).</summary>
        public static void Teleport(Vector3 feet, Vector3 forward)
        {
            var p = Player;
            if (p == null) return;
            p.Teleport(feet, forward.sqrMagnitude > 1e-6f ? forward.normalized : Vector3.forward, false);
            // Where the game's own "unstuck" / reset sends the player: the Doom start while a level is up.
            p.SetResetPoint(feet, forward.sqrMagnitude > 1e-6f ? forward.normalized : Vector3.forward);
        }

        /// <summary>Where the player's feet are: the character controller's position (Player.Teleport puts it there),
        /// else 1.6 m under the head.</summary>
        public static Vector3 Feet
        {
            get
            {
                var p = Player;
                if (p == null || p.Head == null) return Vector3.zero;
                var cc = p.CharacterController;
                var head = p.Head.position;
                if (cc != null) return new Vector3(head.x, cc.transform.position.y, head.z);
                return head - Vector3.up * 1.6f;
            }
        }

        /// <summary>
        /// Doom damage to the player (DLH3VR: FVRPlayerBody.RegisterPlayerHit with a share of the max health). 100 Doom
        /// points = the player's whole health, as in DLH3VR. Goes through Player.Damage, so the game's own hit sound,
        /// screen effect, armor (resistance) and death all apply; its difficulty scale doesn't (Doom's skill does).
        /// </summary>
        public static void HurtDoom(int doomDamage, Vector3 from)
        {
            var p = Player;
            if (p == null || doomDamage <= 0 || p.IsDead) return;
            doomDamage = DoomLoader.Unity.AmmoBox.AbsorbArmor(doomDamage);
            if (doomDamage <= 0) return;
            float max = p.MaxHealth;
            if (max <= 0f) return;
            var head = p.Head != null ? p.Head.position : from;
            var dir = head - from;
            var d = new Footlong.Damage.DamageSummary
            {
                amount = doomDamage / 100f * max,
                position = head,
                direction = dir.sqrMagnitude > 1e-6f ? dir.normalized : Vector3.forward,
                normal = dir.sqrMagnitude > 1e-6f ? -dir.normalized : Vector3.back,
            };
            try { p.Damage(d, true, true, false, true); }
            catch (System.Exception ex) { if (DoomLoader.Unity.Hud.Log != null) DoomLoader.Unity.Hud.Log.LogWarning("Player.Damage failed: " + ex.Message); }
        }

        /// <summary>Health as a Doom percentage of the normal maximum (H3VR2's own health, read live).</summary>
        public static float HealthPercent
        {
            get { var p = Player; return p != null && p.MaxHealth > 0f ? p.CurrentHealth / p.MaxHealth * 100f : 0f; }
        }

        /// <summary>Sets health to a Doom percentage (H3VR2 may cap it at its maximum: no overheal past 100%).</summary>
        public static void SetHealthPercent(float percent)
        {
            var p = Player;
            if (p != null && !p.IsDead) p.SetHealth(percent / 100f * p.MaxHealth);
        }

        public static void HealFull()
        {
            var p = Player;
            if (p != null) p.SetHealth(p.MaxHealth);
        }

        /// <summary>
        /// Layer for the level's walls and floors: one the player's character motor stands on and collides with.
        /// The masks are content data, so they're read at run time; the layer of whatever is under the player's head
        /// comes first (it's floor the player already walks on), then "Environment"/"Default" if the masks allow them.
        /// </summary>
        public static int PickWalkLayer(out string why)
        {
            int collide = ~0, ground = ~0;
            var p = Player;
            var cc = p != null ? p.CharacterController : null;
            var motor = cc != null ? cc.Motor : null;
            if (motor != null) { collide = motor.CollidableLayers.value; ground = motor.StableGroundLayers.value; }
            // Also seen by the camera, and not one of the player's own barrier / platform layers (after a grinder trip
            // the floor under you is the arrival platform, on PlayerBarrierWalkable: a level there wasn't drawn).
            var cam = Camera.main;
            int seen = cam != null ? cam.cullingMask : ~0;
            System.Func<int, bool> ok = l => l >= 0 && l < 32 && (collide & (1 << l)) != 0 && (ground & (1 << l)) != 0 && (seen & (1 << l)) != 0;
            System.Func<int, bool> plain = l =>
            {
                var n = LayerMask.LayerToName(l) ?? "";
                return n.IndexOf("Barrier", System.StringComparison.OrdinalIgnoreCase) < 0 && n.IndexOf("Player", System.StringComparison.OrdinalIgnoreCase) < 0 &&
                       n.IndexOf("Trigger", System.StringComparison.OrdinalIgnoreCase) < 0 && n.IndexOf("Ignore", System.StringComparison.OrdinalIgnoreCase) < 0;
            };

            foreach (var name in new[] { "Environment", "Default" })
            {
                int l = LayerMask.NameToLayer(name);
                if (ok(l)) { why = "named " + name; return l; }
            }
            if (p != null && p.Head != null)
            {
                RaycastHit hit;
                if (Physics.Raycast(p.Head.position, Vector3.down, out hit, 4f, collide & ground, QueryTriggerInteraction.Ignore) && ok(hit.collider.gameObject.layer) && plain(hit.collider.gameObject.layer))
                {
                    why = "the floor under the player (" + hit.collider.name + ")";
                    return hit.collider.gameObject.layer;
                }
            }
            for (int l = 0; l < 32; l++) if (ok(l) && plain(l)) { why = "first plain layer in the motor's masks"; return l; }
            for (int l = 0; l < 32; l++) if (ok(l)) { why = "first layer in the motor's masks"; return l; }
            why = motor == null ? "no character motor found; Default" : "nothing fits; Default";
            return 0;
        }

        /// <summary>Layer that stops the player but not bullets (Doom's impassable open lines: cage bars, fences).
        /// H3VR2's bullet mask isn't known here yet, so -1: those lines use the level layer and also stop shots.</summary>
        public static int PickBlockLayer() { return -1; }

        public static string LayerNames(int mask)
        {
            var n = new List<string>();
            for (int l = 0; l < 32; l++) if ((mask & (1 << l)) != 0) n.Add(LayerMask.LayerToName(l).Length > 0 ? LayerMask.LayerToName(l) : l.ToString());
            return string.Join(",", n.ToArray());
        }

        public static void Forget() { _cached = null; }
    }
}
