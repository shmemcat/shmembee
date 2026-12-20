# Shmembee

Shmembee is a Windows MusicBee plugin for safe, bidirectional playlist
reconciliation between MusicBee and shmemplay / GoneMAD M3U/M3U8 playlists over ADB.

The repository contains the core reconciliation and transactional apply
boundaries plus a MusicBee-hosted playlist catalog, high-density split-view
diff inspector, and direct ADB transport.

## Architecture

- `Shmembee.Core`: track identity, multiset membership diff, ordering, merge,
  and path rules.
- `Shmembee.Application`: synchronization use cases, transactional coordinator,
  and external ports.
- `Shmembee.Infrastructure`: SQLite persistence and migrations, M3U parsing and
  deterministic writing, snapshots, backups, and settings/draft stores.
- `Shmembee.Windows`: direct ADB phone transport (`AdbPhoneTransport`) for
  MediaStore scanning, tar/framed playlist snapshots, atomic push/rename, and
  Android MediaStore scan notifications.
- `Shmembee.MusicBee`: x86 `.NET Framework 4.8` MusicBee plugin host (`MB_Shmembee.dll`)
  and WinForms UI.
- `tests`: automated contract, unit, host-controller, and `net48` x86 runtime tests.

Dependencies point inward: host and infrastructure projects depend on the
application boundary, which depends on the core.

## Build

Install the prerequisites in [docs/development-setup.md](docs/development-setup.md),
then run:

```powershell
dotnet restore Shmembee.sln
dotnet format Shmembee.sln --verify-no-changes --no-restore
dotnet build Shmembee.sln -c Release --no-restore
dotnet test Shmembee.sln -c Release --no-build --no-restore
```

The MusicBee plugin assembly is emitted as:

```text
src/Shmembee.MusicBee/bin/x86/Release/net48/MB_Shmembee.dll
```

## Compatibility status

MusicBee loads managed plugins as 32-bit `.NET Framework` assemblies named
`MB_*.dll`. The host project therefore targets `net48` and `x86` with the
official vendored `MusicBeeInterface.cs` (API revision 58). Follow
[the development setup](docs/development-setup.md) to deploy the bundle with
`scripts/Deploy-MusicBeePlugin.ps1` and verify plugin lifecycle logging.

## Workflow & safety model

- **Phone snapshot over ADB:** Opening the main window or clicking **Refresh**
  (`F5`) reads phone media tracks (MediaStore query with filesystem `find`
  fallback) and phone playlists (`tar` snapshot with framed fallback) over ADB
  while reading MusicBee playlists and library tags in parallel. **Re-read
  MusicBee Only** (`Ctrl+R`) re-compares against the cached phone snapshot.
- **3-way reconciliation:** Immutable ordered snapshots retain duplicate
  occurrences and Unicode paths independently. Track resolution combines
  durable manual track matches, canonical paths, MediaStore metadata, and
  filename/folder heuristics, routing ambiguous or unmatched tracks to review.
- **Manual track matching & playlist pairing:** Click **Match…** on an
  unmatched phone track—or check one MusicBee-only row and one phone-only row
  and click **Match Pair**—to link songs permanently across playlists and
  restarts without modifying audio tags. One-sided playlists can be paired
  manually via **Pair…**.
- **Pre-sync backups & atomic direct ADB sync:** Before applying staged
  changes, Shmembee probes ADB connectivity (for phone-affecting actions) and
  creates local pre-sync backups of both MusicBee playlists and phone
  playlists. Paired playlists update MusicBee via `Playlist_SetFiles` and push
  canonical UTF-8 LF `.m3u` files to the phone atomically (push temp file,
  `mv -f`, verify readback, and notify Android MediaStore). Auto-Playlists can
  be pushed one way (MusicBee → Phone) and are protected from overwrite or
  deletion.
- **Partial-failure rollback & baselines:** Earlier completed playlists remain
  intact if a later playlist fails or is cancelled, while the failed playlist
  rolls back and is reported in the results dialog and sync log. Verified
  syncs record history and accepted 3-way baselines in SQLite immediately.

## License

All rights reserved.
