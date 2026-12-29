# Contributing to SidPlayFpNet

Build the solution with the .NET 10 SDK and run the checks described in
[README.md](README.md). The default suite uses synthetic inputs and needs no
hardware, firmware, external music or C++ tools. A focused USB run is available
with `dotnet run -c Release --project tests/Checks -- --usb`.

For upstream changes, include the project, commit and relevant source files.
Update [upstream.json](upstream.json), reproduce the pinned baseline and add a
test showing the change. See [docs/UPSTREAM.md](docs/UPSTREAM.md). Investigate
the first difference before updating expected results.

Keep contributions under the license of the component being changed. Preserve
upstream attribution and identify modifications. Keep ROMs, tunes, firmware,
MUS guest programs, native binaries and local configuration out of the repository.

When reporting a mismatch include the OS and architecture, .NET SDK, emulation
settings, input format, first differing cycle or sample, and a synthetic
reproducer where possible. For hardware, include the board and firmware revision
and anonymized transfer data. Remove device serial numbers and personal paths.

## Maintainers

Update the version in Directory.Build.props and add matching notes under
`docs/releases`. Push a matching `v` tag only from reviewed main after CI
passes. The release job rebuilds and checks the five packages, archives the
tagged source and creates checksums. Versions with a hyphen are prereleases.
The workflow publishes to GitHub Releases only. No NuGet.org key is required.
