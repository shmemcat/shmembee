using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Runtime.Serialization;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Xml;
using Shmembee.Application.Ports;

namespace Shmembee.Windows
{
    public sealed class WpdSidecarPlaylistTransport :
        IPlaylistFileReader,
        IPhonePlaylistCatalogReader,
        IPhonePlaylistSnapshotReader,
        IProgressivePhoneMediaPathReader
    {
        private static readonly TimeSpan MediaScanMaxDuration = TimeSpan.FromHours(2);
        private static readonly TimeSpan MinimumMediaScanStallTimeout = TimeSpan.FromSeconds(90);
        private readonly string sidecarPath;
        private readonly string deviceName;
        private readonly string storageName;
        private readonly string folderPath;
        private readonly string? mediaFolderPath;
        private readonly TimeSpan timeout;
        private readonly IWpdSidecarProcessRunner processRunner;
        private readonly string diagnosticsPath;
        private readonly string activityId = Guid.NewGuid().ToString("N");

        public WpdSidecarPlaylistTransport(
            string sidecarPath,
            string deviceName,
            string storageName,
            string folderPath,
            TimeSpan? timeout = null,
            IWpdSidecarProcessRunner? processRunner = null,
            string? mediaFolderPath = null,
            string? diagnosticsPath = null)
        {
            this.sidecarPath = Require(sidecarPath, nameof(sidecarPath));
            this.deviceName = Require(deviceName, nameof(deviceName));
            this.storageName = Require(storageName, nameof(storageName));
            this.folderPath = Require(folderPath, nameof(folderPath));
            this.mediaFolderPath = string.IsNullOrWhiteSpace(mediaFolderPath)
                ? null
                : mediaFolderPath!.Trim();
            this.timeout = timeout ?? TimeSpan.FromSeconds(30);
            if (this.timeout <= TimeSpan.Zero)
            {
                throw new ArgumentOutOfRangeException(nameof(timeout));
            }

            this.processRunner = processRunner ?? new WpdSidecarProcessRunner();
            this.diagnosticsPath = WpdDiagnosticJournal.ResolvePath(diagnosticsPath);
        }

        public WpdSidecarResponse Probe()
        {
            return Invoke("probe", null, false);
        }

        public IReadOnlyList<PhonePlaylistFile> ListPlaylists()
        {
            return Probe().EnumeratePlaylists();
        }

        public IReadOnlyList<PhonePlaylistContent> ReadPlaylistSnapshot()
        {
            WpdSidecarResponse response = Invoke(
                "snapshot-playlists",
                null,
                false);
            return response.DecodePlaylistSnapshot();
        }

        public IReadOnlyList<string> ReadMediaPaths()
        {
            return ReadMediaPaths(CancellationToken.None);
        }

        public IReadOnlyList<string> ReadMediaPaths(
            CancellationToken cancellationToken,
            IProgress<PhoneMediaTraversalProgress>? progress = null)
        {
            if (mediaFolderPath == null)
            {
                throw new InvalidOperationException(
                    "A media folder is required to read phone media paths.");
            }

            WpdSidecarResponse response = Invoke(
                "snapshot-media-paths",
                null,
                false,
                mediaFolderPath,
                progress: progress,
                cancellationToken: cancellationToken);
            return response.DecodeMediaPaths();
        }

        public byte[]? Read(string backingName)
        {
            ValidateBackingName(backingName);
            WpdSidecarResponse response = Invoke("read", backingName, true);
            if (!response.Success)
            {
                return null;
            }

            if (string.IsNullOrEmpty(response.ContentBase64))
            {
                return Array.Empty<byte>();
            }

            try
            {
                return Convert.FromBase64String(response.ContentBase64!);
            }
            catch (FormatException exception)
            {
                throw new IOException(
                    "The WPD sidecar returned invalid base64 content.",
                    exception);
            }
        }

        private WpdSidecarResponse Invoke(
            string operation,
            string? backingName,
            bool allowNotFound,
            string? requestedFolder = null,
            IProgress<PhoneMediaTraversalProgress>? progress = null,
            CancellationToken cancellationToken = default)
        {
            string operationId = Guid.NewGuid().ToString("N");
            var journal = new WpdDiagnosticJournal(
                diagnosticsPath,
                activityId,
                operationId);
            var request = new WpdSidecarRequest
            {
                ProtocolVersion = 1,
                OperationId = operationId,
                Operation = operation,
                Device = deviceName,
                Storage = storageName,
                Folder = requestedFolder ?? folderPath,
                Name = backingName,
                ActivityId = activityId,
                DiagnosticsPath = diagnosticsPath
            };
            bool isMediaScan = string.Equals(
                operation,
                "snapshot-media-paths",
                StringComparison.Ordinal);
            if (isMediaScan || progress != null || cancellationToken.CanBeCanceled)
            {
                request.ProgressProtocolVersion = 1;
            }

            journal.Write(
                "parent",
                "operation.start",
                WpdDiagnosticJournal.Data(
                    "operation", operation,
                    "device", deviceName,
                    "storage", storageName,
                    "folder", requestedFolder ?? folderPath,
                    "hasName", (backingName != null).ToString(CultureInfo.InvariantCulture)));
            string requestJson = WpdProtocolCodec.Serialize(request);
            WpdSidecarProcessResult result;
            TimeSpan operationTimeout = isMediaScan && timeout < MediaScanMaxDuration
                ? MediaScanMaxDuration
                : timeout;
            TimeSpan? stallTimeout = isMediaScan
                ? (timeout > MinimumMediaScanStallTimeout ? timeout : MinimumMediaScanStallTimeout)
                : (TimeSpan?)null;
            var stopwatch = Stopwatch.StartNew();
            try
            {
                if (processRunner is WpdSidecarProcessRunner)
                {
                    result = WpdSidecarProcessRunner.RunWithStallTimeout(
                        sidecarPath,
                        requestJson,
                        operationTimeout,
                        stallTimeout,
                        record => ReportProgress(record, operationId, progress),
                        cancellationToken);
                }
                else if (processRunner is IWpdSidecarStreamingProcessRunner streamingRunner)
                {
                    result = streamingRunner.Run(
                        sidecarPath,
                        requestJson,
                        operationTimeout,
                        record => ReportProgress(record, operationId, progress),
                        cancellationToken);
                }
                else
                {
                    result = RunLegacy(
                        sidecarPath,
                        requestJson,
                        operationTimeout,
                        cancellationToken);
                }
            }
            catch (TimeoutException exception)
            {
                stopwatch.Stop();
                var data = WpdDiagnosticJournal.Data(
                    "operation", operation,
                    "elapsedMs", stopwatch.ElapsedMilliseconds.ToString(CultureInfo.InvariantCulture),
                    "classification", "timeout-kill");
                foreach (System.Collections.DictionaryEntry item in exception.Data)
                {
                    data["process." + item.Key] = Convert.ToString(
                        item.Value,
                        CultureInfo.InvariantCulture) ?? string.Empty;
                }

                WpdDiagnosticJournal.AddException(data, exception);
                journal.Write("parent", "process.timeout", data);
                throw new IOException(
                    "WPD sidecar operation "
                        + operationId
                        + " timed out after "
                        + (stallTimeout ?? operationTimeout)
                        + ".",
                    exception);
            }
            catch (Exception exception) when (
                exception is InvalidOperationException
                || exception is Win32Exception)
            {
                stopwatch.Stop();
                var data = WpdDiagnosticJournal.Data(
                    "operation", operation,
                    "elapsedMs", stopwatch.ElapsedMilliseconds.ToString(CultureInfo.InvariantCulture));
                WpdDiagnosticJournal.AddException(data, exception);
                journal.Write("parent", "process.start-failure", data);
                throw new IOException(
                    "WPD sidecar could not be started: " + sidecarPath,
                    exception);
            }

            stopwatch.Stop();
            journal.Write(
                "parent",
                "process.exit",
                WpdDiagnosticJournal.Data(
                    "operation", operation,
                    "pid", result.ProcessId?.ToString(CultureInfo.InvariantCulture),
                    "exitCode", result.ExitCode.ToString(CultureInfo.InvariantCulture),
                    "elapsedMs", result.ElapsedMilliseconds?.ToString(
                        CultureInfo.InvariantCulture)));

            WpdSidecarResponse? response = null;
            if (!string.IsNullOrWhiteSpace(result.StandardOutput))
            {
                try
                {
                    response = WpdProtocolCodec.Deserialize<WpdSidecarResponse>(
                        result.StandardOutput);
                }
                catch (Exception exception) when (
                    exception is SerializationException
                    || exception is XmlException
                    || exception is InvalidOperationException)
                {
                    LogParentFailure(journal, operation, "malformed-json", result, exception);
                    throw ProtocolFailure(
                        operationId,
                        "The helper returned malformed JSON.",
                        result,
                        exception);
                }
            }

            if (response == null)
            {
                LogParentFailure(journal, operation, "empty-response", result, null);
                throw ProtocolFailure(
                    operationId,
                    "The helper returned no response.",
                    result,
                    null);
            }

            if (!string.Equals(
                response.OperationId,
                operationId,
                StringComparison.Ordinal))
            {
                LogParentFailure(journal, operation, "operation-id-mismatch", result, null);
                throw ProtocolFailure(
                    operationId,
                    "The helper response operation ID did not match the request.",
                    result,
                    null);
            }

            if (result.ExitCode != 0 || !response.Success)
            {
                if (allowNotFound && IsNotFoundResponse(response))
                {
                    return response;
                }

                string message = "WPD sidecar operation "
                    + operationId
                    + " failed";
                if (!string.IsNullOrWhiteSpace(response.Stage))
                {
                    message += " at " + response.Stage;
                }

                if (response.HResult.HasValue)
                {
                    message += " (" + response.HResult + ")";
                }

                if (!string.IsNullOrWhiteSpace(response.Error))
                {
                    message += ": " + response.Error;
                }

                LogParentFailure(journal, operation, response.Stage ?? "sidecar-failure", result, null);
                throw new IOException(message + DiagnosticSuffix(response, result));
            }

            journal.Write(
                "parent",
                "operation.complete",
                WpdDiagnosticJournal.Data(
                    "operation", operation,
                    "stage", response.Stage));
            return response;
        }

        private static bool IsNotFoundResponse(WpdSidecarResponse response) =>
            string.Equals(response.Stage, "resolve-object", StringComparison.Ordinal)
            && !response.Found
            && response.Error != null
            && response.Error.StartsWith(
                "No exact WPD object named ",
                StringComparison.Ordinal);

        private static void ReportProgress(
            WpdSidecarProgressRecord? record,
            string operationId,
            IProgress<PhoneMediaTraversalProgress>? progress)
        {
            if (progress != null
                && record != null
                && record.Version == 1
                && string.Equals(
                    record.OperationId,
                    operationId,
                    StringComparison.Ordinal)
                && string.Equals(
                    record.Stage,
                    "snapshot-media-paths",
                    StringComparison.Ordinal))
            {
                progress.Report(new PhoneMediaTraversalProgress(
                    record.ObjectsScanned,
                    record.FoldersCompleted,
                    record.FoldersPending,
                    record.MediaFilesFound));
            }
        }

        private static void LogParentFailure(
            WpdDiagnosticJournal journal,
            string operation,
            string stage,
            WpdSidecarProcessResult result,
            Exception? exception)
        {
            Dictionary<string, string> data = WpdDiagnosticJournal.Data(
                "operation", operation,
                "stage", stage,
                "exitCode", result.ExitCode.ToString(CultureInfo.InvariantCulture));
            if (exception != null)
            {
                WpdDiagnosticJournal.AddException(data, exception);
            }

            journal.Write("parent", "operation.failure", data);
        }

        private WpdSidecarProcessResult RunLegacy(
            string executablePath,
            string standardInput,
            TimeSpan operationTimeout,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return processRunner.Run(executablePath, standardInput, operationTimeout);
        }

        private static IOException ProtocolFailure(
            string operationId,
            string message,
            WpdSidecarProcessResult result,
            Exception? innerException)
        {
            string fullMessage = "WPD sidecar operation "
                + operationId
                + " failed: "
                + message
                + DiagnosticSuffix(null, result);
            return innerException == null
                ? new IOException(fullMessage)
                : new IOException(fullMessage, innerException);
        }

        private static string DiagnosticSuffix(
            WpdSidecarResponse? response,
            WpdSidecarProcessResult result)
        {
            var details = new StringBuilder();
            if (response != null)
            {
                Append(details, "originalObjectId", response.OriginalObjectId);
            }

            Append(details, "stderr", result.StandardError);
            return details.Length == 0 ? string.Empty : " [" + details + "]";
        }

        private static void Append(StringBuilder details, string name, string? value)
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                return;
            }

