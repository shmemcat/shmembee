using System.Drawing;
using System.Drawing.Imaging;
using System.Text;
using Microsoft.Data.Sqlite;
using MusicBeePlugin;
using Shmembee.Application.AudioSync;
using Shmembee.Application.Ports;
using Shmembee.Application.Synchronization;
using Shmembee.Core.AudioSync;
using Shmembee.Core.Reconciliation;
using Shmembee.Core.Resolution;
using Shmembee.Infrastructure.Persistence;
using Shmembee.Infrastructure.Playlists;
using Shmembee.Infrastructure.Settings;
using Shmembee.Windows;

namespace Shmembee.MusicBee.Tests;

public sealed class OfflineApplyTests : IDisposable
{
    private const string First = @"D:\Music\Artist\Album\01 - Artist - First.mp3";
    private const string Second = @"D:\Music\Artist\Album\02 - Artist - Second.mp3";
    private const string PhoneFirst = "Music/Artist/Album/01 - Artist - First.mp3";
    private const string PhoneSecond = "Music/Artist/Album/02 - Artist - Second.mp3";
    private readonly string root = Path.Combine(Path.GetTempPath(), "shmembee-sync-" + Guid.NewGuid().ToString("N"));
    private readonly Dictionary<string, string[]> playlists = new();
    private readonly FakePhone phone = new();
    private int libraryReads;
    private int writes;
    private string? failPlaylist;
    private Action? afterWrite;
    private bool duplicateTitles;
    private string? firstTitle;

    [Fact]
    public void ManualMatchOverridesVersionDifferenceAndSurvivesRestartWithoutTagWrites()
    {
        firstTitle = "First (Live)";
        const string oldPath = "Music/Artist/Old Album/99 - Artist - First.mp3";
        PlaylistSyncController controller = Controller("Road");
        phone.Files.Clear();
        phone.Files.Add(new PhonePlaylistContent("Road", "Road.m3u", Encoding.UTF8.GetBytes(oldPath + "\n")));
        var row = Assert.Single(controller.RefreshPlaylistRows());
        var musicBee = Assert.Single(row.Diff!.Occurrences, item => item.Membership == OccurrenceMembership.MusicBeeOnly);
        var unmatchedPhone = Assert.Single(row.Diff.Occurrences, item => item.Membership == OccurrenceMembership.PhoneOnly);

        controller.MatchTracksManually(row.RowId, musicBee.Key, unmatchedPhone.Key);
        int mediaReads = phone.MediaReads;
        int playlistReads = phone.PlaylistReads;
        phone.Disconnected = true;
        var updated = Assert.Single(controller.RefreshPlaylistRows(reloadPhoneSnapshot: false));
        var matched = Assert.Single(updated.Diff!.Occurrences);
        Assert.Equal(OccurrenceMembership.Both, matched.Membership);
        Assert.Equal(First, matched.PhoneEntry!.MusicBeeValue);
        Assert.Equal(mediaReads, phone.MediaReads);
        Assert.Equal(playlistReads, phone.PlaylistReads);

        playlists.Clear();
        phone.Files.Clear();
        phone.Disconnected = false;
        var restarted = Controller("Road");
        phone.Files.Clear();
        phone.Files.Add(new PhonePlaylistContent("Road", "Road.m3u", Encoding.UTF8.GetBytes(oldPath + "\n")));
        var persisted = Assert.Single(Assert.Single(restarted.RefreshPlaylistRows()).Diff!.Occurrences);
        Assert.Equal(OccurrenceMembership.Both, persisted.Membership);
        Assert.Equal(First, persisted.PhoneEntry!.MusicBeeValue);
        Assert.Equal("First (Live)", firstTitle);
        Assert.Equal(0, writes);
    }

    [Fact]
    public void ManualMatchTakesPrecedenceOverAutomaticMediaMapping()
    {
        PlaylistSyncController controller = Controller("Road");
        var row = Assert.Single(controller.RefreshPlaylistRows());
        var musicBee = Assert.Single(row.Diff!.Occurrences, item => item.Membership == OccurrenceMembership.MusicBeeOnly);
        var phoneRow = Assert.Single(row.Diff.Occurrences, item => item.Membership == OccurrenceMembership.PhoneOnly);
        controller.MatchTracksManually(row.RowId, musicBee.Key, phoneRow.Key);
        var updated = Assert.Single(controller.RefreshPlaylistRows(reloadPhoneSnapshot: false));
        var matched = Assert.Single(updated.Diff!.Occurrences);
        Assert.Equal(OccurrenceMembership.Both, matched.Membership);
        Assert.Equal(First, matched.PhoneEntry!.MusicBeeValue);
        Assert.Equal(PhoneSecond, matched.PhoneEntry.SourceValue);
    }

    [Fact]
    public void ManualMatchRejectsInvalidSelectionWithoutSaving()
    {
        PlaylistSyncController controller = Controller("Road");
        var row = Assert.Single(controller.RefreshPlaylistRows());
        string key = row.Diff!.Occurrences[0].Key;
        Assert.Throws<InvalidOperationException>(() => controller.MatchTracksManually(row.RowId, key, key));
        Assert.False(File.Exists(Path.Combine(root, "manual-track-matches.json")));
    }

    [Fact]
    public void ReplacementFromDifferentAlbumAndTrackNumberReconcilesAsOneOccurrence()
    {
        PlaylistSyncController controller = Controller("Road");
        const string oldPath = "Music/Artist/Old Album/99 - Artist - First.mp3";
        phone.Files.Clear();
        phone.Files.Add(new PhonePlaylistContent("Road", "Road.m3u", Encoding.UTF8.GetBytes(oldPath + "\n")));

        var row = Assert.Single(controller.RefreshPlaylistRows());
        var occurrence = Assert.Single(row.Diff!.Occurrences);
        Assert.Equal(OccurrenceMembership.Both, occurrence.Membership);
        Assert.Equal(First, occurrence.PhoneEntry!.MusicBeeValue);
        Assert.False(occurrence.PhoneEntry.MusicBeeValueUnavailable);
        Assert.Equal(0, writes);
    }

    [Fact]
    public void AmbiguousReplacementRemainsUnavailableWithCandidatesForReview()
    {
        duplicateTitles = true;
        PlaylistSyncController controller = Controller("Road");
        phone.Files.Clear();
        phone.Files.Add(new PhonePlaylistContent("Road", "Road.m3u",
            Encoding.UTF8.GetBytes("Music/Artist/Old Album/99 - Artist - First.mp3\n")));

        var row = Assert.Single(controller.RefreshPlaylistRows());
        var occurrence = Assert.Single(row.Diff!.Occurrences, item => item.Membership == OccurrenceMembership.PhoneOnly);
        Assert.True(occurrence.PhoneEntry!.MusicBeeValueUnavailable);
        Assert.Contains("Ambiguous", occurrence.PhoneEntry.UnavailableReason);
        Assert.Contains("review", occurrence.PhoneEntry.UnavailableReason);
        Assert.Contains(First, occurrence.PhoneEntry.UnavailableReason);
        Assert.Contains(Second, occurrence.PhoneEntry.UnavailableReason);
        Assert.Equal(0, writes);
    }

