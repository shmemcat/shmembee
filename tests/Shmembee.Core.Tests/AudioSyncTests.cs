using System.Text;
using Shmembee.Application.AudioSync;
using Shmembee.Application.Ports;
using Shmembee.Core.AudioSync;
using Shmembee.Infrastructure.Persistence;
using Shmembee.Windows;

namespace Shmembee.Core.Tests;

public sealed class AudioSyncTests : IDisposable
{
    private readonly string tempDir = Path.Combine(
        Path.GetTempPath(),
        "shmembee-audio-sync-tests",
        Guid.NewGuid().ToString("N"));

    [Fact]
    public void NamingTemplateMatchesObservedMusicBeeSanitizationRules()
    {
        // Folder strips trailing '.', filename keeps trailing '.' on <Artist>
        var aly = new AudioTrackTemplateMetadata(
            "Aly & A.J.",
            "Aly & A.J.",
            "Into The Rush: Deluxe Edition [Disc 1]",
            "No One",
            discNumber: 1,
            trackNumber: 7,
            rawTrackNumber: "7/17",
            sourceFilePath: @"D:\Music\Aly & A.J\Into The Rush\07 - No One.mp3");
        Assert.Equal(
            "Music/Aly & A.J/Into The Rush  Deluxe Edition [Disc 1]/07 - Aly & A.J. - No One.mp3",
            MusicNamingTemplate.RenderRelativePath(MusicNamingTemplate.DefaultTemplate, aly));

        // Question mark in title becomes trailing space before .mp3 (not trimmed)
        var arcane = new AudioTrackTemplateMetadata(
            "Arcane",
            "Arcane",
            "Arcane League of Legends: Season 2 Original Score (Volume 2)",
            "Me, a Hero?",
            discNumber: null,
            trackNumber: 4,
            rawTrackNumber: "4/44",
            sourceFilePath: @"D:\Music\Arcane\04.mp3");
        Assert.Equal(
            "Music/Arcane/Arcane League of Legends  Season 2 Original Score (Volume 2)/04 - Arcane - Me, a Hero .mp3",
            MusicNamingTemplate.RenderRelativePath(MusicNamingTemplate.DefaultTemplate, arcane));

        // Colon in artist becomes space in filename, trimmed in folder
        var bo = new AudioTrackTemplateMetadata(
            "bo:",
            "bo:",
            "When It Rains It Pours",
            "When It Rains It Pours",
            discNumber: null,
            trackNumber: 1,
            rawTrackNumber: "1",
            sourceFilePath: @"D:\Music\bo\01.mp3");
        Assert.Equal(
            "Music/bo/When It Rains It Pours/01 - bo  - When It Rains It Pours.mp3",
            MusicNamingTemplate.RenderRelativePath(MusicNamingTemplate.DefaultTemplate, bo));

        // Leading zero track like 087/11 stays 087; 3-digit 144 stays 144; Unicode preserved
        var judas = new AudioTrackTemplateMetadata(
            "Judas Priest",
            null,
            "British Steel",
            "Living After Midnight",
            null,
            87,
            "087/11",
            @"D:\Music\Judas\087.mp3");
        Assert.Equal(
            "Music/Judas Priest/British Steel/087 - Judas Priest - Living After Midnight.mp3",
            MusicNamingTemplate.RenderRelativePath(MusicNamingTemplate.DefaultTemplate, judas));

        var unicode = new AudioTrackTemplateMetadata(
            "Sān-Z, HOYO-MiX",
            null,
            "极限委托",
            "我方斗志",
            null,
            144,
            "144",
            @"D:\Music\unicode.mp3");
        Assert.Equal(
            "Music/Sān-Z, HOYO-MiX/极限委托/144 - Sān-Z, HOYO-MiX - 我方斗志.mp3",
            MusicNamingTemplate.RenderRelativePath(MusicNamingTemplate.DefaultTemplate, unicode));

        // Empty track# renders leading "- <Artist> - <Title>"; empty title falls back to filename stem
        var emptyTrackAndTitle = new AudioTrackTemplateMetadata(
            "Vampire Weekend",
            null,
            "Contra",
            "",
            null,
            null,
            "",
            @"D:\Music\Vampire Weekend\Contra\White Sky.mp3");
        Assert.Equal(
            "Music/Vampire Weekend/Contra/- Vampire Weekend - White Sky.mp3",
            MusicNamingTemplate.RenderRelativePath(MusicNamingTemplate.DefaultTemplate, emptyTrackAndTitle));

        // M4A extension preserved
        var m4a = new AudioTrackTemplateMetadata(
            "Grimes",
            null,
            "Book 1 (Demos)",
            "100% Tragedy",
            null,
            1,
            "1",
            @"D:\Music\Grimes\01.m4a");
        Assert.Equal(
            "Music/Grimes/Book 1 (Demos)/01 - Grimes - 100% Tragedy.m4a",
            MusicNamingTemplate.RenderRelativePath(MusicNamingTemplate.DefaultTemplate, m4a));

        // Leading dots stripped from folders (".clouds", "...And Justice For All") while preserved in filename
        var leadingDotArtist = new AudioTrackTemplateMetadata(
            ".clouds",
            null,
            "autumn sun",
            "autumn sun",
            null,
            1,
            "1",
            @"D:\Music\clouds\autumn sun\01.mp3");
        Assert.Equal(
            "Music/clouds/autumn sun/01 - .clouds - autumn sun.mp3",
            MusicNamingTemplate.RenderRelativePath(MusicNamingTemplate.DefaultTemplate, leadingDotArtist));

        var leadingDotsAlbum = new AudioTrackTemplateMetadata(
            "Metallica",
            null,
            "...And Justice For All",
            "Eye Of The Beholder",
            null,
            654,
            "654",
            @"D:\Music\Metallica\And Justice For All\654.mp3");
        Assert.Equal(
            "Music/Metallica/And Justice For All/654 - Metallica - Eye Of The Beholder.mp3",
            MusicNamingTemplate.RenderRelativePath(MusicNamingTemplate.DefaultTemplate, leadingDotsAlbum));

        // Trailing NBSP (\u00A0) in folder name is preserved identically to MusicBee
        var trailingNbspAlbum = new AudioTrackTemplateMetadata(
            "Taku Iwasaki",
            null,
            "Gachiakuta (Original Series Soundtrack)\u00A0",
            "Outlaws Get No Entry",
            null,
            22,
            "22",
            @"D:\Music\Taku\22.mp3");
        Assert.Equal(
            "Music/Taku Iwasaki/Gachiakuta (Original Series Soundtrack)\u00A0/22 - Taku Iwasaki - Outlaws Get No Entry.mp3",
            MusicNamingTemplate.RenderRelativePath(MusicNamingTemplate.DefaultTemplate, trailingNbspAlbum));

        // Multi-slash non-standard Track# ("5/11/11") replaces slashes with spaces instead of truncating to "05"
        var multiSlashTrack = new AudioTrackTemplateMetadata(
            "まいなーまいなー",
            null,
            "JAZZBAR SCARLET",
            "'purple', Melancholy-like",
            null,
            5,
            "5/11/11",
            @"D:\Music\jazz\5.mp3");
        Assert.Equal(
            "Music/まいなーまいなー/JAZZBAR SCARLET/5 11 11 - まいなーまいなー - 'purple', Melancholy-like.mp3",
            MusicNamingTemplate.RenderRelativePath(MusicNamingTemplate.DefaultTemplate, multiSlashTrack));
    }

