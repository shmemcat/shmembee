#pragma warning disable CA1305 // Diagnostic numeric values are machine-readable JSON strings.
#pragma warning disable CA1850 // SHA256.HashData is unavailable on .NET Framework 4.8.
#pragma warning disable CA1872 // Convert.ToHexStringLower is unavailable on .NET Framework 4.8.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using Shmembee.Windows;

namespace Shmembee.WpdSidecar
{
    internal interface IWpdSession : IDisposable
    {
        string DeviceId { get; }

        IEnumerable<string> Children(string parent);

        WpdObjectInfo Info(string objectId);

        string Name(string objectId);

        byte[] Read(string objectId);
    }

    internal sealed class WpdObjectInfo
    {
        public WpdObjectInfo(string name, bool isFolder)
        {
            Name = name;
            IsFolder = isFolder;
        }

        public string Name { get; }

        public bool IsFolder { get; }
    }

    internal sealed class WpdOperations
    {
        private const string DeviceRoot = "DEVICE";
        private static readonly char[] FolderSeparators = { '/', '\\' };
        private const int MaximumMediaFolderDepth = 64;
        private const int MaximumMediaObjectCount = 250000;
        private const int MediaProgressIntervalMilliseconds = 500;

        private string? stage;
        private readonly Func<string, IWpdSession> openSession;
        private readonly WpdDiagnosticJournal? journal;
        private readonly Action<MediaTraversalProgress>? mediaProgress;

        public WpdOperations(
            Func<string, IWpdSession> openSession,
            WpdDiagnosticJournal? journal = null,
            Action<MediaTraversalProgress>? mediaProgress = null)
        {
            this.openSession = openSession ?? throw new ArgumentNullException(nameof(openSession));
            this.journal = journal;
            this.mediaProgress = mediaProgress;
        }

        private void Stage(string value, string? substage = null)
        {
            stage = value;
            journal?.Write(
                "sidecar",
                "stage",
                WpdDiagnosticJournal.Data("stage", value, "substage", substage));
        }

        public WpdSidecarResponse Execute(WpdSidecarRequest request)
        {
            var response = new WpdSidecarResponse
            {
                ProtocolVersion = 1,
                OperationId = request?.OperationId
            };
            try
            {
                Validate(request!);
                Stage("resolve-device", "enumerate-and-open");
                using (IWpdSession session = openSession(request!.Device!))
                {
                    response.DeviceId = session.DeviceId;
                    Stage("resolve-storage", "exact-child");
                    response.StorageId = ResolveExact(session, DeviceRoot, request.Storage!);
                    Stage("resolve-folder", "path-segments");
                    response.FolderId = ResolvePath(session, response.StorageId, request.Folder);

                    switch (request.Operation!.ToLowerInvariant())
                    {
                        case "probe":
                            Probe(session, response.FolderId, request.Name, response);
                            break;
                        case "snapshot-playlists":
                            SnapshotPlaylists(session, response.FolderId, response);
                            break;
                        case "snapshot-media-paths":
                            SnapshotMediaPaths(
                                session,
                                response.FolderId,
                                request.Folder,
                                response);
                            break;
                        case "read":
                            Read(session, response.FolderId, request.Name!, response);
                            break;
                        default:
                            throw new ArgumentException(
                                "Unknown or unsupported read-only operation: " + request.Operation);
                    }
                }

                response.Success = true;
                response.Stage = "complete";
            }
            catch (Exception exception)
            {
                response.Success = false;
                response.Stage = stage ?? "request";
                response.Error = exception.Message;
                response.HResult = WpdProtocolCodec.DeepestComHResult(exception);
                var data = WpdDiagnosticJournal.Data(
                    "stage", response.Stage,
                    "deviceId", response.DeviceId,
                    "storageId", response.StorageId,
                    "folderId", response.FolderId,
                    "originalObjectId", response.OriginalObjectId);
                WpdDiagnosticJournal.AddException(data, exception);
                journal?.Write("sidecar", "operation.failure", data);
            }

            return response;
        }

        private void Probe(
            IWpdSession session,
            string folderId,
            string? name,
            WpdSidecarResponse response)
        {
            stage = "enumerate-folder";
            response.Objects = session.Children(folderId)
                .Select(id => id + "|" + session.Name(id))
                .ToArray();
            if (!string.IsNullOrWhiteSpace(name))
            {
                response.OriginalObjectId = ResolveOptionalExact(session, folderId, name!);
                if (response.OriginalObjectId != null)
                {
                    response.Found = true;
                    byte[] bytes = ReadById(session, response.OriginalObjectId);
                    response.Sha256 = Hash(bytes);
                    response.ByteCount = bytes.Length;
                }
            }
        }

