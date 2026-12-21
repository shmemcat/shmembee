using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Shmembee.Application.Ports;

namespace Shmembee.Infrastructure.Playlists
{
    // Device access is explicit. All ordinary reads use the last complete snapshot.
    public sealed class PhoneReadSnapshot : IPlaylistFileReader,
        IPhonePlaylistSnapshotReader, IPhonePlaylistCatalogReader, IPhoneMediaTrackReader
    {
        private readonly object gate = new object();
        private SnapshotData? current;

        public void Capture(
            IPhonePlaylistSnapshotReader playlistReader,
            IProgressivePhoneMediaPathReader mediaReader,
            CancellationToken cancellationToken,
            IProgress<PhoneMediaTraversalProgress>? progress = null)
        {
            if (playlistReader == null)
            {
                throw new ArgumentNullException(nameof(playlistReader));
            }

            if (mediaReader == null)
            {
                throw new ArgumentNullException(nameof(mediaReader));
            }

            lock (gate)
            {
                InvalidateCore();
                IReadOnlyList<PhoneMediaTrack> tracks = mediaReader is IProgressivePhoneMediaTrackReader trackReader
                    ? trackReader
                        .ReadMediaTracks(cancellationToken, progress)
                        .ToList()
                        .AsReadOnly()
                    : mediaReader
                        .ReadMediaPaths(cancellationToken, progress)
                        .Select(path => new PhoneMediaTrack(path))
                        .ToList()
                        .AsReadOnly();
                IReadOnlyList<string> paths = tracks
                    .Select(track => track.Path)
                    .ToList()
                    .AsReadOnly();
                cancellationToken.ThrowIfCancellationRequested();
                IReadOnlyList<PhonePlaylistContent> files = (
                    playlistReader is ICancellablePhonePlaylistSnapshotReader cancellablePlaylists
                        ? cancellablePlaylists.ReadPlaylistSnapshot(cancellationToken)
                        : playlistReader.ReadPlaylistSnapshot())
                    .Select(Clone)
                    .ToList()
                    .AsReadOnly();
                cancellationToken.ThrowIfCancellationRequested();
                // Reject ambiguous names before making the snapshot available.
                Dictionary<string, PhonePlaylistContent> byName = files.ToDictionary(
                    file => file.BackingName,
                    StringComparer.OrdinalIgnoreCase);
                Interlocked.Exchange(ref current, new SnapshotData(files, byName, paths, tracks));
            }
        }

        public void Invalidate()
        {
            lock (gate)
            {
                InvalidateCore();
            }
        }

        public void UpdatePlaylist(string backingName, byte[]? content)
        {
            if (string.IsNullOrWhiteSpace(backingName))
            {
                throw new ArgumentException("A backing name is required.", nameof(backingName));
            }

            lock (gate)
            {
                SnapshotData? existing = Volatile.Read(ref current);
                if (existing == null)
                {
                    return;
                }

                // Existing entries are already private immutable buffers (Read/ReadPlaylistSnapshot
                // defensively clone on output), so avoid O(K^2) copying of unmodified playlists.
                List<PhonePlaylistContent> updated = existing.Playlists
                    .Where(item => !string.Equals(
                        item.BackingName,
                        backingName,
                        StringComparison.OrdinalIgnoreCase))
                    .ToList();
                if (content != null)
                {
                    string existingId = existing.PlaylistsByName.TryGetValue(
                        backingName,
                        out PhonePlaylistContent? previous)
                        ? previous.Id
                        : backingName;
                    updated.Add(new PhonePlaylistContent(
                        existingId,
                        backingName,
                        (byte[])content.Clone()));
                }

                IReadOnlyList<PhonePlaylistContent> readOnly = updated.AsReadOnly();
                Dictionary<string, PhonePlaylistContent> byName = readOnly.ToDictionary(
                    file => file.BackingName,
                    StringComparer.OrdinalIgnoreCase);
                Interlocked.Exchange(
                    ref current,
                    new SnapshotData(readOnly, byName, existing.MediaPaths, existing.MediaTracks));
            }
        }

        public void ApplyAudioSyncChanges(
            IReadOnlyList<PhoneMediaTrack> upsertedTracks,
            IReadOnlyList<string> removedRelativePaths)
        {
            if (upsertedTracks == null)
            {
                throw new ArgumentNullException(nameof(upsertedTracks));
            }

            if (removedRelativePaths == null)
            {
                throw new ArgumentNullException(nameof(removedRelativePaths));
            }

            if (upsertedTracks.Count == 0 && removedRelativePaths.Count == 0)
            {
                return;
            }

            lock (gate)
            {
                SnapshotData? existing = Volatile.Read(ref current);
                if (existing == null)
                {
                    return;
                }

                var removedSet = new HashSet<string>(
                    removedRelativePaths
                        .Where(path => !string.IsNullOrWhiteSpace(path))
                        .Select(NormalizeMediaKey),
                    StringComparer.OrdinalIgnoreCase);

                var byPath = new Dictionary<string, PhoneMediaTrack>(StringComparer.OrdinalIgnoreCase);
                foreach (PhoneMediaTrack track in existing.MediaTracks)
                {
                    string key = NormalizeMediaKey(track.Path);
                    if (!removedSet.Contains(key))
                    {
                        byPath[key] = track;
                    }
                }

                foreach (PhoneMediaTrack track in upsertedTracks)
                {
                    string key = NormalizeMediaKey(track.Path);
                    byPath[key] = track;
                }

                IReadOnlyList<PhoneMediaTrack> updatedTracks = byPath.Values.ToList().AsReadOnly();
                IReadOnlyList<string> updatedPaths = updatedTracks
                    .Select(track => track.Path)
                    .ToList()
                    .AsReadOnly();
                Interlocked.Exchange(
                    ref current,
                    new SnapshotData(
                        existing.Playlists,
                        existing.PlaylistsByName,
                        updatedPaths,
                        updatedTracks));
            }
        }

        private static string NormalizeMediaKey(string path) =>
            path.Trim().Replace('\\', '/').TrimStart('/');

        private void InvalidateCore()
        {
            Interlocked.Exchange(ref current, null);
        }

        public byte[]? Read(string backingName)
        {
            SnapshotData snapshot = RequireSnapshot();
            return snapshot.PlaylistsByName.TryGetValue(
                backingName,
                out PhonePlaylistContent? file)
                ? (byte[])file.Content.Clone()
                : null;
        }

        public IReadOnlyList<PhonePlaylistContent> ReadPlaylistSnapshot() =>
            RequireSnapshot().Playlists.Select(Clone).ToList().AsReadOnly();

        public IReadOnlyList<PhonePlaylistFile> ListPlaylists() =>
            RequireSnapshot().Playlists
                .Select(file => new PhonePlaylistFile(
                    file.Id,
                    file.BackingName,
                    byteCount: file.Content.Length))
                .ToList();

        public IReadOnlyList<string> ReadMediaPaths() =>
            RequireSnapshot().MediaPaths;

        public IReadOnlyList<PhoneMediaTrack> ReadMediaTracks() =>
            RequireSnapshot().MediaTracks;

        private SnapshotData RequireSnapshot() =>
            Volatile.Read(ref current)
            ?? throw new InvalidOperationException("Load or refresh the phone snapshot first.");

        private static PhonePlaylistContent Clone(PhonePlaylistContent file)
        {
            if (file == null)
            {
                throw new ArgumentException("Playlist snapshot cannot contain null entries.");
            }

            return new PhonePlaylistContent(
                file.Id,
                file.BackingName,
                (byte[])file.Content.Clone());
        }

        private sealed class SnapshotData
        {
            public SnapshotData(
                IReadOnlyList<PhonePlaylistContent> playlists,
                Dictionary<string, PhonePlaylistContent> playlistsByName,
                IReadOnlyList<string> mediaPaths,
                IReadOnlyList<PhoneMediaTrack> mediaTracks)
            {
                Playlists = playlists;
                PlaylistsByName = playlistsByName;
                MediaPaths = mediaPaths;
                MediaTracks = mediaTracks;
            }

            public IReadOnlyList<PhonePlaylistContent> Playlists { get; }

            public Dictionary<string, PhonePlaylistContent> PlaylistsByName { get; }

            public IReadOnlyList<string> MediaPaths { get; }

            public IReadOnlyList<PhoneMediaTrack> MediaTracks { get; }
        }
    }
}
