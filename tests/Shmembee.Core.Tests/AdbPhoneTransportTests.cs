using System.Text;
using Shmembee.Application.Ports;
using Shmembee.Application.Synchronization;
using Shmembee.Infrastructure.Playlists;
using Shmembee.Windows;

namespace Shmembee.Core.Tests;

public sealed class AdbPhoneTransportTests : IDisposable
{
    private readonly string root = Path.Combine(
        Path.GetTempPath(),
        "shmembee-adb-tests-" + Guid.NewGuid().ToString("N"));

    [Fact]
    public void ResolveDeviceSerialSelectsSingleConnectedDeviceAndReportsClearErrors()
    {
        var readyRunner = new FakeAdbRunner((_, args, _) =>
        {
            Assert.Equal(["devices", "-l"], args);
            return TextResult(
                0,
                "* daemon started successfully\n"
                + "List of devices attached\n"
                + "R5CX61K3EDV            device product:e3qsqw model:SM_S928U transport_id:1\n");
        });
        var readyTransport = CreateTransport(readyRunner);
        Assert.Equal("R5CX61K3EDV", readyTransport.ResolveDeviceSerial());

        var unauthorizedRunner = new FakeAdbRunner((_, _, _) => TextResult(
            0,
            "List of devices attached\nR5CX61K3EDV\tunauthorized\n"));
        IOException authError = Assert.Throws<IOException>(() => CreateTransport(unauthorizedRunner).ResolveDeviceSerial());
        Assert.Contains("Always allow from this computer", authError.Message, StringComparison.Ordinal);

        var authorizingRunner = new FakeAdbRunner((_, _, _) => TextResult(
            0,
            "List of devices attached\nR5CX61K3EDV\tauthorizing\n"));
        IOException authorizingError = Assert.Throws<IOException>(() => CreateTransport(authorizingRunner).ResolveDeviceSerial());
        Assert.Contains("authorization", authorizingError.Message, StringComparison.Ordinal);

        var offlineRunner = new FakeAdbRunner((_, _, _) => TextResult(
            0,
            "List of devices attached\nR5CX61K3EDV\toffline\n"));
        IOException offlineError = Assert.Throws<IOException>(() => CreateTransport(offlineRunner).ResolveDeviceSerial());
        Assert.Contains("offline", offlineError.Message, StringComparison.Ordinal);

        var emptyRunner = new FakeAdbRunner((_, _, _) => TextResult(0, "List of devices attached\n\n"));
        IOException emptyError = Assert.Throws<IOException>(() => CreateTransport(emptyRunner).ResolveDeviceSerial());
        Assert.Contains("No Android device", emptyError.Message, StringComparison.Ordinal);

        var multiRunner = new FakeAdbRunner((_, _, _) => TextResult(
            0,
            "List of devices attached\nSERIAL1\tdevice\nSERIAL2\tdevice\n"));
        IOException multiError = Assert.Throws<IOException>(() => CreateTransport(multiRunner).ResolveDeviceSerial());
        Assert.Contains("Multiple Android devices", multiError.Message, StringComparison.Ordinal);
        Assert.Equal("SERIAL2", CreateTransport(multiRunner, serial: "SERIAL2").ResolveDeviceSerial());

        int attempts = 0;
        var retryRunner = new FakeAdbRunner((_, _, _) =>
        {
            attempts++;
            return attempts == 1
                ? TextResult(1, string.Empty, "adb.exe: failed to check server version: protocol fault (couldn't read status): connection reset")
                : SingleDevice();
        });
        Assert.Equal("R5CX61K3EDV", CreateTransport(retryRunner).ResolveDeviceSerial());
        Assert.Equal(2, attempts);
    }

