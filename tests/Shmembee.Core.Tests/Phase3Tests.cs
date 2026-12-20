using System.Collections.ObjectModel;
using System.Text;
using System.Threading;
using Microsoft.Data.Sqlite;
using Shmembee.Application.Synchronization;
using Shmembee.Infrastructure.Persistence;
using Shmembee.Infrastructure.Playlists;

namespace Shmembee.Core.Tests;

public sealed class Phase3Tests : IDisposable
{
    private readonly string temporaryDirectory = Path.Combine(
        Path.GetTempPath(),
        "shmembee-phase3-tests",
        Guid.NewGuid().ToString("N"));

    [Fact]
    public void DeterministicWriterUsesUtf8LfAndPreservesDuplicates()
    {
        byte[] bytes = new DeterministicM3uWriter().Write(
            new[] { @"Music\言ノ葉.mp3", "Music/Duplicate.mp3", "Music/Duplicate.mp3" });

        Assert.Equal(
            "Music/言ノ葉.mp3\nMusic/Duplicate.mp3\nMusic/Duplicate.mp3\n",
            Encoding.UTF8.GetString(bytes));
        Assert.False(bytes.Take(3).SequenceEqual(new byte[] { 0xEF, 0xBB, 0xBF }));
    }

    [Fact]
    public void DeterministicWriterCanAddAndroidStorageRoot()
    {
        var writer = new DeterministicM3uWriter(
            pathPrefix: "/storage/emulated/0/");

        string content = Encoding.UTF8.GetString(writer.Write(new[]
        {
            @"Music\Remi Wolf\Liz\01 - Remi Wolf - Liz.mp3",
            "/storage/emulated/0/Music/Already Absolute.mp3"
        }));

        Assert.Equal(
            "/storage/emulated/0/Music/Remi Wolf/Liz/01 - Remi Wolf - Liz.mp3\n"
                + "/storage/emulated/0/Music/Already Absolute.mp3\n",
            content);
    }

    [Fact]
    public void CoordinatorRejectsStaleInputsWithoutWriting()
    {
        var musicBee = new MemoryMusicBee("old");
        var phone = new MemoryPhone("phone");
        var history = new MemoryHistory();
        SynchronizationPlan plan = Plan("different", phone.State.Checksum);

        SynchronizationApplyResult result = new SynchronizationCoordinator(
            musicBee,
            phone,
            history).Apply(plan, CancellationToken.None);

        Assert.Equal(SynchronizationApplyStatus.Stale, result.Status);
        Assert.Equal(0, musicBee.ReplaceCount);
        Assert.Equal(0, phone.ReplaceCount);
        Assert.Equal(0, history.StartedCount);
    }

    [Fact]
    public void CoordinatorWritesVerifiesAndCommitsHistory()
    {
        var musicBee = new MemoryMusicBee("old");
        var phone = new MemoryPhone("old-phone");
        var history = new MemoryHistory();
        SynchronizationPlan plan = Plan(
            musicBee.State.Checksum,
            phone.State.Checksum);

        SynchronizationApplyResult result = new SynchronizationCoordinator(
            musicBee,
            phone,
            history).Apply(plan, CancellationToken.None);

        Assert.Equal(SynchronizationApplyStatus.Succeeded, result.Status);
        Assert.Equal(new[] { "new-url" }, musicBee.State.Entries);
        Assert.Equal(new[] { "Music/New.mp3" }, phone.State.Entries);
        Assert.Equal(1, history.CompletedCount);
        Assert.Equal(0, history.FailedCount);
    }

