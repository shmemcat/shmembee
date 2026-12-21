using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using Shmembee.Application.Ports;
using Shmembee.Core.AudioSync;

namespace Shmembee.Application.AudioSync
{
    public sealed class AudioSyncExecutionOptions
    {
        public AudioSyncExecutionOptions(
            int maxArtworkPixels = 600,
            long maxTarBatchBytes = 64L * 1024L * 1024L,
            int maxTarBatchFiles = 25,
            bool pruneEmptyDirectories = true)
        {
            MaxArtworkPixels = Math.Max(0, maxArtworkPixels);
            MaxTarBatchBytes = Math.Max(1024L * 1024L, maxTarBatchBytes);
            MaxTarBatchFiles = Math.Max(1, maxTarBatchFiles);
            PruneEmptyDirectories = pruneEmptyDirectories;
        }

        public int MaxArtworkPixels { get; }

        public long MaxTarBatchBytes { get; }

        public int MaxTarBatchFiles { get; }

        public bool PruneEmptyDirectories { get; }
    }

    public sealed class AudioSyncItemOutcome
    {
        public AudioSyncItemOutcome(
            AudioSyncItem item,
            bool succeeded,
            long transferredBytes,
            string detail)
        {
            Item = item;
            Succeeded = succeeded;
            TransferredBytes = transferredBytes;
            Detail = detail;
        }

        public AudioSyncItem Item { get; }

        public bool Succeeded { get; }

        public long TransferredBytes { get; }

        public string Detail { get; }
    }

    public sealed class AudioSyncExecutionResult
    {
        public AudioSyncExecutionResult(
            int addedCount,
            int updatedCount,
            int movedCount,
            int removedCount,
            int adoptedBaselineCount,
            int failedCount,
            int passThroughArtworkCount,
            int resizedArtworkCount,
            int coverCacheHits,
            long bytesTransferred,
            bool wasCancelled,
            TimeSpan elapsed,
            IReadOnlyList<AudioSyncItemOutcome> outcomes,
            IReadOnlyList<string> touchedPhoneRelativePaths,
            IReadOnlyList<string> deletedPhoneRelativePaths,
            IReadOnlyDictionary<string, string> syncedPcToPhonePaths)
        {
            AddedCount = addedCount;
            UpdatedCount = updatedCount;
            MovedCount = movedCount;
            RemovedCount = removedCount;
            AdoptedBaselineCount = adoptedBaselineCount;
            FailedCount = failedCount;
            PassThroughArtworkCount = passThroughArtworkCount;
            ResizedArtworkCount = resizedArtworkCount;
            CoverCacheHits = coverCacheHits;
            BytesTransferred = bytesTransferred;
            WasCancelled = wasCancelled;
            Elapsed = elapsed;
            Outcomes = outcomes;
            TouchedPhoneRelativePaths = touchedPhoneRelativePaths;
            DeletedPhoneRelativePaths = deletedPhoneRelativePaths;
            SyncedPcToPhonePaths = syncedPcToPhonePaths;
        }

        public int AddedCount { get; }

        public int UpdatedCount { get; }

        public int MovedCount { get; }

        public int RemovedCount { get; }

        public int AdoptedBaselineCount { get; }

        public int FailedCount { get; }

        public int PassThroughArtworkCount { get; }

        public int ResizedArtworkCount { get; }

        public int CoverCacheHits { get; }

        public long BytesTransferred { get; }

        public bool WasCancelled { get; }

        public TimeSpan Elapsed { get; }

        public IReadOnlyList<AudioSyncItemOutcome> Outcomes { get; }

        public IReadOnlyList<string> TouchedPhoneRelativePaths { get; }

        public IReadOnlyList<string> DeletedPhoneRelativePaths { get; }

        public IReadOnlyDictionary<string, string> SyncedPcToPhonePaths { get; }

        public int TotalSucceeded => AddedCount + UpdatedCount + MovedCount + RemovedCount;
    }

