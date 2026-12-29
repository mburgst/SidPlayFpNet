# SPDX-License-Identifier: GPL-2.0-or-later
# Run against a configured libsidplayfp checkout after regenerating psiddrv.bin.
param([Parameter(Mandatory)][string]$Source)
$ErrorActionPreference = 'Stop'
$target = Join-Path $PSScriptRoot '../src/SidPlayFp/C64'
Copy-Item -LiteralPath (Join-Path $Source 'src/psiddrv.a65') -Destination (Join-Path $target 'psiddrv.a65')
$lines = @(
    '// SPDX-License-Identifier: GPL-2.0-or-later'
    '// libsidplayfp 3.3.0, converted by tools/Import-Driver.ps1 on 2026-12-29.'
    '// Copyright 2014 Leandro Nini, 2001-2004 Simon White, 2000 Dag Lem.'
    '// Generated from psiddrv.bin (assembled from psiddrv.a65) and poweron.bin.'
    'namespace SidPlayFp.C64;'
    ''
    'internal static partial class PsidDriver'
    '{'
    foreach ($name in 'psiddrv','poweron') {
        $field = if ($name -eq 'psiddrv') { 'ObjectCode' } else { 'PowerOn' }
        $inputText = Get-Content -LiteralPath (Join-Path $Source "src/$name.bin") -Raw
        $bytes = [regex]::Matches(($inputText -replace '/\*.*?\*/',''), '0x[0-9a-fA-F]{2}').Value
        if ($bytes.Count -lt 100) { throw "Invalid $name.bin" }
        "    private static ReadOnlySpan<byte> $field =>"
        '    ['
        for ($i = 0; $i -lt $bytes.Count; $i += 16) {
            $end = [Math]::Min($i+15, $bytes.Count-1)
            '        ' + ($bytes[$i..$end] -join ', ') + ','
        }
        '    ];'
    }
    '}'
)
[System.IO.File]::WriteAllLines((Join-Path $target 'PsidDriver.Data.cs'), [string[]]$lines)
