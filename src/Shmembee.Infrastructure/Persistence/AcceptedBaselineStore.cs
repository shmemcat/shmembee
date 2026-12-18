using System;
using System.Collections.Generic;
using System.Globalization;
using Microsoft.Data.Sqlite;
using Shmembee.Application.Synchronization;

namespace Shmembee.Infrastructure.Persistence
{
    public sealed class AcceptedBaselineStore
    {
        private readonly string databasePath;

        public AcceptedBaselineStore(string databasePath)
        {
            this.databasePath = SqliteDatabase.ValidateDatabasePath(databasePath);
        }

        public AcceptedBaseline? Load(string playlistId)
        {
            if (string.IsNullOrWhiteSpace(playlistId))
            {
                return null;
            }

            using (SqliteConnection connection = SqliteDatabase.OpenMigrated(databasePath))
            using (SqliteTransaction transaction = connection.BeginTransaction(deferred: true))
            {
                string? musicBeeChecksum = null;
                string? phoneChecksum = null;
                DateTimeOffset? acceptedUtc = null;
                using (SqliteCommand command = connection.CreateCommand())
                {
                    command.Transaction = transaction;
                    command.CommandText = @"
SELECT musicbee_checksum, phone_checksum, accepted_utc
FROM accepted_sync_baselines
WHERE playlist_id = $playlistId;";
                    command.Parameters.AddWithValue("$playlistId", playlistId);
                    using (SqliteDataReader reader = command.ExecuteReader())
                    {
                        if (!reader.Read())
                        {
                            return null;
                        }

                        musicBeeChecksum = reader.GetString(0);
                        phoneChecksum = reader.GetString(1);
                        acceptedUtc = DateTimeOffset.TryParse(
                            reader.GetString(2),
                            CultureInfo.InvariantCulture,
                            DateTimeStyles.RoundtripKind,
                            out DateTimeOffset parsed)
                            ? parsed
                            : (DateTimeOffset?)null;
                    }
                }

                var tracks = new List<SynchronizationTrack>();
                using (SqliteCommand command = connection.CreateCommand())
                {
                    command.Transaction = transaction;
                    command.CommandText = @"
SELECT track_id, musicbee_url, phone_path
FROM accepted_sync_baseline_entries
WHERE playlist_id = $playlistId
ORDER BY position;";
                    command.Parameters.AddWithValue("$playlistId", playlistId);
                    using (SqliteDataReader reader = command.ExecuteReader())
                    {
                        while (reader.Read())
                        {
                            tracks.Add(new SynchronizationTrack(
                                reader.GetString(0),
                                reader.GetString(1),
                                reader.GetString(2)));
                        }
                    }
                }

                return new AcceptedBaseline(
                    musicBeeChecksum,
                    phoneChecksum,
                    tracks,
                    acceptedUtc);
            }
        }
    }

    public sealed class AcceptedBaseline
    {
        public AcceptedBaseline(
            string musicBeeChecksum,
            string phoneChecksum,
            IReadOnlyList<SynchronizationTrack> tracks,
            DateTimeOffset? acceptedUtc = null)
        {
            MusicBeeChecksum = musicBeeChecksum;
            PhoneChecksum = phoneChecksum;
            Tracks = tracks;
            AcceptedUtc = acceptedUtc;
        }

        public string MusicBeeChecksum { get; }

        public string PhoneChecksum { get; }

        public IReadOnlyList<SynchronizationTrack> Tracks { get; }

        public DateTimeOffset? AcceptedUtc { get; }
    }
}
