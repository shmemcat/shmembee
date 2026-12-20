using Shmembee.Application.Desktop;
using Shmembee.Application.Ports;
using Shmembee.Application.Reconciliation;
using Shmembee.Application.Synchronization;
using Shmembee.Core.Paths;
using Shmembee.Core.Playlists;
using Shmembee.Core.Reconciliation;
using Shmembee.Core.Resolution;
using Shmembee.Infrastructure.Playlists;

namespace Shmembee.Core.Tests;

public sealed class SafetyAndCorrectnessTests
{
    [Fact]
    public void TrackResolverFallsThroughAmbiguousFilenameToMetadata()
    {
        var first = new LibraryTrack(
            "first",
            @"D:\Music\Artist A\Album A\01 - Intro.mp3",
            artist: "Artist A",
            title: "Intro",
            album: "Album A",
            trackNumber: 1,
            durationSeconds: 120);
        var second = new LibraryTrack(
            "second",
            @"D:\Music\Artist B\Album B\01 - Intro.mp3",
            artist: "Artist B",
            title: "Intro",
            album: "Album B",
            trackNumber: 1,
            durationSeconds: 185);

        ResolutionResult result = new TrackResolver().Resolve(
            new TrackReference(
                "Music/Old Folder/01 - Intro.mp3",
                artist: "Artist B",
                title: "Intro",
                albumArtist: "Artist B",
                album: "Album B",
                trackNumber: 1,
                durationSeconds: 185),
            new[] { first, second });

        Assert.Equal(ResolutionStatus.Matched, result.Status);
        Assert.Same(second, result.Match);
    }

    [Fact]
    public void TrackResolverPhoneTemplatePrefersArtistBeforeExactTitleAndBlocksWrongArtistWithoutAlbum()
    {
        var realArtist = new LibraryTrack(
            "real",
            @"D:\Music\Band A\Hits\01.mp3",
            artist: "Band A",
            title: "Song?",
            albumArtist: "Band A",
            album: "Hits");
        var wrongArtist = new LibraryTrack(
            "wrong",
            @"D:\Music\Band B\Hits\02.mp3",
            artist: "Band B",
            title: "Song",
            albumArtist: "Band B",
            album: "Hits");

        ResolutionResult matched = new TrackResolver().Resolve(
            new TrackReference("Music/Band A/Hits/99 - Song.mp3", artist: "Band A", title: "Song", albumArtist: "Band A", album: "Hits"),
            new[] { realArtist, wrongArtist });
        Assert.Equal(ResolutionStatus.Matched, matched.Status);
        Assert.Same(realArtist, matched.Match);

        ResolutionResult unmatched = new TrackResolver().Resolve(
            new TrackReference("Music/Missing Band/99 - Song.mp3", artist: "Missing Band", title: "Song", albumArtist: "Missing Band"),
            new[] { wrongArtist });
        Assert.Equal(ResolutionStatus.Unmatched, unmatched.Status);
    }

    [Fact]
    public void TrackResolverMatchesFeaturedAlternateTitleAndAmpersandArtist()
    {
        var track = new LibraryTrack(
            "sg",
            @"D:\Music\Simon & Garfunkel\Greatest Hits\01.flac",
            artist: "Simon & Garfunkel",
            title: "Simon & Garfunkel - Bridge Over Troubled Water (feat. Orchestra)",
            albumArtist: "Simon & Garfunkel",
            album: "Greatest Hits",
            trackNumber: 1);

        ResolutionResult result = new TrackResolver().Resolve(
            new TrackReference(
                "Music/Simon & Garfunkel/Old Album/05 - Bridge Over Troubled Water.mp3",
                artist: "Simon & Garfunkel",
                title: "Bridge Over Troubled Water",
                albumArtist: "Simon & Garfunkel",
                album: "Old Album",
                trackNumber: 5),
            new[] { track });

        Assert.Equal(ResolutionStatus.Matched, result.Status);
        Assert.Same(track, result.Match);
    }

