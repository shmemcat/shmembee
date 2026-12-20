using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using Shmembee.Application.Synchronization;

namespace MusicBeePlugin
{
    internal sealed class MusicBeePlaylistWriter : IMusicBeePlaylistWriter
    {
        private readonly Plugin.MusicBeeApiInterface api;

        public MusicBeePlaylistWriter(Plugin.MusicBeeApiInterface api)
        {
            this.api = api;
        }

        public bool IsAutoPlaylist(string playlistUrl) =>
            !string.IsNullOrWhiteSpace(playlistUrl)
            && ((api.Playlist_GetType != null
                    && api.Playlist_GetType(playlistUrl) == Plugin.PlaylistFormat.Auto)
                || playlistUrl.EndsWith(".xautopf", StringComparison.OrdinalIgnoreCase));

        public PlaylistState Read(string playlistUrl)
        {
            if (api.Playlist_QueryFilesEx == null)
            {
                throw new InvalidOperationException(
                    "MusicBee does not expose playlist reading.");
            }

            if (!api.Playlist_QueryFilesEx(playlistUrl, out string[] files))
            {
                return new PlaylistState(
                    exists: false,
                    PlaylistChecksum.Compute(Array.Empty<string>()),
                    Array.Empty<string>());
            }

            string[] safeFiles = files ?? Array.Empty<string>();
            return new PlaylistState(
                exists: true,
                PlaylistChecksum.Compute(safeFiles),
                new ReadOnlyCollection<string>(safeFiles.ToList()));
        }

        public bool Replace(
            string playlistUrl,
            IReadOnlyList<string> canonicalUrls)
        {
            if (IsAutoPlaylist(playlistUrl))
            {
                throw new InvalidOperationException(
                    "MusicBee Auto-Playlists are read-only and cannot be overwritten. "
                        + "Choose 'Take MusicBee' to push its tracks to the phone instead.");
            }

            if (api.Playlist_SetFiles == null)
            {
                return false;
            }

            return api.Playlist_SetFiles(playlistUrl, canonicalUrls.ToArray());
        }

        public string Create(
            string playlistName,
            IReadOnlyList<string> canonicalUrls)
        {
            if (string.IsNullOrWhiteSpace(playlistName))
            {
                throw new ArgumentException(
                    "A playlist name is required.",
                    nameof(playlistName));
            }

            if (api.Playlist_CreatePlaylist == null)
            {
                throw new InvalidOperationException(
                    "MusicBee does not expose playlist creation.");
            }

            string playlistUrl = api.Playlist_CreatePlaylist(
                string.Empty,
                playlistName,
                canonicalUrls.ToArray());
            if (string.IsNullOrWhiteSpace(playlistUrl))
            {
                throw new InvalidOperationException(
                    "MusicBee rejected playlist creation: " + playlistName);
            }

            return playlistUrl;
        }

        public bool Delete(string playlistUrl)
        {
            if (IsAutoPlaylist(playlistUrl))
            {
                throw new InvalidOperationException(
                    "MusicBee Auto-Playlists cannot be deleted by Shmembee to protect your smart playlist rules. "
                        + "Delete it directly in MusicBee if intended.");
            }

            return api.Playlist_DeletePlaylist != null
                && api.Playlist_DeletePlaylist(playlistUrl);
        }
    }
}
