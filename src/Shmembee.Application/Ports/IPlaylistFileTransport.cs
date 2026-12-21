using System;
using System.Collections.Generic;
using System.Threading;

namespace Shmembee.Application.Ports
{
    public interface IPlaylistFileReader
    {
        byte[]? Read(string backingName);
    }

    public interface ICancellablePlaylistFileReader : IPlaylistFileReader
    {
        byte[]? Read(string backingName, CancellationToken cancellationToken);
    }

    public interface IPlaylistFileWriter
    {
        void Replace(string backingName, byte[] content, CancellationToken cancellationToken = default);

        void Delete(string backingName, CancellationToken cancellationToken = default);
    }

    public interface IPlaylistFileTransport : IPlaylistFileReader, IPlaylistFileWriter
    {
    }

    public interface IPhoneConnectionProbe
    {
        void Probe(CancellationToken cancellationToken = default);
    }

    public interface IPhonePlaylistCatalogReader
    {
        IReadOnlyList<PhonePlaylistFile> ListPlaylists();
    }

    public interface IPhonePlaylistSnapshotReader
    {
        IReadOnlyList<PhonePlaylistContent> ReadPlaylistSnapshot();
    }

    public interface ICancellablePhonePlaylistSnapshotReader : IPhonePlaylistSnapshotReader
    {
        IReadOnlyList<PhonePlaylistContent> ReadPlaylistSnapshot(CancellationToken cancellationToken);
    }

    public interface IPhoneMediaPathReader
    {
        IReadOnlyList<string> ReadMediaPaths();
    }

    public interface IProgressivePhoneMediaPathReader : IPhoneMediaPathReader
    {
        IReadOnlyList<string> ReadMediaPaths(
            CancellationToken cancellationToken,
            IProgress<PhoneMediaTraversalProgress>? progress = null);
    }

    public interface IPhoneMediaTrackReader : IPhoneMediaPathReader
    {
        IReadOnlyList<PhoneMediaTrack> ReadMediaTracks();
    }

    public interface IProgressivePhoneMediaTrackReader :
        IProgressivePhoneMediaPathReader,
        IPhoneMediaTrackReader
    {
        IReadOnlyList<PhoneMediaTrack> ReadMediaTracks(
            CancellationToken cancellationToken,
            IProgress<PhoneMediaTraversalProgress>? progress = null);
    }

    public sealed class PhoneMediaTrack
    {
        public PhoneMediaTrack(
            string path,
            string? artist = null,
            string? albumArtist = null,
            string? album = null,
            string? title = null,
            int? durationSeconds = null,
            int? discNumber = null,
            int? trackNumber = null,
            long? sizeBytes = null,
            long? modifiedEpochSeconds = null)
        {
            if (string.IsNullOrWhiteSpace(path))
            {
                throw new ArgumentException("A media path is required.", nameof(path));
            }

            Path = path;
            Artist = NormalizeOptional(artist);
            AlbumArtist = NormalizeOptional(albumArtist);
            Album = NormalizeOptional(album);
            Title = NormalizeOptional(title);
            DurationSeconds = durationSeconds;
            DiscNumber = discNumber;
            TrackNumber = trackNumber;
            SizeBytes = sizeBytes;
            ModifiedEpochSeconds = modifiedEpochSeconds;
        }

        public string Path { get; }

        public string? Artist { get; }

        public string? AlbumArtist { get; }

        public string? Album { get; }

        public string? Title { get; }

        public int? DurationSeconds { get; }

        public int? DiscNumber { get; }

        public int? TrackNumber { get; }

        public long? SizeBytes { get; }

        public long? ModifiedEpochSeconds { get; }

        public bool HasAudioMetadata =>
            Artist != null
            || AlbumArtist != null
            || Album != null
            || Title != null
            || DurationSeconds.HasValue
            || DiscNumber.HasValue
            || TrackNumber.HasValue;

        private static string? NormalizeOptional(string? value) =>
            string.IsNullOrWhiteSpace(value) ? null : value!.Trim();
    }

    public sealed class PhoneMediaTraversalProgress
    {
        public PhoneMediaTraversalProgress(
            int objectsScanned,
            int foldersCompleted,
            int foldersPending,
            int mediaFilesFound)
        {
            ObjectsScanned = objectsScanned;
            FoldersCompleted = foldersCompleted;
            FoldersPending = foldersPending;
            MediaFilesFound = mediaFilesFound;
        }

        public int ObjectsScanned { get; }
        public int FoldersCompleted { get; }
        public int FoldersPending { get; }
        public int MediaFilesFound { get; }
    }

    public sealed class PhonePlaylistContent
    {
        public PhonePlaylistContent(
            string id,
            string backingName,
            byte[] content)
        {
            if (string.IsNullOrWhiteSpace(id))
            {
                throw new ArgumentException("A playlist identity is required.", nameof(id));
            }

            if (string.IsNullOrWhiteSpace(backingName))
            {
                throw new ArgumentException("A backing name is required.", nameof(backingName));
            }

            Id = id.Trim();
            BackingName = backingName.Trim();
            Content = content ?? throw new ArgumentNullException(nameof(content));
        }

        public string Id { get; }

        public string BackingName { get; }

        public byte[] Content { get; }
    }

    public sealed class PhonePlaylistFile
    {
        public PhonePlaylistFile(
            string id,
            string backingName,
            string? displayName = null,
            long? byteCount = null)
        {
            if (string.IsNullOrWhiteSpace(id))
            {
                throw new ArgumentException("A playlist identity is required.", nameof(id));
            }

            if (string.IsNullOrWhiteSpace(backingName))
            {
                throw new ArgumentException("A backing name is required.", nameof(backingName));
            }

            Id = id.Trim();
            BackingName = backingName.Trim();
            DisplayName = string.IsNullOrWhiteSpace(displayName)
                ? StripExtension(BackingName)
                : displayName!.Trim();
            ByteCount = byteCount;
        }

        public string Id { get; }

        public string BackingName { get; }

        public string DisplayName { get; }

        public long? ByteCount { get; }

        private static string StripExtension(string name)
        {
            int separator = Math.Max(name.LastIndexOf('/'), name.LastIndexOf('\\'));
            string leaf = separator < 0 ? name : name.Substring(separator + 1);
            int dot = leaf.LastIndexOf('.');
            return dot <= 0 ? leaf : leaf.Substring(0, dot);
        }
    }

    public interface ISidecarFileTransport
    {
        byte[]? ReadSidecar(string fileName, CancellationToken cancellationToken = default);

        void WriteSidecar(string fileName, byte[] content, CancellationToken cancellationToken = default);
    }
}
