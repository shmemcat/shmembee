using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.Serialization.Json;
using System.Text;

namespace Shmembee.Windows
{
    public sealed class WpdSidecarRequest
    {
        public int ProtocolVersion { get; set; }
        public string? OperationId { get; set; }
        public string? Operation { get; set; }
        public string? Device { get; set; }
        public string? Storage { get; set; }
        public string? Folder { get; set; }
        public string? Name { get; set; }
        public string? ActivityId { get; set; }
        public string? DiagnosticsPath { get; set; }
        public int? ProgressProtocolVersion { get; set; }
    }

    public sealed class WpdSidecarProgressRecord
    {
        public int Version { get; set; }
        public string? OperationId { get; set; }
        public string? Stage { get; set; }
        public int ObjectsScanned { get; set; }
        public int FoldersCompleted { get; set; }
        public int FoldersPending { get; set; }
        public int MediaFilesFound { get; set; }
        public long ElapsedMilliseconds { get; set; }
    }

    public sealed partial class WpdSidecarResponse
    {
        public int ProtocolVersion { get; set; } = 1;
        public string? OperationId { get; set; }
        public bool Success { get; set; }
        public bool Found { get; set; }
        public string? ContentBase64 { get; set; }
        public string? Error { get; set; }
        public string? Stage { get; set; }
        public int? HResult { get; set; }
        public string? OriginalObjectId { get; set; }
        public string? DeviceId { get; set; }
        public string? StorageId { get; set; }
        public string? FolderId { get; set; }
        public string? ObjectId { get; set; }
        public string? Sha256 { get; set; }
        public int? ByteCount { get; set; }
        public string[]? Objects { get; set; }
        public string[]? MediaPaths { get; set; }
        public string[]? MediaPathsBase64 { get; set; }
        public WpdSidecarPlaylistContent[]? Playlists { get; set; }

        public static WpdSidecarResponse Failure(
            string? operationId,
            string stage,
            string error,
            int? hresult) =>
            new WpdSidecarResponse
            {
                ProtocolVersion = 1,
                OperationId = operationId,
                Success = false,
                Stage = stage,
                Error = error,
                HResult = hresult
            };
    }

    public sealed class WpdSidecarPlaylistContent
    {
        public string? ObjectId { get; set; }
        public string? Name { get; set; }
        public string? ContentBase64 { get; set; }
        public int ByteCount { get; set; }
    }

    internal static class WpdProtocolCodec
    {
        public const string ProgressPrefix = "SHMEMBEE_PROGRESS\t";
        public static readonly Encoding Utf8NoBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);

        public static string Serialize<T>(T value)
        {
            using (var stream = new MemoryStream())
            {
                CreateSerializer<T>().WriteObject(stream, value);
                return Utf8NoBom.GetString(stream.ToArray());
            }
        }

        public static T? Deserialize<T>(string value)
            where T : class
        {
            using (var stream = new MemoryStream(Utf8NoBom.GetBytes(value)))
            {
                return (T?)CreateSerializer<T>().ReadObject(stream);
            }
        }

        public static int? DeepestComHResult(Exception exception)
        {
            int? result = null;
            for (Exception? current = exception; current != null; current = current.InnerException)
            {
                if (current is COMException)
                {
                    result = current.HResult;
                }
            }

            return result;
        }

        private static DataContractJsonSerializer CreateSerializer<T>() =>
            new DataContractJsonSerializer(
                typeof(T),
                new DataContractJsonSerializerSettings
                {
                    MaxItemsInObjectGraph = 1000000
                });
    }
}
