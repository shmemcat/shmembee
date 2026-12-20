using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading;
using Shmembee.Application.Ports;
using Shmembee.Application.Synchronization;
using Shmembee.Infrastructure.Persistence;

namespace Shmembee.Infrastructure.Playlists
{
    /// <summary>
    /// Reads, writes, backs up locally, and restores phone playlists through an
    /// <see cref="IPlaylistFileTransport"/> (such as ADB).
    /// </summary>
    public sealed class TransportPhonePlaylistWriter : IPhonePlaylistRawBackupWriter
    {
        private static readonly char[] DirectorySeparators = { '/', '\\' };
        private static readonly HashSet<string> ReservedDeviceNames = new HashSet<string>(
            new[]
            {
                "CON", "PRN", "AUX", "NUL",
                "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
                "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9"
            },
            StringComparer.OrdinalIgnoreCase);
        private readonly IPlaylistFileTransport transport;
        private readonly string backupDirectory;
        private readonly DeterministicM3uWriter writer;
        private readonly M3uPlaylistParser parser;

        public TransportPhonePlaylistWriter(
            IPlaylistFileTransport transport,
            string backupDirectory,
            DeterministicM3uWriter? writer = null,
            M3uPlaylistParser? parser = null)
        {
            this.transport = transport ?? throw new ArgumentNullException(nameof(transport));
            if (string.IsNullOrWhiteSpace(backupDirectory))
            {
                throw new ArgumentException(
                    "A local backup directory is required.",
                    nameof(backupDirectory));
            }

            this.backupDirectory = Path.GetFullPath(backupDirectory);
            this.writer = writer ?? new DeterministicM3uWriter(pathPrefix: "/storage/emulated/0/");
            this.parser = parser ?? new M3uPlaylistParser();
        }

        public PlaylistState Read(string backingName) =>
            ReadWithRawBytes(backingName, out _);

        public PlaylistState ReadWithRawBytes(string backingName, out byte[]? rawBytes)
        {
            ValidateBackingName(backingName);
            rawBytes = transport.Read(backingName);
            if (rawBytes == null)
            {
                return State(exists: false, Array.Empty<string>());
            }

            return Parse(backingName, rawBytes);
        }

        public PlaylistBackup Backup(string backingName, Guid operationId)
        {
            PlaylistState existingState = ReadWithRawBytes(backingName, out byte[]? existing);
            return BackupFromRawBytes(
                backingName,
                operationId,
                existing,
                existing == null ? null : existingState.Checksum);
        }

        public PlaylistBackup BackupFromRawBytes(
            string backingName,
            Guid operationId,
            byte[]? rawBytes,
            string? checksum)
        {
            ValidateBackingName(backingName);
            string backupPath = GetBackupPath(backingName, operationId);
            if (rawBytes == null)
            {
                return new PlaylistBackup(backingName, backupPath, existed: false);
            }

            string effectiveChecksum = checksum ?? Parse(backingName, rawBytes).Checksum;
            AtomicFileWriter.WriteAllBytes(backupPath, rawBytes);
            return new PlaylistBackup(
                backingName,
                backupPath,
                existed: true,
                checksum: effectiveChecksum);
        }

        public void Replace(
            string backingName,
            IReadOnlyList<string> phonePaths,
            CancellationToken cancellationToken)
        {
            ValidateBackingName(backingName);
            if (phonePaths == null)
            {
                throw new ArgumentNullException(nameof(phonePaths));
            }

            cancellationToken.ThrowIfCancellationRequested();
            byte[] content = writer.Write(phonePaths);
            cancellationToken.ThrowIfCancellationRequested();
            transport.Replace(backingName, content, cancellationToken);
        }

        public void Delete(string backingName, CancellationToken cancellationToken)
        {
            ValidateBackingName(backingName);
            cancellationToken.ThrowIfCancellationRequested();
            transport.Delete(backingName, cancellationToken);
        }

        public void Restore(PlaylistBackup backup)
        {
            if (backup == null)
            {
                throw new ArgumentNullException(nameof(backup));
            }

            ValidateBackingName(backup.BackingName);
            if (!backup.Existed)
            {
                transport.Delete(backup.BackingName, CancellationToken.None);
                return;
            }

            if (!File.Exists(backup.BackupLocation))
            {
                throw new FileNotFoundException(
                    "Phone playlist backup file could not be found for rollback.",
                    backup.BackupLocation);
            }

            byte[] content = File.ReadAllBytes(backup.BackupLocation);
            transport.Replace(backup.BackingName, content, CancellationToken.None);
        }

        private PlaylistState Parse(string backingName, byte[] content)
        {
            using (var stream = new MemoryStream(content, writable: false))
            {
                ParsedPlaylist parsed = parser.Parse(stream, backingName, backingName);
                return State(
                    exists: true,
                    parsed.Entries.Select(entry => entry.NormalizedPhonePath).ToList(),
                    parsed.Entries.Select(entry => new PlaylistEntryMetadata(
                        entry.NormalizedPhonePath,
                        entry.Title,
                        entry.DurationSeconds)).ToList());
            }
        }

        private string GetBackupPath(string backingName, Guid operationId)
        {
            string operationDirectory = Path.GetFullPath(
                Path.Combine(backupDirectory, operationId.ToString("D")));
            string backupPath = Path.GetFullPath(
                Path.Combine(operationDirectory, backingName));
            string expectedPrefix = operationDirectory.TrimEnd(
                Path.DirectorySeparatorChar,
                Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
            if (!backupPath.StartsWith(expectedPrefix, StringComparison.OrdinalIgnoreCase))
            {
                throw new ArgumentException(
                    "The backing name escapes the backup directory.",
                    nameof(backingName));
            }

            return backupPath;
        }

        private static void ValidateBackingName(string backingName)
        {
            if (string.IsNullOrWhiteSpace(backingName)
                || backingName == "."
                || backingName == ".."
                || backingName.IndexOfAny(DirectorySeparators) >= 0
                || backingName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            {
                throw new ArgumentException(
                    "The backing name must be a single playlist filename.",
                    nameof(backingName));
            }

            string extension = Path.GetExtension(backingName);
            string baseName = Path.GetFileNameWithoutExtension(backingName);
            string deviceStem = backingName.Split('.')[0].TrimEnd(' ');
            if (string.IsNullOrWhiteSpace(baseName)
                || ReservedDeviceNames.Contains(deviceStem)
                || (!string.Equals(extension, ".m3u", StringComparison.OrdinalIgnoreCase)
                    && !string.Equals(extension, ".m3u8", StringComparison.OrdinalIgnoreCase)))
            {
                throw new ArgumentException(
                    "The backing name must be a valid .m3u or .m3u8 filename.",
                    nameof(backingName));
            }
        }

        private static PlaylistState State(
            bool exists,
            IReadOnlyList<string> entries,
            IReadOnlyList<PlaylistEntryMetadata>? entryMetadata = null) =>
            new PlaylistState(
                exists,
                PlaylistChecksum.Compute(entries),
                new ReadOnlyCollection<string>(entries.ToList()),
                entryMetadata == null
                    ? null
                    : new ReadOnlyCollection<PlaylistEntryMetadata>(
                        entryMetadata.ToList()));
    }
}
