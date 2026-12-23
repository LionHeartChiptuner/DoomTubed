using System.Collections.Generic;
using DoomLoader.Doom;
using UnityEngine;

namespace DoomLoader.Unity
{
    /// <summary>Plays Doom's own sound effects (DS* lumps from the WAD) as 3D one-shots.</summary>
    public static class DoomSfx
    {
        private static WadFile _wad;
        private static readonly Dictionary<string, AudioClip> Clips = new Dictionary<string, AudioClip>();
        public static float Volume = 0.8f;

        public static void Load(WadFile wad)
        {
            if (_wad == wad) return;
            _wad = wad;
            Clips.Clear();
        }

        public static AudioClip Get(string lump)
        {
            if (_wad == null) return null;
            AudioClip clip;
            if (Clips.TryGetValue(lump, out clip)) return clip;
            int rate = 11025;
            float[] pcm = null;
            try { var data = _wad.Read(lump); if (data != null) pcm = DoomSound.Decode(data, out rate); }
            catch (System.Exception) { } // a damaged sound: silent
            if (pcm != null)
            {
                clip = AudioClip.Create(lump, pcm.Length, 1, rate, false);
                clip.SetData(pcm, 0);
            }
            Clips[lump] = clip; // caches null for missing lumps
            return clip;
        }

        /// <summary>World scale, so sounds fade over Doom's distances (set by the plugin per level).</summary>
        public static float MetersPerUnit = 1f / 32f;

        /// <summary>A 3D one-shot that fades like Doom: full volume within 200 units, silent at 1200 (S_CLOSE_DIST /
        /// S_CLIPPING_DIST), linearly in between.</summary>
        public static void Play(string lump, Vector3 position, float volume = 1f)
        {
            var clip = Get(lump);
            if (clip == null) return;
            var go = new GameObject("DoomSfx_" + lump);
            go.transform.position = position;
            var src = go.AddComponent<AudioSource>();
            src.clip = clip;
            src.volume = volume * Volume;
            src.spatialBlend = 1f;
            src.rolloffMode = AudioRolloffMode.Linear;
            src.minDistance = 200f * MetersPerUnit;
            src.maxDistance = 1200f * MetersPerUnit;
            src.dopplerLevel = 0f;
            src.Play();
            Object.Destroy(go, clip.length + 0.1f);
        }
    }
}
