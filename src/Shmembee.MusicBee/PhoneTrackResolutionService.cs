using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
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
        private static readonly Regex DiscSubfolderPattern = new Regex(
            @"^(?:disc|disk|cd)\s*(?<disc>\d{1,2})$",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

        public static IReadOnlyDictionary<string, string> ResolvePhoneMediaPaths(
            IPhoneMediaPathReader? phoneMediaPathReader,
            TrackResolverIndex resolver,
            string phoneMediaFolder,
            IReadOnlyDictionary<string, string> manualMatches,
            IEnumerable<string>? preferredUrls,
            CancellationToken cancellationToken,
            IProgress<PhoneMediaTraversalProgress>? progress,
            out HashSet<string> observedMediaPaths,
            string? androidStorageRoot = null) =>
            ResolvePhoneMediaPaths(
                phoneMediaPathReader,
                resolver,
                phoneMediaFolder,
                manualMatches,
                preferredUrls,
                cancellationToken,
                progress,
                out observedMediaPaths,
                out _,
                androidStorageRoot);

        public static IReadOnlyDictionary<string, string> ResolvePhoneMediaPaths(
            IPhoneMediaPathReader? phoneMediaPathReader,
            TrackResolverIndex resolver,
            string phoneMediaFolder,
            IReadOnlyDictionary<string, string> manualMatches,
            IEnumerable<string>? preferredUrls,
            CancellationToken cancellationToken,
            IProgress<PhoneMediaTraversalProgress>? progress,
            out HashSet<string> observedMediaPaths,
            out IReadOnlyDictionary<string, PhoneMediaTrack> observedMediaTracks,
            string? androidStorageRoot = null)
        {
            observedMediaPaths = new HashSet<string>(
                StringComparer.OrdinalIgnoreCase);
            var trackLookup = new Dictionary<string, PhoneMediaTrack>(
                StringComparer.OrdinalIgnoreCase);
            observedMediaTracks = trackLookup;
            if (phoneMediaPathReader == null)
            {
                return new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            }

            HashSet<string>? preferredUrlKeys =
                TrackResolverIndex.CreatePreferredUrlKeys(preferredUrls);
            IReadOnlyDictionary<string, string>? normalizedManualMatches =
                TrackResolverIndex.CreateApprovedMappings(manualMatches);
            IReadOnlyList<PhoneMediaTrack> mediaTracks = ReadMediaTracks(
                phoneMediaPathReader,
                cancellationToken,
                progress);
            if (mediaTracks.Count == 0)
            {
                return new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            }

            var localResults = new ConcurrentBag<(
                Dictionary<string, PhoneMediaTrack> Observed,
                Dictionary<string, Dictionary<string, MatchConfidence>> Matches)>();
            var parallelOptions = new ParallelOptions
            {
                CancellationToken = cancellationToken
            };
            Parallel.ForEach(
                Partitioner.Create(0, mediaTracks.Count),
                parallelOptions,
                () => (
                    Observed: new Dictionary<string, PhoneMediaTrack>(StringComparer.OrdinalIgnoreCase),
                    Matches: new Dictionary<string, Dictionary<string, MatchConfidence>>(StringComparer.OrdinalIgnoreCase)),
                (range, loopState, local) =>
                {
                    for (int index = range.Item1; index < range.Item2; index++)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        PhoneMediaTrack mediaTrack = mediaTracks[index];
                        string normalizedPath = TrackPathNormalizer.NormalizePhonePath(
                            mediaTrack.Path,
                            androidStorageRoot);
                        if (!local.Observed.ContainsKey(normalizedPath) || mediaTrack.HasAudioMetadata)
                        {
                            local.Observed[normalizedPath] = mediaTrack;
                        }

                        ResolutionResult result = ResolveMediaTrackWithFallbacks(
                            resolver,
                            mediaTrack,
                            phoneMediaFolder,
                            normalizedManualMatches,
                            preferredUrlKeys,
                            out _);
                        if (result.Status != ResolutionStatus.Matched || result.Match == null)
                        {
                            continue;
                        }

                        MatchConfidence confidence = result.Confidence ?? MatchConfidence.ReplacementMetadata;
                        if (!local.Matches.TryGetValue(
                            result.Match.Url,
                            out Dictionary<string, MatchConfidence>? paths))
                        {
                            paths = new Dictionary<string, MatchConfidence>(StringComparer.OrdinalIgnoreCase);
                            local.Matches.Add(result.Match.Url, paths);
                        }

                        if (!paths.TryGetValue(normalizedPath, out MatchConfidence existing)
                            || confidence > existing)
                        {
                            paths[normalizedPath] = confidence;
                        }
                    }

                    return local;
                },
                localResults.Add);

            var matches = new Dictionary<string, Dictionary<string, MatchConfidence>>(
                StringComparer.OrdinalIgnoreCase);
            foreach ((Dictionary<string, PhoneMediaTrack> localObserved, Dictionary<string, Dictionary<string, MatchConfidence>> localMatches) in localResults)
            {
                foreach (KeyValuePair<string, PhoneMediaTrack> entry in localObserved)
                {
                    observedMediaPaths.Add(entry.Key);
                    if (!trackLookup.ContainsKey(entry.Key) || entry.Value.HasAudioMetadata)
                    {
                        trackLookup[entry.Key] = entry.Value;
                    }
                }

                foreach (KeyValuePair<string, Dictionary<string, MatchConfidence>> pair in localMatches)
                {
                    if (!matches.TryGetValue(pair.Key, out Dictionary<string, MatchConfidence>? target))
                    {
                        target = new Dictionary<string, MatchConfidence>(StringComparer.OrdinalIgnoreCase);
                        matches.Add(pair.Key, target);
                    }

                    foreach (KeyValuePair<string, MatchConfidence> candidate in pair.Value)
                    {
                        if (!target.TryGetValue(candidate.Key, out MatchConfidence existing)
                            || candidate.Value > existing)
                        {
                            target[candidate.Key] = candidate.Value;
                        }
                    }
                }
            }

            var resolved = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (KeyValuePair<string, Dictionary<string, MatchConfidence>> item in matches)
            {
                if (item.Value.Count == 1)
                {
                    resolved[item.Key] = item.Value.Keys.First();
                    continue;
                }

                MatchConfidence bestConfidence = item.Value.Values.Max();
                List<string> bestPaths = item.Value
                    .Where(candidate => candidate.Value == bestConfidence)
                    .Select(candidate => candidate.Key)
                    .ToList();
                if (bestPaths.Count == 1)
                {
                    resolved[item.Key] = bestPaths[0];
                }
            }

            return resolved;
        }

        public static IReadOnlyDictionary<string, string> BuildUniqueMediaPathLookup(
            IReadOnlyDictionary<string, string>? mediaPaths,
            string? androidStorageRoot = null)
        {
            var lookup = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (mediaPaths == null || mediaPaths.Count == 0)
            {
                return lookup;
            }

            var ambiguous = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (KeyValuePair<string, string> item in mediaPaths)
            {
                string normalizedPhone = TrackPathNormalizer.NormalizePhonePath(
                    item.Value,
                    androidStorageRoot);
                if (ambiguous.Contains(normalizedPhone))
                {
                    continue;
                }

                if (lookup.TryGetValue(normalizedPhone, out string? existingUrl))
                {
                    if (!string.Equals(existingUrl, item.Key, StringComparison.OrdinalIgnoreCase))
                    {
                        lookup.Remove(normalizedPhone);
                        ambiguous.Add(normalizedPhone);
                    }
                }
                else
                {
                    lookup[normalizedPhone] = item.Key;
                }
            }

            return lookup;
        }

        public static IReadOnlyList<ResolvedHarnessTrack> ResolvePhoneTracks(
            PlaylistState phoneState,
            TrackResolverIndex resolver,
            AcceptedBaseline? baseline,
            IReadOnlyDictionary<string, string> manualMatches,
            IEnumerable<string>? preferredUrls = null,
            string mediaFolder = DesktopSettings.DefaultPhoneMediaFolder,
            IReadOnlyDictionary<string, string>? mediaPaths = null,
            ISet<string>? observedMediaPaths = null,
            IReadOnlyDictionary<string, PhoneMediaTrack>? observedMediaTracks = null,
            IReadOnlyDictionary<string, string>? uniqueMediaPathLookup = null,
            string? androidStorageRoot = null)
        {
            IReadOnlyDictionary<string, string> reverseMedia = uniqueMediaPathLookup
                ?? BuildUniqueMediaPathLookup(mediaPaths, androidStorageRoot);
            Dictionary<string, string>? baselineLookup = null;
            if (baseline != null && baseline.Tracks.Count > 0)
            {
                baselineLookup = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                var ambiguousBaseline = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (SynchronizationTrack track in baseline.Tracks)
                {
                    string normalizedPhone = TrackPathNormalizer.NormalizePhonePath(
                        track.PhonePath,
                        androidStorageRoot);
                    if (ambiguousBaseline.Contains(normalizedPhone))
                    {
                        continue;
                    }

                    if (baselineLookup.TryGetValue(normalizedPhone, out string? existingUrl))
                    {
                        if (!string.Equals(existingUrl, track.MusicBeeUrl, StringComparison.OrdinalIgnoreCase))
                        {
                            baselineLookup.Remove(normalizedPhone);
                            ambiguousBaseline.Add(normalizedPhone);
                        }
                    }
                    else
                    {
                        baselineLookup[normalizedPhone] = track.MusicBeeUrl;
                    }
                }
            }

            HashSet<string>? preferredUrlKeys =
                TrackResolverIndex.CreatePreferredUrlKeys(preferredUrls);
            IReadOnlyDictionary<string, string>? normalizedManual =
                TrackResolverIndex.CreateApprovedMappings(manualMatches);
            IReadOnlyDictionary<string, string>? approvedMappings = CreateApprovedMappingsView(
                normalizedManual ?? manualMatches,
                reverseMedia,
                baselineLookup);
            var baselineTombstones = new BaselineTombstoneMatcher(
                baseline?.Tracks ?? Array.Empty<SynchronizationTrack>());
            var resolved = new List<ResolvedHarnessTrack>(phoneState.Entries.Count);
            for (int index = 0; index < phoneState.Entries.Count; index++)
            {
                string path = phoneState.Entries[index];
                string normalizedPath = TrackPathNormalizer.NormalizePhonePath(
                    path,
                    androidStorageRoot);
                PlaylistEntryMetadata? metadata =
                    index < phoneState.EntryMetadata.Count
                        ? phoneState.EntryMetadata[index]
                        : null;
                if (metadata != null
                    && !string.Equals(
                        TrackPathNormalizer.NormalizePhonePath(metadata.Path, androidStorageRoot),
                        normalizedPath,
                        StringComparison.OrdinalIgnoreCase))
                {
                    metadata = null;
                }

                PhoneMediaTrack liveTrack = observedMediaTracks != null
                    && observedMediaTracks.TryGetValue(normalizedPath, out PhoneMediaTrack? found)
                    ? found
                    : new PhoneMediaTrack(path);
                ResolutionResult result = ResolveMediaTrackWithFallbacks(
                    resolver,
                    liveTrack.HasAudioMetadata
                        ? new PhoneMediaTrack(
                            path,
                            artist: liveTrack.Artist,
                            albumArtist: liveTrack.AlbumArtist,
                            album: liveTrack.Album,
                            title: liveTrack.Title,
                            durationSeconds: liveTrack.DurationSeconds ?? metadata?.DurationSeconds,
                            discNumber: liveTrack.DiscNumber,
                            trackNumber: liveTrack.TrackNumber,
                            sizeBytes: liveTrack.SizeBytes)
                        : new PhoneMediaTrack(
                            path,
                            durationSeconds: metadata?.DurationSeconds),
                    mediaFolder,
                    approvedMappings,
                    preferredUrlKeys,
                    out TrackReference reference);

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
                        && observedMediaPaths.Contains(normalizedPath);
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
                    && observedMediaPaths.Contains(normalizedPath);
                resolved.Add(new ResolvedHarnessTrack(
                    result.Match.Id,
                    result.Match.Url,
                    resolvedMediaPath ? currentMediaPath! : path,
                    sourcePhonePath: path,
                    phonePathIsCurrent: resolvedMediaPath || sourcePathIsCurrent));
            }

            return resolved;
        }

        private static IReadOnlyList<PhoneMediaTrack> ReadMediaTracks(
            IPhoneMediaPathReader reader,
            CancellationToken cancellationToken,
            IProgress<PhoneMediaTraversalProgress>? progress)
        {
            if (reader is IProgressivePhoneMediaTrackReader progressiveTrackReader)
            {
                return progressiveTrackReader.ReadMediaTracks(cancellationToken, progress);
            }

            if (reader is IPhoneMediaTrackReader trackReader)
            {
                return trackReader.ReadMediaTracks();
            }

            IReadOnlyList<string> paths = reader is IProgressivePhoneMediaPathReader progressive
                ? progressive.ReadMediaPaths(cancellationToken, progress)
                : reader.ReadMediaPaths();
            return paths.Select(path => new PhoneMediaTrack(path)).ToList();
        }

        private static ResolutionResult ResolveMediaTrackWithFallbacks(
            TrackResolverIndex resolver,
            PhoneMediaTrack mediaTrack,
            string mediaFolder,
            IReadOnlyDictionary<string, string>? approvedMappings,
            HashSet<string>? preferredUrlKeys,
            out TrackReference bestReference)
        {
            ParsedPhonePath pathInfo = ParsePhonePath(mediaTrack.Path, mediaFolder);
            TrackReference primary = mediaTrack.HasAudioMetadata
                ? CreateMediaTrackReference(mediaTrack, pathInfo)
                : CreatePhoneReference(pathInfo, mediaTrack.Path, durationSeconds: mediaTrack.DurationSeconds);
            bestReference = primary;
            ResolutionResult bestResult = resolver.Resolve(
                primary,
                approvedMappings,
                preferredUrlKeys);
            if (bestResult.Status == ResolutionStatus.Matched)
            {
                return bestResult;
            }

            if (mediaTrack.HasAudioMetadata)
            {
                TrackReference pathReference = CreatePhoneReference(
                    pathInfo,
                    mediaTrack.Path,
                    durationSeconds: mediaTrack.DurationSeconds);
                ResolutionResult pathResult = resolver.Resolve(
                    pathReference,
                    approvedMappings,
                    preferredUrlKeys);
                if (IsBetterResolution(pathResult, bestResult))
                {
                    bestResult = pathResult;
                    bestReference = pathReference;
                    if (bestResult.Status == ResolutionStatus.Matched)
                    {
                        return bestResult;
                    }
                }
            }

            if (!string.IsNullOrWhiteSpace(pathInfo.FileMetadata.EmbeddedArtist)
                && !string.IsNullOrWhiteSpace(pathInfo.FileMetadata.EmbeddedTitle))
            {
                TrackReference embeddedReference = new TrackReference(
                    mediaTrack.Path,
                    artist: pathInfo.FileMetadata.EmbeddedArtist,
                    title: pathInfo.FileMetadata.EmbeddedTitle,
                    durationSeconds: mediaTrack.DurationSeconds,
                    albumArtist: mediaTrack.AlbumArtist ?? pathInfo.FolderArtist,
                    album: mediaTrack.Album ?? pathInfo.FolderAlbum,
                    discNumber: mediaTrack.DiscNumber ?? pathInfo.DiscNumber,
                    trackNumber: mediaTrack.TrackNumber ?? pathInfo.FileMetadata.TrackNumber);
                ResolutionResult embeddedResult = resolver.Resolve(
                    embeddedReference,
                    approvedMappings,
                    preferredUrlKeys);
                if (IsBetterResolution(embeddedResult, bestResult))
                {
                    bestResult = embeddedResult;
                    bestReference = embeddedReference;
                    if (bestResult.Status == ResolutionStatus.Matched)
                    {
                        return bestResult;
                    }
                }
            }

            if (pathInfo.DeepFolderArtist != null
                && !string.Equals(
                    pathInfo.DeepFolderArtist,
                    pathInfo.FolderArtist,
                    StringComparison.OrdinalIgnoreCase))
            {
                PhoneFileNameMetadata deepFile = PhoneFileNameParser.Parse(
                    pathInfo.FileName,
                    pathInfo.DeepFolderArtist);
                TrackReference deepReference = new TrackReference(
                    mediaTrack.Path,
                    artist: pathInfo.DeepFolderArtist,
                    title: deepFile.Title,
                    durationSeconds: mediaTrack.DurationSeconds,
                    albumArtist: pathInfo.DeepFolderArtist,
                    album: pathInfo.DeepFolderAlbum,
                    discNumber: deepFile.DiscNumber ?? pathInfo.FolderDiscNumber,
                    trackNumber: deepFile.TrackNumber);
                ResolutionResult deepResult = resolver.Resolve(
                    deepReference,
                    approvedMappings,
                    preferredUrlKeys);
                if (IsBetterResolution(deepResult, bestResult))
                {
                    bestResult = deepResult;
                    bestReference = deepReference;
                }
            }

            return bestResult;
        }

        private static TrackReference CreateMediaTrackReference(
            PhoneMediaTrack mediaTrack,
            ParsedPhonePath pathInfo) =>
            new TrackReference(
                mediaTrack.Path,
                artist: mediaTrack.Artist ?? mediaTrack.AlbumArtist ?? pathInfo.FolderArtist,
                title: mediaTrack.Title ?? pathInfo.FileMetadata.Title,
                durationSeconds: mediaTrack.DurationSeconds,
                albumArtist: mediaTrack.AlbumArtist ?? mediaTrack.Artist ?? pathInfo.FolderArtist,
                album: mediaTrack.Album ?? pathInfo.FolderAlbum,
                discNumber: mediaTrack.DiscNumber ?? pathInfo.DiscNumber,
                trackNumber: mediaTrack.TrackNumber ?? pathInfo.FileMetadata.TrackNumber);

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
            int? durationSeconds = null) =>
            CreatePhoneReference(
                ParsePhonePath(phonePath, mediaFolder),
                phonePath,
                title,
                durationSeconds);

        private static TrackReference CreatePhoneReference(
            ParsedPhonePath parsed,
            string phonePath,
            string? title = null,
            int? durationSeconds = null) =>
            new TrackReference(
                phonePath,
                artist: parsed.FolderArtist,
                title: string.IsNullOrWhiteSpace(title)
                    ? parsed.FileMetadata.Title
                    : title,
                durationSeconds: durationSeconds,
                albumArtist: parsed.FolderArtist,
                album: parsed.FolderAlbum,
                discNumber: parsed.DiscNumber,
                trackNumber: parsed.FileMetadata.TrackNumber);

        private static ParsedPhonePath ParsePhonePath(
            string phonePath,
            string mediaFolder)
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

            int? folderDiscNumber = null;
            int effectiveDirCount = directorySegmentCount;
            if (contentIndex >= 0 && effectiveDirCount > contentIndex)
            {
                Match discMatch = DiscSubfolderPattern.Match(segments[effectiveDirCount - 1]);
                if (discMatch.Success
                    && int.TryParse(
                        discMatch.Groups["disc"].Value,
                        NumberStyles.Integer,
                        CultureInfo.InvariantCulture,
                        out int disc))
                {
                    folderDiscNumber = disc;
                    effectiveDirCount--;
                }
            }

            string? artist = contentIndex >= 0 && contentIndex < effectiveDirCount
                ? segments[contentIndex]
                : null;
            string? album = contentIndex >= 0 && contentIndex + 1 < effectiveDirCount
                ? segments[contentIndex + 1]
                : null;
            string? deepArtist = null;
            string? deepAlbum = null;
            if (contentIndex >= 0 && effectiveDirCount - contentIndex >= 3)
            {
                deepArtist = segments[effectiveDirCount - 2];
                deepAlbum = segments[effectiveDirCount - 1];
            }

            string fileName = segments.Length == 0
                ? phonePath
                : segments[segments.Length - 1];
            PhoneFileNameMetadata fileMetadata =
                PhoneFileNameParser.Parse(fileName, artist);

            return new ParsedPhonePath(
                artist,
                album,
                deepArtist,
                deepAlbum,
                folderDiscNumber,
                fileName,
                fileMetadata);
        }

        private sealed class ParsedPhonePath
        {
            public ParsedPhonePath(
                string? folderArtist,
                string? folderAlbum,
                string? deepFolderArtist,
                string? deepFolderAlbum,
                int? folderDiscNumber,
                string fileName,
                PhoneFileNameMetadata fileMetadata)
            {
                FolderArtist = folderArtist;
                FolderAlbum = folderAlbum;
                DeepFolderArtist = deepFolderArtist;
                DeepFolderAlbum = deepFolderAlbum;
                FolderDiscNumber = folderDiscNumber;
                FileName = fileName;
                FileMetadata = fileMetadata;
            }

            public string? FolderArtist { get; }

            public string? FolderAlbum { get; }

            public string? DeepFolderArtist { get; }

            public string? DeepFolderAlbum { get; }

            public int? FolderDiscNumber { get; }

            public string FileName { get; }

            public PhoneFileNameMetadata FileMetadata { get; }

            public int? DiscNumber => FileMetadata.DiscNumber ?? FolderDiscNumber;
        }

        private static IReadOnlyDictionary<string, string>? CreateApprovedMappingsView(
            IReadOnlyDictionary<string, string> manualMatches,
            IReadOnlyDictionary<string, string> reverseMedia,
            Dictionary<string, string>? baselineLookup)
        {
            bool hasManual = manualMatches.Count > 0;
            bool hasMedia = reverseMedia.Count > 0;
            bool hasBaseline = baselineLookup != null && baselineLookup.Count > 0;
            if (!hasManual && !hasMedia && !hasBaseline)
            {
                return null;
            }

            if (!hasManual && !hasBaseline)
            {
                return reverseMedia;
            }

            if (!hasMedia && !hasBaseline)
            {
                return manualMatches;
            }

            return new LayeredMappingDictionary(manualMatches, reverseMedia, baselineLookup);
        }

        private sealed class LayeredMappingDictionary : IReadOnlyDictionary<string, string>
        {
            private readonly IReadOnlyDictionary<string, string> manualMatches;
            private readonly IReadOnlyDictionary<string, string> reverseMedia;
            private readonly Dictionary<string, string>? baselineLookup;
            private Dictionary<string, string>? materialized;

            public LayeredMappingDictionary(
                IReadOnlyDictionary<string, string> manualMatches,
                IReadOnlyDictionary<string, string> reverseMedia,
                Dictionary<string, string>? baselineLookup)
            {
                this.manualMatches = manualMatches;
                this.reverseMedia = reverseMedia;
                this.baselineLookup = baselineLookup;
            }

            public string this[string key] =>
                TryGetValue(key, out string? value)
                    ? value
                    : throw new KeyNotFoundException("Key not found: " + key);

            public IEnumerable<string> Keys => Materialize().Keys;

            public IEnumerable<string> Values => Materialize().Values;

            public int Count => Materialize().Count;

            public bool ContainsKey(string key) =>
                manualMatches.ContainsKey(key)
                || reverseMedia.ContainsKey(key)
                || (baselineLookup != null && baselineLookup.ContainsKey(key));

            public bool TryGetValue(string key, out string value)
            {
                if (manualMatches.TryGetValue(key, out value!))
                {
                    return true;
                }

                if (reverseMedia.TryGetValue(key, out value!))
                {
                    return true;
                }

                if (baselineLookup != null && baselineLookup.TryGetValue(key, out value!))
                {
                    return true;
                }

                value = string.Empty;
                return false;
            }

            public IEnumerator<KeyValuePair<string, string>> GetEnumerator() =>
                Materialize().GetEnumerator();

            System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() =>
                GetEnumerator();

            private Dictionary<string, string> Materialize()
            {
                if (materialized != null)
                {
                    return materialized;
                }

                var combined = new Dictionary<string, string>(
                    reverseMedia.Count + manualMatches.Count + (baselineLookup?.Count ?? 0),
                    StringComparer.OrdinalIgnoreCase);
                foreach (KeyValuePair<string, string> item in reverseMedia)
                {
                    combined[item.Key] = item.Value;
                }

                if (baselineLookup != null)
                {
                    foreach (KeyValuePair<string, string> item in baselineLookup)
                    {
                        if (!combined.ContainsKey(item.Key))
                        {
                            combined[item.Key] = item.Value;
                        }
                    }
                }

                foreach (KeyValuePair<string, string> item in manualMatches)
                {
                    combined[item.Key] = item.Value;
                }

                materialized = combined;
                return combined;
            }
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
