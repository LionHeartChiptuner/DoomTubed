using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Text;

namespace DoomLoader.Doom
{
    /// <summary>
    /// Minimal zip reader for ZDoom-style .pk3 archives: the central directory, stored and deflated entries. The file
    /// stays on disk and entries are read on demand (Brutal Doom is ~160 MB), so lumps cost nothing until used.
    /// </summary>
    public sealed class Pk3
    {
        public sealed class Entry
        {
            public string Path;      // full path inside the archive, '/' separated
            public int Method;       // 0 stored, 8 deflate
            public int CompSize, Size;
            public long HeaderOffset; // local file header
            internal long DataOffset = -1;
        }

        public readonly string FilePath;
        public readonly List<Entry> Entries = new List<Entry>();
        private FileStream _stream;
        private readonly object _lock = new object();

        public Pk3(string path)
        {
            FilePath = path;
            _stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            ReadDirectory();
        }

        ~Pk3() { try { if (_stream != null) _stream.Close(); } catch (Exception) { } }

        /// <summary>True if the file starts like a zip archive.</summary>
        public static bool IsZip(string path)
        {
            try
            {
                using (var f = File.OpenRead(path))
                {
                    var b = new byte[4];
                    return f.Read(b, 0, 4) == 4 && b[0] == 'P' && b[1] == 'K' && b[2] == 3 && b[3] == 4;
                }
            }
            catch (Exception) { return false; }
        }

        private void ReadDirectory()
        {
            long len = _stream.Length;
            int tail = (int)Math.Min(len, 65557);
            var t = ReadAt(len - tail, tail);
            int eocd = -1;
            for (int i = tail - 22; i >= 0; i--)
                if (t[i] == 0x50 && t[i + 1] == 0x4B && t[i + 2] == 5 && t[i + 3] == 6) { eocd = i; break; }
            if (eocd < 0) throw new InvalidOperationException("Not a zip / pk3 (no central directory): " + FilePath);
            int count = BitConverter.ToUInt16(t, eocd + 10);
            long dirSize = BitConverter.ToUInt32(t, eocd + 12);
            long dirOff = BitConverter.ToUInt32(t, eocd + 16);
            if (dirOff + dirSize > len || dirSize > Limits.Lump) throw new InvalidOperationException("Damaged zip directory: " + FilePath);
            var d = ReadAt(dirOff, (int)dirSize);
            int p = 0;
            for (int i = 0; i < count && p + 46 <= d.Length; i++)
            {
                if (BitConverter.ToUInt32(d, p) != 0x02014b50) break;
                int flags = BitConverter.ToUInt16(d, p + 8);
                int method = BitConverter.ToUInt16(d, p + 10);
                long comp = BitConverter.ToUInt32(d, p + 20), size = BitConverter.ToUInt32(d, p + 24);
                int nl = BitConverter.ToUInt16(d, p + 28), el = BitConverter.ToUInt16(d, p + 30), cl = BitConverter.ToUInt16(d, p + 32);
                long hdr = BitConverter.ToUInt32(d, p + 42);
                if (p + 46 + nl > d.Length) break;
                string name = ((flags & 0x800) != 0 ? Encoding.UTF8 : Encoding.Default).GetString(d, p + 46, nl).Replace('\\', '/');
                p += 46 + nl + el + cl;
                if ((flags & 1) != 0 || (method != 0 && method != 8) || name.EndsWith("/")) continue; // encrypted / unsupported / folder
                // Too large, or claiming more than deflate can pack (about 1032 to 1): left out.
                if (comp > len || size > Limits.Entry || hdr + 30 > len || size > (method == 0 ? comp : comp * 1032 + 1024)) continue;
                Entries.Add(new Entry { Path = name, Method = method, CompSize = method == 0 ? (int)size : (int)comp, Size = (int)size, HeaderOffset = hdr });
            }
        }

        private byte[] ReadAt(long pos, int count)
        {
            var b = new byte[count];
            lock (_lock)
            {
                _stream.Position = pos;
                int got = 0;
                while (got < count)
                {
                    int n = _stream.Read(b, got, count - got);
                    if (n <= 0) break;
                    got += n;
                }
            }
            return b;
        }

        private long DataOffset(Entry e)
        {
            if (e.DataOffset >= 0) return e.DataOffset;
            var h = ReadAt(e.HeaderOffset, 30);
            if (BitConverter.ToUInt32(h, 0) != 0x04034b50) throw new InvalidOperationException("Bad zip entry header: " + e.Path);
            e.DataOffset = e.HeaderOffset + 30 + BitConverter.ToUInt16(h, 26) + BitConverter.ToUInt16(h, 28);
            return e.DataOffset;
        }

        /// <summary>The whole entry, decompressed.</summary>
        public byte[] Read(Entry e)
        {
            var c = ReadAt(DataOffset(e), e.CompSize);
            if (e.Method == 0) return c;
            return Inflate(c, e.Size);
        }

        /// <summary>The first <paramref name="n"/> bytes of an entry (cheap format sniffing).</summary>
        public byte[] Peek(Entry e, int n)
        {
            n = Math.Min(n, e.Size);
            if (e.Method == 0) return ReadAt(DataOffset(e), n);
            try { return Inflate(ReadAt(DataOffset(e), Math.Min(e.CompSize, 4096)), n); }
            catch (Exception) { var all = Read(e); var b = new byte[n]; Buffer.BlockCopy(all, 0, b, 0, n); return b; }
        }

        private static byte[] Inflate(byte[] comp, int size)
        {
            var o = new byte[size];
            using (var z = new DeflateStream(new MemoryStream(comp), CompressionMode.Decompress))
            {
                int got = 0;
                while (got < size)
                {
                    int n = z.Read(o, got, size - got);
                    if (n <= 0) break;
                    got += n;
                }
            }
            return o;
        }
    }
}
