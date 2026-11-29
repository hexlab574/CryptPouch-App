using System.IO;

namespace CryptPouch.Core
{
    /// <summary>
    /// .NET for Android has gaps in its Unix file-system layer: a few calls throw
    /// PlatformNotSupportedException (shown on a trimmed release build as the
    /// unresolved resource key "Arg_PlatformNotSupported"). These helpers keep
    /// the stronger behaviour where the platform provides it and fall back to the
    /// portable call where it does not, so a volume can still be written.
    /// </summary>
    public static class IoCompat
    {
        /// <summary>
        /// flushToDisk:true is what guarantees a volume survives a power cut.
        /// Returns false when the platform refused the fsync and a plain flush was
        /// used instead - the data is flushed to the OS, but not forced to the platter.
        /// </summary>
        public static bool FlushToDisk(FileStream stream)
        {
            try
            {
                stream.Flush(flushToDisk: true);
                return true;
            }
            catch (PlatformNotSupportedException)
            {
                stream.Flush();
                return false;
            }
        }

        /// <summary>Atomic replace, with a delete-then-move fallback.</summary>
        public static void MoveOverwrite(string source, string destination)
        {
            try
            {
                File.Move(source, destination, overwrite: true);
            }
            catch (PlatformNotSupportedException)
            {
                if (File.Exists(destination))
                    File.Delete(destination);
                File.Move(source, destination);
            }
        }

        /// <summary>Only used by diagnostics: does the raw fsync call work here?</summary>
        public static bool RawFlushSupported(FileStream stream)
        {
            try
            {
                stream.Flush(flushToDisk: true);
                return true;
            }
            catch (PlatformNotSupportedException)
            {
                return false;
            }
        }
    }
}
