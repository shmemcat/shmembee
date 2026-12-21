using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Shmembee.Application.AudioSync;
using Shmembee.Application.Desktop;
using Shmembee.Application.Ports;
using Shmembee.Application.Reconciliation;
using Shmembee.Application.Synchronization;
using Shmembee.Core.AudioSync;
using Shmembee.Core.Paths;
using Shmembee.Core.Playlists;
using Shmembee.Core.Recipes;
using Shmembee.Core.Reconciliation;
using Shmembee.Core.Resolution;
using Shmembee.Infrastructure.Persistence;
using Shmembee.Infrastructure.Playlists;
using Shmembee.Infrastructure.Recipes;
using Shmembee.Infrastructure.Settings;
using Shmembee.Windows;

namespace MusicBeePlugin
{
    internal enum HarnessPlaylistVisualState
    {
        Unchanged,
        Changed,
        OneSided,
        OrderOnly,
        Attention
    }

    internal sealed class TrackDisplayInfo
    {
        public TrackDisplayInfo(
            string url,
            string? title,
            string? artist,
            string? album,
            int? trackNumber,
            int? durationSeconds)
        {
            Url = url;
            Title = title?.Trim() ?? string.Empty;
            Artist = artist?.Trim() ?? string.Empty;
            Album = album?.Trim() ?? string.Empty;
            TrackNumber = trackNumber;
            DurationSeconds = durationSeconds;
        }

        public string Url { get; }
        public string Title { get; }
        public string Artist { get; }
        public string Album { get; }
        public int? TrackNumber { get; }
        public int? DurationSeconds { get; }

        public string DisplayTitle
        {
            get
            {
                if (!string.IsNullOrEmpty(Title) && !string.IsNullOrEmpty(Artist))
                {
                    return Title + " — " + Artist;
                }

                if (!string.IsNullOrEmpty(Title))
                {
                    return Title;
                }

                return Path.GetFileName(Url);
            }
        }
    }

    internal sealed class HarnessPlaylistApplyItem
    {
        public HarnessPlaylistApplyItem(
            string displayName,
            string outcome,
            bool succeeded,
            bool hasWarning,
            TimeSpan elapsed,
            string details)
        {
            DisplayName = displayName;
            Outcome = outcome;
            Succeeded = succeeded;
            HasWarning = hasWarning;
            Elapsed = elapsed;
            Details = details;
        }

        public string DisplayName { get; }
        public string Outcome { get; }
        public bool Succeeded { get; }
        public bool HasWarning { get; }
        public TimeSpan Elapsed { get; }
        public string Details { get; }
    }

    internal sealed class HarnessPlaylistRow
    {
        public HarnessPlaylistRow(
            string rowId,
            string displayName,
            string? musicBeeName,
            string? phoneName,
            string musicBeeChecksum,
            string phoneChecksum,
            string statusText,
            HarnessPlaylistVisualState visualState,
            PlaylistDiff? diff,
            PlaylistPairContext? pairContext = null,
            string? musicBeePlaylistId = null,
            string? phoneBackingName = null,
            bool isAutoPlaylist = false,
            string? phonePlaylistId = null)
        {
            RowId = rowId;
            DisplayName = displayName;
            MusicBeeName = musicBeeName;
            PhoneName = phoneName;
            MusicBeeChecksum = musicBeeChecksum;
            PhoneChecksum = phoneChecksum;
            StatusText = statusText;
            VisualState = visualState;
            Diff = diff;
            PairContext = pairContext;
            MusicBeePlaylistId = musicBeePlaylistId;
            PhoneBackingName = phoneBackingName;
            IsAutoPlaylist = isAutoPlaylist;
            PhonePlaylistId = phonePlaylistId ?? pairContext?.PhonePlaylistId;
            if (diff != null)
            {
                MusicBeeTrackCount = diff.MusicBeeOrder.Count;
                PhoneTrackCount = diff.PhoneOrder.Count;
                int addedMb = 0;
                int addedPhone = 0;
                int removed = 0;
                int pathDiff = 0;
                int unmatched = 0;
                foreach (PlaylistOccurrence occ in diff.Occurrences)
                {
                    if (occ.Change == PlaylistOccurrenceChange.AddedInMusicBee)
                    {
                        addedMb++;
                    }
                    else if (occ.Change == PlaylistOccurrenceChange.AddedOnPhone)
                    {
                        addedPhone++;
                    }
                    else if (occ.Change == PlaylistOccurrenceChange.RemovedFromMusicBee
                        || occ.Change == PlaylistOccurrenceChange.RemovedFromPhone)
                    {
                        removed++;
                    }

                    if (occ.HasPhonePathDifference)
                    {
                        pathDiff++;
                    }

                    if (occ.PhoneEntry?.MusicBeeValueUnavailable == true
                        || (occ.Membership == OccurrenceMembership.MusicBeeOnly
                            && occ.IsChoiceBlocked(OccurrenceChoice.MusicBee, out _))
                        || (occ.Membership == OccurrenceMembership.PhoneOnly
                            && occ.IsChoiceBlocked(OccurrenceChoice.Phone, out _)))
                    {
                        unmatched++;
                    }
                }

                AddedMusicBeeCount = addedMb;
                AddedPhoneCount = addedPhone;
                RemovedCount = removed;
                PathDiffCount = pathDiff;
                UnmatchedCount = unmatched;
                OrderMoveCount = CountOrderMoves(diff);
            }
        }

        public string RowId { get; }
        public string DisplayName { get; }
        public string? MusicBeeName { get; }
        public string? PhoneName { get; }
        public string MusicBeeChecksum { get; }
        public string PhoneChecksum { get; }
        public string StatusText { get; }
        public HarnessPlaylistVisualState VisualState { get; }
        public PlaylistDiff? Diff { get; }
        public PlaylistPairContext? PairContext { get; }
        public string? MusicBeePlaylistId { get; }
        public string? PhoneBackingName { get; }
        public bool IsAutoPlaylist { get; }
        public string? PhonePlaylistId { get; }
        public bool IsPaired => PairContext != null;
        public int MusicBeeTrackCount { get; }
        public int PhoneTrackCount { get; }
        public int AddedMusicBeeCount { get; }
        public int AddedPhoneCount { get; }
        public int RemovedCount { get; }
        public int PathDiffCount { get; }
        public int UnmatchedCount { get; }
        public int OrderMoveCount { get; }
        public int TotalDiffCount => AddedMusicBeeCount + AddedPhoneCount + RemovedCount + PathDiffCount;

        private static int CountOrderMoves(PlaylistDiff diff)
        {
            if (diff.MusicBeeOrder.Count == 0 || diff.PhoneOrder.Count == 0)
            {
                return 0;
            }

            var phoneIndex = new Dictionary<string, int>(StringComparer.Ordinal);
            var sharedMb = new List<string>();
            for (int i = 0; i < diff.PhoneOrder.Count; i++)
            {
                phoneIndex[diff.PhoneOrder[i]] = i;
            }

            foreach (string key in diff.MusicBeeOrder)
            {
                if (phoneIndex.ContainsKey(key))
                {
                    sharedMb.Add(key);
                }
            }

            var sharedMbSet = new HashSet<string>(sharedMb, StringComparer.Ordinal);
            var sharedPhone = diff.PhoneOrder.Where(sharedMbSet.Contains).ToList();
            int moved = 0;
            for (int i = 0; i < Math.Min(sharedMb.Count, sharedPhone.Count); i++)
            {
                if (!string.Equals(sharedMb[i], sharedPhone[i], StringComparison.Ordinal))
                {
                    moved++;
                }
            }

            return moved;
        }
    }

    internal sealed class HarnessBatchApplyResult
    {
        public HarnessBatchApplyResult(
            int succeededCount,
            int failedCount,
            string summary,
            IEnumerable<string> succeededRowIds,
            bool wasCancelled = false,
            int rolledBackCount = 0,
            int notStartedCount = 0,
            IEnumerable<HarnessPlaylistApplyItem>? items = null,
            string? musicBeeBackupPath = null,
            string? phoneBackupPath = null,
            string? syncLogPath = null,
            TimeSpan elapsed = default,
            bool syncedAnyPhoneChange = false)
        {
            SucceededCount = succeededCount;
            FailedCount = failedCount;
            Summary = summary;
            SucceededRowIds = succeededRowIds.ToList();
            WasCancelled = wasCancelled;
            RolledBackCount = rolledBackCount;
            NotStartedCount = notStartedCount;
            Items = items?.ToList() ?? new List<HarnessPlaylistApplyItem>();
            MusicBeeBackupPath = musicBeeBackupPath;
            PhoneBackupPath = phoneBackupPath;
            SyncLogPath = syncLogPath;
            Elapsed = elapsed;
            SyncedAnyPhoneChange = syncedAnyPhoneChange;
        }

        public int SucceededCount { get; }
        public int FailedCount { get; }
        public string Summary { get; }
        public IReadOnlyList<string> SucceededRowIds { get; }
        public bool WasCancelled { get; }
        public int RolledBackCount { get; }
        public int NotStartedCount { get; }
        public IReadOnlyList<HarnessPlaylistApplyItem> Items { get; }
        public string? MusicBeeBackupPath { get; }
        public string? PhoneBackupPath { get; }
        public string? SyncLogPath { get; }
        public TimeSpan Elapsed { get; }
        public bool SyncedAnyPhoneChange { get; }
    }

    internal sealed class HarnessOperationProgress
    {
        public HarnessOperationProgress(int percentage, string status)
        {
            Percentage = percentage;
            Status = status;
        }

        public int Percentage { get; }
        public string Status { get; }
    }

    internal sealed class InlineProgress<T> : IProgress<T>
    {
        private readonly Action<T> report;

        public InlineProgress(Action<T> report)
        {
            this.report = report ?? throw new ArgumentNullException(nameof(report));
        }

        public void Report(T value) => report(value);
    }

    internal sealed class PlaylistSyncController
    {
        private readonly Plugin.MusicBeeApiInterface api;
        private readonly string storagePath;
        private readonly MusicBeeLibraryReader libraryReader;
        private readonly MusicBeePlaylistWriter directMusicBeeWriter;
        private readonly DispatchedMusicBeePlaylistWriter musicBeeWriter;
        private PhonePlaylistStateReader phoneReader = null!;
        private readonly IPhonePlaylistSnapshotReader? injectedPlaylistReader;
        private readonly IProgressivePhoneMediaPathReader? injectedMediaReader;
        private readonly IPhonePlaylistWriter? injectedPhoneWriter;
        private readonly IPhoneConnectionProbe? injectedPhoneProbe;
        private readonly IAudioFileSyncTransport? injectedAudioSyncTransport;
        private readonly IArtworkImageResizer artworkImageResizer;
        private IPhonePlaylistWriter phoneWriter = null!;
        private IPhoneConnectionProbe? phoneProbe;
        private ISidecarFileTransport? sidecarTransport;
        private IAudioFileSyncTransport? audioSyncTransport;
        private readonly string syncLogDirectory;
        private PostSyncPlaylistBackup? postSyncBackup;
        private MusicBeePlaylistBackup? musicBeePlaylistBackup;
        private LiveRecipeBackup? liveRecipeBackup;
        private readonly AcceptedBaselineStore baselineStore;
        private readonly AudioSyncManifestStore audioManifestStore;
        private readonly SynchronizationHistoryStore history;
        private readonly DesktopSettingsStore settingsStore;
        private DesktopSettings settings;
        private readonly string? quarantinedSettingsPath;
        private readonly PhoneReadSnapshot phoneReadSnapshot = new PhoneReadSnapshot();
        private IPhonePlaylistSnapshotReader devicePlaylistReader = null!;
        private IProgressivePhoneMediaPathReader deviceMediaReader = null!;
        private readonly ManualTrackMatchStore manualMatchStore;
        private IReadOnlyList<HarnessPlaylistRow> loadedRows = Array.Empty<HarnessPlaylistRow>();
        private AudioSyncPlan? currentAudioSyncPlan;
        private Dictionary<string, AudioSyncItem> pendingAudioSyncByPcPath =
            new Dictionary<string, AudioSyncItem>(StringComparer.OrdinalIgnoreCase);
        private IReadOnlyList<MusicLibraryTrack> cachedRawLibraryTracks = Array.Empty<MusicLibraryTrack>();
        private IReadOnlyDictionary<string, string> manualMatches;
        private IReadOnlyDictionary<string, TrackDisplayInfo> trackMetadata =
            new Dictionary<string, TrackDisplayInfo>(StringComparer.OrdinalIgnoreCase);
        private IReadOnlyList<TrackDisplayInfo> libraryTracks = Array.Empty<TrackDisplayInfo>();
        private IReadOnlyList<MusicPlaylist>? cachedPlaylists;
        private HashSet<string>? cachedAutoPlaylistUrls;
        private IReadOnlyList<LibraryTrack>? cachedLibrary;
        private TrackResolverIndex? cachedResolverIndex;
        private Dictionary<string, string>? cachedCanonicalLibraryIds;
        private DateTimeOffset? lastPhoneSnapshotTime;
        private Control? uiDispatcher;