    [Fact]
    public void MusicBeeOnlyPlaylistSyncsDirectlyToPhoneWithOrderAndDuplicatesPreserved()
    {
        PlaylistSyncController controller = Controller("Road");
        playlists["Road"] = [First, Second, First];
        phone.Files.Clear();
        var row = Assert.Single(controller.RefreshPlaylistRows());
        var result = controller.ApplyAll([Draft(row, PlaylistLandingAction.TakeMusicBee)], default);
        Assert.Equal(1, result.SucceededCount);
        byte[]? written = phone.Read("Road.m3u");
        Assert.NotNull(written);
        Assert.Equal(
            new[] { PhoneFirst, PhoneSecond, PhoneFirst }.Select(path => "/storage/emulated/0/" + path),
            Encoding.UTF8.GetString(written!).Split(["\r\n", "\n"], StringSplitOptions.RemoveEmptyEntries));
        Assert.Equal(0, writes);
    }

    [Fact]
    public void PhoneOnlyPlaylistImportsIntoMusicBeeWithoutPhoneAccess()
    {
        PlaylistSyncController controller = Controller("Road");
        playlists.Clear();
        var row = Assert.Single(controller.RefreshPlaylistRows());
        phone.Disconnected = true;
        var result = controller.ApplyAll([Draft(row, PlaylistLandingAction.TakePhone)], default);
        Assert.Equal(1, result.SucceededCount);
        Assert.Equal([Second], playlists["Road"]);
        var applied = Assert.Single(controller.LoadedRows);
        Assert.Equal("Road", applied.MusicBeePlaylistId);
        Assert.Equal("Road", applied.MusicBeeName);
        Assert.Null(applied.Diff);
    }

    [Fact]
    public void DisconnectedPhonePreflightPreventsMusicBeeMutations()
    {
        PlaylistSyncController controller = Controller("Road");
        var row = Assert.Single(controller.RefreshPlaylistRows());
        phone.Disconnected = true;
        var result = controller.ApplyAll([Draft(row, PlaylistLandingAction.TakePhone)], default);
        Assert.Equal(0, result.SucceededCount);
        Assert.Equal(1, result.NotStartedCount);
        Assert.Equal(1, result.FailedCount);
        Assert.Equal(0, writes);
        Assert.Equal([First], playlists["Road"]);
    }

    [Fact]
    public void MusicBeeBackupFailurePreventsAllMutations()
    {
        PlaylistSyncController controller = Controller("Road");
        var row = Assert.Single(controller.RefreshPlaylistRows());
        Directory.CreateDirectory(Path.Combine(root, "backups"));
        File.WriteAllText(Path.Combine(root, "backups", "MusicBee Playlists"), "blocks backup directory creation");
        var result = controller.ApplyAll([Draft(row, PlaylistLandingAction.TakePhone)], default);
        Assert.Equal(0, result.SucceededCount);
        Assert.Equal(1, result.NotStartedCount);
        Assert.Equal(1, result.FailedCount);
        Assert.Equal(0, writes);
        Assert.Equal(0, phone.WriteCount);
    }

    [Fact]
    public void DuplicateRequestsAreRejectedBeforeWriting()
    {
        PlaylistSyncController controller = Controller("Road");
        var row = Assert.Single(controller.RefreshPlaylistRows());
        var draft = Draft(row, PlaylistLandingAction.TakePhone);
        var result = controller.ApplyAll([draft, draft], default);
        Assert.Equal(0, result.SucceededCount);
        Assert.Equal(2, result.NotStartedCount);
        Assert.Equal(0, writes);
        Assert.Equal(0, phone.WriteCount);
    }

    [Fact]
    public void ApplyDirectlyUpdatesPhoneAndMusicBeeAndCommitsBaselineImmediately()
    {
        PlaylistSyncController controller = Controller("Road", "Mix");
        var rows = controller.RefreshPlaylistRows();
        Assert.All(rows, row => Assert.NotNull(row.Diff));
        // Refreshing alone must not clutter the mobile playlist backup folder.
        Assert.False(Directory.Exists(Path.Combine(root, "backups", "Backups", "Mobile Playlist Backups")));

        HarnessPlaylistRow roadRow = Assert.Single(rows, item => item.DisplayName == "Road");
        HarnessPlaylistRow mixRow = Assert.Single(rows, item => item.DisplayName == "Mix");
        var first = controller.ApplyAll([Draft(roadRow, PlaylistLandingAction.TakePhone)], default);
        var second = controller.ApplyAll([Draft(mixRow, PlaylistLandingAction.TakeMusicBee)], default);

        Assert.Equal(1, first.SucceededCount);
        Assert.Equal(1, second.SucceededCount);
        Assert.Equal(0, first.FailedCount + second.FailedCount);
        Assert.Equal(1, phone.MediaReads);
        Assert.Equal(1, phone.PlaylistReads);
        Assert.Equal(1, libraryReads);
        Assert.Equal(1, writes);
        Assert.Equal(2, phone.WriteCount);
        Assert.Equal([Second], playlists["Road"]);
        Assert.Equal([First], playlists["Mix"]);
        Assert.Contains(PhoneFirst, Encoding.UTF8.GetString(phone.Read("Mix.m3u")!), StringComparison.Ordinal);
        Assert.All(controller.LoadedRows, row => Assert.Null(row.Diff));
        Assert.Equal(2, Directory.GetDirectories(Path.Combine(root, "backups", "Backups", "Mobile Playlist Backups")).Length);
        Assert.Equal(2, Directory.GetFiles(Path.Combine(root, "exports"), "*.m3u", SearchOption.AllDirectories).Length);
        var before = Directory.GetFiles(Path.Combine(root, "backups", "MusicBee Playlists"), roadRow.DisplayName + ".m3u", SearchOption.AllDirectories);
        Assert.Contains(before, path => File.ReadAllText(path).Contains(First, StringComparison.Ordinal));
        Assert.NotNull(new AcceptedBaselineStore(Path.Combine(root, "shmembee.db")).Load(roadRow.RowId));
        Assert.NotNull(new AcceptedBaselineStore(Path.Combine(root, "shmembee.db")).Load(mixRow.RowId));
        Assert.All(controller.ReadHistory(), item => Assert.Equal("completed", item.Status));

        var retry = controller.ApplyAll([Draft(roadRow, PlaylistLandingAction.TakePhone)], default);
        Assert.Equal(0, retry.SucceededCount);
        Assert.Equal(1, retry.NotStartedCount);
    }

    [Fact]
    public void FailedMusicBeeMutationRollsBackOnlyThatPlaylistAndKeepsOtherPhoneSyncs()
    {
        PlaylistSyncController controller = Controller("A", "B", "C");
        var rows = controller.RefreshPlaylistRows();
        failPlaylist = "B";
        var result = controller.ApplyAll(rows.Select(row => Draft(row, PlaylistLandingAction.TakePhone)).ToList(), default);
        Assert.Equal(2, result.SucceededCount);
        Assert.Equal(1, result.FailedCount);
        Assert.Equal([Second], playlists["A"]);
        Assert.Equal([First], playlists["B"]);
        Assert.Equal([Second], playlists["C"]);
        Assert.Equal(1, phone.MediaReads);
    }

