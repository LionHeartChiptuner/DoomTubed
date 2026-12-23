using System;

namespace DoomLoader.Doom
{
    /// <summary>Decodes Doom's DMX digital sound lumps (DS*): 8-bit unsigned mono PCM.</summary>
    public static class DoomSound
    {
        public static float[] Decode(byte[] d, out int sampleRate)
        {
            sampleRate = 11025;
            if (d != null && d.Length >= 12 && d[0] == 'R' && d[1] == 'I' && d[2] == 'F' && d[3] == 'F') return DecodeWav(d, out sampleRate);
            if (d == null || d.Length < 8 || (d[0] | (d[1] << 8)) != 3) return null;
            sampleRate = d[2] | (d[3] << 8);
            int count = BitConverter.ToInt32(d, 4);
            int start = 8, end = (int)Math.Max(0, Math.Min(d.Length, 8L + count));
            if (sampleRate < 1000) return null;
            // DMX pads 16 bytes on each side of the real samples.
            if (count > 32) { start += 16; end -= 16; }
            if (end <= start) return null;
            var s = new float[end - start];
            for (int i = 0; i < s.Length; i++) s[i] = (d[start + i] - 128) / 128f;
            return s;
        }

        /// <summary>PCM WAV (8, 16, 24 or 32-bit integer, or 32-bit float), mixed down to mono, as pk3 mods ship.</summary>
        public static float[] DecodeWav(byte[] d, out int sampleRate)
        {
            sampleRate = 11025;
            int fmt = 0, channels = 0, bits = 0, p = 12;
            while (p + 8 <= d.Length)
            {
                string id = System.Text.Encoding.ASCII.GetString(d, p, 4);
                int len = BitConverter.ToInt32(d, p + 4);
                int c = p + 8;
                if (len < 0) return null;
                len = Math.Min(len, d.Length - c);
                if (id == "fmt " && c + 16 <= d.Length)
                {
                    fmt = BitConverter.ToUInt16(d, c); channels = BitConverter.ToUInt16(d, c + 2);
                    sampleRate = BitConverter.ToInt32(d, c + 4); bits = BitConverter.ToUInt16(d, c + 14);
                    if (fmt == 0xFFFE && len >= 26) fmt = BitConverter.ToUInt16(d, c + 24); // WAVE_FORMAT_EXTENSIBLE
                }
                else if (id == "data")
                {
                    if (channels <= 0 || (fmt != 1 && fmt != 3) || sampleRate < 1000 || sampleRate > 192000) return null;
                    int bytes = bits / 8;
                    if (bytes < 1 || bytes > 4 || (fmt == 3 && bits != 32)) return null;
                    int end = Math.Min(d.Length, c + len);
                    int frames = (end - c) / (bytes * channels);
                    var s = new float[frames];
                    for (int f = 0; f < frames; f++)
                    {
                        float sum = 0;
                        for (int ch = 0; ch < channels; ch++)
                        {
                            int o = c + (f * channels + ch) * bytes;
                            float v;
                            if (fmt == 3) v = BitConverter.ToSingle(d, o);
                            else if (bytes == 1) v = (d[o] - 128) / 128f;
                            else if (bytes == 2) v = BitConverter.ToInt16(d, o) / 32768f;
                            else if (bytes == 3) v = ((d[o] << 8 | d[o + 1] << 16 | d[o + 2] << 24) >> 8) / 8388608f;
                            else v = BitConverter.ToInt32(d, o) / 2147483648f;
                            sum += v;
                        }
                        s[f] = sum / channels;
                    }
                    return s;
                }
                p = c + len + (len & 1);
            }
            return null;
        }
    }
}
