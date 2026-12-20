using System;
using System.Collections.Concurrent;
using System.Globalization;
using System.IO;
using Microsoft.Data.Sqlite;

namespace Shmembee.Infrastructure.Persistence
{
    internal static class SqliteDatabase
    {
        private const int BusyTimeoutMilliseconds = 5000;
        private static readonly ConcurrentDictionary<string, object> PathLocks =
            new ConcurrentDictionary<string, object>(StringComparer.OrdinalIgnoreCase);

        public static string ValidateDatabasePath(string databasePath, string parameterName = "databasePath")
        {
            if (string.IsNullOrWhiteSpace(databasePath))
            {
                throw new ArgumentException("A database path is required.", parameterName);
            }

            string trimmed = databasePath.Trim();
            if (string.Equals(trimmed, ":memory:", StringComparison.OrdinalIgnoreCase))
            {
                throw new ArgumentException(
                    "In-memory ':memory:' SQLite paths are not supported across per-operation connections.",
                    parameterName);
            }

            return Path.GetFullPath(trimmed);
        }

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
            if (!File.Exists(normalized))
            {
                EnsureMigrated(normalized);
            }

            SqliteConnection connection = OpenConfigured(normalized);
            try
            {
                int userVersion = ReadUserVersion(connection);
                if (userVersion == DatabaseMigrator.LatestSchemaVersion)
                {
                    return connection;
                }

                if (userVersion > DatabaseMigrator.LatestSchemaVersion)
                {
                    throw new InvalidOperationException(
                        "Database schema version " + userVersion
                            + " is newer than supported version "
                            + DatabaseMigrator.LatestSchemaVersion + ".");
                }
            }
            catch
            {
                connection.Dispose();
                throw;
            }

            connection.Dispose();
            EnsureMigrated(normalized);
            return OpenConfigured(normalized);
        }

        public static void EnsureMigrated(string normalizedDatabasePath)
        {
            object gate = PathLocks.GetOrAdd(normalizedDatabasePath, _ => new object());
            lock (gate)
            {
                _ = new DatabaseMigrator(normalizedDatabasePath).ApplyPending();
            }
        }

        public static void ConfigureConnection(SqliteConnection connection, bool enableWal)
        {
            using (SqliteCommand command = connection.CreateCommand())
            {
                command.CommandText = enableWal
                    ? "PRAGMA busy_timeout = " + BusyTimeoutMilliseconds + "; PRAGMA journal_mode = WAL;"
                    : "PRAGMA busy_timeout = " + BusyTimeoutMilliseconds + ";";
                command.ExecuteNonQuery();
            }
        }

        public static SqliteTransaction BeginImmediateTransaction(SqliteConnection connection) =>
            connection.BeginTransaction(deferred: false);

        private static SqliteConnection OpenConfigured(string normalized)
        {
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

        private static int ReadUserVersion(SqliteConnection connection)
        {
            using (SqliteCommand command = connection.CreateCommand())
            {
                command.CommandText = "PRAGMA user_version;";
                object? scalar = command.ExecuteScalar();
                return scalar == null ? 0 : Convert.ToInt32(scalar, CultureInfo.InvariantCulture);
            }
        }
    }
}