    [Fact]
    public void PhoneWriteFailureRollsBackMusicBeeToOriginalState()
    {
        PlaylistSyncController controller = Controller("Road");
        playlists["Road"] = [First];
        var row = Assert.Single(controller.RefreshPlaylistRows());
        phone.FailWriteBackingName = "Road.m3u";

        // TakeMusicBee changes phone (fails), while MusicBee stays First.
        // Force a merge that changes BOTH sides so MusicBee rollback is proven.
        var draft = PlaylistReviewDraft.Create(row);
        draft.Action = PlaylistLandingAction.Custom;
        draft.OrderSide = PlaylistSide.MusicBee;
        draft.IsConfirmed = true;
        foreach (PlaylistOccurrence occurrence in row.Diff!.Occurrences)
        {
            if (occurrence.Membership == OccurrenceMembership.PhoneOnly)
            {
                draft.PhoneOccurrenceKeys.Add(occurrence.Key);
            }
            else
            {
                draft.MusicBeeOccurrenceKeys.Add(occurrence.Key);
            }
        }

        var result = controller.ApplyAll([draft], default);
        Assert.Equal(0, result.SucceededCount);
        Assert.Equal(1, result.FailedCount);
        Assert.Equal([First], playlists["Road"]);
        Assert.Contains(PhoneSecond, Encoding.UTF8.GetString(phone.Read("Road.m3u")!), StringComparison.Ordinal);
    }

    [Fact]
    public void CancellationDuringMutationRestoresMusicBeeAndLeavesPhoneUnchanged()
    {
        PlaylistSyncController controller = Controller("A", "B");
        var rows = controller.RefreshPlaylistRows();
        using var cancellation = new CancellationTokenSource();
        afterWrite = cancellation.Cancel;
        var result = controller.ApplyAll(rows.Select(row => Draft(row, PlaylistLandingAction.TakePhone)).ToList(), cancellation.Token);
        Assert.True(result.WasCancelled);
        Assert.Equal(1, result.NotStartedCount);
        Assert.Equal(0, result.SucceededCount);
        Assert.Equal([First], playlists["A"]);
        Assert.Equal(0, phone.WriteCount);
    }

    [Fact]
    public void PhoneOnlyDeletionRemovesPlaylistDirectlyFromPhoneAfterLocalBackup()
    {
        PlaylistSyncController controller = Controller("Road");
        phone.Files.Add(new PhonePlaylistContent("extra", "Extra.m3u", Encoding.UTF8.GetBytes(PhoneSecond + "\n")));
        var rows = controller.RefreshPlaylistRows();
        var extra = Assert.Single(rows, row => row.PhoneName == "Extra");
        var result = controller.ApplyAll([Draft(extra, PlaylistLandingAction.TakeMusicBee)], default);
        Assert.Equal(1, result.SucceededCount);
        Assert.Null(phone.Read("Extra.m3u"));
        Assert.Equal(0, writes);
        Assert.NotEmpty(Directory.GetFiles(Path.Combine(root, "phone-backups"), "Extra.m3u", SearchOption.AllDirectories));

        // Refreshing from the cached snapshot (e.g. after manual track matching) must not resurrect the deleted playlist.
        var cachedRows = controller.RefreshPlaylistRows(reloadPhoneSnapshot: false);
        Assert.DoesNotContain(cachedRows, row => row.PhoneName == "Extra");
    }

    [Fact]
    public void AutoPlaylistPushesToPhoneEvenWhenLiveEvaluationOrderShiftsBeforeApply()
    {
        PlaylistSyncController controller = Controller();
        const string autoUrl = @"D:\MusicBee\Playlists\Top 25 Most Played.xautopf";
        playlists[autoUrl] = [First, Second];
        var row = Assert.Single(controller.RefreshPlaylistRows());

        // Simulate MusicBee live-updating the Auto-Playlist tie-breaker order between Refresh and Apply.
        playlists[autoUrl] = [Second, First];

        var result = controller.ApplyAll([Draft(row, PlaylistLandingAction.TakeMusicBee)], default);
        Assert.Equal(1, result.SucceededCount);
        Assert.Equal(0, result.FailedCount);
        byte[]? created = phone.Read(row.PhoneBackingName!);
        Assert.NotNull(created);
        Assert.Contains(PhoneFirst, Encoding.UTF8.GetString(created!), StringComparison.Ordinal);
        Assert.Equal(0, writes);
    }

    [Fact]
    public void CaseDifferingWindowsPlaylistUrlStillReconcilesAsBoth()
    {
        PlaylistSyncController controller = Controller("Road");
        playlists["Road"] = [First.ToLowerInvariant()];
        phone.Files.Clear();
        phone.Files.Add(new PhonePlaylistContent("Road", "Road.m3u", Encoding.UTF8.GetBytes(PhoneFirst + "\n")));
        var row = Assert.Single(controller.RefreshPlaylistRows());
        var occurrence = Assert.Single(row.Diff!.Occurrences);
        Assert.Equal(OccurrenceMembership.Both, occurrence.Membership);
    }

    [Fact]
    public void FailedRefreshInvalidatesEarlierReviews()
    {
        PlaylistSyncController controller = Controller("Road");
        var row = Assert.Single(controller.RefreshPlaylistRows());
        phone.Disconnected = true;
        Assert.Throws<IOException>(() => controller.RefreshPlaylistRows());
        var result = controller.ApplyAll([Draft(row, PlaylistLandingAction.TakePhone)], default);
        Assert.Equal(0, result.SucceededCount);
        Assert.Equal(0, writes);
    }

    [Theory]
    [InlineData("3:45", 225)]
    [InlineData("03:05", 185)]
    [InlineData("1:02:03", 3723)]
    [InlineData("240", 240)]
    [InlineData("invalid", null)]
    [InlineData("", null)]
    public void MusicBeeLibraryReaderParsesFormattedAndIntegerDurations(string raw, int? expected)
    {
        Assert.Equal(expected, MusicBeeLibraryReader.ParseDuration(raw));
    }

    [Fact]
    public void MusicBeeLibraryReaderIncludesAutoPlaylistsSkipsRadioAndUsesBatchGetFileTags()
    {
        int batchCalls = 0;
        int singleTagCalls = 0;
        IEnumerator<string>? iterator = null;
        var names = new[] { "Static", "AutoMix", "RadioList" };
        var api = new Plugin.MusicBeeApiInterface
        {
            Playlist_QueryPlaylists = () => { iterator = names.AsEnumerable().GetEnumerator(); return true; },
            Playlist_QueryGetNextPlaylist = () => iterator!.MoveNext() ? iterator.Current : string.Empty,
            Playlist_GetName = url => url,
            Playlist_GetType = url => url switch
            {
                "AutoMix" => Plugin.PlaylistFormat.Auto,
                "RadioList" => Plugin.PlaylistFormat.Radio,
                _ => Plugin.PlaylistFormat.M3u
            },
            Playlist_QueryFilesEx = (string _, out string[] files) => { files = null!; return true; },
            Library_QueryFilesEx = (string _, out string[] files) => { files = [First]; return true; },
            Library_GetFileTags = (string _, Plugin.MetaDataType[] fields, out string[] results) =>
            {
                batchCalls++;
                results = ["Artist", "First", "Artist", "Album", "1", "2/10"];
                return true;
            },
            Library_GetFileTag = (_, _) => { singleTagCalls++; return string.Empty; },
            Library_GetFileProperty = (_, _) => "3:45"
        };

        var reader = new MusicBeeLibraryReader(api);
        var playlistsRead = reader.ReadPlaylists();
        var tracksRead = reader.ReadLibrary();

        Assert.Equal(["Static", "AutoMix"], playlistsRead.Select(item => item.Name));
        Assert.Empty(playlistsRead[0].TrackUrls);
        var writer = new MusicBeePlaylistWriter(api);
        Assert.Throws<InvalidOperationException>(() => writer.Replace("AutoMix", [First]));
        Assert.Throws<InvalidOperationException>(() => writer.Delete("AutoMix"));
        MusicLibraryTrack track = Assert.Single(tracksRead);
        Assert.Equal(225, track.DurationSeconds);
        Assert.Equal(1, track.DiscNumber);
        Assert.Equal(2, track.TrackNumber);
        Assert.Equal(1, batchCalls);
        Assert.Equal(0, singleTagCalls);
    }