    [Fact]
    public void ReadPlaylistSnapshotParsesFramedUtf8PlaylistsAndRejectsTruncatedStreams()
    {
        byte[] roadBytes = Encoding.UTF8.GetBytes("/storage/emulated/0/Music/日本語/Café.mp3\r\n");
        byte[] mixBytes = Encoding.UTF8.GetBytes("/storage/emulated/0/Music/Track.flac\n");
        byte[] frame = BuildSnapshotFrame(
            ("Road.m3u", roadBytes),
            ("日本語 Mix.m3u8", mixBytes),
            ("notes.txt", Encoding.UTF8.GetBytes("ignored")));

        var runner = new FakeAdbRunner((_, args, _) =>
        {
            if (args[0] == "devices")
            {
                return SingleDevice();
            }

            Assert.Equal("-s", args[0]);
            Assert.Equal("R5CX61K3EDV", args[1]);
            Assert.Equal("exec-out", args[2]);
            return new AdbProcessResult(0, frame, string.Empty);
        });

        IReadOnlyList<PhonePlaylistContent> snapshot = CreateTransport(runner).ReadPlaylistSnapshot();
        Assert.Equal(2, snapshot.Count);
        Assert.Equal("Road.m3u", snapshot[0].BackingName);
        Assert.Equal(roadBytes, snapshot[0].Content);
        Assert.Equal("日本語 Mix.m3u8", snapshot[1].BackingName);
        Assert.Equal(mixBytes, snapshot[1].Content);

        byte[] truncated = frame.Take(frame.Length - 6).ToArray();
        Assert.Throws<IOException>(() =>
            AdbPhoneTransport.ParsePlaylistSnapshot(truncated, "/storage/emulated/0/gmmp/playlists"));
    }

    [Fact]
    public void ReadMediaPathsUsesFastMediaStoreQueryAndFallsBackToFind()
    {
        // Fast path: MediaStore content query returns audio paths directly.
        var mediaStoreRunner = new FakeAdbRunner(
            (_, _, _) => SingleDevice(),
            (_, args, onLine, _) =>
            {
                Assert.Equal("exec-out", args[2]);
                Assert.Contains("content query --uri content://media/external/audio/media", args[3], StringComparison.Ordinal);
                onLine("Row: 0 _data=/storage/emulated/0/Music/Artist/Album: Special/01 - 言ノ葉.mp3");
                onLine("Row: 1 _data=/storage/emulated/0/Music/Artist/Album/02 - Café.flac");
                onLine("Row: 2 _data=/storage/emulated/0/Notifications/beep.ogg");
                onLine("SHMEMBEE_END");
                return new AdbProcessResult(0, Array.Empty<byte>(), string.Empty);
            });

        var reported = new List<PhoneMediaTraversalProgress>();
        IReadOnlyList<string> fastPaths = CreateTransport(mediaStoreRunner).ReadMediaPaths(
            CancellationToken.None,
            new ProgressCapture<PhoneMediaTraversalProgress>(reported.Add));

        Assert.Equal(
            [
                "Music/Artist/Album: Special/01 - 言ノ葉.mp3",
                "Music/Artist/Album/02 - Café.flac"
            ],
            fastPaths);
        Assert.True(reported.Count >= 2);
        Assert.Equal(2, reported[^1].MediaFilesFound);

        // Fallback path: MediaStore returns no rows -> falls back to filesystem find.
        int streamCalls = 0;
        var fallbackRunner = new FakeAdbRunner(
            (_, _, _) => SingleDevice(),
            (_, args, onLine, _) =>
            {
                streamCalls++;
                if (args[3].Contains("content query", StringComparison.Ordinal))
                {
                    onLine("No result found.");
                    onLine("SHMEMBEE_END");
                    return new AdbProcessResult(0, Array.Empty<byte>(), string.Empty);
                }

                Assert.Contains("find ", args[3], StringComparison.Ordinal);
                onLine("/storage/emulated/0/Music/Artist/Album/03 - Unindexed.mp3");
                onLine("SHMEMBEE_END");
                return new AdbProcessResult(0, Array.Empty<byte>(), string.Empty);
            });

        Assert.Equal(
            ["Music/Artist/Album/03 - Unindexed.mp3"],
            CreateTransport(fallbackRunner).ReadMediaPaths());
        Assert.Equal(2, streamCalls);

        // Incomplete fallback scan without SHMEMBEE_END must throw.
        var incompleteRunner = new FakeAdbRunner(
            (_, _, _) => SingleDevice(),
            (_, args, onLine, _) =>
            {
                if (args[3].Contains("content query", StringComparison.Ordinal))
                {
                    return new AdbProcessResult(1, Array.Empty<byte>(), "error");
                }

                onLine("/storage/emulated/0/Music/Artist/01.mp3");
                return new AdbProcessResult(0, Array.Empty<byte>(), string.Empty);
            });
        Assert.Throws<IOException>(() => CreateTransport(incompleteRunner).ReadMediaPaths());
    }

