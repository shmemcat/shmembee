using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Xml;
using Shmembee.Application.Desktop;
using Shmembee.Core.AudioSync;
using Shmembee.Core.Paths;
using Shmembee.Infrastructure.Persistence;

namespace Shmembee.Infrastructure.Settings
{
    [DataContract]
    public sealed class DesktopSettings
    {
        public const string DefaultDeviceName = "MLE S24U";
        public const string DefaultPlaylistFolder = "gmmp/playlists";
        public const string DefaultPhoneMediaFolder = "Music";
        public const string DefaultPostSyncBackupPath =
            @"D:\My Documents\Shmembee";
        public const string DefaultGeneratedPlaylistPath =
            @"D:\My Documents\Shmembee\Mobile Playlists";
        public const string DefaultAdbPath =
            @"C:\Users\emily\AppData\Local\Android\Sdk\platform-tools\adb.exe";
        public const string DefaultAndroidStorageRoot = "/storage/emulated/0";
        public const string DefaultAudioNamingTemplate = MusicNamingTemplate.DefaultTemplate;
        public const int DefaultMaxEmbeddedArtworkPixels = 600;
        public const bool DefaultDeleteUnlistedPhoneAudio = true;

        public DesktopSettings()
        {
            DeviceName = DefaultDeviceName;
            PlaylistFolder = DefaultPlaylistFolder;
            PhoneMediaFolder = DefaultPhoneMediaFolder;
            TimeoutSeconds = 300;
            DatabasePath = string.Empty;
            BackupPath = string.Empty;
            PostSyncBackupPath = DefaultPostSyncBackupPath;
            GeneratedPlaylistPath = DefaultGeneratedPlaylistPath;
            AdbPath = DefaultAdbPath;
            DeviceSerial = string.Empty;
            AndroidStorageRoot = DefaultAndroidStorageRoot;
            PlaylistAssociations = new List<PlaylistAssociation>();
            IgnoredPlaylistIds = new List<string>();
            AudioNamingTemplate = DefaultAudioNamingTemplate;
            MaxEmbeddedArtworkPixels = DefaultMaxEmbeddedArtworkPixels;
            DeleteUnlistedPhoneAudio = DefaultDeleteUnlistedPhoneAudio;
        }

        [DataMember(Order = 1)]
        public string DeviceName { get; set; }

        [DataMember(Order = 3)]
        public string PlaylistFolder { get; set; }

        [DataMember(Order = 4)]
        public int TimeoutSeconds { get; set; }

        [DataMember(Order = 5)]
        public string DatabasePath { get; set; }

        [DataMember(Order = 6)]
        public string BackupPath { get; set; }

        [DataMember(Order = 7)]
        public bool PlaylistSyncWarningAcknowledged { get; set; }

        [DataMember(Order = 8)]
        public List<PlaylistAssociation> PlaylistAssociations { get; set; }

        [DataMember(Order = 9)]
        public string PostSyncBackupPath { get; set; }

        [DataMember(Order = 10)]
        public string PhoneMediaFolder { get; set; }

        [DataMember(Order = 11)]
        public string GeneratedPlaylistPath { get; set; }

        [DataMember(Order = 12, EmitDefaultValue = false)]
        public string AdbPath { get; set; }

        [DataMember(Order = 13, EmitDefaultValue = false)]
        public string DeviceSerial { get; set; }

        [DataMember(Order = 14, EmitDefaultValue = false)]
        public string AndroidStorageRoot { get; set; }

        [DataMember(Order = 15, EmitDefaultValue = false)]
        public List<string> IgnoredPlaylistIds { get; set; }

        [DataMember(Order = 16, EmitDefaultValue = false)]
        public int WindowWidth { get; set; }

        [DataMember(Order = 17, EmitDefaultValue = false)]
        public int WindowHeight { get; set; }

        [DataMember(Order = 18, EmitDefaultValue = false)]
        public int SplitterDistance { get; set; }

        [DataMember(Order = 19, EmitDefaultValue = false)]
        public bool ShowFilePaths { get; set; }

        [DataMember(Order = 20, EmitDefaultValue = false)]
        public string AudioNamingTemplate { get; set; }