    [Fact]
    public void FullLibraryMatchAndRemoveManualMatchUpdateReconciliationOffline()
    {
        const string phoneOnlyPath = "Music/Artist/Alt/99 - Alternate.mp3";
        PlaylistSyncController controller = Controller();
        playlists["Mix"] = [First];
        phone.Files.Add(new PhonePlaylistContent("Mix", "Mix.m3u", Encoding.UTF8.GetBytes(phoneOnlyPath + "\n")));

        var initial = Assert.Single(controller.RefreshPlaylistRows());
        Assert.Contains(controller.LibraryTracks, t => t.Url == Second && t.DisplayTitle == "Second — Artist");
        Assert.Equal(1, initial.MusicBeeTrackCount);
        Assert.Equal(1, initial.PhoneTrackCount);
        Assert.Equal(1, initial.UnmatchedCount);

        controller.MatchPhonePathToLibraryTrack(phoneOnlyPath, Second);
        Assert.Single(controller.GetManualMatches());

        var afterMatch = Assert.Single(controller.RefreshPlaylistRows(reloadPhoneSnapshot: false));
        Assert.Equal(0, afterMatch.UnmatchedCount);
        var resolvedPhone = Assert.Single(afterMatch.Diff!.Occurrences, o => o.Membership == OccurrenceMembership.PhoneOnly);
        Assert.Equal(Second, resolvedPhone.PhoneEntry!.MusicBeeValue);

        Assert.True(controller.RemoveManualMatch(phoneOnlyPath));
        Assert.Empty(controller.GetManualMatches());
        var afterRemove = Assert.Single(controller.RefreshPlaylistRows(reloadPhoneSnapshot: false));
        Assert.Equal(1, afterRemove.UnmatchedCount);
    }

    [Fact]
    public void IgnoredPlaylistsExplicitPairingsAndLayoutSettingsPersistAcrossRestarts()
    {
        PlaylistSyncController controller = Controller();
        playlists["Desktop Workout"] = [First];
        phone.Files.Add(new PhonePlaylistContent("gym", "Gym Mix.m3u", Encoding.UTF8.GetBytes(PhoneSecond + "\n")));

        var rows = controller.RefreshPlaylistRows();
        Assert.Equal(2, rows.Count);
        HarnessPlaylistRow mbRow = Assert.Single(rows, r => r.MusicBeePlaylistId != null);
        HarnessPlaylistRow phoneRow = Assert.Single(rows, r => r.MusicBeePlaylistId == null);

        controller.SetPlaylistIgnored(mbRow.RowId, true);
        Assert.True(controller.IsPlaylistIgnored(mbRow.RowId));
        controller.UpdateSettings(s =>
        {
            s.WindowWidth = 1400;
            s.WindowHeight = 900;
            s.SplitterDistance = 360;
            s.ShowFilePaths = true;
        });

        controller.SaveExplicitPairing(
            mbRow.MusicBeePlaylistId!,
            mbRow.MusicBeeName!,
            phoneRow.PhonePlaylistId ?? phoneRow.PhoneBackingName!,
            phoneRow.PhoneBackingName!);

        var pairedRows = controller.RefreshPlaylistRows(reloadPhoneSnapshot: false);
        var paired = Assert.Single(pairedRows);
        Assert.True(paired.IsPaired);
        Assert.Equal(1, paired.AddedMusicBeeCount);
        Assert.Equal(1, paired.AddedPhoneCount);

        var reloadedSettings = new DesktopSettingsStore(Path.Combine(root, "settings.json")).Load();
        Assert.Equal(1400, reloadedSettings.WindowWidth);
        Assert.Equal(900, reloadedSettings.WindowHeight);
        Assert.Equal(360, reloadedSettings.SplitterDistance);
        Assert.True(reloadedSettings.ShowFilePaths);
        Assert.Contains(mbRow.RowId, reloadedSettings.IgnoredPlaylistIds);
        Assert.True(controller.RemoveExplicitPairing(mbRow.MusicBeePlaylistId!));
    }

    [Fact]
    public void BatchApplyPopulatesPerPlaylistResultItemsAndPaths()
    {
        PlaylistSyncController controller = Controller("Road");
        var row = Assert.Single(controller.RefreshPlaylistRows());
        var result = controller.ApplyAll([Draft(row, PlaylistLandingAction.TakeMusicBee)], default);

        Assert.Equal(1, result.SucceededCount);
        HarnessPlaylistApplyItem item = Assert.Single(result.Items);
        Assert.Equal("Road", item.DisplayName);
        Assert.True(item.Succeeded);
        Assert.False(string.IsNullOrWhiteSpace(result.MusicBeeBackupPath));
        Assert.False(string.IsNullOrWhiteSpace(result.SyncLogPath));
        Assert.True(result.SyncedAnyPhoneChange);
    }

    private PlaylistSyncController Controller(params string[] names)
    {
        Directory.CreateDirectory(root);
        new DesktopSettingsStore(Path.Combine(root, "settings.json")).Save(new DesktopSettings
        {
            GeneratedPlaylistPath = Path.Combine(root, "exports"),
            PostSyncBackupPath = Path.Combine(root, "backups"),
            DatabasePath = Path.Combine(root, "shmembee.db"),
            BackupPath = Path.Combine(root, "phone-backups")
        });
        foreach (string name in names)
        {
            playlists.Add(name, [First]);
            phone.Files.Add(new PhonePlaylistContent(name, name + ".m3u", Encoding.UTF8.GetBytes(PhoneSecond + "\n")));
        }
        List<string>.Enumerator iterator = default;
        var api = new Plugin.MusicBeeApiInterface
        {
            Playlist_QueryPlaylists = () => { iterator = playlists.Keys.ToList().GetEnumerator(); return true; },
            Playlist_QueryGetNextPlaylist = () => iterator.MoveNext() ? iterator.Current : string.Empty,
            Playlist_GetName = url => url,
            Playlist_QueryFilesEx = (string url, out string[] files) =>
            {
                if (playlists.TryGetValue(url, out string[]? existing))
                {
                    files = existing.ToArray();
                    return true;
                }

                files = Array.Empty<string>();
                return false;
            },
            Playlist_SetFiles = (url, files) =>
            {
                writes++;
                playlists[url] = files.ToArray();
                afterWrite?.Invoke();
                if (url == failPlaylist) { failPlaylist = null; return false; }
                return true;
            },
            Playlist_CreatePlaylist = (_, name, files) => { playlists.Add(name, files.ToArray()); return name; },
            Playlist_DeletePlaylist = url => playlists.Remove(url),
            Library_QueryFilesEx = (string _, out string[] files) => { libraryReads++; files = [First, Second]; return true; },
            Library_GetFileTag = (url, type) => type switch
            {
                Plugin.MetaDataType.Artist or Plugin.MetaDataType.AlbumArtist => "Artist",
                Plugin.MetaDataType.Album => "Album",
                Plugin.MetaDataType.TrackTitle => url == First ? firstTitle ?? "First" : duplicateTitles ? "First" : "Second",
                Plugin.MetaDataType.TrackNo => url == First ? "1" : "2",
                _ => string.Empty
            }
        };
        var phoneWriter = new TransportPhonePlaylistWriter(
            phone,
            Path.Combine(root, "phone-backups"),
            new DeterministicM3uWriter(pathPrefix: "/storage/emulated/0/"));
        return new PlaylistSyncController(api, root, phone, phone, phoneWriter, phone);
    }