    [Fact]
    public void AssignUniqueRelativePathsDisambiguatesCaseInsensitiveCollisions()
    {
        var tracks = new[]
        {
            new AudioSourceTrack(@"D:\Music\A.mp3", "Artist", null, "Album", "Song", null, 1, "1", 1000, 100),
            new AudioSourceTrack(@"D:\Music\B.mp3", "artist", null, "album", "song", null, 1, "1", 1000, 100)
        };

        IReadOnlyDictionary<string, string> assigned = MusicNamingTemplate.AssignUniqueRelativePaths(
            MusicNamingTemplate.DefaultTemplate,
            tracks);

        Assert.Equal("Music/Artist/Album/01 - Artist - Song.mp3", assigned[@"D:\Music\A.mp3"]);
        Assert.Equal("Music/artist/album/01 - artist - song (2).mp3", assigned[@"D:\Music\B.mp3"]);
    }

    [Fact]
    public void Mp3ArtworkPatcherPassesThroughSmallCoversAndResizesOversizedCoversWithAlbumCache()
    {
        byte[] audioPayload = { 0xFF, 0xFB, 0x90, 0x00, 0x11, 0x22, 0x33, 0x44, 0x55 };
        byte[] smallPng = BuildFakePngHeader(600, 600, extraPayloadBytes: 64);
        byte[] bigPng = BuildFakePngHeader(1400, 1400, extraPayloadBytes: 512);
        byte[] fakeSmallJpeg = BuildFakeJpeg(600, 600);

        byte[] smallMp3 = BuildSyntheticId3v23Mp3("Title A", "Rock; Indie", smallPng, audioPayload);
        byte[] bigMp3Track1 = BuildSyntheticId3v23Mp3("Track 1", "Rock; Electronic", bigPng, audioPayload);
        byte[] bigMp3Track2 = BuildSyntheticId3v23Mp3("Track 2", "Rock; Electronic", bigPng, audioPayload);

        int resizeCalls = 0;
        var resizer = new DelegateResizer((src, maxPx) =>
        {
            resizeCalls++;
            return fakeSmallJpeg;
        });
        var cache = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        var cacheLock = new object();

        // <= 600px must pass through with 0 resizer calls
        using (var ms = new MemoryStream(smallMp3))
        {
            Mp3ArtworkStreamPlan plan = Mp3ArtworkPatcher.PrepareStreamPlan(
                ms,
                smallMp3.Length,
                isMp3: true,
                maxDimensionPx: 600,
                resizer,
                cache,
                cacheLock);
            Assert.Equal(ArtworkStreamMode.PassThrough, plan.Mode);
            Assert.Null(plan.PatchedHeaderBytes);
            Assert.Equal(smallMp3.Length, plan.OutputByteLength);
            Assert.Equal(0, resizeCalls);
        }

        // > 600px track 1 resizes once and preserves non-APIC frames + audio bytes verbatim
        using (var ms = new MemoryStream(bigMp3Track1))
        {
            Mp3ArtworkStreamPlan plan = Mp3ArtworkPatcher.PrepareStreamPlan(
                ms,
                bigMp3Track1.Length,
                isMp3: true,
                maxDimensionPx: 600,
                resizer,
                cache,
                cacheLock);
            Assert.Equal(ArtworkStreamMode.ResizedEmbedded, plan.Mode);
            Assert.False(plan.UsedCoverCache);
            Assert.Equal(1, resizeCalls);
            Assert.NotNull(plan.PatchedHeaderBytes);
            Assert.Equal(plan.PatchedHeaderBytes!.Length + audioPayload.Length, plan.OutputByteLength);
            Assert.Equal(bigMp3Track1.Length - audioPayload.Length, plan.SourceAudioOffset);

            // Verify TCON multi-genre and TIT2 survived verbatim in patched tag
            string headerAscii = Encoding.ASCII.GetString(plan.PatchedHeaderBytes);
            Assert.Contains("Rock; Electronic", headerAscii, StringComparison.Ordinal);
            Assert.Contains("Track 1", headerAscii, StringComparison.Ordinal);
            Assert.Contains("image/jpeg", headerAscii, StringComparison.Ordinal);
        }

        // > 600px track 2 with same album cover hits cache (still only 1 resizer call!)
        using (var ms = new MemoryStream(bigMp3Track2))
        {
            Mp3ArtworkStreamPlan plan = Mp3ArtworkPatcher.PrepareStreamPlan(
                ms,
                bigMp3Track2.Length,
                isMp3: true,
                maxDimensionPx: 600,
                resizer,
                cache,
                cacheLock);
            Assert.Equal(ArtworkStreamMode.ResizedEmbedded, plan.Mode);
            Assert.True(plan.UsedCoverCache);
            Assert.Equal(1, resizeCalls);
        }
    }

    [Fact]
    public void AudioSyncPlannerAdoptsBaselineDetectsMovesUpdatesAndIgnoresThumbnails()
    {
        long t100 = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero).UtcTicks;
        long t200 = new DateTimeOffset(2026, 2, 1, 0, 0, 0, TimeSpan.Zero).UtcTicks;
        long epoch100 = new DateTimeOffset(t100, TimeSpan.Zero).ToUnixTimeSeconds();
        long epoch150 = new DateTimeOffset(2026, 1, 15, 0, 0, 0, TimeSpan.Zero).ToUnixTimeSeconds();

        var pcTracks = new[]
        {
            // Existing on phone with smaller size (600px resized) and no manifest -> adopt baseline!
            new AudioSourceTrack(@"D:\Music\Adopt.mp3", "A", null, "Alb", "Adopt", null, 1, "1", 9_500_000, t100),
            // Existing on phone with case-only diff and newer PC timestamp -> Updated!
            new AudioSourceTrack(@"D:\Music\Newer.mp3", "B", null, "Alb", "Newer", null, 2, "2", 8_000_000, t200),
            // Renamed in manifest (PC unchanged, old phone path exists) -> zero-copy Moved!
            new AudioSourceTrack(@"D:\Music\Moved.mp3", "C", null, "Renamed Album", "Moved", null, 3, "3", 7_000_000, t100),
            // Brand new track -> Added!
            new AudioSourceTrack(@"D:\Music\BrandNew.mp3", "D", null, "Alb", "BrandNew", null, 4, "4", 6_000_000, t200)
        };

        var phoneFiles = new[]
        {
            new PhoneAudioRecord("Music/A/Alb/01 - A - Adopt.mp3", 8_100_000, epoch150),
            new PhoneAudioRecord("Music/b/alb/02 - b - newer.mp3", 7_900_000, epoch150),
            new PhoneAudioRecord("Music/C/Old Album/03 - C - Moved.mp3", 6_500_000, epoch100),
            new PhoneAudioRecord("Music/Orphan/Alb/01 - Orphan - Gone.mp3", 5_000_000, epoch100),
            new PhoneAudioRecord("Music/.thumbnails/10001.mp3", 1024, epoch100) // must be ignored!
        };

        var manifest = new[]
        {
            new AudioSyncManifestEntry(
                @"D:\Music\Moved.mp3",
                "Music/C/Old Album/03 - C - Moved.mp3",
                7_000_000,
                t100,
                6_500_000,
                epoch100,
                600,
                DateTimeOffset.UtcNow)
        };

        AudioSyncPlan plan = AudioSyncPlanner.Plan(
            pcTracks,
            phoneFiles,
            manifest,
            new AudioSyncPlanOptions(deleteUnlistedPhoneFiles: true));

        Assert.Equal(1, plan.UnchangedCount);
        Assert.Single(plan.AdoptableBaselineEntries);
        Assert.Equal(@"D:\Music\Adopt.mp3", plan.AdoptableBaselineEntries[0].PcPath);
        Assert.Equal(1, plan.CaseOnlyMatchedCount);
        Assert.Equal(1, plan.AddedCount);
        Assert.Equal(1, plan.UpdatedCount);
        Assert.Equal(1, plan.MovedCount);
        Assert.Equal(1, plan.RemovedCount);

