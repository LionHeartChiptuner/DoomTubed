using System.Collections.Generic;
using DoomLoader.Doom;
using DoomLoader.Game;
using UnityEngine;

namespace DoomLoader.Unity
{
    /// <summary>
    /// A Doom door sector's moving ceiling.
    ///  * Manual doors (DR/D1): open when your head comes near a trigger line (secret ones: when a hand pushes the wall),
    ///    wait, then close unless someone is in the way. Monsters open plain ones too.
    ///  * Remote doors: driven by switches / walk-over lines through <see cref="Remote"/> (open, open-wait-close,
    ///    close, close-wait-open).
    /// </summary>
    public sealed class DoorController : MonoBehaviour
    {
        private enum State { Closed, Opening, Open, Closing }

        public DoorInfo Door;
        public float MetersPerUnit;
        public float UseRange = 1.2f;
        public float TouchRange = 0.15f; // a hand this close to a secret door's wall opens it
        public bool RequireKeys;
        public BepInEx.Logging.ManualLogSource Log;

        /// <summary>The player's keys (set by the ammo system).</summary>
        public static DoomPlayerStatus Player;
        private float _nextNoWay;

        private readonly List<Vector3> _lineA = new List<Vector3>();
        private readonly List<Vector3> _lineB = new List<Vector3>();
        private readonly List<bool> _secret = new List<bool>();
        private Bounds _area; // world-space footprint of the door sector, slightly padded
        private State _state;
        private float _height;      // current ceiling in doom units
        private float _waitUntil;
        private float _reopenAt = -1f;
        private bool _stayOpen;
        private float _speed;
        private const float WaitSeconds = 150f / 35f;     // VDOORWAIT
        private const float CloseWaitSeconds = 30f;        // close-wait-open doors

        /// <summary>Plain (non-key) manual doors with at least one non-secret trigger line.</summary>
        public bool MonstersCanOpen
        {
            get
            {
                if (Door == null || Door.Key != DoorKey.None) return false;
                foreach (int li in Door.TriggerLines) if (!Door.SecretLines.Contains(li)) return true;
                return false;
            }
        }

        public void Init(DoomMap map, Transform levelRoot)
        {
            _height = Door.InitialCeiling;
            _state = Door.InitialCeiling > Door.FloorHeight + 0.5f ? State.Open : State.Closed;
            _stayOpen = true; // a door that starts open stays open until something closes it
            _speed = Door.Speed;
            bool first = true;
            foreach (int li in Door.TriggerLines)
            {
                var l = map.Linedefs[li];
                _secret.Add(Door.SecretLines.Contains(li));
                _lineA.Add(levelRoot.TransformPoint(ToLocal(map.Vertices[l.V1])));
                _lineB.Add(levelRoot.TransformPoint(ToLocal(map.Vertices[l.V2])));
            }
            foreach (var l in map.Linedefs)
            {
                bool touches = (l.Front >= 0 && map.Sidedefs[l.Front].Sector == Door.Sector) ||
                               (l.Back >= 0 && map.Sidedefs[l.Back].Sector == Door.Sector);
                if (!touches) continue;
                foreach (int vi in new[] { l.V1, l.V2 })
                {
                    var p = levelRoot.TransformPoint(ToLocal(map.Vertices[vi]));
                    if (first) { _area = new Bounds(p, Vector3.zero); first = false; }
                    else _area.Encapsulate(p);
                }
            }
            _area.Expand(new Vector3(0.6f, 1000f, 0.6f));
        }

        private Vector3 ToLocal(Vertex v)
        {
            return new Vector3((float)v.X * MetersPerUnit, 0f, (float)v.Y * MetersPerUnit); // height irrelevant for horizontal checks
        }

        // ------------------------------------------------------------------ remote control

        /// <summary>Switch / walk-over action. Returns false if it changed nothing.</summary>
        public bool Remote(DoorAction action, float speed)
        {
            _speed = speed > 0 ? speed : Door.Speed;
            switch (action)
            {
                case DoorAction.OpenStay:
                    _stayOpen = true; _reopenAt = -1f;
                    if (_state == State.Open || _state == State.Opening) return false;
                    StartOpening();
                    return true;
                case DoorAction.OpenWaitClose:
                    _stayOpen = false; _reopenAt = -1f;
                    if (_state == State.Open) { _waitUntil = Time.time + WaitSeconds; return false; }
                    if (_state != State.Opening) StartOpening();
                    return true;
                case DoorAction.Close:
                case DoorAction.CloseWaitOpen:
                    _reopenAt = action == DoorAction.CloseWaitOpen ? 0f : -1f; // 0 = arm the timer once fully closed
                    if (_state == State.Closed || _state == State.Closing) return false;
                    StartClosing();
                    return true;
            }
            return false;
        }

        private void StartOpening()
        {
            _state = State.Opening;
            DoomSfx.Play(_speed > 100f ? "DSBDOPN" : "DSDOROPN", SoundPos(), 0.9f);
        }

        private void StartClosing()
        {
            _state = State.Closing;
            DoomSfx.Play(_speed > 100f ? "DSBDCLS" : "DSDORCLS", SoundPos(), 0.9f);
        }

