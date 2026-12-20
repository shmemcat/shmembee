using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading;
using Microsoft.Data.Sqlite;
using MusicBeePlugin;
using Shmembee.Application.Synchronization;
using Shmembee.Core.Playlists;
using Shmembee.Core.Reconciliation;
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
        private static readonly string[] CmdEchoArgs = { "/c", "echo", "SHMEMBEE_NET48_OK" };
        private static readonly string[] SingleRowId = { "row-1" };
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
        public void ShmembeeFormTrackOrderRadiosStagingAndDuplicatesWorkOnNet48X86()
        {
            Directory.CreateDirectory(root);
            Exception? threadError = null;
            var thread = new Thread(() =>
            {
                try
                {
                    var controller = new PlaylistSyncController(default, root);
                    var trackA = new TrackIdentity("track-a");
                    var trackB = new TrackIdentity("track-b");
                    var trackC = new TrackIdentity("track-c");
                    PlaylistDiff diff = PlaylistDiffEngine.Compare(
                        new[]
                        {
                            new PlaylistSideEntry(trackA, @"D:\Music\A.mp3", @"D:\Music\A.mp3", "Music/A.mp3", PhonePathProof.Proven),
                            new PlaylistSideEntry(trackB, @"D:\Music\B.mp3", @"D:\Music\B.mp3", "Music/B.mp3", PhonePathProof.Proven),
                            new PlaylistSideEntry(trackA, @"D:\Music\A.mp3", @"D:\Music\A.mp3", "Music/A.mp3", PhonePathProof.Proven)
                        },
                        new[]
                        {
                            new PlaylistSideEntry(trackA, "Music/A.mp3", @"D:\Music\A.mp3", "Music/A.mp3", PhonePathProof.Proven),
                            new PlaylistSideEntry(trackC, "Music/C.mp3", @"D:\Music\C.mp3", "Music/C.mp3", PhonePathProof.Proven),
                            new PlaylistSideEntry(trackA, "Music/A.mp3", @"D:\Music\A.mp3", "Music/A.mp3", PhonePathProof.Proven)
                        });
                    var pairContext = new PlaylistPairContext("mb:Road|phone:Road.m3u", "Road", "Road.m3u", "Road.m3u");
                    var row = new HarnessPlaylistRow(
                        pairContext.PairId,
                        "Road & Trip",
                        "Road & Trip",
                        "Road & Trip",
                        "mb-chk",
                        "ph-chk",
                        "TRACKS DIFFER",
                        HarnessPlaylistVisualState.Changed,
                        diff,
                        pairContext,
                        "Road",
                        "Road.m3u");

                    using (var form = new ShmembeeForm(controller, MusicBeeTheme.CreateDefault(), root))
                    {
                        form.CreateControl();
                        form.LoadRowsForTesting(new[] { row });

                        // BH-01: Opening Track Order tab must NOT silently auto-stage unreviewed playlists.
                        form.SwitchToOrderTabForTesting();
                        Assert.Equal(0, form.StagedCountForTesting);
                        Assert.True(form.OrderMbRadioCheckedForTesting);
                        Assert.False(form.OrderPhoneRadioCheckedForTesting);

                        // BH-01: Radio buttons in separate cards must stay mutually exclusive and toggle back.
                        form.ClickOrderSideForTesting(PlaylistSide.Phone);
                        Assert.False(form.OrderMbRadioCheckedForTesting);
                        Assert.True(form.OrderPhoneRadioCheckedForTesting);
                        Assert.Equal(1, form.StagedCountForTesting);

                        form.ClickOrderSideForTesting(PlaylistSide.MusicBee);
                        Assert.True(form.OrderMbRadioCheckedForTesting);
                        Assert.False(form.OrderPhoneRadioCheckedForTesting);

                        // BH-02: Staging TakeMusicBee displays MusicBee-only choices and StageCustomDraft preserves them.
                        form.StageActionForTesting(PlaylistLandingAction.TakeMusicBee);

                        // BH-16: Duplicate track A at #1 and #3 stays unmoved; only newly kept track B (#2) is shown in moved-only Order preview.
                        Assert.Equal(1, form.OrderGridRowCountForTesting);

                        form.SwitchToTracksTabForTesting();
                        IReadOnlyList<(string Key, bool IsKept)> choices = form.VisibleTrackChoicesForTesting;
                        Assert.Contains(choices, item => item.Key.Contains("track-b") && item.IsKept);
                        Assert.Contains(choices, item => item.Key.Contains("track-c") && !item.IsKept);

                        form.StageCustomDraftForTesting();
                        PlaylistReviewDraft? customDraft = form.FindDraftForTesting(row.RowId);
                        Assert.NotNull(customDraft);
                        Assert.Equal(PlaylistLandingAction.Custom, customDraft!.Action);
                        Assert.Contains(form.VisibleTrackChoicesForTesting, item => item.Key.Contains("track-c") && !item.IsKept);
                    }

                    // BH-03: SyncResultsDialog handles mixed success + rollback-error cancelled result.
                    var mixedResult = new HarnessBatchApplyResult(
                        succeededCount: 1,
                        failedCount: 1,
                        summary: "Rollback error: Phone restore failed.",
                        succeededRowIds: SingleRowId,
                        wasCancelled: true,
                        rolledBackCount: 0,
                        notStartedCount: 1,
                        items: new[]
                        {
                            new HarnessPlaylistApplyItem("One", "SYNCED TO PHONE", true, false, TimeSpan.FromSeconds(1), "OK"),
                            new HarnessPlaylistApplyItem("Two", "ROLLBACK ERROR", false, true, TimeSpan.FromSeconds(1), "Rollback error: Phone restore failed.")
                        });
                    using (var theme = MusicBeeTheme.CreateDefault())
                    using (var dialog = new SyncResultsDialog(theme, mixedResult))
                    {
                        dialog.CreateControl();
                        Assert.NotEmpty(dialog.Controls.Find("AlertPanel", true));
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
            AdbProcessResult cmdResult = runner.Run(
                "cmd.exe",
                CmdEchoArgs,
                TimeSpan.FromSeconds(10),
                CancellationToken.None);
            Assert.Equal(0, cmdResult.ExitCode);
            Assert.Contains("SHMEMBEE_NET48_OK", Encoding.UTF8.GetString(cmdResult.StandardOutput), StringComparison.Ordinal);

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
