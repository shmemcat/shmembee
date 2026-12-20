using Microsoft.Data.Sqlite;
using Shmembee.Application.Ports;
using Shmembee.Application.Synchronization;
using Shmembee.Infrastructure.Persistence;
using Shmembee.Infrastructure.Playlists;
using Shmembee.Infrastructure.Settings;

#pragma warning disable CA1707
namespace Shmembee.Core.Tests;

public sealed class Phase4BackendTests : IDisposable
{
    private readonly string temporaryDirectory =
        Path.Combine(Path.GetTempPath(), "shmembee-phase4-" + Guid.NewGuid().ToString("N"));

    [Fact]
    public void MissingSettingsUseConservativeDefaults()
    {
        DesktopSettings settings = new DesktopSettingsStore(
            Path.Combine(temporaryDirectory, "settings.json")).Load();

        Assert.Equal("MLE S24U", settings.DeviceName);
        Assert.Equal("gmmp/playlists", settings.PlaylistFolder);
        Assert.Equal("Music", settings.PhoneMediaFolder);
        Assert.Equal(
            @"D:\My Documents\Shmembee",
            settings.PostSyncBackupPath);
        Assert.Empty(settings.PlaylistAssociations);
    }

    [Fact]
    public void SettingsRoundTripAndRejectUnsafeAndCaseDuplicateAssociations()
    {
        string path = Path.Combine(temporaryDirectory, "settings.json");
        var store = new DesktopSettingsStore(path);
        store.Save(new DesktopSettings
        {
            DeviceName = " Phone ",
            PlaylistFolder = @"custom\playlists",
            PhoneMediaFolder = @"Audio\Synced",
            PostSyncBackupPath = @" D:\Playlist Archives ",
            PlaylistAssociations =
            [
                new("playlist-1", "Road.m3u8"),
                new("PLAYLIST-1", "Duplicate.m3u"),
                new("playlist-2", "../unsafe.m3u"),
                new("playlist-3", "not-a-playlist.txt"),
                new("playlist-4", "CON.m3u"),
                new("playlist-5", ".m3u")
            ]
        });

        DesktopSettings loaded = store.Load();
        Assert.Equal("Phone", loaded.DeviceName);
        Assert.Equal("custom/playlists", loaded.PlaylistFolder);
        Assert.Equal("Audio/Synced", loaded.PhoneMediaFolder);
        Assert.Equal(@"D:\Playlist Archives", loaded.PostSyncBackupPath);
        PlaylistAssociation association = Assert.Single(loaded.PlaylistAssociations);
        Assert.Equal("playlist-1", association.PlaylistId);
        Assert.Equal("Road.m3u8", association.PhoneBackingName);
    }

    [Fact]
    public void LegacySettingsJsonWithRemovedStorageNameStillLoadsCleanly()
    {
        Directory.CreateDirectory(temporaryDirectory);
        string path = Path.Combine(temporaryDirectory, "settings.json");
        File.WriteAllText(
            path,
            "{\"DeviceName\":\"Legacy Phone\",\"StorageName\":\"Internal storage\",\"PlaylistFolder\":\"gmmp/playlists\",\"TimeoutSeconds\":120}");

        DesktopSettings settings = new DesktopSettingsStore(path).Load(out string? quarantined);

        Assert.Null(quarantined);
        Assert.Equal("Legacy Phone", settings.DeviceName);
        Assert.Equal(120, settings.TimeoutSeconds);
    }

    [Fact]
    public void InvalidSettingsJsonQuarantinesCorruptFileAndFallsBackToDefaults()
    {
        Directory.CreateDirectory(temporaryDirectory);
        string path = Path.Combine(temporaryDirectory, "settings.json");
        File.WriteAllText(path, "{ invalid");

        var store = new DesktopSettingsStore(path);
        DesktopSettings settings = store.Load(out string? quarantined);

        Assert.Equal(DesktopSettings.DefaultDeviceName, settings.DeviceName);
        Assert.NotNull(quarantined);
        Assert.Equal(quarantined, store.LastQuarantinedCorruptPath);
        Assert.True(File.Exists(quarantined));
        Assert.False(File.Exists(path));
        Assert.Single(Directory.GetFiles(temporaryDirectory, "settings.json.corrupt-*"));
    }

    [Theory]
    [InlineData(".")]
    [InlineData("Music/./Synced")]
    [InlineData("Music:Synced")]
    [InlineData("../Music")]
    public void UnsafePhoneMediaFoldersFallBackToDefault(string folder)
    {
        string path = Path.Combine(temporaryDirectory, "settings.json");
        var store = new DesktopSettingsStore(path);
        store.Save(new DesktopSettings { PhoneMediaFolder = folder });

        DesktopSettings loaded = store.Load();

        Assert.Equal(DesktopSettings.DefaultPhoneMediaFolder, loaded.PhoneMediaFolder);
    }

