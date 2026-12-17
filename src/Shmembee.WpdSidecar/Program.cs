using System;
using System.IO;
using Shmembee.Windows;

namespace Shmembee.WpdSidecar
{
    internal static class Program
    {
        [MTAThread]
        private static int Main()
        {
            WpdSidecarResponse response;
            WpdSidecarRequest? request = null;
            WpdDiagnosticJournal? journal = null;
            StreamWriter? stderrWriter = null;
            try
            {
                string input;
                using (var reader = new StreamReader(
                    Console.OpenStandardInput(),
                    WpdProtocolCodec.Utf8NoBom,
                    detectEncodingFromByteOrderMarks: true,
                    bufferSize: 4096,
                    leaveOpen: true))
                {
                    input = reader.ReadToEnd();
                }

                request = WpdProtocolCodec.Deserialize<WpdSidecarRequest>(input)
                    ?? throw new InvalidOperationException("The JSON request is empty.");
                if (!string.IsNullOrWhiteSpace(request.DiagnosticsPath))
                {
                    journal = new WpdDiagnosticJournal(
                        request.DiagnosticsPath!,
                        request.ActivityId,
                        request.OperationId);
                    journal.Write(
                        "sidecar",
                        "sidecar.start",
                        WpdDiagnosticJournal.Data(
                            "operation", request.Operation,
                            "runtime", Environment.Version.ToString()));
                }

                Action<WpdOperations.MediaTraversalProgress>? progress = null;
                if (request.ProgressProtocolVersion == 1)
                {
                    stderrWriter = new StreamWriter(
                        Console.OpenStandardError(),
                        WpdProtocolCodec.Utf8NoBom,
                        bufferSize: 1024,
                        leaveOpen: true)
                    {
                        AutoFlush = true
                    };
                    string? opId = request.OperationId;
                    progress = value => WriteProgress(stderrWriter, opId, value);
                }

                response = new WpdOperations(
                    deviceName => WpdSession.Open(deviceName, journal),
                    journal,
                    progress).Execute(request);
            }
            catch (Exception exception)
            {
                var data = WpdDiagnosticJournal.Data("stage", "request");
                WpdDiagnosticJournal.AddException(data, exception);
                journal?.Write("sidecar", "operation.failure", data);
                response = WpdSidecarResponse.Failure(
                    request?.OperationId,
                    "request",
                    exception.Message,
                    WpdProtocolCodec.DeepestComHResult(exception));
            }
            finally
            {
                stderrWriter?.Dispose();
            }

            journal?.Write(
                "sidecar",
                "sidecar.exit",
                WpdDiagnosticJournal.Data(
                    "success", response.Success.ToString(),
                    "stage", response.Stage));
            using (var stdoutWriter = new StreamWriter(
                Console.OpenStandardOutput(),
                WpdProtocolCodec.Utf8NoBom,
                bufferSize: 4096,
                leaveOpen: true))
            {
                stdoutWriter.Write(WpdProtocolCodec.Serialize(response));
                stdoutWriter.Flush();
            }

            return response.Success ? 0 : 1;
        }

        private static void WriteProgress(
            StreamWriter stderrWriter,
            string? operationId,
            WpdOperations.MediaTraversalProgress value)
        {
            var record = new WpdSidecarProgressRecord
            {
                Version = 1,
                OperationId = operationId,
                Stage = "snapshot-media-paths",
                ObjectsScanned = value.ObjectsScanned,
                FoldersCompleted = value.FoldersCompleted,
                FoldersPending = value.FoldersPending,
                MediaFilesFound = value.MediaFilesFound,
                ElapsedMilliseconds = value.ElapsedMilliseconds
            };
            stderrWriter.WriteLine(
                WpdProtocolCodec.ProgressPrefix + WpdProtocolCodec.Serialize(record));
        }
    }
}