        [DataMember(Order = 21, EmitDefaultValue = false)]
        public int? MaxEmbeddedArtworkPixels { get; set; }

        [DataMember(Order = 22, EmitDefaultValue = false)]
        public bool? DeleteUnlistedPhoneAudio { get; set; }

        public int EffectiveMaxEmbeddedArtworkPixels =>
            MaxEmbeddedArtworkPixels.HasValue
                ? Math.Max(0, Math.Min(4096, MaxEmbeddedArtworkPixels.Value))
                : DefaultMaxEmbeddedArtworkPixels;

        public bool EffectiveDeleteUnlistedPhoneAudio =>
            DeleteUnlistedPhoneAudio ?? DefaultDeleteUnlistedPhoneAudio;
    }

    [DataContract]
    public sealed class PlaylistAssociation
    {
        public PlaylistAssociation()
        {
            PlaylistId = string.Empty;
            PhoneBackingName = string.Empty;
        }

        public PlaylistAssociation(
            string playlistId,
            string phoneBackingName,
            string? musicBeePlaylistName = null,
            string? musicBeePlaylistId = null,
            string? phonePlaylistId = null,
            bool isExplicitCorrection = false)
        {
            PlaylistId = playlistId;
            PhoneBackingName = phoneBackingName;
            MusicBeePlaylistName = musicBeePlaylistName ?? playlistId;
            MusicBeePlaylistId = musicBeePlaylistId ?? playlistId;
            PhonePlaylistId = phonePlaylistId ?? phoneBackingName;
            IsExplicitCorrection = isExplicitCorrection;
        }

        [DataMember(Order = 1)]
        public string PlaylistId { get; set; }

        [DataMember(Order = 2)]
        public string PhoneBackingName { get; set; }

        [DataMember(Order = 3)]
        public string MusicBeePlaylistName { get; set; } = string.Empty;

        [DataMember(Order = 4, EmitDefaultValue = false)]
        public string MusicBeePlaylistId { get; set; } = string.Empty;

        [DataMember(Order = 5, EmitDefaultValue = false)]
        public string PhonePlaylistId { get; set; } = string.Empty;

        [DataMember(Order = 6, EmitDefaultValue = false)]
        public bool IsExplicitCorrection { get; set; }

        public PlaylistPairingCorrection ToPairingCorrection() =>
            new PlaylistPairingCorrection(
                string.IsNullOrWhiteSpace(MusicBeePlaylistId)
                    ? PlaylistId
                    : MusicBeePlaylistId,
                string.IsNullOrWhiteSpace(PhonePlaylistId)
                    ? PhoneBackingName
                    : PhonePlaylistId);

        public static PlaylistAssociation FromExplicitCorrection(
            string musicBeePlaylistId,
            string musicBeePlaylistName,
            string phonePlaylistId,
            string phoneBackingName) =>
            new PlaylistAssociation(
                musicBeePlaylistId,
                phoneBackingName,
                musicBeePlaylistName,
                musicBeePlaylistId,
                phonePlaylistId,
                isExplicitCorrection: true);
    }

    public sealed class DesktopSettingsStore
    {
        private readonly object gate = new object();
        private readonly string settingsPath;

        public DesktopSettingsStore(string settingsPath)
        {
            if (string.IsNullOrWhiteSpace(settingsPath))
            {
                throw new ArgumentException("A settings path is required.", nameof(settingsPath));
            }

            this.settingsPath = Path.GetFullPath(settingsPath);
        }

        public string? LastQuarantinedCorruptPath { get; private set; }

        public DesktopSettings Load() => Load(out _);

        public DesktopSettings Load(out string? quarantinedCorruptPath)
        {
            lock (gate)
            {
                quarantinedCorruptPath = null;
                LastQuarantinedCorruptPath = null;
                if (!File.Exists(settingsPath))
                {
                    return new DesktopSettings();
                }

                try
                {
                    using (MemoryStream stream = AtomicFileWriter.OpenJsonReadStream(settingsPath))
                    {
                        var serializer = new DataContractJsonSerializer(typeof(DesktopSettings));
                        var settings = serializer.ReadObject(stream) as DesktopSettings;
                        return settings == null ? new DesktopSettings() : Validate(settings);
                    }
                }
                catch (Exception exception) when (
                    exception is SerializationException
                    || exception is XmlException
                    || exception is InvalidDataContractException)
                {
                    quarantinedCorruptPath = AtomicFileWriter.QuarantineCorruptFile(settingsPath);
                    LastQuarantinedCorruptPath = quarantinedCorruptPath;
                    return new DesktopSettings();
                }
            }
        }

