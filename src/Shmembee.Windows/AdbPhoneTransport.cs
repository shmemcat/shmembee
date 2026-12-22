#pragma warning disable CA1510, CA1835, CA1845, CA2016, CA2249 // Shared net48/net9.0 source; net48 lacks newer overloads.
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Shmembee.Application.Ports;

namespace Shmembee.Windows
{
    public sealed class AdbProcessResult
    {
        public AdbProcessResult(
            int exitCode,
            byte[] standardOutput,
            string standardError)
        {
            ExitCode = exitCode;
            StandardOutput = standardOutput ?? Array.Empty<byte>();
            StandardError = standardError ?? string.Empty;
        }

        public int ExitCode { get; }

        public byte[] StandardOutput { get; }

        public string StandardError { get; }
    }

    public interface IAdbProcessRunner
    {
        AdbProcessResult Run(
            string executablePath,
            IReadOnlyList<string> arguments,
            TimeSpan timeout,
            CancellationToken cancellationToken);

        AdbProcessResult RunStreamingLines(
            string executablePath,
            IReadOnlyList<string> arguments,
            TimeSpan timeout,
            Action<string> onLine,
            CancellationToken cancellationToken);
    }

    public interface IStandardInputAdbProcessRunner : IAdbProcessRunner
    {
        AdbProcessResult RunWithStandardInput(
            string executablePath,
            IReadOnlyList<string> arguments,
            TimeSpan timeout,
            Action<Stream> writeStandardInput,
            CancellationToken cancellationToken);
    }

