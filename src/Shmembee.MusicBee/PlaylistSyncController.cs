using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Shmembee.Application.Desktop;
using Shmembee.Application.Ports;
using Shmembee.Application.Reconciliation;
using Shmembee.Application.Synchronization;
using Shmembee.Core.Paths;
using Shmembee.Core.Playlists;
using Shmembee.Core.Reconciliation;
using Shmembee.Core.Resolution;
using Shmembee.Infrastructure.Persistence;
using Shmembee.Infrastructure.Playlists;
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
            string? phoneBackingName = null)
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
        public bool IsPaired => PairContext != null;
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
            int notStartedCount = 0)
        {
            SucceededCount = succeededCount;
            FailedCount = failedCount;
            Summary = summary;
            SucceededRowIds = succeededRowIds.ToList();
            WasCancelled = wasCancelled;
            RolledBackCount = rolledBackCount;
            NotStartedCount = notStartedCount;
        }

        public int SucceededCount { get; }
        public int FailedCount { get; }
        public string Summary { get; }
        public IReadOnlyList<string> SucceededRowIds { get; }
        public bool WasCancelled { get; }
        public int RolledBackCount { get; }
        public int NotStartedCount { get; }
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
        private readonly MusicBeeLibraryReader libraryReader;
        private readonly MusicBeePlaylistWriter directMusicBeeWriter;
        private readonly DispatchedMusicBeePlaylistWriter musicBeeWriter;
        private readonly PhonePlaylistStateReader phoneReader;
        private readonly IPhonePlaylistWriter phoneWriter;
        private readonly IPhoneConnectionProbe? phoneProbe;
        private readonly string syncLogDirectory;
        private readonly PostSyncPlaylistBackup? postSyncBackup;
        private readonly MusicBeePlaylistBackup? musicBeePlaylistBackup;
        private readonly AcceptedBaselineStore baselineStore;
        private readonly SynchronizationHistoryStore history;
        private readonly DesktopSettings settings;
        private readonly PhoneReadSnapshot phoneReadSnapshot = new PhoneReadSnapshot();
        private readonly IPhonePlaylistSnapshotReader devicePlaylistReader;
        private readonly IProgressivePhoneMediaPathReader deviceMediaReader;
        private readonly ManualTrackMatchStore manualMatchStore;
        private IReadOnlyList<HarnessPlaylistRow> loadedRows = Array.Empty<HarnessPlaylistRow>();
        private IReadOnlyDictionary<string, string> manualMatches;
        private Control? uiDispatcher;

        public PlaylistSyncController(
            Plugin.MusicBeeApiInterface api,
            string storagePath,
            IPhonePlaylistSnapshotReader? playlistReader = null,
            IProgressivePhoneMediaPathReader? mediaReader = null,
            IPhonePlaylistWriter? phoneWriter = null,
            IPhoneConnectionProbe? phoneProbe = null)
        {
            libraryReader = new MusicBeeLibraryReader(api);
            manualMatchStore = new ManualTrackMatchStore(
                Path.Combine(storagePath, "manual-track-matches.json"));
            manualMatches = manualMatchStore.Load();
            directMusicBeeWriter = new MusicBeePlaylistWriter(api);
            musicBeeWriter = new DispatchedMusicBeePlaylistWriter(
                directMusicBeeWriter,
                InvokeOnMusicBeeThread,
                InvokeOnMusicBeeThread);
            var settingsStore = new DesktopSettingsStore(
                Path.Combine(storagePath, "settings.json"));
            settings = settingsStore.Load();
            var transport = new AdbPhoneTransport(
                settings.AdbPath,
                settings.PlaylistFolder,
                mediaFolder: settings.PhoneMediaFolder,
                deviceSerial: settings.DeviceSerial,
                androidStorageRoot: settings.AndroidStorageRoot,
                timeout: TimeSpan.FromSeconds(settings.TimeoutSeconds));
            devicePlaylistReader = playlistReader ?? transport;
            deviceMediaReader = mediaReader ?? transport;
            string phoneBackupDirectory = string.IsNullOrWhiteSpace(settings.BackupPath)
                ? Path.Combine(storagePath, "backups")
                : settings.BackupPath;
            string androidPrefix = settings.AndroidStorageRoot.TrimEnd('/') + "/";
            this.phoneWriter = phoneWriter ?? new TransportPhonePlaylistWriter(
                transport,
                phoneBackupDirectory,
                new DeterministicM3uWriter(pathPrefix: androidPrefix));
            this.phoneProbe = phoneProbe ?? (phoneWriter == null ? transport : null);
            syncLogDirectory = Path.Combine(storagePath, "sync-logs");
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
            phoneReader = new PhonePlaylistStateReader(phoneReadSnapshot);
            string databasePath = string.IsNullOrWhiteSpace(settings.DatabasePath)
                ? Path.Combine(storagePath, "shmembee.db")
                : settings.DatabasePath;
            baselineStore = new AcceptedBaselineStore(databasePath);
            history = new SynchronizationHistoryStore(databasePath, exportsOnly: false);
        }

        public IReadOnlyList<HarnessPlaylistRow> LoadedRows => loadedRows;

        public DesktopSettings Settings => settings;

        public IReadOnlyList<SynchronizationHistoryListItem> ReadHistory(int limit = 100) =>
            history.List(limit);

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
            Task? phoneCaptureTask = reloadPhoneSnapshot
                ? Task.Run(
                    () => phoneReadSnapshot.Capture(
                        devicePlaylistReader,
                        deviceMediaReader,
                        cancellationToken,
                        traversalProgress),
                    cancellationToken)
                : null;

            IReadOnlyList<MusicPlaylist> playlists;
            IReadOnlyList<LibraryTrack> library;
            try
            {
                playlists = InvokeOnMusicBeeThread(
                    () => libraryReader.ReadPlaylists());
                ReportProgress(progress, 10, "MusicBee playlists read");
                library = ToResolutionLibrary(
                    InvokeOnMusicBeeThread(() => libraryReader.ReadLibrary()));
                ReportProgress(progress, 25, "MusicBee library read");
                library = AddMissingPlaylistTracks(
                    library,
                    playlists.SelectMany(item => item.TrackUrls));
            }
            catch
            {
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

                throw;
            }

            TrackResolverIndex resolverIndex = new TrackResolver().CreateIndex(library);
            if (phoneCaptureTask != null)
            {
                phoneCaptureTask.GetAwaiter().GetResult();
            }

            IReadOnlyDictionary<string, string> mediaPaths =
                PhoneTrackResolutionService.ResolvePhoneMediaPaths(
                    phoneReadSnapshot,
                    resolverIndex,
                    settings.PhoneMediaFolder,
                    manualMatches,
                    playlists.SelectMany(item => item.TrackUrls),
                    cancellationToken,
                    traversalProgress,
                    out HashSet<string> observedMediaPaths,
                    out IReadOnlyDictionary<string, PhoneMediaTrack> observedMediaTracks);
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
            foreach (PhonePlaylistContent playlist in phoneSnapshot)
            {
                phoneStates[playlist.BackingName] = phoneReader.Parse(
                    playlist.BackingName,
                    playlist.Content);
            }

            if (reloadPhoneSnapshot)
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

            var canonicalLibraryIds = new Dictionary<string, string>(
                StringComparer.OrdinalIgnoreCase);
            foreach (LibraryTrack track in library)
            {
                if (!canonicalLibraryIds.ContainsKey(track.Url))
                {
                    canonicalLibraryIds[track.Url] = track.Id;
                }
            }

            var rows = new List<HarnessPlaylistRow>(catalogRows.Count);
            for (int index = 0; index < catalogRows.Count; index++)
            {
                PlaylistCatalogRow catalog = catalogRows[index];
                rows.Add(BuildHarnessPlaylistRow(
                    catalog,
                    resolverIndex,
                    mediaPaths,
                    phoneStates,
                    observedMediaPaths,
                    observedMediaTracks,
                    canonicalLibraryIds));
                ReportProgress(
                    progress,
                    65 + ((index + 1) * 35 / Math.Max(1, catalogRows.Count)),
                    "Comparing playlists "
                        + (index + 1)
                        + " of "
                        + catalogRows.Count);
            }

            ReportProgress(progress, 100, "Playlist comparison complete");
            loadedRows = rows;
            return rows;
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
                                MarkApplied(row, null, null, "ATTENTION — RESTORE FROM LOCAL BACKUP");
                            }
                            else
                            {
                                rolledBack++;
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
                    if (touchedPhone)
                    {
                        syncedAnyPhoneChange = true;
                        if (row.PhoneBackingName != null)
                        {
                            byte[]? syncedBytes = phoneDeleted
                                ? null
                                : snapshotWriter.Write(
                                    phoneResult?.Entries ?? Array.Empty<string>());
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

                    succeeded.Add(row.RowId);
                    // Completed rows cannot be applied a second time against the old snapshot.
                    MarkApplied(
                        row,
                        musicBeeResult,
                        phoneResult,
                        phoneDeleted
                            ? "DELETED FROM PHONE"
                            : musicBeeDeleted
                                ? "DELETED FROM MUSICBEE"
                                : touchedPhone
                                    ? "SYNCED TO PHONE"
                                    : "IMPORTED TO MUSICBEE",
                        createdMusicBeeUrl,
                        musicBeeDeleted,
                        phoneDeleted);
                    if (status == SynchronizationApplyStatus.CommitPending
                        || details.StartsWith("WARNING:", StringComparison.Ordinal))
                    {
                        warnings.Add(row.DisplayName + ": " + details);
                    }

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
                notStarted);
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
            PlaylistState currentPhone = phoneWriter.Read(
                detail.Context.PhoneBackingName);
            return ReviewedPlaylistPlanningService.Finalize(
                detail.Diff,
                draft,
                detail.Context.Pair,
                currentMusicBee.Checksum,
                currentPhone.Checksum);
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
                history).Apply(plan, cancellationToken);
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
                    return Coordinator().DeleteMusicBee(
                        row.MusicBeePlaylistId,
                        row.MusicBeeName ?? row.DisplayName,
                        draft.MusicBeeChecksum,
                        cancellationToken);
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

                SynchronizationLifecycleResult created = Coordinator().CreatePhone(
                    row.PhoneBackingName!,
                    draft.PhoneChecksum,
                    provenPhonePaths,
                    cancellationToken);
                if (created.Status != SynchronizationApplyStatus.Succeeded || skipped.Count == 0)
                {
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
                return Coordinator().DeletePhone(
                    row.PhoneBackingName!,
                    draft.PhoneChecksum,
                    cancellationToken);
            }

            PlaylistBuildResult phoneBuilt = PlaylistResultBuilder.TakeCompleteSide(
                row.Diff!,
                PlaylistSide.Phone,
                PlaylistSide.Phone);
            return phoneBuilt.IsBlocked
                ? SynchronizationLifecycleResult.Failed(
                    string.Join(Environment.NewLine, phoneBuilt.BlockedReasons))
                : Coordinator().CreateMusicBee(
                    row.PhoneName ?? row.DisplayName,
                    phoneBuilt.Entries
                        .Select(item => item.ValueFor(PlaylistSide.MusicBee) ?? string.Empty)
                        .ToList(),
                    cancellationToken);
        }

        private SynchronizationCoordinator Coordinator() =>
            new SynchronizationCoordinator(
                musicBeeWriter,
                phoneWriter,
                history);

        private HarnessPlaylistRow BuildHarnessPlaylistRow(
            PlaylistCatalogRow catalog,
            TrackResolverIndex resolverIndex,
            IReadOnlyDictionary<string, string> mediaPaths,
            IDictionary<string, PlaylistState> phoneStates,
            ISet<string> observedMediaPaths,
            IReadOnlyDictionary<string, PhoneMediaTrack> observedMediaTracks,
            IReadOnlyDictionary<string, string> canonicalLibraryIds)
        {
            MusicPlaylist? musicBee = catalog.MusicBeePlaylist;
            PhonePlaylistFile? phone = catalog.PhonePlaylist;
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

                    AcceptedBaseline? baseline = baselineStore.Load(context.PairId);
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
                            observedMediaTracks);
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
                        phone.BackingName);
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
                    IReadOnlyList<ResolvedHarnessTrack> tracks =
                        PhoneTrackResolutionService.PairMusicBeeOccurrences(
                            musicBeeState.Entries,
                            Array.Empty<ResolvedHarnessTrack>(),
                            baselineStore.Load(catalog.RowId),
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
                        generatedBackingName);
                }

                if (catalog.Status == PlaylistPairingStatus.PhoneOnly && phone != null)
                {
                    PlaylistState phoneState = ReadPhoneState(phone.BackingName, phoneStates);
                    var missingMusicBee = new PlaylistState(
                        false,
                        PlaylistChecksum.Compute(Array.Empty<string>()),
                        Array.Empty<string>());
                    IReadOnlyList<ResolvedHarnessTrack> tracks =
                        PhoneTrackResolutionService.ResolvePhoneTracks(
                            phoneState,
                            resolverIndex,
                            baselineStore.Load(catalog.RowId),
                            manualMatches,
                            mediaFolder: settings.PhoneMediaFolder,
                            mediaPaths: mediaPaths,
                            observedMediaPaths: observedMediaPaths,
                            observedMediaTracks: observedMediaTracks);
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
                        phone.BackingName);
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
            IEnumerable<string> playlistEntries)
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
                return library;
            }

            var result = new List<LibraryTrack>(library.Count + missing.Count);
            result.AddRange(library);
            foreach (string url in missing)
            {
                MusicLibraryTrack track = InvokeOnMusicBeeThread(
                    () => libraryReader.ReadTrack(url));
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
            IDictionary<string, PlaylistState> states)
        {
            if (!states.TryGetValue(backingName, out PlaylistState? state))
            {
                state = phoneReader.Read(backingName);
                states.Add(backingName, state);
            }

            return state;
        }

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
                    deletedPhone ? null : row.PhoneBackingName)).ToList();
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
            string? phoneBackingName)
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
                phoneBackingName);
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
