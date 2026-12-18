using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using Shmembee.Application.Ports;

namespace Shmembee.Infrastructure.Playlists
{
    public sealed class PostSyncPlaylistBackup
    {
        private static readonly HashSet<string> ReservedDeviceNames = new HashSet<string>(
            new[]
            {
                "CON", "PRN", "AUX", "NUL",
                "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
                "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9"
            },
            StringComparer.OrdinalIgnoreCase);
        private readonly IPhonePlaylistSnapshotReader snapshotReader;
        private readonly string rootDirectory;
        private readonly Func<DateTimeOffset> now;

        public PostSyncPlaylistBackup(
            IPhonePlaylistSnapshotReader snapshotReader,
            string rootDirectory,
            Func<DateTimeOffset>? now = null)
        {
            this.snapshotReader = snapshotReader
                ?? throw new ArgumentNullException(nameof(snapshotReader));
            if (string.IsNullOrWhiteSpace(rootDirectory))
            {
                throw new ArgumentException(
                    "A post-sync backup directory is required.",
                    nameof(rootDirectory));
            }

            this.rootDirectory = Path.Combine(
                Path.GetFullPath(rootDirectory),
                "Backups",
                "Mobile Playlist Backups");
            this.now = now ?? (() => DateTimeOffset.Now);
        }

        public string Create()
        {
            IReadOnlyList<PhonePlaylistContent> playlists =
                snapshotReader.ReadPlaylistSnapshot();
            Directory.CreateDirectory(rootDirectory);

            string timestamp = now().ToString(
                "yyyy-MM-dd HH-mm-ss",
                CultureInfo.InvariantCulture);
            string temporaryDirectory = Path.Combine(
                rootDirectory,
                ".tmp-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(temporaryDirectory);
            try
            {
                var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (PhonePlaylistContent playlist in playlists)
                {
                    ValidateBackingName(playlist.BackingName, names);
                    File.WriteAllBytes(
                        Path.Combine(temporaryDirectory, playlist.BackingName),
                        playlist.Content);
                }

                return MoveToUniqueDirectory(temporaryDirectory, timestamp);
            }
            finally
            {
                TryDeleteDirectory(temporaryDirectory);
            }
        }

        private string MoveToUniqueDirectory(string temporaryDirectory, string timestamp)
        {
            for (int suffix = 1; suffix < 1000; suffix++)
            {
                string candidate = suffix == 1
                    ? Path.Combine(rootDirectory, timestamp)
                    : Path.Combine(
                        rootDirectory,
                        timestamp + "-" + suffix.ToString("00", CultureInfo.InvariantCulture));
                if (Directory.Exists(candidate) || File.Exists(candidate))
                {
                    continue;
                }

                try
                {
                    Directory.Move(temporaryDirectory, candidate);
                    return candidate;
                }
                catch (IOException) when (Directory.Exists(candidate) || File.Exists(candidate))
                {
                }
            }

            throw new IOException("Could not allocate a unique mobile backup directory.");
        }

        private static void TryDeleteDirectory(string path)
        {
            try
            {
                if (Directory.Exists(path))
                {
                    Directory.Delete(path, recursive: true);
                }
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }

        private static void ValidateBackingName(
            string backingName,
            HashSet<string> names)
        {
            if (string.IsNullOrWhiteSpace(backingName))
            {
                throw new InvalidDataException(
                    "The phone returned an empty playlist name.");
            }

            string extension = Path.GetExtension(backingName);
            string baseName = Path.GetFileNameWithoutExtension(backingName);
            string deviceStem = backingName.Split('.')[0].TrimEnd(' ');
            if (!string.Equals(Path.GetFileName(backingName), backingName, StringComparison.Ordinal)
                || string.IsNullOrWhiteSpace(baseName)
                || backingName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0
                || ReservedDeviceNames.Contains(deviceStem)
                || (!string.Equals(extension, ".m3u", StringComparison.OrdinalIgnoreCase)
                    && !string.Equals(extension, ".m3u8", StringComparison.OrdinalIgnoreCase))
                || !names.Add(backingName))
            {
                throw new InvalidDataException(
                    "The phone returned an unsafe or duplicate playlist name: " + backingName);
            }
        }
    }
}
