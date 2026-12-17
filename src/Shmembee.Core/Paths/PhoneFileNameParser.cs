using System;
using System.Text;
using System.Text.RegularExpressions;

namespace Shmembee.Core.Paths
{
    public static class PhoneFileNameParser
    {
        private static readonly Regex NumberedPrefix = new Regex(
            @"^(?:(?<disc>\d{1,2})-(?<track>\d{1,3})|(?<track>\d{1,3}))(?:(?:\s+-\s+)|\s+)(?<title>.+)$",
            RegexOptions.CultureInvariant | RegexOptions.Compiled);
        private static readonly Regex EmbeddedNumberedPrefix = new Regex(
            @"^.+?-(?<track>\d{1,3})\s+-\s+(?<title>.+)$",
            RegexOptions.CultureInvariant | RegexOptions.Compiled);
        private static readonly Regex MissingTrackNumberPrefix = new Regex(
            @"^\d{1,2}-\s+-\s+(?<title>.+)$",
            RegexOptions.CultureInvariant | RegexOptions.Compiled);
        private static readonly Regex LeadingPlaceholderPrefix = new Regex(
            @"^\s*(?:#\s*)?-\s*",
            RegexOptions.CultureInvariant | RegexOptions.Compiled);

        public static PhoneFileNameMetadata Parse(
            string fileName,
            string? artist = null)
        {
            if (fileName == null)
            {
                throw new ArgumentNullException(nameof(fileName));
            }

            string title = StripFileExtension(fileName)
                .Normalize(NormalizationForm.FormC)
                .Trim();
            Match match = NumberedPrefix.Match(title);
            if (!match.Success)
            {
                match = EmbeddedNumberedPrefix.Match(title);
            }

            bool missingTrackNumber = false;
            if (!match.Success)
            {
                match = MissingTrackNumberPrefix.Match(title);
                missingTrackNumber = match.Success;
            }

            int? discNumber = null;
            int? trackNumber = null;
            if (match.Success)
            {
                if (!missingTrackNumber
                    && int.TryParse(match.Groups["disc"].Value, out int disc))
                {
                    discNumber = disc;
                }

                if (int.TryParse(match.Groups["track"].Value, out int track))
                {
                    trackNumber = track;
                }

                title = match.Groups["title"].Value;
            }
            else
            {
                title = LeadingPlaceholderPrefix.Replace(title, string.Empty);
            }

            string artistPrefix = (artist ?? string.Empty).Normalize(NormalizationForm.FormC).Trim();
            if (artistPrefix.Length > 0
                && title.StartsWith(
                    artistPrefix + " - ",
                    StringComparison.OrdinalIgnoreCase))
            {
                title = title.Substring(artistPrefix.Length + 3);
            }
            else if (artistPrefix.Length > 0)
            {
                int separator = title.IndexOf(
                    " - ",
                    StringComparison.Ordinal);
                if (separator > 0)
                {
                    string normalizedArtist = NormalizePrefix(artistPrefix);
                    if (normalizedArtist.Length > 0
                        && string.Equals(
                            NormalizePrefix(title.Substring(0, separator)),
                            normalizedArtist,
                            StringComparison.Ordinal))
                    {
                        title = title.Substring(separator + 3);
                    }
                }
            }

            return new PhoneFileNameMetadata(
                title.Normalize(NormalizationForm.FormC).Trim(),
                discNumber,
                trackNumber);
        }

        private static string StripFileExtension(string fileName)
        {
            int separator = Math.Max(fileName.LastIndexOf('/'), fileName.LastIndexOf('\\'));
            string leaf = separator < 0 ? fileName : fileName.Substring(separator + 1);
            int dot = leaf.LastIndexOf('.');
            return dot <= 0 ? leaf : leaf.Substring(0, dot);
        }

        private static string NormalizePrefix(string value)
        {
            string canonical = value.Normalize(NormalizationForm.FormD);
            var normalized = new StringBuilder(canonical.Length);
            foreach (char character in canonical)
            {
                if (char.IsLetterOrDigit(character))
                {
                    normalized.Append(char.ToUpperInvariant(character));
                }
            }

            return normalized.ToString();
        }
    }

    public sealed class PhoneFileNameMetadata
    {
        public PhoneFileNameMetadata(
            string title,
            int? discNumber,
            int? trackNumber)
        {
            Title = title;
            DiscNumber = discNumber;
            TrackNumber = trackNumber;
        }

        public string Title { get; }

        public int? DiscNumber { get; }

        public int? TrackNumber { get; }
    }
}
