using Shmembee.Core.Paths;
using Shmembee.Core.Resolution;

namespace Shmembee.Core.Tests;

public sealed class ReplacementMatcherTests
{
    [Theory]
    [InlineData("Madonna", "Miles Away", "Hard Candy", 5, "Madonna", "Miles Away", "Celebration (Deluxe Version)", 28)]
    [InlineData("Dazz Band", "Let It Whip", "Keep It Live", 1, "Dazz Band", "Let It Whip", "Best of Motown", 7)]
    [InlineData("Jazztronik", "Samurai", "Samurai", 3, "Jazztronik", "Samurai", "Breaking the Beats", 4)]
    [InlineData("Charlie Puth Feat. Kehlani", "Done For Me", "Voicenotes", 1, "Charlie Puth, Kehlani", "Done for Me (feat. Kehlani)", "Voicenotes", 5)]
    [InlineData("Missy Elliott", "Lose Control (feat. Ciara & Fat Man Scoop)", "Lose Control", 1, "Missy Elliott Ciara Fatman Scoop", "Lose Control", "The Cookbook", 4)]
    [InlineData("A Taste Of Honey", "Boogie Oogie Oogie", "A Taste Of Honey", 1, "ATaste Of Honey", "Boogie Oogie Oogie", "A Taste Of Honey", 10)]
    [InlineData("Vampire Weekend  Steve Lacy", "Sunflower (feat. Steve Lacy)", "Father of the Bride", 12, "Vampire Weekend/ Steve Lacy", "Sunflower (feat. Steve Lacy)", "Father of the Bride", 12)]
    [InlineData("Vampire Weekend  Steve Lacy", "Sunflower (feat. Steve Lacy)", "Father of the Bride", 12, "Vampire Weekend", "Sunflower (feat. Steve Lacy)", "Father of the Bride (Deluxe)", 12)]
    [InlineData("Mel Torme", "The Christmas Song", "Mel Torme Christmas", 3, "Mel Tormé", "The Christmas Song", "Christmas Songs", 7)]
    [InlineData("Simon and Garfunkel", "Sound of Silence", "Sounds of Silence", 1, "Simon & Garfunkel", "Sound of Silence (2015 Remaster)", "Greatest Hits", 2)]
    [InlineData("The Beatles", "Come Together", "Abbey Road", 1, "Beatles, The", "Come Together (2019 Remaster)", "Abbey Road (Super Deluxe)", 1)]
    public void MatchesReplacementAcrossReleaseAndFeaturedArtistChanges(
        string phoneArtist, string phoneTitle, string phoneAlbum, int phoneNumber,
        string artist, string title, string album, int number)
    {
        var replacement = new LibraryTrack("replacement", @"D:\Music\new-file.flac",
            artist: artist, title: title, albumArtist: artist, album: album,
            trackNumber: number, durationSeconds: 240);
        var result = new TrackResolver().Resolve(
            new TrackReference("Music/old-file.mp3", artist: phoneArtist, title: phoneTitle,
                albumArtist: phoneArtist, album: phoneAlbum, trackNumber: phoneNumber,
                durationSeconds: 241), [replacement]);

        Assert.Equal(ResolutionStatus.Matched, result.Status);
        Assert.Same(replacement, result.Match);
    }

    [Fact]
    public void MatchesRepeatedArtistPrefixTitlesAcrossBothSides()
    {
        PhoneFileNameMetadata parsed = PhoneFileNameParser.Parse(
            "- Vampire Weekend - Vampire Weekend - Diplomat's Son.mp3",
            "Vampire Weekend");
        Assert.Equal("Diplomat's Son", parsed.Title);

        var track = new LibraryTrack(
            "diplomats-son",
            @"D:\Music\Vampire Weekend\Contra\Vampire Weekend - Vampire Weekend - Vampire Weekend - Vampire Weekend - Diplomat's Son.mp3",
            artist: "Vampire Weekend",
            title: "Vampire Weekend - Vampire Weekend - Vampire Weekend - Diplomat's Son",
            albumArtist: "Vampire Weekend",
            album: "Contra",
            durationSeconds: 359);

        ResolutionResult fromPath = new TrackResolver().Resolve(
            new TrackReference(
                "Music/Vampire Weekend/Contra/- Vampire Weekend - Vampire Weekend - Diplomat's Son.mp3",
                artist: "Vampire Weekend",
                title: parsed.Title,
                albumArtist: "Vampire Weekend",
                album: "Contra"),
            [track]);
        Assert.Equal(ResolutionStatus.Matched, fromPath.Status);
        Assert.Same(track, fromPath.Match);

        ResolutionResult fromCorruptedTag = new TrackResolver().Resolve(
            new TrackReference(
                "Music/Vampire Weekend/Contra/- Vampire Weekend - Vampire Weekend - Diplomat's Son.mp3",
                artist: "Vampire Weekend",
                title: "Vampire Weekend - Vampire Weekend - Diplomat's Son",
                albumArtist: "Vampire Weekend",
                album: "Contra",
                durationSeconds: 359),
            [track]);
        Assert.Equal(ResolutionStatus.Matched, fromCorruptedTag.Status);
        Assert.Same(track, fromCorruptedTag.Match);
    }