    [Fact]
    public void PostSyncBackupWritesAllRawPlaylistsIntoTimestampedDirectory()
    {
        DateTimeOffset timestamp = new(2026, 8, 1, 16, 32, 45, TimeSpan.FromHours(-7));
        string root = Path.Combine(temporaryDirectory, "post-sync");
        var backup = new PostSyncPlaylistBackup(
            new SnapshotReader(
            [
                new PhonePlaylistContent("1", "Road.m3u", [1, 2, 3]),
                new PhonePlaylistContent("2", "Mix.M3U8", [4, 5])
            ]),
            root,
            () => timestamp);

        string first = backup.Create();
        string second = backup.Create();

        string mobileBackupRoot = Path.Combine(root, "Backups", "Mobile Playlist Backups");
        Assert.Equal(Path.Combine(mobileBackupRoot, "2026-08-01 16-32-45"), first);
        Assert.Equal(Path.Combine(mobileBackupRoot, "2026-08-01 16-32-45-02"), second);
        Assert.Equal(new byte[] { 1, 2, 3 }, File.ReadAllBytes(Path.Combine(first, "Road.m3u")));
        Assert.Equal(new byte[] { 4, 5 }, File.ReadAllBytes(Path.Combine(first, "Mix.M3U8")));
    }

    [Fact]
    public void MusicBeeBackupWritesPlaylistsIntoDateAndTimeDirectories()
    {
        DateTimeOffset timestamp = new(2026, 8, 3, 11, 30, 45, TimeSpan.FromHours(-7));
        string root = Path.Combine(temporaryDirectory, "post-sync");
        var backup = new MusicBeePlaylistBackup(
            () =>
            [
                new MusicPlaylist(
                    "playlist-1",
                    "Road: Mix",
                    [@"D:\Music\Artist\First.mp3", @"D:\Music\Artist\Second.mp3"]),
                new MusicPlaylist(
                    "playlist-2",
                    "Road: Mix",
                    [@"E:\Audio\Third.flac"])
            ],
            root,
            () => timestamp);

        string first = backup.Create();
        string second = backup.Create();

        string dateDirectory = Path.Combine(root, "MusicBee Playlists", "2026-08-03");
        Assert.Equal(Path.Combine(dateDirectory, "11-30-45"), first);
        Assert.Equal(Path.Combine(dateDirectory, "11-30-45-02"), second);
        string[] files = Directory.GetFiles(first)
            .Select(Path.GetFileName)
            .OrderBy(name => name)
            .ToArray()!;
        Assert.Equal(["Road_ Mix-02.m3u", "Road_ Mix.m3u"], files);
        Assert.Equal(
            "D:\\Music\\Artist\\First.mp3\nD:\\Music\\Artist\\Second.mp3\n",
            File.ReadAllText(Path.Combine(first, "Road_ Mix.m3u")));
        Assert.Equal(
            "E:\\Audio\\Third.flac\n",
            File.ReadAllText(Path.Combine(first, "Road_ Mix-02.m3u")));
    }

    [Fact]
    public void HistoryListsNewestFirstAndReturnsDetail()
    {
        string databasePath = Path.Combine(temporaryDirectory, "history.db");
        var history = new SynchronizationHistoryStore(databasePath);
        SynchronizationPlan first = Plan(Guid.NewGuid(), "first");
        SynchronizationPlan second = Plan(Guid.NewGuid(), "second");
        history.Started(first);
        history.Failed(first, "failure detail");
        history.Started(second);

        IReadOnlyList<SynchronizationHistoryListItem> items = history.List();
        SynchronizationHistoryDetail? detail = history.Get(first.OperationId);

        Assert.Equal(2, items.Count);
        Assert.Equal(second.OperationId, items[0].OperationId);
        Assert.NotNull(detail);
        Assert.Equal("failed", detail.Status);
        Assert.Equal("failure detail", detail.Details);
        Assert.Equal("musicbee-checksum", detail.ExpectedMusicBeeChecksum);
        Assert.Null(history.Get(Guid.NewGuid()));
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        if (Directory.Exists(temporaryDirectory))
        {
            Directory.Delete(temporaryDirectory, recursive: true);
        }
    }

    private static SynchronizationPlan Plan(Guid operationId, string playlistId) =>
        new(
            operationId,
            playlistId,
            playlistId,
            "musicbee://" + playlistId,
            playlistId + ".m3u",
            false,
            "musicbee-checksum",
            "phone-checksum",
            Array.Empty<SynchronizationTrack>());

    private sealed class SnapshotReader : IPhonePlaylistSnapshotReader
    {
        private readonly IReadOnlyList<PhonePlaylistContent> playlists;

        public SnapshotReader(IReadOnlyList<PhonePlaylistContent> playlists)
        {
            this.playlists = playlists;
        }

        public IReadOnlyList<PhonePlaylistContent> ReadPlaylistSnapshot() => playlists;
    }
}
