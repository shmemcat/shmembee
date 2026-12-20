using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Shmembee.Application.Synchronization;
using Shmembee.Core.Paths;
using Shmembee.Infrastructure.Playlists;

namespace Shmembee.Core.Tests;

public sealed class CrossRepositoryCompatibilityTests
{
    private static readonly JsonSerializerOptions JsonOptions =
        new() { PropertyNameCaseInsensitive = true };

    private static string FixtureRoot =>
        Path.Combine(AppContext.BaseDirectory, "Fixtures", "contract-fixtures");

    [Fact]
    public void FixtureSetIsCompleteInternallyVersionedAndSha256Verified()
    {
        FixtureManifest manifest = ReadJson<FixtureManifest>("manifest.json");

        Assert.Equal(2, manifest.FixtureManifestVersion);
        Assert.Equal(
            new[]
            {
                "m3u-parser-v1",
                "phone-path-v1",
                "semantic-checksum-v1",
                "m3u-writer-v1",
                "canonical-gonemad-profile-v1",
                "playlist-operations-v1",
            },
            manifest.Contracts.Select(contract => contract.Id));

        foreach (ContractReference contract in manifest.Contracts)
        {
            Assert.False(string.IsNullOrWhiteSpace(contract.Rationale));
            Assert.False(string.IsNullOrWhiteSpace(contract.Sha256));
            string fullPath = FixturePath(contract.Manifest);
            Assert.True(File.Exists(fullPath), contract.Manifest);
            Assert.Equal(contract.Sha256, ComputeFileSha256(fullPath));
            using JsonDocument document = ReadDocument(contract.Manifest);
            Assert.Equal(contract.Id, document.RootElement.GetProperty("contract").GetString());
        }
    }

    [Fact]
    public void ParserMatchesSharedSuccessfulCases()
    {
        ParserManifest manifest = ReadJson<ParserManifest>("parser/m3u-parser-v1.json");

        foreach (ParserCase testCase in manifest.Cases.Where(testCase => testCase.ErrorCode is null))
        {
            using FileStream stream = File.OpenRead(FixturePath(testCase.Input));
            ParsedPlaylist actual = new M3uPlaylistParser(
                testCase.PreserveExtendedInfo ?? true).Parse(
                    stream,
                    testCase.Name,
                    Path.GetFileName(testCase.Input));

            Assert.Collection(
                actual.Entries,
                testCase.Records.Select<ParserRecord, Action<ParsedPlaylistEntry>>(
                    expected => entry =>
                    {
                        Assert.Equal(expected.Line, entry.LineNumber);
                        Assert.Equal(expected.Source, entry.SourceValue);
                        Assert.Equal(expected.Normalized, entry.NormalizedPhonePath);
                        Assert.Equal(expected.Duration, entry.DurationSeconds);
                        Assert.Equal(expected.Title, entry.Title);
                    }).ToArray());
        }
    }

    [Fact]
    public void ParserRejectsAllMalformedEncodingsStrictly()
    {
        List<ParserCase> malformedCases = ReadJson<ParserManifest>("parser/m3u-parser-v1.json")
            .Cases.Where(testCase => testCase.ErrorCode == "malformed-encoding")
            .ToList();

        Assert.True(malformedCases.Count >= 3);
        foreach (ParserCase testCase in malformedCases)
        {
            using FileStream stream = File.OpenRead(FixturePath(testCase.Input));
            Assert.Throws<DecoderFallbackException>(
                () => new M3uPlaylistParser().Parse(stream, testCase.Name, testCase.Input));
        }

        // Also verify the GoneMAD malformed fixture (FF FE FD) fails strict UTF-16LE decoding.
        using FileStream goneMadMalformed = File.OpenRead(FixturePath("gonemad/bytes/malformed-utf8.m3u"));
        Assert.Throws<DecoderFallbackException>(
            () => new M3uPlaylistParser().Parse(goneMadMalformed, "gonemad-malformed", "malformed-utf8.m3u"));
    }

    [Fact]
    public void ParserRejectsNormalizedEmptyRecordWithLineNumber()
    {
        ParserCase testCase = ReadJson<ParserManifest>("parser/m3u-parser-v1.json")
            .Cases.Single(testCase => testCase.ErrorCode == "normalized-path-empty");

        using FileStream stream = File.OpenRead(FixturePath(testCase.Input));
        InvalidDataException exception = Assert.Throws<InvalidDataException>(
            () => new M3uPlaylistParser().Parse(stream, testCase.Name, testCase.Input));

        Assert.Contains(
            testCase.ErrorLine!.Value.ToString(CultureInfo.InvariantCulture),
            exception.Message,
            StringComparison.Ordinal);
    }

