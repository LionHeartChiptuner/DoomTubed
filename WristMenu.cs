using System;
using BepInEx.Configuration;
using DoomLoader.Unity;
using Footlong;
using TubeKit;
using UnityEngine;

namespace DoomLoader
{
    /// <summary>Doom's buttons on the wrist menu's MODS tab (TubeKit), and Doom's movement speed.</summary>
    public partial class Plugin
    {
        private ConfigEntry<float> _moveSpeed;
        private ConfigEntry<bool> _wristButtons;
        private static readonly float[] SpeedSteps = { 1f, 1.25f, 1.5f, 1.75f, 2f, 2.5f, 3f };

        private LocomotionController _loco;
        private float _baseWalk = -1f, _baseSprint = -1f;

        // ------------------------------------------------------------------ wrist menu

        private void AddWristButtons()
        {
            Func<bool> on = () => _wristButtons.Value, playing = () => _wristButtons.Value && _level != null;
            Wrist("LoadMap", "Load Doom Map", 0, () => _wristButtons.Value && _level == null, () => LoadMap(_mapName.Value));
            Wrist("Restart", "Restart Doom Map", 1, playing, TeleportToStart);
            Wrist("NextMap", "Next Doom Map", 2, playing, () => ExitLevel(false));
            Wrist("Speed", "Doom Speed", 3, on, CycleSpeed);
            Wrist("Remove", "Remove Doom Map", 4, playing, RemoveLevel);
            Wrist("ExitToHub", "Exit Doom", 5, playing, ExitToHub);
            _wristButtons.SettingChanged += (s, a) => _mod.WristMenu.Refresh();
        }

        private void Wrist(string id, string name, int order, Func<bool> when, Action act)
        {
            _mod.WristMenu.AddButton(new WristButtonDefinition
            {
                Id = id, Name = name, Order = order, AvailableWhen = when,
                ShowIn = WristButtonPlaces.Everywhere,
                Press = WristButtonAction.Run(_ => act()),
            });
        }

        // ------------------------------------------------------------------ speed

        /// <summary>Keeps the locomotion speeds at the game's times the multiplier while a level is loaded, and puts the
        /// game's back otherwise (also after a scene change gives a new controller).</summary>
        private void UpdateSpeed()
        {
            LocomotionController lc = null;
            try { var p = Singleton<Player>.I; if (p != null) lc = p.LocomotionController; } catch (Exception) { }
            if (lc != _loco)
            {
                _loco = lc;
                _baseWalk = lc != null ? lc.walkSpeed : -1f;
                _baseSprint = lc != null ? lc.sprintSpeed : -1f;
            }
            if (_loco == null || _baseWalk <= 0f) return;
            float m = _level != null ? Mathf.Clamp(_moveSpeed.Value, 0.5f, 4f) : 1f;
            float w = _baseWalk * m, s = _baseSprint * m;
            if (!Mathf.Approximately(_loco.walkSpeed, w)) _loco.walkSpeed = w;
            if (!Mathf.Approximately(_loco.sprintSpeed, s)) _loco.sprintSpeed = s;
        }

        private void CycleSpeed()
        {
            _moveSpeed.Value = SpeedSteps[(Nearest(SpeedSteps, _moveSpeed.Value) + 1) % SpeedSteps.Length];
            Hud.Message("Movement speed x" + _moveSpeed.Value.ToString("0.##"));
        }
    }
}
