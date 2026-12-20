using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using Shmembee.Application.Ports;
using Shmembee.Core.Paths;

namespace Shmembee.Infrastructure.Playlists
{
    public sealed class PostSyncPlaylistBackup
    {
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

            if (!PlaylistFileNameRules.IsValidBackingName(backingName)
                || !names.Add(backingName))
            {
                throw new InvalidDataException(
                    "The phone returned an unsafe or duplicate playlist name: " + backingName);
            }
        }
    }
}
