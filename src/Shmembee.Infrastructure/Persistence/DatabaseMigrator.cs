using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using Microsoft.Data.Sqlite;

namespace Shmembee.Infrastructure.Persistence
{
    public sealed class DatabaseMigrator
    {
        public const int LatestSchemaVersion = 6;

        private static readonly IReadOnlyList<Migration> Migrations = new[]
        {
            new Migration(
                1,
                "initial state",
                @"
CREATE TABLE peers (
    id TEXT PRIMARY KEY NOT NULL,
    kind TEXT NOT NULL,
    display_name TEXT NOT NULL,
    created_utc TEXT NOT NULL
);

CREATE TABLE tracks (
    id TEXT PRIMARY KEY NOT NULL,
    created_utc TEXT NOT NULL
);

CREATE TABLE track_aliases (
    id INTEGER PRIMARY KEY AUTOINCREMENT,
    track_id TEXT NOT NULL REFERENCES tracks(id) ON DELETE CASCADE,
    peer_id TEXT NOT NULL REFERENCES peers(id) ON DELETE CASCADE,
    alias_kind TEXT NOT NULL,
    alias_value TEXT NOT NULL,
    provenance TEXT NOT NULL,
    approved_utc TEXT,
    UNIQUE(peer_id, alias_kind, alias_value)
);

CREATE TABLE playlists (
    id TEXT PRIMARY KEY NOT NULL,
    peer_id TEXT NOT NULL REFERENCES peers(id) ON DELETE CASCADE,
    display_name TEXT NOT NULL,
    backing_name TEXT,
    created_utc TEXT NOT NULL
);

CREATE TABLE playlist_snapshots (
    id TEXT PRIMARY KEY NOT NULL,
    playlist_id TEXT NOT NULL REFERENCES playlists(id) ON DELETE CASCADE,
    revision INTEGER NOT NULL,
    source TEXT NOT NULL,
    checksum TEXT NOT NULL,
    captured_utc TEXT NOT NULL,
    accepted_utc TEXT,
    UNIQUE(playlist_id, revision)
);

CREATE TABLE playlist_snapshot_entries (
    snapshot_id TEXT NOT NULL REFERENCES playlist_snapshots(id) ON DELETE CASCADE,
    position INTEGER NOT NULL,
    occurrence_id TEXT NOT NULL,
    track_id TEXT REFERENCES tracks(id),
    source_value TEXT NOT NULL,
    PRIMARY KEY(snapshot_id, position)
);

CREATE TABLE sync_operations (
    id TEXT PRIMARY KEY NOT NULL,
    started_utc TEXT NOT NULL,
    completed_utc TEXT,
    status TEXT NOT NULL,
    details TEXT
);

CREATE INDEX ix_track_aliases_track_id ON track_aliases(track_id);
CREATE INDEX ix_playlists_peer_id ON playlists(peer_id);
CREATE INDEX ix_playlist_snapshots_playlist_id
    ON playlist_snapshots(playlist_id, revision);
"),
            new Migration(
                2,
                "transactional synchronization history",
                @"
ALTER TABLE sync_operations ADD COLUMN playlist_id TEXT;
ALTER TABLE sync_operations ADD COLUMN phone_backup_location TEXT;
ALTER TABLE sync_operations ADD COLUMN expected_musicbee_checksum TEXT;
ALTER TABLE sync_operations ADD COLUMN expected_phone_checksum TEXT;
ALTER TABLE sync_operations ADD COLUMN verified_musicbee_checksum TEXT;
ALTER TABLE sync_operations ADD COLUMN verified_phone_checksum TEXT;
"),
            new Migration(
                3,
                "accepted synchronization baselines",
                @"
CREATE TABLE accepted_sync_baselines (
    playlist_id TEXT PRIMARY KEY NOT NULL,
    operation_id TEXT NOT NULL REFERENCES sync_operations(id),
    accepted_utc TEXT NOT NULL,
    musicbee_checksum TEXT NOT NULL,
    phone_checksum TEXT NOT NULL
);

CREATE TABLE accepted_sync_baseline_entries (
    playlist_id TEXT NOT NULL REFERENCES accepted_sync_baselines(playlist_id)
        ON DELETE CASCADE,
    position INTEGER NOT NULL,
    track_id TEXT NOT NULL,
    musicbee_url TEXT NOT NULL,
    phone_path TEXT NOT NULL,
    PRIMARY KEY(playlist_id, position)
);
"),
            new Migration(
                4,
                "exports awaiting manual phone transfer",
                @"
CREATE TABLE pending_playlist_exports (
    musicbee_url TEXT NOT NULL,
    phone_backing_name TEXT NOT NULL,
    payload TEXT NOT NULL,
    PRIMARY KEY(musicbee_url, phone_backing_name)
);
"),
            new Migration(
                5,
                "history and baseline indexes",
                @"
CREATE INDEX IF NOT EXISTS ix_sync_operations_started_utc
    ON sync_operations(started_utc DESC, id DESC);
CREATE INDEX IF NOT EXISTS ix_accepted_sync_baselines_operation_id
    ON accepted_sync_baselines(operation_id);
"),
            new Migration(
                6,
                "audio library sync manifest",
                @"
CREATE TABLE IF NOT EXISTS audio_sync_manifest (
    pc_path TEXT PRIMARY KEY NOT NULL,
    phone_relative_path TEXT NOT NULL,
    pc_size_bytes INTEGER NOT NULL,
    pc_mtime_utc_ticks INTEGER NOT NULL,
    phone_size_bytes INTEGER NOT NULL,
    phone_mtime_epoch INTEGER NOT NULL,
    max_artwork_px INTEGER NOT NULL,
    updated_utc TEXT NOT NULL
);
CREATE INDEX IF NOT EXISTS ix_audio_sync_manifest_phone_path
    ON audio_sync_manifest(phone_relative_path);
")
        };

        private readonly string databasePath;
        private readonly string connectionString;

        public DatabaseMigrator(string databasePath)
        {
            this.databasePath = SqliteDatabase.ValidateDatabasePath(databasePath);
            string? directory = Path.GetDirectoryName(this.databasePath);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            connectionString = SqliteDatabase.BuildConnectionString(this.databasePath);
        }

        public int ApplyPending()
        {
            using (var connection = new SqliteConnection(connectionString))
            {
                connection.Open();
                SqliteDatabase.ConfigureConnection(connection, enableWal: true);
                using (SqliteTransaction transaction =
                    SqliteDatabase.BeginImmediateTransaction(connection))
                {
                    EnsureMigrationTable(connection, transaction);
                    int currentVersion = GetCurrentVersion(connection, transaction);
                    if (currentVersion > LatestSchemaVersion)
                    {
                        throw new InvalidOperationException(
                            "Database schema version " + currentVersion
                                + " is newer than supported version "
                                + LatestSchemaVersion + ".");
                    }

                    foreach (Migration migration in Migrations)
                    {
                        if (migration.Version <= currentVersion)
                        {
                            continue;
                        }

                        ApplyMigration(connection, transaction, migration);
                        currentVersion = migration.Version;
                    }

                    SetUserVersion(connection, transaction, currentVersion);
                    transaction.Commit();
                    return currentVersion;
                }
            }
        }

        private static void SetUserVersion(
            SqliteConnection connection,
            SqliteTransaction transaction,
            int version)
        {
            using (SqliteCommand command = connection.CreateCommand())
            {
                command.Transaction = transaction;
                command.CommandText = "PRAGMA user_version = "
                    + version.ToString(CultureInfo.InvariantCulture) + ";";
                command.ExecuteNonQuery();
            }
        }

        private static void EnsureMigrationTable(
            SqliteConnection connection,
            SqliteTransaction transaction)
        {
            using (SqliteCommand command = connection.CreateCommand())
            {
                command.Transaction = transaction;
                command.CommandText = @"
CREATE TABLE IF NOT EXISTS schema_migrations (
    version INTEGER PRIMARY KEY NOT NULL,
    name TEXT NOT NULL,
    applied_utc TEXT NOT NULL
);";
                command.ExecuteNonQuery();
            }
        }

        private static int GetCurrentVersion(
            SqliteConnection connection,
            SqliteTransaction transaction)
        {
            using (SqliteCommand command = connection.CreateCommand())
            {
                command.Transaction = transaction;
                command.CommandText = "SELECT COALESCE(MAX(version), 0) FROM schema_migrations;";
                return Convert.ToInt32(
                    command.ExecuteScalar(),
                    CultureInfo.InvariantCulture);
            }
        }

        private static void ApplyMigration(
            SqliteConnection connection,
            SqliteTransaction transaction,
            Migration migration)
        {
            using (SqliteCommand schemaCommand = connection.CreateCommand())
            {
                schemaCommand.Transaction = transaction;
                schemaCommand.CommandText = migration.Sql;
                schemaCommand.ExecuteNonQuery();
            }

            using (SqliteCommand recordCommand = connection.CreateCommand())
            {
                recordCommand.Transaction = transaction;
                recordCommand.CommandText = @"
INSERT INTO schema_migrations(version, name, applied_utc)
VALUES ($version, $name, $appliedUtc);";
                recordCommand.Parameters.AddWithValue("$version", migration.Version);
                recordCommand.Parameters.AddWithValue("$name", migration.Name);
                recordCommand.Parameters.AddWithValue(
                    "$appliedUtc",
                    DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture));
                recordCommand.ExecuteNonQuery();
            }
        }

        private sealed class Migration
        {
            public Migration(int version, string name, string sql)
            {
                Version = version;
                Name = name;
                Sql = sql;
            }

            public int Version { get; }

            public string Name { get; }

            public string Sql { get; }
        }
    }
}