    /// <summary>
    /// Executes approved audio library sync operations over ADB:
    /// 1) Baseline adoption, 2) Zero-copy ADB moves, 3) Chunked tar-over-ADB push with
    /// album-cached 600px MP3 artwork patching, 4) Approved deletions, 5) Targeted MediaStore scan.
    /// </summary>
    public sealed class AudioSyncCoordinator
    {
        private readonly IAudioFileSyncTransport transport;
        private readonly IAudioSyncManifestStore manifestStore;
        private readonly IArtworkImageResizer? imageResizer;
        private readonly IExternalTrackArtworkProvider? externalArtworkProvider;
        private readonly Func<string, Stream> openReadFile;
        private readonly Func<string, (long SizeBytes, long LastWriteUtcTicks)> statLocalFile;

        public AudioSyncCoordinator(
            IAudioFileSyncTransport transport,
            IAudioSyncManifestStore manifestStore,
            IArtworkImageResizer? imageResizer = null,
            IExternalTrackArtworkProvider? externalArtworkProvider = null,
            Func<string, Stream>? openReadFile = null,
            Func<string, (long SizeBytes, long LastWriteUtcTicks)>? statLocalFile = null)
        {
            this.transport = transport ?? throw new ArgumentNullException(nameof(transport));
            this.manifestStore = manifestStore ?? throw new ArgumentNullException(nameof(manifestStore));
            this.imageResizer = imageResizer;
            this.externalArtworkProvider = externalArtworkProvider;
            this.openReadFile = openReadFile ?? DefaultOpenRead;
            this.statLocalFile = statLocalFile ?? DefaultStatFile;
        }

