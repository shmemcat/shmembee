using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Microsoft.Data.Sqlite;
using Shmembee.Application.Ports;
using Shmembee.Core.AudioSync;

namespace Shmembee.Infrastructure.Persistence
{
    /// <summary>
    /// Durable SQLite manifest recording the last synced PC and phone file fingerprints
    /// for incremental audio sync, zero-copy rename detection, and first-run baseline adoption.
    /// </summary>
    public sealed class AudioSyncManifestStore : IAudioSyncManifestStore
    {
        private readonly string connectionString;

        public AudioSyncManifestStore(string databasePath)
        {
            string validated = SqliteDatabase.ValidateDatabasePath(databasePath);
            new DatabaseMigrator(validated).ApplyPending();
            connectionString = SqliteDatabase.BuildConnectionString(validated);
        }

        public IReadOnlyList<AudioSyncManifestEntry> LoadAll()
        {
            var entries = new List<AudioSyncManifestEntry>();
            using (var connection = new SqliteConnection(connectionString))
            {
                connection.Open();
                SqliteDatabase.ConfigureConnection(connection, enableWal: true);
                using (SqliteCommand command = connection.CreateCommand())
                {
                    command.CommandText = @"
SELECT pc_path,
       phone_relative_path,
       pc_size_bytes,
       pc_mtime_utc_ticks,
       phone_size_bytes,
       phone_mtime_epoch,
       max_artwork_px,
       updated_utc
FROM audio_sync_manifest;";
                    using (SqliteDataReader reader = command.ExecuteReader())
                    {
                        while (reader.Read())
                        {
                            string pcPath = reader.GetString(0);
                            string phoneRel = reader.GetString(1);
                            long pcSize = reader.GetInt64(2);
                            long pcTicks = reader.GetInt64(3);
                            long phoneSize = reader.GetInt64(4);
                            long phoneMtime = reader.GetInt64(5);
                            int maxArt = reader.GetInt32(6);
                            string rawUtc = reader.GetString(7);
                            DateTimeOffset updatedUtc = DateTimeOffset.TryParse(
                                rawUtc,
                                CultureInfo.InvariantCulture,
                                DateTimeStyles.RoundtripKind,
                                out DateTimeOffset parsed)
                                ? parsed
                                : DateTimeOffset.UtcNow;
                            entries.Add(new AudioSyncManifestEntry(
                                pcPath,
                                phoneRel,
                                pcSize,
                                pcTicks,
                                phoneSize,
                                phoneMtime,
                                maxArt,
                                updatedUtc));
                        }
                    }
                }
            }

            return entries;
        }

        public void UpsertBatch(IEnumerable<AudioSyncManifestEntry> entries)
        {
            if (entries == null)
            {
                throw new ArgumentNullException(nameof(entries));
            }

            List<AudioSyncManifestEntry> list = entries.ToList();
            if (list.Count == 0)
            {
                return;
            }

            using (var connection = new SqliteConnection(connectionString))
            {
                connection.Open();
                SqliteDatabase.ConfigureConnection(connection, enableWal: true);
                using (SqliteTransaction transaction =
                    SqliteDatabase.BeginImmediateTransaction(connection))
                {
                    using (SqliteCommand command = connection.CreateCommand())
                    {
                        command.Transaction = transaction;
                        command.CommandText = @"
INSERT INTO audio_sync_manifest(
    pc_path,
    phone_relative_path,
    pc_size_bytes,
    pc_mtime_utc_ticks,
    phone_size_bytes,
    phone_mtime_epoch,
    max_artwork_px,
    updated_utc)
VALUES (
    $pcPath,
    $phoneRel,
    $pcSize,
    $pcTicks,
    $phoneSize,
    $phoneMtime,
    $maxArt,
    $updatedUtc)
ON CONFLICT(pc_path) DO UPDATE SET
    phone_relative_path = excluded.phone_relative_path,
    pc_size_bytes = excluded.pc_size_bytes,
    pc_mtime_utc_ticks = excluded.pc_mtime_utc_ticks,
    phone_size_bytes = excluded.phone_size_bytes,
    phone_mtime_epoch = excluded.phone_mtime_epoch,
    max_artwork_px = excluded.max_artwork_px,
    updated_utc = excluded.updated_utc;";

                        SqliteParameter pPcPath = command.Parameters.Add("$pcPath", SqliteType.Text);
                        SqliteParameter pPhoneRel = command.Parameters.Add("$phoneRel", SqliteType.Text);
                        SqliteParameter pPcSize = command.Parameters.Add("$pcSize", SqliteType.Integer);
                        SqliteParameter pPcTicks = command.Parameters.Add("$pcTicks", SqliteType.Integer);
                        SqliteParameter pPhoneSize = command.Parameters.Add("$phoneSize", SqliteType.Integer);
                        SqliteParameter pPhoneMtime = command.Parameters.Add("$phoneMtime", SqliteType.Integer);
                        SqliteParameter pMaxArt = command.Parameters.Add("$maxArt", SqliteType.Integer);
                        SqliteParameter pUpdatedUtc = command.Parameters.Add("$updatedUtc", SqliteType.Text);

                        foreach (AudioSyncManifestEntry entry in list)
                        {
                            pPcPath.Value = entry.PcPath;
                            pPhoneRel.Value = entry.PhoneRelativePath;
                            pPcSize.Value = entry.PcSizeBytes;
                            pPcTicks.Value = entry.PcLastWriteUtcTicks;
                            pPhoneSize.Value = entry.PhoneSizeBytes;
                            pPhoneMtime.Value = entry.PhoneModifiedEpochSeconds;
                            pMaxArt.Value = entry.MaxArtworkPixels;
                            pUpdatedUtc.Value = entry.UpdatedUtc.ToString("O", CultureInfo.InvariantCulture);
                            command.ExecuteNonQuery();
                        }
                    }

                    transaction.Commit();
                }
            }
        }

