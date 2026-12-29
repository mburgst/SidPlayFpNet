# SPDX-License-Identifier: GPL-2.0-or-later
# Compare the review index with each pinned Git tree. No checkout or network.
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$LibSidPlayFp,
    [Parameter(Mandatory)][string]$LibReSidFp
)

$ErrorActionPreference = 'Stop'
$root = Join-Path $PSScriptRoot '..'
$manifest = Get-Content -LiteralPath "$root/upstream.json" -Raw | ConvertFrom-Json
$repos = @{ libsidplayfp = $LibSidPlayFp; libresidfp = $LibReSidFp }

foreach ($library in $repos.Keys) {
    $pin = $manifest.$library
    $paths = @(git --no-lazy-fetch --no-optional-locks --no-replace-objects -C $repos[$library] ls-tree -r --name-only $pin.commit -- src)
    if ($LASTEXITCODE -ne 0 -or !$paths.Count) { throw "Missing pinned source tree for $library" }

    $index = [Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
    foreach ($entry in $pin.review.PSObject.Properties) {
        if (!(Test-Path -LiteralPath (Join-Path $root $entry.Name) -PathType Leaf)) {
            throw "Missing local review target $($entry.Name)"
        }
        foreach ($file in $entry.Value) {
            if ($file.StartsWith('src/')) {
                if ($file -cnotin $paths) { throw "Missing $library path $file" }
                [void]$index.Add($file)
            }
        }
    }
    # Count the two USB gitlinks as integration points. Their contents have
    # their own review indexes. Ignore only the seven non-source documents.
    $missing = @($paths | Where-Object { !$index.Contains($_) -and $_ -cnotin @(
        'src/builders/sidlite-builder/sidlite/README',
        'src/libs/emu8950/CHANGELOG.md', 'src/libs/emu8950/README.md',
        'src/libs/hashlib/LICENSE', 'src/libs/hashlib/README.md',
        'src/utils/STILview/README.txt', 'src/utils/STILview/TODO.txt'
    ) })
    if ($missing.Count) { throw "Unmapped $library files under src/ -- $($missing -join ', ')" }
    Write-Output "$library $($pin.tag) has $($index.Count) mapped paths under src/ and $($paths.Count - $index.Count) excluded documents."
}
