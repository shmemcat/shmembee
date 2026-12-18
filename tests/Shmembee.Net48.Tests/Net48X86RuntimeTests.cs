using System;
using System.IO;
using System.Text;
using System.Threading;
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
        private static readonly string[] VersionArgs = { "version" };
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

            var history = new SynchronizationHistoryStore(dbPath, exportsOnly: false);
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
            Assert.Equal(DesktopSettings.DefaultAdbPath, defaults.AdbPath);
            Assert.Equal("/storage/emulated/0", defaults.AndroidStorageRoot);
            settingsStore.Save(defaults);

            // Verify UTF-8 BOM tolerance on net48 DataContractJsonSerializer.
            File.WriteAllText(settingsPath, File.ReadAllText(settingsPath), Encoding.UTF8);
            Assert.Equal("MLE S24U", settingsStore.Load().DeviceName);

            var manualStore = new ManualTrackMatchStore(Path.Combine(root, "manual.json"));
            manualStore.Save("Music/日本語/Café.mp3", @"D:\Music\日本語\Café.flac");
            Assert.Equal(@"D:\Music\日本語\Café.flac", manualStore.Load()["Music/日本語/Café.mp3"]);

            Assert.Equal("MB_Shmembee", typeof(Plugin).Assembly.GetName().Name);
        }

        [Fact]
        public void ShmembeeFormConstructsAndLaysOutSplitContainerOnNet48X86()
        {
            Directory.CreateDirectory(root);
            Exception? threadError = null;
            var thread = new Thread(() =>
            {
                try
                {
                    var controller = new PlaylistSyncController(default, root);
                    controller.UpdateSettings(s => s.SplitterDistance = 360);
                    using (var form = new ShmembeeForm(controller, MusicBeeTheme.CreateDefault(), root))
                    {
                        form.CreateControl();
                        form.PerformLayout();
                        form.ApplySafeSplitterLayout();
                    }
                }
                catch (Exception ex)
                {
                    threadError = ex;
                }
            });
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            thread.Join();
            Assert.Null(threadError);
        }

        [Fact]
        public void AdbProcessRunnerWorksOnNet48X86()
        {
            var runner = new AdbProcessRunner();
            string adbPath = DesktopSettings.DefaultAdbPath;
            if (File.Exists(adbPath))
            {
                AdbProcessResult result = runner.Run(
                    adbPath,
                    VersionArgs,
                    TimeSpan.FromSeconds(10),
                    CancellationToken.None);
                Assert.Equal(0, result.ExitCode);
                string versionOutput = Encoding.UTF8.GetString(result.StandardOutput);
                Assert.Contains("Android Debug Bridge", versionOutput, StringComparison.Ordinal);
            }
            else
            {
                var transport = new AdbPhoneTransport("adb", "gmmp/playlists", "Music");
                Assert.Equal("/storage/emulated/0/gmmp/playlists", transport.RemotePlaylistDirectory);
                Assert.Equal("/storage/emulated/0/Music", transport.RemoteMediaDirectory);
            }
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