    [Fact]
    public void TrackPathNormalizerPreservesUncPrefixAndCollapsesBeforeStrippingAndroidRoot()
    {
        Assert.Equal(
            @"\\NAS\MUSIC\ARTIST\SONG.FLAC",
            TrackPathNormalizer.NormalizeWindowsPath(@"\\NAS\Music\\Artist/Song.flac"));
        Assert.Equal(
            "Music/Artist/Song.mp3",
            TrackPathNormalizer.NormalizePhonePath("/./storage/emulated/0/Music/Artist/Song.mp3"));
    }

    [Fact]
    public void PhoneFileNameParserHandlesAndroidSpecialCharactersAndPunctuationOnlyArtist()
    {
        PhoneFileNameMetadata quoted = PhoneFileNameParser.Parse("01 - Artist - \"Quoted\" <Song>.mp3", "Artist");
        Assert.Equal("\"Quoted\" <Song>", quoted.Title);
        Assert.Equal(1, quoted.TrackNumber);

        PhoneFileNameMetadata punctuationArtist = PhoneFileNameParser.Parse("Other - Real Title.mp3", "!!!");
        Assert.Equal("Other - Real Title", punctuationArtist.Title);
    }

    [Fact]
    public void PlaylistOccurrenceDefaultChoiceFallsBackToUnblockedPhoneEntryForUnchangedTrack()
    {
        var id = new TrackIdentity(@"D:\Music\Artist\Song.mp3");
        var musicBeeEntry = new PlaylistSideEntry(
            id,
            @"D:\Music\Artist\Song.mp3",
            musicBeeValue: @"D:\Music\Artist\Song.mp3",
            phoneValue: null,
            phonePathProof: PhonePathProof.Unknown);
        var phoneEntry = new PlaylistSideEntry(
            id,
            "Music/Artist/Song.mp3",
            musicBeeValue: @"D:\Music\Artist\Song.mp3",
            phoneValue: "Music/Artist/Song.mp3",
            phonePathProof: PhonePathProof.Proven);

        PlaylistDiff diff = PlaylistDiffEngine.Compare(new[] { musicBeeEntry }, new[] { phoneEntry });
        PlaylistOccurrence occurrence = Assert.Single(diff.Occurrences);
        Assert.Equal(PlaylistDifferenceKind.Identical, diff.Kind);
        Assert.Equal(OccurrenceChoice.Phone, occurrence.DefaultChoice);
        Assert.False(occurrence.IsChoiceBlocked(OccurrenceChoice.Include, out _));

        PlaylistBuildResult built = PlaylistResultBuilder.BuildCustom(
            diff,
            new[] { new PlaylistOccurrenceDecision(occurrence.Key, OccurrenceChoice.Include) },
            PlaylistSide.MusicBee);
        Assert.False(built.IsBlocked);
        Assert.Equal("Music/Artist/Song.mp3", Assert.Single(built.Entries).ValueFor(PlaylistSide.Phone));
    }

    [Fact]
    public void PlaylistCatalogApplyCorrectionsDoesNotPoisonValidFallbackAfterStaleCorrection()
    {
        var service = new PlaylistCatalogService(
            new FakeLibraryReader(new[] { new MusicPlaylist("mb-1", "Mix", Array.Empty<string>()) }),
            new FakePhoneCatalogReader(new[] { new PhonePlaylistFile("phone-2", "Different.m3u") }));

        PlaylistCatalog catalog = service.Build(new[]
        {
            new PlaylistPairingCorrection("mb-1", "deleted-phone"),
            new PlaylistPairingCorrection("mb-1", "phone-2")
        });

        PlaylistCatalogRow row = Assert.Single(catalog.Rows);
        Assert.Equal(PlaylistPairingStatus.Paired, row.Status);
        Assert.Equal("phone-2", row.PhonePlaylist!.Id);
    }

    [Fact]
    public void PlaylistCatalogCreatePhoneBackingNameSanitizesInvalidFilenameCharacters()
    {
        Assert.Equal("A_B_C.m3u", PlaylistCatalogService.CreatePhoneBackingName("A:B?C"));
    }

