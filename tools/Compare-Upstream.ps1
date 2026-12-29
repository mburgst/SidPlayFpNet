# SPDX-License-Identifier: GPL-2.0-or-later
# Compare local commits only. No checkout, fetch, patch application or pin update.
[CmdletBinding()]
param(
    [Parameter(Mandatory)][ValidateSet('libresidfp', 'libsidplayfp', 'exsid-driver', 'usbsid-driver')][string]$Library,
    [Parameter(Mandatory)][string]$Repository,
    [Parameter(Mandatory)][string]$Target
)

$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $false
$manifest = Get-Content -LiteralPath "$PSScriptRoot/../upstream.json" -Raw | ConvertFrom-Json
$pin = $manifest.$Library
$gitArgs = @('--no-lazy-fetch', '--no-optional-locks', '--no-replace-objects', '-C', $Repository)

function Resolve-UpstreamCommit([string]$Ref) {
    $sha = git @gitArgs rev-parse --verify --quiet --end-of-options "$Ref^{commit}"
    if ($LASTEXITCODE -ne 0) {
        throw "Cannot resolve '$Ref' to a local commit in '$Repository'. Check the repository and available refs."
    }
    return $sha
}

$baseRef = if ($pin.tag) { "refs/tags/$($pin.tag)" } else { $pin.commit }
$base = Resolve-UpstreamCommit $baseRef
if ($base -cne $pin.commit) {
    throw "Pin mismatch for $Library $($pin.tag). Expected $($pin.commit), found $base."
}
$head = Resolve-UpstreamCommit $Target

# Expose both paths of a rename and all changed submodule pointers, including
# those normally suppressed by local ignore settings.
$files = @(git @gitArgs -c core.quotepath=false diff --name-only --no-renames --ignore-submodules=none --no-ext-diff --no-textconv $base $head --)
if ($LASTEXITCODE -ne 0) {
    throw "Cannot compare $base with $head. Both commits and their trees must be available locally."
}

"$Library $baseRef ($base) -> $Target ($head)"
$pin.scope
$open = 0
foreach ($file in $files) {
    $owners = @($pin.review.PSObject.Properties | Where-Object { $_.Value -ccontains $file })
    if ($owners.Count) {
        "[REVIEW] $file -> $($owners.Name -join ', ')"
    } else {
        "[UNMAPPED] $file"
        $open++
    }
}
"Changed paths: $($files.Count). Mapped: $($files.Count - $open). Unmapped: $open."
