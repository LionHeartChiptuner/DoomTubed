using System;
using System.Collections.Generic;
using System.Text;

namespace DoomLoader.Doom
{
    public enum MidiEventType : byte { NoteOff, NoteOn, Controller, Program, PitchBend, AllSoundOff, AllNotesOff, ResetControllers }

    public struct MidiEvent
    {
        public double Time;     // seconds from song start
        public MidiEventType Type;
        public byte Channel;    // MIDI channel 0-15 (9 = percussion)
        public int Data1, Data2; // note/velocity, controller/value, program, bend (0..16383 in Data1)
    }

    /// <summary>A song as a flat, time-sorted list of MIDI-style events. Built from Doom MUS or Standard MIDI Files.</summary>
    public sealed class Song
    {
        public string Name;
        public readonly List<MidiEvent> Events = new List<MidiEvent>();
        public double Length;

        public static Song Load(byte[] data, string name)
        {
            if (data == null || data.Length < 16) return null;
            if (data.Length > Limits.Song) throw new InvalidOperationException("Song is too large: " + name);
            string id = Encoding.ASCII.GetString(data, 0, 4);
            Song s;
            if (id == "MUS\x1A") s = FromMus(data);
            else if (id == "MThd") s = FromMidi(data);
            else return null;
            s.Name = name;
            s.Length = Math.Max(1.0, Math.Min(Limits.SongSeconds, s.Length)); // a song of no length would loop without end
            return s;
        }

        // ------------------------------------------------------------------ MUS

        private static Song FromMus(byte[] d)
        {
            const double TicksPerSecond = 140.0;
            var song = new Song();
            int scoreLen = U16(d, 4), scoreStart = U16(d, 6);
            int end = Math.Min(d.Length, scoreStart + scoreLen);
            var lastVel = new int[16];
            for (int i = 0; i < 16; i++) lastVel[i] = 127;

            int p = scoreStart;
            long tick = 0;
            // MUS controller numbers -> MIDI CC numbers (index 0 is program change, handled separately)
            int[] ccMap = { -1, 0, 1, 7, 10, 11, 91, 93, 64, 67 };

            while (p < end)
            {
                byte desc = d[p++];
                bool last = (desc & 0x80) != 0;
                int type = (desc >> 4) & 7;
                int musCh = desc & 15;
                byte ch = (byte)(musCh == 15 ? 9 : musCh >= 9 ? musCh + 1 : musCh);
                double t = tick / TicksPerSecond;
                if (t > Limits.SongSeconds || song.Events.Count >= Limits.SongEvents) break;
                var ev = new MidiEvent { Time = t, Channel = ch };
                bool emit = true;

                switch (type)
                {
                    case 0: // release note
                        ev.Type = MidiEventType.NoteOff; ev.Data1 = d[p++] & 0x7F; break;
                    case 1: // play note
                        {
                            int b = d[p++];
                            if ((b & 0x80) != 0) lastVel[ch] = d[p++] & 0x7F;
                            ev.Type = MidiEventType.NoteOn; ev.Data1 = b & 0x7F; ev.Data2 = lastVel[ch];
                            break;
                        }
                    case 2: // pitch bend, 128 = centre
                        ev.Type = MidiEventType.PitchBend; ev.Data1 = Math.Min(16383, d[p++] * 64); break;
                    case 3: // system event
                        {
                            int c = d[p++];
                            if (c == 10) ev.Type = MidiEventType.AllSoundOff;
                            else if (c == 11) ev.Type = MidiEventType.AllNotesOff;
                            else if (c == 14) ev.Type = MidiEventType.ResetControllers;
                            else emit = false; // mono/poly: ignore
                            break;
                        }
                    case 4: // controller
                        {
                            int c = d[p++], v = d[p++] & 0x7F;
                            if (c == 0) { ev.Type = MidiEventType.Program; ev.Data1 = v; }
                            else if (c < ccMap.Length) { ev.Type = MidiEventType.Controller; ev.Data1 = ccMap[c]; ev.Data2 = v; }
                            else emit = false;
                            break;
                        }
                    case 5: emit = false; break; // end of measure
                    case 6: p = end; emit = false; break; // score end
                    default: emit = false; break;
                }
                if (emit) song.Events.Add(ev);

                if (last)
                {
                    if (p >= end) break;
                    tick += ReadVlq(d, ref p, end);
                }
            }
            song.Length = tick / TicksPerSecond;
            return song;
        }

        // ------------------------------------------------------------------ Standard MIDI File

        private struct RawEvent { public long Tick; public int Order; public int Status, D1, D2; public int Tempo; }

