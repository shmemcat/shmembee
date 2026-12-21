using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using Shmembee.Core.Recipes;

namespace Shmembee.Infrastructure.Recipes
{
    public sealed class LiveRecipeBackupEntry
    {
        public LiveRecipeBackupEntry(string filePath, string folderName, DateTimeOffset timestamp)
        {
            FilePath = filePath;
            FolderName = folderName;
            Timestamp = timestamp;
        }

        public string FilePath { get; }

        public string FolderName { get; }

        public DateTimeOffset Timestamp { get; }
    }

    /// <summary>
    /// Stores timestamped backups of shmemplay-recipes.json in a dedicated
    /// "Backups\Live Recipe Backups" sibling folder so existing MusicBee and Mobile M3U
    /// backup directories remain completely untouched.
    /// </summary>
    public sealed class LiveRecipeBackup
    {
        private readonly string rootDirectory;
        private readonly Func<DateTimeOffset> now;

        public LiveRecipeBackup(
            string backupRootDirectory,
            Func<DateTimeOffset>? now = null)
        {
            if (string.IsNullOrWhiteSpace(backupRootDirectory))
            {
                throw new ArgumentException("A backup root directory is required.", nameof(backupRootDirectory));
            }

            rootDirectory = Path.Combine(
                Path.GetFullPath(backupRootDirectory),
                "Backups",
                "Live Recipe Backups");
            this.now = now ?? (() => DateTimeOffset.Now);
        }

        public string RootDirectory => rootDirectory;

        public string Create(byte[] recipeJsonBytes)
        {
            if (recipeJsonBytes == null || recipeJsonBytes.Length == 0)
            {
                throw new ArgumentException("Recipe backup bytes cannot be empty.", nameof(recipeJsonBytes));
            }

            Directory.CreateDirectory(rootDirectory);
            string timestamp = now().ToString("yyyy-MM-dd HH-mm-ss", CultureInfo.InvariantCulture);
            string tempDir = Path.Combine(rootDirectory, ".tmp-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);
            try
            {
                File.WriteAllBytes(
                    Path.Combine(tempDir, LiveRecipeDocument.SidecarFileName),
                    recipeJsonBytes);
                string finalDir = MoveToUniqueDirectory(tempDir, timestamp);
                return Path.Combine(finalDir, LiveRecipeDocument.SidecarFileName);
            }
            finally
            {
                TryDeleteDirectory(tempDir);
            }
        }

        public IReadOnlyList<LiveRecipeBackupEntry> ListBackups()
        {
            if (!Directory.Exists(rootDirectory))
            {
                return Array.Empty<LiveRecipeBackupEntry>();
            }

            var results = new List<LiveRecipeBackupEntry>();
            foreach (string dir in Directory.GetDirectories(rootDirectory))
            {
                string folderName = Path.GetFileName(dir);
                if (folderName.StartsWith(".tmp-", StringComparison.Ordinal))
                {
                    continue;
                }

                string file = Path.Combine(dir, LiveRecipeDocument.SidecarFileName);
                if (!File.Exists(file))
                {
                    continue;
                }

                DateTimeOffset stamp = new DateTimeOffset(File.GetLastWriteTimeUtc(file), TimeSpan.Zero);
                results.Add(new LiveRecipeBackupEntry(file, folderName, stamp));
            }

            return results
                .OrderByDescending(item => item.FolderName, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        private string MoveToUniqueDirectory(string tempDir, string timestamp)
        {
            for (int suffix = 1; suffix < 1000; suffix++)
            {
                string candidate = suffix == 1
                    ? Path.Combine(rootDirectory, timestamp)
                    : Path.Combine(rootDirectory, timestamp + "-" + suffix.ToString("00", CultureInfo.InvariantCulture));
                if (Directory.Exists(candidate) || File.Exists(candidate))
                {
                    continue;
                }

                try
                {
                    Directory.Move(tempDir, candidate);
                    return candidate;
                }
                catch (IOException) when (Directory.Exists(candidate) || File.Exists(candidate))
                {
                }
            }

            throw new IOException("Could not allocate a unique live recipe backup directory.");
        }

        private static void TryDeleteDirectory(string path)
        {
            try
            {
                if (Directory.Exists(path))
                {
                    Directory.Delete(path, recursive: true);
                }
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    }
}