    [Fact]
    public void SynchronizationCoordinatorNormalizesExpectedPhoneChecksumAndVerifiesRollbackAgainstBackup()
    {
        string tempRoot = Path.Combine(Path.GetTempPath(), "shmembee-coord-" + Guid.NewGuid().ToString("N"));
        try
        {
            string exportDir = Path.Combine(tempRoot, "exports");
            string backupDir = Path.Combine(tempRoot, "backups");
            var writer = new FileSystemPhonePlaylistWriter(exportDir, backupDir);
            writer.Replace("Mix.m3u", new[] { "Music/Old.mp3" }, CancellationToken.None);

            var musicBee = new FakeMusicBeeWriter(new[] { @"D:\Music\Track.mp3" });
            var phoneSnapshot = new StaticPhoneReader(new PlaylistState(
                exists: true,
                PlaylistChecksum.Compute(new[] { "Music/PhoneOnly.mp3" }),
                new[] { "Music/PhoneOnly.mp3" }));
            var coordinator = new SynchronizationCoordinator(
                musicBee,
                phoneSnapshot,
                writer,
                new NoopHistory());

            var plan = new SynchronizationPlan(
                Guid.NewGuid(),
                "pair-1",
                "Mix",
                "mb-mix",
                "Mix.m3u",
                expectedPhoneExists: true,
                PlaylistChecksum.Compute(new[] { @"D:\Music\Track.mp3" }),
                PlaylistChecksum.Compute(new[] { "Music/PhoneOnly.mp3" }),
                new[]
                {
                    new SynchronizationTrack(
                        @"D:\Music\Track.mp3",
                        @"D:\Music\Track.mp3",
                        "/storage/emulated/0/Music/Track.mp3")
                });

            SynchronizationApplyResult ok = coordinator.Apply(plan, CancellationToken.None);
            Assert.Equal(SynchronizationApplyStatus.Succeeded, ok.Status);

            var failingWriter = new FailAfterWritePhoneWriter(writer);
            var rollbackCoordinator = new SynchronizationCoordinator(
                musicBee,
                phoneSnapshot,
                failingWriter,
                new NoopHistory());
            SynchronizationApplyResult rolledBack = rollbackCoordinator.Apply(plan, CancellationToken.None);
            Assert.Equal(SynchronizationApplyStatus.Failed, rolledBack.Status);
            Assert.DoesNotContain("Rollback error:", rolledBack.Details, StringComparison.Ordinal);
        }
        finally
        {
            if (Directory.Exists(tempRoot))
            {
                Directory.Delete(tempRoot, true);
            }
        }
    }

    [Fact]
    public void SynchronizationCoordinatorDeleteMusicBeeDoesNotRecreateWhenDeleteReturnsFalse()
    {
        var musicBee = new RejectDeleteMusicBeeWriter(new[] { @"D:\Music\Track.mp3" });
        var coordinator = new SynchronizationCoordinator(
            musicBee,
            new StaticPhoneReader(new PlaylistState(false, PlaylistChecksum.Compute(Array.Empty<string>()), Array.Empty<string>())),
            new NoopHistory());

        SynchronizationLifecycleResult result = coordinator.DeleteMusicBee(
            "mb-mix",
            "Mix",
            PlaylistChecksum.Compute(new[] { @"D:\Music\Track.mp3" }),
            CancellationToken.None);

        Assert.Equal(SynchronizationApplyStatus.Failed, result.Status);
        Assert.Equal(0, musicBee.CreateCalls);
    }

    [Fact]
    public void BlockedBothOccurrenceDoesNotSilentlyDefaultToExclude()
    {
        var track = new TrackIdentity("track-1");
        var diff = PlaylistDiffEngine.Compare(
            [new PlaylistSideEntry(track, @"D:\Music\Track.mp3", musicBeeValue: @"D:\Music\Track.mp3", phoneValue: null, phonePathProof: PhonePathProof.Unknown)],
            [new PlaylistSideEntry(track, "Music/Old/Track.mp3", musicBeeValue: @"D:\Music\Track.mp3", phoneValue: null, phonePathProof: PhonePathProof.Unknown)]);
        PlaylistOccurrence occurrence = Assert.Single(diff.Occurrences);
        Assert.Equal(OccurrenceMembership.Both, occurrence.Membership);
        Assert.Equal(OccurrenceChoice.MusicBee, occurrence.DefaultChoice);
        Assert.True(occurrence.IsChoiceBlocked(occurrence.DefaultChoice, out _));
    }

