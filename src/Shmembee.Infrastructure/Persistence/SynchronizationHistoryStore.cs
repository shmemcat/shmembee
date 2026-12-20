using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Text;
using System.Xml;
using Microsoft.Data.Sqlite;
using Shmembee.Application.Synchronization;

namespace Shmembee.Infrastructure.Persistence
{
    public sealed class SynchronizationHistoryStore : ILifecycleSynchronizationHistory
    {
        private readonly string databasePath;
        private readonly bool exportsOnly;

        public SynchronizationHistoryStore(string databasePath, bool exportsOnly = false)
        {
            this.exportsOnly = exportsOnly;
            this.databasePath = SqliteDatabase.ValidateDatabasePath(databasePath);
        }

        public void Started(SynchronizationPlan plan)
        {
            Execute(
                @"
INSERT INTO sync_operations(
    id,
    playlist_id,
    started_utc,
    status,
    expected_musicbee_checksum,
    expected_phone_checksum)
VALUES (
    $id,
    $playlistId,
    $startedUtc,
    'started',
    $expectedMusicBee,
    $expectedPhone);",
                command =>
                {
                    command.Parameters.AddWithValue(
                        "$id",
                        plan.OperationId.ToString("D"));
                    command.Parameters.AddWithValue("$playlistId", plan.PlaylistId);
                    command.Parameters.AddWithValue("$startedUtc", UtcNow());
                    command.Parameters.AddWithValue(
                        "$expectedMusicBee",
                        plan.ExpectedMusicBeeChecksum);
                    command.Parameters.AddWithValue(
                        "$expectedPhone",
                        plan.ExpectedPhoneChecksum);
                });
        }

        public void Completed(
            SynchronizationPlan plan,
            PlaylistState musicBeeResult,
            PlaylistState phoneResult)
        {
            if (exportsOnly)
            {
                RecordExport(plan, musicBeeResult, phoneResult);
                return;
            }

            AcceptBaseline(plan, musicBeeResult, phoneResult);
        }

        public void AcceptBaseline(
            SynchronizationPlan plan,
            PlaylistState musicBeeResult,
            PlaylistState phoneResult)
        {
            using (SqliteConnection connection = SqliteDatabase.OpenMigrated(databasePath))
            using (SqliteTransaction transaction =
                SqliteDatabase.BeginImmediateTransaction(connection))
            {
                AcceptBaselineInTransaction(
                    connection,
                    transaction,
                    plan,
                    musicBeeResult,
                    phoneResult);
                transaction.Commit();
            }
        }

        public void SaveAcceptedBaseline(
            SynchronizationPlan plan,
            PlaylistState musicBeeResult,
            PlaylistState phoneResult)
        {
            if (plan == null)
            {
                throw new ArgumentNullException(nameof(plan));
            }

            if (musicBeeResult == null)
            {
                throw new ArgumentNullException(nameof(musicBeeResult));
            }

            if (phoneResult == null)
            {
                throw new ArgumentNullException(nameof(phoneResult));
            }

            using (SqliteConnection connection = SqliteDatabase.OpenMigrated(databasePath))
            using (SqliteTransaction transaction =
                SqliteDatabase.BeginImmediateTransaction(connection))
            {
                using (SqliteCommand ensureOperation = connection.CreateCommand())
                {
                    ensureOperation.Transaction = transaction;
                    ensureOperation.CommandText = @"
INSERT OR IGNORE INTO sync_operations(
    id,
    playlist_id,
    started_utc,
    status,
    expected_musicbee_checksum,
    expected_phone_checksum)
VALUES (
    $id,
    $playlistId,
    $startedUtc,
    'started',
    $expectedMusicBee,
    $expectedPhone);";
                    ensureOperation.Parameters.AddWithValue("$id", plan.OperationId.ToString("D"));
                    ensureOperation.Parameters.AddWithValue("$playlistId", plan.PlaylistId);
                    ensureOperation.Parameters.AddWithValue("$startedUtc", UtcNow());
                    ensureOperation.Parameters.AddWithValue("$expectedMusicBee", plan.ExpectedMusicBeeChecksum);
                    ensureOperation.Parameters.AddWithValue("$expectedPhone", plan.ExpectedPhoneChecksum);
                    ensureOperation.ExecuteNonQuery();
                }

                AcceptBaselineInTransaction(
                    connection,
                    transaction,
                    plan,
                    musicBeeResult,
                    phoneResult);
                transaction.Commit();
            }
        }