        public AudioSyncExecutionResult Execute(
            AudioSyncPlan plan,
            IReadOnlyList<AudioSyncItem> selectedItems,
            AudioSyncExecutionOptions? options = null,
            IProgress<AudioSyncProgress>? progress = null,
            CancellationToken cancellationToken = default)
        {
            if (plan == null)
            {
                throw new ArgumentNullException(nameof(plan));
            }

            if (selectedItems == null)
            {
                throw new ArgumentNullException(nameof(selectedItems));
            }

            AudioSyncExecutionOptions effective = options ?? new AudioSyncExecutionOptions();
            var stopwatch = Stopwatch.StartNew();
            var outcomes = new List<AudioSyncItemOutcome>();
            var touchedPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var deletedPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var syncedPcToPhone = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

            int addedCount = 0;
            int updatedCount = 0;
            int movedCount = 0;
            int removedCount = 0;
            int adoptedCount = 0;
            int failedCount = 0;
            int passThroughCount = 0;
            int resizedCount = 0;
            int coverCacheHits = 0;
            long bytesTransferred = 0;
            bool wasCancelled = false;

            int totalItems = selectedItems.Count;
            int completedItems = 0;
            long totalEstimatedBytes = selectedItems
                .Where(item => item.Action == AudioSyncActionKind.Added
                    || item.Action == AudioSyncActionKind.Updated)
                .Sum(item => Math.Max(0, item.EstimatedBytes));

            // Step 1: Persist any adoptable baseline entries immediately (0 bytes transferred).
            if (plan.AdoptableBaselineEntries.Count > 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
                progress?.Report(new AudioSyncProgress(
                    "Recording baseline for " + plan.AdoptableBaselineEntries.Count + " existing phone tracks…",
                    completedItems,
                    totalItems,
                    bytesTransferred,
                    totalEstimatedBytes));
                manifestStore.UpsertBatch(plan.AdoptableBaselineEntries);
                adoptedCount = plan.AdoptableBaselineEntries.Count;
            }

            List<AudioSyncItem> moveItems = selectedItems
                .Where(item => item.Action == AudioSyncActionKind.Moved
                    && !string.IsNullOrWhiteSpace(item.PreviousPhonePath))
                .ToList();
            List<AudioSyncItem> pushItems = selectedItems
                .Where(item => item.Action == AudioSyncActionKind.Added
                    || item.Action == AudioSyncActionKind.Updated)
                .ToList();
            List<AudioSyncItem> removeItems = selectedItems
                .Where(item => item.Action == AudioSyncActionKind.Removed)
                .ToList();

            // Step 2: Execute zero-copy moves on phone first.
            if (moveItems.Count > 0 && !cancellationToken.IsCancellationRequested)
            {
                try
                {
                    progress?.Report(new AudioSyncProgress(
                        "Moving " + moveItems.Count + " renamed track(s) on phone…",
                        completedItems,
                        totalItems,
                        bytesTransferred,
                        totalEstimatedBytes));
                    List<AudioFileMove> moves = moveItems
                        .Select(item => new AudioFileMove(item.PreviousPhonePath!, item.TargetPhonePath))
                        .ToList();
                    transport.MoveAudioFiles(moves, cancellationToken);

                    DateTimeOffset now = DateTimeOffset.UtcNow;
                    var existingManifest = new Dictionary<string, AudioSyncManifestEntry>(StringComparer.OrdinalIgnoreCase);
                    foreach (AudioSyncManifestEntry manifestEntry in manifestStore.LoadAll())
                    {
                        existingManifest[manifestEntry.PcPath] = manifestEntry;
                    }
                    var updatedManifest = new List<AudioSyncManifestEntry>(moveItems.Count);
                    foreach (AudioSyncItem item in moveItems)
                    {
                        movedCount++;
                        completedItems++;
                        touchedPaths.Add(item.PreviousPhonePath!);
                        touchedPaths.Add(item.TargetPhonePath);
                        if (!string.IsNullOrEmpty(item.PcPath))
                        {
                            syncedPcToPhone[item.PcPath!] = item.TargetPhonePath;
                            long phoneSize = existingManifest.TryGetValue(item.PcPath!, out AudioSyncManifestEntry? prev)
                                ? prev.PhoneSizeBytes
                                : item.PcSizeBytes;
                            long phoneMtime = prev?.PhoneModifiedEpochSeconds ?? now.ToUnixTimeSeconds();
                            updatedManifest.Add(new AudioSyncManifestEntry(
                                item.PcPath!,
                                item.TargetPhonePath,
                                item.PcSizeBytes,
                                item.PcLastWriteUtcTicks,
                                phoneSize,
                                phoneMtime,
                                effective.MaxArtworkPixels,
                                now));
                        }

                        outcomes.Add(new AudioSyncItemOutcome(item, true, 0, "Moved on phone (0 B)"));
                    }

                    manifestStore.UpsertBatch(updatedManifest);
                }
                catch (OperationCanceledException)
                {
                    wasCancelled = true;
                }
                catch (Exception ex)
                {
                    foreach (AudioSyncItem item in moveItems)
                    {
                        failedCount++;
                        completedItems++;
                        outcomes.Add(new AudioSyncItemOutcome(item, false, 0, ex.Message));
                    }
                }
            }

            // Step 3: Stream Added & Updated tracks in chunked uncompressed tar batches.
            var coverCache = new Dictionary<string, byte[]>(StringComparer.Ordinal);
            var cacheLock = new object();
            var renamedOldPathsToClean = new List<string>();

            int pushIndex = 0;
            while (pushIndex < pushItems.Count && !wasCancelled)
            {
                if (cancellationToken.IsCancellationRequested)
                {
                    wasCancelled = true;
                    break;
                }

                var batchPrepared = new List<PreparedPushItem>();
                long batchBytes = 0;

                while (pushIndex < pushItems.Count
                    && batchPrepared.Count < effective.MaxTarBatchFiles
                    && (batchPrepared.Count == 0 || batchBytes < effective.MaxTarBatchBytes))
                {
                    if (cancellationToken.IsCancellationRequested)
                    {
                        wasCancelled = true;
                        break;
                    }

                    AudioSyncItem item = pushItems[pushIndex++];
                    try
                    {
                        PreparedPushItem prepared = PrepareItemForPush(
                            item,
                            effective.MaxArtworkPixels,
                            coverCache,
                            cacheLock);
                        batchPrepared.Add(prepared);
                        batchBytes += prepared.StreamPlan.OutputByteLength;
                    }
                    catch (Exception ex)
                    {
                        failedCount++;
                        completedItems++;
                        outcomes.Add(new AudioSyncItemOutcome(item, false, 0, ex.Message));
                    }
                }

                if (wasCancelled)
                {
                    break;
                }

                if (batchPrepared.Count == 0)
                {
                    continue;
                }

                try
                {
                    long batchStartBytes = bytesTransferred;
                    progress?.Report(new AudioSyncProgress(
                        "Streaming " + batchPrepared.Count + " track(s) over ADB…",
                        completedItems,
                        totalItems,
                        bytesTransferred,
                        totalEstimatedBytes));

                    var tarEntries = new List<AudioTarPushEntry>(batchPrepared.Count);
                    foreach (PreparedPushItem prepared in batchPrepared)
                    {
                        PreparedPushItem captured = prepared;
                        tarEntries.Add(new AudioTarPushEntry(
                            captured.Item.TargetPhonePath,
                            captured.StreamPlan.OutputByteLength,
                            captured.ModifiedEpochSeconds,
                            outputStream => StreamPreparedTrack(captured, outputStream, cancellationToken)));
                    }

                    IProgress<long>? byteProgress = progress == null
                        ? null
                        : new DirectProgress<long>(deltaBytes =>
                            progress.Report(new AudioSyncProgress(
                                "Streaming " + batchPrepared.Count + " track(s) over ADB…",
                                completedItems,
                                totalItems,
                                batchStartBytes + deltaBytes,
                                totalEstimatedBytes)));

                    transport.PushAudioTarBatch(tarEntries, byteProgress, cancellationToken);

                    DateTimeOffset now = DateTimeOffset.UtcNow;
                    var manifestBatch = new List<AudioSyncManifestEntry>(batchPrepared.Count);
                    foreach (PreparedPushItem prepared in batchPrepared)
                    {
                        AudioSyncItem item = prepared.Item;
                        if (item.Action == AudioSyncActionKind.Added)
                        {
                            addedCount++;
                        }
                        else
                        {
                            updatedCount++;
                        }

                        if (prepared.StreamPlan.Mode == ArtworkStreamMode.PassThrough)
                        {
                            passThroughCount++;
                        }
                        else
                        {
                            resizedCount++;
                            if (prepared.StreamPlan.UsedCoverCache)
                            {
                                coverCacheHits++;
                            }
                        }

                        bytesTransferred += prepared.StreamPlan.OutputByteLength;
                        completedItems++;
                        touchedPaths.Add(item.TargetPhonePath);
                        if (!string.IsNullOrEmpty(item.PcPath))
                        {
                            syncedPcToPhone[item.PcPath!] = item.TargetPhonePath;
                            manifestBatch.Add(new AudioSyncManifestEntry(
                                item.PcPath!,
                                item.TargetPhonePath,
                                prepared.PcSizeBytes,
                                prepared.PcLastWriteUtcTicks,
                                prepared.StreamPlan.OutputByteLength,
                                now.ToUnixTimeSeconds(),
                                effective.MaxArtworkPixels,
                                now));
                        }

                        if (!string.IsNullOrWhiteSpace(item.PreviousPhonePath)
                            && !string.Equals(
                                item.PreviousPhonePath,
                                item.TargetPhonePath,
                                StringComparison.OrdinalIgnoreCase))
                        {
                            renamedOldPathsToClean.Add(item.PreviousPhonePath!);
                        }

                        string artDetail = prepared.StreamPlan.Mode == ArtworkStreamMode.PassThrough
                            ? "Pass-through"
                            : (prepared.StreamPlan.UsedCoverCache
                                ? "Artwork resized ≤" + effective.MaxArtworkPixels + "px (cached)"
                                : "Artwork resized ≤" + effective.MaxArtworkPixels + "px");
                        outcomes.Add(new AudioSyncItemOutcome(
                            item,
                            true,
                            prepared.StreamPlan.OutputByteLength,
                            artDetail));
                    }

                    manifestStore.UpsertBatch(manifestBatch);
                }
                catch (OperationCanceledException)
                {
                    wasCancelled = true;
                }
                catch (Exception ex)
                {
                    foreach (PreparedPushItem prepared in batchPrepared)
                    {
                        failedCount++;
                        completedItems++;
                        outcomes.Add(new AudioSyncItemOutcome(prepared.Item, false, 0, ex.Message));
                    }
                }
            }

            // Step 4: Execute approved removals (plus any replaced old paths from Update+Rename).
            // Safety guard: never delete unlisted phone files if earlier file transfers failed.
            bool skipRemovalsDueToPriorFailure = removeItems.Count > 0 && failedCount > 0;
            if (skipRemovalsDueToPriorFailure)
            {
                foreach (AudioSyncItem item in removeItems)
                {
                    failedCount++;
                    completedItems++;
                    outcomes.Add(new AudioSyncItemOutcome(
                        item,
                        false,
                        0,
                        "Skipped deletion because earlier audio transfers failed."));
                }
            }

            List<AudioSyncItem> removalsToExecute = skipRemovalsDueToPriorFailure
                ? new List<AudioSyncItem>()
                : removeItems;

            if (!wasCancelled && (removalsToExecute.Count > 0 || renamedOldPathsToClean.Count > 0))
            {
                var pathsToDelete = new List<string>(removalsToExecute.Count + renamedOldPathsToClean.Count);
                pathsToDelete.AddRange(removalsToExecute.Select(item => item.TargetPhonePath));
                pathsToDelete.AddRange(renamedOldPathsToClean);

                try
                {
                    progress?.Report(new AudioSyncProgress(
                        "Removing " + pathsToDelete.Count + " obsolete file(s) from phone…",
                        completedItems,
                        totalItems,
                        bytesTransferred,
                        totalEstimatedBytes));
                    transport.DeleteAudioFiles(
                        pathsToDelete,
                        effective.PruneEmptyDirectories,
                        cancellationToken);

                    if (removalsToExecute.Count > 0)
                    {
                        manifestStore.RemoveByPhonePaths(removalsToExecute.Select(item => item.TargetPhonePath));
                    }

                    foreach (string oldPath in renamedOldPathsToClean)
                    {
                        touchedPaths.Add(oldPath);
                        deletedPaths.Add(oldPath);
                    }

                    foreach (AudioSyncItem item in removalsToExecute)
                    {
                        removedCount++;
                        completedItems++;
                        touchedPaths.Add(item.TargetPhonePath);
                        deletedPaths.Add(item.TargetPhonePath);
                        outcomes.Add(new AudioSyncItemOutcome(item, true, 0, "Removed from phone"));
                    }
                }
                catch (OperationCanceledException)
                {
                    wasCancelled = true;
                }
                catch (Exception ex)
                {
                    foreach (AudioSyncItem item in removalsToExecute)
                    {
                        failedCount++;
                        completedItems++;
                        outcomes.Add(new AudioSyncItemOutcome(item, false, 0, ex.Message));
                    }
                }
            }

            // Step 5: Targeted MediaStore scan notification for changed paths only.
            List<string> allTouched = touchedPaths.ToList();
            if (allTouched.Count > 0)
            {
                try
                {
                    progress?.Report(new AudioSyncProgress(
                        "Updating Android MediaStore for " + allTouched.Count + " path(s)…",
                        completedItems,
                        totalItems,
                        bytesTransferred,
                        totalEstimatedBytes));
                    transport.NotifyMediaStoreAudioPaths(allTouched, CancellationToken.None);
                }
                catch
                {
                    // MediaStore broadcast is best-effort after durable file sync.
                }
            }

            stopwatch.Stop();
            return new AudioSyncExecutionResult(
                addedCount,
                updatedCount,
                movedCount,
                removedCount,
                adoptedCount,
                failedCount,
                passThroughCount,
                resizedCount,
                coverCacheHits,
                bytesTransferred,
                wasCancelled,
                stopwatch.Elapsed,
                outcomes,
                allTouched,
                deletedPaths.ToList(),
                syncedPcToPhone);
        }

