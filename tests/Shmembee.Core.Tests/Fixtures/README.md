# Cross-repository compatibility fixtures

`contract-fixtures/` is a byte-for-byte copy of the complete versioned fixture
set maintained by shmemplay (`fixtureManifestVersion: 2`, with SHA-256 digests
pinned in `manifest.json`). Tests resolve these files from their own output
directory; they never read a sibling repository or depend on a developer
machine's checkout layout.

The shared parser-success, malformed-encoding (UTF-8, UTF-16, UTF-32),
empty-normalized-path rejection, normalization (collapse-then-strip with ASCII
whitespace), comparison policy, semantic checksum, and deterministic-writer
vectors exercise existing Shmembee production APIs directly. Android-only
canonical mutation-profile and playlist-operation manifests are checked as
fixture schema/data invariants because Shmembee has no equivalent production
API; the tests deliberately do not invent one.

Intentional platform representations:

- Kotlin models invalid normalization and parser rejections with typed result
  objects. C# reports invalid normalization/writer/checksum inputs with
  `ArgumentException`, strict decoding errors with `DecoderFallbackException`,
  and empty normalized M3U records with `InvalidDataException`.
- Android's canonical writable gate has no desktop equivalent. Shmembee proves
  deterministic writer bytes and preserves non-primary `/storage/<id>/...`
  paths without double-prefixing.

When updating the fixture contract, replace the entire `contract-fixtures/`
tree from its source and preserve exact bytes, including BOMs, line endings,
malformed encodings, and zero-byte files.
