using System;

namespace DoomLoader.Doom
{
    /// <summary>
    /// Small SoundFont 2 synthesizer: sample playback with loops, volume envelope (DAHDSR), static low-pass filter,
    /// pan, tuning, pitch bend, channel volume/expression/pan, sustain pedal and exclusive classes.
    /// Not thread-safe: drive it from a single (audio) thread.
    /// </summary>
    public sealed class Synthesizer
    {
        public const int MaxVoices = 96;
        public float MasterGain = 0.6f;

        private readonly SoundFont _sf;
        private readonly int _rate;
        private readonly Channel[] _ch = new Channel[16];
        private readonly Voice[] _voices = new Voice[MaxVoices];
        private long _noteCounter;

        public int ActiveVoices
        {
            get { int n = 0; foreach (var v in _voices) if (v.Active) n++; return n; }
        }

        public Synthesizer(SoundFont sf, int outputRate)
        {
            _sf = sf; _rate = outputRate;
            for (int i = 0; i < 16; i++) _ch[i] = new Channel();
            for (int i = 0; i < MaxVoices; i++) _voices[i] = new Voice();
            Reset();
        }

        private sealed class Channel
        {
            public int Program, Bank;
            public float Volume, Expression, Pan, BendSemis, BendRange;
            public bool Sustain;
            public void ResetControllers()
            {
                Volume = 100f / 127f; Expression = 1f; Pan = 0f; BendSemis = 0f; BendRange = 2f; Sustain = false;
            }
        }

        private enum Stage { Delay, Attack, Hold, Decay, Sustain, Release, Off }

        private sealed class Voice
        {
            public bool Active, Released, Sustained;
            public int Channel, Key, Exclusive;
            public long Order;
            public SfSample S;
            public double Pos, BaseStep;
            public float PitchCents;
            public int Start, End, LoopStart, LoopEnd, LoopMode;
            public float Amp, PanPos;
            // envelope
            public Stage Stage;
            public float Level, Sustain, AttackInc, DecayMul, ReleaseMul;
            public int StageSamples;
            public int HoldSamples;
            // filter (RBJ biquad low-pass), disabled when B0 == 0
            public float B0, B1, B2, A1, A2, X1, X2, Y1, Y2;
        }

        public void Reset()
        {
            for (int i = 0; i < 16; i++)
            {
                _ch[i].Program = 0; _ch[i].Bank = i == 9 ? 128 : 0;
                _ch[i].ResetControllers();
            }
            foreach (var v in _voices) v.Active = false;
        }

        // ------------------------------------------------------------------ events

        public void Process(MidiEvent e)
        {
            var c = _ch[e.Channel & 15];
            switch (e.Type)
            {
                case MidiEventType.NoteOn: NoteOn(e.Channel, e.Data1, e.Data2); break;
                case MidiEventType.NoteOff: NoteOff(e.Channel, e.Data1); break;
                case MidiEventType.Program: c.Program = e.Data1 & 127; break;
                case MidiEventType.PitchBend: c.BendSemis = (e.Data1 - 8192) / 8192f * c.BendRange; break;
                case MidiEventType.AllNotesOff: for (int k = 0; k < 128; k++) NoteOff(e.Channel, k); break;
                case MidiEventType.AllSoundOff: foreach (var v in _voices) if (v.Channel == e.Channel) v.Active = false; break;
                case MidiEventType.ResetControllers: c.ResetControllers(); break;
                case MidiEventType.Controller:
                    switch (e.Data1)
                    {
                        case 0: if (e.Channel != 9) c.Bank = e.Data2; break;
                        case 7: c.Volume = e.Data2 / 127f; break;
                        case 10: c.Pan = (e.Data2 - 64) / 64f; break;
                        case 11: c.Expression = e.Data2 / 127f; break;
                        case 64:
                            c.Sustain = e.Data2 >= 64;
                            if (!c.Sustain)
                                foreach (var v in _voices)
                                    if (v.Active && v.Channel == e.Channel && v.Sustained) { v.Sustained = false; Release(v); }
                            break;
                    }
                    break;
            }
        }

        public void AllOff() { foreach (var v in _voices) v.Active = false; }

