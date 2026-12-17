using System;
using System.IO;

namespace Shmembee.Infrastructure.Persistence
{
    internal static class AtomicFileWriter
    {
        public static void Write(string path, Action<FileStream> writeContent)
        {
            if (string.IsNullOrWhiteSpace(path))
            {
                throw new ArgumentException("A target file path is required.", nameof(path));
            }

            if (writeContent == null)
            {
                throw new ArgumentNullException(nameof(writeContent));
            }

            string fullPath = Path.GetFullPath(path);
            string? directory = Path.GetDirectoryName(fullPath);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            string temporaryPath = fullPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                using (var stream = new FileStream(
                    temporaryPath,
                    FileMode.CreateNew,
                    FileAccess.Write,
                    FileShare.None))
                {
                    writeContent(stream);
                    stream.Flush(flushToDisk: true);
                }

                if (File.Exists(fullPath))
                {
                    File.Replace(temporaryPath, fullPath, destinationBackupFileName: null);
                }
                else
                {
                    File.Move(temporaryPath, fullPath);
                }
            }
            finally
            {
                TryDelete(temporaryPath);
            }
        }

        public static void WriteAllBytes(string path, byte[] bytes) =>
            Write(path, stream => stream.Write(bytes, 0, bytes.Length));

        public static MemoryStream OpenJsonReadStream(string path)
        {
            byte[] bytes = File.ReadAllBytes(path);
            int offset = bytes.Length >= 3
                && bytes[0] == 0xEF
                && bytes[1] == 0xBB
                && bytes[2] == 0xBF
                ? 3
                : 0;
            return new MemoryStream(bytes, offset, bytes.Length - offset, writable: false);
        }

        private static void TryDelete(string path)
        {
            try
            {
                if (File.Exists(path))
                {
                    File.Delete(path);
                }
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    }
}