        private static Song FromMidi(byte[] d)
        {
            int p = 8;
            int format = U16BE(d, p), tracks = U16BE(d, p + 2), division = U16BE(d, p + 4);
            if (division == 0) throw new InvalidOperationException("Damaged MIDI file (no time division).");
            long next = 8L + U32BE(d, 4);
            if ((division & 0x8000) != 0) throw new NotSupportedException("SMPTE-timed MIDI files are not supported.");

            var raw = new List<RawEvent>();
            int order = 0;
            for (int tr = 0; tr < tracks && next + 8 <= d.Length && raw.Count < Limits.SongEvents; tr++)
            {
                p = (int)next;
                string cid = Encoding.ASCII.GetString(d, p, 4);
                int q = p + 8, end = (int)Math.Min(d.Length, q + (long)U32BE(d, p + 4)); // always moves on, by 8 at least
                next = end;
                if (cid != "MTrk") { tr--; continue; }
                long tick = 0; int running = 0;
                while (q < end && raw.Count < Limits.SongEvents)
                {
                    tick += ReadVlq(d, ref q, end);
                    if (q >= end) break;
                    int status = d[q];
                    if (status < 0x80) status = running; else q++;
                    if (status == 0xFF)
                    {
                        if (q + 2 > end) break;
                        int type = d[q++]; int ml = ReadVlq(d, ref q, end);
                        if (ml > end - q) break;
                        if (type == 0x51 && ml == 3) raw.Add(new RawEvent { Tick = tick, Order = order++, Status = 0xFF, Tempo = (d[q] << 16) | (d[q + 1] << 8) | d[q + 2] });
                        if (type == 0x2F) { q = end; break; }
                        q += ml;
                    }
                    else if (status == 0xF0 || status == 0xF7) { int sl = ReadVlq(d, ref q, end); if (sl > end - q) break; q += sl; }
                    else
                    {
                        running = status;
                        int hi = status & 0xF0;
                        if (q + (hi == 0xC0 || hi == 0xD0 ? 1 : 2) > end) break;
                        int d1 = d[q++], d2 = (hi == 0xC0 || hi == 0xD0) ? 0 : d[q++];
                        raw.Add(new RawEvent { Tick = tick, Order = order++, Status = status, D1 = d1, D2 = d2 });
                    }
                }
                if (format == 0) break;
            }
            raw.Sort((a, b) => a.Tick != b.Tick ? a.Tick.CompareTo(b.Tick) : a.Order.CompareTo(b.Order));

            var song = new Song();
            double secPerTick = 0.5 / division; // 120 bpm default
            long lastTick = 0; double time = 0;
            foreach (var r in raw)
            {
                time += (r.Tick - lastTick) * secPerTick; lastTick = r.Tick;
                if (time > Limits.SongSeconds) break;
                if (r.Status == 0xFF) { secPerTick = r.Tempo / 1e6 / division; continue; }
                var ev = new MidiEvent { Time = time, Channel = (byte)(r.Status & 15) };
                switch (r.Status & 0xF0)
                {
                    case 0x80: ev.Type = MidiEventType.NoteOff; ev.Data1 = r.D1; break;
                    case 0x90: ev.Type = r.D2 == 0 ? MidiEventType.NoteOff : MidiEventType.NoteOn; ev.Data1 = r.D1; ev.Data2 = r.D2; break;
                    case 0xB0:
                        if (r.D1 == 120) ev.Type = MidiEventType.AllSoundOff;
                        else if (r.D1 == 123) ev.Type = MidiEventType.AllNotesOff;
                        else if (r.D1 == 121) ev.Type = MidiEventType.ResetControllers;
                        else { ev.Type = MidiEventType.Controller; ev.Data1 = r.D1; ev.Data2 = r.D2; }
                        break;
                    case 0xC0: ev.Type = MidiEventType.Program; ev.Data1 = r.D1; break;
                    case 0xE0: ev.Type = MidiEventType.PitchBend; ev.Data1 = r.D1 | (r.D2 << 7); break;
                    default: continue;
                }
                song.Events.Add(ev);
            }
            song.Length = time;
            return song;
        }

        /// <summary>A variable-length number: at most four bytes, as MIDI has it, so never negative.</summary>
        private static int ReadVlq(byte[] d, ref int p, int end)
        {
            int v = 0;
            for (int i = 0; i < 4 && p < end; i++)
            {
                byte b = d[p++];
                v = (v << 7) | (b & 0x7F);
                if ((b & 0x80) == 0) break;
            }
            return v;
        }

        private static int U16(byte[] d, int o) { return d[o] | (d[o + 1] << 8); }
        private static int U16BE(byte[] d, int o) { return (d[o] << 8) | d[o + 1]; }
        private static uint U32BE(byte[] d, int o) { return (uint)((d[o] << 24) | (d[o + 1] << 16) | (d[o + 2] << 8) | d[o + 3]); }

        // ------------------------------------------------------------------ map -> music lump

        private static readonly string[] Doom2Music =
        {
            "RUNNIN", "STALKS", "COUNTD", "BETWEE", "DOOM", "THE_DA", "SHAWN", "DDTBLU", "IN_CIT", "DEAD",
            "STLKS2", "THEDA2", "DOOM2", "DDTBL2", "RUNNI2", "DEAD2", "STLKS3", "ROMERO", "SHAWN2", "MESSAG",
            "COUNT2", "DDTBL3", "AMPIE", "THEDA3", "ADRIAN", "MESSG2", "ROMER2", "TENSE", "SHAWN3", "OPENIN",
            "EVIL", "ULTIMA"
        };

        // Ultimate Doom episode 4 reuses earlier tracks.
        private static readonly string[] E4Music = { "E3M4", "E3M2", "E3M3", "E1M5", "E2M7", "E2M4", "E2M6", "E2M5", "E1M9" };

        /// <summary>Music lump for a map using the vanilla tables (no MAPINFO support yet).</summary>
        public static string LumpForMap(WadFile wad, string map)
        {
            map = map.ToUpperInvariant();
            string direct = "D_" + map;
            if (map.Length == 4 && map[0] == 'E' && map[2] == 'M')
            {
                if (wad.Find(direct) != null) return direct;
                if (map[1] == '4' && map[3] >= '1' && map[3] <= '9') return "D_" + E4Music[map[3] - '1'];
                return direct;
            }
            if (map.StartsWith("MAP"))
            {
                int n;
                try { n = int.Parse(map.Substring(3)); } catch { return null; }
                if (n >= 1 && n <= Doom2Music.Length) return "D_" + Doom2Music[n - 1];
            }
            return null;
        }
    }
}
