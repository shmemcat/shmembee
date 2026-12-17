using System;
using System.IO;
using Microsoft.Data.Sqlite;
using MusicBeePlugin;
using Shmembee.Application.Synchronization;
using Shmembee.Infrastructure.Persistence;
using Shmembee.Infrastructure.Settings;
using Shmembee.Windows;
using Xunit;

namespace Shmembee.Net48.Tests
{
    public sealed class Net48X86RuntimeTests : IDisposable
    {
        private static readonly string[] MusicTracks = { @"D:\Music\Track.mp3" };
        private static readonly string[] PhoneTracks = { "Music/Track.mp3" };
        private readonly string root = Path.Combine(
            Path.GetTempPath(),
            "shmembee-net48-" + Guid.NewGuid().ToString("N"));

        [Fact]
        public void RunsAs32BitNetFramework48AndLoadsNativeX86Sqlite()
        {
            Assert.False(Environment.Is64BitProcess);

            string dbPath = Path.Combine(root, "state.db");
            var migrator = new DatabaseMigrator(dbPath);
            Assert.Equal(DatabaseMigrator.LatestSchemaVersion, migrator.ApplyPending());

            var history = new SynchronizationHistoryStore(dbPath, exportsOnly: true);
            var music = new PlaylistState(
                true,
                PlaylistChecksum.Compute(MusicTracks),
                MusicTracks);
            var phone = new PlaylistState(
                true,
                PlaylistChecksum.Compute(PhoneTracks),
                PhoneTracks);
            var plan = new SynchronizationPlan(
                Guid.NewGuid(),
                "pair-net48",
                "Road",
                @"D:\Playlists\Road.m3u",
                "Road.m3u",
                true,
                music.Checksum,
                phone.Checksum,
                new[] { new SynchronizationTrack(@"D:\Music\Track.mp3", @"D:\Music\Track.mp3", "Music/Track.mp3") });

            history.Started(plan);
            history.Completed(plan, music, phone);
            Assert.True(history.ConfirmExport(@"D:\Playlists\Road.m3u", "Road.m3u", "pair-net48", music, phone));
            Assert.NotNull(new AcceptedBaselineStore(dbPath).Load("pair-net48"));
        }

        [Fact]
        public void JsonStoresAndPluginTypeWorkOnNet48WithBomAndPersonalDefaults()
        {
            Directory.CreateDirectory(root);
            string settingsPath = Path.Combine(root, "settings.json");
            var settingsStore = new DesktopSettingsStore(settingsPath);
            DesktopSettings defaults = settingsStore.Load();
            Assert.Equal("MLE S24U", defaults.DeviceName);
            Assert.Equal(@"D:\My Documents\Shmembee", defaults.PostSyncBackupPath);
            settingsStore.Save(defaults);

            // Verify UTF-8 BOM tolerance on net48 DataContractJsonSerializer.
            File.WriteAllText(settingsPath, File.ReadAllText(settingsPath), System.Text.Encoding.UTF8);
            Assert.Equal("MLE S24U", settingsStore.Load().DeviceName);

            var manualStore = new ManualTrackMatchStore(Path.Combine(root, "manual.json"));
            manualStore.Save("Music/日本語/Café.mp3", @"D:\Music\日本語\Café.flac");
            Assert.Equal(@"D:\Music\日本語\Café.flac", manualStore.Load()["Music/日本語/Café.mp3"]);

            Assert.Equal("MB_Shmembee", typeof(Plugin).Assembly.GetName().Name);
        }

        [Fact]
        public void SidecarProcessRunnerRoundTripsUtf8OnNet48X86()
        {
            string sidecarExe = FindSidecarExecutable();
            Assert.True(
                File.Exists(sidecarExe),
                $"Expected built sidecar executable at '{sidecarExe}'.");

            const string unicodeDevice = "Café 日本語 — MissingNet48Device";
            var transport = new WpdSidecarPlaylistTransport(
                sidecarExe,
                unicodeDevice,
                "Internal storage",
                "gmmp/playlists",
                TimeSpan.FromSeconds(15),
                diagnosticsPath: Path.Combine(root, "diag"));

            IOException failure = Assert.Throws<IOException>(() => transport.Probe());
            Assert.Contains(unicodeDevice, failure.Message, StringComparison.Ordinal);
        }

        private static string FindSidecarExecutable()
        {
            string? current = AppDomain.CurrentDomain.BaseDirectory;
            while (!string.IsNullOrEmpty(current))
            {
                if (File.Exists(Path.Combine(current, "Shmembee.sln")))
                {
#if DEBUG
                    const string configuration = "Debug";
#else
                    const string configuration = "Release";
#endif
                    string configured = Path.Combine(
                        current,
                        "src",
                        "Shmembee.WpdSidecar",
                        "bin",
                        "x86",
                        configuration,
                        "net48",
                        "Shmembee.WpdSidecar.exe");
                    if (File.Exists(configured))
                    {
                        return configured;
                    }

                    return Path.Combine(
                        current,
                        "src",
                        "Shmembee.WpdSidecar",
                        "bin",
                        "x86",
                        "Release",
                        "net48",
                        "Shmembee.WpdSidecar.exe");
                }

                current = Directory.GetParent(current)?.FullName;
            }

            throw new InvalidOperationException("Could not locate Shmembee.sln above test output directory.");
        }

        public void Dispose()
        {
            SqliteConnection.ClearAllPools();
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }
}
