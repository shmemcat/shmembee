#pragma warning disable CA1510, CA1835, CA1845, CA2016, CA2249 // Shared net48/net9.0 source; net48 lacks newer overloads.
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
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

    /// <summary>
    /// Reads and atomically writes Android playlists and scans media paths over ADB,
    /// bypassing Windows WPD/MTP completely.
    /// </summary>
    public sealed class AdbPhoneTransport :
        IPlaylistFileTransport,
        IPhonePlaylistCatalogReader,
        IPhonePlaylistSnapshotReader,
        IProgressivePhoneMediaPathReader,
        IPhoneConnectionProbe
    {
        private const int MaximumPlaylistBytes = 64 * 1024 * 1024;
        private const int MaximumMediaObjectCount = 250000;
        private const int MediaProgressIntervalMilliseconds = 500;
        private const int MediaProgressFileBatch = 500;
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
                new[] { "-s", serial, "shell", "sh", "-c", command },
                cancellationToken);
            string stdout = DecodeUtf8(result.StandardOutput);
            if (result.ExitCode != 0 || stdout.IndexOf(OkSentinel, StringComparison.Ordinal) < 0)
            {
                throw new IOException(
                    "Phone playlist folder '" + RemotePlaylistDirectory
                        + "' is not accessible over ADB on device '" + serial
                        + "'. Unlock your phone and verify the shmemplay playlist folder exists."
                        + FormatErrorDetail(result.StandardError));
            }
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

        public IReadOnlyList<PhonePlaylistContent> ReadPlaylistSnapshot()
        {
            string serial = ResolveDeviceSerial(CancellationToken.None);
            string dirArg = EncodePosixUtf8Arg(RemotePlaylistDirectory);
            string script =
                "if [ ! -d " + dirArg + " ]; then printf 'ERR:NO_DIR\\n'; exit 2; fi; "
                + "cd " + dirArg + " || { printf 'ERR:CD_FAILED\\n'; exit 2; }; "
                + "for f in *; do "
                + "[ -f \"$f\" ] || continue; "
                + "case \"$f\" in "
                + "*.[mM]3[uU]|*.[mM]3[uU]8) "
                + "sz=$(wc -c < \"$f\") || { printf 'ERR:STAT_FAILED\\n'; exit 3; }; "
                + "printf 'FILE\\n%s\\n%s\\n' \"$f\" \"$sz\"; "
                + "cat \"$f\" || { printf 'ERR:READ_FAILED\\n'; exit 4; }; "
                + ";; "
                + "esac; "
                + "done; "
                + "printf 'END\\n'";
            AdbProcessResult result = RunAdb(
                new[] { "-s", serial, "exec-out", "sh", "-c", script },
                CancellationToken.None);
            if (result.ExitCode != 0)
            {
                throw new IOException(
                    "ADB failed while reading playlists from '" + RemotePlaylistDirectory + "'."
                        + FormatErrorDetail(result.StandardError));
            }

            return ParsePlaylistSnapshot(result.StandardOutput, RemotePlaylistDirectory);
        }

        public IReadOnlyList<string> ReadMediaPaths() =>
            ReadMediaPaths(CancellationToken.None, progress: null);

        public IReadOnlyList<string> ReadMediaPaths(
            CancellationToken cancellationToken,
            IProgress<PhoneMediaTraversalProgress>? progress = null)
        {
            if (RemoteMediaDirectory == null)
            {
                throw new InvalidOperationException(
                    "A media folder is required to read phone media paths.");
            }

            string serial = ResolveDeviceSerial(cancellationToken);
            string dirArg = EncodePosixUtf8Arg(RemoteMediaDirectory);
            string script =
                "if [ ! -d " + dirArg + " ]; then printf '" + MediaNoDirSentinel + "\\n'; exit 2; fi; "
                + "find " + dirArg + " -type f && printf '" + MediaEndSentinel + "\\n'";

            var paths = new List<string>();
            string rootPrefix = androidStorageRoot + "/";
            bool sawEnd = false;
            bool sawNoDir = false;
            int seenLines = 0;
            var timer = Stopwatch.StartNew();
            long lastReportMs = 0;

            progress?.Report(new PhoneMediaTraversalProgress(0, 0, 1, 0));

            AdbProcessResult result = RunAdbStreamingLines(
                new[] { "-s", serial, "exec-out", "sh", "-c", script },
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

        public byte[]? Read(string backingName)
        {
            ValidateBackingName(backingName);
            string serial = ResolveDeviceSerial(CancellationToken.None);
            string targetArg = EncodePosixUtf8Arg(
                CombineAndroidPath(RemotePlaylistDirectory, backingName));
            string script =
                "if [ -f " + targetArg + " ]; then "
                + "sz=$(wc -c < " + targetArg + ") || exit 3; "
                + "printf 'EXISTS\\n%s\\n' \"$sz\"; "
                + "cat " + targetArg + "; "
                + "else printf 'MISSING\\n'; fi";
            AdbProcessResult result = RunAdb(
                new[] { "-s", serial, "exec-out", "sh", "-c", script },
                CancellationToken.None);
            if (result.ExitCode != 0)
            {
                throw new IOException(
                    "ADB failed while reading '" + backingName + "'."
                        + FormatErrorDetail(result.StandardError));
            }

            return ParseSingleFileRead(result.StandardOutput, backingName);
        }

        public void Replace(
            string backingName,
            byte[] content,
            CancellationToken cancellationToken = default)
        {
            ValidateBackingName(backingName);
            if (content == null)
            {
                throw new ArgumentNullException(nameof(content));
            }

            if (content.Length > MaximumPlaylistBytes)
            {
                throw new InvalidOperationException(
                    "Playlist '" + backingName + "' exceeds the maximum size of "
                        + MaximumPlaylistBytes + " bytes.");
            }

            cancellationToken.ThrowIfCancellationRequested();
            string serial = ResolveDeviceSerial(cancellationToken);
            string remoteDirArg = EncodePosixUtf8Arg(RemotePlaylistDirectory);
            RunShellCommandExpectOk(
                serial,
                "mkdir -p " + remoteDirArg,
                "ensure playlist folder '" + RemotePlaylistDirectory + "'",
                cancellationToken);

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

            bool pushedTemp = false;
            try
            {
                File.WriteAllBytes(localTempPath, content);
                cancellationToken.ThrowIfCancellationRequested();

                AdbProcessResult pushResult = RunAdb(
                    new[] { "-s", serial, "push", localTempPath, remoteTempPath },
                    cancellationToken);
                if (pushResult.ExitCode != 0)
                {
                    throw new IOException(
                        "ADB push failed for '" + backingName + "'."
                            + FormatErrorDetail(pushResult.StandardError, DecodeUtf8(pushResult.StandardOutput)));
                }

                pushedTemp = true;
                cancellationToken.ThrowIfCancellationRequested();

                string moveCmd = "mv -f "
                    + EncodePosixUtf8Arg(remoteTempPath) + " "
                    + EncodePosixUtf8Arg(remoteTargetPath);
                RunShellCommandExpectOk(
                    serial,
                    moveCmd,
                    "promote '" + backingName + "'",
                    cancellationToken);
                pushedTemp = false;
            }
            catch
            {
                if (pushedTemp)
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

        public void Delete(
            string backingName,
            CancellationToken cancellationToken = default)
        {
            ValidateBackingName(backingName);
            cancellationToken.ThrowIfCancellationRequested();
            string serial = ResolveDeviceSerial(cancellationToken);
            string remoteTarget = CombineAndroidPath(RemotePlaylistDirectory, backingName);
            RunShellCommandExpectOk(
                serial,
                "rm -f " + EncodePosixUtf8Arg(remoteTarget),
                "delete '" + backingName + "'",
                cancellationToken);
        }

        public string ResolveDeviceSerial(CancellationToken cancellationToken = default)
        {
            AdbProcessResult result = RunAdb(DevicesArguments, cancellationToken);
            if (result.ExitCode != 0)
            {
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
                    throw new IOException(
                        "Configured Android device '" + configuredSerial
                            + "' is not connected over ADB. Connect your phone with USB Debugging enabled and try again.");
                }

                EnsureDeviceReady(match);
                return match.Serial;
            }

            List<AdbDeviceEntry> ready = devices
                .Where(item => string.Equals(item.State, "device", StringComparison.OrdinalIgnoreCase))
                .ToList();
            if (ready.Count == 1)
            {
                return ready[0].Serial;
            }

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

        internal static string ResolveAdbExecutablePath(string? configuredPath)
        {
            if (!string.IsNullOrWhiteSpace(configuredPath))
            {
                string trimmed = configuredPath!.Trim();
                if (File.Exists(trimmed)
                    || (trimmed.IndexOfAny(FolderSeparators) < 0 && trimmed.IndexOf(':') < 0))
                {
                    return trimmed;
                }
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

                if (IsPlaylistFileName(name!) && seenNames.Add(name!))
                {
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
                new[] { "-s", serial, "shell", "sh", "-c", wrapped },
                cancellationToken);
            string stdout = DecodeUtf8(result.StandardOutput);
            if (result.ExitCode != 0 || stdout.IndexOf(OkSentinel, StringComparison.Ordinal) < 0)
            {
                throw new IOException(
                    "ADB failed to " + description + "."
                        + FormatErrorDetail(result.StandardError, stdout));
            }
        }

        private AdbProcessResult RunAdb(
            IReadOnlyList<string> arguments,
            CancellationToken cancellationToken)
        {
            try
            {
                return processRunner.Run(adbPath, arguments, timeout, cancellationToken);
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
        }

        private AdbProcessResult RunAdbStreamingLines(
            IReadOnlyList<string> arguments,
            Action<string> onLine,
            CancellationToken cancellationToken)
        {
            try
            {
                return processRunner.RunStreamingLines(
                    adbPath,
                    arguments,
                    timeout,
                    onLine,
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
        }

        private void TryDeleteRemotePath(string serial, string remotePath)
        {
            try
            {
                processRunner.Run(
                    adbPath,
                    new[] { "-s", serial, "shell", "sh", "-c", "rm -f " + EncodePosixUtf8Arg(remotePath) },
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
            if (normalized.StartsWith(rootPrefix, StringComparison.Ordinal))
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

    public sealed class AdbProcessRunner : IAdbProcessRunner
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
            using (KillOnCloseJobObject? job = KillOnCloseJobObject.TryCreate())
            using (var process = new Process { StartInfo = startInfo })
            {
                process.Start();
                job?.TryAssign(process);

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
            using (KillOnCloseJobObject? job = KillOnCloseJobObject.TryCreate())
            using (var process = new Process { StartInfo = startInfo })
            {
                process.Start();
                job?.TryAssign(process);

                Task stdoutTask = ReadLinesAsync(process.StandardOutput, onLine, cancellationToken);
                Task<string> stderrTask = ReadAllCharsBoundedAsync(process.StandardError);
                WaitForProcess(process, timeout, cancellationToken, stdoutTask, stderrTask);

                stdoutTask.GetAwaiter().GetResult();
                string stderr = stderrTask.GetAwaiter().GetResult();
                return new AdbProcessResult(process.ExitCode, Array.Empty<byte>(), stderr);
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

            // Ensure async stream drains complete after process exit.
            if (!Task.WaitAll(ioTasks, TimeSpan.FromSeconds(5)))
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

        private sealed class KillOnCloseJobObject : IDisposable
        {
            private const int JobObjectExtendedLimitInformationClass = 9;
            private const uint JobObjectLimitKillOnJobClose = 0x00002000;
            private IntPtr handle;

            private KillOnCloseJobObject(IntPtr handle)
            {
                this.handle = handle;
            }

            public static KillOnCloseJobObject? TryCreate()
            {
                if (Environment.OSVersion.Platform != PlatformID.Win32NT)
                {
                    return null;
                }

                IntPtr job = CreateJobObject(IntPtr.Zero, null);
                if (job == IntPtr.Zero)
                {
                    return null;
                }

                var info = new JobObjectExtendedLimitInformation
                {
                    BasicLimitInformation = new JobObjectBasicLimitInformation
                    {
                        LimitFlags = JobObjectLimitKillOnJobClose
                    }
                };
                int length = Marshal.SizeOf<JobObjectExtendedLimitInformation>();
                IntPtr buffer = Marshal.AllocHGlobal(length);
                try
                {
                    Marshal.StructureToPtr(info, buffer, false);
                    if (!SetInformationJobObject(
                        job,
                        JobObjectExtendedLimitInformationClass,
                        buffer,
                        (uint)length))
                    {
                        CloseHandle(job);
                        return null;
                    }

                    return new KillOnCloseJobObject(job);
                }
                finally
                {
                    Marshal.FreeHGlobal(buffer);
                }
            }

            public void TryAssign(Process process)
            {
                if (handle == IntPtr.Zero)
                {
                    return;
                }

                try
                {
                    AssignProcessToJobObject(handle, process.Handle);
                }
                catch (InvalidOperationException)
                {
                }
                catch (Win32Exception)
                {
                }
            }

            public void Dispose()
            {
                if (handle != IntPtr.Zero)
                {
                    CloseHandle(handle);
                    handle = IntPtr.Zero;
                }
            }

            [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
            private static extern IntPtr CreateJobObject(IntPtr lpJobAttributes, string? lpName);

            [DllImport("kernel32.dll", SetLastError = true)]
            [return: MarshalAs(UnmanagedType.Bool)]
            private static extern bool SetInformationJobObject(
                IntPtr hJob,
                int infoType,
                IntPtr lpJobObjectInfo,
                uint cbJobObjectInfoLength);

            [DllImport("kernel32.dll", SetLastError = true)]
            [return: MarshalAs(UnmanagedType.Bool)]
            private static extern bool AssignProcessToJobObject(IntPtr hJob, IntPtr hProcess);

            [DllImport("kernel32.dll", SetLastError = true)]
            [return: MarshalAs(UnmanagedType.Bool)]
            private static extern bool CloseHandle(IntPtr hObject);

            [StructLayout(LayoutKind.Sequential)]
            private struct JobObjectBasicLimitInformation
            {
                public long PerProcessUserTimeLimit;
                public long PerJobUserTimeLimit;
                public uint LimitFlags;
                public UIntPtr MinimumWorkingSetSize;
                public UIntPtr MaximumWorkingSetSize;
                public uint ActiveProcessLimit;
                public UIntPtr Affinity;
                public uint PriorityClass;
                public uint SchedulingClass;
            }

            [StructLayout(LayoutKind.Sequential)]
            private struct IoCounters
            {
                public ulong ReadOperationCount;
                public ulong WriteOperationCount;
                public ulong OtherOperationCount;
                public ulong ReadTransferCount;
                public ulong WriteTransferCount;
                public ulong OtherTransferCount;
            }

            [StructLayout(LayoutKind.Sequential)]
            private struct JobObjectExtendedLimitInformation
            {
                public JobObjectBasicLimitInformation BasicLimitInformation;
                public IoCounters IoInfo;
                public UIntPtr ProcessMemoryLimit;
                public UIntPtr JobMemoryLimit;
                public UIntPtr PeakProcessMemoryUsed;
                public UIntPtr PeakJobMemoryUsed;
            }
        }
    }
}