        private PreparedPushItem PrepareItemForPush(
            AudioSyncItem item,
            int maxArtworkPixels,
            Dictionary<string, byte[]> coverCache,
            object cacheLock)
        {
            if (string.IsNullOrWhiteSpace(item.PcPath))
            {
                throw new InvalidOperationException("Source PC file path is missing.");
            }

            (long pcSize, long pcTicks) = statLocalFile(item.PcPath!);
            bool isMp3 = item.PcPath!.EndsWith(".mp3", StringComparison.OrdinalIgnoreCase);

            Mp3ArtworkStreamPlan plan;
            using (Stream stream = openReadFile(item.PcPath!))
            {
                plan = Mp3ArtworkPatcher.PrepareStreamPlan(
                    stream,
                    pcSize,
                    isMp3,
                    maxArtworkPixels,
                    imageResizer,
                    coverCache,
                    cacheLock,
                    externalArtworkFallback: null);

                // Only query external MusicBee artwork if MP3 can actually accept external artwork
                // (no existing embedded APIC and parseable/absent ID3v2 header).
                if (isMp3
                    && maxArtworkPixels > 0
                    && imageResizer != null
                    && externalArtworkProvider != null
                    && plan.Mode == ArtworkStreamMode.PassThrough
                    && plan.CanEmbedExternalArtwork)
                {
                    byte[]? externalArt = externalArtworkProvider.TryReadExternalArtwork(item.PcPath!);
                    if (externalArt != null && externalArt.Length > 0)
                    {
                        plan = Mp3ArtworkPatcher.PrepareStreamPlan(
                            stream,
                            pcSize,
                            isMp3: true,
                            maxArtworkPixels,
                            imageResizer,
                            coverCache,
                            cacheLock,
                            externalArtworkFallback: externalArt);
                    }
                }
            }