    [Fact]
    public void ReadMediaTracksParsesRichMediaStoreMetadataAndFallsBackOnColumnError()
    {
        var richRunner = new FakeAdbRunner(
            (_, _, _) => SingleDevice(),
            (_, args, onLine, _) =>
            {
                Assert.Contains("duration:_size:date_modified:track:artist:album_artist:album:title:_data", args[3], StringComparison.Ordinal);
                onLine("Row: 0 duration=251693, _size=5769180, track=2005, artist=Earth, Wind & Fire, album_artist=<unknown>, album=Best Of, Vol. 1, title=September, Part 1, _data=/storage/emulated/0/Music/Earth, Wind & Fire/Best Of/2-05 - September.mp3");
                onLine("Row: 1 duration=138792, _size=3200100, track=NULL, artist=Vampire Weekend, album_artist=Vampire Weekend, album=Contra, title=Holiday, _data=/storage/emulated/0/Music/Vampire Weekend/Contra/Holiday.mp3");
                onLine("Row: 2 duration=180400, _size=4000000, track=8, artist=NULL, album_artist=NULL, album=NULL, title=NULL, _data=/storage/emulated/0/Music/Solo/08 - Solo.mp3");
                onLine("SHMEMBEE_END");
                return new AdbProcessResult(0, Array.Empty<byte>(), string.Empty);
            });

        IReadOnlyList<PhoneMediaTrack> tracks = CreateTransport(richRunner).ReadMediaTracks();
        Assert.Equal(3, tracks.Count);

        Assert.Equal("Music/Earth, Wind & Fire/Best Of/2-05 - September.mp3", tracks[0].Path);
        Assert.Equal("Earth, Wind & Fire", tracks[0].Artist);
        Assert.Null(tracks[0].AlbumArtist);
        Assert.Equal("Best Of, Vol. 1", tracks[0].Album);
        Assert.Equal("September, Part 1", tracks[0].Title);
        Assert.Equal(252, tracks[0].DurationSeconds);
        Assert.Equal(2, tracks[0].DiscNumber);
        Assert.Equal(5, tracks[0].TrackNumber);
        Assert.Equal(5769180L, tracks[0].SizeBytes);

        Assert.Equal("Vampire Weekend", tracks[1].Artist);
        Assert.Equal("Vampire Weekend", tracks[1].AlbumArtist);
        Assert.Equal(139, tracks[1].DurationSeconds);
        Assert.Null(tracks[1].DiscNumber);
        Assert.Null(tracks[1].TrackNumber);

        Assert.Null(tracks[2].Artist);
        Assert.Null(tracks[2].DiscNumber);
        Assert.Equal(8, tracks[2].TrackNumber);
        Assert.Equal(180, tracks[2].DurationSeconds);

        // If full projection fails (e.g., older Android missing album_artist), retry _data-only MediaStore query.
        int calls = 0;
        var columnErrorRunner = new FakeAdbRunner(
            (_, _, _) => SingleDevice(),
            (_, args, onLine, _) =>
            {
                calls++;
                if (args[3].Contains("album_artist", StringComparison.Ordinal))
                {
                    return new AdbProcessResult(1, Array.Empty<byte>(), "no such column: album_artist");
                }

                onLine("Row: 0 _data=/storage/emulated/0/Music/Legacy/01 - Song.mp3");
                onLine("SHMEMBEE_END");
                return new AdbProcessResult(0, Array.Empty<byte>(), string.Empty);
            });

        IReadOnlyList<PhoneMediaTrack> fallbackTracks = CreateTransport(columnErrorRunner).ReadMediaTracks();
        Assert.Equal(2, calls);
        PhoneMediaTrack single = Assert.Single(fallbackTracks);
        Assert.Equal("Music/Legacy/01 - Song.mp3", single.Path);
        Assert.False(single.HasAudioMetadata);
    }