        public void DeleteAcceptedBaseline(string playlistId)
        {
            if (string.IsNullOrWhiteSpace(playlistId))
            {
                return;
            }

            using (SqliteConnection connection = SqliteDatabase.OpenMigrated(databasePath))
            using (SqliteTransaction transaction =
                SqliteDatabase.BeginImmediateTransaction(connection))
            using (SqliteCommand command = connection.CreateCommand())
            {
                command.Transaction = transaction;
                command.CommandText = @"
DELETE FROM accepted_sync_baselines
WHERE playlist_id = $playlistId COLLATE NOCASE;";
                command.Parameters.AddWithValue("$playlistId", playlistId);
                command.ExecuteNonQuery();
                transaction.Commit();
            }
        }

        public void RecordLifecycleOperation(
            Guid operationId,
            string playlistId,
            string operationKind,
            string status,
            string details,
            string? expectedMusicBeeChecksum = null,
            string? expectedPhoneChecksum = null,
            string? verifiedMusicBeeChecksum = null,
            string? verifiedPhoneChecksum = null)
        {
            string now = UtcNow();
            string prefixedDetails = string.IsNullOrWhiteSpace(operationKind)
                ? details ?? string.Empty
                : "[" + operationKind + "] " + (details ?? string.Empty);
            Execute(
                @"
INSERT INTO sync_operations(
    id,
    playlist_id,
    started_utc,
    completed_utc,
    status,
    details,
    expected_musicbee_checksum,
    expected_phone_checksum,
    verified_musicbee_checksum,
    verified_phone_checksum)
VALUES (
    $id,
    $playlistId,
    $now,
    $now,
    $status,
    $details,
    $expectedMusicBee,
    $expectedPhone,
    $verifiedMusicBee,
    $verifiedPhone)
ON CONFLICT(id) DO UPDATE SET
    completed_utc = excluded.completed_utc,
    status = excluded.status,
    details = excluded.details,
    verified_musicbee_checksum = excluded.verified_musicbee_checksum,
    verified_phone_checksum = excluded.verified_phone_checksum;",
                command =>
                {
                    command.Parameters.AddWithValue("$id", operationId.ToString("D"));
                    command.Parameters.AddWithValue("$playlistId", playlistId ?? string.Empty);
                    command.Parameters.AddWithValue("$now", now);
                    command.Parameters.AddWithValue("$status", status ?? "failed");
                    command.Parameters.AddWithValue("$details", prefixedDetails);
                    command.Parameters.AddWithValue(
                        "$expectedMusicBee",
                        (object?)expectedMusicBeeChecksum ?? DBNull.Value);
                    command.Parameters.AddWithValue(
                        "$expectedPhone",
                        (object?)expectedPhoneChecksum ?? DBNull.Value);
                    command.Parameters.AddWithValue(
                        "$verifiedMusicBee",
                        (object?)verifiedMusicBeeChecksum ?? DBNull.Value);
                    command.Parameters.AddWithValue(
                        "$verifiedPhone",
                        (object?)verifiedPhoneChecksum ?? DBNull.Value);
                });
        }