        public void RemoveByPcPaths(IEnumerable<string> pcPaths)
        {
            if (pcPaths == null)
            {
                throw new ArgumentNullException(nameof(pcPaths));
            }

            List<string> list = pcPaths
                .Where(path => !string.IsNullOrWhiteSpace(path))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
            if (list.Count == 0)
            {
                return;
            }

            using (var connection = new SqliteConnection(connectionString))
            {
                connection.Open();
                SqliteDatabase.ConfigureConnection(connection, enableWal: true);
                using (SqliteTransaction transaction =
                    SqliteDatabase.BeginImmediateTransaction(connection))
                {
                    using (SqliteCommand command = connection.CreateCommand())
                    {
                        command.Transaction = transaction;
                        command.CommandText =
                            "DELETE FROM audio_sync_manifest WHERE pc_path = $pcPath OR LOWER(pc_path) = LOWER($pcPath);";
                        SqliteParameter pPcPath = command.Parameters.Add("$pcPath", SqliteType.Text);
                        foreach (string path in list)
                        {
                            pPcPath.Value = path;
                            command.ExecuteNonQuery();
                        }
                    }

                    transaction.Commit();
                }
            }
        }

        public void RemoveByPhonePaths(IEnumerable<string> phoneRelativePaths)
        {
            if (phoneRelativePaths == null)
            {
                throw new ArgumentNullException(nameof(phoneRelativePaths));
            }

            List<string> list = phoneRelativePaths
                .Where(path => !string.IsNullOrWhiteSpace(path))
                .Select(PhoneAudioRecord.NormalizeRelativePath)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
            if (list.Count == 0)
            {
                return;
            }

            using (var connection = new SqliteConnection(connectionString))
            {
                connection.Open();
                SqliteDatabase.ConfigureConnection(connection, enableWal: true);
                using (SqliteTransaction transaction =
                    SqliteDatabase.BeginImmediateTransaction(connection))
                {
                    using (SqliteCommand command = connection.CreateCommand())
                    {
                        command.Transaction = transaction;
                        command.CommandText =
                            "DELETE FROM audio_sync_manifest WHERE phone_relative_path = $phoneRel OR LOWER(phone_relative_path) = LOWER($phoneRel);";
                        SqliteParameter pPhoneRel = command.Parameters.Add("$phoneRel", SqliteType.Text);
                        foreach (string path in list)
                        {
                            pPhoneRel.Value = path;
                            command.ExecuteNonQuery();
                        }
                    }

                    transaction.Commit();
                }
            }
        }

        public void Clear()
        {
            using (var connection = new SqliteConnection(connectionString))
            {
                connection.Open();
                SqliteDatabase.ConfigureConnection(connection, enableWal: true);
                using (SqliteTransaction transaction =
                    SqliteDatabase.BeginImmediateTransaction(connection))
                {
                    using (SqliteCommand command = connection.CreateCommand())
                    {
                        command.Transaction = transaction;
                        command.CommandText = "DELETE FROM audio_sync_manifest;";
                        command.ExecuteNonQuery();
                    }

                    transaction.Commit();
                }
            }
        }
    }
}