        private void NoteOff(int ch, int key)
        {
            foreach (var v in _voices)
            {
                if (!v.Active || v.Released || v.Channel != ch || v.Key != key) continue;
                if (_ch[ch].Sustain) v.Sustained = true; else Release(v);
            }
        }

        private void NoteOn(int ch, int key, int vel)
        {
            if (vel <= 0) { NoteOff(ch, key); return; }
            var c = _ch[ch];
            var preset = _sf.FindPreset(c.Bank, c.Program);
            if (preset == null) return;

            int left = Limits.ZonesPerNote, voices = MaxVoices;
            foreach (var pz in preset.Zones)
            {
                if (left-- <= 0) return;
                if (!pz.Matches(key, vel)) continue;
                foreach (var iz in pz.Instrument.Zones)
                {
                    if (left-- <= 0) return;
                    if (!iz.Matches(key, vel)) continue;
                    if (voices-- <= 0) return;
                    var g = new int[Gen.Count];
                    for (int i = 0; i < Gen.Count; i++)
                        g[i] = iz.Gens[i] + (Gen.InstrumentOnly(i) || i == Gen.KeyRange || i == Gen.VelRange ? 0 : pz.Gens[i]);
                    StartVoice(ch, key, vel, iz.Sample, g);
                }
            }
        }

        private void StartVoice(int ch, int key, int vel, SfSample s, int[] g)
        {
            int excl = g[Gen.ExclusiveClass];
            if (excl != 0)
                foreach (var o in _voices)
                    if (o.Active && o.Channel == ch && o.Exclusive == excl) o.Active = false;

            var v = Allocate();
            v.Active = true; v.Released = false; v.Sustained = false;
            v.Channel = ch; v.Key = key; v.Exclusive = excl; v.Order = ++_noteCounter; v.S = s;

            int n = _sf.Samples.Length;
            v.Start = Clamp(s.Start + g[Gen.StartAddrsOffset] + 32768 * g[Gen.StartAddrsCoarseOffset], 0, n - 1);
            v.End = Clamp(s.End + g[Gen.EndAddrsOffset] + 32768 * g[Gen.EndAddrsCoarseOffset], v.Start + 1, n);
            v.LoopStart = Clamp(s.LoopStart + g[Gen.StartloopAddrsOffset] + 32768 * g[Gen.StartloopAddrsCoarseOffset], v.Start, v.End - 1);
            v.LoopEnd = Clamp(s.LoopEnd + g[Gen.EndloopAddrsOffset] + 32768 * g[Gen.EndloopAddrsCoarseOffset], v.LoopStart + 1, v.End);
            v.LoopMode = g[Gen.SampleModes] & 3;
            if (v.LoopEnd - v.LoopStart < 2) v.LoopMode = 0;
            v.Pos = v.Start;

            int root = g[Gen.OverridingRootKey] >= 0 ? g[Gen.OverridingRootKey] : s.OriginalPitch;
            int k = g[Gen.Keynum] >= 0 ? g[Gen.Keynum] : key;
            v.PitchCents = (k - root) * g[Gen.ScaleTuning] + g[Gen.CoarseTune] * 100 + g[Gen.FineTune] + s.PitchCorrection;
            v.BaseStep = (double)Math.Max(1, s.SampleRate) / _rate;

            int velo = g[Gen.Velocity] >= 0 ? g[Gen.Velocity] : vel;
            float attenCb = Math.Max(0, g[Gen.InitialAttenuation]) * 0.4f; // EMU/FluidSynth convention
            float velAmp = (velo / 127f) * (velo / 127f);
            v.Amp = (float)Math.Pow(10, -attenCb / 200.0) * velAmp;
            v.PanPos = Math.Max(-1f, Math.Min(1f, g[Gen.Pan] / 500f));

            // Envelope
            v.Level = 0;
            float delay = Tc(g[Gen.DelayVolEnv]);
            float attack = Tc(g[Gen.AttackVolEnv]);
            float hold = Tc(g[Gen.HoldVolEnv] + g[Gen.KeynumToVolEnvHold] * (60 - key));
            float decay = Tc(g[Gen.DecayVolEnv] + g[Gen.KeynumToVolEnvDecay] * (60 - key));
            float release = Tc(g[Gen.ReleaseVolEnv]);
            v.Sustain = (float)Math.Pow(10, -Math.Max(0, Math.Min(1440, g[Gen.SustainVolEnv])) / 200.0);
            v.AttackInc = 1f / Math.Max(1f, attack * _rate);
            v.HoldSamples = (int)(hold * _rate);
            v.DecayMul = DbPerSampleMul(decay);
            v.ReleaseMul = DbPerSampleMul(Math.Max(release, 0.01f)); // avoid clicks
            v.StageSamples = (int)(delay * _rate);
            v.Stage = v.StageSamples > 0 ? Stage.Delay : Stage.Attack;

            // Filter
            v.X1 = v.X2 = v.Y1 = v.Y2 = 0; v.B0 = 0;
            int fc = g[Gen.InitialFilterFc];
            if (fc < 13500)
            {
                double f = 8.176 * Math.Pow(2, fc / 1200.0);
                f = Math.Min(f, _rate * 0.45);
                double qDb = Math.Max(0, g[Gen.InitialFilterQ]) / 10.0;
                double q = Math.Max(0.5, Math.Pow(10, qDb / 20.0) * 0.7071);
                double w = 2 * Math.PI * f / _rate, cs = Math.Cos(w), alpha = Math.Sin(w) / (2 * q);
                double a0 = 1 + alpha;
                v.B0 = (float)((1 - cs) / 2 / a0); v.B1 = (float)((1 - cs) / a0); v.B2 = v.B0;
                v.A1 = (float)(-2 * cs / a0); v.A2 = (float)((1 - alpha) / a0);
            }
        }