    [Fact]
    public void CoordinatorReadsPhoneButWritesGeneratedOutput()
    {
        var musicBee = new MemoryMusicBee("old");
        var phone = new MemoryPhone("old-phone");
        var generatedOutput = new MemoryPhone();
        var history = new MemoryHistory();
        SynchronizationPlan plan = Plan(
            musicBee.State.Checksum,
            phone.State.Checksum);

        SynchronizationApplyResult result = new SynchronizationCoordinator(
            musicBee,
            phone,
            generatedOutput,
            history).Apply(plan, CancellationToken.None);

        Assert.Equal(SynchronizationApplyStatus.Succeeded, result.Status);
        Assert.Equal(new[] { "old-phone" }, phone.State.Entries);
        Assert.Equal(0, phone.ReplaceCount);
        Assert.Equal(new[] { "Music/New.mp3" }, generatedOutput.State.Entries);
        Assert.Equal(1, generatedOutput.ReplaceCount);
        Assert.Equal(1, history.CompletedCount);
    }

    [Fact]
    public void CoordinatorRollsBackBothSidesWhenPhoneWriteFails()
    {
        var musicBee = new MemoryMusicBee("old");
        var phone = new MemoryPhone("old-phone") { FailReplace = true };
        var history = new MemoryHistory();
        SynchronizationPlan plan = Plan(
            musicBee.State.Checksum,
            phone.State.Checksum);

        SynchronizationApplyResult result = new SynchronizationCoordinator(
            musicBee,
            phone,
            history).Apply(plan, CancellationToken.None);

        Assert.Equal(SynchronizationApplyStatus.Failed, result.Status);
        Assert.Equal(new[] { "old" }, musicBee.State.Entries);
        Assert.Equal(new[] { "old-phone" }, phone.State.Entries);
        Assert.Equal(1, phone.RestoreCount);
        Assert.Equal(1, history.FailedCount);
        Assert.Equal(0, history.CompletedCount);
    }

    [Fact]
    public void CoordinatorRollsBackWhenMusicBeeMutatesThenRejectsWrite()
    {
        var musicBee = new MemoryMusicBee("old") { RejectAfterMutation = true };
        var phone = new MemoryPhone("old-phone");
        var history = new MemoryHistory();
        SynchronizationPlan plan = Plan(
            musicBee.State.Checksum,
            phone.State.Checksum);

        SynchronizationApplyResult result = new SynchronizationCoordinator(
            musicBee,
            phone,
            history).Apply(plan, CancellationToken.None);

        Assert.Equal(SynchronizationApplyStatus.Failed, result.Status);
        Assert.Equal(new[] { "old" }, musicBee.State.Entries);
        Assert.Equal(2, musicBee.ReplaceCount);
        Assert.Equal(0, phone.ReplaceCount);
    }

    [Fact]
    public void CoordinatorRejectsMissingPhoneFileAfterEmptyWrite()
    {
        var musicBee = new MemoryMusicBee();
        var phone = new MemoryPhone { DropReplacement = true };
        var history = new MemoryHistory();
        SynchronizationPlan plan = new(
            Guid.NewGuid(),
            "playlist",
            "Fixture",
            "playlist-url",
            "Fixture.m3u",
            true,
            musicBee.State.Checksum,
            phone.State.Checksum,
            Array.Empty<SynchronizationTrack>());

        SynchronizationApplyResult result = new SynchronizationCoordinator(
            musicBee,
            phone,
            history).Apply(plan, CancellationToken.None);

        Assert.Equal(SynchronizationApplyStatus.Failed, result.Status);
        Assert.Equal(1, history.FailedCount);
        Assert.Equal(0, history.CompletedCount);
    }

    [Fact]
    public void CoordinatorDoesNotRollbackVerifiedWritesWhenBaselineCommitFails()
    {
        var musicBee = new MemoryMusicBee("old");
        var phone = new MemoryPhone("old-phone");
        var history = new MemoryHistory { FailCompletion = true };
        SynchronizationPlan plan = Plan(
            musicBee.State.Checksum,
            phone.State.Checksum);

        SynchronizationApplyResult result = new SynchronizationCoordinator(
            musicBee,
            phone,
            history).Apply(plan, CancellationToken.None);

        Assert.Equal(SynchronizationApplyStatus.CommitPending, result.Status);
        Assert.Equal(new[] { "new-url" }, musicBee.State.Entries);
        Assert.Equal(new[] { "Music/New.mp3" }, phone.State.Entries);
        Assert.Equal(0, phone.RestoreCount);
        Assert.Equal(1, history.CommitPendingCount);
    }

