using System;
using System.Collections.Generic;
using System.Linq;

namespace Shmembee.Core.AudioSync
{
    public enum AudioSyncActionKind
    {
        Added,
        Updated,
        Moved,
        Removed
    }

    public sealed class AudioSourceTrack
    {
        public AudioSourceTrack(
            string pcPath,
            string? artist,
            string? albumArtist,
            string? album,
            string? title,
            int? discNumber,
            int? trackNumber,
            string? rawTrackNumber,
            long fileSizeBytes,
            long lastWriteUtcTicks)
        {
            if (string.IsNullOrWhiteSpace(pcPath))
            {
                throw new ArgumentException("A source track path is required.", nameof(pcPath));
            }

            PcPath = pcPath;
            Artist = artist;
            AlbumArtist = albumArtist;
            Album = album;
            Title = title;
            DiscNumber = discNumber;
            TrackNumber = trackNumber;
            RawTrackNumber = rawTrackNumber;
            FileSizeBytes = fileSizeBytes;
            LastWriteUtcTicks = lastWriteUtcTicks;
        }

        public string PcPath { get; }

        public string? Artist { get; }

        public string? AlbumArtist { get; }

        public string? Album { get; }

        public string? Title { get; }

        public int? DiscNumber { get; }

        public int? TrackNumber { get; }

        public string? RawTrackNumber { get; }

        public long FileSizeBytes { get; }

        public long LastWriteUtcTicks { get; }

        public long LastWriteEpochSeconds =>
            LastWriteUtcTicks > 0
                ? new DateTimeOffset(LastWriteUtcTicks, TimeSpan.Zero).ToUnixTimeSeconds()
                : 0;

        public AudioTrackTemplateMetadata ToTemplateMetadata() =>
            new AudioTrackTemplateMetadata(
                Artist,
                AlbumArtist,
                Album,
                Title,
                DiscNumber,
                TrackNumber,
                RawTrackNumber,
                PcPath);
    }

    public sealed class PhoneAudioRecord
    {
        public PhoneAudioRecord(
            string relativePath,
            long? sizeBytes,
            long? modifiedEpochSeconds = null,
            string? artist = null,
            string? album = null,
            string? title = null)
        {
            if (string.IsNullOrWhiteSpace(relativePath))
            {
                throw new ArgumentException("A phone relative path is required.", nameof(relativePath));
            }

            RelativePath = NormalizeRelativePath(relativePath);
            SizeBytes = sizeBytes;
            ModifiedEpochSeconds = modifiedEpochSeconds;
            Artist = artist;
            Album = album;
            Title = title;
        }

        public string RelativePath { get; }

        public long? SizeBytes { get; }

        public long? ModifiedEpochSeconds { get; }

        public string? Artist { get; }

        public string? Album { get; }

        public string? Title { get; }

        public static string NormalizeRelativePath(string path) =>
            path.Trim().Replace('\\', '/').TrimStart('/');
    }

    public sealed class AudioSyncManifestEntry
    {
        public AudioSyncManifestEntry(
            string pcPath,
            string phoneRelativePath,
            long pcSizeBytes,
            long pcLastWriteUtcTicks,
            long phoneSizeBytes,
            long phoneModifiedEpochSeconds,
            int maxArtworkPixels,
            DateTimeOffset updatedUtc)
        {
            PcPath = pcPath ?? throw new ArgumentNullException(nameof(pcPath));
            PhoneRelativePath = PhoneAudioRecord.NormalizeRelativePath(
                phoneRelativePath ?? throw new ArgumentNullException(nameof(phoneRelativePath)));
            PcSizeBytes = pcSizeBytes;
            PcLastWriteUtcTicks = pcLastWriteUtcTicks;
            PhoneSizeBytes = phoneSizeBytes;
            PhoneModifiedEpochSeconds = phoneModifiedEpochSeconds;
            MaxArtworkPixels = maxArtworkPixels;
            UpdatedUtc = updatedUtc;
        }

        public string PcPath { get; }

        public string PhoneRelativePath { get; }

        public long PcSizeBytes { get; }

        public long PcLastWriteUtcTicks { get; }

        public long PhoneSizeBytes { get; }

        public long PhoneModifiedEpochSeconds { get; }