        public PlaylistSyncController(
            Plugin.MusicBeeApiInterface api,
            string storagePath,
            IPhonePlaylistSnapshotReader? playlistReader = null,
            IProgressivePhoneMediaPathReader? mediaReader = null,
            IPhonePlaylistWriter? phoneWriter = null,
            IPhoneConnectionProbe? phoneProbe = null,
            IAudioFileSyncTransport? audioSyncTransport = null,
            IArtworkImageResizer? artworkImageResizer = null)
        {
            this.api = api;
            this.storagePath = storagePath;
            injectedPlaylistReader = playlistReader;
            injectedMediaReader = mediaReader;
            injectedPhoneWriter = phoneWriter;
            injectedPhoneProbe = phoneProbe;
            injectedAudioSyncTransport = audioSyncTransport;
            this.artworkImageResizer = artworkImageResizer ?? new GdiArtworkImageResizer();
            libraryReader = new MusicBeeLibraryReader(api);
            manualMatchStore = new ManualTrackMatchStore(
                Path.Combine(storagePath, "manual-track-matches.json"));
            manualMatches = manualMatchStore.Load();
            directMusicBeeWriter = new MusicBeePlaylistWriter(api);
            musicBeeWriter = new DispatchedMusicBeePlaylistWriter(
                directMusicBeeWriter,
                InvokeOnMusicBeeThread,
                InvokeOnMusicBeeThread);
            settingsStore = new DesktopSettingsStore(
                Path.Combine(storagePath, "settings.json"));
            settings = settingsStore.Load(out quarantinedSettingsPath);
            syncLogDirectory = Path.Combine(storagePath, "sync-logs");
            string databasePath = string.IsNullOrWhiteSpace(settings.DatabasePath)
                ? Path.Combine(storagePath, "shmembee.db")
                : settings.DatabasePath;
            baselineStore = new AcceptedBaselineStore(databasePath);
            audioManifestStore = new AudioSyncManifestStore(databasePath);
            history = new SynchronizationHistoryStore(databasePath, exportsOnly: false);
            ConfigureTransportAndBackups();
        }

        private void ConfigureTransportAndBackups()
        {
            var transport = new AdbPhoneTransport(
                settings.AdbPath,
                settings.PlaylistFolder,
                mediaFolder: settings.PhoneMediaFolder,
                deviceSerial: settings.DeviceSerial,
                androidStorageRoot: settings.AndroidStorageRoot,
                timeout: TimeSpan.FromSeconds(settings.TimeoutSeconds));
            devicePlaylistReader = injectedPlaylistReader ?? transport;
            deviceMediaReader = injectedMediaReader ?? transport;
            phoneReader = new PhonePlaylistStateReader(
                phoneReadSnapshot,
                new M3uPlaylistParser(androidStorageRoot: settings.AndroidStorageRoot));
            string phoneBackupDirectory = string.IsNullOrWhiteSpace(settings.BackupPath)
                ? Path.Combine(storagePath, "backups")
                : settings.BackupPath;
            string androidPrefix = settings.AndroidStorageRoot.TrimEnd('/') + "/";
            phoneWriter = injectedPhoneWriter ?? new TransportPhonePlaylistWriter(
                transport,
                phoneBackupDirectory,
                new DeterministicM3uWriter(pathPrefix: androidPrefix));
            phoneProbe = injectedPhoneProbe ?? (injectedPhoneWriter == null ? transport : null);
            sidecarTransport = injectedPhoneWriter == null ? transport : (injectedPhoneWriter as ISidecarFileTransport);
            audioSyncTransport = injectedAudioSyncTransport ?? (injectedPhoneWriter == null ? transport : null);
            postSyncBackup = string.IsNullOrWhiteSpace(settings.PostSyncBackupPath)
                ? null
                : new PostSyncPlaylistBackup(
                    phoneReadSnapshot,
                    settings.PostSyncBackupPath);
            musicBeePlaylistBackup = string.IsNullOrWhiteSpace(settings.PostSyncBackupPath)
                ? null
                : new MusicBeePlaylistBackup(
                    () => InvokeOnMusicBeeThread(() => libraryReader.ReadPlaylists()),
                    settings.PostSyncBackupPath);
            liveRecipeBackup = string.IsNullOrWhiteSpace(settings.PostSyncBackupPath)
                ? null
                : new LiveRecipeBackup(settings.PostSyncBackupPath);
        }

        public IReadOnlyList<HarnessPlaylistRow> LoadedRows => loadedRows;

        public AudioSyncPlan? CurrentAudioSyncPlan => currentAudioSyncPlan;

        public bool TryGetPendingAudioSyncItem(string? pcPath, out AudioSyncItem? item)
        {
            item = null;
            if (string.IsNullOrWhiteSpace(pcPath))
            {
                return false;
            }

            return pendingAudioSyncByPcPath.TryGetValue(pcPath!, out item);
        }

        public void SetPendingAudioSyncSelection(IEnumerable<AudioSyncItem>? selectedItems)
        {
            var map = new Dictionary<string, AudioSyncItem>(StringComparer.OrdinalIgnoreCase);
            if (selectedItems != null)
            {
                foreach (AudioSyncItem item in selectedItems)
                {
                    if ((item.Action == AudioSyncActionKind.Added
                            || item.Action == AudioSyncActionKind.Updated
                            || item.Action == AudioSyncActionKind.Moved)
                        && !string.IsNullOrWhiteSpace(item.PcPath))
                    {
                        map[item.PcPath!] = item;
                    }
                }
            }

            pendingAudioSyncByPcPath = map;
        }

        public int AdoptAudioSyncBaseline()
        {
            AudioSyncPlan? plan = currentAudioSyncPlan;
            if (plan == null || plan.AdoptableBaselineEntries.Count == 0)
            {
                return 0;
            }

            int adopted = plan.AdoptableBaselineEntries.Count;
            audioManifestStore.UpsertBatch(plan.AdoptableBaselineEntries);
            RecomputeAudioSyncPlanFromSnapshot();
            return adopted;
        }

        public AudioSyncExecutionResult ApplyAudioSync(
            IReadOnlyList<AudioSyncItem> selectedItems,
            CancellationToken cancellationToken,
            IProgress<HarnessOperationProgress>? stageProgress = null)
        {
            IReadOnlyList<AudioSyncItem> approvedItems = selectedItems
                ?? throw new ArgumentNullException(nameof(selectedItems));

            AudioSyncPlan plan = currentAudioSyncPlan
                ?? throw new InvalidOperationException("Refresh the phone snapshot before syncing music.");

            if (audioSyncTransport == null)
            {
                throw new InvalidOperationException("ADB audio sync transport is unavailable in this mode.");
            }

            if (approvedItems.Count > 0 && phoneProbe != null)
            {
                ReportProgress(stageProgress, 2, "Checking ADB connection");
                phoneProbe.Probe(cancellationToken);
            }

            var coordinator = new AudioSyncCoordinator(
                audioSyncTransport,
                audioManifestStore,
                artworkImageResizer,
                externalArtworkProvider: new DispatchedExternalArtworkProvider(
                    libraryReader,
                    InvokeOnMusicBeeThread),
                openReadFile: path => LongPathFileHelper.OpenRead(path),
                statLocalFile: StatLocalAudioFile);

            var execOptions = new AudioSyncExecutionOptions(
                maxArtworkPixels: settings.EffectiveMaxEmbeddedArtworkPixels,
                pruneEmptyDirectories: true);

            IProgress<AudioSyncProgress>? innerProgress = stageProgress == null
                ? null
                : new InlineProgress<AudioSyncProgress>(update =>
                {
                    int percent = update.TotalBytes > 0
                        ? (int)Math.Min(95, Math.Max(5, (update.BytesTransferred * 90L) / update.TotalBytes + 5))
                        : (update.TotalItems > 0
                            ? (int)Math.Min(95, Math.Max(5, (update.CompletedItems * 90L) / update.TotalItems + 5))
                            : 50);
                    ReportProgress(stageProgress, percent, update.Stage);
                });

            AudioSyncExecutionResult result = coordinator.Execute(
                plan,
                approvedItems,
                execOptions,
                innerProgress,
                cancellationToken);

            ApplyAudioResultToPhoneSnapshot(result);
            RecomputeAudioSyncPlanFromSnapshot();
            ReportProgress(stageProgress, 100, "Music sync complete");
            return result;
        }

        private static (long SizeBytes, long LastWriteUtcTicks) StatLocalAudioFile(string path)
        {
            if (!LongPathFileHelper.TryStatFile(path, out long size, out long ticks))
            {
                throw new FileNotFoundException("Source audio file not found.", path);
            }

            return (size, ticks);
        }