        private static void AcceptBaselineInTransaction(
            SqliteConnection connection,
            SqliteTransaction transaction,
            SynchronizationPlan plan,
            PlaylistState musicBeeResult,
            PlaylistState phoneResult)
        {
            string now = UtcNow();
            using (SqliteCommand command = connection.CreateCommand())
            {
                command.Transaction = transaction;
                command.CommandText = @"
UPDATE sync_operations
SET completed_utc = $completedUtc,
    status = 'completed',
    playlist_id = $playlistId,
    details = 'Matching MusicBee and phone playlist contents observed.',
    verified_musicbee_checksum = $musicBeeChecksum,
    verified_phone_checksum = $phoneChecksum
WHERE id = $id;";
                command.Parameters.AddWithValue("$completedUtc", now);
                command.Parameters.AddWithValue("$playlistId", plan.PlaylistId);
                command.Parameters.AddWithValue("$musicBeeChecksum", musicBeeResult.Checksum);
                command.Parameters.AddWithValue("$phoneChecksum", phoneResult.Checksum);
                command.Parameters.AddWithValue("$id", plan.OperationId.ToString("D"));
                int updated = command.ExecuteNonQuery();
                if (updated == 0)
                {
                    throw new InvalidOperationException(
                        "Cannot accept baseline for unknown synchronization operation "
                            + plan.OperationId.ToString("D") + ".");
                }
            }

            using (SqliteCommand baselineCommand = connection.CreateCommand())
            {
                baselineCommand.Transaction = transaction;
                baselineCommand.CommandText = @"
INSERT INTO accepted_sync_baselines(
    playlist_id,
    operation_id,
    accepted_utc,
    musicbee_checksum,
    phone_checksum)
VALUES (
    $playlistId,
    $operationId,
    $acceptedUtc,
    $musicBeeChecksum,
    $phoneChecksum)
ON CONFLICT(playlist_id) DO UPDATE SET
    operation_id = excluded.operation_id,
    accepted_utc = excluded.accepted_utc,
    musicbee_checksum = excluded.musicbee_checksum,
    phone_checksum = excluded.phone_checksum;";
                baselineCommand.Parameters.AddWithValue("$playlistId", plan.PlaylistId);
                baselineCommand.Parameters.AddWithValue(
                    "$operationId",
                    plan.OperationId.ToString("D"));
                baselineCommand.Parameters.AddWithValue("$acceptedUtc", now);
                baselineCommand.Parameters.AddWithValue(
                    "$musicBeeChecksum",
                    musicBeeResult.Checksum);
                baselineCommand.Parameters.AddWithValue(
                    "$phoneChecksum",
                    phoneResult.Checksum);
                baselineCommand.ExecuteNonQuery();
            }

            using (SqliteCommand deleteEntries = connection.CreateCommand())
            {
                deleteEntries.Transaction = transaction;
                deleteEntries.CommandText = @"
DELETE FROM accepted_sync_baseline_entries
WHERE playlist_id = $playlistId;";
                deleteEntries.Parameters.AddWithValue("$playlistId", plan.PlaylistId);
                deleteEntries.ExecuteNonQuery();
            }

            if (plan.Tracks.Count > 0)
            {
                using (SqliteCommand entryCommand = connection.CreateCommand())
                {
                    entryCommand.Transaction = transaction;
                    entryCommand.CommandText = @"
INSERT INTO accepted_sync_baseline_entries(
    playlist_id,
    position,
    track_id,
    musicbee_url,
    phone_path)
VALUES (
    $playlistId,
    $position,
    $trackId,
    $musicBeeUrl,
    $phonePath);";
                    SqliteParameter playlistIdParam = entryCommand.Parameters.AddWithValue(
                        "$playlistId",
                        plan.PlaylistId);
                    SqliteParameter positionParam = entryCommand.Parameters.Add(
                        "$position",
                        SqliteType.Integer);
                    SqliteParameter trackIdParam = entryCommand.Parameters.Add(
                        "$trackId",
                        SqliteType.Text);
                    SqliteParameter musicBeeUrlParam = entryCommand.Parameters.Add(
                        "$musicBeeUrl",
                        SqliteType.Text);
                    SqliteParameter phonePathParam = entryCommand.Parameters.Add(
                        "$phonePath",
                        SqliteType.Text);
                    _ = playlistIdParam;
                    entryCommand.Prepare();

                    for (int position = 0; position < plan.Tracks.Count; position++)
                    {
                        SynchronizationTrack track = plan.Tracks[position];
                        positionParam.Value = position;
                        trackIdParam.Value = track.TrackId;
                        musicBeeUrlParam.Value = track.MusicBeeUrl;
                        phonePathParam.Value = track.PhonePath;
                        entryCommand.ExecuteNonQuery();
                    }
                }
            }

            using (SqliteCommand clearPending = connection.CreateCommand())
            {
                clearPending.Transaction = transaction;
                clearPending.CommandText = @"
DELETE FROM pending_playlist_exports
WHERE musicbee_url = $url COLLATE NOCASE
  AND phone_backing_name = $name COLLATE NOCASE;";
                clearPending.Parameters.AddWithValue("$url", plan.MusicBeePlaylistUrl);
                clearPending.Parameters.AddWithValue("$name", plan.PhoneBackingName);
                clearPending.ExecuteNonQuery();
            }
        }