    [Fact]
    public void ReadHandlesExistingMissingAndCorruptedFrames()
    {
        byte[] content = Encoding.UTF8.GetBytes("/storage/emulated/0/Music/Track.mp3\n");
        var runner = new FakeAdbRunner((_, args, _) =>
        {
            if (args[0] == "devices")
            {
                return SingleDevice();
            }

            string script = args[^1];
            if (script.Contains("Missing.m3u", StringComparison.Ordinal))
            {
                return TextResult(0, "MISSING\n");
            }

            using var stream = new MemoryStream();
            byte[] header = Encoding.UTF8.GetBytes($"EXISTS\n{content.Length}\n");
            stream.Write(header, 0, header.Length);
            stream.Write(content, 0, content.Length);
            return new AdbProcessResult(0, stream.ToArray(), string.Empty);
        });

        AdbPhoneTransport transport = CreateTransport(runner);
        Assert.Equal(content, transport.Read("Road.m3u"));
        Assert.Null(transport.Read("Missing.m3u"));
        Assert.Throws<IOException>(() =>
            AdbPhoneTransport.ParseSingleFileRead(Encoding.UTF8.GetBytes("ERR:NO_DIR\n"), "Road.m3u"));
        Assert.Throws<IOException>(() =>
            AdbPhoneTransport.ParseSingleFileRead(Encoding.UTF8.GetBytes("EXISTS\n99\nabc"), "Road.m3u"));
    }

    [Fact]
    public void ReadPlaylistSnapshotRejectsCaseCollidingNamesAndReservedDeviceNamesFailValidation()
    {
        byte[] content = Encoding.UTF8.GetBytes("/storage/emulated/0/Music/Track.mp3\n");
        byte[] duplicateFrame = BuildSnapshotFrame(
            ("Road.m3u", content),
            ("road.m3u", content));
        Assert.Throws<IOException>(() =>
            AdbPhoneTransport.ParsePlaylistSnapshot(duplicateFrame, "/storage/emulated/0/gmmp/playlists"));

        var store = new InMemoryTransport();
        var writer = new TransportPhonePlaylistWriter(store, Path.Combine(root, "reserved-backups"));
        Assert.Throws<ArgumentException>(() => writer.Read("CON.2024.m3u"));
        Assert.Throws<ArgumentException>(() => writer.Read("NUL .m3u"));
        Assert.Throws<ArgumentException>(() => writer.Read(".m3u"));
    }

    [Fact]
    public void ParseTarPlaylistArchiveHandlesRegularUtf8AndPaxLongNamesAndRejectsTruncatedArchives()
    {
        byte[] firstBytes = Encoding.UTF8.GetBytes("/storage/emulated/0/Music/Track1.mp3\n");
        string longName = new string('あ', 40) + " - Driving.m3u";
        byte[] secondBytes = Encoding.UTF8.GetBytes("/storage/emulated/0/Music/Track2.mp3\n");

        byte[] tar = BuildTarArchive(
            ("- Driving.m3u", firstBytes, false),
            (longName, secondBytes, true));

        IReadOnlyList<PhonePlaylistContent> parsed = AdbPhoneTransport.ParseTarPlaylistArchive(
            tar,
            0,
            "/storage/emulated/0/gmmp/playlists");
        Assert.Equal(2, parsed.Count);
        Assert.Equal("- Driving.m3u", parsed[0].BackingName);
        Assert.Equal(firstBytes, parsed[0].Content);
        Assert.Equal(longName, parsed[1].BackingName);
        Assert.Equal(secondBytes, parsed[1].Content);

        // Truncated archive missing end-of-archive zero blocks must throw.
        byte[] truncated = tar.Take(tar.Length - 1024).ToArray();
        Assert.Throws<IOException>(() =>
            AdbPhoneTransport.ParseTarPlaylistArchive(truncated, 0, "/storage/emulated/0/gmmp/playlists"));
    }