        public int MaxArtworkPixels { get; }

        public DateTimeOffset UpdatedUtc { get; }
    }

    public sealed class AudioSyncItem
    {
        public AudioSyncItem(
            string itemId,
            AudioSyncActionKind action,
            string? pcPath,
            string targetPhonePath,
            string? previousPhonePath,
            string artist,
            string album,
            string title,
            long estimatedBytes,
            string reason,
            bool defaultIncluded,
            long pcSizeBytes = 0,
            long pcLastWriteUtcTicks = 0)
        {
            ItemId = itemId;
            Action = action;
            PcPath = pcPath;
            TargetPhonePath = targetPhonePath;
            PreviousPhonePath = previousPhonePath;
            Artist = artist;
            Album = album;
            Title = title;
            EstimatedBytes = estimatedBytes;
            Reason = reason;
            DefaultIncluded = defaultIncluded;
            PcSizeBytes = pcSizeBytes;
            PcLastWriteUtcTicks = pcLastWriteUtcTicks;
        }

        public string ItemId { get; }

        public AudioSyncActionKind Action { get; }

        public string? PcPath { get; }

        public string TargetPhonePath { get; }

        public string? PreviousPhonePath { get; }

        public string Artist { get; }

        public string Album { get; }

        public string Title { get; }

        public long EstimatedBytes { get; }

        public string Reason { get; }

        public bool DefaultIncluded { get; }

        public long PcSizeBytes { get; }

        public long PcLastWriteUtcTicks { get; }
    }

    public sealed class AudioSyncPlanOptions
    {
        public AudioSyncPlanOptions(
            string? namingTemplate = null,
            string? phoneMediaFolder = null,
            int maxArtworkPixels = 600,
            bool deleteUnlistedPhoneFiles = true)
        {
            NamingTemplate = string.IsNullOrWhiteSpace(namingTemplate)
                ? MusicNamingTemplate.DefaultTemplate
                : namingTemplate!.Trim();
            PhoneMediaFolder = string.IsNullOrWhiteSpace(phoneMediaFolder)
                ? "Music"
                : phoneMediaFolder!.Trim().Replace('\\', '/').Trim('/');
            MaxArtworkPixels = Math.Max(0, maxArtworkPixels);
            DeleteUnlistedPhoneFiles = deleteUnlistedPhoneFiles;
        }

        public string NamingTemplate { get; }

        public string PhoneMediaFolder { get; }

        public int MaxArtworkPixels { get; }

        public bool DeleteUnlistedPhoneFiles { get; }
    }

    public sealed class AudioSyncPlan
    {
        public AudioSyncPlan(
            IReadOnlyList<AudioSyncItem> items,
            IReadOnlyList<AudioSyncManifestEntry> adoptableBaselineEntries,
            int unchangedCount,
            int caseOnlyMatchedCount,
            int totalLibraryTracks,
            int totalPhoneAudioFiles,
            bool isInitialBaselineAdoption)
        {
            Items = items;
            AdoptableBaselineEntries = adoptableBaselineEntries;
            UnchangedCount = unchangedCount;
            CaseOnlyMatchedCount = caseOnlyMatchedCount;
            TotalLibraryTracks = totalLibraryTracks;
            TotalPhoneAudioFiles = totalPhoneAudioFiles;
            IsInitialBaselineAdoption = isInitialBaselineAdoption;
        }

        public IReadOnlyList<AudioSyncItem> Items { get; }

        public IReadOnlyList<AudioSyncManifestEntry> AdoptableBaselineEntries { get; }

        public int UnchangedCount { get; }

        public int CaseOnlyMatchedCount { get; }

        public int TotalLibraryTracks { get; }

        public int TotalPhoneAudioFiles { get; }

        public bool IsInitialBaselineAdoption { get; }

        public int AddedCount => Items.Count(item => item.Action == AudioSyncActionKind.Added);

        public int UpdatedCount => Items.Count(item => item.Action == AudioSyncActionKind.Updated);

        public int MovedCount => Items.Count(item => item.Action == AudioSyncActionKind.Moved);

        public int RemovedCount => Items.Count(item => item.Action == AudioSyncActionKind.Removed);
    }