        private void RecordExport(
            SynchronizationPlan plan,
            PlaylistState musicBee,
            PlaylistState generatedPhone)
        {
            string payload;
            using (var stream = new MemoryStream())
            {
                new DataContractJsonSerializer(typeof(PendingPlaylistExport)).WriteObject(
                    stream,
                    PendingPlaylistExport.From(plan, musicBee, generatedPhone));
                payload = Encoding.UTF8.GetString(stream.ToArray());
            }

            using (SqliteConnection connection = SqliteDatabase.OpenMigrated(databasePath))
            using (SqliteTransaction transaction =
                SqliteDatabase.BeginImmediateTransaction(connection))
            using (SqliteCommand command = connection.CreateCommand())
            {
                command.Transaction = transaction;
                command.CommandText = @"
UPDATE sync_operations SET status = 'exported', completed_utc = $time,
    verified_musicbee_checksum = $checksum,
    details = 'Exported locally; awaiting manual phone copy and explicit refresh.'
WHERE id = $id;
DELETE FROM pending_playlist_exports
WHERE musicbee_url = $url COLLATE NOCASE
  AND phone_backing_name = $name COLLATE NOCASE;
INSERT INTO pending_playlist_exports(musicbee_url, phone_backing_name, payload)
VALUES ($url, $name, $payload);";
                command.Parameters.AddWithValue("$time", UtcNow());
                command.Parameters.AddWithValue("$checksum", musicBee.Checksum);
                command.Parameters.AddWithValue("$id", plan.OperationId.ToString("D"));
                command.Parameters.AddWithValue("$url", plan.MusicBeePlaylistUrl);
                command.Parameters.AddWithValue("$name", plan.PhoneBackingName);
                command.Parameters.AddWithValue("$payload", payload);
                command.ExecuteNonQuery();
                transaction.Commit();
            }
        }

        public bool HasPendingExports()
        {
            using (SqliteConnection connection = SqliteDatabase.OpenMigrated(databasePath))
            using (SqliteCommand command = connection.CreateCommand())
            {
                command.CommandText = "SELECT EXISTS(SELECT 1 FROM pending_playlist_exports LIMIT 1);";
                object? scalar = command.ExecuteScalar();
                return scalar != null && Convert.ToInt64(scalar, CultureInfo.InvariantCulture) != 0;
            }
        }

        public bool ConfirmExport(
            string musicBeeUrl,
            string backingName,
            string currentPlaylistId,
            PlaylistState musicBee,
            PlaylistState observedPhone)
        {
            using (SqliteConnection connection = SqliteDatabase.OpenMigrated(databasePath))
            using (SqliteTransaction transaction =
                SqliteDatabase.BeginImmediateTransaction(connection))
            {
                string? payload;
                using (SqliteCommand command = connection.CreateCommand())
                {
                    command.Transaction = transaction;
                    command.CommandText = @"
SELECT payload FROM pending_playlist_exports
WHERE musicbee_url = $url COLLATE NOCASE
  AND phone_backing_name = $name COLLATE NOCASE;";
                    command.Parameters.AddWithValue("$url", musicBeeUrl);
                    command.Parameters.AddWithValue("$name", backingName);
                    payload = command.ExecuteScalar() as string;
                }

                if (string.IsNullOrWhiteSpace(payload))
                {
                    return false;
                }

                PendingPlaylistExport? pending = TryDeserializePendingExport(payload!);
                if (pending == null)
                {
                    using (SqliteCommand deleteCorrupt = connection.CreateCommand())
                    {
                        deleteCorrupt.Transaction = transaction;
                        deleteCorrupt.CommandText = @"
DELETE FROM pending_playlist_exports
WHERE musicbee_url = $url COLLATE NOCASE
  AND phone_backing_name = $name COLLATE NOCASE;";
                        deleteCorrupt.Parameters.AddWithValue("$url", musicBeeUrl);
                        deleteCorrupt.Parameters.AddWithValue("$name", backingName);
                        deleteCorrupt.ExecuteNonQuery();
                    }

                    transaction.Commit();
                    return false;
                }

                if (!musicBee.Exists
                    || !observedPhone.Exists
                    || !string.Equals(musicBee.Checksum, pending.MusicBeeChecksum, StringComparison.Ordinal)
                    || !string.Equals(observedPhone.Checksum, pending.PhoneChecksum, StringComparison.Ordinal))
                {
                    return false;
                }

                if (!OperationExists(connection, transaction, pending.OperationId))
                {
                    DeletePendingExport(connection, transaction, musicBeeUrl, backingName);
                    transaction.Commit();
                    return false;
                }

                AcceptBaselineInTransaction(
                    connection,
                    transaction,
                    pending.ToPlan(currentPlaylistId),
                    musicBee,
                    observedPhone);
                transaction.Commit();
                return true;
            }
        }

