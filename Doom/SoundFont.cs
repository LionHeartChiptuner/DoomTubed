using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace DoomLoader.Doom
{
    /// <summary>SoundFont 2 generator operators we care about.</summary>
    public static class Gen
    {
        public const int StartAddrsOffset = 0, EndAddrsOffset = 1, StartloopAddrsOffset = 2, EndloopAddrsOffset = 3,
            StartAddrsCoarseOffset = 4, InitialFilterFc = 8, InitialFilterQ = 9, EndAddrsCoarseOffset = 12, Pan = 17,
            DelayVolEnv = 33, AttackVolEnv = 34, HoldVolEnv = 35, DecayVolEnv = 36, SustainVolEnv = 37, ReleaseVolEnv = 38,
            KeynumToVolEnvHold = 39, KeynumToVolEnvDecay = 40, Instrument = 41, KeyRange = 43, VelRange = 44,
            StartloopAddrsCoarseOffset = 45, Keynum = 46, Velocity = 47, InitialAttenuation = 48, EndloopAddrsCoarseOffset = 50,
            CoarseTune = 51, FineTune = 52, SampleID = 53, SampleModes = 54, ScaleTuning = 56, ExclusiveClass = 57,
            OverridingRootKey = 58, Count = 61;

        public static short[] Defaults()
        {
            var g = new short[Count];
            g[InitialFilterFc] = 13500;
            g[DelayVolEnv] = g[AttackVolEnv] = g[HoldVolEnv] = g[DecayVolEnv] = g[ReleaseVolEnv] = -12000;
            g[KeyRange] = 127 << 8; // lo=0, hi=127 packed as lo | hi<<8
            g[VelRange] = 127 << 8;
            g[Keynum] = g[Velocity] = g[OverridingRootKey] = -1;
            g[ScaleTuning] = 100;
            return g;
        }

        /// <summary>Generators that may not appear at preset level (they are instrument-only).</summary>
        public static bool InstrumentOnly(int op)
        {
            return op <= 4 || op == 12 || op == 45 || op == 46 || op == 47 || op == 50 || op == 54 || op == 57 || op == 58 || op == 53;
        }
    }

    public sealed class SfSample
    {
        public string Name;
        public int Start, End, LoopStart, LoopEnd, SampleRate, OriginalPitch, PitchCorrection;
    }

    public sealed class SfZone
    {
        public readonly short[] Gens;
        public readonly bool[] Set = new bool[Gen.Count];
        public SfInstrument Instrument; // preset zones
        public SfSample Sample;         // instrument zones
        public SfZone(short[] gens) { Gens = gens; }
        public int KeyLo { get { return Gens[Gen.KeyRange] & 0xFF; } }
        public int KeyHi { get { return (Gens[Gen.KeyRange] >> 8) & 0xFF; } }
        public int VelLo { get { return Gens[Gen.VelRange] & 0xFF; } }
        public int VelHi { get { return (Gens[Gen.VelRange] >> 8) & 0xFF; } }
        public bool Matches(int key, int vel) { return key >= KeyLo && key <= KeyHi && vel >= VelLo && vel <= VelHi; }
    }

    public sealed class SfInstrument { public string Name; public readonly List<SfZone> Zones = new List<SfZone>(); }

    public sealed class SfPreset
    {
        public string Name; public int Bank, Program;
        public readonly List<SfZone> Zones = new List<SfZone>();
    }

    /// <summary>Minimal SoundFont 2 reader (16-bit samples; modulators are ignored, SF2 default behaviour is hard-coded in the synth).</summary>
    public sealed class SoundFont
    {
        public float[] Samples;
        public readonly List<SfSample> SampleHeaders = new List<SfSample>();
        public readonly List<SfInstrument> Instruments = new List<SfInstrument>();
        public readonly List<SfPreset> Presets = new List<SfPreset>();
        private readonly Dictionary<int, SfPreset> _byBankProgram = new Dictionary<int, SfPreset>();

        public SoundFont(string path)
        {
            if (new FileInfo(path).Length > Limits.SoundFont) throw new InvalidOperationException("SoundFont is too large (over " + (Limits.SoundFont >> 20) + " MB): " + path);
            var d = File.ReadAllBytes(path);
            if (d.Length < 12 || Ascii(d, 0) != "RIFF" || Ascii(d, 8) != "sfbk") throw new InvalidOperationException("Not a SoundFont 2 file: " + path);

            byte[] phdr = null, pbag = null, pgen = null, inst = null, ibag = null, igen = null, shdr = null;
            int smplOff = -1, smplLen = 0;

            int p = 12;
            while (p + 8 <= d.Length)
            {
                string id = Ascii(d, p); int body = p + 8; int len = ChunkLength(d, p + 4, d.Length - body);
                if (id == "LIST" && len >= 4)
                {
                    string type = Ascii(d, body);
                    int q = body + 4, end = body + len;
                    while (q + 8 <= end)
                    {
                        string cid = Ascii(d, q); int cb = q + 8; int clen = ChunkLength(d, q + 4, end - cb);
                        if (type == "sdta" && cid == "smpl") { smplOff = cb; smplLen = clen; }
                        else if (type == "pdta")
                        {
                            var chunk = new byte[clen]; Buffer.BlockCopy(d, cb, chunk, 0, clen);
                            switch (cid)
                            {
                                case "phdr": phdr = chunk; break;
                                case "pbag": pbag = chunk; break;
                                case "pgen": pgen = chunk; break;
                                case "inst": inst = chunk; break;
                                case "ibag": ibag = chunk; break;
                                case "igen": igen = chunk; break;
                                case "shdr": shdr = chunk; break;
                            }
                        }
                        q = cb + clen + (clen & 1);
                    }
                }
                p = body + len + (len & 1);
            }
            if (smplOff < 0 || phdr == null || shdr == null || inst == null) throw new InvalidOperationException("SoundFont is missing required chunks: " + path);

            if (smplLen < 2) throw new InvalidOperationException("SoundFont has no samples: " + path);
            Samples = new float[smplLen / 2];
            for (int i = 0; i < Samples.Length; i++) Samples[i] = BitConverter.ToInt16(d, smplOff + i * 2) / 32768f;

            for (int o = 0; o + 46 <= shdr.Length; o += 46)
                SampleHeaders.Add(new SfSample
                {
                    Name = Name(shdr, o, 20),
                    Start = BitConverter.ToInt32(shdr, o + 20), End = BitConverter.ToInt32(shdr, o + 24),
                    LoopStart = BitConverter.ToInt32(shdr, o + 28), LoopEnd = BitConverter.ToInt32(shdr, o + 32),
                    SampleRate = BitConverter.ToInt32(shdr, o + 36), OriginalPitch = shdr[o + 40], PitchCorrection = (sbyte)shdr[o + 41]
                });

            // Instruments (last record is the EOI terminator).
            // Zones are counted by 16-bit numbers that only go up, so a level has 65536 at most; a file that says more is damaged.
            int instCount = Math.Min(65537, inst.Length / 22), left = 65536;
            for (int i = 0; i + 1 < instCount; i++)
            {
                var ins = new SfInstrument { Name = Name(inst, i * 22, 20) };
                int b0 = BitConverter.ToUInt16(inst, i * 22 + 20), b1 = BitConverter.ToUInt16(inst, (i + 1) * 22 + 20);
                SfZone global = null;
                for (int b = b0; b < b1 && left-- > 0; b++)
                {
                    var z = ReadZone(ibag, igen, b, global, true);
                    if (z == null) continue;
                    if (!z.Set[Gen.SampleID]) { if (b == b0) global = z; continue; }
                    int sid = z.Gens[Gen.SampleID];
                    if (sid < 0 || sid >= SampleHeaders.Count) continue;
                    z.Sample = SampleHeaders[sid];
                    ins.Zones.Add(z);
                }
                Instruments.Add(ins);
            }

            int presetCount = Math.Min(65537, phdr.Length / 38);
            left = 65536;
            for (int i = 0; i + 1 < presetCount; i++)
            {
                int o = i * 38;
                var pr = new SfPreset { Name = Name(phdr, o, 20), Program = BitConverter.ToUInt16(phdr, o + 20), Bank = BitConverter.ToUInt16(phdr, o + 22) };
                int b0 = BitConverter.ToUInt16(phdr, o + 24), b1 = BitConverter.ToUInt16(phdr, o + 38 + 24);
                SfZone global = null;
                for (int b = b0; b < b1 && left-- > 0; b++)
                {
                    var z = ReadZone(pbag, pgen, b, global, false);
                    if (z == null) continue;
                    if (!z.Set[Gen.Instrument]) { if (b == b0) global = z; continue; }
                    int ii = z.Gens[Gen.Instrument];
                    if (ii < 0 || ii >= Instruments.Count) continue;
                    z.Instrument = Instruments[ii];
                    pr.Zones.Add(z);
                }
                Presets.Add(pr);
                int key = (pr.Bank << 8) | pr.Program;
                if (!_byBankProgram.ContainsKey(key)) _byBankProgram[key] = pr;
            }
        }

        /// <summary>Reads one zone. Instrument zones start from SF2 defaults; preset zones start from zero (they are offsets).
        /// Values from the global zone are inherited unless the local zone sets them.</summary>
        private static SfZone ReadZone(byte[] bag, byte[] gen, int b, SfZone global, bool instrumentLevel)
        {
            if (bag == null || gen == null || (b + 1) * 4 + 2 > bag.Length) return null;
            int g0 = BitConverter.ToUInt16(bag, b * 4), g1 = Math.Min(g0 + 256, BitConverter.ToUInt16(bag, (b + 1) * 4)); // a zone has each generator once
            short[] gens;
            if (instrumentLevel) gens = Gen.Defaults();
            else { gens = new short[Gen.Count]; gens[Gen.KeyRange] = 127 << 8; gens[Gen.VelRange] = 127 << 8; }
            var z = new SfZone(gens);
            if (global != null)
                for (int i = 0; i < Gen.Count; i++)
                    if (global.Set[i] && i != Gen.SampleID && i != Gen.Instrument) { gens[i] = global.Gens[i]; z.Set[i] = true; }
            for (int g = g0; g < g1 && g * 4 + 4 <= gen.Length; g++)
            {
                int op = BitConverter.ToUInt16(gen, g * 4);
                if (op >= Gen.Count) continue;
                if (op == Gen.KeyRange || op == Gen.VelRange) gens[op] = (short)(gen[g * 4 + 2] | (gen[g * 4 + 3] << 8));
                else gens[op] = BitConverter.ToInt16(gen, g * 4 + 2);
                z.Set[op] = true;
            }
            return z;
        }

        public SfPreset FindPreset(int bank, int program)
        {
            SfPreset p;
            if (_byBankProgram.TryGetValue((bank << 8) | program, out p)) return p;
            if (bank == 128)
            {
                if (_byBankProgram.TryGetValue(128 << 8, out p)) return p; // standard drum kit
                return null;
            }
            if (_byBankProgram.TryGetValue(program, out p)) return p;   // bank 0
            if (_byBankProgram.TryGetValue(0, out p)) return p;         // piano
            return null;
        }

        /// <summary>A RIFF chunk's length, no more than is left.</summary>
        private static int ChunkLength(byte[] d, int o, int left) { return (int)Math.Min(Math.Max(0, left), BitConverter.ToUInt32(d, o)); }

        private static string Ascii(byte[] d, int o) { return Encoding.ASCII.GetString(d, o, 4); }

        private static string Name(byte[] d, int o, int max)
        {
            int n = 0; while (n < max && d[o + n] != 0) n++;
            return Encoding.ASCII.GetString(d, o, n);
        }
    }
}