        private void Read(
            IWpdSession session,
            string folderId,
            string name,
            WpdSidecarResponse response)
        {
            stage = "resolve-object";
            response.ObjectId = ResolveExact(session, folderId, name);
            response.Found = true;
            byte[] bytes = ReadById(session, response.ObjectId);
            response.ContentBase64 = Convert.ToBase64String(bytes);
            response.Sha256 = Hash(bytes);
            response.ByteCount = bytes.Length;
        }

        private void SnapshotPlaylists(
            IWpdSession session,
            string folderId,
            WpdSidecarResponse response)
        {
            stage = "snapshot-playlists";
            var playlists = new List<WpdSidecarPlaylistContent>();
            foreach (string objectId in session.Children(folderId))
            {
                string name = session.Name(objectId);
                if (!IsPlaylistFileName(name))
                {
                    continue;
                }

                byte[] bytes = ReadById(session, objectId);
                playlists.Add(new WpdSidecarPlaylistContent
                {
                    ObjectId = objectId,
                    Name = name,
                    ContentBase64 = Convert.ToBase64String(bytes),
                    ByteCount = bytes.Length
                });
            }

            response.Playlists = playlists.ToArray();
        }

        private void SnapshotMediaPaths(
            IWpdSession session,
            string folderId,
            string? folderPath,
            WpdSidecarResponse response)
        {
            stage = "snapshot-media-paths";
            string normalizedRoot = NormalizeRelativePath(folderPath);
            var paths = new List<string>();
            var visitedFolders = new HashSet<string>(StringComparer.Ordinal);
            var pending = new Stack<MediaFolder>();
            pending.Push(new MediaFolder(folderId, normalizedRoot, 0));
            int objectCount = 0;
            int foldersCompleted = 0;
            var elapsedTimer = Stopwatch.StartNew();
            long lastProgressMilliseconds = 0;
            ReportMediaProgress(
                objectCount,
                foldersCompleted,
                pending.Count,
                paths.Count,
                elapsedTimer.ElapsedMilliseconds);
            while (pending.Count > 0)
            {
                MediaFolder folder = pending.Pop();
                if (folder.Depth > MaximumMediaFolderDepth)
                {
                    throw new InvalidOperationException(
                        "The phone media folder exceeds the maximum supported depth of "
                            + MaximumMediaFolderDepth + ".");
                }

                if (!visitedFolders.Add(folder.ObjectId))
                {
                    throw new InvalidOperationException(
                        "A cycle was detected while enumerating WPD folder "
                            + folder.ObjectId + ".");
                }

                foreach (string objectId in session.Children(folder.ObjectId))
                {
                    objectCount++;
                    if (objectCount > MaximumMediaObjectCount)
                    {
                        throw new InvalidOperationException(
                            "The phone media folder contains more than "
                                + MaximumMediaObjectCount + " objects.");
                    }

                    WpdObjectInfo info = session.Info(objectId);
                    string name = info.Name;
                    if (!IsSafePathSegment(name, isRootSegment: folder.RelativePath.Length == 0))
                    {
                        journal?.Write(
                            "sidecar",
                            "media.skip-unsafe-segment",
                            WpdDiagnosticJournal.Data(
                                "objectId", objectId,
                                "parentPath", folder.RelativePath));
                        continue;
                    }

                    string relativePath = folder.RelativePath.Length == 0
                        ? name
                        : folder.RelativePath + "/" + name;
                    if (info.IsFolder)
                    {
                        pending.Push(new MediaFolder(
                            objectId,
                            relativePath,
                            folder.Depth + 1));
                    }
                    else
                    {
                        paths.Add(relativePath);
                    }

                    long elapsedMilliseconds = elapsedTimer.ElapsedMilliseconds;
                    if (elapsedMilliseconds - lastProgressMilliseconds
                        >= MediaProgressIntervalMilliseconds)
                    {
                        ReportMediaProgress(
                            objectCount,
                            foldersCompleted,
                            pending.Count,
                            paths.Count,
                            elapsedMilliseconds);
                        lastProgressMilliseconds = elapsedMilliseconds;
                    }
                }

                foldersCompleted++;
            }

            ReportMediaProgress(
                objectCount,
                foldersCompleted,
                pending.Count,
                paths.Count,
                elapsedTimer.ElapsedMilliseconds);
            response.MediaPathsBase64 = paths
                .Select(path => Convert.ToBase64String(Encoding.UTF8.GetBytes(path)))
                .ToArray();
        }