    /// <summary>
    /// Reads and atomically writes Android playlists and scans media paths over ADB,
    /// bypassing Windows WPD/MTP completely.
    /// </summary>
    public sealed class AdbPhoneTransport :
        IPlaylistFileTransport,
        ICancellablePlaylistFileReader,
        IPhonePlaylistCatalogReader,
        IPhonePlaylistSnapshotReader,
        ICancellablePhonePlaylistSnapshotReader,
        IProgressivePhoneMediaTrackReader,
        IPhoneConnectionProbe,
        ISidecarFileTransport,
        IAudioFileSyncTransport
    {
        private const int MaximumPlaylistBytes = 64 * 1024 * 1024;
        private const int MaximumMediaObjectCount = 250000;
        private const int MediaProgressIntervalMilliseconds = 500;
        private const int MediaProgressFileBatch = 500;
        private const int SerialCacheTtlSeconds = 10;
        private const string OkSentinel = "SHMEMBEE_OK";
        private const string MediaEndSentinel = "SHMEMBEE_END";
        private const string MediaNoDirSentinel = "SHMEMBEE_ERR:NO_DIR";
        private static readonly UTF8Encoding Utf8NoBom = new UTF8Encoding(false);
        private static readonly char[] FolderSeparators = { '/', '\\' };
        private static readonly char[] WhitespaceSeparators = { ' ', '\t' };
        private static readonly char[] SlashSeparator = { '/' };
        private static readonly char[] ControlChars = { '\r', '\n', '\0' };
        private static readonly string[] DevicesArguments = { "devices", "-l" };

        private readonly string adbPath;
        private readonly string configuredSerial;
        private readonly string androidStorageRoot;
        private readonly string playlistFolder;
        private readonly string? mediaFolder;
        private readonly TimeSpan timeout;
        private readonly IAdbProcessRunner processRunner;
        private readonly object stateGate = new object();
        private string? cachedSerial;
        private long cachedSerialExpiryTicks;
        private bool remoteDirectoryVerified;

        public AdbPhoneTransport(
            string adbPath,
            string playlistFolder,
            string? mediaFolder = null,
            string? deviceSerial = null,
            string androidStorageRoot = "/storage/emulated/0",
            TimeSpan? timeout = null,
            IAdbProcessRunner? processRunner = null)
        {
            this.adbPath = ResolveAdbExecutablePath(adbPath);
            this.playlistFolder = NormalizeRelativeFolder(playlistFolder, nameof(playlistFolder));
            this.mediaFolder = string.IsNullOrWhiteSpace(mediaFolder)
                ? null
                : NormalizeRelativeFolder(mediaFolder!, nameof(mediaFolder));
            configuredSerial = deviceSerial?.Trim() ?? string.Empty;
            this.androidStorageRoot = NormalizeStorageRoot(androidStorageRoot);
            this.timeout = timeout ?? TimeSpan.FromSeconds(120);
            if (this.timeout <= TimeSpan.Zero)
            {
                throw new ArgumentOutOfRangeException(nameof(timeout));
            }

            this.processRunner = processRunner ?? new AdbProcessRunner();
        }

        public string ResolvedAdbPath => adbPath;

        public string RemotePlaylistDirectory => CombineAndroidPath(androidStorageRoot, playlistFolder);

        public string? RemoteMediaDirectory => mediaFolder == null
            ? null
            : CombineAndroidPath(androidStorageRoot, mediaFolder);

        public void Probe(CancellationToken cancellationToken = default)
        {
            string serial = ResolveDeviceSerial(cancellationToken);
            string command = "test -d " + EncodePosixUtf8Arg(RemotePlaylistDirectory)
                + " && printf '" + OkSentinel + "\\n'";
            AdbProcessResult result = RunAdb(
                new[] { "-s", serial, "shell", command },
                cancellationToken);
            string stdout = DecodeUtf8(result.StandardOutput);
            if (result.ExitCode != 0 || stdout.IndexOf(OkSentinel, StringComparison.Ordinal) < 0)
            {
                InvalidateConnectionState();
                throw new IOException(
                    "Phone playlist folder '" + RemotePlaylistDirectory
                        + "' is not accessible over ADB on device '" + serial
                        + "'. Unlock your phone and verify the shmemplay playlist folder exists."
                        + FormatErrorDetail(result.StandardError));
            }

            MarkRemoteDirectoryVerified();
        }

        public IReadOnlyList<PhonePlaylistFile> ListPlaylists()
        {
            IReadOnlyList<PhonePlaylistContent> snapshot = ReadPlaylistSnapshot();
            return snapshot
                .Select(item => new PhonePlaylistFile(
                    item.Id,
                    item.BackingName,
                    byteCount: item.Content.Length))
                .ToList();
        }

        public IReadOnlyList<PhonePlaylistContent> ReadPlaylistSnapshot() =>
            ReadPlaylistSnapshot(CancellationToken.None);

        public IReadOnlyList<PhonePlaylistContent> ReadPlaylistSnapshot(
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            string serial = GetSerialForOperation(cancellationToken);
            if (TryReadPlaylistSnapshotViaTar(
                serial,
                cancellationToken,
                out IReadOnlyList<PhonePlaylistContent> tarPlaylists))
            {
                MarkRemoteDirectoryVerified();
                return tarPlaylists;
            }

            IReadOnlyList<PhonePlaylistContent> framed = ReadPlaylistSnapshotFramed(
                serial,
                cancellationToken);
            MarkRemoteDirectoryVerified();
            return framed;
        }

        private bool TryReadPlaylistSnapshotViaTar(
            string serial,
            CancellationToken cancellationToken,
            out IReadOnlyList<PhonePlaylistContent> playlists)
        {
            playlists = Array.Empty<PhonePlaylistContent>();
            string dirArg = EncodePosixUtf8Arg(RemotePlaylistDirectory);
            string script =
                "if [ ! -d " + dirArg + " ]; then printf 'ERR:NO_DIR\\n'; exit 2; fi; "
                + "cd " + dirArg + " 2>/dev/null || { printf 'ERR:CD_FAILED\\n'; exit 2; }; "
                + "set --; "
                + "for f in *; do "
                + "[ -f \"./$f\" ] || continue; "
                + "case \"$f\" in "
                + "*.[mM]3[uU]|*.[mM]3[uU]8) set -- \"$@\" \"$f\";; "
                + "esac; "
                + "done; "
                + "if [ $# -eq 0 ]; then printf 'EMPTY\\n'; exit 0; fi; "
                + "printf 'TAR\\n'; "
                + "tar -chf - -- \"$@\" 2>/dev/null";
            AdbProcessResult result = RunAdb(
                new[] { "-s", serial, "exec-out", script },
                cancellationToken);
            int offset = 0;
            string? header = result.StandardOutput.Length > 0
                ? ReadUtf8Line(result.StandardOutput, ref offset)
                : null;
            if (header != null && header.StartsWith("ERR:", StringComparison.Ordinal))
            {
                InvalidateConnectionState();
                throw new IOException(
                    "Phone playlist folder '" + RemotePlaylistDirectory
                        + "' returned ADB error '" + header + "'.");
            }

            if (result.ExitCode != 0 || result.StandardOutput.Length == 0)
            {
                return false;
            }

            if (string.Equals(header, "EMPTY", StringComparison.Ordinal))
            {
                playlists = Array.Empty<PhonePlaylistContent>();
                return true;
            }

            if (!string.Equals(header, "TAR", StringComparison.Ordinal))
            {
                return false;
            }

            if (result.StandardOutput.Length - offset < 1024)
            {
                return false;
            }

            try
            {
                playlists = ParseTarPlaylistArchive(
                    result.StandardOutput,
                    offset,
                    RemotePlaylistDirectory);
                return true;
            }
            catch (IOException exception) when (
                exception.Message.IndexOf("differ only by case", StringComparison.OrdinalIgnoreCase) < 0)
            {
                return false;
            }
        }

        private IReadOnlyList<PhonePlaylistContent> ReadPlaylistSnapshotFramed(
            string serial,
            CancellationToken cancellationToken)
        {
            string dirArg = EncodePosixUtf8Arg(RemotePlaylistDirectory);
            string script =
                "if [ ! -d " + dirArg + " ]; then printf 'ERR:NO_DIR\\n'; exit 2; fi; "
                + "cd " + dirArg + " 2>/dev/null || { printf 'ERR:CD_FAILED\\n'; exit 2; }; "
                + "for f in *; do "
                + "[ -f \"./$f\" ] || continue; "
                + "case \"$f\" in "
                + "*.[mM]3[uU]|*.[mM]3[uU]8) "
                + "sz=$(wc -c < \"./$f\" 2>/dev/null) || { printf 'ERR:STAT_FAILED\\n'; exit 3; }; "
                + "printf 'FILE\\n%s\\n%s\\n' \"$f\" \"$sz\"; "
                + "cat < \"./$f\" 2>/dev/null || { printf 'ERR:READ_FAILED\\n'; exit 4; }; "
                + ";; "
                + "esac; "
                + "done; "
                + "printf 'END\\n'";
            AdbProcessResult result = RunAdb(
                new[] { "-s", serial, "exec-out", script },
                cancellationToken);
            if (result.StandardOutput.Length > 0)
            {
                int probeOffset = 0;
                string? firstLine = ReadUtf8Line(result.StandardOutput, ref probeOffset);
                if (firstLine != null && firstLine.StartsWith("ERR:", StringComparison.Ordinal))
                {
                    InvalidateConnectionState();
                    throw new IOException(
                        "Phone playlist folder '" + RemotePlaylistDirectory
                            + "' returned ADB error '" + firstLine + "'.");
                }
            }

            if (result.ExitCode != 0)
            {
                InvalidateConnectionState();
                throw new IOException(
                    "ADB failed while reading playlists from '" + RemotePlaylistDirectory + "'."
                        + FormatErrorDetail(result.StandardError));
            }

            try
            {
                return ParsePlaylistSnapshot(result.StandardOutput, RemotePlaylistDirectory);
            }
            catch (IOException)
            {
                InvalidateConnectionState();
                throw;
            }
        }

        public IReadOnlyList<string> ReadMediaPaths() =>
            ReadMediaPaths(CancellationToken.None, progress: null);

        public IReadOnlyList<string> ReadMediaPaths(
            CancellationToken cancellationToken,
            IProgress<PhoneMediaTraversalProgress>? progress = null) =>
            ReadMediaTracks(cancellationToken, progress)
                .Select(track => track.Path)
                .ToList();

        public IReadOnlyList<PhoneMediaTrack> ReadMediaTracks() =>
            ReadMediaTracks(CancellationToken.None, progress: null);

        public IReadOnlyList<PhoneMediaTrack> ReadMediaTracks(
            CancellationToken cancellationToken,
            IProgress<PhoneMediaTraversalProgress>? progress = null)
        {
            if (RemoteMediaDirectory == null)
            {
                throw new InvalidOperationException(
                    "A media folder is required to read phone media paths.");
            }

            string serial = GetSerialForOperation(cancellationToken);
            if (TryReadMediaTracksFromMediaStore(
                serial,
                includeMetadata: true,
                cancellationToken,
                progress,
                out List<PhoneMediaTrack> mediaStoreTracks,
                out bool metadataQueryFailed))
            {
                return mediaStoreTracks;
            }

            if (metadataQueryFailed
                && TryReadMediaTracksFromMediaStore(
                    serial,
                    includeMetadata: false,
                    cancellationToken,
                    progress,
                    out List<PhoneMediaTrack> pathOnlyMediaStoreTracks,
                    out _))
            {
                return pathOnlyMediaStoreTracks;
            }

            return ReadMediaPathsFromFilesystem(serial, cancellationToken, progress)
                .Select(path => new PhoneMediaTrack(path))
                .ToList();
        }

        internal static bool TryParseMediaStoreDataRow(string line, out string path)
        {
            path = string.Empty;
            if (string.IsNullOrEmpty(line)
                || !line.StartsWith("Row:", StringComparison.Ordinal))
            {
                return false;
            }

            const string marker = "_data=";
            int markerIndex = line.LastIndexOf(marker, StringComparison.Ordinal);
            if (markerIndex < 0)
            {
                return false;
            }

            string raw = line.Substring(markerIndex + marker.Length).TrimEnd('\r');
            if (string.IsNullOrWhiteSpace(raw)
                || string.Equals(raw, "NULL", StringComparison.Ordinal))
            {
                return false;
            }

            path = raw;
            return true;
        }

        internal static bool TryParseMediaStoreTrackRow(
            string line,
            out string fullPath,
            out string? artist,
            out string? albumArtist,
            out string? album,
            out string? title,
            out int? durationSeconds,
            out int? discNumber,
            out int? trackNumber,
            out long? sizeBytes) =>
            TryParseMediaStoreTrackRow(
                line,
                out fullPath,
                out artist,
                out albumArtist,
                out album,
                out title,
                out durationSeconds,
                out discNumber,
                out trackNumber,
                out sizeBytes,
                out _);

        internal static bool TryParseMediaStoreTrackRow(
            string line,
            out string fullPath,
            out string? artist,
            out string? albumArtist,
            out string? album,
            out string? title,
            out int? durationSeconds,
            out int? discNumber,
            out int? trackNumber,
            out long? sizeBytes,
            out long? modifiedEpochSeconds)
        {
            fullPath = string.Empty;
            artist = null;
            albumArtist = null;
            album = null;
            title = null;
            durationSeconds = null;
            discNumber = null;
            trackNumber = null;
            sizeBytes = null;
            modifiedEpochSeconds = null;

            if (string.IsNullOrEmpty(line)
                || !line.StartsWith("Row:", StringComparison.Ordinal))
            {
                return false;
            }

            const string durationMarker = " duration=";
            const string sizeMarker = ", _size=";
            const string modifiedMarker = ", date_modified=";
            const string trackMarker = ", track=";
            const string artistMarker = ", artist=";
            const string albumArtistMarker = ", album_artist=";
            const string albumMarker = ", album=";
            const string titleMarker = ", title=";
            const string dataMarker = ", _data=";

            int durationIndex = line.IndexOf(durationMarker, StringComparison.Ordinal);
            int sizeIndex = durationIndex < 0
                ? -1
                : line.IndexOf(sizeMarker, durationIndex + durationMarker.Length, StringComparison.Ordinal);
            int modifiedIndex = sizeIndex < 0
                ? -1
                : line.IndexOf(modifiedMarker, sizeIndex + sizeMarker.Length, StringComparison.Ordinal);
            int trackSearchStart = modifiedIndex >= 0
                ? modifiedIndex + modifiedMarker.Length
                : (sizeIndex < 0 ? -1 : sizeIndex + sizeMarker.Length);
            int trackIndex = trackSearchStart < 0
                ? -1
                : line.IndexOf(trackMarker, trackSearchStart, StringComparison.Ordinal);
            if (modifiedIndex >= 0 && trackIndex >= 0 && modifiedIndex > trackIndex)
            {
                modifiedIndex = -1;
            }

            int artistIndex = trackIndex < 0
                ? -1
                : line.IndexOf(artistMarker, trackIndex + trackMarker.Length, StringComparison.Ordinal);
            int albumArtistIndex = artistIndex < 0
                ? -1
                : line.IndexOf(albumArtistMarker, artistIndex + artistMarker.Length, StringComparison.Ordinal);
            int albumIndex = albumArtistIndex < 0
                ? -1
                : line.IndexOf(albumMarker, albumArtistIndex + albumArtistMarker.Length, StringComparison.Ordinal);
            int titleIndex = albumIndex < 0
                ? -1
                : line.IndexOf(titleMarker, albumIndex + albumMarker.Length, StringComparison.Ordinal);
            int dataIndex = titleIndex < 0
                ? -1
                : line.LastIndexOf(dataMarker, StringComparison.Ordinal);

            if (durationIndex < 0
                || sizeIndex < 0
                || trackIndex < 0
                || artistIndex < 0
                || albumArtistIndex < 0
                || albumIndex < 0
                || titleIndex < 0
                || dataIndex < titleIndex + titleMarker.Length)
            {
                return TryParseMediaStoreDataRow(line, out fullPath);
            }

            string rawPath = line.Substring(dataIndex + dataMarker.Length).TrimEnd('\r');
            if (string.IsNullOrWhiteSpace(rawPath)
                || string.Equals(rawPath, "NULL", StringComparison.Ordinal))
            {
                return false;
            }

            string rawDuration = SliceField(line, durationIndex + durationMarker.Length, sizeIndex);
            string rawSize = SliceField(
                line,
                sizeIndex + sizeMarker.Length,
                modifiedIndex >= 0 ? modifiedIndex : trackIndex);
            string rawModified = modifiedIndex >= 0
                ? SliceField(line, modifiedIndex + modifiedMarker.Length, trackIndex)
                : string.Empty;
            string rawTrack = SliceField(line, trackIndex + trackMarker.Length, artistIndex);
            string rawArtist = SliceField(line, artistIndex + artistMarker.Length, albumArtistIndex);
            string rawAlbumArtist = SliceField(line, albumArtistIndex + albumArtistMarker.Length, albumIndex);
            string rawAlbum = SliceField(line, albumIndex + albumMarker.Length, titleIndex);
            string rawTitle = SliceField(line, titleIndex + titleMarker.Length, dataIndex);

            if (long.TryParse(rawDuration, NumberStyles.Integer, CultureInfo.InvariantCulture, out long durationMs)
                && durationMs > 0)
            {
                durationSeconds = (int)Math.Round(durationMs / 1000.0, MidpointRounding.AwayFromZero);
            }

            if (long.TryParse(rawSize, NumberStyles.Integer, CultureInfo.InvariantCulture, out long parsedSize)
                && parsedSize > 0)
            {
                sizeBytes = parsedSize;
            }

            if (rawModified.Length > 0
                && long.TryParse(rawModified, NumberStyles.Integer, CultureInfo.InvariantCulture, out long parsedModified)
                && parsedModified > 0)
            {
                modifiedEpochSeconds = parsedModified;
            }

            if (int.TryParse(rawTrack, NumberStyles.Integer, CultureInfo.InvariantCulture, out int encodedTrack)
                && encodedTrack > 0)
            {
                if (encodedTrack >= 1000)
                {
                    discNumber = encodedTrack / 1000;
                    int remainder = encodedTrack % 1000;
                    trackNumber = remainder > 0 ? remainder : (int?)null;
                }
                else
                {
                    trackNumber = encodedTrack;
                }
            }

            fullPath = rawPath;
            artist = CleanMediaStoreTag(rawArtist);
            albumArtist = CleanMediaStoreTag(rawAlbumArtist);
            album = CleanMediaStoreTag(rawAlbum);
            title = CleanMediaStoreTag(rawTitle);
            return true;
        }

        private static string SliceField(string line, int start, int end) =>
            end > start ? line.Substring(start, end - start) : string.Empty;

        private static string? CleanMediaStoreTag(string raw)
        {
            string trimmed = raw.Trim();
            if (trimmed.Length == 0
                || string.Equals(trimmed, "NULL", StringComparison.Ordinal)
                || string.Equals(trimmed, "<unknown>", StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }

            return trimmed;
        }

        private bool TryReadMediaTracksFromMediaStore(
            string serial,
            bool includeMetadata,
            CancellationToken cancellationToken,
            IProgress<PhoneMediaTraversalProgress>? progress,
            out List<PhoneMediaTrack> tracks,
            out bool queryFailed)
        {
            var collected = new List<PhoneMediaTrack>();
            tracks = collected;
            queryFailed = false;
            string mediaDir = RemoteMediaDirectory!;
            string mediaPrefix = mediaDir.TrimEnd('/') + "/";
            string rootPrefix = androidStorageRoot + "/";
            string whereClause = CanUseDirectSqlLikeFilter(mediaPrefix)
                ? " --where \"_data LIKE '" + mediaPrefix + "%'\""
                : string.Empty;
            string projection = includeMetadata
                ? "duration:_size:date_modified:track:artist:album_artist:album:title:_data"
                : "_data";
            string script =
                "content query --uri content://media/external/audio/media --projection " + projection
                + whereClause
                + " && printf '" + MediaEndSentinel + "\\n'";

            bool sawEnd = false;
            bool sawNoResultFound = false;
            int seenLines = 0;
            var timer = Stopwatch.StartNew();
            long lastReportMs = 0;
            StringBuilder? pendingRow = null;

            void FlushPendingRow()
            {
                if (pendingRow == null)
                {
                    return;
                }

                string record = pendingRow.ToString();
                pendingRow = null;
                string fullPath;
                string? artist = null;
                string? albumArtist = null;
                string? album = null;
                string? title = null;
                int? durationSeconds = null;
                int? discNumber = null;
                int? trackNumber = null;
                long? sizeBytes = null;
                long? modifiedEpochSeconds = null;
                if (includeMetadata)
                {
                    if (!TryParseMediaStoreTrackRow(
                        record,
                        out fullPath,
                        out artist,
                        out albumArtist,
                        out album,
                        out title,
                        out durationSeconds,
                        out discNumber,
                        out trackNumber,
                        out sizeBytes,
                        out modifiedEpochSeconds))
                    {
                        return;
                    }
                }
                else if (!TryParseMediaStoreDataRow(record, out fullPath))
                {
                    return;
                }

                if (!fullPath.StartsWith(mediaPrefix, StringComparison.OrdinalIgnoreCase))
                {
                    return;
                }

                seenLines++;
                if (seenLines > MaximumMediaObjectCount)
                {
                    throw new InvalidOperationException(
                        "The phone media folder contains more than "
                            + MaximumMediaObjectCount + " files.");
                }

                string relative = StripAndroidRootPrefix(fullPath, rootPrefix);
                if (IsSafeRelativeMediaPath(relative))
                {
                    collected.Add(new PhoneMediaTrack(
                        relative,
                        artist: artist,
                        albumArtist: albumArtist,
                        album: album,
                        title: title,
                        durationSeconds: durationSeconds,
                        discNumber: discNumber,
                        trackNumber: trackNumber,
                        sizeBytes: sizeBytes,
                        modifiedEpochSeconds: modifiedEpochSeconds));
                }

                long nowMs = timer.ElapsedMilliseconds;
                if (progress != null
                    && (seenLines % MediaProgressFileBatch == 0
                        || nowMs - lastReportMs >= MediaProgressIntervalMilliseconds))
                {
                    lastReportMs = nowMs;
                    progress.Report(new PhoneMediaTraversalProgress(
                        seenLines,
                        0,
                        1,
                        collected.Count));
                }
            }

            progress?.Report(new PhoneMediaTraversalProgress(0, 0, 1, 0));

            AdbProcessResult result = RunAdbStreamingLines(
                new[] { "-s", serial, "exec-out", script },
                line =>
                {
                    if (string.Equals(line, MediaEndSentinel, StringComparison.Ordinal))
                    {
                        FlushPendingRow();
                        sawEnd = true;
                        return;
                    }

                    if (line.StartsWith("Row:", StringComparison.Ordinal))
                    {
                        FlushPendingRow();
                        pendingRow = new StringBuilder(line);
                        return;
                    }

                    if (pendingRow != null)
                    {
                        pendingRow.Append(' ').Append(line);
                        return;
                    }

                    if (string.Equals(line.Trim(), "No result found.", StringComparison.OrdinalIgnoreCase))
                    {
                        sawNoResultFound = true;
                    }
                },
                cancellationToken);

            FlushPendingRow();

            if (result.ExitCode != 0
                || !sawEnd
                || (includeMetadata
                    && collected.Count == 0
                    && (!sawNoResultFound || !string.IsNullOrWhiteSpace(result.StandardError))))
            {
                queryFailed = true;
                return false;
            }

            if (collected.Count == 0)
            {
                return false;
            }

            progress?.Report(new PhoneMediaTraversalProgress(
                seenLines,
                1,
                0,
                collected.Count));
            return true;
        }

        private List<string> ReadMediaPathsFromFilesystem(
            string serial,
            CancellationToken cancellationToken,
            IProgress<PhoneMediaTraversalProgress>? progress)
        {
            string dirArg = EncodePosixUtf8Arg(RemoteMediaDirectory!);
            string script =
                "if [ ! -d " + dirArg + " ]; then printf '" + MediaNoDirSentinel + "\\n'; exit 2; fi; "
                + "find " + dirArg + "/ -type f 2>/dev/null && printf '" + MediaEndSentinel + "\\n'";

            var paths = new List<string>();
            string rootPrefix = androidStorageRoot + "/";
            bool sawEnd = false;
            bool sawNoDir = false;
            int seenLines = 0;
            var timer = Stopwatch.StartNew();
            long lastReportMs = 0;

            progress?.Report(new PhoneMediaTraversalProgress(0, 0, 1, 0));

            AdbProcessResult result = RunAdbStreamingLines(
                new[] { "-s", serial, "exec-out", script },
                line =>
                {
                    if (string.Equals(line, MediaEndSentinel, StringComparison.Ordinal))
                    {
                        sawEnd = true;
                        return;
                    }

                    if (string.Equals(line, MediaNoDirSentinel, StringComparison.Ordinal))
                    {
                        sawNoDir = true;
                        return;
                    }

                    if (string.IsNullOrWhiteSpace(line))
                    {
                        return;
                    }

                    seenLines++;
                    if (seenLines > MaximumMediaObjectCount)
                    {
                        throw new InvalidOperationException(
                            "The phone media folder contains more than "
                                + MaximumMediaObjectCount + " files.");
                    }

                    string relative = StripAndroidRootPrefix(line, rootPrefix);
                    if (IsSafeRelativeMediaPath(relative))
                    {
                        paths.Add(relative);
                    }

                    long nowMs = timer.ElapsedMilliseconds;
                    if (progress != null
                        && (seenLines % MediaProgressFileBatch == 0
                            || nowMs - lastReportMs >= MediaProgressIntervalMilliseconds))
                    {
                        lastReportMs = nowMs;
                        progress.Report(new PhoneMediaTraversalProgress(
                            seenLines,
                            0,
                            1,
                            paths.Count));
                    }
                },
                cancellationToken);

            if (sawNoDir)
            {
                throw new IOException(
                    "Phone media folder '" + RemoteMediaDirectory
                        + "' was not found on device '" + serial + "'.");
            }

            if (result.ExitCode != 0 || !sawEnd)
            {
                throw new IOException(
                    "ADB media scan of '" + RemoteMediaDirectory
                        + "' did not complete cleanly."
                        + FormatErrorDetail(result.StandardError));
            }

            progress?.Report(new PhoneMediaTraversalProgress(
                seenLines,
                1,
                0,
                paths.Count));
            return paths;
        }

        private static bool CanUseDirectSqlLikeFilter(string prefix)
        {
            for (int index = 0; index < prefix.Length; index++)
            {
                char ch = prefix[index];
                if (ch < 0x20 || ch > 0x7E
                    || ch == '\'' || ch == '"' || ch == '%' || ch == '_' || ch == '\\'
                    || ch == '$' || ch == '`')
                {
                    return false;
                }
            }

            return true;
        }

        public byte[]? Read(string backingName) =>
            Read(backingName, CancellationToken.None);

        public byte[]? Read(string backingName, CancellationToken cancellationToken)
        {
            ValidateBackingName(backingName);
            return ReadRemoteFileCore(backingName, cancellationToken);
        }

        public byte[]? ReadSidecar(string fileName, CancellationToken cancellationToken = default)
        {
            ValidateSidecarFileName(fileName);
            return ReadRemoteFileCore(fileName, cancellationToken);
        }

        private byte[]? ReadRemoteFileCore(string fileName, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            string serial = GetSerialForOperation(cancellationToken);
            string dirArg = EncodePosixUtf8Arg(RemotePlaylistDirectory);
            string targetArg = EncodePosixUtf8Arg(
                CombineAndroidPath(RemotePlaylistDirectory, fileName));
            string script =
                "if [ ! -d " + dirArg + " ]; then printf 'ERR:NO_DIR\\n'; exit 2; fi; "
                + "if [ -f " + targetArg + " ]; then "
                + "sz=$(wc -c < " + targetArg + " 2>/dev/null) || { printf 'ERR:STAT_FAILED\\n'; exit 3; }; "
                + "printf 'EXISTS\\n%s\\n' \"$sz\"; "
                + "cat < " + targetArg + " 2>/dev/null; "
                + "else printf 'MISSING\\n'; fi";
            AdbProcessResult result = RunAdb(
                new[] { "-s", serial, "exec-out", script },
                cancellationToken);
            if (result.StandardOutput.Length > 0)
            {
                int probeOffset = 0;
                string? status = ReadUtf8Line(result.StandardOutput, ref probeOffset);
                if (status != null && status.StartsWith("ERR:", StringComparison.Ordinal))
                {
                    InvalidateConnectionState();
                    throw new IOException(
                        "Phone playlist folder could not be accessed while reading '"
                            + fileName + "' (" + status + ").");
                }
            }

            if (result.ExitCode != 0)
            {
                InvalidateConnectionState();
                throw new IOException(
                    "ADB failed while reading '" + fileName + "'."
                        + FormatErrorDetail(result.StandardError));
            }

            try
            {
                byte[]? content = ParseSingleFileRead(result.StandardOutput, fileName);
                MarkRemoteDirectoryVerified();
                return content;
            }
            catch (IOException)
            {
                InvalidateConnectionState();
                throw;
            }
        }

        public void Replace(
            string backingName,
            byte[] content,
            CancellationToken cancellationToken = default)
        {
            ValidateBackingName(backingName);
            WriteRemoteFileAtomicCore(backingName, content, cancellationToken);
        }

        public void WriteSidecar(
            string fileName,
            byte[] content,
            CancellationToken cancellationToken = default)
        {
            ValidateSidecarFileName(fileName);
            WriteRemoteFileAtomicCore(fileName, content, cancellationToken);
        }

        private void WriteRemoteFileAtomicCore(
            string backingName,
            byte[] content,
            CancellationToken cancellationToken)
        {
            if (content == null)
            {
                throw new ArgumentNullException(nameof(content));
            }

            if (content.Length > MaximumPlaylistBytes)
            {
                throw new InvalidOperationException(
                    "File '" + backingName + "' exceeds the maximum size of "
                        + MaximumPlaylistBytes + " bytes.");
            }

            cancellationToken.ThrowIfCancellationRequested();
            string serial = GetSerialForOperation(cancellationToken);
            string remoteDirArg = EncodePosixUtf8Arg(RemotePlaylistDirectory);
            bool skippedDirectoryEnsure = IsRemoteDirectoryVerified();
            if (!skippedDirectoryEnsure)
            {
                RunShellCommandExpectOk(
                    serial,
                    "mkdir -p " + remoteDirArg,
                    "ensure playlist folder '" + RemotePlaylistDirectory + "'",
                    cancellationToken);
                MarkRemoteDirectoryVerified();
            }

            string token = Guid.NewGuid().ToString("N");
            string localTempPath = Path.Combine(
                Path.GetTempPath(),
                "shmembee-adb-" + token + ".tmp");
            string remoteTempPath = CombineAndroidPath(
                RemotePlaylistDirectory,
                ".shmembee-" + token + ".tmp");
            string remoteTargetPath = CombineAndroidPath(
                RemotePlaylistDirectory,
                backingName);

            bool attemptedPush = false;
            try
            {
                File.WriteAllBytes(localTempPath, content);
                cancellationToken.ThrowIfCancellationRequested();

                attemptedPush = true;
                AdbProcessResult pushResult = RunAdb(
                    new[] { "-s", serial, "push", localTempPath, remoteTempPath },
                    cancellationToken);
                if (pushResult.ExitCode != 0 && skippedDirectoryEnsure)
                {
                    InvalidateConnectionState();
                    serial = ResolveDeviceSerial(cancellationToken);
                    RunShellCommandExpectOk(
                        serial,
                        "mkdir -p " + remoteDirArg,
                        "ensure playlist folder '" + RemotePlaylistDirectory + "'",
                        cancellationToken);
                    MarkRemoteDirectoryVerified();
                    pushResult = RunAdb(
                        new[] { "-s", serial, "push", localTempPath, remoteTempPath },
                        cancellationToken);
                }

                if (pushResult.ExitCode != 0)
                {
                    InvalidateConnectionState();
                    throw new IOException(
                        "ADB push failed for '" + backingName + "'."
                            + FormatErrorDetail(pushResult.StandardError, DecodeUtf8(pushResult.StandardOutput)));
                }

                cancellationToken.ThrowIfCancellationRequested();

                string moveCmd = "mv -f -- "
                    + EncodePosixUtf8Arg(remoteTempPath) + " "
                    + EncodePosixUtf8Arg(remoteTargetPath);
                RunShellCommandWithMediaScanExpectOk(
                    serial,
                    moveCmd,
                    remoteTargetPath,
                    "promote '" + backingName + "'",
                    cancellationToken);
                attemptedPush = false;
            }
            catch
            {
                if (attemptedPush)
                {
                    TryDeleteRemotePath(serial, remoteTempPath);
                }

                throw;
            }
            finally
            {
                TryDeleteLocalFile(localTempPath);
            }
        }

        private static void ValidateSidecarFileName(string fileName)
        {
            if (string.IsNullOrWhiteSpace(fileName)
                || fileName.IndexOf('/') >= 0
                || fileName.IndexOf('\\') >= 0
                || fileName.IndexOfAny(ControlChars) >= 0
                || fileName[0] == '.'
                || fileName.EndsWith(".m3u", StringComparison.OrdinalIgnoreCase)
                || fileName.EndsWith(".m3u8", StringComparison.OrdinalIgnoreCase))
            {
                throw new ArgumentException("Invalid sidecar file name: " + fileName, nameof(fileName));
            }
        }

        public void Delete(
            string backingName,
            CancellationToken cancellationToken = default)
        {
            ValidateBackingName(backingName);
            cancellationToken.ThrowIfCancellationRequested();
            string serial = GetSerialForOperation(cancellationToken);
            string remoteTarget = CombineAndroidPath(RemotePlaylistDirectory, backingName);
            RunShellCommandWithMediaScanExpectOk(
                serial,
                "rm -f -- " + EncodePosixUtf8Arg(remoteTarget),
                remoteTarget,
                "delete '" + backingName + "'",
                cancellationToken);
        }

        public string ResolveDeviceSerial(CancellationToken cancellationToken = default)
        {
            AdbProcessResult result = RunAdb(DevicesArguments, cancellationToken);
            if (result.ExitCode != 0 && IsTransientDaemonError(result.StandardError))
            {
                cancellationToken.ThrowIfCancellationRequested();
                result = RunAdb(DevicesArguments, cancellationToken);
            }

            if (result.ExitCode != 0)
            {
                InvalidateConnectionState();
                throw new IOException(
                    "ADB failed while listing connected Android devices."
                        + FormatErrorDetail(result.StandardError, DecodeUtf8(result.StandardOutput)));
            }

            List<AdbDeviceEntry> devices = ParseAdbDevices(DecodeUtf8(result.StandardOutput));
            if (configuredSerial.Length > 0)
            {
                AdbDeviceEntry? match = devices.FirstOrDefault(item =>
                    string.Equals(item.Serial, configuredSerial, StringComparison.Ordinal));
                if (match == null)
                {
                    InvalidateConnectionState();
                    throw new IOException(
                        "Configured Android device '" + configuredSerial
                            + "' is not connected over ADB. Connect your phone with USB Debugging enabled and try again.");
                }

                EnsureDeviceReady(match);
                CacheResolvedSerial(match.Serial);
                return match.Serial;
            }

            List<AdbDeviceEntry> ready = devices
                .Where(item => string.Equals(item.State, "device", StringComparison.OrdinalIgnoreCase))
                .ToList();
            if (ready.Count == 1)
            {
                CacheResolvedSerial(ready[0].Serial);
                return ready[0].Serial;
            }

            InvalidateConnectionState();
            if (ready.Count > 1)
            {
                throw new IOException(
                    "Multiple Android devices are connected over ADB ("
                        + string.Join(", ", ready.Select(item => item.Serial))
                        + "). Disconnect extra devices or set DeviceSerial in settings.json.");
            }

            AdbDeviceEntry? pending = devices.FirstOrDefault();
            if (pending != null)
            {
                EnsureDeviceReady(pending);
            }

            throw new IOException(
                "No Android device is connected over ADB. Connect your phone via USB with USB Debugging enabled and try again.");
        }

        private string GetSerialForOperation(CancellationToken cancellationToken)
        {
            lock (stateGate)
            {
                if (!string.IsNullOrEmpty(cachedSerial)
                    && Stopwatch.GetTimestamp() < cachedSerialExpiryTicks)
                {
                    return cachedSerial!;
                }
            }

            return ResolveDeviceSerial(cancellationToken);
        }

        private void CacheResolvedSerial(string serial)
        {
            long ttlTicks = Stopwatch.Frequency * SerialCacheTtlSeconds;
            lock (stateGate)
            {
                if (!string.Equals(cachedSerial, serial, StringComparison.Ordinal))
                {
                    remoteDirectoryVerified = false;
                }

                cachedSerial = serial;
                cachedSerialExpiryTicks = Stopwatch.GetTimestamp() + ttlTicks;
            }
        }

        private void MarkRemoteDirectoryVerified()
        {
            lock (stateGate)
            {
                remoteDirectoryVerified = true;
            }
        }

        private bool IsRemoteDirectoryVerified()
        {
            lock (stateGate)
            {
                return remoteDirectoryVerified;
            }
        }

        private void InvalidateConnectionState()
        {
            lock (stateGate)
            {
                cachedSerial = null;
                cachedSerialExpiryTicks = 0;
                remoteDirectoryVerified = false;
            }
        }

        internal static string ResolveAdbExecutablePath(string? configuredPath)
        {
            if (!string.IsNullOrWhiteSpace(configuredPath))
            {
                return configuredPath!.Trim();
            }

            string localAppData = Environment.GetFolderPath(
                Environment.SpecialFolder.LocalApplicationData);
            if (!string.IsNullOrWhiteSpace(localAppData))
            {
                string sdkAdb = Path.Combine(
                    localAppData,
                    "Android",
                    "Sdk",
                    "platform-tools",
                    "adb.exe");
                if (File.Exists(sdkAdb))
                {
                    return sdkAdb;
                }
            }

            return "adb";
        }

        internal static string EncodePosixUtf8Arg(string value)
        {
            if (value == null)
            {
                throw new ArgumentNullException(nameof(value));
            }

            bool pureAscii = true;
            for (int index = 0; index < value.Length; index++)
            {
                char ch = value[index];
                if (ch < 0x20 || ch > 0x7E)
                {
                    pureAscii = false;
                    break;
                }
            }

            if (pureAscii)
            {
                return "'" + value.Replace("'", "'\\''") + "'";
            }

            string base64 = Convert.ToBase64String(Utf8NoBom.GetBytes(value));
            return "\"$(printf '%s' '" + base64 + "' | base64 -d)\"";
        }

        internal static List<AdbDeviceEntry> ParseAdbDevices(string output)
        {
            var devices = new List<AdbDeviceEntry>();
            if (string.IsNullOrWhiteSpace(output))
            {
                return devices;
            }

            using (var reader = new StringReader(output))
            {
                string? line;
                bool pastHeader = false;
                while ((line = reader.ReadLine()) != null)
                {
                    string trimmed = line.Trim();
                    if (trimmed.Length == 0 || trimmed[0] == '*')
                    {
                        continue;
                    }

                    if (!pastHeader)
                    {
                        if (trimmed.StartsWith("List of devices attached", StringComparison.OrdinalIgnoreCase))
                        {
                            pastHeader = true;
                        }

                        continue;
                    }

                    string[] parts = trimmed.Split(
                        WhitespaceSeparators,
                        StringSplitOptions.RemoveEmptyEntries);
                    if (parts.Length >= 2)
                    {
                        devices.Add(new AdbDeviceEntry(parts[0], parts[1]));
                    }
                }
            }

            return devices;
        }

        internal static IReadOnlyList<PhonePlaylistContent> ParseTarPlaylistArchive(
            byte[] archive,
            int startOffset,
            string remoteFolder)
        {
            const int blockSize = 512;
            var result = new List<PhonePlaylistContent>();
            var seenNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            int offset = startOffset;
            string? pendingLongName = null;
            bool sawEndOfArchive = false;

            while (offset + blockSize <= archive.Length)
            {
                if (IsZeroBlock(archive, offset, blockSize))
                {
                    sawEndOfArchive = true;
                    break;
                }

                byte typeFlag = archive[offset + 156];
                int size = ParseTarSize(archive, offset + 124, 12);
                if (size < 0 || size > MaximumPlaylistBytes)
                {
                    throw new IOException(
                        "ADB tar playlist archive reported an invalid entry size.");
                }

                string headerName = ReadTarString(archive, offset, 100);
                string prefix = ReadTarString(archive, offset + 345, 155);
                string entryName = pendingLongName
                    ?? (prefix.Length > 0 ? prefix + "/" + headerName : headerName);
                pendingLongName = null;

                offset += blockSize;
                if (offset + size > archive.Length)
                {
                    throw new IOException(
                        "ADB tar playlist archive was truncated while reading '" + entryName + "'.");
                }

                int paddedSize = ((size + blockSize - 1) / blockSize) * blockSize;
                if (typeFlag == (byte)'L')
                {
                    pendingLongName = Utf8NoBom.GetString(archive, offset, size).TrimEnd('\0');
                }
                else if (typeFlag == (byte)'x')
                {
                    pendingLongName = ParsePaxPath(archive, offset, size);
                }
                else if (typeFlag == 0 || typeFlag == (byte)'0')
                {
                    string leaf = entryName.StartsWith("./", StringComparison.Ordinal)
                        ? entryName.Substring(2)
                        : entryName;
                    if (IsPlaylistFileName(leaf))
                    {
                        if (!seenNames.Add(leaf))
                        {
                            throw new IOException(
                                "Phone playlist folder '" + remoteFolder
                                    + "' contains multiple playlists whose names differ only by case: '"
                                    + leaf + "'.");
                        }

                        var content = new byte[size];
                        Buffer.BlockCopy(archive, offset, content, 0, size);
                        result.Add(new PhonePlaylistContent(leaf, leaf, content));
                    }
                }

                if (offset + paddedSize > archive.Length)
                {
                    throw new IOException(
                        "ADB tar playlist archive ended unexpectedly after '" + entryName + "'.");
                }

                offset += paddedSize;
            }

            if (!sawEndOfArchive)
            {
                throw new IOException(
                    "ADB tar playlist archive for '" + remoteFolder
                        + "' ended without an end-of-archive marker.");
            }

            return result;
        }

        private static bool IsZeroBlock(byte[] buffer, int offset, int length)
        {
            for (int index = 0; index < length; index++)
            {
                if (buffer[offset + index] != 0)
                {
                    return false;
                }
            }

            return true;
        }

        private static string ReadTarString(byte[] buffer, int offset, int maxLength)
        {
            int length = 0;
            while (length < maxLength && buffer[offset + length] != 0)
            {
                length++;
            }

            return length == 0 ? string.Empty : Utf8NoBom.GetString(buffer, offset, length);
        }

        private static int ParseTarSize(byte[] buffer, int offset, int length)
        {
            // GNU base-256 binary size encoding sets high bit on first byte.
            if ((buffer[offset] & 0x80) != 0)
            {
                long value = 0;
                for (int index = 1; index < length; index++)
                {
                    value = (value << 8) | buffer[offset + index];
                    if (value > MaximumPlaylistBytes)
                    {
                        return -1;
                    }
                }

                return (int)value;
            }

            string octal = ReadTarString(buffer, offset, length).Trim(' ', '\0');
            if (octal.Length == 0)
            {
                return 0;
            }

            try
            {
                return Convert.ToInt32(octal, 8);
            }
            catch (FormatException)
            {
                return -1;
            }
            catch (OverflowException)
            {
                return -1;
            }
        }

        private static string? ParsePaxPath(byte[] buffer, int offset, int length)
        {
            string text = Utf8NoBom.GetString(buffer, offset, length);
            using (var reader = new StringReader(text))
            {
                string? line;
                while ((line = reader.ReadLine()) != null)
                {
                    int space = line.IndexOf(' ');
                    if (space < 0)
                    {
                        continue;
                    }

                    string record = line.Substring(space + 1);
                    if (record.StartsWith("path=", StringComparison.Ordinal))
                    {
                        return record.Substring("path=".Length);
                    }
                }
            }

            return null;
        }

        internal static IReadOnlyList<PhonePlaylistContent> ParsePlaylistSnapshot(
            byte[] stdout,
            string remoteFolder)
        {
            var result = new List<PhonePlaylistContent>();
            var seenNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            int offset = 0;

            while (offset < stdout.Length)
            {
                string? tag = ReadUtf8Line(stdout, ref offset);
                if (tag == null)
                {
                    break;
                }

                if (string.Equals(tag, "END", StringComparison.Ordinal))
                {
                    return result;
                }

                if (tag.StartsWith("ERR:", StringComparison.Ordinal))
                {
                    throw new IOException(
                        "Phone playlist folder '" + remoteFolder + "' returned ADB error '" + tag + "'.");
                }

                if (!string.Equals(tag, "FILE", StringComparison.Ordinal))
                {
                    throw new IOException(
                        "Unexpected ADB playlist snapshot frame header '" + tag + "'.");
                }

                string? name = ReadUtf8Line(stdout, ref offset);
                string? sizeText = ReadUtf8Line(stdout, ref offset);
                if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(sizeText))
                {
                    throw new IOException(
                        "ADB playlist snapshot frame ended unexpectedly before file metadata.");
                }

                if (!int.TryParse(
                    sizeText!.Trim(),
                    NumberStyles.Integer,
                    CultureInfo.InvariantCulture,
                    out int byteCount)
                    || byteCount < 0
                    || byteCount > MaximumPlaylistBytes)
                {
                    throw new IOException(
                        "ADB playlist snapshot reported an invalid file size '" + sizeText
                            + "' for '" + name + "'.");
                }

                if (offset + byteCount > stdout.Length)
                {
                    throw new IOException(
                        "ADB playlist snapshot was truncated while reading '" + name + "'.");
                }

                var content = new byte[byteCount];
                Buffer.BlockCopy(stdout, offset, content, 0, byteCount);
                offset += byteCount;

                if (IsPlaylistFileName(name!))
                {
                    if (!seenNames.Add(name!))
                    {
                        throw new IOException(
                            "Phone playlist folder '" + remoteFolder
                                + "' contains multiple playlists whose names differ only by case: '"
                                + name + "'.");
                    }

                    result.Add(new PhonePlaylistContent(name!, name!, content));
                }
            }

            throw new IOException(
                "ADB playlist snapshot for '" + remoteFolder
                    + "' terminated without an END marker (the connection may have been interrupted).");
        }

        internal static byte[]? ParseSingleFileRead(byte[] stdout, string backingName)
        {
            int offset = 0;
            string? status = ReadUtf8Line(stdout, ref offset);
            if (string.Equals(status, "MISSING", StringComparison.Ordinal))
            {
                return null;
            }

            if (status != null && status.StartsWith("ERR:", StringComparison.Ordinal))
            {
                throw new IOException(
                    "Phone playlist folder could not be accessed while reading '"
                        + backingName + "' (" + status + ").");
            }

            if (!string.Equals(status, "EXISTS", StringComparison.Ordinal))
            {
                throw new IOException(
                    "Unexpected ADB read response for '" + backingName
                        + "' (the phone connection may have been interrupted).");
            }

            string? sizeText = ReadUtf8Line(stdout, ref offset);
            if (string.IsNullOrWhiteSpace(sizeText)
                || !int.TryParse(
                    sizeText!.Trim(),
                    NumberStyles.Integer,
                    CultureInfo.InvariantCulture,
                    out int byteCount)
                || byteCount < 0
                || byteCount > MaximumPlaylistBytes)
            {
                throw new IOException(
                    "ADB read reported an invalid byte count for '" + backingName + "'.");
            }

            if (offset + byteCount != stdout.Length)
            {
                throw new IOException(
                    "ADB read for '" + backingName + "' expected " + byteCount
                        + " byte(s) but received " + (stdout.Length - offset) + ".");
            }

            var content = new byte[byteCount];
            Buffer.BlockCopy(stdout, offset, content, 0, byteCount);
            return content;
        }

        private void RunShellCommandExpectOk(
            string serial,
            string shellCommand,
            string description,
            CancellationToken cancellationToken)
        {
            string wrapped = shellCommand + " && printf '" + OkSentinel + "\\n'";
            AdbProcessResult result = RunAdb(
                new[] { "-s", serial, "shell", wrapped },
                cancellationToken);
            string stdout = DecodeUtf8(result.StandardOutput);
            if (result.ExitCode != 0 || stdout.IndexOf(OkSentinel, StringComparison.Ordinal) < 0)
            {
                InvalidateConnectionState();
                throw new IOException(
                    "ADB failed to " + description + "."
                        + FormatErrorDetail(result.StandardError, stdout));
            }
        }

        private void RunShellCommandWithMediaScanExpectOk(
            string serial,
            string shellCommand,
            string remoteTargetPath,
            string description,
            CancellationToken cancellationToken)
        {
            string targetArg = EncodePosixUtf8Arg(remoteTargetPath);
            string scanCommand = "content call --uri content://media --method scan_file --arg " + targetArg;
            string wrapped = shellCommand
                + " && { printf '" + OkSentinel + "\\n'; "
                + "(if command -v timeout >/dev/null 2>&1; then timeout 5 " + scanCommand
                + "; else " + scanCommand + " </dev/null >/dev/null 2>&1 & fi) </dev/null >/dev/null 2>&1 || true; }";
            AdbProcessResult result = RunAdb(
                new[] { "-s", serial, "shell", wrapped },
                cancellationToken);
            string stdout = DecodeUtf8(result.StandardOutput);
            if (result.ExitCode != 0 || stdout.IndexOf(OkSentinel, StringComparison.Ordinal) < 0)
            {
                InvalidateConnectionState();
                throw new IOException(
                    "ADB failed to " + description + "."
                        + FormatErrorDetail(result.StandardError, stdout));
            }
        }

        private static readonly int[] DaemonConnectRetryDelaysMs = { 300, 1000, 2000 };

        private AdbProcessResult RunAdb(
            IReadOnlyList<string> arguments,
            CancellationToken cancellationToken)
        {
            for (int attempt = 0; ; attempt++)
            {
                AdbProcessResult result;
                try
                {
                    result = processRunner.Run(adbPath, arguments, timeout, cancellationToken);
                }
                catch (TimeoutException exception)
                {
                    throw new IOException(
                        "ADB timed out after " + timeout.TotalSeconds.ToString("F0", CultureInfo.InvariantCulture)
                            + " seconds while communicating with the phone.",
                        exception);
                }
                catch (Win32Exception exception)
                {
                    throw new IOException(
                        "Could not start ADB at '" + adbPath
                            + "'. Install Android Platform Tools or check AdbPath in settings.json.",
                        exception);
                }

                if (result.ExitCode != 0
                    && attempt < DaemonConnectRetryDelaysMs.Length
                    && IsDaemonConnectError(result.StandardError))
                {
                    WaitWithCancellation(DaemonConnectRetryDelaysMs[attempt], cancellationToken);
                    continue;
                }

                return result;
            }
        }

        private AdbProcessResult RunAdbStreamingLines(
            IReadOnlyList<string> arguments,
            Action<string> onLine,
            CancellationToken cancellationToken)
        {
            for (int attempt = 0; ; attempt++)
            {
                bool receivedAnyLine = false;
                AdbProcessResult result;
                try
                {
                    result = processRunner.RunStreamingLines(
                        adbPath,
                        arguments,
                        timeout,
                        line =>
                        {
                            receivedAnyLine = true;
                            onLine(line);
                        },
                        cancellationToken);
                }
                catch (TimeoutException exception)
                {
                    throw new IOException(
                        "ADB timed out while scanning phone media paths.",
                        exception);
                }
                catch (Win32Exception exception)
                {
                    throw new IOException(
                        "Could not start ADB at '" + adbPath
                            + "'. Install Android Platform Tools or check AdbPath in settings.json.",
                        exception);
                }

                if (result.ExitCode != 0
                    && !receivedAnyLine
                    && attempt < DaemonConnectRetryDelaysMs.Length
                    && IsDaemonConnectError(result.StandardError))
                {
                    WaitWithCancellation(DaemonConnectRetryDelaysMs[attempt], cancellationToken);
                    continue;
                }

                return result;
            }
        }

        private static void WaitWithCancellation(int milliseconds, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (milliseconds <= 0)
            {
                return;
            }

            if (cancellationToken.WaitHandle.WaitOne(milliseconds))
            {
                cancellationToken.ThrowIfCancellationRequested();
            }
        }

        private void TryDeleteRemotePath(string serial, string remotePath)
        {
            try
            {
                processRunner.Run(
                    adbPath,
                    new[] { "-s", serial, "shell", "rm -f -- " + EncodePosixUtf8Arg(remotePath) },
                    TimeSpan.FromSeconds(10),
                    CancellationToken.None);
            }
            catch (Exception exception) when (
                exception is IOException
                || exception is TimeoutException
                || exception is Win32Exception
                || exception is InvalidOperationException)
            {
            }
        }

        private static void TryDeleteLocalFile(string path)
        {
            try
            {
                if (File.Exists(path))
                {
                    File.Delete(path);
                }
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }

        private static void EnsureDeviceReady(AdbDeviceEntry device)
        {
            if (string.Equals(device.State, "device", StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            if (string.Equals(device.State, "unauthorized", StringComparison.OrdinalIgnoreCase)
                || string.Equals(device.State, "authorizing", StringComparison.OrdinalIgnoreCase))
            {
                throw new IOException(
                    "Android device '" + device.Serial
                        + "' is waiting for USB debugging authorization. Unlock your phone, check 'Always allow from this computer', tap Allow, then try again.");
            }

            if (string.Equals(device.State, "offline", StringComparison.OrdinalIgnoreCase))
            {
                throw new IOException(
                    "Android device '" + device.Serial
                        + "' is offline over ADB. Reconnect the USB cable and try again.");
            }

            throw new IOException(
                "Android device '" + device.Serial + "' is in ADB state '" + device.State
                    + "' and cannot be accessed right now.");
        }

        private static string? ReadUtf8Line(byte[] buffer, ref int offset)
        {
            if (offset >= buffer.Length)
            {
                return null;
            }

            int start = offset;
            while (offset < buffer.Length && buffer[offset] != (byte)'\n')
            {
                offset++;
            }

            int length = offset - start;
            if (offset < buffer.Length && buffer[offset] == (byte)'\n')
            {
                offset++;
            }

            if (length > 0 && buffer[start + length - 1] == (byte)'\r')
            {
                length--;
            }

            return Utf8NoBom.GetString(buffer, start, length);
        }

        private static string DecodeUtf8(byte[] bytes) =>
            bytes.Length == 0 ? string.Empty : Utf8NoBom.GetString(bytes);

        private static string StripAndroidRootPrefix(string line, string rootPrefix)
        {
            string normalized = line.TrimEnd('\r').Replace('\\', '/');
            if (normalized.StartsWith(rootPrefix, StringComparison.OrdinalIgnoreCase))
            {
                return normalized.Substring(rootPrefix.Length);
            }

            return normalized.TrimStart('/');
        }

        private static bool IsSafeRelativeMediaPath(string relativePath)
        {
            if (string.IsNullOrWhiteSpace(relativePath))
            {
                return false;
            }

            string[] segments = relativePath.Split(SlashSeparator, StringSplitOptions.None);
            foreach (string segment in segments)
            {
                if (segment.Length == 0 || segment == "." || segment == "..")
                {
                    return false;
                }
            }

            return true;
        }

        private static bool IsPlaylistFileName(string name)
        {
            if (string.IsNullOrWhiteSpace(name)
                || name == "."
                || name == ".."
                || name.IndexOfAny(FolderSeparators) >= 0
                || name.IndexOfAny(ControlChars) >= 0)
            {
                return false;
            }

            string extension = Path.GetExtension(name);
            return string.Equals(extension, ".m3u", StringComparison.OrdinalIgnoreCase)
                || string.Equals(extension, ".m3u8", StringComparison.OrdinalIgnoreCase);
        }

        private static void ValidateBackingName(string backingName)
        {
            if (!IsPlaylistFileName(backingName))
            {
                throw new ArgumentException(
                    "The backing name must be a single .m3u or .m3u8 filename.",
                    nameof(backingName));
            }
        }

        private static string NormalizeRelativeFolder(string folder, string paramName)
        {
            if (string.IsNullOrWhiteSpace(folder))
            {
                throw new ArgumentException("A folder path is required.", paramName);
            }

            string[] segments = folder.Trim().Replace('\\', '/').Trim('/').Split('/');
            if (segments.Length == 0)
            {
                throw new ArgumentException("A folder path is required.", paramName);
            }

            foreach (string segment in segments)
            {
                if (string.IsNullOrWhiteSpace(segment)
                    || segment == "."
                    || segment == ".."
                    || segment.IndexOfAny(ControlChars) >= 0)
                {
                    throw new ArgumentException("Folder contains an unsafe path segment.", paramName);
                }
            }

            return string.Join("/", segments);
        }

        private static string NormalizeStorageRoot(string root)
        {
            if (string.IsNullOrWhiteSpace(root))
            {
                throw new ArgumentException(
                    "An Android storage root path is required.",
                    nameof(root));
            }

            string normalized = root.Trim().Replace('\\', '/').TrimEnd('/');
            if (normalized.Length == 0
                || normalized[0] != '/'
                || normalized.IndexOf("//", StringComparison.Ordinal) >= 0
                || normalized.IndexOfAny(ControlChars) >= 0
                || normalized.IndexOf("/../", StringComparison.Ordinal) >= 0
                || normalized.EndsWith("/..", StringComparison.Ordinal))
            {
                throw new ArgumentException(
                    "Android storage root must be a safe absolute path.",
                    nameof(root));
            }

            return normalized;
        }

        private static string CombineAndroidPath(string root, string relative) =>
            root.TrimEnd('/') + "/" + relative.TrimStart('/');

        private static bool IsDaemonConnectError(string stderr) =>
            !string.IsNullOrWhiteSpace(stderr)
            && (stderr.IndexOf("cannot connect to daemon", StringComparison.OrdinalIgnoreCase) >= 0
                || stderr.IndexOf("failed to start daemon", StringComparison.OrdinalIgnoreCase) >= 0
                || stderr.IndexOf("could not read ok from ADB Server", StringComparison.OrdinalIgnoreCase) >= 0);

        private static bool IsTransientDaemonError(string stderr) =>
            IsDaemonConnectError(stderr)
            || (!string.IsNullOrWhiteSpace(stderr)
                && (stderr.IndexOf("protocol fault", StringComparison.OrdinalIgnoreCase) >= 0
                    || stderr.IndexOf("connection reset", StringComparison.OrdinalIgnoreCase) >= 0));

        private static string FormatErrorDetail(string stderr, string? fallbackStdout = null)
        {
            string detail = string.IsNullOrWhiteSpace(stderr)
                ? (fallbackStdout ?? string.Empty).Trim()
                : stderr.Trim();
            if (detail.Length == 0)
            {
                return string.Empty;
            }

            if (detail.Length > 400)
            {
                detail = detail.Substring(0, 400) + "...";
            }

            return " Details: " + detail;
        }

        // ---------------- AUDIO LIBRARY SYNC (TAR STREAM / MOVE / DELETE / SCAN) ----------------

        public void PushAudioTarBatch(
            IReadOnlyList<AudioTarPushEntry> entries,
            IProgress<long>? bytesWrittenProgress = null,
            CancellationToken cancellationToken = default)
        {
            if (entries == null)
            {
                throw new ArgumentNullException(nameof(entries));
            }

            if (entries.Count == 0)
            {
                return;
            }

            string mediaDir = RequireRemoteMediaDirectory();
            foreach (AudioTarPushEntry entry in entries)
            {
                ValidateManagedAudioRelativePath(entry.PhoneRelativePath, mediaDir);
            }

            cancellationToken.ThrowIfCancellationRequested();
            string serial = GetSerialForOperation(cancellationToken);
            string token = Guid.NewGuid().ToString("N");
            string localTarPath = Path.Combine(
                Path.GetTempPath(),
                "shmembee-audio-" + token + ".tar");
            string remoteTarPath = "/data/local/tmp/shmembee-audio-" + token + ".tar";
            bool pushedRemoteTar = false;

            try
            {
                // Stage the batch into a local POSIX/PAX tar file and send via native `adb push`
                // (binary ADB SYNC protocol). On Windows, `adb shell -T` and `adb exec-in` corrupt
                // binary stdin (e.g. 0x1A Ctrl-Z EOF), causing toybox tar to abort with Illegal seek.
                using (var localStream = new FileStream(
                    localTarPath,
                    FileMode.Create,
                    FileAccess.Write,
                    FileShare.None,
                    65536))
                {
                    WritePosixTarArchive(localStream, entries, bytesWrittenProgress, cancellationToken);
                }

                cancellationToken.ThrowIfCancellationRequested();
                pushedRemoteTar = true;
                AdbProcessResult pushResult = RunAdb(
                    new[] { "-s", serial, "push", localTarPath, remoteTarPath },
                    cancellationToken);
                if (pushResult.ExitCode != 0 && IsTransientDaemonError(pushResult.StandardError))
                {
                    WaitWithCancellation(500, cancellationToken);
                    pushResult = RunAdb(
                        new[] { "-s", serial, "push", localTarPath, remoteTarPath },
                        cancellationToken);
                }

                if (pushResult.ExitCode != 0)
                {
                    InvalidateConnectionState();
                    throw new IOException(
                        "ADB push failed while staging audio tar batch (" + entries.Count + " file(s))."
                            + FormatErrorDetail(pushResult.StandardError, DecodeUtf8(pushResult.StandardOutput)));
                }

                cancellationToken.ThrowIfCancellationRequested();
                // -o ignores uid/gid chown and -m ignores utimensat on Android FUSE external storage,
                // preventing EPERM errors while leaving phone mtime at the current sync timestamp.
                string remoteTarArg = EncodePosixUtf8Arg(remoteTarPath);
                string command = "tar -xomf " + remoteTarArg
                    + " -C " + EncodePosixUtf8Arg(androidStorageRoot)
                    + " && rm -f -- " + remoteTarArg
                    + " && printf '" + OkSentinel + "\\n'";

                AdbProcessResult extractResult = RunAdb(
                    new[] { "-s", serial, "shell", command },
                    cancellationToken);
                string stdout = DecodeUtf8(extractResult.StandardOutput);
                if (extractResult.ExitCode != 0 || stdout.IndexOf(OkSentinel, StringComparison.Ordinal) < 0)
                {
                    InvalidateConnectionState();
                    throw new IOException(
                        "ADB failed while extracting audio tar batch (" + entries.Count + " file(s)) to '"
                            + androidStorageRoot + "'." + FormatErrorDetail(extractResult.StandardError, stdout));
                }

                pushedRemoteTar = false;
            }
            catch
            {
                if (pushedRemoteTar)
                {
                    TryDeleteRemotePath(serial, remoteTarPath);
                }

                throw;
            }
            finally
            {
                TryDeleteLocalFile(localTarPath);
            }
        }

        public void MoveAudioFiles(
            IReadOnlyList<AudioFileMove> moves,
            CancellationToken cancellationToken = default)
        {
            if (moves == null)
            {
                throw new ArgumentNullException(nameof(moves));
            }

            if (moves.Count == 0)
            {
                return;
            }

            string mediaDir = RequireRemoteMediaDirectory();
            string serial = GetSerialForOperation(cancellationToken);
            var candidateSourceDirs = new HashSet<string>(StringComparer.Ordinal);

            // Validate every move up front and decompose cyclic/chained/case-only renames
            // through temporary sibling paths so `mv -f` never clobbers another move's source
            // and Android case-insensitive FUSE renames succeed reliably.
            var validated = new List<(string SrcFull, string DstFull, string DstDir)>(moves.Count);
            var destSetCI = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (AudioFileMove move in moves)
            {
                string srcRel = ValidateManagedAudioRelativePath(move.SourceRelativePath, mediaDir);
                string dstRel = ValidateManagedAudioRelativePath(move.DestinationRelativePath, mediaDir);
                string srcFull = CombineAndroidPath(androidStorageRoot, srcRel);
                string dstFull = CombineAndroidPath(androidStorageRoot, dstRel);
                if (string.Equals(srcFull, dstFull, StringComparison.Ordinal))
                {
                    continue;
                }

                int slash = dstFull.LastIndexOf('/');
                string dstDir = slash > 0 ? dstFull.Substring(0, slash) : mediaDir;
                validated.Add((srcFull, dstFull, dstDir));
                destSetCI.Add(dstFull);
                CollectPrunableParentDirs(srcFull, mediaDir, candidateSourceDirs);
            }

            if (validated.Count == 0)
            {
                return;
            }

            string batchToken = Guid.NewGuid().ToString("N").Substring(0, 8);
            var executionSteps = new List<(string SrcFull, string DstFull, string DstDir)>(validated.Count * 2);
            var phaseTwo = new List<(string SrcFull, string DstFull, string DstDir)>(validated.Count);
            for (int i = 0; i < validated.Count; i++)
            {
                (string srcFull, string dstFull, string dstDir) = validated[i];
                // Stage any source that is also a destination (chains, cyclic swaps, or case-only renames)
                // into a unique temporary path in phase 1 so phase 2 never overwrites a pending source.
                if (destSetCI.Contains(srcFull))
                {
                    int srcSlash = srcFull.LastIndexOf('/');
                    string srcDir = srcSlash > 0 ? srcFull.Substring(0, srcSlash) : mediaDir;
                    string tempFull = srcDir + "/.shmembee-mv-" + batchToken + "-"
                        + i.ToString(CultureInfo.InvariantCulture) + ".tmp";
                    executionSteps.Add((srcFull, tempFull, srcDir));
                    phaseTwo.Add((tempFull, dstFull, dstDir));
                }
                else
                {
                    phaseTwo.Add((srcFull, dstFull, dstDir));
                }
            }

            executionSteps.AddRange(phaseTwo);

            const int batchSize = 25;
            for (int start = 0; start < executionSteps.Count; start += batchSize)
            {
                cancellationToken.ThrowIfCancellationRequested();
                int count = Math.Min(batchSize, executionSteps.Count - start);
                var script = new StringBuilder();
                script.Append("set -e; ");
                for (int i = 0; i < count; i++)
                {
                    (string srcFull, string dstFull, string dstDir) = executionSteps[start + i];
                    script.Append("mkdir -p -- ").Append(EncodePosixUtf8Arg(dstDir)).Append("; ");
                    script.Append("mv -f -- ")
                        .Append(EncodePosixUtf8Arg(srcFull))
                        .Append(' ')
                        .Append(EncodePosixUtf8Arg(dstFull))
                        .Append("; ");
                }

                script.Append("printf '").Append(OkSentinel).Append("\\n'");
                AdbProcessResult result = RunAdb(
                    new[] { "-s", serial, "shell", script.ToString() },
                    cancellationToken);
                string stdout = DecodeUtf8(result.StandardOutput);
                if (result.ExitCode != 0 || stdout.IndexOf(OkSentinel, StringComparison.Ordinal) < 0)
                {
                    InvalidateConnectionState();
                    throw new IOException(
                        "ADB failed while moving renamed audio files on phone."
                            + FormatErrorDetail(result.StandardError, stdout));
                }
            }

            PruneEmptyRemoteDirectories(serial, candidateSourceDirs, cancellationToken);
        }

        public void DeleteAudioFiles(
            IReadOnlyList<string> phoneRelativePaths,
            bool pruneEmptyDirectories,
            CancellationToken cancellationToken = default)
        {
            if (phoneRelativePaths == null)
            {
                throw new ArgumentNullException(nameof(phoneRelativePaths));
            }

            if (phoneRelativePaths.Count == 0)
            {
                return;
            }

            string mediaDir = RequireRemoteMediaDirectory();
            string serial = GetSerialForOperation(cancellationToken);
            var candidateDirs = new HashSet<string>(StringComparer.Ordinal);

            const int batchSize = 40;
            for (int start = 0; start < phoneRelativePaths.Count; start += batchSize)
            {
                cancellationToken.ThrowIfCancellationRequested();
                int count = Math.Min(batchSize, phoneRelativePaths.Count - start);
                var script = new StringBuilder();
                script.Append("rm -f --");
                for (int i = 0; i < count; i++)
                {
                    string rel = ValidateManagedAudioRelativePath(phoneRelativePaths[start + i], mediaDir);
                    string full = CombineAndroidPath(androidStorageRoot, rel);
                    script.Append(' ').Append(EncodePosixUtf8Arg(full));
                    if (pruneEmptyDirectories)
                    {
                        CollectPrunableParentDirs(full, mediaDir, candidateDirs);
                    }
                }

                script.Append(" && printf '").Append(OkSentinel).Append("\\n'");
                AdbProcessResult result = RunAdb(
                    new[] { "-s", serial, "shell", script.ToString() },
                    cancellationToken);
                string stdout = DecodeUtf8(result.StandardOutput);
                if (result.ExitCode != 0 || stdout.IndexOf(OkSentinel, StringComparison.Ordinal) < 0)
                {
                    InvalidateConnectionState();
                    throw new IOException(
                        "ADB failed while deleting obsolete audio files on phone."
                            + FormatErrorDetail(result.StandardError, stdout));
                }
            }

            if (pruneEmptyDirectories && candidateDirs.Count > 0)
            {
                PruneEmptyRemoteDirectories(serial, candidateDirs, cancellationToken);
            }
        }

        private void PruneEmptyRemoteDirectories(
            string serial,
            HashSet<string> candidateDirs,
            CancellationToken cancellationToken)
        {
            if (candidateDirs.Count == 0)
            {
                return;
            }

            const int batchSize = 40;
            List<string> deepestFirst = candidateDirs
                .OrderByDescending(dir => dir.Length)
                .ToList();
            for (int start = 0; start < deepestFirst.Count; start += batchSize)
            {
                cancellationToken.ThrowIfCancellationRequested();
                int count = Math.Min(batchSize, deepestFirst.Count - start);
                var script = new StringBuilder();
                for (int i = 0; i < count; i++)
                {
                    script.Append("rmdir -- ")
                        .Append(EncodePosixUtf8Arg(deepestFirst[start + i]))
                        .Append(" 2>/dev/null || true; ");
                }

                script.Append("printf '").Append(OkSentinel).Append("\\n'");
                try
                {
                    RunAdb(new[] { "-s", serial, "shell", script.ToString() }, cancellationToken);
                }
                catch (IOException)
                {
                    // Empty directory pruning is best-effort after files have already moved/deleted.
                    break;
                }
            }
        }

        public void NotifyMediaStoreAudioPaths(
            IReadOnlyList<string> phoneRelativePaths,
            CancellationToken cancellationToken = default)
        {
            if (phoneRelativePaths == null || phoneRelativePaths.Count == 0)
            {
                return;
            }

            string mediaDir = RequireRemoteMediaDirectory();
            string serial = GetSerialForOperation(cancellationToken);

            var uniqueFullPaths = new List<string>();
            var seenFullPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string rawPath in phoneRelativePaths)
            {
                string rel = ValidateManagedAudioRelativePath(rawPath, mediaDir);
                string full = CombineAndroidPath(androidStorageRoot, rel);
                if (seenFullPaths.Add(full))
                {
                    uniqueFullPaths.Add(full);
                }
            }

            if (uniqueFullPaths.Count == 0)
            {
                return;
            }

            // Each `content call --method scan_file` spawns an Android app_process JVM (~1.2s).
            // For small syncs (<= 8 files), scan each exact file path directly so additions,
            // updates, and deletions inside pruned directories all reconcile in a few seconds.
            const int maxDirectFileScans = 8;
            const int maxDirectoryScans = 8;
            if (uniqueFullPaths.Count <= maxDirectFileScans)
            {
                RunMediaStoreScanTargets(serial, uniqueFullPaths, cancellationToken);
                return;
            }

            // For medium syncs spanning <= 8 album folders, scan each parent directory once.
            var dirsToFiles = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
            foreach (string fullPath in uniqueFullPaths)
            {
                int slash = fullPath.LastIndexOf('/');
                string parentDir = slash > 0 ? fullPath.Substring(0, slash) : mediaDir;
                if (!parentDir.StartsWith(mediaDir, StringComparison.OrdinalIgnoreCase))
                {
                    parentDir = mediaDir;
                }

                if (!dirsToFiles.TryGetValue(parentDir, out List<string>? files))
                {
                    files = new List<string>();
                    dirsToFiles[parentDir] = files;
                }

                files.Add(fullPath);
            }

            if (dirsToFiles.Count <= maxDirectoryScans)
            {
                var script = new StringBuilder();
                script.Append("need_root=0; ");
                foreach (KeyValuePair<string, List<string>> pair in dirsToFiles)
                {
                    string dirArg = EncodePosixUtf8Arg(pair.Key);
                    script.Append("if [ -d ").Append(dirArg).Append(" ]; then ")
                        .Append("content call --uri content://media --method scan_file --arg ").Append(dirArg)
                        .Append(" >/dev/null 2>&1 || true; else ");
                    if (pair.Value.Count <= 4)
                    {
                        foreach (string deletedFile in pair.Value)
                        {
                            script.Append("content call --uri content://media --method scan_file --arg ")
                                .Append(EncodePosixUtf8Arg(deletedFile))
                                .Append(" >/dev/null 2>&1 || true; ");
                        }
                    }
                    else
                    {
                        script.Append("need_root=1; ");
                    }

                    script.Append("fi; ");
                }

                script.Append("if [ \"$need_root\" = \"1\" ]; then ")
                    .Append("content call --uri content://media --method scan_file --arg ")
                    .Append(EncodePosixUtf8Arg(mediaDir))
                    .Append(" >/dev/null 2>&1 || true; fi; ")
                    .Append("printf '").Append(OkSentinel).Append("\\n'");
                try
                {
                    RunAdb(new[] { "-s", serial, "shell", script.ToString() }, cancellationToken);
                }
                catch (IOException)
                {
                    // MediaStore scan notification is best-effort after files have already synced.
                }

                return;
            }

            // Large sync spanning many albums: a single recursive scan_file on RemoteMediaDirectory
            // reconciles all added, updated, moved, and deleted tracks inside MediaProvider (~15s
            // for 22k tracks vs. 20+ minutes of sequential per-file JVM spawns).
            RunMediaStoreScanTargets(serial, new[] { mediaDir }, cancellationToken);
        }

        private void RunMediaStoreScanTargets(
            string serial,
            IReadOnlyList<string> fullTargets,
            CancellationToken cancellationToken)
        {
            var script = new StringBuilder();
            foreach (string full in fullTargets)
            {
                script.Append("content call --uri content://media --method scan_file --arg ")
                    .Append(EncodePosixUtf8Arg(full))
                    .Append(" >/dev/null 2>&1 || true; ");
            }

            script.Append("printf '").Append(OkSentinel).Append("\\n'");
            try
            {
                RunAdb(new[] { "-s", serial, "shell", script.ToString() }, cancellationToken);
            }
            catch (IOException)
            {
                // MediaStore scan notification is best-effort after files have already synced.
            }
        }

        internal static void WritePosixTarArchive(
            Stream destination,
            IReadOnlyList<AudioTarPushEntry> entries,
            IProgress<long>? bytesWrittenProgress,
            CancellationToken cancellationToken)
        {
            long totalPayloadWritten = 0;
            byte[] zeroPad = new byte[512];

            foreach (AudioTarPushEntry entry in entries)
            {
                cancellationToken.ThrowIfCancellationRequested();
                string tarPath = entry.PhoneRelativePath.Trim().Replace('\\', '/').TrimStart('/');
                byte[] pathBytes = Utf8NoBom.GetBytes(tarPath);
                bool needsPax = pathBytes.Length > 99
                    || entry.OutputByteLength > 0x1FFFFFFFFL
                    || HasNonAscii(pathBytes);

                if (needsPax)
                {
                    byte[] paxPayload = BuildPaxExtendedHeader(tarPath, entry.OutputByteLength);
                    byte[] paxHeader = BuildUstarHeader(
                        "PaxHeaders/" + TruncateAsciiName(tarPath, 80),
                        paxPayload.Length,
                        entry.ModifiedEpochSeconds,
                        typeFlag: (byte)'x');
                    destination.Write(paxHeader, 0, 512);
                    destination.Write(paxPayload, 0, paxPayload.Length);
                    int paxRem = paxPayload.Length % 512;
                    if (paxRem != 0)
                    {
                        destination.Write(zeroPad, 0, 512 - paxRem);
                    }
                }

                string ustarName = needsPax ? TruncateAsciiName(tarPath, 99) : tarPath;
                byte[] fileHeader = BuildUstarHeader(
                    ustarName,
                    entry.OutputByteLength,
                    entry.ModifiedEpochSeconds,
                    typeFlag: (byte)'0');
                destination.Write(fileHeader, 0, 512);

                var counting = new CountingWriteStream(
                    destination,
                    delta =>
                    {
                        totalPayloadWritten += delta;
                        bytesWrittenProgress?.Report(totalPayloadWritten);
                    });
                entry.WriteContent(counting);
                if (counting.BytesWritten != entry.OutputByteLength)
                {
                    throw new IOException(
                        "Tar entry '" + tarPath + "' wrote " + counting.BytesWritten
                            + " bytes instead of declared " + entry.OutputByteLength + " bytes.");
                }

                long rem = entry.OutputByteLength % 512;
                if (rem != 0)
                {
                    destination.Write(zeroPad, 0, (int)(512 - rem));
                }
            }

            // Two 512-byte zero blocks terminate a POSIX tar archive.
            destination.Write(zeroPad, 0, 512);
            destination.Write(zeroPad, 0, 512);
            destination.Flush();
        }

        private static byte[] BuildPaxExtendedHeader(string path, long size)
        {
            var ms = new MemoryStream();
            WritePaxRecord(ms, "path", path);
            if (size > 0x1FFFFFFFFL)
            {
                WritePaxRecord(ms, "size", size.ToString(CultureInfo.InvariantCulture));
            }

            return ms.ToArray();
        }

        private static void WritePaxRecord(MemoryStream target, string key, string value)
        {
            string body = " " + key + "=" + value + "\n";
            int bodyBytes = Utf8NoBom.GetByteCount(body);
            int totalLen = bodyBytes + 1;
            while (true)
            {
                int digits = totalLen.ToString(CultureInfo.InvariantCulture).Length;
                int nextTotal = digits + bodyBytes;
                if (nextTotal == totalLen)
                {
                    break;
                }

                totalLen = nextTotal;
            }

            byte[] record = Utf8NoBom.GetBytes(
                totalLen.ToString(CultureInfo.InvariantCulture) + body);
            target.Write(record, 0, record.Length);
        }

        private static byte[] BuildUstarHeader(
            string asciiSafeName,
            long size,
            long modifiedEpochSeconds,
            byte typeFlag)
        {
            byte[] header = new byte[512];
            byte[] nameBytes = Utf8NoBom.GetBytes(asciiSafeName);
            int nameLen = Math.Min(100, nameBytes.Length);
            Buffer.BlockCopy(nameBytes, 0, header, 0, nameLen);

            WriteOctal(header, 100, 8, 0x1A4); // 0644
            WriteOctal(header, 108, 8, 0);
            WriteOctal(header, 116, 8, 0);
            WriteOctal(header, 124, 12, Math.Max(0, Math.Min(size, 0x1FFFFFFFFL)));
            WriteOctal(header, 136, 12, modifiedEpochSeconds > 0 ? modifiedEpochSeconds : 0);

            for (int i = 148; i < 156; i++)
            {
                header[i] = (byte)' ';
            }

            header[156] = typeFlag;
            byte[] magic = Encoding.ASCII.GetBytes("ustar");
            Buffer.BlockCopy(magic, 0, header, 257, 5);
            header[262] = 0;
            header[263] = (byte)'0';
            header[264] = (byte)'0';

            long checksum = 0;
            for (int i = 0; i < 512; i++)
            {
                checksum += header[i];
            }

            WriteOctal(header, 148, 7, checksum);
            header[155] = (byte)' ';
            return header;
        }

        private static void WriteOctal(byte[] target, int offset, int width, long value)
        {
            string oct = Convert.ToString(value, 8);
            int maxDigits = width - 1;
            if (oct.Length > maxDigits)
            {
                oct = oct.Substring(oct.Length - maxDigits);
            }

            oct = oct.PadLeft(maxDigits, '0');
            for (int i = 0; i < maxDigits; i++)
            {
                target[offset + i] = (byte)oct[i];
            }

            target[offset + maxDigits] = 0;
        }

        private static bool HasNonAscii(byte[] bytes)
        {
            for (int i = 0; i < bytes.Length; i++)
            {
                if (bytes[i] >= 0x80)
                {
                    return true;
                }
            }

            return false;
        }

        private static string TruncateAsciiName(string value, int maxLength)
        {
            var sb = new StringBuilder(Math.Min(value.Length, maxLength));
            for (int i = 0; i < value.Length && sb.Length < maxLength; i++)
            {
                char ch = value[i];
                sb.Append(ch >= 0x20 && ch <= 0x7E ? ch : '_');
            }

            return sb.Length > 0 ? sb.ToString() : "track.mp3";
        }

        private string RequireRemoteMediaDirectory()
        {
            if (RemoteMediaDirectory == null)
            {
                throw new InvalidOperationException(
                    "A phone media folder is required for audio sync operations.");
            }

            return RemoteMediaDirectory;
        }

        private string ValidateManagedAudioRelativePath(string relativePath, string mediaDir)
        {
            if (string.IsNullOrWhiteSpace(relativePath))
            {
                throw new ArgumentException("A phone audio relative path is required.");
            }

            string normalized = relativePath.Trim().Replace('\\', '/').TrimStart('/');
            if (!IsSafeRelativeMediaPath(normalized)
                || normalized.IndexOfAny(ControlChars) >= 0)
            {
                throw new InvalidOperationException(
                    "Unsafe phone audio path '" + relativePath + "' rejected.");
            }

            string fullPath = CombineAndroidPath(androidStorageRoot, normalized);
            string requiredPrefix = mediaDir.TrimEnd('/') + "/";
            if (!fullPath.StartsWith(requiredPrefix, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException(
                    "Phone audio path '" + fullPath + "' must remain inside '" + mediaDir + "'.");
            }

            return normalized;
        }

        private static void CollectPrunableParentDirs(
            string fullFilePath,
            string mediaRootDir,
            HashSet<string> targetDirs)
        {
            string rootNormalized = mediaRootDir.TrimEnd('/');
            int slash = fullFilePath.LastIndexOf('/');
            while (slash > rootNormalized.Length)
            {
                string dir = fullFilePath.Substring(0, slash);
                if (string.Equals(dir, rootNormalized, StringComparison.OrdinalIgnoreCase))
                {
                    break;
                }

                targetDirs.Add(dir);
                slash = dir.LastIndexOf('/');
            }
        }

        private sealed class CountingWriteStream : Stream
        {
            private readonly Stream inner;
            private readonly Action<long> onDelta;

            public CountingWriteStream(Stream inner, Action<long> onDelta)
            {
                this.inner = inner;
                this.onDelta = onDelta;
            }

            public long BytesWritten { get; private set; }

            public override bool CanRead => false;
            public override bool CanSeek => false;
            public override bool CanWrite => true;
            public override long Length => throw new NotSupportedException();
            public override long Position
            {
                get => throw new NotSupportedException();
                set => throw new NotSupportedException();
            }

            public override void Flush() => inner.Flush();

            public override int Read(byte[] buffer, int offset, int count) =>
                throw new NotSupportedException();

            public override long Seek(long offset, SeekOrigin origin) =>
                throw new NotSupportedException();

            public override void SetLength(long value) =>
                throw new NotSupportedException();

            public override void Write(byte[] buffer, int offset, int count)
            {
                inner.Write(buffer, offset, count);
                BytesWritten += count;
                if (count > 0)
                {
                    onDelta(count);
                }
            }
        }

        internal sealed class AdbDeviceEntry
        {
            public AdbDeviceEntry(string serial, string state)
            {
                Serial = serial;
                State = state;
            }

            public string Serial { get; }

            public string State { get; }
        }
    }

    public sealed class AdbProcessRunner : IStandardInputAdbProcessRunner
    {
        private const int MaximumStdoutBytes = 64 * 1024 * 1024;
        private const int MaximumStderrChars = 1024 * 1024;
        private static readonly UTF8Encoding Utf8NoBom = new UTF8Encoding(false);

        public AdbProcessResult Run(
            string executablePath,
            IReadOnlyList<string> arguments,
            TimeSpan timeout,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            ProcessStartInfo startInfo = CreateStartInfo(executablePath, arguments);
            // Do not assign adb.exe to a KillOnClose job object: the client may spawn the
            // shared background adb server daemon, which must outlive each individual call.
            using (var process = new Process { StartInfo = startInfo })
            {
                process.Start();

                Task<byte[]> stdoutTask = ReadAllBytesBoundedAsync(process.StandardOutput.BaseStream);
                Task<string> stderrTask = ReadAllCharsBoundedAsync(process.StandardError);
                WaitForProcess(process, timeout, cancellationToken, stdoutTask, stderrTask);

                byte[] stdout = stdoutTask.GetAwaiter().GetResult();
                string stderr = stderrTask.GetAwaiter().GetResult();
                return new AdbProcessResult(process.ExitCode, stdout, stderr);
            }
        }

        public AdbProcessResult RunStreamingLines(
            string executablePath,
            IReadOnlyList<string> arguments,
            TimeSpan timeout,
            Action<string> onLine,
            CancellationToken cancellationToken)
        {
            if (onLine == null)
            {
                throw new ArgumentNullException(nameof(onLine));
            }

            cancellationToken.ThrowIfCancellationRequested();
            ProcessStartInfo startInfo = CreateStartInfo(executablePath, arguments);
            using (var process = new Process { StartInfo = startInfo })
            {
                process.Start();

                Task stdoutTask = ReadLinesAsync(process.StandardOutput, onLine, cancellationToken);
                Task<string> stderrTask = ReadAllCharsBoundedAsync(process.StandardError);
                WaitForProcess(process, timeout, cancellationToken, stdoutTask, stderrTask);

                stdoutTask.GetAwaiter().GetResult();
                string stderr = stderrTask.GetAwaiter().GetResult();
                return new AdbProcessResult(process.ExitCode, Array.Empty<byte>(), stderr);
            }
        }

        public AdbProcessResult RunWithStandardInput(
            string executablePath,
            IReadOnlyList<string> arguments,
            TimeSpan timeout,
            Action<Stream> writeStandardInput,
            CancellationToken cancellationToken)
        {
            if (writeStandardInput == null)
            {
                throw new ArgumentNullException(nameof(writeStandardInput));
            }

            cancellationToken.ThrowIfCancellationRequested();
            ProcessStartInfo startInfo = CreateStartInfo(executablePath, arguments);
            startInfo.RedirectStandardInput = true;
            using (var process = new Process { StartInfo = startInfo })
            {
                process.Start();

                Task<byte[]> stdoutTask = ReadAllBytesBoundedAsync(process.StandardOutput.BaseStream);
                Task<string> stderrTask = ReadAllCharsBoundedAsync(process.StandardError);
                IOException? stdinPipeError = null;
                Task stdinTask = Task.Run(
                    () =>
                    {
                        try
                        {
                            writeStandardInput(process.StandardInput.BaseStream);
                            process.StandardInput.BaseStream.Flush();
                        }
                        catch (IOException ioEx)
                        {
                            // Remote process may have exited early with a diagnostic stderr (e.g. ENOSPC).
                            // Record the pipe error instead of faulting immediately so stderr drains cleanly.
                            stdinPipeError = ioEx;
                        }
                        finally
                        {
                            try
                            {
                                process.StandardInput.BaseStream.Close();
                            }
                            catch (IOException)
                            {
                            }
                            catch (ObjectDisposedException)
                            {
                            }
                        }
                    },
                    cancellationToken);

                WaitForProcess(process, timeout, cancellationToken, stdinTask, stdoutTask, stderrTask);

                byte[] stdout = stdoutTask.GetAwaiter().GetResult();
                string stderr = stderrTask.GetAwaiter().GetResult();
                if (stdinPipeError != null)
                {
                    if (process.ExitCode == 0)
                    {
                        throw stdinPipeError;
                    }

                    stderr = string.IsNullOrWhiteSpace(stderr)
                        ? stdinPipeError.Message
                        : stderr.Trim() + " | Input error: " + stdinPipeError.Message;
                }

                return new AdbProcessResult(process.ExitCode, stdout, stderr);
            }
        }

        internal static string BuildArgumentString(IReadOnlyList<string> arguments) =>
            string.Join(" ", arguments.Select(QuoteArgument));

        internal static string QuoteArgument(string argument)
        {
            if (argument == null)
            {
                return "\"\"";
            }

            if (argument.Length == 0)
            {
                return "\"\"";
            }

            bool needsQuotes = false;
            for (int index = 0; index < argument.Length; index++)
            {
                char ch = argument[index];
                if (char.IsWhiteSpace(ch) || ch == '"')
                {
                    needsQuotes = true;
                    break;
                }
            }

            if (!needsQuotes)
            {
                return argument;
            }

            var builder = new StringBuilder(argument.Length + 8);
            builder.Append('"');
            int backslashes = 0;
            for (int index = 0; index < argument.Length; index++)
            {
                char ch = argument[index];
                if (ch == '\\')
                {
                    backslashes++;
                }
                else if (ch == '"')
                {
                    builder.Append('\\', (backslashes * 2) + 1);
                    builder.Append('"');
                    backslashes = 0;
                }
                else
                {
                    if (backslashes > 0)
                    {
                        builder.Append('\\', backslashes);
                        backslashes = 0;
                    }

                    builder.Append(ch);
                }
            }

            if (backslashes > 0)
            {
                builder.Append('\\', backslashes * 2);
            }

            builder.Append('"');
            return builder.ToString();
        }

        private static ProcessStartInfo CreateStartInfo(
            string executablePath,
            IReadOnlyList<string> arguments) =>
            new ProcessStartInfo
            {
                FileName = executablePath,
                Arguments = BuildArgumentString(arguments),
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = Utf8NoBom,
                StandardErrorEncoding = Utf8NoBom
            };

        private static void WaitForProcess(
            Process process,
            TimeSpan timeout,
            CancellationToken cancellationToken,
            params Task[] ioTasks)
        {
            var elapsed = Stopwatch.StartNew();
            const int waitSliceMilliseconds = 100;
            while (!process.WaitForExit(waitSliceMilliseconds))
            {
                Task? failedTask = ioTasks.FirstOrDefault(task => task.IsFaulted || task.IsCanceled);
                if (failedTask != null)
                {
                    KillAndWait(process);
                    ObserveTasksBounded(ioTasks);
                    failedTask.GetAwaiter().GetResult();
                }

                if (cancellationToken.IsCancellationRequested)
                {
                    KillAndWait(process);
                    ObserveTasksBounded(ioTasks);
                    cancellationToken.ThrowIfCancellationRequested();
                }

                if (elapsed.Elapsed >= timeout)
                {
                    KillAndWait(process);
                    ObserveTasksBounded(ioTasks);
                    throw new TimeoutException(
                        "ADB process exceeded timeout of " + timeout + ".");
                }
            }

            // Ensure async stream drains complete after process exit, unwrapping any task fault.
            bool completed;
            try
            {
                completed = Task.WaitAll(ioTasks, TimeSpan.FromSeconds(5));
            }
            catch (AggregateException)
            {
                Task? failedTask = ioTasks.FirstOrDefault(task => task.IsFaulted || task.IsCanceled);
                if (failedTask != null)
                {
                    failedTask.GetAwaiter().GetResult();
                }

                throw;
            }

            if (!completed)
            {
                ObserveTasksBounded(ioTasks);
                throw new IOException("ADB output streams did not close after process exit.");
            }
        }

        private static async Task<byte[]> ReadAllBytesBoundedAsync(Stream stream)
        {
            using (var memory = new MemoryStream())
            {
                var buffer = new byte[16384];
                int read;
                while ((read = await stream.ReadAsync(buffer, 0, buffer.Length).ConfigureAwait(false)) > 0)
                {
                    if (memory.Length + read > MaximumStdoutBytes)
                    {
                        throw new IOException(
                            "ADB output exceeded the maximum size of " + MaximumStdoutBytes + " bytes.");
                    }

                    memory.Write(buffer, 0, read);
                }

                return memory.ToArray();
            }
        }

        private static async Task<string> ReadAllCharsBoundedAsync(StreamReader reader)
        {
            var builder = new StringBuilder();
            var buffer = new char[4096];
            int read;
            while ((read = await reader.ReadAsync(buffer, 0, buffer.Length).ConfigureAwait(false)) > 0)
            {
                if (builder.Length < MaximumStderrChars)
                {
                    int keep = Math.Min(read, MaximumStderrChars - builder.Length);
                    builder.Append(buffer, 0, keep);
                }
            }

            return builder.ToString();
        }

        private static async Task ReadLinesAsync(
            StreamReader reader,
            Action<string> onLine,
            CancellationToken cancellationToken)
        {
            string? line;
            while ((line = await reader.ReadLineAsync().ConfigureAwait(false)) != null)
            {
                cancellationToken.ThrowIfCancellationRequested();
                onLine(line);
            }
        }

        private static void KillAndWait(Process process)
        {
            try
            {
                if (!process.HasExited)
                {
                    process.Kill();
                }
            }
            catch (InvalidOperationException)
            {
            }
            catch (Win32Exception)
            {
            }

            try
            {
                process.WaitForExit(3000);
            }
            catch (InvalidOperationException)
            {
            }
            catch (Win32Exception)
            {
            }
        }

        private static void ObserveTasksBounded(params Task[] tasks)
        {
            try
            {
                Task.WaitAll(tasks, TimeSpan.FromSeconds(1));
            }
            catch (AggregateException)
            {
            }
            catch (OperationCanceledException)
            {
            }
        }
    }
}