    [Fact]
    public void LifecycleCreatePhoneAllowsEmptyWithoutDeletingFile()
    {
        var musicBee = new MemoryMusicBee();
        var phone = new MemoryPhone { State = CreateState(Array.Empty<string>(), exists: false) };
        var history = new MemoryHistory();

        SynchronizationLifecycleResult result = new SynchronizationCoordinator(
            musicBee,
            phone,
            history).CreatePhone(
                "Fixture.m3u",
                phone.State.Checksum,
                Array.Empty<string>(),
                CancellationToken.None);

        Assert.Equal(SynchronizationApplyStatus.Succeeded, result.Status);
        Assert.True(phone.State.Exists);
        Assert.Empty(phone.State.Entries);
        Assert.Equal(0, phone.DeleteCount);
    }

    [Fact]
    public void LifecycleDeletePhoneRejectsStaleChecksum()
    {
        var phone = new MemoryPhone("old");

        SynchronizationLifecycleResult result = new SynchronizationCoordinator(
            new MemoryMusicBee(),
            phone,
            new MemoryHistory()).DeletePhone(
                "Fixture.m3u",
                PlaylistChecksum.Compute(new[] { "different" }),
                CancellationToken.None);

        Assert.Equal(SynchronizationApplyStatus.Stale, result.Status);
        Assert.True(phone.State.Exists);
        Assert.Equal(0, phone.DeleteCount);
    }

    [Fact]
    public void LifecycleDeletePhoneRestoresBackupWhenVerificationFails()
    {
        var phone = new MemoryPhone("old") { IgnoreDelete = true };

        SynchronizationLifecycleResult result = new SynchronizationCoordinator(
            new MemoryMusicBee(),
            phone,
            new MemoryHistory()).DeletePhone(
                "Fixture.m3u",
                phone.State.Checksum,
                CancellationToken.None);

        Assert.Equal(SynchronizationApplyStatus.Failed, result.Status);
        Assert.Equal(new[] { "old" }, phone.State.Entries);
        Assert.Equal(1, phone.RestoreCount);
    }

    [Fact]
    public void FileWriterBacksUpReplacesAndRestores()
    {
        string playlists = Path.Combine(temporaryDirectory, "playlists");
        string backups = Path.Combine(temporaryDirectory, "backups");
        Directory.CreateDirectory(playlists);
        string playlist = Path.Combine(playlists, "Fixture.m3u");
        File.WriteAllText(playlist, "Music/Old.mp3\n", new UTF8Encoding(false));
        var writer = new FileSystemPhonePlaylistWriter(playlists, backups);

        PlaylistBackup backup = writer.Backup("Fixture.m3u", Guid.NewGuid());
        writer.Replace(
            "Fixture.m3u",
            new[] { "Music/New.mp3" },
            CancellationToken.None);
        Assert.Equal(new[] { "Music/New.mp3" }, writer.Read("Fixture.m3u").Entries);

        writer.Restore(backup);
        Assert.Equal(new[] { "Music/Old.mp3" }, writer.Read("Fixture.m3u").Entries);
    }

    [Fact]
    public void PhoneWriterPreservesExtendedInfoForResolution()
    {
        string playlists = Path.Combine(temporaryDirectory, "playlists");
        string backups = Path.Combine(temporaryDirectory, "backups");
        Directory.CreateDirectory(playlists);
        File.WriteAllText(
            Path.Combine(playlists, "Fixture.m3u"),
            "#EXTM3U\n#EXTINF:198,Ashnikko - Trinkets\n"
                + "Music/Ashnikko/Trinkets/1-01 Trinkets.mp3\n",
            new UTF8Encoding(false));
        var writer = new FileSystemPhonePlaylistWriter(playlists, backups);

        PlaylistState state = writer.Read("Fixture.m3u");

        PlaylistEntryMetadata metadata = Assert.Single(state.EntryMetadata);
        Assert.Equal(
            "Music/Ashnikko/Trinkets/1-01 Trinkets.mp3",
            metadata.Path);
        Assert.Equal("Ashnikko - Trinkets", metadata.Title);
        Assert.Equal(198, metadata.DurationSeconds);
    }

