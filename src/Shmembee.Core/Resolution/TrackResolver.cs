using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Shmembee.Core.Paths;

namespace Shmembee.Core.Resolution
{
    public sealed class TrackResolver
    {
        private static readonly Regex FeaturedTitleSuffix = new Regex(
            @"\s*(?:[\(\[]\s*)?\b(?:feat\.?|ft\.?|featuring)\s+(?<guests>[^()\[\]]+)[)\]]?\s*$",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);
        private static readonly Regex ReleaseEditionTitleSuffix = new Regex(
            @"\s*(?:[\(\[]\s*(?:(?:\d{4}\s+)?remaster(?:ed)?(?:\s+\d{4})?|album\s+version|explicit|clean|bonus\s+track(?:\s+version)?|digital(?:\s+(?:edition|version))?)\s*[\)\]]|\s+-\s+(?:(?:\d{4}\s+)?remaster(?:ed)?(?:\s+\d{4})?|album\s+version|explicit|clean|bonus\s+track))\s*$",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);
        private static readonly Regex ArtistSeparator = new Regex(
            @"\s*(?:[,;&/]|\s{2,}|\b(?:feat\.?|ft\.?|featuring)\s+)\s*",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);
        private static readonly Regex LeadingAlbumYearPrefix = new Regex(
            @"^\s*(?:[\(\[]\s*\d{4}\s*[\)\]]\s*(?:[-–—]\s*)?|\d{4}\s*[-–—]\s*)",
            RegexOptions.CultureInvariant | RegexOptions.Compiled);
        private static readonly Regex TrailingAlbumQualifier = new Regex(
            @"\s*(?:[\(\[]\s*(?:\d{4}|(?:disc|disk|cd)\s*\d+|(?:super\s+)?deluxe(?:\s+(?:edition|version))?|expanded(?:\s+(?:edition|version))?|special(?:\s+(?:edition|version))?|collector'?s(?:\s+edition)?|anniversary(?:\s+edition)?|bonus\s+track(?:\s+version)?|(?:\d{4}\s+)?remaster(?:ed)?(?:\s+\d{4})?|original\s+(?:motion\s+picture\s+)?soundtrack|ost|explicit|clean|ep|single)\s*[\)\]]|(?:[-–—:]|\s{2,}|\s)\s*(?:original\s+(?:motion\s+picture\s+)?soundtrack|ost|(?:super\s+)?deluxe\s+(?:edition|version)|expanded\s+(?:edition|version)|special\s+(?:edition|version)|bonus\s+track\s+version|(?:\d{4}\s+)?remastered(?:\s+edition)?|(?:disc|disk|cd)\s*\d+|ep))\s*$",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);
        private static readonly Regex AmpersandOrPlusToken = new Regex(
            @"(?:\s*&\s*|\s+\+\s+)",
            RegexOptions.CultureInvariant | RegexOptions.Compiled);
        private static readonly Regex LeadingThePrefix = new Regex(
            @"^\s*the\s+",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);
        private static readonly Regex TrailingTheSuffix = new Regex(
            @",\s*the\s*$",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);
        private static readonly string VariousArtistsKey = NormalizeMetadata("Various Artists");
        private static readonly string VariousArtistsFoldedKey = NormalizeArtistFolded("Various Artists");
        private readonly bool requireUniqueMatches;

        internal static string ReplacementTitleKey(string title) =>
            NormalizeMetadata(StripReplacementTitleSuffixes(title));

        internal static string ReplacementTitleKeyFolded(string title) =>
            NormalizeMetadataFolded(StripReplacementTitleSuffixes(title));

        internal static string StripReplacementTitleSuffixes(string title)
        {
            if (string.IsNullOrWhiteSpace(title))
            {
                return string.Empty;
            }

            string current = title.Trim();
            for (int iteration = 0; iteration < 4; iteration++)
            {
                string next = FeaturedTitleSuffix.Replace(current, string.Empty).Trim();
                next = ReleaseEditionTitleSuffix.Replace(next, string.Empty).Trim();
                if (next.Length == 0 || string.Equals(next, current, StringComparison.Ordinal))
                {
                    break;
                }

                current = next;
            }

            return current;
        }

        internal static string PrimaryArtistKey(string? artist)
        {
            if (string.IsNullOrWhiteSpace(artist))
            {
                return string.Empty;
            }

            string trimmed = artist!.Trim();
            string first = ArtistSeparator.Split(trimmed)[0];
            string primary = NormalizeMetadata(first);
            return primary.Length > 0 ? primary : NormalizeMetadata(trimmed);
        }

        internal static string PrimaryArtistFoldedKey(string? artist)
        {
            if (string.IsNullOrWhiteSpace(artist))
            {
                return string.Empty;
            }

            string trimmed = artist!.Trim();
            string first = ArtistSeparator.Split(trimmed)[0];
            string primary = NormalizeArtistFolded(first);
            return primary.Length > 0 ? primary : NormalizeArtistFolded(trimmed);
        }

        private static string CreditedArtistKey(string? artist, string? title)
        {
            if (string.IsNullOrWhiteSpace(artist) || string.IsNullOrWhiteSpace(title))
            {
                return string.Empty;
            }

            Match featured = FeaturedTitleSuffix.Match(title!);
            return featured.Success
                ? NormalizeMetadata(artist! + featured.Groups["guests"].Value)
                : string.Empty;
        }

        private static string CreditedArtistFoldedKey(string? artist, string? title)
        {
            if (string.IsNullOrWhiteSpace(artist) || string.IsNullOrWhiteSpace(title))
            {
                return string.Empty;
            }

            Match featured = FeaturedTitleSuffix.Match(title!);
            return featured.Success
                ? NormalizeArtistFolded(artist! + " " + featured.Groups["guests"].Value)
                : string.Empty;
        }

        internal static bool ReplacementArtistMatches(
            LibraryTrack track,
            TrackReference reference)
        {
            if (MetadataEquals(track.Artist, reference.Artist)
                || FoldedArtistEquals(track.Artist, reference.Artist))
            {
                return true;
            }

            string artist = PrimaryArtistKey(reference.Artist);
            string albumArtist = PrimaryArtistKey(reference.AlbumArtist);
            string libraryArtist = PrimaryArtistKey(track.Artist);
            string libraryAlbumArtist = PrimaryArtistKey(track.AlbumArtist);
            if ((artist.Length > 0 && libraryArtist.Length > 0
                    && artist == libraryArtist)
                || (libraryArtist.Length > 0
                    && CreditedArtistKey(reference.Artist, reference.Title)
                        == NormalizeMetadata(track.Artist!))
                || (artist.Length > 0
                    && CreditedArtistKey(track.Artist, track.Title)
                        == NormalizeMetadata(reference.Artist!))
                || (albumArtist.Length > 0 && libraryAlbumArtist.Length > 0
                    && albumArtist == libraryAlbumArtist
                    && albumArtist != VariousArtistsKey))
            {
                return true;
            }

            string foldedArtist = PrimaryArtistFoldedKey(reference.Artist);
            string foldedAlbumArtist = PrimaryArtistFoldedKey(reference.AlbumArtist);
            string foldedLibraryArtist = PrimaryArtistFoldedKey(track.Artist);
            string foldedLibraryAlbumArtist = PrimaryArtistFoldedKey(track.AlbumArtist);
            return (foldedArtist.Length > 0 && foldedLibraryArtist.Length > 0
                    && foldedArtist == foldedLibraryArtist)
                || (foldedLibraryArtist.Length > 0
                    && CreditedArtistFoldedKey(reference.Artist, reference.Title)
                        == NormalizeArtistFolded(track.Artist!))
                || (foldedArtist.Length > 0
                    && CreditedArtistFoldedKey(track.Artist, track.Title)
                        == NormalizeArtistFolded(reference.Artist!))
                || (foldedAlbumArtist.Length > 0 && foldedLibraryAlbumArtist.Length > 0
                    && foldedAlbumArtist == foldedLibraryAlbumArtist
                    && foldedAlbumArtist != VariousArtistsFoldedKey)
                || (foldedArtist.Length > 0 && foldedLibraryAlbumArtist.Length > 0
                    && foldedArtist == foldedLibraryAlbumArtist
                    && foldedArtist != VariousArtistsFoldedKey)
                || (foldedAlbumArtist.Length > 0 && foldedLibraryArtist.Length > 0
                    && foldedAlbumArtist == foldedLibraryArtist
                    && foldedAlbumArtist != VariousArtistsFoldedKey);
        }