    [Fact]
    public void PhonePathNormalizerMatchesSharedCasesAndComparisonVectors()
    {
        NormalizationManifest manifest =
            ReadJson<NormalizationManifest>("normalization/phone-path-v1.json");

        foreach (NormalizationCase testCase in manifest.Cases)
        {
            if (testCase.Expected is null)
            {
                Assert.Throws<ArgumentException>(
                    () => TrackPathNormalizer.NormalizePhonePath(testCase.Input!));
            }
            else
            {
                Assert.Equal(
                    testCase.Expected,
                    TrackPathNormalizer.NormalizePhonePath(testCase.Input!));
            }
        }

        Assert.NotEmpty(manifest.Comparison);
        foreach (ComparisonCase comparison in manifest.Comparison)
        {
            StringComparison policy = comparison.Policy == "SENSITIVE"
                ? StringComparison.Ordinal
                : StringComparison.OrdinalIgnoreCase;
            bool sameVolume = string.Equals(
                comparison.LeftVolume,
                comparison.RightVolume,
                StringComparison.OrdinalIgnoreCase);
            bool matches = sameVolume
                && string.Equals(
                    TrackPathNormalizer.NormalizePhonePath(comparison.Left),
                    TrackPathNormalizer.NormalizePhonePath(comparison.Right),
                    policy);
            Assert.Equal(comparison.Matches, matches);
        }
    }

    [Fact]
    public void SemanticChecksumMatchesSharedVectorsAndRejectsInvalidEntries()
    {
        ChecksumManifest manifest =
            ReadJson<ChecksumManifest>("checksums/semantic-checksum-v1.json");

        foreach (ChecksumCase testCase in manifest.Cases)
        {
            Assert.Equal(testCase.Sha256, PlaylistChecksum.Compute(testCase.Paths));
        }

        Assert.Throws<ArgumentException>(() => PlaylistChecksum.Compute(new[] { string.Empty }));
        Assert.Throws<ArgumentException>(() => PlaylistChecksum.Compute(new[] { "Music/A.mp3\nMusic/B.mp3" }));
    }

    [Fact]
    public void WriterMatchesSharedBytesExactlyAndPreservesNonPrimaryStoragePaths()
    {
        WriterManifest manifest = ReadJson<WriterManifest>("writer/m3u-writer-v1.json");

        foreach (WriterCase testCase in manifest.Cases)
        {
            byte[] expected = File.ReadAllBytes(FixturePath(testCase.Output));
            byte[] actual = new DeterministicM3uWriter(
                testCase.IncludeTrailingNewline,
                testCase.Prefix).Write(testCase.Paths);

            Assert.Equal(expected, actual);
        }

        var primaryWriter = new DeterministicM3uWriter(pathPrefix: "/storage/emulated/0/");
        string nonPrimary = Encoding.UTF8.GetString(primaryWriter.Write(new[]
        {
            "/storage/0123-4567/Music/Track.mp3",
            "storage/0123-4567/Music/Second.mp3",
            "storage/Albums/Song.mp3"
        }));
        Assert.Equal(
            "/storage/0123-4567/Music/Track.mp3\n"
                + "/storage/0123-4567/Music/Second.mp3\n"
                + "/storage/emulated/0/storage/Albums/Song.mp3\n",
            nonPrimary);
    }

    [Fact]
    public void WriterMatchesSharedEntryAndPrefixRejections()
    {
        WriterManifest manifest = ReadJson<WriterManifest>("writer/m3u-writer-v1.json");

        foreach (WriterRejection rejection in manifest.Rejections)
        {
            Assert.Contains(
                rejection.ErrorCode,
                new[] { "blank-path", "line-break", "nul-byte", "slash-only" });
            Assert.Throws<ArgumentException>(
                () => new DeterministicM3uWriter().Write(new[] { rejection.Path }));
        }

        Assert.NotNull(manifest.PrefixRejections);
        Assert.NotEmpty(manifest.PrefixRejections);
        foreach (WriterPrefixRejection rejection in manifest.PrefixRejections!)
        {
            Assert.Contains(
                rejection.ErrorCode,
                new[] { "line-break", "nul-byte" });
            Assert.Throws<ArgumentException>(
                () => new DeterministicM3uWriter(pathPrefix: rejection.Prefix));
        }
    }