    [Fact]
    public void MatchesBaseAlbumRenamesAndDisambiguatesAgainstOtherReleases()
    {
        var contraTrack = new LibraryTrack(
            "contra",
            @"D:\Music\Vampire Weekend\2010 - Contra\06 - Holiday.mp3",
            artist: "Vampire Weekend",
            title: "Holiday",
            albumArtist: "Vampire Weekend",
            album: "Contra",
            trackNumber: 6,
            durationSeconds: 139);
        var hitsTrack = new LibraryTrack(
            "hits",
            @"D:\Music\Vampire Weekend\Greatest Hits\02 - Holiday.mp3",
            artist: "Vampire Weekend",
            title: "Holiday",
            albumArtist: "Vampire Weekend",
            album: "Greatest Hits",
            trackNumber: 2,
            durationSeconds: 139);

        ResolutionResult result = new TrackResolver().Resolve(
            new TrackReference(
                "Music/Vampire Weekend/Contra (Bonus Track Version)/08 - Holiday.mp3",
                artist: "Vampire Weekend",
                title: "Holiday",
                albumArtist: "Vampire Weekend",
                album: "Contra (Bonus Track Version)",
                trackNumber: 8,
                durationSeconds: 139),
            [contraTrack, hitsTrack]);

        Assert.Equal(ResolutionStatus.Matched, result.Status);
        Assert.Same(contraTrack, result.Match);
    }

    [Fact]
    public void MatchesCurlyApostropheExtensionUpgradeAndSoundtrackSuffix()
    {
        var rodrigo = new LibraryTrack(
            "rodrigo",
            @"D:\Music\Rodrigo Y Gabriela\Pirates Of The Caribbean  On Stranger Tides\06 - Rodrigo Y Gabriela - South Of Heaven's Chanting Mermaids.flac",
            artist: "Rodrigo Y Gabriela",
            title: "South Of Heaven's Chanting Mermaids",
            albumArtist: "Rodrigo Y Gabriela",
            album: "Pirates Of The Caribbean: On Stranger Tides",
            trackNumber: 6,
            durationSeconds: 348);

        ResolutionResult rodrigoResult = new TrackResolver().Resolve(
            new TrackReference(
                "Music/Rodrigo Y Gabriela/Pirates Of The Caribbean  On Stranger Tides/06 - Rodrigo y Gabriela - South of Heaven’s Chanting Mermaids.mp3",
                artist: "Rodrigo Y Gabriela",
                title: "South of Heaven’s Chanting Mermaids",
                albumArtist: "Rodrigo Y Gabriela",
                album: "Pirates Of The Caribbean  On Stranger Tides",
                trackNumber: 6,
                durationSeconds: 348),
            [rodrigo]);
        Assert.Equal(ResolutionStatus.Matched, rodrigoResult.Status);
        Assert.Same(rodrigo, rodrigoResult.Match);

        var lotr = new LibraryTrack(
            "lotr",
            @"D:\Music\Annie Lennox\The Lord Of The Rings  The Return of the King  Original Motion Picture Soundtrack\19 - Annie Lennox - Into the West.mp3",
            artist: "Annie Lennox",
            title: "Into the West",
            albumArtist: "Annie Lennox",
            album: "The Lord Of The Rings: The Return of the King - Original Motion Picture Soundtrack",
            trackNumber: 19,
            durationSeconds: 347);

        ResolutionResult lotrResult = new TrackResolver().Resolve(
            new TrackReference(
                "Music/Annie Lennox/The Lord Of The Rings  The Return Of The King/19 - Annie Lennox - Into The West.mp3",
                artist: "Annie Lennox",
                title: "Into The West",
                albumArtist: "Annie Lennox",
                album: "The Lord Of The Rings  The Return Of The King",
                trackNumber: 19,
                durationSeconds: 347),
            [lotr]);
        Assert.Equal(ResolutionStatus.Matched, lotrResult.Status);
        Assert.Same(lotr, lotrResult.Match);
    }