        AudioSyncItem moved = Assert.Single(plan.Items, i => i.Action == AudioSyncActionKind.Moved);
        Assert.Equal("Music/C/Old Album/03 - C - Moved.mp3", moved.PreviousPhonePath);
        Assert.Equal("Music/C/Renamed Album/03 - C - Moved.mp3", moved.TargetPhonePath);
        Assert.Equal(0, moved.EstimatedBytes);

        AudioSyncItem removed = Assert.Single(plan.Items, i => i.Action == AudioSyncActionKind.Removed);
        Assert.Equal("Music/Orphan/Alb/01 - Orphan - Gone.mp3", removed.TargetPhonePath);
    }

    [Fact]
    public void AudioSyncPlannerReuploadsUnindexedOrZeroBytePhoneFilesInsteadOfAdopting()
    {
        long t100 = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero).UtcTicks;
        long epoch100 = new DateTimeOffset(t100, TimeSpan.Zero).ToUnixTimeSeconds();
        long epoch200 = new DateTimeOffset(2026, 2, 1, 0, 0, 0, TimeSpan.Zero).ToUnixTimeSeconds();

        var pcTracks = new[]
        {
            new AudioSourceTrack(@"D:\Music\Healthy.mp3", "A", null, "Alb", "Healthy", null, 1, "1", 8_000_000, t100),
            new AudioSourceTrack(@"D:\Music\TruncatedNoManifest.mp3", "B", null, "Alb", "TruncatedNoManifest", null, 2, "2", 12_200_000, t100),
            new AudioSourceTrack(@"D:\Music\TruncatedWithManifest.mp3", "C", null, "Alb", "TruncatedWithManifest", null, 3, "3", 5_800_000, t100),
            new AudioSourceTrack(@"D:\Music\TruncatedMoved.mp3", "D", null, "New Alb", "TruncatedMoved", null, 4, "4", 9_100_000, t100),
            new AudioSourceTrack(@"D:\Music\ZeroBytes.mp3", "E", null, "Alb", "ZeroBytes", null, 5, "5", 4_000_000, t100)
        };

        var phoneFiles = new[]
        {
            new PhoneAudioRecord("Music/A/Alb/01 - A - Healthy.mp3", 7_500_000, epoch200),
            new PhoneAudioRecord("Music/B/Alb/02 - B - TruncatedNoManifest.mp3", null, epoch200),
            new PhoneAudioRecord("Music/C/Alb/03 - C - TruncatedWithManifest.mp3", null, epoch200),
            new PhoneAudioRecord("Music/D/Old Alb/04 - D - TruncatedMoved.mp3", null, epoch200),
            new PhoneAudioRecord("Music/E/Alb/05 - E - ZeroBytes.mp3", 0, epoch200)
        };

        var manifest = new[]
        {
            new AudioSyncManifestEntry(
                @"D:\Music\TruncatedWithManifest.mp3",
                "Music/C/Alb/03 - C - TruncatedWithManifest.mp3",
                5_800_000,
                t100,
                5_800_000,
                epoch200,
                600,
                DateTimeOffset.UtcNow),
            new AudioSyncManifestEntry(
                @"D:\Music\TruncatedMoved.mp3",
                "Music/D/Old Alb/04 - D - TruncatedMoved.mp3",
                9_100_000,
                t100,
                9_100_000,
                epoch200,
                600,
                DateTimeOffset.UtcNow)
        };

        AudioSyncPlan plan = AudioSyncPlanner.Plan(
            pcTracks,
            phoneFiles,
            manifest,
            new AudioSyncPlanOptions(deleteUnlistedPhoneFiles: true));

        Assert.Equal(1, plan.UnchangedCount);
        AudioSyncManifestEntry adopted = Assert.Single(plan.AdoptableBaselineEntries);
        Assert.Equal(@"D:\Music\Healthy.mp3", adopted.PcPath);
        Assert.Equal(4, plan.UpdatedCount);
        Assert.Equal(0, plan.MovedCount);
        Assert.All(
            plan.Items,
            item =>
            {
                Assert.Equal(AudioSyncActionKind.Updated, item.Action);
                Assert.True(item.DefaultIncluded);
                Assert.Contains("MediaStore", item.Reason, StringComparison.Ordinal);
            });
    }

    [Fact]
    public void AudioSyncPlannerAllowsFilesystemFallbackWhenNoPhoneFilesHaveSizes()
    {
        long t100 = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero).UtcTicks;
        var pcTracks = new[]
        {
            new AudioSourceTrack(@"D:\Music\A.mp3", "A", null, "Alb", "Song A", null, 1, "1", 8_000_000, t100),
            new AudioSourceTrack(@"D:\Music\B.mp3", "B", null, "Alb", "Song B", null, 2, "2", 9_000_000, t100)
        };

        // Filesystem fallback provides paths with SizeBytes == null for every file
        var phoneFiles = new[]
        {
            new PhoneAudioRecord("Music/A/Alb/01 - A - Song A.mp3", null, null),
            new PhoneAudioRecord("Music/B/Alb/02 - B - Song B.mp3", null, null)
        };

        AudioSyncPlan plan = AudioSyncPlanner.Plan(
            pcTracks,
            phoneFiles,
            Array.Empty<AudioSyncManifestEntry>(),
            new AudioSyncPlanOptions(deleteUnlistedPhoneFiles: true));

        Assert.Equal(2, plan.UnchangedCount);
        Assert.Equal(2, plan.AdoptableBaselineEntries.Count);
        Assert.Empty(plan.Items);
    }

    [Fact]
    public void AudioSyncManifestStorePersistsAndUpdatesRowsInSqlite()
    {
        Directory.CreateDirectory(tempDir);
        string dbPath = Path.Combine(tempDir, "audio-manifest.db");
        var store = new AudioSyncManifestStore(dbPath);
        DateTimeOffset now = DateTimeOffset.UtcNow;

        store.UpsertBatch(new[]
        {
            new AudioSyncManifestEntry(@"D:\Music\1.mp3", "Music/A/B/01 - A - 1.mp3", 5000, 100, 4200, 1700000000, 600, now),
            new AudioSyncManifestEntry(@"D:\Music\2.mp3", "Music/A/B/02 - A - 2.mp3", 6000, 200, 5100, 1700000001, 600, now)
        });

        IReadOnlyList<AudioSyncManifestEntry> loaded = store.LoadAll();
        Assert.Equal(2, loaded.Count);

        store.UpsertBatch(new[]
        {
            new AudioSyncManifestEntry(@"D:\Music\1.mp3", "Music/A/NewB/01 - A - 1.mp3", 5000, 100, 4200, 1700000000, 600, now)
        });
        AudioSyncManifestEntry updated = Assert.Single(store.LoadAll(), e => e.PcPath == @"D:\Music\1.mp3");
        Assert.Equal("Music/A/NewB/01 - A - 1.mp3", updated.PhoneRelativePath);

        store.RemoveByPhonePaths(new[] { "music/a/b/02 - a - 2.mp3" });
        Assert.Single(store.LoadAll());
    }

    [Fact]
    public void AdbPhoneTransportWritesValidPaxTarMovesDeletesAndRejectsPathTraversal()
    {
        var runner = new FakeStdinAdbRunner();
        var transport = new AdbPhoneTransport(
            "adb",
            "gmmp/playlists",
            mediaFolder: "Music",
            deviceSerial: "SER123",
            processRunner: runner);

        string longUnicodePath = "Music/Sān-Z, HOYO-MiX/极限委托/"
            + new string('a', 95) + " - 我方斗志.mp3";
        byte[] content = Encoding.UTF8.GetBytes("synthetic-mp3-bytes-1234567890");
        long reportedProgress = 0;

        transport.PushAudioTarBatch(
            new[]
            {
                new AudioTarPushEntry(
                    longUnicodePath,
                    content.Length,
                    1785723970,
                    s => s.Write(content, 0, content.Length))
            },
            new SyncProgress<long>(v => reportedProgress = v));

        Assert.Equal(content.Length, reportedProgress);
        Assert.NotNull(runner.LastPushedTarBytes);
        Assert.Equal(0, runner.LastPushedTarBytes!.Length % 512);
        // PAX extended header should contain the full UTF-8 path record
        string tarAscii = Encoding.UTF8.GetString(runner.LastPushedTarBytes);
        Assert.Contains("path=" + longUnicodePath + "\n", tarAscii, StringComparison.Ordinal);

        // Moves, deletes, and MediaStore scan notifications
        Assert.Contains(runner.Commands, c => c.Contains("push ", StringComparison.Ordinal) && c.Contains("/data/local/tmp/shmembee-audio-", StringComparison.Ordinal));
        Assert.Contains(runner.Commands, c => c.Contains("tar -xomf '/data/local/tmp/shmembee-audio-", StringComparison.Ordinal));
        transport.MoveAudioFiles(new[]
        {
            new AudioFileMove("Music/Old/01.mp3", "Music/New/01.mp3")
        });
        Assert.Contains(runner.Commands, c => c.Contains("mv -f --", StringComparison.Ordinal));
        Assert.Contains(runner.Commands, c => c.Contains("rmdir -- '/storage/emulated/0/Music/Old'", StringComparison.Ordinal));

        transport.DeleteAudioFiles(new[] { "Music/Old/02.mp3" }, pruneEmptyDirectories: true);
        Assert.Contains(runner.Commands, c => c.Contains("rm -f --", StringComparison.Ordinal));
        Assert.Contains(runner.Commands, c => c.Contains("rmdir --", StringComparison.Ordinal));

        transport.NotifyMediaStoreAudioPaths(new[] { "Music/New/01.mp3" });
        Assert.Contains(runner.Commands, c => c.Contains("scan_file", StringComparison.Ordinal));

        // Security: reject path traversal and paths outside Music/
        Assert.Throws<InvalidOperationException>(() =>
            transport.DeleteAudioFiles(new[] { "Music/../DCIM/photo.jpg" }, pruneEmptyDirectories: false));
        Assert.Throws<InvalidOperationException>(() =>
            transport.DeleteAudioFiles(new[] { "gmmp/playlists/Fav.m3u" }, pruneEmptyDirectories: false));
    }

    [Fact]
    public void AdbPhoneTransportRetriesTransientDaemonConnectErrorDuringTarExtract()
    {
        int extractAttempts = 0;
        var runner = new FakeStdinAdbRunner
        {
            OnRunOverride = args =>
            {
                string joined = string.Join(" ", args);
                if (joined.Contains("tar -xomf", StringComparison.Ordinal))
                {
                    extractAttempts++;
                    if (extractAttempts == 1)
                    {
                        return new AdbProcessResult(
                            1,
                            Array.Empty<byte>(),
                            "* daemon not running; starting now at tcp:5037\ncould not read ok from ADB Server\n* failed to start daemon\nadb.exe: cannot connect to daemon\n");
                    }
                }

                return null;
            }
        };

        var transport = new AdbPhoneTransport(
            "adb.exe",
            "gmmp/playlists",
            mediaFolder: "Music",
            deviceSerial: "SER123",
            processRunner: runner);

        byte[] content = Encoding.UTF8.GetBytes("synthetic-mp3-bytes");
        transport.PushAudioTarBatch(new[]
        {
            new AudioTarPushEntry(
                "Music/DBSK/DBSK/11 - DBSK - Last Angel.mp3",
                content.Length,
                1785723970,
                s => s.Write(content, 0, content.Length))
        });

        Assert.Equal(2, extractAttempts);
    }

    [Fact]
    public void AdbPhoneTransportCoalescesLargeMediaStoreScansToDirectoriesOrMusicRoot()
    {
        var runner = new FakeStdinAdbRunner();
        var transport = new AdbPhoneTransport(
            "adb.exe",
            "gmmp/playlists",
            mediaFolder: "Music",
            deviceSerial: "SER123",
            processRunner: runner);

        // Cache device serial once so assertions check only the MediaStore scan commands.
        transport.ResolveDeviceSerial();

        // Medium batch: 12 tracks across 2 albums -> scans the 2 album directories in 1 ADB call
        var mediumBatch = Enumerable.Range(1, 12)
            .Select(i => i <= 6
                ? $"Music/ArtistA/Album1/{i:D2} - Track.mp3"
                : $"Music/ArtistB/Album2/{i:D2} - Track.mp3")
            .ToArray();
        runner.Commands.Clear();
        transport.NotifyMediaStoreAudioPaths(mediumBatch);
        string mediumCmd = Assert.Single(runner.Commands);
        Assert.Contains("'/storage/emulated/0/Music/ArtistA/Album1'", mediumCmd, StringComparison.Ordinal);
        Assert.Contains("'/storage/emulated/0/Music/ArtistB/Album2'", mediumCmd, StringComparison.Ordinal);

        // Large batch: 30 tracks across 15 albums -> 1 recursive scan_file on Music root
        var largeBatch = Enumerable.Range(1, 30)
            .Select(i => $"Music/Artist{i % 15}/Album{i % 15}/{i:D2} - Track.mp3")
            .ToArray();
        runner.Commands.Clear();
        transport.NotifyMediaStoreAudioPaths(largeBatch);
        string largeCmd = Assert.Single(runner.Commands);
        Assert.Contains("--arg '/storage/emulated/0/Music'", largeCmd, StringComparison.Ordinal);
        Assert.DoesNotContain("Album0", largeCmd, StringComparison.Ordinal);
    }

    [Fact]
    public void MediaStoreTrackRowParserHandlesBothDateModifiedAndLegacyRows()
    {
        string withModified =
            "Row: 0 duration=221466, _size=3597466, date_modified=1785717170, track=1015, artist=The 1975, album_artist=The 1975, album=The 1975, title=Pressure, _data=/storage/emulated/0/Music/The 1975/The 1975/15 - The 1975 - Pressure.mp3";
        Assert.True(AdbPhoneTransport.TryParseMediaStoreTrackRow(
            withModified,
            out string fullPath,
            out string? artist,
            out _,
            out _,
            out string? title,
            out int? dur,
            out int? disc,
            out int? track,
            out long? size,
            out long? modified));
        Assert.Equal("/storage/emulated/0/Music/The 1975/The 1975/15 - The 1975 - Pressure.mp3", fullPath);
        Assert.Equal("The 1975", artist);
        Assert.Equal("Pressure", title);
        Assert.Equal(221, dur);
        Assert.Equal(1, disc);
        Assert.Equal(15, track);
        Assert.Equal(3597466L, size);
        Assert.Equal(1785717170L, modified);

        string legacyRow =
            "Row: 0 duration=180000, _size=2000000, track=5, artist=Artist, album_artist=NULL, album=Album, title=Title, _data=/storage/emulated/0/Music/A.mp3";
        Assert.True(AdbPhoneTransport.TryParseMediaStoreTrackRow(
            legacyRow,
            out string legacyPath,
            out _,
            out _,
            out _,
            out _,
            out _,
            out _,
            out int? legacyTrack,
            out long? legacySize,
            out long? legacyModified));
        Assert.Equal("/storage/emulated/0/Music/A.mp3", legacyPath);
        Assert.Equal(5, legacyTrack);
        Assert.Equal(2000000L, legacySize);
        Assert.Null(legacyModified);
    }

    [Fact]
    public void AudioSyncCoordinatorExecutesEndToEndAndUpdatesManifest()
    {
        Directory.CreateDirectory(tempDir);
        string dbPath = Path.Combine(tempDir, "coord.db");
        var store = new AudioSyncManifestStore(dbPath);

        string mp3Path = Path.Combine(tempDir, "Song1.mp3");
        byte[] audio = { 0xFF, 0xFB, 0x90, 0x00, 0xAA, 0xBB, 0xCC };
        byte[] mp3Bytes = BuildSyntheticId3v23Mp3("Song 1", "Indie; Pop", BuildFakePngHeader(1200, 1200, 256), audio);
        File.WriteAllBytes(mp3Path, mp3Bytes);
        var fi = new FileInfo(mp3Path);

        var source = new AudioSourceTrack(mp3Path, "Artist", null, "Album", "Song 1", null, 1, "1", fi.Length, fi.LastWriteTimeUtc.Ticks);
        AudioSyncPlan plan = AudioSyncPlanner.Plan(
            new[] { source },
            Array.Empty<PhoneAudioRecord>(),
            store.LoadAll(),
            new AudioSyncPlanOptions());

        var fakeTransport = new RecordingAudioSyncTransport();
        var resizer = new DelegateResizer((_, _) => BuildFakeJpeg(600, 600));
        var coordinator = new AudioSyncCoordinator(fakeTransport, store, resizer);

        AudioSyncExecutionResult result = coordinator.Execute(plan, plan.Items);

        Assert.Equal(1, result.AddedCount);
        Assert.Equal(0, result.FailedCount);
        Assert.Equal(1, result.ResizedArtworkCount);
        Assert.Single(fakeTransport.PushedFiles);
        Assert.Single(fakeTransport.MediaScannedPaths);
        // Verify original PC file was NEVER modified
        Assert.Equal(mp3Bytes, File.ReadAllBytes(mp3Path));

        // Second plan with phone returning the pushed size -> 0 changes!
        long pushedLen = fakeTransport.PushedFiles["Music/Artist/Album/01 - Artist - Song 1.mp3"].Length;
        AudioSyncPlan secondPlan = AudioSyncPlanner.Plan(
            new[] { source },
            new[] { new PhoneAudioRecord("Music/Artist/Album/01 - Artist - Song 1.mp3", pushedLen, fi.LastWriteTimeUtc.Ticks) },
            store.LoadAll(),
            new AudioSyncPlanOptions());
        Assert.Empty(secondPlan.Items);
        Assert.Equal(1, secondPlan.UnchangedCount);
    }

    [Fact]
    public void AuditRegressionsId3v24FooterDotDotTemplateAndMissingSourceFile()
    {
        // 1. ID3v2.4 tag with footer flag (0x10) must pass through untouched rather than miscomputing audio offset.
        byte[] audio = { 0xFF, 0xFB, 0x90, 0x00 };
        byte[] bigPng = BuildFakePngHeader(1200, 1200, 128);
        byte[] v24WithFooter = BuildSyntheticId3v23Mp3("FooterTrack", "Rock", bigPng, audio);
        v24WithFooter[3] = 4; // ID3v2.4
        v24WithFooter[5] = 0x10; // Footer flag set
        int resizeCalls = 0;
        var resizer = new DelegateResizer((_, _) =>
        {
            resizeCalls++;
            return BuildFakeJpeg(600, 600);
        });
        using (var ms = new MemoryStream(v24WithFooter))
        {
            Mp3ArtworkStreamPlan plan = Mp3ArtworkPatcher.PrepareStreamPlan(
                ms,
                v24WithFooter.Length,
                isMp3: true,
                maxDimensionPx: 600,
                resizer);
            Assert.Equal(ArtworkStreamMode.PassThrough, plan.Mode);
            Assert.Equal(0, resizeCalls);
        }

        // 2. Malicious/accidental ".." in tag or literal template segment is neutralized.
        var meta = new AudioTrackTemplateMetadata("..", null, ".", "Song", null, 1, "1", @"D:\Music\Song.mp3");
        string rendered = MusicNamingTemplate.RenderRelativePath(@"Music\<Artist>\<Album>\<Track#> - <Title>", meta);
        Assert.Equal("Music/Unknown Artist/Unknown Album/01 - Song.mp3", rendered);
        string renderedLiteralDotDot = MusicNamingTemplate.RenderRelativePath(@"Music\..\<Artist>\<Track#> - <Title>", meta);
        Assert.Equal("Music/Unknown/Unknown Artist/01 - Song.mp3", renderedLiteralDotDot);

        // 3. Missing PC source file (size < 0) is flagged unchecked by default.
        var missingTrack = new AudioSourceTrack(@"D:\Music\Missing.mp3", "A", null, "B", "Missing", null, 1, "1", -1, 0);
        AudioSyncPlan missingPlan = AudioSyncPlanner.Plan(
            new[] { missingTrack },
            Array.Empty<PhoneAudioRecord>(),
            Array.Empty<AudioSyncManifestEntry>(),
            new AudioSyncPlanOptions());
        AudioSyncItem missingItem = Assert.Single(missingPlan.Items);
        Assert.False(missingItem.DefaultIncluded);
        Assert.Contains("missing", missingItem.Reason, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void AuditPass3CyclicSwapChainMovesAndOverwriteDeletedTrackAreSafe()
    {
        long t100 = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero).UtcTicks;
        long epoch100 = new DateTimeOffset(t100, TimeSpan.Zero).ToUnixTimeSeconds();

        // 1. Track A (was 01) and Track B (was 02) swap track numbers in MusicBee.
        var swappedTracks = new[]
        {
            new AudioSourceTrack(@"D:\Music\A.mp3", "Art", null, "Alb", "Song", null, 2, "2", 5000, t100),
            new AudioSourceTrack(@"D:\Music\B.mp3", "Art", null, "Alb", "Song", null, 1, "1", 5000, t100)
        };
        var phoneSwap = new[]
        {
            new PhoneAudioRecord("Music/Art/Alb/01 - Art - Song.mp3", 4000, epoch100),
            new PhoneAudioRecord("Music/Art/Alb/02 - Art - Song.mp3", 4000, epoch100)
        };
        var manifestSwap = new[]
        {
            new AudioSyncManifestEntry(@"D:\Music\A.mp3", "Music/Art/Alb/01 - Art - Song.mp3", 5000, t100, 4000, epoch100, 600, DateTimeOffset.UtcNow),
            new AudioSyncManifestEntry(@"D:\Music\B.mp3", "Music/Art/Alb/02 - Art - Song.mp3", 5000, t100, 4000, epoch100, 600, DateTimeOffset.UtcNow)
        };
        AudioSyncPlan swapPlan = AudioSyncPlanner.Plan(swappedTracks, phoneSwap, manifestSwap, new AudioSyncPlanOptions());
        Assert.Equal(2, swapPlan.MovedCount);
        Assert.Equal(0, swapPlan.RemovedCount);
        Assert.Equal(0, swapPlan.UnchangedCount);

        // 2. Track B deleted from PC while Track A is renamed to Track B's old phone path -> Move A -> 02, 0 Removals!
        var renamedOverDeleted = new[]
        {
            new AudioSourceTrack(@"D:\Music\A.mp3", "Art", null, "Alb", "Song", null, 2, "2", 5000, t100)
        };
        AudioSyncPlan overwritePlan = AudioSyncPlanner.Plan(
            renamedOverDeleted,
            phoneSwap,
            manifestSwap,
            new AudioSyncPlanOptions(deleteUnlistedPhoneFiles: true));
        AudioSyncItem moveItem = Assert.Single(overwritePlan.Items);
        Assert.Equal(AudioSyncActionKind.Moved, moveItem.Action);
        Assert.Equal("Music/Art/Alb/01 - Art - Song.mp3", moveItem.PreviousPhonePath);
        Assert.Equal("Music/Art/Alb/02 - Art - Song.mp3", moveItem.TargetPhonePath);

        // 3. Transport stages colliding sources (swap, chain, case-only) through .shmembee-mv-*.tmp before phase 2.
        var runner = new FakeStdinAdbRunner();
        var transport = new AdbPhoneTransport("adb", "gmmp/playlists", mediaFolder: "Music", deviceSerial: "SER123", processRunner: runner);
        transport.MoveAudioFiles(new[]
        {
            new AudioFileMove("Music/Alb/01.mp3", "Music/Alb/02.mp3"),
            new AudioFileMove("Music/Alb/02.mp3", "Music/Alb/03.mp3")
        });
        string moveCmd = Assert.Single(runner.Commands, c => c.Contains("mv -f --", StringComparison.Ordinal));
        int stageIdx = moveCmd.IndexOf(".shmembee-mv-", StringComparison.Ordinal);
        int move01To02Idx = moveCmd.IndexOf("'/storage/emulated/0/Music/Alb/01.mp3' '/storage/emulated/0/Music/Alb/02.mp3'", StringComparison.Ordinal);
        Assert.True(stageIdx > 0, "Expected 02.mp3 to be staged to a temporary file first.");
        Assert.True(stageIdx < move01To02Idx, "Expected phase-1 temp staging to execute before moving 01.mp3 -> 02.mp3.");

        // Case-only rename also stages through temp file.
        runner.Commands.Clear();
        transport.MoveAudioFiles(new[]
        {
            new AudioFileMove("Music/Alb/track.mp3", "Music/Alb/Track.mp3")
        });
        string caseCmd = Assert.Single(runner.Commands, c => c.Contains("mv -f --", StringComparison.Ordinal));
        Assert.Contains(".shmembee-mv-", caseCmd, StringComparison.Ordinal);
    }

    [Fact]
    public void AuditPass3PlannerFiltersBeforeCollisionsAndHandlesMissingFilesAndStaleManifest()
    {
        long t100 = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero).UtcTicks;
        long epoch100 = new DateTimeOffset(t100, TimeSpan.Zero).ToUnixTimeSeconds();

        // Unsupported .cue + duplicate .mp3 must NOT cause "(2)" collision or duplicate ItemId.
        var tracks = new[]
        {
            new AudioSourceTrack(@"D:\Music\01.cue", "Art", null, "Alb", "Song", null, 1, "1", 500, t100),
            new AudioSourceTrack(@"D:\Music\01.mp3", "Art", null, "Alb", "Song", null, 1, "1", 5000, t100),
            new AudioSourceTrack(@"d:\music\01.mp3", "Art", null, "Alb", "Song", null, 1, "1", 5000, t100)
        };
        AudioSyncPlan dedupPlan = AudioSyncPlanner.Plan(
            tracks,
            Array.Empty<PhoneAudioRecord>(),
            Array.Empty<AudioSyncManifestEntry>(),
            new AudioSyncPlanOptions());
        Assert.Equal(1, dedupPlan.TotalLibraryTracks);
        AudioSyncItem added = Assert.Single(dedupPlan.Items);
        Assert.Equal("Music/Art/Alb/01 - Art - Song.mp3", added.TargetPhonePath);

        // Missing PC file in Moved branch must NOT be default-included; in No-Manifest branch must NOT enter AdoptableBaseline.
        var missingMoved = new AudioSourceTrack(@"D:\Music\GoneMoved.mp3", "Art", null, "Alb2", "Song", null, 1, "1", -1, 0);
        var missingAtTarget = new AudioSourceTrack(@"D:\Music\GoneTarget.mp3", "Art", null, "Alb3", "Song", null, 2, "2", -1, 0);
        var staleManifestTrack = new AudioSourceTrack(@"D:\Music\Stale.mp3", "Art", null, "Alb4", "Song", null, 3, "3", 5000, t100);
        AudioSyncPlan edgePlan = AudioSyncPlanner.Plan(
            new[] { missingMoved, missingAtTarget, staleManifestTrack },
            new[]
            {
                new PhoneAudioRecord("Music/Art/OldAlb/01 - Art - Song.mp3", 4000, epoch100),
                new PhoneAudioRecord("Music/Art/Alb3/02 - Art - Song.mp3", 4000, epoch100),
                new PhoneAudioRecord("Music/Art/Alb4/03 - Art - Song.mp3", 4000, epoch100)
            },
            new[]
            {
                new AudioSyncManifestEntry(@"D:\Music\GoneMoved.mp3", "Music/Art/OldAlb/01 - Art - Song.mp3", 5000, t100, 4000, epoch100, 600, DateTimeOffset.UtcNow),
                new AudioSyncManifestEntry(@"D:\Music\Stale.mp3", "Music/Art/DeadOldPath/03 - Art - Song.mp3", 5000, t100, 4000, epoch100, 600, DateTimeOffset.UtcNow)
            },
            new AudioSyncPlanOptions());

        AudioSyncItem missingMovedItem = Assert.Single(edgePlan.Items, i => i.PcPath == @"D:\Music\GoneMoved.mp3");
        Assert.False(missingMovedItem.DefaultIncluded);
        Assert.Contains("missing", missingMovedItem.Reason, StringComparison.OrdinalIgnoreCase);

        // Missing-at-target must NOT poison adoptable baseline; staleManifestTrack SHOULD refresh manifest phone path.
        AudioSyncManifestEntry adopted = Assert.Single(edgePlan.AdoptableBaselineEntries);
        Assert.Equal(@"D:\Music\Stale.mp3", adopted.PcPath);
        Assert.Equal("Music/Art/Alb4/03 - Art - Song.mp3", adopted.PhoneRelativePath);
    }

    [Fact]
    public void AuditPass3PatcherHardeningAndCoordinatorCancelMidBatch()
    {
        byte[] audio = { 0xFF, 0xFB, 0x90, 0x00, 0x11, 0x22 };

        // 1. Multiple oversized APIC frames (front + back cover) are BOTH resized with cache reuse.
        byte[] bigPng = BuildFakePngHeader(1200, 1200, 128);
        using var multiBody = new MemoryStream();
        WriteTextFrameV23(multiBody, "TIT2", "MultiArt");
        WriteApicFrameV23(multiBody, "image/png", 3, bigPng);
        WriteApicFrameV23(multiBody, "image/png", 4, bigPng);
        byte[] multiBodyBytes = multiBody.ToArray();
        byte[] multiHeader = new byte[10];
        multiHeader[0] = (byte)'I';
        multiHeader[1] = (byte)'D';
        multiHeader[2] = (byte)'3';
        multiHeader[3] = 3;
        multiHeader[6] = (byte)((multiBodyBytes.Length >> 21) & 0x7F);
        multiHeader[7] = (byte)((multiBodyBytes.Length >> 14) & 0x7F);
        multiHeader[8] = (byte)((multiBodyBytes.Length >> 7) & 0x7F);
        multiHeader[9] = (byte)(multiBodyBytes.Length & 0x7F);
        byte[] multiMp3 = multiHeader.Concat(multiBodyBytes).Concat(audio).ToArray();

        int resizeCount = 0;
        var resizer = new DelegateResizer((_, _) =>
        {
            resizeCount++;
            return BuildFakeJpeg(600, 600);
        });
        var cache = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        using (var ms = new MemoryStream(multiMp3))
        {
            Mp3ArtworkStreamPlan plan = Mp3ArtworkPatcher.PrepareStreamPlan(ms, multiMp3.Length, true, 600, resizer, cache);
            Assert.Equal(ArtworkStreamMode.ResizedEmbedded, plan.Mode);
            Assert.Equal(1, resizeCount);
            Assert.True(plan.UsedCoverCache);
            Assert.False(plan.CanEmbedExternalArtwork);
            // Both APIC frames should now be JPEG (no PNG magic remaining in patched header)
            Assert.DoesNotContain("image/png", Encoding.ASCII.GetString(plan.PatchedHeaderBytes!), StringComparison.Ordinal);
        }

        // 2. Malformed ID3v2.4 non-syncsafe frame size (high bit 0x80 set) passes through safely without external art probe.
        byte[] badV24 = BuildSyntheticId3v23Mp3("Bad24", "Rock", bigPng, audio);
        badV24[3] = 4; // ID3v2.4
        badV24[10 + 7] |= 0x80; // Corrupt first frame size byte with high bit set
        using (var ms = new MemoryStream(badV24))
        {
            Mp3ArtworkStreamPlan plan = Mp3ArtworkPatcher.PrepareStreamPlan(ms, badV24.Length, true, 600, resizer);
            Assert.Equal(ArtworkStreamMode.PassThrough, plan.Mode);
            Assert.False(plan.CanEmbedExternalArtwork);
        }

        // 3. Coordinator cancels mid-batch preparation without pushing already-prepared items.
        Directory.CreateDirectory(tempDir);
        var store = new AudioSyncManifestStore(Path.Combine(tempDir, "cancel.db"));
        string song1 = Path.Combine(tempDir, "c1.mp3");
        string song2 = Path.Combine(tempDir, "c2.mp3");
        File.WriteAllBytes(song1, audio);
        File.WriteAllBytes(song2, audio);
        var fi1 = new FileInfo(song1);
        var fi2 = new FileInfo(song2);
        var cancelPlan = AudioSyncPlanner.Plan(
            new[]
            {
                new AudioSourceTrack(song1, "A", null, "B", "1", null, 1, "1", fi1.Length, fi1.LastWriteTimeUtc.Ticks),
                new AudioSourceTrack(song2, "A", null, "B", "2", null, 2, "2", fi2.Length, fi2.LastWriteTimeUtc.Ticks)
            },
            Array.Empty<PhoneAudioRecord>(),
            Array.Empty<AudioSyncManifestEntry>(),
            new AudioSyncPlanOptions());

        using var cts = new CancellationTokenSource();
        int statCalls = 0;
        var recording = new RecordingAudioSyncTransport();
        var coordinator = new AudioSyncCoordinator(
            recording,
            store,
            statLocalFile: p =>
            {
                statCalls++;
                if (statCalls == 1)
                {
                    cts.Cancel();
                }

                var info = new FileInfo(p);
                return (info.Length, info.LastWriteTimeUtc.Ticks);
            });
        AudioSyncExecutionResult cancelRes = coordinator.Execute(cancelPlan, cancelPlan.Items, cancellationToken: cts.Token);
        Assert.True(cancelRes.WasCancelled);
        Assert.Empty(recording.PushedFiles);

        // 4. RemoveByPcPaths is case-insensitive.
        store.UpsertBatch(new[]
        {
            new AudioSyncManifestEntry(@"D:\Music\CaseTest.mp3", "Music/A/B/01.mp3", 100, 100, 100, 100, 600, DateTimeOffset.UtcNow)
        });
        store.RemoveByPcPaths(new[] { @"d:\music\casetest.mp3" });
        Assert.Empty(store.LoadAll());

        // 5. Safety guard: if push fails in Step 3, Step 4 MUST NOT delete unlisted phone files!
        var failingTransport = new RecordingAudioSyncTransport { ThrowOnPush = true };
        var mixedPlan = AudioSyncPlanner.Plan(
            new[] { new AudioSourceTrack(song1, "A", null, "B", "1", null, 1, "1", fi1.Length, fi1.LastWriteTimeUtc.Ticks) },
            new[] { new PhoneAudioRecord("Music/Old/Orphan.mp3", 1234, 100) },
            Array.Empty<AudioSyncManifestEntry>(),
            new AudioSyncPlanOptions(deleteUnlistedPhoneFiles: true));
        var guardedCoord = new AudioSyncCoordinator(failingTransport, store);
        AudioSyncExecutionResult guardedRes = guardedCoord.Execute(mixedPlan, mixedPlan.Items);
        Assert.Equal(0, guardedRes.RemovedCount);
        Assert.Empty(failingTransport.DeletedPaths);
        Assert.Equal(2, guardedRes.FailedCount);

        // 6. TryReadBasicTags reads ID3v2.3 (including TXXX DISPLAY ARTIST) and ID3v2.2 (TP1/TAL).
        using var v23Body = new MemoryStream();
        WriteTextFrameV23(v23Body, "TPE1", "Matthew Hall\0Meagan Moore");
        WriteTextFrameV23(v23Body, "TALB", "The Polar Express (Original Motion Picture Soundtrack)");
        WriteTextFrameV23(v23Body, "TIT2", "When Christmas Comes to Town");
        WriteTextFrameV23(v23Body, "TRCK", "2");
        byte[] txxxPayload = Encoding.ASCII.GetBytes("\0DISPLAY ARTIST\0Matthew Hall; Meagan Moore");
        WriteFrameHeaderV23(v23Body, "TXXX", txxxPayload.Length);
        v23Body.Write(txxxPayload, 0, txxxPayload.Length);
        byte[] v23BodyBytes = v23Body.ToArray();
        byte[] v23Header = { (byte)'I', (byte)'D', (byte)'3', 3, 0, 0, 0, 0, (byte)((v23BodyBytes.Length >> 7) & 0x7F), (byte)(v23BodyBytes.Length & 0x7F) };
        using (var ms = new MemoryStream(v23Header.Concat(v23BodyBytes).ToArray()))
        {
            Assert.True(Mp3ArtworkPatcher.TryReadBasicTags(ms, out Mp3BasicTags? tags));
            Assert.Equal("Matthew Hall; Meagan Moore", tags!.Artist);
            Assert.Equal("The Polar Express (Original Motion Picture Soundtrack)", tags.Album);
            Assert.Equal("When Christmas Comes to Town", tags.Title);
            Assert.Equal("2", tags.RawTrackNumber);
        }

        using var v22Body = new MemoryStream();
        byte[] tp1 = Encoding.ASCII.GetBytes("\0Vampire Weekend");
        v22Body.Write(Encoding.ASCII.GetBytes("TP1"), 0, 3);
        v22Body.Write(new byte[] { 0, 0, (byte)tp1.Length }, 0, 3);
        v22Body.Write(tp1, 0, tp1.Length);
        byte[] tal = Encoding.ASCII.GetBytes("\0Contra");
        v22Body.Write(Encoding.ASCII.GetBytes("TAL"), 0, 3);
        v22Body.Write(new byte[] { 0, 0, (byte)tal.Length }, 0, 3);
        v22Body.Write(tal, 0, tal.Length);
        byte[] v22BodyBytes = v22Body.ToArray();
        byte[] v22Header = { (byte)'I', (byte)'D', (byte)'3', 2, 0, 0, 0, 0, 0, (byte)v22BodyBytes.Length };
        using (var ms = new MemoryStream(v22Header.Concat(v22BodyBytes).ToArray()))
        {
            Assert.True(Mp3ArtworkPatcher.TryReadBasicTags(ms, out Mp3BasicTags? tags));
            Assert.Equal("Vampire Weekend", tags!.Artist);
            Assert.Equal("Contra", tags.Album);
        }
    }

    public void Dispose()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        if (Directory.Exists(tempDir))
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    private static byte[] BuildFakePngHeader(int width, int height, int extraPayloadBytes)
    {
        byte[] png = new byte[24 + extraPayloadBytes];
        png[0] = 0x89;
        png[1] = 0x50;
        png[2] = 0x4E;
        png[3] = 0x47;
        png[16] = (byte)(width >> 24);
        png[17] = (byte)(width >> 16);
        png[18] = (byte)(width >> 8);
        png[19] = (byte)(width & 0xFF);
        png[20] = (byte)(height >> 24);
        png[21] = (byte)(height >> 16);
        png[22] = (byte)(height >> 8);
        png[23] = (byte)(height & 0xFF);
        return png;
    }

    private static byte[] BuildFakeJpeg(int width, int height) =>
        new byte[]
        {
            0xFF, 0xD8,
            0xFF, 0xC0, 0x00, 0x0B, 0x08,
            (byte)(height >> 8), (byte)(height & 0xFF),
            (byte)(width >> 8), (byte)(width & 0xFF),
            0x03, 0x01, 0x11, 0x00,
            0xFF, 0xD9
        };

    private static byte[] BuildSyntheticId3v23Mp3(string title, string genres, byte[] coverBytes, byte[] audioPayload)
    {
        using var body = new MemoryStream();
        WriteTextFrameV23(body, "TIT2", title);
        WriteTextFrameV23(body, "TCON", genres);
        WriteApicFrameV23(body, "image/png", 3, coverBytes);

        byte[] bodyBytes = body.ToArray();
        byte[] header = new byte[10];
        header[0] = (byte)'I';
        header[1] = (byte)'D';
        header[2] = (byte)'3';
        header[3] = 3;
        header[6] = (byte)((bodyBytes.Length >> 21) & 0x7F);
        header[7] = (byte)((bodyBytes.Length >> 14) & 0x7F);
        header[8] = (byte)((bodyBytes.Length >> 7) & 0x7F);
        header[9] = (byte)(bodyBytes.Length & 0x7F);

        using var full = new MemoryStream();
        full.Write(header, 0, header.Length);
        full.Write(bodyBytes, 0, bodyBytes.Length);
        full.Write(audioPayload, 0, audioPayload.Length);
        return full.ToArray();
    }

    private static void WriteTextFrameV23(Stream target, string id, string text)
    {
        byte[] textBytes = Encoding.ASCII.GetBytes(text);
        byte[] payload = new byte[1 + textBytes.Length];
        payload[0] = 0; // ISO-8859-1
        Buffer.BlockCopy(textBytes, 0, payload, 1, textBytes.Length);
        WriteFrameHeaderV23(target, id, payload.Length);
        target.Write(payload, 0, payload.Length);
    }

    private static void WriteApicFrameV23(Stream target, string mime, byte picType, byte[] imageBytes)
    {
        byte[] mimeBytes = Encoding.ASCII.GetBytes(mime);
        byte[] payload = new byte[1 + mimeBytes.Length + 1 + 1 + 1 + imageBytes.Length];
        int p = 0;
        payload[p++] = 0;
        Buffer.BlockCopy(mimeBytes, 0, payload, p, mimeBytes.Length);
        p += mimeBytes.Length;
        payload[p++] = 0;
        payload[p++] = picType;
        payload[p++] = 0; // empty description
        Buffer.BlockCopy(imageBytes, 0, payload, p, imageBytes.Length);
        WriteFrameHeaderV23(target, "APIC", payload.Length);
        target.Write(payload, 0, payload.Length);
    }

    private static void WriteFrameHeaderV23(Stream target, string id, int length)
    {
        byte[] header = new byte[10];
        Buffer.BlockCopy(Encoding.ASCII.GetBytes(id), 0, header, 0, 4);
        header[4] = (byte)((length >> 24) & 0xFF);
        header[5] = (byte)((length >> 16) & 0xFF);
        header[6] = (byte)((length >> 8) & 0xFF);
        header[7] = (byte)(length & 0xFF);
        target.Write(header, 0, 10);
    }

    private sealed class DelegateResizer : IArtworkImageResizer
    {
        private readonly Func<byte[], int, byte[]?> fn;

        public DelegateResizer(Func<byte[], int, byte[]?> fn) => this.fn = fn;

        public byte[]? ResizeToJpeg(byte[] sourceImageBytes, int maxDimensionPx) =>
            fn(sourceImageBytes, maxDimensionPx);
    }

    private sealed class SyncProgress<T> : IProgress<T>
    {
        private readonly Action<T> onReport;

        public SyncProgress(Action<T> onReport) => this.onReport = onReport;

        public void Report(T value) => onReport(value);
    }

    private sealed class FakeStdinAdbRunner : IStandardInputAdbProcessRunner
    {
        public List<string> Commands { get; } = new();

        public byte[]? LastPushedTarBytes { get; private set; }

        public Func<IReadOnlyList<string>, AdbProcessResult?>? OnRunOverride { get; set; }

        public AdbProcessResult Run(
            string executablePath,
            IReadOnlyList<string> arguments,
            TimeSpan timeout,
            CancellationToken cancellationToken)
        {
            string joined = string.Join(" ", arguments);
            Commands.Add(joined);
            if (OnRunOverride != null)
            {
                AdbProcessResult? overrideResult = OnRunOverride(arguments);
                if (overrideResult != null)
                {
                    return overrideResult;
                }
            }

            if (arguments.Count >= 5
                && string.Equals(arguments[2], "push", StringComparison.Ordinal)
                && File.Exists(arguments[3]))
            {
                LastPushedTarBytes = File.ReadAllBytes(arguments[3]);
            }

            if (joined.Contains("devices -l", StringComparison.Ordinal))
            {
                return new AdbProcessResult(
                    0,
                    Encoding.UTF8.GetBytes("List of devices attached\nSER123\tdevice model:SM_S928U\n"),
                    string.Empty);
            }

            return new AdbProcessResult(0, Encoding.UTF8.GetBytes("SHMEMBEE_OK\n"), string.Empty);
        }

        public AdbProcessResult RunStreamingLines(
            string executablePath,
            IReadOnlyList<string> arguments,
            TimeSpan timeout,
            Action<string> onLine,
            CancellationToken cancellationToken) =>
            new(0, Array.Empty<byte>(), string.Empty);

        public AdbProcessResult RunWithStandardInput(
            string executablePath,
            IReadOnlyList<string> arguments,
            TimeSpan timeout,
            Action<Stream> writeStandardInput,
            CancellationToken cancellationToken)
        {
            Commands.Add(string.Join(" ", arguments));
            using var ms = new MemoryStream();
            writeStandardInput(ms);
            LastPushedTarBytes = ms.ToArray();
            return new AdbProcessResult(0, Encoding.UTF8.GetBytes("SHMEMBEE_OK\n"), string.Empty);
        }
    }

    private sealed class RecordingAudioSyncTransport : IAudioFileSyncTransport
    {
        public bool ThrowOnPush { get; set; }

        public Dictionary<string, byte[]> PushedFiles { get; } = new(StringComparer.OrdinalIgnoreCase);

        public List<AudioFileMove> Moves { get; } = new();

        public List<string> DeletedPaths { get; } = new();

        public List<string> MediaScannedPaths { get; } = new();

        public void PushAudioTarBatch(
            IReadOnlyList<AudioTarPushEntry> entries,
            IProgress<long>? bytesWrittenProgress = null,
            CancellationToken cancellationToken = default)
        {
            if (ThrowOnPush)
            {
                throw new IOException("Simulated ADB push failure");
            }
            long total = 0;
            foreach (AudioTarPushEntry entry in entries)
            {
                using var ms = new MemoryStream();
                entry.WriteContent(ms);
                byte[] bytes = ms.ToArray();
                Assert.Equal(entry.OutputByteLength, bytes.Length);
                PushedFiles[entry.PhoneRelativePath] = bytes;
                total += bytes.Length;
                bytesWrittenProgress?.Report(total);
            }
        }

        public void MoveAudioFiles(IReadOnlyList<AudioFileMove> moves, CancellationToken cancellationToken = default) =>
            Moves.AddRange(moves);

        public void DeleteAudioFiles(
            IReadOnlyList<string> phoneRelativePaths,
            bool pruneEmptyDirectories,
            CancellationToken cancellationToken = default) =>
            DeletedPaths.AddRange(phoneRelativePaths);

        public void NotifyMediaStoreAudioPaths(
            IReadOnlyList<string> phoneRelativePaths,
            CancellationToken cancellationToken = default) =>
            MediaScannedPaths.AddRange(phoneRelativePaths);
    }
}