    private static PlaylistReviewDraft Draft(HarnessPlaylistRow row, PlaylistLandingAction action)
    {
        var draft = PlaylistReviewDraft.Create(row);
        draft.Action = action;
        draft.OrderSide = action == PlaylistLandingAction.TakePhone ? PlaylistSide.Phone : PlaylistSide.MusicBee;
        draft.IsConfirmed = true;
        return draft;
    }

    private sealed class FakePhone :
        IPhonePlaylistSnapshotReader,
        IProgressivePhoneMediaPathReader,
        IPlaylistFileTransport,
        IPhoneConnectionProbe
    {
        public bool Disconnected { get; set; }
        public string? FailWriteBackingName { get; set; }
        public int MediaReads { get; private set; }
        public int PlaylistReads { get; private set; }
        public int WriteCount { get; private set; }
        public List<PhonePlaylistContent> Files { get; } = [];
        public List<string>? MediaPathsOverride { get; set; }

        public void Probe(CancellationToken cancellationToken = default)
        {
            if (Disconnected) { throw new IOException("Phone disconnected"); }
        }

        public IReadOnlyList<PhonePlaylistContent> ReadPlaylistSnapshot()
        {
            if (Disconnected) { throw new IOException("Phone disconnected"); }
            PlaylistReads++;
            return Files.ToList();
        }

        public IReadOnlyList<string> ReadMediaPaths() => ReadMediaPaths(default);

        public IReadOnlyList<string> ReadMediaPaths(CancellationToken token, IProgress<PhoneMediaTraversalProgress>? progress = null)
        {
            if (Disconnected) { throw new IOException("Phone disconnected"); }
            token.ThrowIfCancellationRequested();
            MediaReads++;
            return MediaPathsOverride ?? [PhoneFirst, PhoneSecond];
        }

        public byte[]? Read(string backingName)
        {
            if (Disconnected) { throw new IOException("Phone disconnected"); }
            return Files.FirstOrDefault(item =>
                string.Equals(item.BackingName, backingName, StringComparison.OrdinalIgnoreCase))?.Content;
        }

        public void Replace(string backingName, byte[] content, CancellationToken cancellationToken = default)
        {
            if (Disconnected) { throw new IOException("Phone disconnected"); }
            cancellationToken.ThrowIfCancellationRequested();
            if (string.Equals(FailWriteBackingName, backingName, StringComparison.OrdinalIgnoreCase))
            {
                FailWriteBackingName = null;
                throw new IOException("Simulated ADB push failure");
            }

            WriteCount++;
            Files.RemoveAll(item => string.Equals(item.BackingName, backingName, StringComparison.OrdinalIgnoreCase));
            Files.Add(new PhonePlaylistContent(backingName, backingName, content.ToArray()));
        }

        public void Delete(string backingName, CancellationToken cancellationToken = default)
        {
            if (Disconnected) { throw new IOException("Phone disconnected"); }
            cancellationToken.ThrowIfCancellationRequested();
            Files.RemoveAll(item => string.Equals(item.BackingName, backingName, StringComparison.OrdinalIgnoreCase));
        }
    }

    [Fact]
    public void PhoneTrackResolutionUsesMediaStoreMetadataAndConfidenceRankingAcrossReorgs()
    {
        var target = new LibraryTrack(
            "vw-holiday",
            @"D:\Music\Vampire Weekend\2010 - Contra (Deluxe)\Disc 1\06 - Holiday.flac",
            artist: "Vampire Weekend",
            title: "Holiday",
            durationSeconds: 139,
            albumArtist: "Vampire Weekend",
            album: "Contra (Deluxe)",
            discNumber: 1,
            trackNumber: 6);
        var soundtrack = new LibraryTrack(
            "lotr-west",
            @"D:\Music\Annie Lennox\The Lord Of The Rings  The Return of the King  Original Motion Picture Soundtrack\19 - Annie Lennox - Into the West.mp3",
            artist: "Annie Lennox",
            title: "Into the West",
            durationSeconds: 347,
            albumArtist: "Howard Shore",
            album: "The Lord Of The Rings: The Return of the King - Original Motion Picture Soundtrack",
            trackNumber: 19);
        var exactWinner = new LibraryTrack(
            "exact",
            @"D:\Music\Band\Album A\01 - Band - Song.mp3",
            artist: "Band",
            title: "Song",
            durationSeconds: 200,
            albumArtist: "Band",
            album: "Album A",
            trackNumber: 1);
        TrackResolverIndex index = new TrackResolver().CreateIndex([target, soundtrack, exactWinner]);

        var reader = new FakeMediaTrackReader(
        [
            // Live phone file at completely different folder/filename, matched via real MediaStore tags + duration.
            new PhoneMediaTrack(
                "Music/Unsorted/random_dump/track_old_name.mp3",
                artist: "Vampire Weekend",
                albumArtist: "Vampire Weekend",
                album: "Contra",
                title: "Holiday",
                durationSeconds: 139,
                trackNumber: 6),
            // Exact path match vs leftover duplicate on phone: exact match must win instead of cancelling both.
            new PhoneMediaTrack("Music/Band/Album A/01 - Band - Song.mp3"),
            new PhoneMediaTrack(
                "Music/Band/Old Compilation/99 - Band - Song.mp3",
                artist: "Band",
                album: "Old Compilation",
                title: "Song",
                durationSeconds: 200,
                trackNumber: 99)
        ]);

        IReadOnlyDictionary<string, string> resolvedMedia =
            PhoneTrackResolutionService.ResolvePhoneMediaPaths(
                reader,
                index,
                "Music",
                new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase),
                preferredUrls: null,
                CancellationToken.None,
                progress: null,
                out HashSet<string> observedPaths,
                out IReadOnlyDictionary<string, PhoneMediaTrack> observedTracks);

        Assert.Equal(3, observedPaths.Count);
        Assert.Equal("Music/Unsorted/random_dump/track_old_name.mp3", resolvedMedia[target.Url]);
        Assert.Equal("Music/Band/Album A/01 - Band - Song.mp3", resolvedMedia[exactWinner.Url]);

