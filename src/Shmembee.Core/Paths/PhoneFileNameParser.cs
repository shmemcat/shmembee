using System;
using System.Text;
using System.Text.RegularExpressions;

namespace Shmembee.Core.Paths
{
    public static class PhoneFileNameParser
    {
        private static readonly Regex NumberedPrefix = new Regex(
            @"^(?:(?<disc>\d{1,2})[-.](?<track>\d{1,3})|(?<track>\d{1,3}))(?:(?:\s+-\s+)|(?:\.\s+)|\s+)(?<title>.+)$",
            RegexOptions.CultureInvariant | RegexOptions.Compiled);
        private static readonly Regex CompactNumberedPrefix = new Regex(
            @"^(?<track>\d{1,2})[-_](?<title>[^\d\s].+)$",
            RegexOptions.CultureInvariant | RegexOptions.Compiled);
        private static readonly Regex EmbeddedNumberedPrefix = new Regex(
            @"^.+?(?:\s+-\s+|-)(?<track>\d{1,3})\s+-\s+(?<title>.+)$",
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
            string artistPrefix = (artist ?? string.Empty).Normalize(NormalizationForm.FormC).Trim();
            string normalizedArtist = artistPrefix.Length > 0
                ? NormalizePrefix(artistPrefix)
                : string.Empty;
            bool strippedArtistPrefix = false;

            Match match = NumberedPrefix.Match(title);
            if (!match.Success)
            {
                match = CompactNumberedPrefix.Match(title);
            }

            if (!match.Success && artistPrefix.Length > 0)
            {
                // Strip a matching leading artist prefix before EmbeddedNumberedPrefix so
                // hyphenated artists ending in digits (e.g. "Blink-182 - Song") are not
                // misparsed as a track number.
                if (TryStripLeadingArtistPrefix(title, artistPrefix, normalizedArtist, out string artistRemainder))
                {
                    title = artistRemainder;
                    strippedArtistPrefix = true;
                    while (TryStripLeadingArtistPrefix(title, artistPrefix, normalizedArtist, out string nextRemainder))
                    {
                        title = nextRemainder;
                    }

                    match = NumberedPrefix.Match(title);
                    if (!match.Success)
                    {
                        match = CompactNumberedPrefix.Match(title);
                    }
                }
            }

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

            if (artistPrefix.Length > 0)
            {
                while (TryStripLeadingArtistPrefix(title, artistPrefix, normalizedArtist, out string remainder))
                {
                    title = remainder;
                    strippedArtistPrefix = true;
                }
            }

            string cleanedTitle = title.Normalize(NormalizationForm.FormC).Trim();
            string? embeddedArtist = null;
            string? embeddedTitle = null;
            if (!strippedArtistPrefix)
            {
                TryExtractEmbeddedArtist(cleanedTitle, out embeddedArtist, out embeddedTitle);
            }

            return new PhoneFileNameMetadata(
                cleanedTitle,
                discNumber,
                trackNumber,
                embeddedArtist,
                embeddedTitle);
        }

        private static bool TryStripLeadingArtistPrefix(
            string value,
            string artistPrefix,
            string normalizedArtist,
            out string remainder)
        {
            if (value.StartsWith(
                artistPrefix + " - ",
                StringComparison.OrdinalIgnoreCase))
            {
                string candidate = value.Substring(artistPrefix.Length + 3).TrimStart();
                if (candidate.Length > 0)
                {
                    remainder = candidate;
                    return true;
                }
            }

            if (normalizedArtist.Length > 0)
            {
                int separator = value.IndexOf(" - ", StringComparison.Ordinal);
                if (separator > 0
                    && separator + 3 < value.Length
                    && string.Equals(
                        NormalizePrefix(value.Substring(0, separator)),
                        normalizedArtist,
                        StringComparison.Ordinal))
                {
                    string candidate = value.Substring(separator + 3).TrimStart();
                    if (candidate.Length > 0)
                    {
                        remainder = candidate;
                        return true;
                    }
                }
            }

            remainder = value;
            return false;
        }

        private static void TryExtractEmbeddedArtist(
            string cleanedTitle,
            out string? embeddedArtist,
            out string? embeddedTitle)
        {
            embeddedArtist = null;
            embeddedTitle = null;
            int separator = cleanedTitle.IndexOf(" - ", StringComparison.Ordinal);
            if (separator <= 0 || separator + 3 >= cleanedTitle.Length)
            {
                return;
            }

            string candidateArtist = cleanedTitle.Substring(0, separator).Trim();
            string normalizedCandidateArtist = NormalizePrefix(candidateArtist);
            if (normalizedCandidateArtist.Length == 0)
            {
                return;
            }

            string remainder = cleanedTitle.Substring(separator + 3).Trim();
            if (remainder.Length == 0)
            {
                return;
            }

            while (TryStripLeadingArtistPrefix(
                remainder,
                candidateArtist,
                normalizedCandidateArtist,
                out string stripped))
            {
                remainder = stripped;
            }

            embeddedArtist = candidateArtist;
            embeddedTitle = remainder;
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
            int? trackNumber,
            string? embeddedArtist = null,
            string? embeddedTitle = null)
        {
            Title = title;
            DiscNumber = discNumber;
            TrackNumber = trackNumber;
            EmbeddedArtist = embeddedArtist;
            EmbeddedTitle = embeddedTitle;
        }

        public string Title { get; }

        public int? DiscNumber { get; }

        public int? TrackNumber { get; }

        public string? EmbeddedArtist { get; }

        public string? EmbeddedTitle { get; }
    }
}
