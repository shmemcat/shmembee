using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using Shmembee.Core.AudioSync;

namespace Shmembee.Application.Ports
{
    public sealed class AudioTarPushEntry
    {
        public AudioTarPushEntry(
            string phoneRelativePath,
            long outputByteLength,
            long modifiedEpochSeconds,
            Action<Stream> writeContent)
        {
            if (string.IsNullOrWhiteSpace(phoneRelativePath))
            {
                throw new ArgumentException("A phone relative path is required.", nameof(phoneRelativePath));
            }

            if (outputByteLength < 0)
            {
                throw new ArgumentOutOfRangeException(nameof(outputByteLength));
            }

            PhoneRelativePath = phoneRelativePath;
            OutputByteLength = outputByteLength;
            ModifiedEpochSeconds = modifiedEpochSeconds;
            WriteContent = writeContent ?? throw new ArgumentNullException(nameof(writeContent));
        }

        public string PhoneRelativePath { get; }

        public long OutputByteLength { get; }

        public long ModifiedEpochSeconds { get; }

        public Action<Stream> WriteContent { get; }
    }

    public sealed class AudioFileMove
    {
        public AudioFileMove(string sourceRelativePath, string destinationRelativePath)
        {
            if (string.IsNullOrWhiteSpace(sourceRelativePath))
            {
                throw new ArgumentException("A source path is required.", nameof(sourceRelativePath));
            }

            if (string.IsNullOrWhiteSpace(destinationRelativePath))
            {
                throw new ArgumentException("A destination path is required.", nameof(destinationRelativePath));
            }

            SourceRelativePath = sourceRelativePath;
            DestinationRelativePath = destinationRelativePath;
        }

        public string SourceRelativePath { get; }

        public string DestinationRelativePath { get; }
    }

    public sealed class AudioSyncProgress
    {
        public AudioSyncProgress(
            string stage,
            int completedItems,
            int totalItems,
            long bytesTransferred,
            long totalBytes)
        {
            Stage = stage;
            CompletedItems = completedItems;
            TotalItems = totalItems;
            BytesTransferred = bytesTransferred;
            TotalBytes = totalBytes;
        }

        public string Stage { get; }

        public int CompletedItems { get; }

        public int TotalItems { get; }

        public long BytesTransferred { get; }

        public long TotalBytes { get; }
    }

    public interface IAudioFileSyncTransport
    {
        void PushAudioTarBatch(
            IReadOnlyList<AudioTarPushEntry> entries,
            IProgress<long>? bytesWrittenProgress = null,
            CancellationToken cancellationToken = default);

        void MoveAudioFiles(
            IReadOnlyList<AudioFileMove> moves,
            CancellationToken cancellationToken = default);

        void DeleteAudioFiles(
            IReadOnlyList<string> phoneRelativePaths,
            bool pruneEmptyDirectories,
            CancellationToken cancellationToken = default);

        void NotifyMediaStoreAudioPaths(
            IReadOnlyList<string> phoneRelativePaths,
            CancellationToken cancellationToken = default);
    }

    public interface IAudioSyncManifestStore
    {
        IReadOnlyList<AudioSyncManifestEntry> LoadAll();

        void UpsertBatch(IEnumerable<AudioSyncManifestEntry> entries);

        void RemoveByPcPaths(IEnumerable<string> pcPaths);

        void RemoveByPhonePaths(IEnumerable<string> phoneRelativePaths);

        void Clear();
    }

    public interface IExternalTrackArtworkProvider
    {
        byte[]? TryReadExternalArtwork(string pcTrackPath);
    }
}