    [Fact]
    public void AndroidOnlyContractsRemainValidFixtureData()
    {
        CanonicalProfileManifest profile = ReadJson<CanonicalProfileManifest>(
            "gonemad/canonical-gonemad-profile-v1.json");
        OperationsManifest operations = ReadJson<OperationsManifest>(
            "operations/playlist-operations-v1.json");

        Assert.Equal("canonical-gonemad-profile-v1", profile.Contract);
        Assert.NotEmpty(profile.Cases);
        foreach (CanonicalProfileCase testCase in profile.Cases)
        {
            Assert.True(File.Exists(FixturePath(testCase.Input)), testCase.Input);
            Assert.Equal(testCase.Writable, testCase.ReasonCodes.Count == 0);
            Assert.All(testCase.ReasonCodes, code => Assert.False(string.IsNullOrWhiteSpace(code)));
        }

        Assert.Equal("playlist-operations-v1", operations.Contract);
        Assert.NotEmpty(operations.Cases);
        foreach (OperationCase testCase in operations.Cases)
        {
            Assert.Contains(testCase.Policy, new[] { "SENSITIVE", "INSENSITIVE" });
            Assert.All(testCase.Indexes, index => Assert.InRange(index, 0, testCase.Paths.Count - 1));
            if (testCase.AddVolumes is not null)
            {
                Assert.Equal(testCase.Add.Count, testCase.AddVolumes.Count);
            }

            Assert.NotNull(testCase.Remove);
        }
    }

    private static string ComputeFileSha256(string path)
    {
        byte[] hash = SHA256.HashData(File.ReadAllBytes(path));
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    private static T ReadJson<T>(string relativePath)
    {
        using FileStream stream = File.OpenRead(FixturePath(relativePath));
        return JsonSerializer.Deserialize<T>(stream, JsonOptions)
            ?? throw new InvalidDataException($"Fixture '{relativePath}' was empty.");
    }

    private static JsonDocument ReadDocument(string relativePath) =>
        JsonDocument.Parse(File.ReadAllBytes(FixturePath(relativePath)));

    private static string FixturePath(string relativePath) =>
        Path.Combine(FixtureRoot, relativePath.Replace('/', Path.DirectorySeparatorChar));

    private sealed record FixtureManifest(
        int FixtureManifestVersion,
        IReadOnlyList<ContractReference> Contracts);

    private sealed record ContractReference(
        string Id,
        string Manifest,
        string Sha256,
        string Rationale);

    private sealed record ParserManifest(string Contract, IReadOnlyList<ParserCase> Cases);

    private sealed record ParserCase(
        string Name,
        string Input,
        bool? PreserveExtendedInfo,
        IReadOnlyList<ParserRecord> Records,
        string? ErrorCode,
        int? ErrorLine);

    private sealed record ParserRecord(
        int Line,
        string Source,
        string Normalized,
        int? Duration,
        string? Title);

    private sealed record NormalizationManifest(
        string Contract,
        IReadOnlyList<NormalizationCase> Cases,
        IReadOnlyList<ComparisonCase> Comparison);

    private sealed record NormalizationCase(string Name, string? Input, string? Expected);

    private sealed record ComparisonCase(
        string LeftVolume,
        string Left,
        string RightVolume,
        string Right,
        string Policy,
        bool Matches);

    private sealed record ChecksumManifest(string Contract, IReadOnlyList<ChecksumCase> Cases);

    private sealed record ChecksumCase(
        string Name,
        IReadOnlyList<string> Paths,
        string Sha256);

    private sealed record WriterManifest(
        string Contract,
        IReadOnlyList<WriterCase> Cases,
        IReadOnlyList<WriterRejection> Rejections,
        IReadOnlyList<WriterPrefixRejection>? PrefixRejections);

    private sealed record WriterCase(
        string Name,
        IReadOnlyList<string> Paths,
        bool IncludeTrailingNewline,
        string? Prefix,
        string Output);

    private sealed record WriterRejection(string Name, string Path, string ErrorCode);

    private sealed record WriterPrefixRejection(string Name, string Prefix, string ErrorCode);

    private sealed record CanonicalProfileManifest(
        string Contract,
        IReadOnlyList<CanonicalProfileCase> Cases);

    private sealed record CanonicalProfileCase(
        string Name,
        string Input,
        bool Writable,
        IReadOnlyList<string> ReasonCodes);

    private sealed record OperationsManifest(
        string Contract,
        IReadOnlyList<OperationCase> Cases);

    private sealed record OperationCase(
        string Name,
        string Policy,
        IReadOnlyList<string> Paths,
        IReadOnlyList<int> Indexes,
        IReadOnlyList<string> Add,
        IReadOnlyList<string>? AddVolumes,
        IReadOnlyList<string> Remove);
}