        private Vector3 SoundPos()
        {
            var c = _area.center;
            return new Vector3(c.x, transform.position.y + _height * MetersPerUnit, c.z);
        }

        // ------------------------------------------------------------------ update

        private void Update()
        {
            var headT = Rig.Head;
            if (headT == null) return;
            Vector3 head = headT.position;

            switch (_state)
            {
                case State.Closed:
                    bool used = PlayerUses(head);
                    if ((used && KeyOk()) || MonsterUses()) { _stayOpen = Door.StayOpen; StartOpening(); }
                    else if (used && !KeyOk()) Locked();
                    else if (_reopenAt > 0f && Time.time >= _reopenAt) { _reopenAt = -1f; _stayOpen = true; StartOpening(); }
                    break;
                case State.Closing:
                    if ((PlayerUses(head) && KeyOk()) || MonsterUses()) { _stayOpen = Door.StayOpen; StartOpening(); }
                    else if (_area.Contains(head) || MonsterInside()) StartOpening(); // doors back off instead of crushing
                    else if (Move(Door.FloorHeight))
                    {
                        _state = State.Closed;
                        if (_reopenAt == 0f) _reopenAt = Time.time + CloseWaitSeconds;
                        RaiseChanged();
                    }
                    break;
                case State.Opening:
                    if (Move(Door.OpenCeiling)) { _state = State.Open; _waitUntil = Time.time + WaitSeconds; RaiseChanged(); }
                    break;
                case State.Open:
                    if (_stayOpen) break;
                    if (_area.Contains(head) || NearTrigger(head) || MonsterInside() || MonsterUses()) _waitUntil = Time.time + WaitSeconds;
                    else if (Time.time >= _waitUntil) StartClosing();
                    break;
            }
        }

        private bool Move(float target)
        {
            _height = Mathf.MoveTowards(_height, target, _speed * Time.deltaTime);
            var p = transform.localPosition;
            p.y = (_height - Door.InitialCeiling) * MetersPerUnit;
            transform.localPosition = p;
            return Mathf.Approximately(_height, target);
        }

        private bool KeyOk()
        {
            if (Door.Key == DoorKey.None || !RequireKeys) return true;
            return Player != null && Player.HasKey(Door.Key);
        }

        /// <summary>Doom's "no way" grunt and message when you try a door you lack the key for.</summary>
        private void Locked()
        {
            if (Time.time < _nextNoWay) return;
            _nextNoWay = Time.time + 2.5f;
            DoomSfx.Play("DSNOWAY", SoundPos());
            Hud.Message("You need a " + KeyDef.ColorName(Door.Key) + " key to open this door");
        }

        /// <summary>Plain doors open as you walk up; secret doors (they look like wall) only when a hand pushes on them.</summary>
        private bool PlayerUses(Vector3 head)
        {
            for (int i = 0; i < _lineA.Count; i++)
            {
                if (!_secret[i]) { if (DistXZ(head, _lineA[i], _lineB[i]) < UseRange) return true; continue; }
                foreach (var h in Rig.Hands)
                    if (h != null && DistXZ(h.position, _lineA[i], _lineB[i]) < TouchRange) return true;
            }
            return false;
        }

        /// <summary>Doom monsters open plain (non-key, non-secret) manual doors they walk up to.</summary>
        private bool MonsterUses()
        {
            if (Door.Key != DoorKey.None || _lineA.Count == 0) return false;
            foreach (var p in MonsterManager.LivePositions())
                for (int i = 0; i < _lineA.Count; i++)
                    if (!_secret[i] && DistXZ(p, _lineA[i], _lineB[i]) < UseRange) return true;
            return false;
        }

        private bool MonsterInside()
        {
            foreach (var p in MonsterManager.LivePositions())
                if (_area.Contains(p)) return true;
            return false;
        }

        /// <summary>The door's ceiling height right now, in Doom units.</summary>
        public float CurrentCeiling { get { return _height; } }

        /// <summary>Shut (a wall), as opposed to open or on its way.</summary>
        public bool IsClosed { get { return _height <= Door.FloorHeight + 1f; } }

        /// <summary>A door finished opening or closing (monsters' NavMesh is rebuilt for doors they can't open themselves).</summary>
        public static event System.Action<DoorController> Changed;
        private void RaiseChanged() { var h = Changed; if (h != null) h(this); }

        private bool NearTrigger(Vector3 p)
        {
            for (int i = 0; i < _lineA.Count; i++)
                if (DistXZ(p, _lineA[i], _lineB[i]) < UseRange) return true;
            return false;
        }

        private static float DistXZ(Vector3 p, Vector3 a, Vector3 b)
        {
            var ab = new Vector2(b.x - a.x, b.z - a.z);
            var ap = new Vector2(p.x - a.x, p.z - a.z);
            float t = ab.sqrMagnitude > 1e-6f ? Mathf.Clamp01(Vector2.Dot(ap, ab) / ab.sqrMagnitude) : 0f;
            return (ap - ab * t).magnitude;
        }
    }
}