        private static float Tc(int timecents) { return timecents <= -12000 ? 0f : (float)Math.Pow(2, timecents / 1200.0); }

        /// <summary>Per-sample multiplier for a 96 dB fall over <paramref name="seconds"/>.</summary>
        private float DbPerSampleMul(float seconds)
        {
            float samples = Math.Max(1f, seconds * _rate);
            return (float)Math.Pow(10, -96.0 / 20.0 / samples);
        }

        private void Release(Voice v)
        {
            if (v.Released) return;
            v.Released = true;
            if (v.Stage == Stage.Delay) { v.Active = false; return; }
            v.Stage = Stage.Release;
        }

        private Voice Allocate()
        {
            Voice best = null;
            foreach (var v in _voices) if (!v.Active) return v;
            // Steal: quietest released voice, else the oldest.
            foreach (var v in _voices) if (v.Released && (best == null || v.Level < best.Level)) best = v;
            if (best != null) return best;
            foreach (var v in _voices) if (best == null || v.Order < best.Order) best = v;
            return best;
        }

        private static int Clamp(int x, int lo, int hi) { return x < lo ? lo : x > hi ? hi : x; }

        // ------------------------------------------------------------------ rendering

        /// <summary>Mixes <paramref name="frames"/> stereo frames into <paramref name="buf"/> (interleaved L,R) starting at frame <paramref name="offset"/>. Overwrites.</summary>
        public void Render(float[] buf, int offset, int frames)
        {
            int o0 = offset * 2;
            Array.Clear(buf, o0, frames * 2);
            float[] data = _sf.Samples;

            foreach (var v in _voices)
            {
                if (!v.Active) continue;
                var c = _ch[v.Channel];
                double step = v.BaseStep * Math.Pow(2, (v.PitchCents + c.BendSemis * 100f) / 1200.0);
                if (!(step >= 0)) step = 0; else if (step > 4096) step = 4096; // no real note is that high
                float chanGain = c.Volume * c.Volume * c.Expression * c.Expression;
                float pan = Math.Max(-1f, Math.Min(1f, v.PanPos + c.Pan));
                double ang = (pan + 1) * Math.PI / 4;
                float gl = (float)Math.Cos(ang) * v.Amp * chanGain * MasterGain;
                float gr = (float)Math.Sin(ang) * v.Amp * chanGain * MasterGain;

                int o = o0;
                for (int i = 0; i < frames; i++, o += 2)
                {
                    // --- envelope
                    switch (v.Stage)
                    {
                        case Stage.Delay:
                            if (--v.StageSamples <= 0) v.Stage = Stage.Attack;
                            continue;
                        case Stage.Attack:
                            v.Level += v.AttackInc;
                            if (v.Level >= 1f) { v.Level = 1f; v.Stage = Stage.Hold; v.StageSamples = v.HoldSamples; }
                            break;
                        case Stage.Hold:
                            if (--v.StageSamples <= 0) v.Stage = Stage.Decay;
                            break;
                        case Stage.Decay:
                            v.Level *= v.DecayMul;
                            if (v.Level <= v.Sustain) { v.Level = v.Sustain; v.Stage = Stage.Sustain; }
                            break;
                        case Stage.Release:
                            v.Level *= v.ReleaseMul;
                            if (v.Level < 1e-4f) { v.Active = false; }
                            break;
                    }
                    if (!v.Active) break;
                    if (v.Stage == Stage.Sustain && v.Sustain < 1e-4f) { v.Active = false; break; }

                    // --- sample fetch (linear interpolation, looping)
                    int idx = (int)v.Pos;
                    float frac = (float)(v.Pos - idx);
                    bool looping = v.LoopMode == 1 || (v.LoopMode == 3 && !v.Released);
                    int nxt = idx + 1;
                    if (looping && nxt >= v.LoopEnd) nxt = v.LoopStart;
                    if (nxt >= data.Length) nxt = data.Length - 1;
                    float smp = data[idx] + (data[nxt] - data[idx]) * frac;

                    if (v.B0 != 0f)
                    {
                        float y = v.B0 * smp + v.B1 * v.X1 + v.B2 * v.X2 - v.A1 * v.Y1 - v.A2 * v.Y2;
                        v.X2 = v.X1; v.X1 = smp; v.Y2 = v.Y1; v.Y1 = y; smp = y;
                    }

                    smp *= v.Level;
                    buf[o] += smp * gl;
                    buf[o + 1] += smp * gr;

                    v.Pos += step;
                    if (looping)
                    {
                        if (v.Pos >= v.LoopEnd) v.Pos = v.LoopStart + (v.Pos - v.LoopStart) % (v.LoopEnd - v.LoopStart);
                    }
                    else if (v.Pos >= v.End - 1) { v.Active = false; break; }
                }
            }

            // Gentle safety limiter.
            for (int i = o0, e = o0 + frames * 2; i < e; i++)
            {
                float x = buf[i];
                if (x > 1f) buf[i] = 1f; else if (x < -1f) buf[i] = -1f; else if (float.IsNaN(x)) buf[i] = 0f;
            }
        }
    }