        public TrackResolver(bool requireUniqueMatches = true)
        {
            this.requireUniqueMatches = requireUniqueMatches;
        }

        public ResolutionResult Resolve(
            TrackReference reference,
            IEnumerable<LibraryTrack> library,
            IReadOnlyDictionary<string, string>? approvedMappings = null)
        {
            return CreateIndex(library).Resolve(reference, approvedMappings);
        }

        public TrackResolverIndex CreateIndex(IEnumerable<LibraryTrack> library)
        {
            return new TrackResolverIndex(
                library,
                requireUniqueMatches);
        }

        internal static ResolutionResult? FromCandidates(
            IReadOnlyList<LibraryTrack> candidates,
            MatchConfidence confidence,
            string reason,
            bool requireUniqueMatches)
        {
            if (candidates.Count == 0)
            {
                return null;
            }

            if (candidates.Count == 1)
            {
                return ResolutionResult.Matched(candidates[0], confidence, reason);
            }

            List<LibraryTrack> distinct = candidates
                .GroupBy(
                    track => track.NormalizedUrl,
                    StringComparer.Ordinal)
                .Select(group => group.First())
                .ToList();
            return distinct.Count == 1 || !requireUniqueMatches
                ? ResolutionResult.Matched(distinct[0], confidence, reason)
                : ResolutionResult.Ambiguous(distinct, confidence, reason);
        }

        internal static bool DurationMatches(int? first, int? second) =>
            !first.HasValue
            || !second.HasValue
            || Math.Abs(first.Value - second.Value) <= 2;

        internal static bool OptionalNumberMatches(int? library, int? reference) =>
            !reference.HasValue
            || !library.HasValue
            || library == reference;

        internal static bool MetadataEquals(string? first, string? second)
        {
            if (string.IsNullOrWhiteSpace(first)
                || string.IsNullOrWhiteSpace(second))
            {
                return false;
            }

            return string.Equals(
                NormalizeMetadata(first!),
                NormalizeMetadata(second!),
                StringComparison.Ordinal);
        }

        internal static bool FoldedMetadataEquals(string? first, string? second)
        {
            if (string.IsNullOrWhiteSpace(first)
                || string.IsNullOrWhiteSpace(second))
            {
                return false;
            }

            string left = NormalizeMetadataFolded(first!);
            string right = NormalizeMetadataFolded(second!);
            return left.Length > 0
                && string.Equals(left, right, StringComparison.Ordinal);
        }

        internal static bool FoldedArtistEquals(string? first, string? second)
        {
            if (string.IsNullOrWhiteSpace(first)
                || string.IsNullOrWhiteSpace(second))
            {
                return false;
            }

            string left = NormalizeArtistFolded(first!);
            string right = NormalizeArtistFolded(second!);
            return left.Length > 0
                && string.Equals(left, right, StringComparison.Ordinal);
        }

        internal static bool ExactMetadataEquals(string? first, string? second) =>
            !string.IsNullOrWhiteSpace(first)
            && !string.IsNullOrWhiteSpace(second)
            && string.Equals(
                first!.Trim().Normalize(NormalizationForm.FormC),
                second!.Trim().Normalize(NormalizationForm.FormC),
                StringComparison.OrdinalIgnoreCase);

        internal static bool OptionalMetadataMatches(
            string? libraryValue,
            string? referenceValue) =>
            string.IsNullOrWhiteSpace(referenceValue)
            || MetadataEquals(libraryValue, referenceValue);

        internal static bool OptionalAlbumMatches(
            string? libraryAlbum,
            string? referenceAlbum) =>
            string.IsNullOrWhiteSpace(referenceAlbum)
            || MetadataEquals(libraryAlbum, referenceAlbum)
            || FoldedMetadataEquals(libraryAlbum, referenceAlbum)
            || BaseAlbumMatches(libraryAlbum, referenceAlbum);

        internal static bool BaseAlbumMatches(string? first, string? second)
        {
            if (string.IsNullOrWhiteSpace(first) || string.IsNullOrWhiteSpace(second))
            {
                return false;
            }

            string left = BaseAlbumKey(first!);
            string right = BaseAlbumKey(second!);
            return left.Length > 0
                && string.Equals(left, right, StringComparison.Ordinal);
        }

        internal static string BaseAlbumKey(string album)
        {
            if (string.IsNullOrWhiteSpace(album))
            {
                return string.Empty;
            }

            string current = LeadingAlbumYearPrefix.Replace(album.Trim(), string.Empty).Trim();
            for (int iteration = 0; iteration < 4; iteration++)
            {
                string next = TrailingAlbumQualifier.Replace(current, string.Empty).Trim();
                if (next.Length == 0 || string.Equals(next, current, StringComparison.Ordinal))
                {
                    break;
                }

                current = next;
            }

            string key = NormalizeMetadataFolded(current);
            return key.Length > 0 ? key : NormalizeMetadataFolded(album);
        }

        internal static bool ArtistOrAlbumArtistMatches(
            LibraryTrack track,
            TrackReference reference) =>
            (string.IsNullOrWhiteSpace(reference.Artist)
                && string.IsNullOrWhiteSpace(reference.AlbumArtist))
            || MetadataEquals(track.Artist, reference.Artist)
            || MetadataEquals(track.AlbumArtist, reference.AlbumArtist)
            || FoldedArtistEquals(track.Artist, reference.Artist)
            || FoldedArtistEquals(track.AlbumArtist, reference.AlbumArtist);

