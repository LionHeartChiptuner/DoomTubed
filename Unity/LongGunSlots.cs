using System;
using System.Collections.Generic;
using BepInEx.Logging;
using DoomLoader.Game;
using Footlong;
using Footlong.Content;
using HarmonyLib;
using UnityEngine;

namespace DoomLoader.Unity
{
    /// <summary>
    /// More places for long guns. H3VR2 gives the player one: "Pocket Sling", an ExtraLarge <see cref="Pocket"/> behind the
    /// right shoulder. These are copies of it at the hips and the small of the back, there while a Doom map is. They are
    /// listed with the player's own pockets, so the game weighs, saves and clears them like the sling.
    /// </summary>
    public class LongGunSlots : MonoBehaviour
    {
        public const int Max = 4;
        public ManualLogSource Log;
        /// <summary>How many slots there should be now (0 = none).</summary>
        public Func<int> Wanted = () => 0;

        /// <summary>From the head, turned with the body: x right, y up, z ahead. Clear of the sling (its box ends 0.3 m under
        /// the head), the ammo box and each other, since a hand takes the nearest pocket.</summary>
        private static readonly Vector3[] Places =
        {
            new Vector3(-0.34f, -0.62f, -0.02f), // left hip
            new Vector3(0.34f, -0.62f, -0.02f),  // right hip
            new Vector3(-0.17f, -0.62f, -0.40f), // back, left
            new Vector3(0.17f, -0.62f, -0.40f),  // back, right
        };
        private static readonly Vector3 Size = new Vector3(0.26f, 0.26f, 0.26f);
        /// <summary>A stored gun hangs with its barrel down and forward however it was held when let go.</summary>
        private static readonly Quaternion Hang = Quaternion.Euler(-35f, 0f, 0f); // a gun's own pocket pose is barrel straight down
        private static readonly AccessTools.FieldRef<Pocket, bool> ShowContents = AccessTools.FieldRefAccess<Pocket, bool>("showContents"), KeepRotation = AccessTools.FieldRefAccess<Pocket, bool>("_allowRotation");

        private static readonly List<Pocket> _slots = new List<Pocket>();
        private readonly List<GameObject> _markers = new List<GameObject>();
        private Mesh _boxLines;
        private Material _mat;

        public IList<Pocket> Slots { get { return _slots; } }

        /// <summary>For TubeMod.TryPatch.</summary>
        public static void Install(Harmony h)
        {
            var all = AccessTools.Method(typeof(Player.InherentPockets), "AllPockets");
            var fits = AccessTools.Method(typeof(Pocket), "IsCompatible", new[] { typeof(Storable) });
            if (all == null || fits == null) throw new MissingMethodException("Player.InherentPockets.AllPockets / Pocket.IsCompatible");
            h.Patch(all, postfix: new HarmonyMethod(typeof(LongGunSlots), "AfterAllPockets"));
            h.Patch(fits, postfix: new HarmonyMethod(typeof(LongGunSlots), "AfterIsCompatible"));
        }

        private static void AfterAllPockets(ref IEnumerable<Pocket> __result)
        {
            if (_slots.Count > 0) __result = WithSlots(__result);
        }

        private static IEnumerable<Pocket> WithSlots(IEnumerable<Pocket> own)
        {
            foreach (var p in own) yield return p;
            foreach (var p in _slots.ToArray()) if (p != null) yield return p;
        }

        /// <summary>Long guns only: a magazine or pistol let go at the hip goes to the belt or the floor as before.</summary>
        private static void AfterIsCompatible(Pocket __instance, Storable storable, ref bool __result)
        {
            if (__result && _slots.Count > 0 && _slots.Contains(__instance)) __result = IsLong(storable);
        }

        public static bool IsLong(Storable s)
        {
            return s != null && s.GetPocketSize() >= PocketSize.Large && s.GetComponentInChildren<FirearmBase>(true) != null;
        }

        private void Update()
        {
            _slots.RemoveAll(p => p == null); // went with the player's old scene
            var player = Rig.Player;
            var sling = player != null && player.pockets != null ? player.pockets.rifleSling : null;
            int want = sling != null && player.Torso != null ? Mathf.Clamp(Wanted(), 0, Max) : 0;
            while (_slots.Count > want) Take(_slots.Count - 1);
            while (_slots.Count < want) if (!Add(sling, player.Torso, _slots.Count)) break;
            UpdateMarkers(player);
        }

