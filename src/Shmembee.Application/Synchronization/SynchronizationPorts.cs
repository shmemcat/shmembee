using System;
using System.Collections.Generic;
using System.Threading;

namespace Shmembee.Application.Synchronization
{
    public interface IMusicBeePlaylistWriter
    {
        PlaylistState Read(string playlistUrl);

        bool Replace(string playlistUrl, IReadOnlyList<string> canonicalUrls);

        string Create(string playlistName, IReadOnlyList<string> canonicalUrls);

        bool Delete(string playlistUrl);
    }

    public interface IPhonePlaylistReader
    {
        PlaylistState Read(string backingName);
    }

    public interface ICancellablePhonePlaylistReader : IPhonePlaylistReader
    {
        PlaylistState Read(string backingName, CancellationToken cancellationToken);
    }

    public interface IPhonePlaylistWriter : IPhonePlaylistReader
    {
        PlaylistBackup Backup(string backingName, Guid operationId);

        void Replace(
            string backingName,
            IReadOnlyList<string> phonePaths,
            CancellationToken cancellationToken);

        void Delete(string backingName, CancellationToken cancellationToken);

        void Restore(PlaylistBackup backup);
    }

    public interface IPhonePlaylistRawBackupWriter : IPhonePlaylistWriter
    {
        PlaylistState ReadWithRawBytes(string backingName, out byte[]? rawBytes);

        PlaylistBackup BackupFromRawBytes(
            string backingName,
            Guid operationId,
            byte[]? rawBytes,
            string? checksum);
    }

    public interface ICancellablePhonePlaylistRawBackupWriter :
        IPhonePlaylistRawBackupWriter,
        ICancellablePhonePlaylistReader
    {
        PlaylistState ReadWithRawBytes(
            string backingName,
            out byte[]? rawBytes,
            CancellationToken cancellationToken);

        bool RawBytesMatch(IReadOnlyList<string> phonePaths, byte[]? rawBytes);
    }

    public interface ISynchronizationHistory
    {
        void Started(SynchronizationPlan plan);

        void Completed(
            SynchronizationPlan plan,
            PlaylistState musicBeeResult,
            PlaylistState phoneResult);

        void CommitPending(SynchronizationPlan plan, string details);

        void Failed(SynchronizationPlan plan, string details);
    }

    public interface ILifecycleSynchronizationHistory : ISynchronizationHistory
    {
        void RecordLifecycleOperation(
            Guid operationId,
            string playlistId,
            string operationKind,
            string status,
            string details,
            string? expectedMusicBeeChecksum = null,
            string? expectedPhoneChecksum = null,
            string? verifiedMusicBeeChecksum = null,
            string? verifiedPhoneChecksum = null);
    }

    public sealed class PlaylistState
    {
        public PlaylistState(
            bool exists,
            string checksum,
            IReadOnlyList<string> entries,
            IReadOnlyList<PlaylistEntryMetadata>? entryMetadata = null)
        {
            Exists = exists;
            Checksum = checksum;
            Entries = entries;
            EntryMetadata = entryMetadata
                ?? Array.Empty<PlaylistEntryMetadata>();
        }

        public bool Exists { get; }

        public string Checksum { get; }

        public IReadOnlyList<string> Entries { get; }

        public IReadOnlyList<PlaylistEntryMetadata> EntryMetadata { get; }
    }

    public sealed class PlaylistEntryMetadata
    {
        public PlaylistEntryMetadata(
            string path,
            string? title = null,
            int? durationSeconds = null)
        {
            Path = path;
            Title = title;
            DurationSeconds = durationSeconds;
        }

        public string Path { get; }

        public string? Title { get; }

        public int? DurationSeconds { get; }
    }

    public sealed class PlaylistBackup
    {
        public PlaylistBackup(
            string backingName,
            string backupLocation,
            bool existed,
            string? checksum = null)
        {
            BackingName = backingName;
            BackupLocation = backupLocation;
            Existed = existed;
            Checksum = checksum;
        }

        public string BackingName { get; }

        public string BackupLocation { get; }

        public bool Existed { get; }

        public string? Checksum { get; }
    }
}