    private static byte[] BuildTarArchive(params (string Name, byte[] Bytes, bool UsePax)[] entries)
    {
        using var stream = new MemoryStream();
        foreach ((string name, byte[] content, bool usePax) in entries)
        {
            if (usePax)
            {
                string body = $"path={name}\n";
                int totalLen = Encoding.UTF8.GetByteCount(body) + 4;
                string paxRecord = $"{totalLen} {body}";
                while (Encoding.UTF8.GetByteCount(paxRecord) != totalLen)
                {
                    totalLen = Encoding.UTF8.GetByteCount(paxRecord);
                    paxRecord = $"{totalLen} {body}";
                }

                byte[] paxBytes = Encoding.UTF8.GetBytes(paxRecord);
                WriteTarEntry(stream, "PaxHeader", (byte)'x', paxBytes);
                WriteTarEntry(stream, "truncated-placeholder", (byte)'0', content);
            }
            else
            {
                WriteTarEntry(stream, name, (byte)'0', content);
            }
        }

        stream.Write(new byte[1024], 0, 1024);
        return stream.ToArray();
    }

    private static void WriteTarEntry(Stream stream, string name, byte typeFlag, byte[] content)
    {
        var header = new byte[512];
        byte[] nameBytes = Encoding.UTF8.GetBytes(name);
        Buffer.BlockCopy(nameBytes, 0, header, 0, Math.Min(100, nameBytes.Length));
        byte[] sizeBytes = Encoding.ASCII.GetBytes(Convert.ToString(content.Length, 8).PadLeft(11, '0'));
        Buffer.BlockCopy(sizeBytes, 0, header, 124, sizeBytes.Length);
        header[156] = typeFlag;
        stream.Write(header, 0, 512);
        stream.Write(content, 0, content.Length);
        int remainder = content.Length % 512;
        if (remainder != 0)
        {
            stream.Write(new byte[512 - remainder], 0, 512 - remainder);
        }
    }

    [Fact]
    public void ReplacePushesTempFileAtomicallyRenamesAndCleansUpTempOnFailure()
    {
        var calls = new List<IReadOnlyList<string>>();
        byte[]? pushedBytes = null;
        string? localTempPath = null;
        string? remoteTempPath = null;

        var runner = new FakeAdbRunner((_, args, _) =>
        {
            calls.Add(args);
            if (args[0] == "devices")
            {
                return SingleDevice();
            }

            if (args[2] == "push")
            {
                localTempPath = args[3];
                remoteTempPath = args[4];
                pushedBytes = File.ReadAllBytes(localTempPath);
                return TextResult(0, "1 file pushed.");
            }

            return TextResult(0, "SHMEMBEE_OK\n");
        });

        byte[] payload = Encoding.UTF8.GetBytes("/storage/emulated/0/Music/日本語.mp3\n");
        CreateTransport(runner).Replace("日本語.m3u", payload);

        Assert.Equal(payload, pushedBytes);
        Assert.NotNull(localTempPath);
        Assert.False(File.Exists(localTempPath));
        Assert.NotNull(remoteTempPath);
        Assert.StartsWith("/storage/emulated/0/gmmp/playlists/.shmembee-", remoteTempPath!, StringComparison.Ordinal);
        Assert.Contains(calls, call =>
            call[^1].Contains("mv -f -- ", StringComparison.Ordinal)
            && call[^1].Contains("base64 -d", StringComparison.Ordinal));
        Assert.Contains(calls, call =>
            call[^1].Contains("content call --uri content://media --method scan_file --arg ", StringComparison.Ordinal));

        // Failure during mv must clean up remote temp file.
        bool cleanedRemoteTemp = false;
        var failingMoveRunner = new FakeAdbRunner((_, args, _) =>
        {
            if (args[0] == "devices")
            {
                return SingleDevice();
            }

            if (args[2] == "push")
            {
                return TextResult(0, "1 file pushed.");
            }

            string script = args[^1];
            if (script.StartsWith("mv -f -- ", StringComparison.Ordinal))
            {
                return TextResult(1, string.Empty, "mv: permission denied");
            }

            if (script.StartsWith("rm -f -- ", StringComparison.Ordinal))
            {
                cleanedRemoteTemp = true;
                return TextResult(0, string.Empty);
            }

            return TextResult(0, "SHMEMBEE_OK\n");
        });

        Assert.Throws<IOException>(() => CreateTransport(failingMoveRunner).Replace("Road.m3u", payload));
        Assert.True(cleanedRemoteTemp);
    }