    /// <summary>
    /// Computes an incremental, manifest-backed audio sync plan between MusicBee and Android,
    /// supporting zero-copy ADB renames, case-insensitive Android storage matching, and first-run
    /// baseline adoption without re-uploading already-synced tracks.
    /// </summary>
    public static class AudioSyncPlanner
    {
        private const long TimestampSkewAllowanceSeconds = 5;

        public static AudioSyncPlan Plan(
            IReadOnlyList<AudioSourceTrack> libraryTracks,
            IReadOnlyList<PhoneAudioRecord> phoneAudioFiles,
            IReadOnlyList<AudioSyncManifestEntry> manifestEntries,
            AudioSyncPlanOptions options,
            DateTimeOffset? nowUtc = null)
        {
            if (libraryTracks == null)
            {
                throw new ArgumentNullException(nameof(libraryTracks));
            }

            if (phoneAudioFiles == null)
            {
                throw new ArgumentNullException(nameof(phoneAudioFiles));
            }

            if (manifestEntries == null)
            {
                throw new ArgumentNullException(nameof(manifestEntries));
            }

            if (options == null)
            {
                throw new ArgumentNullException(nameof(options));
            }

            DateTimeOffset timestamp = nowUtc ?? DateTimeOffset.UtcNow;
            string mediaPrefix = options.PhoneMediaFolder + "/";

            var phoneByPathCI = new Dictionary<string, PhoneAudioRecord>(StringComparer.OrdinalIgnoreCase);
            var managedPhoneFiles = new List<PhoneAudioRecord>();
            bool phoneHasSizeMetadata = false;
            foreach (PhoneAudioRecord phoneFile in phoneAudioFiles)
            {
                if (!IsManagedAudioFile(phoneFile.RelativePath, mediaPrefix))
                {
                    continue;
                }

                if (!phoneByPathCI.ContainsKey(phoneFile.RelativePath))
                {
                    phoneByPathCI[phoneFile.RelativePath] = phoneFile;
                    managedPhoneFiles.Add(phoneFile);
                    if (phoneFile.SizeBytes.HasValue && phoneFile.SizeBytes.Value > 0)
                    {
                        phoneHasSizeMetadata = true;
                    }
                }
            }

            var manifestByPcPath = new Dictionary<string, AudioSyncManifestEntry>(StringComparer.OrdinalIgnoreCase);
            foreach (AudioSyncManifestEntry entry in manifestEntries)
            {
                manifestByPcPath[entry.PcPath] = entry;
            }

            // Filter unsupported extensions and deduplicate PC paths BEFORE template collision
            // assignment so non-audio files never steal disambiguation slots.
            var supportedTracks = new List<AudioSourceTrack>(libraryTracks.Count);
            var seenPcPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (AudioSourceTrack track in libraryTracks)
            {
                if (MusicNamingTemplate.IsSupportedAudioPath(track.PcPath)
                    && seenPcPaths.Add(track.PcPath))
                {
                    supportedTracks.Add(track);
                }
            }

            // Map each active manifest-owned phone path back to its owning PC track so cyclic
            // track swaps/renames (e.g. swapping track 01 and 02) are detected as Moves rather
            // than silently treating the other track's phone file as unchanged.
            var manifestOwnerByPhonePathCI = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (AudioSourceTrack track in supportedTracks)
            {
                if (manifestByPcPath.TryGetValue(track.PcPath, out AudioSyncManifestEntry? ownedEntry)
                    && !manifestOwnerByPhonePathCI.ContainsKey(ownedEntry.PhoneRelativePath))
                {
                    manifestOwnerByPhonePathCI[ownedEntry.PhoneRelativePath] = track.PcPath;
                }
            }

            IReadOnlyDictionary<string, string> targetPaths = MusicNamingTemplate.AssignUniqueRelativePaths(
                options.NamingTemplate,
                supportedTracks);

            var items = new List<AudioSyncItem>();
            var adoptableBaseline = new List<AudioSyncManifestEntry>();
            var claimedPhonePathsCI = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var targetPhonePathsCI = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            int unchangedCount = 0;
            int caseOnlyMatchedCount = 0;

            foreach (AudioSourceTrack track in supportedTracks)
            {
                string renderedTarget = targetPaths[track.PcPath];
                targetPhonePathsCI.Add(renderedTarget);
                bool hasManifest = manifestByPcPath.TryGetValue(track.PcPath, out AudioSyncManifestEntry? manifest);

                bool targetExistsOnPhone = phoneByPathCI.TryGetValue(renderedTarget, out PhoneAudioRecord? existingAtTarget);
                bool targetOwnedByDifferentActiveTrack = targetExistsOnPhone
                    && existingAtTarget != null
                    && manifestOwnerByPhonePathCI.TryGetValue(existingAtTarget.RelativePath, out string? ownerPcPath)
                    && !string.Equals(ownerPcPath, track.PcPath, StringComparison.OrdinalIgnoreCase);
                bool ownOldPathStillOnPhone = hasManifest
                    && manifest != null
                    && !string.Equals(manifest.PhoneRelativePath, renderedTarget, StringComparison.OrdinalIgnoreCase)
                    && phoneByPathCI.ContainsKey(manifest.PhoneRelativePath);

                if (targetExistsOnPhone
                    && existingAtTarget != null
                    && !targetOwnedByDifferentActiveTrack
                    && !ownOldPathStillOnPhone)
                {
                    claimedPhonePathsCI.Add(existingAtTarget.RelativePath);
                    if (!string.Equals(existingAtTarget.RelativePath, renderedTarget, StringComparison.Ordinal))
                    {
                        caseOnlyMatchedCount++;
                    }

                    bool phoneFileCorruptOrUnindexed = IsUnindexedOrEmptyPhoneFile(
                        existingAtTarget,
                        phoneHasSizeMetadata);

                    if (hasManifest && manifest != null)
                    {
                        bool pcChanged = manifest.PcSizeBytes != track.FileSizeBytes
                            || manifest.PcLastWriteUtcTicks != track.LastWriteUtcTicks
                            || manifest.MaxArtworkPixels != options.MaxArtworkPixels;
                        bool phoneSizeChanged = phoneFileCorruptOrUnindexed
                            || (existingAtTarget.SizeBytes.HasValue
                                && manifest.PhoneSizeBytes > 0
                                && existingAtTarget.SizeBytes.Value != manifest.PhoneSizeBytes);

                        if (!pcChanged && !phoneSizeChanged)
                        {
                            unchangedCount++;
                            if (!string.Equals(
                                manifest.PhoneRelativePath,
                                existingAtTarget.RelativePath,
                                StringComparison.OrdinalIgnoreCase)
                                && track.FileSizeBytes >= 0)
                            {
                                adoptableBaseline.Add(new AudioSyncManifestEntry(
                                    track.PcPath,
                                    existingAtTarget.RelativePath,
                                    track.FileSizeBytes,
                                    track.LastWriteUtcTicks,
                                    existingAtTarget.SizeBytes ?? manifest.PhoneSizeBytes,
                                    existingAtTarget.ModifiedEpochSeconds ?? manifest.PhoneModifiedEpochSeconds,
                                    options.MaxArtworkPixels,
                                    timestamp));
                            }

                            continue;
                        }

                        bool missingOnPc = track.FileSizeBytes < 0;
                        string reason = missingOnPc
                            ? "Source file missing on PC"
                            : (phoneFileCorruptOrUnindexed
                                ? "Phone file incomplete or unindexed in MediaStore"
                                : (manifest.MaxArtworkPixels != options.MaxArtworkPixels
                                    ? "Artwork target changed (" + manifest.MaxArtworkPixels + "px → " + options.MaxArtworkPixels + "px)"
                                    : (pcChanged ? "Modified in MusicBee" : "Phone file size differs from manifest")));

                        items.Add(new AudioSyncItem(
                            "upd:" + track.PcPath,
                            AudioSyncActionKind.Updated,
                            track.PcPath,
                            existingAtTarget.RelativePath,
                            previousPhonePath: null,
                            artist: track.Artist ?? string.Empty,
                            album: track.Album ?? string.Empty,
                            title: track.Title ?? string.Empty,
                            estimatedBytes: Math.Max(0, track.FileSizeBytes),
                            reason: reason,
                            defaultIncluded: !missingOnPc,
                            pcSizeBytes: Math.Max(0, track.FileSizeBytes),
                            pcLastWriteUtcTicks: track.LastWriteUtcTicks));
                    }
                    else
                    {
                        bool missingOnPc = track.FileSizeBytes < 0;
                        bool newerOnPc = !missingOnPc
                            && existingAtTarget.ModifiedEpochSeconds.HasValue
                            && existingAtTarget.ModifiedEpochSeconds.Value > 0
                            && track.LastWriteEpochSeconds > existingAtTarget.ModifiedEpochSeconds.Value + TimestampSkewAllowanceSeconds;

                        if (!missingOnPc && (phoneFileCorruptOrUnindexed || newerOnPc))
                        {
                            items.Add(new AudioSyncItem(
                                "upd:" + track.PcPath,
                                AudioSyncActionKind.Updated,
                                track.PcPath,
                                existingAtTarget.RelativePath,
                                previousPhonePath: null,
                                artist: track.Artist ?? string.Empty,
                                album: track.Album ?? string.Empty,
                                title: track.Title ?? string.Empty,
                                estimatedBytes: Math.Max(0, track.FileSizeBytes),
                                reason: phoneFileCorruptOrUnindexed
                                    ? "Phone file incomplete or unindexed in MediaStore"
                                    : "Newer on PC than phone",
                                defaultIncluded: true,
                                pcSizeBytes: track.FileSizeBytes,
                                pcLastWriteUtcTicks: track.LastWriteUtcTicks));
                        }
                        else if (missingOnPc)
                        {
                            unchangedCount++;
                        }
                        else
                        {
                            unchangedCount++;
                            adoptableBaseline.Add(new AudioSyncManifestEntry(
                                track.PcPath,
                                existingAtTarget.RelativePath,
                                track.FileSizeBytes,
                                track.LastWriteUtcTicks,
                                existingAtTarget.SizeBytes ?? track.FileSizeBytes,
                                existingAtTarget.ModifiedEpochSeconds ?? track.LastWriteEpochSeconds,
                                options.MaxArtworkPixels,
                                timestamp));
                        }
                    }

                    continue;
                }

                // Target path does not exist on phone yet (or is currently occupied by another
                // track in a swap/chain); check if manifest points to an existing previous phone
                // path we can rename/move in place with 0 bytes transferred.
                if (hasManifest
                    && manifest != null
                    && phoneByPathCI.TryGetValue(manifest.PhoneRelativePath, out PhoneAudioRecord? existingAtOldPath)
                    && !claimedPhonePathsCI.Contains(existingAtOldPath.RelativePath))
                {
                    claimedPhonePathsCI.Add(existingAtOldPath.RelativePath);

                    bool missingOnPc = track.FileSizeBytes < 0;
                    bool oldPhoneFileCorruptOrUnindexed = IsUnindexedOrEmptyPhoneFile(
                        existingAtOldPath,
                        phoneHasSizeMetadata);
                    bool pcChanged = manifest.PcSizeBytes != track.FileSizeBytes
                        || manifest.PcLastWriteUtcTicks != track.LastWriteUtcTicks
                        || manifest.MaxArtworkPixels != options.MaxArtworkPixels;
                    bool phoneSizeChanged = oldPhoneFileCorruptOrUnindexed
                        || (existingAtOldPath.SizeBytes.HasValue
                            && manifest.PhoneSizeBytes > 0
                            && existingAtOldPath.SizeBytes.Value != manifest.PhoneSizeBytes);

                    if (!missingOnPc && !pcChanged && !phoneSizeChanged)
                    {
                        items.Add(new AudioSyncItem(
                            "mov:" + track.PcPath,
                            AudioSyncActionKind.Moved,
                            track.PcPath,
                            renderedTarget,
                            previousPhonePath: existingAtOldPath.RelativePath,
                            artist: track.Artist ?? string.Empty,
                            album: track.Album ?? string.Empty,
                            title: track.Title ?? string.Empty,
                            estimatedBytes: 0,
                            reason: "Renamed / moved (ADB mv · 0 B)",
                            defaultIncluded: true,
                            pcSizeBytes: track.FileSizeBytes,
                            pcLastWriteUtcTicks: track.LastWriteUtcTicks));
                    }
                    else
                    {
                        items.Add(new AudioSyncItem(
                            "upd:" + track.PcPath,
                            AudioSyncActionKind.Updated,
                            track.PcPath,
                            renderedTarget,
                            previousPhonePath: existingAtOldPath.RelativePath,
                            artist: track.Artist ?? string.Empty,
                            album: track.Album ?? string.Empty,
                            title: track.Title ?? string.Empty,
                            estimatedBytes: Math.Max(0, track.FileSizeBytes),
                            reason: missingOnPc
                                ? "Source file missing on PC"
                                : (oldPhoneFileCorruptOrUnindexed
                                    ? "Phone file incomplete or unindexed in MediaStore (renamed)"
                                    : "Modified & renamed in MusicBee"),
                            defaultIncluded: !missingOnPc,
                            pcSizeBytes: Math.Max(0, track.FileSizeBytes),
                            pcLastWriteUtcTicks: track.LastWriteUtcTicks));
                    }

                    continue;
                }

                bool sourceMissingOnDisk = track.FileSizeBytes < 0;
                items.Add(new AudioSyncItem(
                    "add:" + track.PcPath,
                    AudioSyncActionKind.Added,
                    track.PcPath,
                    renderedTarget,
                    previousPhonePath: null,
                    artist: track.Artist ?? string.Empty,
                    album: track.Album ?? string.Empty,
                    title: track.Title ?? string.Empty,
                    estimatedBytes: Math.Max(0, track.FileSizeBytes),
                    reason: sourceMissingOnDisk
                        ? "Source file missing on PC"
                        : (hasManifest ? "Missing on phone" : "New track in MusicBee"),
                    defaultIncluded: !sourceMissingOnDisk,
                    pcSizeBytes: Math.Max(0, track.FileSizeBytes),
                    pcLastWriteUtcTicks: track.LastWriteUtcTicks));
            }

            foreach (PhoneAudioRecord phoneFile in managedPhoneFiles)
            {
                if (claimedPhonePathsCI.Contains(phoneFile.RelativePath)
                    || targetPhonePathsCI.Contains(phoneFile.RelativePath))
                {
                    continue;
                }

                items.Add(new AudioSyncItem(
                    "rem:" + phoneFile.RelativePath,
                    AudioSyncActionKind.Removed,
                    pcPath: null,
                    targetPhonePath: phoneFile.RelativePath,
                    previousPhonePath: phoneFile.RelativePath,
                    artist: phoneFile.Artist ?? string.Empty,
                    album: phoneFile.Album ?? string.Empty,
                    title: phoneFile.Title ?? GetLeafFileName(phoneFile.RelativePath),
                    estimatedBytes: Math.Max(0, phoneFile.SizeBytes ?? 0),
                    reason: "Not in MusicBee library",
                    defaultIncluded: options.DeleteUnlistedPhoneFiles));
            }

            List<AudioSyncItem> ordered = items
                .OrderBy(item => item.Action)
                .ThenBy(item => item.TargetPhonePath, StringComparer.OrdinalIgnoreCase)
                .ToList();

            bool isInitialAdoption = manifestEntries.Count == 0 && adoptableBaseline.Count > 0;

            return new AudioSyncPlan(
                ordered,
                adoptableBaseline,
                unchangedCount,
                caseOnlyMatchedCount,
                supportedTracks.Count,
                managedPhoneFiles.Count,
                isInitialAdoption);
        }

        private static bool IsUnindexedOrEmptyPhoneFile(
            PhoneAudioRecord phoneFile,
            bool phoneHasSizeMetadata) =>
            (phoneFile.SizeBytes.HasValue && phoneFile.SizeBytes.Value <= 0)
            || (phoneHasSizeMetadata && !phoneFile.SizeBytes.HasValue);

        private static bool IsManagedAudioFile(string relativePath, string mediaPrefix)
        {
            if (!relativePath.StartsWith(mediaPrefix, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            if (relativePath.IndexOf("/.thumbnails/", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                return false;
            }

            return MusicNamingTemplate.IsSupportedAudioPath(relativePath);
        }

        private static string GetLeafFileName(string relativePath)
        {
            int slash = relativePath.LastIndexOf('/');
            return slash >= 0 ? relativePath.Substring(slash + 1) : relativePath;
        }
    }
}