            long mtimeEpoch = pcTicks > 0
                ? new DateTimeOffset(pcTicks, TimeSpan.Zero).ToUnixTimeSeconds()
                : DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            return new PreparedPushItem(item, plan, pcSize, pcTicks, mtimeEpoch);
        }

        private void StreamPreparedTrack(
            PreparedPushItem prepared,
            Stream outputStream,
            CancellationToken cancellationToken)
        {
            if (prepared.StreamPlan.PatchedHeaderBytes != null
                && prepared.StreamPlan.PatchedHeaderBytes.Length > 0)
            {
                outputStream.Write(
                    prepared.StreamPlan.PatchedHeaderBytes,
                    0,
                    prepared.StreamPlan.PatchedHeaderBytes.Length);
            }

            using (Stream source = openReadFile(prepared.Item.PcPath!))
            {
                if (prepared.StreamPlan.SourceAudioOffset > 0)
                {
                    source.Seek(prepared.StreamPlan.SourceAudioOffset, SeekOrigin.Begin);
                }

                long remaining = prepared.PcSizeBytes - prepared.StreamPlan.SourceAudioOffset;
                byte[] buffer = new byte[65536];
                while (remaining > 0)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    int toRead = (int)Math.Min(buffer.Length, remaining);
                    int read = source.Read(buffer, 0, toRead);
                    if (read <= 0)
                    {
                        throw new EndOfStreamException(
                            "Source audio file '" + prepared.Item.PcPath + "' changed size while reading.");
                    }

                    outputStream.Write(buffer, 0, read);
                    remaining -= read;
                }
            }
        }