        private void ReportMediaProgress(
            int objectsScanned,
            int foldersCompleted,
            int foldersPending,
            int mediaFilesFound,
            long elapsedMilliseconds)
        {
            mediaProgress?.Invoke(new MediaTraversalProgress
            {
                ObjectsScanned = objectsScanned,
                FoldersCompleted = foldersCompleted,
                FoldersPending = foldersPending,
                MediaFilesFound = mediaFilesFound,
                ElapsedMilliseconds = elapsedMilliseconds
            });
        }

        internal sealed class MediaTraversalProgress
        {
            public int ObjectsScanned { get; set; }
            public int FoldersCompleted { get; set; }
            public int FoldersPending { get; set; }
            public int MediaFilesFound { get; set; }
            public long ElapsedMilliseconds { get; set; }
        }

        private sealed class MediaFolder
        {
            public MediaFolder(string objectId, string relativePath, int depth)
            {
                ObjectId = objectId;
                RelativePath = relativePath;
                Depth = depth;
            }

            public string ObjectId { get; }
            public string RelativePath { get; }
            public int Depth { get; }
        }

        private static string NormalizeRelativePath(string? path)
        {
            string[] segments = (path ?? string.Empty)
                .Split(FolderSeparators, StringSplitOptions.RemoveEmptyEntries);
            for (int index = 0; index < segments.Length; index++)
            {
                if (!IsSafePathSegment(segments[index], isRootSegment: index == 0))
                {
                    throw new ArgumentException("Folder contains an unsafe path segment.");
                }
            }

            return string.Join("/", segments);
        }

        private static bool IsSafePathSegment(string value, bool isRootSegment)
        {
            if (string.IsNullOrWhiteSpace(value)
                || value == "."
                || value == ".."
                || value.IndexOfAny(FolderSeparators) >= 0)
            {
                return false;
            }

            if (isRootSegment
                && value.Length >= 2
                && char.IsLetter(value[0])
                && value[1] == ':')
            {
                return false;
            }

            foreach (char character in value)
            {
                if (char.IsControl(character))
                {
                    return false;
                }
            }

            return true;
        }

        private static bool IsPlaylistFileName(string name)
        {
            if (!IsSafePathSegment(name, isRootSegment: true))
            {
                return false;
            }

            int dot = name.LastIndexOf('.');
            if (dot <= 0 || dot == name.Length - 1)
            {
                return false;
            }

            string extension = name.Substring(dot);
            return string.Equals(extension, ".m3u", StringComparison.OrdinalIgnoreCase)
                || string.Equals(extension, ".m3u8", StringComparison.OrdinalIgnoreCase);
        }

        private byte[] ReadById(IWpdSession session, string objectId)
        {
            stage = "read-stream";
            return session.Read(objectId);
        }

        private static string ResolvePath(IWpdSession session, string parent, string? path)
        {
            foreach (string segment in (path ?? string.Empty)
                .Split(FolderSeparators, StringSplitOptions.RemoveEmptyEntries))
            {
                parent = ResolveExact(session, parent, segment);
            }

            return parent;
        }

        private static string ResolveExact(IWpdSession session, string parent, string name)
        {
            string? id = ResolveOptionalExact(session, parent, name);
            return id ?? throw new FileNotFoundException(
                "No exact WPD object named '" + name + "' exists under " + parent + ".");
        }

        private static string? ResolveOptionalExact(
            IWpdSession session,
            string parent,
            string name)
        {
            string[] matches = session.Children(parent)
                .Where(id => string.Equals(
                    session.Name(id), name, StringComparison.Ordinal))
                .ToArray();
            if (matches.Length > 1)
            {
                throw new InvalidOperationException(
                    "Multiple exact WPD objects named '" + name + "' exist under "
                    + parent + ": " + string.Join(", ", matches));
            }

            return matches.SingleOrDefault();
        }

        private static void Validate(WpdSidecarRequest request)
        {
            if (request == null)
            {
                throw new ArgumentNullException(nameof(request));
            }

            if (string.IsNullOrWhiteSpace(request.Operation))
            {
                throw new ArgumentException("Operation is required.");
            }

            if (string.IsNullOrWhiteSpace(request.Device))
            {
                throw new ArgumentException("Device is required.");
            }

            if (string.IsNullOrWhiteSpace(request.Storage))
            {
                throw new ArgumentException("Storage is required.");
            }

            string operation = request.Operation!.ToLowerInvariant();
            if (operation == "read" && string.IsNullOrWhiteSpace(request.Name))
            {
                throw new ArgumentException("Name is required.");
            }
        }

        private static string Hash(byte[] bytes)
        {
            using (var sha = SHA256.Create())
            {
                return BitConverter.ToString(sha.ComputeHash(bytes))
                    .Replace("-", string.Empty)
                    .ToLowerInvariant();
            }
        }
    }
}
