using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace Shmembee.Core.AudioSync
{
    public sealed class AudioTrackTemplateMetadata
    {
        public AudioTrackTemplateMetadata(
            string? artist,
            string? albumArtist,
            string? album,
            string? title,
            int? discNumber,
            int? trackNumber,
            string? rawTrackNumber,
            string sourceFilePath)
        {
            Artist = artist;
            AlbumArtist = albumArtist;
            Album = album;
            Title = title;
            DiscNumber = discNumber;
            TrackNumber = trackNumber;
            RawTrackNumber = rawTrackNumber;
            SourceFilePath = sourceFilePath ?? string.Empty;
        }

        public string? Artist { get; }

        public string? AlbumArtist { get; }

        public string? Album { get; }

        public string? Title { get; }

        public int? DiscNumber { get; }

        public int? TrackNumber { get; }

        public string? RawTrackNumber { get; }

        public string SourceFilePath { get; }
    }

    /// <summary>
    /// Renders MusicBee device-sync naming templates (e.g.
    /// <c>Music\&lt;Artist&gt;\&lt;Album&gt;\&lt;Track#&gt; - &lt;Artist&gt; - &lt;Title&gt;</c>)
    /// to Android relative paths matching MusicBee's observed sanitization rules.
    /// </summary>
    public static class MusicNamingTemplate
    {
        public const string DefaultTemplate =
            @"Music\<Artist>\<Album>\<Track#> - <Artist> - <Title>";

        private static readonly char[] PathSplitChars = { '\\', '/' };
        private static readonly char[] FolderTrimChars = { ' ', '.' };

        private static readonly HashSet<string> SupportedAudioExtensions =
            new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            {
                ".mp3",
                ".m4a",
                ".flac",
                ".ogg",
                ".opus",
                ".wav",
                ".wma",
                ".aac",
                ".alac",
                ".aiff"
            };

        public static bool IsSupportedAudioPath(string? path)
        {
            if (string.IsNullOrWhiteSpace(path))
            {
                return false;
            }

            string extension = GetExtensionSafe(path!);
            return SupportedAudioExtensions.Contains(extension);
        }

        public static string RenderRelativePath(
            string? template,
            AudioTrackTemplateMetadata metadata)
        {
            if (metadata == null)
            {
                throw new ArgumentNullException(nameof(metadata));
            }

            string effectiveTemplate = string.IsNullOrWhiteSpace(template)
                ? DefaultTemplate
                : template!.Trim();

            string[] rawSegments = effectiveTemplate.Split(
                PathSplitChars,
                StringSplitOptions.RemoveEmptyEntries);
            if (rawSegments.Length == 0)
            {
                rawSegments = DefaultTemplate.Split(
                    PathSplitChars,
                    StringSplitOptions.RemoveEmptyEntries);
            }

            string fallbackFileStem = GetFileNameWithoutExtensionSafe(metadata.SourceFilePath);
            string extension = GetExtensionSafe(metadata.SourceFilePath);
            if (string.IsNullOrEmpty(extension))
            {
                extension = ".mp3";
            }

            var renderedSegments = new List<string>(rawSegments.Length);
            for (int index = 0; index < rawSegments.Length; index++)
            {
                bool isLeaf = index == rawSegments.Length - 1;
                string segment = RenderSegment(
                    rawSegments[index],
                    metadata,
                    fallbackFileStem,
                    isLeaf);
                renderedSegments.Add(segment);
            }

            int lastIndex = renderedSegments.Count - 1;
            renderedSegments[lastIndex] = renderedSegments[lastIndex] + extension;
            return string.Join("/", renderedSegments);
        }

        public static IReadOnlyDictionary<string, string> AssignUniqueRelativePaths(
            string? template,
            IReadOnlyList<AudioSourceTrack> tracks)
        {
            if (tracks == null)
            {
                throw new ArgumentNullException(nameof(tracks));
            }

            var assigned = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var claimed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (AudioSourceTrack track in tracks)
            {
                string candidate = RenderRelativePath(template, track.ToTemplateMetadata());
                if (claimed.Add(candidate))
                {
                    assigned[track.PcPath] = candidate;
                    continue;
                }

                string unique = DisambiguateCollision(candidate, claimed);
                claimed.Add(unique);
                assigned[track.PcPath] = unique;
            }

            return assigned;
        }

        private static string DisambiguateCollision(string candidate, HashSet<string> claimed)
        {
            int slash = candidate.LastIndexOf('/');
            string dir = slash >= 0 ? candidate.Substring(0, slash + 1) : string.Empty;
            string leaf = slash >= 0 ? candidate.Substring(slash + 1) : candidate;
            int dot = leaf.LastIndexOf('.');
            string stem = dot > 0 ? leaf.Substring(0, dot) : leaf;
            string ext = dot > 0 ? leaf.Substring(dot) : string.Empty;

            for (int suffix = 2; suffix < 10000; suffix++)
            {
                string next = dir + stem + " (" + suffix.ToString(CultureInfo.InvariantCulture) + ")" + ext;
                if (!claimed.Contains(next))
                {
                    return next;
                }
            }

            return dir + stem + " (" + Guid.NewGuid().ToString("N") + ")" + ext;
        }

        private static string RenderSegment(
            string rawSegment,
            AudioTrackTemplateMetadata metadata,
            string fallbackFileStem,
            bool isLeaf)
        {
            var sb = new StringBuilder(rawSegment.Length + 32);
            int position = 0;
            while (position < rawSegment.Length)
            {
                int open = rawSegment.IndexOf('<', position);
                if (open < 0)
                {
                    sb.Append(ReplaceIllegalPathChars(rawSegment.Substring(position)));
                    break;
                }

                if (open > position)
                {
                    sb.Append(ReplaceIllegalPathChars(rawSegment.Substring(position, open - position)));
                }

                int close = rawSegment.IndexOf('>', open + 1);
                if (close < 0)
                {
                    sb.Append(ReplaceIllegalPathChars(rawSegment.Substring(open)));
                    break;
                }

                string token = rawSegment.Substring(open + 1, close - open - 1).Trim();
                sb.Append(ResolveToken(token, metadata, fallbackFileStem, isLeaf));
                position = close + 1;
            }

            string rendered = sb.ToString();
            if (!isLeaf)
            {
                rendered = rendered.Trim(FolderTrimChars);
                return string.IsNullOrWhiteSpace(rendered)
                    || string.Equals(rendered, ".", StringComparison.Ordinal)
                    || string.Equals(rendered, "..", StringComparison.Ordinal)
                    ? "Unknown"
                    : rendered;
            }

            // MusicBee trims leading spaces when an empty leading token like <Track#>
            // precedes " - <Artist>", producing "- <Artist> - <Title>.mp3", while
            // preserving intentional trailing spaces created by illegal chars (e.g. '?').
            rendered = rendered.TrimStart(' ');
            if (string.IsNullOrWhiteSpace(rendered))
            {
                string fallback = ReplaceIllegalPathChars(fallbackFileStem).Trim();
                return string.IsNullOrWhiteSpace(fallback) ? "Unknown Track" : fallback;
            }

            return rendered;
        }

        private static string ResolveToken(
            string token,
            AudioTrackTemplateMetadata metadata,
            string fallbackFileStem,
            bool isLeaf)
        {
            if (string.Equals(token, "Artist", StringComparison.OrdinalIgnoreCase))
            {
                return SanitizeTokenValue(metadata.Artist, "Unknown Artist", isLeaf);
            }

            if (string.Equals(token, "Album Artist", StringComparison.OrdinalIgnoreCase)
                || string.Equals(token, "AlbumArtist", StringComparison.OrdinalIgnoreCase))
            {
                string? value = !string.IsNullOrWhiteSpace(metadata.AlbumArtist)
                    ? metadata.AlbumArtist
                    : metadata.Artist;
                return SanitizeTokenValue(value, "Unknown Artist", isLeaf);
            }

            if (string.Equals(token, "Album", StringComparison.OrdinalIgnoreCase))
            {
                return SanitizeTokenValue(metadata.Album, "Unknown Album", isLeaf);
            }

            if (string.Equals(token, "Title", StringComparison.OrdinalIgnoreCase))
            {
                string? value = !string.IsNullOrWhiteSpace(metadata.Title)
                    ? metadata.Title
                    : fallbackFileStem;
                return SanitizeTokenValue(value, "Unknown Title", isLeaf);
            }

            if (string.Equals(token, "Track#", StringComparison.OrdinalIgnoreCase))
            {
                return FormatTrackNumber(metadata.RawTrackNumber, metadata.TrackNumber);
            }

            if (string.Equals(token, "Disc#", StringComparison.OrdinalIgnoreCase))
            {
                return metadata.DiscNumber.HasValue && metadata.DiscNumber.Value > 0
                    ? metadata.DiscNumber.Value.ToString(CultureInfo.InvariantCulture)
                    : string.Empty;
            }

            if (string.Equals(token, "Disc-Track#", StringComparison.OrdinalIgnoreCase))
            {
                string trackPart = FormatTrackNumber(metadata.RawTrackNumber, metadata.TrackNumber);
                if (metadata.DiscNumber.HasValue && metadata.DiscNumber.Value > 0)
                {
                    string discPart = metadata.DiscNumber.Value.ToString(CultureInfo.InvariantCulture);
                    return string.IsNullOrEmpty(trackPart) ? discPart : discPart + "-" + trackPart;
                }

                return trackPart;
            }

            return string.Empty;
        }

        private static string SanitizeTokenValue(string? value, string fallback, bool isLeaf)
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                return fallback;
            }

            string replaced = ReplaceIllegalPathChars(value!);
            if (!isLeaf)
            {
                string folder = replaced.Trim(FolderTrimChars);
                return string.IsNullOrWhiteSpace(folder) ? fallback : folder;
            }

            return string.IsNullOrWhiteSpace(replaced) ? fallback : replaced;
        }

        private static string FormatTrackNumber(string? rawTrackNumber, int? parsedTrackNumber)
        {
            if (!string.IsNullOrWhiteSpace(rawTrackNumber))
            {
                string trimmed = rawTrackNumber!.Trim();
                int firstSlash = trimmed.IndexOf('/');
                int lastSlash = trimmed.LastIndexOf('/');
                bool singleSlash = firstSlash >= 0 && firstSlash == lastSlash;
                if (firstSlash < 0 || singleSlash)
                {
                    string numberPart = (singleSlash ? trimmed.Substring(0, firstSlash) : trimmed).Trim();
                    string totalPart = singleSlash ? trimmed.Substring(firstSlash + 1).Trim() : string.Empty;
                    bool validTotal = !singleSlash
                        || totalPart.Length == 0
                        || (int.TryParse(
                            totalPart,
                            NumberStyles.Integer,
                            CultureInfo.InvariantCulture,
                            out int parsedTotal)
                            && parsedTotal >= 0);
                    if (numberPart.Length == 0 && validTotal)
                    {
                        return string.Empty;
                    }

                    if (validTotal
                        && int.TryParse(
                            numberPart,
                            NumberStyles.Integer,
                            CultureInfo.InvariantCulture,
                            out int parsed)
                        && parsed >= 0)
                    {
                        return numberPart.Length < 2
                            ? numberPart.PadLeft(2, '0')
                            : numberPart;
                    }
                }

                return ReplaceIllegalPathChars(trimmed).Trim(' ');
            }

            if (parsedTrackNumber.HasValue && parsedTrackNumber.Value >= 0)
            {
                return parsedTrackNumber.Value < 10
                    ? parsedTrackNumber.Value.ToString("00", CultureInfo.InvariantCulture)
                    : parsedTrackNumber.Value.ToString(CultureInfo.InvariantCulture);
            }

            return string.Empty;
        }

        internal static string ReplaceIllegalPathChars(string value)
        {
            if (string.IsNullOrEmpty(value))
            {
                return string.Empty;
            }

            var sb = new StringBuilder(value.Length);
            foreach (char ch in value)
            {
                if (ch < 0x20
                    || ch == ':'
                    || ch == '?'
                    || ch == '*'
                    || ch == '"'
                    || ch == '<'
                    || ch == '>'
                    || ch == '|'
                    || ch == '/'
                    || ch == '\\')
                {
                    sb.Append(' ');
                }
                else
                {
                    sb.Append(ch);
                }
            }

            return sb.ToString();
        }

        private static string GetFileNameWithoutExtensionSafe(string path)
        {
            if (string.IsNullOrWhiteSpace(path))
            {
                return string.Empty;
            }

            int slash = Math.Max(path.LastIndexOf('/'), path.LastIndexOf('\\'));
            string leaf = slash >= 0 ? path.Substring(slash + 1) : path;
            int dot = leaf.LastIndexOf('.');
            return dot > 0 ? leaf.Substring(0, dot) : leaf;
        }

        private static string GetExtensionSafe(string path)
        {
            if (string.IsNullOrWhiteSpace(path))
            {
                return string.Empty;
            }

            int slash = Math.Max(path.LastIndexOf('/'), path.LastIndexOf('\\'));
            string leaf = slash >= 0 ? path.Substring(slash + 1) : path;
            int dot = leaf.LastIndexOf('.');
            return dot > 0 ? leaf.Substring(dot) : string.Empty;
        }
    }
}
