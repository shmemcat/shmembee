using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading;
using Shmembee.Application.Ports;
using Shmembee.Application.Synchronization;

namespace Shmembee.Infrastructure.Playlists
{
    public sealed class PhonePlaylistStateReader : ICancellablePhonePlaylistReader
    {
        private readonly IPlaylistFileReader reader;
        private readonly M3uPlaylistParser parser;

        public PhonePlaylistStateReader(
            IPlaylistFileReader reader,
            M3uPlaylistParser? parser = null)
        {
            this.reader = reader ?? throw new ArgumentNullException(nameof(reader));
            this.parser = parser ?? new M3uPlaylistParser();
        }

        public PlaylistState Read(string backingName) =>
            Read(backingName, CancellationToken.None);

        public PlaylistState Read(string backingName, CancellationToken cancellationToken)
        {
            byte[]? content = reader is ICancellablePlaylistFileReader cancellable
                ? cancellable.Read(backingName, cancellationToken)
                : reader.Read(backingName);
            if (content == null)
            {
                return State(exists: false, Array.Empty<string>());
            }

            return Parse(backingName, content);
        }

        public PlaylistState Parse(string backingName, byte[] content)
        {
            if (content == null)
            {
                throw new ArgumentNullException(nameof(content));
            }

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
