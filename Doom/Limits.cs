namespace DoomLoader.Doom
{
    /// <summary>The most this mod reads from a file somebody else made. All far above what real WADs, pk3s and SoundFonts
    /// use; past them a file is refused or the part is left out, so a damaged or crafted one can't hang the game.</summary>
    public static class Limits
    {
        public const long File = 1L << 30;           // a WAD, and all the WADs inside a pk3 together
        public const long SoundFont = 512L << 20;
        public const int Entry = 256 << 20;          // one file inside a pk3, unpacked
        public const int Lump = 64 << 20;
        public const int Lumps = 1 << 18;            // lumps in one WAD
        public const int Song = 16 << 20;            // a MUS / MIDI lump
        public const int SongEvents = 1000000;
        public const double SongSeconds = 86400;
        public const int EventsPerBuffer = 4096;     // song events handled in one audio callback; the rest wait for the next
        public const int ZonesPerNote = 20000;
        public const int ImagePixels = 4096 * 4096;
        public const int NodeDepth = 2048;
    }
}
