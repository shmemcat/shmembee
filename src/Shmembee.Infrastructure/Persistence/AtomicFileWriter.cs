using System;
using System.Globalization;
using System.IO;
using System.Threading;

namespace Shmembee.Infrastructure.Persistence
{
    internal static class AtomicFileWriter
    {
        private const int MaxCommitAttempts = 4;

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

                CommitTemporaryFile(temporaryPath, fullPath);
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

        public static string? QuarantineCorruptFile(string path)
        {
            try
            {
                if (!File.Exists(path))
                {
                    return null;
                }

                string backup = path + ".corrupt-" + DateTime.UtcNow.ToString(
                    "yyyyMMdd-HHmmss",
                    CultureInfo.InvariantCulture)
                    + "-" + Guid.NewGuid().ToString("N").Substring(0, 6);
                if (!File.Exists(backup))
                {
                    File.Move(path, backup);
                    return backup;
                }
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }

            return null;
        }

        private static void CommitTemporaryFile(string temporaryPath, string fullPath)
        {
            for (int attempt = 1; attempt <= MaxCommitAttempts; attempt++)
            {
                try
                {
                    if (File.Exists(fullPath))
                    {
                        try
                        {
                            File.Replace(temporaryPath, fullPath, destinationBackupFileName: null);
                            return;
                        }
                        catch (FileNotFoundException)
                        {
                            // Destination disappeared concurrently; fall through to Move.
                        }
                    }

                    try
                    {
                        File.Move(temporaryPath, fullPath);
                        return;
                    }
                    catch (IOException) when (File.Exists(fullPath))
                    {
                        File.Replace(temporaryPath, fullPath, destinationBackupFileName: null);
                        return;
                    }
                }
                catch (Exception exception) when (
                    attempt < MaxCommitAttempts
                    && (exception is IOException || exception is UnauthorizedAccessException))
                {
                    Thread.Sleep(25 * attempt);
                }
            }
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