    [Fact]
    public void UniqueFileNameDoesNotMismatchDifferentArtistAndAllowsReplacementMatch()
    {
        var wrongArtist = new LibraryTrack(
            "wrong",
            @"D:\Music\Artist B\Album B\01 - Intro.mp3",
            artist: "Artist B",
            title: "Intro",
            album: "Album B");
        var realReplacement = new LibraryTrack(
            "real",
            @"D:\Music\Artist A\Album A\01 Intro.flac",
            artist: "Artist A",
            title: "Intro",
            album: "Album A");

        ResolutionResult result = new TrackResolver().Resolve(
            new TrackReference(
                "Music/Artist A/Album A/01 - Intro.mp3",
                artist: "Artist A",
                title: "Intro",
                albumArtist: "Artist A",
                album: "Album A"),
            [wrongArtist, realReplacement]);

        Assert.Equal(ResolutionStatus.Matched, result.Status);
        Assert.Same(realReplacement, result.Match);
    }

    [Fact]
    public void PhoneFileNameParserDoesNotMisparsedHyphenatedArtistDigitsAsTrackNumber()
    {
        PhoneFileNameMetadata unnumbered = PhoneFileNameParser.Parse(
            "Blink-182 - All the Small Things.mp3",
            "Blink-182");
        Assert.Equal("All the Small Things", unnumbered.Title);
        Assert.Null(unnumbered.TrackNumber);
        Assert.Null(unnumbered.DiscNumber);

        PhoneFileNameMetadata numbered = PhoneFileNameParser.Parse(
            "Blink-182 - 03 - What's My Age Again.mp3",
            "Blink-182");
        Assert.Equal("What's My Age Again", numbered.Title);
        Assert.Equal(3, numbered.TrackNumber);
    }

    [Fact]
    public void StemAndPhoneTemplateRejectCrossArtistMatchesOnGenericAlbumWithoutCorroboration()
    {
        var otherArtistNumericStem = new LibraryTrack(
            "other-stem",
            @"D:\Music\Artist B\Greatest Hits\01.flac",
            artist: "Artist B",
            title: "Track B",
            albumArtist: "Artist B",
            album: "Greatest Hits");
        ResolutionResult stemResult = new TrackResolver().Resolve(
            new TrackReference(
                "Music/Artist A/Greatest Hits/01.mp3",
                artist: "Artist A",
                title: "Track A",
                albumArtist: "Artist A",
                album: "Greatest Hits"),
            [otherArtistNumericStem]);
        Assert.Equal(ResolutionStatus.Unmatched, stemResult.Status);

        var otherArtistSameTitle = new LibraryTrack(
            "other-title",
            @"D:\Music\Artist B\Greatest Hits\Home.flac",
            artist: "Artist B",
            title: "Home",
            albumArtist: "Artist B",
            album: "Greatest Hits");
        ResolutionResult templateResult = new TrackResolver().Resolve(
            new TrackReference(
                "Music/Artist A/Greatest Hits/99 - Home.mp3",
                artist: "Artist A",
                title: "Home",
                albumArtist: "Artist A",
                album: "Greatest Hits"),
            [otherArtistSameTitle]);
        Assert.Equal(ResolutionStatus.Unmatched, templateResult.Status);
    }

    [Fact]
    public void CreatePhoneBackingNameHandlesReservedDeviceNamesAndLongUtf8Names()
    {
        string reserved = PlaylistCatalogService.CreatePhoneBackingName("CON");
        Assert.Equal("_CON.m3u", reserved);
        Assert.True(PlaylistFileNameRules.IsValidBackingName(reserved));

        string longJapanese = new string('あ', 120);
        string bounded = PlaylistCatalogService.CreatePhoneBackingName(longJapanese);
        Assert.True(PlaylistFileNameRules.IsValidBackingName(bounded));
        Assert.True(System.Text.Encoding.UTF8.GetByteCount(bounded) <= PlaylistFileNameRules.DefaultMaxUtf8Bytes);
    }

