using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Shmembee.Application.Ports;
using Shmembee.Application.Reconciliation;
using Shmembee.Application.Synchronization;
using Shmembee.Core.Paths;
using Shmembee.Core.Resolution;
using Shmembee.Infrastructure.Persistence;
using Shmembee.Infrastructure.Settings;

namespace MusicBeePlugin
{
    internal static class PhoneTrackResolutionService
    {
        private static readonly char[] SlashSeparator = { '/' };
        public static IReadOnlyDictionary<string, string> ResolvePhoneMediaPaths(
            IPhoneMediaPathReader? phoneMediaPathReader,
            TrackResolverIndex resolver,
            string phoneMediaFolder,
            IReadOnlyDictionary<string, string> manualMatches,
            IEnumerable<string>? preferredUrls,
            CancellationToken cancellationToken,
            IProgress<PhoneMediaTraversalProgress>? progress,
            out HashSet<string> observedMediaPaths)
        {
            observedMediaPaths = new HashSet<string>(
                StringComparer.OrdinalIgnoreCase);
            if (phoneMediaPathReader == null)
            {
                return new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            }

            HashSet<string>? preferredUrlKeys =
                TrackResolverIndex.CreatePreferredUrlKeys(preferredUrls);
            var matches = new Dictionary<string, HashSet<string>>(
                StringComparer.OrdinalIgnoreCase);
            IReadOnlyList<string> mediaPaths =
                phoneMediaPathReader is IProgressivePhoneMediaPathReader progressive
                    ? progressive.ReadMediaPaths(cancellationToken, progress)
                    : phoneMediaPathReader.ReadMediaPaths();
            var localResults = new ConcurrentBag<(HashSet<string> Observed, Dictionary<string, HashSet<string>> Matches)>();
            var parallelOptions = new ParallelOptions
            {
                CancellationToken = cancellationToken
            };
            Parallel.ForEach(
                Partitioner.Create(0, mediaPaths.Count),
                parallelOptions,
                () => (
                    Observed: new HashSet<string>(StringComparer.OrdinalIgnoreCase),
                    Matches: new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase)),
                (range, _, local) =>
                {
                    for (int index = range.Item1; index < range.Item2; index++)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        string path = mediaPaths[index];
                        string normalizedPath = TrackPathNormalizer.NormalizePhonePath(path);
                        local.Observed.Add(normalizedPath);
                        ResolutionResult result = resolver.Resolve(
                            CreatePhoneReference(path, phoneMediaFolder),
                            approvedMappings: manualMatches,
                            preferredUrlKeys);
                        if (result.Status != ResolutionStatus.Matched || result.Match == null)
                        {
                            continue;
                        }

                        if (!local.Matches.TryGetValue(result.Match.Url, out HashSet<string>? paths))
                        {
                            paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                            local.Matches.Add(result.Match.Url, paths);
                        }

                        paths.Add(normalizedPath);
                    }

                    return local;
                },
                localResults.Add);

            foreach ((HashSet<string> localObserved, Dictionary<string, HashSet<string>> localMatches) in localResults)
            {
                observedMediaPaths.UnionWith(localObserved);
                foreach (KeyValuePair<string, HashSet<string>> pair in localMatches)
                {
                    if (!matches.TryGetValue(pair.Key, out HashSet<string>? target))
                    {
                        target = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                        matches.Add(pair.Key, target);
                    }

                    target.UnionWith(pair.Value);
                }
            }