    [Fact]
    public void CoordinatorRollsBackAfterCancellationBetweenWrites()
    {
        var musicBee = new MemoryMusicBee("old");
        using var source = new CancellationTokenSource();
        var phone = new MemoryPhone("old-phone")
        {
            BeforeReplace = source.Cancel
        };
        var history = new MemoryHistory();
        SynchronizationPlan plan = Plan(
            musicBee.State.Checksum,
            phone.State.Checksum);

        SynchronizationApplyResult result = new SynchronizationCoordinator(
            musicBee,
            phone,
            history).Apply(plan, source.Token);

        Assert.Equal(SynchronizationApplyStatus.Cancelled, result.Status);
        Assert.Equal(new[] { "old" }, musicBee.State.Entries);
        Assert.Equal(new[] { "old-phone" }, phone.State.Entries);
    }

    [Fact]
    public void HistoryCommitsAcceptedBaselineOnlyAfterSuccessfulCompletion()
    {
        string databasePath = Path.Combine(temporaryDirectory, "history.db");
        SynchronizationPlan plan = Plan(
            PlaylistChecksum.Compute(new[] { "old" }),
            PlaylistChecksum.Compute(new[] { "old-phone" }));
        var history = new SynchronizationHistoryStore(databasePath);

        history.Started(plan);
        Assert.Equal(0L, CountRows(databasePath, "accepted_sync_baselines"));

        history.Completed(
            plan,
            CreateState(new[] { "new-url" }),
            CreateState(new[] { "Music/New.mp3" }));

        Assert.Equal(1L, CountRows(databasePath, "accepted_sync_baselines"));
        Assert.Equal(1L, CountRows(databasePath, "accepted_sync_baseline_entries"));
    }

    [Fact]
    public void CoordinatorReusesPreflightRawReadForBackupAndSkipsRedundantPreWriteReads()
    {
        var transport = new CountingTransport();
        transport.Files["Fixture.m3u"] = Encoding.UTF8.GetBytes("/storage/emulated/0/Music/Old.mp3\n");
        var writer = new TransportPhonePlaylistWriter(
            transport,
            Path.Combine(temporaryDirectory, "raw-backups"));
        var musicBee = new MemoryMusicBee("new-url");
        var history = new MemoryHistory();
        string initialPhoneChecksum = PlaylistChecksum.Compute(new[] { "Music/Old.mp3" });
        SynchronizationPlan plan = Plan(musicBee.State.Checksum, initialPhoneChecksum);

        // TakeMusicBee (musicBeeChanged == false): only 1 pre-write read + 1 post-write verify read = 2 reads.
        SynchronizationApplyResult result = new SynchronizationCoordinator(
            musicBee,
            writer,
            history).Apply(plan, CancellationToken.None);

        Assert.Equal(SynchronizationApplyStatus.Succeeded, result.Status);
        Assert.Equal(2, transport.ReadCount);
        Assert.Equal(1, transport.ReplaceCount);
        Assert.Single(Directory.GetFiles(Path.Combine(temporaryDirectory, "raw-backups"), "Fixture.m3u", SearchOption.AllDirectories));

        // Stale input must stop after 1 read and create zero backup files.
        transport.ReadCount = 0;
        string staleBackupDir = Path.Combine(temporaryDirectory, "stale-backups");
        var staleWriter = new TransportPhonePlaylistWriter(transport, staleBackupDir);
        SynchronizationPlan stalePlan = Plan(musicBee.State.Checksum, "wrong-checksum");
        SynchronizationApplyResult staleResult = new SynchronizationCoordinator(
            musicBee,
            staleWriter,
            history).Apply(stalePlan, CancellationToken.None);

        Assert.Equal(SynchronizationApplyStatus.Stale, staleResult.Status);
        Assert.Equal(1, transport.ReadCount);
        Assert.False(Directory.Exists(staleBackupDir));
    }

