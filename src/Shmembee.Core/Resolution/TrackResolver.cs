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
        private static readonly Regex ArtistSeparator = new Regex(
            @"\s*(?:[,;&]|\b(?:feat\.?|ft\.?|featuring)\s+)\s*",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);
        private static readonly string VariousArtistsKey = NormalizeMetadata("Various Artists");
        private readonly bool requireUniqueMatches;

        internal static string ReplacementTitleKey(string title) =>
            NormalizeMetadata(FeaturedTitleSuffix.Replace(title, string.Empty));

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

        internal static bool ReplacementArtistMatches(
            LibraryTrack track,
            TrackReference reference)
        {
            if (MetadataEquals(track.Artist, reference.Artist))
            {
                return true;
            }

            string artist = PrimaryArtistKey(reference.Artist);
            string albumArtist = PrimaryArtistKey(reference.AlbumArtist);
            string libraryArtist = PrimaryArtistKey(track.Artist);
            string libraryAlbumArtist = PrimaryArtistKey(track.AlbumArtist);
            return (artist.Length > 0 && libraryArtist.Length > 0
                    && artist == libraryArtist)
                || (libraryArtist.Length > 0
                    && CreditedArtistKey(reference.Artist, reference.Title)
                        == NormalizeMetadata(track.Artist!))
                || (artist.Length > 0
                    && CreditedArtistKey(track.Artist, track.Title)
                        == NormalizeMetadata(reference.Artist!))
                || (albumArtist.Length > 0 && libraryAlbumArtist.Length > 0
                    && albumArtist == libraryAlbumArtist
                    && albumArtist != VariousArtistsKey);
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
                    track => TrackPathNormalizer.NormalizeWindowsPath(track.Url),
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

        internal static bool ArtistOrAlbumArtistMatches(
            LibraryTrack track,
            TrackReference reference) =>
            (string.IsNullOrWhiteSpace(reference.Artist)
                && string.IsNullOrWhiteSpace(reference.AlbumArtist))
            || MetadataEquals(track.Artist, reference.Artist)
            || MetadataEquals(track.AlbumArtist, reference.AlbumArtist);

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

        internal static IEnumerable<string> EnumerateAlternateTitles(
            LibraryTrack track)
        {
            string title = (track.Title ?? string.Empty).Trim();
            string artist = (track.Artist ?? string.Empty).Trim();
            if (title.Length == 0 || artist.Length == 0)
            {
                yield break;
            }

            string[] separators = { " - ", " / " };
            foreach (string separator in separators)
            {
                if (title.StartsWith(
                    artist + separator,
                    StringComparison.OrdinalIgnoreCase))
                {
                    string alternate = title.Substring(artist.Length + separator.Length).Trim();
                    if (alternate.Length > 0)
                    {
                        yield return alternate;
                    }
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
        private readonly Dictionary<string, List<LibraryTrack>> artistTitles;
        private readonly Dictionary<string, List<LibraryTrack>> titles;
        private readonly Dictionary<string, List<LibraryTrack>> replacementTitles;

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
            artistTitles = new Dictionary<string, List<LibraryTrack>>(
                StringComparer.Ordinal);
            titles = new Dictionary<string, List<LibraryTrack>>(
                StringComparer.Ordinal);
            replacementTitles = new Dictionary<string, List<LibraryTrack>>(
                StringComparer.Ordinal);

            foreach (LibraryTrack track in library)
            {
                Add(urls, TrackPathNormalizer.NormalizeWindowsPath(track.Url), track);
                string fileNameKey = TrackPathNormalizer.GetFileNameKey(track.Url);
                if (fileNameKey.Length > 0)
                {
                    Add(fileNames, fileNameKey, track);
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
                    string title = TrackResolver.NormalizeMetadata(track.Title!);
                    if (title.Length == 0)
                    {
                        continue;
                    }

                    string? artist = string.IsNullOrWhiteSpace(track.Artist)
                        ? null
                        : TrackResolver.NormalizeMetadata(track.Artist!);
                    if (artist != null && artist.Length == 0)
                    {
                        artist = null;
                    }

                    Add(titles, title, track);
                    string replacementKey = TrackResolver.ReplacementTitleKey(track.Title!);
                    if (replacementKey.Length > 0)
                    {
                        Add(replacementTitles, replacementKey, track);
                    }

                    if (artist != null)
                    {
                        Add(artistTitles, artist + "\0" + title, track);
                    }

                    foreach (string alternateRaw in
                        TrackResolver.EnumerateAlternateTitles(track))
                    {
                        string alternateTitle = TrackResolver.NormalizeMetadata(alternateRaw);
                        if (alternateTitle.Length > 0
                            && !string.Equals(
                                alternateTitle,
                                title,
                                StringComparison.Ordinal))
                        {
                            Add(titles, alternateTitle, track);
                            if (artist != null)
                            {
                                Add(artistTitles, artist + "\0" + alternateTitle, track);
                            }
                        }

                        string alternateReplacement =
                            TrackResolver.ReplacementTitleKey(alternateRaw);
                        if (alternateReplacement.Length > 0
                            && !string.Equals(
                                alternateReplacement,
                                replacementKey,
                                StringComparison.Ordinal))
                        {
                            Add(replacementTitles, alternateReplacement, track);
                        }
                    }
                }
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
                            reference.DurationSeconds))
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

            if (!string.IsNullOrWhiteSpace(reference.Artist)
                && !string.IsNullOrWhiteSpace(reference.Title))
            {
                string artistKey = TrackResolver.NormalizeMetadata(reference.Artist!);
                string titleKey = TrackResolver.NormalizeMetadata(reference.Title!);
                List<LibraryTrack> metadataMatches = Lookup(
                        artistTitles,
                        artistKey + "\0" + titleKey)
                    .Where(track => TrackResolver.DurationMatches(
                        track.DurationSeconds,
                        reference.DurationSeconds)
                        && TrackResolver.OptionalMetadataMatches(
                            track.Album,
                            reference.Album)
                        && TrackResolver.OptionalNumberMatches(
                            track.DiscNumber,
                            reference.DiscNumber)
                        && TrackResolver.OptionalNumberMatches(
                            track.TrackNumber,
                            reference.TrackNumber))
                    .ToList();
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
                        .Where(track => preferredUrlKeys.Contains(
                            TrackPathNormalizer.NormalizeWindowsPath(
                                track.Url)))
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
                if (titleKey.Length == 0)
                {
                    return ResolutionResult.Unmatched(
                        "Phone title contains no matchable letters or digits");
                }

                List<LibraryTrack> phoneTemplateMatches = Lookup(
                        titles,
                        titleKey)
                    .Where(track =>
                        TrackResolver.OptionalMetadataMatches(
                            track.Album,
                            reference.Album)
                        && TrackResolver.DurationMatches(
                            track.DurationSeconds,
                            reference.DurationSeconds))
                    .ToList();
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
                else if ((!string.IsNullOrWhiteSpace(reference.Artist)
                        || !string.IsNullOrWhiteSpace(reference.AlbumArtist))
                    && string.IsNullOrWhiteSpace(reference.Album))
                {
                    phoneTemplateMatches = new List<LibraryTrack>();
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

                List<LibraryTrack> numberedMatches = phoneTemplateMatches
                    .Where(track =>
                        TrackResolver.OptionalNumberMatches(
                            track.DiscNumber,
                            reference.DiscNumber)
                        && TrackResolver.OptionalNumberMatches(
                            track.TrackNumber,
                            reference.TrackNumber))
                    .ToList();
                if (reference.DiscNumber.HasValue
                    || reference.TrackNumber.HasValue)
                {
                    phoneTemplateMatches = numberedMatches;
                }

                if (phoneTemplateMatches.Count > 1
                    && preferredUrlKeys != null)
                {
                    List<LibraryTrack> preferredMatches =
                        phoneTemplateMatches
                            .Where(track => preferredUrlKeys.Contains(
                                TrackPathNormalizer.NormalizeWindowsPath(
                                    track.Url)))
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

            if (!string.IsNullOrWhiteSpace(reference.Title))
            {
                string replacementTitle = TrackResolver.ReplacementTitleKey(reference.Title!);
                if (replacementTitle.Length > 0)
                {
                    // Album and numbering describe a release, not the recording.
                    // Never use playlist preference to hide multiple possible versions.
                    List<LibraryTrack> replacements = Lookup(replacementTitles, replacementTitle)
                        .Where(track => TrackResolver.ReplacementArtistMatches(track, reference)
                            && TrackResolver.DurationMatches(track.DurationSeconds, reference.DurationSeconds))
                        .ToList();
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
            }

            if (fallbackAmbiguous != null)
            {
                return fallbackAmbiguous;
            }

            return ResolutionResult.Unmatched("No confident library match");
        }

        private static bool TryLookupApprovedMapping(
            IReadOnlyDictionary<string, string> approvedMappings,
            string phoneKey,
            out string? approvedUrl)
        {
            if (approvedMappings.TryGetValue(phoneKey, out string? direct))
            {
                approvedUrl = direct;
                return true;
            }

            if (approvedMappings is Dictionary<string, string> dictionary
                && dictionary.Comparer.Equals(StringComparer.OrdinalIgnoreCase))
            {
                approvedUrl = null;
                return false;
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

    public sealed class LibraryTrack
    {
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
