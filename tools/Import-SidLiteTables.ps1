# SPDX-License-Identifier: GPL-2.0-or-later
# Read the fixed arrays used by the C++17 build, including the combined-wave
# tables from the active #else branch. Do not evaluate the experimental formulas.
param([Parameter(Mandatory)][string]$Source)
$ErrorActionPreference = 'Stop'
$root = Join-Path $Source 'src/builders/sidlite-builder/sidlite'
$target = Join-Path $PSScriptRoot '../src/SidPlayFp/SidLite'
$files = @{}
foreach ($file in 'ADSR.cpp', 'WavGen.cpp', 'cw_tables.h', 'filt_tables.h') {
    $text = Get-Content -LiteralPath (Join-Path $root $file) -Raw
    $files[$file] = $text -replace '(?s)/\*.*?\*/|//[^\r\n]*',''
}

function Convert-SidLiteTable([string]$File, [string]$Name, [string]$Field, [int]$Size, [string]$Type = 'byte') {
    $pattern = '(?s)\b' + $Name + '\s*(?:\[\d*\])?\s*=\s*\{(.*?)\}\s*;'
    $match = [regex]::Matches($files[$File], $pattern)
    if ($match.Count -ne 1) { throw "Expected one $Name array in $File." }
    $values = ($match[0].Groups[1].Value.Trim().TrimEnd(',') -split ',').Trim()
    if ($values.Count -ne $Size) { throw "Expected $Size entries in $Name, found $($values.Count)." }
    $max = if ($Type -eq 'byte') { 255 } else { 65535 }
    foreach ($value in $values) {
        if ($value -notmatch '^(0x[\da-f]+|\d+)$' -or [int]$value -gt $max) {
            throw "Unexpected value '$value' in $Name."
        }
    }
    "    internal static ReadOnlySpan<$Type> $Field =>"
    '    ['
    for ($i = 0; $i -lt $Size; $i += 16) {
        '        ' + ($values[$i..($i+15)] -join ', ') + ','
    }
    '    ];'
}

$lines = @(
    '// SPDX-License-Identifier: GPL-2.0-or-later'
    '// Copyright (C) 2025-2026 Leandro Nini'
    '// Based on cRSID lightweight RealSID by Hermit (Mihaly Horvath).'
    '// 2026-12-29: libsidplayfp 3.3.0 tables imported by tools/Import-SidLiteTables.ps1.'
    '// Sources: ADSR.cpp, WavGen.cpp, filt_tables.h and cw_tables.h.'
    'namespace SidPlayFp.SidLite;'
    ''
    'internal static class Tables'
    '{'
    Convert-SidLiteTable 'ADSR.cpp' 'ADSRprescalePeriods' 'AdsrPrescale' 16 'ushort'
    Convert-SidLiteTable 'ADSR.cpp' 'ADSRexponentPeriods' 'AdsrExponent' 256
    Convert-SidLiteTable 'WavGen.cpp' 'ADSR_DAC_6581' 'EnvelopeDac6581' 256
    foreach ($name in 'Resonances6581', 'Resonances8580') {
        Convert-SidLiteTable 'filt_tables.h' $name $name 16 'ushort'
    }
    foreach ($name in 'SawTriangle', 'PulseTriangle', 'PulseSawtooth', 'PulseSawTriangle') {
        Convert-SidLiteTable 'cw_tables.h' $name $name 4096
    }
    '}'
)
[void][System.IO.Directory]::CreateDirectory($target)
[System.IO.File]::WriteAllText((Join-Path $target 'Tables.cs'), ($lines -join [char]10) + [char]10,
    [System.Text.UTF8Encoding]::new($false))