    [Fact]
    public void BaselineStoreLoadAllAndHistoryHasPendingExportsBatchReads()
    {
        string databasePath = Path.Combine(temporaryDirectory, "batch.db");
        var history = new SynchronizationHistoryStore(databasePath);
        Assert.False(history.HasPendingExports());

        SynchronizationPlan first = new(
            Guid.NewGuid(),
            "pair-a",
            "A",
            "mb-a",
            "A.m3u",
            true,
            PlaylistChecksum.Compute(new[] { "old-a" }),
            PlaylistChecksum.Compute(new[] { "Music/OldA.mp3" }),
            new[]
            {
                new SynchronizationTrack("t1", "D:\\Music\\A1.mp3", "Music/A1.mp3"),
                new SynchronizationTrack("t2", "D:\\Music\\A2.mp3", "Music/A2.mp3")
            });
        SynchronizationPlan second = new(
            Guid.NewGuid(),
            "pair-b",
            "B",
            "mb-b",
            "B.m3u",
            true,
            PlaylistChecksum.Compute(new[] { "old-b" }),
            PlaylistChecksum.Compute(new[] { "Music/OldB.mp3" }),
            new[] { new SynchronizationTrack("t3", "D:\\Music\\B1.mp3", "Music/B1.mp3") });

        history.Started(first);
        history.Completed(first, CreateState(new[] { "D:\\Music\\A1.mp3", "D:\\Music\\A2.mp3" }), CreateState(new[] { "Music/A1.mp3", "Music/A2.mp3" }));
        history.Started(second);
        history.Completed(second, CreateState(new[] { "D:\\Music\\B1.mp3" }), CreateState(new[] { "Music/B1.mp3" }));

        IReadOnlyDictionary<string, AcceptedBaseline> all = new AcceptedBaselineStore(databasePath).LoadAll();
        Assert.Equal(2, all.Count);
        Assert.Equal(new[] { "t1", "t2" }, all["pair-a"].Tracks.Select(item => item.TrackId));
        Assert.Equal(new[] { "t3" }, all["pair-b"].Tracks.Select(item => item.TrackId));
        Assert.False(history.HasPendingExports());
    }

    private sealed class CountingTransport : Shmembee.Application.Ports.IPlaylistFileTransport
    {
        public Dictionary<string, byte[]> Files { get; } = new(StringComparer.OrdinalIgnoreCase);

        public int ReadCount { get; set; }

        public int ReplaceCount { get; set; }

        public byte[]? Read(string backingName)
        {
            ReadCount++;
            return Files.TryGetValue(backingName, out byte[]? bytes) ? bytes.ToArray() : null;
        }

        public void Replace(string backingName, byte[] content, CancellationToken cancellationToken = default)
        {
            ReplaceCount++;
            Files[backingName] = content.ToArray();
        }

        public void Delete(string backingName, CancellationToken cancellationToken = default) =>
            Files.Remove(backingName);
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        if (Directory.Exists(temporaryDirectory))
        {
            Directory.Delete(temporaryDirectory, recursive: true);
        }
    }

    private static SynchronizationPlan Plan(
        string expectedMusicBee,
        string expectedPhone) =>
        new(
            Guid.NewGuid(),
            "playlist",
            "Fixture",
            "playlist-url",
            "Fixture.m3u",
            true,
            expectedMusicBee,
            expectedPhone,
            new[] { new SynchronizationTrack("track", "new-url", "Music/New.mp3") });

    private sealed class MemoryMusicBee : IMusicBeePlaylistWriter
    {
        public MemoryMusicBee(params string[] entries)
        {
            State = CreateState(entries, exists: true);
        }