    [Theory]
    [InlineData("01. Vampire Weekend - Cousins.mp3", "Vampire Weekend", "Cousins", null, 1, null, null)]
    [InlineData("1.02 - Oxford Comma.mp3", "Vampire Weekend", "Oxford Comma", 1, 2, null, null)]
    [InlineData("03_A-Punk.mp3", "Vampire Weekend", "A-Punk", null, 3, null, null)]
    [InlineData("Vampire Weekend - 04 - Cape Cod Kwassa Kwassa.mp3", "Vampire Weekend", "Cape Cod Kwassa Kwassa", null, 4, null, null)]
    [InlineData("19 - Annie Lennox - Into The West.mp3", "Various Artists", "Annie Lennox - Into The West", null, 19, "Annie Lennox", "Into The West")]
    [InlineData("02 - Bayonne - I Know - Acoustic.mp3", "Bayonne", "I Know - Acoustic", null, 2, null, null)]
    public void PhoneFileNameParserHandlesExtendedFormatsAndEmbeddedArtists(
        string fileName,
        string folderArtist,
        string expectedTitle,
        int? expectedDisc,
        int? expectedTrack,
        string? expectedEmbeddedArtist,
        string? expectedEmbeddedTitle)
    {
        PhoneFileNameMetadata parsed = PhoneFileNameParser.Parse(fileName, folderArtist);
        Assert.Equal(expectedTitle, parsed.Title);
        Assert.Equal(expectedDisc, parsed.DiscNumber);
        Assert.Equal(expectedTrack, parsed.TrackNumber);
        Assert.Equal(expectedEmbeddedArtist, parsed.EmbeddedArtist);
        Assert.Equal(expectedEmbeddedTitle, parsed.EmbeddedTitle);
    }

    [Fact]
    public void FlagsMultipleVersionsEvenWhenOneIsPreferredAndUniquenessIsDisabled()
    {
        var first = Track("first", "Artist", "Song");
        var second = Track("second", "Artist", "Song");
        var result = new TrackResolver(requireUniqueMatches: false).CreateIndex([first, second])
            .Resolve(Reference(), preferredUrls: [first.Url]);

        Assert.Equal(ResolutionStatus.Ambiguous, result.Status);
        Assert.Null(result.Match);
        Assert.Equal(2, result.Candidates.Count);
        Assert.Contains("review", result.Reason);
    }

    [Theory]
    [InlineData("Other Artist", "Song", 240)]
    [InlineData("Artist", "Song (Live)", 240)]
    [InlineData("Artist", "Song (Remix)", 240)]
    [InlineData("Artist", "Song (feat. Guest) (Live)", 240)]
    [InlineData("Artist", "Song", 270)]
    public void DoesNotConflateDifferentArtistsVersionsOrDurations(string artist, string title, int duration)
    {
        var result = new TrackResolver().Resolve(Reference(), [Track("other", artist, title, duration)]);
        Assert.Equal(ResolutionStatus.Unmatched, result.Status);
    }

    [Fact]
    public void SharedCompilationAlbumArtistDoesNotEstablishRecordingIdentity()
    {
        var track = new LibraryTrack("other", @"D:\Music\other.flac", artist: "Other",
            title: "Song", album: "New Album", albumArtist: "Various Artists");
        var result = new TrackResolver().Resolve(
            new TrackReference("Music/old.mp3", artist: "Various Artists", title: "Song",
                albumArtist: "Various Artists", album: "Old Album"), [track]);
        Assert.Equal(ResolutionStatus.Unmatched, result.Status);
    }

    private static TrackReference Reference() => new("Music/old.mp3", artist: "Artist",
        title: "Song", album: "Old Album", trackNumber: 1, durationSeconds: 240);

    private static LibraryTrack Track(string id, string artist, string title, int duration = 240) =>
        new(id, @"D:\Music\" + id + ".flac", artist: artist, title: title,
            album: "New Album", trackNumber: 9, durationSeconds: duration);
}