        internal static string NormalizeMetadata(string value)
        {
            string canonical = value.Normalize(NormalizationForm.FormD);
            var normalized = new StringBuilder(canonical.Length);
            for (int index = 0; index < canonical.Length; index++)
            {
                if (char.IsSurrogatePair(canonical, index))
                {
                    System.Globalization.UnicodeCategory surrogateCategory =
                        char.GetUnicodeCategory(canonical, index);
                    if (char.IsLetterOrDigit(canonical, index)
                        || surrogateCategory == System.Globalization.UnicodeCategory.NonSpacingMark
                        || surrogateCategory == System.Globalization.UnicodeCategory.SpacingCombiningMark
                        || surrogateCategory == System.Globalization.UnicodeCategory.EnclosingMark)
                    {
                        normalized.Append(canonical, index, 2);
                    }

                    index++;
                    continue;
                }

                char character = canonical[index];
                System.Globalization.UnicodeCategory category =
                    char.GetUnicodeCategory(character);
                if (char.IsLetterOrDigit(character)
                    || category == System.Globalization.UnicodeCategory.NonSpacingMark
                    || category == System.Globalization.UnicodeCategory.SpacingCombiningMark
                    || category == System.Globalization.UnicodeCategory.EnclosingMark)
                {
                    normalized.Append(char.ToUpperInvariant(character));
                }
            }

            return normalized.ToString().Normalize(NormalizationForm.FormC);
        }

        internal static bool IsVariousArtists(string? value)
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                return false;
            }

