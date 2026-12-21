using System;
using System.IO;
using System.Runtime.InteropServices;

namespace Shmembee.Infrastructure.Persistence
{
    /// <summary>
    /// Normalizes long Windows filesystem paths (<c>&gt;= 240</c> chars) with the extended-length
    /// <c>\\?\</c> prefix so .NET Framework 4.8 can read and stat deep MusicBee library paths
    /// without throwing <see cref="PathTooLongException"/>.
    /// </summary>
    public static class LongPathFileHelper
    {
        public static string ToExtendedPath(string path)
        {
            if (string.IsNullOrWhiteSpace(path))
            {
                return path;
            }

            if (!RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
            {
                return path;
            }

            if (path.Length < 240
                || path.StartsWith(@"\\?\", StringComparison.Ordinal)
                || path.StartsWith(@"\\.\", StringComparison.Ordinal))
            {
                return path;
            }

            if (path.StartsWith(@"\\", StringComparison.Ordinal))
            {
                return @"\\?\UNC\" + path.Substring(2);
            }

            if (path.Length >= 3 && path[1] == ':' && path[2] == '\\')
            {
                return @"\\?\" + path;
            }

            return path;
        }

        public static Stream OpenRead(string path, int bufferSize = 65536)
        {
            string normalized = ToExtendedPath(path);
            return new FileStream(
                normalized,
                FileMode.Open,
                FileAccess.Read,
                FileShare.Read,
                bufferSize);
        }

        public static bool TryStatFile(
            string path,
            out long sizeBytes,
            out long lastWriteUtcTicks)
        {
            sizeBytes = 0;
            lastWriteUtcTicks = 0;
            if (string.IsNullOrWhiteSpace(path))
            {
                return false;
            }

            try
            {
                string normalized = ToExtendedPath(path);
                var info = new FileInfo(normalized);
                if (!info.Exists)
                {
                    return false;
                }

                sizeBytes = info.Length;
                lastWriteUtcTicks = info.LastWriteTimeUtc.Ticks;
                return true;
            }
            catch (IOException)
            {
                return false;
            }
            catch (UnauthorizedAccessException)
            {
                return false;
            }
            catch (NotSupportedException)
            {
                return false;
            }
            catch (ArgumentException)
            {
                return false;
            }
        }
    }
}