        public PlaylistState State { get; set; }

        public int ReplaceCount { get; private set; }

        public bool RejectAfterMutation { get; set; }

        public PlaylistState Read(string playlistUrl) => State;

        public bool Replace(string playlistUrl, IReadOnlyList<string> canonicalUrls)
        {
            ReplaceCount++;
            State = CreateState(canonicalUrls);
            bool accepted = !RejectAfterMutation;
            RejectAfterMutation = false;
            return accepted;
        }

        public string Create(string playlistName, IReadOnlyList<string> canonicalUrls)
        {
            State = CreateState(canonicalUrls);
            return "created-playlist-url";
        }

        public bool Delete(string playlistUrl)
        {
            State = CreateState(Array.Empty<string>(), exists: false);
            return true;
        }
    }

    private sealed class MemoryPhone : IPhonePlaylistWriter
    {
        private PlaylistState backup = CreateState(
            Array.Empty<string>(),
            exists: false);

        public MemoryPhone(params string[] entries)
        {
            State = CreateState(entries, exists: true);
        }

        public PlaylistState State { get; set; }

        public bool FailReplace { get; set; }

        public bool DropReplacement { get; set; }

        public bool IgnoreDelete { get; set; }

        public Action? BeforeReplace { get; set; }

        public int ReplaceCount { get; private set; }

        public int RestoreCount { get; private set; }

        public int DeleteCount { get; private set; }

        public PlaylistState Read(string backingName) => State;

        public PlaylistBackup Backup(string backingName, Guid operationId)
        {
            backup = State;
            return new PlaylistBackup(backingName, "memory", State.Exists);
        }

        public void Replace(
            string backingName,
            IReadOnlyList<string> phonePaths,
            CancellationToken cancellationToken)
        {
            ReplaceCount++;
            BeforeReplace?.Invoke();
            cancellationToken.ThrowIfCancellationRequested();
            if (FailReplace)
            {
                throw new IOException("Simulated phone failure.");
            }

            State = DropReplacement
                ? CreateState(Array.Empty<string>(), exists: false)
                : CreateState(phonePaths);
        }

        public void Restore(PlaylistBackup ignored)
        {
            RestoreCount++;
            State = backup;
        }

        public void Delete(string backingName, CancellationToken cancellationToken)
        {
            DeleteCount++;
            cancellationToken.ThrowIfCancellationRequested();
            if (!IgnoreDelete)
            {
                State = CreateState(Array.Empty<string>(), exists: false);
            }
        }
    }

    private sealed class MemoryHistory : ISynchronizationHistory
    {
        public int StartedCount { get; private set; }

        public int CompletedCount { get; private set; }

        public int FailedCount { get; private set; }

        public int CommitPendingCount { get; private set; }

        public bool FailCompletion { get; set; }

        public void Started(SynchronizationPlan plan) => StartedCount++;

        public void Completed(
            SynchronizationPlan plan,
            PlaylistState musicBeeResult,
            PlaylistState phoneResult)
        {
            if (FailCompletion)
            {
                throw new IOException("Simulated history failure.");
            }

            CompletedCount++;
        }

        public void CommitPending(SynchronizationPlan plan, string details) =>
            CommitPendingCount++;

        public void Failed(SynchronizationPlan plan, string details) => FailedCount++;
    }

    private static PlaylistState CreateState(
        IEnumerable<string> entries,
        bool exists = true)
    {
        var list = entries.ToList();
        return new PlaylistState(
            exists,
            PlaylistChecksum.Compute(list),
            new ReadOnlyCollection<string>(list));
    }

    private static long CountRows(string databasePath, string table)
    {
        using var connection = new SqliteConnection(
            new SqliteConnectionStringBuilder { DataSource = databasePath }.ToString());
        connection.Open();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = "SELECT COUNT(*) FROM " + table + ";";
        return (long)(command.ExecuteScalar() ?? 0L);
    }
}