        private static bool OperationExists(
            SqliteConnection connection,
            SqliteTransaction transaction,
            Guid operationId)
        {
            using (SqliteCommand command = connection.CreateCommand())
            {
                command.Transaction = transaction;
                command.CommandText = "SELECT EXISTS(SELECT 1 FROM sync_operations WHERE id = $id LIMIT 1);";
                command.Parameters.AddWithValue("$id", operationId.ToString("D"));
                object? scalar = command.ExecuteScalar();
                return scalar != null && Convert.ToInt64(scalar, CultureInfo.InvariantCulture) != 0;
            }
        }

        private static void DeletePendingExport(
            SqliteConnection connection,
            SqliteTransaction transaction,
            string musicBeeUrl,
            string backingName)
        {
            using (SqliteCommand deleteCommand = connection.CreateCommand())
            {
                deleteCommand.Transaction = transaction;
                deleteCommand.CommandText = @"
DELETE FROM pending_playlist_exports
WHERE musicbee_url = $url COLLATE NOCASE
  AND phone_backing_name = $name COLLATE NOCASE;";
                deleteCommand.Parameters.AddWithValue("$url", musicBeeUrl);
                deleteCommand.Parameters.AddWithValue("$name", backingName);
                deleteCommand.ExecuteNonQuery();
            }
        }

        private static PendingPlaylistExport? TryDeserializePendingExport(string payload)
        {
            try
            {
                using (var stream = new MemoryStream(Encoding.UTF8.GetBytes(payload)))
                {
                    var pending = new DataContractJsonSerializer(typeof(PendingPlaylistExport))
                        .ReadObject(stream) as PendingPlaylistExport;
                    if (pending == null
                        || pending.OperationId == Guid.Empty
                        || string.IsNullOrWhiteSpace(pending.Name)
                        || string.IsNullOrWhiteSpace(pending.MusicBeeUrl)
                        || string.IsNullOrWhiteSpace(pending.PhoneBackingName)
                        || string.IsNullOrWhiteSpace(pending.MusicBeeChecksum)
                        || string.IsNullOrWhiteSpace(pending.PhoneChecksum))
                    {
                        return null;
                    }

                    return pending;
                }
            }
            catch (Exception exception) when (
                exception is SerializationException
                || exception is XmlException
                || exception is InvalidDataContractException)
            {
                return null;
            }
        }

        public void Failed(SynchronizationPlan plan, string details)
        {
            SetTerminalStatus(plan, "failed", details);
        }

        public void CommitPending(SynchronizationPlan plan, string details)
        {
            SetTerminalStatus(plan, "commit_pending", details);
        }

        public IReadOnlyList<SynchronizationHistoryListItem> List(
            int limit = 100,
            int offset = 0)
        {
            if (limit <= 0)
            {
                throw new ArgumentOutOfRangeException(nameof(limit));
            }

            if (offset < 0)
            {
                throw new ArgumentOutOfRangeException(nameof(offset));
            }

            var items = new List<SynchronizationHistoryListItem>();
            using (SqliteConnection connection = SqliteDatabase.OpenMigrated(databasePath))
            using (SqliteCommand command = connection.CreateCommand())
            {
                command.CommandText = @"
SELECT id, playlist_id, started_utc, completed_utc, status, details
FROM sync_operations
ORDER BY started_utc DESC, id DESC
LIMIT $limit OFFSET $offset;";
                command.Parameters.AddWithValue("$limit", limit);
                command.Parameters.AddWithValue("$offset", offset);
                using (SqliteDataReader reader = command.ExecuteReader())
                {
                    while (reader.Read())
                    {
                        items.Add(new SynchronizationHistoryListItem(
                            Guid.Parse(reader.GetString(0)),
                            NullableString(reader, 1),
                            ParseTimestamp(reader.GetString(2)),
                            NullableTimestamp(reader, 3),
                            reader.GetString(4),
                            NullableString(reader, 5)));
                    }
                }
            }

            return items;
        }

