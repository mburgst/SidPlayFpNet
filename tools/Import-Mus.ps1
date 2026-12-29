# SPDX-License-Identifier: GPL-2.0-or-later
# Convert a local checkout only. Never fetch, commit or embed the guest programs.
param([Parameter(Mandatory)][string]$Source, [string]$Assembler)
$ErrorActionPreference = 'Stop'
$root = Join-Path $Source 'src/sidtune'
$work = [System.IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../artifacts/mus'))
[void][System.IO.Directory]::CreateDirectory($work)
function Read-MusPlayer([int]$Number) {
    $name = "sidplayer$Number"
    $sourceFile = Join-Path $root "$name.a65"
    if (!(Test-Path -LiteralPath $sourceFile -PathType Leaf)) { throw "Missing $sourceFile." }
    if ($Assembler) {
        $object = Join-Path $work "$name.o65"
        & $Assembler -R -G $sourceFile -o $object
        if ($LASTEXITCODE -ne 0) { throw "Failed to assemble $sourceFile." }
        $bytes = [System.IO.File]::ReadAllBytes($object)
    } else {
        $dump = Get-Content -LiteralPath (Join-Path $root "$name.bin") -Raw
        if ($dump -notmatch '^\s*(?:0x[0-9a-f]{2}\s*,\s*)+$') { throw "Unexpected format in $name.bin." }
        $bytes = [byte[]][regex]::Matches($dump, '0x[0-9a-fA-F]{2}').Value
    }

    # MUS.cpp consumes all bytes after the 27-byte header, including the o65
    # trailer. Check the load address and immediate operands before importing.
    $start = 27 + 2
    if ($bytes.Length -lt $start + 0xc82 -or $bytes.Length -gt $start + 4096 -or
        ($bytes[0..4] -join ',') -ne '1,0,111,54,53' -or
        $bytes[27] -ne 0 -or $bytes[28] -ne 0xd0 + 0x10 * $Number -or
        $bytes[$start + 0xc6d] -ne 0xa2 -or $bytes[$start + 0xc6f] -ne 0xa0) {
        throw "$name has an unexpected layout. Review the loader offsets against MUS.cpp."
    }
    [System.IO.File]::WriteAllBytes((Join-Path $work "$name.bin"), [byte[]]$bytes[27..($bytes.Length-1)])
}
Read-MusPlayer 1
Read-MusPlayer 2
Write-Output "Local MUS guest images in $work"