            string normalized = NormalizeMetadata(value!);
            return normalized == VariousArtistsKey
                || NormalizeArtistFolded(value!) == VariousArtistsFoldedKey;
        }

        internal static bool TitlesCompatible(LibraryTrack candidate, TrackReference reference)
        {
            if (string.IsNullOrWhiteSpace(candidate.Title) || string.IsNullOrWhiteSpace(reference.Title))
            {
                return true;
            }

            if (MetadataEquals(candidate.Title, reference.Title)
                || FoldedMetadataEquals(candidate.Title, reference.Title))
            {
                return true;
            }

            string candidateReplacement = ReplacementTitleKey(candidate.Title!);
            string referenceReplacement = ReplacementTitleKey(reference.Title!);
            if (candidateReplacement.Length > 0
                && string.Equals(candidateReplacement, referenceReplacement, StringComparison.Ordinal))
            {
                return true;
            }

            string candidateFoldedReplacement = ReplacementTitleKeyFolded(candidate.Title!);
            string referenceFoldedReplacement = ReplacementTitleKeyFolded(reference.Title!);
            if (candidateFoldedReplacement.Length > 0
                && string.Equals(candidateFoldedReplacement, referenceFoldedReplacement, StringComparison.Ordinal))
            {
                return true;
            }

            foreach (string altCandidate in EnumerateAlternateTitles(candidate))
            {
                if (FoldedMetadataEquals(altCandidate, reference.Title)
                    || (referenceFoldedReplacement.Length > 0
                        && string.Equals(
                            ReplacementTitleKeyFolded(altCandidate),
                            referenceFoldedReplacement,
                            StringComparison.Ordinal)))
                {
                    return true;
                }
            }

            foreach (string altReference in EnumerateAlternateTitles(
                reference.Title,
                reference.Artist,
                reference.AlbumArtist))
            {
                if (FoldedMetadataEquals(candidate.Title, altReference)
                    || (candidateFoldedReplacement.Length > 0
                        && string.Equals(
                            candidateFoldedReplacement,
                            ReplacementTitleKeyFolded(altReference),
                            StringComparison.Ordinal)))
                {
                    return true;
                }
            }

            return false;
        }

        internal static string NormalizeMetadataFolded(string value)
        {
            string expanded = value.IndexOf('&') >= 0 || value.IndexOf('+') >= 0
                ? AmpersandOrPlusToken.Replace(value, " AND ")
                : value;
            string canonical = expanded.Normalize(NormalizationForm.FormD);
            var normalized = new StringBuilder(canonical.Length);
            for (int index = 0; index < canonical.Length; index++)
            {
                if (char.IsSurrogatePair(canonical, index))
                {
                    if (char.IsLetterOrDigit(canonical, index))
                    {
                        normalized.Append(canonical, index, 2);
                    }

                    index++;
                    continue;
                }

                char character = canonical[index];
                if (char.IsLetterOrDigit(character))
                {
                    normalized.Append(char.ToUpperInvariant(character));
                }
            }

            return normalized.ToString().Normalize(NormalizationForm.FormC);
        }

        internal static string NormalizeArtistFolded(string value)
        {
            string trimmed = value.Trim();
            string withoutArticle = trimmed;
            if (trimmed.IndexOf("the", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                withoutArticle = LeadingThePrefix.Replace(withoutArticle, string.Empty);
                withoutArticle = TrailingTheSuffix.Replace(withoutArticle, string.Empty);
            }

            string folded = NormalizeMetadataFolded(withoutArticle);
            return folded.Length > 0 ? folded : NormalizeMetadataFolded(trimmed);
        }

        internal static IEnumerable<string> EnumerateAlternateTitles(
            LibraryTrack track) =>
            EnumerateAlternateTitles(track.Title, track.Artist, track.AlbumArtist);

        internal static IEnumerable<string> EnumerateAlternateTitles(
            string? rawTitle,
            string? rawArtist,
            string? rawAlbumArtist = null)
        {
            string title = (rawTitle ?? string.Empty).Trim();
            if (title.Length == 0
                || (title.IndexOf(" - ", StringComparison.Ordinal) < 0
                    && title.IndexOf(" / ", StringComparison.Ordinal) < 0))
            {
                yield break;
            }

            var yielded = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { title };
            string[] candidateArtists = new[] { rawArtist, rawAlbumArtist }
                .Where(value => !string.IsNullOrWhiteSpace(value))
                .Select(value => value!.Trim())
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray();
            string[] separators = { " - ", " / " };

            foreach (string artist in candidateArtists)
            {
                string foldedArtist = NormalizeMetadataFolded(artist);
                string current = title;
                for (int iteration = 0; iteration < 8; iteration++)
                {
                    string? next = null;
                    foreach (string separator in separators)
                    {
                        if (current.StartsWith(
                            artist + separator,
                            StringComparison.OrdinalIgnoreCase))
                        {
                            string candidate = current.Substring(artist.Length + separator.Length).Trim();
                            if (candidate.Length > 0)
                            {
                                next = candidate;
                                break;
                            }
                        }

                        if (foldedArtist.Length > 0)
                        {
                            int separatorIndex = current.IndexOf(separator, StringComparison.Ordinal);
                            if (separatorIndex > 0
                                && separatorIndex + separator.Length < current.Length
                                && string.Equals(
                                    NormalizeMetadataFolded(current.Substring(0, separatorIndex)),
                                    foldedArtist,
                                    StringComparison.Ordinal))
                            {
                                string candidate = current.Substring(separatorIndex + separator.Length).Trim();
                                if (candidate.Length > 0)
                                {
                                    next = candidate;
                                    break;
                                }
                            }
                        }
                    }

                    if (next == null)
                    {
                        break;
                    }

                    if (yielded.Add(next))
                    {
                        yield return next;
                    }

                    current = next;
                }
            }
        }
    }

    public sealed class TrackResolverIndex
    {
        private readonly bool requireUniqueMatches;
        private readonly Dictionary<string, List<LibraryTrack>> urls;
        private readonly Dictionary<string, List<LibraryTrack>> phonePaths;
        private readonly Dictionary<string, List<LibraryTrack>> suffixes;
        private readonly Dictionary<string, List<LibraryTrack>> fileNames;
        private readonly Dictionary<string, List<LibraryTrack>> fileStems;
        private readonly Dictionary<string, List<LibraryTrack>> artistTitles;
        private readonly Dictionary<string, List<LibraryTrack>> foldedArtistTitles;
        private readonly Dictionary<string, List<LibraryTrack>> titles;
        private readonly Dictionary<string, List<LibraryTrack>> foldedTitles;
        private readonly Dictionary<string, List<LibraryTrack>> replacementTitles;
        private readonly Dictionary<string, List<LibraryTrack>> foldedReplacementTitles;

        internal TrackResolverIndex(
            IEnumerable<LibraryTrack> library,
            bool requireUniqueMatches)
        {
            if (library == null)
            {
                throw new ArgumentNullException(nameof(library));
            }

            this.requireUniqueMatches = requireUniqueMatches;
            urls = new Dictionary<string, List<LibraryTrack>>(StringComparer.Ordinal);
            phonePaths = new Dictionary<string, List<LibraryTrack>>(
                StringComparer.OrdinalIgnoreCase);
            suffixes = new Dictionary<string, List<LibraryTrack>>(
                StringComparer.OrdinalIgnoreCase);
            fileNames = new Dictionary<string, List<LibraryTrack>>(
                StringComparer.Ordinal);
            fileStems = new Dictionary<string, List<LibraryTrack>>(
                StringComparer.Ordinal);
            artistTitles = new Dictionary<string, List<LibraryTrack>>(
                StringComparer.Ordinal);
            foldedArtistTitles = new Dictionary<string, List<LibraryTrack>>(
                StringComparer.Ordinal);
            titles = new Dictionary<string, List<LibraryTrack>>(
                StringComparer.Ordinal);
            foldedTitles = new Dictionary<string, List<LibraryTrack>>(
                StringComparer.Ordinal);
            replacementTitles = new Dictionary<string, List<LibraryTrack>>(
                StringComparer.Ordinal);
            foldedReplacementTitles = new Dictionary<string, List<LibraryTrack>>(
                StringComparer.Ordinal);

            var seenTitles = new HashSet<string>(StringComparer.Ordinal);
            var seenFoldedTitles = new HashSet<string>(StringComparer.Ordinal);
            var seenReplacement = new HashSet<string>(StringComparer.Ordinal);
            var seenFoldedReplacement = new HashSet<string>(StringComparer.Ordinal);

            foreach (LibraryTrack track in library)
            {
                Add(urls, track.NormalizedUrl, track);
                string fileNameKey = TrackPathNormalizer.GetFileNameKey(track.Url);
                if (fileNameKey.Length > 0)
                {
                    Add(fileNames, fileNameKey, track);
                }

                string fileStemKey = TrackPathNormalizer.GetNormalizedFileStemKey(track.Url);
                if (fileStemKey.Length > 0)
                {
                    Add(fileStems, fileStemKey, track);
                }

                foreach (string suffix in EnumerateSuffixes(track.Url))
                {
                    Add(suffixes, suffix, track);
                }

                foreach (string alias in track.PhoneAliases)
                {
                    Add(
                        phonePaths,
                        TrackPathNormalizer.NormalizePhonePath(alias),
                        track);
                }

                if (!string.IsNullOrWhiteSpace(track.Title))
                {
                    string? artist = string.IsNullOrWhiteSpace(track.Artist)
                        ? null
                        : TrackResolver.NormalizeMetadata(track.Artist!);
                    if (artist != null && artist.Length == 0)
                    {
                        artist = null;
                    }

                    string? foldedArtist = string.IsNullOrWhiteSpace(track.Artist)
                        ? null
                        : TrackResolver.NormalizeArtistFolded(track.Artist!);
                    if (foldedArtist != null && foldedArtist.Length == 0)
                    {
                        foldedArtist = null;
                    }

                    seenTitles.Clear();
                    seenFoldedTitles.Clear();
                    seenReplacement.Clear();
                    seenFoldedReplacement.Clear();

                    IndexTitleVariant(
                        track,
                        track.Title!,
                        artist,
                        foldedArtist,
                        seenTitles,
                        seenFoldedTitles,
                        seenReplacement,
                        seenFoldedReplacement);

                    foreach (string alternateRaw in TrackResolver.EnumerateAlternateTitles(track))
                    {
                        IndexTitleVariant(
                            track,
                            alternateRaw,
                            artist,
                            foldedArtist,
                            seenTitles,
                            seenFoldedTitles,
                            seenReplacement,
                            seenFoldedReplacement);
                    }
                }
            }
        }

        private void IndexTitleVariant(
            LibraryTrack track,
            string rawTitle,
            string? artist,
            string? foldedArtist,
            HashSet<string> seenTitles,
            HashSet<string> seenFoldedTitles,
            HashSet<string> seenReplacement,
            HashSet<string> seenFoldedReplacement)
        {
            string titleKey = TrackResolver.NormalizeMetadata(rawTitle);
            if (titleKey.Length > 0 && seenTitles.Add(titleKey))
            {
                Add(titles, titleKey, track);
                if (artist != null)
                {
                    Add(artistTitles, artist + "\0" + titleKey, track);
                }
            }

            string foldedTitleKey = TrackResolver.NormalizeMetadataFolded(rawTitle);
            if (foldedTitleKey.Length > 0 && seenFoldedTitles.Add(foldedTitleKey))
            {
                Add(foldedTitles, foldedTitleKey, track);
                if (foldedArtist != null)
                {
                    Add(foldedArtistTitles, foldedArtist + "\0" + foldedTitleKey, track);
                }
            }

            string replacementKey = TrackResolver.ReplacementTitleKey(rawTitle);
            if (replacementKey.Length > 0 && seenReplacement.Add(replacementKey))
            {
                Add(replacementTitles, replacementKey, track);
            }

            string foldedReplacementKey = TrackResolver.ReplacementTitleKeyFolded(rawTitle);
            if (foldedReplacementKey.Length > 0 && seenFoldedReplacement.Add(foldedReplacementKey))
            {
                Add(foldedReplacementTitles, foldedReplacementKey, track);
            }
        }

        public ResolutionResult Resolve(
            TrackReference reference,
            IReadOnlyDictionary<string, string>? approvedMappings = null,
            IEnumerable<string>? preferredUrls = null)
        {
            return Resolve(
                reference,
                approvedMappings,
                CreatePreferredUrlKeys(preferredUrls));
        }

        public ResolutionResult Resolve(
            TrackReference reference,
            IReadOnlyDictionary<string, string>? approvedMappings,
            HashSet<string>? preferredUrlKeys)
        {
            if (reference == null)
            {
                throw new ArgumentNullException(nameof(reference));
            }

            string phoneKey = TrackPathNormalizer.NormalizePhonePath(reference.Path);
            if (approvedMappings != null
                && TryLookupApprovedMapping(approvedMappings, phoneKey, out string? approvedUrl)
                && !string.IsNullOrWhiteSpace(approvedUrl))
            {
                IReadOnlyList<LibraryTrack> approved = Lookup(
                    urls,
                    TrackPathNormalizer.NormalizeWindowsPath(approvedUrl!));
                if (approved.Count > 0)
                {
                    return ResolutionResult.Matched(
                        approved[0],
                        MatchConfidence.ApprovedMapping,
                        "Previously approved mapping");
                }
            }

            ResolutionResult? result = FromCandidates(
                Lookup(
                    urls,
                    TrackPathNormalizer.NormalizeWindowsPath(reference.Path)),
                MatchConfidence.ExactCanonicalUrl,
                "Exact canonical MusicBee URL");
            if (result != null)
            {
                return result;
            }

            ResolutionResult? fallbackAmbiguous = null;

            result = FromCandidates(
                Lookup(phonePaths, phoneKey),
                MatchConfidence.ExpectedPhonePath,
                "Expected or previously observed phone path");
            if (result != null)
            {
                if (result.Status == ResolutionStatus.Matched)
                {
                    return result;
                }

                fallbackAmbiguous ??= result;
            }

            result = FromCandidates(
                Lookup(suffixes, phoneKey),
                MatchConfidence.UniquePathSuffix,
                "Unique normalized path suffix");
            if (result != null)
            {
                if (result.Status == ResolutionStatus.Matched)
                {
                    return result;
                }

                fallbackAmbiguous ??= result;
            }

            string fileNameKey = TrackPathNormalizer.GetFileNameKey(reference.Path);
            if (fileNameKey.Length > 0)
            {
                IReadOnlyList<LibraryTrack> fileNameCandidates = Lookup(fileNames, fileNameKey);
                result = FromCandidates(
                    fileNameCandidates,
                    MatchConfidence.UniqueFileName,
                    "Unique filename");
                if (result != null)
                {
                    if (result.Status == ResolutionStatus.Matched)
                    {
                        if (TrackResolver.DurationMatches(
                                result.Match!.DurationSeconds,
                                reference.DurationSeconds)
                            && IsFileNameCandidateCompatible(result.Match!, reference))
                        {
                            return result;
                        }
                    }
                    else
                    {
                        fallbackAmbiguous ??= result;
                    }
                }
            }

            string fileStemKey = TrackPathNormalizer.GetNormalizedFileStemKey(reference.Path);
            if (fileStemKey.Length > 0 && HasAnyLetter(fileStemKey))
            {
                IReadOnlyList<LibraryTrack> stemCandidates = Lookup(fileStems, fileStemKey);
                ResolutionResult? stemResult = TrackResolver.FromCandidates(
                    stemCandidates,
                    MatchConfidence.UniqueFileName,
                    "Unique normalized filename stem",
                    requireUniqueMatches: true);
                if (stemResult != null
                    && stemResult.Status == ResolutionStatus.Matched
                    && TrackResolver.DurationMatches(
                        stemResult.Match!.DurationSeconds,
                        reference.DurationSeconds)
                    && IsStemCandidateCompatible(stemResult.Match!, reference))
                {
                    return stemResult;
                }
            }

            List<string> referenceTitles = EnumerateReferenceTitles(reference);

            if (!string.IsNullOrWhiteSpace(reference.Artist)
                && referenceTitles.Count > 0)
            {
                List<LibraryTrack> metadataMatches = LookupArtistTitleCandidates(
                    reference.Artist!,
                    referenceTitles,
                    reference);
                if (metadataMatches.Count > 1 && !string.IsNullOrWhiteSpace(reference.Album))
                {
                    List<LibraryTrack> exactAlbum = metadataMatches
                        .Where(track => TrackResolver.MetadataEquals(track.Album, reference.Album))
                        .ToList();
                    if (exactAlbum.Count > 0)
                    {
                        metadataMatches = exactAlbum;
                    }
                }

                List<LibraryTrack> exactTitleMatches = metadataMatches
                    .Where(track => TrackResolver.ExactMetadataEquals(
                        track.Title,
                        reference.Title))
                    .ToList();
                if (exactTitleMatches.Count > 0)
                {
                    metadataMatches = exactTitleMatches;
                }

                List<LibraryTrack> exactArtistMatches = metadataMatches
                    .Where(track => TrackResolver.ExactMetadataEquals(
                        track.Artist,
                        reference.Artist))
                    .ToList();
                if (exactArtistMatches.Count > 0)
                {
                    metadataMatches = exactArtistMatches;
                }

                if (metadataMatches.Count > 1
                    && preferredUrlKeys != null)
                {
                    List<LibraryTrack> preferredMatches = metadataMatches
                        .Where(track => preferredUrlKeys.Contains(track.NormalizedUrl))
                        .ToList();
                    if (preferredMatches.Count == 1)
                    {
                        metadataMatches = preferredMatches;
                    }
                }

                result = FromCandidates(
                    metadataMatches,
                    MatchConfidence.StrongMetadata,
                    "Artist, title, and compatible duration");
                if (result != null)
                {
                    return result;
                }
            }

            if (!string.IsNullOrWhiteSpace(reference.Title))
            {
                string titleKey = TrackResolver.NormalizeMetadata(reference.Title!);
                string foldedTitleKey = TrackResolver.NormalizeMetadataFolded(reference.Title!);
                if (titleKey.Length == 0 && foldedTitleKey.Length == 0)
                {
                    return fallbackAmbiguous
                        ?? ResolutionResult.Unmatched(
                            "Phone title contains no matchable letters or digits");
                }

                List<LibraryTrack> phoneTemplateMatches = LookupTitleCandidates(
                    referenceTitles,
                    reference);
                List<LibraryTrack> artistOrAlbumArtistMatches =
                    phoneTemplateMatches
                        .Where(track =>
                            TrackResolver.ArtistOrAlbumArtistMatches(
                                track,
                                reference))
                        .ToList();
                if (artistOrAlbumArtistMatches.Count > 0)
                {
                    phoneTemplateMatches = artistOrAlbumArtistMatches;
                }
                else if (!string.IsNullOrWhiteSpace(reference.Artist)
                    || !string.IsNullOrWhiteSpace(reference.AlbumArtist))
                {
                    if (string.IsNullOrWhiteSpace(reference.Album))
                    {
                        phoneTemplateMatches = new List<LibraryTrack>();
                    }
                    else if (!TrackResolver.IsVariousArtists(reference.Artist)
                        && !TrackResolver.IsVariousArtists(reference.AlbumArtist))
                    {
                        // Require concrete duration or track-number corroboration when
                        // a specific reference artist disagrees with the candidate artist.
                        phoneTemplateMatches = phoneTemplateMatches
                            .Where(track =>
                                (reference.DurationSeconds.HasValue && track.DurationSeconds.HasValue)
                                || (reference.TrackNumber.HasValue && track.TrackNumber.HasValue))
                            .ToList();
                    }
                }

                if (reference.DiscNumber.HasValue
                    || reference.TrackNumber.HasValue)
                {
                    phoneTemplateMatches = phoneTemplateMatches
                        .Where(track =>
                            TrackResolver.OptionalNumberMatches(
                                track.DiscNumber,
                                reference.DiscNumber)
                            && TrackResolver.OptionalNumberMatches(
                                track.TrackNumber,
                                reference.TrackNumber))
                        .ToList();
                }

                if (phoneTemplateMatches.Count > 1 && !string.IsNullOrWhiteSpace(reference.Album))
                {
                    List<LibraryTrack> exactAlbum = phoneTemplateMatches
                        .Where(track => TrackResolver.MetadataEquals(track.Album, reference.Album))
                        .ToList();
                    if (exactAlbum.Count > 0)
                    {
                        phoneTemplateMatches = exactAlbum;
                    }
                }

                List<LibraryTrack> exactTitleMatches = phoneTemplateMatches
                    .Where(track => TrackResolver.ExactMetadataEquals(
                        track.Title,
                        reference.Title))
                    .ToList();
                if (exactTitleMatches.Count > 0)
                {
                    phoneTemplateMatches = exactTitleMatches;
                }

                List<LibraryTrack> exactArtistMatches = phoneTemplateMatches
                    .Where(track => TrackResolver.ExactMetadataEquals(
                        track.Artist,
                        reference.Artist))
                    .ToList();
                if (exactArtistMatches.Count > 0)
                {
                    phoneTemplateMatches = exactArtistMatches;
                }

                List<LibraryTrack> exactAlbumArtistMatches =
                    phoneTemplateMatches
                        .Where(track => TrackResolver.ExactMetadataEquals(
                            track.AlbumArtist,
                            reference.AlbumArtist))
                        .ToList();
                if (exactAlbumArtistMatches.Count > 0)
                {
                    phoneTemplateMatches = exactAlbumArtistMatches;
                }

                List<LibraryTrack> exactAlbumMatches = phoneTemplateMatches
                    .Where(track => TrackResolver.ExactMetadataEquals(
                        track.Album,
                        reference.Album))
                    .ToList();
                if (exactAlbumMatches.Count > 0)
                {
                    phoneTemplateMatches = exactAlbumMatches;
                }

                if (phoneTemplateMatches.Count > 1
                    && preferredUrlKeys != null)
                {
                    List<LibraryTrack> preferredMatches =
                        phoneTemplateMatches
                            .Where(track => preferredUrlKeys.Contains(track.NormalizedUrl))
                            .ToList();
                    if (preferredMatches.Count == 1)
                    {
                        phoneTemplateMatches = preferredMatches;
                    }
                }

                result = FromCandidates(
                    phoneTemplateMatches,
                    MatchConfidence.PhoneTemplateMetadata,
                    "Phone title, album artist, and album metadata");
                if (result != null)
                {
                    return result;
                }
            }

            if (referenceTitles.Count > 0)
            {
                // Album and numbering describe a release, not the recording.
                // Never use playlist preference to hide multiple possible versions.
                List<LibraryTrack> replacements = LookupReplacementCandidates(
                    referenceTitles,
                    reference);
                if (replacements.Count > 1 && !string.IsNullOrWhiteSpace(reference.Album))
                {
                    List<LibraryTrack> sameBaseAlbum = replacements
                        .Where(track => TrackResolver.BaseAlbumMatches(
                            track.Album,
                            reference.Album))
                        .ToList();
                    if (sameBaseAlbum.Count == 1)
                    {
                        replacements = sameBaseAlbum;
                    }
                }

                result = TrackResolver.FromCandidates(
                    replacements,
                    MatchConfidence.ReplacementMetadata,
                    "Replacement artist/title match across releases; multiple versions require review",
                    requireUniqueMatches: true);
                if (result != null)
                {
                    return result;
                }
            }

            if (fallbackAmbiguous != null)
            {
                return fallbackAmbiguous;
            }

            return ResolutionResult.Unmatched("No confident library match");
        }

        private static bool HasAnyLetter(string value)
        {
            for (int index = 0; index < value.Length; index++)
            {
                if (char.IsLetter(value, index))
                {
                    return true;
                }
            }

            return false;
        }

        private static bool IsFileNameCandidateCompatible(
            LibraryTrack candidate,
            TrackReference reference)
        {
            bool hasSpecificArtist = (!string.IsNullOrWhiteSpace(reference.Artist)
                    && !TrackResolver.IsVariousArtists(reference.Artist))
                || (!string.IsNullOrWhiteSpace(reference.AlbumArtist)
                    && !TrackResolver.IsVariousArtists(reference.AlbumArtist));
            bool hasCandidateArtist = !string.IsNullOrWhiteSpace(candidate.Artist)
                || !string.IsNullOrWhiteSpace(candidate.AlbumArtist);
            bool hasTitle = !string.IsNullOrWhiteSpace(reference.Title);
            bool hasAlbum = !string.IsNullOrWhiteSpace(reference.Album);

            if (!hasSpecificArtist && !hasTitle && !hasAlbum)
            {
                return true;
            }

            if (hasTitle
                && !string.IsNullOrWhiteSpace(candidate.Title)
                && !TrackResolver.TitlesCompatible(candidate, reference))
            {
                return false;
            }

            if (hasSpecificArtist && hasCandidateArtist)
            {
                if (TrackResolver.ReplacementArtistMatches(candidate, reference)
                    || TrackResolver.ArtistOrAlbumArtistMatches(candidate, reference))
                {
                    return true;
                }

                // Allow composer/folder-artist mismatch only when album + duration both confirm.
                return hasAlbum
                    && TrackResolver.OptionalAlbumMatches(candidate.Album, reference.Album)
                    && reference.DurationSeconds.HasValue
                    && candidate.DurationSeconds.HasValue;
            }

            if (hasAlbum
                && !string.IsNullOrWhiteSpace(candidate.Album)
                && !TrackResolver.OptionalAlbumMatches(candidate.Album, reference.Album))
            {
                return false;
            }

            return true;
        }

        private static bool IsStemCandidateCompatible(
            LibraryTrack candidate,
            TrackReference reference)
        {
            bool hasTitle = !string.IsNullOrWhiteSpace(reference.Title);
            if (hasTitle
                && !string.IsNullOrWhiteSpace(candidate.Title)
                && !TrackResolver.TitlesCompatible(candidate, reference))
            {
                return false;
            }

            bool hasArtist = !string.IsNullOrWhiteSpace(reference.Artist)
                || !string.IsNullOrWhiteSpace(reference.AlbumArtist);
            bool hasSpecificArtist = (!string.IsNullOrWhiteSpace(reference.Artist)
                    && !TrackResolver.IsVariousArtists(reference.Artist))
                || (!string.IsNullOrWhiteSpace(reference.AlbumArtist)
                    && !TrackResolver.IsVariousArtists(reference.AlbumArtist));
            bool hasCandidateArtist = !string.IsNullOrWhiteSpace(candidate.Artist)
                || !string.IsNullOrWhiteSpace(candidate.AlbumArtist);
            bool hasAlbum = !string.IsNullOrWhiteSpace(reference.Album);
            if (!hasArtist && !hasAlbum)
            {
                return true;
            }

            if (hasArtist && TrackResolver.ReplacementArtistMatches(candidate, reference))
            {
                return true;
            }

            if (hasSpecificArtist && hasCandidateArtist)
            {
                return hasAlbum
                    && TrackResolver.OptionalAlbumMatches(candidate.Album, reference.Album)
                    && reference.DurationSeconds.HasValue
                    && candidate.DurationSeconds.HasValue;
            }

            if (hasAlbum && TrackResolver.OptionalAlbumMatches(candidate.Album, reference.Album))
            {
                return true;
            }

            return false;
        }

        private static List<string> EnumerateReferenceTitles(TrackReference reference)
        {
            var results = new List<string>();
            if (string.IsNullOrWhiteSpace(reference.Title))
            {
                return results;
            }

            string raw = reference.Title!.Trim();
            results.Add(raw);
            foreach (string alternate in TrackResolver.EnumerateAlternateTitles(
                raw,
                reference.Artist,
                reference.AlbumArtist))
            {
                results.Add(alternate);
            }

            return results;
        }

        private List<LibraryTrack> LookupArtistTitleCandidates(
            string referenceArtist,
            List<string> referenceTitles,
            TrackReference reference)
        {
            string strictArtist = TrackResolver.NormalizeMetadata(referenceArtist);
            var strictMatches = new List<LibraryTrack>();
            if (strictArtist.Length > 0)
            {
                foreach (string candidateTitle in referenceTitles)
                {
                    string titleKey = TrackResolver.NormalizeMetadata(candidateTitle);
                    if (titleKey.Length == 0)
                    {
                        continue;
                    }

                    strictMatches.AddRange(
                        Lookup(artistTitles, strictArtist + "\0" + titleKey)
                            .Where(track => MatchesStrongMetadataConstraints(track, reference)));
                }
            }

            if (strictMatches.Count > 0)
            {
                return DeduplicateByUrl(strictMatches);
            }

            string foldedArtist = TrackResolver.NormalizeArtistFolded(referenceArtist);
            var foldedMatches = new List<LibraryTrack>();
            if (foldedArtist.Length > 0)
            {
                foreach (string candidateTitle in referenceTitles)
                {
                    string foldedTitleKey = TrackResolver.NormalizeMetadataFolded(candidateTitle);
                    if (foldedTitleKey.Length == 0)
                    {
                        continue;
                    }

                    foldedMatches.AddRange(
                        Lookup(foldedArtistTitles, foldedArtist + "\0" + foldedTitleKey)
                            .Where(track => MatchesStrongMetadataConstraints(track, reference)));
                }
            }

            return DeduplicateByUrl(foldedMatches);
        }

        private List<LibraryTrack> LookupTitleCandidates(
            List<string> referenceTitles,
            TrackReference reference)
        {
            var strictMatches = new List<LibraryTrack>();
            foreach (string candidateTitle in referenceTitles)
            {
                string titleKey = TrackResolver.NormalizeMetadata(candidateTitle);
                if (titleKey.Length == 0)
                {
                    continue;
                }

                strictMatches.AddRange(
                    Lookup(titles, titleKey)
                        .Where(track =>
                            TrackResolver.OptionalAlbumMatches(track.Album, reference.Album)
                            && TrackResolver.DurationMatches(
                                track.DurationSeconds,
                                reference.DurationSeconds)));
            }

            if (strictMatches.Count > 0)
            {
                return DeduplicateByUrl(strictMatches);
            }

            var foldedMatches = new List<LibraryTrack>();
            foreach (string candidateTitle in referenceTitles)
            {
                string foldedTitleKey = TrackResolver.NormalizeMetadataFolded(candidateTitle);
                if (foldedTitleKey.Length == 0)
                {
                    continue;
                }

                foldedMatches.AddRange(
                    Lookup(foldedTitles, foldedTitleKey)
                        .Where(track =>
                            TrackResolver.OptionalAlbumMatches(track.Album, reference.Album)
                            && TrackResolver.DurationMatches(
                                track.DurationSeconds,
                                reference.DurationSeconds)));
            }

            return DeduplicateByUrl(foldedMatches);
        }

        private List<LibraryTrack> LookupReplacementCandidates(
            List<string> referenceTitles,
            TrackReference reference)
        {
            var strictMatches = new List<LibraryTrack>();
            foreach (string candidateTitle in referenceTitles)
            {
                string replacementKey = TrackResolver.ReplacementTitleKey(candidateTitle);
                if (replacementKey.Length == 0)
                {
                    continue;
                }

                strictMatches.AddRange(
                    Lookup(replacementTitles, replacementKey)
                        .Where(track =>
                            TrackResolver.ReplacementArtistMatches(track, reference)
                            && TrackResolver.DurationMatches(
                                track.DurationSeconds,
                                reference.DurationSeconds)));
            }

            if (strictMatches.Count > 0)
            {
                return DeduplicateByUrl(strictMatches);
            }

            var foldedMatches = new List<LibraryTrack>();
            foreach (string candidateTitle in referenceTitles)
            {
                string foldedReplacementKey = TrackResolver.ReplacementTitleKeyFolded(candidateTitle);
                if (foldedReplacementKey.Length == 0)
                {
                    continue;
                }

                foldedMatches.AddRange(
                    Lookup(foldedReplacementTitles, foldedReplacementKey)
                        .Where(track =>
                            TrackResolver.ReplacementArtistMatches(track, reference)
                            && TrackResolver.DurationMatches(
                                track.DurationSeconds,
                                reference.DurationSeconds)));
            }

            return DeduplicateByUrl(foldedMatches);
        }

        private static bool MatchesStrongMetadataConstraints(
            LibraryTrack track,
            TrackReference reference) =>
            TrackResolver.DurationMatches(track.DurationSeconds, reference.DurationSeconds)
            && TrackResolver.OptionalAlbumMatches(track.Album, reference.Album)
            && TrackResolver.OptionalNumberMatches(track.DiscNumber, reference.DiscNumber)
            && TrackResolver.OptionalNumberMatches(track.TrackNumber, reference.TrackNumber);

        private static List<LibraryTrack> DeduplicateByUrl(List<LibraryTrack> candidates)
        {
            if (candidates.Count <= 1)
            {
                return candidates;
            }

            var seen = new HashSet<string>(StringComparer.Ordinal);
            var unique = new List<LibraryTrack>(candidates.Count);
            foreach (LibraryTrack track in candidates)
            {
                if (seen.Add(track.NormalizedUrl))
                {
                    unique.Add(track);
                }
            }

            return unique;
        }

        public static ApprovedTrackMappings CreateApprovedMappings(
            IReadOnlyDictionary<string, string>? approvedMappings) =>
            approvedMappings == null || approvedMappings.Count == 0
                ? ApprovedTrackMappings.Empty
                : approvedMappings as ApprovedTrackMappings
                    ?? new ApprovedTrackMappings(approvedMappings);

        private static bool TryLookupApprovedMapping(
            IReadOnlyDictionary<string, string> approvedMappings,
            string phoneKey,
            out string? approvedUrl)
        {
            if (approvedMappings is ApprovedTrackMappings fastMappings)
            {
                return fastMappings.TryGetNormalized(phoneKey, out approvedUrl);
            }

            if (approvedMappings.TryGetValue(phoneKey, out string? direct))
            {
                approvedUrl = direct;
                return true;
            }

            foreach (KeyValuePair<string, string> entry in approvedMappings)
            {
                if (string.IsNullOrWhiteSpace(entry.Key))
                {
                    continue;
                }

                if (string.Equals(
                    TrackPathNormalizer.NormalizePhonePath(entry.Key),
                    phoneKey,
                    StringComparison.OrdinalIgnoreCase))
                {
                    approvedUrl = entry.Value;
                    return true;
                }
            }

            approvedUrl = null;
            return false;
        }

        public static HashSet<string>? CreatePreferredUrlKeys(
            IEnumerable<string>? preferredUrls) =>
            preferredUrls == null
                ? null
                : new HashSet<string>(
                    preferredUrls.Select(
                        TrackPathNormalizer.NormalizeWindowsPath),
                    StringComparer.Ordinal);

        private ResolutionResult? FromCandidates(
            IReadOnlyList<LibraryTrack> candidates,
            MatchConfidence confidence,
            string reason) =>
            TrackResolver.FromCandidates(
                candidates,
                confidence,
                reason,
                requireUniqueMatches);

        private static IReadOnlyList<LibraryTrack> Lookup(
            Dictionary<string, List<LibraryTrack>> index,
            string key)
        {
            return index.TryGetValue(key, out List<LibraryTrack>? matches)
                ? (IReadOnlyList<LibraryTrack>)matches
                : Array.Empty<LibraryTrack>();
        }

        private static void Add(
            Dictionary<string, List<LibraryTrack>> index,
            string key,
            LibraryTrack track)
        {
            if (!index.TryGetValue(key, out List<LibraryTrack>? matches))
            {
                matches = new List<LibraryTrack>();
                index.Add(key, matches);
            }

            matches.Add(track);
        }

        private static IEnumerable<string> EnumerateSuffixes(string url)
        {
            string normalized = url.Replace('\\', '/');
            int lastSeparator = normalized.LastIndexOf('/');
            int separator = normalized.IndexOf('/');
            while (separator >= 0 && separator < lastSeparator)
            {
                yield return TrackPathNormalizer.NormalizePhonePath(
                    normalized.Substring(separator + 1));
                separator = normalized.IndexOf('/', separator + 1);
            }
        }
    }

    public sealed class TrackReference
    {
        public TrackReference(
            string path,
            string? artist = null,
            string? title = null,
            int? durationSeconds = null,
            string? albumArtist = null,
            string? album = null,
            int? discNumber = null,
            int? trackNumber = null)
        {
            Path = path;
            Artist = artist;
            Title = title;
            DurationSeconds = durationSeconds;
            AlbumArtist = albumArtist;
            Album = album;
            DiscNumber = discNumber;
            TrackNumber = trackNumber;
        }

        public string Path { get; }

        public string? Artist { get; }

        public string? Title { get; }

        public int? DurationSeconds { get; }

        public string? AlbumArtist { get; }

        public string? Album { get; }

        public int? DiscNumber { get; }

        public int? TrackNumber { get; }
    }

    [System.Diagnostics.CodeAnalysis.SuppressMessage(
        "Naming",
        "CA1710:Identifiers should have correct suffix",
        Justification = "Domain wrapper exposing normalized O(1) approved track mappings.")]
    public sealed class ApprovedTrackMappings : IReadOnlyDictionary<string, string>
    {
        public static ApprovedTrackMappings Empty { get; } =
            new ApprovedTrackMappings(new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase));

        private readonly Dictionary<string, string> normalized;

        public ApprovedTrackMappings(IEnumerable<KeyValuePair<string, string>> entries)
        {
            if (entries == null)
            {
                throw new ArgumentNullException(nameof(entries));
            }

            normalized = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (KeyValuePair<string, string> entry in entries)
            {
                if (string.IsNullOrWhiteSpace(entry.Key) || string.IsNullOrWhiteSpace(entry.Value))
                {
                    continue;
                }

                string key = TrackPathNormalizer.NormalizePhonePath(entry.Key);
                if (!string.IsNullOrWhiteSpace(key))
                {
                    normalized[key] = entry.Value;
                }
            }
        }

        internal ApprovedTrackMappings(Dictionary<string, string> preNormalized)
        {
            normalized = preNormalized;
        }

        public string this[string key] => normalized[key];

        public IEnumerable<string> Keys => normalized.Keys;

        public IEnumerable<string> Values => normalized.Values;

        public int Count => normalized.Count;

        public bool ContainsKey(string key) => normalized.ContainsKey(key);

        public bool TryGetValue(string key, out string value) =>
            normalized.TryGetValue(key, out value!);

        internal bool TryGetNormalized(string normalizedPhoneKey, out string? value)
        {
            if (normalized.TryGetValue(normalizedPhoneKey, out string? found))
            {
                value = found;
                return true;
            }

            value = null;
            return false;
        }

        public IEnumerator<KeyValuePair<string, string>> GetEnumerator() =>
            normalized.GetEnumerator();

        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() =>
            normalized.GetEnumerator();
    }

    public sealed class LibraryTrack
    {
        private string? normalizedUrl;

        public LibraryTrack(
            string id,
            string url,
            string? artist = null,
            string? title = null,
            int? durationSeconds = null,
            IEnumerable<string>? phoneAliases = null,
            string? albumArtist = null,
            string? album = null,
            int? discNumber = null,
            int? trackNumber = null)
        {
            Id = id;
            Url = url;
            Artist = artist;
            Title = title;
            DurationSeconds = durationSeconds;
            AlbumArtist = albumArtist;
            Album = album;
            DiscNumber = discNumber;
            TrackNumber = trackNumber;
            PhoneAliases = new ReadOnlyCollection<string>(
                (phoneAliases ?? Enumerable.Empty<string>()).ToList());
        }

        public string Id { get; }

        public string Url { get; }

        internal string NormalizedUrl =>
            normalizedUrl ??= TrackPathNormalizer.NormalizeWindowsPath(Url);

        public string? Artist { get; }

        public string? Title { get; }

        public int? DurationSeconds { get; }

        public string? AlbumArtist { get; }

        public string? Album { get; }

        public int? DiscNumber { get; }

        public int? TrackNumber { get; }

        public IReadOnlyList<string> PhoneAliases { get; }
    }

    public sealed class ResolutionResult
    {
        private ResolutionResult(
            ResolutionStatus status,
            LibraryTrack? match,
            IEnumerable<LibraryTrack> candidates,
            MatchConfidence? confidence,
            string reason)
        {
            Status = status;
            Match = match;
            Candidates = new ReadOnlyCollection<LibraryTrack>(candidates.ToList());
            Confidence = confidence;
            Reason = reason;
        }

        public ResolutionStatus Status { get; }

        public LibraryTrack? Match { get; }

        public IReadOnlyList<LibraryTrack> Candidates { get; }

        public MatchConfidence? Confidence { get; }

        public string Reason { get; }

        public static ResolutionResult Matched(
            LibraryTrack track,
            MatchConfidence confidence,
            string reason) =>
            new ResolutionResult(
                ResolutionStatus.Matched,
                track,
                new[] { track },
                confidence,
                reason);

        public static ResolutionResult Ambiguous(
            IEnumerable<LibraryTrack> candidates,
            MatchConfidence confidence,
            string reason) =>
            new ResolutionResult(
                ResolutionStatus.Ambiguous,
                null,
                candidates,
                confidence,
                reason);

        public static ResolutionResult Unmatched(string reason) =>
            new ResolutionResult(
                ResolutionStatus.Unmatched,
                null,
                Enumerable.Empty<LibraryTrack>(),
                null,
                reason);
    }

    public enum ResolutionStatus
    {
        Matched,
        Ambiguous,
        Unmatched
    }

    public enum MatchConfidence
    {
        ApprovedMapping = 100,
        ExactCanonicalUrl = 90,
        ExpectedPhonePath = 80,
        UniquePathSuffix = 70,
        UniqueFileName = 60,
        StrongMetadata = 50,
        PhoneTemplateMetadata = 40,
        ReplacementMetadata = 30
    }
}