        public SynchronizationHistoryDetail? Get(Guid operationId)
        {
            using (SqliteConnection connection = SqliteDatabase.OpenMigrated(databasePath))
            using (SqliteCommand command = connection.CreateCommand())
            {
                command.CommandText = @"
SELECT id,
       playlist_id,
       started_utc,
       completed_utc,
       status,
       details,
       phone_backup_location,
       expected_musicbee_checksum,
       expected_phone_checksum,
       verified_musicbee_checksum,
       verified_phone_checksum
FROM sync_operations
WHERE id = $id;";
                command.Parameters.AddWithValue("$id", operationId.ToString("D"));
                using (SqliteDataReader reader = command.ExecuteReader())
                {
                    if (!reader.Read())
                    {
                        return null;
                    }

                    return new SynchronizationHistoryDetail(
                        Guid.Parse(reader.GetString(0)),
                        NullableString(reader, 1),
                        ParseTimestamp(reader.GetString(2)),
                        NullableTimestamp(reader, 3),
                        reader.GetString(4),
                        NullableString(reader, 5),
                        NullableString(reader, 6),
                        NullableString(reader, 7),
                        NullableString(reader, 8),
                        NullableString(reader, 9),
                        NullableString(reader, 10));
                }
            }
        }

        private void SetTerminalStatus(
            SynchronizationPlan plan,
            string status,
            string details)
        {
            Execute(
                @"
UPDATE sync_operations
SET completed_utc = $completedUtc,
    status = $status,
    details = $details
WHERE id = $id;",
                command =>
                {
                    command.Parameters.AddWithValue("$completedUtc", UtcNow());
                    command.Parameters.AddWithValue("$status", status);
                    command.Parameters.AddWithValue("$details", details);
                    command.Parameters.AddWithValue(
                        "$id",
                        plan.OperationId.ToString("D"));
                });
        }

        private void Execute(string sql, Action<SqliteCommand> configure)
        {
            using (SqliteConnection connection = SqliteDatabase.OpenMigrated(databasePath))
            using (SqliteCommand command = connection.CreateCommand())
            {
                command.CommandText = sql;
                configure(command);
                command.ExecuteNonQuery();
            }
        }

        private static string UtcNow() =>
            DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture);

        private static string? NullableString(SqliteDataReader reader, int ordinal) =>
            reader.IsDBNull(ordinal) ? null : reader.GetString(ordinal);

        private static DateTimeOffset? NullableTimestamp(
            SqliteDataReader reader,
            int ordinal) =>
            reader.IsDBNull(ordinal)
                ? (DateTimeOffset?)null
                : ParseTimestamp(reader.GetString(ordinal));

        private static DateTimeOffset ParseTimestamp(string value) =>
            DateTimeOffset.Parse(
                value,
                CultureInfo.InvariantCulture,
                DateTimeStyles.RoundtripKind);
    }

    public class SynchronizationHistoryListItem
    {
        public SynchronizationHistoryListItem(
            Guid operationId,
            string? playlistId,
            DateTimeOffset startedUtc,
            DateTimeOffset? completedUtc,
            string status,
            string? details)
        {
            OperationId = operationId;
            PlaylistId = playlistId;
            StartedUtc = startedUtc;
            CompletedUtc = completedUtc;
            Status = status;
            Details = details;
        }

        public Guid OperationId { get; }

        public string? PlaylistId { get; }

        public DateTimeOffset StartedUtc { get; }

        public DateTimeOffset? CompletedUtc { get; }

        public string Status { get; }

        public string? Details { get; }
    }

    public sealed class SynchronizationHistoryDetail : SynchronizationHistoryListItem
    {
        public SynchronizationHistoryDetail(
            Guid operationId,
            string? playlistId,
            DateTimeOffset startedUtc,
            DateTimeOffset? completedUtc,
            string status,
            string? details,
            string? phoneBackupLocation,
            string? expectedMusicBeeChecksum,
            string? expectedPhoneChecksum,
            string? verifiedMusicBeeChecksum,
            string? verifiedPhoneChecksum)
            : base(
                operationId,
                playlistId,
                startedUtc,
                completedUtc,
                status,
                details)
        {
            PhoneBackupLocation = phoneBackupLocation;
            ExpectedMusicBeeChecksum = expectedMusicBeeChecksum;
            ExpectedPhoneChecksum = expectedPhoneChecksum;
            VerifiedMusicBeeChecksum = verifiedMusicBeeChecksum;
            VerifiedPhoneChecksum = verifiedPhoneChecksum;
        }

        public string? PhoneBackupLocation { get; }

        public string? ExpectedMusicBeeChecksum { get; }

        public string? ExpectedPhoneChecksum { get; }

        public string? VerifiedMusicBeeChecksum { get; }

        public string? VerifiedPhoneChecksum { get; }
    }
}
