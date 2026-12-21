using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Shmembee.Application.Ports;

namespace MusicBeePlugin
{
    internal sealed class MusicBeeLibraryReader : IMusicLibraryReader, IExternalTrackArtworkProvider
    {
        private static readonly Plugin.MetaDataType[] LibraryTagFields =
        {
            Plugin.MetaDataType.Artist,
            Plugin.MetaDataType.TrackTitle,
            Plugin.MetaDataType.AlbumArtist,
            Plugin.MetaDataType.Album,
            Plugin.MetaDataType.DiscNo,
            Plugin.MetaDataType.TrackNo
        };

        private readonly Plugin.MusicBeeApiInterface api;

        public MusicBeeLibraryReader(Plugin.MusicBeeApiInterface api)
        {
            this.api = api;
        }

        public IReadOnlyList<MusicLibraryTrack> ReadLibrary()
        {
            string[] files;
            if (api.Library_QueryFilesEx == null
                || !api.Library_QueryFilesEx("domain=Library", out files)
                || files == null)
            {
                return Array.Empty<MusicLibraryTrack>();
            }

            return files.Select(ReadTrackCore).ToList();
        }

        public MusicLibraryTrack ReadTrack(string url)
        {
            if (string.IsNullOrWhiteSpace(url))
            {
                throw new ArgumentException(
                    "A MusicBee track URL is required.",
                    nameof(url));
            }

            return ReadTrackCore(url);
        }

        public IReadOnlyList<MusicPlaylist> ReadPlaylists()
        {
            if (api.Playlist_QueryPlaylists == null
                || api.Playlist_QueryGetNextPlaylist == null
                || !api.Playlist_QueryPlaylists())
            {
                return Array.Empty<MusicPlaylist>();
            }

            var playlists = new List<MusicPlaylist>();
            string playlistUrl;
            while (!string.IsNullOrEmpty(
                playlistUrl = api.Playlist_QueryGetNextPlaylist()))
            {
                if (api.Playlist_GetType != null
                    && api.Playlist_GetType(playlistUrl) == Plugin.PlaylistFormat.Radio)
                {
                    continue;
                }

                string[] files;
                if (api.Playlist_QueryFilesEx == null
                    || !api.Playlist_QueryFilesEx(playlistUrl, out files)
                    || files == null)
                {
                    files = Array.Empty<string>();
                }

                string name = api.Playlist_GetName == null
                    ? playlistUrl
                    : api.Playlist_GetName(playlistUrl);
                playlists.Add(new MusicPlaylist(playlistUrl, name, files));
            }

            return playlists;
        }

        private MusicLibraryTrack ReadTrackCore(string file)
        {
            string? artist;
            string? title;
            string? albumArtist;
            string? album;
            string? discNo;
            string? trackNo;
            if (api.Library_GetFileTags != null
                && api.Library_GetFileTags(file, LibraryTagFields, out string[] results)
                && results != null
                && results.Length >= LibraryTagFields.Length)
            {
                artist = results[0];
                title = results[1];
                albumArtist = results[2];
                album = results[3];
                discNo = results[4];
                trackNo = results[5];
            }
            else
            {
                artist = GetTag(file, Plugin.MetaDataType.Artist);
                title = GetTag(file, Plugin.MetaDataType.TrackTitle);
                albumArtist = GetTag(file, Plugin.MetaDataType.AlbumArtist);
                album = GetTag(file, Plugin.MetaDataType.Album);
                discNo = GetTag(file, Plugin.MetaDataType.DiscNo);
                trackNo = GetTag(file, Plugin.MetaDataType.TrackNo);
            }

            return new MusicLibraryTrack(
                file,
                artist,
                title,
                ParseDuration(GetProperty(file, Plugin.FilePropertyType.Duration)),
                albumArtist,
                album,
                ParseNumber(discNo),
                ParseNumber(trackNo),
                rawTrackNumber: trackNo);
        }

        public byte[]? TryReadExternalArtwork(string pcTrackPath)
        {
            if (string.IsNullOrWhiteSpace(pcTrackPath) || api.Library_GetArtworkEx == null)
            {
                return null;
            }

            try
            {
                if (api.Library_GetArtworkEx(
                    pcTrackPath,
                    index: 0,
                    retrievePictureData: true,
                    out _,
                    out _,
                    out byte[]? imageData)
                    && imageData != null
                    && imageData.Length > 0)
                {
                    return imageData;
                }
            }
            catch
            {
            }

            return null;
        }

        private string? GetTag(string file, Plugin.MetaDataType type) =>
            api.Library_GetFileTag == null
                ? null
                : api.Library_GetFileTag(file, type);

        private string? GetProperty(string file, Plugin.FilePropertyType type) =>
            api.Library_GetFileProperty == null
                ? null
                : api.Library_GetFileProperty(file, type);

        internal static int? ParseDuration(string? value)
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                return null;
            }

            string trimmed = value!.Trim();
            if (int.TryParse(
                trimmed,
                NumberStyles.Integer,
                CultureInfo.InvariantCulture,
                out int seconds))
            {
                return seconds >= 0 ? seconds : (int?)null;
            }

            string[] parts = trimmed.Split(':');
            if (parts.Length == 2
                && int.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out int minutes)
                && int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out int secs)
                && minutes >= 0 && secs >= 0 && secs < 60)
            {
                return (minutes * 60) + secs;
            }

            if (parts.Length == 3
                && int.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out int hours)
                && int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out int mins)
                && int.TryParse(parts[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out int s)
                && hours >= 0 && mins >= 0 && mins < 60 && s >= 0 && s < 60)
            {
                return (hours * 3600) + (mins * 60) + s;
            }

            return null;
        }

        private static int? ParseNumber(string? value)
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                return null;
            }

            string firstPart = value!.Split('/')[0].Trim();
            return int.TryParse(
                firstPart,
                NumberStyles.Integer,
                CultureInfo.InvariantCulture,
                out int number)
                ? number
                : (int?)null;
        }
    }
}