    /// <summary>Plays a Song through a Synthesizer with sample-accurate event timing; loops forever when Loop is set.</summary>
    public sealed class Sequencer
    {
        private readonly Synthesizer _synth;
        private readonly int _rate;
        private Song _song;
        private int _next;
        private long _samplePos;
        public bool Loop = true;

        public Sequencer(Synthesizer synth, int outputRate) { _synth = synth; _rate = outputRate; }

        public Song Current { get { return _song; } }

        public void Play(Song song)
        {
            _synth.Reset();
            _song = song; _next = 0; _samplePos = 0;
        }

        public void Stop() { _song = null; _synth.Reset(); }

        /// <summary>Renders interleaved stereo; returns false once a non-looping song has ended.</summary>
        public bool Render(float[] buf, int frames)
        {
            int done = 0, budget = Limits.EventsPerBuffer;
            while (done < frames)
            {
                if (_song == null) { _synth.Render(buf, done, frames - done); return false; }

                // Dispatch every event due at the current sample.
                while (budget > 0 && _next < _song.Events.Count && (long)(_song.Events[_next].Time * _rate) <= _samplePos)
                {
                    budget--;
                    _synth.Process(_song.Events[_next++]);
                }
                if (budget <= 0) { _synth.Render(buf, done, frames - done); _samplePos += frames - done; return true; } // the rest next time

                if (_next >= _song.Events.Count && _samplePos >= (long)(_song.Length * _rate))
                {
                    if (!Loop || _samplePos <= 0) { _song = null; continue; } // (nothing to loop)
                    _synth.Reset(); _next = 0; _samplePos = 0;
                    continue;
                }

                long nextAt = _next < _song.Events.Count ? (long)(_song.Events[_next].Time * _rate) : (long)(_song.Length * _rate);
                int n = (int)Math.Min(Math.Min(frames - done, 256), Math.Max(1, nextAt - _samplePos));
                _synth.Render(buf, done, n);
                done += n; _samplePos += n;
            }
            return true;
        }
    }
}