    [Fact]
    public void DeleteAndProbeVerifyRemoteSentinel()
    {
        var scripts = new List<string>();
        var runner = new FakeAdbRunner((_, args, _) =>
        {
            if (args[0] == "devices")
            {
                return SingleDevice();
            }

            scripts.Add(args[^1]);
            return TextResult(0, "SHMEMBEE_OK\n");
        });

        AdbPhoneTransport transport = CreateTransport(runner);
        transport.Probe();
        transport.Delete("Road.m3u");

        Assert.Contains(scripts, s => s.Contains("test -d '/storage/emulated/0/gmmp/playlists'", StringComparison.Ordinal));
        Assert.Contains(scripts, s => s.Contains("rm -f -- '/storage/emulated/0/gmmp/playlists/Road.m3u'", StringComparison.Ordinal));
        Assert.Contains(scripts, s => s.Contains("content call --uri content://media --method scan_file", StringComparison.Ordinal));
    }

    [Fact]
    public void TransportReusesCachedSerialAndVerifiedDirectoryAndRecoversOnPushFailure()
    {
        int deviceCalls = 0;
        int mkdirCalls = 0;
        int pushCalls = 0;
        int moveCalls = 0;
        bool failNextPush = false;
        var runner = new FakeAdbRunner((_, args, _) =>
        {
            if (args[0] == "devices")
            {
                deviceCalls++;
                return SingleDevice();
            }

            if (args[2] == "push")
            {
                pushCalls++;
                if (failNextPush)
                {
                    failNextPush = false;
                    return TextResult(1, string.Empty, "remote couldn't create file: No such file or directory");
                }

                return TextResult(0, "1 file pushed.");
            }

            string script = args[^1];
            if (script.StartsWith("mkdir -p ", StringComparison.Ordinal))
            {
                mkdirCalls++;
            }
            else if (script.StartsWith("mv -f -- ", StringComparison.Ordinal))
            {
                moveCalls++;
            }

            return TextResult(0, "SHMEMBEE_OK\n");
        });

        AdbPhoneTransport transport = CreateTransport(runner);
        byte[] payload = Encoding.UTF8.GetBytes("/storage/emulated/0/Music/Track.mp3\n");
        transport.Probe();
        transport.Replace("One.m3u", payload);
        transport.Replace("Two.m3u", payload);

        // Probe resolved the serial and verified the directory once; both Replace calls skipped devices and mkdir.
        Assert.Equal(1, deviceCalls);
        Assert.Equal(0, mkdirCalls);
        Assert.Equal(2, pushCalls);
        Assert.Equal(2, moveCalls);

        // If push fails after skipping mkdir, transport must re-resolve serial, run mkdir -p, and retry push.
        failNextPush = true;
        transport.Replace("Three.m3u", payload);
        Assert.Equal(2, deviceCalls);
        Assert.Equal(1, mkdirCalls);
        Assert.Equal(4, pushCalls);
        Assert.Equal(3, moveCalls);
    }

    [Fact]
    public void QuoteArgumentAndPosixEncoderHandleSpecialCharacters()
    {
        Assert.Equal("simple", AdbProcessRunner.QuoteArgument("simple"));
        Assert.Equal("\"with spaces\"", AdbProcessRunner.QuoteArgument("with spaces"));
        Assert.Equal("\"a \\\"quote\\\" \\\\\"", AdbProcessRunner.QuoteArgument("a \"quote\" \\"));

        Assert.Equal("'/storage/emulated/0/Music/It'\\''s Me.mp3'", AdbPhoneTransport.EncodePosixUtf8Arg("/storage/emulated/0/Music/It's Me.mp3"));
        string encodedUnicode = AdbPhoneTransport.EncodePosixUtf8Arg("/storage/emulated/0/gmmp/playlists/Café.m3u");
        Assert.Contains("base64 -d", encodedUnicode, StringComparison.Ordinal);
        Assert.All(encodedUnicode, ch => Assert.InRange(ch, (char)0x20, (char)0x7E));
    }

