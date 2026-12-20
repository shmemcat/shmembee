[CmdletBinding(SupportsShouldProcess)]
param(
    [string]$MusicBeePath = "${env:ProgramFiles(x86)}\MusicBee"
)

$ErrorActionPreference = "Stop"
$running = Get-Process -Name "MusicBee", "Shmembee.WpdSidecar" -ErrorAction SilentlyContinue
if ($running) {
    $names = ($running | Select-Object -ExpandProperty ProcessName -Unique) -join ", "
    throw "Close running process(es) before removing Shmembee: $names"
}

$pluginDirectory = Join-Path $MusicBeePath "Plugins"
$sidecarDirectory = Join-Path $pluginDirectory "Shmembee.WpdSidecar"
$manifestPath = Join-Path $pluginDirectory "shmembee.deployed-files.txt"

$assemblies = @(
    "MB_Shmembee.dll",
    "Shmembee.Application.dll",
    "Shmembee.Core.dll",
    "Shmembee.Infrastructure.dll",
    "Shmembee.Windows.dll",
    "Microsoft.Data.Sqlite.dll",
    "SQLitePCLRaw.batteries_v2.dll",
    "SQLitePCLRaw.core.dll",
    "SQLitePCLRaw.provider.e_sqlite3.dll",
    "SQLitePCLRaw.provider.dynamic_cdecl.dll",
    "System.Buffers.dll",
    "System.Memory.dll",
    "System.Numerics.Vectors.dll",
    "System.Runtime.CompilerServices.Unsafe.dll",
    "e_sqlite3.dll"
)

if (Test-Path $manifestPath -PathType Leaf) {
    $manifestEntries = Get-Content -LiteralPath $manifestPath |
        Where-Object { -not [string]::IsNullOrWhiteSpace($_) }
    $assemblies = ($assemblies + $manifestEntries) | Sort-Object -Unique
}

foreach ($assembly in $assemblies) {
    $safeName = [System.IO.Path]::GetFileName($assembly.Trim())
    if ([string]::IsNullOrWhiteSpace($safeName) -or $safeName -ne $assembly.Trim()) {
        continue
    }

    $destination = Join-Path $pluginDirectory $safeName
    if ((Test-Path $destination -PathType Leaf) -and
        $PSCmdlet.ShouldProcess($destination, "Remove $safeName")) {
        Remove-Item $destination -Force
    }
}

if ((Test-Path $manifestPath -PathType Leaf) -and
    $PSCmdlet.ShouldProcess($manifestPath, "Remove deployment manifest")) {
    Remove-Item $manifestPath -Force
}

if ((Test-Path $sidecarDirectory -PathType Container) -and
    $PSCmdlet.ShouldProcess($sidecarDirectory, "Remove WPD sidecar directory")) {
    Remove-Item $sidecarDirectory -Recurse -Force
}

Write-Host "Removed Shmembee plugin from $pluginDirectory"