            return matches
                .Where(item => item.Value.Count == 1)
                .ToDictionary(
                    item => item.Key,
                    item => item.Value.Single(),
                    StringComparer.OrdinalIgnoreCase);
        }

        public static IReadOnlyList<ResolvedHarnessTrack> ResolvePhoneTracks(
            PlaylistState phoneState,
            TrackResolverIndex resolver,
            AcceptedBaseline? baseline,
            IReadOnlyDictionary<string, string> manualMatches,
            IEnumerable<string>? preferredUrls = null,
            string mediaFolder = DesktopSettings.DefaultPhoneMediaFolder,
            IReadOnlyDictionary<string, string>? mediaPaths = null,
            ISet<string>? observedMediaPaths = null)
        {
            var knownMappings = new Dictionary<string, string>(
                StringComparer.OrdinalIgnoreCase);
            if (mediaPaths != null)
            {
                foreach (IGrouping<string, KeyValuePair<string, string>> group
                    in mediaPaths.GroupBy(
                        item => TrackPathNormalizer.NormalizePhonePath(item.Value),
                        StringComparer.OrdinalIgnoreCase))
                {
                    List<string> urls = group
                        .Select(item => item.Key)
                        .Distinct(StringComparer.OrdinalIgnoreCase)
                        .ToList();
                    if (urls.Count == 1)
                    {
                        knownMappings[group.Key] = urls[0];
                    }
                }
            }

            if (baseline != null)
            {
                foreach (KeyValuePair<string, string> item in baseline.Tracks
                    .GroupBy(
                        track => TrackPathNormalizer.NormalizePhonePath(track.PhonePath),
                        StringComparer.OrdinalIgnoreCase)
                    .Where(group => group
                        .Select(track => track.MusicBeeUrl)
                        .Distinct(StringComparer.OrdinalIgnoreCase)
                        .Count() == 1)
                    .ToDictionary(
                        group => group.Key,
                        group => group.First().MusicBeeUrl,
                        StringComparer.OrdinalIgnoreCase))
                {
                    if (!knownMappings.ContainsKey(item.Key))
                    {
                        knownMappings[item.Key] = item.Value;
                    }
                }
            }

            HashSet<string>? preferredUrlKeys =
                TrackResolverIndex.CreatePreferredUrlKeys(preferredUrls);
            foreach (KeyValuePair<string, string> match in manualMatches)
            {
                knownMappings[match.Key] = match.Value;
            }

            IReadOnlyDictionary<string, string>? approvedMappings =
                knownMappings.Count == 0 ? null : knownMappings;
            var baselineTombstones = new BaselineTombstoneMatcher(
                baseline?.Tracks ?? Array.Empty<SynchronizationTrack>());
            var resolved = new List<ResolvedHarnessTrack>(phoneState.Entries.Count);
            for (int index = 0; index < phoneState.Entries.Count; index++)
            {
                string path = phoneState.Entries[index];
                PlaylistEntryMetadata? metadata =
                    index < phoneState.EntryMetadata.Count
                        ? phoneState.EntryMetadata[index]
                        : null;
                if (metadata != null
                    && !string.Equals(
                        TrackPathNormalizer.NormalizePhonePath(metadata.Path),
                        TrackPathNormalizer.NormalizePhonePath(path),
                        StringComparison.OrdinalIgnoreCase))
                {
                    metadata = null;
                }

                TrackReference reference = CreatePhoneReference(path, mediaFolder);
                ResolutionResult result = resolver.Resolve(
                    reference,
                    approvedMappings,
                    preferredUrlKeys);
                if (result.Status != ResolutionStatus.Matched
                    && !string.IsNullOrWhiteSpace(metadata?.Title))
                {
                    TrackReference extendedReference = CreatePhoneReference(
                        path,
                        mediaFolder,
                        title: metadata!.Title!.Trim(),
                        durationSeconds: metadata.DurationSeconds);
                    ResolutionResult extendedResult = resolver.Resolve(
                        extendedReference,
                        approvedMappings,
                        preferredUrlKeys);
                    if (IsBetterResolution(extendedResult, result))
                    {
                        result = extendedResult;
                        reference = extendedReference;
                    }

                    string extractedTitle = ExtractExtendedInfoTitle(metadata.Title);
                    if (result.Status != ResolutionStatus.Matched
                        && !string.Equals(
                            extractedTitle,
                            extendedReference.Title,
                            StringComparison.Ordinal))
                    {
                        TrackReference extractedReference = CreatePhoneReference(
                            path,
                            mediaFolder,
                            title: extractedTitle,
                            durationSeconds: metadata.DurationSeconds);
                        ResolutionResult extractedResult = resolver.Resolve(
                            extractedReference,
                            approvedMappings,
                            preferredUrlKeys);
                        if (IsBetterResolution(extractedResult, result))
                        {
                            result = extractedResult;
                            reference = extractedReference;
                        }
                    }
                }

                if (result.Status != ResolutionStatus.Matched || result.Match == null)
                {
                    bool sourceFileExists = observedMediaPaths != null
                        && observedMediaPaths.Contains(
                            TrackPathNormalizer.NormalizePhonePath(path));
                    string reason = "Phone track could not be resolved safely ("
                        + result.Status
                        + ": "
                        + result.Reason
                        + ")."
                        + DescribeResolutionCandidates(result)
                        + DescribePhoneReference(reference)
                        + (sourceFileExists
                            ? " Its existing path was found in the live phone-media scan."
                            : " Exclude it to remove this stale playlist entry.");
                    if (sourceFileExists)
                    {
                        resolved.Add(new ResolvedHarnessTrack(
                            path,
                            path,
                            path,
                            isResolved: false,
                            unavailableReason: reason,
                            sourcePhonePath: path,
                            phonePathIsCurrent: true));
                    }
                    else if (baselineTombstones.TryConsume(
                        path,
                        out SynchronizationTrack? baselineTrack))
                    {
                        resolved.Add(ResolvedHarnessTrack.BaselineTombstone(
                            baselineTrack!,
                            path,
                            reason));
                    }
                    else
                    {
                        resolved.Add(ResolvedHarnessTrack.UnresolvedPhone(path, reason));
                    }

                    continue;
                }

                string? currentMediaPath = string.Empty;
                bool resolvedMediaPath = mediaPaths != null
                    && mediaPaths.TryGetValue(
                        result.Match.Url,
                        out currentMediaPath);
                bool sourcePathIsCurrent = observedMediaPaths != null
                    && observedMediaPaths.Contains(
                        TrackPathNormalizer.NormalizePhonePath(path));
                resolved.Add(new ResolvedHarnessTrack(
                    result.Match.Id,
                    result.Match.Url,
                    resolvedMediaPath ? currentMediaPath! : path,
                    sourcePhonePath: path,
                    phonePathIsCurrent: resolvedMediaPath || sourcePathIsCurrent));
            }

            return resolved;
        }

        public static IReadOnlyList<ResolvedHarnessTrack> PairMusicBeeOccurrences(
            IReadOnlyList<string> musicBeeUrls,
            IReadOnlyList<ResolvedHarnessTrack> phoneTracks,
            AcceptedBaseline? baseline,
            IReadOnlyDictionary<string, string>? mediaPaths = null,
            IReadOnlyDictionary<string, string>? canonicalTrackIds = null)
        {
            var available = new Dictionary<string, Queue<string>>(
                StringComparer.OrdinalIgnoreCase);
            IEnumerable<ResolvedHarnessTrack> fallbackSources = phoneTracks
                .Where(track => track.IsResolved
                    && track.PhonePathIsCurrent
                    && !string.IsNullOrWhiteSpace(track.PhonePath));
            if (mediaPaths == null && baseline != null)
            {
                fallbackSources = fallbackSources.Concat(
                    baseline.Tracks.Select(track => new ResolvedHarnessTrack(
                        track.TrackId,
                        track.MusicBeeUrl,
                        track.PhonePath)));
            }

            foreach (ResolvedHarnessTrack track in fallbackSources)
            {
                if (!available.TryGetValue(
                    track.MusicBeeUrl,
                    out Queue<string>? paths))
                {
                    paths = new Queue<string>();
                    available.Add(track.MusicBeeUrl, paths);
                }

                paths.Enqueue(track.PhonePath);
            }

            var result = new List<ResolvedHarnessTrack>(musicBeeUrls.Count);
            IReadOnlyDictionary<string, string> reusableMediaPaths = mediaPaths
                ?? new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (string musicBeeUrl in musicBeeUrls)
            {
                string phonePath = reusableMediaPaths.TryGetValue(
                        musicBeeUrl,
                        out string? mediaPath)
                    && !string.IsNullOrWhiteSpace(mediaPath)
                    ? mediaPath
                    : available.TryGetValue(
                        musicBeeUrl,
                        out Queue<string>? paths)
                        && paths.Count > 0
                        ? paths.Dequeue()
                        : string.Empty;
                string trackId = canonicalTrackIds != null
                    && canonicalTrackIds.TryGetValue(musicBeeUrl, out string? canonicalId)
                    ? canonicalId
                    : musicBeeUrl;
                result.Add(new ResolvedHarnessTrack(
                    trackId,
                    musicBeeUrl,
                    phonePath));
            }

            return result;
        }

        private static bool IsBetterResolution(
            ResolutionResult candidate,
            ResolutionResult current) =>
            ResolutionRank(candidate.Status) > ResolutionRank(current.Status);

        private static int ResolutionRank(ResolutionStatus status)
        {
            switch (status)
            {
                case ResolutionStatus.Matched:
                    return 2;
                case ResolutionStatus.Ambiguous:
                    return 1;
                default:
                    return 0;
            }
        }

        private static string DescribeResolutionCandidates(ResolutionResult result)
        {
            if (result.Candidates.Count == 0)
            {
                return string.Empty;
            }

            const int candidateLimit = 5;
            List<string> candidates = result.Candidates
                .Take(candidateLimit)
                .Select(candidate => candidate.Url)
                .ToList();
            return " Candidates: "
                + string.Join(" | ", candidates)
                + (result.Candidates.Count > candidateLimit
                    ? " | ... (" + (result.Candidates.Count - candidateLimit) + " more)"
                    : string.Empty)
                + ".";
        }

        private static string DescribePhoneReference(TrackReference reference)
        {
            var parts = new List<string>();
            AddReferencePart(parts, "title", reference.Title);
            AddReferencePart(parts, "album artist", reference.AlbumArtist);
            AddReferencePart(parts, "album", reference.Album);
            if (reference.DiscNumber.HasValue)
            {
                parts.Add("disc='" + reference.DiscNumber.Value + "'");
            }

            if (reference.TrackNumber.HasValue)
            {
                parts.Add("track='" + reference.TrackNumber.Value + "'");
            }

            if (reference.DurationSeconds.HasValue)
            {
                parts.Add("duration='" + reference.DurationSeconds.Value + "s'");
            }

            return parts.Count == 0
                ? string.Empty
                : " Parsed phone metadata: " + string.Join(", ", parts) + ".";
        }

        private static void AddReferencePart(
            List<string> parts,
            string name,
            string? value)
        {
            if (!string.IsNullOrWhiteSpace(value))
            {
                parts.Add(name + "='" + value!.Trim() + "'");
            }
        }

        private static string ExtractExtendedInfoTitle(string value)
        {
            string title = value.Trim();
            int separator = title.IndexOf(" - ", StringComparison.Ordinal);
            return separator < 0 || separator + 3 >= title.Length
                ? title
                : title.Substring(separator + 3).Trim();
        }

        private static TrackReference CreatePhoneReference(
            string phonePath,
            string mediaFolder = DesktopSettings.DefaultPhoneMediaFolder,
            string? title = null,
            int? durationSeconds = null)
        {
            string[] segments = phonePath
                .Replace('\\', '/')
                .Split(SlashSeparator, StringSplitOptions.RemoveEmptyEntries);
            string[] rootSegments = (mediaFolder ?? string.Empty)
                .Replace('\\', '/')
                .Split(SlashSeparator, StringSplitOptions.RemoveEmptyEntries);
            int rootIndex = FindSegmentSequence(segments, rootSegments);
            int contentIndex = rootIndex < 0 ? -1 : rootIndex + rootSegments.Length;
            int directorySegmentCount = Math.Max(0, segments.Length - 1);
            string? artist = contentIndex >= 0 && contentIndex < directorySegmentCount
                ? segments[contentIndex]
                : null;
            string? album = contentIndex >= 0 && contentIndex + 1 < directorySegmentCount
                ? segments[contentIndex + 1]
                : null;
            string fileName = segments.Length == 0
                ? phonePath
                : segments[segments.Length - 1];
            PhoneFileNameMetadata fileMetadata =
                PhoneFileNameParser.Parse(fileName, artist);

            return new TrackReference(
                phonePath,
                artist: artist,
                title: string.IsNullOrWhiteSpace(title)
                    ? fileMetadata.Title
                    : title,
                durationSeconds: durationSeconds,
                albumArtist: artist,
                album: album,
                discNumber: fileMetadata.DiscNumber,
                trackNumber: fileMetadata.TrackNumber);
        }

        private static int FindSegmentSequence(
            string[] segments,
            string[] expected)
        {
            if (expected.Length == 0 || expected.Length > segments.Length)
            {
                return -1;
            }

            for (int start = 0; start <= segments.Length - expected.Length; start++)
            {
                bool matches = true;
                for (int index = 0; index < expected.Length; index++)
                {
                    if (!string.Equals(
                        segments[start + index],
                        expected[index],
                        StringComparison.OrdinalIgnoreCase))
                    {
                        matches = false;
                        break;
                    }
                }

                if (matches)
                {
                    return start;
                }
            }

            return -1;
        }
    }
}