    [Fact]
    public void TransportPhonePlaylistWriterBacksUpLocallyReplacesDeletesAndRestores()
    {
        var store = new InMemoryTransport();
        store.Files["Road.m3u"] = Encoding.UTF8.GetBytes("/storage/emulated/0/Music/Old.mp3\n");
        var writer = new TransportPhonePlaylistWriter(store, Path.Combine(root, "backups"));

        Guid opId = Guid.NewGuid();
        PlaylistBackup backup = writer.Backup("Road.m3u", opId);
        Assert.True(backup.Existed);
        Assert.True(File.Exists(backup.BackupLocation));

        writer.Replace("Road.m3u", ["Music/New.mp3"], CancellationToken.None);
        Assert.Equal(["Music/New.mp3"], writer.Read("Road.m3u").Entries);

        writer.Restore(backup);
        Assert.Equal(["Music/Old.mp3"], writer.Read("Road.m3u").Entries);

        PlaylistBackup missingBackup = writer.Backup("Created.m3u", Guid.NewGuid());
        Assert.False(missingBackup.Existed);
        writer.Replace("Created.m3u", ["Music/New.mp3"], CancellationToken.None);
        Assert.True(writer.Read("Created.m3u").Exists);
        writer.Restore(missingBackup);
        Assert.False(writer.Read("Created.m3u").Exists);

        Assert.Throws<ArgumentException>(() => writer.Read("../escape.m3u"));
        Assert.Throws<ArgumentException>(() => writer.Delete("notes.txt", CancellationToken.None));
    }

    private static AdbPhoneTransport CreateTransport(IAdbProcessRunner runner, string? serial = null) =>
        new(
            "adb",
            "gmmp/playlists",
            mediaFolder: "Music",
            deviceSerial: serial,
            timeout: TimeSpan.FromSeconds(5),
            processRunner: runner);

    private static AdbProcessResult SingleDevice() =>
        TextResult(0, "List of devices attached\nR5CX61K3EDV\tdevice\n");

    private static AdbProcessResult TextResult(int exitCode, string stdout, string stderr = "") =>
        new(exitCode, Encoding.UTF8.GetBytes(stdout), stderr);

    private static byte[] BuildSnapshotFrame(params (string Name, byte[] Bytes)[] entries)
    {
        using var stream = new MemoryStream();
        foreach ((string name, byte[] bytes) in entries)
        {
            byte[] header = Encoding.UTF8.GetBytes($"FILE\n{name}\n{bytes.Length}\n");
            stream.Write(header, 0, header.Length);
            stream.Write(bytes, 0, bytes.Length);
        }

        byte[] end = Encoding.UTF8.GetBytes("END\n");
        stream.Write(end, 0, end.Length);
        return stream.ToArray();
    }

    public void Dispose()
    {
        if (Directory.Exists(root))
        {
            Directory.Delete(root, recursive: true);
        }
    }

    private sealed class FakeAdbRunner(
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

    private sealed class InMemoryTransport : IPlaylistFileTransport
    {
        public Dictionary<string, byte[]> Files { get; } = new(StringComparer.OrdinalIgnoreCase);

        public byte[]? Read(string backingName) =>
            Files.TryGetValue(backingName, out byte[]? bytes) ? bytes : null;

        public void Replace(string backingName, byte[] content, CancellationToken cancellationToken = default) =>
            Files[backingName] = content.ToArray();

        public void Delete(string backingName, CancellationToken cancellationToken = default) =>
            Files.Remove(backingName);
    }

    private sealed class ProgressCapture<T>(Action<T> onReport) : IProgress<T>
    {
        public void Report(T value) => onReport(value);
    }
}
