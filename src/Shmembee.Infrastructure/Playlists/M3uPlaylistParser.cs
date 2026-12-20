using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Text;
using Shmembee.Core.Paths;

namespace Shmembee.Infrastructure.Playlists
{
    public sealed class M3uPlaylistParser
    {
        private static readonly UTF8Encoding StrictUtf8 =
            new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);
        private static readonly UnicodeEncoding StrictUtf16Le =
            new UnicodeEncoding(bigEndian: false, byteOrderMark: false, throwOnInvalidBytes: true);
        private static readonly UnicodeEncoding StrictUtf16Be =
            new UnicodeEncoding(bigEndian: true, byteOrderMark: false, throwOnInvalidBytes: true);
        private static readonly UTF32Encoding StrictUtf32Le =
            new UTF32Encoding(bigEndian: false, byteOrderMark: false, throwOnInvalidCharacters: true);
        private static readonly UTF32Encoding StrictUtf32Be =
            new UTF32Encoding(bigEndian: true, byteOrderMark: false, throwOnInvalidCharacters: true);

        private readonly bool preserveExtendedInfo;
        private readonly string? androidStorageRoot;

        public M3uPlaylistParser(
            bool preserveExtendedInfo = true,
            string? androidStorageRoot = null)
        {
            this.preserveExtendedInfo = preserveExtendedInfo;
            this.androidStorageRoot = TrackPathNormalizer.IsNullOrAsciiWhiteSpace(androidStorageRoot)
                ? null
                : androidStorageRoot;
        }

        public ParsedPlaylist Parse(
            Stream stream,
            string displayName,
            string? backingName)
        {
            if (stream == null)
            {
                throw new ArgumentNullException(nameof(stream));
            }

            if (string.IsNullOrWhiteSpace(displayName))
            {
                throw new ArgumentException(
                    "A display name is required.",
                    nameof(displayName));
            }

            byte[] bytes = ReadAllBytes(stream);
            string decoded = DecodeStrict(bytes);

            var entries = new List<ParsedPlaylistEntry>();
            string? pendingTitle = null;
            int? pendingDurationSeconds = null;

            using (var reader = new StringReader(decoded))
            {
                string? line;
                int lineNumber = 0;
                while ((line = reader.ReadLine()) != null)
                {
                    lineNumber++;
                    string trimmed = TrackPathNormalizer.TrimAsciiWhitespace(line);
                    if (trimmed.Length == 0)
                    {
                        continue;
                    }

                    if (trimmed.StartsWith("#EXTINF:", StringComparison.OrdinalIgnoreCase))
                    {
                        ParseExtendedInfo(
                            trimmed,
                            out pendingDurationSeconds,
                            out pendingTitle);
                        continue;
                    }

                    if (trimmed[0] == '#')
                    {
                        continue;
                    }

                    string normalizedPhonePath = TrackPathNormalizer.NormalizePhonePath(
                        trimmed,
                        androidStorageRoot);
                    if (normalizedPhonePath.Length == 0)
                    {
                        throw new InvalidDataException(
                            "Line " + lineNumber.ToString(CultureInfo.InvariantCulture)
                                + " normalized to an empty phone path.");
                    }

                    entries.Add(new ParsedPlaylistEntry(
                        lineNumber,
                        trimmed,
                        normalizedPhonePath,
                        preserveExtendedInfo ? pendingTitle : null,
                        preserveExtendedInfo ? pendingDurationSeconds : null));
                    pendingTitle = null;
                    pendingDurationSeconds = null;
                }
            }

            return new ParsedPlaylist(displayName, backingName, entries);
        }

        private static byte[] ReadAllBytes(Stream stream)
        {
            if (stream is MemoryStream memoryStream
                && memoryStream.Position == 0
                && memoryStream.TryGetBuffer(out ArraySegment<byte> segment)
                && segment.Offset == 0
                && segment.Count == segment.Array!.Length)
            {
                memoryStream.Position = memoryStream.Length;
                return segment.Array;
            }

            using (var buffer = new MemoryStream())
            {
                stream.CopyTo(buffer);
                return buffer.ToArray();
            }
        }

        private static string DecodeStrict(byte[] bytes)
        {
            Encoding encoding;
            int offset;
            if (bytes.Length >= 4
                && bytes[0] == 0x00
                && bytes[1] == 0x00
                && bytes[2] == 0xFE
                && bytes[3] == 0xFF)
            {
                encoding = StrictUtf32Be;
                offset = 4;
            }
            else if (bytes.Length >= 4
                && bytes[0] == 0xFF
                && bytes[1] == 0xFE
                && bytes[2] == 0x00
                && bytes[3] == 0x00)
            {
                encoding = StrictUtf32Le;
                offset = 4;
            }
            else if (bytes.Length >= 3
                && bytes[0] == 0xEF
                && bytes[1] == 0xBB
                && bytes[2] == 0xBF)
            {
                encoding = StrictUtf8;
                offset = 3;
            }
            else if (bytes.Length >= 2
                && bytes[0] == 0xFE
                && bytes[1] == 0xFF)
            {
                encoding = StrictUtf16Be;
                offset = 2;
            }
            else if (bytes.Length >= 2
                && bytes[0] == 0xFF
                && bytes[1] == 0xFE)
            {
                encoding = StrictUtf16Le;
                offset = 2;
            }
            else
            {
                encoding = StrictUtf8;
                offset = 0;
            }

            return encoding.GetString(bytes, offset, bytes.Length - offset);
        }

        private static void ParseExtendedInfo(
            string line,
            out int? durationSeconds,
            out string? title)
        {
            string value = line.Substring("#EXTINF:".Length);
            int comma = value.IndexOf(',');
            string durationValue = TrackPathNormalizer.TrimAsciiWhitespace(
                comma < 0 ? value : value.Substring(0, comma));
            int parsedDuration;
            durationSeconds = int.TryParse(
                durationValue,
                NumberStyles.AllowLeadingSign,
                CultureInfo.InvariantCulture,
                out parsedDuration)
                ? parsedDuration
                : (int?)null;
            title = comma < 0 || comma == value.Length - 1
                ? null
                : value.Substring(comma + 1);
        }
    }

    public sealed class ParsedPlaylist
    {
        public ParsedPlaylist(
            string displayName,
            string? backingName,
            IEnumerable<ParsedPlaylistEntry> entries)
        {
            DisplayName = displayName;
            BackingName = backingName;
            Entries = new ReadOnlyCollection<ParsedPlaylistEntry>(
                new List<ParsedPlaylistEntry>(entries));
        }

        public string DisplayName { get; }

        public string? BackingName { get; }

        public IReadOnlyList<ParsedPlaylistEntry> Entries { get; }
    }

    public sealed class ParsedPlaylistEntry
    {
        public ParsedPlaylistEntry(
            int lineNumber,
            string sourceValue,
            string normalizedPhonePath,
            string? title,
            int? durationSeconds)
        {
            LineNumber = lineNumber;
            SourceValue = sourceValue;
            NormalizedPhonePath = normalizedPhonePath;
            Title = title;
            DurationSeconds = durationSeconds;
        }

        public int LineNumber { get; }

        public string SourceValue { get; }

        public string NormalizedPhonePath { get; }

        public string? Title { get; }

        public int? DurationSeconds { get; }
    }
}
