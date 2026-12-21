using Microsoft.Data.Sqlite;
using Shmembee.Application.Synchronization;
using Shmembee.Infrastructure.Persistence;

namespace Shmembee.Core.Tests;

public sealed class DatabaseMigratorTests : IDisposable
{
    private readonly string temporaryDirectory = Path.Combine(
        Path.GetTempPath(),
        "shmembee-tests",
        Guid.NewGuid().ToString("N"));

    [Fact]
    public void ApplyPendingCreatesVersionedSchemaIdempotently()
    {
        string databasePath = Path.Combine(temporaryDirectory, "state.db");
        var migrator = new DatabaseMigrator(databasePath);

        Assert.Equal(6, migrator.ApplyPending());
        Assert.Equal(6, migrator.ApplyPending());

        string[] expectedTables =
        {
            "accepted_sync_baseline_entries",
            "accepted_sync_baselines",
            "audio_sync_manifest",
            "peers",
            "pending_playlist_exports",
            "playlist_snapshot_entries",
            "playlist_snapshots",
            "playlists",
            "schema_migrations",
            "sync_operations",
            "track_aliases",
            "tracks"
        };

        var actualTables = new List<string>();
        using (var connection = new SqliteConnection(
            new SqliteConnectionStringBuilder { DataSource = databasePath }.ToString()))
        {
            connection.Open();
            using SqliteCommand command = connection.CreateCommand();
            command.CommandText = @"
SELECT name
FROM sqlite_master
WHERE type = 'table' AND name NOT LIKE 'sqlite_%'
ORDER BY name;";

            using SqliteDataReader reader = command.ExecuteReader();
            while (reader.Read())
            {
                actualTables.Add(reader.GetString(0));
            }
        }

        Assert.Equal(expectedTables, actualTables);
        Assert.Equal(6L, ReadScalarLong(databasePath, "PRAGMA user_version;"));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    public void ApplyPendingUpgradesExistingVersionedDatabasesAndPreservesRows(int initialVersion)
    {
        string databasePath = Path.Combine(temporaryDirectory, $"upgrade-v{initialVersion}.db");
        Directory.CreateDirectory(temporaryDirectory);
        SeedDatabaseAtVersion(databasePath, initialVersion);

        int upgraded = new DatabaseMigrator(databasePath).ApplyPending();

        Assert.Equal(DatabaseMigrator.LatestSchemaVersion, upgraded);
        Assert.Equal(6L, ReadScalarLong(databasePath, "PRAGMA user_version;"));
        Assert.Equal(1L, ReadScalarLong(databasePath, "SELECT COUNT(*) FROM sync_operations WHERE id = '11111111-1111-1111-1111-111111111111';"));

        if (initialVersion >= 3)
        {
            AcceptedBaseline? baseline = new AcceptedBaselineStore(databasePath).Load("legacy-pair");
            Assert.NotNull(baseline);
            Assert.Equal("mb-chk", baseline.MusicBeeChecksum);
            Assert.Equal("ph-chk", baseline.PhoneChecksum);
            Assert.Single(baseline.Tracks);
        }

        if (initialVersion >= 4)
        {
            Assert.True(new SynchronizationHistoryStore(databasePath).HasPendingExports());
        }

        // Verify post-upgrade writes succeed cleanly.
        var history = new SynchronizationHistoryStore(databasePath);
        var plan = new SynchronizationPlan(
            Guid.NewGuid(),
            "post-upgrade",
            "Post Upgrade",
            @"D:\Playlists\Post.m3u",
            "Post.m3u",
            true,
            PlaylistChecksum.Compute(["D:\\Music\\A.mp3"]),
            PlaylistChecksum.Compute(["Music/A.mp3"]),
            [new SynchronizationTrack("t1", @"D:\Music\A.mp3", "Music/A.mp3")]);
        history.Started(plan);
        history.Completed(
            plan,
            new PlaylistState(true, plan.ExpectedMusicBeeChecksum, [@"D:\Music\A.mp3"]),
            new PlaylistState(true, plan.ExpectedPhoneChecksum, ["Music/A.mp3"]));
        Assert.NotNull(new AcceptedBaselineStore(databasePath).Load("post-upgrade"));
    }

    [Fact]
    public void ApplyPendingRejectsNewerSchemaVersion()
    {
        string databasePath = Path.Combine(temporaryDirectory, "future.db");
        new DatabaseMigrator(databasePath).ApplyPending();
        ExecuteNonQuery(
            databasePath,
            "INSERT INTO schema_migrations(version, name, applied_utc) VALUES (99, 'future', '2026-01-01T00:00:00Z'); PRAGMA user_version = 99;");

        Assert.Throws<InvalidOperationException>(() => new DatabaseMigrator(databasePath).ApplyPending());
        Assert.Throws<InvalidOperationException>(() => new AcceptedBaselineStore(databasePath).Load("any"));
    }

    [Fact]
    public void OpenMigratedDetectsDatabaseReplacedWithOlderSchemaAtSamePath()
    {
        string databasePath = Path.Combine(temporaryDirectory, "replaced.db");
        string olderCopy = Path.Combine(temporaryDirectory, "older-v1.db");
        Directory.CreateDirectory(temporaryDirectory);

        // First open at v5 so any process-level cache is warm for databasePath.
        new DatabaseMigrator(databasePath).ApplyPending();
        Assert.False(new SynchronizationHistoryStore(databasePath).HasPendingExports());

        // Seed an older v1 DB and swap it into databasePath.
        SeedDatabaseAtVersion(olderCopy, 1);
        SqliteConnection.ClearAllPools();
        File.Copy(olderCopy, databasePath, overwrite: true);

        // Subsequent store read must detect PRAGMA user_version < LatestSchemaVersion and migrate.
        Assert.False(new SynchronizationHistoryStore(databasePath).HasPendingExports());
        Assert.Equal(6L, ReadScalarLong(databasePath, "PRAGMA user_version;"));
    }

    [Fact]
    public void InMemoryDatabasePathIsExplicitlyRejected()
    {
        Assert.Throws<ArgumentException>(() => new DatabaseMigrator(":memory:"));
        Assert.Throws<ArgumentException>(() => new AcceptedBaselineStore(":memory:"));
        Assert.Throws<ArgumentException>(() => new SynchronizationHistoryStore(":memory:"));
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        if (Directory.Exists(temporaryDirectory))
        {
            Directory.Delete(temporaryDirectory, recursive: true);
        }
    }

    private static void SeedDatabaseAtVersion(string databasePath, int version)
    {
        ExecuteNonQuery(
            databasePath,
            @"
CREATE TABLE schema_migrations (
    version INTEGER PRIMARY KEY NOT NULL,
    name TEXT NOT NULL,
    applied_utc TEXT NOT NULL
);
CREATE TABLE peers (id TEXT PRIMARY KEY NOT NULL, kind TEXT NOT NULL, display_name TEXT NOT NULL, created_utc TEXT NOT NULL);
CREATE TABLE tracks (id TEXT PRIMARY KEY NOT NULL, created_utc TEXT NOT NULL);
CREATE TABLE track_aliases (id INTEGER PRIMARY KEY AUTOINCREMENT, track_id TEXT NOT NULL REFERENCES tracks(id) ON DELETE CASCADE, peer_id TEXT NOT NULL REFERENCES peers(id) ON DELETE CASCADE, alias_kind TEXT NOT NULL, alias_value TEXT NOT NULL, provenance TEXT NOT NULL, approved_utc TEXT, UNIQUE(peer_id, alias_kind, alias_value));
CREATE TABLE playlists (id TEXT PRIMARY KEY NOT NULL, peer_id TEXT NOT NULL REFERENCES peers(id) ON DELETE CASCADE, display_name TEXT NOT NULL, backing_name TEXT, created_utc TEXT NOT NULL);
CREATE TABLE playlist_snapshots (id TEXT PRIMARY KEY NOT NULL, playlist_id TEXT NOT NULL REFERENCES playlists(id) ON DELETE CASCADE, revision INTEGER NOT NULL, source TEXT NOT NULL, checksum TEXT NOT NULL, captured_utc TEXT NOT NULL, accepted_utc TEXT, UNIQUE(playlist_id, revision));
CREATE TABLE playlist_snapshot_entries (snapshot_id TEXT NOT NULL REFERENCES playlist_snapshots(id) ON DELETE CASCADE, position INTEGER NOT NULL, occurrence_id TEXT NOT NULL, track_id TEXT REFERENCES tracks(id), source_value TEXT NOT NULL, PRIMARY KEY(snapshot_id, position));
CREATE TABLE sync_operations (id TEXT PRIMARY KEY NOT NULL, started_utc TEXT NOT NULL, completed_utc TEXT, status TEXT NOT NULL, details TEXT);
INSERT INTO schema_migrations(version, name, applied_utc) VALUES (1, 'initial state', '2026-01-01T00:00:00Z');
INSERT INTO sync_operations(id, started_utc, completed_utc, status, details) VALUES ('11111111-1111-1111-1111-111111111111', '2026-01-01T00:00:00Z', '2026-01-01T00:00:01Z', 'completed', 'seeded');");

        if (version >= 2)
        {
            ExecuteNonQuery(
                databasePath,
                @"
ALTER TABLE sync_operations ADD COLUMN playlist_id TEXT;
ALTER TABLE sync_operations ADD COLUMN phone_backup_location TEXT;
ALTER TABLE sync_operations ADD COLUMN expected_musicbee_checksum TEXT;
ALTER TABLE sync_operations ADD COLUMN expected_phone_checksum TEXT;
ALTER TABLE sync_operations ADD COLUMN verified_musicbee_checksum TEXT;
ALTER TABLE sync_operations ADD COLUMN verified_phone_checksum TEXT;
INSERT INTO schema_migrations(version, name, applied_utc) VALUES (2, 'transactional synchronization history', '2026-01-01T00:00:00Z');");
        }

        if (version >= 3)
        {
            ExecuteNonQuery(
                databasePath,
                @"
CREATE TABLE accepted_sync_baselines (playlist_id TEXT PRIMARY KEY NOT NULL, operation_id TEXT NOT NULL REFERENCES sync_operations(id), accepted_utc TEXT NOT NULL, musicbee_checksum TEXT NOT NULL, phone_checksum TEXT NOT NULL);
CREATE TABLE accepted_sync_baseline_entries (playlist_id TEXT NOT NULL REFERENCES accepted_sync_baselines(playlist_id) ON DELETE CASCADE, position INTEGER NOT NULL, track_id TEXT NOT NULL, musicbee_url TEXT NOT NULL, phone_path TEXT NOT NULL, PRIMARY KEY(playlist_id, position));
INSERT INTO accepted_sync_baselines(playlist_id, operation_id, accepted_utc, musicbee_checksum, phone_checksum) VALUES ('legacy-pair', '11111111-1111-1111-1111-111111111111', '2026-01-01T00:00:01Z', 'mb-chk', 'ph-chk');
INSERT INTO accepted_sync_baseline_entries(playlist_id, position, track_id, musicbee_url, phone_path) VALUES ('legacy-pair', 0, 't1', 'D:\Music\Legacy.mp3', 'Music/Legacy.mp3');
INSERT INTO schema_migrations(version, name, applied_utc) VALUES (3, 'accepted synchronization baselines', '2026-01-01T00:00:00Z');");
        }

        if (version >= 4)
        {
            ExecuteNonQuery(
                databasePath,
                @"
CREATE TABLE pending_playlist_exports (musicbee_url TEXT NOT NULL, phone_backing_name TEXT NOT NULL, payload TEXT NOT NULL, PRIMARY KEY(musicbee_url, phone_backing_name));
INSERT INTO pending_playlist_exports(musicbee_url, phone_backing_name, payload) VALUES ('D:\Playlists\Old.m3u', 'Old.m3u', '{}');
INSERT INTO schema_migrations(version, name, applied_utc) VALUES (4, 'exports awaiting manual phone transfer', '2026-01-01T00:00:00Z');");
        }

        if (version >= 5)
        {
            ExecuteNonQuery(
                databasePath,
                @"
CREATE INDEX IF NOT EXISTS ix_sync_operations_started_utc ON sync_operations(started_utc DESC, id DESC);
CREATE INDEX IF NOT EXISTS ix_accepted_sync_baselines_operation_id ON accepted_sync_baselines(operation_id);
INSERT INTO schema_migrations(version, name, applied_utc) VALUES (5, 'history and baseline indexes', '2026-01-01T00:00:00Z');");
        }
    }

    private static void ExecuteNonQuery(string databasePath, string sql)
    {
        using var connection = new SqliteConnection(
            new SqliteConnectionStringBuilder { DataSource = databasePath }.ToString());
        connection.Open();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }

    private static long ReadScalarLong(string databasePath, string sql)
    {
        using var connection = new SqliteConnection(
            new SqliteConnectionStringBuilder { DataSource = databasePath }.ToString());
        connection.Open();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = sql;
        return Convert.ToInt64(command.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture);
    }
}
