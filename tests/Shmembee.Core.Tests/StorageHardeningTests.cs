using Microsoft.Data.Sqlite;
using Shmembee.Application.Ports;
using Shmembee.Application.Synchronization;
using Shmembee.Infrastructure.Persistence;
using Shmembee.Infrastructure.Playlists;
using Shmembee.Infrastructure.Settings;

namespace Shmembee.Core.Tests;

public sealed class StorageHardeningTests : IDisposable
{
    private readonly string root = Path.Combine(
        Path.GetTempPath(),
        "shmembee-storage-" + Guid.NewGuid().ToString("N"));

    [Fact]
    public void ManualTrackMatchStoreRoundTripsRemovesAndRecoversFromCorruptJson()
    {
        Directory.CreateDirectory(root);
        string path = Path.Combine(root, "manual-track-matches.json");
        var store = new ManualTrackMatchStore(path);

        store.Save("/storage/emulated/0/Music/Artist/Song.mp3", @"D:\Music\Artist\Song.flac");
        Assert.Equal(@"D:\Music\Artist\Song.flac", store.Load()["Music/Artist/Song.mp3"]);

        Assert.True(store.Remove("Music/Artist/Song.mp3"));
        Assert.False(store.Remove("Music/Artist/Song.mp3"));
        Assert.Empty(store.Load());

        File.WriteAllText(path, "{ broken json");
        Assert.Empty(store.Load());
        Assert.Single(Directory.GetFiles(root, "manual-track-matches.json.corrupt-*"));
    }

    [Fact]
    public void MusicBeePlaylistBackupHandlesReservedDeviceNamesAndLongTitles()
    {
        string longName = new string('A', 220);
        var backup = new MusicBeePlaylistBackup(
            () =>
            [
                new MusicPlaylist("1", "CON", [@"D:\Music\One.mp3"]),
                new MusicPlaylist("2", "aux", [@"D:\Music\Two.mp3"]),
                new MusicPlaylist("3", longName, [@"D:\Music\Three.mp3"])
            ],
            root,
            () => new DateTimeOffset(2026, 8, 5, 10, 0, 0, TimeSpan.Zero));

        string created = backup.Create();
        string[] files = Directory.GetFiles(created).Select(Path.GetFileName).OrderBy(n => n).ToArray()!;
        Assert.Contains("_CON.m3u", files);
        Assert.Contains("_aux.m3u", files);
        Assert.All(files, name => Assert.True(name.Length <= 88));
    }

    [Fact]
    public void FileSystemPhonePlaylistWriterRejectsSubdirectoriesAndSkipsEmptyBackupFolders()
    {
        string exportDir = Path.Combine(root, "exports");
        string backupDir = Path.Combine(root, "backups");
        var writer = new FileSystemPhonePlaylistWriter(exportDir, backupDir);

        Assert.Throws<ArgumentException>(() => writer.Read("sub/mix.m3u"));
        Assert.Throws<ArgumentException>(() => writer.Read("CON.m3u"));
        Assert.Throws<ArgumentException>(() => writer.Read(".m3u"));
        Assert.Throws<ArgumentException>(() => writer.Read("not-a-playlist.txt"));

        PlaylistBackup missing = writer.Backup("Mix.m3u", Guid.NewGuid());
        Assert.False(missing.Existed);
        Assert.False(Directory.Exists(backupDir));
    }

    [Fact]
    public void DesktopSettingsRejectsDotDotAndEmptyFolderSegments()
    {
        string path = Path.Combine(root, "settings.json");
        var store = new DesktopSettingsStore(path);
        DesktopSettings saved = store.Save(new DesktopSettings
        {
            PlaylistFolder = "..",
            PhoneMediaFolder = "Music//Broken"
        });

        Assert.Equal(DesktopSettings.DefaultPlaylistFolder, saved.PlaylistFolder);
        Assert.Equal(DesktopSettings.DefaultPhoneMediaFolder, saved.PhoneMediaFolder);
    }

    [Fact]
    public void SynchronizationHistoryConfirmExportMatchesCaseInsensitivelyAndHandlesCorruptPayload()
    {
        string dbPath = Path.Combine(root, "state.db");
        var history = new SynchronizationHistoryStore(dbPath, exportsOnly: true);
        var musicState = new PlaylistState(true, PlaylistChecksum.Compute(["D:\\Music\\A.mp3"]), ["D:\\Music\\A.mp3"]);
        var phoneState = new PlaylistState(true, PlaylistChecksum.Compute(["Music/A.mp3"]), ["Music/A.mp3"]);
        var plan = new SynchronizationPlan(
            Guid.NewGuid(),
            "pair-1",
            "Mix",
            @"D:\Playlists\Mix.m3u",
            "Mix.m3u",
            true,
            musicState.Checksum,
            phoneState.Checksum,
            [new SynchronizationTrack("D:\\Music\\A.mp3", "D:\\Music\\A.mp3", "Music/A.mp3")]);

        history.Started(plan);
        history.Completed(plan, musicState, phoneState);

        Assert.True(history.ConfirmExport(
            @"d:\playlists\mix.m3u",
            "MIX.M3U",
            "pair-2",
            musicState,
            phoneState));
        Assert.NotNull(new AcceptedBaselineStore(dbPath).Load("pair-2"));

        using (var conn = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = dbPath }.ToString()))
        {
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "INSERT INTO pending_playlist_exports(musicbee_url, phone_backing_name, payload) VALUES ('mb-bad', 'Bad.m3u', '{corrupt');";
            cmd.ExecuteNonQuery();
        }

        Assert.False(history.ConfirmExport("mb-bad", "Bad.m3u", "pair-bad", musicState, phoneState));

        // Partial payload missing Name/MusicBeeUrl/PhoneBackingName must be cleaned up, not throw.
        using (var conn = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = dbPath }.ToString()))
        {
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "INSERT INTO pending_playlist_exports(musicbee_url, phone_backing_name, payload) VALUES ('mb-partial', 'Partial.m3u', '{\"OperationId\":\"" + Guid.NewGuid().ToString("D") + "\",\"MusicBeeChecksum\":\"" + musicState.Checksum + "\",\"PhoneChecksum\":\"" + phoneState.Checksum + "\"}');";
            cmd.ExecuteNonQuery();
        }

        Assert.False(history.ConfirmExport("mb-partial", "Partial.m3u", "pair-partial", musicState, phoneState));
        Assert.False(history.HasPendingExports());

        // Orphaned payload referencing a missing sync_operations row must also be cleaned up cleanly.
        using (var conn = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = dbPath }.ToString()))
        {
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "INSERT INTO pending_playlist_exports(musicbee_url, phone_backing_name, payload) VALUES ('mb-orphan', 'Orphan.m3u', '{\"OperationId\":\"" + Guid.NewGuid().ToString("D") + "\",\"Name\":\"Orphan\",\"MusicBeeUrl\":\"mb-orphan\",\"PhoneBackingName\":\"Orphan.m3u\",\"MusicBeeChecksum\":\"" + musicState.Checksum + "\",\"PhoneChecksum\":\"" + phoneState.Checksum + "\",\"Tracks\":[]}');";
            cmd.ExecuteNonQuery();
        }

        Assert.False(history.ConfirmExport("mb-orphan", "Orphan.m3u", "pair-orphan", musicState, phoneState));
        Assert.False(history.HasPendingExports());
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        if (Directory.Exists(root))
        {
            Directory.Delete(root, recursive: true);
        }
    }
}