            if (details.Length > 0)
            {
                details.Append("; ");
            }

            details.Append(name).Append('=').Append(value!.Trim());
        }

        private static readonly char[] DirectorySeparators = { '/', '\\' };

        private static void ValidateBackingName(string backingName)
        {
            Require(backingName, nameof(backingName));
            if (backingName.IndexOfAny(DirectorySeparators) >= 0
                || backingName == "."
                || backingName == ".."
                || backingName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            {
                throw new ArgumentException(
                    "A conservative backing filename is required.",
                    nameof(backingName));
            }
        }

        private static string Require(string value, string parameterName)
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                throw new ArgumentException(
                    "A non-empty value is required.",
                    parameterName);
            }

            return value;
        }
    }

    public interface IWpdSidecarProcessRunner
    {
        WpdSidecarProcessResult Run(
            string executablePath,
            string standardInput,
            TimeSpan timeout);
    }

    public interface IWpdSidecarStreamingProcessRunner : IWpdSidecarProcessRunner
    {
        WpdSidecarProcessResult Run(
            string executablePath,
            string standardInput,
            TimeSpan timeout,
            Action<WpdSidecarProgressRecord>? progress,
            CancellationToken cancellationToken);
    }

    public sealed class WpdSidecarProcessRunner : IWpdSidecarStreamingProcessRunner
    {
        private const int MaximumOutputCharacters = 64 * 1024 * 1024;
        private const int KillWaitTimeoutMilliseconds = 5000;
        private const int StreamDrainTimeoutMilliseconds = 2000;

        public WpdSidecarProcessResult Run(
            string executablePath,
            string standardInput,
            TimeSpan timeout)
        {
            return RunWithStallTimeout(
                executablePath,
                standardInput,
                timeout,
                null,
                null,
                CancellationToken.None);
        }

        public WpdSidecarProcessResult Run(
            string executablePath,
            string standardInput,
            TimeSpan timeout,
            Action<WpdSidecarProgressRecord>? progress,
            CancellationToken cancellationToken)
        {
            return RunWithStallTimeout(
                executablePath,
                standardInput,
                timeout,
                null,
                progress,
                cancellationToken);
        }

        public static WpdSidecarProcessResult RunWithStallTimeout(
            string executablePath,
            string standardInput,
            TimeSpan timeout,
            TimeSpan? stallTimeout,
            Action<WpdSidecarProgressRecord>? progress,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var elapsed = Stopwatch.StartNew();
            var startInfo = new ProcessStartInfo
            {
                FileName = executablePath,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = WpdProtocolCodec.Utf8NoBom,
                StandardErrorEncoding = WpdProtocolCodec.Utf8NoBom
            };

            using (KillOnCloseJobObject? job = KillOnCloseJobObject.TryCreate())
            using (var process = new Process { StartInfo = startInfo })
            {
                process.Start();
                job?.TryAssign(process);

                long lastProgressTicks = elapsed.ElapsedTicks;
                Task<string> outputTask = ReadOutputAsync(process.StandardOutput);
                Task<string> errorTask = ReadErrorAsync(
                    process.StandardError,
                    record =>
                    {
                        Interlocked.Exchange(ref lastProgressTicks, elapsed.ElapsedTicks);
                        progress?.Invoke(record);
                    });
                Task inputTask = WriteInputAsync(process.StandardInput, standardInput);

                const int waitSliceMilliseconds = 100;
                while (!process.WaitForExit(waitSliceMilliseconds))
                {
                    if (cancellationToken.IsCancellationRequested)
                    {
                        KillAndWait(process);
                        ObserveTasksBounded(inputTask, outputTask, errorTask);
                        cancellationToken.ThrowIfCancellationRequested();
                    }

                    TimeSpan totalElapsed = elapsed.Elapsed;
                    bool totalTimedOut = totalElapsed >= timeout;
                    bool stalled = false;
                    if (stallTimeout.HasValue)
                    {
                        long lastTicks = Interlocked.Read(ref lastProgressTicks);
                        TimeSpan sinceProgress = TimeSpan.FromTicks(
                            Math.Max(0, elapsed.ElapsedTicks - lastTicks));
                        stalled = sinceProgress >= stallTimeout.Value;
                    }

                    if (!totalTimedOut && !stalled)
                    {
                        continue;
                    }

                    int processId = TryGetProcessId(process);
                    var postKillElapsed = Stopwatch.StartNew();
                    bool killSucceeded = KillAndWait(process);
                    postKillElapsed.Stop();
                    ObserveTasksBounded(inputTask, outputTask, errorTask);
                    var timeoutException = new TimeoutException(
                        stalled && !totalTimedOut
                            ? "The WPD sidecar stopped reporting progress."
                            : "The WPD sidecar exceeded the operation timeout.");
                    timeoutException.Data["pid"] = processId;
                    timeoutException.Data["killAttempted"] = true;
                    timeoutException.Data["killSucceeded"] = killSucceeded;
                    timeoutException.Data["postKillWaitMs"] = postKillElapsed.ElapsedMilliseconds;
                    timeoutException.Data["stalled"] = stalled;
                    throw timeoutException;
                }

                ObserveInputTask(inputTask);
                string output = outputTask.GetAwaiter().GetResult();
                string error = errorTask.GetAwaiter().GetResult();
                elapsed.Stop();

                return new WpdSidecarProcessResult(
                    process.ExitCode,
                    output,
                    error,
                    TryGetProcessId(process),
                    elapsed.ElapsedMilliseconds);
            }
        }

        private static Task WriteInputAsync(StreamWriter standardInput, string content)
        {
            return Task.Run(() =>
            {
                try
                {
                    using (var utf8Writer = new StreamWriter(
                        standardInput.BaseStream,
                        WpdProtocolCodec.Utf8NoBom,
                        bufferSize: 4096,
                        leaveOpen: false))
                    {
                        utf8Writer.Write(content);
                        utf8Writer.Flush();
                    }
                }
                catch (IOException)
                {
                    // Sidecar exited before draining stdin; allow caller to read exit code and stderr.
                }
                catch (ObjectDisposedException)
                {
                }
            });
        }

        private static async Task<string> ReadOutputAsync(StreamReader reader)
        {
            var output = new StringBuilder();
            var buffer = new char[8192];
            int read;
            while ((read = await reader.ReadAsync(buffer, 0, buffer.Length).ConfigureAwait(false)) > 0)
            {
                if (output.Length + read > MaximumOutputCharacters)
                {
                    throw new IOException(
                        "The WPD sidecar exceeded the output size limit.");
                }

                output.Append(buffer, 0, read);
            }

            return output.ToString();
        }

        private static bool KillAndWait(Process process)
        {
            bool killed = false;
            try
            {
                if (!process.HasExited)
                {
                    process.Kill();
                    killed = true;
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
                process.WaitForExit(KillWaitTimeoutMilliseconds);
            }
            catch (InvalidOperationException)
            {
            }
            catch (Win32Exception)
            {
            }

            return killed;
        }

        private static int TryGetProcessId(Process process)
        {
            try
            {
                return process.Id;
            }
            catch (InvalidOperationException)
            {
                return -1;
            }
        }

        private static void ObserveInputTask(Task inputTask)
        {
            try
            {
                inputTask.Wait(StreamDrainTimeoutMilliseconds);
            }
            catch (AggregateException)
            {
            }
        }

        private static void ObserveTasksBounded(
            Task inputTask,
            Task<string> outputTask,
            Task<string> errorTask)
        {
            try
            {
                Task.WhenAll(inputTask, outputTask, errorTask).Wait(StreamDrainTimeoutMilliseconds);
            }
            catch (AggregateException)
            {
            }
        }

        private static async Task<string> ReadErrorAsync(
            StreamReader reader,
            Action<WpdSidecarProgressRecord>? progress)
        {
            var error = new StringBuilder();
            string? line;
            while ((line = await reader.ReadLineAsync().ConfigureAwait(false)) != null)
            {
                if (line.StartsWith(WpdProtocolCodec.ProgressPrefix, StringComparison.Ordinal)
                    && TryDeserializeProgress(
                        line.Substring(WpdProtocolCodec.ProgressPrefix.Length),
                        out WpdSidecarProgressRecord? record))
                {
                    progress?.Invoke(record!);
                    continue;
                }

                if (error.Length + line.Length + Environment.NewLine.Length
                    > MaximumOutputCharacters)
                {
                    throw new IOException(
                        "The WPD sidecar exceeded the output size limit.");
                }

                error.AppendLine(line);
            }

            return error.ToString();
        }

        private static bool TryDeserializeProgress(
            string json,
            out WpdSidecarProgressRecord? record)
        {
            try
            {
                record = WpdProtocolCodec.Deserialize<WpdSidecarProgressRecord>(json);
                return record != null;
            }
            catch (Exception exception) when (
                exception is SerializationException
                || exception is XmlException
                || exception is InvalidOperationException)
            {
                record = null;
                return false;
            }
        }

        private sealed class KillOnCloseJobObject : IDisposable
        {
            private const int JobObjectExtendedLimitInformationClass = 9;
            private const uint JobObjectLimitKillOnJobClose = 0x2000;
            private IntPtr handle;

            private KillOnCloseJobObject(IntPtr handle)
            {
                this.handle = handle;
            }

            public static KillOnCloseJobObject? TryCreate()
            {
                try
                {
                    IntPtr job = CreateJobObject(IntPtr.Zero, null);
                    if (job == IntPtr.Zero)
                    {
                        return null;
                    }

                    var info = new JOBOBJECT_EXTENDED_LIMIT_INFORMATION
                    {
                        BasicLimitInformation = new JOBOBJECT_BASIC_LIMIT_INFORMATION
                        {
                            LimitFlags = JobObjectLimitKillOnJobClose
                        }
                    };
                    int length = Marshal.SizeOf<JOBOBJECT_EXTENDED_LIMIT_INFORMATION>();
                    IntPtr pointer = Marshal.AllocHGlobal(length);
                    try
                    {
                        Marshal.StructureToPtr(info, pointer, false);
                        if (!SetInformationJobObject(
                            job,
                            JobObjectExtendedLimitInformationClass,
                            pointer,
                            (uint)length))
                        {
                            CloseHandle(job);
                            return null;
                        }
                    }
                    finally
                    {
                        Marshal.FreeHGlobal(pointer);
                    }

                    return new KillOnCloseJobObject(job);
                }
                catch
                {
                    return null;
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
                catch
                {
                    // Best-effort orphan protection.
                }
            }

            public void Dispose()
            {
                IntPtr current = Interlocked.Exchange(ref handle, IntPtr.Zero);
                if (current != IntPtr.Zero)
                {
                    CloseHandle(current);
                }
            }

            [StructLayout(LayoutKind.Sequential)]
            private struct JOBOBJECT_BASIC_LIMIT_INFORMATION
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
            private struct IO_COUNTERS
            {
                public ulong ReadOperationCount;
                public ulong WriteOperationCount;
                public ulong OtherOperationCount;
                public ulong ReadTransferCount;
                public ulong WriteTransferCount;
                public ulong OtherTransferCount;
            }

            [StructLayout(LayoutKind.Sequential)]
            private struct JOBOBJECT_EXTENDED_LIMIT_INFORMATION
            {
                public JOBOBJECT_BASIC_LIMIT_INFORMATION BasicLimitInformation;
                public IO_COUNTERS IoInfo;
                public UIntPtr ProcessMemoryLimit;
                public UIntPtr JobMemoryLimit;
                public UIntPtr PeakProcessMemoryUsed;
                public UIntPtr PeakJobMemoryUsed;
            }

            [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
            private static extern IntPtr CreateJobObject(IntPtr jobAttributes, string? name);

            [DllImport("kernel32.dll", SetLastError = true)]
            [return: MarshalAs(UnmanagedType.Bool)]
            private static extern bool SetInformationJobObject(
                IntPtr job,
                int infoType,
                IntPtr jobObjectInfo,
                uint jobObjectInfoLength);

            [DllImport("kernel32.dll", SetLastError = true)]
            [return: MarshalAs(UnmanagedType.Bool)]
            private static extern bool AssignProcessToJobObject(IntPtr job, IntPtr process);

            [DllImport("kernel32.dll", SetLastError = true)]
            [return: MarshalAs(UnmanagedType.Bool)]
            private static extern bool CloseHandle(IntPtr handle);
        }
    }

    public sealed class WpdSidecarProcessResult
    {
        public WpdSidecarProcessResult(
            int exitCode,
            string? standardOutput,
            string? standardError,
            int? processId = null,
            long? elapsedMilliseconds = null)
        {
            ExitCode = exitCode;
            StandardOutput = standardOutput ?? string.Empty;
            StandardError = standardError ?? string.Empty;
            ProcessId = processId;
            ElapsedMilliseconds = elapsedMilliseconds;
        }

        public int ExitCode { get; }
        public string StandardOutput { get; }
        public string StandardError { get; }
        public int? ProcessId { get; }
        public long? ElapsedMilliseconds { get; }
    }

    public sealed partial class WpdSidecarResponse
    {
        private static readonly string[] SupportedMediaExtensions =
        {
            ".aac", ".aif", ".aiff", ".alac", ".ape", ".dsf", ".flac",
            ".m4a", ".m4b", ".mp3", ".mp4", ".mpc", ".ogg", ".opus",
            ".wav", ".wma", ".wv"
        };

        public IReadOnlyList<PhonePlaylistFile> EnumeratePlaylists()
        {
            var result = new List<PhonePlaylistFile>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (Objects == null)
            {
                return result;
            }

            foreach (string value in Objects)
            {
                if (string.IsNullOrWhiteSpace(value))
                {
                    continue;
                }

                int separator = value.IndexOf('|');
                if (separator <= 0 || separator == value.Length - 1)
                {
                    continue;
                }

                string objectId = value.Substring(0, separator).Trim();
                string name = value.Substring(separator + 1).Trim();
                if (objectId.Length > 0
                    && IsSafePlaylistFileName(name)
                    && seen.Add(name))
                {
                    result.Add(new PhonePlaylistFile(objectId, name));
                }
            }

            return result;
        }

        public IReadOnlyList<string> EnumeratePlaylistNames()
        {
            var result = new List<string>();
            foreach (PhonePlaylistFile playlist in EnumeratePlaylists())
            {
                result.Add(playlist.BackingName);
            }

            return result;
        }

        public IReadOnlyList<PhonePlaylistContent> DecodePlaylistSnapshot()
        {
            var result = new List<PhonePlaylistContent>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (WpdSidecarPlaylistContent playlist in
                Playlists ?? Array.Empty<WpdSidecarPlaylistContent>())
            {
                if (playlist == null
                    || string.IsNullOrWhiteSpace(playlist.ObjectId)
                    || string.IsNullOrWhiteSpace(playlist.Name)
                    || !seen.Add(playlist.Name!))
                {
                    continue;
                }

                if (!IsSafePlaylistFileName(playlist.Name!))
                {
                    continue;
                }

                try
                {
                    result.Add(new PhonePlaylistContent(
                        playlist.ObjectId!,
                        playlist.Name!,
                        Convert.FromBase64String(playlist.ContentBase64 ?? string.Empty)));
                }
                catch (FormatException exception)
                {
                    throw new IOException(
                        "The WPD sidecar returned invalid playlist content.",
                        exception);
                }
            }

            return result;
        }

        public IReadOnlyList<string> DecodeMediaPaths()
        {
            var result = new List<string>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            IEnumerable<string> values = MediaPathsBase64 != null
                ? MediaPathsBase64.Select(DecodeUtf8Base64)
                : MediaPaths ?? Array.Empty<string>();
            foreach (string value in values)
            {
                if (string.IsNullOrWhiteSpace(value))
                {
                    continue;
                }

                string trimmed = value.Trim().Replace('\\', '/');
                if (trimmed.Length == 0
                    || trimmed[0] == '/'
                    || IsDriveRooted(trimmed))
                {
                    continue;
                }

                string normalized = trimmed.Trim('/');
                string extension = GetExtensionSafe(normalized);
                if (normalized.Length == 0
                    || normalized == "."
                    || normalized == ".."
                    || normalized.StartsWith("../", StringComparison.Ordinal)
                    || normalized.EndsWith("/..", StringComparison.Ordinal)
                    || normalized.Contains("/../")
                    || !IsSupportedMediaExtension(extension)
                    || !seen.Add(normalized))
                {
                    continue;
                }

                result.Add(normalized);
            }

            return result;
        }

        private static string DecodeUtf8Base64(string value)
        {
            try
            {
                return Encoding.UTF8.GetString(Convert.FromBase64String(value ?? string.Empty));
            }
            catch (FormatException exception)
            {
                throw new InvalidDataException(
                    "The WPD sidecar returned an invalid encoded media path.",
                    exception);
            }
        }

        private static readonly char[] DirectorySeparators = { '/', '\\' };

        private static bool IsSafePlaylistFileName(string name)
        {
            if (name.IndexOfAny(DirectorySeparators) >= 0 || name == "." || name == "..")
            {
                return false;
            }

            string extension = GetExtensionSafe(name);
            return string.Equals(extension, ".m3u", StringComparison.OrdinalIgnoreCase)
                || string.Equals(extension, ".m3u8", StringComparison.OrdinalIgnoreCase);
        }

        private static string GetExtensionSafe(string path)
        {
            int separator = Math.Max(path.LastIndexOf('/'), path.LastIndexOf('\\'));
            string leaf = separator < 0 ? path : path.Substring(separator + 1);
            int dot = leaf.LastIndexOf('.');
            return dot <= 0 || dot == leaf.Length - 1
                ? string.Empty
                : leaf.Substring(dot);
        }

        private static bool IsDriveRooted(string path) =>
            path.Length >= 2
            && char.IsLetter(path[0])
            && path[1] == ':';

        private static bool IsSupportedMediaExtension(string extension) =>
            SupportedMediaExtensions.Contains(
                extension,
                StringComparer.OrdinalIgnoreCase);
    }
}