        private static FileStream DefaultOpenRead(string path) =>
            new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 65536);

        private static (long SizeBytes, long LastWriteUtcTicks) DefaultStatFile(string path)
        {
            var info = new FileInfo(path);
            if (!info.Exists)
            {
                throw new FileNotFoundException("Source audio file not found.", path);
            }

            return (info.Length, info.LastWriteTimeUtc.Ticks);
        }

        private sealed class PreparedPushItem
        {
            public PreparedPushItem(
                AudioSyncItem item,
                Mp3ArtworkStreamPlan streamPlan,
                long pcSizeBytes,
                long pcLastWriteUtcTicks,
                long modifiedEpochSeconds)
            {
                Item = item;
                StreamPlan = streamPlan;
                PcSizeBytes = pcSizeBytes;
                PcLastWriteUtcTicks = pcLastWriteUtcTicks;
                ModifiedEpochSeconds = modifiedEpochSeconds;
            }

            public AudioSyncItem Item { get; }

            public Mp3ArtworkStreamPlan StreamPlan { get; }

            public long PcSizeBytes { get; }

            public long PcLastWriteUtcTicks { get; }

            public long ModifiedEpochSeconds { get; }
        }

        private sealed class DirectProgress<T> : IProgress<T>
        {
            private readonly Action<T> report;

            public DirectProgress(Action<T> report)
            {
                this.report = report;
            }

            public void Report(T value) => report(value);
        }
    }
}
