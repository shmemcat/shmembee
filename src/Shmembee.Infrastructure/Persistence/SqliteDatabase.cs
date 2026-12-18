using System;
using System.Collections.Concurrent;
using System.IO;
using Microsoft.Data.Sqlite;

namespace Shmembee.Infrastructure.Persistence
{
    internal static class SqliteDatabase
    {
        private const int BusyTimeoutMilliseconds = 5000;
        private static readonly ConcurrentDictionary<string, object> PathLocks =
            new ConcurrentDictionary<string, object>(StringComparer.OrdinalIgnoreCase);
        private static readonly ConcurrentDictionary<string, int> MigratedVersions =
            new ConcurrentDictionary<string, int>(StringComparer.OrdinalIgnoreCase);

        public static string ValidateDatabasePath(string databasePath, string parameterName = "databasePath")
        {
            if (string.IsNullOrWhiteSpace(databasePath))
            {
                throw new ArgumentException("A database path is required.", parameterName);
            }

            string trimmed = databasePath.Trim();
            return IsInMemory(trimmed) ? trimmed : Path.GetFullPath(trimmed);
        }

        public static bool IsInMemory(string databasePath) =>
            string.Equals(databasePath, ":memory:", StringComparison.OrdinalIgnoreCase);

        public static string BuildConnectionString(string databasePath) =>
            new SqliteConnectionStringBuilder
            {
                DataSource = databasePath,
                Mode = SqliteOpenMode.ReadWriteCreate,
                ForeignKeys = true
            }.ToString();

        public static SqliteConnection OpenMigrated(string databasePath)
        {
            string normalized = ValidateDatabasePath(databasePath);
            EnsureMigrated(normalized);
            var connection = new SqliteConnection(BuildConnectionString(normalized));
            try
            {
                connection.Open();
                // WAL is persisted in the database header during migration; avoid re-issuing
                // PRAGMA journal_mode = WAL on every read connection to prevent write-lock contention.
                ConfigureConnection(connection, enableWal: false);
                return connection;
            }
            catch
            {
                connection.Dispose();
                throw;
            }
        }

        public static void EnsureMigrated(string normalizedDatabasePath)
        {
            if (!IsInMemory(normalizedDatabasePath)
                && MigratedVersions.TryGetValue(normalizedDatabasePath, out int cachedVersion)
                && cachedVersion >= DatabaseMigrator.LatestSchemaVersion
                && File.Exists(normalizedDatabasePath))
            {
                return;
            }

            object gate = PathLocks.GetOrAdd(normalizedDatabasePath, _ => new object());
            lock (gate)
            {
                if (!IsInMemory(normalizedDatabasePath)
                    && MigratedVersions.TryGetValue(normalizedDatabasePath, out int lockedVersion)
                    && lockedVersion >= DatabaseMigrator.LatestSchemaVersion
                    && File.Exists(normalizedDatabasePath))
                {
                    return;
                }

                int version = new DatabaseMigrator(normalizedDatabasePath).ApplyPending();
                if (!IsInMemory(normalizedDatabasePath))
                {
                    MigratedVersions[normalizedDatabasePath] = version;
                }
            }
        }

        public static void ConfigureConnection(SqliteConnection connection, bool enableWal)
        {
            using (SqliteCommand command = connection.CreateCommand())
            {
                command.CommandText = enableWal
                    ? "PRAGMA foreign_keys = ON; PRAGMA busy_timeout = " + BusyTimeoutMilliseconds + "; PRAGMA journal_mode = WAL;"
                    : "PRAGMA foreign_keys = ON; PRAGMA busy_timeout = " + BusyTimeoutMilliseconds + ";";
                command.ExecuteNonQuery();
            }
        }

        public static SqliteTransaction BeginImmediateTransaction(SqliteConnection connection) =>
            connection.BeginTransaction(deferred: false);
    }
}
