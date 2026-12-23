using DoomLoader.Doom;
using UnityEngine;

namespace DoomLoader.Unity
{
    /// <summary>
    /// Streams the SoundFont synth into Unity's audio thread via OnAudioFilterRead on a 2D AudioSource.
    /// Main-thread calls (Play/Stop/Volume) are handed over under a lock and applied on the audio thread.
    /// </summary>
    public sealed class MusicPlayer : MonoBehaviour
    {
        private readonly object _lock = new object();
        private Synthesizer _synth;
        private Sequencer _seq;
        private Song _pending;
        private bool _stopPending;
        private volatile float _volume = 0.5f;
        private float[] _buf = new float[0];
        private string _playing;

        public string Playing { get { return _playing; } }
        public float Volume { set { _volume = value; } }

        public static MusicPlayer Create(SoundFont sf)
        {
            var go = new GameObject("DoomLoader_Music");
            DontDestroyOnLoad(go);
            int rate = AudioSettings.outputSampleRate;

            var src = go.AddComponent<AudioSource>();
            // Silent carrier clip: the source must be playing for the filter callback to run; we overwrite its output.
            src.clip = AudioClip.Create("DoomMusicCarrier", rate, 2, rate, false);
            src.loop = true;
            src.spatialBlend = 0f;
            src.playOnAwake = false;
            src.priority = 0;
            src.bypassReverbZones = true;

            var mp = go.AddComponent<MusicPlayer>();
            mp._synth = new Synthesizer(sf, rate);
            mp._seq = new Sequencer(mp._synth, rate);
            src.Play();
            return mp;
        }

        public void Play(Song song)
        {
            lock (_lock) { _pending = song; _stopPending = false; }
            _playing = song != null ? song.Name : null;
        }

        public void Stop()
        {
            lock (_lock) { _pending = null; _stopPending = true; }
            _playing = null;
        }

        private void OnAudioFilterRead(float[] data, int channels)
        {
            if (_seq == null) return;
            lock (_lock)
            {
                if (_pending != null) { _seq.Play(_pending); _pending = null; }
                else if (_stopPending) { _seq.Stop(); _stopPending = false; }
            }

            int frames = data.Length / channels;
            if (_buf.Length < frames * 2) _buf = new float[frames * 2];
            _seq.Render(_buf, frames);

            float vol = _volume;
            if (channels == 2)
            {
                for (int i = 0; i < frames * 2; i++) data[i] = _buf[i] * vol;
            }
            else
            {
                for (int f = 0; f < frames; f++)
                {
                    float l = _buf[f * 2] * vol, r = _buf[f * 2 + 1] * vol;
                    int o = f * channels;
                    if (channels == 1) { data[o] = (l + r) * 0.5f; continue; }
                    data[o] = l; data[o + 1] = r;
                    for (int c = 2; c < channels; c++) data[o + c] = 0f; // leave surround/LFE silent
                }
            }
        }
    }
}