    [Fact]
    public void PlaylistPairKeyAndCatalogDeduplicationCompareWindowsPlaylistUrlsCaseInsensitively()
    {
        var left = new PlaylistPairKey(@"C:\Playlists\Mix.m3u", "Mix.m3u");
        var right = new PlaylistPairKey(@"c:\playlists\mix.m3u", "MIX.M3U");
        Assert.Equal(left, right);
        Assert.Equal(left.GetHashCode(), right.GetHashCode());

        var service = new PlaylistCatalogService(
            new FakeLibraryReader(
            [
                new MusicPlaylist(@"C:\Playlists\Mix.m3u", "Mix", Array.Empty<string>()),
                new MusicPlaylist(@"c:\playlists\mix.m3u", "Mix", Array.Empty<string>())
            ]),
            new FakePhoneCatalogReader([new PhonePlaylistFile("Mix.m3u", "Mix.m3u")]));
        PlaylistCatalog catalog = service.Build();
        PlaylistCatalogRow row = Assert.Single(catalog.Rows);
        Assert.Equal(PlaylistPairingStatus.Paired, row.Status);
    }

    [Fact]
    public void TakeCompleteSideMusicBeeFallsBackToProvenPhoneEntryForBothOccurrence()
    {
        var id = new TrackIdentity(@"D:\Music\Artist\Song.mp3");
        var musicBeeEntry = new PlaylistSideEntry(
            id,
            @"D:\Music\Artist\Song.mp3",
            musicBeeValue: @"D:\Music\Artist\Song.mp3",
            phoneValue: null,
            phonePathProof: PhonePathProof.Unknown);
        var phoneEntry = new PlaylistSideEntry(
            id,
            "Music/Artist/Song.mp3",
            musicBeeValue: @"D:\Music\Artist\Song.mp3",
            phoneValue: "Music/Artist/Song.mp3",
            phonePathProof: PhonePathProof.Proven);

        PlaylistDiff diff = PlaylistDiffEngine.Compare([musicBeeEntry], [phoneEntry]);
        PlaylistBuildResult built = PlaylistResultBuilder.TakeCompleteSide(
            diff,
            PlaylistSide.MusicBee,
            PlaylistSide.MusicBee);

        Assert.False(built.IsBlocked);
        Assert.Equal("Music/Artist/Song.mp3", Assert.Single(built.Entries).ValueFor(PlaylistSide.Phone));
    }

    [Fact]
    public void ApprovedTrackMappingsProvidesNormalizedCaseInsensitiveLookup()
    {
        var track = new LibraryTrack("approved", @"D:\Music\Song.flac");
        ApprovedTrackMappings mappings = TrackResolverIndex.CreateApprovedMappings(
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["/storage/emulated/0/Music/Old/Song.mp3"] = track.Url
            });

        ResolutionResult result = new TrackResolver().CreateIndex([track]).Resolve(
            new TrackReference("music/old/song.mp3"),
            mappings);

