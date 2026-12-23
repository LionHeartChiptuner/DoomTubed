using System.Collections.Generic;
using UnityEngine;

namespace DoomLoader.Unity
{
    /// <summary>Doom's pickup / "you need a key" messages: in Doom's font on the ammo box's lid (<see cref="Shown"/>),
    /// and in the BepInEx log.</summary>
    public static class Hud
    {
        public static BepInEx.Logging.ManualLogSource Log;
        public static System.Action<string> Shown;
        private static string _last; private static float _lastAt = -10f;

        public static void Message(string text)
        {
            if (text == _last && Time.time - _lastAt < 2f) return;
            _last = text; _lastAt = Time.time;
            if (Log != null) Log.LogMessage(text);
            var s = Shown; if (s != null) s(text);
        }
    }

    /// <summary>Hits on the level's walls / floors (DLH3VR: decals, switches). Marker for now.</summary>
    public sealed class LevelSurface : MonoBehaviour { }
}