        public DesktopSettings Save(DesktopSettings settings)
        {
            if (settings == null)
            {
                throw new ArgumentNullException(nameof(settings));
            }

            DesktopSettings validated = Validate(settings);
            lock (gate)
            {
                AtomicFileWriter.Write(
                    settingsPath,
                    stream =>
                    {
                        var serializer = new DataContractJsonSerializer(typeof(DesktopSettings));
                        serializer.WriteObject(stream, validated);
                    });
            }

            return validated;
        }

        private static DesktopSettings Validate(DesktopSettings settings)
        {
            return new DesktopSettings
            {
                DeviceName = OptionalOrDefault(
                    settings.DeviceName,
                    DesktopSettings.DefaultDeviceName),
                PlaylistFolder = ValidFolderOrDefault(
                    settings.PlaylistFolder,
                    DesktopSettings.DefaultPlaylistFolder),
                PhoneMediaFolder = ValidFolderOrDefault(
                    settings.PhoneMediaFolder,
                    DesktopSettings.DefaultPhoneMediaFolder),
                TimeoutSeconds = settings.TimeoutSeconds < 5
                    || settings.TimeoutSeconds > 1800
                    ? 300
                    : settings.TimeoutSeconds,
                DatabasePath = settings.DatabasePath?.Trim() ?? string.Empty,
                BackupPath = settings.BackupPath?.Trim() ?? string.Empty,
                PlaylistSyncWarningAcknowledged =
                    settings.PlaylistSyncWarningAcknowledged,
                PlaylistAssociations = ValidateAssociations(settings.PlaylistAssociations),
                PostSyncBackupPath = OptionalOrDefault(
                    settings.PostSyncBackupPath,
                    DesktopSettings.DefaultPostSyncBackupPath),
                GeneratedPlaylistPath = OptionalOrDefault(
                    settings.GeneratedPlaylistPath,
                    DesktopSettings.DefaultGeneratedPlaylistPath),
                AdbPath = OptionalOrDefault(
                    settings.AdbPath,
                    DesktopSettings.DefaultAdbPath),
                DeviceSerial = settings.DeviceSerial?.Trim() ?? string.Empty,
                AndroidStorageRoot = ValidAndroidRootOrDefault(
                    settings.AndroidStorageRoot,
                    DesktopSettings.DefaultAndroidStorageRoot),
                IgnoredPlaylistIds = ValidateIgnoredPlaylistIds(settings.IgnoredPlaylistIds),
                WindowWidth = settings.WindowWidth >= 960 && settings.WindowWidth <= 4096
                    ? settings.WindowWidth
                    : 0,
                WindowHeight = settings.WindowHeight >= 600 && settings.WindowHeight <= 2400
                    ? settings.WindowHeight
                    : 0,
                SplitterDistance = settings.SplitterDistance >= 240 && settings.SplitterDistance <= 800
                    ? settings.SplitterDistance
                    : 0,
                ShowFilePaths = settings.ShowFilePaths,
                AudioNamingTemplate = OptionalOrDefault(
                    settings.AudioNamingTemplate,
                    DesktopSettings.DefaultAudioNamingTemplate),
                MaxEmbeddedArtworkPixels = settings.MaxEmbeddedArtworkPixels.HasValue
                    ? (settings.MaxEmbeddedArtworkPixels.Value < 0 || settings.MaxEmbeddedArtworkPixels.Value > 4096
                        ? DesktopSettings.DefaultMaxEmbeddedArtworkPixels
                        : settings.MaxEmbeddedArtworkPixels.Value)
                    : DesktopSettings.DefaultMaxEmbeddedArtworkPixels,
                DeleteUnlistedPhoneAudio =
                    settings.DeleteUnlistedPhoneAudio ?? DesktopSettings.DefaultDeleteUnlistedPhoneAudio
            };
        }