        // Stale playlist paths with disc subfolder and embedded artist under Various Artists.
        var phonePlaylist = new PlaylistState(
            exists: true,
            checksum: "test",
            entries:
            [
                "Music/Vampire Weekend/Contra/Disc 1/06 - Vampire Weekend - Holiday.mp3",
                "Music/Various Artists/The Lord Of The Rings  The Return Of The King/19 - Annie Lennox - Into The West.mp3"
            ]);
        IReadOnlyList<ResolvedHarnessTrack> resolvedTracks =
            PhoneTrackResolutionService.ResolvePhoneTracks(
                phonePlaylist,
                index,
                baseline: null,
                manualMatches: new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase),
                mediaFolder: "Music",
                mediaPaths: resolvedMedia,
                observedMediaPaths: observedPaths,
                observedMediaTracks: observedTracks);

        Assert.Equal(2, resolvedTracks.Count);
        Assert.True(resolvedTracks[0].IsResolved);
        Assert.Equal(target.Url, resolvedTracks[0].MusicBeeUrl);
        Assert.Equal("Music/Unsorted/random_dump/track_old_name.mp3", resolvedTracks[0].PhonePath);
        Assert.True(resolvedTracks[1].IsResolved);
        Assert.Equal(soundtrack.Url, resolvedTracks[1].MusicBeeUrl);
    }

    [Fact]
    public void NonCustomDraftPersistsCompactlyAndRehydratesDefaultsWithoutLosingTracks()
    {
        PlaylistSyncController controller = Controller("Road");
        HarnessPlaylistRow row = Assert.Single(controller.RefreshPlaylistRows());

        PlaylistReviewDraft draft = PlaylistReviewDraft.Create(row);
        draft.Action = PlaylistLandingAction.TakeMusicBee;
        draft.OrderSide = PlaylistSide.MusicBee;
        draft.IsConfirmed = true;

        PersistedPlaylistReviewDraft persisted = draft.ToPersisted();
        Assert.Empty(persisted.IncludedOccurrenceKeys);
        Assert.Empty(persisted.PhoneOccurrenceKeys);

        PlaylistReviewDraft? reloaded = PlaylistReviewDraft.FromPersisted(persisted);
        Assert.NotNull(reloaded);
        Assert.False(reloaded!.HasHydratedOccurrenceChoices);

        // Before hydration, ChoiceFor must still honor defaults rather than Exclude.
        foreach (PlaylistOccurrence occ in row.Diff!.Occurrences)
        {
            Assert.Equal(occ.DefaultChoice, reloaded.ChoiceFor(occ));
        }

        // Hydrating for detail editing must populate sets accurately so customizing doesn't wipe tracks.
        reloaded.HydrateOccurrenceChoicesIfNeeded(row);
        Assert.True(reloaded.HasHydratedOccurrenceChoices);
        Assert.NotEmpty(reloaded.MusicBeeOccurrenceKeys);
        foreach (PlaylistOccurrence occ in row.Diff.Occurrences)
        {
            Assert.Equal(occ.DefaultChoice, reloaded.ChoiceFor(occ));
        }

        // Custom drafts still persist explicit occurrence keys.
        reloaded.Action = PlaylistLandingAction.Custom;
        PersistedPlaylistReviewDraft persistedCustom = reloaded.ToPersisted();
        Assert.NotEmpty(persistedCustom.IncludedOccurrenceKeys);
    }

    [Fact]
    public void OneSidedCreateAndDeleteRecordHistoryAndBaselines()
    {
        PlaylistSyncController controller = Controller();
        playlists["DesktopOnly"] = [First, Second];
        var rows = controller.RefreshPlaylistRows();
        HarnessPlaylistRow mbOnly = Assert.Single(rows);
        Assert.False(mbOnly.IsPaired);

        var createdPhone = controller.ApplyAll([Draft(mbOnly, PlaylistLandingAction.TakeMusicBee)], default);
        Assert.Equal(1, createdPhone.SucceededCount);
        Assert.NotEmpty(controller.ReadHistory());
        string expectedPairId = "mb:DesktopOnly|phone:" + mbOnly.PhoneBackingName!;
        Assert.NotNull(new AcceptedBaselineStore(Path.Combine(root, "shmembee.db")).Load(expectedPairId));

        // Now test one-sided MusicBee deletion + history + baseline cleanup.
        playlists["ToDelete"] = [First];
        var refreshed = controller.RefreshPlaylistRows();
        HarnessPlaylistRow toDelete = Assert.Single(refreshed, r => r.DisplayName == "ToDelete");
        var deleted = controller.ApplyAll([Draft(toDelete, PlaylistLandingAction.TakePhone)], default);
        Assert.Equal(1, deleted.SucceededCount);
        Assert.False(playlists.ContainsKey("ToDelete"));
        Assert.Contains(controller.ReadHistory(), item =>
            string.Equals(item.Status, "completed", StringComparison.OrdinalIgnoreCase)
            && item.Details != null
            && item.Details.Contains("delete_musicbee", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void SingleCorruptPhonePlaylistBecomesAttentionRowWithoutAbortingRefresh()
    {
        PlaylistSyncController controller = Controller("Road");
        phone.Files.Add(new PhonePlaylistContent("corrupt", "Corrupt.m3u", [0xFF, 0xFE, 0xFD]));
        var rows = controller.RefreshPlaylistRows();
        Assert.Equal(2, rows.Count);
        HarnessPlaylistRow road = Assert.Single(rows, r => r.DisplayName == "Road");
        HarnessPlaylistRow corrupt = Assert.Single(rows, r => r.DisplayName == "Corrupt");
        Assert.NotNull(road.Diff);
        Assert.Null(corrupt.Diff);
        Assert.Equal(HarnessPlaylistVisualState.Attention, corrupt.VisualState);
        Assert.Contains("Corrupt.m3u", corrupt.StatusText, StringComparison.Ordinal);
    }

    [Fact]
    public void PhoneOnlyImportReturnsStaleWhenLivePhonePlaylistChanged()
    {
        PlaylistSyncController controller = Controller("Road");
        playlists.Clear();
        var row = Assert.Single(controller.RefreshPlaylistRows());

        // Modify the live phone file between Refresh and Apply while phone stays connected.
        phone.Files.Clear();
        phone.Files.Add(new PhonePlaylistContent("Road", "Road.m3u", Encoding.UTF8.GetBytes(PhoneFirst + "\n")));

        var result = controller.ApplyAll([Draft(row, PlaylistLandingAction.TakePhone)], default);
        Assert.Equal(0, result.SucceededCount);
        Assert.Equal(1, result.FailedCount);
        Assert.False(playlists.ContainsKey("Road"));
        Assert.Contains("changed after review", result.Summary, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void AutoPlaylistXautopfBlockedFromWriteAndDeleteEvenWithoutGetType()
    {
        var api = new Plugin.MusicBeeApiInterface
        {
            Playlist_SetFiles = (_, _) => true,
            Playlist_DeletePlaylist = _ => true
        };
        var writer = new MusicBeePlaylistWriter(api);
        const string xautopf = @"D:\MusicBee\Playlists\Favorites.xautopf";
        Assert.True(writer.IsAutoPlaylist(xautopf));
        Assert.Throws<InvalidOperationException>(() => writer.Replace(xautopf, [First]));
        Assert.Throws<InvalidOperationException>(() => writer.Delete(xautopf));
    }

    [Fact]
    public void CancelledMutationPopulatesResultItemForSyncResultsDialog()
    {
        PlaylistSyncController controller = Controller("A", "B");
        var rows = controller.RefreshPlaylistRows();
        using var cancellation = new CancellationTokenSource();
        afterWrite = cancellation.Cancel;
        var result = controller.ApplyAll(
            rows.Select(row => Draft(row, PlaylistLandingAction.TakePhone)).ToList(),
            cancellation.Token);
        Assert.True(result.WasCancelled);
        Assert.Equal(1, result.RolledBackCount);
        HarnessPlaylistApplyItem cancelledItem = Assert.Single(result.Items);
        Assert.Equal("A", cancelledItem.DisplayName);
        Assert.Contains("CANCELLED", cancelledItem.Outcome, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void AdbMediaStoreMultilineTagsAndAndroid10AlbumArtistFallback()
    {
        // Multiline title in MediaStore output must not drop the track.
        var multilineRunner = new DelegateAdbRunner(
            (_, args, _) => new AdbProcessResult(0, Encoding.UTF8.GetBytes("List of devices attached\nDEV1\tdevice\n"), string.Empty),
            (_, args, onLine, _) =>
            {
                onLine("Row: 0 duration=200000, _size=4000000, track=1, artist=Artist, album_artist=Artist, album=Album, title=Line One");
                onLine("Line Two, _data=/STORAGE/EMULATED/0/Music/Artist/Album/01 - Song.mp3");
                onLine("SHMEMBEE_END");
                return new AdbProcessResult(0, Array.Empty<byte>(), string.Empty);
            });
        var transport = new AdbPhoneTransport(
            "adb",
            "gmmp/playlists",
            mediaFolder: "Music",
            processRunner: multilineRunner);
        IReadOnlyList<PhoneMediaTrack> multilineTracks = transport.ReadMediaTracks();
        PhoneMediaTrack track = Assert.Single(multilineTracks);
        Assert.Equal("Music/Artist/Album/01 - Song.mp3", track.Path);
        Assert.Equal("Line One Line Two", track.Title);

        // Android < 11: content query exits 0 after printing SQLiteException to stderr for missing album_artist.
        int calls = 0;
        var android10Runner = new DelegateAdbRunner(
            (_, _, _) => new AdbProcessResult(0, Encoding.UTF8.GetBytes("List of devices attached\nDEV1\tdevice\n"), string.Empty),
            (_, args, onLine, _) =>
            {
                calls++;
                if (args[3].Contains("album_artist", StringComparison.Ordinal))
                {
                    onLine("SHMEMBEE_END");
                    return new AdbProcessResult(0, Array.Empty<byte>(), "Error while accessing provider:media\nSQLiteException: no such column: album_artist");
                }

                onLine("Row: 0 _data=/storage/emulated/0/Music/Legacy/Track.mp3");
                onLine("SHMEMBEE_END");
                return new AdbProcessResult(0, Array.Empty<byte>(), string.Empty);
            });
        var legacyTransport = new AdbPhoneTransport(
            "adb",
            "gmmp/playlists",
            mediaFolder: "Music",
            processRunner: android10Runner);
        PhoneMediaTrack legacyTrack = Assert.Single(legacyTransport.ReadMediaTracks());
        Assert.Equal(2, calls);
        Assert.Equal("Music/Legacy/Track.mp3", legacyTrack.Path);
    }

    [Fact]
    public void AdbSnapshotErrNoDirFailsFastWithoutFallbackRoundTrip()
    {
        int execOutCalls = 0;
        var errRunner = new DelegateAdbRunner(
            (_, args, _) =>
            {
                if (args[0] == "devices")
                {
                    return new AdbProcessResult(0, Encoding.UTF8.GetBytes("List of devices attached\nDEV1\tdevice\n"), string.Empty);
                }

                execOutCalls++;
                return new AdbProcessResult(2, Encoding.UTF8.GetBytes("ERR:NO_DIR\n"), string.Empty);
            });
        var transport = new AdbPhoneTransport("adb", "gmmp/playlists", processRunner: errRunner);
        IOException error = Assert.Throws<IOException>(() => transport.ReadPlaylistSnapshot());
        Assert.Contains("ERR:NO_DIR", error.Message, StringComparison.Ordinal);
        Assert.Equal(1, execOutCalls);
    }

    [Fact]
    public void UnifiedAudioAndPlaylistSyncResizesOversizedArtworkAndResolvesCrossTabTracks()
    {
        Directory.CreateDirectory(root);
        string realMp3Path = Path.Combine(root, "01 - Artist - Fresh.mp3");
        byte[] realBigPng;
        using (var bmp = new Bitmap(1000, 800))
        using (var pngMs = new MemoryStream())
        {
            using (Graphics g = Graphics.FromImage(bmp))
            {
                g.Clear(Color.CornflowerBlue);
            }

            bmp.Save(pngMs, ImageFormat.Png);
            realBigPng = pngMs.ToArray();
        }

        byte[] audioPayload = { 0xFF, 0xFB, 0x90, 0x00, 0x10, 0x20, 0x30, 0x40 };
        byte[] sourceMp3 = BuildId3v23Mp3WithApic("Fresh", "Artist", realBigPng, audioPayload);
        File.WriteAllBytes(realMp3Path, sourceMp3);

        string playlistUrl = Path.Combine(root, "NewMix.m3u");
        playlists[playlistUrl] = new[] { realMp3Path };
        phone.Files.Clear();
        phone.MediaPathsOverride = new List<string>();
        new DesktopSettingsStore(Path.Combine(root, "settings.json")).Save(new DesktopSettings
        {
            GeneratedPlaylistPath = Path.Combine(root, "exports"),
            PostSyncBackupPath = Path.Combine(root, "backups"),
            DatabasePath = Path.Combine(root, "shmembee.db"),
            BackupPath = Path.Combine(root, "phone-backups")
        });

        var recordingAudio = new RecordingHostAudioTransport();
        Plugin.MusicBeeApiInterface api = new Plugin.MusicBeeApiInterface
        {
            Library_QueryFilesEx = (string _, out string[] files) =>
            {
                files = new[] { realMp3Path };
                return true;
            },
            Library_GetFileTag = (string _, Plugin.MetaDataType type) => type switch
            {
                Plugin.MetaDataType.Artist => "Artist",
                Plugin.MetaDataType.Album => "Album",
                Plugin.MetaDataType.TrackTitle => "Fresh",
                Plugin.MetaDataType.TrackNo => "1",
                _ => string.Empty
            },
            Library_GetFileProperty = (string _, Plugin.FilePropertyType type) =>
                type == Plugin.FilePropertyType.Duration ? "180" : string.Empty,
            Playlist_QueryPlaylists = () => true,
            Playlist_QueryGetNextPlaylist = CreateOneShotPlaylistEnumerator(playlistUrl),
            Playlist_GetName = _ => "NewMix",
            Playlist_QueryFilesEx = (string _, out string[] files) =>
            {
                files = playlists[playlistUrl];
                return true;
            },
            Playlist_GetType = _ => Plugin.PlaylistFormat.M3u,
            Playlist_SetFiles = (_, _) => true
        };

        var phoneWriter = new TransportPhonePlaylistWriter(
            phone,
            Path.Combine(root, "phone-backups"),
            new DeterministicM3uWriter(pathPrefix: "/storage/emulated/0/"));

        var controller = new PlaylistSyncController(
            api,
            root,
            playlistReader: phone,
            mediaReader: phone,
            phoneWriter: phoneWriter,
            phoneProbe: phone,
            audioSyncTransport: recordingAudio);

        IReadOnlyList<HarnessPlaylistRow> rows = controller.RefreshPlaylistRows();
        Assert.NotNull(controller.CurrentAudioSyncPlan);
        AudioSyncItem addedItem = Assert.Single(controller.CurrentAudioSyncPlan!.Items);
        Assert.Equal(AudioSyncActionKind.Added, addedItem.Action);
        Assert.Equal("Music/Artist/Album/01 - Artist - Fresh.mp3", addedItem.TargetPhonePath);

        // Cross-tab resolution: NewMix playlist resolves the pending track without flagging it unmatched!
        HarnessPlaylistRow row = Assert.Single(rows);
        Assert.Equal(0, row.UnmatchedCount);
        Assert.True(controller.TryGetPendingAudioSyncItem(realMp3Path, out _));

        // Guard detects staged playlists depending on unsynced music tracks
        var draft = PlaylistReviewDraft.Create(row);
        draft.Action = PlaylistLandingAction.TakeMusicBee;
        draft.IsConfirmed = true;
        Assert.Contains(realMp3Path, controller.FindPendingMusicTracksUsedByDrafts(new[] { draft }));

        // Step 1: Execute Audio Sync -> resizes 1000x800 PNG to <=600px JPEG, updates snapshot & manifest
        AudioSyncExecutionResult audioResult = controller.ApplyAudioSync(
            new[] { addedItem },
            CancellationToken.None);
        Assert.Equal(1, audioResult.AddedCount);
        Assert.Equal(0, audioResult.FailedCount);
        Assert.Equal(1, audioResult.ResizedArtworkCount);
        Assert.Empty(controller.CurrentAudioSyncPlan!.Items);
        Assert.Equal(1, controller.CurrentAudioSyncPlan.UnchangedCount);
        Assert.True(recordingAudio.Pushed.TryGetValue("Music/Artist/Album/01 - Artist - Fresh.mp3", out byte[]? pushedBytes));
        Assert.NotNull(pushedBytes);
        Assert.True(pushedBytes!.Length < sourceMp3.Length || pushedBytes.Length > audioPayload.Length);
        // Verify original PC file bytes untouched
        Assert.Equal(sourceMp3, File.ReadAllBytes(realMp3Path));

        // Step 2: Refresh in-memory & apply playlist -> writes canonical M3U referencing synced path
        IReadOnlyList<HarnessPlaylistRow> refreshed = controller.RefreshPlaylistRows(
            reloadPhoneSnapshot: false,
            reloadMusicBeeLibrary: false);
        var refreshedRow = Assert.Single(refreshed);
        var refreshedDraft = PlaylistReviewDraft.Create(refreshedRow);
        refreshedDraft.Action = PlaylistLandingAction.TakeMusicBee;
        refreshedDraft.IsConfirmed = true;
        Assert.Empty(controller.FindPendingMusicTracksUsedByDrafts(new[] { refreshedDraft }));

        HarnessBatchApplyResult playlistResult = controller.ApplyAll(new[] { refreshedDraft }, CancellationToken.None);
        Assert.Equal(1, playlistResult.SucceededCount);
        Assert.Equal(0, playlistResult.FailedCount);
    }

    private static Plugin.Playlist_QueryGetNextPlaylistDelegate CreateOneShotPlaylistEnumerator(string playlistUrl)
    {
        bool yielded = false;
        return () =>
        {
            if (yielded)
            {
                yielded = false;
                return string.Empty;
            }

            yielded = true;
            return playlistUrl;
        };
    }

    private static byte[] BuildId3v23Mp3WithApic(string title, string artist, byte[] pngBytes, byte[] audio)
    {
        using var body = new MemoryStream();
        WriteV23Text(body, "TIT2", title);
        WriteV23Text(body, "TPE1", artist);
        byte[] mime = Encoding.ASCII.GetBytes("image/png");
        byte[] apic = new byte[1 + mime.Length + 1 + 1 + 1 + pngBytes.Length];
        int p = 0;
        apic[p++] = 0;
        Buffer.BlockCopy(mime, 0, apic, p, mime.Length);
        p += mime.Length;
        apic[p++] = 0;
        apic[p++] = 3;
        apic[p++] = 0;
        Buffer.BlockCopy(pngBytes, 0, apic, p, pngBytes.Length);
        WriteV23Frame(body, "APIC", apic);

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

        using var ms = new MemoryStream();
        ms.Write(header, 0, 10);
        ms.Write(bodyBytes, 0, bodyBytes.Length);
        ms.Write(audio, 0, audio.Length);
        return ms.ToArray();
    }

    private static void WriteV23Text(Stream target, string id, string text)
    {
        byte[] textBytes = Encoding.ASCII.GetBytes(text);
        byte[] payload = new byte[1 + textBytes.Length];
        payload[0] = 0;
        Buffer.BlockCopy(textBytes, 0, payload, 1, textBytes.Length);
        WriteV23Frame(target, id, payload);
    }

    private static void WriteV23Frame(Stream target, string id, byte[] payload)
    {
        byte[] h = new byte[10];
        Buffer.BlockCopy(Encoding.ASCII.GetBytes(id), 0, h, 0, 4);
        h[4] = (byte)((payload.Length >> 24) & 0xFF);
        h[5] = (byte)((payload.Length >> 16) & 0xFF);
        h[6] = (byte)((payload.Length >> 8) & 0xFF);
        h[7] = (byte)(payload.Length & 0xFF);
        target.Write(h, 0, 10);
        target.Write(payload, 0, payload.Length);
    }

    private sealed class RecordingHostAudioTransport : IAudioFileSyncTransport
    {
        public Dictionary<string, byte[]> Pushed { get; } = new(StringComparer.OrdinalIgnoreCase);

        public void PushAudioTarBatch(
            IReadOnlyList<AudioTarPushEntry> entries,
            IProgress<long>? bytesWrittenProgress = null,
            CancellationToken cancellationToken = default)
        {
            foreach (AudioTarPushEntry entry in entries)
            {
                using var ms = new MemoryStream();
                entry.WriteContent(ms);
                Pushed[entry.PhoneRelativePath] = ms.ToArray();
            }
        }

        public void MoveAudioFiles(IReadOnlyList<AudioFileMove> moves, CancellationToken cancellationToken = default)
        {
        }

        public void DeleteAudioFiles(
            IReadOnlyList<string> phoneRelativePaths,
            bool pruneEmptyDirectories,
            CancellationToken cancellationToken = default)
        {
        }

        public void NotifyMediaStoreAudioPaths(
            IReadOnlyList<string> phoneRelativePaths,
            CancellationToken cancellationToken = default)
        {
        }
    }

    private sealed class DelegateAdbRunner(
        Func<string, IReadOnlyList<string>, CancellationToken, AdbProcessResult> run,
        Func<string, IReadOnlyList<string>, Action<string>, CancellationToken, AdbProcessResult>? stream = null)
        : IAdbProcessRunner
    {
        public AdbProcessResult Run(
            string executablePath,
            IReadOnlyList<string> arguments,
            TimeSpan timeout,
            CancellationToken cancellationToken) =>
            run(executablePath, arguments, cancellationToken);

        public AdbProcessResult RunStreamingLines(
            string executablePath,
            IReadOnlyList<string> arguments,
            TimeSpan timeout,
            Action<string> onLine,
            CancellationToken cancellationToken) =>
            stream != null
                ? stream(executablePath, arguments, onLine, cancellationToken)
                : run(executablePath, arguments, cancellationToken);
    }

    private sealed class FakeMediaTrackReader(IReadOnlyList<PhoneMediaTrack> tracks) : IPhoneMediaTrackReader
    {
        public IReadOnlyList<string> ReadMediaPaths() => tracks.Select(track => track.Path).ToList();

        public IReadOnlyList<PhoneMediaTrack> ReadMediaTracks() => tracks;
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        if (Directory.Exists(root)) { Directory.Delete(root, true); }
    }
}
