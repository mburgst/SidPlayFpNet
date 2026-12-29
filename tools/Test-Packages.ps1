# SPDX-License-Identifier: GPL-2.0-or-later
[CmdletBinding()]
param([string]$Directory = (Join-Path $PSScriptRoot '../artifacts/packages'))

$ErrorActionPreference = 'Stop'
$Directory = (Resolve-Path -LiteralPath $Directory).Path
$root = Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '..')
$version = ([xml](Get-Content -LiteralPath (Join-Path $root 'Directory.Build.props') -Raw)).Project.PropertyGroup.Version
$packages = @{
    ReSidFp = @()
    SidPlayFp = @('ReSidFp')
    SidUsb = @()
    ExSid = @('SidUsb','SidPlayFp')
    UsbSid = @('SidUsb','SidPlayFp')
}

foreach ($name in $packages.Keys) {
    $id = "SidPlayFpNet.$name"
    $archive = [IO.Compression.ZipFile]::OpenRead((Join-Path $Directory "$id.$version.nupkg"))
    try {
        $paths = $archive.Entries.FullName
        foreach ($file in @("$id.nuspec","lib/net10.0/$name.dll",'LICENSE','README.md','NOTICE.md','docs/USB.md','docs/FIRMWARE.md','upstream.json')) {
            if ($file -cnotin $paths) { throw "$id lacks $file" }
        }
        if ($name -eq 'UsbSid' -and ('licenses/GPL-3.0.txt' -cnotin $paths -or 'licenses/USBSID-EXCEPTION.txt' -cnotin $paths)) {
            throw 'USBSID license files missing.'
        }
        if ($name -eq 'SidPlayFp' -and 'licenses/emu8950.txt' -cnotin $paths) { throw 'FM notice missing.' }
        if (@($paths -match '\.dll$').Count -ne 1 -or $paths -match '(^runtimes/|\.(exe|uf2|rom|sid|mus|str|prg|bin|cpp|a65)$)') {
            throw "Unexpected binary or content in $id"
        }
        $reader = [IO.StreamReader]::new($archive.GetEntry("$id.nuspec").Open())
        try { $spec = [xml]$reader.ReadToEnd() } finally { $reader.Dispose() }
        $deps = @($spec.SelectNodes("//*[local-name()='dependency']") | ForEach-Object { $_.GetAttribute('id') })
        $expected = @($packages[$name] | ForEach-Object { "SidPlayFpNet.$_" })
        if ((($deps | Sort-Object) -join ',') -cne (($expected | Sort-Object) -join ',')) {
            throw "Incorrect package dependencies in $id ($deps)"
        }
        Write-Output "Verified $id $version"
    } finally { $archive.Dispose() }
}