        private static List<string> ValidateIgnoredPlaylistIds(IEnumerable<string>? ids)
        {
            var result = new List<string>();
            if (ids == null)
            {
                return result;
            }

            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (string? id in ids)
            {
                if (string.IsNullOrWhiteSpace(id))
                {
                    continue;
                }

                string trimmed = id!.Trim();
                if (seen.Add(trimmed))
                {
                    result.Add(trimmed);
                }
            }

            return result;
        }

        private static List<PlaylistAssociation> ValidateAssociations(
            IEnumerable<PlaylistAssociation>? associations)
        {
            var result = new List<PlaylistAssociation>();
            var playlistIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (associations == null)
            {
                return result;
            }

            foreach (PlaylistAssociation? association in associations)
            {
                if (association == null
                    || string.IsNullOrWhiteSpace(association.PlaylistId)
                    || !IsSafeBackingName(association.PhoneBackingName))
                {
                    continue;
                }

                string playlistId = association.PlaylistId.Trim();
                if (playlistIds.Add(playlistId))
                {
                    result.Add(new PlaylistAssociation(
                        playlistId,
                        association.PhoneBackingName.Trim(),
                        string.IsNullOrWhiteSpace(association.MusicBeePlaylistName)
                            ? playlistId
                            : association.MusicBeePlaylistName.Trim(),
                        string.IsNullOrWhiteSpace(association.MusicBeePlaylistId)
                            ? playlistId
                            : association.MusicBeePlaylistId.Trim(),
                        string.IsNullOrWhiteSpace(association.PhonePlaylistId)
                            ? association.PhoneBackingName.Trim()
                            : association.PhonePlaylistId.Trim(),
                        association.IsExplicitCorrection));
                }
            }

            return result;
        }

        private static string OptionalOrDefault(string? value, string defaultValue) =>
            string.IsNullOrWhiteSpace(value) ? defaultValue : value!.Trim();

        private static string ValidAndroidRootOrDefault(
            string? value,
            string defaultValue)
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                return defaultValue;
            }

            string normalized = value!.Trim().Replace('\\', '/').TrimEnd('/');
            if (normalized.Length == 0
                || normalized[0] != '/'
                || normalized.IndexOf('\r') >= 0
                || normalized.IndexOf('\n') >= 0
                || normalized.IndexOf('\0') >= 0
                || normalized.IndexOf("//", StringComparison.Ordinal) >= 0
                || normalized.IndexOf("/../", StringComparison.Ordinal) >= 0
                || normalized.EndsWith("/..", StringComparison.Ordinal))
            {
                return defaultValue;
            }

            string[] segments = normalized.Substring(1).Split('/');
            foreach (string segment in segments)
            {
                if (string.IsNullOrWhiteSpace(segment) || segment == "." || segment == "..")
                {
                    return defaultValue;
                }
            }

            return normalized;
        }

        private static string ValidFolderOrDefault(
            string? value,
            string defaultValue)
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                return defaultValue;
            }

            string folder = value!.Trim().Replace('\\', '/').Trim('/');
            if (folder.Length == 0
                || folder == "."
                || folder == ".."
                || folder.IndexOf(':') >= 0
                || folder.IndexOf('\r') >= 0
                || folder.IndexOf('\n') >= 0
                || folder.IndexOf('\0') >= 0
                || folder.IndexOf("//", StringComparison.Ordinal) >= 0
                || folder.StartsWith("./", StringComparison.Ordinal)
                || folder.EndsWith("/.", StringComparison.Ordinal)
                || folder.IndexOf("/./", StringComparison.Ordinal) >= 0
                || folder.StartsWith("../", StringComparison.Ordinal)
                || folder.EndsWith("/..", StringComparison.Ordinal)
                || folder.IndexOf("/../", StringComparison.Ordinal) >= 0
                || Path.IsPathRooted(folder))
            {
                return defaultValue;
            }

            string[] segments = folder.Split('/');
            foreach (string segment in segments)
            {
                if (string.IsNullOrWhiteSpace(segment) || segment == "." || segment == "..")
                {
                    return defaultValue;
                }
            }

            return folder;
        }

        private static bool IsSafeBackingName(string? value) =>
            PlaylistFileNameRules.IsValidBackingName(value?.Trim());
    }
}