        private void ApplyAudioResultToPhoneSnapshot(AudioSyncExecutionResult result)
        {
            if (!HasPhoneSnapshot)
            {
                return;
            }

            var upserted = new List<PhoneMediaTrack>();
            var removed = new List<string>(result.DeletedPhoneRelativePaths);
            long nowEpoch = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            var rawByPath = cachedRawLibraryTracks
                .GroupBy(t => t.Url, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

            foreach (AudioSyncItemOutcome outcome in result.Outcomes)
            {
                if (!outcome.Succeeded)
                {
                    continue;
                }

                AudioSyncItem item = outcome.Item;
                if (item.Action == AudioSyncActionKind.Moved
                    && !string.IsNullOrWhiteSpace(item.PreviousPhonePath))
                {
                    removed.Add(item.PreviousPhonePath!);
                }

                if (item.Action == AudioSyncActionKind.Added
                    || item.Action == AudioSyncActionKind.Updated
                    || item.Action == AudioSyncActionKind.Moved)
                {
                    MusicLibraryTrack? source = !string.IsNullOrWhiteSpace(item.PcPath)
                        && rawByPath.TryGetValue(item.PcPath!, out MusicLibraryTrack? found)
                        ? found
                        : null;
                    long phoneSize = outcome.TransferredBytes > 0
                        ? outcome.TransferredBytes
                        : item.PcSizeBytes;
                    upserted.Add(new PhoneMediaTrack(
                        item.TargetPhonePath,
                        artist: source?.Artist ?? item.Artist,
                        albumArtist: source?.AlbumArtist,
                        album: source?.Album ?? item.Album,
                        title: source?.Title ?? item.Title,
                        durationSeconds: source?.DurationSeconds,
                        discNumber: source?.DiscNumber,
                        trackNumber: source?.TrackNumber,
                        sizeBytes: phoneSize > 0 ? (long?)phoneSize : null,
                        modifiedEpochSeconds: nowEpoch));
                }
            }

            phoneReadSnapshot.ApplyAudioSyncChanges(upserted, removed);
        }

        public void RecomputeAudioSyncPlanFromSnapshot()
        {
            if (!HasPhoneSnapshot)
            {
                currentAudioSyncPlan = null;
                return;
            }

            currentAudioSyncPlan = BuildAudioSyncPlan(
                cachedRawLibraryTracks,
                phoneReadSnapshot.ReadMediaTracks());
            SetPendingAudioSyncSelection(
                currentAudioSyncPlan.Items.Where(item => item.DefaultIncluded));
        }

        public bool HasAudioSyncTransport => audioSyncTransport != null;

        public IReadOnlyList<string> FindPendingMusicTracksUsedByDrafts(
            IReadOnlyList<PlaylistReviewDraft> drafts)
        {
            if (drafts == null || drafts.Count == 0 || pendingAudioSyncByPcPath.Count == 0)
            {
                return Array.Empty<string>();
            }

            var currentById = loadedRows.ToDictionary(row => row.RowId, StringComparer.Ordinal);
            var blocked = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (PlaylistReviewDraft draft in drafts)
            {
                if (draft.Action == PlaylistLandingAction.None
                    || draft.IsDeletion
                    || !currentById.TryGetValue(draft.RowId, out HarnessPlaylistRow? row)
                    || row.Diff == null
                    || !NeedsPhoneChange(row, draft))
                {
                    continue;
                }

                // Only inspect tracks that will actually be written into the phone M3U file
                // and whose target phone path does not exist on the phone yet.
                if (draft.Action == PlaylistLandingAction.TakePhone && row.IsPaired)
                {
                    foreach (PlaylistOccurrence occ in row.Diff.Occurrences)
                    {
                        if (occ.PhoneEntry == null)
                        {
                            continue;
                        }

                        string? url = occ.MusicBeeEntry?.MusicBeeValue ?? occ.MusicBeeEntry?.SourceValue;
                        if (!string.IsNullOrWhiteSpace(url)
                            && pendingAudioSyncByPcPath.TryGetValue(url!, out AudioSyncItem? pendingItem)
                            && ChangesPhoneTrackPath(pendingItem))
                        {
                            blocked.Add(url!);
                        }
                    }

                    continue;
                }

                foreach (PlaylistOccurrence occ in row.Diff.Occurrences)
                {
                    if (draft.Action == PlaylistLandingAction.Custom
                        && draft.ChoiceFor(occ) == OccurrenceChoice.Exclude)
                    {
                        continue;
                    }

                    string? url = occ.MusicBeeEntry?.MusicBeeValue ?? occ.MusicBeeEntry?.SourceValue;
                    if (!string.IsNullOrWhiteSpace(url)
                        && pendingAudioSyncByPcPath.TryGetValue(url!, out AudioSyncItem? pendingItem)
                        && ChangesPhoneTrackPath(pendingItem))
                    {
                        blocked.Add(url!);
                    }
                }
            }

            return blocked.ToList();
        }

        private static bool ChangesPhoneTrackPath(AudioSyncItem item) =>
            item.Action == AudioSyncActionKind.Added
            || item.Action == AudioSyncActionKind.Moved
            || (item.Action == AudioSyncActionKind.Updated
                && !string.IsNullOrWhiteSpace(item.PreviousPhonePath)
                && !string.Equals(
                    item.PreviousPhonePath,
                    item.TargetPhonePath,
                    StringComparison.OrdinalIgnoreCase));

        private IReadOnlyDictionary<string, string> OverlayPendingAudioSyncPaths(
            IReadOnlyDictionary<string, string> resolvedMediaPaths,
            HashSet<string> observedMediaPaths)
        {
            if (audioSyncTransport == null || pendingAudioSyncByPcPath.Count == 0)
            {
                return resolvedMediaPaths;
            }

            var merged = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (KeyValuePair<string, string> pair in resolvedMediaPaths)
            {
                merged[pair.Key] = pair.Value;
            }

            foreach (KeyValuePair<string, AudioSyncItem> pending in pendingAudioSyncByPcPath)
            {
                string normalizedPhonePath = TrackPathNormalizer.NormalizePhonePath(
                    pending.Value.TargetPhonePath,
                    settings.AndroidStorageRoot);
                merged[pending.Key] = normalizedPhonePath;
                observedMediaPaths.Add(normalizedPhonePath);
            }

            return merged;
        }

        private AudioSyncPlan BuildAudioSyncPlan(
            IReadOnlyList<MusicLibraryTrack> rawLibrary,
            IReadOnlyList<PhoneMediaTrack> phoneTracks)
        {
            List<MusicLibraryTrack> supported = rawLibrary
                .Where(track => MusicNamingTemplate.IsSupportedAudioPath(track.Url))
                .ToList();
            var sourceTracks = new AudioSourceTrack[supported.Count];
            bool checkDiskStats = audioSyncTransport != null;
            if (supported.Count > 0)
            {
                Parallel.For(
                    0,
                    supported.Count,
                    index =>
                    {
                        MusicLibraryTrack track = supported[index];
                        long size;
                        long ticks;
                        if (track.FileSizeBytes.HasValue && track.LastWriteUtcTicks.HasValue)
                        {
                            size = track.FileSizeBytes.Value;
                            ticks = track.LastWriteUtcTicks.Value;
                        }
                        else if (LongPathFileHelper.TryStatFile(track.Url, out long diskSize, out long diskTicks))
                        {
                            size = diskSize;
                            ticks = diskTicks;
                        }
                        else
                        {
                            size = checkDiskStats ? -1L : 0L;
                            ticks = 0L;
                        }

                        sourceTracks[index] = new AudioSourceTrack(
                            track.Url,
                            track.Artist,
                            track.AlbumArtist,
                            track.Album,
                            track.Title,
                            track.DiscNumber,
                            track.TrackNumber,
                            track.RawTrackNumber,
                            size,
                            ticks);
                    });
            }

            var phoneRecords = new List<PhoneAudioRecord>(phoneTracks.Count);
            foreach (PhoneMediaTrack phoneTrack in phoneTracks)
            {
                phoneRecords.Add(new PhoneAudioRecord(
                    phoneTrack.Path,
                    phoneTrack.SizeBytes,
                    phoneTrack.ModifiedEpochSeconds,
                    phoneTrack.Artist,
                    phoneTrack.Album,
                    phoneTrack.Title));
            }

            IReadOnlyList<AudioSyncManifestEntry> manifest = audioManifestStore.LoadAll();
            var options = new AudioSyncPlanOptions(
                namingTemplate: settings.AudioNamingTemplate,
                phoneMediaFolder: settings.PhoneMediaFolder,
                maxArtworkPixels: settings.EffectiveMaxEmbeddedArtworkPixels,
                deleteUnlistedPhoneFiles: settings.EffectiveDeleteUnlistedPhoneAudio);
            return AudioSyncPlanner.Plan(sourceTracks, phoneRecords, manifest, options);
        }

        private sealed class DispatchedExternalArtworkProvider : IExternalTrackArtworkProvider
        {
            private readonly IExternalTrackArtworkProvider inner;
            private readonly Func<Func<byte[]?>, byte[]?> invokeOnUiThread;

            public DispatchedExternalArtworkProvider(
                IExternalTrackArtworkProvider inner,
                Func<Func<byte[]?>, byte[]?> invokeOnUiThread)
            {
                this.inner = inner;
                this.invokeOnUiThread = invokeOnUiThread;
            }

            public byte[]? TryReadExternalArtwork(string pcTrackPath) =>
                invokeOnUiThread(() => inner.TryReadExternalArtwork(pcTrackPath));
        }

        public DesktopSettings Settings => settings;

        public string? QuarantinedSettingsPath => quarantinedSettingsPath;

        public string SyncLogDirectory => syncLogDirectory;

        public DateTimeOffset? LastPhoneSnapshotTime => lastPhoneSnapshotTime;

        public bool HasPhoneSnapshot => lastPhoneSnapshotTime.HasValue;

        public IReadOnlyDictionary<string, TrackDisplayInfo> TrackMetadata => trackMetadata;

        public IReadOnlyList<TrackDisplayInfo> LibraryTracks => libraryTracks;

        public IReadOnlyList<SynchronizationHistoryListItem> ReadHistory(int limit = 100) =>
            history.List(limit);

        public LiveRecipeDocument? ReadPhoneLiveRecipes(CancellationToken cancellationToken = default)
        {
            if (sidecarTransport == null)
            {
                throw new InvalidOperationException("ADB sidecar transport is unavailable in this mode.");
            }

            byte[]? bytes = sidecarTransport.ReadSidecar(LiveRecipeDocument.SidecarFileName, cancellationToken);
            if (bytes == null || bytes.Length == 0)
            {
                return null;
            }

            return LiveRecipeJsonCodec.Decode(bytes);
        }

        public string BackupPhoneLiveRecipes(CancellationToken cancellationToken = default)
        {
            if (sidecarTransport == null)
            {
                throw new InvalidOperationException("ADB sidecar transport is unavailable in this mode.");
            }

            if (liveRecipeBackup == null)
            {
                throw new InvalidOperationException("Configure a local playlist backup folder in Settings first.");
            }

            byte[]? bytes = sidecarTransport.ReadSidecar(LiveRecipeDocument.SidecarFileName, cancellationToken);
            if (bytes == null || bytes.Length == 0)
            {
                throw new InvalidOperationException(
                    "No " + LiveRecipeDocument.SidecarFileName + " file was found in the phone playlist folder yet. "
                    + "Open shmemplay with a playlist folder configured to export your live recipes.");
            }

            // Validate before writing backup
            _ = LiveRecipeJsonCodec.Decode(bytes);
            return liveRecipeBackup.Create(bytes);
        }

        public IReadOnlyList<LiveRecipeBackupEntry> ListLiveRecipeBackups() =>
            liveRecipeBackup?.ListBackups() ?? Array.Empty<LiveRecipeBackupEntry>();

        public IReadOnlyList<AutoPlaylistTranslationResult> InspectMusicBeeAutoPlaylists()
        {
            IReadOnlyList<MusicPlaylist> playlists = InvokeOnMusicBeeThread(() => libraryReader.ReadPlaylists());
            long nowEpochMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            var results = new List<AutoPlaylistTranslationResult>();
            foreach (MusicPlaylist playlist in playlists)
            {
                if (!directMusicBeeWriter.IsAutoPlaylist(playlist.Url))
                {
                    continue;
                }

                results.Add(MusicBeeAutoPlaylistTranslator.TranslateFile(playlist.Name, playlist.Url, nowEpochMs));
            }

            return results
                .OrderByDescending(item => item.IsTranslatable)
                .ThenBy(item => item.PlaylistName, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        public string PushTranslatedAutoPlaylists(
            IReadOnlyList<LiveRecipe> selectedRecipes,
            CancellationToken cancellationToken = default)
        {
            if (selectedRecipes == null || selectedRecipes.Count == 0)
            {
                throw new ArgumentException("Select at least one translatable Auto-Playlist.", nameof(selectedRecipes));
            }

            if (sidecarTransport == null)
            {
                throw new InvalidOperationException("ADB sidecar transport is unavailable in this mode.");
            }

            byte[]? existingBytes = sidecarTransport.ReadSidecar(LiveRecipeDocument.SidecarFileName, cancellationToken);
            LiveRecipeDocument? existingDoc = null;
            string? backupPath = null;
            if (existingBytes != null && existingBytes.Length > 0)
            {
                existingDoc = LiveRecipeJsonCodec.Decode(existingBytes);
                if (liveRecipeBackup != null)
                {
                    backupPath = liveRecipeBackup.Create(existingBytes);
                }
            }

            long nowEpochMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            LiveRecipeDocument merged = LiveRecipeDocument.MergePushedRecipes(existingDoc, selectedRecipes, nowEpochMs);
            byte[] encoded = LiveRecipeJsonCodec.Encode(merged);
            WriteAndVerifySidecar(LiveRecipeDocument.SidecarFileName, encoded, cancellationToken);

            string msg = "Pushed " + selectedRecipes.Count + " live recipe"
                + (selectedRecipes.Count == 1 ? string.Empty : "s")
                + " to " + LiveRecipeDocument.SidecarFileName
                + " (" + merged.Recipes.Count + " total on phone).";
            if (!string.IsNullOrWhiteSpace(backupPath))
            {
                msg += Environment.NewLine + "Previous phone recipes backed up to: " + backupPath;
            }

            return msg;
        }

        public string RestoreLiveRecipeBackup(string backupFilePath, CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrWhiteSpace(backupFilePath) || !File.Exists(backupFilePath))
            {
                throw new FileNotFoundException("Selected live recipe backup file was not found.", backupFilePath);
            }

            if (sidecarTransport == null)
            {
                throw new InvalidOperationException("ADB sidecar transport is unavailable in this mode.");
            }

            byte[] backupBytes = File.ReadAllBytes(backupFilePath);
            LiveRecipeDocument validated = LiveRecipeJsonCodec.Decode(backupBytes);

            string? preRestoreBackup = null;
            byte[]? currentPhoneBytes = sidecarTransport.ReadSidecar(LiveRecipeDocument.SidecarFileName, cancellationToken);
            if (currentPhoneBytes != null && currentPhoneBytes.Length > 0 && liveRecipeBackup != null)
            {
                preRestoreBackup = liveRecipeBackup.Create(currentPhoneBytes);
            }

            // Mark restored payload authoritative so shmemplay replaces local recipes cleanly
            // instead of keeping broken local edits over the restored backup.
            var authoritativeDoc = new LiveRecipeDocument(
                validated.Recipes,
                DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
                authoritative: true);
            byte[] authoritativeBytes = LiveRecipeJsonCodec.Encode(authoritativeDoc);
            WriteAndVerifySidecar(LiveRecipeDocument.SidecarFileName, authoritativeBytes, cancellationToken);
            string msg = "Restored " + validated.Recipes.Count + " live recipe"
                + (validated.Recipes.Count == 1 ? string.Empty : "s") + " to phone.";
            if (!string.IsNullOrWhiteSpace(preRestoreBackup))
            {
                msg += Environment.NewLine + "Pre-restore phone recipes backed up to: " + preRestoreBackup;
            }

            return msg;
        }

        private void WriteAndVerifySidecar(
            string fileName,
            byte[] expectedBytes,
            CancellationToken cancellationToken)
        {
            if (sidecarTransport == null)
            {
                throw new InvalidOperationException("ADB sidecar transport is unavailable.");
            }

            sidecarTransport.WriteSidecar(fileName, expectedBytes, cancellationToken);
            byte[]? readback = sidecarTransport.ReadSidecar(fileName, cancellationToken);
            if (readback == null || !readback.SequenceEqual(expectedBytes))
            {
                throw new IOException(
                    "Phone readback verification failed after writing '" + fileName + "'.");
            }
        }

        private void TrySilentLiveRecipeBackup(string logPath, CancellationToken cancellationToken)
        {
            if (sidecarTransport == null || liveRecipeBackup == null)
            {
                return;
            }

            try
            {
                byte[]? bytes = sidecarTransport.ReadSidecar(LiveRecipeDocument.SidecarFileName, cancellationToken);
                if (bytes != null && bytes.Length > 0)
                {
                    _ = LiveRecipeJsonCodec.Decode(bytes);
                    string savedPath = liveRecipeBackup.Create(bytes);
                    AppendSyncLog(logPath, "Backup", "Phone live recipes: " + savedPath);
                }
            }
            catch (Exception)
            {
                // Non-fatal: live recipe sidecar is optional and must never block M3U playlist sync.
            }
        }

        public IReadOnlyDictionary<string, string> GetManualMatches() => manualMatches;

        public bool RemoveManualMatch(string phonePath)
        {
            bool removed = manualMatchStore.Remove(phonePath);
            if (removed)
            {
                manualMatches = manualMatchStore.Load();
            }

            return removed;
        }

        public void MatchPhonePathToLibraryTrack(string phonePath, string musicBeeUrl)
        {
            if (string.IsNullOrWhiteSpace(phonePath))
            {
                throw new ArgumentException("A phone track path is required.", nameof(phonePath));
            }

            if (string.IsNullOrWhiteSpace(musicBeeUrl))
            {
                throw new ArgumentException("A MusicBee track URL is required.", nameof(musicBeeUrl));
            }

            manualMatchStore.Save(phonePath, musicBeeUrl);
            manualMatches = manualMatchStore.Load();
        }

        public bool IsPlaylistIgnored(string rowId) =>
            settings.IgnoredPlaylistIds.Any(id =>
                string.Equals(id, rowId, StringComparison.Ordinal));

        public void SetPlaylistIgnored(string rowId, bool ignored)
        {
            if (string.IsNullOrWhiteSpace(rowId))
            {
                return;
            }

            UpdateSettings(current =>
            {
                current.IgnoredPlaylistIds.RemoveAll(id =>
                    string.Equals(id, rowId, StringComparison.Ordinal));
                if (ignored)
                {
                    current.IgnoredPlaylistIds.Add(rowId);
                }
            });
        }

        public void SaveExplicitPairing(
            string musicBeePlaylistId,
            string musicBeePlaylistName,
            string phonePlaylistId,
            string phoneBackingName)
        {
            UpdateSettings(current =>
            {
                current.PlaylistAssociations.RemoveAll(item =>
                    string.Equals(item.MusicBeePlaylistId, musicBeePlaylistId, StringComparison.Ordinal)
                    || string.Equals(item.PlaylistId, musicBeePlaylistId, StringComparison.Ordinal)
                    || string.Equals(item.PhoneBackingName, phoneBackingName, StringComparison.OrdinalIgnoreCase));
                current.PlaylistAssociations.Add(
                    PlaylistAssociation.FromExplicitCorrection(
                        musicBeePlaylistId,
                        musicBeePlaylistName,
                        phonePlaylistId,
                        phoneBackingName));
            });
        }

        public bool RemoveExplicitPairing(string musicBeePlaylistId)
        {
            int removed = 0;
            UpdateSettings(current =>
            {
                removed = current.PlaylistAssociations.RemoveAll(item =>
                    string.Equals(item.MusicBeePlaylistId, musicBeePlaylistId, StringComparison.Ordinal)
                    || string.Equals(item.PlaylistId, musicBeePlaylistId, StringComparison.Ordinal));
            });
            return removed > 0;
        }

        public void UpdateSettings(Action<DesktopSettings> update)
        {
            Action<DesktopSettings> action = update ?? throw new ArgumentNullException(nameof(update));
            action(settings);
            settings = settingsStore.Save(settings);
            ConfigureTransportAndBackups();
        }

        public void SaveLayoutSettings(
            int windowWidth,
            int windowHeight,
            int splitterDistance,
            bool showFilePaths)
        {
            settings.WindowWidth = windowWidth;
            settings.WindowHeight = windowHeight;
            settings.SplitterDistance = splitterDistance;
            settings.ShowFilePaths = showFilePaths;
            settings = settingsStore.Save(settings);
        }

        public string TestAdbConnection(CancellationToken cancellationToken = default)
        {
            if (phoneProbe == null)
            {
                return "Custom transport active (ADB probe unavailable).";
            }

            phoneProbe.Probe(cancellationToken);
            string serialText = string.IsNullOrWhiteSpace(settings.DeviceSerial)
                ? settings.DeviceName
                : settings.DeviceName + " (" + settings.DeviceSerial + ")";
            return "Connected to " + serialText + " over ADB.";
        }

        public bool PlayTrackInMusicBee(string musicBeeUrl)
        {
            if (string.IsNullOrWhiteSpace(musicBeeUrl) || api.NowPlayingList_PlayNow == null)
            {
                return false;
            }

            return InvokeOnMusicBeeThread(() => api.NowPlayingList_PlayNow(musicBeeUrl));
        }

        public void AttachUiDispatcher(Control dispatcher)
        {
            uiDispatcher = dispatcher
                ?? throw new ArgumentNullException(nameof(dispatcher));
        }

        public void MatchTracksManually(
            string rowId,
            string musicBeeOccurrenceKey,
            string phoneOccurrenceKey)
        {
            HarnessPlaylistRow row = loadedRows.Single(item => item.RowId == rowId);
            PlaylistOccurrence musicBee = row.Diff!.Occurrences.Single(
                item => item.Key == musicBeeOccurrenceKey);
            PlaylistOccurrence phone = row.Diff.Occurrences.Single(
                item => item.Key == phoneOccurrenceKey);
            if (musicBee.Membership != OccurrenceMembership.MusicBeeOnly
                || phone.Membership != OccurrenceMembership.PhoneOnly)
            {
                throw new InvalidOperationException(
                    "Select one MusicBee-only row and one phone-only row.");
            }

            string url = musicBee.MusicBeeEntry!.MusicBeeValue
                ?? musicBee.MusicBeeEntry.SourceValue;
            manualMatchStore.Save(phone.PhoneEntry!.SourceValue, url);
            manualMatches = manualMatchStore.Load();
        }

        public IReadOnlyList<HarnessPlaylistRow> RefreshPlaylistRows(
            IProgress<HarnessOperationProgress>? progress = null,
            bool reloadPhoneSnapshot = true,
            bool reloadMusicBeeLibrary = true,
            CancellationToken cancellationToken = default)
        {
            loadedRows = Array.Empty<HarnessPlaylistRow>();
            if (reloadPhoneSnapshot)
            {
                phoneReadSnapshot.Invalidate();
            }

            cancellationToken.ThrowIfCancellationRequested();
            ReportProgress(progress, 0, "Starting");
            var traversalProgress = new InlineProgress<PhoneMediaTraversalProgress>(update =>
                ReportProgress(
                    progress,
                    25,
                    "Scanning phone media over ADB — "
                        + update.MediaFilesFound.ToString("N0", CultureInfo.CurrentCulture)
                        + " files found"));

            // Overlap phone ADB scan with local MusicBee library reads so both finish together.
            CancellationTokenSource? captureCts = reloadPhoneSnapshot
                ? CancellationTokenSource.CreateLinkedTokenSource(cancellationToken)
                : null;
            Task? phoneCaptureTask = captureCts != null
                ? Task.Run(
                    () => phoneReadSnapshot.Capture(
                        devicePlaylistReader,
                        deviceMediaReader,
                        captureCts.Token,
                        traversalProgress),
                    captureCts.Token)
                : null;

            IReadOnlyList<MusicPlaylist> playlists;
            IReadOnlyList<LibraryTrack> library;
            HashSet<string> autoPlaylistUrls;
            TrackResolverIndex resolverIndex;
            Dictionary<string, string> canonicalLibraryIds;
            try
            {
                bool reuseCachedMusicBee = !reloadMusicBeeLibrary
                    && !reloadPhoneSnapshot
                    && cachedPlaylists != null
                    && cachedAutoPlaylistUrls != null
                    && cachedLibrary != null
                    && cachedResolverIndex != null
                    && cachedCanonicalLibraryIds != null;
                if (reuseCachedMusicBee)
                {
                    playlists = cachedPlaylists!;
                    autoPlaylistUrls = cachedAutoPlaylistUrls!;
                    library = cachedLibrary!;
                    resolverIndex = cachedResolverIndex!;
                    canonicalLibraryIds = cachedCanonicalLibraryIds!;
                    ReportProgress(progress, 25, "Using cached MusicBee library");
                }
                else
                {
                    playlists = InvokeOnMusicBeeThread(
                        () => libraryReader.ReadPlaylists());
                    autoPlaylistUrls = InvokeOnMusicBeeThread(() =>
                        new HashSet<string>(
                            playlists
                                .Where(item => directMusicBeeWriter.IsAutoPlaylist(item.Url))
                                .Select(item => item.Url),
                            StringComparer.OrdinalIgnoreCase));
                    ReportProgress(progress, 10, "MusicBee playlists read");
                    IReadOnlyList<MusicLibraryTrack> rawLibrary =
                        InvokeOnMusicBeeThread(() => libraryReader.ReadLibrary());
                    library = ToResolutionLibrary(rawLibrary);
                    ReportProgress(progress, 25, "MusicBee library read");
                    library = AddMissingPlaylistTracks(
                        library,
                        playlists.SelectMany(item => item.TrackUrls),
                        out IReadOnlyList<MusicLibraryTrack> addedPlaylistTracks);
                    cachedRawLibraryTracks = addedPlaylistTracks.Count == 0
                        ? rawLibrary
                        : rawLibrary.Concat(addedPlaylistTracks).ToList();
                    resolverIndex = new TrackResolver().CreateIndex(library);
                    canonicalLibraryIds = new Dictionary<string, string>(
                        StringComparer.OrdinalIgnoreCase);
                    var metadataByUrl = new Dictionary<string, TrackDisplayInfo>(
                        StringComparer.OrdinalIgnoreCase);
                    var metadataList = new List<TrackDisplayInfo>(library.Count);
                    foreach (LibraryTrack track in library)
                    {
                        if (!canonicalLibraryIds.ContainsKey(track.Url))
                        {
                            canonicalLibraryIds[track.Url] = track.Id;
                        }

                        if (!metadataByUrl.ContainsKey(track.Url))
                        {
                            var info = new TrackDisplayInfo(
                                track.Url,
                                track.Title,
                                track.Artist,
                                track.Album,
                                track.TrackNumber,
                                track.DurationSeconds);
                            metadataByUrl[track.Url] = info;
                            metadataList.Add(info);
                        }
                    }

                    trackMetadata = metadataByUrl;
                    libraryTracks = metadataList;
                    cachedPlaylists = playlists;
                    cachedAutoPlaylistUrls = autoPlaylistUrls;
                    cachedLibrary = library;
                    cachedResolverIndex = resolverIndex;
                    cachedCanonicalLibraryIds = canonicalLibraryIds;
                }
            }
            catch
            {
                if (captureCts != null)
                {
                    try
                    {
                        captureCts.Cancel();
                    }
                    catch (ObjectDisposedException)
                    {
                    }
                }

                if (phoneCaptureTask != null)
                {
                    try
                    {
                        phoneCaptureTask.Wait(2000, CancellationToken.None);
                    }
                    catch (AggregateException)
                    {
                    }
                }

                captureCts?.Dispose();
                throw;
            }

            try
            {
                if (phoneCaptureTask != null)
                {
                    phoneCaptureTask.GetAwaiter().GetResult();
                    lastPhoneSnapshotTime = DateTimeOffset.Now;
                }
            }
            finally
            {
                captureCts?.Dispose();
            }

            if (reloadPhoneSnapshot || reloadMusicBeeLibrary || currentAudioSyncPlan == null)
            {
                currentAudioSyncPlan = BuildAudioSyncPlan(
                    cachedRawLibraryTracks,
                    phoneReadSnapshot.ReadMediaTracks());
                SetPendingAudioSyncSelection(
                    currentAudioSyncPlan.Items.Where(item => item.DefaultIncluded));
            }

            IReadOnlyDictionary<string, string> resolvedMediaPaths =
                PhoneTrackResolutionService.ResolvePhoneMediaPaths(
                    phoneReadSnapshot,
                    resolverIndex,
                    settings.PhoneMediaFolder,
                    manualMatches,
                    playlists.SelectMany(item => item.TrackUrls),
                    cancellationToken,
                    traversalProgress,
                    out HashSet<string> observedMediaPaths,
                    out IReadOnlyDictionary<string, PhoneMediaTrack> observedMediaTracks,
                    androidStorageRoot: settings.AndroidStorageRoot);
            IReadOnlyDictionary<string, string> mediaPaths =
                OverlayPendingAudioSyncPaths(resolvedMediaPaths, observedMediaPaths);
            cancellationToken.ThrowIfCancellationRequested();
            ReportProgress(progress, 45, "Phone media paths resolved");
            IReadOnlyList<PhonePlaylistContent> phoneSnapshot =
                phoneReadSnapshot.ReadPlaylistSnapshot();
            ReportProgress(progress, 65, "Phone playlists read");
            var service = new PlaylistCatalogService(
                new SnapshotMusicLibraryReader(playlists),
                new SnapshotPhonePlaylistCatalogReader(phoneSnapshot));
            IReadOnlyList<PlaylistPairingCorrection> corrections = settings
                .PlaylistAssociations
                .Where(item => item.IsExplicitCorrection)
                .Select(item => item.ToPairingCorrection())
                .ToList();
            IReadOnlyList<PlaylistCatalogRow> catalogRows = service
                .Build(corrections)
                .Rows;
            var phoneStates = new Dictionary<string, PlaylistState>(
                StringComparer.OrdinalIgnoreCase);
            var phoneParseErrors = new Dictionary<string, string>(
                StringComparer.OrdinalIgnoreCase);
            foreach (PhonePlaylistContent playlist in phoneSnapshot)
            {
                try
                {
                    phoneStates[playlist.BackingName] = phoneReader.Parse(
                        playlist.BackingName,
                        playlist.Content);
                }
                catch (Exception exception) when (
                    exception is System.Text.DecoderFallbackException
                    || exception is InvalidDataException
                    || exception is IOException
                    || exception is FormatException
                    || exception is ArgumentException)
                {
                    phoneParseErrors[playlist.BackingName] =
                        "Could not parse phone playlist '" + playlist.BackingName + "': " + exception.Message;
                }
            }

            if (reloadPhoneSnapshot && history.HasPendingExports())
            {
                foreach (PlaylistCatalogRow catalog in catalogRows)
                {
                    if (catalog.MusicBeePlaylist != null
                        && catalog.PhonePlaylist != null
                        && phoneStates.TryGetValue(
                            catalog.PhonePlaylist.BackingName,
                            out PlaylistState? phoneState))
                    {
                        history.ConfirmExport(
                            catalog.MusicBeePlaylist.Url,
                            catalog.PhonePlaylist.BackingName,
                            catalog.RowId,
                            StateFromPlaylist(catalog.MusicBeePlaylist),
                            phoneState);
                    }
                }
            }

            IReadOnlyDictionary<string, AcceptedBaseline> baselines = baselineStore.LoadAll();
            IReadOnlyDictionary<string, string> uniqueMediaPathLookup =
                PhoneTrackResolutionService.BuildUniqueMediaPathLookup(
                    mediaPaths,
                    settings.AndroidStorageRoot);

            var rows = new HarnessPlaylistRow[catalogRows.Count];
            int completedRows = 0;
            var compareOptions = new ParallelOptions
            {
                CancellationToken = cancellationToken
            };
            Parallel.For(
                0,
                catalogRows.Count,
                compareOptions,
                index =>
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    PlaylistCatalogRow catalog = catalogRows[index];
                    rows[index] = BuildHarnessPlaylistRow(
                        catalog,
                        resolverIndex,
                        mediaPaths,
                        uniqueMediaPathLookup,
                        phoneStates,
                        phoneParseErrors,
                        observedMediaPaths,
                        observedMediaTracks,
                        canonicalLibraryIds,
                        autoPlaylistUrls,
                        baselines);
                    int done = Interlocked.Increment(ref completedRows);
                    ReportProgress(
                        progress,
                        65 + (done * 35 / Math.Max(1, catalogRows.Count)),
                        "Comparing playlists "
                            + done
                            + " of "
                            + catalogRows.Count);
                });

            ReportProgress(progress, 100, "Playlist comparison complete");
            List<HarnessPlaylistRow> resultRows = rows.ToList();
            loadedRows = resultRows;
            return resultRows;
        }

        public HarnessBatchApplyResult ApplyAll(
            IReadOnlyList<PlaylistReviewDraft> drafts,
            CancellationToken cancellationToken,
            IProgress<int>? progress = null,
            IProgress<HarnessOperationProgress>? stageProgress = null)
        {
            var elapsed = Stopwatch.StartNew();
            var succeeded = new List<string>();
            var errors = new List<string>();
            var warnings = new List<string>();
            var items = new List<HarnessPlaylistApplyItem>();
            int attempted = 0;
            int rolledBack = 0;
            bool cancelled = false;
            progress?.Report(0);
            ReportProgress(stageProgress, 0, "Checking reviewed snapshot");
            var currentRows = loadedRows.ToDictionary(row => row.RowId, StringComparer.Ordinal);
            var selectedRows = new HashSet<string>(StringComparer.Ordinal);
            var outputNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var musicBeeImportNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (PlaylistReviewDraft draft in drafts)
            {
                if (draft.Action == PlaylistLandingAction.None
                    || !draft.IsConfirmed
                    || draft.IsStale
                    || !currentRows.TryGetValue(draft.RowId, out HarnessPlaylistRow? row)
                    || row.Diff == null
                    || (!row.IsPaired && draft.Action == PlaylistLandingAction.Custom)
                    || row.MusicBeeChecksum != draft.MusicBeeChecksum
                    || row.PhoneChecksum != draft.PhoneChecksum)
                {
                    errors.Add(draft.RowId + ": Load and review this playlist before applying.");
                    continue;
                }

                bool importsToMusicBee = !row.IsPaired
                    && row.MusicBeePlaylistId == null
                    && draft.Action == PlaylistLandingAction.TakePhone;
                if (!selectedRows.Add(draft.RowId)
                    || (NeedsPhoneChange(row, draft)
                        && !outputNames.Add(row.PhoneBackingName!))
                    || (importsToMusicBee
                        && !musicBeeImportNames.Add(row.PhoneName ?? row.DisplayName)))
                {
                    errors.Add(row.DisplayName + ": Duplicate playlist or target filename in this batch.");
                }
            }

            if (errors.Count > 0 || drafts.Count == 0)
            {
                return new HarnessBatchApplyResult(
                    0,
                    errors.Count,
                    "No changes were made." + Environment.NewLine + string.Join(Environment.NewLine, errors),
                    succeeded,
                    notStartedCount: drafts.Count);
            }

            cancellationToken.ThrowIfCancellationRequested();
            string logPath = CreateSyncLogPath();
            AppendSyncLog(logPath, "Apply", "Syncing " + drafts.Count + " reviewed playlist(s) directly to MusicBee and phone via ADB.");

            bool anyPhoneChange = drafts.Any(draft => NeedsPhoneChange(currentRows[draft.RowId], draft));
            if (anyPhoneChange && phoneProbe != null)
            {
                ReportProgress(stageProgress, 2, "Checking phone ADB connection");
                try
                {
                    phoneProbe.Probe(cancellationToken);
                }
                catch (Exception exception) when (!(exception is OperationCanceledException))
                {
                    string details = "No changes were made because the phone could not be reached over ADB: "
                        + exception.Message;
                    AppendSyncLog(logPath, "Preflight", details);
                    return new HarnessBatchApplyResult(
                        0,
                        1,
                        details + Environment.NewLine + "Sync log: " + logPath,
                        succeeded,
                        notStartedCount: drafts.Count);
                }
            }

            ReportProgress(stageProgress, 5, "Backing up MusicBee and phone playlists locally");
            // Both local backups must succeed before any mutation, even in a partial batch.
            string musicBeeBackup;
            string? phoneBackup = null;
            try
            {
                musicBeeBackup = musicBeePlaylistBackup?.Create()
                    ?? throw new InvalidOperationException(
                        "Configure a local playlist backup folder before applying.");
                if (postSyncBackup != null)
                {
                    phoneBackup = postSyncBackup.Create();
                }
            }
            catch (Exception exception)
            {
                string details = "No changes were made because the local pre-sync backup failed: "
                    + exception.Message;
                AppendSyncLog(logPath, "Result", details);
                return new HarnessBatchApplyResult(
                    0,
                    1,
                    details + Environment.NewLine + "Sync log: " + logPath,
                    succeeded,
                    notStartedCount: drafts.Count);
            }

            AppendSyncLog(logPath, "Backup", "Original MusicBee playlists: " + musicBeeBackup);
            if (phoneBackup != null)
            {
                AppendSyncLog(logPath, "Backup", "Original phone playlists: " + phoneBackup);
            }

            // Optionally back up shmemplay-recipes.json into its own dedicated sibling folder
            // (Backups\Live Recipe Backups) without altering the MusicBee or Mobile M3U backups.
            if (anyPhoneChange)
            {
                TrySilentLiveRecipeBackup(logPath, cancellationToken);
            }

            bool syncedAnyPhoneChange = false;
            string? changedPlaylistsDirectory = null;
            var snapshotWriter = new DeterministicM3uWriter(
                pathPrefix: settings.AndroidStorageRoot.TrimEnd('/') + "/");
            foreach (PlaylistReviewDraft draft in drafts)
            {
                if (cancellationToken.IsCancellationRequested)
                {
                    cancelled = true;
                    break;
                }

                HarnessPlaylistRow row = currentRows[draft.RowId];
                var playlistElapsed = Stopwatch.StartNew();
                bool startedRow = false;
                ReportProgress(
                    stageProgress,
                    10 + (attempted * 85 / Math.Max(1, drafts.Count)),
                    "Syncing " + row.DisplayName);
                AppendSyncLog(logPath, "Playlist", "Starting " + row.DisplayName);
                try
                {
                    startedRow = true;
                    SynchronizationApplyStatus status;
                    string details;
                    PlaylistState? musicBeeResult;
                    PlaylistState? phoneResult;
                    string? createdMusicBeeUrl = null;
                    if (row.IsPaired)
                    {
                        bool isAutoTakeMusicBee = draft.Action == PlaylistLandingAction.TakeMusicBee
                            && InvokeOnMusicBeeThread(() =>
                                directMusicBeeWriter.IsAutoPlaylist(row.PairContext!.MusicBeePlaylistId));
                        PlaylistDetailDiff detail = LoadPlaylistDetail(
                            row.PairContext!,
                            isAutoTakeMusicBee);
                        var reviewed = new ReviewedPlaylistDraft(
                            row.PairContext!.Pair,
                            draft.MusicBeeChecksum,
                            draft.PhoneChecksum,
                            draft.OrderSide,
                            draft.Action == PlaylistLandingAction.TakeMusicBee
                                ? PlaylistSide.MusicBee
                                : draft.Action == PlaylistLandingAction.TakePhone
                                    ? PlaylistSide.Phone
                                    : (PlaylistSide?)null,
                            draft.DecisionsFor(row.Diff!.Occurrences));
                        SynchronizationApplyResult result = ApplyReviewedResult(
                            detail,
                            reviewed,
                            isAutoTakeMusicBee,
                            cancellationToken);
                        status = result.Status;
                        details = result.Details;
                        musicBeeResult = result.MusicBeeState;
                        phoneResult = result.PhoneState;
                    }
                    else
                    {
                        SynchronizationLifecycleResult result = ApplyOneSided(
                            row,
                            draft,
                            cancellationToken);
                        status = result.Status;
                        details = result.Details;
                        musicBeeResult = result.MusicBeeState;
                        phoneResult = result.PhoneState;
                        createdMusicBeeUrl = result.CreatedMusicBeePlaylistUrl;
                    }

                    if (status != SynchronizationApplyStatus.Succeeded
                        && status != SynchronizationApplyStatus.CommitPending)
                    {
                        if (status == SynchronizationApplyStatus.Cancelled)
                        {
                            cancelled = true;
                            AppendSyncLog(logPath, "Cancelled", row.DisplayName + ": " + details);
                            if (details.Contains("Rollback error:"))
                            {
                                errors.Add(row.DisplayName + ": " + details);
                                items.Add(new HarnessPlaylistApplyItem(
                                    row.DisplayName,
                                    "ROLLBACK ERROR",
                                    succeeded: false,
                                    hasWarning: true,
                                    playlistElapsed.Elapsed,
                                    details));
                                MarkApplied(row, null, null, "ATTENTION — RESTORE FROM LOCAL BACKUP");
                            }
                            else
                            {
                                rolledBack++;
                                items.Add(new HarnessPlaylistApplyItem(
                                    row.DisplayName,
                                    "CANCELLED (ROLLED BACK)",
                                    succeeded: false,
                                    hasWarning: true,
                                    playlistElapsed.Elapsed,
                                    details));
                            }

                            break;
                        }

                        throw new InvalidOperationException(details);
                    }

                    bool phoneDeleted = !row.IsPaired
                        && row.MusicBeePlaylistId == null
                        && draft.Action == PlaylistLandingAction.TakeMusicBee;
                    bool musicBeeDeleted = !row.IsPaired
                        && row.MusicBeePlaylistId != null
                        && draft.Action == PlaylistLandingAction.TakePhone;
                    bool touchedPhone = NeedsPhoneChange(row, draft);
                    bool phoneBytesChanged = phoneDeleted;
                    if (touchedPhone)
                    {
                        if (row.PhoneBackingName != null)
                        {
                            byte[]? syncedBytes = phoneDeleted
                                ? null
                                : snapshotWriter.Write(
                                    phoneResult?.Entries ?? Array.Empty<string>());
                            byte[]? previousBytes = phoneReadSnapshot.Read(row.PhoneBackingName);
                            phoneBytesChanged = phoneDeleted
                                || previousBytes == null
                                || syncedBytes == null
                                || !ByteSequenceEquals(previousBytes, syncedBytes);
                            if (phoneBytesChanged)
                            {
                                syncedAnyPhoneChange = true;
                                phoneReadSnapshot.UpdatePlaylist(
                                    row.PhoneBackingName,
                                    syncedBytes);
                                if (syncedBytes != null
                                    && !string.IsNullOrWhiteSpace(settings.GeneratedPlaylistPath))
                                {
                                    changedPlaylistsDirectory = WriteChangedMobilePlaylistCopy(
                                        changedPlaylistsDirectory,
                                        row.PhoneBackingName,
                                        syncedBytes,
                                        logPath);
                                }
                            }
                        }
                        else
                        {
                            syncedAnyPhoneChange = true;
                            phoneBytesChanged = true;
                        }
                    }

                    succeeded.Add(row.RowId);
                    string appliedStatus = phoneDeleted
                        ? "DELETED FROM PHONE"
                        : musicBeeDeleted
                            ? "DELETED FROM MUSICBEE"
                            : phoneBytesChanged
                                ? "SYNCED TO PHONE"
                                : row.IsPaired
                                    ? "SYNCED TO MUSICBEE"
                                    : "IMPORTED TO MUSICBEE";
                    // Completed rows cannot be applied a second time against the old snapshot.
                    MarkApplied(
                        row,
                        musicBeeResult,
                        phoneResult,
                        appliedStatus,
                        createdMusicBeeUrl,
                        musicBeeDeleted,
                        phoneDeleted);
                    bool itemHasWarning = status == SynchronizationApplyStatus.CommitPending
                        || details.StartsWith("WARNING:", StringComparison.Ordinal);
                    if (itemHasWarning)
                    {
                        warnings.Add(row.DisplayName + ": " + details);
                    }

                    items.Add(new HarnessPlaylistApplyItem(
                        row.DisplayName,
                        appliedStatus,
                        succeeded: true,
                        hasWarning: itemHasWarning,
                        playlistElapsed.Elapsed,
                        details));

                    AppendSyncLog(
                        logPath,
                        "Playlist",
                        row.DisplayName
                            + " succeeded in "
                            + playlistElapsed.Elapsed.TotalSeconds.ToString("F2", CultureInfo.InvariantCulture)
                            + " seconds. "
                            + details);
                }
                catch (OperationCanceledException)
                {
                    startedRow = false;
                    cancelled = true;
                    break;
                }
                catch (Exception exception)
                {
                    errors.Add(row.DisplayName + ": " + exception.Message);
                    items.Add(new HarnessPlaylistApplyItem(
                        row.DisplayName,
                        "FAILED",
                        succeeded: false,
                        hasWarning: false,
                        playlistElapsed.Elapsed,
                        exception.Message));
                    AppendSyncLog(logPath, "Error", row.DisplayName + ": " + exception);
                    if (exception.Message.Contains("Rollback error:"))
                    {
                        MarkApplied(row, null, null, "ATTENTION — RESTORE FROM LOCAL BACKUP");
                        break;
                    }
                }
                finally
                {
                    if (startedRow)
                    {
                        attempted++;
                    }

                    progress?.Report(attempted * 100 / Math.Max(1, drafts.Count));
                }
            }

            int notStarted = Math.Max(0, drafts.Count - attempted);
            string summary = succeeded.Count + " playlist change(s) synced; "
                + notStarted + " not started."
                + (cancelled ? " Cancelled." : string.Empty)
                + Environment.NewLine + "MusicBee backup: " + musicBeeBackup;
            if (phoneBackup != null)
            {
                summary += Environment.NewLine + "Phone backup: " + phoneBackup;
            }

            if (changedPlaylistsDirectory != null)
            {
                summary += Environment.NewLine + "Changed mobile playlists: " + changedPlaylistsDirectory;
            }

            if (syncedAnyPhoneChange)
            {
                summary += Environment.NewLine
                    + "Phone playlists were updated directly over ADB. Refresh playlists in shmemplay (or reopen it) to pick up changes.";
            }

            if (errors.Count > 0)
            {
                summary += Environment.NewLine + "Errors:" + Environment.NewLine
                    + string.Join(Environment.NewLine, errors);
            }

            if (warnings.Count > 0)
            {
                summary += Environment.NewLine + "Warnings:" + Environment.NewLine
                    + string.Join(Environment.NewLine, warnings);
            }

            summary += Environment.NewLine + "Sync log: " + logPath;
            AppendSyncLog(
                logPath,
                "Result",
                summary + Environment.NewLine
                    + "Elapsed seconds: "
                    + elapsed.Elapsed.TotalSeconds.ToString("F2", CultureInfo.InvariantCulture));
            ReportProgress(stageProgress, 100, "Playlist sync complete");
            return new HarnessBatchApplyResult(
                succeeded.Count,
                errors.Count,
                summary,
                succeeded,
                cancelled,
                rolledBack,
                notStarted,
                items,
                musicBeeBackup,
                phoneBackup,
                logPath,
                elapsed.Elapsed,
                syncedAnyPhoneChange);
        }

        private PlaylistDetailDiff LoadPlaylistDetail(
            PlaylistPairContext context,
            bool useReviewedMusicBeeSnapshot = false)
        {
            HarnessPlaylistRow row = loadedRows.SingleOrDefault(item =>
                item.RowId == context.PairId && item.Diff != null)
                ?? throw new InvalidOperationException(
                    "Load or refresh this playlist before reviewing it.");
            PlaylistState musicBeeState;
            if (useReviewedMusicBeeSnapshot)
            {
                List<string> reviewedUrls = OrderOccurrences(row.Diff!, PlaylistSide.MusicBee)
                    .Select(item => item.MusicBeeEntry?.MusicBeeValue ?? item.MusicBeeEntry?.SourceValue ?? string.Empty)
                    .Where(url => !string.IsNullOrWhiteSpace(url))
                    .ToList();
                musicBeeState = new PlaylistState(
                    exists: true,
                    row.MusicBeeChecksum,
                    reviewedUrls);
            }
            else
            {
                musicBeeState = musicBeeWriter.Read(context.MusicBeePlaylistId);
            }

            return new PlaylistDetailDiff(
                context,
                row.DisplayName,
                musicBeeState,
                phoneReader.Read(context.PhoneBackingName),
                row.Diff!);
        }

        private ReviewedPlanResult FinalizeReviewedResult(
            PlaylistDetailDiff detail,
            ReviewedPlaylistDraft draft,
            bool useReviewedMusicBeeSnapshot)
        {
            PlaylistState currentMusicBee = useReviewedMusicBeeSnapshot
                ? detail.MusicBeeState
                : musicBeeWriter.Read(detail.Context.MusicBeePlaylistId);
            return ReviewedPlaylistPlanningService.Finalize(
                detail.Diff,
                draft,
                detail.Context.Pair,
                currentMusicBee.Checksum,
                detail.PhoneState.Checksum);
        }

        private SynchronizationApplyResult ApplyReviewedResult(
            PlaylistDetailDiff detail,
            ReviewedPlaylistDraft draft,
            bool isAutoTakeMusicBee,
            CancellationToken cancellationToken)
        {
            ReviewedPlanResult finalized = FinalizeReviewedResult(
                detail,
                draft,
                isAutoTakeMusicBee);
            if (!finalized.IsReady || finalized.Plan == null)
            {
                return SynchronizationApplyResult.Failed(
                    finalized.Freshness == ReviewedDraftFreshness.StaleChecksums
                        ? "Inputs changed before apply. Refresh and review again."
                        : string.Join(" ", finalized.BlockedReasons));
            }

            if (finalized.Plan.PhoneEntries.Any(string.IsNullOrWhiteSpace))
            {
                return SynchronizationApplyResult.Failed(
                    "At least one selected track has no proven phone path.");
            }

            var plan = new SynchronizationPlan(
                Guid.NewGuid(),
                detail.Context.PairId,
                detail.PlaylistName,
                detail.Context.MusicBeePlaylistId,
                detail.Context.PhoneBackingName,
                expectedPhoneExists: true,
                finalized.Plan.ExpectedMusicBeeChecksum,
                finalized.Plan.ExpectedPhoneChecksum,
                finalized.Plan.MusicBeeEntries.Zip(
                    finalized.Plan.PhoneEntries,
                    (musicBeeUrl, phonePath) => new SynchronizationTrack(
                        musicBeeUrl,
                        musicBeeUrl,
                        phonePath)));
            IMusicBeePlaylistWriter effectiveMusicBee = isAutoTakeMusicBee
                ? (IMusicBeePlaylistWriter)new ReadOnlySnapshotMusicBeeWriter(detail.MusicBeeState)
                : musicBeeWriter;
            return new SynchronizationCoordinator(
                effectiveMusicBee,
                phoneWriter,
                history,
                androidStorageRoot: settings.AndroidStorageRoot).Apply(plan, cancellationToken);
        }

        private SynchronizationLifecycleResult ApplyOneSided(
            HarnessPlaylistRow row,
            PlaylistReviewDraft draft,
            CancellationToken cancellationToken)
        {
            if (row.MusicBeePlaylistId != null)
            {
                if (draft.Action == PlaylistLandingAction.TakePhone)
                {
                    SynchronizationLifecycleResult deletedMb = Coordinator().DeleteMusicBee(
                        row.MusicBeePlaylistId,
                        row.MusicBeeName ?? row.DisplayName,
                        draft.MusicBeeChecksum,
                        cancellationToken,
                        playlistId: row.RowId);
                    if (deletedMb.Status == SynchronizationApplyStatus.Succeeded)
                    {
                        TryDeleteBaseline(row.RowId, row.MusicBeePlaylistId);
                    }

                    return deletedMb;
                }

                bool isAutoPlaylist = InvokeOnMusicBeeThread(() =>
                    directMusicBeeWriter.IsAutoPlaylist(row.MusicBeePlaylistId));
                PlaylistState currentMusicBee = musicBeeWriter.Read(row.MusicBeePlaylistId);
                if (!currentMusicBee.Exists
                    || (!isAutoPlaylist
                        && !string.Equals(
                            currentMusicBee.Checksum,
                            draft.MusicBeeChecksum,
                            StringComparison.Ordinal)))
                {
                    return SynchronizationLifecycleResult.Stale(
                        "The MusicBee playlist changed after review. Refresh before syncing.");
                }

                IReadOnlyList<PlaylistOccurrence> ordered =
                    OrderOccurrences(row.Diff!, PlaylistSide.MusicBee);
                List<PlaylistSideEntry> available = ordered
                    .Where(item => item.MusicBeeEntry?.ValueFor(PlaylistSide.Phone) != null)
                    .Select(item => item.MusicBeeEntry!)
                    .ToList();
                List<PlaylistOccurrence> skipped = ordered
                    .Where(item => item.MusicBeeEntry?.ValueFor(PlaylistSide.Phone) == null)
                    .ToList();
                if (available.Count == 0)
                {
                    return SynchronizationLifecycleResult.Failed(
                        "No tracks in this MusicBee playlist could be matched "
                            + "to existing files in the configured phone media folder.");
                }

                List<string> provenPhonePaths = available
                    .Select(item => item.ValueFor(PlaylistSide.Phone) ?? string.Empty)
                    .ToList();
                if (provenPhonePaths.Any(string.IsNullOrWhiteSpace))
                {
                    return SynchronizationLifecycleResult.Failed(
                        "Phone creation requires a proven path for every track.");
                }

                string pairedIdAfterCreatePhone = "mb:" + row.MusicBeePlaylistId + "|phone:" + row.PhoneBackingName!;
                SynchronizationLifecycleResult created = Coordinator().CreatePhone(
                    row.PhoneBackingName!,
                    draft.PhoneChecksum,
                    provenPhonePaths,
                    cancellationToken,
                    playlistId: pairedIdAfterCreatePhone);
                if (created.Status != SynchronizationApplyStatus.Succeeded)
                {
                    return created;
                }

                if (skipped.Count == 0 && created.PhoneState != null)
                {
                    List<SynchronizationTrack> baselineTracks = available
                        .Select(entry =>
                        {
                            string mbUrl = entry.MusicBeeValue ?? entry.SourceValue;
                            string phPath = entry.ValueFor(PlaylistSide.Phone) ?? string.Empty;
                            return new SynchronizationTrack(mbUrl, mbUrl, phPath);
                        })
                        .ToList();
                    PlaylistState musicBeeSnapshotState = isAutoPlaylist
                        ? new PlaylistState(
                            exists: true,
                            row.MusicBeeChecksum,
                            baselineTracks.Select(track => track.MusicBeeUrl).ToList())
                        : currentMusicBee;
                    TrySaveLifecycleBaseline(
                        pairedIdAfterCreatePhone,
                        row.DisplayName,
                        row.MusicBeePlaylistId,
                        row.PhoneBackingName!,
                        musicBeeSnapshotState,
                        created.PhoneState,
                        baselineTracks);
                    return created;
                }

                return SynchronizationLifecycleResult.Succeeded(
                    "WARNING: Phone playlist created and verified, but "
                        + skipped.Count
                        + " unresolved track occurrence(s) were skipped: "
                        + string.Join(
                            "; ",
                            skipped.Select(item =>
                                item.MusicBeeEntry?.MusicBeeValue ?? item.Track.Value)),
                    created.MusicBeeState,
                    created.PhoneState,
                    created.CreatedMusicBeePlaylistUrl);
            }

            if (draft.Action == PlaylistLandingAction.TakeMusicBee)
            {
                SynchronizationLifecycleResult deletedPhone = Coordinator().DeletePhone(
                    row.PhoneBackingName!,
                    draft.PhoneChecksum,
                    cancellationToken,
                    playlistId: row.RowId);
                if (deletedPhone.Status == SynchronizationApplyStatus.Succeeded)
                {
                    TryDeleteBaseline(row.RowId, row.PhoneBackingName);
                }

                return deletedPhone;
            }

            PlaylistState? currentPhone = null;
            if (row.PhoneBackingName != null)
            {
                try
                {
                    currentPhone = phoneWriter is ICancellablePhonePlaylistReader cancellablePhoneReader
                        ? cancellablePhoneReader.Read(row.PhoneBackingName, cancellationToken)
                        : phoneWriter.Read(row.PhoneBackingName);
                }
                catch (IOException)
                {
                    // Allow offline MusicBee-only import from the loaded snapshot when the phone is disconnected.
                    currentPhone = phoneReader.Read(row.PhoneBackingName, cancellationToken);
                }

                if (!currentPhone.Exists
                    || !string.Equals(
                        currentPhone.Checksum,
                        draft.PhoneChecksum,
                        StringComparison.Ordinal))
                {
                    return SynchronizationLifecycleResult.Stale(
                        "The phone playlist changed after review. Refresh before importing.");
                }
            }

            PlaylistBuildResult phoneBuilt = PlaylistResultBuilder.TakeCompleteSide(
                row.Diff!,
                PlaylistSide.Phone,
                PlaylistSide.Phone);
            if (phoneBuilt.IsBlocked)
            {
                return SynchronizationLifecycleResult.Failed(
                    string.Join(Environment.NewLine, phoneBuilt.BlockedReasons));
            }

            SynchronizationLifecycleResult imported = Coordinator().CreateMusicBee(
                row.PhoneName ?? row.DisplayName,
                phoneBuilt.Entries
                    .Select(item => item.ValueFor(PlaylistSide.MusicBee) ?? string.Empty)
                    .ToList(),
                cancellationToken,
                playlistId: row.RowId);
            if (imported.Status == SynchronizationApplyStatus.Succeeded
                && !string.IsNullOrWhiteSpace(imported.CreatedMusicBeePlaylistUrl)
                && imported.MusicBeeState != null
                && currentPhone != null
                && row.PhoneBackingName != null)
            {
                string phoneId = row.PhonePlaylistId ?? row.PhoneBackingName;
                string pairedIdAfterImport = "mb:" + imported.CreatedMusicBeePlaylistUrl + "|phone:" + phoneId;
                List<SynchronizationTrack> baselineTracks = phoneBuilt.Entries
                    .Select(entry =>
                    {
                        string mbUrl = entry.ValueFor(PlaylistSide.MusicBee) ?? string.Empty;
                        string phPath = entry.ValueFor(PlaylistSide.Phone) ?? entry.SourceValue;
                        return new SynchronizationTrack(mbUrl, mbUrl, phPath);
                    })
                    .ToList();
                TrySaveLifecycleBaseline(
                    pairedIdAfterImport,
                    row.PhoneName ?? row.DisplayName,
                    imported.CreatedMusicBeePlaylistUrl!,
                    row.PhoneBackingName,
                    imported.MusicBeeState,
                    currentPhone,
                    baselineTracks);
            }

            return imported;
        }

        private void TrySaveLifecycleBaseline(
            string pairId,
            string playlistName,
            string musicBeePlaylistId,
            string phoneBackingName,
            PlaylistState musicBeeState,
            PlaylistState phoneState,
            IReadOnlyList<SynchronizationTrack> tracks)
        {
            try
            {
                var plan = new SynchronizationPlan(
                    Guid.NewGuid(),
                    pairId,
                    playlistName,
                    musicBeePlaylistId,
                    phoneBackingName,
                    expectedPhoneExists: true,
                    musicBeeState.Checksum,
                    phoneState.Checksum,
                    tracks);
                history.SaveAcceptedBaseline(plan, musicBeeState, phoneState);
            }
            catch (Exception)
            {
                // Keep the verified endpoint creation intact if local baseline recording fails.
            }
        }

        private void TryDeleteBaseline(string primaryId, string? secondaryId)
        {
            try
            {
                history.DeleteAcceptedBaseline(primaryId);
                if (!string.IsNullOrWhiteSpace(secondaryId)
                    && !string.Equals(secondaryId, primaryId, StringComparison.OrdinalIgnoreCase))
                {
                    history.DeleteAcceptedBaseline(secondaryId!);
                }
            }
            catch (Exception)
            {
            }
        }

        private SynchronizationCoordinator Coordinator() =>
            new SynchronizationCoordinator(
                musicBeeWriter,
                phoneWriter,
                history,
                androidStorageRoot: settings.AndroidStorageRoot);

        private HarnessPlaylistRow BuildHarnessPlaylistRow(
            PlaylistCatalogRow catalog,
            TrackResolverIndex resolverIndex,
            IReadOnlyDictionary<string, string> mediaPaths,
            IReadOnlyDictionary<string, string> uniqueMediaPathLookup,
            IReadOnlyDictionary<string, PlaylistState> phoneStates,
            Dictionary<string, string> phoneParseErrors,
            ISet<string> observedMediaPaths,
            IReadOnlyDictionary<string, PhoneMediaTrack> observedMediaTracks,
            IReadOnlyDictionary<string, string> canonicalLibraryIds,
            HashSet<string> autoPlaylistUrls,
            IReadOnlyDictionary<string, AcceptedBaseline> baselines)
        {
            MusicPlaylist? musicBee = catalog.MusicBeePlaylist;
            PhonePlaylistFile? phone = catalog.PhonePlaylist;
            bool isAuto = musicBee != null && autoPlaylistUrls.Contains(musicBee.Url);
            if (phone != null && phoneParseErrors.TryGetValue(phone.BackingName, out string? parseError))
            {
                return AttentionRow(catalog, parseError);
            }

            try
            {
                if (catalog.Status == PlaylistPairingStatus.Paired
                    && musicBee != null
                    && phone != null)
                {
                    var context = new PlaylistPairContext(
                        catalog.RowId,
                        musicBee.Url,
                        phone.Id,
                        phone.BackingName);
                    PlaylistState musicBeeState = StateFromPlaylist(musicBee);
                    PlaylistState phoneState = ReadPhoneState(phone.BackingName, phoneStates);
                    if (!phoneState.Exists)
                    {
                        throw new InvalidOperationException(
                            "Phone playlist was not found: " + phone.BackingName);
                    }

                    baselines.TryGetValue(context.PairId, out AcceptedBaseline? baseline);
                    IReadOnlyList<ResolvedHarnessTrack> phoneTracks =
                        PhoneTrackResolutionService.ResolvePhoneTracks(
                            phoneState,
                            resolverIndex,
                            baseline,
                            manualMatches,
                            musicBeeState.Entries,
                            settings.PhoneMediaFolder,
                            mediaPaths,
                            observedMediaPaths,
                            observedMediaTracks,
                            uniqueMediaPathLookup,
                            androidStorageRoot: settings.AndroidStorageRoot);
                    IReadOnlyList<ResolvedHarnessTrack> musicBeeTracks =
                        PhoneTrackResolutionService.PairMusicBeeOccurrences(
                            musicBeeState.Entries,
                            phoneTracks,
                            baseline,
                            mediaPaths,
                            canonicalLibraryIds);
                    PlaylistDiff diff = PlaylistDiffEngine.Compare(
                        musicBeeTracks.Select(ToMusicBeeDiffEntry),
                        phoneTracks.Select(ToPhoneDiffEntry),
                        baseline?.Tracks.Select(track => new TrackIdentity(track.TrackId)));
                    return RowFromDiff(
                        catalog,
                        musicBeeState,
                        phoneState,
                        diff,
                        context,
                        musicBee.Url,
                        phone.BackingName,
                        isAuto,
                        phone.Id);
                }

                if (catalog.Status == PlaylistPairingStatus.MusicBeeOnly && musicBee != null)
                {
                    string generatedBackingName =
                        PlaylistCatalogService.CreatePhoneBackingName(musicBee.Name);
                    PlaylistState musicBeeState = StateFromPlaylist(musicBee);
                    var phoneState = new PlaylistState(
                        exists: false,
                        PlaylistChecksum.Compute(Array.Empty<string>()),
                        Array.Empty<string>());
                    baselines.TryGetValue(catalog.RowId, out AcceptedBaseline? musicBeeBaseline);
                    IReadOnlyList<ResolvedHarnessTrack> tracks =
                        PhoneTrackResolutionService.PairMusicBeeOccurrences(
                            musicBeeState.Entries,
                            Array.Empty<ResolvedHarnessTrack>(),
                            musicBeeBaseline,
                            mediaPaths,
                            canonicalLibraryIds);
                    PlaylistDiff diff = PlaylistDiffEngine.Compare(
                        tracks.Select(ToMusicBeeDiffEntry),
                        Array.Empty<PlaylistSideEntry>());
                    return RowFromDiff(
                        catalog,
                        musicBeeState,
                        phoneState,
                        diff,
                        null,
                        musicBee.Url,
                        generatedBackingName,
                        isAuto,
                        null);
                }

                if (catalog.Status == PlaylistPairingStatus.PhoneOnly && phone != null)
                {
                    PlaylistState phoneState = ReadPhoneState(phone.BackingName, phoneStates);
                    var missingMusicBee = new PlaylistState(
                        false,
                        PlaylistChecksum.Compute(Array.Empty<string>()),
                        Array.Empty<string>());
                    baselines.TryGetValue(catalog.RowId, out AcceptedBaseline? phoneBaseline);
                    IReadOnlyList<ResolvedHarnessTrack> tracks =
                        PhoneTrackResolutionService.ResolvePhoneTracks(
                            phoneState,
                            resolverIndex,
                            phoneBaseline,
                            manualMatches,
                            mediaFolder: settings.PhoneMediaFolder,
                            mediaPaths: mediaPaths,
                            observedMediaPaths: observedMediaPaths,
                            observedMediaTracks: observedMediaTracks,
                            uniqueMediaPathLookup: uniqueMediaPathLookup,
                            androidStorageRoot: settings.AndroidStorageRoot);
                    PlaylistDiff diff = PlaylistDiffEngine.Compare(
                        Array.Empty<PlaylistSideEntry>(),
                        tracks.Select(ToPhoneDiffEntry));
                    return RowFromDiff(
                        catalog,
                        missingMusicBee,
                        phoneState,
                        diff,
                        null,
                        null,
                        phone.BackingName,
                        isAutoPlaylist: false,
                        phone.Id);
                }

                return AttentionRow(catalog, catalog.Error ?? DescribeCatalogAttention(catalog));
            }
            catch (Exception exception)
            {
                return AttentionRow(catalog, exception.Message);
            }
        }

        private IReadOnlyList<LibraryTrack> AddMissingPlaylistTracks(
            IReadOnlyList<LibraryTrack> library,
            IEnumerable<string> playlistEntries,
            out IReadOnlyList<MusicLibraryTrack> addedRawTracks)
        {
            var libraryUrls = new HashSet<string>(
                library.Select(track => track.Url),
                StringComparer.OrdinalIgnoreCase);
            List<string> missing = playlistEntries
                .Where(url => !libraryUrls.Contains(url))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
            if (missing.Count == 0)
            {
                addedRawTracks = Array.Empty<MusicLibraryTrack>();
                return library;
            }

            var result = new List<LibraryTrack>(library.Count + missing.Count);
            result.AddRange(library);
            List<MusicLibraryTrack> readMissing = InvokeOnMusicBeeThread(() =>
            {
                var tracks = new List<MusicLibraryTrack>(missing.Count);
                foreach (string url in missing)
                {
                    tracks.Add(libraryReader.ReadTrack(url));
                }

                return tracks;
            });

            // MusicBee's Library_GetFileTags returns empty metadata for files referenced by a
            // playlist that are not registered in MusicBee's library DB. Fall back to reading
            // ID3v2 tags directly from disk so Audio Sync never emits "Unknown Artist/Unknown Album".
            var hydratedMissing = new List<MusicLibraryTrack>(readMissing.Count);
            foreach (MusicLibraryTrack track in readMissing)
            {
                hydratedMissing.Add(HydrateTagsFromDiskIfEmpty(track));
            }

            addedRawTracks = hydratedMissing;
            foreach (MusicLibraryTrack track in hydratedMissing)
            {
                result.Add(new LibraryTrack(
                    track.Url,
                    track.Url,
                    track.Artist,
                    track.Title,
                    track.DurationSeconds,
                    albumArtist: track.AlbumArtist,
                    album: track.Album,
                    discNumber: track.DiscNumber,
                    trackNumber: track.TrackNumber));
            }

            return result;
        }

        private static MusicLibraryTrack HydrateTagsFromDiskIfEmpty(MusicLibraryTrack track)
        {
            if (!string.IsNullOrWhiteSpace(track.Artist)
                || !string.IsNullOrWhiteSpace(track.Album)
                || !string.IsNullOrWhiteSpace(track.Title)
                || !track.Url.EndsWith(".mp3", StringComparison.OrdinalIgnoreCase))
            {
                return track;
            }

            try
            {
                using (Stream stream = LongPathFileHelper.OpenRead(track.Url))
                {
                    if (Mp3ArtworkPatcher.TryReadBasicTags(stream, out Mp3BasicTags? tags)
                        && tags != null)
                    {
                        return new MusicLibraryTrack(
                            track.Url,
                            tags.Artist,
                            tags.Title,
                            track.DurationSeconds,
                            tags.AlbumArtist,
                            tags.Album,
                            tags.DiscNumber,
                            tags.TrackNumber,
                            rawTrackNumber: tags.RawTrackNumber,
                            fileSizeBytes: track.FileSizeBytes,
                            lastWriteUtcTicks: track.LastWriteUtcTicks);
                    }
                }
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
            catch (NotSupportedException)
            {
            }
            catch (ArgumentException)
            {
            }

            return track;
        }

        private static List<LibraryTrack> ToResolutionLibrary(
            IEnumerable<MusicLibraryTrack> tracks) =>
            tracks.Select(track => new LibraryTrack(
                    track.Url,
                    track.Url,
                    track.Artist,
                    track.Title,
                    track.DurationSeconds,
                    albumArtist: track.AlbumArtist,
                    album: track.Album,
                    discNumber: track.DiscNumber,
                    trackNumber: track.TrackNumber))
                .ToList();

        private PlaylistState ReadPhoneState(
            string backingName,
            IReadOnlyDictionary<string, PlaylistState> states) =>
            states.TryGetValue(backingName, out PlaylistState? state)
                ? state
                : phoneReader.Read(backingName);

        private void MarkApplied(
            HarnessPlaylistRow row,
            PlaylistState? musicBeeState,
            PlaylistState? phoneState,
            string status,
            string? createdMusicBeeUrl = null,
            bool deletedMusicBee = false,
            bool deletedPhone = false)
        {
            HarnessPlaylistVisualState visualState = status.StartsWith(
                "ATTENTION",
                StringComparison.Ordinal)
                ? HarnessPlaylistVisualState.Attention
                : HarnessPlaylistVisualState.Unchanged;
            string? updatedPhoneName = deletedPhone || deletedMusicBee
                ? null
                : row.PhoneName ?? row.MusicBeeName;
            loadedRows = loadedRows.Select(item => item.RowId != row.RowId ? item :
                new HarnessPlaylistRow(
                    row.RowId,
                    row.DisplayName,
                    deletedMusicBee
                        ? null
                        : createdMusicBeeUrl != null
                            ? row.PhoneName
                            : row.MusicBeeName,
                    updatedPhoneName,
                    deletedMusicBee
                        ? PlaylistChecksum.Compute(Array.Empty<string>())
                        : musicBeeState?.Checksum ?? row.MusicBeeChecksum,
                    deletedPhone
                        ? PlaylistChecksum.Compute(Array.Empty<string>())
                        : phoneState?.Checksum ?? row.PhoneChecksum,
                    status,
                    visualState,
                    null,
                    row.PairContext,
                    deletedMusicBee ? null : createdMusicBeeUrl ?? row.MusicBeePlaylistId,
                    deletedPhone ? null : row.PhoneBackingName,
                    isAutoPlaylist: row.IsAutoPlaylist,
                    phonePlaylistId: deletedPhone ? null : row.PhonePlaylistId)).ToList();
        }

        private static bool ByteSequenceEquals(byte[] first, byte[] second)
        {
            if (ReferenceEquals(first, second))
            {
                return true;
            }

            if (first.Length != second.Length)
            {
                return false;
            }

            for (int index = 0; index < first.Length; index++)
            {
                if (first[index] != second[index])
                {
                    return false;
                }
            }

            return true;
        }

        private static PlaylistState StateFromPlaylist(MusicPlaylist playlist) =>
            new PlaylistState(
                exists: true,
                PlaylistChecksum.Compute(playlist.TrackUrls),
                playlist.TrackUrls);

        private static PlaylistSideEntry ToMusicBeeDiffEntry(ResolvedHarnessTrack track) =>
            new PlaylistSideEntry(
                new TrackIdentity(track.TrackId),
                track.MusicBeeUrl,
                musicBeeValue: track.MusicBeeUrl,
                phoneValue: string.IsNullOrWhiteSpace(track.PhonePath) ? null : track.PhonePath,
                phonePathProof: string.IsNullOrWhiteSpace(track.PhonePath)
                    ? PhonePathProof.Unknown
                    : PhonePathProof.Proven);

        private static PlaylistSideEntry ToPhoneDiffEntry(ResolvedHarnessTrack track) =>
            new PlaylistSideEntry(
                new TrackIdentity(track.TrackId),
                track.SourcePhonePath,
                musicBeeValue: track.IsResolved ? track.MusicBeeUrl : null,
                phoneValue: track.PhonePathIsCurrent ? track.PhonePath : null,
                phonePathProof: track.PhonePathIsCurrent
                    ? PhonePathProof.Proven
                    : PhonePathProof.Unknown,
                musicBeeValueUnavailable: !track.IsResolved,
                unavailableReason: track.UnavailableReason
                    ?? (track.PhonePathIsCurrent
                        ? null
                        : "The playlist entry resolved to a track, but no unique current phone media path was discovered."));

        private static HarnessPlaylistRow RowFromDiff(
            PlaylistCatalogRow catalog,
            PlaylistState musicBeeState,
            PlaylistState phoneState,
            PlaylistDiff diff,
            PlaylistPairContext? context,
            string? musicBeePlaylistId,
            string? phoneBackingName,
            bool isAutoPlaylist = false,
            string? phonePlaylistId = null)
        {
            bool oneSided = catalog.Status == PlaylistPairingStatus.MusicBeeOnly
                || catalog.Status == PlaylistPairingStatus.PhoneOnly;
            HarnessPlaylistVisualState state = oneSided
                ? HarnessPlaylistVisualState.OneSided
                : diff.Kind == PlaylistDifferenceKind.Membership
                    || diff.Kind == PlaylistDifferenceKind.PhonePath
                    ? HarnessPlaylistVisualState.Changed
                    : diff.Kind == PlaylistDifferenceKind.OrderOnly
                        ? HarnessPlaylistVisualState.OrderOnly
                        : HarnessPlaylistVisualState.Unchanged;
            string status = oneSided
                ? "ONE SIDE ONLY"
                : diff.Kind == PlaylistDifferenceKind.Membership
                    ? "TRACKS DIFFER"
                    : diff.Kind == PlaylistDifferenceKind.PhonePath
                        ? "PHONE PATHS CHANGED"
                        : diff.Kind == PlaylistDifferenceKind.OrderOnly
                            ? "ORDER DIFFERS"
                            : "UP TO DATE";
            return new HarnessPlaylistRow(
                catalog.RowId,
                catalog.DisplayName,
                catalog.MusicBeePlaylist?.Name,
                catalog.PhonePlaylist?.DisplayName,
                musicBeeState.Checksum,
                phoneState.Checksum,
                status,
                state,
                diff,
                context,
                musicBeePlaylistId,
                phoneBackingName,
                isAutoPlaylist,
                phonePlaylistId);
        }

        private static HarnessPlaylistRow AttentionRow(
            PlaylistCatalogRow catalog,
            string details) =>
            new HarnessPlaylistRow(
                catalog.RowId,
                catalog.DisplayName,
                catalog.MusicBeePlaylist?.Name,
                catalog.PhonePlaylist?.DisplayName,
                string.Empty,
                string.Empty,
                "ATTENTION: " + details,
                HarnessPlaylistVisualState.Attention,
                null);

        private static string DescribeCatalogAttention(PlaylistCatalogRow row) =>
            row.Status == PlaylistPairingStatus.Ambiguous
                ? "Multiple playlists have the same normalized name."
                : row.Error ?? "The playlist row cannot be reviewed.";

        private string? WriteChangedMobilePlaylistCopy(
            string? existingDirectory,
            string backingName,
            byte[] content,
            string logPath)
        {
            try
            {
                string directory = existingDirectory
                    ?? AllocateTimestampedDirectory(settings.GeneratedPlaylistPath);
                string safeName = Path.GetFileName(backingName);
                if (!string.IsNullOrWhiteSpace(safeName))
                {
                    File.WriteAllBytes(
                        Path.Combine(directory, safeName),
                        content);
                }

                return directory;
            }
            catch (Exception exception) when (
                exception is IOException
                || exception is UnauthorizedAccessException
                || exception is ArgumentException)
            {
                AppendSyncLog(
                    logPath,
                    "Warning",
                    "Could not archive changed mobile playlist '" + backingName + "': " + exception.Message);
                return existingDirectory;
            }
        }

        private static string AllocateTimestampedDirectory(string rootDirectory)
        {
            string root = Path.GetFullPath(rootDirectory);
            Directory.CreateDirectory(root);
            string stamp = DateTimeOffset.Now.ToString(
                "yyyy-MM-dd HH-mm-ss",
                CultureInfo.InvariantCulture);
            string candidate = Path.Combine(root, stamp);
            int suffix = 2;
            while (Directory.Exists(candidate) || File.Exists(candidate))
            {
                candidate = Path.Combine(
                    root,
                    stamp + "-" + suffix.ToString("00", CultureInfo.InvariantCulture));
                suffix++;
            }

            Directory.CreateDirectory(candidate);
            return candidate;
        }

        private string CreateSyncLogPath()
        {
            Directory.CreateDirectory(syncLogDirectory);
            string stamp = DateTimeOffset.Now.ToString(
                "yyyy-MM-dd_HH-mm-ss",
                CultureInfo.InvariantCulture);
            return Path.Combine(
                syncLogDirectory,
                "sync-" + stamp + "-" + Guid.NewGuid().ToString("N").Substring(0, 8) + ".log");
        }

        private static void AppendSyncLog(string logPath, string stage, string message)
        {
            try
            {
                string timestamp = DateTimeOffset.Now.ToString("O", CultureInfo.InvariantCulture);
                string line = timestamp + " [" + stage + "] " + message + Environment.NewLine;
                File.AppendAllText(logPath, line, new System.Text.UTF8Encoding(false));
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }

        private static bool NeedsPhoneChange(
            HarnessPlaylistRow row,
            PlaylistReviewDraft draft)
        {
            if (row.IsPaired)
            {
                return true;
            }

            if (row.MusicBeePlaylistId != null)
            {
                return draft.Action != PlaylistLandingAction.TakePhone;
            }

            return draft.Action == PlaylistLandingAction.TakeMusicBee;
        }

        private static List<PlaylistOccurrence> OrderOccurrences(
            PlaylistDiff diff,
            PlaylistSide side)
        {
            IReadOnlyList<string> order = side == PlaylistSide.MusicBee
                ? diff.MusicBeeOrder
                : diff.PhoneOrder;
            var byKey = diff.Occurrences.ToDictionary(
                item => item.Key,
                StringComparer.Ordinal);
            return order
                .Where(byKey.ContainsKey)
                .Select(key => byKey[key])
                .ToList();
        }

        private static void ReportProgress(
            IProgress<HarnessOperationProgress>? progress,
            int percentage,
            string status) =>
            progress?.Report(new HarnessOperationProgress(percentage, status));

        private T InvokeOnMusicBeeThread<T>(Func<T> action)
        {
            Control? dispatcher = uiDispatcher;
            if (dispatcher == null)
            {
                return action();
            }

            if (dispatcher.IsDisposed || !dispatcher.IsHandleCreated)
            {
                throw new OperationCanceledException(
                    "Shmembee window closed before MusicBee could be accessed safely.");
            }

            if (!dispatcher.InvokeRequired)
            {
                return action();
            }

            try
            {
                return (T)dispatcher.Invoke(action);
            }
            catch (ObjectDisposedException)
            {
                throw new OperationCanceledException(
                    "Shmembee window closed before MusicBee could be accessed safely.");
            }
            catch (InvalidOperationException) when (
                dispatcher.IsDisposed || dispatcher.Disposing || !dispatcher.IsHandleCreated)
            {
                throw new OperationCanceledException(
                    "Shmembee window closed before MusicBee could be accessed safely.");
            }
        }

        private sealed class DispatchedMusicBeePlaylistWriter : IMusicBeePlaylistWriter
        {
            private readonly MusicBeePlaylistWriter inner;
            private readonly Func<Func<PlaylistState>, PlaylistState> invokeRead;
            private readonly Func<Func<bool>, bool> invokeWrite;

            public DispatchedMusicBeePlaylistWriter(
                MusicBeePlaylistWriter inner,
                Func<Func<PlaylistState>, PlaylistState> invokeRead,
                Func<Func<bool>, bool> invokeWrite)
            {
                this.inner = inner;
                this.invokeRead = invokeRead;
                this.invokeWrite = invokeWrite;
            }

            public PlaylistState Read(string playlistUrl) =>
                invokeRead(() => inner.Read(playlistUrl));

            public bool Replace(string playlistUrl, IReadOnlyList<string> entries) =>
                invokeWrite(() => inner.Replace(playlistUrl, entries));

            public string Create(string playlistName, IReadOnlyList<string> entries)
            {
                string result = string.Empty;
                invokeWrite(() =>
                {
                    result = inner.Create(playlistName, entries);
                    return !string.IsNullOrWhiteSpace(result);
                });
                return result;
            }

            public bool Delete(string playlistUrl) =>
                invokeWrite(() => inner.Delete(playlistUrl));
        }

        private sealed class ReadOnlySnapshotMusicBeeWriter : IMusicBeePlaylistWriter
        {
            private readonly PlaylistState snapshot;

            public ReadOnlySnapshotMusicBeeWriter(PlaylistState snapshot)
            {
                this.snapshot = snapshot;
            }

            public PlaylistState Read(string playlistUrl) => snapshot;

            public bool Replace(string playlistUrl, IReadOnlyList<string> canonicalUrls) =>
                throw new InvalidOperationException(
                    "MusicBee Auto-Playlists are read-only and cannot be overwritten.");

            public string Create(string playlistName, IReadOnlyList<string> canonicalUrls) =>
                throw new InvalidOperationException(
                    "MusicBee Auto-Playlists are read-only.");

            public bool Delete(string playlistUrl) =>
                throw new InvalidOperationException(
                    "MusicBee Auto-Playlists cannot be deleted.");
        }

        private sealed class SnapshotMusicLibraryReader : IMusicLibraryReader
        {
            private readonly IReadOnlyList<MusicPlaylist> playlists;

            public SnapshotMusicLibraryReader(IReadOnlyList<MusicPlaylist> playlists) =>
                this.playlists = playlists;

            public IReadOnlyList<MusicLibraryTrack> ReadLibrary() =>
                Array.Empty<MusicLibraryTrack>();

            public IReadOnlyList<MusicPlaylist> ReadPlaylists() => playlists;

            public MusicLibraryTrack ReadTrack(string url) =>
                new MusicLibraryTrack(url, null, null, null);
        }

        private sealed class SnapshotPhonePlaylistCatalogReader : IPhonePlaylistCatalogReader
        {
            private readonly IReadOnlyList<PhonePlaylistFile> playlists;

            public SnapshotPhonePlaylistCatalogReader(
                IEnumerable<PhonePlaylistContent> playlists)
            {
                this.playlists = playlists
                    .Select(item => new PhonePlaylistFile(
                        item.Id,
                        item.BackingName,
                        byteCount: item.Content.Length))
                    .ToList();
            }

            public IReadOnlyList<PhonePlaylistFile> ListPlaylists() => playlists;
        }
    }

    internal sealed class PlaylistPairContext
    {
        public PlaylistPairContext(
            string pairId,
            string musicBeePlaylistId,
            string phonePlaylistId,
            string phoneBackingName)
        {
            PairId = pairId;
            MusicBeePlaylistId = musicBeePlaylistId;
            PhonePlaylistId = phonePlaylistId;
            PhoneBackingName = phoneBackingName;
            Pair = new PlaylistPairKey(musicBeePlaylistId, phonePlaylistId);
        }

        public string PairId { get; }
        public string MusicBeePlaylistId { get; }
        public string PhonePlaylistId { get; }
        public string PhoneBackingName { get; }
        public PlaylistPairKey Pair { get; }
    }

    internal sealed class PlaylistDetailDiff
    {
        public PlaylistDetailDiff(
            PlaylistPairContext context,
            string playlistName,
            PlaylistState musicBeeState,
            PlaylistState phoneState,
            PlaylistDiff diff)
        {
            Context = context;
            PlaylistName = playlistName;
            MusicBeeState = musicBeeState;
            PhoneState = phoneState;
            Diff = diff;
        }

        public PlaylistPairContext Context { get; }
        public string PlaylistName { get; }
        public PlaylistState MusicBeeState { get; }
        public PlaylistState PhoneState { get; }
        public PlaylistDiff Diff { get; }
    }

    internal sealed class ResolvedHarnessTrack
    {
        public ResolvedHarnessTrack(
            string trackId,
            string musicBeeUrl,
            string phonePath,
            bool isResolved = true,
            string? unavailableReason = null,
            string? sourcePhonePath = null,
            bool phonePathIsCurrent = true)
        {
            TrackId = trackId;
            MusicBeeUrl = musicBeeUrl;
            PhonePath = phonePath;
            SourcePhonePath = sourcePhonePath ?? phonePath;
            PhonePathIsCurrent = phonePathIsCurrent;
            IsResolved = isResolved;
            UnavailableReason = unavailableReason;
        }

        public string TrackId { get; }
        public string MusicBeeUrl { get; }
        public string PhonePath { get; }
        public string SourcePhonePath { get; }
        public bool PhonePathIsCurrent { get; }
        public bool IsResolved { get; }
        public string? UnavailableReason { get; }

        public static ResolvedHarnessTrack UnresolvedPhone(
            string phonePath,
            string reason) =>
            new ResolvedHarnessTrack(
                "unresolved-phone:" + TrackPathNormalizer.NormalizePhonePath(phonePath),
                phonePath,
                phonePath,
                isResolved: false,
                unavailableReason: reason,
                sourcePhonePath: phonePath,
                phonePathIsCurrent: false);

        public static ResolvedHarnessTrack BaselineTombstone(
            SynchronizationTrack baselineTrack,
            string phonePath,
            string reason) =>
            new ResolvedHarnessTrack(
                baselineTrack.TrackId,
                baselineTrack.MusicBeeUrl,
                phonePath,
                isResolved: false,
                unavailableReason: reason,
                sourcePhonePath: phonePath,
                phonePathIsCurrent: false);
    }
}