        Assert.Equal(ResolutionStatus.Matched, result.Status);
        Assert.Equal(MatchConfidence.ApprovedMapping, result.Confidence);
        Assert.Same(track, result.Match);
    }

    [Fact]
    public void PlaylistResultBuilderPreservesOrderForLargeDisjointPlaylistEfficiently()
    {
        PlaylistSideEntry[] entries = Enumerable.Range(0, 2000)
            .Select(i => new PlaylistSideEntry(new TrackIdentity($"track-{i}"), $"track-{i}"))
            .ToArray();
        PlaylistDiff diff = PlaylistDiffEngine.Compare(entries, Array.Empty<PlaylistSideEntry>());

        PlaylistBuildResult built = PlaylistResultBuilder.TakeCompleteSide(
            diff,
            PlaylistSide.MusicBee,
            PlaylistSide.Phone);

        Assert.False(built.IsBlocked);
        Assert.Equal(2000, built.Entries.Count);
        Assert.Equal("track-0", built.Entries[0].Track.Value);
        Assert.Equal("track-1999", built.Entries[1999].Track.Value);
    }

    private sealed class FakeLibraryReader : IMusicLibraryReader
    {
        private readonly IReadOnlyList<MusicPlaylist> playlists;
        public FakeLibraryReader(IReadOnlyList<MusicPlaylist> playlists) => this.playlists = playlists;
        public IReadOnlyList<MusicLibraryTrack> ReadLibrary() => Array.Empty<MusicLibraryTrack>();
        public IReadOnlyList<MusicPlaylist> ReadPlaylists() => playlists;
        public MusicLibraryTrack ReadTrack(string url) => new(url, null, null, null);
    }

    private sealed class FakePhoneCatalogReader : IPhonePlaylistCatalogReader
    {
        private readonly IReadOnlyList<PhonePlaylistFile> playlists;
        public FakePhoneCatalogReader(IReadOnlyList<PhonePlaylistFile> playlists) => this.playlists = playlists;
        public IReadOnlyList<PhonePlaylistFile> ListPlaylists() => playlists;
    }

    private sealed class StaticPhoneReader : IPhonePlaylistWriter
    {
        private readonly PlaylistState state;
        public StaticPhoneReader(PlaylistState state) => this.state = state;
        public PlaylistState Read(string backingName) => state;
        public PlaylistBackup Backup(string backingName, Guid operationId) => throw new NotSupportedException();
        public void Replace(string backingName, IReadOnlyList<string> phonePaths, CancellationToken cancellationToken) => throw new NotSupportedException();
        public void Delete(string backingName, CancellationToken cancellationToken) => throw new NotSupportedException();
        public void Restore(PlaylistBackup backup) => throw new NotSupportedException();
    }

    private sealed class FakeMusicBeeWriter : IMusicBeePlaylistWriter
    {
        private List<string> entries;
        public FakeMusicBeeWriter(IEnumerable<string> entries) => this.entries = entries.ToList();
        public PlaylistState Read(string playlistUrl) => new(true, PlaylistChecksum.Compute(entries), entries.ToList());
        public bool Replace(string playlistUrl, IReadOnlyList<string> canonicalUrls)
        {
            entries = canonicalUrls.ToList();
            return true;
        }

        public string Create(string playlistName, IReadOnlyList<string> canonicalUrls) => playlistName;
        public bool Delete(string playlistUrl) => true;
    }

    private sealed class RejectDeleteMusicBeeWriter : IMusicBeePlaylistWriter
    {
        private readonly List<string> entries;
        public RejectDeleteMusicBeeWriter(IEnumerable<string> entries) => this.entries = entries.ToList();
        public int CreateCalls { get; private set; }
        public PlaylistState Read(string playlistUrl) => new(true, PlaylistChecksum.Compute(entries), entries.ToList());
        public bool Replace(string playlistUrl, IReadOnlyList<string> canonicalUrls) => true;
        public string Create(string playlistName, IReadOnlyList<string> canonicalUrls)
        {
            CreateCalls++;
            return playlistName;
        }

        public bool Delete(string playlistUrl) => false;
    }

    private sealed class FailAfterWritePhoneWriter : IPhonePlaylistWriter
    {
        private readonly IPhonePlaylistWriter inner;
        public FailAfterWritePhoneWriter(IPhonePlaylistWriter inner) => this.inner = inner;
        public PlaylistState Read(string backingName) => inner.Read(backingName);
        public PlaylistBackup Backup(string backingName, Guid operationId) => inner.Backup(backingName, operationId);
        public void Replace(string backingName, IReadOnlyList<string> phonePaths, CancellationToken cancellationToken)
        {
            inner.Replace(backingName, phonePaths, cancellationToken);
            throw new IOException("Simulated write failure");
        }

        public void Delete(string backingName, CancellationToken cancellationToken) => inner.Delete(backingName, cancellationToken);
        public void Restore(PlaylistBackup backup) => inner.Restore(backup);
    }

    private sealed class NoopHistory : ISynchronizationHistory
    {
        public void Started(SynchronizationPlan plan)
        {
        }

        public void Completed(SynchronizationPlan plan, PlaylistState musicBeeResult, PlaylistState phoneResult)
        {
        }

        public void CommitPending(SynchronizationPlan plan, string details)
        {
        }

        public void Failed(SynchronizationPlan plan, string details)
        {
        }
    }
}