        private bool Add(Pocket sling, Transform torso, int i)
        {
            try
            {
                var go = Instantiate(sling.gameObject, torso, false);
                go.name = "Doom Long Gun Slot " + (i + 1);
                foreach (Transform child in go.transform) Destroy(child.gameObject); // a copy of the gun now on the sling
                go.transform.localPosition = Places[i];
                go.transform.localRotation = Hang;
                var box = go.GetComponent<BoxCollider>();
                box.center = Vector3.zero;
                box.size = Size;
                var p = go.GetComponent<Pocket>();
                KeepRotation(p) = false;
                ShowContents(p) = true; // the sling hides its gun: it is out of sight anyway
                p.tag = "DoomLongGun" + (i + 1);
                _slots.Add(p);
                if (_slots.Count == 1) Log.LogInfo("Extra long gun slots on the body: hips, then the small of the back.");
                return true;
            }
            catch (Exception ex) { Log.LogError("Long gun slot: " + ex); Wanted = () => 0; return false; }
        }

        /// <summary>Removes a slot; a gun in it is put on the floor in front of the player.</summary>
        private void Take(int i)
        {
            var p = _slots[i];
            _slots.RemoveAt(i);
            if (p == null) return;
            var gun = p.GetMainStored();
            p.SetHarnessed(null);
            if (gun != null)
            {
                p.Remove(gun);
                var head = Rig.Head;
                if (head != null)
                {
                    var ahead = Vector3.ProjectOnPlane(head.forward, Vector3.up).normalized;
                    var at = Rig.Feet + ahead * (0.6f + 0.15f * i) + Vector3.up * 0.4f;
                    gun.transform.position = at;
                    var rb = gun.interactable != null ? gun.interactable.Rigidbody : null;
                    if (rb != null) { rb.position = at; rb.linearVelocity = Vector3.zero; rb.angularVelocity = Vector3.zero; }
                }
            }
            Destroy(p.gameObject);
        }

        /// <summary>An outline at each free slot while a hand holds a long gun near it: the sling has no picture either, but
        /// everyone knows where a shoulder is.</summary>
        private void UpdateMarkers(Player player)
        {
            while (_markers.Count < _slots.Count) _markers.Add(NewMarker());
            for (int i = 0; i < _markers.Count; i++)
            {
                bool on = i < _slots.Count && !_slots[i].Occupied && (Near(player.LeftInteractionHand, _slots[i]) || Near(player.RightInteractionHand, _slots[i]));
                if (_markers[i] == null) { _markers[i] = NewMarker(); }
                if (_markers[i].activeSelf != on) _markers[i].SetActive(on);
                if (on) _markers[i].transform.SetPositionAndRotation(_slots[i].transform.position, _slots[i].transform.rotation);
            }
        }

        private static bool Near(InteractionHand hand, Pocket slot)
        {
            return hand != null && hand.HoldingStorable != null && (hand.transform.position - slot.transform.position).sqrMagnitude < 0.45f * 0.45f && IsLong(hand.HoldingStorable);
        }

        private GameObject NewMarker()
        {
            if (_boxLines == null)
            {
                var v = new Vector3[8];
                for (int i = 0; i < 8; i++) v[i] = Vector3.Scale(Size * 0.5f, new Vector3((i & 1) * 2 - 1, (i >> 1 & 1) * 2 - 1, (i >> 2) * 2 - 1));
                var c = new Color[8];
                for (int i = 0; i < 8; i++) c[i] = new Color(1f, 0.75f, 0.2f, 0.8f);
                _boxLines = new Mesh { name = "DoomLongGunSlot", vertices = v, colors = c };
                _boxLines.SetIndices(new[] { 0, 1, 2, 3, 4, 5, 6, 7, 0, 2, 1, 3, 4, 6, 5, 7, 0, 4, 1, 5, 2, 6, 3, 7 }, MeshTopology.Lines, 0);
                _mat = new Material(Shader.Find("UI/Default"));
                _mat.SetFloat("unity_GUIZTestMode", 4f);
            }
            var go = new GameObject("DoomLongGunSlotMarker");
            DontDestroyOnLoad(go);
            go.AddComponent<MeshFilter>().sharedMesh = _boxLines;
            go.AddComponent<MeshRenderer>().sharedMaterial = _mat;
            go.SetActive(false);
            return go;
        }
    }
}
